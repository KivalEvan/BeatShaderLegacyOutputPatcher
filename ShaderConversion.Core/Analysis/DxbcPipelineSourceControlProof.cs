using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Conditional source evidence only. Matching native bits, source draws and clipping remain unfulfilled.
    internal sealed class DxbcPipelineSourceControlProof
    {
        internal sealed class UniformExit
        {
            internal readonly int StageIndex, BranchOffset;
            internal readonly bool Nonzero, PositiveWClipping;
            internal readonly DxbcUniformClippedExitProof.GuardRead Guard;
            internal readonly IReadOnlyList<Instruction> Instructions;
            internal UniformExit(int stage, Instruction branch, IEnumerable<Instruction> instructions, bool clipping)
            { StageIndex = stage; BranchOffset = branch.Offset; Nonzero = (branch.Words[0] & 0x40000u) != 0;
                Guard = new DxbcUniformClippedExitProof.GuardRead(branch.Operands[0]);
                Instructions = Array.AsReadOnly(instructions.ToArray()); PositiveWClipping = clipping; }
        }
        internal readonly IReadOnlyList<UniformExit> UniformExits;
        internal DxbcPipelineSourceControlProof(IEnumerable<UniformExit> exits) => UniformExits = Array.AsReadOnly(exits.ToArray());

        internal static DxbcPipelineSourceControlProof Read(IReadOnlyList<byte[]> programs, IReadOnlyList<OriginalSpiPipelineStagePlan> plans)
        {
            Require(programs.Count == plans.Count && (plans.Select(p => p.Stage).SequenceEqual(new[] { 1, 0 })
                || plans.Select(p => p.Stage).SequenceEqual(new[] { 1, 2, 0 })),
                "Original source control proof requires complete VS/PS or VS/GS/PS topology");
            var exits = new List<UniformExit>();
            if (!plans[0].Stereo) return new DxbcPipelineSourceControlProof(exits);
            UniformExit vertex;
            try { vertex = ReadExit(programs[0], plans[0], 0, plans.Count == 2); }
            catch (UnsupportedProgramException e) when (e.Kind == ProgramRejectionKind.Unsupported)
            { return new DxbcPipelineSourceControlProof(exits); }
            if (plans.Count == 3)
            {
                var geometry = ReadExit(programs[1], plans[1], 1, false);
                Require(vertex.Nonzero == geometry.Nonzero && vertex.Guard.Row == geometry.Guard.Row
                    && vertex.Guard.Component == geometry.Guard.Component
                    && plans[0].Buffers.Single(b => b.Register == vertex.Guard.Register).Rows
                        == plans[1].Buffers.Single(b => b.Register == geometry.Guard.Register).Rows,
                    "Original source hidden partition requires matching guard sense and complete native extents/offsets");
                exits.Add(geometry);
            }
            exits.Insert(0, vertex); return new DxbcPipelineSourceControlProof(exits);
        }

        private static UniformExit ReadExit(byte[] bytes, OriginalSpiPipelineStagePlan plan, int stageIndex, bool clipping)
        {
            var decoded = DxbcOriginalPipelineFormat.Parse((byte[])bytes.Clone(), plan.Stage);
            var code = decoded.Shader.Instructions; int start = Array.FindIndex(code, i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode));
            Require(start >= 0, "Original source hidden exit lacks executable code"); var branch = code[start];
            Require(branch.Opcode == 31 && (branch.Words[0] == 0x0404001fu || branch.Words[0] == 0x0400001fu)
                && branch.Operands.Length == 1, "Original source hidden exit requires a leading direct scalar IF_Z/IF_NZ");
            var guard = branch.Operands[0];
            Require(guard.Kind == Cb && guard.Selection == 2 && guard.Components >= 0 && guard.Components < 4
                && guard.Modifier == 0 && guard.Indices.Length == 2 && guard.Indices.All(i => i.Relative == null),
                "Original source hidden guard must be one unchanged direct native scalar");
            var buffer = plan.Buffers.SingleOrDefault(b => b.Register == guard.Indices[0].Immediate);
            Require(buffer != null && buffer.ElementStrideRows == 0 && buffer.Register != plan.StereoBuffer
                && buffer.Register != plan.BaseBuffer && guard.Indices[1].Immediate < buffer.Rows
                && buffer.ReadableMasks != null && (buffer.ReadableMasks[(int)guard.Indices[1].Immediate] & 1 << guard.Components) != 0,
                "Original source hidden guard lacks its complete ordinary native field");
            var flow = DxbcStructuredControlFlow.Create(decoded.Shader); int end = flow.Ends[start];
            Require(end > start + 1 && code[end].Opcode == 21 && code[end - 1].Words.SequenceEqual(new[] { 0x0100003eu }),
                "Original source hidden arm requires an unconditional return followed by ENDIF");
            var written = new Dictionary<uint, int>(); var positions = new Dictionary<int, uint>();
            for (int at = start + 1; at < end - 1; at++)
            {
                var instruction = code[at];
                Require(plan.Stage == 1 && instruction.Opcode == Mov && (instruction.Words[0] & 0x00fff800u) == 0
                    && instruction.Operands.Length == 2, "Hidden geometry exit must return before any input read, output or EMIT");
                var target = instruction.Operands[0]; var literal = instruction.Operands[1];
                Require(IsRegister(target, Output) && target.Selection == 0 && target.Modifier == 0
                    && literal.Kind == Immediate32 && literal.Modifier == 0 && (literal.Literals.Length == 1 || literal.Literals.Length == 4),
                    "Hidden vertex exit requires only plain literal output writes");
                uint register = target.Indices[0].Immediate;
                int declared = decoded.Outputs.Where(o => o.Register == register).Aggregate(0, (mask, o) => mask | o.Mask);
                Require((target.Components & ~declared) == 0, "Hidden vertex write exceeds its original output declaration");
                written.TryGetValue(register, out int mask); written[register] = mask | target.Components;
                if (decoded.Outputs.Any(o => o.SystemValue == Position && o.Register == register))
                    for (int lane = 0; lane < 4; lane++) if ((target.Components & 1 << lane) != 0)
                        positions[lane] = literal.Literals[literal.Literals.Length == 1 ? 0 : lane];
            }
            if (plan.Stage == 1)
                Require(decoded.Outputs.All(o => written.TryGetValue(o.Register, out int mask) && (o.Mask & ~mask) == 0),
                    "Hidden vertex exit must retain complete definite original output bits");
            if (clipping)
            {
                var position = decoded.Outputs.Where(o => o.SystemValue == Position).ToArray();
                Require(position.Length == 1 && position[0].Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase)
                    && position[0].SemanticIndex == 0 && position[0].ComponentType == 3 && position[0].Mask == 15
                    && positions.Count == 4 && positions.Values.All(v => (v & 0x7f800000u) != 0x7f800000u) && positions[3] == 0,
                    "Final vertex hidden exit needs complete finite literal position with positive-zero W");
            }
            return new UniformExit(stageIndex, branch, code.Skip(start).Take(end - start + 1), clipping);
        }
    }
}
