using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Structured SM4/SM5 flow only: calls and conditional returns
    // remain outside the decoder. Register selectors are untyped 32-bit bits,
    // not host float-to-integer conversions or inferred range constraints.
    internal sealed class DxbcStructuredControlFlow
    {
        // Count copied or compared facts, including fan-out into switch arms.
        internal const int MaximumAcyclicStateWork = 262144;
        internal readonly int[] Ends, EnclosingLoops;
        // Shared conservative successors also drive integer reaching-definition proofs.
        internal readonly int[][] Successors;
        internal DxbcIntegerAddressAnalysis AddressAnalysis;
        // Set only on a newly decoded, pair-local fragment flow, before any address analysis.
        // These inputs must never be published under a bytecode-only cache key.
        internal IReadOnlyDictionary<uint, int> FlatEyeInputs;

        private sealed class Block
        {
            internal int Opcode, Start, Alternate = -1, DefaultLabel = -1;
            internal readonly List<int> Labels = new List<int>();
            internal readonly HashSet<uint> Cases = new HashSet<uint>();
        }

        private DxbcStructuredControlFlow(int count)
        {
            Ends = Enumerable.Repeat(-1, count).ToArray();
            EnclosingLoops = Enumerable.Repeat(-1, count).ToArray();
            // The final node denotes leaving the program, not an instruction.
            Successors = new int[count + 1][];
            Successors[count] = new int[0];
        }

        internal static bool IsSwitchToken(int opcode)
            => opcode == Switch || opcode == Case || opcode == Default || opcode == EndSwitch;

        internal static int DestinationCount(int opcode)
            => IsSwitchToken(opcode) || opcode == Break || opcode == Continue || opcode == Cut || opcode == 3 || opcode == 13 || opcode == 18
                || opcode == 19 || opcode == 21 || opcode == 22 || opcode == 31 || opcode == 48 || opcode == Ret
                ? 0 : opcode == 77 || opcode == Imul || opcode == Udiv ? 2 : 1;

        internal static DxbcStructuredControlFlow Create(Shader shader)
        {
            var instructions = shader.Instructions;
            var flow = new DxbcStructuredControlFlow(instructions.Length);
            var stack = new Stack<Block>();
            var blocks = new Dictionary<int, Block>();
            var breakStarts = new Dictionary<int, int>();
            var continueStarts = new Dictionary<int, int>();
            for (var index = 0; index < instructions.Length; index++)
            {
                var instruction = instructions[index]; var opcode = instruction.Opcode;
                var loop = stack.FirstOrDefault(b => b.Opcode == 48);
                if (loop != null) flow.EnclosingLoops[index] = loop.Start;
                if (stack.Count > 0 && stack.Peek().Opcode == Switch && stack.Peek().Labels.Count == 0)
                    RequireValid(opcode == Case || opcode == Default || opcode == EndSwitch,
                        "Executable code before the first SWITCH label");

                if (opcode == Switch)
                {
                    var selector = instruction.Operands[0];
                    RequireValid(selector.Kind != Output && selector.Kind != Resource && selector.Kind != Sampler && selector.Kind != Null,
                        "Invalid SWITCH selector operand type");
                    Require(selector.Kind == Immediate32 || selector.Kind == Temp || selector.Kind == Input || selector.Kind == Cb,
                        "Unsupported SWITCH selector register type");
                    RequireValid(selector.Modifier == 0 && (selector.Kind == Immediate32
                        ? selector.Literals.Length == 1 : selector.Selection == 2),
                        "SWITCH requires an unmodified scalar 32-bit selector");
                }
                if (opcode == 31 || opcode == 48 || opcode == Switch)
                {
                    RequireLimit(stack.Count < 64, "Structured shader flow exceeds the 64-level nesting limit");
                    var block = new Block { Opcode = opcode, Start = index };
                    stack.Push(block); blocks.Add(index, block);
                }
                else if (opcode == 18)
                {
                    RequireValid(stack.Count > 0 && stack.Peek().Opcode == 31 && stack.Peek().Alternate < 0, "Unbalanced else");
                    stack.Peek().Alternate = index;
                }
                else if (opcode == 21 || opcode == 22 || opcode == EndSwitch)
                {
                    int opener = opcode == 21 ? 31 : opcode == 22 ? 48 : Switch;
                    RequireValid(stack.Count > 0 && stack.Peek().Opcode == opener, "Unbalanced shader block end");
                    var block = stack.Pop();
                    flow.Ends[block.Start] = index; flow.Ends[index] = block.Start;
                    if (block.Alternate >= 0) flow.Ends[block.Alternate] = index;
                }
                else if (opcode == Case || opcode == Default)
                {
                    RequireValid(stack.Count > 0 && stack.Peek().Opcode == Switch, "CASE/DEFAULT outside its SWITCH body");
                    var block = stack.Peek();
                    if (opcode == Case)
                    {
                        var label = instruction.Operands[0];
                        RequireValid(label.Kind == Immediate32 && label.Literals.Length == 1 && label.Modifier == 0,
                            "CASE requires one immediate 32-bit label");
                        RequireValid(block.Cases.Add(label.Literals[0]), "Duplicate SWITCH case label");
                    }
                    else
                    {
                        RequireValid(block.DefaultLabel < 0, "Duplicate SWITCH default label");
                        block.DefaultLabel = index;
                    }
                    block.Labels.Add(index);
                }
                else if (opcode == Continue)
                {
                    // CONTINUE targets the innermost LOOP, even across IF/SWITCH blocks.
                    RequireValid(loop != null, "Continue outside a loop");
                    continueStarts.Add(index, loop.Start);
                }
                else if (opcode == Break || opcode == 3)
                {
                    // Stack enumeration is innermost first, including across IFs.
                    var target = stack.FirstOrDefault(b => b.Opcode == 48 || b.Opcode == Switch);
                    RequireValid(target != null, "Break outside a loop or switch");
                    breakStarts.Add(index, target.Start);
                }
            }
            RequireValid(stack.Count == 0, "Unbalanced shader control flow");

            for (var index = 0; index < instructions.Length; index++)
            {
                int opcode = instructions[index].Opcode, next = index + 1;
                if (opcode == Ret) flow.Successors[index] = new int[0];
                else if (opcode == 31)
                    flow.Successors[index] = new[] { next, blocks[index].Alternate >= 0 ? blocks[index].Alternate + 1 : flow.Ends[index] + 1 };
                else if (opcode == 18) flow.Successors[index] = new[] { flow.Ends[index] + 1 };
                else if (opcode == 22) flow.Successors[index] = new[] { flow.Ends[index] + 1 };
                else if (opcode == Continue) flow.Successors[index] = new[] { continueStarts[index] + 1 };
                else if (opcode == Break || opcode == 3)
                {
                    int exit = flow.Ends[breakStarts[index]] + 1;
                    flow.Successors[index] = opcode == Break ? new[] { exit } : new[] { next, exit };
                }
                else if (opcode == Switch)
                {
                    var block = blocks[index];
                    // Unknown selectors can enter every label. Without DEFAULT,
                    // the no-match path skips the entire body. Never select an arm
                    // using a linear value/range fact from another arm or iteration.
                    flow.Successors[index] = block.Labels.Concat(block.DefaultLabel < 0
                        ? new[] { flow.Ends[index] + 1 } : new int[0]).ToArray();
                }
                else flow.Successors[index] = new[] { next };
            }

            foreach (var block in blocks.Values.Where(b => b.Opcode == Switch))
                flow.RequireEmptyLabelFallthrough(block);
            return flow;
        }

        private void RequireEmptyLabelFallthrough(Block block)
        {
            for (int arm = 0; arm + 1 < block.Labels.Count; arm++)
            {
                int start = block.Labels[arm] + 1, nextLabel = block.Labels[arm + 1];
                if (start == nextLabel) continue; // Consecutive labels share a body.
                var visited = new HashSet<int>(); var pending = new Stack<int>();
                pending.Push(start);
                while (pending.Count > 0)
                {
                    int index = pending.Pop();
                    // D3D11.3 section 22.7.18 forbids nonempty fallthrough to
                    // another label (also for SM4 executed through D3D11).
                    RequireValid(index != nextLabel, "Nonempty SWITCH arm falls through to another label");
                    if (index < start || index > nextLabel || !visited.Add(index)) continue;
                    foreach (int successor in Successors[index]) pending.Push(successor);
                }
            }
        }
    }
}
