using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // The legacy OSGN token system value is UNDEFINED (0), not reflection's D3D_NAME_DEPTH (65).
    // The unindexed operand and UINT_MAX signature register distinguish oDepth from o#.
    internal static class DxbcDepthOutput
    {
        internal static void ValidateOperands(int opcode, Operand[] operands)
        {
            for (int index = 0; index < operands.Length; index++)
            {
                if (operands[index].Kind != OutputDepth) continue;
                RequireValid(index == 0 && (opcode == DclOutput || !IsDeclaration(opcode)
                    && DxbcStructuredControlFlow.DestinationCount(opcode) > 0),
                    "Depth output cannot be read or used by this declaration");
                Require(opcode == DclOutput || opcode == Mov || opcode == MovC,
                    "Depth output supports only scalar MOV or MOVC writes");
                if (opcode == DclOutput) continue;
                foreach (var source in operands.Skip(1))
                    Require(source.Kind == Immediate32 ? source.Literals.Length == 1
                        : (source.Kind == Temp || source.Kind == Input || source.Kind == Cb) && source.Selection == 2,
                        "Depth write requires scalar sources");
                // MOVC tests raw condition bits; only its selected values permit modifiers.
                if (opcode == MovC) RequireValid(operands[1].Modifier == 0, "Depth MOVC condition cannot have a source modifier");
            }
        }

        internal static bool Validate(Shader shader, SignatureElement[] inputs, SignatureElement[] outputs, bool complete = true)
        {
            bool DepthName(SignatureElement e) => e.Name.Equals("SV_Depth", StringComparison.OrdinalIgnoreCase);
            var declarations = shader.Instructions.Where(i => i.Opcode == DclOutput && i.Operands[0].Kind == OutputDepth).ToArray();
            var writes = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.Any(o => o.Kind == OutputDepth)).ToArray();
            if (declarations.Length == 0 && writes.Length == 0 && !inputs.Any(DepthName) && !outputs.Any(DepthName)) return false;
            RequireValid(shader.Version >> 16 == 0, "Depth output requires a pixel shader");
            RequireValid(!inputs.Any(DepthName), "Depth output cannot be an input signature semantic");
            RequireValid(declarations.Length <= 1 && (!complete || declarations.Length == 1), "Depth output requires exactly one declaration");
            var depth = outputs.Where(e => e.Register == uint.MaxValue || DepthName(e)).ToArray();
            RequireValid(depth.Length == 1 && depth[0].Name.Equals("SV_Depth", StringComparison.OrdinalIgnoreCase)
                && depth[0].SemanticIndex == 0 && depth[0].SystemValue == 0 && depth[0].ComponentType == 3
                && depth[0].Register == uint.MaxValue && depth[0].Mask == 1 && depth[0].UsedMask == 14,
                "Depth output requires the scalar float SV_Depth OSGN entry");
            Require(!outputs.Any(e => e.SystemValue == Position || e.Name.Equals("SV_Position", StringComparison.OrdinalIgnoreCase)),
                "Pixel depth output cannot coexist with a position output");
            RequireValid(!complete || writes.Length > 0, "Declared depth output has no executable write");
            var firstExecutable = shader.Instructions.FirstOrDefault(i => !IsDeclaration(i.Opcode));
            RequireValid(firstExecutable == null || declarations.Length == 0 || declarations[0].Offset < firstExecutable.Offset, "Depth declaration follows executable code");
            return true;
        }
    }
}
