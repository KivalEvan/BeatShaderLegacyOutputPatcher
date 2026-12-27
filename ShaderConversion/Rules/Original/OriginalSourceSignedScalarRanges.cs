using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A bank's conditional source proof must keep the exact original producer obligation.
    internal static class OriginalSourceSignedScalarRanges
    {
        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report, string version)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalMonoInstanceBank != null)
                .GroupBy(requirement => Tuple.Create(requirement.SubShaderIndex, requirement.PassIndex,
                    requirement.OriginalMonoInstanceBank.OriginalProgramIndex, requirement.OriginalMonoInstanceBank.Stage)).ToArray();
            var expectedProducers = new List<ShaderRuntimeRequirement>();
            ShaderSerializationSchema sourceSchema = null;
            ShaderProgramLayout sourceStorage = null;
            UnityProgram ReadSourceProgram(int index)
            {
                if (sourceStorage == null)
                {
                    sourceSchema = ShaderSerializationSchema.Read(before);
                    sourceStorage = ShaderProgramLayout.Read(before, sourceSchema.EntrySize, version);
                }
                RequirePreserved(index >= 0 && index < sourceStorage.TargetPrograms.Count,
                    "Original signed-input source program disappeared");
                return UnityProgram.Parse(sourceStorage.TargetPrograms[index]);
            }
            foreach (var source in sources)
            {
                RequirePreserved(source.Key.Item1.HasValue && source.Key.Item2.HasValue,
                    "Original signed-input source has no exact pass association");
                int subshader = source.Key.Item1.Value, passIndex = source.Key.Item2.Value;
                var oldPass = Pass(before, subshader, passIndex); var newPass = Pass(after, subshader, passIndex);
                var names = Items(oldPass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long index) { RequirePreserved(names.TryGetValue(index, out var name), "Original signed-input name disappeared"); return name; }
                string field = source.Key.Item4 == 1 ? "progVertex" : "progFragment";
                var records = Items(Field(oldPass, field), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") == source.Key.Item3
                    && Number(record, "m_GpuProgramType") >= 15 && Number(record, "m_GpuProgramType") <= 18).ToArray();
                RequirePreserved(records.Length != 0, "Original signed-input record disappeared");
                var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(Field(before, "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
                if (source.All(requirement => requirement.OriginalMonoInstanceBank.SignedScalarInputRanges.Count == 0))
                {
                    if (records.Any(record => Items(record, "m_ConstantBuffers").Any(buffer =>
                        Items(buffer, "m_VectorParams").Any(parameter => Name(Number(parameter, "m_NameIndex")) == LegacyVertexLightingProfile.CountSemantic))))
                    {
                        var envelope = ReadSourceProgram(source.Key.Item3);
                        RequirePreserved(records.All(record => OriginalMonoInstanceBanksRule.HasOrdinarySourceProof(record,
                            envelope, source.Key.Item4, Name, properties, oldPass, sourceSchema)),
                            "Original bank omitted a necessary signed-input precondition");
                    }
                    continue;
                }
                var countIsMaterial = properties.ContainsKey(LegacyVertexLightingProfile.CountSemantic);
                var established = LegacyVertexSourceShape.IsEstablishedVersion(version);
                var sourceEnvelope = established ? null : ReadSourceProgram(source.Key.Item3);
                var profiles = records.Select(record => established
                    ? LegacyVertexLightingProfile.CreateIfPresent(record, source.Key.Item4, false,
                        version, oldPass, Name, countIsMaterial)
                    : LegacyVertexLightingProfile.CreateForOriginalBank(record, source.Key.Item4,
                        version, oldPass, Name, countIsMaterial, sourceSchema, sourceEnvelope.Version)).ToArray();
                var expected = profiles[0] == null ? new SignedScalarInputRange[0] : new[] { profiles[0].CountRange };
                RequirePreserved(profiles.All(profile => Same(expected, profile == null ? new SignedScalarInputRange[0] : new[] { profile.CountRange }))
                    && source.All(requirement => !requirement.OriginalMonoInstanceBank.RuntimeAdmissionAllowed
                        && Same(expected, requirement.OriginalMonoInstanceBank.SignedScalarInputRanges)),
                    "Original bank signed-input precondition differs from its exact source metadata");
                if (expected.Length == 0) continue;
                expectedProducers.Add(profiles[0].OriginalBankRequirement(source.Key.Item3, subshader, passIndex));
                var added = Items(Field(newPass, field), "m_SubPrograms").Where(record =>
                {
                    long index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                    return index >= 0 && index < report.StageConversions.Count
                        && report.StageConversions[(int)index].OriginalProgramIndex == source.Key.Item3;
                }).ToArray();
                RequirePreserved(added.Length != 0, "Original signed-input source has no generated bank record");
            }
            var actualProducers = report.RuntimeRequirements.Where(requirement => requirement.Kind == "LegacyVertexLightingRangeProducer"
                && requirement.BindingName.StartsWith("OriginalProgram", StringComparison.Ordinal)).ToArray();
            RequirePreserved(expectedProducers.Count == actualProducers.Length && expectedProducers.All(expected => actualProducers.Count(actual =>
                actual.BindingName == expected.BindingName && actual.SubShaderIndex == expected.SubShaderIndex
                && actual.PassIndex == expected.PassIndex && actual.Detail == expected.Detail) == 1),
                "Original bank signed-input producer requirement was removed or changed");
        }

        private static bool Same(IReadOnlyList<SignedScalarInputRange> a, IReadOnlyList<SignedScalarInputRange> b)
            => a.Count == b.Count && a.Zip(b, (x, y) => x != null && y != null && x.Register == y.Register
                && x.Row == y.Row && x.Component == y.Component && x.Minimum == y.Minimum && x.Maximum == y.Maximum).All(same => same);

        private static AssetTypeValueField Pass(AssetTypeValueField tree, int subshader, int pass)
        {
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(subshader >= 0 && subshader < subshaders.Count, "Original signed-input subshader association changed");
            var passes = Items(subshaders[subshader], "m_Passes");
            RequirePreserved(pass >= 0 && pass < passes.Count, "Original signed-input pass association changed");
            return passes[pass];
        }
    }
}
