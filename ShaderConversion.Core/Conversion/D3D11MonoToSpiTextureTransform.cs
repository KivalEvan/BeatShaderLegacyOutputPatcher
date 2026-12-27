using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Adds SPI eye/layer and VP addressing to the bounded original SM4 texture-transform vertex program.</summary>
        /// <param name="program">Original vertex DXBC; copied immediately.</param>
        /// <param name="fragment">Original paired fragment DXBC with one ordinary Texture2D at t0/s0 and no constant buffers; copied immediately.</param>
        /// <param name="plan">Original bindings proved against complete source metadata and envelopes.</param>
        /// <returns>Caller-owned converted bytes and instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment or plan is null, checked in that order.</exception>
        /// <remarks>Only straight-line MOV/MUL/MAD/ADD vertex arithmetic and static original buffer reads are admitted. Only VP rows17..20 become rows32..35+4*eye in cb2/1056. Material texture transform, object matrix, original instructions and resources remain preserved. The caller preserves original variants and proves native values, selector, lifetime and D3D11 layer delivery. No runtime service or admission is supplied. Calls share no mutable state; do not mutate inputs during their copies.</remarks>
        public static StageConversionResult ConvertTextureTransform(byte[] program, byte[] fragment, MonoToSpiTextureTransformPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteTextureTransform((byte[])program.Clone(), (byte[])fragment.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteTextureTransform(byte[] data, byte[] fragment, MonoToSpiTextureTransformPlan plan)
        {
            int[] rows = { 3, 11, 23 };
            var expected = rows.Select((length, slot) => new ConstantBufferSlot(slot, length,
                Enumerable.Range(0, length).Select(row => slot == 0 ? row == 2 ? 15 : 0
                    : slot == 1 ? row < 4 ? 15 : 0 : row >= 17 && row <= 20 ? 15 : 0))).ToArray();
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1, 2 }),
                "Texture-transform source requires complete distinct original slots");
            foreach (var buffer in plan.Buffers)
                Require(buffer.Rows == expected[buffer.Register].Rows && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(expected[buffer.Register].ReadableMasks),
                    "Unqualified texture-transform source lengths or masks");
            var stagePlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var fragmentPlan = new ProgramRetargetingPlan(0, new ConstantBufferSlot[0], new[] { new TextureSlot(0, 3) },
                new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(data, stagePlan, fragment, fragmentPlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var originalSections = ParseContainer(data);
            var original = DecodeShader(DxbcProgramModel.ShaderSection(originalSections).Data);
            Require(original.Version == 0x10040u
                && DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(fragment)).Data).Version == 0x40u,
                "Texture-transform requires original SM4 vertex/fragment stages");
            Require(DecodeSignature(originalSections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0),
                "Texture-transform source cannot have draw-generated inputs");
            Require(original.Instructions.Count(i => i.Opcode == Ret) == 1 && original.Instructions.Last().Opcode == Ret,
                "Texture-transform requires one terminal return");
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            int[] declarations = { 3, 4, 21 };
            foreach (var instruction in original.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0
                        && operand.Indices[1].Immediate == declarations[operand.Indices[0].Immediate],
                        "Texture-transform requires exact static declaration prefixes");
                    if (operand.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                Require(instruction.Opcode == Mov || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add,
                    "Texture-transform requires straight-line MOV/MUL/MAD/ADD arithmetic");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(index => index.Relative == null), "Relative texture-transform source indexing is unsupported");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified texture-transform component selection");
                        for (int lane = 0; lane < 4; lane++)
                            if ((instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (key.Item1 == 2) changed.Add(instruction.Offset);
                }
            }
            Require(expected.All(buffer => Enumerable.Range(0, buffer.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)buffer.Register, (uint)row), out int mask) ? mask : 0) == buffer.ReadableMasks[row])),
                "Texture-transform requires complete original transform/object/VP read coverage");
            converted = RewriteMatrixAddresses(converted, 2, false, original.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Texture-transform final instruction evidence differs from final DXBC");
            return converted;
        }
    }
}
