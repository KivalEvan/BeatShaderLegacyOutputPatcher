using System;
using System.Linq;

namespace ShaderConversion.Unity
{
    /// <summary>Reversible private texture-property exposure for an exactly certified optional AudioLink source.</summary>
    /// <remarks>Source Shaders, Materials, programs, scheduling and original requirements remain unchanged.</remarks>
    public sealed class PreviewOptionalAudioTexturePropertyArtifact
    {
        private readonly byte[] bytes;
        private PreviewOptionalAudioTexturePropertyArtifact(PreviewNamedGlobalTexturePropertyArtifact projection,
            PreviewNamedGlobalTexturePropertyReceipt receipt)
        { bytes = projection.CopyBytes(); Receipt = receipt; }
        /// <summary>Exact source/private Shader and unchanged stored Material lineage.</summary>
        public PreviewNamedGlobalTexturePropertyReceipt Receipt { get; }
        /// <summary>Returns independent bytes containing the original objects and the appended private Shader.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();

        /// <summary>Adds only a hidden AudioLink Texture2D property and private integrity names.</summary>
        public static PreviewOptionalAudioTexturePropertyArtifact Create(byte[] convertedBytes, ShaderConversionReport report)
        {
            if (convertedBytes == null || report == null) throw new ArgumentNullException();
            var projection = PreviewNamedGlobalTexturePropertyArtifact.Create(convertedBytes, convertedBytes, new[] { report }, includeOptionalAudio: true);
            var receipt = projection.Receipts.SingleOrDefault();
            if (receipt?.IsOptionalAudio != true)
                throw new NotSupportedException("Optional AudioLink property requires its exact sole-camera Float32 source and stored absence proof.");
            return new PreviewOptionalAudioTexturePropertyArtifact(projection, receipt);
        }
    }
}
