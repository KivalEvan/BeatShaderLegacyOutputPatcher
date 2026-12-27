using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The authored Float controls compile to Bool32/Int32. Keep their native group
    // intact; neither the source metadata nor its defaults authorize CPU coercion.
    internal static class LegacyPanoramicMaterialProfile
    {
        internal const string RequirementKind = "OriginalPanoramicMaterial";
        internal static RuntimeNativeBufferPlan CreateIfPresent(AssetTypeValueField group, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, byte[] program)
        {
            if (name(Number(group, "m_NameIndex")) != "$Globals" || !Items(group, "m_VectorParams").Any(field =>
                name(Number(field, "m_NameIndex")) == "_MirrorOnBack" || name(Number(field, "m_NameIndex")) == "_MainTex_HDR")) return null;
            Require(version == "2018.1.6f1" && !cubemap && (stage == 0 || stage == 1)
                && Number(group, "m_Size") == 112 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0, "Unqualified panoramic native Globals112 layout");
            var expectedProperties = new Dictionary<string, long>(StringComparer.Ordinal)
            { ["_Tint"] = 0, ["_Exposure"] = 3, ["_Rotation"] = 3, ["_MainTex"] = 4,
                ["_Mapping"] = 2, ["_ImageType"] = 2, ["_MirrorOnBack"] = 2, ["_Layout"] = 2 };
            Require(properties.Count == expectedProperties.Count && expectedProperties.All(p =>
                properties.TryGetValue(p.Key, out var value) && Number(value, "m_Type") == p.Value)
                && Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2,
                "Panoramic Globals112 requires its exact authored property types");
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && !Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Unqualified panoramic source pass");
            Require(Items(record, "m_KeywordIndices").Select(k => name(Number(k))).SequenceEqual(
                    stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : System.Array.Empty<string>())
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 1
                && Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0
                && Items(record, "m_Samplers").Count == 0, "Unqualified panoramic source selector or resources");
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            Require(bindings.Length == 1 && Number(bindings[0], "m_Index") == 0, "Panoramic Globals112 requires its original slot0");
            if (stage == 1)
            {
                Require(Items(record, "m_TextureParams").Count == 0, "Panoramic vertex profile has no texture input");
                var raw = LegacyPanoramicToggleProfile.Read(group, record, name, properties, program);
                return new RuntimeNativeBufferPlan(raw.SourceBufferName, raw.ByteSize,
                    raw.Members.Select(member => new RuntimeNativeBufferMember(member.Parameter, true, null)).ToList().AsReadOnly());
            }
            var vectors = Items(group, "m_VectorParams");
            var fields = new[] { new RuntimeBufferParameter("_MainTex_HDR", 48, 4),
                new RuntimeBufferParameter("_Tint", 64, 4), new RuntimeBufferParameter("_Exposure", 80, 1) };
            Require(Items(record, "m_ConstantBuffers").Count == 1 && vectors.Count == fields.Length
                && fields.All(field => vectors.Count(v => name(Number(v, "m_NameIndex")) == field.Semantic
                    && Number(v, "m_Index") == field.ByteOffset && Number(v, "m_Dim") == field.ComponentCount
                    && Number(v, "m_Type") == 0 && Number(v, "m_ArraySize") == 0) == 1),
                "Unqualified panoramic fragment Globals112 packing");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == "_MainTex"
                && Number(textures[0], "m_Dim") == 2 && Number(textures[0], "m_Index") == 0
                && Number(textures[0], "m_SamplerIndex") == 0 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Panoramic HDR requires the original Texture2D t0/s0 association");
            return new RuntimeNativeBufferPlan("$Globals", 112, fields.Select(field => new RuntimeNativeBufferMember(field,
                field.Semantic != "_MainTex_HDR", field.Semantic == "_MainTex_HDR" ? Detail : null)).ToList().AsReadOnly());
        }

        internal const string Detail = "UNFULFILLED original Unity2018.1 panoramic whole native Globals112 group. Preserve authored Float property/default/renderer resolution into the original Bool32 _MirrorOnBack88 and Int32 _ImageType92/_Layout96 words, all padding, and _MainTex_HDR Float32x4 at48 paired with the effective authored _MainTex Texture2D t0/s0. Retain the original MOVC, integer comparisons, eye-dependent image layout and sampled HDR decode arithmetic. Do not normalize Boolean words, cast Float values, infer decoder coefficients, substitute loose globals or replace this group. Original native source words, resource association and GPU delivery remain unfulfilled; this offline profile grants no runtime admission.";
    }
}
