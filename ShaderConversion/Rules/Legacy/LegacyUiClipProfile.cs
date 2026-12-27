using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // CanvasRenderer 2019.4 supplies clipping/softness values. Keep this measured
    // mixed native group and compiled mask arithmetic; no UI producer is added.
    internal sealed class LegacyUiClipProfile
    {
        private readonly Dictionary<string, RuntimeBufferParameter> fields;
        private LegacyUiClipProfile(Dictionary<string, RuntimeBufferParameter> fields) { this.fields = fields; }

        internal static bool IsPresent(AssetTypeValueField pass, string version, Func<long, string> name)
            => version == "2019.4.28f1" && Items(Field(pass, "progVertex"), "m_SubPrograms")
                .SelectMany(r => Items(r, "m_ConstantBuffers")).SelectMany(b => Items(b, "m_VectorParams"))
                .Any(p => name(Number(p, "m_NameIndex")) == "_UIMaskSoftnessX");

        internal static LegacyUiClipProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField originalPass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (!IsPresent(originalPass, version, name)) return null;
            Require(!cubemap && (stage == 0 || stage == 1) && Number(originalPass, "m_Type") == 0
                && Number(originalPass, "m_ProgramMask") == 6 && Text(originalPass, "m_UseName") == "" && Text(originalPass, "m_TextureName") == ""
                && !Field(originalPass, "m_HasInstancingVariant").AsBool && !Field(originalPass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original UI clipping stage/pass/capability");
            Require(new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(s => Items(Field(originalPass, s), "m_SubPrograms").Count == 0),
                "Unqualified original UI clipping stages");
            foreach (string s in new[] { "progVertex", "progFragment" })
            {
                var selectors = Items(Field(originalPass, s), "m_SubPrograms").Select(r => Selector(r, name)).ToArray();
                Require(selectors.Length == 8 && selectors.OrderBy(k => k).SequenceEqual(Enumerable.Range(0, 8)),
                    "Incomplete original UI clipping MONO/SPS selector cohort");
            }
            int selector = Selector(record, name);
            Require(((selector & 1) != 0) == stereo && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 1,
                "Unqualified original UI clipping model/tier/requirements");
            foreach (string semantic in new[] { "_ClipRect", "_TextureSampleAdd", "_UIMaskSoftnessX", "_UIMaskSoftnessY", "_MainTex_ST" })
                Require(!properties.ContainsKey(semantic), "Original UI clipping native ownership differs: " + semantic);
            Require(properties.TryGetValue("_MainTex", out var texture) && Number(texture, "m_Type") == 4
                && Number(texture, "m_Flags") == 2 && Number(Field(texture, "m_DefTexture"), "m_TexDim") == 2
                && properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0,
                "Original UI clipping material ownership differs");
            var groups = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(groups.Length <= 1, "Duplicate original UI clipping native group");
            var group = groups.SingleOrDefault();
            Require(group != null && Number(group, "m_Size") == 112 && Items(group, "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0, "Unqualified original UI clipping native group");
            var expected = stage == 1 ? new[] { "_Color", "_ClipRect", "_MainTex_ST", "_UIMaskSoftnessX", "_UIMaskSoftnessY" }
                : (selector & 4) != 0 ? new[] { "_TextureSampleAdd", "_ClipRect" } : new[] { "_TextureSampleAdd" };
            var offsets = stage == 1 ? new[] { 32, 64, 80, 96, 100 } : new[] { 48, 64 };
            var vectors = Items(group, "m_VectorParams");
            Require(vectors.Count == expected.Length, "Unqualified original UI clipping native field count");
            var fields = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
            for (int i = 0; i < expected.Length; i++)
            {
                var p = vectors[i]; int width = expected[i].StartsWith("_UIMaskSoftness", StringComparison.Ordinal) ? 1 : 4;
                Require(name(Number(p, "m_NameIndex")) == expected[i] && Number(p, "m_Index") == offsets[i]
                    && Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0 && Number(p, "m_Dim") == width,
                    "Unqualified original UI clipping native field layout");
                fields.Add(expected[i], new RuntimeBufferParameter(expected[i], offsets[i], width));
            }
            var bound = Items(record, "m_ConstantBufferBindings").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            RequireValid(bound.Length == 1 && Number(bound[0], "m_Index") == 0, "Invalid original UI clipping native binding");
            return new LegacyUiClipProfile(fields);
        }

        internal string Value(RuntimeBufferParameter field)
        {
            if (!fields.TryGetValue(field.Semantic, out var source) || field.Semantic == "_Color" || field.Semantic == "_MainTex_ST") return null;
            Require(field.ByteOffset == source.ByteOffset && field.ComponentCount == source.ComponentCount
                && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 0 && field.MatrixRows == 0,
                "Original UI clipping native field differs from its qualified descriptor");
            return "UNFULFILLED exact original Unity 2019.4.28f1 CanvasRenderer draw Float32 " + field.Semantic
                + " at $Globals byte " + source.ByteOffset + ". Retain every original word, native/material/renderer override precedence, clipping enable state, rectangular bounds, softness, texture sample encoding and timing. Preserve the original clipping coordinates and soft-mask arithmetic, screen/projection values, output alpha, alpha-clip discard and stencil/depth/blend state. Do not substitute a URP UI material, recompute these values, bind over the mixed native group, clamp inputs or infer defaults. No original UI producer or runtime admission is supplied.";
        }

        internal void ValidateProgram(byte[] originalDxbc, int stage)
        {
            var valid = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(valid.RejectionKind, "Original UI clipping source: " + string.Join("; ", valid.Diagnostics));
            var program = DxbcFormat.DecodeShader(DxbcProgramModel.ShaderSection(DxbcFormat.ParseContainer(originalDxbc)).Data);
            Require(program.Version == ((uint)stage << 16 | 0x40u), "Original UI clipping requires its measured SM4 stage");
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalUiClipDraw", "Original2019_4CanvasClip",
                "UNFULFILLED original CanvasRenderer clipping, softness, texture sample offset, material/renderer property resolution, camera/stereo projection, screen values, UI mesh streams and draw scheduling. Preserve all original program families, selectors, pass state, stencil operations, source/native fields and output arithmetic. No UI component/script conversion, clipping producer or runtime admission is supplied.", subshader, pass);

        private static int Selector(AssetTypeValueField record, Func<long, string> name)
        {
            var globals = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(globals.Length <= 1 && globals.All(k => k == "UNITY_SINGLE_PASS_STEREO")
                && local.Distinct(StringComparer.Ordinal).Count() == local.Length && local.All(k => k == "UNITY_UI_ALPHACLIP" || k == "UNITY_UI_CLIP_RECT"),
                "Unqualified original UI clipping selectors");
            return (globals.Length == 1 ? 1 : 0) | (local.Contains("UNITY_UI_ALPHACLIP") ? 2 : 0) | (local.Contains("UNITY_UI_CLIP_RECT") ? 4 : 0);
        }
    }
}
