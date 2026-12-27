using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class LegacyShadowCasterProfile
    {
        // Closed Unity 2018.1.6 surface-shadow layouts retain their generated
        // deformation, normal bias and dither coverage; no shadow producer is supplied.
        private static LegacyShadowCasterProfile CreateSurfaceShadow(AssetTypeValueField record, int stage, bool stereo,
            bool cube, string version, string[] keywords, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                && Items(record, "m_Samplers").Count == 0
                && keywords.All(k => k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE" || k == "UNITY_SINGLE_PASS_STEREO"
                    || k == "UNITY_PASS_SHADOWCASTER" || k == "_CUSTOMCOLORS_ON"),
                "Unqualified original surface ShadowCaster tier, target, sampler or selector");
            var groups = Items(record, "m_ConstantBuffers");
            var globals = groups.SingleOrDefault(b => name(Number(b, "m_NameIndex")) == "$Globals");
            int materialSize = globals == null ? 0 : checked((int)Number(globals, "m_Size"));
            Require(stage == 1 ? materialSize == 0 || materialSize == 128 || materialSize == 144 || materialSize == 160
                : materialSize == 96 || materialSize == 128 || materialSize == 144 || materialSize == 160,
                "Unqualified original surface ShadowCaster material layout");
            if (keywords.Contains("_CUSTOMCOLORS_ON"))
                Require((materialSize == 128 || materialSize == 144 || materialSize == 160) && properties.TryGetValue("_CustomColors", out var customColors)
                    && (Number(customColors, "m_Type") == 2 || Number(customColors, "m_Type") == 3),
                    "Unqualified original surface-shadow custom-color selector");

            var result = new LegacyShadowCasterProfile(stereo, cube, version, false, false, surfaceShadow: true)
            {
                StereoViewProjection = stage == 1,
                StereoScaleOffset = stage == 1 && materialSize == 160,
                StereoCameraPosition = stage == 0 && materialSize == 96
            };
            var expectedNames = new List<string>();
            if (globals != null) expectedNames.Add("$Globals");
            if (stage == 1)
            {
                if (globals != null) expectedNames.Add("UnityPerCamera");
                expectedNames.AddRange(new[] { "UnityLighting", "UnityShadows", "UnityPerDraw", stereo ? "UnityStereoGlobals" : "UnityPerFrame" });
                if (stereo) expectedNames.Add("UnityStereoEyeIndex");
            }
            else if (materialSize == 96)
            {
                expectedNames.Add(stereo ? "UnityStereoGlobals" : "UnityPerCamera");
                if (stereo) expectedNames.Add("UnityStereoEyeIndex");
            }
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(expectedNames),
                "Unqualified original surface ShadowCaster buffer family or order");
            var bindings = Items(record, "m_ConstantBufferBindings");
            Require(bindings.Count == groups.Count, "Unqualified original surface ShadowCaster binding count");
            for (int index = 0; index < groups.Count; index++)
            {
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(groups[index], "m_NameIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == index,
                    "Unqualified original surface ShadowCaster slot");
            }

            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (stage == 0 ? 1 : 0), "Unqualified original surface-shadow resource count");
            if (stage == 0)
            {
                ValidateTexture(textures[0], "_DitherMaskLOD", 3, 0, name);
                Require(!properties.ContainsKey("_DitherMaskLOD"), "Original surface-shadow dither cannot shadow an authored texture");
                result.DitherTexture = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3,
                    "UNFULFILLED original Unity 2018.1.6f1 surface ShadowCaster dither Texture3D at t0/s0. Preserve the exact original 4x4x16 mask, content, alpha encoding, view, mip chain, ordinary sampler filtering/addressing and source shadow-draw assignment. Retain the compiled original alpha/coverage arithmetic, float3(vpos.xy*0.25, original coverage*0.9375) sample and discard, viewport/pixel phase, screen packing and shadow attachments. This is an alpha-discard mask, not a comparison shadow, screen/depth/camera resource. No generated pattern, host/default texture, reconstructed alpha, native delivery or runtime admission is supplied.");
            }

            foreach (var group in groups)
            {
                string source = name(Number(group, "m_NameIndex"));
                int size; RuntimeBufferParameter[] fields; string suffix = null;
                switch (source)
                {
                    case "$Globals":
                        size = materialSize;
                        fields = stage == 1
                            ? new[] { new RuntimeBufferParameter("_DistortionSpeed", 64, 1), new RuntimeBufferParameter("_Distortion", 68, 1) }
                            : materialSize == 96
                                ? new[] { new RuntimeBufferParameter("_Bleed", 80, 1), new RuntimeBufferParameter("_Glow", 84, 1) }
                                : new[] { new RuntimeBufferParameter("_Opacity", materialSize == 128 ? 116 : materialSize == 144 ? 132 : 152, 1) };
                        break;
                    case "UnityPerCamera":
                        size = stage == 0 || !stereo ? 144 : 128;
                        var cameraFields = new List<RuntimeBufferParameter>();
                        if (stage == 0) cameraFields.Add(new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3));
                        else
                        {
                            cameraFields.Add(new RuntimeBufferParameter("_Time", 0, 4));
                            if (materialSize == 160) cameraFields.Add(new RuntimeBufferParameter("_ProjectionParams", stereo ? 64 : 80, 4));
                        }
                        fields = cameraFields.ToArray(); suffix = stage == 0 ? "_Camera_144" : "_TimeProjection_" + size;
                        break;
                    case "UnityLighting":
                        size = 768; fields = new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }; suffix = "_Light_768"; break;
                    case "UnityShadows":
                        size = 416; fields = new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }; suffix = "_Bias_416"; break;
                    case "UnityPerDraw":
                        size = 160; fields = new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4),
                            new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }; break;
                    case "UnityPerFrame":
                        size = 368; fields = new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }; suffix = "_VP_368"; break;
                    case "UnityStereoGlobals":
                        size = 1088;
                        var stereoFields = new List<RuntimeBufferParameter>();
                        if (result.StereoViewProjection) stereoFields.Add(new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2));
                        if (result.StereoScaleOffset) stereoFields.Add(new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2));
                        if (result.StereoCameraPosition) stereoFields.Add(new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2));
                        fields = stereoFields.ToArray(); suffix = result.StereoViewProjection ? "_VP_1056" : "_Camera_1056"; break;
                    default:
                        size = 16; fields = new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }; break;
                }
                ValidateBuffer(group, size, fields, name);
                var readable = new int[size / 16];
                foreach (var field in fields)
                {
                    if (source == "$Globals")
                        Require(properties.TryGetValue(field.Semantic, out var property)
                            && (Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3),
                            "Original surface-shadow input must remain an authored scalar: " + field.Semantic);
                    else Require(!properties.ContainsKey(field.Semantic), "Original surface-shadow native input cannot shadow an authored property: " + field.Semantic);
                    int mask = field.Semantic == "_Time" ? 7 : field.Semantic == "_ProjectionParams" ? 1 : (1 << field.ComponentCount) - 1;
                    for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                        readable[field.ByteOffset / 16 + row] |= mask << (field.ByteOffset % 16 / 4);
                }
                if (source == "UnityShadows") readable[5] = cube ? 6 : 7;
                if (source == "UnityPerDraw") { readable[4] = readable[5] = readable[6] = 7; readable[7] = 0; }
                result.masks.Add(source, readable);
                if (suffix == null) continue;
                if (source == "UnityStereoGlobals")
                    fields = fields.Select(field => field.Semantic == "unity_StereoMatrixVP"
                        ? new RuntimeBufferParameter(field.Semantic, 512, 4, matrixRows: 4, arrayCount: 2)
                        : field.Semantic == "unity_StereoScaleOffset"
                            ? new RuntimeBufferParameter(field.Semantic, 0, 4, arrayCount: 2) : field).ToArray();
                result.Aliases.Add(source, new RuntimeBufferPlan(source, result.aliasPrefix + suffix,
                    source == "UnityStereoGlobals" ? 1056 : size, System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw));
            }
            return result;
        }
    }
}
