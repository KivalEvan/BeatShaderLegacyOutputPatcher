using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.URP;

// Named pre-transparent captures use a shared URP opaque-color source.
internal sealed partial class LegacySceneColor : IDisposable
{
    private readonly AliasPass _open, _close;
    private readonly int[] _ids, _sizeIds;
    private bool _unavailableLogged;
    private static readonly List<LegacySceneColor> Active = new();
    private static Texture2DArray? _neutral;
    private static RTHandle? _handle;
    private bool _active;
    private readonly bool _ordered;
    private readonly int? _opaqueLayers;

    internal LegacySceneColor(string[] names, string[] sizeNames, string? particleColor, int particleLayers, Func<int?>? publishedColor, bool requiresDepth, bool ordered, int? opaqueLayers)
    {
        _ids = new int[names.Length];
        for (int i = 0; i < names.Length; ++i) _ids[i] = Shader.PropertyToID(names[i]);
        _sizeIds = new int[sizeNames.Length];
        for (int i = 0; i < sizeNames.Length; ++i) _sizeIds[i] = Shader.PropertyToID(sizeNames[i]);
        _particleLayers = particleLayers;
        _opaqueLayers = opaqueLayers;
        _ordered = ordered;
        _publishedColor = publishedColor;
        if (particleColor != null) _particleColor = Shader.PropertyToID(particleColor);
        _open = new AliasPass(this, true, requiresDepth);
        _close = new AliasPass(this, false, false);
        CheckOwnership();
    }

    // Resolve collisions once per registration. Two hosts may publish the same
    // opaque image. A scalar and a texture must never own the same shader property.
    private void CheckOwnership()
    {
        foreach (var owner in Active)
        {
            foreach (int id in _ids)
                if (Array.IndexOf(owner._sizeIds, id) >= 0)
                    throw new InvalidOperationException("A scene color texture conflicts with a texel-size binding.");
            foreach (int id in _sizeIds)
                if (Array.IndexOf(owner._ids, id) >= 0)
                    throw new InvalidOperationException("A texel-size binding conflicts with a scene color texture.");
            if (_particleColor.HasValue && owner._particleColor.HasValue &&
                (_particleColor != owner._particleColor || _particleLayers != owner._particleLayers ||
                 _publishedColor != owner._publishedColor))
                throw new InvalidOperationException("Incompatible transparent particle color producers.");
            if (_ordered && owner._ordered && (_opaqueLayers != owner._opaqueLayers ||
                !_ids.AsSpan().SequenceEqual(owner._ids) || !_sizeIds.AsSpan().SequenceEqual(owner._sizeIds)))
                throw new InvalidOperationException("Ordered opaque readers require matching bindings and layer masks.");
        }
    }

    // The pipeline can import the default XR black handle before TextureXR initialized it.
    // A single dimension-matched retirement target serves all active leases.
    internal void Activate()
    {
        if (_active) return;
        CheckOwnership();
        if (_handle == null) CreateNeutral();
        Active.Add(this);
        _active = true;
    }

    private static void CreateNeutral()
    {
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
        if (!_active) return;
        _active = false;
        Active.Remove(this);
        // RenderGraph can already have restored its defaults or a different
        // producer's binding. Clear only our own neutral texture, never a
        // later writer's texture or independently supplied texel size.
        foreach (int id in _ids)
            if (Shader.GetGlobalTexture(id) == _neutral && !Claimed(id))
                Shader.SetGlobalTexture(id, null);
        if (Active.Count != 0) return;
        _handle!.Release();
        _handle = null;
        UnityEngine.Object.Destroy(_neutral);
        _neutral = null;
    }

    private static bool Claimed(int id)
    {
        foreach (var source in Active)
            if (Array.IndexOf(source._ids, id) >= 0) return true;
        return false;
    }

    internal void Enqueue(ScriptableRenderer renderer)
    {
        renderer.EnqueuePass(_open);
        renderer.EnqueuePass(_close);
    }

    // Every publication registers a matching close, even when its names are
    // already bound. Retire the union only after the last particle draw, which
    // may temporarily replace another owner's otherwise identical alias.
    private sealed class Bound : ContextItem
    {
        internal readonly HashSet<int> Textures = new(), Sizes = new();
        private int _pending;

        public override void Reset()
        {
            Textures.Clear();
            Sizes.Clear();
            _pending = 0;
        }

        internal bool Open(LegacySceneColor source)
        {
            ++_pending;
            bool changed = false;
            foreach (int id in source._ids) changed |= Textures.Add(id);
            foreach (int id in source._sizeIds) changed |= Sizes.Add(id);
            return changed;
        }

        internal bool Close() => --_pending == 0;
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
            public HashSet<int>? RetireSizes;
            public Vector4 TexelSize;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var neutral = _handle;
            if (!_parent._active || neutral == null) return;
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
            if (!_begin && _parent._particleColor is int binding)
                _parent.DrawParticles(graph, frameData, resources, source, binding, _parent._particleLayers);
            Bound? retire = null;
            if (Active.Count > 1)
            {
                var bound = frameData.GetOrCreate<Bound>();
                if (_begin ? !bound.Open(_parent) : !bound.Close()) return;
                if (!_begin) retire = bound;
            }
            using var builder = graph.AddUnsafePass<Data>(_begin ? "Legacy color: publish" : "Legacy color: retire", out var data);
            data.RetireSizes = retire?.Sizes;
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
            data.TexelSize = _begin ? new Vector4(1f / size.width, 1f / size.height, size.width, size.height) : Vector4.one;
            if (retire != null)
            {
                foreach (int id in retire.Textures) builder.SetGlobalTextureAfterPass(published, id);
            }
            else
            {
                foreach (int id in _parent._ids) builder.SetGlobalTextureAfterPass(published, id);
            }
            builder.SetRenderFunc<Data>(static (d, ctx) =>
            {
                var commands = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                if (d.RetireSizes != null)
                {
                    foreach (int id in d.RetireSizes) commands.SetGlobalVector(id, d.TexelSize);
                    d.RetireSizes = null;
                }
                else
                {
                    foreach (int id in d.SizeIds) commands.SetGlobalVector(id, d.TexelSize);
                }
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
