using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact UnityShaderVariables.cginc layouts; the producer remains an original draw obligation.
    internal sealed class LegacyLightingLayoutProfile
    {
        private static readonly RuntimeBufferParameter[] SourceFields =
        {
            Vector("_WorldSpaceLightPos0", 0), Vector("_LightPositionRange", 16), Vector("_LightProjectionParams", 32),
            Vector("unity_4LightPosX0", 48), Vector("unity_4LightPosY0", 64), Vector("unity_4LightPosZ0", 80), Vector("unity_4LightAtten0", 96),
            Vector("unity_LightColor", 112, 8), Vector("unity_LightPosition", 240, 8),
            Vector("unity_LightAtten", 368, 8), Vector("unity_SpotDirection", 496, 8),
            Vector("unity_SHAr", 624), Vector("unity_SHAg", 640), Vector("unity_SHAb", 656),
            Vector("unity_SHBr", 672), Vector("unity_SHBg", 688), Vector("unity_SHBb", 704), Vector("unity_SHC", 720),
            Vector("unity_OcclusionMaskSelector", 736), Vector("unity_ProbesOcclusion", 752)
        };

        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly string sourceVersion;

        private LegacyLightingLayoutProfile(string version, uint signature, List<RuntimeBufferParameter> fields, int[] masks)
        {
            sourceVersion = version;
            // A semantic-set key keeps different sparse declarations from overwriting one report entry.
            var versionAlias = version == "2018.1.6f1" ? "2018_1_" : version == "2019.3.15f1" ? "2019_3_"
                : version.Replace(".", "_").Replace("f1", "") + "_";
            var alias = "_ShaderConversion_LegacyLightingLayout" + versionAlias
                + signature.ToString("x5", CultureInfo.InvariantCulture) + "_768";
            Buffer = new RuntimeBufferPlan("UnityLighting", alias, 768, fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyLightingLayoutProducer", Buffer.BindingName,
                "UNFULFILLED Unity " + sourceVersion + " original renderer/camera/light/pass/draw UnityLighting producer. Copy the complete original 768-byte group to the reported draw-lifetime alias, preserving every original word, including undeclared fields, unread components, array entries and padding; do not zero unlisted bytes. "
                + "Preserve exact original Float32 light selection/order, direction/position/range/projection conventions, color/intensity/encoding, four-light attenuation, view-space light arrays, SH/probe selection/interpolation, occlusion weights and resource assignment. Preserve shared source SPS lighting values and source-eye/camera correspondence. "
                + "The layout and sparse read masks establish no replacement lighting model. Host UnityLighting, URP lights, reconstructed coefficients, normalization, gamma changes, zero/default values and inferred per-eye data are not equivalent producers. Original instructions, material/native overrides, resources, pass selection, attachments and timing remain independent obligations. No runtime producer, validator, rendering service or admission is supplied; reject runtime registration until every obligation is fulfilled.", subshader, pass);

        internal static LegacyLightingLayoutProfile Create(AssetTypeValueField buffer, string version,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(name(Number(buffer, "m_NameIndex")) == "UnityLighting" && Number(buffer, "m_Size") == 768
                && Items(buffer, "m_MatrixParams").Count == 0 && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0,
                "Unsupported original UnityLighting size, matrix or structured field");
            var vectors = Items(buffer, "m_VectorParams");
            Require(vectors.Count > 0, "Original UnityLighting layout has no declared fields");
            RequireValid(vectors.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == vectors.Count,
                "Duplicate original UnityLighting field");
            var fields = new List<RuntimeBufferParameter>();
            var masks = new int[48];
            uint signature = 0;
            foreach (var parameter in vectors)
            {
                var semantic = name(Number(parameter, "m_NameIndex"));
                var index = System.Array.FindIndex(SourceFields, field => field.Semantic == semantic);
                Require(index >= 0, "Unsupported original UnityLighting field: " + semantic);
                var field = SourceFields[index];
                Require(Number(parameter, "m_Index") == field.ByteOffset && Number(parameter, "m_Type") == (int)field.NumericType
                    && Number(parameter, "m_Dim") == field.ComponentCount && Number(parameter, "m_ArraySize") == field.ArrayCount,
                    "Original UnityLighting field differs from its exact Float32 layout: " + semantic);
                Require(!properties.ContainsKey(semantic), "Original UnityLighting field cannot shadow an authored material property: " + semantic);
                fields.Add(field);
                signature |= 1u << index;
                for (int element = 0; element < Math.Max(1, field.ArrayCount); element++) masks[field.ByteOffset / 16 + element] = 15;
            }
            return new LegacyLightingLayoutProfile(version, signature, fields.OrderBy(field => field.ByteOffset).ToList(), masks);
        }

        private static RuntimeBufferParameter Vector(string semantic, int offset, int arrayCount = 0)
            => new RuntimeBufferParameter(semantic, offset, 4, arrayCount: arrayCount);
    }
}
