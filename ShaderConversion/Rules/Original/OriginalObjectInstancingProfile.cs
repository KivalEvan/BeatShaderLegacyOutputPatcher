using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalObjectInstancingProfile
    {
        internal static void RequirePassCohort(AssetTypeValueField pass, Func<long, string> name)
        {
            var expected = new[] { "SHADOWS_CUBE", "SHADOWS_CUBE,UNITY_SINGLE_PASS_STEREO", "SHADOWS_DEPTH", "SHADOWS_DEPTH,UNITY_SINGLE_PASS_STEREO" };
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Field(pass, stage), "m_SubPrograms");
                var families = records.Select(r => Items(r, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray())
                    .Where(k => k.Contains("INSTANCING_ON"))
                    .Select(k => string.Join(",", k.Where(v => v != "INSTANCING_ON").OrderBy(v => v, StringComparer.Ordinal)))
                    .OrderBy(k => k, StringComparer.Ordinal).ToArray();
                Require(families.SequenceEqual(expected), "Original object instancing requires all four matching shadow families in both stages");
            }
        }

        internal static bool IsShadowFamily(AssetTypeValueField pass, IEnumerable<string> keywords)
        {
            var keys = keywords.ToArray();
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            return modes.Length == 1 && modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && keys.Contains("INSTANCING_ON") && keys.All(k => k == "INSTANCING_ON" || k == "UNITY_SINGLE_PASS_STEREO" || k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE")
                && keys.Contains("SHADOWS_DEPTH") != keys.Contains("SHADOWS_CUBE");
        }

        internal static OriginalObjectInstancingRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name)
        {
            if (version != "2019.4.28f1") return null;
            var keywords = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            if (!keywords.Contains("INSTANCING_ON")) return null;
            Require(IsShadowFamily(pass, keywords) && Items(record, "m_LocalKeywordIndices").Count == 0
                && keywords.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (stage == 0 || stage == 1)
                && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == 2049, "Unqualified original object-instancing stage or selector");
            if (stage == 0) return null; // The complete pass obtains its typed draw obligations from the paired vertices.
            var channels = Field(record, "m_Channels");
            var bindings = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == 19 && bindings.Count == 2
                && Number(bindings[0], "source") == 0 && Number(bindings[0], "target") == 0
                && Number(bindings[1], "source") == 1 && Number(bindings[1], "target") == 1,
                "Unqualified original object-instancing mesh channels");
            var groups = Items(record, "m_ConstantBuffers");
            var info = groups.SingleOrDefault(b => name(Number(b, "m_NameIndex")) == "UnityDrawCallInfo");
            var objects = groups.SingleOrDefault(b => name(Number(b, "m_NameIndex")) == "UnityInstancing_PerDraw0");
            Require(info != null && objects != null, "Original instancing requires both original constant-buffer groups");
            UnityConstantBufferStructures.Validate(objects, name);
            var vector = Items(info, "m_VectorParams");
            Require(Number(info, "m_Size") == 16 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0
                && vector.Count == 1 && name(Number(vector[0], "m_NameIndex")) == "unity_BaseInstanceID"
                && Number(vector[0], "m_Index") == 0 && Number(vector[0], "m_ArraySize") == 0
                && Number(vector[0], "m_Type") == 1 && Number(vector[0], "m_Dim") == 1,
                "Original instancing base requires the exact scalar Int32 field");
            var structs = Items(objects, "m_StructParams");
            Require(Number(objects, "m_Size") == 256 && Items(objects, "m_VectorParams").Count == 0 && Items(objects, "m_MatrixParams").Count == 0
                && structs.Count == 1 && name(Number(structs[0], "m_NameIndex")) == "unity_Builtins0Array"
                && Number(structs[0], "m_Index") == 0 && Number(structs[0], "m_ArraySize") == 2 && Number(structs[0], "m_StructSize") == 128,
                "Original instancing requires the exact two-element interleaved object array");
            var matrices = Items(structs[0], "m_MatrixMembers");
            Require(Items(structs[0], "m_VectorMembers").Count == 0 && matrices.Count == 2, "Unqualified object-instance struct members");
            for (int i = 0; i < 2; i++)
            {
                var semantic = i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray";
                var member = matrices.SingleOrDefault(m => name(Number(m, "m_NameIndex")) == semantic);
                Require(member != null && Number(member, "m_Index") == i * 64 && Number(member, "m_ArraySize") == 0
                    && Number(member, "m_Type") == 0 && Number(member, "m_RowCount") == 4, "Unqualified interleaved Float32 matrix member: " + semantic);
            }
            int Slot(AssetTypeValueField group)
            {
                var slots = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && Number(slots[0], "m_Index") >= 0 && Number(slots[0], "m_Index") < 15, "Invalid original instance buffer slot");
                return (int)Number(slots[0], "m_Index");
            }
            var baseSlot = Slot(info); var objectSlot = Slot(objects);
            RequireValid(baseSlot != objectSlot, "Original instance buffers share a slot");
            return new OriginalObjectInstancingRequirement(new OriginalObjectInstancingPlan(3, baseSlot, objectSlot,
                stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono));
        }

        internal static void AddRequirements(OriginalObjectInstancingRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            var detail = "UNFULFILLED original Unity 2019.4.28f1 nonprocedural object-instancing " + value.Plan.Mode + " draw. "
                + "Require exact original Int32 B in {0,1}. For each nonempty original shader-entry input sequence S..S+N-1, prove S>=0 and S+N-1<=1-B with widened arithmetic. Zero N executes no reads. "
                + "Do not infer N from metadata array size two or the unread unity_InstanceCount lane. Preserve original offsets, renderer order, mesh streams, material overrides and resource ownership. "
                + (value.Plan.Mode == OriginalObjectInstanceMode.PairedStereo
                    ? "Require physical shader-entry P=2*V+E for both original source eyes E=0,1, physical start 2*S and count 2*N without overflow, and complete pairs. The added USHR separates V from the eye while preserving the original base addition and element shift. No native StartInstanceLocation relation is inferred. "
                    : "Retain the original genuine shader-entry instance input, base addition and element shift unchanged. ")
                + "Reject the whole asset/draw registration if any original draw cannot fulfill this domain. Never clamp, truncate, split, reset offsets, disable instancing, select a noninstanced fallback or invent object values. "
                + "Bind both private aliases from the exact original buffers for this draw. Preserve every original bit, including unread base lanes, matrix columns and padding. The object array remains two interleaved 128-byte elements, not contiguous separate matrix arrays or a StructuredBuffer. "
                + "Host UnityDrawCallInfo/UnityInstancing_PerDraw0 and a generic native-global provider are not substitutes. Native draw validation, producers, alias delivery and original source-eye/target selection remain unfulfilled.";
            requirements.Add(ShaderRuntimeRequirement.ForObjectInstancing("OriginalObjectInstancingDraw", value.ObjectBindingName, detail, subshader, pass, value));
            requirements.Add(ShaderRuntimeRequirement.ForObjectInstancing("OriginalObjectInstancingBuffer", value.BaseBindingName,
                "UNFULFILLED exact original interleaved-buffer ownership and draw-lifetime delivery. " + detail, subshader, pass, value));
        }
    }
}
