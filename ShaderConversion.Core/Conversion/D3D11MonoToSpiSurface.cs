using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Copies and retargets the bounded original surface layout without replacing its arithmetic.</summary>
        /// <param name="program">Complete original SM4 DXBC, copied immediately and not retained. Do not mutate it during the copy.</param>
        /// <param name="plan">Immutable original stage and bindings, independently proved against original metadata, envelopes and stage links.</param>
        /// <returns>Caller-owned bytes and report, or a typed rejection with no partial output.</returns>
        /// <exception cref="System.ArgumentNullException">Program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Vertex conversion preserves cb0/176, including original normal/tangent/bitangent arithmetic. Only VP rows17..20
        /// in cb1 become rows32..35 plus4*eye in the1056-byte native stereo group. Fragment conversion preserves cb0/48,
        /// cb1/144 and cb2/32 and adds native cb3/1056. Only original camera.xyz at cb1 row4 becomes cb3 row64+eye.
        /// Original time, material texture and calculations remain unchanged. All offsets above use16-byte rows.
        /// Source indices must be static with the exact observed reads and bounded straight-line opcode set.
        /// Existing container, instruction, register and temporary limits still apply. No alias, camera derivation,
        /// normal reconstruction, clock, native delivery or resolver fulfillment is supplied. The caller must prove
        /// source-equivalent values, complete native groups/padding, per-eye camera/VP alignment, time and draw lifetime,
        /// original keyword/instance selection and OPTIONS3 layer support before drawing. Preserve all original variants.
        /// Calls share no mutable state. Immutable plans can be shared concurrently; returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertSurface(byte[] program, MonoToSpiSurfacePlan plan)
        {
            if (program == null) throw new System.ArgumentNullException(nameof(program));
            if (plan == null) throw new System.ArgumentNullException(nameof(plan));
            try { return RewriteSurface((byte[])program.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteSurface(byte[] data, MonoToSpiSurfacePlan plan)
        {
            bool vertex = plan.Stage == 1;
            int[] sizes = vertex ? new[] { 11, 23 } : new[] { 3, 9, 2 };
            int[] declarations = vertex ? new[] { 7, 21 } : new[] { 3, 5, 2 };
            RequireValid(plan.Buffers.Count == sizes.Length && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(Enumerable.Range(0, sizes.Length)),
                "Surface MONO requires its complete distinct source slots");
            foreach (var b in plan.Buffers)
            {
                Require(b.Rows == sizes[b.Register], "Unsupported surface source buffer size");
                var masks = Enumerable.Range(0, b.Rows).Select(r => vertex
                    ? b.Register == 0 ? (r < 4 ? 15 : r < 7 ? 7 : 0) : r >= 17 && r <= 20 ? 15 : 0
                    : b.Register == 0 ? (r == 2 ? 15 : 0) : b.Register == 1 ? (r == 0 ? 2 : r == 4 ? 7 : 0) : 7);
                RequireValid(b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(masks), "Surface source masks differ from the bounded fields");
            }
            var stagePlan = new ProgramRetargetingPlan(plan.Stage, plan.Buffers,
                vertex ? new TextureSlot[0] : new[] { new TextureSlot(0, 3) }, vertex ? new int[0] : new[] { 0 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u), "Surface MONO requires SM4");
            Require(DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0 || !vertex && s.SystemValue == Position),
                "Surface MONO has an unsupported generated source input");
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1, "Surface MONO requires a single terminal return");
            var reads = new Dictionary<System.Tuple<uint, uint>, int>();
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var o = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x800) == 0 && o.Indices[1].Immediate == declarations[o.Indices[0].Immediate],
                        "Surface source declarations must retain their exact static prefixes");
                    if (vertex && o.Indices[0].Immediate == 1) changed.Add(instruction.Offset);
                }
                if (instruction.Opcode == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Surface texture requires its original default sampler");
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                int op = instruction.Opcode;
                Require(vertex ? op == Mov || op == Mul || op == Mad || op == Add || op == Dp3 || op == 68
                    : op == 14 || op == 65 || op == Add || op == Mad || op == 69 || op == Mul || op == 15 || op == 51
                        || op == 75 || op == Dp3 || op == 68 || op == 52 || op == 47 || op == 25 || op == Mov,
                    "Unsupported surface source arithmetic or control flow");
                foreach (var o in instruction.Operands)
                {
                    Require(o.Indices.All(i => i.Relative == null), "Surface source indices must be static");
                    if (o.Kind != Cb) continue;
                    int mask = o.Selection == 2 ? 1 << o.Components : 0;
                    if (o.Selection != 2)
                    {
                        Require(o.Selection == 1, "Unsupported surface source component selection");
                        int lanes = op == 15 ? 2 : op == Dp3 ? 3 : 4;
                        for (int lane = 0; lane < lanes; lane++)
                            if (op == 15 || op == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (o.Components >> (lane * 2) & 3);
                    }
                    var key = System.Tuple.Create(o.Indices[0].Immediate, o.Indices[1].Immediate);
                    reads.TryGetValue(key, out int previous); reads[key] = previous | mask;
                    if (key.Item1 == 1 && (vertex || key.Item2 == 4)) changed.Add(instruction.Offset);
                }
            }
            Require(plan.Buffers.All(b => Enumerable.Range(0, b.Rows).All(r =>
                (reads.TryGetValue(System.Tuple.Create((uint)b.Register, (uint)r), out int mask) ? mask : 0) == b.ReadableMasks[r])),
                "Surface source requires complete observed object, normal, VP, material, time and camera reads");
            return vertex ? RewriteMatrixAddresses(converted, 1, false, shader.Instructions.Length, changed)
                : RewriteSurfaceCamera(converted, shader.Instructions.Length, changed);
        }

        private static StageConversionResult RewriteSurfaceCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); var temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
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
            var report = converted.Report; report.InsertedInstructionCount++;
            report.ChangedOriginalInstructionOffsets = System.Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
            report.UnchangedOriginalInstructionCount = originalCount - changed.Count;
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
