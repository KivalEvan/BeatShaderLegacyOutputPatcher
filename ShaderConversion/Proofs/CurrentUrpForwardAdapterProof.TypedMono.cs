using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        private Tuple<int, int> typedMonoPair;
        internal bool UsesTypedMonoInputs => typedMonoPair != null;
        internal HashSet<string> TypedMonoNativeInputs { get; private set; }
        internal bool UsesTypedMonoAudio { get; private set; }
        internal bool UsesTypedMonoOrtho { get; private set; }

        // A cohort association identifies an occurrence, not permission to draw the entire shader.
        // Only the primary, non-instanced directional pair is published in the private camera pass.
        internal static bool IsTypedMonoCandidate(ShaderConversionReport report)
            => report.MonoToSpi == null && report.StructuralStageOccurrences == null
                && report.RuntimeRequirements.Any(r => r.SubShaderIndex == 0 && r.PassIndex == 0
                    && r.NativeMonoCohort?.TypedNativeFields == true)
                && report.RuntimeRequirements.Any(r => r.SubShaderIndex == 0 && r.PassIndex == 0
                    && r.Kind == "UnadmittedOriginalMonoSourcePassDraw" && r.BindingName == "FORWARDBASE");

        internal static CurrentUrpForwardAdapterProof CreateTypedMonoUnshadowed(AssetTypeValueField source,
            ShaderConversionReport report, string version)
        {
            try
            {
                ShaderDependencyRequirements.RequireStandalone(source, version);
                var schema = ShaderSerializationSchema.Read(source);
                Require(IsTypedMonoCandidate(report) && !schema.IsPlayer && schema.EntrySize == 12 && schema.HasLocalKeywordArrays,
                    "Current typed MONO needs its original editor-schema cohort associations.");
                var target = source.Clone();
                var form = Field(target, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                Require(subs.Count == 1 && Text(form, "m_Name") == report.ShaderName, "Typed MONO needs one source subshader.");
                var passes = Items(subs[0], "m_Passes");
                string Mode(AssetTypeValueField item) => Items(Field(Field(item, "m_State"), "m_Tags"), "tags")
                    .SingleOrDefault(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)) is AssetTypeValueField mode
                        ? Text(mode, "second").ToUpperInvariant() : "";
                Require(passes.Count > 0 && Mode(passes[0]) == "FORWARDBASE"
                    && passes.All(p => Number(p, "m_Type") == 0 && Number(p, "m_ProgramMask") == 6
                        && !LegacyUnlitRule.HasProceduralInstancingVariant(p))
                    && passes.Skip(1).All(p => Mode(p) == "FORWARDADD" || Mode(p) == "SHADOWCASTER"),
                    "Typed MONO needs an independent ForwardBase with only additional-light or caster roles.");
                var pass = passes[0];
                var properties = Items(Field(form, "m_PropInfo"), "m_Props").ToDictionary(prop => Text(prop, "m_Name"), StringComparer.Ordinal);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                var indices = names.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
                string Name(long id) => names[id];
                long Index(string value)
                {
                    if (indices.TryGetValue(value, out var existing)) return existing;
                    long next = names.Keys.Max() + 1;
                    Require(next <= ushort.MaxValue, "Typed MONO name table is full.");
                    AppendPair(Array(Field(pass, "m_NameIndices")), value, (int)next);
                    names.Add(next, value); indices.Add(value, next); return next;
                }

                var storage = ShaderProgramLayout.Read(target, schema.EntrySize, version, true);
                var programs = storage.TargetPrograms.ToArray();
                Require(!storage.IsMixed && programs.Length == report.OutputProgramCount
                    && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                    "Typed MONO requires its complete original and converted program table.");
                var bindings = new Dictionary<Tuple<int, int>, int>();
                var inputs = new HashSet<string>(StringComparer.Ordinal);
                var selected = new NativeMonoCohortData[2];
                var stages = new MonoToSpiNativeFieldsRule.Stage[2];
                var projected = new UnityProgram[2];
                OriginalSpiPipelineSourceLayout fragment = null;
                bool ortho = false;
                for (int stage = 1; stage >= 0; stage--)
                {
                    bool vertex = stage == 1;
                    var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    AssetTypeValueField original = null;
                    string first = null, second = null;
                    foreach (var occurrence in records)
                    {
                        if (Number(occurrence, "m_BlobIndex") >= report.OriginalProgramCount
                            || Items(occurrence, "m_LocalKeywordIndices").Count != 0) continue;
                        var keys = Items(occurrence, "m_GlobalKeywordIndices");
                        if (keys.Count != 2) continue;
                        string a = Name(Number(keys[0])), b = Name(Number(keys[1]));
                        if (!(a == "DIRECTIONAL" && b == "LIGHTPROBE_SH" || a == "LIGHTPROBE_SH" && b == "DIRECTIONAL")) continue;
                        Require(original == null, "Typed MONO has ambiguous directional SH occurrences.");
                        original = occurrence;
                        first = a;
                        second = b;
                    }
                    Require(original != null, "Typed MONO requires a directional SH occurrence for each stage.");
                    int sourceIndex = checked((int)Number(original, "m_BlobIndex"));
                    var links = report.RuntimeRequirements.Where(r => r.SubShaderIndex == 0 && r.PassIndex == 0
                        && r.NativeMonoCohort?.Stage == stage && r.NativeMonoCohort.OriginalProgramIndex == sourceIndex
                        && r.NativeMonoCohort.TypedNativeFields).Select(r => r.NativeMonoCohort).ToArray();
                    Require(links.Length == 1, "Typed MONO cannot execute a held or ambiguous directional occurrence.");
                    var link = selected[stage] = links[0];
                    int output = link.CompatibilityProgramIndex;
                    RequirePreserved(sourceIndex >= 0 && output >= report.OriginalProgramCount && output < programs.Length
                        && link.RecordIndex >= 0 && link.RecordIndex < records.Count
                        && Hash(original.WriteToByteArray(false)) == link.SourceRecordSha256 && Hash(programs[sourceIndex]) == link.SourceProgramSha256
                        && Hash(programs[output]) == link.ProgramSha256, "Typed MONO occurrence lost source identity.");
                    var record = records[link.RecordIndex];
                    var program = UnityProgram.Parse(programs[sourceIndex]);
                    RequirePreserved(program.ProgramType == Number(original, "m_GpuProgramType")
                        && program.Keywords.Length == 2 && program.Keywords[0] == first
                        && program.Keywords[1] == second && program.LocalKeywords.Length == 0,
                        "Typed MONO source stage selectors differ.");
                    UnityBindings.Validate(program, original, Name);
                    var native = stages[stage] = MonoToSpiNativeFieldsRule.PrepareNativeCohort(original, program, vertex, Name, properties, true);
                    var added = projected[stage] = program.Clone();
                    var replay = original.Clone();
                    MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(replay, added, native, value => indices[value]);
                    OriginalMonoInstanceBanksRule.CompleteRecord(replay, added, native.Converted.Program, vertex, output,
                        "m_GlobalKeywordIndices", indices["STEREO_INSTANCING_ON"], indices["ASSET_PIPELINE_COMPATIBILITY"]);
                    RequirePreserved(Hash(record.WriteToByteArray(false)) == link.RecordSha256
                        && Hash(replay.WriteToByteArray(false)) == link.RecordSha256 && added.Encode().SequenceEqual(programs[output]),
                        "Typed MONO stereo program or complete binding record differs from the original conversion.");
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, stage, true, false, false, added.Dxbc);
                    ValidateTypedMonoBanks(layout, added, properties, inputs);
                    bindings.Add(Tuple.Create(stage, sourceIndex), output);
                    if (vertex) continue;
                    fragment = layout;
                    var lighting = NativeBuffer(layout, "UnityLighting");
                    Require(lighting.Layout.Members.Count(m => IsStructuralSh(m.Parameter.Semantic)) == 7
                        && NativeBuffer(layout, "$Globals").Layout.Members.Count(m => m.Parameter.Semantic == "_LightColor0") == 1,
                        "Typed MONO needs the complete current SH and main light color layout.");
                    MigrateUnshadowedLighting(record, record, added, layout, Name, Index);
                    ortho = layout.Buffers.Any(bank => bank.Layout.SourceBufferName == "UnityPerCamera"
                        && bank.Layout.Members.Any(member => member.Parameter.Semantic == OrthoParamsName));
                    if (ortho) RelocateBloomOrthoFlag(added, record, Name, Index, layout);
                    UnityBindings.Validate(added, record, Name);
                    programs[output] = added.Encode();
                }
                var vs = selected[1]; var ps = selected[0];
                RequirePreserved(vs.LinkedOriginalProgramIndices.Contains(ps.OriginalProgramIndex)
                    && ps.LinkedOriginalProgramIndices.Contains(vs.OriginalProgramIndex)
                    && Number(stages[1].Record, "m_ShaderHardwareTier") == Number(stages[0].Record, "m_ShaderHardwareTier")
                    && stages[1].Envelope.ProgramType + 2 == stages[0].Envelope.ProgramType,
                    "Typed MONO requires a linked source pair at one tier and shader model.");
                var originalLink = D3D11ProgramRetargeter.ValidateOriginalStaticLink(stages[1].Envelope.Dxbc, stages[1].Plan,
                    stages[0].Envelope.Dxbc, stages[0].Plan);
                RequireProgram(originalLink.RejectionKind, "Typed MONO original link: " + string.Join("; ", originalLink.Diagnostics));
                var stereoLink = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(projected[1].Dxbc, projected[0].Dxbc);
                RequireProgram(stereoLink.RejectionKind, "Typed MONO current eye link: " + string.Join("; ", stereoLink.Diagnostics));
                inputs.Add(StructuralMainColorFieldName);
                if (ortho) inputs.Add(BloomOrthoFieldName);
                Require(!properties.Keys.Any(inputs.Contains), "Typed MONO input would replace a declared Material property.");
                storage.Write(programs);
                var proof = new CurrentUrpForwardAdapterProof(source, target, report, version, 0,
                    new[] { ps.CompatibilityProgramIndex }, new[] { vs.CompatibilityProgramIndex }, bindings)
                {
                    typedMonoPair = Tuple.Create(vs.CompatibilityProgramIndex, ps.CompatibilityProgramIndex),
                    TypedMonoNativeInputs = inputs, UsesTypedMonoOrtho = ortho, UsesTypedMonoAudio = inputs.Contains("_AudioTexture")
                };
                var plan = fragment.Plan;
                var resources = new Original2021StagePlan(plan.Stage, plan.Stereo, plan.Buffers, plan.Textures, plan.Samplers,
                    plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer, plan.StructuredBufferRegister, plan.StructuredBufferByteStride);
                proof.VerifyReflectionAbsence(source, storage.TargetPrograms, ps.CompatibilityProgramIndex, resources);
                proof.VerifyReflectionAbsence(target, programs, ps.CompatibilityProgramIndex, resources);
                proof.reflectionAbsence = new ReflectionAbsenceProof(proof);
                return proof;
            }
            catch (UnsupportedProgramException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new System.IO.InvalidDataException(failure.Message, failure); }
        }

        private static void ValidateTypedMonoBanks(OriginalSpiPipelineSourceLayout layout, UnityProgram program,
            Dictionary<string, AssetTypeValueField> properties, HashSet<string> inputs)
        {
            bool vertex = layout.Plan.Stage == 1;
            foreach (var bank in layout.Buffers)
            {
                string name = bank.Layout.SourceBufferName;
                if (name == "$Globals")
                {
                    foreach (var member in bank.Layout.Members)
                    {
                        var field = member.Parameter;
                        if (field.Semantic == "_LightColor0")
                            Require(!vertex && PlainVector(field, 4) && field.ByteOffset % 16 == 0,
                                "Typed MONO main light needs an aligned Float4.");
                        else if (!IsNativeCubemapHdr(field, properties, layout.Textures)
                            && !(PlainVector(field, 1) && !properties.ContainsKey(field.Semantic)
                                && !field.Semantic.StartsWith("unity_", StringComparison.Ordinal)
                                && !NativeBindingRequirements.HasGameValue(field.Semantic) && !IsBloomFogField(field.Semantic)))
                        {
                            RequireAuthoredField(field, properties, allowPackedVector: true);
                            continue;
                        }
                        inputs.Add(field.Semantic);
                    }
                    continue;
                }
                switch (name)
                {
                    case "UnityPerDraw":
                    case "UnityStereoViewBuffer":
                        break; // Exact NativeCohort replay proves the stereo substitutions and original per-draw offsets.
                    case "UnityLighting":
                        Require(bank.Layout.ByteSize == 768 && bank.Layout.Members.All(member =>
                        {
                            var field = member.Parameter;
                            return PlainVector(field, 4) && (IsStructuralSh(field.Semantic)
                                || !vertex && (field.Semantic == "_WorldSpaceLightPos0" && field.ByteOffset == 0
                                    || field.Semantic == "unity_OcclusionMaskSelector" && field.ByteOffset == 736));
                        }), "Typed MONO has unsupported lighting inputs.");
                        break;
                    case "UnityProbeVolume":
                        Require(!vertex && bank.Layout.ByteSize == 112, "Typed MONO proxy input has another layout.");
                        break;
                    case "UnityPerCamera":
                        if (!vertex && bank.Layout.Members.Any(m => m.Parameter.Semantic == OrthoParamsName))
                        {
                            Require(bank.Layout.Members.All(m => m.Parameter.Semantic == "_WorldSpaceCameraPos"
                                || m.Parameter.Semantic == OrthoParamsName && PlainVector(m.Parameter, 4)),
                                "Typed MONO requires another camera producer.");
                            break; // Replacing this bank proves that only the orthographic flag is live.
                        }
                        goto case "UnityPerFrame";
                    case "UnityPerFrame":
                        D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(program.Dxbc, layout.Plan.Stage, bank.Register);
                        break;
                    default: throw new UnsupportedShaderException("Typed MONO has no current producer for " + name);
                }
                foreach (var member in bank.Layout.Members) inputs.Add(member.Parameter.Semantic);
            }
            foreach (var texture in layout.Textures)
            {
                string name = texture.BindingName;
                if (!vertex && name == "unity_ProbeVolumeSH" && texture.UnityDimension == 3)
                {
                    NativeBuffer(layout, "UnityProbeVolume");
                    inputs.Add(name);
                }
                else if (!vertex && name == "_AudioTexture" && texture.UnityDimension == 2 && !properties.ContainsKey(name))
                {
                    D3D11OptionalFloatTexture.RequireTexture2D(program.Dxbc, 0, texture.Register);
                    inputs.Add(name);
                }
                else Require(properties.TryGetValue(name, out var prop) && Number(prop, "m_Type") == 4
                    && Number(Field(prop, "m_DefTexture"), "m_TexDim") == texture.UnityDimension,
                    "Typed MONO texture has no declared Material input or native producer: " + name);
            }
        }
    }
}
