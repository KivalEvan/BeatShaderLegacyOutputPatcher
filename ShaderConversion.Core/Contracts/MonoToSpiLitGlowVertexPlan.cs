using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable source bindings for the bounded SM4 MONO camera/object/VP vertex layout.</summary>
    /// <remarks>
    /// The caller proves original Float32 metadata and envelope agreement: camera xyz at byte64 in cb0/144,
    /// ObjectToWorld at0 and WorldToObject at64 in cb1/176, and VP at272 in cb2/368. None is an array.
    /// Exact observed masks are cb0 row4=7; cb1 rows0..3=15 and rows4..6=7; cb2 rows17..20=15.
    /// All other masks are zero. Complete native words, source ownership and draw lifetime remain required.
    /// This plan supplies no camera/matrix values, paired-eye draw, native binding or runtime admission.
    /// </remarks>
    public sealed class MonoToSpiLitGlowVertexPlan
    {
        /// <summary>Copies original descriptors. Conversion validates all slots, sizes and exact masks.</summary>
        /// <param name="buffers">Original complete metadata sizes in sixteen-byte rows and readable component masks.</param>
        /// <exception cref="ArgumentNullException">The collection is null.</exception>
        public MonoToSpiLitGlowVertexPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied source descriptors; immutable descriptors are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
