using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class MonoToSpiViewOnlyMatCapProfile
    {
        internal static bool IsCandidate(AssetTypeValueField pass, Func<long, string> name)
        {
            var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms"); var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms");
            return vertices.Count >= 1 && vertices.Count <= 2 && fragments.Count == vertices.Count && fragments.All(record => CandidateKind(record, name).HasValue);
        }

        private static MonoToSpiViewOnlyMatCapKind? CandidateKind(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Items(record, "m_ConstantBuffers");
            if (!groups.Select(group => name(Number(group, "m_NameIndex"))).SequenceEqual(new[] { "$Globals", "UnityPerFrame" })) return null;
            var fields = Items(groups[0], "m_VectorParams").Select(field => name(Number(field, "m_NameIndex"))).ToArray();
            if (Number(groups[0], "m_Size") == 64 && fields.SequenceEqual(new[] { "_Color", "_EmissionStrength" }))
                return Items(record, "m_GlobalKeywordIndices").Any(key => name(Number(key)) == "_GRAYSCALE_ON") ? MonoToSpiViewOnlyMatCapKind.EmissionGrayscale : MonoToSpiViewOnlyMatCapKind.Emission;
            if (Number(groups[0], "m_Size") == 64 && fields.SequenceEqual(new[] { "_Color", "_Glow" })) return MonoToSpiViewOnlyMatCapKind.Glow;
            if (Number(groups[0], "m_Size") == 96 && fields.SequenceEqual(new[] { "_glow", "_MatCapTexture_ST", "_Color", "_Brightness" })) return MonoToSpiViewOnlyMatCapKind.Brightness;
            return null;
        }

        internal static void RequireOwner(string version, AssetTypeValueField pass, AssetTypeValueField[] vertices,
            AssetTypeValueField[] fragments, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2019.3.2f1" && vertices.Length >= 1 && vertices.Length <= 2 && fragments.Length == vertices.Length
                && Number(pass, "m_ProgramMask") == 6 && Field(pass, "m_HasInstancingVariant").AsBool
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool, "Unqualified original view-only MatCap owner/capability");
            var kind = FragmentPlan(fragments[0], name).Kind;
            Require(kind != MonoToSpiViewOnlyMatCapKind.EmissionGrayscale && (kind != MonoToSpiViewOnlyMatCapKind.Glow || vertices.Length == 1)
                && (kind != MonoToSpiViewOnlyMatCapKind.Brightness || vertices.Length == 2), "Unqualified view-only MatCap original record cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            Require(tags.SelectMany(tag => new[] { Text(tag, "first"), Text(tag, "second") }).SequenceEqual(kind == MonoToSpiViewOnlyMatCapKind.Glow
                ? new[] { "RenderType", "Opaque" } : new[] { "LIGHTMODE", "FORWARDBASE", "RenderType", "Opaque" })
                && !Field(Field(pass, "m_State"), "lighting").AsBool, "Unqualified original view-only MatCap pass routing");
            var expected = kind == MonoToSpiViewOnlyMatCapKind.Emission
                ? new[] { P("_Color", 0), P("_CustomColors", 2), P("_EmissionStrength", 2), P("_MatCapImage", 4, 4), P("_Grayscale", 2) }
                : kind == MonoToSpiViewOnlyMatCapKind.Glow ? new[] { P("_Matcap", 4), P("_Color", 0), P("_CustomColors", 2), P("_Glow", 3) }
                : new[] { P("_MatCapTexture", 4), P("_Color", 0), P("_Brightness", 3), P("_glow", 3), P("_CustomColors", 2) };
            Require(properties.Count == expected.Length && expected.All(item => properties.TryGetValue(item.Item1, out var property)
                && Number(property, "m_Type") == item.Item2 && Number(property, "m_Flags") == item.Item3
                && Number(Field(property, "m_DefTexture"), "m_TexDim") == (item.Item2 == 4 ? 2 : 1)), "Unqualified view-only MatCap authored property cohort");
            for (int i = 0; i < vertices.Length; i++)
                foreach (bool vertex in new[] { true, false })
                {
                    var record = (vertex ? vertices : fragments)[i];
                    var globals = i == 1 && kind == MonoToSpiViewOnlyMatCapKind.Emission ? new[] { "_GRAYSCALE_ON" } : new string[0];
                    var locals = i == 1 && kind == MonoToSpiViewOnlyMatCapKind.Brightness ? new[] { "_CUSTOMCOLORS_ON" } : new string[0];
                    Require(Items(record, "m_GlobalKeywordIndices").Select(key => name(Number(key))).SequenceEqual(globals)
                        && Items(record, "m_LocalKeywordIndices").Select(key => name(Number(key))).SequenceEqual(locals)
                        && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                        && Number(record, "m_ShaderRequirements") == 227 && Number(record, "m_BlobIndex") == (vertex ? i : vertices.Length + i),
                        "Unqualified original view-only MatCap selector/model/order");
                    if (vertex) VertexPlan(record, name);
                    else Require(FragmentPlan(record, name).Kind == (i == 1 && kind == MonoToSpiViewOnlyMatCapKind.Emission ? MonoToSpiViewOnlyMatCapKind.EmissionGrayscale : kind),
                        "View-only MatCap pixel cohorts cannot be mixed");
                }
        }

        private static Tuple<string, int, int> P(string name, int type, int flags = 0) => Tuple.Create(name, type, flags);

        private static List<AssetTypeValueField> Groups(AssetTypeValueField record, Func<long, string> name, bool vertex, int materialBytes)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported view-only MatCap loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == 2 && bindings.Count == 2, "Unqualified view-only MatCap group/binding count");
            for (int slot = 0; slot < 2; slot++)
                Require(name(Number(groups[slot], "m_NameIndex")) == (slot == 1 ? "UnityPerFrame" : vertex ? "UnityPerDraw" : "$Globals")
                    && Number(groups[slot], "m_Size") == (slot == 1 ? 368 : vertex ? 176 : materialBytes)
                    && Number(bindings[slot], "m_NameIndex") == Number(groups[slot], "m_NameIndex") && Number(bindings[slot], "m_Index") == slot
                    && Items(groups[slot], "m_StructParams").Count == 0, "Unqualified view-only MatCap original groups/bindings");
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 11 : 0) && pairs.Count == (vertex ? 2 : 0)
                && pairs.Select((pair, i) => Number(pair, "source") == i && Number(pair, "target") == i).All(match => match), "Unqualified view-only MatCap mesh channels");
            return groups;
        }

        private static void Fields(AssetTypeValueField group, Func<long, string> name, bool matrix, Tuple<string, int, int>[] expected)
        {
            var fields = Items(group, matrix ? "m_MatrixParams" : "m_VectorParams");
            Require(fields.Count == expected.Length && Items(group, matrix ? "m_VectorParams" : "m_MatrixParams").Count == 0, "Unqualified view-only MatCap field cohort");
            for (int i = 0; i < fields.Count; i++)
                Require(name(Number(fields[i], "m_NameIndex")) == expected[i].Item1 && Number(fields[i], "m_Index") == expected[i].Item2
                    && Number(fields[i], matrix ? "m_RowCount" : "m_Dim") == expected[i].Item3 && Number(fields[i], "m_Type") == 0 && Number(fields[i], "m_ArraySize") == 0,
                    "Unqualified view-only MatCap Float32 field: " + expected[i].Item1);
        }

        internal static MonoToSpiSurfacePlan VertexPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var groups = Groups(record, name, true, 0);
            Fields(groups[0], name, true, new[] { P("unity_ObjectToWorld", 0, 4), P("unity_WorldToObject", 64, 4) });
            Fields(groups[1], name, true, new[] { P("unity_MatrixVP", 272, 4) });
            Require(Items(record, "m_TextureParams").Count == 0, "View-only MatCap vertex cannot sample resources");
            return new MonoToSpiSurfacePlan(1, new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(row => row < 4 ? 15 : row < 7 ? 7 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 17 && row <= 20 ? 15 : 0)) });
        }

        internal static MonoToSpiViewOnlyMatCapFragmentPlan FragmentPlan(AssetTypeValueField record, Func<long, string> name)
        {
            var found = CandidateKind(record, name); Require(found.HasValue, "Unqualified view-only MatCap pixel layout"); var kind = found.Value;
            bool brightness = kind == MonoToSpiViewOnlyMatCapKind.Brightness;
            var groups = Groups(record, name, false, brightness ? 96 : 64);
            Fields(groups[0], name, false, brightness ? new[] { P("_glow", 32, 1), P("_MatCapTexture_ST", 48, 4), P("_Color", 64, 4), P("_Brightness", 80, 1) }
                : new[] { P("_Color", 32, 4), P(kind == MonoToSpiViewOnlyMatCapKind.Glow ? "_Glow" : "_EmissionStrength", 48, 1) });
            Fields(groups[1], name, true, new[] { P("unity_MatrixV", 144, 4) });
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == 1 && name(Number(textures[0], "m_NameIndex")) == (brightness ? "_MatCapTexture" : kind == MonoToSpiViewOnlyMatCapKind.Glow ? "_Matcap" : "_MatCapImage")
                && Number(textures[0], "m_Index") == 0 && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2
                && !Field(textures[0], "m_MultiSampled").AsBool, "Unqualified view-only MatCap original Texture2D/sampler");
            return new MonoToSpiViewOnlyMatCapFragmentPlan(kind, new[] {
                new ConstantBufferSlot(0, brightness ? 6 : 4, brightness ? new[] { 0, 0, 1, 3, 7, 1 }
                    : new[] { 0, 0, kind == MonoToSpiViewOnlyMatCapKind.EmissionGrayscale ? 15 : 7, 1 }),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(row => row >= 9 && row <= 11 ? 3 : 0)) });
        }

        internal static void RewriteFragmentMetadata(AssetTypeValueField record, Func<long, string> name, Func<string, long> index)
        {
            FragmentPlan(record, name);
            var group = Items(record, "m_ConstantBuffers")[1]; var binding = Items(record, "m_ConstantBufferBindings")[1];
            var matrix = Items(group, "m_MatrixParams").Single();
            SetNumber(Field(matrix, "m_NameIndex"), index("unity_StereoMatrixV")); SetNumber(Field(matrix, "m_Index"), 256); SetNumber(Field(matrix, "m_ArraySize"), 2);
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer")); SetNumber(Field(group, "m_Size"), 1056); SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex"));
        }

        internal static void RequireInputs(StageConversionReport report, bool vertex, AssetTypeValueField record, Func<long, string> name)
        {
            var expected = vertex ? new[] { P("POSITION", 15, 7), P("COLOR", 15, 0), P("NORMAL", 7, 7) }
                : new[] { P("SV_POSITION", 15, 0), P("TEXCOORD", 15, 7) };
            Require(report.OriginalInputs.Count == expected.Length && !report.UsesFragmentDiscard && !report.WritesFragmentDepth, "Unqualified view-only MatCap original inputs/control");
            int semantic = !vertex && FragmentPlan(record, name).Kind != MonoToSpiViewOnlyMatCapKind.Glow ? 1 : 0;
            for (int i = 0; i < expected.Length; i++)
            {
                var input = report.OriginalInputs[i]; var field = expected[i];
                Require(input.Semantic == field.Item1 && input.SemanticIndex == (!vertex && i == 1 ? semantic : 0)
                    && input.SystemValue == (!vertex && i == 0 ? 1 : 0) && input.ComponentType == 3 && input.Register == i
                    && input.SignatureMask == field.Item2 && input.UsedMask == field.Item3 && input.DeclaredMask == field.Item3 && input.ConsumedMask == field.Item3,
                    "Unqualified view-only MatCap original input: " + field.Item1);
            }
        }

        internal static void RequirePair(byte[] vertex, byte[] fragment, MonoToSpiSurfacePlan vertexPlan, MonoToSpiViewOnlyMatCapFragmentPlan fragmentPlan)
        {
            var proof = D3D11MonoToSpiRetargeter.ConvertViewOnlyMatCapFragment(fragment, vertex, fragmentPlan);
            RequireProgram(proof.RejectionKind, "View-only MatCap original selector link: " + string.Join("; ", proof.Diagnostics));
        }

        internal static IEnumerable<ShaderRuntimeRequirement> Requirements()
        {
            yield return new ShaderRuntimeRequirement("MonoToSpiViewOnlyMatCapSelection", "OriginalViewOnlyMatCapSelectors",
                "UNFULFILLED original2019.3.2f1 view-only MatCap selection. Retain all original1/2 paired VS/PS SM4/tier3/requirements227 records: empty selectors plus original global _GRAYSCALE_ON only for its retained emission cohort, or original local _CUSTOMCOLORS_ON for the brightness cohort. Preserve true instancing capability and false procedural flag without inventing executable object-instancing inputs/variants. Preserve native keyword/material precedence, original pass state, dependency/fallback choices and every original program. No dropped selectors, feature cross-product, capability fulfillment or runtime admission is supplied.");
            yield return new ShaderRuntimeRequirement("MonoToSpiViewOnlyMatCapBindings", "UnityStereoViewBuffer",
                "UNFULFILLED complete original draw/frame production and same-eye V/VP delivery. Retain nativeVS cb0 Draw176 ObjectToWorld0/WorldToObject64, all words/padding and original normal math. VS cb1 Frame368 VP272 maps to native stereo1056 VP[2]512; PS cb1 Frame368 V144 maps to native stereo1056 V[2]256, with64-byte eye strides. Preserve full original matrices even thoughPS consumes V rows9..11.xy. V,VP and rasterizer layer must match one native eye. Names/offsets prove no ABI, producer identity, draw lifetime or actual GPU delivery. No camera field, matrix reconstruction, defaults, alias producer, native service or OPTIONS3 admission is supplied.");
            yield return new ShaderRuntimeRequirement("MonoToSpiViewOnlyMatCapMaterialDraw", "OriginalViewOnlyMatCapTexture",
                "UNFULFILLED original authored material/resource/native precedence and draw lifetime. Preserve complete Globals64 Color/Emission or Color/Glow layouts, or Globals96 glow/ST/Color/Brightness, including original alpha, unread words and padding. Retain every authored property/attribute/default/override, unconsumed features, original ordinary Texture2D/sampler and exact transform/encoding/lifetime. Preserve POSITION.xyz, unused COLOR input signature, NORMAL.xyz, normalization, grayscale/brightness/glow/color/sample arithmetic, original opaque pass raster/blend/depth/stencil state and draw ordering. No replacement material/resource, scheduler, dependency resolver, provider or runtime registration is supplied.");
        }
    }
}
