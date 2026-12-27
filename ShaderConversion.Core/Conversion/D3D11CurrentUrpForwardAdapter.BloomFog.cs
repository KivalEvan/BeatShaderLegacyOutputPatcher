using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        internal static byte[] RelocateBloomFog(byte[] program, OriginalSpiPipelineStagePlan plan,
            IReadOnlyDictionary<BufferScalarLocation, BufferScalarLocation> mapping, int targetSlot, int targetRows,
            bool replaceTargetBank)
        {
            var source = DxbcOriginalPipelineFormat.Parse(program, plan.Stage);
            var wordsByRow = mapping.GroupBy(pair => (pair.Key.Register, pair.Key.Row)).ToDictionary(
                group => group.Key, group => group.ToDictionary(pair => pair.Key.Component, pair => pair.Value));
            var sourceSlots = new HashSet<int>(wordsByRow.Keys.Select(key => key.Register));
            var seen = new HashSet<(int Slot, int Row, int Component)>();
            var output = new List<Instruction>(source.Shader.Instructions.Length);
            int declarations = 0;
            foreach (var instruction in source.Shader.Instructions)
            {
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == targetSlot)
                {
                    var count = instruction.Operands[0].Indices[1];
                    Require(count.Relative == null && (replaceTargetBank || count.Immediate <= targetRows),
                        "Current bloom lost its exact destination buffer declaration");
                    var words = (uint[])instruction.Words.Clone();
                    words[count.WordOffset] = (uint)targetRows;
                    output.Add(DecodeInstruction(words));
                    declarations++;
                    continue;
                }
                if (IsDeclaration(instruction.Opcode)) { output.Add(instruction); continue; }
                uint[][] operands = null;
                for (int index = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); index < instruction.Operands.Length; index++)
                {
                    var operand = instruction.Operands[index];
                    if (operand.Kind != Cb) continue;
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null, "Current bloom excludes indirect buffer selection");
                    int slot = (int)operand.Indices[0].Immediate;
                    if (slot != targetSlot && !sourceSlots.Contains(slot)) continue;
                    Require(operand.Indices[1].Relative == null, "Current bloom excludes relative reads of its source and destination buffers");
                    int row = (int)operand.Indices[1].Immediate;
                    wordsByRow.TryGetValue((slot, row), out var lanes);
                    if (slot == targetSlot && !replaceTargetBank)
                        Require(!mapping.Values.Any(value => value.Row == row), "Current bloom destination row has an existing shader read");
                    int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, index, plan.Textures);
                    int moved = 0;
                    if (lanes != null)
                        foreach (int lane in lanes.Keys) moved |= mask & (1 << lane);
                    if (moved == 0)
                    {
                        Require(slot != targetSlot || !replaceTargetBank, "Current bloom projection buffer has another shader read");
                        continue;
                    }
                    Require(moved == mask, "Current bloom cannot move a register operand that also reads authored lanes");
                    int destinationRow = -1;
                    foreach (var pair in lanes)
                    {
                        if ((mask & (1 << pair.Key)) == 0) continue;
                        var location = pair.Value;
                        Require(location.Register == targetSlot && location.Row < targetRows
                            && (destinationRow < 0 || destinationRow == location.Row), "Current bloom operand spans multiple destination rows");
                        destinationRow = location.Row;
                        seen.Add((slot, row, pair.Key));
                    }
                    int components = 0;
                    if (operand.Selection == 2) components = lanes[operand.Components].Component;
                    else
                        for (int lane = 0; lane < 4; lane++)
                            if (lanes.TryGetValue((operand.Components >> (2 * lane)) & 3, out var value))
                                components |= value.Component << (2 * lane);
                    var replacement = (uint[])operand.Words.Clone();
                    replacement[0] = (replacement[0] & ~0xff0u) | (uint)components << 4;
                    replacement[operand.Indices[0].WordOffset - operand.Start] = (uint)targetSlot;
                    replacement[operand.Indices[1].WordOffset - operand.Start] = (uint)destinationRow;
                    if (operands == null) operands = instruction.Operands.Select(value => value.Words).ToArray();
                    operands[index] = replacement;
                }
                output.Add(operands == null ? instruction : ReplaceOperands(instruction, operands));
            }
            Require(declarations == 1 && seen.Count == mapping.Count, "Current bloom needs one destination declaration and a read of every relocated field");
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray());
            DxbcOriginalPipelineFormat.Parse(result, plan.Stage);
            return result;
        }
    }
}
