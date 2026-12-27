using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    /// <summary>RenderGraph feature for legacy aliases, native ForwardBase routing and explicitly enabled owned unlit multipass draws.</summary>
    /// <remarks>Install normally on renderer data and call Bind, or use LegacyShaderRuntime.Attach for temporary runtime installation.
    /// The feature owns no assets, replacement shaders, or shader-name routing table. An unbound feature does nothing.</remarks>
    public sealed class LegacyShaderRendererFeature : ScriptableRendererFeature
    {
        private CompatibilityRuntime runtime;
        private LegacyPass opaque;
        private LegacyPass transparent;

        /// <summary>Binds one caller-owned runtime. Rebinding requires Unbind first.</summary>
        public void Bind(LegacyShaderRuntime value, Camera camera)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            BindCore(value.GetOrCreateCore(camera));
        }

        internal void BindCore(CompatibilityRuntime value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (runtime != null && runtime != value) throw new InvalidOperationException("Unbind the existing runtime first.");
            value.AddFeature(this); runtime = value; Create();
        }

        /// <summary>Unbinds the current runtime. Does not dispose the caller-owned runtime.</summary>
        /// <remarks>Use the creating thread outside rendering callbacks. An open or unknown experimental CPU scope rejects before changing the binding.
        /// Successful unbinding invalidates recorded pilot generations. It does not destroy the registration's private copy or prove GPU completion.</remarks>
        public void Unbind() { if (runtime != null) UnbindCore(runtime); }

        internal void UnbindCore(CompatibilityRuntime value)
        {
            if (runtime != value || runtime == null) return;
            runtime.RemoveFeature(this); runtime = null; opaque = null; transparent = null;
        }

        internal void RequireNoManualTransparentForStock(Camera camera) => runtime?.RequireNoManualTransparentForStock(camera);

        /// <inheritdoc/>
        public override void Create()
        {
            runtime?.Pilot?.InvalidateFeaturePasses();
            opaque = new LegacyPass(this, false);
            transparent = new LegacyPass(this, true);
        }

        /// <inheritdoc/>
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (runtime == null || !runtime.Matches(renderingData.cameraData.camera)) return;
            if (opaque == null || transparent == null) Create();
            if (runtime.Pilot != null) { renderer.EnqueuePass(opaque); return; }
            // Only actual depth consumers request production; requesting it before opaques would force an unproven prepass.
            transparent.ConfigureInput(runtime.RequiresDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None);
            renderer.EnqueuePass(opaque); renderer.EnqueuePass(transparent);
        }

        /// <inheritdoc/>
        public override void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData)
            => runtime?.Pilot?.PreCull(renderer, cameraData.camera);

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (runtime != null) UnbindCore(runtime);
            base.Dispose(disposing);
        }

        private sealed class LegacyPass : ScriptableRenderPass
        {
            private readonly LegacyShaderRendererFeature feature;
            private readonly bool transparent;
            private sealed class PassData
            {
                internal CompatibilityRuntime Runtime;
                internal UniversalCameraData Camera;
                internal UniversalLightData Lights;
                internal TextureHandle Color;
                internal UrpCameraDepthFrame SampledDepth;
                internal RendererListHandle Renderers;
                internal bool Draw;
                internal bool OwnedMultipass;
                internal bool Transparent;
                internal bool BackBuffer;
            }
            private sealed class PilotPassData
            {
                internal MonoToSpiPilot Pilot;
                internal LegacyShaderRendererFeature Feature;
                internal UniversalCameraData Camera;
                internal RenderGraph Graph;
                internal TextureHandle Color, Depth;
                internal RendererListHandle Renderers;
                internal long Generation, Epoch;
                internal bool BackBuffer;
            }

            internal LegacyPass(LegacyShaderRendererFeature feature, bool transparent)
            {
                this.feature = feature; this.transparent = transparent;
                renderPassEvent = (RenderPassEvent)((int)(transparent ? RenderPassEvent.BeforeRenderingTransparents : RenderPassEvent.BeforeRenderingOpaques) - 1);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.runtime;
                var camera = frameData.Get<UniversalCameraData>();
                if (runtime == null || !runtime.Matches(camera.camera)) return;
                if (runtime.Pilot != null) { if (!transparent) RecordPilot(runtime, graph, frameData, camera); return; }
                try
                {
                    if (!transparent) runtime.FrameStarted();
                    runtime.ValidatePartitions();
                    runtime.ValidateRetainedCameraFrame(camera.camera, frameData.Get<UniversalLightData>());
                    PinnedUrpContract.ValidateRenderer(camera.renderer, true);
                    runtime.ValidateOwnedMultipassScope(camera);
                    if (camera.xr.enabled && (!camera.xr.singlePassEnabled || camera.xr.viewCount != 2 || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2DArray || camera.cameraTargetDescriptor.volumeDepth != 2))
                        throw new NotSupportedException("XR support requires a two-eye single-pass Texture2DArray target. Multipass/double-wide are not supported.");
                    var resources = frameData.Get<UniversalResourceData>();
                    var color = resources.activeColorTexture;
                    var depth = resources.activeDepthTexture;
                    if (!color.IsValid() || !depth.IsValid()) throw new NotSupportedException("The camera's active color/depth attachments are unavailable.");
                    var sampledDepth = default(UrpCameraDepthFrame);
                    if (transparent && runtime.RequiresDepth)
                        sampledDepth = UrpCameraDepthFrame.Read(graph, camera, resources, Time.frameCount, runtime.RequiresProjectedDepth);
                    bool ownedMultipass = transparent && runtime.HasOwnedMultipass;
                    bool draw = runtime.HasForwardBase || ownedMultipass;
                    // RasterCommandBuffer deliberately omits uploads. Use the supported unsafe helper only for queued
                    // SetBufferData/constant-buffer binding, then use a real raster RendererList pass for drawing.
                    using (var builder = graph.AddUnsafePass<PassData>(transparent ? "Legacy shader compatibility: transparent bindings" : "Legacy shader compatibility: camera bindings", out var bindings))
                    {
                        bindings.Runtime = runtime; bindings.Camera = camera; bindings.Lights = frameData.Get<UniversalLightData>(); bindings.Color = color;
                        bindings.Transparent = transparent; bindings.SampledDepth = sampledDepth; bindings.Draw = draw;
                        builder.UseTexture(color, AccessFlags.Read);
                        if (sampledDepth.IsValid)
                        {
                            builder.UseTexture(sampledDepth.Texture, AccessFlags.Read);
                            builder.SetGlobalTextureAfterPass(sampledDepth.Texture, UrpCameraDepthFrame.TextureId);
                        }
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                        {
                            try
                            {
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in pass.Color) == TextureUVOrigin.BottomLeft;
                                pass.Runtime.ValidateRetainedCameraFrame(pass.Camera.camera, pass.Lights);
                                var commands = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                                pass.Runtime.Bind(commands, pass.Camera, flipped);
                                if (pass.SampledDepth.IsValid)
                                {
                                    pass.SampledDepth.ValidateExecution(pass.Camera, Time.frameCount,
                                        context.GetTextureUVOrigin(in pass.SampledDepth.Texture), context.GetTextureUVOrigin(in pass.Color));
                                    pass.SampledDepth.Bind(commands, pass.Camera, Time.frameCount);
                                }
                                if (pass.Transparent)
                                    pass.Runtime.Status.DepthDescriptor = pass.SampledDepth.IsValid ? pass.SampledDepth.Snapshot() : null;
                                if (!pass.Draw) pass.Runtime.FrameExecuted(pass.Transparent);
                            }
                            catch (Exception error) { pass.Runtime.FrameFailed(error); throw; }
                        });
                    }
                    if (!draw) return;
                    using (var builder = graph.AddRasterRenderPass<PassData>(transparent ? "Legacy shader compatibility: transparents" : "Legacy shader compatibility: camera / opaques", out var data))
                    {
                        data.Runtime = runtime; data.Camera = camera; data.Lights = frameData.Get<UniversalLightData>(); data.Color = color;
                        data.Transparent = transparent; data.SampledDepth = sampledDepth; data.Draw = runtime.HasForwardBase; data.OwnedMultipass = ownedMultipass; data.BackBuffer = resources.isActiveTargetBackBuffer;
                        // ReadWrite preserves existing camera pixels and the authored shader's depth/blend state.
                        builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                        builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                        if (sampledDepth.IsValid) builder.UseTexture(sampledDepth.Texture, AccessFlags.Read);
                        if (data.Draw)
                        {
                            var rendering = frameData.Get<UniversalRenderingData>();
                            var lights = frameData.Get<UniversalLightData>();
                            var settings = runtime.CreateForwardBaseDrawingSettings(rendering, camera, lights,
                                transparent ? SortingCriteria.CommonTransparent : camera.defaultOpaqueSortFlags);
                            settings = runtime.PrepareNativePerObject(settings, rendering);
                            var filter = new FilteringSettings(transparent ? RenderQueueRange.transparent : RenderQueueRange.opaque, -1, runtime.ReservedRenderingLayerMask);
                            var parameters = new RendererListParams(rendering.cullResults, settings, filter);
                            data.Renderers = graph.CreateRendererList(parameters);
                            builder.UseRendererList(data.Renderers);
                        }
                        builder.AllowGlobalStateModification(true);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                        {
                            try
                            {
                                if (pass.SampledDepth.IsValid) pass.SampledDepth.Bind(context.cmd, pass.Camera, Time.frameCount);
                                pass.Runtime.ValidateRetainedCameraFrame(pass.Camera.camera, pass.Lights);
                                if (pass.Draw)
                                {
                                    // Check at execution, not just graph recording: probes, overrides
                                    // and native resources may have changed since registration.
                                    pass.Runtime.ValidateNativePerObject(pass.Transparent);
                                    pass.Runtime.ValidatePartitions();
                                    // The native RendererList inherits URP's XR single-pass state and per-object data.
                                    // Do not issue DrawRenderer with an invented instance/eye index or override source states.
                                    if (pass.Camera.xr.enabled && pass.BackBuffer)
                                        context.cmd.SetViewport(pass.Camera.xr.GetViewport());
                                    context.cmd.DrawRendererList(pass.Renderers);
                                    pass.Runtime.RecordForwardBaseSubmission(pass.Transparent);
                                }
                                if (pass.OwnedMultipass) pass.Runtime.DrawOwnedMultipass(context.cmd, pass.Camera);
                                pass.Runtime.FrameExecuted(pass.Transparent);
                            }
                            catch (Exception error) { pass.Runtime.FrameFailed(error); throw; }
                        });
                    }
                }
                catch (Exception error) { runtime.FrameFailed(error); throw; }
            }

            private void RecordPilot(CompatibilityRuntime runtime, RenderGraph graph, ContextContainer frameData, UniversalCameraData camera)
            {
                var pilot = runtime.Pilot;
                pilot.EnterGraphCallback();
                try
                {
                    var resources = frameData.Get<UniversalResourceData>();
                    var color = resources.activeColorTexture; var depth = resources.activeDepthTexture;
                    long generation = pilot.Generation, epoch = pilot.Epoch;
                    if (!pilot.TryAuthorize(feature, camera, graph, color, depth, generation, epoch)) return;
                    var rendering = frameData.Get<UniversalRenderingData>(); var lights = frameData.Get<UniversalLightData>();
                    var settings = RenderingUtils.CreateDrawingSettings(pilot.ForwardBaseTag, rendering, camera, lights, camera.defaultOpaqueSortFlags);
                    settings.overrideMaterial = pilot.DrawLocalCopy; settings.overrideMaterialPassIndex = 0;
                    settings.enableDynamicBatching = false; settings.enableInstancing = false; settings.perObjectData = PerObjectData.None;
                    var parameters = new RendererListParams(rendering.cullResults, settings,
                        new FilteringSettings(RenderQueueRange.opaque, -1, runtime.ReservedRenderingLayerMask));
                    using (var builder = graph.AddRasterRenderPass<PilotPassData>("Experimental original MONO: draw-local SPI ForwardBase", out var data))
                    {
                        data.Pilot = pilot; data.Feature = feature; data.Camera = camera; data.Graph = graph;
                        data.Color = color; data.Depth = depth; data.Generation = generation; data.Epoch = epoch; data.BackBuffer = resources.isActiveTargetBackBuffer;
                        data.Renderers = graph.CreateRendererList(parameters);
                        builder.UseRendererList(data.Renderers);
                        builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite); builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                        builder.AllowPassCulling(false); builder.AllowGlobalStateModification(true);
                        builder.SetRenderFunc((PilotPassData pass, RasterGraphContext context) =>
                        {
                            pass.Pilot.EnterGraphCallback();
                            try
                            {
                                // Check generation before any copy access or queued draw, including feature unbind/recreate.
                                if (!pass.Pilot.TryAuthorize(pass.Feature, pass.Camera, pass.Graph, pass.Color, pass.Depth, pass.Generation, pass.Epoch)) return;
                                if (pass.BackBuffer) context.cmd.SetViewport(pass.Camera.xr.GetViewport());
                                context.cmd.DrawRendererList(pass.Renderers);
                                pass.Pilot.Queued();
                            }
                            catch (Exception failure) { pass.Pilot.Fail(failure); throw; }
                            finally { pass.Pilot.ExitGraphCallback(); }
                        });
                    }
                }
                catch (Exception failure) { pilot.Fail(failure); throw; }
                finally { pilot.ExitGraphCallback(); }
            }

        }
    }
}
