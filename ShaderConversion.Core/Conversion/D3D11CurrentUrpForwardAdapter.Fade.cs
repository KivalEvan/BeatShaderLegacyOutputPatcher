using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        private sealed class FadeBlock
        {
            internal int Start, End, Register, Lane, EyeInput, EyeLane;
            internal bool InstanceCarrierEye;
            internal Operand Delta;
            internal int[] WorldInputs, WorldLanes;
            internal Dictionary<int, int> DiscardedWrites;
            internal FadeDefinitions Definitions;
            internal FadeExpression Eye, Fade;
            internal uint[] Read => Scalar(Temp, Register, Lane);
            internal uint[] Destination => Dst(Register, 1 << Lane);
            internal void RequireFade(int at)
                => Require(ReferenceEquals(Definitions.Storage(at, Temp, Register, Lane), Fade),
                    "Current screen shadows overwrite the authenticated fade before its blend");
        }

        private static FadeBlock FindFadeBlock(Shader shader, SignatureElement[] inputs,
            OriginalSpiPipelineStagePlan plan, Addresses addresses, DxbcStructuredControlFlow flow)
        {
            var definitions = new FadeDefinitions(shader, flow);
            var code = shader.Instructions;
            int[] pattern = { Ishl, Mov, Mov, Mov, Dp3, Add, Dp3, 75, Add, Mad, Mad };
            var matches = new List<FadeBlock>(); string firstFailure = null; int candidates = 0;
            for (int start = 0; start + pattern.Length < code.Length; start++)
            {
                if (!pattern.Select((opcode, offset) => code[start + offset].Opcode == opcode).All(value => value)) continue;
                RequireLimit(++candidates <= 128, "Current forward fade candidate budget exceeded");
                try { matches.Add(ReadFadeBlock(shader, inputs, plan, addresses, start, definitions)); }
                catch (UnsupportedProgramException error) { if (firstFailure == null) firstFailure = error.Message; }
            }
            Require(matches.Count == 1, matches.Count > 1
                ? "Current URP forward has ambiguous authenticated engine fade expressions"
                : "Current URP forward has no authenticated engine fade expression" + (firstFailure == null ? "" : ": " + firstFailure));
            return matches[0];
        }

        private static FadeBlock ReadFadeBlock(Shader shader, SignatureElement[] inputs,
            OriginalSpiPipelineStagePlan plan, Addresses a, int start, FadeDefinitions definitions)
        {
            var code = shader.Instructions; int end = start + 10;
            Require(definitions.Reachable(start), "Engine fade candidate is unreachable");
            foreach (int offset in new[] { 0, 1, 2, 3, 4, 6, 7, 8, 9, 10 })
                Require(ScalarDestination(code[start + offset].Operands[0]), "Engine fade scalar destination has another native shape");
            var destination = code[end].Operands[0]; int register = Register(destination), lane = ScalarLane(destination.Components);
            Require(new[] { 4, 9 }.All(offset => code[start + offset].Operands[0].Words.SequenceEqual(destination.Words))
                && new[] { 7, 8 }.All(offset => code[start + offset].Operands[0].Words.SequenceEqual(code[start + 6].Operands[0].Words)),
                "Engine fade scalar definitions do not retain their exact view-distance and radius values");
            var centerDestination = code[start + 5].Operands[0];
            Require(Direct(centerDestination, Temp) && centerDestination.Selection == 0 && centerDestination.Modifier == 0
                && new[] { 7, 11, 13, 14 }.Contains(centerDestination.Components),
                "Engine fade center difference requires three direct temporary lanes");
            var eye = definitions.Read(start, code[start].Operands[1], 0);
            var origin = ReadFadeEye(eye, inputs, shader);
            var shifted = definitions.Operation(Ishl, eye, definitions.Constant(2));
            Require(ReferenceEquals(definitions.Storage(start + 1, Temp, Register(code[start].Operands[0]),
                ScalarLane(code[start].Operands[0].Components)), shifted), "Engine fade does not retain its exact physical-eye shift");
            var world = new FadeExpression[3]; var worldInputs = new int[3]; var worldLanes = new int[3];
            var delta = code[start + 4].Operands[1];
            Require(delta.Modifier == 0 && (delta.Selection == 1 || delta.Selection == 2),
                "Engine fade camera delta has an unsupported source operand");
            var cameraDelta = new FadeExpression[3]; var centerDelta = new FadeExpression[3]; var axis = new FadeExpression[3];
            for (int component = 0; component < 3; component++)
            {
                world[component] = definitions.Read(start + 5, code[start + 5].Operands[1], component);
                Require(world[component] != null && world[component].Kind == FadeExpressionKind.Input
                    && inputs.Count(input => input.Register == world[component].Register && input.ComponentType == 3
                        && (input.Mask & (1 << world[component].Lane)) != 0) == 1,
                    "Engine fade world position is not an unmodified original Float32 input lane");
                worldInputs[component] = checked((int)world[component].Register); worldLanes[component] = world[component].Lane;
                cameraDelta[component] = definitions.Operation(Add, definitions.Negate(world[component]),
                    definitions.Buffer(plan.StereoBuffer.Value, 64, component, eye));
                centerDelta[component] = definitions.Operation(Add, world[component],
                    definitions.Negate(definitions.Buffer(a.Shadows, 25, component, null)));
                axis[component] = definitions.Buffer(plan.StereoBuffer.Value, 8 + component, 2, shifted);
                Require(ReferenceEquals(definitions.Read(start + 4, delta, component), cameraDelta[component])
                    && ReferenceEquals(definitions.Read(start, delta, component), cameraDelta[component]),
                    "Engine fade does not retain the same-eye camera-minus-world delta at replacement entry");
                Require(ReferenceEquals(definitions.Read(start + 4, code[start + 4].Operands[2], component), axis[component]),
                    "Engine fade view axis does not retain its exact physical-eye matrix reads");
            }
            var view = definitions.Operation(Dp3, cameraDelta.Concat(axis).ToArray());
            var radius = definitions.Operation(75, definitions.Operation(Dp3, centerDelta.Concat(centerDelta).ToArray()));
            var difference = definitions.Operation(Add, definitions.Negate(view), radius);
            var typedDistance = definitions.Operation(Mad, definitions.Buffer(a.Shadows, 25, 3, null), difference, view);
            var expected = definitions.Operation(Mad | 8192, typedDistance,
                definitions.Buffer(a.Shadows, 24, 2, null), definitions.Buffer(a.Shadows, 24, 3, null));
            Require(ReferenceEquals(definitions.Storage(end + 1, Temp, register, lane), expected),
                "Legacy view-distance/center/type/fade expression differs from the recognized ordered engine expression");
            var writes = new Dictionary<int, int>();
            for (int at = start; at <= end; at++)
            {
                var output = code[at].Operands[0];
                Require(Direct(output, Temp) && output.Selection == 0 && output.Modifier == 0,
                    "Engine fade replacement would discard a non-temporary or indirect write");
                int target = Register(output); writes.TryGetValue(target, out int mask); writes[target] = mask | output.Components;
            }
            writes[register] &= ~(1 << lane);
            return new FadeBlock { Start = start, End = end, Register = register, Lane = lane, Delta = delta,
                EyeInput = checked((int)origin.Item1.Register), EyeLane = origin.Item1.Lane, InstanceCarrierEye = origin.Item2,
                WorldInputs = worldInputs, WorldLanes = worldLanes, DiscardedWrites = writes, Definitions = definitions, Eye = eye, Fade = expected };
        }

        private static Tuple<FadeExpression, bool> ReadFadeEye(FadeExpression eye, SignatureElement[] inputs, Shader shader)
        {
            Require(eye != null, "Engine fade physical eye has an unknown or conflicting reaching definition");
            FadeExpression input = eye; bool instance = false;
            if (eye.Kind == FadeExpressionKind.Operation && eye.Opcode == And && eye.Arguments.Length == 2)
            {
                var constants = eye.Arguments.Where(value => value.Kind == FadeExpressionKind.Constant && value.Literal == 1).ToArray();
                Require(constants.Length == 1, "Engine fade instance parity must retain its exact UInt32 one mask");
                input = eye.Arguments.Single(value => !ReferenceEquals(value, constants[0])); instance = true;
            }
            Require(input.Kind == FadeExpressionKind.Input, "Engine fade eye is not an original input or exact instance parity");
            var signatures = inputs.Where(value => value.Register == input.Register && value.ComponentType == 1
                && value.SemanticIndex == 0 && (value.Mask & (1 << input.Lane)) != 0
                && (instance ? value.SystemValue == 0 && value.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    : value.SystemValue == RenderTargetArrayIndex && value.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase))).ToArray();
            Require(signatures.Length == 1, "Engine fade eye lacks its exact unsigned source carrier signature");
            var declarations = shader.Instructions.Where(instruction => instruction.Opcode >= 98 && instruction.Opcode <= 100
                && instruction.Operands.Length != 0 && Direct(instruction.Operands[0], Input)
                && Register(instruction.Operands[0]) == input.Register
                && (instruction.Operands[0].Components & (1 << input.Lane)) != 0).ToArray();
            Require(declarations.Length == 1 && (declarations[0].Words[0] >> 11 & 15) == 1,
                "Engine fade UInt32 carrier does not retain flat interpolation");
            return Tuple.Create(input, instance);
        }

        private static FadeDefinitions RequireFadeEyeLink(Shader vertex, SignatureElement[] vertexInputs, SignatureElement[] vertexOutputs,
            SignatureElement[] pixelInputs, Result result, out FadeExpression instance)
        {
            var inputs = vertexInputs.Where(value => value.SystemValue == InstanceId && value.ComponentType == 1
                && value.SemanticIndex == 0 && new[] { 1, 2, 4, 8 }.Contains(value.Mask)).ToArray();
            Require(inputs.Length == 1 && vertex.Instructions.Last().Opcode == Ret,
                "Current forward requires its original genuine vertex instance input");
            var definitions = new FadeDefinitions(vertex, DxbcStructuredControlFlow.Create(vertex), result.MainLight);
            var physical = definitions.InputValue(inputs[0].Register, ScalarLane(inputs[0].Mask));
            var one = definitions.Constant(1);
            bool Eye(FadeExpression value) => ReferenceEquals(value, definitions.Operation(And, physical, one))
                || ReferenceEquals(value, definitions.Operation(And, one, physical));
            var layers = vertexOutputs.Where(value => value.SystemValue == RenderTargetArrayIndex && value.ComponentType == 1
                && value.SemanticIndex == 0 && new[] { 1, 2, 4, 8 }.Contains(value.Mask)).ToArray();
            Require(layers.Length == 1 && Eye(definitions.Storage(vertex.Instructions.Length - 1, Output,
                checked((int)layers[0].Register), ScalarLane(layers[0].Mask))),
                "Current forward original vertex layer is not genuine physical-instance parity");
            var consumers = pixelInputs.Where(value => value.Register == result.EyeInput && value.ComponentType == 1
                && (value.Mask & (1 << result.EyeLane)) != 0
                && (result.InstanceCarrierEye ? value.SystemValue == 0 && value.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    : value.SystemValue == RenderTargetArrayIndex && value.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase))).ToArray();
            Require(consumers.Length == 1, "Current forward fade carrier lost its original fragment signature");
            var producers = vertexOutputs.Where(value => value.Name.Equals(consumers[0].Name, StringComparison.OrdinalIgnoreCase)
                && value.SemanticIndex == consumers[0].SemanticIndex && value.SystemValue == consumers[0].SystemValue
                && value.ComponentType == 1 && new[] { 1, 2, 4, 8 }.Contains(value.Mask)).ToArray();
            Require(producers.Length == 1, "Current forward fade carrier has no exact unique vertex producer");
            var produced = definitions.Storage(vertex.Instructions.Length - 1, Output,
                checked((int)producers[0].Register), ScalarLane(producers[0].Mask));
            Require(result.InstanceCarrierEye ? ReferenceEquals(produced, physical) : Eye(produced),
                "Current forward fragment eye does not originate in the same physical instance as its vertex layer");
            instance = physical;
            return definitions;
        }

        private static bool ScalarDestination(Operand operand) => Direct(operand, Temp) && operand.Selection == 0
            && operand.Modifier == 0 && new[] { 1, 2, 4, 8 }.Contains(operand.Components);
        private static int ScalarLane(int mask) => new[] { 1, 2, 4, 8 }.ToList().IndexOf(mask);
        private enum FadeExpressionKind { Input, Constant, Buffer, Negate, Operation }
        private sealed class FadeExpression
        {
            internal int Id, Lane, Opcode;
            internal uint Register, Row, Literal;
            internal FadeExpressionKind Kind;
            internal FadeExpression[] Arguments;
        }

        // Resolve only demanded lane definitions. A loop can carry a lane unchanged, but
        // missing or conflicting writes and cyclic value expressions stay unknown.
        private sealed class FadeDefinitions
        {
            private const int MaximumWork = 65536, MaximumDepth = 256;
            private readonly Shader shader;
            private readonly bool receiverVertex;
            private readonly List<int>[] predecessors;
            private readonly bool[] reachable;
            private readonly Dictionary<Tuple<int, int, int, int>, FadeExpression> definitions = new Dictionary<Tuple<int, int, int, int>, FadeExpression>();
            private readonly HashSet<Tuple<int, int, int, int>> active = new HashSet<Tuple<int, int, int, int>>();
            private readonly Dictionary<string, FadeExpression> expressions = new Dictionary<string, FadeExpression>(StringComparer.Ordinal);
            private int work, depth;
            internal FadeDefinitions(Shader shader, DxbcStructuredControlFlow flow, bool receiverVertex = false)
            {
                this.receiverVertex = receiverVertex;
                this.shader = shader; int count = shader.Instructions.Length;
                predecessors = Enumerable.Range(0, count + 1).Select(_ => new List<int>()).ToArray();
                reachable = new bool[count + 1];
                for (int at = 0; at < count; at++) foreach (int next in flow.Successors[at]) predecessors[next].Add(at);
                var pending = new Stack<int>(); pending.Push(0);
                while (pending.Count != 0)
                {
                    int at = pending.Pop(); if (reachable[at]) continue; reachable[at] = true;
                    if (at < count) foreach (int next in flow.Successors[at]) pending.Push(next);
                }
            }
            internal bool Reachable(int at) => at >= 0 && at < reachable.Length && reachable[at];
            private void Spend() => RequireLimit(++work <= MaximumWork, "Current forward fade definition work budget exceeded");
            private FadeExpression Intern(string key, FadeExpression value)
            {
                if (expressions.TryGetValue(key, out var prior)) return prior;
                Spend(); value.Id = expressions.Count + 1; expressions.Add(key, value); return value;
            }
            internal FadeExpression InputValue(uint register, int lane) => Intern("I:" + register + ":" + lane,
                new FadeExpression { Kind = FadeExpressionKind.Input, Register = register, Lane = lane });
            internal FadeExpression Constant(uint value) => Intern("C:" + value,
                new FadeExpression { Kind = FadeExpressionKind.Constant, Literal = value });
            internal FadeExpression Buffer(int register, int row, int lane, FadeExpression relative)
                => Intern("B:" + register + ":" + row + ":" + lane + ":" + (relative?.Id ?? 0),
                    new FadeExpression { Kind = FadeExpressionKind.Buffer, Register = checked((uint)register), Row = checked((uint)row),
                        Lane = lane, Arguments = relative == null ? new FadeExpression[0] : new[] { relative } });
            internal FadeExpression Negate(FadeExpression value) => value == null ? null : Intern("N:" + value.Id,
                new FadeExpression { Kind = FadeExpressionKind.Negate, Arguments = new[] { value } });
            internal FadeExpression Operation(int opcode, params FadeExpression[] arguments)
                => arguments.Any(value => value == null) ? null : Intern("O:" + opcode + ":" + string.Join(",", arguments.Select(value => value.Id)),
                    new FadeExpression { Kind = FadeExpressionKind.Operation, Opcode = opcode, Arguments = arguments });
            internal FadeExpression Read(int at, Operand operand, int position)
            {
                if (operand.Modifier != 0 && operand.Modifier != 1) return null;
                int lane = operand.Selection == 2 ? operand.Components : operand.Selection == 1 ? operand.Components >> (position * 2) & 3 : position;
                FadeExpression value = null;
                if (operand.Kind == Immediate32)
                {
                    if (operand.Literals.Length == 1 || lane < operand.Literals.Length) value = Constant(operand.Literals[operand.Literals.Length == 1 ? 0 : lane]);
                }
                else if (Direct(operand, Input)) value = InputValue(operand.Indices[0].Immediate, lane);
                else if (Direct(operand, Temp) || Direct(operand, Output)) value = Storage(at, operand.Kind, Register(operand), lane);
                else if (operand.Kind == Cb && operand.Indices.Length == 2 && operand.Indices[0].Relative == null)
                {
                    var index = operand.Indices[1];
                    var relative = index.Relative == null ? null : Read(at, index.Relative, 0);
                    if (index.Relative == null || relative != null) value = Buffer(Register(operand), checked((int)index.Immediate), lane, relative);
                }
                return operand.Modifier == 1 ? Negate(value) : value;
            }
            internal FadeExpression Storage(int before, int kind, int register, int lane)
            {
                var key = Tuple.Create(before, kind, register, lane);
                if (definitions.TryGetValue(key, out var known)) return known;
                RequireLimit(depth < MaximumDepth, "Current forward fade expression depth exceeded");
                Require(!active.Contains(key), "Current forward fade has a cyclic reaching definition");
                depth++; active.Add(key);
                try
                {
                    var visited = new HashSet<int>(); var pending = new Stack<int>();
                    pending.Push(before); var roots = new HashSet<int>(); bool missing = false;
                    while (pending.Count != 0)
                    {
                        Spend(); int at = pending.Pop();
                        if (!visited.Add(at)) continue;
                        if (at == 0 || !Reachable(at)) { missing = true; break; }
                        foreach (int predecessor in predecessors[at])
                        {
                            if (!Reachable(predecessor)) continue;
                            var instruction = shader.Instructions[predecessor];
                            int count = IsDeclaration(instruction.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                            if (instruction.Operands.Take(count).Any(destination => Direct(destination, kind) && Register(destination) == register
                                && destination.Selection == 0 && (destination.Components & (1 << lane)) != 0)) roots.Add(predecessor);
                            else pending.Push(predecessor);
                        }
                    }
                    FadeExpression result = null; bool first = true;
                    if (!missing) foreach (int root in roots)
                    {
                        var value = Written(root, lane);
                        if (first) { result = value; first = false; }
                        else if (!ReferenceEquals(result, value)) { result = null; break; }
                    }
                    definitions.Add(key, result); return result;
                }
                finally { active.Remove(key); depth--; }
            }
            private FadeExpression Written(int at, int lane)
            {
                var instruction = shader.Instructions[at]; int operation = (int)(instruction.Words[0] & 0x00ffffffu);
                if (DxbcStructuredControlFlow.DestinationCount(instruction.Opcode) != 1
                    || operation != instruction.Opcode && operation != (Mad | 8192)) return null;
                var operands = instruction.Operands;
                if (instruction.Opcode == Mov) return Read(at, operands[1], lane);
                if (instruction.Opcode == Dp3) return Operation(operation, Enumerable.Range(0, 3).Select(component => Read(at, operands[1], component))
                    .Concat(Enumerable.Range(0, 3).Select(component => Read(at, operands[2], component))).ToArray());
                if (instruction.Opcode == Add || instruction.Opcode == Mul || instruction.Opcode == And || instruction.Opcode == Ishl
                    || instruction.Opcode == Divide)
                    return Operation(operation, Read(at, operands[1], lane), Read(at, operands[2], lane));
                if (receiverVertex && instruction.Opcode == Bfi)
                    return Operation(operation, Read(at, operands[1], lane), Read(at, operands[2], lane),
                        Read(at, operands[3], lane), Read(at, operands[4], lane));
                if (instruction.Opcode == Mad) return Operation(operation, Read(at, operands[1], lane), Read(at, operands[2], lane), Read(at, operands[3], lane));
                if (instruction.Opcode == 75 || instruction.Opcode == UnsignedToFloat) return Operation(operation, Read(at, operands[1], lane));
                return null;
            }
        }
    }
}
