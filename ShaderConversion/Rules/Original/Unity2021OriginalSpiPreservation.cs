using System;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Program counts exclude parameter entries. The whole mixed table still
    // retains its exact original prefix, and shared metadata remains immutable.
    internal static class Unity2021OriginalSpiPreservation
    {
        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        {
            var original = Unity2021ShaderSchema.Inspect(before);
            var converted = Unity2021ShaderSchema.Inspect(after);
            RequirePreserved(original.Programs.Count == report.OriginalProgramCount
                && converted.Programs.Count == report.OutputProgramCount
                && converted.Programs.Count == original.Programs.Count + 2
                && converted.Parameters.Count == original.Parameters.Count + 1
                && converted.Entries.Count == original.Entries.Count + 3
                && original.Entries.Zip(converted.Entries, (a, b) => a.SequenceEqual(b)).All(v => v),
                "Original 2021 program/parameter entries or reported counts changed");
            RequirePreserved(converted.KeywordNames.SequenceEqual(original.KeywordNames.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }))
                && converted.KeywordFlags.SequenceEqual(original.KeywordFlags.Concat(new byte[] { 1 })),
                "Original 2021 keyword names/flags changed");
            var oldPasses = Items(Field(before, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            var newPasses = Items(Field(after, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            RequirePreserved(oldPasses.Length == 1 && newPasses.Length == 1, "Original 2021 pass count changed");
            var oldPass = oldPasses[0]; var newPass = newPasses[0];
            RequirePreserved(Items(newPass, "m_SerializedKeywordStateMask").Select(Number).SequenceEqual(
                Items(oldPass, "m_SerializedKeywordStateMask").Select(Number).Concat(new[] { (long)original.KeywordNames.Length })),
                "Original 2021 pass keyword mask changed");
            foreach (string stageName in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                var oldStage = Field(oldPass, stageName); var newStage = Field(newPass, stageName);
                foreach (var field in oldStage.Children.Where(f => f.FieldName != "m_PlayerSubPrograms" && f.FieldName != "m_ParameterBlobIndices"))
                    Same(field, Field(newStage, field.FieldName));
                bool executable = stageName == "progVertex" || stageName == "progFragment";
                foreach (string arrayName in new[] { "m_PlayerSubPrograms", "m_ParameterBlobIndices" })
                {
                    var oldBuckets = Items(oldStage, arrayName); var newBuckets = Items(newStage, arrayName);
                    RequirePreserved(oldBuckets.Count == newBuckets.Count, "Original 2021 stage bucket count changed");
                    for (int bucket = 0; bucket < oldBuckets.Count; bucket++)
                    {
                        var oldRecords = Array(oldBuckets[bucket]).Children; var newRecords = Array(newBuckets[bucket]).Children;
                        RequirePreserved(newRecords.Count == oldRecords.Count + (executable && bucket == 3 ? 1 : 0),
                            "Original 2021 stage records changed outside the appended SPI bucket");
                        for (int i = 0; i < oldRecords.Count; i++) Same(oldRecords[i], newRecords[i]);
                    }
                }
            }
            void Same(AssetTypeValueField a, AssetTypeValueField b) => RequirePreserved(a.WriteToByteArray().SequenceEqual(b.WriteToByteArray()),
                "Original 2021 shared/stage metadata changed: " + a.FieldName);
        }
    }
}
