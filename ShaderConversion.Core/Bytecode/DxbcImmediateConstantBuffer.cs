using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // D3D11.3 sections 7.5.1/22.3.4: shader-owned raw vec4 words, not a native CB slot.
    internal static class DxbcImmediateConstantBuffer
    {
        private const uint ImmediateBufferCustomDataClass = 3u;
        private const int CustomDataClassShift = 11;
        private const int DeclarationHeaderDwordCount = 2;
        private const int RowDwordCount = 4;
        private const int MinimumDeclarationDwordCount = 6;
        private const int MaximumRowCount = 4096;

        internal static Instruction Decode(WordView words, int offset)
        {
            Require(words[0] == (ImmediateBufferCustomDataClass << CustomDataClassShift | CustomData), "Unsupported CUSTOMDATA class");
            RequireValid(words.Length >= MinimumDeclarationDwordCount && words[1] == words.Length && (words.Length - DeclarationHeaderDwordCount) % RowDwordCount == 0,
                "Invalid immediate constant-buffer payload length");
            RequireLimit((words.Length - DeclarationHeaderDwordCount) / RowDwordCount <= MaximumRowCount, "Immediate constant buffer exceeds the 4096-row limit");
            return new Instruction { Words = words, Offset = offset, Opcode = CustomData,
                Operands = Array.Empty<Operand>(), Suffix = words.Slice(DeclarationHeaderDwordCount, words.Length - DeclarationHeaderDwordCount) };
        }

        internal static void Validate(IEnumerable<Instruction> instructions)
        {
            Instruction declaration = null;
            bool executable = false;
            uint? temporaryCount = null;
            foreach (var instruction in instructions)
            {
                if (instruction.Opcode == CustomData)
                {
                    RequireValid(declaration == null && !executable, "Duplicate or late immediate constant-buffer declaration");
                    declaration = instruction;
                    continue;
                }
                if (instruction.Opcode == DclTemps) temporaryCount = instruction.Suffix[0];
                if (IsDeclaration(instruction.Opcode)) continue;
                executable = true;
                int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    if (operand.Kind != ImmediateCb) continue;
                    RequireValid(declaration != null, "Undeclared immediate constant buffer");
                    Require(position >= destinations && (operand.Selection == 1 || operand.Selection == 2)
                        && operand.Indices.Length == 1,
                        "Immediate constant buffer requires a read-only source");
                    var index = operand.Indices[0];
                    RequireValid(index.Immediate < declaration.Suffix.Length / RowDwordCount, "Immediate constant-buffer base row is out of bounds");
                    if (index.Relative != null)
                        RequireValid(temporaryCount.HasValue && index.Relative.Indices[0].Immediate < temporaryCount.Value,
                            "Immediate constant-buffer index uses an undeclared temporary");
                    // Retain standard source modifiers and dynamic scalar r# indexing,
                    // including the original OOB-zero read before its source modifier.
                    // These shader-owned values never establish native index or eye facts.
                }
            }
        }
    }
}
