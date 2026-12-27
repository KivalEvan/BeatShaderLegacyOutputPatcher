using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyForwardAddProofProgram
    {
        // Keep the existing proof's instruction domain; LD adds parsing, not a producer or arithmetic exemption.
        private static readonly HashSet<int> Opcodes = new HashSet<int>
        {
            0, 1, 2, 3, 6, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30,
            31, 32, 33, 34, 35, 36, 38, 39, 40, 41, 42, 43, 45, 47, 48, 49, 50, 51, 52, 54, 55, 56, 57,
            60, 62, 64, 65, 66, 67, 68, 69, 71, 72, 73, 74, 75, 76, 77, 78, 79, 85, 86, 87, 88, 89, 90,
            92, 93, 94, 95, 96, 97, 98, 99, 100, 101, 102, 103, 104, 105, 106
        };

        internal sealed class Decoded
        {
            internal readonly D.Instruction[] Instructions;
            internal readonly DxbcStructuredControlFlow Flow;
            private readonly Dictionary<int, Dictionary<uint, int>> blockWrites = new Dictionary<int, Dictionary<uint, int>>();

            internal Decoded(D.Shader shader)
            {
                Instructions = shader.Instructions;
                Flow = DxbcStructuredControlFlow.Create(shader);
            }

            internal bool ClobbersTemporary(int opener, int register, int mask)
            {
                if (!blockWrites.TryGetValue(opener, out var writes))
                {
                    writes = new Dictionary<uint, int>();
                    for (int at = opener + 1; at < Flow.Ends[opener]; at++)
                    {
                        var instruction = Instructions[at];
                        if (D.IsDeclaration(instruction.Opcode)) continue;
                        foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)))
                        {
                            if (!D.IsRegister(destination, D.Temp)) continue;
                            uint target = destination.Indices[0].Immediate;
                            writes.TryGetValue(target, out int previous);
                            writes[target] = previous | destination.Components;
                        }
                    }
                    blockWrites.Add(opener, writes);
                }
                return writes.TryGetValue((uint)register, out int written) && (written & mask) != 0;
            }
        }

        internal static Decoded Decode(byte[] code)
        {
            var shader = D.DecodeShader(code);
            foreach (var instruction in shader.Instructions)
            {
                if (!Opcodes.Contains(instruction.Opcode))
                    throw new NotSupportedException("Unqualified original ForwardAdd proof opcode " + instruction.Opcode);
                Require((instruction.Words[0] & 0x80000000u) == 0,
                    "Original ForwardAdd proof does not accept extended instruction prefixes");
                foreach (var operand in instruction.Operands) ValidateOperand(operand);
            }
            return new Decoded(shader);
        }

        private static void ValidateOperand(D.Operand operand)
        {
            if ((operand.Words[0] & 0x80000000u) != 0)
                Require(operand.Words[1] == 0x1u || operand.Words[1] == 0x41u
                    || operand.Words[1] == 0x81u || operand.Words[1] == 0xc1u,
                    "Original ForwardAdd proof does not accept unknown/chained operand extensions");
            foreach (var index in operand.Indices)
                if (index.Relative != null) ValidateOperand(index.Relative);
        }
    }
}
