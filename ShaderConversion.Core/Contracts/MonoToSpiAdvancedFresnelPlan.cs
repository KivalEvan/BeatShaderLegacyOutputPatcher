using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original bindings for the bounded SM4 advanced Fresnel stages.</summary>
    /// <remarks>Vertex slots are Camera144, Draw176 and Frame368 with V and VP. Fragment slots are Globals80,
    /// Camera144 and Props144. Masks describe observed four-byte reads within sixteen-byte rows; they do not
    /// supply native values. The caller qualifies complete source metadata, selectors, envelopes and paired programs.
    /// Native projection, time, draw, camera, matrices, resources and runtime admission remain unfulfilled.</remarks>
    public sealed class MonoToSpiAdvancedFresnelPlan
    {
        /// <summary>Copies descriptors after validating the stage; conversion validates exact slots, lengths and masks.</summary>
        /// <param name="stage">Original fragment0 or vertex1.</param>
        /// <param name="buffers">Complete original buffer lengths and observed readable component masks.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is outside0..1.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiAdvancedFresnelPlan(int stage, IEnumerable<ConstantBufferSlot> buffers)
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
