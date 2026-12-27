using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiMatCapProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
            => Items(Field(pass, "progFragment"), "m_SubPrograms").Any(record =>
                Items(record, "m_TextureParams").Any(texture => name(Number(texture, "m_NameIndex")) == "_MatCapTexture")
                && Items(record, "m_ConstantBuffers").Any(group => name(Number(group, "m_NameIndex")) == "UnityPerFrame"
                    && Items(group, "m_MatrixParams").Any(matrix => name(Number(matrix, "m_NameIndex")) == "unity_MatrixV")));

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length >= 1 && vertices.Length <= 3 && fragments.Length == vertices.Length
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original MatCap owner/capability cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.Count == 2 && tags.SelectMany(tag => new[] { Text(tag, "first"), Text(tag, "second") })
                .SequenceEqual(new[] { "LIGHTMODE", "FORWARDBASE", "RenderType", "Opaque" })
                && !Field(Field(pass, "m_State"), "lighting").AsBool, "Unqualified original MatCap pass routing");
            var types = new Dictionary<string, int> {
                { "_Color", 0 }, { "_CustomColors", 2 }, { "_MatCapTexture", 4 }, { "_Grayscale", 2 },
                { "_ColormaskRange", 2 }, { "_Glow", 2 }, { "_ColormaskFuzziness", 2 }, { "_Contrast", 2 }, { "_LightSoftness", 2 } };
            Require(properties.Count == types.Count && types.All(field => properties.TryGetValue(field.Key, out var property)
                && Number(property, "m_Type") == field.Value && Number(property, "m_Flags") == 0
                && Number(Field(property, "m_DefTexture"), "m_TexDim") == (field.Value == 4 ? 2 : 1)),
                "Unqualified original MatCap material properties");
            for (int i = 0; i < vertices.Length; i++)
            {
                var keys = Items(vertices[i], "m_GlobalKeywordIndices").Select(key => name(Number(key))).ToArray();
                Require(i == 0 ? keys.Length == 0 : i == 1 && vertices.Length == 2
                    ? keys.SequenceEqual(new[] { "_GRAYSCALE_ON" }) || keys.SequenceEqual(new[] { "_CUSTOMCOLORS_ON", "_GRAYSCALE_ON" })
                    : keys.SequenceEqual(i == 1 ? new[] { "_GRAYSCALE_ON" } : new[] { "_CUSTOMCOLORS_ON", "_GRAYSCALE_ON" }),
                    "Unqualified original MatCap static selectors");
                foreach (bool vertex in new[] { true, false })
                {
                    var record = (vertex ? vertices : fragments)[i];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(key => name(Number(key))).SequenceEqual(keys)
                        && Items(record, "m_LocalKeywordIndices").Count == 0 && Number(record, "m_ShaderHardwareTier") == 3
                        && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderRequirements") == 227
                        && Number(record, "m_BlobIndex") == (vertex ? i : vertices.Length + i),
                        "Unqualified original MatCap selector/model/tier/program order");
                    if (vertex) VertexPlan(record, name); else FragmentPlan(record, name);
                }
            }
        }

        private static List<AssetTypeValueField> Groups(AssetTypeValueField record, Func<long, string> name, bool vertex)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported MatCap loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == 2 && bindings.Count == 2, "Unqualified MatCap group/binding count");
            for (int slot = 0; slot < 2; slot++)
                Require(name(Number(groups[slot], "m_NameIndex")) == (slot == 1 ? "UnityPerFrame" : vertex ? "UnityPerDraw" : "$Globals")
                    && Number(groups[slot], "m_Size") == (slot == 1 ? 368 : vertex ? 176 : 80)
                    && Number(bindings[slot], "m_NameIndex") == Number(groups[slot], "m_NameIndex")
                    && Number(bindings[slot], "m_Index") == slot && Items(groups[slot], "m_StructParams").Count == 0,
                    "Unqualified MatCap original group/binding order");
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 11 : 0) && pairs.Count == (vertex ? 2 : 0)
                && pairs.Select((pair, i) => Number(pair, "source") == i && Number(pair, "target") == i).All(match => match),
                "Unqualified original MatCap mesh channels");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1), "Unqualified original MatCap resource count");
            if (!vertex) Require(name(Number(textures[0], "m_NameIndex")) == "_MatCapTexture"
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0
                && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool,
                "Unqualified original MatCap Texture2D/sampler");
            return groups;
        }

        private static void Fields(AssetTypeValueField group, Func<long, string> name, bool matrix, Tuple<string, int, int>[] expected)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0,
                "Unqualified MatCap original field count");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3
                    && Number(fields[i], "m_Type") == 0 && Number(fields[i], "m_ArraySize") == 0,
                    "Unqualified MatCap original Float32 field: " + expected[i].Item1);
        }

        internal static MonoToSpiSurfacePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Groups(record, name, true);
            Fields(groups[0], name, true, new[] { Tuple.Create("unity_ObjectToWorld", 0, 4), Tuple.Create("unity_WorldToObject", 64, 4) });
            Fields(groups[1], name, true, new[] { Tuple.Create("unity_MatrixVP", 272, 4) });
            return new MonoToSpiSurfacePlan(1, new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0)) });
        }

        internal static MonoToSpiMatCapFragmentPlan FragmentPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Groups(record, name, false);
            Fields(groups[0], name, false, new[] { Tuple.Create("_Color", 32, 4), Tuple.Create("_Glow", 48, 1),
                Tuple.Create("_ColormaskRange", 52, 1), Tuple.Create("_ColormaskFuzziness", 56, 1),
                Tuple.Create("_LightSoftness", 60, 1), Tuple.Create("_Contrast", 64, 1) });
            Fields(groups[1], name, true, new[] { Tuple.Create("unity_MatrixV", 144, 4) });
            return new MonoToSpiMatCapFragmentPlan(new[] { new ConstantBufferSlot(0, 5, new[] { 0, 0, 15, 15, 1 }),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 9 && row <= 11 ? 3 : 0)) });
        }

        internal static void RewriteFragmentMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            var group = Items(record, "m_ConstantBuffers").Single(buffer => name(Number(buffer, "m_NameIndex")) == "UnityPerFrame");
            var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
            var matrix = Items(group, "m_MatrixParams").Single();
            SetNumber(Field(matrix, "m_NameIndex"), index("unity_StereoMatrixV"));
            SetNumber(Field(matrix, "m_Index"), 256); SetNumber(Field(matrix, "m_ArraySize"), 2);
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056);
            SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex"));
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex)
        {
            var expected = vertex ? new[] { Tuple.Create("POSITION", 15, 7, 0), Tuple.Create("COLOR", 15, 0, 0), Tuple.Create("NORMAL", 7, 7, 0) }
                : new[] { Tuple.Create("SV_POSITION", 15, 0, 1), Tuple.Create("TEXCOORD", 15, 7, 0) };
            Require(report.OriginalInputs.Count == expected.Length && !report.UsesFragmentDiscard && !report.WritesFragmentDepth,
                "Unqualified MatCap original input/control shape");
            for (int i = 0; i < expected.Length; i++)
            {
                var input = report.OriginalInputs[i]; var field = expected[i];
                Require(input.Semantic == field.Item1 && input.SemanticIndex == (!vertex && i == 1 ? 1 : 0)
                    && input.SystemValue == field.Item4 && input.ComponentType == 3 && input.Register == i
                    && input.SignatureMask == field.Item2 && input.UsedMask == field.Item3
                    && input.DeclaredMask == field.Item3 && input.ConsumedMask == field.Item3,
                    "Unqualified MatCap original input: " + field.Item1);
            }
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiMatCapSelection", "OriginalMatCapSelectors",
                "UNFULFILLED original 2019.3.2f1 selection and instancing capability. Preserve every original paired SM4/tier3/requirements227 MONO selector, including grayscale and custom-color features, source instancing capability and false procedural flag. The capability flag supplies no missing executable object-instancing variants. Only added SPI variants may use the compatibility keyword after native obligations are fulfilled; no original selector, pass state, fallback or dependency may be substituted or dropped.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiMatCapBindings", "UnityStereoViewBuffer",
                "UNFULFILLED original native draw and same-eye view delivery. Preserve complete VS cb0 UnityPerDraw/176, ObjectToWorld at0 and WorldToObject at64, all unread words/padding and native lifetime. Original VS cb1 UnityPerFrame/368 VP at272 becomes native cb1 UnityStereoViewBuffer/1056 StereoMatrixVP[2] at512. Original PS cb1 UnityPerFrame/368 V at144 becomes native cb1 UnityStereoViewBuffer/1056 StereoMatrixV[2] at256; both matrix banks use64-byte eye strides. Preserve complete source matrix words although original PS consumes only first three V rows.xy. VP, V and rasterizer layer must refer to the same native eye. Names and layouts are not proof of ABI, matrix producer, GPU binding or OPTIONS3 layer support. No matrix derivation, shared-eye substitution, defaults, alias producer or runtime admission is supplied.", 0, 0);
            yield return new ShaderRuntimeRequirement("MonoToSpiMatCapMaterialDraw", "OriginalMatCapTexture",
                "UNFULFILLED original material, mesh, resource and draw ownership. Preserve complete PS cb0 $Globals/80, all authored properties/defaults/overrides, Color including alpha, Glow, colormask range/fuzziness, LightSoftness and Contrast, unread words and padding. Preserve the ordinary MatCap Texture2D/sampler, POSITION.xyz, unused color signature, NORMAL.xyz, original normal math, static grayscale/color selection and all original sample/fuzziness/exponent/color arithmetic. Preserve source-equivalent complete Frame/368 and Draw/176 native data before per-eye packing, original opaque FORWARDBASE state, targets, ordering and lifetime. No replacement material/resource, scheduler, native registration or runtime admission is supplied.", 0, 0);
        }
    }
}
