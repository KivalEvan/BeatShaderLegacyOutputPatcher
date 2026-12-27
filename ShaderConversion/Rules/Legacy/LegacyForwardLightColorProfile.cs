using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Unity 2018.1.6f1 UnityLightingCommon.cginc:6 declares fixed4 _LightColor0;
    // UnityStandardCore.cginc:42,51 consumes its selected-light RGB. Generated
    // $Globals packing is qualified separately from that unchanged native value.
    internal sealed class LegacyForwardLightColorProfile
    {
        internal const string Semantic = "_LightColor0";
        internal int LightColorByteOffset { get; }
        internal int ReadableMask => 7;
        internal string RequiredValue { get; }

        // Complete measured material offset/width sets, independently of author
        // names. Every entry must still resolve to its original authored property.
        // Key: mode/requirements/bytes/light/matrix/shadow-texel offsets; -1 is absent.
        private static readonly Dictionary<string, string[]> MaterialLayouts = new Dictionary<string, string[]>
        {
            ["FORWARDBASE/227/176/32/-1/-1"] = new[] { "64:3;80:4;96:1;100:1;104:2;112:2;128:4;144:1" },
            ["FORWARDBASE/227/144/32/-1/-1"] = new[] { "64:2;72:2;80:4;96:1;112:4", "64:4;80:2;96:4;112:4", "64:4;80:1;84:1;96:4;112:4;128:4" },
            ["FORWARDBASE/227/128/32/-1/-1"] = new[] { "64:1;68:1;72:2;80:4;96:1;100:1", "64:1;68:1;72:1;76:1;80:4;96:1;100:1;104:1;108:1", "64:2;80:4;96:4", "64:4;80:1;84:1;88:2;96:2;104:1;108:1", "64:4;80:1;96:4" },
            ["FORWARDBASE/227/96/32/-1/-1"] = new[] { "64:4" },
            ["FORWARDBASE/227/80/32/-1/-1"] = new[] { "" },
            ["FORWARDBASE/33/96/32/-1/-1"] = new[] { "64:4" },
            ["FORWARDBASE/1/128/32/-1/-1"] = new[] { "64:4;80:1;84:1;88:2;96:2;104:1;108:1" },
            ["FORWARDADD/227/224/96/32/-1"] = new[] { "" },
            ["FORWARDADD/227/304/176/112/96"] = new[] { "" },
            ["FORWARDADD/227/160/32/-1/-1"] = new[] { "" },
            ["FORWARDADD/227/192/32/64/-1"] = new[] { "", "176:4", "148:1;152:2;160:2;168:1;172:1" },
            ["FORWARDADD/227/128/32/-1/-1"] = new[] { "", "112:4", "64:1;68:1;72:2;100:1", "64:1;68:1;72:1;76:1;80:4;108:1", "84:1;88:2;96:2;104:1;108:1" },
            ["FORWARDADD/227/272/32/144/128"] = new[] { "", "256:4", "228:1;232:2;240:2;248:1;252:1" },
            ["FORWARDADD/227/128/32/64/-1"] = new[] { "" },
            ["FORWARDADD/227/64/32/-1/-1"] = new[] { "" },
            ["FORWARDADD/227/208/32/144/128"] = new[] { "" },
            ["FORWARDADD/227/176/32/64/-1"] = new[] { "" },
            ["FORWARDADD/227/112/32/-1/-1"] = new[] { "" },
            ["FORWARDADD/227/256/32/144/128"] = new[] { "" },
            ["FORWARDADD/227/192/96/32/-1"] = new[] { "128:1;132:1;136:2;164:1", "128:1;132:1;136:1;140:1;144:4;172:1" },
            ["FORWARDADD/227/272/176/112/96"] = new[] { "208:1;212:1;216:2;244:1", "208:1;212:1;216:1;220:1;224:4;252:1" },
            ["FORWARDADD/33/160/32/64/-1"] = new[] { "128:4" },
            ["FORWARDADD/33/96/32/-1/-1"] = new[] { "64:4" },
            ["FORWARDADD/1/192/32/64/-1"] = new[] { "148:1;152:2;160:2;168:1;172:1" },
            ["FORWARDADD/1/128/32/-1/-1"] = new[] { "84:1;88:2;96:2;104:1;108:1" }
        };

        private LegacyForwardLightColorProfile(int offset, int bytes, string sourceVersion)
        {
            LightColorByteOffset = offset;
            RequiredValue = "UNFULFILLED exact original Unity " + sourceVersion + " selected-light Float32 _LightColor0 vector4 at $Globals byte"
                + offset.ToString(CultureInfo.InvariantCulture) + " in its unchanged " + bytes.ToString(CultureInfo.InvariantCulture)
                + "-byte native group. Preserve all four original words, original color/intensity/encoding, selected-light assignment and native/material/renderer/global override precedence. The compiled lighting reads RGB; alpha remains preserved and unread. Keep every original group word, authored property/default/renderer override and source-eye correspondence. Do not bind a replacement buffer, reconstruct a host/URP light, multiply or convert the color, normalize, zero unread words or invent defaults. No native value producer or runtime admission is supplied.";
        }

        internal string Value(RuntimeBufferParameter field)
        {
            Require(field != null && field.Semantic == Semantic && field.ByteOffset == LightColorByteOffset
                && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                && field.ArrayCount == 0 && field.MatrixRows == 0, "Original forward light color descriptor differs from its qualified field");
            return RequiredValue;
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalForwardLightColor", Semantic, RequiredValue
                + " Preserve original ForwardBase/ForwardAdd selection, light/pass/draw order, blend/depth state, attachments and timing. This field contract qualifies no light matrix, shadow/probe/attenuation resource, object instancing, original renderer service or provider. Those independent obligations remain required and unfulfilled; reject runtime registration until each is fulfilled.", subshader, pass);

        internal void ValidateProgram(byte[] originalDxbc, int globalsSlot)
        {
            RequireValid(originalDxbc != null, "Missing original forward light-color program");
            var validation = D3D11ProgramValidator.Validate(originalDxbc);
            RequireProgram(validation.RejectionKind, string.Join("; ", validation.Diagnostics));
            Require(globalsSlot == 0, "Original forward light-color globals must retain their measured slot");
            // Core has validated the complete container and token lengths. Inspect
            // only the native declaration; Core's existing masks then forbid any
            // relative read in this static group, as well as color alpha/padding.
            int chunks = checked((int)ReadWord(originalDxbc, 28));
            bool declaration = false;
            for (int chunk = 0; chunk < chunks; chunk++)
            {
                int offset = checked((int)ReadWord(originalDxbc, 32 + chunk * 4));
                uint tag = ReadWord(originalDxbc, offset);
                if (tag != 0x52444853 && tag != 0x58454853) continue;
                int start = offset + 8, end = start + checked((int)ReadWord(originalDxbc, offset + 4));
                for (int cursor = start + 8; cursor < end;)
                {
                    uint token = ReadWord(originalDxbc, cursor);
                    int length = checked((int)(token >> 24 & 0x7f));
                    if ((token & 0x7ff) == 89 && ReadWord(originalDxbc, cursor + 8) == globalsSlot)
                    {
                        Require(!declaration && length == 4 && ReadWord(originalDxbc, cursor + 4) == 0x208e46
                            && (token & 0x800) == 0, "Original forward light-color group requires its exact static declaration");
                        declaration = true;
                    }
                    cursor += length * 4;
                }
            }
            Require(declaration, "Missing original forward light-color globals declaration");
        }

        private static uint ReadWord(byte[] bytes, int offset)
            => (uint)bytes[offset] | (uint)bytes[offset + 1] << 8 | (uint)bytes[offset + 2] << 16 | (uint)bytes[offset + 3] << 24;

        internal static LegacyForwardLightColorProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties, false);

        internal static LegacyForwardLightColorProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(record, stage, stereo, cubemap, version, pass, name, properties,
                LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage));

        private static LegacyForwardLightColorProfile CreateCore(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            string version, AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            bool globalSourceShape)
        {
            if (version != "2018.1.6f1" && !globalSourceShape || stage != 0 || Number(record, "m_GpuProgramType") != 17) return null;
            var globals = Items(record, "m_ConstantBuffers").Where(b => name(Number(b, "m_NameIndex")) == "$Globals").ToArray();
            if (!globals.Any(b => Items(b, "m_VectorParams").Any(p => name(Number(p, "m_NameIndex")) == Semantic))) return null;
            RequireValid(globals.Length == 1, "Duplicate original forward light-color globals group");
            Require(!cubemap && Number(record, "m_ShaderHardwareTier") == 3 && Number(pass, "m_ProgramMask") == 6
                && Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original forward light-color stage/pass/capability");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
            Require(modes.Length == 1 && (modes[0] == "FORWARDBASE" || modes[0] == "FORWARDADD"), "Unqualified original forward light-color pass mode");
            bool additive = modes[0] == "FORWARDADD";
            long requirements = Number(record, "m_ShaderRequirements");
            Require(requirements == 1 || requirements == 33 || requirements == 227, "Unqualified original forward light-color requirements");
            var keys = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            string light = ValidateSelectors(keys, stereo, additive, requirements);
            var buffer = globals[0]; int bytes = checked((int)Number(buffer, "m_Size"));
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(Items(buffer, "m_StructParams").Count == 0 && matrices.Count <= 1, "Unqualified original forward light-color structures/matrices");
            RequireValid(vectors.Concat(matrices).Select(p => name(Number(p, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == vectors.Count + matrices.Count,
                "Duplicate original forward light-color field");
            var color = vectors.Single(p => name(Number(p, "m_NameIndex")) == Semantic);
            ValidateNativeVector(color, Semantic, properties);
            int colorOffset = checked((int)Number(color, "m_Index"));
            int matrixOffset = matrices.Count == 0 ? -1 : checked((int)Number(matrices[0], "m_Index"));
            if (matrices.Count != 0)
                Require(name(Number(matrices[0], "m_NameIndex")) == "unity_WorldToLight" && Number(matrices[0], "m_Type") == 0
                    && Number(matrices[0], "m_ArraySize") == 0 && Number(matrices[0], "m_RowCount") == 4
                    && !properties.ContainsKey("unity_WorldToLight"), "Unqualified original forward light-color matrix ownership/layout");
            Require((matrixOffset != -1) == (additive && light != "DIRECTIONAL"), "Original forward light-color matrix/light selector mismatch");
            var texel = vectors.SingleOrDefault(p => name(Number(p, "m_NameIndex")) == "_ShadowMapTexture_TexelSize");
            int texelOffset = texel == null ? -1 : checked((int)Number(texel, "m_Index"));
            if (texel != null) ValidateNativeVector(texel, "_ShadowMapTexture_TexelSize", properties);
            Require((texel != null) == (keys.Contains("SHADOWS_DEPTH") && keys.Contains("SHADOWS_SOFT")),
                "Original forward light-color soft-spot packing mismatch");
            var material = vectors.Where(p => p != color && p != texel).OrderBy(p => Number(p, "m_Index")).ToArray();
            foreach (var parameter in material) ValidateMaterial(parameter, name, properties);
            var materialLayout = string.Join(";", material.Select(p => Number(p, "m_Index").ToString(CultureInfo.InvariantCulture)
                + ":" + Number(p, "m_Dim").ToString(CultureInfo.InvariantCulture)));
            var key = modes[0] + "/" + string.Join("/", new[] { requirements, bytes, colorOffset, matrixOffset, texelOffset }.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            Require(MaterialLayouts.TryGetValue(key, out var layouts) && layouts.Contains(materialLayout), "Unqualified original forward light-color complete packing/ownership");
            bool storedInstancing = Field(pass, "m_HasInstancingVariant").AsBool;
            Require(additive ? !storedInstancing : keys.Contains("LIGHTMAP_OFF")
                ? !storedInstancing && requirements == 227 && bytes == 144 && materialLayout == "64:4;80:1;84:1;96:4;112:4;128:4"
                : storedInstancing, "Unqualified original forward light-color stored instancing capability/legacy selector shape");
            return new LegacyForwardLightColorProfile(colorOffset, bytes, version);
        }

        private static void ValidateNativeVector(AssetTypeValueField field, string semantic, Dictionary<string, AssetTypeValueField> properties)
            => Require(Number(field, "m_Type") == 0 && Number(field, "m_Dim") == 4 && Number(field, "m_ArraySize") == 0
                && !properties.ContainsKey(semantic), "Original forward light-color native field differs from its Float32 ownership/layout: " + semantic);

        private static void ValidateMaterial(AssetTypeValueField field, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            string semantic = name(Number(field, "m_NameIndex")); long width = Number(field, "m_Dim");
            Require(Number(field, "m_Type") == 0 && Number(field, "m_ArraySize") == 0, "Unqualified original forward light-color material numeric layout");
            if (semantic.EndsWith("_ST", StringComparison.Ordinal) && !properties.ContainsKey(semantic))
                Require(width == 4 && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out var texture)
                    && Number(texture, "m_Type") == 4, "Original forward light-color transform lacks its authored texture");
            else
                Require(properties.TryGetValue(semantic, out var property) && (width == 1 ? Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3
                    : width == 4 && Number(property, "m_Type") == 0 || width >= 2 && width <= 4 && Number(property, "m_Type") == 1),
                    "Original forward light-color field lacks its authored material ownership: " + semantic);
        }

        private static string ValidateSelectors(string[] keys, bool stereo, bool additive, long requirements)
        {
            var lights = new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };
            var custom = new[] { "_CUSTOMCOLORS", "_CUSTOMCOLORS1_ON", "_CUSTOMCOLORS_ON" };
            var lightmap = new[] { "DIRLIGHTMAP_OFF", "DIRLIGHTMAP_COMBINED", "DIRLIGHTMAP_SEPARATE" };
            var allowed = lights.Concat(custom).Concat(lightmap).Concat(new[] { "LIGHTMAP_OFF", "DYNAMICLIGHTMAP_OFF", "LIGHTPROBE_SH",
                "SHADOWS_SCREEN", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT", "UNITY_SINGLE_PASS_STEREO" }).ToArray();
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && keys.All(allowed.Contains)
                && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo && keys.Count(custom.Contains) <= 1,
                "Unqualified original forward light-color selectors");
            var selected = keys.Where(lights.Contains).ToArray();
            Require(selected.Length == 1 && (additive || selected[0] == "DIRECTIONAL"), "Original forward light color requires one matching light selector");
            bool screen = keys.Contains("SHADOWS_SCREEN"), depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE"), soft = keys.Contains("SHADOWS_SOFT");
            Require((screen ? 1 : 0) + (depth ? 1 : 0) + (cube ? 1 : 0) <= 1
                && (!screen || selected[0] == "DIRECTIONAL" || selected[0] == "DIRECTIONAL_COOKIE")
                && (!depth || additive && selected[0] == "SPOT") && (!cube || additive && (selected[0] == "POINT" || selected[0] == "POINT_COOKIE"))
                && (!soft || depth || cube) && (!additive || !keys.Contains("LIGHTPROBE_SH")), "Unqualified original forward light-color shadow/probe selectors");
            int directionalMaps = keys.Count(lightmap.Contains);
            Require(directionalMaps == 0 ? !keys.Contains("LIGHTMAP_OFF") && !keys.Contains("DYNAMICLIGHTMAP_OFF")
                : !additive && directionalMaps == 1 && keys.Contains("LIGHTMAP_OFF") && keys.Contains("DYNAMICLIGHTMAP_OFF")
                    && requirements == 227 && !keys.Any(custom.Contains), "Unqualified original forward light-color legacy lightmap selectors");
            Require(requirements == 227 || directionalMaps == 0 && !screen && !soft
                && (requirements != 33 || !depth && !cube && !keys.Any(custom.Contains))
                && (requirements != 1 || keys.All(k => !custom.Contains(k) || k == "_CUSTOMCOLORS1_ON")),
                "Unqualified original forward light-color requirement/selector family");
            return selected[0];
        }
    }
}
