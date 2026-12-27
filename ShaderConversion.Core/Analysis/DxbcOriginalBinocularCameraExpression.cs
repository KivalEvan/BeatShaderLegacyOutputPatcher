using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Retains the authored two-eye expression, including its original floating-point rounding.
    // This authorizes only its exact read occurrences and supplies no eye or integer-index fact.
    internal static class DxbcOriginalBinocularCameraExpression
    {
        internal static HashSet<int> ReadOffsets(Shader shader, Original2021StagePlan plan)
        {
            var result = new HashSet<int>();
            foreach (var instruction in shader.Instructions)
                if (D3D11OriginalSpiPipelineSource.IsSymmetricCameraPositionAdd(instruction,
                    plan.StereoBuffer, plan.Buffers, plan.StereoBanks, plan.Textures)) result.Add(instruction.Offset);
            for (int index = 0; index + 6 < shader.Instructions.Length; index++)
                if (TryPairedMatrixSum(shader, index, plan))
                    foreach (var instruction in shader.Instructions.Skip(index).Take(6)) result.Add(instruction.Offset);
            if (!plan.StereoBuffer.HasValue) return result;
            var buffer = plan.Buffers.Single(b => b.Register == plan.StereoBuffer);
            for (int index = 0; index + 1 < shader.Instructions.Length; index++)
            {
                var difference = shader.Instructions[index]; var accumulation = shader.Instructions[index + 1];
                if (!IsCameraPositionMidpoint(difference, accumulation, buffer, plan.StereoBanks)) continue;
                result.Add(difference.Offset); result.Add(accumulation.Offset);
            }
            return result;
        }

        // UnityStereoGlobals stores the Float32 camera positions at byte offsets 1024 and 1040.
        private const uint FirstCameraPositionRow = 64, SecondCameraPositionRow = FirstCameraPositionRow + 1;
        private const int CameraPositionMask = 7;
        private const uint FloatHalf = 0x3f000000u;

        internal static bool IsCameraPositionMidpoint(Instruction difference, Instruction accumulation,
            Original2021Buffer buffer, IReadOnlyList<StereoRowMapping> banks)
        {
            if ((difference.Words[0] & 0x80ffffffu) != Add || difference.Operands.Length != 3
                || (accumulation.Words[0] & 0x80ffffffu) != Mad || accumulation.Operands.Length != 4
                || difference.Offset + difference.Words.Length != accumulation.Offset) return false;

            var destination = difference.Operands[0];
            var overwritten = accumulation.Operands[0];
            if (!IsRegister(destination, Temp) || destination.Selection != 0 || destination.Modifier != 0
                || !IsRegister(overwritten, Temp, destination.Indices[0].Immediate)
                || overwritten.Words[0] != destination.Words[0] || overwritten.Modifier != 0) return false;

            var first = difference.Operands[1]; var second = difference.Operands[2]; var basePosition = accumulation.Operands[3];
            if (!CameraOperand(first, buffer.Register, FirstCameraPositionRow, 1)
                || !CameraOperand(second, buffer.Register, SecondCameraPositionRow, 0)
                || !CameraOperand(basePosition, buffer.Register, FirstCameraPositionRow, 0)
                || first.Components != second.Components || first.Components != basePosition.Components) return false;

            var value = accumulation.Operands[1]; var scale = accumulation.Operands[2];
            if (!IsRegister(value, Temp, destination.Indices[0].Immediate) || value.Modifier != 0 || value.Selection != 1
                || scale.Kind != Immediate32 || scale.Modifier != 0 || scale.Literals.Length != 4) return false;

            int cameraMask = 0;
            for (int lane = 0; lane < 4; lane++)
            {
                bool written = (destination.Components & 1 << lane) != 0;
                if (scale.Literals[lane] != (written ? FloatHalf : 0u)) return false;
                if (!written) continue;
                if ((value.Components >> (2 * lane) & 3) != lane) return false;
                int component = 1 << (first.Components >> (2 * lane) & 3);
                if ((cameraMask & component) != 0) return false;
                cameraMask |= component;
            }
            if (cameraMask != CameraPositionMask || buffer.Rows <= SecondCameraPositionRow || buffer.ElementStrideRows != 0
                || buffer.PreserveOriginalView || buffer.ReadableMasks[(int)FirstCameraPositionRow] != CameraPositionMask
                || buffer.ReadableMasks[(int)SecondCameraPositionRow] != CameraPositionMask) return false;

            // The immediate MAD consumes and replaces all difference lanes in the same temp.
            // Structured control flow cannot enter between these two arithmetic instructions.
            // Preserve the ordered floating operations and both original camera values.
            for (int n = 0; n < banks.Count; n++)
            {
                var bank = banks[n];
                if (!bank.IdentityScaleOffset && bank.SourceRow == FirstCameraPositionRow
                    && bank.TargetRow == FirstCameraPositionRow && bank.RowCount == 2) return true;
            }
            return false;
        }

        private static bool CameraOperand(Operand operand, int register, uint row, int modifier)
            => operand.Kind == Cb && operand.Modifier == modifier && operand.Selection == 1
                && operand.Indices.Length == 2 && operand.Indices[0].Relative == null
                && operand.Indices[0].Immediate == register && operand.Indices[1].Relative == null
                && operand.Indices[1].Immediate == row;

        private sealed class Coefficient
        {
            internal int Kind, Lane, Version;
            internal uint Register;
            internal bool Same(Coefficient other) => Kind == other.Kind && Register == other.Register && Lane == other.Lane && Version == other.Version;
        }

        private sealed class MatrixTerm
        {
            internal StereoRowMapping Bank;
            internal int Eye, Column;
            internal int[] Rows, OperandPositions;
            internal Coefficient[] Coefficients;
        }

        private static bool TryPairedMatrixSum(Shader shader, int start, Original2021StagePlan plan)
        {
            if (!plan.StereoBuffer.HasValue || !plan.StereoBanks.Any(b => b.RowCount == 8)) return false;
            var code = shader.Instructions;
            var expected = new[] { Mul, Mad, Mad, Mul, Mad, Mad, Add };
            if (!expected.Select((op, n) => code[start + n].Opcode == op
                && (code[start + n].Words[0] & 0x00fff800u) == 0).All(v => v)) return false;
            var buffer = plan.Buffers.Single(b => b.Register == plan.StereoBuffer);
            var terms = new Dictionary<ulong, MatrixTerm>(); var versions = new Dictionary<ulong, int>();
            ulong Key(Operand operand, int lane) => operand.Indices[0].Immediate * 4UL + (uint)lane;
            int Lane(Operand operand, int lane) => operand.Selection == 2 ? operand.Components : operand.Components >> (2 * lane) & 3;
            int[] Lanes(Operand operand) => Enumerable.Range(0, 4).Where(lane => (operand.Components & 1 << lane) != 0).ToArray();
            bool Source(Operand operand, int kind) => IsRegister(operand, kind) && operand.Modifier == 0
                && (operand.Selection == 1 || operand.Selection == 2);
            MatrixTerm Value(Operand operand, int lane)
                => Source(operand, Temp) && terms.TryGetValue(Key(operand, Lane(operand, lane)), out var value) ? value : null;
            Coefficient ReadCoefficient(Operand operand, int lane)
            {
                if (!Source(operand, Temp) && !Source(operand, Input)) return null;
                int component = Lane(operand, lane); ulong key = Key(operand, component);
                if (operand.Kind == Temp && terms.ContainsKey(key)) return null;
                versions.TryGetValue(key, out int version);
                return new Coefficient { Kind = operand.Kind, Register = operand.Indices[0].Immediate, Lane = component,
                    Version = operand.Kind == Temp ? version : 0 };
            }
            bool Destination(Operand operand) => IsRegister(operand, Temp) && operand.Modifier == 0
                && operand.Selection == 0 && Lanes(operand).Length == 2;
            for (int step = 0; step < 6; step++)
            {
                var instruction = code[start + step]; int stage = step % 3, eye = step / 3;
                if (instruction.Operands.Length != (stage == 0 ? 3 : 4)) return false;
                var destination = instruction.Operands[0]; if (!Destination(destination)) return false;
                int[] cbPositions = new[] { 1, 2 }.Where(p => instruction.Operands[p].Kind == Cb).ToArray();
                if (cbPositions.Length != 1) return false;
                int cbPosition = cbPositions[0]; var cb = instruction.Operands[cbPosition]; var coefficient = instruction.Operands[3 - cbPosition];
                if (cb.Modifier != 0 || (cb.Selection != 1 && cb.Selection != 2) || cb.Indices.Length != 2
                    || cb.Indices.Any(i => i.Relative != null) || cb.Indices[0].Immediate != plan.StereoBuffer) return false;
                uint row = cb.Indices[1].Immediate;
                var bank = plan.StereoBanks.SingleOrDefault(b => b.RowCount == 8 && !b.IdentityScaleOffset && b.SourceRow == b.TargetRow
                    && row >= b.SourceRow && row < b.SourceRow + 8);
                if (bank == null || (row - bank.SourceRow) / 4 != eye) return false;
                int within = (int)(row - bank.SourceRow) % 4;
                var lanes = Lanes(destination); var produced = new List<MatrixTerm>();
                foreach (int lane in lanes)
                {
                    int column = Lane(cb, lane); uint first = (uint)(bank.SourceRow + within), second = first + 4;
                    if (second >= buffer.Rows || buffer.ElementStrideRows != 0 || buffer.PreserveOriginalView
                        || buffer.ReadableMasks[(int)first] != buffer.ReadableMasks[(int)second]
                        || (buffer.ReadableMasks[(int)first] & 1 << column) == 0) return false;
                    var value = ReadCoefficient(coefficient, lane); if (value == null) return false;
                    var previous = stage == 0 ? null : Value(instruction.Operands[3], lane);
                    if (stage != 0 && (previous == null || previous.Bank != bank || previous.Eye != eye || previous.Column != column
                        || previous.Rows.Length != stage || previous.Rows.Contains(within))) return false;
                    produced.Add(new MatrixTerm { Bank = bank, Eye = eye, Column = column,
                        Rows = (previous?.Rows ?? Array.Empty<int>()).Concat(new[] { within }).ToArray(),
                        OperandPositions = (previous?.OperandPositions ?? Array.Empty<int>()).Concat(new[] { cbPosition }).ToArray(),
                        Coefficients = (previous?.Coefficients ?? Array.Empty<Coefficient>()).Concat(new[] { value }).ToArray() });
                }
                if (produced[0].Column == produced[1].Column
                    || !produced[0].Coefficients.Last().Same(produced[1].Coefficients.Last())) return false;
                // All source lanes are read before any aliased destination changes its definition.
                for (int n = 0; n < lanes.Length; n++)
                { ulong key = Key(destination, lanes[n]); terms[key] = produced[n]; versions[key] = instruction.Offset; }
            }
            var sum = code[start + 6];
            if (sum.Operands.Length != 3 || !Destination(sum.Operands[0])) return false;
            var summedColumns = new HashSet<int>();
            foreach (int lane in Lanes(sum.Operands[0]))
            {
                var first = Value(sum.Operands[1], lane); var second = Value(sum.Operands[2], lane);
                if (first == null || second == null || first.Eye == second.Eye || first.Bank != second.Bank
                    || first.Column != second.Column || first.Rows.Length != 3 || second.Rows.Length != 3
                    || !first.Rows.SequenceEqual(second.Rows) || !first.OperandPositions.SequenceEqual(second.OperandPositions)
                    || !first.Coefficients.Zip(second.Coefficients, (a, b) => a.Same(b)).All(v => v)) return false;
                if (!summedColumns.Add(first.Column)) return false;
            }
            foreach (int lane in Lanes(sum.Operands[0])) terms.Remove(Key(sum.Operands[0], lane));
            // Packed temps may retain stale single-eye bits. Every reachable path must kill each
            // such definition before any read. Cycles and exit-before-kill remain unproved.
            var flow = DxbcStructuredControlFlow.Create(shader);
            return terms.Keys.All(DiesUnread);

            bool DiesUnread(ulong key)
            {
                uint register = (uint)(key / 4); int lane = (int)(key % 4);
                var marks = new Dictionary<int, byte>(); var pending = new Stack<Tuple<int, bool>>();
                pending.Push(Tuple.Create(start + 7, false));
                while (pending.Count != 0)
                {
                    var next = pending.Pop(); int at = next.Item1;
                    if (next.Item2) { marks[at] = 2; continue; }
                    if (marks.TryGetValue(at, out byte mark)) { if (mark == 1) return false; continue; }
                    if (at >= code.Length) return false;
                    var instruction = code[at]; int destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    if (IsDeclaration(instruction.Opcode) || instruction.Operands.Any(o => o.Indices.Any(i => i.Relative != null))) return false;
                    for (int position = destinations; position < instruction.Operands.Length; position++)
                    {
                        var operand = instruction.Operands[position]; if (!IsRegister(operand, Temp, register)) continue;
                        if ((D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, plan.Textures) & 1 << lane) != 0) return false;
                    }
                    if (instruction.Operands.Take(destinations).Any(o => IsRegister(o, Temp, register) && (o.Components & 1 << lane) != 0))
                    { marks[at] = 2; continue; }
                    if (flow.Successors[at].Length == 0) return false;
                    marks[at] = 1; pending.Push(Tuple.Create(at, true));
                    foreach (int successor in flow.Successors[at]) pending.Push(Tuple.Create(successor, false));
                }
                return true;
            }
        }
    }
}
