using System.Globalization;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyOriginalBrdfLookupProfile
    {
        internal static RuntimeNativeTexturePlan CreateIfPresent(string semantic, AssetTypeValueField texture,
            AssetTypeValueField record, int stage, string sourceVersion)
        {
            if (semantic != "unity_NHxRoughness") return null;
            long slot = Number(texture, "m_Index"), sampler = Number(texture, "m_SamplerIndex");
            long model = Number(record, "m_GpuProgramType");
            Require(stage == 0 && (model == 17 || model == 18) && Number(texture, "m_Dim") == 2
                && !ShaderSerializationSchema.MultisampledTexture(texture)
                && slot >= 0 && slot < 128 && sampler >= 0 && sampler < 16,
                "Original BRDF lookup requires its concrete fragment Texture2D and sampler declaration");
            return new RuntimeNativeTexturePlan(semantic, 2,
                "UNFULFILLED exact original Unity " + sourceVersion + " unity_NHxRoughness BRDF lookup at t"
                + slot.ToString(CultureInfo.InvariantCulture) + "/s" + sampler.ToString(CultureInfo.InvariantCulture)
                + ". Retain the original Texture2D contents, resource view/encoding, mip chain, sampler, sampled channels, coordinates and compiled decode/arithmetic. "
                + "This is a shared lookup for MONO and SPI; no screen coordinates, eye slices or Texture2DArray are inferred. "
                + "Preserve native/material/renderer override precedence, draw assignment and resource lifetime. A current engine texture's matching name or descriptor does not prove the original contents or encoding. "
                + "No analytic BRDF, URP lookup, generated approximation, gamma change, white/black default, guessed format, native producer or runtime admission is supplied.");
        }
    }
}
