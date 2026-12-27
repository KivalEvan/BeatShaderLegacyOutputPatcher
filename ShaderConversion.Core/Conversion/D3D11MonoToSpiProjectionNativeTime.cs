using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Adds SPI eye/layer mechanics and VP addresses to the bounded original SM4 projection/native-time vertex stage.</summary>
        /// <param name="program">Original vertex DXBC; copied immediately and not retained.</param>
        /// <param name="fragment">Original paired fragment DXBC with the measured native-time/material/cutout interface; copied immediately and not changed.</param>
        /// <param name="plan">Original vertex bindings independently proved against source metadata and envelopes.</param>
        /// <returns>Caller-owned converted vertex bytes and instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment or plan is null, checked in that order.</exception>
        /// <remarks>Only the measured static SM4 slots, reads, source interfaces and straight-line MOV/MUL/MAD/ADD vertex arithmetic are admitted. VPcb2 rows17..20 become rows32..35+4*eye in native1056. Camera0 projection.x, Draw1, native fragment time and all original arithmetic remain unchanged. The caller preserves every original variant and proves source-equivalent native projection/time values, same-eye screen varyings and targets, selection, lifetime and OPTIONS3 layer delivery. No native provider or runtime admission is supplied. Calls share no mutable state; do not mutate inputs during their copies.</remarks>
        public static StageConversionResult ConvertProjectionNativeTime(byte[] program, byte[] fragment, MonoToSpiProjectionNativeTimePlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteProjectionNativeTime((byte[])program.Clone(), (byte[])fragment.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteProjectionNativeTime(byte[] data, byte[] fragment, MonoToSpiProjectionNativeTimePlan plan)
        {
            int[] rows = { 9, 11, 23 };
            var expected = rows.Select((length, slot) => new ConstantBufferSlot(slot, length,
                Enumerable.Range(0, length).Select(row => slot == 0 ? row == 5 ? 1 : 0
                    : slot == 1 ? row < 4 ? 15 : 0 : row >= 17 && row <= 20 ? 15 : 0))).ToArray();
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1, 2 }),
                "Projection/native-time requires complete distinct original vertex slots");
            foreach (var buffer in plan.Buffers)
                Require(buffer.Rows == expected[buffer.Register].Rows && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(expected[buffer.Register].ReadableMasks),
                    "Unqualified projection/native-time vertex lengths or masks");
            var vertexPlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var fragmentPlan = new ProgramRetargetingPlan(0, new[] {
                new ConstantBufferSlot(0, 6, new[] { 0, 0, 15, 15, 15, 7 }),
                new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }) },
                new[] { new TextureSlot(0, 3) }, new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(data, vertexPlan, fragment, fragmentPlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var source = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
            var pixel = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(fragment)).Data);
            Require(source.Version == 0x10040u && pixel.Version == 0x40u,
                "Projection/native-time requires original SM4 vertex/fragment stages");
            Require(source.Instructions.Length == 28 && pixel.Instructions.Length == 27
                && source.Instructions.Where(i => i.Opcode == DclTemps).Select(i => i.Suffix[0]).SequenceEqual(new[] { 2u })
                && pixel.Instructions.Where(i => i.Opcode == DclTemps).Select(i => i.Suffix[0]).SequenceEqual(new[] { 2u }),
                "Unqualified projection/native-time instruction/temporary cohort");
            var sections = ParseContainer(data);
            Require(DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0),
                "Projection/native-time does not admit draw-generated source inputs");
            Require(source.Instructions.Count(i => i.Opcode == Ret) == 1 && source.Instructions.Last().Opcode == Ret
                && pixel.Instructions.Count(i => i.Opcode == Ret) == 1 && pixel.Instructions.Last().Opcode == Ret,
                "Projection/native-time requires original terminal returns");
            int[] pixelOpcodes = { 13, 14, 49, 50, 54, 55, 56, 57, 62, 69, 88, 89, 90, 98, 101, 104 };
            Require(pixel.Instructions.All(i => pixelOpcodes.Contains(i.Opcode))
                && pixel.Instructions.Where(i => i.Opcode == 13).Select(i => i.Words[0] & 0x00fff800).SequenceEqual(new[] { 0x40000u })
                && pixel.Instructions.Count(i => i.Opcode == 69) == 1,
                "Unqualified projection/native-time fragment sampling/cutout/control cohort");
            var projectionUses = source.Instructions.Where(i => !IsDeclaration(i.Opcode)
                && i.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 0)).ToArray();
            Require(projectionUses.Length == 1 && projectionUses[0].Opcode == Mul,
                "Projection/native-time requires the original sole projection MUL");
            var projection = projectionUses[0].Operands;
            Require(IsRegister(projection[0], Temp, 0) && projection[0].Selection == 0 && projection[0].Components == 2
                && IsRegister(projection[1], Temp, 0) && projection[1].Selection == 2 && projection[1].Components == 1 && projection[1].Modifier == 0
                && projection[2].Kind == Cb && projection[2].Indices[0].Immediate == 0 && projection[2].Indices[1].Immediate == 5
                && projection[2].Selection == 2 && projection[2].Components == 0 && projection[2].Modifier == 0,
                "Unqualified original projection.x orientation operands");
            var timeUses = pixel.Instructions.Where(i => !IsDeclaration(i.Opcode)
                && i.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 1)).ToArray();
            Require(timeUses.Length == 1 && timeUses[0].Opcode == Mad,
                "Projection/native-time requires the original sole time MAD");
            var time = timeUses[0].Operands[1];
            Require(time.Kind == Cb && time.Indices[0].Immediate == 1 && time.Indices[1].Immediate == 0
                && time.Selection == 1 && time.Components == 0x55 && time.Modifier == 0,
                "Unqualified original native time.y operands");
            foreach (var declaration in pixel.Instructions.Where(i => i.Opcode == DclCb))
                Require((declaration.Words[0] & 0x800) == 0
                    && declaration.Operands[0].Indices[1].Immediate == (declaration.Operands[0].Indices[0].Immediate == 0 ? 6 : 1),
                    "Projection/native-time requires exact static fragment declaration prefixes");
            RequireProjectionNativeTimeReadCoverage(pixel, fragmentPlan.Buffers);
            var converted = D3D11ProgramRetargeter.Convert(data, vertexPlan);
            if (!converted.Success) return converted;
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            int[] declarations = { 6, 4, 21 };
            foreach (var instruction in source.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0
                        && operand.Indices[1].Immediate == declarations[operand.Indices[0].Immediate],
                        "Projection/native-time requires exact static vertex declaration prefixes");
                    if (operand.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                Require(instruction.Opcode == Mov || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add,
                    "Projection/native-time requires straight-line MOV/MUL/MAD/ADD vertex arithmetic");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(index => index.Relative == null), "Relative projection/native-time source indexing is unsupported");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified projection/native-time source component selection");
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
                "Projection/native-time requires complete original projection.x, object and VP read coverage");
            converted = RewriteMatrixAddresses(converted, 2, false, source.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Projection/native-time final instruction evidence differs from final DXBC");
            return converted;
        }

        private static void RequireProjectionNativeTimeReadCoverage(Shader shader, IReadOnlyList<ConstantBufferSlot> buffers)
        {
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
            foreach (var operand in instruction.Operands)
            {
                Require(operand.Indices.All(index => index.Relative == null), "Relative projection/native-time fragment source indexing is unsupported");
                if (operand.Kind != Cb) continue;
                Require(new[] { Add, 14, 49, Mad, Mov, 55, Mul, 57 }.Contains(instruction.Opcode),
                    "Unqualified projection/native-time fragment buffer-read opcode");
                int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                if (operand.Selection != 2)
                {
                    Require(operand.Selection == 1, "Unqualified projection/native-time fragment component selection");
                    for (int lane = 0; lane < 4; lane++)
                        if ((instruction.Operands[0].Components & 1 << lane) != 0)
                            mask |= 1 << (operand.Components >> (lane * 2) & 3);
                }
                var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
            }
            Require(buffers.All(buffer => Enumerable.Range(0, buffer.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)buffer.Register, (uint)row), out int mask) ? mask : 0) == buffer.ReadableMasks[row])),
                "Projection/native-time requires complete original material and native time.y read coverage");
        }
    }
}
