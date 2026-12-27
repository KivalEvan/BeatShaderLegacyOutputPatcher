using System;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Structural evidence for a lossy base-color fallback, never a proof of identical shading.
    // Track channels through direct register writes. A mask, a lookup coordinate, or
    // three copies of the same channel do not establish a color image.
    internal static class DxbcBaseImage
    {
        private const int Sample = 69, Discard = 13, Lt = 49, Ge = 29, DeclareResource = 88;
        private const int If = 31, Else = 18, EndIf = 21, Dp2 = 15, Dp4 = 17;
        private const int Div = 14, Eq = 24, Exp = 25, Frc = 26, Iadd = 30, Log = 47, Min = 51, Max = 52, RoundNi = 65, RoundNe = 64, Sqrt = 75, Utof = 86;
        [Flags]
        private enum Source : ushort { None = 0, Red = 1, Green = 2, Blue = 4, Alpha = 8, Mask = 16, U = 32, V = 64, Other = 128, AlphaTest = 256, MaskTest = 512, Auxiliary = 1024, Coordinates = U | V }

        // A nonzero interpolator needs a separate link to the mesh's first UV channel.
        internal static bool MatchPixel(byte[] bytes, int image, int mask, int auxiliary, out (int Buffer, int Offset) clip,
            out bool conditionalImage, out uint semantic, bool vertexTint, out (int Buffer, int Offset) tint)
        {
            tint = (-1, -1);
            clip = (-1, -1);
            conditionalImage = false;
            semantic = 0;
            if (image < 0 || image >= 128 || mask < -1 || mask >= 128
                || image == mask || auxiliary >= 0 && (auxiliary >= 128 || auxiliary == image || mask >= 0)) return false;
            var program = DxbcOriginalPipelineFormat.Parse(bytes, 0);
            uint uv = uint.MaxValue;
            int candidates = 0;
            foreach (var input in program.Inputs)
            {
                if (!IsUv(input)) continue;
                candidates++;
                if (uv != uint.MaxValue && semantic == 0)
                {
                    if (input.SemanticIndex == 0) return false;
                    continue;
                }
                uv = input.Register;
                semantic = input.SemanticIndex;
            }
            if (uv == uint.MaxValue || semantic != 0 && candidates != 1) return false;
            var code = program.Shader.Instructions;
            int temps = 0, declared = 0, sampled = 0, discarded = 0;
            foreach (var instruction in code)
            {
                if (!IsDeclaration(instruction.Opcode)) break;
                if (instruction.Opcode == DclTemps) temps = (int)instruction.Suffix[0];
                if (instruction.Opcode != DeclareResource) continue;
                var resource = instruction.Operands[0];
                if (!IsRegister(resource, Resource)) return false;
                int slot = (int)resource.Indices[0].Immediate;
                if (slot != image && slot != mask && slot != auxiliary) continue;
                if (((instruction.Words[0] >> 11) & 31) != 3 || instruction.Suffix[0] != 0x5555) return false;
                declared |= slot == image ? 1 : 2;
            }
            int expected = mask < 0 && auxiliary < 0 ? 1 : 3;
            if (declared != expected || (uint)temps > 4096) return false;
            // Last register holds target zero. Stage all lanes before committing a partial/self write.
            var lanes = new Source[4 * (temps + 1)];
            var next = new Source[4];
            bool conditional = false;
            for (int i = 0; i < code.Length; i++)
            {
                var instruction = code[i];
                int op = instruction.Opcode;
                var args = instruction.Operands;
                if (IsDeclaration(op)) continue;
                if (op == Ret)
                {
                    return (clip.Buffer >= 0) == (discarded > 0) && !conditional && i == code.Length - 1 && sampled == expected && (mask < 0 || discarded == 2)
                        && (lanes[4 * temps] & ~Source.Coordinates) == Source.Red
                        && (lanes[4 * temps + 1] & ~Source.Coordinates) == Source.Green
                        && (lanes[4 * temps + 2] & ~Source.Coordinates) == Source.Blue;
                }
                // Independent lighting alternatives can vary. Neither arm may
                // change a tracked lane, introduce a clip or choose the image.
                if (op == If)
                {
                    if (conditional || Read(args[0], 0) != Source.None)
                    {
                        conditionalImage = sampled == 1 && expected == 1;
                        return false;
                    }
                    conditional = true;
                    continue;
                }
                if (op == EndIf || op == Else)
                {
                    if (!conditional) return false;
                    conditional = op == Else;
                    continue;
                }
                if (op == Discard)
                {
                    if (conditional || discarded >= 2 || discarded == 0 && clip.Buffer < 0 || (instruction.Words[0] & (1u << 18)) == 0
                        || Read(args[0], 0) != (discarded == 0 ? Source.AlphaTest : Source.MaskTest)) return false;
                    discarded++;
                    continue;
                }
                if (op == MovC && sampled == 1 && expected == 1)
                    conditionalImage = true;
                bool arithmetic = op == Mov || op == Mul || op == Add || op == Mad;
                if (!arithmetic && op != Sample && op != Ge && op != Lt && op != Dp2 && op != Dp3 && op != Dp4
                    && op != Rsq && op != Div && op != Min && op != Max && op != RoundNi && op != RoundNe && op != Sqrt && op != Utof && op != Ftoi
                    && op != Iadd && op != And && op != 60 && op != Ishl && op != Frc && op != Eq && op != MovC && op != Exp && op != Log) return false;
                var dest = args[0];
                if (dest.Selection != 0) return false;
                int target;
                if (IsRegister(dest, Output, 0)) target = temps;
                else if (IsRegister(dest, Temp) && dest.Indices[0].Immediate < temps) target = (int)dest.Indices[0].Immediate;
                else return false;
                bool color = false, coverage = false, detail = false;
                if (op == Sample)
                {
                    if (!IsRegister(args[2], Resource) || args[2].Selection != 1 || !IsRegister(args[3], Sampler)) return false;
                    int slot = (int)args[2].Indices[0].Immediate;
                    color = slot == image;
                    coverage = mask >= 0 && slot == mask;
                    detail = auxiliary >= 0 && slot == auxiliary;
                    var u = Read(args[1], 0); var v = Read(args[1], 1);
                    if (color || coverage || detail)
                    {
                        int bit = color ? 1 : 2;
                        if (conditional || (sampled & bit) != 0) return false;
                        if (!coverage ? u != Source.U || v != Source.V : (u | v) != Source.None) return false;
                        if (color && vertexTint && !VertexTintProduct(program, i, out tint)) return false;
                        sampled |= bit;
                    }
                    else if ((u | v | Read(args[1], 2)) != Source.None) return false;
                }
                for (int c = 0; c < 4; c++)
                {
                    if ((dest.Components & (1 << c)) == 0) continue;
                    Source value = Source.None;
                    if (op == Sample)
                    {
                        int component = Lane(args[2], c);
                        if (color) value = (Source)(1 << component);
                        if (coverage) value = component == 0 ? Source.Mask : Source.Other;
                        if (detail) value = Source.Auxiliary;
                    }
                    else
                    {
                        for (int a = 1; a < args.Length; a++)
                        {
                            if (op >= Dp2 && op <= Dp4)
                                for (int j = 0; j < op - Dp2 + 2; j++) value |= Read(args[a], j);
                            else value |= Read(args[a], c);
                        }
                        if (op == MovC && Read(args[1], c) == Source.None && Read(args[2], c) == Read(args[3], c))
                            value = Read(args[2], c);
                        else if (op == Lt && value == Source.Alpha && args[2].Kind == Cb)
                        {
                            var threshold = args[2];
                            int lane = Lane(threshold, c);
                            if (clip.Buffer >= 0 || lane < 0 || threshold.Modifier != 0 || args[1].Modifier != 0
                                || threshold.Indices.Length != 2 || threshold.Indices[0].Relative != null
                                || threshold.Indices[1].Relative != null) return false;
                            clip = ((int)threshold.Indices[0].Immediate, checked((int)threshold.Indices[1].Immediate * 16 + lane * 4));
                            value = Source.AlphaTest;
                        }
                        else if (op == Ge && value == Source.Mask && Read(args[1], c) == Source.Mask
                            || op == Lt && discarded == 1 && mask < 0 && value == Source.None && args[2].Kind == ImmediateCb)
                            value = Source.MaskTest;
                        else if (value == Source.Auxiliary)
                        {
                            // An unset detail texture may only contribute through a reduced lighting scalar.
                            if (op == Dp2 || op == Dp3 || op == Dp4) value = Source.None;
                        }
                        else if (!arithmetic && value != Source.None)
                        {
                            // Component-wise tiling retains the UV axes. A radial fade may modulate
                            // color, but mixing the axes disqualifies it as an image coordinate.
                            if ((value & ~Source.Coordinates) != 0) value = Source.Other;
                            else if (op >= Dp2 && op <= Dp4) value = Source.Coordinates;
                        }
                    }
                    if (conditional && (value | lanes[4 * target + c]) != Source.None) return false;
                    next[c] = value;
                }
                for (int c = 0; c < 4; c++)
                    if ((dest.Components & (1 << c)) != 0) lanes[4 * target + c] = next[c];
            }
            return false;

            Source Read(Operand input, int c)
            {
                if (input.Kind == Immediate32) return Source.None;
                if (input.Kind == Cb || input.Kind == ImmediateCb)
                {
                    foreach (var index in input.Indices)
                        if (index.Relative != null && Read(index.Relative, 0) != Source.None) return Source.Other;
                    return Source.None;
                }
                int lane = Lane(input, c);
                if (lane < 0) return Source.Other;
                if (IsRegister(input, Input))
                    return input.Indices[0].Immediate != uv ? Source.None : lane == 0 ? Source.U : lane == 1 ? Source.V : Source.None;
                if (!IsRegister(input, Temp) || input.Indices[0].Immediate >= temps) return Source.Other;
                return lanes[4 * input.Indices[0].Immediate + lane];
            }
        }

        private static bool IsUv(SignatureElement element)
            => element.Name.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase)
                && element.SystemValue == 0 && element.ComponentType == 3 && (element.Mask & 3) == 3;

        // SrcAlpha needs the complete product. An RGB image whose red channel
        // controls opacity cannot use the RGBA vertex-color fallback.
        private static bool VertexTintProduct(DxbcOriginalPipelineFormat.Decoded pixel, int sample,
            out (int Buffer, int Offset) tint)
        {
            tint = (-1, -1);
            uint color = FindInput(pixel.Inputs, 0, true);
            var code = pixel.Shader.Instructions;
            var dest = code[sample].Operands[0];
            if (color == uint.MaxValue || !IsRegister(dest, Temp) || dest.Components != 15
                || !Identity(code[sample].Operands[2], 4) || Saturates(code[sample])) return false;
            bool colored = false;
            for (int i = sample + 1; i < code.Length; i++)
            {
                var op = code[i];
                if (op.Opcode == Ret)
                    return i == code.Length - 1 && IsRegister(dest, Output, 0) && colored && tint.Buffer >= 0;
                if (op.Opcode != Mul || Saturates(op) || !IsRegister(dest, Temp)) return false;
                var left = op.Operands[1];
                var right = op.Operands[2];
                if (!Identity(left, 4) || !Identity(right, 4)) return false;
                uint previous = dest.Indices[0].Immediate;
                if (IsRegister(right, Temp, previous)) (left, right) = (right, left);
                if (!IsRegister(left, Temp, previous)) return false;
                if (!colored && IsRegister(right, Input, color)) colored = true;
                else if (tint.Buffer < 0 && right.Kind == Cb && right.Indices.Length == 2
                    && right.Indices[0].Relative == null && right.Indices[1].Relative == null)
                    tint = (checked((int)right.Indices[0].Immediate), checked((int)right.Indices[1].Immediate * 16));
                else return false;
                dest = op.Operands[0];
                if (dest.Selection != 0 || dest.Components != 15) return false;
            }
            return false;
        }

        private static bool Saturates(Instruction op) => (op.Words[0] & (1u << 13)) != 0;

        private static bool Identity(Operand input, int lanes)
        {
            if (input.Modifier != 0) return false;
            for (int i = 0; i < lanes; i++) if (Lane(input, i) != i) return false;
            return true;
        }

        private static uint FindInput(SignatureElement[] entries, uint index, bool color)
        {
            uint register = uint.MaxValue;
            foreach (var entry in entries)
            {
                if (entry.SemanticIndex != index) continue;
                if (color ? !entry.Name.Equals("COLOR", StringComparison.OrdinalIgnoreCase)
                    || entry.Mask != 15 || entry.SystemValue != 0 || entry.ComponentType != 3 : !IsUv(entry)) continue;
                if (register != uint.MaxValue) return uint.MaxValue;
                register = entry.Register;
            }
            return register;
        }

        internal static bool ForwardsInputs(byte[] bytes, uint semantic, bool vertexTint)
        {
            var vertex = DxbcOriginalPipelineFormat.Parse(bytes, 1);
            return Copies(vertex, semantic, false) && (!vertexTint || Copies(vertex, 0, true));
        }

        // Only direct, unmodified copies qualify. Generated coordinates, other
        // mesh UV sets and conditional or partial overwrites are different inputs.
        private static bool Copies(DxbcOriginalPipelineFormat.Decoded vertex, uint semantic, bool color)
        {
            uint source = FindInput(vertex.Inputs, 0, color), target = FindInput(vertex.Outputs, semantic, color);
            int mask = color ? 15 : 3;
            if (source == uint.MaxValue || target == uint.MaxValue) return false;
            bool copied = false;
            var code = vertex.Shader.Instructions;
            for (int i = 0; i < code.Length; i++)
            {
                var op = code[i];
                if (IsDeclaration(op.Opcode)) continue;
                if (op.Opcode == Ret) return copied && i == code.Length - 1;
                // Reject control flow and multi-destination writes. Independent work
                // such as stereo eye selection does not affect the UV link.
                if (DxbcStructuredControlFlow.DestinationCount(op.Opcode) != 1) return false;
                var dest = op.Operands[0];
                if (dest.Kind != Output) continue;
                if (!IsRegister(dest, Output) || dest.Selection != 0) return false;
                if (!IsRegister(dest, Output, target) || (dest.Components & mask) == 0) continue;
                var value = op.Operands[1];
                if (copied || op.Opcode != Mov || Saturates(op) || (dest.Components & mask) != mask
                    || !IsRegister(value, Input, source) || !Identity(value, color ? 4 : 2)) return false;
                copied = true;
            }
            return false;
        }

        private static int Lane(Operand input, int c)
            => input.Selection == 1 ? input.Components >> (2 * c) & 3 : input.Selection == 2 ? input.Components & 3 : -1;
    }
}
