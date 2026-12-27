using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The noninstanced 2019 Lambert layouts are separate from the 2018 Standard ABI.
    internal sealed class LegacyDiffuseLightingProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal IReadOnlyList<int> GlobalsMasks { get; private set; }
        internal Dictionary<string, RuntimeBufferPlan> Aliases { get; } = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal Dictionary<string, IReadOnlyList<int>> Masks { get; } = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
        internal LegacyDiffuseResourceProfile Resources { get; private set; }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyDiffuseLightingProducer", "Original2019LambertDraw",
                "UNFULFILLED Unity 2019.4.28f1 original renderer/camera/light/pass/draw contract. Supply only exact original Float32 lighting, SH, lightmap and shadow-fade fields through the reported draw-lifetime aliases. Preserve original selected lights, color/intensity/encoding, packed four-light positions and attenuation coefficients, and light-color array. No host light selection, inverse-range substitution, normalization, defaults or gamma conversion establishes equivalence. "
                + "Preserve original probe assignment and interpolation. SHAr/g/b are the constant/linear polynomial; SHBr/g/b multiply xy,yz,zz,zx; SHC.rgb multiplies xx-yy. SHC.w and unread light-color entries are not ambient coefficients. Preserve original LPPV atlas, occlusion selector and compiled SH/occlusion/lightmap blending; do not apply CPU probe occlusion to the original light color again. "
                + "unity_LightmapST is the original secondary-UV atlas transform in UV units. Keep renderer indices, mesh UVs and batching preprocessing together; do not infer or double-apply a transform. Preserve exact HDR coefficients, native/material override resolution, original resource views and all compiled arithmetic. Mixed $Globals is not a replacement-buffer binding. "
                + "Preserve original ForwardBase, ForwardAdd, PrePassBase, PrePassFinal and Deferred selection, ordered passes, attachments, blend/depth states and timing. Prepass light production and deferred G-buffer/lighting ownership are independent requirements, not host URP equivalents. Preserve source-eye/camera/target correspondence and original screen coordinates. No native producer, assignment validator, pass scheduler or runtime admission is supplied.", subshader, pass);

        internal static LegacyDiffuseLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => Create(record, stage, stereo, cubemap, version, pass, name, properties, false);

        internal static LegacyDiffuseLightingProfile CreateInstanced(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => Create(record, stage, stereo, cubemap, version, pass, name, properties, true);

        private static LegacyDiffuseLightingProfile Create(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool instanced)
        {
            if (version != "2019.4.28f1") return null;
            var groups = Items(record, "m_ConstantBuffers");
            var globals = groups.Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (globals.Length != 1) return null;
            int bytes = (int)Number(globals[0], "m_Size");
            if (bytes != 96 && bytes != 112 && bytes != 128 && bytes != 160) return null;
            // Recognize the Lambert material before claiming a shared native layout.
            // Authored surface programs can have these sizes and lighting groups too.
            if (!properties.TryGetValue("_MainTex", out var mainTexture) || Number(mainTexture, "m_Type") != 4
                || !properties.TryGetValue("_Color", out var color) || Number(color, "m_Type") != 0 && Number(color, "m_Type") != 1)
                return null;
            // Leave already-supported material-only programs on their existing path.
            bool nativeInput = groups.Any(b => new[] { "UnityLighting", "UnityShadows", "UnityLightmaps" }.Contains(name(Number(b, "m_NameIndex"))))
                || Items(globals[0], "m_VectorParams").Concat(Items(globals[0], "m_MatrixParams")).Any(f =>
                    new[] { "_LightColor0", "unity_WorldToLight", "unity_Lightmap_HDR" }.Contains(name(Number(f, "m_NameIndex")))
                    && !properties.ContainsKey(name(Number(f, "m_NameIndex"))))
                || Items(record, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "_LightBuffer" && !properties.ContainsKey("_LightBuffer"));
            if (!nativeInput && !instanced) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            if (modes.Length != 1 || !new[] { "FORWARDBASE", "FORWARDADD", "PREPASSFINAL", "DEFERRED" }.Contains(modes[0])) return null;
            var mode = modes[0];
            Require(!cubemap && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Items(record, "m_LocalKeywordIndices").Count == 0,
                "Unqualified original 2019 Lambert stage/model");
            var keys = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(!instanced || OriginalDiffuseInstancingProfile.IsFamily(pass, keys), "Instanced lighting requires its separately qualified original family");
            var allowed = mode == "FORWARDBASE" ? new[] { "DIRECTIONAL", "LIGHTMAP_ON", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN", "UNITY_SINGLE_PASS_STEREO" }
                : mode == "FORWARDADD" ? new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "UNITY_SINGLE_PASS_STEREO" }
                : new[] { "LIGHTMAP_ON", "LIGHTPROBE_SH", "UNITY_HDR_ON", "UNITY_SINGLE_PASS_STEREO" };
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(k => allowed.Contains(k) || instanced && k == "INSTANCING_ON")
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original 2019 Lambert selectors");
            var lights = keys.Where(k => new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" }.Contains(k)).ToArray();
            Require(mode == "FORWARDBASE" ? lights.SequenceEqual(new[] { "DIRECTIONAL" }) : mode != "FORWARDADD" || lights.Length == 1,
                "Missing or conflicting original 2019 Lambert light selector");
            string light = lights.SingleOrDefault();
            bool vertex = stage == 1, lightmap = keys.Contains("LIGHTMAP_ON"), sh = keys.Contains("LIGHTPROBE_SH"), screen = keys.Contains("SHADOWS_SCREEN");
            bool forward = mode == "FORWARDBASE" || mode == "FORWARDADD", transform = mode == "FORWARDADD" && light != "DIRECTIONAL";
            Require(!keys.Contains("VERTEXLIGHT_ON") || vertex && !lightmap, "Unqualified original 2019 Lambert vertex-light selector");
            Require(bytes == (forward ? (transform ? 160 : 96) : (lightmap ? 128 : 112)), "Unqualified original 2019 Lambert global size");
            RequireValid(groups.Select(b => name(Number(b, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Duplicate original 2019 Lambert buffer");
            var result = new LegacyDiffuseLightingProfile();
            result.Resources = LegacyDiffuseResourceProfile.Create(record, stage, stereo, mode, light, lightmap, sh, screen, name, properties, instanced);

            var members = new List<RuntimeNativeBufferMember>();
            var material = Vector(vertex ? "_MainTex_ST" : "_Color", vertex ? (transform ? 144 : 80) : (transform ? 128 : 64));
            Require(properties.TryGetValue(vertex ? "_MainTex" : "_Color", out var property)
                && (vertex ? Number(property, "m_Type") == 4 : Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1),
                "Original 2019 Lambert field requires its authored material property");
            members.Add(new RuntimeNativeBufferMember(material, true, null));
            if (!vertex && forward) members.Add(new RuntimeNativeBufferMember(Vector("_LightColor0", 32), false,
                "Exact original draw-light Float32 color/intensity/encoding at byte32. RGB is read and alpha is unread. Preserve native/renderer override resolution and any original CPU occlusion already incorporated; no host reconstruction or second attenuation."));
            if (!vertex && lightmap) members.Add(new RuntimeNativeBufferMember(Vector("unity_Lightmap_HDR", 0), false,
                LegacyVertexLightmapProfile.HdrValue));
            if (transform) members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter("unity_WorldToLight", 64, 4, matrixRows: 4), false,
                "Exact original per-light/per-draw Float32 4x4 world-to-light matrix at byte64, retaining all16 coefficients and original row layout, world coordinates, cookie projection and attenuation scale. Preserve compiled multiplication, distance and projection arithmetic. No host transform reconstruction or replacement mixed buffer."));
            foreach (var m in members.Where(m => !m.IsMaterialProperty)) Require(!properties.ContainsKey(m.Parameter.Semantic),
                "Original 2019 Lambert native value cannot shadow a material property: " + m.Parameter.Semantic);
            members = members.OrderBy(m => m.Parameter.ByteOffset).ToList();
            var gm = ValidateBuffer(globals[0], bytes, members.Select(m => m.Parameter).ToArray(), name);
            if (!vertex) gm[material.ByteOffset / 16] = 7;
            if (!vertex && forward) gm[2] = 7;
            if (!vertex && lightmap) gm[0] = 3;
            if (transform) for (int row = 4; row < 8; row++) gm[row] = light == "SPOT" ? 15 : light == "DIRECTIONAL_COOKIE" ? 3 : 7;
            result.Globals = new RuntimeNativeBufferPlan("$Globals", bytes, members.AsReadOnly());
            result.GlobalsMasks = System.Array.AsReadOnly(gm);

            var lf = new List<RuntimeBufferParameter>();
            bool shA = false, shB = false, vertexLights = false;
            if (vertex)
            {
                shB = !lightmap && (mode == "PREPASSFINAL" || sh && (mode == "FORWARDBASE" || mode == "DEFERRED"));
                shA = shB && !(mode == "FORWARDBASE" && screen);
                vertexLights = shB && mode == "FORWARDBASE" && keys.Contains("VERTEXLIGHT_ON");
            }
            else
            {
                if (forward) lf.Add(Vector("_WorldSpaceLightPos0", 0));
                shA = sh && (mode == "FORWARDBASE" && (lightmap || screen) || mode == "DEFERRED" && lightmap);
                shB = shA && lightmap;
            }
            if (vertexLights) lf.AddRange(new[] { Vector("unity_4LightPosX0", 48), Vector("unity_4LightPosY0", 64), Vector("unity_4LightPosZ0", 80), Vector("unity_4LightAtten0", 96), new RuntimeBufferParameter("unity_LightColor", 112, 4, arrayCount: 8) });
            // These exact selectors read SH from the separately proved interleaved array.
            // Instancing alone does not remove the native SH group (PrePassFinal without SH still uses it).
            if (instanced && sh && !lightmap) { shA = false; shB = false; }
            if (shA) lf.AddRange(new[] { Vector("unity_SHAr", 624), Vector("unity_SHAg", 640), Vector("unity_SHAb", 656) });
            if (shB) lf.AddRange(new[] { Vector("unity_SHBr", 672), Vector("unity_SHBg", 688), Vector("unity_SHBb", 704), Vector("unity_SHC", 720) });
            if (!vertex && forward && !lightmap) lf.Add(Vector("unity_OcclusionMaskSelector", 736));
            var lightingMasks = result.AddAlias(groups, "UnityLighting", 768, lf, name, properties);
            if (lightingMasks != null)
            {
                if (!vertex && forward) lightingMasks[0] = 7;
                if (shB) lightingMasks[45] = 7;
                if (vertexLights) for (int i = 0; i < 8; i++) lightingMasks[7 + i] = i < 4 ? 7 : 0;
            }
            var sf = new List<RuntimeBufferParameter>();
            if (!vertex && screen) sf.Add(Vector("_LightShadowData", 384));
            if (!vertex && screen || vertex && lightmap && !forward) sf.Add(Vector("unity_ShadowFadeCenterAndType", 400));
            var shadowMasks = result.AddAlias(groups, "UnityShadows", 416, sf, name, properties);
            if (!vertex && screen) shadowMasks[24] = 12;
            result.AddAlias(groups, "UnityLightmaps", 32, vertex && lightmap && !instanced ? new List<RuntimeBufferParameter> { Vector("unity_LightmapST", 0) } : new List<RuntimeBufferParameter>(), name, properties);
            return result;
        }

        private int[] AddAlias(IReadOnlyList<AssetTypeValueField> groups, string semantic, int bytes, List<RuntimeBufferParameter> fields,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var found = groups.Where(b => name(Number(b, "m_NameIndex")) == semantic).ToArray();
            Require(found.Length == (fields.Count == 0 ? 0 : 1), "Missing or unqualified original 2019 Lambert group: " + semantic);
            if (fields.Count == 0) return null;
            foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Original 2019 Lambert input cannot shadow a material property: " + field.Semantic);
            var masks = ValidateBuffer(found[0], bytes, fields.ToArray(), name);
            // Different field subsets need distinct aliases; they are not interchangeable producers.
            var family = string.Join("_", fields.Select(f => f.Semantic));
            Aliases.Add(semantic, new RuntimeBufferPlan(semantic, "_ShaderConversion_LegacyDiffuse2019_" + family + "_" + bytes, bytes, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
            Masks.Add(semantic, System.Array.AsReadOnly(masks));
            return masks;
        }

        private static RuntimeBufferParameter Vector(string name, int offset) => new RuntimeBufferParameter(name, offset, 4);

        private static int[] ValidateBuffer(AssetTypeValueField buffer, int bytes, RuntimeBufferParameter[] fields, Func<long, string> name)
        {
            Require(Number(buffer, "m_Size") == bytes && Items(buffer, "m_StructParams").Count == 0, "Unqualified original 2019 Lambert buffer size/structures");
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Length, "Unqualified original 2019 Lambert field count");
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var found = (field.MatrixRows == 0 ? vectors : matrices).Where(v => name(Number(v, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == 0
                    && Number(found[0], "m_ArraySize") == field.ArrayCount
                    && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == 4, "Unqualified original 2019 Lambert field layout: " + field.Semantic);
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++) masks[field.ByteOffset / 16 + row] = 15;
            }
            return masks;
        }
    }
}
