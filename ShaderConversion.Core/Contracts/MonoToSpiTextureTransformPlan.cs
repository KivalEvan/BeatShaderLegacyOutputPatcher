using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original bindings for the bounded SM4 material texture-transform vertex layout.</summary>
    /// <remarks>Original slots are material cb0/48 bytes with Float32 texture transform at32, draw cb1/176 bytes with object matrix at0, and frame cb2/368 bytes with VP at272. This descriptor supplies no native draw values or runtime admission.</remarks>
    public sealed class MonoToSpiTextureTransformPlan
    {
        /// <summary>Copies the original descriptors; conversion validates exact slots, lengths and component masks.</summary>
        /// <param name="buffers">Complete original constant-buffer descriptors.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiTextureTransformPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied original buffer descriptors, with masks expressed in sixteen-byte rows.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
