using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class OrderedLightRecords
        {
            private void QualifyClear(AssetTypeValueField shader, ShaderSerializationSchema schema, List<AssetTypeValueField> passes, int clearCount)
            {
                var layout = ShaderProgramLayout.Read(shader, schema.EntrySize, member.UnityVersion);
                // Bit-plane passes share the projection programs. Validate each
                // serialized binding but decode each shared executable only once.
                var cachedVertices = new Dictionary<int, UnityProgram>();
                (long Blob, (uint Register, uint Row) Camera)[] projection = null;
                for (int i = 0; i < clearCount; i++)
                {
                    var pass = passes[i];
                    var state = Field(pass, "m_State");
                    int bit = i == 0 ? 0 : 1 << (i - 1);
                    int writeMask = i < 2 ? MaxStencil : bit;
                    ShaderFields.Require(Fixed(state, "zWrite", i == 0 ? 1 : 0) && Fixed(state, "zTest", i == 0 ? 8 : 2) &&
                        Fixed(state, "culling", 0) && Fixed(state, "stencilReadMask", MaxStencil) &&
                        Fixed(state, "stencilRef", i < 2 ? i : MaxStencil) && Fixed(state, "stencilWriteMask", writeMask) &&
                        Stencil(state, 8, 2, 0, i == 1 ? 1 : 0) && ReplaceColor(state, i == 0 ? 15 : 0),
                        "Light-record clear or bit-plane state differs");
                    var vertices = Programs(layout, schema, pass, "progVertex", 15, false, cachedVertices);
                    projection ??= new (long, (uint, uint))[vertices.Count];
                    for (int v = 0; v < vertices.Count; v++)
                    {
                        var entry = vertices[v];
                        var camera = OrthoRow(entry.Record, entry.Name, clear: true);
                        var key = (Number(entry.Record, "m_BlobIndex"), camera);
                        if (i == 0)
                        {
                            projection[v] = key;
                            RequireOrthoClear(entry.Program, camera);
                        }
                        else ShaderFields.Require(key == projection[v], "Light-record bit planes do not share one projection");
                    }
                    foreach (var entry in Programs(layout, schema, pass, "progFragment", 17, false))
                        RequireClearFragment(entry.Program, bit);
                }
            }

            private void QualifyWriter(AssetTypeValueField shader, ShaderSerializationSchema schema, AssetTypeValueField pass)
            {
                var layout = ShaderProgramLayout.Read(shader, schema.EntrySize, member.UnityVersion);
                var state = Field(pass, "m_State");
                ShaderFields.Require(Fixed(state, "zWrite", 0) && Fixed(state, "zTest", 8) && Fixed(state, "culling", 0) &&
                    Fixed(state, "stencilReadMask", MaxStencil) && Fixed(state, "stencilWriteMask", MaxStencil) &&
                    Fixed(state, "stencilRef", 1) && Stencil(state, 3, 4, 4, 0) && ReplaceColor(state, 15),
                    "Light-record writer cannot update the ordered stencil counter");
                foreach (var entry in Programs(layout, schema, pass, "progVertex", 15, true))
                    RequireProgram(entry.Program, 1);
                foreach (var entry in Programs(layout, schema, pass, "progFragment", 17, true))
                {
                    var fragment = RequireProgram(entry.Program, 0);
                    ShaderFields.Require(fragment.Outputs.Length == 1 && fragment.Outputs[0].Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase)
                        && fragment.Outputs[0].ComponentType == 3 && fragment.Outputs[0].Mask == 15,
                        "Light-record writer must emit one Float32x4 record");
                }
                foreach (var entry in Programs(layout, schema, pass, "progGeometry", 19, true))
                {
                    var geometry = RequireProgram(entry.Program, 2);
                    var body = Body(geometry);
                    ShaderFields.Require(body.Length > 4 && body.Take(4).Select(i => i.Opcode).SequenceEqual(new[] { Ne, If, Ret, EndIf }) &&
                        CompareOrtho(body[0], OrthoRow(entry.Record, entry.Name)) &&
                        (body[1].Words[0] & 0x40000u) != 0 && TempRead(body[1].Operands[0], body[0].Operands[0], 0) &&
                        body.Skip(4).Any(i => i.Opcode == 19 || i.Opcode == 117),
                        "Geometry must return before writing in a perspective camera");
                }
            }

            private static bool Stencil(AssetTypeValueField state, int comp, int pass, int fail, int zfail)
            {
                var common = Field(state, "stencilOp");
                var front = Field(state, "stencilOpFront");
                var back = Field(state, "stencilOpBack");
                return Fixed(common, "comp", comp) && Fixed(common, "pass", pass) && Fixed(common, "fail", fail) &&
                    Fixed(common, "zFail", zfail) && Neutral(front) && Neutral(back);

                static bool Neutral(AssetTypeValueField value)
                    => Fixed(value, "comp", 8) && Fixed(value, "pass", 0) && Fixed(value, "fail", 0) && Fixed(value, "zFail", 0);
            }

            private static bool ReplaceColor(AssetTypeValueField state, int channels)
            {
                var b = Field(state, "rtBlend0");
                return !NativeBool(state, "rtSeparateBlend") && Fixed(state, "alphaToMask", 0) &&
                    Fixed(b, "colMask", channels) && Fixed(b, "srcBlend", 1) && Fixed(b, "destBlend", 0) &&
                    Fixed(b, "srcBlendAlpha", 1) && Fixed(b, "destBlendAlpha", 0) &&
                    Fixed(b, "blendOp", 0) && Fixed(b, "blendOpAlpha", 0);
            }

            private static List<(AssetTypeValueField Record, UnityProgram Program, Func<long, string> Name)> Programs(
                ShaderProgramLayout layout, ShaderSerializationSchema schema, AssetTypeValueField pass, string stage, int model,
                bool instancing, Dictionary<int, UnityProgram> cache = null)
            {
                var names = new Dictionary<long, string>();
                foreach (var row in Items(pass, "m_NameIndices"))
                {
                    long index = Number(row, "second");
                    ShaderFields.Require(!names.ContainsKey(index), "Ambiguous ordered light-record name table");
                    names.Add(index, Text(row, "first"));
                }
                string Name(long index) => names.TryGetValue(index, out var value) ? value :
                    throw new UnsupportedShaderException("Unknown ordered light-record name");
                var result = new List<(AssetTypeValueField, UnityProgram, Func<long, string>)>();
                var selectors = new HashSet<int>();
                foreach (var row in layout.TargetRecords(pass, stage))
                {
                    ShaderFields.Require(Number(row, "m_GpuProgramType") == model && Items(row, "m_LocalKeywordIndices").Count == 0 &&
                        Items(row, "m_TextureParams").Count == 0, "Unexpected ordered light-record stage");
                    int flags = 0;
                    var keys = Items(row, "m_GlobalKeywordIndices").Select(key => Name(Number(key))).ToArray();
                    foreach (string key in keys)
                    {
                        int bit = key == "STEREO_INSTANCING_ON" ? 1 : key == "INSTANCING_ON" && instancing ? 2 : 0;
                        ShaderFields.Require(bit != 0 && (flags & bit) == 0, "Unexpected ordered light-record selector");
                        flags |= bit;
                    }
                    ShaderFields.Require(selectors.Add(flags), "Repeated ordered light-record selector");
                    long index = Number(row, "m_BlobIndex");
                    ShaderFields.Require(index >= 0 && index < layout.TargetPrograms.Count, "Missing ordered light-record program");
                    if (cache == null || !cache.TryGetValue((int)index, out var executable))
                    {
                        executable = UnityProgram.Parse(layout.TargetPrograms[(int)index]);
                        cache?.Add((int)index, executable);
                    }
                    ShaderFields.Require(executable.ProgramType == model && schema.SupportsEnvelope(executable.Version) &&
                        executable.Keywords.SequenceEqual(keys) && executable.LocalKeywords.Length == 0,
                        "Ordered light-record metadata differs from its program");
                    executable.RequireMetadataModel();
                    UnityBindings.Validate(executable, row, Name);
                    result.Add((row, executable, Name));
                }
                ShaderFields.Require(selectors.Count == (instancing ? 4 : 2), "Incomplete ordered light-record selector group");
                return result;
            }

            private static DxbcOriginalPipelineFormat.Decoded RequireProgram(UnityProgram program, int stage)
            {
                var code = DxbcOriginalPipelineFormat.Parse(program.Dxbc, stage);
                ShaderFields.Require(code.Sections.All(section => section.Tag != "SFI0") &&
                    Body(code).All(i => i.Operands.SelectMany(o => o.Walk()).All(o => o.Kind != Resource && o.Kind != Sampler)),
                    "Unexpected producer resource or feature flag");
                return code;
            }

            private static (uint Register, uint Row) OrthoRow(AssetTypeValueField record, Func<long, string> name, bool clear = false)
            {
                var banks = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera").ToArray();
                ShaderFields.Require(banks.Length == 1, "Missing orthographic camera bank");
                var bank = banks[0];
                var values = Items(bank, "m_VectorParams").Where(v => name(Number(v, "m_NameIndex")) == Ortho).ToArray();
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera").ToArray();
                ShaderFields.Require(values.Length == 1 && bindings.Length == 1 && Number(values[0], "m_Dim") == 4 &&
                    Number(values[0], "m_ArraySize") == 0 && Number(values[0], "m_Type") == 0, "Missing Float32 orthographic flag");
                long offset = Number(values[0], "m_Index");
                ShaderFields.Require(offset is 112 or 128 && Number(bank, "m_Size") == offset + 16, "Unknown native orthographic camera layout");
                if (clear)
                    ShaderFields.Require(Items(bank, "m_VectorParams").Any(v =>
                        name(Number(v, "m_NameIndex")) == "_ScreenParams" && Number(v, "m_Index") == offset - 32 &&
                        Number(v, "m_ArraySize") == 0 && Number(v, "m_Dim") == 4 && Number(v, "m_Type") == 0),
                        "Missing clear projection screen dimensions");
                long register = Number(bindings[0], "m_Index");
                ShaderFields.Require(register is >= 0 and < 14, "Invalid orthographic camera register");
                return ((uint)register, (uint)offset / 16);
            }

            private static void RequireOrthoClear(UnityProgram vertex, (uint Register, uint Row) ortho)
            {
                var code = RequireProgram(vertex, 1);
                var body = Body(code);
                var position = code.Outputs.Where(output => output.SystemValue == Position && output.Mask == 15).ToArray();
                ShaderFields.Require(position.Length == 1 &&
                    body.Select(i => i.Opcode).SequenceEqual(new[] { Add, Mul, Eq, Mul, Mov, And, Mul, Mov, Ret }) &&
                    CompareOrtho(body[2], ortho), "Missing orthographic clear position guard");
                var offset = body[0].Operands;
                var scale = body[1].Operands;
                const uint half = 0x3f000000;
                ShaderFields.Require(code.Inputs.Length == 1 && code.Inputs[0].Name.Equals("POSITION", StringComparison.OrdinalIgnoreCase) &&
                    Direct(offset[1], Input, code.Inputs[0].Register) && UsesY(offset[1]) &&
                    offset[2].Kind == Immediate32 && offset[2].Modifier == 0 && offset[2].Literals.Length == 4 &&
                    offset[2].Literals[1] == half && offset[0].Kind == Temp && (offset[0].Components & 2) != 0 &&
                    SameRegister(scale[1], offset[0]) && UsesY(scale[1]) && scale[2].Kind == Cb &&
                    scale[2].Indices.Length == 2 && scale[2].Indices.All(i => i.Relative == null) &&
                    scale[2].Indices[0].Immediate == ortho.Register && scale[2].Indices[1].Immediate == ortho.Row - 2 &&
                    UsesY(scale[2]) && (scale[0].Components & 2) != 0 && code.Outputs.Any(o =>
                        o.Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase) && o.SemanticIndex == 0 &&
                        (o.Mask & 2) != 0 && Direct(scale[0], Output, o.Register)), "Clear must project the screen row");
                var gate = body[5].Operands;
                var y = body[6].Operands;
                var xzw = body[7].Operands;
                ShaderFields.Require(TempRead(gate[1], body[2].Operands[0], 0) &&
                    gate[0].Kind == Temp && gate[0].Selection == 0 && gate[0].Components == 15 &&
                    !SameRegister(body[3].Operands[0], body[2].Operands[0]) &&
                    !SameRegister(body[4].Operands[0], body[2].Operands[0]) &&
                    Direct(y[0], Output, position[0].Register) && y[0].Components == 2 && TempRead(y[1], gate[0], 1) &&
                    Direct(xzw[0], Output, position[0].Register) && xzw[0].Components == 13 &&
                    xzw[1].Kind == Temp && SameRegister(xzw[1], gate[0]) && xzw[1].Modifier == 0,
                    "Clear clip position has an unguarded path");
            }

            private static void RequireClearFragment(UnityProgram fragment, int bit)
            {
                var code = RequireProgram(fragment, 0);
                var body = Body(code);
                if (bit == 0)
                {
                    ShaderFields.Require(body.Length == 2 && body[0].Opcode == Mov && body[1].Opcode == Ret &&
                        Direct(body[0].Operands[0], Output, 0) && body[0].Operands[0].Components == 15 &&
                        body[0].Operands[1].Kind == Immediate32 && body[0].Operands[1].Literals.All(value => value == 0),
                        "Light-record clear must write zero");
                    return;
                }
                ShaderFields.Require(body.Select(i => i.Opcode).SequenceEqual(new[] { Add, RoundDown, Ftou, And, MovC, Ret }) &&
                    code.Inputs.Length == 1 && code.Inputs[0].SemanticIndex == 0 &&
                    code.Inputs[0].Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase) &&
                    (code.Inputs[0].Mask & 2) != 0 && code.Inputs[0].UsedMask == 2 &&
                    Direct(body[0].Operands[1], Input, code.Inputs[0].Register) &&
                    Lane(body[0].Operands[1], 1) &&
                    Literal(body[0].Operands[2], FloatOne) && Literal(body[3].Operands[2], (uint)bit) &&
                    body[4].Operands[0].Kind == OutputDepth && Literal(body[4].Operands[2], FloatOne) && Literal(body[4].Operands[3], 0),
                    "Light-record depth fragment has a different bit plane");
                for (int i = 1; i <= 4; i++)
                    ShaderFields.Require(TempRead(body[i].Operands[1], body[i - 1].Operands[0], 0), "Broken light-record bit-plane dataflow");
            }

            private static Instruction[] Body(DxbcOriginalPipelineFormat.Decoded stage)
                => stage.Shader.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)).ToArray();
            private static bool CompareOrtho(Instruction i, (uint Register, uint Row) ortho)
                => i.Operands.Length == 3 && i.Operands[0].Kind == Temp && i.Operands[0].Selection == 0 &&
                    i.Operands[0].Components == 1 && i.Operands[1].Kind == Cb && i.Operands[1].Indices.Length == 2 &&
                    i.Operands[1].Indices.All(x => x.Relative == null) && i.Operands[1].Indices[0].Immediate == ortho.Register &&
                    i.Operands[1].Indices[1].Immediate == ortho.Row && Lane(i.Operands[1], 3) && Literal(i.Operands[2], FloatOne);
            private static bool Literal(Operand value, uint word)
                => value.Kind == Immediate32 && value.Modifier == 0 && value.Literals.Length == 1 && value.Literals[0] == word;
            private static bool Lane(Operand value, int lane)
                => value.Modifier == 0 && (value.Selection == 2 && value.Components == lane ||
                    value.Selection == 1 && value.Components == lane * 0x55);
            private static bool UsesY(Operand source) => source.Modifier == 0 &&
                (source.Selection == 2 && source.Components == 1 || source.Selection == 1 && (source.Components & 12) == 4);
            private static bool TempRead(Operand value, Operand source, int lane)
                => source.Kind == Temp && source.Selection == 0 && (source.Components & 1 << lane) != 0 &&
                    SameRegister(value, source) && Lane(value, lane);
            private static bool SameRegister(Operand value, Operand other)
                => other.Indices.Length == 1 && other.Indices[0].Relative == null && Direct(value, other.Kind, other.Indices[0].Immediate);
            private static bool Direct(Operand value, int type, uint register)
                => value.Kind == type && value.Indices.Length == 1 && value.Indices[0].Relative == null && value.Indices[0].Immediate == register;
        }
    }
}
