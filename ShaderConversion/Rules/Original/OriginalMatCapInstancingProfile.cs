using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact 2018.1.6f1 metadata plus compiled reads qualify the existing two-element
    // Core proof. The flexible-array minimum is not a native capacity certificate.
    internal static class OriginalMatCapInstancingProfile
    {
        internal static bool IsFamily(AssetTypeValueField pass, IEnumerable<string> keywords)
        {
            var keys = keywords.ToArray();
            return OriginalDiffuseInstancingProfile.Mode(pass) == "FORWARDBASE"
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && keys.Contains("INSTANCING_ON") && keys.All(k => k == "INSTANCING_ON" || k == "UNITY_SINGLE_PASS_STEREO");
        }

        internal static void RequireCohort(AssetTypeValueField pass, Func<long, string> name)
        {
            var expected = new[] { "", "INSTANCING_ON", "INSTANCING_ON,UNITY_SINGLE_PASS_STEREO", "UNITY_SINGLE_PASS_STEREO" };
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Field(pass, stage), "m_SubPrograms");
                var selectors = records.Select(r => string.Join(",", Items(r, "m_KeywordIndices").Select(k => name(Number(k))).OrderBy(k => k, StringComparer.Ordinal))).OrderBy(k => k, StringComparer.Ordinal);
                Require(records.Count == 4 && selectors.SequenceEqual(expected), "Incomplete original 2018 MatCap instance/noninstance MONO/SPS cohort");
            }
            Require(new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0), "Unqualified original 2018 MatCap stage");
        }

        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, IEnumerable<int> links)
        {
            if (version != "2018.1.6f1" || !new[] { "progVertex", "progFragment" }.SelectMany(s => Items(Field(pass, s), "m_SubPrograms"))
                .Any(r => Items(r, "m_KeywordIndices").Any(k => name(Number(k)) == "INSTANCING_ON"))) return null;
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            bool vertex = stage == 1, instanced = keys.Contains("INSTANCING_ON");
            Require((stage == 0 || vertex) && IsFamily(pass, keys.Concat(new[] { "INSTANCING_ON" }))
                && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == (instanced ? 2275 : 227), "Unqualified original 2018 MatCap model/selectors");
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 11 : 0) && inputs.Count == (vertex ? 2 : 0)
                && inputs.Select((c, i) => Number(c, "source") == i && Number(c, "target") == i).All(x => x), "Unqualified original 2018 MatCap mesh channels");
            var buffers = Items(record, "m_ConstantBuffers");
            var expected = new List<string>();
            if (!vertex) expected.Add("$Globals");
            else if (!instanced) expected.Add("UnityPerDraw");
            expected.Add(stereo ? "UnityStereoGlobals" : "UnityPerFrame");
            if (stereo) expected.Add("UnityStereoEyeIndex");
            if (vertex && instanced) expected.AddRange(new[] { "UnityDrawCallInfo", "UnityInstancing_PerDraw0" });
            Require(buffers.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(expected), "Unqualified original 2018 MatCap buffer set/order");
            RequireValid(Items(record, "m_ConstantBufferBindings").Count == buffers.Count, "Invalid original 2018 MatCap binding count");
            int Slot(AssetTypeValueField b) => checked((int)Number(Items(record, "m_ConstantBufferBindings").Single(x => Number(x, "m_NameIndex") == Number(b, "m_NameIndex")), "m_Index"));
            foreach (var b in buffers)
            {
                RequireValid(Items(record, "m_ConstantBufferBindings").Count(x => Number(x, "m_NameIndex") == Number(b, "m_NameIndex")) == 1, "Invalid original 2018 MatCap buffer binding");
                Require(Slot(b) == buffers.IndexOf(b), "Unqualified original 2018 MatCap register order");
                var semantic = name(Number(b, "m_NameIndex"));
                var matrices = Items(b, "m_MatrixParams"); var vectors = Items(b, "m_VectorParams"); var structs = Items(b, "m_StructParams");
                if (semantic == "UnityInstancing_PerDraw0")
                {
                    UnityConstantBufferStructures.Validate(b, name);
                    Require(Number(b, "m_Size") == 256 && matrices.Count == 0 && vectors.Count == 0 && structs.Count == 1, "Unqualified original 2018 interleaved matrix extent");
                    var s = structs[0];
                    Require(name(Number(s, "m_NameIndex")) == "unity_Builtins0Array" && Number(s, "m_Index") == 0 && Number(s, "m_ArraySize") == 2
                        && Number(s, "m_StructSize") == 128 && Items(s, "m_VectorMembers").Count == 0 && Items(s, "m_MatrixMembers").Count == 2, "Unqualified original 2018 instance capacity/stride");
                    var members = Items(s, "m_MatrixMembers");
                    FieldLayout(members[0], name, "unity_ObjectToWorldArray", 0, 0, 4, 0, true);
                    FieldLayout(members[1], name, "unity_WorldToObjectArray", 64, 0, 4, 0, true);
                    continue;
                }
                Require(structs.Count == 0, "Unqualified original 2018 buffer structure");
                if (semantic == "$Globals")
                {
                    Require(Number(b, "m_Size") == 64 && matrices.Count == 0 && vectors.Count == 2, "Unqualified original 2018 material group");
                    FieldLayout(vectors[0], name, "_Color", 32, 0, 4, 0, false);
                    FieldLayout(vectors[1], name, "_EmissionStrength", 48, 0, 1, 0, false);
                }
                else if (semantic == "UnityDrawCallInfo" || semantic == "UnityStereoEyeIndex")
                {
                    Require(Number(b, "m_Size") == 16 && matrices.Count == 0 && vectors.Count == 1, "Unqualified original 2018 Int32 group");
                    FieldLayout(vectors[0], name, semantic == "UnityDrawCallInfo" ? "unity_BaseInstanceID" : "unity_StereoEyeIndex", 0, 1, 1, 0, false);
                }
                else
                {
                    bool perDraw = semantic == "UnityPerDraw";
                    Require(Number(b, "m_Size") == (perDraw ? 160 : stereo ? 1088 : 368) && vectors.Count == 0 && matrices.Count == (perDraw ? 2 : 1), "Unqualified original 2018 camera/object group");
                    if (perDraw)
                    {
                        FieldLayout(matrices[0], name, "unity_ObjectToWorld", 0, 0, 4, 0, true);
                        FieldLayout(matrices[1], name, "unity_WorldToObject", 64, 0, 4, 0, true);
                    }
                    else FieldLayout(matrices[0], name, stereo ? vertex ? "unity_StereoMatrixVP" : "unity_StereoMatrixV" : vertex ? "unity_MatrixVP" : "unity_MatrixV",
                        stereo ? vertex ? 384 : 128 : vertex ? 272 : 144, 0, 4, stereo ? 2 : 0, true);
                }
            }
            Require(properties.TryGetValue("_Color", out var color) && Number(color, "m_Type") == 0
                && properties.TryGetValue("_EmissionStrength", out var emission) && Number(emission, "m_Type") == 2
                && properties.TryGetValue("_MatCapImage", out var image) && Number(image, "m_Type") == 4 && Number(Field(image, "m_DefTexture"), "m_TexDim") == 2,
                "Original 2018 MatCap requires authored material ownership");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1) && Items(record, "m_Samplers").Count == 0, "Unqualified original 2018 MatCap resource set");
            if (!vertex) Require(name(Number(textures[0], "m_NameIndex")) == "_MatCapImage" && Number(textures[0], "m_Index") == 0
                && Number(textures[0], "m_SamplerIndex") == 0 && Number(textures[0], "m_Dim") == 2 && !Field(textures[0], "m_MultiSampled").AsBool, "Unqualified original 2018 material texture/sampler");
            if (!instanced) return null;
            var arrays = vertex ? new[] { new OriginalInstanceArrayBinding(stereo ? 3 : 2, OriginalInstanceArrayProfile.ObjectMatrices) } : new OriginalInstanceArrayBinding[0];
            return new OriginalInstanceStageRequirement(new OriginalInstanceStagePlan(stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono,
                vertex ? (int?)(stereo ? 2 : 1) : null, arrays), checked((int)Number(record, "m_BlobIndex")), links, "2018.1.6f1");
        }

        private static void FieldLayout(AssetTypeValueField field, Func<long, string> name, string semantic, int offset, int type, int width, int count, bool matrix)
            => Require(name(Number(field, "m_NameIndex")) == semantic && Number(field, "m_Index") == offset && Number(field, "m_Type") == type
                && Number(field, "m_ArraySize") == count && Number(field, matrix ? "m_RowCount" : "m_Dim") == width, "Unqualified original 2018 MatCap field: " + semantic);

        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            // UnityInstancing.cginc:88-108,167-201,215-280 describes the original
            // Int32 base, instance transfer and flexible interleaved array minimum.
            // It supplies neither original draw arguments nor native buffer values.
            const string detail = "UNFULFILLED original Unity2018.1.6f1 instance draw and stage delivery. Retain original Int32 B in {0,1}. Nonempty original S,N require widened S+N-1<=1-B; zero instances execute no reads. MONO retains genuine V. Paired stereo requires P=2*V+E, both original source eyes, start2*S and count2*N without overflow. The flat fragment carrier remains logical V, never P or V+B; an unused carrier stays unused. Metadata minimum array size and unread instance-count storage do not prove original native capacity, count, StartInstanceLocation or draw range. Preserve meshes, renderer order, materials, texture/sampler ownership, original matrix bits, draw lifetime and source-eye/target correspondence. No clamp, split, offset reset, noninstanced substitute, producer or runtime admission is supplied. ";
            void Add(string kind, string binding, string text) => requirements.Add(new ShaderRuntimeRequirement(kind, binding, text, subshader, pass) { InstanceStage = value });
            Add("OriginalInstanceStageDraw", "Original2018_1LogicalInstance", detail);
            Add("OriginalInstanceStageLink", value.Plan.CarrierSemantic, detail + "Every allowed source-stage pair requires offline proof. Linked original indices are evidence, not native dispatch or eye-varying delivery.");
            if (value.BaseBindingName != null) Add("OriginalInstanceBaseBuffer", value.BaseBindingName, detail + "Supply all16 original bytes, preserving the Int32 base and every unread count/padding bit. Generic providers cannot fulfill this typed obligation.");
            foreach (var buffer in value.Buffers) Add("OriginalInstanceObjectMatricesBuffer", buffer.BindingName, detail + "Supply all256 original bytes, retaining two128-byte interleaved elements, both Float32 matrices, unread columns/lanes and padding. Never zero unread words or replace original transforms. Original producer, ownership and draw-lifetime delivery remain unfulfilled; generic provider approval is insufficient.");
        }
    }
}
