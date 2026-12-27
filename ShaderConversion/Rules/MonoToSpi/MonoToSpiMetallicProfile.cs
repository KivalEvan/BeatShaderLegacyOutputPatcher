using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // This owner shares the strictly proved camera/object vertex layout with Lit
    // Glow, but its fragment consumes the camera direction and has a distinct ABI.
    internal static class MonoToSpiMetallicProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            if (!MonoToSpiLitGlowProfile.IsCandidate(pass, name)) return false;
            var groups = Items(Items(Field(pass, "progFragment"), "m_SubPrograms")[0], "m_ConstantBuffers");
            return groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 48;
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require((version == "2019.3.2f1" || version == "2019.3.15f1") && vertices.Length == 1 && fragments.Length == 1
                && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original Metallic owner cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.Count == 1 && Text(tags[0], "first") == "RenderType" && Text(tags[0], "second") == "Opaque"
                && !Field(Field(pass, "m_State"), "lighting").AsBool,
                "Metallic requires its original opaque pass without LightMode");
            foreach (var r in vertices.Concat(fragments))
                Require(Items(r, "m_GlobalKeywordIndices").Count == 0 && Items(r, "m_LocalKeywordIndices").Count == 0
                    && Number(r, "m_ShaderHardwareTier") == 3 && Number(r, "m_GpuProgramType") == (r == vertices[0] ? 15 : 17)
                    && Number(r, "m_ShaderRequirements") == 33, "Unqualified Metallic selectors/model/tier/requirements");
            Require(properties.Count == 3, "Metallic requires its complete original material property cohort");
            foreach (var field in new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_MainTex", 4) })
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2 && Number(p, "m_Flags") == 0,
                    "Unqualified Metallic material property: " + field.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2, "Metallic material requires Texture2D");
            MonoToSpiLitGlowProfile.VertexPlan(vertices[0], name);
            var fragment = fragments[0]; var channels = Field(fragment, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0,
                "Unqualified Metallic fragment channel metadata");
            var groups = Items(fragment, "m_ConstantBuffers"); var bindings = Items(fragment, "m_ConstantBufferBindings");
            Require(groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 48
                && bindings.Count == 1 && Number(bindings[0], "m_NameIndex") == Number(groups[0], "m_NameIndex")
                && Number(bindings[0], "m_Index") == 0, "Unqualified Metallic fragment material group");
            var fields = Items(groups[0], "m_VectorParams");
            Require(fields.Count == 1 && Items(groups[0], "m_MatrixParams").Count == 0 && Items(groups[0], "m_StructParams").Count == 0
                && name(Number(fields[0], "m_NameIndex")) == "_Color" && Number(fields[0], "m_Index") == 32
                && Number(fields[0], "m_Dim") == 4 && Number(fields[0], "m_Type") == 0 && Number(fields[0], "m_ArraySize") == 0,
                "Unqualified Metallic Float32 material color");
            var textures = Items(fragment, "m_TextureParams");
            Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == "_MainTex"
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Unqualified Metallic original material texture/sampler");
        }

        internal static ShaderRuntimeRequirement Requirement(string version) => new ShaderRuntimeRequirement("MonoToSpiMetallicBindings", "UnityStereoViewBuffer",
            "UNFULFILLED original " + version + " Metallic native values, paired-eye selection and delivery. Preserve cb0 UnityPerCamera/144 including original camera xyz at byte 64, unread words and padding, and cb1 UnityPerDraw/176 with ObjectToWorld Float32x4x4 at byte 0 and WorldToObject at byte 64. Only original vertex camera.xyz reads move to cb2 UnityStereoViewBuffer/1056 StereoWorldSpaceCameraPos[2] at byte 1024 with 16-byte eye stride; original VP at byte 272 moves to StereoMatrixVP[2] at byte 512 with 64-byte eye stride in the same cb2. Camera and VP must match the same eye and layer. The original fragment consumes camera-direction TEXCOORD2 and NORMAL in its dot products and texture sampling: preserve every original world-position, camera-direction, normal DP3/RSQ and pixel calculation. PS $Globals/48 with Color Float32vec4 at byte 32, MainTex t0/s0, original material values, native ownership/lifetime and pass state stay unchanged. No inverse/transpose reconstruction, camera derivation, material substitution, value producer, native binding service or runtime admission is supplied. Prove this owner's paired instance parity and OPTIONS3 vertex layer delivery on the pinned target before drawing.", 0, 0);
    }
}
