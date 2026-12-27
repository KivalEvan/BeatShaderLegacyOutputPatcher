using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class LegacyDiffuseResourceProfile
    {
        private readonly Dictionary<string, RuntimeNativeTexturePlan> textures = new Dictionary<string, RuntimeNativeTexturePlan>(StringComparer.Ordinal);
        internal RuntimeNativeTexturePlan Texture(string name) => textures.TryGetValue(name, out var value) ? value : null;
        internal bool IsScreenResource(string name) => name == "_ShadowMapTexture" || name == "_LightBuffer";
        internal string Kind(string name) => name == "_LightBuffer" ? "LegacyDiffusePrepassResource"
            : name == "_ShadowMapTexture" ? "LegacyDiffuseScreenShadowResource" : name == "unity_Lightmap" ? "LegacyDiffuseLightmapResource" : "LegacyDiffuseLightResource";

        internal static LegacyDiffuseResourceProfile Create(AssetTypeValueField record, int stage, bool stereo, string mode, string light,
            bool lightmap, bool sh, bool screen, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool instanced = false)
        {
            var result = new LegacyDiffuseResourceProfile();
            var actual = Items(record, "m_TextureParams");
            Require(Items(record, "m_Samplers").Count == 0, "Unqualified original 2019 Lambert inline samplers");
            if (stage == 1) { Require(actual.Count == 0, "Original 2019 Lambert vertex has no texture reads"); return result; }
            var expected = new List<Tuple<string, int, int, int>>();
            void Add(string semantic, int dimension, int sampler) => expected.Add(Tuple.Create(semantic, dimension, expected.Count, sampler));
            if (mode == "FORWARDBASE")
            {
                int first = lightmap && sh ? 2 : 1;
                Add("_MainTex", 2, first + (screen ? 1 : 0));
                if (screen) Add("_ShadowMapTexture", 2, first);
                if (lightmap) Add("unity_Lightmap", 2, 0);
                if (!lightmap || sh) Add("unity_ProbeVolumeSH", 3, lightmap ? 1 : 0);
            }
            else if (mode == "FORWARDADD")
            {
                int first = light == "DIRECTIONAL" ? 1 : light == "SPOT" || light == "POINT_COOKIE" ? 3 : 2;
                Add("_MainTex", 2, first);
                if (light == "POINT_COOKIE") { Add("_LightTextureB0", 2, 2); Add("_LightTexture0", 4, 1); }
                else
                {
                    if (light != "DIRECTIONAL") Add("_LightTexture0", 2, 1);
                    if (light == "SPOT") Add("_LightTextureB0", 2, 2);
                }
                Add("unity_ProbeVolumeSH", 3, 0);
            }
            else
            {
                Add("_MainTex", 2, lightmap ? (sh && mode == "DEFERRED" ? 2 : 1) : instanced && sh && mode == "DEFERRED" ? 1 : 0);
                if (mode == "PREPASSFINAL") Add("_LightBuffer", 2, lightmap ? 2 : 1);
                if (lightmap) Add("unity_Lightmap", 2, 0);
                if ((lightmap || instanced) && sh && mode == "DEFERRED") Add("unity_ProbeVolumeSH", 3, lightmap ? 1 : 0);
            }
            Require(actual.Count == expected.Count, "Unqualified original 2019 Lambert resource count");
            foreach (var binding in expected)
            {
                var found = actual.Where(t => name(Number(t, "m_NameIndex")) == binding.Item1).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Dim") == binding.Item2 && Number(found[0], "m_Index") == binding.Item3
                    && Number(found[0], "m_SamplerIndex") == binding.Item4 && !Field(found[0], "m_MultiSampled").AsBool,
                    "Unqualified original 2019 Lambert texture/sampler: " + binding.Item1);
                Require(binding.Item1 == "_MainTex" ? properties.TryGetValue("_MainTex", out var property) && Number(property, "m_Type") == 4
                    : !properties.ContainsKey(binding.Item1), "Original 2019 Lambert resource ownership mismatch: " + binding.Item1);
                string value = null;
                if (binding.Item1 == "unity_Lightmap") value = "UNFULFILLED original baked lightmap producer and renderer assignment. Retain the original Texture2D, sampler, RGBA storage/compression/view conversion, mips, filtering and addressing. Preserve the exact unity_LightmapST and unity_Lightmap_HDR bits, compiled alpha LOG/EXP power decode and subsequent RGB/material/SH arithmetic. No rebake, CPU decode, inferred coefficients, host texture or eye-dependent atlas transform.";
                if (binding.Item1 == "_LightTexture0" || binding.Item1 == "_LightTextureB0") value = "UNFULFILLED original Unity 2019.4.28f1 per-light resource producer and assignment. "
                    + (binding.Item1 == "_LightTextureB0" || light == "POINT" ? "Retain the original radial attenuation Texture2D; the compiled consumer samples red at squared original transformed-light distance. "
                        : light == "SPOT" ? "Retain the original spot-cookie Texture2D alpha, xy/w + 0.5 coordinates and positive-z gate. "
                        : light == "POINT_COOKIE" ? "Retain the original cube-cookie alpha and transformed xyz, every face and its orientation. "
                        : "Retain the original directional-cookie Texture2D alpha and transformed xy without projection division. ")
                    + "Preserve original view, sampler, mips, filtering, wrap, coordinate convention, world-to-light matrix and compiled multiplication. Do not import the different deferred-light cookie conventions or substitute a host/default resource.";
                if (binding.Item1 == "_ShadowMapTexture" || binding.Item1 == "_LightBuffer")
                {
                    value = "UNFULFILLED original Unity 2019.4.28f1 camera/pass/source-eye resource production and scheduling. "
                        + (binding.Item1 == "_ShadowMapTexture" ? "Preserve the original ordinary red-channel screen-space attenuation and compiled projection, realtime/baked occlusion and fade arithmetic; this is not a depth/comparison map. "
                            : "Preserve the original prepass lighting buffer and its producer, not scene color or a URP lighting texture. Preserve projected sampling and exact original RGB: non-HDR variants retain negative LOG2 decoding, HDR variants retain direct RGB, followed by original SH/lightmap and albedo arithmetic. Do not invent a clamp or decode on the CPU. Preserve the corresponding original prepass geometry, normal/depth attachments, lighting accumulation and HDR selection. ")
                        + (stereo ? "The compatibility SPI view is Texture2DArray: slice0 and slice1 must equal the original left/right source-eye samples under the retained projected coordinates. Existing eye plumbing changes only the resource dimension and eye coordinate, not its producer or encoding. "
                            : "The compatibility MONO view remains the original Texture2D. ")
                        + "Retain sampler/view encoding, filtering, sample timing, ownership, target correspondence and state restoration. A generic native provider, same-sized texture, host shadow buffer or successful offline conversion does not fulfill this requirement.";
                }
                // LPPV remains subject to the existing independently validated 112-byte native profile.
                if (value != null) result.textures.Add(binding.Item1, new RuntimeNativeTexturePlan(binding.Item1, binding.Item2, value));
            }
            return result;
        }
    }
}
