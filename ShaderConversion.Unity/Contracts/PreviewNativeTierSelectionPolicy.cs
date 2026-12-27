using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Keyword-only class receipts cannot choose among native hardware tiers. Retain
        // the complete Shader only after its original family and tier domains qualify.
        private static bool CanRetainNativeTierSelection(AssetTypeValueField tree,
            ShaderConversionReport report, byte[][] programs, PreviewMaterialPassFamily family,
            List<PreviewEquivalentCameraStage[]> classes, bool legacy)
        {
            if (family.NativeVariantMaterialGroup != NativeMaterialGroup.None
                && family.NativeVariantMaterialGroup != NativeMaterialGroup.OriginalSpsGlobals) return false;
            var requirements = report.RuntimeRequirements.Where(requirement => SelectedOriginalSource(requirement) != null).ToArray();
            if (requirements.Length != report.StageConversions.Count || requirements.Length == 0
                || requirements.Any(requirement => requirement.OriginalSpsSource == null
                    || requirement.OriginalSpsSource.CompatibilityOccurrence != null)) return false;
            var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            var cameraPasses = family.CameraPassIndices.ToArray();
            if (cameraPasses.Length == 0 || !cameraPasses.SequenceEqual(cameraPasses.Distinct().OrderBy(index => index))
                || cameraPasses.Any(index => index < 0 || index >= passes.Count)
                || classes.Count != cameraPasses.Length * 2) return false;
            var envelopes = new Dictionary<int, UnityProgram>();
            UnityProgram Envelope(int index)
            {
                if (envelopes.TryGetValue(index, out var known)) return known;
                known = ShaderMetadataAccess.ParseProgram(programs[index]);
                envelopes.Add(index, known); return known;
            }
            string Selector(IEnumerable<string> keys) => string.Concat(keys.OrderBy(key => key, StringComparer.Ordinal)
                .Select(key => key.Length + ":" + key));
            var schema = ReadSerializationSchema(tree);
            HashSet<int> nativeTiers = null;
            int associated = 0;
            for (int passIndex = 0; passIndex < passes.Count; passIndex++)
            {
                var pass = passes[passIndex];
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                        .Any(stage => pass.Children.Any(field => field.FieldName == stage)
                            && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return false;
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                int? pairedModel = null;
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    int kind = stage == "progVertex" ? 1 : 0;
                    int sm4 = kind == 1 ? 15 : 17, sm5 = kind == 1 ? 16 : 18;
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    var target = records.Where(record => Number(record, "m_GpuProgramType") == sm4
                        || Number(record, "m_GpuProgramType") == sm5).ToArray();
                    var originals = target.Where(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    var additions = target.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    var owned = requirements.Select((requirement, position) => new { requirement, position })
                        .Where(item => item.requirement.SubShaderIndex == 0 && item.requirement.PassIndex == passIndex
                            && item.requirement.OriginalSpsSource.Stage == kind).ToArray();
                    if (owned.Length == 0 || owned.Length != originals.Length || owned.Length != additions.Length) return false;
                    var seenOriginals = new HashSet<AssetTypeValueField>();
                    var seenAdditions = new HashSet<AssetTypeValueField>();
                    foreach (var item in owned)
                    {
                        var source = item.requirement.OriginalSpsSource;
                        var conversion = report.StageConversions[item.position];
                        int addedIndex = report.OriginalProgramCount + item.position;
                        if (source.OriginalProgramIndex < 0 || source.OriginalProgramIndex >= report.OriginalProgramCount
                            || addedIndex >= programs.Length || conversion.OriginalProgramIndex != source.OriginalProgramIndex
                            || conversion.Stage != (kind == 1 ? "Vertex" : "Fragment")
                            || conversion.StereoInstancing != source.StereoInstancing) return false;
                        var after = additions.Where(record => Number(record, "m_BlobIndex") == addedIndex).ToArray();
                        if (after.Length != 1 || Number(after[0], "m_ShaderHardwareTier") < 0
                            || Number(after[0], "m_ShaderHardwareTier") > 3) return false;
                        var before = originals.Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                            && MatchesOriginalSourceRecord(record, after[0], names, legacy, source)).ToArray();
                        if (before.Length != 1 || !seenOriginals.Add(before[0]) || !seenAdditions.Add(after[0])
                            || Keywords(before[0], names, legacy).Contains("UNITY_SINGLE_PASS_STEREO") != source.StereoInstancing
                            || Keywords(after[0], names, legacy).Contains("STEREO_INSTANCING_ON") != source.StereoInstancing) return false;
                        var original = Envelope(source.OriginalProgramIndex); var added = Envelope(addedIndex);
                        ValidateAssociatedCameraEnvelope(original, programs[source.OriginalProgramIndex], before[0], names, legacy, schema);
                        ValidateAssociatedCameraEnvelope(added, programs[addedIndex], after[0], names, legacy, schema);
                        if (PreviewCameraCaptureArtifact.Hash(original.Dxbc) != conversion.OriginalProgramSha256
                            || PreviewCameraCaptureArtifact.Hash(added.Dxbc) != conversion.OutputProgramSha256) return false;
                        associated++;
                    }
                    var spi = additions.Where(record => Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                    var models = spi.Select(record => Number(record, "m_GpuProgramType") == sm4 ? 4 : 5).Distinct().ToArray();
                    if (spi.Length == 0 || models.Length != 1 || pairedModel.HasValue && pairedModel.Value != models[0]) return false;
                    pairedModel = models[0];
                    var tiers = spi.GroupBy(record => Number(record, "m_ShaderHardwareTier")).ToArray();
                    var tierIds = new HashSet<int>(tiers.Select(tier => tier.Key));
                    if (nativeTiers == null) nativeTiers = tierIds;
                    else if (!nativeTiers.SetEquals(tierIds)) return false;
                    var domain = new HashSet<string>(tiers[0].Select(record => Selector(Keywords(record, names, legacy))), StringComparer.Ordinal);
                    if (tiers.Any(tier => !domain.SetEquals(tier.Select(record => Selector(Keywords(record, names, legacy)))))) return false;
                    // Noncamera roles retain the same complete source proof and native
                    // domains, but acquire no class projection or rendering admission.
                    if (!cameraPasses.Contains(passIndex)) continue;
                    var matching = classes.Where(groups => groups.Length != 0 && groups[0].PassIndex == passIndex && groups[0].Stage == stage).ToArray();
                    if (matching.Length != 1 || matching[0].Any(group => group.PassIndex != passIndex || group.Stage != stage)) return false;
                    var byIndex = spi.GroupBy(record => Number(record, "m_BlobIndex")).ToDictionary(group => group.Key, group => group.ToArray());
                    var covered = new HashSet<int>();
                    var owners = new Dictionary<Tuple<int, string>, int>();
                    for (int owner = 0; owner < matching[0].Length; owner++)
                    {
                        var group = matching[0][owner]; int? groupTier = null;
                        if (group.ProgramIndices.Count == 0 || group.ProgramIndices.Count != group.Selectors.Length) return false;
                        for (int position = 0; position < group.ProgramIndices.Count; position++)
                        {
                            int index = group.ProgramIndices[position];
                            if (!covered.Add(index) || !byIndex.TryGetValue(index, out var candidates) || candidates.Length != 1) return false;
                            var record = candidates[0]; int tier = Number(record, "m_ShaderHardwareTier");
                            if (groupTier.HasValue && groupTier.Value != tier
                                || !Keywords(record, names, legacy).SequenceEqual(group.Selectors[position])) return false;
                            groupTier = tier;
                            var key = Tuple.Create(tier, Selector(group.Selectors[position]));
                            if (owners.TryGetValue(key, out int previous) && previous != owner) return false;
                            owners[key] = owner;
                        }
                    }
                    if (!covered.SetEquals(byIndex.Keys)) return false;
                }
            }
            return associated == requirements.Length && nativeTiers != null && nativeTiers.Count > 1;
        }
    }
}
