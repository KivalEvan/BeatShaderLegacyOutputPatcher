using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal interface IRetainedStockCameraView
    {
        Camera Camera { get; }
        long Generation { get; }
        bool IsHeld { get; }
        bool IsInCameraScope { get; }
        bool HasOpaque { get; }
        bool HasTransparent { get; }
        bool RequiresDepth { get; }
        bool RequiresOpaqueSceneColor { get; }
        bool RequiresOpaqueTextureOnlyReflection { get; }
        bool RequiresStereoSelection(bool transparent);
        int OwnedGameLayers(bool transparent);
        PreviewMonoBindings[] Captures { get; }
        GraphicsBuffer[] CaptureBuffers { get; }
        RetainedStockCurrentSlot[] CurrentSlots { get; }
        void ObserveCurrentReflection(PinnedStockCaptureReflectionProducer.Observation observation, bool transparent);
        void RecordCurrentInputs(UniversalCameraData camera, UniversalLightData lights, UniversalShadowData shadows, bool transparent);
        void UploadCurrentInputs(CommandBuffer command, UniversalCameraData camera, bool flipped, bool transparent);
        void ValidateCurrentRaster(UniversalCameraData camera, bool flipped, bool transparent);
        void ValidateFrame(UniversalCameraData camera, UniversalLightData lights, bool inputsOnly, bool transparent);
        void Hold(Exception failure);
        void Submitted(bool transparent, bool includedOwned);
    }

    // The source/view owner supplies helpers and pre-cull demand receipts. This
    // pass owner keeps the native stock interval and its per-view camera alias banks.
    internal sealed class RetainedStockCameraPasses : IShaderCameraPasses
    {
        private IRetainedStockCameraView owner;
        private UniversalRenderer renderer;
        private PreviewNativeStockTagHandoff tags;
        private PreviewNativeStockCapturePartition opaquePartition, transparentPartition;
        private bool captureTagReserved;
        private readonly CameraBindings bindings = new CameraBindings();
        private readonly RetainedStockCaptureResources captureResources = new RetainedStockCaptureResources();
        private RuntimeBufferPlan[] plans = Array.Empty<RuntimeBufferPlan>();
        private GraphicsBuffer[] buffers = Array.Empty<GraphicsBuffer>();
        private readonly PinnedRetainedStockScheduling scheduling = new PinnedRetainedStockScheduling();
        private InputPass opaqueInput, transparentInput;
        private SubmissionPass opaqueSubmission, transparentSubmission;
        private Phase opaqueFrame, transparentFrame;
        private readonly List<Phase> pendingGpuPhases = new List<Phase>();
        private readonly Stack<Phase> reusablePhases = new Stack<Phase>();
        private const int MaxReusablePhases = 8;
        private readonly Func<int, bool> hasPendingGpuWork;
        private bool retiring, released, queueReady, opaqueSceneColorRequested, depthRequested;
        private int lastReferencedFrame = -1, combinedSubmissions, ordinaryFallbacks, issuedRetirementFences, passedRetirementFences;
        internal const string SupplementalOrderingReason = "Owned color outside the stock game-layer domain is submitted separately after in-domain color; cross-domain sorting is approximate.";
        private int supplementalSubmissions, lastOpaqueSupplementalGameLayers, lastTransparentSupplementalGameLayers;
        private string lastError;
        private UrpCameraDepthFrame lastSampledDepth;
        private int lastSampledDepthTextureId;
        internal IEnumerable<string> AllocatedGlobalWriteNames => bindings.AllocatedGlobalWriteNames;
        internal Camera TargetCamera => owner?.Camera;
        internal int LastReferencedFrame => lastReferencedFrame;
        internal bool HasOpenNativeLease => tags?.IsApplied == true || opaquePartition?.HasOpenCameraScope == true
            || transparentPartition?.HasOpenCameraScope == true;
        internal bool HasOutstandingOwnership => !released && (owner != null || tags != null || bindings.Count != 0);

        private readonly Func<PreviewNativeStockTagHandoff> getStockBaseline;
        private bool SupplementOnly => getStockBaseline != null;
        private void ReleaseTransparentPartition()
        {
            if (SupplementOnly) transparentPartition?.ReleaseSupplementOnlyProjection();
            else transparentPartition?.Dispose();
            transparentPartition = null;
        }

        internal RetainedStockCameraPasses(Func<PreviewNativeStockTagHandoff> getStockBaseline = null)
        {
            this.getStockBaseline = getStockBaseline;
            hasPendingGpuWork = HasPendingGpuWorkThroughFrame;
        }

        internal void Bind(IRetainedStockCameraView view, UniversalRenderer actual, IReadOnlyList<RuntimeBufferPlan> exactPlans)
        {
            if (owner != null || retiring || released) throw new InvalidOperationException("Bind a fresh retained stock feature once.");
            if (view == null || !view.Camera || actual == null || view.IsInCameraScope) throw new ArgumentException("Bind an idle actual camera view.");
            CompatibilityRuntime.ValidateEnvironment(); PinnedUrpContract.ValidateRenderer(actual, false, true);
            if (!SystemInfo.supportsGraphicsFence)
                throw new NotSupportedException("Retained stock requires native CPU-observable GraphicsFence support before owning queued resources.");
            PinnedCurrentTransparentStockExecution.RequireAvailable(); PinnedRetainedStockDispatch.RequireAvailable();
            owner = view; renderer = actual; Create(); RefreshPlans(exactPlans);
        }

        // Called only by the creating owner outside all managed camera scopes.
        // Old banks remain owned until retirement even if a later root needs fewer.
        internal void RefreshPlans(IReadOnlyList<RuntimeBufferPlan> exactPlans)
        {
            if (owner == null || owner.IsInCameraScope || retiring || released || HasOpenNativeLease)
                throw new InvalidOperationException("Retained stock inputs change only outside camera and native lease scopes.");
            if (exactPlans == null) throw new ArgumentNullException(nameof(exactPlans));
            if (SupplementOnly && (owner.HasOpaque || owner.Captures.Length != 0 || owner.CurrentSlots.Length != 0))
                throw new NotSupportedException("An exclusive particle companion cannot claim the parent camera's opaque, scene color, or current-forward slots.");
            // Every accepted alias has one exact supported schema, so successful
            // validation of all occurrences also rejects same-name layout conflicts.
            plans = bindings.PrepareRetained(exactPlans.Distinct().ToArray(), owner.CurrentSlots);
            buffers = bindings.SnapshotBuffers().Concat(owner.CaptureBuffers).Concat(owner.CurrentSlots.SelectMany(slot => slot.Buffers)).Distinct().ToArray();
            depthRequested = owner.RequiresDepth;
            transparentInput.ConfigureInputs(owner.Captures.Length != 0, depthRequested);
            opaqueSceneColorRequested = false;
            bool requiresCaptureTag = owner.Captures.Length != 0;
            var baseline = getStockBaseline?.Invoke();
            if (tags == null || captureTagReserved != requiresCaptureTag || !ReferenceEquals(tags.StockBaseline, baseline))
            {
                // Refresh runs outside every camera/native CPU scope. These owners
                // contain list/filter metadata; GPU resources keep their fence frontier.
                opaquePartition?.Dispose(); opaquePartition = null;
                ReleaseTransparentPartition();
                tags?.Dispose(); tags = null;
                tags = PreviewNativeStockTagHandoff.ForRetainedColor(renderer, requiresCaptureTag, baseline);
                captureTagReserved = requiresCaptureTag;
            }
            bool createOpaque = owner.HasOpaque && opaquePartition == null;
            bool createTransparent = owner.HasTransparent && transparentPartition == null;
            if (createOpaque || createTransparent)
            {
                // Only partition construction consumes the temporary private tag list.
                tags.Apply();
                try
                {
                    if (createOpaque)
                        opaquePartition = PreviewNativeStockCapturePartition.CreateWholeRetainedColor(tags, true, ObserveOpaqueReflection);
                    if (createTransparent)
                        transparentPartition = PreviewNativeStockCapturePartition.CreateWholeRetainedColor(tags, false, ObserveCaptureReflection);
                }
                finally { tags.Unapply(); }
            }
            if (opaquePartition == null && transparentPartition == null) tags.Validate();
            opaquePartition?.RequireReflectionProducer(owner.RequiresOpaqueTextureOnlyReflection || owner.CurrentSlots.Any(slot => slot.RequiresReflectionInputs
                && slot.Publication.Copy.renderQueue <= RenderQueueRange.opaque.upperBound));
            transparentPartition?.RequireReflectionProducer(owner.CurrentSlots.Any(slot => slot.RequiresReflectionInputs
                && slot.Publication.Copy.renderQueue > RenderQueueRange.opaque.upperBound)
                || owner.Captures.Any(binding => binding.Contract.PreparedNamedCaptureReflection != null));
        }

        private void Create()
        {
            opaqueInput = new InputPass(this, false); transparentInput = new InputPass(this, true);
            opaqueSubmission = new SubmissionPass(this, false); transparentSubmission = new SubmissionPass(this, true);
        }
        private void ObserveOpaqueReflection(PinnedStockCaptureReflectionProducer.Observation observation)
            => owner.ObserveCurrentReflection(observation, false);
        private void ObserveCaptureReflection(PinnedStockCaptureReflectionProducer.Observation observation)
        {
            owner.ObserveCurrentReflection(observation, true);
            foreach (var binding in owner.Captures) binding.Contract.PreparedNamedCaptureReflection?.ObserveProducer(observation);
        }

        public ShaderCameraPassOrder Order => ShaderCameraPassOrder.RetainedStock;
        public void PreCull(ScriptableRenderer actual, in CameraData data) { }
        public void Enqueue(ScriptableRenderer actual, ref RenderingData data)
        {
            queueReady = false;
            if (owner == null || retiring || released || data.cameraData.camera != owner.Camera || owner.IsHeld) return;
            opaqueFrame = transparentFrame = null;
            try
            {
                CollectPassedGpuPhases();
                captureResources.Collect(hasPendingGpuWork);
                if (owner.IsHeld) return;
                int frame = Time.frameCount;
                foreach (var phase in pendingGpuPhases)
                    if (phase.Frame < frame && (!phase.SubmissionReached || !phase.FenceIssued))
                        throw new NotSupportedException("An earlier retained stock phase has no executed native retirement fence; its resources remain held.");
                if (!ReferenceEquals(actual, renderer) || !owner.IsInCameraScope)
                    throw new NotSupportedException("Retained stock has no current pre-cull camera/renderer scope.");
                bool requiresOpaqueSceneColor = owner.RequiresOpaqueSceneColor;
                if (requiresOpaqueSceneColor && (SupplementOnly || !owner.HasTransparent))
                    throw new NotSupportedException("Retained stock opaque color requires the complete transparent stock owner.");
                if (opaqueSceneColorRequested != requiresOpaqueSceneColor || depthRequested != owner.RequiresDepth)
                {
                    opaqueSceneColorRequested = requiresOpaqueSceneColor;
                    depthRequested = owner.RequiresDepth;
                    transparentInput.ConfigureInputs(requiresOpaqueSceneColor || owner.Captures.Length != 0, depthRequested);
                }
                if (owner.HasOpaque) { actual.EnqueuePass(opaqueInput); actual.EnqueuePass(opaqueSubmission); }
                if (owner.HasTransparent) { actual.EnqueuePass(transparentInput); actual.EnqueuePass(transparentSubmission); }
                queueReady = true;
            }
            catch (Exception failure) { Hold(failure); }
        }

        public void CaptureQueue(ScriptableRenderer actual, LegacyCameraSetRendererFeature dispatcher)
        {
            if (!queueReady) return;
            try
            {
                scheduling.Capture(renderer, dispatcher, owner.Generation, owner.HasOpaque ? opaqueSubmission : null,
                    owner.HasTransparent ? transparentSubmission : null);
            }
            catch (Exception failure) { queueReady = false; Hold(failure); }
        }

        internal void CloseCamera()
        {
            opaquePartition?.CloseCamera(); transparentPartition?.CloseCamera();
            if (tags?.IsApplied == true) tags.Unapply();
            queueReady = false;
        }

        // The view calls this after every private helper/Material user has been
        // destroyed and while retaining the source bundle through deferred cleanup.
        internal bool TryRelease()
        {
            if (released) return true;
            retiring = true;
            if (owner?.IsInCameraScope == true || Time.frameCount <= lastReferencedFrame) return false;
            CloseCamera();
            if (HasPendingGpuWorkThroughFrame(int.MaxValue)) return false;
            captureResources.Collect(hasPendingGpuWork, close: true);
            if (!captureResources.IsReleased) return false;
            opaquePartition?.Dispose(); opaquePartition = null;
            ReleaseTransparentPartition();
            tags?.Dispose(); tags = null;
            bindings.Dispose(); buffers = Array.Empty<GraphicsBuffer>(); plans = Array.Empty<RuntimeBufferPlan>();
            opaqueFrame = transparentFrame = null;
            reusablePhases.Clear();
            lastSampledDepth = default;
            owner = null; renderer = null; released = true; return true;
        }

        // Root helpers, Materials and their source bundle must remain alive until
        // every phase referencing that removal boundary has reached the GPU fence.
        internal bool HasPendingGpuWorkThroughFrame(int throughFrame)
        {
            CollectPassedGpuPhases();
            foreach (var phase in pendingGpuPhases)
                if (phase.Frame <= throughFrame) return true;
            return false;
        }

        private void CollectPassedGpuPhases()
        {
            int frame = Time.frameCount;
            for (int index = pendingGpuPhases.Count - 1; index >= 0; index--)
            {
                var phase = pendingGpuPhases[index];
                if (!phase.SubmissionReached || !phase.FenceIssued || phase.FenceFault) continue;
                try
                {
                    if (!phase.Fence.passed) continue;
                    pendingGpuPhases.RemoveAt(index);
                    passedRetirementFences++;
                    // Pass data can still reference the phase during its recording frame.
                    if (phase.Frame < frame && reusablePhases.Count < MaxReusablePhases)
                    {
                        phase.Clear();
                        reusablePhases.Push(phase);
                    }
                }
                catch (Exception failure) { phase.FenceFault = true; Hold(failure); }
            }
        }

        private PreviewNativeStockCapturePartition Partition(bool transparent) => transparent ? transparentPartition : opaquePartition;
        private Phase Frame(bool transparent) => transparent ? transparentFrame : opaqueFrame;
        internal bool HasSupplementalGameLayers(int ownedGameLayers, bool transparent)
            => owner?.Camera && Partition(transparent) is PreviewNativeStockCapturePartition partition
                && (ownedGameLayers & owner.Camera.cullingMask & ~partition.OriginalFilter.layerMask) != 0;
        private void Hold(Exception failure) { lastError = failure.ToString(); owner?.Hold(failure); }

        private void RequireCamera(UniversalCameraData camera)
        {
            if (owner == null || retiring || released || !owner.IsInCameraScope || !owner.Camera || camera.camera != owner.Camera
                || !ReferenceEquals(camera.renderer, renderer) || camera.renderType != CameraRenderType.Base
                || !camera.isDefaultViewport || owner.Camera.allowDynamicResolution || !SystemInfo.supportsGraphicsFence
                || camera.cameraTargetDescriptor.width <= 0 || camera.cameraTargetDescriptor.height <= 0
                || camera.cameraTargetDescriptor.useDynamicScaleExplicit
                || camera.cameraTargetDescriptor.useDynamicScale
                    && (ScalableBufferManager.widthScaleFactor != 1 || ScalableBufferManager.heightScaleFactor != 1))
                throw new NotSupportedException("Retained stock requires its exact active full-viewport Base camera scope. "
                    + $"Scope={owner?.IsInCameraScope}; retiring={retiring}; released={released}; camera={camera.camera?.GetInstanceID()}/{owner?.Camera?.GetInstanceID()}; "
                    + $"rendererMatches={ReferenceEquals(camera.renderer, renderer)}; type={camera.renderType}; defaultViewport={camera.isDefaultViewport}; "
                    + $"allowDynamicResolution={owner?.Camera?.allowDynamicResolution}; graphicsFence={SystemInfo.supportsGraphicsFence}; "
                    + $"target={camera.cameraTargetDescriptor.width}x{camera.cameraTargetDescriptor.height}; dynamic={camera.cameraTargetDescriptor.useDynamicScale}; "
                    + $"explicitDynamic={camera.cameraTargetDescriptor.useDynamicScaleExplicit}; "
                    + $"hardwareScale={ScalableBufferManager.widthScaleFactor},{ScalableBufferManager.heightScaleFactor}.");
            PinnedUrpContract.ValidateRenderer(renderer, true, true);
            if (camera.xr.enabled)
            {
                if (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2 || camera.xr.supportsFoveatedRendering
                    || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2DArray || camera.cameraTargetDescriptor.volumeDepth != 2)
                    throw new NotSupportedException("Retained stock requires the native two-eye non-foveated SPI array path.");
            }
            else if (camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2D || camera.cameraTargetDescriptor.volumeDepth != 1)
                throw new NotSupportedException("Retained stock mono requires its ordinary native 2D target.");
        }

        internal IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object> {
            ["LastReferencedFrame"] = lastReferencedFrame, ["CombinedNativeSubmissions"] = combinedSubmissions,
            ["OrdinaryFallbackSubmissions"] = ordinaryFallbacks, ["LastError"] = lastError,
            ["SupplementalOwnedNativeSubmissions"] = supplementalSubmissions,
            ["LastOpaqueSupplementalGameLayers"] = lastOpaqueSupplementalGameLayers,
            ["LastTransparentSupplementalGameLayers"] = lastTransparentSupplementalGameLayers,
            ["SupplementalOwnedOrdering"] = lastOpaqueSupplementalGameLayers != 0 || lastTransparentSupplementalGameLayers != 0
                ? SupplementalOrderingReason : null,
            ["NativeLeaseOpen"] = HasOpenNativeLease, ["Retiring"] = retiring, ["Released"] = released,
            ["IssuedRetirementFences"] = issuedRetirementFences, ["PassedRetirementFences"] = passedRetirementFences,
            ["PendingGpuPhases"] = pendingGpuPhases.Select(phase => new Dictionary<string, object> {
                ["Frame"] = phase.Frame, ["Generation"] = phase.Generation, ["SubmissionReached"] = phase.SubmissionReached,
                ["FenceIssued"] = phase.FenceIssued, ["FenceFault"] = phase.FenceFault }).ToArray(),
            ["GpuRetirement"] = "Every recorded phase requires executed CPUSynchronisation/AllGPUOperations fence.passed before dependent destruction",
            ["CameraAliases"] = bindings.GetDiagnostics(),
            ["PreparedCaptureResources"] = captureResources.Diagnostics(),
            ["RequiresCameraDepth"] = owner?.RequiresDepth,
            ["SampledCameraDepth"] = lastSampledDepth.IsValid ? lastSampledDepth.Diagnostics() : null,
            ["SampledCameraDepthTextureId"] = lastSampledDepthTextureId,
            ["CurrentMaterialSlots"] = owner?.CurrentSlots.Select(slot => slot.Inputs.Diagnostics()).ToArray(),
            ["PreparedCaptures"] = owner?.Captures.Select(binding => binding.Diagnostics()).ToArray(),
            ["GpuProgramSelectionOrPixelsProven"] = false,
            ["NativeCommand"] = "Pinned DrawObjectsPass callback and RendererList; native full arrays/sorting retained" };

        private sealed class Phase
        {
            internal int Frame;
            internal long Generation;
            internal UniversalCameraData Camera;
            internal UniversalLightData Lights;
            internal UniversalShadowData Shadows;
            internal bool Transparent;
            internal TextureHandle Color, Depth, SampledOpaqueColor;
            internal UrpSceneColorFrame SceneColor;
            internal BufferHandle[] Buffers = Array.Empty<BufferHandle>();
            // A pooled phase can alternate between opaque and transparent submissions.
            // Only the transparent one may expose its capture storage to the graph.
            internal RetainedStockCaptureResources.Frame[] CaptureStorage = Array.Empty<RetainedStockCaptureResources.Frame>();
            internal RetainedStockCaptureResources.Frame[] Capture
                => Transparent ? CaptureStorage : Array.Empty<RetainedStockCaptureResources.Frame>();
            internal UrpCameraDepthFrame SampledDepth;
            internal bool Open, Held, InputsReady, SubmissionReached, FenceIssued, FenceFault;
            internal GraphicsFence Fence;
            internal void Clear()
            {
                Camera = null;
                Lights = null;
                Shadows = null;
                if (Transparent) foreach (var image in CaptureStorage) image.Clear();
                Color = Depth = SampledOpaqueColor = default;
                SceneColor = null;
                SampledDepth = default;
                Open = Held = InputsReady = SubmissionReached = FenceIssued = FenceFault = false;
                Fence = default;
            }

            internal void Validate(RetainedStockCameraPasses feature)
            {
                feature.RequireCamera(Camera);
                if (Frame != Time.frameCount || Generation != feature.owner.Generation || !Open)
                    throw new NotSupportedException("Retained stock lost its exact live phase/camera/generation receipt.");
            }
        }

        private sealed class InputPass : ScriptableRenderPass
        {
            private readonly RetainedStockCameraPasses feature;
            private readonly bool transparent;
            private sealed class Data { internal RetainedStockCameraPasses Feature; internal Phase Phase; }
            internal InputPass(RetainedStockCameraPasses feature, bool transparent)
            { this.feature = feature; this.transparent = transparent;
                renderPassEvent = transparent ? PinnedRetainedStockScheduling.TransparentInput : PinnedRetainedStockScheduling.OpaqueInput; }
            internal void ConfigureInputs(bool color, bool depth)
                => ConfigureInput((color ? ScriptableRenderPassInput.Color : ScriptableRenderPassInput.None)
                    | (depth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None));
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (!feature.queueReady || feature.owner == null || feature.owner.IsHeld) return;
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); feature.RequireCamera(camera);
                    feature.scheduling.Validate(feature.owner.Generation, transparent, this,
                        transparent ? feature.transparentSubmission : feature.opaqueSubmission);
                    if (transparent && !feature.tags.ValidateActiveTransparentConsumer())
                        throw new NotSupportedException("The actual native renderer has no active transparent stock consumer.");
                    var partition = feature.Partition(transparent);
                    if (partition == null) throw new NotSupportedException("The retained color phase has no cold native owner.");
                    if (feature.SupplementOnly)
                        partition.ValidateSupplementOnlyProjection(frameData.Get<UniversalRenderingData>(), camera, feature.owner.OwnedGameLayers(transparent));
                    else partition.ValidateWholeRetainedFrame(frameData.Get<UniversalRenderingData>(), camera);
                    var resources = frameData.Get<UniversalResourceData>();
                    if (!resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid())
                        throw new NotSupportedException("The actual retained stock color/depth attachments are unavailable.");
                    var lights = frameData.Get<UniversalLightData>();
                    feature.owner.ValidateFrame(camera, lights, inputsOnly: true, transparent: transparent);
                    if (feature.owner.IsHeld) return;
                    var shadows = frameData.Get<UniversalShadowData>();
                    feature.owner.RecordCurrentInputs(camera, lights, shadows, transparent);
                    var sceneColor = transparent && feature.opaqueSceneColorRequested ? frameData.GetOrCreate<UrpSceneColorFrame>() : null;
                    var sampledOpaqueColor = sceneColor?.ReadForRetainedStock(graph, camera, resources) ?? default;
                    var phase = feature.reusablePhases.Count == 0 ? new Phase() : feature.reusablePhases.Pop();
                    if (transparent)
                        phase.CaptureStorage = feature.captureResources.Prepare(graph, frameData, camera,
                            resources.activeColorTexture, feature.owner.Captures, feature.owner, phase.CaptureStorage);
                    var sampledDepth = transparent && feature.owner.RequiresDepth
                        ? UrpCameraDepthFrame.Read(graph, camera, resources, feature.owner.Generation, projected: true)
                        : default(UrpCameraDepthFrame);
                    var buffers = feature.buffers;
                    if (phase.Buffers.Length != buffers.Length)
                        phase.Buffers = buffers.Length == 0 ? Array.Empty<BufferHandle>() : new BufferHandle[buffers.Length];
                    for (int index = 0; index < buffers.Length; index++)
                        phase.Buffers[index] = graph.ImportBuffer(buffers[index]);
                    phase.Frame = Time.frameCount;
                    phase.Generation = feature.owner.Generation;
                    phase.Camera = camera;
                    phase.Lights = lights;
                    phase.Shadows = shadows;
                    phase.Transparent = transparent;
                    phase.Color = resources.activeColorTexture;
                    phase.Depth = resources.activeDepthTexture;
                    phase.SceneColor = sceneColor;
                    phase.SampledOpaqueColor = sampledOpaqueColor;
                    phase.SampledDepth = sampledDepth;
                    // Private tags are used only while constructing our combined
                    // query. The original native list never sees a helper tag.
                    // An excluded-layer companion does not replace any native stock
                    // pass. The parent's capture pass keeps its unchanged filter.
                    if (!feature.SupplementOnly) partition.OpenCamera();
                    phase.Open = true;
                    if (transparent) feature.transparentFrame = phase; else feature.opaqueFrame = phase;
                    feature.lastReferencedFrame = Time.frameCount;
                    feature.pendingGpuPhases.Add(phase);
                    feature.captureResources.RecordCopy(graph, phase.Capture);
                    using (var builder = graph.AddUnsafePass<Data>(transparent ? "Retained stock: transparent camera inputs" : "Retained stock: opaque camera inputs", out var data))
                    {
                        data.Feature = feature; data.Phase = phase;
                        builder.UseTexture(phase.Color, AccessFlags.Read);
                        foreach (var image in phase.Capture) builder.UseTexture(image.Texture, AccessFlags.Read);
                        if (phase.SampledDepth.IsValid)
                        {
                            builder.UseTexture(phase.SampledDepth.Texture, AccessFlags.Read);
                            builder.SetGlobalTextureAfterPass(phase.SampledDepth.Texture, UrpCameraDepthFrame.TextureId);
                        }
                        foreach (var buffer in phase.Buffers) builder.UseBuffer(buffer, AccessFlags.Write);
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        {
                            try
                            {
                                d.Phase.Validate(d.Feature);
                                if (d.Feature.owner.IsHeld) { d.Phase.Held = true; return; }
                                d.Feature.owner.ValidateFrame(d.Phase.Camera, d.Phase.Lights, inputsOnly: true, transparent: d.Phase.Transparent);
                                if (d.Feature.owner.IsHeld) { d.Phase.Held = true; return; }
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Phase.Color) == TextureUVOrigin.BottomLeft;
                                if (d.Phase.SampledDepth.IsValid)
                                {
                                    d.Phase.SampledDepth.ValidateExecution(d.Phase.Camera, d.Phase.Generation,
                                        context.GetTextureUVOrigin(in d.Phase.SampledDepth.Texture), context.GetTextureUVOrigin(in d.Phase.Color));
                                    d.Feature.lastSampledDepthTextureId = d.Phase.SampledDepth.Bind(
                                        CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), d.Phase.Camera, d.Phase.Generation);
                                    d.Feature.lastSampledDepth = d.Phase.SampledDepth;
                                }
                                d.Feature.bindings.Bind(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), d.Phase.Camera, flipped, d.Feature.plans, d.Phase.Lights);
                                d.Feature.owner.UploadCurrentInputs(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), d.Phase.Camera, flipped, d.Phase.Transparent);
                                foreach (var image in d.Phase.Capture)
                                    image.Upload(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), flipped, d.Phase.Lights);
                                d.Phase.InputsReady = true;
                            }
                            catch (Exception failure) { d.Phase.Held = true; d.Feature.Hold(failure); }
                        });
                    }
                }
                catch (Exception failure)
                {
                    // Before the native list is recorded, restore the ordinary
                    // filter synchronously. No owned copy has a stock-default tag.
                    feature.Hold(failure);
                    feature.Partition(transparent)?.CloseCamera();
                    if (feature.tags?.IsApplied == true && feature.opaquePartition?.HasOpenCameraScope != true
                        && feature.transparentPartition?.HasOpenCameraScope != true) feature.tags.Unapply();
                    if (transparent) feature.transparentFrame = null; else feature.opaqueFrame = null;
                }
            }
        }

        private sealed class SubmissionPass : ScriptableRenderPass
        {
            private readonly RetainedStockCameraPasses feature;
            private readonly bool transparent;
            private sealed class Data
            {
                internal RetainedStockCameraPasses Feature;
                internal Phase Phase;
                internal bool Transparent;
                internal PreviewNativeStockCapturePartition.WholeTransparentLists Lists;
            }
            internal SubmissionPass(RetainedStockCameraPasses feature, bool transparent)
            { this.feature = feature; this.transparent = transparent;
                renderPassEvent = transparent ? RenderPassEvent.AfterRenderingTransparents : RenderPassEvent.AfterRenderingOpaques; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var phase = feature.Frame(transparent); if (phase == null || !phase.Open) return;
                var resources = frameData.Get<UniversalResourceData>();
                try
                {
                    phase.Validate(feature);
                    feature.scheduling.Validate(feature.owner.Generation, transparent,
                        transparent ? feature.transparentInput : feature.opaqueInput, this);
                    if (phase.SampledDepth.IsValid) phase.SampledDepth.ValidateResources(resources);
                    else if (!phase.Color.Equals(resources.activeColorTexture) || !phase.Depth.Equals(resources.activeDepthTexture))
                        throw new NotSupportedException("A target change interposed across the retained stock interval.");
                    phase.SceneColor?.ValidatePublication(graph, resources);
                }
                catch (Exception failure) { phase.Held = true; feature.Hold(failure); }
                var partition = feature.Partition(transparent);
                bool eligible = !phase.Held && !feature.owner.IsHeld;
                var lists = default(PreviewNativeStockCapturePartition.WholeTransparentLists);
                if (!feature.SupplementOnly)
                    lists = partition.PrepareWholeRetainedColor(graph, frameData, eligible, feature.owner.OwnedGameLayers(transparent));
                else if (eligible)
                    try { lists = partition.PrepareSupplementOnlyRetainedColor(graph, frameData, feature.owner.OwnedGameLayers(transparent)); }
                    catch (Exception failure) { lists.CurrentFailure = failure; }
                if (transparent) feature.lastTransparentSupplementalGameLayers = lists.SupplementalGameLayers;
                else feature.lastOpaqueSupplementalGameLayers = lists.SupplementalGameLayers;
                if (!lists.HasCurrent) { phase.Held = true; if (lists.CurrentFailure != null) feature.Hold(lists.CurrentFailure); }
                if (!feature.SupplementOnly)
                {
                    PinnedCurrentTransparentStockExecution.Configure(lists.OrdinaryData, resources, phase.Camera);
                    PinnedCurrentTransparentStockExecution.Configure(lists.CombinedData, resources, phase.Camera);
                }
                if (lists.HasSupplemental) PinnedCurrentTransparentStockExecution.Configure(lists.SupplementalData, resources, phase.Camera);
                using (var builder = graph.AddRasterRenderPass<Data>(transparent ? "Retained stock: conditional native transparents" : "Retained stock: conditional native opaques", out var data))
                {
                    data.Feature = feature; data.Phase = phase; data.Transparent = transparent; data.Lists = lists;
                    PinnedCurrentTransparentStockExecution.UseResources(builder, resources);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                    foreach (var buffer in phase.Buffers) builder.UseBuffer(buffer, AccessFlags.Read);
                    foreach (var image in phase.Capture) builder.UseTexture(image.Texture, AccessFlags.Read);
                    // URP publishes the native binding. Keep its exact image live for this draw.
                    if (eligible && phase.SceneColor != null) builder.UseTexture(phase.SampledOpaqueColor, AccessFlags.Read);
                    if (phase.SampledDepth.IsValid) builder.UseTexture(phase.SampledDepth.Texture, AccessFlags.Read);
                    if (!feature.SupplementOnly)
                    {
                        builder.UseRendererList(lists.Ordinary); builder.UseRendererList(lists.Errors);
                        if (lists.HasCurrent) builder.UseRendererList(lists.Combined);
                    }
                    if (lists.HasSupplemental)
                    { builder.UseRendererList(lists.Supplemental); builder.UseRendererList(lists.SupplementalErrors); }
                    builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                    if (phase.Camera.xr.enabled) builder.SetExtendedFeatureFlags(ExtendedFeatureFlags.MultiviewRenderRegionsCompatible);
                    builder.SetRenderFunc(static (Data d, RasterGraphContext context) =>
                    {
                        d.Phase.SubmissionReached = true;
                        bool includeOwned = d.Lists.HasCurrent && d.Phase.InputsReady && !d.Phase.Held && !d.Feature.owner.IsHeld;
                        bool stereoBaselineOwned = false, stereoBaseline = false;
                        try
                        {
                            try
                            {
                                d.Phase.Validate(d.Feature);
                                d.Feature.owner.ValidateFrame(d.Phase.Camera, d.Phase.Lights, inputsOnly: false, transparent: d.Transparent);
                                foreach (var image in d.Phase.Capture) image.Validate();
                                includeOwned &= !d.Feature.owner.IsHeld;
                                if (includeOwned)
                                {
                                    var colorOrigin = context.GetTextureUVOrigin(in d.Phase.Color);
                                    d.Feature.owner.ValidateCurrentRaster(d.Phase.Camera,
                                        SystemInfo.graphicsUVStartsAtTop && colorOrigin == TextureUVOrigin.BottomLeft, d.Transparent);
                                    if (d.Phase.SceneColor != null)
                                    {
                                        d.Phase.SceneColor.Validate(d.Phase.Camera);
                                        d.Phase.SceneColor.ValidateOrientation(context.GetTextureUVOrigin(in d.Phase.SampledOpaqueColor), colorOrigin);
                                    }
                                    if (d.Phase.SampledDepth.IsValid)
                                    {
                                        d.Phase.SampledDepth.ValidateExecution(d.Phase.Camera, d.Phase.Generation,
                                            context.GetTextureUVOrigin(in d.Phase.SampledDepth.Texture), colorOrigin);
                                        d.Feature.lastSampledDepthTextureId = d.Phase.SampledDepth.Bind(context.cmd, d.Phase.Camera, d.Phase.Generation);
                                    }
                                }
                            }
                            catch (Exception failure) { includeOwned = false; d.Phase.Held = true; d.Feature.Hold(failure); }
                            if (includeOwned) d.Feature.bindings.PrepareRetainedRaster(context.cmd, d.Phase.Camera);
                            if (includeOwned && d.Feature.owner.RequiresStereoSelection(d.Transparent))
                            {
                                stereoBaseline = d.Phase.Camera.xr.enabled; stereoBaselineOwned = true;
                                OwnedShaderSelection.BindRetainedStockStereoRaster(context.cmd, stereoBaseline);
                            }
                            if (!d.Feature.SupplementOnly)
                                PinnedCurrentTransparentStockExecution.Execute(includeOwned ? d.Lists.CombinedData : d.Lists.OrdinaryData, context);
                            if (includeOwned && d.Lists.HasSupplemental)
                            {
                                PinnedCurrentTransparentStockExecution.Execute(d.Lists.SupplementalData, context);
                                d.Feature.supplementalSubmissions++;
                            }
                            d.Feature.lastReferencedFrame = Time.frameCount;
                            if (!d.Feature.SupplementOnly)
                            { if (includeOwned) d.Feature.combinedSubmissions++; else d.Feature.ordinaryFallbacks++; }
                            d.Feature.owner.Submitted(d.Transparent, includeOwned);
                        }
                        finally
                        {
                            if (stereoBaselineOwned) OwnedShaderSelection.BindRetainedStockStereoRaster(context.cmd, stereoBaseline);
                            d.Feature.bindings.Unbind(context.cmd);
                        }
                    });
                }
                // The texture dependency follows the native raster writes, and
                // the global-state barrier keeps the fence after alias cleanup.
                // This pass executes even when the owned branch chose fallback.
                using (var builder = graph.AddUnsafePass<FenceData>("Retained stock: native retirement fence", out var fence))
                {
                    fence.Feature = feature; fence.Phase = phase;
                    builder.UseTexture(resources.activeColorTexture, AccessFlags.Read);
                    foreach (var buffer in phase.Buffers) builder.UseBuffer(buffer, AccessFlags.Read);
                    foreach (var image in phase.Capture) builder.UseTexture(image.Texture, AccessFlags.Read);
                    if (phase.SampledDepth.IsValid) builder.UseTexture(phase.SampledDepth.Texture, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (FenceData data, UnsafeGraphContext context) =>
                    {
                        try
                        {
                            data.Phase.Fence = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd)
                                .CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
                            data.Phase.FenceIssued = true; data.Feature.issuedRetirementFences++;
                        }
                        catch (Exception failure) { data.Phase.FenceFault = true; data.Feature.Hold(failure); }
                    });
                }
            }
            private sealed class FenceData { internal RetainedStockCameraPasses Feature; internal Phase Phase; }
        }
    }
}
