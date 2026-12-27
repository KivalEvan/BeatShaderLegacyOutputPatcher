using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // D3D11_COMMONSHADER_CONSTANT_BUFFER_API_SLOT_COUNT. Parsing an existing
        // hardware slot does not make it an application-bindable destination.
        internal const int BindableConstantBufferCount = 14;

        internal static byte[] AdaptUnshadowedColorAndSh(byte[] program, int colorSlot, int colorRow,
            int lightingSlot, int targetRow, int lightingRows, VolumeBounds volumeBounds = null)
            => AdaptUnshadowedColor(program, 0, colorSlot, colorRow, lightingSlot, targetRow, lightingRows, false, false, volumeBounds);

        internal static byte[] AdaptUnshadowedVertexColorAndSh(byte[] program, int colorSlot, int colorRow,
            int lightingSlot, int targetRow, int lightingRows)
            => AdaptUnshadowedColor(program, 1, colorSlot, colorRow, lightingSlot, targetRow, lightingRows, false);

        internal static byte[] AdaptUnshadowedColorOnly(byte[] program, int slot, int sourceRow, int targetRow, int targetRows)
            => AdaptUnshadowedColor(program, 0, slot, sourceRow, slot, targetRow, targetRows, true);

        internal static byte[] AdaptUnshadowedColorSplit(byte[] program, int colorSlot, int colorRow,
            int lightingSlot, int targetRow, int lightingRows, VolumeBounds volumeBounds = null)
            => AdaptUnshadowedColor(program, 0, colorSlot, colorRow, lightingSlot, targetRow, lightingRows, false, true, volumeBounds);

        private static byte[] AdaptUnshadowedColor(byte[] program, int stage, int colorSlot, int colorRow,
            int lightingSlot, int targetRow, int lightingRows, bool reuseSlot, bool addSlot = false, VolumeBounds volumeBounds = null)
        {
            Require((reuseSlot || colorSlot != lightingSlot) && lightingSlot >= 0 && (!addSlot || lightingSlot < BindableConstantBufferCount)
                && targetRow >= 0 && targetRow < lightingRows,
                "Current forward color requires an in-bounds lighting row");
            var source = DxbcOriginalPipelineFormat.Parse(program, stage);
            var code = source.Shader.Instructions;
            var output = new List<Instruction>(code.Length + (addSlot ? 1 : 0));
            var permitted = volumeBounds?.Verify(source.Shader, colorSlot, colorRow);
            int declarationSlot = addSlot ? colorSlot : lightingSlot;
            int colorReads = 0, declarations = 0;
            foreach (var instruction in code)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0];
                    Require(operand.Kind == Cb && operand.Indices.Length == 2
                        && operand.Indices.All(value => value.Relative == null),
                        "Current forward color needs exact constant-buffer declarations");
                    int slot = checked((int)operand.Indices[0].Immediate);
                    Require(!addSlot || slot != lightingSlot, "Current forward color slot is already declared");
                    if (slot == declarationSlot)
                    {
                        var rowCount = operand.Indices[1];
                        Require(reuseSlot || addSlot || rowCount.Immediate <= lightingRows,
                            "Current forward color lost its exact lighting declaration");
                        var words = (uint[])instruction.Words.Clone();
                        if (addSlot)
                        {
                            output.Add(instruction);
                            words[0] &= ~0x800u; // The new bank is read with immediate indexing only.
                            words[operand.Indices[0].WordOffset] = (uint)lightingSlot;
                        }
                        words[rowCount.WordOffset] = (uint)(reuseSlot || addSlot
                            ? targetRow + 1 : Math.Max((int)rowCount.Immediate, targetRow + 1));
                        output.Add(DecodeInstruction(words));
                        declarations++;
                        continue;
                    }
                }
                if (IsDeclaration(instruction.Opcode))
                {
                    output.Add(instruction);
                    continue;
                }
                foreach (var operand in instruction.Operands.SelectMany(value => value.Walk()).Where(value => value.Kind == Cb))
                {
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null,
                        "Current forward color cannot relocate indirectly bound constant buffers");
                    Require(!addSlot || operand.Indices[0].Immediate != lightingSlot,
                        "Current forward color slot already has a consumer");
                    if (!reuseSlot && permitted != null && permitted.Contains(operand)) continue;
                    if (operand.Indices[0].Immediate == colorSlot || operand.Indices[0].Immediate == lightingSlot)
                        Require(operand.Indices[1].Relative == null
                            && (reuseSlot ? At(operand, colorSlot, colorRow) : !At(operand, lightingSlot, targetRow)),
                            reuseSlot ? "Current forward color has another consumer of its source bank"
                                : "Current forward color has an existing consumer of its private lighting row");
                }
                uint[][] operands = null;
                for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    if (!At(operand, colorSlot, colorRow)) continue;
                    if (operands == null) operands = instruction.Operands.Select(value => value.Words).ToArray();
                    var words = (uint[])operand.Words.Clone();
                    words[operand.Indices[0].WordOffset - operand.Start] = (uint)lightingSlot;
                    words[operand.Indices[1].WordOffset - operand.Start] = (uint)targetRow;
                    operands[position] = words;
                    colorReads++;
                }
                output.Add(operands == null ? instruction : ReplaceOperands(instruction, operands));
            }
            Require(colorReads != 0 && declarations == 1, "Current forward color needs an executable color read and one lighting declaration");
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray());
            DxbcOriginalPipelineFormat.BorrowForValidation(result, stage);
            return result;
        }

        // Separate engine migration of a replayed structural SPS->SPI result. This is
        // not an OriginalSpiSource witness. The metadata owner authenticates Standard's
        // whole source layout and the runtime owns realtime, unshadowed, no-LPPV inputs.
        internal static byte[] AdaptStructuralUnshadowed(byte[] program, OriginalSpiPipelineStagePlan plan, Addresses a,
            int? instanceSh = null, bool hasDirection = true, VolumeBounds volumeBounds = null)
        {
            Require(plan != null && plan.Stage == 0 && a.ColorBuffer != a.LightBuffer
                && a.SelectorBuffer == a.LightBuffer && a.SelectorRow != a.LightRow,
                "Structural forward requires distinct exact material/light storage and the owned unused-selector destination");
            var source = DxbcOriginalPipelineFormat.Parse(program, 0);
            var code = source.Shader.Instructions;
            var enables = DxbcDisabledProxyVolumeReadProof.VerifyRealtime(source, plan, a.Volume, a.SelectorBuffer,
                checked(a.SelectorRow * 16), a.VolumeTexture, instanceSh, out int instanceAttenuation);
            var permitted = volumeBounds?.Verify(source.Shader, a.ColorBuffer, a.ColorRow);
            Require(code.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands).SelectMany(o => o.Walk())
                .Where(o => o.Kind == Cb && (o.Indices[0].Relative != null
                    || o.Indices[0].Immediate == a.ColorBuffer || o.Indices[0].Immediate == a.LightBuffer))
                .All(o => o.Indices.Length == 2 && (o.Indices.All(index => index.Relative == null) || permitted != null && permitted.Contains(o))),
                "Structural current main-light fields have an indirect additional consumer");
            var selectors = Enumerable.Range(0, code.Length).Where(at => !IsDeclaration(code[at].Opcode)
                && code[at].Operands.Any(o => At(o, a.SelectorBuffer, a.SelectorRow))).ToArray();
            Require(selectors.Length == 1, "Structural current unoccluded expression has another selector consumer");
            var output = new List<Instruction>(); int colorReads = 0, directionReads = 0;
            for (int at = 0; at < code.Length; at++)
            {
                var instruction = code[at];
                if (at == instanceAttenuation)
                {
                    // URP has no baked attenuation for these realtime, nonproxy draws.
                    // Change only the proved selector result. Keep every other SH read.
                    output.Add(Ins(Mov, instruction.Operands[0].Words, Literal(0x3f800000)));
                    continue;
                }
                var operands = instruction.Operands.Select(o => o.Words).ToArray();
                if (!IsDeclaration(instruction.Opcode))
                for (int position = DxbcStructuredControlFlow.DestinationCount(instruction.Opcode); position < operands.Length; position++)
                {
                    var operand = instruction.Operands[position];
                    if (position == 1 && enables.Contains(at)) operands[position] = Literal(0);
                    else if (at == selectors[0] && At(operand, a.SelectorBuffer, a.SelectorRow))
                        operands[position] = Literal(0x3f800000, 0, 0, 0);
                    else if (At(operand, a.ColorBuffer, a.ColorRow))
                    {
                        var words = (uint[])operand.Words.Clone();
                        words[operand.Indices[0].WordOffset - operand.Start] = (uint)a.LightBuffer;
                        words[operand.Indices[1].WordOffset - operand.Start] = (uint)a.SelectorRow;
                        operands[position] = words; colorReads++;
                    }
                    else if (At(operand, a.LightBuffer, a.LightRow)) directionReads++;
                }
                output.Add(operands.SelectMany(o => o).SequenceEqual(instruction.Operands.SelectMany(o => o.Words))
                    ? instruction : ReplaceOperands(instruction, operands));
            }
            Require(colorReads > 0 && (directionReads > 0) == hasDirection,
                "Structural current forward lacks exact direct main-light color/direction consumers");
            var result = SerializeContainer(source.Sections.Select(section => section.Tag == "SHDR" || section.Tag == "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, output)) : section).ToArray());
            DxbcOriginalPipelineFormat.BorrowForValidation(result, 0);
            return result;
        }

        internal static void RequireStructuralUnusedBuffer(byte[] program, int stage, int slot)
        {
            var source = DxbcOriginalPipelineFormat.Parse(program, stage);
            Require(source.Shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                .SelectMany(o => o.Walk()).All(o => o.Kind != Cb || o.Indices.Length == 2
                    && o.Indices[0].Relative == null && o.Indices[0].Immediate != slot),
                "Structural forward retained eye-index declaration has an executable native read");
        }
    }
}
