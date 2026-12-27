using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Shares one exact project-wide material-reference snapshot across a
    /// synchronous retirement batch on the owning thread. Without a batch each
    /// escape audit keeps its own live scan.</summary>
    internal sealed class RendererEscapeAuditScope : IDisposable
    {
        [ThreadStatic] private static int depth;
        [ThreadStatic] private static Dictionary<Material, List<Renderer>> references;
        private bool disposed;

        private RendererEscapeAuditScope() { }
        internal static bool Active => depth > 0;

        internal static RendererEscapeAuditScope Enter()
        {
            depth++;
            return new RendererEscapeAuditScope();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (--depth == 0) references = null;
        }

        private static void EnsureSnapshot()
        {
            if (references != null) return;
            var map = new Dictionary<Material, List<Renderer>>();
            var current = new List<Material>();
            foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!renderer) continue;
                current.Clear();
                renderer.GetSharedMaterials(current);
                for (int slot = 0; slot < current.Count; slot++)
                {
                    var material = current[slot];
                    if (!material) continue;
                    if (!map.TryGetValue(material, out var owners))
                    {
                        owners = new List<Renderer>(2);
                        map.Add(material, owners);
                    }
                    bool present = false;
                    for (int index = 0; index < owners.Count; index++)
                        if (ReferenceEquals(owners[index], renderer)) { present = true; break; }
                    if (!present) owners.Add(renderer);
                }
            }
            references = map;
        }

        /// <summary>True when any live renderer other than the exact owner still references the material
        /// in this batch's snapshot. Enter a scope before the batch's first retirement mutation.</summary>
        internal static bool IsEscaped(Material material, Renderer owner)
        {
            EnsureSnapshot();
            if (!references.TryGetValue(material, out var owners)) return false;
            for (int index = 0; index < owners.Count; index++)
            {
                var renderer = owners[index];
                if (renderer && !ReferenceEquals(renderer, owner)) return true;
            }
            return false;
        }
    }
}
