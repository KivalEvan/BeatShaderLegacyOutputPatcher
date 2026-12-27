using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact original 2018.1.6f1 executable Meta layouts. Original programs, native
    // controls and material resolution are retained; this is not a baking service.
    internal sealed class LegacyMetaPassProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal bool StereoCameraPosition { get; private set; }
        internal bool StereoViewProjection { get; private set; } = true;
        internal string NativeGlobalsDescription { get; private set; }
            = "UNFULFILLED original Meta boost/clamp values. Preserve the mixed group's material/default/renderer override semantics and original numeric bits; never bind over this group or infer baking defaults.";
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private bool reflection;
        private bool starNest;
        private string authoredFamily;

        internal static bool IsMeta(AssetTypeValueField pass, string version)
            => version == "2018.1.6f1" && Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase) && Text(t, "second").Equals("Meta", StringComparison.OrdinalIgnoreCase));

        // Independently invoked before dependency rejection. Type-2 matrices and
        // other families stay unsupported; only these known vector words gain bounds.
        internal static void ValidateControlBounds(AssetTypeValueField record, Func<long, string> name)
        {
            foreach (var group in Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "UnityMetaPass"))
            foreach (var field in Items(group, "m_VectorParams").Where(p => Number(p, "m_Type") == 2
                && (name(Number(p, "m_NameIndex")) == "unity_MetaVertexControl" || name(Number(p, "m_NameIndex")) == "unity_MetaFragmentControl")))
            {
                var size = Number(group, "m_Size");
                RequireValid(size > 0 && size % 16 == 0, "Invalid Meta Bool32 buffer size");
                RequireLimit(size <= 65536, "Meta Bool32 buffer exceeds the supported size");
                var offset = Number(field, "m_Index"); var count = Number(field, "m_ArraySize"); var width = Number(field, "m_Dim");
                RequireValid(offset >= 0 && offset % 4 == 0 && count >= 0 && width >= 1 && width <= 4, "Invalid Meta Bool32 field range or width");
                RequireLimit(count <= 4096, "Meta Bool32 array exceeds the supported size");
                RequireValid(offset + Math.Max(1, count) * (count == 0 ? width * 4 : 16) <= size, "Meta Bool32 field exceeds its buffer");
            }
        }

        internal static void ValidateProgramIfPresent(AssetTypeValueField record, int stage, bool stereo, string version, AssetTypeValueField pass, Func<long, string> name, byte[] dxbc)
        {
            if (!IsMeta(pass, version)) return;
            // CreateIfPresent has already proved the exact family's group order and
            // slots. A procedural Meta stage can use PerDraw without reflections,
            // and its fragment controls follow the original time/camera groups.
            var bindings = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "UnityMetaPass").ToArray();
            RequireValid(bindings.Length == 1, "Missing or duplicate Meta control binding");
            var slot = (int)Number(bindings[0], "m_Index");
            var result = DxbcMetaControlProof.Validate(dxbc, stage, slot, stage == 1 ? 0 : 1);
            RequireProgram(result.RejectionKind, "Meta controls: " + string.Join("; ", result.Diagnostics));
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => authoredFamily != null ? AuthoredRequirement(subshader, pass)
                : starNest ? new ShaderRuntimeRequirement("LegacyMetaPassProducer", "Original2018_1StarNestMetaDraw",
                "UNFULFILLED original Unity 2018.1.6f1 procedural StarNest Meta producer, native/material input resolution, GI target and draw scheduling. This executable pass extracts GI data, not regular forward color. Retain all original programs, CLAMPOUT/Enable3DRotation selectors, pass states, output attachments, viewport, projection convention and timing. Supply every declared raw Bool32 word of unity_MetaVertexControl/unity_MetaFragmentControl, including unread z/w: zero is false and any set bit true in the original ordered MOVC x/y conditions; never normalize, numerically convert or infer defaults. Preserve original mesh positions, secondary/tertiary UV streams, both atlas transforms, batching, z comparison/epsilon and original Meta VP bits. Preserve the original object-to-world matrix and procedural world-position varying, including declared unread matrix lanes. For SPS vertex copy only declared paired VP384->512; for the qualified camera-only SPS fragment copy only paired Float32 float3 cameraPosition1024->1024 at16-byte stride, with no VP or fourth camera component fabricated. Preserve each complete original native camera/object/frame/lightmap/control/stereo group and all raw words and padding before copying its declared fields into the reported draw alias. Pixel _Time.x is the original level-time t/20 word; do not substitute host elapsed time, _Time.y or recomputed timing. Camera position is required only where originally declared, and must come from the original Meta draw, not a viewer camera. Retain the complete original240/256-byte mixed Globals group, original authored properties/defaults/renderer overrides and their original numeric resolution, including Int32 _Volsteps/_Iterations words at104/108. Supply the exact original external Float32 _PostSat100, distinct from authored _PostSaturation; do not rename, alias, derive or default it. Preserve native Float32 unity_MaxOutputValue220 and unity_UseLinearSpace224, original compiled albedo/emission x/y selection, clamp/gamma polynomial and output alpha. The gamma selector is Float32, not Bool32, and absent unity_OneOverOutputBoost or other undeclared fields must never be fabricated. No texture/sampler is declared in this Meta family; retain all author resources without inventing a sample. No baking, input producer, buffer writer, resource delivery, scheduling or runtime admission is supplied; reject every runtime route until all original-pass obligations are fulfilled.", subshader, pass)
                : new ShaderRuntimeRequirement("LegacyMetaPassProducer", reflection ? "Original2018_1MetaReflectionDraw" : "Original2018_1MetaDraw",
                reflection
                    ? "UNFULFILLED original Unity 2018.1.6f1 reflective Meta producer, native camera/object/lightmap/control assignment, target and draw scheduling. This executable pass extracts GI data, not regular forward color. Preserve its complete original vertex and fragment programs, authored _Cube resource at t0/s0, cubemap view/mips/sampler, reflection direction and all pass states/attachments/viewport/projection/timing. Supply all four raw Bool32 words of each declared unity_MetaVertexControl/unity_MetaFragmentControl, including unread z/w; zero is false and any set bit true in the retained MOVC instructions. Do not normalize or numerically convert these words. Preserve original mesh position/normal, secondary and tertiary UV streams, static/dynamic atlas transforms and renderer batching. Preserve the exact original object-to-world/world-to-object matrices, native Float32 camera position and Meta view-projection bits. For SPS retain the complete original1088-byte UnityStereoGlobals group and copy only its declared VP384->512 and cameraPosition1024->1024 fields into the private draw alias: two matrices and two Float32 float3s at16-byte stride. Do not invent fourth camera components, reconstruct reflections, substitute host camera values or derive Meta VP from the viewer camera. Fragment x/y selection and original cubemap-emission gamma/clamp math remain compiled; supply the exact original Float32 unity_MaxOutputValue and unity_UseLinearSpace bits in the native80-byte Globals group, preserving all declared/unread words and padding and original property/override resolution. No authored color, output boost, texture transform or other absent field may be fabricated. The gamma selector is Float32, not a Bool32 Meta control. No baking, native producer, value writer, resource delivery, scheduling or runtime admission is supplied; reject every runtime route until all original-pass obligations are fulfilled."
                    : "UNFULFILLED original Unity 2018.1.6f1 Meta producer, renderer assignment, target and draw scheduling. This executable pass extracts GI data, not regular forward color. Preserve original pass selection, states, output attachment, viewport, projection convention and timing. Supply all four raw Bool32 words for each declared unity_MetaVertexControl/unity_MetaFragmentControl, including unread z/w: zero is false and any set bit true in the retained MOVC instructions. Never normalize, convert to floating/integer numeric values, pack one-byte bools or infer defaults. Vertex x selects original secondary mesh UV with unity_LightmapST; y then selects original tertiary mesh UV with unity_DynamicLightmapST. Preserve original mesh position, both UV streams, static/dynamic atlas assignments and batching, original z comparison/epsilon and original MONO or paired SPS view-projection bits through the reported draw aliases. Do not fabricate missing streams or use main-camera matrices. Fragment x selects the original compiled albedo, boost/saturate/power/clamp computation using exact unity_OneOverOutputBoost and unity_MaxOutputValue; y selects the original compiled emission result, overriding x. Preserve every original constant, sampled material resource, sampler, material/default/renderer override and output alpha. The old source declaration comment saying fragment y is normal is not the executable contract. Only declared fields may be populated; declared unread words are not padding. No baking, native control/value producer, buffer writer, resource assignment, scheduling or runtime admission is supplied. Reject every runtime route until these obligations are fulfilled.", subshader, pass);

        internal static LegacyMetaPassProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (!IsMeta(pass, version)) return null;
            ValidateControlBounds(record, name);
            Require(!cubemap && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3, "Unqualified original Meta stage/model/tier");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            if (properties.ContainsKey("_StarNestMainColor") && properties.ContainsKey("_PostSaturation")
                && properties.ContainsKey("_Volsteps") && properties.ContainsKey("_Iterations"))
                return CreateStarNest(record, stage, stereo, modes.Length, keys, name, properties);
            if (properties.ContainsKey("_MainTexture") && properties.ContainsKey("_WavePattern")
                && properties.ContainsKey("_Distortion") && properties.ContainsKey("_DistortionSpeed"))
                return CreateAuthored(record, stage, stereo, modes.Length, keys, name, properties, "Mdot");
            if (properties.ContainsKey("_Bleed") && properties.ContainsKey("_UseColorScheme") && properties.ContainsKey("_Glow"))
                return CreateAuthored(record, stage, stereo, modes.Length, keys, name, properties, "Fresnel");
            if (properties.ContainsKey("_Emission") && properties.ContainsKey("_StartFrequency")
                && properties.ContainsKey("_Frequency") && properties.ContainsKey("_Amplitude") && properties.ContainsKey("_Useblack"))
                return CreateAuthored(record, stage, stereo, modes.Length, keys, name, properties, "FireSphere");
            Require(modes.Length == 1 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "_EMISSION" || k == "_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A")
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original Meta selector");
            bool emission = keys.Contains("_EMISSION"), albedoSmoothness = keys.Contains("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
            bool vertex = stage == 1;
            var groups = Items(record, "m_ConstantBuffers");
            var names = groups.Select(b => name(Number(b, "m_NameIndex"))).ToArray();
            bool reflection = vertex ? names.Contains("UnityPerDraw")
                : groups.Any(g => name(Number(g, "m_NameIndex")) == "$Globals" && Number(g, "m_Size") == 80);
            if (reflection) Require(!emission && !albedoSmoothness && Number(record, "m_ShaderRequirements") == 33,
                "Unqualified original reflective Meta selector or target");
            var expected = vertex ? reflection ? (stereo ? new[] { "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex", "UnityLightmaps", "UnityMetaPass" }
                : new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame", "UnityLightmaps", "UnityMetaPass" })
                : (stereo ? new[] { "$Globals", "UnityStereoGlobals", "UnityStereoEyeIndex", "UnityLightmaps", "UnityMetaPass" }
                : new[] { "$Globals", "UnityPerFrame", "UnityLightmaps", "UnityMetaPass" }) : new[] { "$Globals", "UnityMetaPass" };
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate Meta buffer group");
            Require(names.SequenceEqual(expected), "Unqualified original Meta buffer family/order");
            Require(Items(record, "m_Samplers").Count == 0 && Items(record, "m_TextureParams").Count == (vertex ? 0 : emission ? 2 : 1), "Unqualified original Meta resources");
            string textureName = reflection ? "_Cube" : "_MainTex";
            Require(properties.TryGetValue(textureName, out var mainTexture) && Number(mainTexture, "m_Type") == 4, "Meta requires authored texture: " + textureName);
            if (!vertex)
            {
                var texture = Items(record, "m_TextureParams")[0];
                Require(name(Number(texture, "m_NameIndex")) == textureName && Number(texture, "m_Index") == 0 && Number(texture, "m_SamplerIndex") == 0
                    && Number(texture, "m_Dim") == (reflection ? 4 : 2) && !Field(texture, "m_MultiSampled").AsBool, "Unqualified original Meta texture/sampler");
                if (emission)
                {
                    var map = Items(record, "m_TextureParams")[1];
                    Require(properties.TryGetValue("_EmissionMap", out var property) && Number(property, "m_Type") == 4,
                        "Meta emission requires its authored texture");
                    Require(name(Number(map, "m_NameIndex")) == "_EmissionMap" && Number(map, "m_Index") == 1 && Number(map, "m_SamplerIndex") == 1
                        && Number(map, "m_Dim") == 2 && !Field(map, "m_MultiSampled").AsBool, "Unqualified original Meta emission texture/sampler");
                }
            }
            var result = new LegacyMetaPassProfile { reflection = reflection, StereoCameraPosition = reflection && vertex && stereo };
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; var source = names[index]; var fields = new List<RuntimeBufferParameter>(); int size;
                switch (source)
                {
                    case "$Globals":
                        size = reflection ? 80 : 192;
                        if (reflection) fields.AddRange(new[] { V("unity_MaxOutputValue", 68, 1), V("unity_UseLinearSpace", 72, 1) });
                        else if (vertex) fields.AddRange(new[] { V("_MainTex_ST", 96, 4), V("_DetailAlbedoMap_ST", 112, 4), V("_UVSec", 156, 1) });
                        else
                        {
                            fields.AddRange(new[] { V("_Color", 64, 4), V("_Metallic", 136, 1),
                                albedoSmoothness ? V("_GlossMapScale", 144, 1) : V("_Glossiness", 140, 1) });
                            if (emission) fields.Add(V("_EmissionColor", 160, 4));
                            fields.AddRange(new[] { V("unity_OneOverOutputBoost", 176, 1), V("unity_MaxOutputValue", 180, 1) });
                            // UnityMetaFragment's original Float32 selector controls
                            // the emission gamma path; it is not a Bool32 control word.
                            if (emission) fields.Add(V("unity_UseLinearSpace", 184, 1));
                        }
                        break;
                    case "UnityMetaPass": size = 48; fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl", vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); break;
                    case "UnityLightmaps": size = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    case "UnityPerCamera": size = 144; fields.Add(V("_WorldSpaceCameraPos", 64, 3)); break;
                    case "UnityPerDraw": size = 160; fields.AddRange(new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }); break;
                    case "UnityPerFrame": size = 368; fields.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4)); break;
                    case "UnityStereoGlobals": size = 1088; fields.Add(new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2));
                        if (reflection) fields.Add(new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2)); break;
                    default: size = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate Meta buffer binding");
                Require(Number(bindings[0], "m_Index") == index, "Unqualified original Meta buffer slot");
                var masks = Validate(group, size, fields, name);
                if (source == "UnityMetaPass") masks[vertex ? 0 : 1] = 3;
                if (source == "$Globals" && !vertex && !reflection) masks[4] = 7;
                if (source == "$Globals" && !vertex && emission) masks[10] = 7;
                result.Masks.Add(source, masks);
                if (source == "$Globals")
                {
                    var members = new List<RuntimeNativeBufferMember>();
                    foreach (var field in fields)
                    {
                        bool native = field.Semantic.StartsWith("unity_", StringComparison.Ordinal);
                        if (native) Require(!properties.ContainsKey(field.Semantic), "Meta native output parameter cannot shadow authored properties");
                        else if (field.Semantic.EndsWith("_ST", StringComparison.Ordinal)) Require(properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture) && Number(texture, "m_Type") == 4, "Meta requires authored texture transform");
                        else Require(properties.TryGetValue(field.Semantic, out var property) && (field.ComponentCount == 4 ? Number(property, "m_Type") == 0 || Number(property, "m_Type") == 1 : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3), "Meta requires authored material field");
                        members.Add(new RuntimeNativeBufferMember(field, !native, native ? "Exact original Float32 " + field.Semantic + " for this Meta draw; preserve raw bits and native/material/renderer override resolution. Do not infer baking defaults, precompute the original shader arithmetic or bind over the mixed material group." : null));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(source, size, members.AsReadOnly());
                }
                else if (source != "UnityStereoEyeIndex")
                {
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Meta draw input cannot shadow authored properties");
                    if (source == "UnityStereoGlobals")
                    {
                        fields = new List<RuntimeBufferParameter> { new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, matrixRows: 4, arrayCount: 2) };
                        if (reflection) fields.Add(new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2));
                    }
                    result.Aliases.Add(source, new RuntimeBufferPlan(source, "_ShaderConversion_LegacyMeta2018_1_" + (reflection ? "Reflection_" : "") + (vertex ? "Vertex" : "Fragment") + (stereo ? "Spi_" : "Mono_") + source,
                        source == "UnityStereoGlobals" ? 1056 : size, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;
        }

        private static LegacyMetaPassProfile CreateStarNest(AssetTypeValueField record, int stage, bool stereo, int modeCount,
            string[] keys, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(modeCount == 1 && Number(record, "m_ShaderRequirements") == 33
                && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => k == "UNITY_SINGLE_PASS_STEREO" || k == "CLAMPOUT" || k == "Enable3DRotation")
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original StarNest Meta selector or target");
            foreach (var semantic in new[] { "_UVOffset", "_HueShift", "_PostSaturation", "_Volsteps", "_Iterations", "_Formuparam",
                "_StepSize", "_Zoom", "_Tile", "_Brightness", "_Darkmatter", "_DarkmatterContrastMultiplier", "_Distfading", "_Saturation" })
                Property(semantic, 3);
            Property("_StarNestMainColor", 0);
            foreach (var semantic in new[] { "_Scroll", "_Center", "_Rotation" }) Property(semantic, 1);
            Property("_CLAMPOUT", 2); Property("_3DRotation", 2);
            bool uv = properties.ContainsKey("_MainTex"), stretch = properties.ContainsKey("_UVStretchFixValue"), vertex = stage == 1;
            if (uv) Property("_MainTex", 4);
            if (stretch) { Require(!uv, "Unqualified original StarNest Meta UV family"); Property("_UVStretchFixValue", 2); }
            Require(!properties.ContainsKey("_PostSat"), "StarNest Meta external saturation cannot shadow an authored property");
            Require(Items(record, "m_TextureParams").Count == 0 && Items(record, "m_Samplers").Count == 0,
                "Unqualified original StarNest Meta resources");
            var groups = Items(record, "m_ConstantBuffers");
            bool fragmentObject = !vertex && groups.Any(g => name(Number(g, "m_NameIndex")) == "UnityPerDraw");
            Require(!fragmentObject || uv, "StarNest Meta fragment object transform requires the UV family");
            bool cameraPosition = !vertex && (!uv || keys.Contains("Enable3DRotation"));
            var expected = new List<string>();
            if (!vertex || uv) expected.Add("$Globals");
            if (vertex)
            {
                expected.Add("UnityPerDraw");
                expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerFrame");
                if (stereo) expected.Add("UnityStereoEyeIndex");
                expected.Add("UnityLightmaps");
            }
            else
            {
                expected.Add("UnityPerCamera");
                if (fragmentObject) expected.Add("UnityPerDraw");
                if (stereo && cameraPosition) { expected.Add("UnityStereoGlobals"); expected.Add("UnityStereoEyeIndex"); }
            }
            expected.Add("UnityMetaPass");
            var names = groups.Select(g => name(Number(g, "m_NameIndex"))).ToArray();
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate StarNest Meta buffer group");
            Require(names.SequenceEqual(expected), "Unqualified original StarNest Meta buffer family/order");
            var result = new LegacyMetaPassProfile
            {
                starNest = true, StereoViewProjection = !(stereo && cameraPosition), StereoCameraPosition = stereo && cameraPosition,
                NativeGlobalsDescription = "UNFULFILLED declared original Meta native values. Preserve the mixed group's material/default/renderer override semantics and original numeric bits; never bind over this group, fabricate absent fields or infer baking defaults."
            };
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; var source = names[index]; var fields = new List<RuntimeBufferParameter>(); int size;
                switch (source)
                {
                    case "$Globals":
                        size = uv ? 256 : 240;
                        if (vertex) fields.Add(V("_MainTex_ST", 240, 4));
                        else
                        {
                            fields.AddRange(new[] { V("_UVOffset", 64, 1), V("_StarNestMainColor", 80, 4), V("_HueShift", 96, 1), V("_PostSat", 100, 1),
                                new RuntimeBufferParameter("_Volsteps", 104, 1, numericType: UnityShaderNumericType.Int32),
                                new RuntimeBufferParameter("_Iterations", 108, 1, numericType: UnityShaderNumericType.Int32),
                                V("_Scroll", 112, 4), V("_Center", 128, 4) });
                            if (stretch) fields.Add(V("_UVStretchFixValue", 144, 1));
                            fields.AddRange(new[] { V("_Rotation", 160, 4), V("_Formuparam", 176, 1), V("_StepSize", 180, 1), V("_Zoom", 184, 1), V("_Tile", 188, 1),
                                V("_Brightness", 192, 1), V("_Darkmatter", 196, 1), V("_DarkmatterContrastMultiplier", 200, 1), V("_Distfading", 204, 1), V("_Saturation", 208, 1),
                                V("unity_MaxOutputValue", fragmentObject ? 224 : 220, 1), V("unity_UseLinearSpace", fragmentObject ? 228 : 224, 1) });
                        }
                        break;
                    case "UnityPerDraw": size = 160; fields.Add(new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4)); break;
                    case "UnityPerFrame": size = 368; fields.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4)); break;
                    case "UnityPerCamera": size = stereo ? 128 : 144; fields.Add(V("_Time", 0, 4));
                        if (!stereo && cameraPosition) fields.Add(V("_WorldSpaceCameraPos", 64, 3)); break;
                    case "UnityStereoGlobals": size = 1088;
                        fields.Add(vertex ? new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2)
                            : new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2)); break;
                    case "UnityLightmaps": size = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    case "UnityMetaPass": size = 48; fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl", vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); break;
                    default: size = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate StarNest Meta buffer binding");
                Require(Number(bindings[0], "m_Index") == index, "Unqualified original StarNest Meta buffer slot");
                var masks = Validate(group, size, fields, name);
                if (source == "UnityMetaPass") masks[vertex ? 0 : 1] = 3;
                if (source == "UnityPerDraw") for (int row = 0; row < 4; row++) masks[row] = 7;
                if (source == "UnityPerCamera") masks[0] = 1;
                if (source == "$Globals" && !vertex) masks[5] = 7;
                result.Masks.Add(source, masks);
                if (source == "$Globals")
                {
                    var members = new List<RuntimeNativeBufferMember>();
                    foreach (var field in fields)
                    {
                        bool native = field.Semantic == "_PostSat" || field.Semantic.StartsWith("unity_", StringComparison.Ordinal);
                        if (native) Require(!properties.ContainsKey(field.Semantic), "StarNest Meta native value cannot shadow authored properties");
                        members.Add(new RuntimeNativeBufferMember(field, !native, native
                            ? "Exact original Float32 " + field.Semantic + " bits in the complete unchanged StarNest Meta Globals group; preserve original native/material/renderer resolution. No defaults or producer are supplied. _PostSat is distinct from authored _PostSaturation; never alias or derive it."
                            : null));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(source, size, members.AsReadOnly());
                }
                else
                {
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "StarNest Meta draw input cannot shadow authored properties");
                    if (source == "UnityStereoEyeIndex") continue;
                    if (source == "UnityStereoGlobals" && vertex)
                        fields = new List<RuntimeBufferParameter> { new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, matrixRows: 4, arrayCount: 2) };
                    result.Aliases.Add(source, new RuntimeBufferPlan(source, "_ShaderConversion_LegacyMeta2018_1_StarNest_" + (vertex ? "Vertex" : "Fragment")
                        + (stereo ? "Spi_" : "Mono_") + source, source == "UnityStereoGlobals" ? 1056 : size, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;

            void Property(string semantic, int type)
                => Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == type,
                    "StarNest Meta requires its original authored property type: " + semantic);
        }

        private ShaderRuntimeRequirement AuthoredRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyMetaPassProducer", "Original2018_1" + authoredFamily + "MetaDraw",
                "UNFULFILLED original Unity 2018.1.6f1 " + authoredFamily + " Meta producer, native/material input resolution, GI target and draw scheduling. Preserve every original executable program, author selector, mesh stream, varying, sampled resource, sampler, pass state, attachment, viewport, projection convention and timing. This pass extracts GI data; stock URP forward drawing is not equivalent. Supply all four raw Bool32 words of each declared unity_MetaVertexControl/unity_MetaFragmentControl, including unread z/w, with the original ordered MOVC x/y semantics: zero is false and any set bit true. Never normalize these words or infer baking defaults. Preserve original secondary/tertiary UV streams, static/dynamic atlas transforms, batching, z comparison/epsilon and MONO or paired SPS Meta VP bits. Copy each complete original native camera/object/frame/lightmap/control/stereo group, including unread words and padding, before populating its reported draw alias. Copy only declared SPS VP384->512 or paired Float32 float3 cameraPosition1024->1024 at16-byte stride; never fabricate an absent VP, fourth camera component, object matrix or camera position. Preserve the complete original mixed Globals group and each authored property/default/renderer override's original numeric resolution. Supply only declared original Float32 unity_MaxOutputValue and unity_UseLinearSpace bits; the gamma selector is Float32, not Bool32, and no absent output boost may be fabricated. Retain original albedo/emission x/y selection, clamp/gamma polynomial, alpha and all author arithmetic. "
                + (authoredFamily == "Mdot"
                    ? "Preserve the original distortion and time-dependent world/UV varying plus _MainTexture t0/s0 and _WavePattern t1/s1 views/mips/samplers. Vertex reads original _Time.xyz=(t/20,t,2t); fragment reads _Time.x=t/20, where t is original level time. Retain _CUSTOMCOLORS_ON selector families even where their Meta bytecode is shared. "
                    : authoredFamily == "Fresnel"
                        ? "Preserve original object-to-world/world-to-object matrix words, world position/normal varying, original Meta camera position and compiled inverted-Fresnel _Bleed/color arithmetic. No texture, sampler, time field or output boost is declared in this Meta family. Do not substitute viewer-camera inputs or rebuild Fresnel math. "
                        : "Preserve every _USEBLACK_ON family, including its authored _MainTex t0/s0 view/mips/sampler, _texcoord transform and compiled time/noise/frequency/amplitude arithmetic. Only that fragment selector reads original _Time.y=t, with t from the original level-time group; never substitute _Time.x or host elapsed time. Retain the selector's different original Globals128/144 layouts and never invent its absent resources or time fields. ")
                + "No baking, native input producer, buffer writer, resource delivery, scheduling, source-history certification or runtime admission is supplied. Reject every runtime route until the original-pass obligations are fulfilled.", subshader, pass);

        private static LegacyMetaPassProfile CreateAuthored(AssetTypeValueField record, int stage, bool stereo, int modeCount,
            string[] keys, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, string family)
        {
            bool vertex = stage == 1, mdot = family == "Mdot", fresnel = family == "Fresnel";
            string authorKeyword = mdot ? "_CUSTOMCOLORS_ON" : "_USEBLACK_ON";
            Require(modeCount == 1 && Number(record, "m_ShaderRequirements") == 227
                && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => k == "UNITY_SINGLE_PASS_STEREO" || !fresnel && k == authorKeyword)
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original authored Meta selector or target");
            Property("_Color", 0);
            if (mdot)
            {
                foreach (var semantic in new[] { "_DistortionSpeed", "_Distortion", "_WaveSize", "_MainTextureSpeed", "_WaveSpeed", "_WaveIntensity" }) Property(semantic, 3);
                Property("_CustomColors", 2);
                foreach (var semantic in new[] { "_MainTexture", "_WavePattern", "_texcoord" }) Property(semantic, 4);
            }
            else if (fresnel) { Property("_Bleed", 3); Property("_UseColorScheme", 3); Property("_Glow", 3); }
            else
            {
                foreach (var semantic in new[] { "_Emission", "_StartFrequency", "_Frequency", "_Amplitude", "_Useblack" }) Property(semantic, 2);
                Property("_MainTex", 4); Property("_texcoord", 4);
            }
            bool useBlack = !mdot && !fresnel && keys.Contains("_USEBLACK_ON");
            var expected = new List<string>();
            if (!vertex || mdot || useBlack) expected.Add("$Globals");
            if (vertex)
            {
                if (mdot) expected.Add("UnityPerCamera");
                if (fresnel) expected.Add("UnityPerDraw");
                expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerFrame");
                if (stereo) expected.Add("UnityStereoEyeIndex");
                expected.Add("UnityLightmaps");
            }
            else if (fresnel)
            {
                expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerCamera");
                if (stereo) expected.Add("UnityStereoEyeIndex");
            }
            else if (mdot || useBlack) expected.Add("UnityPerCamera");
            expected.Add("UnityMetaPass");
            var groups = Items(record, "m_ConstantBuffers");
            var names = groups.Select(group => name(Number(group, "m_NameIndex"))).ToArray();
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate authored Meta buffer group");
            Require(names.SequenceEqual(expected), "Unqualified original authored Meta buffer family/order");
            var globals = groups.SingleOrDefault(group => name(Number(group, "m_NameIndex")) == "$Globals");
            int globalsSize = globals == null ? 0 : (int)Number(globals, "m_Size");
            if (mdot) Require(globalsSize == 160 || globalsSize == 176 || globalsSize == 192, "Unqualified original Mdot Meta Globals family");
            var textures = Items(record, "m_TextureParams");
            var textureNames = vertex || fresnel || !mdot && !useBlack ? System.Array.Empty<string>()
                : mdot ? new[] { "_MainTexture", "_WavePattern" } : new[] { "_MainTex" };
            Require(textures.Count == textureNames.Length && Items(record, "m_Samplers").Count == 0, "Unqualified original authored Meta resources");
            for (int index = 0; index < textureNames.Length; index++)
            {
                var texture = textures[index];
                Require(name(Number(texture, "m_NameIndex")) == textureNames[index] && Number(texture, "m_Index") == index
                    && Number(texture, "m_SamplerIndex") == index && Number(texture, "m_Dim") == 2
                    && !Field(texture, "m_MultiSampled").AsBool, "Unqualified original authored Meta texture/sampler");
            }
            var result = new LegacyMetaPassProfile
            {
                authoredFamily = family, StereoViewProjection = !(fresnel && !vertex && stereo),
                StereoCameraPosition = fresnel && !vertex && stereo,
                NativeGlobalsDescription = "UNFULFILLED declared original Meta native values. Preserve the mixed group's material/default/renderer override semantics and original numeric bits; never bind over this group, fabricate absent fields or infer baking defaults."
            };
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; var source = names[index]; var fields = new List<RuntimeBufferParameter>(); int size;
                switch (source)
                {
                    case "$Globals":
                        if (mdot)
                        {
                            size = globalsSize;
                            if (vertex) fields.AddRange(new[] { V("_DistortionSpeed", 64, 1), V("_Distortion", 68, 1), V("_texcoord_ST", size - 16, 4) });
                            else
                            {
                                int intensity = size == 192 ? 148 : size - 48;
                                fields.AddRange(new[] { V("_WaveSize", 72, 1), V("_MainTextureSpeed", 76, 1), V("_WaveSpeed", 80, 1), V("_Color", 96, 4),
                                    V("_WaveIntensity", intensity, 1), V("unity_MaxOutputValue", intensity + 12, 1), V("unity_UseLinearSpace", intensity + 16, 1) });
                            }
                        }
                        else if (fresnel)
                        {
                            size = 112;
                            fields.AddRange(new[] { V("_Color", 64, 4), V("_Bleed", 80, 1), V("unity_MaxOutputValue", 92, 1), V("unity_UseLinearSpace", 96, 1) });
                        }
                        else
                        {
                            size = useBlack ? 144 : 128;
                            if (vertex) fields.Add(V("_texcoord_ST", 128, 4));
                            else
                            {
                                fields.AddRange(new[] { V("_Emission", 64, 1), V("_Color", 80, 4) });
                                if (useBlack) fields.AddRange(new[] { V("_StartFrequency", 96, 1), V("_Amplitude", 100, 1), V("_Frequency", 104, 1) });
                                fields.AddRange(new[] { V("unity_MaxOutputValue", 120, 1), V("unity_UseLinearSpace", 124, 1) });
                            }
                        }
                        break;
                    case "UnityPerCamera": size = stereo ? 128 : 144; fields.Add(fresnel ? V("_WorldSpaceCameraPos", 64, 3) : V("_Time", 0, 4)); break;
                    case "UnityPerDraw": size = 160; fields.AddRange(new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) }); break;
                    case "UnityPerFrame": size = 368; fields.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4)); break;
                    case "UnityStereoGlobals": size = 1088;
                        fields.Add(vertex ? new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2)
                            : new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2)); break;
                    case "UnityLightmaps": size = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    case "UnityMetaPass": size = 48; fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl", vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); break;
                    default: size = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate authored Meta buffer binding");
                Require(Number(bindings[0], "m_Index") == index, "Unqualified original authored Meta buffer slot");
                var masks = Validate(group, size, fields, name);
                if (source == "UnityMetaPass") masks[vertex ? 0 : 1] = 3;
                if (source == "UnityPerDraw") { for (int row = 0; row < 7; row++) masks[row] = 7; masks[7] = 0; }
                if (source == "UnityPerCamera" && !fresnel) masks[0] = mdot ? vertex ? 7 : 1 : 2;
                if (source == "$Globals" && !vertex) masks[mdot ? 6 : fresnel ? 4 : 5] = 7;
                result.Masks.Add(source, masks);
                if (source == "$Globals")
                {
                    var members = new List<RuntimeNativeBufferMember>();
                    foreach (var field in fields)
                    {
                        bool native = field.Semantic.StartsWith("unity_", StringComparison.Ordinal);
                        if (native) Require(!properties.ContainsKey(field.Semantic), "Authored Meta native value cannot shadow an authored property");
                        members.Add(new RuntimeNativeBufferMember(field, !native, native
                            ? "Exact original Float32 " + field.Semantic + " bits for this Meta draw in the complete unchanged mixed Globals group; preserve raw bits and native/material/renderer override resolution. No defaults or producer are supplied; never fabricate absent boost fields."
                            : null));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(source, size, members.AsReadOnly());
                }
                else
                {
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Authored Meta draw input cannot shadow an authored property");
                    if (source == "UnityStereoEyeIndex") continue;
                    if (source == "UnityStereoGlobals" && vertex)
                        fields = new List<RuntimeBufferParameter> { new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, matrixRows: 4, arrayCount: 2) };
                    result.Aliases.Add(source, new RuntimeBufferPlan(source, "_ShaderConversion_LegacyMeta2018_1_" + family + "_" + (vertex ? "Vertex" : "Fragment")
                        + (stereo ? "Spi_" : "Mono_") + source, source == "UnityStereoGlobals" ? 1056 : size, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;

            void Property(string semantic, int type)
                => Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == type,
                    "Authored Meta requires its original property type: " + semantic);
        }

        private static RuntimeBufferParameter V(string name, int offset, int components) => new RuntimeBufferParameter(name, offset, components);

        internal static int[] Validate(AssetTypeValueField group, int size, List<RuntimeBufferParameter> fields, Func<long, string> name)
        {
            RequireValid(Number(group, "m_Size") > 0 && Number(group, "m_Size") % 16 == 0, "Invalid Meta buffer size");
            RequireLimit(Number(group, "m_Size") <= 65536, "Meta buffer exceeds resource limit");
            Require(Number(group, "m_Size") == size && ShaderSerializationSchema.ConstantBufferStructures(group).Count == 0, "Unqualified original Meta buffer size/structures");
            var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Count, "Unqualified original Meta field count");
            var masks = new int[size / 16];
            foreach (var field in fields)
            {
                var matches = (field.MatrixRows == 0 ? vectors : matrices).Where(p => name(Number(p, "m_NameIndex")) == field.Semantic).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == field.ByteOffset && Number(matches[0], "m_ArraySize") == field.ArrayCount
                    && Number(matches[0], "m_Type") == (int)field.NumericType && Number(matches[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows), "Unqualified original Meta field layout: " + field.Semantic);
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                    masks[field.ByteOffset / 16 + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
