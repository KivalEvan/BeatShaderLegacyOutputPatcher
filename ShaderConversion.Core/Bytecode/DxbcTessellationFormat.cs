using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Closed SM5 Hull/Domain decoder. The ordinary stage decoder remains unchanged.
    internal static class DxbcTessellationFormat
    {
        internal const int ControlPoint = 25, PatchConstant = 27, DomainPoint = 28, ForkId = 23;
        private static Operand DecodeOperand(WordView words, int start, bool allowRelativeControlPoint, int depth = 0)
        {
            RequireLimit(depth < 8, "Truncated/deeply nested operand");
            RequireValid(start < words.Length, "Truncated/deeply nested operand");
            var token = words[start];
            var components = (int)(token & 3);
            var selection = (int)((token >> 2) & 3);
            var kind = (int)((token >> 12) & 0xff);
            var dimensions = (int)((token >> 20) & 3);
            Require(kind == Temp || kind == Input || kind == Output || kind == IndexableTemp || kind == Immediate32 || kind == Cb
                || kind == Sampler || kind == Resource || kind == PrimitiveId || kind == OutputDepth || kind == Null || kind == ControlPoint || kind == PatchConstant || kind == DomainPoint || kind == ForkId, "Unsupported operand type " + kind);
            // oDepth is a scalar, unindexed special output, never a numbered o# register.
            if (kind == OutputDepth) RequireValid(token == 0xc001u, "Invalid scalar depth-output operand encoding");
            Require(components <= 2 && (components != 0 || kind == Sampler || kind == Resource || kind == PrimitiveId || kind == Null || kind == ForkId), "Unsupported operand component count");
            Require(kind != Temp && kind != Input && kind != Output && kind != IndexableTemp && kind != Cb || components == 2, "Register operands must use four-component encoding");
            if (kind == Immediate32) Require((token & 0xffc) == 0, "Reserved immediate-literal selection bits are set");
            else if (components <= 1) Require((token & 0xffc) == 0, "Reserved scalar operand bits are set");
            else
            {
                RequireValid(selection == 0 || selection == 1 || selection == 2, "Invalid operand component selection");
                if (selection == 0) RequireValid((token & 0xf00) == 0 && (token & 0xf0) != 0, "Invalid operand component mask");
                if (selection == 2) Require((token & 0xfc0) == 0, "Reserved select-one bits are set");
            }
            var expectedDimensions = kind == Immediate32 || kind == PrimitiveId || kind == OutputDepth || kind == Null || kind == DomainPoint || kind == ForkId ? 0 : kind == Cb || kind == IndexableTemp || kind == ControlPoint ? 2 : 1;
            if (kind == IndexableTemp) RequireValid(dimensions == 2, "Indexable temporary operands require bank and element indices");
            Require(dimensions == expectedDimensions || kind == Input && dimensions == 2, "Unsupported operand dimensions");
            Require(((token & 0x7fffffff) >> (22 + dimensions * 3)) == 0, "Reserved operand indexing bits are set");
            var cursor = start + 1;
            var modifier = 0;
            if ((token & 0x80000000) != 0)
            {
                RequireValid(cursor < words.Length, "Truncated extended operand");
                Require((kind == Temp || kind == Input || kind == Output || kind == Cb || kind == ControlPoint || kind == PatchConstant)
                    && (words[cursor] == 0x1 || words[cursor] == 0x41 || words[cursor] == 0x81 || words[cursor] == 0xc1), "Unsupported operand extension");
                modifier = (int)(words[cursor] >> 6) & 3;
                cursor++;
            }
            var indices = dimensions == 0 ? Array.Empty<OperandIndex>() : new OperandIndex[dimensions];
            for (var dimension = 0; dimension < dimensions; dimension++)
            {
                var representation = (token >> (22 + dimension * 3)) & 7;
                Require(representation == 0 || representation == 2 || representation == 3, "Unsupported operand index representation");
                RequireValid(cursor < words.Length, "Truncated operand index");
                var index = new OperandIndex { WordOffset = cursor, Immediate = representation == 2 ? 0 : words[cursor++] };
                if (representation == 2 || representation == 3)
                {
                    var relativeControlPointIndex = allowRelativeControlPoint && kind == ControlPoint && dimension == 0;
                    Require((kind == Cb || kind == IndexableTemp) && dimension == 1
                        || kind == Input && dimensions == 2 && dimension == 0
                        || kind == Output && dimension == 0 || relativeControlPointIndex,
                        "Unsupported relative index dimension");
                    index.Relative = DecodeOperand(words, cursor, allowRelativeControlPoint, depth + 1);
                    Require(IsRegister(index.Relative, Temp) && index.Relative.Selection == 2 && index.Relative.Modifier == 0,
                        "Relative index must be a scalar temporary");
                    cursor = index.Relative.End;
                }
                indices[dimension] = index;
            }
            var literalCount = kind == Immediate32 ? components == 1 ? 1 : 4 : 0;
            RequireValid(literalCount <= words.Length - cursor, "Truncated immediate operand");
            var literals = words.Slice(cursor, literalCount);
            cursor += literalCount;
            return new Operand
            {
                Words = words.Slice(start, cursor - start), Start = start, End = cursor, Kind = kind,
                Selection = selection, Components = (int)((token >> 4) & 0xff), Indices = indices,
                Literals = literals, Modifier = modifier
            };
        }

        internal static bool IsDeclaration(int opcode)
        {
            return opcode == 88 || opcode == DclCb || opcode == 90 || opcode == 91 || opcode >= 95 && opcode <= 106 || opcode >= 147 && opcode <= 151 || opcode == 153;
        }

        internal static Instruction DecodeInstruction(uint[] words, int offset = 0)
            => DecodeInstruction(new WordView((uint[])words.Clone()), offset, false);

        internal static Instruction DecodeInstructionForOriginalPipeline(uint[] words, int offset = 0)
            => DecodeInstruction(new WordView((uint[])words.Clone()), offset, true);

        internal static Instruction DecodeInstructionForOriginalPipeline(WordView words, int offset = 0)
            => DecodeInstruction(words, offset, true);

        private static Instruction DecodeInstruction(WordView words, int offset, bool allowRelativeControlPoint)
        {
            RequireValid(words.Length > 0, "Empty instruction");
            var token = words[0];
            var opcode = (int)(token & 0x7ff);
            if (allowRelativeControlPoint && opcode == 114)
            {
                RequireValid(token == (1u << 24 | 114u), "Invalid hull control-point phase marker");
                return new Instruction { Words = words, Offset = offset, Opcode = opcode,
                    Operands = Array.Empty<Operand>(), Suffix = default };
            }
            int arity;
            switch (opcode)
            {
                case Add: case And: case 14: case 15: case Dp3: case 17: case 24: case 29: case 30: case 33:
                case Ieq: case Ilt: case Imax: case Ine: case Xor: case Ishl: case Ishr: case 45: case 49: case 51: case 52: case Mul: case 57: case 60: case ResInfo: case 77: case 79: case Uge: case 85: arity = 3; break;
                case Imad: case Imul: case Mad: case 55: case 69: case Udiv: case DxbcStructuredParticleFormat.Ubfe: case DxbcStructuredParticleFormat.LoadStructured: arity = 4; break;
                case 71: case 72: case SampleB: arity = 5; break;
                case SampleD: arity = 6; break;
                case DerivRtx: case DerivRty: case Ftoi: case Ineg: case Not: case 25: case 26: case 28: case 43: case 47: case Mov: case 64: case 65: case 66: case RoundZ: case Rsq: case 75: case 86: case DxbcStructuredParticleFormat.Rcp: arity = 2; break;
                case Case: case Switch: case 3: case 13: case 31: case 88: case DclCb: case 90: case DclInput: case DclInputSgv: case 97:
                case 91: case 98: case 99: case 100: case DclOutput: case 102: case DclOutputSiv: case DxbcStructuredParticleFormat.DclStructured: arity = 1; break;
                case Default: case EndSwitch: case Break: case Cut: case 18: case 19: case 21: case 22: case 48: case Ret: case 92: case 93: case 94: case DclTemps: case DclIndexableTemp: case 106: case 113: case 115: case 116: case 147: case 148: case 149: case 150: case 151: case 153: arity = 0; break;
                default: throw new UnsupportedProgramException("Unsupported opcode " + opcode + " at token " + offset);
            }
            RequireValid(((token >> 24) & 0x7f) == words.Length, "Invalid instruction length");
            if (DxbcStructuredControlFlow.IsSwitchToken(opcode))
                RequireValid((token & 0x00fff800) == 0, "Reserved SWITCH instruction controls are set");
            var allowedControls = opcode == DclCb || opcode == 90 || opcode == 106 ? 0x800u
                : opcode == 147 || opcode == 148 || opcode == 149 || opcode == 150 || opcode == 151 ? 0xf800u : opcode == 88 || opcode == 92 || opcode == 93 ? 0xf800u
                : opcode == 98 || opcode == 99 || opcode == 100 ? 0x7800u
                : opcode == 3 || opcode == 13 || opcode == 31 ? 0x40000u
                : opcode == ResInfo ? 0x1800u
                : opcode == Add || opcode == DerivRtx || opcode == DerivRty || opcode == 14 || opcode == 15 || opcode == Dp3 || opcode == 17 || opcode == 25 || opcode == 26
                    || opcode == 43 || opcode == 47 || opcode == Mad || opcode == 51 || opcode == 52 || opcode == Mov || opcode == 55
                    || opcode == Mul || opcode == 64 || opcode == 65 || opcode == 66 || opcode == RoundZ || opcode == Rsq || opcode == 75 || opcode == 86 ? 0x2000u : 0;
            Require((token & 0x00fff800 & ~allowedControls) == 0, "Unsupported instruction controls");
            var cursor = opcode == DxbcStructuredParticleFormat.LoadStructured ? DxbcStructuredParticleFormat.OperandStart(words) : DxbcSampleExtensions.OperandStart(words, opcode);
            var operands = arity == 0 ? Array.Empty<Operand>() : new Operand[arity];
            for (var i = 0; i < arity; i++)
            {
                operands[i] = DecodeOperand(words, cursor, allowRelativeControlPoint);
                cursor = operands[i].End;
            }
            var suffixCount = opcode == 88 || opcode == DclInputSgv || opcode == 97 || opcode == 99 || opcode == 100
                || opcode == 102 || opcode == DclOutputSiv || opcode == 94 || opcode == 91 || opcode == 153 || opcode == DclTemps || opcode == DxbcStructuredParticleFormat.DclStructured ? 1 : opcode == DclIndexableTemp ? 3 : 0;
            RequireValid(words.Length - cursor == suffixCount, "Instruction operand/suffix mismatch");
            if (opcode == ResInfo)
            {
                // Preserve the original query representation without deriving a resource extent.
                Require((token & 0x1800u) != 0x1800u, "Unsupported RESINFO return representation");
                var destination = operands[0]; var mip = operands[1]; var resource = operands[2];
                Require((IsRegister(destination, Temp) || IsRegister(destination, Output))
                    && destination.Selection == 0 && destination.Modifier == 0, "RESINFO requires a direct masked destination");
                Require(mip.Modifier == 0 && (mip.Kind == Immediate32 ? mip.Literals.Length == 1
                    : (mip.Kind == Temp || mip.Kind == Input || mip.Kind == Cb) && mip.Selection == 2),
                    "RESINFO requires an unmodified scalar mip source");
                Require(IsRegister(resource, Resource) && resource.Modifier == 0 && resource.Selection == 1,
                    "RESINFO requires a direct texture resource and result swizzle");
            }
            DxbcDepthOutput.ValidateOperands(opcode, operands);
            return new Instruction { Words = words, Offset = offset, Opcode = opcode, Operands = operands, Suffix = words.Slice(cursor, suffixCount) };
        }

        internal static Shader Decode(byte[] data) => Decode(data, false);

        internal static Shader DecodeForOriginalPipeline(byte[] data) => Decode(data, true);

        private static Shader Decode(byte[] data, bool allowRelativeControlPoint)
        {
            ConversionMeasurements.Add("dxbc.tessellation.decode.attempts");
            ConversionMeasurements.Add("dxbc.tessellation.decode.input-bytes", data?.LongLength ?? 0);

            RequireValid(data.Length >= 8 && data.Length % 4 == 0, "Invalid tessellation token extent");
            var words = new uint[data.Length / 4];
            for (var i = 0; i < words.Length; i++) words[i] = ReadUInt32(data, i * 4);
            RequireValid(words[1] == words.Length, "Invalid tessellation token count");
            Require(words[0] == 0x30050u || words[0] == 0x40050u, "Original tessellation requires SM5 Hull/Domain stages");
            var instructions = new List<Instruction>();
            var stream = new WordView(words);
            for (int cursor = 2; cursor < words.Length;)
            {
                int length = (int)(words[cursor] >> 24 & 127);
                RequireValid(length > 0 && length <= words.Length - cursor, "Truncated tessellation instruction");
                var opcode = (int)(words[cursor] & 0x7ff);
                if (allowRelativeControlPoint && opcode >= 113 && opcode <= 116)
                    Require(words[0] >> 16 == 3, "Hull phase markers require a hull shader");
                var instruction = DecodeInstruction(stream.Slice(cursor, length), cursor, allowRelativeControlPoint);
                Require(instruction.Opcode != DerivRtx && instruction.Opcode != DerivRty && instruction.Opcode != 69
                    && instruction.Opcode != 71 && instruction.Opcode != SampleB && instruction.Opcode != SampleD,
                    "Original tessellation rejects implicit derivatives and pixel sampling forms");
                DxbcSampleExtensions.RequireModel(words[0], instruction);
                instructions.Add(instruction); cursor += length;
            }
            ValidateResourceInfo(instructions);
            return new Shader { Version = words[0], Instructions = instructions.ToArray() };
        }

        internal static byte[] Encode(uint version, IEnumerable<Instruction> instructions)
        {
            var words = new List<uint> { version, 0 };
            foreach (var instruction in instructions) { DecodeInstruction(instruction.Words, 0, false); instruction.Words.AppendTo(words); }
            words[1] = (uint)words.Count;
            var data = new byte[words.Count * 4];
            for (int i = 0; i < words.Count; i++) WriteUInt32(data, i * 4, words[i]);
            Decode(data); return data;
        }

        internal static Instruction Create(int opcode, IEnumerable<uint[]> operands, uint[] suffix = null, uint controls = 0)
        {
            var words = new List<uint> { (uint)opcode | controls };
            foreach (var operand in operands) words.AddRange(operand);
            if (suffix != null) words.AddRange(suffix);
            words[0] |= (uint)words.Count << 24; return DecodeInstruction(new WordView(words.ToArray()), 0, false);
        }
        internal static Instruction Create(int opcode, WordView[] operands, WordView suffix = default, uint controls = 0)
        {
            var words = new List<uint> { (uint)opcode | controls };
            foreach (var operand in operands) operand.AppendTo(words);
            suffix.AppendTo(words);
            words[0] |= (uint)words.Count << 24;
            return DecodeInstruction(new WordView(words.ToArray()), 0, false);
        }

    }
}
