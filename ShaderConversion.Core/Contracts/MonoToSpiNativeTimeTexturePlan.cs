using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original bindings for two closed SM4 native-time texture layouts.</summary>
    /// <remarks>Draw176 cb0 contains ObjectToWorld at0; Frame368 cb1 contains VP at272.
    /// The fragment preserves material128 and native Time144. This descriptor supplies
    /// no clock, material override, native draw service or runtime admission.</remarks>
    public sealed class MonoToSpiNativeTimeTexturePlan
    {
        /// <summary>Copies original vertex descriptors for source validation and conversion.</summary>
        /// <param name="buffers">Complete original slots, sizes and exact component read masks.</param>
        /// <param name="preservesVertexColor">True for the three-texture layout with a full COLOR
        /// vertex producer and an unused fragment COLOR signature; false for the two-texture
        /// layout with an unused vertex COLOR signature and no fragment COLOR signature.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiNativeTimeTexturePlan(IEnumerable<ConstantBufferSlot> buffers, bool preservesVertexColor)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            PreservesVertexColor = preservesVertexColor;
        }

        /// <summary>Copied immutable original buffer descriptors, in sixteen-byte rows.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Whether the original vertex executes a full COLOR producer, independently of fragment consumption.</summary>
        public bool PreservesVertexColor { get; }
        /// <summary>Unchanged original native per-draw slot.</summary>
        public int ObjectToWorldBuffer => 0;
        /// <summary>Original frame slot repurposed for the native stereo VP buffer.</summary>
        public int ViewProjectionBuffer => 1;
    }
}
