using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static class D3D11CurrentUrpStereoAdapter
    {
        // Original source-control replay proves the eye/relative range. The metadata
        // owner supplies a complete identity-of-semantic row map, never a guessed matrix.
        internal static byte[] Relocate(byte[] bytes, int stage, int slot, IReadOnlyDictionary<int, int> rows)
        {
            const int currentRowCount = 66;
            const int rowIndexShift = 25;
            const uint rowIndexMask = 7u << rowIndexShift;
            var source = DxbcOriginalPipelineFormat.Parse(bytes, stage);
            var output = new List<Instruction>(source.Shader.Instructions.Length);
            Require(rows.Count != 0 && rows.Values.All(row => row >= 0 && row < currentRowCount) && rows.Values.Distinct().Count() == rows.Count,
                "Current native stereo row map is empty, aliased or outside the 1056-byte bank");
            int declarations = 0;
            foreach (var instruction in source.Shader.Instructions)
            {
                WordView[] operands = null;
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    if (operand.Kind != Cb) continue;
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null, "Current native stereo excludes indirect bank selection");
                    if (operand.Indices[0].Immediate != slot) continue;
                    var index = operand.Indices[1];
                    int row = checked((int)index.Immediate);
                    int target;
                    if (instruction.Opcode == DclCb)
                    {
                        Require(index.Relative == null, "Current native stereo requires an immediate declaration size");
                        declarations++;
                        target = currentRowCount;
                    }
                    else
                    {
                        Require(rows.TryGetValue(row, out target), "A consumed original stereo row has no identical current native field");
                        // Keep the authenticated eye index and the stride to the other eye.
                        if (index.Relative != null)
                        {
                            int delta = target - row;
                            Require(rows.TryGetValue(row + 1, out int adjacent) && adjacent == target + 1
                                || rows.TryGetValue(row + 4, out int otherEye) && otherEye == target + 4,
                                "Paired native stereo relocation does not preserve the second eye address");
                            Require(rows.Where(pair => pair.Key >= row && pair.Key <= row + 4).All(pair => pair.Value - pair.Key == delta),
                                "Relative stereo address crosses incompatible native field mappings");
                        }
                    }
                    if (target == row) continue;
                    int offset = index.WordOffset - operand.Start;
                    uint[] replacement;
                    if ((operand.Words[0] & rowIndexMask) == 2u << rowIndexShift)
                    {
                        // Pure-relative operands omit the base word. Insert it ahead of the index expression.
                        replacement = new uint[operand.Words.Length + 1];
                        operand.Words.Slice(0, offset).CopyTo(replacement, 0);
                        operand.Words.Slice(offset, operand.Words.Length - offset).CopyTo(replacement, offset + 1);
                        replacement[0] = replacement[0] & ~rowIndexMask | 3u << rowIndexShift;
                    }
                    else replacement = operand.Words.ToArray();
                    replacement[offset] = (uint)target;
                    if (operands == null) operands = instruction.Operands.Select(value => value.Words).ToArray();
                    operands[position] = replacement;
                }
                output.Add(operands == null ? instruction : ReplaceOperands(instruction, operands));
            }
            Require(declarations == 1, "Current native stereo requires one exact original bank declaration");
            return SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, stage is 2 or 3 or 4 ? DxbcOriginalPipelineFormat.EncodeLinkedStage(source.Shader.Version, output, stage)
                    : EncodeShader(source.Shader.Version, output)) : section).ToArray());
        }
    }
}
