using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Intervals describe signed interpretations of the original 32-bit words.
    // Unknown inputs start with all bits possible; declarations never constrain them.
    // Joins keep only facts valid on every predecessor, and back edges widen before
    // re-applying the original integer branch guards. No shader code is rewritten.
    internal sealed class DxbcIntegerAddressAnalysis
    {
        private sealed class Comparison
        {
            internal int Opcode;
            internal ulong? Left, Right;
            internal Value A, B;
            internal Comparison First, Second;
            internal bool Same(Comparison other) => other != null && Opcode == other.Opcode
                && Left == other.Left && Right == other.Right
                && (Left.HasValue || Value.Same(A, other.A)) && (Right.HasValue || Value.Same(B, other.B))
                && SamePredicate(First, other.First) && SamePredicate(Second, other.Second);
            internal bool Affected(Dictionary<ulong, Value> writes) => Left.HasValue && writes.ContainsKey(Left.Value)
                || Right.HasValue && writes.ContainsKey(Right.Value) || First != null && First.Affected(writes) || Second != null && Second.Affected(writes);
            private static bool SamePredicate(Comparison a, Comparison b) => a == null ? b == null : a.Same(b);
        }

        private sealed class Value
        {
            internal readonly long Minimum, Maximum;
            internal readonly Comparison Predicate;
            internal readonly ulong? NonnegativeWhenZero;
            internal Value(long minimum, long maximum, Comparison predicate = null, ulong? nonnegativeWhenZero = null)
            { Minimum = minimum; Maximum = maximum; Predicate = predicate; NonnegativeWhenZero = nonnegativeWhenZero; }
            internal bool Invalidated(Dictionary<ulong, Value> writes)
                => Predicate != null && Predicate.Affected(writes) || NonnegativeWhenZero.HasValue && writes.ContainsKey(NonnegativeWhenZero.Value);
            internal bool Exact => Minimum == Maximum;
            internal static bool Same(Value a, Value b) => ReferenceEquals(a, b) || a != null && b != null
                && a.Minimum == b.Minimum && a.Maximum == b.Maximum
                && (a.Predicate == null ? b.Predicate == null : a.Predicate.Same(b.Predicate));
        }

        internal readonly struct ReadRange
        {
            internal readonly ulong Key;
            internal readonly long Minimum, Maximum;
            internal readonly bool Reachable;
            internal ReadRange(ulong key, long minimum, long maximum, bool reachable)
            { Key = key; Minimum = minimum; Maximum = maximum; Reachable = reachable; }
        }

        // Only relative-read intervals are shared. No Shader, CFG, mutable state,
        // native-origin fact, predicate graph, plan or field-read approval is retained.
        internal sealed class ReadFacts
        {
            private readonly ReadRange[] entries;
            internal ReadFacts(ReadRange[] entries) { this.entries = entries; }
            internal long RetainedBytes => 64 + DxbcParsingScope.ArrayBytes(entries.Length, 32);
            internal bool TryGet(ulong key, out ReadRange bounds)
            {
                int first = 0, last = entries.Length - 1;
                while (first <= last)
                {
                    int middle = first + (last - first) / 2; var entry = entries[middle];
                    if (entry.Key == key)
                    { bounds = entry; return true; }
                    if (entry.Key < key) first = middle + 1; else last = middle - 1;
                }
                bounds = default; return false;
            }
        }

        private static readonly Value EyeParity = new Value(0, 1);
        private static readonly Value Unknown = new Value(int.MinValue, int.MaxValue);
        private readonly Shader shader;
        private readonly IReadOnlyDictionary<uint, int> flatEyeInputs;
        private readonly Dictionary<ulong, ulong> selectGuards;
        private readonly Dictionary<ulong, Value>[] before;
        private readonly long[] thresholds;
        private readonly ReadFacts facts;

        internal DxbcIntegerAddressAnalysis(Shader shader, DxbcStructuredControlFlow flow)
        {
            this.shader = shader;
            flatEyeInputs = flow.FlatEyeInputs;
            // The bytecode-only cache cannot retain facts that rely on a paired vertex producer.
            var scope = flatEyeInputs == null ? DxbcParsingScope.Current : null;
            var key = scope == null ? null : DxbcAddressRequestScope.Key(shader, flow);
            if (scope != null)
            {
                ConversionMeasurements.Add("dxbc.cache.integer-address.requests");
                var cached = key.HasValue ? scope.Find(key.Value)?.IntegerAddressReads : null;
                if (cached != null)
                {
                    facts = cached;
                    ConversionMeasurements.Add("dxbc.cache.integer-address.hits");
                    return;
                }
                if (!key.HasValue) ConversionMeasurements.Add("dxbc.cache.integer-address.budget-bypasses");
            }
            var request = key.HasValue ? DxbcAddressRequestScope.Current : null;
            if (request != null)
            {
                ConversionMeasurements.Add("dxbc.address-request.requests");
                var cached = request.Find(key.Value);
                if (cached != null)
                {
                    facts = cached;
                    ConversionMeasurements.Add("dxbc.address-request.hits");
                    var retained = scope.Admit(key.Value, facts.RetainedBytes, "integer-address");
                    if (retained != null) retained.IntegerAddressReads = facts;
                    return;
                }
            }
            ConversionMeasurements.Add("proof.integer-address.analyses");
            // Widening thresholds accelerate convergence; they are never asserted
            // input bounds. Every back edge must still fit the resulting invariant.
            var limits = new HashSet<long> { int.MinValue, int.MaxValue, 0 };
            foreach (uint word in shader.Instructions.SelectMany(i => i.Operands).Where(o => o.Kind == Immediate32).SelectMany(o => o.Literals))
            {
                long value = unchecked((int)word); limits.Add(value);
                if (value > int.MinValue) limits.Add(value - 1);
                if (value < int.MaxValue) limits.Add(value + 1);
            }
            thresholds = limits.OrderBy(v => v).ToArray();
            if (flatEyeInputs != null)
            {
                // A select can skip an unset index. Track only the lanes actually
                // selected for a zero flag, never invent a bound for either input.
                foreach (var ins in shader.Instructions)
                    if (ins.Opcode == MovC && ins.Operands.Length == 4)
                        for (int lane = 0; lane != 4; lane++)
                            if ((ins.Operands[0].Components & (1 << lane)) != 0
                                && ScalarKey(ins.Operands[1], lane) is ulong flag
                                && ScalarKey(ins.Operands[3], lane) is ulong source && source != flag)
                            {
                                if (selectGuards == null) selectGuards = new Dictionary<ulong, ulong>();
                                selectGuards[source] = flag;
                            }
            }
            int count = shader.Instructions.Length;
            before = new Dictionary<ulong, Value>[count + 1];
            before[0] = new Dictionary<ulong, Value>();
            var pending = new Queue<int>(); var queued = new bool[count + 1];
            var writes = new Dictionary<ulong, Value>();
            pending.Enqueue(0); queued[0] = true;
            int visits = 0;
            while (pending.Count != 0)
            {
                RequireLimit(++visits <= 262144, "Integer address reaching-definition analysis exceeds its 262144-node work budget");
                int at = pending.Dequeue(); queued[at] = false;
                if (at == count) continue;
                var instruction = shader.Instructions[at];
                var after = Transfer(before[at], instruction, writes);
                var successors = flow.Successors[at];
                for (int edge = 0; edge < successors.Length; edge++)
                {
                    int target = successors[edge];
                    var incoming = after;
                    if ((instruction.Opcode == 31 || instruction.Opcode == 3) && successors.Length == 2)
                    {
                        // IF edge0 enters, BREAKC edge1 exits. Test controls select
                        // zero/nonzero; the same source predicate feeds both paths.
                        bool take = instruction.Opcode == 31 ? edge == 0 : edge == 1;
                        bool nonzero = (instruction.Words[0] & 0x40000u) != 0 ? take : !take;
                        incoming = Refine(after, instruction.Operands[0], nonzero);
                        if (incoming == null) continue;
                    }
                    if (Merge(target, incoming, target <= at) && !queued[target])
                    { queued[target] = true; pending.Enqueue(target); }
                }
            }
            var ranges = new List<ReadRange>();
            for (int at = 0; at < count; at++)
            foreach (var operand in shader.Instructions[at].Operands)
                if (operand.Kind == Cb && operand.Indices[1].Relative != null)
                {
                    var state = before[at];
                    var value = state == null ? Unknown : Read(operand.Indices[1].Relative, 0, state);
                    ranges.Add(new ReadRange(ReadKey(at, operand), value.Minimum, value.Maximum, state != null));
                }
            facts = new ReadFacts(ranges.ToArray());
            // The complete fixed point is transient, even when cache admission fails.
            before = null; thresholds = null;
            ConversionMeasurements.Add("proof.integer-address.completed");
            ConversionMeasurements.Add("proof.integer-address.node-visits", visits);
            if (request != null) request.Admit(key.Value, facts);
            if (key.HasValue)
            {
                var retained = scope.Admit(key.Value, facts.RetainedBytes, "integer-address");
                if (retained != null) retained.IntegerAddressReads = facts;
            }
        }

        private static ulong ReadKey(int instruction, Operand operand) => (ulong)(uint)instruction << 32 | (uint)operand.Start;

        internal bool TryReadable(Instruction consumer, Operand buffer, uint declaredRows,
            IReadOnlyList<int> readableMasks, int readMask, out string reason)
        {
            int use = Array.IndexOf(shader.Instructions, consumer);
            RequireValid(use >= 0, "Relative buffer consumer is not in its shader");
            RequireValid(Array.IndexOf(consumer.Operands, buffer) >= 0 && buffer.Kind == Cb
                && buffer.Indices.Length == 2 && buffer.Indices[1].Relative != null,
                "Relative buffer operand is not an original consumer operand");
            RequireValid(facts.TryGet(ReadKey(use, buffer), out var index), "Relative buffer consumer has no completed original address facts");
            if (!index.Reachable) { reason = null; return true; } // Proved unreachable.
            string address = "cb" + buffer.Indices[0].Immediate + "[" + buffer.Indices[1].Immediate + "+relative]";
            if (index.Minimum == int.MinValue && index.Maximum == int.MaxValue)
            { reason = "Relative buffer address " + address + " has no bounded integer reaching definition; input values and float-to-integer casts require explicit bounds"; return false; }
            if (index.Minimum < 0)
            { reason = "Relative buffer address " + address + " may use a negative index (proved interval " + index.Minimum + ".." + index.Maximum + ")"; return false; }
            ulong first = buffer.Indices[1].Immediate + (ulong)index.Minimum;
            ulong last = buffer.Indices[1].Immediate + (ulong)index.Maximum;
            if (last > uint.MaxValue)
            { reason = "Relative buffer address " + address + " may overflow its 32-bit row sum"; return false; }
            if (last >= declaredRows || last >= (ulong)readableMasks.Count)
            { reason = "Relative buffer address " + address + " reaches rows " + first + ".." + last + " beyond its declared/readable extent"; return false; }
            for (ulong row = first; row <= last; row++)
                if ((readMask & ~readableMasks[(int)row]) != 0)
                { reason = "Relative buffer address " + address + " includes an unreported field or padding at row " + row; return false; }
            reason = null; return true;
        }

        private bool Merge(int target, Dictionary<ulong, Value> incoming, bool backEdge)
        {
            static bool SafeWhenZero(Dictionary<ulong, Value> state, Value source, ulong flag)
                => source.Minimum >= 0 || source.NonnegativeWhenZero == flag ||
                    state.TryGetValue(flag, out var guard) && (guard.Minimum > 0 || guard.Maximum < 0);
            var previous = before[target];
            // Incoming states are immutable snapshots. Transfer, refinement and
            // subsequent joins copy before writing, even when two edges share one.
            if (previous == null) { before[target] = incoming; return true; }
            Dictionary<ulong, Value> result = null;
            foreach (var pair in previous)
            {
                if (!incoming.TryGetValue(pair.Key, out var value))
                {
                    if (result == null) result = new Dictionary<ulong, Value>(previous);
                    result.Remove(pair.Key);
                    continue;
                }
                long minimum = Math.Min(pair.Value.Minimum, value.Minimum), maximum = Math.Max(pair.Value.Maximum, value.Maximum);
                if (backEdge)
                {
                    if (minimum < pair.Value.Minimum)
                    {
                        int index = Array.BinarySearch(thresholds, minimum);
                        minimum = thresholds[index >= 0 ? index : ~index - 1];
                    }
                    if (maximum > pair.Value.Maximum)
                    {
                        int index = Array.BinarySearch(thresholds, maximum);
                        maximum = thresholds[index >= 0 ? index : ~index];
                    }
                }
                var predicate = pair.Value.Predicate != null && pair.Value.Predicate.Same(value.Predicate) ? pair.Value.Predicate : null;
                if (minimum == int.MinValue && maximum == int.MaxValue && predicate == null)
                {
                    if (result == null) result = new Dictionary<ulong, Value>(previous);
                    result.Remove(pair.Key);
                    continue;
                }
                ulong? condition = null;
                if (minimum < 0 && maximum >= 0 && selectGuards != null && selectGuards.TryGetValue(pair.Key, out var flag)
                    && SafeWhenZero(previous, pair.Value, flag) && SafeWhenZero(incoming, value, flag))
                    condition = flag;
                if (minimum == pair.Value.Minimum && maximum == pair.Value.Maximum && predicate == pair.Value.Predicate
                    && condition == pair.Value.NonnegativeWhenZero) continue;
                if (result == null) result = new Dictionary<ulong, Value>(previous);
                result[pair.Key] = new Value(minimum, maximum, predicate, condition);
            }
            if (result == null) return false;
            before[target] = result;
            return true;
        }

        private Dictionary<ulong, Value> Transfer(Dictionary<ulong, Value> state, Instruction instruction,
            Dictionary<ulong, Value> writes)
        {
            int opcode = instruction.Opcode;
            if (IsDeclaration(opcode) || opcode == CustomData) return state;
            int destinations = DxbcStructuredControlFlow.DestinationCount(opcode);
            if (destinations == 0) return state;
            // Source values and returned states never retain this per-analysis scratch map.
            writes.Clear();
            for (int index = 0; index < destinations; ++index)
            {
                var destination = instruction.Operands[index];
                if (!IsRegister(destination, Temp)) continue;
                for (int lane = 0; lane < 4; lane++)
                {
                    if ((destination.Components & 1 << lane) == 0) continue;
                    bool lowMultiply = opcode == Imul && ReferenceEquals(destination, instruction.Operands[1]);
                    // Evaluate every source before committing any aliased destination.
                    var value = Evaluate(instruction, lane, state, lowMultiply);
                    writes[Key(destination, lane)] = value;
                }
            }
            if (writes.Count == 0) return state;
            bool unchanged = true;
            foreach (var pair in writes)
            {
                if (pair.Value.Minimum != int.MinValue || pair.Value.Maximum != int.MaxValue
                    || pair.Value.Predicate != null || state.ContainsKey(pair.Key))
                { unchanged = false; break; }
            }
            if (unchanged)
            {
                // An absent unknown lane can still be referenced by a retained
                // comparison; overwriting it must invalidate that predicate.
                foreach (var pair in state)
                    if (pair.Value.Invalidated(writes))
                    { unchanged = false; break; }
                if (unchanged) return state;
            }
            var result = new Dictionary<ulong, Value>(state);
            foreach (var pair in state)
            {
                if (pair.Value.Invalidated(writes))
                    result[pair.Key] = new Value(pair.Value.Minimum, pair.Value.Maximum);
            }
            foreach (var pair in writes)
            {
                var value = pair.Value;
                if (value.Invalidated(writes)) value = new Value(value.Minimum, value.Maximum);
                if (value.Minimum == int.MinValue && value.Maximum == int.MaxValue && value.Predicate == null) result.Remove(pair.Key);
                else result[pair.Key] = value;
            }
            return result;
        }

        private Value Evaluate(Instruction instruction, int lane, Dictionary<ulong, Value> state, bool lowMultiply)
        {
            int opcode = instruction.Opcode;
            // Saturation, operand modifiers and unhandled arithmetic never gain facts.
            if ((instruction.Words[0] & 0x00fff800u) != 0) return Unknown;
            int first = opcode == Imul || opcode == Udiv || opcode == 77 ? 2 : 1;
            Value At(int offset) => first + offset < instruction.Operands.Length ? Read(instruction.Operands[first + offset], lane, state) : Unknown;
            var a = At(0); var b = At(1);
            if (opcode == Mov) return a;
            if (opcode == MovC)
            {
                var yes = b; var no = At(2);
                if (no.NonnegativeWhenZero.HasValue && no.NonnegativeWhenZero == ScalarKey(instruction.Operands[first], lane))
                    no = new Value(Math.Max(0, no.Minimum), no.Maximum);
                if (a.Exact) return a.Minimum == 0 ? no : yes;
                return Union(yes, no);
            }
            if (opcode == 33 || opcode == Ilt || opcode == Ieq || opcode == Ine || opcode == Uge || opcode == 79)
            {
                var left = instruction.Operands[first]; var right = instruction.Operands[first + 1];
                return new Value(-1, 0, new Comparison { Opcode = opcode, A = new Value(a.Minimum, a.Maximum), B = new Value(b.Minimum, b.Maximum),
                    Left = ScalarKey(left, lane), Right = ScalarKey(right, lane) });
            }
            if (opcode == Umin || opcode == 83)
            {
                Unsigned(a, out var amin, out var amax); Unsigned(b, out var bmin, out var bmax);
                ulong minimum = opcode == Umin ? Math.Min(amin, bmin) : Math.Max(amin, bmin);
                ulong maximum = opcode == Umin ? Math.Min(amax, bmax) : Math.Max(amax, bmax);
                return FromUnsigned(minimum, maximum);
            }
            if (opcode == Imin) return new Value(Math.Min(a.Minimum, b.Minimum), Math.Min(a.Maximum, b.Maximum));
            if (opcode == Imax) return new Value(Math.Max(a.Minimum, b.Minimum), Math.Max(a.Maximum, b.Maximum));
            if ((opcode == And || opcode == 60) && a.Minimum >= -1 && a.Maximum <= 0 && b.Minimum >= -1 && b.Maximum <= 0)
                return new Value(-1, 0, new Comparison { Opcode = opcode, First = a.Predicate, Second = b.Predicate });
            if (opcode == Not && a.Minimum >= -1 && a.Maximum <= 0)
                return new Value(-1, 0, new Comparison { Opcode = Not, First = a.Predicate });
            if (opcode == And)
            {
                if (a.Exact && b.Exact) return Bits(unchecked((uint)a.Minimum) & unchecked((uint)b.Minimum));
                if (a.Exact) { var swap = a; a = b; b = swap; }
                if (b.Exact && b.Minimum >= 0) return new Value(0, b.Minimum);
                return Unknown;
            }
            if (opcode == Bfi && a.Exact && b.Exact)
            {
                int width = (int)(a.Minimum & 31), shift = (int)(b.Minimum & 31);
                var bits = At(2); var basis = At(3);
                if (width == 0) return basis;
                if (!basis.Exact || width + shift > 32) return Unknown;
                uint lowMask = (1u << width) - 1;
                uint writeMask = lowMask << shift;
                uint retained = unchecked((uint)basis.Minimum) & ~writeMask;
                if (bits.Exact) return Bits(retained | (unchecked((uint)bits.Minimum) & lowMask) << shift);
                // With no bit discarded from the input interval, insertion into
                // disjoint constant bits preserves order across both endpoints.
                if (bits.Minimum >= 0 && bits.Maximum <= lowMask)
                    return FromUnsigned(retained | (ulong)bits.Minimum << shift, retained | (ulong)bits.Maximum << shift);
                return Unknown;
            }
            if (opcode == 30) return Arithmetic(a.Minimum + b.Minimum, a.Maximum + b.Maximum);
            if (opcode == Imad || opcode == Imul && lowMultiply)
            {
                var products = new[] { a.Minimum * b.Minimum, a.Minimum * b.Maximum, a.Maximum * b.Minimum, a.Maximum * b.Maximum };
                long minimum = products.Min(), maximum = products.Max();
                if (opcode == Imad) { var c = At(2); minimum += c.Minimum; maximum += c.Maximum; }
                return Arithmetic(minimum, maximum);
            }
            if ((opcode == Ishl || opcode == 85 || opcode == Ishr) && b.Exact)
            {
                int shift = (int)(unchecked((uint)b.Minimum) & 31);
                if (opcode == Ishr) return new Value(a.Minimum >> shift, a.Maximum >> shift);
                if (opcode == 85)
                { Unsigned(a, out var minimum, out var maximum); return FromUnsigned(minimum >> shift, maximum >> shift); }
                if (a.Minimum >= 0) return Arithmetic(a.Minimum << shift, a.Maximum << shift);
            }
            if (opcode == Ineg && a.Minimum > int.MinValue) return new Value(-a.Maximum, -a.Minimum);
            return Unknown;
        }

        private static Value Arithmetic(long minimum, long maximum)
            => minimum < int.MinValue || maximum > int.MaxValue ? Unknown : new Value(minimum, maximum);

        private static Value Union(Value a, Value b)
            => new Value(Math.Min(a.Minimum, b.Minimum), Math.Max(a.Maximum, b.Maximum),
                a.Predicate != null && a.Predicate.Same(b.Predicate) ? a.Predicate : null);

        private static Value Bits(uint word) => new Value(unchecked((int)word), unchecked((int)word));

        private static Value FromUnsigned(ulong minimum, ulong maximum)
        {
            if (maximum <= int.MaxValue) return new Value((long)minimum, (long)maximum);
            if (minimum >= 0x80000000UL) return new Value((long)minimum - 0x100000000L, (long)maximum - 0x100000000L);
            return Unknown;
        }

        private static void Unsigned(Value value, out ulong minimum, out ulong maximum)
        {
            if (value.Minimum >= 0) { minimum = (ulong)value.Minimum; maximum = (ulong)value.Maximum; }
            else if (value.Maximum < 0) { minimum = (ulong)(value.Minimum + 0x100000000L); maximum = (ulong)(value.Maximum + 0x100000000L); }
            else { minimum = 0; maximum = uint.MaxValue; }
        }

        private static ulong Key(Operand operand, int lane) => operand.Indices[0].Immediate * 4UL + (uint)lane;
        private static int Lane(Operand operand, int lane) => operand.Selection == 2 ? operand.Components : operand.Components >> (2 * lane) & 3;
        private static ulong? ScalarKey(Operand operand, int lane)
            => operand.Modifier == 0 && IsRegister(operand, Temp) ? (ulong?)Key(operand, Lane(operand, lane)) : null;

        private Value Read(Operand operand, int lane, Dictionary<ulong, Value> state)
        {
            if (operand == null || operand.Modifier != 0) return Unknown;
            if (operand.Kind == Immediate32)
                return operand.Literals.Length == 1 ? Bits(operand.Literals[0])
                    : operand.Literals.Length == 4 ? Bits(operand.Literals[lane]) : Unknown;
            if (flatEyeInputs != null && IsRegister(operand, Input)
                && flatEyeInputs.TryGetValue(operand.Indices[0].Immediate, out int mask) && (mask & 1 << Lane(operand, lane)) != 0)
                return EyeParity;
            if (IsRegister(operand, Temp) && state.TryGetValue(Key(operand, Lane(operand, lane)), out var value)) return value;
            return Unknown;
        }

        private Dictionary<ulong, Value> Refine(Dictionary<ulong, Value> state, Operand condition, bool nonzero)
        {
            var value = Read(condition, 0, state);
            if (value.Exact) return (value.Minimum != 0) == nonzero ? state : null;
            var refined = RefinePredicate(state, value.Predicate, nonzero);
            if (refined == null || nonzero || selectGuards == null || !(ScalarKey(condition, 0) is ulong guard)) return refined;
            foreach (var pair in selectGuards)
                if (pair.Value == guard && refined.TryGetValue(pair.Key, out var candidate) && candidate.NonnegativeWhenZero == guard)
                {
                    if (ReferenceEquals(refined, state)) refined = new Dictionary<ulong, Value>(state);
                    refined[pair.Key] = new Value(Math.Max(0, candidate.Minimum), candidate.Maximum);
                }
            return refined;
        }

        private static Dictionary<ulong, Value> RefinePredicate(Dictionary<ulong, Value> state, Comparison comparison, bool nonzero)
        {
            if (comparison == null) return state;
            if (comparison.Opcode == Not) return RefinePredicate(state, comparison.First, !nonzero);
            if (comparison.Opcode == And || comparison.Opcode == 60)
            {
                // True AND and false OR require both operands. Their opposite
                // cases are disjunctions and do not establish either individual guard.
                if (nonzero != (comparison.Opcode == And)) return state;
                var first = RefinePredicate(state, comparison.First, nonzero);
                return first == null ? null : RefinePredicate(first, comparison.Second, nonzero);
            }
            var result = new Dictionary<ulong, Value>(state);
            Value Current(ulong? key, Value snapshot) => key.HasValue
                ? state.TryGetValue(key.Value, out var current) ? current : Unknown : snapshot;
            var a = Current(comparison.Left, comparison.A); var b = Current(comparison.Right, comparison.B);
            if (!Constrain(result, comparison.Left, a, b, comparison.Opcode, nonzero, false)
                || !Constrain(result, comparison.Right, b, a, comparison.Opcode, nonzero, true)) return null;
            return result;
        }

        private static bool Constrain(Dictionary<ulong, Value> state, ulong? key, Value value, Value other, int opcode, bool truth, bool reversed)
        {
            if (!key.HasValue) return true;
            if (state.TryGetValue(key.Value, out var current)) value = current;
            bool unsigned = opcode == Uge || opcode == 79;
            long minimum = value.Minimum, maximum = value.Maximum;
            long otherMinimum = other.Minimum, otherMaximum = other.Maximum;
            if (unsigned)
            {
                Unsigned(value, out var amin, out var amax); Unsigned(other, out var bmin, out var bmax);
                minimum = (long)amin; maximum = (long)amax; otherMinimum = (long)bmin; otherMaximum = (long)bmax;
            }
            if (opcode == Ieq || opcode == Ine)
            {
                bool equal = opcode == Ieq ? truth : !truth;
                if (equal) { minimum = Math.Max(minimum, otherMinimum); maximum = Math.Min(maximum, otherMaximum); }
                else if (other.Exact)
                {
                    if (minimum == otherMinimum) minimum++;
                    if (maximum == otherMaximum) maximum--;
                }
            }
            else
            {
                bool greaterEqual = opcode == 33 || opcode == Uge;
                if (reversed)
                {
                    if (greaterEqual == truth) maximum = Math.Min(maximum, otherMaximum);
                    else minimum = Math.Max(minimum, otherMinimum + 1);
                }
                else if (greaterEqual == truth) minimum = Math.Max(minimum, otherMinimum);
                else maximum = Math.Min(maximum, otherMaximum - 1);
            }
            if (minimum > maximum) return false;
            var refined = unsigned ? FromUnsigned((ulong)minimum, (ulong)maximum) : new Value(minimum, maximum);
            if (refined.Minimum == int.MinValue && refined.Maximum == int.MaxValue) state.Remove(key.Value);
            else state[key.Value] = refined;
            return true;
        }
    }
}
