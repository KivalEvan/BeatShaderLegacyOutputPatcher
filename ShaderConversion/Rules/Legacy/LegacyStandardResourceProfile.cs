using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class LegacyStandardResourceProfile
    {
        private readonly Dictionary<string, RuntimeNativeTexturePlan> textures = new Dictionary<string, RuntimeNativeTexturePlan>(StringComparer.Ordinal);
        internal bool ArrayScreenShadow { get; private set; }
        internal RuntimeNativeTexturePlan Texture(string name) => textures.TryGetValue(name, out var value) ? value : null;
        internal string Kind(string name) => name == "_ShadowMapTexture" ? "LegacyStandardShadowResource"
            : name == "unity_NHxRoughness" ? "LegacyStandardBrdfResource" : "LegacyStandardLightResource";

        internal static LegacyStandardResourceProfile Create(AssetTypeValueField record, int stage, bool stereo, string mode, string light,
            bool screen, bool depth, bool cube, bool sh, bool normalMap, bool emission,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, string sourceVersion)
        {
            var result = new LegacyStandardResourceProfile { ArrayScreenShadow = stage == 0 && screen && stereo };
            var actual = Items(record, "m_TextureParams");
            Require(Items(record, "m_Samplers").Count == 0, "Unqualified original Standard inline sampler family");
            if (stage == 1) { Require(actual.Count == 0, "Original Standard vertex profile has no texture reads"); return result; }
            bool brdf = actual.Any(t => name(Number(t, "m_NameIndex")) == "unity_NHxRoughness");
            bool probe = actual.Any(t => name(Number(t, "m_NameIndex")) == "unity_ProbeVolumeSH");
            bool shadow = screen || depth || cube;
            var expected = new List<Tuple<string, int, int, int>>();
            void Add(string semantic, int dimension, int sampler) => expected.Add(Tuple.Create(semantic, dimension, expected.Count, sampler));
            if (mode == "FORWARDBASE")
            {
                Require(!brdf || !screen, "Unqualified original Standard base BRDF/shadow family");
                int firstAuthoredSampler = 1 + (probe ? 1 : 0) + (brdf ? 1 : 0);
                Add("_MainTex", 2, firstAuthoredSampler);
                int authoredSampler = firstAuthoredSampler + 1;
                if (normalMap) Add("_BumpMap", 2, authoredSampler++);
                if (screen) Add("_ShadowMapTexture", 2, 3 + (probe ? 1 : 0) + (normalMap ? 1 : 0) + (emission ? 1 : 0));
                Add("_OcclusionMap", 2, authoredSampler++);
                if (brdf) Add("unity_NHxRoughness", 2, probe ? 2 : 1);
                if (emission) Add("_EmissionMap", 2, authoredSampler);
                Add("unity_SpecCube0", 4, 0);
                if (!brdf) Add("unity_SpecCube1", 4, -1);
                if (probe) Add("unity_ProbeVolumeSH", 3, 1);
            }
            else if (mode == "DEFERRED")
            {
                Require(!brdf && !shadow && (!probe || sh), "Unqualified original Standard deferred resource family");
                int authoredSampler = probe ? 1 : 0;
                Add("_MainTex", 2, authoredSampler++);
                if (normalMap) Add("_BumpMap", 2, authoredSampler++);
                Add("_OcclusionMap", 2, authoredSampler++);
                if (emission) Add("_EmissionMap", 2, authoredSampler);
                if (probe) Add("unity_ProbeVolumeSH", 3, 0);
            }
            else
            {
                Require(!brdf || !screen, "Unqualified original Standard additive screen/BRDF family");
                Require(!probe || !brdf || !shadow, "Unqualified original Standard additive probe/BRDF/shadow family");
                int sampler = (probe ? 1 : 0) + (brdf ? 1 : 0) + (depth || cube ? 1 : 0);
                Add("_MainTex", 2, sampler++);
                if (normalMap) Add("_BumpMap", 2, sampler++);
                if (screen) Add("_ShadowMapTexture", 2, sampler++);
                if (light == "POINT_COOKIE")
                {
                    Add("_LightTextureB0", 2, sampler + 1);
                    Add("_LightTexture0", 4, sampler);
                }
                else
                {
                    if (light != "DIRECTIONAL") Add("_LightTexture0", 2, sampler++);
                    if (light == "SPOT") Add("_LightTextureB0", 2, sampler);
                }
                if (brdf) Add("unity_NHxRoughness", 2, depth || cube ? 0 : probe ? 1 : 0);
                if (probe) Add("unity_ProbeVolumeSH", 3, 0);
                if (depth || cube) Add("_ShadowMapTexture", cube ? 4 : 2, brdf || probe ? 1 : 0);
            }
            Require(actual.Count == expected.Count, "Unqualified original Standard resource count");
            foreach (var binding in expected)
            {
                var matches = actual.Where(t => name(Number(t, "m_NameIndex")) == binding.Item1).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Dim") == binding.Item2 && Number(matches[0], "m_Index") == binding.Item3
                    && Number(matches[0], "m_SamplerIndex") == binding.Item4 && !ShaderSerializationSchema.MultisampledTexture(matches[0]),
                    "Unqualified original Standard texture/sampler layout: " + binding.Item1);
                bool material = binding.Item1 == "_MainTex" || binding.Item1 == "_OcclusionMap" || binding.Item1 == "_BumpMap" || binding.Item1 == "_EmissionMap";
                Require(material ? properties.TryGetValue(binding.Item1, out var property) && Number(property, "m_Type") == 4
                    : !properties.ContainsKey(binding.Item1), "Original Standard resource/material ownership mismatch: " + binding.Item1);
                string value = null;
                if (binding.Item1 == "_LightTexture0" || binding.Item1 == "_LightTextureB0")
                {
                    bool attenuation = binding.Item1 == "_LightTextureB0" || light == "POINT";
                    value = "UNFULFILLED original Unity " + sourceVersion + " " + light + " light resource at t" + binding.Item3 + "/s" + binding.Item4 + ". "
                        + (attenuation ? "Retain the exact original radial attenuation Texture2D and sampled red channel at squared original light-coordinate distance. "
                            : light == "POINT_COOKIE" ? "Retain the exact original cookie TextureCube and sampled alpha at original transformed light coordinates. "
                            : light == "SPOT" ? "Retain the exact original spot cookie Texture2D and sampled alpha at original projected xy/w+0.5, including the compiled positive-z gate. "
                            : "Retain the exact original directional cookie Texture2D and sampled alpha at original transformed xy. ")
                        + "Preserve original content, view/color-space conversion, mip chain, sampler filtering/addressing and per-light/draw assignment. These are ordinary samples, not comparison shadows. Preserve the associated original unity_WorldToLight matrix and compiled attenuation/BRDF arithmetic. No generated falloff curve, inverse-range formula, host light/cookie, default texture or reconstructed resource is supplied or equivalent proof.";
                }
                if (binding.Item1 == "unity_NHxRoughness")
                    value = "UNFULFILLED original Unity " + sourceVersion + " BRDF lookup unity_NHxRoughness Texture2D at t" + binding.Item3 + "/s" + binding.Item4
                        + ". Preserve exact original lookup contents, red-channel encoding, resource view, mip chain and sampler plus compiled coordinates and arithmetic. It remains a shared Texture2D for MONO and SPI. Do not replace it with analytic BRDF arithmetic, regenerate it, change gamma, guess a format or use a host/default texture. Original production and assignment remain unfulfilled.";
                if (binding.Item1 == "_ShadowMapTexture")
                    value = "UNFULFILLED original Unity " + sourceVersion + " " + (screen ? "screen-space attenuation" : cube ? "point cube-depth comparison" : "spot-depth comparison")
                        + " shadow resource at t" + binding.Item3 + "/s" + binding.Item4 + ". "
                        + (screen ? (stereo ? "The compatibility SPI sample uses a Texture2DArray with exact original per-eye attenuation in the corresponding slices. " : "The compatibility MONO sample retains its original Texture2D attenuation view. ")
                            + "This is already-computed attenuation, not depth or a comparison texture. Preserve original projection, viewport, orientation, sampling time, original occluders and source-eye correspondence. "
                            : cube ? "Retain the original depth-comparison TextureCube view and comparison sampler. Keep all cube faces, face orientation, original depth encoding, light projection, reversed-Z behavior, reference depth and compiled soft-filter samples unchanged. Preserve exact original _LightPositionRange and _LightProjectionParams bits. Do not reinterpret this measured comparison resource as an encoded ordinary-color cube. "
                            : "Retain the original depth-comparison Texture2D view and comparison sampler. Preserve original unity_WorldToShadow matrices, projection, comparison/reference depth and compiled hard/soft PCF footprint, including _ShadowMapTexture_TexelSize where reported. ")
                        + "Preserve exact original shadow strength and fade values at their reported alias offsets, including _LightShadowData and unity_ShadowFadeCenterAndType when present. Keep original realtime/baked occlusion blending, target selection, per-light/per-renderer assignment, lifetime and state restoration. No URP shadow map, host global, cascade reconstruction, guessed bias/filter/default, native producer or pass scheduler is supplied. A generic native resource provider does not fulfill this requirement.";
                if (value != null) result.textures.Add(binding.Item1, new RuntimeNativeTexturePlan(binding.Item1, binding.Item2, value));
            }
            return result;
        }
    }
}
