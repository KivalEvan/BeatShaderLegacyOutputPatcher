using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Executable part of the cold texture-only Sprite proof. The owning ShaderLab, material and
    // SpriteRenderer contracts are separate requirements. This does not authorize a runtime swap.
    internal static class SpriteSampleProgramContract
    {
        private const int Sample = 69, DclResource = 88, DclSampler = 90, DclInputPs = 98;
        private const uint PlainInstruction = 0x80fff800u;
        private const int Mask = 0, Swizzle = 1, Xyxx = 4, Xyzw = 228;
        private const uint FloatType = 3;

        internal static bool TryMatch(byte[] vertex, byte[] fragment,
            uint objectSlot, uint objectRow, uint vpSlot, uint vpRow, uint textureSlot, uint samplerSlot,
            out string rejection)
        {
            try
            {
                Require(vertex != null && fragment != null && vertex.Length <= 8192 && fragment.Length <= 8192,
                    "Texture-only Sprite programs are absent or exceed the bounded proof size.");
                Require(objectSlot != vpSlot && objectRow <= 4092 && vpRow <= 4092,
                    "Texture-only Sprite transforms require separate, bounded declared matrix rows.");
                var vs = DxbcOriginalPipelineFormat.Parse(vertex, 1);
                var ps = DxbcOriginalPipelineFormat.Parse(fragment, 0);
                Require(vs.Sections.All(s => s.Tag != "SFI0") && ps.Sections.All(s => s.Tag != "SFI0"),
                    "The original selector-free Sprite must not depend on extra shader feature flags.");
                uint uvOutput = MatchVertex(vs, objectSlot, objectRow, vpSlot, vpRow);
                Require(uvOutput == MatchFragment(ps, textureSlot, samplerSlot), "Texture-only Sprite UV0 shader stages have different register linkage.");
                rejection = null;
                return true;
            }
            catch (UnsupportedProgramException e)
            {
                rejection = e.Message;
                return false;
            }
        }

        private static uint MatchVertex(DxbcOriginalPipelineFormat.Decoded d,
            uint objectSlot, uint objectRow, uint vpSlot, uint vpRow)
        {
            uint posIn = Semantic(d.Inputs, "POSITION", 0, 7, false), uvIn = Semantic(d.Inputs, "TEXCOORD", 0, 3, false);
            uint posOut = Semantic(d.Outputs, "SV_POSITION", Position, 15, true), uvOut = Semantic(d.Outputs, "TEXCOORD", 0, 3, true);
            Require(posIn != uvIn && posOut != uvOut && d.Outputs.Length == 2
                && d.Inputs.Where(s => s.Register != posIn && s.Register != uvIn).All(s => s.UsedMask == 0)
                && d.Inputs.Count(s => s.Register == posIn || s.Register == uvIn) == 2,
                "Vertex stage has an additional consumed channel or output.");
            var code = d.Shader.Instructions;
            var decl = code.Where(i => IsDeclaration(i.Opcode)).ToArray();
            Require(decl.Length == 7 && decl.All(Plain) &&
                decl.Count(i => MatrixDeclaration(i, objectSlot, objectRow)) == 1 &&
                decl.Count(i => MatrixDeclaration(i, vpSlot, vpRow)) == 1 &&
                HasDecl(decl, DclInput, Input, posIn, 7) && HasDecl(decl, DclInput, Input, uvIn, 3) &&
                HasDecl(decl, DclOutputSiv, Output, posOut, 15, Position) && HasDecl(decl, DclOutput, Output, uvOut, 3),
                "Vertex declarations disagree with unmodified POSITION0, UV0 and constant-buffer matrices.");
            var temps = decl.Where(i => i.Opcode == DclTemps && i.Suffix.Length == 1).ToArray();
            Require(temps.Length == 1, "Missing exact vertex temporary declaration.");
            var body = Body(code);
            Require(body.Select(i => i.Opcode).SequenceEqual(new[] { Mul, Mad, Mad, Add, Mul, Mad, Mad, Mad, Mov, Ret }) && body.All(Plain),
                "Vertex code is not the plain two-stage transform and UV copy.");
            var x = body.Select(i => i.Operands).ToArray();
            Require(IsRegister(x[0][0], Temp) && IsRegister(x[4][0], Temp), "Matrix accumulators are not direct temporaries.");
            uint world = x[0][0].Indices[0].Immediate, clip = x[4][0].Indices[0].Immediate;
            Require(world != clip && world < temps[0].Suffix[0] && clip < temps[0].Suffix[0]
                && Reg(x[0][0], Temp, world, Mask, 15) && Reg(x[0][1], Input, posIn, Swizzle, 85) && MatrixRow(x[0][2], objectSlot, objectRow+1)
                && Accumulate(x[1], Temp, world, objectSlot, objectRow, Input, posIn, 0, world)
                && Accumulate(x[2], Temp, world, objectSlot, objectRow+2, Input, posIn, 170, world)
                && Reg(x[3][0], Temp, world, Mask, 15) && Reg(x[3][1], Temp, world, Swizzle, Xyzw) && MatrixRow(x[3][2], objectSlot, objectRow+3)
                && Reg(x[4][0], Temp, clip, Mask, 15) && Reg(x[4][1], Temp, world, Swizzle, 85) && MatrixRow(x[4][2], vpSlot, vpRow+1)
                && Accumulate(x[5], Temp, clip, vpSlot, vpRow, Temp, world, 0, clip)
                && Accumulate(x[6], Temp, clip, vpSlot, vpRow+2, Temp, world, 170, clip)
                && Accumulate(x[7], Output, posOut, vpSlot, vpRow+3, Temp, world, 255, clip)
                && Reg(x[8][0], Output, uvOut, Mask, 3) && Reg(x[8][1], Input, uvIn, Swizzle, Xyxx),
                "Vertex operations do not exactly transform POSITION0 then pass UV0 unchanged.");
            return uvOut;
        }

        private static uint MatchFragment(DxbcOriginalPipelineFormat.Decoded d, uint textureSlot, uint samplerSlot)
        {
            uint uv = Semantic(d.Inputs, "TEXCOORD", 0, 3, false), target = Semantic(d.Outputs, "SV_Target", 0, 15, true);
            Require(d.Outputs.Length == 1 && d.Inputs.Count(s => s.Register == uv) == 1
                && d.Inputs.Where(s => s.Register != uv).All(s => s.UsedMask == 0),
                "Pixel stage consumes an extra input or writes an extra render target.");
            var code = d.Shader.Instructions;
            var decl = code.Where(i => IsDeclaration(i.Opcode)).ToArray();
            Require(decl.Length == 4 && HasDecl(decl, DclOutput, Output, target, 15)
                && decl.Count(i => i.Opcode == DclInputPs && Controls(i) == 0x1000 && Reg(i.Operands[0], Input, uv, Mask, 3)) == 1
                && decl.Count(i => i.Opcode == DclSampler && Plain(i) && Reg(i.Operands[0], Sampler, samplerSlot, Mask, 0)) == 1
                && decl.Count(i => i.Opcode == DclResource && Controls(i) == 0x1800 && i.Suffix.Length == 1 && i.Suffix[0] == 0x5555
                    && Reg(i.Operands[0], Resource, textureSlot, Mask, 0)) == 1,
                "Pixel declarations are not linear UV0 and one ordinary float Texture2D/default sampler.");
            var body = Body(code);
            Require(body.Length == 2 && body[0].Opcode == Sample && body[1].Opcode == Ret && body.All(Plain),
                "Pixel result is not one direct sample and return.");
            var x = body[0].Operands;
            Require(Reg(x[0], Output, target, Mask, 15) && Reg(x[1], Input, uv, Swizzle, Xyxx)
                && Reg(x[2], Resource, textureSlot, Swizzle, Xyzw) && Reg(x[3], Sampler, samplerSlot, Mask, 0),
                "Pixel sampling has additional swizzle, texture or sampler behavior.");
            return uv;
        }

        private static uint Semantic(SignatureElement[] signature, string name, uint systemValue, int mask, bool output)
        {
            var values = signature.Where(s => s.SemanticIndex == 0 && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(values.Length == 1 && values[0].SystemValue == systemValue && values[0].ComponentType == FloatType
                && (output ? values[0].Mask == mask && (values[0].UsedMask & mask) == 0
                    : (values[0].Mask & mask) == mask && values[0].UsedMask == mask),
                "Texture-only Sprite semantic differs: " + name);
            return values[0].Register;
        }

        private static bool Accumulate(Operand[] x, int kind, uint dest, uint cb, uint row, int sourceKind, uint source, int swizzle, uint accumulator)
            => Reg(x[0], kind, dest, Mask, 15) && MatrixRow(x[1], cb, row)
                && Reg(x[2], sourceKind, source, Swizzle, swizzle) && Reg(x[3], Temp, accumulator, Swizzle, Xyzw);
        private static bool Reg(Operand x, int kind, uint register, int selection, int components)
            => IsRegister(x, kind, register) && x.Modifier == 0 && x.Selection == selection && x.Components == components;
        private static bool MatrixRow(Operand x, uint slot, uint row)
            => x.Kind == Cb && x.Indices.Length == 2 && x.Indices[0].Relative == null && x.Indices[1].Relative == null
                && x.Indices[0].Immediate == slot && x.Indices[1].Immediate == row && x.Modifier == 0 && x.Selection == Swizzle && x.Components == Xyzw;
        private static bool MatrixDeclaration(Instruction i, uint slot, uint row)
            => i.Opcode == DclCb && i.Operands[0].Indices.Length == 2 && i.Operands[0].Indices[1].Immediate >= row + 4
                && MatrixRow(i.Operands[0], slot, i.Operands[0].Indices[1].Immediate);
        private static bool HasDecl(Instruction[] decl, int opcode, int kind, uint register, int mask, uint? systemValue = null)
            => decl.Count(i => i.Opcode == opcode && Plain(i) && Reg(i.Operands[0], kind, register, Mask, mask)
                && (systemValue.HasValue ? i.Suffix.Length == 1 && i.Suffix[0] == systemValue : i.Suffix.Length == 0)) == 1;
        private static uint Controls(Instruction i) => i.Words[0] & PlainInstruction;
        private static bool Plain(Instruction i) => Controls(i) == 0;
        private static Instruction[] Body(Instruction[] instructions) => instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
    }
}
