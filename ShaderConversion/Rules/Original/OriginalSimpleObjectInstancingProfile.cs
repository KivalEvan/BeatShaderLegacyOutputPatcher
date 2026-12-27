using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Qualified independent object matrices. Other material/camera/resource fields
    // still use the normal structural profiles and cannot be admitted by this rule.
    internal static class OriginalSimpleObjectInstancingProfile
    {
        private static readonly string[] Keywords = { "INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO", "_GRAYSCALE_ON", "_CUSTOMCOLORS_ON",
            "_COLOURTYPE_CUSTOMCOLOURS", "_FADEMASKSELECTION_FADEMASK1", "_FADEMASKSELECTION_2MULTIPLIED3", "_SCROLLINGAXIS_X" };
        private static bool Version(string version) => version == "2018.1.6f1" || version == "2019.3.15f1";
        internal static bool IsFamily(AssetTypeValueField pass, IEnumerable<string> keywords)
        {
            var keys = keywords.ToArray(); var mode = OriginalDiffuseInstancingProfile.Mode(pass);
            return (mode == null || mode == "FORWARDBASE") && keys.Contains("INSTANCING_ON") && keys.All(Keywords.Contains)
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool;
        }
        internal static bool IsPass(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (!Version(version)) return false;
            string field = version == "2018.1.6f1" ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var records = new[] { "progVertex", "progFragment" }.SelectMany(s => Items(Field(pass, s), "m_SubPrograms"))
                .Where(r => !Items(r, field).Any(k => name(Number(k)) == "ASSET_PIPELINE_COMPATIBILITY")).ToArray();
            return records.Any(r => Items(r, field).Any(k => name(Number(k)) == "INSTANCING_ON"))
                && records.All(r => IsFamily(pass, Items(r, field).Select(k => name(Number(k))).Concat(new[] { "INSTANCING_ON" }))
                    && (version == "2018.1.6f1" || Items(r, "m_LocalKeywordIndices").Select(k => name(Number(k))).All(Keywords.Contains)));
        }
        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, IEnumerable<int> links, byte[] program)
        {
            if (!IsPass(pass, version, name)) return null;
            var keys = Items(record, version == "2018.1.6f1" ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            if (!keys.Contains("INSTANCING_ON")) return null;
            bool vertex = stage == 1;
            Require((vertex || stage == 0) && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && (Number(record, "m_ShaderRequirements") == 2275 || Number(record, "m_ShaderRequirements") == 2081 || Number(record, "m_ShaderRequirements") == 2049),
                "Unqualified original simple object-instance stage/model/selectors");
            var channels = Field(record, "m_Channels"); var bindings = Items(channels, "m_Channels");
            string channelKey = Number(channels, "m_SourceMap") + ":" + string.Join(",", bindings.Select(c => Number(c, "source") + "=" + Number(c, "target")));
            Require(vertex ? new[] { "11:0=0,1=1", "17:0=0,4=5", "25:0=0,4=5", "25:0=0,3=3,4=5", "25:0=0,4=5,3=3", "27:0=0,4=5,1=1", "27:0=0,1=1,4=5", "49:0=0,4=5,5=6" }.Contains(channelKey)
                : channelKey == "0:", "Unqualified original simple instance mesh-channel layout");
            var groups = Items(record, "m_ConstantBuffers");
            var instanceGroups = groups.Where(g => name(Number(g, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)).ToArray();
            var info = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            Require(vertex ? instanceGroups.Length == 1 && name(Number(instanceGroups[0], "m_NameIndex")) == "UnityInstancing_PerDraw0"
                : instanceGroups.Length == 0 && info == null, "Simple instances require only the original vertex matrix/base groups");
            int Slot(AssetTypeValueField group)
            {
                var slots = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && Number(slots[0], "m_Index") >= 0 && Number(slots[0], "m_Index") < 15,
                    "Invalid original simple instance register");
                return checked((int)Number(slots[0], "m_Index"));
            }
            int? baseSlot = null, arraySlot = null;
            if (vertex)
            {
                if (info != null)
                {
                    var vectors = Items(info, "m_VectorParams");
                    Require(Number(info, "m_Size") == 16 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0 && vectors.Count == 1
                        && name(Number(vectors[0], "m_NameIndex")) == "unity_BaseInstanceID" && Number(vectors[0], "m_Index") == 0 && Number(vectors[0], "m_Type") == 1
                        && Number(vectors[0], "m_ArraySize") == 0 && Number(vectors[0], "m_Dim") == 1, "Original simple instance base must be the exact scalar Int32");
                    baseSlot = Slot(info);
                }
                var group = instanceGroups[0]; UnityConstantBufferStructures.Validate(group, name); var structures = Items(group, "m_StructParams");
                Require(Number(group, "m_Size") == 256 && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0 && structures.Count == 1,
                    "Original simple instance matrix group must retain all256 bytes");
                var structure = structures[0]; var matrices = Items(structure, "m_MatrixMembers");
                Require(name(Number(structure, "m_NameIndex")) == "unity_Builtins0Array" && Number(structure, "m_Index") == 0 && Number(structure, "m_ArraySize") == 2
                    && Number(structure, "m_StructSize") == 128 && Items(structure, "m_VectorMembers").Count == 0 && matrices.Count == 2,
                    "Original simple instances require two interleaved128-byte matrix elements");
                for (int i = 0; i < 2; i++)
                {
                    var matrix = matrices.SingleOrDefault(m => name(Number(m, "m_NameIndex")) == (i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray"));
                    Require(matrix != null && Number(matrix, "m_Index") == i * 64 && Number(matrix, "m_Type") == 0 && Number(matrix, "m_ArraySize") == 0
                        && Number(matrix, "m_RowCount") == 4, "Unqualified original simple instance matrix member");
                }
                arraySlot = Slot(group); RequireValid(baseSlot != arraySlot, "Original instance groups share a register");
            }
            OriginalInstanceStagePlan plan;
            try { plan = D3D11SimpleObjectInstancingContract.Describe(program, stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, arraySlot); }
            catch (ArgumentException e) { throw new UnsupportedShaderException("Original simple instance program: " + e.Message); }
            return new OriginalInstanceStageRequirement(plan, checked((int)Number(record, "m_BlobIndex")), links, version);
        }
        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            string detail = value.Plan.UsesFixedFirstObjectElement
                ? "UNFULFILLED exact original Unity" + value.SourceVersion + " fixed object-matrix shader entry and native buffer. The original vertex has no SV_InstanceID input or UnityDrawCallInfo/base buffer and reads only unchanged matrix rows0..3 of element0. Retain that selection and all original256 matrix/padding bits. The paired shader adds only eye E from fresh physical input P; provide complete source-eye pairs for each original shader entry without overflow, unchanged meshes/materials/order/lifetime and source-eye correspondence. This entry relation asserts no original native draw range, capacity or base. Never infer unknown native values, add an original object-index input, or select a noninstanced fallback. Every compatible stage pair is proved offline; no producer, native alias delivery, pass scheduler or runtime admission is supplied."
                : "UNFULFILLED exact original Unity" + value.SourceVersion + " object draw and native buffers. Preserve Int32 B in{0,1}; every nonempty original S,N requires widened S>=0 and S+N-1<=1-B. Zero instances execute no array reads. MONO keeps genuine shader-entry V; paired stereo requires P=2*V+E, complete original source-eye pairs, physical start2*S/count2*N without overflow. Metadata minimum size2 and unread count lanes supply no native capacity or draw range. Preserve every original buffer bit, matrix column and padding, meshes, materials, renderer order, source-eye correspondence and draw lifetime. Never clamp, split, reset offsets, replace object values or select a noninstanced fallback. "
                + (value.Plan.TransfersInstanceId ? "Preserve the original flat fragment carrier as logical V, never physical P or V+B. " : "The original fragment has no instance carrier; preserve its absent signature and all original varying delivery. ")
                + "Every compatible stage pair is proved offline; no producer, native alias delivery, pass scheduler or runtime admission is supplied.";
            requirements.Add(new ShaderRuntimeRequirement("OriginalInstanceStageDraw", "OriginalSimpleObjectDraw", detail, subshader, pass) { InstanceStage = value });
            requirements.Add(new ShaderRuntimeRequirement("OriginalInstanceStageLink", value.Plan.CarrierSemantic, detail, subshader, pass) { InstanceStage = value });
            if (value.BaseBindingName != null) requirements.Add(new ShaderRuntimeRequirement("OriginalInstanceBaseBuffer", value.BaseBindingName, detail + " Supply all original16 bytes with unchanged Int32 base/count/padding.", subshader, pass) { InstanceStage = value });
            foreach (var buffer in value.Buffers) requirements.Add(new ShaderRuntimeRequirement("OriginalInstanceObjectMatricesBuffer", buffer.BindingName,
                detail + " Supply all original256 bytes as two interleaved128-byte elements; unread normal matrices and lanes remain original bits.", subshader, pass) { InstanceStage = value });
        }
    }
}
