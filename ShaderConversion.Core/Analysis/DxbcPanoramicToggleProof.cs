using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static class DxbcPanoramicToggleProof
    {
        internal static ProgramValidationResult Validate(byte[] program, int slot)
        {
            try
            {
                var sections = ParseContainer(program);
                ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(shader.Version == 0x10040u, "Panoramic toggle requires the original SM4 vertex stage");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == slot).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices[1].Immediate == 7
                    && (declarations[0].Words[0] & 0x800u) == 0, "Panoramic toggle requires its original direct seven-row group");
                int conditions = 0;
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == Cb && o.Indices[0].Immediate == slot))
                {
                    Require(operand.Indices.Length == 2 && operand.Indices.All(i => i.Relative == null),
                        "Panoramic toggle requires direct original group reads");
                    if (operand.Indices[1].Immediate != 5) continue;
                    bool mentionsZ = operand.Selection == 2 ? operand.Components == 2
                        : operand.Selection == 1 ? Enumerable.Range(0, 4).Any(i => ((operand.Components >> (2 * i)) & 3) == 2)
                        : (operand.Components & 4) != 0;
                    if (!mentionsZ) continue;
                    Require(instruction.Opcode == 55 && (instruction.Words[0] & 0x2000u) == 0
                        && instruction.Operands.Length == 4 && ReferenceEquals(operand, instruction.Operands[1])
                        && operand.Selection == 2 && operand.Components == 2 && operand.Modifier == 0,
                        "Panoramic Bool32 requires only the original direct scalar-z MOVC condition");
                    conditions++;
                }
                Require(conditions == 1, "Panoramic toggle needs one genuine original Bool32 condition");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            {
                return new ProgramValidationResult(error.Kind, new[] { error.Message });
            }
        }
    }
}
