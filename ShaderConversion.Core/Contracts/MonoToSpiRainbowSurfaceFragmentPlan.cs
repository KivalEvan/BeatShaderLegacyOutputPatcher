using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Original bindings for the bounded SM4 MONO rainbow surface fragment.</summary>
    /// <remarks>
    /// Source cb0 UnityPerCamera/144 retains time at0 and camera.xyz at64. Source cb1 Props/48 retains
    /// the authored material values. Readable masks are cb0 row0=2,row4=7 and cb1 rows0=7,row1=7,row2=15;
    /// every other mask is zero. Rows contain16 bytes and mask bits1/2/4/8 identify x/y/z/w.
    /// The descriptor supplies no native values, resources, selection, producer or runtime admission.
    /// </remarks>
    public sealed class MonoToSpiRainbowSurfaceFragmentPlan
    {
        /// <summary>Copies complete original buffer descriptors; conversion validates exact slots, lengths and masks.</summary>
        /// <param name="buffers">Original constant-buffer descriptors. Immutable descriptors are shared.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiRainbowSurfaceFragmentPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Copied source descriptors, with complete native lengths expressed in sixteen-byte rows.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
