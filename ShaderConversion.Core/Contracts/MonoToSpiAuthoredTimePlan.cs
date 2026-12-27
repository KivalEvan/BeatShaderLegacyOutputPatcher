using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable complete original bindings for a closed authored material/native-time stage.</summary>
    /// <remarks>The caller qualifies the exact original2019.3.2f1 owner, material properties, selectors and envelope.
    /// No original material, time, draw matrix, texture producer or runtime admission is supplied.</remarks>
    public sealed class MonoToSpiAuthoredTimePlan
    {
        /// <summary>Copies the complete source buffer descriptors, including exact original component masks.</summary>
        /// <param name="stage">Fragment0 or vertex1.</param>
        /// <param name="buffers">Full source metadata sizes in sixteen-byte rows, ordered by original register.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is unsupported.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiAuthoredTimePlan(int stage, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }
        /// <summary>Original fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Copied complete descriptors; immutable descriptor objects are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
