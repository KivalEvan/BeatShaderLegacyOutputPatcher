using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool NativeMonoCohortView;
        private static Dictionary<Tuple<int, int, int, int>, NativeMonoCohortData> ValidateNativeMonoCohortAssociations(
            AssetTypeValueField tree, ShaderConversionReport report, bool legacy)
        {
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.NativeMonoCohort != null).ToArray();
            if (requirements.Length == 0) return null;
            var retainedStereo = report.RuntimeRequirements.Where(IsRetainedOriginalSpsRequirement).ToArray();
            Require(!legacy && report.MonoToSpi == null && !report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                    && !IsRetainedOriginalSpsRequirement(requirement))
                && requirements.Length == report.StageConversions.Count && report.OriginalProgramCount > 0
                && report.OutputProgramCount - report.OriginalProgramCount == requirements.Length && report.OutputProgramCount <= 2048,
                "Hybrid native MONO source/program associations are incomplete or mixed with another report contract.");
            byte[][] programs;
            var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, null, true, false,
                failureContext: "Cannot validate hybrid native MONO program storage.", includeReason: false);
            programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Hybrid native MONO physical program count differs from its report.");
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            var result = new Dictionary<Tuple<int, int, int, int>, NativeMonoCohortData>();
            var physical = new HashSet<int>(); var originals = new HashSet<int>();
            foreach (var requirement in requirements)
            {
                var source = requirement.NativeMonoCohort;
                Require(requirement.SubShaderIndex.HasValue && requirement.SubShaderIndex.Value >= 0 && requirement.SubShaderIndex.Value < subs.Count
                    && requirement.PassIndex.HasValue && source.Stage >= 0 && source.Stage <= 1,
                    "Hybrid native MONO source pass/stage identity is invalid.");
                int si = requirement.SubShaderIndex.Value, pi = requirement.PassIndex.Value;
                var passes = Items(subs[si], "m_Passes");
                Require(pi >= 0 && pi < passes.Count && Number(passes[pi], "m_Type") == 0,
                    "Hybrid native MONO source pass is absent.");
                var pass = passes[pi]; var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var records = Items(Get(pass, source.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                Require(source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount
                    && source.CompatibilityProgramIndex >= report.OriginalProgramCount && source.CompatibilityProgramIndex < programs.Length
                    && source.RecordIndex >= 0 && source.RecordIndex < records.Count,
                    "Hybrid native MONO source/compatibility occurrence is outside its complete tables.");
                var added = records[source.RecordIndex];
                var sourceRecords = records.Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                    && !Keywords(record, names, false).Contains(SupportContract.Keyword)
                    && OriginalSourceRecordHash(record) == source.SourceRecordSha256).ToArray();
                Require(sourceRecords.Length != 0 && sourceRecords.All(record => record.WriteToByteArray(false).SequenceEqual(sourceRecords[0].WriteToByteArray(false)))
                    && Number(added, "m_BlobIndex") == source.CompatibilityProgramIndex && OriginalSourceRecordHash(added) == source.RecordSha256
                    && HashNativeMonoProgram(programs[source.OriginalProgramIndex]) == source.SourceProgramSha256
                    && HashNativeMonoProgram(programs[source.CompatibilityProgramIndex]) == source.ProgramSha256,
                    "Hybrid native MONO complete source/compatibility bytes disagree with their exact association.");
                var conversion = report.StageConversions[source.CompatibilityProgramIndex - report.OriginalProgramCount];
                int type = Number(added, "m_GpuProgramType");
                uint token = (uint)(source.Stage == 1 ? 0x10000 : 0) | (uint)(type == (source.Stage == 1 ? 15 : 17) ? 0x40 : 0x50);
                Require((type == (source.Stage == 1 ? 15 : 17) || type == (source.Stage == 1 ? 16 : 18))
                    && conversion.Stage == (source.Stage == 1 ? "Vertex" : "Fragment") && conversion.StereoInstancing && conversion.VersionToken == token,
                    "Hybrid native MONO stage/model conversion report association disagrees.");
                if (conversion.OriginalProgramIndex.HasValue || conversion.OriginalProgramSha256 != null || conversion.OutputProgramSha256 != null)
                {
                    var before = ShaderMetadataAccess.ParseProgram(programs[source.OriginalProgramIndex]);
                    var after = ShaderMetadataAccess.ParseProgram(programs[source.CompatibilityProgramIndex]);
                    Require(conversion.OriginalProgramIndex == source.OriginalProgramIndex
                        && conversion.OriginalProgramSha256 == HashNativeMonoProgram(before.Dxbc)
                        && conversion.OutputProgramSha256 == HashNativeMonoProgram(after.Dxbc),
                        "Hybrid native MONO conversion report loses its exact source/output executable identity.");
                }
                var original = sourceRecords[0];
                string[] Global(AssetTypeValueField record) => Items(record, "m_GlobalKeywordIndices").Select(value => names[(long)value.AsInt]).ToArray();
                Require(Global(added).SequenceEqual(Global(original).Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }))
                    && Get(original, "m_LocalKeywordIndices").WriteToByteArray(false).SequenceEqual(Get(added, "m_LocalKeywordIndices").WriteToByteArray(false))
                    && Number(original, "m_GpuProgramType") == Number(added, "m_GpuProgramType")
                    && Number(original, "m_ShaderHardwareTier") == Number(added, "m_ShaderHardwareTier")
                    && Number(added, "m_ShaderRequirements") == (Number(original, "m_ShaderRequirements") | 1 << 11 | (source.Stage == 1 ? 1 << 21 : 0)),
                    "Hybrid native MONO added selectors/model/tier/requirements differ from their original source.");
                if (source.TypedNativeFields)
                {
                    Require(!Keywords(original, names, false).Any(IsObjectInstancingSelector)
                        && Items(original, "m_ConstantBuffers").All(group => Items(group, "m_StructParams").Count == 0),
                        "A typed native MONO source occurrence requires unsupported original instancing/structured data.");
                    foreach (string field in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                    {
                        var before = Items(original, field); var after = Items(added, field);
                        Require(after.Count >= before.Count && before.Select((record, index) => record.WriteToByteArray(false).SequenceEqual(after[index].WriteToByteArray(false))).All(equal => equal),
                            "Typed native MONO source groups/bindings were changed or omitted.");
                    }
                }
                else Require(report.RuntimeRequirements.Any(peer => peer.SubShaderIndex == si && peer.PassIndex == pi
                    && peer.OriginalMonoInstanceBank != null && peer.OriginalMonoInstanceBank.OriginalProgramIndex == source.OriginalProgramIndex
                    && peer.OriginalMonoInstanceBank.Stage == source.Stage), "Opaque native MONO cohort lost its complete original producer obligation.");
                var key = Tuple.Create(si, pi, source.Stage, source.RecordIndex);
                Require(!result.ContainsKey(key) && physical.Add(source.CompatibilityProgramIndex), "Duplicate hybrid native MONO compatibility association.");
                result.Add(key, source); originals.Add(source.OriginalProgramIndex);
            }
            var retained = ValidateRetainedNativeMonoSources(tree, report, programs, retainedStereo, requirements);
            Require(!originals.Overlaps(retained), "Hybrid native MONO retained and converted source roles overlap.");
            originals.UnionWith(retained);
            int count = 0;
            for (int si = 0; si < subs.Count; si++)
            {
                var passes = Items(subs[si], "m_Passes");
                for (int pi = 0; pi < passes.Count; pi++)
                {
                    var pass = passes[pi]; var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var records = Items(Get(pass, stage), "m_SubPrograms");
                        for (int position = 0; position < records.Count; position++)
                        {
                            var record = records[position];
                            if (retainedStereo.Length != 0 && !Keywords(record, names, false).Contains(SupportContract.Keyword))
                            {
                                int original = Number(record, "m_BlobIndex"), kind = stage == "progVertex" ? 1 : 0;
                                Require(original >= 0 && original < report.OriginalProgramCount
                                    && (requirements.Any(requirement => requirement.SubShaderIndex == si && requirement.PassIndex == pi
                                            && requirement.NativeMonoCohort.OriginalProgramIndex == original && requirement.NativeMonoCohort.Stage == kind
                                            && requirement.NativeMonoCohort.SourceRecordSha256 == OriginalSourceRecordHash(record))
                                        || retainedStereo.Any(requirement => requirement.SubShaderIndex == si && requirement.PassIndex == pi
                                            && requirement.OriginalInstanceSource.Source.OriginalProgramIndex == original
                                            && requirement.OriginalInstanceSource.Source.Stage == kind)),
                                    "A retained original metadata occurrence has no exact converted or source-only role.");
                            }
                            if (Keywords(record, names, false).Contains(SupportContract.Keyword))
                            {
                                Require(result.ContainsKey(Tuple.Create(si, pi, stage == "progVertex" ? 1 : 0, position)), "An added native MONO occurrence has no exact source association."); count++;
                            }
                        }
                    }
                }
            }
            Require(count == requirements.Length && originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))
                && physical.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount)),
                "Hybrid native MONO source or compatibility coverage is incomplete.");
            foreach (var requirement in requirements)
            {
                var source = requirement.NativeMonoCohort;
                Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                    && source.LinkedOriginalProgramIndices.All(index => requirements.Any(peer => peer.SubShaderIndex == requirement.SubShaderIndex
                        && peer.PassIndex == requirement.PassIndex && peer.NativeMonoCohort.Stage != source.Stage
                        && peer.NativeMonoCohort.TypedNativeFields == source.TypedNativeFields && peer.NativeMonoCohort.OriginalProgramIndex == index)),
                    "Hybrid native MONO source link is missing or crosses typed/opaque ownership.");
            }
            return result;
        }

        private static bool IsRetainedOriginalSpsRequirement(ShaderRuntimeRequirement requirement)
            => requirement.Kind == "UnadmittedRetainedOriginalSpsSource";

        // These source-only rows retain their original SPS programs. They cannot
        // satisfy an appended MONO occurrence or grant a native input producer.
        private static HashSet<int> ValidateRetainedNativeMonoSources(AssetTypeValueField tree, ShaderConversionReport report,
            byte[][] programs, ShaderRuntimeRequirement[] retained, ShaderRuntimeRequirement[] converted)
        {
            var result = new HashSet<int>();
            if (retained.Length == 0) return result;
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            foreach (var requirement in retained)
            {
                var source = requirement.OriginalInstanceSource?.Source;
                Require(source != null && requirement.OriginalSpsSource == null && requirement.NativeMonoCohort == null
                    && source.CompatibilityOccurrence == null && !source.StereoInstancing
                    && requirement.SubShaderIndex.HasValue && requirement.SubShaderIndex.Value >= 0
                    && requirement.SubShaderIndex.Value < subs.Count && requirement.PassIndex.HasValue
                    && (source.Stage == 0 || source.Stage == 1) && source.OriginalProgramIndex >= 0
                    && source.OriginalProgramIndex < report.OriginalProgramCount && result.Add(source.OriginalProgramIndex),
                    "Retained original SPS source role is missing, duplicate or has an appended association.");
                int si = requirement.SubShaderIndex.Value, pi = requirement.PassIndex.Value;
                var passes = Items(subs[si], "m_Passes");
                Require(pi >= 0 && pi < passes.Count && Number(passes[pi], "m_Type") == 0,
                    "Retained original SPS source pass is absent.");
                var pass = passes[pi];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var records = Items(Get(pass, source.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                var original = records.Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                    && !Keywords(record, names, false).Contains(SupportContract.Keyword)).ToArray();
                Require(original.Length != 0 && original.All(record => record.WriteToByteArray(false).SequenceEqual(original[0].WriteToByteArray(false)))
                    && Keywords(original[0], names, false).Contains("UNITY_SINGLE_PASS_STEREO")
                    && !Keywords(original[0], names, false).Contains("STEREO_INSTANCING_ON")
                    && !converted.Any(peer => peer.NativeMonoCohort.OriginalProgramIndex == source.OriginalProgramIndex),
                    "Retained original SPS source is not an unchanged disjoint original metadata cohort.");
                var envelope = ShaderMetadataAccess.ParseProgram(programs[source.OriginalProgramIndex]);
                Require(ShaderMetadataAccess.EncodeProgram(envelope).SequenceEqual(programs[source.OriginalProgramIndex])
                    && envelope.Keywords.SequenceEqual(Items(original[0], "m_GlobalKeywordIndices").Select(index => names[(long)index.AsInt]))
                    && envelope.LocalKeywords.SequenceEqual(Items(original[0], "m_LocalKeywordIndices").Select(index => names[(long)index.AsInt]))
                    && Convert.ToInt32(envelope.ProgramType) == Number(original[0], "m_GpuProgramType"),
                    "Retained original SPS complete envelope and metadata disagree.");
                Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                    && source.LinkedOriginalProgramIndices.All(index => retained.Any(peer => peer.SubShaderIndex == si && peer.PassIndex == pi
                        && peer.OriginalInstanceSource?.Source.Stage != source.Stage
                        && peer.OriginalInstanceSource?.Source.OriginalProgramIndex == index)),
                    "Retained original SPS source lost a complete source-only opposite-stage link.");
            }
            return result;
        }

        private static bool HasCompleteTypedNativeMonoState(AssetTypeValueField pass, int passIndex,
            IReadOnlyDictionary<string, bool> states, Dictionary<Tuple<int, int, int, int>, NativeMonoCohortData> associations)
        {
            if (states.Any(state => state.Value && (state.Key == "UNITY_SINGLE_PASS_STEREO" || state.Key == "STEREO_MULTIVIEW_ON"))) return false;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                var converted = records.Select((record, index) => new { Index = index,
                    Keys = new HashSet<string>(Keywords(record, names, false), StringComparer.Ordinal) })
                    .Where(record => record.Keys.Contains(SupportContract.Keyword) && record.Keys.Contains("STEREO_INSTANCING_ON")).ToArray();
                var domain = new HashSet<string>(converted.SelectMany(record => record.Keys), StringComparer.Ordinal);
                var selected = converted.Where(record => states.All(state => !domain.Contains(state.Key) || record.Keys.Contains(state.Key) == state.Value)).ToArray();
                Require(selected.Length != 0, "Hybrid native MONO effective state is missing a complete stage.");
                foreach (var record in selected)
                {
                    Require(associations.TryGetValue(Tuple.Create(0, passIndex, stage == "progVertex" ? 1 : 0, record.Index), out var source),
                        "Hybrid native MONO effective state lost its validated source association.");
                    if (!source.TypedNativeFields || record.Keys.Any(IsObjectInstancingSelector)) return false;
                }
            }
            return true;
        }

        private static string HashNativeMonoProgram(byte[] bytes)
        { using (var sha = System.Security.Cryptography.SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
