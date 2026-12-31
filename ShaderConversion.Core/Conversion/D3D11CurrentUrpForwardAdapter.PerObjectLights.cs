using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    internal static partial class D3D11CurrentUrpForwardAdapter
    {
        // Applied only after matching the authored four-light stage, its direct
        // bank reads and its vertex link. No fallback to arbitrary indirect reads.
        internal static byte[] GatherPerObjectLights(byte[] program, int lighting, int draw, bool fresh, bool vertex = false)
        {
            const int scratch = 10, firstLightRow = 24, allLightRows = 255;
            const int lessThan = 49, dynamicIndexing = 1 << 11, xyzw = 0xe4;
            const uint inactive = 15;
            Require(lighting != draw && (uint)lighting < BindableConstantBufferCount &&
                (uint)draw < BindableConstantBufferCount, "Invalid per-object lighting slots");
            Require(!vertex || !fresh, "A billboard must already bind UnityPerDraw");
            var source = DxbcOriginalPipelineFormat.Parse(program, vertex ? 1 : 0);
            var code = source.Shader.Instructions;
            int first = -1, banks = 0, draws = 0, reads = 0;
            long indexed = 0;
            bool emitted = false;
            var output = new List<Instruction>(code.Length + 29);
            foreach (var op in code)
            {
                if (IsDeclaration(op.Opcode))
                {
                    Require(!emitted, "Late declaration in four-light stage");
                    if (op.Opcode == DclIndexableTemp) indexed += op.Words[2];
                    if (op.Opcode == DclTemps)
                    {
                        Require(first < 0 && op.Words[1] <= 4096 - scratch, "Insufficient per-object lighting temporaries");
                        first = (int)op.Words[1];
                        output.Add(Ins(DclTemps, new[] { (uint)(first + scratch) }));
                        continue;
                    }
                    if (op.Opcode == DclCb)
                    {
                        int slot = Register(op.Operands[0]);
                        if (slot == lighting)
                        {
                            Require(op.Words.Length == 4 && (vertex ? op.Words[3] == 46 : op.Words[3] is 47 or 48), "Unexpected original lighting extent");
                            output.Add(Ins(DclCb | dynamicIndexing, Vector(Cb, slot, xyzw, 80)));
                            ++banks;
                            if (fresh) { output.Add(Ins(DclCb, Vector(Cb, draw, xyzw, 14))); ++draws; }
                            continue;
                        }
                        if (slot == draw)
                        {
                            Require(!fresh && op.Words.Length == 4 && op.Words[3] is > 0 and <= 11,
                                "Unexpected original per-draw extent");
                            // Relative reads of existing draw fields may already have an
                            // independently proved address. Preserve their access mode.
                            var declaration = op.Words.ToArray();
                            declaration[3] = 14;
                            output.Add(DecodeOwnedInstruction(declaration));
                            ++draws;
                            continue;
                        }
                    }
                    output.Add(op);
                    continue;
                }

                if (!emitted)
                {
                    Require(first > 0 && first + indexed <= 4096 - scratch && draws == 1 && banks == 1,
                        "Incomplete per-object lighting declarations");
                    EmitGather();
                    emitted = true;
                }

                // Rewrite only the changed operands. A direct cb[slot][row] source
                // loses exactly one index DWORD, keeping its swizzle and modifier.
                int changed = 0;
                foreach (var operand in op.Operands)
                {
                    if (operand.Kind != Cb || Register(operand) != lighting) continue;
                    Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null && operand.Indices[1].Relative == null,
                        "Indirect source lighting access");
                    uint row = operand.Indices[1].Immediate;
                    if (row < firstLightRow || row >= firstLightRow + 8) continue;
                    Require(operand.Words.Length is 3 or 4 && operand.Selection is 1 or 2, "Unexpected light source encoding");
                    ++changed;
                    reads |= 1 << ((int)row - firstLightRow);
                }
                if (changed == 0) { output.Add(op); continue; }
                var words = new uint[op.Words.Length - changed];
                int from = 0, to = 0;
                foreach (var operand in op.Operands)
                {
                    if (operand.Kind != Cb || Register(operand) != lighting) continue;
                    uint row = operand.Indices[1].Immediate;
                    if (row < firstLightRow || row >= firstLightRow + 8) continue;
                    int count = operand.Start - from;
                    op.Words.Slice(from, count).CopyTo(words, to);
                    to += count;
                    words[to++] = (operand.Words[0] & 0x80000fffu) | 0x00100000u;
                    if (operand.Words.Length == 4) words[to++] = operand.Words[1];
                    words[to++] = (uint)first + row - firstLightRow;
                    from = operand.End;
                }
                op.Words.Slice(from, op.Words.Length - from).CopyTo(words, to);
                words[0] = (words[0] & 0x80ffffffu) | (uint)words.Length << 24;
                output.Add(DecodeOwnedInstruction(words));
            }
            Require(emitted && reads == allLightRows, "Incomplete four-light source reads");
            var sections = source.Sections;
            for (int i = 0; i < sections.Length; ++i)
                if (sections[i].Tag is "SHDR" or "SHEX")
                    sections[i] = new Section(sections[i].Tag, EncodeShader(source.Shader.Version, output));
            return SerializeContainer(sections);

            void EmitGather()
            {
                // Unity supplies the count in unity_LightData.y and four float
                // indices in unity_LightIndices[0]. UMIN also maps negative IDs to
                // the black sentinel. All eight dynamic loads stay in rows 48–79.
                int mask = first + 8, ids = first + 9;
                output.Add(Ins(lessThan, Dst(mask, 15), Literal(0, 0x3f800000, 0x40000000, 0x40400000), Scalar(Cb, draw, 1, 11)));
                output.Add(Ins(Ftoi, Dst(ids, 15), Vector(Cb, draw, xyzw, 12)));
                output.Add(Ins(Umin, Dst(ids, 15), Vector(Temp, ids, xyzw), Literal(inactive)));
                output.Add(Ins(MovC, Dst(ids, 15), Vector(Temp, mask, xyzw), Vector(Temp, ids, xyzw), Literal(inactive)));
                for (int i = 0; i < 4; ++i)
                {
                    var index = Scalar(Temp, ids, i);
                    output.Add(Ins(Mov, Dst(mask, 15), RelativeCb(lighting, 48, xyzw, index, true)));
                    for (int lane = 0; lane < 4; ++lane)
                        output.Add(Ins(Mov, Dst(first + lane, 1 << i), Scalar(Temp, mask, lane)));
                    output.Add(Ins(Mov, Dst(first + 4 + i, 15), RelativeCb(lighting, 64, xyzw, index, true)));
                }
            }
        }
    }
}
