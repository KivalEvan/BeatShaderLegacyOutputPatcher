using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // The caller qualifies the original light list as exactly one directional for
        // every affected draw. Keep the iteration's executable, rebinding just its
        // two consumed vector reads and replacing the proved one-trip induction.
        internal static byte[] SpecializeSingleDirectionalBillboard(byte[] bytes, int countSlot, int countRow,
            int lightSlot, int directionRow, int colorRow, int nativeColorRow, int viewSlot, int viewRow)
        {
            const int Loop = 48, EndLoop = 22, SignedGe = 33, Rgb = 7, Xyzx = 0x24;
            var source = DxbcOriginalPipelineFormat.Parse(bytes, 1);
            var shader = source.Shader;
            Require(shader.Version == 0x10040, "Vertex billboard needs an SM4 vertex executable");
            var code = shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(shader);
            int loop = Array.FindIndex(code, i => i.Opcode == Loop);
            Require(loop > 0 && code.Count(i => i.Opcode == Loop) == 1, "Vertex billboard needs one nonnested light loop");
            int end = flow.Ends[loop];
            int first = loop + 3, increment = end - 1;
            Require(first < increment && end + 1 < code.Length && code[end].Opcode == EndLoop,
                "Vertex billboard light loop has no contiguous body and suffix");
            var initialize = code[loop - 1]; var compare = code[loop + 1]; var guard = code[loop + 2];
            Require(initialize.Opcode == Mov && compare.Opcode == SignedGe && guard.Opcode == 3 &&
                At(compare.Operands[2], countSlot, countRow) && ScalarX(compare.Operands[2]) && compare.Operands[2].Modifier == 0 &&
                initialize.Operands[1].Kind == Immediate32 && initialize.Operands[1].Literals.SequenceEqual(new uint[] { 0 }),
                "Vertex billboard needs a zero-based signed selected-light count");
            var counter = compare.Operands[1]; var predicate = guard.Operands[0];
            var tempDeclarations = code.Where(i => i.Opcode == DclTemps).ToArray();
            Require(tempDeclarations.Length == 1, "Vertex billboard has ambiguous temporary declarations");
            int fresh = checked((int)tempDeclarations[0].Suffix[0]);
            Require(fresh > 0 && fresh < 4096, "Vertex billboard has no free temporary for the view direction");
            var count = new SignedScalarInputRange(countSlot, countRow, 0, 1, 1);
            var ranges = new Dictionary<ulong, SignedScalarInputRange> { [((ulong)countSlot * 4096 + (uint)countRow) * 4] = count };
            var declarations = code.Where(i => i.Opcode == DclCb && Register(i.Operands[0]) == lightSlot).ToArray();
            Require(declarations.Length == 1 && (declarations[0].Words[0] & 0x800) != 0,
                "Vertex billboard has no unique dynamic source light bank");
            uint rows = declarations[0].Operands[0].Indices[1].Immediate;
            Require(rows <= 4096 && directionRow >= 0 && colorRow >= 0 && directionRow < rows && colorRow < rows &&
                directionRow != colorRow, "Vertex billboard source light rows exceed the declared bank");
            var masks = new int[rows]; masks[directionRow] = masks[colorRow] = Rgb;
            var reads = new Dictionary<int, (Instruction Instruction, int Position)>();
            Operand eyeIndex = null;
            var usedViewRows = new HashSet<uint>();
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (at != loop + 2 && at != end)
                    Require(at == code.Length - 1 ? instruction.Opcode == Ret : flow.Successors[at].SequenceEqual(new[] { at + 1 }),
                        "Additional control flow can enter, leave or bypass the vertex billboard light loop");
                if (IsDeclaration(instruction.Opcode)) continue;
                for (int pos = 0; pos < instruction.Operands.Length; pos++)
                foreach (var operand in instruction.Operands[pos].Walk())
                {
                    if (operand.Kind == Temp)
                        Require(Direct(operand, Temp) && Register(operand) < fresh, "Vertex billboard temporary is not a declared direct lane");
                    else Require(operand.Kind != IndexableTemp, "Vertex billboard excludes indexable temporaries");
                    if (operand.Kind != Cb) continue;
                    Require(operand.Indices[0].Relative == null, "Vertex billboard has a dynamic constant-buffer register");
                    int slot = Register(operand);
                    var address = operand.Indices[1];
                    if (slot == countSlot)
                    {
                        Require(address.Relative == null && (address.Immediate != countRow || instruction == compare ||
                            (ReadMask(instruction, pos) & 1) == 0), "Vertex billboard consumes the selected count outside its guard");
                    }
                    if (slot == viewSlot && at < loop - 1 && address.Immediate >= viewRow && address.Immediate < viewRow + 3)
                    {
                        var eye = address.Relative;
                        Require(eye != null && ScalarTemp(eye) && (eyeIndex == null || SameScalar(eye, eyeIndex)),
                            "Vertex billboard inverse-view basis does not share one scalar eye address");
                        eyeIndex = eye; usedViewRows.Add(address.Immediate);
                    }
                    if (slot != lightSlot) continue;
                    int row = checked((int)address.Immediate);
                    Require(at >= first && at < increment && operand == instruction.Operands[pos] && pos >= 1 &&
                        (instruction.Words[0] & 0x80000000u) == 0 &&
                        (row == directionRow ? instruction.Opcode == Dp3 : row == colorRow && instruction.Opcode == Mul) &&
                        operand.Modifier == 0 && operand.Selection == 1 && (operand.Components & 0x3f) == Xyzx &&
                        ReadMask(instruction, pos) == Rgb && address.Relative != null && SameScalar(address.Relative, counter) &&
                        !reads.ContainsKey(row), "Vertex billboard needs exactly one selected direction and one selected RGB read");
                    var proof = DxbcRelativeBufferProof.RequireReadable(shader, flow, instruction, operand, rows, masks, Rgb, ranges);
                    Require(proof == count, "Vertex billboard array index did not consume its one-light range proof");
                    reads.Add(row, (instruction, pos));
                }
                if (at >= first && at < increment)
                    Require(!IsDeclaration(instruction.Opcode) && DxbcStructuredControlFlow.DestinationCount(instruction.Opcode) == 1 &&
                        instruction.Opcode != 4 && instruction.Opcode != 5 && instruction.Opcode != 44,
                        "Vertex billboard light iteration must preserve ordinary straight-line math");
            }
            Require(reads.Count == 2 && usedViewRows.Count == 3 && eyeIndex != null,
                "Vertex billboard lacks its two light reads or original inverse-view basis");
            var output = new List<Instruction>(code.Length);
            for (int at = 0; at < loop - 1; at++)
            {
                var instruction = code[at];
                if (instruction == declarations[0])
                {
                    var words = (uint[])instruction.Words.Clone();
                    words[0] &= ~0x800u; words[instruction.Operands[0].Indices[1].WordOffset] = checked((uint)(nativeColorRow + 1));
                    output.Add(DecodeInstruction(words));
                }
                else if (instruction == tempDeclarations[0]) output.Add(NewInstruction(DclTemps, Array.Empty<uint[]>(), new[] { (uint)fresh + 1 }));
                else output.Add(instruction);
            }
            int generatedStart = output.Count;
            for (int lane = 0; lane < 3; lane++)
                output.Add(Ins(Dp3, Dst(fresh, 1 << lane), Vector(Cb, lightSlot, Xyzx, 0),
                    RelativeCb(viewSlot, viewRow + lane, Xyzx, eyeIndex.Words, vector: true)));
            var direction = reads[directionRow]; var color = reads[colorRow];
            for (int at = first; at < increment; at++)
            {
                var instruction = code[at];
                if (instruction == direction.Instruction) output.Add(Replace(instruction, direction.Position, Vector(Temp, fresh, Xyzx)));
                else if (instruction == color.Instruction) output.Add(Replace(instruction, color.Position, Vector(Cb, lightSlot, Xyzx, nativeColorRow)));
                else output.Add(instruction);
            }
            int generatedSuffix = output.Count;
            output.AddRange(code.Skip(end + 1));
            var derivative = new Shader { Version = shader.Version, Instructions = output.ToArray() };
            var derivativeFlow = DxbcStructuredControlFlow.Create(derivative);
            // Removed initialize/compare writes cannot reach retained iteration reads.
            // At exit the source counter is one and its final compare is true, so
            // check suffix liveness again even if the iteration overwrites either lane.
            foreach (var lane in new[] { counter, predicate })
            {
                DeadUntilWritten(derivative.Instructions, derivativeFlow, generatedStart, Register(lane), 1 << lane.Components, Array.Empty<TextureSlot>());
                DeadUntilWritten(derivative.Instructions, derivativeFlow, generatedSuffix, Register(lane), 1 << lane.Components, Array.Empty<TextureSlot>());
            }
            return SerializeContainer(source.Sections.Select(s => s.Tag == "SHDR" || s.Tag == "SHEX"
                ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());

            static int ReadMask(Instruction instruction, int position) =>
                D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, Array.Empty<TextureSlot>());
            static bool ScalarTemp(Operand value) => Direct(value, Temp) && value.Selection == 2 && value.Modifier == 0;
            static bool SameScalar(Operand a, Operand b) => ScalarTemp(a) && ScalarTemp(b) && Register(a) == Register(b) && a.Components == b.Components;
            static Instruction Replace(Instruction instruction, int position, uint[] words) => Ins((int)(instruction.Words[0] & 0x00ffffffu),
                instruction.Operands.Select((operand, index) => index == position ? words : operand.Words).ToArray());
        }
    }
}
