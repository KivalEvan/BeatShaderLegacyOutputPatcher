using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalDiffuseInstancingProfile
    {
        internal static string Mode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags").Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            return modes.Length == 1 ? modes[0] : null;
        }

        internal static bool IsFamily(AssetTypeValueField pass, IEnumerable<string> keywords)
        {
            var mode = Mode(pass); var keys = keywords.ToArray();
            if (!new[] { "FORWARDBASE", "PREPASSBASE", "PREPASSFINAL", "DEFERRED" }.Contains(mode)) return false;
            var allowed = mode == "FORWARDBASE" ? new[] { "INSTANCING_ON", "DIRECTIONAL", "LIGHTMAP_ON", "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN", "UNITY_SINGLE_PASS_STEREO" }
                : mode == "PREPASSBASE" ? new[] { "INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO" }
                : new[] { "INSTANCING_ON", "LIGHTMAP_ON", "LIGHTPROBE_SH", "UNITY_HDR_ON", "UNITY_SINGLE_PASS_STEREO" };
            return keys.Contains("INSTANCING_ON") && keys.All(allowed.Contains) && (mode != "FORWARDBASE" || keys.Contains("DIRECTIONAL"))
                && Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool;
        }

        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, string version,
            AssetTypeValueField pass, Func<long, string> name, IEnumerable<int> linkedPrograms)
        {
            if (version != "2019.4.28f1") return null;
            var keys = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            if (!keys.Contains("INSTANCING_ON") || OriginalObjectInstancingProfile.IsShadowFamily(pass, keys)) return null;
            Require(IsFamily(pass, keys) && keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && Items(record, "m_LocalKeywordIndices").Count == 0
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && (stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == (keys.Contains("SHADOWS_SCREEN") ? 2275 : 2081),
                "Unqualified original diffuse instance stage/selectors");
            var mode = Mode(pass); bool lightmap = keys.Contains("LIGHTMAP_ON"), sh = keys.Contains("LIGHTPROBE_SH"), vertex = stage == 1;
            Require(!keys.Contains("VERTEXLIGHT_ON") || vertex && !lightmap, "Unqualified original instance vertex-light selector");
            var channels = Field(record, "m_Channels"); var expectedChannels = new List<Tuple<int, int>>();
            if (vertex)
            {
                expectedChannels.Add(Tuple.Create(0, 0));
                if (mode != "PREPASSFINAL" || !lightmap) expectedChannels.Add(Tuple.Create(1, 1));
                if (mode != "PREPASSBASE") expectedChannels.Add(Tuple.Create(4, 5));
                if (lightmap) expectedChannels.Add(Tuple.Create(5, 6));
            }
            var actualChannels = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 255 : 0) && actualChannels.Count == expectedChannels.Count
                && actualChannels.Select((c, i) => Number(c, "source") == expectedChannels[i].Item1 && Number(c, "target") == expectedChannels[i].Item2).All(v => v),
                "Original instance mesh channels differ from the measured layout");
            var groups = Items(record, "m_ConstantBuffers");
            RequireValid(groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count, "Duplicate original instance group");
            var arrays = new List<OriginalInstanceArrayBinding>();
            var objectGroup = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw0");
            Require((objectGroup != null) == vertex, "Original matrix array must belong to the vertex stage");
            int Slot(AssetTypeValueField g)
            {
                var slots = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(g, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && Number(slots[0], "m_Index") >= 0 && Number(slots[0], "m_Index") < 15, "Invalid original instance buffer slot");
                return (int)Number(slots[0], "m_Index");
            }
            AssetTypeValueField Structure(AssetTypeValueField group, string semantic, int stride)
            {
                UnityConstantBufferStructures.Validate(group, name);
                var structs = Items(group, "m_StructParams");
                Require(Number(group, "m_Size") == 2 * stride && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0
                    && structs.Count == 1 && name(Number(structs[0], "m_NameIndex")) == semantic && Number(structs[0], "m_Index") == 0
                    && Number(structs[0], "m_ArraySize") == 2 && Number(structs[0], "m_StructSize") == stride, "Unqualified original instance array extent/stride");
                return structs[0];
            }
            if (objectGroup != null)
            {
                var structure = Structure(objectGroup, "unity_Builtins0Array", 128);var members = Items(structure, "m_MatrixMembers");
                Require(members.Count == 2 && Items(structure, "m_VectorMembers").Count == 0, "Unqualified original instance matrix members");
                for (int i = 0; i < 2; i++)
                {
                    var f = members.SingleOrDefault(m => name(Number(m, "m_NameIndex")) == (i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray"));
                    Require(f != null && Number(f, "m_Index") == i * 64 && Number(f, "m_Type") == 0 && Number(f, "m_ArraySize") == 0 && Number(f, "m_RowCount") == 4,
                        "Unqualified original interleaved matrix field");
                }
                arrays.Add(new OriginalInstanceArrayBinding(Slot(objectGroup), mode == "PREPASSFINAL" && lightmap ? OriginalInstanceArrayProfile.ObjectToWorld : OriginalInstanceArrayProfile.ObjectMatrices));
            }
            var draw2 = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw2");
            bool shArray = sh && !lightmap && (vertex || mode == "FORWARDBASE" || mode == "DEFERRED");
            Require((draw2 != null) == (vertex && lightmap || shArray), "Missing or unqualified original PerDraw2 array");
            if (draw2 != null)
            {
                bool transform = vertex && lightmap;
                var structure = Structure(draw2, "unity_Builtins2Array", transform ? 16 : 112);var fields = Items(structure, "m_VectorMembers");
                var semantics = transform ? new[] { "unity_LightmapSTArray" } : new[] { "unity_SHArArray", "unity_SHAgArray", "unity_SHAbArray", "unity_SHBrArray", "unity_SHBgArray", "unity_SHBbArray", "unity_SHCArray" };
                Require(Items(structure, "m_MatrixMembers").Count == 0 && fields.Count == semantics.Length, "Unqualified original PerDraw2 members");
                for (int i = 0; i < semantics.Length; i++)
                {
                    var f = fields.SingleOrDefault(v => name(Number(v, "m_NameIndex")) == semantics[i]);
                    Require(f != null && Number(f, "m_Index") == i * 16 && Number(f, "m_Type") == 0 && Number(f, "m_ArraySize") == 0 && Number(f, "m_Dim") == 4,
                        "Unqualified original Float32 PerDraw2 field: " + semantics[i]);
                }
                var profile = transform ? OriginalInstanceArrayProfile.LightmapTransform
                    : vertex ? mode == "PREPASSFINAL" ? OriginalInstanceArrayProfile.Sh9 : OriginalInstanceArrayProfile.ShL2
                    : mode == "FORWARDBASE" ? OriginalInstanceArrayProfile.ShL0L1Occlusion : OriginalInstanceArrayProfile.ShL0L1;
                arrays.Add(new OriginalInstanceArrayBinding(Slot(draw2), profile));
            }
            var info = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            Require((info != null) == (arrays.Count != 0), "Original base group must accompany actual instance-array reads");
            int? baseSlot = null;
            if (info != null)
            {
                var fields = Items(info, "m_VectorParams");
                Require(Number(info, "m_Size") == 16 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0 && fields.Count == 1
                    && name(Number(fields[0], "m_NameIndex")) == "unity_BaseInstanceID" && Number(fields[0], "m_Index") == 0 && Number(fields[0], "m_Type") == 1
                    && Number(fields[0], "m_ArraySize") == 0 && Number(fields[0], "m_Dim") == 1, "Original instance base requires scalar Int32 at byte zero");
                baseSlot = Slot(info);
            }
            RequireValid(arrays.All(a => a.Register != baseSlot) && arrays.Select(a => a.Register).Distinct().Count() == arrays.Count, "Original instance groups share registers");
            return new OriginalInstanceStageRequirement(new OriginalInstanceStagePlan(stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, arrays),
                checked((int)Number(record, "m_BlobIndex")), linkedPrograms);
        }

        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            var detail = "UNFULFILLED original Unity2019.4.28f1 instance draw and stage delivery. Retain original Int32 B in {0,1}. Nonempty original S,N require widened S>=0 and S+N-1<=1-B; zero instances execute no reads. Keep physical P=2*V+E and complete source-eye pairs for paired stereo, with start2*S and count2*N without overflow. MONO retains genuine V. The flat fragment carrier is logical V, never P or V+B, and its original base addition remains unchanged. No native StartInstanceLocation, count or capacity is inferred. Preserve renderer order, original mesh streams, materials, buffers, resources and source-eye/target correspondence. No clamp, split, offset reset, noninstanced substitute or native admission is supplied. ";
            void Add(string kind, string binding, string text) => requirements.Add(new ShaderRuntimeRequirement(kind, binding, text, subshader, pass) { InstanceStage = value });
            Add("OriginalInstanceStageDraw", "Original2019LogicalInstance", detail);
            Add("OriginalInstanceStageLink", value.Plan.CarrierSemantic, detail + "All allowed source-stage links require offline proof before whole-owner output. The listed original program indices record that proof, not native stage selection or delivery. An unused fragment carrier remains unused. Native dispatch and the separate eye varying remain unfulfilled.");
            if (value.BaseBindingName != null) Add("OriginalInstanceBaseBuffer", value.BaseBindingName, detail + "Supply the original16-byte UnityDrawCallInfo at this draw-lifetime alias. Preserve every byte, including unread unity_InstanceCount/padding. Keep the scalar base Int32 bits at byte0 unchanged. Generic native-global providers cannot fulfill this typed bit-preservation contract.");
            foreach (var b in value.Buffers)
            {
                string meaning = b.Layout.ElementStrideBytes == 128 ? "Preserve both original128-byte elements and both original matrices, including unread columns and all padding."
                    : b.ShCWIsOriginalBakedOcclusion ? "Preserve both original112-byte SH elements and all seven Float32 vectors. SHC.w contains original per-instance baked occlusion, not ambient padding. Preserve original probe/occlusion assignment and compiled LPPV branch, dot and saturate. Do not zero w, regenerate SH, or apply CPU occlusion again."
                    : "Preserve both original16-byte unity_LightmapST elements. Preserve renderer lightmap index, original UVs and batching preprocessing together. Do not reconstruct, compose or double-apply atlas transforms.";
                Add("OriginalInstance" + b.ProducerKind + "Buffer", b.BindingName, detail + meaning + " Preserve every original bit, interleaving, unread lane, buffer ownership and ordering. This is not RuntimeBufferPlan padding-zero storage. Native original producer and draw-lifetime alias delivery remain unfulfilled; a generic provider is not sufficient.");
            }
        }
    }
}
