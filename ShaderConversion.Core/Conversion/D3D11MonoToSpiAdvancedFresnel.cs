using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Adds SPI mechanics and same-eye V, VP and camera addressing to the bounded advanced Fresnel stages.</summary>
        /// <param name="program">Original complete stage DXBC; copied immediately.</param>
        /// <param name="pairedProgram">Original paired opposite-stage DXBC; copied immediately.</param>
        /// <param name="plan">Immutable original bindings independently proved against source metadata and envelopes.</param>
        /// <returns>Caller-owned converted bytes and final instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, pairedProgram or plan is null, checked in that order.</exception>
        /// <remarks>Both original static SM4 stages, native read closure and every actual producer write for consumed
        /// fragment lanes are validated. Vertex cb2 V rows9..12 become16..19+4*eye; VP rows17..20 become32..35+4*eye
        /// in native1056. Fragment camera.xyz cb1 row4 alone moves to added cb3 row64+eye. Projection.x, native Time.y,
        /// Draw176, material/ST groups, three ordinary Texture2D samples and original arithmetic remain unchanged.
        /// The caller preserves all original selectors/capabilities/state and proves native values, same-eye source
        /// projection/V/VP/camera/varyings/targets, lifetime and OPTIONS3 layer delivery. No defaults, aliases,
        /// reconstructed producer or runtime admission is supplied. Calls share no mutable state; do not mutate
        /// inputs during their copies. Returned arrays belong to the caller.</remarks>
        public static StageConversionResult ConvertAdvancedFresnel(byte[] program, byte[] pairedProgram, MonoToSpiAdvancedFresnelPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (pairedProgram == null) throw new ArgumentNullException(nameof(pairedProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteAdvancedFresnel((byte[])program.Clone(), (byte[])pairedProgram.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static ConstantBufferSlot[] AdvancedFresnelBuffers(bool vertex)
        {
            int[] rows = vertex ? new[] { 9, 11, 23 } : new[] { 5, 9, 9 };
            int[] props = { 7, 3, 3, 3, 3, 1, 3, 15, 1 };
            return rows.Select((length, slot) => new ConstantBufferSlot(slot, length, Enumerable.Range(0, length).Select(row => vertex
                ? slot == 0 ? row == 5 ? 1 : 0 : slot == 1 ? row < 4 ? 15 : row < 7 ? 7 : 0
                    : row >= 9 && row <= 12 ? 4 : row >= 17 && row <= 20 ? 15 : 0
                : slot == 0 ? row >= 2 ? 15 : 0 : slot == 1 ? row == 0 ? 2 : row == 4 ? 7 : 0 : props[row]))).ToArray();
        }

        private static ProgramRetargetingPlan AdvancedFresnelStage(bool vertex, IEnumerable<ConstantBufferSlot> buffers)
            => new ProgramRetargetingPlan(vertex ? 1 : 0, buffers,
                vertex ? new TextureSlot[0] : new[] { new TextureSlot(0, 3), new TextureSlot(1, 3), new TextureSlot(2, 3) },
                vertex ? new int[0] : new[] { 0, 1, 2 }, new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);

        private static StageConversionResult RewriteAdvancedFresnel(byte[] data, byte[] paired, MonoToSpiAdvancedFresnelPlan plan)
        {
            bool vertex = plan.Stage == 1; var expected = AdvancedFresnelBuffers(vertex);
            RequireValid(plan.Buffers.Count == 3 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(new[] { 0, 1, 2 }),
                "Advanced Fresnel requires complete distinct original slots");
            foreach (var buffer in plan.Buffers)
                Require(buffer.Rows == expected[buffer.Register].Rows && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(expected[buffer.Register].ReadableMasks),
                    "Unqualified advanced Fresnel original lengths or masks");
            var stagePlan = AdvancedFresnelStage(vertex, plan.Buffers);
            var pairedPlan = AdvancedFresnelStage(!vertex, AdvancedFresnelBuffers(!vertex));
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex ? data : paired, vertex ? stagePlan : pairedPlan,
                vertex ? paired : data, vertex ? pairedPlan : stagePlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var changed = ValidateAdvancedFresnelSource(data, vertex, expected);
            ValidateAdvancedFresnelSource(paired, !vertex, AdvancedFresnelBuffers(!vertex));
            var source = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            foreach (int offset in converted.Report.ChangedOriginalInstructionOffsets) changed.Add(offset);
            converted = vertex ? RewriteMatrixAddresses(converted, 2, true, source.Instructions.Length, changed)
                : RewriteAdvancedFresnelCamera(converted, source.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Advanced Fresnel final instruction evidence differs from final DXBC");
            return converted;
        }

        private static HashSet<int> ValidateAdvancedFresnelSource(byte[] bytes, bool vertex, ConstantBufferSlot[] buffers)
        {
            var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u) && shader.Instructions.Length == (vertex ? 56 : 106)
                && shader.Instructions.Where(i => i.Opcode == DclTemps).Select(i => i.Suffix[0]).SequenceEqual(new[] { vertex ? 5u : 3u })
                && shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Unqualified advanced Fresnel model/instruction/temporary/return cohort");
            RequireAdvancedFresnelSignatures(sections, vertex);
            int[] prefixes = vertex ? new[] { 6, 7, 21 } : new[] { 5, 5, 9 };
            int[] operations = vertex ? new[] { Add, Dp3, Mad, Mov, Mul, Rsq }
                : new[] { Add, And, 14, 15, Dp3, 25, 26, 29, 47, Mad, 51, 52, Mov, Mul, Rsq, 69, 75 };
            var reads = new Dictionary<Tuple<uint, uint>, int>(); var changed = new HashSet<int>();
            foreach (var instruction in shader.Instructions)
            {
                int opcode = instruction.Opcode;
                if (opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && operand.Indices[0].Immediate < 3
                        && operand.Indices[1].Immediate == prefixes[operand.Indices[0].Immediate],
                        "Advanced Fresnel requires exact static declaration prefixes");
                    if (vertex && operand.Indices[0].Immediate == 2) changed.Add(instruction.Offset);
                }
                if (opcode == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Advanced Fresnel requires default sampler declarations");
                if (IsDeclaration(opcode) || opcode == Ret) continue;
                Require(operations.Contains(opcode), "Unqualified advanced Fresnel arithmetic/control");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(index => index.Relative == null), "Advanced Fresnel requires static original indices");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified advanced Fresnel source component selection");
                        int lanes = opcode == 15 ? 2 : opcode == Dp3 ? 3 : 4;
                        for (int lane = 0; lane < lanes; lane++)
                            if (opcode == 15 || opcode == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (vertex ? key.Item1 == 2 : key.Item1 == 1 && key.Item2 == 4) changed.Add(instruction.Offset);
                }
            }
            Require(buffers.All(buffer => Enumerable.Range(0, buffer.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)buffer.Register, (uint)row), out int mask) ? mask : 0) == buffer.ReadableMasks[row])),
                "Advanced Fresnel requires complete projection, draw, V/VP, time, camera, ST and material read closure");
            var native = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.Any(o => o.Kind == Cb
                && o.Indices[0].Immediate == (vertex ? 0 : 1))).ToArray();
            if (vertex)
            {
                Require(native.Length == 1 && native[0].Opcode == Mul, "Advanced Fresnel requires the sole original projection MUL");
                var operands = native[0].Operands;
                Require(IsRegister(operands[0], Temp, 0) && operands[0].Components == 2
                    && IsRegister(operands[1], Temp, 0) && operands[1].Selection == 2 && operands[1].Components == 1 && operands[1].Modifier == 0
                    && operands[2].Kind == Cb && operands[2].Selection == 2 && operands[2].Components == 0 && operands[2].Modifier == 0,
                    "Unqualified advanced Fresnel original projection.x orientation operands");
            }
            else
            {
                var time = native.Where(i => i.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 0)).ToArray();
                Require(time.Length == 4 && time.Select(i => i.Opcode).SequenceEqual(new[] { Mul, Mad, Mad, Mad })
                    && time.SelectMany(i => i.Operands.Where(o => o.Kind == Cb && o.Indices[0].Immediate == 1))
                        .Select((o, i) => o.Modifier == 0 && o.Selection == (i == 0 ? 2 : 1) && o.Components == (i == 0 ? 1 : 0x55)).All(v => v),
                    "Unqualified advanced Fresnel original native time.y operands");
                var camera = native.Where(i => i.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 4)).ToArray();
                Require(native.Length == 5 && camera.Length == 1 && camera[0].Opcode == Add,
                    "Advanced Fresnel requires the sole original native camera ADD");
                var operands = camera[0].Operands;
                Require(IsRegister(operands[0], Temp, 2) && operands[0].Components == 7
                    && IsRegister(operands[1], Input, 2) && operands[1].Selection == 1 && operands[1].Components == 0x24 && operands[1].Modifier == 1
                    && operands[2].Kind == Cb && operands[2].Selection == 1 && operands[2].Components == 0x24 && operands[2].Modifier == 0,
                    "Unqualified advanced Fresnel original camera-minus-world position operands");
                Require(shader.Instructions.Count(i => i.Opcode == 69) == 3
                    && shader.Instructions.Where(i => i.Opcode == 69).Select(i => Tuple.Create(i.Operands[2].Indices[0].Immediate, i.Operands[3].Indices[0].Immediate))
                        .SequenceEqual(new[] { Tuple.Create(0u, 2u), Tuple.Create(1u, 1u), Tuple.Create(2u, 0u) }),
                    "Unqualified advanced Fresnel original Texture2D/sampler sample sequence");
            }
            return changed;
        }

        private static void RequireAdvancedFresnelSignatures(Section[] sections, bool vertex)
        {
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            int[] inputMasks = vertex ? new[] { 15, 7, 15, 3 } : new[] { 15, 3, 15, 7, 7, 7, 15 };
            int[] used = vertex ? inputMasks : new[] { 0, 3, 7, 7, 7, 7, 11 };
            Require(inputs.Length == inputMasks.Length && inputs.Select((s, i) => s.Name == (vertex
                    ? new[] { "POSITION", "NORMAL", "TANGENT", "TEXCOORD" }[i] : i == 0 ? "SV_POSITION" : "TEXCOORD")
                && s.SemanticIndex == (!vertex && i > 0 ? i - 1 : 0) && s.SystemValue == (!vertex && i == 0 ? Position : 0)
                && s.ComponentType == 3 && s.Register == i && s.Mask == inputMasks[i] && s.UsedMask == used[i]).All(v => v),
                "Unqualified advanced Fresnel complete original input signatures");
            int[] masks = vertex ? new[] { 15, 3, 15, 7, 7, 7, 15 } : new[] { 15 };
            int[] unwritten = vertex ? new[] { 0, 12, 0, 8, 8, 8, 0 } : new[] { 0 };
            Require(outputs.Length == masks.Length && outputs.Select((s, i) => s.Name == (vertex ? i == 0 ? "SV_POSITION" : "TEXCOORD" : "SV_Target")
                && s.SemanticIndex == (vertex && i > 0 ? i - 1 : 0) && s.SystemValue == (vertex && i == 0 ? Position : 0)
                && s.ComponentType == 3 && s.Register == i && s.Mask == masks[i] && s.UsedMask == unwritten[i]).All(v => v),
                "Unqualified advanced Fresnel complete original output signatures");
        }

        private static StageConversionResult RewriteAdvancedFresnelCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var lastBuffer = shader.Instructions.Last(i => i.Opcode == DclCb);
            var declaration = lastBuffer.Words.ToArray(); declaration[0] |= 0x800;
            declaration[lastBuffer.Operands[0].Indices[0].WordOffset] = 3;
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
                        address[operand.Indices[0].WordOffset - operand.Start] = 3;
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
            converted.Report.InsertedInstructionCount++;
            converted.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
            converted.Report.UnchangedOriginalInstructionCount = originalCount - changed.Count;
            return new StageConversionResult(bytes, converted.Report, new string[0]);
        }
    }
}
