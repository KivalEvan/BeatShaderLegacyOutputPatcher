using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

// The asset owns its replacement material. Only the camera's graph owns the rendered image.
internal sealed class PackedDepthNormalsPass : IDisposable
{
    internal const string ShaderName = "Hidden/Internal-DepthNormalsTexture";
    internal const string BindingName = "_CameraDepthNormalsTexture";
    internal const string TexelSizeName = BindingName + "_TexelSize";

    private const string PassName = "Legacy packed depth normals";
    private static readonly ShaderTagId Unlit = new("SRPDefaultUnlit");
    private static readonly ShaderTagId Forward = new("UniversalForward");
    private static readonly ShaderTagId ForwardOnly = new("UniversalForwardOnly");

    private readonly Shader _shader;
    private readonly (string Material, int Pass)[] _addresses;
    private readonly HashSet<(Material Material, int Pass)> _readers = new();
    private readonly int _opaqueLayers;
    private Material? _replacement;

    private sealed class DrawData { internal RendererListHandle Opaques; }

    private sealed class Output : ContextItem
    {
        internal TextureHandle Image, Attachment;
        internal Shader? Shader;
        internal int Layers;
        public override void Reset()
        {
            Image = Attachment = default;
            Shader = null;
            Layers = 0;
        }
    }

    internal PackedDepthNormalsPass(Shader shader, (string Material, int Pass)[] addresses, int opaqueLayers)
    {
        _shader = shader;
        _addresses = addresses;
        _opaqueLayers = opaqueLayers;
    }

    internal bool Ready => _replacement != null;

    internal void Activate()
    {
        if (_replacement == null && _readers.Count != 0)
            _replacement = CoreUtils.CreateEngineMaterial(_shader);
    }

    public void Dispose()
    {
        _readers.Clear();
        CoreUtils.Destroy(_replacement);
        _replacement = null;
    }

    internal void Register(string address, Material material)
    {
        foreach (var reader in _addresses)
            if (string.Equals(reader.Material, address, StringComparison.Ordinal) && (uint)reader.Pass < (uint)material.passCount)
                _readers.Add((material, reader.Pass));
    }

    internal bool Reads(Material material, int pass) => _readers.Contains((material, Math.Max(pass, 0)));

    internal TextureHandle Record(RenderGraph graph, ContextContainer frame, UniversalCameraData camera, TextureHandle attachment)
    {
        if (_replacement == null || !attachment.IsValid()) return default;
        var output = frame.GetOrCreate<Output>();
        if (output.Image.IsValid() && output.Attachment.Equals(attachment) &&
            output.Shader == _shader && output.Layers == _opaqueLayers)
            return output.Image;

        var desc = graph.GetTextureDesc(attachment);
        var size = graph.GetRenderTargetInfo(attachment);
        var target = camera.cameraTargetDescriptor;
        if (desc.dimension != TextureDimension.Tex2DArray || size.volumeDepth != 2 ||
            size.width != target.width || size.height != target.height || desc.depthBufferBits == DepthBits.None)
            return default;

        desc.name = "Legacy packed normals depth test";
        desc.msaaSamples = MSAASamples.None;
        desc.bindTextureMS = false;
        desc.clearBuffer = true;
        desc.memoryless = RenderTextureMemoryless.None;
        var depth = graph.CreateTexture(desc);

        desc.name = PassName;
        desc.colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
        desc.clearColor = new Color(0.5f, 0.5f, 1f, 1f);
        desc.filterMode = FilterMode.Point;
        desc.wrapMode = TextureWrapMode.Clamp;
        desc.discardBuffer = false;
        var image = graph.CreateTexture(desc);

        var rendering = frame.Get<UniversalRenderingData>();
        var settings = RenderingUtils.CreateDrawingSettings(Unlit, rendering, camera,
            frame.Get<UniversalLightData>(), camera.defaultOpaqueSortFlags);
        settings.SetShaderPassName(1, Forward);
        settings.SetShaderPassName(2, ForwardOnly);
        settings.overrideMaterial = _replacement;
        settings.overrideMaterialPassIndex = 0;
        settings.enableDynamicBatching = false;
        settings.enableInstancing = false;
        settings.perObjectData = PerObjectData.None;
        var filter = new FilteringSettings(RenderQueueRange.opaque, _opaqueLayers);

        using var pass = graph.AddRasterRenderPass<DrawData>(PassName, out var data);
        data.Opaques = graph.CreateRendererList(new RendererListParams(rendering.cullResults, settings, filter));
        pass.UseRendererList(data.Opaques);
        pass.SetRenderAttachment(image, 0, AccessFlags.Write);
        pass.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
        pass.SetRenderFunc<DrawData>(static (d, ctx) => ctx.cmd.DrawRendererList(d.Opaques));
        output.Attachment = attachment;
        output.Shader = _shader;
        output.Layers = _opaqueLayers;
        output.Image = image;
        return image;
    }
}
