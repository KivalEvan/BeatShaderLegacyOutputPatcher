using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Closed original SM4 material/camera layouts, without native delivery or values.</summary>
    public enum MonoToSpiCameraSurfaceKind
    {
        /// <summary>Two animated ordinary Texture2D resources and the original128-byte Props group.</summary>
        Inverted,
        /// <summary>Animated displacement Texture2D and ordinary cubemap with original32-byte Props.</summary>
        Cubemap,
        /// <summary>Camera-dependent transparency with original32-byte Props and no resources/time.</summary>
        Transparency,
        /// <summary>Camera-dependent color/exponent in original64-byte Globals with no resources/time.</summary>
        Simple
    }

    /// <summary>Immutable bindings for one exact original camera-only surface fragment layout.</summary>
    public sealed class MonoToSpiCameraSurfaceFragmentPlan
    {
        /// <summary>Copies original descriptors; the converter verifies complete exact slots, lengths and masks.</summary>
        /// <param name="kind">One measured original layout; never a native value or delivery assertion.</param>
        /// <param name="buffers">Complete original buffers, in sixteen-byte rows; immutable descriptors are shared.</param>
        /// <exception cref="ArgumentOutOfRangeException">Kind is not a measured layout.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiCameraSurfaceFragmentPlan(MonoToSpiCameraSurfaceKind kind, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (!Enum.IsDefined(typeof(MonoToSpiCameraSurfaceKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            Kind = kind;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }

        /// <summary>Exact source material/camera layout.</summary>
        public MonoToSpiCameraSurfaceKind Kind { get; }
        /// <summary>Copied complete original buffer descriptors.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Original camera slot, retained with all native words after conversion.</summary>
        public int CameraBuffer => Kind == MonoToSpiCameraSurfaceKind.Transparency ? 0 : 1;
        /// <summary>Added native stereo camera slot; it supplies no values or binding service.</summary>
        public int StereoCameraBuffer => Kind == MonoToSpiCameraSurfaceKind.Inverted || Kind == MonoToSpiCameraSurfaceKind.Cubemap ? 3 : 2;
    }
}
