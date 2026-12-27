using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Prepare executable evidence only. The native consumer separately proves ownership of the live Sprite.
    internal static class MonoToSpiNativeTextureSpriteProfile
    {
        internal static bool Matches(AssetTypeValueField form, AssetTypeValueField subshader, AssetTypeValueField pass,
            MonoToSpiPassState state, IReadOnlyDictionary<string, AssetTypeValueField> properties, AssetTypeValueField vertex,
            AssetTypeValueField pixel, Func<long, string> name, byte[] vertexCode, byte[] pixelCode)
        {
            if (properties.Count != 1 || !properties.TryGetValue("_MainTex", out var texture)
                || Number(texture, "m_Type") != 4 || Number(texture, "m_Flags") != 0
                || Number(Field(texture, "m_DefTexture"), "m_TexDim") != 2 || Items(texture, "m_Attributes").Count != 0
                || Text(form, "m_FallbackName") != "" || Field(pass, "m_HasInstancingVariant").AsBool
                || Number(pass, "m_ProgramMask") != 6 || state.LightMode.Length != 0 || state.Lighting
                || state.SeparateBlend || state.FogMode != -1 || !TransparentTags(Field(subshader, "m_Tags"))
                || !TransparentTags(Field(Field(pass, "m_State"), "m_Tags")) || !FixedRasterState(state)) return false;
            var vertexTextures = Items(vertex, "m_TextureParams"); var fragmentTextures = Items(pixel, "m_TextureParams");
            var channels = Items(Field(vertex, "m_Channels"), "m_Channels");
            if (vertexTextures.Count != 0 || fragmentTextures.Count != 1 || Items(pixel, "m_ConstantBuffers").Count != 0
                || channels.Count != 2 || !channels.Any(el => Number(el, "source") == 0 && Number(el, "target") == 0)
                || !channels.Any(el => Number(el, "source") == 4 && Number(el, "target") == 5)) return false;
            var fragment = fragmentTextures[0]; var register = Number(fragment, "m_Index"); var sampler = Number(fragment, "m_SamplerIndex");
            if (Number(fragment, "m_Dim") != 2 || Field(fragment, "m_MultiSampled").AsBool
                || name(Number(fragment, "m_NameIndex")) != "_MainTex" || register < 0 || register >= 128 || sampler < 0 || sampler >= 16)
                return false;
            var groups = Items(vertex, "m_ConstantBuffers");
            if (groups.Count != 2 || !TryMatrix(vertex, groups, name, "UnityPerDraw", "unity_ObjectToWorld", 0, 176, out uint objectSlot)
                || !TryMatrix(vertex, groups, name, "UnityPerFrame", "unity_MatrixVP", 272, 368, out uint vpSlot)) return false;
            return SpriteSampleProgramContract.TryMatch(vertexCode, pixelCode, objectSlot, 0, vpSlot, 17, (uint)register, (uint)sampler, out _);
        }

        private static bool TransparentTags(AssetTypeValueField tags)
        {
            var entries = Items(tags, "tags");
            return entries.Count(tag => Text(tag, "first").Equals("QUEUE", StringComparison.OrdinalIgnoreCase)
                && Text(tag, "second") == "Transparent") == 1
                && entries.Count(tag => Text(tag, "first") == "RenderType" && Text(tag, "second") == "Transparent") == 1
                && entries.All(tag => new[] { "QUEUE", "RenderType", "IGNOREPROJECTOR", "PreviewType" }.Contains(Text(tag, "first")));
        }

        private static bool FixedRasterState(MonoToSpiPassState state)
        {
            if (state.Values.Count != 78 || state.Values.Any(entry => entry.Property != "<noninit>")) return false;
            var values = state.Values.ToDictionary(entry => entry.Field, entry => entry.Value, StringComparer.Ordinal);
            bool Is(string key, int expected) => values.TryGetValue(key, out var value) && value == expected;
            for (int i = 0; i < 8; i++)
            {
                string key = "rtBlend" + i + ".";
                if (!Is(key + "srcBlend", i == 0 ? 5 : 1) || !Is(key + "destBlend", i == 0 ? 10 : 0)
                    || !Is(key + "srcBlendAlpha", i == 0 ? 5 : 1) || !Is(key + "destBlendAlpha", i == 0 ? 10 : 0)
                    || !Is(key + "blendOp", 0) || !Is(key + "blendOpAlpha", 0) || !Is(key + "colMask", i == 0 ? 14 : 15)) return false;
            }
            foreach (var face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                if (!Is(face + ".pass", 0) || !Is(face + ".fail", 0) || !Is(face + ".zFail", 0) || !Is(face + ".comp", 8)) return false;
            return Is("zClip", 1) && Is("zTest", 4) && Is("zWrite", 0) && Is("culling", 0)
                && Is("offsetFactor", 0) && Is("offsetUnits", 0) && Is("alphaToMask", 0)
                && Is("stencilReadMask", 255) && Is("stencilWriteMask", 255) && Is("stencilRef", 0);
        }

        private static bool TryMatrix(AssetTypeValueField record, List<AssetTypeValueField> groups, Func<long,string> name,
            string groupName, string matrixName, int offset, int size, out uint slot)
        {
            slot = 0;
            var group = groups.SingleOrDefault(value => name(Number(value, "m_NameIndex")) == groupName);
            if (group == null || Number(group, "m_Size") != size || Items(group, "m_VectorParams").Count != 0
                || Items(group, "m_StructParams").Count != 0) return false;
            var fields = Items(group, "m_MatrixParams");
            if (fields.Count != 1 || name(Number(fields[0], "m_NameIndex")) != matrixName || Number(fields[0], "m_Index") != offset
                || Number(fields[0], "m_ArraySize") != 0 || Number(fields[0], "m_Type") != 0 || Number(fields[0], "m_RowCount") != 4) return false;
            var matches = Items(record,"m_ConstantBufferBindings").Where(value => Number(value,"m_NameIndex") == Number(group,"m_NameIndex")).ToArray();
            if (matches.Length != 1 || Number(matches[0],"m_Index") < 0 || Number(matches[0],"m_Index") >= 15) return false;
            slot = (uint)Number(matches[0],"m_Index"); return true;
        }
    }
}
