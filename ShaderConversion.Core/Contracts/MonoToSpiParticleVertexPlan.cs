using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable source bindings for the bounded plain/soft MONO particle vertex layouts.</summary>
    /// <remarks>
    /// The caller must prove original semantic names, Float32 types, non-array fields and offsets against metadata and envelopes.
    /// Both layouts have material cb0/96 bytes (_Color at 32, _MainTex_ST at 64), UnityPerDraw/176 bytes
    /// (unity_ObjectToWorld at 0), and UnityPerFrame/368 bytes (unity_MatrixVP at 272).
    /// The soft layout also has cb1 UnityPerCamera/144 bytes (_ProjectionParams at 80) and unity_MatrixV at frame byte 144.
    /// Only projection x and the four V-column z components are readable in the soft plan. All other native words remain preserved.
    /// This descriptor neither supplies native values nor qualifies a fragment, stage link, draw, or depth resource.
    /// Instances and their immutable buffer descriptors are safe to share between concurrent conversions.
    /// </remarks>
    public sealed class MonoToSpiParticleVertexPlan
    {
        /// <summary>Copies the buffer collection. ConvertParticle validates its exact sizes, slots and readable masks.</summary>
        /// <param name="buffers">Original metadata sizes and component masks in 16-byte float4 rows. Descriptor instances are immutable and shared.</param>
        /// <param name="softParticles">False fixes object/frame slots at 1/2. True fixes them at 2/3 and requires camera slot 1.</param>
        /// <exception cref="ArgumentNullException">The collection is null.</exception>
        public MonoToSpiParticleVertexPlan(IEnumerable<ConstantBufferSlot> buffers, bool softParticles)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            SoftParticles = softParticles;
        }
        /// <summary>Copied source descriptors, including full metadata sizes rather than shorter declaration prefixes.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Whether the source has the measured camera group and additional V.z reads.</summary>
        public bool SoftParticles { get; }
        /// <summary>Preserved original UnityPerDraw register, 1 for plain or 2 for soft.</summary>
        public int ObjectToWorldBuffer => SoftParticles ? 2 : 1;
        /// <summary>Original UnityPerFrame register, 2 for plain or 3 for soft, repurposed as UnityStereoViewBuffer.</summary>
        public int ViewProjectionBuffer => SoftParticles ? 3 : 2;
    }
}
