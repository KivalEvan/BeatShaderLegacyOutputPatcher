using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // The caller proves the source and target lane masks. Keep the original
        // declaration, stage signatures, addressing mode and arithmetic.
        internal static byte[] RelocateFourLightRows(byte[] program, int stage, int slot, int first, int target, int count)
        {
            var source = DxbcOriginalPipelineFormat.Parse(program, stage);
            var output = new List<Instruction>(source.Shader.Instructions.Length);
            int declarations = 0, reads = 0;

            foreach (var instruction in source.Shader.Instructions)
            {
                uint[] words = null;
                foreach (var root in instruction.Operands)
                foreach (var operand in root.Walk())
                {
                    if (operand.Kind != Cb) continue;
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null,
                        "Four-light input requires a direct buffer binding");
                    if (operand.Indices[0].Immediate != slot) continue;
                    var index = operand.Indices[1];
                    Require(root == operand && index.Relative == null, "Four-light input requires direct row reads");
                    int row = checked((int)index.Immediate);
                    if (instruction.Opcode == DclCb)
                    {
                        Require(target + count <= row, "Four-light rows exceed the original constant buffer declaration");
                        ++declarations;
                        continue;
                    }
                    Require(row < target || row >= target + count, "Four-light rows already have a consumer");
                    if (row < first || row >= first + count) continue;
                    words ??= (uint[])instruction.Words.Clone();
                    words[index.WordOffset] = (uint)(target + row - first);
                    reads |= 1 << (row - first);
                }
                output.Add(words == null ? instruction : DecodeInstruction(words));
            }

            Require(declarations == 1 && reads == (1 << count) - 1, "Shader does not read all eight legacy light rows");
            return SerializeContainer(source.Sections.Select(section => section.Tag is "SHDR" or "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray());
        }
    }
}
