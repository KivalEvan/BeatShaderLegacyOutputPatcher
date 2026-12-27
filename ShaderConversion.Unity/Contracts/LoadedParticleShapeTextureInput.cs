using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Borrowed native source/private texture getters retained by the loaded bundle owner, not independently destroyed.</summary>
    public sealed class LoadedParticleShapeTextureInput
    {
        private readonly Texture2D original, copy;
        internal LoadedParticleShapeTextureInput(PreparedParticleShapeTextureInput prepared, Texture2D original, Texture2D copy)
        {
            if (!original || !copy || original == copy)
                throw new ArgumentException("Exact particle source/private preload addresses need distinct live Texture2D objects.");
            Prepared = prepared; this.original = original; this.copy = copy;
            OriginalTextureId = original.GetInstanceID(); PrivateTextureId = copy.GetInstanceID();
            OriginalReadable = original.isReadable; PrivateReadable = copy.isReadable;
            OriginalFormat = original.format.ToString(); PrivateFormat = copy.format.ToString();
            OriginalGraphicsFormat = original.graphicsFormat.ToString(); PrivateGraphicsFormat = copy.graphicsFormat.ToString();
            OriginalDataSrgb = original.isDataSRGB; PrivateDataSrgb = copy.isDataSRGB;
            bool matching = original.width == prepared.Width && original.height == prepared.Height
                && copy.width == prepared.Width && copy.height == prepared.Height
                && original.mipmapCount == prepared.Mips.Count && copy.mipmapCount == prepared.Mips.Count
                && original.format == copy.format && original.graphicsFormat == copy.graphicsFormat
                && original.isDataSRGB == copy.isDataSRGB && original.filterMode == copy.filterMode
                && original.wrapModeU == copy.wrapModeU && original.wrapModeV == copy.wrapModeV && original.wrapModeW == copy.wrapModeW
                && original.anisoLevel == copy.anisoLevel && original.mipMapBias.Equals(copy.mipMapBias);
            if (!matching || OriginalReadable || !PrivateReadable)
                UnfulfilledReason = "Native particle texture storage/getters do not yet fulfill the declared original/private readability input.";
        }
        /// <summary>Serialized receipt linking the two texture addresses and their expected storage.</summary>
        public PreparedParticleShapeTextureInput Prepared { get; }
        /// <summary>Unity instance ID captured from the loaded original Texture2D.</summary>
        public int OriginalTextureId { get; }
        /// <summary>Unity instance ID captured from the loaded private Texture2D.</summary>
        public int PrivateTextureId { get; }
        /// <summary>Readability reported by the original Texture2D at binding.</summary>
        public bool OriginalReadable { get; }
        /// <summary>Readability reported by the private Texture2D at binding.</summary>
        public bool PrivateReadable { get; }
        /// <summary>Name of the original Texture2D's Unity texture format at binding.</summary>
        public string OriginalFormat { get; }
        /// <summary>Name of the private Texture2D's Unity texture format at binding.</summary>
        public string PrivateFormat { get; }
        /// <summary>Name of the original Texture2D's graphics format at binding.</summary>
        public string OriginalGraphicsFormat { get; }
        /// <summary>Name of the private Texture2D's graphics format at binding.</summary>
        public string PrivateGraphicsFormat { get; }
        /// <summary>Whether the original texture reported sRGB data at binding.</summary>
        public bool OriginalDataSrgb { get; }
        /// <summary>Whether the private texture reported sRGB data at binding.</summary>
        public bool PrivateDataSrgb { get; }
        /// <summary>Reason the loaded getter or readability checks failed, or null when they agreed.</summary>
        public string UnfulfilledReason { get; }
        /// <summary>Always false. Binding texture getters leaves native particle sampling unverified.</summary>
        public bool NativeParticleSamplingQualified => false;

        /// <summary>Binds every exact source/private getter without requiring a shader runtime owner.</summary>
        /// <remarks>Inputs and textures remain owned by their loaded AssetBundle. This does not qualify native particle sampling.</remarks>
        public static IReadOnlyList<LoadedParticleShapeTextureInput> Bind(PreparedParticleShapeTextureInputs prepared,
            IReadOnlyDictionary<string, Texture2D> textures)
        {
            if (textures == null) throw new ArgumentNullException(nameof(textures));
            var inputs = prepared?.Textures ?? Array.Empty<PreparedParticleShapeTextureInput>();
            if (textures.Count != checked(inputs.Count * 2))
                throw new ArgumentException("Resolve every exact original/private particle texture preload before loading a prefab.", nameof(textures));
            var loaded = new List<LoadedParticleShapeTextureInput>();
            foreach (var input in inputs)
            {
                if (!textures.TryGetValue(input.OriginalAddress.AssetAddress, out var original)
                    || !textures.TryGetValue(input.PrivateAddress.AssetAddress, out var copy))
                    throw new ArgumentException("An exact particle texture preload getter is missing.", nameof(textures));
                loaded.Add(new LoadedParticleShapeTextureInput(input, original, copy));
            }
            return loaded.AsReadOnly();
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        /// <summary>Bundle-owned preloaded particle inputs; readable getters do not certify native CPU sampling or pixels.</summary>
        public IReadOnlyList<LoadedParticleShapeTextureInput> ParticleShapeTextureInputs { get; private set; }
            = Array.AsReadOnly(Array.Empty<LoadedParticleShapeTextureInput>());

        private void BindParticleShapeTextureInputs(PreparedCurrentUrpForwardBundle prepared,
            IReadOnlyDictionary<string, Texture2D> textures)
        {
            ParticleShapeTextureInputs = LoadedParticleShapeTextureInput.Bind(prepared.ParticleShapeTextureInputs, textures);
        }
    }
}
