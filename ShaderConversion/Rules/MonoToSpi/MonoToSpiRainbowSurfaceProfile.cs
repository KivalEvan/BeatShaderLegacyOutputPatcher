using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiRainbowSurfaceProfile
    {
        internal const string VertexFeature = "VERTEXLIGHT_ON";

        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms");
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count == 8 && fragments.Count == 4 && fragments.All(record =>
                Items(record, "m_ConstantBuffers").Select(group => name(Number(group, "m_NameIndex")))
                    .SequenceEqual(new[] { "UnityPerCamera", "Props" })
                && Number(Items(record, "m_ConstantBuffers")[1], "m_Size") == 48);
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length == 8 && fragments.Length == 4
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original rainbow surface owner");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            var expectedTags = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "IGNOREPROJECTOR", "true" }, { "LIGHTMODE", "FORWARDBASE" }, { "QUEUE", "Transparent" },
                { "RenderType", "Transparent" }, { "SHADOWSUPPORT", "true" }
            };
            Require(tags.Count == expectedTags.Count && tags.Select(tag => Text(tag, "first")).Distinct(StringComparer.Ordinal).Count() == expectedTags.Count
                && tags.All(tag => expectedTags.TryGetValue(Text(tag, "first"), out var value)
                && Text(tag, "second") == value) && !Field(Field(pass, "m_State"), "lighting").AsBool,
                "Rainbow surface requires its original transparent ForwardBase pass");
            foreach (var records in new[] { vertices, fragments })
                for (int i = 0; i < records.Length; i++)
                {
                    var keywords = new List<string> { "DIRECTIONAL" };
                    if ((i & 1) != 0) keywords.Add("LIGHTPROBE_SH");
                    if ((i & 2) != 0) keywords.Add("SHADOWS_SCREEN");
                    if ((i & 4) != 0) keywords.Add(VertexFeature);
                    var record = records[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(keyword => name(Number(keyword))).SequenceEqual(keywords)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (records == vertices ? 15 : 17)
                        && Number(record, "m_ShaderRequirements") == 227,
                        "Unqualified rainbow surface selectors/model/tier/requirements");
                }
            var types = new[] { Tuple.Create("_Color", 0), Tuple.Create("_CustomColors", 2), Tuple.Create("_Glow", 3),
                Tuple.Create("_Rainbow", 2), Tuple.Create("_Size", 2), Tuple.Create("_Speed", 2), Tuple.Create("_Rotate", 2),
                Tuple.Create("_FresnelStrength", 2), Tuple.Create("_Fresnel", 2), Tuple.Create("_Cutoff", 3) };
            Require(properties.Count == types.Length, "Rainbow surface requires its complete authored property cohort");
            foreach (var item in types)
                Require(properties.TryGetValue(item.Item1, out var property) && Number(property, "m_Type") == item.Item2
                    && Number(property, "m_Flags") == (item.Item1 == "_Cutoff" ? 1 : 0),
                    "Unqualified rainbow surface authored property: " + item.Item1);
            foreach (var vertex in vertices) VertexPlan(vertex, name);
            foreach (var fragment in fragments) FragmentPlan(fragment, name);
        }

        internal static MonoToSpiSurfacePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiSurfacePlan(1, Buffers(record, true, name));

        internal static MonoToSpiRainbowSurfaceFragmentPlan FragmentPlan(AssetTypeValueField record, Func<long, string> name)
            => new MonoToSpiRainbowSurfaceFragmentPlan(Buffers(record, false, name));

        private static List<ConstantBufferSlot> Buffers(AssetTypeValueField record, bool vertex, Func<long, string> name)
        {
            foreach (string key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers", "m_TextureParams" })
                Require(Items(record, key).Count == 0, "Rainbow surface cannot declare loose/structured/resource bindings");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] semantics = vertex ? new[] { "UnityPerDraw", "UnityPerFrame" } : new[] { "UnityPerCamera", "Props" };
            int[] sizes = vertex ? new[] { 176, 368 } : new[] { 144, 48 };
            Require(groups.Count == 2 && bindings.Count == 2
                && groups.Select(group => name(Number(group, "m_NameIndex"))).SequenceEqual(semantics)
                && bindings.Select(binding => Number(binding, "m_NameIndex")).Distinct().Count() == 2,
                "Unqualified rainbow surface original groups/bindings");
            var buffers = new List<ConstantBufferSlot>();
            for (int slot = 0; slot < 2; slot++)
            {
                var group = groups[slot]; var bound = bindings.Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == slot && Number(group, "m_Size") == sizes[slot]
                    && Items(group, "m_StructParams").Count == 0, "Unqualified rainbow surface original group layout");
                var fields = vertex ? slot == 0 ? new[] { Tuple.Create("unity_ObjectToWorld", 0, 4), Tuple.Create("unity_WorldToObject", 64, 4) }
                    : new[] { Tuple.Create("unity_MatrixVP", 272, 4) }
                    : slot == 0 ? new[] { Tuple.Create("_Time", 0, 4), Tuple.Create("_WorldSpaceCameraPos", 64, 3) }
                    : new[] { Tuple.Create("_Speed", 0, 1), Tuple.Create("_Size", 4, 1), Tuple.Create("_Rotate", 8, 1),
                        Tuple.Create("_Color", 16, 4), Tuple.Create("_FresnelStrength", 32, 1), Tuple.Create("_Rainbow", 36, 1),
                        Tuple.Create("_Glow", 40, 1), Tuple.Create("_Fresnel", 44, 1) };
                var actual = Items(group, vertex ? "m_MatrixParams" : "m_VectorParams");
                Require(actual.Count == fields.Length && Items(group, vertex ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                    "Unqualified rainbow surface original field cohort");
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = actual[i]; var expected = fields[i];
                    Require(name(Number(field, "m_NameIndex")) == expected.Item1 && Number(field, "m_Index") == expected.Item2
                        && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0
                        && Number(field, vertex ? "m_RowCount" : "m_Dim") == expected.Item3,
                        "Unqualified rainbow surface original Float32 field: " + expected.Item1);
                }
                int s = slot;
                var masks = Enumerable.Range(0, sizes[slot] / 16).Select(row => vertex
                    ? s == 0 ? row < 4 ? 15 : row < 7 ? 7 : 0 : row >= 17 && row <= 20 ? 15 : 0
                    : s == 0 ? row == 0 ? 2 : row == 4 ? 7 : 0 : row == 2 ? 15 : 7);
                buffers.Add(new ConstantBufferSlot(slot, sizes[slot] / 16, masks));
            }
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 19 : 0) && pairs.Count == (vertex ? 3 : 0)
                && pairs.Select((pair, index) => Number(pair, "source") == new[] { 0, 1, 4 }[index]
                    && Number(pair, "target") == new[] { 0, 1, 5 }[index]).All(match => match),
                "Unqualified rainbow surface original mesh channels");
            return buffers;
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex)
        {
            var expected = vertex ? new[] { Tuple.Create("POSITION", 15, 15, 0), Tuple.Create("NORMAL", 7, 7, 0), Tuple.Create("TEXCOORD", 3, 3, 0) }
                : new[] { Tuple.Create("SV_POSITION", 15, 0, 1), Tuple.Create("TEXCOORD", 3, 3, 0), Tuple.Create("TEXCOORD", 15, 7, 0), Tuple.Create("TEXCOORD", 7, 7, 0) };
            Require(report.OriginalInputs.Count == expected.Length && !report.UsesFragmentDiscard && !report.WritesFragmentDepth,
                "Unqualified rainbow surface original input/control shape");
            for (int i = 0; i < expected.Length; i++)
            {
                var input = report.OriginalInputs[i]; var field = expected[i];
                Require(input.Semantic == field.Item1 && input.SemanticIndex == (!vertex && i >= 1 ? i - 1 : 0)
                    && input.SystemValue == field.Item4 && input.ComponentType == 3 && input.Register == i
                    && input.SignatureMask == field.Item2 && input.UsedMask == field.Item3
                    && input.DeclaredMask == field.Item3 && input.ConsumedMask == field.Item3,
                    "Unqualified rainbow surface original input: " + field.Item1);
            }
        }

        internal static void RequirePair(byte[] vertex, byte[] fragment, MonoToSpiSurfacePlan vertexPlan,
            MonoToSpiRainbowSurfaceFragmentPlan fragmentPlan)
        {
            var vs = new ProgramRetargetingPlan(1, vertexPlan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var ps = new ProgramRetargetingPlan(0, fragmentPlan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], forwardEye: true);
            var proof = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vs, fragment, ps);
            RequireProgram(proof.RejectionKind, "Rainbow surface original selector link: " + string.Join("; ", proof.Diagnostics));
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiRainbowSurfaceSelection", "OriginalRainbowSurfaceSelectors",
                "UNFULFILLED original2019.3.2f1 surface selection and instancing capability. Preserve8VS and4PS SM4/tier3/requirements227 records, empty locals and true m_HasInstancingVariant with false procedural flag. Match DIRECTIONAL plus optional LIGHTPROBE_SH/SHADOWS_SCREEN; project only VS-only VERTEXLIGHT_ON for links VS0/4->PS8,1/5->9,2/6->10,3/7->11, retaining every original selector. This capability flag does not qualify executable source object/procedural instancing: source instance-ID inputs and instancing selectors are absent. Preserve original feature production, native keyword precedence, pass/dependency/fallback choice and capability semantics. No dropped records, deduplication, cross-product, native object-instance producer, dependency substitution or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiRainbowSurfaceBindings", "UnityStereoViewBuffer",
                "UNFULFILLED source-equivalent native draw, camera, time and paired-eye delivery. VS cb0 UnityPerDraw/176 retains ObjectToWorld Float32x4x4 at0, WorldToObject at64, complete words/unread rows/padding and native ownership/lifetime; preserve POSITION.w world-position, once-added clip translation and original DP3/RSQ normal math. VS cb1 UnityPerFrame/368 VP at272 becomes native cb1 UnityStereoViewBuffer/1056 StereoMatrixVP[2] at512 with64-byte eye stride. PS cb0 UnityPerCamera/144 retains Time vec4 at0 and CameraPos xyz at64 including all original words; only camera.xyz reads move to added native PS cb2/1056 StereoWorldSpaceCameraPos[2] xyz at1024 with16-byte eye stride. Original camera metadata remains present and unread by addedPS. Time.y retains the original frame/time-scale/pause/update/lifetime and the same value for both eyes; camera and VP must match the rasterizer eye/layer. Matching names/offsets do not prove target ABI, producers or GPU delivery. No camera/matrix derivation, shared-eye replacement, clock, native defaults or provider is supplied; native instance parity and OPTIONS3 layer delivery remain unfulfilled.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiRainbowSurfaceProperties", "Props",
                "UNFULFILLED original material/native precedence and draw lifetime. Preserve complete PS cb1 Props/48: Speed0, Size4, Rotate8, Color.xyzw16, FresnelStrength32, Rainbow36, Glow40 and Fresnel44, all Float32, including unread Color.a and padding. Retain every authored property/attribute/default and unconsumed CustomColors/Cutoff; defaults are not delivery proof. Native time/camera/matrices cannot become authored overrides. Preserve UV/world/normal inputs, original FRC/periodic-color/Fresnel/exponent/color/Glow-alpha arithmetic, transparent FORWARDBASE raster/blend/depth/stencil state, draw order and every original dependency/fallback occurrence. This cohort has no texture or replacement resource producer. No custom material buffer, host lighting, scheduler, resolver or runtime registration is supplied.", 0, 0);
        }
    }
}
