using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal enum PreviewNativeParticleStreamLayout
    {
        Unmapped,
        Canonical,
        PositionColorUv,
        Uv2,
        Flipbook
    }

    internal static class PreviewNativeParticleStreams
    {
        internal static PreviewNativeParticleStreamLayout Classify(IReadOnlyList<ParticleSystemVertexStream> streams)
        {
            var canonical = streams.Contains(ParticleSystemVertexStream.Tangent)
                ? new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal, ParticleSystemVertexStream.Tangent, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV }
                : new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV };
            if (streams.SequenceEqual(canonical)) return PreviewNativeParticleStreamLayout.Canonical;
            if (streams.SequenceEqual(new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV }))
                return PreviewNativeParticleStreamLayout.PositionColorUv;
            if (streams.SequenceEqual(new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Normal,
                ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV, ParticleSystemVertexStream.UV2 }))
                return PreviewNativeParticleStreamLayout.Uv2;
            if (streams.SequenceEqual(new[] { ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV, ParticleSystemVertexStream.UV2, ParticleSystemVertexStream.AnimBlend }))
                return PreviewNativeParticleStreamLayout.Flipbook;
            return PreviewNativeParticleStreamLayout.Unmapped;
        }
    }
}
