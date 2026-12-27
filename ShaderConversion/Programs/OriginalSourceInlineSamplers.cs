using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original opaque sources preserve the descriptor bits; this reader interprets no sampler settings.
    internal static class OriginalSourceInlineSamplers
    {
        internal static IReadOnlyList<OriginalSpsSourceSampler> Read(AssetTypeValueField record)
        {
            var samplers = Items(record, "m_Samplers").Select(sampler => new OriginalSpsSourceSampler(
                checked((int)Number(sampler, "bindPoint")), Number(sampler, "sampler"))).ToArray();
            RequireValid(samplers.All(sampler => sampler.Register >= 0 && sampler.Register < 16)
                && samplers.Select(sampler => sampler.Register).Distinct().Count() == samplers.Length,
                "Invalid original source inline sampler slots");
            return System.Array.AsReadOnly(samplers);
        }

        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        {
            VerifyStructural(after, report);
            foreach (var requirement in report.RuntimeRequirements)
            {
                var bank = requirement.OriginalMonoInstanceBank;
                var paired = requirement.OriginalStaticStereoSource;
                var retained = requirement.Kind == "UnadmittedRetainedOriginalSpsSource" ? requirement.OriginalInstanceSource?.Source : null;
                if (bank != null) VerifyStage(requirement, bank.OriginalProgramIndex, bank.Stage, bank.Samplers, null, false);
                else if (paired != null) VerifyStage(requirement, paired.OriginalProgramIndex, paired.Stage, paired.Samplers, paired.ConvertedProgramIndex, false);
                else if (retained != null) VerifyStage(requirement, retained.OriginalProgramIndex, retained.Stage, retained.InlineSamplers, null, true);
            }

            void VerifyStage(ShaderRuntimeRequirement requirement, int original, int stage, IReadOnlyList<OriginalSpsSourceSampler> samplers,
                int? converted, bool retained)
            {
                RequirePreserved(requirement.SubShaderIndex.HasValue && requirement.PassIndex.HasValue && (stage == 0 || stage == 1),
                    "Original inline sampler stage has no exact pass association");
                var oldPass = Pass(before, requirement.SubShaderIndex.Value, requirement.PassIndex.Value);
                var newPass = Pass(after, requirement.SubShaderIndex.Value, requirement.PassIndex.Value);
                string field = stage == 1 ? "progVertex" : "progFragment";
                var oldRecords = Items(Field(oldPass, field), "m_SubPrograms");
                var newRecords = Items(Field(newPass, field), "m_SubPrograms");
                RequirePreserved(newRecords.Count >= oldRecords.Count && oldRecords.Zip(newRecords, (a, b) =>
                    SameTable(a, b)).All(same => same), "Original inline sampler occurrence tables changed");
                var sources = oldRecords.Where(record => Number(record, "m_BlobIndex") == original
                    && Number(record, "m_GpuProgramType") >= 15 && Number(record, "m_GpuProgramType") <= 18).ToArray();
                RequirePreserved(sources.Length != 0 && sources.All(record => Same(Read(record), samplers)),
                    "Original inline sampler report differs from its exact source occurrences");
                if (retained) return;
                var added = newRecords.Skip(oldRecords.Count).Where(record => converted.HasValue
                    ? Number(record, "m_BlobIndex") == converted.Value
                    : IsAdditionOf(record, original)).ToArray();
                RequirePreserved(added.Length != 0 && added.All(record => Same(Read(record), samplers)
                    && sources.Any(source => SameTable(source, record))), "Converted inline sampler occurrence table changed");
            }

            bool IsAdditionOf(AssetTypeValueField record, int original)
            {
                long index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                return index >= 0 && index < report.StageConversions.Count
                    && report.StageConversions[(int)index].OriginalProgramIndex == original;
            }
        }

        internal static void VerifyStructural(AssetTypeValueField after, ShaderConversionReport report)
        {
            var obligations = report.RuntimeRequirements.Where(requirement => requirement.StructuralInlineSampler != null).ToArray();
            var occurrences = report.StructuralStageOccurrences?.Stages ?? System.Array.Empty<StructuralShaderStageOccurrence>();
            int required = 0;
            foreach (var occurrence in occurrences)
            {
                var pass = Pass(after, occurrence.SubShaderIndex, occurrence.PassIndex);
                string stage = occurrence.Stage == "Vertex" ? "progVertex" : occurrence.Stage == "Fragment" ? "progFragment"
                    : occurrence.Stage == "Geometry" ? "progGeometry" : null;
                RequirePreserved(stage != null, "Original structural sampler has no known stage association");
                var records = Items(Field(pass, stage), "m_SubPrograms");
                RequirePreserved(occurrence.OriginalRecordIndex >= 0 && occurrence.OriginalRecordIndex < records.Count,
                    "Original structural sampler occurrence is absent");
                var source = records[occurrence.OriginalRecordIndex];
                if (!HasOpaqueDescriptor(source)) continue;
                required++;
                var matches = obligations.Where(candidate => candidate.StructuralInlineSampler.Occurrence.SubShaderIndex == occurrence.SubShaderIndex
                    && candidate.StructuralInlineSampler.Occurrence.PassIndex == occurrence.PassIndex
                    && candidate.StructuralInlineSampler.Occurrence.Stage == occurrence.Stage
                    && candidate.StructuralInlineSampler.Occurrence.AddedProgramIndex == occurrence.AddedProgramIndex
                    && candidate.StructuralInlineSampler.Occurrence.AddedRecordIndex == occurrence.AddedRecordIndex).ToArray();
                RequirePreserved(matches.Length == 1, "Original structural sampler occurrence has no exact unfulfilled obligation");
                var requirement = matches[0]; var data = requirement.StructuralInlineSampler; var declared = data.Occurrence;
                RequirePreserved(requirement.Kind == "OriginalStructuralInlineSampler" && requirement.SubShaderIndex == occurrence.SubShaderIndex
                    && requirement.PassIndex == occurrence.PassIndex && !data.RuntimeAdmissionAllowed
                    && declared.OriginalProgramIndex == occurrence.OriginalProgramIndex && declared.OriginalRecordIndex == occurrence.OriginalRecordIndex
                    && declared.StereoInstancing == occurrence.StereoInstancing && declared.OriginalRecordSha256 == occurrence.OriginalRecordSha256
                    && declared.AddedRecordSha256 == occurrence.AddedRecordSha256,
                    "Original structural sampler obligation changed its complete occurrence association");
                RequirePreserved(occurrence.AddedRecordIndex >= 0 && occurrence.AddedRecordIndex < records.Count,
                    "Added structural sampler occurrence is absent");
                var added = records[occurrence.AddedRecordIndex];
                RequirePreserved(Number(source, "m_BlobIndex") == occurrence.OriginalProgramIndex
                    && Number(added, "m_BlobIndex") == occurrence.AddedProgramIndex
                    && OriginalDependencyPackageBuilder.Hash(source.WriteToByteArray(false)) == occurrence.OriginalRecordSha256
                    && OriginalDependencyPackageBuilder.Hash(added.WriteToByteArray(false)) == occurrence.AddedRecordSha256
                    && Same(Read(source), data.Samplers) && Same(Read(added), data.Samplers) && SameTable(source, added),
                    "Original structural inline sampler words, order or record identity changed");
            }
            RequirePreserved(required == obligations.Length, "Original structural sampler report has an orphan or omitted occurrence");
        }

        internal static bool HasOpaqueDescriptor(AssetTypeValueField record)
            => Items(record, "m_Samplers").Any(sampler => Number(sampler, "sampler") != 1 && Number(sampler, "sampler") != 2);

        private static AssetTypeValueField Pass(AssetTypeValueField tree, int subshader, int pass)
        {
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(subshader >= 0 && subshader < subshaders.Count, "Original inline sampler subshader association changed");
            var passes = Items(subshaders[subshader], "m_Passes");
            RequirePreserved(pass >= 0 && pass < passes.Count, "Original inline sampler pass association changed");
            return passes[pass];
        }

        private static bool Same(IReadOnlyList<OriginalSpsSourceSampler> a, IReadOnlyList<OriginalSpsSourceSampler> b)
            => a.Count == b.Count && a.Zip(b, (x, y) => x.Register == y.Register && x.Descriptor == y.Descriptor).All(same => same);

        private static bool SameTable(AssetTypeValueField a, AssetTypeValueField b)
            => Field(a, "m_Samplers").WriteToByteArray(false).SequenceEqual(Field(b, "m_Samplers").WriteToByteArray(false));
    }
}
