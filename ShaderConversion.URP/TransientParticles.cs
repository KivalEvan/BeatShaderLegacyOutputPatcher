using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using ShaderConversion;

namespace ShaderConversion.URP;

internal sealed partial class LegacySceneColor
{
    private readonly int? _particleColor;
    private readonly int _particleLayers;
    private static readonly ShaderTagId ParticlePass = new(StereoBlitResult.AfterTransparentColorLightMode);

    internal static bool SupportsPublishedColor => PublishedGraphTexture.Supported;
    private readonly Func<int?>? _publishedColor;

    private sealed class ParticleDraw
    {
        internal RendererListHandle Readers;
        internal TextureHandle Source;
        internal int Binding;
    }

    // Run immediately before retiring the ordinary aliases. Use an existing
    // camera-local grab only if this graph published it. A live graphics setting
    // change can remove the native producer after the bundle was prepared.
    private void DrawParticles(RenderGraph graph, ContextContainer frame, UniversalResourceData resources,
        TextureHandle fallback, int binding, int layers)
    {
        var scope = frame.GetOrCreate<StereoSceneInputs.ScenePasses>();
        if (scope.Particles) return;
        scope.Particles = true;
        var camera = frame.Get<UniversalCameraData>();
        var color = resources.activeColorTexture;
        var depth = resources.activeDepthTexture;
        var descriptor = camera.cameraTargetDescriptor;
        var handle = default(TextureHandle);
        if (!resources.isActiveTargetBackBuffer && SupportsPublishedColor && _publishedColor?.Invoke() is int property)
        {
            var candidate = PublishedGraphTexture.Read(graph, property);
            if (candidate.IsValid() && !candidate.Equals(color))
            {
                var size = graph.GetRenderTargetInfo(candidate);
                var desc = graph.GetTextureDesc(candidate);
                if (size.width == descriptor.width && size.height == descriptor.height && size.volumeDepth == 2 &&
                    size.msaaSamples == 1 && desc.dimension == TextureDimension.Tex2DArray && !desc.bindTextureMS)
                    handle = candidate;
            }
        }
        if (!handle.IsValid())
        {
            // Keep the composited background when the built-in producer disappears.
            // Never read a back buffer or feed the active target back into itself.
            if (!resources.isActiveTargetBackBuffer && descriptor.dimension == TextureDimension.Tex2DArray &&
                descriptor.volumeDepth == 2 && !descriptor.bindMS)
            {
                descriptor.depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None;
                descriptor.depthBufferBits = 0;
                descriptor.msaaSamples = 1;
                handle = UniversalRenderer.CreateRenderGraphTexture(graph, descriptor, "Legacy particle color", false, FilterMode.Bilinear);
                graph.AddBlitPass(color, handle, Vector2.one, Vector2.zero, passName: "Legacy particle color copy");
            }
            else handle = fallback;
        }
        var rendering = frame.Get<UniversalRenderingData>();
        var settings = RenderingUtils.CreateDrawingSettings(ParticlePass, rendering, camera,
            frame.Get<UniversalLightData>(), SortingCriteria.CommonTransparent);
        var filter = new FilteringSettings(RenderQueueRange.transparent, layers);
        using var pass = graph.AddRasterRenderPass<ParticleDraw>("Legacy composed particle color", out var draw);
        draw.Readers = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
        draw.Source = handle;
        draw.Binding = binding;
        pass.UseRendererList(draw.Readers);
        pass.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
        pass.SetRenderAttachmentDepth(depth, AccessFlags.Read);
        pass.UseTexture(handle, AccessFlags.Read);
        pass.AllowGlobalStateModification(true);
        pass.SetRenderFunc<ParticleDraw>(static (data, ctx) =>
        {
            ctx.cmd.SetGlobalTexture(data.Binding, data.Source);
            ctx.cmd.DrawRendererList(data.Readers);
        });
    }
}
