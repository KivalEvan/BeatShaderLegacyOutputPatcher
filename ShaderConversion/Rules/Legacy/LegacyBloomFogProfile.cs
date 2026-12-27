using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // One complete ForwardBase/ShadowCaster contract. Resource names identify
    // original semantics, never a Shader identity or an actual native texture.
    internal static class LegacyBloomFogProfile
    {
        internal const string TextureName = "_BloomPrePassTexture";
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO", Bloom = "ENABLE_BLOOM_FOG";

        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (version != "2019.3.15f1") return false;
            var form = Field(tree, "m_ParsedForm");
            if (Items(Field(form, "m_PropInfo"), "m_Props").Any(p => Text(p, "m_Name") == TextureName)) return false;
            foreach (var pass in Items(form, "m_SubShaders").SelectMany(s => Items(s, "m_Passes")))
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                foreach (var texture in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                    .SelectMany(s => Items(Field(pass, s), "m_SubPrograms")).SelectMany(r => Items(r, "m_TextureParams")))
                    if (names.TryGetValue(Number(texture, "m_NameIndex"), out var name) && name == TextureName) return true;
            }
            return false;
        }

        internal static void RequireOwner(AssetTypeValueField tree, Dictionary<string, AssetTypeValueField> properties)
        {
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2, "Original bloom fog requires complete ForwardBase/ShadowCaster ownership");
            foreach (string name in new[] { TextureName, "_StereoCameraEyeOffset", "_CustomFogAttenuation", "_CustomFogOffset", "_CustomFogTextureToScreenRatio" })
                Require(!properties.ContainsKey(name), "Original bloom fog native/material ownership differs: " + name);
            foreach (string name in new[] { "_MainTex", "_FragColDistortionTex" })
                Require(properties.TryGetValue(name, out var p) && Number(p, "m_Type") == 4 && Number(p, "m_Flags") == 0
                    && Number(Field(p, "m_DefTexture"), "m_TexDim") == 2, "Original bloom fog material texture differs: " + name);
            Require(properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0 && Number(color, "m_Flags") == 64,
                "Original bloom fog requires its authored HDR color");
            var passes = Items(subs[0], "m_Passes");
            for (int pi = 0; pi < passes.Count; pi++)
            {
                var pass = passes[pi];
                var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                    && modes.Length == 1 && modes[0].Equals(pi == 0 ? "ForwardBase" : "ShadowCaster", StringComparison.OrdinalIgnoreCase)
                    && Field(pass, "m_HasInstancingVariant").AsBool == (pi == 0) && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                    "Unqualified original bloom fog pass topology");
                Require(new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0),
                    "Unqualified original bloom fog stage");
                var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var globals = pi == 1 ? new[] { Stereo, Bloom, "SHADOWS_CUBE" }
                        : stage == "progVertex" ? new[] { Stereo, Bloom, "LIGHTPROBE_SH", "SHADOWS_SCREEN", "VERTEXLIGHT_ON" }
                        : new[] { Stereo, Bloom, "LIGHTPROBE_SH", "SHADOWS_SCREEN" };
                    var locals = pi == 0 && stage == "progFragment" ? new[] { "_FRAGCOLALTMASKSETUPMODE_ON", "_ALFRAGCOLFLICKERSWAP_ON" } : new string[0];
                    var records = Items(Field(pass, stage), "m_SubPrograms");
                    var selectors = new HashSet<int>();
                    foreach (var record in records)
                    {
                        var g = Items(record, "m_GlobalKeywordIndices").Select(k => names[Number(k)]).ToArray();
                        var l = Items(record, "m_LocalKeywordIndices").Select(k => names[Number(k)]).ToArray();
                        string required = pi == 0 ? "DIRECTIONAL" : g.Contains("SHADOWS_CUBE") ? "SHADOWS_CUBE" : "SHADOWS_DEPTH";
                        Require(g.Contains(required) && g.Distinct().Count() == g.Length && l.Distinct().Count() == l.Length
                            && g.All(k => globals.Contains(k) || k == required) && l.All(locals.Contains), "Unqualified original bloom fog selectors");
                        int bits = 0;
                        for (int i = 0; i < globals.Length; i++) if (g.Contains(globals[i])) bits |= 1 << i;
                        for (int i = 0; i < locals.Length; i++) if (l.Contains(locals[i])) bits |= 1 << (globals.Length + i);
                        Require(selectors.Add(bits), "Duplicate original bloom fog selector");
                    }
                    Require(selectors.SetEquals(Enumerable.Range(0, 1 << (globals.Length + locals.Length))), "Incomplete original bloom fog selector cohort");
                }
            }
        }

        internal static void RequireRecord(AssetTypeValueField record, int stage, bool stereo, int pass, Func<long, string> name)
        {
            bool vertex = stage == 1;
            Require((vertex || stage == 0) && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 4075,
                "Unqualified original bloom fog stage/model");
            if (pass != 0) return; // The existing typed ShadowCaster profile validates its complete groups and reads.
            bool bloom = Items(record, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == Bloom);
            var groups = Items(record, "m_ConstantBuffers");
            var expected = vertex ? (stereo ? new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" })
                : stereo ? new[] { "$Globals", "UnityPerCamera", "UnityStereoGlobals", "UnityStereoEyeIndex" } : new[] { "$Globals", "UnityPerCamera" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected), "Unqualified original bloom fog groups");
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; string semantic = expected[i];
                var binding = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(binding.Length == 1, "Invalid original bloom fog buffer binding");
                Require(Number(binding[0], "m_Index") == i, "Unqualified original bloom fog buffer slot");
                if (semantic != "$Globals") continue;
                var fields = vertex ? new[] { "_StereoCameraEyeOffset:48:1" }
                    : bloom ? new[] { "_CustomFogAttenuation:52:1", "_CustomFogOffset:56:1", "_CustomFogTextureToScreenRatio:68:2", "_Color:192:4" }
                    : new[] { "_CustomFogAttenuation:52:1", "_CustomFogOffset:56:1", "_Color:192:4" };
                Require(Number(group, "m_Size") == 1440 && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0
                    && Items(group, "m_VectorParams").All(p => Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0)
                    && Items(group, "m_VectorParams").Select(p => name(Number(p, "m_NameIndex")) + ":" + Number(p, "m_Index") + ":" + Number(p, "m_Dim")).SequenceEqual(fields),
                    "Unqualified original bloom fog native globals");
            }
            var textures = Items(record, "m_TextureParams");
            var textureNames = vertex ? new string[0] : bloom ? new[] { TextureName, "_MainTex", "_FragColDistortionTex" } : new[] { "_MainTex", "_FragColDistortionTex" };
            Require(textures.Count == textureNames.Length, "Unqualified original bloom fog texture cohort");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool
                    && Number(textures[i], "m_SamplerIndex") == (bloom && i == 0 ? 0 : -1), "Unqualified original bloom fog resource binding");
            var samplers = Items(record, "m_Samplers");
            Require(samplers.Count == (vertex ? 0 : 2) && samplers.Select((s, i) => Number(s, "sampler") == 2 - i
                && Number(s, "bindPoint") == i + (bloom ? 1 : 0)).All(v => v), "Unqualified original bloom fog inline samplers");
        }

        internal static RuntimeNativeTexturePlan Texture() => new RuntimeNativeTexturePlan(TextureName, 2,
            "UNFULFILLED original 2019.3 bloom-fog prepass Texture2D at t0/s0, not an authored material property. Preserve the actual source producer/resource identity, texels, encoding, sampler/addressing, format, extent, orientation, viewport, camera/eye correspondence, production timing, draw order and lifetime. The label and dimension do not prove identity. Preserve the original sample and custom coordinates: vertex TEXCOORD9.xy/w at register5, with the original signed eye offset in x, then (uv-0.5)*_CustomFogTextureToScreenRatio+0.5 in the fragment. The custom native Float32 values at Globals byte48 and byte68 are not reconstructed stereo packing or texture dimensions. Retain the complete 1440-byte native mixed group, all stored words and material/renderer precedence without replacement or zeroed padding. Preserve source fog distance/attenuation/offset, RGB interpolation, discard and zero output alpha, all enabled/disabled selectors, and original ShadowCaster ownership separately. Unity's packed TEXCOORD8 at register4 is not the bloom coordinate. No URP bloom/opaque texture, array conversion, generated/default resource, guessed value, provider approval, new scheduler or runtime admission is supplied.");

        internal static void ValidateProgram(int stage, bool stereo, byte[] dxbc, StageConversionReport report)
        {
            if (stage == 0)
            {
                Require(!report.WritesFragmentDepth && report.StereoTextureSampleCount == 0
                    && report.OriginalInputs.Where(i => i.ConsumedMask != 0).All(i => i.Register == 5 && i.Semantic == "TEXCOORD" && i.SemanticIndex == 9 && i.ConsumedMask == 11
                        || i.Register == 6 && i.Semantic == "TEXCOORD" && i.SemanticIndex == 10 && i.ConsumedMask == 7
                        || i.Register == 7 && i.Semantic == "TEXCOORD" && i.SemanticIndex == 11 && i.ConsumedMask == 3),
                    "Unqualified original bloom fog consumer interface");
                return;
            }
            if (!stereo) return;
            // The generic stereo rule replaces two scale/offset reads with identity.
            // This producer suffix proves those reads affect only dead TEXCOORD8,
            // never live TEXCOORD9. A metadata match alone cannot establish that.
            Require(report.IdentityScaleOffsetReadCount == 2, "Unqualified bloom fog packed-coordinate use");
            uint[] words = null;
            for (int i = 0; i < BitConverter.ToUInt32(dxbc, 28); i++)
            {
                int at = checked((int)BitConverter.ToUInt32(dxbc, 32 + i * 4));
                string tag = Encoding.ASCII.GetString(dxbc, at, 4);
                if (tag != "SHDR" && tag != "SHEX") continue;
                int bytes = checked((int)BitConverter.ToUInt32(dxbc, at + 4));
                words = Enumerable.Range(0, bytes / 4).Select(n => BitConverter.ToUInt32(dxbc, at + 8 + n * 4)).ToArray();
            }
            var suffix = CoordinateSuffix.SelectMany(i => i).ToArray();
            Require(words != null && words.Length >= suffix.Length && words.Skip(words.Length - suffix.Length).SequenceEqual(suffix),
                "Unproved bloom fog live/dead coordinate separation");
        }

        // Structural SM4 operand patterns, not Shader names, payload hashes or owner IDs.
        // The suffix fixes the register/lane def-use proof; preceding source arithmetic is retained.
        private static readonly uint[][] CoordinateSuffix = {
            new uint[] { 0x08000038,0x00100012,0,0x0010001a,1,0x0020800a,1,4 }, // projected y * ProjectionParams.x
            new uint[] { 0x07000038,0x00100082,0,0x0010000a,0,0x00004001,0x3f000000 },
            new uint[] { 0x0a000038,0x00100052,0,0x00100306,1,0x00004002,0x3f000000,0,0x3f000000,0 },
            new uint[] { 0x07000000,0x00100032,0,0x00100aa6,0,0x001000c6,0 }, // unpacked projected xy in r0.xy
            new uint[] { 0x06000036,0x00100042,0,0x0020800a,4,0 },
            new uint[] { 0x0a000038,0x00100032,1,0x00100ff6,1,0x06208ae6,3,66,0x0010002a,0 }, // packing temporary r1.xy
            new uint[] { 0x0c000032,0x00102032,4,0x00100046,0,0x06208046,3,66,0x0010002a,0,0x00100046,1 }, // only consumer: dead o4.xy
            new uint[] { 0x05000036,0x001020c2,4,0x00100ea6,1 },
            new uint[] { 0x05000036,0x001020c2,5,0x00100ea6,1 },
            new uint[] { 0x0600002b,0x00100042,0,0x0020800a,4,0 }, // original int-to-float eye
            new uint[] { 0x09000000,0x00100082,0,0x0020800a,0,3,0x0020800a,0,3 },
            new uint[] { 0x0b000032,0x00100042,0,0x0010002a,0,0x0010003a,0,0x8020800a,0x41,0,3 }, // (2*eye-1)*native offset
            new uint[] { 0x09000032,0x00102012,5,0x0010003a,1,0x0010002a,0,0x0010000a,0 },
            new uint[] { 0x05000036,0x00102022,5,0x0010001a,0 }, // live o5.xy, no r1.xy dependency
            new uint[] { 0x05000036,0x00102032,7,0x00101046,3 },
            new uint[] { 0x08000036,0x001020c2,7,0x00004002,0,0,0,0 },
            new uint[] { 0x05000036,0x001020f2,8,0x00101e46,4 },
            new uint[] { 0x05000036,0x001020f2,9,0x00101e46,0 },
            new uint[] { 0x0100003e }
        };
    }
}
