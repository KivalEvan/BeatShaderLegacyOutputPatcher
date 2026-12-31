using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Translates a metadata-proved, straight-line MONO vertex program to the pinned URP 17.3 SPI buffer ABI.</summary>
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Copies original DXBC and adds instance parity, layer output, and per-eye VP indexing without replacing arithmetic.</summary>
        /// <param name="program">Complete original SM4.0/SM5.0 vertex DXBC; not modified or retained.</param>
        /// <param name="plan">Bindings proved from the original source metadata, not shader names or bytecode hashes.</param>
        /// <returns>Caller-owned converted bytes and original-instruction evidence, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>
        /// Only MOV, MUL, MAD and ADD arithmetic with static source-buffer reads is admitted. The original VP register is
        /// repurposed, not allocated anew: bind UnityStereoViewBuffer (1056 bytes), with unity_StereoMatrixVP[2] at byte 512,
        /// at that slot. Preserve the native UnityPerDraw binding and every original program. Append a separate SPI variant;
        /// do not relabel the original MONO variant. Native metadata selection, binding and rendered parity remain caller
        /// obligations. Vertex layer output requires the reported D3D11 OPTIONS3 capability. Concurrent calls are independent.
        /// </remarks>
        public static StageConversionResult Convert(byte[] program, MonoToSpiVertexPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return Rewrite((byte[])program.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult Rewrite(byte[] data, MonoToSpiVertexPlan plan)
        {
            RequireValid(plan.Buffers.Count == 2 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).Distinct().Count() == 2
                && plan.ObjectToWorldBuffer != plan.ViewProjectionBuffer, "MONO-to-SPI requires two distinct metadata buffer slots");
            var perDraw = plan.Buffers.SingleOrDefault(b => b.Register == plan.ObjectToWorldBuffer);
            var perFrame = plan.Buffers.SingleOrDefault(b => b.Register == plan.ViewProjectionBuffer);
            RequireValid(perDraw != null && perFrame != null, "Missing MONO-to-SPI semantic buffer slot");
            Require((perDraw.Rows == 10 || perDraw.Rows == 11) && perFrame.Rows == 23,
                "Unsupported MONO-to-SPI source buffer sizes");
            RequireMasks(perDraw, 0);
            RequireMasks(perFrame, 17);

            // Reuse the established declaration, component-read and signature validator and
            // its exact eye/layer insertion. No SPS behavior or shared rewrite path changes.
            var stagePlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;

            var originalSections = ParseContainer(data);
            var original = DecodeShader(DxbcProgramModel.ShaderSection(originalSections).Data);
            Require(DecodeSignature(originalSections.Single(s => s.Tag == "ISGN").Data).All(e => e.SystemValue == 0),
                "MONO-to-SPI does not admit draw-generated input semantics");
            Require(original.Instructions.Count(i => i.Opcode == Ret) == 1,
                "MONO-to-SPI requires one terminal return");
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            var readRows = new HashSet<Tuple<uint, uint>>();
            foreach (var instruction in original.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    Require((instruction.Words[0] & 0x800) == 0, "MONO-to-SPI source buffers must be statically indexed");
                    if (instruction.Operands[0].Indices[0].Immediate == plan.ViewProjectionBuffer) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                Require(instruction.Opcode == Mov || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add,
                    "MONO-to-SPI only supports straight-line MOV/MUL/MAD/ADD arithmetic");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(i => i.Relative == null), "Relative MONO-to-SPI source indexing is unsupported");
                    if (operand.Kind != Cb) continue;
                    readRows.Add(Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate));
                    if (operand.Indices[0].Immediate == plan.ViewProjectionBuffer) changed.Add(instruction.Offset);
                }
            }
            Require(Enumerable.Range(0, 4).All(row => readRows.Contains(Tuple.Create((uint)plan.ObjectToWorldBuffer, (uint)row))
                && readRows.Contains(Tuple.Create((uint)plan.ViewProjectionBuffer, (uint)(17 + row)))),
                "MONO-to-SPI requires all four rows of both source matrices");

            return RewriteMatrixAddresses(converted, plan.ViewProjectionBuffer, false, original.Instructions.Length, changed);
        }

        /// <summary>Appends SPI eye/layer mechanics and distinct per-eye V/VP addresses to a bounded original SM4 particle vertex program.</summary>
        /// <param name="program">Complete original DXBC, copied before validation and not retained. Do not mutate it during the copy.</param>
        /// <param name="plan">Immutable exact plain/soft source layout, independently proved against original metadata and envelope bindings.</param>
        /// <returns>Caller-owned converted bytes and instruction evidence, or a typed rejection with no partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Only static MOV/MUL/MAD/ADD source arithmetic with full object/VP row coverage is supported.
        /// Soft programs must read exactly the four V.z columns and projection x. Material and camera groups pass through unchanged.
        /// The frame slot becomes the native 1056-byte UnityStereoViewBuffer: VP[2] at byte 512 and soft V[2] at byte 256,
        /// each matrix at 64-byte eye stride. No V-from-VP inference, transpose, alias or value producer is supplied.
        /// Preserve original variants and all source words/padding/lifetimes. The caller must prove paired stage links,
        /// source-equivalent native values, both-eye camera-scalar equality, depth delivery, and OPTIONS3 layer support before drawing.
        /// Conversion does not grant runtime admission. Malformed layouts, unsupported reads and resource limits retain typed rejections.
        /// Calls share no mutable state; the caller owns returned arrays and must not mutate source bytes while they are copied.
        /// </remarks>
        public static StageConversionResult ConvertParticle(byte[] program, MonoToSpiParticleVertexPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteParticle((byte[])program.Clone(), plan); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteParticle(byte[] data, MonoToSpiParticleVertexPlan plan)
        {
            int count = plan.SoftParticles ? 4 : 3;
            RequireValid(plan.Buffers.Count == count && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(Enumerable.Range(0, count)),
                "Particle MONO requires its complete distinct metadata slots");
            foreach (var buffer in plan.Buffers)
            {
                int rows = buffer.Register == 0 ? 6 : buffer.Register == plan.ObjectToWorldBuffer ? 11
                    : buffer.Register == plan.ViewProjectionBuffer ? 23 : 9;
                Require(buffer.Rows == rows, "Unsupported particle MONO source buffer size");
                var masks = Enumerable.Range(0, rows).Select(r => buffer.Register == 0 ? (r == 2 || r == 4 ? 15 : 0)
                    : buffer.Register == plan.ObjectToWorldBuffer ? (r < 4 ? 15 : 0)
                    : buffer.Register == plan.ViewProjectionBuffer ? (r >= 17 && r <= 20 ? 15 : plan.SoftParticles && r >= 9 && r <= 12 ? 4 : 0)
                    : r == 5 ? 1 : 0);
                RequireValid(buffer.ReadableMasks != null && buffer.ReadableMasks.SequenceEqual(masks),
                    "Particle MONO masks must match the measured fields and exclude all other reads");
            }
            var stagePlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            var converted = D3D11ProgramRetargeter.Convert(data, stagePlan);
            if (!converted.Success) return converted;
            var sections = ParseContainer(data); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x10040 && DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(e => e.SystemValue == 0),
                "Particle MONO requires SM4 vertex input without draw-generated semantics");
            Require(shader.Instructions.Count(i => i.Opcode == Ret) == 1, "Particle MONO requires one terminal return");
            var reads = new Dictionary<Tuple<uint, uint>, int>();
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    Require((instruction.Words[0] & 0x800) == 0, "Particle MONO source buffers must be statically indexed");
                    if (instruction.Operands[0].Indices[0].Immediate == plan.ViewProjectionBuffer) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                Require(instruction.Opcode == Mov || instruction.Opcode == Mul || instruction.Opcode == Mad || instruction.Opcode == Add,
                    "Particle MONO only supports straight-line MOV/MUL/MAD/ADD arithmetic");
                foreach (var operand in instruction.Operands)
                {
                    Require(operand.Indices.All(i => i.Relative == null), "Relative particle MONO source indexing is unsupported");
                    if (operand.Kind != Cb) continue;
                    int mask = 0;
                    if (operand.Selection == 2) mask = 1 << operand.Components;
                    else
                    {
                        Require(operand.Selection == 1, "Unsupported particle source component selection");
                        for (int lane = 0; lane < 4; lane++)
                            if ((instruction.Operands[0].Components & 1 << lane) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    var key = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    reads.TryGetValue(key, out var previous); reads[key] = previous | mask;
                    if (key.Item1 == plan.ViewProjectionBuffer) changed.Add(instruction.Offset);
                }
            }
            // All nonzero masks are observed source reads, not permission for optional new fields.
            Require(plan.Buffers.All(b => Enumerable.Range(0, b.Rows).All(r =>
                (reads.TryGetValue(Tuple.Create((uint)b.Register, (uint)r), out var mask) ? mask : 0) == b.ReadableMasks[r])),
                "Particle MONO requires complete original material, object, VP and soft V.z/projection.x read coverage");
            return RewriteMatrixAddresses(converted, plan.ViewProjectionBuffer, plan.SoftParticles, shader.Instructions.Length, changed);
        }

        private static StageConversionResult RewriteMatrixAddresses(StageConversionResult converted, int frameSlot, bool viewMatrix,
            int originalInstructionCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program);
            var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data);
            // The shared retargeter allocates one fresh temporary. Keep parity in x
            // for the layer write and use its otherwise-unused y for eye * 4.
            var temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var rewritten = new List<Instruction>();
            var inserted = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == frameSlot)
                {
                    var words = instruction.Words.ToArray();
                    words[0] |= 0x800;
                    words[instruction.Operands[0].Indices[1].WordOffset] = (uint)StereoTargetLayout.Urp17_3.BufferVectorCount;
                    rewritten.Add(DecodeOwnedInstruction(words));
                    continue;
                }
                var replacements = new Dictionary<int, uint[]>();
                if (!IsDeclaration(instruction.Opcode))
                    foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb && o.Indices[0].Immediate == frameSlot))
                    {
                        var words = operand.Words.ToList();
                        words[0] |= 3u << 25; // immediate row + relative scalar temporary
                        var row = operand.Indices[1].Immediate;
                        words[operand.Indices[1].WordOffset - operand.Start] = viewMatrix && row >= 9 && row <= 12
                            ? 16 + row - 9 : checked((uint)(StereoTargetLayout.Urp17_3.ViewProjectionRow + row - 17));
                        words.Add(0x10001a); words.Add(temporary); // rN.y
                        replacements.Add(operand.Start, words.ToArray());
                    }
                if (replacements.Count == 0) rewritten.Add(instruction);
                else
                {
                    var words = new List<uint> { instruction.Words[0] };
                    foreach (var operand in instruction.Operands)
                        words.AddRange(replacements.TryGetValue(operand.Start, out var replacement) ? replacement : operand.Words);
                    words.AddRange(instruction.Suffix);
                    words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                    rewritten.Add(DecodeOwnedInstruction(words.ToArray()));
                }
                if (!inserted && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                {
                    rewritten.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100022, temporary },
                        Register(Temp, temporary, false), new uint[] { 0x4001, 2 } }));
                    inserted = true;
                }
            }
            RequireValid(inserted, "Missing generated instance parity initialization");
            var result = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, rewritten)) : s).ToArray());
            var report = converted.Report;
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(offset => offset).ToArray());
            report.UnchangedOriginalInstructionCount = originalInstructionCount - changed.Count;
            report.InsertedInstructionCount++;
            return new StageConversionResult(result, report, new string[0]);
        }

        private static void RequireMasks(ConstantBufferSlot buffer, int matrixRow)
        {
            RequireValid(buffer.ReadableMasks != null && buffer.ReadableMasks.SequenceEqual(
                Enumerable.Range(0, buffer.Rows).Select(row => row >= matrixRow && row < matrixRow + 4 ? 15 : 0)),
                "MONO-to-SPI readable masks must prove exactly the declared matrix and exclude padding");
        }
    }
}
