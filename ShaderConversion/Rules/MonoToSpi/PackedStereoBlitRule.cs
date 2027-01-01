using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using Dxbc = ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    internal static partial class PackedStereoBlitRule
    {
        private const string Spi = "STEREO_INSTANCING_ON";
        private const string NativeView = "UnityStereoViewBuffer";
        // Preserve the published binding names for existing explicit-draw consumers.
        private const string StereoSource = "_VivifyFullscreenSourceArray";
        private const string StereoHistory = "_VivifyFullscreenHistoryArray";

        private sealed class SourceTexture
        {
            internal readonly OriginalSpsSourceTexture Original, Alias;
            internal SourceTexture(OriginalSpsSourceTexture original, OriginalSpsSourceTexture alias)
            { Original = original; Alias = alias; }
        }

        private static AssetTypeValueField Pass(AssetTypeValueField source)
            => Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();

        internal static StereoBlitStatus Prepare(AssetTypeValueField shader, AssetTypeValueField pass, string version,
            StereoBlit draw, Unity2021ShaderInspection info, bool bigEndian, ISet<string> approvedPackedHistories,
            bool allowDepthNormals, out AssetTypeValueField changed, out PackedStereoBlitArrays aliases, out bool readsDepthNormals)
        {
            changed = null;
            aliases = default;
            readsDepthNormals = false;
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6) return StereoBlitStatus.Unsupported;
            var names = ReadNames(pass);
            var selected = new HashSet<AssetTypeValueField>(new[] { "progVertex", "progFragment" }.SelectMany(stage =>
                Items(Field(pass, stage), "m_PlayerSubPrograms").SelectMany(bucket => ShaderFields.Array(bucket).Children)));
            var stereo = info.Variants.Where(v => selected.Contains(v.Record) && info.Programs[v.ProgramIndex].Keywords.Contains(Spi)).ToArray();
            var vertex = stereo.Where(v => v.StageName == "progVertex").ToArray();
            var pixels = stereo.Where(v => v.StageName == "progFragment").ToArray();
            if (stereo.Length != 0)
            {
                if (vertex.Length == 0 || pixels.Length == 0) return StereoBlitStatus.Unsupported;
                foreach (var stage in stereo) info.Programs[stage.ProgramIndex].RequireMetadataModel();
                if (pixels.All(v => HasArray(v, draw.Source, info, names)))
                {
                    readsDepthNormals = allowDepthNormals && ReadsDepthNormals(shader, pass, draw, info, names, vertex, pixels);
                    return StereoBlitStatus.PreservedStereoSelectors;
                }
                if (!draw.BindPackedArrayAliases || vertex.Length != 1 || pixels.Length != 1
                    || !pixels.All(v => HasArray(v, StereoSource, info, names))) return StereoBlitStatus.Unsupported;
                // A familiar alias name is not proof that a prior writer generated this shader.
                // Reverse only the exact append, and re-run the same authored source proof.
                var original = shader.Clone();
                RestoreOriginal(original, version, info);
                var sourceInfo = Unity2021ShaderSchema.Inspect(original);
                var replayHistory = Append(original, version, draw, sourceInfo, approvedPackedHistories);
                Require(original.WriteToByteArray(bigEndian).SequenceEqual(shader.WriteToByteArray(bigEndian)),
                    "Existing packed fullscreen aliases do not reproduce the proved append");
                aliases = ArrayAliases(replayHistory);
                return StereoBlitStatus.PreservedStereoSelectors;
            }
            if (!draw.BindPackedArrayAliases) return StereoBlitStatus.Unsupported;
            var candidate = shader.Clone();
            var history = Append(candidate, version, draw, Unity2021ShaderSchema.Inspect(candidate), approvedPackedHistories);
            changed = candidate;
            aliases = ArrayAliases(history);
            return StereoBlitStatus.Added;
        }

        private static Dictionary<long, string> ReadNames(AssetTypeValueField pass)
        {
            var names = new Dictionary<long, string>();
            foreach (var entry in Items(pass, "m_NameIndices"))
            {
                long index = Number(entry, "second");
                string name = Text(entry, "first");
                RequireValid(index >= 0 && index <= ushort.MaxValue && name.Length > 0 && !names.ContainsKey(index),
                    "Invalid packed fullscreen pass name index");
                names.Add(index, name);
            }
            return names;
        }

        private static PackedStereoBlitArrays ArrayAliases(string history)
            => new PackedStereoBlitArrays(StereoSource, history == null ? null : StereoHistory, history);

        private static bool HasArray(Unity2021PlayerVariant pixel, string binding, Unity2021ShaderInspection info,
            Dictionary<long, string> names)
        {
            var common = Items(pixel.CommonParameters, "m_TextureParams")
                .Where(p => names.TryGetValue(Number(p, "m_NameIndex"), out string name) && name == binding)
                .Select(p => (Number(p, "m_Index"), Number(p, "m_SamplerIndex"),
                    2 * Number(p, "m_Dim") + (ShaderSerializationSchema.MultisampledTexture(p) ? 1 : 0)));
            var local = info.Parameters[pixel.ParameterIndex].Bindings.Where(b => b.Kind == 0 && b.Name == binding)
                .Select(b => ((long)b.Slot, (long)b.Extra, (long)b.TextureFlags));
            var textures = common.Concat(local).Distinct().ToArray();
            return textures.Length == 1 && textures[0].Item3 == 10;
        }

        private static void RestoreOriginal(AssetTypeValueField shader, string version, Unity2021ShaderInspection info)
        {
            var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 && info.Entries.Count > 4,
                "Unexpected existing packed append shape");
            int prefix = info.Entries.Count - 4;
            for (int i = 0; i < 2; ++i)
            {
                string stage = i == 0 ? "progVertex" : "progFragment";
                var appended = info.Variants.Where(v => v.StageName == stage && v.ProgramIndex == prefix + 2 * i + 1).ToArray();
                Require(appended.Length == 1 && appended[0].IsTierIndependent && appended[0].ParameterIndex == prefix + i * 2
                    && info.Programs[appended[0].ProgramIndex].Keywords.SequenceEqual(new[] { Spi }), "Unexpected existing packed append records");
                var field = Field(Pass(shader), stage);
                var records = ShaderFields.Array(Items(field, "m_PlayerSubPrograms")[appended[0].Bucket]);
                var parameters = ShaderFields.Array(Items(field, "m_ParameterBlobIndices")[appended[0].Bucket]);
                Require(Number(records.Children.Last(), "m_BlobIndex") == appended[0].ProgramIndex
                    && Number(parameters.Children.Last()) == appended[0].ParameterIndex, "Existing packed append is not the final occurrence");
                ReplaceArray(records, records.Children.Take(records.Children.Count - 1).ToList());
                ReplaceArray(parameters, parameters.Children.Take(parameters.Children.Count - 1).ToList());
            }
            ShaderProgramLayout.Read(shader, ShaderSerializationSchema.Read(shader).EntrySize, version, true).Write(info.Entries.Take(prefix).ToList());
        }

        private static string Append(AssetTypeValueField tree, string version, StereoBlit draw,
            Unity2021ShaderInspection info, ISet<string> approvedPackedHistories)
        {
            Require(version == "2021.3.16f1", "Packed fullscreen append requires the verified Unity 2021.3.16f1 layout");
            ShaderDependencyRequirements.RequireStandalone(tree, version);
            var schema = ShaderSerializationSchema.Read(tree);
            Require(info.StageCounts.SequenceEqual(new long[] { 2 }), "Fullscreen append requires two D3D11 stages");
            RequireLimit(info.Entries.Count <= UnityProgramTable.MaximumOutputProgramCount - 4, "Packed fullscreen append exceeds the program-table limit");
            Require(draw.Pass == 0 && Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Count == 1
                && Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes").Count == 1,
                "Packed fullscreen append requires one authored pass");
            var pass = Pass(tree);
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !ShaderSerializationSchema.ProceduralInstancing(pass), "Unsupported fullscreen pass role or stages");
            Require(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").All(tag =>
                !Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Fullscreen pass requires its original untagged role");
            int stereoIndex = System.Array.IndexOf(info.KeywordNames, Spi);
            Require(stereoIndex >= 0 && info.KeywordFlags[stereoIndex] == 0, "No existing global SPI keyword");
            Require(info.Variants.All(v => v.IsTierIndependent && v.StageName is "progVertex" or "progFragment"),
                "Unsupported fullscreen player stage/tier");
            var names = ReadNames(pass);
            string[] Keywords(Unity2021PlayerVariant v) => info.Programs[v.ProgramIndex].Keywords;
            Require(info.Variants.All(v => Keywords(v).Length == 0 || Keywords(v).SequenceEqual(new[] { "INSTANCING_ON" })),
                "Unsupported additional active fullscreen selector");
            foreach (var stage in new[] { "progVertex", "progFragment" })
                Require(PlayerKeywordSelection.Read(pass, stage, schema, info.KeywordNames.Length).Contains(stereoIndex),
                    "Original selector mask does not include SPI");
            var defaultVertex = info.Variants.Where(v => v.StageName == "progVertex" && Keywords(v).Length == 0).ToArray();
            var defaultPixel = info.Variants.Where(v => v.StageName == "progFragment" && Keywords(v).Length == 0).ToArray();
            Require(defaultVertex.Length == 1 && defaultPixel.Length == 1, "Ambiguous packed default stage selectors");
            var vertex = defaultVertex[0]; var pixel = defaultPixel[0];
            var vs = info.Programs[vertex.ProgramIndex];
            var ps = info.Programs[pixel.ProgramIndex];

            Unity2021OriginalSourceLayout Read(Unity2021PlayerVariant v, UnityProgram p, int stage)
                => Unity2021OriginalSourceLayout.ReadWithSource(info.Parameters[v.ParameterIndex], v.CommonParameters, names, stage, false, p.Dxbc);
            var vertexLayout = Read(vertex, vs, 1);
            var pixelLayout = Read(pixel, ps, 0);
            Require(vertexLayout.Textures.Count == 0, "Fullscreen vertex has texture input");
            var sourceTextures = pixelLayout.Textures.OrderBy(t => t.Register).ToArray();
            Require(sourceTextures.Length is 1 or 2 && sourceTextures.Count(t => t.BindingName == draw.Source) == 1
                && sourceTextures.All(t => t.UnityDimension == 2 && t.SamplerRegister >= 0),
                "Fullscreen fragment requires the requested Texture2D and at most one ordinary history Texture2D");
            string history = sourceTextures.SingleOrDefault(t => t.BindingName != draw.Source)?.BindingName;
            Require(draw.PackedHistory != null ? history == draw.PackedHistory
                : history == null || approvedPackedHistories?.Contains(history) == true,
                "Second texture lacks a proved history producer");
            var commonTextures = Items(pixel.CommonParameters, "m_TextureParams");
            RequireValid(commonTextures.Count == sourceTextures.Length && commonTextures.All(c => sourceTextures.Any(t =>
                names[Number(c, "m_NameIndex")] == t.BindingName && Number(c, "m_Index") == t.Register)),
                "Shared fullscreen texture associations differ");
            var properties = Items(Field(Field(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props");
            Require(history == null || draw.PackedHistory != null || properties.All(p => Text(p, "m_Name") != history),
                "Inferred history binding is shadowed by a ShaderLab material property");
            bool IsAlias(string name) => name is StereoSource or StereoHistory;
            RequireValid(properties.All(p => !IsAlias(Text(p, "m_Name"))) && !names.Values.Any(IsAlias),
                "Preexisting fullscreen source alias");
            var vertexPlan = StaticPlan(vertexLayout);
            var pixelPlan = StaticPlan(pixelLayout);
            VerifyResult(D3D11ProgramRetargeter.ValidateOriginalStaticLink(vs.Dxbc, vertexPlan, ps.Dxbc, pixelPlan),
                "Original static source link");

            var frame = vertexLayout.Buffers.SingleOrDefault(b => b.BindingName == "UnityPerFrame");
            var vp = frame?.Fields.SingleOrDefault(f => f.BindingName == "unity_MatrixVP");
            Require(vp != null && frame.VariantByteSize == 368 && vp.ByteOffset == 272 && vp.Rows == 4 && vp.Columns == 4
                && vp.UnityNumericType == 0 && vp.ArrayElements == 0 && vp.StructureName == null,
                "Unsupported original native VP location");
            int vertexTarget = FreshSlot(vertexPlan);
            var vsStage = D3D11MonoToSpiRetargeter.ConvertNativeFields(vs.Dxbc, vertexPlan,
                new[] { new MonoNativeStereoField(frame.Register, vp.ByteOffset / 16, 4, 32) }, vertexTarget, []);
            RequireProgram(vsStage.RejectionKind, "Native fullscreen vertex: " + string.Join("; ", vsStage.Diagnostics));
            var pixelSpi = new ProgramRetargetingPlan(pixelPlan.Stage, pixelPlan.Buffers,
                pixelPlan.Textures.Select(t => new TextureSlot(t.Register, t.Dimension, stereoArray: true)),
                pixelPlan.Samplers, [], null, [], forwardEye: true);
            var psStage = D3D11ProgramRetargeter.Convert(ps.Dxbc, pixelSpi);
            RequireProgram(psStage.RejectionKind, "Native fullscreen pixel: " + string.Join("; ", psStage.Diagnostics));
            var usable = Enumerable.Range(0, 128).Where(slot => pixelPlan.Textures.All(t => t.Register != slot)).Take(sourceTextures.Length);
            var sources = sourceTextures.Zip(usable, (t, slot) => new SourceTexture(t,
                new OriginalSpsSourceTexture(t.BindingName == draw.Source ? StereoSource : StereoHistory, slot, 5, t.SamplerRegister)))
                .ToArray();
            RequireValid(sources.Length == sourceTextures.Length, "Insufficient fresh XR source slots");
            var pixelBytes = RetainSharedAndMoveArrays(ps.Dxbc, psStage.Program, sources);
            VerifyEyePair(vsStage.Program, pixelBytes, ps.Dxbc, sources);
            var programs = new List<byte[]>(info.Entries);
            var vertexParameters = Unity2021Parameters.Parse(info.Entries[vertex.ParameterIndex]);
            Require(vertexParameters.Groups.All(g => g.Name != NativeView)
                && vertexParameters.Bindings.All(b => b.Name != NativeView), "Preexisting native stereo view binding");
            vertexParameters.Groups.Add(new Unity2021Parameters.Group {
                Name = NativeView, Size = 1056, Structures = [],
                Parameters = [new Unity2021Parameters.Parameter { Name = "unity_StereoMatrixVP",
                    Type = 0, Rows = 4, Columns = 4, Matrix = 1, ArraySize = 2, Offset = 512 }],
            });
            vertexParameters.Bindings.Add(new Unity2021Parameters.Binding { Name = NativeView, Kind = 1, Slot = vertexTarget });
            var pixelParameters = Unity2021Parameters.Parse(info.Entries[pixel.ParameterIndex]);
            foreach (var moved in sources)
            {
                var alias = moved.Alias;
                Require(pixelParameters.Bindings.All(b => b.Kind != 0 || b.Name != alias.BindingName && b.Slot != alias.Register),
                    "Variant resource conflicts with fullscreen source alias");
                pixelParameters.Bindings.Add(new Unity2021Parameters.Binding {
                    Name = alias.BindingName, Kind = 0, Slot = alias.Register, Extra = alias.SamplerRegister, TextureFlags = 10,
                });
            }

            ushort[] selector = [checked((ushort)stereoIndex)];
            AppendVariant(pass, programs, info, vertex, vertexParameters.Encode(), vsStage.Program, selector);
            AppendVariant(pass, programs, info, pixel, pixelParameters.Encode(), pixelBytes, selector);
            ShaderProgramLayout.Read(tree, schema.EntrySize, version).Write(programs);
            var checkedOutput = Unity2021ShaderSchema.Inspect(tree);
            RequirePreserved(checkedOutput.Entries.Count == info.Entries.Count + 4
                && info.Entries.Zip(checkedOutput.Entries, (before, after) => before.SequenceEqual(after)).All(same => same)
                && checkedOutput.Entries.Zip(programs, (before, after) => before.SequenceEqual(after)).All(same => same)
                && checkedOutput.Variants.Count == info.Variants.Count + 2, "Packed fullscreen output lost source records or its proved append");
            return history;
        }

        private static void AppendVariant(AssetTypeValueField pass, List<byte[]> programs, Unity2021ShaderInspection info,
            Unity2021PlayerVariant variant, byte[] parameters, byte[] code, ushort[] selector)
        {
            int parameterIndex = programs.Count;
            programs.Add(parameters);
            int programIndex = programs.Count;
            var envelope = info.Programs[variant.ProgramIndex].Clone();
            envelope.Keywords = selector.Select(i => info.KeywordNames[i]).ToArray();
            envelope.Dxbc = code;
            programs.Add(envelope.Encode());

            var row = variant.Record.Clone();
            var keywords = ShaderFields.Array(Field(row, "m_KeywordIndices"));
            var template = keywords.TemplateField.Children[1];
            RequireValid(template.ValueType == AssetValueType.UInt16, "Unexpected player keyword element type");
            var keys = new List<AssetTypeValueField>(selector.Length);
            foreach (ushort key in selector)
                keys.Add(new AssetTypeValueField { TemplateField = template, Value = new AssetTypeValue(key), Children = [] });
            ReplaceArray(keywords, keys);
            SetNumber(Field(row, "m_BlobIndex"), programIndex);
            SetNumber(Field(row, "m_ShaderRequirements"), Number(row, "m_ShaderRequirements") | (1L << 11) |
                (1L << (variant.StageName == "progVertex" ? 21 : 10)));
            var stage = Field(pass, variant.StageName);
            var records = ShaderFields.Array(Items(stage, "m_PlayerSubPrograms")[variant.Bucket]);
            var references = ShaderFields.Array(Items(stage, "m_ParameterBlobIndices")[variant.Bucket]);
            var reference = variant.ParameterReference.Clone();
            SetNumber(reference, parameterIndex);
            records.Children.Add(row);
            references.Children.Add(reference);
            ReplaceArray(records, records.Children);
            ReplaceArray(references, references.Children);
        }

        private static byte[] RetainSharedAndMoveArrays(byte[] original, byte[] converted, SourceTexture[] sources)
        {
            var sections = Dxbc.ParseContainer(converted);
            var code = sections.Single(part => part.Tag is "SHDR" or "SHEX");
            var shader = Dxbc.DecodeShader(code.Data);
            var originalDeclarations = Code(original).Instructions.Where(i => i.Opcode == 88)
                .ToDictionary(i => i.Operands[0].Indices[0].Immediate);
            var output = new List<Dxbc.Instruction>();
            int declarationCount = 0;
            foreach (var instruction in shader.Instructions)
            {
                var resource = instruction.Operands.SingleOrDefault(o => o.Kind == Dxbc.Resource);
                if (resource is null)
                {
                    output.Add(instruction);
                    continue;
                }
                var moved = sources.Single(t => Dxbc.IsRegister(resource, Dxbc.Resource, (uint)t.Original.Register));
                if (instruction.Opcode == 88)
                {
                    var unchanged = originalDeclarations[(uint)moved.Original.Register];
                    RequireValid(((instruction.Words[0] >> 11) & 31) == 8 && ((unchanged.Words[0] >> 11) & 31) == 3
                        && instruction.Suffix.SequenceEqual(unchanged.Suffix) && unchanged.Suffix.SequenceEqual(new[] { 0x5555u }),
                        "Fullscreen alias view must retain original FLOAT component layout");
                    output.Add(unchanged);
                    declarationCount++;
                }
                var words = instruction.Words.ToArray();
                words[resource.Indices[0].WordOffset] = (uint)moved.Alias.Register;
                output.Add(Dxbc.DecodeInstruction(words, instruction.Offset));
            }
            RequireValid(declarationCount == sources.Length, "Unhandled fullscreen resource declaration");
            var bytes = Dxbc.SerializeContainer(sections.Select(part => part == code
                ? new Dxbc.Section(code.Tag, Dxbc.EncodeShader(shader.Version, output)) : part).ToArray());
            VerifyResult(D3D11ProgramValidator.Validate(bytes), "Relocated fullscreen source DXBC");
            foreach (var moved in sources)
            {
                RequirePreserved(CountSamples(bytes, moved.Original.Register) == 0
                    && CountSamples(bytes, moved.Alias.Register) == CountSamples(original, moved.Original.Register),
                    "Original texture sample sites did not move exhaustively");
            }
            return bytes;
        }

        private static ProgramRetargetingPlan StaticPlan(Unity2021OriginalSourceLayout layout)
        {
            var source = layout.Plan;
            Require(!source.Stereo && !source.BaseBuffer.HasValue && !source.StructuredBufferRegister.HasValue
                && source.Buffers.All(b => b.ElementStrideRows == 0), "Static fullscreen expects no instancing or procedural metadata");
            return new ProgramRetargetingPlan(source.Stage,
                source.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows, b.ReadableMasks)), source.Textures, source.Samplers,
                [], null, [], stereoInstancing: false);
        }

        private static int FreshSlot(ProgramRetargetingPlan plan)
        {
            for (int slot = 0; slot < 15; ++slot)
                if (plan.Buffers.All(b => b.Register != slot)) return slot;
            throw new UnsupportedShaderException("No free fullscreen vertex constant-buffer slot");
        }

        private static int CountSamples(byte[] program, int slot)
        {
            var code = Dxbc.ParseContainer(program).Single(section => section.Tag is "SHDR" or "SHEX");
            return Dxbc.DecodeShader(code.Data).Instructions.Count(i =>
                !Dxbc.IsDeclaration(i.Opcode)
                && i.Operands.Any(o => Dxbc.IsRegister(o, Dxbc.Resource, (uint)slot)));
        }

        private static void VerifyResult(ProgramValidationResult result, string role)
            => RequireProgram(result.RejectionKind, role + ": " + string.Join("; ", result.Diagnostics));

        private static Dxbc.Shader Code(byte[] bytes)
            => Dxbc.DecodeShader(Dxbc.ParseContainer(bytes).Single(s => s.Tag is "SHDR" or "SHEX").Data);

        private static uint SemanticRegister(byte[] bytes, string section, uint semantic)
            => Dxbc.DecodeSignature(Dxbc.ParseContainer(bytes).Single(s => s.Tag == section).Data)
                .Single(s => s.SystemValue == semantic).Register;

        private static bool X(Dxbc.Operand operand, int kind, uint number)
            => Dxbc.IsRegister(operand, kind, number) && Dxbc.ScalarX(operand) && operand.Modifier == 0;

        private static bool Mask(Dxbc.Operand operand, int kind, uint number, int mask)
            => Dxbc.IsRegister(operand, kind, number) && operand.Selection == 0 && operand.Components == mask && operand.Modifier == 0;

        private static uint VerifyParityEntry(Dxbc.Instruction[] instructions, uint input)
        {
            var first = instructions.First(i => !Dxbc.IsDeclaration(i.Opcode));
            var destination = first.Operands[0];
            uint eye = destination.Indices[0].Immediate;
            RequirePreserved(first.Opcode == Dxbc.And && Mask(destination, Dxbc.Temp, eye, 1)
                && X(first.Operands[1], Dxbc.Input, input) && first.Operands[2].Kind == Dxbc.Immediate32
                && first.Operands[2].Literals.SequenceEqual(new uint[] { 1 }), "Generated entry eye is not exact input parity");
            RequirePreserved(instructions.Where(i => !ReferenceEquals(i, first) && !Dxbc.IsDeclaration(i.Opcode))
                .SelectMany(i => i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode)))
                .All(o => !Dxbc.IsRegister(o, Dxbc.Temp, eye) || o.Selection == 0 && (o.Components & 1) == 0),
                "Generated physical-eye integer may be overwritten");
            return eye;
        }

        private static void VerifyEyePair(byte[] vertex, byte[] pixel, byte[] originalPixel, SourceTexture[] sources)
        {
            VerifyResult(D3D11Unity2021MonoSource.ValidateInterface(vertex, pixel), "Complete derivative stage link");
            VerifyResult(D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex, pixel), "Derivative rasterizer eye link");
            var vertexInstructions = Code(vertex).Instructions;
            uint instance = SemanticRegister(vertex, "ISGN", Dxbc.InstanceId);
            uint eyeOutput = SemanticRegister(vertex, "OSGN", Dxbc.RenderTargetArrayIndex);
            uint vertexEye = VerifyParityEntry(vertexInstructions, instance);
            var layerWrite = vertexInstructions.Where(i => !Dxbc.IsDeclaration(i.Opcode))
                .Single(i => i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                    .Any(o => Dxbc.IsRegister(o, Dxbc.Output, eyeOutput)));
            RequirePreserved(layerWrite.Opcode == Dxbc.Mov && (layerWrite.Words[0] & 0x00fff800u) == 0
                && Mask(layerWrite.Operands[0], Dxbc.Output, eyeOutput, 1)
                && X(layerWrite.Operands[1], Dxbc.Temp, vertexEye), "Vertex layer is not physical instance parity");

            var shader = Code(pixel);
            var instructions = shader.Instructions;
            uint input = SemanticRegister(pixel, "ISGN", Dxbc.RenderTargetArrayIndex);
            var eyeDeclaration = instructions.Single(i => i.Opcode == 100 && Dxbc.IsRegister(i.Operands[0], Dxbc.Input, input));
            RequirePreserved(Mask(eyeDeclaration.Operands[0], Dxbc.Input, input, 1)
                && (eyeDeclaration.Words[0] >> 11 & 15) == 1 && eyeDeclaration.Suffix.SequenceEqual(new[] { Dxbc.RenderTargetArrayIndex }),
                "Packed alias lacks a flat rasterizer eye");
            uint eye = VerifyParityEntry(instructions, input);
            var first = instructions.First(i => !Dxbc.IsDeclaration(i.Opcode));
            var flow = DxbcStructuredControlFlow.Create(shader);
            var incoming = Enumerable.Range(0, instructions.Length).SelectMany(index => flow.Successors[index]
                .Select(successor => (index, successor))).ToLookup(pair => pair.successor, pair => pair.index);
            var originals = Code(originalPixel).Instructions;
            int seen = 0, samples = 0;
            for (int index = 0; index < instructions.Length; index++)
            {
                var instruction = instructions[index];
                if (ReferenceEquals(instruction, first) || ReferenceEquals(instruction, eyeDeclaration)
                    || instruction.Opcode == 88 && sources.Any(t => Dxbc.IsRegister(instruction.Operands[0], Dxbc.Resource, (uint)t.Alias.Register)))
                    continue;
                var moved = instruction.Opcode == Dxbc.Mov && index + 2 < instructions.Length
                    && instructions[index + 1].Opcode == 86 ? sources.SingleOrDefault(t => instructions[index + 2].Operands.Any(
                        o => Dxbc.IsRegister(o, Dxbc.Resource, (uint)t.Alias.Register))) : null;
                if (moved != null)
                {
                    var source = moved.Original;
                    var alias = moved.Alias;
                    var sample = instructions[index + 2];
                    var cast = instructions[index + 1];
                    uint coordinate = instruction.Operands[0].Indices[0].Immediate;
                    RequirePreserved(incoming[index + 1].SequenceEqual(new[] { index })
                        && incoming[index + 2].SequenceEqual(new[] { index + 1 }),
                        "Control flow can bypass fullscreen coordinate initialization");
                    RequirePreserved((instruction.Words[0] & 0x00fff800u) == 0 && (cast.Words[0] & 0x00fff800u) == 0
                        && Mask(instruction.Operands[0], Dxbc.Temp, coordinate, 3)
                        && Mask(cast.Operands[0], Dxbc.Temp, coordinate, 4) && X(cast.Operands[1], Dxbc.Temp, eye)
                        && sample.Operands[1].Words.SequenceEqual(new uint[] { 0x00100e46, coordinate }),
                        "Fullscreen sample Z does not use its immediately defined rasterizer eye");
                    var original = originals[seen++];
                    RequirePreserved(original.Opcode == 69 && sample.Opcode == original.Opcode
                        && original.Operands[1].Words.SequenceEqual(instruction.Operands[1].Words)
                        && Dxbc.IsRegister(original.Operands[2], Dxbc.Resource, (uint)source.Register)
                        && Dxbc.IsRegister(original.Operands[3], Dxbc.Sampler, (uint)source.SamplerRegister),
                        "Fullscreen XY or original texture/sampler input changed");
                    var originalOperands = original.Operands.Select(o => o.Words).ToArray();
                    originalOperands[1] = sample.Operands[1].Words;
                    var resourceWords = originalOperands[2].ToArray();
                    resourceWords[original.Operands[2].Indices[0].WordOffset - original.Operands[2].Start] = (uint)alias.Register;
                    originalOperands[2] = resourceWords;
                    var expected = Dxbc.ReplaceOperands(original, originalOperands).Words.ToArray();
                    DxbcSampleExtensions.RetargetDimension(expected, 8);
                    RequirePreserved(sample.Words.SequenceEqual(expected), "Fullscreen sample changed outside the proved coordinate and resource edits");
                    index += 2;
                    samples++;
                    continue;
                }
                var originalInstruction = originals[seen++];
                RequirePreserved(instruction.Opcode == Dxbc.DclTemps && originalInstruction.Opcode == Dxbc.DclTemps
                    ? instruction.Suffix[0] == originalInstruction.Suffix[0] + 2
                    : instruction.Words.SequenceEqual(originalInstruction.Words),
                    "Non-sampling original fragment instruction changed");
            }
            RequirePreserved(seen == originals.Length && samples > 0 && samples == sources.Sum(t => CountSamples(pixel, t.Alias.Register)),
                "Generated fullscreen fragment has an unproved or missing original sample");
        }

    }
}
