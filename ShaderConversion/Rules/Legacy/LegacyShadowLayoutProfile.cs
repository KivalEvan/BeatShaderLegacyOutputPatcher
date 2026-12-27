using System;
using System.Collections.Generic;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact pinned UnityShaderVariables.cginc declarations; no producer is supplied.
    internal sealed class LegacyShadowLayoutProfile
    {
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly string original2018Values;
        private readonly string sourceVersion;

        private LegacyShadowLayoutProfile(string version)
        {
            sourceVersion = version;
            Buffer = new RuntimeBufferPlan("UnityShadows", "_ShaderConversion_LegacyShadowLayout2019_3_Bias_416", 416,
                System.Array.AsReadOnly(new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }), RuntimeBufferLifetime.Draw);
            var masks = new int[26];
            // UnityCG defines linear bias, near-clamp blend and normal offset in x/y/z only.
            masks[5] = 7;
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        private LegacyShadowLayoutProfile(bool bias, bool depth)
        {
            sourceVersion = "2018.1.6f1";
            var fields = bias
                ? new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }
                : depth ? new[] { new RuntimeBufferParameter("unity_WorldToShadow", 128, 4, matrixRows: 4, arrayCount: 4),
                    new RuntimeBufferParameter("_LightShadowData", 384, 4), new RuntimeBufferParameter("unity_ShadowFadeCenterAndType", 400, 4) }
                : new[] { new RuntimeBufferParameter("_LightShadowData", 384, 4), new RuntimeBufferParameter("unity_ShadowFadeCenterAndType", 400, 4) };
            Buffer = new RuntimeBufferPlan("UnityShadows", "_ShaderConversion_LegacyShadowLayout2018_1_6_" + (bias ? "Bias" : depth ? "DepthFade" : "Fade") + "_416", 416,
                System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw);
            var masks = new int[26];
            if (bias) masks[5] = 7;
            else { masks[24] = 13; masks[25] = 15; }
            if (depth) for (int row = 8; row < 12; row++) masks[row] = 15;
            ReadableMasks = System.Array.AsReadOnly(masks);
            original2018Values = bias
                ? "Preserve exact original Float32 unity_LightShadowBias.x linear/depth bias, .y near-clamp blend and .z normal offset already scaled by the original world-space texel size. The .w lane remains unread. "
                : "Preserve exact original Float32 _LightShadowData.x shadow-strength blending and .zw fade scale/add words, with .y preserved and unread; preserve unity_ShadowFadeCenterAndType.xyz native fade center and .w original distance-blend type. Preserve their unchanged source comparison, distance, interpolation, saturate and realtime/baked-occlusion arithmetic. ";
            if (depth) original2018Values += "Copy every original Float32 word of unity_WorldToShadow matrix4[4] at byte128. Only the first matrix's four static rows are readable in this qualified layout; retain all remaining elements and their exact original light/shadow-view/face/slice assignment without reconstruction. ";
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => original2018Values != null ? new ShaderRuntimeRequirement("LegacyShadowLayoutProducer", Buffer.BindingName,
                "UNFULFILLED Unity 2018.1.6f1 original renderer/light/shadow-view/face/slice/pass/draw UnityShadows producer. Copy the complete original 416-byte group to the reported draw-lifetime alias, preserving every original word, including undeclared fields, unread components, arrays, matrices and padding; do not zero unlisted bytes. "
                + original2018Values
                + "Preserve source values, native/material/renderer override precedence, light/pass/draw selection and source-eye/view correspondence, attachments, original depth conventions, resources, blend/depth state and scheduling. The qualified fields and read masks establish no replacement shadow model. Do not substitute host UnityShadows, URP bias/fade/settings, reconstructed shadow matrices, recomputed texel scales, normalized/sign-changed values, viewer-camera inputs or invented defaults. Original instructions, resources and pass selection remain independent obligations. No runtime producer, validator, shadow rendering service or admission is supplied; reject runtime registration until every obligation is fulfilled.", subshader, pass)
                : new ShaderRuntimeRequirement("LegacyShadowLayoutProducer", Buffer.BindingName,
                "UNFULFILLED Unity " + sourceVersion + " original renderer/light/shadow-view/face/slice/pass/draw UnityShadows producer. Copy the complete original 416-byte group to the reported draw-lifetime alias, preserving every original word, including undeclared fields, unread components, arrays, matrices and padding; do not zero unlisted bytes. "
                + "Preserve exact original Float32 unity_LightShadowBias.x linear/depth bias, .y near-clamp blend and .z normal offset already scaled by the original world-space texel size. The .w lane remains unread. Preserve the source values and their original arithmetic, light selection, shadow-view/camera/source-eye correspondence, destinations, attachment formats, depth conventions, face/slice selection, resource assignment and scheduling. "
                + "The layout and read masks establish no replacement shadow model. Host UnityShadows, URP bias/settings, recomputed texel scales, normalization, sign changes, zero/default values and viewer-camera inputs are not equivalent producers. Original instructions, material/native overrides, resources and pass selection remain independent obligations. No runtime producer, validator, shadow rendering service or admission is supplied; reject runtime registration until every obligation is fulfilled.", subshader, pass);

        internal static LegacyShadowLayoutProfile Create(AssetTypeValueField buffer, string version,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (version == "2018.1.6f1") return Create2018(buffer, name, properties);
            Require(version == "2019.3.15f1" || version == "2019.3.2f1", "UnityShadows bias layout lacks an exact source-version contract");
            Require(name(Number(buffer, "m_NameIndex")) == "UnityShadows" && Number(buffer, "m_Size") == 416
                && Items(buffer, "m_MatrixParams").Count == 0 && Items(buffer, "m_StructParams").Count == 0,
                "Unsupported original UnityShadows bias size, matrix or structured field");
            var vectors = Items(buffer, "m_VectorParams");
            Require(vectors.Count == 1, "Original UnityShadows bias layout requires exactly one declared field");
            var bias = vectors[0];
            Require(name(Number(bias, "m_NameIndex")) == "unity_LightShadowBias" && Number(bias, "m_Index") == 80
                && Number(bias, "m_Type") == (int)UnityShaderNumericType.Float32 && Number(bias, "m_Dim") == 4
                && Number(bias, "m_ArraySize") == 0,
                "Original UnityShadows bias field differs from its exact Float32 layout");
            Require(!properties.ContainsKey("unity_LightShadowBias"), "Original UnityShadows bias cannot shadow an authored material property");
            return new LegacyShadowLayoutProfile(version);
        }

        private static LegacyShadowLayoutProfile Create2018(AssetTypeValueField buffer,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(name(Number(buffer, "m_NameIndex")) == "UnityShadows" && Number(buffer, "m_Size") == 416
                && Items(buffer, "m_MatrixParams").Count <= 1 && Items(buffer, "m_StructParams").Count == 0,
                "Unsupported original 2018 UnityShadows size, matrix or structured field");
            var vectors = Items(buffer, "m_VectorParams");
            Require(vectors.Count == 1 || vectors.Count == 2, "Unqualified original 2018 UnityShadows complete field family");
            var matrices = Items(buffer, "m_MatrixParams");
            if (matrices.Count != 0)
            {
                var matrix = matrices[0];
                Require(vectors.Count == 2 && name(Number(matrix, "m_NameIndex")) == "unity_WorldToShadow"
                    && Number(matrix, "m_Index") == 128 && Number(matrix, "m_Type") == (int)UnityShaderNumericType.Float32
                    && Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_ArraySize") == 4,
                    "Original 2018 UnityShadows depth array differs from its exact Float32 layout");
                Require(!properties.ContainsKey("unity_WorldToShadow"), "Original 2018 UnityShadows depth array cannot shadow an authored material property");
            }
            if (vectors.Count == 1)
                Validate2018Vector(vectors[0], "unity_LightShadowBias", 80, name, properties);
            else
            {
                AssetTypeValueField data = null, fade = null;
                foreach (var vector in vectors)
                {
                    var semantic = name(Number(vector, "m_NameIndex"));
                    if (semantic == "_LightShadowData" && data == null) data = vector;
                    else if (semantic == "unity_ShadowFadeCenterAndType" && fade == null) fade = vector;
                    else Require(false, "Unqualified or duplicate original 2018 UnityShadows fade field");
                }
                Require(data != null && fade != null, "Original 2018 UnityShadows requires both exact fade fields");
                Validate2018Vector(data, "_LightShadowData", 384, name, properties);
                Validate2018Vector(fade, "unity_ShadowFadeCenterAndType", 400, name, properties);
            }
            return new LegacyShadowLayoutProfile(vectors.Count == 1, matrices.Count != 0);
        }

        private static void Validate2018Vector(AssetTypeValueField vector, string semantic, int offset,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(name(Number(vector, "m_NameIndex")) == semantic && Number(vector, "m_Index") == offset
                && Number(vector, "m_Type") == (int)UnityShaderNumericType.Float32 && Number(vector, "m_Dim") == 4
                && Number(vector, "m_ArraySize") == 0, "Original 2018 UnityShadows field differs from its exact Float32 layout: " + semantic);
            Require(!properties.ContainsKey(semantic), "Original 2018 UnityShadows cannot shadow an authored material property: " + semantic);
        }
    }
}
