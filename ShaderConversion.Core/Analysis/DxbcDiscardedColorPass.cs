using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // A bounded instruction proof. Storage/pass state and variant coverage are the caller's authority.
    internal static class DxbcDiscardedColorPass
    {
        private const int Discard = 13, Dp2 = 15, Dp4 = 17;
        private const uint TestNonZero = 0x40000;

        internal static bool IsUnconditionalDiscard(byte[] bytes)
        {
            if (!D3D11ProgramValidator.Validate(bytes).Success) return false;
            var sections = ParseContainer(bytes);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            if (shader.Version >> 16 != 0) return false;
            var output = sections.SingleOrDefault(section => section.Tag == "OSGN");
            if (output == null) return false;
            var outputs = DecodeSignature(output.Data);
            if (outputs.Any(output => !output.Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase))) return false;
            var instructions = shader.Instructions;
            int first = Array.FindIndex(instructions, instruction => !IsOrdinaryDeclaration(instruction.Opcode));
            if (first < 0 || first + 1 == instructions.Length) return false;
            var discard = instructions[first];
            if (discard.Opcode != Discard || discard.Operands.Length != 1) return false;
            var condition = discard.Operands[0];
            if (condition.Kind != Immediate32 || condition.Modifier != 0 || condition.Indices.Length != 0 || condition.Literals.Length != 1
                || ((discard.Words[0] & TestNonZero) != 0) != (condition.Literals[0] != 0)) return false;

            for (int index = first + 1; index < instructions.Length - 1; index++)
            {
                var write = instructions[index];
                if (write.Opcode != Mov || write.Operands.Length != 2) return false;
                var target = write.Operands[0]; var immediate = write.Operands[1];
                if (target.Kind != Output || target.Selection != 0 || target.Modifier != 0
                    || target.Indices.Length != 1 || target.Indices[0].Relative != null
                    || !outputs.Any(output => output.Register == target.Indices[0].Immediate)
                    || immediate.Kind != Immediate32 || immediate.Modifier != 0) return false;
            }
            return instructions[instructions.Length - 1].Opcode == Ret;
        }

        internal static bool HasReadOnlyTransformVertex(byte[] bytes)
        {
            if (!D3D11ProgramValidator.Validate(bytes).Success) return false;
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(bytes)).Data);
            if (shader.Version >> 16 != 1 || shader.Instructions.LastOrDefault()?.Opcode != Ret) return false;
            // This profile has no resource accesses, memory writes, special execution flags
            // or effectful control flow. It covers ordinary object-to-clip transforms.
            for (int index = 0; index < shader.Instructions.Length - 1; index++)
            {
                int opcode = shader.Instructions[index].Opcode;
                if (opcode == DclCb || opcode >= DclInput && opcode <= DclOutputSiv
                    || opcode == DclTemps || opcode == Add || opcode == Dp3 || opcode == Dp4
                    || opcode == Dp2 || opcode == Mad || opcode == Mov || opcode == Mul
                    || opcode == Rsq || opcode == And || opcode == Ishl || opcode == Ishr) continue;
                return false;
            }
            return true;
        }

        private static bool IsOrdinaryDeclaration(int opcode)
            => opcode == 88 || opcode == DclCb || opcode == 90 || opcode >= DclInput && opcode <= DclIndexableTemp;
    }
}
