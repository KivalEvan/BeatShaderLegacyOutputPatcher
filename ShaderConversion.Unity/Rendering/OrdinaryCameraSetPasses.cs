using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using CameraSet = ShaderConversion.Unity.LegacyShaderRuntimeHost.CameraSet;
using CameraExecution = ShaderConversion.Unity.LegacyShaderRuntimeHost.CameraSet.CameraExecution;

namespace ShaderConversion.Unity
{
    internal sealed class OrdinaryCameraSetPasses : IShaderCameraPasses
    {
        private readonly CameraSet owner;
        private readonly Camera camera;
        private readonly CameraPass opaque, transparent;
        public ShaderCameraPassOrder Order => ShaderCameraPassOrder.Ordinary;
        internal OrdinaryCameraSetPasses(CameraSet owner, Camera camera)
        {
            this.owner = owner; this.camera = camera;
            opaque = new CameraPass(this, false); transparent = new CameraPass(this, true);
        }
        public void PreCull(ScriptableRenderer renderer, in CameraData cameraData)
            => owner.PreCull(renderer, in cameraData);
        public void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (renderingData.cameraData.camera != camera || !owner.Current(camera, renderer).IsValid) return;
            transparent.ConfigureInput(owner.RequiresDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None);
            renderer.EnqueuePass(opaque); renderer.EnqueuePass(transparent);
        }
        public void CaptureQueue(ScriptableRenderer renderer, LegacyCameraSetRendererFeature dispatcher) { }

        private sealed class CameraPass : ScriptableRenderPass
        {
            private readonly OrdinaryCameraSetPasses feature;
            private readonly bool transparent;
            private sealed class PassData
            {
                internal CameraSet Owner;
                internal CameraExecution Execution;
                internal UniversalCameraData Camera;
                internal TextureHandle Color;
                internal UrpCameraDepthFrame SampledDepth;
                internal RendererListHandle Renderers, Shells;
                internal bool Draw, Transparent, BackBuffer;
            }
            internal CameraPass(OrdinaryCameraSetPasses feature, bool transparent)
            {
                this.feature = feature; this.transparent = transparent;
                renderPassEvent = (RenderPassEvent)((int)(transparent ? RenderPassEvent.BeforeRenderingTransparents : RenderPassEvent.BeforeRenderingOpaques) - 1);
            }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var owner = feature.owner;
                var camera = frameData.Get<UniversalCameraData>();
                if (camera.camera != feature.camera) return;
                var execution = owner.Current(camera.camera, camera.renderer);
                if (!owner.Authorize(execution)) return;
                try
                {
                    owner.RecordPhase(execution, transparent);
                    var resources = frameData.Get<UniversalResourceData>();
                    var color = resources.activeColorTexture; var depth = resources.activeDepthTexture;
                    if (!color.IsValid() || !depth.IsValid()) throw new NotSupportedException("This camera has no live color/depth attachments.");
                    var sampledDepth = default(UrpCameraDepthFrame);
                    if (transparent && owner.RequiresDepth)
                        sampledDepth = UrpCameraDepthFrame.Read(graph, camera, resources, execution.Token);
                    bool draw = owner.HasForwardBase;
                    using (var builder = graph.AddUnsafePass<PassData>(transparent ? "Camera-set transparent inputs" : "Camera-set opaque inputs", out var data))
                    {
                        data.Owner = owner; data.Execution = execution; data.Camera = camera; data.Color = color;
                        data.Transparent = transparent; data.SampledDepth = sampledDepth; data.Draw = draw;
                        builder.UseTexture(color, AccessFlags.Read);
                        if (sampledDepth.IsValid)
                        {
                            builder.UseTexture(sampledDepth.Texture, AccessFlags.Read);
                            builder.SetGlobalTextureAfterPass(sampledDepth.Texture, UrpCameraDepthFrame.TextureId);
                        }
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                        {
                            if (!pass.Owner.Authorize(pass.Execution)) return;
                            try
                            {
                                bool flipped = SystemInfo.graphicsUVStartsAtTop && context.GetTextureUVOrigin(in pass.Color) == TextureUVOrigin.BottomLeft;
                                pass.Owner.Bind(pass.Execution, CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), pass.Camera, flipped);
                                if (pass.SampledDepth.IsValid) pass.SampledDepth.Bind(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), pass.Camera, pass.Execution.Token);
                                if (pass.Transparent)
                                    pass.Execution.Context.Depth = pass.SampledDepth.IsValid ? pass.SampledDepth.Snapshot() : null;
                                if (!pass.Draw) pass.Owner.CompletePhase(pass.Execution, pass.Transparent);
                            }
                            catch (Exception error) { pass.Owner.Fail(pass.Execution, error); }
                        });
                    }
                    if (!draw) return;
                    using (var builder = graph.AddRasterRenderPass<PassData>(transparent ? "Camera-set transparents" : "Camera-set opaques", out var data))
                    {
                        data.Owner = owner; data.Execution = execution; data.Camera = camera; data.Color = color;
                        data.SampledDepth = sampledDepth; data.Transparent = transparent; data.BackBuffer = resources.isActiveTargetBackBuffer;
                        builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                        builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                        if (sampledDepth.IsValid) builder.UseTexture(sampledDepth.Texture, AccessFlags.Read);
                        var rendering = frameData.Get<UniversalRenderingData>();
                        var lights = frameData.Get<UniversalLightData>();
                        var settings = RenderingUtils.CreateDrawingSettings(owner.PassTags[0], rendering, camera, lights,
                            transparent ? SortingCriteria.CommonTransparent : camera.defaultOpaqueSortFlags);
                        settings = owner.PrepareNativePerObject(settings, rendering);
                        var filter = new FilteringSettings(transparent ? RenderQueueRange.transparent : RenderQueueRange.opaque, -1, owner.RenderingLayerBit);
                        data.Renderers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
                        builder.UseRendererList(data.Renderers);
                        data.Shells = default;
                        if (owner.HasOrdinaryShell)
                        {
                            // Both lists use the same culling, queue and target. Separate selections
                            // prevent either pass from winning a first-match lookup over the other.
                            settings.SetShaderPassName(0, owner.PassTags[1]);
                            data.Shells = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
                            builder.UseRendererList(data.Shells);
                        }
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                        {
                            if (!pass.Owner.Authorize(pass.Execution)) return;
                            try
                            {
                                pass.Owner.ValidateNativePerObject(pass.Execution, pass.Transparent);
                                if (pass.SampledDepth.IsValid) pass.SampledDepth.Bind(context.cmd, pass.Camera, pass.Execution.Token);
                                if (pass.Camera.xr.enabled && pass.BackBuffer) context.cmd.SetViewport(pass.Camera.xr.GetViewport());
                                context.cmd.DrawRendererList(pass.Renderers);
                                if (pass.Shells.IsValid()) context.cmd.DrawRendererList(pass.Shells);
                                pass.Owner.CompletePhase(pass.Execution, pass.Transparent);
                            }
                            catch (Exception error) { pass.Owner.Fail(pass.Execution, error); }
                        });
                    }
                }
                catch (Exception error) { owner.Fail(execution, error); }
            }
        }
    }
}
