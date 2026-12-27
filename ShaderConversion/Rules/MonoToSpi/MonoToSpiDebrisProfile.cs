using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Separate authored UV and native fragment-object layouts; the particle
    // family and the two-buffer static matrix path retain their original guards.
    internal static class MonoToSpiDebrisProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (vertices.Count != 1 || fragments.Count != 1) return false;
            var groups = Items(fragments[0], "m_ConstantBuffers");
            return groups.Count == 2 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 112
                && name(Number(groups[1], "m_NameIndex")) == "UnityPerDraw";
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 1 && fragments.Length == 1 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original Debris owner cohort");
            foreach (var record in vertices.Concat(fragments))
                Require(Items(record, "m_GlobalKeywordIndices").Count == 0 && Items(record, "m_LocalKeywordIndices").Count == 0
                    && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                    && Number(record, "m_GpuProgramType") == (record == vertices[0] ? 15 : 17),
                    "Unqualified Debris selectors/model/tier/requirements");
            Require(properties.Count == 7, "Debris requires its complete original material property cohort");
            foreach (var field in new[] { Tuple.Create("_Color", 0, 0), Tuple.Create("_MainTex", 4, 0), Tuple.Create("_CustomColors", 2, 0),
                Tuple.Create("_SlicePos", 1, 1), Tuple.Create("_CutPlane", 1, 1), Tuple.Create("_TransformOffset", 1, 1), Tuple.Create("_SliceEdge", 2, 0) })
                Require(properties.TryGetValue(field.Item1, out var property) && Number(property, "m_Type") == field.Item2
                    && Number(property, "m_Flags") == field.Item3, "Unqualified Debris material property: " + field.Item1);
            Require(Number(Field(properties["_MainTex"], "m_DefTexture"), "m_TexDim") == 2, "Debris material requires its original Texture2D");
            var state = Field(pass, "m_State"); var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Count == 1 && Text(tags[0], "first") == "RenderType" && Text(tags[0], "second") == "Opaque"
                && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1,
                "Debris requires its original unlit opaque pass without LightMode");
            foreach (var field in new[] { Tuple.Create("zClip", 1f), Tuple.Create("zTest", 4f), Tuple.Create("zWrite", 1f),
                Tuple.Create("culling", 0f), Tuple.Create("alphaToMask", 0f) })
                Require(Field(Field(state, field.Item1), "val").AsFloat == field.Item2 && Text(Field(state, field.Item1), "name") == "<noninit>",
                    "Unqualified Debris fixed state: " + field.Item1);
            var blend = Field(state, "rtBlend0");
            foreach (var field in new[] { Tuple.Create("srcBlend", 1f), Tuple.Create("destBlend", 0f), Tuple.Create("srcBlendAlpha", 1f),
                Tuple.Create("destBlendAlpha", 0f), Tuple.Create("blendOp", 0f), Tuple.Create("blendOpAlpha", 0f), Tuple.Create("colMask", 15f) })
                Require(Field(Field(blend, field.Item1), "val").AsFloat == field.Item2 && Text(Field(blend, field.Item1), "name") == "<noninit>",
                    "Unqualified Debris blend state: " + field.Item1);
            Buffers(vertices[0], true, name); Buffers(fragments[0], false, name);
        }

        private static IReadOnlyList<ConstantBufferSlot> Buffers(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported Debris loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            var names = vertex ? new[] { "$Globals", "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals", "UnityPerDraw" };
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified Debris native/material group cohort");
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < names.Length; slot++)
            {
                var group = groups[slot]; int size = slot == 0 ? 112 : slot == 1 ? 176 : 368;
                Require(name(Number(group, "m_NameIndex")) == names[slot] && Number(group, "m_Size") == size
                    && Number(bindings[slot], "m_NameIndex") == Number(group, "m_NameIndex") && Number(bindings[slot], "m_Index") == slot
                    && Items(group, "m_StructParams").Count == 0, "Unqualified Debris native/material group layout");
                bool matrix = slot != 0;
                var fields = slot == 0 ? vertex ? new[] { Tuple.Create("_MainTex_ST", 48, 4) }
                    : new[] { Tuple.Create("_Color", 32, 4), Tuple.Create("_SlicePos", 64, 3), Tuple.Create("_CutPlane", 80, 3),
                        Tuple.Create("_TransformOffset", 96, 3), Tuple.Create("_SliceEdge", 108, 1) }
                    : new[] { Tuple.Create(slot == 1 ? "unity_ObjectToWorld" : "unity_MatrixVP", slot == 1 ? 0 : 272, 4) };
                RequireFields(group, name, matrix, fields);
                var masks = new int[size / 16];
                if (slot == 0)
                    foreach (var field in fields) masks[field.Item2 / 16] |= ((1 << field.Item3) - 1) << (field.Item2 % 16 / 4);
                else if (slot == 1)
                    for (int row = 0; row < (vertex ? 4 : 3); row++) masks[row] = vertex ? 15 : 7;
                else for (int row = 17; row <= 20; row++) masks[row] = 15;
                slots.Add(new ConstantBufferSlot(slot, size / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 17 : 0) && pairs.Count == (vertex ? 2 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 4 }[i] && Number(p, "target") == new[] { 0, 5 }[i]).All(v => v),
                "Unqualified Debris original mesh-channel metadata");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1), "Unqualified Debris resource cohort");
            if (!vertex)
                Require(name(Number(textures[0], "m_NameIndex")) == "_MainTex" && Number(textures[0], "m_Index") == 0
                    && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                    "Unqualified Debris original texture/sampler layout");
            return slots;
        }

        private static void RequireFields(AssetTypeValueField group, Func<long, string> name, bool matrix, Tuple<string, int, int>[] fields)
        {
            var actual = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0 && actual.Count == fields.Length,
                "Unqualified Debris field cohort");
            for (int i = 0; i < fields.Length; i++)
                Require(name(Number(actual[i], "m_NameIndex")) == fields[i].Item1 && Number(actual[i], "m_Index") == fields[i].Item2
                    && Number(actual[i], matrix ? "m_RowCount" : "m_Dim") == fields[i].Item3 && Number(actual[i], "m_Type") == 0
                    && Number(actual[i], "m_ArraySize") == 0, "Unqualified Debris Float32 field: " + fields[i].Item1);
        }

        internal static MonoToSpiDebrisVertexPlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiDebrisVertexPlan(Buffers(record, true, name));

        internal static ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            => new ProgramRetargetingPlan(0, Buffers(record, false, name), new[] { new TextureSlot(0, 3) }, new[] { 0 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0]);

        internal static void RequireInputs(StageConversionReport report, bool vertex)
        {
            var inputs = report.OriginalInputs;
            Require(!report.WritesFragmentDepth && report.UsesFragmentDiscard == !vertex && inputs != null && inputs.Count == (vertex ? 2 : 3),
                "Unqualified Debris stage/input/discard cohort");
            string[] names = vertex ? new[] { "POSITION", "TEXCOORD" } : new[] { "TEXCOORD", "TEXCOORD", "SV_POSITION" };
            int[] masks = vertex ? new[] { 7, 3 } : new[] { 3, 7, 0 };
            int[] signatureMasks = vertex ? new[] { 15, 3 } : new[] { 3, 7, 15 };
            for (int i = 0; i < inputs.Count; i++)
                Require(inputs[i].Semantic.Equals(names[i], StringComparison.OrdinalIgnoreCase) && inputs[i].Register == i
                    && inputs[i].SemanticIndex == (!vertex && i == 1 ? 2 : 0) && inputs[i].ComponentType == 3
                    && inputs[i].SystemValue == (!vertex && i == 2 ? 1 : 0) && inputs[i].SignatureMask == signatureMasks[i]
                    && inputs[i].UsedMask == masks[i] && inputs[i].DeclaredMask == masks[i] && inputs[i].ConsumedMask == masks[i],
                    "Unqualified Debris consumed input: " + names[i]);
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiDebrisBindings", "UnityPerDraw",
                "UNFULFILLED original 2019.3.2f1 Debris draw, material values and stage delivery. Preserve complete native UnityPerDraw/176 at VS and PS cb1, ObjectToWorld Float32x4x4 at byte 0, every original bit including unread rows/lanes and padding, and the original per-object producer, update order, draw lifetime and material/renderer-override exclusion. PS retains its original object-column xyz self dot products and normalization; do not infer inverse, transpose, scale, defaults or replacement values. VS material cb0/112 retains generated _MainTex_ST vec4 at byte 48; PS material cb0/112 retains _Color vec4 at 32, _SlicePos/_CutPlane/_TransformOffset vec3 at 64/80/96 and _SliceEdge scalar at 108 with all original authored/hidden values and seven properties. Preserve _MainTex Texture2D t0/s0, sampler state, POSITION.xyz and TEXCOORD0.xy, source mesh mappings (0->0,4->5), original UV and object-space-position links, slicing/sample/color/discard arithmetic. Original VS VP at 272 moves to native cb2 UnityStereoViewBuffer/1056 VP[2] at 512 with 64-byte eye stride. Native object/VP values, same-object stage alignment, paired-eye selection, instance parity and layer delivery remain unfulfilled. No source object instancing, native provider, alias, reconstructed value, draw hook or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiDebrisPassScheduling", "RenderTypeOpaque",
                "UNFULFILLED original Debris untagged opaque pass and discard/depth scheduling. Preserve the original absent LightMode, RenderTypeOpaque tag, CullOff, ZWriteOn, LEqual, opaque color/alpha blend, stencil/other pass state, viewport/depth convention, depth/stencil attachment and correct SPI eye slice, original draw conditions and ordering. The original fragment discard remains active; do not replace it with alpha blending or schedule a color-only draw. Preserve original material/mesh/texture assignments and property updates. No ForwardBase relabeling, pass scheduler, attachment service, generic-provider approval or runtime admission is supplied.", 0, 0);
        }
    }
}
