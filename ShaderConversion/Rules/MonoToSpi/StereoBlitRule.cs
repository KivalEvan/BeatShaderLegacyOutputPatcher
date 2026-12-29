using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The consumer identifies the pass and texture that receive the live XR color array.
    // A declaration alone cannot distinguish a screen source from a saved 2D material texture.
    internal static partial class StereoBlitRule
    {
        private const string Stereo = "STEREO_INSTANCING_ON";
        private const string Globals = "m_GlobalKeywordIndices";

        internal static UnityProgram ReadSelector(AssetTypeValueField row, bool isVertex,
            IReadOnlyList<byte[]> programs, Func<long, string> name)
            => ReadSelector(row, isVertex, programs, name, null, out _);

        internal static UnityProgram ReadSelector(AssetTypeValueField row, bool isVertex,
            IReadOnlyList<byte[]> programs, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> proceduralProperties, out OriginalSpiSourceLayout proceduralLayout)
        {
            proceduralLayout = null;
            long blob = Number(row, "m_BlobIndex");
            RequireValid(blob >= 0 && blob < programs.Count, "Invalid source program index");
            var bytes = programs[(int)blob];
            var program = UnityProgram.Parse(bytes);
            uint model = program.ProgramType;
            Require((isVertex ? model == 15 || model == 16 : model == 17 || model == 18)
                && model == Number(row, "m_GpuProgramType"), "Unexpected shader model");
            program.RequireMetadataModel();
            Require(program.Keywords.SequenceEqual(Items(row, Globals).Select(Number).Select(name)) &&
                program.LocalKeywords.SequenceEqual(Items(row, "m_LocalKeywordIndices").Select(Number).Select(name)),
                "Selector does not match its compiled program");
            if (proceduralProperties == null) UnityBindings.Validate(program, row, name);
            else
            {
                proceduralLayout = OriginalProceduralSourceProfile.ReadSpi(row, name, isVertex ? 1 : 0, true,
                    proceduralProperties, program.Dxbc);
                OriginalProceduralSourceProfile.RequireSpiBindings(program, row, name, proceduralLayout);
            }
            return program;
        }

        private static void AlignLayer(AssetTypeValueField vertex, AssetTypeValueField pixel, UnityProgram vs,
            UnityProgram ps, Func<long, string> name, List<byte[]> programs)
        {
            byte[] aligned;
            try
            {
                aligned = D3D11OriginalStaticFirstEyeSource.AlignFullscreenLayer(vs.Dxbc, ps.Dxbc);
                if (aligned == null) return;
                var vertexPlan = OriginalSpiSourceLayout.Read(vertex, name, 1, true).Plan;
                var pixelPlan = OriginalSpiSourceLayout.Read(pixel, name, 0, true).Plan;
                var original = D3D11Original2021Source.Preserve(ps.Dxbc, pixelPlan);
                if (!original.Success) return;
                var linked = D3D11Original2021Source.PreserveWithUnobservedCarrier(vs.Dxbc, vertexPlan,
                    new[] { aligned }, new[] { pixelPlan });
                if (!linked.Success) return;
            }
            catch (Exception error) when (error is UnsupportedProgramException || error is UnsupportedShaderException)
            {
                // A selector outside this optional proof keeps its existing program.
                return;
            }
            ps.Dxbc = aligned;
            SetNumber(Field(pixel, "m_BlobIndex"), programs.Count);
            programs.Add(ps.Encode());
            var reread = ReadSelector(pixel, false, programs, name);
            RequirePreserved(aligned.SequenceEqual(reread.Dxbc), "Fullscreen layer repair did not round-trip");
        }

        internal static StereoBlitStatus Append(AssetTypeValueField pass, string source,
            Dictionary<string, AssetTypeValueField> properties, List<byte[]> programs, bool capturedScene = false,
            bool repairStaticEyes = false)
        {
            if (Number(pass, "m_Type") != 0) return StereoBlitStatus.Unsupported;
            var names = new Dictionary<long, string>();
            long free = 0;
            foreach (var item in Items(pass, "m_NameIndices"))
            {
                long id = Number(item, "second");
                RequireValid(id >= 0 && id <= ushort.MaxValue && !names.ContainsKey(id), "Invalid pass name index");
                names.Add(id, Text(item, "first"));
                free = Math.Max(free, id + 1);
            }
            string Name(long key)
            {
                if (names.TryGetValue(key, out string name)) return name;
                throw new ShaderValidationException("Unknown pass name index");
            }
            long Index(string name)
            {
                foreach (var kv in names) if (kv.Value == name) return kv.Key;
                Require(free <= ushort.MaxValue, "Pass keyword space exhausted");
                AppendPair(ShaderFields.Array(Field(pass, "m_NameIndices")), name, (int)free);
                names.Add(free, name);
                return free++;
            }

            var vs = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var ps = Items(Field(pass, "progFragment"), "m_SubPrograms");
            bool HasStereo(AssetTypeValueField row)
            {
                foreach (var k in Items(row, Globals))
                    if (Name(Number(k)) == Stereo) return true;
                return false;
            }
            UnityProgram ReadBoundProgram(AssetTypeValueField row, bool isVertex)
                => ReadSelector(row, isVertex, programs, Name);
            int vertexStereo = 0, pixelStereo = 0;
            UnityProgram vertexProgram = null, pixelProgram = null;
            AssetTypeValueField vertexSelector = null, pixelSelector = null;
            foreach (var row in vs)
            {
                if (!HasStereo(row)) continue;
                vertexProgram = ReadBoundProgram(row, true);
                vertexSelector = row;
                vertexStereo++;
            }
            bool OnlyVertexAndFragment() =>
                Number(pass, "m_ProgramMask") == 6 &&
                Items(Field(pass, "progGeometry"), "m_SubPrograms").Count == 0 &&
                Items(Field(pass, "progHull"), "m_SubPrograms").Count == 0 &&
                Items(Field(pass, "progDomain"), "m_SubPrograms").Count == 0;

            // Some fullscreen passes generate color or read only a history buffer.
            // Report absence only for one complete plain/stereo pair at the same tier.
            // A misspelled property or a binding on any other stage stays unsupported.
            bool UnboundSource()
            {
                if (vertexStereo != 1 || vs.Count != 2 || ps.Count != 2 || !OnlyVertexAndFragment() ||
                    properties == null || !properties.TryGetValue(source, out var property) || Number(property, "m_Type") != 4 ||
                    Number(Field(property, "m_DefTexture"), "m_TexDim") != 2) return false;
                long tier = Number(vertexSelector, "m_ShaderHardwareTier");
                return CheckStage(vs, vertexSelector, true) && CheckStage(ps, pixelSelector, false);

                bool CheckStage(IList<AssetTypeValueField> rows, AssetTypeValueField stereoRow, bool vertex)
                {
                    foreach (var row in rows)
                    {
                        if (Number(row, "m_ShaderHardwareTier") != tier || Items(row, "m_LocalKeywordIndices").Count != 0 ||
                            Items(row, Globals).Count != (row == stereoRow ? 1 : 0)) return false;
                        foreach (var t in Items(row, "m_TextureParams"))
                            if (Name(Number(t, "m_NameIndex")) == source) return false;
                        if (row != stereoRow) ReadBoundProgram(row, vertex);
                    }
                    return true;
                }
            }

            foreach (var row in ps)
            {
                if (!HasStereo(row)) continue;
                pixelProgram = ReadBoundProgram(row, false);
                pixelSelector = row;
                bool declared = false;
                foreach (var textureParam in Items(row, "m_TextureParams"))
                {
                    if (Name(Number(textureParam, "m_NameIndex")) != source) continue;
                    if (declared || Number(textureParam, "m_Dim") != 5 ||
                        ShaderSerializationSchema.MultisampledTexture(textureParam)) return StereoBlitStatus.Unsupported;
                    declared = true;
                }
                if (!declared)
                    return !capturedScene && UnboundSource() ? StereoBlitStatus.UnboundSource : StereoBlitStatus.Unsupported;
                pixelStereo++;
            }
            if (vertexStereo != 0 || pixelStereo != 0)
            {
                if (vertexStereo == 0 || pixelStereo == 0) return StereoBlitStatus.Unsupported;
                if (repairStaticEyes && vertexStereo == 1 && pixelStereo == 1 && OnlyVertexAndFragment() &&
                    Number(vertexSelector, "m_ShaderHardwareTier") == Number(pixelSelector, "m_ShaderHardwareTier") &&
                    vertexProgram.Keywords.SequenceEqual(pixelProgram.Keywords) &&
                    vertexProgram.LocalKeywords.SequenceEqual(pixelProgram.LocalKeywords))
                    AlignLayer(vertexSelector, pixelSelector, vertexProgram, pixelProgram, Name, programs);
                return StereoBlitStatus.PreservedStereoSelectors;
            }
            if (Items(Field(pass, "progGeometry"), "m_SubPrograms").Count != 0 ||
                Items(Field(pass, "progHull"), "m_SubPrograms").Count != 0 ||
                Items(Field(pass, "progDomain"), "m_SubPrograms").Count != 0)
                return StereoBlitStatus.Unsupported;

            AssetTypeValueField Default(IList<AssetTypeValueField> rows)
            {
                AssetTypeValueField found = null;
                foreach (var row in rows)
                {
                    if (Items(row, "m_LocalKeywordIndices").Count != 0) return null;
                    var keywords = Items(row, Globals);
                    if (keywords.Count == 1 && Name(Number(keywords[0])) == "UNITY_SINGLE_PASS_STEREO") continue;
                    if (keywords.Count != 0 || found != null) return null;
                    found = row;
                }
                return found;
            }
            var vertexRow = Default(vs);
            var pixelRow = Default(ps);
            if (vertexRow == null || pixelRow == null) return StereoBlitStatus.Unsupported;
            AssetTypeValueField texture = null;
            foreach (var t in Items(pixelRow, "m_TextureParams"))
            {
                if (Name(Number(t, "m_NameIndex")) != source) continue;
                if (texture != null) return StereoBlitStatus.Unsupported;
                texture = t;
            }
            if (texture == null || Number(texture, "m_Dim") != 2 || ShaderSerializationSchema.MultisampledTexture(texture))
                return StereoBlitStatus.Unsupported;
            foreach (var vertexTexture in Items(vertexRow, "m_TextureParams"))
                if (Name(Number(vertexTexture, "m_NameIndex")) == source) return StereoBlitStatus.Unsupported;
            int slot = checked((int)Number(texture, "m_Index"));
            int sampler = checked((int)Number(texture, "m_SamplerIndex"));
            if (slot < 0 || slot >= 128 || sampler < 0 || sampler >= 16) return StereoBlitStatus.Unsupported;

            MonoToSpiNativeFieldsRule.Stage Read(AssetTypeValueField row, bool isVertex)
            {
                var program = ReadBoundProgram(row, isVertex);
                Require(program.Encode().SequenceEqual(programs[(int)Number(row, "m_BlobIndex")]),
                    "Default program did not round-trip");
                return MonoToSpiNativeFieldsRule.PrepareNativeCohort(row, program, isVertex, Name, properties,
                    captureBinding: capturedScene && !isVertex ? source : null);
            }
            var vertex = Read(vertexRow, true);
            var pixel = Read(pixelRow, false);
            var pair = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, vertex.Plan,
                pixel.Envelope.Dxbc, pixel.Plan);
            RequireProgram(pair.RejectionKind, string.Join(" ", pair.Diagnostics));
            pixel.Converted = D3D11MonoToSpiRetargeter.ConvertNativeCaptureFields(pixel.Envelope.Dxbc, pixel.Plan,
                pixel.Mappings.Select(m => m.Bank), pixel.Target, pixel.Eyes, slot);
            RequireProgram(pixel.Converted.RejectionKind, string.Join(" ", pixel.Converted.Diagnostics));
            var link = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex.Converted.Program, pixel.Converted.Program);
            RequireProgram(link.RejectionKind, string.Join(" ", link.Diagnostics));
            var reads = D3D11NativeCaptureArrayContract.Validate(vertex.Converted.Program, pixel.Converted.Program, slot, sampler);
            RequireProgram(reads.RejectionKind, string.Join(" ", reads.Diagnostics));

            long spi = Index(Stereo);
            void Add(MonoToSpiNativeFieldsRule.Stage stage)
            {
                var record = stage.Record.Clone();
                var program = stage.Envelope.Clone();
                if (!stage.Vertex)
                {
                    program.Bindings = UnityBindings.Rewrite(program, stage.Record, Name, null, new HashSet<string> { source });
                    foreach (var t in Items(record, "m_TextureParams"))
                        if (Name(Number(t, "m_NameIndex")) == source) SetNumber(Field(t, "m_Dim"), 5);
                }
                MonoToSpiNativeFieldsRule.AddNativeCohortMetadata(record, program, stage, Index);
                program.Dxbc = stage.Converted.Program;
                program.Keywords = new[] { Stereo };
                var keys = ShaderFields.Array(Field(record, Globals));
                var element = keys.TemplateField.Children[1];
                Require(element.Type == "UInt16", "Unsupported keyword index representation");
                ReplaceArray(keys, new List<AssetTypeValueField> {
                    new AssetTypeValueField { TemplateField = element, Value = new AssetTypeValue((ushort)spi),
                        Children = new List<AssetTypeValueField>() } });
                SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements")
                    | (1L << 11) | (stage.Vertex ? 1L << 21 : 1L << 10));
                SetNumber(Field(record, "m_BlobIndex"), programs.Count);
                var encoded = program.Encode();
                UnityBindings.Validate(UnityProgram.Parse(encoded), record, Name);
                programs.Add(encoded);
                var records = ShaderFields.Array(Field(Field(pass, stage.Vertex ? "progVertex" : "progFragment"), "m_SubPrograms"));
                records.Children.Add(record);
                ReplaceArray(records, records.Children);
            }
            Add(vertex);
            Add(pixel);
            var indices = ShaderFields.Array(Field(pass, "m_NameIndices"));
            indices.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
            return StereoBlitStatus.Added;
        }
    }
}
