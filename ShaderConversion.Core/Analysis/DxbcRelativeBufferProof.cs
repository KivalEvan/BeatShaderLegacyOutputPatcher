using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Integer address facts are proved over all CFG paths. The existing exact float
    // induction and explicit signed native-range contracts remain separate fallbacks.
    // The caller has already checked operands, declarations and structured control flow.
    internal static class DxbcRelativeBufferProof
    {
        internal static SignedScalarInputRange RequireReadable(Shader shader, DxbcStructuredControlFlow control, Instruction consumer, Operand buffer,
            uint declaredRows, IReadOnlyList<int> readableMasks, int readMask, IReadOnlyDictionary<ulong, SignedScalarInputRange> scalarRanges)
        {
            if (TryRequireReadable(shader, control, consumer, buffer, declaredRows, readableMasks, readMask, scalarRanges, out var range, out var reason))
                return range;
            throw new UnsupportedProgramException(reason);
        }

        internal static bool TryRequireReadable(Shader shader, DxbcStructuredControlFlow control, Instruction consumer, Operand buffer,
            uint declaredRows, IReadOnlyList<int> readableMasks, int readMask, IReadOnlyDictionary<ulong, SignedScalarInputRange> scalarRanges,
            out SignedScalarInputRange range, out string reason)
        {
            range = null;
            reason = null;
            // Existing callers report one explicit native range per read. Do not
            // silently consume or discard that precondition in the generic proof.
            if (scalarRanges.Count == 0)
            {
                if (control.AddressAnalysis == null) control.AddressAnalysis = new DxbcIntegerAddressAnalysis(shader, control);
                if (control.AddressAnalysis.TryReadable(consumer, buffer, declaredRows, readableMasks, readMask, out reason)) return true;
            }
            try
            {
                range = RequireInductionReadable(shader, control, consumer, buffer, declaredRows, readableMasks, readMask, scalarRanges);
                return true;
            }
            catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.Unsupported)
            {
                if (reason == null) reason = error.Message;
                return false;
            }
        }

        private static SignedScalarInputRange RequireInductionReadable(Shader shader, DxbcStructuredControlFlow control, Instruction consumer, Operand buffer,
            uint declaredRows, IReadOnlyList<int> readableMasks, int readMask, IReadOnlyDictionary<ulong, SignedScalarInputRange> scalarRanges)
        {
            var instructions = shader.Instructions;
            var use = Array.IndexOf(instructions, consumer);
            var start = control.EnclosingLoops[use];
            Require(start >= 0, "Native relative buffer read requires a bounded integer loop");
            var end = control.Ends[start];
            Require(start > 0 && end < instructions.Length && end - start >= 5 && use > start + 2 && use < end - 1,
                "Native relative buffer read is outside the guarded loop body");

            var counter = buffer.Indices[1].Relative;
            var initialize = instructions[start - 1];
            var compare = instructions[start + 1];
            var exit = instructions[start + 2];
            var increment = instructions[end - 1];
            // A direct FTOI of an exactly integer-valued float induction lane has
            // the same bounded rows. Prove the float loop separately; never infer
            // a range from the cast or from the declaration alone.
            if (instructions[use - 1].Opcode == 28 && WritesOnly(instructions[use - 1].Operands[0], counter))
            {
                RequireFloatInduction(shader, control, use, start, end, counter, buffer, declaredRows, readableMasks, readMask);
                return null;
            }
            uint first = 0, limit = 0;
            Require(initialize.Opcode == Mov && (initialize.Words[0] & 0x2000) == 0
                && WritesOnly(initialize.Operands[0], counter) && ScalarConstant(initialize.Operands[1], out first),
                "Native relative loop counter needs an immediate dominating integer initializer");
            SignedScalarInputRange range = null;
            if (compare.Opcode == 33 && ReadsCounter(compare.Operands[1], counter))
            {
                var bound = compare.Operands[2];
                if (bound.Kind == Cb && bound.Selection == 2 && bound.Modifier == 0
                    && bound.Indices[0].Relative == null && bound.Indices[1].Relative == null)
                    scalarRanges.TryGetValue((bound.Indices[0].Immediate * 4096UL + bound.Indices[1].Immediate) * 4 + (uint)bound.Components, out range);
            }
            if (range == null)
                Require(compare.Opcode == 33 && ReadsCounter(compare.Operands[1], counter)
                    && ScalarConstant(compare.Operands[2], out limit)
                    && first < limit && limit <= int.MaxValue,
                    "Native relative loop needs a nonnegative signed IGE constant bound");
            else
            {
                Require(first <= int.MaxValue && control.EnclosingLoops[start] < 0,
                    "Range-qualified loops require a nonnegative initializer and cannot be nested");
                // All negative/zero upper bounds skip a nonnegative initializer.
                // Only the greatest positive bound can enlarge the reachable rows.
                limit = (uint)Math.Max(0, range.Maximum);
            }
            var predicate = exit.Operands.Length == 1 ? exit.Operands[0] : null;
            Require(exit.Opcode == 3 && (exit.Words[0] & 0x40000) != 0
                && predicate != null && IsRegister(predicate, Temp) && predicate.Selection == 2 && predicate.Modifier == 0
                && WritesOnly(compare.Operands[0], predicate) && !WritesCounter(compare.Operands[0], counter),
                "Native relative loop needs an immediate breakc_nz on its bound comparison");
            Require(increment.Opcode == 30 && WritesOnly(increment.Operands[0], counter)
                && ReadsCounter(increment.Operands[1], counter)
                && ScalarConstant(increment.Operands[2], out var step) && step == 1,
                "Native relative loop needs a terminal integer increment of one");

            // No path may skip the guard or increment, enter midway, or alter the
            // induction lane. Unknown arithmetic (including casts) cannot define it.
            for (var index = start + 3; index < end - 1; index++)
            {
                var instruction = instructions[index];
                var opcode = instruction.Opcode;
                if (range != null && (opcode == 31 || opcode == 18 || opcode == 21))
                {
                    // Create already proves balanced IF/ELSE/ENDIF nesting. Both
                    // endpoints must stay before the unconditional increment.
                    var match = control.Ends[index];
                    Require(match >= start + 3 && match < end - 1,
                        "Range-qualified conditional crosses the guarded loop body");
                }
                else
                    Require(!IsDeclaration(opcode) && opcode != Break && opcode != Continue && opcode != 3 && opcode != 13
                        && opcode != 18 && opcode != 19 && opcode != 21 && opcode != 22 && opcode != 31 && opcode != 48 && opcode != Ret
                        && !DxbcStructuredControlFlow.IsSwitchToken(opcode),
                        range == null ? "Native relative loop body must have straight-line control flow" : "Range-qualified loop body has unsupported control flow");
                var destinations = DxbcStructuredControlFlow.DestinationCount(opcode);
                for (var destination = 0; destination < destinations; destination++)
                    Require(!WritesCounter(instruction.Operands[destination], counter),
                        "Native relative loop counter is clobbered in its body");
            }

            // The bound predicate may be reused after its adjacent breakc: it is
            // recomputed before every iteration. The induction lane may not be.
            if (range != null && limit <= first) return range;

            // IADD cannot overflow: the final increment reaches limit <= INT_MAX,
            // then IGE exits before any further read. Widen the row sum to reject
            // address wrap instead of treating it as an in-range native field.
            var firstRow = (ulong)buffer.Indices[1].Immediate + first;
            var lastRow = (ulong)buffer.Indices[1].Immediate + limit - 1;
            Require(lastRow < declaredRows && lastRow < (ulong)readableMasks.Count,
                "Native relative buffer read exceeds its declared rows");
            for (var row = firstRow; row <= lastRow; row++)
                Require((readMask & ~readableMasks[(int)row]) == 0,
                    "Native relative buffer read includes an unreported field or padding at row " + row);
            return range;
        }

        private static void RequireFloatInduction(Shader shader, DxbcStructuredControlFlow control,
            int use, int start, int end, Operand index, Operand buffer, uint declaredRows, IReadOnlyList<int> readableMasks, int readMask)
        {
            var instructions = shader.Instructions;
            var cast = instructions[use - 1];
            Require(cast.Operands.Length == 2 && (cast.Words[0] & 0x00fff800u) == 0
                && WritesOnly(cast.Operands[0], index) && IsRegister(cast.Operands[1], Temp)
                && cast.Operands[1].Selection == 2 && cast.Operands[1].Modifier == 0,
                "Relative float loop needs an adjacent unmodified scalar FTOI index");
            var counter = cast.Operands[1];
            Require(!WritesCounter(cast.Operands[0], counter), "Relative float loop cast overwrites its induction lane");
            var initialize = instructions[start - 1]; var compare = instructions[start + 1];
            var exit = instructions[start + 2]; var increment = instructions[end - 1];
            uint first = 0, limit = 0;
            Require(initialize.Opcode == Mov && (initialize.Words[0] & 0x00fff800u) == 0
                && WritesOnly(initialize.Operands[0], counter) && FloatInteger(initialize.Operands[1], out first),
                "Relative float loop needs an exact nonnegative integer-valued initializer");
            Require(compare.Opcode == 29 && (compare.Words[0] & 0x00fff800u) == 0
                && ReadsCounter(compare.Operands[1], counter) && FloatInteger(compare.Operands[2], out limit)
                && first < limit,
                "Relative float loop needs an exact increasing GE bound");
            var predicate = exit.Operands.Length == 1 ? exit.Operands[0] : null;
            Require(exit.Opcode == 3 && (exit.Words[0] & 0x40000) != 0 && predicate != null
                && IsRegister(predicate, Temp) && predicate.Selection == 2 && predicate.Modifier == 0
                && WritesOnly(compare.Operands[0], predicate) && !WritesCounter(compare.Operands[0], counter),
                "Relative float loop needs an adjacent breakc_nz bound guard");
            Require(increment.Opcode == 0 && (increment.Words[0] & 0x00fff800u) == 0
                && WritesOnly(increment.Operands[0], counter) && ReadsCounter(increment.Operands[1], counter)
                && FloatInteger(increment.Operands[2], out var step) && step == 1,
                "Relative float loop needs an exact terminal increment of one");
            for (int at = start + 3; at < end - 1; at++)
            {
                var instruction = instructions[at]; int opcode = instruction.Opcode;
                Require(!IsDeclaration(opcode) && opcode != Break && opcode != Continue && opcode != 3 && opcode != 13
                    && opcode != 18 && opcode != 19 && opcode != 21 && opcode != 22 && opcode != 31 && opcode != 48 && opcode != Ret
                    && !DxbcStructuredControlFlow.IsSwitchToken(opcode),
                    "Relative float loop body must preserve straight-line induction");
                foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(opcode)))
                    Require(!WritesCounter(destination, counter), "Relative float loop counter is clobbered");
            }
            // Every reached float is an exact integer in [first,limit), so FTOI
            // preserves it exactly and cannot overflow. ADD reaches limit exactly.
            ulong firstRow = buffer.Indices[1].Immediate + (ulong)first;
            ulong lastRow = buffer.Indices[1].Immediate + (ulong)limit - 1;
            Require(lastRow < declaredRows && lastRow < (ulong)readableMasks.Count,
                "Relative float loop read exceeds its declared rows");
            for (ulong row = firstRow; row <= lastRow; row++)
                Require((readMask & ~readableMasks[(int)row]) == 0,
                    "Relative float loop read includes unreported fields or padding");
        }

        private static bool FloatInteger(Operand operand, out uint value)
        {
            value = 0;
            if (!ScalarConstant(operand, out var bits)) return false;
            float number = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
            if (float.IsNaN(number) || number < 0 || number > 16777216 || number != Math.Floor(number)) return false;
            value = (uint)number; return true;
        }

        private static bool ScalarConstant(Operand operand, out uint value)
        {
            value = 0;
            if (operand.Kind != Immediate32 || operand.Modifier != 0 || operand.Literals.Length != 1) return false;
            value = operand.Literals[0];
            return true;
        }

        private static bool ReadsCounter(Operand operand, Operand counter)
        {
            return IsRegister(operand, Temp, counter.Indices[0].Immediate) && operand.Modifier == 0
                && operand.Selection == 2 && operand.Components == counter.Components;
        }

        private static bool WritesOnly(Operand destination, Operand scalar)
        {
            return WritesCounter(destination, scalar) && destination.Components == 1 << scalar.Components;
        }

        private static bool WritesCounter(Operand destination, Operand scalar)
        {
            return IsRegister(destination, Temp, scalar.Indices[0].Immediate) && destination.Selection == 0
                && (destination.Components & 1 << scalar.Components) != 0;
        }
    }
}
