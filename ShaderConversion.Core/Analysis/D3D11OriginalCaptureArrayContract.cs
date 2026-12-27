using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Checks unchanged original SPI capture sampling through its original flat instance carrier or rasterizer layer.</summary>
    public static class D3D11OriginalCaptureArrayContract
    {
        private const int MaximumPathInstructionVisits = 65536, MaximumReturnPaths = 4096;
        private const int MaximumLoopStatesPerHeader = 32;
        /// <summary>Proves that every ordinary sample of one original array resource uses the same physical eye as its vertex layer.</summary>
        /// <param name="vertex">Complete original vertex DXBC; copied and never retained.</param>
        /// <param name="pixel">Complete original pixel DXBC; copied and never retained.</param>
        /// <param name="vertexPlan">Exact original non-object-instanced vertex fields and resources.</param>
        /// <param name="pixelPlan">Exact original non-object-instanced pixel fields and resources.</param>
        /// <param name="textureRegister">Exact metadata-associated FLOAT Texture2DArray register.</param>
        /// <param name="samplerRegister">Exact original ordinary sampler register.</param>
        /// <returns>Source and eye-lineage evidence only. The caller must independently own every consumed field, unchanged XY arithmetic,
        /// current full-eye projection, resource orientation, source selectors, draw association and native lifetime.</returns>
        /// <remarks>Ordinary samples and explicit mip-zero samples are supported.
        /// The vertex program is straight-line. Fragment branches, switch arms and unconditional early returns are checked separately.
        /// Loops remain unsupported. Packed scalar layer lanes and the original UInt32 instance carrier are retained.
        /// No code, selector, coordinate or resource is generated. Keep input arrays and plans stable during their copies.</remarks>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource or sampler register is outside D3D11 bounds.</exception>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, int textureRegister, int samplerRegister)
            => ValidateCore(vertex, pixel, vertexPlan, pixelPlan, textureRegister, samplerRegister, false);

        // The caller must have validated the unchanged source link, either directly
        // or by checking the unobserved carrier against its complete fragment cohort.
        internal static ProgramValidationResult ValidateLinkedSample(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, int textureRegister, int samplerRegister)
            => ValidateCore(vertex, pixel, vertexPlan, pixelPlan, textureRegister, samplerRegister, true, allowFragmentLoops: true);

        // Paired fullscreen and authenticated capture draws share the bounded fragment loop analysis.
        internal static ProgramValidationResult ValidateFullscreen(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, int textureRegister, int samplerRegister)
            => ValidateCore(vertex, pixel, vertexPlan, pixelPlan, textureRegister, samplerRegister, false, true);

        // Scene-color aliases keep original object buffers; prove those layouts and their actual native
        // accesses with ValidateLink before following only the sample eye through the same original programs.
        internal static ProgramValidationResult ValidateSceneColor(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, int textureRegister, int samplerRegister, Dictionary<uint, int> verifiedEyes = null)
            => ValidateCore(vertex, pixel, vertexPlan, pixelPlan, textureRegister, samplerRegister, false,
                allowFragmentLoops: true, sceneColor: true, verifiedEyes: verifiedEyes);

        private static ProgramValidationResult ValidateCore(byte[] vertex, byte[] pixel, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, int textureRegister, int samplerRegister, bool linkProven, bool allowFragmentLoops = false,
            bool sceneColor = false, Dictionary<uint, int> verifiedEyes = null)
        {
            if (vertex == null || pixel == null || vertexPlan == null || pixelPlan == null) throw new ArgumentNullException();
            if (textureRegister < 0 || textureRegister >= 128 || samplerRegister < 0 || samplerRegister >= 16) throw new ArgumentOutOfRangeException();
            vertex = (byte[])vertex.Clone(); pixel = (byte[])pixel.Clone();
            try
            {
                bool objectInstanced = vertexPlan.BaseBuffer.HasValue || pixelPlan.BaseBuffer.HasValue
                    || vertexPlan.Buffers.Concat(pixelPlan.Buffers).Any(buffer => buffer.ElementStrideRows != 0);
                // Only the full link validator proves the engine particle buffer's
                // address and stride. Never accept it through a linkProven shortcut.
                bool structured = sceneColor && !linkProven && vertexPlan.StructuredBufferRegister == 0
                    && vertexPlan.BaseBuffer.HasValue && !pixelPlan.BaseBuffer.HasValue;
                Require(vertexPlan.Stage == 1 && pixelPlan.Stage == 0 && vertexPlan.Stereo && pixelPlan.Stereo
                    && (!vertexPlan.StructuredBufferRegister.HasValue || structured) && !pixelPlan.StructuredBufferRegister.HasValue
                    && (!objectInstanced || sceneColor && !linkProven && vertexPlan.BaseBuffer.HasValue
                        && (structured || vertexPlan.Buffers.Any(buffer => buffer.ElementStrideRows != 0))),
                    sceneColor ? "Scene color requires qualified paired source stages and original instance layout."
                        : "Original capture array requires non-object-instanced paired source stages.");
                if (!linkProven && !sceneColor)
                {
                    var link = D3D11Original2021Source.ValidateLink(vertex, vertexPlan, pixel, pixelPlan);
                    if (!link.Success) throw new UnsupportedProgramException("Original capture array source link: " + string.Join("; ", link.Diagnostics), link.RejectionKind);
                }
                Require(pixelPlan.Textures.Any(texture => texture.Register == textureRegister && texture.Dimension == 8 && !texture.StereoArray)
                    && pixelPlan.Samplers.Contains(samplerRegister), "Original capture array resource differs from source metadata.");
                var vs = Read(vertex, 1); var ps = Read(pixel, 0, allowFragmentLoops);
                var instance = Unique(vs.Item2, element => element.SystemValue == InstanceId);
                var layer = Unique(vs.Item3, element => element.SystemValue == RenderTargetArrayIndex);
                var outputs = Trace(vs.Item1, (register, lane) => register == instance.Register && (instance.Mask & 1 << lane) != 0
                    ? Value.Instance : Value.Unknown, -1, -1, allowInstanceShift: objectInstanced, sceneColor: sceneColor);
                Require(outputs.TryGetValue(Key(Output, layer.Register, Lane(layer)), out var routed) && routed == Value.EyeInt,
                    "Original capture array vertex layer is not physical instance parity.");
                foreach (var output in vs.Item3)
                    for (int lane = 0; lane < 4; lane++) if ((output.Mask & 1 << lane) != 0
                        && outputs.TryGetValue(Key(Output, output.Register, lane), out var value) && value == Value.Instance)
                        Require(output.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && output.SystemValue == 0
                            && output.SemanticIndex == 0 && output.ComponentType == 1
                            && (output.Mask == 1 || sceneColor && (output.Mask == 2 || output.Mask == 4 || output.Mask == 8)),
                            "Original capture array cannot expose an unqualified physical instance value.");
                var linked = new Dictionary<ulong, Value>();
                var flatEyes = sceneColor ? new Dictionary<uint, int>() : null;
                foreach (var input in ps.Item2.Where(element => element.ComponentType == 1 && element.UsedMask != 0))
                {
                    var producer = vs.Item3.Where(element => element.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase)
                        && element.SemanticIndex == input.SemanticIndex && element.SystemValue == input.SystemValue
                        && element.ComponentType == input.ComponentType).ToArray();
                    if (producer.Length != 1 || producer[0].Mask != input.Mask) continue;
                    var declarations = ps.Item1.Instructions.Where(instruction => instruction.Opcode >= 98 && instruction.Opcode <= 100
                        && instruction.Operands[0].Indices[0].Immediate == input.Register
                        && (instruction.Operands[0].Components & input.Mask) == input.Mask).ToArray();
                    Require(declarations.Length == 1 && (declarations[0].Words[0] >> 11 & 15) == 1,
                        "Original capture array integer carrier must retain flat interpolation.");
                    for (int lane = 0; lane < 4; lane++) if ((input.Mask & 1 << lane) != 0
                        && outputs.TryGetValue(Key(Output, producer[0].Register, lane), out var value))
                    {
                        linked[Key(Input, input.Register, lane)] = value;
                        if (flatEyes != null && value == Value.EyeInt && (input.UsedMask & 1 << lane) != 0)
                        {
                            flatEyes.TryGetValue(input.Register, out int mask);
                            flatEyes[input.Register] = mask | 1 << lane;
                        }
                    }
                }
                if (sceneColor)
                {
                    // Reuse the proved flat UInt32 parity lanes as source-link address
                    // facts. The full link still checks every consumed lane and buffer.
                    var link = D3D11Original2021Source.ValidateLinkWithFlatEyeInputs(vertex, vertexPlan, pixel, pixelPlan, flatEyes);
                    if (!link.Success) throw new UnsupportedProgramException("Original capture array source link: " + string.Join("; ", link.Diagnostics), link.RejectionKind);
                }
                var resource = ps.Item1.Instructions.Where(instruction => instruction.Opcode == 88
                    && instruction.Operands[0].Indices[0].Immediate == textureRegister).ToArray();
                var sampler = ps.Item1.Instructions.Where(instruction => instruction.Opcode == 90
                    && instruction.Operands[0].Indices[0].Immediate == samplerRegister).ToArray();
                Require(resource.Length == 1 && (resource[0].Words[0] >> 11 & 31) == 8 && resource[0].Words.Last() == 0x5555u
                    && sampler.Length == 1 && (sampler[0].Words[0] >> 11 & 15) == 0,
                    "Original capture array requires its exact FLOAT declaration and ordinary sampler.");
                Trace(ps.Item1, (register, lane) => linked.TryGetValue(Key(Input, register, lane), out var value) ? value : Value.Unknown,
                    textureRegister, samplerRegister, path => Require(ps.Item3.All(output => Enumerable.Range(0, 4)
                        .Where(lane => (output.Mask & 1 << lane) != 0)
                        .All(lane => !path.TryGetValue(Key(Output, output.Register, lane), out var value) || value != Value.Instance)),
                        "Original capture array cannot publish an unqualified physical instance value."), allowInstanceShift: objectInstanced,
                    sceneColor: sceneColor, onlySampleEyes: sceneColor && !linked.ContainsValue(Value.Instance));
                if (verifiedEyes != null)
                {
                    verifiedEyes.Clear();
                    foreach (var lane in flatEyes) verifiedEyes.Add(lane.Key, lane.Value);
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private enum Value { Unknown, Instance, EyeInt, EyeFloat, One, Zero }
        private static ulong Key(int kind, uint register, int lane) => ((ulong)(uint)kind << 40) | ((ulong)register << 2) | (uint)lane;
        private static int Lane(SignatureElement element) => Enumerable.Range(0, 4).Single(lane => (element.Mask & 1 << lane) != 0);
        private static SignatureElement Unique(SignatureElement[] signature, Func<SignatureElement, bool> predicate)
        {
            var found = signature.Where(predicate).ToArray();
            Require(found.Length == 1 && found[0].SemanticIndex == 0 && found[0].ComponentType == 1
                && new[] { 1, 2, 4, 8 }.Contains(found[0].Mask), "Original capture array has an ambiguous physical-eye signature.");
            return found[0];
        }
        private static Tuple<Shader, SignatureElement[], SignatureElement[]> Read(byte[] bytes, int stage, bool allowLoops = false)
        {
            var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            DxbcProgramModel.RequireStage(shader.Version, stage);
            Require(shader.Instructions.Last().Opcode == Ret
                && !shader.Instructions.Any(instruction => instruction.Opcode == 63 || !allowLoops
                    && (instruction.Opcode == 48 || instruction.Opcode == 22 || instruction.Opcode == Continue)),
                "Original capture array requires forward-only flow and unconditional returns.");
            Require(stage == 0 || shader.Instructions.Count(instruction => instruction.Opcode == Ret) == 1
                && !shader.Instructions.Any(HasBranch),
                "Original capture array vertex stage requires straight-line reaching definitions.");
            return Tuple.Create(shader, DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data),
                DecodeSignature(sections.Single(section => section.Tag == "OSGN").Data));
        }

        private static bool HasBranch(Instruction instruction) => instruction.Opcode == 31 || instruction.Opcode == 18
            || instruction.Opcode == 21 || instruction.Opcode == Break || instruction.Opcode == 3
            || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode);

        private static bool IsSupportedSample(Instruction instruction, bool allowExtendedSample)
        {
            if (instruction.Opcode == 69)
            {
                if ((instruction.Words[0] & 0x80000000u) == 0) return true;
                if (!allowExtendedSample || DxbcSampleExtensions.OperandStart(instruction.Words, instruction.Opcode) != 3) return false;
                DxbcSampleExtensions.ValidateResource(instruction, 8);
                return true;
            }
            if (instruction.Opcode != 72) return false;
            if (!IsLiteral(instruction.Operands[4], 0)) return false;
            int prefix = DxbcSampleExtensions.OperandStart(instruction.Words, instruction.Opcode);
            if (prefix != 1 && prefix != 3) return false;
            DxbcSampleExtensions.ValidateResource(instruction, 8);
            return true;
        }

        private static bool IsLiteral(Operand operand, uint value)
            => operand.Kind == Immediate32 && operand.Modifier == 0 && operand.Literals.Length == 1 && operand.Literals[0] == value;

        private static bool IsInstanceParityInsert(Instruction instruction, Operand source)
        {
            if (instruction.Opcode != Bfi || !ReferenceEquals(instruction.Operands[3], source)) return false;
            var shift = instruction.Operands[2];
            // BFI(1, shift, instance, 0) keeps only the parity bit, at the requested offset.
            return IsLiteral(instruction.Operands[1], 1) && IsLiteral(instruction.Operands[4], 0)
                && shift.Kind == Immediate32 && shift.Modifier == 0 && shift.Literals.Length == 1 && shift.Literals[0] < 31;
        }

        // Which operand values can produce a known fact? Keep this shared with the forward transfer.
        private static int EyeFactSources(int opcode)
        {
            switch (opcode)
            {
                case Mov: case 86: return 1 << 1;
                case And: case Add: return 1 << 1 | 1 << 2;
                case Bfi: return 1 << 3;
                default: return 0;
            }
        }

        // Compute backwards dependencies of the abstract facts consumed by a proof check.
        // A dependency can cross a join or a back edge. Fall back to full states on exhaustion.
        private static HashSet<ulong>[] LiveEyeLanes(Shader shader, DxbcStructuredControlFlow flow, int stop, int texture)
        {
            var predecessors = new List<int>[stop];
            for (int from = 0; from < stop; ++from)
                foreach (int to in flow.Successors[from])
                    if (to < stop)
                    {
                        if (predecessors[to] == null) predecessors[to] = new List<int>();
                        predecessors[to].Add(from);
                    }

            var live = new HashSet<ulong>[stop];
            var pending = new Stack<(int At, ulong Lane)>();
            int count = 0;
            bool exhausted = false;
            void Need(int at, ulong lane)
            {
                if (exhausted) return;
                if (live[at] == null) live[at] = new HashSet<ulong>();
                if (!live[at].Add(lane)) return;
                if (++count > MaximumPathInstructionVisits) { exhausted = true; return; }
                pending.Push((at, lane));
            }
            void NeedOperand(int at, Operand operand, int component)
            {
                if ((operand.Kind != Temp && operand.Kind != Output) || operand.Indices.Length != 1
                    || operand.Indices[0].Relative != null || operand.Modifier != 0) return;
                int lane = operand.Selection == 1 ? operand.Components >> (component * 2) & 3
                    : operand.Selection == 2 ? operand.Components : component;
                Need(at, Key(operand.Kind, operand.Indices[0].Immediate, lane));
            }
            for (int at = 0; at < stop && !exhausted; ++at)
            {
                var instruction = shader.Instructions[at];
                if (IsDeclaration(instruction.Opcode)) continue;
                if (instruction.Operands.Length >= 4 && instruction.Operands.Any(operand => operand.Kind == Resource
                    && operand.Indices.Length == 1 && operand.Indices[0].Immediate == texture)) NeedOperand(at, instruction.Operands[1], 2);
            }
            while (!exhausted && pending.Count != 0)
            {
                var next = pending.Pop();
                if (predecessors[next.At] == null) continue;
                foreach (int at in predecessors[next.At])
                {
                    var instruction = shader.Instructions[at];
                    int destinations = IsDeclaration(instruction.Opcode) ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    int lane = (int)(next.Lane & 3);
                    bool overwritten = false;
                    for (int position = 0; position < destinations; ++position)
                    {
                        var dst = instruction.Operands[position];
                        if ((dst.Kind == Temp || dst.Kind == Output) && dst.Indices.Length == 1 && (dst.Components & 1 << lane) != 0
                            && Key(dst.Kind, dst.Indices[0].Immediate, lane) == next.Lane) overwritten = true;
                    }
                    if (!overwritten) { Need(at, next.Lane); continue; }
                    if (destinations != 1 || (instruction.Words[0] & 0x2000u) != 0) continue;
                    int sources = EyeFactSources(instruction.Opcode);
                    for (int position = 1; sources >> position != 0; ++position)
                        if ((sources & 1 << position) != 0) NeedOperand(at, instruction.Operands[position], lane);
                }
            }
            return exhausted ? null : live;
        }

        private static Dictionary<ulong, Value> Trace(Shader shader, Func<uint, int, Value> input, int texture, int sampler,
            Action<Dictionary<ulong, Value>> validateReturn = null, bool allowInstanceShift = false, bool sceneColor = false,
            bool onlySampleEyes = false)
        {
            bool hasLoops = shader.Instructions.Any(i => i.Opcode == 48);
            int stop = shader.Instructions.Length;
            if (onlySampleEyes && hasLoops)
            {
                // Full linking already checked every instruction. If no physical
                // instance reaches the fragment and every read precedes the first
                // loop, later lighting branches cannot change those sampled eyes.
                int firstLoop = Array.FindIndex(shader.Instructions, i => i.Opcode == 48);
                bool usesCapture = false;
                for (int i = firstLoop; i < stop && !usesCapture; ++i)
                    foreach (var operand in shader.Instructions[i].Operands)
                        foreach (var part in operand.Walk())
                            if (part.Kind == Resource || part.Kind == Sampler)
                            {
                                Require(part.Indices.Length == 1 && part.Indices[0].Relative == null,
                                    "Original capture array requires direct resource and sampler identities.");
                                if (part.Kind == Resource && part.Indices[0].Immediate == texture) usesCapture = true;
                            }
                if (!usesCapture) stop = firstLoop;
            }
            var flow = hasLoops || shader.Instructions.Any(HasBranch) ? DxbcStructuredControlFlow.Create(shader) : null;
            // With no linked raw instance, MOV cannot introduce one. Only the selected
            // capture samples can observe varying facts. Keep full states for other proofs.
            var live = onlySampleEyes && flow != null ? LiveEyeLanes(shader, flow, stop, texture) : null;
            var pending = new Stack<Tuple<int, Dictionary<ulong, Value>>>();
            Dictionary<int, List<Dictionary<ulong, Value>>> visited = null;
            int[] incoming = null;
            if (live != null)
            {
                // Negative entries mark loop headers, whose back-edge checks retain their own limit.
                incoming = new int[stop];
                for (int from = 0; from < stop; ++from)
                    foreach (int to in flow.Successors[from])
                        if (to < stop && incoming[to] >= 0)
                            incoming[to] = to <= from ? -1 : incoming[to] + 1;
            }
            int storedLanes = 0, storedJoinLanes = 0;
            var deadLanes = live == null ? null : new List<ulong>();
            Dictionary<ulong, Value> Snapshot(Dictionary<ulong, Value> state)
            {
                // A loop can queue many deferred exits before visiting the header again.
                if (hasLoops)
                {
                    RequireLimit(state.Count < MaximumPathInstructionVisits - storedLanes,
                        "Original capture array loop exceeds the eye-state analysis budget.");
                    storedLanes += state.Count + 1;
                }
                return new Dictionary<ulong, Value>(state);
            }
            bool SeenState(int next, Dictionary<ulong, Value> state, bool loop)
            {
                if (live != null)
                {
                    var needed = live[next];
                    if (needed == null) state.Clear();
                    else
                    {
                        foreach (ulong lane in state.Keys)
                            if (!needed.Contains(lane)) deadLanes.Add(lane);
                        foreach (ulong lane in deadLanes) state.Remove(lane);
                        deadLanes.Clear();
                    }
                }
                // Future decisions depend only on the instruction, immutable inputs and exact lane facts.
                // Distinct facts are explored independently, including an unknown lane on only one arm.
                if (visited == null) visited = new Dictionary<int, List<Dictionary<ulong, Value>>>();
                if (!visited.TryGetValue(next, out var previous))
                    visited.Add(next, previous = new List<Dictionary<ulong, Value>>());
                foreach (var snapshot in previous)
                {
                    if (snapshot.Count != state.Count) continue;
                    bool same = true;
                    foreach (var pair in state)
                        if (!snapshot.TryGetValue(pair.Key, out var value) || value != pair.Value) { same = false; break; }
                    if (same) return true;
                }
                if (loop)
                {
                    RequireLimit(previous.Count < MaximumLoopStatesPerHeader,
                        "Original capture array loop exceeds the eye-state analysis budget.");
                    previous.Add(Snapshot(state));
                }
                else if (state.Count < MaximumPathInstructionVisits - storedJoinLanes)
                {
                    // Forward memoization is optional. Exhaustion must not reject a path.
                    storedJoinLanes += state.Count + 1;
                    previous.Add(new Dictionary<ulong, Value>(state));
                }
                return false;
            }
            Dictionary<ulong, Value> output = null;
            var values = new Dictionary<ulong, Value>(); int samples = 0, returns = 0;
            long visits = 0, visitLimit = Math.Max(MaximumPathInstructionVisits, shader.Instructions.Length);
            pending.Push(Tuple.Create(0, values));
            Value ReadValue(Operand operand, int position, bool ignoreModifier = false)
            {
                if (operand.Kind == IndexableTemp || !ignoreModifier && operand.Modifier != 0) return Value.Unknown;
                int lane = operand.Selection == 1 ? operand.Components >> (position * 2) & 3 : operand.Selection == 2 ? operand.Components : position;
                if (operand.Kind == Immediate32)
                {
                    uint literal = operand.Literals[operand.Literals.Length == 1 ? 0 : lane];
                    return literal == 1 ? Value.One : literal == 0 ? Value.Zero : Value.Unknown;
                }
                if (operand.Indices.Length != 1 || operand.Indices[0].Relative != null) return Value.Unknown;
                uint register = operand.Indices[0].Immediate;
                if (operand.Kind == Input) return input(register, lane);
                return values.TryGetValue(Key(operand.Kind, register, lane), out var value) ? value : Value.Unknown;
            }
            void Execute(Instruction instruction)
            {
                foreach (var resource in instruction.Operands.SelectMany(operand => operand.Walk()).Where(operand => operand.Kind == Resource || operand.Kind == Sampler))
                    Require(resource.Indices.Length == 1 && resource.Indices[0].Relative == null,
                        "Original capture array requires direct resource and sampler identities.");
                if (instruction.Operands.Any(operand => operand.Kind == Resource && operand.Indices[0].Immediate == texture))
                {
                    Require(IsSupportedSample(instruction, sceneColor)
                        && instruction.Operands[2].Kind == Resource && instruction.Operands[2].Indices[0].Immediate == texture
                        && instruction.Operands[3].Kind == Sampler && instruction.Operands[3].Indices[0].Immediate == sampler
                        && ReadValue(instruction.Operands[1], 2) == Value.EyeFloat,
                        "Original capture array sample changes the physical-eye layer, sampler or ordinary operation.");
                    samples++;
                }
                int count = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                foreach (var operand in instruction.Operands.Skip(count))
                    for (int lane = 0; lane < 4; lane++) if (ReadValue(operand, lane) == Value.Instance)
                        Require((instruction.Words[0] & 0x2000u) == 0 && count == 1
                            && (instruction.Opcode == Mov || instruction.Opcode == And
                                && (ReadValue(instruction.Operands[1], lane) == Value.One || ReadValue(instruction.Operands[2], lane) == Value.One)
                                || IsInstanceParityInsert(instruction, operand)
                                || allowInstanceShift && instruction.Opcode == 85 && ReferenceEquals(operand, instruction.Operands[1])
                                    && IsLiteral(instruction.Operands[2], 1)),
                            "Original capture array has a physical-instance arithmetic use outside parity or its retained carrier.");
                bool propagatesEye = count == 1 && (instruction.Words[0] & 0x2000u) == 0 && EyeFactSources(instruction.Opcode) != 0;
                var writes = new List<Tuple<ulong, Value>>();
                foreach (var destination in instruction.Operands.Take(count))
                {
                    if (destination.Kind == Null) continue;
                    if (sceneColor && destination.Kind == IndexableTemp)
                    {
                        // The full link must validate this original MOV and its
                        // bank access. Indexed values acquire no eye lineage; reject
                        // any use that could hide raw physical instance bits in the bank.
                        Require(instruction.Operands.SelectMany(operand => operand.Walk())
                            .All(operand => Enumerable.Range(0, 4).All(lane => ReadValue(operand, lane, ignoreModifier: true) != Value.Instance)),
                            "Original capture array cannot store or index a bank using raw physical instance bits.");
                        continue;
                    }
                    Require((destination.Kind == Temp || destination.Kind == Output) && destination.Selection == 0
                        && destination.Indices.Length == 1 && destination.Indices[0].Relative == null,
                        "Original capture array requires direct temporary/output destinations.");
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                    {
                        Value value = Value.Unknown;
                        if (propagatesEye)
                        {
                            if (instruction.Opcode == Mov) value = ReadValue(instruction.Operands[1], lane);
                            else if (instruction.Opcode == And)
                            {
                                var a = ReadValue(instruction.Operands[1], lane); var b = ReadValue(instruction.Operands[2], lane);
                                if ((a == Value.Instance || a == Value.EyeInt) && b == Value.One
                                    || (b == Value.Instance || b == Value.EyeInt) && a == Value.One) value = Value.EyeInt;
                            }
                            else if (instruction.Opcode == 86 && ReadValue(instruction.Operands[1], lane) == Value.EyeInt) value = Value.EyeFloat;
                            else if (instruction.Opcode == Bfi && IsInstanceParityInsert(instruction, instruction.Operands[3])
                                && IsLiteral(instruction.Operands[2], 0) && ReadValue(instruction.Operands[3], lane) == Value.Instance)
                                value = Value.EyeInt;
                            else if (instruction.Opcode == Add)
                            {
                                var a = ReadValue(instruction.Operands[1], lane); var b = ReadValue(instruction.Operands[2], lane);
                                if (a == Value.EyeFloat && b == Value.Zero || b == Value.EyeFloat && a == Value.Zero) value = Value.EyeFloat;
                            }
                        }
                        writes.Add(Tuple.Create(Key(destination.Kind, destination.Indices[0].Immediate, lane), value));
                    }
                }
                // Unknown is exactly the absent fact. Do not turn dead temporaries
                // into distinct loop states just because one path wrote them.
                foreach (var write in writes)
                    if (write.Item2 == Value.Unknown) values.Remove(write.Item1);
                    else values[write.Item1] = write.Item2;
            }
            while (pending.Count != 0)
            {
                var path = pending.Pop(); values = path.Item2; int at = path.Item1;
                while (true)
                {
                    if (incoming != null && at < stop && incoming[at] > 1 && SeenState(at, values, loop: false)) break;
                    RequireLimit(++visits <= visitLimit, "Original capture array path analysis exceeds its work budget (one complete instruction stream or 65536 path visits).");
                    Require(at < shader.Instructions.Length, "Original capture array path falls through without returning.");
                    var instruction = shader.Instructions[at];
                    if (instruction.Opcode == Ret || at >= stop)
                    {
                        RequireLimit(++returns <= MaximumReturnPaths, "Original capture array exceeds its 4096-return-path budget.");
                        if (validateReturn == null) output = values;
                        else validateReturn(values);
                        break;
                    }
                    if (!IsDeclaration(instruction.Opcode)) Execute(instruction);
                    if (flow == null) { at++; continue; }
                    var successors = flow.Successors[at];
                    if (successors.Length == 1 && successors[0] <= at && texture >= 0
                        && (instruction.Opcode == 22 || instruction.Opcode == Continue))
                    {
                        at = successors[0];
                        if (SeenState(at, values, loop: true)) break;
                        continue;
                    }
                    Require(successors.Length >= 1 && successors.All(next => next > at),
                        "Original capture array requires forward-only structured paths.");
                    RequireLimit(successors.Length <= MaximumReturnPaths - pending.Count - returns,
                        "Original capture array exceeds its 4096-return-path budget.");
                    // Keep paths separate: joining unlike values could hide a physical-instance output or a wrong-eye sample.
                    for (int successor = successors.Length - 1; successor > 0; successor--)
                        pending.Push(Tuple.Create(successors[successor], Snapshot(values)));
                    at = successors[0];
                }
            }
            Require(returns != 0 && (texture < 0 || samples != 0), "Original capture array has no return or actual original resource sample.");
            return output;
        }
    }
}
