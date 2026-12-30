#nullable enable
using System;
using System.Reflection;
using UnityEngine.Rendering.RenderGraphModule;

namespace ShaderConversion
{
    // URP tracks SetGlobalTextureAfterPass on the recording graph. A process-wide
    // Shader getter can still point to the last camera or frame. Resolve the
    // versioned graph accessor once, without reflection in the rendering loop.
    internal static class PublishedGraphTexture
    {
        private static readonly Func<RenderGraph, int, TextureHandle>? Lookup = Resolve();
        internal static bool Supported => Lookup != null;
        internal static TextureHandle Read(RenderGraph graph, int id) => Lookup == null ? default : Lookup(graph, id);

        private static Func<RenderGraph, int, TextureHandle>? Resolve()
        {
            var method = typeof(RenderGraph).GetMethod("GetGlobal", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(int) }, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(Func<RenderGraph, int, TextureHandle>), method, false)
                as Func<RenderGraph, int, TextureHandle>;
        }
    }
}
