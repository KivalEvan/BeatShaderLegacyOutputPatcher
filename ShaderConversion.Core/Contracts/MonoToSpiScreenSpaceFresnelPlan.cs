using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original stage bindings for the closed static screen-coordinate Fresnel family.</summary>
    /// <remarks>Descriptors describe source sizes and reads, never native values. The owner profile must
    /// prove original selectors, properties, state and envelope bindings. Native projection orientation,
    /// V/VP and draw matrices, same-eye camera/VP and delivery remain unfulfilled.</remarks>
    public sealed class MonoToSpiScreenSpaceFresnelPlan
    {
        /// <summary>Copies the qualified original buffer descriptors.</summary>
        /// <param name="stage">Fragment0 or vertex1.</param>
        /// <param name="buffers">Complete source groups in sixteen-byte rows and component masks.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is unsupported.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiScreenSpaceFresnelPlan(int stage, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }
        /// <summary>Original fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Copied source buffer descriptors; immutable descriptors are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
