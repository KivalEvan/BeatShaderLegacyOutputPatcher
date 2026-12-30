using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Two exact UInt32 evaluations of an eye-derived index, not a range interpreter.
    // The caller has validated declarations, operands and structured control flow.
    internal static class DxbcStereoIndexProof
    {
        private readonly struct EyeValues
        {
            internal readonly uint Zero, One;
            internal EyeValues(uint zero, uint one) { Zero = zero; One = one; }
        }

        internal static void RequireReadable(Shader shader, DxbcStructuredControlFlow control, ProgramRetargetingPlan plan,
            Dictionary<uint, Tuple<uint, bool>> declarations, List<Tuple<Instruction, Operand, int>> reads, bool doubleWide = false)
        {
            if (reads.Count == 0) return;
            Require(plan.StereoInstancing, "A MONO plan cannot request stereo operand edits");
            Require(plan.StereoRows.All(r => (ulong)r.SourceRow + (uint)r.RowCount <= 4096
                && (r.IdentityScaleOffset || (ulong)r.TargetRow + (uint)r.RowCount <= 66)), "Invalid stereo semantic bank extent");
            Require(plan.StereoRows.SelectMany(r => Enumerable.Range(r.SourceRow, r.RowCount)).Distinct().Count() == plan.StereoRows.Sum(r => r.RowCount),
                "Overlapping stereo semantic banks");
            var values = new Dictionary<ulong, EyeValues>();
            var produced = new EyeValues?[4];
            var hasSwitch = shader.Instructions.Any(i => i.Opcode == Switch);
            Dictionary<ulong, EyeValues>[] reaching = null;
            bool reachingAttempted = false;
            var cursor = 0; var controlDepth = 0;
            for (var instructionIndex = 0; instructionIndex < shader.Instructions.Length; instructionIndex++)
            {
                var instruction = shader.Instructions[instructionIndex];
                if (IsDeclaration(instruction.Opcode)) continue;
                // Consume old lane values before any destination invalidates them.
                while (cursor < reads.Count && reads[cursor].Item1 == instruction)
                {
                    var read = reads[cursor++]; var operand = read.Item2;
                    var row = operand.Indices[1].Immediate;
                    var mapping = plan.StereoRows.SingleOrDefault(r => row >= r.SourceRow && row < r.SourceRow + r.RowCount);
                    Require(mapping != null, "Stereo read is outside a declared semantic bank: row " + row);
                    var relative = operand.Indices[1].Relative;
                    var index = relative == null ? new EyeValues(0, 0) : Read(relative, 0, plan, values);
                    var legacyFailure = relative != null && hasSwitch
                        ? "SWITCH relative stereo read requires a direct eye index before control starts, inside its original bank and declaration"
                        : (operand.Words[0] >> 25 & 7) == 2 ? "Pure-relative stereo row requires a preserved zero-base eye-indexed matrix bank" : null;
                    if (!index.HasValue && relative != null && !hasSwitch)
                    {
                        if (!reachingAttempted)
                        {
                            reachingAttempted = true;
                            reaching = AcyclicValues(shader, control, plan);
                        }
                        if (reaching != null && reaching[instructionIndex] != null)
                            index = Read(relative, 0, plan, reaching[instructionIndex]);
                    }
                    Require(index.HasValue, legacyFailure ?? "Relative stereo read requires a proved straight-line eye index");
                    if (doubleWide && (operand.Words[0] >> 25 & 7) == 2)
                        Require(row == 0 && mapping.SourceRow == 0 && mapping.TargetRow == 0 && !mapping.IdentityScaleOffset &&
                            mapping.RowCount == 8 && index.Value.Zero == 0 && index.Value.One == 4,
                            "Packed relative matrix must start at the current eye");
                    if (doubleWide && mapping.IdentityScaleOffset)
                        Require(row == mapping.SourceRow && index.Value.Zero == 0 && index.Value.One == 1,
                            "Packed viewport must use the current physical eye");
                    var buffer = plan.Buffers.Single(b => b.Register == operand.Indices[0].Immediate);
                    CheckRow(row, index.Value.Zero, mapping, declarations[(uint)buffer.Register].Item1, buffer.ReadableMasks, read.Item3, legacyFailure);
                    CheckRow(row, index.Value.One, mapping, declarations[(uint)buffer.Register].Item1, buffer.ReadableMasks, read.Item3, legacyFailure);
                }

                var opcode = instruction.Opcode;
                if (opcode == 31 || opcode == 48 || opcode == Switch)
                {
                    // Only loops can revisit an earlier read. Invalidate all lanes
                    // written by the body before its first read, including nested loops.
                    // Retain the stricter whole-block rule for shaders with SWITCH.
                    if (hasSwitch ? controlDepth == 0 : opcode == 48 && control.EnclosingLoops[instructionIndex] < 0)
                        for (var nested = instructionIndex + 1; nested < control.Ends[instructionIndex]; nested++)
                            ApplyWrites(shader.Instructions[nested], values, null);
                    controlDepth++;
                }
                else if (opcode == 21 || opcode == 22 || opcode == EndSwitch) controlDepth--;
                else if (opcode == Ret && controlDepth == 0) values.Clear();
                // An IF may reuse an incoming lane up to its first possible write.
                // Forget writes from either arm without learning local definitions.
                if (controlDepth == 0) UpdateValues(instruction, plan, values, produced);
                else if (!hasSwitch && control.EnclosingLoops[instructionIndex] < 0)
                    ApplyWrites(instruction, values, null);
            }
        }

        private static void UpdateValues(Instruction instruction, ProgramRetargetingPlan plan,
            Dictionary<ulong, EyeValues> values, EyeValues?[] produced)
        {
            int opcode = instruction.Opcode;
            Array.Clear(produced, 0, produced.Length);
            if ((opcode == Mov || opcode == Ishl) && (instruction.Words[0] & 0x2000) == 0)
            {
                var destination = instruction.Operands[0];
                if (IsRegister(destination, Temp))
                    for (var lane = 0; lane < 4; lane++)
                    {
                        if ((destination.Components & (1 << lane)) == 0) continue;
                        var source = Read(instruction.Operands[1], lane, plan, values);
                        if (!source.HasValue) continue;
                        if (opcode == Mov) produced[lane] = source;
                        else
                        {
                            var shift = instruction.Operands[2];
                            if (shift.Kind != Immediate32 || shift.Modifier != 0 || shift.Literals.Length != 1) continue;
                            // DXBC uses the low five shift bits and discards shifted-out bits.
                            var count = (int)(shift.Literals[0] & 31);
                            produced[lane] = new EyeValues(source.Value.Zero << count, source.Value.One << count);
                        }
                    }
            }
            ApplyWrites(instruction, values, produced);
        }

        private static void ApplyWrites(Instruction instruction, Dictionary<ulong, EyeValues> values, EyeValues?[] produced)
        {
            var destinations = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
            for (var destinationIndex = 0; destinationIndex < destinations; destinationIndex++)
            {
                var destination = instruction.Operands[destinationIndex];
                if (!IsRegister(destination, Temp)) continue;
                for (var lane = 0; lane < 4; lane++)
                    if ((destination.Components & (1 << lane)) != 0)
                    {
                        var key = destination.Indices[0].Immediate * 4UL + (uint)lane;
                        if (destinationIndex == 0 && produced != null && produced[lane].HasValue) values[key] = produced[lane].Value;
                        else values.Remove(key);
                    }
            }
        }

        // Facts are exact functions of the actual adapted eye word at E=0 and E=1.
        // Unknown branch conditions enter both arms; a join keeps identical facts
        // from every reachable predecessor. No interval or field-name bound is used.
        private static Dictionary<ulong, EyeValues>[] AcyclicValues(Shader shader, DxbcStructuredControlFlow control,
            ProgramRetargetingPlan plan)
        {
            int count = shader.Instructions.Length;
            for (int index = 0; index < count; index++)
                if (DxbcStructuredControlFlow.IsSwitchToken(shader.Instructions[index].Opcode)
                    || control.Successors[index].Any(target => target <= index)) return null;
            long work = (long)count + 1;
            Charge(0);
            var before = new Dictionary<ulong, EyeValues>[count + 1];
            before[0] = new Dictionary<ulong, EyeValues>();
            var produced = new EyeValues?[4];
            for (int index = 0; index < count; index++)
            {
                var state = before[index];
                if (state == null) continue;
                var instruction = shader.Instructions[index];
                var after = state;
                if (!IsDeclaration(instruction.Opcode) && instruction.Operands
                    .Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Any(destination => IsRegister(destination, Temp)))
                {
                    Charge(1 + state.Count);
                    after = new Dictionary<ulong, EyeValues>(state);
                    UpdateValues(instruction, plan, after, produced);
                }
                foreach (int target in control.Successors[index])
                {
                    var previous = before[target];
                    if (previous == null) { before[target] = after; continue; }
                    Charge(previous.Count);
                    Dictionary<ulong, EyeValues> intersection = null;
                    foreach (var pair in previous)
                        if (!after.TryGetValue(pair.Key, out var value)
                            || pair.Value.Zero != value.Zero || pair.Value.One != value.One)
                        {
                            if (intersection == null)
                            {
                                Charge(1 + previous.Count);
                                intersection = new Dictionary<ulong, EyeValues>(previous);
                            }
                            intersection.Remove(pair.Key);
                        }
                    if (intersection != null) before[target] = intersection;
                }
            }
            return before;

            void Charge(int amount)
            {
                work += amount;
                RequireLimit(work <= DxbcStructuredControlFlow.MaximumAcyclicStateWork,
                    "Acyclic stereo eye proof exceeds its bounded state/fact work budget");
            }
        }

        private static EyeValues? Read(Operand operand, int lane, ProgramRetargetingPlan plan, Dictionary<ulong, EyeValues> values)
        {
            if (operand.Modifier != 0) return null;
            if (IsRegister(operand, Temp))
            {
                var component = operand.Selection == 2 ? operand.Components : operand.Selection == 1 ? operand.Components >> (2 * lane) & 3 : -1;
                return component >= 0 && values.TryGetValue(operand.Indices[0].Immediate * 4UL + (uint)component, out var value) ? value : (EyeValues?)null;
            }
            // Match the actual eye rewrite, not a similarly named field or a range assumption.
            if (operand.Kind == Cb && operand.Indices.All(i => i.Relative == null)
                && (ScalarX(operand) || operand.Selection == 1 && operand.Components == 0)
                && plan.EyeLocations.Any(e => e.Component == 0 && e.Register == operand.Indices[0].Immediate && e.Row == operand.Indices[1].Immediate))
                return new EyeValues(0, 1);
            return null;
        }

        private static void CheckRow(uint row, uint index, StereoRowMapping mapping, uint declaredRows, IReadOnlyList<int> masks, int readMask, string legacyFailure)
        {
            // Widen address sums: an overflowing/negative UInt32 index is not an in-range row.
            var source = (ulong)row + index;
            Require(source < declaredRows && source >= (uint)mapping.SourceRow && source < (ulong)mapping.SourceRow + (uint)mapping.RowCount,
                legacyFailure ?? "Stereo read exceeds its original declared semantic bank");
            if (masks != null)
                Require(source < (ulong)masks.Count && (readMask & ~masks[(int)source]) == 0,
                    "Stereo read includes an unreported field or padding at row " + source);
            if (mapping.IdentityScaleOffset) return;
            var target = (ulong)mapping.TargetRow + source - (uint)mapping.SourceRow;
            Require(target >= (uint)mapping.TargetRow && target < (ulong)mapping.TargetRow + (uint)mapping.RowCount && target < 66,
                legacyFailure ?? "Stereo read exceeds its relocated semantic bank");
        }
    }
}
