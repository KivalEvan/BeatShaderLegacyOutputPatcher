using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // This original single-sample ForwardBase family is independent of the
    // ten-sample packed capture family. Its native capture remains unfulfilled.
    internal static class LegacyFresnelPackedCaptureProfile
    {
        private const string Stereo = "UNITY_SINGLE_PASS_STEREO";

        internal static bool IsCandidate(AssetTypeValueField tree, string version)
        {
            if (version != "2018.1.6f1" && version != "2019.3.15f1") return false;
            foreach (var sub in Items(Field(tree, "m_ParsedForm"), "m_SubShaders"))
            {
                var passes = Items(sub, "m_Passes");
                if (passes.Count < 2 || Number(passes[0], "m_Type") != 2 || Text(passes[0], "m_TextureName") != "") continue;
                foreach (var pass in passes.Skip(1))
                {
                    var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                    foreach (var record in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                        if (Items(record, "m_TextureParams").Any(t => names.TryGetValue(Number(t, "m_NameIndex"), out var n) && n == "_GrabTexture")
                            && Items(record, "m_ConstantBuffers").SelectMany(b => Items(b, "m_VectorParams"))
                                .Any(f => names.TryGetValue(Number(f, "m_NameIndex"), out var n) && n == "_FresnelIntensity")) return true;
                }
            }
            return false;
        }

        internal static void RequireOwner(AssetTypeValueField tree, string version, Dictionary<string, AssetTypeValueField> properties)
        {
            RequireVersion(version);
            Require(Field(tree, "m_ShaderIsBaked").AsBool && Items(tree, "platforms").Count == 1
                && Number(Items(tree, "platforms")[0]) == 4, "Unqualified original Fresnel capture backend");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2 && Number(subs[0], "m_LOD") == 0,
                "Original Fresnel capture requires its complete two-pass owner");
            RequireProperties(properties);
            var dependencies = Items(tree, "m_Dependencies");
            Require(dependencies.Count == 2 && Number(dependencies[0], "m_PathID") == 7 && Number(dependencies[1], "m_PathID") == 6
                && Number(dependencies[0], "m_FileID") == Number(dependencies[1], "m_FileID")
                && (Number(dependencies[0], "m_FileID") == 1 || Number(dependencies[0], "m_FileID") == 2)
                && Items(form, "m_Dependencies").Count == 0 && Text(form, "m_FallbackName") == "Diffuse",
                "Unqualified original Fresnel capture dependency shape");
            RequireTags(Field(subs[0], "m_Tags"), new[] { "IGNOREPROJECTOR:true", "QUEUE:Transparent", "RENDERTYPE:Transparent" });
            var passes = Items(subs[0], "m_Passes"); var capture = passes[0]; var draw = passes[1];
            Require(Number(capture, "m_Type") == 2 && Text(capture, "m_Name") == "",
                "Unqualified original Fresnel capture side effect");
            LegacyPackedCaptureProfile.RequireCapture(capture, version);
            RequireEmptyStages(capture, version, true);
            Require(Number(draw, "m_Type") == 0 && Number(draw, "m_ProgramMask") == 6
                && Text(draw, "m_Name") == "" && Text(draw, "m_UseName") == "" && Text(draw, "m_TextureName") == ""
                && !Field(draw, "m_HasInstancingVariant").AsBool && !Field(draw, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original Fresnel capture continuation");
            RequireEmptyStages(draw, version, false);
            RequireTags(Field(Field(draw, "m_State"), "m_Tags"), new[] {
                "IGNOREPROJECTOR:true", "LIGHTMODE:ForwardBase", "QUEUE:Transparent", "RENDERTYPE:Transparent", "SHADOWSUPPORT:true" });
            RequireDrawState(Field(draw, "m_State"));
            var names = Items(draw, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
            var indices = new HashSet<long>();
            foreach (string stageName in new[] { "progVertex", "progFragment" })
            {
                int stage = stageName == "progVertex" ? 1 : 0; int count = stage == 1 ? 16 : 8;
                var records = Items(Field(draw, stageName), "m_SubPrograms"); var selectors = new HashSet<int>();
                Require(records.Count == count, "Incomplete original Fresnel capture selector cohort");
                foreach (var record in records)
                {
                    int selector = ReadSelector(record, stage, version, i => names[i]);
                    Require(selectors.Add(selector) && indices.Add(Number(record, "m_BlobIndex")),
                        "Duplicate original Fresnel capture selector or program identity");
                    Plan(record, stage, (selector & 1) != 0, version, i => names[i], properties,
                        new List<BufferBindingEdit>(), new RuntimeBufferPlanCollector(),
                        new List<ShaderRuntimeRequirement>(), 0, 1);
                }
                Require(selectors.SetEquals(Enumerable.Range(0, count)), "Incomplete original Fresnel capture selectors");
            }
        }

        private static void RequireVersion(string version)
            => Require(version == "2018.1.6f1" || version == "2019.3.15f1", "Unqualified original Fresnel capture source version");

        private static void RequireProperties(Dictionary<string, AssetTypeValueField> properties)
        {
            var expected = new Dictionary<string, int> { { "_Color", 0 }, { "_FresnelIntensity", 3 }, { "_Glow", 3 }, { "_CustomColors", 2 } };
            Require(properties.Count == expected.Count && expected.All(p => properties.TryGetValue(p.Key, out var property)
                && Number(property, "m_Type") == p.Value && Number(property, "m_Flags") == 0
                && Number(Field(property, "m_DefTexture"), "m_TexDim") == 1),
                "Unqualified original Fresnel capture authored/native ownership");
        }

        private static void RequireEmptyStages(AssetTypeValueField pass, string version, bool capture)
        {
            var stages = capture ? new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                : new[] { "progGeometry", "progHull", "progDomain" };
            Require(stages.All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0)
                && (version == "2018.1.6f1" ? pass["progRayTracing"].IsDummy : Items(Field(pass, "progRayTracing"), "m_SubPrograms").Count == 0),
                "Unqualified original Fresnel capture extra stage");
        }

        private static void RequireTags(AssetTypeValueField tags, string[] expected)
        {
            var actual = Items(tags, "tags");
            Require(actual.Count == expected.Length && expected.All(e => {
                var pair = e.Split(':'); return actual.Count(t => Text(t, "first").Equals(pair[0], StringComparison.OrdinalIgnoreCase)
                    && Text(t, "second").Equals(pair[1], StringComparison.OrdinalIgnoreCase)) == 1;
            }), "Unqualified original Fresnel capture routing tags");
        }

        private static void RequireDrawState(AssetTypeValueField state)
        {
            Require(new[] { "zClip:1", "zTest:4", "zWrite:0", "culling:2", "offsetFactor:0", "offsetUnits:0", "alphaToMask:0" }
                .All(s => { var p = s.Split(':'); return Field(Field(state, p[0]), "val").AsFloat == int.Parse(p[1]); })
                && !Field(state, "rtSeparateBlend").AsBool && !Field(state, "lighting").AsBool && Number(state, "fogMode") == -1,
                "Unqualified original Fresnel capture draw state");
            for (int target = 0; target < 8; target++)
            {
                var blend = Field(state, "rtBlend" + target);
                Require(new[] { "srcBlend:1", "destBlend:0", "srcBlendAlpha:1", "destBlendAlpha:0", "blendOp:0", "blendOpAlpha:0" }
                    .All(s => { var p = s.Split(':'); return Field(Field(blend, p[0]), "val").AsFloat == int.Parse(p[1]); })
                    && Field(Field(blend, "colMask"), "val").AsFloat == (target == 0 ? 14 : 15),
                    "Unqualified original Fresnel capture blend state");
            }
        }

        private static int ReadSelector(AssetTypeValueField record, int stage, string version, Func<long, string> name)
        {
            RequireVersion(version);
            Require(stage == 0 || stage == 1, "Unqualified original Fresnel capture stage");
            if (version == "2019.3.15f1") Require(Items(record, "m_LocalKeywordIndices").Count == 0,
                "Unqualified original Fresnel capture local selector");
            var keywords = Items(record, version == "2018.1.6f1" ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length && keywords.Contains("DIRECTIONAL")
                && keywords.All(k => k == "DIRECTIONAL" || k == Stereo || k == "LIGHTPROBE_SH" || k == "SHADOWS_SCREEN"
                    || stage == 1 && k == "VERTEXLIGHT_ON"), "Unqualified original Fresnel capture selector");
            return (keywords.Contains(Stereo) ? 1 : 0) | (keywords.Contains("LIGHTPROBE_SH") ? 2 : 0)
                | (keywords.Contains("SHADOWS_SCREEN") ? 4 : 0) | (keywords.Contains("VERTEXLIGHT_ON") ? 8 : 0);
        }

        internal static ShaderRuntimeRequirement CaptureRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalFresnelPerObjectPackedCapture", "_GrabTexture",
                "UNFULFILLED original per-object unnamed capture side effect. The indices identify the unchanged serialized capture, not an executable pass or resource identity. Preserve its complete bytes/state and capture all original prior pixels for EACH object immediately before the original continuation. Retain the actual packed ordinary Texture2D, full native view/format/encoding/extent/orientation, sampler, per-object/camera/source-eye correspondence and capture/draw lifetime. Preserve the original projective coordinates and actual two-eye scale/offset; no half-width, horizontal packing, eye-order assumption, cross-eye clamp, array conversion, opaque/pre-transparent copy or once-per-frame deduplication is equivalent. This family has no declared texel-size input; none is supplied or inferred. Added SPI rendering still requires the corresponding eye/layer and captured prior pixels. No native capture producer, delivery, provider approval or runtime admission is supplied.", subshader, pass,
                nativeTexture: new RuntimeNativeTexturePlan("_GrabTexture", 2,
                    "UNFULFILLED exact original per-object capture Texture2D at t0/s0. Preserve actual resource/view identity, all prior pixels, encoding, sampler and full capture/draw ownership/lifetime. The binding label is not resource identity. No substitute texture or native delivery is supplied."));

        internal static ShaderRuntimeRequirement DrawRequirement(int subshader, int pass, string version)
            => new ShaderRuntimeRequirement("OriginalFresnelPackedCaptureDraw", version,
                "UNFULFILLED original custom capture/ForwardBase draw. Preserve position/normal streams, original position w, all material defaults/renderer overrides, original selection of all16 VS and8 PS records, capture-before-draw order, RGB-only write mask14, render state/targets and draw lifetime. Retain every original arithmetic/control instruction, normal/view normalization, Fresnel power/glow and one ordinary projective capture sample. Keep complete native groups and unread components/padding, original ProjectionParams, V/VP, matrices/camera and actual source-eye/capture/destination correspondence. Compatibility MONO retains the original MONO inputs; SPI must preserve E=0,1, paired physical eyes and the VS-to-PS eye/layer link. Do not force lighting keywords, rebuild lighting, infer projection/packing/camera values, use host global buffers or omit the capture. Original dependency/fallback ownership and native producers/aliases/capture scheduling remain independently unfulfilled. No runtime admission or original appearance parity is supplied.", subshader, pass);

        internal static ProgramRetargetingPlan Plan(AssetTypeValueField record, int stage, bool stereo, string version, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, List<BufferBindingEdit> edits,
            RuntimeBufferPlanCollector runtimeBuffers, List<ShaderRuntimeRequirement> requirements, int subshader, int pass)
        {
            int selector = ReadSelector(record, stage, version, name); bool vertex = stage == 1;
            Require(((selector & 1) != 0) == stereo && subshader == 0 && pass == 1
                && Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) && Number(record, "m_ShaderHardwareTier") == 3
                && Number(record, "m_ShaderRequirements") == 227, "Unqualified original Fresnel capture stage/model/tier");
            RequireProperties(properties);
            Require(new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" }
                .All(k => Items(record, k).Count == 0), "Unqualified original Fresnel capture loose/structured binding");
            var channels = Field(record, "m_Channels"); var inputs = Items(channels, "m_Channels");
            Require(Number(channels, "m_SourceMap") == (vertex ? 3 : 0) && inputs.Count == (vertex ? 2 : 0)
                && inputs.Select((c, i) => Number(c, "source") == i && Number(c, "target") == i).All(x => x),
                "Unqualified original Fresnel capture mesh streams");
            var textures = Items(record, "m_TextureParams");
            Require(textures.Count == (vertex ? 0 : 1) && textures.All(t => name(Number(t, "m_NameIndex")) == "_GrabTexture"
                && Number(t, "m_Index") == 0 && Number(t, "m_SamplerIndex") == 0 && Number(t, "m_Dim") == 2
                && !Field(t, "m_MultiSampled").AsBool), "Unqualified original Fresnel capture resource layout");
            var expected = vertex ? stereo ? new[] { "UnityPerCamera", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                : new[] { "UnityPerCamera", "UnityPerDraw", "UnityPerFrame" } : stereo
                ? new[] { "$Globals", "UnityStereoGlobals", "UnityStereoEyeIndex" } : new[] { "$Globals", "UnityPerCamera" };
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected) && bindings.Count == groups.Count,
                "Unqualified original Fresnel capture buffer cohort");
            var slots = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>(); var rows = new List<StereoRowMapping>();
            int? stereoSlot = null; string prefix = "_ShaderConversion_OriginalFresnelPackedCapture_"
                + (version == "2018.1.6f1" ? "2018_1" : "2019_3") + (stereo ? "_Spi" : "_Mono") + (vertex ? "_Vertex" : "_Fragment");
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i]; string semantic = expected[i];
                var bound = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(bound.Length == 1 && Number(bound[0], "m_Index") == i && Items(group, "m_StructParams").Count == 0,
                    "Unqualified original Fresnel capture buffer binding/structure");
                int size = semantic == "$Globals" ? 64 : semantic == "UnityPerDraw" ? version == "2018.1.6f1" ? 160 : 176
                    : semantic == "UnityPerCamera" ? vertex && stereo ? 128 : 144 : semantic == "UnityPerFrame" ? 368
                    : semantic == "UnityStereoGlobals" ? 1088 : 16;
                Require(Number(group, "m_Size") == size, "Unqualified original Fresnel capture buffer size");
                var fields = Fields(semantic, vertex, stereo); var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
                Require(vectors.Count + matrices.Count == fields.Count, "Unqualified original Fresnel capture field count");
                foreach (var field in fields)
                {
                    var matches = vectors.Concat(matrices).Where(f => name(Number(f, "m_NameIndex")) == field.Semantic).ToArray();
                    Require(matches.Length == 1, "Unqualified original Fresnel capture field: " + field.Semantic);
                    var actual = matches[0]; bool matrix = matrices.Contains(actual);
                    Require(matrix == (field.MatrixRows != 0) && Number(actual, "m_Index") == field.ByteOffset
                        && Number(actual, "m_Type") == (int)field.NumericType && Number(actual, "m_ArraySize") == field.ArrayCount
                        && Number(actual, matrix ? "m_RowCount" : "m_Dim") == (matrix ? field.MatrixRows : field.ComponentCount),
                        "Unqualified original Fresnel capture field layout: " + field.Semantic);
                }
                slots.Add(new ConstantBufferSlot(i, size / 16, Masks(semantic, vertex, stereo, size)));
                if (semantic == "UnityStereoEyeIndex") { eyes.Add(new BufferScalarLocation(i, 0, 0)); continue; }
                if (semantic == "$Globals")
                {
                    requirements.Add(new ShaderRuntimeRequirement("OriginalFresnelPackedCaptureNativeGlobals", semantic,
                        "UNFULFILLED original mixed/material group ownership and precedence. Retain every byte of the native64-byte group, including unread Color alpha, scalar lanes and padding; preserve original defaults/renderer/material overrides. Do not replace the group or infer values.", subshader, pass,
                        nativeBuffer: new RuntimeNativeBufferPlan(semantic, size, fields.Select(f => new RuntimeNativeBufferMember(f, true, null)).ToList().AsReadOnly())));
                    continue;
                }
                string binding = prefix + "_" + semantic + "_" + (semantic == "UnityStereoGlobals" ? 1056 : size);
                var destination = fields;
                if (semantic == "UnityStereoGlobals")
                {
                    stereoSlot = i;
                    rows.AddRange(vertex ? new[] { new StereoRowMapping(8, 8, 16), new StereoRowMapping(24, 8, 32), new StereoRowMapping(66, 2, 0) }
                        : new[] { new StereoRowMapping(64, 2, 64) });
                    destination = fields.Select(f => new RuntimeBufferParameter(f.Semantic,
                        f.Semantic == "unity_StereoMatrixV" ? 256 : f.Semantic == "unity_StereoMatrixVP" ? 512
                            : f.Semantic == "unity_StereoScaleOffset" ? 0 : 1024,
                        f.ComponentCount, f.MatrixRows, f.ArrayCount, f.NumericType)).ToList();
                }
                var alias = new RuntimeBufferPlan(semantic, binding, semantic == "UnityStereoGlobals" ? 1056 : size,
                    destination.AsReadOnly(), RuntimeBufferLifetime.Draw);
                runtimeBuffers.Add(alias);
                var edit = new BufferBindingEdit { SourceName = semantic, TargetName = binding, TargetSize = alias.ByteSize };
                foreach (var field in destination) edit.ParameterOffsets.Add(field.Semantic, field.ByteOffset);
                edits.Add(edit);
                requirements.Add(new ShaderRuntimeRequirement("OriginalFresnelPackedCaptureSourceRetention", binding,
                    "UNFULFILLED exact original draw-lifetime " + semantic + " ownership and alias delivery. Retain the COMPLETE original " + size
                    + "-byte source group, all declared unread components, unrelated words and padding. "
                    + (semantic == "UnityStereoGlobals" ? vertex
                        ? "Copy ONLY declared original two-eye fields by direct four-byte word copies: V128->256 and VP384->512, each two4x4matrices; scaleOffset1056->0, twofloat4s. "
                        : "Copy ONLY the declared original camera1024->1024, twofloat3s at16-byte stride; no fourth camera component. "
                        : "Copy the complete source group byte-for-byte to this private alias at identical offsets; only the original reported fields are interpreted. ")
                    + "Zero only unlisted destination stereo-alias padding, never source padding. Preserve every source bit, matrix storage and original property precedence without inversion, normalization, recomputation or invented fields. Never bind a private alias as a host global buffer. Preserve original source-eye/capture/target correspondence; no snapshotter, native producer, alias assembler/delivery, provider approval or runtime admission is supplied.", subshader, pass));
            }
            return new ProgramRetargetingPlan(stage, slots, textures.Select(t => new TextureSlot(0, 3)), textures.Select(t => 0),
                eyes, stereoSlot, rows, vertex && stereo, stereo);
        }

        private static List<RuntimeBufferParameter> Fields(string semantic, bool vertex, bool stereo)
        {
            if (semantic == "$Globals") return new List<RuntimeBufferParameter> { new RuntimeBufferParameter("_Color", 32, 4),
                new RuntimeBufferParameter("_FresnelIntensity", 48, 1), new RuntimeBufferParameter("_Glow", 52, 1) };
            if (semantic == "UnityPerCamera") return new List<RuntimeBufferParameter> {
                new RuntimeBufferParameter(vertex ? "_ProjectionParams" : "_WorldSpaceCameraPos", vertex && !stereo ? 80 : 64, vertex ? 4 : 3) };
            if (semantic == "UnityPerDraw") return new List<RuntimeBufferParameter> {
                new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4), new RuntimeBufferParameter("unity_WorldToObject", 64, 4, matrixRows: 4) };
            if (semantic == "UnityPerFrame") return new List<RuntimeBufferParameter> {
                new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4), new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) };
            if (semantic == "UnityStereoEyeIndex") return new List<RuntimeBufferParameter> {
                new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) };
            return vertex ? new List<RuntimeBufferParameter> {
                new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2),
                new RuntimeBufferParameter("unity_StereoMatrixV", 128, 4, matrixRows: 4, arrayCount: 2),
                new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }
                : new List<RuntimeBufferParameter> { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) };
        }

        private static int[] Masks(string semantic, bool vertex, bool stereo, int size)
        {
            var masks = new int[size / 16];
            if (semantic == "$Globals") { masks[2] = 7; masks[3] = 3; }
            else if (semantic == "UnityPerCamera") masks[vertex && !stereo ? 5 : 4] = vertex ? 1 : 7;
            else if (semantic == "UnityPerDraw") { for (int i = 0; i < 7; i++) masks[i] = i < 4 ? 15 : 7; }
            else if (semantic == "UnityPerFrame") { for (int i = 9; i < 13; i++) masks[i] = 4; for (int i = 17; i < 21; i++) masks[i] = 15; }
            else if (semantic == "UnityStereoEyeIndex") masks[0] = 1;
            else if (vertex) { for (int i = 8; i < 16; i++) masks[i] = 4; for (int i = 24; i < 32; i++) masks[i] = 15; masks[66] = masks[67] = 15; }
            else masks[64] = masks[65] = 7;
            return masks;
        }

        internal static void ValidateProgram(int stage, byte[] dxbc, StageConversionReport report)
        {
            bool vertex = stage == 1;
            Require(stage == 0 || vertex, "Unqualified original Fresnel capture compiled stage");
            var expected = vertex ? new[] { "POSITION:0:0:15:15", "NORMAL:0:1:7:7" }
                : new[] { "SV_POSITION:0:0:15:0", "TEXCOORD:0:1:15:7", "TEXCOORD:1:2:7:7", "TEXCOORD:2:3:15:11" };
            Require(report.OriginalInputs.All(i => i.ComponentType == 3
                && i.SystemValue == (i.Semantic.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                && report.OriginalInputs.Select(i => i.Semantic.ToUpperInvariant() + ":" + i.SemanticIndex + ":" + i.Register + ":" + i.SignatureMask + ":" + i.ConsumedMask).SequenceEqual(expected)
                && !report.UsesFragmentDiscard && !report.WritesFragmentDepth && report.StereoTextureSampleCount == 0,
                "Unqualified original Fresnel capture compiled input/control interface");
            var outputs = new List<string>(); int samples = 0, instructions = 0;
            var allowedOpcodes = new HashSet<int>(vertex ? new[] { 0, 16, 41, 50, 54, 56, 62, 68, 89, 95, 101, 103, 104 }
                : new[] { 0, 14, 16, 25, 47, 50, 52, 54, 56, 62, 68, 69, 88, 89, 90, 98, 101, 104 });
            for (int chunk = 0; chunk < BitConverter.ToUInt32(dxbc, 28); chunk++)
            {
                int start = checked((int)BitConverter.ToUInt32(dxbc, 32 + chunk * 4)); string tag = Encoding.ASCII.GetString(dxbc, start, 4); int data = start + 8;
                if (tag == "OSGN")
                {
                    int count = checked((int)BitConverter.ToUInt32(dxbc, data));
                    for (int i = 0; i < count; i++)
                    {
                        int p = data + 8 + i * 24, text = data + checked((int)BitConverter.ToUInt32(dxbc, p)); int end = text;
                        while (dxbc[end] != 0) end++;
                        Require((dxbc[p + 21] & dxbc[p + 20]) == 0 && BitConverter.ToUInt32(dxbc, p + 12) == 3,
                            "Original Fresnel capture output has unwritten/non-float components");
                        outputs.Add(Encoding.ASCII.GetString(dxbc, text, end - text).ToUpperInvariant() + ":" + BitConverter.ToUInt32(dxbc, p + 4)
                            + ":" + BitConverter.ToUInt32(dxbc, p + 8) + ":" + BitConverter.ToUInt32(dxbc, p + 16) + ":" + dxbc[p + 20]);
                    }
                }
                if (tag != "SHDR" && tag != "SHEX") continue;
                int words = checked((int)BitConverter.ToUInt32(dxbc, data + 4));
                for (int word = 2; word < words;)
                {
                    uint token = BitConverter.ToUInt32(dxbc, data + word * 4); int opcode = (int)(token & 0x7ff); int length = (int)((token >> 24) & 127);
                    RequireValid(length > 0 && word + length <= words, "Invalid original Fresnel capture instruction length");
                    Require(allowedOpcodes.Contains(opcode), "Unqualified original Fresnel capture arithmetic/control operation");
                    if (opcode >= 69 && opcode <= 74)
                    { Require(!vertex && opcode == 69, "Unqualified original Fresnel capture sample operation"); samples++; }
                    instructions++; word += length;
                }
            }
            Require(instructions == (vertex ? report.StereoInstancing ? 42 : 36 : report.StereoInstancing ? 30 : 28)
                && samples == (vertex ? 0 : 1) && outputs.SequenceEqual(vertex ? new[] {
                "SV_POSITION:0:1:0:15", "TEXCOORD:0:0:1:15", "TEXCOORD:1:0:2:7", "TEXCOORD:2:0:3:15" }
                : new[] { "SV_TARGET:0:0:0:15" }), "Unqualified original Fresnel capture output/link/sample interface");
        }
    }
}
