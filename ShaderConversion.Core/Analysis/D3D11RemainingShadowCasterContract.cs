using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>The independently measured original static ShadowCaster source layouts.</summary>
    public enum RemainingShadowCasterFamily
    {
        /// <summary>Original 2018.1 normal-offset depth/cube stages with authored custom-color selectors.</summary>
        CustomNormal,
        /// <summary>Original 2019.3.1 normal-offset trail stages with time-driven authored textures and native dither.</summary>
        Trail,
        /// <summary>Original 2019.3.5 object-position and linear-bias depth/cube stages.</summary>
        LegacyPosition,
        /// <summary>Original 2019.3.2 position-snap stages using original shadow camera, view and VP values.</summary>
        Snap,
        /// <summary>Original 2019.3.1 normal-offset stages with camera/material-dependent Fresnel discard.</summary>
        Fresnel,
        /// <summary>Original 2018.1 tangent-producing normal-offset stages with resource-free zero color.</summary>
        TangentNormal,
        /// <summary>Original 2019.3.15 two-texture trail discard with native time and dither.</summary>
        TrailLite,
        /// <summary>Original 2019.3.15 tangent-producing matcap discard with native shadow camera and dither.</summary>
        MatcapDither,
        /// <summary>Original 2019.3.15 transparency-only native dither discard.</summary>
        TransparencyDither,
        /// <summary>Original 2019.3.15 three-texture screen-packed discard with native projection, time and dither.</summary>
        GalaxyDither,
        /// <summary>Original 2019.3.15 screen-packed cosmic/Fresnel discard with native camera, projection, time and dither.</summary>
        CosmicDither,
        /// <summary>Original 2019.3.15 three-texture trail discard with native time, dither and exact paired local selectors.</summary>
        GlowTrailDither,
        /// <summary>Original 2018.1 texture-Fresnel discard with native shadow camera and time.</summary>
        TextureFresnel,
        /// <summary>Original 2018.1 tangent-producing screen-packed parallax discard with native shadow camera, projection, time and dither.</summary>
        ParallaxDither,
        /// <summary>Original 2019.3.15 four-texture masked trail discard with native time/dither and authored range intensity.</summary>
        MaskedTrailDither
    }

    /// <summary>Distinct original executable/read shapes within a qualified shadow metadata family.</summary>
    public enum RemainingShadowCasterSourceVariant
    {
        /// <summary>The original complete family instruction/read shape.</summary>
        Original,
        /// <summary>Masked trail sampling uses displacement-texture tiling without its ST offset lanes.</summary>
        MaskedTrailTextureTilingOnly
    }

    /// <summary>Checks the closed original shadow instruction/read domain without modifying or supplying native values.</summary>
    public static class D3D11RemainingShadowCasterContract
    {
        /// <summary>Validates original opcode order and exact native read closure against an independently qualified metadata plan.</summary>
        /// <remarks>The paired-stage proof must also use ValidateOriginalParticleLink; this method alone does not prove
        /// signatures, relative-eye provenance or executable producer writes. Original bytes are copied, never edited.
        /// Native shadow draws, source-eye/destination correspondence and runtime delivery remain caller obligations.</remarks>
        /// <exception cref="ArgumentNullException">Program or sourcePlan is null.</exception>
        public static ProgramValidationResult Validate(byte[] program, ProgramRetargetingPlan sourcePlan,
            RemainingShadowCasterFamily family, bool stereo, bool cube)
            => Validate(program, sourcePlan, family, stereo, cube, RemainingShadowCasterSourceVariant.Original);

        /// <summary>Validates one explicitly selected original opcode/read variant; all metadata and paired-stage obligations remain separate.</summary>
        public static ProgramValidationResult Validate(byte[] program, ProgramRetargetingPlan sourcePlan,
            RemainingShadowCasterFamily family, bool stereo, bool cube, RemainingShadowCasterSourceVariant sourceVariant)
        {
            if (program == null || sourcePlan == null) throw new ArgumentNullException();
            try
            {
                var bytes = (byte[])program.Clone(); var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(sourcePlan.Stage == 0 || sourcePlan.Stage == 1, "Remaining shadows require vertex/fragment stages");
                DxbcProgramModel.RequireStage(shader.Version, sourcePlan.Stage);
                Require(sourceVariant == RemainingShadowCasterSourceVariant.Original
                    || sourceVariant == RemainingShadowCasterSourceVariant.MaskedTrailTextureTilingOnly && family == RemainingShadowCasterFamily.MaskedTrailDither,
                    "Unqualified remaining ShadowCaster source variant");
                var expectedOpcodes = sourceVariant == RemainingShadowCasterSourceVariant.MaskedTrailTextureTilingOnly && sourcePlan.Stage == 0
                    ? MaskedTrailTextureTilingOnlyOpcodes() : Opcodes(family, sourcePlan.Stage, stereo, cube);
                Require((shader.Version & 0xffffu) == 0x40u && sourcePlan.StereoInstancing == stereo
                    && shader.Instructions.Select(i => i.Opcode).SequenceEqual(expectedOpcodes),
                    "Unqualified remaining ShadowCaster original opcode sequence");
                var reads = sourcePlan.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
                foreach (var instruction in shader.Instructions.Where(i => i.Opcode != DclCb))
                for (int operandIndex = 0; operandIndex < instruction.Operands.Length; operandIndex++)
                {
                    var operand = instruction.Operands[operandIndex];
                    if (operand.Kind != Cb) continue;
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null,
                        "Unqualified remaining ShadowCaster constant-buffer addressing");
                    int register = checked((int)operand.Indices[0].Immediate), row = checked((int)operand.Indices[1].Immediate);
                    Require(reads.TryGetValue(register, out var masks) && row >= 0 && row < masks.Length,
                        "Remaining ShadowCaster read leaves original metadata");
                    int mask = ReadMask(instruction, operandIndex, sourcePlan);
                    masks[row] |= mask;
                    if (operand.Indices[1].Relative != null)
                    {
                        Require(sourcePlan.StereoBuffer == register, "Remaining ShadowCaster relative read is outside stereo globals");
                        var mappings = sourcePlan.StereoRows.Where(m => row >= m.SourceRow && row < m.SourceRow + m.RowCount / 2).ToArray();
                        Require(mappings.Length == 1 && mappings[0].RowCount % 2 == 0,
                            "Remaining ShadowCaster read leaves the original two-eye bank");
                        int second = row + mappings[0].RowCount / 2;
                        Require(second < masks.Length, "Remaining ShadowCaster eye bank exceeds original buffer");
                        masks[second] |= mask;
                    }
                }
                Require(sourcePlan.Buffers.All(b => b.ReadableMasks != null && reads[b.Register].SequenceEqual(b.ReadableMasks)),
                    "Unqualified remaining ShadowCaster original component-read closure");
                if (sourcePlan.Stage == 0)
                {
                    var output = shader.Instructions.Where(i => i.Opcode == Mov && i.Operands[0].Kind == Output).ToArray();
                    Require(output.Length == 1 && output[0].Operands[1].Kind == Immediate32
                        && output[0].Operands[1].Literals.Length == 4 && output[0].Operands[1].Literals.All(v => v == 0),
                        "Remaining ShadowCaster must preserve its original zero color");
                    Require(shader.Instructions.Where(i => i.Opcode == 13).All(i => (i.Words[0] & (1u << 18)) != 0),
                        "Remaining ShadowCaster must preserve original discard NZ");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        /// <summary>Prunes source-family selection by the exact original pixel model/opcode shape; this is not a metadata, read or link proof.</summary>
        public static bool IsMaskedTrailTextureTilingOnlySource(byte[] program)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            var sections = ParseContainer(program); ValidateChecksum(program);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            return shader.Version == 0x40u && shader.Instructions.Select(instruction => instruction.Opcode)
                .SequenceEqual(MaskedTrailTextureTilingOnlyOpcodes());
        }

        private static int[] MaskedTrailTextureTilingOnlyOpcodes() => new[]
        {
            89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0,
            56, 57, 1, 55, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62
        };

        private static int ReadMask(Instruction instruction, int operandIndex, ProgramRetargetingPlan plan)
        {
            var operand = instruction.Operands[operandIndex];
            if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Remaining ShadowCaster native source must select declared lanes");
            int opcode = instruction.Opcode;
            int active = opcode == 13 ? 1 : opcode == 15 ? 3 : opcode == Dp3 ? 7 : opcode == 17 ? 15
                : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (opcode == 77 || opcode == Imul || opcode == Udiv)
                active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            if (opcode == 69)
            {
                var texture = plan.Textures.Single(t => t.Register == instruction.Operands[2].Indices[0].Immediate);
                active = operandIndex == 1 ? texture.Dimension == 3 ? 3 : 7 : 1;
            }
            int read = 0;
            for (int lane = 0; lane < 4; lane++)
                if ((active & 1 << lane) != 0) read |= 1 << (operand.Components >> (2 * lane) & 3);
            return read;
        }

        private static int[] Opcodes(RemainingShadowCasterFamily family, int stage, bool stereo, bool cube)
        {
            switch (family + ":" + stage + ":" + (stereo ? 1 : 0) + ":" + (cube ? 1 : 0))
            {
                case "CustomNormal:1:0:0": return new[] { 89, 89, 89, 89, 95, 95, 103, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 56, 50, 50, 50, 62 };
                case "CustomNormal:1:1:0": return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 56, 50, 50, 50, 62 };
                case "CustomNormal:1:0:1": return new[] { 89, 89, 89, 89, 95, 95, 103, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "CustomNormal:1:1:1": return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "CustomNormal:0:0:0": return new[] { 101, 54, 62 };
                case "CustomNormal:0:1:0": return new[] { 101, 54, 62 };
                case "CustomNormal:0:0:1": return new[] { 101, 54, 62 };
                case "CustomNormal:0:1:1": return new[] { 101, 54, 62 };
                case "Trail:1:0:0": return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "Trail:1:1:0": return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "Trail:1:0:1": return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "Trail:1:1:1": return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "Trail:0:0:0": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "Trail:0:1:0": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "Trail:0:0:1": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "Trail:0:1:1": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "LegacyPosition:1:0:0": return new[] { 89, 89, 89, 95, 103, 104, 56, 50, 50, 0, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 62 };
                case "LegacyPosition:1:1:0": return new[] { 89, 89, 89, 89, 95, 103, 104, 56, 50, 50, 0, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 62 };
                case "LegacyPosition:1:0:1": return new[] { 89, 89, 89, 95, 103, 104, 56, 50, 50, 0, 56, 50, 50, 50, 51, 0, 50, 54, 62 };
                case "LegacyPosition:1:1:1": return new[] { 89, 89, 89, 89, 95, 103, 104, 56, 50, 50, 0, 41, 56, 50, 50, 50, 51, 0, 50, 54, 62 };
                case "LegacyPosition:0:0:0": return new[] { 101, 54, 62 };
                case "LegacyPosition:0:1:0": return new[] { 101, 54, 62 };
                case "LegacyPosition:0:0:1": return new[] { 101, 54, 62 };
                case "LegacyPosition:0:1:1": return new[] { 101, 54, 62 };
                case "Snap:1:0:0": return new[] { 89, 89, 89, 89, 89, 95, 103, 101, 104, 56, 50, 50, 50, 0, 16, 68, 56, 56, 50, 50, 0, 56, 50, 50, 50, 56, 65, 0, 14, 0, 56, 50, 56, 0, 77, 56, 56, 56, 26, 56, 65, 14, 56, 50, 0, 56, 50, 50, 0, 50, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 62 };
                case "Snap:1:1:0": return new[] { 89, 89, 89, 89, 89, 95, 103, 101, 104, 56, 50, 50, 50, 54, 0, 16, 68, 56, 56, 50, 50, 0, 41, 56, 50, 50, 50, 56, 65, 0, 14, 0, 56, 50, 56, 0, 77, 56, 56, 56, 26, 56, 65, 14, 56, 50, 0, 56, 50, 50, 0, 50, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 62 };
                case "Snap:1:0:1": return new[] { 89, 89, 89, 89, 89, 95, 103, 101, 104, 56, 50, 50, 50, 0, 16, 68, 56, 56, 50, 50, 0, 56, 50, 50, 50, 56, 65, 0, 14, 0, 56, 50, 56, 0, 77, 56, 56, 56, 26, 56, 65, 14, 56, 50, 0, 56, 50, 50, 0, 50, 56, 50, 50, 50, 51, 0, 50, 54, 62 };
                case "Snap:1:1:1": return new[] { 89, 89, 89, 89, 89, 95, 103, 101, 104, 56, 50, 50, 50, 54, 0, 16, 68, 56, 56, 50, 50, 0, 41, 56, 50, 50, 50, 56, 65, 0, 14, 0, 56, 50, 56, 0, 77, 56, 56, 56, 26, 56, 65, 14, 56, 50, 0, 56, 50, 50, 0, 50, 56, 50, 50, 50, 51, 0, 50, 54, 62 };
                case "Snap:0:0:0": return new[] { 101, 54, 62 };
                case "Snap:0:1:0": return new[] { 101, 54, 62 };
                case "Snap:0:0:1": return new[] { 101, 54, 62 };
                case "Snap:0:1:1": return new[] { 101, 54, 62 };
                case "Fresnel:1:0:0": return new[] { 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 56, 50, 50, 50, 54, 54, 62 };
                case "Fresnel:1:1:0": return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 56, 50, 50, 50, 54, 54, 62 };
                case "Fresnel:1:0:1": return new[] { 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 56, 50, 50, 50, 54, 54, 62 };
                case "Fresnel:1:1:1": return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 56, 50, 50, 50, 54, 54, 62 };
                case "Fresnel:0:0:0": return new[] { 89, 89, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 47, 56, 25, 0, 0, 56, 56, 49, 13, 54, 62 };
                case "Fresnel:0:1:0": return new[] { 89, 89, 89, 98, 98, 101, 104, 54, 0, 16, 68, 56, 16, 0, 47, 56, 25, 0, 0, 56, 56, 49, 13, 54, 62 };
                case "Fresnel:0:0:1": return new[] { 89, 89, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 47, 56, 25, 0, 0, 56, 56, 49, 13, 54, 62 };
                case "Fresnel:0:1:1": return new[] { 89, 89, 89, 98, 98, 101, 104, 54, 0, 16, 68, 56, 16, 0, 47, 56, 25, 0, 0, 56, 56, 49, 13, 54, 62 };
                case "TangentNormal:1:0:0":
                case "MatcapDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "TangentNormal:1:0:1":
                case "MatcapDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "TangentNormal:1:1:0":
                case "MatcapDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "TangentNormal:1:1:1":
                case "MatcapDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "TangentNormal:0:0:0":
                case "TangentNormal:0:0:1":
                case "TangentNormal:0:1:0":
                case "TangentNormal:0:1:1":
                    return new[] { 101, 54, 62 };
                case "TrailLite:1:0:0":
                case "GlowTrailDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "TrailLite:1:0:1":
                case "GlowTrailDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "TrailLite:1:1:0":
                case "GlowTrailDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "TrailLite:1:1:1":
                case "GlowTrailDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "TrailLite:0:0:0":
                case "TrailLite:0:0:1":
                case "TrailLite:0:1:0":
                case "TrailLite:0:1:1":
                    return new[] { 89, 89, 90, 90, 90, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MatcapDither:0:0:0":
                case "MatcapDither:0:0:1":
                    return new[] { 89, 89, 90, 90, 90, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 54, 54, 54, 0, 16, 68, 56, 56, 50, 50, 69, 50, 69, 0, 56, 50, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MatcapDither:0:1:0":
                case "MatcapDither:0:1:1":
                    return new[] { 89, 89, 89, 90, 90, 90, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 54, 54, 54, 54, 0, 16, 68, 56, 56, 50, 50, 69, 50, 69, 0, 56, 50, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "TransparencyDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "TransparencyDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 62 };
                case "TransparencyDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "TransparencyDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 62 };
                case "TransparencyDither:0:0:0":
                case "TransparencyDither:0:0:1":
                case "TransparencyDither:0:1:0":
                case "TransparencyDither:0:1:1":
                    return new[] { 89, 90, 88, 100, 101, 104, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "GalaxyDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 56, 50, 50, 50, 56, 56, 56, 0, 62 };
                case "GalaxyDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 56, 56, 56, 0, 62 };
                case "GalaxyDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 56, 50, 50, 50, 56, 56, 0, 54, 56, 50, 62 };
                case "GalaxyDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 103, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 56, 56, 0, 54, 56, 50, 62 };
                case "GalaxyDither:0:0:0":
                case "GalaxyDither:0:0:1":
                case "GalaxyDither:0:1:0":
                case "GalaxyDither:0:1:1":
                    return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 0, 56, 50, 50, 54, 14, 50, 50, 69, 69, 69, 50, 15, 56, 50, 15, 15, 15, 50, 15, 15, 15, 50, 16, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "CosmicDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 54, 56, 50, 50, 50, 56, 56, 56, 0, 62 };
                case "CosmicDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 54, 56, 50, 50, 50, 56, 56, 56, 0, 62 };
                case "CosmicDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 54, 56, 50, 50, 50, 56, 56, 0, 54, 56, 50, 62 };
                case "CosmicDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 54, 56, 50, 50, 50, 56, 56, 0, 54, 56, 50, 62 };
                case "CosmicDither:0:0:0":
                case "CosmicDither:0:0:1":
                    return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 0, 14, 56, 56, 50, 69, 50, 69, 56, 50, 50, 50, 69, 50, 56, 29, 1, 0, 50, 29, 0, 1, 50, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "CosmicDither:0:1:0":
                case "CosmicDither:0:1:1":
                    return new[] { 89, 89, 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 54, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 0, 14, 56, 56, 50, 69, 50, 69, 56, 50, 50, 50, 69, 50, 56, 29, 1, 0, 50, 29, 0, 1, 50, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "GlowTrailDither:0:0:0":
                case "GlowTrailDither:0:0:1":
                case "GlowTrailDither:0:1:0":
                case "GlowTrailDither:0:1:1":
                    return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 57, 55, 56, 50, 50, 69, 56, 57, 55, 50, 69, 54, 54, 54, 50, 0, 69, 50, 69, 56, 50, 56, 50, 0, 50, 49, 15, 55, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "TextureFresnel:1:0:0":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "TextureFresnel:1:0:1":
                    return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 62 };
                case "TextureFresnel:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 62 };
                case "TextureFresnel:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 54, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 62 };
                case "TextureFresnel:0:0:0":
                case "TextureFresnel:0:0:1":
                    return new[] { 89, 89, 90, 88, 98, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 56, 56, 56, 50, 69, 50, 49, 13, 54, 62 };
                case "TextureFresnel:0:1:0":
                case "TextureFresnel:0:1:1":
                    return new[] { 89, 89, 89, 89, 90, 88, 98, 98, 98, 101, 104, 54, 0, 16, 68, 56, 16, 0, 56, 56, 56, 50, 69, 50, 49, 13, 54, 62 };
                case "ParallaxDither:1:0:0":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 54, 56, 56, 56, 0, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "ParallaxDither:1:0:1":
                    return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 54, 56, 56, 56, 0, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "ParallaxDither:1:1:0":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 0, 50, 54, 54, 54, 56, 56, 0, 54, 56, 50, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "ParallaxDither:1:1:1":
                    return new[] { 89, 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 50, 50, 16, 68, 56, 16, 16, 16, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 54, 56, 56, 0, 54, 56, 50, 56, 50, 50, 16, 68, 56, 56, 50, 56, 56, 54, 54, 56, 50, 50, 50, 54, 54, 54, 54, 54, 54, 54, 54, 54, 54, 62 };
                case "ParallaxDither:0:0:0":
                case "ParallaxDither:0:0:1":
                    return new[] { 89, 89, 90, 90, 90, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 54, 54, 54, 0, 16, 68, 56, 56, 50, 50, 50, 69, 47, 56, 25, 0, 56, 56, 50, 69, 0, 0, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "ParallaxDither:0:1:0":
                case "ParallaxDither:0:1:1":
                    return new[] { 89, 89, 89, 89, 90, 90, 90, 88, 88, 88, 100, 98, 98, 98, 98, 101, 104, 54, 54, 54, 54, 0, 16, 68, 56, 56, 50, 50, 50, 69, 47, 56, 25, 0, 56, 56, 50, 69, 0, 0, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MaskedTrailDither:1:0:0": return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "MaskedTrailDither:1:0:1": return new[] { 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "MaskedTrailDither:1:1:0": return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 14, 51, 52, 0, 51, 54, 0, 50, 54, 56, 50, 50, 50, 54, 62 };
                case "MaskedTrailDither:1:1:1": return new[] { 89, 89, 89, 89, 89, 95, 95, 95, 95, 103, 101, 101, 101, 104, 16, 16, 16, 16, 68, 56, 56, 50, 50, 50, 50, 16, 68, 56, 16, 50, 75, 56, 50, 57, 55, 41, 56, 50, 50, 50, 51, 0, 50, 54, 54, 56, 50, 50, 50, 54, 62 };
                case "MaskedTrailDither:0:0:0": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MaskedTrailDither:0:0:1": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MaskedTrailDither:0:1:0": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                case "MaskedTrailDither:0:1:1": return new[] { 89, 89, 90, 90, 90, 90, 88, 88, 88, 88, 100, 98, 101, 104, 56, 57, 54, 1, 55, 0, 50, 69, 0, 0, 56, 57, 1, 55, 50, 50, 69, 0, 0, 56, 56, 50, 0, 69, 0, 0, 56, 56, 50, 69, 0, 0, 56, 56, 56, 69, 0, 49, 13, 54, 62 };
                default: throw new UnsupportedProgramException("Unknown remaining ShadowCaster family");
            }
        }
    }
}
