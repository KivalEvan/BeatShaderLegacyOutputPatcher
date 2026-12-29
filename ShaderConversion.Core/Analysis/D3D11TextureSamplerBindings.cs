using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Reads executable ordinary pixel texture/sampler pairings against exact resource metadata.</summary>
    public static class D3D11TextureSamplerBindings
    {
        /// <summary>Returns every distinct sampler actually used by the selected texture, in register order.</summary>
        /// <param name="program">Complete pixel DXBC, copied before inspection.</param>
        /// <param name="textures">Complete original texture registers and D3D dimensions.</param>
        /// <param name="samplers">Complete original sampler registers.</param>
        /// <param name="textureRegister">Exact selected resource register.</param>
        /// <returns>A fresh read-only list. A texture with no ordinary executable sample rejects.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="UnsupportedProgramException">Declarations, direct accesses or ordinary samples are unproved.</exception>
        /// <remarks>No sampler state, native binding or resource ownership is inferred. The caller must associate
        /// each returned register with its authentic metadata owner and preserve that owner's native binding.</remarks>
        public static IReadOnlyList<int> ReadPixelTextureSamplers(byte[] program, IReadOnlyList<TextureSlot> textures,
            IReadOnlyList<int> samplers, int textureRegister)
            => ReadPixelTextureSamplers(program, textures, samplers, textureRegister, allowCubeResourceInfo: false);

        internal static IReadOnlyList<int> ReadPixelTextureSamplers(byte[] program, IReadOnlyList<TextureSlot> textures,
            IReadOnlyList<int> samplers, int textureRegister, bool allowCubeResourceInfo)
        {
            if (program == null || textures == null || samplers == null) throw new ArgumentNullException();
            var source = DxbcOriginalPipelineFormat.BorrowForValidation((byte[])program.Clone(), 0);
            var code = source.Shader.Instructions;
            var declarations = new Dictionary<uint, int>(); var declaredSamplers = new HashSet<uint>();
            foreach (var instruction in code)
            {
                if (instruction.Opcode == 88)
                {
                    var operand = instruction.Operands[0]; int dimension = (int)(instruction.Words[0] >> 11 & 31);
                    Require(IsRegister(operand, Resource) && operand.Modifier == 0 && instruction.Suffix.Length == 1
                        && instruction.Suffix[0] == 0x5555 && !declarations.ContainsKey(operand.Indices[0].Immediate),
                        "Texture sampler proof requires unique direct Float32 resource declarations");
                    declarations.Add(operand.Indices[0].Immediate, dimension);
                }
                else if (instruction.Opcode == 90)
                {
                    var operand = instruction.Operands[0];
                    Require((instruction.Words[0] & 0x00fff800u) == 0 && IsRegister(operand, Sampler) && operand.Modifier == 0
                        && declaredSamplers.Add(operand.Indices[0].Immediate), "Texture sampler proof requires unique default sampler declarations");
                }
            }
            Require(textures.Select(texture => texture.Register).Distinct().Count() == textures.Count && samplers.Distinct().Count() == samplers.Count
                && textures.Count == declarations.Count && textures.All(texture => declarations.TryGetValue((uint)texture.Register, out int dimension)
                && dimension == texture.Dimension) && samplers.Count == declaredSamplers.Count
                && samplers.All(sampler => declaredSamplers.Contains((uint)sampler)) && declarations.ContainsKey((uint)textureRegister),
                "Texture sampler declarations differ from complete metadata");
            var used = new HashSet<int>();
            foreach (var instruction in code)
            {
                if (IsDeclaration(instruction.Opcode)) continue;
                int resources = 0;
                bool selected = false;
                foreach (var operand in instruction.Operands)
                    Inspect(operand, textureRegister, ref resources, ref selected);
                if (!selected) continue;
                // The parser has already validated the direct RESINFO resource and declaration.
                // A cube-size query uses the same view without introducing a sampler binding.
                if (allowCubeResourceInfo && instruction.Opcode == ResInfo && declarations[(uint)textureRegister] == 6) continue;
                Require((instruction.Opcode == 69 || instruction.Opcode == 72 || instruction.Opcode == SampleD || instruction.Opcode == SampleB)
                    && instruction.Operands.Length >= 4 && resources == 2
                    && IsRegister(instruction.Operands[2], Resource, (uint)textureRegister) && IsRegister(instruction.Operands[3], Sampler)
                    && declaredSamplers.Contains(instruction.Operands[3].Indices[0].Immediate),
                    "Selected texture has a nonordinary sample or an undeclared sampler use");
                DxbcTextureAccess.Validate(instruction, declarations, textures);
                used.Add(checked((int)instruction.Operands[3].Indices[0].Immediate));
            }
            Require(used.Count != 0, "Selected texture has no executable ordinary sample");
            return Array.AsReadOnly(used.OrderBy(value => value).ToArray());
        }

        // A relative index can itself contain a resource operand. Include it in
        // the same direct-register and alias checks without materializing a list.
        private static void Inspect(Operand operand, int texture, ref int resources, ref bool selected)
        {
            if (operand.Kind == Resource || operand.Kind == Sampler)
            {
                Require(IsRegister(operand, operand.Kind) && operand.Modifier == 0,
                    "Texture sampler proof excludes indirect or modified resource/sampler aliases");
                ++resources;
                if (operand.Kind == Resource && operand.Indices[0].Immediate == texture) selected = true;
            }
            foreach (var index in operand.Indices)
                if (index.Relative != null) Inspect(index.Relative, texture, ref resources, ref selected);
        }
    }
}
