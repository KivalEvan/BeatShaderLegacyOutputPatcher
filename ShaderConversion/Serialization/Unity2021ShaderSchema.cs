using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class Unity2021ShaderInspection
    {
        internal List<byte[]> Entries;
        internal Dictionary<int, UnityProgram> Programs;
        internal Dictionary<int, Unity2021Parameters> Parameters;
        internal readonly List<Unity2021PlayerVariant> Variants = new List<Unity2021PlayerVariant>();
        internal int PlayerRecordCount, ParameterReferenceCount;
        internal string[] KeywordNames;
        internal byte[] KeywordFlags;
        internal long[] StageCounts;
    }

    internal sealed class Unity2021PlayerVariant
    {
        internal AssetTypeValueField Record, ParameterReference, CommonParameters;
        internal int ProgramIndex, ParameterIndex, Bucket;
        internal string StageName;
        // Native 2021.3 D3D exports use buckets 0/1/2 for the three graphics
        // tiers and bucket 3 for compiler-collapsed, tier-independent records.
        internal bool IsTierIndependent => Bucket == 3;
    }

    internal static class Unity2021ShaderSchema
    {
        internal static void RejectConversion(AssetTypeValueField tree)
        {
            var inspection = Inspect(tree);
            var dependencies = ShaderDependencyRequirements.Describe(tree, "2021.3.16f1");
            throw new UnsupportedShaderException("2021.3 program/parameter envelopes round-trip ("
                + inspection.Programs.Count + " programs, " + inspection.Parameters.Count
                + " parameter entries with native-verified positional tier associations), but compatibility serialization is blocked. "
                + DescribePlayerModes(inspection)
                + " Native selection/reflection of the stored compatibility program and its common/variant buffer bindings remain unverified. "
                + "ShaderData.Pass.CompileVariant requires a source snippet and does not supply this evidence for loaded player-form shaders. "
                + "Original SPI/object-instancing programs are not SPS conversion sources."
                + (dependencies == null ? "" : " " + dependencies));
        }

        private static string DescribePlayerModes(Unity2021ShaderInspection inspection)
        {
            bool Has(Unity2021PlayerVariant variant, string keyword) => inspection.Programs[variant.ProgramIndex].Keywords.Contains(keyword);
            var modes = new[]
            {
                new KeyValuePair<string, int>("MONO", inspection.Variants.Count(v => !Has(v, "UNITY_SINGLE_PASS_STEREO")
                    && !Has(v, "STEREO_INSTANCING_ON") && !Has(v, "STEREO_MULTIVIEW_ON") && !Has(v, "STEREO_CUBEMAP_RENDER_ON"))),
                new KeyValuePair<string, int>("SPS", inspection.Variants.Count(v => Has(v, "UNITY_SINGLE_PASS_STEREO"))),
                new KeyValuePair<string, int>("SPI", inspection.Variants.Count(v => Has(v, "STEREO_INSTANCING_ON"))),
                new KeyValuePair<string, int>("MULTIVIEW", inspection.Variants.Count(v => Has(v, "STEREO_MULTIVIEW_ON"))),
                new KeyValuePair<string, int>("CUBEMAP", inspection.Variants.Count(v => Has(v, "STEREO_CUBEMAP_RENDER_ON"))),
                new KeyValuePair<string, int>("INSTANCING_ON", inspection.Variants.Count(v => Has(v, "INSTANCING_ON"))),
                new KeyValuePair<string, int>("PROCEDURAL_INSTANCING_ON", inspection.Variants.Count(v => Has(v, "PROCEDURAL_INSTANCING_ON")))
            };
            return "Compiled player records=" + inspection.Variants.Count.ToString(CultureInfo.InvariantCulture)
                + "; active keyword record counts (not declarations)=["
                + string.Join(",", modes.Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)))
                + "]; stageCounts=[" + string.Join(",", inspection.StageCounts.Select(n => n.ToString(CultureInfo.InvariantCulture))) + "].";
        }

        internal static Unity2021ShaderInspection Inspect(AssetTypeValueField tree, bool validatePartial = false)
            => Inspect(tree, out _, validatePartial);

        internal static Unity2021ShaderInspection Inspect(AssetTypeValueField tree, out ShaderProgramLayout layout,
            bool validatePartial = false, bool converted = false)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            var form = Field(tree, "m_ParsedForm");
            var names = Items(form, "m_KeywordNames").Select(f => f.AsString).ToArray();
            var flagsField = ArrayValue(Field(form, "m_KeywordFlags"));
            RequireValid(flagsField.Value != null && (flagsField.Value.ValueType == AssetValueType.ByteArray
                || flagsField.Value.ValueType == AssetValueType.Array), "Invalid 2021 keyword flag array");
            var flags = flagsField.Value.ValueType == AssetValueType.ByteArray
                ? (byte[])flagsField.AsByteArray.Clone()
                : flagsField.Children.Select(f => checked((byte)Number(f))).ToArray();
            RequireLimit(names.Length <= 256, "Invalid 2021 shader keyword table");
            RequireValid(names.Length == flags.Length
                && names.All(n => !string.IsNullOrEmpty(n)) && names.Distinct(StringComparer.Ordinal).Count() == names.Length,
                "Invalid 2021 shader keyword table");
            // Exact native keyword APIs and controlled global/local exports
            // establish 0 (overridable/global) and 1 (local). Other bits remain
            // outside this bounded reader's verified contract.
            if (!validatePartial) Require(flags.All(f => f == 0 || f == 1), "Unsupported 2021 shader keyword flags");
            layout = ShaderProgramLayout.Read(tree, 12, converted: converted);
            var result = new Unity2021ShaderInspection
            {
                Entries = layout.TargetPrograms,
                Programs = new Dictionary<int, UnityProgram>(), Parameters = new Dictionary<int, Unity2021Parameters>(),
                KeywordNames = names, KeywordFlags = flags, StageCounts = Items(tree, "stageCounts").Select(Number).ToArray()
            };
            int Index(AssetTypeValueField field)
            {
                var index = Number(field); RequireValid(index >= 0 && index < result.Entries.Count, "Invalid 2021 blob index"); return (int)index;
            }
            var programReferences = new HashSet<int>();
            var parameterReferences = new HashSet<int>();
            var completeAssociations = true;

            void InspectRecord(AssetTypeValueField record, AssetTypeValueField reference,
                AssetTypeValueField common, int bucket, string stageName)
            {
                var index = Index(Field(record, "m_BlobIndex"));
                var parameterIndex = Index(reference);
                programReferences.Add(index);
                parameterReferences.Add(parameterIndex);

                long[] ReadKeywords()
                {
                    var indices = Items(record, "m_KeywordIndices").Select(Number).ToArray();
                    RequireLimit(indices.Length <= 256, "Invalid 2021 player keyword indices");
                    RequireValid(indices.All(k => k >= 0 && k < names.Length) && indices.Distinct().Count() == indices.Length,
                        "Invalid 2021 player keyword indices");
                    return indices;
                }

                var keywords = validatePartial ? ReadKeywords() : null;
                var parameterKnown = true;
                if (validatePartial)
                {
                    // Parameter entries have their own discriminator and do not depend
                    // on understanding the associated program envelope or DXBC.
                    try
                    {
                        if (!result.Parameters.ContainsKey(parameterIndex))
                            result.Parameters.Add(parameterIndex, Unity2021Parameters.Parse(result.Entries[parameterIndex]));
                    }
                    catch (UnsupportedShaderException) { parameterKnown = false; }
                }

                UnityProgram program;
                try
                {
                    if (!result.Programs.TryGetValue(index, out program))
                    {
                        program = UnityProgram.Parse(result.Entries[index]);
                        RequireValid(program.Version == 202012090, "2021 program envelope cannot round-trip exactly");
                        RequirePreserved(program.Encode().SequenceEqual(result.Entries[index]), "2021 program envelope cannot round-trip exactly");
                        result.Programs.Add(index, program);
                    }
                }
                catch (UnsupportedShaderException) when (validatePartial) { return; }

                if (validatePartial)
                {
                    try
                    {
                        var validation = ShaderConversion.Core.D3D11ProgramValidator.Validate(program.Dxbc);
                        RequireProgram(validation.RejectionKind, "DXBC: " + string.Join("; ", validation.Diagnostics));
                    }
                    catch (UnsupportedShaderException)
                    {
                        // Unknown DXBC instructions do not invalidate the parsed
                        // envelope's independently checkable metadata contract.
                    }
                }
                else keywords = ReadKeywords();

                RequireValid(program.ProgramType == Number(record, "m_GpuProgramType")
                    && program.Keywords.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(
                        keywords.Select(k => names[(int)k]).OrderBy(k => k, StringComparer.Ordinal)), "2021 player metadata/program mismatch");
                result.PlayerRecordCount++;
                if (!parameterKnown) return;
                if (!result.Parameters.ContainsKey(parameterIndex))
                    result.Parameters.Add(parameterIndex, Unity2021Parameters.Parse(result.Entries[parameterIndex]));
                result.ParameterReferenceCount++;
                result.Variants.Add(new Unity2021PlayerVariant
                {
                    Record = record, ParameterReference = reference, CommonParameters = common,
                    ProgramIndex = index, ParameterIndex = parameterIndex,
                    Bucket = bucket, StageName = stageName
                });
            }

            void InspectStage(AssetTypeValueField pass, AssetTypeValueField stage, string stageName, Dictionary<long, string> passNames)
            {
                var mask = PlayerKeywordSelection.Read(pass, stageName, schema, names.Length);
                var editorRecords = Items(stage, "m_SubPrograms");
                RequireLimit(editorRecords.Count <= UnityProgramTable.MaximumInputProgramCount, "Stage variant limit exceeded");
                if (!validatePartial)
                    Require(editorRecords.Count == 0, "2021 editor subprograms require a separate verified schema adapter");
                else if (editorRecords.Count != 0)
                    completeAssociations = false;

                var common = Field(stage, "m_CommonParameters");
                ValidateCommon(common, passNames);
                var playerBuckets = Items(stage, "m_PlayerSubPrograms");
                var parameterBuckets = Items(stage, "m_ParameterBlobIndices");
                Require((playerBuckets.Count == 0 || playerBuckets.Count == 4) && (parameterBuckets.Count == 0 || parameterBuckets.Count == 4),
                    "Unsupported 2021 player/parameter tier buckets");
                RequireValid(playerBuckets.Count == parameterBuckets.Count, "Unsupported 2021 player/parameter tier buckets");
                var stageRecordCount = 0;
                for (var bucket = 0; bucket < playerBuckets.Count; bucket++)
                {
                    var records = Array(playerBuckets[bucket]).Children;
                    var references = Array(parameterBuckets[bucket]).Children;
                    RequireValid(records.Count == references.Count, "2021 player/parameter association length mismatch");
                    RequireLimit(records.Count <= UnityProgramTable.MaximumInputProgramCount - stageRecordCount, "Stage variant limit exceeded");
                    stageRecordCount += records.Count;
                    for (var position = 0; position < records.Count; position++)
                    {
                        RequireValid(Items(records[position], "m_KeywordIndices").All(k => mask.Contains(Number(k))),
                            "Player program selector contains a keyword outside its stage mask");
                        InspectRecord(records[position], references[position], common, bucket, stageName);
                    }
                }
            }

            var subshaders = Items(form, "m_SubShaders");
            RequireLimit(subshaders.Count <= 16, "Invalid subshader count");
            foreach (var subshader in subshaders)
            {
                var passes = Items(subshader, "m_Passes");
                RequireLimit(passes.Count <= 64, "Invalid shader pass count");
                foreach (var pass in passes)
                {
                    var passNames = new Dictionary<long, string>();
                    foreach (var pair in Items(pass, "m_NameIndices"))
                    {
                        var index = Number(pair, "second");
                        RequireValid(index >= 0 && !passNames.ContainsKey(index), "Invalid 2021 pass name index");
                        passNames.Add(index, Text(pair, "first"));
                    }
                    foreach (var stageName in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    {
                        try { InspectStage(pass, Field(pass, stageName), stageName, passNames); }
                        catch (UnsupportedShaderException) when (validatePartial) { completeAssociations = false; }
                    }
                }
            }
            RequireValid(!programReferences.Overlaps(parameterReferences), "2021 program/parameter entry roles overlap");
            if (completeAssociations)
                RequireValid(programReferences.Count + parameterReferences.Count == result.Entries.Count, "Unreferenced 2021 shader blob entries");
            return result;
        }

        private static AssetTypeValueField ArrayValue(AssetTypeValueField field)
            => field.TemplateField.IsArray ? field : Field(field, "Array");

        private static void ValidateCommon(AssetTypeValueField common, Dictionary<long, string> names)
        {
            void Name(AssetTypeValueField field)
                => RequireValid(names.ContainsKey(Number(field, "m_NameIndex")), "Missing 2021 common-parameter name index");
            foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams", "m_TextureParams", "m_BufferParams", "m_ConstantBufferBindings", "m_UAVParams" })
                foreach (var field in Items(common, kind)) Name(field);
            foreach (var buffer in Items(common, "m_ConstantBuffers"))
            {
                Name(buffer); var size = Number(buffer, "m_Size");
                RequireValid(size > 0 && size % 16 == 0, "Invalid 2021 common constant-buffer size");
                RequireLimit(size <= 65536, "Invalid 2021 common constant-buffer size");
                RequireValid(Field(buffer, "m_IsPartialCB").Value.ValueType == AssetValueType.Bool, "Missing 2021 partial-buffer flag");
                foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams", "m_StructParams" })
                    foreach (var field in Items(buffer, kind)) Name(field);
            }
        }
    }
}
