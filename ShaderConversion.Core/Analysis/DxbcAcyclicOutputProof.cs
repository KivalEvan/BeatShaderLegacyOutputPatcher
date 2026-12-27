using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
namespace ShaderConversion.Core
{
    // Definite output writes, intersecting the continuing sides of each qualified IF.
    internal static class DxbcAcyclicOutputProof
    {
        internal static Dictionary<uint, int> RequireWritten(Shader shader)
            => RequireWritten(shader, false);

        // Whole-source static links retain loops without attributing any output
        // definition to them. Only writes outside every loop establish a varying.
        internal static Dictionary<uint, int> RequireWrittenOutsideLoops(Shader shader)
            => RequireWritten(shader, true);

        // Original pixel early exits retain all code. Only reachable writes outside
        // loops establish required signature lanes, and each RET is checked separately.
        internal static void RequirePixelWrittenAtReturns(Shader shader, SignatureElement[] outputs, DxbcStructuredControlFlow flow)
        {
            var instructions = shader.Instructions;
            int depth = 0, switchDepth = 0;
            for (int index = 0; index < instructions.Length - 1; index++)
            {
                if (instructions[index].Opcode == 31) depth++;
                else if (instructions[index].Opcode == 21) depth--;
                if (instructions[index].Opcode == Switch) switchDepth++;
                else if (instructions[index].Opcode == EndSwitch) switchDepth--;
                if (instructions[index].Opcode == Ret)
                {
                    Require(flow.EnclosingLoops[index] < 0, "Original pixel early return cannot leave a loop");
                    Require(switchDepth == 0, "Original pixel early return cannot leave an opaque switch");
                    Require(depth > 0, "Original pixel early return requires a conditional arm");
                }
            }
            Visit(0, instructions.Length, new Dictionary<uint, int>(), 0);

            bool Visit(int start, int end, Dictionary<uint, int> state, int depth)
            {
                for (int index = start; index < end; index++)
                {
                    var instruction = instructions[index];
                    if (IsDeclaration(instruction.Opcode)) continue;
                    if (instruction.Opcode == Ret)
                    {
                        Require(index == instructions.Length - 1 || depth > 0,
                            "Original pixel early return requires a conditional arm");
                        Require(outputs.All(output => (output.Mask & ~output.UsedMask) == 0
                            || state.TryGetValue(output.Register, out var mask) && (output.Mask & ~output.UsedMask & ~mask) == 0),
                            "Original pixel source lacks a definite written output at a return");
                        return false;
                    }
                    if (instruction.Opcode == 48 || instruction.Opcode == Switch)
                    {
                        index = flow.Ends[index];
                        continue;
                    }
                    if (instruction.Opcode == 31)
                    {
                        int close = flow.Ends[index];
                        int alternate = Enumerable.Range(index + 1, close - index - 1)
                            .Where(i => instructions[i].Opcode == 18 && flow.Ends[i] == close).DefaultIfEmpty(close).Single();
                        var yes = new Dictionary<uint, int>(state); var no = new Dictionary<uint, int>(state);
                        bool yesContinues = Visit(index + 1, alternate, yes, depth + 1);
                        bool noContinues = alternate == close || Visit(alternate + 1, close, no, depth + 1);
                        state.Clear();
                        foreach (var item in yesContinues ? yes : no)
                        {
                            int mask = item.Value;
                            if (yesContinues && noContinues) mask &= no.TryGetValue(item.Key, out int other) ? other : 0;
                            if (mask != 0) state[item.Key] = mask;
                        }
                        if (!yesContinues && !noContinues) return false;
                        index = close;
                        continue;
                    }
                    foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Where(o => o.Kind == Output || o.Kind == OutputDepth))
                    {
                        uint register = destination.Kind == OutputDepth ? uint.MaxValue : destination.Indices[0].Immediate;
                        int components = destination.Kind == OutputDepth ? 1 : destination.Components;
                        state.TryGetValue(register, out int mask); state[register] = mask | components;
                    }
                }
                return true;
            }
        }

        private static Dictionary<uint, int> RequireWritten(Shader shader, bool retainOpaqueLoops)
        {
            var instructions = shader.Instructions;
            var body = instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
            Require(body.Count(i => i.Opcode == Ret) == 1 && body.Last().Opcode == Ret
                && body.All(i => i.Opcode == Ret || i.Opcode == 31 || i.Opcode == 18 || i.Opcode == 21
                    || retainOpaqueLoops && (i.Opcode == 48 || i.Opcode == 22 || i.Opcode == Break || i.Opcode == 3)
                    || DxbcStructuredControlFlow.DestinationCount(i.Opcode) > 0),
                "Original particle producer requires its bounded acyclic output-write path");
            var flow = DxbcStructuredControlFlow.Create(shader);
            var written = new Dictionary<uint, int>();
            Visit(0, instructions.Length - 1, written);
            return written;

            void Visit(int start, int end, Dictionary<uint, int> state)
            {
                for (int index = start; index < end; index++)
                {
                    var instruction = instructions[index];
                    if (IsDeclaration(instruction.Opcode)) continue;
                    if (retainOpaqueLoops && instruction.Opcode == 48)
                    {
                        index = flow.Ends[index];
                        continue;
                    }
                    if (instruction.Opcode == 31)
                    {
                        int close = flow.Ends[index];
                        int alternate = Enumerable.Range(index + 1, close - index - 1)
                            .Where(i => instructions[i].Opcode == 18 && flow.Ends[i] == close).DefaultIfEmpty(close).Single();
                        var yes = new Dictionary<uint, int>(state); var no = new Dictionary<uint, int>(state);
                        Visit(index + 1, alternate, yes);
                        if (alternate < close) Visit(alternate + 1, close, no);
                        state.Clear();
                        foreach (var item in yes)
                            if (no.TryGetValue(item.Key, out int mask) && (item.Value & mask) != 0) state[item.Key] = item.Value & mask;
                        index = close;
                        continue;
                    }
                    foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Where(o => o.Kind == Output))
                    {
                        uint register = destination.Indices[0].Immediate;
                        state.TryGetValue(register, out int mask); state[register] = mask | destination.Components;
                    }
                }
            }
        }
    }
}
