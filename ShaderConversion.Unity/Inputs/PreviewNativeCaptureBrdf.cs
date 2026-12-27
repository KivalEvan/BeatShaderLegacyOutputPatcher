using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // This engine-generated texture is not published by Shader.GetGlobalTexture in the pinned player.
    // Borrow its existing native object; the original shader still applies its original R-channel decode.
    internal static class PreviewNativeCaptureBrdf
    {
        // Descriptor values observed for the borrowed engine resource in the pinned player.
        private const int LookupWidthPixels = 256;
        private const int LookupHeightPixels = 64;
        private const int ObservedNativeHideFlags = 125;
        internal static Texture2D Borrow()
        {
            var candidates = Resources.FindObjectsOfTypeAll<Texture2D>().Where(texture => texture && texture.name == "UnityNHxRoughness").ToArray();
            if (candidates.Length != 1) throw new NotSupportedException("Capture BRDF requires one existing native UnityNHxRoughness texture; absent/duplicate resources cannot be substituted.");
            Validate(candidates[0]); return candidates[0];
        }
        internal static void Validate(Texture2D texture)
        {
            if (!texture || texture.name != "UnityNHxRoughness" || texture.dimension != TextureDimension.Tex2D
                || texture.width != LookupWidthPixels || texture.height != LookupHeightPixels || texture.mipmapCount != 1
                || texture.graphicsFormat != GraphicsFormat.R16_UNorm || texture.format != TextureFormat.R16
                || texture.filterMode != FilterMode.Bilinear || texture.wrapModeU != TextureWrapMode.Clamp || texture.wrapModeV != TextureWrapMode.Clamp
                || (int)texture.hideFlags != ObservedNativeHideFlags)
                throw new NotSupportedException("Native capture BRDF identity, lifetime or observed R16 texture contract changed; no generated/default LUT is supplied.");
        }
    }
}
