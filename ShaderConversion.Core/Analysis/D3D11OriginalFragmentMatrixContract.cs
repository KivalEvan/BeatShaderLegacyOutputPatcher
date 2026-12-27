using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;
namespace ShaderConversion.Core
{
    /// <summary>Measured original fragment transform rgb/y/xy read profiles; arithmetic and index lifetime still require full stage validation.</summary>
    public static class D3D11OriginalFragmentMatrixContract
    {
        /// <summary>Describes the exact consumed member lanes in one original two-element matrix group.</summary>
        /// <param name="program">Original checked DXBC bytes; never modified.</param>
        /// <param name="register">Original cb register of the interleaved128-byte matrix elements.</param>
        /// <returns>A closed measured fragment transform profile.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">The source stage, declaration or measured reads differ.</exception>
        public static OriginalInstanceArrayProfile Describe(byte[] program, int register)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try
            {
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); DxbcProgramModel.RequireStage(shader.Version, 0);
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == register).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(i => i.Relative == null)
                    && (declarations[0].Operands[0].Indices[1].Immediate == 16 || declarations[0].Operands[0].Indices[1].Immediate == 10) && (declarations[0].Words[0] & 0x00fff800u) == 0x800u,
                    "Original fragment matrix requires its exact ten-row or sixteen-row dynamic prefix");
                bool twoRows = declarations[0].Operands[0].Indices[1].Immediate == 10;
                int[] observed = new int[8];
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                foreach (var item in instruction.Operands.Select((o, p) => new { Operand = o, Position = p }).Where(o => o.Operand.Kind == Cb && o.Operand.Indices[0].Immediate == register))
                {
                    Require(new[] { Add, Mad, Mul, Dp3 }.Contains(instruction.Opcode), "Original fragment matrix reads require unchanged arithmetic instructions");
                    var operand = item.Operand; uint row = operand.Indices[1].Immediate;
                    Require((twoRows ? row < 2 : row >= 4 && row < 8) && operand.Indices[0].Relative == null && operand.Indices[1].Relative != null
                        && operand.Modifier == 0,
                        "Original fragment matrix requires unchanged direct members in its measured transform rows");
                    int mask = D3D11ProgramRetargeter.ReadMask(instruction, item.Position, null);
                    Require((mask & ~(twoRows ? 7 : 3)) == 0, "Original fragment matrix consumes only measured member lanes");
                    observed[row] |= mask;
                }
                if (twoRows)
                {
                    Require(observed.SequenceEqual(new[] { 7, 7, 0, 0, 0, 0, 0, 0 }), "Original fragment matrix first-two-row rgb profile differs");
                    return OriginalInstanceArrayProfile.ObjectToWorldTwoRowsRgb;
                }
                if (observed.SequenceEqual(new[] { 0, 0, 0, 0, 3, 3, 3, 3 })) return OriginalInstanceArrayProfile.WorldToObjectXYFourRows;
                Require(observed.SequenceEqual(new[] { 0, 0, 0, 0, 2, 2, 2, 2 }), "Original fragment matrix read profile is unqualified");
                return OriginalInstanceArrayProfile.WorldToObjectYFourRows;
            }
            catch (UnsupportedProgramException e) { throw new ArgumentException(e.Message, nameof(program), e); }
        }
    }
}
