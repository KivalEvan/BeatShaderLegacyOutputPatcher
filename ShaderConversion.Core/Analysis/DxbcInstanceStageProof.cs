using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Proved original Q=V+B and bounded positive constant row strides.
    // Metadata-derived fields still require exact reaching definitions; no arbitrary range inference.
    internal sealed class DxbcInstanceStageProof
    {
        internal readonly HashSet<Instruction> VertexInputUses = new HashSet<Instruction>();
        internal int InputRegister;
        private sealed class Fact
        {
            internal Instruction Definition;
            internal int Stride;
        }
        private sealed class State
        {
            internal Dictionary<ulong, Fact> Values = new Dictionary<ulong, Fact>();
            internal bool CarrierWritten;
            internal State Copy() => new State { Values = new Dictionary<ulong, Fact>(Values), CarrierWritten = CarrierWritten };
        }
        private sealed class Branch
        {
            internal State Entry, Then;
        }

        internal static SignatureElement Carrier(SignatureElement[] signature, bool genuine)
        {
            var found = signature.Where(s => s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) || s.SystemValue == InstanceId).ToArray();
            Require(found.Length == 1 && found[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                && found[0].SemanticIndex == 0 && found[0].ComponentType == 1 && found[0].Mask == 1
                && found[0].SystemValue == (genuine ? InstanceId : 0) && found[0].Register < (genuine ? 16u : 32u),
                "Original instance stage requires one exact scalar UInt32 carrier signature");
            return found[0];
        }

        // A signature record alone transfers no value. Prove the exact lane has neither a declaration
        // nor an executable use before treating an authored UInt32 carrier as absent from instance addressing.
        internal static bool IsSignatureOnlyCarrier(Shader shader, SignatureElement[] signature, bool output, bool genuine = false)
        {
            var carriers = signature.Where(element => element.SystemValue == InstanceId
                || element.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (carriers.Length != 1) return false;
            var carrier = carriers[0];
            if (!carrier.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) || carrier.SemanticIndex != 0
                || carrier.SystemValue != (genuine ? InstanceId : 0) || carrier.ComponentType != 1
                || carrier.Register >= (genuine ? 16u : 32u) || !new[] { 1, 2, 4, 8 }.Contains(carrier.Mask)
                || genuine && carrier.Mask != 1 || (output ? (carrier.Mask & ~carrier.UsedMask) != 0 : carrier.UsedMask != 0)) return false;
            foreach (var instruction in shader.Instructions)
            foreach (var operand in instruction.Operands.SelectMany(value => value.Walk()))
            {
                if (operand.Kind != (output ? Output : Input) || operand.Indices.Length != 1
                    || operand.Indices[0].Relative != null || operand.Indices[0].Immediate != carrier.Register) continue;
                int mask = operand.Selection == 0 ? operand.Components : operand.Selection == 2 ? 1 << operand.Components : 0;
                if (operand.Selection == 1)
                    for (int lane = 0; lane < 4; lane++) mask |= 1 << (operand.Components >> (2 * lane) & 3);
                if ((mask & carrier.Mask) != 0) return false;
            }
            return true;
        }

        internal static DxbcInstanceStageProof RequireReadable(Shader shader, SignatureElement[] inputs, SignatureElement[] outputs,
            ProgramRetargetingPlan plan, Dictionary<uint, Tuple<uint, bool>> declarations, Func<Instruction, int, int> readMask)
        {
            var instance = plan.InstanceStage;
            if (instance == null) return null;
            Require(!instance.UsesIdentityOnlyVertex && !instance.UsesStaticInstanceArrays,
                "Static instance vertices require complete original-source preservation proof, not instance retargeting");
            Require(plan.ObjectInstancing == null && plan.Stage == instance.Stage && plan.PerEyeScalarTail == null && plan.SignedScalarInputRanges.Count == 0
                && plan.StereoInstancing == (instance.Mode == OriginalObjectInstanceMode.PairedStereo), "Incompatible original instance stage plan");
            var input = instance.RequiresGenuineVertexInstanceId || instance.TransfersInstanceId ? Carrier(inputs, plan.Stage == 1) : null;
            if (instance.UsesFixedFirstObjectElement)
                Require((!inputs.Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                        || IsSignatureOnlyCarrier(shader, inputs, false, true))
                    && !outputs.Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                    "Fixed element0 object matrices require no consumed original instance input or output");
            var output = plan.Stage == 1 && instance.TransfersInstanceId ? Carrier(outputs, false) : null;
            if (!instance.TransfersInstanceId)
                Require(!(plan.Stage == 1 ? outputs : inputs).Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", System.StringComparison.OrdinalIgnoreCase))
                    || IsSignatureOnlyCarrier(shader, plan.Stage == 1 ? outputs : inputs, plan.Stage == 1),
                    "Original instance transfer was declared absent but has a declared or consumed carrier");
            var proof = new DxbcInstanceStageProof { InputRegister = input == null ? -1 : (int)input.Register };
            // A terminating fragment arm has no outgoing carrier. The existing
            // intersection at endif can only discard facts from that arm. Never
            // relax the single return required to prove a vertex carrier write.
            int returns = shader.Instructions.Count(i => i.Opcode == Ret);
            Require((returns == 1 || plan.Stage == 0 && !instance.AllowsInstanceIndependentLoops) && shader.Instructions.Last().Opcode == Ret
                && !shader.Instructions.Any(i => (!instance.AllowsInstanceIndependentLoops && (i.Opcode == 48 || i.Opcode == 22 || i.Opcode == Break || i.Opcode == 3)) || DxbcStructuredControlFlow.IsSwitchToken(i.Opcode)),
                "Original instance definitions require supported structured control flow and a terminal return");
            var flow = DxbcStructuredControlFlow.Create(shader);
            if (returns > 1) DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(shader, outputs, flow);
            var inputDeclarations = shader.Instructions.Where(i => i.Opcode >= 95 && i.Opcode <= 100 && i.Operands[0].Kind == Input && input != null && i.Operands[0].Indices.Last().Immediate == input.Register).ToArray();
            Require(inputDeclarations.Length == (instance.RequiresGenuineVertexInstanceId || instance.BaseBufferRegister.HasValue ? 1 : 0), "Instance carrier declaration/use mismatch");
            if (inputDeclarations.Length != 0)
            {
                var d = inputDeclarations[0];
                Require(plan.Stage == 1 ? d.Opcode == DclInputSgv && d.Suffix.SequenceEqual(new[] { InstanceId })
                    : d.Opcode == 98 && (d.Words[0] & 0x00fff800u) == 0x800u && d.Suffix.Length == 0,
                    "Original fragment instance carrier must be flat, not interpolated or system-generated");
                Require(d.Operands[0].Components == 1 && d.Operands[0].Modifier == 0, "Non-scalar original instance declaration");
            }
            Require(input == null || input.UsedMask == (instance.BaseBufferRegister.HasValue ? 1 : 0), "Original instance signature does not describe actual use");
            if (output != null) Require(output.UsedMask == 14, "Original vertex carrier must write its scalar component");
            var bindings = instance.Arrays.ToDictionary(b => (uint)b.Register);
            bool metadataDerived = instance.Arrays.Count != 0 && instance.Arrays.All(array => array.Metadata != null);
            var observed = new Dictionary<uint, int[]>();
            foreach (var array in instance.Arrays)
            {
                var b = plan.Buffers.SingleOrDefault(v => v.Register == array.Register);
                Require(b != null && b.Rows == array.ByteSize / 16 && b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(array.ReadableMasks)
                    && declarations.TryGetValue((uint)array.Register, out var d) && d.Item1 == array.DeclaredRows
                    && d.Item2 == !instance.UsesFixedFirstObjectElement,
                    "Original instance array requires its exact metadata, declared prefix and read masks");
                Require(plan.StereoBuffer != array.Register && plan.EyeLocations.All(e => e.Register != array.Register), "Instance array overlaps eye data");
                if (array.Metadata != null)
                    Require(array.Profile == OriginalInstanceArrayProfile.MetadataDerived && array.Register == array.Metadata.Register
                        && array.ElementStrideBytes == array.Metadata.ElementStrideBytes && array.DeclaredRows <= array.ByteSize / 16
                        && array.ReadableMasks.Count == array.Metadata.DeclaredMasks.Count
                        && array.ReadableMasks.Select((mask, row) => (mask & ~array.Metadata.DeclaredMasks[row]) == 0).All(valid => valid),
                        "Metadata-derived array differs from its declared original members");
                observed.Add((uint)array.Register, new int[array.ReadableMasks.Count]);
            }
            if (instance.BaseBufferRegister.HasValue)
            {
                var b = plan.Buffers.SingleOrDefault(v => v.Register == instance.BaseBufferRegister);
                Require(b != null && b.Rows == 1 && b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(new[] { 1 })
                    && declarations.TryGetValue((uint)b.Register, out var d) && d.Item1 == 1 && !d.Item2
                    && plan.StereoBuffer != b.Register && plan.EyeLocations.All(e => e.Register != b.Register), "Original scalar Int32 base binding is not exact");
            }
            var state = new State(); var branches = new Stack<Branch>(); var loopEntries = new Stack<State>();
            int inputReads = 0, baseReads = 0, writes = 0, additions = 0;
            for (int at = 0; at < shader.Instructions.Length; at++)
            {
                var instruction = shader.Instructions[at]; if (IsDeclaration(instruction.Opcode)) continue;
                int op = instruction.Opcode;
                bool inLoop = flow.EnclosingLoops[at] >= 0;
                if (op == 48)
                {
                    Require(instance.AllowsInstanceIndependentLoops, "Original instance loop has no measured opt-in");
                    var stable = state.Copy();
                    for (int i = at + 1; i < flow.Ends[at]; i++)
                    foreach (var destination in shader.Instructions[i].Operands.Take(DxbcStructuredControlFlow.DestinationCount(shader.Instructions[i].Opcode)).Where(o => o.Kind == Temp))
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                        stable.Values.Remove(destination.Indices[0].Immediate * 4UL + (uint)lane);
                    loopEntries.Push(stable);
                }
                else if (op == 22)
                {
                    Require(loopEntries.Count > 0, "Unbalanced original instance-independent loop");
                    state = loopEntries.Pop();
                }
                if (op == 31) branches.Push(new Branch { Entry = state.Copy() });
                else if (op == 18) { var branch = branches.Peek(); branch.Then = state; state = branch.Entry.Copy(); }
                else if (op == 21)
                {
                    var branch = branches.Pop(); var other = branch.Then ?? branch.Entry;
                    state.Values = state.Values.Where(v => other.Values.TryGetValue(v.Key, out var f) && ReferenceEquals(f, v.Value)).ToDictionary(v => v.Key, v => v.Value);
                    state.CarrierWritten &= other.CarrierWritten;
                }
                bool add = op == 30 && instruction.Operands.Length == 3 && ScalarDestination(instruction.Operands[0])
                    && input != null && Scalar(instruction.Operands[1], Input, input.Register, 0) && IsBase(instruction.Operands[2], instance.BaseBufferRegister)
                    && (instruction.Words[0] & 0x00fff800u) == 0;
                bool forward = output != null && op == Mov && instruction.Operands.Length == 2
                    && IsRegister(instruction.Operands[0], Output, output.Register) && instruction.Operands[0].Components == 1
                    && Scalar(instruction.Operands[1], Input, input.Register, 0) && (instruction.Words[0] & 0x00fff800u) == 0;
                Require(!inLoop || !add && !forward, "Original instance/base definitions cannot occur within loops");
                if (add) additions++;
                int destinations = DxbcStructuredControlFlow.DestinationCount(op);
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    foreach (var nested in operand.Walk())
                    {
                        if (input != null && nested.Kind == Input && nested.Indices.Last().Immediate == input.Register)
                        {
                            Require(position == 1 && nested == operand && (add || forward), "Unproved original instance input use");
                            inputReads++;
                            if (plan.Stage == 1) proof.VertexInputUses.Add(instruction);
                        }
                        if (nested.Kind == Output && output != null && nested.Indices[0].Immediate == output.Register)
                        {
                            Require(position == 0 && forward && !state.CarrierWritten, "Modified or branch-redefined instance carrier write");
                            state.CarrierWritten = true; writes++;
                        }
                        if (nested.Kind != Cb) continue;
                        if (nested.Indices[0].Immediate == instance.BaseBufferRegister)
                        { Require(add && position == 2 && nested == operand, "Unproved additional original base read"); baseReads++; }
                        if (!bindings.TryGetValue(nested.Indices[0].Immediate, out var array)) continue;
                        Require(!inLoop, "Original instance array reads cannot occur within an instance-independent loop");
                        // The measured material Color.rgb subtraction is a float ADD
                        // with source NEG; retain its modifier bits and original lanes.
                        bool materialColorNegate = op == Add && nested.Modifier == 1
                            && (array.Profile == OriginalInstanceArrayProfile.MaterialColorControls && nested.Indices[1].Immediate == 1
                                || array.Profile == OriginalInstanceArrayProfile.AuthoredTextureColorControls && nested.Indices[1].Immediate == 4 && readMask(instruction, position) == 1);
                        bool vertexScalarNegate = plan.Stage == 1 && array.Profile == OriginalInstanceArrayProfile.AuthoredScalar
                            && op == Mad && nested.Modifier == 1 && readMask(instruction, position) == 1;
                        Require(position >= destinations && nested == operand && (nested.Modifier == 0 || materialColorNegate || vertexScalarNegate || array.Metadata != null && nested.Modifier <= 3) && nested.Indices[0].Relative == null,
                            "Unqualified instance array operand nesting or modifier at token " + instruction.Offset + " opcode " + op + " array " + array.Profile + " modifier " + nested.Modifier);
                        if (instance.UsesFixedFirstObjectElement)
                        {
                            uint fixedRow = nested.Indices[1].Immediate; int fixedMask = readMask(instruction, position);
                            Require(nested.Indices[1].Relative == null && fixedRow < 4 && (fixedMask & ~array.ReadableMasks[(int)fixedRow]) == 0,
                                "Fixed object array must read only its unchanged element0 transform rows");
                            observed[(uint)array.Register][(int)fixedRow] |= fixedMask;
                            continue;
                        }
                        var relative = nested.Indices[1].Relative;
                        var fact = Value(relative, state);
                        Require(fact != null && fact.Stride == array.ElementStrideBytes / 16, "Instance array index has an unknown, overwritten or incompatible reaching definition at token " + instruction.Offset + " cb" + array.Register + " row" + nested.Indices[1].Immediate + " stride" + array.ElementStrideBytes / 16 + " fact" + (fact?.Stride.ToString() ?? "none"));
                        uint row = nested.Indices[1].Immediate; int mask = readMask(instruction, position);
                        Require(row < array.ElementStrideBytes / 16, "Instance array offset crosses an element");
                        for (int element = 0; element < 2; element++)
                        {
                            ulong address = row + (ulong)element * (uint)fact.Stride;
                            Require(address < (ulong)array.DeclaredRows && address < (ulong)array.ReadableMasks.Count
                                && (mask & ~array.ReadableMasks[(int)address]) == 0, "Instance array read exceeds its original declaration or member lanes");
                            observed[(uint)array.Register][(int)address] |= mask;
                        }
                    }
                }
                Fact produced = null; Operand target = null; var vectorFacts = new Dictionary<ulong, Fact>();
                if (add) { produced = new Fact { Definition = instruction, Stride = 1 }; target = instruction.Operands[0]; }
                else if (metadataDerived && (op == Ishl || op == Imul)
                    && (instruction.Words[0] & 0x00fff800u) == 0)
                {
                    int sourcePosition = op == Ishl ? 1 : 2, constantPosition = op == Ishl ? 2 : 3;
                    int targetPosition = op == Ishl ? 0 : 1;
                    bool multiply = op != Imul || instruction.Operands[0].Words.SequenceEqual(new[] { (uint)Null << 12 });
                    var source = Value(instruction.Operands[sourcePosition], state);
                    var constant = instruction.Operands[constantPosition];
                    if (multiply && source != null && ScalarDestination(instruction.Operands[targetPosition])
                        && constant.Kind == Immediate32 && constant.Modifier == 0 && constant.Literals.Length == 1)
                    {
                        ulong factor = op == Ishl ? constant.Literals[0] <= 11 ? 1UL << (int)constant.Literals[0] : 0UL : constant.Literals[0];
                        ulong stride = (ulong)source.Stride * factor;
                        if (stride > 0 && stride <= 2048)
                        {
                            produced = new Fact { Definition = source.Definition, Stride = (int)stride };
                            target = instruction.Operands[targetPosition];
                        }
                    }
                    else if (op == Imul && multiply && IsRegister(instruction.Operands[1], Temp)
                        && instruction.Operands[1].Selection == 0 && instruction.Operands[1].Modifier == 0
                        && instruction.Operands[1].Components > 0 && instruction.Operands[1].Components <= 15
                        && IsRegister(instruction.Operands[2], Temp) && instruction.Operands[2].Selection == 1
                        && new[] { 0, 85, 170, 255 }.Contains(instruction.Operands[2].Components) && instruction.Operands[2].Modifier == 0
                        && constant.Kind == Immediate32 && constant.Modifier == 0 && constant.Literals.Length == 4)
                    {
                        var broadcast = instruction.Operands[2];
                        if (state.Values.TryGetValue(broadcast.Indices[0].Immediate * 4UL + (uint)(broadcast.Components & 3), out var fact))
                        for (int lane = 0; lane < 4; lane++) if ((instruction.Operands[1].Components & 1 << lane) != 0)
                        {
                            ulong stride = (ulong)fact.Stride * constant.Literals[lane];
                            if (stride > 0 && stride <= 2048)
                                vectorFacts.Add(instruction.Operands[1].Indices[0].Immediate * 4UL + (uint)lane,
                                    new Fact { Definition = fact.Definition, Stride = (int)stride });
                        }
                    }
                }
                else if (op == Ishl && ScalarDestination(instruction.Operands[0]) && (Literal(instruction.Operands[2], 3) || Literal(instruction.Operands[2], 1)))
                {
                    var source = Value(instruction.Operands[1], state);
                    if (source?.Stride == 1 && (instruction.Words[0] & 0x00fff800u) == 0)
                    { produced = new Fact { Definition = source.Definition, Stride = Literal(instruction.Operands[2], 3) ? 8 : 2 }; target = instruction.Operands[0]; }
                }
                else if (op == Imul && instruction.Operands[0].Words.SequenceEqual(new[] { (uint)Null << 12 })
                    && ScalarDestination(instruction.Operands[1]) && (Literal(instruction.Operands[3], 7) || Literal(instruction.Operands[3], 3) || Literal(instruction.Operands[3], 9) || Literal(instruction.Operands[3], 5)))
                {
                    var source = Value(instruction.Operands[2], state);
                    if (source?.Stride == 1 && (instruction.Words[0] & 0x00fff800u) == 0)
                    { produced = new Fact { Definition = source.Definition, Stride = checked((int)instruction.Operands[3].Literals[0]) }; target = instruction.Operands[1]; }
                }
                else if (op == Imul && instruction.Operands[0].Words.SequenceEqual(new[] { (uint)Null << 12 })
                    && bindings.Values.Any(a => a.Profile == OriginalInstanceArrayProfile.AuthoredTextureColorControls || a.Profile == OriginalInstanceArrayProfile.ObjectMatricesLodFade || a.Profile == OriginalInstanceArrayProfile.ObjectToWorldLodFade || a.Profile == OriginalInstanceArrayProfile.LodFade)
                    && IsRegister(instruction.Operands[1], Temp) && instruction.Operands[1].Selection == 0 && instruction.Operands[1].Modifier == 0
                    && new[] { 3, 6, 7 }.Contains(instruction.Operands[1].Components)
                    && IsRegister(instruction.Operands[2], Temp) && instruction.Operands[2].Selection == 1 && new[] { 0, 85 }.Contains(instruction.Operands[2].Components) && instruction.Operands[2].Modifier == 0
                    && instruction.Operands[3].Kind == Immediate32 && instruction.Operands[3].Modifier == 0 && instruction.Operands[3].Literals.Length == 4
                    && (instruction.Words[0] & 0x00fff800u) == 0)
                {
                    // The measured packed IMUL broadcasts the same proved Q.x/y to each
                    // written lane; prove each array stride independently before invalidating Q.
                    var source = instruction.Operands[2];
                    if (state.Values.TryGetValue(source.Indices[0].Immediate * 4UL + (uint)(source.Components & 3), out var fact) && fact.Stride == 1)
                    for (int lane = 0; lane < 4; lane++) if ((instruction.Operands[1].Components & 1 << lane) != 0)
                    {
                        uint stride = instruction.Operands[3].Literals[lane];
                        if (new uint[] { 5, 7, 9 }.Contains(stride) && bindings.Values.Any(a => a.ElementStrideBytes / 16 == stride))
                            vectorFacts.Add(instruction.Operands[1].Indices[0].Immediate * 4UL + (uint)lane, new Fact { Definition = fact.Definition, Stride = (int)stride });
                    }
                }
                foreach (var destination in instruction.Operands.Take(destinations).Where(o => o.Kind == Temp))
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0) state.Values.Remove(destination.Indices[0].Immediate * 4UL + (uint)lane);
                if (produced != null) state.Values[Key(target, true)] = produced;
                foreach (var fact in vectorFacts) state.Values[fact.Key] = fact.Value;
            }
            Require(branches.Count == 0 && loopEntries.Count == 0 && (output == null || state.CarrierWritten && writes == 1), "Instance carrier is not defined once on every reachable path");
            int expected = instance.BaseBufferRegister.HasValue ? 1 : 0;
            Require(additions == expected && baseReads == expected && inputReads == expected + (output == null ? 0 : 1), "Incomplete or unexpected original instance uses");
            foreach (var array in instance.Arrays) Require(observed[(uint)array.Register].SequenceEqual(array.ReadableMasks), "Instance array read profile differs from its original measured fields: " + array.Profile + " [" + string.Join(",", observed[(uint)array.Register]) + "]");
            return proof;
        }

        private static bool ScalarDestination(Operand o) => IsRegister(o, Temp) && o.Modifier == 0 && o.Selection == 0 && new[] { 1, 2, 4, 8 }.Contains(o.Components);
        private static bool Scalar(Operand o, int kind, uint register, int component) => o != null && IsRegister(o, kind, register) && o.Modifier == 0 && o.Selection == 2 && o.Components == component;
        private static bool IsBase(Operand o, int? register) => register.HasValue && o.Kind == Cb && o.Modifier == 0 && o.Selection == 2 && o.Components == 0
            && o.Indices.All(i => i.Relative == null) && o.Indices[0].Immediate == register && o.Indices[1].Immediate == 0;
        private static bool Literal(Operand o, uint value) => o.Kind == Immediate32 && o.Modifier == 0 && o.Literals.SequenceEqual(new[] { value });
        private static ulong Key(Operand o, bool destination) => o.Indices[0].Immediate * 4UL + (uint)(destination ? Enumerable.Range(0, 4).Single(i => o.Components == 1 << i) : o.Components);
        private static Fact Value(Operand o, State state) => o != null && IsRegister(o, Temp) && o.Modifier == 0 && o.Selection == 2
            && state.Values.TryGetValue(Key(o, false), out var fact) ? fact : null;
    }
}
