using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Unity's existing LOD-dither volume is not exposed by Shader.GetGlobalTexture in the player.
    // Match the observed engine resource contract and borrow it without changing its pixels or sampler.
    internal static class PreviewNativeDitherMask
    {
        // Descriptor values observed for the borrowed engine resource in the pinned player.
        private const int WidthPixels = 4;
        private const int HeightPixels = 4;
        private const int DepthSlices = 16;
        private const int ObservedAlpha8GraphicsFormat = 54;
        private const int ObservedNativeHideFlags = 61;
        internal static Texture3D Borrow()
        {
            var candidates = Resources.FindObjectsOfTypeAll<Texture3D>()
                .Where(texture => texture && texture.name == "UnityDitherMask3D").ToArray();
            if (candidates.Length != 1)
                throw new NotSupportedException("Shadow dithering requires one existing UnityDitherMask3D resource; absent or ambiguous resources cannot be substituted.");
            Validate(candidates[0]);
            return candidates[0];
        }

        internal static void Validate(Texture3D texture)
        {
            if (!texture || texture.name != "UnityDitherMask3D" || texture.dimension != TextureDimension.Tex3D
                || texture.width != WidthPixels || texture.height != HeightPixels || texture.depth != DepthSlices || texture.mipmapCount != 1
                || texture.format != TextureFormat.Alpha8 || (int)texture.graphicsFormat != ObservedAlpha8GraphicsFormat
                || texture.filterMode != FilterMode.Point || texture.wrapModeU != TextureWrapMode.Repeat
                || texture.wrapModeV != TextureWrapMode.Repeat || texture.wrapModeW != TextureWrapMode.Repeat
                || (int)texture.hideFlags != ObservedNativeHideFlags)
                throw new NotSupportedException("The existing Unity dither volume changed its identity, lifetime or observed Alpha8 resource contract.");
        }
    }
}
