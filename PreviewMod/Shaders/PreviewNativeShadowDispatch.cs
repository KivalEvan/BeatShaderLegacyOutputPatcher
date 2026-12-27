using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;

namespace AssetBundlePreview
{
    // Called only after the complete ordinary camera registration succeeds. This never selects
    // a subset of an authored Material array to make an otherwise unsupported camera register.
    internal static class PreviewNativeShadowDispatch
    {
        internal static JArray Attach(GameObject root, PreviewLoadedBundle loaded, PreviewMonoShaderRegistration registration,
            IReadOnlyDictionary<Renderer, Renderer> origins, IReadOnlyDictionary<Material, PreviewMaterialPassSet> passes,
            IReadOnlyDictionary<PreviewMaterialPassSet, Tuple<Shader, ShaderConversionReport>> identities,
            IReadOnlyDictionary<Material, Func<long, UnityEngine.Object>> getters,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> colors)
        {
            var result = new JArray();
            if (loaded.NativeShadowPlan == null || registration == null)
            { result.Add(new JObject { ["status"] = loaded.NativeShadowStatus ?? "NoNativeShadowPlan" }); return result; }
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var slots = renderer.sharedMaterials;
                if (!slots.Any(material => material && passes.TryGetValue(material, out var selected)
                    && identities.TryGetValue(selected, out var identity) && loaded.NativeShadowArtifact(identity.Item2) != null)) continue;
                var row = new JObject { ["rendererId"] = renderer.GetInstanceID(), ["materialSlotCount"] = slots.Length };
                result.Add(row);
                var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (slots.Length != 1 || !slots[0] || !mesh || mesh.subMeshCount != 1)
                { row["status"] = "CompleteSingleMaterialMeshRequired"; continue; }
                if (origins == null || !origins.TryGetValue(renderer, out var original) || !(original is MeshRenderer)
                    || original.GetComponent<MeshFilter>()?.sharedMesh != mesh || !original.sharedMaterials.SequenceEqual(slots))
                { row["status"] = "UnchangedFullSourceRendererRequired"; continue; }
                if (colors != null && colors.ContainsKey(slots[0]))
                { row["status"] = "OriginalUntintedMaterialRequired"; continue; }
                if (!getters.TryGetValue(slots[0], out var getter))
                { row["status"] = "ExistingFiveStageCameraGetterRequired"; continue; }
                var selectedPasses = passes[slots[0]];
                var report = identities[selectedPasses].Item2;
                var artifact = loaded.NativeShadowArtifact(report);
                if (artifact == null) throw new InvalidDataException("Native shadow report changed after full camera registration.");
                var states = CurrentStates(artifact.Receipt, slots[0]);
                var tiers = Enumerable.Range(0, 4).Where(tier => Matches(artifact.Receipt, states, tier)).ToArray();
                if (tiers.Length != 1)
                { row["status"] = "UniqueCompleteOriginalShadowTierRequired"; continue; }
                // The camera contract retains this same delegate. Selection replays exact source/private
                // Shader and Material PPtrs, metadata, complete pass layout and selected executable bytes.
                try
                {
                    var selection = selectedPasses.SelectRetainedMonoTessellationShadowCaster(artifact, states, tiers[0], getter);
                    registration.AttachNativeTessellationShadowCaster(selection, renderer, mesh);
                }
                catch (NotSupportedException failure)
                { row["status"] = "NativeOwnerIneligible"; row["reason"] = failure.Message; continue; }
                row["status"] = "NativeOwnerAttachedAwaitingActualLightDemand";
                row["sourceShaderPathId"] = report.ShaderPathId; row["sourceFile"] = report.SerializedFile;
                row["shadowPassIndex"] = artifact.Receipt.PassIndex; row["hardwareTier"] = tiers[0];
                row["vertexCount"] = mesh.vertexCount; row["submeshCount"] = mesh.subMeshCount;
                row["sourceMaterialId"] = slots[0].GetInstanceID(); row["meshId"] = mesh.GetInstanceID();
                row["sourceRendererId"] = original.GetInstanceID(); row["runtimeAdmissionAllowed"] = false;
            }
            if (result.Count == 0) result.Add(new JObject { ["status"] = "NoCompleteEligibleRendererInExistingCameraRegistration" });
            return result;
        }

        private static Dictionary<string, bool> CurrentStates(PreviewRetainedMonoTessellationShadowReceipt receipt, Material material)
        {
            var states = receipt.FeatureKeywords.ToDictionary(name => name, name =>
            {
                var keyword = material.shader.keywordSpace.FindKeyword(name);
                if (!keyword.isValid) throw new InvalidDataException("Original shadow selector is absent from its exact native Shader: " + name);
                return material.IsKeywordEnabled(keyword) || keyword.isOverridable && Shader.IsKeywordEnabled(name);
            }, StringComparer.Ordinal);
            // These are the requested real directional shadow role; the companion deliberately
            // retains MONO stages while URP owns all native slice and stereo camera scheduling.
            if (!states.ContainsKey("SHADOWS_DEPTH") || !states.ContainsKey("SHADOWS_CUBE"))
                throw new InvalidDataException("Native shadow cohort has no complete directional selector domain.");
            states["SHADOWS_DEPTH"] = true; states["SHADOWS_CUBE"] = false;
            return states;
        }
        private static bool Matches(PreviewRetainedMonoTessellationShadowReceipt receipt, IReadOnlyDictionary<string, bool> states, int tier)
        {
            try { receipt.SelectPrograms(states, tier); return true; }
            catch (InvalidDataException) { return false; }
        }
    }
}
