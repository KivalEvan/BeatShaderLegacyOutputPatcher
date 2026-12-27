using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original bindings for the closed static capture/reflection MONO source.</summary>
    /// <remarks>The caller qualifies the complete original2019.3.2f1 owner, capture, properties, selectors and bindings.
    /// This plan supplies no camera, matrix, material, reflection, SH, LPPV or capture producer and admits no runtime draw.</remarks>
    public sealed class MonoToSpiCapturedReflectionPlan
    {
        /// <summary>Copies the complete original buffer descriptors, including exact component masks.</summary>
        /// <param name="stage">Fragment0 or vertex1.</param>
        /// <param name="lightProbe">Original LIGHTPROBE_SH selector; it changes only the qualified fragment native inputs.</param>
        /// <param name="buffers">Source metadata sizes in sixteen-byte rows, ordered by native register.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage is unsupported.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiCapturedReflectionPlan(int stage, bool lightProbe, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage; LightProbe = lightProbe;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Original fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Original native probe selector, independent of any supplied values.</summary>
        public bool LightProbe { get; }
        /// <summary>Copied full original descriptors; immutable descriptor objects are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
