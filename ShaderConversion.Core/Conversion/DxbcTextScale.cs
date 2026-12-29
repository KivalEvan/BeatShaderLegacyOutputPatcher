using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Current TMP puts a constant signed scale in UV0.w. UV1.y now varies across
    // the quad. The full SDF variant can also read an unpacked UV1.xy pair.
    internal static class DxbcTextScale
    {
        private const int Ge = 29, Absolute = 2;
        private const byte Xy = 3, Y = 2, Xyw = 11, Xyzw = 15;

        internal static byte[] Retarget(byte[] original, int slot, int byteOffset, bool mapping)
        {
            var source = DxbcOriginalPipelineFormat.Parse(original, 1);
            var inputs = source.Inputs;
            int atlas = TextureCoordinate(0, Xy), scale = TextureCoordinate(1, Y);
            bool packed = inputs[scale].UsedMask == Xy;
            uint uv = inputs[atlas].Register, legacy = inputs[scale].Register;
            Require(uv != legacy && byteOffset >= 0 && byteOffset % 4 == 0, "Invalid text scale layout");

            var output = new List<Instruction>(source.Shader.Instructions.Length);
            int atlasDecl = 0, scaleDecl = 0, compare = 0, product = 0;
            int unpacked = 0;
            var ops = source.Shader.Instructions;
            for (int k = 0; k < ops.Length; ++k)
            {
                var instruction = ops[k];
                if (packed && instruction.Opcode == Mul && instruction.Operands.Length == 3 &&
                    IsRegister(instruction.Operands[1], Input, legacy) && ScalarX(instruction.Operands[1]))
                {
                    output.Add(UnpackMapping(ops, k, legacy));
                    ++unpacked;
                    k += 3;
                    continue;
                }
                bool drop = false;
                uint[] words = null;
                var args = instruction.Operands;
                for (int i = 0; i < args.Length; ++i)
                {
                    var operand = args[i];
                    if (operand.Kind != Input) continue;
                    Require(IsRegister(operand, Input), "Indirect text input");
                    uint register = operand.Indices[0].Immediate;
                    if (register != uv && register != legacy) continue;
                    if (instruction.Opcode == DclInput)
                    {
                        Require(operand.Selection == 0 && operand.Modifier == 0 &&
                            operand.Components == (register == uv || packed ? Xy : Y), "Unexpected text input declaration");
                        if (register == legacy) { ++scaleDecl; drop = !packed; continue; }
                        ++atlasDecl;
                        words = (uint[])instruction.Words.Clone();
                        words[operand.Start] |= 8u << 4;
                        continue;
                    }
                    if (register == uv)
                    {
                        // For this layout every selector in an atlas swizzle must stay within xy.
                        Require(operand.Selection == 1 && (operand.Components & 0xaa) == 0 ||
                            operand.Selection == 2 && operand.Components < 2, "Other UV0 components already consumed");
                        continue;
                    }
                    Require(operand.Selection == 2 && operand.Components == 1 && args.Length == 3 && i != 0,
                        "Unexpected legacy scale read");
                    var other = args[3 - i];
                    if (instruction.Opcode == Ge && i == 2 && operand.Modifier == 0 &&
                        other.Kind == Immediate32 && other.Literals.Length == 1 && other.Literals[0] == 0)
                        ++compare;
                    else if (instruction.Opcode == Mul && operand.Modifier == Absolute &&
                        other.Kind == Cb && other.Modifier == 0 && other.Selection == 2 &&
                        other.Indices.Length == 2 && other.Indices[0].Relative == null && other.Indices[1].Relative == null &&
                        other.Indices[0].Immediate == slot && other.Indices[1].Immediate == byteOffset / 16 &&
                        other.Components == byteOffset % 16 / 4)
                        ++product;
                    else throw new UnsupportedProgramException("Unexpected signed text scale arithmetic");
                    words = (uint[])instruction.Words.Clone();
                    words[operand.Indices[0].WordOffset] = uv;
                    words[operand.Start] |= 2u << 4; // scalar selector y -> w, including the absolute modifier
                }
                if (!drop) output.Add(words == null ? instruction : DecodeInstruction(words));
            }
            Require(unpacked == (packed ? 1 : 0) && atlasDecl == 1 && scaleDecl == 1 && compare == 1 && product == 1,
                "Incomplete or ambiguous signed text scale");
            var sections = source.Sections;
            for (int i = 0; i < sections.Length; ++i)
            {
                var section = sections[i];
                if (section.Tag == "ISGN")
                {
                    var data = (byte[])section.Data.Clone();
                    SetInputMasks(data, atlas, Xyzw, Xyw);
                    SetInputMasks(data, scale, Xy, packed ? Xy : (byte)0);
                    sections[i] = new Section(section.Tag, data);
                }
                if (section.Tag is "SHDR" or "SHEX")
                    sections[i] = new Section(section.Tag, EncodeShader(source.Shader.Version, output));
            }
            var result = SerializeContainer(sections);
            DxbcOriginalPipelineFormat.BorrowForValidation(result, 1);
            return result;

            int TextureCoordinate(uint index, int used)
            {
                int pos = -1;
                for (int i = 0; i < inputs.Length; ++i)
                    if (inputs[i].SemanticIndex == index && inputs[i].Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase))
                    {
                        Require(pos < 0, "Ambiguous text coordinate");
                        pos = i;
                    }
                Require(pos >= 0, "Missing text coordinate");
                var item = inputs[pos];
                Require(item.SystemValue == 0 && item.ComponentType == 3 && item.Mask == Xy &&
                    (item.UsedMask == used || mapping && index == 1 && item.UsedMask == Xy),
                    "Unsupported text coordinate layout");
                for (int i = 0; i < inputs.Length; ++i)
                    Require(i == pos || inputs[i].Register != item.Register, "Shared text input register");
                return pos;
            }
        }

        // Legacy TMP encodes two coordinates in UV1.x. Current TMP supplies
        // the two coordinates directly. Keep both following texture transforms.
        private static Instruction UnpackMapping(Instruction[] ops, int start, uint legacy)
        {
            const int RoundNi = 65, Div = 14;
            const uint InverseStride = 0x39800000, Stride = 0x45800000, InverseScale = 0x3b000000;
            var scaled = At(0, Mul, 3);
            var floor = At(1, RoundNi, 2);
            var remainder = At(2, Mad, 4);
            var pair = At(3, Mul, 3);
            Require(IsScalar(scaled[1], Input, legacy, 0) && ScalarConstant(scaled[2], InverseStride) &&
                Reads(floor[1], scaled[0], 0) && Reads(remainder[1], floor[0], 1) &&
                ScalarConstant(remainder[2], Stride) && IsScalar(remainder[3], Input, legacy, 0),
                "Unexpected text mapping arithmetic");
            var src = pair[1];
            int mask = pair[0].Components;
            Require(IsRegister(src, Temp, Id(floor[0])) && Id(floor[0]) == Id(remainder[0]) &&
                floor[0].Components != remainder[0].Components && src.Selection == 1 && src.Modifier == 0 && src.Words.Length == 2 &&
                pair[2].Kind == Immediate32 && pair[2].Modifier == 0 && pair[2].Literals.Length == 4,
                "Unexpected text mapping pair");
            int swizzle = 0, seen = 0;
            for (int j = 0; j < 4; ++j)
            {
                if ((mask & (1 << j)) == 0) continue;
                int lane = (src.Components >> (j * 2)) & 3;
                int mapped = (1 << lane) == floor[0].Components ? 0 : 1;
                Require((mapped == 0 || (1 << lane) == remainder[0].Components) &&
                    pair[2].Literals[j] == InverseScale, "Unexpected text mapping normalization");
                seen |= 1 << mapped;
                swizzle |= mapped << (2 * j);
            }
            Require(seen == 3, "Missing text mapping component");
            CheckDead(scaled[0]);
            CheckDead(floor[0]);
            CheckDead(remainder[0]);
            // Build a vector source with the original destination lanes (including sparse writes).
            var uv = Register(Input, legacy, false);
            uv[0] = (uv[0] & ~0xcu) | 4u | (uint)swizzle << 4;
            return NewInstruction(Mov, new[] { pair[0].Words, uv });

            Operand[] At(int relative, int op, int argc)
            {
                int index = start + relative;
                Require(index < ops.Length && ops[index].Opcode == op && (ops[index].Words[0] & 0x80fff800) == 0 &&
                    ops[index].Operands.Length == argc, "Incomplete text mapping decode");
                var args = ops[index].Operands;
                int mask = args[0].Components;
                Require(IsRegister(args[0], Temp) && args[0].Modifier == 0 && args[0].Selection == 0 &&
                    mask != 0 && (relative == 3 || (mask & (mask - 1)) == 0), "Invalid mapping destination");
                return args;
            }

            // Removing the decode must not remove any value used outside this sequence.
            void CheckDead(Operand target)
            {
                int live = target.Components;
                uint reg = Id(target);
                if (Id(pair[0]) == reg) live &= ~mask;
                for (int k = start + 4; live != 0 && k < ops.Length; ++k)
                {
                    var op = ops[k];
                    if (op.Opcode == Ret && k == ops.Length - 1) break;
                    Require(op.Opcode is Add or Mul or Mad or Mov or Div, "Unknown text mapping consumer");
                    var dest = op.Operands[0];
                    for (int i = 1; i < op.Operands.Length; ++i)
                    {
                        var a = op.Operands[i];
                        foreach (var index in a.Indices)
                            if (index.Relative != null)
                                Require(!IsRegister(index.Relative, Temp, reg) ||
                                    (live & (1 << index.Relative.Components)) == 0, "Mapping temporary used for indexing");
                        if (!IsRegister(a, Temp, reg)) continue;
                        Require(a.Selection is 1 or 2, "Unknown mapping swizzle");
                        for (int j = 0; j < 4; ++j)
                            if ((dest.Components & (1 << j)) != 0)
                                Require((live & (1 << (a.Selection == 2 ? a.Components : (a.Components >> (2 * j)) & 3))) == 0,
                                    "Text mapping temporary escaped");
                    }
                    if (IsRegister(dest, Temp, reg)) live &= ~dest.Components;
                }
            }

            static uint Id(Operand a) => a.Indices[0].Immediate;
            static bool IsScalar(Operand a, int kind, uint reg, int lane) =>
                IsRegister(a, kind, reg) && a.Selection == 2 && a.Components == lane && a.Modifier == 0;
            static bool Reads(Operand a, Operand dest, int modifier) =>
                IsRegister(a, Temp, Id(dest)) && a.Selection == 2 && (1 << a.Components) == dest.Components && a.Modifier == modifier;
            static bool ScalarConstant(Operand a, uint value) =>
                a.Kind == Immediate32 && a.Modifier == 0 && a.Literals.Length == 1 && a.Literals[0] == value;
        }
    }
}
