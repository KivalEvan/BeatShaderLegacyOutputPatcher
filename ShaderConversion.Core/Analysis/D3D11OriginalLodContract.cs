using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Measured original two-element144-byte matrix/LODFade read profiles.</summary>
    /// <remarks>Metadata ownership and all index definitions still require independent source and stage proofs.</remarks>
    public static class D3D11OriginalLodContract
    {
        /// <summary>Describes an exact eighteen-row dynamic declaration and its original member reads.</summary>
        /// <param name="program">Original checked DXBC, never modified.</param>
        /// <param name="stage">Vertex1 or fragment0.</param>
        /// <param name="register">Original coupled constant-buffer slot.</param>
        /// <returns>A closed measured profile; supplies no native producer or data.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">Stage, declaration, operands or consumed lanes differ.</exception>
        public static OriginalInstanceArrayProfile Describe(byte[] program, int stage, int register)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try
            {
                Require(stage == 0 || stage == 1, "Original LOD arrays require a vertex/fragment stage");
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, stage);
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == register).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(i => i.Relative == null)
                    && declarations[0].Operands[0].Indices[1].Immediate == 18 && (declarations[0].Words[0] & 0x00fff800u) == 0x800u,
                    "Original LOD array requires its eighteen-row dynamic declaration");
                var observed = new int[9];
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                foreach (var item in instruction.Operands.Select((o, p) => new { Operand = o, Position = p }).Where(o => o.Operand.Kind == Cb && o.Operand.Indices[0].Immediate == register))
                {
                    var operand = item.Operand; uint row = operand.Indices[1].Immediate;
                    Require(row < 9 && operand.Indices[0].Relative == null && operand.Indices[1].Relative != null && operand.Modifier == 0,
                        "Original LOD array requires unchanged direct relative member reads");
                    observed[row] |= D3D11ProgramRetargeter.ReadMask(instruction, item.Position, null);
                }
                if (stage == 1 && observed.SequenceEqual(new[] { 15, 15, 15, 15, 7, 7, 7, 0, 0 })) return OriginalInstanceArrayProfile.ObjectMatricesLodFade;
                if (stage == 1 && observed.SequenceEqual(new[] { 15, 15, 15, 15, 0, 0, 0, 0, 0 })) return OriginalInstanceArrayProfile.ObjectToWorldLodFade;
                Require(stage == 0 && observed.SequenceEqual(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 1 }), "Original LOD array consumes an unmeasured member profile");
                return OriginalInstanceArrayProfile.LodFade;
            }
            catch (UnsupportedProgramException e) { throw new ArgumentException(e.Message, nameof(program), e); }
        }
    }
}
