using System;
using System.Collections.Generic;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
using Dxbc = ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    internal static partial class PackedStereoBlitRule
    {
        internal const string DepthNormalsTexture = "_CameraDepthNormalsTexture";
        internal static bool IsDepthNormalsInput(string name) =>
            name == DepthNormalsTexture || name == DepthNormalsTexture + "_TexelSize";

        private static bool ReadsDepthNormals(AssetTypeValueField shader, AssetTypeValueField pass, StereoBlit draw,
            Unity2021ShaderInspection info, Dictionary<long, string> names,
            Unity2021PlayerVariant[] vertices, Unity2021PlayerVariant[] pixels)
        {
            if (vertices.Length != 1 || pixels.Length != 1 || IsDepthNormalsInput(draw.Source) ||
                IsDepthNormalsInput(draw.PackedHistory)) return false;
            var vertex = vertices[0];
            var pixel = pixels[0];
            var vs = info.Programs[vertex.ProgramIndex];
            var ps = info.Programs[pixel.ProgramIndex];
            try
            {
                // Gate decoding on the requested pass's SPI pixel metadata. Common and
                // variant descriptors both participate in the subsequent ownership check.
                if (!HasArray(pixel, DepthNormalsTexture, info, names)) return false;
                int spi = System.Array.IndexOf(info.KeywordNames, Spi);
                if (!vertex.IsTierIndependent || !pixel.IsTierIndependent || vs.Keywords.Length != 1 ||
                    ps.Keywords.Length != 1 || vs.LocalKeywords.Length != 0 || ps.LocalKeywords.Length != 0 ||
                    spi < 0 || info.KeywordFlags[spi] != 0 || ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    Number(vertex.Record, "m_ShaderRequirements") != Number(pixel.Record, "m_ShaderRequirements")) return false;
                var properties = Items(Field(Field(shader, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                foreach (var property in properties)
                    if (IsDepthNormalsInput(Text(property, "m_Name"))) return false;
                foreach (var texture in ShaderSerializationSchema.NonModifiableTextures(shader))
                    if (IsDepthNormalsInput(Text(texture, "first"))) return false;

                var pixelLayout = Unity2021OriginalSourceLayout.ReadWithSource(info.Parameters[pixel.ParameterIndex],
                    pixel.CommonParameters, names, 0, true, ps.Dxbc);
                OriginalSpsSourceTexture read = null;
                foreach (var texture in pixelLayout.Textures)
                {
                    if (!IsDepthNormalsInput(texture.BindingName)) continue;
                    if (read != null || texture.BindingName != DepthNormalsTexture ||
                        texture.UnityDimension != 5 || texture.SamplerRegister < 0) return false;
                    read = texture;
                }
                if (read == null) return false;
                var vertexLayout = Unity2021OriginalSourceLayout.ReadWithSource(info.Parameters[vertex.ParameterIndex],
                    vertex.CommonParameters, names, 1, true, vs.Dxbc);
                foreach (var texture in vertexLayout.Textures)
                    if (IsDepthNormalsInput(texture.BindingName)) return false;
                return D3D11NativeCaptureArrayContract.Validate(vs.Dxbc, ps.Dxbc,
                    read.Register, read.SamplerRegister).Success && HasEntrySample(ps.Dxbc, read.Register);
            }
            catch (Exception error) when (error is UnsupportedShaderException or ShaderValidationException or UnsupportedProgramException)
            { return false; }
        }

        private static bool HasEntrySample(byte[] pixel, int register)
        {
            // The native capture proof authenticates every use; require one before
            // branching, discarding or returning so an inactive arm cannot opt in.
            foreach (var instruction in Code(pixel).Instructions)
            {
                if (Dxbc.IsDeclaration(instruction.Opcode)) continue;
                if (DxbcStructuredControlFlow.DestinationCount(instruction.Opcode) == 0) return false;
                if (instruction.Operands.Length >= 4 && Dxbc.IsRegister(instruction.Operands[2], Dxbc.Resource, (uint)register))
                    return true;
            }
            return false;
        }
    }
}
