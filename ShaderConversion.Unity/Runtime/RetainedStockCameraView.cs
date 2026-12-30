using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using RetainedRoot = ShaderConversion.Unity.LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration;

namespace ShaderConversion.Unity
{
    internal sealed class RetainedStockCameraView : IRetainedStockCameraView
    {
        internal readonly LegacyShaderRuntimeHost.RetainedStockCameraSet Set;
        internal readonly UniversalRenderer Renderer;
        internal readonly RetainedStockCameraPasses Feature;
        internal bool RequiresSceneLightSnapshot { get; private set; }
        internal LegacyCameraSetRendererFeature.Attachment Dispatcher;
        private readonly RetainedStockTransformHierarchy transforms;
        internal readonly Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, List<RetainedStockCameraHelper>> Roots
            = new Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, List<RetainedStockCameraHelper>>();
        private readonly Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, RetainedStockMeshProducer.CameraScope> meshScopes
            = new Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, RetainedStockMeshProducer.CameraScope>();
        private sealed class RetiredHelper
        {
            internal readonly RetainedStockCameraHelper Helper;
            internal readonly LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration Root;
            internal readonly int ThroughFrame;
            internal RetiredHelper(RetainedStockCameraHelper helper, LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root, int throughFrame)
            { Helper = helper; Root = root; ThroughFrame = throughFrame; }
        }
        private readonly List<RetiredHelper> retiredHelpers = new List<RetiredHelper>();
        private readonly Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, (int Opaque, int Transparent)> gameLayers
            = new Dictionary<LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration, (int, int)>();
        private int opaqueGameLayers, transparentGameLayers;
        // Rebuilt alongside the camera's plans. Never cache a completed validation
        // across graph stages, since live owners can change between callbacks.
        private readonly HashSet<RetainedRoot> opaqueInputRoots = new HashSet<RetainedRoot>();
        private readonly HashSet<RetainedRoot> transparentInputRoots = new HashSet<RetainedRoot>();
        public int OwnedGameLayers(bool transparent) => transparent ? transparentGameLayers : opaqueGameLayers;
        internal bool HasSupplementalGameLayers(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root)
            => gameLayers.TryGetValue(root, out var layers)
                && (Feature.HasSupplementalGameLayers(layers.Opaque, false) || Feature.HasSupplementalGameLayers(layers.Transparent, true));
        private ShaderRuntimeRequirement[] lightArrays = Array.Empty<ShaderRuntimeRequirement>();
        private int beforeCullFrame = -1;
        private bool beforeCullStereo, opaqueSubmitted, transparentSubmitted;
        internal bool Closing, Released;
        public PreviewMonoBindings[] Captures { get; private set; } = Array.Empty<PreviewMonoBindings>();
        public GraphicsBuffer[] CaptureBuffers { get; private set; } = Array.Empty<GraphicsBuffer>();
        public RetainedStockCurrentSlot[] CurrentSlots { get; private set; } = Array.Empty<RetainedStockCurrentSlot>();
        internal Exception Failure;
        internal Exception BeforeCullRootAbort { get; private set; }
        public Camera Camera { get; }
        public long Generation { get; internal set; }
        public bool IsHeld => Failure != null || BeforeCullRootAbort != null || Closing;
        public bool IsInCameraScope { get; private set; }
        public bool HasOpaque { get; private set; }
        public bool HasTransparent { get; private set; }
        public bool RequiresDepth { get; private set; }
        private bool particleDepth;
        public bool RequiresOpaqueSceneColor { get; private set; }
        public bool RequiresOpaqueTextureOnlyReflection { get; private set; }
        private PinnedStockCaptureReflectionProducer.Observation opaqueReflection;
        private bool opaqueStereoSelection, transparentStereoSelection, opaqueStructuralPrimary;
        public bool RequiresStereoSelection(bool transparent) => transparent ? transparentStereoSelection : opaqueStereoSelection;

        internal RetainedStockCameraView(LegacyShaderRuntimeHost.RetainedStockCameraSet set, Camera camera, UniversalRenderer renderer,
            RetainedStockCameraPasses feature)
        { Set = set; Camera = camera; Renderer = renderer; Feature = feature; transforms = new RetainedStockTransformHierarchy(set.DestroyOwnedObject); }

        internal void AddRoot(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root)
        {
            var helpers = new List<RetainedStockCameraHelper>(); Roots.Add(root, helpers);
            if (root.MeshLease != null) meshScopes.Add(root, root.MeshLease.CreateCameraScope(Camera));
            foreach (var particle in root.ParticleTrails) particle.Attach(this);
            foreach (var source in root.Sources)
            {
                var helper = new RetainedStockCameraHelper(source, root.Plan, transforms, Set.DestroyOwnedObject,
                    root.ValidationPolicy, value => { helpers.Add(value); root.Helpers.Add(value); }, this);
                LegacyShaderRuntimeHost.ClaimRetainedStockHelper(helper, this);
                root.ApplyOwnedColors(helper);
            }
            foreach (var publication in root.Skinned) publication.Attach(this);
        }

        internal void RemoveRoot(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root)
        {
            if (!Roots.TryGetValue(root, out var helpers)) return;
            if (meshScopes.TryGetValue(root, out var meshScope)) { meshScope.Close(); meshScopes.Remove(root); }
            int throughFrame = Math.Max(Time.frameCount, Feature.LastReferencedFrame);
            root.LastReferencedFrame = Math.Max(root.LastReferencedFrame, throughFrame);
            foreach (var helper in helpers)
            {
                if (helper.IsReleased || retiredHelpers.Any(retired => ReferenceEquals(retired.Helper, helper))) continue;
                helper.BeginRetirement();
                retiredHelpers.Add(new RetiredHelper(helper, root, throughFrame));
            }
            foreach (var particle in root.ParticleTrails) particle.Detach(this);
            foreach (var publication in root.Skinned) publication.Detach(this);
            root.RemoveCamera(Camera);
            gameLayers.Remove(root);
            Roots.Remove(root);
            opaqueInputRoots.Remove(root);
            transparentInputRoots.Remove(root);
        }

        internal void Refresh(long generation, bool revalidateMixedRoots = true)
        {
            Generation = generation; HasOpaque = false; HasTransparent = false; particleDepth = false;
            RequiresOpaqueTextureOnlyReflection = false;
            RequiresSceneLightSnapshot = false;
            opaqueStereoSelection = transparentStereoSelection = opaqueStructuralPrimary = false;
            gameLayers.Clear(); opaqueGameLayers = transparentGameLayers = 0;
            opaqueInputRoots.Clear(); transparentInputRoots.Clear();
            var plans = new List<RuntimeBufferPlan>();
            foreach (var pair in Roots)
            {
                if (pair.Key.Closing) continue;
                int rootOpaqueLayers = 0, rootTransparentLayers = 0;
                bool opaqueInputs = pair.Key.ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics
                    || pair.Key.ParticleTrails.Count != 0 || pair.Key.Skinned.Count != 0;
                bool transparentInputs = opaqueInputs;
                foreach (var source in pair.Key.Sources)
                    RequiresSceneLightSnapshot |= !source.AuthoredForceOff && source.Shadow.RequiresStockLightSnapshot;
                foreach (var particle in pair.Key.ParticleTrails)
                {
                    HasOpaque |= particle.HasOpaque; HasTransparent |= particle.HasTransparent; plans.AddRange(particle.Plans);
                    particleDepth |= particle.RequiresDepth;
                    transparentStereoSelection |= particle.RequiresAuthoredTrailSpi;
                    int layer = 1 << particle.Renderer.gameObject.layer;
                    if (particle.HasOpaque) rootOpaqueLayers |= layer;
                    if (particle.HasTransparent) rootTransparentLayers |= layer;
                }
                foreach (var publication in pair.Key.Skinned)
                {
                    RequiresSceneLightSnapshot |= publication.RequiresSceneLightSnapshot;
                    bool opaque = publication.HasQueue(this, false), transparent = publication.HasQueue(this, true);
                    HasOpaque |= opaque; HasTransparent |= transparent; plans.AddRange(publication.Plans);
                    opaqueStereoSelection |= opaque; transparentStereoSelection |= transparent;
                    if (opaque)
                        foreach (var input in publication.Plan.Inputs)
                            opaqueStructuralPrimary |= !input.IsTransparent && input.Use.Shader.PreparedShader.StructuralPrimary != null;
                    int layer = 1 << publication.Renderer.gameObject.layer;
                    if (opaque) rootOpaqueLayers |= layer;
                    if (transparent) rootTransparentLayers |= layer;
                }
                foreach (var helper in pair.Value)
                {
                    opaqueInputs |= helper.ValidateOpaqueInputs;
                    transparentInputs |= helper.ValidateTransparentInputs;
                    HasOpaque |= helper.HasOpaque; HasTransparent |= helper.HasTransparent;
                    RequiresOpaqueTextureOnlyReflection |= helper.RequiresTextureOnlyReflection;
                    opaqueStereoSelection |= helper.HasStereoSelection(false);
                    opaqueStructuralPrimary |= helper.HasOpaqueStructuralPrimary;
                    transparentStereoSelection |= helper.HasStereoSelection(true);
                    plans.AddRange(helper.Plans);
                    int layer = 1 << helper.Renderer.gameObject.layer;
                    if (helper.HasOpaque) rootOpaqueLayers |= layer;
                    if (helper.HasTransparent) rootTransparentLayers |= layer;
                }
                gameLayers.Add(pair.Key, (rootOpaqueLayers, rootTransparentLayers));
                if (opaqueInputs) opaqueInputRoots.Add(pair.Key);
                if (transparentInputs) transparentInputRoots.Add(pair.Key);
                opaqueGameLayers |= rootOpaqueLayers; transparentGameLayers |= rootTransparentLayers;
            }
            Captures = Roots.Where(pair => !pair.Key.Closing).SelectMany(pair => pair.Value)
                .SelectMany(helper => helper.CaptureBindings)
                .Concat(Roots.Keys.Where(root => !root.Closing).SelectMany(root => root.Skinned)
                    .SelectMany(publication => publication.CaptureBindings(this))).ToArray();
            lightArrays = Roots.Keys.Where(root => !root.Closing && root.SourceFailure == null)
                .SelectMany(root => root.Plan.LightArrays).Distinct().ToArray();
            CurrentSlots = Roots.Where(pair => !pair.Key.Closing).SelectMany(pair => pair.Value).SelectMany(helper => helper.CurrentSlots).ToArray();
            foreach (var slot in CurrentSlots)
                RequiresSceneLightSnapshot |= slot.Inputs.UsesUnshadowedCurrentInputs;
            CaptureBuffers = Captures.SelectMany(binding => binding.RetainedCaptureBuffers()).ToArray();
            // Global aliases are shared by the complete view. Re-admit mixed ABI
            // separation when its existing owner/plan union changes, never per draw.
            if (revalidateMixedRoots && Roots.Keys.Any(root => !root.Closing && root.SourceFailure == null && root.Plan.Mixed != null))
            {
                var directUses = Roots.Keys.Where(root => !root.Closing).SelectMany(root => root.Plan.Materials.Values).ToArray();
                foreach (var root in Roots.Keys)
                    if (!root.Closing && root.SourceFailure == null && root.Plan.Mixed != null)
                    {
                        try
                        {
                            root.Plan.Mixed.AuthenticateDirectWrites(directUses);
                            root.Plan.Mixed.AuthenticateAdditionalWrites(Set.AllocatedGlobalWriteNames, Array.Empty<string>());
                            if (Set.OrdinaryOwner != null)
                                root.Plan.Mixed.AuthenticateAdditionalWrites(Set.OrdinaryOwner.GlobalWriteNames,
                                    Set.OrdinaryOwner.PassTags.Select(tag => tag.name));
                        }
                        catch (NotSupportedException failure) { root.FailSource(failure); }
                    }
            }
            ValidateDepthPriming();
            RequiresDepth = particleDepth;
            Feature.RefreshPlans(plans);
        }

        private void ValidateDepthPriming()
        {
            if (opaqueStructuralPrimary && Renderer.depthPrimingMode != DepthPrimingMode.Disabled)
                throw new NotSupportedException("Opaque retained primary without a depth prepass requires depth priming disabled.");
        }

        internal void Gate()
        {
            foreach (var pair in Roots)
            {
                pair.Key.Plan.DormantStaticDescendants.MaintainSuppression();
                foreach (var helper in pair.Value) helper.SetVisible(false);
                foreach (var particle in pair.Key.ParticleTrails) particle.Gate();
                foreach (var publication in pair.Key.Skinned) publication.Gate();
            }
        }

        internal void BeforeCull(SceneLightSnapshot activeLights)
        {
            if (IsHeld) return;
            IsInCameraScope = true; opaqueSubmitted = transparentSubmitted = false;
            RequiresOpaqueSceneColor = false;
            RequiresDepth = particleDepth;
            try
            {
                RequireCamera();
                beforeCullFrame = Time.frameCount; beforeCullStereo = Camera.stereoEnabled;
                foreach (var root in Roots.Keys)
                {
                    if (root.Closing) continue;
                    if (root.SourceFailure != null)
                    {
                        if (root.QuarantinePending && TryAbortForRoot(root, root.SourceFailure)) return;
                        continue;
                    }
                    try
                    {
                        root.RequireLiveSources();
                        root.Plan.Animation?.Sample();
                    }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    { if (TryAbortForRoot(root, failure)) return; throw; }
                }
                transforms.Synchronize(Camera);
                foreach (var pair in Roots)
                {
                    var root = pair.Key;
                    if (root.Closing || root.SourceFailure != null) continue;
                    foreach (var helper in pair.Value) helper.PrepareStaticBounds();
                    if (meshScopes.TryGetValue(root, out var meshScope))
                    {
                        meshScope.Begin();
                        foreach (var helper in pair.Value) helper.PrepareGeneratedBounds(meshScope);
                    }
                    try { root.ValidateDormantStaticSources(true); }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    {
                        // Suppression-only groups own no draw, capture or input.
                        // Their sources remain claimed and suppressed on failure.
                        if (root.Plan.SuppressionOnly && Set.TryQuarantineBeforeCull(root, failure)) continue;
                        if (TryAbortForRoot(root, failure)) return;
                        throw;
                    }
                    try { root.ValidateSourcesIfRequested(); }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    { if (root.Plan.Scope.IsRendererGroup && TryAbortForRoot(root, failure)) return; throw; }
                    root.MaintainOwnedSuppression();
                    foreach (var source in root.Sources)
                    {
                        if (source.AuthoredForceOff || !source.Shadow.Active) continue;
                        try { source.Shadow.BeforeCullStockAttributed(Camera, activeLights); }
                        catch (OriginalShadowDemandException failure) when (failure.Matches(source.Source, Camera))
                        { if (TryAbortForShadowDemand(root, source.Source, failure)) return; throw; }
                    }
                    foreach (var helper in pair.Value)
                    {
                        helper.ValidateBeforeCull(); helper.ValidateStereoSelections(Camera); helper.SetVisible(true);
                        if (!RequiresOpaqueSceneColor) RequiresOpaqueSceneColor = helper.SamplesOpaqueSceneColor;
                        if (!RequiresDepth) RequiresDepth = helper.SamplesCameraDepth;
                        var slots = helper.CurrentSlots;
                        for (int index = 0; index < slots.Count; index++)
                            slots[index].BeforeCull(Camera, activeLights);
                    }
                    try { foreach (var particle in root.ParticleTrails) particle.BeforeCull(this); }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    { if (TryAbortForRoot(root, failure)) return; throw; }
                    foreach (var publication in root.Skinned)
                    {
                        try { publication.BeforeCull(this, activeLights); }
                        catch (OriginalShadowDemandException failure) when (failure.Matches(publication.Renderer, Camera))
                        { if (TryAbortForShadowDemand(root, publication.Renderer, failure)) return; throw; }
                    }
                }
            }
            catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException)) { Hold(failure); }
        }

        private bool TryAbortForShadowDemand(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root,
            Renderer renderer, OriginalShadowDemandException failure)
        {
            if (!Set.CanQuarantineShadowDemand(root)) return false;
            var attributed = new NotSupportedException("Retained stock root " + root.Root.GetInstanceID()
                + " renderer " + renderer.GetInstanceID() + " has unsupported original shadow demand in camera "
                + Camera.GetInstanceID() + ".", failure);
            root.FailSource(attributed);
            return TryAbortForRoot(root, attributed);
        }

        private bool TryAbortForRoot(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration root, Exception failure)
        {
            if (!Set.TryQuarantineBeforeCull(root, failure)) return false;
            BeforeCullRootAbort = BeforeCullRootAbort ?? failure;
            foreach (var owner in Roots.Keys) owner.RemoveCamera(Camera);
            Gate(); return true;
        }

        internal void CompleteRootQuarantine()
        {
            if (IsInCameraScope || Feature.HasOpenNativeLease)
                throw new InvalidOperationException("Complete root quarantine only after the actual camera/native scopes close.");
            foreach (var root in Roots.Keys) root.RemoveCamera(Camera);
            BeforeCullRootAbort = null;
        }

        internal static bool IsMonoView(Camera camera, UniversalAdditionalCameraData additional)
        {
            if (camera.stereoEnabled) return false;
            if (additional && !additional.allowXRRendering) return true;
            // XRLayout.AddCamera uses the empty XR pass for a camera targeting a texture.
            // Accept only a single 2D surface and still check the actual pass at submission.
            var target = camera.targetTexture;
            return target && target.dimension == TextureDimension.Tex2D && target.volumeDepth == 1
                && target.vrUsage == VRTextureUsage.None;
        }

        private void RequireCamera()
        {
            var additional = Camera ? Camera.GetComponent<UniversalAdditionalCameraData>() : null;
            if (!Camera || !Camera.isActiveAndEnabled || Camera.allowDynamicResolution || Camera.rect != new Rect(0, 0, 1, 1)
                || additional && additional.renderType != CameraRenderType.Base
                || !ReferenceEquals(LegacyShaderRuntimeHost.CameraSet.CurrentRenderer(Camera), Renderer)
                || Camera != Set.PrimaryCamera && !IsMonoView(Camera, additional)
                || Dispatcher?.IsActive != true)
                throw new NotSupportedException("The retained stock view lost its exact active Base camera, renderer, fixed viewport or private feature; detach and reattach this view.");
            if (Shader.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO") || Shader.IsKeywordEnabled("STEREO_MULTIVIEW_ON"))
                throw new NotSupportedException("Retained stock cannot select an original SPS or multiview camera scope.");
        }

        public void ValidateFrame(UniversalCameraData camera, UniversalLightData currentLights, bool inputsOnly, bool transparent)
        {
            if (IsHeld || !IsInCameraScope || camera == null || camera.camera != Camera
                || beforeCullFrame != Time.frameCount || beforeCullStereo != camera.xr.enabled)
                throw new NotSupportedException("Retained stock has no matching actual camera/frame/MONO-or-SPI pre-cull receipt.");
            RequireCamera();
            ValidateDepthPriming();
            if (lightArrays.Length != 0) Set.LightSource.ValidateFrame(Camera, lightArrays);
            // Only input owners are consumed at record and upload. Camera-wide
            // resources above and all live draw/suppression checks at raster stay intact.
            var inputRoots = transparent ? transparentInputRoots : opaqueInputRoots;
            if (inputsOnly && inputRoots.Count == 0) return;
            transforms.ValidateSnapshot(Camera, inputsOnly);
            foreach (var pair in Roots)
            {
                var root = pair.Key;
                if (root.Closing || root.SourceFailure != null || inputsOnly && !inputRoots.Contains(root)) continue;
                if (meshScopes.TryGetValue(root, out var meshScope)) meshScope.Validate(Camera);
                root.RequireLiveSources();
                root.ValidateDormantStaticSources(false);
                root.MaintainOwnedSuppression();
                foreach (var helper in pair.Value)
                    if (!inputsOnly || (transparent ? helper.ValidateTransparentInputs : helper.ValidateOpaqueInputs))
                        helper.ValidateLiveScope();
                foreach (var particle in root.ParticleTrails) particle.ValidateFrame(this);
                foreach (var publication in root.Skinned) publication.ValidateFrame(this, currentLights);
                foreach (var source in root.Sources) if (!source.AuthoredForceOff) source.Shadow.ValidateFrame(Camera, currentLights);
            }
        }

        public void ObserveCurrentReflection(PinnedStockCaptureReflectionProducer.Observation observation, bool transparent)
        {
            if (!transparent && RequiresOpaqueTextureOnlyReflection) opaqueReflection = observation;
            foreach (var slot in CurrentSlots)
                if ((slot.Publication.Copy.renderQueue > RenderQueueRange.opaque.upperBound) == transparent) slot.ObserveReflection(observation);
        }
        public void RecordCurrentInputs(UniversalCameraData camera, UniversalLightData currentLights, UniversalShadowData shadows, bool transparent)
        {
            foreach (var slot in CurrentSlots)
                if ((slot.Publication.Copy.renderQueue > RenderQueueRange.opaque.upperBound) == transparent)
                    slot.Record(camera, currentLights, shadows);
        }
        public void UploadCurrentInputs(CommandBuffer command, UniversalCameraData camera, bool flipped, bool transparent)
        {
            foreach (var slot in CurrentSlots)
                if ((slot.Publication.Copy.renderQueue > RenderQueueRange.opaque.upperBound) == transparent) slot.Upload(command, camera, flipped);
        }
        public void ValidateCurrentRaster(UniversalCameraData camera, bool flipped, bool transparent)
        {
            if (RequiresStereoSelection(transparent)) OwnedShaderSelection.ValidateRetainedStockStereoRaster(camera);
            foreach (var pair in Roots)
                if (!pair.Key.Closing && pair.Key.SourceFailure == null)
                {
                    foreach (var helper in pair.Value)
                    {
                        helper.ValidateStereoSelections(camera.camera, camera.xr.enabled, transparent);
                        if (!transparent) helper.ValidateTextureOnlyReflection(camera, opaqueReflection);
                    }
                    foreach (var publication in pair.Key.Skinned) publication.ValidateRaster(this, camera.xr.enabled, transparent);
                }
            foreach (var slot in CurrentSlots)
                if ((slot.Publication.Copy.renderQueue > RenderQueueRange.opaque.upperBound) == transparent) slot.ValidateRaster(camera, flipped);
        }

        public void Hold(Exception failure)
        { Failure = Failure ?? failure ?? new NotSupportedException("The retained stock view was held."); Gate(); }

        public void Submitted(bool transparent, bool includedOwned)
        {
            if (!includedOwned || IsHeld) return;
            if (transparent) transparentSubmitted = true; else opaqueSubmitted = true;
        }

        internal void EndCamera()
        {
            opaqueReflection = default;
            Gate();
            if (!IsInCameraScope) return;
            // Keep the scope live if restoration fails. Ownership mutations must remain blocked until retry succeeds.
            Feature.CloseCamera();
            foreach (var root in Roots.Keys)
                foreach (var publication in root.Skinned) publication.EndCamera(this);
            foreach (var meshScope in meshScopes.Values) meshScope.Close();
            IsInCameraScope = false;
            if (!IsHeld && (HasOpaque && !opaqueSubmitted || HasTransparent && !transparentSubmitted))
                Hold(new NotSupportedException("The retained stock view ended without all required conditional native color submissions."));
            if (!IsHeld)
                foreach (var root in Roots.Keys) root.RecordScheduledCamera(Camera);
        }

        internal void Close()
        {
            Closing = true; Gate();
            foreach (var root in Roots.Keys.ToArray()) RemoveRoot(root);
        }

        internal bool PumpRelease()
        {
            if (Released) return true;
            if (IsInCameraScope) EndCamera();
            PumpRetiredHelpers();
            if (!Closing || Roots.Count != 0 || retiredHelpers.Count != 0 || transforms.HasOutstandingOwnership
                || Set.registrations.Any(root => root.Skinned.Any(publication => publication.HasOutstandingView(this)))
                || !Feature.TryRelease()) return false;
            Dispatcher?.Dispose(); Released = true; return true;
        }

        internal void PumpRetiredHelpers()
        {
            if (IsInCameraScope || Feature.HasOpenNativeLease) return;
            int checkedFrame = int.MinValue;
            bool pendingGpu = false;
            for (int index = retiredHelpers.Count - 1; index >= 0; index--)
            {
                var retired = retiredHelpers[index];
                if (checkedFrame != retired.ThroughFrame)
                {
                    checkedFrame = retired.ThroughFrame;
                    pendingGpu = Feature.HasPendingGpuWorkThroughFrame(checkedFrame);
                }
                if (pendingGpu) continue;
                var previous = Set.cleanupRoot;
                Set.cleanupRoot = retired.Root;
                try { retired.Helper.Retire(Set.DestroyOwnedObject); retired.Helper.PumpRelease(); }
                finally { Set.cleanupRoot = previous; }
                if (!retired.Helper.IsReleased) continue;
                LegacyShaderRuntimeHost.ReleaseRetainedStockHelper(retired.Helper, this);
                retiredHelpers.RemoveAt(index);
            }
            transforms.PumpCleanup();
        }

        internal IReadOnlyDictionary<string, object>[] RetirementDiagnostics()
            => retiredHelpers.Select(retired => (IReadOnlyDictionary<string, object>)new Dictionary<string, object> {
                ["ThroughFrame"] = retired.ThroughFrame, ["DestructionQueued"] = retired.Helper.IsDestructionQueued,
                ["Released"] = retired.Helper.IsReleased }).ToArray();
    }
}
