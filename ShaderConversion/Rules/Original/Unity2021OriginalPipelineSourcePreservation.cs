using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class Unity2021OriginalPipelineSourcePreservation
    {
        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.Unity2021PipelineSource != null).ToArray();
            RequirePreserved(sources.Length > 0 && sources.All(requirement => requirement.Kind == "UnadmittedOriginalPlayerPipelineSource"
                && !requirement.Unity2021PipelineSource.RuntimeAdmissionAllowed), "Original player pipeline source descriptors are missing or admit execution");
            string version = sources[0].Unity2021PipelineSource.SourceUnityVersion;
            RequirePreserved(sources.All(requirement => requirement.Unity2021PipelineSource.SourceUnityVersion == version), "Player pipeline versions differ");
            var owners = report.RuntimeRequirements.Where(requirement => requirement.BindingName == "Unity2021PipelineOwner").ToArray();
            RequirePreserved(owners.Length == 1 && (owners[0].Kind == "UnadmittedOriginalShaderData" || owners[0].Kind == "UnadmittedOriginalShaderGraph"),
                "Player pipeline lacks its unadmitted graph ownership");
            var expectedTree = before.Clone();
            var expected = Unity2021OriginalPipelineSourceRule.ReproduceForPreservation(expectedTree, version, owners[0].Kind == "UnadmittedOriginalShaderData").Report;
            RequirePreserved(expectedTree.WriteToByteArray().SequenceEqual(after.WriteToByteArray())
                && report.ShaderName == expected.ShaderName && report.OriginalProgramCount == expected.OriginalProgramCount && report.OutputProgramCount == expected.OutputProgramCount
                && Unity2021MonoSourcePreservation.Equal(report.StageConversions, expected.StageConversions)
                && Unity2021MonoSourcePreservation.Equal(report.RuntimeBufferPlans, expected.RuntimeBufferPlans)
                && Unity2021MonoSourcePreservation.Equal(report.RuntimeRequirements.Take(expected.RuntimeRequirements.Count).ToArray(), expected.RuntimeRequirements)
                && sources.Length == expected.RuntimeRequirements.Count(requirement => requirement.Unity2021PipelineSource != null),
                "Player pipeline changes original bytes, append ownership, compiled proof, native metadata or complete source/cohort obligations");
        }
    }
}
