using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using ShaderConversion.Unity;
using UnityEngine;
using Logger = IPA.Logging.Logger;

namespace AssetBundlePreview
{
    internal static class PreviewColorOverrides
    {
        internal static void Apply(Transform root, PreviewRequest request, JObject result, Logger logger, List<Material> ownedMaterials,
            IDictionary<Material, PreviewMaterialColorCopy> materialCopies, Action<Material, Material> created = null)
        {
            var overrides = new JArray();
            var skippedProperties = new JArray();
            var skippedTargets = new JArray();
            var blockWarnings = new JArray();
            result["noteColor"] = request.NoteColor == null ? JValue.CreateNull()
                : PreviewDiagnostics.ColorValue(new Color(request.NoteColor[0], request.NoteColor[1], request.NoteColor[2], request.NoteColor[3]));
            result["colorTargets"] = new JArray();
            foreach (var path in request.ColorTargets) ((JArray)result["colorTargets"]).Add(new JArray(path));
            result["colorOverrides"] = overrides;
            result["skippedColorProperties"] = skippedProperties;
            result["skippedColorTargets"] = skippedTargets;
            result["propertyBlockWarnings"] = blockWarnings;
            result["colorApplication"] = "Owned runtime material clone assigned to eligible preview Renderer slot 0; source materials unchanged.";
            if (request.NoteColor == null) return;

            var color = new Color(request.NoteColor[0], request.NoteColor[1], request.NoteColor[2], request.NoteColor[3]);
            foreach (var indices in request.ColorTargets)
            {
                var target = root;
                foreach (var index in indices)
                {
                    if (index >= target.childCount)
                        throw new InvalidDataException("colorTargets path [" + string.Join(",", indices) + "] does not exist under the selected child clone (missing child index " + index + ").");
                    target = target.GetChild(index);
                }
                var renderers = target.GetComponents<Renderer>();
                if (renderers.Length == 0)
                    throw new InvalidDataException("colorTargets path [" + string.Join(",", indices) + "] resolves to '" + PreviewDiagnostics.Path(target) + "', which has no Renderer on that GameObject. Choose a path to a GameObject with a Renderer.");
                var targetOverridden = false;
                foreach (var renderer in renderers)
                {
                    var path = PreviewDiagnostics.Path(renderer.transform);
                    var materials = renderer.sharedMaterials;
                    var source = materials.Length == 0 ? null : materials[0];
                    if (source == null || !source.HasProperty("_Color"))
                    {
                        skippedProperties.Add(new JObject
                        {
                            ["rendererPath"] = path, ["materialIndex"] = 0,
                            ["material"] = source == null ? null : source.name,
                            ["reason"] = source == null ? "Renderer has no material in slot 0." : "Slot 0 material has no _Color property; no material was cloned."
                        });
                        continue;
                    }

                    // Do not erase unrelated authored property blocks. A block can mask the material tint.
                    var block = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(block);
                    var hasBlock = !block.isEmpty;
                    renderer.GetPropertyBlock(block, 0);
                    if (hasBlock || !block.isEmpty)
                    {
                        var message = "Existing property block may override the direct runtime material color; preserved unchanged.";
                        blockWarnings.Add(new JObject { ["rendererPath"] = path, ["materialIndex"] = 0, ["reason"] = message });
                        logger.Warn(path + ": " + message);
                    }
                    var sourceColor = source.GetColor("_Color");
                    if (!materialCopies.TryGetValue(source, out var colorCopy))
                    {
                        colorCopy = PreviewMaterialColorCopy.Create(source, color, copy => created?.Invoke(source, copy));
                        colorCopy.Material.name = source.name + " (AssetBundlePreview runtime color)";
                        ownedMaterials.Add(colorCopy.Material);
                        materialCopies.Add(colorCopy.Material, colorCopy);
                    }
                    var runtime = colorCopy.Material;
                    materials[0] = runtime;
                    renderer.sharedMaterials = materials;
                    overrides.Add(new JObject
                    {
                        ["rendererPath"] = path, ["materialIndex"] = 0,
                        ["sourceMaterialColor"] = PreviewDiagnostics.ColorValue(sourceColor),
                        ["appliedColor"] = PreviewDiagnostics.ColorValue(color),
                        ["sourceMaterialInstanceId"] = source.GetInstanceID(),
                        ["runtimeMaterialInstanceId"] = runtime.GetInstanceID()
                    });
                    targetOverridden = true;
                }
                if (!targetOverridden)
                    skippedTargets.Add(new JObject
                    {
                        ["targetIndices"] = new JArray(indices), ["path"] = PreviewDiagnostics.Path(target),
                        ["reason"] = "No Renderer slot 0 on this target has an applicable _Color property."
                    });
            }
            logger.Info("Preview runtime material _Color overrides: " + overrides.Count + "; skipped slot-0 properties: " + skippedProperties.Count);
        }
    }
}
