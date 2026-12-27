using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable source bindings for the bounded SM4 MONO surface vertex or fragment layout.</summary>
    /// <remarks>
    /// The caller must independently prove semantic names, Float32 fields, original metadata/envelope agreement,
    /// complete stage selectors and actual producer links. Vertex source groups are cb0 UnityPerDraw/176 bytes
    /// (object-to-world at0, world-to-object at64) and cb1 UnityPerFrame/368 (VP at272).
    /// Fragment groups are cb0 $Globals/48 (texture transform at32), cb1 UnityPerCamera/144 (time at0, camera xyz at64),
    /// and cb2 Props/32 (color at0, scalars at16/20/24). Full native words, padding and ownership remain required.
    /// This plan supplies no values, resource producer, resolver, native binding or runtime admission.
    /// Vertex masks are cb0 rows0..3=15, rows4..6=7; cb1 rows17..20=15. Fragment masks are cb0 row2=15;
    /// cb1 row0=2 and row4=7; cb2 rows0..1=7. All other row masks are zero, including unread declared fields.
    /// Masks use x/y/z/w bits1/2/4/8. Complete buffer lengths are11/23 rows for vertex and3/9/2 for fragment.
    /// </remarks>
    public sealed class MonoToSpiSurfacePlan
    {
        /// <summary>Copies the buffer collection after validating the stage. Conversion checks the complete bounded layout.</summary>
        /// <param name="stage">Zero for fragment or one for vertex.</param>
        /// <param name="buffers">Original complete metadata sizes in16-byte rows and exact readable component masks. Immutable descriptors are shared.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is outside0..1, checked before the collection.</exception>
        /// <exception cref="ArgumentNullException">The collection is null.</exception>
        public MonoToSpiSurfacePlan(int stage, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }
        /// <summary>Original stage: fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Copied source descriptors. Masks identify four-byte components within sixteen-byte rows, never native values.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
