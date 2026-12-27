using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // A source witness, never a native clipping or dispatch provider.
    internal static class DxbcUniformClippedExitProof
    {
        internal sealed class GuardRead
        {
            internal readonly int Register, Row, Component;
            internal GuardRead(Operand operand)
            { Register = (int)operand.Indices[0].Immediate; Row = (int)operand.Indices[1].Immediate; Component = operand.Components; }
        }

        internal sealed class Witness
        {
            internal readonly IReadOnlyList<GuardRead> GuardReads;
            internal readonly IReadOnlyList<Instruction> Instructions;
            internal readonly IReadOnlyList<int> RoutingWriteOffsets;
            internal readonly uint PositionRegister;
            internal Witness(IEnumerable<GuardRead> reads, IEnumerable<Instruction> instructions, IEnumerable<int> routing, uint position)
            { GuardReads = Array.AsReadOnly(reads.ToArray()); Instructions = Array.AsReadOnly(instructions.ToArray());
                RoutingWriteOffsets = Array.AsReadOnly(routing.ToArray()); PositionRegister = position; }
        }

        internal static Witness Read(byte[] bytes, Original2021StagePlan plan)
        {
            Require(plan.Stage == 1 && plan.Stereo, "Uniform clipped exit requires an original SPI vertex");
            var sections = ParseContainer(bytes); ValidateChecksum(bytes);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == 0x10040u || shader.Version == 0x10050u, "Uniform clipped exit requires an original SM4/SM5 vertex");
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            var positions = outputs.Where(o => o.SystemValue == Position).ToArray();
            Require(positions.Length == 1 && positions[0].Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase)
                && positions[0].SemanticIndex == 0 && positions[0].ComponentType == 3 && positions[0].Mask == 15,
                "Uniform clipped exit requires one complete Float32 position output");
            var code = shader.Instructions; int start = Array.FindIndex(code, i => !IsDeclaration(i.Opcode));
            Require(start >= 0, "Uniform clipped exit lacks executable code");
            int branch = start; Operand[] leaves;
            if (code[start].Opcode == 60)
            {
                var or = code[start];
                Require(or.Words[0] == 0x0900003cu && or.Operands.Length == 3
                    && IsRegister(or.Operands[0], Temp) && or.Operands[0].Selection == 0
                    && or.Operands[0].Components == 1 && or.Operands[0].Modifier == 0 && start + 1 < code.Length,
                    "Uniform clipped exit requires one plain scalar OR");
                branch++;
                var condition = code[branch];
                Require(condition.Operands.Length == 1 && IsRegister(condition.Operands[0], Temp, or.Operands[0].Indices[0].Immediate)
                    && condition.Operands[0].Selection == 2 && condition.Operands[0].Components == 0
                    && condition.Operands[0].Modifier == 0, "Uniform clipped exit does not test its unchanged scalar OR");
                leaves = or.Operands.Skip(1).ToArray();
            }
            else leaves = code[start].Operands;
            var guard = code[branch];
            Require(guard.Opcode == 31 && guard.Operands.Length == 1
                && (guard.Words[0] == (branch == start ? 0x0404001fu : 0x0304001fu)
                    || guard.Words[0] == (branch == start ? 0x0400001fu : 0x0300001fu)),
                "Uniform clipped exit requires a leading scalar IF_Z/IF_NZ");
            foreach (var leaf in leaves)
            {
                Require(leaf.Kind == Cb && leaf.Selection == 2 && leaf.Components >= 0 && leaf.Components < 4
                    && leaf.Modifier == 0 && leaf.Indices.Length == 2 && leaf.Indices.All(i => i.Relative == null),
                    "Uniform clipped exit guard is not a direct native scalar");
                var buffer = plan.Buffers.SingleOrDefault(b => b.Register == leaf.Indices[0].Immediate);
                Require(buffer != null && buffer.ElementStrideRows == 0
                    && buffer.Register != plan.StereoBuffer && buffer.Register != plan.BaseBuffer
                    && leaf.Indices[1].Immediate < buffer.Rows
                    && (buffer.ReadableMasks[(int)leaf.Indices[1].Immediate] & 1 << leaf.Components) != 0,
                    "Uniform clipped exit guard lacks an ordinary native scalar field");
            }
            var flow = DxbcStructuredControlFlow.Create(shader); int end = flow.Ends[branch];
            Require(end > branch + 2 && code[end].Opcode == 21 && code[end - 1].Words.SequenceEqual(new[] { 0x0100003eu }),
                "Uniform clipped exit requires an unconditional return followed by ENDIF");
            var position = positions[0]; var values = new uint?[4]; var routing = new List<int>();
            for (int index = branch + 1; index < end - 1; index++)
            {
                var instruction = code[index];
                Require(instruction.Opcode == Mov && (instruction.Words[0] & 0x00fff800u) == 0 && instruction.Operands.Length == 2,
                    "Uniform clipped exit arm must contain only plain literal output MOVs");
                var target = instruction.Operands[0]; var source = instruction.Operands[1];
                Require(IsRegister(target, Output) && target.Selection == 0 && target.Modifier == 0
                    && source.Kind == Immediate32 && source.Modifier == 0 && (source.Literals.Length == 1 || source.Literals.Length == 4),
                    "Uniform clipped exit contains a nonliteral output write");
                if (target.Indices[0].Immediate == position.Register)
                    for (int lane = 0; lane < 4; lane++) if ((target.Components & 1 << lane) != 0)
                        values[lane] = source.Literals[source.Literals.Length == 1 ? 0 : lane];
                if (outputs.Any(o => o.Register == target.Indices[0].Immediate && (o.Mask & target.Components) != 0
                    && (o.SystemValue == RenderTargetArrayIndex || o.SystemValue == 5
                        || o.SystemValue == 0 && o.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)))) routing.Add(instruction.Offset);
            }
            Require(values.All(v => v.HasValue && (v.Value & 0x7f800000u) != 0x7f800000u) && values[3] == 0u,
                "Uniform clipped exit must write complete finite literal position with positive-zero W");
            Require(routing.Count > 0, "Uniform clipped exit has no routing writes to qualify");
            // D3D11_RASTERIZER_DESC retains strict 0<w clipping even with Z clipping disabled.
            // Uniform entry leaves put every vertex of every primitive outside that half-space.
            return new Witness(leaves.Select(o => new GuardRead(o)), code.Skip(start).Take(end - start + 1), routing, position.Register);
        }
    }
}
