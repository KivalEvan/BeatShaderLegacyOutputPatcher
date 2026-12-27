using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Closed original two-pass layout. Viewer draws acquire SPI; shadow draws
    // retain the original light/face/slice projection and remain MONO.
    internal static class MonoToSpiTwoPassRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        private const string StereoBuffer = "UnityStereoViewBuffer", StereoMatrix = "unity_StereoMatrixVP";

        private sealed class Source
        {
            internal AssetTypeValueField Form, Subshader;
            internal AssetTypeValueField[] Passes;
            internal Dictionary<long, string>[] Names;
            internal ShaderProgramLayout Layout;
            internal UnityProgram[] Programs;
        }

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2
                && Items(Field(form, "m_PropInfo"), "m_Props").Any(p => Text(p, "m_Name") == "_Texture2Speed_copy");
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
        {
            var source = ReadSource(tree, version);
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            return Prepare(tree, version, addTags, source);
        }

        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(tree, version, addTags, ReadSource(tree, version));

        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var source = ReadSource(tree, version);
            context.Validate(tree, version);
            return Prepare(tree, version, addTags, source);
        }

        private static Source ReadSource(AssetTypeValueField tree, string version)
        {
            Require(version == "2019.3.2f1" || version == "2019.3.15f1", "Unqualified original two-pass source version");
            Require(LegacyUnlitRule.EntrySize(tree) == 12, "Unqualified original two-pass program-table schema");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2, "Two-pass conversion requires the complete original subshader");
            var passes = Items(subs[0], "m_Passes").ToArray();
            var layout = ShaderProgramLayout.Read(tree, 12, version);
            Require(!layout.IsMixed, "Two-pass conversion requires its complete D3D11-only source");
            ShaderInputValidation.ValidateKnownLayout(tree, version);
            var programs = layout.TargetPrograms.Select(UnityProgram.Parse).ToArray();
            Require(programs.Length == 16, "Unqualified original two-pass program count");
            var maps = new Dictionary<long, string>[2]; var indices = new HashSet<long>();
            for (int p = 0; p < 2; p++)
            {
                var pass = passes[p];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                    && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                    && Field(pass, "m_HasInstancingVariant").AsBool == (p == 0), "Unqualified original two-pass kind/capabilities");
                foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    Require(!layout.TargetRecords(pass, stage).Any(), "Two-pass conversion does not support " + stage);
                var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
                Require(modes.SequenceEqual(new[] { p == 0 ? "FORWARDBASE" : "SHADOWCASTER" }), "Unqualified original two-pass routing");
                var names = new Dictionary<long, string>(); var nameArray = Items(pass, "m_NameIndices");
                foreach (var pair in nameArray)
                {
                    long index = Number(pair, "second"); string value = Text(pair, "first");
                    RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(value), "Invalid two-pass name map");
                    names.Add(index, value);
                }
                Require(nameArray.Select(n => Text(n, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal)), "Unqualified two-pass name-map ordering");
                Require(!names.Values.Intersect(new[] { Spi, Compatibility, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Two-pass conversion requires original static MONO selectors");
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing two-pass name index"); return name; }
                maps[p] = names;
                for (int stage = 0; stage < 2; stage++)
                {
                    bool vertex = stage == 0;
                    var records = Items(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms");
                    Require(records.Count == (p == 0 ? vertex ? 8 : 4 : 2), "Unqualified original two-pass stage family");
                    for (int i = 0; i < records.Count; i++)
                    {
                        var record = records[i]; var keys = new List<string>();
                        if (p == 0)
                        {
                            keys.Add("DIRECTIONAL"); if ((i & 1) != 0) keys.Add("LIGHTPROBE_SH");
                            if ((i & 2) != 0) keys.Add("SHADOWS_SCREEN"); if ((i & 4) != 0) keys.Add("VERTEXLIGHT_ON");
                        }
                        else keys.Add(i == 0 ? "SHADOWS_DEPTH" : "SHADOWS_CUBE");
                        Require(Items(record, "m_GlobalKeywordIndices").Select(k => Name(Number(k))).SequenceEqual(keys)
                            && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                            && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227,
                            "Unqualified original two-pass stage selector/model/tier/requirements");
                        long index = Number(record, "m_BlobIndex");
                        RequireValid(index >= 0 && index < programs.Length, "Invalid two-pass original program index"); indices.Add(index);
                        var envelope = programs[index];
                        RequireValid(envelope.Version == 201806140 && envelope.ProgramType == Number(record, "m_GpuProgramType")
                            && envelope.Keywords.SequenceEqual(keys) && envelope.LocalKeywords.Length == 0, "Two-pass metadata/envelope mismatch");
                        RequirePreserved(envelope.Encode().SequenceEqual(layout.TargetPrograms[(int)index]), "Original two-pass envelope cannot round-trip");
                        // Complete metadata/envelope agreement must precede every edit.
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original two-pass binding mismatch");
                        Plan(record, vertex, p, Name);
                    }
                }
            }
            RequireValid(indices.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, programs.Length).Select(i => (long)i)), "Unreferenced two-pass original program");
            RequireProperties(form, version);
            return new Source { Form = form, Subshader = subs[0], Passes = passes, Names = maps, Layout = layout, Programs = programs };
        }

        private static void RequireProperties(AssetTypeValueField form, string version)
        {
            var records = Items(Field(form, "m_PropInfo"), "m_Props"); var properties = ShaderMaterialProperties.Read(records, version);
            string[] names = { "_Color", "_UseVertexcolors", "_CustomColors", "_Glow", "_ColorIntensity", "_Rgb", "_RotateRainbow", "_RgbScale", "_RGBspeed", "_MainTexture", "_Offset", "_Texture1", "_Texture1Speed", "_Texture1intensity", "_Texture", "_Texture2Speed_copy", "_Texture2intensity" };
            int[] types = { 0, 2, 2, 2, 2, 2, 2, 2, 2, 4, 1, 4, 1, -1, 4, 1, -1 };
            Require(records.Select(p => Text(p, "m_Name")).SequenceEqual(names) && properties.Count == names.Length, "Unqualified two-pass material property cohort");
            long intensity = Number(properties["_Texture1intensity"], "m_Type");
            Require(intensity == 3 || version == "2019.3.2f1" && intensity == 2, "Unqualified two-pass intensity property type");
            for (int i = 0; i < names.Length; i++)
            {
                var property = properties[names[i]];
                Require(Number(property, "m_Type") == (types[i] < 0 ? intensity : types[i]) && Number(property, "m_Flags") == 0,
                    "Unqualified two-pass material property: " + names[i]);
                string[] attributes = i == 0 ? new[] { "Header(Color  RGB  Glow  Settings)", "Header(Set color to white before exporting)" }
                    : new[] { 1, 2, 5, 6 }.Contains(i) ? new[] { "MaterialToggle" }
                    : i == 9 ? new[] { "Header(Main Texture Settings)" } : i == 11 ? new[] { "Header(Distortion 1)" }
                    : i == 14 ? new[] { "Header(Distortion 2)" } : new string[0];
                Require(Items(property, "m_Attributes").Select(a => a.AsString).SequenceEqual(attributes), "Unqualified two-pass material attributes: " + names[i]);
                if (types[i] == 4) Require(Number(Field(property, "m_DefTexture"), "m_TexDim") == 2, "Two-pass material requires Texture2D");
                if (types[i] < 0 && intensity == 3) Require(Field(property, "m_DefValue[1]").AsFloat == -1 && Field(property, "m_DefValue[2]").AsFloat == 1,
                    "Unqualified original intensity range");
            }
        }

        private static ConstantBufferSlot Group(AssetTypeValueField record, int slot, string semantic, int size,
            Func<long, string> name, bool matrices, params Tuple<string, int, int>[] fields)
        {
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            var group = groups[slot]; var binding = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(binding.Length == 1, "Missing or duplicate two-pass group binding");
            Require(name(Number(group, "m_NameIndex")) == semantic && Number(group, "m_Size") == size && Number(binding[0], "m_Index") == slot
                && Items(group, "m_StructParams").Count == 0 && Items(group, matrices ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified original two-pass buffer: " + semantic);
            var actual = Items(group, matrices ? "m_MatrixParams" : "m_VectorParams");
            Require(actual.Count == fields.Length, "Unqualified original two-pass field count"); var masks = new int[size / 16];
            for (int i = 0; i < fields.Length; i++)
            {
                var expected = fields[i]; var field = actual[i];
                Require(name(Number(field, "m_NameIndex")) == expected.Item1 && Number(field, "m_Index") == expected.Item2
                    && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0 && Number(field, matrices ? "m_RowCount" : "m_Dim") == expected.Item3,
                    "Unqualified original two-pass Float32 field: " + expected.Item1);
                if (matrices) for (int r = 0; r < 4; r++) masks[expected.Item2 / 16 + r] = 15;
                else masks[expected.Item2 / 16] |= ((1 << expected.Item3) - 1) << (expected.Item2 % 16 / 4);
            }
            return new ConstantBufferSlot(slot, size / 16, masks);
        }

        private static ProgramRetargetingPlan Plan(AssetTypeValueField record, bool vertex, int pass, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported original two-pass loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            int count = vertex ? pass == 0 ? 2 : 3 : pass == 0 ? 3 : 0;
            Require(groups.Count == count && bindings.Count == count && groups.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == count
                && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == count && bindings.Select(b => Number(b, "m_Index")).Distinct().Count() == count,
                "Unqualified original two-pass group cohort");
            var slots = new List<ConstantBufferSlot>();
            if (vertex)
            {
                int first = pass == 0 ? 0 : 1;
                if (pass == 1)
                {
                    Group(record, 0, "UnityShadows", 416, name, false, Tuple.Create("unity_LightShadowBias", 80, 4));
                    bool cube = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).Contains("SHADOWS_CUBE");
                    slots.Add(new ConstantBufferSlot(0, 26, Enumerable.Range(0, 26).Select(r => r == 5 ? cube ? 2 : 3 : 0)));
                }
                slots.Add(Group(record, first, "UnityPerDraw", 176, name, true, Tuple.Create("unity_ObjectToWorld", 0, 4)));
                slots.Add(Group(record, first + 1, "UnityPerFrame", 368, name, true, Tuple.Create("unity_MatrixVP", 272, 4)));
            }
            else if (pass == 0)
            {
                slots.Add(Group(record, 0, "$Globals", 64, name, false, Tuple.Create("_Texture1_ST", 32, 4), Tuple.Create("_Texture_ST", 48, 4)));
                Group(record, 1, "UnityPerCamera", 144, name, false, Tuple.Create("_Time", 0, 4));
                slots.Add(new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }));
                slots.Add(Group(record, 2, "Props", 112, name, false, Tuple.Create("_Color", 0, 4), Tuple.Create("_Glow", 16, 1), Tuple.Create("_RgbScale", 20, 1),
                    Tuple.Create("_Rgb", 24, 1), Tuple.Create("_ColorIntensity", 28, 1), Tuple.Create("_RGBspeed", 32, 1), Tuple.Create("_RotateRainbow", 36, 1),
                    Tuple.Create("_Texture1Speed", 48, 4), Tuple.Create("_Texture2Speed_copy", 64, 4), Tuple.Create("_Texture2intensity", 80, 1),
                    Tuple.Create("_Texture1intensity", 84, 1), Tuple.Create("_UseVertexcolors", 88, 1), Tuple.Create("_Offset", 96, 4)));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = vertex ? pass == 0 ? new[] { 0, 4, 3 } : new[] { 0 } : new int[0];
            int[] targets = vertex ? pass == 0 ? new[] { 0, 5, 3 } : new[] { 0 } : new int[0];
            Require(Number(channels, "m_SourceMap") == (vertex ? pass == 0 ? 25 : 1 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(v => v), "Unqualified two-pass mesh channels");
            var textures = Items(record, "m_TextureParams"); var resources = new List<TextureSlot>();
            int textureCount = !vertex && pass == 0 ? 3 : 0;
            Require(textures.Count == textureCount, "Unqualified two-pass resource cohort");
            for (int i = 0; i < textureCount; i++)
            {
                var texture = textures[i];
                Require(name(Number(texture, "m_NameIndex")) == new[] { "_Texture1", "_Texture", "_MainTexture" }[i]
                    && Number(texture, "m_Index") == i && Number(texture, "m_SamplerIndex") == i && Number(texture, "m_Dim") == 2
                    && !Field(texture, "m_MultiSampled").AsBool, "Unqualified two-pass Texture2D/sampler"); resources.Add(new TextureSlot(i, 3));
            }
            return new ProgramRetargetingPlan(vertex ? 1 : 0, slots, resources, Enumerable.Range(0, textureCount), new BufferScalarLocation[0], null,
                new StereoRowMapping[0], stereoInstancing: pass == 0);
        }

        private static ShaderRewrite Prepare(AssetTypeValueField tree, string version, bool addTags, Source source)
        {
            var original = source.Layout.TargetPrograms; var output = new List<byte[]>(original); var conversions = new List<StageConversionReport>();
            var plans = new List<RuntimeBufferPlan>();
            for (int p = 0; p < 2; p++)
            {
                var pass = source.Passes[p]; var names = source.Names[p]; var nameArray = Array(Field(pass, "m_NameIndices"));
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing two-pass name index"); return name; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Two-pass name-index overflow");
                    names.Add(index, name); AppendPair(nameArray, name, (int)index); return index;
                }
                long marker = Index(Compatibility), spi = p == 0 ? Index(Spi) : -1;
                for (int stage = 0; stage < 2; stage++)
                {
                    bool vertex = stage == 0; var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                    var records = array.Children.ToList();
                    foreach (var old in array.Children)
                    {
                        var record = old.Clone(); var envelope = source.Programs[(int)Number(old, "m_BlobIndex")].Clone(); var originalDxbc = envelope.Dxbc;
                        var plan = Plan(old, vertex, p, Name); var edits = new List<BufferBindingEdit>();
                        if (vertex && p == 0)
                        {
                            var edit = new BufferBindingEdit { SourceName = "UnityPerFrame", TargetName = StereoBuffer, TargetSize = 1056 };
                            edit.ParameterNames.Add("unity_MatrixVP", StereoMatrix); edit.ParameterOffsets.Add("unity_MatrixVP", 512); edit.ParameterArraySizes.Add("unity_MatrixVP", 2); edits.Add(edit);
                        }
                        else if (vertex)
                            foreach (string group in new[] { "UnityShadows", "UnityPerDraw", "UnityPerFrame" })
                                edits.Add(new BufferBindingEdit { SourceName = group, TargetName = ShadowAlias(version, group),
                                    TargetSize = (int)Number(Items(old, "m_ConstantBuffers").Single(b => Name(Number(b, "m_NameIndex")) == group), "m_Size") });
                        envelope.Bindings = UnityBindings.Rewrite(envelope, old, Name, edits, new HashSet<string>());
                        var converted = vertex && p == 0 ? D3D11MonoToSpiRetargeter.Convert(envelope.Dxbc, new MonoToSpiVertexPlan(plan.Buffers, 0, 1))
                            : D3D11ProgramRetargeter.Convert(envelope.Dxbc, plan);
                        RequireProgram(converted.RejectionKind, "Two-pass DXBC: " + string.Join("; ", converted.Diagnostics));
                        RequireValid(converted.Report.VersionToken == (vertex ? 0x10040u : 0x40u), "Two-pass metadata differs from original shader model");
                        RequireInputs(converted.Report, vertex, p);
                        if (!(vertex && p == 0)) RequirePreserved(converted.Program.SequenceEqual(originalDxbc), "Original fragment/shadow bytecode changed");
                        foreach (var edit in edits)
                        {
                            var group = Items(record, "m_ConstantBuffers").Single(b => Name(Number(b, "m_NameIndex")) == edit.SourceName);
                            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
                            SetNumber(Field(group, "m_NameIndex"), Index(edit.TargetName)); SetNumber(Field(binding, "m_NameIndex"), Index(edit.TargetName));
                            if (p == 0)
                            {
                                SetNumber(Field(group, "m_Size"), 1056); var matrix = Items(group, "m_MatrixParams").Single();
                                SetNumber(Field(matrix, "m_NameIndex"), Index(StereoMatrix)); SetNumber(Field(matrix, "m_Index"), 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
                            }
                        }
                        envelope.Dxbc = converted.Program;
                        envelope.Keywords = envelope.Keywords.Concat(p == 0 ? new[] { Spi, Compatibility } : new[] { Compatibility }).ToArray();
                        AppendKeywords(record, p == 0 ? new[] { spi, marker } : new[] { marker });
                        SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (p == 0) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Added two-pass bindings disagree");
                        output.Add(envelope.Encode()); records.Add(record); conversions.Add(converted.Report);
                    }
                    ReplaceArray(array, records);
                }
                ReplaceArray(nameArray, nameArray.Children.OrderBy(n => Text(n, "first"), StringComparer.Ordinal).ToList());
            }
            // Both original ForwardBase feature links project only VS-only
            // VERTEXLIGHT_ON; appended records keep that original keyword.
            var vertices = Items(Field(source.Passes[0], "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(source.Passes[0], "progFragment"), "m_SubPrograms");
            for (int i = 0; i < 8; i++) RequirePair(source.Programs[(int)Number(vertices[i], "m_BlobIndex")].Dxbc, output[16 + i],
                source.Programs[(int)Number(pixels[i % 4], "m_BlobIndex")].Dxbc, conversions[8 + i % 4]);
            foreach (var pair in new[] { Tuple.Create("UnityShadows", 416, new RuntimeBufferParameter("unity_LightShadowBias", 80, 4)),
                Tuple.Create("UnityPerDraw", 176, new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, 4)),
                Tuple.Create("UnityPerFrame", 368, new RuntimeBufferParameter("unity_MatrixVP", 272, 4, 4)) })
                plans.Add(new RuntimeBufferPlan(pair.Item1, ShadowAlias(version, pair.Item1), pair.Item2, new[] { pair.Item3 }, RuntimeBufferLifetime.Draw));
            if (addTags)
            {
                var tags = Array(Field(Field(source.Subshader, "m_Tags"), "tags"));
                Require(!tags.Children.Any(t => Text(t, "first").Equals("RenderPipeline", StringComparison.OrdinalIgnoreCase)), "Existing RenderPipeline tag is preserved");
                AppendPair(tags, "RenderPipeline", "UniversalPipeline");
            }
            source.Layout.Write(output);
            return new ShaderRewrite { OriginalPrograms = original, OutputPrograms = output,
                Report = new ShaderConversionReport(Text(source.Form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(),
                    conversions.AsReadOnly(), plans.AsReadOnly(), Requirements(version).ToList().AsReadOnly(), monoToSpi: null) };
        }

        private static string ShadowAlias(string version, string semantic) => "AssetPipelineOriginalShadowDraw_" + version.Replace('.', '_') + "_" + semantic;

        private static void AppendKeywords(AssetTypeValueField record, long[] indices)
        {
            var array = Array(Field(record, "m_GlobalKeywordIndices"));
            Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16" && !array.TemplateField.Children[1].IsArray,
                "Unsupported two-pass keyword schema"); var entries = array.Children.ToList();
            foreach (long index in indices) entries.Add(new AssetTypeValueField { TemplateField = array.TemplateField.Children[1],
                Value = new AssetTypeValue((ushort)index), Children = new List<AssetTypeValueField>() });
            ReplaceArray(array, entries);
        }

        private static void RequireInputs(StageConversionReport report, bool vertex, int pass)
        {
            var inputs = report.OriginalInputs;
            string[] names = vertex ? pass == 0 ? new[] { "POSITION", "TEXCOORD", "COLOR" } : new[] { "POSITION" }
                : pass == 0 ? new[] { "SV_POSITION", "TEXCOORD", "COLOR", "SV_IsFrontFace" } : new[] { "SV_POSITION", "SV_IsFrontFace" };
            int[] masks = vertex ? pass == 0 ? new[] { 15, 3, 15 } : new[] { 15 } : pass == 0 ? new[] { 15, 3, 15, 1 } : new[] { 15, 1 };
            int[] used = vertex ? pass == 0 ? new[] { 7, 3, 15 } : new[] { 7 } : pass == 0 ? new[] { 0, 3, 7, 0 } : new[] { 0, 0 };
            Require(inputs != null && inputs.Count == names.Length && !report.UsesFragmentDiscard && !report.WritesFragmentDepth,
                "Unqualified original two-pass stage/input cohort");
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i]; bool face = names[i] == "SV_IsFrontFace";
                Require(input.Semantic.Equals(names[i], StringComparison.OrdinalIgnoreCase) && input.Register == i && input.SemanticIndex == 0
                    && input.ComponentType == (face ? 1u : 3u) && input.SystemValue == (face ? 9u : !vertex && i == 0 ? 1u : 0u)
                    && input.SignatureMask == masks[i] && input.UsedMask == used[i] && input.ConsumedMask == used[i] && input.DeclaredMask == used[i],
                    "Unqualified two-pass original input: " + names[i]);
            }
        }

        private static void RequirePair(byte[] originalVertex, byte[] addedEnvelope, byte[] originalPixel, StageConversionReport pixelReport)
        {
            byte[] addedVertex = UnityProgram.Parse(addedEnvelope).Dxbc;
            byte[] Signature(byte[] program)
            {
                RequireProgram(D3D11ProgramValidator.Validate(program).RejectionKind, "Invalid two-pass signature proof");
                for (int i = 0; i < BitConverter.ToUInt32(program, 28); i++)
                {
                    int at = checked((int)BitConverter.ToUInt32(program, 32 + 4 * i));
                    if (Encoding.ASCII.GetString(program, at, 4) == "OSGN") return program.Skip(at + 8).Take((int)BitConverter.ToUInt32(program, at + 4)).ToArray();
                }
                throw new UnsupportedShaderException("Missing two-pass vertex output signature");
            }
            var before = Signature(originalVertex); var after = Signature(addedVertex);
            Require(BitConverter.ToUInt32(before, 0) == 3 && BitConverter.ToUInt32(after, 0) == 4, "Unqualified two-pass output signature count");
            for (int i = 0; i < 3; i++)
            {
                int row = 8 + 24 * i, oldName = (int)BitConverter.ToUInt32(before, row), newName = (int)BitConverter.ToUInt32(after, row);
                string TextAt(byte[] bytes, int start) { int end = start; while (bytes[end] != 0) end++; return Encoding.ASCII.GetString(bytes, start, end - start); }
                var semantic = TextAt(before, oldName);
                Require(semantic.Equals(new[] { "SV_POSITION", "TEXCOORD", "COLOR" }[i], StringComparison.OrdinalIgnoreCase)
                    && semantic == TextAt(after, newName) && before.Skip(row + 4).Take(20).SequenceEqual(after.Skip(row + 4).Take(20)), "Original two-pass vertex output changed");
                foreach (var input in pixelReport.OriginalInputs.Where(x => x.ConsumedMask != 0 && x.Semantic.Equals(semantic, StringComparison.OrdinalIgnoreCase)))
                    Require(input.SemanticIndex == BitConverter.ToUInt32(before, row + 4) && input.SystemValue == BitConverter.ToUInt32(before, row + 8)
                        && input.ComponentType == BitConverter.ToUInt32(before, row + 12) && (input.ConsumedMask & ~before[row + 20]) == 0
                        && (input.ConsumedMask & before[row + 21]) == 0, "Two-pass fragment input lacks original vertex producer");
            }
            RequireProgram(D3D11ProgramValidator.Validate(originalPixel).RejectionKind, "Invalid original two-pass fragment");
        }

        private static IEnumerable<ShaderRuntimeRequirement> Requirements(string version)
        {
            yield return new ShaderRuntimeRequirement("OriginalStereoModeSelection", Compatibility,
                "UNFULFILLED distinct original two-pass selection. ForwardBase added records require STEREO_INSTANCING_ON + ASSET_PIPELINE_COMPATIBILITY; ShadowCaster added records require ASSET_PIPELINE_COMPATIBILITY with all viewer stereo modes disabled and remain MONO. Preserve all16 original programs/records and original feature, tier, model, requirement, capability, pass, dependency and fallback selection. ForwardBase keeps8 VS/4 PS DIRECTIONAL plus optional LIGHTPROBE_SH/SHADOWS_SCREEN; project only VS-only VERTEXLIGHT_ON for links VS0/4->PS8, VS1/5->PS9, VS2/6->PS10, VS3/7->PS11. ShadowCaster keeps both SHADOWS_DEPTH and SHADOWS_CUBE pairs. No cross-product, dropped feature, graph/native admission or generic MonoToSpiDescriptor admission is supplied. MonoToSpi is intentionally null; not every appended stage is SPI.");
            yield return new ShaderRuntimeRequirement("TwoPassViewerNativeBinding", StereoBuffer,
                "UNFULFILLED original " + version + " viewer native ABI and paired-eye delivery. Preserve VS cb0 UnityPerDraw/176 ObjectToWorld Float32x4x4 at0 and every original word/unread byte/padding. Only source VS cb1 UnityPerFrame/368 VP at272 maps to native cb1 UnityStereoViewBuffer/1056 StereoMatrixVP[2] at512,64-byte eye stride. Prove same-eye VP, instance parity, render-target layer and original draw semantics on the pinned target; no custom viewer buffer, producer or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("TwoPassOriginalAnimatedMaterialInputs", "Props",
                "UNFULFILLED original " + version + " native material/time/resource delivery. Preserve complete PS cb0 $Globals/64 with Texture1_ST at32 and Texture_ST at48; cb1 UnityPerCamera/144 with native Float32 Time vec4 at0; cb2 Props/112 with Color at0, Glow16, RgbScale20, Rgb24, ColorIntensity28, RGBspeed32, RotateRainbow36, Texture1Speed48, Texture2Speed_copy64, Texture2intensity80, Texture1intensity84, UseVertexcolors88, Offset96. Preserve every original word, unread field, padding, material/default/renderer precedence and source numeric bits; exclude native time/matrix material overrides. Keep exact original-frame time, scale/pause/update lifetime for both eyes without recomputing a clock or supplying defaults. Preserve17 original property trees including both measured Range[-1,1] and Float scalar forms; retain all3 Texture2D/samplers at t0/s0 Texture1, t1/s1 Texture and t2/s2 MainTexture with original transforms, encodings, extents and lifetimes. Original animation, sampling, color/alpha math and fragment bytecode remain exact. No replacement native group, texture provider or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("TwoPassOriginalShadowDraw", ShadowAlias(version, "UnityPerFrame"),
                "UNFULFILLED original " + version + " light/face/slice draw producer. Added compatibility-only MONO ShadowCaster stages preserve byte-exact original linear-bias/cube/depth math and require private full original draw groups: cb0 " + ShadowAlias(version, "UnityShadows") + "/416 with Float32 LightShadowBias vec4 at80; cb1 " + ShadowAlias(version, "UnityPerDraw") + "/176 with ObjectToWorld at0; cb2 " + ShadowAlias(version, "UnityPerFrame") + "/368 with the original single light/face/slice MatrixVP at272. Copy every source word including unread fields/padding with exact original draw lifetime/ownership and numeric bits. Never use viewer-eye projections, duplicate the light projection by eye, fabricate bias, zero padding or derive missing values. Preserve original shadow target/face/slice, viewport, depth convention, near clamp, raster/blend/depth/stencil state and pass scheduling. No shadow draw producer, native ownership, target service or runtime admission is supplied.", 0, 1);
            yield return new ShaderRuntimeRequirement("TwoPassOriginalPassRouting", "FORWARDBASE",
                "UNFULFILLED explicit original ForwardBase scheduling, transparent draw order and original attachments. Preserve all original pass/state/tag bytes; stock URP does not route this LightMode. No scheduler or native admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("TwoPassOriginalPassRouting", "SHADOWCASTER",
                "UNFULFILLED explicit original ShadowCaster selection and light/face/slice scheduling. Preserve all original state/tags, dependencies/fallbacks and draw attachments; do not schedule it as a viewer SPI pass. No scheduler or native admission is supplied.", 0, 1);
            yield return new ShaderRuntimeRequirement("TwoPassOriginalInstancingCapability", "m_HasInstancingVariant",
                "UNFULFILLED original capability/selection semantics. Keep ForwardBase m_HasInstancingVariant=true and ShadowCaster=false exactly. The qualified records are static MONO source stages with no object instance-ID inputs or instance buffer reads; the stored flag and added viewer eye/layer rewrite do not prove object-instancing support. Do not synthesize omitted variants, alter flags or infer object-instancing delivery/admission.", 0, 0);
        }
    }
}
