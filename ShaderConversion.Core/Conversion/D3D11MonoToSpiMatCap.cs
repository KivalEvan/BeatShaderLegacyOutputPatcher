using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Retargets the original MatCap pixel view-matrix reads to the corresponding SPI eye.</summary>
        /// <param name="program">Complete original SM4 pixel DXBC, copied immediately.</param>
        /// <param name="pairedVertex">Complete original vertex DXBC with the same selector, copied immediately.</param>
        /// <param name="plan">Immutable original material/view bindings qualified against metadata and envelopes.</param>
        /// <returns>Caller-owned bytes and final instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, pairedVertex or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Original static cb0/80 material data, arithmetic and ordinary Texture2D sample remain intact.
        /// Only cb1/368 V rows9..11.xy become rows16..18+4*eye in native cb1/1056, retaining the complete source view matrix.
        /// Original stage links and executable vertex writes are checked before adding the flat rasterizer-layer input.
        /// The caller must retain original variants and prove corresponding native per-eye V/VP, complete draw groups,
        /// material/resource ownership, timing and OPTIONS3 layer support. No matrix reconstruction or runtime admission is supplied.
        /// Calls share no mutable state. Do not mutate input arrays during their copies; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertMatCapFragment(byte[] program, byte[] pairedVertex, MonoToSpiMatCapFragmentPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (pairedVertex == null) throw new ArgumentNullException(nameof(pairedVertex));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteMatCapFragment((byte[])program.Clone(), (byte[])pairedVertex.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteMatCapFragment(byte[] data, byte[] vertex, MonoToSpiMatCapFragmentPlan plan)
        {
            var expected = new[] {
                new ConstantBufferSlot(0, 5, new[] { 0, 0, 15, 15, 1 }),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 9 && row <= 11 ? 3 : 0)) };
            RequireValid(plan.Buffers.Count == 2 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(i => i).SequenceEqual(new[] { 0, 1 }), "MatCap requires its complete distinct original pixel slots");
            foreach (var buffer in plan.Buffers)
                Require(buffer.Rows == expected[buffer.Register].Rows && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(expected[buffer.Register].ReadableMasks), "Unqualified MatCap pixel lengths or masks");
            var pixelPlan = new ProgramRetargetingPlan(0, plan.Buffers, new[] { new TextureSlot(0, 3) }, new[] { 0 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var vertexBuffers = new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0)) };
            var vertexPlan = new ProgramRetargetingPlan(1, vertexBuffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, data, pixelPlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var vertexResult = ConvertSurface(vertex, new MonoToSpiSurfacePlan(1, vertexBuffers));
            if (!vertexResult.Success) return vertexResult;
            var converted = D3D11ProgramRetargeter.Convert(data, pixelPlan);
            if (!converted.Success) return converted;
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
            Require(shader.Version == 0x40u && shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "MatCap requires its original SM4 single terminal return");
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            foreach (var instruction in shader.Instructions)
            {
                int op = instruction.Opcode;
                if (op == DclCb)
                {
                    var operand = instruction.Operands[0]; uint slot = operand.Indices[0].Immediate;
                    Require((instruction.Words[0] & 0x800) == 0 && operand.Indices[1].Immediate == (slot == 0 ? 5 : 12),
                        "MatCap requires original static declaration prefixes");
                    if (slot == 1) changed.Add(instruction.Offset);
                }
                if (op == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "MatCap requires its original default sampler declaration");
                if (IsDeclaration(op) || op == Ret) continue;
                Require(op == Mul || op == Mad || op == Add || op == 69 || op == Dp3 || op == 14 || op == 75 || op == 52 || op == 47 || op == 25,
                    "Unqualified MatCap original arithmetic/control");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(i => i.Relative == null), "MatCap original indices must be static");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified MatCap original component selection");
                        for (int lane = 0; lane < (op == Dp3 ? 3 : 4); lane++)
                            if (op == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (key.Item1 == 1) changed.Add(instruction.Offset);
                }
            }
            Require(expected.All(b => Enumerable.Range(0, b.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)b.Register, (uint)row), out int mask) ? mask : 0) == b.ReadableMasks[row])),
                "MatCap requires complete original material and view read closure");
            converted = RewriteMatrixAddresses(converted, 1, true, shader.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "MatCap final instruction evidence differs from final DXBC");
            return converted;
        }
    }
}
