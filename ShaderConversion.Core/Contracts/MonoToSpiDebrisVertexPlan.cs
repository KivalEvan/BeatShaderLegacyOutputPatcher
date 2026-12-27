using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original bindings for the bounded material-UV, object and VP Debris vertex layout.</summary>
    /// <remarks>
    /// The caller proves the original Float32 metadata and envelope: material cb0/112 with _MainTex_ST vec4 at byte48,
    /// UnityPerDraw cb1/176 with ObjectToWorld at byte0, and UnityPerFrame cb2/368 with VP at byte272. All fields are
    /// non-array. Only the material row3 and four full rows of each matrix are readable; other bytes stay preserved.
    /// This plan supplies no native draw, material values, selection or delivery. Instances are immutable and shareable.
    /// </remarks>
    public sealed class MonoToSpiDebrisVertexPlan
    {
        /// <summary>Copies the source descriptors; conversion verifies their exact slots, full sizes and readable masks.</summary>
        /// <param name="buffers">Original metadata sizes and readable masks, measured in sixteen-byte float4 rows.</param>
        /// <exception cref="ArgumentNullException">The buffer collection is null.</exception>
        public MonoToSpiDebrisVertexPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied original descriptors. Individual immutable descriptors are shared with the caller.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
