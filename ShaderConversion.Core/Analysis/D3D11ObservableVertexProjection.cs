using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11ProgramRetargeter
    {
        // Dispatch-neutral linkage for independently authenticated ordinary source or
        // generated stages. SPS remains SPS; this proves no eye mechanism or CB values.
        internal static ProgramValidationResult ValidateConsumedStageSignatureLink(byte[] vertexBytes, byte[] fragmentBytes)
        {
            if (vertexBytes == null || fragmentBytes == null) throw new ArgumentNullException();
            try
            {
                var vertex = ReadFieldProgram(vertexBytes, 1, -1);
                var fragment = ReadFieldProgram(fragmentBytes, 0, -1);
                Require((vertex.Shader.Version & 0xffffu) == (fragment.Shader.Version & 0xffffu),
                    "Source stage link requires matching validated shader models");
                var positions = vertex.Outputs.Where(output => output.SystemValue == Position).ToArray();
                Require(positions.Length == 1 && positions[0].Mask == 15 && positions[0].ComponentType == 3,
                    "Source stage link requires one complete Float32 rasterizer position");
                var written = DxbcAcyclicOutputProof.RequireWritten(vertex.Shader);
                Require(written.TryGetValue(positions[0].Register, out int positionMask) && (positionMask & 15) == 15,
                    "Source rasterizer position is not defined on every completed vertex path");
                var reads = FieldInputReadMasks(fragment);
                foreach (var read in reads)
                {
                    int declared = fragment.Inputs.Where(input => input.Register == read.Key)
                        .Aggregate(0, (mask, input) => mask | input.Mask);
                    Require((read.Value & ~declared) == 0, "Fragment execution reads an undeclared source semantic lane");
                }
                foreach (var input in fragment.Inputs)
                {
                    if (!reads.TryGetValue(input.Register, out int read)) continue;
                    int used = read & input.Mask; if (used == 0) continue;
                    if (input.SystemValue == IsFrontFace)
                    {
                        Require(input.Mask == 1 && input.ComponentType == 1,
                            "Source front-face input requires its exact rasterizer UInt32 scalar");
                        continue;
                    }
                    var matches = vertex.Outputs.Where(output => output.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase)
                        && output.SemanticIndex == input.SemanticIndex).ToArray();
                    Require(matches.Length == 1 && matches[0].SystemValue == input.SystemValue
                        && matches[0].ComponentType == input.ComponentType && (used & ~matches[0].Mask) == 0
                        && (used & matches[0].UsedMask) == 0
                        && written.TryGetValue(matches[0].Register, out int defined) && (used & ~defined) == 0,
                        "Fragment execution lacks a compatible definitely written source semantic");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // Each map associates an actual declared source CB scalar address (slot, word)
        // with its typed semantic identity. The metadata owner establishes the maps.
        // No source input value or runtime producer is inferred by this comparison.
        internal static ProgramValidationResult ValidateObservableVertexProjection(byte[] firstVertex,
            IReadOnlyDictionary<Tuple<int, int>, string> firstWords, byte[] secondVertex,
            IReadOnlyDictionary<Tuple<int, int>, string> secondWords, IReadOnlyList<byte[]> fragments)
        {
            if (firstVertex == null || secondVertex == null || firstWords == null || secondWords == null || fragments == null)
                throw new ArgumentNullException();
            try
            {
                RequireLimit(fragments.Count <= 2048 && firstWords.Count <= 16384 && secondWords.Count <= 16384,
                    "Observable vertex projection exceeds its source bounds");
                Require(fragments.Count != 0 && fragments.All(fragment => fragment != null),
                    "Observable vertex projection requires its complete paired fragment set");
                var consumers = new HashSet<string>(StringComparer.Ordinal);
                foreach (var bytes in fragments)
                {
                    var fragment = ReadFieldProgram(bytes, 0, -1);
                    var reads = FieldInputReadMasks(fragment);
                    foreach (var input in fragment.Inputs)
                        if (reads.TryGetValue(input.Register, out int mask) && (mask & input.Mask) != 0)
                            consumers.Add(Semantic(input));
                }
                var graph = new ObservableScalarGraph();
                var first = Roots(ReadFieldProgram(firstVertex, 1, -1), firstWords, consumers, graph, "first");
                var second = Roots(ReadFieldProgram(secondVertex, 1, -1), secondWords, consumers, graph, "second");
                Require(first.Count != 0, "Observable vertex projection has no rasterizer/fragment roots");
                var differences = first.Keys.Concat(second.Keys).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal)
                    .Where(key => !first.ContainsKey(key) || !second.ContainsKey(key) || first[key] != second[key]).Take(4).Select(key =>
                        !first.ContainsKey(key) || !second.ContainsKey(key) ? key + ": root absent in " + (!first.ContainsKey(key) ? "first" : "second")
                        : key + ": " + graph.DescribeDifference(first[key], second[key])).ToArray();
                Require(differences.Length == 0,
                    "Engine-selector vertex cohort changes an observable scalar expression: " + string.Join("; ", differences));
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // Compare executable words and complete outputs. The only permitted
        // code difference is a bijective rebase of whole, direct input registers
        // with the same consumed semantic and component lanes.
        // The metadata owner separately authenticates CB/resource associations.
        internal static ProgramValidationResult ValidateSameFragmentExecution(byte[] first, byte[] second)
        {
            if (first == null || second == null) throw new ArgumentNullException();
            try
            {
                var left = ReadFieldProgram(first, 0, -1); var right = ReadFieldProgram(second, 0, -1);
                var leftInstructions = left.Shader.Instructions;
                var rightInstructions = right.Shader.Instructions;
                Require(left.Shader.Version == right.Shader.Version && leftInstructions.Length == rightInstructions.Length,
                    "Engine-selector fragment cohort changes shader model or instruction count");
                Require(SameSignatures(left.Outputs, right.Outputs),
                    "Engine-selector fragment cohort changes an output signature");
                var firstInputs = ConsumedInputSignatures(left); var secondInputs = ConsumedInputSignatures(right);
                bool exactInputs = firstInputs.Count == secondInputs.Count && firstInputs.All(pair =>
                    secondInputs.TryGetValue(pair.Key, out string semantic) && semantic == pair.Value);
                if (!exactInputs)
                {
                    var mapping = RebaseConsumedInputs(firstInputs, secondInputs);
                    for (int i = 0; i < leftInstructions.Length; i++)
                        Require(RemapInputRegisters(leftInstructions[i], mapping).Words.SequenceEqual(rightInstructions[i].Words),
                            "Engine-selector fragment cohort changes code or declarations beyond the proved direct input register rebase");
                }
                else
                    for (int i = 0; i < leftInstructions.Length; i++)
                        Require(leftInstructions[i].Words.SequenceEqual(rightInstructions[i].Words),
                            "Engine-selector fragment cohort changes executable instructions");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static Dictionary<uint, uint> RebaseConsumedInputs(Dictionary<Tuple<uint, int>, string> first,
            Dictionary<Tuple<uint, int>, string> second)
        {
            Require(first.Count == second.Count, "Engine-selector fragment cohort changes the consumed input lane set");
            var lanes = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var pair in second)
            {
                Require(!lanes.ContainsKey(pair.Value), "Engine-selector fragment cohort has ambiguous consumed input ownership");
                lanes.Add(pair.Value, pair.Key.Item1);
            }
            var mapping = new Dictionary<uint, uint>();
            var used = new HashSet<uint>();
            foreach (var pair in first)
            {
                Require(lanes.TryGetValue(pair.Value, out uint register),
                    "Engine-selector fragment cohort changes an actually consumed input semantic or lane");
                lanes.Remove(pair.Value);
                uint sourceRegister = pair.Key.Item1;
                if (mapping.TryGetValue(sourceRegister, out uint prior))
                    Require(prior == register, "Engine-selector fragment cohort splits a consumed packed register");
                else
                {
                    Require(used.Add(register), "Engine-selector fragment cohort merges consumed input registers");
                    mapping.Add(sourceRegister, register);
                }
            }
            return mapping;
        }

        private static bool SameSignatures(SignatureElement[] first, SignatureElement[] second)
            => first.Length == second.Length && first.Zip(second, (a, b) => a.Name == b.Name
                && a.SemanticIndex == b.SemanticIndex && a.SystemValue == b.SystemValue
                && a.Register == b.Register && a.Mask == b.Mask && a.UsedMask == b.UsedMask && a.ComponentType == b.ComponentType).All(same => same);

        private static Dictionary<Tuple<uint, int>, string> ConsumedInputSignatures(FieldProgram program)
        {
            var result = new Dictionary<Tuple<uint, int>, string>();
            foreach (var read in FieldInputReadMasks(program))
            for (int lane = 0; lane < 4; lane++)
                if ((read.Value & 1 << lane) != 0)
                {
                    var matches = program.Inputs.Where(input => input.Register == read.Key && (input.Mask & 1 << lane) != 0).ToArray();
                    Require(matches.Length == 1 && (matches[0].UsedMask & 1 << lane) != 0,
                        "Executed fragment input lane has missing, ambiguous or compiler-unread signature ownership: v" + read.Key + "." + lane);
                    var input = matches[0];
                    // Keep exact source name spelling and lane identity. Only wholly
                    // unread signature entries/components are outside this comparison.
                    string identity = input.Name.Length + "#" + input.Name + ":" + input.SemanticIndex
                        + ":" + input.SystemValue + ":" + input.ComponentType + ":" + lane;
                    result.Add(Tuple.Create(read.Key, lane), identity);
                }
            return result;
        }

        private static string Semantic(SignatureElement value)
            => value.Name.Length + "#" + value.Name.ToUpperInvariant() + ":" + value.SemanticIndex.ToString(CultureInfo.InvariantCulture)
                + ":" + value.SystemValue.ToString(CultureInfo.InvariantCulture) + ":" + value.ComponentType.ToString(CultureInfo.InvariantCulture);

        private sealed class ObservableScalarGraph
        {
            private sealed class Expression
            {
                internal string Label, Origin;
                internal int[] Inputs;
            }
            private readonly Dictionary<string, int> identities = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly List<Expression> expressions = new List<Expression> { null };
            internal int Node(string label, int[] inputs, string origin)
            {
                string key = label.Length + "#" + label + ":" + string.Join(",", inputs);
                if (!identities.TryGetValue(key, out int value))
                {
                    RequireLimit(identities.Count < 65536, "Observable scalar graph exceeds its bound");
                    value = expressions.Count; identities.Add(key, value);
                    expressions.Add(new Expression { Label = label, Inputs = (int[])inputs.Clone(), Origin = origin });
                }
                return value;
            }
            internal int Leaf(string label, string origin) => Node(label, new int[0], origin);
            internal string DescribeDifference(int first, int second)
            {
                string path = "root";
                for (int depth = 0; depth < 24; depth++)
                {
                    var left = expressions[first]; var right = expressions[second];
                    if (left.Label != right.Label || left.Inputs.Length != right.Inputs.Length || left.Inputs.Length == 0)
                        return path + " first=" + left.Label + " (" + left.Origin + "), second=" + right.Label + " (" + right.Origin + ")";
                    // Compare positions, not value membership: repeated arguments remain ordered.
                    int index = -1;
                    for (int at = 0; at < left.Inputs.Length; at++) if (left.Inputs[at] != right.Inputs[at]) { index = at; break; }
                    if (index < 0) return path + " graph identity mismatch";
                    first = left.Inputs[index]; second = right.Inputs[index]; path += "/arg" + index;
                }
                return path + " difference exceeds diagnostic depth";
            }
        }

        private static Dictionary<string, int> Roots(FieldProgram program,
            IReadOnlyDictionary<Tuple<int, int>, string> words, ISet<string> consumers, ObservableScalarGraph graph, string vertexName)
        {
            RequireLimit(program.Shader.Instructions.Length <= 8192, "Observable vertex instruction count exceeds its bound");
            var state = new Dictionary<Tuple<int, uint, int>, int>();
            foreach (var input in program.Inputs)
            for (int lane = 0; lane < 4; lane++)
                if ((input.Mask & 1 << lane) != 0)
                {
                    var key = Tuple.Create(Input, input.Register, lane);
                    Require(!state.ContainsKey(key), "Observable vertex input semantics overlap");
                    state.Add(key, graph.Leaf("I:" + Semantic(input) + ":" + lane, vertexName + " input" + input.Register + "." + lane));
                }

            int Value(int kind, uint register, int lane)
            {
                Require(state.TryGetValue(Tuple.Create(kind, register, lane), out int value),
                    "Observable vertex expression reads an undefined scalar register");
                return value;
            }

            int Scalar(Operand operand, int logicalLane, string origin)
            {
                Require(logicalLane >= 0 && logicalLane < 4, "Observable scalar lane is outside its encoding");
                int value;
                if (operand.Kind == Immediate32)
                {
                    Require(operand.Literals.Length == 1 || operand.Literals.Length == 4, "Observable literal has an unsupported extent");
                    uint literal = operand.Literals[operand.Literals.Length == 1 ? 0 : logicalLane];
                    value = graph.Leaf("L:" + literal.ToString("x8", CultureInfo.InvariantCulture), origin);
                }
                else
                {
                    Require(operand.Selection == 1 || operand.Selection == 2,
                        "Observable register source requires a swizzle or scalar selection");
                    int lane = operand.Selection == 2 ? operand.Components : operand.Components >> (logicalLane * 2) & 3;
                    if (operand.Kind == Temp || operand.Kind == Output || operand.Kind == Input)
                    {
                        Require(operand.Indices.Length == 1 && operand.Indices[0].Relative == null,
                            "Observable vertex expression excludes indirect scalar registers");
                        value = Value(operand.Kind, operand.Indices[0].Immediate, lane);
                    }
                    else
                    {
                        Require(operand.Kind == Cb && operand.Indices.Length == 2 && operand.Indices[0].Relative == null,
                            "Observable scalar expression requires a literal, direct scalar register or typed native bank");
                        int slot = checked((int)operand.Indices[0].Immediate), row = checked((int)operand.Indices[1].Immediate);
                        Require(words.TryGetValue(Tuple.Create(slot, checked(row * 4 + lane)), out string semantic)
                            && !string.IsNullOrEmpty(semantic), "Observable vertex scalar has no exact typed source field owner");
                        var relative = operand.Indices[1].Relative;
                        if (relative != null) Require(relative.Kind == Temp && relative.Selection == 2 && relative.Modifier == 0,
                            "Observable native relative address requires its validated scalar temporary");
                        value = graph.Node("CB:" + semantic.Length + "#" + semantic,
                            relative == null ? new int[0] : new[] { Scalar(relative, 0, origin + " relative-index") }, origin);
                    }
                }
                return operand.Modifier == 0 ? value : graph.Node("MOD:" + operand.Modifier, new[] { value }, origin);
            }

            foreach (var instruction in program.Shader.Instructions)
            {
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                // LOG is a closed unary expression, retained opaquely just like EXP;
                // this comparator neither evaluates it nor broadens shared validators.
                Require((LinearFieldPropagation(instruction.Opcode) || instruction.Opcode == 47) && instruction.Operands.Length >= 2,
                    "Observable vertex projection requires closed linear source propagation at word " + instruction.Offset);
                Require(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode) == 1 && (instruction.Words[0] & 0x80000000u) == 0,
                    "Observable scalar projection requires one destination and no unqualified extended instruction");
                var destination = instruction.Operands[0];
                Require((destination.Kind == Temp || destination.Kind == Output) && destination.Indices.Length == 1
                    && destination.Indices[0].Relative == null && destination.Selection == 0 && destination.Modifier == 0,
                    "Observable vertex projection requires one ordinary masked scalar destination");
                uint operation = instruction.Words[0] & 0x00ffffffu;
                int dotWidth = instruction.Opcode == 15 ? 2 : instruction.Opcode == Dp3 ? 3 : instruction.Opcode == 17 ? 4 : 0;
                uint register = destination.Indices[0].Immediate;
                var pending = new Dictionary<int, int>();
                for (int lane = 0; lane < 4; lane++)
                    if ((destination.Components & 1 << lane) != 0)
                    {
                        string origin = vertexName + " word" + instruction.Offset + " lane" + lane;
                        var inputs = new List<int>();
                        for (int index = 1; index < instruction.Operands.Length; index++)
                            if (dotWidth == 0) inputs.Add(Scalar(instruction.Operands[index], lane, origin));
                            else for (int part = 0; part < dotWidth; part++) inputs.Add(Scalar(instruction.Operands[index], part, origin));
                        // Plain MOV is an exact scalar bit-copy. Saturated/controlled
                        // MOV stays an operation; no arithmetic is evaluated/reassociated.
                        pending.Add(lane, instruction.Opcode == Mov && (operation & 0x00fff800u) == 0 && instruction.Operands[1].Modifier == 0
                            ? inputs.Single() : graph.Node("OP:" + operation.ToString("x8", CultureInfo.InvariantCulture), inputs.ToArray(), origin));
                    }
                // Vector reads use the pre-instruction state even when lanes overlap.
                foreach (var writtenLane in pending) state[Tuple.Create(destination.Kind, register, writtenLane.Key)] = writtenLane.Value;
            }
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var output in program.Outputs.Where(output => output.SystemValue != 0 || consumers.Contains(Semantic(output))))
            for (int lane = 0; lane < 4; lane++)
                if ((output.Mask & 1 << lane) != 0)
                {
                    string key = Semantic(output) + ":" + lane;
                    Require(!result.ContainsKey(key), "Observable vertex output semantics overlap");
                    result.Add(key, Value(Output, output.Register, lane));
                }
            return result;
        }
    }
}
