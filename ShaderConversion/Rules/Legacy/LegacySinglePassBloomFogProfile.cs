using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using D = ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A distinct complete single-pass source profile; the earlier shadow owner is unchanged.
    internal static class LegacySinglePassBloomFogProfile
    {
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO", Height = "_BLOOMHEIGHTFOG_ON";
        private static readonly string[] FragmentLocals = { Height, "_FRAGCOLALTMASKSETUPMODE_ON", "_ALFRAGCOLFLICKERSWAP_ON" };
        private static readonly string[] NativeFields = { "_CustomFogTextureToScreenRatio", "_StereoCameraEyeOffset", "_CustomFogOffset", "_CustomFogAttenuation", "_DirectionalLightColors", "_UserColorLeft", "_UserColorRight", "_CustomFogHeightFogStartY", "_CustomFogHeightFogHeight" };

        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1 && LegacyBloomFogProfile.IsCandidate(tree, version);
        }

        internal static void RequireOwner(AssetTypeValueField tree, Dictionary<string, AssetTypeValueField> properties)
        {
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "Original single-pass bloom fog requires its complete ForwardBase owner");
            var pass = Items(subs[0], "m_Passes")[0];
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && modes.Length == 1 && modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original single-pass bloom fog topology");
            Require(new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0), "Unqualified single-pass bloom stage");
            foreach (var semantic in NativeFields.Concat(new[] { LegacyBloomFogProfile.TextureName, "_AudioTexture", "_AudioTexture_ST", "_AudioTexture_TexelSize" }))
                Require(!properties.ContainsKey(semantic), "Original single-pass bloom native/material ownership differs: " + semantic);
            foreach (var semantic in new[] { "_MainTex", "_BSColorGradient" })
                Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == 4 && Number(property, "m_Flags") == 0 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2, "Single-pass bloom material texture differs: " + semantic);
            Require(properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0 && Number(color, "m_Flags") == 64, "Single-pass bloom requires authored HDR color");
            var names = Items(pass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var locals = stage == "progVertex" ? new[] { Height } : FragmentLocals;
                var selectors = new HashSet<int>();
                foreach (var record in Items(Field(pass, stage), "m_SubPrograms"))
                {
                    var globals = Items(record, "m_GlobalKeywordIndices").Select(k => names[Number(k)]).ToArray();
                    var local = Items(record, "m_LocalKeywordIndices").Select(k => names[Number(k)]).ToArray();
                    Require(globals.Length <= 1 && globals.All(k => k == Stereo) && local.Distinct().Count() == local.Length && local.All(locals.Contains), "Unqualified single-pass bloom selector");
                    int bits = globals.Length;
                    for (int i = 0; i < locals.Length; i++) if (local.Contains(locals[i])) bits |= 1 << (i + 1);
                    Require(selectors.Add(bits), "Duplicate single-pass bloom selector");
                    RequireRecord(record, stage == "progVertex" ? 1 : 0, globals.Length == 1, i => names[i]);
                }
                Require(selectors.SetEquals(Enumerable.Range(0, 1 << (locals.Length + 1))), "Incomplete single-pass bloom selector cohort");
            }
        }

        internal static void RequireRecord(AssetTypeValueField record, int stage, bool stereo, Func<long, string> name)
        {
            Require((stage == 1 || stage == 0) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 4075, "Unqualified single-pass bloom stage/model");
            foreach (var field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }) Require(Items(record, field).Count == 0, "Unqualified single-pass bloom loose binding");
            var groups = Items(record, "m_ConstantBuffers");
            Require(groups.All(g => Items(g, "m_StructParams").Count == 0), "Unqualified single-pass bloom structure");
            string signature = string.Join("|", groups.Select(g => name(Number(g, "m_NameIndex")) + ":" + Number(g, "m_Size") + "," + string.Join(",", new[] { "m_VectorParams", "m_MatrixParams" }.SelectMany(kind => Items(g, kind).Select(q => name(Number(q, "m_NameIndex")) + ":" + Number(q, "m_Index") + ":" + Number(q, "m_Type") + ":" + Number(q, "m_ArraySize") + ":" + Number(q, kind == "m_VectorParams" ? "m_Dim" : "m_RowCount") + ":" + kind)))));
            bool height = Items(record, "m_LocalKeywordIndices").Any(k => name(Number(k)) == Height);
            string expected = stage == 1 ? stereo ? progVertexTrue0 : progVertexFalse0 : stereo ? height ? progFragmentTrue1 : progFragmentTrue0 : height ? progFragmentFalse1 : progFragmentFalse0;
            Require(signature == expected, "Unqualified single-pass bloom typed buffer layout");
            var bindings = Items(record, "m_ConstantBufferBindings");
            Require(bindings.Count == groups.Count && groups.Select((g, i) => bindings.Count(b => Number(b, "m_NameIndex") == Number(g, "m_NameIndex") && Number(b, "m_Index") == i) == 1).All(v => v), "Unqualified single-pass bloom buffer slots");
            var textures = Items(record, "m_TextureParams");
            var textureNames = stage == 1 ? new string[0] : new[] { LegacyBloomFogProfile.TextureName, "_AudioTexture", "_MainTex", "_BSColorGradient" };
            Require(textures.Count == textureNames.Length && textures.Select((t, i) => name(Number(t, "m_NameIndex")) == textureNames[i] && Number(t, "m_Index") == i && Number(t, "m_Dim") == 2 && Number(t, "m_SamplerIndex") == (i == 0 ? 0 : -1) && !Field(t, "m_MultiSampled").AsBool).All(v => v), "Unqualified single-pass bloom resources");
            var samplers = Items(record, "m_Samplers");
            Require(samplers.Count == (stage == 1 ? 0 : 2) && samplers.Select((s, i) => Number(s, "sampler") == 2 - i && Number(s, "bindPoint") == i + 1).All(v => v), "Unqualified single-pass bloom inline samplers");
        }

        internal static string Value(RuntimeBufferParameter field)
        {
            int offset, components;
            switch (field.Semantic)
            {
                case "_UserColorLeft": offset = 688; components = 4; break;
                case "_UserColorRight": offset = 704; components = 4; break;
                case "_CustomFogHeightFogStartY": offset = 136; components = 1; break;
                case "_CustomFogHeightFogHeight": offset = 140; components = 1; break;
                default: return null;
            }
            Require(field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == components && field.ArrayCount == 0 && field.MatrixRows == 0 && field.ByteOffset == offset, "Unqualified single-pass bloom native value layout");
            return "UNFULFILLED exact original Float32 value " + field.Semantic + " in the complete1120-byte native mixed group. Preserve source words, native property precedence, original producer and draw lifetime; no host color/fog alias, default or runtime provider is supplied.";
        }

        internal static RuntimeNativeTexturePlan Texture(string semantic)
        {
            if (semantic != LegacyBloomFogProfile.TextureName && semantic != "_AudioTexture") return null;
            return new RuntimeNativeTexturePlan(semantic, 2, "UNFULFILLED exact original single-pass2019.3 source Texture2D " + semantic + ". Preserve actual source resource/view identity, all pixels and returned words, original sampler and sample/RESINFO/LD coordinates, format, extent, orientation, camera/eye correspondence, native precedence, update order and lifetime. Bloom uses live TEXCOORD9.xy produced with the native ratio1104 and eye-offset1112; AudioTexture uses direct integer LD and native extent queries. Names/dimensions prove no provider. No URP bloom/camera texture, generated image, guessed/default value, scheduling or runtime admission is supplied.");
        }

        internal static void ValidateProgram(int stage, bool stereo, byte[] dxbc, StageConversionReport report)
        {
            var shader = D.DecodeShader(DxbcProgramModel.ShaderSection(D.ParseContainer(dxbc)).Data);
            if (stage == 1)
            {
                if (!stereo) return;
                var suffix = CoordinateSuffix.SelectMany(w => w).ToArray();
                Require(report.IdentityScaleOffsetReadCount == 2 && shader.Instructions.SelectMany(i => i.Words).Reverse().Take(suffix.Length).Reverse().SequenceEqual(suffix), "Unproved single-pass bloom live/dead coordinate separation");
                return;
            }
            Require(!report.WritesFragmentDepth && report.StereoTextureSampleCount == 0 && report.OriginalInputs.All(i => i.Register != 4 || i.ConsumedMask == 0), "Single-pass bloom consumer reads the packed coordinate");
            var instructions = shader.Instructions.Where(i => !D.IsDeclaration(i.Opcode)).ToArray();
            var bloom = instructions.Where(i => i.Operands.SelectMany(o => o.Walk()).Any(o => D.IsRegister(o, D.Resource, 0))).ToArray();
            Require(bloom.Length == 1 && bloom[0].Words.Length == 9 && bloom[0].Words[0] == 0x09000045 && bloom[0].Words.Skip(3).SequenceEqual(new uint[] { 0x00101046,5,0x00107e46,0,0x00106000,0 }), "Unproved single-pass bloom live sample");
            var audio = instructions.Where(i => i.Operands.SelectMany(o => o.Walk()).Any(o => D.IsRegister(o, D.Resource, 1))).ToArray();
            Require(audio.Length == 5 && audio[0].Words.SequenceEqual(new uint[] { 0x0700003d,0x001000f2,4,0x00004001,0,0x00107e46,1 }), "Unproved single-pass audio extent query");
            for (int i = 1; i < audio.Length; i++) Require(audio[i].Words.SequenceEqual(new uint[] { 0x0a00002d,0x001000f2,(uint)(3+i),0x00004002,(uint)(i-1),23,0,0,0x00107e46,1 }), "Unproved single-pass audio direct load");
        }

        internal static void ValidateLinks(AssetTypeValueField pass, Func<long, string> name, Func<int, byte[]> program, Func<AssetTypeValueField, int, bool, ProgramRetargetingPlan> plan)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            foreach (var fragment in Items(Field(pass, "progFragment"), "m_SubPrograms"))
            {
                bool stereo = Items(fragment, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == Stereo);
                bool height = Items(fragment, "m_LocalKeywordIndices").Any(k => name(Number(k)) == Height);
                var matching = vertices.Where(v => Items(v, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == Stereo) == stereo && Items(v, "m_LocalKeywordIndices").Any(k => name(Number(k)) == Height) == height).ToArray();
                Require(matching.Length == 1, "Unpaired single-pass bloom producer");
                var vertex = matching[0];
                var result = D3D11ProgramRetargeter.ValidateOriginalStaticLink(program(checked((int)Number(vertex, "m_BlobIndex"))), plan(vertex, 1, stereo), program(checked((int)Number(fragment, "m_BlobIndex"))), plan(fragment, 0, stereo));
                RequireProgram(result.RejectionKind, "Single-pass bloom stage link: " + string.Join("; ", result.Diagnostics));
            }
        }

        private const string progVertexFalse0 = "$Globals:1120,_CustomFogTextureToScreenRatio:1104:0:0:2:m_VectorParams,_StereoCameraEyeOffset:1112:0:0:1:m_VectorParams|UnityPerCamera:144,_ProjectionParams:80:0:0:4:m_VectorParams|UnityPerDraw:176,unity_WorldTransformParams:144:0:0:4:m_VectorParams,unity_ObjectToWorld:0:0:0:4:m_MatrixParams,unity_WorldToObject:64:0:0:4:m_MatrixParams|UnityPerFrame:368,unity_StereoEyeIndex:336:1:0:1:m_VectorParams,unity_MatrixVP:272:0:0:4:m_MatrixParams";
        private const string progVertexTrue0 = "$Globals:1120,_CustomFogTextureToScreenRatio:1104:0:0:2:m_VectorParams,_StereoCameraEyeOffset:1112:0:0:1:m_VectorParams|UnityPerCamera:128,_ProjectionParams:64:0:0:4:m_VectorParams|UnityPerDraw:176,unity_WorldTransformParams:144:0:0:4:m_VectorParams,unity_ObjectToWorld:0:0:0:4:m_MatrixParams,unity_WorldToObject:64:0:0:4:m_MatrixParams|UnityStereoGlobals:1088,unity_StereoScaleOffset:1056:0:2:4:m_VectorParams,unity_StereoMatrixVP:384:0:2:4:m_MatrixParams|UnityStereoEyeIndex:16,unity_StereoEyeIndex:0:1:0:1:m_VectorParams";
        private const string progFragmentFalse0 = "$Globals:1120,_DirectionalLightColors:48:0:5:4:m_VectorParams,_CustomFogOffset:128:0:0:1:m_VectorParams,_CustomFogAttenuation:132:0:0:1:m_VectorParams,_CustomColors:160:0:0:1:m_VectorParams,_Color:176:0:0:4:m_VectorParams,_mainALDebug:192:0:0:1:m_VectorParams,_fragColEnableBF:396:0:0:1:m_VectorParams,_ClipThreshold:400:0:0:1:m_VectorParams,_MainTexCutoff:404:0:0:1:m_VectorParams,_MainTexChannel:408:0:0:1:m_VectorParams,_TexModeMatcap:412:0:0:1:m_VectorParams,_MainTexAnimationSpeed:416:0:0:1:m_VectorParams,_MainTexAnimationInvert:436:0:0:1:m_VectorParams,_MainTexAnimationAniAngle:440:0:0:1:m_VectorParams,_MainTex_ST:448:0:0:4:m_VectorParams,_MainTexAnimationAngle:464:0:0:1:m_VectorParams,_AltSaberColor:616:0:0:1:m_VectorParams,_BSColorType:620:0:0:1:m_VectorParams,_BSGradientAnimSpeed:624:0:0:1:m_VectorParams,_EmisAltColorGradientInvert:644:0:0:1:m_VectorParams,_BSGradientScale:648:0:0:1:m_VectorParams,_BSColorGradient_ST:656:0:0:4:m_VectorParams,_BSGradientAngle:672:0:0:1:m_VectorParams,_CCOverrideFrom:676:0:0:1:m_VectorParams,_CCAltVertGammaCorrect:680:0:0:1:m_VectorParams,_UserColorLeft:688:0:0:4:m_VectorParams,_UserColorRight:704:0:0:4:m_VectorParams,_Glow:1044:0:0:1:m_VectorParams,_FogStartOffset:1084:0:0:1:m_VectorParams,_FogScale:1088:0:0:1:m_VectorParams|UnityPerCamera:144,_Time:0:0:0:4:m_VectorParams,_WorldSpaceCameraPos:64:0:0:3:m_VectorParams|UnityPerFrame:368,unity_MatrixV:144:0:0:4:m_MatrixParams";
        private const string progFragmentFalse1 = "$Globals:1120,_DirectionalLightColors:48:0:5:4:m_VectorParams,_CustomFogOffset:128:0:0:1:m_VectorParams,_CustomFogAttenuation:132:0:0:1:m_VectorParams,_CustomFogHeightFogStartY:136:0:0:1:m_VectorParams,_CustomFogHeightFogHeight:140:0:0:1:m_VectorParams,_CustomColors:160:0:0:1:m_VectorParams,_Color:176:0:0:4:m_VectorParams,_mainALDebug:192:0:0:1:m_VectorParams,_fragColEnableBF:396:0:0:1:m_VectorParams,_ClipThreshold:400:0:0:1:m_VectorParams,_MainTexCutoff:404:0:0:1:m_VectorParams,_MainTexChannel:408:0:0:1:m_VectorParams,_TexModeMatcap:412:0:0:1:m_VectorParams,_MainTexAnimationSpeed:416:0:0:1:m_VectorParams,_MainTexAnimationInvert:436:0:0:1:m_VectorParams,_MainTexAnimationAniAngle:440:0:0:1:m_VectorParams,_MainTex_ST:448:0:0:4:m_VectorParams,_MainTexAnimationAngle:464:0:0:1:m_VectorParams,_AltSaberColor:616:0:0:1:m_VectorParams,_BSColorType:620:0:0:1:m_VectorParams,_BSGradientAnimSpeed:624:0:0:1:m_VectorParams,_EmisAltColorGradientInvert:644:0:0:1:m_VectorParams,_BSGradientScale:648:0:0:1:m_VectorParams,_BSColorGradient_ST:656:0:0:4:m_VectorParams,_BSGradientAngle:672:0:0:1:m_VectorParams,_CCOverrideFrom:676:0:0:1:m_VectorParams,_CCAltVertGammaCorrect:680:0:0:1:m_VectorParams,_UserColorLeft:688:0:0:4:m_VectorParams,_UserColorRight:704:0:0:4:m_VectorParams,_Glow:1044:0:0:1:m_VectorParams,_FogStartOffset:1084:0:0:1:m_VectorParams,_FogScale:1088:0:0:1:m_VectorParams,_FogHeightOffset:1092:0:0:1:m_VectorParams,_FogHeightScale:1096:0:0:1:m_VectorParams|UnityPerCamera:144,_Time:0:0:0:4:m_VectorParams,_WorldSpaceCameraPos:64:0:0:3:m_VectorParams|UnityPerFrame:368,unity_MatrixV:144:0:0:4:m_MatrixParams";
        private const string progFragmentTrue0 = "$Globals:1120,_DirectionalLightColors:48:0:5:4:m_VectorParams,_CustomFogOffset:128:0:0:1:m_VectorParams,_CustomFogAttenuation:132:0:0:1:m_VectorParams,_CustomColors:160:0:0:1:m_VectorParams,_Color:176:0:0:4:m_VectorParams,_mainALDebug:192:0:0:1:m_VectorParams,_fragColEnableBF:396:0:0:1:m_VectorParams,_ClipThreshold:400:0:0:1:m_VectorParams,_MainTexCutoff:404:0:0:1:m_VectorParams,_MainTexChannel:408:0:0:1:m_VectorParams,_TexModeMatcap:412:0:0:1:m_VectorParams,_MainTexAnimationSpeed:416:0:0:1:m_VectorParams,_MainTexAnimationInvert:436:0:0:1:m_VectorParams,_MainTexAnimationAniAngle:440:0:0:1:m_VectorParams,_MainTex_ST:448:0:0:4:m_VectorParams,_MainTexAnimationAngle:464:0:0:1:m_VectorParams,_AltSaberColor:616:0:0:1:m_VectorParams,_BSColorType:620:0:0:1:m_VectorParams,_BSGradientAnimSpeed:624:0:0:1:m_VectorParams,_EmisAltColorGradientInvert:644:0:0:1:m_VectorParams,_BSGradientScale:648:0:0:1:m_VectorParams,_BSColorGradient_ST:656:0:0:4:m_VectorParams,_BSGradientAngle:672:0:0:1:m_VectorParams,_CCOverrideFrom:676:0:0:1:m_VectorParams,_CCAltVertGammaCorrect:680:0:0:1:m_VectorParams,_UserColorLeft:688:0:0:4:m_VectorParams,_UserColorRight:704:0:0:4:m_VectorParams,_Glow:1044:0:0:1:m_VectorParams,_FogStartOffset:1084:0:0:1:m_VectorParams,_FogScale:1088:0:0:1:m_VectorParams|UnityPerCamera:128,_Time:0:0:0:4:m_VectorParams|UnityStereoGlobals:1088,unity_StereoWorldSpaceCameraPos:1024:0:2:3:m_VectorParams,unity_StereoMatrixV:128:0:2:4:m_MatrixParams|UnityStereoEyeIndex:16,unity_StereoEyeIndex:0:1:0:1:m_VectorParams";
        private const string progFragmentTrue1 = "$Globals:1120,_DirectionalLightColors:48:0:5:4:m_VectorParams,_CustomFogOffset:128:0:0:1:m_VectorParams,_CustomFogAttenuation:132:0:0:1:m_VectorParams,_CustomFogHeightFogStartY:136:0:0:1:m_VectorParams,_CustomFogHeightFogHeight:140:0:0:1:m_VectorParams,_CustomColors:160:0:0:1:m_VectorParams,_Color:176:0:0:4:m_VectorParams,_mainALDebug:192:0:0:1:m_VectorParams,_fragColEnableBF:396:0:0:1:m_VectorParams,_ClipThreshold:400:0:0:1:m_VectorParams,_MainTexCutoff:404:0:0:1:m_VectorParams,_MainTexChannel:408:0:0:1:m_VectorParams,_TexModeMatcap:412:0:0:1:m_VectorParams,_MainTexAnimationSpeed:416:0:0:1:m_VectorParams,_MainTexAnimationInvert:436:0:0:1:m_VectorParams,_MainTexAnimationAniAngle:440:0:0:1:m_VectorParams,_MainTex_ST:448:0:0:4:m_VectorParams,_MainTexAnimationAngle:464:0:0:1:m_VectorParams,_AltSaberColor:616:0:0:1:m_VectorParams,_BSColorType:620:0:0:1:m_VectorParams,_BSGradientAnimSpeed:624:0:0:1:m_VectorParams,_EmisAltColorGradientInvert:644:0:0:1:m_VectorParams,_BSGradientScale:648:0:0:1:m_VectorParams,_BSColorGradient_ST:656:0:0:4:m_VectorParams,_BSGradientAngle:672:0:0:1:m_VectorParams,_CCOverrideFrom:676:0:0:1:m_VectorParams,_CCAltVertGammaCorrect:680:0:0:1:m_VectorParams,_UserColorLeft:688:0:0:4:m_VectorParams,_UserColorRight:704:0:0:4:m_VectorParams,_Glow:1044:0:0:1:m_VectorParams,_FogStartOffset:1084:0:0:1:m_VectorParams,_FogScale:1088:0:0:1:m_VectorParams,_FogHeightOffset:1092:0:0:1:m_VectorParams,_FogHeightScale:1096:0:0:1:m_VectorParams|UnityPerCamera:128,_Time:0:0:0:4:m_VectorParams|UnityStereoGlobals:1088,unity_StereoWorldSpaceCameraPos:1024:0:2:3:m_VectorParams,unity_StereoMatrixV:128:0:2:4:m_MatrixParams|UnityStereoEyeIndex:16,unity_StereoEyeIndex:0:1:0:1:m_VectorParams";

        private static readonly uint[][] CoordinateSuffix = {
            new uint[] { 0x08000038u,0x00100012u,0x00000000u,0x0010001au,0x00000001u,0x0020800au,0x00000001u,0x00000004u },
            new uint[] { 0x07000038u,0x00100082u,0x00000000u,0x0010000au,0x00000000u,0x00004001u,0x3f000000u },
            new uint[] { 0x0a000038u,0x00100052u,0x00000000u,0x00100306u,0x00000001u,0x00004002u,0x3f000000u,0x00000000u,0x3f000000u,0x00000000u },
            new uint[] { 0x07000000u,0x00100032u,0x00000000u,0x00100aa6u,0x00000000u,0x001000c6u,0x00000000u },
            new uint[] { 0x06000036u,0x00100042u,0x00000000u,0x0020800au,0x00000004u,0x00000000u },
            new uint[] { 0x0a000038u,0x00100032u,0x00000001u,0x00100ff6u,0x00000001u,0x06208ae6u,0x00000003u,0x00000042u,0x0010002au,0x00000000u },
            new uint[] { 0x0c000032u,0x00102032u,0x00000004u,0x00100046u,0x00000000u,0x06208046u,0x00000003u,0x00000042u,0x0010002au,0x00000000u,0x00100046u,0x00000001u },
            new uint[] { 0x0700000eu,0x00100032u,0x00000000u,0x00100046u,0x00000000u,0x00100ff6u,0x00000001u },
            new uint[] { 0x05000036u,0x001020c2u,0x00000004u,0x00100ea6u,0x00000001u },
            new uint[] { 0x05000036u,0x001020c2u,0x00000005u,0x00100ea6u,0x00000001u },
            new uint[] { 0x0600002bu,0x00100042u,0x00000000u,0x0020800au,0x00000004u,0x00000000u },
            new uint[] { 0x0800000fu,0x00100042u,0x00000000u,0x00208aa6u,0x00000000u,0x00000045u,0x00100aa6u,0x00000000u },
            new uint[] { 0x09000000u,0x00100042u,0x00000000u,0x0010002au,0x00000000u,0x8020802au,0x00000041u,0x00000000u,0x00000045u },
            new uint[] { 0x07000000u,0x00100012u,0x00000000u,0x0010000au,0x00000000u,0x0010002au,0x00000000u },
            new uint[] { 0x0a000000u,0x00100032u,0x00000000u,0x00100046u,0x00000000u,0x00004002u,0xbf000000u,0xbf000000u,0x00000000u,0x00000000u },
            new uint[] { 0x0a000032u,0x00102022u,0x00000005u,0x0010001au,0x00000000u,0x0020801au,0x00000000u,0x00000045u,0x00004001u,0x3f000000u },
            new uint[] { 0x0a000032u,0x00102012u,0x00000005u,0x0010000au,0x00000000u,0x0020800au,0x00000000u,0x00000045u,0x00004001u,0x3f000000u },
            new uint[] { 0x05000036u,0x00102032u,0x00000007u,0x00101046u,0x00000003u },
            new uint[] { 0x08000036u,0x001020c2u,0x00000007u,0x00004002u,0x00000000u,0x00000000u,0x00000000u,0x00000000u },
            new uint[] { 0x05000036u,0x001020f2u,0x00000008u,0x00101e46u,0x00000004u },
            new uint[] { 0x05000036u,0x001020f2u,0x00000009u,0x00101e46u,0x00000000u },
            new uint[] { 0x0100003eu },
        };
    }
}
