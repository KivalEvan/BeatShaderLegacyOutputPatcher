using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original buffer bindings for the bounded MONO MatCap pixel program.</summary>
    public sealed class MonoToSpiMatCapFragmentPlan
    {
        /// <summary>Original slots, sizes and readable component masks; copied during construction.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }

        /// <summary>Copies the original material and view-matrix bindings for later validation.</summary>
        /// <param name="buffers">Original complete slots and masks. Enumeration and nested masks must remain stable during this call.</param>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        /// <remarks>No native value, matrix derivation, resource ownership or runtime admission is supplied.</remarks>
        public MonoToSpiMatCapFragmentPlan(IEnumerable<ConstantBufferSlot> buffers)
        {
            if (buffers == null) throw new ArgumentNullException(nameof(buffers));
            Buffers = Array.AsReadOnly(buffers.Select(b => b == null ? null : new ConstantBufferSlot(b.Register, b.Rows, b.ReadableMasks)).ToArray());
        }
    }
}
