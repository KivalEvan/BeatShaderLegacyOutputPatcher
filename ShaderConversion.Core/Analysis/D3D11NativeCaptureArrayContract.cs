using System;

namespace ShaderConversion.Core
{
    /// <summary>Proves the physical-eye layer of a converted full-view camera capture.</summary>
    public static class D3D11NativeCaptureArrayContract
    {
        /// <summary>Checks every capture sample against vertex instance parity and the flat pixel rasterizer layer.</summary>
        /// <param name="vertex">Complete converted vertex DXBC, copied before inspection.</param>
        /// <param name="pixel">Complete converted pixel DXBC, copied before inspection.</param>
        /// <param name="textureRegister">Exact FLOAT Texture2DArray capture register.</param>
        /// <param name="samplerRegister">Exact original ordinary sampler register.</param>
        /// <returns>Structural eye-lineage evidence; source/output regeneration must independently establish unchanged XY and derivatives.</returns>
        /// <remarks>Accepts the verified SM4/SM5 sample forms and their validated dimension extension, with a per-sample eye proof.
        /// Acyclic branches keep only identical eye facts across every reaching path. Loops require an immutable entry copy to carry parity across blocks. This supplies no texture, sampler, viewport, orientation, signed texel-size interpretation or native producer.</remarks>
        /// <exception cref="ArgumentNullException">A program is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource or sampler register is outside D3D11 bounds.</exception>
        public static ProgramValidationResult Validate(byte[] vertex, byte[] pixel, int textureRegister, int samplerRegister)
            => D3D11CaptureDepthArrayContract.ValidateCore(vertex, pixel, textureRegister, samplerRegister, true);
    }
}
