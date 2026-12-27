using System;
using System.Collections.Generic;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Proves a narrow, conditional zero-weight use of an absent fullscreen texture.</summary>
    public static class D3D11ZeroWeightTexture
    {
        private const int Sample = 69, DeclareResource = 88, Float4 = 0x5555, Texture2D = 3;

        /// <summary>Checks that every live sample lane is overwritten or used only as a weighted floating-point term.</summary>
        /// <remarks>The caller must resolve the exact guard to a Float32 property, preserve genuine providers, and supply
        /// a finite nonnegative texture without negative zero only while that guard is positive zero. This is not bitwise equivalence to arbitrary
        /// real sampled values, which may include negative zeros, infinities, or NaNs. No bytecode is changed.</remarks>
        /// <param name="program">Complete source pixel DXBC. Do not change it while this call snapshots it.</param>
        /// <param name="textureRegister">Original D3D texture register.</param>
        /// <param name="guardRegister">Original constant-buffer register containing the scalar.</param>
        /// <param name="guardByteOffset">Aligned byte offset of the scalar within that buffer.</param>
        public static bool CanUseZeroWeightTexture(byte[] program, int textureRegister, int guardRegister, int guardByteOffset)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (textureRegister < 0 || textureRegister >= 128) throw new ArgumentOutOfRangeException(nameof(textureRegister));
            if (guardRegister < 0 || guardRegister >= 15) throw new ArgumentOutOfRangeException(nameof(guardRegister));
            if (guardByteOffset < 0 || guardByteOffset >= 65_536 || (guardByteOffset & 3) != 0)
                throw new ArgumentOutOfRangeException(nameof(guardByteOffset));
            var bytes = (byte[])program.Clone();
            if (!D3D11ProgramValidator.Validate(bytes).Success) return false;
            try
            {
                var code = DxbcOriginalPipelineFormat.Parse(bytes, 0).Shader.Instructions;
                return Prove(code, (uint)textureRegister, (uint)guardRegister, guardByteOffset);
            }
            catch (UnsupportedProgramException) { return false; }
        }

        private static bool Prove(Instruction[] code, uint textureRegister, uint guardRegister, int guardByteOffset)
        {
            var textures = new List<TextureSlot>();
            var declarations = new Dictionary<uint, int>();
            int temporaries = 0;
            bool resourceDeclared = false, executable = false, weighted = false;
            foreach (var instruction in code)
            {
                int opcode = instruction.Opcode;
                if (!IsDeclaration(opcode)) { executable = true; continue; }
                if (executable || opcode == DclIndexableTemp) return false;
                if (opcode == DclTemps) temporaries = (int)instruction.Suffix[0];
                if (opcode != DeclareResource) continue;
                var resource = instruction.Operands[0];
                if (!IsRegister(resource, Resource) || resource.Modifier != 0) return false;
                uint slot = resource.Indices[0].Immediate;
                int dimension = (int)(instruction.Words[0] >> 11 & 31);
                if (slot >= 128 || declarations.ContainsKey(slot)
                    || dimension != Texture2D && dimension != 5 && dimension != 6 && dimension != 8) return false;
                if (slot == textureRegister)
                {
                    if (dimension != Texture2D || instruction.Suffix[0] != Float4) return false;
                    resourceDeclared = true;
                }
                declarations.Add(slot, dimension);
                textures.Add(dimension == 8 ? TextureSlot.ForOriginalTexture2DArray((int)slot) : new TextureSlot((int)slot, dimension));
            }
            if (!resourceDeclared || temporaries == 0 || code[code.Length - 1].Opcode != Ret) return false;

            var sampled = new byte[temporaries];
            int guardLaneMask = 1 << (guardByteOffset / 4 & 3);
            uint guardRow = (uint)(guardByteOffset / 16);
            for (int index = 0; index < code.Length - 1; index++)
            {
                var instruction = code[index];
                int opcode = instruction.Opcode;
                if (IsDeclaration(opcode)) continue;
                int destinations = DxbcStructuredControlFlow.DestinationCount(opcode);
                // No control flow, alternate exits, discard, stream operations or indirect state.
                if (destinations == 0 || destinations >= instruction.Operands.Length) return false;
                DxbcTextureAccess.Validate(instruction, declarations, textures);
                bool samplesResource = false;
                for (int position = destinations; position < instruction.Operands.Length; position++)
                {
                    var input = instruction.Operands[position];
                    if (!Direct(input)) return false;
                    if (input.Kind == Resource)
                    {
                        if (!IsRegister(input, Resource) || input.Modifier != 0
                            || !declarations.ContainsKey(input.Indices[0].Immediate)) return false;
                        if (input.Indices[0].Immediate != textureRegister) continue;
                        // The admitted resource has no load, extent, compare or alternate sampling use.
                        if (opcode != Sample || position != 2 || input.Selection != 1
                            || !IsRegister(instruction.Operands[3], Sampler) || instruction.Operands[3].Modifier != 0
                            || !IsRegister(instruction.Operands[0], Temp)) return false;
                        samplesResource = true;
                        continue;
                    }
                    if (input.Kind != Temp) continue;
                    if (!IsRegister(input, Temp) || input.Indices[0].Immediate >= temporaries) return false;
                    int outstanding = sampled[input.Indices[0].Immediate];
                    if (outstanding == 0) continue;
                    int read = D3D11OriginalSpiPipelineSource.ReadMask(instruction, position, textures);
                    if ((read & outstanding) == 0) continue;
                    // Read all sources before overwriting any destinations. The MAD addend cannot read provenance.
                    if ((opcode != Mul && opcode != Mad) || position > 2 || input.Modifier != 0) return false;
                    int weightPosition = position == 1 ? 2 : 1;
                    var weight = instruction.Operands[weightPosition];
                    if (weight.Kind != Cb || weight.Modifier != 0 || !Direct(weight)
                        || weight.Indices.Length != 2 || weight.Indices[0].Immediate != guardRegister
                        || weight.Indices[1].Immediate != guardRow
                        || D3D11OriginalSpiPipelineSource.ReadMask(instruction, weightPosition, textures) != guardLaneMask)
                        return false;
                    weighted = true;
                }
                for (int position = 0; position < destinations; position++)
                {
                    var output = instruction.Operands[position];
                    if (output.Kind == Null) continue;
                    if (!Direct(output) || output.Selection != 0 || output.Modifier != 0
                        || output.Kind != Temp && output.Kind != Output) return false;
                    if (output.Kind != Temp) continue;
                    if (!IsRegister(output, Temp) || output.Indices[0].Immediate >= temporaries) return false;
                    uint register = output.Indices[0].Immediate;
                    sampled[register] = (byte)((sampled[register] & ~output.Components) | (samplesResource ? output.Components : 0));
                }
            }
            return weighted;
        }

        private static bool Direct(Operand operand)
        {
            if (operand.Kind == IndexableTemp) return false;
            foreach (var index in operand.Indices)
                if (index.Relative != null) return false;
            return true;
        }
    }
}
