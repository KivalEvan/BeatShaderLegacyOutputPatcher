using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable bindings for a static SM4 vertex program stored with native stereo metadata.</summary>
    /// <remarks>The caller proves Draw176 at cb0 and native Stereo1088 at cb1. Actual source reads are
    /// object rows0..3 xyzw, inverse rows4..6 xyz, first-eye VP rows24..27 xyzw and camera row64 xyz.
    /// The original declares two native eyes but has no instance, eye or layer mechanics. Conversion adds
    /// those mechanics; this descriptor supplies no matrices, cameras, draw delivery or runtime admission.</remarks>
    public sealed class MonoToSpiStaticStereoCameraVertexPlan
    {
        /// <summary>Copies complete original slot sizes and exact compiled read masks.</summary>
        /// <param name="buffers">Descriptors in cb0, cb1 order; sizes and offsets use sixteen-byte rows.</param>
        /// <exception cref="ArgumentNullException">The collection is null.</exception>
        public MonoToSpiStaticStereoCameraVertexPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied original descriptors; immutable descriptors are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
