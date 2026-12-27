using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // The caller opts in only for a known absent producer, authenticates its Float32
    // enable at byte zero and checks the complete linked programs before and after.
    internal static class D3D11OptionalVolume
    {
        internal static byte[] Disable(byte[] pixelProgram, OriginalSpiPipelineStagePlan plan,
            int volumeBuffer, int volumeTexture, int pointArray)
        {
            Require(plan != null && plan.Stage == 0 && plan.Stereo && plan.StereoBuffer != volumeBuffer
                && plan.BaseBuffer != volumeBuffer && plan.Textures.Any(t => t.Register == volumeTexture && t.Dimension == 5)
                && plan.Textures.Any(t => t.Register == pointArray && t.Dimension == 8),
                "Optional volume needs distinct native Texture3D and Texture2DArray inputs");
            var bank = plan.Buffers.SingleOrDefault(b => b.Register == volumeBuffer);
            Require(bank != null && bank.ElementStrideRows == 0 && !bank.PreserveOriginalView,
                "Optional volume requires a private buffer with declared fields");

            var source = DxbcOriginalPipelineFormat.Parse(pixelProgram, 0);
            var code = source.Shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(source.Shader);
            // Enable guarded MOVC analysis without assuming any eye input or sharing paired facts.
            flow.FlatEyeInputs = new Dictionary<uint, int>();
            var ranges = new Dictionary<ulong, SignedScalarInputRange>();
            int gate = -1, alternate = -1;
            uint rows = 0;
            bool volumeRead = false, pointRead = false;
            for (int at = 0; at < code.Length; ++at)
            {
                var instruction = code[at];
                Require(instruction.Opcode is not (4 or 5 or 44), "Optional volume excludes calls and labels");
                if (instruction.Opcode == DclCb)
                {
                    var cb = instruction.Operands[0];
                    if (cb.Indices[0].Immediate != volumeBuffer) continue;
                    rows = cb.Indices[1].Immediate;
                    Require(rows == bank.Rows && (instruction.Words[0] & 0x800) != 0,
                        "Optional volume needs its exact dynamically indexed declaration");
                }
                if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)) continue;
                for (int pos = 0; pos < instruction.Operands.Length; ++pos)
                {
                    var operand = instruction.Operands[pos];
                    // The decoder only permits a direct scalar temp as a relative index.
                    if (operand.Kind == Resource)
                    {
                        Require(IsRegister(operand, Resource), "Indirect optional resource slot");
                        uint slot = operand.Indices[0].Immediate;
                        if (slot != volumeTexture && slot != pointArray) continue;
                        volumeRead |= slot == volumeTexture;
                        pointRead |= slot == pointArray;
                    }
                    else if (operand.Kind == Cb)
                    {
                        Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null, "Indirect optional buffer slot");
                        if (operand.Indices[0].Immediate != volumeBuffer) continue;
                        int mask = D3D11OriginalSpiPipelineSource.ReadMask(instruction, pos, plan.Textures);
                        var row = operand.Indices[1];
                        Require(row.Immediate < rows && mask != 0, "Optional volume read outside its declaration");
                        if (row.Relative == null)
                            Require((mask & ~bank.ReadableMasks[(int)row.Immediate]) == 0, "Optional volume reads padding");
                        else
                            DxbcRelativeBufferProof.RequireReadable(source.Shader, flow, instruction, operand,
                                rows, bank.ReadableMasks, mask, ranges);

                        if (gate < 0)
                        {
                            Require(pos == 1 && at + 1 < code.Length && IsEnable(instruction, code[at + 1]),
                                "Optional volume needs a leading Float32 enable comparison and IF_NZ");
                            gate = at;
                            alternate = flow.Successors[gate + 1][1] - 1;
                            Require(code[alternate].Opcode == 18, "Optional volume needs its authored fallback");
                            continue;
                        }
                    }
                    else continue;
                    Require(gate >= 0 && at > gate + 1 && at < alternate,
                        "Optional volume has a consumer outside the enabled arm");
                }
            }
            Require(volumeRead && pointRead, "Optional volume needs both guarded texture consumers");

            // No edge may bypass the comparison or enter the true arm from elsewhere.
            for (int at = 0; at < code.Length; ++at)
                if (at < gate || at >= alternate)
                    foreach (int next in flow.Successors[at])
                        Require(next <= gate || next >= alternate, "Optional volume guard has an alternate entry");

            var compare = code[gate];
            var operands = compare.Operands.Select(o => o.Words).ToArray();
            operands[1] = new uint[] { 0x4001, 0 }; // Immediate Float32 +0. Keep both authored arms intact.
            code[gate] = ReplaceOperands(compare, operands);
            return SerializeContainer(source.Sections.Select(section => section.Tag is "SHDR" or "SHEX"
                ? new Section(section.Tag, EncodeShader(source.Shader.Version, code.ToList())) : section).ToArray());
        }

        private static bool IsEnable(Instruction eq, Instruction branch)
        {
            if (eq.Words[0] != 0x08000018u || branch.Words[0] != 0x0304001fu) return false;
            var dst = eq.Operands[0];
            var flag = eq.Operands[1];
            var one = eq.Operands[2];
            var predicate = branch.Operands[0];
            return IsRegister(dst, Temp) && dst.Selection == 0 && dst.Modifier == 0
                && flag.Modifier == 0 && ScalarX(flag) && flag.Indices[1].Relative == null && flag.Indices[1].Immediate == 0
                && one.Kind == Immediate32 && one.Modifier == 0 && one.Literals.Length == 1 && one.Literals[0] == 0x3f800000
                && IsRegister(predicate, Temp, dst.Indices[0].Immediate) && predicate.Modifier == 0
                && predicate.Selection == 2 && dst.Components == 1 << predicate.Components;
        }
    }
}
