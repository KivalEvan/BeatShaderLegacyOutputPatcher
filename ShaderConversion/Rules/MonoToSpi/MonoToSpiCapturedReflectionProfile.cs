using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiCapturedReflectionProfile
    {
        private sealed class FieldSpec
        {
            internal readonly string Name;
            internal readonly int Offset, Width;
            internal readonly bool Matrix;
            internal FieldSpec(string name,int offset,int width,bool matrix=false)
            { Name=name;Offset=offset;Width=width;Matrix=matrix; }
        }
        private sealed class GroupSpec
        {
            internal readonly string Name;
            internal readonly int Bytes;
            internal readonly FieldSpec[] Fields;
            internal readonly int[] Masks;
            internal GroupSpec(string name,int bytes,FieldSpec[] fields,int[] masks)
            { Name=name;Bytes=bytes;Fields=fields;Masks=masks; }
        }
        internal static bool IsCandidate(AssetTypeValueField tree,string version)
        {
            if(version!="2019.3.2f1")return false;
            var form=Field(tree,"m_ParsedForm");var subs=Items(form,"m_SubShaders");
            return subs.Count==1&&Items(subs[0],"m_Passes").Count==2
                &&Text(Items(subs[0],"m_Passes")[0],"m_TextureName")=="_SceneColor"
                &&Items(Field(form,"m_PropInfo"),"m_Props").Select(p=>Text(p,"m_Name")).SequenceEqual(PropertyNames);
        }
        internal static void RequireOwner(AssetTypeValueField tree,string version)
        {
            Require(version=="2019.3.2f1"&&LegacyUnlitRule.EntrySize(tree)==12&&Field(tree,"m_ShaderIsBaked").AsBool
                &&Items(tree,"platforms").Select(Number).SequenceEqual(new[]{4L})&&ShaderSerializationSchema.NonModifiableTextures(tree).Count==0,
                "Unqualified captured reflection original source/backend");
            var form=Field(tree,"m_ParsedForm");var subs=Items(form,"m_SubShaders");
            Require(subs.Count==1&&Items(subs[0],"m_Passes").Count==2&&Number(subs[0],"m_LOD")==300
                &&Items(form,"m_Dependencies").Count==0&&Text(form,"m_FallbackName")=="VertexLit"
                &&Items(tree,"m_Dependencies").Count==1,"Captured reflection requires its complete original capture/ForwardBase/dependency owner");
            RequireTags(Field(subs[0],"m_Tags"),new[]{"PerformanceChecks","False","RenderType","Opaque"});
            var props=Items(Field(form,"m_PropInfo"),"m_Props");ShaderMaterialProperties.Read(props,version);
            Require(props.Count==PropertyNames.Length,"Captured reflection complete property count differs");
            for(int i=0;i<props.Count;i++)Require(Text(props[i],"m_Name")==PropertyNames[i]&&Number(props[i],"m_Type")==PropertyTypes[i]
                &&Number(props[i],"m_Flags")==PropertyFlags[i]&&Items(props[i],"m_Attributes").Select(a=>a.AsString).SequenceEqual(PropertyAttributes[i])
                &&Number(Field(props[i],"m_DefTexture"),"m_TexDim")== (PropertyTypes[i]==4?2:1),"Captured reflection original property differs: "+PropertyNames[i]);
            var passes=Items(subs[0],"m_Passes");var capture=passes[0];var pass=passes[1];
            Require(Number(capture,"m_Type")==2&&Number(capture,"m_ProgramMask")==0&&Text(capture,"m_Name")==""
                &&Text(capture,"m_UseName")==""&&Text(capture,"m_TextureName")=="_SceneColor"
                &&!Field(capture,"m_HasInstancingVariant").AsBool&&!Field(capture,"m_HasProceduralInstancingVariant").AsBool
                &&Items(capture,"m_NameIndices").Count==0,"Captured reflection original named capture differs");
            foreach(string stage in new[]{"progVertex","progFragment","progGeometry","progHull","progDomain","progRayTracing"})
                Require(Items(Field(capture,stage),"m_SubPrograms").Count==0,"Captured reflection capture contains an executable stage");
            Require(Number(pass,"m_Type")==0&&Number(pass,"m_ProgramMask")==6&&Text(pass,"m_Name")==""&&Text(pass,"m_UseName")==""
                &&Text(pass,"m_TextureName")==""&&Field(pass,"m_HasInstancingVariant").AsBool&&!Field(pass,"m_HasProceduralInstancingVariant").AsBool,
                "Captured reflection original executable pass/capabilities differ");
            RequireTags(Field(capture,"m_Tags"),new[]{"LIGHTMODE","ALWAYS"});RequireTags(Field(pass,"m_Tags"),new string[0]);
            var state=Field(pass,"m_State");Require(Text(state,"m_Name")=="FORWARD"&&!Field(state,"lighting").AsBool
                &&!Field(state,"rtSeparateBlend").AsBool&&Number(state,"m_LOD")==300&&Number(state,"fogMode")==-1,
                "Captured reflection original executable state differs");
            RequireTags(Field(state,"m_Tags"),new[]{"LIGHTMODE","FORWARDBASE","PerformanceChecks","False","RenderType","Opaque","SHADOWSUPPORT","true"});
        }
        private static void RequireTags(AssetTypeValueField tags,string[] expected)
            =>Require(Items(tags,"tags").SelectMany(t=>new[]{Text(t,"first"),Text(t,"second")}).SequenceEqual(expected),"Captured reflection original ordered tags differ");

        internal static string[][] Selectors(bool vertex)
            => (vertex?new[]{0,3,2,5,4,7,6,9,8,11,10,13,12,15,14,1}:new[]{0,3,2,5,4,7,6,1})
                .Select(mask=>new[]{"DIRECTIONAL"}.Concat((mask&2)!=0?new[]{"LIGHTPROBE_SH"}:new string[0])
                    .Concat((mask&4)!=0?new[]{"SHADOWS_SCREEN"}:new string[0]).Concat((mask&8)!=0?new[]{"VERTEXLIGHT_ON"}:new string[0])
                    .Concat((mask&1)!=0?new[]{"_TINT_EMISSION"}:new string[0]).ToArray()).ToArray();

        internal static MonoToSpiCapturedReflectionPlan Plan(AssetTypeValueField record,bool vertex,bool probe,Func<long,string> name)
        {
            Require(Number(Field(record,"m_Channels"),"m_SourceMap")== (vertex?51:0),"Captured reflection channel map differs");
            Require(Items(Field(record,"m_Channels"),"m_Channels").Select(c=>Number(c,"source")+":"+Number(c,"target"))
                .SequenceEqual(vertex?new[]{"0:0","1:1","4:5","5:6"}:new string[0]),"Captured reflection original channels differ");
            foreach(string kind in new[]{"m_VectorParams","m_MatrixParams","m_BufferParams","m_UAVParams","m_Samplers"})
                Require(Items(record,kind).Count==0,"Captured reflection loose/structured resource differs: "+kind);
            var expected=Groups(vertex,probe);var groups=Items(record,"m_ConstantBuffers");var bindings=Items(record,"m_ConstantBufferBindings");
            Require(groups.Count==expected.Length&&bindings.Count==expected.Length,"Captured reflection complete source buffer count differs");
            for(int i=0;i<groups.Count;i++)
            {
                var group=groups[i];var e=expected[i];Require(name(Number(group,"m_NameIndex"))==e.Name&&Number(group,"m_Size")==e.Bytes
                    &&Items(group,"m_StructParams").Count==0&&Number(bindings[i],"m_NameIndex")==Number(group,"m_NameIndex")&&Number(bindings[i],"m_Index")==i,
                    "Captured reflection complete source buffer order/slot differs");
                foreach(bool matrix in new[]{false,true})
                {
                    var fields=Items(group,matrix?"m_MatrixParams":"m_VectorParams");var specs=e.Fields.Where(f=>f.Matrix==matrix).ToArray();
                    Require(fields.Count==specs.Length,"Captured reflection complete source field count differs");
                    for(int n=0;n<fields.Count;n++)Require(name(Number(fields[n],"m_NameIndex"))==specs[n].Name&&Number(fields[n],"m_Index")==specs[n].Offset
                        &&Number(fields[n],"m_Type")==0&&Number(fields[n],"m_ArraySize")==0&&Number(fields[n],matrix?"m_RowCount":"m_Dim")==specs[n].Width,
                        "Captured reflection complete original Float32 field differs: "+specs[n].Name);
                }
            }
            var textures=Items(record,"m_TextureParams");string[] textureNames=vertex?new string[0]:new[]{"_MainTex","_OcclusionMap","unity_SpecCube0","unity_SpecCube1"}
                .Concat(probe?new[]{"unity_ProbeVolumeSH"}:new string[0]).ToArray();int[] sampler=probe?new[]{2,3,0,-1,1}:new[]{1,2,0,-1};
            Require(textures.Count==textureNames.Length,"Captured reflection full source texture count differs");
            for(int i=0;i<textures.Count;i++)Require(name(Number(textures[i],"m_NameIndex"))==textureNames[i]&&Number(textures[i],"m_Index")==i
                &&Number(textures[i],"m_SamplerIndex")==sampler[i]&&Number(textures[i],"m_Dim")== (i<2?2:i<4?4:3)
                &&!Field(textures[i],"m_MultiSampled").AsBool,"Captured reflection original texture/sampler/dimension differs");
            return new MonoToSpiCapturedReflectionPlan(vertex?1:0,probe,expected.Select((g,i)=>new ConstantBufferSlot(i,g.Bytes/16,g.Masks)));
        }

        internal static void RewriteVertexMetadata(AssetTypeValueField record,Func<string,long> index)
        {
            var frame=Items(record,"m_ConstantBuffers")[3];var binding=Items(record,"m_ConstantBufferBindings")[3];
            SetNumber(Field(frame,"m_NameIndex"),index("UnityStereoViewBuffer"));SetNumber(Field(frame,"m_Size"),1056);SetNumber(Field(binding,"m_NameIndex"),Number(frame,"m_NameIndex"));
            var vp=Items(frame,"m_MatrixParams").Single();SetNumber(Field(vp,"m_NameIndex"),index("unity_StereoMatrixVP"));SetNumber(Field(vp,"m_Index"),512);SetNumber(Field(vp,"m_ArraySize"),2);
            var camera=Items(Items(record,"m_ConstantBuffers")[1],"m_VectorParams").Single().Clone();SetNumber(Field(camera,"m_NameIndex"),index("unity_StereoWorldSpaceCameraPos"));
            SetNumber(Field(camera,"m_Index"),1024);SetNumber(Field(camera,"m_ArraySize"),2);ReplaceArray(Array(Field(frame,"m_VectorParams")),new List<AssetTypeValueField>{camera});
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("CapturedReflectionOriginalDraw","FORWARDBASE",
                "UNFULFILLED exact original2019.3.2f1 source draw/material/pass/selector/dependency and fallback scheduling. Retain24 original programs and all source records, properties/defaults/ranges/flags, resources/samplers, pass/capture state and signed/ordered root PPtrs. Preserve the true stored instancing capability; these static programs establish no original object-instancing input or expansion. Added24 variants are SPI only, selected on consumer-owned material copies with original MONO variants retained. The generic MonoToSpi descriptor is unavailable; no runtime admission or native producer is supplied.",0,1);
            yield return new ShaderRuntimeRequirement("CapturedReflectionPairedEyeDraw","UnityStereoViewBuffer",
                "UNFULFILLED source-equivalent viewer VP[2]512 and camera.xyz[2]1024 at VS cb3 in1056 bytes, with64-byte VP/16-byte camera stride. Preserve original Frame368 VP272 and full Camera144, object/inverse Draw176, POSITION.w, normal/UV, every varying and complete original native group words including unread fields/padding. Only original viewer VP and one original camera-minus-world operand gain same-eye addressing. Preserve instance parity, same-eye matrix/camera/varying/fragment/rasterizer-layer delivery and OPTIONS3; no reconstruction, defaults, draw service or admission is supplied.",0,1);
            yield return new ShaderRuntimeRequirement("NamedGrabPass","_SceneColor",
                "UNFULFILLED unchanged original named capture side effect and complete pass state at source pass0. Preserve original capture occurrence, ordering, reuse, timing, ownership and lifetime even though these compiled programs never sample it. No synthetic capture, framebuffer replacement, per-eye screen sampling or producer is supplied.",0,0);
            foreach(var groups in new[]{Groups(true,false),Groups(false,false),Groups(false,true)})foreach(var g in groups)
            {
                bool material=g.Name=="$Globals";var members=g.Fields.Select(f=>new RuntimeNativeBufferMember(new RuntimeBufferParameter(f.Name,f.Offset,f.Width,
                    matrixRows:f.Matrix?4:0),material,material?null:"UNFULFILLED complete exact original native group values, renderer/material overrides, selection, all bits and draw/update lifetime"));
                yield return new ShaderRuntimeRequirement("CapturedReflectionOriginalBuffer",g.Name,
                    "UNFULFILLED exact complete original native/material group, declaration, slot, numeric words and precedence, including unread fields/padding. Preserve original reflection box projection, probe blending/HDR, SH and conditional LPPV atlas/control/matrix arithmetic. No replacement group, APV, selected nearest probe, default or native producer is supplied.",0,1,
                    nativeBuffer:new RuntimeNativeBufferPlan(g.Name,g.Bytes,members.ToArray()));
            }
            foreach(string semantic in new[]{"unity_SpecCube0","unity_SpecCube1","unity_ProbeVolumeSH"})
                yield return new ShaderRuntimeRequirement("CapturedReflectionOriginalTexture",semantic,
                    "UNFULFILLED original native per-object reflection/LPPV resource selection, content, view, sampler, HDR/atlas packing and lifecycle. Preserve cube/3D dimensions and ordinary sample/LOD words; no stereo-array retarget, replacement sky/probe/APV, service or admission is supplied.",0,1,
                    nativeTexture:semantic=="unity_ProbeVolumeSH"?LegacyProbeVolumeProfiles.Texture(semantic,3):LegacyNativePerDrawProfiles.Texture(semantic,4));
        }
        internal static RuntimeBufferPlan StereoBuffer()
            =>new RuntimeBufferPlan("UnityPerFrame","UnityStereoViewBuffer",1056,new[]{new RuntimeBufferParameter("unity_StereoMatrixVP",512,4,4,2),
                new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos",1024,3,arrayCount:2)});

        private static readonly string[] PropertyNames={"_Color","_LightColor","_LightDir","_AmbientLight","_Glow","_DistortionMap","_DistortionIntensity","_AlbedoColor","_MainTex","_Cutoff","_Glossiness","_GlossMapScale","_SmoothnessTextureChannel","_Metallic","_MetallicGlossMap","_SpecularHighlights","_GlossyReflections","_CustomColors","_CustomColorsAlbedo","_CustomColorsEmissive","_BumpScale","_BumpMap","_Parallax","_ParallaxMap","_OcclusionStrength","_OcclusionMap","_EmissionColor","_EmissionMap","_DetailMask","_DetailAlbedoMap","_DetailNormalMapScale","_DetailNormalMap","_UVSec","_Culling","_Mode","_SrcBlend","_DstBlend","_ZWrite","_ColorMask"};
        private static readonly int[] PropertyTypes={0,0,1,0,3,4,2,0,4,3,3,3,2,3,4,2,2,2,2,2,2,4,3,4,3,4,0,4,4,4,2,4,2,2,2,2,2,2,2},PropertyFlags={16,0,0,0,0,0,0,0,0,0,0,0,0,32,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,1,1,1,1,1};
        private static readonly string[][] PropertyAttributes={new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{"Enum(Metallic Alpha,0,Albedo Alpha,1)"},new string[]{},new string[]{},new string[]{"ToggleOff"},new string[]{"ToggleOff"},new string[]{"MaterialToggle"},new string[]{"MaterialToggle"},new string[]{"MaterialToggle"},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{"Enum(UV0,0,UV1,1)"},new string[]{"Enum(Off,0,Front,1,Back,2)"},new string[]{},new string[]{},new string[]{},new string[]{},new string[]{}};

        private static GroupSpec[] Groups(bool vertex,bool probe)
        {
            if(vertex)return new[]{
                new GroupSpec("$Globals",272,new[]{new FieldSpec("_MainTex_ST",112,4),new FieldSpec("_DetailAlbedoMap_ST",128,4),new FieldSpec("_UVSec",172,1),new FieldSpec("_DistortionMap_ST",240,4)},new[]{0,0,0,0,0,0,0,15,15,0,8,0,0,0,0,15,0}),
                new GroupSpec("UnityPerCamera",144,new[]{new FieldSpec("_WorldSpaceCameraPos",64,3)},new[]{0,0,0,0,7,0,0,0,0}),
                new GroupSpec("UnityPerDraw",176,new[]{new FieldSpec("unity_ObjectToWorld",0,4,true),new FieldSpec("unity_WorldToObject",64,4,true)},new[]{15,15,15,15,7,7,7,0,0,0,0}),
                new GroupSpec("UnityPerFrame",368,new[]{new FieldSpec("unity_MatrixVP",272,4,true)},new[]{0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,15,15,15,15,0,0}),
            };
            if(!probe)return new[]{
                new GroupSpec("$Globals",272,new[]{new FieldSpec("_AlbedoColor",80,4),new FieldSpec("_Metallic",152,1),new FieldSpec("_Glossiness",156,1),new FieldSpec("_OcclusionStrength",164,1),new FieldSpec("_LightColor",192,3),new FieldSpec("_LightDir",208,3)},new[]{0,0,0,0,0,7,0,0,0,12,2,0,7,7,0,0,0}),
                new GroupSpec("UnityReflectionProbes",128,new[]{new FieldSpec("unity_SpecCube0_BoxMax",0,4),new FieldSpec("unity_SpecCube0_BoxMin",16,4),new FieldSpec("unity_SpecCube0_ProbePosition",32,4),new FieldSpec("unity_SpecCube0_HDR",48,4),new FieldSpec("unity_SpecCube1_BoxMax",64,4),new FieldSpec("unity_SpecCube1_BoxMin",80,4),new FieldSpec("unity_SpecCube1_ProbePosition",96,4),new FieldSpec("unity_SpecCube1_HDR",112,4)},new[]{7,15,15,9,7,7,15,9}),
            };
            return new[]{
                new GroupSpec("$Globals",272,new[]{new FieldSpec("_AlbedoColor",80,4),new FieldSpec("_Metallic",152,1),new FieldSpec("_Glossiness",156,1),new FieldSpec("_OcclusionStrength",164,1),new FieldSpec("_LightColor",192,3),new FieldSpec("_LightDir",208,3),new FieldSpec("_AmbientLight",224,3)},new[]{0,0,0,0,0,7,0,0,0,12,2,0,7,7,7,0,0}),
                new GroupSpec("UnityLighting",768,new[]{new FieldSpec("unity_SHAr",624,4),new FieldSpec("unity_SHAg",640,4),new FieldSpec("unity_SHAb",656,4)},new[]{0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,15,15,15,0,0,0,0,0,0}),
                new GroupSpec("UnityReflectionProbes",128,new[]{new FieldSpec("unity_SpecCube0_BoxMax",0,4),new FieldSpec("unity_SpecCube0_BoxMin",16,4),new FieldSpec("unity_SpecCube0_ProbePosition",32,4),new FieldSpec("unity_SpecCube0_HDR",48,4),new FieldSpec("unity_SpecCube1_BoxMax",64,4),new FieldSpec("unity_SpecCube1_BoxMin",80,4),new FieldSpec("unity_SpecCube1_ProbePosition",96,4),new FieldSpec("unity_SpecCube1_HDR",112,4)},new[]{7,15,15,9,7,7,15,9}),
                new GroupSpec("UnityProbeVolume",112,new[]{new FieldSpec("unity_ProbeVolumeParams",0,4),new FieldSpec("unity_ProbeVolumeSizeInv",80,3),new FieldSpec("unity_ProbeVolumeMin",96,3),new FieldSpec("unity_ProbeVolumeWorldToObject",16,4,true)},new[]{7,7,7,7,7,7,7}),
            };
        }
    }
}
