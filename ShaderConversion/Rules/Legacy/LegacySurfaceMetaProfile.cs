using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Generated surface Meta programs use PerDraw for authored world-space
    // varyings as well as reflection. These exact 2018 layouts remain separate
    // from the original Standard and standalone reflective Meta contracts.
    internal sealed class LegacySurfaceMetaProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal bool StereoViewProjection { get; private set; }
        internal bool StereoCameraPosition { get; private set; }
        internal bool StereoScaleOffset { get; private set; }
        internal string NativeGlobalsDescription => "UNFULFILLED declared original Meta native values. Preserve the mixed group's material/default/renderer override semantics and original numeric bits; never bind over this group, fabricate absent fields or infer baking defaults.";
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private readonly Dictionary<int, int> declarationRows = new Dictionary<int, int>();
        private readonly HashSet<int> dynamicSlots = new HashSet<int>();
        private int stage, controlSlot;
        private string family;
        private string sourceVersion = "2018.1.6f1";
        private bool screenCoordinates;

        internal void ValidateProgram(byte[] originalDxbc)
        {
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, "Surface Meta program: " + string.Join("; ", validation.Diagnostics));
            var sections = DxbcFormat.ParseContainer(originalDxbc);
            var program = DxbcFormat.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(program.Version == ((uint)stage << 16 | 0x40u), "Surface Meta requires its original SM4 stage");
            var declarations = program.Instructions.Where(i => i.Opcode == DxbcFormat.DclCb).ToArray();
            Require(declarations.Length == declarationRows.Count, "Surface Meta constant-buffer declaration count differs");
            foreach (var declaration in declarations)
            {
                var operand = declaration.Operands[0];
                Require(operand.Indices.Length == 2 && operand.Indices.All(i => i.Relative == null)
                    && declarationRows.TryGetValue(checked((int)operand.Indices[0].Immediate), out int rows)
                    && operand.Indices[1].Immediate == rows
                    && declaration.Words[0] == (dynamicSlots.Contains(checked((int)operand.Indices[0].Immediate)) ? 0x4000859u : 0x4000059u),
                    "Surface Meta original buffer declaration extent/access differs");
            }
            var controls = DxbcMetaControlProof.Validate(originalDxbc, stage, controlSlot, stage == 1 ? 0 : 1);
            RequireProgram(controls.RejectionKind, "Surface Meta controls: " + string.Join("; ", controls.Diagnostics));
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyMetaPassProducer",
                (sourceVersion == "2018.1.6f1" ? "Original2018_1SurfaceMeta_" : "OriginalGlobalSchemaSurfaceMeta_") + family,
                "UNFULFILLED exact original Unity " + sourceVersion + " generated surface Meta producer, native/material inputs, GI targets and original-pass scheduling. Preserve every original program, selector, pass state, output attachment, viewport, projection convention, dependency and capability flag. This pass extracts original albedo/emission GI data. Preserve original object/world/normal/tangent varyings and texture/cubemap samples, UV streams, transforms, resource views, samplers, filtering and compiled author arithmetic. Supply all four declared raw Bool32 words of unity_MetaVertexControl/unity_MetaFragmentControl, including unread z/w; zero is false and any set bit true in the retained ordered MOVC x/y conditions. Never normalize, numerically convert or infer baking defaults. Preserve both original lightmap atlas transforms, secondary/tertiary mesh UVs, original vertex z comparison/epsilon and complete native object/frame/lightmap/control/camera/stereo groups, including unread words and padding. Copy only the reported declared fields into their private draw aliases. The SPS vertex copies paired original Meta VP384->512; the qualified camera-only SPS fragment copies only original Float32 float3 cameraPosition1024->1024 at16-byte stride. Do not fabricate a fragment VP, fourth camera component or absent camera/time/output-boost field. Declared _Time.y is the original level-time word; preserve its complete vector and never substitute host elapsed time. Camera/VP inputs belong to the original Meta draw, not a viewer camera. Retain the entire original mixed Globals group, authored property trees/defaults/ranges/flags and material/renderer override resolution. Supply only declared native Float32 unity_OneOverOutputBoost, unity_MaxOutputValue and unity_UseLinearSpace bits; the latter is a numeric gamma selector, not Bool32. Retain the original boost/clamp/gamma polynomial, albedo/emission selection and alpha, without precomputation. No baking, native producer, writer, resource delivery, scheduling or runtime admission is supplied; every runtime route stays rejected until all original-pass obligations are fulfilled."
                + (family == "CapturedSurface" ? " Retain the original ordered capture and packed-eye projection for _GrabTexture. No camera capture is supplied." : "")
                + (screenCoordinates ? " Preserve the original ComputeScreenPos-derived ordinary material texture coordinates, complete projection-only camera group and packed source-eye scale/offset. The MONO vertex declares _ProjectionParams80 in144 bytes; the SPS vertex declares _ProjectionParams64 in128 bytes and paired unity_StereoScaleOffset1056 in1088 bytes. Copy these exact declared words through the private draw aliases, with SPS VP384->512 and scale/offset1056->992 in the private1056-byte alias; its otherwise unused rows62/63 preserve both packed source-eye words. Preserve the full original group, projection orientation, half-w/half-projected-xy arithmetic, source-eye association and texture/sampler footprints; no texture-array view, inverse packed transform, host projection, viewer-camera substitution or recomputed screen value is authorized." : ""), subshader, pass);

        internal static LegacySurfaceMetaProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion, bool grabPass)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties,
                LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage), grabPass);

        private static LegacySurfaceMetaProfile CreateCore(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            bool globalSourceShape, bool grabPass)
        {
            bool sourceMeta = globalSourceShape && Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Any(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                    && Text(tag, "second").Equals("Meta", StringComparison.OrdinalIgnoreCase));
            if (!LegacyMetaPassProfile.IsMeta(pass, version) && !sourceMeta) return null;
            string family = Family(properties);
            bool capture = family == null && grabPass && !properties.ContainsKey("_GrabTexture");
            if (capture) family = "CapturedSurface";
            if (family == null) return null;
            bool vertex = stage == 1, camera = capture || family == "NormalHalo" || family == "FresnelTexture" || family == "Parallax";
            bool screen = capture || family == "ScreenHalo" || family == "ScreenHaloGlow";
            bool time = !capture && (camera || family == "TimedTexture" || screen);
            bool normals = camera, tangent = capture || family == "NormalHalo" || family == "Parallax";
            Require(!cubemap && (vertex || stage == 0) && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == (family == "Lambert" ? 33 : 227)
                && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                && Text(pass, "m_TextureName") == "" && !Field(pass, "m_HasInstancingVariant").AsBool
                && !ShaderSerializationSchema.ProceduralInstancing(pass), "Unqualified original surface Meta stage/model/pass");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            string custom = family == "FresnelTexture" ? "_CUSTOMCOLORS" : family == "NormalHalo" || family == "Parallax" || screen || family == "BacteriaTexture" ? "_CUSTOMCOLORS_ON"
                : family == "GlowTexture" ? "_CUSTOMCOLORS" : null;
            Require(modes.Length == 1 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length
                && keys.All(k => k == "UNITY_SINGLE_PASS_STEREO" || (capture ? LegacySourceToggleSelectors.IsDeclared(properties, k) : custom != null && k == custom))
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo, "Unqualified original surface Meta selectors");
            if (!capture) ValidateProperties(family, properties);
            LegacyMetaPassProfile.ValidateControlBounds(record, name);
            var groups = Items(record, "m_ConstantBuffers"); var names = groups.Select(g => name(Number(g, "m_NameIndex"))).ToArray();
            var expected = new List<string>();
            if (!capture || !vertex) expected.Add("$Globals");
            if (vertex)
            {
                if (screen) expected.Add("UnityPerCamera");
                expected.Add("UnityPerDraw"); expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerFrame");
                if (stereo) expected.Add("UnityStereoEyeIndex");
                expected.Add("UnityLightmaps");
            }
            else
            {
                if (time || capture && !stereo) expected.Add("UnityPerCamera");
                if (stereo && camera) { expected.Add("UnityStereoGlobals"); expected.Add("UnityStereoEyeIndex"); }
            }
            expected.Add("UnityMetaPass");
            RequireValid(names.Distinct(StringComparer.Ordinal).Count() == names.Length, "Duplicate original surface Meta buffer group");
            Require(names.SequenceEqual(expected) && Items(record, "m_ConstantBufferBindings").Count == groups.Count,
                "Unqualified original surface Meta buffer family/order");
            ValidateTextures(record, vertex, family, name);
            var result = new LegacySurfaceMetaProfile { stage = stage, family = family, sourceVersion = version, StereoViewProjection = vertex,
                StereoCameraPosition = !vertex && stereo && camera, StereoScaleOffset = vertex && stereo && screen, screenCoordinates = screen && !capture };
            for (int index = 0; index < groups.Count; index++)
            {
                string semantic = names[index]; int bytes;
                var fields = new List<RuntimeBufferParameter>();
                switch (semantic)
                {
                    case "$Globals":
                        if (capture)
                        {
                            bytes = LegacySourceMaterialMetaProfile.ReadGlobals(groups[index], name, properties, fields);
                            break;
                        }
                        bytes = family == "NormalHalo" ? 176 : family == "TimedTexture" ? 96 : family == "Lambert" ? 112
                            : family == "ScreenHaloGlow" || family == "BacteriaTexture" ? 160 : 144;
                        if (vertex) fields.Add(V(family == "Lambert" ? "_MainTex_ST" : "_texcoord_ST", bytes - 16, 4));
                        else fields.AddRange(FragmentFields(family));
                        break;
                    case "UnityPerDraw":
                        bytes = 160; fields.Add(M("unity_ObjectToWorld", 0));
                        if (normals) fields.Add(M("unity_WorldToObject", 64));
                        if (tangent) fields.Add(V("unity_WorldTransformParams", 144, 4));
                        break;
                    case "UnityPerCamera":
                        bytes = stereo ? 128 : 144;
                        if (vertex) fields.Add(V("_ProjectionParams", stereo ? 64 : 80, 4));
                        else if (time) fields.Add(V("_Time", 0, 4));
                        if (!stereo && camera && (!capture || !vertex)) fields.Add(V("_WorldSpaceCameraPos", 64, 3));
                        break;
                    case "UnityPerFrame": bytes = 368; fields.Add(M("unity_MatrixVP", 272)); break;
                    case "UnityStereoGlobals":
                        bytes = 1088; fields.Add(vertex ? M("unity_StereoMatrixVP", 384, 2) : V("unity_StereoWorldSpaceCameraPos", 1024, 3, 2));
                        if (screen && vertex) fields.Add(V("unity_StereoScaleOffset", 1056, 4, 2));
                        break;
                    case "UnityLightmaps": bytes = 32; fields.AddRange(new[] { V("unity_LightmapST", 0, 4), V("unity_DynamicLightmapST", 16, 4) }); break;
                    case "UnityMetaPass":
                        bytes = 48; fields.Add(new RuntimeBufferParameter(vertex ? "unity_MetaVertexControl" : "unity_MetaFragmentControl", vertex ? 0 : 16, 4, numericType: UnityShaderNumericType.Bool32)); result.controlSlot = index; break;
                    default: bytes = 16; fields.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32)); break;
                }
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(groups[index], "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1, "Missing or duplicate original surface Meta buffer binding");
                Require(Number(bindings[0], "m_Index") == index, "Unqualified original surface Meta buffer slot");
                var masks = Validate(groups[index], bytes, fields, name);
                if (semantic == "UnityMetaPass") masks[vertex ? 0 : 1] = 3;
                if (semantic == "UnityPerDraw")
                {
                    for (int row = 0; row < (normals ? 7 : 4); row++) masks[row] = 7;
                    if (normals) masks[7] = 0;
                    if (tangent) masks[9] = 8;
                }
                if (semantic == "UnityPerCamera")
                {
                    if (vertex) masks[(stereo ? 64 : 80) / 16] = 1;
                    else if (time) masks[0] = 2;
                }
                if (semantic == "$Globals" && !vertex && !capture)
                {
                    if (family == "NormalHalo") { masks[4] = 3; masks[8] = 7; }
                    else if (family == "ScreenHaloGlow") { masks[5] = 7; masks[7] = 7; }
                    else if (family == "ScreenHalo") { masks[5] = 7; masks[6] = 7; }
                    else if (family == "BacteriaTexture") masks[6] = 7;
                    else if (family != "TimedTexture") masks[family == "Lambert" || family == "GlowTexture" ? 4 : 5] = 7;
                }
                result.Masks.Add(semantic, masks);
                result.declarationRows.Add(index, System.Array.FindLastIndex(masks, m => m != 0) + 1);
                if (semantic == "UnityStereoGlobals") result.dynamicSlots.Add(index);
                if (semantic == "$Globals")
                {
                    var members = new List<RuntimeNativeBufferMember>();
                    foreach (var field in fields)
                    {
                        bool native = LegacySourceMaterialMetaProfile.IsNativeOutput(field.Semantic);
                        if (native) Require(!properties.ContainsKey(field.Semantic), "Surface Meta native output cannot shadow an authored property");
                        members.Add(new RuntimeNativeBufferMember(field, !native, native
                            ? "UNFULFILLED exact original Float32 " + field.Semantic + " bits for this Meta draw in the complete unchanged mixed Globals group. Preserve native/material/renderer override resolution, every declared/unread word and padding; never bind over authored values, infer defaults or fabricate absent fields."
                            : null));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(semantic, bytes, members.AsReadOnly());
                }
                else
                {
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Surface Meta draw input cannot shadow an authored property");
                    if (semantic == "UnityStereoEyeIndex") continue;
                    if (semantic == "UnityStereoGlobals" && vertex)
                    {
                        fields = new List<RuntimeBufferParameter> { M("unity_StereoMatrixVP", 512, 2) };
                        if (screen) fields.Add(V("unity_StereoScaleOffset", 992, 4, 2));
                    }
                    result.Aliases.Add(semantic, new RuntimeBufferPlan(semantic,
                        (version == "2018.1.6f1" ? "_ShaderConversion_LegacySurfaceMeta2018_1_" : "_ShaderConversion_LegacySurfaceMetaGlobal_") + family + "_"
                        + (vertex ? "Vertex" : "Fragment") + (stereo ? "Spi_" : "Mono_") + semantic,
                        semantic == "UnityStereoGlobals" ? 1056 : bytes, fields.AsReadOnly(), RuntimeBufferLifetime.Draw));
                }
            }
            return result;
        }

        private static string Family(Dictionary<string, AssetTypeValueField> properties)
        {
            if (properties.ContainsKey("_HaloTexture") && properties.ContainsKey("_Backgroundtexture") && properties.ContainsKey("_Nocc")) return "ScreenHaloGlow";
            if (properties.ContainsKey("_HaloTexture") && properties.ContainsKey("_Backgroundtexture") && properties.ContainsKey("_Colorforbackgroundtexture")) return "ScreenHalo";
            if (properties.ContainsKey("_forbacteriacolor") && properties.ContainsKey("_BacteriaTiling")) return "BacteriaTexture";
            if (properties.ContainsKey("_CubeMap") && properties.ContainsKey("_HaloTexture") && properties.ContainsKey("_NormalMap")) return "NormalHalo";
            if (properties.ContainsKey("_FresnelRadius") && properties.ContainsKey("_FresnelSpeed") && properties.ContainsKey("_fresneltexture")) return "FresnelTexture";
            if (properties.ContainsKey("_HeightMap") && properties.ContainsKey("_Parallax") && properties.ContainsKey("_FresBias") && properties.ContainsKey("_texcoord")) return "Parallax";
            if (properties.ContainsKey("_TextureSample0") && properties.ContainsKey("_texcoord")) return properties.ContainsKey("_Glow") ? "GlowTexture" : "TimedTexture";
            if (properties.Count == 2 && properties.ContainsKey("_Color") && properties.ContainsKey("_MainTex")) return "Lambert";
            return null;
        }

        private static void ValidateProperties(string family, Dictionary<string, AssetTypeValueField> properties)
        {
            string[] names; int[] types;
            switch (family)
            {
                case "ScreenHaloGlow": names = new[] { "_HaloTexture", "_Color", "_Backgroundtexture", "_Glow1", "_FieldSpeed", "_Tiling", "_CustomColors", "_Nocc", "_texcoord", "__dirty" }; types = new[] { 4, 0, 4, 3, 1, 1, 2, 0, 4, 2 }; break;
                case "ScreenHalo": names = new[] { "_HaloTexture", "_Color", "_Backgroundtexture", "_FieldSpeed", "_CustomColors", "_Colorforbackgroundtexture", "_texcoord", "__dirty" }; types = new[] { 4, 0, 4, 1, 2, 0, 4, 2 }; break;
                case "BacteriaTexture": names = new[] { "_forbacteriacolor", "_Color", "_BacteriaTiling", "_CustomColors", "_Color0", "_texcoord", "__dirty" }; types = new[] { 4, 0, 1, 2, 0, 4, 2 }; break;
                case "NormalHalo": names = new[] { "_NormalMap", "_Intensity", "_CubeMap", "_CustomColors", "_Color", "_HaloTexture", "_Glow", "_cubemapintensity", "_FieldSpeed", "_Tiling", "_tiling", "_texcoord", "__dirty" }; types = new[] { 4, 3, 4, 2, 0, 4, 3, 3, 1, 1, 1, 4, 2 }; break;
                case "FresnelTexture": names = new[] { "_Color", "_CustomColors", "_Cutoff", "_fresneltexture", "_FresnelIntensity", "_FresnelRadius", "_FresnelSpeed", "_glow", "_texcoord", "__dirty" }; types = new[] { 0, 2, 2, 4, 2, 2, 1, 2, 4, 2 }; break;
                case "Parallax": names = new[] { "_tiling", "_HeightMap", "_Parallax", "_Metallic", "_Normalmap", "_MainTex", "_Occlusion", "_Glow", "_Speed", "_Color", "_Displacementintensity", "_Screenspace", "_CustomColors", "_FresPower", "_FresScale", "_FresBias", "_texcoord", "__dirty" }; types = new[] { 2, 4, 3, 4, 4, 4, 4, 2, 2, 0, 2, 2, 2, 2, 2, 2, 4, 2 }; break;
                case "GlowTexture": names = new[] { "_CustomColors", "_Color", "_TextureSample0", "_Glow", "_texcoord", "__dirty" }; types = new[] { 2, 0, 4, 3, 4, 2 }; break;
                case "TimedTexture": names = new[] { "_TextureSample0", "_texcoord", "__dirty" }; types = new[] { 4, 4, 2 }; break;
                default: names = new[] { "_Color", "_MainTex" }; types = new[] { 0, 4 }; break;
            }
            Require(properties.Count == names.Length, "Unqualified original surface Meta property family");
            for (int index = 0; index < names.Length; index++) Require(properties.TryGetValue(names[index], out var property)
                && Number(property, "m_Type") == types[index], "Surface Meta requires its original property type: " + names[index]);
        }

        private static RuntimeBufferParameter[] FragmentFields(string family)
        {
            switch (family)
            {
                case "ScreenHaloGlow": return new[] { V("_FieldSpeed", 64, 2), V("_Tiling", 72, 2), V("_Color", 80, 4), V("_Glow1", 96, 1), V("_Nocc", 112, 4), V("unity_MaxOutputValue", 132, 1), V("unity_UseLinearSpace", 136, 1) };
                case "ScreenHalo": return new[] { V("_FieldSpeed", 64, 2), V("_Color", 80, 4), V("_Colorforbackgroundtexture", 96, 4), V("unity_MaxOutputValue", 116, 1), V("unity_UseLinearSpace", 120, 1) };
                case "BacteriaTexture": return new[] { V("_forbacteriacolor_ST", 64, 4), V("_BacteriaTiling", 80, 2), V("_Color", 96, 4), V("unity_MaxOutputValue", 132, 1), V("unity_UseLinearSpace", 136, 1) };
                case "NormalHalo": return new[] { V("_tiling", 64, 3), V("_NormalMap_ST", 80, 4), V("_Intensity", 96, 1), V("_cubemapintensity", 100, 1), V("_FieldSpeed", 104, 2), V("_Tiling", 112, 2), V("_Color", 128, 4), V("_Glow", 144, 1), V("unity_MaxOutputValue", 152, 1), V("unity_UseLinearSpace", 156, 1) };
                case "TimedTexture": return new[] { V("unity_MaxOutputValue", 68, 1), V("unity_UseLinearSpace", 72, 1) };
                case "Lambert": return new[] { V("_Color", 64, 4), V("unity_OneOverOutputBoost", 80, 1), V("unity_MaxOutputValue", 84, 1) };
                case "FresnelTexture": return new[] { V("_FresnelRadius", 64, 1), V("_FresnelIntensity", 68, 1), V("_FresnelSpeed", 72, 2), V("_Color", 80, 4), V("_glow", 96, 1), V("_Cutoff", 100, 1), V("unity_MaxOutputValue", 108, 1), V("unity_UseLinearSpace", 112, 1) };
                case "GlowTexture": return new[] { V("_Color", 64, 4), V("_Glow", 80, 1), V("_TextureSample0_ST", 96, 4), V("unity_MaxOutputValue", 116, 1), V("unity_UseLinearSpace", 120, 1) };
                default: return new[] { V("_tiling", 64, 1), V("_Speed", 68, 1), V("_Displacementintensity", 72, 1), V("_Parallax", 76, 1), V("_Color", 80, 4), V("_FresBias", 96, 1), V("_FresScale", 100, 1), V("_FresPower", 104, 1), V("unity_OneOverOutputBoost", 112, 1), V("unity_MaxOutputValue", 116, 1), V("unity_UseLinearSpace", 120, 1) };
            }
        }

        private static void ValidateTextures(AssetTypeValueField record, bool vertex, string family, Func<long, string> name)
        {
            var expected = new List<Tuple<string, int, int>>();
            if (!vertex)
            {
                if (family == "CapturedSurface") expected.Add(Tuple.Create("_GrabTexture", 2, 0));
                else if (family == "ScreenHalo" || family == "ScreenHaloGlow") expected.AddRange(new[] { Tuple.Create("_HaloTexture", 2, 0), Tuple.Create("_Backgroundtexture", 2, 1) });
                else if (family == "BacteriaTexture") expected.Add(Tuple.Create("_forbacteriacolor", 2, 0));
                else if (family == "NormalHalo") expected.AddRange(new[] { Tuple.Create("_NormalMap", 2, 1), Tuple.Create("_CubeMap", 4, 0), Tuple.Create("_HaloTexture", 2, 2) });
                else if (family == "Parallax") expected.AddRange(new[] { Tuple.Create("_HeightMap", 2, 0), Tuple.Create("_MainTex", 2, 1) });
                else expected.Add(Tuple.Create(family == "Lambert" ? "_MainTex" : family == "FresnelTexture" ? "_fresneltexture" : "_TextureSample0", 2, 0));
            }
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == expected.Count && Items(record, "m_Samplers").Count == 0, "Unqualified original surface Meta resources");
            for (int index = 0; index < expected.Count; index++) Require(name(Number(textures[index], "m_NameIndex")) == expected[index].Item1
                && Number(textures[index], "m_Index") == index && Number(textures[index], "m_Dim") == expected[index].Item2
                && Number(textures[index], "m_SamplerIndex") == expected[index].Item3 && !Field(textures[index], "m_MultiSampled").AsBool,
                "Unqualified original surface Meta texture/sampler");
        }

        private static RuntimeBufferParameter V(string name, int offset, int width, int array = 0) => new RuntimeBufferParameter(name, offset, width, arrayCount: array);
        private static RuntimeBufferParameter M(string name, int offset, int array = 0) => new RuntimeBufferParameter(name, offset, 4, matrixRows: 4, arrayCount: array);
        private static int[] Validate(AssetTypeValueField group, int bytes, List<RuntimeBufferParameter> fields, Func<long, string> name)
        {
            RequireValid(Number(group, "m_Size") > 0 && Number(group, "m_Size") % 16 == 0, "Invalid original surface Meta buffer size");
            RequireLimit(Number(group, "m_Size") <= 65536, "Original surface Meta buffer exceeds resource limit");
            Require(Number(group, "m_Size") == bytes && Items(group, "m_StructParams").Count == 0, "Unqualified original surface Meta buffer size/structures");
            var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Count, "Unqualified original surface Meta field count");
            var masks = new int[bytes / 16];
            foreach (var field in fields)
            {
                var found = (field.MatrixRows == 0 ? vectors : matrices).Where(p => name(Number(p, "m_NameIndex")) == field.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == field.ByteOffset && Number(found[0], "m_Type") == (int)field.NumericType
                    && Number(found[0], "m_ArraySize") == field.ArrayCount && Number(found[0], field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == field.ComponentCount,
                    "Unqualified original surface Meta field layout: " + field.Semantic);
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                    masks[field.ByteOffset / 16 + row] |= ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
            }
            return masks;
        }
    }
}
