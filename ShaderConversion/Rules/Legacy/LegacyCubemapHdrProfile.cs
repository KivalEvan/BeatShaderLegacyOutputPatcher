using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Unity's cubemap decoder accompanies the effective _Tex resource. It is not
    // a loose game global, and the compiled declaration does not recover its bits.
    internal static class LegacyCubemapHdrProfile
    {
        internal const string Semantic = "_Tex_HDR";
        internal const string RequirementKind = "OriginalCubemapHdrDecode";

        internal static string Value(RuntimeBufferParameter field, int bytes, AssetTypeValueField record,
            int stage, bool stereo, bool cubemap, string version, AssetTypeValueField pass,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (field.Semantic != Semantic) return null;
            // Both layouts end with the same three fragment fields. The later
            // vertex program places rotation before that block instead of after it.
            int decode = bytes - 48;
            Require((version == "2018.1.6f1" && bytes == 80 || version == "2018.3.5f1" && bytes == 96)
                && stage == 0 && !cubemap && field.ByteOffset == decode && field.ComponentCount == 4 && field.MatrixRows == 0
                && field.ArrayCount == 0 && field.NumericType == UnityShaderNumericType.Float32,
                "Unqualified original cubemap HDR decode field layout");
            Require(properties.Count == 4 && !properties.ContainsKey(Semantic)
                && properties.TryGetValue("_Tex", out var texture) && Number(texture, "m_Type") == 4
                && Number(Field(texture, "m_DefTexture"), "m_TexDim") == 4
                && properties.TryGetValue("_Tint", out var tint) && Number(tint, "m_Type") == 0
                && properties.TryGetValue("_Exposure", out var exposure) && Number(exposure, "m_Type") == 3
                && properties.TryGetValue("_Rotation", out var rotation) && Number(rotation, "m_Type") == 3,
                "Original cubemap HDR decoding requires its exact authored Cube/tint/exposure/rotation properties");
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original cubemap HDR pass");
            Require(!Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Original cubemap HDR requires its untagged source pass");
            var keywords = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(keywords.SequenceEqual(stereo ? new[] { "UNITY_SINGLE_PASS_STEREO" } : System.Array.Empty<string>())
                && Number(record, "m_GpuProgramType") == 17 && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == (version == "2018.1.6f1" ? 1 : 33),
                "Unqualified original cubemap HDR selector/model/capabilities");
            var groups = Items(record, "m_ConstantBuffers");
            Require(groups.Count == 1 && name(Number(groups[0], "m_NameIndex")) == "$Globals"
                && Number(groups[0], "m_Size") == bytes && Items(groups[0], "m_MatrixParams").Count == 0
                && Items(groups[0], "m_StructParams").Count == 0,
                "Original cubemap HDR requires its complete native Globals group");
            var vectors = Items(groups[0], "m_VectorParams");
            var expected = new[] { (Name: Semantic, Offset: decode, Width: 4), (Name: "_Tint", Offset: decode + 16, Width: 4),
                (Name: "_Exposure", Offset: decode + 32, Width: 1) };
            Require(vectors.Count == expected.Length && expected.All(e => vectors.Count(v =>
                name(Number(v, "m_NameIndex")) == e.Name && Number(v, "m_Index") == e.Offset
                && Number(v, "m_Dim") == e.Width && Number(v, "m_Type") == 0 && Number(v, "m_ArraySize") == 0) == 1),
                "Original cubemap HDR native field packing differs");
            var bindings = Items(record, "m_ConstantBufferBindings");
            var textures = Items(record, "m_TextureParams");
            Require(bindings.Count == 1 && name(Number(bindings[0], "m_NameIndex")) == "$Globals"
                && Number(bindings[0], "m_Index") == 0 && textures.Count == 1
                && name(Number(textures[0], "m_NameIndex")) == "_Tex" && Number(textures[0], "m_Dim") == 4
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                && !Field(textures[0], "m_MultiSampled").AsBool && Items(record, "m_Samplers").Count == 0,
                "Original cubemap HDR requires its unchanged Cube t0/s0 association");
            return $"UNFULFILLED original Unity{version.Substring(0, 6)} cubemap _Tex_HDR Float32x4 at $Globals{bytes} byte{decode}, paired with the effective authored _Tex Cube t0/s0. "
                + "Preserve the complete mixed native group, all four decode words, original cubemap resource/view/sampler/mips and native material/renderer precedence. "
                + "Retain the original sampled RGBA and compiled HDR decode, tint, exposure and rotation arithmetic. "
                + "Do not infer coefficients from the stored texture format, read an unrelated loose global, fabricate defaults, perform CPU decoding or replace the native group. "
                + "The original native resource/decode producer, complete source bits and GPU delivery remain unfulfilled; metadata establishes layout/association, not runtime admission.";
        }

        internal static ShaderRuntimeRequirement Requirement(string value, int subshader, int pass)
            => new ShaderRuntimeRequirement(RequirementKind, Semantic, value, subshader, pass);
    }
}
