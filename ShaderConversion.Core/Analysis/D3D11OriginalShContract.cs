using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
namespace ShaderConversion.Core
{
    /// <summary>Describes measured original two-element SH and occlusion reads; no coefficient producer or native draw is supplied.</summary>
    public static class D3D11OriginalShContract
    {
        /// <summary>Reads the original compiled prefix and selects a closed consumed-lane profile.</summary>
        /// <param name="program">Original checked bytes, never modified.</param>
        /// <param name="stage">Original VS1 or PS0.</param>
        /// <param name="register">Original112-byte-stride array cb register.</param>
        /// <returns>One measured SH/occlusion profile. Every original index lifetime and read must still pass full conversion.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">The stage, declaration, direct arithmetic reads or measured profile differ.</exception>
        public static OriginalInstanceArrayProfile Describe(byte[] program, int stage, int register)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try
            {
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, stage);
                Require(stage == 0 || stage == 1, "Original SH requires vertex/fragment ownership");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == register).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(i => i.Relative == null)
                    && declarations[0].Operands[0].Indices[1].Immediate == 14 && (declarations[0].Words[0] & 0x00fff800u) == 0x800u,
                    "Original SH array requires exactly fourteen dynamic rows");
                int[] observed = new int[7];
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                foreach (var item in instruction.Operands.Select((o, p) => new { Operand = o, Position = p }).Where(o => o.Operand.Kind == Cb && o.Operand.Indices[0].Immediate == register))
                {
                    var operand = item.Operand; uint row = operand.Indices[1].Immediate;
                    Require(row < 7 && operand.Indices[0].Relative == null && operand.Indices[1].Relative != null && operand.Modifier == 0
                        && new[] { Add, Mad, Mul, Dp3, 17, Mov }.Contains(instruction.Opcode), "Original SH requires exact original direct arithmetic member reads");
                    observed[row] |= D3D11ProgramRetargeter.ReadMask(instruction, item.Position, null);
                }
                var profiles = stage == 1 ? new[] { OriginalInstanceArrayProfile.Sh9, OriginalInstanceArrayProfile.ShL2 }
                    : new[] { OriginalInstanceArrayProfile.ShL0L1, OriginalInstanceArrayProfile.ShL0L1Occlusion, OriginalInstanceArrayProfile.ShOcclusion };
                var matches = profiles.Where(p => new OriginalInstanceArrayBinding(register, p).ReadableMasks.Take(7).SequenceEqual(observed)).ToArray();
                Require(matches.Length == 1, "Original SH consumed lanes differ from measured stage profiles");
                return matches[0];
            }
            catch (UnsupportedProgramException e) { throw new ArgumentException(e.Message, nameof(program), e); }
        }
    }
}
