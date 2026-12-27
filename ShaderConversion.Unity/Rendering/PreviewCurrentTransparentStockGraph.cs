using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        internal void RequireNoManualTransparentForStock(Camera camera) => owner?.RequireNoManualTransparentForStock(camera);
        private CurrentStockInputs currentStockInputs;
        private CurrentStockSubmission currentStockSubmission;
        private sealed class CurrentStockFrame : ContextItem
        {
            internal int Frame = -1;
            internal long Generation;
            internal UniversalCameraData Camera;
            internal TextureHandle Color, Depth;
            // The graph's frame context owns these witnesses through both recorded callbacks.
            internal readonly List<PreviewMonoShaderRegistration.Draw> Draws = new List<PreviewMonoShaderRegistration.Draw>();
            internal readonly List<ScriptableRenderPass> Queue = new List<ScriptableRenderPass>();
            internal bool Held, InputsReady;
            internal void Validate(PreviewMonoShaderRuntime runtime, UniversalCameraData camera)
            {
                if (Frame != Time.frameCount || Generation != runtime.Generation || !ReferenceEquals(Camera, camera)
                    || !runtime.HasCurrentTransparentStock)
                    throw new NotSupportedException("Current transparent stock lost its exact frame, camera, generation or native lease.");
            }
            public override void Reset()
            { Frame = -1; Camera = null; Draws.Clear(); Queue.Clear(); Held = InputsReady = false; }
        }
        private sealed class CurrentStockInputs : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data { internal PreviewMonoShaderRuntime Runtime; internal CurrentStockFrame Frame; }
            internal CurrentStockInputs(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; renderPassEvent = PinnedCurrentTransparentStockScheduling.PreparationEvent; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null || !runtime.HasCurrentTransparentStock) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); var resources = frameData.Get<UniversalResourceData>();
                    if (!runtime.Authorize(camera.camera, camera.renderer, runtime.Generation))
                        throw new NotSupportedException("Current transparent stock lost its early actual-camera authority.");
                    var frame = frameData.GetOrCreate<CurrentStockFrame>();
                    runtime.ValidateCurrentStockQueue(feature.currentStockSubmission, frame.Frame == Time.frameCount ? null : frame.Queue, capture: true);
                    runtime.CurrentTransparentStockPartition.RequireReflectionProducer(runtime.CurrentStockRequiresReflectionInputs);
                    runtime.CurrentTransparentStockPartition.ValidateWholeTransparentFrame(frameData.Get<UniversalRenderingData>(), camera);
                    if (!resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid())
                        throw new NotSupportedException("The real transparent color/depth attachments are unavailable.");
                    PinnedCurrentTransparentStockExecution.RequireAvailable();
                    if (frame.Frame == Time.frameCount) throw new NotSupportedException("Transparent current inputs were recorded twice.");
                    frame.Frame = Time.frameCount; frame.Generation = runtime.Generation; frame.Camera = camera;
                    frame.Color = resources.activeColorTexture; frame.Depth = resources.activeDepthTexture;
                    runtime.PrepareCurrentStockInputs(camera, frame.Draws); frame.Held = runtime.CurrentStockHeldThisFrame;
                    runtime.OpenCurrentStockCamera();
                    foreach (var draw in frame.Draws)
                    {
                        try
                        {
                            draw.Bindings.PrepareCurrentTransparentStockMaterial();
                            draw.Bindings.CurrentForwardInputs.Record(camera, frameData.Get<UniversalLightData>(), frameData.Get<UniversalShadowData>());
                        }
                        catch (Exception failure) { frame.Held = true; runtime.HoldCurrentStock(failure, draw.Bindings); }
                    }
                    using (var builder = graph.AddUnsafePass<Data>("Current transparent stock: existing input uploads", out var data))
                    {
                        data.Runtime = runtime; data.Frame = frame;
                        builder.UseTexture(frame.Color, AccessFlags.Read); builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                        {
                            d.Runtime.EnterCallback();
                            try
                            {
                                d.Frame.Validate(d.Runtime, d.Frame.Camera);
                                if (d.Frame.Held || d.Runtime.CurrentStockHeldThisFrame) { d.Frame.Held = true; return; }
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Frame.Color) == TextureUVOrigin.BottomLeft;
                                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                                foreach (var draw in d.Frame.Draws)
                                {
                                    try { draw.Bindings.UploadCurrentTransparentStock(command, d.Frame.Camera, flipped); }
                                    catch (Exception failure) { d.Frame.Held = true; d.Runtime.HoldCurrentStock(failure, draw.Bindings); }
                                }
                                d.Frame.InputsReady = !d.Frame.Held;
                            }
                            // The ordinary native stock list remains scheduled. Owned failure
                            // never aborts the camera or suppresses its unowned transparency.
                            catch (Exception failure) { d.Frame.Held = true; d.Runtime.HoldCurrentStock(failure); }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                }
                catch (Exception failure) { runtime.CancelCurrentStockBeforeNativeList(failure); }
                finally { runtime.ExitCallback(); }
            }
        }
        private sealed class CurrentStockSubmission : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Runtime;
                internal CurrentStockFrame Frame;
                internal PreviewNativeStockCapturePartition.WholeTransparentLists Lists;
            }
            internal CurrentStockSubmission(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; renderPassEvent = RenderPassEvent.AfterRenderingTransparents; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null || !runtime.HasCurrentTransparentStock) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); var resources = frameData.Get<UniversalResourceData>();
                    var frame = frameData.GetOrCreate<CurrentStockFrame>(); frame.Validate(runtime, camera);
                    try
                    {
                        runtime.ValidateCurrentStockQueue(this, frame.Queue);
                        if (!frame.Color.Equals(resources.activeColorTexture) || !frame.Depth.Equals(resources.activeDepthTexture))
                            throw new NotSupportedException("A target swap interposed across the exact native transparent continuation.");
                    }
                    catch (Exception failure) { frame.Held = true; runtime.HoldCurrentStock(failure); }
                    // The original native 450 pass has already copied the pipeline's real
                    // transparent-shadow setting into this pass. Both lists use its exact
                    // filter, sorting, render state and current per-object flags.
                    runtime.CurrentTransparentStockPartition.RequireReflectionProducer(!frame.Held && runtime.CurrentStockRequiresReflectionInputs);
                    var lists = runtime.CurrentTransparentStockPartition.PrepareWholeTransparent(graph, frameData);
                    if (!lists.HasCurrent)
                    {
                        frame.Held = true;
                        if (lists.CurrentFailure != null) runtime.HoldCurrentStock(lists.CurrentFailure);
                    }
                    PinnedCurrentTransparentStockExecution.Configure(lists.CombinedData, resources, camera);
                    PinnedCurrentTransparentStockExecution.Configure(lists.OrdinaryData, resources, camera);
                    using (var builder = graph.AddRasterRenderPass<Data>("Current transparent stock: native conditional continuation", out var data))
                    {
                        data.Runtime = runtime; data.Frame = frame; data.Lists = lists;
                        PinnedCurrentTransparentStockExecution.UseResources(builder, resources);
                        builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.Write);
                        builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                        builder.UseRendererList(lists.Ordinary); builder.UseRendererList(lists.Errors);
                        if (lists.HasCurrent) { builder.UseRendererList(lists.Combined); builder.UseRendererList(lists.Current); }
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        if (camera.xr.enabled) builder.SetExtendedFeatureFlags(ExtendedFeatureFlags.MultiviewRenderRegionsCompatible);
                        builder.SetRenderFunc(static (Data d, RasterGraphContext context) =>
                        {
                            d.Runtime.EnterCallback(); bool current = !d.Frame.Held && d.Frame.InputsReady && !d.Runtime.CurrentStockHeldThisFrame, populated = false;
                            try
                            {
                                try
                                {
                                    d.Frame.Validate(d.Runtime, d.Frame.Camera);
                                    if (!d.Runtime.Authorize(d.Frame.Camera.camera, d.Frame.Camera.renderer, d.Frame.Generation))
                                        throw new NotSupportedException("Current stock lost its actual-camera authority before native submission.");
                                    current &= !d.Runtime.CurrentStockHeldThisFrame;
                                    if (current)
                                    {
                                        bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in d.Frame.Color) == TextureUVOrigin.BottomLeft;
                                        bool prepareCamera = true;
                                        foreach (var draw in d.Frame.Draws)
                                        {
                                            try
                                            {
                                                draw.Bindings.ValidateCurrentTransparentStockMaterial();
                                                draw.Bindings.CurrentForwardInputs.ValidateRaster(d.Frame.Camera, flipped);
                                                draw.Bindings.NativeReflectionInputs.PrepareRaster(context.cmd, d.Frame.Camera, flipped, prepareCamera);
                                                prepareCamera = false;
                                            }
                                            catch (Exception failure) { current = false; d.Runtime.HoldCurrentStock(failure, draw.Bindings); }
                                        }
                                        if (current) populated = d.Runtime.NativeRoleListPopulated(d.Lists.Current);
                                    }
                                }
                                catch (Exception failure) { current = false; d.Runtime.HoldCurrentStock(failure); }
                                // This callback is the pinned real native Render callback. On an
                                // owned-input failure it gets the original-tags-only native list;
                                // the full ordinary stock domain and its native globals still run.
                                PinnedCurrentTransparentStockExecution.Execute(current ? d.Lists.CombinedData : d.Lists.OrdinaryData, context);
                                if (current) foreach (var draw in d.Frame.Draws) draw.Bindings.Queued();
                                d.Runtime.CurrentStockExecuted(current, populated);
                            }
                            finally { d.Runtime.ExitCallback(); }
                        });
                    }
                }
                finally { runtime.ExitCallback(); }
            }
        }
    }
}
