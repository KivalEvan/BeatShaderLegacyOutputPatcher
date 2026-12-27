using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiParticleProfile
    {
        internal const string SoftKeyword = "SOFTPARTICLES_ON", Depth = "_CameraDepthTexture";
        internal static bool Soft(AssetTypeValueField record) => Items(record, "m_GlobalKeywordIndices").Count == 1;

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] pixels, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 2 && pixels.Length == 2
                && Number(pass, "m_ProgramMask") == 6 && !Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original MONO particle owner");
            foreach (var records in new[] { vertices, pixels })
                for (int i = 0; i < records.Length; i++)
                {
                    var record = records[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(i == 0 ? new string[0] : new[] { SoftKeyword })
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (records == vertices ? 15 : 17) && Number(record, "m_ShaderRequirements") == 1,
                        "Unqualified original MONO particle selectors/model/tier");
                }
            foreach (string native in new[] { "_ProjectionParams", "_ZBufferParams", Depth, "unity_ObjectToWorld", "unity_MatrixV", "unity_MatrixVP", "_MainTex_ST" })
                Require(!properties.ContainsKey(native), "Particle native/generated field cannot be material-owned: " + native);
            foreach (var field in new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_MainTex", 4), Tuple.Create("_InvFade", 3), Tuple.Create("_Bloom", 3) })
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2 && Number(p, "m_Flags") == 0,
                    "Unqualified particle material property: " + field.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2, "Particle material requires its original Texture2D");
            foreach (var record in vertices) Buffers(record, true, name);
            foreach (var record in pixels) Buffers(record, false, name);
        }

        private static IReadOnlyList<ConstantBufferSlot> Buffers(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            bool soft = Soft(record);
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported particle loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] names = vertex ? soft ? new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" }
                : new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" } : soft ? new[] { "$Globals", "UnityPerCamera" } : new[] { "$Globals" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(names), "Unqualified particle native/material groups");
            RequireValid(bindings.Count == groups.Count && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Invalid particle buffer binding count");
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; string semantic = names[slot];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1, "Missing particle group binding");
                Require(Number(bound[0], "m_Index") == slot && Items(group, "m_StructParams").Count == 0, "Unqualified particle group slot/structure");
                int size = semantic == "$Globals" ? 96 : semantic == "UnityPerCamera" ? 144 : semantic == "UnityPerDraw" ? 176 : 368;
                Require(Number(group, "m_Size") == size, "Unqualified particle group size");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                var fields = new List<Tuple<string, int, int>>(); bool matrix = semantic == "UnityPerDraw" || semantic == "UnityPerFrame";
                if (semantic == "$Globals")
                {
                    if (vertex) { fields.Add(Tuple.Create("_Color", 32, 4)); fields.Add(Tuple.Create("_MainTex_ST", 64, 4)); }
                    else { fields.Add(Tuple.Create("_Bloom", 48, 1)); if (soft) fields.Add(Tuple.Create("_InvFade", 80, 1)); }
                }
                else if (semantic == "UnityPerCamera") fields.Add(Tuple.Create(vertex ? "_ProjectionParams" : "_ZBufferParams", vertex ? 80 : 112, 4));
                else if (semantic == "UnityPerDraw") fields.Add(Tuple.Create("unity_ObjectToWorld", 0, 4));
                else { if (soft) fields.Add(Tuple.Create("unity_MatrixV", 144, 4)); fields.Add(Tuple.Create("unity_MatrixVP", 272, 4)); }
                var actual = matrix ? matrices : vectors;
                Require((matrix ? vectors.Count : matrices.Count) == 0 && actual.Count == fields.Count, "Unqualified particle field cohort");
                var masks = new int[size / 16];
                for (int i = 0; i < fields.Count; i++)
                {
                    var f = fields[i]; var p = actual[i];
                    Require(name(Number(p, "m_NameIndex")) == f.Item1 && Number(p, "m_Index") == f.Item2 && Number(p, "m_Type") == 0
                        && Number(p, "m_ArraySize") == 0 && Number(p, matrix ? "m_RowCount" : "m_Dim") == f.Item3,
                        "Unqualified particle Float32 field layout: " + f.Item1);
                    for (int row = 0; row < (matrix ? 4 : 1); row++)
                        masks[f.Item2 / 16 + row] = f.Item1 == "unity_MatrixV" ? 4 : f.Item1 == "_ProjectionParams" ? 1
                            : f.Item1 == "_ZBufferParams" ? 12 : (1 << f.Item3) - 1;
                }
                slots.Add(new ConstantBufferSlot(slot, size / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 255 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 4, 3 }[i] && Number(p, "target") == new[] { 0, 5, 3 }[i]).All(v => v),
                "Unqualified particle original mesh-channel metadata");
            var textures = Items(record, "m_TextureParams");
            var textureNames = vertex ? new string[0] : soft ? new[] { Depth, "_MainTex" } : new[] { "_MainTex" };
            Require(textures.Count == textureNames.Length, "Unqualified particle resource cohort");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_SamplerIndex") == (soft && i == 0 ? 1 : 0) && Number(textures[i], "m_Dim") == 2
                    && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified particle texture/sampler layout");
            return slots;
        }

        internal static MonoToSpiParticleVertexPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiParticleVertexPlan(Buffers(record, true, name), Soft(record));
        internal static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            => new ProgramRetargetingPlan(0, Buffers(record, false, name), Soft(record)
                ? new[] { new TextureSlot(0, 3, true), new TextureSlot(1, 3) } : new[] { new TextureSlot(0, 3) },
                Soft(record) ? new[] { 0, 1 } : new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);

        internal static void RewriteVertexMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var frame = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityPerFrame");
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(frame, "m_NameIndex"));
            foreach (var matrix in Items(frame, "m_MatrixParams"))
            {
                bool view = name(Number(matrix, "m_NameIndex")) == "unity_MatrixV";
                SetNumber(Field(matrix, "m_NameIndex"), index(view ? "unity_StereoMatrixV" : "unity_StereoMatrixVP"));
                SetNumber(Field(matrix, "m_Index"), view ? 256 : 512); SetNumber(Field(matrix, "m_ArraySize"), 2);
            }
            SetNumber(Field(frame, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(frame, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(frame, "m_NameIndex"));
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiParticleBindings", "UnityStereoViewBuffer",
                "UNFULFILLED original 2019.3.2f1 particle bindings and draw. Preserve paired global []/[SOFTPARTICLES_ON], empty local, SM4 tier3 selectors. Plain VS retains material cb0/96 and UnityPerDraw cb1/176; original frame cb2/368 becomes native cb2/1056. Soft VS retains material cb0/96, UnityPerCamera cb1/144 and UnityPerDraw cb2/176; frame cb3/368 becomes native cb3/1056. Object matrix stays at byte0. VP source272 maps to native unity_StereoMatrixVP[2] at512; soft V source144 maps separately to unity_StereoMatrixV[2] at256, both at64-byte eye stride. Native target ABI and source-equivalent current-camera matrices require actual delivery proof, not labels or recomputation. Preserve complete source groups and all original words/padding/lifetimes without overwriting native ownership. PS retains material cb0/96: plain Bloom48; soft also InvFade80. VS retains Color32/MainTex_ST64. Preserve authored properties, material texture MainTex (plain t0/s0, soft t1/s0), sampler state, vertex streams, blend/depth/stencil/culling state, transparent ordering and original draw conditions. Exclude material/renderer overrides of native fields. No native resource producer, guessed matrix, alias, provider, scheduler or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiParticleCamera", "UnityPerCamera",
                "UNFULFILLED soft-selector original native camera ownership. VS cb1/144 has one Float32 ProjectionParams vec4 named _ProjectionParams at byte80, range[80,96), with x consumed. PS cb1/144 has one Float32 _ZBufferParams vec4 at112, range[112,128), with zw consumed. Preserve EACH COMPLETE original144-byte group, all original words, unread components, padding, native producer update, frame/draw lifetime and material-override exclusion. Do not zero or reconstruct the other bytes. Actual target slot/layout delivery must be proved. Both eyes must require the same consumed camera scalar values in this shared group for the same current frame, projection/depth convention and depth resource; otherwise reject the draw. No guessed constants, private alias, native group replacement or generic provider approval fulfills this requirement.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiParticleDepth", Depth,
                "UNFULFILLED soft-selector original depth resource at fragment t0/s1. Added SPI uses Texture2DArray (Unity metadata dimension5, D3D dimension8), keeping the original default sampler state and Float32 sampled value. Supply actual source-equivalent depth for slices0/1 matching instance parity, V/VP matrices and output layer, with original camera/frame, projection sign, viewport, normalized screen-xy/clip-w domain, orientation, depth convention, extent, draw order and lifetime. Preserve original screen producer, divide, sample, ZBufferParams linearization, view-depth subtraction, saturated InvFade, color/alpha and bloom calculations. Material MainTex remains Texture2D at t1/s0. A packed atlas, MSAA or comparison resource, default texture, invented copy, guessed camera values or recreated fade calculation is not equivalent. No depth producer, copy service, scheduler, generic provider approval or runtime admission is supplied.", 0, 0);
        }
    }
}
