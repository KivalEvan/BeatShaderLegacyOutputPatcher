using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact original constant-buffer layouts, not an implementation of Unity's light selection.
    internal sealed class LegacyParticleLightingProfile
    {
        internal const string LightColor = "_LightColor0";
        internal const string LightColorValue = "Exact original per-draw Float32 _LightColor0 at $Globals byte 32, vector4. Preserve original selected-light color/intensity/encoding bits and native material/renderer/global override precedence. RGB is consumed by the original compiled lighting; alpha is unread. No URP light, multiplied/reconstructed color, gamma conversion, zero or default is equivalent proof. The separate LegacyParticleLightingProducer obligation remains unfulfilled.";
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> LightingMasks { get; }
        internal IReadOnlyList<int> GlobalsMasks { get; }
        internal RuntimeBufferPlan ShadowBuffer { get; private set; }
        internal IReadOnlyList<int> ShadowMasks { get; private set; }
        internal bool ScreenShadow { get; private set; }
        internal RuntimeNativeTexturePlan LightingTexture { get; private set; }

        private LegacyParticleLightingProfile(string family, RuntimeBufferParameter[] fields, int[] lightingMasks, int[] globalsMasks)
        {
            Buffer = new RuntimeBufferPlan("UnityLighting", "_ShaderConversion_LegacyParticleLighting_" + family + "_768", 768,
                System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw);
            LightingMasks = System.Array.AsReadOnly(lightingMasks);
            GlobalsMasks = System.Array.AsReadOnly(globalsMasks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyParticleLightingProducer", Buffer.BindingName,
                "UNFULFILLED original Unity 2018.3.10f1 per-renderer/camera/light/pass/draw lighting input obligation. Bind the exact original Float32 fields to the reported whole UnityLighting draw-lifetime alias, never a host UnityLighting or URP light buffer. "
                + "Preserve the original selected light, _WorldSpaceLightPos0 direction/position convention, _LightColor0 color and intensity encoding, and unity_OcclusionMaskSelector used with the original occlusion resource. Do not reconstruct lighting, infer channel masks, choose another light or supply zero/default coefficients. "
                + "SHAr/g/b hold the original dot-product coefficients for (nx,ny,nz,1). SHBr/g/b hold coefficients for (nx*ny,ny*nz,nz*nz,nz*nx); SHC.rgb multiplies nx*nx-ny*ny. Preserve the original ambient/probe selection, interpolation, normalization and coefficient bit patterns. Do not regenerate coefficients from a sky, ambient color, target probe or CPU approximation. "
                + "Keep compiled SH polynomial, clamping, gamma, light-color, occlusion and material arithmetic unchanged. Mixed $Globals retains original native property resolution and authored material/renderer overrides without a replacement constant buffer. Preserve source shared SPS lighting values and the existing per-eye camera/matrix relocation. "
                + "This obligation does not supply shadow resources, screen-shadow projection, probe delivery, deferred attachments, light selection, pass scheduling or any native service. Those independent original responsibilities remain required. Reject native registration until every obligation is fulfilled.", subshader, pass);

        internal static LegacyParticleLightingProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            // The sparse SH/occlusion declarations also occur in authored surface
            // shaders. Only this exact release may enter the particle contract.
            if (version != "2018.3.10f1") return null;
            var groups = Items(record, "m_ConstantBuffers");
            var lighting = groups.Where(b => name(Number(b, "m_NameIndex")) == "UnityLighting").ToArray();
            var globals = groups.Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (lighting.Length == 0 || globals.Length != 1) return null;
            var bytes = Number(globals[0], "m_Size");
            if (bytes != 112 && bytes != 128) return null;
            var fields = Items(lighting[0], "m_VectorParams");
            var semantics = fields.Select(p => name(Number(p, "m_NameIndex"))).ToArray();
            bool sh = semantics.Any(n => n == "unity_SHAr" || n == "unity_SHBr");
            bool directional = semantics.Contains("unity_OcclusionMaskSelector");
            if (!sh && !directional) return null;
            Require(version == "2018.3.10f1" && !cubemap && (sh ? stage == 1 : stage == 0), "Unqualified original particle lighting version/stage");
            RequireValid(lighting.Length == 1, "Duplicate particle lighting buffer");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "second")).ToArray();
            Require(modes.Length == 1, "Particle lighting requires one original pass mode");
            bool deferred = modes[0].Equals("Deferred", StringComparison.OrdinalIgnoreCase);
            Require(modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) || sh && deferred, "Unqualified original particle lighting pass");
            var keywords = Items(record, "m_KeywordIndices").Select(p => name(Number(p))).ToArray();
            var allowed = deferred ? new[] { "LIGHTPROBE_SH", "UNITY_HDR_ON", "UNITY_SINGLE_PASS_STEREO" }
                : new[] { "DIRECTIONAL", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "UNITY_SINGLE_PASS_STEREO", "ALPHATRANSMITANCE_ON", "DISTANCEFADE_ON" };
            Require(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length && keywords.All(allowed.Contains)
                && keywords.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (deferred || keywords.Contains("DIRECTIONAL"))
                && keywords.Contains("ALPHATRANSMITANCE_ON") == keywords.Contains("DISTANCEFADE_ON")
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17), "Unqualified original particle lighting keywords/model");

            RuntimeBufferParameter Vector(string semantic, int offset, int width = 4) => new RuntimeBufferParameter(semantic, offset, width);
            RuntimeBufferParameter[] expectedLighting;
            string family;
            if (sh)
            {
                Require(!keywords.Contains("ALPHATRANSMITANCE_ON") && !directional, "Mixed particle SH/light family is unqualified");
                bool l2 = keywords.Contains("SHADOWS_SCREEN");
                expectedLighting = new[] { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" }
                    .Select((semantic, index) => Vector(semantic, 624 + index * 16)).Skip(l2 ? 3 : 0).ToArray();
                family = l2 ? "SHL2" : "SH9";
            }
            else
            {
                expectedLighting = new[] { Vector("_WorldSpaceLightPos0", 0), Vector("unity_OcclusionMaskSelector", 736) };
                family = "DirectionalOcclusion";
            }
            var lightingMasks = Validate(lighting[0], 768, expectedLighting, name);
            foreach (var field in expectedLighting) Require(!properties.ContainsKey(field.Semantic), "Original engine lighting cannot shadow a material property: " + field.Semantic);
            if (sh) lightingMasks[45] = 7;
            else lightingMasks[0] = 7;

            var expectedGlobals = new List<RuntimeBufferParameter>();
            if (sh)
            {
                Require(bytes == (deferred ? 128 : 112), "Unqualified SH mixed-global byte size");
                expectedGlobals.Add(Vector("_MainTex_ST", 80));
                Require(properties.TryGetValue("_MainTex", out var main) && Number(main, "m_Type") == 4, "Original SH requires an authored main texture");
            }
            else
            {
                expectedGlobals.Add(Vector(LightColor, 32));
                Require(!properties.ContainsKey(LightColor), "Original native light color cannot shadow an authored material property");
                if (bytes == 112)
                {
                    Require(!keywords.Contains("ALPHATRANSMITANCE_ON"), "Unqualified cutout/transmittance family");
                    expectedGlobals.Add(Vector("_Cutoff", 96, 1));
                }
                else
                {
                    Require(!keywords.Contains("SHADOWS_SCREEN"), "Unqualified particle screen-shadow family");
                    expectedGlobals.Add(Vector("_Thickness", 64, 1));
                    if (keywords.Contains("ALPHATRANSMITANCE_ON"))
                    { expectedGlobals.Add(Vector("_AlphaInfluence", 68, 1)); expectedGlobals.Add(Vector("_AlphaContrast", 72, 1)); }
                    expectedGlobals.Add(Vector("_TintColor", 96));
                }
                foreach (var field in expectedGlobals.Where(f => f.Semantic != LightColor))
                {
                    Require(properties.TryGetValue(field.Semantic, out var property), "Particle lighting requires original authored material field: " + field.Semantic);
                    var kind = Number(property, "m_Type");
                    Require(field.ComponentCount == 1 ? kind == 2 || kind == 3 : kind == 0 || kind == 1, "Unqualified particle material property shape");
                }
            }
            var globalMasks = Validate(globals[0], (int)bytes, expectedGlobals.ToArray(), name);
            if (!sh) globalMasks[2] = 7;
            var result = new LegacyParticleLightingProfile(family, expectedLighting, lightingMasks, globalMasks);
            if (!sh && bytes == 112)
            {
                result.ScreenShadow = keywords.Contains("SHADOWS_SCREEN");
                var textureName = result.ScreenShadow ? "_ShadowMapTexture" : "unity_NHxRoughness";
                Require(!properties.ContainsKey(textureName), "Native particle lighting resource cannot shadow a material property");
                var textures = Items(record, "m_TextureParams").Where(t => name(Number(t, "m_NameIndex")) == textureName).ToArray();
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 2 && Number(textures[0], "m_Index") == 1
                    && Number(textures[0], "m_SamplerIndex") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                    "Unqualified original particle lighting texture/sampler");
                if (result.ScreenShadow)
                {
                    var shadowGroups = groups.Where(b => name(Number(b, "m_NameIndex")) == "UnityShadows").ToArray();
                    Require(shadowGroups.Length == 1, "Screen-shadow variant requires its original fade group");
                    var shadowFields = new[] { Vector("_LightShadowData", 384), Vector("unity_ShadowFadeCenterAndType", 400) };
                    foreach (var field in shadowFields) Require(!properties.ContainsKey(field.Semantic), "Native shadow fade cannot shadow a material property");
                    var shadowMasks = Validate(shadowGroups[0], 416, shadowFields, name);shadowMasks[24] = 12;
                    result.ShadowMasks = System.Array.AsReadOnly(shadowMasks);
                    result.ShadowBuffer = new RuntimeBufferPlan("UnityShadows", "_ShaderConversion_LegacyParticleShadowFade_416", 416,
                        System.Array.AsReadOnly(shadowFields), RuntimeBufferLifetime.Draw);
                }
                else
                {
                    Require(!groups.Any(b => name(Number(b, "m_NameIndex")) == "UnityShadows"), "Non-screen particle family cannot consume shadow fade");
                    result.LightingTexture = new RuntimeNativeTexturePlan(textureName, 2,
                        "UNFULFILLED original Unity 2018.3.10f1 unity_NHxRoughness BRDF lookup Texture2D at t1/s2. Supply the exact original lookup content, resource view, encoding, mip chain and sampler; preserve original roughness/reflectance coordinates and sampled red-channel arithmetic. No analytic BRDF, regenerated lookup, URP texture, gamma change, white/black fallback or guessed format is equivalent. The shared original resource is not a screen texture and remains Texture2D for both MONO and SPI. Native producer and assignment are unverified.");
                }
            }
            return result;
        }

        internal ShaderRuntimeRequirement ScreenShadowRequirement(int subshader, int pass, bool stereo)
            => new ShaderRuntimeRequirement("LegacyParticleScreenShadow", "_ShadowMapTexture",
                "UNFULFILLED original Unity 2018.3.10f1 directional screen-shadow attenuation and fade contract, not a URP shadow-map service. Preserve the original per-camera/light/draw attenuation samples and sampling time, occluders, light selection, projection, viewport, target orientation, filtering, mip behavior, resource view and sampler at t1/s2. "
                + (stereo ? "Compatibility SPI removes the original double-wide eye scale/offset from homogeneous screen coordinates and samples a Texture2DArray with eye0/eye1 slices. Supply each slice so every original eye's projected sample and filtering footprint returns exactly its original attenuation; a depth array or approximate blit is not proof. " : "Compatibility MONO retains the original projected Texture2D attenuation sample. ")
                + "Bind exact original Float32 _LightShadowData.zw at bytes392/396 and unity_ShadowFadeCenterAndType.xyzw at byte400 of the reported draw-lifetime fade alias. The original program retains view-distance/distance-blend/saturate arithmetic and realtime/baked-occlusion mixing. Do not reinterpret attenuation as depth, compare it again, regenerate fade from host shadow settings or substitute global host UnityShadows. Preserve native/material override precedence and restore state after the draw. No native producer, resource assignment or runtime admission is supplied.", subshader, pass);

        private static int[] Validate(AssetTypeValueField group, int expectedBytes, RuntimeBufferParameter[] expected, Func<long, string> name)
        {
            var size = Number(group, "m_Size");
            RequireValid(size > 0 && size % 16 == 0, "Invalid particle buffer size");
            RequireLimit(size <= 65536, "Particle buffer exceeds byte limit");
            var fields = Items(group, "m_VectorParams");
            RequireValid(fields.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == fields.Count, "Duplicate particle lighting field");
            Require(size == expectedBytes && fields.Count == expected.Length && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0, "Unqualified particle lighting group layout");
            var masks = new int[(int)size / 16];
            foreach (var field in fields)
            {
                var semantic = name(Number(field, "m_NameIndex"));var descriptor = expected.SingleOrDefault(p => p.Semantic == semantic);
                var offset = Number(field, "m_Index");var count = Number(field, "m_ArraySize");
                RequireValid(offset >= 0 && offset % 4 == 0 && count >= 0, "Invalid particle field range");
                RequireLimit(count <= 4096, "Particle field exceeds array limit");
                Require(descriptor != null && offset == descriptor.ByteOffset && count == 0 && Number(field, "m_Type") == 0 && Number(field, "m_Dim") == descriptor.ComponentCount, "Unqualified particle field: " + semantic);
                masks[(int)offset / 16] |= ((1 << descriptor.ComponentCount) - 1) << ((int)offset % 16 / 4);
            }
            return masks;
        }
    }
}
