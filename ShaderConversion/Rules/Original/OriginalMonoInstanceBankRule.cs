using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Separate closed MONO entry: preserve complete source VP words and existing instance arithmetic.
    internal static class OriginalMonoInstanceBankRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private sealed class Stage
        {
            internal AssetTypeValueField Record; internal UnityProgram Envelope; internal ProgramRetargetingPlan Plan;
            internal int Index, Kind; internal bool Instanced; internal StageConversionResult Converted;
            internal List<OriginalSpsSourceBuffer> Buffers = new List<OriginalSpsSourceBuffer>();
            internal List<OriginalInstanceSourceArray> Arrays; internal List<int> Links = new List<int>();
            internal MonoOriginalBufferBank Bank; internal string BankName;
            internal List<OriginalSpsSourceTexture> Textures = new List<OriginalSpsSourceTexture>();
        }
        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, OriginalRequiredShaderGraphCoordinator.Context context)
        {
            Require(version == "2019.3.15f1" && !addTags, "Original MONO instance bank schema/tags are unqualified");
            RequireValid(context != null, "Original MONO instance bank requires a real unadmitted graph owner"); context.Validate(tree, version);
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "Original MONO instance bank requires its measured one-pass layout");
            var pass = Items(subs[0], "m_Passes")[0];
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Original MONO instance bank requires ordinary pass ownership");
            var layout = ShaderProgramLayout.Read(tree, 12, version); var original = layout.TargetPrograms; var output = new List<byte[]>(original);
            Require(original.Count == 4 && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => !layout.TargetRecords(pass, s).Any()), "Original MONO instance bank requires four original VS/PS programs");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            Require(properties.Count == 2 && properties.Values.Count(p => Number(p, "m_Type") == 0) == 1 && properties.Values.Count(p => Number(p, "m_Type") == 4) == 1,
                "Original MONO instance bank needs original Color and texture ownership");
            string color = properties.Single(p => Number(p.Value, "m_Type") == 0).Key;
            string textureProperty = properties.Single(p => Number(p.Value, "m_Type") == 4).Key;
            var names = Array(Field(pass, "m_NameIndices")); var map = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
            RequireValid(map.Values.Distinct(StringComparer.Ordinal).Count() == map.Count, "Duplicate original MONO instance name");
            string Name(long id) { RequireValid(map.TryGetValue(id, out var n), "Missing original MONO instance name"); return n; }
            long next = checked(map.Keys.Max() + 1);
            long Index(string name) { var match = map.SingleOrDefault(p => p.Value == name); if (match.Value != null) return match.Key; RequireLimit(next < ushort.MaxValue, "Original MONO instance keyword/name limit"); long id = next++; AppendPair(names, name, checked((int)id)); map.Add(id, name); return id; }
            var stages = new List<Stage>(); var covered = new HashSet<int>();
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            {
                var records = layout.TargetRecords(pass, stage.Item1).ToArray(); Require(records.Length == 2, "Original MONO instance bank needs static/instance records in both stages");
                foreach (var record in records)
                {
                    var keys = Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).ToArray(); bool instanced = keys.Contains("INSTANCING_ON");
                    Require(keys.SequenceEqual(instanced ? new[] { "INSTANCING_ON" } : new string[0]) && Items(record, "m_LocalKeywordIndices").Count == 0
                        && Number(record, "m_GpuProgramType") == (stage.Item2 == 1 ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_ShaderRequirements") == (instanced ? 2081 : 33), "Original MONO instance source model/tier/selector differs");
                    int index = checked((int)Number(record, "m_BlobIndex")); RequireValid(index >= 0 && index < original.Count && covered.Add(index), "Invalid or repeated original MONO instance program");
                    var envelope = UnityProgram.Parse(original[index]); RequireValid(envelope.Version == 201806140 && envelope.ProgramType == Number(record, "m_GpuProgramType")
                        && envelope.Keywords.SequenceEqual(keys) && envelope.LocalKeywords.Length == 0, "Original MONO instance envelope differs");
                    RequirePreserved(envelope.Encode().SequenceEqual(original[index]) && UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original MONO instance bindings do not round-trip");
                    Require(new[] { "m_Samplers", "m_BufferParams", "m_UAVParams" }.All(f => Items(record, f).Count == 0), "Original MONO instance bank excludes additional resource ownership");
                    var textures = Items(record, "m_TextureParams"); Require(textures.Count == (stage.Item2 == 1 ? 0 : 1), "Original MONO instance texture count differs");
                    if (textures.Count != 0) Require(Name(Number(textures[0], "m_NameIndex")) == textureProperty && Number(textures[0], "m_Index") == 0
                        && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                        "Original MONO instance texture property/view association differs");
                    var v = new Stage { Record = record, Envelope = envelope, Index = index, Kind = stage.Item2, Instanced = instanced };
                    if (textures.Count != 0) v.Textures.Add(new OriginalSpsSourceTexture(textureProperty, 0, 2, 0));
                    var profile = OriginalInstanceSourceProfile.Read(record, stage.Item2, false, Name, properties, envelope.Dxbc); v.Arrays = profile.Arrays;
                    Require(!instanced || profile.Plan != null && profile.Plan.TransfersInstanceId && profile.Plan.Arrays.Count == 1
                        && profile.Plan.Arrays[0].Profile == (stage.Item2 == 1 ? OriginalInstanceArrayProfile.ObjectToWorld : OriginalInstanceArrayProfile.AuthoredColorTextureTransform), "Original MONO instance bank array profile differs");
                    var slots = new List<ConstantBufferSlot>(); var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
                    RequireValid(groups.Count == bindings.Count && groups.Count == (stage.Item2 == 1 ? instanced ? 3 : 2 : instanced ? 2 : 1), "Original MONO instance group ownership differs");
                    foreach (var group in groups)
                    {
                        string semantic = Name(Number(group, "m_NameIndex")); var binding = bindings.Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")); int slot = checked((int)Number(binding, "m_Index"));
                        var array = profile.Arrays.SingleOrDefault(a => a.Register == slot);
                        if (array != null) { slots.Add(new ConstantBufferSlot(slot, array.Layout.ByteSize / 16, array.Layout.ReadableMasks)); continue; }
                        foreach (var matrix in Items(group, "m_MatrixParams")) Require(Number(matrix, "m_Type") == 0, "Original MONO instance matrix type differs");
                        var native = OriginalUnadmittedNativeBuffer.Read(group, Name); var raw = native.Buffer;
                        Require(Items(group, "m_StructParams").Count == 0, "Original MONO instance flat group has a structure");
                        var masks = native.ReadableMasks;
                        if (semantic == "UnityDrawCallInfo") Require(instanced && profile.Plan.BaseBufferRegister == slot, "Original MONO instance base ownership differs");
                        else if (stage.Item2 == 1) Require(semantic == "UnityPerFrame" && raw.ByteSize == 368 && raw.Members.Count == 1
                            && raw.Members[0].Parameter.Semantic == "unity_MatrixVP" && raw.Members[0].Parameter.ByteOffset == 272 && raw.Members[0].Parameter.MatrixRows == 4 && raw.Members[0].Parameter.ArrayCount == 0
                            || !instanced && semantic == "UnityPerDraw" && raw.ByteSize == 176 && raw.Members.Count == 1 && raw.Members[0].Parameter.Semantic == "unity_ObjectToWorld" && raw.Members[0].Parameter.ByteOffset == 0 && raw.Members[0].Parameter.MatrixRows == 4 && raw.Members[0].Parameter.ArrayCount == 0,
                            "Original MONO native transform ownership differs");
                        else Require(!instanced && semantic == "Props" && raw.ByteSize == 32 && raw.Members.Count == 1 && raw.Members[0].Parameter.Semantic == color && raw.Members[0].Parameter.ByteOffset == 0 && raw.Members[0].Parameter.ComponentCount == 4 && raw.Members[0].Parameter.ArrayCount == 0 && raw.Members[0].Parameter.MatrixRows == 0 && raw.Members[0].Parameter.NumericType == UnityShaderNumericType.Float32,
                            "Original MONO static Color ownership differs");
                        slots.Add(new ConstantBufferSlot(slot, raw.ByteSize / 16, masks)); v.Buffers.Add(new OriginalSpsSourceBuffer(slot, raw, false));
                    }
                    var textureSlots = v.Textures.Select(t => new TextureSlot(t.Register, 3)); var samplerSlots = v.Textures.Select(t => t.SamplerRegister);
                    v.Plan = new ProgramRetargetingPlan(stage.Item2, slots, textureSlots, samplerSlots, new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false, null, new SignedScalarInputRange[0], null, profile.Plan);
                    var mono = D3D11ProgramRetargeter.Convert(envelope.Dxbc, v.Plan); RequireProgram(mono.RejectionKind, "Original MONO instance source: " + string.Join("; ", mono.Diagnostics)); RequirePreserved(mono.Program.SequenceEqual(envelope.Dxbc), "Original MONO instance source changed");
                    if (stage.Item2 == 1)
                    {
                        var frame = v.Buffers.Single(b => b.Layout.SourceBufferName == "UnityPerFrame"); int fresh = Enumerable.Range(0, 15).First(slot => slots.All(b => b.Register != slot));
                        v.Bank = new MonoOriginalBufferBank(frame.Register, fresh, 23); v.BankName = "AssetPipelineOriginalInstanceFrame_" + frame.Register + "_23";
                        v.Converted = D3D11MonoToSpiRetargeter.ConvertOriginalVertexInstanceBank(envelope.Dxbc, v.Plan, v.Bank);
                        RequireProgram(v.Converted.RejectionKind, "Original MONO instance bank: " + string.Join("; ", v.Converted.Diagnostics)); v.Converted = D3D11OriginalSourceViewport.Convert(v.Converted);
                    }
                    else
                    {
                        var paired = profile.Plan == null ? null : new OriginalInstanceStagePlan(0, OriginalObjectInstanceMode.PairedStereo, profile.Plan.BaseBufferRegister, profile.Plan.Arrays, true);
                        var spi = new ProgramRetargetingPlan(0, slots, textureSlots, samplerSlots, new BufferScalarLocation[0], null, new StereoRowMapping[0], true, true, null, new SignedScalarInputRange[0], null, paired);
                        v.Converted = D3D11ProgramRetargeter.Convert(envelope.Dxbc, spi);
                    }
                    RequireProgram(v.Converted.RejectionKind, "Original MONO instance generated eye: " + string.Join("; ", v.Converted.Diagnostics)); stages.Add(v);
                }
            }
            Require(covered.Count == original.Count && stages.Where(s => s.Kind == 1).Select(s => s.Instanced).Distinct().Count() == 2 && stages.Where(s => s.Kind == 0).Select(s => s.Instanced).Distinct().Count() == 2, "Original MONO instance selector coverage differs");
            foreach (var vertex in stages.Where(s => s.Kind == 1)) foreach (var pixel in stages.Where(s => s.Kind == 0 && s.Instanced == vertex.Instanced))
            {
                var proof = vertex.Instanced ? D3D11ProgramRetargeter.ValidateOriginalInstanceLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan)
                    : D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan);
                RequireProgram(proof.RejectionKind, "Original MONO instance source link: " + string.Join("; ", proof.Diagnostics));
                proof = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex.Converted.Program, pixel.Converted.Program); RequireProgram(proof.RejectionKind, "Original MONO instance generated link: " + string.Join("; ", proof.Diagnostics));
                vertex.Links.Add(pixel.Index); pixel.Links.Add(vertex.Index);
            }
            long spiIndex = Index(Spi), markerIndex = Index(Marker); var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            foreach (var v in stages)
            {
                var record = v.Record.Clone(); var envelope = v.Envelope.Clone();
                if (v.Bank != null) { envelope.Bindings = AppendBank(envelope.Bindings, v.Bank, v.BankName); AddBankMetadata(record, v.Bank, v.BankName, Index); }
                envelope.Dxbc = v.Converted.Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Spi, Marker }).ToArray();
                var keywords = Array(Field(record, "m_GlobalKeywordIndices")); var template = keywords.TemplateField.Children[1];
                ReplaceArray(keywords, keywords.Children.Concat(new[] { spiIndex, markerIndex }.Select(i => new AssetTypeValueField { TemplateField = template, Value = new AssetTypeValue(checked((ushort)i)), Children = new List<AssetTypeValueField>() })).ToList());
                SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (v.Kind == 1 ? 1L << 21 : 0)); SetNumber(Field(record, "m_BlobIndex"), output.Count);
                RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original MONO instance added bank binding differs");
                var array = Array(Field(Field(pass, v.Kind == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")); ReplaceArray(array, array.Children.Concat(new[] { record }).ToList()); output.Add(envelope.Encode()); reports.Add(v.Converted.Report);
                requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalMonoInstanceBank", "OriginalProgram" + v.Index,
                    "UNFULFILLED exact original paired source draws, native buffers, full padding, property overrides, resource and pass ownership. Preserve identical complete original unbanked groups, instance/base/material array bits and the original texture view/sampler association across both source eyes; only the complete original UnityPerFrame words may differ and its two raw banks retain every left/right source word. Preserve original V and B, Q=V+B and original two-element bounds in each source draw; SPI physical P=2*V+E becomes logical V before unchanged object/base arithmetic, while the flat fragment carrier stays logical V. Both source viewports, clip/depth/scissor/sample mapping and source-eye association must be supplied exactly for generated viewportE/layerE with OPTIONS3. Original MONO records, selectors, properties, pass state, fallback and dependency ownership remain unchanged. Reject host matrices, inferred defaults, native provider admission and runtime registration.", 0, 0)
                    { OriginalMonoInstanceBank = new OriginalMonoInstanceBankData(v.Index, v.Kind, v.Plan.InstanceStage, v.Buffers.AsReadOnly(), v.Arrays.AsReadOnly(), v.Textures.AsReadOnly(), v.Links.AsReadOnly(), v.Bank, v.BankName) });
            }
            ReplaceArray(names, names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList()); layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output, Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), requirements.AsReadOnly()) };
        }
        private static void AddBankMetadata(AssetTypeValueField record, MonoOriginalBufferBank bank, string semantic, Func<string, long> index)
        {
            var groups = Items(record, "m_ConstantBuffers").ToList(); var bindings = Items(record, "m_ConstantBufferBindings").ToList();
            var source = bindings.Single(b => Number(b, "m_Index") == bank.SourceRegister); var group = groups.Single(g => Number(g, "m_NameIndex") == Number(source, "m_NameIndex")).Clone();
            var vectors = Array(Field(group, "m_VectorParams")); var template = vectors.TemplateField.Children[1];
            Require(template.Children.Select(c => c.Name).OrderBy(n => n).SequenceEqual(new[] { "m_ArraySize", "m_Dim", "m_Index", "m_NameIndex", "m_Type" })
                && template.Children.All(c => c.Type == (c.Name == "m_Type" || c.Name == "m_Dim" ? "SInt8" : "int")), "Original MONO instance raw bank schema differs");
            var raw = new AssetTypeValueField { TemplateField = template, Children = template.Children.Select(c => new AssetTypeValueField { TemplateField = c,
                Value = c.Type == "SInt8" ? new AssetTypeValue((sbyte)0) : new AssetTypeValue(0), Children = new List<AssetTypeValueField>() }).ToList() };
            SetNumber(Field(raw, "m_NameIndex"), index("RawWords")); SetNumber(Field(raw, "m_ArraySize"), 2 * bank.OriginalRows); SetNumber(Field(raw, "m_Dim"), 4); SetNumber(Field(raw, "m_Type"), 1);
            SetNumber(Field(group, "m_NameIndex"), index(semantic)); SetNumber(Field(group, "m_Size"), 32 * bank.OriginalRows);
            ReplaceArray(vectors, new List<AssetTypeValueField> { raw }); ReplaceArray(Array(Field(group, "m_MatrixParams")), new List<AssetTypeValueField>()); ReplaceArray(Array(Field(group, "m_StructParams")), new List<AssetTypeValueField>());
            var target = source.Clone(); SetNumber(Field(target, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(target, "m_Index"), bank.TargetRegister); groups.Add(group); bindings.Add(target);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), groups); ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), bindings);
        }
        private static byte[] AppendBank(byte[] original, MonoOriginalBufferBank bank, string semantic)
        {
            int cursor = 0; int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated original MONO instance bank binding"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            void SkipName() { int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid original MONO instance bank name"); cursor = (cursor + count + 3) & ~3; }
            Integer(); int channels = Integer(); cursor += channels * 8; int groupAt = cursor, groups = Integer();
            for (int g = 0; g < groups; g++)
            {
                SkipName(); Integer(); int fields = Integer(); for (int f = 0; f < fields; f++) { SkipName(); cursor += 24; }
                int structures = Integer(); for (int s = 0; s < structures; s++) { SkipName(); Integer(); Integer(); Integer(); int members = Integer(); for (int m = 0; m < members; m++) { SkipName(); cursor += 24; } }
            }
            int bindingAt = cursor, bindings = Integer();
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Name(string value) { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(groups + 1); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Name(semantic); writer.Write(32 * bank.OriginalRows); writer.Write(1); Name("RawWords"); foreach (int value in new[] { 1, 1, 4, 0, 2 * bank.OriginalRows, 0 }) writer.Write(value); writer.Write(0);
                writer.Write(bindings + 1); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4); Name(semantic); writer.Write(1); writer.Write(bank.TargetRegister); writer.Write(0); return stream.ToArray();
            }
        }
    }
}
