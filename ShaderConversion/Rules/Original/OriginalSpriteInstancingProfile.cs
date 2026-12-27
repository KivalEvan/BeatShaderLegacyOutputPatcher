using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Original native SpriteRenderer data is separate from authored material values.
    internal static class OriginalSpriteInstancingProfile
    {
        private const string Instance = "INSTANCING_ON", Stereo = "UNITY_SINGLE_PASS_STEREO", External = "ETC1_EXTERNAL_ALPHA", Snap = "PIXELSNAP_ON";
        private static readonly string[] Properties = { "_MainTex", "_Color", "PixelSnap", "_RendererColor", "_Flip", "_AlphaTex", "_EnableExternalAlpha" };
        private static readonly int[] Types = { 4, 0, 2, 0, 1, 4, 2 }, Flags = { 2, 0, 0, 1, 1, 2, 2 };

        internal static bool IsPass(AssetTypeValueField pass, string version, Func<long, string> name)
        {
            if (version != "2019.4.28f1" || Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                || OriginalDiffuseInstancingProfile.Mode(pass) != null || Text(pass, "m_UseName") != "" || Text(pass, "m_TextureName") != ""
                || !Field(pass, "m_HasInstancingVariant").AsBool || Field(pass, "m_HasProceduralInstancingVariant").AsBool) return false;
            if (new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(s => Items(Field(pass, s), "m_SubPrograms").Count != 0)) return false;
            return new[] { "progVertex", "progFragment" }.All(stage =>
            {
                var records = Items(Field(pass, stage), "m_SubPrograms").Where(r => !Items(r, "m_GlobalKeywordIndices")
                    .Any(k => name(Number(k)) == "ASSET_PIPELINE_COMPATIBILITY")).ToArray();
                return records.Length == 16 && records.Select(r => Selector(r, name)).OrderBy(k => k).SequenceEqual(Enumerable.Range(0, 16));
            });
        }

        private static int Selector(AssetTypeValueField record, Func<long, string> name)
        {
            var global = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            if (global.Distinct(StringComparer.Ordinal).Count() != global.Length || !global.All(k => k == Instance || k == Stereo || k == External)
                || local.Length > 1 || local.Any(k => k != Snap)) return -1;
            return (global.Contains(Stereo) ? 1 : 0) | (local.Contains(Snap) ? 2 : 0) | (global.Contains(Instance) ? 4 : 0) | (global.Contains(External) ? 8 : 0);
        }

        internal static OriginalInstanceStageRequirement CreateIfPresent(AssetTypeValueField record, int stage, bool stereo,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            IEnumerable<int> links, byte[] program)
        {
            Require(IsPass(pass, version, name), "Unqualified original native sprite pass/cohort");
            Require(properties.Count == Properties.Length && properties.Keys.OrderBy(k => k, StringComparer.Ordinal)
                .SequenceEqual(Properties.OrderBy(k => k, StringComparer.Ordinal)), "Unqualified original native sprite material properties");
            for (int i = 0; i < Properties.Length; i++)
            {
                var p = properties[Properties[i]];
                Require(Number(p, "m_Type") == Types[i] && Number(p, "m_Flags") == Flags[i]
                    && Items(p, "m_Attributes").Select(a => a.AsString).SequenceEqual(i == 2 ? new[] { "MaterialToggle" } : new string[0]),
                    "Unqualified original native sprite property contract: " + Properties[i]);
                if (Types[i] == 4) Require(Number(Field(p, "m_DefTexture"), "m_TexDim") == 2, "Original sprite material texture must remain Texture2D");
            }
            int key = Selector(record, name); bool vertex = stage == 1, instanced = (key & 4) != 0;
            Require(key >= 0 && (stage == 0 || vertex) && ((key & 1) != 0) == stereo
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == (instanced ? 2049 : 1), "Unqualified original native sprite stage/model/selectors");
            var channels = Field(record, "m_Channels"); var mesh = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 25 : 0) && (vertex ? mesh.Count == 3
                && mesh.Select(c => Number(c, "source") + "=" + Number(c, "target")).SequenceEqual(new[] { "0=0", "3=3", "4=5" }) : mesh.Count == 0),
                "Unqualified original native sprite mesh channels");
            if (!instanced) return null;
            var groups = Items(record, "m_ConstantBuffers");
            var arrays = groups.Where(g => name(Number(g, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)).ToArray();
            var info = groups.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
            Require(vertex ? arrays.Length == 2 && info != null : arrays.Length == 0 && info == null,
                "Original sprite instances require only the original vertex matrix/sprite/base groups");
            int Slot(AssetTypeValueField group)
            {
                var bindings = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(bindings.Length == 1 && Number(bindings[0], "m_Index") >= 0 && Number(bindings[0], "m_Index") < 15, "Invalid original native sprite register");
                return checked((int)Number(bindings[0], "m_Index"));
            }
            var bindings = new List<OriginalInstanceArrayBinding>(); int? baseSlot = null;
            if (vertex)
            {
                var vectors = Items(info, "m_VectorParams");
                Require(Number(info, "m_Size") == 16 && Items(info, "m_MatrixParams").Count == 0 && Items(info, "m_StructParams").Count == 0 && vectors.Count == 1
                    && name(Number(vectors[0], "m_NameIndex")) == "unity_BaseInstanceID" && Number(vectors[0], "m_Index") == 0 && Number(vectors[0], "m_Type") == 1
                    && Number(vectors[0], "m_ArraySize") == 0 && Number(vectors[0], "m_Dim") == 1, "Original sprite base requires the exact scalar Int32");
                baseSlot = Slot(info);
                var matrices = arrays.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDraw0");
                var sprite = arrays.SingleOrDefault(g => name(Number(g, "m_NameIndex")) == "UnityInstancing_PerDrawSprite");
                Require(matrices != null && sprite != null, "Original sprite instance producer groups differ");
                var matrixStructure = Structure(matrices, "unity_Builtins0Array", 128, name); var members = Items(matrixStructure, "m_MatrixMembers");
                Require(members.Count == 2 && Items(matrixStructure, "m_VectorMembers").Count == 0, "Original sprite matrix members differ");
                for (int i = 0; i < 2; i++)
                {
                    var matrix = members.SingleOrDefault(m => name(Number(m, "m_NameIndex")) == (i == 0 ? "unity_ObjectToWorldArray" : "unity_WorldToObjectArray"));
                    Require(matrix != null && Number(matrix, "m_Index") == i * 64 && Number(matrix, "m_Type") == 0 && Number(matrix, "m_ArraySize") == 0
                        && Number(matrix, "m_RowCount") == 4, "Original sprite interleaved matrix member differs");
                }
                var spriteStructure = Structure(sprite, "PerDrawSpriteArray", 32, name);
                var colors = Items(spriteStructure, "m_VectorMembers");
                Require(colors.Count == 2 && Items(spriteStructure, "m_MatrixMembers").Count == 0, "Original sprite native members differ");
                RequireVector(colors, "unity_SpriteRendererColorArray", 0, 4, name); RequireVector(colors, "unity_SpriteFlipArray", 16, 2, name);
                OriginalInstanceStagePlan matrixPlan;
                try { matrixPlan = D3D11SimpleObjectInstancingContract.Describe(program, stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, Slot(matrices)); }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original sprite matrix program: " + e.Message); }
                Require(!matrixPlan.TransfersInstanceId && matrixPlan.Arrays.Single().Profile == OriginalInstanceArrayProfile.ObjectToWorld,
                    "Original sprite requires its absent flat carrier and object-to-world-only prefix");
                bindings.Add(matrixPlan.Arrays.Single()); bindings.Add(new OriginalInstanceArrayBinding(Slot(sprite), OriginalInstanceArrayProfile.SpriteRenderer));
            }
            else
            {
                OriginalInstanceStagePlan fragment;
                try { fragment = D3D11SimpleObjectInstancingContract.Describe(program, stage, stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, null, null); }
                catch (ArgumentException e) { throw new UnsupportedShaderException("Original sprite fragment program: " + e.Message); }
                Require(!fragment.TransfersInstanceId, "Original sprite fragment must retain its absent instance input");
            }
            return new OriginalInstanceStageRequirement(new OriginalInstanceStagePlan(stage,
                stereo ? OriginalObjectInstanceMode.PairedStereo : OriginalObjectInstanceMode.OriginalMono, baseSlot, bindings, false),
                checked((int)Number(record, "m_BlobIndex")), links, version);
        }

        private static AssetTypeValueField Structure(AssetTypeValueField group, string semantic, int stride, Func<long, string> name)
        {
            UnityConstantBufferStructures.Validate(group, name); var structures = Items(group, "m_StructParams");
            Require(Number(group, "m_Size") == 2 * stride && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0 && structures.Count == 1
                && name(Number(structures[0], "m_NameIndex")) == semantic && Number(structures[0], "m_Index") == 0
                && Number(structures[0], "m_ArraySize") == 2 && Number(structures[0], "m_StructSize") == stride, "Original sprite native array extent/stride differs");
            return structures[0];
        }
        private static void RequireVector(IEnumerable<AssetTypeValueField> fields, string semantic, int offset, int width, Func<long, string> name)
        {
            var field = fields.SingleOrDefault(f => name(Number(f, "m_NameIndex")) == semantic);
            Require(field != null && Number(field, "m_Index") == offset && Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0
                && Number(field, "m_Dim") == width, "Original sprite native Float32 member differs: " + semantic);
        }

        internal static RuntimeNativeBufferPlan NativeGroup(AssetTypeValueField group, AssetTypeValueField record, int stage, Func<long, string> name)
        {
            var fields = Items(group, "m_VectorParams"); bool vertex = stage == 1, instanced = (Selector(record, name) & 4) != 0;
            int size = vertex || !instanced ? 32 : 16;
            Require((vertex || stage == 0) && Number(group, "m_Size") == size && fields.Count == (vertex ? 2 : 1)
                && Items(group, "m_MatrixParams").Count == 0 && Items(group, "m_StructParams").Count == 0, "Original SpriteRenderer native group differs");
            if (vertex) { RequireVector(fields, "_RendererColor", 0, 4, name); RequireVector(fields, "_Flip", 16, 2, name); }
            else RequireVector(fields, "_EnableExternalAlpha", instanced ? 0 : 24, 1, name);
            var members = fields.Select(f => new RuntimeNativeBufferMember(new RuntimeBufferParameter(name(Number(f, "m_NameIndex")),
                checked((int)Number(f, "m_Index")), checked((int)Number(f, "m_Dim"))), false,
                "UNFULFILLED exact original SpriteRenderer native draw value, override precedence and lifetime; authored property names supply no producer or defaults.")).ToArray();
            return new RuntimeNativeBufferPlan("UnityPerDrawSprite", size, members);
        }
        internal static void AddRequirements(OriginalInstanceStageRequirement value, int subshader, int pass, List<ShaderRuntimeRequirement> requirements)
        {
            string detail = "UNFULFILLED exact original Unity2019.4.28f1 SpriteRenderer draw, engine data and buffers. Preserve original Int32 B in{0,1}; nonempty S,N require widened S+N-1<=1-B, and zero instances read nothing. MONO retains genuine V; paired stereo requires P=2*V+E with complete source-eye pairs, physical start2*S/count2*N without overflow. Keep Q=V+B, original Q<<3 matrices and Q<<1 native sprite addresses. Preserve the absent flat instance carrier, all original mesh/color/UV streams, PixelSnap/external-alpha variants, renderer order, material/native overrides and draw lifetime. No host defaults, inferred capacity, clamp, split, noninstanced substitute or native admission is supplied. ";
            void Add(string kind, string binding, string text) => requirements.Add(new ShaderRuntimeRequirement(kind, binding, text, subshader, pass) { InstanceStage = value });
            Add("OriginalInstanceStageDraw", "OriginalNativeSpriteDraw", detail); Add("OriginalInstanceStageLink", value.Plan.CarrierSemantic, detail + "Every exact global/local source-stage selector pair has independent offline link proof; source indices grant no native dispatch.");
            if (value.BaseBindingName != null) Add("OriginalInstanceBaseBuffer", value.BaseBindingName, detail + "Preserve all16 original base/count/padding bytes at this draw-lifetime alias.");
            foreach (var buffer in value.Buffers) Add("OriginalInstance" + buffer.ProducerKind + "Buffer", buffer.BindingName, detail
                + (buffer.Layout.Profile == OriginalInstanceArrayProfile.SpriteRenderer
                    ? "Preserve all64 original engine-owned bytes as two32-byte elements: renderer Color.rgba at0 and Flip.xy at16, including unread Flip.zw and all original override precedence. Never populate this native array from similarly named authored properties, host SpriteRenderer values or defaults."
                    : "Preserve all256 original matrix bytes, both interleaved128-byte elements, unread inverse matrices and padding.")
                + " Exact original producer and alias delivery remain unfulfilled; generic providers cannot satisfy this typed contract.");
        }
    }
}
