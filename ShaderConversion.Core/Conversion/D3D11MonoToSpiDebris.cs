using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Retargets the bounded Debris material/object/VP vertex layout and preserves its original fragment link.</summary>
        /// <param name="program">Complete original SM4 vertex DXBC, copied before validation and not retained.</param>
        /// <param name="fragmentProgram">Original paired SM4 fragment DXBC, copied for static native-read and signature validation.</param>
        /// <param name="plan">Immutable original bindings, independently proved against serialized metadata and envelope.</param>
        /// <returns>Caller-owned SPI vertex bytes and final instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, fragment program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Material cb0/112 and native Draw cb1/176 stay unchanged. Frame cb2 becomes native UnityStereoViewBuffer/1056,
        /// with VP[2] at byte512 and sixty-four-byte eye stride. Only original static MOV/MUL/MAD/ADD vertex arithmetic
        /// and the exact material/object/VP reads are admitted. The paired fragment's three native object-column xyz
        /// self dot products and original UV/object-space-position links remain intact; separately validate its material,
        /// sample, normalization and discard program before use. Preserve complete native groups, unread words, padding,
        /// material values and source lifetimes. Equivalent draw/VP delivery, pass/depth scheduling, instance parity,
        /// OPTIONS3 layer delivery and runtime admission remain caller obligations. Calls have no shared mutable state.
        /// </remarks>
        public static StageConversionResult ConvertDebris(byte[] program, byte[] fragmentProgram, MonoToSpiDebrisVertexPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragmentProgram == null) throw new ArgumentNullException(nameof(fragmentProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteDebris((byte[])program.Clone(), (byte[])fragmentProgram.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteDebris(byte[] data, byte[] fragment, MonoToSpiDebrisVertexPlan plan)
        {
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1, 2 }),
                "Debris MONO requires its complete distinct source slots");
            foreach (var buffer in plan.Buffers)
            {
                int rows = buffer.Register == 0 ? 7 : buffer.Register == 1 ? 11 : 23;
                Require(buffer.Rows == rows, "Unsupported Debris source buffer size");
                var masks = Enumerable.Range(0, rows).Select(r => buffer.Register == 0 ? (r == 3 ? 15 : 0)
                    : buffer.Register == 1 ? (r < 4 ? 15 : 0) : r >= 17 && r <= 20 ? 15 : 0);
                RequireValid(buffer.ReadableMasks != null && buffer.ReadableMasks.SequenceEqual(masks),
                    "Debris masks must match the exact material UV, object and VP fields");
            }
            var stagePlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x10040 && DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0),
                "Debris MONO requires SM4 vertex input without draw-generated semantics");
            var pixelValidation = D3D11ProgramValidator.Validate(fragment);
            if (!pixelValidation.Success) return new StageConversionResult(null, null, pixelValidation.Diagnostics.ToArray(), pixelValidation.RejectionKind);
            var pixelSections = ParseContainer(fragment); var pixel = DecodeShader(DxbcProgramModel.ShaderSection(pixelSections).Data);
            Require(pixel.Version == 0x40, "Debris MONO requires a paired SM4 fragment");
            var producer = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            foreach (var input in DecodeSignature(pixelSections.Single(s => s.Tag == "ISGN").Data))
            {
                var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                Require(matches.Length == 1 && matches[0].SystemValue == input.SystemValue && matches[0].ComponentType == input.ComponentType
                    && matches[0].Mask == input.Mask && (input.UsedMask & matches[0].UsedMask) == 0,
                    "Debris fragment signature requires its complete original vertex producer");
            }
            RequireDebrisPixelDraw(pixel);
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Debris MONO requires one terminal return");
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && operand.Indices[1].Immediate == (operand.Indices[0].Immediate == 2 ? 21 : 4),
                        "Debris source declarations must retain their exact static prefixes");
                    if (operand.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                Require(instruction.Opcode == Mov || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add,
                    "Unsupported Debris source arithmetic or control flow");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(i => i.Relative == null), "Debris source indices must be static");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unsupported Debris source component selection");
                        for (int lane = 0; lane < 4; lane++)
                            if ((instruction.Operands[0].Components & 1 << lane) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out var previous); reads[key] = previous | mask;
                    if (key.Item1 == 2) changed.Add(instruction.Offset);
                }
            }
            Require(plan.Buffers.All(b => Enumerable.Range(0, b.Rows).All(r =>
                (reads.TryGetValue(Tuple.Create((uint)b.Register, (uint)r), out var mask) ? mask : 0) == b.ReadableMasks[r])),
                "Debris MONO requires complete original material UV, object and VP read coverage");
            var result = RewriteMatrixAddresses(converted, 2, false, shader.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(result.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
            return validation.Success ? result : new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
        }

        private static void RequireDebrisPixelDraw(Shader pixel)
        {
            var rows = new List<uint>();
            Require(pixel.Instructions.Count(i => i.Opcode == DclCb) == 2, "Debris fragment requires both original static buffer declarations");
            foreach (var instruction in pixel.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && operand.Indices[0].Immediate <= 1
                        && operand.Indices[1].Immediate == (operand.Indices[0].Immediate == 0 ? 7 : 3),
                        "Debris fragment declarations must retain their exact static prefixes");
                }
                if (IsDeclaration(instruction.Opcode)) continue;
                Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)), "Debris fragment source indices must be static");
                var draw = instruction.Operands.Where(o => o.Kind == Cb && o.Indices[0].Immediate == 1).ToArray();
                if (draw.Length == 0) continue;
                Require(instruction.Opcode == Dp3 && draw.Length == 2 && draw.All(o => o.Selection == 1 && o.Components == 36 && o.Modifier == 0
                    && o.Indices[1].Immediate <= 2) && draw[0].Indices[1].Immediate == draw[1].Indices[1].Immediate,
                    "Debris fragment requires its original object-column xyz self dot products");
                rows.Add(draw[0].Indices[1].Immediate);
            }
            Require(rows.OrderBy(r => r).SequenceEqual(new uint[] { 0, 1, 2 }), "Debris fragment requires all three original object columns");
        }
    }
}
