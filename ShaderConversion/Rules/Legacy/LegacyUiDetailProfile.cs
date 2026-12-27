using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original 2018.1.6f1 UI Detail: qualify layouts and compiled interfaces, not
    // Shader labels or program hashes. Native property resolution is preserved.
    internal sealed class LegacyUiDetailProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO", Clip = "UNITY_UI_CLIP_RECT", Alpha = "UNITY_UI_ALPHACLIP";

        internal static bool IsPresent(AssetTypeValueField pass, string version, Func<long, string> name)
            => version == "2018.1.6f1" && new[] { "progVertex", "progFragment" }
                .SelectMany(s => Items(Field(pass, s), "m_SubPrograms")).SelectMany(r => Items(r, "m_ConstantBuffers"))
                .SelectMany(b => Items(b, "m_VectorParams")).Any(v => name(Number(v, "m_NameIndex")) == "_DetailTex_TexelSize");

        internal static void RequireCohort(AssetTypeValueField pass, Func<long, string> name)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && !Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)),
                "Unqualified original UI Detail pass");
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Field(pass, stage), "m_SubPrograms");
                var selectors = new HashSet<int>();
                foreach (var record in records)
                {
                    int selector = 0;
                    foreach (var key in Items(record, "m_KeywordIndices").Select(k => name(Number(k))))
                    {
                        Require(key == Stereo || key == Clip || key == Alpha, "Unqualified original UI Detail selector");
                        selector |= key == Stereo ? 1 : key == Alpha ? 2 : 4;
                    }
                    Require(selectors.Add(selector), "Duplicate original UI Detail selector");
                }
                Require(records.Count == 8 && selectors.SetEquals(Enumerable.Range(0, 8)), "Incomplete original UI Detail MONO/SPS clipping cohort");
            }
            Require(new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0), "Unqualified original UI Detail stage");
        }

        internal static LegacyUiDetailProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (!IsPresent(pass, version, name)) return null;
            bool vertex = stage == 1;
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            Require((stage == 0 || vertex) && keys.All(k => k == Stereo || k == Clip || k == Alpha) && keys.Contains(Stereo) == stereo
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == 33, "Unqualified original UI Detail model/tier/selectors");
            foreach (var semantic in new[] { "_DetailTex_TexelSize", "_TextureSampleAdd", "_ClipRect", "_MainTex_ST", "_DetailTex_ST" })
                Require(!properties.ContainsKey(semantic), "Original UI Detail native/texture-transform ownership mismatch: " + semantic);
            foreach (var semantic in new[] { "_MainTex", "_DetailTex" })
                Require(properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == 4
                    && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2
                    && Number(property, "m_Flags") == (semantic == "_MainTex" ? 2 : 0), "Unqualified original UI Detail texture ownership: " + semantic);
            Require(properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0
                && properties.TryGetValue("_Strength", out var strength) && Number(strength, "m_Type") == 3,
                "Original UI Detail requires authored color and strength");
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 57 : 0) && inputs.Count == (vertex ? 4 : 0)
                && inputs.Select((c, i) => Number(c, "source") == new[] { 0, 4, 5, 3 }[i] && Number(c, "target") == new[] { 0, 5, 6, 3 }[i]).All(x => x),
                "Original UI Detail requires original position, UV0, UV1 and vertex color streams");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 2) && Items(record, "m_Samplers").Count == 0, "Unqualified original UI Detail resources");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == (i == 0 ? "_MainTex" : "_DetailTex") && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_SamplerIndex") == i && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool,
                    "Unqualified original UI Detail texture/sampler binding");
            var groups = Items(record, "m_ConstantBuffers");
            var expected = vertex ? stereo ? new[] { "$Globals", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected), "Unqualified original UI Detail buffer set/order");
            var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(bindings.Count == groups.Count, "Invalid original UI Detail buffer binding count");
            var result = new LegacyUiDetailProfile();
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; string semantic = expected[i];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1, "Invalid original UI Detail buffer binding");
                Require(Number(bound[0], "m_Index") == i && Items(group, "m_StructParams").Count == 0, "Unqualified original UI Detail buffer register/structure");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                int size = semantic == "$Globals" ? 176 : semantic == "UnityPerDraw" ? 160 : semantic == "UnityPerFrame" ? 368 : semantic == "UnityStereoGlobals" ? 1088 : 16;
                Require(Number(group, "m_Size") == size, "Unqualified original UI Detail buffer size");
                var masks = new int[size / 16]; result.Masks.Add(semantic, masks);
                if (semantic == "$Globals")
                {
                    var fields = vertex ? new[] { "_MainTex_ST", "_DetailTex_ST", "_DetailTex_TexelSize", "_Color" }
                        : keys.Contains(Clip) ? new[] { "_Color", "_Strength", "_TextureSampleAdd", "_ClipRect" } : new[] { "_Color", "_Strength", "_TextureSampleAdd" };
                    var offsets = vertex ? new[] { 32, 48, 64, 80 } : new[] { 80, 96, 112, 144 };
                    Require(matrices.Count == 0 && vectors.Count == fields.Length, "Unqualified original UI Detail native group");
                    var members = new List<RuntimeNativeBufferMember>();
                    for (int f = 0; f < fields.Length; f++)
                    {
                        string field = fields[f]; int width = field == "_Strength" ? 1 : 4;
                        FieldLayout(vectors[f], name, field, offsets[f], 0, width, 0, false);
                        masks[offsets[f] / 16] = field == "_DetailTex_TexelSize" ? 3 : (1 << width) - 1;
                        string value = NativeValue(field);
                        members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter(field, offsets[f], width), value == null, value));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(semantic, size, members.AsReadOnly());
                }
                else if (semantic == "UnityStereoEyeIndex")
                {
                    Require(vectors.Count == 1 && matrices.Count == 0, "Unqualified original UI Detail eye group");
                    FieldLayout(vectors[0], name, "unity_StereoEyeIndex", 0, 1, 1, 0, false); masks[0] = 1;
                }
                else
                {
                    Require(vectors.Count == 0 && matrices.Count == 1, "Unqualified original UI Detail matrix group");
                    int offset = semantic == "UnityPerDraw" ? 0 : stereo ? 384 : 272;
                    FieldLayout(matrices[0], name, semantic == "UnityPerDraw" ? "unity_ObjectToWorld" : stereo ? "unity_StereoMatrixVP" : "unity_MatrixVP", offset, 0, 4, semantic == "UnityStereoGlobals" ? 2 : 0, true);
                    for (int row = 0; row < (semantic == "UnityStereoGlobals" ? 8 : 4); row++) masks[offset / 16 + row] = 15;
                }
            }
            return result;
        }

        private static void FieldLayout(AssetTypeValueField field, Func<long, string> name, string semantic, int offset, int type, int width, int count, bool matrix)
            => Require(name(Number(field, "m_NameIndex")) == semantic && Number(field, "m_Index") == offset && Number(field, "m_Type") == type
                && Number(field, "m_ArraySize") == count && Number(field, matrix ? "m_RowCount" : "m_Dim") == width, "Unqualified original UI Detail field: " + semantic);

        private static string NativeValue(string field)
        {
            if (field == "_DetailTex_TexelSize") return "Original draw's Float32 four-vector for the effective _DetailTex Texture2D binding, not a names-only texture match. Original UV1.xy is multiplied by its xy before _DetailTex_ST. Preserve exact signed values, texture identity, renderer/material precedence, render transform/orientation and draw lifetime; preserve unread zw too. The exact source proves this use, not a native producer, reciprocal-size formula or sign convention. Never compute guessed reciprocals, clamp dimensions, flip signs or use another resource's size. Native delivery remains unfulfilled.";
            if (field == "_TextureSampleAdd") return "Original UI draw's complete Float32 sample-add vector, added componentwise to the effective _MainTex sample before tint/detail/clipping. Preserve all RGB and alpha bits and their original renderer/material/texture-format ownership and lifetime. No original producer or values are proved; zero is not an established default. Do not invent font/atlas values, reconstruct fonts or replace the original main texture. Native delivery remains unfulfilled.";
            if (field == "_ClipRect") return "Original UI draw's Float32 xmin,ymin,xmax,ymax rectangle in the original input-position coordinate space carried by TEXCOORD2, not reconstructed world/screen coordinates. Inclusive component comparisons modulate alpha only in UNITY_UI_CLIP_RECT variants. Preserve exact values, assignment, timing and all bits. No clipping producer, viewport-derived rectangle or default is supplied.";
            return null;
        }

        internal static ShaderRuntimeRequirement DrawRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyUiDetailDraw", "Original2018_1UiDetail",
                "UNFULFILLED original Unity2018.1.6f1 UI draw, native values and renderer/resource ownership. Preserve original position, vertex color, UV0 and UV1 streams, all material defaults/flags/overrides, actual _MainTex per-renderer and _DetailTex texture/sampler identities, transforms and orientation. Keep original stencil, GUI z-test (unity_GUIZTestMode), blend/color mask, clipping, draw order, batching, target and lifetimes; do not manufacture mesh streams or rebuild Canvas/font content. Select all original clipping/alpha-clipping MONO/SPS pairs without discarding branches. Preserve compiled double color tint, detail RGB blend and final alpha discard. Retain every byte of native globals including unread lanes and padding; native sample-add, texel-size and clip-rectangle producers remain unproved. Original camera/object matrices and source-eye/target correspondence also remain required. No buffer replacement, native producer, generic-provider approval or runtime admission is supplied.", subshader, pass);

        // Core has already validated the container, signatures, declarations and
        // actual instruction reads. These fixed source interfaces link all eight
        // selector-matched pairs; raw output UsedMask bits denote unwritten lanes.
        internal static void ValidateProgram(AssetTypeValueField record, int stage, Func<long, string> name, byte[] dxbc, StageConversionReport report)
        {
            bool vertex = stage == 1, clip = Items(record, "m_KeywordIndices").Any(k => name(Number(k)) == Clip);
            bool alpha = Items(record, "m_KeywordIndices").Any(k => name(Number(k)) == Alpha);
            var expectedInputs = vertex ? new[] { "POSITION:0:0:0:15:15", "TEXCOORD:0:0:1:3:3", "TEXCOORD:1:0:2:3:3", "COLOR:0:0:3:15:15" }
                : new[] { "SV_POSITION:0:1:0:15:0", "TEXCOORD:0:0:1:3:3", "TEXCOORD:1:0:1:12:12", "TEXCOORD:2:0:2:15:" + (clip ? "3" : "0"), "COLOR:0:0:3:15:15" };
            Require(report.OriginalInputs.All(i => i.ComponentType == 3)
                && report.OriginalInputs.Select(i => i.Semantic.ToUpperInvariant() + ":" + i.SemanticIndex + ":" + i.SystemValue + ":" + i.Register + ":" + i.SignatureMask + ":" + i.ConsumedMask).SequenceEqual(expectedInputs)
                && report.UsesFragmentDiscard == (!vertex && alpha) && !report.WritesFragmentDepth,
                "Unqualified original UI Detail compiled input/discard interface");
            var expectedOutputs = vertex ? new[] { "SV_POSITION:0:1:3:0:15", "TEXCOORD:0:0:3:1:3", "TEXCOORD:1:0:3:1:12", "TEXCOORD:2:0:3:2:15", "COLOR:0:0:3:3:15" }
                : new[] { "SV_TARGET:0:0:3:0:15" };
            var outputs = new List<string>();
            for (int chunk = 0; chunk < BitConverter.ToUInt32(dxbc, 28); chunk++)
            {
                int start = checked((int)BitConverter.ToUInt32(dxbc, 32 + chunk * 4));
                if (Encoding.ASCII.GetString(dxbc, start, 4) != "OSGN") continue;
                int data = start + 8, count = checked((int)BitConverter.ToUInt32(dxbc, data));
                for (int i = 0; i < count; i++)
                {
                    int p = data + 8 + i * 24, text = data + checked((int)BitConverter.ToUInt32(dxbc, p));
                    int end = text; while (dxbc[end] != 0) end++;
                    Require((dxbc[p + 21] & dxbc[p + 20]) == 0, "Original UI Detail output has unwritten components");
                    outputs.Add(Encoding.ASCII.GetString(dxbc, text, end - text).ToUpperInvariant() + ":" + BitConverter.ToUInt32(dxbc, p + 4) + ":" + BitConverter.ToUInt32(dxbc, p + 8)
                        + ":" + BitConverter.ToUInt32(dxbc, p + 12) + ":" + BitConverter.ToUInt32(dxbc, p + 16) + ":" + dxbc[p + 20]);
                }
            }
            Require(outputs.SequenceEqual(expectedOutputs), "Unqualified original UI Detail compiled output/link interface");
        }
    }
}
