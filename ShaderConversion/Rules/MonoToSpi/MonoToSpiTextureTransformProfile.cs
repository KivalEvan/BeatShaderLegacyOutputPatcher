using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiTextureTransformProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            return vertices.Count == 1 && Items(Field(pass, "progFragment"), "m_SubPrograms").Count == 1
                && Items(vertices[0], "m_ConstantBuffers").Any(buffer => name(Number(buffer, "m_NameIndex")) == "$Globals"
                    && Number(buffer, "m_Size") == 48 && Items(buffer, "m_VectorParams").Count == 1
                    && name(Number(Items(buffer, "m_VectorParams")[0], "m_NameIndex")) == "_MainTex_ST");
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 1 && fragments.Length == 1
                && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original texture-transform owner");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.Count == 3 && tags.Any(t => Text(t, "first") == "PreviewType" && Text(t, "second") == "Plane")
                && tags.Any(t => Text(t, "first") == "QUEUE" && Text(t, "second") == "Transparent")
                && tags.Any(t => Text(t, "first") == "RenderType" && Text(t, "second") == "Transparent")
                && !Field(Field(pass, "m_State"), "lighting").AsBool,
                "Texture-transform requires its original transparent pass");
            Require(properties.Count == 1 && properties.TryGetValue("_MainTex", out var texture)
                && Number(texture, "m_Type") == 4 && Number(texture, "m_Flags") == 0
                && Number(Field(texture, "m_DefTexture"), "m_TexDim") == 2,
                "Texture-transform requires its original authored Texture2D");
            foreach (var record in vertices.Concat(fragments))
                Require(Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0
                    && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                    && Number(record, "m_GpuProgramType") == (record == vertices[0] ? 15 : 17),
                    "Unqualified texture-transform selector/model/tier/requirements");
            VertexPlan(vertices[0], name);
            RequireFragment(fragments[0], name, "_MainTex");
        }

        internal static void RequireFragment(AssetTypeValueField fragment, Func<long, string> name, string texture)
        {
            NoLoose(fragment);
            Require(Items(fragment, "m_ConstantBuffers").Count == 0 && Items(fragment, "m_ConstantBufferBindings").Count == 0,
                "Texture-transform fragment cannot declare native values");
            var textures = Items(fragment, "m_TextureParams");
            Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == texture
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Unqualified texture-transform fragment resource");
            RequireChannels(fragment, false);
        }

        internal static MonoToSpiTextureTransformPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            RequireChannels(record, true);
            return VertexBufferPlan(record, name, "_MainTex_ST");
        }

        internal static MonoToSpiTextureTransformPlan VertexBufferPlan(AssetTypeValueField record, Func<long, string> name, string transform)
        {
            NoLoose(record); Require(Items(record, "m_TextureParams").Count == 0, "Texture-transform vertex cannot sample resources");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            var semantics = new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" }; int[] sizes = { 48, 176, 368 };
            Require(groups.Count == 3 && bindings.Count == 3
                && groups.Select(group => name(Number(group, "m_NameIndex"))).SequenceEqual(semantics)
                && bindings.Select(binding => Number(binding, "m_NameIndex")).Distinct().Count() == 3,
                "Unqualified texture-transform group/binding order");
            var buffers = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; var bound = bindings.Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                bool matrix = slot != 0; string semantic = slot == 0 ? transform : slot == 1 ? "unity_ObjectToWorld" : "unity_MatrixVP";
                int offset = slot == 0 ? 32 : slot == 1 ? 0 : 272;
                var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot && Number(group, "m_Size") == sizes[slot]
                    && Items(group, "m_StructParams").Count == 0 && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0
                    && fields.Count == 1, "Unqualified texture-transform source group");
                var field = fields[0];
                Require(name(Number(field, "m_NameIndex")) == semantic && Number(field, "m_Index") == offset
                    && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0
                    && Number(field, matrix ? "m_RowCount" : "m_Dim") == 4,
                    "Unqualified texture-transform Float32 field");
                var masks = new int[sizes[slot] / 16];
                for (int row = 0; row < (matrix ? 4 : 1); row++) masks[offset / 16 + row] = 15;
                buffers.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            return new MonoToSpiTextureTransformPlan(buffers);
        }

        private static void NoLoose(AssetTypeValueField record)
        {
            foreach (string key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, key).Count == 0, "Unsupported texture-transform loose/structured binding");
        }

        private static void RequireChannels(AssetTypeValueField record, bool vertex)
        {
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((pair, index) => Number(pair, "source") == new[] { 0, 4, 3 }[index]
                    && Number(pair, "target") == new[] { 0, 5, 3 }[index]).All(match => match),
                "Unqualified texture-transform mesh channels");
        }
    }
}
