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
    internal static class MonoToSpiCameraSurfaceProfile
    {
        internal const string VertexFeature = "VERTEXLIGHT_ON";

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count == 8 && fragments.Count == 4 && fragments.All(record => CandidateKind(record, name).HasValue);
        }

        private static MonoToSpiCameraSurfaceKind? CandidateKind(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Items(record, "m_ConstantBuffers");
            string[] names = groups.Select(group => name(Number(group, "m_NameIndex"))).ToArray();
            bool Has(int slot, string field) => Items(groups[slot], "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == field);
            if (names.SequenceEqual(new[] { "$Globals", "UnityPerCamera", "Props" }))
            {
                if (Number(groups[2], "m_Size") == 128 && Has(2, "_FresnelFuckery")) return MonoToSpiCameraSurfaceKind.Inverted;
                if (Number(groups[2], "m_Size") == 32 && Has(2, "_ScrollSpeed") && Has(2, "_TextureIntensity")) return MonoToSpiCameraSurfaceKind.Cubemap;
            }
            if (names.SequenceEqual(new[] { "UnityPerCamera", "Props" }) && Number(groups[1], "m_Size") == 32 && Has(1, "_OpacityAdd"))
                return MonoToSpiCameraSurfaceKind.Transparency;
            if (names.SequenceEqual(new[] { "$Globals", "UnityPerCamera" }) && Number(groups[0], "m_Size") == 64 && Has(0, "_fresnelsize"))
                return MonoToSpiCameraSurfaceKind.Simple;
            return null;
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 8 && fragments.Length == 4 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original camera-only surface owner");
            var kind = FragmentPlan(fragments[0], name).Kind;
            Require(Field(pass, "m_HasInstancingVariant").AsBool == (kind != MonoToSpiCameraSurfaceKind.Simple),
                "Camera-only surface requires its authored instancing capability flag");
            var expectedTags = kind == MonoToSpiCameraSurfaceKind.Inverted
                ? new[] { "IGNOREPROJECTOR", "true", "LIGHTMODE", "FORWARDBASE", "RenderType", "Transparent", "SHADOWSUPPORT", "true" }
                : kind == MonoToSpiCameraSurfaceKind.Cubemap
                ? new[] { "LIGHTMODE", "FORWARDBASE", "QUEUE", "Transparent", "RenderType", "Opaque", "SHADOWSUPPORT", "true" }
                : kind == MonoToSpiCameraSurfaceKind.Transparency
                ? new[] { "LIGHTMODE", "FORWARDBASE", "QUEUE", "Transparent", "RenderType", "Transparent", "SHADOWSUPPORT", "true" }
                : new[] { "IGNOREPROJECTOR", "true", "LIGHTMODE", "FORWARDBASE", "QUEUE", "Transparent", "RenderType", "Transparent", "SHADOWSUPPORT", "true" };
            Require(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").SelectMany(tag => new[] { Text(tag, "first"), Text(tag, "second") }).SequenceEqual(expectedTags)
                && !Field(Field(pass, "m_State"), "lighting").AsBool, "Unqualified original camera-only surface pass routing");
            Tuple<string, int, int>[] expected = kind == MonoToSpiCameraSurfaceKind.Inverted
                ? new[] { P("_Color", 0), P("_CustomColors", 2), P("_Texture", 4), P("_TextureIntensity", 2), P("_TextureSpeed", 1),
                    P("_DistortionTexture", 4), P("_DistortionIntensity", 2), P("_DistortionSpeed", 1), P("_FresnelSize", 2),
                    P("_FresnelIntensity", 2), P("_FresnelFuckery", 0, 1), P("_Glow", 3), P("_Cutoff", 3, 1) }
                : kind == MonoToSpiCameraSurfaceKind.Cubemap
                ? new[] { P("_Color", 0), P("_CustomColors", 2), P("_Cubemap", 4), P("_FresnelExp", 2), P("_DisplacementTexture", 4),
                    P("_DisplacementIntensity", 2), P("_ScrollSpeed", 2), P("_TextureIntensity", 2), P("_Cutoff", 3, 1) }
                : kind == MonoToSpiCameraSurfaceKind.Transparency
                ? new[] { P("_Color", 0), P("_CustomColors", 2), P("_FresnelExp", 2), P("_OpacityAdd", 2), P("_Cutoff", 3, 1) }
                : new[] { P("_Color", 0), P("_fresnelsize", 2), P("_Cutoff", 3, 1), P("_CustomColors", 2) };
            Require(properties.Count == expected.Length && expected.All(item => properties.TryGetValue(item.Item1, out var property)
                && Number(property, "m_Type") == item.Item2 && Number(property, "m_Flags") == item.Item3
                && Number(Field(property, "m_DefTexture"), "m_TexDim") == (item.Item2 == 4 ? item.Item1 == "_Cubemap" ? 4 : 2 : 1)),
                "Camera-only surface requires its complete original authored property cohort");
            foreach (var records in new[] { vertices, fragments })
                for (int i = 0; i < records.Length; i++)
                {
                    var keys = new List<string> { "DIRECTIONAL" };
                    if ((i & 1) != 0) keys.Add("LIGHTPROBE_SH");
                    if ((i & 2) != 0) keys.Add("SHADOWS_SCREEN");
                    if ((i & 4) != 0) keys.Add(VertexFeature);
                    var record = records[i]; bool vertex = records == vertices;
                    Require(Items(record, "m_GlobalKeywordIndices").Select(key => name(Number(key))).SequenceEqual(keys)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                        && Number(record, "m_BlobIndex") == (vertex ? i : 8 + i), "Unqualified original camera-only surface selectors/model/order");
                    if (vertex)
                    {
                        VertexPlan(record, name);
                        Require(Number(Field(record, "m_Channels"), "m_SourceMap") == (Textured(kind) ? 19 : 3),
                            "Camera-only surface vertex channels differ from its pixel cohort");
                    }
                    else Require(FragmentPlan(record, name).Kind == kind, "Camera-only surface pixel cohorts cannot be mixed");
                }
        }

        private static Tuple<string, int, int> P(string name, int type, int flags = 0) => Tuple.Create(name, type, flags);
        private static bool Textured(MonoToSpiCameraSurfaceKind kind) => kind == MonoToSpiCameraSurfaceKind.Inverted || kind == MonoToSpiCameraSurfaceKind.Cubemap;

        private static List<AssetTypeValueField> Groups(AssetTypeValueField record, Func<long, string> name, string[] expected, int[] sizes)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported camera-only surface loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == expected.Length && bindings.Count == expected.Length, "Unqualified camera-only surface group/binding count");
            for (int slot = 0; slot < groups.Count; slot++)
                Require(name(Number(groups[slot], "m_NameIndex")) == expected[slot] && Number(groups[slot], "m_Size") == sizes[slot]
                    && Number(bindings[slot], "m_NameIndex") == Number(groups[slot], "m_NameIndex") && Number(bindings[slot], "m_Index") == slot
                    && Items(groups[slot], "m_StructParams").Count == 0, "Unqualified camera-only surface original group/binding order");
            return groups;
        }

        private static void Fields(AssetTypeValueField group, Func<long, string> name, bool matrix, Tuple<string, int, int>[] expected)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified camera-only surface field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3
                    && Number(fields[i], "m_Type") == 0 && Number(fields[i], "m_ArraySize") == 0, "Unqualified camera-only surface Float32 field: " + expected[i].Item1);
        }

        internal static MonoToSpiSurfacePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Groups(record, name, new[] { "UnityPerDraw", "UnityPerFrame" }, new[] { 176, 368 });
            Fields(groups[0], name, true, new[] { P("unity_ObjectToWorld", 0, 4), P("unity_WorldToObject", 64, 4) });
            Fields(groups[1], name, true, new[] { P("unity_MatrixVP", 272, 4) });
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels"); bool textured = Number(channels, "m_SourceMap") == 19;
            Require(Number(channels, "m_SourceMap") == (textured ? 19 : 3) && pairs.Count == (textured ? 3 : 2)
                && pairs.Select((pair, i) => Number(pair, "source") == new[] { 0, 1, 4 }[i] && Number(pair, "target") == new[] { 0, 1, 5 }[i]).All(match => match)
                && Items(record, "m_TextureParams").Count == 0, "Unqualified camera-only surface mesh/resource channels");
            return new MonoToSpiSurfacePlan(1, new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0)) });
        }

        internal static MonoToSpiCameraSurfaceFragmentPlan FragmentPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var found = CandidateKind(record, name); Require(found.HasValue, "Unqualified camera-only surface pixel layout"); var kind = found.Value;
            bool textured = Textured(kind); int camera = kind == MonoToSpiCameraSurfaceKind.Transparency ? 0 : 1;
            var groups = Groups(record, name, textured ? new[] { "$Globals", "UnityPerCamera", "Props" }
                : kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { "UnityPerCamera", "Props" } : new[] { "$Globals", "UnityPerCamera" },
                kind == MonoToSpiCameraSurfaceKind.Inverted ? new[] { 64, 144, 128 } : kind == MonoToSpiCameraSurfaceKind.Cubemap ? new[] { 48, 144, 32 }
                : kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { 144, 32 } : new[] { 64, 144 });
            Fields(groups[camera], name, false, textured ? new[] { P("_Time", 0, 4), P("_WorldSpaceCameraPos", 64, 3) } : new[] { P("_WorldSpaceCameraPos", 64, 3) });
            if (kind == MonoToSpiCameraSurfaceKind.Inverted)
            {
                Fields(groups[0], name, false, new[] { P("_Texture_ST", 32, 4), P("_DistortionTexture_ST", 48, 4) });
                Fields(groups[2], name, false, new[] { P("_FresnelFuckery", 0, 4), P("_FresnelSize", 16, 1), P("_Color", 32, 4), P("_FresnelIntensity", 52, 1),
                    P("_Glow", 56, 1), P("_TextureSpeed", 64, 4), P("_DistortionIntensity", 80, 1), P("_DistortionSpeed", 96, 4), P("_TextureIntensity", 112, 1) });
            }
            else if (kind == MonoToSpiCameraSurfaceKind.Cubemap)
            {
                Fields(groups[0], name, false, new[] { P("_DisplacementTexture_ST", 32, 4) });
                Fields(groups[2], name, false, new[] { P("_Color", 0, 4), P("_FresnelExp", 16, 1), P("_DisplacementIntensity", 20, 1), P("_ScrollSpeed", 24, 1), P("_TextureIntensity", 28, 1) });
            }
            else if (kind == MonoToSpiCameraSurfaceKind.Transparency)
                Fields(groups[1], name, false, new[] { P("_Color", 0, 4), P("_FresnelExp", 16, 1), P("_OpacityAdd", 20, 1) });
            else Fields(groups[0], name, false, new[] { P("_Color", 32, 4), P("_fresnelsize", 48, 1) });
            var channels = Field(record, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0, "Unqualified camera-only surface pixel channels");
            var textures = Items(record, "m_TextureParams");
            var resources = kind == MonoToSpiCameraSurfaceKind.Inverted ? new[] { P("_DistortionTexture", 1, 2), P("_Texture", 0, 2) }
                : kind == MonoToSpiCameraSurfaceKind.Cubemap ? new[] { P("_DisplacementTexture", 0, 2), P("_Cubemap", 1, 4) } : new Tuple<string, int, int>[0];
            Require(textures.Count == resources.Length && textures.Select((texture, i) => name(Number(texture, "m_NameIndex")) == resources[i].Item1
                && Number(texture, "m_Index") == i && Number(texture, "m_SamplerIndex") == resources[i].Item2 && Number(texture, "m_Dim") == resources[i].Item3
                && !Field(texture, "m_MultiSampled").AsBool).All(match => match), "Unqualified original camera-only surface resource/sampler cohort");
            var masks = kind == MonoToSpiCameraSurfaceKind.Inverted ? new[] { new[] { 0, 0, 15, 15 }, new[] { 2, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 1, 7, 6, 3, 1, 3, 1 } }
                : kind == MonoToSpiCameraSurfaceKind.Cubemap ? new[] { new[] { 0, 0, 15 }, new[] { 2, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 15 } }
                : kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { new[] { 0, 0, 0, 0, 7, 0, 0, 0, 0 }, new[] { 7, 3 } }
                : new[] { new[] { 0, 0, 7, 1 }, new[] { 0, 0, 0, 0, 7, 0, 0, 0, 0 } };
            return new MonoToSpiCameraSurfaceFragmentPlan(kind, masks.Select((mask, slot) => new ConstantBufferSlot(slot, mask.Length, mask)));
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex, AssetTypeValueField record, Func<long, string> name)
        {
            bool textured = vertex ? Number(Field(record, "m_Channels"), "m_SourceMap") == 19 : Textured(FragmentPlan(record, name).Kind);
            var expected = vertex ? textured ? new[] { P("POSITION", 15, 15), P("NORMAL", 7, 7), P("TEXCOORD", 3, 3) }
                : new[] { P("POSITION", 15, 15), P("NORMAL", 7, 7) }
                : textured ? new[] { P("SV_POSITION", 15, 0), P("TEXCOORD", 3, 3), P("TEXCOORD", 15, 7), P("TEXCOORD", 7, 7) }
                : new[] { P("SV_POSITION", 15, 0), P("TEXCOORD", 15, 7), P("TEXCOORD", 7, 7) };
            Require(report.OriginalInputs.Count == expected.Length && !report.UsesFragmentDiscard && !report.WritesFragmentDepth,
                "Unqualified camera-only surface original input/control shape");
            for (int i = 0; i < expected.Length; i++)
            {
                var input = report.OriginalInputs[i]; var field = expected[i];
                Require(input.Semantic == field.Item1 && input.SemanticIndex == (vertex || i == 0 ? 0 : i - 1)
                    && input.SystemValue == (!vertex && i == 0 ? 1 : 0) && input.ComponentType == 3 && input.Register == i
                    && input.SignatureMask == field.Item2 && input.UsedMask == field.Item3 && input.DeclaredMask == field.Item3 && input.ConsumedMask == field.Item3,
                    "Unqualified camera-only surface original input: " + field.Item1);
            }
        }

        internal static void RequirePair(byte[] vertex, byte[] fragment, MonoToSpiSurfacePlan vertexPlan, MonoToSpiCameraSurfaceFragmentPlan fragmentPlan)
        {
            var proof = D3D11MonoToSpiRetargeter.ConvertCameraSurfaceFragment(fragment, vertex, fragmentPlan);
            RequireProgram(proof.RejectionKind, "Camera-only surface original selector link: " + string.Join("; ", proof.Diagnostics));
        }

        internal static void AddCameraMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var plan = FragmentPlan(record, name); var source = Items(record, "m_ConstantBuffers")[plan.CameraBuffer];
            var group = source.Clone(); var camera = Items(group, "m_VectorParams").Single(field => name(Number(field, "m_NameIndex")) == "_WorldSpaceCameraPos");
            SetNumber(Field(camera, "m_NameIndex"), index("unity_StereoWorldSpaceCameraPos")); SetNumber(Field(camera, "m_Index"), 1024); SetNumber(Field(camera, "m_ArraySize"), 2);
            ReplaceArray(Array(Field(group, "m_VectorParams")), new List<AssetTypeValueField> { camera });
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            var binding = Items(record, "m_ConstantBufferBindings")[plan.CameraBuffer].Clone();
            SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), plan.StereoCameraBuffer);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        internal static byte[] AddCameraBinding(byte[] original, MonoToSpiCameraSurfaceFragmentPlan plan)
        {
            // The empty group and ordinary resource bindings do not consume native CB slots.
            int cursor = 0;
            int Integer() { int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            string Name() { int length = Integer(); string value = Encoding.UTF8.GetString(original, cursor, length); cursor = (cursor + length + 3) & ~3; return value; }
            string[] buffers = Textured(plan.Kind) ? new[] { "$Globals", "UnityPerCamera", "Props" }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Transparency ? new[] { "UnityPerCamera", "Props" } : new[] { "$Globals", "UnityPerCamera" };
            var resources = plan.Kind == MonoToSpiCameraSurfaceKind.Inverted
                ? new[] { Tuple.Create("_DistortionTexture", 1, 4), Tuple.Create("_Texture", 0, 4) }
                : plan.Kind == MonoToSpiCameraSurfaceKind.Cubemap
                ? new[] { Tuple.Create("_DisplacementTexture", 0, 4), Tuple.Create("_Cubemap", 1, 8) } : new Tuple<string, int, int>[0];
            RequireValid(plan.Buffers.Count == buffers.Length && plan.StereoCameraBuffer == buffers.Length,
                "Unexpected qualified camera-only surface binding plan");
            Integer(); int channels = Integer(); cursor += channels * 8;
            int groupCountAt = cursor; int groups = Integer();
            RequireValid(groups == buffers.Length + 1, "Unexpected camera-only surface envelope group count");
            for (int i = 0; i < groups; i++)
            {
                string group = Name(); int size = Integer(); int fields = Integer();
                RequireValid(group == (i == 0 ? "" : buffers[i - 1]) && size == (i == 0 ? 0 : plan.Buffers[i - 1].Rows * 16)
                    && (i != 0 || fields == 0), "Unexpected camera-only surface envelope group order/layout");
                for (int field = 0; field < fields; field++) { Name(); cursor += 24; }
                RequireValid(Integer() == 0, "Unexpected camera-only surface envelope structures");
            }
            int bindingCountAt = cursor; int bindings = Integer();
            RequireValid(bindings == resources.Length + buffers.Length, "Unexpected camera-only surface envelope binding count");
            for (int i = 0; i < resources.Length; i++)
                RequireValid(Name() == resources[i].Item1 && Integer() == 0 && Integer() == i
                    && Integer() == resources[i].Item2 && Integer() == resources[i].Item3,
                    "Unexpected camera-only surface envelope resource binding");
            for (int i = 0; i < buffers.Length; i++)
                RequireValid(Name() == buffers[i] && Integer() == 1 && Integer() == i && Integer() == 0,
                    "Unexpected camera-only surface envelope native binding");
            RequireValid(cursor == original.Length, "Unexpected camera-only surface trailing bindings");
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
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(plan.StereoCameraBuffer); writer.Write(0);
                return stream.ToArray();
            }
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiCameraSurfaceSelection", "OriginalCameraSurfaceSelectors",
                "UNFULFILLED original2019.3.2f1 camera-only surface selection. Preserve8VS/4PS SM4/tier3/requirements227, all DIRECTIONAL/LIGHTPROBE_SH/SHADOWS_SCREEN selectors and VS-only VERTEXLIGHT_ON. Original links are VS0/4->PS8,1/5->9,2/6->10,3/7->11. Preserve authored true capability for textured/opacity cohorts and false capability for the simple color/exponent cohort, always false procedural flag. No executable source instance-ID or instancing selector is qualified. Preserve native keyword precedence, every original record, pass state, capability, ordered dependency PPtr and fallback selection. No object-instance producer, feature cross-product, dependency replacement or runtime admission is supplied.");
            yield return new ShaderRuntimeRequirement("MonoToSpiCameraSurfaceBindings", "UnityStereoViewBuffer",
                "UNFULFILLED complete original native draw/camera/time production and paired-eye delivery. RetainVS cb0 Draw176 ObjectToWorld0/WorldToObject64, all words/padding, original POSITION.w/normal math and native precedence. VS cb1 Frame368 VP272 maps to native stereo1056 VP[2]512 with64-byte eye stride. Retain complete original PS Camera144 at cb1 (cb0 for opacity); only camera.xyz64 reads move to added stereo1056 cb3 for textured cohorts or cb2 for resource-free cohorts, camera[2]1024 with16-byte eye stride. Preserve Time.y only where originally declared in the two textured cohorts, same frame/pause/time-scale/update lifetime for both eyes. Native camera, VP and rasterizer layer must agree. Matching names/offsets prove no producer, ABI or GPU delivery. No derived camera/matrices, clock, alias group, defaults, native service or OPTIONS3 admission is supplied.");
            yield return new ShaderRuntimeRequirement("MonoToSpiCameraSurfaceMaterialDraw", "OriginalCameraSurfaceMaterial",
                "UNFULFILLED original material/resource/mesh/draw ownership. Preserve entire Globals64+Props128 inverted layout, Globals48+Props32 cubemap layout, Props32 opacity layout or Globals64 simple layout, original authored attributes/defaults/overrides, unconsumed properties and unread words. Retain both original Texture2D/sampler pairs or displacement Texture2D plus ordinary cubemap with exact slots, dimensions, transforms, encoding and lifetime; no resources are introduced for resource-free cohorts. Preserve original UV, division/floor/comparison/bit gates, sampling, Fresnel/exponent/distortion/color/glow/opacity arithmetic and every raster/blend/depth/stencil/draw-order/dependency choice. No replacement material, texture, capture, native provider, scheduler or registration is supplied.");
        }
    }
}
