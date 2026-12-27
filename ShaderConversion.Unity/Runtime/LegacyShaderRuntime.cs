using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Optional, asset-free Unity 6000.3.19f1 / URP 17.3 D3D11 compatibility service.</summary>
    /// <remarks>Use the creating Unity main thread, outside rendering callbacks. The caller owns the camera, bundle and instantiated roots.
    /// Reserve one rendering-layer bit unused by unowned ForwardBase geometry for the entire attached session; never use shader names or asset load order to identify reports.
    /// Do not reenter compatibility APIs from hierarchy callbacks while a registration is being applied or restored.</remarks>
    public sealed class LegacyShaderRuntime : IDisposable
    {
        private uint reservedBit;
        private readonly INativeShaderResources nativeResources;
        private readonly bool enableOwnedUnlitMultipass;
        private readonly MonoToSpiRuntimeProfile? monoToSpiProfile;
        private readonly Action<UnityEngine.Object> destructionQueued;
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly List<LegacyShaderRegistration> registrations = new List<LegacyShaderRegistration>();
        private CompatibilityRuntime runtime;
        private bool disposed;

        /// <summary>Creates a service without loading assets, changing cameras or installing a feature.</summary>
        /// <param name="reservedRenderingLayerBit">Exactly one bit, unused by unowned native ForwardBase geometry for the complete session lifetime.</param>
        /// <exception cref="ArgumentException">The mask is not a single bit.</exception>
        public LegacyShaderRuntime(uint reservedRenderingLayerBit)
            : this(reservedRenderingLayerBit, null) { }

        /// <summary>Creates a service with an optional consumer-owned verifier for preserved native game resources.</summary>
        /// <param name="reservedRenderingLayerBit">Exactly one bit unused by unowned native ForwardBase geometry for the session lifetime.</param>
        /// <param name="nativeResources">Consumer-owned provider, or null to reject all native game-resource contracts. It must outlive this service and is not disposed by it.</param>
        /// <exception cref="ArgumentException">The mask is not a single bit.</exception>
        public LegacyShaderRuntime(uint reservedRenderingLayerBit, INativeShaderResources nativeResources)
            : this(reservedRenderingLayerBit, nativeResources, false) { }

        /// <summary>Creates a service with explicit opt-in to the bounded MONO unlit two-pass scheduler.</summary>
        /// <param name="reservedRenderingLayerBit">Exactly one reserved rendering-layer bit.</param>
        /// <param name="nativeResources">Optional caller-owned verifier for native game resources.</param>
        /// <param name="enableOwnedUnlitMultipass">Permit two untagged, unlit passes on single-submesh MeshRenderers, using original meshes and authored pass states.</param>
        /// <remarks>The opt-in requires a non-XR base camera rendering to a 2D RenderTexture, with occlusion culling off, default transparency sorting,
        /// no active additional renderer features, and no visible geometry outside registered clones. All transparent geometry must belong to this scheduler.
        /// The scheduler temporarily owns forceRenderingOff on its renderers to prevent stock URP double draws, then submits original meshes explicitly.
        /// It preserves queue order, sorts transparent bounds centers back-to-front, breaks equal-distance ties by renderer instance ID, and executes both passes per object.
        /// Renderer bounds are culled against the camera's cullingMatrix before submission; original GPU clipping is retained. Occlusion culling remains unsupported.
        /// Per-layer cull distances must all be zero, spherical layer culling must be disabled, and ShadowsOnly renderers are rejected.
        /// Renderer-specific additionalVertexStreams and enlightenVertexStream must be absent; the original mesh is drawn without reconstructing vertex data.
        /// This is a documented owned schedule, not a claim to reproduce BiRP's opaque optimization order. Lighting, reflection, skinning, batching, LOD groups and XR are not provided by this route.
        /// Renderer property blocks are rejected: the public getter does not distinguish an absent per-material block from an explicitly empty one when resolving per-renderer overrides. Original material properties are retained.
        /// Do not change a scheduled renderer's forceRenderingOff while registered. Disposal restores that owned flag and owned material/layer changes without destroying meshes or originals.</remarks>
        public LegacyShaderRuntime(uint reservedRenderingLayerBit, INativeShaderResources nativeResources, bool enableOwnedUnlitMultipass)
            : this(reservedRenderingLayerBit, nativeResources, enableOwnedUnlitMultipass, null) { }

        /// <summary>Creates an isolated experimental original-MONO SPI pilot. Defaults and preview admission remain closed.</summary>
        /// <param name="reservedRenderingLayerBit">Exactly one bit unused by other ForwardBase geometry for the entire session.</param>
        /// <param name="profile">Explicit bounded profile; no native qualification is implied.</param>
        /// <remarks>One registration only, with explicit native Shader/report identity even for complete output. No other services may share this runtime.
        /// The consumer keeps borrowed assets immutable and alive until successful disposal, on the creating thread outside rendering callbacks.</remarks>
        /// <exception cref="ArgumentOutOfRangeException">The experimental profile is unknown.</exception>
        public LegacyShaderRuntime(uint reservedRenderingLayerBit, MonoToSpiRuntimeProfile profile)
            : this(reservedRenderingLayerBit, null, false, profile) { }

        private LegacyShaderRuntime(uint reservedRenderingLayerBit, INativeShaderResources nativeResources, bool enableOwnedUnlitMultipass, MonoToSpiRuntimeProfile? profile,
            Action<UnityEngine.Object> destructionQueued = null, bool stockInputsOnly = false)
        {
            if (profile.HasValue && profile.Value != MonoToSpiRuntimeProfile.ExperimentalOriginalMono2019_3Sm4ForwardBaseSpi)
                throw new ArgumentOutOfRangeException(nameof(profile));
            if ((!stockInputsOnly && reservedRenderingLayerBit == 0) || (reservedRenderingLayerBit & (reservedRenderingLayerBit - 1)) != 0)
                throw new ArgumentException("Reserve exactly one rendering-layer bit.", nameof(reservedRenderingLayerBit));
            reservedBit = reservedRenderingLayerBit;
            this.nativeResources = nativeResources;
            this.enableOwnedUnlitMultipass = enableOwnedUnlitMultipass;
            monoToSpiProfile = profile;
            this.destructionQueued = destructionQueued;
        }

        internal static LegacyShaderRuntime CreateShared(uint reservedRenderingLayerBit, INativeShaderResources nativeResources,
            Action<UnityEngine.Object> destructionQueued)
            => new LegacyShaderRuntime(reservedRenderingLayerBit, nativeResources, false, null, destructionQueued,
                stockInputsOnly: reservedRenderingLayerBit == 0);

        internal void ReserveSharedDrawLayer(uint bit)
        {
            CheckAccess();
            runtime.ReserveDrawLayer(bit);
            reservedBit = bit;
        }

        internal void CheckSharedMutation() { CheckAccess(); runtime?.CheckMutation(); }

        /// <summary>Checks every converted shader requirement and exact ABI profile before the caller loads output bytes.</summary>
        /// <param name="result">A complete or explicit partial pure-backend output.</param>
        /// <param name="reason">Actionable rejection, or null when preflight succeeds.</param>
        /// <returns>True only when all reported service kinds are implemented on the pinned current runtime.</returns>
        /// <remarks>Native shader identity/pass metadata and queue restrictions are checked at Register. Real depth and camera execution are checked each frame.
        /// Preflight does not cover unchanged shaders in a partial output or prove that any material variant or stereo image rendered.
        /// An experimental profile permits qualification attempts only. Its native binding requirement remains reported and unverified.</remarks>
        public bool CanSupport(BundleConversionResult result, out string reason)
        {
            CheckAccess();
            if (!SupportContract.Validate(result, out reason, nativeResources, enableOwnedUnlitMultipass, monoToSpiProfile)) return false;
            try { CompatibilityRuntime.ValidateEnvironment(); if (monoToSpiProfile.HasValue) MonoToSpiPilot.ValidateEnvironment(); return true; }
            catch (NotSupportedException error) { reason = error.Message; return false; }
        }

        /// <summary>Checks complete reports selected by all current renderer slots of one finalized owner, including inactive children.</summary>
        /// <remarks>Supply the full exact native Shader map for the unchanged conversion. Additional Materials cover consumer-known
        /// non-renderer uses such as trail descriptors; this check does not admit future script assignments. Registration rechecks
        /// its actual root independently and guards membership, Material slots and Shader identities through retirement.
        /// Default CanSupport and Register keep their whole-result contract.</remarks>
        public bool CanSupportOwnedRoot(GameObject root, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, out string reason,
            IEnumerable<Material> additionalMaterials = null)
        {
            CheckAccess();
            reason = null;
            if (monoToSpiProfile.HasValue) { reason = "Owned-root scoping is separate from the experimental pilot."; return false; }
            try
            {
                var scope = OwnedRootShaderScope.Capture(root, result, shaderReports, additionalMaterials);
                if (!SupportContract.ValidateReports(scope.Reports, out reason, nativeResources, enableOwnedUnlitMultipass)) return false;
                CompatibilityRuntime.ValidateEnvironment();
                return true;
            }
            catch (NotSupportedException error) { reason = error.Message; return false; }
        }

        /// <summary>Registers every renderer of a finalized caller-owned clone, selecting only its complete reachable reports.</summary>
        /// <remarks>Requires an attached camera and the complete conversion's exact native Shader map. Include inactive/disabled children
        /// and unused slots by leaving them resident. Retire before adding/removing renderers or changing Material/Shader identities;
        /// mutations latch failure and quarantine this owner. This does not waive selected fallback/dependency or pass obligations.</remarks>
        public LegacyShaderRegistration RegisterOwnedRoot(GameObject consumerOwnedRoot, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports)
        {
            CheckAccess();
            runtime?.CheckMutation();
            if (monoToSpiProfile.HasValue) throw new NotSupportedException("Owned-root scoping is separate from the experimental pilot.");
            if (runtime == null) throw new InvalidOperationException("Attach the explicit target camera before registering a finalized owned root.");
            var inner = runtime.RegisterOwnedRoot(consumerOwnedRoot, result, shaderReports);
            var registration = new LegacyShaderRegistration(this, inner);
            registrations.Add(registration);
            return registration;
        }

        internal LegacyShaderRegistration RegisterStockCameraMaterials(BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> reports, IReadOnlyList<Material> materials, int visibilityLayers)
        {
            CheckSharedMutation();
            if (runtime == null) throw new InvalidOperationException("Attach the target camera before publishing stock camera materials.");
            var inner = runtime.RegisterStockCameraMaterials(result, reports, materials, visibilityLayers);
            var registration = new LegacyShaderRegistration(this, inner);
            registrations.Add(registration);
            return registration;
        }

        internal LegacyShaderRegistration RegisterPreparedOwnedRoot(BundleConversionResult result, PreparedForwardRootPlan plan)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (runtime == null || monoToSpiProfile.HasValue) throw new NotSupportedException("Attach the ordinary shared camera before prepared role registration.");
            var registration = new LegacyShaderRegistration(this, runtime.RegisterPreparedOwnedRoot(result, plan));
            registrations.Add(registration); return registration;
        }

        internal LegacyShaderRegistration RegisterPreparedOwnedRoot(PreparedBundleSource source, PreparedForwardRootPlan plan)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (runtime == null || monoToSpiProfile.HasValue) throw new NotSupportedException("Attach the ordinary shared camera before prepared role registration.");
            var registration = new LegacyShaderRegistration(this, runtime.RegisterPreparedOwnedRoot(source, plan));
            registrations.Add(registration); return registration;
        }

        /// <summary>Appends one temporary feature to the camera's current renderer. Does not edit renderer data, quality or pipeline assets.</summary>
        /// <param name="camera">The only camera allowed to run this session's services.</param>
        /// <returns>A disposable installation. Dispose it before attaching a replacement camera or scene renderer.</returns>
        /// <remarks>Dispose on the creating thread outside rendering callbacks. An open or unknown pilot CPU scope rejects disposal before side effects.
        /// Public callback guards cannot detect whether every foreign end-context subscriber returned. The outside-callback rule remains the caller's obligation.</remarks>
        /// <exception cref="NotSupportedException">The pinned reflection contract or current renderer is unavailable.</exception>
        /// <exception cref="ArgumentException">The reserved bit collides with another scene renderer.</exception>
        public IDisposable Attach(Camera camera)
        {
            CheckAccess();
            runtime?.CheckMutation();
            var core = GetOrCreateCore(camera);
            var cameraSettings = camera.GetComponent<UniversalAdditionalCameraData>();
            var asset = (UniversalRenderPipelineAsset)UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var renderer = cameraSettings ? cameraSettings.scriptableRenderer : asset.GetRenderer(-1);
            try { return core.Attach(renderer); }
            catch
            {
                if (registrations.Count == 0 && core.Status.FeatureCount == 0) { core.Dispose(); runtime = null; }
                throw;
            }
        }

        /// <summary>Registers a caller-owned instantiated clone. Enables the marker only on owned copies of marker-bearing materials.</summary>
        /// <param name="consumerOwnedRoot">A clone loaded from result.BundleBytes, never a source asset or shared prefab.</param>
        /// <param name="result">The complete conversion for that bundle. Partial outputs require the explicit identity overload.</param>
        /// <returns>A reversible registration. Dispose before destroying the root or unloading its bundle.</returns>
        /// <exception cref="NotSupportedException">Services or native pass/keyword metadata cannot be fulfilled. The root is unchanged on rejection.</exception>
        /// <remarks>Automatic association is allowed only for identical report runtime contracts. Mixed contracts require the explicit identity overload.
        /// A no-service narrow output remains unchanged and is ready without claiming a serviced frame.
        /// Mixed geometry follows the ownership policy on the explicit Shader identity overload.</remarks>
        public LegacyShaderRegistration Register(GameObject consumerOwnedRoot, BundleConversionResult result)
            => Register(consumerOwnedRoot, result, null);

        /// <summary>Registers a clone using caller-established native Shader identities for mixed report contracts.</summary>
        /// <param name="consumerOwnedRoot">The caller-owned clone loaded from the conversion output.</param>
        /// <param name="result">The complete or partial conversion output.</param>
        /// <param name="shaderReports">Actual native shader objects mapped to converted reports in result; not names or assumed load-order/path-ID correspondence. Required for partial outputs and the experimental SPI profile, even with complete output. Omit unchanged shaders.</param>
        /// <returns>An owned, reversible registration.</returns>
        /// <remarks>Unchanged shaders receive no services. A supported mixed MeshRenderer temporarily retains non-routed slots on itself
        /// and moves routed slots to an owned identity-transform child MeshRenderer. Single-submesh overlays continue borrowing their original mesh.
        /// Readable meshes with exactly one material per Triangle submesh instead use two owned snapshots with exact original submesh descriptor subsets.
        /// This snapshot profile requires CPU-authoritative, immutable vertex/index data through disposal; GPU-only stream writes are unsupported.
        /// Unregister and re-register before changing vertex/index data or its layout.
        /// Cloned CPU stream bytes are verified once at registration; per-frame validation checks descriptors/layout/identity, not stream contents.
        /// Slot order and repetitions are preserved within each partition.
        /// This route supports only marker, camera-alias and single-pass ForwardBase requirements. Native lighting/probe/depth resources, property blocks,
        /// static/dynamic batching, material instancing, GPU Resident Drawer, lightmaps, additional streams, mesh LODs, LOD/sorting groups and custom sorting are rejected.
        /// The consumer must not mutate the borrowed mesh, material/Shader identities, or owned child, and must unregister before replacing material arrays.
        /// Visibility and bounds synchronize before native camera culling. Changes after that point reject service execution rather than using stale state.
        /// Disposal immediately deactivates and empties the child, then schedules its destruction. Its components can remain discoverable until Unity processes Destroy.
        /// Intact source partitions restore their complete original mesh and material assignments. Owned mesh snapshots are destroyed with the child.
        /// Cleanup records ownership conflicts and preserves a consumer's replacement mesh or material array,
        /// apart from restoring references to adapter-owned material copies before destroying those copies.
        /// The experimental SPI profile instead keeps the original array resident and uses one private same-Shader draw-local override.
        /// It accepts one renderer only, never creates a mixed partition, and requires immutable borrowed mesh, material and texture contents through successful disposal.</remarks>
        public LegacyShaderRegistration Register(GameObject consumerOwnedRoot, BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports)
        {
            CheckAccess();
            runtime?.CheckMutation();
            if (monoToSpiProfile.HasValue && (registrations.Count != 0 || shaderReports == null))
                throw new ArgumentException("The experimental pilot requires one exclusive registration and explicit native Shader-to-report identity, even for complete output.", nameof(shaderReports));
            if (!consumerOwnedRoot) throw new ArgumentNullException(nameof(consumerOwnedRoot));
            if (!CanSupport(result, out var reason)) throw new NotSupportedException(reason);
            if (result.IsPartial && shaderReports == null)
                throw new ArgumentException("Partial outputs require an explicit native Shader-to-report identity mapping.", nameof(shaderReports));
            CompatibilityRuntime.Registration inner = null;
            if (runtime != null) inner = runtime.Register(consumerOwnedRoot, result, shaderReports);
            else
            {
                if (result.RuntimeRequirements.Count != 0 || result.RuntimeBufferPlans.Count != 0)
                    throw new InvalidOperationException("Attach the target camera before registering a conversion requiring runtime services.");
                if (consumerOwnedRoot.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                    .Any(m => m && m.shader && m.shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid))
                    throw new NotSupportedException("Marker-bearing native materials have no reported runtime keyword service.");
            }
            var registration = new LegacyShaderRegistration(this, inner);
            registrations.Add(registration); return registration;
        }

        /// <summary>Explicit controlled-preview preflight for direct material reports in a real converted bundle. Defaults and full-result admission are unchanged.</summary>
        /// <remarks>Only reference-identical report members are accepted. Unselected reports and unchanged shaders are not claimed serviced.</remarks>
        public bool CanSupportPreviewReports(BundleConversionResult result, IEnumerable<ShaderConversionReport> reports, out string reason)
        {
            CheckAccess();
            if (result == null || !result.HasOutput) { reason = "A verified converted bundle output is required."; return false; }
            return CanSupportPreviewReportsCore(result.Shaders, reports, out reason);
        }

        /// <summary>Explicit controlled-preview preflight for direct material reports in a complete unadmitted graph.</summary>
        /// <remarks>The graph remains unadmitted. Retained Shader dependencies/fallbacks are not scheduled or claimed fulfilled by this route.</remarks>
        public bool CanSupportPreviewReports(OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> reports, out string reason)
        {
            CheckAccess();
            if (graph == null || !graph.HasArtifacts || graph.RuntimeAdmissionAllowed)
            { reason = "A complete explicitly unadmitted graph artifact pair is required for controlled preview."; return false; }
            return CanSupportPreviewReportsCore(graph.Shaders.Where(s => s.Report != null).Select(s => s.Report).ToArray(), reports, out reason);
        }

        /// <summary>Checks only explicitly mapped converted direct-material reports while retaining the complete bundle provenance.</summary>
        public bool CanSupportPreviewMapped(BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, out string reason)
            => CanSupportPreviewReports(result, shaderReports?.Values, out reason);
        /// <summary>Checks only explicitly mapped converted direct-material reports while retaining complete unadmitted graph provenance.</summary>
        public bool CanSupportPreviewMapped(OriginalUnadmittedShaderGraphResult graph, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, out string reason)
            => CanSupportPreviewReports(graph, shaderReports?.Values, out reason);

        private bool CanSupportPreviewReportsCore(IReadOnlyList<ShaderConversionReport> provenanceReports, IEnumerable<ShaderConversionReport> reports, out string reason)
        {
            reason = null;
            if (monoToSpiProfile.HasValue) { reason = "The isolated experimental pilot cannot accept controlled mapped-preview registration."; return false; }
            if (reports == null) { reason = "Explicit direct-material report selection is required."; return false; }
            var selected = reports.Distinct().ToArray();
            if (selected.Any(r => r == null || !provenanceReports.Contains(r)))
            { reason = "A selected report does not belong to the supplied real conversion provenance."; return false; }
            if (!SupportContract.ValidateReports(selected, out reason, nativeResources, enableOwnedUnlitMultipass, previewMapped: true)) return false;
            try { CompatibilityRuntime.ValidateEnvironment(); return true; }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
        }

        /// <summary>Explicitly registers only mapped direct-material reports from a real complete or partial conversion.</summary>
        /// <remarks>Attach first. Omit unchanged shaders. Other converted reports retain their original status and are not treated as executed services.
        /// Mixed partitions follow the geometry ownership policy on Register: multi-submesh snapshots require unregister/re-register before vertex/index data changes.</remarks>
        public LegacyShaderRegistration RegisterPreviewMapped(GameObject consumerOwnedRoot, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (!CanSupportPreviewMapped(result, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, result, result.Shaders, shaderReports);
        }

        /// <summary>Explicitly registers only mapped direct-material reports from an unadmitted graph, without changing graph admission.</summary>
        /// <remarks>Exact native Shader getter identities are required. Dependency closure metadata is retained and diagnosed as unexecuted.
        /// Required dependency/fallback pass execution, unsupported services and missing script behavior are not supplied by this route.
        /// Mixed partitions follow the geometry ownership policy on Register: multi-submesh snapshots require unregister/re-register before vertex/index data changes.</remarks>
        public LegacyShaderRegistration RegisterPreviewMapped(GameObject consumerOwnedRoot, OriginalUnadmittedShaderGraphResult graph,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (!CanSupportPreviewMapped(graph, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, graph, graph.Shaders.Where(s => s.Report != null).Select(s => s.Report).ToArray(), shaderReports);
        }
        /// <summary>Registers mapped graph users while handing exact native particle owners to the controlled preview runtime.</summary>
        /// <param name="consumerOwnedRoot">Borrowed complete clone; retain through both registration releases.</param>
        /// <param name="graph">Exact retained conversion graph.</param>
        /// <param name="shaderReports">Exact native original Shader identities and graph reports; shared companions remain included.</param>
        /// <param name="nativeTrailHandoff">Pinned None-mode trail owners and/or explicit Billboard body/trail owners. RequireRegistration must succeed before exposing the clone.</param>
        /// <returns>The reversible legacy companion registration; dispose it if controlled registration or handoff completion fails.</returns>
        /// <remarks>Mixed partitions follow the geometry ownership policy on Register; multi-submesh snapshots require immutable vertex/index data until disposal.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithNativeSchedulingHandoff(GameObject consumerOwnedRoot,
            OriginalUnadmittedShaderGraphResult graph, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewNativeSchedulingHandoff nativeTrailHandoff)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (nativeTrailHandoff == null) throw new ArgumentNullException(nameof(nativeTrailHandoff));
            if (!CanSupportPreviewMapped(graph, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, graph, graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray(), shaderReports, nativeTrailHandoff);
        }

        /// <summary>Registers mapped bundle users while handing whole dormant source-null renderers to the controlled owner.</summary>
        /// <param name="consumerOwnedRoot">Borrowed complete clone retained through both registration releases.</param>
        /// <param name="result">Exact retained complete or partial conversion provenance.</param>
        /// <param name="shaderReports">Exact native non-opaque Shader identities and their conversion reports.</param>
        /// <param name="dormantSourceNullHandoff">Caller-proven source-null owners. Complete RequireRegistration before exposing the clone.</param>
        /// <returns>The reversible legacy registration for remaining renderers.</returns>
        /// <remarks>Use on the creating Unity main thread outside rendering after Attach. No slots or draws are supplied
        /// for deferred owners. Shared Material/Shader users elsewhere retain their normal route. Mixed geometry follows Register's ownership policy.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithDormantSourceNullShaders(GameObject consumerOwnedRoot,
            BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (dormantSourceNullHandoff == null) throw new ArgumentNullException(nameof(dormantSourceNullHandoff));
            if (!CanSupportPreviewMapped(result, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, result, result.Shaders, shaderReports,
                dormantSourceNullHandoff: dormantSourceNullHandoff);
        }

        /// <summary>Registers mapped graph users while handing whole dormant source-null renderers to the controlled owner.</summary>
        /// <param name="consumerOwnedRoot">Borrowed complete clone retained through both registration releases.</param>
        /// <param name="graph">Exact retained unadmitted conversion graph; admission remains unchanged.</param>
        /// <param name="shaderReports">Exact native non-opaque Shader identities and their graph reports.</param>
        /// <param name="dormantSourceNullHandoff">Caller-proven source-null owners. Complete RequireRegistration before exposing the clone.</param>
        /// <param name="nativeTrailHandoff">Optional exact owner-kind native particle handoff; complete its RequireRegistration too.</param>
        /// <returns>The reversible legacy registration for remaining renderers.</returns>
        /// <remarks>Use on the creating Unity main thread outside rendering after Attach. No slots or draws are supplied
        /// for deferred owners. Shared Material/Shader users elsewhere retain their normal route. Mixed geometry follows Register's ownership policy.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithDormantSourceNullShaders(GameObject consumerOwnedRoot,
            OriginalUnadmittedShaderGraphResult graph, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff, PreviewNativeSchedulingHandoff nativeTrailHandoff = null)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (dormantSourceNullHandoff == null) throw new ArgumentNullException(nameof(dormantSourceNullHandoff));
            if (!CanSupportPreviewMapped(graph, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, graph, graph.Shaders.Where(shader => shader.Report != null)
                .Select(shader => shader.Report).ToArray(), shaderReports, nativeTrailHandoff, dormantSourceNullHandoff);
        }

        /// <summary>Registers mapped graph users while suppressing only exact source-proven TextMesh owners.</summary>
        /// <remarks>The graph must explicitly preserve Font records. Keep the typed owner alive through registration release.
        /// Shared Material/Shader users outside these exact text renderers retain their existing registration path.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithIgnoredTextOwners(GameObject consumerOwnedRoot,
            OriginalUnadmittedShaderGraphResult graph, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewIgnoredTextRendererRegistration ignoredTextOwners, PreviewNativeSchedulingHandoff nativeTrailHandoff = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (ignoredTextOwners == null) throw new ArgumentNullException(nameof(ignoredTextOwners));
            if (graph?.FontRecordsPreserved != true) throw new ArgumentException("Ignored text requires explicit successful Font-record preservation provenance.", nameof(graph));
            if (!CanSupportPreviewMapped(graph, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, graph, graph.Shaders.Where(shader => shader.Report != null)
                .Select(shader => shader.Report).ToArray(), shaderReports, nativeTrailHandoff, dormantSourceNullHandoff, ignoredTextOwners);
        }

        /// <summary>Registers graph companions while retaining exact certified no-geometry particle Material getters.</summary>
        /// <param name="consumerOwnedRoot">Borrowed complete clone retained through both registration releases.</param>
        /// <param name="graph">Exact retained conversion graph.</param>
        /// <param name="shaderReports">Exact native Shader/report associations, including shared drawable consumers.</param>
        /// <param name="noGeometryParticles">Explicit certified renderer partition. Complete RequireRegistration before exposure.</param>
        /// <param name="ignoredTextOwners">Existing exact ignored-text owner, or null.</param>
        /// <param name="nativeTrailHandoff">Existing disjoint native scheduling owner, or null.</param>
        /// <param name="dormantSourceNullHandoff">Existing dormant source-null owner, or null.</param>
        /// <returns>The reversible registration for remaining renderers; dispose it if controlled ownership fails.</returns>
        /// <exception cref="ArgumentNullException">The explicit handoff is unavailable.</exception>
        /// <exception cref="NotSupportedException">Conversion support or current owner proof is unavailable.</exception>
        /// <remarks>Use on the creating Unity main thread outside rendering after Attach. Other mapped overloads
        /// retain their original candidate selection. This overload supplies no no-geometry inputs or draws.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithNoGeometryParticles(GameObject consumerOwnedRoot,
            OriginalUnadmittedShaderGraphResult graph, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewNativeNoGeometryParticleHandoff noGeometryParticles, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            PreviewNativeSchedulingHandoff nativeTrailHandoff = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (noGeometryParticles == null) throw new ArgumentNullException(nameof(noGeometryParticles));
            if (!CanSupportPreviewMapped(graph, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, graph, graph.Shaders.Where(shader => shader.Report != null)
                .Select(shader => shader.Report).ToArray(), shaderReports, nativeTrailHandoff, dormantSourceNullHandoff, ignoredTextOwners, noGeometryParticles);
        }

        /// <summary>Registers bundle companions while retaining the explicit certified no-geometry renderer partition.</summary>
        /// <param name="consumerOwnedRoot">Borrowed complete clone retained through both registration releases.</param>
        /// <param name="result">Exact retained conversion provenance.</param>
        /// <param name="shaderReports">Exact native Shader/report associations; shared drawable users remain included.</param>
        /// <param name="noGeometryParticles">Explicit source-certified partition requiring controlled registration before exposure.</param>
        /// <param name="nativeTrailHandoff">Existing disjoint native scheduling owner, or null.</param>
        /// <param name="dormantSourceNullHandoff">Existing dormant source-null owner, or null.</param>
        /// <returns>The reversible companion registration; dispose it if handoff completion fails.</returns>
        /// <exception cref="ArgumentNullException">The explicit handoff is unavailable.</exception>
        /// <exception cref="NotSupportedException">Conversion support or current owner proof is unavailable.</exception>
        /// <remarks>Use on the creating Unity main thread outside rendering after Attach. Ordinary mapped overloads remain unchanged.</remarks>
        public LegacyShaderRegistration RegisterPreviewMappedWithNoGeometryParticles(GameObject consumerOwnedRoot,
            BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports,
            PreviewNativeNoGeometryParticleHandoff noGeometryParticles, PreviewNativeSchedulingHandoff nativeTrailHandoff = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            CheckAccess(); runtime?.CheckMutation();
            if (noGeometryParticles == null) throw new ArgumentNullException(nameof(noGeometryParticles));
            if (!CanSupportPreviewMapped(result, shaderReports, out var reason)) throw new NotSupportedException(reason);
            return RegisterPreviewMappedCore(consumerOwnedRoot, result, result.Shaders, shaderReports,
                nativeTrailHandoff, dormantSourceNullHandoff, noGeometryParticles: noGeometryParticles);
        }

        private LegacyShaderRegistration RegisterPreviewMappedCore(GameObject root, object provenance, IReadOnlyList<ShaderConversionReport> reports,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping, PreviewNativeSchedulingHandoff nativeTrailHandoff = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            PreviewNativeNoGeometryParticleHandoff noGeometryParticles = null)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            if (runtime == null) throw new InvalidOperationException("Attach the controlled-preview target camera before mapped registration.");
            if (mapping.Any(p => !p.Key)) throw new ArgumentException("Mapped Shader identities must be actual live native objects.", nameof(mapping));
            if (dormantSourceNullHandoff != null && dormantSourceNullHandoff.OpaqueShaders.Any(mapping.ContainsKey))
                throw new ArgumentException("An opaque source-null Shader cannot have a legacy conversion report association.");
            var inner = runtime.RegisterPreviewMapped(root, provenance, reports, mapping, nativeTrailHandoff, dormantSourceNullHandoff, ignoredTextOwners, noGeometryParticles);
            var registration = new LegacyShaderRegistration(this, inner); registrations.Add(registration); return registration;
        }

        /// <summary>Returns a detached snapshot of primitive values, dictionaries and arrays. Payload digests are calculated only when requested.</summary>
        /// <remarks>FrameCount counts completed opaque and transparent camera phases. CPU payload/digest evidence proves submitted ABI bytes, not GPU program or rendered-image correctness.
        /// No Unity objects are placed in this snapshot. NoMarkerMaterialSelectedRuntimeNoService is not a claim that bundle-wide services executed.</remarks>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckAccess();
            var result = runtime == null ? new Dictionary<string, object>
            {
                ["FrameCount"] = 0, ["LastError"] = null, ["FeatureAttached"] = false,
                ["Aliases"] = new Dictionary<string, object>(), ["Depth"] = null
            } : runtime.GetDiagnostics().ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            result["Registrations"] = registrations.Select(r => r.GetDiagnostics()).ToArray();
            return result;
        }

        internal CompatibilityRuntime GetOrCreateCore(Camera camera)
        {
            CheckAccess();
            if (runtime == null) runtime = new CompatibilityRuntime(camera, reservedBit, nativeResources, enableOwnedUnlitMultipass,
                monoToSpiProfile, destructionQueued, stockInputsOnly: reservedBit == 0);
            else runtime.SetCamera(camera);
            return runtime;
        }
        internal CompatibilityRuntime BorrowAttachedCore(Camera camera)
        {
            CheckAccess();
            if (runtime == null || !ReferenceEquals(camera, runtime.TargetCamera))
                throw new NotSupportedException("The companion needs its parent's exact attached camera reservation.");
            return runtime;
        }
        internal void Remove(LegacyShaderRegistration registration) { CheckAccess(); registrations.Remove(registration); }
        internal void CheckAccess()
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Use the creating Unity main thread.");
            if (disposed) throw new ObjectDisposedException(nameof(LegacyShaderRuntime));
        }

        /// <summary>Restores owned material/layer changes, detaches owned features and disposes owned resources. Idempotent.</summary>
        /// <remarks>Use the creating thread outside rendering callbacks. The experimental pilot rejects an open or unknown CPU scope before any teardown.
        /// Successful pilot disposal invalidates future draws and schedules ordinary Unity destruction of the private material. It does not wait for GPU idle.
        /// Keep borrowed assets alive until disposal succeeds and all other users release them. Diagnostic readback sources and storage have separate lifetimes.</remarks>
        public void Dispose()
        {
            if (disposed) return;
            CheckAccess();
            runtime?.CheckMutation();
            foreach (var registration in registrations.ToArray()) registration.Dispose();
            runtime?.Dispose(); runtime = null; disposed = true;
        }
    }

    /// <summary>A reversible registration of consumer-owned clone renderers, with service-execution diagnostics.</summary>
    public sealed class LegacyShaderRegistration : IDisposable
    {
        private readonly LegacyShaderRuntime owner;
        private readonly CompatibilityRuntime.Registration inner;
        private bool disposed;
        internal LegacyShaderRegistration(LegacyShaderRuntime owner, CompatibilityRuntime.Registration inner) { this.owner = owner; this.inner = inner; }

        /// <summary>True for a no-service registration, or after all required camera services executed successfully in the current or immediately preceding Unity frame.</summary>
        /// <remarks>The one-frame allowance permits checks during Update, before the camera renders. The attached camera must still be active.
        /// This is not evidence of visual or GPU-program correctness. A culled/empty renderer list still executes service bindings.
        /// The experimental pilot additionally requires closed observed camera scheduling, checks live ownership on access, and clears readiness on a known invalid state.
        /// It does not witness GPU completion or context submission after an unrelated graph failure.</remarks>
        public bool IsReady => !disposed && (inner == null || inner.IsReady);

        internal void QuarantineOwnedRoot(Exception failure) => inner?.QuarantineOwnedRoot(failure);
        internal void SetPreparedValidationState(PreparedRegistrationValidation validation) => inner?.SetPreparedValidationState(validation);
        internal Material BorrowStockCameraMaterial(Material material) => inner.BorrowStockCameraMaterial(material);
        internal bool IsExperimentalPilot => inner?.IsExperimentalPilot == true;
        internal bool IsQuarantinedOwnedRoot => inner?.IsQuarantinedOwnedRoot == true;
        /// <summary>Runtime failure text or a disposed-registration reason. The experimental pilot also supplies an actionable waiting/suspended reason.</summary>
        public string Error => disposed ? "Registration is disposed." : inner?.Error;
        /// <summary>Number of owned marker-material copies, including the experimental nonresident draw-local copy.</summary>
        public int AppliedMaterialCount => inner?.MaterialCopyCount ?? 0;
        /// <summary>Successful camera frames servicing this registration. Zero for NoMarkerMaterialSelectedRuntimeNoService.</summary>
        public int BoundFrameCount => inner?.BoundFrameCount ?? 0;
        /// <summary>Registered renderers containing at least one verified single ForwardBase pass.</summary>
        public int LegacyPassRendererCount => inner?.LegacyPassRendererCount ?? 0;

        internal IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["IsReady"] = IsReady, ["Error"] = Error, ["AppliedMaterialCount"] = AppliedMaterialCount,
            ["BoundFrameCount"] = BoundFrameCount, ["LegacyPassRendererCount"] = LegacyPassRendererCount,
            ["ControlledMappedPreview"] = inner?.PreviewProvenance != null, ["DeferredPreviewRequirements"] = inner?.DeferredPreviewRequirements ?? new string[0],
            ["ServiceState"] = disposed ? "Disposed" : inner?.PilotServiceState ?? (inner == null || !inner.NeedsFrameService ? "NoMarkerMaterialSelectedRuntimeNoService" : Error != null ? "Failed" : IsReady ? "Executed" : "AwaitingCameraFrame")
        };

        /// <summary>Restores adapter-owned material slots and removes only its reserved rendering-layer bit. Does not destroy the root.</summary>
        /// <remarks>Owned mixed-renderer children become inactive and lose their material and mesh references immediately. Unity destroys them at its deferred destruction point.
        /// Intact multi-submesh source mesh assignments are restored before owned mesh snapshots are destroyed.
        /// A replaced consumer material array or mesh assignment is not overwritten. GetDiagnostics records that ownership conflict.
        /// For the experimental SPI profile, the array is never assigned or restored. Disposal invalidates future generations, removes only its added bit,
        /// and schedules Object.Destroy for its private copy. Use the creating thread outside all rendering callbacks.
        /// An open or unknown pilot CPU scope rejects before mutation and retains ownership. Public events do not detect all foreign callback lifetimes.
        /// Keep the mesh, original material, Shader, textures, bundle and dependencies immutable and alive until disposal succeeds.
        /// Do not unload assets still used by another clone, draw producer or readback. Disposal is not a GPU-idle or readback-completion receipt.</remarks>
        public void Dispose()
        {
            if (disposed) return;
            owner.CheckAccess(); inner?.Dispose(); owner.Remove(this); disposed = true;
        }
    }
}
