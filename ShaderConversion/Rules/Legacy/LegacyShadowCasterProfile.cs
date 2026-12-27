using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The measured D3D11 cube variants use depth textures, not radial-distance color.
    // Shadow VP values must never come from the ordinary camera/stereo buffer aliases.
    internal sealed partial class LegacyShadowCasterProfile
    {
        private readonly Dictionary<string, int[]> masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        private readonly bool stereo, cube;
        private readonly string aliasPrefix;
        private readonly string sourceVersion;
        private readonly bool standardAlpha;
        private readonly bool legacyPosition;
        private readonly bool customDiscard;
        private readonly bool surfaceShadow;
        internal bool StereoViewProjection { get; private set; } = true;
        internal bool StereoScaleOffset { get; private set; }
        internal bool StereoCameraPosition { get; private set; }
        internal RuntimeNativeTexturePlan DitherTexture { get; private set; }

        private LegacyShadowCasterProfile(bool stereo, bool cube, string version, bool standardAlpha, bool legacyPosition, bool customDiscard = false, bool surfaceShadow = false)
        {
            this.stereo = stereo; this.cube = cube;
            this.standardAlpha = standardAlpha;
            this.customDiscard = customDiscard;
            this.surfaceShadow = surfaceShadow;
            this.legacyPosition = legacyPosition;
            sourceVersion = version;
            var versionAlias = version == "2019.4.28f1" || version == "2019.3.15f1" ? "2019"
                : LegacyStandardLightingProfile.IsQualified2019Version(version) ? version.Replace(".", "_").Replace("f1", "")
                    : version == "2018.1.6f1" ? "2018_1" : "";
            aliasPrefix = "_ShaderConversion_LegacyShadowCaster" + versionAlias + "_" + (cube ? "CubeDepth" : "Depth") + (legacyPosition ? "LegacyPosition" : "") + (surfaceShadow ? "Surface" : "") + (stereo ? "Spi" : "Mono");
        }

        internal IReadOnlyList<int> ReadableMasks(string buffer) => masks[buffer];

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => sourceLayoutOnly ? SourceLayoutRequirement(subshader, pass) : new ShaderRuntimeRequirement("LegacyShadowCasterDraw", aliasPrefix,
                "UNFULFILLED original Unity " + sourceVersion + " D3D11 ShadowCaster draw and binding obligation. This is not a URP shadow service. "
                + (legacyPosition
                    ? "For this renderer/light/slice or cube face/pass/draw, supply the exact original Float32 unity_LightShadowBias bits and object-to-world matrix to the reported draw-lifetime aliases. The retained UnityCG TRANSFER_SHADOW_CASTER legacy path transforms position and applies linear shadow bias; it does not read a normal, light position, world-to-object matrix or normal-offset bias.z. Do not introduce those computations or infer a different caster path. "
                    : "For this renderer/light/slice or cube face/pass/draw, supply the exact original Float32 _WorldSpaceLightPos0 and unity_LightShadowBias bits to the reported draw-lifetime aliases. "
                + "The original program computes the normalized light direction from position.xyz - worldPosition * position.w, its original normal transform, and the normal inset from bias.z. "
                + "The include describes bias.z as a user normal offset scaled by world-space texel size, but no native scale, sign convention or producer equivalence is proved. Do not recompute these inputs from URP lights, shadow settings, defaults or zero. ")
                + (cube
                    ? "This SHADOWS_CUBE program uses the depth-texture branch: it does not consume bias.x or _LightPositionRange and does not encode radial distance into color. Preserve its original bias.y near-clamp blend" + (legacyPosition ? ". " : " and bias.z arithmetic. ")
                    : "This SHADOWS_DEPTH program retains its original bias.x/clip.w clamp to [-1,0], clip-z addition, bias.y near-clamp blend" + (legacyPosition ? ". " : " and bias.z arithmetic. ") + "Do not supply a guessed world-space or URP depth bias. ")
                + (stereo
                    ? surfaceShadow && !StereoViewProjection
                        ? StereoCameraPosition
                            ? "Bind both exact original source shadow-draw unity_StereoWorldSpaceCameraPos.xyz values at alias bytes 1024 and 1040, retaining the original eye selection and unread w lanes. This fragment declares no stereo VP matrix; do not invent one. The existing SPI rewrite uses instanceID & 1 instead of the original integer eye read; require agreement with the original source eye and shadow destination array layer for each instance. The eye layer is not a cube-face or cascade selector. If this original-eye/destination correspondence cannot be established, do not draw. "
                            : "Retain the original surface fragment interpolators and coverage with the source-eye/destination correspondence established by its paired vertex stage. This fragment declares neither stereo camera position nor a VP matrix; do not invent either input. "
                        : "Bind both exact original shadow-draw unity_StereoMatrixVP matrices at alias bytes 512 and 576, copied without transposition or recomputation from original bytes 384 and 448. These are the original current shadow-view/face/slice values for source eyes 0 and 1, not viewer-camera VP matrices. The existing SPI rewrite uses instanceID & 1 instead of the original integer eye read; require agreement with the original source eye for each instance. It emits that eye as render-target array layer 0 or 1. A separate shadow service must bind the corresponding original shadow destinations to those layers for the current face/slice. The eye layer is not a cube-face or cascade selector. If this original-eye/destination correspondence cannot be established, do not draw. "
                    : "Bind the exact original current shadow-view/face/slice unity_MatrixVP at alias byte 272. It is not the viewer camera VP or unity_CameraProjection. Preserve its original light or face orientation and projection without recomputation. ")
                + "Retain the original renderer object matrices, material values and overrides, texture/sampler assignments, alpha/discard behavior, rasterized depth and fragment color/signatures. "
                + "Preserve the original attachments and their formats, depth convention/clear/comparison, viewport/scissor, culling, clipping, face/slice selection, stereo/source variant, pass state and schedule. "
                + (surfaceShadow
                    ? "Retain the original surface ShadowCaster deformation, normal-offset path, zero fragment color, dither discard and original interpolators without alpha reconstruction, gamma conversion or a replacement fragment. Preserve the exact original _DistortionSpeed/_Distortion, _Opacity or _Bleed/_Glow material controls where declared. Copy the complete original native UnityPerCamera group to its reported draw-lifetime alias, including unread fields and padding, with the original property-resolution precedence. Only the declared _Time.xyz, _ProjectionParams.x or _WorldSpaceCameraPos.xyz lanes are readable for the measured stage; no host clock, recomputed projection/camera, default or zero is an equivalent producer. Where the vertex declares unity_StereoScaleOffset, copy both original Float32 vectors from bytes 1056/1072 to alias bytes 0/16 and preserve its original screen packing and shadow-target pixel phase; do not replace them with identity scale/offset. Camera-only fragments retain their original source camera-position values and contain no invented VP parameter. The separate original dither texture and shadow scheduling obligations remain unfulfilled. "
                    : standardAlpha
                    ? "The original Standard premultiplied-alpha shadow fragments retain their zero color and original cutoff or dither discard, with no SV_Depth output. Preserve authored _Color.a, _Metallic, _Cutoff and _MainTex reads where declared; albedo-alpha smoothness uses _Color.a alone. Keep the target>=30 reflectivity-adjusted alpha and original 3D dither sample, or the target<30 unmodified-alpha cutoff path, exactly as compiled. No alpha reconstruction, dither regeneration, shader-target substitution or host gamma conversion establishes equivalence. "
                    : customDiscard
                        ? "The retained custom fragment returns zero color after its original texture/control-dependent discard, with no SV_Depth output. Preserve its original UV interpolators, texture/ST fields, samplers, scalar/vector controls, rounding, comparisons and branch/discard order. Where declared, copy the complete original native UnityPerCamera group to the reported draw-lifetime time alias, including unread fields and padding; only _Time.y is read. Bind the exact original time bits for this source shadow draw, never a host clock, reconstructed time, default or zero. Preserve the complete original material groups and their overrides. No alpha reconstruction or replacement fragment establishes equivalence. "
                    : "The measured fragments return zero color, with alpha discard only in the cutout family; they do not write SV_Depth. Do not replace their outputs with ordinary color, encoded-distance or explicit-depth programs. ")
                + "Keep buffer contents and target selection consistent for each draw and restore any affected state before other passes. Unreported lanes and padding remain unread. Do not bind host UnityLighting, UnityShadows, camera buffers or UnityStereoViewBuffer as substitutes. "
                + "PassRouting alone supplies none of these obligations. No shadow map, producer, target allocation, native delivery or runtime admission is provided; reject registration until all original-pass responsibilities are fulfilled.", subshader, pass);

        internal static LegacyShadowCasterProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool bloomFog = false)
        {
            bool original2019 = version == "2019.4.28f1"
                || LegacyStandardLightingProfile.IsQualified2019Version(version) && (version != "2019.3.15f1" || bloomFog);
            if (version != "2018.3.10f1" && version != "2018.1.6f1" && !original2019) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (!modes.Any(m => m.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))) return null;
            Require(modes.Length == 1 && (stage == 0 || stage == 1) && !cubemap, "Unqualified original ShadowCaster pass or stage");
            var keywords = Items(record, original2019 ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            bool instanced = original2019 && keywords.Contains("INSTANCING_ON");
            if (original2019) Require(Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3,
                "Unqualified 2019 ShadowCaster local selector or hardware tier");
            var cube = keywords.Contains("SHADOWS_CUBE");
            bool surfaceShadow = version == "2018.1.6f1" && keywords.Contains("UNITY_PASS_SHADOWCASTER");
            bool standardAlpha = version == "2018.1.6f1" && keywords.Contains("_ALPHAPREMULTIPLY_ON");
            bool albedoAlpha = version == "2018.1.6f1" && keywords.Contains("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            Require(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                && keywords.All(k => k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE" || k == "UNITY_SINGLE_PASS_STEREO" || instanced && k == "INSTANCING_ON" || bloomFog && k == "ENABLE_BLOOM_FOG"
                    || version == "2018.1.6f1" && (k == "_ALPHAPREMULTIPLY_ON" || k == "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A")
                    || surfaceShadow && (k == "UNITY_PASS_SHADOWCASTER" || k == "_CUSTOMCOLORS_ON"))
                && cube != keywords.Contains("SHADOWS_DEPTH") && keywords.Contains("UNITY_SINGLE_PASS_STEREO") == stereo,
                "Unqualified original ShadowCaster keyword family or stereo mode");
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17), "Original ShadowCaster profile requires the measured SM4 stage");
            var buffers = Items(record, "m_ConstantBuffers");
            var bufferNames = buffers.Select(b => name(Number(b, "m_NameIndex"))).ToArray();
            RequireValid(bufferNames.Distinct(StringComparer.Ordinal).Count() == buffers.Count, "Duplicate ShadowCaster constant-buffer group");
            if (surfaceShadow)
                return CreateSurfaceShadow(record, stage, stereo, cube, version, keywords, name, properties);
            bool legacyPosition = (version == "2018.1.6f1" || version == "2019.3.1f1" || version == "2019.3.2f1") && !standardAlpha && (stage == 1
                ? IsLegacyPositionVertex(record, stereo, name)
                : Items(Field(pass, "progVertex"), "m_SubPrograms").Any(v => Number(v, "m_GpuProgramType") == 15
                    && Items(v, original2019 ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(k => name(Number(k))).OrderBy(k => k, StringComparer.Ordinal)
                        .SequenceEqual(keywords.OrderBy(k => k, StringComparer.Ordinal)) && IsLegacyPositionVertex(v, stereo, name)));
            if (legacyPosition) Require(!albedoAlpha && Number(record, "m_ShaderRequirements") == 227,
                "Unqualified original legacy-position ShadowCaster selector or target");
            var cutout = bufferNames.Contains("$Globals");
            if (version == "2018.1.6f1" && stage == 0 && legacyPosition && cutout)
                return CreateLegacyDiscardFragment(record, stereo, cube, version, name, properties);
            if (version == "2018.1.6f1") Require(cutout == standardAlpha && Number(record, "m_ShaderHardwareTier") == 3,
                "Unqualified 2018.1 ShadowCaster material or hardware-tier family");
            if (original2019) Require(!cutout, "Unqualified 2019 ShadowCaster material/resource family");
            var textureAlphaOnly = cutout && Number(buffers.Single(b => name(Number(b, "m_NameIndex")) == "$Globals"), "m_Size") == 112;
            var expectedNames = stage == 0 ? new List<string>()
                : legacyPosition ? new List<string> { "UnityShadows", "UnityPerDraw", stereo ? "UnityStereoGlobals" : "UnityPerFrame" }
                : new List<string> { "UnityLighting", "UnityShadows", instanced ? "UnityInstancing_PerDraw0" : "UnityPerDraw", stereo ? "UnityStereoGlobals" : "UnityPerFrame" };
            if (stage == 1 && instanced) expectedNames.Add("UnityDrawCallInfo");
            if (stage == 1 && stereo) expectedNames.Add("UnityStereoEyeIndex");
            if (cutout) expectedNames.Add("$Globals");
            Require(bufferNames.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(expectedNames.OrderBy(n => n, StringComparer.Ordinal)),
                "Unqualified original ShadowCaster buffer family");
            if (legacyPosition)
            {
                Require(bufferNames.SequenceEqual(expectedNames), "Unqualified original legacy-position ShadowCaster buffer order");
                var bindings = Items(record, "m_ConstantBufferBindings");
                Require(bindings.Count == buffers.Count, "Unqualified original legacy-position ShadowCaster bindings");
                for (int index = 0; index < buffers.Count; index++)
                {
                    var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(buffers[index], "m_NameIndex")).ToArray();
                    Require(matches.Length == 1 && Number(matches[0], "m_Index") == index, "Unqualified original legacy-position ShadowCaster slot");
                }
            }
            var textures = Items(record, "m_TextureParams");
            bool dither = false;
            if (standardAlpha)
            {
                // Exact Standard.shader targets and UnityStandardShadow/Utils retain
                // both original transparency paths; neither is substituted for the other.
                var target = Number(record, "m_ShaderRequirements");
                Require(target == 1 || target == 227, "Unqualified original Standard alpha ShadowCaster target");
                dither = stage == 0 && target == 227;
            }
            int expectedTextures = stage == 0 && cutout ? (standardAlpha ? (albedoAlpha ? 0 : 1) + (dither ? 1 : 0) : 1) : 0;
            Require(Items(record, "m_Samplers").Count == 0 && textures.Count == expectedTextures, "Unqualified original ShadowCaster resource family");
            if (cutout)
            {
                Require(properties.TryGetValue("_MainTex", out var textureProperty) && Number(textureProperty, "m_Type") == 4,
                    "ShadowCaster texture transform requires the original authored texture property");
                if (stage == 0)
                {
                    if (standardAlpha)
                    {
                        Require(properties.TryGetValue("_Color", out var color) && (Number(color, "m_Type") == 0 || Number(color, "m_Type") == 1),
                            "Standard alpha ShadowCaster requires authored color");
                        var scalarName = dither ? "_Metallic" : "_Cutoff";
                        Require(properties.TryGetValue(scalarName, out var scalar) && (Number(scalar, "m_Type") == 2 || Number(scalar, "m_Type") == 3),
                            "Standard alpha ShadowCaster requires authored scalar: " + scalarName);
                        if (!albedoAlpha) ValidateTexture(textures[0], "_MainTex", 2, 0, name);
                        if (dither)
                        {
                            ValidateTexture(textures[albedoAlpha ? 0 : 1], "_DitherMaskLOD", 3, albedoAlpha ? 0 : 1, name);
                            Require(!properties.ContainsKey("_DitherMaskLOD"), "Standard shadow dither resource cannot shadow an authored property");
                        }
                    }
                    else
                    {
                        Require((textureAlphaOnly || properties.ContainsKey("_Color")) && properties.ContainsKey("_Cutoff"), "ShadowCaster alpha fields must remain authored material properties");
                        if (textureAlphaOnly) Require(Number(properties["_Cutoff"], "m_Type") == 2 || Number(properties["_Cutoff"], "m_Type") == 3, "Texture-alpha ShadowCaster requires the original scalar cutoff property");
                        ValidateTexture(textures[0], "_MainTex", 2, 0, name);
                    }
                }
            }
            var result = new LegacyShadowCasterProfile(stereo, cube, version, standardAlpha, legacyPosition);
            if (dither)
            {
                int slot = albedoAlpha ? 0 : 1;
                result.DitherTexture = new RuntimeNativeTexturePlan("_DitherMaskLOD", 3,
                    "UNFULFILLED original Unity 2018.1.6f1 Standard shadow dither Texture3D at t" + slot + "/s" + slot
                    + ". Preserve the exact original 4x4x16 mask, content, alpha encoding, view, mip chain, sampler filtering/addressing and per-shadow-draw assignment. Retain the compiled ordinary sample at float3(vpos.xy*0.25, original reflectivity-adjusted alpha*0.9375) and clip(sampled alpha-0.01). Preserve viewport/pixel phase, authored material alpha/metallic, source target family and original shadow attachments. This is an alpha-discard mask, not a comparison shadow or screen/depth/camera texture. No generated pattern, host/default resource, alpha reconstruction, native delivery or runtime admission is supplied.");
            }
            foreach (var buffer in buffers)
            {
                var source = name(Number(buffer, "m_NameIndex"));
                // The separate typed object-instancing profile validates these exact
                // groups and preserves their unread bits without RuntimeBufferPlan padding semantics.
                if (instanced && (source == "UnityDrawCallInfo" || source == "UnityInstancing_PerDraw0")) continue;
                RuntimeBufferParameter[] fields;
                int size; string suffix = null;
                switch (source)
                {
                    case "UnityLighting": size = 768; fields = new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }; suffix = "_Light_768"; break;
                    case "UnityShadows": size = 416; fields = new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }; suffix = "_Bias_416"; break;
                    case "UnityPerDraw": size = version == "2018.1.6f1" ? 160 : 176; fields = legacyPosition
                        ? new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4) }
                        : new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }; break;
                    case "UnityPerFrame": size = 368; fields = new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }; suffix = "_VP_368"; break;
                    case "UnityStereoGlobals": size = 1088; fields = new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }; suffix = "_VP_1056"; break;
                    case "UnityStereoEyeIndex": size = 16; fields = new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }; break;
                    default:
                        size = textureAlphaOnly ? 112 : 80;
                        fields = standardAlpha ? (stage == 1 ? new[] { new RuntimeBufferParameter("_MainTex_ST", 64, 4) }
                            : new[] { new RuntimeBufferParameter("_Color", 32, 4), new RuntimeBufferParameter(dither ? "_Metallic" : "_Cutoff", dither ? 96 : 48, 1) })
                            : textureAlphaOnly ? (stage == 1 ? new[] { new RuntimeBufferParameter("_MainTex_ST", 80, 4) }
                            : new[] { new RuntimeBufferParameter("_Cutoff", 96, 1) })
                            : stage == 1 ? new[] { new RuntimeBufferParameter("_MainTex_ST", 32, 4) }
                            : new[] { new RuntimeBufferParameter("_Cutoff", 48, 1), new RuntimeBufferParameter("_Color", 64, 4) };
                        break;
                }
                ValidateBuffer(buffer, size, fields, name);
                if ((standardAlpha || legacyPosition) && source != "$Globals")
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Standard alpha shadow draw input cannot shadow an authored property: " + field.Semantic);
                var readable = new int[size / 16];
                foreach (var field in fields)
                    for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                        readable[field.ByteOffset / 16 + row] = (1 << field.ComponentCount) - 1;
                if (source == "UnityShadows") readable[5] = legacyPosition ? (cube ? 2 : 3) : cube ? 6 : 7;
                if (source == "UnityPerDraw" && !legacyPosition) { readable[4] = readable[5] = readable[6] = 7; readable[7] = 0; }
                if (source == "$Globals" && stage == 0 && standardAlpha) readable[2] = 8;
                else if (source == "$Globals" && stage == 0 && !textureAlphaOnly) readable[4] = 8;
                result.masks.Add(source, readable);
                if (suffix != null)
                {
                    if (source == "UnityStereoGlobals") fields = new[] { new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, matrixRows: 4, arrayCount: 2) };
                    result.Aliases.Add(source, new RuntimeBufferPlan(source, result.aliasPrefix + suffix,
                        source == "UnityStereoGlobals" ? 1056 : size, System.Array.AsReadOnly(fields), RuntimeBufferLifetime.Draw));
                }
            }
            return result;
        }

        private static LegacyShadowCasterProfile CreateLegacyDiscardFragment(AssetTypeValueField record, bool stereo, bool cube,
            string version, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Number(record, "m_ShaderHardwareTier") == 3 && Items(record, "m_Samplers").Count == 0,
                "Unqualified original custom-discard ShadowCaster tier or inline sampler");
            var groups = Items(record, "m_ConstantBuffers");
            var globals = groups.Single(b => name(Number(b, "m_NameIndex")) == "$Globals");
            var size = Number(globals, "m_Size");
            RuntimeBufferParameter[] fields;
            string[] groupNames, textureNames;
            if (size == 80)
            {
                fields = new[] { new RuntimeBufferParameter("_ClipTexture_ST", 64, 4) };
                groupNames = new[] { "$Globals", "Props" }; textureNames = new[] { "_ClipTexture" };
            }
            else if (size == 96)
            {
                fields = new[] { new RuntimeBufferParameter("_MainTex_ST", 64, 4), new RuntimeBufferParameter("_InvertAlpha", 80, 1) };
                groupNames = new[] { "$Globals" }; textureNames = new[] { "_MainTex" };
            }
            else
            {
                Require(size == 144 || size == 176, "Unqualified original custom-discard ShadowCaster material layout");
                var materialFields = new List<RuntimeBufferParameter>
                {
                    new RuntimeBufferParameter("_Texture_ST", 64, 4), new RuntimeBufferParameter("_VerticalScrollSpeed", 80, 1),
                    new RuntimeBufferParameter("_HorizontalScrollSpeed", 84, 1), new RuntimeBufferParameter("_RotationSpeed", 88, 1),
                    new RuntimeBufferParameter("_Blend", 92, 1),
                    new RuntimeBufferParameter(size == 144 ? "_CutoutAdjustLessismorecutout" : "_CutoutAmount", 96, 1),
                    new RuntimeBufferParameter("_Cutout", 100, 1), new RuntimeBufferParameter("_Constant", 104, 1),
                    new RuntimeBufferParameter("_HiddenController", 112, 4), new RuntimeBufferParameter("_Rows", 128, 1),
                    new RuntimeBufferParameter("_Coulumns", 132, 1), new RuntimeBufferParameter("_AnimationSpeed", 136, 1)
                };
                if (size == 176) materialFields.AddRange(new[] { new RuntimeBufferParameter("_TrailPattern_ST", 144, 4),
                    new RuntimeBufferParameter("_UseTrailMaker", 160, 1), new RuntimeBufferParameter("_TrailPatternCheck", 164, 1) });
                fields = materialFields.ToArray(); groupNames = new[] { "$Globals", "UnityPerCamera" };
                textureNames = size == 144 ? new[] { "_Texture" } : new[] { "_Texture", "_TrailPattern" };
            }
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(groupNames),
                "Unqualified original custom-discard ShadowCaster buffer family or order");
            var bindings = Items(record, "m_ConstantBufferBindings");
            Require(bindings.Count == groups.Count, "Unqualified original custom-discard ShadowCaster binding count");
            for (int index = 0; index < groups.Count; index++)
            {
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(groups[index], "m_NameIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == index,
                    "Unqualified original custom-discard ShadowCaster slot");
            }
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == textureNames.Length, "Unqualified original custom-discard ShadowCaster resource count");
            for (int index = 0; index < textures.Count; index++)
            {
                ValidateTexture(textures[index], textureNames[index], 2, index, name);
                Require(properties.TryGetValue(textureNames[index], out var texture) && Number(texture, "m_Type") == 4,
                    "Original custom-discard shadow resource must remain an authored texture");
            }
            var result = new LegacyShadowCasterProfile(stereo, cube, version, false, true, customDiscard: true);
            ValidateMaterialGroup(globals, checked((int)size), fields);
            if (size == 80)
                ValidateMaterialGroup(groups[1], 16, new[] { new RuntimeBufferParameter("_Dissolve", 0, 1) });
            else if (size == 144 || size == 176)
            {
                int timeSize = stereo ? 128 : 144;
                var timeFields = new[] { new RuntimeBufferParameter("_Time", 0, 4) };
                ValidateBuffer(groups[1], timeSize, timeFields, name);
                Require(!properties.ContainsKey("_Time"), "Original shadow time cannot shadow an authored material property");
                var readable = new int[timeSize / 16]; readable[0] = 2;
                result.masks.Add("UnityPerCamera", readable);
                result.Aliases.Add("UnityPerCamera", new RuntimeBufferPlan("UnityPerCamera", result.aliasPrefix + "_Time_" + timeSize,
                    timeSize, System.Array.AsReadOnly(timeFields), RuntimeBufferLifetime.Draw));
            }
            return result;

            void ValidateMaterialGroup(AssetTypeValueField group, int byteSize, RuntimeBufferParameter[] parameters)
            {
                ValidateBuffer(group, byteSize, parameters, name);
                var readable = new int[byteSize / 16];
                foreach (var field in parameters)
                {
                    bool transform = field.Semantic.EndsWith("_ST", StringComparison.Ordinal);
                    var propertyName = transform ? field.Semantic.Substring(0, field.Semantic.Length - 3) : field.Semantic;
                    Require(properties.TryGetValue(propertyName, out var property)
                        && (transform ? Number(property, "m_Type") == 4 : field.ComponentCount == 4
                            ? Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1
                            : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3),
                        "Original custom-discard shadow input must remain an authored property: " + propertyName);
                    int mask = field.Semantic == "_HiddenController" ? 7 : (1 << field.ComponentCount) - 1;
                    readable[field.ByteOffset / 16] |= mask << (field.ByteOffset % 16 / 4);
                }
                result.masks.Add(name(Number(group, "m_NameIndex")), readable);
            }
        }

        private static bool IsLegacyPositionVertex(AssetTypeValueField record, bool stereo, Func<long, string> name)
            => Items(record, "m_ConstantBuffers").Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(stereo
                ? new[] { "UnityShadows", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "UnityShadows", "UnityPerDraw", "UnityPerFrame" });

        private static void ValidateTexture(AssetTypeValueField texture, string semantic, int dimension, int slot, Func<long, string> name)
            => Require(name(Number(texture, "m_NameIndex")) == semantic && Number(texture, "m_Dim") == dimension
                && Number(texture, "m_Index") == slot && Number(texture, "m_SamplerIndex") == slot && !Field(texture, "m_MultiSampled").AsBool,
                "Unqualified original ShadowCaster texture or sampler: " + semantic);

        private static void ValidateBuffer(AssetTypeValueField buffer, int expectedSize, RuntimeBufferParameter[] expected, Func<long, string> name)
        {
            var size = Number(buffer, "m_Size");
            RequireValid(size > 0 && size % 16 == 0, "Invalid ShadowCaster buffer size");
            RequireLimit(size <= 65536, "ShadowCaster buffer exceeds the constant-buffer byte limit");
            Require(ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0, "Unsupported ShadowCaster structured field");
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams"); var all = vectors.Concat(matrices).ToArray();
            RequireValid(all.Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == all.Length, "Duplicate ShadowCaster field");
            var occupied = new bool[(int)size / 4];
            foreach (var field in all)
            {
                var matrix = matrices.Contains(field); var width = Number(field, matrix ? "m_RowCount" : "m_Dim");
                var count = Number(field, "m_ArraySize"); var offset = Number(field, "m_Index");
                RequireValid(offset >= 0 && offset % 4 == 0 && count >= 0, "Invalid ShadowCaster field range");
                RequireLimit(count <= 4096, "ShadowCaster field exceeds the array limit");
                Require(width >= 1 && width <= 4 && (Number(field, "m_Type") == 0 || Number(field, "m_Type") == 1), "Unsupported ShadowCaster numeric shape");
                var bytes = Math.Max(1, count) * (matrix ? width * 16 : count > 0 ? 16 : width * 4);
                RequireValid(offset + bytes <= size, "ShadowCaster field exceeds its buffer");
                for (long component = offset / 4; component < (offset + bytes) / 4; component++)
                {
                    RequireValid(!occupied[(int)component], "Overlapping ShadowCaster fields");
                    occupied[(int)component] = true;
                }
            }
            Require(size == expectedSize && all.Length == expected.Length, "Unqualified original ShadowCaster buffer layout");
            foreach (var field in expected)
            {
                var parameter = all.SingleOrDefault(p => name(Number(p, "m_NameIndex")) == field.Semantic);
                Require(parameter != null && Number(parameter, "m_Index") == field.ByteOffset && Number(parameter, "m_Type") == (int)field.NumericType
                    && Number(parameter, "m_ArraySize") == field.ArrayCount
                    && (field.MatrixRows == 0 ? vectors.Contains(parameter) && Number(parameter, "m_Dim") == field.ComponentCount
                        : matrices.Contains(parameter) && Number(parameter, "m_RowCount") == field.MatrixRows),
                    "Unqualified original ShadowCaster field: " + field.Semantic);
            }
        }
    }
}
