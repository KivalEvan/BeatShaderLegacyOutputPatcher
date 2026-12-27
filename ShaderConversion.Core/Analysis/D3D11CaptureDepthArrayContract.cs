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
                var vs = Read(vertex, 1); var ps = Read(pixel, 0);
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
                var declaration = ps.Item1.Instructions.Where(i => i.Opcode >= 98 && i.Opcode <= 100
                    && i.Operands[0].Indices[0].Immediate == pixelLayer.Register).ToArray();
                Require(declaration.Length == 1 && declaration[0].Operands[0].Components == pixelLayer.Mask && (declaration[0].Words[0] >> 11 & 15) == 1,
                    "Capture depth eye input must retain flat interpolation.");
                var outputs = Trace(vs.Item1, instance.Register, 0, false, -1, -1, nativeCapture);
                Require(outputs.TryGetValue(Key(Output, vertexLayer.Register, lane), out var eye) && eye == Value.EyeInt,
                    "Capture depth vertex layer is not the current physical instance parity.");
                var resource = ps.Item1.Instructions.Where(i => i.Opcode == 88 && i.Operands[0].Indices[0].Immediate == textureRegister).ToArray();
                Require(resource.Length == 1 && (resource[0].Words[0] >> 11 & 31) == 8 && resource[0].Words.Last() == 0x5555u,
                    "Capture depth requires its exact FLOAT Texture2DArray declaration.");
                var sampler = ps.Item1.Instructions.Where(i => i.Opcode == 90 && i.Operands[0].Indices[0].Immediate == samplerRegister).ToArray();
                Require(sampler.Length == 1 && (sampler[0].Words[0] >> 11 & 15) == 0,
                    "Capture depth requires its original ordinary sampler.");
                Trace(ps.Item1, pixelLayer.Register, lane, true, textureRegister, samplerRegister, nativeCapture);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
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
        private static Tuple<Shader, SignatureElement[], SignatureElement[]> Read(byte[] bytes, int stage)
        {
            var valid = D3D11ProgramValidator.Validate(bytes);
            if (!valid.Success) throw new UnsupportedProgramException("Capture depth program: " + string.Join("; ", valid.Diagnostics), valid.RejectionKind);
            var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            DxbcProgramModel.RequireStage(shader.Version, stage);
            Require(shader.Instructions.Last().Opcode == Ret && shader.Instructions.Count(i => i.Opcode == Ret) == 1,
                "Capture depth requires one terminal return.");
            Require(stage != 1 || !shader.Instructions.Any(IsControlFlow),
                "Capture depth vertex eye output requires straight-line reaching definitions.");
            return Tuple.Create(shader, DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data), DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data));
        }
        private static bool IsControlFlow(Instruction instruction)
            => instruction.Opcode == 31 || instruction.Opcode == 18 || instruction.Opcode == 21 || instruction.Opcode == 48
                || instruction.Opcode == 22 || instruction.Opcode == Break || instruction.Opcode == 3
                || instruction.Opcode == Continue || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode);

        private static Dictionary<ulong, Value> Trace(Shader shader, uint input, int inputLane, bool pixel, int depth, int sampler, bool nativeCapture)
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
            var instructions = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Opcode != Ret).ToArray();
            if (pixel)
            {
                int lastDepthUse = Array.FindLastIndex(instructions,
                    instruction => instruction.Operands.Any(operand => operand.Kind == Resource && operand.Indices[0].Immediate == depth));
                Require(lastDepthUse >= 0, "Capture depth has no actual depth-array sample.");
                instructions = instructions.Take(lastDepthUse + 1).ToArray();
            }
            foreach (var instruction in instructions)
            {
                // The flat pixel input is immutable. A temporary from a different
                // branch or loop iteration cannot establish the sampled eye.
                if (pixel && IsControlFlow(instruction)) values.Clear();
                var resourceUses = instruction.Operands.Where(o => o.Kind == Resource && o.Indices[0].Immediate == depth).ToArray();
                if (resourceUses.Length != 0)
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
                var writes = new List<Tuple<ulong, Value>>();
                foreach (var destination in instruction.Operands.Take(count))
                {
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
                        writes.Add(Tuple.Create(Key(destination.Kind, destination.Indices[0].Immediate, lane), value));
                    }
                }
                foreach (var write in writes) values[write.Item1] = write.Item2;
            }
            Require(!pixel || samples != 0, "Capture depth has no actual depth-array sample.");
            return values;
        }
    }
}
