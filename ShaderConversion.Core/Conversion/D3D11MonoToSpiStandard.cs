using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Appends SPI eye/layer mechanics and retargets only the qualified original Standard viewer camera/VP/V addresses.</summary>
        /// <param name="program">Complete original SM4 DXBC, copied immediately; never retained or modified.</param>
        /// <param name="plan">Immutable original bindings, independently qualified against exact source metadata, envelopes and stage links.</param>
        /// <returns>Caller-owned bytes/report, or a typed rejection with no partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Source buffer indices are static. All original instructions/resources pass the existing bounded validator.
        /// Only original VP rows17..20 become32..35+4*eye, or fragment V.z rows9..11 become16..18+4*eye;
        /// camera.xyz at source row4 becomes frame row64+eye. Frame declarations become66 rows. Row units are16 bytes.
        /// Original camera declarations and projection values remain unchanged. The caller must preserve every source
        /// word, original numeric/type/material ownership, paired-eye values, attachments, selection and pass/draw lifetime.
        /// Screen attenuation arrays require exact source-equivalent per-eye contents. OPTIONS3 layer support and native
        /// ABI delivery remain unfulfilled obligations; no shadow projection, value producer, scheduler or admission is supplied.
        /// Calls share no mutable state; immutable plans can be shared and returned arrays belong to the caller.
        /// </remarks>
        public static StageConversionResult ConvertStandard(byte[] program, MonoToSpiStandardPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteStandard((byte[])program.Clone(), plan, false); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        /// <summary>Retargets the independently qualified original 2019.3.2 linear-fog Standard viewer family.</summary>
        /// <param name="program">Complete original SM4 DXBC, copied immediately; never retained or modified.</param>
        /// <param name="plan">Immutable original bindings from the complete qualified 132-program/156-record owner.</param>
        /// <returns>Caller-owned bytes/report, or a typed rejection with no partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null, checked in that order.</exception>
        /// <remarks>
        /// Retains the original conversion's static-index, camera.xyz, VP and shadow-fade V.z proof.
        /// Paired camera groups may additionally read original projection near/far yz at row5; screen-only
        /// vertex projection x and all native values remain unchanged. Projection-only fragments retain
        /// their complete original camera group without adding camera.xyz/frame declarations. The caller
        /// must prove exact fog selectors, native fields/masks and vertex/pixel continuation against the
        /// pinned source; this method supplies no fog values, native producer, scheduling or admission.
        /// Ownership and concurrency match <see cref="ConvertStandard"/>.
        /// </remarks>
        public static StageConversionResult ConvertStandardLinearFog(byte[] program, MonoToSpiStandardPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return RewriteStandard((byte[])program.Clone(), plan, true); }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult RewriteStandard(byte[] data, MonoToSpiStandardPlan plan, bool linearFog)
        {
            var source = plan.Source; bool vertex = source.Stage == 1;
            Require(source.StereoInstancing && source.ForwardEye && source.EyeLocations.Count == 0 && source.StereoBuffer == null
                && source.StereoRows.Count == 0 && source.PerEyeScalarTail == null && source.ObjectInstancing == null
                && source.InstanceStage == null && source.SignedScalarInputRanges.Count == 0,
                "Standard MONO requires its separate static viewer plan");
            RequireValid(source.Buffers.All(b => b != null && b.ReadableMasks != null)
                && source.Buffers.Select(b => b.Register).OrderBy(r => r).SequenceEqual(Enumerable.Range(0, source.Buffers.Count)),
                "Standard requires complete contiguous original buffer slots/masks");
            Require(plan.CameraBuffer.HasValue == plan.FrameBuffer.HasValue && (!vertex || plan.CameraBuffer.HasValue)
                && (!plan.CameraBuffer.HasValue || plan.CameraBuffer != plan.FrameBuffer), "Standard requires paired distinct camera/frame slots");
            if (plan.CameraBuffer.HasValue)
            {
                var camera = source.Buffers.SingleOrDefault(b => b.Register == plan.CameraBuffer);
                var frame = source.Buffers.SingleOrDefault(b => b.Register == plan.FrameBuffer);
                RequireValid(camera != null && frame != null && camera.Rows == 9 && frame.Rows == 23,
                    "Standard camera/frame source sizes differ from the qualified ABI");
                RequireValid(camera.ReadableMasks.SequenceEqual(Enumerable.Range(0, 9).Select(r => r == 4 ? 7
                    : (vertex || linearFog) && r == 5 ? camera.ReadableMasks[5] : 0))
                    && (camera.ReadableMasks[5] == 0 || vertex && camera.ReadableMasks[5] == 1 || linearFog && camera.ReadableMasks[5] == 6),
                    "Standard source camera permits only xyz and the qualified projection sign");
                RequireValid(frame.ReadableMasks.SequenceEqual(Enumerable.Range(0, 23).Select(r => vertex
                    ? r >= 17 && r <= 20 ? 15 : 0 : r >= 9 && r <= 11 ? 4 : 0)),
                    "Standard source frame masks must contain exactly viewer VP or shadow-fade V.z");
            }
            var converted = D3D11ProgramRetargeter.Convert(data, source);
            if (!converted.Success) return converted;
            var sections = ParseContainer(data); var original = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(original.Version == (vertex ? 0x10040u : 0x40u), "Standard MONO viewer requires SM4");
            Require(DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0 || !vertex && s.SystemValue == Position),
                "Standard viewer does not admit original instance/generated inputs");
            Require(original.Instructions.Count(i => i.Opcode == Ret) == 1, "Standard requires one original terminal return");
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
            var frameReads = new Dictionary<uint, int>(); int cameraReads = 0;
            var fogReads = new Dictionary<int, int[]>();
            if (linearFog) foreach (var buffer in source.Buffers)
            {
                if (buffer.Rows == 2)
                {
                    Require(buffer.ReadableMasks.SequenceEqual(new[] { 7,12 }) || buffer.ReadableMasks.SequenceEqual(new[] { 0,12 })
                        || buffer.ReadableMasks.SequenceEqual(new[] { 7,0 }), "Standard linear fog requires exactly original color.rgb/factor.zw fields");
                    fogReads.Add(buffer.Register, new int[2]);
                }
                if (buffer.Rows == 9)
                {
                    Require(buffer.Register == plan.CameraBuffer || !vertex && !plan.FrameBuffer.HasValue
                        && buffer.ReadableMasks.SequenceEqual(Enumerable.Range(0,9).Select(r => r == 5 ? 6 : 0)),
                        "Standard projection-only fog camera requires exactly original near/far yz");
                    if (buffer.ReadableMasks[5] == 6) fogReads.Add(buffer.Register, new int[9]);
                }
            }
            foreach (var instruction in original.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    Require((instruction.Words[0] & 0x800) == 0, "Standard source declarations must retain static indexing");
                    if (instruction.Operands[0].Indices[0].Immediate == plan.FrameBuffer) changed.Add(instruction.Offset);
                }
                if (IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands)
                    Require(operand.Indices.All(i => i.Relative == null), "Standard original operand indices must be static");
                for (int i = 0; i < instruction.Operands.Length; i++)
                {
                    var operand = instruction.Operands[i]; if (operand.Kind != Cb) continue;
                    uint slot = operand.Indices[0].Immediate, row = operand.Indices[1].Immediate;
                    if (fogReads.TryGetValue((int)slot, out var reads)) reads[row] |= StandardReadMask(instruction, i, source);
                    if (slot == plan.CameraBuffer && row == 4)
                    { cameraReads |= StandardReadMask(instruction, i, source); changed.Add(instruction.Offset); }
                    if (slot == plan.FrameBuffer)
                    {
                        frameReads.TryGetValue(row, out int previous); frameReads[row] = previous | StandardReadMask(instruction, i, source);
                        changed.Add(instruction.Offset);
                    }
                }
            }
            foreach (var entry in fogReads)
            {
                var buffer = source.Buffers.Single(b => b.Register == entry.Key);
                Require(buffer.Rows == 9 ? entry.Value[5] == 6 : entry.Value.SequenceEqual(buffer.ReadableMasks),
                    "Standard linear fog requires all original projection.yz/color.rgb/factor.zw reads");
            }
            if (!plan.FrameBuffer.HasValue) return converted;
            Require(cameraReads == 7 && frameReads.Count == (vertex ? 4 : 3)
                && Enumerable.Range(vertex ? 17 : 9, vertex ? 4 : 3).All(r => frameReads.TryGetValue((uint)r, out int mask) && mask == (vertex ? 15 : 4)),
                "Standard requires all original viewer camera and VP/shadow-fade V component reads");
            return RewriteStandardAddresses(converted, plan, original, changed);
        }

        private static int StandardReadMask(Instruction instruction, int operandIndex, ProgramRetargetingPlan plan)
        {
            var operand = instruction.Operands[operandIndex];
            if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Unsupported Standard native component selection");
            int op = instruction.Opcode;
            int active = op == Switch || op == 3 || op == 13 || op == 31 ? 1 : op == 15 ? 3 : op == Dp3 ? 7
                : op == 17 ? 15 : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (op == 77 || op == Imul || op == Udiv) active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            if (op == 69 || op == 71 || op == 72 || op == SampleD || op == SampleB)
            {
                var texture = plan.Textures.Single(t => t.Register == instruction.Operands[2].Indices[0].Immediate);
                active = operandIndex == 1 || op == SampleD && operandIndex >= 4 ? texture.Dimension == 3 ? 3 : 7 : 1;
            }
            int mask = 0;
            for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (operand.Components >> (2 * lane) & 3);
            return mask;
        }

        private static StageConversionResult RewriteStandardAddresses(StageConversionResult converted, MonoToSpiStandardPlan plan,
            Shader original, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = original.Instructions.SingleOrDefault(i => i.Opcode == DclTemps)?.Suffix[0] ?? 0;
            var output = new List<Instruction>(); bool initialized = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == plan.FrameBuffer)
                {
                    var words = instruction.Words.ToArray(); words[0] |= 0x800;
                    words[instruction.Operands[0].Indices[1].WordOffset] = 66; output.Add(DecodeOwnedInstruction(words)); continue;
                }
                var replacements = new Dictionary<int, uint[]>();
                if (!IsDeclaration(instruction.Opcode)) foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    uint slot = operand.Indices[0].Immediate, row = operand.Indices[1].Immediate;
                    bool camera = slot == plan.CameraBuffer && row == 4, frame = slot == plan.FrameBuffer;
                    if (!camera && !frame) continue;
                    var words = operand.Words.ToList(); words[0] |= 3u << 25;
                    words[operand.Indices[0].WordOffset - operand.Start] = (uint)plan.FrameBuffer.Value;
                    words[operand.Indices[1].WordOffset - operand.Start] = camera ? 64 : plan.Source.Stage == 1 ? 32 + row - 17 : 16 + row - 9;
                    words.Add(camera ? 0x10000au : 0x10001au); words.Add(temporary); replacements.Add(operand.Start, words.ToArray());
                }
                if (replacements.Count == 0) output.Add(instruction);
                else
                {
                    var words = instruction.Words.Take(instruction.Operands[0].Start).ToList();
                    foreach (var operand in instruction.Operands) words.AddRange(replacements.TryGetValue(operand.Start, out var replacement) ? replacement : operand.Words);
                    words.AddRange(instruction.Suffix); words[0] = words[0] & 0x80ffffffu | (uint)words.Count << 24;
                    output.Add(DecodeOwnedInstruction(words.ToArray()));
                }
                if (!initialized && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                {
                    output.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100022u, temporary }, Register(Temp, temporary, false), new uint[] { 0x4001, 2 } }));
                    initialized = true;
                }
            }
            RequireValid(initialized, "Missing generated Standard eye initialization");
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var report = converted.Report; report.InsertedInstructionCount++;
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
            report.UnchangedOriginalInstructionCount = original.Instructions.Length - changed.Count;
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
