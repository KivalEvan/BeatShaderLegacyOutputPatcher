using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool RetainedSourceHasNoObjectInstancingPrograms;

        internal static bool HasRetainedSourceWithoutObjectInstancing(PreparationArchive artifact, ShaderConversionReport report)
            => WithMaterialTree(artifact, report, (tree, assets, manager) => HasRetainedSourceWithoutObjectInstancing(tree, assets, report));

        // Capability retention only: this proof covers unscheduled original passes too.
        // It grants no pass scheduling, input provider or object-instancing execution.
        internal static bool HasRetainedSourceWithoutObjectInstancing(AssetTypeValueField tree,
            AssetsFileInstance assets, ShaderConversionReport report)
        {
            if (report.OriginalProgramCount <= 0 || report.OutputProgramCount != 2L * report.OriginalProgramCount
                || report.OutputProgramCount > 2048 || report.StageConversions.Count != report.OriginalProgramCount
                || report.StageConversions.Any(stage => stage.OriginalInputs == null)
                || report.StageConversions.SelectMany(stage => stage.OriginalInputs).Any(input => input.SystemValue == 8
                    || input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                || report.RuntimeRequirements.Any(requirement => requirement.ObjectInstancing != null || requirement.InstanceStage != null
                    || requirement.OriginalInstanceSource != null || requirement.OriginalMonoInstanceBank != null
                    || requirement.Kind.StartsWith("OriginalProceduralParticle", StringComparison.Ordinal))) return false;
            var schema = ReadSerializationSchema(tree);
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (schema.IsPlayer || subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Count > 64) return false;
            bool legacy = UsesLegacyKeywordSchema(tree);
            foreach (var pass in passes)
            {
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Get(pass, "m_HasInstancingVariant").AsBool
                    || schema.HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage => pass.Children.Any(child => child.FieldName == stage)
                        && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return false;
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    if (records.Count == 0 || records.Count > 2048) return false;
                    if (records.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)
                        || Items(record, "m_ConstantBuffers").Any(buffer => names[Number(buffer, "m_NameIndex")].StartsWith("UnityInstancing_", StringComparison.Ordinal)
                            || names[Number(buffer, "m_NameIndex")] == "UnityDrawCallInfo"))) return false;
                }
            }
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpsSource != null).ToArray();
            if (sources.Length != report.StageConversions.Count
                || sources.Any(requirement => requirement.OriginalSpsSource.ProceduralParticle != null
                    || requirement.OriginalSpsSource.Buffers.Any(buffer => buffer.Layout.SourceBufferName.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                        || buffer.Layout.SourceBufferName == "UnityDrawCallInfo"))) return false;
            Require(sources.Select(requirement => requirement.OriginalSpsSource.OriginalProgramIndex).Distinct().Count() == sources.Length
                && sources.Select(requirement => requirement.OriginalSpsSource.OriginalProgramIndex).OrderBy(index => index)
                    .SequenceEqual(Enumerable.Range(0, report.OriginalProgramCount)),
                "Retained capability source reports do not cover the exact original program table.");
            if (sources.Any(requirement => requirement.OriginalSpsSource.CompatibilityOccurrence != null))
                ValidateOriginalSourceOccurrences(tree, report, sources, legacy);
            foreach (var requirement in sources)
            {
                var source = requirement.OriginalSpsSource;
                Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                    && source.LinkedOriginalProgramIndices.All(index => sources.Any(peer => peer.SubShaderIndex == requirement.SubShaderIndex
                        && peer.PassIndex == requirement.PassIndex && peer.OriginalSpsSource.Stage != source.Stage
                        && peer.OriginalSpsSource.StereoInstancing == source.StereoInstancing && peer.OriginalSpsSource.OriginalProgramIndex == index)),
                    "Retained capability source has an incomplete producer/consumer association.");
            }
            var programs = ReadCaptureVariantPrograms(tree, assets);
            Require(programs.Length == report.OutputProgramCount, "Retained capability program table differs from its report.");
            if (report.StructuralStageOccurrences != null)
                ReadStructuralStageOccurrences(tree, assets, report, programs);
            var original = new HashSet<int>(); var added = new HashSet<int>(); var associated = new HashSet<int>();
            var envelopes = new Dictionary<int, UnityProgram>();
            UnityProgram Envelope(int index)
            {
                Require(index >= 0 && index < programs.Length, "Retained capability record has no exact physical program.");
                if (!envelopes.TryGetValue(index, out var envelope))
                {
                    envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                    var dxbc = envelope.Dxbc;
                    var valid = D3D11ProgramValidator.Validate(dxbc);
                    Require(valid.Success, "Retained capability executable is not completely understood: " + string.Join("; ", valid.Diagnostics));
                    envelopes.Add(index, envelope);
                }
                return envelope;
            }
            for (int pi = 0; pi < passes.Count; pi++)
            {
                var pass = passes[pi];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    for (int ri = 0; ri < records.Count; ri++)
                    {
                        var record = records[ri]; int index = Number(record, "m_BlobIndex");
                        var envelope = Envelope(index);
                        ValidateAssociatedCameraEnvelope(envelope, programs[index], record, names, legacy, schema);
                        bool compatibility = Keywords(record, names, legacy).Contains(SupportContract.Keyword);
                        if (!compatibility)
                        {
                            Require(index < report.OriginalProgramCount && original.Add(index), "Retained capability original occurrence is missing or ambiguous.");
                            if (!HasNoOriginalInstanceId(envelope.Dxbc)) return false;
                            continue;
                        }
                        int conversionIndex = index - report.OriginalProgramCount;
                        Require(conversionIndex >= 0 && conversionIndex < report.StageConversions.Count && added.Add(index),
                            "Retained capability added occurrence is missing or ambiguous.");
                        var conversion = report.StageConversions[conversionIndex];
                        var sourceRequirement = sources.SingleOrDefault(requirement => requirement.OriginalSpsSource.OriginalProgramIndex == conversion.OriginalProgramIndex);
                        Require(sourceRequirement != null && sourceRequirement.SubShaderIndex == 0 && sourceRequirement.PassIndex == pi,
                            "Retained capability source has no exact pass association.");
                        var source = sourceRequirement.OriginalSpsSource;
                        var originals = records.Where(candidate => Number(candidate, "m_BlobIndex") == source.OriginalProgramIndex
                            && !Keywords(candidate, names, legacy).Contains(SupportContract.Keyword)
                            && MatchesOriginalSourceRecord(candidate, record, names, legacy, source)).ToArray();
                        Require(originals.Length == 1 && source.Stage == (stage == "progVertex" ? 1 : 0),
                            "Retained capability source has no exact complete selector/model/tier/native-binding record.");
                        int type = Number(record, "m_GpuProgramType"); bool vertex = stage == "progVertex";
                        uint version = (vertex ? 0x10000u : 0u) | (type == (vertex ? 15 : 17) ? 0x40u : 0x50u);
                        Require(conversion.OriginalProgramIndex == source.OriginalProgramIndex && associated.Add(source.OriginalProgramIndex)
                            && (type == (vertex ? 15 : 17) || type == (vertex ? 16 : 18)) && conversion.VersionToken == version
                            && conversion.Stage == (vertex ? "Vertex" : "Fragment")
                            && conversion.StereoInstancing == source.StereoInstancing
                            && conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(Envelope(source.OriginalProgramIndex).Dxbc)
                            && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(envelope.Dxbc),
                            "Retained capability report differs from its exact original/added stage executable.");
                    }
                }
            }
            Require(original.SetEquals(Enumerable.Range(0, report.OriginalProgramCount)) && associated.SetEquals(original)
                && added.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OriginalProgramCount)),
                "Retained capability does not cover every original and added program.");
            return true;
        }

        private static bool HasNoOriginalInstanceId(byte[] dxbc)
        {
            var format = typeof(D3D11ProgramValidator).Assembly.GetType("ShaderConversion.Core.DxbcFormat", true);
            var sections = ((IEnumerable)InvokeProof(format, "ParseContainer", dxbc)).Cast<object>().ToArray();
            var signature = sections.Single(section => (string)ProofMember(section, "Tag") == "ISGN");
            var inputs = ((IEnumerable)InvokeProof(format, "DecodeSignature", ProofMember(signature, "Data"))).Cast<object>();
            if (inputs.Any(input => Convert.ToUInt32(ProofMember(input, "SystemValue")) == 8
                || ((string)ProofMember(input, "Name")).Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))) return false;
            var code = sections.Single(section => (string)ProofMember(section, "Tag") == "SHDR" || (string)ProofMember(section, "Tag") == "SHEX");
            var shader = InvokeProof(format, "DecodeShader", ProofMember(code, "Data"));
            // Check the native declaration independently of both ISGN and report inputs.
            // Added SPI eye InstanceID belongs to the private output, never this source test.
            return !((IEnumerable)ProofMember(shader, "Instructions")).Cast<object>().Any(instruction =>
            {
                int opcode = Convert.ToInt32(ProofMember(instruction, "Opcode"));
                return (opcode == 96 || opcode == 97 || opcode == 99 || opcode == 100)
                    && ((uint[])ProofMember(instruction, "Suffix")).Contains(8u);
            });
        }
    }
}
