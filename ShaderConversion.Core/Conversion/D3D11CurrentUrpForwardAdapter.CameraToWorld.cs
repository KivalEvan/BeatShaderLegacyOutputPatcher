using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // The linked SPI proof has already established the 4 * physical-eye index.
        // In the URP view bank InvV starts at row 24. CameraToWorld is InvV with
        // the third column negated, preserving translation and the other axes.
        internal static uint[] CameraForwardColumn(Instruction instruction, Operand op, uint[] words)
        {
            Require(op.Modifier == 0 && (words[0] & 0x80000000u) == 0
                && (instruction.Opcode == Dp3 || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add),
                "Unsupported camera forward-axis use");
            return Neg(words);
        }

        internal static byte[] RelocatePairedCameraToWorld(byte[] program, int slot)
        {
            const int original = 56, target = 24;
            var source = DxbcOriginalPipelineFormat.Parse(program, 0);
            var result = new List<Instruction>(source.Shader.Instructions.Length);
            int declarations = 0, reads = 0;
            foreach (var instruction in source.Shader.Instructions)
            {
                uint[][] changes = null;
                for (int i = 0; i < instruction.Operands.Length; i++)
                {
                    var op = instruction.Operands[i];
                    foreach (var index in op.Indices)
                        Require(index.Relative == null || !index.Relative.Walk().Any(o => o.Kind == Cb),
                            "Camera matrix used indirectly as an address");
                    if (op.Kind != Cb) continue;
                    Require(op.Indices.Length == 2 && op.Indices[0].Relative == null, "Indirect camera bank");
                    if (op.Indices[0].Immediate != slot) continue;
                    var row = op.Indices[1];
                    Require(row.WordOffset > op.Start && row.WordOffset < op.End, "Camera row needs a stored base");
                    uint[] words = (uint[])op.Words.Clone();
                    if (instruction.Opcode == DclCb)
                    {
                        Require(row.Relative == null && row.Immediate == original + 8, "Unexpected paired camera declaration");
                        words[row.WordOffset - op.Start] = target + 8;
                        ++declarations;
                    }
                    else
                    {
                        Require(!IsDeclaration(instruction.Opcode) && i >= DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)
                            && row.Relative != null && row.Immediate >= original && row.Immediate < original + 4,
                            "Camera read is outside the paired matrix");
                        words[row.WordOffset - op.Start] = row.Immediate - original + target;
                        if (row.Immediate == original + 2)
                        {
                            words = CameraForwardColumn(instruction, op, words);
                        }
                        ++reads;
                    }
                    changes ??= instruction.Operands.Select(o => o.Words).ToArray();
                    changes[i] = words;
                }
                result.Add(changes == null ? instruction : ReplaceOperands(instruction, changes));
            }
            Require(declarations == 1 && reads > 0, "Camera declaration or read missing");
            var code = EncodeShader(source.Shader.Version, result);
            var output = SerializeContainer(source.Sections.Select(s => s.Tag == "SHDR" || s.Tag == "SHEX"
                ? new Section(s.Tag, code) : s).ToArray());
            DxbcOriginalPipelineFormat.Parse(output, 0);
            return output;
        }
    }
}
