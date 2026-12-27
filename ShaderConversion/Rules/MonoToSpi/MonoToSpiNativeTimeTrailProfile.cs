using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A separate authored-material/input cohort; the requirements1 native-time
    // owner and the shared static matrix/time conversion remain unchanged.
    internal static class MonoToSpiNativeTimeTrailProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (vertices.Count != 1 || fragments.Count != 1 || Number(vertices[0], "m_ShaderRequirements") != 227
                || Number(fragments[0], "m_ShaderRequirements") != 227) return false;
            var groups = Items(fragments[0], "m_ConstantBuffers");
            return groups.Count == 2 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 160
                && name(Number(groups[1], "m_NameIndex")) == "UnityPerCamera";
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 1 && fragments.Length == 1
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original native-time Trail owner cohort");
            foreach (var r in vertices.Concat(fragments))
                Require(Items(r, "m_GlobalKeywordIndices").Count == 0 && Items(r, "m_LocalKeywordIndices").Count == 0
                    && Number(r, "m_ShaderHardwareTier") == 3 && Number(r, "m_GpuProgramType") == (r == vertices[0] ? 15 : 17)
                    && Number(r, "m_ShaderRequirements") == 227, "Unqualified native-time Trail selectors/model/tier/requirements");
            var state = Field(pass, "m_State"); var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Count == 2 && Text(tags[0], "first") == "LIGHTMODE" && Text(tags[0], "second") == "FORWARDBASE"
                && Text(tags[1], "first") == "RenderType" && Text(tags[1], "second") == "Opaque"
                && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1,
                "Native-time Trail requires its original unlit ForwardBase routing");
            foreach (var field in new[] { Tuple.Create("zClip", 1f), Tuple.Create("zTest", 4f), Tuple.Create("zWrite", 0f),
                Tuple.Create("culling", 0f), Tuple.Create("alphaToMask", 0f) })
                Require(Field(Field(state, field.Item1), "val").AsFloat == field.Item2 && Text(Field(state, field.Item1), "name") == "<noninit>",
                    "Unqualified native-time Trail fixed state: " + field.Item1);
            var blend = Field(state, "rtBlend0");
            foreach (var field in new[] { Tuple.Create("srcBlend", 5f), Tuple.Create("destBlend", 10f), Tuple.Create("srcBlendAlpha", 5f),
                Tuple.Create("destBlendAlpha", 10f), Tuple.Create("blendOp", 0f), Tuple.Create("blendOpAlpha", 0f), Tuple.Create("colMask", 15f) })
                Require(Field(Field(blend, field.Item1), "val").AsFloat == field.Item2 && Text(Field(blend, field.Item1), "name") == "<noninit>",
                    "Unqualified native-time Trail blend state: " + field.Item1);
            Require(properties.Count == 19, "Native-time Trail requires its complete original material property cohort");
            foreach (var field in new[] { Tuple.Create("_Trail", 4), Tuple.Create("_Rainbow", 4), Tuple.Create("_Tiling", 1),
                Tuple.Create("_Speed", 1), Tuple.Create("_RainbowSpeed", 1), Tuple.Create("_ofmask", 1), Tuple.Create("_Masktiling", 1),
                Tuple.Create("_Glow", 3), Tuple.Create("_Raimbnoalpha", 3), Tuple.Create("_RaimbnoGlow1", 3), Tuple.Create("_Displace", 4),
                Tuple.Create("_Offset", 1), Tuple.Create("_displacementintensity", 3), Tuple.Create("_InvertMask", 4), Tuple.Create("_mask", 4),
                Tuple.Create("_Alpha", 2), Tuple.Create("_Mask", 3), Tuple.Create("_DisplacementSpeed", 1), Tuple.Create("_RainbowTiling", 1) })
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2 && Number(p, "m_Flags") == 0
                    && (field.Item2 != 4 || Number(Field(p, "m_DefTexture"), "m_TexDim") == 2),
                    "Unqualified native-time Trail material property: " + field.Item1);
            var vertex = vertices[0]; var channels = Field(vertex, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 25 && pairs.Count == 3
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 3, 4 }[i] && Number(p, "target") == new[] { 0, 3, 5 }[i]).All(v => v),
                "Unqualified native-time Trail mesh channel metadata");
            RequireGroups(vertex, name, new[] { "UnityPerDraw", "UnityPerFrame" }, new[] { 176, 368 });
            var fragment = fragments[0]; channels = Field(fragment, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0,
                "Unqualified native-time Trail fragment channel metadata");
            RequireGroups(fragment, name, new[] { "$Globals", "UnityPerCamera" }, new[] { 160, 144 });
            var groups = Items(fragment, "m_ConstantBuffers");
            RequireVectors(groups[0], name, new[] { Tuple.Create("_DisplacementSpeed", 32, 2), Tuple.Create("_Tiling", 40, 2),
                Tuple.Create("_Offset", 48, 2), Tuple.Create("_displacementintensity", 56, 1), Tuple.Create("_ofmask", 64, 3),
                Tuple.Create("_Masktiling", 80, 3), Tuple.Create("_Alpha", 92, 1), Tuple.Create("_Mask", 96, 1), Tuple.Create("_Speed", 100, 3),
                Tuple.Create("_Glow", 112, 1), Tuple.Create("_RainbowSpeed", 116, 3), Tuple.Create("_RainbowTiling", 128, 3),
                Tuple.Create("_Raimbnoalpha", 140, 1), Tuple.Create("_RaimbnoGlow1", 144, 1) });
            RequireVectors(groups[1], name, new[] { Tuple.Create("_Time", 0, 4) });
            var textures = Items(fragment, "m_TextureParams"); var textureNames = new[] { "_Displace", "_mask", "_Trail", "_Rainbow", "_InvertMask" };
            Require(textures.Count == textureNames.Length, "Unqualified native-time Trail texture cohort");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                    && Number(textures[i], "m_SamplerIndex") == new[] { 1, 0, 2, 3, 4 }[i] && Number(textures[i], "m_Dim") == 2
                    && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified native-time Trail texture/sampler layout");
        }

        private static void RequireGroups(AssetTypeValueField record, Func<long, string> name, string[] names, int[] sizes)
        {
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified native-time Trail group cohort");
            for (int i = 0; i < names.Length; i++)
                Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                    && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i,
                    "Unqualified native-time Trail native/material group layout");
        }

        private static void RequireVectors(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] fields)
        {
            var actual = Items(group, "m_VectorParams");
            Require(actual.Count == fields.Length && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0,
                "Unqualified native-time Trail vector cohort");
            for (int i = 0; i < fields.Length; i++)
                Require(name(Number(actual[i], "m_NameIndex")) == fields[i].Item1 && Number(actual[i], "m_Index") == fields[i].Item2
                    && Number(actual[i], "m_Dim") == fields[i].Item3 && Number(actual[i], "m_Type") == 0 && Number(actual[i], "m_ArraySize") == 0,
                    "Unqualified native-time Trail Float32 field: " + fields[i].Item1);
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex)
        {
            var inputs = report.OriginalInputs;
            Require(!report.UsesFragmentDiscard && !report.WritesFragmentDepth && inputs != null && inputs.Count == 3,
                "Unqualified native-time Trail stage/input cohort");
            string[] names = vertex ? new[] { "POSITION", "COLOR", "TEXCOORD" } : new[] { "SV_POSITION", "TEXCOORD", "COLOR" };
            int[] masks = vertex ? new[] { 7, 15, 3 } : new[] { 0, 3, 7 };
            for (int i = 0; i < inputs.Count; i++)
                Require(inputs[i].Semantic.Equals(names[i], StringComparison.OrdinalIgnoreCase) && inputs[i].Register == i
                    && inputs[i].SemanticIndex == (!vertex && i == 1 ? 1 : 0) && inputs[i].ComponentType == 3
                    && inputs[i].SystemValue == (!vertex && i == 0 ? 1 : 0) && inputs[i].SignatureMask == 15
                    && inputs[i].UsedMask == masks[i] && inputs[i].DeclaredMask == masks[i] && inputs[i].ConsumedMask == masks[i],
                    "Unqualified native-time Trail consumed input: " + names[i]);
        }

        internal static ShaderRuntimeRequirement Requirement() => new ShaderRuntimeRequirement("MonoToSpiNativeTimeTrailInputs", "UnityPerCamera",
            "UNFULFILLED original 2019.3.2f1 animated Trail inputs and scheduling. Preserve fragment cb1 UnityPerCamera/144, Float32 _Time vec4 at byte 0, every original word/padding and the native producer's frame, time-scale, pause and lifetime conventions. Both eyes must consume the same original-frame time after producer update and before this pass; no material override, reconstructed clock, defaults or replacement provider. Preserve native vertex cb0 UnityPerDraw/176 ObjectToWorld at byte 0 and deliver same-eye VP in cb1 UnityStereoViewBuffer/1056 at byte 512 with 64-byte eye stride. Preserve consumed POSITION.xyz, COLOR.xyzw and TEXCOORD0.xy at original VS registers 0/1/2 and mesh mappings (0->0,3->3,4->5), original PS TEXCOORD1.xy and COLOR.rgb, all nineteen properties and five original Texture2D/sampler bindings. The original SrcAlpha/OneMinusSrcAlpha blend, CullOff, ZWriteOff, LEqual depth test and ForwardBase pass with RenderTypeOpaque tag require source-equivalent ordering and target attachment semantics. Preserve original arithmetic and stage links. Native value/input producers, selection, paired instance parity, layer delivery and runtime admission remain unfulfilled.", 0, 0);

        internal static ShaderRuntimeRequirement InstancingRequirement() => new ShaderRuntimeRequirement("MonoToSpiNativeTimeTrailInstancingCapability", "m_HasInstancingVariant",
            "UNFULFILLED original shader capability and selection obligation. Preserve the source m_HasInstancingVariant=true flag exactly. This cohort qualifies only the complete retained single static MONO VS/PS pair with empty selectors, no procedural flag, no instancing keywords, no source draw-generated input semantics and no object-instance buffer reads. The original flag does not prove an executable object-instancing variant, its selection contract or native producer delivery. Do not infer source object-instancing support from this SPI eye/layer rewrite, synthesize missing variants, alter the original flag, enable object instancing through a generic native provider, or admit ordinary runtime registration. Original capability meaning and source-equivalent variant selection remain unfulfilled.", 0, 0);
    }
}
