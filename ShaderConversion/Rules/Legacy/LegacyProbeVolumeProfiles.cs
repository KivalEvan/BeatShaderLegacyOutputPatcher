using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class LegacyProbeVolumeProfile
    {
        internal RuntimeNativeBufferPlan NativeBuffer { get; }
        internal IReadOnlyList<int> SourceReadableMasks { get; }
        internal LegacyProbeVolumeProfile(List<RuntimeBufferParameter> parameters)
        {
            var masks = new int[7];
            // Params.w is undocumented; SizeInv/Min.w are padding, not supplied values.
            foreach (var p in parameters)
                for (int row = 0; row < Math.Max(1, p.MatrixRows); row++)
                    masks[p.ByteOffset / 16 + row] = p.Semantic == "unity_ProbeVolumeParams" ? 7 : (1 << p.ComponentCount) - 1;
            SourceReadableMasks = System.Array.AsReadOnly(masks);
            NativeBuffer = new RuntimeNativeBufferPlan("UnityProbeVolume", 112,
                parameters.Select(p => new RuntimeNativeBufferMember(p, false,
                    "Preserved native LPPV data. Request LightProbeProxyVolume and OcclusionProbeProxyVolume on the actual renderer list; retain the engine's volume selection, enable state, transform, bounds and texel packing. APV is not equivalent; do not bind a replacement buffer."))
                    .ToList().AsReadOnly());
        }
    }

    // Current-player compiled metadata retains this exact legacy group. Stock URP
    // shaders do not declare it; native per-object LPPV requests are a separate route.
    internal static class LegacyProbeVolumeProfiles
    {
        internal static LegacyProbeVolumeProfile Create(AssetTypeValueField buffer, Func<long, string> name)
        {
            Require(name(Number(buffer, "m_NameIndex")) == "UnityProbeVolume" && Number(buffer, "m_Size") == 112
                && Items(buffer, "m_StructParams").Count == 0, "Unsupported legacy LPPV group");
            return Create(Items(buffer, "m_VectorParams").Select(p => Read(p, name, false))
                .Concat(Items(buffer, "m_MatrixParams").Select(p => Read(p, name, true))));
        }

        internal static LegacyProbeVolumeProfile Create(IEnumerable<RuntimeBufferParameter> parameters)
        {
            var fields = parameters.OrderBy(p => p.ByteOffset).ToList();
            Require(fields.Count > 0 && fields.Select(p => p.Semantic).Distinct(StringComparer.Ordinal).Count() == fields.Count,
                "Empty or duplicate legacy LPPV parameters");
            foreach (var p in fields)
            {
                int offset, width, rows;
                switch (p.Semantic)
                {
                    case "unity_ProbeVolumeParams": offset = 0; width = 4; rows = 0; break;
                    case "unity_ProbeVolumeWorldToObject": offset = 16; width = 4; rows = 4; break;
                    case "unity_ProbeVolumeSizeInv": offset = 80; width = 3; rows = 0; break;
                    case "unity_ProbeVolumeMin": offset = 96; width = 3; rows = 0; break;
                    default: throw new UnsupportedShaderException("Unproved native LPPV parameter: " + p.Semantic);
                }
                Require(p.ByteOffset == offset && p.ComponentCount == width && p.MatrixRows == rows && p.ArrayCount == 0
                    && p.NumericType == UnityShaderNumericType.Float32, "Legacy LPPV parameter differs from the exact ABI: " + p.Semantic);
            }
            return new LegacyProbeVolumeProfile(fields);
        }

        internal static RuntimeNativeTexturePlan Texture(string semantic, int dimension)
        {
            if (semantic != "unity_ProbeVolumeSH") return null;
            Require(dimension == 3, "Native LPPV must retain its original Texture3D dimension");
            return new RuntimeNativeTexturePlan(semantic, dimension,
                "Unity-native LPPV Texture3D, requested with LightProbeProxyVolume/OcclusionProbeProxyVolume per-object flags. Preserve the original ShR/ShG/ShB/Occlusion quarter-atlas packing and sampler. No APV texture, CPU-interpolated single probe, or synthetic default is equivalent. Native GPU resource delivery needs acceptance evidence.");
        }

        private static RuntimeBufferParameter Read(AssetTypeValueField p, Func<long, string> name, bool matrix)
            => new RuntimeBufferParameter(name(Number(p, "m_NameIndex")), checked((int)Number(p, "m_Index")),
                matrix ? 4 : checked((int)Number(p, "m_Dim")), matrix ? checked((int)Number(p, "m_RowCount")) : 0,
                checked((int)Number(p, "m_ArraySize")), (UnityShaderNumericType)Number(p, "m_Type"));
    }
}
