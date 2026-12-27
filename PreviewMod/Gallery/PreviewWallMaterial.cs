using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static class PreviewWallMaterial
    {
        // The source holder is never instantiated or modified. Its PPtr graph remains
        // the identity source even though the material is displayed on another mesh.
        internal static Material Select(GameObject prefab, int[] requestedPath, JObject diagnostics)
        {
            Renderer[] candidates;
            if (requestedPath == null)
                candidates = prefab.GetComponentsInChildren<Renderer>(true).Where(renderer => IsPixie(renderer.transform)
                    && ActiveInPrefab(renderer.transform, prefab.transform)).ToArray();
            else
            {
                var target = prefab.transform;
                foreach (var index in requestedPath)
                {
                    if (index < 0 || index >= target.childCount)
                        throw new InvalidDataException("wallRendererPath no longer exists in the selected holder. Select the current Pixie path and retry.");
                    target = target.GetChild(index);
                }
                candidates = IsPixie(target) ? target.GetComponents<Renderer>() : new Renderer[0];
            }
            if (candidates.Length != 1)
                throw new InvalidDataException("Wall preview requires exactly one selected Pixie Renderer, found " + candidates.Length
                    + ". Use wallRendererPath to select one Pixie GameObject, or repair the holder prefab.");
            var renderer = candidates[0];
            var materials = renderer.sharedMaterials;
            if (materials.Length == 0 || materials[0] == null)
                throw new InvalidDataException("The selected Pixie Renderer has no first shared material. Assign a material in the source export.");
            var path = new List<int>();
            for (var current = renderer.transform; current != prefab.transform; current = current.parent)
                path.Add(current.GetSiblingIndex());
            path.Reverse();
            diagnostics["wallRendererPath"] = new JArray(path);
            diagnostics["wallSourceMaterial"] = new JObject
            {
                ["rendererPath"] = PreviewDiagnostics.Path(renderer.transform), ["materialSlot"] = 0,
                ["name"] = materials[0].name, ["instanceId"] = materials[0].GetInstanceID(),
                ["sourceActive"] = ActiveInPrefab(renderer.transform, prefab.transform),
                ["selection"] = "Original first sharedMaterial; holder is not spawned; mesh replacement, overlay, coloring and descriptor multipliers are ignored."
            };
            return materials[0];
        }

        private static bool IsPixie(Transform transform) => string.Equals(transform.name, "Pixie", StringComparison.OrdinalIgnoreCase);

        private static bool ActiveInPrefab(Transform transform, Transform root)
        {
            for (var current = transform; current != null; current = current.parent)
            {
                if (!current.gameObject.activeSelf) return false;
                if (current == root) return true;
            }
            return false;
        }
    }
}
