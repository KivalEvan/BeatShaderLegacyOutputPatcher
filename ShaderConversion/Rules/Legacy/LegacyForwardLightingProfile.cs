using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Unity 2019.3.15f1 UnityShaderVariables.cginc:105-144 confirms the complete
    // 768-byte group: packed lights at48..96, eight light colors at112 and SH at624..720.
    // UnityCG.cginc:253-288,328-372 explains the original light/SH calculations;
    // preserve the compiled bodies, including their numeric and color-space branches.
    // These declarations establish field meaning, not original producer values.
    internal sealed class LegacyForwardLightingProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal IReadOnlyList<int> GlobalsMasks { get; private set; }
        internal RuntimeBufferPlan Lighting { get; private set; }
        internal IReadOnlyList<int> LightingMasks { get; private set; }

        private static readonly string[] MaterialTextures =
            { "_GradientTexture", "_Displacement", "_Displacement1", "_MainTexture", "_ScreenspaceTexture", "_FadeMask" };
        private static readonly string[] SingleDisplacementProperties =
            { "_Displacement", "_MainTexture", "_TextureSpeed", "_DisplacementIntensity", "_MainTextureIntensity", "_Glow", "_texcoord" };

        internal enum Layout { None, SingleDisplacement, Gradient }

        internal static Layout SelectLayout(AssetTypeValueField tree, string version, Dictionary<string, AssetTypeValueField> properties)
        {
            if (version != "2019.3.15f1") return Layout.None;
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            if (subshaders.Count != 1) return Layout.None;
            var passes = Items(subshaders[0], "m_Passes");
            if (passes.Count != 2) return Layout.None;
            for (int i = 0; i < passes.Count; i++)
            {
                var modes = Items(Field(Field(passes[i], "m_State"), "m_Tags"), "tags")
                    .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
                if (Number(passes[i], "m_Type") != 0 || Text(passes[i], "m_UseName") != "" || Text(passes[i], "m_TextureName") != ""
                    || modes.Length != 1 || !modes[0].Equals(i == 0 ? "ForwardBase" : "ForwardAdd", StringComparison.OrdinalIgnoreCase)) return Layout.None;
            }
            bool single = SingleDisplacementProperties.All(properties.ContainsKey);
            if (!single && !MaterialTextures.All(properties.ContainsKey)) return Layout.None;

            // Property declarations survive unused sampler stripping. Only claim the fixed
            // layout if a compiled ForwardAdd fragment has its texture footprint (the
            // gradient sampler is optional). Mixed banks still have to pass RequireTextures
            // for every record. Other layouts go through structural validation as a unit.
            foreach (var record in Items(Field(passes[1], "progFragment"), "m_SubPrograms"))
            {
                int count = Items(record, "m_TextureParams").Count;
                if (single ? count == 0 : count == MaterialTextures.Length || count == MaterialTextures.Length - 1)
                    return single ? Layout.SingleDisplacement : Layout.Gradient;
            }
            return Layout.None;
        }

        internal static bool SupportsSelector(Layout layout, string selector)
            => layout == Layout.SingleDisplacement ? selector == "_DISPLACEMENTSCREENPOS_ON"
                : selector == "_CUSTOMCOLORS_ON" || selector == "_CUSTOMHUESHIFTCOLOR_ON"
                    || selector == "_GAMMACORRECTEDVERTEXCOLOR_ON" || selector == "_USEVERTEXCOLOR_ON" || selector == "_GRADIENT_ON";

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyForwardLightingProducer", "Original2019_3ForwardDraw",
                "UNFULFILLED Unity 2019.3.15f1 original forward renderer/camera/light/pass/draw contract. Supply the exact original Float32 SH/probe coefficients, packed four-light positions/attenuation and original eight-entry light-color array through the reported draw-lifetime aliases. Preserve original selection, ordering, assignment, interpolation, color encoding and every stored word, including unread lanes, entries and padding. SHC.w is not an ambient coefficient. Do not reconstruct host lights/probes, normalize, apply gamma changes, zero padding or invent defaults. "
                + "Preserve original per-light unity_WorldToLight matrix values and native/material/renderer override precedence in the complete mixed globals group. Do not bind a replacement lighting buffer over authored fields. Keep every original compiled instruction, local selector, material texture and sampler. No native texture is inferred from a light selector. "
                + "Preserve original ForwardBase/ForwardAdd selection, additive draw order, attachments, blend/depth state, timing, buffer lifetime and source-eye/camera correspondence. No native producer, assignment validator, pass scheduler, provider approval or runtime admission is supplied.", subshader, pass);

        internal static LegacyForwardLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, Layout layout)
        {
            if (layout == Layout.None || version != "2019.3.15f1") return null;
            bool singleDisplacement = layout == Layout.SingleDisplacement;
            // The original ForwardBase advertises instancing without executable
            // instance selectors. Preserve that flag; qualify every actual input below.
            Require(!cubemap && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original 2019.3 forward stage/model");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            Require(modes.Length == 1 && (modes[0] == "FORWARDBASE" || modes[0] == "FORWARDADD"), "Unqualified original 2019.3 forward pass");
            bool vertex = stage == 1, additive = modes[0] == "FORWARDADD";
            var keys = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var allowed = additive ? new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "UNITY_SINGLE_PASS_STEREO" }
                : new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "UNITY_SINGLE_PASS_STEREO" };
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(allowed.Contains)
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (vertex || !keys.Contains("VERTEXLIGHT_ON")),
                "Unqualified original 2019.3 forward global selectors");
            var lightKeys = keys.Where(k => new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" }.Contains(k)).ToArray();
            Require(lightKeys.Length == 1 && (additive || lightKeys[0] == "DIRECTIONAL"), "Missing or conflicting original 2019.3 forward light selector");
            bool gradient = Items(record, "m_LocalKeywordIndices").Any(k => name(Number(k)) == "_GRADIENT_ON");
            if (gradient)
                Require(properties.TryGetValue("_Gradient", out var gradientProperty) && Number(gradientProperty, "m_Type") == 2
                    && Number(gradientProperty, "m_Flags") == 0, "Original forward gradient requires its authored Float32 toggle");

            var groups = Items(record, "m_ConstantBuffers");
            var groupNames = groups.Select(b => name(Number(b, "m_NameIndex"))).ToArray();
            RequireValid(groupNames.Distinct(StringComparer.Ordinal).Count() == groupNames.Length, "Duplicate original 2019.3 forward buffer");
            var expected = vertex ? (stereo ? new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex", "UnityLighting" }
                : new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame", "UnityLighting" }) : new[] { "$Globals", "UnityPerCamera" };
            Require(groupNames.All(expected.Contains), "Unqualified original 2019.3 forward buffer family");
            var globals = groups.SingleOrDefault(b => name(Number(b, "m_NameIndex")) == "$Globals");
            bool transform = additive && lightKeys[0] != "DIRECTIONAL";
            bool noGlobals = singleDisplacement && vertex && additive && !transform;
            Require((globals == null) == noGlobals, "Missing or extra original 2019.3 forward globals");
            int shift = transform ? 64 : 0;
            var material = new List<RuntimeBufferParameter>();
            if (singleDisplacement)
            {
                if (vertex && !additive) material.Add(Vector("_texcoord_ST", 208));
                else if (!vertex && additive) material.Add(Vector("_Glow", 200 + shift, 1));
                else if (!vertex) material.AddRange(new[] { Vector("_Color", 80), Vector("_TextureSpeed", 96),
                    Vector("_MainTexture_ST", 112), Vector("_DisplacementIntensity", 128, 1), Vector("_DisplacementSpeed", 144),
                    Vector("_Displacement_ST", 160), Vector("_MainTextureIntensity", 176, 1), Vector("_Glow", 200, 1) });
            }
            else if (vertex) material.Add(Vector("_texcoord_ST", 336 + shift));
            else
            {
                material.AddRange(new[] {
                    Vector("_DisplacementStrength", 156 + shift, 1), Vector("_DisplacementSpeed", 160 + shift), Vector("_Displacement_ST", 176 + shift),
                    Vector("_Displacement1Strength", 192 + shift, 1), Vector("_Displacement1Speed", 208 + shift), Vector("_Displacement1_ST", 224 + shift),
                    Vector("_MainTexture_ST", 240 + shift), Vector("_ScreenspaceIntensity", 256 + shift, 1), Vector("_ScreenspaceSpeed", 272 + shift),
                    Vector("_ScreenspaceTexture_ST", 288 + shift), Vector("_FadeMask_ST", 304 + shift), Vector("_Glow", 324 + shift, 1) });
                if (!additive)
                {
                    material.AddRange(new[] { Vector("_ColorGradient", 80, 1), Vector("_GradientSpeed", 144, 1), Vector("_GradientRotate", 148, 1),
                        Vector("_GradientSize", 152, 1), Vector("_ColorIntensity", 320, 1) });
                    if (Items(globals, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == "_Color")) material.Add(Vector("_Color", 96));
                }
                else if (gradient)
                    material.AddRange(new[] { Vector("_GradientSpeed", 144 + shift, 1), Vector("_GradientRotate", 148 + shift, 1),
                        Vector("_GradientSize", 152 + shift, 1) });
            }
            foreach (var field in material) RequireMaterial(field, properties);
            var members = material.Select(f => new RuntimeNativeBufferMember(f, true, null)).ToList();
            if (vertex && transform)
            {
                // AutoLight.cginc:264-267 confirms the original world-to-light meaning.
                // It proves neither the per-draw matrix bits nor a native cookie texture.
                Require(!properties.ContainsKey("unity_WorldToLight"), "Original 2019.3 forward matrix cannot shadow an authored property");
                members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter("unity_WorldToLight", 64, 4, matrixRows: 4), false,
                    "UNFULFILLED exact original Unity 2019.3.15f1 per-light/per-draw Float32 unity_WorldToLight matrix at byte64. Preserve all16 original coefficients and stored row layout, coordinate units, projection, selected-light assignment and native/material override precedence. Retain the compiled matrix reads and all authored fields at their reported offsets. No host Light/Transform reconstruction, transpose, normalization, defaults or replacement mixed buffer is supplied."));
            }
            members = members.OrderBy(m => m.Parameter.ByteOffset).ToList();
            int bytes = singleDisplacement ? additive ? 208 + shift : 224 : 352 + shift;
            var gm = noGlobals ? null : ValidateBuffer(globals, bytes, members.Select(m => m.Parameter).ToArray(), name);
            if (vertex && transform) for (int row = 4; row < 8; row++) gm[row] = lightKeys[0] == "SPOT" ? 15 : lightKeys[0] == "DIRECTIONAL_COOKIE" ? 3 : 7;
            var result = new LegacyForwardLightingProfile { Globals = noGlobals ? null : new RuntimeNativeBufferPlan("$Globals", bytes, members.AsReadOnly()),
                GlobalsMasks = noGlobals ? null : System.Array.AsReadOnly(gm) };

            var fields = new List<RuntimeBufferParameter>();
            bool sh = vertex && !additive && keys.Contains("LIGHTPROBE_SH");
            bool lights = vertex && !additive && keys.Contains("VERTEXLIGHT_ON");
            if (lights) fields.AddRange(new[] { Vector("unity_4LightPosX0", 48), Vector("unity_4LightPosY0", 64), Vector("unity_4LightPosZ0", 80),
                Vector("unity_4LightAtten0", 96), new RuntimeBufferParameter("unity_LightColor", 112, 4, arrayCount: 8) });
            if (sh) fields.AddRange(new[] { Vector("unity_SHAr", 624), Vector("unity_SHAg", 640), Vector("unity_SHAb", 656),
                Vector("unity_SHBr", 672), Vector("unity_SHBg", 688), Vector("unity_SHBb", 704), Vector("unity_SHC", 720) });
            var lighting = groups.SingleOrDefault(b => name(Number(b, "m_NameIndex")) == "UnityLighting");
            Require((lighting != null) == (fields.Count != 0), "Missing or extra original 2019.3 forward lighting group");
            if (lighting != null)
            {
                var masks = ValidateBuffer(lighting, 768, fields.ToArray(), name);
                if (lights) for (int row = 7; row < 15; row++) masks[row] = row < 11 ? 7 : 0;
                if (sh) masks[45] = 7;
                string family = sh ? lights ? "FourLightsSH9" : "SH9" : "FourLights";
                result.Lighting = new RuntimeBufferPlan("UnityLighting", "_ShaderConversion_LegacyForwardLighting2019_3_" + family + "_768", 768,
                    fields.AsReadOnly(), RuntimeBufferLifetime.Draw);
                result.LightingMasks = System.Array.AsReadOnly(masks);
            }
            RequireTextures(record, vertex, additive, singleDisplacement, gradient, name, properties);
            return result;
        }

        private static RuntimeBufferParameter Vector(string name, int offset, int width = 4) => new RuntimeBufferParameter(name, offset, width);

        private static void RequireMaterial(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties)
        {
            if (field.Semantic.EndsWith("_ST", StringComparison.Ordinal))
                Require(properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture) && Number(texture, "m_Type") == 4,
                    "Original 2019.3 forward transform requires its authored texture: " + field.Semantic);
            else Require(properties.TryGetValue(field.Semantic, out var property) && (field.ComponentCount == 4
                ? Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1 : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3),
                "Original 2019.3 forward field requires its authored material property: " + field.Semantic);
        }

        private static int[] ValidateBuffer(AssetTypeValueField buffer, int bytes, RuntimeBufferParameter[] fields, Func<long, string> name)
        {
            Require(Number(buffer, "m_Size") == bytes && Items(buffer, "m_StructParams").Count == 0, "Unqualified original 2019.3 forward buffer size/structures");
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Length, "Unqualified original 2019.3 forward field count");
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var found = (field.MatrixRows == 0 ? vectors : matrices).Where(v => name(Number(v, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == 0
                    && Number(found[0], "m_ArraySize") == field.ArrayCount && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount")
                    == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows), "Unqualified original 2019.3 forward field layout: " + field.Semantic);
                int rows = Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount);
                for (int row = 0; row < rows; row++) masks[field.ByteOffset / 16 + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
            }
            return masks;
        }

        private static void RequireTextures(AssetTypeValueField record, bool vertex, bool additive, bool singleDisplacement, bool gradient, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Items(record, "m_Samplers").Count == 0, "Unqualified original 2019.3 forward inline sampler");
            var actual = Items(record, "m_TextureParams");
            if (vertex) { Require(actual.Count == 0, "Original 2019.3 forward vertices have no texture reads"); return; }
            var expected = singleDisplacement ? additive ? System.Array.Empty<string>() : new[] { "_Displacement", "_MainTexture" }
                : additive && !gradient ? new[] { "_Displacement", "_Displacement1", "_MainTexture", "_ScreenspaceTexture", "_FadeMask" } : MaterialTextures;
            var samplers = singleDisplacement ? additive ? System.Array.Empty<int>() : new[] { 1, 0 }
                : additive && !gradient ? new[] { 1, 2, 0, 3, 4 } : new[] { 0, 2, 3, 1, 4, 5 };
            Require(actual.Count == expected.Length, "Unqualified original 2019.3 forward resource count");
            for (int i = 0; i < expected.Length; i++)
            {
                var found = actual.Where(t => name(Number(t, "m_NameIndex")) == expected[i]).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == i && Number(found[0], "m_SamplerIndex") == samplers[i]
                    && Number(found[0], "m_Dim") == 2 && !Field(found[0], "m_MultiSampled").AsBool
                    && properties.TryGetValue(expected[i], out var property) && Number(property, "m_Type") == 4
                    && (Number(Field(property, "m_DefTexture"), "m_TexDim") == 1 || Number(Field(property, "m_DefTexture"), "m_TexDim") == 2),
                    "Unqualified original 2019.3 forward material texture/sampler: " + expected[i]);
            }
        }
    }
}
