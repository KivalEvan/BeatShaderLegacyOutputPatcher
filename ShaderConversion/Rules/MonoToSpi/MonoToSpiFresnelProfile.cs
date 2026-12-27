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
    // Original projection/normal vertex and fragment-camera layouts, independent
    // from the older surface and vertex-camera families and from shader labels.
    internal static class MonoToSpiFresnelProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return (vertices.Count == 1 || vertices.Count == 2) && pixels.Count == vertices.Count
                && vertices.All(r => Items(r, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera"
                    && Items(b, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == "_ProjectionParams"))
                    && Items(r, "m_ConstantBuffers").Any(b => Items(b, "m_MatrixParams").Any(p => name(Number(p, "m_NameIndex")) == "unity_WorldToObject")))
                && pixels.All(r => Items(r, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "UnityPerCamera"
                    && Items(b, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == "_WorldSpaceCameraPos")));
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] pixels, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require((version == "2019.3.2f1" || version == "2019.3.15f1") && (vertices.Length == 1 || vertices.Length == 2)
                && pixels.Length == vertices.Length && Number(pass, "m_ProgramMask") == 6
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original Fresnel owner cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.Count == 2 && tags.Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                && Text(t, "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))
                && tags.Any(t => Text(t, "first") == "RenderType" && Text(t, "second") == "Opaque")
                && !Field(Field(pass, "m_State"), "lighting").AsBool, "Fresnel requires its original opaque ForwardBase pass");
            foreach (var records in new[] { vertices, pixels })
                for (int i = 0; i < records.Length; i++)
                {
                    var r = records[i]; var keys = i == 0 ? new string[0] : new[] { "_CUSTOMCOLORS_ON" };
                    Require(Items(r, "m_GlobalKeywordIndices").Select(k => name(Number(k))).SequenceEqual(keys)
                        && Items(r, "m_LocalKeywordIndices").Count == 0 && Number(r, "m_ShaderHardwareTier") == 3
                        && Number(r, "m_GpuProgramType") == (records == vertices ? 15 : 17) && Number(r, "m_ShaderRequirements") == 227,
                        "Unqualified Fresnel paired selectors/model/tier/requirements");
                }
            var types = new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_Glow", 3),
                Tuple.Create("_OverallIntensity", 2), Tuple.Create("_CosmicFieldIntensity", 2), Tuple.Create("_CosmicFieldTex", 4),
                Tuple.Create("_CosmicFieldSize", 2), Tuple.Create("_FieldSpeed", 1), Tuple.Create("_StarMapIntensity", 2),
                Tuple.Create("_StarMapTex", 4), Tuple.Create("_StarMapSize", 2), Tuple.Create("_StarSpeed", 1),
                Tuple.Create("_FresnelIntensity", 2), Tuple.Create("_FresnelTex", 4), Tuple.Create("_FresnelRadius", 2),
                Tuple.Create("_FresnelBias", 2), Tuple.Create("_FresnelSpeed", 1) };
            Require(properties.Count == types.Length, "Fresnel requires its complete original authored property cohort");
            foreach (var item in types)
            {
                Require(properties.TryGetValue(item.Item1, out var p) && Number(p, "m_Type") == item.Item2 && Number(p, "m_Flags") == 0,
                    "Unqualified Fresnel authored property: " + item.Item1);
                if (item.Item2 == 4) Require(Number(Field(p, "m_DefTexture"), "m_TexDim") == 2, "Fresnel requires authored Texture2D properties");
            }
            foreach (var r in vertices) Plan(r, true, name);
            foreach (var r in pixels) Plan(r, false, name);
        }

        internal static MonoToSpiFresnelPlan Plan(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported Fresnel loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] names = vertex ? new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals", "UnityPerCamera" };
            int[] sizes = vertex ? new[] { 144, 176, 368 } : new[] { 128, 144 };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(names)
                && bindings.Count == groups.Count && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Unqualified Fresnel original groups/bindings");
            var slots = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var g = groups[slot]; var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(g, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot && Number(g, "m_Size") == sizes[slot]
                    && Items(g, "m_StructParams").Count == 0, "Unqualified Fresnel original group layout");
                bool matrix = vertex && slot != 0;
                var fields = vertex ? slot == 0 ? new[] { Tuple.Create("_ProjectionParams", 80, 4) }
                    : slot == 1 ? new[] { Tuple.Create("unity_ObjectToWorld", 0, 4), Tuple.Create("unity_WorldToObject", 64, 4) }
                    : new[] { Tuple.Create("unity_MatrixVP", 272, 4) }
                    : slot == 1 ? new[] { Tuple.Create("_Time", 0, 4), Tuple.Create("_WorldSpaceCameraPos", 64, 3) }
                    : new[] { Tuple.Create("_FieldSpeed", 32, 2), Tuple.Create("_CosmicFieldSize", 40, 1), Tuple.Create("_CosmicFieldIntensity", 44, 1),
                        Tuple.Create("_StarSpeed", 48, 2), Tuple.Create("_StarMapSize", 56, 1), Tuple.Create("_StarMapIntensity", 60, 1),
                        Tuple.Create("_FresnelBias", 64, 1), Tuple.Create("_FresnelRadius", 68, 1), Tuple.Create("_FresnelIntensity", 72, 1),
                        Tuple.Create("_FresnelSpeed", 80, 2), Tuple.Create("_Color", 96, 4), Tuple.Create("_OverallIntensity", 112, 1), Tuple.Create("_Glow", 116, 1) };
                var actual = Items(g, matrix ? "m_MatrixParams" : "m_VectorParams");
                Require(actual.Count == fields.Length && Items(g, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                    "Unqualified Fresnel original field cohort");
                for (int i = 0; i < fields.Length; i++)
                {
                    var p = actual[i]; var f = fields[i];
                    Require(name(Number(p, "m_NameIndex")) == f.Item1 && Number(p, "m_Index") == f.Item2
                        && Number(p, "m_Type") == 0 && Number(p, "m_ArraySize") == 0 && Number(p, matrix ? "m_RowCount" : "m_Dim") == f.Item3,
                        "Unqualified Fresnel original Float32 field: " + f.Item1);
                }
                int s = slot;
                var masks = Enumerable.Range(0, sizes[slot] / 16).Select(row => vertex
                    ? s == 0 ? (row == 5 ? 1 : 0) : s == 1 ? (row < 4 ? 15 : row < 7 ? 7 : 0) : row >= 17 && row <= 20 ? 15 : 0
                    : s == 1 ? (row == 0 ? 2 : row == 4 ? 7 : 0) : row == 2 || row == 3 ? 15 : row == 4 || row == 6 ? 7 : row == 5 || row == 7 ? 3 : 0);
                slots.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 27 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((p, i) => Number(p, "source") == new[] { 0, 1, 4 }[i] && Number(p, "target") == new[] { 0, 1, 5 }[i]).All(v => v),
                "Unqualified Fresnel original mesh channel metadata");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 3), "Unqualified Fresnel original texture count");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == new[] { "_CosmicFieldTex", "_StarMapTex", "_FresnelTex" }[i]
                    && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == i
                    && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool,
                    "Unqualified Fresnel original texture/sampler layout");
            return new MonoToSpiFresnelPlan(vertex ? 1 : 0, slots);
        }

        internal static void AddCameraMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var source = Items(record, "m_ConstantBuffers").Single(g => name(Number(g, "m_NameIndex")) == "UnityPerCamera");
            var group = source.Clone(); var camera = Items(source, "m_VectorParams").Single(p => name(Number(p, "m_NameIndex")) == "_WorldSpaceCameraPos").Clone();
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos"));
            SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(source, "m_NameIndex")).Clone();
            SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), 2);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        // Source bindings have already passed exact metadata/envelope validation.
        // Insert the one added native group/binding; copy every original span.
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
                RequireValid(Integer() == 0, "Unexpected Fresnel envelope structures");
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
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(2); writer.Write(0);
                return stream.ToArray();
            }
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements(string version, int pairs)
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiFresnelSelection", "OriginalFresnelSelectors",
                "UNFULFILLED original " + version + " Fresnel selection and capability. Preserve " + pairs + " original VS/PS pairs, empty globals"
                + (pairs == 2 ? " and the paired _CUSTOMCOLORS_ON globals" : " without inventing a _CUSTOMCOLORS_ON variant")
                + ", empty locals, SM4/tier3/requirements227 and m_HasInstancingVariant=true. That preserved capability flag does not qualify executable object/procedural instancing: source SV_InstanceID, instancing selectors and procedural inputs are absent. Preserve original native selection, material/renderer/global keyword precedence, feature production, pass scheduling and instancing capability semantics. Only added SPI + ASSET_PIPELINE_COMPATIBILITY pairs are qualified; do not drop, deduplicate or cross-product original variants. No source object-instance producer, fallback substitution or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiFresnelBindings", "UnityStereoViewBuffer",
                "UNFULFILLED original " + version + " source-equivalent native Fresnel values and paired-eye delivery. VS cb0 UnityPerCamera/144 retains ProjectionParams Float32vec4 at80 and projection.x reads; the original projection sign must match both eye projections and the source screen convention. VS cb1 UnityPerDraw/176 retains ObjectToWorld at0 and WorldToObject at64, complete words, unread rows, padding, native property precedence and draw lifetime. VS cb2 UnityPerFrame/368 VP at272 becomes cb2 UnityStereoViewBuffer/1056 StereoMatrixVP[2] at512,64-byte eye stride. PS cb1 UnityPerCamera/144 retains Time at0 and CameraPos xyz at64 including all original words; only camera.xyz reads move to added PS cb2/1056 StereoWorldSpaceCameraPos[2] at1024,16-byte eye stride. The original camera field remains present but unread by added PS. Time.y must retain original frame, time-scale/pause/update/lifetime semantics and the same value for both eyes; camera and VP must match the rasterizer eye/layer. Preserve POSITION.w world-position, once-added clip translation, screen coordinates and all DP3/RSQ normal/Fresnel math. Native ABI/producer ownership is not proved by matching labels/offsets. No matrix inverse/transpose, camera derivation, shared-eye replacement, clock, default native values, provider or admission is supplied. Prove physical-instance parity and OPTIONS3 vertex layer delivery before drawing.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiFresnelProperties", "$Globals",
                "UNFULFILLED original material/resource precedence and lifetime. Retain the complete PS $Globals/128 group with authored FieldSpeed.xy32, CosmicFieldSize40/Intensity44, StarSpeed.xy48, StarMapSize56/Intensity60, FresnelBias64/Radius68/Intensity72, FresnelSpeed.xy80, Color.xyzw96, OverallIntensity112 and Glow116. Preserve padding, unread Color.a, CustomColors and every authored property/default without treating defaults as delivery proof. Native time/camera/projection/matrices cannot become authored overrides. Original CosmicFieldTex t0/s0, StarMapTex t1/s1 and FresnelTex t2/s2 remain Texture2D with exact sampling, encoding, extent, sampler and lifetime. Original division, projection/screen/Fresnel/sample/color/alpha math, opaque FORWARDBASE raster/blend/depth/stencil state, draw order and dependency/fallback semantics remain unchanged. No replacement texture, reconstructed lighting, scheduler or runtime registration is supplied.", 0, 0);
        }
    }
}
