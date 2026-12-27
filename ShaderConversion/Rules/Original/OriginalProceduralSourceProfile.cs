using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;
namespace ShaderConversion
{
    // Qualified source fields compose only within the same original material group and byte size.
    internal static class OriginalProceduralSourceProfile
    {
        private static readonly HashSet<string> Layouts = new HashSet<string>(StringComparer.Ordinal)
        {
            "$Globals:176|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V",
            "$Globals:176|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V,_DistortionBlend:168:1:0:0:V,_EmissionColor:100:3:0:0:V,_Glossiness:116:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:112:1:0:0:V",
            "$Globals:176|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V,_DistortionBlend:168:1:0:0:V,_EmissionColor:100:3:0:0:V,_Glossiness:116:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:112:1:0:0:V,_SoftParticleFadeParams:128:4:0:0:V",
            "$Globals:176|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V,_SoftParticleFadeParams:128:4:0:0:V",
            "$Globals:176|_Color:80:4:0:0:V",
            "$Globals:176|_Color:80:4:0:0:V,_Cutoff:160:1:0:0:V",
            "$Globals:176|_Color:80:4:0:0:V,_Cutoff:160:1:0:0:V,_EmissionColor:100:3:0:0:V",
            "$Globals:176|_Color:80:4:0:0:V,_EmissionColor:100:3:0:0:V",
            "$Globals:176|_Color:80:4:0:0:V,_Glossiness:116:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:112:1:0:0:V",
            "$Globals:176|_MainTex_ST:64:4:0:0:V",
            "$Globals:192|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V,_DistortionBlend:168:1:0:0:V,_EmissionColor:100:3:0:0:V,_Glossiness:116:1:0:0:V,_Metallic:112:1:0:0:V",
            "$Globals:192|_CameraFadeParams:144:4:0:0:V,_Color:80:4:0:0:V,_DistortionBlend:168:1:0:0:V,_EmissionColor:100:3:0:0:V,_Glossiness:116:1:0:0:V,_Metallic:112:1:0:0:V,_SoftParticleFadeParams:128:4:0:0:V",
            "$Globals:192|_Color:80:4:0:0:V,_ColorAddSubDiff:176:4:0:0:V",
            "$Globals:192|_Color:80:4:0:0:V,_Glossiness:116:1:0:0:V,_Metallic:112:1:0:0:V",
            "$Globals:192|_MainTex_ST:64:4:0:0:V",
            "$Globals:208|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V",
            "$Globals:208|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V,_DistortionBlend:200:1:0:0:V,_EmissionColor:132:3:0:0:V,_Glossiness:148:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:144:1:0:0:V",
            "$Globals:208|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V,_DistortionBlend:200:1:0:0:V,_EmissionColor:132:3:0:0:V,_Glossiness:148:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:144:1:0:0:V,_SoftParticleFadeParams:160:4:0:0:V",
            "$Globals:208|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V,_SoftParticleFadeParams:160:4:0:0:V",
            "$Globals:208|_Color:112:4:0:0:V",
            "$Globals:208|_Color:112:4:0:0:V,_Cutoff:192:1:0:0:V",
            "$Globals:208|_Color:112:4:0:0:V,_Cutoff:192:1:0:0:V,_EmissionColor:132:3:0:0:V",
            "$Globals:208|_Color:112:4:0:0:V,_EmissionColor:132:3:0:0:V",
            "$Globals:208|_Color:112:4:0:0:V,_Glossiness:148:1:0:0:V,_LightColor0:32:4:0:0:V,_Metallic:144:1:0:0:V",
            "$Globals:208|_MainTex_ST:96:4:0:0:V,unity_ParticleUVShiftData:64:4:0:0:V,unity_ParticleUseMeshColors:80:1:0:0:V",
            "$Globals:224|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V,_DistortionBlend:200:1:0:0:V,_EmissionColor:132:3:0:0:V,_Glossiness:148:1:0:0:V,_Metallic:144:1:0:0:V",
            "$Globals:224|_CameraFadeParams:176:4:0:0:V,_Color:112:4:0:0:V,_DistortionBlend:200:1:0:0:V,_EmissionColor:132:3:0:0:V,_Glossiness:148:1:0:0:V,_Metallic:144:1:0:0:V,_SoftParticleFadeParams:160:4:0:0:V",
            "$Globals:224|_Color:112:4:0:0:V,_ColorAddSubDiff:208:4:0:0:V",
            "$Globals:224|_Color:112:4:0:0:V,_Glossiness:148:1:0:0:V,_Metallic:144:1:0:0:V",
            "$Globals:224|_MainTex_ST:96:4:0:0:V,unity_ParticleUVShiftData:64:4:0:0:V,unity_ParticleUseMeshColors:80:1:0:0:V",
            "$Globals:64|_MainTex_ST:32:4:0:0:V",
            "$Globals:64|_Metallic:48:1:0:0:V",
            "$Globals:80|_Cutoff:32:1:0:0:V",
            "$Globals:80|_MainTex_ST:48:4:0:0:V",
            "$Globals:96|_Cutoff:52:1:0:0:V",
            "$Globals:96|_MainTex_ST:64:4:0:0:V",
            "$Globals:96|_MainTex_ST:64:4:0:0:V,unity_ParticleUVShiftData:32:4:0:0:V",
            "$Globals:96|_Metallic:80:1:0:0:V",
            "UnityDrawCallInfo:16|unity_BaseInstanceID:0:1:0:1:V",
            "UnityFog:32|unity_FogParams:16:4:0:0:V",
            "UnityLighting:768|_WorldSpaceLightPos0:0:4:0:0:V",
            "UnityLighting:768|_WorldSpaceLightPos0:0:4:0:0:V,unity_OcclusionMaskSelector:736:4:0:0:V",
            "UnityLighting:768|_WorldSpaceLightPos0:0:4:0:0:V,unity_OcclusionMaskSelector:736:4:0:0:V,unity_SHAb:656:4:0:0:V,unity_SHAg:640:4:0:0:V,unity_SHAr:624:4:0:0:V",
            "UnityLighting:768|unity_4LightAtten0:96:4:0:0:V,unity_4LightPosX0:48:4:0:0:V,unity_4LightPosY0:64:4:0:0:V,unity_4LightPosZ0:80:4:0:0:V,unity_LightColor:112:4:8:0:V,unity_SHBb:704:4:0:0:V,unity_SHBg:688:4:0:0:V,unity_SHBr:672:4:0:0:V,unity_SHC:720:4:0:0:V",
            "UnityLighting:768|unity_SHAb:656:4:0:0:V,unity_SHAg:640:4:0:0:V,unity_SHAr:624:4:0:0:V",
            "UnityLighting:768|unity_SHBb:704:4:0:0:V,unity_SHBg:688:4:0:0:V,unity_SHBr:672:4:0:0:V,unity_SHC:720:4:0:0:V",
            "UnityPerCamera:128|_ProjectionParams:64:4:0:0:V",
            "UnityPerCamera:128|_ZBufferParams:96:4:0:0:V",
            "UnityPerCamera:144|_ProjectionParams:80:4:0:0:V",
            "UnityPerCamera:144|_WorldSpaceCameraPos:64:3:0:0:V",
            "UnityPerCamera:144|_WorldSpaceCameraPos:64:3:0:0:V,_ZBufferParams:112:4:0:0:V",
            "UnityPerCamera:144|_ZBufferParams:112:4:0:0:V",
            "UnityPerDraw:160|unity_ObjectToWorld:0:4:0:0:M",
            "UnityPerDraw:160|unity_ObjectToWorld:0:4:0:0:M,unity_WorldToObject:64:4:0:0:M",
            "UnityPerDraw:176|unity_ObjectToWorld:0:4:0:0:M",
            "UnityPerDraw:176|unity_ObjectToWorld:0:4:0:0:M,unity_WorldToObject:64:4:0:0:M",
            "UnityPerFrame:368|unity_MatrixV:144:4:0:0:M",
            "UnityPerFrame:368|unity_MatrixV:144:4:0:0:M,unity_MatrixVP:272:4:0:0:M",
            "UnityPerFrame:368|unity_MatrixVP:272:4:0:0:M",
            "UnityProbeVolume:112|unity_ProbeVolumeMin:96:3:0:0:V,unity_ProbeVolumeParams:0:4:0:0:V,unity_ProbeVolumeSizeInv:80:3:0:0:V,unity_ProbeVolumeWorldToObject:16:4:0:0:M",
            "UnityReflectionProbes:128|unity_SpecCube0_BoxMax:0:4:0:0:V,unity_SpecCube0_BoxMin:16:4:0:0:V,unity_SpecCube0_HDR:48:4:0:0:V,unity_SpecCube0_ProbePosition:32:4:0:0:V,unity_SpecCube1_BoxMax:64:4:0:0:V,unity_SpecCube1_BoxMin:80:4:0:0:V,unity_SpecCube1_HDR:112:4:0:0:V,unity_SpecCube1_ProbePosition:96:4:0:0:V",
            "UnityShadows:416|_LightShadowData:384:4:0:0:V,unity_ShadowFadeCenterAndType:400:4:0:0:V",
            "UnityShadows:416|unity_LightShadowBias:80:4:0:0:V",
            "UnityStereoEyeIndex:16|unity_StereoEyeIndex:0:1:0:1:V",
            "UnityStereoGlobals:1088|unity_StereoMatrixV:128:4:2:0:M,unity_StereoMatrixVP:384:4:2:0:M,unity_StereoScaleOffset:1056:4:2:0:V",
            "UnityStereoGlobals:1088|unity_StereoMatrixV:128:4:2:0:M,unity_StereoWorldSpaceCameraPos:1024:3:2:0:V",
            "UnityStereoGlobals:1088|unity_StereoMatrixVP:384:4:2:0:M",
            "UnityStereoGlobals:1088|unity_StereoMatrixVP:384:4:2:0:M,unity_StereoScaleOffset:1056:4:2:0:V",
            "UnityStereoGlobals:1088|unity_StereoWorldSpaceCameraPos:1024:3:2:0:V",
        };
        private static readonly Dictionary<string, HashSet<string>> QualifiedFields = Layouts
            .GroupBy(shape => shape.Substring(0, shape.IndexOf('|')), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new HashSet<string>(group.SelectMany(shape =>
                shape.Substring(shape.IndexOf('|') + 1).Split(',')), StringComparer.Ordinal), StringComparer.Ordinal);
        internal static void RequireOwner(AssetTypeValueField tree, string version)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer && schema.HasProceduralFlag, "Original procedural source requires recognized nonplayer procedural storage");
            var form = Field(tree, "m_ParsedForm");
            string properties = string.Join("|", Items(Field(form, "m_PropInfo"), "m_Props").Select(p => Text(p, "m_Name") + ":" + Number(p, "m_Type")));
            bool surface = properties == "_MainTex:4|_Color:0|_Cutoff:3|_MetallicGlossMap:4|_Metallic:3|_Glossiness:3|_BumpScale:2|_BumpMap:4|_EmissionColor:0|_EmissionMap:4|_DistortionStrength:2|_DistortionBlend:3|_SoftParticlesNearFadeDistance:2|_SoftParticlesFarFadeDistance:2|_CameraNearFadeDistance:2|_CameraFarFadeDistance:2|_Mode:2|_FlipbookMode:2|_LightingEnabled:2|_DistortionEnabled:2|_EmissionEnabled:2|_BlendOp:2|_SrcBlend:2|_DstBlend:2|_ZWrite:2|_Cull:2|_SoftParticlesEnabled:2|_CameraFadingEnabled:2|_SoftParticleFadeParams:1|_CameraFadeParams:1|_DistortionStrengthScaled:2";
            Require(surface || properties == "_MainTex:4|_Color:0|_Cutoff:3|_BumpScale:2|_BumpMap:4|_EmissionColor:0|_EmissionMap:4|_DistortionStrength:2|_DistortionBlend:3|_SoftParticlesNearFadeDistance:2|_SoftParticlesFarFadeDistance:2|_CameraNearFadeDistance:2|_CameraFarFadeDistance:2|_Mode:2|_ColorMode:2|_FlipbookMode:2|_LightingEnabled:2|_DistortionEnabled:2|_EmissionEnabled:2|_BlendOp:2|_SrcBlend:2|_DstBlend:2|_ZWrite:2|_Cull:2|_SoftParticlesEnabled:2|_CameraFadingEnabled:2|_SoftParticleFadeParams:1|_CameraFadeParams:1|_ColorAddSubDiff:1|_DistortionStrengthScaled:2", "Original procedural source material shape is unqualified");
            var subs = Items(form, "m_SubShaders"); Require(subs.Count == 1, "Original procedural source requires one original subshader");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count > 0 && Number(passes[0], "m_Type") == 2 && Text(passes[0], "m_TextureName") == "_GrabTexture",
                "Original procedural source initial capture is unqualified");
            Require(passes.Skip(1).All(p => Number(p, "m_Type") == 0 && Text(p, "m_UseName") == "" && Text(p, "m_TextureName") == ""),
                "Original procedural source pass sequence contains UsePass, capture or an unknown pass type");
            var executable = passes.Skip(1).Where(p => !IsProgramless(p)).ToArray();
            Require(executable.Length == (surface ? 3 : 2) && Mode(executable[0]) == "SHADOWCASTER" && Mode(executable[1]) == "FORWARDBASE"
                && (!surface || Mode(executable[2]) == "DEFERRED"), "Original procedural source executable sequence is unqualified");
            Require(executable.All(p => Field(p, "m_HasInstancingVariant").AsBool
                && Field(p, "m_HasProceduralInstancingVariant").AsBool), "Original procedural source loses original capabilities");
        }
        internal static bool IsProgramless(AssetTypeValueField pass)
            => pass.Children.Where(field => field.FieldName == "progVertex" || field.FieldName == "progFragment"
                || field.FieldName == "progGeometry" || field.FieldName == "progHull" || field.FieldName == "progDomain" || field.FieldName == "progRayTracing")
                .All(stage => Items(stage, "m_SubPrograms").Count == 0);
        internal static string Mode(AssetTypeValueField pass)
            => Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).SingleOrDefault() ?? "";
        internal static void RequireSelector(string[] keys, AssetTypeValueField pass)
        {
            // Ordinary feature names are opaque selector identities. Exact metadata/envelope,
            // MONO/SPS cohort, stage-link and complete resource proofs qualify their programs.
            Require(keys.All(key => !string.IsNullOrEmpty(key)) && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length,
                "Original procedural source selector has empty or duplicate feature names");
            Require(keys.Count(k => k == "SHADOWS_CUBE" || k == "SHADOWS_DEPTH") == (Mode(pass) == "SHADOWCASTER" ? 1 : 0), "Original procedural source shadow selector is unqualified");
        }

        internal static OriginalSpiSourceLayout ReadSpi(AssetTypeValueField record, Func<long, string> name,
            int stage, bool stereo, Dictionary<string, AssetTypeValueField> properties, byte[] program)
        {
            string keywordField = record["m_KeywordIndices"].IsDummy ? "m_GlobalKeywordIndices" : "m_KeywordIndices";
            var keywords = Items(record, keywordField).Concat(Items(record, "m_LocalKeywordIndices")).Select(k => name(Number(k))).ToArray();
            bool procedural = keywords.Contains("PROCEDURAL_INSTANCING_ON");
            bool instanced = keywords.Contains("INSTANCING_ON");
            Require(!(procedural && instanced), "Original procedural SPI selector mixes structured and ordinary instance ownership");
            var structured = Items(record, "m_BufferParams");
            Require(structured.Count == (stage == 1 && procedural ? 1 : 0)
                && (structured.Count == 0 || name(Number(structured[0], "m_NameIndex")) == "unity_ParticleInstanceData"
                    && Number(structured[0], "m_Index") == 0 && !properties.ContainsKey("unity_ParticleInstanceData")),
                "Original procedural SPI structured binding lacks its exact source owner");
            if (instanced) return OriginalSpiSourceLayout.ReadInstanced(record, name, stage, stereo, properties, program);

            // Reuse the complete flat metadata proof without attributing the structured SRV to a texture.
            // The real record and envelope remain unchanged and are checked together below.
            var flat = record.Clone();
            ReplaceArray(Array(Field(flat, "m_BufferParams")), new List<AssetTypeValueField>());
            var layout = OriginalSpiSourceLayout.Read(flat, name, stage, stereo);
            var bases = Items(record, "m_ConstantBuffers").Where(group => name(Number(group, "m_NameIndex")) == "UnityDrawCallInfo").ToArray();
            Require(bases.Length == structured.Count, "Original procedural SPI base group lacks its structured source association");
            if (structured.Count == 0) return layout;

            var group = bases[0]; var fields = Items(group, "m_VectorParams");
            Require(Number(group, "m_Size") == 16 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0, "Original procedural SPI base requires one complete native group");
            var scalar = fields[0];
            Require(name(Number(scalar, "m_NameIndex")) == "unity_BaseInstanceID" && Number(scalar, "m_Index") == 0
                && Number(scalar, "m_Dim") == 1 && Number(scalar, "m_Type") == 1 && Number(scalar, "m_ArraySize") == 0
                && !properties.ContainsKey("unity_BaseInstanceID"), "Original procedural SPI base must remain native scalar Int32");
            int baseSlot = layout.Buffers.Single(buffer => buffer.Layout.SourceBufferName == "UnityDrawCallInfo").Register;
            Require(D3D11Original2021Source.TryReadStructuredBufferStride(program, 0, out int stride) && stride == 56,
                "Original procedural SPI requires its exact compiled readonly stride56 declaration");
            var plan = layout.Plan;
            layout.Plan = new Original2021StagePlan(stage, stereo, plan.Buffers, plan.Textures, plan.Samplers,
                plan.StereoBuffer, plan.StereoBanks, baseSlot, 0, stride);
            return layout;
        }

        internal static void RequireSpiBindings(UnityProgram program, AssetTypeValueField record,
            Func<long, string> name, OriginalSpiSourceLayout layout)
        {
            // The serializer's existing particle option checks only the exact retained engine SRV
            // binding. The separate source plan proves every compiled address and read footprint.
            var structured = layout.Plan.StructuredBufferRegister.HasValue
                ? new OriginalProceduralParticleInstancingPlan(layout.Plan.BaseBuffer.Value, false, false, layout.Plan.Stereo)
                : null;
            RequirePreserved(UnityBindings.Rewrite(program, record, name, new BufferBindingEdit[0], new HashSet<string>(), structured)
                .SequenceEqual(program.Bindings), "Original procedural SPI native bindings cannot round-trip");
        }

        internal static OriginalUnadmittedNativeBuffer Read(AssetTypeValueField group, Func<long, string> name, string version)
        {
            string FieldShape(AssetTypeValueField f, bool matrix) => name(Number(f, "m_NameIndex")) + ":" + Number(f, "m_Index") + ":"
                + Number(f, matrix ? "m_RowCount" : "m_Dim") + ":" + Number(f, "m_ArraySize") + ":" + Number(f, "m_Type") + ":" + (matrix ? "M" : "V");
            string groupShape = name(Number(group, "m_NameIndex")) + ":" + Number(group, "m_Size");
            var fields = Items(group, "m_VectorParams").Select(f => FieldShape(f, false))
                .Concat(Items(group, "m_MatrixParams").Select(f => FieldShape(f, true))).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            string shape = groupShape + "|" + string.Join(",", fields);
            bool unlitDistortion = version == "2019.3.15f1" && (shape == "$Globals:176|_Color:80:4:0:0:V,_DistortionBlend:168:1:0:0:V"
                || shape == "$Globals:208|_Color:112:4:0:0:V,_DistortionBlend:200:1:0:0:V");
            // Feature selectors can remove independently optional fields. Each retained field still needs
            // its exact name, offset, numeric type, dimensions and array count in this same-sized group.
            bool composedFields = fields.Length > 0 && QualifiedFields.TryGetValue(groupShape, out var qualifiedFields)
                && fields.All(qualifiedFields.Contains);
            Require(Layouts.Contains(shape) || unlitDistortion || composedFields, "Original procedural source native field layout is unqualified");
            // Validate unique names, occupancy, alignment and bounds after composition; overlapping
            // alternatives cannot become a new valid layout merely because each field is qualified.
            return OriginalUnadmittedNativeBuffer.Read(group, name);
        }
    }
}
