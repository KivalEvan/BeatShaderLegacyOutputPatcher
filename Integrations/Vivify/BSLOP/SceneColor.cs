using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Vivify.PostProcessing;

// Named pre-transparent captures use a shared URP opaque-color source.
internal sealed class LegacySceneColor : IDisposable
{
    private readonly AliasPass _open, _close;
    private readonly int[] _ids, _sizeIds;
    private bool _unavailableLogged;
    private Texture2DArray? _neutral;
    private RTHandle? _handle;

    internal LegacySceneColor(string[] names, string[] sizeNames, bool requiresDepth)
    {
        _ids = new int[names.Length];
        for (int i = 0; i < names.Length; ++i) _ids[i] = Shader.PropertyToID(names[i]);
        _sizeIds = new int[sizeNames.Length];
        for (int i = 0; i < sizeNames.Length; ++i) _sizeIds[i] = Shader.PropertyToID(sizeNames[i]);
        _open = new AliasPass(this, true, requiresDepth);
        _close = new AliasPass(this, false, false);
    }

    // The pipeline can import the default XR black handle before TextureXR initialized it.
    // Share a map-owned, non-renderable neutral array across cameras.
    internal void Activate()
    {
        if (_handle != null) return;
        var texture = new Texture2DArray(1, 1, 2, TextureFormat.RGBA32, false, true)
        {
            name = "Legacy scene color retirement", hideFlags = HideFlags.HideAndDontSave
        };
        try
        {
            var black = new[] { Color.black };
            texture.SetPixels(black, 0);
            texture.SetPixels(black, 1);
            texture.Apply(false, true);
            _handle = RTHandles.Alloc(texture);
            _neutral = texture;
        }
        catch
        {
            UnityEngine.Object.Destroy(texture);
            throw;
        }
    }

    public void Dispose()
    {
        if (_handle == null) return;
        foreach (int id in _ids) Shader.SetGlobalTexture(id, null);
        foreach (int id in _sizeIds) Shader.SetGlobalVector(id, Vector4.zero);
        _handle.Release();
        _handle = null;
        UnityEngine.Object.Destroy(_neutral);
        _neutral = null;
    }

    internal void Enqueue(ScriptableRenderer renderer)
    {
        renderer.EnqueuePass(_open);
        renderer.EnqueuePass(_close);
    }

    private sealed class AliasPass : ScriptableRenderPass
    {
        private readonly LegacySceneColor _parent;
        private readonly bool _begin;

        public AliasPass(LegacySceneColor parent, bool begin, bool requiresDepth)
        {
            _parent = parent;
            _begin = begin;
            // URP 17 makes its opaque copy between the skybox and transparent pass ranges.
            renderPassEvent = begin ? RenderPassEvent.BeforeRenderingTransparents : RenderPassEvent.AfterRenderingTransparents + 1;
            if (begin) ConfigureInput(ScriptableRenderPassInput.Color |
                (requiresDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None));
        }

        private sealed class Data
        {
            public int[] SizeIds = null!;
            public Vector4 TexelSize;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var neutral = _parent._handle;
            if (neutral == null) return;
            var resources = frameData.Get<UniversalResourceData>();
            TextureHandle source = resources.cameraOpaqueTexture;
            if (!source.IsValid() || source.Equals(resources.activeColorTexture))
            {
                WarnUnavailable("[SceneColor] No distinct URP opaque texture");
                return;
            }
            var descriptor = graph.GetTextureDesc(source);
            var size = graph.GetRenderTargetInfo(source);
            if (descriptor.dimension != TextureDimension.Tex2DArray || size.volumeDepth != 2 || size.msaaSamples != 1 ||
                descriptor.bindTextureMS || size.width < 2 || size.height < 2)
            {
                WarnUnavailable("[SceneColor] Incompatible opaque descriptor");
                return;
            }
            using var builder = graph.AddUnsafePass<Data>(_begin ? "Legacy color: publish" : "Legacy color: retire", out var data);
            data.SizeIds = _parent._sizeIds;
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            // Declare the read on both sides to keep this exact graph-owned image alive
            // over the complete transparent draw interval, including external draws.
            builder.UseTexture(source, AccessFlags.Read);
            // The shipped render graph rejects null global handles. Retire to a
            // dimension-matched neutral resource before the camera copy expires.
            TextureHandle published = _begin ? source : graph.ImportTexture(neutral);
            if (!_begin) builder.UseTexture(published, AccessFlags.Read);
            if (_parent._sizeIds.Length != 0)
                data.TexelSize = _begin ? new Vector4(1f / size.width, 1f / size.height, size.width, size.height) : Vector4.one;
            foreach (int id in _parent._ids) builder.SetGlobalTextureAfterPass(published, id);
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                if (d.SizeIds.Length == 0) return;
                var commands = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                foreach (int id in d.SizeIds) commands.SetGlobalVector(id, d.TexelSize);
            });
        }

        private void WarnUnavailable(string message)
        {
            if (!_begin || _parent._unavailableLogged) return;
            _parent._unavailableLogged = true;
            Debug.LogWarning(message);
        }
    }
}
