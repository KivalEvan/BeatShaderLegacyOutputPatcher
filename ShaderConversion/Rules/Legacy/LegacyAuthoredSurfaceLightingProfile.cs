using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact authored material/field/resource layouts. Native inputs remain original
    // draw obligations; this profile supplies no lighting or capture producer.
    internal sealed class LegacyAuthoredSurfaceLightingProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal IReadOnlyList<int> GlobalsMasks { get; private set; }
        internal RuntimeBufferPlan Shadows { get; private set; }
        internal IReadOnlyList<int> ShadowMasks { get; private set; }
        internal bool ArrayScreenShadow { get; private set; }
        internal RuntimeBufferPlan Lightmaps { get; private set; }
        private readonly Dictionary<string, RuntimeNativeTexturePlan> textures = new Dictionary<string, RuntimeNativeTexturePlan>(StringComparer.Ordinal);
        private string family;
        private bool instancing;
        private string sourceVersion;

        internal RuntimeNativeTexturePlan Texture(string semantic) => textures.TryGetValue(semantic, out var value) ? value : null;
        internal string TextureKind(string semantic) => semantic == "_ShadowMapTexture" ? "LegacyAuthoredSurfaceShadowResource"
            : semantic == "unity_Lightmap" || semantic == "unity_LightmapInd" ? "LegacyAuthoredSurfaceLightmapResource" : "LegacyAuthoredSurfaceLightResource";

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyAuthoredSurfaceDraw", family,
                "UNFULFILLED exact Unity " + sourceVersion + " original authored surface renderer/camera/light/pass/draw contract. Preserve original selected lights, positions/directions, color/intensity/encoding, SH/probe coefficients, four-light arrays, occlusion assignment and all native field bits. Existing lighting, camera, reflection, LPPV and named-capture obligations remain independent. Preserve the complete native mixed $Globals group, authored material/renderer overrides, field types and native property resolution; never bind a replacement group over material values. Rain postpr/lightr retain their original Int32 words and compiled integer comparisons without float conversion. Preserve every original instruction, including unused light-coordinate calculations, sample/discard/BRDF/time/UV arithmetic, source selectors, dependencies and pass state. Preserve original ForwardBase/ForwardAdd/Deferred selection, additive draw order, attachments, blend/depth state, timing and source-eye/camera/target correspondence. No host URP light, reconstructed matrix, coefficient, cookie, shadow, capture, default input, pass scheduler or runtime admission is supplied; reject registration until every original obligation is fulfilled.", subshader, pass);

        internal ShaderRuntimeRequirement LightmapRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyAuthoredSurfaceLightmapProducer", family,
                "UNFULFILLED exact Unity " + sourceVersion + " original directional-lightmap draw assignment. Preserve the original renderer's mesh secondary UVs, batching preprocessing, atlas/index assignment, full Float32 unity_LightmapST at UnityLightmaps byte0, and complete source32-byte group including unread words. Preserve both exact original unity_Lightmap and unity_LightmapInd Texture2D resources, views/color conversion, mip chains, shared sampler, renderer/draw lifetime and compiled directional decode/SH mixing. Do not infer HDR coefficients, supply a default or target lightmap, rebake, reconstruct directionality, apply a CPU decode or double-apply the UV transform. This source profile supplies no original producer, assignment validator, service or native admission.", subshader, pass);

        internal ShaderRuntimeRequirement InstancingRequirement(int subshader, int pass)
            => instancing ? new ShaderRuntimeRequirement("LegacyAuthoredSurfaceInstancingCapability", family,
                "UNFULFILLED original instancing capability/selection obligation. Preserve the stored m_HasInstancingVariant=true flag; this profile qualifies only the retained static MONO/SPS programs without original instancing selectors, procedural metadata or object-instance inputs. The appended stereo instance selects an eye only and proves no original object instancing support. Preserve original native selection/capability behavior and reject ordinary runtime registration or generic provider admission until that separate contract is proved. No flag is cleared or instancing variant invented.", subshader, pass) : null;

        internal static LegacyAuthoredSurfaceLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            bool rain = Shape(properties, new[] { "lightr", "_Glossiness", "_Metallic", "_brightness", "_rotateuv", "_x", "_y", "postpr", "_rainint", "_ds", "_dis", "_texcoord" },
                new[] { 2, 3, 3, 3, 3, 2, 2, 2, 3, 3, 3, 4 });
            bool pulse = Shape(properties, new[] { "_Color", "_CustomColors", "_ReflectTex", "_UseColorScheme", "_BugTex", "_AnimationSpeed", "_Glow" },
                new[] { 0, 2, 4, 3, 4, 3, 3 });
            bool emission = Shape(properties, new[] { "_Tex_Main", "_Main_Color", "_tex4coord", "_texcoord", "__dirty" }, new[] { 4, 0, 4, 4, 2 });
            if (!rain && !pulse && !emission) return null;
            bool separateKeywords = !record["m_GlobalKeywordIndices"].IsDummy;
            RequireValid(separateKeywords
                ? record["m_KeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy
                : !record["m_KeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy,
                "Authored surface keyword representation is incomplete or ambiguous");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            if (modes.Length == 0 || modes.Length == 1 && modes[0] != "FORWARDBASE" && modes[0] != "FORWARDADD" && (!rain || modes[0] != "DEFERRED")) return null;
            Require(modes.Length == 1, "Unqualified authored surface pass mode count");
            string mode = modes[0]; bool vertex = stage == 1, additive = mode == "FORWARDADD", deferred = mode == "DEFERRED";
            Require(!cubemap && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3
                && (!separateKeywords || Items(record, "m_LocalKeywordIndices").Count == 0) && !ShaderSerializationSchema.ProceduralInstancing(pass)
                && Field(pass, "m_HasInstancingVariant").AsBool == !additive, "Unqualified authored surface stage/model/capability");
            var keys = Items(record, separateKeywords ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            var allowed = deferred ? new[] { "LIGHTPROBE_SH", "UNITY_HDR_ON", "UNITY_SINGLE_PASS_STEREO" }
                : additive ? (rain ? new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "UNITY_SINGLE_PASS_STEREO" }
                    : new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "UNITY_SINGLE_PASS_STEREO" })
                : rain ? new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN", "UNITY_SINGLE_PASS_STEREO" }
                    : new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "UNITY_SINGLE_PASS_STEREO" };
            var allowedSelectors = rain && !additive ? allowed.Concat(new[] { "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED" }).ToArray() : allowed;
            bool lightmap = keys.Contains("LIGHTMAP_ON");
            Require(keys.Contains("DIRLIGHTMAP_COMBINED") == lightmap && (!lightmap || rain && !additive && !keys.Contains("VERTEXLIGHT_ON")),
                "Unqualified authored surface directional lightmap selectors");
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(allowedSelectors.Contains)
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (vertex || !keys.Contains("VERTEXLIGHT_ON")), "Unqualified authored surface selectors");
            var lights = keys.Where(k => new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" }.Contains(k)).ToArray();
            Require(deferred ? lights.Length == 0 : lights.Length == 1 && (additive || lights[0] == "DIRECTIONAL"), "Unqualified authored surface light selection");
            var light = lights.SingleOrDefault(); bool sh = keys.Contains("LIGHTPROBE_SH"), screen = keys.Contains("SHADOWS_SCREEN"), depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE"), soft = keys.Contains("SHADOWS_SOFT");
            Require((screen ? 1 : 0) + (depth ? 1 : 0) + (cube ? 1 : 0) <= 1 && (!screen || light == "DIRECTIONAL" || light == "DIRECTIONAL_COOKIE")
                && (!depth || light == "SPOT") && (!cube || light == "POINT" || light == "POINT_COOKIE") && (!soft || depth || cube), "Unqualified authored surface shadow selection");
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count, "Duplicate authored surface buffer");
            var result = new LegacyAuthoredSurfaceLightingProfile { family = rain ? "Original2019_3SurfaceRain" : pulse ? "Original2019_3PulseEmission" : "Original2019_3ParticleEmission",
                sourceVersion = version, instancing = Field(pass, "m_HasInstancingVariant").AsBool, ArrayScreenShadow = !vertex && stereo && screen };
            result.CreateGlobals(groups, vertex, additive, deferred, rain, pulse, lightmap, light, soft && depth, name, properties);
            ValidateLighting(groups, vertex, additive, deferred, rain, lightmap, sh, keys.Contains("VERTEXLIGHT_ON"), cube, name, properties);
            result.CreateLightmaps(groups, vertex && lightmap, name, properties);
            result.CreateShadows(groups, !vertex && (screen || depth || cube), depth, depth || cube, name, properties);
            result.RequireResources(record, vertex, additive, deferred, rain, pulse, lightmap, light, sh, screen, depth, cube, stereo, name, properties);
            return result;
        }

        private void CreateGlobals(IReadOnlyList<AssetTypeValueField> groups, bool vertex, bool additive, bool deferred, bool rain, bool pulse, bool lightmap, string light, bool softSpot,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            bool transform = additive && light != "DIRECTIONAL"; int shift = softSpot ? 144 : transform ? 64 : 0;
            var material = new List<RuntimeBufferParameter>(); var native = new List<RuntimeNativeBufferMember>();
            int bytes;
            if (rain)
            {
                bytes = deferred ? lightmap ? 160 : 144 : 128 + shift;
                if (vertex) material.Add(Vector("_texcoord_ST", 112 + shift));
                else
                {
                    string[] fields = { "_rainint", "_rotateuv", "_ds", "_x", "_y", "_dis", "_Glossiness", "_Metallic", "_brightness", "postpr", "lightr" };
                    for (int i = 0; i < fields.Length; i++) material.Add(new RuntimeBufferParameter(fields[i], 64 + shift + i * 4, 1,
                        numericType: i < 9 ? UnityShaderNumericType.Float32 : UnityShaderNumericType.Int32));
                    if (!deferred) native.Add(new RuntimeNativeBufferMember(Vector("_LightColor0", 32), false,
                        "Exact original selected draw-light Float32 vector4 at byte32; preserve source color/intensity/encoding and native/material/renderer precedence. RGB is consumed and alpha unread. No host or reconstructed light color is supplied."));
                    if (softSpot) native.Add(new RuntimeNativeBufferMember(Vector("_ShadowMapTexture_TexelSize", 128), false,
                        "Exact original Float32 vector4 at byte128 for the selected original spot-shadow resource view and compiled soft-PCF footprint. Preserve all four original components, assignment and native overrides; no substituted resource dimensions or generated texel values."));
                }
            }
            else if (pulse)
            {
                bytes = 112 + shift;
                if (vertex) material.Add(Vector("_BugTex_ST", 96 + shift));
                else
                {
                    material.Add(Vector("_AnimationSpeed", 64 + shift, 1)); material.Add(Vector("_Glow", 68 + shift, 1));
                    if (!additive) material.Add(Vector("_Color", 80));
                }
            }
            else
            {
                bytes = additive ? 112 + shift : 128;
                if (vertex) { material.Add(Vector("_texcoord_ST", 96 + shift)); if (!additive) material.Add(Vector("_tex4coord_ST", 112)); }
                else { if (!additive) material.Add(Vector("_Main_Color", 64)); material.Add(Vector("_Tex_Main_ST", 80 + shift)); }
            }
            if (transform && (rain || vertex)) native.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter("unity_WorldToLight", softSpot ? 144 : 64, 4, matrixRows: 4), false,
                "Exact original per-light/per-draw Float32 4x4 unity_WorldToLight matrix, preserving all16 coefficients, stored rows, world coordinates, projection/cookie/attenuation conventions and native/material overrides. Preserve even unused original coordinate calculations. Do not reconstruct, transpose, normalize or replace the native material-containing group."));
            foreach (var field in material) RequireMaterial(field, properties);
            foreach (var field in native) Require(!properties.ContainsKey(field.Parameter.Semantic), "Authored surface native field shadows a property: " + field.Parameter.Semantic);
            var members = material.Select(f => new RuntimeNativeBufferMember(f, true, null)).Concat(native).OrderBy(m => m.Parameter.ByteOffset).ToArray();
            var actual = groups.Where(g => name(Number(g, "m_NameIndex")) == "$Globals").ToArray();
            Require(actual.Length == 1, "Authored surface requires one exact globals group");
            var masks = ValidateBuffer(actual[0], bytes, members.Select(m => m.Parameter).ToArray(), name);
            if (rain && !vertex && !deferred) masks[2] = 7;
            Globals = new RuntimeNativeBufferPlan("$Globals", bytes, System.Array.AsReadOnly(members)); GlobalsMasks = System.Array.AsReadOnly(masks);
        }

        private static void ValidateLighting(IReadOnlyList<AssetTypeValueField> groups, bool vertex, bool additive, bool deferred, bool rain, bool lightmap, bool sh, bool vertexLights, bool cube,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var fields = new List<RuntimeBufferParameter>();
            bool packedLights = vertex && !additive && !lightmap && vertexLights && (!rain || sh);
            if (packedLights) fields.AddRange(new[] { Vector("unity_4LightPosX0", 48), Vector("unity_4LightPosY0", 64), Vector("unity_4LightPosZ0", 80), Vector("unity_4LightAtten0", 96), new RuntimeBufferParameter("unity_LightColor", 112, 4, arrayCount: 8) });
            if (rain && !vertex && !deferred) fields.Add(Vector("_WorldSpaceLightPos0", 0));
            if (rain && !vertex && cube) fields.AddRange(new[] { Vector("_LightPositionRange", 16), Vector("_LightProjectionParams", 32) });
            if (sh && !additive && (!rain && vertex || rain && !vertex)) fields.AddRange(new[] { Vector("unity_SHAr", 624), Vector("unity_SHAg", 640), Vector("unity_SHAb", 656) });
            if (sh && !additive && (vertex && !lightmap || !vertex && rain && lightmap)) fields.AddRange(new[] { Vector("unity_SHBr", 672), Vector("unity_SHBg", 688), Vector("unity_SHBb", 704), Vector("unity_SHC", 720) });
            if (rain && !vertex && !deferred && !lightmap) fields.Add(Vector("unity_OcclusionMaskSelector", 736));
            var actual = groups.Where(g => name(Number(g, "m_NameIndex")) == "UnityLighting").ToArray();
            Require(actual.Length == (fields.Count == 0 ? 0 : 1), "Unqualified authored surface lighting group");
            foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Authored surface lighting field shadows a property: " + field.Semantic);
            if (actual.Length != 0) ValidateBuffer(actual[0], 768, fields.ToArray(), name);
        }

        private void CreateLightmaps(IReadOnlyList<AssetTypeValueField> groups, bool required, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var actual = groups.Where(g => name(Number(g, "m_NameIndex")) == "UnityLightmaps").ToArray();
            Require(actual.Length == (required ? 1 : 0), "Unqualified authored surface lightmap group");
            if (!required) return;
            Require(!properties.ContainsKey("unity_LightmapST"), "Authored surface native lightmap transform shadows a property");
            var fields = new[] { Vector("unity_LightmapST", 0) };
            ValidateBuffer(actual[0], 32, fields, name);
            Lightmaps = new RuntimeBufferPlan("UnityLightmaps", "_ShaderConversion_LegacyAuthoredSurfaceLightmaps_32", 32,
                System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw);
        }

        private void CreateShadows(IReadOnlyList<AssetTypeValueField> groups, bool shadow, bool depth, bool comparison, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var actual = groups.Where(g => name(Number(g, "m_NameIndex")) == "UnityShadows").ToArray();
            Require(actual.Length == (shadow ? 1 : 0), "Unqualified authored surface shadow group");
            if (!shadow) return;
            var fields = new List<RuntimeBufferParameter> { Vector("_LightShadowData", 384), Vector("unity_ShadowFadeCenterAndType", 400) };
            if (depth) fields.Add(new RuntimeBufferParameter("unity_WorldToShadow", 128, 4, matrixRows: 4, arrayCount: 4));
            foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Authored surface shadow field shadows a property: " + field.Semantic);
            var masks = ValidateBuffer(actual[0], 416, fields.ToArray(), name);
            // Comparison shadows additionally consume the original strength in x.
            masks[24] = comparison ? 13 : 12;
            Shadows = new RuntimeBufferPlan("UnityShadows", "_ShaderConversion_LegacyAuthoredSurfaceRain_Shadow" + (depth ? "Depth" : "Fade") + "_416", 416,
                fields.OrderBy(f => f.ByteOffset).ToList().AsReadOnly(), RuntimeBufferLifetime.Draw); ShadowMasks = System.Array.AsReadOnly(masks);
        }

        private void RequireResources(AssetTypeValueField record, bool vertex, bool additive, bool deferred, bool rain, bool pulse, bool lightmap, string light, bool sh, bool screen, bool depth, bool cube, bool stereo,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Items(record, "m_Samplers").Count == 0, "Unqualified authored surface inline sampler");
            var expected = new List<Tuple<string, int, int>>();
            void Add(string semantic, int dimension, int sampler) => expected.Add(Tuple.Create(semantic, dimension, sampler));
            if (!vertex && !rain) Add(pulse ? "_BugTex" : "_Tex_Main", 2, 0);
            if (!vertex && rain)
            {
                if (lightmap)
                {
                    Add("_Grab", 2, deferred ? (sh ? 2 : 1) : 2 + (sh ? 1 : 0) + (screen ? 1 : 0));
                    if (screen) Add("_ShadowMapTexture", 2, 2 + (sh ? 1 : 0));
                    Add("unity_Lightmap", 2, 0); Add("unity_LightmapInd", 2, -1);
                    if (!deferred) { Add("unity_SpecCube0", 4, 1); Add("unity_SpecCube1", 4, -1); }
                    if (sh) Add("unity_ProbeVolumeSH", 3, deferred ? 1 : 2);
                }
                else if (deferred) { Add("_Grab", 2, sh ? 1 : 0); if (sh) Add("unity_ProbeVolumeSH", 3, 0); }
                else if (!additive)
                {
                    Add("_Grab", 2, screen ? 3 : 2); if (screen) Add("_ShadowMapTexture", 2, 2);
                    Add("unity_SpecCube0", 4, 0); Add("unity_SpecCube1", 4, -1); Add("unity_ProbeVolumeSH", 3, 1);
                }
                else
                {
                    int grabSampler = depth || cube && light == "POINT_COOKIE" ? 4 : cube || screen && light == "DIRECTIONAL_COOKIE" ? 3
                        : screen ? 2 : light == "DIRECTIONAL" ? 1 : light == "SPOT" || light == "POINT_COOKIE" ? 3 : 2;
                    Add("_Grab", 2, grabSampler);
                    if (screen) Add("_ShadowMapTexture", 2, 1);
                    if (light == "POINT_COOKIE") { Add("_LightTextureB0", 2, cube ? 3 : 2); Add("_LightTexture0", 4, cube ? 2 : 1); }
                    else if (light == "SPOT") { Add("_LightTexture0", 2, depth ? 2 : 1); Add("_LightTextureB0", 2, depth ? 3 : 2); }
                    else if (light != "DIRECTIONAL") Add("_LightTexture0", 2, screen || cube ? 2 : 1);
                    Add("unity_ProbeVolumeSH", 3, 0); if (depth || cube) Add("_ShadowMapTexture", cube ? 4 : 2, 1);
                }
            }
            var actual = Items(record, "m_TextureParams"); Require(actual.Count == expected.Count, "Unqualified authored surface resource count");
            for (int slot = 0; slot < expected.Count; slot++)
            {
                var binding = expected[slot]; var found = actual.Where(t => name(Number(t, "m_NameIndex")) == binding.Item1).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == slot && Number(found[0], "m_Dim") == binding.Item2
                    && Number(found[0], "m_SamplerIndex") == binding.Item3 && !ShaderSerializationSchema.MultisampledTexture(found[0]), "Unqualified authored surface texture/sampler: " + binding.Item1);
                if (!rain) { Require(properties.TryGetValue(binding.Item1, out var property) && Number(property, "m_Type") == 4, "Authored emission texture lacks a material property"); continue; }
                Require(!properties.ContainsKey(binding.Item1), "Original surface resource cannot shadow a material property: " + binding.Item1);
                if (binding.Item1 == "unity_Lightmap" || binding.Item1 == "unity_LightmapInd")
                {
                    textures.Add(binding.Item1, new RuntimeNativeTexturePlan(binding.Item1, 2,
                        "UNFULFILLED exact original Unity " + sourceVersion + " directional-lightmap resource " + binding.Item1
                        + " at t" + slot + "/s" + binding.Item3 + ". Preserve original lightmap/indirection pairing, renderer atlas/index assignment, source secondary UVs and unity_LightmapST, resource views/color conversion, all contents/mips, shared sampler, compiled decode/SH mixing and draw lifetime. No default, rebaked or target texture, inferred coefficient, CPU decode or generic native provider fulfills this contract."));
                    continue;
                }
                if (binding.Item1 != "_ShadowMapTexture" && binding.Item1 != "_LightTexture0" && binding.Item1 != "_LightTextureB0") continue;
                string detail = "UNFULFILLED exact original Unity " + sourceVersion + " " + light + " draw resource at t" + slot + "/s" + binding.Item3 + ". ";
                if (binding.Item1 == "_ShadowMapTexture") detail += screen
                    ? (stereo ? "Supply the exact original per-eye screen attenuation in matching Texture2DArray eye0/eye1 slices. " : "Preserve the original Texture2D screen attenuation. ")
                        + "This is computed attenuation, not depth; preserve original projection, viewport, orientation, sampling time, occluders and filtering. "
                    : cube ? "Preserve the original depth-comparison TextureCube view/sampler, all faces/orientations, depth encoding, reference depth, reversed-Z projection and hard/soft filter samples. Preserve _LightPositionRange/_LightProjectionParams bits. "
                        : "Preserve the original depth-comparison Texture2D view/sampler, unity_WorldToShadow coefficients, reference depth and hard/soft PCF footprint, including original texel-size words. ";
                else detail += binding.Item1 == "_LightTextureB0" || light == "POINT"
                    ? "Preserve exact original radial attenuation Texture2D content and sampled red channel at squared original light-coordinate distance. "
                    : light == "POINT_COOKIE" ? "Preserve exact original cookie TextureCube content and sampled alpha at original transformed coordinates. "
                    : light == "SPOT" ? "Preserve exact original spot cookie Texture2D content and sampled alpha at original projected xy/w+0.5 with the original positive-z gate. "
                    : "Preserve exact original directional cookie Texture2D content and sampled alpha at original transformed xy. ";
                detail += "Preserve original resource views/color conversion, encoding, mip chains, sampler filtering/addressing, per-light/renderer/draw assignment, shadow fade/strength and realtime/baked occlusion mixing where present. The compiled sample, normalization, attenuation and material arithmetic is unchanged. No host URP resource, regenerated falloff, cookie, projection, fade, default, approximate blit, native producer or pass scheduler is equivalent or supplied. Generic native providers do not fulfill this requirement.";
                textures.Add(binding.Item1, new RuntimeNativeTexturePlan(binding.Item1, binding.Item2, detail));
            }
        }

        private static bool Shape(Dictionary<string, AssetTypeValueField> properties, string[] names, int[] types)
            => properties.Count == names.Length && names.Select((semantic, index) => properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == types[index]).All(v => v);

        private static RuntimeBufferParameter Vector(string semantic, int offset, int width = 4) => new RuntimeBufferParameter(semantic, offset, width);

        private static void RequireMaterial(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties)
        {
            if (field.Semantic.EndsWith("_ST", StringComparison.Ordinal)) Require(properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture)
                && Number(texture, "m_Type") == 4, "Authored surface transform lacks its texture: " + field.Semantic);
            else Require(properties.TryGetValue(field.Semantic, out var property) && (field.ComponentCount == 4 ? Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1
                : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3), "Authored surface field lacks its material property: " + field.Semantic);
        }

        private static int[] ValidateBuffer(AssetTypeValueField buffer, int bytes, RuntimeBufferParameter[] expected, Func<long, string> name)
        {
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(Number(buffer, "m_Size") == bytes && ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0 && vectors.Count + matrices.Count == expected.Length, "Unqualified authored surface buffer size/fields");
            RequireValid(vectors.Concat(matrices).Select(f => name(Number(f, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == expected.Length, "Duplicate authored surface field");
            var masks = new int[bytes / 16];
            foreach (var field in expected)
            {
                var found = (field.MatrixRows == 0 ? vectors : matrices).Where(f => name(Number(f, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == (int)field.NumericType
                    && Number(found[0], "m_ArraySize") == field.ArrayCount && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                    "Unqualified authored surface field: " + field.Semantic);
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++) masks[field.ByteOffset / 16 + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
