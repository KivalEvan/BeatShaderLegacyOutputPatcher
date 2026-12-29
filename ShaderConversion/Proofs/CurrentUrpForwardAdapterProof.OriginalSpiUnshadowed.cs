using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        private enum OriginalSpiCurrentInput { ScreenShadow, Unshadowed }
        private HashSet<Tuple<int, int>> originalSpiUnshadowedPairs;

        /// <summary>True only after complete original-SPI replay and its distinct unshadowed current-input migration.</summary>
        public bool UsesOriginalSpiUnshadowedInputs => originalSpiUnshadowedPairs != null;

        /// <summary>Creates an unshadowed current directional/SH derivative from an authentic original-SPI ForwardBase cohort.</summary>
        /// <remarks>Original programs, properties, other passes and source obligations remain retained. Actual shadows,
        /// additional lights, lightmaps, proxy-volume demand and source instance services remain unsupported.</remarks>
        public static CurrentUrpForwardAdapterProof CreateOriginalSpiUnshadowed(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex)
            => CreateOriginalSpiCore(converted, report, version, passIndex, OriginalSpiCurrentInput.Unshadowed);

        private static bool EligibleOriginalSpiUnshadowed(ISet<string> keys)
            => keys.Contains("DIRECTIONAL") && keys.Contains("LIGHTPROBE_SH") && keys.Contains("STEREO_INSTANCING_ON")
                && !keys.Any(UnsupportedOriginalSpiUnshadowedSelector);

        private static bool UnsupportedOriginalSpiUnshadowedSelector(string key)
        {
            string engine = key.TrimStart('_');
            return engine.StartsWith("SHADOWS_", StringComparison.Ordinal) || engine.StartsWith("MAIN_LIGHT_SHADOWS", StringComparison.Ordinal)
                || engine == "SCREEN_SPACE_SHADOWS" || engine == "LIGHT_COOKIES" || engine.EndsWith("_COOKIE", StringComparison.Ordinal)
                || engine.EndsWith("_COOKIES", StringComparison.Ordinal) || engine == "POINT" || engine == "SPOT"
                || engine == "VERTEXLIGHT_ON" || engine.IndexOf("LIGHTMAP", StringComparison.Ordinal) >= 0
                || engine == "INSTANCING_ON" || engine == "PROCEDURAL_INSTANCING_ON" || engine == "DOTS_INSTANCING_ON"
                || engine == "FOG_LINEAR" || engine == "FOG_EXP" || engine == "FOG_EXP2";
        }

        private static bool OriginalSpiUnshadowedSourceSupported(OriginalSpiSourceData source)
            => source.ArrayBoundsRepair == null && source.PairedMonoBufferViews.Count == 0
                && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                && source.Plan.StructuredBufferByteStride == 0 && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0);

        internal static void ReadOriginalSpiUnshadowedLayout(AssetTypeValueField record, int stage,
            OriginalSpiPipelineSourceLayout layout, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, string version, bool bloomFog)
        {
            ReadStructuralMaterialLighting(record, stage, layout, name, properties, version,
                new HashSet<string>(StringComparer.Ordinal), originalSpiSource: true, bloomFog: bloomFog);
        }
    }
}
