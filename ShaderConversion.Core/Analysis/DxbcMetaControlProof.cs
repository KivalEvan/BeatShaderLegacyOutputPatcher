using System;
using System.Linq;
using System.Runtime.CompilerServices;
using static ShaderConversion.Core.DxbcFormat;

// The adapter can reuse the bounded token decoder without expanding the public
// plan contract or introducing a second parser for two original control reads.
[assembly: InternalsVisibleTo("ShaderConversion")]
// Unity's vertex-input liveness proof reads the same bounded DXBC decoder.
[assembly: InternalsVisibleTo("ShaderConversion.Unity")]

namespace ShaderConversion.Core
{
    internal static class DxbcMetaControlProof
    {
        internal static ProgramValidationResult Validate(byte[] program, int stage, int slot, int row)
            => ValidateSourceModel(program, stage, slot, row, 0x40u);

        internal static ProgramValidationResult ValidateSourceModel(byte[] program, int stage, int slot, int row, uint model)
            => ValidateSourceModel(program, stage, slot, row, model, false);

        internal static ProgramValidationResult ValidateDomainSource(byte[] program, int slot)
            => ValidateSourceModel(program, 4, slot, 0, 0x50u, true);

        private static ProgramValidationResult ValidateSourceModel(byte[] program, int stage, int slot, int row, uint model, bool domain)
        {
            try
            {
                Require(model == 0x40u || model == 0x50u, "Meta controls require a qualified SM4 or SM5 source model");
                var sections = ParseContainer(program); ValidateChecksum(program);
                Shader shader;
                if (domain)
                {
                    var code = sections.Where(s => s.Tag == "SHEX").ToArray();
                    RequireValid(code.Length == 1 && !sections.Any(s => s.Tag == "SHDR"), "Domain Meta controls require one original SM5 code chunk");
                    shader = DxbcTessellationFormat.Decode(code[0].Data);
                }
                else
                {
                    shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                    DxbcProgramModel.RequireStage(shader.Version, stage);
                }
                Require(shader.Version == ((uint)stage << 16 | model), model == 0x40u
                    ? "Meta controls require the measured SM4 stage" : "Meta controls require the measured SM5 stage");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == slot).ToArray();
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices[1].Immediate == row + 1
                    && (declarations[0].Words[0] & 0x800u) == 0, "Meta controls require the original direct declaration extent");
                int reads = 0;
                foreach (var instruction in shader.Instructions.Where(i => !(domain ? DxbcTessellationFormat.IsDeclaration(i.Opcode) : IsDeclaration(i.Opcode))))
                foreach (var operand in instruction.Operands.SelectMany(o => o.Walk()).Where(o => o.Kind == Cb && o.Indices[0].Immediate == slot))
                {
                    Require(instruction.Opcode == 55 && (instruction.Words[0] & 0x2000u) == 0 && instruction.Operands.Length == 4 && ReferenceEquals(operand, instruction.Operands[1])
                        && operand.Modifier == 0 && operand.Indices.Length == 2 && operand.Indices.All(i => i.Relative == null)
                        && operand.Indices[1].Immediate == row && operand.Selection == 1
                        && reads < 2 && operand.Components == (reads == 0 ? 0 : 85),
                        "Meta Bool32 controls require only the original ordered direct MOVC xxxx/yyyy conditions");
                    reads++;
                }
                Require(reads == 2, "Missing original Meta Bool32 control selection");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }
    }
}
