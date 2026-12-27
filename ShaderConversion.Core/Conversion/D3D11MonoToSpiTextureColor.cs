using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves the complete original texture/color source pair without rewriting.</summary>
        /// <param name="program">Original vertex DXBC, copied before validation.</param>
        /// <param name="fragment">Original fragment DXBC, copied before validation.</param>
        /// <param name="plan">Qualified original vertex metadata.</param>
        /// <returns>Typed source validation; it supplies no native draw services or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment or plan is null.</exception>
        public static ProgramValidationResult ValidateTextureColorSource(byte[] program, byte[] fragment, MonoToSpiTextureColorPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                RequireTextureColorSource((byte[])program.Clone(), (byte[])fragment.Clone(), plan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Converts the closed original SM4 texture/color vertex program to SPI.</summary>
        /// <param name="program">Original vertex DXBC, copied before validation.</param>
        /// <param name="fragment">Original paired fragment DXBC, copied before validation.</param>
        /// <param name="plan">Independently qualified original vertex metadata.</param>
        /// <returns>Caller-owned converted bytes and final instruction evidence, or rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment or plan is null.</exception>
        /// <remarks>Proves genuine original static source reads and component writes before changing only VP
        /// row addressing and eye/layer plumbing. Source material64, Draw176 and all math remain intact.
        /// VP[2] uses native1056 at512 with64-byte eye stride. Original native draw/frame/material values,
        /// transparent scheduling, selector/layer delivery and runtime admission remain unfulfilled.
        /// Calls share no mutable state; do not mutate arguments during their copies.</remarks>
        public static StageConversionResult ConvertTextureColor(byte[] program, byte[] fragment, MonoToSpiTextureColorPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                var data = (byte[])program.Clone(); var pixel = (byte[])fragment.Clone();
                var source = RequireTextureColorSource(data, pixel, plan);
                var stage = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0]);
                var converted = D3D11ProgramRetargeter.Convert(data, stage);
                if (!converted.Success) return converted;
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in source.Instructions)
                    if (instruction.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 2)) changed.Add(instruction.Offset);
                converted = RewriteMatrixAddresses(converted, 2, false, source.Instructions.Length, changed);
                var valid = D3D11ProgramValidator.Validate(converted.Program);
                if (!valid.Success) return new StageConversionResult(null, null, valid.Diagnostics.ToArray(), valid.RejectionKind);
                valid = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
                if (!valid.Success) return new StageConversionResult(null, null, valid.Diagnostics.ToArray(), valid.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
                RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                    && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == source.Instructions.Length,
                    "Texture/color final report differs from final DXBC");
                return converted;
            }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static Shader RequireTextureColorSource(byte[] vertex, byte[] fragment, MonoToSpiTextureColorPlan plan)
        {
            int[] rows = { 4, 11, 23 };
            var expected = rows.Select((count, slot) => new ConstantBufferSlot(slot, count, Enumerable.Range(0, count)
                .Select(r => slot == 0 ? r == 2 ? 15 : 0 : slot == 1 ? r < 4 ? 15 : 0 : r >= 17 && r <= 20 ? 15 : 0))).ToArray();
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(new[] { 0, 1, 2 }), "Texture/color requires complete original ordered slots");
            Require(plan.Buffers.All(b => b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks)), "Unqualified texture/color original lengths/masks");
            var material = new[] { new ConstantBufferSlot(0, 4, new[] { 0, 0, 0, 15 }) };
            var vertexPlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var pixelPlan = new ProgramRetargetingPlan(0, material, new[] { new TextureSlot(0, 3) }, new[] { 0 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, fragment, pixelPlan);
            if (!link.Success) throw new UnsupportedProgramException(string.Join("; ", link.Diagnostics), link.RejectionKind);
            ValidateChecksum(vertex); ValidateChecksum(fragment);
            var sections = ParseContainer(vertex); var source = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            var pixelSections = ParseContainer(fragment); var pixel = DecodeShader(DxbcProgramModel.ShaderSection(pixelSections).Data);
            Require(source.Version == 0x10040 && source.Instructions.Select(i => i.Opcode).SequenceEqual(new[] {
                89, 89, 89, 95, 95, 95, 101, 103, 101, 104, 50, 56, 50, 50, 0, 56, 50, 50, 50, 54, 62 })
                && pixel.Version == 0x40 && pixel.Instructions.Select(i => i.Opcode).SequenceEqual(new[] { 89, 90, 88, 98, 101, 104, 69, 56, 62 }),
                "Unqualified texture/color source arithmetic/model");
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            Require(inputs.Length == 3 && inputs.Select(e => e.Name).SequenceEqual(new[] { "POSITION", "TEXCOORD", "COLOR" })
                && inputs.Select(e => e.Register).SequenceEqual(new uint[] { 0, 1, 2 })
                && inputs.Select(e => e.Mask).SequenceEqual(new[] { 15, 3, 15 })
                && inputs.Select(e => e.UsedMask).SequenceEqual(new[] { 7, 3, 15 })
                && inputs.All(e => e.SemanticIndex == 0 && e.SystemValue == 0 && e.ComponentType == 3),
                "Unqualified texture/color original mesh streams");
            RequireTextureColorReads(source, expected, new[] { 3, 4, 21 });
            RequireTextureColorReads(pixel, material, new[] { 4 });
            return source;
        }

        private static void RequireTextureColorReads(Shader shader, IReadOnlyList<ConstantBufferSlot> buffers, int[] prefixes)
        {
            var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
            Require(declarations.Length == prefixes.Length, "Unqualified texture/color declarations");
            for (int i = 0; i < prefixes.Length; i++)
                Require((declarations[i].Words[0] & 0x800) == 0 && declarations[i].Operands[0].Indices[0].Immediate == i
                    && declarations[i].Operands[0].Indices[1].Immediate == prefixes[i], "Unqualified texture/color static declaration prefix");
            var reads = buffers.Select(b => new int[b.Rows]).ToArray();
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)), "Relative texture/color original indexing is unsupported");
                if (instruction.Opcode == DclCb) continue;
                foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    RequireValid(operand.Indices.Length == 2 && operand.Indices[0].Immediate < reads.Length
                        && operand.Indices[1].Immediate < reads[operand.Indices[0].Immediate].Length, "Texture/color read leaves its source buffer");
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unsupported texture/color component selection");
                        for (int lane = 0; lane < 4; lane++) if ((instruction.Operands[0].Components & 1 << lane) != 0)
                            mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    reads[operand.Indices[0].Immediate][operand.Indices[1].Immediate] |= mask;
                }
            }
            Require(buffers.All(b => reads[b.Register].SequenceEqual(b.ReadableMasks)), "Unqualified texture/color exact compiled read closure");
        }
    }
}
