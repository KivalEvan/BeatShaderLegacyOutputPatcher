using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Keep SM5 texture offsets, resource dimensions and FLOAT return types in
    // their original prefix. Structured strides and other chains need separate rules.
    internal static class DxbcSampleExtensions
    {
        private const uint Extended = 0x80000000u, DimensionMask = 0x7c0u;
        private const uint FloatReturnTypes = 3u | (0x5555u << 6);
        private const uint OffsetMask = 0x001ffe00u;

        internal static int OperandStart(WordView words, int opcode)
        {
            if ((words[0] & Extended) == 0) return 1;
            Require((opcode == 45 || opcode == 69 || opcode == 71 || opcode == 72 || opcode == SampleD || opcode == SampleB || opcode == ResInfo) && words.Length >= 3,
                "Unsupported extended opcode");
            int dimensionIndex = (words[1] & 0x3fu) == 1 ? 2 : 1;
            Require(words.Length > dimensionIndex + 1, "Truncated texture extension chain");
            var dimension = (words[dimensionIndex] & DimensionMask) >> 6;
            Require((opcode == ResInfo ? dimension == 3 || dimension == 6 || dimension == 8 : opcode == 45 ? dimension == 3 || dimension == 5 || dimension == 8
                    : dimension == 3 || dimension == 5 || dimension == 6 || dimension == 8)
                && words[dimensionIndex] == (Extended | 2u | dimension << 6)
                && words[dimensionIndex + 1] == FloatReturnTypes, "Unsupported sample extension chain");
            if (dimensionIndex == 2)
                Require(opcode != ResInfo && dimension != 6
                    && (words[1] & ~OffsetMask) == (Extended | 1u)
                    && (dimension == 5 || (words[1] & 0x001e0000u) == 0), "Unsupported texture offset controls");
            return dimensionIndex + 2;
        }

        internal static void RequireModel(uint version, Instruction instruction)
        {
            if ((instruction.Words[0] & Extended) != 0)
                Require((version & 0xffffu) == 0x50u, "Resource sample extensions require SM5.0");
        }

        internal static void ValidateResource(Instruction instruction, int dimension)
        {
            if ((instruction.Words[0] & Extended) == 0) return;
            int prefixLength = OperandStart(instruction.Words, instruction.Opcode);
            Require((instruction.Words[prefixLength - 2] & DimensionMask) >> 6 == (uint)dimension,
                "Sample extension/resource dimension mismatch");
        }

        internal static void ValidateResources(IEnumerable<Instruction> instructions)
        {
            var declarations = instructions.Where(i => i.Opcode == 88 && IsRegister(i.Operands[0], Resource))
                .GroupBy(i => i.Operands[0].Indices[0].Immediate).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (var instruction in instructions.Where(i => (i.Words[0] & Extended) != 0 && i.Opcode != DxbcStructuredParticleFormat.LoadStructured))
            {
                var resource = instruction.Operands[2];
                Require(IsRegister(resource, Resource) && resource.Modifier == 0,
                    "Texture extensions require a direct resource operand");
                Require(declarations.TryGetValue(resource.Indices[0].Immediate, out var views) && views.Length == 1,
                    "Texture extensions require one declared resource view");
                ValidateResource(instruction, (int)(views[0].Words[0] >> 11 & 31));
                Require(views[0].Suffix[0] == 0x5555, "Texture extension/resource return type mismatch");
            }
        }

        internal static void RetargetDimension(uint[] words, int dimension)
        {
            if ((words[0] & Extended) == 0) return;
            int prefixLength = OperandStart(new WordView(words), (int)(words[0] & 0x7ff));
            Require((words[0] & 0x7ff) != ResInfo && dimension == 8,
                "Only the verified Texture2DArray sample extension edit is supported");
            words[prefixLength - 2] = words[prefixLength - 2] & ~DimensionMask | (uint)dimension << 6;
        }

        internal static List<uint> CopyPrefix(WordView words, Instruction instruction)
        {
            var count = OperandStart(words, instruction.Opcode);
            var result = new List<uint>(count);
            words.Slice(0, count).AppendTo(result);
            return result;
        }
    }
}
