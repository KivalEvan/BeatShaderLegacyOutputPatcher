using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private sealed class TessellationGeometryStage
        {
            internal int Index;
            internal OriginalTessellationSourceData Source;
            internal AssetTypeValueField OriginalRecord;
            internal byte[] Original, Generated;
            internal OriginalSpiPipelineStagePlan Plan;
        }

        // The original-SPI five-stage family has its own physical carrier. Replaying
        // the four-stage SPS converter would replace that independent source contract.
        private static IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> ValidateTessellationGeometryPrograms(
            AssetTypeValueField tree, ShaderConversionReport report, int passIndex, IReadOnlyDictionary<string, bool> states, string version)
        {
            var requirements = report.RuntimeRequirements.Where(r => r.OriginalTessellationSource != null).ToArray();
            Require(requirements.Length == report.StageConversions.Count && requirements.Length == report.OutputProgramCount - report.OriginalProgramCount,
                "Tessellation geometry requires complete source/output report associations.");
            var schema = ReadSerializationSchema(tree); TessellationProfile(!schema.IsPlayer, "Tessellation geometry requires embedded editor-schema programs.");
            var pure = typeof(ShaderConversionReport).Assembly;
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Tessellation geometry program table differs from its report.");
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[passIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree); var stages = new List<TessellationGeometryStage>();
            var kinds = new[] { 1, 3, 4, 2, 0 };
            foreach (var stageName in TessellationGeometryStages.Select((name, position) => new { name, position }))
            {
                var records = Items(Get(pass, stageName.name), "m_SubPrograms");
                var addedRecords = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                var domain = new HashSet<string>(addedRecords.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                var selected = addedRecords.Where(record => states.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                Require(selected.Length == 1, "Tessellation geometry requires one exact selected occurrence per stage.");
                var added = selected[0]; int index = Number(added, "m_BlobIndex"), at = index - report.OriginalProgramCount;
                Require(at >= 0 && at < requirements.Length, "Selected tessellation geometry occurrence lacks its positional report.");
                var requirement = requirements[at]; var source = requirement.OriginalTessellationSource;
                Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == passIndex && source.Stage == kinds[stageName.position]
                    && source.PreservesOriginalPipeline && source.UsesTessellation && source.UsesGeometry && source.StereoInstancing
                    && source.OriginalPipelineStages.SequenceEqual(kinds) && !source.RuntimeAdmissionAllowed
                    && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount,
                    "Selected tessellation geometry source/pass/stage identity differs.");
                TessellationProfile(source.SourceControl == null && source.StructuredSource == null
                    && source.OriginalInstanceArrays.Count == 0 && source.StaticFirstEye == null
                    && source.NativeFreeStaticCorrection == null && source.PairedStaticGeometryCorrection == null,
                    "Tessellation geometry requires strict finite source control without another correction or instance producer.");
                var original = records.Single(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                    && !Keywords(record, names, legacy).Contains(SupportContract.Keyword));
                var expected = original.Clone(); Get(expected, "m_BlobIndex").AsInt = index;
                var keyField = Get(expected, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices");
                var keys = keyField.TemplateField.IsArray ? keyField : Get(keyField, "Array");
                Require(keys.Children.Count != 0, "Tessellation geometry requires its original SPI selector.");
                var marker = keys.Children[0].Clone(); marker.AsInt = checked((int)names.Single(pair => pair.Value == SupportContract.Keyword).Key);
                keys.Children = keys.Children.Concat(new[] { marker }).ToList();
                keys.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(keys.Children.Count));
                Require(expected.WriteToByteArray(false).SequenceEqual(added.WriteToByteArray(false)),
                    "Tessellation geometry changes original selectors, model, bindings or native pass metadata.");
                ValidateTessellationNativeMetadata(original, source, names);
                var originalEnvelope = ReadTessellationEnvelope(programs[source.OriginalProgramIndex], original, names, legacy, schema);
                var addedEnvelope = ReadTessellationEnvelope(programs[index], added, names, legacy, schema);
                byte[] originalCode = originalEnvelope.Dxbc, generatedCode = addedEnvelope.Dxbc;
                var native = InvokeProof(pure.GetType("ShaderConversion.OriginalSpiPipelineSourceLayout", true), "Read", original,
                    (Func<long, string>)(key => names[key]), source.Stage, true, false, false, originalCode);
                stages.Add(new TessellationGeometryStage { Index = index, Source = source, OriginalRecord = original,
                    Original = originalCode, Generated = generatedCode, Plan = (OriginalSpiPipelineStagePlan)ProofMember(native, "Plan") });
            }
            Require(stages.All(stage => stages.Where(peer => peer != stage).All(peer =>
                stage.Source.LinkedOriginalProgramIndices.Contains(peer.Source.OriginalProgramIndex))),
                "Tessellation geometry selected cohort lacks a complete original stage partner.");
            var hull = stages[1]; byte[] hullCode = hull.Original;
            var camera = hull.Source.HullCameraCorrection;
            if (camera != null)
            {
                Require(hull.Source.PairedMonoProgramIndices.Contains(camera.MonoProgramIndex), "Hull camera correction lacks its retained MONO partner.");
                var monoRecords = Items(Get(pass, "progHull"), "m_SubPrograms").Where(record => Number(record, "m_BlobIndex") == camera.MonoProgramIndex
                    && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                Require(monoRecords.Length == 1, "Hull camera correction has no exact unique MONO occurrence.");
                var monoRecord = monoRecords[0]; var mono = ReadTessellationEnvelope(programs[camera.MonoProgramIndex], monoRecord, names, legacy, schema);
                var stereo = ReadTessellationEnvelope(programs[hull.Source.OriginalProgramIndex], hull.OriginalRecord, names, legacy, schema);
                Require(Number(monoRecord, "m_ShaderHardwareTier") == Number(hull.OriginalRecord, "m_ShaderHardwareTier")
                    && Number(monoRecord, "m_GpuProgramType") == Number(hull.OriginalRecord, "m_GpuProgramType")
                    && mono.Keywords.SequenceEqual(stereo.Keywords.Where(key => key != "STEREO_INSTANCING_ON"))
                    && mono.LocalKeywords.SequenceEqual(stereo.LocalKeywords),
                    "Hull camera MONO/SPI model, tier or complete feature cohort differs.");
                Require(camera.MonoProgramSha256 == PreviewCameraCaptureArtifact.Hash(mono.Dxbc)
                    && camera.StereoProgramSha256 == PreviewCameraCaptureArtifact.Hash(hull.Original), "Hull camera original hashes differ.");
                var sourceLayout = pure.GetType("ShaderConversion.OriginalSpiSourceLayout", true);
                var monoFields = InvokeProof(sourceLayout, "Read", monoRecord, (Func<long, string>)(key => names[key]), 0, false);
                var stereoFields = InvokeProof(sourceLayout, "Read", hull.OriginalRecord, (Func<long, string>)(key => names[key]), 0, true);
                var pair = (OriginalStaticFirstEyePlan)InvokeProof(pure.GetType("ShaderConversion.OriginalSpiStaticFirstEyeProfile", true), "Read",
                    monoRecord, monoFields, hull.OriginalRecord, stereoFields, (Func<long, string>)(key => names[key]));
                string FieldKey(OriginalStaticFirstEyeField f) => f.MonoRegister + ":" + f.MonoRow + ":" + f.StereoRegister + ":" + f.StereoRow
                    + ":" + f.Rows + ":" + f.Mask + ":" + f.EyeStrideRows;
                Require(pair.Fields.Select(FieldKey).SequenceEqual(camera.Fields.Select(FieldKey)), "Hull camera complete field correspondence differs.");
                var corrected = D3D11OriginalSpiHullCamera.Convert(mono.Dxbc, hull.Original, pair);
                Require(corrected.Success, "Hull camera correction cannot independently replay: " + string.Join("; ", corrected.Diagnostics));
                hullCode = corrected.Program;
            }
            var topology = hull.Source.TopologyApproximation;
            if (topology != null)
            {
                Require(topology.OriginalProgramIndex == hull.Source.OriginalProgramIndex
                    && topology.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(hull.Original), "Hull topology source identity differs.");
                var corrected = D3D11OriginalSpiPointTopology.Convert(hullCode, stages[3].Original);
                Require(corrected.Success && corrected.Report.ChangedOriginalInstructionOffsets.SequenceEqual(topology.ChangedInstructionOffsets),
                    "Hull point topology cannot replay after the camera correction: " + string.Join("; ", corrected.Diagnostics));
                hullCode = corrected.Program;
            }
            Require(stages.Where(stage => stage.Source.Stage != 3).All(stage => stage.Source.HullCameraCorrection == null && stage.Source.TopologyApproximation == null),
                "Hull corrections cannot appear on another tessellation geometry stage.");
            foreach (var stage in stages)
            {
                byte[] expectedCode = stage.Source.Stage == 3 ? hullCode : stage.Original;
                Require(expectedCode.SequenceEqual(stage.Generated), "Tessellation geometry executable differs from its complete ordered correction replay.");
                var conversion = report.StageConversions[stage.Index - report.OriginalProgramCount];
                Require(conversion.Stage == (stage.Source.Stage == 1 ? "Vertex" : stage.Source.Stage == 3 ? "Hull" : stage.Source.Stage == 4 ? "Domain" : stage.Source.Stage == 2 ? "Geometry" : "Fragment")
                    && conversion.StereoInstancing && conversion.OriginalProgramIndex == stage.Source.OriginalProgramIndex
                    && conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(stage.Original)
                    && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(stage.Generated), "Tessellation geometry stage provenance differs.");
                var envelope = ReadTessellationEnvelope(programs[stage.Source.OriginalProgramIndex], stage.OriginalRecord, names, legacy, schema);
                envelope.Dxbc = expectedCode;
                var added = ShaderMetadataAccess.ParseProgram(programs[stage.Index]);
                envelope.Keywords = added.Keywords;
                Require(EncodeTessellationEnvelope(envelope).SequenceEqual(programs[stage.Index]), "Tessellation geometry opaque envelope or local selectors changed.");
            }
            Require((camera == null || camera.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(hullCode))
                && (topology == null || topology.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(hullCode)), "Hull final correction hashes differ.");
            var linked = D3D11OriginalSpiPipelineSource.ValidateLink(stages.Select(stage => stage.Generated).ToArray(), stages.Select(stage => stage.Plan).ToArray(), out var reports);
            Require(linked.Success, "Strict tessellation geometry stage/patch/finite-emission chain: " + string.Join("; ", linked.Diagnostics));
            // The GS is the sole rasterizer stage. A viewport or DS layer output would
            // need a different target/capability contract, not this controlled route.
            var parser = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcOriginalPipelineFormat", true);
            foreach (var stage in stages)
            {
                var parsed = InvokeProof(parser, "Parse", stage.Generated, stage.Source.Stage);
                var output = ((IEnumerable)ProofMember(parsed, "Outputs")).Cast<object>().ToArray();
                var input = ((IEnumerable)ProofMember(parsed, "Inputs")).Cast<object>().ToArray();
                Require(input.Concat(output).All(item => Convert.ToInt32(ProofMember(item, "SystemValue")) != 5), "Tessellation geometry cannot supply viewport-index semantics.");
                Require(output.Count(item => Convert.ToInt32(ProofMember(item, "SystemValue")) == 4) == (stage.Source.Stage == 2 ? 1 : 0),
                    "Tessellation geometry requires its layer output only at the geometry rasterizer stage.");
            }
            return PreviewVertexInputLivenessProof.ReadTessellation(stages[0].Original, stages[0].OriginalRecord,
                reports[1].OriginalInputs, reports[2].OriginalInputs, stages.Select(stage => new { stage.Index, stage.Source.Stage,
                    stage.Source.OriginalProgramIndex, OriginalSha256 = PreviewCameraCaptureArtifact.Hash(stage.Original),
                    GeneratedSha256 = PreviewCameraCaptureArtifact.Hash(stage.Generated) }).ToArray(), geometry: true);
        }
    }
}
