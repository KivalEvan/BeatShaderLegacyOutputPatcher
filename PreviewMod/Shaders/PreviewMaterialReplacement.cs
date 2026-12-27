using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // Mirrors the observed CustomNotes material-name swap for preview-owned clones.
    internal sealed class PreviewMaterialReplacement
    {
        private const string ReplaceSuffix = "_replace (Instance)";
        private const string InstanceSuffix = " (Instance)";
        private const string ColorProperty = "_Color";

        private readonly CapturedMaterial[] capturedMaterials;
        private readonly Dictionary<ReplacementKey, Material> replacements = new Dictionary<ReplacementKey, Material>();

        private PreviewMaterialReplacement(CapturedMaterial[] materials)
        {
            capturedMaterials = materials;
        }

        internal static PreviewMaterialReplacement Capture()
        {
            // Keep the exact target objects seen before preview bundles load. Names and IDs
            // are captured too, so a target destroyed later stays an explicit unresolved match.
            var materials = Resources.FindObjectsOfTypeAll<Material>()
                .Where(material => material != null)
                .Select(material => new CapturedMaterial(material, material.name, material.GetInstanceID(),
                    material.name.ToLower() + ReplaceSuffix))
                .ToArray();
            return new PreviewMaterialReplacement(materials);
        }

        internal JObject SnapshotDiagnostics()
        {
            return new JObject
            {
                ["capturedMaterialCount"] = capturedMaterials.Length,
                ["capturedAtFrame"] = Time.frameCount,
                ["activeScene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                ["targetInventoryScope"] = "Only target materials matching source _replace markers are listed under each preview item."
            };
        }

        internal JObject Apply(Transform root, JObject result, Logger logger, List<Material> ownedMaterials)
        {
            var slots = new JArray();
            var targetInventory = new JArray();
            var duplicateTargets = new JArray();
            var unmatchedMarkerNames = new SortedSet<string>(StringComparer.Ordinal);
            var numericMarkerNames = new SortedSet<string>(StringComparer.Ordinal);
            var inventoriedTargetIds = new HashSet<int>();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var markerSlotCount = 0;
            var replacedSlotCount = 0;

            foreach (var renderer in renderers)
            {
                var materials = renderer.sharedMaterials;
                var changed = false;
                for (var slotIndex = 0; slotIndex < materials.Length; slotIndex++)
                {
                    var source = materials[slotIndex];
                    if (source == null) continue;
                    var runtimeName = RuntimeMaterialName(source.name);
                    if (IsNumericMarker(runtimeName))
                    {
                        numericMarkerNames.Add(runtimeName);
                        continue;
                    }
                    if (!runtimeName.EndsWith(ReplaceSuffix, StringComparison.Ordinal)) continue;

                    markerSlotCount++;
                    var candidates = capturedMaterials.Where(material =>
                        string.Equals(material.RuntimeMarker, runtimeName, StringComparison.Ordinal)).ToArray();
                    var slot = new JObject
                    {
                        ["rendererPath"] = PreviewDiagnostics.Path(renderer.transform),
                        ["materialIndex"] = slotIndex,
                        ["sourceName"] = source.name,
                        ["sourceInstanceId"] = source.GetInstanceID(),
                        ["sourceRuntimeMarker"] = runtimeName,
                        ["sourceShader"] = ShaderInfo(source.shader),
                        ["targetCandidateCount"] = candidates.Length,
                        ["duplicateTarget"] = candidates.Length > 1
                    };
                    slots.Add(slot);

                    if (candidates.Length == 0)
                    {
                        slot["status"] = "unmatched";
                        unmatchedMarkerNames.Add(runtimeName);
                        continue;
                    }

                    foreach (var candidate in candidates)
                    {
                        if (inventoriedTargetIds.Add(candidate.InstanceId))
                            targetInventory.Add(TargetInfo(candidate));
                    }
                    if (candidates.Length > 1)
                    {
                        duplicateTargets.Add(new JObject
                        {
                            ["rendererPath"] = PreviewDiagnostics.Path(renderer.transform),
                            ["materialIndex"] = slotIndex,
                            ["runtimeMarker"] = runtimeName,
                            ["nativeEnumerationOrderInstanceIds"] = new JArray(candidates.Select(candidate => candidate.InstanceId)),
                            ["selectedInstanceId"] = candidates[0].InstanceId
                        });
                    }

                    // The observed loader takes the first matching resource. Do not silently
                    // switch to a later duplicate if that captured object has since disappeared.
                    var target = candidates[0];
                    slot["targetName"] = target.Name;
                    slot["targetInstanceId"] = target.InstanceId;
                    slot["targetShader"] = target.Material == null ? JValue.CreateNull() : ShaderInfo(target.Material.shader);
                    slot["targetNativeMaterial"] = target.Material == null ? JValue.CreateNull() : new JObject
                    {
                        ["isAlive"] = true,
                        ["renderQueue"] = target.Material.renderQueue,
                        ["shaderSupported"] = target.Material.shader != null && target.Material.shader.isSupported,
                        ["shaderPassCount"] = target.Material.shader == null ? JValue.CreateNull() : new JValue(target.Material.shader.passCount)
                    };
                    if (target.Material == null)
                    {
                        slot["status"] = "unresolved-captured-target-destroyed";
                        slot["action"] = "Reload MainMenu to capture the current native target materials, then retry.";
                        unmatchedMarkerNames.Add(runtimeName);
                        continue;
                    }

                    var key = new ReplacementKey(source.GetInstanceID(), target.InstanceId);
                    if (!replacements.TryGetValue(key, out var runtime) || runtime == null)
                    {
                        runtime = new Material(target.Material)
                        {
                            name = target.Material.name + " (AssetBundlePreview replacement)"
                        };
                        replacements[key] = runtime;
                        ownedMaterials.Add(runtime);
                    }

                    var sourceHasColor = source.HasProperty(ColorProperty);
                    var targetHasColor = runtime.HasProperty(ColorProperty);
                    slot["sourceHasColor"] = sourceHasColor;
                    slot["targetHasColor"] = targetHasColor;
                    // The loader calls these getters/setters even when _Color is not a declared property.
                    var color = source.GetColor(ColorProperty);
                    runtime.SetColor(ColorProperty, color);
                    slot["preservedColor"] = PreviewDiagnostics.ColorValue(color);
                    slot["preservedColorApplied"] = true;
                    slot["colorTransferPolicy"] = "Loader-equivalent GetColor/SetColor calls; property exposure does not gate the transfer or prove shader use.";
                    slot["runtimeName"] = runtime.name;
                    slot["runtimeInstanceId"] = runtime.GetInstanceID();
                    slot["runtimeShader"] = ShaderInfo(runtime.shader);
                    materials[slotIndex] = runtime;
                    changed = true;
                    replacedSlotCount++;
                    slot["status"] = "replaced";
                }
                if (changed) renderer.sharedMaterials = materials;
            }

            var unmatched = new JArray(unmatchedMarkerNames.Select(name => new JValue(name)));
            var numeric = new JArray(numericMarkerNames.Select(name => new JValue(name)));
            var diagnostics = new JObject
            {
                ["capturedMaterialCount"] = capturedMaterials.Length,
                ["rendererCountIncludingInactive"] = renderers.Length,
                ["markerSlotCount"] = markerSlotCount,
                ["replacedSlotCount"] = replacedSlotCount,
                ["targetInventory"] = targetInventory,
                ["duplicateTargets"] = duplicateTargets,
                ["unmatchedMarkerNames"] = unmatched,
                ["numericMarkerNames"] = numeric,
                ["slots"] = slots,
                ["contract"] = "Exact runtime-name match: source shared slot name with one (Instance) suffix equals captured target Material name.ToLower() + _replace (Instance). First captured target wins; only source _Color is copied to an owned clone of the target."
            };
            result["materialReplacement"] = diagnostics;
            logger.Info("Preview _replace material mapping: replaced " + replacedSlotCount + "/" + markerSlotCount
                + " marked slots; unmatched: " + unmatchedMarkerNames.Count + "; numeric suffixes left unchanged: " + numericMarkerNames.Count
                + "; duplicate target groups: " + duplicateTargets.Count + ".");
            return diagnostics;
        }

        private static string RuntimeMaterialName(string sourceName)
        {
            return sourceName.EndsWith(InstanceSuffix, StringComparison.Ordinal) ? sourceName : sourceName + InstanceSuffix;
        }

        private static bool IsNumericMarker(string runtimeName)
        {
            if (!runtimeName.EndsWith(InstanceSuffix, StringComparison.Ordinal)) return false;
            var stem = runtimeName.Substring(0, runtimeName.Length - InstanceSuffix.Length);
            const string numberedSuffix = "_replace ";
            var suffixIndex = stem.LastIndexOf(numberedSuffix, StringComparison.Ordinal);
            if (suffixIndex < 0) return false;
            var digits = stem.Substring(suffixIndex + numberedSuffix.Length);
            return digits.Length > 0 && digits.All(character => character >= '0' && character <= '9');
        }

        private static JObject ShaderInfo(Shader shader)
        {
            if (shader == null) return null;
            return new JObject
            {
                ["name"] = shader.name,
                ["instanceId"] = shader.GetInstanceID(),
                ["supported"] = shader.isSupported,
                ["passCount"] = shader.passCount
            };
        }

        private static JObject TargetInfo(CapturedMaterial target)
        {
            var isAlive = target.Material != null;
            var info = new JObject
            {
                ["nameAtSnapshot"] = target.Name,
                ["instanceIdAtSnapshot"] = target.InstanceId,
                ["runtimeMarker"] = target.RuntimeMarker,
                ["isAliveWhenApplied"] = isAlive
            };
            if (!isAlive) return info;
            info["shader"] = ShaderInfo(target.Material.shader);
            info["renderQueue"] = target.Material.renderQueue;
            info["shaderSupported"] = target.Material.shader != null && target.Material.shader.isSupported;
            info["shaderPassCount"] = target.Material.shader == null ? JValue.CreateNull() : new JValue(target.Material.shader.passCount);
            return info;
        }

        private sealed class CapturedMaterial
        {
            internal readonly Material Material;
            internal readonly string Name;
            internal readonly int InstanceId;
            internal readonly string RuntimeMarker;

            internal CapturedMaterial(Material material, string name, int instanceId, string runtimeMarker)
            {
                Material = material;
                Name = name;
                InstanceId = instanceId;
                RuntimeMarker = runtimeMarker;
            }
        }

        private struct ReplacementKey : IEquatable<ReplacementKey>
        {
            private readonly int sourceInstanceId;
            private readonly int targetInstanceId;

            internal ReplacementKey(int sourceInstanceId, int targetInstanceId)
            {
                this.sourceInstanceId = sourceInstanceId;
                this.targetInstanceId = targetInstanceId;
            }

            public bool Equals(ReplacementKey other) => sourceInstanceId == other.sourceInstanceId && targetInstanceId == other.targetInstanceId;
            public override bool Equals(object obj) => obj is ReplacementKey && Equals((ReplacementKey)obj);
            public override int GetHashCode() => (sourceInstanceId * 397) ^ targetInstanceId;
        }
    }
}
