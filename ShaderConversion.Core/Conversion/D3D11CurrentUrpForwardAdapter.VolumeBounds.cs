using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // A float count is not an integer bound. Retain the authored GE and Count-1
        // arithmetic. Constrain only iterations and selections which would otherwise
        // address an element outside its declared array, including NaN count paths.
        internal sealed class VolumeBounds
        {
            private const int Loop = 48, Itof = 43, Ge = 29, BreakNonzero = 3 | 0x40000, Iadd = 30, IfZero = 31;
            private readonly int slot, first, capacity;
            private readonly OriginalSpiPipelineStagePlan plan;
            private readonly Dictionary<uint, int> capturedEyes;
            private int Uvw => first + 7 * capacity;
            private int Colors => first + 13 * capacity;

            private VolumeBounds(OriginalSpiPipelineStagePlan plan, int slot, int first, int capacity)
            { this.plan = plan; this.slot = slot; this.first = first; this.capacity = capacity; }

            internal VolumeBounds(OriginalSpiPipelineStagePlan plan, int slot, Dictionary<uint, int> capturedEyes)
                : this(plan, slot, 0, 0)
            {
                this.capturedEyes = capturedEyes ?? throw new ArgumentNullException(nameof(capturedEyes));
            }

            internal static VolumeBounds Guard(ref byte[] program, OriginalSpiPipelineStagePlan plan, int slot, int first, int capacity)
            {
                Require(plan.Stage == 0 && plan.Stereo && first >= 2 && first < 4096 && capacity > 0
                    && capacity <= (4096 - first) / 14, "Invalid volume array layout");
                var bounds = new VolumeBounds(plan, slot, first, capacity);
                var source = DxbcOriginalPipelineFormat.Parse(program, 0);
                var flow = DxbcStructuredControlFlow.Create(source.Shader);
                var code = source.Shader.Instructions;
                var output = new List<Instruction>(code.Length);
                var clamps = new Dictionary<int, Instruction>();
                for (int at = 0; at < code.Length; at++)
                {
                    output.Add(code[at]);
                    if (clamps.TryGetValue(at, out var clamp)) output.Add(clamp);
                    int loop = at - 3;
                    if (loop < 1 || code[loop].Opcode != Loop || at + 2 >= code.Length
                        || !code[at + 2].Operands.Any(o => bounds.Relative(o, first + 1))) continue;
                    var counter = bounds.Counter(code, loop, flow.Ends[loop]);
                    // GE is false on fallthrough. UGE writes the same zero to that
                    // predicate whenever the first matrix access is in range.
                    output.Add(Ins(Uge, code[at - 1].Operands[0].Words, counter.Words, Literal((uint)capacity)));
                    output.Add(code[at]);
                    int cast = Array.FindIndex(code, flow.Ends[loop] + 1, i => i.Opcode == Ftoi);
                    Require(cast >= 5 && Exact(code[cast - 5], IfZero) && code[cast - 4].Opcode == MovC
                        && Exact(code[cast - 3], Add) && bounds.Count(code[cast - 3].Operands[1])
                        && Constant(code[cast - 3].Operands[2], 0xbf800000), "Missing volume count minus one");
                    int second = Array.FindIndex(code, cast + 1, i => i.Opcode == Ftoi);
                    Require(second > cast + 4 && second < flow.Ends[cast - 5] && !clamps.ContainsKey(cast)
                        && !clamps.ContainsKey(second), "Missing or shared volume index");
                    var last = code[cast - 3].Operands[0];
                    clamps.Add(cast, bounds.Clamp(code, cast, last));
                    clamps.Add(second, bounds.Clamp(code, second, last));
                    // The first Count-1 definition must reach both selections. Neither
                    // an alternate entry nor a conditional rewrite may change its lane.
                    var lane = code[cast - 1].Operands[2];
                    for (int i = cast - 2; i < second - 1; i++)
                        Require(!Changes(code[i], lane) && code[i].Opcode != Loop && code[i].Opcode != Switch
                            && !(code[i].Opcode == 18 && flow.Ends[i] == flow.Ends[cast - 5]),
                            "The two selections do not share one count expression");
                }
                Require(clamps.Count != 0, "No guarded volume array loop");
                program = SerializeContainer(source.Sections.Select(s => s.Tag == "SHEX" || s.Tag == "SHDR"
                    ? new Section(s.Tag, EncodeShader(source.Shader.Version, output)) : s).ToArray());
                return bounds;
            }

            private static bool Exact(Instruction op, int opcodeAndControls)
                => (op.Words[0] & 0xffffff) == opcodeAndControls;
            private bool Count(Operand o) => o.Words.SequenceEqual(Scalar(Cb, slot, 1, first - 2));
            private bool Relative(Operand o, int row) => o.Kind == Cb && o.Indices.Length == 2
                && o.Indices[0].Relative == null && o.Indices[0].Immediate == slot
                && o.Indices[1].Immediate == row && o.Indices[1].Relative != null;
            private static bool Constant(Operand o, uint bits) => o.Words.SequenceEqual(Literal(bits));
            private static bool Writes(Operand dst, Operand src, bool exact = true)
                => src != null && Direct(src, Temp) && src.Selection == 2 && src.Modifier == 0
                && Direct(dst, Temp) && dst.Selection == 0 && dst.Modifier == 0 && Register(src) == Register(dst)
                && (exact ? dst.Components == 1 << src.Components : (dst.Components & (1 << src.Components)) != 0);

            private static bool Changes(Instruction instruction, Operand lane)
            {
                if (IsDeclaration(instruction.Opcode)) return true;
                for (int i = 0; i < DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); i++)
                {
                    var dst = instruction.Operands[i];
                    if (dst.Kind == Temp && !Direct(dst, Temp) || Writes(dst, lane, false)) return true;
                }
                return false;
            }

            private Operand Counter(Instruction[] code, int loop, int end)
            {
                var init = code[loop - 1]; var convert = code[loop + 1]; var ge = code[loop + 2];
                var exit = code[loop + 3]; var shift = code[loop + 4];
                Require(end > loop + 8 && Exact(init, Mov) && Exact(convert, Itof) && ge.Opcode == Ge
                    && Exact(exit, BreakNonzero) && shift.Opcode == Ishl, "Unknown volume loop guard");
                var index = convert.Operands[1];
                Require(Writes(init.Operands[0], index, false) && init.Operands[1].Kind == Immediate32
                    && init.Operands[1].Literals.All(v => v == 0) && Writes(convert.Operands[0], ge.Operands[1])
                    && Count(ge.Operands[2]) && Writes(ge.Operands[0], exit.Operands[0])
                    && shift.Operands[1].Words.SequenceEqual(index.Words) && Constant(shift.Operands[2], 2),
                    "Volume loop does not compare and index the same counter");
                var rows = new[] { 1, 0, 2, 3 };
                for (int i = 0; i < rows.Length; i++)
                {
                    var read = code[loop + 5 + i];
                    Require(read.Opcode == (i == 0 ? Mul : i == 3 ? Add : Mad), "Volume matrix operation differs");
                    var matrix = read.Operands[i == 0 || i == 3 ? 2 : 1];
                    Require(Relative(matrix, first + rows[i]) && Writes(shift.Operands[0], matrix.Indices[1].Relative)
                        && (i == 3 || !Changes(read, matrix.Indices[1].Relative)), "Volume matrix expression differs");
                }
                bool increment = false;
                int depth = 0;
                for (int i = loop + 1; i < end; i++)
                {
                    var op = code[i];
                    Require(op.Opcode != Loop && op.Opcode != Continue && op.Opcode != Switch, "Unexpected volume counter control flow");
                    if (op.Opcode == 31) depth++;
                    if (op.Opcode == 21) depth--;
                    if (!Changes(op, index)) continue;
                    Require(!increment && depth == 0 && op.Opcode == Iadd && Writes(op.Operands[0], index)
                        && op.Operands[1].Words.SequenceEqual(index.Words) && Constant(op.Operands[2], 1),
                        "Volume counter must advance by exactly one");
                    increment = true;
                }
                Require(increment, "No volume counter increment");
                return index;
            }

            private Instruction Clamp(Instruction[] code, int at, Operand last)
            {
                var convert = code[at - 2]; var select = code[at - 1]; var cast = code[at];
                Require(at + 4 < code.Length && Exact(convert, Itof) && Exact(select, MovC)
                    && Writes(last, select.Operands[2]) && Writes(convert.Operands[0], select.Operands[3])
                    && Writes(select.Operands[0], cast.Operands[1]), "Unexpected volume selection");
                var mul = code[at + 1]; var mad = code[at + 2]; var uv = code[at + 4];
                var dst = cast.Operands[0];
                Require(mul.Opcode == Imul && mul.Operands[0].Kind == Null && Writes(dst, mul.Operands[2])
                    && Constant(mul.Operands[3], 6) && mad.Opcode == Imad && Writes(dst, mad.Operands[1])
                    && Constant(mad.Operands[2], 6) && Constant(mad.Operands[3], 1)
                    && code[at + 3].Opcode == Add && uv.Opcode == Add && Relative(uv.Operands[1], Uvw) && Relative(uv.Operands[2], Uvw)
                    && Writes(mul.Operands[1], uv.Operands[1].Indices[1].Relative)
                    && Writes(mad.Operands[0], uv.Operands[2].Indices[1].Relative)
                    && !Changes(mad, uv.Operands[1].Indices[1].Relative)
                    && !Changes(code[at + 3], uv.Operands[1].Indices[1].Relative)
                    && !Changes(code[at + 3], uv.Operands[2].Indices[1].Relative), "Unknown volume UVW address");
                // A large integer times six might wrap back into range. Require an
                // unconditional, unscaled access by this same integer before any exit.
                var index = mul.Operands[2];
                for (int i = at + 1; i < code.Length; i++)
                {
                    var op = code[i];
                    if (op.Opcode == Mul && op.Operands.Any(o => Relative(o, Colors) && Writes(dst, o.Indices[1].Relative)))
                        return Ins(Umin, dst.Words, index.Words, Literal((uint)capacity - 1));
                    if (Changes(op, index) || op.Opcode == 13 || DxbcStructuredControlFlow.DestinationCount(op.Opcode) == 0) break;
                }
                throw new UnsupportedProgramException("Volume index has no unconditional color read");
            }

            // Recheck the actual executable after any nonproxy adaptation. Authorize
            // only these top-level operands in the original, unrepacked source bank.
            // Re-run address analysis with the entire relocated color row unreadable.
            // The only extra facts come from the exact matched vertex-to-fragment link.
            private HashSet<Operand> VerifyCaptured(Shader shader, int colorSlot, int colorRow)
            {
                Require(colorSlot == slot && plan.Stage == 0 && plan.Stereo, "Captured color source changed");
                var bank = plan.Buffers.Single(b => b.Register == slot);
                var masks = bank.ReadableMasks.ToArray();
                Require(colorRow >= 0 && colorRow < masks.Length && masks[colorRow] == 15, "Invalid main light color row");
                masks[colorRow] = 0;
                var flow = DxbcStructuredControlFlow.Create(shader);
                flow.FlatEyeInputs = capturedEyes;
                var ranges = new Dictionary<ulong, SignedScalarInputRange>();
                var allowed = new HashSet<Operand>();
                foreach (var op in shader.Instructions)
                {
                    if (DxbcOriginalPipelineFormat.IsDeclaration(op.Opcode)) continue;
                    for (int pos = 0; pos < op.Operands.Length; pos++)
                    {
                        var read = op.Operands[pos];
                        if (read.Kind != Cb || read.Indices.Length != 2 || read.Indices[0].Relative != null ||
                            read.Indices[0].Immediate != slot || read.Indices[1].Relative == null) continue;
                        int mask = D3D11OriginalSpiPipelineSource.ReadMask(op, pos, plan.Textures);
                        Require(mask != 0, "Unknown relative material read");
                        DxbcRelativeBufferProof.RequireReadable(shader, flow, op, read, (uint)bank.Rows, masks, mask, ranges);
                        allowed.Add(read);
                    }
                }
                return allowed;
            }

            internal HashSet<Operand> Verify(Shader shader, int colorSlot, int colorRow)
            {
                if (capturedEyes != null) return VerifyCaptured(shader, colorSlot, colorRow);
                Require(slot == colorSlot && (colorRow < first || colorRow >= Colors + capacity),
                    "The light color overlaps the volume arrays");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == slot).ToArray();
                Require(declarations.Length == 1 && (declarations[0].Words[0] & 0x800) != 0, "Missing dynamic volume array declaration");
                uint rows = declarations[0].Operands[0].Indices[1].Immediate;
                var masks = plan.Buffers.Single(b => b.Register == slot).ReadableMasks;
                var starts = new[] { first, first + 4 * capacity, first + 6 * capacity, Uvw, Colors, Colors + capacity };
                var members = new Dictionary<uint, int[]>();
                for (int i = 0; i < starts.Length - 1; i++)
                {
                    int begin = starts[i], end = starts[i + 1];
                    Require(end <= masks.Count && end <= rows, "Volume array exceeds its binding");
                    var allowed = new int[end];
                    for (int row = begin; row < end; row++) allowed[row] = masks[row];
                    for (int offset = 0; offset < (i == 0 ? 4 : 1); offset++) members.Add((uint)(begin + offset), allowed);
                }
                var proof = new DxbcIntegerAddressAnalysis(shader, DxbcStructuredControlFlow.Create(shader));
                var result = new HashSet<Operand>();
                foreach (var op in shader.Instructions)
                {
                    if (IsDeclaration(op.Opcode)) continue;
                    for (int pos = DxbcStructuredControlFlow.DestinationCount(op.Opcode); pos < op.Operands.Length; pos++)
                    {
                        var read = op.Operands[pos];
                        if (read.Kind != Cb || read.Indices[0].Immediate != slot || read.Indices[1].Relative == null) continue;
                        Require(members.TryGetValue(read.Indices[1].Immediate, out var allowed)
                            && read.Indices[0].Relative == null && Direct(read.Indices[1].Relative, Temp), "Unknown relative volume array member");
                        int mask = D3D11OriginalSpiPipelineSource.ReadMask(op, pos, plan.Textures);
                        Require(proof.TryReadable(op, read, rows, allowed, mask, out var reason), reason);
                        result.Add(read);
                    }
                }
                return result;
            }
        }
    }
}
