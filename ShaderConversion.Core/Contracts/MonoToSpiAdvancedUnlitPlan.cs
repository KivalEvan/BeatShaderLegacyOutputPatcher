using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>Immutable original bindings and static selectors for the closed two-pass SM4 advanced-unlit source.</summary>
    /// <remarks>Descriptors contain metadata sizes and component-read masks, never native values. The caller proves
    /// exact original properties, selectors, envelope bindings and complete owner state. Draw, SH/four-light values,
    /// unused light coordinates, material/time inputs and paired-eye delivery remain unfulfilled obligations.</remarks>
    public sealed class MonoToSpiAdvancedUnlitPlan
    {
        /// <summary>Copies source descriptors after validating the stage and static selector partition.</summary>
        /// <param name="stage">Fragment0 or vertex1.</param>
        /// <param name="pass">ForwardBase0 or ForwardAdd1.</param>
        /// <param name="light">Original DIRECTIONAL, POINT, SPOT, POINT_COOKIE or DIRECTIONAL_COOKIE selector.</param>
        /// <param name="lightProbe">Original ForwardBase LIGHTPROBE_SH selection.</param>
        /// <param name="vertexLights">Original vertex-only ForwardBase VERTEXLIGHT_ON selection.</param>
        /// <param name="gradient">Original local _GRADIENT_ON selection.</param>
        /// <param name="buffers">Full source buffers in sixteen-byte rows with four-byte component masks.</param>
        /// <exception cref="ArgumentOutOfRangeException">Stage, pass or selector partition is unsupported.</exception>
        /// <exception cref="ArgumentNullException">Buffers is null.</exception>
        public MonoToSpiAdvancedUnlitPlan(int stage, int pass, string light, bool lightProbe, bool vertexLights,
            bool gradient, IEnumerable<ConstantBufferSlot> buffers)
        {
            if (stage < 0 || stage > 1 || pass < 0 || pass > 1 ||
                !new[] { "DIRECTIONAL", "POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE" }.Contains(light)
                || pass == 0 && light != "DIRECTIONAL" || pass == 1 && (lightProbe || vertexLights)
                || stage == 0 && vertexLights) throw new ArgumentOutOfRangeException();
            Stage = stage; Pass = pass; Light = light; LightProbe = lightProbe; VertexLights = vertexLights; Gradient = gradient;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
        }
        /// <summary>Original fragment0 or vertex1.</summary>
        public int Stage { get; }
        /// <summary>Original ordered ForwardBase0 or ForwardAdd1.</summary>
        public int Pass { get; }
        /// <summary>Original static light selector; does not imply a native light resource.</summary>
        public string Light { get; }
        /// <summary>Original LIGHTPROBE_SH selector.</summary>
        public bool LightProbe { get; }
        /// <summary>Original vertex-only VERTEXLIGHT_ON selector.</summary>
        public bool VertexLights { get; }
        /// <summary>Original _GRADIENT_ON selector.</summary>
        public bool Gradient { get; }
        /// <summary>Copied original buffer descriptors; immutable descriptors are shared.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Original unchanged Draw176 slot, or -1 for fragment.</summary>
        public int DrawSlot => Stage == 0 ? -1 : Pass == 0 && (LightProbe || VertexLights) ? 2 : 1;
        /// <summary>Original Frame368 slot replaced by native Stereo1056, or -1 for fragment.</summary>
        public int FrameSlot => Stage == 0 ? -1 : DrawSlot + 1;
    }
}
