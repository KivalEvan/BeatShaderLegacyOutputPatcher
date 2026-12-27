using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static class PreviewBounds
    {
        internal static Bounds Active(GameObject root)
            => Active(root, null, null);

        internal static Bounds Active(GameObject root, IReadOnlyDictionary<Renderer, Bounds> wrapperLocalGeometry, Transform wrapper)
        {
            var active = root.GetComponentsInChildren<Renderer>(true)
                .Where(renderer => renderer.enabled && renderer.gameObject.activeInHierarchy).ToArray();
            // Particle world bounds can remain huge or stale while the preview parent moves.
            // Frame against non-particle geometry when present, without changing emitter state.
            var geometry = active.Where(renderer => !(renderer is ParticleSystemRenderer)).ToArray();
            var renderers = geometry.Length != 0 ? geometry : active
                .Where(renderer => renderer.GetComponent<ParticleSystem>().particleCount != 0).ToArray();
            if (renderers.Length == 0)
                throw new InvalidDataException(root.name + ": no active renderers with geometry to normalize and center.");
            Bounds Current(Renderer renderer)
            {
                if (wrapperLocalGeometry == null || !wrapperLocalGeometry.TryGetValue(renderer, out var local)) return renderer.bounds;
                var result = new Bounds(wrapper.TransformPoint(local.min), Vector3.zero);
                for (int corner = 0; corner < 8; corner++) result.Encapsulate(wrapper.TransformPoint(new Vector3(
                    (corner & 1) == 0 ? local.min.x : local.max.x, (corner & 2) == 0 ? local.min.y : local.max.y,
                    (corner & 4) == 0 ? local.min.z : local.max.z)));
                return result;
            }
            var bounds = Current(renderers[0]);
            foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(Current(renderer));
            return bounds;
        }
    }
}
