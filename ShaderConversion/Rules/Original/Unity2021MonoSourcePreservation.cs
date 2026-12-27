using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class Unity2021MonoSourcePreservation
    {
        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        {
            var mono = report.RuntimeRequirements.Where(requirement => requirement.Unity2021MonoSource != null).ToArray();
            RequirePreserved(mono.Length > 0 && mono.All(requirement => requirement.Kind == "UnadmittedOriginalShaderData"
                && !requirement.Unity2021MonoSource.RuntimeAdmissionAllowed), "Player MONO source descriptors are missing or admit execution");
            string version = mono[0].Unity2021MonoSource.SourceUnityVersion;
            RequirePreserved(mono.All(requirement => requirement.Unity2021MonoSource.SourceUnityVersion == version),
                "Player MONO source version associations differ");
            var owner = report.RuntimeRequirements.Where(requirement => requirement.BindingName == "Original2021Owner").ToArray();
            RequirePreserved(owner.Length == 1 && (owner[0].Kind == "UnadmittedOriginalShaderData" || owner[0].Kind == "UnadmittedOriginalShaderGraph"),
                "Player MONO source lacks its unadmitted graph owner");
            var expectedTree = before.Clone();
            var expected = Unity2021OriginalSourceRule.ReproduceForPreservation(expectedTree, version,
                owner[0].Kind == "UnadmittedOriginalShaderData").Report;
            RequirePreserved(expectedTree.WriteToByteArray().SequenceEqual(after.WriteToByteArray()),
                "Player MONO source output differs from its complete reproducible source append");
            bool Source(ShaderRuntimeRequirement requirement) => requirement.Original2021Source != null || requirement.Unity2021MonoSource != null;
            RequirePreserved(report.ShaderName == expected.ShaderName && report.OriginalProgramCount == expected.OriginalProgramCount
                && report.OutputProgramCount == expected.OutputProgramCount && Equal(report.StageConversions, expected.StageConversions)
                && Equal(report.RuntimeBufferPlans, expected.RuntimeBufferPlans)
                && Equal(report.RuntimeRequirements.Take(expected.RuntimeRequirements.Count).ToArray(), expected.RuntimeRequirements)
                && Equal(report.RuntimeRequirements.Where(Source).ToArray(), expected.RuntimeRequirements.Where(Source).ToArray()),
                "Player MONO source report changes complete native metadata, compiled proof or source/cohort associations");
        }

        // Compare only sealed, converter-created immutable proof values and their copied collections.
        // This retains all descriptor fields without a second independent metadata schema.
        internal static bool Equal(object left, object right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return false;
            var type = left.GetType();
            if (left is string || type.IsValueType) return left.Equals(right);
            if (left is IEnumerable a && right is IEnumerable b)
            {
                var first = a.Cast<object>().ToArray(); var second = b.Cast<object>().ToArray();
                return first.Length == second.Length && first.Zip(second, Equal).All(equal => equal);
            }
            return type == right.GetType() && type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
                .All(property => Equal(property.GetValue(left), property.GetValue(right)));
        }
    }
}
