using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Shared source checks precede any readable-field or padding proof. Resource
    // ownership and stereo retargeting remain the caller's separate obligations.
    internal static class DxbcTextureAccess
    {
        private static bool IsSample(int opcode)
            => opcode == 69 || opcode == 71 || opcode == 72 || opcode == SampleD || opcode == SampleB;

        internal static void Validate(Instruction instruction, IReadOnlyDictionary<uint, int> declarations,
            IReadOnlyList<TextureSlot> textures)
        {
            if (instruction.Opcode == 45)
            {
                var coordinate = instruction.Operands[1]; var resource = instruction.Operands[2];
                Require((coordinate.Kind == Temp || coordinate.Kind == Input || coordinate.Kind == Cb
                    || coordinate.Kind == Immediate32 && coordinate.Literals.Length == 4) && coordinate.Modifier == 0,
                    "Texture LD requires unmodified integer register or four-word literal coordinates");
                Require(IsRegister(resource, Resource) && resource.Modifier == 0 && resource.Selection == 1,
                    "Texture LD requires its direct resource and result swizzle");
                RequireValid(declarations.TryGetValue(resource.Indices[0].Immediate, out var dimension), "Undeclared LD texture");
                Require(dimension == 3 && !textures.Single(t => t.Register == resource.Indices[0].Immediate).StereoArray,
                    "Texture LD supports unchanged ordinary Texture2D resources only");
            }
            else if (IsSample(instruction.Opcode))
            {
                var resource = instruction.Operands[2];
                Require(IsRegister(resource, Resource), "Invalid sample texture operand");
                Require(IsRegister(instruction.Operands[3], Sampler), "Invalid sample sampler operand");
                RequireValid(declarations.TryGetValue(resource.Indices[0].Immediate, out var dimension), "Undeclared sample texture");
                DxbcSampleExtensions.ValidateResource(instruction, dimension);
            }
        }

        internal static int ActiveSourceMask(Instruction instruction, int operandIndex, int defaultMask,
            IReadOnlyList<TextureSlot> textures)
        {
            // The qualified Texture2D LD consumes x/y and mip w even for a scalar result.
            if (instruction.Opcode == 45 && operandIndex == 1) return 11;
            if (!IsSample(instruction.Opcode)) return defaultMask;
            var texture = textures.Single(t => t.Register == instruction.Operands[2].Indices[0].Immediate);
            // Preserve the existing sampling footprint; narrower array-gradient support
            // requires its own proof rather than being inferred from a result mask.
            return operandIndex == 1 || instruction.Opcode == SampleD && operandIndex >= 4
                ? texture.Dimension == 3 ? 3 : 7 : 1;
        }
    }
}
