using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact Standard.shader field/resource layouts qualify each stored program.
    // Serialization and the program envelope are independently validated by the caller.
    // These aliases preserve inputs, not a host lighting implementation.
    internal sealed class LegacyStandardLightingProfile
    {
        private string sourceVersion;
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal IReadOnlyList<int> GlobalsMasks { get; private set; }
        internal RuntimeBufferPlan Lighting { get; private set; }
        internal IReadOnlyList<int> LightingMasks { get; private set; }
        internal RuntimeBufferPlan Shadows { get; private set; }
        internal IReadOnlyList<int> ShadowMasks { get; private set; }
        internal LegacyStandardResourceProfile Resources { get; private set; }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyStandardLightingProducer", IsQualified2019Version(sourceVersion) ? "Original2019StandardDraw" : "Original2018StandardDraw",
                "UNFULFILLED Unity " + sourceVersion + " original Standard renderer/camera/light/pass/draw contract. Supply exact original Float32 lighting fields through the reported draw-lifetime aliases. Preserve original selected lights, directions/positions, color/intensity/encoding, four vertex-light positions/attenuation and original light-color array. No host URP light selection, inverse-range reconstruction, normalization, gamma conversion or default values establish equivalence. "
                + "Preserve original SH/probe assignment, interpolation and all reported coefficient bits: SHAr/g/b are the L0/L1 polynomial, SHBr/g/b the xy/yz/zz/zx polynomial, SHC.rgb the xx-yy term. SHC.w and unread light-color entries are not ambient coefficients. The original compiled SH, attenuation, normalization, BRDF, material, occlusion, blend and gamma arithmetic remains unchanged. Preserve unity_OcclusionMaskSelector weights and the original resource channel assignment; do not infer a one-hot selector or regenerate probes. "
                + "Keep original native/material/renderer override resolution for mixed $Globals. Preserve camera/source-eye correspondence and original forward-base/additive/deferred pass selection, render attachments and timing. GI, reflections, lightmaps, shadow production, resources and pass scheduling remain independent original obligations. No native producer, assignment validator, render pipeline or runtime admission is supplied.", subshader, pass);

        internal static LegacyStandardLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var groups = Items(record, "m_ConstantBuffers");
            var globals = groups.Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (globals.Length != 1) return null;
            var bytes = Number(globals[0], "m_Size");
            if (bytes != 176 && bytes != 240 && bytes != 320) return null;
            var globalNames = Items(globals[0], "m_VectorParams").Select(p => name(Number(p, "m_NameIndex"))).ToArray();
            if (!globalNames.Contains("_UVSec") && !globalNames.Contains("_Metallic")) return null;
            bool separateKeywords = !record["m_GlobalKeywordIndices"].IsDummy;
            RequireValid(separateKeywords
                ? record["m_KeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy
                : !record["m_KeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy,
                "Original Standard keyword representation is incomplete or ambiguous");
            Require(!cubemap && (stage == 0 || stage == 1), "Unqualified original Standard stage");
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3,
                "Original Standard profile requires a metadata-verified SM4 vertex/pixel program and valid hardware tier");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            // A custom untagged pass may also declare _Metallic in a Standard-sized
            // buffer. Leave it to structural validation without inferring lighting.
            if (modes.Length == 0) return null;
            Require(modes.Length == 1 && new[] { "FORWARDBASE", "FORWARDADD", "DEFERRED" }.Contains(modes[0]), "Unqualified original Standard pass");
            var mode = modes[0];
            var keys = Items(record, separateKeywords ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            var authored = new[] { "_NORMALMAP", "_ALPHAPREMULTIPLY_ON", "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A" };
            var local = separateKeywords ? Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray() : System.Array.Empty<string>();
            Require(local.Distinct(StringComparer.Ordinal).Count() == local.Length && local.All(authored.Contains), "Unqualified original Standard local keyword family");
            var allowed = mode == "DEFERRED" ? new[] { "LIGHTPROBE_SH", "UNITY_HDR_ON", "UNITY_SINGLE_PASS_STEREO" }
                : mode == "FORWARDBASE" ? new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN", "UNITY_SINGLE_PASS_STEREO" }
                : new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "UNITY_SINGLE_PASS_STEREO" };
            // The split keyword schema stores authored features locally; _EMISSION
            // remains global. The qualified fog family is exponential-square.
            var globalAllowed = allowed.Concat(separateKeywords ? System.Array.Empty<string>() : authored)
                .Concat(mode == "FORWARDADD" ? System.Array.Empty<string>() : new[] { "_EMISSION" })
                .Concat(separateKeywords && mode != "DEFERRED" ? new[] { "FOG_EXP2" } : System.Array.Empty<string>()).ToArray();
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(globalAllowed.Contains)
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original Standard keyword family");
            bool normalMap = keys.Contains("_NORMALMAP") || local.Contains("_NORMALMAP");
            bool albedoSmoothness = keys.Contains("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A") || local.Contains("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            bool emission = keys.Contains("_EMISSION");
            var lightKeys = keys.Where(k => new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" }.Contains(k)).ToArray();
            Require(lightKeys.Length <= 1, "Conflicting original Standard light selectors");
            var light = lightKeys.SingleOrDefault();
            Require(mode == "DEFERRED" || light != null && (mode != "FORWARDBASE" || light == "DIRECTIONAL"), "Missing original Standard light selector");
            bool screen = keys.Contains("SHADOWS_SCREEN"), depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE"), soft = keys.Contains("SHADOWS_SOFT");
            Require((screen ? 1 : 0) + (depth ? 1 : 0) + (cube ? 1 : 0) <= 1
                && (!screen || light == "DIRECTIONAL" || light == "DIRECTIONAL_COOKIE") && (!depth || light == "SPOT")
                && (!cube || light == "POINT" || light == "POINT_COOKIE") && (!soft || depth || cube)
                && (stage == 1 || !keys.Contains("VERTEXLIGHT_ON")), "Unqualified original Standard light/shadow selectors");
            var textureNames = Items(record, "m_TextureParams").Select(t => name(Number(t, "m_NameIndex"))).ToArray();
            bool probeVolume = textureNames.Contains("unity_ProbeVolumeSH");
            var result = new LegacyStandardLightingProfile { sourceVersion = version };
            result.Resources = LegacyStandardResourceProfile.Create(record, stage, stereo, mode, light, screen, depth, cube, keys.Contains("LIGHTPROBE_SH"), normalMap, emission, name, properties, version);

            bool transform = mode == "FORWARDADD" && light != "DIRECTIONAL";
            bool softSpot = mode == "FORWARDADD" && depth && soft;
            Require(bytes == (softSpot ? 320 : transform ? 240 : 176), "Unqualified original Standard mixed-global size");
            int shift = softSpot ? 80 : 0;
            var material = new List<RuntimeBufferParameter>();
            var native = new List<RuntimeNativeBufferMember>();
            if (stage == 1)
            {
                material.Add(Vector("_MainTex_ST", 96 + shift)); material.Add(Vector("_DetailAlbedoMap_ST", 112 + shift));
                material.Add(Vector("_UVSec", 156 + shift, 1));
            }
            else
            {
                material.Add(Vector("_Color", 64 + shift));
                // The lower-target BRDF lookup family compiles out bump scaling;
                // UnityStandardUtils applies _BumpScale only for SHADER_TARGET >= 30.
                if (normalMap && !textureNames.Contains("unity_NHxRoughness")) material.Add(Vector("_BumpScale", 128 + shift, 1));
                material.Add(Vector("_Metallic", 136 + shift, 1));
                material.Add(albedoSmoothness ? Vector("_GlossMapScale", 144 + shift, 1) : Vector("_Glossiness", 140 + shift, 1));
                if (mode == "DEFERRED" || mode == "FORWARDBASE" && !textureNames.Contains("unity_NHxRoughness")) material.Add(Vector("_OcclusionStrength", 148, 1));
                if (emission) material.Add(Vector("_EmissionColor", 160));
                if (mode != "DEFERRED") native.Add(new RuntimeNativeBufferMember(Vector("_LightColor0", 32), false,
                    "Exact original selected draw-light Float32 _LightColor0 at byte32, retaining source color/intensity/encoding and native/material override precedence. RGB is consumed, alpha unread. No reconstructed, multiplied, gamma-adjusted or default color is equivalent. LegacyStandardLightingProducer remains unfulfilled."));
                if (softSpot) native.Add(new RuntimeNativeBufferMember(Vector("_ShadowMapTexture_TexelSize", 128), false,
                    "Exact original Float32 shadow resource texel-size vector at byte128 for the original spot-shadow view and PCF footprint. Preserve all four stored components and original view assignment. Do not infer dimensions, generate coefficients from a substituted resource, or change the compiled filter."));
            }
            // Some vertex programs reserve the matrix bytes without declaring a
            // matrix. The bytecode validator still rejects any undeclared read.
            bool declaresWorldToLight = Items(globals[0], "m_MatrixParams").Any(p => name(Number(p, "m_NameIndex")) == "unity_WorldToLight");
            if (transform && (stage == 0 || declaresWorldToLight)) native.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter("unity_WorldToLight", 176 + shift, 4, matrixRows: 4), false,
                "Exact original per-light/per-draw Float32 unity_WorldToLight 4x4 matrix in mixed $Globals, preserving all16 coefficients, serialized row layout, source world coordinates, projection, cookie/attenuation scale and draw assignment. Preserve the compiled multiply, squared-distance, projection divide and cookie coordinates. Do not reconstruct from a host Light/Transform, normalize, transpose or replace this native material-containing buffer."));
            foreach (var field in material) RequireMaterial(field, properties);
            foreach (var field in native) Require(!properties.ContainsKey(field.Parameter.Semantic), "Original Standard native input cannot shadow an authored property: " + field.Parameter.Semantic);
            var members = material.Select(f => new RuntimeNativeBufferMember(f, true, null)).Concat(native).OrderBy(f => f.Parameter.ByteOffset).ToArray();
            var gm = ValidateBuffer(globals[0], (int)bytes, members.Select(m => m.Parameter).ToArray(), name);
            if (stage == 0 && mode != "DEFERRED") gm[2] = 7;
            result.Globals = new RuntimeNativeBufferPlan("$Globals", (int)bytes, System.Array.AsReadOnly(members));
            result.GlobalsMasks = System.Array.AsReadOnly(gm);

            var lighting = groups.Where(b => name(Number(b, "m_NameIndex")) == "UnityLighting").ToArray();
            RequireValid(lighting.Length <= 1, "Duplicate original Standard lighting group");
            var lf = new List<RuntimeBufferParameter>();
            string family = null;
            if (stage == 1 && mode == "FORWARDADD") { lf.Add(Vector("_WorldSpaceLightPos0", 0)); family = "AdditionalPosition"; }
            else if (stage == 1 && keys.Contains("LIGHTPROBE_SH"))
            {
                bool sh9 = lighting.Length == 1 && Items(lighting[0], "m_VectorParams").Any(f => name(Number(f, "m_NameIndex")) == "unity_SHAr");
                Require(!sh9 || mode == "FORWARDBASE" && !screen, "Unqualified original Standard vertex SH9 family");
                bool vertexLights = mode == "FORWARDBASE" && keys.Contains("VERTEXLIGHT_ON");
                if (vertexLights)
                {
                    lf.AddRange(new[] { Vector("unity_4LightPosX0", 48), Vector("unity_4LightPosY0", 64), Vector("unity_4LightPosZ0", 80), Vector("unity_4LightAtten0", 96), new RuntimeBufferParameter("unity_LightColor", 112, 4, arrayCount: 8) });
                }
                if (sh9) AddShA(lf);
                lf.AddRange(new[] { Vector("unity_SHBr", 672), Vector("unity_SHBg", 688), Vector("unity_SHBb", 704), Vector("unity_SHC", 720) });
                family = (vertexLights ? "Vertex4" : "Vertex") + (sh9 ? "SH9" : "SHL2");
            }
            else if (stage == 0 && mode == "FORWARDBASE")
            {
                lf.Add(Vector("_WorldSpaceLightPos0", 0));
                bool shA = keys.Contains("LIGHTPROBE_SH") && !textureNames.Contains("unity_NHxRoughness");
                if (shA) AddShA(lf);
                if (probeVolume) lf.Add(Vector("unity_OcclusionMaskSelector", 736));
                family = shA ? (probeVolume ? "MainSHL0Occlusion" : "MainSHL0") : (probeVolume ? "MainOcclusion" : "Main");
            }
            else if (stage == 0 && mode == "FORWARDADD")
            {
                if (cube) lf.AddRange(new[] { Vector("_LightPositionRange", 16), Vector("_LightProjectionParams", 32) });
                if (probeVolume) lf.Add(Vector("unity_OcclusionMaskSelector", 736));
                family = cube ? (probeVolume ? "PointShadowOcclusion" : "PointShadow") : "AdditionalOcclusion";
            }
            else if (stage == 0 && mode == "DEFERRED" && keys.Contains("LIGHTPROBE_SH")) { AddShA(lf); family = "DeferredSHL0"; }
            Require(lighting.Length == (lf.Count == 0 ? 0 : 1), "Missing or unqualified original Standard lighting group");
            if (lf.Count != 0)
            {
                var lm = ValidateBuffer(lighting[0], 768, lf.ToArray(), name);
                foreach (var f in lf) Require(!properties.ContainsKey(f.Semantic), "Original Standard lighting cannot shadow a material property: " + f.Semantic);
                if (lf.Any(f => f.Semantic == "unity_SHC")) lm[45] = 7;
                if (lf.Any(f => f.Semantic == "unity_LightColor")) for (int i = 0; i < 8; i++) lm[7 + i] = i < 4 ? 7 : 0;
                if (stage == 0 && mode == "FORWARDBASE") lm[0] = 7;
                result.Lighting = new RuntimeBufferPlan("UnityLighting", AliasPrefix(version) + family + "_768", 768, lf.AsReadOnly(), RuntimeBufferLifetime.Draw);
                result.LightingMasks = System.Array.AsReadOnly(lm);
            }
            var shadows = groups.Where(b => name(Number(b, "m_NameIndex")) == "UnityShadows").ToArray();
            RequireValid(shadows.Length <= 1, "Duplicate original Standard shadow group");
            bool shadowRead = stage == 0 && (screen || depth || cube);
            Require(shadows.Length == (shadowRead ? 1 : 0), "Missing or unqualified original Standard shadow group");
            if (shadowRead)
            {
                var sf = new List<RuntimeBufferParameter>();
                if (depth) sf.Add(new RuntimeBufferParameter("unity_WorldToShadow", 128, 4, matrixRows: 4, arrayCount: 4));
                sf.Add(Vector("_LightShadowData", 384));
                bool shadowFade = Items(shadows[0], "m_VectorParams").Any(field => name(Number(field, "m_NameIndex")) == "unity_ShadowFadeCenterAndType");
                Require(!probeVolume || shadowFade, "Original Standard probe-shadow family requires its declared fade input");
                if (shadowFade) sf.Add(Vector("unity_ShadowFadeCenterAndType", 400));
                var sm = ValidateBuffer(shadows[0], 416, sf.ToArray(), name);
                foreach (var f in sf) Require(!properties.ContainsKey(f.Semantic), "Original Standard shadow input cannot shadow a material property: " + f.Semantic);
                if (depth) for (int row = 12; row < 24; row++) sm[row] = 0;
                sm[24] = (screen ? 0 : 1) | (shadowFade ? 12 : 0);
                result.Shadows = new RuntimeBufferPlan("UnityShadows", AliasPrefix(version) + (depth ? "Spot" : cube ? "Point" : "Screen") + (shadowFade ? "Fade" : "") + "_416", 416, sf.AsReadOnly(), RuntimeBufferLifetime.Draw);
                result.ShadowMasks = System.Array.AsReadOnly(sm);
            }
            return result;
        }

        private static RuntimeBufferParameter Vector(string name, int offset, int width = 4) => new RuntimeBufferParameter(name, offset, width);
        internal static bool IsQualified2019Version(string version)
            => version == "2019.3.1f1" || version == "2019.3.2f1" || version == "2019.3.5f1"
                || version == "2019.3.14f1" || version == "2019.3.15f1";

        private static string AliasPrefix(string version) => version == "2018.1.6f1" ? "_ShaderConversion_LegacyStandard2018_1_"
            : IsQualified2019Version(version) ? "_ShaderConversion_LegacyStandard" + version.Replace(".", "_").Replace("f1", "") + "_"
                : "_ShaderConversion_LegacyStandard2018_";
        private static void AddShA(List<RuntimeBufferParameter> fields) => fields.AddRange(new[] { Vector("unity_SHAr", 624), Vector("unity_SHAg", 640), Vector("unity_SHAb", 656) });

        private static void RequireMaterial(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties)
        {
            if (field.Semantic.EndsWith("_ST", StringComparison.Ordinal))
                Require(properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture) && Number(texture, "m_Type") == 4,
                    "Original Standard texture transform requires its authored texture");
            else
                Require(properties.TryGetValue(field.Semantic, out var property) && (field.ComponentCount == 4 ? Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1 : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3),
                    "Original Standard field requires its authored material property: " + field.Semantic);
        }

        private static int[] ValidateBuffer(AssetTypeValueField buffer, int bytes, RuntimeBufferParameter[] fields, Func<long, string> name)
        {
            Require(Number(buffer, "m_Size") == bytes && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0, "Unqualified original Standard buffer size/structures");
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Length,
                "Unqualified original Standard field count in " + name(Number(buffer, "m_NameIndex"))
                + ": expected " + fields.Length + ", found " + (vectors.Count + matrices.Count)
                + "; declared " + string.Join(", ", vectors.Concat(matrices).Select(field => name(Number(field, "m_NameIndex")))));
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var found = (field.MatrixRows == 0 ? vectors : matrices).Where(v => name(Number(v, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == 0
                    && Number(found[0], "m_ArraySize") == field.ArrayCount
                    && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                    "Unqualified original Standard field layout: " + field.Semantic);
                int rows = Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount);
                for (int row = 0; row < rows; row++) masks[field.ByteOffset / 16 + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
