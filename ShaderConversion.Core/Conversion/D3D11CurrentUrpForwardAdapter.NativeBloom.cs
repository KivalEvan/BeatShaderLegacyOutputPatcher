using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // The caller proves the exact source UV pair and its exclusive fragment sample, and
        // reserves an entire Float4 row in the scalar offset's existing constant bank.
        internal static byte[] UseNativeBloomOffsets(byte[] program, BufferScalarLocation ratioX,
            BufferScalarLocation ratioY, BufferScalarLocation offset, BufferScalarLocation projectionSign, int targetRow)
        {
            if (ratioX == null || ratioY == null || offset == null || projectionSign == null)
                throw new ArgumentNullException();
            int slot = offset.Register;
            Require(targetRow >= 0 && targetRow < 4096 && !new[] { ratioX, ratioY, offset, projectionSign }
                .Any(field => field.Register == slot && field.Row == targetRow), "Native bloom destination row overlaps a source field");
            var source = DxbcOriginalPipelineFormat.Parse(program, 1);
            var code = source.Shader.Instructions;
            var instances = source.Inputs.Where(input => input.SystemValue == InstanceId).ToArray();
            Require(instances.Length == 1 && instances[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                && instances[0].Register < 32 && instances[0].SemanticIndex == 0 && instances[0].ComponentType == 1
                && instances[0].Mask == 1, "Native bloom needs the physical scalar instance input");
            int instance = (int)instances[0].Register;
            Require(code.Count(i => i.Opcode == DclInputSgv && IsRegister(i.Operands[0], Input, (uint)instance)
                && i.Operands[0].Components == 1 && i.Suffix.SequenceEqual(new[] { InstanceId })) == 1,
                "Native bloom physical instance declaration differs");

            int bank = -1, temporaries = -1, horizontal = -1, vertical = -1, dot = -1, subtract = -1;
            bool hasProjectionSign = false;
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (instruction.Opcode == DclTemps)
                    Mark(ref temporaries, at);
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == slot)
                    Mark(ref bank, at);
                if (IsDeclaration(instruction.Opcode)) continue;
                for (int index = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    index < instruction.Operands.Length; index++)
                {
                    var operand = instruction.Operands[index];
                    if (operand.Kind != Cb) continue;
                    if (operand.Indices[0].Immediate == slot)
                        Require(operand.Indices[0].Relative == null && operand.Indices[1].Relative == null
                            && operand.Indices[1].Immediate != targetRow, "Native bloom destination bank is indirectly addressed or the row is read");
                    if (!At(operand, ratioX.Register, ratioX.Row) && !At(operand, ratioY.Register, ratioY.Row)
                        && !At(operand, offset.Register, offset.Row) && !At(operand, projectionSign.Register, projectionSign.Row))
                        continue;
                    int mask = D3D11ProgramRetargeter.ReadMask(instruction, index, null);
                    bool Reads(BufferScalarLocation field)
                        => (mask & 1 << field.Component) != 0 && At(operand, field.Register, field.Row);
                    if (Reads(ratioX))
                    {
                        Require(instruction.Opcode == Mad && index == 2 && operand.Modifier == 0,
                            "Unexpected native bloom horizontal ratio use");
                        Mark(ref horizontal, at);
                    }
                    if (Reads(ratioY))
                    {
                        Require(instruction.Opcode == Mad && index == 2 && operand.Modifier == 0,
                            "Unexpected native bloom vertical ratio use");
                        Mark(ref vertical, at);
                    }
                    if (Reads(offset))
                    {
                        Require(mask == 1 << offset.Component, "Native bloom offset shares a source operand with other fields");
                        if (instruction.Opcode == 15 && index == 1 && operand.Modifier == 0) Mark(ref dot, at);
                        else
                        {
                            Require(instruction.Opcode == Add && index == 2 && operand.Modifier == 1,
                                "Unexpected native bloom legacy offset use");
                            Mark(ref subtract, at);
                        }
                    }
                    hasProjectionSign |= Reads(projectionSign);
                }
            }
            Require(bank >= 0 && temporaries >= 0 && horizontal >= 0 && vertical >= 0 && dot >= 0
                && subtract == dot + 1 && hasProjectionSign, "Native bloom needs complete proved UV instructions");
            var x = code[horizontal].Operands[0];
            var y = code[vertical].Operands[0];
            Require(Direct(x, Output) && Direct(y, Output) && (x.Components == 1 || x.Components == 2 || x.Components == 4)
                && y.Components == x.Components << 1
                && Register(x) == Register(y), "Native bloom requires a separately written x/y varying");
            var eyeDestination = code[dot].Operands[0];
            var subtraction = code[subtract];
            Require(Direct(eyeDestination, Temp) && eyeDestination.Selection == 0 && eyeDestination.Modifier == 0
                && (eyeDestination.Components == 1 || eyeDestination.Components == 2
                    || eyeDestination.Components == 4 || eyeDestination.Components == 8)
                && eyeDestination.Words.SequenceEqual(subtraction.Operands[0].Words),
                "Native bloom needs an adjacent scalar offset calculation and overwrite");
            int eyeLane = Array.IndexOf(new[] { 1, 2, 4, 8 }, eyeDestination.Components);
            var first = subtraction.Operands[1];
            Require(Direct(first, Temp) && first.Modifier == 0 && Register(first) == Register(eyeDestination)
                && SourceLane(first, eyeLane) == eyeLane, "Native bloom offset overwrite does not consume its scalar dot");

            int verticalLane = y.Components == 2 ? 1 : y.Components == 4 ? 2 : 3;
            int center = FindNativeBloomCenter(code, vertical, verticalLane, out var screen);
            var temps = code[temporaries];
            int scratch = (int)temps.Suffix[0];
            RequireLimit(scratch < 4096, "Native bloom needs one private vertex temporary");
            int firstEdit = Math.Min(dot, center);
            var rewritten = new List<Instruction>(code.Length + 3);
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (at == firstEdit)
                {
                    rewritten.Add(Ins(And, Dst(scratch, 4), Scalar(Input, instance, 0), Literal(1)));
                    // The stock Float4 stores left/right X followed by left/right Y.
                    rewritten.Add(Ins(MovC, Dst(scratch, 3), Scalar(Temp, scratch, 2),
                        Vector(Cb, slot, 0x1d, targetRow), Vector(Cb, slot, 0x08, targetRow)));
                }
                if (at == center)
                {
                    // The original centered coordinate may have other readers. Preserve it
                    // and send the independently adjusted value only to the proved UV MAD.
                    rewritten.Add(Ins(Add, Dst(scratch, 2), screen, Scalar(Temp, scratch, 1)));
                    rewritten.Add(Ins(Add, Dst(scratch, 2), Scalar(Temp, scratch, 1), Literal(0xbf000000)));
                }
                if (at == dot) continue;
                if (at == subtract)
                    instruction = Ins(Mov, eyeDestination.Words, Scalar(Temp, scratch, 0));
                else if (at == vertical)
                {
                    var operands = instruction.Operands.Select(operand => operand.Words).ToArray();
                    operands[1] = Scalar(Temp, scratch, 1);
                    instruction = ReplaceOperands(instruction, operands);
                }
                else if (at == temporaries)
                {
                    var words = (uint[])instruction.Words.Clone();
                    words[1] = (uint)(scratch + 1);
                    instruction = DecodeInstruction(words);
                }
                else if (at == bank)
                {
                    var count = instruction.Operands[0].Indices[1];
                    Require(count.Relative == null, "Native bloom source bank has a relative extent");
                    if (count.Immediate <= targetRow)
                    {
                        var words = (uint[])instruction.Words.Clone();
                        words[count.WordOffset] = (uint)(targetRow + 1);
                        instruction = DecodeInstruction(words);
                    }
                }
                rewritten.Add(instruction);
            }
            var body = EncodeShader(source.Shader.Version, rewritten);
            var output = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, body) : section).ToArray());
            DxbcOriginalPipelineFormat.Parse(output, 1);
            return output;

            void Mark(ref int location, int at)
            {
                Require(location < 0, "Native bloom coordinate register use is ambiguous");
                location = at;
            }
        }

        private static int FindNativeBloomCenter(Instruction[] code, int vertical, int destinationLane, out uint[] screen)
        {
            var value = code[vertical].Operands[1];
            Require(Direct(value, Temp) && value.Modifier == 0, "Native bloom vertical MAD requires a direct centered coordinate");
            int register = Register(value), lane = SourceLane(value, destinationLane);
            for (int at = vertical - 1; at >= 0; at--)
            {
                var instruction = code[at];
                if (IsDeclaration(instruction.Opcode)) break;
                if (instruction.Operands.Length == 0) continue;
                var destination = instruction.Operands[0];
                if (!IsRegister(destination, Temp, (uint)register) || (destination.Components & (1 << lane)) == 0) continue;
                Require(instruction.Opcode == Add && destination.Selection == 0 && destination.Modifier == 0
                    && Direct(instruction.Operands[1], Temp) && instruction.Operands[1].Modifier == 0
                    && instruction.Operands[2].Kind == Immediate32 && instruction.Operands[2].Modifier == 0
                    && IsNegativeHalf(instruction.Operands[2], lane),
                    "Native bloom vertical coordinate lacks its original separate centering add");
                var coordinate = instruction.Operands[1];
                screen = Scalar(Temp, Register(coordinate), SourceLane(coordinate, lane));
                return at;
            }
            throw new UnsupportedProgramException("Native bloom vertical coordinate has no local definition");
        }

        private static bool IsNegativeHalf(Operand operand, int lane)
        {
            // A packed centering ADD may also write an unrelated coordinate.
            if (operand.Literals.Length == 1) return operand.Literals[0] == 0xbf000000u;
            if (operand.Literals.Length != 4) return false;
            return operand.Literals[operand.Selection == 0 ? lane : SourceLane(operand, lane)] == 0xbf000000u;
        }

        private static int SourceLane(Operand operand, int activeLane)
        {
            Require(operand.Selection == 1 || operand.Selection == 2, "Native bloom source requires swizzle or select-one");
            return operand.Selection == 1 ? operand.Components >> (activeLane * 2) & 3 : operand.Components;
        }
    }
}
