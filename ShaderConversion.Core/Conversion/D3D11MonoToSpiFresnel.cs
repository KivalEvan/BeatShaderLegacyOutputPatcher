using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Adds SPI mechanics to the bounded original SM4 projection/normal/Fresnel vertex or fragment program.</summary>
        /// <param name="program">Original complete DXBC for the plan's stage; copied immediately and not retained.</param>
        /// <param name="pairedProgram">Original opposite-stage DXBC with the same qualified selector; copied immediately and not retained.</param>
        /// <param name="plan">Immutable original bindings independently proved against complete source metadata and envelopes.</param>
        /// <returns>Caller-owned converted bytes and final instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, pairedProgram or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Static original declarations, read closure, straight-line arithmetic and actual vertex writes for every consumed
        /// fragment lane are validated. Only vertex VP rows17..20 at cb2 become rows32..35+4*eye in native cb2/1056;
        /// only fragment camera xyz at cb1 row4 becomes row64+eye in added native cb2/1056. Projection.x, time.y,
        /// complete original draw/material/camera groups, normal calculations and three Texture2D samples remain intact.
        /// A flat UInt32 rasterizer layer carries the eye to the fragment. Original capability flags do not prove object
        /// instancing support. The caller must preserve original variants, supply source-equivalent native values and prove
        /// selector, producer, same-eye camera/VP/projection, lifetime and OPTIONS3 layer delivery before drawing.
        /// No matrix/camera reconstruction, default value, clock, replacement resource or runtime admission is supplied.
        /// Calls share no mutable state. Do not mutate input arrays during their copies; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertFresnel(byte[] program, byte[] pairedProgram, MonoToSpiFresnelPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (pairedProgram == null) throw new ArgumentNullException(nameof(pairedProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteFresnel((byte[])program.Clone(), (byte[])pairedProgram.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static ConstantBufferSlot[] FresnelBuffers(bool vertex)
        {
            int[] sizes = vertex ? new[] { 9, 11, 23 } : new[] { 8, 9 };
            return sizes.Select((rows, slot) => new ConstantBufferSlot(slot, rows, Enumerable.Range(0, rows).Select(row => vertex
                ? slot == 0 ? (row == 5 ? 1 : 0) : slot == 1 ? (row < 4 ? 15 : row < 7 ? 7 : 0) : row >= 17 && row <= 20 ? 15 : 0
                : slot == 1 ? (row == 0 ? 2 : row == 4 ? 7 : 0) : row == 2 || row == 3 ? 15 : row == 4 || row == 6 ? 7 : row == 5 || row == 7 ? 3 : 0))).ToArray();
        }

        private static ProgramRetargetingPlan FresnelStagePlan(bool vertex, IEnumerable<ConstantBufferSlot> buffers)
            => new ProgramRetargetingPlan(vertex ? 1 : 0, buffers,
                vertex ? new TextureSlot[0] : new[] { new TextureSlot(0, 3), new TextureSlot(1, 3), new TextureSlot(2, 3) },
                vertex ? new int[0] : new[] { 0, 1, 2 }, new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);

        private static StageConversionResult RewriteFresnel(byte[] data, byte[] paired, MonoToSpiFresnelPlan plan)
        {
            bool vertex = plan.Stage == 1;
            var expected = FresnelBuffers(vertex);
            RequireValid(plan.Buffers.Count == expected.Length && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(Enumerable.Range(0, expected.Length)),
                "Fresnel MONO requires complete distinct original slots");
            foreach (var b in plan.Buffers)
                Require(b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                    && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks), "Unqualified Fresnel source lengths or masks");
            var stagePlan = FresnelStagePlan(vertex, plan.Buffers);
            var pairedPlan = FresnelStagePlan(!vertex, FresnelBuffers(!vertex));
            // The established acyclic link proof checks both original stages and
            // executable producer writes, without requiring a procedural descriptor.
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex ? data : paired, vertex ? stagePlan : pairedPlan,
                vertex ? paired : data, vertex ? pairedPlan : stagePlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var changed = ValidateFresnelSource(data, vertex, expected);
            ValidateFresnelSource(paired, !vertex, FresnelBuffers(!vertex));
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            foreach (int offset in converted.Report.ChangedOriginalInstructionOffsets) changed.Add(offset);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
            converted = vertex ? RewriteMatrixAddresses(converted, 2, false, shader.Instructions.Length, changed)
                : RewriteFresnelCamera(converted, shader.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Fresnel final instruction evidence differs from final DXBC");
            return converted;
        }

        private static HashSet<int> ValidateFresnelSource(byte[] data, bool vertex, ConstantBufferSlot[] buffers)
        {
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u), "Fresnel requires original SM4 stages");
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            Require(inputs.Length == (vertex ? 4 : 5) && outputs.Length == (vertex ? 5 : 1)
                && inputs.All(s => s.SystemValue == 0 || !vertex && s.SystemValue == Position), "Unqualified Fresnel original signatures");
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Fresnel requires a single terminal return");
            int[] declarations = vertex ? new[] { 6, 7, 21 } : new[] { 8, 5 };
            var reads = new Dictionary<Tuple<uint, uint>, int>(); var changed = new HashSet<int>();
            foreach (var instruction in shader.Instructions)
            {
                int op = instruction.Opcode;
                if (op == DclCb)
                {
                    var o = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && o.Indices[1].Immediate == declarations[o.Indices[0].Immediate],
                        "Fresnel source declarations require exact static prefixes");
                    if (vertex && o.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (op == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Fresnel requires original default sampler declarations");
                if (IsDeclaration(op) || op == Ret) continue;
                Require(vertex ? op == Mov || op == Mul || op == Mad || op == Add || op == Dp3 || op == 68
                    : op == Mul || op == Mad || op == Add || op == 69 || op == Dp3 || op == 68 || op == 15 || op == 14,
                    "Unqualified Fresnel original arithmetic/control");
                foreach (var o in instruction.Operands)
                {
                    Require(o.Indices.All(i => i.Relative == null), "Fresnel requires static original indices");
                    if (o.Kind != Cb) continue;
                    int mask = o.Selection == 2 ? 1 << o.Components : 0;
                    if (o.Selection != 2)
                    {
                        Require(o.Selection == 1, "Unqualified Fresnel source component selection");
                        int lanes = op == 15 ? 2 : op == Dp3 ? 3 : 4;
                        for (int lane = 0; lane < lanes; lane++)
                            if (op == 15 || op == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (o.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(o.Indices[0].Immediate, o.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (vertex ? key.Item1 == 2 : key.Item1 == 1 && key.Item2 == 4) changed.Add(instruction.Offset);
                }
            }
            Require(buffers.All(b => Enumerable.Range(0, b.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)b.Register, (uint)row), out int mask) ? mask : 0) == b.ReadableMasks[row])),
                "Fresnel requires complete original projection, object, normal, VP, time, camera and material read closure");
            return changed;
        }

        private static StageConversionResult RewriteFresnelCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var lastBuffer = shader.Instructions.Last(i => i.Opcode == DclCb);
            var declaration = lastBuffer.Words.ToArray(); declaration[0] |= 0x800;
            declaration[lastBuffer.Operands[0].Indices[0].WordOffset] = 2;
            declaration[lastBuffer.Operands[0].Indices[1].WordOffset] = 66;
            var output = new List<Instruction>();
            foreach (var instruction in shader.Instructions)
            {
                var words = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 1 && operand.Indices[1].Immediate == 4)
                    {
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[0].WordOffset - operand.Start] = 2;
                        address[operand.Indices[1].WordOffset - operand.Start] = 64;
                        address.AddRange(Register(Temp, temporary, false)); words.AddRange(address); edited = true;
                    }
                    else words.AddRange(operand.Words);
                }
                words.AddRange(instruction.Suffix);
                if (edited) words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                output.Add(edited ? DecodeOwnedInstruction(words.ToArray()) : instruction);
                if (instruction == lastBuffer) output.Add(DecodeOwnedInstruction(declaration));
            }
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var report = converted.Report; report.InsertedInstructionCount++;
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
            report.UnchangedOriginalInstructionCount = originalCount - changed.Count;
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
