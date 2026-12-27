using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiMultipassSurfaceProfile
    {
        internal static readonly string[] Modes = { "FORWARDBASE", "FORWARDADD", "DEFERRED", "SHADOWCASTER" };
        private static readonly string[] PropertyNames = { "shader_is_using_thry_editor", "m_start_MainSettings", "_Color", "_CustomColors",
            "_StylizedTexturePreview", "_Glow", "m_end_MainSettings", "m_start_Gradients", "_Gradient", "_GradientPreview",
            "_GradientRotate", "_GradientSpeed", "_GradientSize", "m_end_Gradients", "m_start_Fresnel", "_Fresnel", "_FresnelBias",
            "_FresnelPower", "_FresnelScale", "m_end_Fresnel" };
        private static readonly int[] PropertyTypes = { 2, 2, 0, 2, 4, 3, 2, 2, 2, 4, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2 };

        internal static bool IsCandidate(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            return subs.Count == 1 && Items(subs[0], "m_Passes").Count == 4
                && Items(Field(form, "m_PropInfo"), "m_Props").Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames);
        }

        internal static void RequireProperties(AssetTypeValueField form, string version)
        {
            var records = Items(Field(form, "m_PropInfo"), "m_Props"); var properties = ShaderMaterialProperties.Read(records, version);
            Require(properties.Count == PropertyNames.Length && records.Select(p => Text(p, "m_Name")).SequenceEqual(PropertyNames),
                "Unqualified multipass surface property cohort");
            for (int i = 0; i < records.Count; i++)
            {
                var property = records[i]; string name = PropertyNames[i];
                Require(Number(property, "m_Type") == PropertyTypes[i] && Number(property, "m_Flags") ==
                    (name.StartsWith("m_", StringComparison.Ordinal) || i == 0 ? 1 : 0), "Unqualified multipass surface property: " + name);
                string[] attributes = new[] { "_CustomColors", "_Gradient", "_GradientRotate" }.Contains(name) ? new[] { "Toggle" }
                    : name == "_StylizedTexturePreview" ? new[] { "StylizedBigTexture" } : name == "_GradientPreview" ? new[] { "Gradient" }
                    : name == "_Fresnel" ? new[] { "Toggle(_FRESNEL_ON)" } : name == "_FresnelScale" ? new[] { "ASEEnd" } : new string[0];
                Require(Items(property, "m_Attributes").Select(a => a.AsString).SequenceEqual(attributes), "Unqualified multipass surface attributes: " + name);
                if (PropertyTypes[i] == 4) Require(Number(Field(property, "m_DefTexture"), "m_TexDim") == 2, "Multipass surface requires authored Texture2D");
            }
        }

        internal static void RequirePass(AssetTypeValueField pass, int passIndex)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                && Text(pass, "m_TextureName") == "" && !Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified multipass surface pass/capability");
            var state = Field(pass, "m_State"); var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Select(t => Tuple.Create(Text(t, "first"), Text(t, "second"))).SequenceEqual(passIndex == 2
                ? new[] { Tuple.Create("LIGHTMODE", Modes[passIndex]), Tuple.Create("RenderType", "Opaque") }
                : new[] { Tuple.Create("LIGHTMODE", Modes[passIndex]), Tuple.Create("RenderType", "Opaque"), Tuple.Create("SHADOWSUPPORT", "true") }),
                "Unqualified multipass surface pass tags");
            Require(Text(state, "m_Name") == new[] { "ForwardBase", "ForwardAdd", "Deferred", "ShadowCaster" }[passIndex]
                && !Field(state, "lighting").AsBool && Number(state, "m_LOD") == 100 && !Field(state, "rtSeparateBlend").AsBool,
                "Unqualified multipass surface state selection");
            foreach (var pair in new[] { Tuple.Create("zClip", 1), Tuple.Create("zTest", 4), Tuple.Create("zWrite", passIndex == 1 ? 0 : 1),
                Tuple.Create("culling", passIndex == 1 || passIndex == 3 ? 0 : 2), Tuple.Create("offsetFactor", 0), Tuple.Create("offsetUnits", 0), Tuple.Create("alphaToMask", 0) })
                RequireFloat(Field(state, pair.Item1), pair.Item2);
            for (int target = 0; target < 8; target++)
            {
                var blend = Field(state, "rtBlend" + target);
                foreach (var pair in new[] { Tuple.Create("srcBlend", 1), Tuple.Create("destBlend", target == 0 && passIndex == 1 ? 1 : 0),
                    Tuple.Create("srcBlendAlpha", 1), Tuple.Create("destBlendAlpha", target == 0 && passIndex == 1 ? 1 : 0),
                    Tuple.Create("blendOp", 0), Tuple.Create("blendOpAlpha", 0), Tuple.Create("colMask", 15) })
                    RequireFloat(Field(blend, pair.Item1), pair.Item2);
            }
        }

        private static void RequireFloat(AssetTypeValueField field, int value)
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == "<noninit>", "Unqualified multipass surface state value: " + field.FieldName);

        internal static string[][] Selectors(int passIndex, bool vertex)
        {
            if (passIndex == 0) return Enumerable.Range(0, vertex ? 8 : 4).Select(i => new[] { "DIRECTIONAL" }
                .Concat((i & 1) != 0 ? new[] { "LIGHTPROBE_SH" } : new string[0])
                .Concat((i & 2) != 0 ? new[] { "SHADOWS_SCREEN" } : new string[0])
                .Concat((i & 4) != 0 ? new[] { "VERTEXLIGHT_ON" } : new string[0]).ToArray()).ToArray();
            if (passIndex == 1) return new[] { new[] { "POINT" }, new[] { "DIRECTIONAL" }, new[] { "SPOT" }, new[] { "POINT_COOKIE" },
                new[] { "DIRECTIONAL_COOKIE" }, new[] { "SHADOWS_DEPTH", "SPOT" }, new[] { "SHADOWS_DEPTH", "SHADOWS_SOFT", "SPOT" },
                new[] { "DIRECTIONAL", "SHADOWS_SCREEN" }, new[] { "DIRECTIONAL_COOKIE", "SHADOWS_SCREEN" }, new[] { "POINT", "SHADOWS_CUBE" },
                new[] { "POINT", "SHADOWS_CUBE", "SHADOWS_SOFT" }, new[] { "POINT_COOKIE", "SHADOWS_CUBE" }, new[] { "POINT_COOKIE", "SHADOWS_CUBE", "SHADOWS_SOFT" } };
            if (passIndex == 2) return new[] { new string[0], new[] { "LIGHTPROBE_SH" }, new[] { "UNITY_HDR_ON" }, new[] { "LIGHTPROBE_SH", "UNITY_HDR_ON" } };
            return new[] { new[] { "SHADOWS_DEPTH" }, new[] { "SHADOWS_CUBE" } };
        }

        internal static int[] ProgramIndices(int passIndex, bool vertex)
        {
            if (passIndex == 0) return Enumerable.Range(vertex ? 0 : 8, vertex ? 8 : 4).ToArray();
            if (passIndex == 1) return vertex ? new[] { 12, 0, 13, 14, 15, 16, 17, 2, 18, 19, 20, 21, 22 }
                : new[] { 23, 8, 24, 25, 26, 27, 28, 10, 29, 30, 31, 32, 33 };
            return Enumerable.Range(passIndex == 2 ? vertex ? 34 : 38 : vertex ? 42 : 44, passIndex == 2 ? 4 : 2).ToArray();
        }

        internal static ProgramRetargetingPlan Plan(AssetTypeValueField record, bool vertex, int passIndex, bool cube, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported multipass surface loose/structured input");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            int count = vertex ? passIndex == 3 ? 4 : 2 : passIndex < 2 ? 2 : passIndex == 3 ? 1 : 0;
            Require(groups.Count == count && bindings.Count == count && groups.Select(g => Number(g, "m_NameIndex")).Distinct().Count() == count
                && bindings.Select(g => Number(g, "m_NameIndex")).Distinct().Count() == count && bindings.Select(g => Number(g, "m_Index")).Distinct().Count() == count,
                "Unqualified multipass surface groups/bindings");
            var slots = new List<ConstantBufferSlot>();
            if (vertex)
            {
                int first = passIndex == 3 ? 2 : 0;
                if (passIndex == 3)
                {
                    Group(record, 0, "UnityLighting", 768, name, false, Tuple.Create("_WorldSpaceLightPos0", 0, 4));
                    Group(record, 1, "UnityShadows", 416, name, false, Tuple.Create("unity_LightShadowBias", 80, 4));
                    slots.Add(Masks(0, 768, r => r == 0 ? 15 : 0)); slots.Add(Masks(1, 416, r => r == 5 ? cube ? 6 : 7 : 0));
                }
                Group(record, first, "UnityPerDraw", 176, name, true, passIndex == 2
                    ? new[] { Tuple.Create("unity_ObjectToWorld", 0, 4) }
                    : new[] { Tuple.Create("unity_ObjectToWorld", 0, 4), Tuple.Create("unity_WorldToObject", 64, 4) });
                Group(record, first + 1, "UnityPerFrame", 368, name, true, Tuple.Create("unity_MatrixVP", 272, 4));
                slots.Add(Masks(first, 176, r => r < 4 ? 15 : passIndex != 2 && r < 7 ? 7 : 0));
                slots.Add(Masks(first + 1, 368, r => r >= 17 && r <= 20 ? 15 : 0));
            }
            else if (passIndex != 2)
            {
                Group(record, 0, "$Globals", 96, name, false, passIndex == 3 ? new[] { Tuple.Create("_Glow", 88, 1) }
                    : new[] { Tuple.Create("_Gradient", 32, 1), Tuple.Create("_Color", 48, 4), Tuple.Create("_GradientSpeed", 64, 1),
                        Tuple.Create("_GradientRotate", 68, 1), Tuple.Create("_GradientSize", 72, 1), Tuple.Create("_Glow", 88, 1) });
                slots.Add(Masks(0, 96, r => r == 5 ? 4 : passIndex < 2 ? r == 2 ? 1 : r == 3 || r == 4 ? 7 : 0 : 0));
                if (passIndex < 2)
                {
                    Group(record, 1, "UnityPerCamera", 144, name, false, Tuple.Create("_Time", 0, 4));
                    slots.Add(Masks(1, 144, r => r == 0 ? 2 : 0));
                }
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = !vertex ? new int[0] : passIndex == 2 ? new[] { 0 } : new[] { 0, 1, 4 };
            int[] targets = !vertex ? new int[0] : passIndex == 2 ? new[] { 0 } : new[] { 0, 1, 5 };
            Require(Number(channels, "m_SourceMap") == (vertex ? passIndex == 2 ? 3 : 19 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(v => v),
                "Unqualified multipass surface mesh channels");
            var textures = Items(record, "m_TextureParams"); int textureCount = !vertex && passIndex < 2 ? 2 : 0;
            Require(textures.Count == textureCount, "Unqualified multipass surface resources");
            for (int i = 0; i < textureCount; i++) Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_GradientPreview", "_StylizedTexturePreview" }[i]
                && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == i && Number(textures[i], "m_Dim") == 2
                && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified multipass surface Texture2D/sampler");
            return new ProgramRetargetingPlan(vertex ? 1 : 0, slots, Enumerable.Range(0, textureCount).Select(i => new TextureSlot(i, 3)),
                Enumerable.Range(0, textureCount), new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
        }

        private static ConstantBufferSlot Masks(int slot, int bytes, Func<int, int> mask)
            => new ConstantBufferSlot(slot, bytes / 16, Enumerable.Range(0, bytes / 16).Select(mask));

        private static void Group(AssetTypeValueField record, int slot, string semantic, int bytes, Func<long, string> name,
            bool matrices, params Tuple<string, int, int>[] fields)
        {
            var group = Items(record, "m_ConstantBuffers")[slot]; var binding = Items(record, "m_ConstantBufferBindings")
                .Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
            RequireValid(binding.Length == 1, "Missing multipass surface buffer binding");
            Require(name(Number(group, "m_NameIndex")) == semantic && Number(group, "m_Size") == bytes && Number(binding[0], "m_Index") == slot
                && Items(group, "m_StructParams").Count == 0 && Items(group, matrices ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified multipass surface buffer: " + semantic);
            var actual = Items(group, matrices ? "m_MatrixParams" : "m_VectorParams");
            Require(actual.Count == fields.Length, "Unqualified multipass surface field count");
            for (int i = 0; i < fields.Length; i++) Require(name(Number(actual[i], "m_NameIndex")) == fields[i].Item1
                && Number(actual[i], "m_Index") == fields[i].Item2 && Number(actual[i], "m_Type") == 0 && Number(actual[i], "m_ArraySize") == 0
                && Number(actual[i], matrices ? "m_RowCount" : "m_Dim") == fields[i].Item3, "Unqualified multipass surface Float32 field: " + fields[i].Item1);
        }

        internal static string ShadowAlias(string group) => "AssetPipelineMultipassOriginalShadow_2019_3_2f1_" + group;

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MultipassSurfaceOriginalSelection", "ASSET_PIPELINE_COMPATIBILITY",
                "UNFULFILLED exact original2019.3.2f1 four-pass selection. Preserve46 original envelopes and50 records, shared indices0/2/8/10, all static feature domains, SM4/tier3/requirements227, false instancing/procedural flags, properties, states and dependency/fallback PPtrs. ForwardBase/ForwardAdd/Deferred added records require SPI+compatibility; ShadowCaster requires compatibility with every viewer stereo mode disabled and remains MONO. Only ForwardBase links project VS-only VERTEXLIGHT_ON; all other pairs match exact original selectors. No cross-product, source instance support, selection provider or runtime admission is supplied. MonoToSpi remains null because not all appended stages are SPI.");
            for (int pass = 0; pass < 3; pass++) yield return new ShaderRuntimeRequirement("MultipassSurfaceViewerNativeInputs", "UnityStereoViewBuffer",
                "UNFULFILLED original viewer draw and paired-eye delivery. VS cb0 UnityPerDraw/176 retains full ObjectToWorld0 and, for forward passes, WorldToObject64 with native normal DP3/RSQ and all original words/padding. Source cb1 UnityPerFrame/368 VP272 becomes native cb1 UnityStereoViewBuffer/1056 StereoMatrixVP[2]512 with64-byte eye stride. Preserve stored source channels/signatures, including unused forward normal/world-position outputs and unused Deferred NORMAL signature. Prove true same-eye VP, instance parity/layer, OPTIONS3 and original native draw ownership; do not reconstruct matrices or supply replacement values.", 0, pass);
            for (int pass = 0; pass < 2; pass++) yield return new ShaderRuntimeRequirement("MultipassSurfaceOriginalMaterialTime", "$Globals",
                "UNFULFILLED original material/native input precedence and lifetime. Keep full PS cb0 $Globals/96: Gradient32, Color48, GradientSpeed64, GradientRotate68, GradientSize72, Glow88; cb1 UnityPerCamera/144 Time0 retains exact original frame/pause/scale bits. Keep both authored Texture2D resources/samplers GradientPreview t0/s0 and StylizedTexturePreview t1/s1, original sampling/gradient/discard/color arithmetic, all20 property trees/defaults/attributes and unused properties, unread words/padding and renderer overrides. No native clock, material buffer/resource producer or runtime admission is supplied.", 0, pass);
            yield return new ShaderRuntimeRequirement("MultipassSurfaceOriginalShadowDraw", ShadowAlias("UnityPerFrame"),
                "UNFULFILLED original light/face/slice shadow producer and scheduling. Added compatibility-only MONO stages keep byte-exact normal/light/linear-bias/cube/depth/discard math. Private full cb0 UnityLighting/768 LightPos0, cb1 UnityShadows/416 Bias80, cb2 UnityPerDraw/176 O2W0/W2O64 and cb3 UnityPerFrame/368 original light VP272 retain all native words/padding/ownership. PS Globals96 Glow88 is unchanged. Never use viewer projections, duplicate the light matrix by eye, derive normals/bias/light values, fabricate padding or replace original shadow target/viewport/depth/stencil scheduling. No draw producer or runtime admission is supplied.", 0, 3);
            yield return new ShaderRuntimeRequirement("MultipassSurfaceOriginalDeferredDraw", "DEFERRED",
                "UNFULFILLED original Deferred attachments, target formats and pass scheduling. Preserve the four original zero-valued MRT outputs, unused source NORMAL signature, original raster/depth/stencil state and LIGHTPROBE_SH/UNITY_HDR_ON selectors. SPI VP/layer conversion does not supply URP GBuffer encoding, attachment correspondence, draw producer or scheduling. Do not replace these original outputs with host lighting/material defaults.", 0, 2);
            for (int pass = 0; pass < 4; pass++) yield return new ShaderRuntimeRequirement("MultipassSurfaceOriginalPassRouting", Modes[pass],
                "UNFULFILLED original ordered pass/state/tag, dependency/fallback and target selection. Preserve the exact original opaque state, ForwardAdd additive blend and depth-write-off state, full property/native precedence and source draw order. No pass scheduler, native association or runtime registration/admission is supplied.", 0, pass);
        }
    }
}
