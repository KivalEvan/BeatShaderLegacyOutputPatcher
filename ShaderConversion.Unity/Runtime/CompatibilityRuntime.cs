using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Owns compatibility materials and camera buffers for registrations in one camera scope.</summary>
    /// <remarks>All methods, registration disposal and installation disposal must run on the creating Unity main thread, outside rendering callbacks.
    /// The caller reserves one rendering-layer bit unused by unowned geometry in this runtime's scheduled pass domain. No shader names select behavior.</remarks>
    internal sealed partial class CompatibilityRuntime : IDisposable
    {
        private static readonly HashSet<uint> ClaimedMasks = new HashSet<uint>();
        private static readonly Dictionary<Renderer, CompatibilityRuntime> ClaimedRenderers = new Dictionary<Renderer, CompatibilityRuntime>();
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly List<Registration> registrations = new List<Registration>();
        private readonly List<Installation> installations = new List<Installation>();
        private readonly HashSet<LegacyShaderRendererFeature> boundFeatures = new HashSet<LegacyShaderRendererFeature>();
        private readonly CameraBindings cameraBindings = new CameraBindings();
        private readonly INativeShaderResources nativeResources;
        private readonly bool enableOwnedUnlitMultipass;
        private readonly MonoToSpiRuntimeProfile? monoToSpiProfile;
        private readonly Action<Object> destructionQueued;
        private readonly bool ordinaryCameraSet;
        internal MonoToSpiPilot Pilot { get; }
        private RuntimeBufferPlan[] activeCameraPlans = Array.Empty<RuntimeBufferPlan>();
        private ShaderRuntimeRequirement[] nativeRequirements = Array.Empty<ShaderRuntimeRequirement>();
        private readonly List<RuntimeBufferPlan> cameraPlanScratch = new List<RuntimeBufferPlan>();
        private readonly List<ShaderRuntimeRequirement> nativeRequirementScratch = new List<ShaderRuntimeRequirement>();
        private readonly HashSet<string> cameraPlanNames = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> nativeRequirementKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<ShaderTagId> forwardBaseDrawTags = new List<ShaderTagId>();
        private readonly HashSet<string> forwardBaseTagNames = new HashSet<string>(StringComparer.Ordinal);
        private OwnedUnlitMultipass.DrawSchedule ownedMultipass;
        private List<Material> ownedMultipassMaterials;
        private PerObjectData perObjectFlags;
        private bool requiresNonInstancedDraw;
        private readonly Dictionary<Shader, bool> reservationPassEligibility = new Dictionary<Shader, bool>();
        private readonly List<Material> reservationMaterials = new List<Material>();
        private bool disposed;
        private bool rendering;
        private bool targetHasBound;
        private bool changingRegistration;
        private bool partitionCallbackAttached;
        private int quarantinedOwnedRootCount;
        private int partitionsPreparedFrame = -1;
        private Exception partitionFailure;
        private readonly List<string> partitionOwnershipConflicts = new List<string>();

        /// <summary>Creates a camera-scoped runtime with one reserved bit unused by unowned geometry eligible for its scheduled pass domain.</summary>
        /// <exception cref="ArgumentException">Camera is missing, or the bit is invalid, claimed, or used by a live scene renderer.</exception>
        /// <exception cref="NotSupportedException">The runtime is not the pinned Unity/URP D3D11 RenderGraph target.</exception>
        public CompatibilityRuntime(Camera camera, uint reservedRenderingLayerMask, INativeShaderResources nativeResources, bool enableOwnedUnlitMultipass = false,
            MonoToSpiRuntimeProfile? profile = null, Action<Object> destructionQueued = null, bool ordinaryCameraSet = false,
            bool stockInputsOnly = false)
        {
            if (!camera) throw new ArgumentException("A live target camera is required.", nameof(camera));
            if (stockInputsOnly)
            {
                if (reservedRenderingLayerMask != 0 || profile.HasValue || ordinaryCameraSet || enableOwnedUnlitMultipass)
                    throw new ArgumentException("An inputs-only camera starts without any draw ownership.", nameof(stockInputsOnly));
            }
            else ValidateDrawLayerBit(reservedRenderingLayerMask, nameof(reservedRenderingLayerMask));
            TargetCamera = camera;
            this.nativeResources = nativeResources;
            this.enableOwnedUnlitMultipass = enableOwnedUnlitMultipass;
            monoToSpiProfile = profile;
            this.destructionQueued = destructionQueued;
            this.ordinaryCameraSet = ordinaryCameraSet;
            ValidateEnvironment();
            if (profile.HasValue) MonoToSpiPilot.ValidateEnvironment();
            if (!stockInputsOnly) ClaimDrawLayer(reservedRenderingLayerMask);
            if (profile.HasValue) Pilot = new MonoToSpiPilot(this);
        }

        internal static bool IsRenderingLayerClaimed(uint bit) => ClaimedMasks.Contains(bit);

        private static void ValidateDrawLayerBit(uint bit, string parameter)
        {
            if (bit == 0 || (bit & (bit - 1)) != 0)
                throw new ArgumentException("Reserve exactly one rendering-layer bit.", parameter);
        }

        private void ClaimDrawLayer(uint bit)
        {
            if (ClaimedMasks.Contains(bit)) throw new ArgumentException("This rendering-layer bit is already owned by another compatibility session.");
            ValidateLayerReservation(bit);
            ClaimedMasks.Add(bit);
            ReservedRenderingLayerMask = bit;
        }

        internal void ReserveDrawLayer(uint bit)
        {
            CheckAccess();
            if (ReservedRenderingLayerMask != 0) throw new InvalidOperationException("This camera already owns a draw layer.");
            ValidateDrawLayerBit(bit, nameof(bit));
            ClaimDrawLayer(bit);
        }

        private void ClaimRenderers(IEnumerable<Renderer> values)
        {
            var candidates = values.ToArray();
            if (candidates.Any(renderer => ClaimedRenderers.ContainsKey(renderer)))
                throw new ArgumentException("A renderer is already owned by another compatibility registration.");
            foreach (var renderer in candidates) ClaimedRenderers.Add(renderer, this);
        }

        private void ReleaseRenderers(IEnumerable<Renderer> values)
        {
            foreach (var renderer in values)
                if (!ReferenceEquals(renderer, null) && ClaimedRenderers.TryGetValue(renderer, out var owner) && owner == this)
                    ClaimedRenderers.Remove(renderer);
        }

        internal void DestroyOwnedObject(Object value)
        {
            if (!value) return;
            destructionQueued?.Invoke(value);
            Object.Destroy(value);
        }

        /// <summary>The only camera for which this runtime binds aliases and schedules legacy passes. Not owned.</summary>
        public Camera TargetCamera { get; private set; }
        /// <summary>The caller-reserved bit, ORed into registered renderers without removing their original bits.</summary>
        public uint ReservedRenderingLayerMask { get; private set; }
        /// <summary>Diagnostics of actual RenderGraph execution, not a claim of visual or stereo correctness.</summary>
        public CompatibilityRuntimeStatus Status { get; } = new CompatibilityRuntimeStatus();

        internal void SetCamera(Camera camera)
        {
            CheckAccess();
            if (!camera) throw new ArgumentException("A live target camera is required.", nameof(camera));
            if (boundFeatures.Count != 0 || installations.Count != 0) throw new InvalidOperationException("Dispose the previous camera attachment before reattaching.");
            if (camera == TargetCamera) return;
            if (Pilot != null && registrations.Count != 0) throw new InvalidOperationException("Dispose the pilot registration before replacing its attached camera.");
            cameraBindings.Dispose(); Status.BufferCount = 0; Status.DepthDescriptor = null;
            RefreshCameraLabel();
            targetHasBound = false;
            Status.LastSuccessfulFrame = -1; Status.LastNativeResourceFrame = -1; Status.LastError = null; TargetCamera = camera;
        }

        /// <summary>Checks the entire result against implemented services and exact buffer profiles, without creating resources.</summary>
        /// <remarks>Native material/pass identity, depth queue restrictions, and active per-frame resources are checked later.
        /// A true result is a capability preflight, not evidence that a frame rendered.</remarks>
        public bool CanSupport(BundleConversionResult result, out string reason)
        {
            CheckAccess();
            if (!SupportContract.Validate(result, out reason, nativeResources, enableOwnedUnlitMultipass, monoToSpiProfile)) return false;
            try { ValidateEnvironment(); return true; }
            catch (NotSupportedException error) { reason = error.Message; return false; }
        }

        /// <summary>Registers renderers below a caller-owned clone, including inactive children. Does not instantiate or load assets.</summary>
        /// <param name="root">A clone loaded from the supplied successful conversion output; never a source asset.</param>
        /// <param name="result">The conversion result for that clone's bundle.</param>
        /// <param name="shaderReports">Optional identity mapping. Required for partial outputs or when shader reports have different runtime contracts.
        /// Keys must be actual loaded Shader objects, and values must be reports belonging to result. Never build this mapping from names or load order.</param>
        /// <returns>An owned registration. Dispose before destroying the clone or unloading its bundle.</returns>
        /// <remarks>Mixed material partitions follow the geometry ownership policy on the renderer-list overload.</remarks>
        public Registration Register(GameObject root, BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports = null)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            if (Pilot != null)
            {
                CheckAccess();
                // CanvasRenderer is not a Renderer and would otherwise escape the one-renderer check.
                if (root.GetComponentsInChildren<CanvasRenderer>(true).Length != 0)
                    throw new NotSupportedException("The experimental SPI root cannot contain CanvasRenderers; only its single verified MeshRenderer is admitted.");
            }
            return Register(root.GetComponentsInChildren<Renderer>(true), result, shaderReports);
        }

        /// <summary>Registers caller-owned clone renderers. Duplicate or already registered renderers are rejected.</summary>
        /// <remarks>Only materials whose native keyword space contains the compatibility marker are copied and enabled.
        /// Narrow-rule materials without the marker remain the exact original material objects. Mixed single-submesh overlays borrow their original mesh.
        /// Readable mixed meshes with exactly one material per Triangle submesh use two owned mesh snapshots with exact original descriptor subsets.
        /// That snapshot profile requires CPU-authoritative immutable geometry; GPU-only writes are unsupported. Unregister and re-register before changing
        /// vertex or index data, descriptors or stream layout; stream writes are not monitored per frame.
        /// Disposal restores intact original mesh/material assignments and destroys the snapshots. Consumer replacements are preserved and diagnosed.
        /// Unsupported registration changes nothing.</remarks>
        public Registration Register(IEnumerable<Renderer> renderers, BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports = null)
        {
            CheckAccess();
            if (Pilot != null && registrations.Count != 0) throw new InvalidOperationException("The pilot runtime permits one registration and no other service profile.");
            if (!CanSupport(result, out var reason)) throw new NotSupportedException(reason);
            if (renderers == null) throw new ArgumentNullException(nameof(renderers));
            var list = renderers.ToArray();
            return RegisterCore(list, result, shaderReports);
        }

        internal Registration RegisterOwnedRoot(GameObject root, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports)
        {
            CheckAccess();
            if (Pilot != null) throw new NotSupportedException("Owned-root scoping is separate from the experimental pilot.");
            var scope = OwnedRootShaderScope.Capture(root, result, shaderReports);
            if (!root.scene.IsValid()) throw new ArgumentException("Register a finalized scene clone, never a cached prefab.", nameof(root));
            ValidateEnvironment();
            if (!SupportContract.ValidateReports(scope.Reports, out var reason, nativeResources, enableOwnedUnlitMultipass))
                throw new NotSupportedException(reason);
            return RegisterCore(scope.Renderers, result, scope.Mapping, scope);
        }

        internal Registration RegisterStockCameraMaterials(BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, IReadOnlyList<Material> materials, int visibilityLayers)
        {
            CheckAccess();
            ValidateEnvironment();
            if (Pilot != null || ordinaryCameraSet)
                throw new NotSupportedException("Stock material service requires a single-camera attachment.");
            if (materials == null || materials.Count == 0)
                throw new ArgumentException("Supply the exact source Materials that need camera inputs.", nameof(materials));
            if (visibilityLayers == 0 || (TargetCamera.cullingMask & visibilityLayers) != visibilityLayers)
                throw new ArgumentException("The camera must see every layer on which the prepared materials will be used.", nameof(visibilityLayers));
            var mapping = OwnedRootShaderScope.CaptureReportMapping(result, shaderReports);
            var sources = new Material[materials.Count];
            var sourceSet = new HashSet<Material>();
            var reports = new HashSet<ShaderConversionReport>();
            for (int i = 0; i < sources.Length; i++)
            {
                var source = materials[i];
                if (!source || !source.shader || !sourceSet.Add(source) || !mapping.TryGetValue(source.shader, out var report))
                    throw new ArgumentException("Every source must be live, distinct and mapped to its exact conversion report.", nameof(materials));
                if (!SupportContract.ValidateStockCameraReport(report, out bool requiresDepth, out var error))
                    throw new NotSupportedException(error);
                if (requiresDepth && (source.renderQueue <= RenderQueueRange.opaque.upperBound || source.HasProperty(UrpCameraDepthFrame.TextureId)))
                    throw new NotSupportedException("Pooled camera depth needs a transparent material that does not override the global depth texture.");
                if (report.NativeUrpCamera?.RequiresPreTransparentDepth == true
                    && source.renderQueue > RenderQueueRange.transparent.upperBound)
                    throw new NotSupportedException("Native camera depth requires the stock transparent queue interval.");
                sources[i] = source;
                reports.Add(report);
            }
            if (!SupportContract.ValidateReports(reports, out var reason))
                throw new NotSupportedException(reason);
            foreach (var camera in Resources.FindObjectsOfTypeAll<Camera>())
                if (camera && camera != TargetCamera && camera.gameObject.scene.IsValid() && camera.isActiveAndEnabled
                    && (camera.cullingMask & visibilityLayers) != 0)
                    throw new NotSupportedException("Another active camera can see a layer reserved for the prepared stock materials.");
            // Reuse existing camera input aggregation and stock draw timing. A pool contributes no renderer work.
            return RegisterCore(Array.Empty<Renderer>(), result, mapping, stockCameraMaterials: sources);
        }

        internal Registration RegisterPreparedOwnedRoot(BundleConversionResult result, PreparedForwardRootPlan plan)
        {
            if (result == null || !result.HasOutput) throw new NotSupportedException("Prepared result registration requires a genuine verified conversion output.");
            if (plan?.Scope.PreparedSource != null)
            {
                if (!ReferenceEquals(plan.Scope.PreparedSource.Conversion, result))
                    throw new NotSupportedException("The prepared plan belongs to another genuine conversion.");
                return RegisterPreparedOwnedRoot(plan.Scope.PreparedSource, plan);
            }
            if (plan == null || !ReferenceEquals(plan.Scope.SourceIdentity, result))
                throw new NotSupportedException("The prepared plan belongs to another complete source identity.");
            CheckAccess(); ValidateEnvironment();
            if (Pilot != null || !plan.Scope.Root.scene.IsValid()) throw new NotSupportedException("Prepared roles require an ordinary owned scene root.");
            if (!SupportContract.ValidateReports(plan.LegacyReports, out var reason, nativeResources, retainedCameraRoles: plan.RetainedCameraRoles, ordinaryCameraShaders: plan.OrdinaryCompanions)) throw new NotSupportedException(reason);
            return RegisterCore(plan.Scope.Renderers, result, plan.Scope.Mapping, plan.Scope, plan);
        }

        internal Registration RegisterPreparedOwnedRoot(PreparedBundleSource source, PreparedForwardRootPlan plan)
        {
            CheckAccess(); ValidateEnvironment();
            if (source == null || plan == null || !ReferenceEquals(plan.Scope.SourceIdentity, source.Identity))
                throw new NotSupportedException("Prepared roles require their exact non-null source identity and instance plan.");
            if (Pilot != null || !plan.Scope.Root.scene.IsValid()) throw new NotSupportedException("Prepared roles require an ordinary owned scene root.");
            if (!SupportContract.ValidateReports(plan.LegacyReports, out var reason, nativeResources, retainedCameraRoles: plan.RetainedCameraRoles, ordinaryCameraShaders: plan.OrdinaryCompanions))
                throw new NotSupportedException(reason);
            return RegisterCore(plan.Scope.Renderers, source.Conversion, plan.Scope.Mapping, plan.Scope, plan, preparedSource: source);
        }

        private Registration RegisterCore(Renderer[] list, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaderReports, OwnedRootShaderScope ownedRootScope = null,
            PreparedForwardRootPlan preparedPlan = null, LoadedCurrentUrpForwardBundle ordinaryBundle = null, PreparedBundleSource preparedSource = null,
            Material[] stockCameraMaterials = null)
        {
            if (list.Any(r => !r) || list.Distinct().Count() != list.Length) throw new ArgumentException("Renderers must be live and unique.", "renderers");
            // Every registered source and partition proxy already has an exact claim.
            // Only quarantined roots extend ownership to unclaimed descendants.
            foreach (var renderer in list)
                if (ClaimedRenderers.TryGetValue(renderer, out var owner) && owner == this
                    || quarantinedOwnedRootCount != 0 && OwnsQuarantinedRenderer(renderer))
                    throw new ArgumentException("A renderer is already registered.", "renderers");
            if (stockCameraMaterials == null)
            {
                ValidateLayerReservation(ReservedRenderingLayerMask, pendingCurrentOwners: preparedPlan?.CurrentRenderers,
                    pendingDormantOwners: preparedPlan?.DormantStaticDescendants,
                    pendingOrdinaryPass: preparedPlan?.OrdinaryCompanions != null || preparedPlan?.NativeOverlays != null);
                ClaimRenderers(list);
            }
            Registration registration;
            changingRegistration = true;
            try { registration = new Registration(this, list, result, shaderReports, ownedRootScope: ownedRootScope, preparedPlan: preparedPlan, ordinaryBundle: ordinaryBundle, preparedSource: preparedSource, stockCameraMaterials: stockCameraMaterials); }
            catch { ReleaseRenderers(list); throw; }
            finally { changingRegistration = false; }
            registrations.Add(registration);
            RefreshCounts();
            Status.LastSuccessfulFrame = -1;
            return registration;
        }

        internal Registration RegisterPreviewMapped(GameObject root, object provenance, IReadOnlyList<ShaderConversionReport> provenanceReports,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping, PreviewNativeSchedulingHandoff nativeTrailHandoff = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            PreviewNativeNoGeometryParticleHandoff noGeometryParticles = null)
        {
            CheckAccess();
            if (Pilot != null) throw new NotSupportedException("The isolated pilot cannot share the controlled mapped preview route.");
            if (!root) throw new ArgumentNullException(nameof(root));
            nativeTrailHandoff?.ValidatePending(root);
            dormantSourceNullHandoff?.ValidatePending(root);
            noGeometryParticles?.ValidatePending(root);
            // Exact native particle handoffs own these renderer identities.
            // Shared Shader/Material users elsewhere keep their existing owners.
            var candidates = root.GetComponentsInChildren<Renderer>(true);
            if (ignoredTextOwners != null) candidates = ignoredTextOwners.FilterCandidates(root, candidates);
            var list = candidates.Where(r => nativeTrailHandoff?.OwnsSoleActiveTrail(r) != true
                && nativeTrailHandoff?.OwnsBillboardBodyAndTrail(r) != true
                && dormantSourceNullHandoff?.ContainsRenderer(r) != true
                && noGeometryParticles?.Owns(r) != true
                && r.sharedMaterials.Any(m => m && m.shader && mapping.ContainsKey(m.shader))).ToArray();
            if (list.Any(r => registrations.Any(registration => registration.Contains(r)))) throw new ArgumentException("A renderer is already registered.");
            ValidateLayerReservation(ReservedRenderingLayerMask, ignoredTextOwners);
            ClaimRenderers(list);
            Registration registration;
            changingRegistration = true;
            try { registration = new Registration(this, list, null, mapping, provenanceReports, provenance, root, ignoredTextOwners); }
            catch { ReleaseRenderers(list); throw; }
            finally { changingRegistration = false; }
            registrations.Add(registration); RefreshCounts(); Status.LastSuccessfulFrame = -1;
            return registration;
        }

        /// <summary>Appends an owned temporary feature to an already-created renderer, without editing renderer data or pipeline assets.</summary>
        /// <remarks>The reflection contract is pinned to Unity 6000.3.19f1 / URP 17.3. Dispose the old installation before attaching a replacement scene renderer.
        /// Existing features retain their order. Duplicate installation in the same runtime is rejected.</remarks>
        public IDisposable Attach(ScriptableRenderer renderer)
        {
            CheckAccess();
            if (renderer == null) throw new ArgumentNullException(nameof(renderer));
            ValidateEnvironment();
            if (ReservedRenderingLayerMask != 0) ValidateLayerReservation(ReservedRenderingLayerMask);
            PinnedUrpContract.ValidateRenderer(renderer, false);
            if (installations.Count != 0 || boundFeatures.Count != 0) throw new InvalidOperationException("Detach the existing feature before attaching another renderer.");
            var features = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(renderer);
            if (features == null) throw new NotSupportedException("The active renderer feature list is unavailable.");
            Pilot?.ValidateAttachment(renderer, null);
            var feature = ScriptableObject.CreateInstance<LegacyShaderRendererFeature>();
            feature.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                feature.BindCore(this); feature.Create(); feature.SetActive(true);
                features.Add(feature);
                var installation = new Installation(this, features, feature);
                installations.Add(installation); RefreshCounts();
                return installation;
            }
            catch { feature.UnbindCore(this); feature.Dispose(); DestroyOwnedObject(feature); throw; }
        }

        internal void AddFeature(LegacyShaderRendererFeature feature)
        {
            CheckAccess();
            if (boundFeatures.Count != 0 && !boundFeatures.Contains(feature)) throw new InvalidOperationException("A runtime may bind only one renderer feature at a time.");
            if (Pilot != null)
            {
                var settings = TargetCamera.GetComponent<UniversalAdditionalCameraData>();
                var renderer = settings ? settings.scriptableRenderer : null;
                Pilot.ValidateAttachment(renderer, feature);
                Pilot.FeatureChanged(renderer, feature);
            }
            boundFeatures.Add(feature); RefreshCounts();
        }

        internal void RemoveFeature(LegacyShaderRendererFeature feature)
        {
            if (Pilot != null) { CheckAccess(); Pilot.FeatureChanged(null, null); }
            boundFeatures.Remove(feature); RefreshCounts(); Status.LastSuccessfulFrame = -1;
            foreach (var partition in Partitions) partition.Disable();
            partitionsPreparedFrame = -1;
        }

        private IEnumerable<Registration> DrawingRegistrations => quarantinedOwnedRootCount == 0 ? registrations
            : registrations.Where(registration => !registration.IsQuarantinedOwnedRoot);

        private bool AnyDrawingRegistration(Predicate<Registration> predicate)
        {
            if (quarantinedOwnedRootCount == 0) return registrations.Exists(predicate);
            foreach (var registration in registrations)
                if (!registration.IsQuarantinedOwnedRoot && predicate(registration)) return true;
            return false;
        }

        internal bool Matches(Camera camera) => !disposed && TargetCamera && camera == TargetCamera
            && AnyDrawingRegistration(static r => r.NeedsFrameService);
        internal bool RequiresDepth => AnyDrawingRegistration(static r => r.RequiresDepth);
        internal bool RequiresProjectedDepth => AnyDrawingRegistration(static r => r.RequiresProjectedDepth);
        internal void RequireNoManualTransparentForStock(Camera target)
        {
            if (disposed || target != TargetCamera) return;
            if (Pilot != null) throw new NotSupportedException("The pilot has no transparent stock composition proof.");
            foreach (var registration in DrawingRegistrations) registration.RequireNoManualTransparentForStock();
        }
        internal bool HasForwardBase => AnyDrawingRegistration(static r => r.PassTags.Count != 0);
        internal bool HasOwnedMultipass => ownedMultipass != null;
        internal IEnumerable<string> PassTags => DrawingRegistrations.SelectMany(r => r.PassTags).Distinct(StringComparer.Ordinal);

        // RenderingUtils copies these values into DrawingSettings synchronously.
        // No RenderGraph pass or renderer list retains the mutable publication list.
        internal DrawingSettings CreateForwardBaseDrawingSettings(UniversalRenderingData rendering,
            UniversalCameraData camera, UniversalLightData lights, SortingCriteria sorting)
            => RenderingUtils.CreateDrawingSettings(forwardBaseDrawTags, rendering, camera, lights, sorting);
        private IEnumerable<MixedMaterialPartition> Partitions => DrawingRegistrations.SelectMany(r => r.Partitions);

        private bool HasPartitions
        {
            get
            {
                foreach (var registration in registrations)
                    if (!registration.IsQuarantinedOwnedRoot && registration.Partitions.Count != 0) return true;
                return false;
            }
        }

        private bool CanSeePartition(Camera camera)
        {
            int mask = camera.cullingMask;
            foreach (var registration in registrations)
            {
                if (registration.IsQuarantinedOwnedRoot) continue;
                foreach (var partition in registration.Partitions)
                    if (partition.Source && (mask & (1 << partition.Source.gameObject.layer)) != 0) return true;
            }
            return false;
        }

        private void PreparePartitions(ScriptableRenderContext context, Camera camera)
        {
            if (disposed) return;
            try { ValidateIgnoredTextOwners(); }
            catch (NotSupportedException failure) { FrameFailed(failure); return; }
            var retainedLights = camera == TargetCamera && AnyDrawingRegistration(static registration => registration.HasRetainedCamera)
                ? OriginalShadowDemandScope.SnapshotActiveSceneLights() : default;
            foreach (var registration in registrations)
            {
                registration.PrepareDormantDescendantsBeforeCull(camera);
                registration.PrepareRetainedBeforeCull(camera, retainedLights);
                registration.PrepareShaderSelections(camera);
            }
            if (!HasPartitions) return;
            if (camera != TargetCamera)
            {
                if (camera && CanSeePartition(camera))
                    FrameFailed(new NotSupportedException("Another rendering camera can see a mixed partition's layer. Keep the clone visible only to the attached camera."));
                return;
            }
            partitionsPreparedFrame = -1; partitionFailure = null;
            rendering = true;
            try
            {
                if (changingRegistration) throw new NotSupportedException("A camera cannot prepare mixed partitions during registration or cleanup callbacks.");
                if (boundFeatures.Count != 1) throw new NotSupportedException("Mixed partitions require their attached compatibility feature before camera culling.");
                if (RequiresStructuralAudits)
                {
                    foreach (Camera other in Resources.FindObjectsOfTypeAll(typeof(Camera)))
                        if (other && other != TargetCamera && other.gameObject.scene.IsValid() && other.isActiveAndEnabled
                            && CanSeePartition(other))
                            throw new NotSupportedException("Another active camera can see a mixed partition's layer. Keep the clone visible only to the attached camera.");
                    MixedMaterialPartition.ValidatePipeline();
                }
                // Validate every partition before enabling any of them. Native URP invokes
                // beginCameraRendering before Cull; AddRenderPasses is already too late.
                foreach (var registration in registrations)
                {
                    if (registration.IsQuarantinedOwnedRoot) continue;
                    foreach (var partition in registration.Partitions) partition.ValidateOwnership();
                }
                foreach (var registration in registrations)
                {
                    if (registration.IsQuarantinedOwnedRoot) continue;
                    foreach (var partition in registration.Partitions) partition.Synchronize();
                }
                partitionsPreparedFrame = Time.frameCount;
                Status.LastMixedPartitionValidationFrame = Time.frameCount;
            }
            catch (Exception error) { FrameFailed(error); }
            finally { rendering = false; }
        }

        private void ValidateIgnoredTextOwners()
        {
            foreach (var registration in registrations) registration.ValidateIgnoredTextOwners();
        }
        private bool RequiresStructuralAudits => registrations.Exists(static registration => registration.RequiresStructuralValidation);

        internal void ValidatePartitions()
        {
            ValidateIgnoredTextOwners();
            if (!HasPartitions) return;
            try
            {
                if (partitionFailure != null) throw new NotSupportedException("Mixed partition preparation failed.", partitionFailure);
                if (partitionsPreparedFrame != Time.frameCount)
                    throw new NotSupportedException("Mixed partitions were not prepared before this camera's native culling.");
                if (RequiresStructuralAudits) MixedMaterialPartition.ValidatePipeline();
                foreach (var registration in registrations)
                {
                    if (registration.IsQuarantinedOwnedRoot) continue;
                    foreach (var partition in registration.Partitions) partition.ValidateSynchronized();
                }
                Status.LastMixedPartitionValidationFrame = Time.frameCount;
            }
            catch (Exception error) { FrameFailed(error); throw; }
        }

        internal void RecordForwardBaseSubmission(bool transparent)
        {
            Status.ForwardBaseRendererListSubmissions++;
            bool submittedPartition = false;
            foreach (var registration in registrations)
            {
                if (quarantinedOwnedRootCount != 0 && registration.IsQuarantinedOwnedRoot) continue;
                foreach (var partition in registration.Partitions)
                {
                    partition.RecordSubmission(transparent);
                    submittedPartition = true;
                }
            }
            if (submittedPartition) Status.LastMixedPartitionSubmissionFrame = Time.frameCount;
        }

        internal void ValidateOwnedMultipassScope(UniversalCameraData camera)
        {
            ValidateIgnoredTextOwners();
            var schedule = ownedMultipass;
            if (schedule == null) return;
            if (!RequiresStructuralAudits) return;
            OwnedUnlitMultipass.ValidateCamera(camera, boundFeatures);
            var target = camera.camera;
            int mask = target.cullingMask;
            var materials = ownedMultipassMaterials ??= new List<Material>();
            try
            {
                int opaqueUpperBound = RenderQueueRange.opaque.upperBound;
                foreach (Renderer renderer in Resources.FindObjectsOfTypeAll(typeof(Renderer)))
                {
                    if (!renderer || !renderer.gameObject.scene.IsValid() || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                        || (mask & (1 << renderer.gameObject.layer)) == 0) continue;
                    bool ignored = false, registered = false;
                    foreach (var registration in registrations)
                    {
                        if (registration.OwnsIgnoredText(renderer)) { ignored = true; break; }
                        if (!registration.Contains(renderer)) continue;
                        if (registration.IsQuarantinedOwnedRoot) { ignored = true; break; }
                        registered = true;
                    }
                    if (ignored) continue;
                    if (!registered)
                        throw new NotSupportedException("Owned multipass camera can see an unregistered renderer's layer; no unowned geometry may enter this cohort.");
                    renderer.GetSharedMaterials(materials);
                    foreach (var material in materials)
                    {
                        if (!material || material.renderQueue <= opaqueUpperBound) continue;
                        bool scheduled = false;
                        foreach (var slot in schedule.Slots)
                            if (slot.Renderer == renderer) { scheduled = true; break; }
                        if (!scheduled)
                            throw new NotSupportedException("All transparent geometry in the owned multipass camera must use the verified scheduler; interleaved stock or ForwardBase transparency is unsupported.");
                        break;
                    }
                }
                int? otherCameraLayers = null;
                foreach (var slot in schedule.Slots)
                    slot.Validate(target, materials, ref otherCameraLayers);
            }
            finally
            {
                materials.Clear();
            }
        }

        internal void DrawOwnedMultipass(RasterCommandBuffer command, UniversalCameraData camera)
        {
            ValidateOwnedMultipassScope(camera);
            if (ownedMultipass != null)
                Status.OwnedMultipassDrawSubmissions += ownedMultipass.Draw(command, camera.camera);
            Status.LastOwnedMultipassFrame = Time.frameCount;
        }

        internal DrawingSettings PrepareNativePerObject(DrawingSettings settings, UniversalRenderingData rendering)
        {
            if (requiresNonInstancedDraw) settings.enableInstancing = false;
            return LegacyNativePerDrawServices.ApplyPerObjectData(settings,
                GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset, perObjectFlags);
        }

        internal void ValidateNativePerObject(bool transparent)
        {
            ValidateIgnoredTextOwners();
            foreach (var registration in registrations) registration.ValidatePerObject(transparent);
            if (transparent) lastNativePerObjectTransparentFrame = Time.frameCount;
            else lastNativePerObjectOpaqueFrame = Time.frameCount;
        }
        private int lastNativePerObjectOpaqueFrame = -1, lastNativePerObjectTransparentFrame = -1;

        internal void ValidateRetainedCameraFrame(Camera camera, UniversalLightData lights)
        {
            foreach (var registration in registrations) registration.ValidateRetainedFrame(camera, lights);
        }

        internal void Bind(CommandBuffer cmd, UniversalCameraData camera, bool flipped)
        {
            if (disposed) throw new ObjectDisposedException(nameof(CompatibilityRuntime));
            rendering = true;
            try
            {
                foreach (var registration in registrations) registration.PrepareShaderSelections(camera.camera, camera.xr.enabled);
                ValidatePartitions();
                if (nativeRequirements.Length != 0)
                {
                    if (nativeResources == null) throw new NotSupportedException("The selected shader needs a consumer-owned native resource provider.");
                    nativeResources.ValidateFrame(camera.camera, nativeRequirements);
                    Status.LastNativeResourceFrame = Time.frameCount;
                }
                cameraBindings.Bind(cmd, camera, flipped, activeCameraPlans);
                Status.BufferCount = cameraBindings.Count;
                int cameraId = camera.camera.GetInstanceID();
                if (!targetHasBound || Status.LastCameraInstanceId != cameraId)
                {
                    Status.LastCameraName = camera.camera.name;
                    Status.LastCameraInstanceId = cameraId;
                    targetHasBound = true;
                }
                Status.LastFrameWasStereo = camera.xr.enabled;
                Status.LastExecutionTime = Time.realtimeSinceStartup;
            }
            finally { rendering = false; }
        }

        internal void FrameStarted()
        {
            Status.LastError = null; Status.LastOpaqueFrame = -1; Status.LastTransparentFrame = -1; Status.LastNativeResourceFrame = -1;
            lastNativePerObjectOpaqueFrame = -1; lastNativePerObjectTransparentFrame = -1;
        }
        internal void FrameExecuted(bool transparent)
        {
            if (transparent) Status.LastTransparentFrame = Time.frameCount;
            else Status.LastOpaqueFrame = Time.frameCount;
            if (Status.LastOpaqueFrame == Time.frameCount && Status.LastTransparentFrame == Time.frameCount && Status.LastError == null)
            {
                if (Status.LastSuccessfulFrame != Time.frameCount) Status.FrameCount++;
                Status.LastSuccessfulFrame = Time.frameCount;
                foreach (var registration in registrations) registration.RecordFrame(Time.frameCount);
            }
        }
        internal void FrameFailed(Exception error)
        {
            Status.LastError = error.ToString(); Status.LastSuccessfulFrame = -1;
            partitionFailure = error; partitionsPreparedFrame = -1;
            foreach (var partition in Partitions) partition.Disable();
        }

        // Object.name returns a new string. The ID identifies the last bind.
        // Sample its display label on inspection and detach, keeping the last
        // observed label if the camera has already been destroyed.
        private void RefreshCameraLabel()
        {
            if (targetHasBound && TargetCamera && TargetCamera.GetInstanceID() == Status.LastCameraInstanceId)
                Status.LastCameraName = TargetCamera.name;
        }

        internal IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckAccess(false);
            RefreshCameraLabel();
            Pilot?.RefreshReadiness();
            return new Dictionary<string, object>
            {
                ["FrameCount"] = Status.FrameCount, ["LastSuccessfulFrame"] = Status.LastSuccessfulFrame,
                ["LastError"] = Status.LastError, ["LastCameraInstanceId"] = Status.LastCameraInstanceId,
                ["LastCameraName"] = Status.LastCameraName, ["LastFrameWasStereo"] = Status.LastFrameWasStereo,
                ["LastExecutionTime"] = Status.LastExecutionTime, ["FeatureAttached"] = Status.FeatureCount == 1,
                ["TargetCameraAlive"] = (bool)TargetCamera, ["RegistrationCount"] = Status.RegistrationCount,
                ["AppliedMaterialCount"] = Status.MaterialCopyCount, ["LegacyPassRendererCount"] = registrations.Sum(r => r.LegacyPassRendererCount),
                ["ForwardBaseRendererListSubmissions"] = Status.ForwardBaseRendererListSubmissions,
                ["MixedMaterialPartitionCount"] = Partitions.Count(),
                ["ActiveMixedMaterialPartitionCount"] = Partitions.Count(p => p.Active),
                ["MixedMaterialConvertedSlotCount"] = Partitions.Sum(p => p.ConvertedSlotCount),
                ["MixedMaterialRetainedSlotCount"] = Partitions.Sum(p => p.RetainedSlotCount),
                ["LastMixedPartitionValidationFrame"] = Status.LastMixedPartitionValidationFrame,
                ["LastMixedPartitionSubmissionFrame"] = Status.LastMixedPartitionSubmissionFrame,
                ["MixedMaterialPartitions"] = Partitions.Select(p => p.Capture()).ToArray(),
                ["MixedMaterialOwnershipConflicts"] = partitionOwnershipConflicts.ToArray(),
                ["RenderingLayerBit"] = ReservedRenderingLayerMask, ["Aliases"] = cameraBindings.GetDiagnostics(),
                ["ShaderSelections"] = registrations.SelectMany(registration => registration.ShaderSelectionDiagnostics).ToArray(),
                ["ShaderSelectionErrors"] = registrations.Where(registration => registration.ShaderSelectionError != null)
                    .Select(registration => registration.ShaderSelectionError).ToArray(),
                ["NativeResourceProvider"] = nativeResources?.GetType().FullName, ["LastNativeResourceFrame"] = Status.LastNativeResourceFrame,
                ["NativePerObjectGpuBindingVerified"] = false,
                ["LastNativePerObjectOpaqueCheckFrame"] = lastNativePerObjectOpaqueFrame,
                ["LastNativePerObjectTransparentCheckFrame"] = lastNativePerObjectTransparentFrame,
                ["NativePerObjectProvenance"] = registrations.SelectMany(r => r.CapturePerObjectEvidence(TargetCamera)).ToArray(),
                ["Depth"] = Status.DepthDescriptor?.ToDictionary(),
                ["OwnedUnlitMultipassEnabled"] = enableOwnedUnlitMultipass,
                ["OwnedMultipassRendererCount"] = registrations.Sum(r => r.Multipass.Count),
                ["OwnedMultipassDrawSubmissions"] = Status.OwnedMultipassDrawSubmissions,
                ["LastOwnedMultipassFrame"] = Status.LastOwnedMultipassFrame,
                ["MonoToSpiPilot"] = Pilot?.Capture()
            };
        }

        internal static void ValidateEnvironment()
        {
            PinnedUrpContract.Validate();
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) throw new NotSupportedException("Only Direct3D11 is supported.");
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset)) throw new NotSupportedException("An active URP pipeline is required.");
            var settings = GraphicsSettings.GetRenderPipelineSettings<RenderGraphSettings>();
            if (settings == null || settings.enableRenderCompatibilityMode) throw new NotSupportedException("URP RenderGraph must be enabled; Execute-only compatibility mode is not supported.");
        }

        private void ValidateLayerReservation(uint bit, PreviewIgnoredTextRendererRegistration pendingIgnoredTextOwners = null,
            ISet<Renderer> pendingCurrentOwners = null, PreparedDormantStaticScope pendingDormantOwners = null,
            bool pendingOrdinaryPass = false)
        {
            if (bit == 0) throw new InvalidOperationException("Renderer registration requires an owned draw layer.");
            // Source renderers and partition proxies already have exact claims. Only
            // ignored text and quarantined descendants can belong to an unclaimed scope.
            bool reservesOrdinaryPass = ordinaryCameraSet || pendingOrdinaryPass
                || registrations.Exists(static registration => registration.PassTags.Contains(PreparedOrdinaryCameraShader.ColorPassTag));
            bool checkUnclaimedOwners = quarantinedOwnedRootCount != 0 || registrations.Exists(static registration => registration.HasIgnoredTextOwners);
            try
            {
                // The generic overload copies the native Object[] to a second typed array.
                foreach (var value in Resources.FindObjectsOfTypeAll(typeof(Renderer)))
                {
                    var renderer = (Renderer)value;
                    if (!renderer || (renderer.renderingLayerMask & bit) == 0
                        || ClaimedRenderers.TryGetValue(renderer, out var owner) && owner == this
                        || pendingCurrentOwners?.Contains(renderer) == true || pendingDormantOwners?.OwnsSuppressed(renderer) == true
                        || pendingIgnoredTextOwners?.ContainsRenderer(renderer) == true
                        || !renderer.gameObject.scene.IsValid() || InactiveCompatibilitySourceCache.Contains(renderer)
                        || checkUnclaimedOwners && OwnsUnclaimedRenderer(renderer)) continue;
                    renderer.GetSharedMaterials(reservationMaterials);
                    foreach (var material in reservationMaterials)
                        if (material && material.shader && IsReservationPassEligible(material.shader, reservesOrdinaryPass))
                            throw new ArgumentException("Reserved rendering-layer bit collides with an unowned "
                                + (ordinaryCameraSet ? "ordinary camera-set private-pass" : reservesOrdinaryPass ? "private color or ForwardBase" : "native ForwardBase")
                                + " renderer (instance " + renderer.GetInstanceID() + ").");
                }
            }
            finally
            {
                reservationMaterials.Clear();
                reservationPassEligibility.Clear();
            }
        }

        private bool OwnsQuarantinedRenderer(Renderer renderer)
        {
            foreach (var registration in registrations)
                if (registration.OwnsQuarantinedDescendant(renderer)) return true;
            return false;
        }

        private bool OwnsUnclaimedRenderer(Renderer renderer)
        {
            foreach (var registration in registrations)
                if (registration.OwnsQuarantinedDescendant(renderer) || registration.OwnsIgnoredText(renderer)) return true;
            return false;
        }
        internal void ValidatePilotReservation() => ValidateLayerReservation(ReservedRenderingLayerMask);

        private bool IsReservationPassEligible(Shader shader, bool reservesOrdinaryPass)
        {
            if (reservationPassEligibility.TryGetValue(shader, out var eligible)) return eligible;

            // A RendererList selects from the active SubShader. Inactive fallback passes
            // must not claim the bit, and selection is only cached for this reservation scan.
            var lightMode = new ShaderTagId("LightMode");
            var ordinaryTag = new ShaderTagId(PreparedOrdinaryCameraShader.ColorPassTag);
            var shellTag = new ShaderTagId(PreparedOrdinaryCameraShader.ShellPassTag);
            int count = shader.passCount;
            for (int index = 0; index < count; index++)
            {
                var tag = shader.FindPassTagValue(index, lightMode);
                eligible = reservesOrdinaryPass && tag == ordinaryTag || (ordinaryCameraSet ? tag == shellTag
                    : string.Equals(tag.name, "ForwardBase", StringComparison.OrdinalIgnoreCase));
                if (eligible) break;
            }
            reservationPassEligibility.Add(shader, eligible);
            return eligible;
        }

        private void CheckAccess(bool mutation = true)
        {
            if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Compatibility runtime APIs require their creating Unity main thread.");
            if (disposed) throw new ObjectDisposedException(nameof(CompatibilityRuntime));
            if (rendering) throw new InvalidOperationException("Do not mutate compatibility registrations while rendering.");
            if (changingRegistration) throw new InvalidOperationException("Do not reenter compatibility APIs while a renderer registration is changing.");
            if (mutation) Pilot?.CheckMutation();
        }
        internal void CheckMutation() => CheckAccess();

        private void RefreshCameraSources()
        {
            var flags = PerObjectData.None;
            bool nonInstanced = false;
            forwardBaseDrawTags.Clear();
            ownedMultipass?.Slots.Clear();
            try
            {
                foreach (var registration in registrations)
                {
                    bool draws = quarantinedOwnedRootCount == 0 || !registration.IsQuarantinedOwnedRoot;
                    if (draws)
                    {
                        foreach (var plan in registration.Plans)
                            if (cameraPlanNames.Add(plan.BindingName)) cameraPlanScratch.Add(plan);
                        foreach (var tag in registration.PassTags)
                            if (forwardBaseTagNames.Add(tag)) forwardBaseDrawTags.Add(new ShaderTagId(tag));
                        if (registration.Multipass.Count != 0)
                        {
                            ownedMultipass ??= new OwnedUnlitMultipass.DrawSchedule();
                            ownedMultipass.Slots.AddRange(registration.Multipass);
                        }
                        flags |= registration.PerObjectFlags;
                        nonInstanced |= registration.NonInstancedCopies != null;
                    }
                    if (!draws && !ordinaryCameraSet) continue;
                    foreach (var requirement in registration.NativeRequirements)
                        if (nativeRequirementKeys.Add(requirement.Key))
                            nativeRequirementScratch.Add(requirement.Value);
                }
                activeCameraPlans = cameraPlanScratch.ToArray();
                nativeRequirements = nativeRequirementScratch.ToArray();
                perObjectFlags = flags;
                requiresNonInstancedDraw = nonInstanced;
            }
            finally
            {
                cameraPlanScratch.Clear();
                nativeRequirementScratch.Clear();
                cameraPlanNames.Clear();
                nativeRequirementKeys.Clear();
                forwardBaseTagNames.Clear();
                if (ownedMultipass?.Slots.Count == 0)
                {
                    ownedMultipass = null;
                    ownedMultipassMaterials = null;
                }
            }
        }

        private void RefreshCounts()
        {
            Status.RegistrationCount = registrations.Count;
            int rendererCount = 0;
            int materialCopyCount = 0;
            bool needsCallback = false;
            foreach (var registration in registrations)
            {
                rendererCount += registration.RendererCount;
                materialCopyCount += registration.MaterialCopyCount;
                if (!ordinaryCameraSet && (registration.HasIgnoredTextOwners || registration.HasShaderSelections ||
                    !registration.IsQuarantinedOwnedRoot && registration.Partitions.Count != 0))
                    needsCallback = true;
            }
            Status.RendererCount = rendererCount;
            Status.MaterialCopyCount = materialCopyCount;
            Status.FeatureCount = boundFeatures.Count;
            RefreshCameraSources();
            if (needsCallback != partitionCallbackAttached)
            {
                if (needsCallback) RenderPipelineManager.beginCameraRendering += PreparePartitions;
                else RenderPipelineManager.beginCameraRendering -= PreparePartitions;
                partitionCallbackAttached = needsCallback;
                partitionsPreparedFrame = -1; partitionFailure = null;
            }
        }

        /// <summary>Detaches owned features, restores owned renderer changes and destroys all material copies and buffers. Idempotent.</summary>
        public void Dispose()
        {
            if (disposed) return;
            CheckAccess();
            foreach (var installation in installations.ToArray()) installation.Dispose();
            foreach (var feature in boundFeatures.ToArray()) if (feature) feature.UnbindCore(this);
            foreach (var registration in registrations.ToArray()) registration.Dispose();
            Pilot?.Dispose();
            cameraBindings.Dispose(); Status.BufferCount = 0;
            foreach (var renderer in ClaimedRenderers.Where(pair => pair.Value == this).Select(pair => pair.Key).ToArray()) ClaimedRenderers.Remove(renderer);
            ClaimedMasks.Remove(ReservedRenderingLayerMask); disposed = true;
        }

        private sealed class Installation : IDisposable
        {
            private CompatibilityRuntime owner;
            private readonly List<ScriptableRendererFeature> features;
            private readonly LegacyShaderRendererFeature feature;
            internal Installation(CompatibilityRuntime owner, List<ScriptableRendererFeature> features, LegacyShaderRendererFeature feature)
            { this.owner = owner; this.features = features; this.feature = feature; }
            public void Dispose()
            {
                if (owner == null) return;
                owner.CheckAccess();
                features.Remove(feature);
                if (feature) { feature.UnbindCore(owner); feature.Dispose(); owner.DestroyOwnedObject(feature); }
                owner.installations.Remove(this); owner.RefreshCounts(); owner = null;
            }
        }

        /// <summary>A reversible renderer registration. The caller owns source renderers; the runtime owns material copies and mixed-partition children.</summary>
        public sealed class Registration : IDisposable
        {
            private readonly CompatibilityRuntime owner;
            private readonly Renderer[] renderers;
            private readonly GameObject root;
            private readonly PreviewIgnoredTextRendererRegistration ignoredTextOwners;
            internal bool HasIgnoredTextOwners => ignoredTextOwners != null;
            internal void ValidateIgnoredTextOwners()
            { if (RequiresStructuralValidation) ignoredTextOwners?.ValidateForRoot(root); }
            internal bool OwnsIgnoredText(Renderer renderer) => ignoredTextOwners?.ContainsRenderer(renderer) == true;
            private readonly MonoToSpiPilot pilot;
            internal bool IsExperimentalPilot => pilot != null;
            private readonly Dictionary<Material, Material> copies = new Dictionary<Material, Material>();
            private OrdinaryOptionalAudioBinding ordinaryOptionalAudio;

            internal void RefreshOrdinaryAudio(ref Texture audio, ref bool sampled)
            {
                if (ordinaryOptionalAudio == null) return;
                if (!sampled)
                {
                    audio = OrdinaryOptionalAudioBinding.ReadProducer();
                    sampled = true;
                }
                ordinaryOptionalAudio.Refresh(audio);
            }
            private readonly HashSet<Renderer> addedLayerBits = new HashSet<Renderer>();
            private bool disposed;
            private readonly List<RetainedCameraShadowGuard> retainedShadowGuards = new List<RetainedCameraShadowGuard>();
            internal bool HasRetainedCamera => retainedShadowGuards.Count != 0;
            internal readonly List<string> PassTags = new List<string>();
            internal readonly RuntimeBufferPlan[] Plans;
            internal readonly KeyValuePair<string, ShaderRuntimeRequirement>[] NativeRequirements;
            internal readonly PerObjectData PerObjectFlags;
            internal List<Material> NonInstancedCopies { get; private set; }
            internal readonly List<OwnedUnlitMultipass.Slot> Multipass = new List<OwnedUnlitMultipass.Slot>();
            internal readonly List<MixedMaterialPartition> Partitions = new List<MixedMaterialPartition>();
            private readonly List<NativeSlot> nativeSlots = new List<NativeSlot>();
            private readonly List<Material> currentMaterials = new List<Material>();
            private readonly Dictionary<Renderer, Material[]> nativeRendererMaterials = new Dictionary<Renderer, Material[]>();
            private readonly Dictionary<Material, Shader> nativeMaterialShaders = new Dictionary<Material, Shader>();
            private readonly List<OwnedShaderSelection> shaderSelections = new List<OwnedShaderSelection>();
            private readonly Dictionary<OwnedShaderSelection, Renderer[]> selectionRenderers = new Dictionary<OwnedShaderSelection, Renderer[]>();
            private readonly Dictionary<Renderer, Material[]> selectionMaterials = new Dictionary<Renderer, Material[]>();
            private readonly Dictionary<Material, Shader> selectionShaders = new Dictionary<Material, Shader>();
            private readonly Dictionary<Renderer, bool> selectionSuppression = new Dictionary<Renderer, bool>();
            private readonly OwnedRootShaderScope ownedRootScope;
            private readonly PreparedForwardRootPlan preparedPlan;
            private PreparedRegistrationValidation preparedValidation;
            internal bool RequiresStructuralValidation => preparedValidation?.RequiresStructuralValidation ?? true;
            private Exception selectionFailure;
            internal bool HasShaderSelections => shaderSelections.Count != 0 || ownedRootScope != null;
            internal bool IsQuarantinedOwnedRoot => ownedRootScope != null && selectionFailure != null;
            internal IEnumerable<IReadOnlyDictionary<string, object>> ShaderSelectionDiagnostics => shaderSelections.Select(selection => selection.GetDiagnostics());
            internal string ShaderSelectionError => selectionFailure?.ToString();
            internal void SetPreparedValidationState(PreparedRegistrationValidation validation)
            {
                if (validation == null) throw new ArgumentNullException(nameof(validation));
                if (pilot != null) return;
                if (preparedValidation != null && !ReferenceEquals(preparedValidation, validation))
                    throw new InvalidOperationException("A registration already has another structural admission owner.");
                PrepareShaderSelections(owner.TargetCamera);
                if (selectionFailure != null)
                    throw new NotSupportedException("The registration failed its final shader-selection admission.", selectionFailure);
                ValidatePerObject(false); ValidatePerObject(true);
                if (retainedShadowGuards.Count != 0)
                {
                    var admissionLights = OriginalShadowDemandScope.SnapshotActiveSceneLights();
                    foreach (var guard in retainedShadowGuards)
                        if (guard.Active) guard.BeforeCull(owner.TargetCamera, admissionLights);
                }
                preparedValidation = validation;
                foreach (var selection in shaderSelections) selection.SetPreparedValidationState(validation);
                foreach (var partition in Partitions)
                { partition.ValidateOwnership(); partition.SetPreparedValidationState(validation); }
                if (Multipass.Count != 0)
                {
                    int? otherCameraLayers = null;
                    try
                    {
                        foreach (var slot in Multipass)
                        {
                            slot.Validate(owner.TargetCamera, currentMaterials, ref otherCameraLayers);
                            slot.SetPreparedValidationState(validation);
                        }
                    }
                    finally { currentMaterials.Clear(); }
                }
            }
            private sealed class NativeSlot
            {
                internal Renderer Renderer;
                internal int MaterialIndex;
                internal Material Material;
                internal ShaderRuntimeRequirement[] Requirements;
            }
            internal object PreviewProvenance { get; }
            internal string[] DeferredPreviewRequirements { get; private set; } = new string[0];
            internal bool RequiresDepth { get; }
            internal bool RequiresProjectedDepth { get; }
            internal bool NeedsFrameService { get; }
            internal int LegacyPassRendererCount { get; }
            private int boundFrameCount;
            internal int BoundFrameCount => pilot?.BoundFrameCount ?? boundFrameCount;
            private int lastCountedFrame = -1;
            internal bool IsReady => !disposed && selectionFailure == null && (pilot != null ? pilot.IsReady : !NeedsFrameService || (owner.TargetCamera && owner.TargetCamera.isActiveAndEnabled && owner.Status.FeatureCount == 1 && BoundFrameCount > 0
                && owner.Status.LastSuccessfulFrame >= Time.frameCount - 1 && owner.Status.LastError == null));
            internal string Error => disposed ? "Registration is disposed." : selectionFailure != null ? selectionFailure.ToString() : pilot != null ? pilot.Error : !NeedsFrameService ? null : owner.Status.LastError;
            internal string PilotServiceState => pilot?.ServiceState;
            internal void RecordFrame(int frame)
            {
                if (NeedsFrameService && selectionFailure == null && lastCountedFrame != frame) { boundFrameCount++; lastCountedFrame = frame; }
            }
            internal int RendererCount => renderers.Length;
            internal IEnumerable<Renderer> CameraSetRenderers => renderers;
            internal bool CameraSetSourceReady => !disposed && selectionFailure == null;
            internal string CameraSetSourceError => disposed ? "Registration is disposed." : selectionFailure?.ToString();
            internal void MaintainCameraSetSuppression()
            {
                preparedPlan?.DormantStaticDescendants.MaintainSuppression();
                if (IsQuarantinedOwnedRoot) SuppressFailedSelection();
            }
            internal void ValidateCameraSetDormant(bool beforeNativeCull)
            {
                if (disposed || IsQuarantinedOwnedRoot) return;
                try { preparedPlan?.DormantStaticDescendants.Validate(beforeNativeCull, RequiresStructuralValidation); }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); throw; }
            }
            internal int MaterialCopyCount => pilot != null ? disposed ? 0 : 1 : copies.Count;
            private readonly bool publishesStockCameraMaterials;
            internal Material BorrowStockCameraMaterial(Material source)
            {
                if (disposed) throw new ObjectDisposedException(nameof(Registration));
                if (!publishesStockCameraMaterials)
                    throw new InvalidOperationException("This registration does not publish pooled stock camera materials.");
                if (!source || !copies.TryGetValue(source, out var copy) || !copy)
                    throw new ArgumentException("Supply an original Material owned by this registration.", nameof(source));
                return copy;
            }
            internal void RequireNoManualTransparentForStock()
            {
                if (disposed || IsQuarantinedOwnedRoot) return;
                if (!RequiresStructuralValidation) return;
                foreach (var renderer in renderers)
                {
                    if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                        || (owner.TargetCamera.cullingMask & (1 << renderer.gameObject.layer)) == 0
                        || preparedPlan?.CurrentRenderers.Contains(renderer) == true
                            && !(renderer is SkinnedMeshRenderer skinned && preparedPlan.PublishedCurrentArrays.ContainsKey(skinned))
                        || preparedPlan?.DormantStaticDescendants.Contains(renderer) == true || OwnsIgnoredText(renderer)) continue;
                    renderer.GetSharedMaterials(currentMaterials);
                    foreach (var material in currentMaterials.Where(value => value && value.renderQueue > RenderQueueRange.opaque.upperBound))
                    {
                        if (renderer is SkinnedMeshRenderer published && preparedPlan?.PublishedCurrentArrays.TryGetValue(published, out var array) == true
                            && array.ContainsPublishedMaterial(material)) continue;
                        if (Multipass.Any(slot => slot.Renderer == renderer)
                            || Enumerable.Range(0, material.shader.passCount).Any(index => PassTags.Contains(material.shader.FindPassTagValue(index, new ShaderTagId("LightMode")).name))
                            || Partitions.Count != 0)
                            throw new NotSupportedException("A controlled manual transparent draw has no joint ordering proof with the stock current-forward owner.");
                    }
                }
            }
            internal bool Contains(Renderer renderer)
            {
                if (System.Array.IndexOf(renderers, renderer) >= 0) return true;
                foreach (var partition in Partitions)
                    if (partition.Proxy == renderer) return true;
                return OwnsQuarantinedDescendant(renderer);
            }
            internal bool OwnsQuarantinedDescendant(Renderer renderer)
                => IsQuarantinedOwnedRoot && renderer && root && renderer.transform.IsChildOf(root.transform);

            internal Registration(CompatibilityRuntime owner, Renderer[] renderers, BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping,
                IReadOnlyList<ShaderConversionReport> previewReports = null, object previewProvenance = null, GameObject root = null,
                PreviewIgnoredTextRendererRegistration ignoredTextOwners = null, OwnedRootShaderScope ownedRootScope = null,
                PreparedForwardRootPlan preparedPlan = null, LoadedCurrentUrpForwardBundle ordinaryBundle = null, PreparedBundleSource preparedSource = null,
                Material[] stockCameraMaterials = null)
            {
                this.owner = owner; this.renderers = renderers; this.root = root ?? ownedRootScope?.Root;
                this.ignoredTextOwners = ignoredTextOwners; this.ownedRootScope = ownedRootScope;
                this.preparedPlan = preparedPlan;
                publishesStockCameraMaterials = stockCameraMaterials != null;
                ValidateIgnoredTextOwners();
                bool previewMapped = previewProvenance != null;
                object sourceIdentity = preparedSource?.Identity ?? (object)result;
                if (!previewMapped && sourceIdentity == null)
                    throw new ArgumentNullException(nameof(result), "Registration requires a genuine result or exact prepared source.");
                if (preparedSource != null && (result != null && !ReferenceEquals(preparedSource.Conversion, result)
                    || ownedRootScope != null && !ReferenceEquals(ownedRootScope.SourceIdentity, preparedSource.Identity)
                    || result == null && ownedRootScope == null))
                    throw new NotSupportedException("Prepared registration lost its exact source, scoped owner or genuine conversion association.");
                bool partialScope = previewMapped || (result?.IsPartial ?? true);
                PreviewProvenance = previewProvenance;
                if (owner.Pilot != null)
                {
                    pilot = owner.Pilot;
                    Plans = Array.Empty<RuntimeBufferPlan>();
                    NativeRequirements = Array.Empty<KeyValuePair<string, ShaderRuntimeRequirement>>();
                    pilot.Register(renderers, result, mapping);
                    NeedsFrameService = true; LegacyPassRendererCount = 1;
                    return;
                }
                if (partialScope && mapping == null)
                    throw new ArgumentException("Partial outputs require an explicit native Shader-to-report identity mapping.", nameof(mapping));
                var ordinaryProjections = owner.ordinaryCameraSet ? ordinaryBundle?.Prepared.OrdinaryCameraShaders : null;
                IReadOnlyList<ShaderRuntimeRequirement> Requirements(ShaderConversionReport report) => ordinaryProjections != null
                    ? SupportContract.ActiveOrdinaryReport(report, ordinaryProjections).RuntimeRequirements
                    : preparedPlan?.Requirements(report) ?? report.RuntimeRequirements;
                IReadOnlyList<RuntimeBufferPlan> BufferPlans(ShaderConversionReport report) => ordinaryProjections != null
                    ? SupportContract.ActiveOrdinaryReport(report, ordinaryProjections).RuntimeBufferPlans
                    : preparedPlan?.Plans(report) ?? report.RuntimeBufferPlans;
                var reports = (preparedPlan?.LegacyReports ?? ownedRootScope?.Reports ?? previewReports ?? preparedSource?.Reports ?? result.Shaders).ToArray();
                bool uniform = reports.Select(SupportContract.ReportKey).Distinct(StringComparer.Ordinal).Count() <= 1;
                var executionRenderers = preparedPlan == null ? renderers : renderers.Where(renderer => !preparedPlan.DormantStaticDescendants.Contains(renderer)
                    && preparedPlan.MixedStaticProjection?.ContainsSource(renderer) != true).ToArray();
                var projectionOwner = preparedPlan?.NativeOverlays;
                // Planning proved some Billboard owners with a complete two-slot
                // Material array but only the body slot drawing. Reuse that exact
                // receipt when selecting legacy reports, not the dormant input.
                HashSet<Renderer> dormantLegacyTrails = null;
                var materials = stockCameraMaterials ?? executionRenderers.SelectMany(DrawingMaterials).Where(m => m).Distinct().ToArray();
                IEnumerable<Material> DrawingMaterials(Renderer renderer)
                {
                    var slots = renderer.sharedMaterials;
                    if (preparedPlan?.Scope.HasPreparedDormantDrawingTrail(renderer, slots) != true) return slots;
                    if (dormantLegacyTrails == null) dormantLegacyTrails = new HashSet<Renderer>();
                    dormantLegacyTrails.Add(renderer);
                    return slots.Take(1);
                }
                int DrawingCount(Renderer renderer, int count) => dormantLegacyTrails?.Contains(renderer) == true ? 1 : count;
                bool UsesDrawingMaterial(Renderer renderer, Material material)
                    => DrawingMaterials(renderer).Contains(material);
                var selectedReports = new HashSet<ShaderConversionReport>();
                var ordinaryMaterials = new Dictionary<Material, LoadedOrdinaryCameraShader>();
                var materialReports = new Dictionary<Material, ShaderConversionReport>();
                var forwardShaders = new HashSet<Shader>();
                foreach (var material in materials)
                {
                    if (preparedPlan?.CurrentMaterials.ContainsKey(material) == true) continue;
                    var shader = material.shader;
                    if (!shader) throw new NotSupportedException("A registered material has no native shader.");
                    bool marker = shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid;
                    ShaderConversionReport report = null;
                    if (mapping != null && mapping.TryGetValue(shader, out report))
                    {
                        if (report == null || !reports.Contains(report)) throw new ArgumentException("A supplied shader mapping does not belong to this conversion result.");
                    }
                    else if (!partialScope && uniform && reports.Length != 0 && (marker || !reports[0].RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword"))) report = reports[0];
                    if (report == null)
                    {
                        if (marker && !previewMapped) throw new NotSupportedException("Mixed shader runtime contracts need a caller-provided native Shader-to-report identity mapping.");
                        if (!partialScope && HasNativeForwardBase(shader)) throw new NotSupportedException("An unmapped, non-marker ForwardBase material would enter the scoped renderer list. Supply its verified narrow-rule report or remove that renderer.");
                        continue;
                    }
                    bool requiresMarker = report.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword");
                    if (report.NativeUrpCamera?.RequiresPreTransparentDepth == true && !publishesStockCameraMaterials)
                        throw new NotSupportedException("Register this native depth shader through the camera's stock Material input service.");
                    bool privateOverlay = projectionOwner?.RoutesOverlay(material) == true;
                    if (privateOverlay
                        || (owner.ordinaryCameraSet || preparedPlan?.OrdinaryCompanions?.ContainsKey(report) == true)
                        && (report.RuntimeRequirements.Count != 0 || report.RuntimeBufferPlans.Count != 0))
                    {
                        ordinaryBundle ??= preparedPlan?.SourceBundle;
                        if (ordinaryBundle == null) RequireOrdinaryCameraSetReport(report);
                        else ordinaryBundle.RequirePreparedOrdinaryCameraSetReport(report);
                        if (ordinaryBundle == null || !ReferenceEquals(ordinaryBundle.Prepared.Source.Identity, sourceIdentity)
                            || !ordinaryBundle.TryGetOrdinaryCameraShader(shader, out var projection) || !ReferenceEquals(projection.Report, report))
                            throw new NotSupportedException("Camera-set publication requires the exact loaded ordinary private-pass projection for " + report.ShaderName + ": "
                                + (ordinaryBundle != null && ordinaryBundle.Prepared.OrdinaryCameraProjectionFailures.TryGetValue(report, out var projectionFailure)
                                    ? projectionFailure : "No matching loaded projection receipt."));
                        projection.Validate(); ordinaryMaterials.Add(material, projection);
                    }
                    if (requiresMarker != marker) throw new NotSupportedException("Native shader compatibility-marker metadata does not match its supplied report.");
                    if (marker && !shader.isSupported) throw new NotSupportedException("The native shader has no supported compatibility program on this device.");
                    if (report.RuntimeRequirements.Any(r => r.Kind == "CameraDepthTexture") && material.renderQueue <= RenderQueueRange.opaque.upperBound)
                        throw new NotSupportedException("Opaque camera-depth sampling needs an authored equivalent prepass. Only transparent pre-transparent scene depth is supported.");
                    if (preparedPlan?.RetainedCameraMaterials.ContainsKey(material) == true)
                    {
                        var retained = preparedPlan.RetainedCameraMaterials[material]; retained.Validate();
                        ValidateNativePasses(retained.Owner.PrivateShader, report, retained.Owner.Owner.Artifact.Proof);
                    }
                    else if (!ordinaryMaterials.TryGetValue(material, out var ordinaryOwner) || ordinaryOwner.PreparedShader.PassCount == 1)
                        ValidateNativePasses(shader, report);
                    selectedReports.Add(report);
                    materialReports.Add(material, report);
                    if (!privateOverlay && (ordinaryMaterials.ContainsKey(material) || Requirements(report).Any(r => r.Kind == "PassRouting")))
                        forwardShaders.Add(shader);
                }
                if ((preparedPlan?.OrdinaryCompanions != null || projectionOwner != null)
                    && ordinaryMaterials.Count != 0)
                    PassTags.Add(PreparedOrdinaryCameraShader.ColorPassTag);
                if (owner.ordinaryCameraSet)
                {
                    PassTags.Clear();
                    if (ordinaryMaterials.Count != 0) PassTags.Add(PreparedOrdinaryCameraShader.ColorPassTag);
                    foreach (var projection in ordinaryMaterials.Values)
                        if (projection.PreparedShader.DrawShell)
                        {
                            PassTags.Add(PreparedOrdinaryCameraShader.ShellPassTag);
                            break;
                        }
                }
                if (previewMapped)
                    DeferredPreviewRequirements = selectedReports.SelectMany(r => r.RuntimeRequirements)
                        .Where(r => r.Kind == "OriginalShaderDependencyClosure" || r.Kind == "UnadmittedOriginalShaderGraph")
                        .Select(r => r.Kind + ": " + r.BindingName + " (retained closure; dependency/fallback execution remains unfulfilled)").ToArray();
                var routedRenderers = new HashSet<Renderer>(executionRenderers.Where(r => projectionOwner?.Owns(r) == true
                    || DrawingMaterials(r).Any(m => m && forwardShaders.Contains(m.shader))));
                if (partialScope)
                    foreach (var renderer in routedRenderers)
                    {
                        // The separate exact original-SMR receipt retains every ordinary
                        // slot while publishing only its current stock slots.
                        if (renderer is SkinnedMeshRenderer skinned && preparedPlan?.PublishedCurrentArrays.ContainsKey(skinned) == true) continue;
                        var slots = renderer.sharedMaterials;
                        var drawing = slots.Take(DrawingCount(renderer, slots.Length));
                        if (!drawing.Any(m => m && !materialReports.ContainsKey(m) && HasNativeForwardBase(m.shader))) continue;
                        // The demonstrated mixed profile needs camera aliases, never native
                        // lighting/probe resources. Reject before mutation rather than keeping
                        // per-object associations at obsolete source material indices.
                        foreach (var material in drawing.Where(m => m && materialReports.ContainsKey(m)))
                        {
                            var report = materialReports[material];
                            if (!report.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword")
                                || report.RuntimeRequirements.Any(r => r.Kind != "MaterialKeyword" && r.Kind != "ConstantBuffer" && r.Kind != "PassRouting"))
                                throw new NotSupportedException("Mixed partitions currently support only marker materials, camera aliases and single-pass ForwardBase routing. Native per-object resources and other services require separate partition proof.");
                        }
                        Partitions.Add(new MixedMaterialPartition(renderer, slots, forwardShaders, owner.ReservedRenderingLayerMask, owner.DestroyOwnedObject));
                    }
                if (owner.ordinaryCameraSet && Partitions.Count != 0)
                    throw new NotSupportedException("The ordinary camera set requires complete source renderer arrays; mixed partitions retain their separate single-camera owner.");
                if (Partitions.Count != 0) MixedMaterialPartition.ValidatePipeline();
                Plans = selectedReports.SelectMany(BufferPlans).GroupBy(p => p.BindingName, StringComparer.Ordinal).Select(g => g.First()).ToArray();
                NativeRequirements = selectedReports.SelectMany(report => Requirements(report)
                    .Where(requirement => (requirement.Kind == "NativeGlobalBuffer" || requirement.Kind == "NativeGlobalTexture")
                        && (ordinaryProjections == null || !ordinaryProjections.TryGetValue(report, out var projection)
                            || projection.OptionalAudio?.SavedGlow?.Handles(report, requirement) != true)))
                    .GroupBy(SupportContract.RequirementKey, StringComparer.Ordinal)
                    .Select(group => new KeyValuePair<string, ShaderRuntimeRequirement>(group.Key, group.First())).ToArray();
                var perObjectRequirements = selectedReports.SelectMany(Requirements).Where(LegacyNativePerDrawServices.IsNativeRequirement)
                    .GroupBy(SupportContract.RequirementKey, StringComparer.Ordinal).Select(g => g.First()).ToArray();
                PerObjectFlags = LegacyNativePerDrawServices.ResolvePerObjectData(perObjectRequirements);
                foreach (var renderer in executionRenderers)
                {
                    renderer.GetSharedMaterials(currentMaterials);
                    int drawingCount = DrawingCount(renderer, currentMaterials.Count);
                    if (currentMaterials.Take(drawingCount).Any(m => m && !ordinaryMaterials.ContainsKey(m)
                        && materialReports.TryGetValue(m, out var report) && preparedPlan?.RetainedCameraRoles.ContainsKey(report) != true
                        && OwnedUnlitMultipass.IsScheduled(report)))
                        Multipass.Add(OwnedUnlitMultipass.CreateSlot(renderer, currentMaterials));
                    if (perObjectRequirements.Length != 0)
                        nativeRendererMaterials.Add(renderer, currentMaterials.ToArray());
                    for (int index = 0; index < drawingCount; index++)
                    {
                        var material = currentMaterials[index];
                        if (!material || !materialReports.TryGetValue(material, out var report)) continue;
                        if (!(renderer is MeshRenderer) && projectionOwner?.RoutesOverlay(material) != true
                            && ordinaryMaterials.TryGetValue(material, out var privatePass)
                            && privatePass.PreparedShader.NonInstancedDraw != null)
                            throw new NotSupportedException("A non-instanced camera variant requires a native MeshRenderer.");
                        var required = Requirements(report).Where(LegacyNativePerDrawServices.IsNativeRequirement)
                            .GroupBy(SupportContract.RequirementKey, StringComparer.Ordinal).Select(g => g.First()).ToArray();
                        if (required.Length == 0) continue;
                        LegacyNativePerDrawServices.ValidateRenderer(renderer, index, required);
                        nativeSlots.Add(new NativeSlot { Renderer = renderer, MaterialIndex = index, Material = material, Requirements = required });
                    }
                }
                if ((Partitions.Count != 0 && (Multipass.Count != 0 || owner.HasOwnedMultipass))
                    || (Multipass.Count != 0 && owner.Partitions.Any()))
                    throw new NotSupportedException("Mixed native renderer partitions cannot share a runtime with the isolated owned multipass scheduler.");
                RequiresDepth = selectedReports.Any(r => Requirements(r).Any(q => q.Kind == "CameraDepthTexture"));
                RequiresProjectedDepth = selectedReports.Any(r => r.NativeUrpCamera?.RequiresPreTransparentDepth == true);
                LegacyPassRendererCount = routedRenderers.Count;
                NeedsFrameService = owner.ordinaryCameraSet || projectionOwner != null
                    || preparedPlan != null && !preparedPlan.IsPreparedCameraSetPlan && preparedPlan.DormantStaticDescendants.Count != 0
                    || selectedReports.Any(r => Requirements(r).Count != 0 || BufferPlans(r).Count != 0);
                if (NeedsFrameService && !owner.ordinaryCameraSet && !publishesStockCameraMaterials)
                {
                    foreach (var camera in Resources.FindObjectsOfTypeAll<Camera>())
                        if (camera && camera != owner.TargetCamera && camera.gameObject.scene.IsValid() && camera.isActiveAndEnabled
                            && renderers.Any(r => (camera.cullingMask & (1 << r.gameObject.layer)) != 0))
                            throw new NotSupportedException("Compatibility aliases are scoped to the attached camera. Another active camera can see a registered renderer's layer (camera instance " + camera.GetInstanceID()
                                + "). The consumer must restrict its clone's visibility to the attached camera before registration; the adapter does not change game cameras or GameObject layers.");
                }
                // Validate everything before creating copies or changing any renderer.
                try
                {
                    foreach (var material in materials)
                        if (preparedPlan?.CurrentMaterials.ContainsKey(material) != true && (!previewMapped || materialReports.ContainsKey(material))
                            && (ordinaryMaterials.ContainsKey(material) || material.shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid
                                || materialReports.TryGetValue(material, out var selectedReport)
                                    && (OwnedShaderSelection.IsRequired(selectedReport)
                                        || publishesStockCameraMaterials && selectedReport.NativeUrpCamera?.RequiresPreTransparentDepth == true)
                                || preparedPlan?.RetainedCameraMaterials.ContainsKey(material) == true))
                        {
                            var copy = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
                            copies.Add(material, copy);
                            if (ordinaryMaterials.TryGetValue(material, out var ordinaryProjection))
                            {
                                copy.shader = ordinaryProjection.PrivateShader;
                                foreach (var keyword in copy.shader.keywordSpace.keywords)
                                {
                                    if (material.IsKeywordEnabled(keyword.name)) copy.EnableKeyword(keyword.name);
                                    else copy.DisableKeyword(keyword.name);
                                }
                                copy.renderQueue = material.renderQueue;
                                // Preserve both authored pass-enable keys after assigning the private Shader.
                                copy.SetShaderPassEnabled(ordinaryProjection.LightMode,
                                    material.GetShaderPassEnabled(ordinaryProjection.PreparedShader.SourceLightMode));
                                copy.SetShaderPassEnabled(copy.GetPassName(0), material.GetShaderPassEnabled(material.GetPassName(0)));
                                if (ordinaryProjection.PreparedShader.DrawShell)
                                {
                                    copy.SetShaderPassEnabled(PreparedOrdinaryCameraShader.ShellPassTag, material.GetShaderPassEnabled(""));
                                    copy.SetShaderPassEnabled(copy.GetPassName(1), material.GetShaderPassEnabled(material.GetPassName(1)));
                                }
                            }
                            if (copy.shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid) copy.EnableKeyword(SupportContract.Keyword);
                            ordinaryProjection?.ValidateMaterialCopy(material, copy);
                            if (ordinaryProjection?.PreparedShader.NonInstancedDraw != null)
                                (NonInstancedCopies ??= new List<Material>()).Add(copy);
                            if (ordinaryProjection?.PreparedShader.OptionalAudio != null)
                            {
                                var consumer = ordinaryProjection.RequireOptionalAudioMaterial(material);
                                ordinaryProjection.ApplySavedGlow(material, copy, consumer);
                                if (ordinaryOptionalAudio == null) ordinaryOptionalAudio = new OrdinaryOptionalAudioBinding(owner.DestroyOwnedObject);
                                ordinaryOptionalAudio.Add(copy, consumer);
                            }
                            if (preparedPlan != null && preparedPlan.RetainedCameraMaterials.TryGetValue(material, out var retainedUse))
                            {
                                var selection = OwnedShaderSelection.CreateRetainedCamera(copy, retainedUse, owner.DestroyOwnedObject);
                                shaderSelections.Add(selection); selection.Validate(owner.TargetCamera);
                                var affected = executionRenderers.Where(renderer => UsesDrawingMaterial(renderer, material)).ToArray();
                                selectionRenderers.Add(selection, affected);
                                foreach (var renderer in affected)
                                {
                                    selection.ValidateRenderer(renderer);
                                    if (!retainedShadowGuards.Any(guard => guard.Owns(renderer)))
                                        retainedShadowGuards.Add(new RetainedCameraShadowGuard(renderer));
                                }
                            }
                            else if (materialReports.TryGetValue(material, out var selectionReport) && OwnedShaderSelection.IsRequired(selectionReport))
                            {
                                var selection = OwnedShaderSelection.Create(copy, selectionReport, owner.DestroyOwnedObject);
                                shaderSelections.Add(selection);
                                selection.Validate(owner.TargetCamera);
                                var affected = executionRenderers.Where(renderer => UsesDrawingMaterial(renderer, material)).ToArray();
                                selectionRenderers.Add(selection, affected);
                                foreach (var renderer in affected) selection.ValidateRenderer(renderer);
                            }
                        }
                    // Keep the full copy inventory for lifetime management. An overlay can
                    // share the same Material with an unrelated stock draw in this root.
                    var sharedCopies = copies;
                    if (projectionOwner != null)
                    {
                        sharedCopies = new Dictionary<Material, Material>();
                        foreach (var pair in copies)
                            if (!projectionOwner.RoutesOverlay(pair.Key)) sharedCopies.Add(pair.Key, pair.Value);
                    }
                    Dictionary<Material, Material> CopiesFor(Renderer renderer)
                        => projectionOwner?.Owns(renderer) == true ? copies : sharedCopies;
                    foreach (var renderer in executionRenderers)
                    {
                        var partition = Partitions.FirstOrDefault(p => p.Source == renderer);
                        if (partition != null) { partition.Apply(sharedCopies); owner.ClaimRenderers(new[] { partition.Proxy }); continue; }
                        var assigned = renderer.sharedMaterials;
                        ownedRootScope?.ValidateOrdinaryPublicationSource(renderer, assigned);
                        var selectedCopies = CopiesFor(renderer);
                        bool changed = false;
                        for (int i = 0; i < DrawingCount(renderer, assigned.Length); i++)
                            if (assigned[i] && selectedCopies.TryGetValue(assigned[i], out var copy)) { assigned[i] = copy; changed = true; }
                        if (changed) renderer.sharedMaterials = assigned;
                        if (NeedsFrameService && ((!partialScope && projectionOwner == null) || routedRenderers.Contains(renderer))
                            && (preparedPlan?.CurrentRenderers.Contains(renderer) != true
                                || renderer is SkinnedMeshRenderer skinned && preparedPlan.PublishedCurrentArrays.ContainsKey(skinned))
                            && (renderer.renderingLayerMask & owner.ReservedRenderingLayerMask) == 0)
                        {
                            renderer.renderingLayerMask |= owner.ReservedRenderingLayerMask;
                            addedLayerBits.Add(renderer);
                        }
                    }
                    if (shaderSelections.Count != 0)
                        foreach (var renderer in executionRenderers)
                        {
                            var assigned = renderer.sharedMaterials;
                            selectionMaterials.Add(renderer, assigned);
                            foreach (var material in assigned.Where(material => material)) selectionShaders[material] = material.shader;
                        }
                    foreach (var slot in nativeSlots)
                        if (CopiesFor(slot.Renderer).TryGetValue(slot.Material, out var copy)) slot.Material = copy;
                    foreach (var slot in Multipass) slot.Apply(sharedCopies);
                    ownedRootScope?.CaptureApplied(sharedCopies);
                    // Native slots never belong to the rejected mixed native-resource profile.
                    // Other per-object registrations can still observe retained mixed arrays.
                    foreach (var partition in Partitions)
                        if (nativeRendererMaterials.ContainsKey(partition.Source)) nativeRendererMaterials[partition.Source] = partition.Source.sharedMaterials;
                    foreach (var pair in nativeRendererMaterials)
                        for (int index = 0; index < pair.Value.Length; index++)
                        {
                            var assigned = pair.Value;
                            if (!assigned[index]) continue;
                            if (index < DrawingCount(pair.Key, assigned.Length)
                                && CopiesFor(pair.Key).TryGetValue(assigned[index], out var copy)) assigned[index] = copy;
                            nativeMaterialShaders[assigned[index]] = assigned[index].shader;
                        }
                }
                catch { Restore(); throw; }
            }

            internal void PrepareDormantDescendantsBeforeCull(Camera camera)
            {
                if (disposed || IsQuarantinedOwnedRoot || camera != owner.TargetCamera || preparedPlan?.IsPreparedCameraSetPlan == true) return;
                if (!RequiresStructuralValidation) return;
                try { preparedPlan?.DormantStaticDescendants.Validate(true); }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); }
            }

            internal void PrepareRetainedBeforeCull(Camera camera, SceneLightSnapshot lights)
            {
                if (disposed || IsQuarantinedOwnedRoot || camera != owner.TargetCamera) return;
                try { foreach (var guard in retainedShadowGuards) if (guard.Active) guard.BeforeCull(camera, lights); }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); }
            }
            internal void ValidateRetainedFrame(Camera camera, UniversalLightData lights)
            {
                if (disposed || IsQuarantinedOwnedRoot) return;
                try
                {
                    if (RequiresStructuralValidation)
                    {
                        preparedPlan?.DormantStaticDescendants.Validate(false);
                        preparedPlan?.MixedStaticProjection?.ValidateServiceFrame();
                    }
                    foreach (var guard in retainedShadowGuards) guard.ValidateFrame(camera, lights);
                }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); }
            }

            internal void PrepareShaderSelections(Camera camera, bool? activeStereo = null)
            {
                if (disposed || !HasShaderSelections) return;
                if (selectionFailure != null) { SuppressFailedSelection(); return; }
                if (!RequiresStructuralValidation)
                {
                    if (camera != owner.TargetCamera) return;
                    foreach (var selection in shaderSelections) selection.Validate(camera, activeStereo);
                    return;
                }
                try
                {
                    ownedRootScope?.Validate();
                    if (activeStereo.HasValue)
                    {
                        preparedPlan?.DormantStaticDescendants.Validate(false);
                        preparedPlan?.MixedStaticProjection?.ValidateServiceFrame();
                    }
                    if (camera != owner.TargetCamera)
                    {
                        if (camera && camera.isActiveAndEnabled)
                        {
                            int mask = camera.cullingMask;
                            foreach (var renderer in renderers)
                                if (renderer && (mask & (1 << renderer.gameObject.layer)) != 0)
                                    throw new NotSupportedException("Another rendering camera can see an owned shader-selection root.");
                        }
                        return;
                    }
                    foreach (var pair in selectionMaterials)
                    {
                        if (!pair.Key) throw new NotSupportedException("An owned shader-selection renderer was destroyed before retirement.");
                        pair.Key.GetSharedMaterials(currentMaterials);
                        if (ownedRootScope?.ValidatePublishedReplacement(pair.Key, pair.Value, currentMaterials) == true) continue;
                        if (!currentMaterials.SequenceEqual(pair.Value)
                            || currentMaterials.Any(material => material && material.shader != selectionShaders[material]))
                            throw new NotSupportedException("An owned shader-selection Material or Shader slot changed; retire and register its new verified owner.");
                    }
                    foreach (var selection in shaderSelections)
                    {
                        foreach (var renderer in selectionRenderers[selection]) selection.ValidateRenderer(renderer);
                        selection.Validate(camera, activeStereo);
                    }
                }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is OperationCanceledException))
                {
                    QuarantineOwnedRoot(failure);
                }
            }

            internal void QuarantineOwnedRoot(Exception failure)
            {
                if (selectionFailure == null)
                {
                    selectionFailure = failure;
                    if (ownedRootScope != null)
                    {
                        owner.quarantinedOwnedRootCount++;
                        owner.RefreshCameraSources();
                    }
                    preparedPlan?.Failure?.Invoke(failure);
                }
                SuppressFailedSelection();
            }

            private void SuppressFailedSelection()
            {
                IReadOnlyList<Renderer> affected = ownedRootScope == null ? renderers : (IReadOnlyList<Renderer>)ownedRootScope.CollectQuarantineRenderers();
                for (int index = 0; index < affected.Count; index++)
                {
                    var renderer = affected[index];
                    if (!renderer) continue;
                    if (!selectionSuppression.ContainsKey(renderer)) selectionSuppression.Add(renderer, renderer.forceRenderingOff);
                    renderer.forceRenderingOff = true;
                }
            }

            internal void ValidatePerObject(bool transparent)
            {
                if (IsQuarantinedOwnedRoot) return;
                // Only mutable dispatch state is live. The stored variants were
                // replayed once while preparing the private Shader.
                if (NonInstancedCopies != null)
                    for (int i = 0; i < NonInstancedCopies.Count; i++)
                    {
                        var copy = NonInstancedCopies[i];
                        if (copy && (copy.renderQueue > RenderQueueRange.opaque.upperBound) != transparent) continue;
                        LoadedOrdinaryCameraShader.RequireOrdinaryDispatch(copy);
                    }
                if (!RequiresStructuralValidation) return;
                foreach (var material in nativeMaterialShaders.Keys)
                    if (!material) throw new NotSupportedException("A registered native per-object material was destroyed; unregister its clone.");
                foreach (var pair in nativeRendererMaterials)
                {
                    if (!pair.Key) throw new NotSupportedException("A renderer with native per-object requirements was destroyed; unregister its clone.");
                    pair.Key.GetSharedMaterials(currentMaterials);
                    if (ownedRootScope?.ValidatePublishedReplacement(pair.Key, pair.Value, currentMaterials) == true) continue;
                    if (currentMaterials.Count != pair.Value.Length || !currentMaterials.SequenceEqual(pair.Value)
                        || currentMaterials.Any(m => m && m.shader != nativeMaterialShaders[m]))
                        throw new NotSupportedException("A registered native per-object material/Shader slot changed; unregister and register its verified Shader/PPtr report association again.");
                }
                foreach (var slot in nativeSlots)
                {
                    if (!slot.Renderer.enabled || !slot.Renderer.gameObject.activeInHierarchy) continue;
                    if ((slot.Material.renderQueue > RenderQueueRange.opaque.upperBound) != transparent) continue;
                    if (!slot.Material.IsKeywordEnabled(SupportContract.Keyword) || !slot.Material.shader.isSupported)
                        throw new NotSupportedException("A registered native per-object compatibility program is disabled or unsupported; restore its owned material keyword before drawing.");
                    try { LegacyNativePerDrawServices.ValidateRenderer(slot.Renderer, slot.MaterialIndex, slot.Requirements); }
                    catch (NotSupportedException error)
                    {
                        throw new NotSupportedException("Native per-object resource check failed at frame " + Time.frameCount
                            + " for renderer " + slot.Renderer.GetInstanceID() + ", material slot " + slot.MaterialIndex + ": " + error.Message, error);
                    }
                }
            }

            internal IEnumerable<IReadOnlyDictionary<string, object>> CapturePerObjectEvidence(Camera camera)
            {
                foreach (var slot in nativeSlots)
                    if (slot.Renderer && slot.Material)
                    {
                        IReadOnlyDictionary<string, object> evidence;
                        try { evidence = LegacyRendererProbeEvidence.Capture(slot.Renderer, slot.MaterialIndex, camera); }
                        catch (Exception error)
                        {
                            // A stale slot or unproved diagnostic-only SH array must not
                            // hide the draw-readiness failure or claim resource delivery.
                            evidence = new Dictionary<string, object>
                            {
                                ["RendererInstanceId"] = slot.Renderer.GetInstanceID(), ["MaterialIndex"] = slot.MaterialIndex,
                                ["Frame"] = Time.frameCount, ["EvidenceError"] = error.ToString(), ["NativeGpuBindingVerified"] = false
                            };
                        }
                        yield return evidence;
                    }
            }

            private void ValidateNativePasses(Shader shader, ShaderConversionReport report, RetainedCameraRoleProof retained = null)
            {
                // The original ForwardBase pass is retained in the inactive fallback.
                // Only a converted, verified first subshader can omit that pass route.
                if (report.NativeUrpCamera != null)
                {
                    if (retained != null || !PreparedNativeUrpCameraSlots.MatchesShader(shader))
                        throw new NotSupportedException("Native camera draw lost the selected URP color pass.");
                    return;
                }
                bool authoredSelection = report.RuntimeRequirements.Any(requirement => requirement.Kind == OwnedShaderSelection.AuthoredPrimaryKind
                    && requirement.AuthoredSubshaderSelection != null);
                if (retained == null && OwnedUnlitMultipass.IsScheduled(report))
                {
                    OwnedUnlitMultipass.ValidateNativeShader(shader, report);
                    return;
                }
                var routes = (retained?.CameraRequirements ?? report.RuntimeRequirements).Where(r => r.Kind == "PassRouting").ToArray();
                if (routes.Length != 0)
                {
                    if ((!authoredSelection && shader.subshaderCount != 1) || shader.GetPassCountInSubshader(0) != 1) throw new NotSupportedException("ForwardBase routing requires exactly one native subshader and one pass; no multipass equivalence is assumed.");
                    foreach (var route in routes)
                    {
                        int subshader = route.SubShaderIndex ?? 0, pass = route.PassIndex ?? 0;
                        if (subshader != 0 || pass != 0) throw new NotSupportedException("Reported ForwardBase indices do not identify the native shader's single pass.");
                        string mode = shader.FindPassTagValue(subshader, pass, new ShaderTagId("LightMode")).name;
                        if (!string.Equals(mode, route.BindingName, StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException("Native pass LightMode does not match the reported ForwardBase route.");
                        if (!PassTags.Contains(mode)) PassTags.Add(mode);
                    }
                }
                else if (authoredSelection ? string.Equals(shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")).name,
                    "ForwardBase", StringComparison.OrdinalIgnoreCase) : HasNativeForwardBase(shader)) throw new NotSupportedException("Native ForwardBase pass has no corresponding routing requirement.");
                else if (report.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword"))
                {
                    if ((!authoredSelection && shader.subshaderCount != 1) || shader.GetPassCountInSubshader(0) != 1)
                        throw new NotSupportedException("The compatibility material must expose exactly one native subshader and pass.");
                    var mode = shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode"));
                    if (mode.name != "" && mode != new ShaderTagId("SRPDefaultUnlit") && mode != new ShaderTagId("UniversalForward") && mode != new ShaderTagId("UniversalForwardOnly"))
                        throw new NotSupportedException("The native pass is not routed by stock URP and has no verified ForwardBase requirement.");
                }
            }

            internal static bool HasNativeForwardBase(Shader shader)
            {
                for (int s = 0; s < shader.subshaderCount; s++)
                    for (int p = 0; p < shader.GetPassCountInSubshader(s); p++)
                        if (string.Equals(shader.FindPassTagValue(s, p, new ShaderTagId("LightMode")).name, "ForwardBase", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            private void Restore()
            {
                preparedValidation?.BeginRetirement();
                try { ownedRootScope?.RequireGroupMaterialRetirement(copies.Values); }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); throw; }
                try { preparedPlan?.DormantStaticDescendants.RequireSafeRetirement(); }
                catch (NotSupportedException failure) { QuarantineOwnedRoot(failure); throw; }
                foreach (var partition in Partitions)
                {
                    var conflict = partition.Restore();
                    if (conflict != null)
                    {
                        owner.partitionOwnershipConflicts.Add(conflict);
                        owner.FrameFailed(new InvalidOperationException(conflict));
                    }
                }
                owner.ReleaseRenderers(Partitions.Select(partition => partition.Proxy));
                foreach (var slot in Multipass) slot.Restore();
                IReadOnlyList<Renderer> affected = ownedRootScope == null ? renderers : (IReadOnlyList<Renderer>)ownedRootScope.CollectQuarantineRenderers();
                for (int index = 0; index < affected.Count; index++)
                {
                    var renderer = affected[index];
                    if (!renderer) continue;
                    var assigned = renderer.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < assigned.Length; i++)
                        foreach (var copy in copies)
                            if (assigned[i] == copy.Value) { assigned[i] = copy.Key; changed = true; break; }
                    if (changed) renderer.sharedMaterials = assigned;
                    // Remove only our reserved bit, preserving any later consumer changes to other bits.
                    if (addedLayerBits.Contains(renderer)) renderer.renderingLayerMask &= ~owner.ReservedRenderingLayerMask;
                }
                foreach (var selection in shaderSelections) selection.Dispose();
                shaderSelections.Clear(); retainedShadowGuards.Clear();
                foreach (var pair in selectionSuppression)
                    if (pair.Key && pair.Key.forceRenderingOff) pair.Key.forceRenderingOff = pair.Value;
                selectionSuppression.Clear(); selectionMaterials.Clear(); selectionShaders.Clear(); selectionRenderers.Clear();
                foreach (var copy in copies.Values) owner.DestroyOwnedObject(copy);
                copies.Clear();
                ordinaryOptionalAudio?.Dispose(); ordinaryOptionalAudio = null;
                addedLayerBits.Clear();
                preparedPlan?.DormantStaticDescendants.Retire();
            }

            /// <summary>Restores owned material slots and removes only the reserved layer bit. Destroys owned material copies. Idempotent.</summary>
            public void Dispose()
            {
                if (disposed) return;
                owner.CheckAccess();
                owner.changingRegistration = true;
                try { if (pilot != null) pilot.Unregister(); else Restore(); }
                finally { owner.changingRegistration = false; }
                owner.ReleaseRenderers(renderers);
                owner.registrations.Remove(this);
                if (IsQuarantinedOwnedRoot) owner.quarantinedOwnedRootCount--;
                owner.RefreshCounts();
                owner.Status.LastSuccessfulFrame = -1; disposed = true;
            }
        }
    }

    /// <summary>Last observed execution state. Inspect LastError and require a current LastSuccessfulFrame before claiming runtime service fulfillment.</summary>
    internal sealed class CompatibilityRuntimeStatus
    {
        internal int FrameCount { get; set; }
        internal int ForwardBaseRendererListSubmissions { get; set; }
        internal int OwnedMultipassDrawSubmissions { get; set; }
        internal int LastOwnedMultipassFrame { get; set; } = -1;
        internal int LastNativeResourceFrame { get; set; } = -1;
        internal int LastMixedPartitionValidationFrame { get; set; } = -1;
        internal int LastMixedPartitionSubmissionFrame { get; set; } = -1;
        internal string LastCameraName { get; set; }
        internal UrpCameraDepthFrame.DiagnosticSnapshot? DepthDescriptor { get; set; }
        /// <summary>Live registrations.</summary>
        public int RegistrationCount { get; internal set; }
        /// <summary>Registered clone renderers, including inactive ones.</summary>
        public int RendererCount { get; internal set; }
        /// <summary>Owned material copies; non-marker materials are not included.</summary>
        public int MaterialCopyCount { get; internal set; }
        /// <summary>Allocated camera-local constant buffers.</summary>
        public int BufferCount { get; internal set; }
        /// <summary>Bound renderer features; normally zero or one.</summary>
        public int FeatureCount { get; internal set; }
        /// <summary>Unity frame count when both camera phases last executed successfully, or -1 when unavailable/failed.</summary>
        public int LastSuccessfulFrame { get; internal set; } = -1;
        /// <summary>Unity frame count of the last opaque-phase execution, or -1.</summary>
        public int LastOpaqueFrame { get; internal set; } = -1;
        /// <summary>Unity frame count of the last transparent-phase execution, or -1.</summary>
        public int LastTransparentFrame { get; internal set; } = -1;
        /// <summary>Last camera instance identifier.</summary>
        public int LastCameraInstanceId { get; internal set; }
        /// <summary>Whether the last alias binding executed with the active XR pass enabled.</summary>
        public bool LastFrameWasStereo { get; internal set; }
        /// <summary>Realtime since startup, in seconds, at the last alias binding.</summary>
        public float LastExecutionTime { get; internal set; }
        /// <summary>Last runtime exception, or null. A failed camera phase is never recorded as fulfilled.</summary>
        public string LastError { get; internal set; }
    }
}
