using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // The original complete SPI pipeline is already linked. Verify that every
        // geometry emission passes the same projection and eye to the fog sample.
        internal static byte[] UseNativeGeometryBloomOffsets(byte[] program, OriginalSpiPipelineStagePlan plan,
            BufferScalarLocation ratioX, BufferScalarLocation ratioY, BufferScalarLocation oldOffset,
            BufferScalarLocation projectionSign, int targetRow, out string semantic, out int semanticIndex)
        {
            const int stage = 2, utof = 86, dp2 = 15, emitStream = 117;
            var pipeline = DxbcOriginalPipelineFormat.Parse(program, stage);
            var code = pipeline.Shader.Instructions;
            SignatureElement uv = null;
            int layerRegister = -1;
            foreach (var output in pipeline.Outputs)
                if (output.SystemValue == RenderTargetArrayIndex && output.Mask == 1)
                    One(ref layerRegister, (int)output.Register);
            Require(layerRegister >= 0, "Geometry bloom requires a scalar layer");
            int slot = oldOffset.Register;
            int dot = -1, subtract = -1, temps = -1, bank = -1, projectionReads = 0;
            var xUses = new List<int>();
            var yUses = new List<int>();
            var emits = new List<int>();
            for (int at = 0; at < code.Length; ++at)
            {
                var instruction = code[at];
                if (instruction.Opcode == DclTemps) One(ref temps, at);
                if (instruction.Opcode == DclCb && At(instruction.Operands[0], slot, (int)instruction.Operands[0].Indices[1].Immediate))
                    One(ref bank, at);
                if (instruction.Opcode == emitStream) emits.Add(at);
                if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int i = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); i < instruction.Operands.Length; ++i)
                {
                    var operand = instruction.Operands[i];
                    if (operand.Kind != Cb) continue;
                    if (operand.Indices[0].Immediate == slot)
                        Require(operand.Indices.All(index => index.Relative == null) && operand.Indices[1].Immediate != targetRow,
                            "Geometry bloom extended row is already observed");
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, i, plan.Textures);
                    bool Reads(BufferScalarLocation value) => At(operand, value.Register, value.Row) && (mask & 1 << value.Component) != 0;
                    if (Reads(ratioX) || Reads(ratioY))
                    {
                        Require(instruction.Opcode == Mad && i == 2 && operand.Modifier == 0 && !(Reads(ratioX) && Reads(ratioY)),
                            "Geometry bloom ratio is consumed outside its coordinate instruction");
                        (Reads(ratioX) ? xUses : yUses).Add(at);
                    }
                    if (Reads(oldOffset))
                    {
                        Require(mask == 1 << oldOffset.Component, "Geometry bloom offset shares live constant lanes");
                        if (instruction.Opcode == dp2 && i == 1 && operand.Modifier == 0) One(ref dot, at);
                        else
                        {
                            Require(instruction.Opcode == Add && i == 2 && operand.Modifier == 1,
                                "Geometry bloom source offset has an additional use");
                            One(ref subtract, at);
                        }
                    }
                    if (Reads(projectionSign)) ++projectionReads;
                }
            }
            Require(dot > 0 && subtract == dot + 1 && projectionReads > 0 && bank >= 0 && temps >= 0 &&
                emits.Count > 0 && xUses.Count == emits.Count && yUses.Count == emits.Count &&
                code.Single(i => i.Opcode == 94).Suffix[0] == emits.Count,
                "Geometry bloom needs one proved pair for every authored emission and the exact source offset");
            Require(code[dot - 1].Opcode == utof, "Geometry bloom legacy offset needs the original converted eye");
            var convertedEye = code[dot - 1];
            var eyeOutput = convertedEye.Operands[0];
            var rawEye = convertedEye.Operands[1];
            int eyeLane = Lane(eyeOutput);
            int eyeReg = Register(eyeOutput);
            Require(Direct(rawEye, Temp) && rawEye.Modifier == 0 &&
                eyeOutput.Words.SequenceEqual(code[dot].Operands[0].Words) &&
                eyeOutput.Words.SequenceEqual(code[subtract].Operands[0].Words) &&
                IsScalarOf(code[dot].Operands[2], eyeReg, eyeLane, 0) &&
                IsScalarOf(code[dot].Operands[2], eyeReg, eyeLane, 1) &&
                IsScalarOf(code[subtract].Operands[1], eyeReg, eyeLane, eyeLane),
                "Geometry bloom legacy dot/subtract does not exclusively consume the converted eye");
            int rawEyeLane = SourceLane(rawEye, eyeLane);
            int rawEyeRegister = Register(rawEye);
            // Equal register numbers do not imply equal eye values. In particular,
            // a shader may save and restore the layer around an unrelated UTOF.
            for (int at = dot - 1; at < emits[emits.Count - 1]; at++)
                Require(!Writes(code[at], Temp, rawEyeRegister, rawEyeLane),
                    "Geometry bloom eye value changes before the final layer emission");
            int scratch = checked((int)code[temps].Suffix[0]);
            RequireLimit(scratch < 4095, "Geometry bloom needs two private geometry temporaries");
            var centers = new Dictionary<int, uint[]>();
            var verticalTerms = new HashSet<int>();
            var horizontalCorrections = new HashSet<int>();
            int lastEmit = subtract;
            for (int i = 0; i < emits.Count; ++i)
            {
                int emit = emits[i], x = xUses[i], y = yUses[i];
                int verticalLane = Lane(code[y].Operands[0]);
                int center = FindNativeBloomCenter(code, y, verticalLane, out uint[] screenY);
                int horizontalLane = Lane(code[x].Operands[0]);
                int xCenter = FindNativeBloomCenter(code, x, horizontalLane, out uint[] screenX);
                int correctionLane = (int)(screenX[0] >> 4 & 3);
                int correctionRegister = (int)screenX[1];
                int correction = xCenter - 1;
                while (correction > lastEmit && !Writes(code[correction], Temp, correctionRegister, correctionLane)) --correction;
                Require(correction > lastEmit && code[correction].Opcode == Add &&
                    code[correction].Operands.Skip(1).Count(operand => IsScalarOf(operand, eyeReg, eyeLane, correctionLane)) == 1,
                    "Geometry bloom horizontal coordinate does not consume the single proven eye correction");
                horizontalCorrections.Add(correction);
                Require(x > lastEmit && center > lastEmit && y < emit && x < emit && center < y &&
                    !code.Skip(lastEmit + 1).Take(emit - lastEmit - 1).Any(op => op.Opcode is Break or 3 or 4 or Case or Continue or 8 or Default or 18 or 21 or 22 or EndSwitch or 31 or 48 or Ret or 63 or Switch),
                    "Geometry bloom coordinate writes lack a direct emission");
                CheckOutput(x, 2, emit);
                CheckOutput(y, 3, emit);
                var layerWrite = code[OutputWrite(layerRegister, 0, Math.Max(x, y), emit)];
                Require(layerWrite.Opcode == Mov && IsScalarOf(layerWrite.Operands[1], rawEyeRegister, rawEyeLane, 0),
                    "Geometry bloom eye correction and emitted layer differ");
                centers.Add(center, screenY);
                verticalTerms.Add(y);
                lastEmit = emit;
            }

            for (int at = subtract + 1; at < code.Length; ++at)
            {
                var instruction = code[at];
                Require(!Writes(instruction, Temp, eyeReg, eyeLane), "Geometry bloom correction is overwritten during emissions");
                if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                int reads = 0;
                for (int i = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); i < instruction.Operands.Length; ++i)
                    if (IsRegister(instruction.Operands[i], Temp, (uint)eyeReg) &&
                        (D3D11OriginalSpiPipelineSource.ReadMask(instruction, i, plan.Textures) & 1 << eyeLane) != 0)
                        ++reads;
                Require(reads == (horizontalCorrections.Contains(at) ? 1 : 0),
                    "Geometry bloom eye correction has an additional observer");
            }

            var instructions = new List<Instruction>(code.Length + centers.Count * 2);
            for (int at = 0; at < code.Length; ++at)
            {
                var instruction = code[at];
                if (at == dot)
                {
                    instructions.Add(Ins(MovC, Dst(scratch, 3), Scalar(Temp, rawEyeRegister, rawEyeLane),
                        Vector(Cb, slot, 0x1d, targetRow), Vector(Cb, slot, 0x08, targetRow)));
                    continue;
                }
                if (at == subtract)
                    instruction = Ins(Mov, eyeOutput.Words, Scalar(Temp, scratch, 0));
                if (centers.TryGetValue(at, out var coordinate))
                {
                    instructions.Add(Ins(Add, Dst(scratch + 1, 2), coordinate, Scalar(Temp, scratch, 1)));
                    instructions.Add(Ins(Add, Dst(scratch + 1, 2), Scalar(Temp, scratch + 1, 1), Literal(0xbf000000)));
                }
                if (verticalTerms.Contains(at))
                {
                    var operands = instruction.Operands.Select(operand => operand.Words).ToArray();
                    operands[1] = Scalar(Temp, scratch + 1, 1);
                    instruction = ReplaceOperands(instruction, operands);
                }
                if (at == temps)
                {
                    var words = (uint[])instruction.Words.Clone();
                    words[1] = (uint)scratch + 2;
                    instruction = DxbcOriginalPipelineFormat.DecodeInstruction(words, stage);
                }
                if (at == bank)
                {
                    var count = instruction.Operands[0].Indices[1];
                    var words = (uint[])instruction.Words.Clone();
                    Require(count.Immediate <= targetRow, "The expanded geometry fog bank overlaps its old extent");
                    words[count.WordOffset] = (uint)targetRow + 1;
                    instruction = DxbcOriginalPipelineFormat.DecodeInstruction(words, stage);
                }
                instructions.Add(instruction);
            }
            var result = SerializeContainer(pipeline.Sections.Select(section => section.Tag == "SHEX"
                ? new Section(section.Tag, DxbcOriginalPipelineFormat.EncodeGeometry(pipeline.Shader.Version, instructions)) : section).ToArray());
            DxbcOriginalPipelineFormat.Parse(result, stage);
            semantic = uv.Name;
            semanticIndex = checked((int)uv.SemanticIndex);
            return result;

            void CheckOutput(int mad, int lane, int emit)
            {
                var produced = code[mad].Operands[0];
                int temporary = Register(produced), component = Lane(produced);
                // Other packed float2 varyings may coexist. Follow the actual
                // coordinate to its output, then check that semantic in the PS.
                if (uv == null)
                {
                    for (int at = mad + 1; at < emit; at++)
                    {
                        var mov = code[at];
                        if (mov.Opcode != Mov || !Direct(mov.Operands[0], Output) ||
                            (mov.Operands[0].Components & 1 << lane) == 0 ||
                            !IsScalarOf(mov.Operands[1], temporary, component, lane)) continue;
                        foreach (var output in pipeline.Outputs)
                        {
                            if (output.Register != Register(mov.Operands[0]) || output.SystemValue != 0 ||
                                output.ComponentType != 3 || output.Mask != 12) continue;
                            Require(uv == null, "Ambiguous geometry bloom varying");
                            uv = output;
                        }
                    }
                    Require(uv != null, "No packed Float32 geometry bloom varying");
                }
                int writeIndex = OutputWrite((int)uv.Register, lane, mad, emit);
                var write = code[writeIndex];
                Require(write.Opcode == Mov && IsScalarOf(write.Operands[1], temporary, component, lane),
                    "Geometry bloom varying differs from the immediate coordinate pair");
                for (int at = mad + 1; at < writeIndex; at++)
                    Require(!Writes(code[at], Temp, temporary, component), "Geometry bloom coordinate was overwritten");
            }

            int OutputWrite(int register, int lane, int start, int stop)
            {
                int write = -1;
                for (int at = start + 1; at < stop; at++)
                    if (Writes(code[at], Output, register, lane)) One(ref write, at);
                Require(write >= 0, "Geometry bloom needs one varying write before each emission");
                return write;
            }

            static bool Writes(Instruction value, int kind, int register, int lane)
            {
                int count = DxbcStructuredControlFlow.DestinationCount(value.Opcode);
                for (int i = 0; i < count; ++i)
                {
                    var dst = value.Operands[i];
                    if (Direct(dst, kind) && Register(dst) == register && (dst.Components & 1 << lane) != 0)
                        return true;
                }
                return false;
            }

            static bool IsScalarOf(Operand value, int register, int lane, int writtenLane) =>
                Direct(value, Temp) && value.Modifier == 0 && Register(value) == register && SourceLane(value, writtenLane) == lane;

            static int Lane(Operand value)
            {
                Require(Direct(value, Temp) && value.Selection == 0 && value.Modifier == 0 &&
                    value.Components is 1 or 2 or 4 or 8, "Geometry bloom needs one physical scalar coordinate lane");
                return Array.IndexOf(new[] { 1, 2, 4, 8 }, value.Components);
            }

            static void One(ref int old, int at)
            {
                Require(old < 0, "Geometry bloom coordinate source is ambiguous");
                old = at;
            }
        }
    }
}
