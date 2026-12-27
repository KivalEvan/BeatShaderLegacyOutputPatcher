using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        private sealed partial class Pass
        {
            internal static void CopyCurrentArrayEyes(UnsafeGraphContext context, UniversalCameraData camera,
                TextureHandle source, TextureHandle capture, int width, int height)
            {
                RTHandle from = source, to = capture;
                if (!camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2
                    || !from?.rt || !to?.rt || from.rt == to.rt
                    || from.rt.dimension != TextureDimension.Tex2DArray || to.rt.dimension != TextureDimension.Tex2DArray
                    || from.rt.volumeDepth != 2 || to.rt.volumeDepth != 2 || from.rt.antiAliasing != 1 || to.rt.antiAliasing != 1
                    || from.rt.useMipMap || to.rt.useMipMap || from.rt.enableRandomWrite || to.rt.enableRandomWrite
                    || from.rt.graphicsFormat != to.rt.graphicsFormat || from.rt.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.None
                    || from.rt.depthStencilFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None
                    || to.rt.depthStencilFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None
                    || !FullCurrentCameraAllocation(from, width, height) || !FullCurrentCameraAllocation(to, width, height)
                    || context.GetTextureUVOrigin(in source) != context.GetTextureUVOrigin(in capture)
                    || camera.camera.allowDynamicResolution || (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0)
                    throw new ShaderInputLayoutException("Paired array capture requires matching full-eye resolved color allocations, exact format/origin and native physical slices; no packed projection or alternate eye target is supplied.");
                ValidateEyeViewports(camera, width, height);
                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                command.CopyTexture(from.rt, 0, 0, to.rt, 0, 0);
                command.CopyTexture(from.rt, 1, 0, to.rt, 1, 0);
            }

            private static PreviewNativeRoleTexture RetainNativeRoleDepth(RenderGraph graph, PreviewMonoShaderRuntime owner,
                UniversalCameraData camera, TextureHandle source, string key, List<PreviewMonoShaderRegistration.Draw> draws,
                bool array, out TextureHandle retained)
            {
                if (!source.IsValid()) throw new NotSupportedException("Native role depth has no current graph source.");
                var info = graph.GetRenderTargetInfo(source); var descriptor = graph.GetTextureDesc(source);
                if (info.msaaSamples != 1 || descriptor.bindTextureMS || descriptor.useMipMap)
                    throw new NotSupportedException("Native role depth requires an exact resolved unmipped source allocation.");
                PreviewNativeRoleTexture resource;
                using (ListPool<PreviewMonoBindings>.Get(out var users))
                {
                    foreach (var draw in draws)
                        if (draw.NativeParticleRole && draw.Bindings.RequiresCurrentSpsDepth
                            && draw.Bindings.RequiresCurrentCameraArrayDepth == array)
                            users.Add(draw.Bindings);
                    resource = owner.AcquireNativeRoleTexture(new NativeRoleKey(key), info.width, info.height, info.format,
                        descriptor.dimension, info.volumeDepth, descriptor.filterMode, users, descriptor.wrapMode);
                }
                retained = graph.ImportTexture(resource.Handle);
                using (var copy = graph.AddUnsafePass<Data>("Controlled native role depth identity", out var data))
                {
                    data.Owner = owner; data.Camera = camera; data.Generation = owner.Generation; data.Color = source; data.Capture = retained;
                    copy.UseTexture(source, AccessFlags.Read); copy.UseTexture(retained, AccessFlags.Write); copy.AllowPassCulling(false);
                    copy.SetRenderFunc(static (Data d, UnsafeGraphContext context) =>
                    {
                        d.Owner.EnterCallback();
                        try
                        {
                            if (!d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation)) return;
                            RTHandle from = d.Color, to = d.Capture;
                            if (!from?.rt || !to?.rt || from.rt.width != to.rt.width || from.rt.height != to.rt.height
                                || from.rt.volumeDepth != to.rt.volumeDepth || from.rt.dimension != to.rt.dimension
                                || from.rt.graphicsFormat != to.rt.graphicsFormat || from.rt.depthStencilFormat != to.rt.depthStencilFormat
                                || from.rt.filterMode != to.rt.filterMode || from.rt.wrapMode != to.rt.wrapMode
                                || from.rt.antiAliasing != 1 || to.rt.antiAliasing != 1
                                || !FullTextureAllocation(from, from.rt.width, from.rt.height)
                                || !FullTextureAllocation(to, to.rt.width, to.rt.height)
                                || context.GetTextureUVOrigin(in d.Color) != context.GetTextureUVOrigin(in d.Capture)
                                || (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0)
                                throw new NotSupportedException("Native role depth identity copy changed format, full allocation, slices or UV origin; no converted/fallback depth is supplied.");
                            CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).CopyTexture(from.rt, to.rt);
                        }
                        catch (Exception error) { d.Owner.Failed(error); throw; }
                        finally { d.Owner.ExitCallback(); }
                    });
                }
                return resource;
            }
        }
    }
}
