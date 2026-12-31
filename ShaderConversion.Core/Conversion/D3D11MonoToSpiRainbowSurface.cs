using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Adds same-eye camera addressing to the bounded original SM4 rainbow surface fragment.</summary>
        /// <param name="program">Original fragment DXBC, copied immediately.</param>
        /// <param name="vertexProgram">Original paired vertex DXBC, copied immediately and validated by the unchanged surface vertex contract.</param>
        /// <param name="plan">Complete original fragment bindings independently proved against source metadata and envelopes.</param>
        /// <returns>Caller-owned converted bytes and final instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program, vertexProgram or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Only camera.xyz at cb0 row4 moves to added native cb2/1056 row64+eye. Native time.y, material values,
        /// original static declarations, all original arithmetic including FRC, and unconsumed words remain intact.
        /// The original paired vertex must retain Draw176, Frame368 and their exact object/normal/VP reads.
        /// Actual original vertex writes must cover every consumed fragment lane. The caller preserves all eight
        /// original vertex and four fragment selectors, proves every projected pair and supplies source-equivalent
        /// native camera/time/draw/VP values and same-eye layer delivery. No defaults, clock, reconstruction,
        /// replacement native group, instancing capability fulfillment or runtime admission is supplied.
        /// Calls share no mutable state. Do not mutate inputs during their copies; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertRainbowSurfaceFragment(byte[] program, byte[] vertexProgram,
            MonoToSpiRainbowSurfaceFragmentPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (vertexProgram == null) throw new ArgumentNullException(nameof(vertexProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteRainbowSurfaceFragment((byte[])program.Clone(), (byte[])vertexProgram.Clone(), plan); }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult RewriteRainbowSurfaceFragment(byte[] data, byte[] vertex,
            MonoToSpiRainbowSurfaceFragmentPlan plan)
        {
            int[] rows = { 9, 3 };
            var expected = rows.Select((length, slot) => new ConstantBufferSlot(slot, length,
                Enumerable.Range(0, length).Select(row => slot == 0 ? row == 0 ? 2 : row == 4 ? 7 : 0 : row == 2 ? 15 : 7))).ToArray();
            RequireValid(plan.Buffers.Count == 2 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(slot => slot).SequenceEqual(new[] { 0, 1 }),
                "Rainbow surface fragment requires complete distinct original slots");
            foreach (var buffer in plan.Buffers)
                Require(buffer.Rows == expected[buffer.Register].Rows && buffer.ReadableMasks != null
                    && buffer.ReadableMasks.SequenceEqual(expected[buffer.Register].ReadableMasks),
                    "Unqualified rainbow surface fragment lengths or masks");
            var vertexBuffers = new[]
            {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0))
            };
            // Reuse the unchanged vertex contract, including exact static prefixes,
            // original read closure and normal arithmetic; no vertex guard is widened.
            var vertexResult = RewriteSurface(vertex, new MonoToSpiSurfacePlan(1, vertexBuffers));
            if (!vertexResult.Success) return new StageConversionResult(null, null, vertexResult.Diagnostics.ToArray(), vertexResult.RejectionKind);
            var vertexPlan = new ProgramRetargetingPlan(1, vertexBuffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var fragmentPlan = new ProgramRetargetingPlan(0, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, data, fragmentPlan);
            if (!link.Success) return new StageConversionResult(null, null, link.Diagnostics.ToArray(), link.RejectionKind);
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            var vertexOutputs = DecodeSignature(ParseContainer(vertex).Single(section => section.Tag == "OSGN").Data);
            var fragmentOutputs = DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data);
            int[] masks = { 15, 3, 15, 7 }, unused = { 0, 12, 0, 8 };
            Require(vertexOutputs.Length == 4 && vertexOutputs.Select((output, index) => output.Name == (index == 0 ? "SV_POSITION" : "TEXCOORD")
                && output.SemanticIndex == (index == 0 ? 0 : index - 1) && output.SystemValue == (index == 0 ? Position : 0)
                && output.ComponentType == 3 && output.Register == index && output.Mask == masks[index] && output.UsedMask == unused[index]).All(match => match)
                && fragmentOutputs.Length == 1 && fragmentOutputs[0].Name == "SV_Target" && fragmentOutputs[0].SemanticIndex == 0
                && fragmentOutputs[0].SystemValue == 0 && fragmentOutputs[0].ComponentType == 3 && fragmentOutputs[0].Register == 0
                && fragmentOutputs[0].Mask == 15 && fragmentOutputs[0].UsedMask == 0,
                "Rainbow surface requires its complete original output signatures");
            Require(shader.Version == 0x40u, "Rainbow surface fragment requires original SM4");
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1 && shader.Instructions.Last().Opcode == Ret,
                "Rainbow surface fragment requires one terminal return");
            var reads = new Dictionary<Tuple<uint, uint>, int>(); var changed = new HashSet<int>();
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0
                        && operand.Indices[1].Immediate == (operand.Indices[0].Immediate == 0 ? 5 : 3),
                        "Rainbow surface fragment requires exact static declaration prefixes");
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                int opcode = instruction.Opcode;
                Require(opcode == Add || opcode == Dp3 || opcode == 25 || opcode == 26 || opcode == 47
                    || opcode == Mad || opcode == 52 || opcode == Mov || opcode == Mul || opcode == Rsq,
                    "Unsupported rainbow surface fragment arithmetic or control flow");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(index => index.Relative == null), "Rainbow surface fragment requires static source indices");
                    if (operand.Kind != Cb) continue;
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified rainbow surface fragment component selection");
                        for (int lane = 0; lane < (opcode == Dp3 ? 3 : 4); lane++)
                            if (opcode == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (key.Item1 == 0 && key.Item2 == 4) changed.Add(instruction.Offset);
                }
            }
            Require(expected.All(buffer => Enumerable.Range(0, buffer.Rows).All(row =>
                (reads.TryGetValue(Tuple.Create((uint)buffer.Register, (uint)row), out int mask) ? mask : 0) == buffer.ReadableMasks[row])),
                "Rainbow surface fragment requires complete original time, camera and material read closure");
            var converted = D3D11ProgramRetargeter.Convert(data, fragmentPlan);
            if (!converted.Success) return converted;
            foreach (int offset in converted.Report.ChangedOriginalInstructionOffsets) changed.Add(offset);
            converted = RewriteRainbowSurfaceCamera(converted, shader.Instructions.Length, changed);
            var validation = D3D11ProgramValidator.Validate(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
            RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                "Rainbow surface final instruction evidence differs from final DXBC");
            return converted;
        }

        private static StageConversionResult RewriteRainbowSurfaceCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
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
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 0 && operand.Indices[1].Immediate == 4)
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
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(offset => offset).ToArray());
            report.UnchangedOriginalInstructionCount = originalCount - changed.Count;
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
