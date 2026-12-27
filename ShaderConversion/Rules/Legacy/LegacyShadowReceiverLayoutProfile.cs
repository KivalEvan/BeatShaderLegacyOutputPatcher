using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original receiver strength/fade and first depth matrix, independently of the bias-only caster layout.
    internal sealed class LegacyShadowReceiverLayoutProfile
    {
        internal RuntimeBufferPlan Buffer { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        internal RuntimeNativeTexturePlan Texture { get; private set; }
        private readonly bool depth, screen;
        private readonly string sourceVersion;
        private readonly int sourceRegister;

        private LegacyShadowReceiverLayoutProfile(bool depth, bool screen, string version, bool sourceShape, int sourceRegister)
        {
            this.depth = depth; this.screen = screen; sourceVersion = version; this.sourceRegister = sourceRegister;
            var fields = new List<RuntimeBufferParameter> { new RuntimeBufferParameter("_LightShadowData",384,4),
                new RuntimeBufferParameter("unity_ShadowFadeCenterAndType",400,4) };
            if (depth) fields.Add(new RuntimeBufferParameter("unity_WorldToShadow",128,4,matrixRows:4,arrayCount:4));
            Buffer = new RuntimeBufferPlan("UnityShadows",(sourceShape ? "_ShaderConversion_OriginalShadowReceiver_" : "_ShaderConversion_ShadowReceiver2019_3_15_")
                + (depth ? "DepthFade" : screen ? "ScreenFade" : "CubeFade") + "_416",
                416,System.Array.AsReadOnly(fields.ToArray()),RuntimeBufferLifetime.Draw);
            var masks = new int[26]; masks[24] = screen ? 12 : 13; masks[25] = 15;
            if (depth) for (int i = 8; i < 12; i++) masks[i] = 15;
            ReadableMasks = System.Array.AsReadOnly(masks);
        }

        internal static LegacyShadowReceiverLayoutProfile CreateIfPresent(AssetTypeValueField buffer, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long,string> name,
            Dictionary<string,AssetTypeValueField> properties, byte[] originalDxbc)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties, originalDxbc, false);

        internal static LegacyShadowReceiverLayoutProfile CreateWithSourceIfPresent(AssetTypeValueField buffer, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long,string> name,
            Dictionary<string,AssetTypeValueField> properties, byte[] originalDxbc, ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties, originalDxbc,
                schema != null && !schema.IsPlayer && schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag
                    && envelopeVersion == 201806140 && schema.SupportsEnvelope(envelopeVersion)
                    && record["m_KeywordIndices"].IsDummy && !record["m_GlobalKeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy
                    && Number(record,"m_ShaderRequirements") == 227);

        private static LegacyShadowReceiverLayoutProfile CreateCore(AssetTypeValueField buffer, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long,string> name,
            Dictionary<string,AssetTypeValueField> properties, byte[] originalDxbc, bool sourceShape)
        {
            if ((!sourceShape && version != "2019.3.15f1") || name(Number(buffer,"m_NameIndex")) != "UnityShadows"
                || !Items(buffer,"m_VectorParams").Any(f => name(Number(f,"m_NameIndex")) == "_LightShadowData")) return null;
            Require(stage == 0 && !cubemap && Number(record,"m_GpuProgramType") == 17 && Number(record,"m_ShaderHardwareTier") == 3
                && (sourceShape || Number(record,"m_ShaderRequirements") == 4075 && Items(record,"m_LocalKeywordIndices").Count == 0),
                "Unqualified original 2019 shadow receiver target/capability/local selector");
            Require(Number(pass,"m_Type") == 0 && Number(pass,"m_ProgramMask") == 6 && !Field(pass,"m_HasProceduralInstancingVariant").AsBool
                && new[] { "progGeometry","progHull","progDomain","progRayTracing" }.All(k => Items(Field(pass,k),"m_SubPrograms").Count == 0),
                "Unqualified original 2019 shadow receiver pass stage cohort");
            var modes = Items(Field(Field(pass,"m_State"),"m_Tags"),"tags").Where(t => Text(t,"first").Equals("LightMode",StringComparison.OrdinalIgnoreCase))
                .Select(t => Text(t,"second").ToUpperInvariant()).ToArray();
            Require(modes.Length == 1 && (modes[0] == "FORWARDBASE" || modes[0] == "FORWARDADD"), "Unqualified original shadow receiver pass mode");
            bool basePass = modes[0] == "FORWARDBASE";
            Require(Field(pass,"m_HasInstancingVariant").AsBool == basePass, "Unqualified original shadow receiver instancing cohort");
            var keywords = Items(record,"m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            RequireValid(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length,
                "Duplicate original shadow receiver selector");
            if (sourceShape)
            {
                var local = Items(record,"m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
                RequireValid(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                    && local.Distinct(StringComparer.Ordinal).Count() == local.Length, "Duplicate original shadow receiver selector");
                Require(local.All(keyword => LegacySourceToggleSelectors.IsDeclared(properties, keyword)),
                    "Original source receiver local selector lacks one explicit scalar Toggle owner");
            }
            Require(keywords.Count(keyword => keyword == "UNITY_SINGLE_PASS_STEREO") == (stereo ? 1 : 0),
                "Unqualified original shadow receiver SPS selector/record");
            var mono = keywords.Where(keyword => keyword != "UNITY_SINGLE_PASS_STEREO"
                && !LegacySourceToggleSelectors.IsDeclared(properties, keyword)).OrderBy(keyword => keyword, StringComparer.Ordinal).ToArray();
            string[][] accepted = basePass ? new[] {
                new[] { "DIRECTIONAL","SHADOWS_SCREEN" }, new[] { "DIRECTIONAL","LIGHTPROBE_SH","SHADOWS_SCREEN" } }
                : new[] {
                    new[] { "SHADOWS_DEPTH","SPOT" },new[] { "SHADOWS_DEPTH","SHADOWS_SOFT","SPOT" },
                    new[] { "DIRECTIONAL","SHADOWS_SCREEN" },new[] { "DIRECTIONAL_COOKIE","SHADOWS_SCREEN" },
                    new[] { "POINT","SHADOWS_CUBE" },new[] { "POINT","SHADOWS_CUBE","SHADOWS_SOFT" },
                    new[] { "POINT_COOKIE","SHADOWS_CUBE" },new[] { "POINT_COOKIE","SHADOWS_CUBE","SHADOWS_SOFT" } };
            Require(accepted.Any(k => mono.SequenceEqual(k.OrderBy(keyword => keyword, StringComparer.Ordinal))), "Unqualified original shadow receiver exact light/shadow selectors");
            bool depth = mono.Contains("SHADOWS_DEPTH"), screen = mono.Contains("SHADOWS_SCREEN");
            var bindings = Items(record,"m_ConstantBufferBindings").Where(b => Number(b,"m_NameIndex") == Number(buffer,"m_NameIndex")).ToArray();
            Require(bindings.Length == 1 && Number(bindings[0],"m_Index") >= 0 && Number(bindings[0],"m_Index") < 15 && Number(buffer,"m_Size") == 416
                && Items(buffer,"m_StructParams").Count == 0, "Unqualified original shadow receiver native declaration");
            int register = checked((int)Number(bindings[0],"m_Index"));
            var vectors = Items(buffer,"m_VectorParams"); var matrices = Items(buffer,"m_MatrixParams");
            Require(vectors.Select(f => name(Number(f,"m_NameIndex"))).SequenceEqual(new[] { "_LightShadowData","unity_ShadowFadeCenterAndType" })
                && matrices.Select(f => name(Number(f,"m_NameIndex"))).SequenceEqual(depth ? new[] { "unity_WorldToShadow" } : new string[0]),
                "Unqualified original shadow receiver complete field order");
            var result = new LegacyShadowReceiverLayoutProfile(depth,screen,version,sourceShape,register);
            foreach (var field in result.Buffer.Parameters)
            {
                var actual = vectors.Concat(matrices).Single(f => name(Number(f,"m_NameIndex")) == field.Semantic);
                Require(Number(actual,"m_Index") == field.ByteOffset && Number(actual,"m_Type") == (int)UnityShaderNumericType.Float32
                    && Number(actual,"m_ArraySize") == field.ArrayCount
                    && Number(actual,field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == 4,
                    "Unqualified original shadow receiver Float32 field: " + field.Semantic);
                Require(!properties.ContainsKey(field.Semantic), "Original native receiver field cannot shadow an authored material property");
            }
            var textures = Items(record,"m_TextureParams").Where(t => name(Number(t,"m_NameIndex")) == "_ShadowMapTexture").ToArray();
            // The enclosing stage conversion authenticates every actual declaration, sampler and resource use.
            Require(textures.Length == 1 && Number(textures[0],"m_Index") >= 0 && Number(textures[0],"m_Index") < 128
                && Number(textures[0],"m_SamplerIndex") >= 0 && Number(textures[0],"m_SamplerIndex") < 16
                && Number(textures[0],"m_Dim") == (screen || depth ? 2 : 4) && !Field(textures[0],"m_MultiSampled").AsBool
                && !properties.ContainsKey("_ShadowMapTexture"), "Unqualified original shadow receiver resource/slot/dimension");
            var validation = D3D11ExtendedShadowSourceContract.ValidateReceiver(originalDxbc,register,result.ReadableMasks.ToArray());
            RequireProgram(validation.RejectionKind,"Original native shadow receiver: " + string.Join("; ",validation.Diagnostics));
            result.Texture = new RuntimeNativeTexturePlan("_ShadowMapTexture", checked((int)Number(textures[0],"m_Dim")),
                "UNFULFILLED exact original Unity " + version + " receiver resource at t"
                + Number(textures[0],"m_Index").ToString(CultureInfo.InvariantCulture) + "/s"
                + Number(textures[0],"m_SamplerIndex").ToString(CultureInfo.InvariantCulture)
                + ". Retain the original concrete " + (screen || depth ? "Texture2D" : "TextureCube")
                + " view, complete contents, format, mip chain, compiled ordinary/comparison sampler declaration, filtering/addressing and sample footprint. "
                + "Preserve all source coordinates, projection/reference-depth arithmetic, native/material/renderer precedence, source-eye/view/face/slice correspondence, light/pass/draw assignment, producer timing and lifetime. "
                + "The compiled MONO/SPS coordinate convention, including any packed-eye scale/offset, remains unchanged; this descriptor supplies no screen-producer proof, eye-array conversion or array resource. "
                + "Keep the independently qualified complete original UnityShadows group and its producer obligation. No host/URP shadow, copied depth image, regenerated attenuation, default, inferred texel value, native resource producer, scheduler or runtime admission is supplied.");
            return result;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyShadowReceiverLayoutProducer",Buffer.BindingName,
                "UNFULFILLED original Unity " + sourceVersion + " renderer/light/shadow-view/face/slice/pass/draw receiver UnityShadows producer. Copy the COMPLETE original 416-byte group to the draw-lifetime alias, retaining every original word, undeclared fields, unread lanes, arrays, matrices and padding; never zero source bytes. "
                + (sourceRegister == 3 ? "" : "Preserve its exact original fragment binding cb" + sourceRegister.ToString(CultureInfo.InvariantCulture) + ". ")
                + (screen ? "Preserve exact Float32 _LightShadowData.zw fade scale/add; .xy remain preserved and unread. " : "Preserve exact Float32 _LightShadowData.x strength and .zw fade scale/add; .y remains preserved and unread. ")
                + "Preserve unity_ShadowFadeCenterAndType.xyz original fade center and .w distance-blend type with unchanged source distance/comparison/interpolation/saturate and realtime/baked-occlusion arithmetic. "
                + (depth ? "Copy all four original unity_WorldToShadow matrices at byte128 without reconstruction; only the first matrix's rows8..11 are read by this qualified source, while all other elements retain original light/view/face/slice assignment. " : "This receiver declaration contains no WorldToShadow matrix. ")
                + "This is a receiver strength/fade contract with no light-bias field or substitute bias semantics. Preserve original light/pass/draw selection, native/material/renderer precedence, source-eye/view correspondence, ordinary shadow resources/samplers/formats, depth conventions, blend/depth state and scheduling. No host UnityShadows, URP settings, inferred matrices, viewer inputs or defaults are equivalent producers. Resource production/assignment remains a separate unfulfilled obligation. No native producer, shadow service, validator or runtime admission is supplied; reject registration until every original obligation is fulfilled.",subshader,pass);
    }
}
