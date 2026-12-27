using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Conditional CPU proof only. The owning runtime must keep the exact native scalar at positive zero.
    internal static class DxbcPositiveZeroReadProof
    {
        internal sealed class Field
        {
            internal readonly int Register, Offset, Components;
            internal Field(int register, int offset, int components)
            { Register = register; Offset = offset; Components = components; }
        }
        internal sealed class Guard
        {
            internal readonly int Register, Offset, InstructionOffset;
            internal Guard(Instruction instruction)
            {
                var value = instruction.Operands[0]; Register = checked((int)value.Indices[0].Immediate);
                Offset = checked((int)value.Indices[1].Immediate * 16 + value.Components * 4);
                InstructionOffset = instruction.Offset;
            }
        }
        internal static Guard Read(byte[] bytes, OriginalSpiPipelineStagePlan plan,
            IReadOnlyList<Field> fields, IReadOnlyList<int> resources, IReadOnlyList<Field> allowedGuards)
        {
            var decoded = DxbcOriginalPipelineFormat.Parse(bytes, plan.Stage);
            var code = decoded.Shader.Instructions; var flow = DxbcStructuredControlFlow.Create(decoded.Shader);
            Require(code.All(i => i.Opcode != 4 && i.Opcode != 5 && i.Opcode != 44), "Conditional native reads exclude calls and labels");
            bool PlainRelative(Operand value) => value.Indices.All(index => index.Relative == null
                || index.Relative.Kind != Cb && index.Relative.Kind != Resource && PlainRelative(index.Relative));
            Require(code.All(instruction => instruction.Operands.All(value => PlainRelative(value)
                && (value.Kind != Resource && value.Kind != Sampler || value.Indices.Length == 1 && value.Indices[0].Relative == null)
                && (value.Kind != Cb || value.Indices.Length == 2 && value.Indices[0].Relative == null))),
                "Conditional native reads require direct resource/native-group slots and exclude embedded native address operands");
            var reads = new HashSet<int>();
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at]; if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    if (operand.Kind == Resource && operand.Indices.Length == 1
                        && resources.Contains(checked((int)operand.Indices[0].Immediate))) reads.Add(at);
                    if (operand.Kind != Cb || operand.Indices.Length != 2) continue;
                    int register = checked((int)operand.Indices[0].Immediate);
                    if (!fields.Any(field => field.Register == register)) continue;
                    if (operand.Indices.Any(index => index.Relative != null)) { reads.Add(at); continue; }
                    int row = checked((int)operand.Indices[1].Immediate * 16);
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, plan.Textures);
                    if (fields.Any(field => field.Register == register && Enumerable.Range(0, 4).Any(lane =>
                        (mask & 1 << lane) != 0 && row + lane * 4 >= field.Offset && row + lane * 4 < field.Offset + field.Components * 4))) reads.Add(at);
                }
            }
            if (reads.Count == 0) return null;
            // One direct native IF_NZ must cut every path to every relevant read. Unknown switches/loops
            // retain all conservative successors; no sampled property value participates in this proof.
            foreach (int candidate in Enumerable.Range(0, code.Length).Reverse())
            {
                var branch = code[candidate];
                if (branch.Opcode != 31 || branch.Words[0] != 0x0404001fu || branch.Operands.Length != 1) continue;
                var value = branch.Operands[0];
                if (value.Kind != Cb || value.Selection != 2 || value.Components < 0 || value.Components > 3
                    || value.Modifier != 0 || value.Indices.Length != 2 || value.Indices.Any(index => index.Relative != null)) continue;
                var guard = new Guard(branch);
                if (!allowedGuards.Any(field => field.Register == guard.Register && field.Offset == guard.Offset && field.Components == 1)) continue;
                var visited = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(0);
                while (pending.Count != 0)
                {
                    int at = pending.Pop(); if (at == code.Length || !visited.Add(at)) continue;
                    var successors = flow.Successors[at];
                    if (at == candidate) pending.Push(successors[1]);
                    else foreach (int successor in successors) pending.Push(successor);
                }
                if (!reads.Any(visited.Contains)) return guard;
            }
            throw new UnsupportedProgramException(
                "Native reflection/resource reads are not all unreachable under one exact direct positive-zero Material guard");
        }

        internal static bool ReadsOnlyW(byte[] bytes, OriginalSpiPipelineStagePlan plan, int register, int offset)
        {
            var decoded = DxbcOriginalPipelineFormat.Parse(bytes, plan.Stage);
            foreach (var instruction in decoded.Shader.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)))
            for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
            {
                var value = instruction.Operands[position];
                if (value.Indices.Any(index => index.Relative != null && index.Relative.Kind == Cb)) return false;
                if (value.Kind != Cb || value.Indices.Length != 2 || value.Indices[0].Immediate != register) continue;
                if (value.Indices.Any(index => index.Relative != null)) return false;
                if (value.Indices[1].Immediate * 16 == offset
                    && (D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, plan.Textures) & 7) != 0) return false;
            }
            return true;
        }
    }
}
