using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Selector-qualified sibling of the native-time Trail cohort. Existing
    // owner guards and the shared static matrix/time conversion stay unchanged.
    internal static class MonoToSpiTrail2Profile
    {
        private const string Feature = "_USEVERTEXCOLOR_ON";

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (vertices.Count != 2 || fragments.Count != 2 || Number(vertices[0], "m_ShaderRequirements") != 227
                || Number(fragments[0], "m_ShaderRequirements") != 227) return false;
            var groups = Items(fragments[0], "m_ConstantBuffers");
            return groups.Count == 2 && name(Number(groups[0], "m_NameIndex")) == "$Globals" && Number(groups[0], "m_Size") == 160
                && name(Number(groups[1], "m_NameIndex")) == "UnityPerCamera";
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 2 && fragments.Length == 2
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original Trail2 owner cohort");
            Require(!Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Trail2 does not admit procedural instancing");
            foreach (var stage in new[] { vertices, fragments })
                for (int i = 0; i < stage.Length; i++)
                {
                    var record = stage[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Count == 0
                        && Items(record, "m_LocalKeywordIndices").Select(Number).Select(name).SequenceEqual(i == 0 ? new string[0] : new[] { Feature })
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_GpuProgramType") == (stage == vertices ? 15 : 17)
                        && Number(record, "m_ShaderRequirements") == 227, "Unqualified Trail2 selectors/model/tier/requirements");
                }
            var state = Field(pass, "m_State"); var tags = Items(Field(state, "m_Tags"), "tags");
            Require(tags.Count == 3 && Text(tags[0], "first") == "LIGHTMODE" && Text(tags[0], "second") == "FORWARDBASE"
                && Text(tags[1], "first") == "PreviewType" && Text(tags[1], "second") == "Plane"
                && Text(tags[2], "first") == "RenderType" && Text(tags[2], "second") == "Opaque"
                && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1,
                "Trail2 requires its original unlit ForwardBase routing");
            foreach (var field in new[] { Tuple.Create("zClip", 1f), Tuple.Create("zTest", 4f), Tuple.Create("zWrite", 0f),
                Tuple.Create("culling", 0f), Tuple.Create("alphaToMask", 0f) })
                Require(Field(Field(state, field.Item1), "val").AsFloat == field.Item2 && Text(Field(state, field.Item1), "name") == "<noninit>",
                    "Unqualified Trail2 fixed state: " + field.Item1);
            var blend = Field(state, "rtBlend0");
            foreach (var field in new[] { Tuple.Create("srcBlend", 5f), Tuple.Create("destBlend", 10f), Tuple.Create("srcBlendAlpha", 5f),
                Tuple.Create("destBlendAlpha", 10f), Tuple.Create("blendOp", 0f), Tuple.Create("blendOpAlpha", 0f), Tuple.Create("colMask", 15f) })
                Require(Field(Field(blend, field.Item1), "val").AsFloat == field.Item2 && Text(Field(blend, field.Item1), "name") == "<noninit>",
                    "Unqualified Trail2 blend state: " + field.Item1);
            Require(properties.Count == 13, "Trail2 requires its complete original material property cohort");
            foreach (var field in new[] { Tuple.Create("_Color", 0, 16), Tuple.Create("_Usevertexcolor", 2, 0), Tuple.Create("_AlphaTex", 4, 0),
                Tuple.Create("_Displacement", 4, 0), Tuple.Create("_DistortionIntensity", 2, 0), Tuple.Create("_DistortionSpeed", 1, 0),
                Tuple.Create("_FadeMask", 4, 0), Tuple.Create("_Vibrancysetnegativeforblackfire", 2, 0), Tuple.Create("_ToggleBlackFire", 2, 0),
                Tuple.Create("_Glow", 2, 0), Tuple.Create("_Colorintnesitirtry", 2, 0), Tuple.Create("_Brightness", 2, 0), Tuple.Create("_texcoord", 4, 1) })
                Require(properties.TryGetValue(field.Item1, out var property) && Number(property, "m_Type") == field.Item2
                    && Number(property, "m_Flags") == field.Item3 && (field.Item2 != 4 || Number(Field(property, "m_DefTexture"), "m_TexDim") == 2),
                    "Unqualified Trail2 material property: " + field.Item1);
            foreach (var vertex in vertices)
            {
                var channels = Field(vertex, "m_Channels"); var pairs = Items(channels, "m_Channels");
                Require(Number(channels, "m_SourceMap") == 25 && pairs.Count == 3
                    && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 3, 4 }[i] && Number(p, "target") == new[] { 0, 3, 5 }[i]).All(v => v),
                    "Unqualified Trail2 mesh channel metadata");
                RequireGroups(vertex, name, new[] { "UnityPerDraw", "UnityPerFrame" }, new[] { 176, 368 });
            }
            for (int variant = 0; variant < fragments.Length; variant++)
            {
                var fragment = fragments[variant]; var channels = Field(fragment, "m_Channels");
                Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0,
                    "Unqualified Trail2 fragment channel metadata");
                RequireGroups(fragment, name, new[] { "$Globals", "UnityPerCamera" }, new[] { 160, 144 });
                var groups = Items(fragment, "m_ConstantBuffers");
                var fields = new List<Tuple<string, int, int>> { Tuple.Create("_Glow", 32, 1), Tuple.Create("_AlphaTex_ST", 48, 4),
                    Tuple.Create("_DistortionSpeed", 64, 2), Tuple.Create("_Displacement_ST", 80, 4), Tuple.Create("_DistortionIntensity", 96, 1),
                    Tuple.Create("_FadeMask_ST", 112, 4) };
                if (variant == 0) { fields.Add(Tuple.Create("_Color", 128, 4)); fields.Add(Tuple.Create("_Colorintnesitirtry", 144, 1)); }
                fields.Add(Tuple.Create("_Vibrancysetnegativeforblackfire", 152, 1));
                RequireVectors(groups[0], name, fields.ToArray()); RequireVectors(groups[1], name, new[] { Tuple.Create("_Time", 0, 4) });
                var textures = Items(fragment, "m_TextureParams"); var textureNames = new[] { "_Displacement", "_AlphaTex", "_FadeMask" };
                Require(textures.Count == textureNames.Length, "Unqualified Trail2 texture cohort");
                for (int i = 0; i < textures.Count; i++)
                    Require(name(Number(textures[i], "m_NameIndex")) == textureNames[i] && Number(textures[i], "m_Index") == i
                        && Number(textures[i], "m_SamplerIndex") == new[] { 1, 0, 2 }[i] && Number(textures[i], "m_Dim") == 2
                        && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified Trail2 texture/sampler layout");
            }
        }

        private static void RequireGroups(AssetTypeValueField record, Func<long, string> name, string[] names, int[] sizes)
        {
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified Trail2 group cohort");
            for (int i = 0; i < names.Length; i++)
                Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                    && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i,
                    "Unqualified Trail2 native/material group layout");
        }

        private static void RequireVectors(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] fields)
        {
            var actual = Items(group, "m_VectorParams");
            Require(actual.Count == fields.Length && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0,
                "Unqualified Trail2 vector cohort");
            for (int i = 0; i < fields.Length; i++)
                Require(name(Number(actual[i], "m_NameIndex")) == fields[i].Item1 && Number(actual[i], "m_Index") == fields[i].Item2
                    && Number(actual[i], "m_Dim") == fields[i].Item3 && Number(actual[i], "m_Type") == 0 && Number(actual[i], "m_ArraySize") == 0,
                    "Unqualified Trail2 Float32 field: " + fields[i].Item1);
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex, bool useVertexColor)
        {
            var inputs = report.OriginalInputs;
            Require(!report.UsesFragmentDiscard && !report.WritesFragmentDepth && inputs != null && inputs.Count == 3,
                "Unqualified Trail2 stage/input cohort");
            string[] names = vertex ? new[] { "POSITION", "COLOR", "TEXCOORD" } : new[] { "SV_POSITION", "TEXCOORD", "COLOR" };
            int[] masks = vertex ? new[] { 7, 15, 3 } : new[] { 0, 3, useVertexColor ? 7 : 0 };
            for (int i = 0; i < inputs.Count; i++)
                Require(inputs[i].Semantic.Equals(names[i], StringComparison.OrdinalIgnoreCase) && inputs[i].Register == i
                    && inputs[i].SemanticIndex == (!vertex && i == 1 ? 1 : 0) && inputs[i].ComponentType == 3
                    && inputs[i].SystemValue == (!vertex && i == 0 ? 1 : 0) && inputs[i].SignatureMask == 15
                    && inputs[i].UsedMask == masks[i] && inputs[i].DeclaredMask == masks[i] && inputs[i].ConsumedMask == masks[i],
                    "Unqualified Trail2 consumed input: " + names[i]);
        }

        private sealed class Output
        {
            internal string Name;
            internal uint Index, System, Type, Register;
            internal int Mask, Unwritten;
        }

        private static Output[] Outputs(byte[] program)
        {
            RequireProgram(D3D11ProgramValidator.Validate(program).RejectionKind, "Invalid Trail2 signature proof input");
            for (int i = 0; i < BitConverter.ToUInt32(program, 28); i++)
            {
                int at = checked((int)BitConverter.ToUInt32(program, 32 + 4 * i));
                if (Encoding.ASCII.GetString(program, at, 4) != "OSGN") continue;
                int data = at + 8; var entries = new List<Output>();
                for (int n = 0; n < BitConverter.ToUInt32(program, data); n++)
                {
                    int row = data + 8 + 24 * n, text = data + checked((int)BitConverter.ToUInt32(program, row)), end = text;
                    while (program[end] != 0) end++;
                    entries.Add(new Output { Name = Encoding.ASCII.GetString(program, text, end - text), Index = BitConverter.ToUInt32(program, row + 4),
                        System = BitConverter.ToUInt32(program, row + 8), Type = BitConverter.ToUInt32(program, row + 12), Register = BitConverter.ToUInt32(program, row + 16),
                        Mask = program[row + 20], Unwritten = program[row + 21] });
                }
                return entries.ToArray();
            }
            Require(false, "Missing Trail2 output signature"); return null;
        }

        internal static void RequirePair(byte[] originalVertex, StageConversionResult vertex, StageConversionResult fragment)
        {
            var source = Outputs(originalVertex); var output = Outputs(vertex.Program);
            Require(source.Length == 3 && output.Length == 4, "Unqualified Trail2 output signature cohort");
            string[] semantics = { "SV_POSITION", "TEXCOORD", "COLOR" };
            for (int i = 0; i < source.Length; i++)
            {
                var original = source[i]; var added = output[i];
                Require(original.Name.Equals(semantics[i], StringComparison.OrdinalIgnoreCase) && original.Index == (i == 1 ? 1 : 0)
                    && original.System == (i == 0 ? 1 : 0) && original.Type == 3 && original.Register == i && original.Mask == 15 && original.Unwritten == 0
                    && original.Name == added.Name && original.Index == added.Index && original.System == added.System && original.Type == added.Type
                    && original.Register == added.Register && original.Mask == added.Mask && original.Unwritten == added.Unwritten,
                    "Trail2 original UV/color/clip producer changed or differs from the qualified interface");
            }
            foreach (var input in fragment.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
            {
                var producer = source.Single(s => s.Name.Equals(input.Semantic, StringComparison.OrdinalIgnoreCase) && s.Index == input.SemanticIndex);
                Require(producer.System == input.SystemValue && producer.Type == input.ComponentType
                    && (input.ConsumedMask & ~producer.Mask) == 0 && (input.ConsumedMask & producer.Unwritten) == 0,
                    "Trail2 consumed input has no original matching vertex producer");
            }
        }

        internal static ShaderRuntimeRequirement Requirement() => new ShaderRuntimeRequirement("MonoToSpiTrail2Inputs", "UnityPerCamera",
            "UNFULFILLED original 2019.3.2f1 Trail2 animated inputs and selection. Preserve PS cb1 UnityPerCamera/144, Float32 _Time vec4 at byte 0, every original word/padding and native producer frame, time-scale, pause, update and lifetime conventions. Both eyes require the same original-frame time; no material override, reconstructed clock, defaults or replacement provider. Preserve VS cb0 UnityPerDraw/176 ObjectToWorld at byte 0, every unread bit/padding and same-eye VP in cb1 UnityStereoViewBuffer/1056 at byte 512 with 64-byte eye stride. Retain both original local selectors [] and [_USEVERTEXCOLOR_ON] and their exact paired stages. VS consumes POSITION.xyz/COLOR.xyzw/TEXCOORD0.xy at registers 0/1/2 with source mappings (0->0,3->3,4->5); PS always consumes TEXCOORD1.xy, while COLOR.rgb is consumed only by the vertex-color selector. Preserve all thirteen properties including HDR _Color and hidden _texcoord, three original Texture2D/sampler bindings, generated ST values, original color/vertex-color selection, UV distortion, time, sample, brightness/vibrancy arithmetic and source links. Retain SrcAlpha/OneMinusSrcAlpha blend, CullOff, ZWriteOff, LEqual, ForwardBase, RenderTypeOpaque and PreviewTypePlane with original ordering/attachments. Native value/input producers, variant selection, paired instance parity, layer delivery and runtime admission remain unfulfilled.", 0, 0);

        internal static ShaderRuntimeRequirement InstancingRequirement() => new ShaderRuntimeRequirement("MonoToSpiTrail2InstancingCapability", "m_HasInstancingVariant",
            "UNFULFILLED original shader capability and selection obligation. Preserve m_HasInstancingVariant=true exactly. Qualification covers only the complete retained two static MONO VS/PS selector pairs, with no procedural flag, instancing keywords, draw-generated source inputs or object-instance buffer reads. The original flag does not prove an executable object-instancing variant or native delivery. Do not synthesize missing variants, alter the capability flag, infer object-instancing support from the SPI eye/layer rewrite, enable it through a generic native provider, or admit runtime registration. Original capability meaning and source-equivalent selection remain unfulfilled.", 0, 0);
    }
}
