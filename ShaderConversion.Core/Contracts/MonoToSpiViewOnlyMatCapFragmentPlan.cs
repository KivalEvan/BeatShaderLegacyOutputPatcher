using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Closed original SM4 view-only MatCap pixel layouts.</summary>
    public enum MonoToSpiViewOnlyMatCapKind
    {
        /// <summary>Color.xyz and emission scalar, with one original ordinary Texture2D.</summary>
        Emission,
        /// <summary>The original grayscale selector consumes Color.xyzw and emission scalar.</summary>
        EmissionGrayscale,
        /// <summary>Color.xyz and glow scalar, with the original TEXCOORD0 producer link.</summary>
        Glow,
        /// <summary>Original texture transform, Color.xyz, brightness and glow material fields.</summary>
        Brightness
    }

    /// <summary>Immutable complete original material/view bindings; no native producer is supplied.</summary>
    public sealed class MonoToSpiViewOnlyMatCapFragmentPlan
    {
        /// <summary>Copies source descriptors; conversion independently verifies exact complete lengths and masks.</summary>
        /// <param name="kind">One measured original pixel layout and selector.</param>
        /// <param name="buffers">Complete original buffers in sixteen-byte rows; immutable descriptors are shared.</param>
        /// <exception cref="ArgumentOutOfRangeException">Kind is not a measured layout.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiViewOnlyMatCapFragmentPlan(MonoToSpiViewOnlyMatCapKind kind, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (!Enum.IsDefined(typeof(MonoToSpiViewOnlyMatCapKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            Kind = kind;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Exact original pixel layout and selector.</summary>
        public MonoToSpiViewOnlyMatCapKind Kind { get; }
        /// <summary>Copied complete original buffer descriptors.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
    }
}
