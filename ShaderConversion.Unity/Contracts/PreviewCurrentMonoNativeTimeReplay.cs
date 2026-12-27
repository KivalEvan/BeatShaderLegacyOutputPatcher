using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool CurrentMonoNativeTime;

        internal static void AuthenticateCurrentMonoNativeTime(byte[] bytes, ShaderConversionReport report)
            => AuthenticateCurrentMonoNativeInputs(bytes, report, CurrentMonoNativeTimeRole.RequireReport);

        internal static void AuthenticateCurrentAuthoredTime(byte[] bytes, ShaderConversionReport report)
        {
            AuthoredTimeNativeCameraRole.RequireReport(report);
            WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var untouched = tree.WriteToByteArray(false);
                const string version = "2019.3.2f1";
                if (assets.file.Metadata.UnityVersion != version)
                    throw new InvalidDataException("Authored-time camera replay differs from the exact original Unity source version.");
                var schema = ReadSerializationSchema(tree);
                if (schema.IsPlayer || schema.EntrySize != 12 || !schema.HasLocalKeywordArrays)
                    throw new NotSupportedException("Authored-time camera replay requires the complete original editor program table.");

                var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true).TargetPrograms.ToArray();
                if (programs.Length != report.OutputProgramCount)
                    throw new InvalidDataException("Authored-time camera replay lacks its complete four-original/four-appended program table.");

                var original = tree.Clone();
                try
                {
                    NormalizeAuthoredTimeSource(original, schema.EntrySize, version, programs.Take(report.OriginalProgramCount).ToArray());
                    MonoToSpiAuthoredTimeProfile.RequireOwner(original, version);
                }
                catch (UnsupportedShaderException failure)
                { throw new NotSupportedException("Authored-time exact source qualification rejected: " + failure.Message, failure); }
                catch (ShaderValidationException failure)
                { throw new InvalidDataException("Authored-time source metadata is malformed: " + failure.Message, failure); }

                var replayTree = original.Clone();
                ShaderRewrite replay;
                try { replay = MonoToSpiAuthoredTimeRule.PrepareIntrinsic(replayTree, version, false); }
                catch (UnsupportedShaderException failure)
                { throw new NotSupportedException("Authored-time exact source replay rejected: " + failure.Message, failure); }
                catch (ShaderValidationException failure)
                { throw new InvalidDataException("Authored-time exact source replay failed: " + failure.Message, failure); }

                var canonicalOutput = tree.Clone();
                RemoveAuthoredTimePipelineTag(canonicalOutput);
                bool normalizedTreeMatches = replayTree.WriteToByteArray(false).SequenceEqual(canonicalOutput.WriteToByteArray(false));
                bool originalProgramCountMatches = replay.OriginalPrograms.Count == report.OriginalProgramCount;
                bool outputProgramCountMatches = replay.OutputPrograms.Count == report.OutputProgramCount
                    && replay.OutputPrograms.Count == programs.Length;
                var programMismatchIndices = Enumerable.Range(0, Math.Min(replay.OutputPrograms.Count, programs.Length))
                    .Where(index => !replay.OutputPrograms[index].SequenceEqual(programs[index])).ToArray();
                bool reportShaderNameMatches = replay.Report.ShaderName == report.ShaderName;
                bool reportOriginalProgramCountMatches = replay.Report.OriginalProgramCount == report.OriginalProgramCount;
                bool reportOutputProgramCountMatches = replay.Report.OutputProgramCount == report.OutputProgramCount;
                bool reportMonoDescriptorMatches = replay.Report.MonoToSpi == null && report.MonoToSpi == null;
                bool reportConversionCountMatches = replay.Report.VertexConversions.Count == report.VertexConversions.Count;
                bool stageCountMatches = replay.Report.StageConversions.Count == report.StageConversions.Count;
                var stageMismatchIndices = Enumerable.Range(0, Math.Min(replay.Report.StageConversions.Count, report.StageConversions.Count))
                    .Where(index => !SameCurrentNativeTimeStage(replay.Report.StageConversions[index], report.StageConversions[index])).ToArray();
                bool cameraBufferCountMatches = replay.Report.RuntimeBufferPlans.Count == report.RuntimeBufferPlans.Count;
                var cameraBufferMismatchIndices = Enumerable.Range(0, Math.Min(replay.Report.RuntimeBufferPlans.Count, report.RuntimeBufferPlans.Count))
                    .Where(index => !new RuntimeBufferPlanSchema(replay.Report.RuntimeBufferPlans[index])
                        .Equals(new RuntimeBufferPlanSchema(report.RuntimeBufferPlans[index]))).ToArray();
                if (!normalizedTreeMatches || !originalProgramCountMatches || !outputProgramCountMatches || programMismatchIndices.Length != 0
                    || !reportShaderNameMatches || !reportOriginalProgramCountMatches || !reportOutputProgramCountMatches || !reportMonoDescriptorMatches
                    || !reportConversionCountMatches || !stageCountMatches || stageMismatchIndices.Length != 0
                    || !cameraBufferCountMatches || cameraBufferMismatchIndices.Length != 0)
                {
                    var mismatches = new System.Collections.Generic.List<string>();
                    if (!normalizedTreeMatches)
                    {
                        mismatches.Add("normalizedTree");
                        mismatches.AddRange(DescribeNormalizedTreeDifferences(replayTree, canonicalOutput)
                            .Select(difference => "normalizedTreeDiff=" + difference));
                    }
                    if (!originalProgramCountMatches) mismatches.Add("originalProgramCount");
                    if (!outputProgramCountMatches) mismatches.Add("outputProgramCount");
                    if (programMismatchIndices.Length != 0)
                    {
                        var originalProgramMismatches = programMismatchIndices.Where(index => index < report.OriginalProgramCount).ToArray();
                        var appendedProgramMismatches = programMismatchIndices.Where(index => index >= report.OriginalProgramCount).ToArray();
                        if (originalProgramMismatches.Length != 0) mismatches.Add("sourceProgramBytes[" + string.Join(",", originalProgramMismatches.Select(index => index.ToString())) + "]");
                        if (appendedProgramMismatches.Length != 0) mismatches.Add("appendedProgramBytes[" + string.Join(",", appendedProgramMismatches.Select(index => index.ToString())) + "]");
                    }
                    if (!reportShaderNameMatches) mismatches.Add("reportShaderName");
                    if (!reportOriginalProgramCountMatches) mismatches.Add("reportOriginalProgramCount");
                    if (!reportOutputProgramCountMatches) mismatches.Add("reportOutputProgramCount");
                    if (!reportMonoDescriptorMatches) mismatches.Add("reportMonoDescriptor");
                    if (!reportConversionCountMatches) mismatches.Add("reportVertexConversions");
                    if (!stageCountMatches) mismatches.Add("stageCount");
                    else if (stageMismatchIndices.Length != 0) mismatches.Add("stageReports[" + string.Join(",", stageMismatchIndices.Select(index => index.ToString())) + "]");
                    if (!cameraBufferCountMatches) mismatches.Add("cameraBufferCount");
                    else if (cameraBufferMismatchIndices.Length != 0) mismatches.Add("cameraBufferPlans[" + string.Join(",", cameraBufferMismatchIndices.Select(index => index.ToString())) + "]");
                    throw new InvalidDataException("Authored-time deterministic source replay differs in: " + string.Join(", ", mismatches) + ".");
                }

                AuthoredTimeNativeCameraRole.RequireReport(replay.Report);
                if (!tree.WriteToByteArray(false).SequenceEqual(untouched))
                    throw new InvalidDataException("Read-only authored-time camera authentication changed the stored Shader.");
                return true;
            });
        }

        private static string[] DescribeNormalizedTreeDifferences(AssetTypeValueField replay, AssetTypeValueField canonical)
        {
            const int maximumDifferences = 24;
            const int maximumVisitedFields = 16384;
            var differences = new List<string>(maximumDifferences);
            int visitedFields = 0;
            bool traversalCapped = false;
            CompareNormalizedFields(replay, canonical, "Shader", differences, maximumDifferences, maximumVisitedFields, ref visitedFields, ref traversalCapped);
            if (differences.Count == 0)
                differences.Add("root-bytes replay=" + RootSerializedFingerprint(replay) + " canonical=" + RootSerializedFingerprint(canonical));
            if (traversalCapped && differences.Count < maximumDifferences)
                differences.Add("field-visit-cap=" + maximumVisitedFields + "; remaining fields were not inspected");
            else if (differences.Count == maximumDifferences)
                differences.Add("diff-list-cap=" + maximumDifferences + "; additional field differences may be omitted");
            return differences.ToArray();
        }

        private static void CompareNormalizedFields(AssetTypeValueField replay, AssetTypeValueField canonical, string path,
            List<string> differences, int maximumDifferences, int maximumVisitedFields, ref int visitedFields, ref bool traversalCapped)
        {
            if (differences.Count >= maximumDifferences || traversalCapped) return;
            if (visitedFields >= maximumVisitedFields)
            {
                traversalCapped = true;
                return;
            }
            visitedFields++;

            string replaySchema = FieldSchemaSummary(replay);
            string canonicalSchema = FieldSchemaSummary(canonical);
            if (!string.Equals(replaySchema, canonicalSchema, StringComparison.Ordinal))
                differences.Add(path + " schema replay=" + replaySchema + " canonical=" + canonicalSchema
                    + " bytes replay=" + SerializedFieldFingerprint(replay) + " canonical=" + SerializedFieldFingerprint(canonical));
            if (differences.Count >= maximumDifferences) return;

            string replayValue = InlineValueSummary(replay);
            string canonicalValue = InlineValueSummary(canonical);
            if (!string.Equals(replayValue, canonicalValue, StringComparison.Ordinal))
                differences.Add(path + " value replay=" + replayValue + " canonical=" + canonicalValue
                    + " serialized replay=" + SerializedFieldFingerprint(replay) + " canonical=" + SerializedFieldFingerprint(canonical));
            if (differences.Count >= maximumDifferences) return;

            if (string.Equals(replaySchema, canonicalSchema, StringComparison.Ordinal)
                && string.Equals(replayValue, canonicalValue, StringComparison.Ordinal)
                && replay.Children.Count == 0 && canonical.Children.Count == 0
                && replay.Value?.ValueType != AssetValueType.ByteArray
                && canonical.Value?.ValueType != AssetValueType.ByteArray)
            {
                byte[] replayLeaf = replay.WriteToByteArray(false);
                byte[] canonicalLeaf = canonical.WriteToByteArray(false);
                if (!replayLeaf.SequenceEqual(canonicalLeaf))
                {
                    differences.Add(path + " serialized-leaf replay=length:" + replayLeaf.Length + ",sha256:" + Sha256(replayLeaf)
                        + " canonical=length:" + canonicalLeaf.Length + ",sha256:" + Sha256(canonicalLeaf));
                    if (differences.Count >= maximumDifferences) return;
                }
            }

            int commonChildren = Math.Min(replay.Children.Count, canonical.Children.Count);
            if (replay.Children.Count != canonical.Children.Count)
                differences.Add(path + " child-count replay=" + replay.Children.Count + " canonical=" + canonical.Children.Count);
            for (int index = 0; index < commonChildren && differences.Count < maximumDifferences && !traversalCapped; index++)
            {
                var replayChild = replay.Children[index];
                var canonicalChild = canonical.Children[index];
                string childName = replayChild.FieldName == canonicalChild.FieldName
                    ? replayChild.FieldName : "replay:" + replayChild.FieldName + "|canonical:" + canonicalChild.FieldName;
                string childPath = path + "." + childName + "[" + index + "]";
                CompareNormalizedFields(replayChild, canonicalChild, childPath, differences, maximumDifferences, maximumVisitedFields, ref visitedFields, ref traversalCapped);
            }
        }

        private static string FieldSchemaSummary(AssetTypeValueField field)
        {
            var template = field.TemplateField;
            string storedValueType = field.Value == null ? "null" : field.Value.ValueType.ToString();
            return "name=" + field.FieldName + ",type=" + field.TypeName + ",templateType=" + template.Type
                + ",templateValue=" + template.ValueType + ",array=" + template.IsArray + ",value=" + storedValueType
                + ",dummy=" + field.IsDummy;
        }

        private static string InlineValueSummary(AssetTypeValueField field)
        {
            if (field.Value == null) return "<null>";
            switch (field.Value.ValueType)
            {
                case AssetValueType.String:
                    return "string:" + QuotedSummary(field.AsString);
                case AssetValueType.Int32:
                    return "int32:" + field.AsInt;
                case AssetValueType.UInt32:
                    return "uint32:" + field.AsUInt;
                case AssetValueType.Int64:
                    return "int64:" + field.AsLong;
                case AssetValueType.UInt64:
                    return "uint64:" + field.AsULong;
                case AssetValueType.Bool:
                    return "bool:" + field.AsBool;
                case AssetValueType.Float:
                    return "float:" + field.AsFloat.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                case AssetValueType.ByteArray:
                    byte[] payload = field.AsByteArray;
                    return "bytes:length=" + (payload == null ? "null" : payload.Length.ToString())
                        + ",sha256=" + (payload == null ? "null" : Sha256(payload));
                case AssetValueType.Array:
                    return "array:children=" + field.Children.Count;
                default:
                    return field.Value.ValueType.ToString();
            }
        }

        private static string SerializedFieldFingerprint(AssetTypeValueField field)
        {
            if (field.Value?.ValueType == AssetValueType.ByteArray)
            {
                byte[] payload = field.AsByteArray;
                return "byte-payload length=" + (payload == null ? "null" : payload.Length.ToString())
                    + ",sha256=" + (payload == null ? "null" : Sha256(payload));
            }
            if (field.Children.Count != 0)
                return "child-backed count=" + field.Children.Count + ",type=" + field.TypeName;
            byte[] serialized = field.WriteToByteArray(false);
            return "length=" + serialized.Length + ",sha256=" + Sha256(serialized);
        }

        private static string RootSerializedFingerprint(AssetTypeValueField field)
        {
            byte[] serialized = field.WriteToByteArray(false);
            return "length=" + serialized.Length + ",sha256=" + Sha256(serialized);
        }

        private static string Sha256(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        }

        private static string QuotedSummary(string value)
        {
            if (value == null) return "null";
            string compact = value.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
            if (compact.Length > 96) compact = compact.Substring(0, 96) + "…";
            return "\"" + compact + "\"";
        }

        private static void NormalizeAuthoredTimeSource(AssetTypeValueField tree, int entrySize, string version, byte[][] originalPrograms)
        {
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) throw new NotSupportedException("Authored-time source replay cannot omit another authored subshader.");
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1) throw new NotSupportedException("Authored-time source replay cannot omit another authored pass.");
            var pass = passes[0];
            var retainedRecords = new Dictionary<string, List<AssetTypeValueField>>(StringComparer.Ordinal);
            var appendedRecords = new Dictionary<string, List<AssetTypeValueField>>(StringComparer.Ordinal);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var array = ShaderFields.Array(Get(Get(pass, stage), "m_SubPrograms"));
                var records = array.Children.ToList();
                var sourceRecords = records.Where(record => Number(record, "m_BlobIndex") < originalPrograms.Length).ToList();
                var addedRecords = records.Where(record => Number(record, "m_BlobIndex") >= originalPrograms.Length).ToList();
                var expected = stage == "progVertex" ? new[] { 0, 1 } : new[] { 2, 3 };
                var expectedAdded = stage == "progVertex" ? new[] { 4, 5 } : new[] { 6, 7 };
                if (!records.Select(record => Number(record, "m_BlobIndex")).SequenceEqual(expected.Concat(expectedAdded)))
                    throw new InvalidDataException("Authored-time replay cannot identify the exact ordered source/appended record cohort for " + stage + ".");
                retainedRecords.Add(stage, sourceRecords);
                appendedRecords.Add(stage, addedRecords);
            }

            var names = Items(pass, "m_NameIndices");
            if (names.Select(pair => Number(pair, "second")).Distinct().Count() != names.Count
                || names.Select(pair => Get(pair, "first").AsString).Distinct(StringComparer.Ordinal).Count() != names.Count)
                throw new InvalidDataException("Authored-time replay name map has duplicate indices or names.");
            var spi = names.Where(pair => Get(pair, "first").AsString == "STEREO_INSTANCING_ON").ToArray();
            var compatibility = names.Where(pair => Get(pair, "first").AsString == SupportContract.Keyword).ToArray();
            if (spi.Length != 1 || compatibility.Length != 1)
                throw new InvalidDataException("Authored-time replay lacks a unique appended SPI/compatibility selector pair.");
            long spiIndex = Number(spi[0], "second");
            long compatibilityIndex = Number(compatibility[0], "second");
            long originalMaximum = names.Select(pair => Number(pair, "second")).Where(index => index < spiIndex).DefaultIfEmpty(-1).Max();
            if (compatibilityIndex != spiIndex + 1 || spiIndex != originalMaximum + 1)
                throw new InvalidDataException("Authored-time replay does not have the exact adjacent selector append boundary.");

            var generatedNameSuffix = names.Where(pair => Number(pair, "second") > compatibilityIndex)
                .OrderBy(pair => Number(pair, "second")).ToArray();
            var generatedNames = generatedNameSuffix.Select(pair => Get(pair, "first").AsString).ToArray();
            bool validGeneratedSuffix = generatedNames.Length <= 2
                && generatedNames.Distinct(StringComparer.Ordinal).Count() == generatedNames.Length
                && generatedNames.All(name => name == "UnityStereoViewBuffer" || name == "unity_StereoMatrixVP")
                && !(generatedNames.Length == 2 && (generatedNames[0] != "UnityStereoViewBuffer" || generatedNames[1] != "unity_StereoMatrixVP"))
                && generatedNameSuffix.Select(pair => (long)Number(pair, "second")).SequenceEqual(
                    Enumerable.Range(0, generatedNameSuffix.Length).Select(index => compatibilityIndex + 1 + index));
            if (!validGeneratedSuffix)
                throw new InvalidDataException("Authored-time replay found names outside the exact generated camera-alias suffix.");

            foreach (var record in retainedRecords.Values.SelectMany(records => records))
            {
                RequireAuthoredTimeSourceNameReferencesBelow(record, spiIndex);
                foreach (string keywordField in new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    if (Items(record, keywordField).Any(index => index.AsInt >= spiIndex))
                        throw new InvalidDataException("Authored-time original source record references an appended selector/name index.");
            }
            foreach (var record in appendedRecords.Values.SelectMany(records => records))
                RequireAuthoredTimeAppendedSelectors(record, spiIndex, compatibilityIndex);

            long bufferAliasIndex = AuthoredTimeNameIndex(names, "UnityStereoViewBuffer");
            long matrixAliasIndex = AuthoredTimeNameIndex(names, "unity_StereoMatrixVP");
            foreach (var record in appendedRecords["progVertex"])
                RequireAuthoredTimeGeneratedCameraAliases(record, bufferAliasIndex, matrixAliasIndex);
            foreach (var record in appendedRecords["progFragment"])
                RequireAuthoredTimeNoGeneratedCameraAliasReferences(record, compatibilityIndex);

            foreach (string generatedName in generatedNames)
                if (AuthoredTimeNameIndex(names, generatedName) <= compatibilityIndex)
                    throw new InvalidDataException("Authored-time generated camera alias does not follow the selector boundary: " + generatedName + ".");

            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var array = ShaderFields.Array(Get(Get(pass, stage), "m_SubPrograms"));
                ShaderFields.ReplaceArray(array, retainedRecords[stage]);
            }
            ShaderFields.ReplaceArray(ShaderFields.Array(Get(pass, "m_NameIndices")), names
                .Where(pair => Number(pair, "second") < spiIndex).ToList());

            RemoveAuthoredTimePipelineTag(tree);
            ShaderMetadataAccess.ReadLayout(tree, entrySize, version, true).Write(originalPrograms);
        }

        private static long AuthoredTimeNameIndex(List<AssetTypeValueField> names, string name)
        {
            var matches = names.Where(pair => Get(pair, "first").AsString == name).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("Authored-time replay lacks the unique camera alias name " + name + ".");
            return Number(matches[0], "second");
        }

        private static void RequireAuthoredTimeSourceNameReferencesBelow(AssetTypeValueField field, long boundary)
        {
            if (field.FieldName == "m_NameIndex" && field.AsInt >= boundary)
                throw new InvalidDataException("Authored-time original source record references a generated name index.");
            foreach (var child in field.Children) RequireAuthoredTimeSourceNameReferencesBelow(child, boundary);
        }

        private static void RequireAuthoredTimeAppendedSelectors(AssetTypeValueField record, long spiIndex, long compatibilityIndex)
        {
            var indices = Items(record, "m_GlobalKeywordIndices").Select(index => index.AsInt).ToArray();
            if (indices.Length < 2 || indices[indices.Length - 2] != spiIndex || indices[indices.Length - 1] != compatibilityIndex
                || indices.Count(index => index == spiIndex) != 1 || indices.Count(index => index == compatibilityIndex) != 1)
                throw new InvalidDataException("Authored-time appended record does not retain the exact appended selector pair.");
        }

        private static void RequireAuthoredTimeGeneratedCameraAliases(AssetTypeValueField record, long bufferAliasIndex, long matrixAliasIndex)
        {
            var buffers = Items(record, "m_ConstantBuffers");
            var bindings = Items(record, "m_ConstantBufferBindings");
            if (buffers.Count != 2 || bindings.Count != 2)
                throw new InvalidDataException("Authored-time appended vertex record has an unexpected camera-buffer layout.");
            var frame = buffers[1];
            var binding = bindings[1];
            var matrices = Items(frame, "m_MatrixParams");
            if (Number(frame, "m_NameIndex") != bufferAliasIndex || Number(frame, "m_Size") != 1056
                || Number(binding, "m_NameIndex") != bufferAliasIndex || Number(binding, "m_Index") != 1
                || matrices.Count != 1 || Number(matrices[0], "m_NameIndex") != matrixAliasIndex
                || Number(matrices[0], "m_Index") != 512 || Number(matrices[0], "m_ArraySize") != 2)
                throw new InvalidDataException("Authored-time appended vertex record lacks the exact generated stereo camera aliases.");
        }

        private static void RequireAuthoredTimeNoGeneratedCameraAliasReferences(AssetTypeValueField record, long compatibilityIndex)
        {
            foreach (var child in record.Children) RequireNoNameIndexAtOrAbove(child, compatibilityIndex + 1);
        }

        private static void RequireNoNameIndexAtOrAbove(AssetTypeValueField field, long boundary)
        {
            if (field.FieldName == "m_NameIndex" && field.AsInt >= boundary)
                throw new InvalidDataException("Authored-time appended fragment unexpectedly references a generated camera alias.");
            foreach (var child in field.Children) RequireNoNameIndexAtOrAbove(child, boundary);
        }

        private static void RemoveAuthoredTimePipelineTag(AssetTypeValueField tree)
        {
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) throw new NotSupportedException("Authored-time pipeline-tag normalization requires the exact sole subshader.");
            var tagContainer = Get(subs[0], "m_Tags"); var tags = Items(tagContainer, "tags");
            var pipeline = tags.Where(pair => Get(pair, "first").AsString == "RenderPipeline").ToArray();
            if (pipeline.Length == 0) return;
            if (pipeline.Length != 1 || Get(pipeline[0], "second").AsString != "UniversalPipeline")
                throw new InvalidDataException("Authored-time replay found an unrecognized RenderPipeline tag mutation.");
            ShaderFields.ReplaceArray(ShaderFields.Array(Get(tagContainer, "tags")), tags.Where(pair => !ReferenceEquals(pair, pipeline[0])).ToList());
        }

        internal static void AuthenticateCurrentMonoNativeCamera(byte[] bytes, ShaderConversionReport report)
            => AuthenticateCurrentMonoNativeInputs(bytes, report, CurrentMonoNativeCameraRole.RequireReport);

        internal static void AuthenticateTimedSurfaceCamera(byte[] bytes, ShaderConversionReport report)
            => AuthenticateCurrentMonoNativeInputs(bytes, report, CurrentMonoRainbowSurfaceRole.RequireReport, allowAuthoredPrimary: true);

        private static void AuthenticateCurrentMonoNativeInputs(byte[] bytes, ShaderConversionReport report,
            Action<ShaderConversionReport> qualify, bool allowAuthoredPrimary = false)
        {
            qualify(report);
            WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var untouched = tree.WriteToByteArray(false);
                if (assets.file.Metadata.UnityVersion != report.MonoToSpi.SourceVersion)
                    throw new InvalidDataException("Current native-time replay differs from its original source version.");
                var schema = ReadSerializationSchema(tree);
                if (schema.IsPlayer || schema.EntrySize != 12 || !schema.HasLocalKeywordArrays)
                    throw new NotSupportedException("Current native-time replay requires the complete original editor program table.");
                var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true).TargetPrograms.ToArray();
                if (programs.Length != report.OutputProgramCount || report.OutputProgramCount != report.OriginalProgramCount * 2
                    || report.StageConversions.Count != report.OriginalProgramCount)
                    throw new InvalidDataException("Current native-time replay lacks complete original/added program coverage.");
                var intrinsic = tree.Clone(); var subs = Items(Get(intrinsic, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1)
                    throw new NotSupportedException("Current native-time replay cannot omit another source subshader/pass.");
                var pass = Items(subs[0], "m_Passes")[0]; var names = Items(pass, "m_NameIndices");
                var spi = names.Where(pair => Get(pair, "first").AsString == "STEREO_INSTANCING_ON").ToArray();
                var marker = names.Where(pair => Get(pair, "first").AsString == SupportContract.Keyword).ToArray();
                if (spi.Length != 1 || marker.Length != 1 || Get(marker[0], "second").AsLong != Get(spi[0], "second").AsLong + 1)
                    throw new InvalidDataException("Current native-time replay has no unique appended SPI/marker name boundary.");
                long boundary = Get(spi[0], "second").AsLong;
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var kept = Items(Get(pass, stage), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList();
                    ShaderFields.ReplaceArray(ShaderFields.Array(Get(Get(pass, stage), "m_SubPrograms")), kept);
                }
                ShaderFields.ReplaceArray(ShaderFields.Array(Get(pass, "m_NameIndices")), names.Where(pair => Get(pair, "second").AsLong < boundary).ToList());
                ShaderMetadataAccess.ReadLayout(intrinsic, schema.EntrySize, assets.file.Metadata.UnityVersion, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
                var authored = allowAuthoredPrimary
                    ? report.RuntimeRequirements.SingleOrDefault(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection")
                    : null;
                var expectedTree = untouched;
                var expectedRequirements = report.RuntimeRequirements;
                if (authored != null)
                {
                    var selection = authored.AuthoredSubshaderSelection;
                    if (selection == null || authored.BindingName != selection.TagName || authored.SubShaderIndex != 0 || authored.PassIndex != 0)
                        throw new InvalidDataException("Timed surface replay lost its exact scoped authored-primary witness.");
                    expectedTree = OriginalAuthoredSubshaderSelectionRule.VerifyPlayerSelectionMetadataAndRemoveTag(intrinsic,
                        tree, selection, false).WriteToByteArray(false);
                    intrinsic = OriginalAuthoredSubshaderSelectionRule.VerifyPlayerSelectionMetadataAndRemoveTag(intrinsic, intrinsic, selection, false);
                    expectedRequirements = report.RuntimeRequirements.Where(requirement => !ReferenceEquals(requirement, authored)).ToArray();
                }
                var replayTree = intrinsic.Clone();
                ShaderRewrite replay;
                try { replay = MonoToSpiShaderRule.PrepareIntrinsic(replayTree, assets.file.Metadata.UnityVersion, false); }
                catch (UnsupportedShaderException failure) { throw new NotSupportedException("Current native-time exact source replay rejected: " + failure.Message, failure); }
                catch (ShaderValidationException failure) { throw new InvalidDataException("Current native-time exact source replay failed: " + failure.Message, failure); }
                qualify(replay.Report);
                if (!replayTree.WriteToByteArray(false).SequenceEqual(expectedTree)
                    || replay.OriginalPrograms.Count != report.OriginalProgramCount || replay.OutputPrograms.Count != programs.Length
                    || !replay.OutputPrograms.Zip(programs, (left, right) => left.SequenceEqual(right)).All(same => same)
                    || replay.Report.StageConversions.Count != report.StageConversions.Count
                    || !replay.Report.StageConversions.Zip(report.StageConversions, SameCurrentNativeTimeStage).All(same => same)
                    || replay.Report.RuntimeBufferPlans.Count != report.RuntimeBufferPlans.Count
                    || !replay.Report.RuntimeBufferPlans.Zip(report.RuntimeBufferPlans, (left, right) => new RuntimeBufferPlanSchema(left).Equals(new RuntimeBufferPlanSchema(right))).All(same => same)
                    || replay.Report.RuntimeRequirements.Count != expectedRequirements.Count
                    || !replay.Report.RuntimeRequirements.Zip(expectedRequirements, (left, right) => left.Kind == right.Kind
                        && left.BindingName == right.BindingName && left.Detail == right.Detail && left.SubShaderIndex == right.SubShaderIndex
                        && left.PassIndex == right.PassIndex && left.NativeBuffer == null && right.NativeBuffer == null && left.NativeTexture == null && right.NativeTexture == null).All(same => same)
                    || !SameCurrentNativeTimeDescriptor(replay.Report.MonoToSpi, report.MonoToSpi))
                    throw new InvalidDataException("Current native-time original/added executable, consumed fields, cohort, metadata or complete report differs from deterministic replay.");
                if (!tree.WriteToByteArray(false).SequenceEqual(untouched)) throw new InvalidDataException("Read-only current native-time authentication changed the source Shader.");
                return true;
            });
        }
        private static bool SameCurrentNativeTimeDescriptor(MonoToSpiDescriptor left, MonoToSpiDescriptor right)
            => left.SourceVersion == right.SourceVersion && left.Variants.Count == right.Variants.Count
                && left.Pass.LightMode == right.Pass.LightMode && left.Pass.Lighting == right.Pass.Lighting
                && left.Pass.SeparateBlend == right.Pass.SeparateBlend && left.Pass.FogMode == right.Pass.FogMode
                && left.Pass.Values.Count == right.Pass.Values.Count && left.Pass.Values.Zip(right.Pass.Values, (a, b) => a.Field == b.Field && a.Value == b.Value && a.Property == b.Property).All(same => same)
                && left.Variants.Zip(right.Variants, (a, b) => a.Vertex == b.Vertex && a.VersionToken == b.VersionToken && a.HardwareTier == b.HardwareTier
                    && a.GlobalKeywords.SequenceEqual(b.GlobalKeywords) && a.LocalKeywords.SequenceEqual(b.LocalKeywords)
                    && a.ObjectToWorldSlot == b.ObjectToWorldSlot && a.ObjectBufferBytes == b.ObjectBufferBytes && a.ViewProjectionSlot == b.ViewProjectionSlot
                    && a.MaterialOnlyFragment == b.MaterialOnlyFragment && a.FragmentProgramUnchanged == b.FragmentProgramUnchanged && a.UsesFragmentDiscard == b.UsesFragmentDiscard).All(same => same);
        private static bool SameCurrentNativeTimeStage(StageConversionReport left, StageConversionReport right)
            => left.Stage == right.Stage && left.VersionToken == right.VersionToken && left.StereoInstancing == right.StereoInstancing
                && left.OriginalProgramIndex == right.OriginalProgramIndex && left.OriginalProgramSha256 == right.OriginalProgramSha256 && left.OutputProgramSha256 == right.OutputProgramSha256
                && left.OriginalInstructionCount == right.OriginalInstructionCount && left.UnchangedOriginalInstructionCount == right.UnchangedOriginalInstructionCount
                && left.InsertedInstructionCount == right.InsertedInstructionCount && left.EyeInputRegister == right.EyeInputRegister && left.EyeOutputRegister == right.EyeOutputRegister
                && left.EyeReadCount == right.EyeReadCount && left.IdentityScaleOffsetReadCount == right.IdentityScaleOffsetReadCount && left.StereoTextureSampleCount == right.StereoTextureSampleCount
                && left.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == right.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                && left.UsesFragmentDiscard == right.UsesFragmentDiscard && left.WritesFragmentDepth == right.WritesFragmentDepth
                && left.OriginalBufferViewReads == null && right.OriginalBufferViewReads == null
                && left.ChangedOriginalInstructionOffsets.SequenceEqual(right.ChangedOriginalInstructionOffsets)
                && left.OriginalInputs != null && right.OriginalInputs != null && left.OriginalInputs.Count == right.OriginalInputs.Count
                && left.OriginalInputs.Zip(right.OriginalInputs, (a, b) => a.Semantic == b.Semantic && a.SemanticIndex == b.SemanticIndex
                    && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register && a.SignatureMask == b.SignatureMask
                    && a.UsedMask == b.UsedMask && a.DeclaredMask == b.DeclaredMask && a.ConsumedMask == b.ConsumedMask).All(same => same);

    }
}
