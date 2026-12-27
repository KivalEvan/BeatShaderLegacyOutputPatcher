using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original vertex bindings for the bounded SM4 projection/native-time cohort.</summary>
    /// <remarks>Original slots are camera cb0/144 with Float32 projection vec4 at80, draw cb1/176 with ObjectToWorld at0, and frame cb2/368 with VP at272. Only projection.x and the four matrix rows are read. This descriptor supplies no native values, aliases or runtime admission.</remarks>
    public sealed class MonoToSpiProjectionNativeTimePlan
    {
        /// <summary>Copies the original descriptors; conversion validates exact slots, lengths and readable component masks.</summary>
        /// <param name="buffers">Complete original constant-buffer descriptors, with offsets expressed in sixteen-byte rows.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiProjectionNativeTimePlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied original descriptors; source native groups remain separate and retain all unread words and padding.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
