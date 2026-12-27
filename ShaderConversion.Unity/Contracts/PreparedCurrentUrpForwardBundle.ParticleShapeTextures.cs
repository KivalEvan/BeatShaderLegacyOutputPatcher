using System;
using System.Linq;
using System.Threading;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        /// <summary>Declared source/private particle texture inputs and unfulfilled valid references; no native sampling qualification.</summary>
        public PreparedParticleShapeTextureInputs ParticleShapeTextureInputs { get; private set; }

        /// <summary>Retains the exact resource projection underlying this shader catalog and replays its pointers/storage/preloads.</summary>
        public PreparedCurrentUrpForwardBundle WithParticleShapeTextureInputs(PreparedParticleShapeTextureInputs inputs,
            CancellationToken cancellationToken = default)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            if ((ShaderCatalog.InputOutputSha256 == null ? !ReferenceEquals(OriginalConversion, inputs.Conversion)
                    : ShaderCatalog.InputOutputSha256 != inputs.Conversion.OutputSha256)
                || OriginalConversion.SourceSha256 != inputs.Conversion.SourceSha256
                || !OriginalConversion.Shaders.SequenceEqual(inputs.Conversion.Shaders))
                throw new ArgumentException("Particle input projection does not underlie this exact complete shader catalog.", nameof(inputs));
            if (inputs.Textures.Count != 0) inputs.ValidateArchive(archive.LegacyBytes, cancellationToken);
            var result = (PreparedCurrentUrpForwardBundle)MemberwiseClone();
            result.ParticleShapeTextureInputs = inputs;
            return result;
        }
    }
}
