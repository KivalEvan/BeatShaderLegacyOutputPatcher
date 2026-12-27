using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Current renderer/no-proxy and realtime-unoccluded premises are supplied separately.
    // This proves only the exact unchanged consumer expression, never original native words.
    internal static class DxbcDisabledProxyVolumeReadProof
    {
        internal static HashSet<int> Verify(byte[] bytes, OriginalSpiPipelineStagePlan plan, int volume, int selector, int selectorOffset, int texture)
            => VerifyRealtime(DxbcOriginalPipelineFormat.Parse(bytes, 0), plan, volume, selector, selectorOffset, texture, null, out _);

        // Only the native instanced route supplies the separately authenticated
        // unity_Builtins2Array slot. All other callers retain the literal-one proof.
        internal static HashSet<int> VerifyRealtime(DxbcOriginalPipelineFormat.Decoded decoded, OriginalSpiPipelineStagePlan plan,
            int volume, int selector, int selectorOffset, int texture, int? instanceSh, out int instanceAttenuation)
        {
            var code = decoded.Shader.Instructions;
            instanceAttenuation = -1;
            var flow = DxbcStructuredControlFlow.Create(decoded.Shader);
            bool Plain(Operand value) => value.Indices.All(index => index.Relative == null
                || index.Relative.Kind != Cb && index.Relative.Kind != Resource && Plain(index.Relative));
            Require(code.All(i => i.Opcode != 4 && i.Opcode != 5 && i.Opcode != 44
                && i.Operands.Take(DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                    .All(value => value.Kind != Temp || value.Indices.Length == 1 && value.Indices[0].Relative == null)
                && i.Operands.All(value => Plain(value)
                    && (value.Kind != Resource && value.Kind != Sampler || value.Indices.Length == 1 && value.Indices[0].Relative == null)
                    && (value.Kind != Cb || value.Indices.Length == 2 && value.Indices[0].Relative == null
                        && (value.Indices[0].Immediate != volume && value.Indices[0].Immediate != selector || value.Indices[1].Relative == null)))),
                "Disabled proxy-volume proof requires direct owned bindings and excludes calls or embedded native addresses");
            bool CbAt(Operand value, int slot, int row) => value.Kind == Cb && value.Modifier == 0 && value.Indices.Length == 2
                && value.Indices.All(index => index.Relative == null) && value.Indices[0].Immediate == slot && value.Indices[1].Immediate == row;
            bool ScalarTemp(Operand value, int register, int lane) => value.Kind == Temp && value.Modifier == 0 && value.Selection == 2
                && value.Components == lane && value.Indices.Length == 1 && value.Indices[0].Relative == null && value.Indices[0].Immediate == register;
            var conditions = new Dictionary<int, (int Register, int Mask)>();
            for (int at = 0; at + 1 < code.Length; at++)
            {
                var eq = code[at]; var branch = code[at + 1];
                if (eq.Opcode != 24 || eq.Words[0] != 0x08000018u || eq.Operands.Length != 3
                    || branch.Opcode != 31 || (branch.Words[0] & 0x00ffffffu) != 0x0004001fu || branch.Operands.Length != 1) continue;
                var dst = eq.Operands[0]; var cb = eq.Operands[1]; var literal = eq.Operands[2];
                if (dst.Kind != Temp || dst.Selection != 0 || dst.Modifier != 0 || dst.Indices.Length != 1 || dst.Indices[0].Relative != null
                    || dst.Components <= 0 || dst.Components > 8 || (dst.Components & (dst.Components - 1)) != 0
                    || !CbAt(cb, volume, 0) || cb.Selection != 2 || cb.Components != 0
                    || literal.Kind != Immediate32 || literal.Modifier != 0 || literal.Literals.Length != 1 || literal.Literals[0] != 0x3f800000u
                    || !ScalarTemp(branch.Operands[0], checked((int)dst.Indices[0].Immediate), Enumerable.Range(0, 4).Single(lane => dst.Components == 1 << lane))) continue;
                conditions.Add(at, (checked((int)dst.Indices[0].Immediate), dst.Components));
            }
            Require(conditions.Count != 0, "Disabled proxy-volume proof requires a direct Float32 equality-to-one followed by its exact IF_NZ");
            var selectedBranches = new HashSet<int>();
            // The compiler can reuse or independently recompute the enable test. A
            // branch is false only if every path to it still owns an exact test result.
            foreach (var test in conditions.Values.Distinct())
            {
                int lane = Enumerable.Range(0, 4).Single(value => test.Mask == 1 << value);
                var ownership = new byte[code.Length];
                var predicateWork = new Stack<(int Instruction, bool Exact)>();
                predicateWork.Push((0, false));
                while (predicateWork.Count != 0)
                {
                    var state = predicateWork.Pop(); int at = state.Instruction;
                    if (at == code.Length) continue;
                    byte bit = state.Exact ? (byte)2 : (byte)1;
                    if ((ownership[at] & bit) != 0) continue;
                    ownership[at] |= bit;
                    bool exact = state.Exact;
                    var instruction = code[at];
                    if (conditions.TryGetValue(at, out var condition) && condition == test) exact = true;
                    else foreach (var destination in instruction.Operands.Take(DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)))
                        if (destination.Kind == Temp && destination.Indices[0].Immediate == test.Register
                            && (destination.Selection != 0 || (destination.Components & test.Mask) != 0)) exact = false;
                    foreach (int next in flow.Successors[at]) predicateWork.Push((next, exact));
                }
                for (int at = 0; at < code.Length; at++)
                    if (ownership[at] == 2 && code[at].Opcode == 31 && (code[at].Words[0] & 0x00ffffffu) == 0x0004001fu
                        && code[at].Operands.Length == 1 && ScalarTemp(code[at].Operands[0], test.Register, lane))
                        selectedBranches.Add(at);
            }
            Require(conditions.Keys.All(at => selectedBranches.Contains(at + 1)), "An exact adjacent proxy-volume guard lost its predicate definition");
            var forbidden = new HashSet<int>(); var selectorReads = new List<Tuple<int, int>>();
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at]; if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int pos = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); pos < instruction.Operands.Length; pos++)
                {
                    var value = instruction.Operands[pos];
                    if (value.Kind == Resource && value.Indices[0].Immediate == texture) forbidden.Add(at);
                    if (value.Kind != Cb || value.Indices.Length != 2) continue;
                    int slot = checked((int)value.Indices[0].Immediate);
                    int row = checked((int)value.Indices[1].Immediate * 16);
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, pos, plan.Textures);
                    if (slot == volume && !(pos == 1 && row == 0 && mask == 1 && conditions.ContainsKey(at))) forbidden.Add(at);
                    if (slot == selector && Enumerable.Range(0, 4).Any(lane => (mask & 1 << lane) != 0
                        && row + 4 * lane >= selectorOffset && row + 4 * lane < selectorOffset + 16)) selectorReads.Add(Tuple.Create(at, pos));
                }
            }
            var reachable = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(0);
            while (pending.Count != 0)
            {
                int at = pending.Pop(); if (at == code.Length || !reachable.Add(at)) continue;
                if (selectedBranches.Contains(at)) pending.Push(flow.Successors[at][1]);
                else foreach (int next in flow.Successors[at]) pending.Push(next);
            }
            Require(!forbidden.Any(reachable.Contains), "Proxy-volume fields or resource remain reachable with its exact enable value zero");
            Require(selectorReads.Count == 1, "Realtime occlusion selector must have exactly one executable consumer");
            var read = selectorReads.Single(); var dot = code[read.Item1];
            Require(dot.Opcode == 17 && dot.Words[0] == 0x08002011u && dot.Operands.Length == 3 && read.Item2 >= 1
                && CbAt(dot.Operands[read.Item2], selector, selectorOffset / 16)
                && selectorOffset % 16 == 0 && dot.Operands[read.Item2].Selection == 1 && dot.Operands[read.Item2].Components == 228,
                "Realtime occlusion requires the exact sole DP4_SAT of the full native selector");
            var ones = dot.Operands[3 - read.Item2];
            Require(ones.Kind == Temp && ones.Modifier == 0 && ones.Selection == 1 && ones.Components == 228
                && ones.Indices.Length == 1 && ones.Indices[0].Relative == null,
                "Realtime occlusion requires the disabled-volume full-vector result");
            int raw = checked((int)ones.Indices[0].Immediate);
            // CheckLink has proved the logical object index. In the seven-row native
            // instance SH record only SHC.w at +6 carries legacy baked attenuation.
            // Some compilers materialize the linked object index inside the disabled
            // arm instead of before the volume test. No branch or extra use may intervene.
            bool LocalInstanceIndex(int at, Operand index)
            {
                if (at < 4 || index == null || index.Kind != Temp || index.Selection != 2 || index.Modifier != 0
                    || index.Indices.Length != 1 || index.Indices[0].Relative != null || !plan.Stereo || !plan.BaseBuffer.HasValue)
                    return false;
                int register = checked((int)index.Indices[0].Immediate), lane = index.Components;
                bool Writes(Operand d) => d.Kind == Temp && d.Modifier == 0 && d.Selection == 0
                    && d.Components == 1 << lane && d.Indices[0].Immediate == register;
                bool Literal(Operand o, uint n) => o.Kind == Immediate32 && o.Modifier == 0
                    && o.Literals.Length == 1 && o.Literals[0] == n;
                var shift = code[at - 3]; var add = code[at - 2]; var scale = code[at - 1];
                if (shift.Opcode != 85 || add.Opcode != 30 || scale.Opcode != Imul) return false;
                var input = shift.Operands[1]; var basis = add.Operands[2];
                return Writes(shift.Operands[0]) && input.Kind == Input && input.Selection == 2 && input.Modifier == 0
                    && input.Indices.Length == 1 && input.Indices[0].Relative == null && Literal(shift.Operands[2], 1)
                    && decoded.Inputs.Any(s => s.SystemValue == 0 && s.ComponentType == 1 && s.Register == input.Indices[0].Immediate
                        && (s.Mask & (1 << input.Components)) != 0)
                    && Writes(add.Operands[0]) && ScalarTemp(add.Operands[1], register, lane)
                    && CbAt(basis, plan.BaseBuffer.Value, 0) && basis.Selection == 2 && basis.Components == 0
                    && scale.Operands[0].Kind == Null && Writes(scale.Operands[1])
                    && ScalarTemp(scale.Operands[2], register, lane) && Literal(scale.Operands[3], 7);
            }
            bool InstanceSplat(int at, Operand value)
            {
                if (!instanceSh.HasValue || at < 1 || at + 2 != read.Item1 || code[at + 1].Opcode != 21) return false;
                int start = at;
                if (code[at - 1].Opcode != 18)
                {
                    if (value.Kind != Cb || !LocalInstanceIndex(at, value.Indices[1].Relative)) return false;
                    start -= 3;
                }
                if (code[start - 1].Opcode != 18 || !selectedBranches.Any(branch => flow.Successors[branch][1] == start
                    && flow.Ends[branch] == at + 1)) return false;
                return value.Kind == Cb && value.Modifier == 0 && value.Indices.Length == 2 &&
                    value.Indices[0].Relative == null && value.Indices[0].Immediate == instanceSh.Value &&
                    value.Indices[1].Relative != null && value.Indices[1].Immediate == 6 &&
                    (value.Selection == 2 && value.Components == 3 || value.Selection == 1 && value.Components == 255)
                    && plan.Buffers.Any(b => b.Register == instanceSh.Value && b.ElementStrideRows == 7);
            }
            var states = new HashSet<Tuple<int, bool>>(); var work = new Stack<Tuple<int, bool>>(); work.Push(Tuple.Create(0, false));
            while (work.Count != 0)
            {
                var state = work.Pop(); int at = state.Item1;
                if (at == code.Length || !states.Add(state)) continue;
                bool known = state.Item2; var instruction = code[at];
                if (at == read.Item1) Require(known, "Disabled-volume exact ones do not dominate every selector consumer path");
                foreach (var destination in instruction.Operands.Take(DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)))
                    if (destination.Kind == Temp && destination.Indices.Length == 1 && destination.Indices[0].Immediate == raw)
                    {
                        bool fullMove = instruction.Opcode == Mov && instruction.Operands.Length == 2 &&
                            destination.Selection == 0 && destination.Components == 15;
                        known = fullMove && instruction.Operands[1].Kind == Immediate32 && instruction.Operands[1].Modifier == 0
                            && instruction.Operands[1].Literals.Length == 4 && instruction.Operands[1].Literals.All(value => value == 0x3f800000u);
                        if (!known && fullMove && InstanceSplat(at, instruction.Operands[1]))
                        {
                            known = true;
                            instanceAttenuation = read.Item1;
                        }
                    }
                if (selectedBranches.Contains(at)) work.Push(Tuple.Create(flow.Successors[at][1], known));
                else foreach (int next in flow.Successors[at]) work.Push(Tuple.Create(next, known));
            }
            Require(reachable.Contains(read.Item1), "Realtime occlusion consumer is not in the qualified current renderer path");
            return new HashSet<int>(conditions.Keys);
        }
    }
}
