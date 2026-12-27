using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiAdvancedFresnelProfile
    {
        internal const string VertexFeature = "VERTEXLIGHT_ON";
        private static Tuple<string, int, int> F(string name, int offset, int dimension) => Tuple.Create(name, offset, dimension);
        private static readonly Tuple<string, int, int>[] Properties = {
            F("_CustomColors", 2, 0), F("_Color", 0, 0), F("_Glow", 2, 0), F("_Colorintesity", 2, 0),
            F("_FresnelSize", 3, 0), F("_Strength", 3, 0), F("_Texture2", 4, 0), F("_Texture2soeed", 1, 0),
            F("_Texture1", 4, 0), F("_screenpos", 2, 0), F("_Texture1speed", 1, 0), F("_NormalMap", 4, 0),
            F("_Intensity", 2, 1), F("_node_1992", 1, 0), F("_gay", 2, 0), F("_gayspeed", 2, 0),
            F("_rotategay", 2, 0), F("_gaysize", 2, 0), F("_Cutoff", 3, 1) };
        private static readonly Tuple<string, int, int>[] Globals = {
            F("_Texture2_ST", 32, 4), F("_Texture1_ST", 48, 4), F("_NormalMap_ST", 64, 4) };
        private static readonly Tuple<string, int, int>[] Camera = { F("_Time", 0, 4), F("_WorldSpaceCameraPos", 64, 3) };
        private static readonly Tuple<string, int, int>[] Props = {
            F("_Color", 0, 4), F("_FresnelSize", 16, 1), F("_Glow", 20, 1), F("_Texture2soeed", 32, 4),
            F("_screenpos", 48, 1), F("_Colorintesity", 52, 1), F("_Texture1speed", 64, 4), F("_Intensity", 80, 1),
            F("_node_1992", 96, 4), F("_gay", 112, 1), F("_gayspeed", 116, 1), F("_rotategay", 120, 1),
            F("_gaysize", 124, 1), F("_Strength", 128, 1) };

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            bool Groups(AssetTypeValueField record, string[] names, long[] sizes)
            {
                var groups = Items(record, "m_ConstantBuffers");
                return groups.Count == 3 && groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(names)
                    && groups.Select(g => Number(g, "m_Size")).SequenceEqual(sizes);
            }
            return vertices.Count == 8 && pixels.Count == 4
                && vertices.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 15
                    && Groups(r, new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" }, new[] { 144L, 176L, 368L }))
                && pixels.All(r => Number(r, "m_ShaderRequirements") == 227 && Number(r, "m_ShaderHardwareTier") == 3
                    && Number(r, "m_GpuProgramType") == 17
                    && Groups(r, new[] { "$Globals", "UnityPerCamera", "Props" }, new[] { 80L, 144L, 144L }));
        }

        internal static QualifiedOwner RequireOwner(AssetTypeValueField tree, string version, AssetTypeValueField pass,
            AssetTypeValueField[] vertices, AssetTypeValueField[] pixels, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require((version == "2019.3.2f1" || version == "2019.3.15f1") && properties.Count == Properties.Length && Properties.All(f =>
                properties.TryGetValue(f.Item1, out var property) && Number(property, "m_Type") == f.Item2
                    && Number(property, "m_Flags") == f.Item3
                    && Number(Field(property, "m_DefTexture"), "m_TexDim") == (f.Item2 == 4 ? 2 : 1)),
                "Unqualified original advanced Fresnel material/source cohort");
            var form = Field(tree, "m_ParsedForm"); var subshaders = Items(form, "m_SubShaders");
            var dependencies = Items(tree, "m_Dependencies");
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Select(Number).SequenceEqual(new[] { 4L })
                && subshaders.Count == 1 && Items(subshaders[0], "m_Passes").Count == 1
                && Items(form, "m_Dependencies").Count == 0 && ShaderSerializationSchema.NonModifiableTextures(tree).Count == 0
                && Text(form, "m_FallbackName") == "Diffuse" && dependencies.Count == 2
                && (Number(dependencies[0], "m_FileID") == 1 || Number(dependencies[0], "m_FileID") == 2)
                && Number(dependencies[0], "m_FileID") == Number(dependencies[1], "m_FileID")
                && Number(dependencies[0], "m_PathID") == 7 && Number(dependencies[1], "m_PathID") == 6,
                "Unqualified advanced Fresnel source/backend/ordered dependency cohort");
            Require(Number(subshaders[0], "m_LOD") == 0 && Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified advanced Fresnel pass/capability cohort");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(Items(Field(pass, stage), "m_SubPrograms").Count == 0, "Unqualified advanced Fresnel executable stage");
            var state = Field(pass, "m_State");
            bool opaque = Tag(Field(subshaders[0], "m_Tags"), "QUEUE") == "Opaque";
            RequireTags(Field(subshaders[0], "m_Tags"), new[] { "IGNOREPROJECTOR", "true", "QUEUE", opaque ? "Opaque" : "Transparent",
                "RenderType", opaque ? "Opaque" : "Transparent" });
            RequireTags(Field(state, "m_Tags"), new[] { "IGNOREPROJECTOR", "true", "LIGHTMODE", "FORWARDBASE", "QUEUE",
                opaque ? "Opaque" : "Transparent", "RenderType", opaque ? "Opaque" : "Transparent", "SHADOWSUPPORT", "true" });
            RequireTags(Field(pass, "m_Tags"), new string[0]);
            RequireState(state, opaque);
            if (version == "2019.3.15f1")
                Require(!opaque && Field(Field(state, "rtBlend0"), "srcBlend")["val"].AsFloat == 1
                    && Field(Field(state, "zWrite"), "val").AsFloat == 0 && Number(dependencies[0], "m_FileID") == 1,
                    "Unqualified original 2019.3.15f1 advanced Fresnel blend/depth/dependency cohort");
            Require(vertices.Length == 8 && pixels.Length == 4, "Incomplete advanced Fresnel selector cohort");
            var owner = new QualifiedOwner(version);
            foreach (bool vertex in new[] { true, false })
            {
                var records = vertex ? vertices : pixels;
                for (int i = 0; i < records.Length; i++)
                {
                    var keys = new List<string> { "DIRECTIONAL" };
                    if ((i & 1) != 0) keys.Add("LIGHTPROBE_SH");
                    if ((i & 2) != 0) keys.Add("SHADOWS_SCREEN");
                    if ((i & 4) != 0) keys.Add(VertexFeature);
                    var record = records[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                        && Number(record, "m_BlobIndex") == (vertex ? i : i + 8),
                        "Unqualified advanced Fresnel original selector/model/tier/program order");
                    owner.Plan(record, vertex, name);
                }
            }
            return owner;
        }

        private static string Tag(AssetTypeValueField field, string key)
            => Items(field, "tags").Where(t => Text(t, "first") == key).Select(t => Text(t, "second")).FirstOrDefault();

        private static void RequireTags(AssetTypeValueField field, string[] expected)
            => Require(Items(field, "tags").SelectMany(t => new[] { Text(t, "first"), Text(t, "second") }).SequenceEqual(expected),
                "Unqualified advanced Fresnel ordered tags");

        private static void RequireValue(AssetTypeValueField field, float value, string name = "<noninit>")
            => Require(Field(field, "val").AsFloat == value && Text(field, "name") == name,
                "Unqualified advanced Fresnel state: " + field.FieldName);

        private static void RequireState(AssetTypeValueField state, bool opaque)
        {
            Require(Text(state, "m_Name") == "FORWARD" && !Field(state, "lighting").AsBool && !Field(state, "rtSeparateBlend").AsBool
                && Number(state, "m_LOD") == 0 && Number(state, "fogMode") == -1,
                "Unqualified advanced Fresnel lighting/fog/LOD state");
            var first = Field(state, "rtBlend0"); float src = Field(Field(first, "srcBlend"), "val").AsFloat;
            float depth = Field(Field(state, "zWrite"), "val").AsFloat;
            Require(opaque ? src == 1 && depth == 1 : src == 5 && (depth == 0 || depth == 1) || src == 1 && depth == 0,
                "Unqualified advanced Fresnel original blend/depth tuple");
            RequireValue(Field(state, "zWrite"), depth);
            foreach (var field in new[] { F("zClip", 1, 0), F("zTest", 4, 0), F("culling", 2, 0),
                F("offsetFactor", 0, 0), F("offsetUnits", 0, 0), F("alphaToMask", 0, 0) })
                RequireValue(Field(state, field.Item1), field.Item2);
            for (int i = 0; i < 8; i++)
            {
                var blend = Field(state, "rtBlend" + i); float source = i == 0 ? src : 1, destination = i == 0 && !opaque ? 10 : 0;
                foreach (var field in new[] { F("srcBlend", (int)source, 0), F("destBlend", (int)destination, 0),
                    F("srcBlendAlpha", (int)source, 0), F("destBlendAlpha", (int)destination, 0),
                    F("blendOp", 0, 0), F("blendOpAlpha", 0, 0), F("colMask", 15, 0) })
                    RequireValue(Field(blend, field.Item1), field.Item2);
            }
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                foreach (string operation in new[] { "pass", "fail", "zFail", "comp" })
                    RequireValue(Field(Field(state, face), operation), operation == "comp" ? 8 : 0);
            RequireValue(Field(state, "stencilReadMask"), 255); RequireValue(Field(state, "stencilWriteMask"), 255);
            RequireValue(Field(state, "stencilRef"), 0);
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" })
                RequireValue(Field(state, field), 0, "unity_Fog" + field.Substring(3));
            var fog = Field(state, "fogColor"); Require(Text(fog, "name") == "unity_FogColor", "Unqualified advanced Fresnel fog color binding");
            foreach (string component in new[] { "x", "y", "z", "w" }) RequireValue(Field(fog, component), 0);
        }

        private static void RequireFields(AssetTypeValueField group, Func<long, string> name, Tuple<string, int, int>[] expected, bool matrix = false)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0
                && Items(group, "m_StructParams").Count == 0, "Unqualified advanced Fresnel field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], "m_Type") == 0 && Number(fields[i], "m_ArraySize") == 0
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3,
                    "Unqualified advanced Fresnel original Float32 field: " + expected[i].Item1);
        }

        private static ConstantBufferSlot[] Buffers(bool vertex)
        {
            int[] rows = vertex ? new[] { 9, 11, 23 } : new[] { 5, 9, 9 }; int[] props = { 7, 3, 3, 3, 3, 1, 3, 15, 1 };
            return rows.Select((length, slot) => new ConstantBufferSlot(slot, length, Enumerable.Range(0, length).Select(row => vertex
                ? slot == 0 ? row == 5 ? 1 : 0 : slot == 1 ? row < 4 ? 15 : row < 7 ? 7 : 0
                    : row >= 9 && row <= 12 ? 4 : row >= 17 && row <= 20 ? 15 : 0
                : slot == 0 ? row >= 2 ? 15 : 0 : slot == 1 ? row == 0 ? 2 : row == 4 ? 7 : 0 : props[row]))).ToArray();
        }

        internal sealed class QualifiedOwner
        {
            private readonly string sourceVersion;

            internal QualifiedOwner(string sourceVersion) => this.sourceVersion = sourceVersion;

            internal MonoToSpiAdvancedFresnelPlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
            {
                foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                    Require(Items(record, field).Count == 0, "Unqualified advanced Fresnel loose/structured binding");
                string[] names = vertex ? new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals", "UnityPerCamera", "Props" };
                int[] sizes = vertex ? new[] { 144, 176, 368 } : new[] { 80, 144, 144 };
                var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
                Require(groups.Count == 3 && bindings.Count == 3, "Unqualified advanced Fresnel original group count");
                for (int i = 0; i < 3; i++)
                    Require(name(Number(groups[i], "m_NameIndex")) == names[i] && Number(groups[i], "m_Size") == sizes[i]
                        && Number(bindings[i], "m_NameIndex") == Number(groups[i], "m_NameIndex") && Number(bindings[i], "m_Index") == i,
                        "Unqualified advanced Fresnel original group/order/binding");
                if (vertex)
                {
                    RequireFields(groups[0], name, new[] { F("_ProjectionParams", 80, 4) });
                    RequireFields(groups[1], name, new[] { F("unity_ObjectToWorld", 0, 4), F("unity_WorldToObject", 64, 4) }, true);
                    RequireFields(groups[2], name, new[] { F("unity_MatrixV", 144, 4), F("unity_MatrixVP", 272, 4) }, true);
                }
                else { RequireFields(groups[0], name, Globals); RequireFields(groups[1], name, Camera); RequireFields(groups[2], name, Props); }
                var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
                Require(Number(channels, "m_SourceMap") == (vertex ? 23 : 0) && pairs.Count == (vertex ? 4 : 0)
                    && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 1, 2, 4 }[i] && Number(p, "target") == new[] { 0, 1, 2, 5 }[i]).All(v => v),
                    "Unqualified advanced Fresnel mesh channel metadata");
                var textures = Items(record, "m_TextureParams");
                Require(textures.Count == (vertex ? 0 : 3), "Unqualified advanced Fresnel original resource count");
                for (int i = 0; i < textures.Count; i++)
                    Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_NormalMap", "_Texture1", "_Texture2" }[i]
                        && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == 2 - i
                        && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool,
                        "Unqualified advanced Fresnel ordinary Texture2D/sampler identity");
                return new MonoToSpiAdvancedFresnelPlan(vertex ? 1 : 0, Buffers(vertex));
            }

            internal void RequireInputs(StageConversionReport report, bool vertex)
            {
                int[] masks = vertex ? new[] { 15, 7, 15, 3 } : new[] { 15, 3, 15, 7, 7, 7, 15 };
                int[] reads = vertex ? masks : new[] { 0, 3, 7, 7, 7, 7, 11 };
                Require(!report.UsesFragmentDiscard && !report.WritesFragmentDepth && report.OriginalInputs.Count == masks.Length,
                    "Unqualified advanced Fresnel input/control shape");
                for (int i = 0; i < masks.Length; i++)
                {
                    var input = report.OriginalInputs[i]; string semantic = vertex ? new[] { "POSITION", "NORMAL", "TANGENT", "TEXCOORD" }[i]
                        : i == 0 ? "SV_POSITION" : "TEXCOORD";
                    Require(input.Semantic == semantic && input.SemanticIndex == (!vertex && i > 0 ? i - 1 : 0)
                        && input.SystemValue == (!vertex && i == 0 ? 1 : 0) && input.ComponentType == 3 && input.Register == i
                        && input.SignatureMask == masks[i] && input.UsedMask == reads[i]
                        && input.DeclaredMask == reads[i] && input.ConsumedMask == reads[i],
                        "Unqualified advanced Fresnel consumed input: " + semantic);
                }
            }

            internal void RewriteVertexMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
            {
                Plan(record, true, name); var frame = Items(record, "m_ConstantBuffers")[2];
                var binding = Items(record, "m_ConstantBufferBindings")[2]; long target = index("UnityStereoViewBuffer");
                SetNumber(Field(frame, "m_NameIndex"), target); SetNumber(Field(frame, "m_Size"), 1056);
                SetNumber(Field(binding, "m_NameIndex"), target);
                var matrices = Items(frame, "m_MatrixParams");
                for (int i = 0; i < 2; i++)
                {
                    SetNumber(Field(matrices[i], "m_NameIndex"), index(i == 0 ? "unity_StereoMatrixV" : "unity_StereoMatrixVP"));
                    SetNumber(Field(matrices[i], "m_Index"), i == 0 ? 256 : 512); SetNumber(Field(matrices[i], "m_ArraySize"), 2);
                }
            }

            internal void AddCameraMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
            {
                Plan(record, false, name); var group = Items(record, "m_ConstantBuffers")[1].Clone();
                var camera = Items(group, "m_VectorParams")[1];
                SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos"));
                SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
                ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
                SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
                var binding = Items(record, "m_ConstantBufferBindings")[1].Clone();
                SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 3);
                ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
                ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
            }

            internal byte[] AddCameraBinding(byte[] original)
            {
                if (original == null) throw new ArgumentNullException(nameof(original));
                int cursor = 0;
                int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated advanced Fresnel binding"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
                string Name()
                {
                    int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid advanced Fresnel binding string");
                    string value;
                    try { value = new UTF8Encoding(false, true).GetString(original, cursor, count); }
                    catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid advanced Fresnel binding UTF-8"); }
                    long aligned = ((long)cursor + count + 3) & ~3L;
                    RequireValid(aligned <= original.Length, "Truncated advanced Fresnel binding padding"); cursor = (int)aligned; return value;
                }
                RequireValid(Integer() == 0 && Integer() == 0, "Unexpected advanced Fresnel fragment channels");
                int groupCountAt = cursor; RequireValid(Integer() == 4, "Unexpected advanced Fresnel envelope group count");
                string[] names = { "", "$Globals", "UnityPerCamera", "Props" }; int[] sizes = { 0, 80, 144, 144 };
                Tuple<string, int, int>[][] fields = { new Tuple<string, int, int>[0], Globals, Camera, Props };
                for (int i = 0; i < 4; i++)
                {
                    RequireValid(Name() == names[i] && Integer() == sizes[i] && Integer() == fields[i].Length,
                        "Unexpected advanced Fresnel envelope group layout");
                    foreach (var field in fields[i])
                        RequireValid(Name() == field.Item1 && Enumerable.Range(0, 6).Select(_ => Integer())
                            .SequenceEqual(new[] { 0, 1, field.Item3, 0, 0, field.Item2 }), "Unexpected advanced Fresnel envelope field");
                    RequireValid(Integer() == 0, "Unexpected advanced Fresnel envelope structures");
                }
                int bindingCountAt = cursor; RequireValid(Integer() == 6, "Unexpected advanced Fresnel envelope binding count");
                for (int i = 0; i < 3; i++)
                    RequireValid(Name() == new[] { "_NormalMap", "_Texture1", "_Texture2" }[i]
                        && Integer() == 0 && Integer() == i && Integer() == 2 - i && Integer() == 4,
                        "Unexpected advanced Fresnel envelope Texture2D binding");
                for (int i = 0; i < 3; i++)
                    RequireValid(Name() == names[i + 1] && Integer() == 1 && Integer() == i && Integer() == 0,
                        "Unexpected advanced Fresnel envelope native binding");
                RequireValid(cursor == original.Length, "Unexpected advanced Fresnel trailing bindings");
                using (var stream = new MemoryStream())
                using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                {
                    void Text(string value)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes);
                        while ((stream.Position & 3) != 0) writer.Write((byte)0);
                    }
                    writer.Write(original, 0, groupCountAt); writer.Write(5);
                    writer.Write(original, groupCountAt + 4, bindingCountAt - groupCountAt - 4);
                    Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(1);
                    Text("unity_StereoWorldSpaceCameraPos"); foreach (int word in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(word);
                    writer.Write(0); writer.Write(7); writer.Write(original, bindingCountAt + 4, original.Length - bindingCountAt - 4);
                    Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(3); writer.Write(0);
                    return stream.ToArray();
                }
            }

            internal void RequirePair(byte[] originalVertex, byte[] originalPixel, StageConversionResult vertex, StageConversionResult pixel)
            {
                var expectedVertex = D3D11MonoToSpiRetargeter.ConvertAdvancedFresnel(originalVertex, originalPixel,
                    new MonoToSpiAdvancedFresnelPlan(1, Buffers(true)));
                var expectedPixel = D3D11MonoToSpiRetargeter.ConvertAdvancedFresnel(originalPixel, originalVertex,
                    new MonoToSpiAdvancedFresnelPlan(0, Buffers(false)));
                RequireProgram(expectedVertex.RejectionKind, "Advanced Fresnel original vertex/link proof: " + string.Join("; ", expectedVertex.Diagnostics));
                RequireProgram(expectedPixel.RejectionKind, "Advanced Fresnel original fragment/link proof: " + string.Join("; ", expectedPixel.Diagnostics));
                RequirePreserved(expectedVertex.Program.SequenceEqual(vertex.Program) && expectedPixel.Program.SequenceEqual(pixel.Program)
                    && vertex.Report.EyeOutputRegister == pixel.Report.EyeInputRegister && pixel.Report.EyeInputRegister >= 0,
                    "Advanced Fresnel converted stages differ from their proved original pair/eye carrier");
                RequireInputs(vertex.Report, true); RequireInputs(pixel.Report, false);
            }

            internal IReadOnlyList<ShaderRuntimeRequirement> Requirements() => new[] {
                new ShaderRuntimeRequirement("MonoToSpiAdvancedFresnelSelection", "OriginalAdvancedFresnelSelectors",
                    "UNFULFILLED original " + sourceVersion + " selector/capability and dependency/fallback ownership. Preserve all 8VS/4PS SM4/tier3/requirements227 original MONO records and native keyword precedence. Match DIRECTIONAL plus optional LIGHTPROBE_SH/SHADOWS_SCREEN, projecting only VS-only VERTEXLIGHT_ON for links VS0/4->PS8,1/5->9,2/6->10,3/7->11. These keywords do not introduce lighting resources absent from the actual original programs. Preserve true original instancing capability and false procedural flag; no source instance-ID input or executable object-instancing selector is qualified. Preserve original ordered external PPtrs7 then6, exact signed file indices and Diffuse fallback choice. No deduplication, feature cross-product, missing object variants, dependency substitution, native provider or runtime admission is supplied."),
                new ShaderRuntimeRequirement("MonoToSpiAdvancedFresnelNativeInputs", "UnityStereoViewBuffer",
                    "UNFULFILLED source-equivalent native projection, draw, V/VP, camera/time and paired-eye delivery. Preserve complete VS cb0 Camera144 with sole Float32 ProjectionParams vec4 at80 and unchanged projection.x orientation, and VS cb1 Draw176 with ObjectToWorld4x4 at0/WorldToObject4x4 at64 including all words/padding. Original VS cb2 Frame368 V at144 (z-column reads only) and VP at272 map to native cb2 UnityStereoViewBuffer1056, V[2] at256 and VP[2] at512,64-byte eye stride. Preserve complete original PS cb1 Camera144 with Time vec4 at0 and CameraPos xyz at64, all unread components/words/padding and native precedence; only camera.xyz reads move to added PS cb3 stereo1056 camera[2] xyz at1024,16-byte eye stride. Time.y retains original frame/time-scale/pause/producer update/lifetime conventions and the same original-frame value in both eyes. Source projection, V/VP/camera, view-z and screen/world/normal/tangent varyings, eye carrier and rasterizer target/layer must correspond. Matching names/offsets prove no native ABI, producer or GPU delivery. No reconstructed camera/matrix/projection, clock, material override of native fields, defaults, alias group, provider or OPTIONS3/runtime admission is supplied."),
                new ShaderRuntimeRequirement("MonoToSpiAdvancedFresnelMaterialDraw", "Props",
                    "UNFULFILLED complete original material/resource/mesh/draw ownership and lifetime. Preserve all19 authored properties, descriptions/attributes/defaults/overrides, unconsumed CustomColors/Cutoff and unread Color alpha/vector components/padding. Retain PS Globals80 Texture2_ST32/Texture1_ST48/NormalMap_ST64 and Props144 with Color0,FresnelSize16,Glow20,Texture2soeed32,screenpos48,Colorintesity52,Texture1speed64,Intensity80,node_199296,gay112,gayspeed116,rotategay120,gaysize124,Strength128. Retain ordinary Texture2D NormalMap t0/s2,Texture1 t1/s1,Texture2 t2/s0 and their dimensions/encoding/transforms/sampler/lifetime; no texture arrays or capture producer are added. Preserve original POSITION.w, normal/tangent/handedness, UV/world/view-z/screen links, comparison/AND gates, normal unpack/DP2/SQRT, division, FRC/floor periodic color, Fresnel log/exp, all samples/color/glow-alpha arithmetic and exact transparent/opaque blend/depth/cull/stencil/fog/pass/draw-order semantics. No replacement buffer/resource, host lighting, scheduler, native service or registration is supplied.")
            };
        }
    }
}
