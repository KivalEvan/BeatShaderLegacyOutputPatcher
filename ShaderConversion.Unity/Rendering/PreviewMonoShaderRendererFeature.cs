using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Kept separate from LegacyShaderRendererFeature so production contracts and draw behavior cannot opt in accidentally.
    internal sealed partial class PreviewMonoShaderRendererFeature : ScriptableRendererFeature
    {
        private PreviewMonoShaderRuntime owner;
        private Pass opaque, transparent;
        internal static void ValidateUrpSceneColorEyeViewports(UniversalCameraData camera, int width, int height)
            => Pass.ValidateEyeViewports(camera, width, height);
        private readonly struct AttachmentLayout
        {
            internal readonly TextureDimension Dimension;
            internal readonly bool UseDynamicScale, UseDynamicScaleExplicit;

            internal AttachmentLayout(TextureDimension dimension, bool dynamicScale, bool dynamicScaleExplicit)
            {
                Dimension = dimension;
                UseDynamicScale = dynamicScale;
                UseDynamicScaleExplicit = dynamicScaleExplicit;
            }
        }

        private static AttachmentLayout ReadAttachmentLayout(RenderGraph graph, UniversalCameraData camera,
            TextureHandle attachment, TextureHandle backBuffer)
        {
            if (attachment.Equals(backBuffer))
            {
                // URP's final-target imports expose RenderTargetInfo, not a TextureDesc.
                // Use the output that URP imported. This does not make it a sampleable texture.
                var output = camera.xr.enabled ? camera.xr.renderTargetDesc
                    : camera.targetTexture ? camera.targetTexture.descriptor : camera.cameraTargetDescriptor;
                var dimension = camera.xr.enabled || camera.targetTexture ? output.dimension : TextureDimension.Tex2D;
                return new AttachmentLayout(dimension, output.useDynamicScale, output.useDynamicScaleExplicit);
            }

            var desc = graph.GetTextureDesc(attachment);
            return new AttachmentLayout(desc.dimension, desc.useDynamicScale, desc.useDynamicScaleExplicit);
        }

        private NullableInputs nullableOpaque, nullableTransparent;
        private NullableTransparentSupplement nullableTransparentSupplement;
        // URP resets this camera's context after executing (or aborting) the graph.
        // Repeated recordings within one context must keep separate lists until then.
        private class FrameLists<T> : ContextItem
        {
            private readonly List<List<T>> lists = new List<List<T>>();
            private int used;

            internal List<T> Rent()
            {
                if (used == lists.Count) lists.Add(new List<T>());
                return lists[used++];
            }

            public override void Reset()
            {
                for (int i = 0; i < used; i++) lists[i].Clear();
                used = 0;
            }
        }
        private sealed class DrawLists : FrameLists<PreviewMonoShaderRegistration.Draw>
        {
            // Input and submission passes share each phase's execution IDs.
            private readonly List<Dictionary<PreviewMonoBindings, long>> uploads = new List<Dictionary<PreviewMonoBindings, long>>();
            private int phases;

            internal Dictionary<PreviewMonoBindings, long> RentUploads()
            {
                if (phases == uploads.Count) uploads.Add(new Dictionary<PreviewMonoBindings, long>());
                return uploads[phases++];
            }

            public override void Reset()
            {
                base.Reset();
                for (int i = 0; i < phases; i++) uploads[i].Clear();
                phases = 0;
            }
        }
        private sealed class CaptureFrameData : ContextItem
        {
            internal readonly Dictionary<NativeRoleKey, (TextureHandle Handle, PreviewNativeRoleTexture Resource, bool Conditional)> Targets
                = new Dictionary<NativeRoleKey, (TextureHandle, PreviewNativeRoleTexture, bool)>();
            internal readonly HashSet<NativeRoleKey> Completed = new HashSet<NativeRoleKey>();
            internal NullableCaptureFrame Nullable;
            internal NamedCaptureReflectionPrefix ReflectionPrefix;

            public override void Reset()
            { Targets.Clear(); Completed.Clear(); Nullable = null; ReflectionPrefix = null; }
        }
        internal void Bind(PreviewMonoShaderRuntime runtime) { owner = runtime; }
        internal void Unbind() { owner = null; opaque = null; transparent = null; nullableOpaque = null; nullableTransparent = null; nullableTransparentSupplement = null; nullableCaptureUpper = null; currentStockInputs = null; currentStockSubmission = null; retainedMonoShadowPass = null; nativeRetainedMonoShadowPass = null; nativeRetainedMonoShadowRestore = null; originalOpaqueDepthPass = null; }
        public override void Create()
        {
            owner?.Recreated(); opaque = new Pass(this, false); transparent = new Pass(this, true);
            nullableOpaque = new NullableInputs(this, false); nullableTransparent = new NullableInputs(this, true);
            nullableTransparentSupplement = new NullableTransparentSupplement(this);
            nullableCaptureUpper = new NullableCaptureUpper(this);
            currentStockInputs = new CurrentStockInputs(this); currentStockSubmission = new CurrentStockSubmission(this);
            retainedMonoShadowPass = new RetainedMonoShadowPass(this);
            nativeRetainedMonoShadowPass = new NativeRetainedMonoShadowPass(this);
            nativeRetainedMonoShadowRestore = new NativeRetainedMonoShadowRestore();
            originalOpaqueDepthPass = new OriginalOpaqueDepthPass(this);
        }
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var runtime = owner;
            if (runtime == null || !runtime.Active(renderingData.cameraData.camera)) return;
            runtime.EnterCallback();
            try
            {
                if (!runtime.Authorize(renderingData.cameraData.camera, renderer, runtime.Generation)) return;
                if (runtime.HasRetainedMonoShadows)
                {
                    renderer.EnqueuePass(nativeRetainedMonoShadowPass); renderer.EnqueuePass(nativeRetainedMonoShadowRestore);
                    renderer.EnqueuePass(retainedMonoShadowPass);
                }
                if (runtime.HasOriginalOpaqueDepth) renderer.EnqueuePass(originalOpaqueDepthPass);
                opaque.requiresIntermediateTexture = transparent.requiresIntermediateTexture = runtime.HasCameraCaptures;
                var inputs = runtime.RequiresCurrentSpsDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None;
                if (runtime.UsesUrpSceneColor && runtime.HasCameraCaptures || runtime.HasNativeUrpSceneColor) inputs |= ScriptableRenderPassInput.Color;
                opaque.ConfigureInput(inputs); transparent.ConfigureInput(inputs);
                // URP records its opaque copy after the AfterRenderingSkybox event range.
                // Both consumers must run in the following range, in opaque/transparent order.
                opaque.renderPassEvent = runtime.UsesUrpSceneColor ? RenderPassEvent.BeforeRenderingTransparents : Pass.OpaqueEvent;
                transparent.renderPassEvent = runtime.UsesUrpSceneColor || runtime.HasPreparedMonoCaptures
                    ? (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents + 1)
                    : (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 1);
                if (runtime.HasNullableStockOwners)
                {
                    nullableTransparent.renderPassEvent = runtime.HasNativeUrpSceneColor ? RenderPassEvent.BeforeRenderingTransparents
                        : (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 2);
                    nullableTransparent.ConfigureInput(runtime.HasNativeUrpSceneColor ? ScriptableRenderPassInput.Color : ScriptableRenderPassInput.None);
                    renderer.EnqueuePass(nullableOpaque); renderer.EnqueuePass(nullableTransparent);
                    if (runtime.NullableTransparentSupplement != null && runtime.HasNativeUrpSceneColor)
                        renderer.EnqueuePass(nullableTransparentSupplement);
                }
                renderer.EnqueuePass(opaque); renderer.EnqueuePass(transparent);
                if (runtime.HasCurrentTransparentStock) { renderer.EnqueuePass(currentStockInputs); renderer.EnqueuePass(currentStockSubmission); }
                if (runtime.HasNullableStockCaptures)
                {
                    nullableCaptureUpper.renderPassEvent = runtime.NullableStockCapturePartition.ContinuationEvent;
                    renderer.EnqueuePass(nullableCaptureUpper);
                }
                if (runtime.HasCurrentTransparentStock) runtime.CaptureCurrentStockQueueBeforeNativeInputs(currentStockInputs, currentStockSubmission);
            }
            catch (Exception error) { runtime.Failed(error); }
            finally { runtime.ExitCallback(); }
        }
        private static string RendererPath(Transform transform)
        {
            var path = transform.name + "[" + transform.GetSiblingIndex() + "]";
            while (transform.parent)
            {
                transform = transform.parent;
                path = transform.name + "[" + transform.GetSiblingIndex() + "]/" + path;
            }
            return path;
        }
        private sealed class NullableInputs : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private readonly bool transparent;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Owner;
                internal UniversalCameraData Camera;
                internal TextureHandle Color;
                internal List<PreviewMonoShaderRegistration.Draw> Draws;
                internal Vector4 LightColor, LightPosition;
                internal int Width, Height;
                internal long Generation;
                internal NullableCaptureFrame Capture;
                internal NativeUrpCaptureFrame UrpCapture;
            }
            internal NullableInputs(PreviewMonoShaderRendererFeature feature, bool transparent)
            {
                this.feature = feature; this.transparent = transparent;
                renderPassEvent = (RenderPassEvent)((int)(transparent ? RenderPassEvent.BeforeRenderingTransparents : RenderPassEvent.BeforeRenderingOpaques) - 2);
            }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); long generation = runtime.Generation;
                    if (!runtime.Authorize(camera.camera, camera.renderer, generation))
                    {
                        if (runtime.HasNullableStockCaptures) throw new NotSupportedException("Native nullable capture inputs lost their exact camera authority.");
                        return;
                    }
                    // The recorded passes retain their own lists until this camera graph finishes.
                    var draws = frameData.GetOrCreate<DrawLists>().Rent();
                    runtime.PrepareNullableStockInputs(camera, transparent, renderPassEvent, draws);
                    var resources = frameData.Get<UniversalResourceData>(); var color = resources.activeColorTexture;
                    if (!color.IsValid()) throw new NotSupportedException("Stock native carrier inputs need the actual camera color origin and dimensions.");
                    var info = graph.GetRenderTargetInfo(color);
                    bool stereo = camera.xr.enabled;
                    if (camera.renderType != CameraRenderType.Base || stereo && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2)
                        || ReadAttachmentLayout(graph, camera, color, resources.backBufferColor).Dimension != (stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                        || info.volumeDepth != (stereo ? 2 : 1) || info.width <= 1 || info.height <= 1)
                        throw new NotSupportedException("Stock nullable carrier camera layout is outside the existing single-view or native two-eye array profile.");
                    bool usesUrpSceneColor = false;
                    int privateTransparentLayers = 0;
                    foreach (var draw in draws)
                    {
                        var contract = draw.Bindings.Contract;
                        if (contract.Capture == null) draw.Bindings.PrepareNativeStockMaterial();
                        usesUrpSceneColor |= contract.UsesNativeUrpSceneColor;
                        if (transparent && PreviewNativeStockTagHandoff.IsCameraTag(contract.NativeLightMode))
                            privateTransparentLayers |= 1 << draw.Renderer.gameObject.layer;
                    }
                    NullableCaptureFrame capture = runtime.HasNullableStockCaptures
                        && transparent != runtime.NullableStockCapturePartition.IsOpaque
                        ? PrepareNullableCaptureFrame(runtime, graph, frameData, camera, color, draws) : null;
                    var urpCapture = transparent && usesUrpSceneColor
                        ? PrepareNativeUrpCapture(runtime, graph, frameData, camera, color, draws) : null;
                    if (urpCapture != null)
                    {
                        urpCapture.PrivateTransparentLayers = privateTransparentLayers;
                        urpCapture.Color = color; urpCapture.Depth = resources.activeDepthTexture;
                    }
                    var lights = frameData.Get<UniversalLightData>();
                    UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, lights.mainLightIndex,
                        out var position, out var lightColor, out _, out _, out _);
                    using (var builder = graph.AddUnsafePass<Data>(transparent ? "Native stock nullable transparent inputs" : "Native stock nullable opaque inputs", out var data))
                    {
                        data.Owner = runtime; data.Camera = camera; data.Color = color; data.Draws = draws; data.Generation = generation;
                        data.Capture = capture; data.UrpCapture = urpCapture;
                        if (urpCapture != null)
                            foreach (var surface in urpCapture.Surfaces.Values) builder.UseTexture(surface.Texture, AccessFlags.Read);
                        data.Width = info.width * (stereo ? 2 : 1); data.Height = info.height; data.LightPosition = position; data.LightColor = lightColor;
                        builder.UseTexture(color, AccessFlags.Read);
                        // Persistent binding buffers and carrier Material state are external to
                        // RenderGraph. Preserve this side effect before its existing stock consumer.
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        if (capture != null)
                        {
                            builder.UseTexture(capture.Capture, AccessFlags.Read);
                            builder.UseRendererList(capture.Queries.Captures); builder.UseRendererList(capture.Queries.StockAtBoundary);
                            builder.UseRendererList(capture.Queries.FullStockErrors);
                            if (capture.Queries.HasLowerSortingLayers) builder.UseRendererList(capture.Queries.LowerSortingLayers);
                            if (capture.Queries.HasUpperSortingLayers) builder.UseRendererList(capture.Queries.UpperSortingLayers);
                        }
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        {
                            d.Owner.EnterCallback();
                            try
                            {
                                if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation))
                                {
                                    if (d.Capture != null) throw new NotSupportedException("Native nullable capture input execution lost its exact camera authority.");
                                    return;
                                }
                                d.Capture?.Validate(d.Owner, d.Camera);
                                if (d.UrpCapture != null) d.UrpCapture.Validate(d.Owner, d.Camera,
                                    context.GetTextureUVOrigin(in d.UrpCapture.SourceTexture), context.GetTextureUVOrigin(in d.Color));
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Color) == TextureUVOrigin.BottomLeft;
                                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                                foreach (var draw in d.Draws)
                                {
                                    draw.UploadedTransform = draw.Renderer.localToWorldMatrix;
                                    draw.UploadedRendererInverse = draw.Renderer.worldToLocalMatrix;
                                    var nativeSurface = draw.Bindings.Contract.UsesNativeUrpSceneColor
                                        ? d.UrpCapture.Surfaces[draw.Bindings.Contract.Capture.TextureDimension] : null;
                                    draw.Bindings.Upload(command, d.Camera, flipped, draw.UploadedTransform, d.LightColor, d.LightPosition,
                                        nativeSurface != null ? nativeSurface.Resource.Handle.rt.width : draw.Bindings.Contract.Capture != null ? d.Capture.Width : d.Width,
                                        nativeSurface != null ? nativeSurface.Resource.Handle.rt.height : d.Height,
                                        draw.UploadedRendererInverse, draw.Renderer, draw.Slot, nativeStockMaterialPrepared: true);
                                    draw.Bindings.Queued();
                                    if (draw.RequiresStructuralValidation) draw.SourceCrc = draw.Source.ComputeCRC();
                                }
                                if (d.Capture != null) { ValidateNullableQueries(d.Owner, d.Capture); d.Capture.InputsReady = true; }
                                d.Owner.NullableStockInputsPrepared(d.Draws);
                                if (d.UrpCapture != null) d.UrpCapture.NativeInputsReady = true;
                            }
                            catch (Exception failure) { d.Owner.Failed(failure); throw; }
                            finally { d.Owner.ExitCallback(); }
                        });
                    }
                }
                catch (Exception failure) { runtime.Failed(failure); throw; }
                finally { runtime.ExitCallback(); }
            }
        }
        private sealed partial class Pass : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private readonly bool transparent;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Owner;
                internal UniversalCameraData Camera;
                internal TextureHandle Color, Depth, CurrentSpsDepth, CurrentArrayDepth, NativeRoleSpsDepth, NativeRoleArrayDepth, Capture, UrpSceneColor;
                internal UrpSceneColorFrame UrpSceneColorFrame;
                internal PreviewRawStereoDepth DepthPacking;
                internal Vector4 MainLightColor, MainLightPosition;
                internal bool NoMainLight;
                internal RendererListHandle NativeParticles;
                internal bool HasNativeParticles, HasNativeReflection;
                internal NamedCaptureReflectionPrefix ReflectionPrefix;
                internal bool HasMonoRendererList;
                internal IReadOnlyDictionary<PreviewMonoBindings, long> MonoUploads;
                internal CaptureFrameData Captures;
                internal NativeRoleKey CaptureKey;
                internal long Generation, PairedCameraExecution;
                internal bool Transparent, BackBuffer, CurrentCameraViewport0, Complete;
                internal int TargetWidth, TargetHeight, NativeArrayFrame;
                internal Rect CameraPixelRect;
                internal RenderTexture CameraTarget;
                internal SharedViewport0TargetState SharedViewport0Targets;
                internal List<PreviewMonoShaderRegistration.Draw> Draws;
            }
            internal const RenderPassEvent OpaqueEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingSkybox + 1);
            internal Pass(PreviewMonoShaderRendererFeature feature, bool transparent)
            {
                this.feature = feature; this.transparent = transparent;
                // Authored opaque queues can blend without writing depth; later host opaques/sky would erase those preview pixels.
                renderPassEvent = transparent ? (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 1)
                    : OpaqueEvent;
            }
            private static bool SharesNamedCapture(List<PreviewMonoShaderRegistration.Draw> draws, PreviewCameraCapturePlan capture)
            {
                if (capture == null || !capture.Named) return false;
                foreach (var draw in draws)
                {
                    var other = draw.Bindings.Contract.Capture;
                    if (other == null || other.TextureName != capture.TextureName || other.TextureDimension != capture.TextureDimension)
                        return false;
                }
                return true;
            }

            private static void SegmentDraws(List<PreviewMonoShaderRegistration.Draw> draws, bool split, DrawLists frameLists,
                List<List<PreviewMonoShaderRegistration.Draw>> segments)
            {
                if (!split) { segments.Add(draws); return; }
                using var groupsLease = DictionaryPool<ValueTuple<string>, List<PreviewMonoShaderRegistration.Draw>>.Get(out var reflectionGroups);
                List<PreviewMonoShaderRegistration.Draw> ordinary = null, nativeParticles = null;
                foreach (var draw in draws)
                {
                    if (draw.NativeParticle && !draw.NativeParticleRole)
                    {
                        (nativeParticles ??= frameLists.Rent()).Add(draw);
                        continue;
                    }
                    if (draw.NativeReflection)
                    {
                        // The first use owns the list's position, even when later members
                        // are separated by another capture or ordinary segment.
                        ordinary = null;
                        var mode = new ValueTuple<string>(draw.Bindings.Contract.NativeLightMode);
                        if (!reflectionGroups.TryGetValue(mode, out var group))
                        {
                            group = frameLists.Rent();
                            reflectionGroups.Add(mode, group);
                            segments.Add(group);
                        }
                        group.Add(draw);
                        continue;
                    }
                    if (draw.NativeParticleRole || draw.Bindings?.Contract.Capture != null)
                    {
                        ordinary = null;
                        var singleton = frameLists.Rent();
                        singleton.Add(draw);
                        segments.Add(singleton);
                        continue;
                    }
                    if (ordinary == null) segments.Add(ordinary = frameLists.Rent());
                    ordinary.Add(draw);
                }
                if (nativeParticles != null) segments.Add(nativeParticles);
            }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner;
                if (runtime == null) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>();
                    long generation = runtime.Generation;
                    if (!runtime.Authorize(camera.camera, camera.renderer, generation)) return;
                    var captures = frameData.GetOrCreate<CaptureFrameData>();
                    bool twoEye = camera.xr.enabled;
                    if (twoEye && runtime.HasCurrentCameraViewport0Diagnostic)
                        throw new NotSupportedException("Consumed original source viewport arrays require their native viewport delivery; the current SPI array preview does not supply it.");
                    var dimension = twoEye ? TextureDimension.Tex2DArray : TextureDimension.Tex2D;
                    int slices = twoEye ? 2 : 1;
                    if (camera.renderType != CameraRenderType.Base || (twoEye && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2))
                        || camera.cameraTargetDescriptor.dimension != dimension || camera.cameraTargetDescriptor.volumeDepth != slices)
                        throw new NotSupportedException("Controlled original-MONO preview requires a non-XR single-view 2D camera or the current native two-eye single-pass array camera; multipass/double-wide are unsupported.");
                    var resources = frameData.Get<UniversalResourceData>();
                    var color = resources.activeColorTexture; var depth = resources.activeDepthTexture;
                    if (!color.IsValid() || !depth.IsValid()) throw new NotSupportedException("Current native preview color/depth attachments are unavailable.");
                    var ci = graph.GetRenderTargetInfo(color); var di = graph.GetRenderTargetInfo(depth);
                    var colorLayout = ReadAttachmentLayout(graph, camera, color, resources.backBufferColor);
                    var depthLayout = ReadAttachmentLayout(graph, camera, depth, resources.backBufferDepth);
                    if (colorLayout.Dimension != dimension || depthLayout.Dimension != dimension
                        || ci.volumeDepth != slices || di.volumeDepth != slices || ci.width <= 1 || ci.height <= 1 || ci.width != di.width || ci.height != di.height || ci.msaaSamples != di.msaaSamples)
                        throw new NotSupportedException("Controlled preview needs matching actual native color/depth attachments for its single-view or two-eye camera.");
                    bool currentViewport0 = runtime.HasCurrentCameraViewport0Diagnostic;
                    if (currentViewport0 && (twoEye || !camera.isDefaultViewport || camera.camera.allowDynamicResolution || camera.cameraTargetDescriptor.useDynamicScale))
                        throw new NotSupportedException("Current viewport0 diagnostics require a single non-scaled 2D target and the native default camera viewport; original viewport arrays remain unavailable.");
                    runtime.CameraInputsObserved(twoEye);
                    // Recorded callbacks hold these lists until URP disposes this camera's frame data.
                    var frameLists = frameData.GetOrCreate<DrawLists>();
                    var draws = frameLists.Rent();
                    runtime.PrepareDraws(camera, transparent, draws);
                    NamedCaptureReflectionPrefix reflectionPrefix = null;
                    if (!transparent && runtime.HasNullableReflectionCaptureCohort)
                    {
                        if (captures.ReflectionPrefix != null)
                            throw new NotSupportedException("The current opaque reflection prefix was recorded twice for one named-capture camera frame.");
                        reflectionPrefix = frameData.GetOrCreate<NamedCaptureReflectionPrefix>();
                        reflectionPrefix.Record(runtime, camera, color, draws, renderPassEvent);
                        captures.ReflectionPrefix = reflectionPrefix;
                    }
                    SharedViewport0TargetState sharedViewport0Targets = null;
                    long pairedCameraExecution = 0;
                    if (draws.Exists(draw => draw.Bindings?.Contract.UsesControlledPairedAttachments == true))
                    {
                        sharedViewport0Targets = new SharedViewport0TargetState(camera, color, depth, ci, di,
                            colorLayout, depthLayout, resources.isActiveTargetBackBuffer);
                        runtime.SharedViewport0TargetsObserved(sharedViewport0Targets);
                        sharedViewport0Targets.ValidateRecording();
                    }
                    foreach (var draw in draws)
                    {
                        var bindings = draw.Bindings;
                        bool xrArrays = bindings?.Contract.HasXrNativeArrayRoute == true;
                        bool pairedAttachments = bindings?.Contract.UsesControlledPairedAttachments == true;
                        if ((xrArrays || pairedAttachments) && pairedCameraExecution == 0)
                            pairedCameraExecution = runtime.NextPairedCameraExecution();
                        if (xrArrays)
                            PreviewXrNativeArrayCameraState.Record(ref bindings.XrNativeArrayCamera, camera,
                                Time.frameCount, pairedCameraExecution, ci.width, ci.height);
                        if (pairedAttachments)
                        {
                            PreviewXrNativeArrayCameraState.Record(ref bindings.SharedViewport0Camera, camera,
                                Time.frameCount, pairedCameraExecution, ci.width, ci.height);
                            bindings.SharedViewport0Targets = sharedViewport0Targets;
                            runtime.ValidateSharedViewport0(camera, draw, Time.frameCount, pairedCameraExecution);
                        }
                        runtime.ValidateNativeGlobalArrays(camera, draw, Time.frameCount, pairedCameraExecution);
                    }
                    bool capturePass = draws.Exists(draw => draw.Bindings?.Contract.Capture != null);
                    UrpSceneColorFrame urpSceneColorFrame = null;
                    TextureHandle urpSceneColor = default;
                    if (capturePass && (runtime.UsesUrpSceneColor || draws.Exists(draw => draw.Bindings?.Contract.PreparedMonoCaptureSlot != null)))
                    {
                        if (draws.Exists(draw => draw.NativeParticleRole || draw.NativeReflection))
                            throw new NotSupportedException("URP scene-color mapping does not provide native particle or reflection capture ownership.");
                        urpSceneColorFrame = frameData.GetOrCreate<UrpSceneColorFrame>();
                        urpSceneColor = urpSceneColorFrame.Read(graph, camera, resources);
                    }
                    if (draws.Exists(draw => draw.Bindings?.Contract.Capture?.RequiresPairedCamera == true) && !twoEye)
                        throw new NotSupportedException("Qualified array capture requires the actual current paired-eye camera.");
                    if (runtime.HasCameraCaptures)
                    {
                        runtime.CaptureInputsObserved(camera, ci.width, ci.height, resources.isActiveTargetBackBuffer);
                        if (resources.isActiveTargetBackBuffer)
                            throw new NotSupportedException("Current capture requires a readable intermediate color attachment; the current target is the backbuffer.");
                        if (twoEye) ValidateEyeViewports(camera, ci.width, ci.height);
                        else if (!camera.isDefaultViewport || camera.camera.allowDynamicResolution || camera.cameraTargetDescriptor.useDynamicScale)
                            throw new NotSupportedException("Current FPFC capture requires the full default viewport and a non-dynamic camera target.");
                    }
                    TextureHandle currentSpsDepth = default, currentArrayDepth = default;
                    if (draws.Exists(draw => draw.Bindings?.RequiresCurrentSpsDepth == true))
                    {
                        currentSpsDepth = resources.cameraDepthTexture;
                        if (!currentSpsDepth.IsValid() || currentSpsDepth.Equals(depth))
                            throw new NotSupportedException("The current sampled camera-depth copy is unavailable or aliases the writable depth attachment; no diagnostic depth fallback is supplied.");
                        var sampled = graph.GetRenderTargetInfo(currentSpsDepth);
                        if (graph.GetTextureDesc(currentSpsDepth).dimension != dimension || sampled.volumeDepth != slices
                            || sampled.width != ci.width || sampled.height != ci.height || sampled.msaaSamples != 1)
                            throw new NotSupportedException("Diagnostic original-SPS depth requires the matching real non-MSAA camera-depth copy.");
                        if (draws.Exists(draw => draw.Bindings?.RequiresCurrentCameraArrayDepth == true))
                        {
                            if (!twoEye) throw new NotSupportedException("FPFC has no qualified single-slice array-depth producer; the retained global soft-particle selector is unchanged.");
                            ValidateCurrentArrayDepth(graph, camera, currentSpsDepth, ci.width, ci.height);
                            currentArrayDepth = currentSpsDepth;
                        }
                        bool packedDepth = draws.Exists(draw => draw.Bindings?.RequiresCurrentSpsDepth == true && !draw.Bindings.RequiresCurrentCameraArrayDepth);
                        if (packedDepth && twoEye) currentSpsDepth = PackCurrentEyes(graph, runtime, camera, currentSpsDepth, "Controlled packed stereo depth");
                        else if (!packedDepth) currentSpsDepth = default;
                    }
                    TextureHandle nativeRoleSpsDepth = default, nativeRoleArrayDepth = default;
                    PreviewNativeRoleTexture roleSpsResource = null, roleArrayResource = null;
                    if (draws.Exists(draw => draw.NativeParticleRole && draw.Bindings.RequiresCurrentSpsDepth && draw.Bindings.RequiresCurrentCameraArrayDepth))
                        roleArrayResource = RetainNativeRoleDepth(graph, runtime, camera, currentArrayDepth,
                            transparent ? "native-role-array-depth/True" : "native-role-array-depth/False", draws, true, out nativeRoleArrayDepth);
                    if (draws.Exists(draw => draw.NativeParticleRole && draw.Bindings.RequiresCurrentSpsDepth && !draw.Bindings.RequiresCurrentCameraArrayDepth))
                        roleSpsResource = RetainNativeRoleDepth(graph, runtime, camera, currentSpsDepth,
                            transparent ? "native-role-packed-depth/True" : "native-role-packed-depth/False", draws, false, out nativeRoleSpsDepth);
                    var lights = frameData.Get<UniversalLightData>();
                    UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, lights.mainLightIndex,
                        out var mainLightPosition, out var mainLightColor, out _, out _, out _);
                    foreach (var draw in draws) draw.Bindings?.RecordDirectionalAdditive(lights, camera, draw.Renderer, draw.Slot);
                    foreach (var draw in draws) runtime.RecordCurrentForward(draw.Bindings,camera,lights,frameData.Get<UniversalShadowData>());
                    runtime.RecordNativeAuthoredCamera(camera, lights);
                    if (runtime.HasSharedCurrentForward)
                    {
                        int count = 0;
                        for (int index = 0; index < draws.Count; index++)
                        {
                            var draw = draws[index];
                            if (!runtime.IsQuarantinedCurrentBinding(draw.Bindings)) draws[count++] = draw;
                        }
                        draws.RemoveRange(count, draws.Count - count);
                    }
                    Dictionary<PreviewMonoBindings, long> monoUploads = null;
                    using var monoBufferLease = DictionaryPool<GraphicsBuffer, BufferHandle>.Get(out var monoBuffers);
                    foreach (var draw in draws)
                    {
                        var binding = draw.Bindings;
                        if (binding?.MonoDirectDraw != null)
                        {
                            monoUploads ??= frameLists.RentUploads();
                            monoUploads.Add(binding, binding.MonoDirectDraw.Prepare(camera, draw));
                        }
                        if (binding?.MonoCameraInputs == null) continue;
                        // Renderer-list preparation records its execution IDs after the input pass is declared.
                        monoUploads ??= frameLists.RentUploads();
                        var buffers = binding.MonoCameraInputs.Buffers;
                        for (int index = 0; index < buffers.Count; index++)
                        {
                            var buffer = buffers[index];
                            if (!monoBuffers.ContainsKey(buffer)) monoBuffers.Add(buffer, graph.ImportBuffer(buffer));
                        }
                    }
                    // These lists live only through recording. RenderGraph stores the handle
                    // values from UseBuffer and the callbacks do not capture either collection.
                    using var forwardBufferLease = ListPool<BufferHandle>.Get(out var forwardBuffers);
                    using (HashSetPool<GraphicsBuffer>.Get(out var seenBuffers))
                    {
                        foreach (var draw in draws)
                        {
                            var inputs = draw.Bindings?.CurrentForwardInputs;
                            if (inputs == null) continue;
                            foreach (var buffer in inputs.Buffers)
                                if (seenBuffers.Add(buffer)) forwardBuffers.Add(graph.ImportBuffer(buffer));
                        }
                    }
                    using (var builder = graph.AddUnsafePass<Data>(transparent ? "Controlled MONO preview: transparent inputs" : "Controlled MONO preview: opaque inputs", out var data))
                    {
                        data.Owner = runtime; data.Camera = camera; data.Color = color; data.Depth = depth; data.SharedViewport0Targets = sharedViewport0Targets; data.Generation = generation; data.Draws = draws; data.NativeArrayFrame = Time.frameCount;
                        data.PairedCameraExecution = pairedCameraExecution;
                        data.UrpSceneColor = urpSceneColor; data.UrpSceneColorFrame = urpSceneColorFrame; data.MonoUploads = monoUploads;
                        if (urpSceneColor.IsValid()) builder.UseTexture(urpSceneColor, AccessFlags.Read);
                        foreach (var buffer in forwardBuffers) builder.UseBuffer(buffer, AccessFlags.Write);
                        foreach (var pair in monoBuffers) builder.UseBuffer(pair.Value, AccessFlags.Write);
                        data.TargetWidth = ci.width * (twoEye ? 2 : 1); data.TargetHeight = ci.height;
                        data.CameraPixelRect = camera.camera.pixelRect; data.CameraTarget = camera.camera.targetTexture;
                        data.NoMainLight = lights.mainLightIndex < 0;
                        data.MainLightColor = mainLightColor; data.MainLightPosition = mainLightPosition; data.CurrentSpsDepth = currentSpsDepth;
                        data.CurrentArrayDepth = currentArrayDepth;
                        data.NativeRoleSpsDepth = nativeRoleSpsDepth; data.NativeRoleArrayDepth = nativeRoleArrayDepth;
                        if (currentSpsDepth.IsValid()) builder.UseTexture(currentSpsDepth, AccessFlags.Read);
                        if (currentArrayDepth.IsValid()) builder.UseTexture(currentArrayDepth, AccessFlags.Read);
                        if (nativeRoleSpsDepth.IsValid()) builder.UseTexture(nativeRoleSpsDepth, AccessFlags.Read);
                        if (nativeRoleArrayDepth.IsValid()) builder.UseTexture(nativeRoleArrayDepth, AccessFlags.Read);
                        if (draws.Exists(draw => draw.Bindings?.Contract.CurrentBloomFog == true))
                            builder.UseGlobalTexture(Shader.PropertyToID(PreviewMonoShaderContract.BloomTextureName), AccessFlags.Read);
                        if (sharedViewport0Targets != null && !depth.Equals(color)) builder.UseTexture(depth, AccessFlags.Read);
                        builder.UseTexture(color, AccessFlags.Read); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        {
                            d.Owner.EnterCallback();
                            try
                            {
                                if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation)) return;
                                d.UrpSceneColorFrame?.Validate(d.Camera);
                                if (d.UrpSceneColor.IsValid()) d.UrpSceneColorFrame.ValidateOrientation(
                                    context.GetTextureUVOrigin(in d.UrpSceneColor), context.GetTextureUVOrigin(in d.Color));
                                d.Owner.ValidateNativeAuthoredCamera(d.Camera.camera);
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Color) == TextureUVOrigin.BottomLeft;
                                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                                var screenTarget = d.Draws.Exists(draw => draw.Bindings?.RequiresCurrentScreenHeight == true)
                                    ? CurrentScreenHeightTarget(d.Camera, d.Color, d.TargetWidth / (d.Camera.xr.enabled ? 2 : 1), d.TargetHeight, d.CameraPixelRect, d.CameraTarget) : null;
                                foreach (var draw in d.Draws)
                                {
                                    if (d.Owner.IsQuarantinedCurrentBinding(draw.Bindings)) continue;
                                    draw.State.GeneratedTrailLighting?.Update(d.Camera.camera);
                                    draw.UploadedTransform = draw.Renderer.localToWorldMatrix;
                                    draw.UploadedRendererInverse = draw.Renderer is MeshRenderer && draw.Bindings != null
                                        ? draw.Renderer.worldToLocalMatrix : (Matrix4x4?)null;
                                    try
                                    {
                                        if (draw.RequiresStructuralValidation) draw.NativeCompanionSelection?.Validate(draw.NativeSource);
                                        if (draw.NativeStaticCompanion && !PreviewMonoBindings.Valid(draw.UploadedTransform))
                                            throw new NotSupportedException("Native static companion preview requires its current finite invertible object matrix; no replacement transform is supplied.");
                                        d.Owner.ValidateNativeGlobalArrays(d.Camera, draw, d.NativeArrayFrame, d.PairedCameraExecution);
                                        d.Owner.PrepareCurrentBloomFog(d.Camera, draw, context.GetTextureUVOrigin(in d.Color));
                                        if (draw.Bindings?.Contract.Tessellation != null) d.Owner.ValidateTessellationDevice(draw.Bindings.Contract.UsesTessellationGeometry);
                                        RTHandle sampledDepth = null;
                                        if (draw.Bindings?.RequiresCurrentSpsDepth == true)
                                        {
                                            var handle = draw.NativeParticleRole
                                                ? draw.Bindings.RequiresCurrentCameraArrayDepth ? d.NativeRoleArrayDepth : d.NativeRoleSpsDepth
                                                : draw.Bindings.RequiresCurrentCameraArrayDepth ? d.CurrentArrayDepth : d.CurrentSpsDepth;
                                            if (draw.Bindings.RequiresCurrentCameraArrayDepth)
                                                ValidateCurrentArrayDepthExecution(d.Camera, handle, d.Color, context.GetTextureUVOrigin(in handle), context.GetTextureUVOrigin(in d.Color));
                                            sampledDepth = handle;
                                        }
                                        draw.Bindings?.Upload(command, d.Camera, flipped, draw.UploadedTransform, d.MainLightColor,
                                            d.NoMainLight && draw.Bindings.Contract.NeutralWithoutMainLight ? Vector4.zero : d.MainLightPosition,
                                            d.UrpSceneColorFrame != null && draw.Bindings.Contract.Capture != null
                                                ? d.UrpSceneColorFrame.SampleWidth(draw.Bindings.Contract.Capture.TextureDimension)
                                                : draw.Bindings.Contract.Capture?.TextureDimension == 5 ? d.TargetWidth / 2 : d.TargetWidth,
                                            d.UrpSceneColorFrame != null && draw.Bindings.Contract.Capture != null ? d.UrpSceneColorFrame.SampleHeight : d.TargetHeight,
                                            draw.UploadedRendererInverse, draw.Renderer, draw.Slot, sampledDepth?.rt,
                                            draw.Bindings.HasCaptureArrayDepth && context.GetTextureUVOrigin(draw.NativeParticleRole ? d.NativeRoleArrayDepth : d.CurrentArrayDepth) == context.GetTextureUVOrigin(in d.Color),
                                            screenTarget?.rt, pairedCameraExecution: d.PairedCameraExecution);
                                        if (draw.Bindings?.MonoCameraInputs != null)
                                            draw.Bindings.MonoCameraInputs.Upload(command, d.Camera, flipped, d.MonoUploads[draw.Bindings]);
                                    }
                                    catch (NotSupportedException failure)
                                    {
                                        if ((draw.Bindings?.Contract.CurrentUrpForward?.UsesCurrentBloomFog == true
                                                || draw.Bindings?.Contract.UsesStaticSceneCube == true)
                                            && d.Owner.QuarantineSharedCurrentBinding(draw.Bindings, failure)) continue;
                                        throw new NotSupportedException("Renderer " + RendererPath(draw.Renderer.transform)
                                            + " (instance " + draw.Renderer.GetInstanceID() + "), material slot " + draw.Slot
                                            + ", Shader '" + draw.Source.shader.name + "': " + failure.Message, failure);
                                    }
                                    if (draw.RequiresStructuralValidation) draw.SourceCrc = draw.Source.ComputeCRC();
                                }
                            }
                            catch (Exception error) { if (!d.Owner.ContainOptionalInputFailure(error)) { d.Owner.Failed(error); throw; } }
                            finally { d.Owner.ExitCallback(); }
                        });
                    }
                    // Captures and private native roles remain isolated; adjacent ordinary draws share the existing multi-draw path.
                    // Named first-use and the final non-role native particle batch retain their existing order.
                    bool isolatedRoles = draws.Exists(draw => draw.NativeParticleRole);
                    using var segmentLease = ListPool<List<PreviewMonoShaderRegistration.Draw>>.Get(out var segments);
                    SegmentDraws(draws, capturePass || isolatedRoles || draws.Exists(draw => draw.NativeReflection), frameLists, segments);
                    for (int segment = 0; segment < segments.Count; segment++)
                    {
                        var segmentDraws = segments[segment];
                        bool hasNativeReflection = segmentDraws.Count != 0 && segmentDraws[0].NativeReflection;
                        bool hasNativeParticles = segmentDraws.Exists(draw => draw.NativeParticle || draw.NativeParticleRole);
                        RendererListHandle nativeList = default;
                        bool hasMonoRendererList = false;
                        var capture = segmentDraws.Count == 1 || hasNativeReflection ? segmentDraws[0].Bindings?.Contract.Capture : null;
                        var key = capture == null ? default : capture.Named ? new NativeRoleKey(capture)
                            : new NativeRoleKey(segmentDraws[0], capture.SourceCapturePass);
                        bool arrayCapture = capture?.TextureDimension == 5;
                        TextureHandle captured = default;
                        PreviewNativeRoleTexture capturedResource = null;
                        bool needsCaptureCopy = false;
                        if (capture != null && (runtime.UsesUrpSceneColor
                            || segmentDraws.Exists(draw => draw.Bindings?.Contract.PreparedMonoCaptureSlot != null)))
                        {
                            captured = urpSceneColorFrame.Select(graph, camera, capture.TextureDimension);
                        }
                        else if (capture != null)
                        {
                            bool existing = captures.Targets.TryGetValue(key, out var target);
                            if (existing)
                            {
                                captured = target.Handle; capturedResource = target.Resource;
                            }
                            else
                            {
                                var descriptor = graph.GetTextureDesc(color);
                                if (descriptor.bindTextureMS || !twoEye && (descriptor.useDynamicScale || descriptor.useDynamicScaleExplicit))
                                    throw new NotSupportedException("Current capture requires a resolved sampleable fixed-size source attachment.");
                                descriptor.name = capture.CaptureLabel;
                                descriptor.sizeMode = TextureSizeMode.Explicit;
                                descriptor.width = ci.width; descriptor.height = ci.height;
                                if (twoEye && !arrayCapture)
                                {
                                    descriptor.dimension = TextureDimension.Tex2D; descriptor.slices = 1;
                                    descriptor.width = ci.width * 2;
                                }
                                descriptor.msaaSamples = MSAASamples.None; descriptor.bindTextureMS = false;
                                descriptor.useDynamicScale = false; descriptor.useDynamicScaleExplicit = false;
                                descriptor.clearBuffer = false; descriptor.useMipMap = false; descriptor.autoGenerateMips = false;
                                descriptor.enableRandomWrite = false; descriptor.filterMode = FilterMode.Bilinear; descriptor.wrapMode = TextureWrapMode.Clamp;
                                using var roleLease = ListPool<PreviewMonoBindings>.Get(out var roleUsers);
                                runtime.CollectNativeRoleCaptureUsers(capture, segmentDraws[0], roleUsers);
                                if (roleUsers.Count != 0)
                                {
                                    capturedResource = runtime.AcquireNativeRoleTexture(key, descriptor.width, descriptor.height,
                                        descriptor.colorFormat, descriptor.dimension, descriptor.slices, descriptor.filterMode, roleUsers);
                                    captured = graph.ImportTexture(capturedResource.Handle);
                                }
                                else captured = graph.CreateTexture(descriptor);
                                // Culled native lists defer the copy to the first populated consumer.
                                captures.Targets.Add(key, (captured, capturedResource, segmentDraws[0].NativeParticleRole));
                            }
                            var allocated = graph.GetRenderTargetInfo(captured); var allocatedDesc = graph.GetTextureDesc(captured);
                            if (allocatedDesc.dimension != (arrayCapture ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                                || allocated.volumeDepth != (arrayCapture ? 2 : 1) || allocated.msaaSamples != 1
                                || allocated.width != ci.width * (twoEye && !arrayCapture ? 2 : 1) || allocated.height != ci.height
                                || allocated.format != ci.format || allocatedDesc.useMipMap || allocatedDesc.enableRandomWrite)
                                throw new NotSupportedException("A named/current capture was reused with a different dimension, eye extent, format or view; separate incompatible capture contracts cannot share one target.");
                            needsCaptureCopy = !existing || target.Conditional;
                        }
                        if (segmentDraws.Count == 1 && segmentDraws[0].NativeParticleRole)
                        {
                            var binding = segmentDraws[0].Bindings;
                            if (capture != null && capturedResource == null) throw new NotSupportedException("A native role capture was not allocated before RendererList recording.");
                            var depthResource = binding.RequiresCurrentCameraArrayDepth ? roleArrayResource : roleSpsResource;
                            binding.PrepareNativeRoleMaterial(camera, ci.width * (twoEye && !arrayCapture ? 2 : 1), ci.height, capturedResource?.Handle.rt, depthResource?.Handle.rt);
                        }
                        if (hasNativeParticles)
                        {
                            var rendering = frameData.Get<UniversalRenderingData>();
                            using var tagLease = ListPool<ShaderTagId>.Get(out var tags);
                            foreach (var draw in segmentDraws)
                            {
                                if (!draw.NativeParticle && !draw.NativeParticleRole) continue;
                                var tag = new ShaderTagId(PreviewNativePassProjection.RendererListMode(draw.Bindings.Contract.NativeLightMode));
                                if (!tags.Contains(tag)) tags.Add(tag);
                            }
                            var settings = RenderingUtils.CreateDrawingSettings(tags, rendering, camera, lights,
                                transparent ? SortingCriteria.CommonTransparent : camera.defaultOpaqueSortFlags);
                            settings.enableDynamicBatching = false; settings.enableInstancing = false; settings.perObjectData = PerObjectData.None;
                            if (segmentDraws.Exists(draw => draw.NativeParticleRole))
                            {
                                if (segmentDraws.Count != 1 || !segmentDraws[0].NativeParticleRole)
                                    throw new NotSupportedException("Each native role/pass requires its own exact RendererList and private binding.");
                                settings.overrideMaterial = segmentDraws[0].Material;
                                settings.overrideMaterialPassIndex = segmentDraws[0].PassIndex;
                                // The source and owned pass Materials remain non-object-instanced;
                                // source GPU capability is unchanged. RendererList/XR native delivery
                                // still needs target qualification; forbidden instance keywords reject.
                                settings.enableInstancing = true;
                            }
                            var filter = new FilteringSettings(transparent ? RenderQueueRange.transparent : RenderQueueRange.opaque, -1, PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask);
                            nativeList = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
                        }
                        if (hasNativeReflection)
                        {
                            bool forward = segmentDraws.TrueForAll(draw => draw.Bindings.Contract.CurrentUrpForward != null);
                            if (transparent || !forward && !SharesNamedCapture(segmentDraws, capture))
                                throw new NotSupportedException("Native reflection requires one complete opaque named-capture cohort.");
                            var rendering = frameData.Get<UniversalRenderingData>();
                            using var tagLease = ListPool<ShaderTagId>.Get(out var tags);
                            var perObjectData = PerObjectData.None;
                            foreach (var draw in segmentDraws)
                            {
                                var contract = draw.Bindings.Contract;
                                var tag = new ShaderTagId(PreviewNativePassProjection.RendererListMode(contract.NativeLightMode));
                                if (!tags.Contains(tag)) tags.Add(tag);
                                perObjectData |= contract.NativeReflection?.NativePerObjectData ?? contract.CurrentUrpForward.NativePerObjectData;
                            }
                            var settings = RenderingUtils.CreateDrawingSettings(tags, rendering, camera, lights, camera.defaultOpaqueSortFlags);
                            settings.enableDynamicBatching = false; settings.enableInstancing = true;
                            settings.perObjectData = PerObjectData.None;
                            settings = LegacyNativePerDrawServices.ApplyPerObjectData(settings,
                                GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset, perObjectData);
                            var filter = new FilteringSettings(RenderQueueRange.opaque, camera.camera.cullingMask,
                                forward ? runtime.CurrentForwardRenderingLayerMask : PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask);
                            bool mono = segmentDraws.Exists(draw => draw.Bindings.MonoRendererList != null);
                            if (mono)
                            {
                                if (segmentDraws.Exists(draw => draw.Bindings.MonoRendererList == null))
                                    throw new NotSupportedException("A native list cannot combine primary SPI and prepared mono roles.");
                                settings.enableInstancing = false;
                                settings.enableDynamicBatching = false;
                                filter.batchLayerMask = 1u;
                                hasMonoRendererList = true;
                                monoUploads ??= frameLists.RentUploads();
                                for (int index = 0; index < segmentDraws.Count; index++)
                                {
                                    var binding = segmentDraws[index].Bindings;
                                    long execution = binding.MonoRendererList.Prepare(camera, settings, filter);
                                    monoUploads.Add(binding, execution);
                                }
                            }
                            nativeList = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
                        }
                        if (needsCaptureCopy)
                            using (var copy = graph.AddUnsafePass<Data>(capture.CopyLabel, out var data))
                            {
                                data.Owner = runtime; data.Camera = camera; data.Generation = generation; data.Color = color; data.Capture = captured;
                                data.Draws = segmentDraws; data.TargetWidth = ci.width * (twoEye && !arrayCapture ? 2 : 1); data.TargetHeight = ci.height;
                                data.Captures = captures; data.CaptureKey = key; data.NativeParticles = nativeList;
                                if (segmentDraws[0].NativeParticleRole) copy.UseRendererList(nativeList);
                                copy.UseTexture(color, AccessFlags.Read); copy.UseTexture(captured, AccessFlags.Write); copy.AllowPassCulling(false);
                                copy.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                                {
                                    d.Owner.EnterCallback();
                                    try
                                    {
                                        if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation)) return;
                                        var draw = d.Draws[0];
                                        if (d.Captures.Completed.Contains(d.CaptureKey)) return;
                                        if (draw.NativeParticleRole && !d.Owner.NativeRoleListPopulated(d.NativeParticles)) return;
                                        if (!draw.Visible(d.Camera.camera) || !draw.Renderer.localToWorldMatrix.Equals(draw.UploadedTransform)
                                            || draw.UploadedRendererInverse.HasValue && !draw.Renderer.worldToLocalMatrix.Equals(draw.UploadedRendererInverse.Value)
                                            || draw.RequiresStructuralValidation && (draw.Source.ComputeCRC() != draw.SourceCrc || draw.LightMode.Length != 0 && !draw.Source.GetShaderPassEnabled(draw.LightMode)))
                                            throw new NotSupportedException("The first capture consumer changed before its recorded capture; re-record the controlled frame.");
                                        var sourceOrigin = context.GetTextureUVOrigin(in d.Color);
                                        var targetOrigin = context.GetTextureUVOrigin(in d.Capture);
                                        bool flip = sourceOrigin != targetOrigin;
                                        if (draw.Bindings.Contract.Capture.TextureDimension == 5)
                                            CopyCurrentArrayEyes(context, d.Camera, d.Color, d.Capture, d.TargetWidth, d.TargetHeight);
                                        else if (d.Camera.xr.enabled) CopyCurrentEyes(context, d.Camera, d.Color, d.Capture, d.TargetWidth / 2, d.TargetHeight);
                                        else
                                        {
                                            context.cmd.SetRenderTarget(d.Capture, 0, CubemapFace.Unknown, 0);
                                            Blitter.BlitTexture(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), d.Color,
                                                new Vector4(1, flip ? -1 : 1, 0, flip ? 1 : 0), 0, true);
                                        }
                                        d.Owner.CaptureQueued(draw.Bindings.Contract.Capture.Named, d.TargetWidth, d.TargetHeight, (int)sourceOrigin, (int)targetOrigin);
                                        d.Captures.Completed.Add(d.CaptureKey);
                                    }
                                    catch (ShaderInputLayoutException error) { d.Owner.InputLayoutRejected(error); throw; }
                                    catch (Exception error) { if (!d.Owner.ContainOptionalInputFailure(error)) { d.Owner.Failed(error); throw; } }
                                    finally { d.Owner.ExitCallback(); }
                                });
                            }
                        using (var builder = graph.AddRasterRenderPass<Data>(transparent ? "Controlled MONO preview: original transparents" : "Controlled MONO preview: original opaques", out var data))
                        {
                            data.Owner = runtime; data.Camera = camera; data.Color = color; data.Depth = depth; data.SharedViewport0Targets = sharedViewport0Targets; data.Generation = generation; data.Draws = segmentDraws; data.NativeArrayFrame = Time.frameCount;
                            data.PairedCameraExecution = pairedCameraExecution;
                            data.Capture = captured; data.Complete = segment == segments.Count - 1; data.UrpSceneColorFrame = urpSceneColorFrame;
                            if (captured.IsValid()) builder.UseTexture(captured, AccessFlags.Read);
                            data.Transparent = transparent; data.BackBuffer = resources.isActiveTargetBackBuffer; data.CurrentSpsDepth = currentSpsDepth;
                            data.CurrentArrayDepth = currentArrayDepth;
                            data.NativeRoleSpsDepth = nativeRoleSpsDepth; data.NativeRoleArrayDepth = nativeRoleArrayDepth;
                            data.CurrentCameraViewport0 = currentViewport0; data.TargetWidth = ci.width; data.TargetHeight = ci.height;
                            data.CameraPixelRect = camera.camera.pixelRect; data.CameraTarget = camera.camera.targetTexture;
                            if (currentSpsDepth.IsValid()) builder.UseTexture(currentSpsDepth, AccessFlags.Read);
                            if (currentArrayDepth.IsValid()) builder.UseTexture(currentArrayDepth, AccessFlags.Read);
                            if (nativeRoleSpsDepth.IsValid()) builder.UseTexture(nativeRoleSpsDepth, AccessFlags.Read);
                            if (nativeRoleArrayDepth.IsValid()) builder.UseTexture(nativeRoleArrayDepth, AccessFlags.Read);
                            if (segmentDraws.Exists(draw => draw.Bindings?.Contract.CurrentBloomFog == true))
                                builder.UseGlobalTexture(Shader.PropertyToID(PreviewMonoShaderContract.BloomTextureName), AccessFlags.Read);
                            foreach (var buffer in forwardBuffers) builder.UseBuffer(buffer,AccessFlags.Read);
                            if (segmentDraws.Exists(draw => draw.Bindings?.CurrentForwardInputs?.RequiresScreenShadows == true))
                                builder.UseGlobalTexture(Shader.PropertyToID("_ScreenSpaceShadowmapTexture"),AccessFlags.Read);
                            builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite); builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                            data.HasNativeParticles = hasNativeParticles; data.HasNativeReflection = hasNativeReflection; data.NativeParticles = nativeList;
                            data.ReflectionPrefix = reflectionPrefix;
                            data.HasMonoRendererList = hasMonoRendererList; data.MonoUploads = monoUploads;
                            if (monoBuffers.Count != 0)
                            {
                                using var seenLease = HashSetPool<GraphicsBuffer>.Get(out var seen);
                                foreach (var draw in segmentDraws)
                                {
                                    var buffers = draw.Bindings?.MonoCameraInputs?.Buffers;
                                    if (buffers == null) continue;
                                    for (int i = 0; i < buffers.Count; i++)
                                        if (seen.Add(buffers[i])) builder.UseBuffer(monoBuffers[buffers[i]], AccessFlags.Read);
                                }
                            }
                            if (data.HasNativeParticles || data.HasNativeReflection)
                            {
                                builder.UseRendererList(data.NativeParticles);
                            }
                            builder.AllowPassCulling(false); builder.AllowGlobalStateModification(true);
                            builder.SetRenderFunc(static (Data d, RasterGraphContext context) =>
                            {
                                d.Owner.EnterCallback();
                                try
                                {
                                    if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation)) return;
                                    d.Owner.ValidateNativeAuthoredCamera(d.Camera.camera);
                                    if (d.UrpSceneColorFrame != null)
                                    { d.UrpSceneColorFrame.Validate(d.Camera); d.Owner.ObserveUrpSceneColor(d.UrpSceneColorFrame.PackingCopyQueued); }
                                    if (d.Draws.Count == 1 && d.Draws[0].NativeParticleRole && !d.Owner.NativeRoleListPopulated(d.NativeParticles))
                                    { if (d.Complete) d.Owner.Executed(d.Transparent); return; }
                                    if (d.CurrentCameraViewport0)
                                    {
                                        if (d.Camera.xr.enabled || d.Camera.camera.stereoEnabled || d.Camera.camera.targetTexture != d.CameraTarget
                                            || !d.Camera.camera.pixelRect.Equals(d.CameraPixelRect) || d.Camera.camera.allowDynamicResolution)
                                            throw new NotSupportedException("Current camera viewport/target state changed before FPFC viewport0 submission.");
                                        RTHandle target = d.Color;
                                        Rect viewport;
                                        if (d.BackBuffer)
                                        {
                                            if (d.CameraTarget || d.CameraPixelRect.x != 0 || d.CameraPixelRect.y != 0
                                                || d.CameraPixelRect.width != d.TargetWidth || d.CameraPixelRect.height != d.TargetHeight)
                                                throw new NotSupportedException("Current backbuffer viewport0 differs from the actual recorded single 2D target.");
                                            viewport = d.CameraPixelRect;
                                        }
                                        else
                                        {
                                            if (target == null || !target.rt || target.rt.dimension != TextureDimension.Tex2D || target.rt.volumeDepth != 1
                                                || target.rt.width != d.TargetWidth || target.rt.height != d.TargetHeight || target.rt.useDynamicScale || target.useScaling)
                                                throw new NotSupportedException("Current viewport0 requires the actual fixed-size native 2D attachment; scaled/array targets are unsupported.");
                                            viewport = new Rect(0, 0, target.rt.width, target.rt.height);
                                        }
                                        context.cmd.SetViewport(viewport);
                                        d.Owner.CurrentViewport0Observed(viewport, d.TargetWidth, d.TargetHeight, d.BackBuffer);
                                    }
                                    else if (d.BackBuffer) context.cmd.SetViewport(d.Camera.xr.enabled ? d.Camera.xr.GetViewport() : d.Camera.camera.pixelRect);
                                    var screenTarget = d.Draws.Exists(draw => draw.Bindings?.RequiresCurrentScreenHeight == true)
                                        ? CurrentScreenHeightTarget(d.Camera, d.Color, d.TargetWidth, d.TargetHeight, d.CameraPixelRect, d.CameraTarget) : null;
                                    foreach (var draw in d.Draws)
                                    {
                                        if (d.Owner.IsQuarantinedCurrentBinding(draw.Bindings)) continue;
                                        if (!draw.Visible(d.Camera.camera))
                                        {
                                            if (draw.Bindings?.Contract.Capture != null || draw.NativeParticleRole) throw new NotSupportedException("A recorded capture/native role consumer became invisible before submission.");
                                            continue;
                                        }
                                        if (!draw.Renderer.localToWorldMatrix.Equals(draw.UploadedTransform)
                                            || draw.UploadedRendererInverse.HasValue && !draw.Renderer.worldToLocalMatrix.Equals(draw.UploadedRendererInverse.Value)
                                            || draw.RequiresStructuralValidation && draw.Source.ComputeCRC() != draw.SourceCrc)
                                            throw new NotSupportedException("Source transform/material changed between controlled input upload and viewer submission.");
                                        bool arrayFlip = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Color) == TextureUVOrigin.BottomLeft;
                                        if (draw.Bindings?.Contract.UsesControlledPairedAttachments == true)
                                        {
                                            d.SharedViewport0Targets.ValidateSubmission(d.Camera);
                                            d.Owner.ValidateSharedViewport0(d.Camera, draw, d.NativeArrayFrame, d.PairedCameraExecution, requireUpload: true, flipped: arrayFlip);
                                            context.cmd.SetViewport(new Rect(0, 0, d.TargetWidth, d.TargetHeight));
                                            context.cmd.DisableScissorRect();
                                        }
                                        d.Owner.ValidateNativeGlobalArrays(d.Camera, draw, d.NativeArrayFrame, d.PairedCameraExecution, requireUpload: true, flipped: arrayFlip);
                                        try { d.Owner.ValidateCurrentBloomFog(d.Camera, draw, context.GetTextureUVOrigin(in d.Color)); }
                                        catch (NotSupportedException failure) when (draw.Bindings?.Contract.CurrentUrpForward?.UsesCurrentBloomFog == true
                                            && d.Owner.QuarantineSharedCurrentBinding(draw.Bindings, failure)) { continue; }
                                        if (draw.RequiresStructuralValidation && draw.Bindings?.Contract.Tessellation != null) d.Owner.ValidateTessellationDevice(draw.Bindings.Contract.UsesTessellationGeometry);
                                        // A global keyword can enable another depth program after admission.
                                        // Only partially admitted families need this live selector guard.
                                        var selected = draw.Bindings?.Contract;
                                        if (selected?.RequiresLiveCameraSelector == true)
                                        {
                                            try { selected.MaterialPassSelection.ValidateFeatureStates(); }
                                            catch (NotSupportedException failure) when (d.Owner.QuarantineSharedCurrentBinding(draw.Bindings, failure)) { continue; }
                                        }
                                        draw.Bindings?.ValidateVariantInputs();
                                        try { draw.Bindings?.ValidateCurrentSceneLighting(draw.Renderer, draw.Slot, d.Camera.camera); }
                                        catch (NotSupportedException failure) when (selected?.UsesStaticSceneCube == true
                                            && d.Owner.QuarantineSharedCurrentBinding(draw.Bindings, failure)) { continue; }
                                        draw.Bindings?.ValidateCurrentScreenHeight(d.Camera.camera, screenTarget?.rt);
                                        draw.Bindings?.ValidateMaterialProfileInputs();
                                        if (draw.Bindings?.RequiresCurrentSpsDepth == true)
                                        {
                                            var sampledHandle = draw.NativeParticleRole
                                                ? draw.Bindings.RequiresCurrentCameraArrayDepth ? d.NativeRoleArrayDepth : d.NativeRoleSpsDepth
                                                : draw.Bindings.RequiresCurrentCameraArrayDepth ? d.CurrentArrayDepth : d.CurrentSpsDepth;
                                            RTHandle sampledDepth = sampledHandle;
                                            if (draw.Bindings.HasCaptureArrayDepth) ValidateCurrentArrayDepthExecution(d.Camera, sampledHandle, d.Color, context.GetTextureUVOrigin(in sampledHandle), context.GetTextureUVOrigin(in d.Color));
                                            draw.Bindings.ValidateCurrentSpsDepth(sampledDepth?.rt, d.Camera.camera);
                                        }
                                        var material = draw.Material;
                                        if (draw.LightMode.Length != 0 && !draw.Source.GetShaderPassEnabled(draw.LightMode)) continue;
                                        if (draw.Bindings?.Contract.CurrentCameraViewport0Diagnostic == true && (draw.NativeParticle
                                            || draw.Source.enableInstancing && !draw.Bindings.Contract.HasRetainedInstancingCapabilityProfile || material.enableInstancing
                                            || draw.NativeMeshParticle && draw.State.ParticleRenderer.enableGPUInstancing))
                                            throw new NotSupportedException("Current viewport0 diagnostics require a direct non-instanced draw with physical instance0.");
                                        if (draw.NativeParticle && !draw.NativeParticleRole || draw.State.GeneratedTrailLighting != null && !draw.State.GeneratedTrailLighting.HasGeometry) continue;
                                        if (draw.NativeReflection) continue; // The retained named capture is a side effect; this source cohort never samples it.
                                        if (draw.Bindings?.Contract.Capture != null)
                                        {
                                            RTHandle captureTexture = d.Capture;
                                            draw.Bindings.BindCameraCapture(captureTexture?.rt);
                                        }
                                        if (draw.NativeParticleRole) continue;
                                        if (draw.Bindings?.MonoDirectDraw != null)
                                        {
                                            draw.Bindings.MonoDirectDraw.Submit(context.cmd, d.Camera, draw,
                                                draw.Bindings.MonoCameraInputs, d.MonoUploads[draw.Bindings]);
                                            d.Owner.DrawQueued(draw); continue;
                                        }
                                        if (draw.State.GeneratedTrailLighting != null)
                                        {
                                            context.cmd.DrawMesh(draw.State.GeneratedTrailLighting.Mesh, draw.UploadedTransform, material, 0, draw.PassIndex, draw.Bindings?.SubmissionProperties);
                                        }
                                        else if (draw.Bindings?.HasDirectionalAdditive == true)
                                        {
                                            for (int light = 0; light < draw.Bindings.DirectionalAdditiveCount; light++)
                                            {
                                                context.cmd.DrawMesh(draw.State.Mesh, draw.UploadedTransform, material, draw.Submesh, draw.PassIndex,
                                                    draw.Bindings.DirectionalAdditiveProperties(light));
                                                d.Owner.DrawQueued(draw);
                                            }
                                            continue;
                                        }
                                        else if (draw.Bindings?.Contract.OriginalSpiInstancedCamera != null)
                                        {
                                            draw.Bindings.ValidateOriginalSpiInstances(true);
                                            var command = context.cmd;
                                            command.SetInstanceMultiplier((uint)d.Camera.xr.viewCount);
                                            command.DrawMeshInstanced(draw.State.Mesh, draw.Submesh, material, draw.PassIndex,
                                                draw.Bindings.OriginalSpiInstanceMatrices, draw.Bindings.OriginalSpiInstanceMatrices.Length, draw.Bindings.SubmissionProperties);
                                        }
                                        else if (draw.NativeSkinned || draw.NativeMeshParticle || draw.NativeParticleCameraPass || draw.NativeSprite || draw.NativeLine || draw.NativeTrail || draw.NativeStaticRenderer) context.cmd.DrawRenderer(draw.Renderer, material, draw.Submesh, draw.PassIndex);
                                        else context.cmd.DrawMesh(draw.State.Mesh, draw.UploadedTransform, material, draw.Submesh, draw.PassIndex, draw.Bindings?.SubmissionProperties);
                                        draw.Bindings?.ClearCameraCapture();
                                        d.Owner.DrawQueued(draw);
                                    }
                                    if (d.HasNativeReflection)
                                    {
                                        bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Color) == TextureUVOrigin.BottomLeft;
                                        bool bloomGroup = d.Draws[0].Bindings.Contract.CurrentUrpForward?.UsesCurrentBloomFog == true;
                                        for (int index = 0; index < d.Draws.Count; index++)
                                        {
                                            var binding = d.Draws[index].Bindings;
                                            // A RendererList has already captured this group's cull results.
                                            // Retry the surviving owners on the next cull if a member failed after recording.
                                            if (bloomGroup && d.Owner.IsQuarantinedCurrentBinding(binding))
                                            { if (d.Complete) d.Owner.Executed(d.Transparent); return; }
                                            try { binding.CurrentForwardInputs?.ValidateRaster(d.Camera, flipped); }
                                            catch (NotSupportedException failure) when (bloomGroup
                                                && d.Owner.QuarantineSharedCurrentBinding(binding, failure))
                                            { if (d.Complete) d.Owner.Executed(d.Transparent); return; }
                                            d.Draws[index].Bindings.NativeReflectionInputs.PrepareRaster(context.cmd, d.Camera, flipped, index == 0);
                                        }
                                        int retained = 0, bound = 0;
                                        Exception submissionFailure = null;
                                        try
                                        {
                                            if (d.HasMonoRendererList)
                                                for (int index = 0; index < d.Draws.Count; index++)
                                                {
                                                    var binding = d.Draws[index].Bindings;
                                                    long execution = d.MonoUploads[binding];
                                                    bound = index + 1;
                                                    binding.MonoCameraInputs.BindForRendererList(context.cmd, d.Camera, binding.MonoRendererList, execution);
                                                    binding.MonoCameraInputs.RetainSubmission(execution);
                                                    retained = index + 1;
                                                }
                                            context.cmd.DrawRendererList(d.NativeParticles);
                                            foreach (var draw in d.Draws) d.Owner.DrawQueued(draw);
                                            d.ReflectionPrefix?.Submitted(d.Draws);
                                        }
                                        catch (Exception failure) { submissionFailure = failure; throw; }
                                        finally
                                        {
                                            Exception cleanupFailure = null;
                                            for (int index = 0; index < retained; index++)
                                                try { d.Draws[index].Bindings.MonoCameraInputs.ReleaseSubmission(); }
                                                catch (Exception failure) { cleanupFailure = cleanupFailure ?? failure; }
                                            for (int index = 0; index < bound; index++)
                                                try { d.Draws[index].Bindings.MonoCameraInputs.Unbind(context.cmd, d.Camera, d.MonoUploads[d.Draws[index].Bindings]); }
                                                catch (Exception failure) { cleanupFailure = cleanupFailure ?? failure; }
                                            if (cleanupFailure != null)
                                            {
                                                if (submissionFailure != null) throw new AggregateException("Prepared mono submission and alias cleanup failed.", submissionFailure, cleanupFailure);
                                                throw new InvalidOperationException("Prepared mono alias cleanup failed.", cleanupFailure);
                                            }
                                        }
                                    }
                                    if (d.HasNativeParticles)
                                    {
                                        context.cmd.DrawRendererList(d.NativeParticles);
                                        foreach (var draw in d.Draws)
                                        {
                                            if (!(draw.NativeParticle || draw.NativeParticleRole) || !draw.Visible(d.Camera.camera)) continue;
                                            draw.Bindings?.ClearCameraCapture();
                                            d.Owner.DrawQueued(draw);
                                        }
                                    }
                                    if (d.Complete) d.Owner.Executed(d.Transparent);
                                }
                                catch (Exception error) { if (!d.Owner.ContainOptionalInputFailure(error)) { d.Owner.Failed(error); throw; } }
                                finally { d.Owner.ExitCallback(); }
                            });
                        }
                    }
                }
                catch (NotSupportedException error) { runtime.InputLayoutRejected(error); throw; }
                catch (Exception error) { runtime.Failed(error); throw; }
                finally { runtime.ExitCallback(); }
            }

            private static TextureHandle PackCurrentEyes(RenderGraph graph, PreviewMonoShaderRuntime owner, UniversalCameraData camera, TextureHandle source, string name)
            {
                // Load and validate the immutable utility during graph setup, before execution callbacks.
                var depthPacking = owner.RawStereoDepth;
                var descriptor = graph.GetTextureDesc(source);
                var info = graph.GetRenderTargetInfo(source);
                descriptor.name = name; descriptor.dimension = TextureDimension.Tex2D; descriptor.slices = 1;
                descriptor.sizeMode = TextureSizeMode.Explicit; descriptor.height = info.height;
                descriptor.width = info.width * 2; descriptor.msaaSamples = MSAASamples.None;
                descriptor.useDynamicScale = false; descriptor.useDynamicScaleExplicit = false;
                // URP may provide either an R32 color copy or a depth-only prepass texture.
                // Depth-only resources cannot use region CopyTexture into a packed atlas.
                descriptor.format = GraphicsFormat.R32_SFloat;
                descriptor.clearBuffer = false; descriptor.useMipMap = false; descriptor.autoGenerateMips = false;
                descriptor.filterMode = FilterMode.Point; descriptor.wrapMode = TextureWrapMode.Clamp;
                var packed = graph.CreateTexture(descriptor);
                using (var builder = graph.AddUnsafePass<Data>(name, out var data))
                {
                    data.Owner = owner; data.Generation = owner.Generation; data.Camera = camera; data.Color = source; data.Capture = packed;
                    data.DepthPacking = depthPacking;
                    data.TargetWidth = info.width; data.TargetHeight = info.height;
                    builder.UseTexture(source, AccessFlags.Read); builder.UseTexture(packed, AccessFlags.Write);
                    builder.AllowPassCulling(false); builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                    {
                        d.Owner.EnterCallback();
                        try
                        {
                            if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation)) return;
                            CopyCurrentEyes(context, d.Camera, d.Color, d.Capture, d.TargetWidth, d.TargetHeight, depth: true,
                                depthPacking: d.DepthPacking);
                        }
                        catch (NotSupportedException error) { d.Owner.InputLayoutRejected(error); throw; }
                        catch (Exception error) { if (!d.Owner.ContainOptionalInputFailure(error)) { d.Owner.Failed(error); throw; } }
                        finally { d.Owner.ExitCallback(); }
                    });
                }
                return packed;
            }

            private static void ValidateCurrentArrayDepth(RenderGraph graph, UniversalCameraData camera, TextureHandle depth, int width, int height)
                => UrpProjectedCameraDepth.ValidateRecording(graph, camera, depth, width, height, requireStereo: true);

            private static void ValidateCurrentArrayDepthExecution(UniversalCameraData camera, TextureHandle depth, TextureHandle color,
                TextureUVOrigin depthOrigin, TextureUVOrigin colorOrigin)
                => UrpProjectedCameraDepth.ValidateExecution(camera, depth, color, depthOrigin, colorOrigin, requireStereo: true);

            internal static void CopyCurrentEyes(UnsafeGraphContext context, UniversalCameraData camera,
                TextureHandle source, TextureHandle packed, int width, int height, bool depth = false, PreviewRawStereoDepth depthPacking = null)
            {
                RTHandle from = source, to = packed;
                if (from?.rt == null || to?.rt == null || from.rt.dimension != TextureDimension.Tex2DArray
                    || from.rt.volumeDepth != 2 || from.rt.antiAliasing != 1 || from.rt.width != width || from.rt.height != height
                    || !FullTextureAllocation(from, width, height)
                    || to.rt.dimension != TextureDimension.Tex2D
                    || to.rt.width != width * 2 || to.rt.height != height || to.rt.antiAliasing != 1
                    || !FullTextureAllocation(to, width * 2, height)
                    || !depth && ((SystemInfo.copyTextureSupport & CopyTextureSupport.DifferentTypes) == 0
                        || from.rt.graphicsFormat != to.rt.graphicsFormat || from.rt.graphicsFormat == GraphicsFormat.None
                        || context.GetTextureUVOrigin(in source) != context.GetTextureUVOrigin(in packed)))
                    throw new ShaderInputLayoutException("Packed stereo inputs require matching resolved native eye slices and Texture2D copy orientation."
                        + " Source=" + TextureShape(from?.rt) + "; target=" + TextureShape(to?.rt) + "; expected eye=" + width + "x" + height + ".");
                ValidateEyeViewports(camera, width, height);
                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                Material material = null; MaterialPropertyBlock properties = null; int pass = -1;
                if (depth)
                {
                    if (to.rt.graphicsFormat != GraphicsFormat.R32_SFloat || to.rt.depthStencilFormat != GraphicsFormat.None)
                        throw new ShaderInputLayoutException("Packed current depth requires an R32_SFloat color target without a depth/stencil attachment.");
                    if (depthPacking == null) throw new ShaderInputLayoutException("The owned raw stereo-depth packing service is unavailable.");
                    depthPacking.Validate();
                    material = depthPacking.Material; pass = depthPacking.PassIndex;
                    bool flipped = context.GetTextureUVOrigin(in source) != context.GetTextureUVOrigin(in packed);
                    properties = depthPacking.Properties;
                    properties.SetTexture("_BlitTexture", from.rt);
                    properties.SetVector("_BlitScaleBias", new Vector4(1, flipped ? -1 : 1, 0, flipped ? 1 : 0));
                }
                try
                {
                    if (depth)
                    {
                        command.SetRenderTarget(to.rt, 0, CubemapFace.Unknown, 0);
                        // The utility samples the explicit native slice and writes no stereo array index.
                        command.SetInstanceMultiplier(1);
                    }
                    for (int eye = 0; eye < 2; eye++)
                    {
                        int slice = camera.xr.GetTextureArraySlice(eye);
                        if (depth)
                        {
                            properties.SetFloat("_BlitTexArraySlice", slice);
                            command.SetViewport(new Rect(eye * width, 0, width, height));
                            // Retain this frame even if native command recording fails after taking the resource reference.
                            depthPacking.Queued();
                            command.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, properties);
                        }
                        else command.CopyTexture(from.rt, slice, 0, 0, 0, width, height, to.rt, 0, 0, eye * width, 0);
                    }
                }
                finally
                {
                    if (depth)
                    {
                        properties.Clear();
                        command.SetInstanceMultiplier((uint)camera.xr.viewCount);
                        command.SetViewport(camera.xr.GetViewport());
                    }
                }
            }

            internal static void ValidateEyeViewports(UniversalCameraData camera, int width, int height)
                => UrpProjectedCameraDepth.ValidateEyeViewports(camera, width, height);

            private static string TextureShape(RenderTexture texture)
                => !texture ? "unavailable" : texture.dimension + " " + texture.width + "x" + texture.height
                    + " hardwareScale=" + ScalableBufferManager.widthScaleFactor + "," + ScalableBufferManager.heightScaleFactor + " layers=" + texture.volumeDepth
                    + " samples=" + texture.antiAliasing + " format=" + texture.graphicsFormat;

            private static RTHandle CurrentScreenHeightTarget(UniversalCameraData camera, TextureHandle color, int width, int height,
                Rect recordedPixelRect, RenderTexture recordedCameraTarget)
            {
                RTHandle target = color;
                bool twoEye = camera.xr.enabled;
                if (width <= 1 || height <= 1 || !FullCurrentCameraAllocation(target, width, height)
                    || target.rt.dimension != (twoEye ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                    || target.rt.volumeDepth != (twoEye ? 2 : 1) || camera.camera.allowDynamicResolution
                    || camera.camera.targetTexture != recordedCameraTarget || !camera.camera.pixelRect.Equals(recordedPixelRect))
                    throw new ShaderInputLayoutException("Tessellation screen height requires its unchanged actual full camera attachment and viewport.");
                if (twoEye) ValidateEyeViewports(camera, width, height);
                else if (!camera.isDefaultViewport)
                    throw new ShaderInputLayoutException("Tessellation screen height requires the full current single-view camera viewport.");
                return target;
            }

            private static bool FullCurrentCameraAllocation(RTHandle texture, int width, int height)
                => UrpProjectedCameraDepth.FullCurrentCameraAllocation(texture, width, height);

            private static bool FullTextureAllocation(RTHandle texture, int width, int height)
                => texture != null && texture.rt && texture.rt.width == width && texture.rt.height == height
                    && (!texture.rt.useDynamicScale || ScalableBufferManager.widthScaleFactor == 1 && ScalableBufferManager.heightScaleFactor == 1)
                    && (!texture.useScaling || texture.rtHandleProperties.currentViewportSize == new Vector2Int(width, height));
        }
    }
}
