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
    internal static class MonoToSpiSurfaceProfile
    {
        internal const string VertexFeature = "VERTEXLIGHT_ON";
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
            => Items(Field(pass, "progVertex"), "m_SubPrograms").Any(r => Items(r, "m_ConstantBuffers")
                .Any(b => name(Number(b, "m_NameIndex")) == "UnityPerDraw" && Items(b, "m_MatrixParams")
                    .Any(p => name(Number(p, "m_NameIndex")) == "unity_WorldToObject")));

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 8 && fragments.Length == 4
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool,
                "Unqualified original surface owner cohort");
            var lightModes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            Require(lightModes.Length == 1 && lightModes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase),
                "Surface requires its original ForwardBase selection");
            Require(properties.Count == 7, "Surface requires its complete original material property cohort");
            foreach (var records in new[] { vertices, fragments })
                for (int i = 0; i < records.Length; i++)
                {
                    var keys = new List<string> { "DIRECTIONAL" };
                    if ((i & 1) != 0) keys.Add("LIGHTPROBE_SH");
                    if ((i & 2) != 0) keys.Add("SHADOWS_SCREEN");
                    if ((i & 4) != 0) keys.Add(VertexFeature);
                    var r = records[i];
                    Require(Items(r, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Items(r, "m_LocalKeywordIndices").Count == 0 && Number(r, "m_ShaderHardwareTier") == 3
                        && Number(r, "m_GpuProgramType") == (records == vertices ? 15 : 17) && Number(r, "m_ShaderRequirements") == 227,
                        "Unqualified surface stage selectors/model/tier/requirements");
                }
            foreach (var field in new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_FresnelExp", 2),
                Tuple.Create("_DisplacementTexture", 4), Tuple.Create("_DisplacementIntensity", 2), Tuple.Create("_DivideSpeed", 2), Tuple.Create("_Cutoff", 3) })
                Require(properties.TryGetValue(field.Item1, out var p) && Number(p, "m_Type") == field.Item2
                    && Number(p, "m_Flags") == (field.Item1 == "_Cutoff" ? 1 : 0), "Unqualified surface material property: " + field.Item1);
            Require(Number(Field(properties["_DisplacementTexture"], "m_DefTexture"), "m_TexDim") == 2, "Surface material requires Texture2D");
            foreach (string native in new[] { "_Time", "_WorldSpaceCameraPos", "unity_ObjectToWorld", "unity_WorldToObject", "unity_MatrixVP", "_DisplacementTexture_ST" })
                Require(!properties.ContainsKey(native), "Surface native/generated field cannot be material-owned: " + native);
            foreach (var r in vertices) Plan(r, true, name);
            foreach (var r in fragments) Plan(r, false, name);
        }

        internal static MonoToSpiSurfacePlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported surface loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] expected = vertex ? new[] { "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals", "UnityPerCamera", "Props" };
            int[] sizes = vertex ? new[] { 176, 368 } : new[] { 48, 144, 32 };
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(expected), "Unqualified surface groups");
            RequireValid(bindings.Count == groups.Count && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Invalid surface buffer bindings");
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1, "Missing surface group binding");
                Require(Number(bound[0], "m_Index") == slot && Number(group, "m_Size") == sizes[slot]
                    && Items(group, "m_StructParams").Count == 0, "Unqualified surface group layout");
                var fields = new List<Tuple<string, int, int>>();
                if (vertex)
                {
                    if (slot == 0) { fields.Add(Tuple.Create("unity_ObjectToWorld", 0, 4)); fields.Add(Tuple.Create("unity_WorldToObject", 64, 4)); }
                    else fields.Add(Tuple.Create("unity_MatrixVP", 272, 4));
                }
                else if (slot == 0) fields.Add(Tuple.Create("_DisplacementTexture_ST", 32, 4));
                else if (slot == 1) { fields.Add(Tuple.Create("_Time", 0, 4)); fields.Add(Tuple.Create("_WorldSpaceCameraPos", 64, 3)); }
                else { fields.Add(Tuple.Create("_Color", 0, 4)); fields.Add(Tuple.Create("_FresnelExp", 16, 1)); fields.Add(Tuple.Create("_DisplacementIntensity", 20, 1)); fields.Add(Tuple.Create("_DivideSpeed", 24, 1)); }
                var actual = Items(group, vertex ? "m_MatrixParams" : "m_VectorParams");
                Require(Items(group, vertex ? "m_VectorParams" : "m_MatrixParams").Count == 0 && actual.Count == fields.Count,
                    "Unqualified surface field cohort");
                for (int i = 0; i < fields.Count; i++)
                {
                    var f = fields[i]; var p = actual[i];
                    Require(name(Number(p, "m_NameIndex")) == f.Item1 && Number(p, "m_Index") == f.Item2
                        && Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0 && Number(p, vertex ? "m_RowCount" : "m_Dim") == f.Item3,
                        "Unqualified surface Float32 field: " + f.Item1);
                }
                var masks = Enumerable.Range(0, sizes[slot] / 16).Select(r => vertex
                    ? slot == 0 ? (r < 4 ? 15 : r < 7 ? 7 : 0) : r >= 17 && r <= 20 ? 15 : 0
                    : slot == 0 ? (r == 2 ? 15 : 0) : slot == 1 ? (r == 0 ? 2 : r == 4 ? 7 : 0) : 7);
                slots.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 23 : 0) && pairs.Count == (vertex ? 4 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 1, 2, 4 }[i] && Number(p, "target") == new[] { 0, 1, 2, 5 }[i]).All(v => v),
                "Unqualified surface mesh channel metadata");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1), "Unqualified surface texture cohort");
            if (!vertex) Require(name(Number(textures[0], "m_NameIndex")) == "_DisplacementTexture" && Number(textures[0], "m_Index") == 0
                && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Unqualified surface material texture/sampler");
            return new MonoToSpiSurfacePlan(vertex ? 1 : 0, slots);
        }

        internal static void AddCameraMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var source = Items(record, "m_ConstantBuffers").Single(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera");
            var group = source.Clone(); var camera = Items(group, "m_VectorParams").Single(p => name(Number(p, "m_NameIndex")) == "_WorldSpaceCameraPos");
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos"));
            SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(source, "m_NameIndex")).Clone();
            SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 3);
            Array(Field(record, "m_ConstantBuffers")).Children.Add(group); Array(Field(record, "m_ConstantBufferBindings")).Children.Add(binding);
        }

        // Called only after unchanged-source UnityBindings agreement. Insert one group
        // and binding; every original byte, including the empty loose group, is copied.
        internal static byte[] AddCameraBinding(byte[] original)
        {
            int cursor = 0;
            int Integer() { int n = BitConverter.ToInt32(original, cursor); cursor += 4; return n; }
            void SkipName() { int n = Integer(); cursor = (cursor + n + 3) & ~3; }
            Integer(); int channels = Integer(); cursor += channels * 8;
            int groupCountAt = cursor; int groups = Integer();
            for (int i = 0; i < groups; i++)
            {
                SkipName(); Integer(); int fields = Integer();
                for (int f = 0; f < fields; f++) { SkipName(); cursor += 24; }
                RequireValid(Integer() == 0, "Unexpected surface envelope structures");
            }
            int bindingCountAt = cursor; int bindings = Integer();
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string text)
                {
                    var bytes = Encoding.UTF8.GetBytes(text); writer.Write(bytes.Length); writer.Write(bytes);
                    while ((stream.Position & 3) != 0) writer.Write((byte)0);
                }
                writer.Write(original, 0, groupCountAt); writer.Write(groups + 1);
                writer.Write(original, groupCountAt + 4, bindingCountAt - groupCountAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(1);
                Text("unity_StereoWorldSpaceCameraPos"); foreach (int value in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(value);
                writer.Write(0); writer.Write(bindings + 1); writer.Write(original, bindingCountAt + 4, original.Length - bindingCountAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(3); writer.Write(0);
                return stream.ToArray();
            }
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiSurfaceSelection", "DIRECTIONAL",
                "UNFULFILLED original2019.3.2f1 surface selection. Preserve8 VS and4 PS SM4/tier3 records, requirement bits227, empty locals, m_HasInstancingVariant=true and the empty loose group. Common globals DIRECTIONAL plus optional LIGHTPROBE_SH/SHADOWS_SCREEN must match; project only VS-only VERTEXLIGHT_ON for link lookup, never remove it from selectors. Original record links are VS0/4->PS8, VS1/5->PS9, VS2/6->PS10, VS3/7->PS11. Preserve original feature production, material/renderer/global keyword precedence, pass/dependency/fallback choice and original instance selection. No original instance-ID input or INSTANCING_ON variant is qualified here. No cross-product, dropped feature, deduplication or dependency admission is supplied. Native namespace and all original PPtr occurrences remain unresolved for dependent owners.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiSurfaceBindings", "UnityStereoViewBuffer",
                "UNFULFILLED source-equivalent native surface values and delivery. VS cb0 UnityPerDraw/176 retains ObjectToWorld Float32x4x4 at0 and WorldToObject at64, complete words/unread rows/padding and native ownership. Preserve original normal DP3/RSQ, tangent, cross-product, TANGENT.w and bitangent math; no inverse, transpose or handedness reconstruction. VS source cb1 UnityPerFrame/368 VP at272 maps to native cb1 UnityStereoViewBuffer/1056 VP[2] at512,64-byte eye stride. Keep distinct POSITION.w world-position and once-added clip translation paths. PS cb1 UnityPerCamera/144 retains Time vec4 at0 and CameraPos xyz at64 including all144 original bytes, unread components and padding. Only source camera.xyz reads move to added native cb3 UnityStereoViewBuffer/1056, StereoWorldSpaceCameraPos[2] Float32.xyz at1024,16-byte eye stride. Original camera field remains present but unread by added PS. Time.y retains original same-frame, time-scale/pause and update lifetime for both eyes; true camera.xyz and VP must match the same eye/layer. Do not derive camera values from matrices, reuse one eye, bind a replacement group or recompute a clock. Target ABI, producer ownership and actual draw delivery are not proved by names/offsets.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiSurfaceProperties", "Props",
                "UNFULFILLED original native property precedence and draw lifetime. PS cb0 $Globals/48 retains material DisplacementTexture_ST Float32xyzw at32. PS cb2 Props/32 retains authored Color Float32xyzw at0, FresnelExp Float32 at16, DisplacementIntensity at20 and DivideSpeed at24, including unread Color.a and padding. Preserve native material/renderer overrides and defaults without treating defaults as delivery proof; exclude native Time/Camera/matrix overrides from authored material ownership. Original DisplacementTexture stays Texture2D at t0/s0 with exact sampler, encoding, transform, extent and lifetime; no array/depth/normal texture producer is added. Preserve original floor/division/sample/Fresnel/color/alpha calculations, unconsumed CustomColors/Cutoff properties, FORWARDBASE scheduling, all raster/blend/depth/stencil state, draw order and original dependency/fallback semantics. No custom buffer, provider, scheduler, native resolver or runtime registration is supplied.", 0, 0);
        }
    }
}
