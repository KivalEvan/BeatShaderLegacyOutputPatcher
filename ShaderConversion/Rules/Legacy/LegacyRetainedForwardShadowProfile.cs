using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyRetainedForwardShadowProfile
    {
        internal static bool RequiresRetainedPass(AssetTypeValueField pass, ShaderSerializationSchema schema,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool ownPrograms)
        {
            if (schema == null || schema.IsPlayer || schema.EntrySize != 8 || schema.HasLocalKeywordArrays
                || !schema.SupportsEnvelope(201708220) && !schema.SupportsEnvelope(201802150)
                || properties.ContainsKey(LegacyForwardShadowResourceProfile.Semantic)) return false;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(tag => Text(tag, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && !modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)) return false;
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms")
                .Where(record => Items(record, "m_TextureParams").Any(texture => name(Number(texture, "m_NameIndex")) == LegacyForwardShadowResourceProfile.Semantic)).ToArray();
            // Preserve the source shadow service only when the pass cannot use
            // the established screen rewrite. This never authorizes a URP draw.
            if (ownPrograms && !schema.HasProceduralFlag && fragments.Any(record => ScreenWithoutBuffer(record, name))) return true;
            if (ownPrograms && fragments.Length == 0 && !schema.HasProceduralFlag
                && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                && Items(Field(pass, "progVertex"), "m_SubPrograms").Any(record => HasShadowBuffer(record, name))) return true;
            return fragments.Any(record => Items(record, "m_KeywordIndices").Select(key => name(Number(key)))
                .Any(keyword => !LegacyForwardShadowResourceProfile.IsHistoricalSourceSelector(keyword)
                    && LegacySourceToggleSelectors.IsDeclared(properties, keyword)));
        }

        private static bool HasShadowBuffer(AssetTypeValueField record, Func<long, string> name)
            => Items(record, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "UnityShadows");

        private static bool ScreenWithoutBuffer(AssetTypeValueField record, Func<long, string> name)
            => Items(record, "m_KeywordIndices").Any(k => name(Number(k)) == "SHADOWS_SCREEN")
                && !HasShadowBuffer(record, name)
                && !Items(record, "m_ConstantBufferBindings").Any(b => name(Number(b, "m_NameIndex")) == "UnityShadows");

        internal static void ValidateSourcePass(AssetTypeValueField pass, ShaderSerializationSchema schema,
            Func<int, int> envelopeVersion, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms")
                .Where(record => Items(record, "m_TextureParams").Any(texture => name(Number(texture, "m_NameIndex")) == LegacyForwardShadowResourceProfile.Semantic)).ToArray();
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !ShaderSerializationSchema.ProceduralInstancing(pass)
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .All(key => ShaderSerializationSchema.IsProgramStageEmpty(pass, key)),
                "Retained original forward shadows require a direct V/F source pass");
            if (fragments.Length == 0)
            {
                Require(!Field(pass, "m_HasInstancingVariant").AsBool, "Vertex-only shadow coordinates require a static pass");
                foreach (var record in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                {
                    if (!HasShadowBuffer(record, name)) continue;
                    var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
                    int envelope = envelopeVersion(checked((int)Number(record, "m_BlobIndex")));
                    var buffer = Items(record, "m_ConstantBuffers").First(b => name(Number(b, "m_NameIndex")) == "UnityShadows");
                    var matrices = Items(buffer, "m_MatrixParams");
                    Require(Number(buffer, "m_Size") == 416 && Items(buffer, "m_VectorParams").Count == 0
                        && matrices.Count == 1 && name(Number(matrices[0], "m_NameIndex")) == "unity_WorldToShadow"
                        && Number(matrices[0], "m_Index") == 128 && Number(matrices[0], "m_ArraySize") == 4
                        && Number(matrices[0], "m_RowCount") == 4 && Number(matrices[0], "m_Type") == (int)UnityShaderNumericType.Float32,
                        "Unqualified vertex-only forward shadow matrix");
                    Require(schema.SupportsEnvelope(envelope) && envelope == 201708220
                        && Number(record, "m_GpuProgramType") == 15 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_ShaderRequirements") == 227 && keys.Contains("SHADOWS_DEPTH")
                        && Items(record, "m_TextureParams").Count == 0, "Unqualified vertex-only forward shadow coordinates");
                    LegacyForwardShadowResourceProfile.ValidateRetainedSourceSelectors(record, pass, name, properties);
                }
            }
            foreach (var record in fragments)
            {
                int envelope = envelopeVersion(checked((int)Number(record, "m_BlobIndex")));
                Require(schema.SupportsEnvelope(envelope) && (envelope == 201708220 || envelope == 201802150)
                    && !record["m_KeywordIndices"].IsDummy && record["m_GlobalKeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy
                    && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderHardwareTier") == 3
                    && (Number(record, "m_ShaderRequirements") == 1 || Number(record, "m_ShaderRequirements") == 227),
                    "Unqualified retained original forward-shadow source storage/model");
                LegacyForwardShadowResourceProfile.ValidateRetainedSourceSelectors(record, pass, name, properties);
            }
        }

        internal static RuntimeNativeTexturePlan Texture(AssetTypeValueField texture, AssetTypeValueField record, int stage,
            bool stereo, string version, Func<long, string> name, RuntimeNativeBufferPlan sourceShadows)
        {
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            int dimension = checked((int)Number(texture, "m_Dim"));
            long slot = Number(texture, "m_Index"), sampler = Number(texture, "m_SamplerIndex");
            bool screenOnly = sourceShadows == null && ScreenWithoutBuffer(record, name);
            Require(stage == 0 && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && (screenOnly || sourceShadows != null && sourceShadows.SourceBufferName == "UnityShadows" && sourceShadows.ByteSize == 416)
                && name(Number(texture, "m_NameIndex")) == LegacyForwardShadowResourceProfile.Semantic
                && dimension == (keys.Contains("SHADOWS_CUBE") ? 4 : 2) && !ShaderSerializationSchema.MultisampledTexture(texture)
                && slot >= 0 && slot < 128 && sampler >= 0 && sampler < 16,
                "Retained original forward shadow resource differs from its qualified source group/view");
            return new RuntimeNativeTexturePlan(LegacyForwardShadowResourceProfile.Semantic, dimension,
                "UNFULFILLED exact original Unity " + version + " forward shadow resource at t"
                + slot.ToString(CultureInfo.InvariantCulture) + "/s" + sampler.ToString(CultureInfo.InvariantCulture)
                + ". Retain the original concrete view, contents/encoding, sampler declaration, comparison/filtering footprint, projection/reference-depth and sampled channels. "
                + "The complete source pass retains its original MONO/SPS coordinate and packed-eye convention; no screen producer removal, eye-array conversion or host screen/depth interpretation is proved. "
                + "Keep every original UnityShadows word, field, unread lane/padding and source light/view/face/slice/eye/pass/draw association. Native/material/renderer precedence, resource production, assignment, lifetime and scheduling remain required. "
                + "No URP shadow, synthesized capture, default, inferred value, native producer or runtime admission is supplied.");
        }
    }
}
