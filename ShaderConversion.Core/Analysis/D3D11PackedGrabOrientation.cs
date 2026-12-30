using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11ProgramRetargeter
    {
        // A plain RGBA complement has no independently authored alpha output.
        // The consumer can preserve target alpha without changing the RGB expression.
        internal static bool IsPackedGrabRgbaComplement(byte[] fragment, int captureRegister)
        {
            const int Div = 14, Sample = 69;
            const uint One = 0x3f800000;
            try
            {
                var program = ReadFieldProgram(fragment, 0, -1);
                var code = Straight(program);
                var target = program.Outputs.SingleOrDefault();
                if (target == null || target.Register != 0 || target.SemanticIndex != 0 || target.ComponentType != 3
                    || target.Mask != 15 || !target.Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase)
                    || code.Length != 3 || !Plain(code[0], Div, 3) || !Plain(code[1], Sample, 4) || !Plain(code[2], Add, 3))
                    return false;

                var uv = code[0].Operands; var sample = code[1].Operands; var add = code[2].Operands;
                if (!IsRegister(uv[0], Temp) || uv[0].Components != 3 || !IsRegister(uv[1], Input)
                    || !IsRegister(uv[2], Input, uv[1].Indices[0].Immediate) || uv[1].Modifier != 0 || uv[2].Modifier != 0
                    || Lane(uv[1], 0) != 0 || Lane(uv[1], 1) != 1 || Lane(uv[2], 0) != 3 || Lane(uv[2], 1) != 3
                    || !IsRegister(sample[0], Temp) || sample[0].Components != 15
                    || !IsRegister(sample[1], Temp, uv[0].Indices[0].Immediate) || sample[1].Modifier != 0
                    || Lane(sample[1], 0) != 0 || Lane(sample[1], 1) != 1
                    || !IsRegister(sample[2], Resource, (uint)captureRegister) || sample[2].Modifier != 0
                    || !IsRegister(sample[3], Sampler) || sample[3].Modifier != 0
                    || !IsRegister(add[0], Output, target.Register) || add[0].Components != 15)
                    return false;

                var value = add[1].Kind == Immediate32 ? add[2] : add[1];
                var one = add[1].Kind == Immediate32 ? add[1] : add[2];
                if (!IsRegister(value, Temp, sample[0].Indices[0].Immediate) || value.Modifier != 1) return false;
                for (int lane = 0; lane < 4; lane++)
                    if (!Literal(one, lane, One) || Lane(value, lane) != lane || Lane(sample[2], lane) != lane) return false;
                return true;
            }
            catch (UnsupportedProgramException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        // Recognize screen-space capture coordinates, not just the presence of a
        // stereo scale/offset field. Some fragments already correct the origin.
        internal static bool HasCanonicalPackedGrabOrientation(byte[] vertex, byte[] fragment,
            int packingRegister, int packingRow, int captureRegister)
        {
            const int Div = 14, RoundNearest = 64, Sample = 69;
            try
            {
                var vs = ReadFieldProgram(vertex, 1, -1);
                var ps = ReadFieldProgram(fragment, 0, -1);
                var code = Straight(vs); var pixel = Straight(ps);
                var pos = vs.Outputs.SingleOrDefault(s => s.SystemValue == Position);
                Require(pos != null && pos.ComponentType == 3 && (pos.Mask & 10) == 10,
                    "Packed grab needs Float32 rasterizer Y/W");
                var clipY = Write(code, Output, pos.Register, 1, code.Length);
                var clipW = Write(code, Output, pos.Register, 3, code.Length);
                SignatureElement coordinate = null;
                foreach (var varying in vs.Outputs.Where(s => s.SystemValue == 0 && s.ComponentType == 3 && (s.Mask & 10) == 10))
                {
                    var outY = Write(code, Output, varying.Register, 1, code.Length);
                    var outW = Write(code, Output, varying.Register, 3, code.Length);
                    if (!outW.Equals(clipW) || !Plain(code[outY.index], Mad, 4)) continue;
                    var scale = code[outY.index].Operands[2];
                    if (!Bank(scale, outY.lane, 1) || scale.Modifier != 0) continue;
                    var sum = SourceWrite(code, outY, 1);
                    var offset = SourceWrite(code, outY, 3);
                    if (!Plain(code[sum.index], Add, 3) || !Plain(code[offset.index], Mul, 3)) continue;
                    bool Term((int index, int lane) value, (int index, int lane) clip, uint factor)
                    {
                        var i = code[value.index];
                        if (!Plain(i, Mul, 3)) return false;
                        for (int index = 1; index < 3; index++)
                            if (Literal(i.Operands[index], value.lane, factor)
                                && SourceWrite(code, value, 3 - index).Equals(clip)) return true;
                        return false;
                    }
                    var a = SourceWrite(code, sum, 1); var b = SourceWrite(code, sum, 2);
                    if (!(Term(a, clipW, 0x3f000000) && Term(b, clipY, 0xbf000000)
                        || Term(b, clipW, 0x3f000000) && Term(a, clipY, 0xbf000000))) continue;
                    var offsetInstruction = code[offset.index];
                    var offsetColumn = offsetInstruction.Operands[1].Kind == Cb ? 1 : 2;
                    var bias = offsetInstruction.Operands[offsetColumn];
                    if (!Bank(bias, offset.lane, 3) || bias.Modifier != 0
                        || !SourceWrite(code, offset, 3 - offsetColumn).Equals(clipW)) continue;
                    Require(coordinate == null, "Packed grab has ambiguous vertical varyings");
                    coordinate = varying;
                }
                if (coordinate == null) return false;
                var input = ps.Inputs.SingleOrDefault(s => s.SystemValue == 0 && s.ComponentType == 3
                    && s.Name.Equals(coordinate.Name, StringComparison.OrdinalIgnoreCase)
                    && s.SemanticIndex == coordinate.SemanticIndex && (s.Mask & 10) == 10);
                if (input == null) return false;
                // The modified lanes cannot leak into SV_Position, eye routing,
                // another varying, a resource index or any other pixel output.
                if (!Flow(code, vs, PackingYOrBias, coordinate.Register, false, -1)) return false;
                return Flow(pixel, ps, (o, lane) => IsRegister(o, Input) && o.Indices[0].Immediate == input.Register
                    && Lane(o, lane) == 1, uint.MaxValue, true, captureRegister);

                bool PackingYOrBias(Operand o, int lane) => o.Kind == Cb && o.Indices[0].Immediate == packingRegister
                    && o.Indices[1].Immediate >= packingRow && o.Indices[1].Immediate <= packingRow + 1
                    && (Lane(o, lane) & 1) != 0;
                bool Bank(Operand o, int lane, int component) => o.Kind == Cb && o.Indices.Length == 2
                    && o.Indices[0].Immediate == packingRegister && o.Indices[0].Relative == null
                    && o.Indices[1].Immediate == packingRow && o.Indices[1].Relative != null && Lane(o, lane) == component;

                bool Flow(Instruction[] instructions, FieldProgram program, Func<Operand, int, bool> from,
                    uint output, bool isPixel, int resource)
                {
                    var live = new Dictionary<uint, int>();
                    bool reachedSink = false, divided = false;
                    foreach (var i in instructions)
                    {
                        var target = i.Operands[0]; uint slot = target.Indices[0].Immediate;
                        int writes = target.Components;
                        int marked = 0;
                        bool readCapture = false, qualifiedCapture = false;
                        for (int s = 1; s < i.Operands.Length; s++)
                        {
                            var o = i.Operands[s];
                            if (isPixel && o.Kind == Resource && o.Indices[0].Immediate == resource) readCapture = true;
                            bool IsMarked(Operand op, int lane) => from(op, lane) || op.Kind == Temp
                                && live.TryGetValue(op.Indices[0].Immediate, out int prior) && (prior & 1 << Lane(op, lane)) != 0;
                            foreach (var addr in o.Walk().Skip(1))
                                if (IsMarked(addr, 0)) return false;
                            if (o.Kind == Output) return false;
                            if (o.Kind != Temp && o.Kind != Input && o.Kind != Cb) continue;
                            int read = ReadMask(i, s, program.AnalysisPlan);
                            bool readsMarked = false;
                            for (int lane = 0; lane < 4; lane++)
                                if ((read & 1 << Lane(o, lane)) != 0 && IsMarked(o, lane)) { readsMarked = true; break; }
                            if (!readsMarked) continue;
                            if (isPixel && Plain(i, Sample, 4) && s == 1 && i.Operands[2].Indices[0].Immediate == resource
                                && o.Modifier == 0 && divided)
                            {
                                if (IsMarked(o, 0) || !IsMarked(o, 1)) return false;
                                qualifiedCapture = true; reachedSink = true; continue;
                            }
                            if (o.Modifier != 0 || (i.Words[0] & 0x80fff800u) != 0) return false;
                            if (!isPixel && i.Opcode != Mov && i.Opcode != Mul && i.Opcode != Mad) return false;
                            if (isPixel)
                            {
                                if (o.Kind == Input)
                                {
                                    var divisor = i.Operands.Length == 3 ? i.Operands[2] : null;
                                    if (divided || i.Opcode != Div || s != 1 || divisor == null || !IsRegister(divisor, Input)
                                        || divisor.Indices[0].Immediate != input.Register || divisor.Modifier != 0) return false;
                                    for (int lane = 0; lane < 4; lane++)
                                        if ((writes & 1 << lane) != 0 && IsMarked(o, lane) && Lane(divisor, lane) != 3) return false;
                                    divided = true;
                                }
                                else if (i.Opcode != Mov && i.Opcode != RoundNearest && i.Opcode != Mul && i.Opcode != Div
                                    || i.Opcode == Div && s != 1) return false;
                            }
                            for (int lane = 0; lane < 4; lane++)
                                if ((writes & 1 << lane) != 0 && IsMarked(o, lane)) marked |= 1 << lane;
                        }
                        if (readCapture && !qualifiedCapture) return false;
                        if (target.Kind == Temp)
                        {
                            live.TryGetValue(slot, out int previous);
                            live[slot] = previous & ~writes | marked;
                        }
                        else if (marked != 0)
                        {
                            if (isPixel || slot != output || marked != 2) return false;
                            reachedSink = true;
                        }
                    }
                    return reachedSink;
                }
            }
            catch (UnsupportedProgramException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        // A separate caster-depth array can replace a packed camera texture only
        // when its sampled UV comes from the same projected varying. Retain a
        // scalar horizontal bias, but reject manual packing, clamps or rescaling.
        internal static void RequireProjectedDepth(byte[] vertex, byte[] fragment, int bank, int depth, int? eye)
        {
            const int Div = 14, Itof = 43, Sample = 69;
            var vs = DxbcOriginalPipelineFormat.Parse(vertex, 1).Shader.Instructions;
            var ps = DxbcOriginalPipelineFormat.Parse(fragment, 0).Shader.Instructions
                .Where(i => !IsDeclaration(i.Opcode)).ToArray();
            int read = -1;
            for (int i = 0; i < ps.Length; ++i)
            {
                if (ps[i].Operands.Any(o => o.Kind == Resource))
                {
                    Require(Plain(ps[i], Sample, 4) && IsRegister(ps[i].Operands[2], Resource),
                        "Unexpected projected depth resource");
                    if (IsRegister(ps[i].Operands[2], Resource, (uint)depth))
                    {
                        Require(read < 0, "Repeated projected depth sample");
                        read = i;
                    }
                    else Require(!eye.HasValue && read >= 0 && IsRegister(ps[i].Operands[1], Input),
                        "Expected separate material coordinates after depth");
                }
                else if (read < 0)
                    Require(DxbcStructuredControlFlow.DestinationCount(ps[i].Opcode) == 1 &&
                        ps[i].Operands.Length > 1 && IsRegister(ps[i].Operands[0], Temp), "Depth coordinates cross a control boundary");
            }
            Require(read >= 0, "Missing projected depth sample");
            var x = SourceWrite(ps, (read, 0), 1);
            var y = SourceWrite(ps, (read, 1), 1);
            if (Plain(ps[x.index], Mad, 4))
            {
                Require(eye.HasValue, "Depth bias requires a packed eye binding");
                var bias = ps[x.index].Operands[1];
                var amount = ps[x.index].Operands[2];
                Require(IsRegister(bias, Temp) && bias.Modifier is 0 or 1 && amount.Kind == Immediate32 &&
                    amount.Modifier == 0 && amount.Literals.Length == 1, "Non-scalar depth bias");
                var term = Write(ps, Temp, bias.Indices[0].Immediate, Lane(bias, x.lane), x.index);
                if (Plain(ps[term.index], Add, 3) && ps[term.index].Operands[2].Kind == Immediate32)
                    term = SourceWrite(ps, term, 1);
                var index = ps[term.index].Operands[1];
                Require(Plain(ps[term.index], Itof, 2) && index.Kind == Cb && index.Indices[0].Immediate == eye.Value &&
                    index.Indices[1].Immediate == 0 && index.Modifier == 0 && Lane(index, term.lane) == 0,
                    "Depth bias must depend only on the eye");
                x = SourceWrite(ps, x, 3);
            }
            Require(x.index == y.index && Plain(ps[x.index], Div, 3), "Unproved depth perspective divide");
            var xy = ps[x.index].Operands[1];
            var w = ps[x.index].Operands[2];
            Require(IsRegister(xy, Input) && IsRegister(w, Input, xy.Indices[0].Immediate) &&
                xy.Modifier == 0 && w.Modifier == 0 && Lane(xy, x.lane) == 0 && Lane(xy, y.lane) == 1 &&
                Lane(w, x.lane) == 3 && Lane(w, y.lane) == 3, "Depth sample needs one projected XYW varying");
            uint varying = xy.Indices[0].Immediate;
            for (int i = read + 1; i < ps.Length; ++i)
                if (ps[i].Opcode == Sample)
                    Require(!IsRegister(ps[i].Operands[1], Input, varying), "Projected depth varying also supplies material UV");
            // The vertex proof already checked the full scale/offset operation.
            // Trace its two lanes into this sample rather than trusting the name.
            var code = vs.Where(i => !IsDeclaration(i.Opcode) && i.Opcode != Ret).ToArray();
            Require(code.All(i => i.Operands.Length >= 2 && (IsRegister(i.Operands[0], Temp) || IsRegister(i.Operands[0], Output))),
                "Unsupported projected depth vertex flow");
            var u = Write(code, Output, varying, 0, code.Length);
            var v = Write(code, Output, varying, 1, code.Length);
            Require(u.index == v.index && u.lane == 0 && v.lane == 1 && Plain(code[u.index], Mad, 4),
                "Missing linked depth projection");
            var scale = code[u.index].Operands[2];
            Require(scale.Kind == Cb && scale.Indices[0].Immediate == bank && scale.Indices[1].Immediate == 66,
                "Depth sample bypasses the packed viewport");
        }

        private static Instruction[] Straight(FieldProgram stage)
        {
            var instructions = stage.Shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).ToArray();
            Require(instructions.Length > 1 && instructions.Length <= 256 && instructions.Last().Opcode == Ret
                && instructions.Take(instructions.Length - 1).All(i => DxbcStructuredControlFlow.DestinationCount(i.Opcode) == 1
                    && i.Operands.Length >= 2 && (IsRegister(i.Operands[0], Temp) || IsRegister(i.Operands[0], Output))
                    && i.Operands[0].Modifier == 0 && i.Operands[0].Selection == 0),
                "Packed grab proof requires a bounded straight-line program");
            return instructions.Take(instructions.Length - 1).ToArray();
        }
        private static bool Plain(Instruction i, int opcode, int count)
            => i.Opcode == opcode && i.Operands.Length == count && (i.Words[0] & 0x80fff800u) == 0;
        private static bool Literal(Operand o, int lane, uint bits) => o.Kind == Immediate32 && o.Modifier == 0
            && (o.Literals.Length == 1 ? o.Literals[0] : o.Literals[lane]) == bits;
        private static int Lane(Operand o, int lane)
        {
            Require(o.Selection == 1 || o.Selection == 2, "Packed grab needs a scalar or swizzle");
            return o.Selection == 2 ? o.Components : (o.Components >> (lane * 2)) & 3;
        }
        private static (int index, int lane) SourceWrite(Instruction[] code, (int index, int lane) value, int operand)
        {
            var o = code[value.index].Operands[operand];
            Require(o.Kind == Temp && o.Modifier == 0, "Packed grab expression needs a direct unclamped temporary");
            return Write(code, Temp, o.Indices[0].Immediate, Lane(o, value.lane), value.index);
        }
        private static (int index, int lane) Write(Instruction[] code, int kind, uint register, int lane, int before)
        {
            for (int copies = 0; copies < 16; copies++)
            {
                bool next = false;
                for (int i = before - 1; i >= 0; i--)
                {
                    var op = code[i]; var dest = op.Operands[0];
                    if (dest.Kind != kind || dest.Indices[0].Immediate != register || (dest.Components & 1 << lane) == 0) continue;
                    if (!Plain(op, Mov, 2) || op.Operands[1].Kind != Temp || op.Operands[1].Modifier != 0) return (i,lane);
                    var source = op.Operands[1]; before = i; kind = Temp; register = source.Indices[0].Immediate;
                    lane = Lane(source, lane); next = true; break;
                }
                Require(next, "Packed grab output or temporary has no reaching write");
            }
            throw new UnsupportedProgramException("Packed grab copy chain exceeds its bound");
        }
    }
}
