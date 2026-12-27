using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Exact 2019.3.2/.15 original non-fog Standard declarations and compiled families.
    // This preserves native inputs; it supplies no replacement lighting or shadow service.
    internal sealed class MonoToSpiStandardProfile
    {
        internal ProgramRetargetingPlan Plan;
        internal int? CameraSlot, FrameSlot;
        internal bool LinearFog;
        internal readonly List<BufferBindingEdit> Edits = new List<BufferBindingEdit>();
        internal readonly HashSet<string> Arrays = new HashSet<string>(StringComparer.Ordinal);
        internal readonly List<RuntimeBufferPlan> Buffers = new List<RuntimeBufferPlan>();
        internal readonly List<ShaderRuntimeRequirement> Requirements = new List<ShaderRuntimeRequirement>();
        internal const string StereoBuffer = "UnityStereoViewBuffer";

        internal static MonoToSpiStandardProfile Create(AssetTypeValueField record, bool vertex, bool shadow, string version,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, int subshader, int passIndex, bool linearFogOwner)
        {
            var result = new MonoToSpiStandardProfile();
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(record, field).Count == 0, "Unsupported original Standard loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == bindings.Count && groups.Select(g => Number(g, "m_NameIndex")).Distinct().Count() == groups.Count
                && bindings.Select(g => Number(g, "m_NameIndex")).Distinct().Count() == groups.Count,
                "Unqualified original Standard group/binding count");
            var slots = new List<ConstantBufferSlot>();
            var keys = Items(record, "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            bool localNormalMap = !record["m_LocalKeywordIndices"].IsDummy && Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).Contains("_NORMALMAP");
            bool fog = keys.Contains("FOG_LINEAR");
            Require(!fog || linearFogOwner && version == "2019.3.2f1" && !shadow, "Unqualified original Standard linear fog family");
            result.LinearFog = fog;
            bool screen = keys.Contains("SHADOWS_SCREEN"), probe = Items(record, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "unity_ProbeVolumeSH");
            // The complete owner has already proved every actual selector/envelope.
            // Reuse the unchanged lighting proof without teaching it a new fog family.
            var lightingRecord = record;
            if (fog)
            {
                lightingRecord = record.Clone(); var array = Array(Field(lightingRecord, "m_GlobalKeywordIndices"));
                ReplaceArray(array, array.Children.Where(k => name(Number(k)) != "FOG_LINEAR").ToList());
            }
            var standard = shadow ? null : LegacyStandardLightingProfile.CreateIfPresent(lightingRecord, vertex ? 1 : 0, false, false, version, pass, name, properties);
            Require(shadow || standard != null, "Missing qualified original Standard lighting family");
            if (standard != null)
            {
                result.Requirements.Add(standard.Requirement(subshader, passIndex));
                result.Requirements.Add(new ShaderRuntimeRequirement("LegacyStandardNativeGlobals", "$Globals",
                    "UNFULFILLED exact original Standard native/material resolution. Preserve this complete mixed group, every native/material word, default and renderer override; do not replace the buffer, rebuild native values or infer defaults.",
                    subshader, passIndex, nativeBuffer: standard.Globals));
            }
            var expected = new List<string>();
            bool fade = !shadow && !vertex && standard.Shadows != null && probe;
            bool fogGroup = fog && (vertex ? subshader == 1 && !screen : subshader == 0 || screen || Mode(pass) == "FORWARDBASE");
            if (vertex)
            {
                if (!shadow) { expected.Add("$Globals"); expected.Add("UnityPerCamera"); }
                if (shadow || standard.Lighting != null) expected.Add("UnityLighting");
                if (shadow) expected.Add("UnityShadows");
                expected.Add("UnityPerDraw"); expected.Add("UnityPerFrame");
                if (fogGroup) expected.Add("UnityFog");
            }
            else if (!shadow)
            {
                expected.Add("$Globals");
                if (fade || fog && subshader == 0) expected.Add("UnityPerCamera");
                if (standard.Lighting != null) expected.Add("UnityLighting");
                if (standard.Shadows != null) expected.Add("UnityShadows");
                if (fade) expected.Add("UnityPerFrame");
                if (fogGroup) expected.Add("UnityFog");
                bool reflection = Mode(pass) == "FORWARDBASE";
                if (reflection) expected.Add("UnityReflectionProbes");
                if (probe) expected.Add("UnityProbeVolume");
            }
            Require(groups.Select(g => name(Number(g, "m_NameIndex"))).SequenceEqual(expected), "Unqualified original Standard buffer family/order");
            for (int slot = 0; slot < groups.Count; slot++)
            {
                var group = groups[slot]; string semantic = name(Number(group, "m_NameIndex"));
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == slot && Items(group, "m_StructParams").Count == 0,
                    "Unqualified original Standard slot/structure");
                int size = checked((int)Number(group, "m_Size")); IReadOnlyList<int> masks;
                if (shadow)
                {
                    RuntimeBufferParameter[] fields;
                    switch (semantic)
                    {
                        case "UnityLighting": size = 768; fields = new[] { Vector("_WorldSpaceLightPos0", 0) }; break;
                        case "UnityShadows": size = 416; fields = new[] { Vector("unity_LightShadowBias", 80) }; break;
                        case "UnityPerDraw": size = 176; fields = new[] { Matrix("unity_ObjectToWorld", 0), Matrix("unity_WorldToObject", 64) }; break;
                        case "UnityPerFrame": size = 368; fields = new[] { Matrix("unity_MatrixVP", 272) }; break;
                        default: throw new UnsupportedShaderException("Unqualified original Standard shadow group");
                    }
                    var allowed = Validate(group, size, fields, name);
                    if (semantic == "UnityShadows") allowed[5] = keys.Contains("SHADOWS_CUBE") ? 6 : 7;
                    if (semantic == "UnityPerDraw") { for (int r = 4; r < 7; r++) allowed[r] = 7; allowed[7] = 0; }
                    masks = allowed;
                    var alias = new RuntimeBufferPlan(semantic, ShadowAlias(version, semantic), size, fields, RuntimeBufferLifetime.Draw);
                    result.Buffers.Add(alias); result.Edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = alias.BindingName, TargetSize = size });
                    foreach (var field in fields) Require(!properties.ContainsKey(field.Semantic), "Native Standard shadow field cannot shadow a property");
                }
                else switch (semantic)
                {
                    case "$Globals": masks = standard.GlobalsMasks; break;
                    case "UnityLighting":
                    case "UnityShadows":
                        var alias = semantic == "UnityLighting" ? standard.Lighting : standard.Shadows;
                        masks = semantic == "UnityLighting" ? standard.LightingMasks : standard.ShadowMasks;
                        Require(alias != null, "Missing qualified Standard native alias");
                        result.Buffers.Add(alias); result.Edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = alias.BindingName, TargetSize = size });
                        break;
                    case "UnityPerDraw":
                        var drawFields = new List<RuntimeBufferParameter> { Matrix("unity_ObjectToWorld", 0), Matrix("unity_WorldToObject", 64) };
                        if (localNormalMap) drawFields.Add(Vector("unity_WorldTransformParams", 144));
                        var draw = Validate(group, 176, drawFields.ToArray(), name);
                        for (int r = 4; r < 7; r++) draw[r] = 7; draw[7] = 0;
                        if (localNormalMap) draw[9] = 8;
                        masks = draw; break;
                    case "UnityPerCamera":
                        bool xyz = vertex || fade;
                        int projectionMask = vertex ? screen ? 1 : fog && subshader == 1 ? 6 : 0 : fog ? 6 : 0;
                        var camera = new List<RuntimeBufferParameter>();
                        if (xyz) camera.Add(Vector("_WorldSpaceCameraPos", 64, 3));
                        if (projectionMask != 0) camera.Add(Vector("_ProjectionParams", 80));
                        var cm = Validate(group, 144, camera.ToArray(), name); cm[5] = projectionMask;
                        masks = cm; if (xyz) result.CameraSlot = slot; break;
                    case "UnityPerFrame":
                        var fm = Validate(group, 368, new[] { Matrix(vertex ? "unity_MatrixVP" : "unity_MatrixV", vertex ? 272 : 144) }, name);
                        if (!vertex) { for (int r = 9; r < 12; r++) fm[r] = 4; fm[12] = 0; }
                        masks = fm; result.FrameSlot = slot;
                        var edit = new BufferBindingEdit { SourceName = semantic, TargetName = StereoBuffer, TargetSize = 1056 };
                        string matrix = vertex ? "unity_MatrixVP" : "unity_MatrixV";
                        edit.ParameterNames.Add(matrix, vertex ? "unity_StereoMatrixVP" : "unity_StereoMatrixV");
                        edit.ParameterOffsets.Add(matrix, vertex ? 512 : 256); edit.ParameterArraySizes.Add(matrix, 2); result.Edits.Add(edit); break;
                    case "UnityFog":
                        var fogFields = new List<RuntimeBufferParameter>();
                        if (!vertex && Mode(pass) == "FORWARDBASE") fogFields.Add(Vector("unity_FogColor", 0));
                        if (vertex || subshader == 0 || screen) fogFields.Add(Vector("unity_FogParams", 16));
                        var fogMasks = Validate(group, 32, fogFields.ToArray(), name);
                        if (fogMasks[0] != 0) fogMasks[0] = 7;
                        if (fogMasks[1] != 0) fogMasks[1] = 12;
                        masks = fogMasks;
                        foreach (var field in fogFields) Require(!properties.ContainsKey(field.Semantic), "Native Standard fog field cannot shadow a property");
                        var fogAlias = new RuntimeBufferPlan(semantic, "AssetPipelineOriginalStandardFog_2019_3_2f1", 32, fogFields, RuntimeBufferLifetime.Draw);
                        result.Buffers.Add(fogAlias); result.Edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = fogAlias.BindingName, TargetSize = 32 });
                        result.Requirements.Add(new ShaderRuntimeRequirement("OriginalStandardFogDraw", fogAlias.BindingName,
                            "UNFULFILLED exact original 2019.3.2f1 UnityFog/32 draw producer and GPU delivery. Preserve the complete original group, every Float32 word, unread lane/padding, material/default/renderer precedence and draw lifetime. Retain declared FogColor at0 and FogParams at16, the original linear z/w factors, source projection near/far y/z and reversed-Z/clip-depth convention. Preserve original full-target per-pixel clip-z fog, lower-target per-vertex factor continuation and colored ForwardBase/black ForwardAdd arithmetic and selectors. No host fog settings, density/range derivation, default values, replacement group, scheduler or runtime admission is supplied.",
                            subshader, passIndex)); break;
                    case "UnityReflectionProbes":
                        var reflection = LegacyNativePerDrawProfiles.Create(group, name);
                        bool lower = Items(record, "m_TextureParams").Any(t => name(Number(t, "m_NameIndex")) == "unity_NHxRoughness");
                        Require(Items(group, "m_VectorParams").Count == (lower ? 1 : 8) && Items(group, "m_MatrixParams").Count == 0,
                            "Unqualified original Standard reflection fields");
                        masks = reflection.SourceReadableMasks;
                        result.Requirements.Add(new ShaderRuntimeRequirement("NativeReflectionProbeBuffer", semantic,
                            "UNFULFILLED exact original native reflection assignment, complete group, renderer/material overrides and GPU delivery; preserve selected cubes, HDR, blend, box projection and all original words without a replacement group.",
                            subshader, passIndex, nativeBuffer: LegacyNativePerDrawProfiles.PreserveReflection(reflection))); break;
                    case "UnityProbeVolume":
                        Require(Items(group, "m_VectorParams").Count == 3 && Items(group, "m_MatrixParams").Count == 1, "Unqualified original Standard LPPV fields");
                        var volume = LegacyProbeVolumeProfiles.Create(group, name); masks = volume.SourceReadableMasks;
                        result.Requirements.Add(new ShaderRuntimeRequirement("NativeProbeVolumeBuffer", semantic,
                            "UNFULFILLED original native LPPV/occlusion-volume assignment, transform, bounds, enable state, quarter-atlas packing, complete words and GPU delivery. APV or a reconstructed CPU probe is not equivalent; do not replace the group.",
                            subshader, passIndex, nativeBuffer: volume.NativeBuffer)); break;
                    default: throw new UnsupportedShaderException("Unqualified original Standard viewer group");
                }
                slots.Add(new ConstantBufferSlot(slot, size / 16, masks));
            }
            Require(shadow || result.CameraSlot.HasValue == result.FrameSlot.HasValue && (!vertex || result.CameraSlot.HasValue), "Incomplete Standard viewer camera/frame fields");
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            int[] sources = vertex ? shadow ? new[] { 0, 1 } : localNormalMap ? new[] { 0, 1, 4, 5, 2 } : new[] { 0, 1, 4, 5 } : new int[0];
            int[] targets = vertex ? shadow ? new[] { 0, 1 } : localNormalMap ? new[] { 0, 1, 5, 6, 2 } : new[] { 0, 1, 5, 6 } : new int[0];
            Require(Number(channels, "m_SourceMap") == (vertex ? shadow ? 19 : localNormalMap ? 55 : 51 : 0) && pairs.Count == sources.Length
                && pairs.Select((p, i) => Number(p, "source") == sources[i] && Number(p, "target") == targets[i]).All(b => b), "Unqualified original Standard mesh channels");
            var textures = new List<TextureSlot>(); var samplers = new HashSet<int>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                string semantic = name(Number(texture, "m_NameIndex")); int dimension = checked((int)Number(texture, "m_Dim"));
                bool array = !shadow && screen && semantic == "_ShadowMapTexture";
                textures.Add(new TextureSlot(checked((int)Number(texture, "m_Index")), dimension == 2 ? 3 : dimension == 3 ? 5 : dimension == 4 ? 6 : 0, array));
                int sampler = checked((int)Number(texture, "m_SamplerIndex")); if (sampler >= 0) samplers.Add(sampler);
                if (array) result.Arrays.Add(semantic);
                var native = standard?.Resources.Texture(semantic) ?? LegacyNativePerDrawProfiles.Texture(semantic, dimension) ?? LegacyProbeVolumeProfiles.Texture(semantic, dimension);
                if (array) native = new RuntimeNativeTexturePlan(semantic, dimension,
                    "UNFULFILLED exact original per-eye screen attenuation Texture2DArray. Preserve original Float32 attenuation content, corresponding eye slice, projection/viewport/orientation, sampler, mip/encoding and draw lifetime; it is attenuation rather than depth. No URP shadow substitute, default or native resource producer is supplied.");
                if (native != null)
                    result.Requirements.Add(new ShaderRuntimeRequirement(standard?.Resources.Texture(semantic) != null ? standard.Resources.Kind(semantic) : "NativeStandardTexture", semantic,
                        native.RequiredValue,
                        subshader, passIndex, nativeTexture: native));
            }
            Require(!shadow || textures.Count == 0, "Unqualified original Standard shadow resources");
            result.Plan = new ProgramRetargetingPlan(vertex ? 1 : 0, slots, textures, samplers, new BufferScalarLocation[0], null,
                new StereoRowMapping[0], forwardEye: !shadow, stereoInstancing: !shadow);
            return result;
        }

        internal static string Mode(AssetTypeValueField pass) => Text(Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
            .Single(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)), "second").ToUpperInvariant();
        internal static string ShadowAlias(string version, string group) => "AssetPipelineOriginalStandardShadow_" + version.Replace('.', '_') + "_" + group;
        private static RuntimeBufferParameter Vector(string semantic, int offset, int width = 4) => new RuntimeBufferParameter(semantic, offset, width);
        private static RuntimeBufferParameter Matrix(string semantic, int offset) => new RuntimeBufferParameter(semantic, offset, 4, 4);

        private static int[] Validate(AssetTypeValueField group, int size, RuntimeBufferParameter[] fields, Func<long, string> name)
        {
            Require(Number(group, "m_Size") == size && Items(group, "m_StructParams").Count == 0, "Unqualified Standard native size/structure");
            var vectors = Items(group, "m_VectorParams"); var matrices = Items(group, "m_MatrixParams");
            Require(vectors.Count + matrices.Count == fields.Length, "Unqualified Standard native field count"); var masks = new int[size / 16];
            foreach (var expected in fields)
            {
                var found = (expected.MatrixRows == 0 ? vectors : matrices).Where(p => name(Number(p, "m_NameIndex")) == expected.Semantic).ToArray();
                Require(found.Length == 1 && Number(found[0], "m_Index") == expected.ByteOffset && Number(found[0], "m_Type") == 0
                    && Number(found[0], "m_ArraySize") == 0 && Number(found[0], expected.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (expected.MatrixRows == 0 ? expected.ComponentCount : 4),
                    "Unqualified Standard native Float32 field: " + expected.Semantic);
                for (int row = 0; row < Math.Max(1, expected.MatrixRows); row++) masks[expected.ByteOffset / 16 + row] = (1 << expected.ComponentCount) - 1;
            }
            return masks;
        }

        // UnityBindings performs the preceding span edits. Add the camera declaration
        // inside that existing frame group, leaving all unrelated binding bytes intact.
        internal static byte[] AddCameraBinding(byte[] original)
        {
            int cursor = 0, countAt = -1, insertion = -1;
            int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated Standard frame binding"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            string String()
            {
                int length = Integer(); RequireValid(length >= 0 && length <= original.Length - cursor, "Invalid Standard frame binding name");
                string value = Encoding.UTF8.GetString(original, cursor, length); cursor = checked((cursor + length + 3) & ~3); return value;
            }
            Integer(); int channels = Integer(); cursor += channels * 8; int groups = Integer();
            for (int g = 0; g < groups; g++)
            {
                string semantic = String(); Integer(); int offset = cursor, count = Integer();
                for (int i = 0; i < count; i++) { String(); for (int f = 0; f < 6; f++) Integer(); }
                if (semantic == StereoBuffer) { RequireValid(countAt == -1, "Duplicate Standard stereo frame group"); countAt = offset; insertion = cursor; }
                Require(Integer() == 0, "Standard frame binding cannot contain structures");
            }
            RequireValid(countAt >= 0 && insertion >= 0, "Missing Standard stereo frame binding");
            byte[] field;
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream))
            {
                byte[] name = Encoding.UTF8.GetBytes("unity_StereoWorldSpaceCameraPos"); writer.Write(name.Length); writer.Write(name);
                while (stream.Position % 4 != 0) writer.Write((byte)0);
                foreach (int value in new[] { 0, 1, 3, 0, 2, 1024 }) writer.Write(value); field = stream.ToArray();
            }
            var result = new byte[original.Length + field.Length]; Buffer.BlockCopy(original, 0, result, 0, insertion);
            Buffer.BlockCopy(field, 0, result, insertion, field.Length); Buffer.BlockCopy(original, insertion, result, insertion + field.Length, original.Length - insertion);
            Buffer.BlockCopy(BitConverter.GetBytes(BitConverter.ToInt32(original, countAt) + 1), 0, result, countAt, 4); return result;
        }
    }
}
