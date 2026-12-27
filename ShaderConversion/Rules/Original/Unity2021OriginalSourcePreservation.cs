using System;
using System.Linq;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class Unity2021OriginalSourcePreservation
    {
        internal static void Verify(AssetTypeValueField before, AssetTypeValueField after, ShaderConversionReport report)
        {
            if (report.RuntimeRequirements.Any(requirement => requirement.Unity2021MonoSource != null))
            { Unity2021MonoSourcePreservation.Verify(before, after, report); return; }
            var original = Unity2021ShaderSchema.Inspect(before); var converted = Unity2021ShaderSchema.Inspect(after);
            var schema = ShaderSerializationSchema.Read(before);
            var additions = original.Variants.Where(v => original.Programs[v.ProgramIndex].Keywords.Contains("STEREO_INSTANCING_ON")).ToArray();
            RequirePreserved(report.OriginalProgramCount == original.Programs.Count && report.OutputProgramCount == converted.Programs.Count
                && converted.Programs.Count == original.Programs.Count + additions.Length && converted.Parameters.Count == original.Parameters.Count
                && converted.Entries.Count == original.Entries.Count + additions.Length
                && original.Entries.Zip(converted.Entries, (a, b) => a.SequenceEqual(b)).All(v => v), "Original 2021 source program/parameter prefix or counts changed");
            RequirePreserved(converted.KeywordNames.SequenceEqual(original.KeywordNames.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }))
                && converted.KeywordFlags.SequenceEqual(original.KeywordFlags.Concat(new byte[] { 1 })), "Original 2021 source keyword table changed");
            var requirements = report.RuntimeRequirements.Where(r => r.Original2021Source != null).ToArray();
            RequirePreserved(requirements.Length == additions.Length
                && requirements.All(r => r.Kind == "UnadmittedOriginalShaderData" && !r.Original2021Source.RuntimeAdmissionAllowed
                    && r.Original2021Source.RequiresAllOriginalBufferBits && r.Original2021Source.RequiresOriginalNativeDispatch), "Original 2021 native source obligations are missing or admit execution");
            var views = report.RuntimeRequirements.Where(r => r.Kind == "OriginalConstantBufferViews").ToArray();
            var viewSources = requirements.Where(r => r.Original2021Source.OriginalBufferViewReads.Count != 0).ToArray();
            RequirePreserved(views.Length == viewSources.Length && views.Zip(viewSources, (view, source) =>
                view.BindingName == "OriginalProgram" + source.Original2021Source.OriginalProgramIndex
                && view.SubShaderIndex == source.SubShaderIndex && view.PassIndex == source.PassIndex).All(same => same),
                "Original constant-buffer view requirements differ from their source occurrences");
            var dataByOccurrence = additions.Select((variant, index) => new { variant, requirement = requirements[index] })
                .ToDictionary(item => item.variant, item => item.requirement);
            var owners = new Dictionary<Unity2021PlayerVariant, Tuple<int, int, AssetTypeValueField>>();
            var subshaders = Items(Field(before, "m_ParsedForm"), "m_SubShaders");
            for (int sub = 0; sub < subshaders.Count; sub++)
            {
                var passes = Items(subshaders[sub], "m_Passes");
                for (int pass = 0; pass < passes.Count; pass++)
                foreach (var variant in original.Variants.Where(v => new[] { "progVertex", "progFragment" }.Any(stage =>
                    ReferenceEquals(v.CommonParameters, Field(Field(passes[pass], stage), "m_CommonParameters")))))
                    owners.Add(variant, Tuple.Create(sub, pass, passes[pass]));
            }
            for (int i = 0; i < additions.Length; i++)
            {
                var source = additions[i]; var expected = original.Programs[source.ProgramIndex].Clone();
                expected.Keywords = expected.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray();
                var requirement = dataByOccurrence[source]; var data = requirement.Original2021Source;
                RequirePreserved(requirement.SubShaderIndex == owners[source].Item1 && requirement.PassIndex == owners[source].Item2
                    && data.OriginalProgramIndex == source.ProgramIndex, "Original 2021 source occurrence/pass ownership changed");
                var proof = Proof(source, data);
                RequirePreserved(proof.Success, "Original 2021 appended source proof cannot reproduce"); expected.Dxbc = proof.Program;
                RequirePreserved((proof.Report.OriginalBufferViewReads ?? System.Array.Empty<OriginalConstantBufferViewRead>())
                    .SequenceEqual(data.OriginalBufferViewReads), "Original 2021 unchanged buffer-view read obligations differ from the source proof");
                RequirePreserved(converted.Entries[original.Entries.Count + i].SequenceEqual(expected.Encode()), "Original 2021 source appended envelope changed protected source bytes");
                RequirePreserved(data.OriginalParameterIndex == source.ParameterIndex && data.OriginalPlayerBucket == source.Bucket
                    && data.AppendedVertexLayer == (source.StageName == "progVertex" && proof.Report.InsertedInstructionCount != 0)
                    && data.Plan.Stereo && data.Plan.Stage == (source.StageName == "progVertex" ? 1 : 0)
                    && data.LinkedOriginalProgramIndices.Count > 0, "Original 2021 native source association or source links changed");
            }
            var oldPasses = Items(Field(before, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            var newPasses = Items(Field(after, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")).ToArray();
            RequirePreserved(oldPasses.Length == newPasses.Length, "Original 2021 source pass count changed");
            for (int passIndex = 0; passIndex < oldPasses.Length; passIndex++)
            {
                var oldPass = oldPasses[passIndex]; var newPass = newPasses[passIndex];
                if (Number(oldPass, "m_Type") != 0) { Same(oldPass, newPass); continue; }
                var passAdditions = additions.Where(v => new[] { "progVertex", "progFragment" }.Any(stage =>
                    ReferenceEquals(v.CommonParameters, Field(Field(oldPass, stage), "m_CommonParameters")))).ToArray();
                PlayerKeywordSelection.Verify(oldPass, newPass, schema, original.KeywordNames.Length, passAdditions);
                foreach (var field in oldPass.Children.Where(f => f.FieldName != "m_SerializedKeywordStateMask"
                    && !new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }.Contains(f.FieldName))) Same(field, Field(newPass, field.FieldName));
                foreach (string stageName in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                {
                    var oldStage = Field(oldPass, stageName); var newStage = Field(newPass, stageName);
                    foreach (var field in oldStage.Children.Where(f => f.FieldName != "m_PlayerSubPrograms" && f.FieldName != "m_ParameterBlobIndices" && (!schema.HasStageKeywordMasks || f.FieldName != "m_SerializedKeywordStateMask"))) Same(field, Field(newStage, field.FieldName));
                    var stageAdditions = additions.Where(v => ReferenceEquals(v.CommonParameters, Field(oldStage, "m_CommonParameters"))).ToArray();
                    foreach (string arrayName in new[] { "m_PlayerSubPrograms", "m_ParameterBlobIndices" })
                    {
                        var oldBuckets = Items(oldStage, arrayName); var newBuckets = Items(newStage, arrayName);
                        RequirePreserved(oldBuckets.Count == newBuckets.Count, "Original 2021 source stage bucket count changed");
                        for (int bucket = 0; bucket < oldBuckets.Count; bucket++)
                        {
                            var oldRecords = Array(oldBuckets[bucket]).Children; var newRecords = Array(newBuckets[bucket]).Children;
                            var appended = stageAdditions.Where(v => v.Bucket == bucket).ToArray();
                            RequirePreserved(newRecords.Count == oldRecords.Count + appended.Length, "Original 2021 source stage append count changed");
                            for (int i = 0; i < oldRecords.Count; i++) Same(oldRecords[i], newRecords[i]);
                            for (int i = 0; i < appended.Length; i++)
                            {
                                if (arrayName == "m_ParameterBlobIndices") RequirePreserved(Number(newRecords[oldRecords.Count + i]) == appended[i].ParameterIndex, "Original 2021 source parameter reference changed");
                                else
                                {
                                    var expected = appended[i].Record.Clone();
                                    var data = dataByOccurrence[appended[i]].Original2021Source;
                                    var proof = Proof(appended[i], data);
                                    if (appended[i].StageName == "progVertex" && proof.Report.InsertedInstructionCount != 0)
                                        SetNumber(Field(expected, "m_ShaderRequirements"), Number(expected, "m_ShaderRequirements") | (1L << 21));
                                    SetNumber(Field(expected, "m_BlobIndex"), original.Entries.Count + System.Array.IndexOf(additions, appended[i]));
                                    var indices = Array(Field(expected, "m_KeywordIndices")); var marker = indices.Children[0].Clone(); SetNumber(marker, original.KeywordNames.Length);
                                    ReplaceArray(indices, indices.Children.Concat(new[] { marker }).ToList()); Same(expected, newRecords[oldRecords.Count + i]);
                                }
                            }
                        }
                    }
                }
            }
            StageConversionResult Proof(Unity2021PlayerVariant source, Original2021SourceData data)
            {
                int programIndex = source.ProgramIndex;
                if (data.UnobservedInstanceCarrier)
                {
                    RequirePreserved(source.StageName == "progVertex" && data.StaticFirstEye == null && !data.AppendedVertexLayer,
                        "Unobserved original 2021 instance carrier conflicts with another derivative mechanism");
                    var pass = owners[source].Item3;
                    var passVariants = original.Variants.Where(v => ReferenceEquals(owners[v].Item3, pass)).ToArray();
                    var domain = new HashSet<string>(passVariants.Where(v => v.StageName == "progVertex").SelectMany(v => original.Programs[v.ProgramIndex].Keywords)
                        .Intersect(passVariants.Where(v => v.StageName == "progFragment").SelectMany(v => original.Programs[v.ProgramIndex].Keywords), StringComparer.Ordinal), StringComparer.Ordinal);
                    var vp = original.Programs[programIndex];
                    var partners = passVariants.Where(v => v.StageName == "progFragment" && v.Bucket == source.Bucket
                        && original.Programs[v.ProgramIndex].Keywords.Contains("STEREO_INSTANCING_ON")
                        && vp.ProgramType == (original.Programs[v.ProgramIndex].ProgramType == 17 ? 15 : 16)
                        && vp.Keywords.Where(domain.Contains).OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(
                            original.Programs[v.ProgramIndex].Keywords.Where(domain.Contains).OrderBy(k => k, StringComparer.Ordinal))).ToArray();
                    RequirePreserved(partners.Length > 0 && data.LinkedOriginalProgramIndices.SequenceEqual(
                        partners.Select(p => p.ProgramIndex).Distinct().OrderBy(index => index)),
                        "Unobserved original 2021 instance carrier omits or changes a compatible fragment");
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    var plans = partners.Select(p => Unity2021OriginalSourceLayout.ReadWithSource(original.Parameters[p.ParameterIndex], p.CommonParameters,
                        names, 0, true, original.Programs[p.ProgramIndex].Dxbc).Plan).ToArray();
                    return D3D11Original2021Source.PreserveWithUnobservedCarrier(vp.Dxbc, data.Plan,
                        partners.Select(p => original.Programs[p.ProgramIndex].Dxbc).ToArray(), plans);
                }
                if (data.StaticFirstEye == null) return D3D11Original2021Source.Convert(original.Programs[programIndex].Dxbc, data.Plan);
                var mono = original.Variants.FirstOrDefault(v => v.ProgramIndex == data.StaticFirstEye.MonoProgramIndex
                    && v.ParameterIndex == data.StaticFirstEye.MonoParameterIndex && v.Bucket == data.StaticFirstEye.MonoPlayerBucket
                    && v.StageName == source.StageName && ReferenceEquals(v.CommonParameters, source.CommonParameters));
                RequirePreserved(mono != null && mono.StageName == source.StageName && mono.Bucket == source.Bucket
                    && ReferenceEquals(mono.CommonParameters, source.CommonParameters)
                    && original.Programs[mono.ProgramIndex].Bindings.SequenceEqual(original.Programs[programIndex].Bindings)
                    && mono.ParameterIndex == data.StaticFirstEye.MonoParameterIndex && mono.Bucket == data.StaticFirstEye.MonoPlayerBucket
                    && original.Programs[mono.ProgramIndex].Keywords.SequenceEqual(original.Programs[programIndex].Keywords.Where(k => k != "STEREO_INSTANCING_ON")),
                    "Static first-eye source descriptor differs from its paired original MONO record");
                return D3D11Original2021StaticFirstEyeSource.Convert(original.Programs[mono.ProgramIndex].Dxbc, original.Programs[programIndex].Dxbc, data.StaticFirstEye.Plan);
            }
            void Same(AssetTypeValueField a, AssetTypeValueField b) => RequirePreserved(a.WriteToByteArray().SequenceEqual(b.WriteToByteArray()), "Original 2021 source stage/shared metadata changed: " + a.FieldName);
        }
    }
}
