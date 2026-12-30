using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Current-engine migration only. A sealed runtime owner must separately prove
    // Off/BlendProbes with no proxy override. This never supplies original native
    // volume words and never permits a live LPPV renderer.
    internal static class DxbcCurrentNonProxyVolume
    {
        internal sealed class Proof
        {
            internal readonly int EnableInstruction, EnableSourceOperand;
            internal readonly int[] ReachableInstructions;
            internal readonly DxbcOriginalPipelineFormat.Decoded Source;
            internal Proof(DxbcOriginalPipelineFormat.Decoded source, int instruction, int operand, IEnumerable<int> reachable)
            {
                Source = source;
                EnableInstruction = instruction; EnableSourceOperand = operand;
                ReachableInstructions = reachable.OrderBy(value => value).ToArray();
            }
        }

        // Extracted from the volume-only prefix of the existing
        // DxbcDisabledProxyVolumeReadProof. Its separate realtime-occlusion
        // selector proof must remain unchanged for the old Standard route.
        internal static Proof Read(byte[] bytes, OriginalSpiPipelineStagePlan plan, int volume, int texture)
        {
            Require(plan != null && plan.Stage == 0, "Current nonproxy volume requires one authenticated fragment plan");
            Require(plan.Buffers.Count(buffer => buffer.Register == volume && buffer.Rows == 7 && buffer.ElementStrideRows == 0) == 1
                && plan.Textures.Count(resource => resource.Register == texture && resource.Dimension == 5 && !resource.StereoArray) == 1,
                "Current nonproxy volume requires its exact seven-row buffer and original Texture3D plan");
            var decoded = DxbcOriginalPipelineFormat.Parse(bytes, 0);
            var code = decoded.Shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(decoded.Shader);
            bool Plain(Operand value) => value.Indices.All(index => index.Relative == null
                || index.Relative.Kind != Cb && index.Relative.Kind != Resource && Plain(index.Relative));
            Require(code.All(instruction => instruction.Opcode != 4 && instruction.Opcode != 5 && instruction.Opcode != 44
                && instruction.Operands.Take(DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)
                    ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode))
                    .All(value => value.Kind != Temp || value.Indices.Length == 1 && value.Indices[0].Relative == null)
                && instruction.Operands.All(value => Plain(value)
                    && (value.Kind != Resource && value.Kind != Sampler || value.Indices.Length == 1 && value.Indices[0].Relative == null)
                    && (value.Kind != Cb || value.Indices.Length == 2 && value.Indices[0].Relative == null
                        && (value.Indices[0].Immediate != volume || value.Indices[1].Relative == null)))),
                "Current nonproxy volume excludes calls, indirect owned bindings and embedded native addresses");
            bool At(Operand value, int row) => value.Kind == Cb && value.Modifier == 0 && value.Indices.Length == 2
                && value.Indices.All(index => index.Relative == null) && value.Indices[0].Immediate == volume && value.Indices[1].Immediate == row;
            bool Scalar(Operand value, int register, int lane) => value.Kind == Temp && value.Modifier == 0 && value.Selection == 2
                && value.Components == lane && value.Indices.Length == 1 && value.Indices[0].Relative == null && value.Indices[0].Immediate == register;
            var branches = new List<int>();
            for (int at = 0; at + 1 < code.Length; at++)
            {
                var eq = code[at]; var branch = code[at + 1];
                if (eq.Opcode != 24 || eq.Words[0] != 0x08000018u || eq.Operands.Length != 3
                    || branch.Opcode != 31 || (branch.Words[0] & 0x00ffffffu) != 0x0004001fu || branch.Operands.Length != 1) continue;
                var destination = eq.Operands[0]; var source = eq.Operands[1]; var literal = eq.Operands[2];
                if (destination.Kind != Temp || destination.Selection != 0 || destination.Modifier != 0
                    || destination.Indices.Length != 1 || destination.Indices[0].Relative != null
                    || destination.Components <= 0 || destination.Components > 8 || (destination.Components & (destination.Components - 1)) != 0
                    || !At(source, 0) || source.Selection != 2 || source.Components != 0
                    || literal.Kind != Immediate32 || literal.Modifier != 0 || literal.Literals.Length != 1 || literal.Literals[0] != 0x3f800000u
                    || !Scalar(branch.Operands[0], checked((int)destination.Indices[0].Immediate),
                        Enumerable.Range(0, 4).Single(lane => destination.Components == 1 << lane))) continue;
                branches.Add(at + 1);
            }
            Require(branches.Count == 1, "Current nonproxy volume requires one exact Params.x equality-to-one and adjacent IF_NZ");
            int branchAt = branches[0], condition = branchAt - 1;
            var equality = code[condition].Operands[0]; int register = checked((int)equality.Indices[0].Immediate);
            int laneIndex = Enumerable.Range(0, 4).Single(lane => equality.Components == 1 << lane);
            var ownership = new int[code.Length];
            var ownershipWork = new Stack<Tuple<int, bool>>(); ownershipWork.Push(Tuple.Create(0, false));
            while (ownershipWork.Count != 0)
            {
                var state = ownershipWork.Pop(); int at = state.Item1;
                if (at == code.Length) continue;
                int bit = state.Item2 ? 2 : 1; if ((ownership[at] & bit) != 0) continue;
                ownership[at] |= bit;
                bool exact = state.Item2; var instruction = code[at];
                if (at == condition) exact = true;
                else foreach (var destination in instruction.Operands.Take(DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)
                    ? 0 : DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)))
                    if (destination.Kind == Temp && destination.Indices[0].Immediate == register
                        && (destination.Selection != 0 || (destination.Components & equality.Components) != 0)) exact = false;
                foreach (int next in flow.Successors[at]) ownershipWork.Push(Tuple.Create(next, exact));
            }
            var disabled = new HashSet<int>(Enumerable.Range(0, code.Length).Where(at => ownership[at] == 2
                && code[at].Opcode == 31 && (code[at].Words[0] & 0x00ffffffu) == 0x0004001fu && code[at].Operands.Length == 1
                && Scalar(code[at].Operands[0], register, laneIndex)));
            Require(disabled.Contains(branchAt), "Current nonproxy guard lost its exact predicate definition");
            var forbidden = new HashSet<int>();
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at]; if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                {
                    var value = instruction.Operands[position];
                    if (value.Kind == Resource && value.Indices[0].Immediate == texture) forbidden.Add(at);
                    if (value.Kind != Cb || value.Indices[0].Immediate != volume) continue;
                    int row = checked((int)value.Indices[1].Immediate * 16);
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, plan.Textures);
                    if (!(at == condition && position == 1 && row == 0 && mask == 1)) forbidden.Add(at);
                }
            }
            var reachable = new HashSet<int>(); var pending = new Stack<int>(); pending.Push(0);
            while (pending.Count != 0)
            {
                int at = pending.Pop(); if (at == code.Length || !reachable.Add(at)) continue;
                if (disabled.Contains(at)) pending.Push(flow.Successors[at][1]);
                else foreach (int next in flow.Successors[at]) pending.Push(next);
            }
            Require(!forbidden.Any(reachable.Contains), "A volume field or Texture3D access remains reachable under the exact disabled state");
            return new Proof(decoded, condition, 1, reachable);
        }

        internal static byte[] Adapt(byte[] bytes, OriginalSpiPipelineStagePlan plan, int volume, int texture, out Proof proof)
        {
            proof = Read(bytes, plan, volume, texture);
            var source = proof.Source;
            var code = source.Shader.Instructions;
            var output = (Instruction[])code.Clone();
            var instruction = code[proof.EnableInstruction];
            var operands = instruction.Operands.Select(value => value.Words).ToArray();
            // Exact IEEE754 +0.0 is the state-derived Disabled value documented by
            // UnityShaderVariables. No other native volume word is supplied.
            operands[proof.EnableSourceOperand] = new uint[] { 0x00004001u, 0u };
            output[proof.EnableInstruction] = ReplaceOperands(instruction, operands);
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output.ToList())) : section).ToArray());
            var verified = DxbcOriginalPipelineFormat.BorrowForValidation(result, 0);
            Require(verified.Shader.Version == source.Shader.Version && verified.Shader.Instructions.Length == code.Length
                && verified.Sections.Length == source.Sections.Length, "Current nonproxy migration changed its program shape");
            for (int index = 0; index < code.Length; index++)
                if (index != proof.EnableInstruction)
                    Require(verified.Shader.Instructions[index].Words.SequenceEqual(code[index].Words),
                        "Current nonproxy migration changed an instruction outside its exact enable operand");
            Require(verified.Shader.Instructions[proof.EnableInstruction].Words.SequenceEqual(output[proof.EnableInstruction].Words),
                "Current nonproxy enable operand did not roundtrip exactly");
            for (int index = 0; index < source.Sections.Length; index++)
                Require(verified.Sections[index].Tag == source.Sections[index].Tag
                    && (source.Sections[index].Tag == "SHDR" || source.Sections[index].Tag == "SHEX"
                        || verified.Sections[index].Data.SequenceEqual(source.Sections[index].Data)),
                    "Current nonproxy migration changed another DXBC section");
            return result;
        }

        internal static bool RequireOnlyProvidedBufferReads(byte[] bytes, int stage, int buffer,
            IReadOnlyList<int> masks, IReadOnlyList<TextureSlot> textures)
            => RequireOnlyProvidedBufferReads(bytes, stage, buffer, masks, textures, out _);

        // Report the low rows used by the executable during the existing bounds walk.
        // All rows, including those beyond the bit set, remain subject to validation.
        internal static bool RequireOnlyProvidedBufferReads(byte[] bytes, int stage, int buffer,
            IReadOnlyList<int> masks, IReadOnlyList<TextureSlot> textures, out ulong lowRows)
        {
            var source = DxbcOriginalPipelineFormat.BorrowForValidation(bytes, stage);
            lowRows = 0;
            bool consumed = false;
            foreach (var instruction in source.Shader.Instructions)
            {
                if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                {
                    var value = instruction.Operands[position];
                    Require(value.Indices.All(index => index.Relative == null || !index.Relative.Walk().Any(nested => nested.Kind == Cb)),
                        "Current SH excludes embedded constant-buffer reads");
                    if (value.Kind != Cb) continue;
                    Require(value.Indices.Length == 2 && value.Indices[0].Relative == null,
                        "Current SH excludes an indirectly selected constant-buffer binding");
                    if (value.Indices[0].Immediate != buffer) continue;
                    Require(value.Indices[1].Relative == null && value.Indices[1].Immediate < masks.Count,
                        "Current SH excludes indirect or out-of-range coefficient rows");
                    int row = checked((int)value.Indices[1].Immediate);
                    int read = D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, textures);
                    Require(read != 0 && (read & ~masks[row]) == 0,
                        "A current SH program reads another lighting field, lane or padding word");
                    if (row < 64) lowRows |= 1UL << row;
                    consumed = true;
                }
            }
            return consumed;
        }
    }
}
