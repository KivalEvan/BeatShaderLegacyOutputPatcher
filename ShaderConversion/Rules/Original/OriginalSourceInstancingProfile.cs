using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSourceInstancingProfile
    {
        private static readonly string[] Keywords = { "INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "DIRECTIONAL", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN",
            "_NORMALMAP", "_DETAIL_MULX2", "_TINT_EMISSION", "_ALPHATEST_ON", "_METALLICGLOSSMAP", "_PARALLAXMAP", "_GRABPASS_ON" };
        internal static bool IsPass(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if ((version != "2018.1.6f1" && version != "2019.3.15f1") || OriginalDiffuseInstancingProfile.Mode(pass) != "FORWARDBASE"
                || !Field(pass, "m_HasInstancingVariant").AsBool || Field(pass, "m_HasProceduralInstancingVariant").AsBool
                || OriginalMaterialInstancingProfile.IsPass(pass, version, name)) return false;
            string field = version == "2018.1.6f1" ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var records = new[] { "progVertex", "progFragment" }.SelectMany(s => Items(Field(pass, s), "m_SubPrograms"))
                .Where(r => !Items(r, field).Any(k => name(Number(k)) == "ASSET_PIPELINE_COMPATIBILITY")).ToArray();
            return records.Any(r => Items(r, field).Any(k => name(Number(k)) == "INSTANCING_ON"))
                && records.Where(r => Items(r, field).Any(k => name(Number(k)) == "INSTANCING_ON"))
                    .All(r => Items(r, field).Any(k => name(Number(k)) == "DIRECTIONAL"))
                && records.All(r => Items(r, field).Select(k => name(Number(k))).All(Keywords.Contains)
                    && (version == "2018.1.6f1" || Items(r, "m_LocalKeywordIndices").Select(k => name(Number(k))).All(Keywords.Contains)));
        }
        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            IEnumerable<int> links, byte[] program)
        {
            Require(IsPass(pass, version, name), "Unqualified original source instance pass");
            var keys = Items(record, version == "2018.1.6f1" ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).Concat(version == "2018.1.6f1" ? Enumerable.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k)))).ToArray();
            if (!keys.Contains("INSTANCING_ON")) return null;
            bool vertex = stage == 1;
            Require((vertex || stage == 0) && keys.Contains("DIRECTIONAL") && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == 2275, "Unqualified original source instance stage/model/selectors");
            var channels = Field(record, "m_Channels");
            string channelKey = Number(channels, "m_SourceMap") + ":" + string.Join(",", Items(channels, "m_Channels").Select(c => Number(c, "source") + "=" + Number(c, "target")));
            Require(vertex ? new[] { "51:0=0,1=1,4=5,5=6", "55:0=0,1=1,4=5,5=6,2=2", "255:0=0,1=1,4=5,3=3" }.Contains(channelKey)
                : channelKey == "0:", "Unqualified original source instance mesh layout");
            var groups = Items(record, "m_ConstantBuffers");
            var instanceGroups = groups.Where(g => name(Number(g, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)).ToArray();
            Require(instanceGroups.All(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw0" || name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw2")
                && instanceGroups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == instanceGroups.Length,
                "Original source instance producer groups differ");
            int Slot(AssetTypeValueField group)
            {
                var bound = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bound.Length == 1 && Number(bound[0], "m_Index") >= 0 && Number(bound[0], "m_Index") < 15, "Invalid original source instance register");
                return checked((int)Number(bound[0], "m_Index"));
            }
            AssetTypeValueField Structure(AssetTypeValueField group, string semantic, int stride)
            {
                UnityConstantBufferStructures.Validate(group, name); var structures = Items(group, "m_StructParams");
                Require(Number(group, "m_Size") == 2 * stride && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0
                    && structures.Count == 1 && name(Number(structures[0], "m_NameIndex")) == semantic && Number(structures[0], "m_Index") == 0
                    && Number(structures[0], "m_ArraySize") == 2 && Number(structures[0], "m_StructSize") == stride, "Original source instance array extent/stride differs");
                return structures[0];
            }
            var matrixGroup = instanceGroups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw0");
            var shGroup = instanceGroups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw2");
            Require((matrixGroup != null) == vertex && (shGroup == null || keys.Contains("LIGHTPROBE_SH")), "Original source matrix/SH stage ownership differs");
            var info = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            Require((info != null) == (instanceGroups.Length != 0), "Original source instance base differs from its actual array reads");
            int? baseSlot = null;
            if (info != null)
            {
                var vectors = Items(info, "m_VectorParams");
                Require(Number(info, "m_Size") == 16 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0 && vectors.Count == 1
                    && name(Number(vectors[0], "m_NameIndex")) == "unity_BaseInstanceID" && Number(vectors[0], "m_Index") == 0 && Number(vectors[0], "m_Type") == 1
                    && Number(vectors[0], "m_ArraySize") == 0 && Number(vectors[0], "m_Dim") == 1, "Original source instance base must remain scalar Int32");
                Require(!properties.ContainsKey("unity_BaseInstanceID"), "Original native instance base shadows a material property"); baseSlot = Slot(info);
            }
            var arrays = new List<OriginalInstanceArrayBinding>(); bool transfer;
            if (matrixGroup != null)
            {
                var structure = Structure(matrixGroup, "unity_Builtins0Array", 128); var matrices = Items(structure, "m_MatrixMembers");
                Require(matrices.Count == 2 && Items(structure, "m_VectorMembers").Count == 0, "Original source matrix members differ");
                for (int i = 0; i < 2; i++)
                {
                    string semantic = i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray";
                    var matrix = matrices.SingleOrDefault(m => name(Number(m, "m_NameIndex")) == semantic);
                    Require(matrix != null && Number(matrix, "m_Index") == i * 64 && Number(matrix, "m_Type") == 0 && Number(matrix, "m_ArraySize") == 0
                        && Number(matrix, "m_RowCount") == 4 && !properties.ContainsKey(semantic), "Original source interleaved matrix member differs");
                }
                OriginalInstanceStagePlan source;
                try { source = D3D11SimpleObjectInstancingContract.Describe(program, stage,
                    stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, Slot(matrixGroup)); }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original source matrix program: " + e.Message); }
                Require((source.Arrays.Single().Profile == OriginalInstanceArrayProfile.ObjectMatrices || source.Arrays.Single().Profile == OriginalInstanceArrayProfile.ObjectMatricesFourNormalRows) && source.TransfersInstanceId,
                    "Original source instances require the measured matrix/normal prefix and flat logical transfer");
                arrays.Add(source.Arrays.Single()); transfer = source.TransfersInstanceId;
            }
            else
            {
                try { transfer = D3D11SimpleObjectInstancingContract.Describe(program, stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, null, null).TransfersInstanceId; }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original source fragment carrier: " + e.Message); }
                Require(transfer, "Original source fragment must retain its flat logical instance signature");
            }
            if (shGroup != null)
            {
                var structure = Structure(shGroup, "unity_Builtins2Array", 112); var vectors = Items(structure, "m_VectorMembers");
                var semantics = new[] { "unity_SHArArray", "unity_SHAgArray", "unity_SHAbArray", "unity_SHBrArray", "unity_SHBgArray", "unity_SHBbArray", "unity_SHCArray" };
                Require(vectors.Count == semantics.Length && Items(structure, "m_MatrixMembers").Count == 0, "Original source SH members differ");
                for (int i = 0; i < semantics.Length; i++)
                {
                    var vector = vectors.SingleOrDefault(v => name(Number(v, "m_NameIndex")) == semantics[i]);
                    Require(vector != null && Number(vector, "m_Index") == i * 16 && Number(vector, "m_Type") == 0 && Number(vector, "m_ArraySize") == 0
                        && Number(vector, "m_Dim") == 4 && !properties.ContainsKey(semantics[i]), "Original source SH Float32 member differs");
                }
                arrays.Add(new OriginalInstanceArrayBinding(Slot(shGroup), vertex ? OriginalInstanceArrayProfile.Sh9 : OriginalInstanceArrayProfile.ShL0L1));
            }
            return new OriginalInstanceStageRequirement(new OriginalInstanceStagePlan(stage,
                stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, arrays, transfer),
                checked((int)Number(record, "m_BlobIndex")), links, version);
        }
        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            string detail = "UNFULFILLED exact original Unity" + value.SourceVersion + " native instance draw, matrices, SH coefficients and stage delivery. Preserve B in{0,1}, widened nonempty S+N-1<=1-B and empty-read behavior. MONO retains V; paired stereo requires P=2*V+E, complete source-eye pairs and physical start2*S/count2*N without overflow. Keep original Q=V+B, Q<<3 matrix addresses,7*Q SH addresses and flat logical V transfer. Preserve all original field and padding bits, renderer probe assignments, compiled lighting branches, materials/resources and original draw/pass lifetime. Never regenerate SH, replace matrices, zero SHC.w, derive native values from host globals, clamp/split/reset draws or substitute noninstanced programs. Every compatible source stage and selector pair has independent offline proof; producer, alias delivery, pass scheduling and runtime admission remain unfulfilled. ";
            void Add(string kind, string binding, string meaning) => requirements.Add(new ShaderRuntimeRequirement(kind, binding, detail + meaning, subshader, pass) { InstanceStage = value });
            Add("OriginalInstanceStageDraw", "OriginalSourceLitDraw", ""); Add("OriginalInstanceStageLink", value.Plan.CarrierSemantic, "");
            if (value.BaseBindingName != null) Add("OriginalInstanceBaseBuffer", value.BaseBindingName, " Preserve all16 original base/count/padding bytes.");
            foreach (var buffer in value.Buffers) Add("OriginalInstance" + buffer.ProducerKind + "Buffer", buffer.BindingName,
                buffer.Layout.ElementStrideBytes == 128 ? " Preserve both interleaved128-byte original matrix elements, their measured normal-transform rows and every unread lane."
                    : " Preserve both112-byte original SH elements and all seven Float32 vectors, including unread SHC.w and all original probe/occlusion ownership. This typed source bit contract cannot be fulfilled by a generic native provider.");
        }
    }
}
