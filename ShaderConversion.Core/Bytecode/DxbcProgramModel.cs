using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // D3D11 adds tokens to the binary-compatible D3D10 instruction format.
    // Supporting a model here does not admit its new opcodes, operands, controls,
    // signatures or resource services: the existing bounded validators still apply.
    internal static class DxbcProgramModel
    {
        // The version DWORD stores the shader stage above the low sixteen model bits.
        private const uint ShaderModelMask = 0xffffu;
        private const uint ShaderModel4Token = 0x40u;
        private const uint ShaderModel5Token = 0x50u;
        private const int ShaderStageShift = 16;
        private const int ShaderCodeHeaderSizeBytes = 8;

        internal static bool Supports(uint version)
        {
            var model = version & ShaderModelMask;
            return version >> ShaderStageShift <= 2 && (model == ShaderModel4Token || model == ShaderModel5Token);
        }

        internal static void RequireSupported(uint version)
            => Require(Supports(version), "Only SM4.0/SM5.0 vertex, pixel, and geometry token streams are supported");

        internal static void RequireStage(uint version, int stage)
        {
            RequireSupported(version);
            RequireValid(version >> ShaderStageShift == (uint)stage, "Metadata stage does not match the shader token stream");
        }

        internal static Section ShaderSection(Section[] sections)
        {
            var tags = new HashSet<string>(sections.Select(s => s.Tag), StringComparer.Ordinal);
            Require(tags.IsSubsetOf(new[] { "ISGN", "OSGN", "SHDR", "SHEX", "SFI0" }), "Unsupported DXBC chunks");
            RequireValid(tags.IsSupersetOf(new[] { "ISGN", "OSGN" }), "Unsupported DXBC chunks");
            var code = sections.Where(s => s.Tag == "SHDR" || s.Tag == "SHEX").ToArray();
            RequireValid(code.Length == 1, "Exactly one shader code chunk is required");
            var section = code[0];
            RequireValid(section.Data.Length >= ShaderCodeHeaderSizeBytes, "Truncated shader code chunk");
            var version = ReadUInt32(section.Data, 0);
            RequireSupported(version);
            RequireValid(section.Tag == ((version & ShaderModelMask) == ShaderModel5Token ? "SHEX" : "SHDR"),
                "Shader model/code chunk mismatch");
            return section;
        }
    }
}
