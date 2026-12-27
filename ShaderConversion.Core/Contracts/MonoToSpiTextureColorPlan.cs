using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original bindings for the closed SM4 texture/color vertex layout.</summary>
    /// <remarks>Material cb0/64 retains MainTex_ST at32; Draw176 cb1 retains ObjectToWorld at0;
    /// Frame368 cb2 retains VP at272. The separate fragment retains material64 Color at48 and
    /// ordinary Texture2D t0/s0. This descriptor supplies no native values or runtime admission.</remarks>
    public sealed class MonoToSpiTextureColorPlan
    {
        /// <summary>Copies the descriptors; conversion checks exact slots, sizes and component masks.</summary>
        /// <param name="buffers">Complete original vertex descriptors, including unread words and padding.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiTextureColorPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied immutable descriptors; masks use sixteen-byte rows.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
