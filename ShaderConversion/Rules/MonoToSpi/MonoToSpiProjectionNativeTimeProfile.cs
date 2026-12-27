using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original projection.x produces the screen varying. It remains native and
    // separate from the per-eye VP mapping and the fragment's native time.
    internal static class MonoToSpiProjectionNativeTimeProfile
    {
        private static Tuple<string, int, int> P(string name, int type) => Tuple.Create(name, type, 0);
        private static Tuple<string, int, int> F(string name, int offset, int dimension) => Tuple.Create(name, offset, dimension);
        private static readonly Tuple<string, int, int>[] Properties = {
            P("_CustomColors", 2), P("_Color", 0), P("_RemapGlow", 2), P("_Brightness", 2), P("_Screenspace", 2),
            P("_MainTexture", 4), P("_TextureMovement", 1), P("_Glow", 3), P("_AlphaCutout", 3) };
        private static readonly Tuple<string, int, int>[] PixelFields = {
            F("_AlphaCutout", 32, 1), F("_TextureMovement", 36, 2), F("_Screenspace", 44, 1), F("_MainTexture_ST", 48, 4),
            F("_Color", 64, 4), F("_RemapGlow", 80, 1), F("_Brightness", 84, 1), F("_Glow", 88, 1) };

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            if (vertices.Count != 2 || pixels.Count != 2
                || !vertices.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 15)
                || !pixels.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 17)) return false;
            return vertices.All(r => {
                var groups = Items(r, "m_ConstantBuffers");
                if (groups.Count != 3 || !groups.Select(g => name(Number(g, "m_NameIndex")))
                    .SequenceEqual(new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" })
                    || !groups.Select(g => Number(g, "m_Size")).SequenceEqual(new[] { 144L, 176L, 368L })) return false;
                var fields = Items(groups[0], "m_VectorParams");
                return fields.Count == 1 && name(Number(fields[0], "m_NameIndex")) == "_ProjectionParams";
            }) && pixels.All(r => {
                var groups = Items(r, "m_ConstantBuffers");
                if (groups.Count != 2 || name(Number(groups[0], "m_NameIndex")) != "$Globals"
                    || Number(groups[0], "m_Size") != 96 || name(Number(groups[1], "m_NameIndex")) != "UnityPerCamera"
                    || Number(groups[1], "m_Size") != 144) return false;
                var fields = Items(groups[1], "m_VectorParams");
                return fields.Count == 1 && name(Number(fields[0], "m_NameIndex")) == "_Time";
            });
        }

        internal static QualifiedOwner RequireOwner(AssetTypeValueField tree, string version, AssetTypeValueField pass,
            AssetTypeValueField[] vertices, AssetTypeValueField[] pixels, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && properties.Count == Properties.Length && Properties.All(f =>
                properties.TryGetValue(f.Item1, out var property) && Number(property, "m_Type") == f.Item2
                    && Number(property, "m_Flags") == 0 && Number(Field(property, "m_DefTexture"), "m_TexDim") == (f.Item2 == 4 ? 2 : 1)),
                "Unqualified original projection/native-time material/source cohort");
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1
                && Items(tree, "m_Dependencies").Count == 0 && Items(form, "m_Dependencies").Count == 0
                && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0 && Text(form, "m_FallbackName") == "",
                "Unqualified projection/native-time source/backend/dependency cohort");
            Require(Number(subshaders[0], "m_LOD") == 100 && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified projection/native-time pass/capability cohort");
            Require(vertices.Length == 2 && pixels.Length == 2, "Incomplete projection/native-time local selector cohort");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unqualified projection/native-time executable stage");
            RequireTags(Field(subshaders[0], "m_Tags"), new[] { "RenderType", "Opaque" });
            RequireTags(Field(Field(pass, "m_State"), "m_Tags"), new[] { "LIGHTMODE", "FORWARDBASE", "RenderType", "Opaque" });
            RequireTags(Field(pass, "m_Tags"), new string[0]);
            RequireState(Field(pass, "m_State"));
            var owner = new QualifiedOwner();
            for (int i = 0; i < 2; i++)
                foreach (bool vertex in new[] { true, false })
                {
                    var record = (vertex ? vertices : pixels)[i];
                    string[] keys = i == 0 ? new string[0] : new[] { "_CustomColors" };
                    Require(Items(record, "m_GlobalKeywordIndices").Count == 0
                        && Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                        && Number(record, "m_ShaderRequirements") == 227 && Number(record, "m_BlobIndex") == (vertex ? i : 2 + i),
                        "Unqualified projection/native-time local selectors/model/tier/program order");
                    if (vertex) RequireVertex(record, name); else owner.PixelPlan(record, name);
                }
            return owner;
        }

        private static void RequireTags(AssetTypeValueField field, string[] expected)
        {
            var tags = Items(field, "tags");
            Require(tags.Count * 2 == expected.Length && tags.SelectMany(t => new[] { Text(t, "first"), Text(t, "second") })
                .SequenceEqual(expected), "Unqualified projection/native-time ordered tags");
        }

        private static void RequireState(AssetTypeValueField state)
        {
            Require(!Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool && Number(state, "fogMode") == -1
                && Number(state, "m_LOD") == 100, "Unqualified projection/native-time lighting/fog/LOD state");
            foreach (var f in new[] { F("zClip", 1, 0), F("zTest", 4, 0), F("zWrite", 1, 0),
                F("culling", 2, 0), F("offsetFactor", 0, 0),
                F("offsetUnits", 0, 0), F("alphaToMask", 0, 0) })
                RequireValue(Field(state, f.Item1), f.Item2, "<noninit>");
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i);
                foreach (var f in new[] { F("srcBlend", 1, 0),
                    F("destBlend", 0, 0),
                    F("srcBlendAlpha", 1, 0),
                    F("destBlendAlpha", 0, 0),
                    F("blendOp", 0, 0), F("blendOpAlpha", 0, 0), F("colMask", 15, 0) }) RequireValue(Field(blend, f.Item1), f.Item2);
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" })
                    RequireValue(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            RequireValue(Field(state, "stencilReadMask"), 255); RequireValue(Field(state, "stencilWriteMask"), 255);
            RequireValue(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" })
                RequireValue(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor");
            Require(Text(fog, "name") == "unity_FogColor", "Unqualified projection/native-time fog color binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) RequireValue(Field(fog, component), 0);
        }

        private static void RequireValue(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name,
                "Unqualified projection/native-time state: " + field.FieldName);

        private static void NoLoose(AssetTypeValueField record)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported projection/native-time loose/structured binding");
        }

        private static List<AssetTypeValueField> RequireGroups(AssetTypeValueField record, Func<long, string> name, string[] names, int[] sizes)
        {
            NoLoose(record); var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == names.Length && bindings.Count == names.Length, "Unqualified projection/native-time group count");
            for (int i = 0; i < groups.Count; i++)
                Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                    && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i
                    && Items(groups[i], "m_StructParams").Count == 0, "Unqualified projection/native-time original group/binding");
            return groups;
        }

        private static void RequireFields(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] expected, bool matrix = false)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified projection/native-time field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3 && Number(fields[i], "m_Type") == 0
                    && Number(fields[i], "m_ArraySize") == 0, "Unqualified projection/native-time Float32 field: " + expected[i].Item1);
        }

        private static void RequireChannels(AssetTypeValueField record, bool vertex, bool color)
        {
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = !vertex ? new int[0] : color ? new[] { 0, 3, 4 } : new[] { 0, 4 };
            int[] targets = !vertex ? new int[0] : color ? new[] { 0, 3, 5 } : new[] { 0, 5 };
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(v => v),
                "Unqualified projection/native-time mesh channel metadata");
        }

        private static void RequireVertex(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = RequireGroups(record, name, new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" }, new[] { 144, 176, 368 });
            RequireFields(groups[0], name, new[] { F("_ProjectionParams", 80, 4) });
            RequireFields(groups[1], name, new[] { F("unity_ObjectToWorld", 0, 4) }, true);
            RequireFields(groups[2], name, new[] { F("unity_MatrixVP", 272, 4) }, true);
            Require(Items(record, "m_TextureParams").Count == 0, "Projection/native-time vertex resources are unqualified");
            RequireChannels(record, true, true);
        }

        internal sealed class QualifiedOwner
        {
            internal MonoToSpiProjectionNativeTimePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            {
                RequireVertex(record, name);
                return new MonoToSpiProjectionNativeTimePlan(new[] {
                    new ConstantBufferSlot(0, 9, new[] { 0, 0, 0, 0, 0, 1, 0, 0, 0 }),
                    new ConstantBufferSlot(1, 11, new[] { 15, 15, 15, 15, 0, 0, 0, 0, 0, 0, 0 }),
                    new ConstantBufferSlot(2, 23, Enumerable.Range(0, 23).Select(r => r >= 17 && r <= 20 ? 15 : 0)) });
            }

            internal ProgramRetargetingPlan PixelPlan(AssetTypeValueField record, Func<long, string> name)
            {
                var groups = RequireGroups(record, name, new[] { "$Globals", "UnityPerCamera" }, new[] { 96, 144 });
                RequireFields(groups[0], name, PixelFields); RequireFields(groups[1], name, new[] { F("_Time", 0, 4) });
                RequireChannels(record, false, false);
                var textures = Items(record, "m_TextureParams");
                Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == "_MainTexture"
                    && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                    && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                    "Unqualified projection/native-time ordinary Texture2D/sampler");
                return new ProgramRetargetingPlan(0, new[] {
                    new ConstantBufferSlot(0, 6, new[] { 0, 0, 15, 15, 15, 7 }),
                    new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }) },
                    new[] { new TextureSlot(0, 3) }, new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0]);
            }

            internal void RequireInputs(StageConversionReport report, bool vertex)
            {
                var inputs = report.OriginalInputs;
                Require(report.UsesFragmentDiscard == !vertex && !report.WritesFragmentDepth && inputs != null
                    && inputs.Count == (vertex ? 3 : 4), "Unqualified projection/native-time consumed stage interface/cutout");
                for (int i = 0; i < inputs.Count; i++)
                {
                    string semantic = i == 0 ? vertex ? "POSITION" : "SV_POSITION" : i == 1 ? "COLOR" : "TEXCOORD";
                    int mask = i == 0 ? vertex ? 7 : 0 : i == 1 ? 15 : i == 3 ? 11 : 3;
                    var input = inputs[i];
                    Require(input.Semantic.Equals(semantic, StringComparison.OrdinalIgnoreCase)
                        && input.SemanticIndex == (semantic == "TEXCOORD" && !vertex ? i - 1 : 0) && input.Register == i
                        && input.ComponentType == 3 && input.SystemValue == (!vertex && i == 0 ? 1 : 0)
                        && input.SignatureMask == 15 && input.UsedMask == mask && input.DeclaredMask == mask && input.ConsumedMask == mask,
                        "Unqualified projection/native-time input: " + semantic);
                }
            }

            internal IReadOnlyList<ShaderRuntimeRequirement> Requirements() => new[] {
                new ShaderRuntimeRequirement("MonoToSpiProjectionNativeTimeInputs", "UnityPerCamera",
                    "UNFULFILLED original 2019.3.2f1 projection/native-time/material draw ownership. Preserve original VS cb0 UnityPerCamera/144 with sole Float32 _ProjectionParams vec4 at byte80, and separate original PS cb1 UnityPerCamera/144 with sole Float32 _Time vec4 at byte0. Preserve all144 stored bytes of each original group, including unread components/words/padding. VS reads only projection.x to orient the original screen varying; retain exact original projection orientation, target conventions and both-eye agreement for this unchanged scalar. PS reads only time.y; retain exact original-frame, time-scale, pause, producer update and lifetime conventions, with both eyes receiving the same original-frame native time before this pass. Do not reconstruct projection/time, override them from material/renderer values, supply defaults, zero unlisted words, alias or bind replacement providers. Preserve all authored defaults/overrides, generated texture transform, complete separate PS Globals/96 material group, ordinary Texture2D t0/s0 identity/dimension and original arithmetic, including COLOR RGBA, UV, clip-derived screen xyw and alpha cutout/discard. Retain VS cb1 UnityPerDraw/176 and all original words/padding; same-eye VP in cb2 UnityStereoViewBuffer/1056 at byte512 with64-byte eye stride remains an unfulfilled native producer/binding obligation. Preserve exact target/viewport/depth, selectors/state/tags/order and draw lifetime. PS stays byteexact with no invented eye input. Native values, screen varying/source-eye/destination correspondence, OPTIONS3 layer delivery and runtime admission remain unfulfilled.", 0, 0),
                new ShaderRuntimeRequirement("MonoToSpiProjectionNativeTimeInstancingCapability", "m_HasInstancingVariant",
                    "UNFULFILLED original capability and variant selection. Preserve m_HasInstancingVariant=true and both original static MONO VS/PS local-selector pairs exactly. No procedural variant, source draw-generated input or instance-buffer read is qualified. The capability flag does not establish executable object instancing or native delivery. Added SPI eye/layer mechanics do not authorize synthesizing missing object variants, changing source flags, generic native registration or runtime admission.", 0, 0)
            };

            internal void RequirePair(byte[] originalVertex, byte[] originalPixel, StageConversionResult vertex, StageConversionResult pixel)
            {
                RequirePreserved(originalPixel.SequenceEqual(pixel.Program) && pixel.Report.EyeInputRegister == -1,
                    "Projection/native-time fragment changed or gained an invented eye input");
                var source = ReadProgram(originalVertex); var output = ReadProgram(vertex.Program);
                string[] names = { "SV_POSITION", "COLOR", "TEXCOORD", "TEXCOORD" };
                Require(source.Outputs.Count == 4 && output.Outputs.Count == 5, "Unqualified projection/native-time output interface");
                for (int i = 0; i < 4; i++)
                {
                    var producer = source.Outputs[i];
                    Require(producer.Name.Equals(names[i], StringComparison.OrdinalIgnoreCase) && producer.Index == (i < 2 ? 0 : i - 1)
                        && producer.System == (i == 0 ? 1 : 0) && producer.Type == 3 && producer.Register == i
                        && producer.Mask == 15 && producer.Unwritten == 0
                        && source.Writes.TryGetValue(producer.Register, out var written) && written == 15
                        && producer.Same(output.Outputs[i]), "Projection/native-time original complete vertex output changed or lacks actual writes");
                }
                foreach (var input in pixel.Report.OriginalInputs.Where(i => i.ConsumedMask != 0))
                {
                    var producer = source.Outputs.SingleOrDefault(s => s.Name.Equals(input.Semantic, StringComparison.OrdinalIgnoreCase) && s.Index == input.SemanticIndex);
                    Require(producer != null && producer.System == input.SystemValue && producer.Type == input.ComponentType
                        && (input.ConsumedMask & ~producer.Mask) == 0 && (input.ConsumedMask & producer.Unwritten) == 0
                        && source.Writes.TryGetValue(producer.Register, out var written) && (input.ConsumedMask & ~written) == 0,
                        "Projection/native-time consumed varying has no actual original vertex write");
                }
                var layer = output.Outputs.Last();
                Require(layer.Name == "SV_RenderTargetArrayIndex" && layer.Index == 0 && layer.System == 4 && layer.Type == 1
                    && layer.Register == vertex.Report.EyeOutputRegister && layer.Mask == 1 && layer.Unwritten == 14
                    && output.LayerDeclared, "Unqualified projection/native-time UInt32 vertex layer delivery");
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
            RequireProgram(D3D11ProgramValidator.Validate(bytes).RejectionKind, "Invalid projection/native-time interface proof input");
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
                        RequireValid(length > 0 && length <= words - n, "Invalid projection/native-time instruction span");
                        if (opcode == 103 && length == 4 && (token & 0x00fff800) == 0
                            && (BitConverter.ToUInt32(bytes, data + (n + 1) * 4) & 0xfff) == 0x12
                            && BitConverter.ToUInt32(bytes, data + (n + 3) * 4) == 4) result.LayerDeclared = true;
                        if (opcode == 0 || opcode == 50 || opcode == 54 || opcode == 56)
                        {
                            uint operand = BitConverter.ToUInt32(bytes, data + (n + 1) * 4);
                            if ((operand >> 12 & 255) == 2)
                            {
                                Require((operand & 0xfff0000f) == 0x100002, "Unqualified projection/native-time output write operand");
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
