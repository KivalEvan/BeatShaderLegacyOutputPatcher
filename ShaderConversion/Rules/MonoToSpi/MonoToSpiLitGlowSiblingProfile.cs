using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // These original material layouts share the proved camera/object vertex math,
    // while retaining their authored texture identity and optional shadow color.
    internal static class MonoToSpiLitGlowSiblingProfile
    {
        internal static bool IsCandidate(string version, AssetTypeValueField pass, Func<long, string> name)
        {
            if (!MonoToSpiLitGlowProfile.IsCandidate(pass, name)) return false;
            var fragment = Items(Field(pass, "progFragment"), "m_SubPrograms")[0];
            var groups = Items(fragment, "m_ConstantBuffers");
            if (groups.Count != 1 || name(Number(groups[0], "m_NameIndex")) != "$Globals") return false;
            long size = Number(groups[0], "m_Size");
            return version == "2019.3.15f1" && size == 96
                || version == "2019.3.2f1" && (size == 112
                    || size == 96 && Items(fragment, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "_Tex"));
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            IReadOnlyList<byte[]> originalPrograms)
        {
            Require(IsCandidate(version, pass, name) && vertices.Length == 1 && fragments.Length == 1
                && originalPrograms.Count == 2 && Number(vertices[0], "m_BlobIndex") == 0 && Number(fragments[0], "m_BlobIndex") == 1,
                "Unqualified original Lit Glow sibling owner/program slots");
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && Text(pass, "m_UseName") == "" && Text(pass, "m_Name") == "" && Text(pass, "m_TextureName") == ""
                && Items(Field(pass, "m_Tags"), "tags").Count == 0,
                "Lit Glow sibling requires its original static executable pass");
            RequireState(Field(pass, "m_State"));
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unexpected Lit Glow sibling executable stage");
            foreach (var record in vertices.Concat(fragments))
                Require(Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0
                    && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_GpuProgramType") == (record == vertices[0] ? 15 : 17)
                    && Number(record, "m_ShaderRequirements") == 33, "Unqualified Lit Glow sibling selectors/model/tier/requirements");
            var fragment = fragments[0]; var group = Items(fragment, "m_ConstantBuffers")[0];
            bool shadowColor = Number(group, "m_Size") == 112;
            var texture = Items(fragment, "m_TextureParams");
            Require(texture.Count == 1, "Lit Glow sibling requires one original material texture");
            string textureName = name(Number(texture[0], "m_NameIndex"));
            Require(version == "2019.3.15f1" ? !shadowColor && textureName == "_MainTex"
                : shadowColor ? textureName == "_MainTex" : textureName == "_Tex", "Unqualified Lit Glow sibling authored texture/version layout");
            var expected = new List<Tuple<string, int>> { Tuple.Create("_Color", 0) };
            if (shadowColor) expected.Add(Tuple.Create("_ShadowColor", 0));
            else if (textureName == "_MainTex") expected.Add(Tuple.Create("_CustomColors", 2));
            expected.Add(Tuple.Create(textureName, 4)); expected.Add(Tuple.Create("_Glow", 3));
            if (textureName == "_Tex" && properties.ContainsKey("_CustomColors")) expected.Add(Tuple.Create("_CustomColors", 2));
            expected.Add(Tuple.Create("_Ambient", 3)); expected.Add(Tuple.Create("_LightDir", 1));
            Require(properties.Count == expected.Count && properties.Keys.SequenceEqual(expected.Select(p => p.Item1)),
                "Lit Glow sibling requires its complete ordered authored material property cohort");
            foreach (var field in expected)
            {
                Require(Number(properties[field.Item1], "m_Type") == field.Item2 && Number(properties[field.Item1], "m_Flags") == 0,
                    "Unqualified Lit Glow sibling material property: " + field.Item1);
                var attributes = Items(properties[field.Item1], "m_Attributes");
                Require(field.Item1 == "_CustomColors" ? attributes.Count == 1 && attributes[0].AsString == "MaterialToggle"
                    : attributes.Count == 0, "Unqualified Lit Glow sibling authored material attributes");
            }
            Require(Number(Field(properties[textureName], "m_DefTexture"), "m_TexDim") == 2,
                "Lit Glow sibling authored texture requires Texture2D");
            var vertexPlan = MonoToSpiLitGlowProfile.VertexPlan(vertices[0], name);
            var pixelPlan = PixelPlan(fragment, name);
            var pixelSource = new ProgramRetargetingPlan(0, pixelPlan.Buffers, pixelPlan.Textures, pixelPlan.Samplers,
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var validation = D3D11MonoLitGlowSiblingContract.Validate(UnityProgram.Parse(originalPrograms[0]).Dxbc,
                UnityProgram.Parse(originalPrograms[1]).Dxbc, vertexPlan, pixelSource, shadowColor);
            RequireProgram(validation.RejectionKind, string.Join("; ", validation.Diagnostics));
        }

        internal static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unexpected Lit Glow sibling loose/resource binding");
            var channels = Field(record, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0,
                "Unqualified Lit Glow sibling fragment channels");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals"
                && bindings.Count == 1 && Number(bindings[0], "m_NameIndex") == Number(groups[0], "m_NameIndex")
                && Number(bindings[0], "m_Index") == 0, "Unqualified Lit Glow sibling fragment material group");
            var group = groups[0]; bool shadowColor = Number(group, "m_Size") == 112;
            Require(shadowColor || Number(group, "m_Size") == 96, "Unqualified Lit Glow sibling material group size");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == 1 && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Unqualified Lit Glow sibling original texture/sampler");
            string texture = name(Number(textures[0], "m_NameIndex"));
            Require(texture == "_MainTex" || !shadowColor && texture == "_Tex", "Unqualified Lit Glow sibling texture semantic");
            var expected = new List<Tuple<string, int, int>> { Tuple.Create("_Color", 32, 4), Tuple.Create("_Glow", 48, 1),
                Tuple.Create("_Ambient", 52, 1), Tuple.Create("_LightDir", 64, 4) };
            if (shadowColor) expected.Add(Tuple.Create("_ShadowColor", 80, 4));
            expected.Add(Tuple.Create(texture + "_ST", shadowColor ? 96 : 80, 4));
            var fields = Items(group, "m_VectorParams");
            Require(Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0 && fields.Count == expected.Count,
                "Unqualified Lit Glow sibling material fields");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], "m_Dim") == expected[i].Item3 && Number(fields[i], "m_Type") == 0
                    && Number(fields[i], "m_ArraySize") == 0, "Unqualified Lit Glow sibling original Float32 field");
            int[] masks = shadowColor ? new[] { 0, 0, 15, 3, 7, 15, 15 } : new[] { 0, 0, 15, 3, 7, 15 };
            return new ProgramRetargetingPlan(0, new[] { new ConstantBufferSlot(0, masks.Length, masks) },
                new[] { new TextureSlot(0, 3) }, new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);
        }

        private static void RequireState(AssetTypeValueField state)
        {
            var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Count == 1 && Text(tags[0], "first") == "RenderType" && Text(tags[0], "second") == "Opaque"
                && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Text(state, "m_Name") == ""
                && Number(state, "m_LOD") == 100, "Lit Glow sibling requires original opaque pass routing");
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i);
                foreach (var value in new[] { Tuple.Create("srcBlend", 1), Tuple.Create("destBlend", 0), Tuple.Create("srcBlendAlpha", 1),
                    Tuple.Create("destBlendAlpha", 0), Tuple.Create("blendOp", 0), Tuple.Create("blendOpAlpha", 0), Tuple.Create("colMask", 15) })
                    RequireStateValue(blend, value.Item1, value.Item2);
            }
            foreach (var value in new[] { Tuple.Create("zClip", 1), Tuple.Create("zTest", 4), Tuple.Create("zWrite", 1), Tuple.Create("culling", 2),
                Tuple.Create("offsetFactor", 0), Tuple.Create("offsetUnits", 0), Tuple.Create("alphaToMask", 0),
                Tuple.Create("stencilReadMask", 255), Tuple.Create("stencilWriteMask", 255), Tuple.Create("stencilRef", 0) })
                RequireStateValue(state, value.Item1, value.Item2);
            foreach (string field in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (var value in new[] { Tuple.Create("pass", 0), Tuple.Create("fail", 0), Tuple.Create("zFail", 0), Tuple.Create("comp", 8) })
                    RequireStateValue(Field(state, field), value.Item1, value.Item2);
        }

        private static void RequireStateValue(AssetTypeValueField parent, string field, int value)
        {
            var state = Field(parent, field);
            Require(Field(state, "val").AsFloat == value && Text(state, "name") == "<noninit>",
                "Unqualified Lit Glow sibling original pass state: " + field);
        }

        internal static ShaderRuntimeRequirement Requirement(string version, AssetTypeValueField fragment, Func<long, string> name) =>
            new ShaderRuntimeRequirement("MonoToSpiLitGlowSiblingBindings", "OriginalLitGlowSiblingDraw",
                "UNFULFILLED original " + version + " static Lit Glow sibling source draw and paired-eye delivery. Preserve all original cb0 UnityPerCamera/144 words including camera.xyz at64 and unread padding, cb1 UnityPerDraw/176 ObjectToWorld at0 and WorldToObject at64. Only original VS camera.xyz and VP reads move to cb2 native UnityStereoViewBuffer/1056: camera[2] at1024 with16-byte eye stride and VP[2] at512 with64-byte eye stride. The same eye must select both banks and render layer. Preserve original normalized normals, every world/camera output including unconsumed TEXCOORD2, every authored material property and native precedence, original PS $Globals/"
                + Number(Items(fragment, "m_ConstantBuffers")[0], "m_Size") + " and " + name(Number(Items(fragment, "m_TextureParams")[0], "m_NameIndex"))
                + " Texture2D t0/s0 including its stored transform, optional authored ShadowColor arithmetic, and every original opaque pass state. No reconstructed camera/matrix, texture relabeling, material replacement, native producer, paired-eye/layer service or runtime admission is supplied. Existing Lit Glow visual observations do not qualify this sibling's original input or delivery obligations.", 0, 0);
    }
}
