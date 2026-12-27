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
        private sealed class MixedParticleSourceStage
        {
            internal bool Vertex;
            internal int Model, Tier, Output;
            internal string[] Global, Local;
            internal byte[] Original, Converted;
            internal ProgramRetargetingPlan Plan;
        }

        // Graph reports need not carry MonoToSpi. Replay the actual typed native
        // transformation rather than treating that optional report as its proof.
        private static int[] ValidateNativeMixedParticleSource(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, bool legacy, string version, IReadOnlyDictionary<string, bool> states)
        {
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount
                && report.OutputProgramCount <= 2048 && report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                "Mixed native particle source has incomplete bounded program/report tables.");
            var assembly = typeof(ShaderConversionReport).Assembly;
            var nativeType = assembly.GetType("ShaderConversion.MonoToSpiNativeFieldsRule", true);
            var bindingType = assembly.GetType("ShaderConversion.UnityBindings", true);
            var edits = Array.CreateInstance(assembly.GetType("ShaderConversion.BufferBindingEdit", true), 0);
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Mixed native particle source differs from its complete physical program table.");
            var properties = InvokeProof(assembly.GetType("ShaderConversion.ShaderMaterialProperties", true), "Read",
                Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            Func<long, string> name = index => names[index];
            Func<string, long> indexOf = nameValue => names.Single(pair => pair.Value == nameValue).Key;
            string keywordField = legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            string[] Global(AssetTypeValueField record) => Items(record, keywordField).Select(value => name(value.AsInt)).ToArray();
            string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(value => name(value.AsInt)).ToArray();
            UnityProgram Parse(int index) => ShaderMetadataAccess.ParseProgram(programs[index]);
            byte[] Encode(UnityProgram envelope) => ShaderMetadataAccess.EncodeProgram(envelope);
            var stages = new List<MixedParticleSourceStage>();
            var stageRecords = new[] { "progVertex", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")).ToArray();
            var commonGlobal = new HashSet<string>(stageRecords[0].SelectMany(Global), StringComparer.Ordinal);
            commonGlobal.IntersectWith(stageRecords[1].SelectMany(Global));
            var commonLocal = new HashSet<string>(stageRecords[0].SelectMany(Local), StringComparer.Ordinal);
            commonLocal.IntersectWith(stageRecords[1].SelectMany(Local));
            for (int si = 0; si < stageRecords.Length; si++)
            {
                bool vertex = si == 0;
                var records = stageRecords[si];
                var added = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                var domain = new HashSet<string>(added.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                var selected = added.Where(record => states.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                Require(selected.Length != 0, "Mixed native particle source lost a complete selected stage.");
                foreach (var after in selected)
                {
                    int output = Number(after, "m_BlobIndex"), conversionIndex = output - report.OriginalProgramCount;
                    Require(conversionIndex >= 0 && conversionIndex < report.StageConversions.Count,
                        "Mixed native particle added stage has no exact conversion occurrence.");
                    var conversion = report.StageConversions[conversionIndex];
                    Require(conversion.OriginalProgramIndex.HasValue && conversion.OriginalProgramIndex.Value >= 0
                        && conversion.OriginalProgramIndex.Value < report.OriginalProgramCount && conversion.StereoInstancing,
                        "Mixed native particle conversion lost its exact original typed stage association.");
                    int source = conversion.OriginalProgramIndex.Value, type = Number(after, "m_GpuProgramType");
                    var originals = records.Where(record => Number(record, "m_BlobIndex") == source
                        && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Number(record, "m_GpuProgramType") == type && Number(record, "m_ShaderHardwareTier") == Number(after, "m_ShaderHardwareTier")
                        && Global(after).SequenceEqual(Global(record).Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }))
                        && Local(after).SequenceEqual(Local(record))).ToArray();
                    Require(originals.Length != 0 && originals.All(record => record.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                        "Mixed native particle stage has no complete unchanged original selector occurrence.");
                    var original = originals[0];
                    var envelope = Parse(source);
                    var originalDxbc = envelope.Dxbc;
                    var outputDxbc = Parse(output).Dxbc;
                    Require((type == (vertex ? 15 : 17) || type == (vertex ? 16 : 18))
                        && conversion.Stage == (vertex ? "Vertex" : "Fragment")
                        && conversion.VersionToken == ((vertex ? 0x10000u : 0u) | (type == (vertex ? 15 : 17) ? 0x40u : 0x50u))
                        && conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(originalDxbc)
                        && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(outputDxbc)
                        && !Keywords(original, names, legacy).Any(key => IsObjectInstancingSelector(key)
                            || key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_INSTANCING_ON" || key == "STEREO_MULTIVIEW_ON")
                        && schema.SupportsEnvelope(envelope.Version)
                        && envelope.ProgramType == type
                        && envelope.Keywords.SequenceEqual(Global(original))
                        && envelope.LocalKeywords.SequenceEqual(Local(original))
                        && Encode(envelope).SequenceEqual(programs[source])
                        && ((byte[])InvokeProof(bindingType, "Rewrite", envelope, original, name, edits, new HashSet<string>(), null)).SequenceEqual(envelope.Bindings),
                        "Mixed native particle original typed executable, envelope or bindings disagree with the exact conversion report.");
                    var native = InvokeProof(nativeType, "PrepareNativeCohort", original, envelope, vertex, name, properties, true);
                    var converted = (StageConversionResult)ProofMember(native, "Converted");
                    Require(converted.Success && converted.Program.SequenceEqual(outputDxbc),
                        "Mixed native particle added executable differs from its exact typed native conversion replay.");
                    var expected = converted.Report;
                    Require(conversion.OriginalInstructionCount == expected.OriginalInstructionCount
                        && conversion.UnchangedOriginalInstructionCount == expected.UnchangedOriginalInstructionCount
                        && conversion.InsertedInstructionCount == expected.InsertedInstructionCount
                        && conversion.ChangedOriginalInstructionOffsets != null
                        && conversion.ChangedOriginalInstructionOffsets.SequenceEqual(expected.ChangedOriginalInstructionOffsets)
                        && conversion.EyeInputRegister == expected.EyeInputRegister && conversion.EyeOutputRegister == expected.EyeOutputRegister
                        && conversion.EyeReadCount == expected.EyeReadCount && conversion.IdentityScaleOffsetReadCount == expected.IdentityScaleOffsetReadCount
                        && conversion.StereoTextureSampleCount == expected.StereoTextureSampleCount
                        && conversion.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == expected.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                        && conversion.UsesFragmentDiscard == expected.UsesFragmentDiscard && conversion.WritesFragmentDepth == expected.WritesFragmentDepth
                        && conversion.OriginalInputs != null && conversion.OriginalInputs.Select(InputKey).SequenceEqual(expected.OriginalInputs.Select(InputKey)),
                        "Mixed native particle conversion report differs from its actual typed declaration, operand and eye proof.");
                    var generatedRecord = original.Clone();
                    var generatedEnvelope = envelope.Clone();
                    InvokeProof(nativeType, "AddNativeCohortMetadata", generatedRecord, generatedEnvelope, native, indexOf);
                    generatedEnvelope.Dxbc = converted.Program;
                    generatedEnvelope.Keywords = Global(original).Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }).ToArray();
                    var keywordArray = Get(generatedRecord, keywordField).Children.Single(child => child.TemplateField.IsArray);
                    var template = keywordArray.TemplateField.Children[1];
                    InvokeProof(assembly.GetType("ShaderConversion.ShaderFields", true), "ReplaceArray", keywordArray,
                        keywordArray.Children.Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }.Select(keyword => new AssetTypeValueField
                        { TemplateField = template, Value = new AssetTypeValue(checked((ushort)indexOf(keyword))), Children = new List<AssetTypeValueField>() })).ToList());
                    InvokeProof(assembly.GetType("ShaderConversion.ShaderFields", true), "SetNumber", Get(generatedRecord, "m_ShaderRequirements"),
                        (long)Number(original, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
                    InvokeProof(assembly.GetType("ShaderConversion.ShaderFields", true), "SetNumber", Get(generatedRecord, "m_BlobIndex"), (long)output);
                    Require(generatedRecord.WriteToByteArray(false).SequenceEqual(after.WriteToByteArray(false))
                        && Encode(generatedEnvelope).SequenceEqual(programs[output])
                        && ((byte[])InvokeProof(bindingType, "Rewrite", generatedEnvelope, generatedRecord, name, edits, new HashSet<string>(), null)).SequenceEqual(generatedEnvelope.Bindings),
                        "Mixed native particle complete added record or binding envelope differs from the typed native replay.");
                    stages.Add(new MixedParticleSourceStage { Vertex = vertex, Output = output, Model = type - (vertex ? 15 : 17),
                        Tier = Number(original, "m_ShaderHardwareTier"), Global = Global(original), Local = Local(original),
                        Original = originalDxbc, Converted = converted.Program, Plan = (ProgramRetargetingPlan)ProofMember(native, "Plan") });
                }
            }
            string Link(MixedParticleSourceStage stage) => stage.Model + ":" + stage.Tier + ":"
                + string.Join(",", stage.Global.Where(commonGlobal.Contains).OrderBy(key => key, StringComparer.Ordinal)) + "|"
                + string.Join(",", stage.Local.Where(commonLocal.Contains).OrderBy(key => key, StringComparer.Ordinal));
            foreach (var stage in stages)
            {
                var peers = stages.Where(peer => peer.Vertex != stage.Vertex && Link(peer) == Link(stage)).ToArray();
                Require(peers.Length != 0, "Mixed native particle typed source has an incomplete projected stage link.");
                if (!stage.Vertex) continue;
                foreach (var pixel in peers)
                {
                    var sourceLink = D3D11ProgramRetargeter.ValidateOriginalStaticLink(stage.Original, stage.Plan, pixel.Original, pixel.Plan);
                    Require(sourceLink.Success, "Mixed native particle original typed stage link failed: " + string.Join("; ", sourceLink.Diagnostics));
                    var eyeLink = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(stage.Converted, pixel.Converted);
                    Require(eyeLink.Success, "Mixed native particle generated physical-eye stage link failed: " + string.Join("; ", eyeLink.Diagnostics));
                }
            }
            return stages.Select(stage => stage.Output).Distinct().OrderBy(index => index).ToArray();
        }

        // A private variant receipt cannot transport complete native mixed-group
        // ownership. Prove this source policy without requiring a renderer family.
        private static bool HasProvedNativeMixedCameraSourcePolicy(AssetTypeValueField tree, ShaderConversionReport report, string version)
        {
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoRetainedMixedProps")) return false;
            bool legacy = UsesLegacyKeywordSchema(tree);
            var parsed = Get(tree, "m_ParsedForm");
            var subs = Items(parsed, "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Any(pass => !IsAssociatedCameraPass(pass, legacy) || Number(pass, "m_ProgramMask") != 6
                || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)
                || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool)) return false;
            var native = ValidateNativeMonoCohortAssociations(tree, report, legacy);
            if (native == null && !HasNativeAuthoredMaterialGroupReport(report)) return false;
            if (report.MonoToSpi != null)
                Require(report.MonoToSpi.SourceVersion == version, "Mixed camera source policy differs from its exact MONO source version.");
            var properties = ReadNativeMaterialPropertyTypes(parsed);
            var validated = new HashSet<int>();
            try
            {
                for (int passIndex = 0; passIndex < passes.Count; passIndex++)
                {
                    var pass = passes[passIndex];
                    if (report.MonoToSpi != null) ValidateMonoFeatureAssociations(pass, report, legacy);
                    ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, version, properties,
                        requireWholeShaderCoverage: false, mixedGroups: true, passIndex: passIndex);
                    foreach (var state in ReadMaterialFeatureCohorts(pass, legacy).States)
                    {
                        if (state.Any(pair => pair.Value && IsObjectInstancingSelector(pair.Key))
                            || native != null && !HasCompleteTypedNativeMonoState(pass, passIndex, state, native)) continue;
                        ReadNativeMixedParticleSourceContract(tree, report, passIndex, state, properties, version, out var outputs);
                        validated.UnionWith(outputs);
                    }
                }
            }
            catch (NotSupportedException) { return false; }
            if (native != null)
                validated.UnionWith(native.Values.Where(source => !source.TypedNativeFields).Select(source => source.CompatibilityProgramIndex));
            return validated.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount));
        }
    }
}
