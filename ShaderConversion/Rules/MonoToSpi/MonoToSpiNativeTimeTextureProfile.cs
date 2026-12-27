using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // These two authored cohorts preserve a vertex COLOR producer independently
    // from fragment COLOR consumption. Older native-time cohorts remain separate.
    internal static class MonoToSpiNativeTimeTextureProfile
    {
        internal sealed class Family
        {
            internal readonly Tuple<string, int, int>[] Properties, Fields;
            internal readonly string[] Textures, Attributes;
            internal readonly int[] Samplers, Masks;
            internal readonly bool VertexColor;
            internal int Lod => VertexColor ? 100 : 0;
            internal Family(Tuple<string, int, int>[] properties, string[] attributes,
                Tuple<string, int, int>[] fields, int[] masks, string[] textures, int[] samplers, bool vertexColor)
            {
                Properties = properties; Attributes = attributes; Fields = fields; Masks = masks;
                Textures = textures; Samplers = samplers; VertexColor = vertexColor;
            }
        }
        private static Tuple<string, int, int> P(string name, int type) => Tuple.Create(name, type, 0);
        private static Tuple<string, int, int> F(string name, int offset, int dimension) => Tuple.Create(name, offset, dimension);
        private static readonly Family[] Families = {
            new Family(new[] { P("_Color", 0), P("_CustomColors", 2), P("_UseVertexColorifusingfortrail", 2),
                    P("_Alphatexture", 4), P("_Dispacement", 4), P("_FadeMask", 4), P("_DisplacementSpeed", 1),
                    P("_AlphatexOffset", 1), P("_AlphatexTiling", 1), P("_DisplacementIntensity", 2),
                    P("_Colorbrightness", 2), P("_Colorintensity", 3), P("_glow", 3), P("_AlphatexSpeed", 1) },
                new[] { "", "Toggle(_CUSTOMCOLORS_ON)", "Toggle(_USEVERTEXCOLORIFUSINGFORTRAIL_ON)",
                    "", "", "", "", "", "", "", "", "", "", "" },
                new[] { F("_Color", 32, 4), F("_AlphatexSpeed", 48, 2), F("_AlphatexTiling", 56, 2),
                    F("_AlphatexOffset", 64, 2), F("_DisplacementSpeed", 72, 2), F("_Dispacement_ST", 80, 4),
                    F("_DisplacementIntensity", 96, 1), F("_Colorbrightness", 100, 1), F("_Colorintensity", 104, 1),
                    F("_glow", 108, 1), F("_FadeMask_ST", 112, 4) },
                new[] { 0, 0, 15, 15, 15, 15, 15, 15 },
                new[] { "_Dispacement", "_Alphatexture", "_FadeMask" }, new[] { 1, 0, 2 }, true),
            new Family(new[] { P("_CullMode", 2), P("_Transparency", 2), P("_Color", 0), P("_CustomColors", 2),
                    P("_Brightness", 3), P("_Glow", 3), P("_MainTexture", 4), P("_MainSpeed", 1),
                    P("_SecondaryTexture", 4), P("_SecondarySpeed", 1) },
                new[] { "Enum(Off,0,Front,1,Back,2)", "Toggle", "Space(10)", "Toggle(_CUSTOMCOLORS_ON)",
                    "PowerSlider(3.0)", "", "Header(Main Texture Controls)", "", "Header(Secondary Texture Controls)", "" },
                new[] { F("_Color", 48, 4), F("_MainTexture_ST", 64, 4), F("_MainSpeed", 80, 2),
                    F("_SecondaryTexture_ST", 96, 4), F("_SecondarySpeed", 112, 2), F("_Brightness", 120, 1), F("_Glow", 124, 1) },
                new[] { 0, 0, 0, 15, 15, 3, 15, 15 },
                new[] { "_MainTexture", "_SecondaryTexture" }, new[] { 0, 1 }, false)
        };

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count == 2 && pixels.Count == 2 && pixels.All(r => {
                var groups = Items(r, "m_ConstantBuffers");
                return groups.Count == 2 && name(Number(groups[0], "m_NameIndex")) == "$Globals"
                    && Number(groups[0], "m_Size") == 128 && Items(groups[0], "m_VectorParams").Any(f =>
                        new[] { "_AlphatexSpeed", "_SecondarySpeed" }.Contains(name(Number(f, "m_NameIndex"))));
            });
        }

        internal static QualifiedOwner RequireOwner(AssetTypeValueField tree, string version, AssetTypeValueField pass,
            AssetTypeValueField[] vertices, AssetTypeValueField[] pixels, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, IReadOnlyList<byte[]> originalPrograms)
        {
            Require(version == "2019.3.15f1" && originalPrograms.Count == 4, "Unqualified native-time texture source version/program count");
            var family = Families.SingleOrDefault(f => MatchProperties(f, properties));
            Require(family != null, "Unqualified original native-time texture material cohort");
            var owner = new QualifiedOwner(family);
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1
                && Items(tree, "m_Dependencies").Count == 0 && Items(form, "m_Dependencies").Count == 0
                && Text(form, "m_FallbackName") == "", "Unqualified native-time texture source/backend/dependency cohort");
            Require(Number(subshaders[0], "m_LOD") == family.Lod && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified native-time texture pass/capability cohort");
            Require(vertices.Length == 2 && pixels.Length == 2,
                "Incomplete native-time texture stage selector cohort");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unqualified native-time texture executable stage");
            string[] subTags = family.VertexColor ? new[] { "PreviewType", "Plane", "RenderType", "Opaque" }
                : new[] { "QUEUE", "Transparent", "RenderType", "Opaque" };
            string[] passTags = new[] { "LIGHTMODE", "FORWARDBASE" }.Concat(subTags).ToArray();
            Require(Items(Field(pass, "m_Tags"), "tags").Count == 0, "Unqualified native-time texture pass tags");
            RequireTags(Field(subshaders[0], "m_Tags"), subTags);
            RequireTags(Field(Field(pass, "m_State"), "m_Tags"), passTags);
            RequireState(Field(pass, "m_State"), family);
            for (int i = 0; i < 2; i++)
                foreach (bool vertex in new[] { true, false })
                {
                    var record = (vertex ? vertices : pixels)[i];
                    string[] keys = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                    Require(Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                        && Number(record, "m_BlobIndex") == (vertex ? i : 2 + i),
                        "Unqualified native-time texture selectors/model/tier/program order");
                    if (vertex) RequireVertex(record, name, family.VertexColor); else owner.PixelPlan(record, name);
                }
            for (int i = 0; i < 2; i++)
            {
                var originalVertex = UnityProgram.Parse(originalPrograms[i]);
                var originalPixel = UnityProgram.Parse(originalPrograms[2 + i]);
                string[] keys = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                Require(originalVertex.Version == 201806140 && originalPixel.Version == 201806140
                    && originalVertex.ProgramType == 15 && originalPixel.ProgramType == 17
                    && originalVertex.Keywords.SequenceEqual(keys) && originalPixel.Keywords.SequenceEqual(keys)
                    && originalVertex.LocalKeywords.Length == 0 && originalPixel.LocalKeywords.Length == 0,
                    "Unqualified native-time texture envelope version");
                var proof = D3D11MonoToSpiRetargeter.ValidateNativeTimeTextureSource(originalVertex.Dxbc, originalPixel.Dxbc,
                    owner.VertexPlan(vertices[i], name));
                RequireProgram(proof.RejectionKind, string.Join("; ", proof.Diagnostics));
            }
            return owner;
        }

        private static bool MatchProperties(Family family, Dictionary<string, AssetTypeValueField> properties)
            => properties.Count == family.Properties.Length && properties.Keys.SequenceEqual(family.Properties.Select(f => f.Item1))
                && family.Properties.Select((f, i) => properties.TryGetValue(f.Item1, out var p)
                    && Number(p, "m_Type") == f.Item2 && Number(p, "m_Flags") == 0
                    && Number(Field(p, "m_DefTexture"), "m_TexDim") == (f.Item2 == 4 ? 2 : 1)
                    && Items(p, "m_Attributes").Select(a => a.AsString).SequenceEqual(family.Attributes[i] == ""
                        ? new string[0] : new[] { family.Attributes[i] })).All(v => v);

        private static void RequireTags(AssetTypeValueField field, string[] expected)
        {
            var tags = Items(field, "tags");
            Require(tags.Count * 2 == expected.Length && tags.SelectMany(t => new[] { Text(t, "first"), Text(t, "second") })
                .SequenceEqual(expected), "Unqualified native-time texture ordered tags");
        }

        private static void RequireState(AssetTypeValueField state, Family family)
        {
            Require(!Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1
                && Number(state, "m_LOD") == family.Lod && Text(state, "m_Name") == "Unlit", "Unqualified native-time texture lighting/fog/LOD state");
            foreach (var f in new[] { F("zClip", 1, 0), F("zTest", 4, 0), F("zWrite", 0, 0),
                F("culling", 0, 0), F("offsetFactor", 0, 0),
                F("offsetUnits", 0, 0), F("alphaToMask", 0, 0) })
                RequireValue(Field(state, f.Item1), f.Item2, f.Item1 == "culling" && !family.VertexColor ? "_CullMode" : "<noninit>");
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i); bool first = i == 0;
                foreach (var f in new[] { F("srcBlend", first && family.VertexColor ? 5 : 1, 0),
                    F("destBlend", first && family.VertexColor ? 10 : 0, 0),
                    F("srcBlendAlpha", first && family.VertexColor ? 5 : 1, 0),
                    F("destBlendAlpha", first && family.VertexColor ? 10 : 0, 0),
                    F("blendOp", 0, 0), F("blendOpAlpha", 0, 0), F("colMask", 15, 0) }) RequireValue(Field(blend, f.Item1), f.Item2, first && !family.VertexColor && (f.Item1 == "destBlend" || f.Item1 == "destBlendAlpha") ? "_Transparency" : "<noninit>");
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" })
                    RequireValue(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            RequireValue(Field(state, "stencilReadMask"), 255); RequireValue(Field(state, "stencilWriteMask"), 255);
            RequireValue(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" })
                RequireValue(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor");
            Require(Text(fog, "name") == "unity_FogColor", "Unqualified native-time texture fog color binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) RequireValue(Field(fog, component), 0);
        }

        private static void RequireValue(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name,
                "Unqualified native-time texture state: " + field.FieldName);

        private static void NoLoose(AssetTypeValueField record)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported native-time texture loose/structured binding");
        }

        private static List<AssetTypeValueField> RequireGroups(AssetTypeValueField record, Func<long, string> name, string[] names, int[] sizes)
        {
            NoLoose(record); var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified native-time texture group count");
            for (int i = 0; i < groups.Count; i++)
                Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                    && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(groups[i], "m_StructParams").Count == 0, "Unqualified native-time texture original group/binding");
            return groups;
        }

        private static void RequireFields(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] expected, bool matrix = false)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified native-time texture field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3 && Number(fields[i], "m_Type") == 0
                    && Number(fields[i], "m_ArraySize") == 0, "Unqualified native-time texture Float32 field: " + expected[i].Item1);
        }

        private static void RequireChannels(AssetTypeValueField record, bool vertex, bool color)
        {
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = !vertex ? new int[0] : color ? new[] { 0, 3, 4 } : new[] { 0, 4 };
            int[] targets = !vertex ? new int[0] : color ? new[] { 0, 3, 5 } : new[] { 0, 5 };
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(v => v),
                "Unqualified native-time texture mesh channel metadata");
        }

        private static void RequireVertex(AssetTypeValueField record, Func<long, string> name, bool color)
        {
            var groups = RequireGroups(record, name, new[] { "UnityPerDraw", "UnityPerFrame" }, new[] { 176, 368 });
            RequireFields(groups[0], name, new[] { F("unity_ObjectToWorld", 0, 4) }, true);
            RequireFields(groups[1], name, new[] { F("unity_MatrixVP", 272, 4) }, true);
            Require(Items(record, "m_TextureParams").Count == 0, "Native-time texture vertex resources are unqualified");
            RequireChannels(record, true, color);
        }

        internal sealed class QualifiedOwner
        {
            private readonly Family family;
            internal QualifiedOwner(Family family) { this.family = family; }

            internal ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            {
                var groups = RequireGroups(record, name, new[] { "$Globals", "UnityPerCamera" }, new[] { 128, 144 });
                RequireFields(groups[0], name, family.Fields); RequireFields(groups[1], name, new[] { F("_Time", 0, 4) });
                RequireChannels(record, false, false);
                var textures = Items(record, "m_TextureParams");
                Require(textures.Count == family.Textures.Length, "Unqualified native-time texture resource count");
                for (int i = 0; i < textures.Count; i++)
                    Require(name(Number(textures[i], "m_NameIndex")) == family.Textures[i] && Number(textures[i], "m_Index") == i
                        && Number(textures[i], "m_SamplerIndex") == family.Samplers[i] && Number(textures[i], "m_Dim") == 2
                        && !Field(textures[i], "m_MultiSampled").AsBool, "Unqualified native-time texture ordinary Texture2D/sampler");
                return new ProgramRetargetingPlan(0, new[] { new ConstantBufferSlot(0, 128 / 16, family.Masks),
                    new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }) },
                    family.Textures.Select((t, i) => new TextureSlot(i, 3)), family.Samplers,
                    new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            }

            internal MonoToSpiNativeTimeTexturePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            {
                RequireVertex(record, name, family.VertexColor);
                return new MonoToSpiNativeTimeTexturePlan(new[] {
                    new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(r => r < 4 ? 15 : 0)),
                    new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(r => r >= 17 && r <= 20 ? 15 : 0))
                }, family.VertexColor);
            }

            internal void RequireInputs(StageConversionReport report, bool vertex)
            {
                var inputs = report.OriginalInputs;
                string[] semantics = vertex ? new[] { "POSITION", "COLOR", "TEXCOORD" }
                    : family.VertexColor ? new[] { "SV_POSITION", "COLOR", "TEXCOORD" } : new[] { "SV_POSITION", "TEXCOORD" };
                int[] masks = vertex ? new[] { 7, family.VertexColor ? 15 : 0, 3 }
                    : family.VertexColor ? new[] { 0, 0, 3 } : new[] { 0, 3 };
                Require(!report.UsesFragmentDiscard && !report.WritesFragmentDepth && inputs != null
                    && inputs.Count == semantics.Length, "Unqualified native-time texture consumed stage interface");
                for (int i = 0; i < inputs.Count; i++)
                {
                    var input = inputs[i];
                    Require(input.Semantic.Equals(semantics[i], StringComparison.OrdinalIgnoreCase)
                        && input.SemanticIndex == (semantics[i] == "TEXCOORD" && !vertex ? 1 : 0)
                        && input.Register == i && input.ComponentType == 3 && input.SystemValue == (!vertex && i == 0 ? 1 : 0)
                        && input.SignatureMask == 15 && input.UsedMask == masks[i] && input.DeclaredMask == masks[i]
                        && input.ConsumedMask == masks[i], "Unqualified native-time texture input: " + semantics[i]);
                }
            }

            internal IReadOnlyList<ShaderRuntimeRequirement> Requirements() => new[] {
                new ShaderRuntimeRequirement("MonoToSpiNativeTimeTextureInputs", "UnityPerCamera",
                    "UNFULFILLED original 2019.3.15f1 native-time/material draw ownership. Preserve original PS cb1 UnityPerCamera/144 with the sole Float32 _Time vec4 at byte0, all 144 stored bytes including unread words/padding, and native frame, time-scale, pause, update and lifetime conventions. The compiled source reads only y; do not reconstruct a clock, override time from material/renderer values, supply defaults, zero unlisted words or bind a replacement/alias. Both eyes require the same original-frame native time after producer update and before this pass. Preserve all authored defaults/overrides, generated texture transforms, complete separate 128-byte material group, ordinary Texture2D identities/dimensions/samplers and original arithmetic. Retain native VS cb0 UnityPerDraw/176 and all its source words/padding; same-eye VP in cb1 UnityStereoViewBuffer/1056 at byte512 with 64-byte eye stride remains an unfulfilled native producer/binding obligation. Preserve consumed position/UV and " + (family.VertexColor ? "the full original vertex COLOR producer, independently of the fragment unused COLOR signature" : "the original unused vertex COLOR signature and fragment interface without COLOR") + ", selector pairs, exact state/tags/ordering, targets and draw lifetime. PS stays byteexact with no invented eye/camera input. Native values, selection, same-eye targets/layer delivery and runtime admission remain unfulfilled.", 0, 0),
                new ShaderRuntimeRequirement("MonoToSpiNativeTimeTextureInstancingCapability", "m_HasInstancingVariant",
                    "UNFULFILLED original capability and variant selection. Preserve m_HasInstancingVariant=true and the complete two original static MONO VS/PS selector pair(s) exactly; no procedural variant, source draw-generated inputs or instance-buffer reads is qualified. The capability flag does not establish executable object instancing or native delivery. Added SPI eye/layer mechanics do not authorize synthesizing missing object variants, changing source flags, generic native registration or runtime admission.", 0, 0)
            };

            internal void RequirePair(byte[] originalVertex, byte[] originalPixel, StageConversionResult vertex, StageConversionResult pixel)
            {
                RequirePreserved(originalPixel.SequenceEqual(pixel.Program) && pixel.Report.EyeInputRegister == -1,
                    "Native-time texture fragment changed or gained an invented eye input");
                var source = ReadProgram(originalVertex); var output = ReadProgram(vertex.Program);
                Require(source.Outputs.Count == (family.VertexColor ? 3 : 2) && output.Outputs.Count == source.Outputs.Count + 1,
                    "Unqualified native-time texture output interface");
                for (int i = 0; i < source.Outputs.Count; i++)
                    Require(source.Outputs[i].Same(output.Outputs[i]), "Native-time texture original vertex output changed");
                foreach (var input in pixel.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
                {
                    var producer = source.Outputs.SingleOrDefault(s => s.Name.Equals(input.Semantic, StringComparison.OrdinalIgnoreCase) && s.Index == input.SemanticIndex);
                    Require(producer != null && producer.System == input.SystemValue && producer.Type == input.ComponentType
                        && (input.ConsumedMask & ~producer.Mask) == 0 && (input.ConsumedMask & producer.Unwritten) == 0
                        && source.Writes.TryGetValue(producer.Register, out var written) && (input.ConsumedMask & ~written) == 0,
                        "Native-time texture consumed varying has no actual original vertex write");
                }
                var layer = output.Outputs.Last();
                Require(layer.Name == "SV_RenderTargetArrayIndex" && layer.Index == 0 && layer.System == 4 && layer.Type == 1
                    && layer.Register == vertex.Report.EyeOutputRegister && layer.Mask == 1 && layer.Unwritten == 14
                    && output.LayerDeclared, "Unqualified native-time texture UInt32 vertex layer delivery");
            }
        }

        private sealed class Output
        {
            internal string Name;
            internal uint Index, System, Type, Register;
            internal int Mask, Unwritten;
            internal bool Same(Output other) => Name == other.Name && Index == other.Index && System == other.System
                && Type == other.Type && Register == other.Register && Mask == other.Mask && Unwritten == other.Unwritten;
        }

        private sealed class Program
        {
            internal readonly List<Output> Outputs = new List<Output>();
            internal readonly Dictionary<uint, int> Writes = new Dictionary<uint, int>();
            internal bool LayerDeclared;
        }

        private static Program ReadProgram(byte[] bytes)
        {
            RequireProgram(D3D11ProgramValidator.Validate(bytes).RejectionKind, "Invalid native-time texture interface proof input");
            var result = new Program();
            for (int i = 0; i < BitConverter.ToUInt32(bytes, 28); i++)
            {
                int at = checked((int)BitConverter.ToUInt32(bytes, 32 + 4 * i)); string tag = Encoding.ASCII.GetString(bytes, at, 4); int data = at + 8;
                if (tag == "OSGN")
                    for (int n = 0; n < BitConverter.ToUInt32(bytes, data); n++)
                    {
                        int row = data + 8 + 24 * n, text = data + checked((int)BitConverter.ToUInt32(bytes, row)), end = text;
                        while (bytes[end] != 0) end++;
                        result.Outputs.Add(new Output { Name = Encoding.ASCII.GetString(bytes, text, end - text), Index = BitConverter.ToUInt32(bytes, row + 4),
                            System = BitConverter.ToUInt32(bytes, row + 8), Type = BitConverter.ToUInt32(bytes, row + 12), Register = BitConverter.ToUInt32(bytes, row + 16),
                            Mask = bytes[row + 20], Unwritten = bytes[row + 21] });
                    }
                else if (tag == "SHDR" || tag == "SHEX")
                {
                    int words = checked((int)BitConverter.ToUInt32(bytes, at + 4)) / 4;
                    for (int n = 2; n < words;)
                    {
                        uint token = BitConverter.ToUInt32(bytes, data + n * 4); int opcode = (int)(token & 2047), length = (int)(token >> 24 & 127);
                        RequireValid(length > 0 && length <= words - n, "Invalid native-time texture instruction span");
                        if (opcode == 103 && length == 4 && (token & 0x00fff800) == 0
                            && (BitConverter.ToUInt32(bytes, data + (n + 1) * 4) & 0xfff) == 0x12
                            && BitConverter.ToUInt32(bytes, data + (n + 3) * 4) == 4) result.LayerDeclared = true;
                        if (opcode == 0 || opcode == 50 || opcode == 54 || opcode == 56)
                        {
                            uint operand = BitConverter.ToUInt32(bytes, data + (n + 1) * 4);
                            if ((operand >> 12 & 255) == 2)
                            {
                                Require((operand & 0xfff0000f) == 0x100002, "Unqualified native-time texture output write operand");
                                uint register = BitConverter.ToUInt32(bytes, data + (n + 2) * 4);
                                result.Writes.TryGetValue(register, out int mask); result.Writes[register] = mask | (int)(operand >> 4 & 15);
                            }
                        }
                        n += length;
                    }
                }
            }
            return result;
        }
    }
}
