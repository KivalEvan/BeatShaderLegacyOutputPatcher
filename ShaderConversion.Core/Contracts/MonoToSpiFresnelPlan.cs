using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original bindings for the bounded SM4 MONO projection/normal/Fresnel layout.</summary>
    /// <remarks>
    /// The caller qualifies complete original metadata, selectors and paired envelopes. Vertex buffers are
    /// cb0 UnityPerCamera/144 (projection x at byte80), cb1 UnityPerDraw/176 (matrices at0/64), cb2 UnityPerFrame/368
    /// (VP at272). Fragment buffers are cb0 material $Globals/128 and cb1 UnityPerCamera/144 (time at0, camera xyz at64).
    /// Masks identify observed four-byte components within sixteen-byte rows, not supplied native values.
    /// Conversion preserves original words, resources and arithmetic; no producer, native delivery or admission is supplied.
    /// </remarks>
    public sealed class MonoToSpiFresnelPlan
    {
        /// <summary>Copies descriptors after validating the stage; conversion validates exact slots, lengths and masks.</summary>
        /// <param name="stage">Original fragment0 or vertex1.</param>
        /// <param name="buffers">Complete original buffer lengths and exact observed readable component masks.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is outside0..1.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiFresnelPlan(int stage, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Original fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Copied original descriptors; immutable descriptors are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
