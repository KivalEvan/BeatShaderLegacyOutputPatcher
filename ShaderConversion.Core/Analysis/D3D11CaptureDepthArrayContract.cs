using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Checks the physical-eye ownership of an unchanged capture continuation's depth-array samples.</summary>
    public static class D3D11CaptureDepthArrayContract
    {
        /// <summary>Proves vertex instance parity reaches every ordinary depth sample through the flat rasterizer layer.</summary>
        /// <param name="vertex">Complete converted vertex DXBC, copied before inspection.</param>
        /// <param name="pixel">Complete converted pixel DXBC, copied before inspection.</param>
        /// <param name="textureRegister">Exact metadata-associated depth resource register.</param>
        /// <param name="samplerRegister">Exact ordinary depth sampler register.</param>
        /// <returns>Structural/dataflow evidence only. XY math remains unchanged; current-camera resource, projection, orientation and lifetime require a separate owner.</returns>
        /// <remarks>Every fragment depth sample must derive its layer from the flat eye input within the same basic block. Vertex eye output still requires a complete straight-line proof.</remarks>
        /// <exception cref="ArgumentNullException">A program is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource or sampler register is outside D3D11 bounds.</exception>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] pixel, int textureRegister, int samplerRegister)
            => ValidateCore(vertex, pixel, textureRegister, samplerRegister, false);

        internal static ProgramValidationResult ValidateCore(byte[] vertex, byte[] pixel, int textureRegister, int samplerRegister, bool nativeCapture)
        {
            if (vertex == null || pixel == null) throw new ArgumentNullException();
            if (textureRegister < 0 || textureRegister >= 128 || samplerRegister < 0 || samplerRegister >= 16) throw new ArgumentOutOfRangeException();
            vertex = (byte[])vertex.Clone(); pixel = (byte[])pixel.Clone();
            try
            {
                var vs = Read(vertex, 1, out _);
                var ps = Read(pixel, 0, out var fragmentFlow, nativeCapture);
                Require(ps.Item1.Instructions.SelectMany(instruction => instruction.Operands.SelectMany(operand => operand.Walk()))
                    .Where(operand => operand.Kind == Resource || operand.Kind == Sampler)
                    .All(operand => operand.Indices.Length == 1 && operand.Indices[0].Relative == null),
                    "Capture depth requires direct exact resource and sampler registers; dynamic aliases remain unqualified.");
                var instance = Unique(vs.Item2, InstanceId); var vertexLayer = Unique(vs.Item3, RenderTargetArrayIndex);
                var pixelLayer = Unique(ps.Item2, RenderTargetArrayIndex);
                // Authored SPI can pack the layer alongside another varying. Both
                // stages must agree on the same scalar and its exact location.
                Require(vertexLayer.Register == pixelLayer.Register && vertexLayer.Mask == pixelLayer.Mask
                    && vertexLayer.UsedMask == (15 ^ vertexLayer.Mask) && pixelLayer.UsedMask == pixelLayer.Mask,
                    "Capture depth requires one linked, written and read layer component.");
                int lane = vertexLayer.Mask == 1 ? 0 : vertexLayer.Mask == 2 ? 1 : vertexLayer.Mask == 4 ? 2 : 3;
                RequireSystemLane(vs.Item1, instance, DclInputSgv, Input);
                RequireSystemLane(vs.Item1, vertexLayer, DclOutputSiv, Output);
                RequireSystemLane(ps.Item1, pixelLayer, 100, Input); // dcl_input_ps_siv
                var outputs = Trace(vs.Item1, instance.Register, 0, false, -1, -1, nativeCapture);
                Require(outputs.TryGetValue(Key(Output, vertexLayer.Register, lane), out var eye) && eye == Value.EyeInt,
                    "Capture depth vertex layer is not the current physical instance parity.");
                var resource = ps.Item1.Instructions.Where(i => i.Opcode == 88 && i.Operands[0].Indices[0].Immediate == textureRegister).ToArray();
                Require(resource.Length == 1 && (resource[0].Words[0] >> 11 & 31) == 8 && resource[0].Words.Last() == 0x5555u,
                    "Capture depth requires its exact FLOAT Texture2DArray declaration.");
                var sampler = ps.Item1.Instructions.Where(i => i.Opcode == 90 && i.Operands[0].Indices[0].Immediate == samplerRegister).ToArray();
                Require(sampler.Length == 1 && (sampler[0].Words[0] >> 11 & 15) == 0,
                    "Capture depth requires its original ordinary sampler.");
                Trace(ps.Item1, pixelLayer.Register, lane, true, textureRegister, samplerRegister, nativeCapture, fragmentFlow);
                return new ProgramValidationResult(ProgramRejectionKind.None, Array.Empty<string>());
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private enum Value { Unknown, Instance, EyeInt, EyeFloat, One }
        private static ulong Key(int kind, uint register, int lane) => ((ulong)(uint)kind << 40) | ((ulong)register << 2) | (uint)lane;
        private static SignatureElement Unique(SignatureElement[] signature, uint system)
        {
            var found = signature.Where(input => input.SystemValue == system).ToArray();
            Require(found.Length == 1 && found[0].SemanticIndex == 0 && found[0].ComponentType == 1 && (system == InstanceId
                    ? found[0].Mask == 1
                    : found[0].Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                        && (found[0].Mask == 1 || found[0].Mask == 2 || found[0].Mask == 4 || found[0].Mask == 8)),
                "Capture depth has an ambiguous or mistyped physical-eye signature.");
            return found[0];
        }
        private static void RequireSystemLane(Shader shader, SignatureElement signature, int opcode, int kind)
        {
            bool found = false;
            foreach (var declaration in shader.Instructions)
            {
                if (!IsDeclaration(declaration.Opcode)) break;
                if (declaration.Opcode < DclInput || declaration.Opcode > DclOutputSiv) continue;
                var operand = declaration.Operands[0];
                if (operand.Kind != kind || operand.Indices.Length != 1 ||
                    operand.Indices[0].Immediate != signature.Register || (operand.Components & signature.Mask) == 0) continue;
                Require(!found && declaration.Opcode == opcode && operand.Selection == 0 && operand.Components == signature.Mask &&
                    operand.Indices[0].Relative == null && declaration.Suffix.Length == 1 && declaration.Suffix[0] == signature.SystemValue &&
                    (opcode != 100 || (declaration.Words[0] >> 11 & 15) == 1),
                    "Capture system input or output differs from its linked signature or interpolation.");
                found = true;
            }
            Require(found, "Capture is missing a system-value lane declaration.");
        }

        private static Tuple<Shader, SignatureElement[], SignatureElement[]> Read(byte[] bytes, int stage,
            out DxbcStructuredControlFlow flow, bool earlyFragmentReturns = false)
        {
            var valid = D3D11ProgramValidator.Validate(bytes);
            if (!valid.Success) throw new UnsupportedProgramException("Capture depth program: " + string.Join("; ", valid.Diagnostics), valid.RejectionKind);
            var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            DxbcProgramModel.RequireStage(shader.Version, stage);
            int returns = shader.Instructions.Count(i => i.Opcode == Ret);
            Require(shader.Instructions.Last().Opcode == Ret && (returns == 1 || earlyFragmentReturns && stage == 0),
                "Capture requires a terminal return and supported exits.");
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            flow = returns > 1 ? DxbcStructuredControlFlow.Create(shader) : null;
            if (flow != null) DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(shader, outputs, flow);
            Require(stage != 1 || !shader.Instructions.Any(IsControlFlow),
                "Capture depth vertex eye output requires straight-line reaching definitions.");
            return Tuple.Create(shader, DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data), outputs);
        }
        private static bool IsControlFlow(Instruction instruction)
            => instruction.Opcode == 31 || instruction.Opcode == 18 || instruction.Opcode == 21 || instruction.Opcode == 48
                || instruction.Opcode == 22 || instruction.Opcode == Break || instruction.Opcode == 3
                || instruction.Opcode == Continue || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode);

        private static bool UsesResource(Instruction instruction, int register)
        {
            foreach (var operand in instruction.Operands)
                if (operand.Kind == Resource && operand.Indices[0].Immediate == register) return true;
            return false;
        }

        private static Dictionary<ulong, Value> Trace(Shader shader, uint input, int inputLane, bool pixel,
            int depth, int sampler, bool nativeCapture, DxbcStructuredControlFlow fragmentFlow = null)
        {
            var values = new Dictionary<ulong, Value>(); int samples = 0;
            Value Read(Operand operand, int position)
            {
                if (operand.Modifier != 0) return Value.Unknown;
                int lane = operand.Selection == 1 ? operand.Components >> (position * 2) & 3 : operand.Selection == 2 ? operand.Components : position;
                if (operand.Kind == Immediate32)
                    return operand.Literals[operand.Literals.Length == 1 ? 0 : lane] == 1 ? Value.One : Value.Unknown;
                if (operand.Indices.Length != 1 || operand.Indices[0].Relative != null) return Value.Unknown;
                uint register = operand.Indices[0].Immediate;
                if (operand.Kind == Input && register == input && lane == inputLane) return pixel ? Value.EyeInt : Value.Instance;
                return values.TryGetValue(Key(operand.Kind, register, lane), out var value) ? value : Value.Unknown;
            }
            var instructions = shader.Instructions;
            int start = Array.FindIndex(instructions, i => !IsDeclaration(i.Opcode));
            // A late declaration cannot sever an incoming control-flow edge.
            Require(start >= 0, "Capture needs executable code.");
            for (int i = start; i < instructions.Length; ++i)
                Require(!IsDeclaration(instructions[i].Opcode), "Capture declarations must precede the executable.");
            int last = instructions.Length - 1;
            DxbcStructuredControlFlow flow = null;
            Dictionary<ulong, Value>[] paths = null;
            if (pixel)
            {
                while (last >= start && !UsesResource(instructions[last], depth)) --last;
                Require(last >= start, "Capture depth has no actual depth-array sample.");
                // A conditional early return can separate the layer conversion from the sample.
                // Only identical typed definitions on every incoming path survive a join.
                if (nativeCapture && instructions.Any(IsControlFlow) && !instructions.Any(i => i.Opcode == 48))
                {
                    flow = fragmentFlow ?? DxbcStructuredControlFlow.Create(shader);
                    paths = new Dictionary<ulong, Value>[last + 1];
                    paths[start] = values;
                }
            }
            // The native retargeter may save flat layer parity once at entry, then
            // sample inside a branch or loop. Only carry that single immutable
            // lane across blocks. Check even writes after the last static sample
            // because a loop back edge can bring them to its next iteration.
            ulong? entryEye = pixel && nativeCapture && flow == null ? SingleEntryEye(instructions) : null;
            // At most two destinations. Read all operands before killing any source lane.
            var writes = new KeyValuePair<ulong, Value>[8];
            List<ulong> removed = null;
            int remainingWork = DxbcStructuredControlFlow.MaximumAcyclicStateWork;
            for (int at = start; at <= last; ++at)
            {
                var instruction = instructions[at];
                if (flow != null)
                {
                    values = paths[at];
                    paths[at] = null;
                    if (values == null)
                    {
                        Require(!UsesResource(instruction, depth),
                            "An unreachable sample cannot establish physical-eye ownership.");
                        continue;
                    }
                }
                else if (pixel && (IsControlFlow(instruction) || instruction.Opcode == Ret))
                {
                    values.Clear();
                    if (entryEye.HasValue) values[entryEye.Value] = Value.EyeInt;
                }
                if (pixel && UsesResource(instruction, depth))
                {
                    Require((nativeCapture ? instruction.Opcode == 69 || instruction.Opcode == 71 || instruction.Opcode == 72
                            || instruction.Opcode == SampleD || instruction.Opcode == SampleB
                            : instruction.Opcode == 69 && (instruction.Words[0] & 0x80000000u) == 0 && instruction.Operands.Length == 4)
                        && instruction.Operands.Length >= 4 && instruction.Operands[3].Kind == Sampler
                        && instruction.Operands[3].Indices[0].Immediate == sampler && Read(instruction.Operands[1], 2) == Value.EyeFloat,
                        "Capture depth sample is not the exact linked physical-eye layer, sampler and ordinary operation.");
                    if (nativeCapture) DxbcSampleExtensions.ValidateResource(instruction, 8);
                    samples++;
                }
                int count = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                int written = 0;
                for (int index = 0; index < count; ++index)
                {
                    var destination = instruction.Operands[index];
                    if (destination.Kind == Null) continue;
                    Require((destination.Kind == Temp || destination.Kind == Output) && destination.Selection == 0
                        && destination.Indices.Length == 1 && destination.Indices[0].Relative == null,
                        "Capture depth reaching definitions require direct temporary/output destinations.");
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                    {
                        Value value = Value.Unknown;
                        if ((instruction.Words[0] & 0x2000u) == 0 && count == 1)
                        {
                            if (instruction.Opcode == Mov) value = Read(instruction.Operands[1], lane);
                            else if (instruction.Opcode == And)
                            {
                                var a = Read(instruction.Operands[1], lane); var b = Read(instruction.Operands[2], lane);
                                if ((a == Value.Instance || a == Value.EyeInt) && b == Value.One
                                    || (b == Value.Instance || b == Value.EyeInt) && a == Value.One) value = Value.EyeInt;
                            }
                            else if (instruction.Opcode == 86 && Read(instruction.Operands[1], lane) == Value.EyeInt) value = Value.EyeFloat;
                        }
                        writes[written++] = new KeyValuePair<ulong, Value>(Key(destination.Kind, destination.Indices[0].Immediate, lane), value);
                    }
                }
                for (int index = 0; index < written; ++index)
                {
                    var write = writes[index];
                    if (write.Value == Value.Unknown) values.Remove(write.Key);
                    else values[write.Key] = write.Value;
                }
                if (flow == null || at == last) continue;
                var successors = flow.Successors[at];
                for (int i = 0; i < successors.Length; ++i)
                {
                    int next = successors[i];
                    Require(next > at, "Capture branch has an unproved back edge.");
                    if (next > last) continue;
                    var incoming = paths[next];
                    if (incoming == null && i == successors.Length - 1)
                    {
                        paths[next] = values;
                        continue;
                    }
                    remainingWork -= incoming?.Count ?? (1 + values.Count);
                    RequireLimit(remainingWork >= 0, "Capture eye proof exceeds its branch state work budget.");
                    if (incoming == null)
                    {
                        paths[next] = new Dictionary<ulong, Value>(values);
                        continue;
                    }
                    // A pending successor owns its dictionary. Buffer only the keys
                    // lost at this join, since Mono cannot remove during enumeration.
                    foreach (var pair in incoming)
                        if (!values.TryGetValue(pair.Key, out var value) || pair.Value != value)
                            (removed ??= new List<ulong>()).Add(pair.Key);
                    if (removed == null) continue;
                    foreach (ulong key in removed) incoming.Remove(key);
                    removed.Clear();
                }
            }
            Require(!pixel || samples != 0, "Capture depth has no actual depth-array sample.");
            return values;

            ulong? SingleEntryEye(Instruction[] code)
            {
                var first = code[start];
                if (first.Opcode != And || (first.Words[0] & 0x2000u) != 0 ||
                    Read(first.Operands[1], 0) != Value.EyeInt || Read(first.Operands[2], 0) != Value.One) return null;
                var saved = first.Operands[0];
                if (saved.Kind != Temp || saved.Selection != 0 || saved.Components != 1 ||
                    saved.Indices.Length != 1 || saved.Indices[0].Relative != null) return null;
                uint register = saved.Indices[0].Immediate;
                for (int i = start + 1; i < code.Length; ++i)
                {
                    int destinations = DxbcStructuredControlFlow.DestinationCount(code[i].Opcode);
                    for (int j = 0; j < destinations; ++j)
                    {
                        var d = code[i].Operands[j];
                        if (d.Kind == Temp && (d.Selection != 0 || d.Indices.Length != 1 || d.Indices[0].Relative != null ||
                            d.Indices[0].Immediate == register && (d.Components & 1) != 0)) return null;
                    }
                }
                return Key(Temp, register, 0);
            }
        }
    }
}
