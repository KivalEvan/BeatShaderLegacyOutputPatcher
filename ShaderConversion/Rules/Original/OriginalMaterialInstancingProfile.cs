using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Closed authored Props layouts. Other native groups and resources retain their
    // normal structural qualification; this rule supplies no original producer.
    internal static class OriginalMaterialInstancingProfile
    {
        private static readonly string[] Selectors = { "DIRECTIONAL", "INSTANCING_ON", "LIGHTPROBE_SH", "SHADOWS_SCREEN", "VERTEXLIGHT_ON", "UNITY_SINGLE_PASS_STEREO", "DIRLIGHTMAP_COMBINED", "DYNAMICLIGHTMAP_ON" };
        private static bool Version(string version) => version == "2019.3.15f1" || version == "2019.3.2f1";

        internal static bool IsFamily(AssetTypeValueField pass, IEnumerable<string> keywords, int stage)
        {
            var keys = keywords.ToArray();
            return OriginalDiffuseInstancingProfile.Mode(pass) == "FORWARDBASE" && (stage == 0 || stage == 1)
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && keys.Contains("DIRECTIONAL") && keys.Contains("INSTANCING_ON") && keys.All(Selectors.Contains)
                && keys.Contains("DIRLIGHTMAP_COMBINED") == keys.Contains("DYNAMICLIGHTMAP_ON")
                && (stage == 1 || !keys.Contains("VERTEXLIGHT_ON"));
        }

        internal static bool IsPass(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (!Version(version)) return false;
            var fragments = Items(Field(pass, "progFragment"), "m_SubPrograms")
                .Where(r => !Items(r, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == "ASSET_PIPELINE_COMPATIBILITY")).ToArray();
            return fragments.Any(r => Items(r, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == "INSTANCING_ON")
                    && Items(r, "m_ConstantBuffers").Any(b => name(Number(b, "m_NameIndex")) == "UnityInstancing_Props"))
                && new[] { "progVertex", "progFragment" }.SelectMany((s, i) => Items(Field(pass, s), "m_SubPrograms")
                    .Where(r => !Items(r, "m_GlobalKeywordIndices").Any(k => name(Number(k)) == "ASSET_PIPELINE_COMPATIBILITY"))
                    .Select(r => new { Record = r, Stage = i == 0 ? 1 : 0 }))
                    .All(r => Items(r.Record, "m_LocalKeywordIndices").Count == 0 && IsFamily(pass,
                        Items(r.Record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).Concat(new[] { "INSTANCING_ON" }), r.Stage));
        }

        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            IEnumerable<int> links, byte[] program)
        {
            if (!IsPass(pass, version, name)) return null;
            var keys = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool vertex = stage == 1, instanced = keys.Contains("INSTANCING_ON");
            Require(IsFamily(pass, keys.Concat(new[] { "INSTANCING_ON" }), stage) && Items(record, "m_LocalKeywordIndices").Count == 0
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == (instanced ? 2275 : 227),
                "Unqualified authored material instance stage/model/selectors");
            var channels = Field(record, "m_Channels");
            string channelKey = Number(channels, "m_SourceMap") + ":" + string.Join(",", Items(channels, "m_Channels").Select(c => Number(c, "source") + "=" + Number(c, "target")));
            Require(vertex ? channelKey == "19:0=0,1=1,4=5" || channelKey == "17:0=0,4=5" : channelKey == "0:",
                "Unqualified authored material instance mesh channels");
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Duplicate authored material instance group");
            var instanceGroups = groups.Where(g => name(Number(g, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)).ToArray();
            var drawInfo = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            Require(instanced ? instanceGroups.Length == 1 && drawInfo != null
                && name(Number(instanceGroups[0], "m_NameIndex")) == (vertex ? "UnityInstancing_PerDraw0" : "UnityInstancing_Props")
                : instanceGroups.Length == 0 && drawInfo == null, "Unqualified authored material instance group ownership");
            int Slot(AssetTypeValueField group)
            {
                var slots = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && Number(slots[0], "m_Index") >= 0 && Number(slots[0], "m_Index") < 15,
                    "Invalid authored material instance register");
                return checked((int)Number(slots[0], "m_Index"));
            }
            if (instanced)
            {
                var fields = Items(drawInfo, "m_VectorParams");
                Require(Number(drawInfo, "m_Size") == 16 && Items(drawInfo, "m_MatrixParams").Count == 0 && Items(drawInfo, "m_StructParams").Count == 0
                    && fields.Count == 1, "Authored material instances require the original 16-byte base group");
                FieldLayout(fields[0], name, "unity_BaseInstanceID", 0, 1, 1);
            }
            OriginalInstanceArrayProfile materialProfile = default;
            if (!vertex)
            {
                var material = instanced ? instanceGroups[0] : groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "Props");
                Require(material != null, "Authored material instance has no matching original Props group");
                materialProfile = MaterialLayout(material, instanced, name, properties);
            }
            if (!instanced) return null;
            OriginalInstanceStagePlan plan;
            if (vertex)
            {
                var group = instanceGroups[0]; UnityConstantBufferStructures.Validate(group, name);
                var structures = Items(group, "m_StructParams");
                Require(Number(group, "m_Size") == 256 && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0 && structures.Count == 1,
                    "Authored material instance requires the original interleaved matrix extent");
                var structure = structures[0]; var matrices = Items(structure, "m_MatrixMembers");
                Require(name(Number(structure, "m_NameIndex")) == "unity_Builtins0Array" && Number(structure, "m_Index") == 0 && Number(structure, "m_ArraySize") == 2
                    && Number(structure, "m_StructSize") == 128 && Items(structure, "m_VectorMembers").Count == 0 && matrices.Count == 2,
                    "Authored material instance requires two original 128-byte matrix elements");
                for (int i = 0; i < 2; i++)
                {
                    var matrix = matrices[i];
                    Require(name(Number(matrix, "m_NameIndex")) == (i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray")
                        && Number(matrix, "m_Index") == i * 64 && Number(matrix, "m_Type") == 0 && Number(matrix, "m_ArraySize") == 0 && Number(matrix, "m_RowCount") == 4,
                        "Unqualified authored material instance matrix member");
                }
                try { plan = D3D11SimpleObjectInstancingContract.Describe(program, stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, Slot(drawInfo), Slot(group)); }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Authored material instance vertex: " + e.Message); }
                Require(plan.TransfersInstanceId, "Authored material arrays require the original flat vertex carrier");
            }
            else plan = new OriginalInstanceStagePlan(stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono,
                Slot(drawInfo), new[] { new OriginalInstanceArrayBinding(Slot(instanceGroups[0]), materialProfile) });
            return new OriginalInstanceStageRequirement(plan, checked((int)Number(record, "m_BlobIndex")), links, version);
        }

        private static OriginalInstanceArrayProfile MaterialLayout(AssetTypeValueField group, bool instanced, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            UnityConstantBufferStructures.Validate(group, name);
            var structures = Items(group, "m_StructParams");
            Require(Items(group, "m_MatrixParams").Count == 0 && (instanced ? structures.Count == 1 && Items(group, "m_VectorParams").Count == 0 : structures.Count == 0),
                "Unqualified authored material array metadata");
            var structure = instanced ? structures[0] : null;
            int stride = checked((int)(instanced ? Number(structure, "m_StructSize") : Number(group, "m_Size")));
            Require((stride == 16 || stride == 48) && Number(group, "m_Size") == (instanced ? 2 * stride : stride),
                "Unqualified authored material array extent/stride");
            if (instanced) Require(name(Number(structure, "m_NameIndex")) == "PropsArray" && Number(structure, "m_Index") == 0
                && Number(structure, "m_ArraySize") == 2 && Items(structure, "m_MatrixMembers").Count == 0,
                "Authored material array requires exactly two original elements");
            var members = Items(instanced ? structure : group, instanced ? "m_VectorMembers" : "m_VectorParams");
            var profile = stride == 48 ? OriginalInstanceArrayProfile.MaterialColorControls : OriginalInstanceArrayProfile.MaterialGlow;
            var layout = new OriginalInstanceBufferRequirement(new OriginalInstanceArrayBinding(0, profile), "Mono");
            Require(members.Count == layout.MaterialProperties.Count, "Unqualified authored material array fields");
            for (int i = 0; i < members.Count; i++)
            {
                var field = layout.MaterialProperties[i]; FieldLayout(members[i], name, field.Semantic, field.ByteOffset, 0, field.ComponentCount);
                Require(properties.TryGetValue(field.Semantic, out var property) && (field.ComponentCount == 4 ? Number(property, "m_Type") == 0
                    : Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3), "Authored material array field has no original property ownership: " + field.Semantic);
            }
            return profile;
        }

        private static void FieldLayout(AssetTypeValueField field, Func<long, string> name, string semantic, int offset, int type, int width)
            => Require(name(Number(field, "m_NameIndex")) == semantic && Number(field, "m_Index") == offset && Number(field, "m_Type") == type
                && Number(field, "m_ArraySize") == 0 && Number(field, "m_Dim") == width, "Unqualified authored material instance field: " + semantic);

        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            const string detail = "UNFULFILLED original authored material instance draw, buffers and stage delivery. Preserve original Int32 B in {0,1}; nonempty original S,N require widened S>=0 and S+N-1<=1-B. Zero instances execute no array reads. MONO keeps shader-entry V; paired stereo requires P=2*V+E, both original source eyes, physical start 2*S and count 2*N without overflow. The consumed flat fragment carrier remains logical V; original Q=V+B and its exact row multiplication remain unchanged. Preserve every original bit, field, matrix, array stride, unread lane and padding, material and per-instance overrides, renderer order and draw lifetime. Serialized minimum array counts prove no native capacity or producer. Never clamp, split, reset offsets, broadcast one material value, infer defaults or select a noninstanced fallback. No native buffer producer, scheduler, resource service or runtime admission is supplied. ";
            void Add(string kind, string binding, string text) => requirements.Add(new ShaderRuntimeRequirement(kind, binding, text, subshader, pass) { InstanceStage = value });
            Add("OriginalInstanceStageDraw", "OriginalAuthoredMaterialDraw", detail);
            Add("OriginalInstanceStageLink", value.Plan.CarrierSemantic, detail + "Every compatible original producer/consumer pair is independently proved offline.");
            Add("OriginalInstanceBaseBuffer", value.BaseBindingName, detail + "Supply all original 16 bytes, preserving the Int32 base/count/padding without numeric conversion.");
            foreach (var buffer in value.Buffers) Add(buffer.MaterialProperties.Count == 0 ? "OriginalInstanceObjectMatricesBuffer" : "OriginalInstanceMaterialPropertiesBuffer",
                buffer.BindingName, detail + "Supply all " + buffer.Layout.ByteSize + " original bytes as two " + buffer.Layout.ElementStrideBytes
                + "-byte interleaved elements. The typed material fields identify original authored ownership; they do not authorize replacement values or a generic provider.");
        }
    }
}
