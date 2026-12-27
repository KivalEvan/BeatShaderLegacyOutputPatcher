using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The complete original five-pass cohort is qualified before compatibility
    // records are appended. Native values and ping-pong resources remain unfulfilled.
    internal sealed class LegacyCustomBloomProfile
    {
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO";
        internal readonly Dictionary<string, int[]> Masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        internal RuntimeNativeBufferPlan Globals { get; private set; }
        private readonly int stage, passIndex;
        private readonly bool stereo;

        private LegacyCustomBloomProfile(int stage, bool stereo, int passIndex)
        { this.stage = stage; this.stereo = stereo; this.passIndex = passIndex; }

        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (version != "2018.1.6f1") return false;
            foreach (var pass in Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes")))
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                foreach (var record in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                    if (Items(record, "m_TextureParams").Any(t => names.TryGetValue(Number(t, "m_NameIndex"), out var n) && n == "_SourceTex")
                        || Items(record, "m_ConstantBuffers").SelectMany(b => Items(b, "m_VectorParams"))
                            .Any(f => names.TryGetValue(Number(f, "m_NameIndex"), out var n) && n == "_Filter")) return true;
            }
            return false;
        }

        internal static void RequireOwner(AssetTypeValueField tree, string version, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(version == "2018.1.6f1" && Field(tree, "m_ShaderIsBaked").AsBool
                && Items(tree, "platforms").Count == 1 && Number(Items(tree, "platforms")[0]) == 4,
                "Unqualified original custom bloom source version or platform");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(Items(tree, "m_Dependencies").Count == 0 && Items(form, "m_Dependencies").Count == 0
                && Text(form, "m_FallbackName") == "", "Original custom bloom has no dependency or fallback contract");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 5
                && Items(Field(subs[0], "m_Tags"), "tags").Count == 0 && Number(subs[0], "m_LOD") == 0,
                "Original custom bloom requires its complete five-pass owner");
            Require(properties.Count == 1 && properties.TryGetValue("_MainTex", out var main)
                && Number(main, "m_Type") == 4 && Number(main, "m_Flags") == 0
                && Number(Field(main, "m_DefTexture"), "m_TexDim") == 2
                && Text(Field(main, "m_DefTexture"), "m_DefaultName") == "white",
                "Unqualified original custom bloom authored/native ownership");
            var vertexIndices = new Dictionary<bool, long>(); var fragmentIndices = new HashSet<long>();
            var passes = Items(subs[0], "m_Passes");
            for (int pi = 0; pi < passes.Count; pi++)
            {
                var pass = passes[pi]; var state = Field(pass, "m_State");
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && Text(pass, "m_Name") == "" && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                    && Text(state, "m_Name") == "" && Items(Field(state, "m_Tags"), "tags").Count == 0
                    && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0)
                    && pass["progRayTracing"].IsDummy,
                    "Unqualified original custom bloom pass topology");
                RequireState(state, pi);
                var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                foreach (string stageName in new[] { "progVertex", "progFragment" })
                {
                    int stage = stageName == "progVertex" ? 1 : 0;
                    var records = Items(Field(pass, stageName), "m_SubPrograms"); var selectors = new HashSet<bool>();
                    Require(records.Count == 2, "Incomplete original custom bloom MONO/SPS pair");
                    foreach (var record in records)
                    {
                        bool stereo = ReadSelector(record, stage, i => names[i]);
                        Require(selectors.Add(stereo), "Duplicate original custom bloom selector");
                        CreateRecord(record, stage, stereo, pi, i => names[i], properties);
                        long index = Number(record, "m_BlobIndex");
                        if (stage == 1)
                        {
                            if (vertexIndices.TryGetValue(stereo, out var original))
                                Require(index == original, "Original custom bloom vertex program reuse differs");
                            else vertexIndices.Add(stereo, index);
                        }
                        else Require(fragmentIndices.Add(index), "Original custom bloom fragment envelope identities differ");
                    }
                }
            }
            Require(vertexIndices.Values.Distinct().Count() == 2 && fragmentIndices.Count == 10
                && !vertexIndices.Values.Any(fragmentIndices.Contains), "Unqualified original custom bloom program-index cohort");
        }

        private static void RequireState(AssetTypeValueField state, int pass)
        {
            Require(new[] { "zClip:1", "zTest:8", "zWrite:0", "culling:0", "offsetFactor:0", "offsetUnits:0", "alphaToMask:0" }
                .All(s => { var p = s.Split(':'); return Field(Field(state, p[0]), "val").AsFloat == int.Parse(p[1]); })
                && !Field(state, "rtSeparateBlend").AsBool && !Field(state, "lighting").AsBool && Number(state, "fogMode") == -1,
                "Unqualified original custom bloom depth/raster state");
            for (int target = 0; target < 8; target++)
            {
                var blend = Field(state, "rtBlend" + target); int destination = pass == 2 && target == 0 ? 1 : 0;
                Require(Field(Field(blend, "srcBlend"), "val").AsFloat == 1 && Field(Field(blend, "srcBlendAlpha"), "val").AsFloat == 1
                    && Field(Field(blend, "destBlend"), "val").AsFloat == destination && Field(Field(blend, "destBlendAlpha"), "val").AsFloat == destination
                    && Field(Field(blend, "blendOp"), "val").AsFloat == 0 && Field(Field(blend, "blendOpAlpha"), "val").AsFloat == 0
                    && Field(Field(blend, "colMask"), "val").AsFloat == 15,
                    "Unqualified original custom bloom blend state");
            }
        }

        internal static LegacyCustomBloomProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, int passIndex, bool qualifiedOwner, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (!qualifiedOwner) return null;
            Require(version == "2018.1.6f1" && !cubemap && passIndex >= 0 && passIndex < 5,
                "Unqualified original custom bloom pass or source version");
            Require(ReadSelector(record, stage, name) == stereo, "Unqualified original custom bloom stereo mode");
            return CreateRecord(record, stage, stereo, passIndex, name, properties);
        }

        private static bool ReadSelector(AssetTypeValueField record, int stage, Func<long, string> name)
        {
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            Require((stage == 0 || stage == 1) && Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 33
                && keys.Length <= 1 && keys.All(k => k == Stereo)
                && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified original custom bloom stage, selector or loose binding");
            return keys.Length == 1;
        }

        private static LegacyCustomBloomProfile CreateRecord(AssetTypeValueField record, int stage, bool stereo, int passIndex,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            Require(properties.Count == 1 && properties.TryGetValue("_MainTex", out var main)
                && Number(main, "m_Type") == 4 && Number(main, "m_Flags") == 0
                && Number(Field(main, "m_DefTexture"), "m_TexDim") == 2,
                "Original custom bloom requires its authored Texture2D and native-only inputs");
            bool vertex = stage == 1; var result = new LegacyCustomBloomProfile(stage, stereo, passIndex);
            var channels = Field(record, "m_Channels"); var streams = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 17 : 0) && streams.Count == (vertex ? 2 : 0)
                && streams.Select((c, i) => Number(c, "source") == (i == 0 ? 0 : 4) && Number(c, "target") == (i == 0 ? 0 : 5)).All(v => v),
                "Unqualified original custom bloom position/UV streams");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            string[] expected = vertex ? stereo ? new[] { "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "UnityPerDraw", "UnityPerFrame" } : new[] { "$Globals" };
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected) && bindings.Count == groups.Count,
                "Unqualified original custom bloom buffer set/order");
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; string semantic = expected[i];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == i && Items(group, "m_StructParams").Count == 0,
                    "Unqualified original custom bloom buffer binding/structure");
                var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                int size = semantic == "$Globals" ? 80 : semantic == "UnityPerDraw" ? 160 : semantic == "UnityPerFrame" ? 368
                    : semantic == "UnityStereoGlobals" ? 1088 : 16;
                Require(Number(group, "m_Size") == size, "Unqualified original custom bloom buffer size");
                var masks = new int[size / 16]; result.Masks.Add(semantic, masks);
                if (semantic == "$Globals")
                {
                    string[] fields = passIndex == 0 ? new[] { "_MainTex_TexelSize", "_Filter" }
                        : passIndex >= 3 ? new[] { "_MainTex_TexelSize", "_Intensity" } : new[] { "_MainTex_TexelSize" };
                    Require(matrices.Count == 0 && vectors.Count == fields.Length, "Unqualified original custom bloom native fields");
                    var members = new List<RuntimeNativeBufferMember>();
                    for (int f = 0; f < fields.Length; f++)
                    {
                        int offset = fields[f] == "_Intensity" ? 64 : 32 + f * 16; int width = fields[f] == "_Intensity" ? 1 : 4;
                        FieldLayout(vectors[f], name, fields[f], offset, 0, width, 0, false);
                        masks[offset / 16] = f == 0 ? 3 : (1 << width) - 1;
                        members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter(fields[f], offset, width), false, NativeValue(fields[f])));
                    }
                    result.Globals = new RuntimeNativeBufferPlan(semantic, size, members.AsReadOnly());
                }
                else if (semantic == "UnityStereoEyeIndex")
                {
                    Require(vectors.Count == 1 && matrices.Count == 0, "Unqualified original custom bloom eye group");
                    FieldLayout(vectors[0], name, "unity_StereoEyeIndex", 0, 1, 1, 0, false); masks[0] = 1;
                }
                else
                {
                    Require(vectors.Count == 0 && matrices.Count == 1, "Unqualified original custom bloom matrix group");
                    bool draw = semantic == "UnityPerDraw"; int offset = draw ? 0 : stereo ? 384 : 272;
                    FieldLayout(matrices[0], name, draw ? "unity_ObjectToWorld" : stereo ? "unity_StereoMatrixVP" : "unity_MatrixVP",
                        offset, 0, 4, semantic == "UnityStereoGlobals" ? 2 : 0, true);
                    for (int row = 0; row < (semantic == "UnityStereoGlobals" ? 8 : 4); row++) masks[offset / 16 + row] = 15;
                }
            }
            var textures = Items(record, "m_TextureParams"); bool combine = !vertex && passIndex == 3;
            Require(textures.Count == (vertex ? 0 : combine ? 2 : 1), "Unqualified original custom bloom texture count");
            for (int i = 0; i < textures.Count; i++)
                Require(name(Number(textures[i], "m_NameIndex")) == (combine && i == 0 ? "_SourceTex" : "_MainTex")
                    && Number(textures[i], "m_Index") == i && Number(textures[i], "m_SamplerIndex") == (combine ? 1 - i : 0)
                    && Number(textures[i], "m_Dim") == 2 && !Field(textures[i], "m_MultiSampled").AsBool,
                    "Unqualified original custom bloom ordinary Texture2D/sampler binding");
            return result;
        }

        private static void FieldLayout(AssetTypeValueField field, Func<long, string> name, string semantic,
            int offset, int type, int width, int count, bool matrix)
            => Require(name(Number(field, "m_NameIndex")) == semantic && Number(field, "m_Index") == offset
                && Number(field, "m_Type") == type && Number(field, "m_ArraySize") == count
                && Number(field, matrix ? "m_RowCount" : "m_Dim") == width, "Unqualified original custom bloom field: " + semantic);

        private static string NativeValue(string field)
        {
            if (field == "_MainTex_TexelSize") return "UNFULFILLED exact original draw's Float32 four-vector for the effective _MainTex Texture2D. Preserve all original bits, including unread zw, signed xy, actual resource/view identity, encoding, extent, orientation, material/renderer precedence and draw lifetime. Compiled UV offsets read xy; this does not prove a reciprocal-size or sign convention. Do not compute guessed reciprocals, flip signs, clamp dimensions or use another pass/texture's size.";
            if (field == "_Filter") return "UNFULFILLED exact original prefilter draw's packed Float32 four-vector, read in all lanes by the retained threshold/soft-filter arithmetic. Preserve original bits, assignment, timing, ownership and property precedence. No original producer, default or mapping from URP bloom threshold/knee/settings is proved; do not reconstruct these values.";
            return "UNFULFILLED exact original draw's Float32 _Intensity value at byte64, read in the retained filtered-RGB multiply. Preserve original bits, assignment, timing and native property precedence for this pass. No producer, default, exposure conversion or mapping from URP bloom intensity is proved.";
        }

        internal RuntimeNativeTexturePlan Texture(string semantic)
            => stage == 0 && passIndex == 3 && semantic == "_SourceTex" ? new RuntimeNativeTexturePlan(semantic, 2,
                "UNFULFILLED exact original combine draw's native _SourceTex Texture2D at t0/s1, distinct from authored _MainTex at t1/s0. Preserve its actual original ping-pong/source producer, contents, identity, view, format/encoding, extent, orientation, UV correspondence, sampler/addressing/mips, target, production time, assignment and lifetime. Preserve the original selected five-pass schedule and additive pass2 state; a matching name/dimension does not establish this relationship. No assumed pass output, host camera/bloom/opaque texture, generated resource, array conversion or substitute producer is supplied.") : null;

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("LegacyCustomBloomDraw", "Original2018_1CustomBloom",
                "UNFULFILLED original Unity2018.1.6f1 five-pass draw/producer ownership. Preserve original ordered pass selection, position/UV0 streams, material defaults/overrides, complete native80-byte groups and every stored word, including padding and unread fields. Keep original targets, viewport/scissor, formats/encoding, extents, orientation, lifetimes and the actual ping-pong source/target schedule. Pass2 alone has One/One RGB/alpha blending; the other four retain One/Zero. Retain all compiled filter/threshold, offset, average, intensity and source-add arithmetic/control and ordinary Texture2D samplers. Exact native TexelSize/Filter/Intensity values and combine SourceTex production remain unproved; never substitute URP settings, reciprocal dimensions, textures or a scheduler. "
                + (stage == 1 ? stereo
                    ? "The SPI vertex rewrite uses instanceID & 1 for the declared original Int32 eye read and retains original ObjectToWorld and per-eye VP. Require original source-eye/UV/resource and destination-layer correspondence. "
                    : "The MONO vertex retains original ObjectToWorld/VP and UV0. Preserve their exact original draw values and source/target correspondence. "
                    : "The fragment declares no original camera or eye-index read. Preserve UV0 interpolation from its paired vertex and the original source-eye/resource/destination correspondence; its ordinary2D samples are not converted to texture arrays. ")
                + "No native delivery, provider approval, runtime admission or original appearance parity is supplied.", subshader, pass);

        internal static void ValidateProgram(int stage, byte[] dxbc, StageConversionReport report)
        {
            bool vertex = stage == 1;
            var inputs = vertex ? new[] { "POSITION:0:0:0:15:7", "TEXCOORD:0:0:1:3:3" }
                : new[] { "SV_POSITION:0:1:0:15:0", "TEXCOORD:0:0:1:3:3" };
            Require((vertex || stage == 0) && report.OriginalInputs.All(i => i.ComponentType == 3)
                && report.OriginalInputs.Select(i => i.Semantic.ToUpperInvariant() + ":" + i.SemanticIndex + ":" + i.SystemValue
                    + ":" + i.Register + ":" + i.SignatureMask + ":" + i.ConsumedMask).SequenceEqual(inputs)
                && !report.UsesFragmentDiscard && !report.WritesFragmentDepth && report.StereoTextureSampleCount == 0,
                "Unqualified original custom bloom compiled input/control interface");
            var outputs = new List<string>();
            for (int chunk = 0; chunk < BitConverter.ToUInt32(dxbc, 28); chunk++)
            {
                int start = checked((int)BitConverter.ToUInt32(dxbc, 32 + chunk * 4));
                if (Encoding.ASCII.GetString(dxbc, start, 4) != "OSGN") continue;
                int data = start + 8, count = checked((int)BitConverter.ToUInt32(dxbc, data));
                for (int i = 0; i < count; i++)
                {
                    int p = data + 8 + i * 24, text = data + checked((int)BitConverter.ToUInt32(dxbc, p));
                    int end = text; while (dxbc[end] != 0) end++;
                    Require((dxbc[p + 21] & dxbc[p + 20]) == 0, "Original custom bloom output has unwritten components");
                    outputs.Add(Encoding.ASCII.GetString(dxbc, text, end - text).ToUpperInvariant() + ":" + BitConverter.ToUInt32(dxbc, p + 4)
                        + ":" + BitConverter.ToUInt32(dxbc, p + 8) + ":" + BitConverter.ToUInt32(dxbc, p + 12) + ":"
                        + BitConverter.ToUInt32(dxbc, p + 16) + ":" + dxbc[p + 20]);
                }
            }
            Require(outputs.SequenceEqual(vertex ? new[] { "SV_POSITION:0:1:3:0:15", "TEXCOORD:0:0:3:1:3" }
                : new[] { "SV_TARGET:0:0:3:0:15" }), "Unqualified original custom bloom compiled output/link interface");
        }
    }
}
