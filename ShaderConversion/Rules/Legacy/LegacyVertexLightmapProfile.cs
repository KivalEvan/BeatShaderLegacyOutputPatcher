using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.ShaderFields;
using AssetsTools.NET;

namespace ShaderConversion
{
    // The generated VertexLM program uses two distinct UV transforms. Only the
    // UnityLightmaps transform feeds its lightmap sample; neither is a host URP alias.
    internal sealed class LegacyVertexLightmapProfile
    {
        internal const string NativeTransform = "unity_Lightmap_ST";
        internal const string HdrSemantic = "unity_Lightmap_HDR";
        internal const string HdrValue = "Original Float32 unity_Lightmap_HDR vector at mixed $Globals byte 0. Preserve all four original bits-as-stored components and original draw assignment. The program reads only xy and retains its original LOG(sample.a), multiply by y, EXP, multiply by x and sampled RGB sequence. Do not infer coefficient defaults, gamma, storage encoding or a CPU decode. Native coefficient production remains unfulfilled.";
        internal const string TransformValue = "Original Float32 unity_Lightmap_ST at $Globals byte 32: multiply the original secondary UV by xy, then add zw. This is independent of unity_LightmapST, not composed with it. Preserve all four Float32 bit patterns and native renderer/material override resolution. Its generated output is retained even when the paired fragment does not consume it. The original producer and assignment remain unfulfilled.";
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> GlobalsMasks { get; }
        internal RuntimeNativeTexturePlan Texture { get; }
        internal bool HasHdrDecode { get; }
        private readonly string sourceVersion;
        private readonly bool singleTransform;

        private LegacyVertexLightmapProfile(bool vertex, int globalBytes, string version, bool hasSingleTransform)
        {
            sourceVersion = version;
            singleTransform = hasSingleTransform;
            HasHdrDecode = version == "2019.4.28f1";
            var masks = new int[globalBytes / 16];
            if (vertex)
            {
                masks[2] = 15;
                if (!singleTransform) masks[3] = 15;
                Buffer = new RuntimeBufferPlan("UnityLightmaps", HasHdrDecode ? "_ShaderConversion_LegacyVertexLightmaps2019_32" : version == "2018.1.6f1" || singleTransform ? "_ShaderConversion_LegacyVertexLightmaps2018_1_32" : "_ShaderConversion_LegacyVertexLightmaps_32", 32,
                    new[] { new RuntimeBufferParameter("unity_LightmapST", 0, 4) }, RuntimeBufferLifetime.Draw);
            }
            else
            {
                masks[singleTransform ? 3 : 4] = 7; // The original fragment consumes _Color RGB, not its fourth lane.
                if (HasHdrDecode) masks[0] = 3;
                if (globalBytes == 96) masks[5] = 1;
                Texture = new RuntimeNativeTexturePlan("unity_Lightmap", 2,
                    HasHdrDecode
                    ? "Original assigned lightmap Texture2D at t1 with its original s0 sampler and resource view. Preserve exact sampled RGBA, storage/compression, view color-space conversion, mip chain, filtering, addressing and draw-time renderer assignment. Preserve the compiled LOG/EXP alpha-power decode using the exact original unity_Lightmap_HDR.xy coefficients, followed by the original RGB/material arithmetic. Do not add CPU decoding, infer coefficients, or substitute a same-named, default or rebaked texture. Native texture and coefficient producers remain unfulfilled."
                    : "Original assigned lightmap Texture2D at t1 with its original s0 sampler and resource view. Preserve exact sampled values, storage/compression, view color-space conversion, mip chain, filtering, addressing and draw-time renderer assignment. Preserve compiled sampling and decode arithmetic: the observed programs use RGB directly. No unity_Lightmap_HDR field or RGBM/dLDR CPU decode is added. HALF declarations do not prove a half-float storage format. A same-named target texture, default texture or rebaked lightmap is not fulfillment.");
            }
            GlobalsMasks = System.Array.AsReadOnly(masks);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => singleTransform ? new ShaderRuntimeRequirement("LegacyVertexLightmapProducer", "unity_Lightmap",
                "UNFULFILLED original Unity " + sourceVersion + " VertexLM64 draw and lightmap assignment. Preserve original mesh secondary UVs and the exact Float32 unity_LightmapST at UnityLightmaps byte 0, including renderer lightmap index, atlas assignment and static-batch preprocessing. This family has no unity_Lightmap_ST field or second lightmap transform. Preserve the authored _MainTex_ST at mixed $Globals byte 32 and _Color at byte 48; never overwrite material or renderer overrides. Bind only the original lightmap Texture2D t1/s0, preserving its view, mip chain and sampler and the original compiled sample/multiply arithmetic; do not infer encoding or add a CPU decode. The whole UnityLightmaps32 alias is draw-lifetime with bytes 16..31 unread. Preserve MONO/SPS matrix selection, pass order, states and timing. No native producer, assignment validator, lightmap service, scheduling or runtime admission is supplied.", subshader, pass)
            : new ShaderRuntimeRequirement("LegacyVertexLightmapProducer", "unity_Lightmap",
                "UNFULFILLED Unity " + sourceVersion + " VertexLM resource, assignment and draw obligation: before each original renderer/camera/pass/draw, retain the original selected lightmap texture and sampler/view plus both original four-component Float32 UV transforms. "
                + "unity_LightmapST in UnityLightmaps byte 0 transforms secondary UV as uv * xy + zw and feeds the lightmap sample. unity_Lightmap_ST in mixed $Globals byte 32 independently transforms the same input UV; preserve that output even when unused by the paired fragment. These values operate in UV-coordinate units, not texel offsets. "
                + "Preserve original renderer lightmap indices, scale/offset assignment, mesh UVs and static-batch preprocessing together. The original producer mapping for either ST spelling is not supplied; do not assume Renderer.lightmapScaleOffset maps to either field or apply an atlas transform twice after batching. Missing original assignments/resources reject delivery, even if no baked lightmap is stored in this bundle. "
                + (HasHdrDecode
                    ? "The original compiled RGBA sample and LOG/EXP alpha-power decode, HDR coefficient multiplications, material color/texture and numeric bits remain unchanged. Supply only the exact original unity_Lightmap_HDR bits for this draw. No inferred coefficient, CPU decode, gamma/intensity/encoding transform or substitute lightmap is allowed. Retain mixed native $Globals and authored overrides without binding a replacement buffer over them. "
                    : "The original compiled sample, RGB multiplications, material color/texture, cutout/alpha behavior and numeric bits remain unchanged. Supply no HDR coefficient or inferred gamma/intensity/encoding conversion. Retain mixed native $Globals and authored overrides without binding a replacement buffer over them. ")
                + "Only the separate whole UnityLightmaps group uses the reported 32-byte draw-lifetime alias, with byte 16..31 unread. Keep original shared SPS lightmap values and the existing per-eye matrix relocation; do not invent eye-dependent atlas transforms. Preserve authored pass order and selection. No native producer, assignment validator, lightmap service, pass scheduling or runtime admission is supplied.", subshader, pass);

        internal static LegacyVertexLightmapProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties, false);

        internal static LegacyVertexLightmapProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties,
                !LegacyVertexSourceShape.IsEstablishedVersion(version)
                    && LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage));

        private static LegacyVertexLightmapProfile CreateCore(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            bool globalSourceShape)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            bool vertexLightmap = modes.Any(mode => Text(mode, "second").Equals("VertexLM", StringComparison.OrdinalIgnoreCase)
                || Text(mode, "second").Equals("VertexLMRGBM", StringComparison.OrdinalIgnoreCase));
            if (!vertexLightmap) return null;
            var groups = Items(record, "m_ConstantBuffers");
            bool nativeTransform = groups.Any(b => name(Number(b, "m_NameIndex")) == "UnityLightmaps"
                || Items(b, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == NativeTransform
                    && !properties.ContainsKey(NativeTransform) && !properties.ContainsKey("unity_Lightmap")));
            bool nativeTexture = Items(record, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "unity_Lightmap")
                && !properties.ContainsKey("unity_Lightmap");
            if (!nativeTransform && !nativeTexture) return null;
            bool original2019 = version == "2019.4.28f1";
            bool original2018 = version == "2018.1.6f1";
            Require((original2018 || version == "2018.3.10f1" || original2019 || globalSourceShape) && !cubemap && (stage == 0 || stage == 1), "Unsupported original VertexLM source version or stage/mode");
            Require(modes.Length == 1 && (Text(modes[0], "second").Equals("VertexLM", StringComparison.OrdinalIgnoreCase)
                || original2018 && Text(modes[0], "second").Equals("VertexLMRGBM", StringComparison.OrdinalIgnoreCase)), "Original lightmap binding requires the VertexLM pass");
            var keywords = Items(record, original2019 ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            if (original2019) Require(Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                && !properties.ContainsKey(HdrSemantic), "Unqualified 2019 VertexLM selector or authored HDR field");
            Require(keywords.SequenceEqual(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : new string[0])
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17), "Unsupported original VertexLM keyword/model family");
            Require(!properties.ContainsKey("unity_Lightmap") && !properties.ContainsKey(NativeTransform) && !properties.ContainsKey("unity_LightmapST"),
                "Native VertexLM inputs cannot shadow authored material properties");
            RequireValid(groups.Select(b => name(Number(b, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count, "Duplicate VertexLM buffer metadata");
            var globals = groups.Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            Require(globals.Length == 1, "VertexLM requires its exact native $Globals group");
            int globalBytes = (int)Number(globals[0], "m_Size");
            foreach (var group in groups)
            {
                var size = Number(group, "m_Size");
                RequireValid(size > 0 && size % 16 == 0, "Invalid VertexLM buffer size");
                RequireLimit(size <= 65536, "VertexLM buffer exceeds resource limit");
            }
            bool singleTransform = (original2018 || globalSourceShape) && globalBytes == 64;
            Require(globalBytes == 80 || globalBytes == 96 || singleTransform, "Unsupported VertexLM $Globals size");
            if (original2018) Require(Number(record, "m_ShaderHardwareTier") == 3 && (globalBytes == 64 || globalBytes == 80)
                && (!singleTransform || Text(modes[0], "second").Equals("VertexLM", StringComparison.OrdinalIgnoreCase)), "Unqualified 2018.1 VertexLM layout or selector");
            if (globalSourceShape) Require(Number(record, "m_ShaderHardwareTier") == 3
                && Text(modes[0], "second").Equals("VertexLM", StringComparison.OrdinalIgnoreCase),
                "Unqualified global-schema VertexLM layout or selector");
            if (original2019) Require(globalBytes == 80, "Unqualified 2019 VertexLM material group");
            bool vertex = stage == 1;
            Require(Items(globals[0], "m_MatrixParams").Count == 0 && Items(globals[0], "m_StructParams").Count == 0,
                "VertexLM $Globals has no matrices or structs");
            var vectors = Items(globals[0], "m_VectorParams");
            void FieldAt(AssetTypeValueField group, string semantic, int offset, int components)
            {
                var fields = Items(group, "m_VectorParams").Where(p => name(Number(p, "m_NameIndex")) == semantic).ToArray();
                Require(fields.Length == 1, "Missing or duplicate VertexLM field: " + semantic);
                var field = fields[0]; var array = Number(field, "m_ArraySize"); var index = Number(field, "m_Index");
                RequireValid(array >= 0 && index >= 0 && index + components * 4 <= Number(group, "m_Size"), "Invalid VertexLM field range: " + semantic);
                RequireLimit(array <= 4096, "VertexLM field array exceeds resource limit");
                Require(index == offset && Number(field, "m_Type") == 0 && Number(field, "m_Dim") == components && array == 0,
                    "Unsupported VertexLM field layout: " + semantic);
            }
            if (vertex)
            {
                Require(nativeTransform && !nativeTexture && groups.Count == (stereo ? 5 : 4) && vectors.Count == (singleTransform ? 1 : 2)
                    && Items(record, "m_TextureParams").Count == 0 && Items(record, "m_Samplers").Count == 0, "Unsupported VertexLM vertex bindings");
                if (!singleTransform) FieldAt(globals[0], NativeTransform, 32, 4);
                FieldAt(globals[0], "_MainTex_ST", singleTransform ? 32 : 48, 4);
                Require(properties.TryGetValue("_MainTex", out var material) && Number(material, "m_Type") == 4, "VertexLM requires the authored main texture transform");
                var lightmaps = groups.Where(b => name(Number(b, "m_NameIndex")) == "UnityLightmaps").ToArray();
                Require(lightmaps.Length == 1 && Number(lightmaps[0], "m_Size") == 32
                    && Items(lightmaps[0], "m_VectorParams").Count == 1 && Items(lightmaps[0], "m_MatrixParams").Count == 0 && Items(lightmaps[0], "m_StructParams").Count == 0,
                    "Unsupported original UnityLightmaps32 layout");
                FieldAt(lightmaps[0], "unity_LightmapST", 0, 4);
            }
            else
            {
                Require(!nativeTransform && nativeTexture && groups.Count == 1 && vectors.Count == (original2019 || globalBytes == 96 ? 2 : 1), "Unsupported VertexLM fragment bindings");
                if (original2019) FieldAt(globals[0], HdrSemantic, 0, 4);
                FieldAt(globals[0], "_Color", singleTransform ? 48 : 64, 4);
                Require(properties.ContainsKey("_Color"), "VertexLM fragment requires authored material color");
                if (globalBytes == 96) { FieldAt(globals[0], "_Cutoff", 80, 1); Require(properties.ContainsKey("_Cutoff"), "VertexLM cutout requires authored cutoff"); }
                var textures = Items(record, "m_TextureParams");
                Require(textures.Count == 2 && Items(record, "m_Samplers").Count == 0, "Unsupported VertexLM texture/sampler family");
                foreach (var texture in textures)
                {
                    var semantic = name(Number(texture, "m_NameIndex")); var slot = Number(texture, "m_Index"); var sampler = Number(texture, "m_SamplerIndex");
                    RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16, "Invalid VertexLM texture/sampler slot");
                    Require((semantic == "unity_Lightmap" && slot == 1 && sampler == 0 || semantic == "_MainTex" && slot == 0 && sampler == 1)
                        && Number(texture, "m_Dim") == 2 && !Field(texture, "m_MultiSampled").AsBool, "VertexLM requires original Texture2D t1/s0 and material t0/s1");
                }
                Require(textures.Select(t => name(Number(t, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == 2, "Duplicate VertexLM texture assignment");
            }
            return new LegacyVertexLightmapProfile(vertex, globalBytes, version, singleTransform);
        }
    }
}
