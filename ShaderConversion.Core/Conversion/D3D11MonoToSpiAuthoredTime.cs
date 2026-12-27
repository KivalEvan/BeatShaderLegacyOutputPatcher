using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves the complete original authored native-time programs and their original packed varying link.</summary>
        /// <param name="vertex">Original SM4 vertex DXBC; copied for inspection.</param>
        /// <param name="fragment">Original SM4 fragment DXBC; copied for inspection.</param>
        /// <param name="vertexPlan">Qualified original vertex metadata.</param>
        /// <param name="fragmentPlan">Qualified original fragment metadata.</param>
        /// <returns>Typed validation without conversion, native values or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        public static ProgramValidationResult ValidateAuthoredTimeSource(byte[] vertex, byte[] fragment,
            MonoToSpiAuthoredTimePlan vertexPlan, MonoToSpiAuthoredTimePlan fragmentPlan)
        {
            if (vertex == null || fragment == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                RequireAuthoredTimePair((byte[])vertex.Clone(), (byte[])fragment.Clone(), vertexPlan, fragmentPlan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds SPI eye/layer mechanics and only the proved original vertex viewer VP address change.</summary>
        /// <param name="program">Original stage DXBC; copied immediately.</param>
        /// <param name="pairedProgram">Original opposite stage DXBC; copied for complete source/link validation.</param>
        /// <param name="plan">Qualified immutable stage metadata.</param>
        /// <param name="pairedPlan">Qualified opposite stage metadata.</param>
        /// <returns>Caller-owned converted bytes with final original-instruction evidence, or a typed rejection.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        /// <remarks>Original VS Frame368 at cb1 becomes Stereo1056 with VP512 and64-byte eye stride.
        /// All original vertex UV/color, material/draw and pixel texture/distortion/fade/color/time arithmetic
        /// remains intact. Original native/material groups, source draw/ordering, instance parity, per-eye VP delivery and
        /// OPTIONS3 remain unfulfilled. Calls share no mutable state; do not mutate source arrays during their copies.</remarks>
        public static StageConversionResult ConvertAuthoredTime(byte[] program, byte[] pairedProgram,
            MonoToSpiAuthoredTimePlan plan, MonoToSpiAuthoredTimePlan pairedPlan)
        {
            if (program == null || pairedProgram == null || plan == null || pairedPlan == null) throw new ArgumentNullException();
            try
            {
                var data = (byte[])program.Clone(); var paired = (byte[])pairedProgram.Clone(); bool vertex = plan.Stage == 1;
                RequireAuthoredTimePair(vertex ? data : paired, vertex ? paired : data, vertex ? plan : pairedPlan, vertex ? pairedPlan : plan);
                var original = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
                var result = vertex ? Convert(data, new MonoToSpiVertexPlan(plan.Buffers, 0, 1))
                    : D3D11ProgramRetargeter.Convert(data, AuthoredTimeStage(plan, true));
                if (!result.Success) return result;
                var check = D3D11ProgramValidator.Validate(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                check = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(result.Program)).Data);
                RequireValid(final.Instructions.Length == result.Report.OriginalInstructionCount + result.Report.InsertedInstructionCount
                    && result.Report.UnchangedOriginalInstructionCount + result.Report.ChangedOriginalInstructionOffsets.Count == original.Instructions.Length,
                    "Authored native-time final instruction evidence differs");
                return result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static ProgramRetargetingPlan AuthoredTimeStage(MonoToSpiAuthoredTimePlan plan, bool stereo)
            => new ProgramRetargetingPlan(plan.Stage, plan.Buffers, plan.Stage == 1 ? new TextureSlot[0]
                    : new[] { new TextureSlot(0, 3), new TextureSlot(1, 3), new TextureSlot(2, 3) },
                plan.Stage == 1 ? new int[0] : new[] { 0, 1, 2 }, new BufferScalarLocation[0], null,
                new StereoRowMapping[0], forwardEye: stereo, stereoInstancing: stereo);

        private static void RequireAuthoredTimePair(byte[] vertex, byte[] fragment,
            MonoToSpiAuthoredTimePlan vertexPlan, MonoToSpiAuthoredTimePlan fragmentPlan)
        {
            Require(vertexPlan.Stage == 1 && fragmentPlan.Stage == 0, "Authored native-time original stage pair differs");
            RequireAuthoredTimeProgram(vertex, vertexPlan); RequireAuthoredTimeProgram(fragment, fragmentPlan);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, AuthoredTimeStage(vertexPlan, false), fragment, AuthoredTimeStage(fragmentPlan, false));
            if (!link.Success) throw new UnsupportedProgramException("Authored native-time original producer/link: " + string.Join("; ", link.Diagnostics), link.RejectionKind);
        }

        private static void RequireAuthoredTimeProgram(byte[] data, MonoToSpiAuthoredTimePlan plan)
        {
            var sections = ParseContainer(data); ValidateChecksum(data); bool vertex = plan.Stage == 1;
            Require(sections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" }), "Authored native-time original container features differ");
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); var original = AuthoredTimeInstructions(vertex);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u) && shader.Instructions.Length == original.Length
                && shader.Instructions.Select((instruction, i) => instruction.Words.SequenceEqual(original[i])).All(v => v),
                "Authored native-time complete original material/draw/VP/UV/color/time/sampling program differs");
            var signatures = AuthoredTimeSignatures(vertex);
            for (int i = 0; i < 2; i++) Require(DecodeSignature(sections[i].Data).Select(s => string.Join("|", new object[] { s.Name,
                s.SemanticIndex, s.SystemValue, s.ComponentType, s.Register, s.Mask, s.UsedMask })).SequenceEqual(signatures[i]),
                "Authored native-time complete original signature differs");
            var masks = AuthoredTimeMasks(vertex); int[] sizes = vertex ? new[] { 11, 23 } : new[] { 18, 9 };
            Require(plan.Buffers.Count == sizes.Length && plan.Buffers.All(b => b != null) && plan.Buffers.Select(b => b.Register).SequenceEqual(Enumerable.Range(0, sizes.Length))
                && plan.Buffers.Select((b, i) => b.Rows == sizes[i] && b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(masks[i])).All(v => v),
                "Authored native-time complete original metadata sizes/masks differ");
        }

        private static int[][] AuthoredTimeMasks(bool vertex)
            => vertex ? new[] { new[] { 15, 15, 15, 15, 0, 0, 0, 0, 0, 0, 0 },
                new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 15, 15, 15, 15, 0, 0 } }
                : new[] { new[] { 0, 0, 6, 3, 15, 3, 15, 1, 7, 0, 0, 0, 7, 15, 0, 0, 0, 0 },
                    new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 } };

        private static string[][] AuthoredTimeSignatures(bool vertex)
            => vertex ? new[] { new[] { "POSITION|0|0|3|0|15|7", "COLOR|0|0|3|1|15|15", "TEXCOORD|0|0|3|2|15|3" },
                new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|1|0|3|1|15|0", "COLOR|0|0|3|2|15|0" } }
                : new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|1|0|3|1|15|3", "COLOR|0|0|3|2|15|0" },
                    new[] { "SV_Target|0|0|3|0|15|0" } };

        private static uint[][] AuthoredTimeInstructions(bool vertex)
        {
            if (vertex) return new[] {
                new uint[] { 0x4000059u, 0x208e46u, 0x0u, 0x4u },
                new uint[] { 0x4000059u, 0x208e46u, 0x1u, 0x15u },
                new uint[] { 0x300005fu, 0x101072u, 0x0u },
                new uint[] { 0x300005fu, 0x1010f2u, 0x1u },
                new uint[] { 0x300005fu, 0x101032u, 0x2u },
                new uint[] { 0x4000067u, 0x1020f2u, 0x0u, 0x1u },
                new uint[] { 0x3000065u, 0x1020f2u, 0x1u },
                new uint[] { 0x3000065u, 0x1020f2u, 0x2u },
                new uint[] { 0x2000068u, 0x2u },
                new uint[] { 0x8000038u, 0x1000f2u, 0x0u, 0x101556u, 0x0u, 0x208e46u, 0x0u, 0x1u },
                new uint[] { 0xa000032u, 0x1000f2u, 0x0u, 0x208e46u, 0x0u, 0x0u, 0x101006u, 0x0u, 0x100e46u, 0x0u },
                new uint[] { 0xa000032u, 0x1000f2u, 0x0u, 0x208e46u, 0x0u, 0x2u, 0x101aa6u, 0x0u, 0x100e46u, 0x0u },
                new uint[] { 0x8000000u, 0x1000f2u, 0x0u, 0x100e46u, 0x0u, 0x208e46u, 0x0u, 0x3u },
                new uint[] { 0x8000038u, 0x1000f2u, 0x1u, 0x100556u, 0x0u, 0x208e46u, 0x1u, 0x12u },
                new uint[] { 0xa000032u, 0x1000f2u, 0x1u, 0x208e46u, 0x1u, 0x11u, 0x100006u, 0x0u, 0x100e46u, 0x1u },
                new uint[] { 0xa000032u, 0x1000f2u, 0x1u, 0x208e46u, 0x1u, 0x13u, 0x100aa6u, 0x0u, 0x100e46u, 0x1u },
                new uint[] { 0xa000032u, 0x1020f2u, 0x0u, 0x208e46u, 0x1u, 0x14u, 0x100ff6u, 0x0u, 0x100e46u, 0x1u },
                new uint[] { 0x5000036u, 0x102032u, 0x1u, 0x101046u, 0x2u },
                new uint[] { 0x8000036u, 0x1020c2u, 0x1u, 0x4002u, 0x0u, 0x0u, 0x0u, 0x0u },
                new uint[] { 0x5000036u, 0x1020f2u, 0x2u, 0x101e46u, 0x1u },
                new uint[] { 0x100003eu },
            };
            return new[] {
                new uint[] { 0x4000059u, 0x208e46u, 0x0u, 0xeu },
                new uint[] { 0x4000059u, 0x208e46u, 0x1u, 0x1u },
                new uint[] { 0x300005au, 0x106000u, 0x0u },
                new uint[] { 0x300005au, 0x106000u, 0x1u },
                new uint[] { 0x300005au, 0x106000u, 0x2u },
                new uint[] { 0x4001858u, 0x107000u, 0x0u, 0x5555u },
                new uint[] { 0x4001858u, 0x107000u, 0x1u, 0x5555u },
                new uint[] { 0x4001858u, 0x107000u, 0x2u, 0x5555u },
                new uint[] { 0x3001062u, 0x101032u, 0x1u },
                new uint[] { 0x3000065u, 0x1020f2u, 0x0u },
                new uint[] { 0x2000068u, 0x2u },
                new uint[] { 0xb000032u, 0x100032u, 0x0u, 0x101046u, 0x1u, 0x208046u, 0x0u, 0x6u, 0x208ae6u, 0x0u, 0x6u },
                new uint[] { 0xc000032u, 0x100032u, 0x0u, 0x208556u, 0x1u, 0x0u, 0x80208046u, 0x41u, 0x0u, 0x5u, 0x100046u, 0x0u },
                new uint[] { 0x9000045u, 0x1000f2u, 0x0u, 0x100046u, 0x0u, 0x107e46u, 0x0u, 0x106000u, 0x1u },
                new uint[] { 0x8000038u, 0x100012u, 0x0u, 0x10000au, 0x0u, 0x20800au, 0x0u, 0x7u },
                new uint[] { 0xb000032u, 0x100062u, 0x0u, 0x101106u, 0x1u, 0x208106u, 0x0u, 0x4u, 0x208ba6u, 0x0u, 0x4u },
                new uint[] { 0xb000032u, 0x100062u, 0x0u, 0x208556u, 0x1u, 0x0u, 0x208106u, 0x0u, 0x3u, 0x100656u, 0x0u },
                new uint[] { 0xc000032u, 0x100032u, 0x0u, 0x100006u, 0x0u, 0x4002u, 0x3f333333u, 0x3f333333u, 0x0u, 0x0u, 0x100596u, 0x0u },
                new uint[] { 0x9000045u, 0x1000f2u, 0x0u, 0x100046u, 0x0u, 0x107e46u, 0x1u, 0x106000u, 0x0u },
                new uint[] { 0x7000000u, 0x100022u, 0x0u, 0x10001au, 0x0u, 0x10000au, 0x0u },
                new uint[] { 0x7000000u, 0x100022u, 0x0u, 0x10002au, 0x0u, 0x10001au, 0x0u },
                new uint[] { 0x8000038u, 0x100082u, 0x1u, 0x10000au, 0x0u, 0x20800au, 0x0u, 0xcu },
                new uint[] { 0x8000038u, 0x100012u, 0x0u, 0x10001au, 0x0u, 0x20802au, 0x0u, 0x2u },
                new uint[] { 0x7000038u, 0x100012u, 0x0u, 0x10000au, 0x0u, 0x4001u, 0x3eaaaaabu },
                new uint[] { 0x8000038u, 0x100072u, 0x0u, 0x100006u, 0x0u, 0x208246u, 0x0u, 0x8u },
                new uint[] { 0x8000038u, 0x100072u, 0x1u, 0x100246u, 0x0u, 0x208556u, 0x0u, 0x2u },
                new uint[] { 0xb000032u, 0x100032u, 0x0u, 0x101046u, 0x1u, 0x208046u, 0x0u, 0xdu, 0x208ae6u, 0x0u, 0xdu },
                new uint[] { 0xb000032u, 0x100032u, 0x0u, 0x208556u, 0x1u, 0x0u, 0x208596u, 0x0u, 0xcu, 0x100046u, 0x0u },
                new uint[] { 0x9000045u, 0x1000f2u, 0x0u, 0x100046u, 0x0u, 0x107e46u, 0x2u, 0x106000u, 0x2u },
                new uint[] { 0x7000038u, 0x1020f2u, 0x0u, 0x100246u, 0x0u, 0x100e46u, 0x1u },
                new uint[] { 0x100003eu },
            };
        }
    }
}
