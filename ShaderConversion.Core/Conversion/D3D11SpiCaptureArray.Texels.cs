using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11SpiCaptureArray
    {
        private enum Origin
        {
            Unknown, Literal, Fixed, Material, ScreenX, ScreenY, W, TexelX, TexelY, Width, Height,
            ProjectedX, ProjectedY, GridX, GridY
        }

        // Prove the screen coefficient stays one, even across reused swizzles. Independent grid
        // samples may depend only on texture dimensions and constants, including fixed loop counters.
        // Execute the counter arithmetic only. All original float arithmetic stays in the shader.
        private static void RequireTexelReads(Shader pixel, SignatureElement[] inputs, SignatureElement[] outputs,
            StraightValues vertex, Value clipX, Value clipY, Value clipW, (int Register, int Row)? projectionSign,
            (int Register, int Row) texels, Dictionary<Instruction, bool> captures)
        {
            const int BreakC = 3, Dp2 = 15, EndLoop = 22, Iadd = 30, Ige = 33, Itof = 43, Loop = 48, Min = 51, Sqrt = 75;
            var code = pixel.Instructions;
            int first = System.Array.FindIndex(code, captures.ContainsKey);
            Require(first > 0 && Plain(code[first - 1], Div, 3) && IsRegister(code[first - 1].Operands[2], Input),
                "Texel offsets require a linked full-eye projection.");
            uint screen = code[first - 1].Operands[2].Indices[0].Immediate;
            RequireFullEyeVarying(vertex, LinkedVarying(screen, 11, pixel, inputs, outputs), clipX, clipY, clipW, projectionSign);
            foreach (var input in inputs)
                if (input.UsedMask != 0 && input.Register != screen)
                    LinkedVarying(input.Register, input.UsedMask, pixel, inputs, outputs);

            var flow = DxbcStructuredControlFlow.Create(pixel);
            int last = System.Array.FindLastIndex(code, captures.ContainsKey);
            for (int loop = flow.EnclosingLoops[last]; loop >= 0; loop = flow.EnclosingLoops[loop]) last = flow.Ends[loop];
            var seen = new HashSet<Instruction>();
            uint temporaryCount = code.Single(i => i.Opcode == DclTemps).Suffix[0];
            RequireLimit(temporaryCount > 0 && temporaryCount <= 4096, "Invalid temporary register count for texel analysis.");
            var lanes = new (Origin Kind, int Bits)[4 * temporaryCount];
            var writes = new (Origin Kind, int Bits)[4];
            int visits = 0;
            for (int pc = 0; pc <= last;)
            {
                RequireLimit(++visits <= 4096, "Capture texel analysis exceeded its fixed loop budget.");
                var ins = code[pc];
                var args = ins.Operands;
                var next = flow.Successors[pc];
                if (ins.Opcode == BreakC)
                {
                    var predicate = Read(args[0], 0);
                    Require(predicate.Kind == Origin.Literal && next.Length == 2, "Capture grid needs fixed loop bounds.");
                    bool exit = (ins.Words[0] & 0x40000) != 0 ? predicate.Bits != 0 : predicate.Bits == 0;
                    pc = next[exit ? 1 : 0];
                    continue;
                }
                Require(next.Length == 1, "Capture texel reads need deterministic control flow.");
                pc = next[0];
                if (IsDeclaration(ins.Opcode) || ins.Opcode is Loop or EndLoop) continue;
                Require(DxbcStructuredControlFlow.DestinationCount(ins.Opcode) == 1 && IsRegister(args[0], Temp),
                    "Capture texel analysis requires direct temporary writes.");
                if (captures.ContainsKey(ins))
                {
                    var x = Read(args[1], 0).Kind;
                    var y = Read(args[1], 1).Kind;
                    Require(x == Origin.ProjectedX && y == Origin.ProjectedY || x == Origin.GridX && y == Origin.GridY,
                        "Capture must retain full-eye XY plus texel offsets or a fixed size-derived grid.");
                    seen.Add(ins);
                }
                var dest = args[0];
                Require(dest.Indices[0].Immediate < temporaryCount, "Invalid texel temporary destination.");
                for (int lane = 0; lane < 4; ++lane)
                    if ((dest.Components & (1 << lane)) != 0) writes[lane] = Evaluate(ins, lane);
                for (int lane = 0; lane < 4; ++lane)
                    if ((dest.Components & (1 << lane)) != 0) lanes[dest.Indices[0].Immediate * 4 + lane] = writes[lane];
            }
            Require(seen.Count == captures.Count, "Unvisited capture in texel analysis.");

            (Origin Kind, int Bits) Read(Operand source, int lane)
            {
                if (source.Kind == Immediate32 && source.Modifier == 0)
                    return (Origin.Literal, unchecked((int)source.Literals[source.Literals.Length == 1 ? 0 : lane]));
                if (source.Indices.Length == 0) return default;
                int component = Lane(source, lane);
                uint slot = source.Indices[0].Immediate;
                (Origin Kind, int Bits) value = default;
                if (IsRegister(source, Temp))
                {
                    Require(slot < temporaryCount, "Invalid texel temporary input.");
                    value = lanes[slot * 4 + component];
                }
                else if (IsRegister(source, Input))
                    value.Kind = slot != screen ? Origin.Material : component switch
                    {
                        0 => Origin.ScreenX, 1 => Origin.ScreenY, 3 => Origin.W, _ => Origin.Unknown
                    };
                else if (source.Kind == Cb && source.Indices.Length == 2 && slot == texels.Register && source.Indices[0].Relative == null
                    && source.Indices[1].Relative == null)
                    value.Kind = source.Indices[1].Immediate != texels.Row ? Origin.Material : component switch
                    {
                        0 => Origin.TexelX, 1 => Origin.TexelY, 2 => Origin.Width, _ => Origin.Height
                    };
                return source.Modifier == 0 || value.Kind == Origin.Material ? value : default;
            }

            (Origin, int) Evaluate(Instruction instruction, int lane)
            {
                var args = instruction.Operands;
                int op = instruction.Opcode;
                if ((instruction.Words[0] & ControlsMask) != 0) return default;
                if (op == Sample)
                    return !captures.ContainsKey(instruction) && Scalar(Read(args[1], 0).Kind) && Scalar(Read(args[1], 1).Kind)
                        ? (Origin.Material, 0) : default;
                if (op is Dp2 or Dp3)
                {
                    for (int component = 0; component < (op == Dp2 ? 2 : 3); ++component)
                        if (!Scalar(Read(args[1], component).Kind) || !Scalar(Read(args[2], component).Kind)) return default;
                    return (Origin.Material, 0);
                }
                if (op is not (Mov or Itof or Rsq or Sqrt or Iadd or Ige or Mul or Mad or Add or Div or Min)) return default;
                var a = Read(args[1], lane);
                if (op == Mov) return a;
                if (op == Itof) return a.Kind == Origin.Literal ? (Origin.Fixed, 0) : default;
                if (op is Rsq or Sqrt) return Scalar(a.Kind) ? (Origin.Material, 0) : default;
                var b = Read(args[2], lane);
                if (op is Iadd or Ige)
                    return a.Kind == Origin.Literal && b.Kind == Origin.Literal
                        ? (Origin.Literal, op == Iadd ? unchecked(a.Bits + b.Bits) : a.Bits >= b.Bits ? -1 : 0) : default;
                if (op == Div)
                {
                    if (b.Kind == Origin.W)
                        return (a.Kind == Origin.ScreenX ? Origin.ProjectedX : a.Kind == Origin.ScreenY ? Origin.ProjectedY : Origin.Unknown, 0);
                    if (b.Kind is Origin.Width or Origin.Height)
                        return (a.Kind == Origin.Width ? Origin.GridX : a.Kind == Origin.Height ? Origin.GridY : Origin.Unknown, 0);
                    return default;
                }
                if (op == Min) return Scalar(a.Kind) && Scalar(b.Kind) ? (Origin.Material, 0) : default;
                if (op == Add) return (SumOf(a.Kind, b.Kind), 0);
                var product = ProductOf(a.Kind, b.Kind);
                return (op == Mad ? SumOf(product, Read(args[3], lane).Kind) : product, 0);
            }

            static bool Scalar(Origin value) => value is Origin.Literal or Origin.Fixed or Origin.Material;
            static Origin ProductOf(Origin a, Origin b)
            {
                if (Scalar(a)) (a, b) = (b, a);
                if (!Scalar(b)) return Origin.Unknown;
                if (a is Origin.TexelX or Origin.TexelY) return a;
                if (a == Origin.Material || b == Origin.Material) return Scalar(a) ? Origin.Material : Origin.Unknown;
                if (a is Origin.Width or Origin.Height) return a;
                return Scalar(a) ? Origin.Fixed : Origin.Unknown;
            }
            static Origin SumOf(Origin a, Origin b)
            {
                if (Scalar(a) && Scalar(b)) return a == Origin.Material || b == Origin.Material ? Origin.Material : Origin.Fixed;
                if (b is Origin.TexelX or Origin.TexelY) (a, b) = (b, a);
                if (a == Origin.TexelX && b == Origin.ScreenX || a == Origin.TexelY && b == Origin.ScreenY) return b;
                return Origin.Unknown;
            }
        }
    }
}
