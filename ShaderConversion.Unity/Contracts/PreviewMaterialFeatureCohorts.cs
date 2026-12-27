using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private sealed class MaterialFeatureCohorts
        {
            internal string[] Features;
            internal HashSet<string> CommonKeywords;
            internal IReadOnlyDictionary<string, bool>[] States;
            internal bool RetainsInstancing;
        }

        private static MaterialFeatureCohorts ReadMaterialFeatureCohorts(AssetTypeValueField pass, bool legacyKeywords, bool captureMono = false, bool objectInstanced = false)
        {
            const int maximumCohorts = 2048, maximumSelectorCells = 16 * maximumCohorts;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var stages = new[] { "progVertex", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Select(record => new HashSet<string>(Keywords(record, names, legacyKeywords), StringComparer.Ordinal))
                .Where(keys => keys.Contains(SupportContract.Keyword) && keys.Contains("STEREO_INSTANCING_ON") != captureMono)
                .GroupBy(keys => string.Join(";", keys.OrderBy(key => key, StringComparer.Ordinal)))
                .Select(group => group.First()).ToArray()).ToArray();
            Require(stages.All(records => records.Length > 0 && records.Length <= maximumCohorts), "Material features require complete bounded converted vertex/fragment cohorts.");
            var instanceFeatures = stages.SelectMany(records => records).SelectMany(keys => keys)
                .Where(key => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON")
                .Distinct(StringComparer.Ordinal).ToArray();
            bool retainsInstancing = instanceFeatures.Length != 0;
            var domains = stages.Select(records => new HashSet<string>(records.SelectMany(keys => keys), StringComparer.Ordinal)).ToArray();
            var completeRecords = stages.SelectMany(records => records).ToArray();
            stages = stages.Select(records => records.Where(keys => keys.Contains("INSTANCING_ON") == objectInstanced
                && !keys.Contains("PROCEDURAL_INSTANCING_ON") && !keys.Contains("DOTS_INSTANCING_ON")).ToArray()).ToArray();
            Require(stages.All(records => records.Length != 0), "Material features require a non-instanced vertex and fragment cohort.");
            var selectedRecords = stages.SelectMany(records => records).ToArray();
            // The explicit instance producer changes only INSTANCING_ON. A selector common
            // only within instanced records must still be captured against the complete stored domain.
            var featureRecords = objectInstanced ? completeRecords : selectedRecords;
            var common = new HashSet<string>(featureRecords[0], StringComparer.Ordinal);
            foreach (var keys in featureRecords) common.IntersectWith(keys);
            var features = featureRecords.SelectMany(keys => keys).Distinct(StringComparer.Ordinal).Where(key => !common.Contains(key))
                .Concat(instanceFeatures).Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal).ToArray();
            Require(!features.Any(key => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON"),
                "Material feature domain contains unsupported stereo selectors.");
            // Bound actual selector snapshots and pair-comparison work, rather than the
            // unused power set of feature names in a sparse stored domain.
            Require((long)features.Length * Math.Max(stages[0].Length, stages[1].Length) <= maximumSelectorCells,
                "Material feature cohort comparison work exceeds its bound.");
            var shared = new HashSet<string>(domains[0], StringComparer.Ordinal); shared.IntersectWith(domains[1]);
            var states = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
            foreach (var vertex in stages[0])
            foreach (var fragment in stages[1])
            {
                // A stage-specific selector does not constrain the other stage. Shared
                // selectors must agree; never merge layouts from exclusive variants.
                if (shared.Any(key => vertex.Contains(key) != fragment.Contains(key))) continue;
                var state = features.ToDictionary(key => key, key => vertex.Contains(key) || fragment.Contains(key), StringComparer.Ordinal);
                string identity = string.Join("", features.Select(key => state[key] ? "1" : "0"));
                states[identity] = state;
                Require(states.Count <= maximumCohorts && (long)states.Count * features.Length <= maximumSelectorCells,
                    "Material feature cohort count or selector storage exceeds its bound.");
            }
            Require(states.Count > 0, "No compatible non-instanced vertex/fragment feature pair.");
            return new MaterialFeatureCohorts { Features = features, CommonKeywords = common, States = states.Values.ToArray(), RetainsInstancing = retainsInstancing };
        }
    }
}
