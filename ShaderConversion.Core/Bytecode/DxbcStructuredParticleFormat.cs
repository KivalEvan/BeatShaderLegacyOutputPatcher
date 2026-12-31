using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Exact SM5 forms measured in the original procedural particle family.
    internal static class DxbcStructuredParticleFormat
    {
        internal const int Rcp = 129, Ubfe = 138, DclStructured = 162, LoadStructured = 167;

        internal static int OperandStart(WordView words)
        {
            int start = OriginalSourceOperandStart(words);
            Require(OriginalSourceStride(words) == 56,
                "Unqualified structured particle resource extension: expected stride56 and four MIXED return types");
            return start;
        }

        // D3D11 token format: RESOURCE_DIM=12, unsigned 12-bit byte stride, then four MIXED returns.
        // The raw-source route keeps the exact declaration/load stride; the particle wrapper above stays stride56.
        internal static int OriginalSourceOperandStart(WordView words)
        {
            Require(words.Length >= 3 && words[0] >> 31 != 0
                && words[1] == (0x80000302u | (uint)OriginalSourceStride(words) << 11)
                && words[2] == 0x00199983u, "Unqualified original structured resource extension chain");
            return 3;
        }

        internal static int OriginalSourceStride(WordView words)
        {
            Require(words.Length >= 3, "Missing original structured resource extension");
            int stride = (int)(words[1] >> 11 & 0xfffu);
            Require(stride >= 4 && stride <= 2048 && stride % 4 == 0,
                "Original structured byte stride must be aligned and within the D3D11 structure limit");
            return stride;
        }

        internal static void RequireModel(uint version, Instruction instruction)
        {
            if (instruction.Opcode == Rcp || instruction.Opcode == Ubfe || instruction.Opcode == DclStructured || instruction.Opcode == LoadStructured)
                Require((version & 0xffffu) == 0x50u, "Procedural particle operations require SM5.0");
        }
    }
}
