using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Explicit controlled preview of converted original MONO/SPI materials on caller-owned complete asset clones.</summary>
    /// <remarks>Production LegacyShaderRuntime admission is unchanged. Use the creating Unity main thread outside rendering callbacks.
        /// This route submits resolved viewer passes using original meshes/current transforms or an explicitly enabled native particle RendererList. Audited captures use current camera pixels; original shadow/capture services remain unfulfilled.
    /// Particle draws require non-null slots; a narrow inactive null-body emitter can retain deferred suppression without a draw. Native playback may omit a trailing null disabled-trail slot without the adapter forcing array shape.
    /// Keep borrowed roots/materials/meshes/textures/content files alive until each disposed registration reports IsReleased.</remarks>
    public sealed partial class PreviewMonoShaderRuntime : IDisposable
    {
        /// <summary>Rendering-layer reservation for the explicitly enabled native particle viewer; caller-owned clones must clear it before registration.</summary>
        public const uint NativeParticleRenderingLayerMask = 0x40000000;
        private readonly int threadId = Thread.CurrentThread.ManagedThreadId;
        private readonly bool diagnosticNativeInputs;
        private readonly INativeShaderResources nativeResources;
        private readonly List<PreviewMonoShaderRegistration> registrations = new List<PreviewMonoShaderRegistration>();
        private readonly List<PreviewMonoBindings> retired = new List<PreviewMonoBindings>();
        internal LegacyShaderRuntimeHost.PreparedCameraSet PreparedCameraCohort;
        private PreviewRawStereoDepth rawStereoDepth;
        private PreviewTessellationDeviceCapabilities tessellationDevice, tessellationGeometryDevice;
        private Camera camera;
        private ScriptableRenderer renderer;
        private List<ScriptableRendererFeature> features;
        private PreviewMonoShaderRendererFeature feature;
        private int callbackDepth, cameraScope, contextScope;
        private int preparedCameraScopeDepth;
        private Camera preparedScopeCamera;
        private bool preparedScopeUnknown;
        internal bool HasOrderedPreparedNativeCull => !scopeUnknown && !preparedScopeUnknown
            && contextScope == 1 && preparedCameraScopeDepth == 1 && cameraScope == 0;
        private ScriptableRenderContext nativeRoleCameraContext;
        private int nativeRoleContextFrame = -1;
        private readonly List<RendererList> nativeRoleQuery = new List<RendererList>(1);
        private RendererListStatus? lastNativeRoleListStatus;
        private int nativeRoleListQueries, populatedNativeRoleLists, emptyNativeRoleLists;
        internal bool NativeRoleListPopulated(UnityEngine.Rendering.RenderGraphModule.RendererListHandle handle)
        {
            if (scopeUnknown || cameraScope != 1 || contextScope != 1 || nativeRoleContextFrame != Time.frameCount)
                throw new NotSupportedException("Native role visibility requires the exact current camera render context.");
            RendererList list = handle;
            nativeRoleQuery.Clear(); nativeRoleQuery.Add(list);
            nativeRoleCameraContext.PrepareRendererListsAsync(nativeRoleQuery);
            var status = nativeRoleCameraContext.QueryRendererListStatus(list);
            lastNativeRoleListStatus = status; nativeRoleListQueries++;
            if (status == RendererListStatus.kRendererListPopulated) { populatedNativeRoleLists++; return true; }
            if (status == RendererListStatus.kRendererListEmpty) { emptyNativeRoleLists++; return false; }
            throw new NotSupportedException("Native role RendererList population is unavailable before capture/submission (" + status + "); no first-use capture or geometry is guessed.");
        }
        private bool scopeUnknown, disposeRequested;
        private long generation;
        private bool requiresStructuralValidation = true, hasRegisteredWork;
        internal bool RequiresStructuralValidation => requiresStructuralValidation;
        // Rebuilt by registration/approval lifecycle events, never by a frame-success cache.
        internal void RefreshPreparedValidationPolicy()
        {
            requiresStructuralValidation = registrations.Count == 0 || registrations.Any(registration => registration.RequiresStructuralValidation);
            hasRegisteredWork = registrations.Any(registration => registration.HasDraws || registration.HasDeferredInactiveNullRenderers
                || registration.HasDormantLineRenderers || registration.HasDormantStaticRenderers
                || registration.HasSourceNullSprites || registration.HasNativeLegacyTrails);
        }
        private string error;
        private string rejectedInputLayout;
        private string visibilityError;
        private int lastFrame = -1, lastOpaqueFrame = -1, frames, draws;
        private int lastCompletedSchedulingFrame = -1;
        private int reservationFrame = -1;
        private long reservationGeneration = -1;
        private readonly List<ShaderTagId> reservationPasses = new List<ShaderTagId>();
        private readonly List<Material> reservationMaterials = new List<Material>();
        private readonly Dictionary<Shader, bool> reservationPassEligibility = new Dictionary<Shader, bool>();
        private readonly HashSet<Renderer> reservationOwners = new HashSet<Renderer>();
        private readonly List<Shader> schedulingShaders = new List<Shader>();
        private readonly List<PreviewMonoShaderRegistration> schedulingOwners = new List<PreviewMonoShaderRegistration>();
        private string cameraInputMode = "NotObserved";
        private int captureFrame = -1, namedCaptureCopies, objectCaptureCopies, captureWidth, captureHeight, captureSourceOrigin, captureTextureOrigin;
        private int urpSceneColorPackingFrame = -1;
        private int nativeUrpSceneColorCopyFrame = -1, nativeUrpSceneColorCopies;
        internal void ObserveNativeUrpSceneColorCopy()
        {
            if (nativeUrpSceneColorCopyFrame != Time.frameCount) { nativeUrpSceneColorCopyFrame = Time.frameCount; nativeUrpSceneColorCopies = 0; }
            nativeUrpSceneColorCopies++;
        }
        internal void ObserveUrpSceneColor(bool packed) { urpSceneColorPackingFrame = packed ? Time.frameCount : -1; }
        private readonly List<IReadOnlyDictionary<string, object>> nativeMeshParticleAdmissions = new List<IReadOnlyDictionary<string, object>>();
        internal void ObserveNativeMeshParticleAdmission(IReadOnlyDictionary<string, object> admission) => nativeMeshParticleAdmissions.Add(admission);
        // XR can be enabled before a newly loaded camera reports stereoEnabled.
        internal bool IsXrPreview => XRSettings.enabled || camera && camera.stereoEnabled;

        /// <summary>Creates an asset-free, unattached controlled-preview owner.</summary>
        /// <param name="enableDiagnosticNativeInputs">Explicitly permit reported controlled ambient/probe inputs, zeroed unused native fields, and absent TexCoord0, TexCoord1, TexCoord2 or TexCoord3 delegated to native mesh binding without a supplied value. Original SPS layouts and audited captures also require this opt-in; their preview inputs use current camera views and pixels. Default false rejects those requirements; original source delivery remains unverified.</param>
        public PreviewMonoShaderRuntime(bool enableDiagnosticNativeInputs = false) : this(enableDiagnosticNativeInputs, null) { }

        /// <summary>Creates a controlled preview owner with a borrowed verifier for retained native global-array groups.</summary>
        /// <param name="enableDiagnosticNativeInputs">Enable the existing explicit diagnostic input profiles.</param>
        /// <param name="nativeResources">Consumer-owned verifier, or null to reject external arrays. Keep it alive through all registration releases; this runtime never disposes it or replaces native material groups.</param>
        /// <remarks>Array eligibility is checked at registration; current-camera/current-frame fulfillment is checked before input preparation and queued drawing. External arrays retain static FPFC profiles unless a separate source-proved paired-view profile and optional view-invariant producer capability qualify the exact XR draw.</remarks>
        public PreviewMonoShaderRuntime(bool enableDiagnosticNativeInputs, INativeShaderResources nativeResources)
            : this(enableDiagnosticNativeInputs, nativeResources, PreviewSceneColorSource.ControlledFirstUse) { }

        /// <summary>Creates a preview using an explicit target-pipeline scene-color policy.</summary>
        /// <param name="enableDiagnosticNativeInputs">Enable the existing diagnostic input profiles.</param>
        /// <param name="nativeResources">Borrowed external-input provider, retained through deferred release.</param>
        /// <param name="sceneColorSource">Select URP's opaque scene instead of reconstructing the original capture timing.</param>
        /// <remarks>The URP mapping currently supports direct controlled draws with resolved native opaque-copy textures.
        /// Native stock capture arrays and reflection/particle capture roles retain their separate qualification.</remarks>
        public PreviewMonoShaderRuntime(bool enableDiagnosticNativeInputs, INativeShaderResources nativeResources,
            PreviewSceneColorSource sceneColorSource)
        {
            if (sceneColorSource != PreviewSceneColorSource.ControlledFirstUse && sceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                throw new ArgumentOutOfRangeException(nameof(sceneColorSource));
            diagnosticNativeInputs = enableDiagnosticNativeInputs; this.nativeResources = nativeResources;
            SceneColorSource = sceneColorSource;
        }

        /// <summary>Immutable scene-color policy for this camera owner; it never changes original bundle bytes.</summary>
        public PreviewSceneColorSource SceneColorSource { get; }
        internal bool UsesUrpSceneColor => SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture;
        /// <summary>True while registrations, an attachment or private native resources remain owned. Continue PumpCleanup after Dispose.</summary>
        public bool HasOutstandingOwnership => currentStockPartition != null || currentStockTags != null || currentStockOwners.Count != 0 || currentForwardOwners.Count != 0 || opaqueDepthProducers.Count != 0 || retiredOpaqueDepth.Count != 0 || registrations.Count != 0 || feature || retired.Count != 0 || retiredShadows.Count != 0 || nativeRoleTextures.Count != 0 || rawStereoDepth != null || tessellationDevice != null || tessellationGeometryDevice != null;

        /// <summary>Checks a parsed exact layout against the current XR mode; actual material and renderer inputs are checked during registration.</summary>
        /// <remarks>The first tessellation check initializes one owned device-query texture outside rendering. Dispose and pump cleanup
        /// even after a failed check. Keep the Unity graphics device stable for this runtime's lifetime; recreate the runtime after device recreation.</remarks>
        public bool CanSupport(PreviewMonoShaderContract contract, out string reason)
        {
            CheckAccess(); reason = null;
            if (contract == null) { reason = "An exact converted preview Shader contract is required."; return false; }
            if (UsesUrpSceneColor && contract.Capture != null && !contract.UsesNativeUrpSceneColor
                && (contract.ParticleRole != null || contract.NativeReflection != null
                    || contract.PreparedNamedCaptureMaterial != null || PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract)))
            { reason = "URP scene-color mapping currently requires a direct controlled capture draw; native stock, reflection and particle capture roles need their separate target mapping."; return false; }
            if (contract.CurrentBloomFog)
            {
                if (!diagnosticNativeInputs || !(nativeResources is ICurrentBloomFogSource bloom))
                { reason = "Current bloom requires an explicit observed camera producer."; return false; }
                if (!bloom.CanSupportBloomFog(out reason)) return false;
                foreach (var requirement in CurrentBloomLightRequirements(contract))
                    if (!nativeResources.CanSupport(requirement, out reason)) return false;
            }
            if (contract.UsesControlledPairedAttachments && (!IsXrPreview || !diagnosticNativeInputs))
            { reason = "Shared viewport0 requires the explicitly controlled paired-eye current-camera route."; return false; }
            if (IsXrPreview && contract.RequiresSingleViewCamera)
            { reason = "Consumed original source viewport arrays require their native viewport delivery; the current SPI array preview does not supply it."; return false; }
            if (contract.Capture != null && contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpsCapture")
                && contract.MaterialPassSelection == null)
            { reason = "Original-source capture requires an exact resolved Material feature family."; return false; }
            if (contract.RequiresNativeGlobalArrayProvider)
            {
                if (contract.HasXrNativeArrayRoute && !IsXrPreview)
                { reason = "An XR-qualified native array route cannot change to FPFC after selection."; return false; }
                if (!diagnosticNativeInputs || IsXrPreview && !contract.HasXrNativeArrayProfile || contract.MaterialPassSelection == null
                    || !contract.NativeMaterialOwner(contract.MaterialPassSelection.Source).HasValue)
                { reason = "Native external arrays require exact resolved static FPFC Material ownership and feature selection."; return false; }
                if (IsXrPreview && !contract.CanSupportXrNativeArrays(nativeResources, out reason)) return false;
                if (!contract.CanSupportNativeGlobalArrayProvider(nativeResources, out reason)) return false;
            }
            if ((contract.NativeReflection != null || contract.CurrentUrpForward != null) && (!diagnosticNativeInputs || !IsXrPreview))
            { reason = "Native reflection requires its explicit controlled paired-camera preview route."; return false; }
            if (contract.NativeReflection == null && contract.CurrentUrpForward == null && !PreviewMonoBindings.CanSupportLayout(contract, diagnosticNativeInputs, out reason)) return false;
            try
            {
                CompatibilityRuntime.ValidateEnvironment();
                if (Shader.IsKeywordEnabled(SupportContract.Keyword)) throw new NotSupportedException("Keep the compatibility marker disabled globally; only owned preview materials may select it.");
                if (contract.PairedGeometry != null || contract.SourceControlGeometry != null && contract.TriangleGeometryStage || contract.UsesTessellationGeometry)
                {
                    if (!SystemInfo.supportsGeometryShaders) throw new NotSupportedException("Paired geometry requires native geometry-stage support.");
                }
                else if (!SystemInfo.supportsRenderTargetArrayIndexFromVertexShader) throw new NotSupportedException("Vertex-stage render-target array index support is required.");
                if (contract.Tessellation != null)
                {
                    if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
                    bool geometry = contract.UsesTessellationGeometry;
                    var device = geometry ? tessellationGeometryDevice : tessellationDevice;
                    if (device == null)
                    {
                        CheckMutation(); device = new PreviewTessellationDeviceCapabilities();
                        if (geometry) tessellationGeometryDevice = device; else tessellationDevice = device;
                        device.Initialize(geometry);
                    }
                    device.Validate();
                }
                return true;
            }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
        }

        /// <summary>Checks whether the exact contract fits the diagnostic native skinned UnityPerDraw160/176 consumed prefix; ordinary176 additionally requires exact selected-program read confinement.</summary>
        /// <param name="contract">Exact converted Shader metadata, or null.</param>
        /// <returns>True only for this diagnostic owner and the supported consumed prefix. Native delivery remains unverified.</returns>
        /// <remarks>This checks metadata only. It does not prove native buffer delivery or production admission, and does not alter default registration behavior.</remarks>
        public bool CanUseNativeSkinnedPerDraw(PreviewMonoShaderContract contract)
        {
            CheckAccess();
            return diagnosticNativeInputs && contract != null && PreviewMonoBindings.CanUseNativeSkinnedLayout(contract);
        }

        /// <summary>Checks every ordered camera pass against the diagnostic native skinned prefix.</summary>
        /// <param name="passes">Exact material-resolved camera passes, or null.</param>
        /// <returns>True when every pass has the supported prefix; actual native delivery remains unverified.</returns>
        public bool CanUseNativeSkinnedPerDraw(PreviewMaterialPassSet passes)
        {
            CheckAccess();
            return passes != null && passes.Contracts.All(CanUseNativeSkinnedPerDraw);
        }

        /// <summary>Appends one temporary owned feature to the camera's active Forward renderer. Other features retain their order.</summary>
        /// <returns>A reversible attachment; dispose outside rendering callbacks before replacing the camera/renderer.</returns>
        public IDisposable Attach(Camera targetCamera)
        {
            CheckMutation(); if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
            if (feature) throw new InvalidOperationException("Dispose the existing controlled-preview attachment first.");
            if (!targetCamera) throw new ArgumentNullException(nameof(targetCamera));
            CompatibilityRuntime.ValidateEnvironment();
            var settings = targetCamera.GetComponent<UniversalAdditionalCameraData>();
            if (!settings || settings.renderType != CameraRenderType.Base) throw new NotSupportedException("Controlled preview requires the existing URP base camera.");
            var targetRenderer = settings.scriptableRenderer;
            PinnedUrpContract.ValidateRenderer(targetRenderer, false, true);
            var list = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(targetRenderer);
            if (list == null) throw new NotSupportedException("The active native renderer feature list is unavailable.");
            var owned = ScriptableObject.CreateInstance<PreviewMonoShaderRendererFeature>();
            owned.hideFlags = HideFlags.HideAndDontSave;
            camera = targetCamera; renderer = targetRenderer; features = list;
            try
            {
                feature = owned; owned.Bind(this); owned.Create(); owned.SetActive(true);
                LegacyCameraSetRendererFeature.AddMonoFeature(targetRenderer, list, owned);
                RenderPipelineManager.beginContextRendering += BeginContext; RenderPipelineManager.endContextRendering += EndContext;
                RenderPipelineManager.beginCameraRendering += BeginCamera; RenderPipelineManager.endCameraRendering += EndCamera;
                generation++; return new Attachment(this, owned);
            }
            catch { list.Remove(owned); owned.Unbind(); owned.Dispose(); Object.Destroy(owned); feature = null; throw; }
        }

        /// <summary>Registers converted materials through exact loaded Shader identities. Unmapped shaders remain on their stock native route.</summary>
        /// <param name="root">Caller-owned clone; restore its authored forceRenderingOff state before registration.</param>
        /// <param name="shaderContracts">Exact native Shader objects from the loader, each paired with its converted object contract. Omit unchanged/unconverted shaders.</param>
        /// <returns>A registration with explicit viewer-only diagnostics and deferred cleanup state.</returns>
        /// <remarks>Fully serviced MeshRenderers temporarily own forceRenderingOff to prevent stock duplicate draws.
        /// A mixed single-submesh opaque renderer keeps its unchanged slots on the original renderer and partitions only converted slots for direct submission.
        /// Mixed transparent/multi-submesh, skinned renderers and particles outside the explicit native billboard profile, property blocks, batching, LOD groups, lightmaps and additional streams reject without drawing replacements.
        /// Visibility remains caller-owned through enabled/GameObject activity. Keep serviced geometry visible only to the attached camera.
        /// Do not change owned material arrays or forceRenderingOff until unregistering. MeshRenderer holders with no stored mesh remain untouched and explicitly unserviced.</remarks>
        public PreviewMonoShaderRegistration Register(GameObject root, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts)
            => Register(root, null, shaderContracts);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration Register(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts)
            => Register(root, ignoredTextOwners, shaderContracts, false);

        /// <summary>Registers converted viewer materials, optionally including the bounded native particle profile.</summary>
        /// <param name="root">Caller-owned clone root retained until the disposed registration is released.</param>
        /// <param name="shaderContracts">Exact native Shader identities and their converted metadata contracts.</param>
        /// <param name="enableNativeParticleViewer">Permit native billboard RendererList delivery with one converted body slot when trails are disabled, or converted body/trail slots when enabled. Explicit FPFC diagnostics also support authored None-mode trails with unchanged dormant body slot0 and converted trail slot1. Exact matrix layouts are required. The two-argument overload disables this route; deferred shader services remain unfulfilled.</param>
        /// <returns>The owned registration; dispose it and pump cleanup before releasing borrowed assets.</returns>
        /// <remarks>The same thread, camera, ownership and rejection requirements as the two-argument overload apply.
        /// Active particle slots require non-null materials. None-mode trails may retain a genuinely null dormant body0;
        /// qualified inactive null-body Billboard emitters may stay deferred without drawing.
        /// Native playback may omit a trailing null slot while trails are disabled; the adapter does not restore padding.</remarks>
        public PreviewMonoShaderRegistration Register(GameObject root, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, bool enableNativeParticleViewer)
            => Register(root, null, shaderContracts, enableNativeParticleViewer);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration Register(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, bool enableNativeParticleViewer)
            => RegisterCore(root, shaderContracts, enableNativeParticleViewer, null, false, ignoredTextOwners: ignoredTextOwners);

        /// <summary>Explicitly permits native skinned slot submission for complete caller-owned renderers containing converted viewer materials.</summary>
        /// <param name="root">Caller-owned clone, retained with its original meshes, bone identities and materials until registration release.</param>
        /// <param name="shaderContracts">Exact converted viewer Shader identities and parsed contracts.</param>
        /// <param name="nativeSkinnedShaderReports">Exact converted narrow Shader identities for other slots on those renderers. Reports must have preexisting-SPI vertex conversions and no runtime requirements or buffer plans.</param>
        /// <param name="enableNativeParticleViewer">Also permit the existing bounded native particle profile.</param>
        /// <returns>A reversible viewer registration; native skinning and GPU delivery require target-player verification.</returns>
        /// <remarks>Original material arrays, meshes, skin weights, bones and blend shapes remain resident. Each original slot selects its original submesh through DrawRenderer.
        /// A triangle geometry-stage viewer additionally requires the exact three-stage source/read certificate and the explicit native176 prefix option.
        /// Its source, owned and tint-original Materials must have no UnityPerDraw override. The clone stays suppressed after an ownership failure until disposal;
        /// disposal restores an observed external false visibility replacement if the adapter's temporary true suppression still remains.
        /// The registration owns forceRenderingOff once to prevent stock duplicate draws; enabled and GameObject activity remain caller-owned.
        /// No skinning bake, material compaction, provider, original shadow/capture/multipass scheduler or production admission is supplied.
        /// Other skinned slots must have exact service-free reports; property blocks, batching, LOD/sorting groups, lightmaps and custom sorting remain rejected.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeSkinnedSlots(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeSkinnedShaderReports, bool enableNativeParticleViewer = false)
            => RegisterWithNativeSkinnedSlots(root, null, shaderContracts, nativeSkinnedShaderReports, enableNativeParticleViewer);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeSkinnedSlots(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeSkinnedShaderReports, bool enableNativeParticleViewer = false)
        {
            if (nativeSkinnedShaderReports == null) throw new ArgumentNullException(nameof(nativeSkinnedShaderReports));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeSkinnedShaderReports, false, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers static companion slots with immutable whole-source and exact native owning-getter proofs.</summary>
        /// <param name="root">Borrowed complete clone and original renderer/material arrays, retained through release.</param>
        /// <param name="shaderContracts">Existing exact controlled viewer Shader contracts.</param>
        /// <param name="nativeCompanionShaderReports">Existing service-free reports for every native companion slot.</param>
        /// <param name="companions">Subset with exact owning-getter and complete-source proofs for retaining their static Material flags.</param>
        /// <param name="materialPasses">Optional existing exact-Material camera-pass selections, with their unchanged providers and guards.</param>
        /// <param name="enableNativeParticleViewer">Retain the existing separately guarded particle viewer; proofs do not admit companions on particles.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing explicit skinned prefix. Skinned companion Material flags remain strict.</param>
        /// <returns>A reversible registration retaining every original source Material flag and slot.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="InvalidDataException">Proof/report/native Shader owning identities disagree.</exception>
        /// <exception cref="NotSupportedException">A source, geometry or input contract is unsupported.</exception>
        /// <remarks>Only complete static native companion slots gain the flag-retention profile. The source flag is independent
        /// of SPI eye instancing and is snapshotted/rechecked before uploads and queued draws. All existing geometry, resource,
        /// pass, property-block and cleanup restrictions remain. This API supplies no object-instancing or native input producer.</remarks>
        public PreviewMonoShaderRegistration RegisterWithVerifiedNativeCompanionSlots(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> companions,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, bool enableNativeParticleViewer = false, bool enableDiagnosticNativeSkinnedPerDraw = false)
            => RegisterWithVerifiedNativeCompanionSlots(root, null, shaderContracts, nativeCompanionShaderReports, companions, materialPasses, enableNativeParticleViewer, enableDiagnosticNativeSkinnedPerDraw);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithVerifiedNativeCompanionSlots(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> companions, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, bool enableNativeParticleViewer = false, bool enableDiagnosticNativeSkinnedPerDraw = false)
        {
            CheckMutation(); if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
            if (companions == null || nativeCompanionShaderReports == null) throw new ArgumentNullException();
            var reports = nativeCompanionShaderReports.ToDictionary(pair => pair.Key, pair => pair.Value);
            var profiles = companions.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var pair in profiles)
            {
                if (pair.Value == null || pair.Key != pair.Value.Shader || !reports.TryGetValue(pair.Key, out var report)
                    || !ReferenceEquals(report, pair.Value.Proof.Report)) throw new InvalidDataException("Verified companion profile key/report differs from its exact native Shader.");
                pair.Value.Validate();
            }
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, reports, true, materialPasses,
                enableDiagnosticNativeSkinnedPerDraw: enableDiagnosticNativeSkinnedPerDraw, verifiedNativeCompanions: profiles, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Uses the existing registration route with an explicit diagnostic engine-owned UnityPerDraw160/176 prefix for native skinned slots.</summary>
        /// <param name="root">Borrowed caller-owned clone retained until registration release.</param>
        /// <param name="shaderContracts">Exact converted ordinary viewer Shader contracts.</param>
        /// <param name="nativeSkinnedShaderReports">Exact service-free companion reports for the existing registration route.</param>
        /// <param name="enableNativeParticleViewer">Permit only the existing native particle profile.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Explicitly delegate only the exact consumed skinned prefix (160 bytes, or176 with capture or selected-program read confinement) to native DrawRenderer. Default overloads retain private matrix bindings.</param>
        /// <returns>A reversible diagnostic registration. Native engine buffer delivery and rendering still require target-player verification.</returns>
        /// <remarks>Requires diagnostic inputs. Other layouts reject. Original geometry, materials, bones, visibility ownership and cleanup remain unchanged.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeSkinnedSlots(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeSkinnedShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
            => RegisterWithNativeSkinnedSlots(root, null, shaderContracts, nativeSkinnedShaderReports, enableNativeParticleViewer, enableDiagnosticNativeSkinnedPerDraw);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeSkinnedSlots(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeSkinnedShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
        {
            if (nativeSkinnedShaderReports == null) throw new ArgumentNullException(nameof(nativeSkinnedShaderReports));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeSkinnedShaderReports, false, null, enableDiagnosticNativeSkinnedPerDraw, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Explicitly permits service-free native companions beside converted viewer slots on complete static or skinned renderers.</summary>
        /// <param name="root">Caller-owned clone retained with its original material arrays, meshes and textures until registration release.</param>
        /// <param name="shaderContracts">Exact loaded viewer Shader identities and parsed converted contracts.</param>
        /// <param name="nativeCompanionShaderReports">Exact loaded companion Shader identities paired by the caller with their converted reports. Each report must have preexisting-SPI vertex conversions, no stage conversions, requirements or buffer plans, and one supported unmarked stock URP pass.</param>
        /// <param name="enableNativeParticleViewer">Also permit the existing bounded native particle profile; native companions are not accepted on particles.</param>
        /// <returns>A reversible registration; queued submissions alone do not prove target-player rendering.</returns>
        /// <remarks>Each static renderer requiring companions must have complete non-null slot coverage, at least one material per submesh and no material instancing.
        /// Static slots submit their original mesh, current finite invertible matrix, material and submesh through DrawMesh; skinned slots retain the existing native DrawRenderer route.
        /// Property blocks, batching, LOD/sorting groups, lightmaps, additional streams and custom sorting remain rejected.
        /// The owner suppresses stock draws once without compacting material arrays. A null-slot-only static failure below an inactive descendant of an active root may remain deferred and suppressed; activation or changed ownership requires re-registration. Native Animators remain unchanged.
        /// Default Register and RegisterWithNativeSkinnedSlots do not enable static native companions.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeCompanionSlots(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false)
            => RegisterWithNativeCompanionSlots(root, null, shaderContracts, nativeCompanionShaderReports, enableNativeParticleViewer);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeCompanionSlots(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false)
        {
            if (nativeCompanionShaderReports == null) throw new ArgumentNullException(nameof(nativeCompanionShaderReports));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports, true, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Uses the existing registration route with an explicit diagnostic engine-owned UnityPerDraw160/176 prefix for native skinned slots.</summary>
        /// <param name="root">Borrowed caller-owned clone retained until registration release.</param>
        /// <param name="shaderContracts">Exact converted ordinary viewer Shader contracts.</param>
        /// <param name="nativeCompanionShaderReports">Exact service-free companion reports for the existing registration route.</param>
        /// <param name="enableNativeParticleViewer">Permit only the existing native particle profile.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Explicitly delegate only the exact consumed skinned prefix (160 bytes, or176 with capture or selected-program read confinement) to native DrawRenderer. Default overloads retain private matrix bindings.</param>
        /// <returns>A reversible diagnostic registration. Native engine buffer delivery and rendering still require target-player verification.</returns>
        /// <remarks>Requires diagnostic inputs. Other layouts reject. Original geometry, materials, bones, visibility ownership and cleanup remain unchanged.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeCompanionSlots(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
            => RegisterWithNativeCompanionSlots(root, null, shaderContracts, nativeCompanionShaderReports, enableNativeParticleViewer, enableDiagnosticNativeSkinnedPerDraw);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeCompanionSlots(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
        {
            if (nativeCompanionShaderReports == null) throw new ArgumentNullException(nameof(nativeCompanionShaderReports));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports, true, null, enableDiagnosticNativeSkinnedPerDraw, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers exact ordered camera-pass profiles for individual original Materials under explicit camera-input diagnostics.</summary>
        /// <param name="root">Borrowed caller-owned clone, meshes and original non-null materials retained until registration release.</param>
        /// <param name="shaderContracts">Exact ordinary single-pass viewer identities; existing contracts remain strict.</param>
        /// <param name="materialPasses">Exact original Materials resolved from complete converted camera-pass families. Relevant selector changes reject until re-registration.</param>
        /// <param name="nativeCompanionShaderReports">Exact service-free reports for complete static/skinned companion slots; may be empty.</param>
        /// <param name="enableNativeParticleViewer">Permit the existing native RendererList profiles and structurally qualified camera passes on original particle bodies with disabled trails.</param>
        /// <returns>A reversible registration with private bindings per Material and pass; original producers and full native delivery remain unfulfilled.</returns>
        /// <remarks>Requires the attached single-view or native two-eye SPI camera and explicit diagnostic inputs. Consumed source viewport arrays remain single-view.
        /// Source pass order, active/non-null material slots and submeshes are retained. Native particle playback may omit one trailing null disabled-trail slot;
        /// the adapter keeps active materials attached and does not force array shape. Compatible SpriteRenderers retain native generated geometry/color/flip,
        /// original slots and blocks, with actual Sprite textures borrowed by unique private pass copies. Changed Sprite inputs require re-registration;
        /// native buffer/resource delivery remains unqualified. Material-resolved no-depth MONO LineRenderers retain
        /// native points/curves/color/alignment/space/lighting/shadows and unchanged source slots/blocks. Complete consumed
        /// property/state/buffer overrides or changed geometry/selectors reject until re-registration. Generated line
        /// geometry and original source delivery require target-player qualification. Inactive null-slot static deferral has the same ownership and activation guard as RegisterWithNativeCompanionSlots. Enabled native particle diagnostics can also defer an inactive Billboard emitter with enabled trails and exact [null, converted trail] slots; active null slots remain unsupported.
        /// Selector-only Sprite normal profiles may coexist with the same exact report/pass Shader default for other Materials;
        /// the selected Material must occur only in complete Sprite slots. A certified sole-pass authored static Material-group selection
        /// may coexist with its exact report/pass/primary-count ordinary Shader default, retaining other Material users and all static input,
        /// slot and property-block guards. Default registration APIs do not admit these profiles.</remarks>
        public PreviewMonoShaderRegistration RegisterWithMaterialCameraPasses(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false)
            => RegisterWithMaterialCameraPasses(root, null, shaderContracts, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithMaterialCameraPasses(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false)
        {
            if (materialPasses == null || materialPasses.Count == 0) throw new ArgumentException("At least one exact original Material camera-pass profile is required.", nameof(materialPasses));
            if (nativeCompanionShaderReports == null) throw new ArgumentNullException(nameof(nativeCompanionShaderReports));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports, true, materialPasses, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Uses the existing registration route with an explicit diagnostic engine-owned UnityPerDraw160/176 prefix for native skinned slots.</summary>
        /// <param name="root">Borrowed caller-owned clone retained until registration release.</param>
        /// <param name="shaderContracts">Exact converted ordinary viewer Shader contracts.</param>
        /// <param name="materialPasses">Exact resolved Material camera-pass profiles, with their metadata-specific input restrictions.</param>
        /// <param name="nativeCompanionShaderReports">Exact service-free companion reports for the existing registration route.</param>
        /// <param name="enableNativeParticleViewer">Permit only the existing native particle profile.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Explicitly delegate only the exact consumed skinned prefix (160 bytes, or176 with capture or selected-program read confinement) to native DrawRenderer. Default overloads retain private matrix bindings.</param>
        /// <returns>A reversible diagnostic registration. Native engine buffer delivery and rendering still require target-player verification.</returns>
        /// <remarks>Requires diagnostic inputs. Other layouts reject. Original geometry, materials, bones, visibility ownership and cleanup remain unchanged.</remarks>
        public PreviewMonoShaderRegistration RegisterWithMaterialCameraPasses(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
            => RegisterWithMaterialCameraPasses(root, null, shaderContracts, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer, enableDiagnosticNativeSkinnedPerDraw);

        private static readonly IReadOnlyDictionary<Shader, PreviewMonoShaderContract> NoPooledCaptureShaderDefaults =
            new Dictionary<Shader, PreviewMonoShaderContract>();
        private static readonly IReadOnlyDictionary<Shader, ShaderConversionReport> NoPooledCaptureCompanions =
            new Dictionary<Shader, ShaderConversionReport>();

        /// <summary>Registers one inactive pooled renderer for transparent named capture from URP's opaque image.</summary>
        /// <remarks>Cold admission and active validation are unchanged. An inactive owner cannot draw, so repeated
        /// renderer and Material checks are deferred until next activation. Camera and resource validation remain active.
        /// The caller must retain the complete renderer and Material slots until ordered retirement.</remarks>
        public PreviewMonoShaderRegistration RegisterPrewarmedCapture(Renderer renderer,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => RegisterPrewarmedCaptureCore(renderer, materialPasses, scopeToRenderer: false);

        /// <summary>Registers one exact inactive pooled renderer for transparent named URP scene capture.</summary>
        /// <remarks>Other renderers in its hierarchy keep their existing stock behavior. Admission checks the complete
        /// Material array on the specified renderer. The consumer retains the renderer and its original block, mesh,
        /// and finalized Material slots through native retirement. The pre-transparent image excludes host transparents.</remarks>
        public PreviewMonoShaderRegistration RegisterPrewarmedRendererCapture(Renderer renderer,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => RegisterPrewarmedCaptureCore(renderer, materialPasses, scopeToRenderer: true);

        private PreviewMonoShaderRegistration RegisterPrewarmedCaptureCore(Renderer renderer,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, bool scopeToRenderer)
        {
            CheckMutation();
            if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer) || !renderer || renderer.gameObject.activeInHierarchy
                || !UsesUrpSceneColor)
                throw new NotSupportedException("Prewarmed capture needs an inactive mesh renderer and the URP opaque image route.");
            var renderers = scopeToRenderer ? null : renderer.GetComponentsInChildren<Renderer>(true);
            if ((!scopeToRenderer && (renderers.Length != 1 || renderers[0] != renderer))
                || materialPasses == null || materialPasses.Count == 0)
                throw new NotSupportedException("Prewarmed capture owns one complete renderer and its exact Material pass families.");
            if (scopeToRenderer)
            {
                var slots = new HashSet<Material>(renderer.sharedMaterials);
                if (slots.Count != materialPasses.Count || slots.Any(material => !material || !materialPasses.ContainsKey(material)))
                    throw new NotSupportedException("Scoped prewarmed capture requires pass families for exactly the renderer's complete Material array.");
            }
            foreach (var pair in materialPasses)
            {
                if (!pair.Key || pair.Value == null || pair.Key.renderQueue <= 2500 || pair.Value.Contracts.Length == 0)
                    throw new NotSupportedException("Prewarmed capture requires an admitted transparent Material pass family.");
                foreach (var contract in pair.Value.Contracts)
                    if (contract.Capture == null || !contract.Capture.Named || contract.NativeReflection != null
                        || contract.ParticleRole != null || contract.PreparedNamedCaptureMaterial != null
                        || PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract))
                        throw new NotSupportedException("Prewarmed capture admits ordinary controlled named capture draws only.");
            }
            var registration = RegisterCore(renderer.gameObject, NoPooledCaptureShaderDefaults, false,
                NoPooledCaptureCompanions, true, materialPasses, renderer is SkinnedMeshRenderer,
                prewarmedCaptureRenderer: scopeToRenderer ? renderer : null);
            registration.DeferChecksWhileInactive = true;
            return registration;
        }

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithMaterialCameraPasses(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer, bool enableDiagnosticNativeSkinnedPerDraw)
        {
            if (nativeCompanionShaderReports == null) throw new ArgumentNullException(nameof(nativeCompanionShaderReports));
            if (materialPasses == null || materialPasses.Count == 0) throw new ArgumentException("At least one exact Material camera-pass profile is required.", nameof(materialPasses));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports, true, materialPasses, enableDiagnosticNativeSkinnedPerDraw, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Temporarily probes original native mesh-particle bodies with ordered material camera passes under explicit FPFC diagnostics.</summary>
        /// <param name="root">Borrowed caller-owned clone retained until registration release.</param>
        /// <param name="shaderContracts">Exact ordinary single-pass viewer identities.</param>
        /// <param name="materialPasses">Exact original Materials with complete ordered base0/Outline2 camera-pass metadata.</param>
        /// <param name="nativeCompanionShaderReports">Exact service-free reports for other static/skinned slots.</param>
        /// <param name="enableNativeParticleViewer">Also permit the unchanged native billboard RendererList profile.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the separately guarded native skinned matrix-prefix route for compatible companion slots; default false.</param>
        /// <returns>A reversible diagnostic registration; native generated geometry and physical instance0 require target-player proof.</returns>
        /// <remarks>Requires explicit diagnostic inputs and a non-stereo camera. This temporary probe preserves the original one-particle mesh body and simulation,
        /// material arrays and its original body-only or unused-null-trail array shape. It owns forceRenderingOff and a reversible enableGPUInstancing=false clone override.
        /// Each camera pass uses separate bindings without an emitter-matrix replacement. The exact Cherry shade base0 null-texture profile additionally leaves
        /// its whole compiled $Globals on the native owned Material copy; native values/default texture delivery remain unqualified. Default registration methods do not enable this probe.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeMeshParticleProbe(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false, bool enableDiagnosticNativeSkinnedPerDraw = false)
            => RegisterWithNativeMeshParticleProbe(root, null, shaderContracts, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer, enableDiagnosticNativeSkinnedPerDraw);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeMeshParticleProbe(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeParticleViewer = false, bool enableDiagnosticNativeSkinnedPerDraw = false)
        {
            if (materialPasses == null || materialPasses.Count == 0) throw new ArgumentException("At least one exact original Material camera-pass profile is required.", nameof(materialPasses));
            if (nativeCompanionShaderReports == null) throw new ArgumentNullException(nameof(nativeCompanionShaderReports));
            CheckMutation(); nativeMeshParticleAdmissions.Clear();
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports, true, materialPasses, enableDiagnosticNativeSkinnedPerDraw, enableNativeMeshParticleProbe: true, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers converted routes while owning complete dormant source-null Shader renderers without drawing them.</summary>
        /// <param name="root">Active borrowed complete preview clone retained until release.</param>
        /// <param name="shaderContracts">Exact non-opaque Shader identities and supported converted viewer contracts.</param>
        /// <param name="dormantSourceNullHandoff">Exact caller-proven serialized-null Material owners; complete RequireRegistration before exposing the clone.</param>
        /// <param name="materialPasses">Optional exact original Material camera-pass profiles for other renderers.</param>
        /// <param name="nativeCompanionShaderReports">Optional exact service-free native companion reports for other renderers.</param>
        /// <param name="enableNativeParticleViewer">Enable the existing bounded native particle viewer route for other renderers.</param>
        /// <param name="enableNativeStaticCompanions">Enable existing complete static companion slots for other renderers.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Enable existing diagnostic native skinned per-draw delivery for other renderers.</param>
        /// <param name="enableNativeMeshParticleProbe">Enable the existing explicit native mesh-particle diagnostic route for other renderers.</param>
        /// <returns>A reversible registration. Dormant owners supply no viewer, pass, geometry or input service.</returns>
        /// <exception cref="NotSupportedException">A pinned owner activates, changes identity/profile or loses suppression; unregister and re-register.</exception>
        /// <remarks>Use on the creating Unity main thread outside rendering after Attach. Opaque Shaders cannot be report keys.
        /// The owner changes only forceRenderingOff for dormant owners and restores it only while still owned.
        /// Ordinary Register overloads retain their existing strict behavior.</remarks>
        public PreviewMonoShaderRegistration RegisterWithDormantSourceNullShaders(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null,
            bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false,
            bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableNativeMeshParticleProbe = false)
            => RegisterWithDormantSourceNullShaders(root, null, shaderContracts, dormantSourceNullHandoff, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer, enableNativeStaticCompanions, enableDiagnosticNativeSkinnedPerDraw, enableNativeMeshParticleProbe);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithDormantSourceNullShaders(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null, bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false, bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableNativeMeshParticleProbe = false)
        {
            if (dormantSourceNullHandoff == null) throw new ArgumentNullException(nameof(dormantSourceNullHandoff));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports,
                enableNativeStaticCompanions, materialPasses, enableDiagnosticNativeSkinnedPerDraw, enableNativeMeshParticleProbe, dormantSourceNullHandoff, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers exact None-mode dormant-body owners while their service-free narrow trails retain native drawing.</summary>
        /// <param name="root">Borrowed complete clone; retain its original objects until registration release.</param>
        /// <param name="shaderContracts">Exact converted Shader/default contracts for other active slots.</param>
        /// <param name="nativeLegacyTrails">Single-use exact native trail owner handoff, required.</param>
        /// <param name="materialPasses">Existing exact original Material profiles for other renderers, or null.</param>
        /// <param name="nativeCompanionShaderReports">Existing exact native companion associations, or null.</param>
        /// <param name="enableNativeParticleViewer">Enable the unchanged bounded particle viewer for other emitters.</param>
        /// <param name="enableNativeStaticCompanions">Enable the unchanged native static companion route.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Enable the unchanged explicit native skinned prefix route.</param>
        /// <param name="dormantSourceNullHandoff">Existing exact dormant source-null owners, or null.</param>
        /// <returns>A registration borrowing the clone, owning only failure suppression for selected native emitters.</returns>
        /// <exception cref="NotSupportedException">The exact handoff or another requested input contract is unsupported.</exception>
        /// <remarks>Use on the creating Unity main thread outside rendering. Selected native trail Materials and generated
        /// geometry remain unchanged; body0 is excluded on those emitters only. Mode/slot/identity drift latches rejection
        /// and suppression before native culling. Dispose before replacing source objects; cleanup restores only owned state.
        /// This overload supplies no capture-trail service and does not change other registration defaults.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeLegacyTrails(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null,
            bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false,
            bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
            => RegisterWithNativeLegacyTrails(root, null, shaderContracts, nativeLegacyTrails, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer, enableNativeStaticCompanions, enableDiagnosticNativeSkinnedPerDraw, dormantSourceNullHandoff);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeLegacyTrails(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null, bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false, bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            if (nativeLegacyTrails == null) throw new ArgumentNullException(nameof(nativeLegacyTrails));
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports,
                enableNativeStaticCompanions, materialPasses, enableDiagnosticNativeSkinnedPerDraw,
                dormantSourceNullHandoff: dormantSourceNullHandoff, nativeLegacyTrails: nativeLegacyTrails, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Opts into exact native trail ownership and experimental ordered capture-trail DrawRenderer delivery.</summary>
        /// <param name="root">Borrowed complete active clone; keep its native emitter, Material and Shader identities alive until release.</param>
        /// <param name="shaderContracts">Exact converted Shader/default contracts; unchanged narrow trails have no invented contract.</param>
        /// <param name="nativeLegacyTrails">Single-use exact None-mode dormant-body/native-trail handoff, or null.</param>
        /// <param name="enableNativeCaptureTrails">Explicitly permit structurally proved None-mode capture trails on original generated trail submesh1. Target-player geometry and input delivery require qualification.</param>
        /// <param name="materialPasses">Exact original Material pass profiles, or null.</param>
        /// <param name="nativeCompanionShaderReports">Existing exact native companion associations, or null.</param>
        /// <param name="enableNativeParticleViewer">Enable the existing bounded native particle routes.</param>
        /// <param name="enableNativeStaticCompanions">Enable the existing static native companion routes.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing explicit native skinned prefix route.</param>
        /// <param name="dormantSourceNullHandoff">Existing exact dormant source-null owner handoff, or null.</param>
        /// <returns>A registration which borrows source ownership, owns private bindings/suppression, and must be disposed before releasing the clone.</returns>
        /// <exception cref="NotSupportedException">The exact active trail, native layout, stream, variant or ownership contract is unproved or changes.</exception>
        /// <remarks>Use on the creating Unity main thread outside rendering. Original source geometry, streams, modules,
        /// complete Material arrays and instancing flags are unchanged. Drift latches rejection before camera culling;
        /// restore changed source state by disposing and registering a fresh owner, not by resuming a rejected registration.
        /// Existing registration overloads do not enable this exploratory dispatch.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeParticleTrails(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails,
            bool enableNativeCaptureTrails, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null,
            bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false,
            bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
            => RegisterWithNativeParticleTrails(root, null, shaderContracts, nativeLegacyTrails, enableNativeCaptureTrails, materialPasses, nativeCompanionShaderReports, enableNativeParticleViewer, enableNativeStaticCompanions, enableDiagnosticNativeSkinnedPerDraw, dormantSourceNullHandoff);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeParticleTrails(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails, bool enableNativeCaptureTrails, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null, bool enableNativeParticleViewer = false, bool enableNativeStaticCompanions = false, bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            if (!diagnosticNativeInputs || enableNativeCaptureTrails && !enableNativeParticleViewer)
                throw new NotSupportedException("Native particle trail handoffs and capture dispatch require explicit diagnostic native inputs and particle delivery.");
            return RegisterCore(root, shaderContracts, enableNativeParticleViewer, nativeCompanionShaderReports,
                enableNativeStaticCompanions, materialPasses, enableDiagnosticNativeSkinnedPerDraw,
                dormantSourceNullHandoff: dormantSourceNullHandoff, nativeLegacyTrails: nativeLegacyTrails,
                enableNativeCaptureTrails: enableNativeCaptureTrails, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Opts into camera-facing native trail snapshots with generated lighting attributes and renderer sorting order.</summary>
        /// <param name="root">Complete borrowed clone, retained with all source objects until release.</param>
        /// <param name="shaderContracts">Exact converted Shader contracts.</param>
        /// <param name="nativeLegacyTrails">Exact unchanged native narrow-trail handoff, or null.</param>
        /// <param name="materialPasses">Exact original Material capture-pass profiles, or null.</param>
        /// <param name="nativeCompanionShaderReports">Exact native companion reports, or null.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing explicit skinned route.</param>
        /// <param name="dormantSourceNullHandoff">Exact dormant source-null ownership, or null.</param>
        /// <returns>A registration owning private meshes, bindings and suppression; dispose before releasing the clone.</returns>
        /// <exception cref="NotSupportedException">Ownership, selected inputs, native triangle snapshot or source profile is unsupported.</exception>
        /// <remarks>Requires diagnostic native inputs and an attached camera. Use on the creating Unity main thread outside rendering.
        /// Only capture trails missing a consumed tangent gain private geometry-derived normals/tangents; source vertices, UVs,
        /// simulation, modules and streams remain unchanged. Camera-facing snapshots are shared by the current SPI eyes;
        /// original lighting parity and native per-eye expansion are not claimed. Existing registration APIs do not opt in.</remarks>
        public PreviewMonoShaderRegistration RegisterWithGeneratedTrailLighting(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null,
            bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
            => RegisterWithGeneratedTrailLighting(root, null, shaderContracts, nativeLegacyTrails, materialPasses, nativeCompanionShaderReports, enableDiagnosticNativeSkinnedPerDraw, dormantSourceNullHandoff);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithGeneratedTrailLighting(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeLegacyTrailHandoff nativeLegacyTrails, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports = null, bool enableDiagnosticNativeSkinnedPerDraw = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null)
        {
            if (!diagnosticNativeInputs) throw new NotSupportedException("Generated trail lighting requires explicit diagnostic native inputs.");
            return RegisterCore(root, shaderContracts, true, nativeCompanionShaderReports, true, materialPasses,
                enableDiagnosticNativeSkinnedPerDraw, dormantSourceNullHandoff: dormantSourceNullHandoff,
                nativeLegacyTrails: nativeLegacyTrails, enableNativeCaptureTrails: true, enableGeneratedTrailLighting: true, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers explicit native scheduling owners and source-certified inherited vertex inputs on unchanged native geometry.</summary>
        /// <param name="root">Complete borrowed preview clone, retained until registration release.</param>
        /// <param name="shaderContracts">Unchanged default contracts for independently owned source uses.</param>
        /// <param name="scheduling">Exact source renderer/slot handoff created before assigning private Material copies, or null when only input inheritance is requested.</param>
        /// <param name="materialPasses">Complete original Material keys with selected contracts, or null when no Material-specific selection is needed.</param>
        /// <param name="nativeCompanionShaderReports">Existing exact service-free static/skinned companion reports.</param>
        /// <param name="nativeLegacyTrails">Existing None-mode native-trail owner, or null.</param>
        /// <param name="dormantSourceNullHandoff">Existing exact dormant source-null owner, or null.</param>
        /// <param name="verifiedCompanions">Existing verified static companion profiles, or null.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing explicit native skinned prefix route.</param>
        /// <param name="enableGeneratedTrailLighting">Retain the caller's existing None-mode capture-trail opt-in.</param>
        /// <param name="enableNativeMeshParticleProbe">Retain the caller's existing separate diagnostic mesh-particle opt-in.</param>
        /// <param name="inheritOriginalNativeVertexInputs">Explicitly permit source-certified vertex ABI inheritance on unchanged native generated geometry only. Numeric missing/default inputs remain unverified.</param>
        /// <returns>A registration owning complete native renderers, private copies and teardown.</returns>
        /// <exception cref="NotSupportedException">A selected use, source input, native geometry or private-Shader consumer lacks its exact owner.</exception>
        public PreviewMonoShaderRegistration RegisterWithNativeParticleScheduling(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeSchedulingHandoff scheduling,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false,
            bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
            => RegisterWithNativeParticleScheduling(root, null, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports, nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw, enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeParticleScheduling(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeSchedulingHandoff scheduling, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null, IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null, bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false, bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
            => RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs, null, ignoredTextOwners: ignoredTextOwners);

        /// <summary>Defers only source/native closed None-mode body0 input demand while retaining successful existing trail1 registration.</summary>
        /// <remarks>This diagnostic route supplies no body input values or executable capability. Default registration APIs keep their existing guards.</remarks>
        /// <param name="root">Complete borrowed preview clone, retained until registration release.</param>
        /// <param name="shaderContracts">Unchanged default contracts for independently owned source uses.</param>
        /// <param name="nonParticipatingInputs">Required complete source/native body or literal source-null Sprite ownership, kept alive through registration release.</param>
        /// <param name="scheduling">Exact source renderer/slot handoff created before assigning private Material copies, or null when only input inheritance is requested.</param>
        /// <param name="materialPasses">Complete original Material keys with selected contracts, or null when no Material-specific selection is needed.</param>
        /// <param name="nativeCompanionShaderReports">Existing exact service-free static/skinned companion reports.</param>
        /// <param name="nativeLegacyTrails">Existing None-mode native-trail owner, or null.</param>
        /// <param name="dormantSourceNullHandoff">Existing exact dormant source-null owner, or null.</param>
        /// <param name="verifiedCompanions">Existing verified static companion profiles, or null.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing explicit native skinned prefix route.</param>
        /// <param name="enableGeneratedTrailLighting">Retain the caller's existing None-mode capture-trail opt-in.</param>
        /// <param name="enableNativeMeshParticleProbe">Retain the caller's existing separate diagnostic mesh-particle opt-in.</param>
        /// <param name="inheritOriginalNativeVertexInputs">Explicitly permit source-certified vertex ABI inheritance on unchanged native generated geometry only. Numeric missing/default inputs remain unverified.</param>
        /// <returns>A registration owning complete native renderers, private copies and teardown.</returns>
        /// <exception cref="ArgumentNullException">The required nonparticipating input handoff is null.</exception>
        /// <exception cref="NotSupportedException">A selected use, source input, native geometry or private-Shader consumer lacks its exact owner.</exception>
        public PreviewMonoShaderRegistration RegisterWithNonParticipatingParticleBodies(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNonParticipatingShaderInputs nonParticipatingInputs,
            PreviewNativeSchedulingHandoff scheduling,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false,
            bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
            => RegisterWithNonParticipatingParticleBodies(root, null, shaderContracts, nonParticipatingInputs, scheduling, materialPasses, nativeCompanionShaderReports, nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw, enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs);

        /// <summary>Uses the existing registration contract while omitting only exact owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through runtime registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNonParticipatingParticleBodies(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNonParticipatingShaderInputs nonParticipatingInputs, PreviewNativeSchedulingHandoff scheduling, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null, IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null, bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false, bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (nonParticipatingInputs == null) throw new ArgumentNullException(nameof(nonParticipatingInputs));
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners: ignoredTextOwners);
        }

        /// <summary>Registers complete native static Material groups for exact MeshRenderer slots while other uses retain their prior profiles.</summary>
        /// <param name="root">Complete borrowed clone, retained until registration release.</param>
        /// <param name="shaderContracts">Unchanged Shader defaults for independently owned uses.</param>
        /// <param name="staticMaterialSlots">Exact MeshRenderer/slot selections with matching current source Materials and separately proved complete authored groups. The table is copied; changing source slots requires re-registration.</param>
        /// <param name="materialPasses">Existing Material-wide fallback selections; shared particle and other unselected uses retain these profiles.</param>
        /// <param name="nativeCompanionShaderReports">Existing exact service-free companion reports.</param>
        /// <param name="scheduling">Existing native particle scheduling handoff, or null.</param>
        /// <param name="nativeLegacyTrails">Existing None-mode native-trail owner, or null.</param>
        /// <param name="dormantSourceNullHandoff">Existing dormant source-null owner, or null.</param>
        /// <param name="verifiedCompanions">Existing verified static companion profiles, or null.</param>
        /// <param name="nonParticipatingInputs">Existing source-deferred body input owner, or null.</param>
        /// <param name="enableDiagnosticNativeSkinnedPerDraw">Retain the existing native skinned prefix opt-in.</param>
        /// <param name="enableGeneratedTrailLighting">Retain the existing capture-trail opt-in.</param>
        /// <param name="enableNativeMeshParticleProbe">Retain the existing mesh-particle opt-in.</param>
        /// <param name="inheritOriginalNativeVertexInputs">Retain existing separately certified native input inheritance.</param>
        /// <returns>A reversible diagnostic registration with exact source slots, pass order and source getter lifetimes.</returns>
        /// <exception cref="ArgumentException">A selection is foreign, incomplete or differs from its current source/default camera profile.</exception>
        /// <exception cref="NotSupportedException">Explicit diagnostics, complete native authored groups or the existing static profile are unavailable.</exception>
        /// <remarks>Call on the creating main thread outside rendering callbacks. No original Material, block, geometry or value is changed; native DrawRenderer retains block precedence.
        /// Slots beyond the submesh count retain their original Material and repeat the last submesh only while the renderer has no property blocks.
        /// Keep every source getter/tint witness alive through release. Default registration admission is unchanged.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeStaticMaterialGroups(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            PreviewNativeSchedulingHandoff scheduling = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs = null,
            bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false,
            bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
            => RegisterWithNativeStaticMaterialGroups(root, null, shaderContracts, staticMaterialSlots, materialPasses, nativeCompanionShaderReports,
                scheduling, nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, nonParticipatingInputs,
                enableDiagnosticNativeSkinnedPerDraw, enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs);

        /// <summary>Uses the exact static-slot registration contract while omitting only owned TextMesh draws.</summary>
        /// <remarks>Keep the typed ignored-text owner alive through registration release. Shared non-text users retain their normal route.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeStaticMaterialGroups(GameObject root, PreviewIgnoredTextRendererRegistration ignoredTextOwners,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            PreviewNativeSchedulingHandoff scheduling = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs = null,
            bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableGeneratedTrailLighting = false,
            bool enableNativeMeshParticleProbe = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (staticMaterialSlots == null || staticMaterialSlots.Count == 0)
                throw new ArgumentException("At least one exact static Material slot selection is required.", nameof(staticMaterialSlots));
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, enableNativeMeshParticleProbe, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners, staticMaterialSlots);
        }

        private PreviewMonoShaderRegistration RegisterNativeParticleScheduling(GameObject root,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts, PreviewNativeSchedulingHandoff scheduling,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            PreviewNativeLegacyTrailHandoff nativeLegacyTrails, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions,
            bool enableDiagnosticNativeSkinnedPerDraw, bool enableGeneratedTrailLighting,
            bool enableNativeMeshParticleProbe, bool inheritOriginalNativeVertexInputs, PreviewNonParticipatingShaderInputs nonParticipatingInputs, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> nullableStaticSlots = null)
        {
            if (!diagnosticNativeInputs || scheduling == null && !inheritOriginalNativeVertexInputs && nonParticipatingInputs == null && staticMaterialSlots == null && particleRoles == null && nullableStaticSlots == null || scheduling != null && materialPasses == null)
                throw new NotSupportedException("Native scheduling or inherited vertex inputs require explicit diagnostics and their complete source ownership.");
            if (verifiedCompanions != null)
                foreach (var pair in verifiedCompanions)
                {
                    if (pair.Value == null || pair.Key != pair.Value.Shader || nativeCompanionShaderReports == null
                        || !nativeCompanionShaderReports.TryGetValue(pair.Key, out var report)
                        || !ReferenceEquals(report, pair.Value.Proof.Report))
                        throw new InvalidDataException("Verified companion profile key/report differs from its exact native Shader.");
                    pair.Value.Validate();
                }
            return RegisterCore(root, shaderContracts, true, nativeCompanionShaderReports, true, materialPasses,
                enableDiagnosticNativeSkinnedPerDraw, enableNativeMeshParticleProbe, dormantSourceNullHandoff: dormantSourceNullHandoff,
                nativeLegacyTrails: nativeLegacyTrails, enableNativeCaptureTrails: enableGeneratedTrailLighting,
                enableGeneratedTrailLighting: enableGeneratedTrailLighting, verifiedNativeCompanions: verifiedCompanions,
                nativeSchedulingHandoff: scheduling, inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs, nonParticipatingInputs: nonParticipatingInputs, ignoredTextOwners: ignoredTextOwners, staticMaterialSlots: staticMaterialSlots, particleRoles: particleRoles, nullableStaticSlots: nullableStaticSlots);
        }

        private PreviewMonoShaderRegistration RegisterCore(GameObject root, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            bool enableNativeParticleViewer, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports, bool enableNativeStaticCompanions, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableNativeMeshParticleProbe = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, bool enableNativeCaptureTrails = false, bool enableGeneratedTrailLighting = false, IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedNativeCompanions = null, PreviewNativeSchedulingHandoff nativeSchedulingHandoff = null, bool inheritOriginalNativeVertexInputs = false, PreviewNonParticipatingShaderInputs nonParticipatingInputs = null, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> nullableStaticSlots = null,
            Tuple<MeshRenderer, int> sourceControlGeometrySlot = null,
            IReadOnlyList<PreviewOriginalSpiInstancedBatch> originalSpiInstancedBatches = null,
            Action<PreviewMonoShaderRegistration> allocatedRegistration = null,
            Action<PreviewMonoShaderRegistration, Exception> sharedCurrentFailure = null,
            IReadOnlyCollection<Renderer> preparedCurrentRenderers = null,
            IReadOnlyDictionary<Renderer, PreparedCurrentRendererArrayOwner> preparedPublishedArrays = null,
            Renderer prewarmedCaptureRenderer = null,
            IReadOnlyDictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> preparedCaptureArrays = null)
        {
            CheckMutation(); if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
            if (!feature) throw new InvalidOperationException("Attach the target preview camera before registration.");
            if (!root) throw new ArgumentNullException(nameof(root));
            if (shaderContracts == null) throw new ArgumentNullException(nameof(shaderContracts));
            nativeSchedulingHandoff?.ValidatePending(root);
            nonParticipatingInputs?.ValidatePending(root);
            if (nonParticipatingInputs != null && (shaderContracts.Keys.Any(nonParticipatingInputs.ContainsShader)
                || nativeCompanionShaderReports != null && nativeCompanionShaderReports.Keys.Any(nonParticipatingInputs.ContainsShader)
                || materialPasses != null && materialPasses.Keys.Any(material => material && (nonParticipatingInputs.ContainsShader(material.shader)
                    || nonParticipatingInputs.ContainsSourceNullMaterial(material)))))
                throw new ArgumentException("A source-deferred Shader cannot also receive a participating input or draw profile.");
            foreach (var pair in shaderContracts)
            {
                if (!pair.Key) throw new NotSupportedException("A live exact native Shader identity is required.");
                if (pair.Value.MaterialPassSelection != null) throw new NotSupportedException("Material-dependent camera passes require RegisterWithMaterialCameraPasses and exact original Material keys.");
                if (!CanSupport(pair.Value, out var reason)) throw new NotSupportedException(reason);
                using (PrepareNativeLayout(pair.Key, pair.Value)) { }
            }
            if (materialPasses != null)
            {
                if (!diagnosticNativeInputs) throw new NotSupportedException("Material camera-pass profiles require explicit diagnostic native inputs.");
                foreach (var pair in materialPasses)
                {
                    bool spriteProfile = pair.Value != null && pair.Value.Source == pair.Key && pair.Value.HasNativeSpriteFeatureProfile;
                    string failedPredicate = !pair.Key || pair.Value == null || pair.Value.Source != pair.Key ? "exact Material identity"
                        : pair.Value.Contracts.Length < 2 && !(pair.Value.Contracts.Length == 1 && (pair.Value.Contracts[0].SinglePassNativeInputs || pair.Value.Contracts[0].CurrentUrpForward != null
                            || pair.Value.Contracts[0].NativeMaterialGlobalsDiagnostic || pair.Value.Contracts[0].OriginalSpiCamera != null || pair.Value.Contracts[0].Capture != null
                            || pair.Value.Contracts[0].NativeScheduling != null || spriteProfile || pair.Value.Contracts[0].AssociatedCameraFeatureSelection
                            || pair.Value.Contracts[0].NativeVariantSelection != null || pair.Value.Contracts[0].NativeDepthProperty != null
                            || inheritOriginalNativeVertexInputs && pair.Value.Contracts[0].NativeInheritedLineMaterialOwner != null
                                && PreviewNativeLineInputs.HasLayout(pair.Value.Contracts[0])
                            || inheritOriginalNativeVertexInputs && pair.Value.Contracts[0].NativeTrailMaterialOwner != null
                                && PreviewNativeTrailInputs.HasLayout(pair.Value.Contracts[0])
                            || nativeSchedulingHandoff != null && pair.Value.Contracts[0].HasNativeBillboardBodyTrailCompanionProfile
                            || pair.Value.Contracts[0].Original2021DiagnosticView && pair.Value.Contracts[0].MaterialPassSelection?.Original2021Features == true)) ? "complete pass profile"
                        : pair.Value.Contracts.Any(contract => contract.NativeSpriteFeatures) && !spriteProfile ? "native Sprite profile"
                        : pair.Key.enableInstancing && !pair.Value.Contracts.All(contract => contract.HasRetainedInstancingCapabilityProfile || contract.NativeReflection != null
                            || contract.HasNonInstancedNativeTrailCapability || contract.HasSelectedOriginal2021NativeTrailCapability
                            || contract.HasNonInstancedStaticCapability || contract.HasNonInstancedNativeBillboardBodyTrailCapability
                            || nativeSchedulingHandoff != null && contract.HasNativeBillboardBodyTrailCompanionProfile
                                && contract.StoredShaderHasNoObjectInstancingPrograms) ? "enabled source instancing capability"
                        : shaderContracts.TryGetValue(pair.Key.shader, out var shaderDefault) && !pair.Value.Contracts.All(contract => contract.NativeScheduling != null)
                            && !pair.Value.CanCoexistWithNativeSpriteDefault(shaderDefault)
                            && !pair.Value.CanCoexistWithNativeDepthPropertyDefault(shaderDefault)
                            && !pair.Value.CanCoexistWithNativeMixedGroupDefault(shaderDefault)
                            && !pair.Value.CanCoexistWithNativeAuthoredStaticDefault(shaderDefault)
                            && !(inheritOriginalNativeVertexInputs && pair.Value.Contracts.All(contract => contract.NativeInheritedLineMaterialOwner != null
                                && contract.NativeVertexInputInheritance?.Matches(contract) == true && PreviewNativeLineInputs.HasLayout(contract)
                                && ReferenceEquals(contract.Report, shaderDefault.Report) && contract.PassIndex == shaderDefault.PassIndex
                                && contract.PrimaryPassCount == shaderDefault.PrimaryPassCount))
                            && !(inheritOriginalNativeVertexInputs && pair.Value.Contracts.All(contract => contract.NativeTrailMaterialOwner != null
                                && PreviewNativeTrailInputs.HasLayout(contract) && ReferenceEquals(contract.Report, shaderDefault.Report)
                                && contract.PassIndex == shaderDefault.PassIndex && contract.PrimaryPassCount == shaderDefault.PrimaryPassCount))
                            && !(nativeSchedulingHandoff != null && pair.Value.Contracts.All(contract => contract.IsSelectedBillboardCameraCompanion
                                && ReferenceEquals(contract.Report, shaderDefault.Report) && contract.PassIndex == shaderDefault.PassIndex
                                && contract.PrimaryPassCount == shaderDefault.PrimaryPassCount)) ? "separate Shader default ownership" : null;
                    if (failedPredicate != null) throw new ArgumentException(MaterialPassRegistrationFailure(failedPredicate, pair.Key, pair.Value));
                    foreach (var contract in pair.Value.Contracts)
                    {
                        if (contract.IsSelectedBillboardCameraCompanion && nativeSchedulingHandoff == null)
                            throw new ArgumentException("A source-bound Billboard camera companion requires its exact renderer handoff.");
                        if (contract.MaterialPassSelection == null && contract.NativeScheduling == null && contract.NativeDepthProperty == null
                            && !contract.IsSelectedBillboardCameraCompanion) throw new ArgumentException("An exact resolved material selector guard is required.");
                        if (contract.NativeInheritedLineMaterialOwner != null)
                        {
                            if (!inheritOriginalNativeVertexInputs)
                                throw new ArgumentException("Inherited native LineRenderer selection requires its separate explicit diagnostic input-inheritance registration.");
                            contract.ValidateInheritedNativeLineOwner(pair.Key);
                        }
                        contract.MaterialPassSelection?.Validate(pair.Key);
                        contract.ValidateNativeDepthPropertyOwner(pair.Key);
                        if (!CanSupport(contract, out var reason)) throw new NotSupportedException(reason);
                        using (PrepareNativeLayout(pair.Key.shader, contract)) { }
                    }
                    var cameraDefault = pair.Value.NativeCurrentArrayDepthDefault;
                    if (cameraDefault != null)
                    {
                        if (cameraDefault.Source != pair.Key || cameraDefault.Contracts.Length != 1
                            || !pair.Value.CanRetainNativeCurrentArrayDepthDefault(cameraDefault.Contracts[0])
                            || !shaderContracts.TryGetValue(pair.Key.shader, out var defaultContract)
                            || !cameraDefault.CanCoexistWithNativeDepthPropertyDefault(defaultContract))
                            throw new ArgumentException("A separate native particle depth default differs from its exact registered Shader default.");
                        var contract = cameraDefault.Contracts[0];
                        contract.ValidateNativeDepthPropertyOwner(pair.Key);
                        if (!CanSupport(contract, out var reason)) throw new NotSupportedException(reason);
                        using (PrepareNativeLayout(pair.Key.shader, contract)) { }
                    }
                }
            }
            if (IsXrPreview && shaderContracts.Values.Any(contract => contract.RequiresSingleViewCamera))
                throw new NotSupportedException("Diagnostic original source preview requires the attached single-view camera; original native source resources and dispatch have no proved two-eye delivery.");
            if (nativeCompanionShaderReports != null)
                foreach (var pair in nativeCompanionShaderReports)
                {
                    if (shaderContracts.ContainsKey(pair.Key) || materialPasses != null && materialPasses.Any(material => material.Key.shader == pair.Key && material.Value.Contracts.Any(contract => contract.NativeScheduling == null))) throw new ArgumentException("A Shader cannot belong to both controlled viewer and native narrow slots.");
                    ValidateServiceFreeNativeShader(pair.Key, pair.Value);
                }
            if (enableDiagnosticNativeSkinnedPerDraw && !diagnosticNativeInputs)
                throw new NotSupportedException("Native skinned prefix delivery requires explicit diagnostic native inputs.");
            dormantSourceNullHandoff?.ValidatePending(root);
            if (dormantSourceNullHandoff != null && dormantSourceNullHandoff.OpaqueShaders.Any(shader => shaderContracts.ContainsKey(shader)
                || nativeCompanionShaderReports != null && nativeCompanionShaderReports.ContainsKey(shader)
                || materialPasses != null && materialPasses.Keys.Any(material => material.shader == shader)))
                throw new ArgumentException("An opaque source-null Shader cannot be associated with a conversion report or executable profile.");
            if (!ReferenceEquals(prewarmedCaptureRenderer, null)
                && (!prewarmedCaptureRenderer || root != prewarmedCaptureRenderer.gameObject || root.activeInHierarchy))
                throw new NotSupportedException("Scoped prewarmed capture requires the exact inactive renderer root.");
            var candidates = prewarmedCaptureRenderer ? new[] { prewarmedCaptureRenderer } : root.GetComponentsInChildren<Renderer>(true);
            if (preparedCurrentRenderers != null)
            {
                var selected = new HashSet<Renderer>(preparedCurrentRenderers);
                if (sharedCurrentFailure == null || selected.Count != preparedCurrentRenderers.Count
                    || selected.Any(renderer => !renderer || !candidates.Contains(renderer)))
                    throw new ArgumentException("Prepared execution requires unique renderer identities within the complete owned root.");
                candidates = candidates.Where(selected.Contains).ToArray();
            }
            if (sourceControlGeometrySlot != null && (candidates.Length != 1 || candidates[0] != sourceControlGeometrySlot.Item1))
                throw new ArgumentException("Scoped source-control inspection requires a root containing only its exact original MeshRenderer.");
            if (ignoredTextOwners != null) candidates = ignoredTextOwners.FilterCandidates(root, candidates);
            if (preparedCaptureArrays != null && (nullableStaticSlots != null || sharedCurrentFailure == null))
                throw new ArgumentException("Prepared capture arrays need an independent shared renderer scope.");
            IEnumerable<Renderer> captureOwners = preparedCaptureArrays != null ? preparedCaptureArrays.Keys : nullableStaticSlots?.Keys;
            if (captureOwners != null && captureOwners.Any(value => !value || !candidates.Contains(value)))
                throw new ArgumentException("Every native slot owner must belong to its exact registered root.");
            if (particleRoles != null && particleRoles.Keys.Any(renderer => !renderer || !candidates.Contains(renderer)))
                throw new ArgumentException("Every private particle role renderer must belong to the exact registered root.");
            var selectedStaticSlots = new Dictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>();
            if (staticMaterialSlots != null)
                foreach (var rendererSlots in staticMaterialSlots)
                {
                    var renderer = rendererSlots.Key;
                    var filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
                    var mesh = filter ? filter.sharedMesh : null;
                    var originals = renderer ? renderer.sharedMaterials : Array.Empty<Material>();
                    if (!renderer || !candidates.Contains(renderer) || !mesh || rendererSlots.Value == null || rendererSlots.Value.Count == 0
                        || mesh.subMeshCount < 1 || originals.Length < mesh.subMeshCount || originals.Any(material => !material || !material.shader
                            || !(materialPasses?.ContainsKey(material) == true || shaderContracts.ContainsKey(material.shader))))
                        throw new ArgumentException("Native static Material selections require complete current controlled MeshRenderer slots under the registered root.");
                    var slots = new Dictionary<int, PreviewMaterialPassSet>();
                    foreach (var pair in rendererSlots.Value)
                    {
                        if (pair.Key < 0 || pair.Key >= originals.Length
                            || pair.Key >= mesh.subMeshCount && renderer.HasPropertyBlock()
                            || pair.Value == null || pair.Value.Source != originals[pair.Key])
                            throw new ArgumentException("Native static Material selection differs from its exact current slot/submesh source.");
                        var source = originals[pair.Key];
                        var prior = materialPasses != null && materialPasses.TryGetValue(source, out var fallback)
                            ? fallback.Contracts : new[] { shaderContracts[source.shader] };
                        ValidateStaticMaterialPassOverride(pair.Value.Contracts, prior, diagnosticNativeInputs);
                        foreach (var contract in pair.Value.Contracts)
                        {
                            contract.MaterialPassSelection.Validate(source);
                            if (!CanSupport(contract, out var reason)) throw new NotSupportedException(reason);
                            using (PrepareNativeLayout(source.shader, contract)) { }
                        }
                        slots.Add(pair.Key, pair.Value);
                    }
                    selectedStaticSlots.Add(renderer, slots);
                }
            ValidateNativeSpriteFeatureConsumers(candidates.Where(candidate => dormantSourceNullHandoff?.ContainsRenderer(candidate) != true).ToArray(), materialPasses, nonParticipatingInputs);
            if (preparedCurrentRenderers == null || MayOverlapSharedSources(candidates))
                foreach (var candidate in candidates)
                    foreach (var existing in registrations)
                        if (existing.Contains(candidate)) throw new ArgumentException("A renderer already belongs to this controlled-preview runtime.");
            var registration = new PreviewMonoShaderRegistration(this);
            registration.SharedCurrentFailure = sharedCurrentFailure;
            allocatedRegistration?.Invoke(registration);
            try
            {
                registration.Prepare(root, candidates, shaderContracts, diagnosticNativeInputs, enableNativeParticleViewer, nativeCompanionShaderReports, enableNativeStaticCompanions, materialPasses, enableDiagnosticNativeSkinnedPerDraw, enableNativeMeshParticleProbe, dormantSourceNullHandoff, nativeLegacyTrails, enableNativeCaptureTrails, enableGeneratedTrailLighting, verifiedNativeCompanions, nativeSchedulingHandoff, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners, selectedStaticSlots, particleRoles, nullableStaticSlots, sourceControlGeometrySlot, preparedCurrentRenderers, preparedPublishedArrays, preparedCaptureArrays);
                if (prewarmedCaptureRenderer && !registration.HasDraws)
                    throw new NotSupportedException("Scoped prewarmed capture requires at least one draw on the supplied renderer.");
                registration.AttachOriginalSpiInstancedBatches(originalSpiInstancedBatches);
                registration.RequireSelectedNativeSchedulingDraws(materialPasses);
                registration.RequireSelectedNativeSpriteDraws(materialPasses);
                registration.RequireSelectedStaticMaterialSlots(selectedStaticSlots);
                ValidateNativeParticleReservation(registration);
                ValidateExclusiveVisibility(registration);
                EnsureCurrentTransparentStock(registration); EnsureNullableStockTags(registration);
                registration.Apply(); nativeSchedulingHandoff?.RequireRegistration(registration); nonParticipatingInputs?.RequireRegistration(registration);
                dormantSourceNullHandoff?.MarkRegistered();
                WatchBindingCleanup(); registrations.Add(registration); RefreshPreparedValidationPolicy(); generation++; lastFrame = lastCompletedSchedulingFrame = -1; return registration;
            }
            catch (Exception failure)
            {
                try { registration.Retire(); ReleaseUnusedNullableStockTags(); ReleaseUnusedCurrentTransparentStock(); }
                catch (Exception cleanup)
                {
                    throw new AggregateException("Controlled-preview registration failed and retirement requires retry before releasing its borrowed owners.", failure, cleanup);
                }
                throw;
            }
        }

        internal static void ValidateStaticMaterialPassOverride(PreviewMonoShaderContract[] selected,
            PreviewMonoShaderContract[] prior, bool diagnosticInputs)
        {
            if (!diagnosticInputs || selected == null || prior == null || selected.Length == 0 || selected.Length != prior.Length
                || selected.Where((contract, index) => contract == null || prior[index] == null || contract.Capture != null
                    || contract.MaterialPassSelection == null || contract.NativeMixedMaterialGroupsDiagnostic
                    || !PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(contract)
                    || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)
                    || !ReferenceEquals(contract.Report, prior[index].Report) || contract.PassIndex != prior[index].PassIndex
                    || contract.PrimaryPassCount != prior[index].PrimaryPassCount).Any())
                throw new NotSupportedException("Static Material slot overrides require the same complete camera-pass identity and existing native authored-group diagnostic profile.");
        }

        private static void ValidateNativeSpriteFeatureConsumers(Renderer[] candidates, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs)
        {
            if (materialPasses == null) return;
            foreach (var pair in materialPasses.Where(pair => pair.Value.HasNativeSpriteFeatureProfile))
            {
                bool found = false;
                foreach (var renderer in candidates)
                {
                    var materials = renderer.sharedMaterials;
                    if (!materials.Contains(pair.Key)) continue;
                    if (nonParticipatingInputs?.OwnsSourceNullSprite(renderer) == true) { found = true; continue; }
                    if (!(renderer is SpriteRenderer) || materials.Length != 1 || materials[0] != pair.Key)
                        throw new NotSupportedException("A selected Sprite Material must belong only to complete original Sprite slots; another renderer consumer requires its unchanged default route.");
                    found = true;
                }
                if (!found) throw new NotSupportedException("A selected Sprite Material has no owned original SpriteRenderer consumer.");
            }
        }

        internal static string ValidateServiceFreeNativeShader(Shader shader, ShaderConversionReport report)
        {
            if (!shader || report == null || string.IsNullOrEmpty(report.SerializedFile) || report.VertexConversions.Count == 0
                || report.StageConversions.Count != 0 || report.RuntimeRequirements.Count != 0 || report.RuntimeBufferPlans.Count != 0
                || !shader.isSupported || shader.subshaderCount != 1 || shader.GetPassCountInSubshader(0) != 1 || shader.passCount != 1
                || shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid)
                throw new NotSupportedException("Native companion slots require exact service-free converted preexisting-SPI reports and one supported unmarked native pass.");
            string mode = shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")).name ?? "";
            if (mode != "" && mode != "SRPDefaultUnlit" && mode != "UniversalForward" && mode != "UniversalForwardOnly")
                throw new NotSupportedException("A native companion slot is not serviced by stock URP; no pass scheduler is supplied.");
            return mode;
        }

        internal static PreviewNativePassProjection PrepareNativeLayout(Shader shader, PreviewMonoShaderContract contract)
            => PreviewNativePassProjection.CreateMetadata(shader, contract);

        // A normal release needs a later frame. The player can quit with an active
        // registration or while ownership is already in the retirement queue.
        private bool watchingBindingCleanup, quitting;
        private void WatchBindingCleanup()
        {
            if (watchingBindingCleanup || quitting) return;
            Application.quitting += ReleaseBuffersOnQuit;
            watchingBindingCleanup = true;
        }
        private void StopWatchingBindingCleanup()
        {
            if (!watchingBindingCleanup) return;
            Application.quitting -= ReleaseBuffersOnQuit;
            watchingBindingCleanup = false;
        }
        private void ReleaseBuffersOnQuit()
        {
            quitting = true;
            StopWatchingBindingCleanup();
            if (callbackDepth != 0 || cameraScope != 0 || contextScope != 0 || scopeUnknown || preparedScopeUnknown) return;
            foreach (var registration in registrations) registration.ReleaseBuffersOnQuit();
            foreach (var binding in retired) binding.ReleaseBuffersOnQuit();
        }
        internal void OwnRetired(PreviewMonoBindings binding)
        {
            WatchBindingCleanup();
            if (!retired.Contains(binding)) retired.Add(binding);
        }
        internal void Unregister(PreviewMonoShaderRegistration registration)
        {
            CheckMutation();
            sharedSourceIndex?.Clear();
            indexedRegistrations = 0;
            registration.Retire(); registrations.Remove(registration); registration.DetachPreparedValidationState(); RefreshPreparedValidationPolicy(); ReleaseUnusedNullableStockTags(); ReleaseUnusedCurrentTransparentStock(); generation++; lastFrame = lastCompletedSchedulingFrame = -1;
            if (registrations.Count == 0)
            {
                rejectedInputLayout = null;
                if (retired.Count == 0) StopWatchingBindingCleanup();
            }
        }
        /// <summary>Releases retired constant buffers only after a later frame and Unity destruction of all private material/texture users.</summary>
        /// <remarks>No GPU-idle, delivery or original-parity witness is implied. This owner uses ordinary Unity deferred destruction.</remarks>
        public void PumpCleanup()
        {
            CheckMutation();
            if (retired.Count != 0)
            {
                using var lease = UnityEngine.Pool.ListPool<PreviewMonoBindings>.Get(out var snapshot);
                snapshot.AddRange(retired);
                foreach (var binding in snapshot) if (binding.TryRelease()) retired.Remove(binding);
                if (registrations.Count == 0 && retired.Count == 0) StopWatchingBindingCleanup();
            }
            CleanupRetainedMonoShadows();
            CleanupOriginalOpaqueDepth();
            CleanupCurrentForward(); ReleaseUnusedCurrentTransparentStock();
            CleanupNativeRoleTextures();
            if (rawStereoDepth != null && rawStereoDepth.TryRelease(disposeRequested && registrations.Count == 0 && retired.Count == 0 && !feature))
                rawStereoDepth = null;
            if (tessellationDevice != null && tessellationDevice.TryRelease()) tessellationDevice = null;
            if (tessellationGeometryDevice != null && tessellationGeometryDevice.TryRelease()) tessellationGeometryDevice = null;
        }
        internal PreviewRawStereoDepth RawStereoDepth
        {
            get
            {
                CheckAccess(); if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
                if (rawStereoDepth == null)
                {
                    rawStereoDepth = new PreviewRawStereoDepth();
                    rawStereoDepth.Initialize();
                }
                rawStereoDepth.Validate();
                return rawStereoDepth;
            }
        }
        internal Camera TargetCamera => camera;
        internal long Generation => generation;
        internal bool Active(Camera target) => !disposeRequested && rejectedInputLayout == null && feature && camera && camera == target
            && ((RequiresStructuralValidation ? opaqueDepthProducers.Any(draw => !draw.IsSuspended) : opaqueDepthProducers.Count != 0)
                || hasRegisteredWork);
        internal void EnterCallback() { CheckAccess(); callbackDepth++; }
        internal void ExitCallback() { callbackDepth--; }
        internal void Recreated()
        {
            foreach (var registration in registrations) registration.InvalidatePreparedValidation();
            generation++; Suspend("Owned feature recreated; wait for the next complete native camera execution.");
        }
        internal bool Authorize(Camera target, ScriptableRenderer targetRenderer, long expectedGeneration)
        {
            if (!Active(target) || expectedGeneration != generation) return false;
            if (scopeUnknown || cameraScope != 1 || contextScope != 1) throw new NotSupportedException("The controlled-preview native camera/context scope is absent or uncertain.");
            if (visibilityError != null) throw new NotSupportedException(visibilityError);
            if (targetRenderer != renderer || !feature.isActive)
                throw new NotSupportedException("The attached camera renderer or owned feature is no longer active.");
            if (!RequiresStructuralValidation) return true;
            if (targetRenderer != renderer || !ReferenceEquals(PinnedUrpContract.FeatureList.GetValue(renderer), features)
                || !features.Contains(feature) || !feature.isActive || camera.GetComponent<UniversalAdditionalCameraData>().scriptableRenderer != renderer)
                throw new NotSupportedException("The owned preview feature, active renderer or native feature-list identity changed.");
            if (Shader.IsKeywordEnabled(SupportContract.Keyword)) throw new NotSupportedException("The compatibility marker became globally enabled; controlled preview cannot own that state.");
            PinnedUrpContract.ValidateRenderer(renderer, true, true);
            nullableStockTags?.Validate();
            ValidateNullableStaticClosure(); ValidateCurrentStockClosure();
            foreach (var registration in registrations)
                try { if (registration.RequiresStructuralValidation && !registration.IsDormantPrewarmedCapture) registration.Validate(); }
                catch (NotSupportedException failure) { if (!TryHoldCurrentStockRegistration(registration, failure)) throw; }
            foreach (var depth in opaqueDepthProducers) depth.ValidateSource();
            ValidateNativeParticleReservation();
            return true;
        }
        private bool HasDraw(Func<PreviewMonoShaderRegistration.Draw, bool> predicate)
        {
            foreach (var registration in registrations)
            {
                var active = registration.ActiveDraws;
                if (active == null) continue;
                foreach (var draw in active)
                    if (predicate(draw)) return true;
            }
            return false;
        }
        internal bool HasOriginal2021DiagnosticView => HasDraw(draw => draw.Bindings?.Contract.Original2021DiagnosticView == true);
        internal bool HasCurrentCameraViewport0Diagnostic => HasDraw(draw => draw.Bindings?.Contract.CurrentCameraViewport0Diagnostic == true);
        internal bool HasOriginalSpsView => HasDraw(draw => draw.Bindings?.Contract.OriginalSpsView == true);
        internal void CaptureQueued(bool named, int width, int height, int sourceOrigin, int textureOrigin)
        {
            if (captureFrame != Time.frameCount) { captureFrame = Time.frameCount; namedCaptureCopies = objectCaptureCopies = 0; }
            if (named) namedCaptureCopies++; else objectCaptureCopies++;
            captureWidth = width; captureHeight = height; captureSourceOrigin = sourceOrigin; captureTextureOrigin = textureOrigin;
        }
        private bool hasCaptureInputs, lastCaptureXr, lastCaptureDefaultViewport, lastCaptureDynamicResolution,
            lastCaptureDynamicScale, lastCaptureBackBuffer;
        private int lastCaptureDescriptorWidth, lastCaptureDescriptorHeight, lastCaptureAttachmentWidth,
            lastCaptureAttachmentHeight, lastCaptureEyeCount;
        private Rect[] lastCaptureEyeViewports = Array.Empty<Rect>();
        private int[] lastCaptureEyeSlices = Array.Empty<int>();
        internal void CaptureInputsObserved(UniversalCameraData data, int width, int height, bool backBuffer)
        {
            var descriptor = data.cameraTargetDescriptor;
            hasCaptureInputs = true;
            lastCaptureXr = data.xr.enabled;
            lastCaptureDefaultViewport = data.isDefaultViewport;
            lastCaptureDynamicResolution = data.camera.allowDynamicResolution;
            lastCaptureDynamicScale = descriptor.useDynamicScale;
            lastCaptureDescriptorWidth = descriptor.width;
            lastCaptureDescriptorHeight = descriptor.height;
            lastCaptureAttachmentWidth = width;
            lastCaptureAttachmentHeight = height;
            lastCaptureBackBuffer = backBuffer;
            lastCaptureEyeCount = lastCaptureXr ? data.xr.viewCount : 0;
            if (lastCaptureEyeCount > lastCaptureEyeViewports.Length)
            {
                Array.Resize(ref lastCaptureEyeViewports, lastCaptureEyeCount);
                Array.Resize(ref lastCaptureEyeSlices, lastCaptureEyeCount);
            }
            for (int eye = 0; eye < lastCaptureEyeCount; eye++)
            {
                lastCaptureEyeViewports[eye] = data.xr.GetViewport(eye);
                lastCaptureEyeSlices[eye] = data.xr.GetTextureArraySlice(eye);
            }
        }

        private IReadOnlyDictionary<string, object> CaptureInputDiagnostics()
        {
            if (!hasCaptureInputs) return null;
            float[][] viewports = null;
            int[] slices = null;
            if (lastCaptureXr)
            {
                viewports = new float[lastCaptureEyeCount][];
                slices = new int[lastCaptureEyeCount];
                for (int eye = 0; eye < lastCaptureEyeCount; eye++)
                {
                    var rect = lastCaptureEyeViewports[eye];
                    viewports[eye] = new[] { rect.x, rect.y, rect.width, rect.height };
                    slices[eye] = lastCaptureEyeSlices[eye];
                }
            }
            return new Dictionary<string, object>
            {
                ["XrEnabled"] = lastCaptureXr, ["DefaultViewportFlag"] = lastCaptureDefaultViewport,
                ["CameraAllowsDynamicResolution"] = lastCaptureDynamicResolution, ["DescriptorAllowsDynamicScale"] = lastCaptureDynamicScale,
                ["DescriptorWidth"] = lastCaptureDescriptorWidth, ["DescriptorHeight"] = lastCaptureDescriptorHeight,
                ["AttachmentWidth"] = lastCaptureAttachmentWidth, ["AttachmentHeight"] = lastCaptureAttachmentHeight,
                ["BackBuffer"] = lastCaptureBackBuffer, ["EyeViewports"] = viewports, ["EyeSlices"] = slices
            };
        }
        internal bool HasNativeUrpSceneColor => HasDraw(draw => draw.Bindings?.Contract.UsesNativeUrpSceneColor == true);
        internal bool HasPreparedMonoCaptures => HasDraw(draw => draw.Bindings?.Contract.PreparedMonoCaptureSlot != null);
        internal bool HasCameraCaptures => HasDraw(draw => draw.Bindings?.Contract.Capture != null);
        internal bool RequiresCurrentSpsDepth => HasDraw(draw => draw.Bindings?.RequiresCurrentSpsDepth == true);
        private readonly Plane[] drawFrustumPlanes = new Plane[6];
        // Bind the array overload explicitly because the newer Span overload is not available in the adapter target framework.
        private static readonly Action<Matrix4x4, Plane[]> FillDrawFrustum = (Action<Matrix4x4, Plane[]>)typeof(GeometryUtility)
            .GetMethod(nameof(GeometryUtility.CalculateFrustumPlanes), new[] { typeof(Matrix4x4), typeof(Plane[]) })
            .CreateDelegate(typeof(Action<Matrix4x4, Plane[]>));
        private readonly List<SortedDraw> drawSort = new List<SortedDraw>();
        // Passing the same comparison directly avoids Mono's per-sort comparer delegate.
        private static readonly Comparison<SortedDraw> CompareDraws = static (a, b) => a.CompareTo(b);
        private readonly struct SortedDraw : IComparable<SortedDraw>
        {
            internal readonly PreviewMonoShaderRegistration.Draw Draw;
            private readonly int layer, order, queue, renderer, slot, pass, sequence;
            private readonly float distance;
            internal SortedDraw(PreviewMonoShaderRegistration.Draw draw, int queue, Vector3 position, bool transparent, int sequence)
            {
                Draw = draw; this.queue = queue; this.sequence = sequence;
                var source = draw.Renderer;
                layer = SortingLayer.GetLayerValueFromID(source.sortingLayerID); order = source.sortingOrder;
                float squared = (source.bounds.center - position).sqrMagnitude;
                distance = transparent ? -squared : squared;
                renderer = source.GetInstanceID(); slot = draw.Slot; pass = draw.PassIndex;
            }
            public int CompareTo(SortedDraw other)
            {
                int compare = layer.CompareTo(other.layer); if (compare != 0) return compare;
                compare = order.CompareTo(other.order); if (compare != 0) return compare;
                compare = queue.CompareTo(other.queue); if (compare != 0) return compare;
                compare = distance.CompareTo(other.distance); if (compare != 0) return compare;
                compare = renderer.CompareTo(other.renderer); if (compare != 0) return compare;
                compare = slot.CompareTo(other.slot); if (compare != 0) return compare;
                compare = pass.CompareTo(other.pass);
                return compare != 0 ? compare : sequence.CompareTo(other.sequence);
            }
        }
        internal void PrepareDraws(UniversalCameraData cameraData, bool transparent, List<PreviewMonoShaderRegistration.Draw> result)
        {
            var target = cameraData.camera;
            var position = target.transform.position;
            FillDrawFrustum(target.cullingMatrix, drawFrustumPlanes);
            bool tessellation = false, tessellationGeometry = false;
            try
            {
                foreach (var registration in registrations)
                {
                    var active = registration.ActiveDraws;
                    if (active == null) continue;
                    foreach (var draw in active)
                    {
                        var contract = draw.Bindings?.Contract;
                        if (contract?.Tessellation != null)
                        {
                            if (contract.UsesTessellationGeometry) tessellationGeometry = true;
                            else tessellation = true;
                        }
                        if (draw.NativeNullableStatic || IsCurrentTransparentStock(draw) || draw.OriginalSpiInstanceFollower || !draw.Visible(target)) continue;
                        int queue = draw.Bindings?.EffectiveNativeQueue ?? draw.Source.renderQueue;
                        if ((queue > 2500) != transparent
                            || contract?.Capture != null && draw.LightMode.Length != 0 && !draw.Source.GetShaderPassEnabled(draw.LightMode)
                            || !draw.NativeParticle && !FrustumIntersection.TestBounds(drawFrustumPlanes, draw.SubmissionBounds)) continue;
                        drawSort.Add(new SortedDraw(draw, queue, position, transparent, drawSort.Count));
                    }
                }
                if (tessellation) ValidateTessellationDevice();
                if (tessellationGeometry) ValidateTessellationDevice(geometryRasterizer: true);
                drawSort.Sort(CompareDraws);
                for (int index = 0; index < drawSort.Count; index++) result.Add(drawSort[index].Draw);
            }
            finally { drawSort.Clear(); }
        }
        private ISharedViewport0Targets sharedViewport0Targets;
        private long pairedCameraExecution;
        private List<Material> pairedMaterialSlots;
        internal void SharedViewport0TargetsObserved(ISharedViewport0Targets targets) => sharedViewport0Targets = targets;
        // Recording and deferred callbacks must agree even when both use the same camera and frame.
        internal long NextPairedCameraExecution() => ++pairedCameraExecution;

        private bool PairedMaterialSlotsMatch(Renderer renderer, Material[] expected)
        {
            var materials = pairedMaterialSlots ??= new List<Material>();
            try
            {
                renderer.GetSharedMaterials(materials);
                if (materials.Count != expected.Length) return false;
                for (int index = 0; index < expected.Length; index++)
                    if (!Equals(materials[index], expected[index])) return false;
                return true;
            }
            finally
            {
                bool extraSlots = materials.Count > expected.Length;
                materials.Clear();
                if (extraSlots) materials.Capacity = 0;
            }
        }

        internal void ValidateSharedViewport0(UniversalCameraData data, PreviewMonoShaderRegistration.Draw draw, int frame, long execution,
            bool requireUpload = false, bool flipped = false)
        {
            var bindings = draw.Bindings;
            if (bindings == null || !bindings.Contract.UsesControlledPairedAttachments) return;
            if (!IsXrPreview || data.camera != camera || !(draw.Renderer is MeshRenderer renderer) || renderer.HasPropertyBlock()
                || draw.NativeParticle || draw.NativeSkinned || draw.NativeMeshParticle || draw.NativeParticleCameraPass
                || draw.NativeSprite || draw.NativeLine || draw.NativeTrail || draw.NativeStaticRenderer || draw.NativeParticleRole
                || draw.Source.enableInstancing && !(bindings.Contract.OriginalSpiCamera != null && bindings.Contract.HasRetainedInstancingCapabilityProfile)
                || draw.Material.enableInstancing != (bindings.Contract.OriginalSpiInstancedCamera != null) || draw.State.GeneratedTrailLighting != null)
                throw new NotSupportedException("Shared viewport0 requires the current fixed-size paired camera and owned direct non-instanced static DrawMesh.");
            var state = draw.State; var filter = renderer.GetComponent<MeshFilter>();
            if (!filter || !state.Mesh || filter.sharedMesh != state.Mesh || state.Mesh.subMeshCount != state.OriginalSubmeshCount
                || state.Retained != null || state.StaticNativeCompanions || state.Originals.Length < state.Mesh.subMeshCount
                || !PairedMaterialSlotsMatch(renderer, state.Originals) || draw.Slot < 0 || draw.Slot >= state.Originals.Length
                || draw.Submesh != Math.Min(draw.Slot, state.Mesh.subMeshCount - 1) || state.Originals[draw.Slot] != draw.Source)
                throw new NotSupportedException("Shared viewport0 lost its unchanged static Mesh and complete original Material slots.");
            bindings.Contract.ValidateSharedViewport0Owner(draw.Source, draw.Material);
            bindings.Contract.ValidatePairedGeometryOwner(draw.Source, draw.Material);
            bindings.Contract.ValidateSourceControlGeometryOwner(draw.Source, draw.Material);
            bindings.Contract.ValidateOriginalSpiCameraOwner(draw.Source, draw.Material);
            bindings.Contract.SourceControlGeometryMesh?.Validate(renderer, draw.State.Mesh, draw.Slot, draw.Submesh, requireUpload ? "submission" : "recording");
            bindings.Contract.ValidateTessellationGeometryOwner(draw.Source);
            if ((bindings.Contract.PairedGeometry != null || bindings.Contract.SourceControlGeometry != null && bindings.Contract.TriangleGeometryStage) && !SystemInfo.supportsGeometryShaders)
                throw new NotSupportedException("Paired geometry lost native geometry-stage capability.");
            if (bindings.Contract.HasSourceControlConditionalInputs && !SystemInfo.supportsRenderTargetArrayIndexFromVertexShader)
                throw new NotSupportedException("Conditional source camera lost native vertex-stage array-layer capability.");
            if (bindings.SharedViewport0Camera == null) throw new NotSupportedException("Shared viewport0 has no recorded physical-camera witness.");
            bindings.SharedViewport0Camera.Validate(data, frame, execution, requireUpload, flipped);
            bindings.ValidateSourceControlConditionalCamera(data, frame, requireUpload);
        }

        internal void ValidateNativeGlobalArrays(UniversalCameraData cameraData, PreviewMonoShaderRegistration.Draw draw, int recordedFrame, long execution,
            bool requireUpload = false, bool flipped = false)
        {
            var contract = draw.Bindings?.Contract;
            if (contract == null || !contract.RequiresNativeGlobalArrayProvider) return;
            var target = cameraData.camera;
            if (target != camera || !(draw.Renderer is MeshRenderer renderer) || draw.Renderer.HasPropertyBlock()
                || draw.NativeParticle || draw.NativeSkinned || draw.NativeMeshParticle || draw.NativeParticleCameraPass || draw.NativeSprite || draw.NativeLine || draw.NativeTrail)
                throw new NotSupportedException("Native external arrays require the attached static MeshRenderer without property-block overrides.");
            if (contract.HasXrNativeArrayRoute || IsXrPreview)
            {
                if (!IsXrPreview || !XRSettings.enabled || !cameraData.camera.stereoEnabled || !cameraData.xr.enabled
                    || !cameraData.xr.singlePassEnabled || cameraData.xr.viewCount != 2)
                    throw new NotSupportedException("The recorded XR native array route lost its current XR camera.");
                if (recordedFrame != Time.frameCount)
                    throw new NotSupportedException("XR native arrays require the same recorded camera frame at submission.");
                string reason = null;
                if (!contract.HasXrNativeArrayProfile || !contract.CanSupplyXrNativeArrays(nativeResources, out reason))
                    throw new NotSupportedException(reason ?? "XR native arrays require the exact source-proved static profile.");
                var descriptor = cameraData.cameraTargetDescriptor;
                if (!IsPairedNativeArrayTarget(cameraData.xr.enabled, cameraData.xr.singlePassEnabled,
                    cameraData.xr.viewCount, descriptor.dimension, descriptor.volumeDepth,
                    cameraData.xr.GetTextureArraySlice(0), cameraData.xr.GetTextureArraySlice(1))
                    || !cameraData.camera.stereoEnabled)
                    throw new NotSupportedException("XR native arrays require the actual paired physical-eye single-pass array camera.");
                var left = cameraData.GetViewMatrix(0); var right = cameraData.GetViewMatrix(1);
                if (!PreviewMonoBindings.Valid(left) || !PreviewMonoBindings.Valid(right) || left.Equals(right)
                    || !PreviewMonoBindings.Valid(cameraData.GetProjectionMatrix(0)) || !PreviewMonoBindings.Valid(cameraData.GetProjectionMatrix(1)))
                    throw new NotSupportedException("XR native arrays require distinct actual eye views and finite invertible paired projections.");
                var state = draw.State; var filter = renderer.GetComponent<MeshFilter>();
                if (!filter || filter.sharedMesh != state.Mesh || !state.Mesh || state.Mesh.subMeshCount != state.OriginalSubmeshCount
                    || state.Retained != null || state.StaticNativeCompanions || state.Originals.Length < state.Mesh.subMeshCount
                    || !PairedMaterialSlotsMatch(renderer, state.Originals) || draw.Slot < 0 || draw.Slot >= state.Originals.Length
                    || draw.Submesh != Math.Min(draw.Slot, state.Mesh.subMeshCount - 1)
                    || state.Originals[draw.Slot] != contract.MaterialPassSelection.Source)
                    throw new NotSupportedException("XR native arrays lost complete unchanged static geometry and original Material slots.");
                contract.XrNativeArrayMaterialOwner.Validate();
                contract.MaterialPassSelection.Validate(state.Originals[draw.Slot]);
                if (draw.Bindings.XrNativeArrayCamera == null)
                    throw new NotSupportedException("The recorded XR native array camera snapshot is unavailable.");
                draw.Bindings.XrNativeArrayCamera.Validate(cameraData, recordedFrame, execution, requireUpload, flipped);
            }
            if (nativeResources == null) throw new NotSupportedException("The registered native external-array verifier is unavailable.");
            nativeResources.ValidateFrame(target, contract.NativeGlobalArrayRequirements);
        }

        internal static bool IsPairedNativeArrayTarget(bool enabled, bool singlePass, int views,
            TextureDimension dimension, int slices, int leftSlice, int rightSlice)
            => enabled && singlePass && views == 2 && dimension == TextureDimension.Tex2DArray && slices == 2
                && leftSlice == 0 && rightSlice == 1;

        internal void PrepareCurrentBloomFog(UniversalCameraData cameraData, PreviewMonoShaderRegistration.Draw draw,
            UnityEngine.Rendering.RenderGraphModule.TextureUVOrigin colorOrigin)
        {
            if (draw.Bindings?.Contract.CurrentBloomFog != true) return;
            if (!(draw.Renderer is MeshRenderer)
                || draw.Renderer.HasPropertyBlock() && draw.Bindings.Contract.PublishedCurrentRendererSlot?.Owner.IsSkinned != false
                || draw.Source.enableInstancing && draw.Bindings.Contract.CurrentUrpForward?.UsesCurrentBloomFog != true
                || draw.NativeParticle || draw.NativeSkinned || draw.NativeMeshParticle || draw.NativeSprite || draw.NativeLine || draw.NativeTrail)
                throw new NotSupportedException("Current bloom requires the exact static non-instanced MeshRenderer owner without property-block overrides.");
            draw.Bindings.PrepareCurrentBloomFog(nativeResources as ICurrentBloomFogSource, cameraData, colorOrigin);
            var lights = CurrentBloomLightRequirements(draw.Bindings.Contract);
            if (lights.Length != 0) nativeResources.ValidateFrame(cameraData.camera, lights);
        }

        internal void ValidateCurrentBloomFog(UniversalCameraData cameraData, PreviewMonoShaderRegistration.Draw draw,
            UnityEngine.Rendering.RenderGraphModule.TextureUVOrigin colorOrigin)
        {
            if (draw.Bindings?.Contract.CurrentBloomFog != true) return;
            if (!(draw.Renderer is MeshRenderer)
                || draw.Renderer.HasPropertyBlock() && draw.Bindings.Contract.PublishedCurrentRendererSlot?.Owner.IsSkinned != false
                || draw.Source.enableInstancing && draw.Bindings.Contract.CurrentUrpForward?.UsesCurrentBloomFog != true
                || draw.NativeParticle || draw.NativeSkinned || draw.NativeMeshParticle || draw.NativeSprite || draw.NativeLine || draw.NativeTrail)
                throw new NotSupportedException("Current bloom source ownership changed after input preparation.");
            draw.Bindings.ValidateCurrentBloomFog(nativeResources as ICurrentBloomFogSource, cameraData, colorOrigin);
            var lights = CurrentBloomLightRequirements(draw.Bindings.Contract);
            if (lights.Length != 0) nativeResources.ValidateFrame(cameraData.camera, lights);
        }

        private static ShaderRuntimeRequirement[] CurrentBloomLightRequirements(PreviewMonoShaderContract contract)
            => contract.CurrentBloomLightRequirements ?? (contract.CurrentBloomLightRequirements = contract.Report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalGameValue"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex
                && requirement.BindingName == "_DirectionalLightColors").GroupBy(requirement => requirement.NativeBuffer?.LayoutId)
                .Select(group => group.First()).ToArray());

        internal void ValidateTessellationDevice(bool geometryRasterizer = false)
        {
            CheckAccess();
            var device = geometryRasterizer ? tessellationGeometryDevice : tessellationDevice;
            if (disposeRequested || device == null)
                throw new NotSupportedException("The selected tessellation draw lost its initialized actual-device capability witness.");
            device.Validate();
        }

        private void ValidateNativeParticleReservation(PreviewMonoShaderRegistration pending = null)
        {
            if (pending == null && !RequiresStructuralValidation) return;
            bool privateScheduling = registrations.Exists(static registration => registration.HasNativeScheduling) || pending?.HasNativeScheduling == true;
            if (!privateScheduling && pending == null && reservationFrame == Time.frameCount && reservationGeneration == generation) return;
            if (!registrations.Exists(static registration => registration.HasNativeParticles || registration.HasNativeReflection)
                && (pending == null || !pending.HasNativeParticles && !pending.HasNativeReflection)) return;
            if (pending != null) reservationGeneration = -1;
            // Only scheduling closure needs a typed copy of the global renderer list.
            Object[] candidates = privateScheduling ? Resources.FindObjectsOfTypeAll<Renderer>() : Resources.FindObjectsOfTypeAll(typeof(Renderer));
            if ((registrations.Exists(static registration => registration.HasNativeReflection) || pending?.HasNativeReflection == true)
                && (HasNullableStockCaptures || registrations.Exists(NeedsReflectionCohort) || NeedsReflectionCohort(pending)))
            {
                // Materialize the ordered cohort only when a draw actually needs the proof.
                var allDraws = registrations.SelectMany(registration => registration.Draws)
                    .Concat(pending == null ? Enumerable.Empty<PreviewMonoShaderRegistration.Draw>() : pending.Draws).ToArray();
                RequireCurrentReflectionCaptureCohort(allDraws);
            }
            if (privateScheduling)
            {
                ValidateNativeSchedulingClosure(pending, (Renderer[])candidates);
                ValidateNativeParticleRoleClosure(pending, (Renderer[])candidates);
            }
            if (pending != null || reservationGeneration != generation)
            {
                reservationPasses.Clear();
                string lastMode = null;
                foreach (var owner in registrations) CollectPasses(owner);
                if (pending != null) CollectPasses(pending);

                void CollectPasses(PreviewMonoShaderRegistration owner)
                {
                    var draws = owner.ActiveDraws;
                    if (draws == null) return;
                    foreach (var draw in draws)
                    {
                        if (!draw.NativeParticle && !draw.NativeReflection) continue;
                        string mode = PreviewNativePassProjection.RendererListMode(draw.Bindings.Contract.NativeLightMode);
                        if (mode == lastMode) continue;
                        lastMode = mode;
                        var pass = new ShaderTagId(mode);
                        if (!reservationPasses.Contains(pass)) reservationPasses.Add(pass);
                    }
                }
            }
            try
            {
                bool hasIgnoredText = false;
                foreach (var registration in registrations)
                {
                    registration.CollectNativeReservationOwners(reservationOwners);
                    hasIgnoredText |= registration.HasIgnoredTextOwners;
                }
                pending?.CollectNativeReservationOwners(reservationOwners);
                PreparedCameraCohort?.CollectNativeReservationOwners(reservationOwners, this);
                foreach (Renderer candidate in candidates)
                    if (candidate && (candidate.renderingLayerMask & CurrentForwardRenderingLayerMask) != 0 && !reservationOwners.Contains(candidate)
                        && candidate.gameObject.scene.IsValid() && pending?.OwnsIgnoredText(candidate) != true
                        && (!hasIgnoredText || !OwnsIgnoredReservationText(candidate)) && HasNativeParticlePass(candidate))
                        throw new NotSupportedException("The native particle rendering-layer reservation is already used by an unowned renderer (instance " + candidate.GetInstanceID()
                            + ", name='" + candidate.name + "', type=" + candidate.GetType().Name + ", scene='" + candidate.gameObject.scene.name
                            + "', mask=0x" + candidate.renderingLayerMask.ToString("X8") + ", enabled=" + candidate.enabled + ", active=" + candidate.gameObject.activeInHierarchy
                            + ", forceRenderingOff=" + candidate.forceRenderingOff + ", layer=" + candidate.gameObject.layer + ", materials=["
                            + string.Join("; ", candidate.sharedMaterials.Select(m => !m || !m.shader ? "<missing>" : m.shader.name + ":"
                                + string.Join(",", Enumerable.Range(0, m.shader.passCount).Select(p => m.shader.FindPassTagValue(p, new ShaderTagId("LightMode")).name ?? "<untagged>")))) + "]).");
            }
            finally { reservationOwners.Clear(); reservationMaterials.Clear(); reservationPassEligibility.Clear(); }
            if (pending == null) { reservationFrame = Time.frameCount; reservationGeneration = generation; }
            else reservationGeneration = -1;
        }

        private static bool NeedsReflectionCohort(PreviewMonoShaderRegistration registration)
        {
            var draws = registration?.ActiveDraws;
            if (draws == null) return false;
            foreach (var draw in draws)
                if (draw.NativeParticle || draw.NativeParticleRole || !draw.NativeReflection && (draw.Bindings?.Contract.Capture != null
                    || draw.NativeNullableStatic && draw.NullablePassContracts.Any(static contract => contract.Capture != null))) return true;
            return false;
        }

        private bool OwnsIgnoredReservationText(Renderer renderer)
        {
            foreach (var registration in registrations)
                if (registration.OwnsIgnoredText(renderer)) return true;
            return false;
        }
        private static string MaterialPassRegistrationFailure(string predicate, Material material, PreviewMaterialPassSet profile)
        {
            var shader = material ? material.shader : null;
            var contracts = profile?.Contracts ?? Array.Empty<PreviewMonoShaderContract>();
            return "Camera-pass registration failed " + predicate + ". Material '" + (material ? material.name : "<null>")
                + "' (instance " + (material ? material.GetInstanceID() : 0) + "), Shader '" + (shader ? shader.name : "<null>")
                + "' (instance " + (shader ? shader.GetInstanceID() : 0) + "), source enableInstancing=" + (material ? material.enableInstancing.ToString() : "unavailable")
                + "; contracts: " + string.Join("; ", contracts.Select(contract => contract.Report.SerializedFile + ":" + contract.Report.ShaderPathId
                    + " pass=" + contract.PassIndex + " nativeScheduling=" + (contract.NativeScheduling != null)
                    + " retainedCapability=" + contract.HasRetainedInstancingCapabilityProfile
                    + " noObjectTrailCapability=" + contract.HasNonInstancedNativeTrailCapability
                    + " selectedPlayerTrailCapability=" + contract.HasSelectedOriginal2021NativeTrailCapability
                    + " staticCapability=" + contract.HasNonInstancedStaticCapability)) + ".";
        }

        // Only an added private Shader may use a controlled scheduling tag. Every live consumer,
        // including inactive descendants, must remain an exact slot of its receipt's owner kind.
        private void ValidateNativeSchedulingClosure(PreviewMonoShaderRegistration pending, Renderer[] candidates)
        {
            schedulingOwners.Clear(); schedulingOwners.AddRange(registrations);
            if (pending != null) schedulingOwners.Add(pending);
            schedulingShaders.Clear();
            foreach (var registration in schedulingOwners)
                foreach (var draw in registration.Draws)
                    if (draw.Bindings?.Contract.NativeScheduling != null && !schedulingShaders.Contains(draw.Bindings.Contract.NativeSchedulingShader))
                        schedulingShaders.Add(draw.Bindings.Contract.NativeSchedulingShader);
            foreach (var candidate in candidates)
            {
                if (!candidate || !candidate.gameObject.scene.IsValid() || schedulingOwners.Any(registration => registration.OwnsIgnoredText(candidate))) continue;
                candidate.GetSharedMaterials(reservationMaterials);
                for (int slot = 0; slot < reservationMaterials.Count; slot++)
                {
                    var material = reservationMaterials[slot];
                    if (!material || !schedulingShaders.Contains(material.shader)) continue;
                    if (!schedulingOwners.Any(registration => registration.OwnsNativeSchedulingUse(candidate, slot, material)))
                        throw new NotSupportedException("A private scheduling Shader has an uncontrolled live consumer (renderer instance "
                            + candidate.GetInstanceID() + ", material slot " + slot + ", active=" + candidate.gameObject.activeInHierarchy
                            + "); all consumers must be exact registered owner-kind native particle slots, including inactive consumers.");
                }
            }
        }
        private bool HasNativeParticlePass(Renderer candidate)
        {
            // The RendererList selects these exact pass tags as well as the layer bit. All-bit URP cursor/UI materials can share the bit without entering it.
            candidate.GetSharedMaterials(reservationMaterials);
            foreach (var material in reservationMaterials)
            {
                var shader = material ? material.shader : null;
                if (!shader) continue;
                // An active SubShader may change between admissions. Share the
                // lookup only within this one scan of the live renderer set.
                if (!reservationPassEligibility.TryGetValue(shader, out var eligible))
                {
                    var lightMode = new ShaderTagId("LightMode");
                    int passes = shader.passCount;
                    for (int pass = 0; pass < passes; pass++)
                    {
                        var tag = shader.FindPassTagValue(pass, lightMode);
                        if (!reservationPasses.Contains(new ShaderTagId(PreviewNativePassProjection.RendererListMode(tag.name)))) continue;
                        eligible = true;
                        break;
                    }
                    reservationPassEligibility.Add(shader, eligible);
                }
                if (eligible) return true;
            }
            return false;
        }
        private static class FrustumIntersection
        {
            // The public array overload avoids resolving Unity's netstandard-2.1 Span overload from net472.
            internal static readonly Func<Plane[], Bounds, bool> TestBounds = (Func<Plane[], Bounds, bool>)Delegate.CreateDelegate(
                typeof(Func<Plane[], Bounds, bool>), typeof(GeometryUtility).GetMethod("TestPlanesAABB", new[] { typeof(Plane[]), typeof(Bounds) })
                    ?? throw new NotSupportedException("The pinned native GeometryUtility array/bounds overload is unavailable."));
        }
        internal void DrawQueued(PreviewMonoShaderRegistration.Draw draw) { draw.Bindings?.Queued(); draw.LastQueuedFrame = Time.frameCount; draw.QueueCount++; draws++; }
        private Rect lastCurrentViewport;
        private int lastViewportWidth, lastViewportHeight, lastViewportFrame = -1;
        private bool lastViewportBackBuffer;
        internal void CurrentViewport0Observed(Rect viewport, int width, int height, bool backBuffer)
        { lastCurrentViewport = viewport; lastViewportWidth = width; lastViewportHeight = height; lastViewportBackBuffer = backBuffer; lastViewportFrame = Time.frameCount; }
        internal void CameraInputsObserved(bool twoEye) => cameraInputMode = twoEye ? "TwoEyeSinglePassCamera" : "SingleViewControlledPreview";
        internal void Executed(bool transparent)
        {
            if (!transparent) { lastOpaqueFrame = Time.frameCount; return; }
            if (lastOpaqueFrame != Time.frameCount) throw new NotSupportedException("Controlled preview transparent execution has no matching successful opaque phase.");
            if (HasCurrentTransparentStock) { currentStockManualFrame = Time.frameCount; return; }
            lastFrame = lastCompletedSchedulingFrame = Time.frameCount; frames++; error = null;
            foreach (var registration in registrations) registration.FrameExecuted();
        }
        internal void Suspend(string reason)
        {
            CloseNativeShadowCamera(); error = reason; lastFrame = lastCompletedSchedulingFrame = -1;
            if (HasCurrentTransparentStock) HoldCurrentStock(new NotSupportedException(reason));
            bool sharedCapture = registrations.Any(registration => registration.IsSharedCurrentForward
                && registration.Draws.Any(draw => draw.Bindings?.Contract.PreparedNamedCaptureSlot != null));
            foreach (var registration in registrations)
            {
                if (sharedCapture && registration.IsSharedCurrentForward
                    && registration.Draws.Any(draw => draw.Bindings?.Contract.PreparedNamedCaptureSlot != null))
                    registration.QuarantineSharedCurrentForward(new NotSupportedException(reason));
                registration.Suspend(reason);
            }
            // Shared carriers remain published while retirement can still reject.
            // Their exact stock lease/resources drain only with successful source restoration.
            if (!sharedCapture) { ReleaseNullableCapturePartition(); nullableStockTags?.Dispose(); nullableStockTags = null; }
            foreach (var depth in opaqueDepthProducers) depth.Suspend(reason);
        }
        internal void Failed(Exception failure) => Suspend(failure.Message);
        internal bool ContainOptionalInputFailure(Exception failure)
        {
            for (var current = failure; current != null; current = current.InnerException)
                if (current is OptionalAudioInputException optional)
                {
                    // Invalidate the remaining already-recorded passes without aborting
                    // RenderGraph cleanup. Native producer changes may retry next frame.
                    generation++;
                    if (optional.ImmutableBindingFailure) InputLayoutRejected(optional);
                    else Failed(optional);
                    return true;
                }
            return false;
        }
        internal void InputLayoutRejected(NotSupportedException failure)
        { rejectedInputLayout = failure.Message; Suspend(failure.Message); }
        // Publication for a new cull uses a real fresh completed scheduling receipt.
        // Ready intentionally remains false while the camera/context scopes are open.
        internal bool HasFreshCompletedSchedulingFrame => !disposeRequested && feature && camera && camera.isActiveAndEnabled
            && lastCompletedSchedulingFrame >= 0 && lastCompletedSchedulingFrame >= Time.frameCount - 1 && error == null && !scopeUnknown;
        internal bool Ready
        {
            get
            {
                if (disposeRequested || !feature || !camera || !camera.isActiveAndEnabled || lastFrame < Time.frameCount - 1)
                    return false;
                foreach (var registration in registrations)
                    foreach (var shadow in registration.RetainedMonoShadows)
                        if (!shadow.IsCurrent) return false;
                foreach (var producer in opaqueDepthProducers)
                    if (!producer.IsCurrent) return false;
                return (nullableCapturePartition == null || nullableCapturePreparedFrame >= Time.frameCount - 1)
                    && error == null && cameraScope == 0 && contextScope == 0 && !scopeUnknown;
            }
        }
        internal string Error => error;
        internal int FrameCount => frames;
        internal void CheckAccess()
        { if (Thread.CurrentThread.ManagedThreadId != threadId) throw new InvalidOperationException("Use the creating Unity main thread."); }
        internal void CheckMutation()
        { CheckAccess(); if (callbackDepth != 0 || cameraScope != 0 || contextScope != 0 || scopeUnknown) throw new InvalidOperationException("Mutate controlled preview outside rendering callbacks with known closed CPU scopes."); }
        private void SuppressPreparedNativePublications()
        { foreach (var registration in registrations) registration.SuppressPreparedCameraPublications(); }
        private void BeginContext(ScriptableRenderContext unused, List<Camera> cameras)
        {
            contextScope++;
            if (contextScope != 1) { scopeUnknown = true; SuppressPreparedNativePublications(); }
        }
        private void EndContext(ScriptableRenderContext unused, List<Camera> cameras)
        {
            SuppressPreparedNativePublications();
            if (contextScope != 1 || cameraScope != 0) scopeUnknown = true;
            if (preparedCameraScopeDepth != 0) preparedScopeUnknown = true;
            contextScope--;
        }
        private void ValidateExclusiveVisibility(PreviewMonoShaderRegistration pending = null)
        {
            if (PreparedCameraCohort?.OwnsRuntime(this) == true) return;
            foreach (var other in Resources.FindObjectsOfTypeAll<Camera>())
                if (other && other != camera && other.gameObject.scene.IsValid() && other.isActiveAndEnabled
                    && (registrations.Any(r => r.VisibleTo(other)) || (pending != null && pending.VisibleTo(other))))
                    throw new NotSupportedException("Another active camera can see controlled-preview geometry (camera instance " + other.GetInstanceID()
                        + "). Keep the clone visible only to the attached camera; the adapter does not change camera masks or clone layers.");
        }
        private void CloseNativeShadowCamera()
        {
            foreach (var registration in registrations)
                foreach (var shadow in registration.RetainedMonoShadows)
                    if (shadow is IPreviewNativeShadowRendererInputs native) native.CloseCamera();
        }
        private bool HasVisibleRegistration(Camera target)
        {
            foreach (var registration in registrations)
                if (registration.VisibleTo(target)) return true;
            return false;
        }
        private void BeginCamera(ScriptableRenderContext unused, Camera target)
        {
            preparedCameraScopeDepth++;
            if (preparedCameraScopeDepth == 1) preparedScopeCamera = target;
            else preparedScopeUnknown = true;
            CloseNativeShadowCamera();
            bool nativeOwnersValid = true;
            try { if (RequiresStructuralValidation) { nullableStockTags?.Validate(); ValidateNullableStaticClosure(); ValidateCurrentStockClosure(); } }
            catch (NotSupportedException failure) { nativeOwnersValid = false; Failed(failure); }
            // Native URP calls this before Cull. Keep deferred renderers and native trail
            // owners suppressed before changed activity/modes can expose unsupported draws.
            foreach (var registration in registrations)
                try { registration.ValidateNativeOwnersBeforeCull(target); }
                catch (NotSupportedException failure)
                {
                    if (registration.IsSharedCurrentForward) registration.QuarantineSharedCurrentForward(failure);
                    else { nativeOwnersValid = false; Failed(failure); }
                }
            // A nested camera or a second cull in the same frame needs its own snapshot.
            SceneLightSnapshot preCullLights = PrepareNativeAuthoredBeforeCull(target);
            try { ValidateStructuralCurrentForwardBeforeCull(target, preCullLights); }
            catch (NotSupportedException failure) { nativeOwnersValid = false; Failed(failure); }
            foreach (var depth in opaqueDepthProducers)
                try { depth.BeforeCameraCull(); }
                catch (Exception failure) { nativeOwnersValid = false; Failed(failure); }
            if (target == camera)
            {
                nativeRoleCameraContext = unused; nativeRoleContextFrame = Time.frameCount;
                cameraScope++; if (cameraScope != 1) scopeUnknown = true; lastFrame = -1; lastOpaqueFrame = -1;
                try { if (RequiresStructuralValidation) ValidateExclusiveVisibility(); SnapshotNullableCaptureCanvases(); SnapshotNullableCaptureVisibility(); nullableCapturePartition?.OpenCamera(); visibilityError = null;
                    if (nativeOwnersValid && !scopeUnknown)
                        foreach (var registration in registrations)
                            foreach (var shadow in registration.RetainedMonoShadows)
                                if (shadow is IPreviewNativeShadowRendererInputs native) native.BeforeCameraCull(target); }
                catch (Exception failure) { visibilityError = failure.Message; Failed(failure); }
            }
            else if (PreparedCameraCohort == null && RequiresStructuralValidation && target && HasVisibleRegistration(target))
            {
                visibilityError = "A foreign camera entered the controlled-preview visibility scope; restore exclusive camera visibility.";
                Suspend(visibilityError);
            }
        }
        private void EndCamera(ScriptableRenderContext unused, Camera target)
        {
            SuppressPreparedNativePublications();
            if (preparedCameraScopeDepth != 1 || preparedScopeCamera != target) preparedScopeUnknown = true;
            preparedCameraScopeDepth--;
            if (preparedCameraScopeDepth == 0) preparedScopeCamera = null;
            CloseNativeShadowCamera();
            if (target != camera) return;
            try { nullableCapturePartition?.CloseCamera(); CloseCurrentStockCamera(); }
            catch (NotSupportedException failure) { Failed(failure); }
            finally { if (cameraScope != 1) scopeUnknown = true; cameraScope--; nativeRoleCameraContext = default; nativeRoleContextFrame = -1; nullableCaptureCanvases.Clear(); nullableCaptureVisibility.Clear(); }
        }
        /// <summary>Detached CPU scheduling/input evidence. No GPU execution or original visual parity is claimed.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            CheckAccess(); return new Dictionary<string, object>
            {
                ["Scope"] = "Explicit controlled original-MONO preview; production admission unchanged", ["FrameCount"] = frames,
                ["LastCompletedCameraSchedulingFrame"] = lastCompletedSchedulingFrame,
                ["CurrentTransparentStock"] = CurrentStockDiagnostics(),
                ["NativeNullableInputPreparationFrames"] = nullableInputFrames, ["NativeNullableStockDrawingObserved"] = false,
                ["NativeNullableSupplementalFrames"] = nullableSupplementalFrames,
                ["NativeNullableSupplementalGameLayers"] = nullableLastSupplementalFrame == lastCompletedSchedulingFrame ? nullableSupplementalLayers : 0,
                ["NativeNullableSupplementalOrdering"] = nullableSupplementalFrames != 0 ? RetainedStockCameraPasses.SupplementalOrderingReason : null,
                ["DrawSubmissions"] = draws, ["NativeMeshParticleAdmissions"] = nativeMeshParticleAdmissions.ToArray(), ["NativeParticleRenderingLayerMask"] = NativeParticleRenderingLayerMask, ["LastError"] = error, ["PendingRetiredBindings"] = retired.Count,
                ["ContextScope"] = contextScope, ["TargetCameraScope"] = cameraScope, ["ScopeUnknown"] = scopeUnknown,
                ["PreparedCameraScopeDepth"] = preparedCameraScopeDepth, ["PreparedCameraScopeUnknown"] = preparedScopeUnknown,
                ["RegistersDiagnosticNativeInputs"] = diagnosticNativeInputs,
                ["SharedViewport0Targets"] = sharedViewport0Targets?.Diagnostics(),
                ["CurrentCameraViewport0Policy"] = HasCurrentCameraViewport0Diagnostic ? "Explicit FPFC current native viewport0 on a single 2D target, direct non-instanced physical instance0; original SPS viewport array/origins/extents/depth/provider remain unfulfilled; XR/procedural/consumed VertexID rejected" : null,
                ["LastCurrentViewport0"] = new[] { lastCurrentViewport.x, lastCurrentViewport.y, lastCurrentViewport.width, lastCurrentViewport.height },
                ["LastCurrentViewportTargetWidth"] = lastViewportWidth, ["LastCurrentViewportTargetHeight"] = lastViewportHeight,
                ["LastCurrentViewportBackBuffer"] = lastViewportBackBuffer, ["LastCurrentViewportFrame"] = lastViewportFrame,
                ["OriginalSourceViewportDeliveryVerified"] = false,
                ["CameraCaptureFrame"] = captureFrame, ["NamedCaptureCopiesThisFrame"] = namedCaptureCopies, ["PerObjectCaptureCopiesThisFrame"] = objectCaptureCopies,
                ["CameraCaptureWidth"] = captureWidth, ["CameraCaptureHeight"] = captureHeight,
                ["CameraCaptureSourceOrigin"] = captureSourceOrigin, ["CameraCaptureTextureOrigin"] = captureTextureOrigin,
                ["LastCaptureInputLayout"] = CaptureInputDiagnostics(), ["RejectedInputLayout"] = rejectedInputLayout,
                ["SceneColorSource"] = (HasNativeUrpSceneColor ? PreviewSceneColorSource.UrpOpaqueTexture : SceneColorSource).ToString(),
                ["NativeUrpSceneColorCopiesThisFrame"] = nativeUrpSceneColorCopyFrame == Time.frameCount ? nativeUrpSceneColorCopies : 0,
                ["UrpSceneColorPackingCopiesThisFrame"] = urpSceneColorPackingFrame == Time.frameCount ? 1 : 0,
                ["CameraCaptureScope"] = HasCameraCaptures ? (UsesUrpSceneColor || HasNativeUrpSceneColor)
                    ? "URP opaque scene color; transparent objects and earlier controlled effects are excluded. Matching 2D/array inputs borrow the frame texture; packed stereo inputs share one packing copy."
                    : "Current color inside controlled draw order, named first-use/per-object copies; native SPI eye slices packed in current eye order. Original pixels and host-transparent interleave remain unqualified" : null,
                ["CameraInputMode"] = cameraInputMode, ["StereoWitness"] = false,
                ["NativeParticleDelivery"] = "Native RendererLists retain original particle simulation, generated geometry and engine per-draw matrices. Exact private renderer/role/pass tags isolate camera continuations with independent capture bindings. The earlier shared ForwardBase route retains its existing ForwardAdd restriction.",
                ["LastNativeRoleListStatus"] = lastNativeRoleListStatus?.ToString(), ["NativeRoleListQueries"] = nativeRoleListQueries,
                ["PopulatedNativeRoleLists"] = populatedNativeRoleLists, ["EmptyNativeRoleLists"] = emptyNativeRoleLists,
                ["Ordering"] = "Controlled opaques after host opaques/skybox; controlled transparents before host transparents. Native particle sorting/culling; controlled draws use sorting-layer value; renderer order; authored queue; bounds-center distance; renderer instance ID; original material slot; authored camera-pass index. No original opaque optimization/occlusion/transparent-interleave parity claim.",
                ["GpuProgramSelectionOrDeliveryProven"] = false, ["Registrations"] = registrations.Select(r => r.GetDiagnostics()).ToArray(),
                ["NativeRolePersistentResources"] = nativeRoleTextures.Values.Select(texture => texture.Diagnostics()).ToArray(),
                ["RawStereoDepthPacking"] = rawStereoDepth?.Diagnostics(),
                ["OriginalOpaqueDepth"] = opaqueDepthProducers.Concat(retiredOpaqueDepth).Select(draw => draw.GetDiagnostics()).ToArray(),
                ["TessellationDeviceCapability"] = tessellationDevice?.Diagnostics(),
                ["TessellationGeometryDeviceCapability"] = tessellationGeometryDevice?.Diagnostics()
            };
        }
        /// <summary>Invalidates future draws, restores registration state and detaches the owned feature. Continue PumpCleanup until ownership drains.</summary>
        public void Dispose()
        {
            CheckMutation(); if (disposeRequested) return;
            using (RendererEscapeAuditScope.Enter())
            {
                foreach (var registration in registrations.ToArray()) Unregister(registration);
                foreach (var depth in opaqueDepthProducers.ToArray()) UnregisterOriginalOpaqueDepth(depth);
                Detach(feature); disposeRequested = true;
                rawStereoDepth?.Retire();
                tessellationDevice?.Retire(); tessellationGeometryDevice?.Retire();
            }
        }
        private void Detach(PreviewMonoShaderRendererFeature owned)
        {
            CheckMutation(); if (!owned || owned != feature) return;
            foreach (var depth in opaqueDepthProducers.ToArray()) UnregisterOriginalOpaqueDepth(depth);
            // Private scheduling copies must never survive loss of their current-camera validator.
            // Ordinary ForwardBase registrations retain the existing detach behavior.
            using (RendererEscapeAuditScope.Enter())
                foreach (var registration in registrations.Where(registration => registration.HasNativeScheduling || currentStockOwners.ContainsKey(registration)).ToArray()) Unregister(registration);
            ReleaseNullableCapturePartition(); nullableStockTags?.Dispose(); nullableStockTags = null; ReleaseCurrentTransparentStock();
            foreach (var registration in registrations) registration.Suspend("Native stock consumer attachment released; re-register before reuse.");
            generation++; features.Remove(owned); owned.Unbind(); owned.Dispose(); Object.Destroy(owned); feature = null;
            RenderPipelineManager.beginContextRendering -= BeginContext; RenderPipelineManager.endContextRendering -= EndContext;
            RenderPipelineManager.beginCameraRendering -= BeginCamera; RenderPipelineManager.endCameraRendering -= EndCamera;
            lastFrame = lastCompletedSchedulingFrame = -1;
        }
        private sealed class Attachment : IDisposable
        {
            private readonly PreviewMonoShaderRuntime owner; private readonly PreviewMonoShaderRendererFeature feature;
            internal Attachment(PreviewMonoShaderRuntime owner, PreviewMonoShaderRendererFeature feature) { this.owner = owner; this.feature = feature; }
            public void Dispose() => owner.Detach(feature);
        }
    }

}
