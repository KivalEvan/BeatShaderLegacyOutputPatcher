using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // These two original 2018.1.6 shadow cohorts retain their compiled custom
    // coverage and screen coordinates. No native shadow or camera producer is supplied.
    internal sealed class LegacyAdditionalShadowCasterProfile
    {
        private enum Family { ScreenPosition, Fresnel }

        private readonly Dictionary<string, int[]> masks = new Dictionary<string, int[]>(StringComparer.Ordinal);
        internal readonly Dictionary<string, RuntimeBufferPlan> Aliases = new Dictionary<string, RuntimeBufferPlan>(StringComparer.Ordinal);
        private readonly Family family;
        private readonly int stage;
        private readonly bool stereo, cube;
        private readonly string aliasPrefix;
        internal bool StereoView { get; private set; }
        internal bool StereoViewProjection { get; private set; }
        internal bool StereoScaleOffset { get; private set; }
        internal bool StereoCameraPosition { get; private set; }

        private LegacyAdditionalShadowCasterProfile(Family family, int stage, bool stereo, bool cube)
        {
            this.family = family; this.stage = stage; this.stereo = stereo; this.cube = cube;
            aliasPrefix = "_ShaderConversion_LegacyAdditionalShadowCaster2018_1_"
                + (cube ? "CubeDepth" : "Depth") + family + (stereo ? "Spi" : "Mono");
            StereoView = StereoViewProjection = StereoScaleOffset = family == Family.ScreenPosition && stage == 1;
            StereoCameraPosition = family == Family.Fresnel;
        }

        internal IReadOnlyList<int> ReadableMasks(string buffer) => masks[buffer];

        internal static LegacyAdditionalShadowCasterProfile CreateIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            if (version != "2018.1.6f1") return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (!modes.Any(m => m.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))) return null;
            var groups = Items(record, "m_ConstantBuffers");
            bool HasField(string semantic) => groups.Any(b => Items(b, "m_VectorParams").Concat(Items(b, "m_MatrixParams"))
                .Any(f => name(Number(f, "m_NameIndex")) == semantic));
            Family family;
            if (stage == 1 && HasField(stereo ? "unity_StereoMatrixV" : "unity_MatrixV") && HasField("unity_LightShadowBias")
                || stage == 0 && HasField("_MainImageMask_ST") && HasField("_SecondaryImageMask_ST"))
                family = Family.ScreenPosition;
            else if (stage == 0 && HasField("_Power") && HasField("_Whiteout")) family = Family.Fresnel;
            else return null;
            Require(modes.Length == 1 && !cubemap && (stage == 0 || stage == 1), "Unqualified additional ShadowCaster pass or stage");
            RequireCohort(pass, family, name, properties);
            var selector = ReadSelector(record, stage, name);
            Require(((selector & 1) != 0) == stereo, "Unqualified additional ShadowCaster stereo mode");
            return CreateRecord(record, family, stage, stereo, (selector & 2) != 0, name, properties);
        }

        private static void RequireCohort(AssetTypeValueField pass, Family family, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool
                && new[] { "progGeometry", "progHull", "progDomain" }
                    .All(s => Items(Field(pass, s), "m_SubPrograms").Count == 0)
                && pass["progRayTracing"].IsDummy,
                "Unqualified additional ShadowCaster pass cohort");
            foreach (var stageName in new[] { "progVertex", "progFragment" })
            {
                int stage = stageName == "progVertex" ? 1 : 0;
                var records = Items(Field(pass, stageName), "m_SubPrograms");
                Require(records.Count == 4, "Incomplete additional ShadowCaster Depth/Cube MONO/SPS cohort");
                var selectors = new HashSet<int>();
                foreach (var record in records)
                {
                    int selector = ReadSelector(record, stage, name);
                    Require(selectors.Add(selector), "Duplicate additional ShadowCaster selector");
                    bool stereo = (selector & 1) != 0;
                    if (family == Family.Fresnel && stage == 1)
                    {
                        var groups = Items(record, "m_ConstantBuffers");
                        Require(groups.Any(b => name(Number(b, "m_NameIndex")) == "UnityLighting")
                            && groups.Any(b => Items(b, "m_MatrixParams").Any(f => name(Number(f, "m_NameIndex")) == "unity_WorldToObject"))
                            && LegacyShadowCasterProfile.CreateIfPresent(record, stage, stereo, false, "2018.1.6f1", pass, name, properties) != null,
                            "Additional Fresnel shadow requires the qualified original normal-offset vertex cohort");
                    }
                    else CreateRecord(record, family, stage, stereo, (selector & 2) != 0, name, properties);
                }
                Require(selectors.SetEquals(new[] { 0, 1, 2, 3 }), "Incomplete additional ShadowCaster selectors");
            }
        }

        private static int ReadSelector(AssetTypeValueField record, int stage, Func<long, string> name)
        {
            var keywords = Items(record, "m_KeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                && Number(record, "m_ShaderHardwareTier") == 3 && Number(record, "m_ShaderRequirements") == 227
                && keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                && keywords.All(k => k == "SHADOWS_DEPTH" || k == "SHADOWS_CUBE" || k == "UNITY_SINGLE_PASS_STEREO")
                && keywords.Contains("SHADOWS_DEPTH") != keywords.Contains("SHADOWS_CUBE")
                && Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }.All(k => Items(record, k).Count == 0),
                "Unqualified additional ShadowCaster stage, target, selector or loose binding");
            return (keywords.Contains("UNITY_SINGLE_PASS_STEREO") ? 1 : 0) | (keywords.Contains("SHADOWS_CUBE") ? 2 : 0);
        }

        private static LegacyAdditionalShadowCasterProfile CreateRecord(AssetTypeValueField record, Family family,
            int stage, bool stereo, bool cube, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var result = new LegacyAdditionalShadowCasterProfile(family, stage, stereo, cube);
            var groups = Items(record, "m_ConstantBuffers");
            string[] expected = stage == 1
                ? stereo ? new[] { "UnityPerCamera", "UnityShadows", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                    : new[] { "UnityPerCamera", "UnityShadows", "UnityPerDraw", "UnityPerFrame" }
                : family == Family.ScreenPosition ? new[] { "$Globals", "UnityPerCamera" }
                    : stereo ? new[] { "$Globals", "UnityStereoGlobals", "UnityStereoEyeIndex" } : new[] { "$Globals", "UnityPerCamera" };
            Require(groups.Select(b => name(Number(b, "m_NameIndex"))).SequenceEqual(expected),
                "Unqualified additional ShadowCaster buffer family or order");
            var bindings = Items(record, "m_ConstantBufferBindings");
            Require(bindings.Count == groups.Count, "Unqualified additional ShadowCaster binding count");
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index]; string source = expected[index];
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                Require(matches.Length == 1 && Number(matches[0], "m_Index") == index, "Unqualified additional ShadowCaster slot");
                int size; string suffix = null; RuntimeBufferParameter[] fields;
                switch (source)
                {
                    case "$Globals":
                        size = family == Family.ScreenPosition ? 192 : 96;
                        fields = family == Family.ScreenPosition ? new[] {
                            new RuntimeBufferParameter("_Glow", 64, 1), new RuntimeBufferParameter("_Distorttex1_ST", 80, 4),
                            new RuntimeBufferParameter("_Movementx", 96, 1), new RuntimeBufferParameter("_Moventy", 100, 1),
                            new RuntimeBufferParameter("_Distorttex2_ST", 112, 4), new RuntimeBufferParameter("_Movementy2", 128, 1),
                            new RuntimeBufferParameter("_Movementx2", 132, 1), new RuntimeBufferParameter("_MainImageMask_ST", 144, 4),
                            new RuntimeBufferParameter("_SecondaryImageMask_ST", 160, 4), new RuntimeBufferParameter("_Opaciyclip", 176, 1),
                            new RuntimeBufferParameter("_Opacityclipvalue", 180, 1) }
                            : new[] { new RuntimeBufferParameter("_Power", 32, 1), new RuntimeBufferParameter("_Color", 48, 4),
                                new RuntimeBufferParameter("_Whiteout", 64, 4), new RuntimeBufferParameter("_Glow", 80, 1) };
                        break;
                    case "UnityPerCamera":
                        size = stereo ? 128 : 144;
                        fields = stage == 1 ? new[] { new RuntimeBufferParameter("_ProjectionParams", stereo ? 64 : 80, 4) }
                            : family == Family.ScreenPosition ? new[] { new RuntimeBufferParameter("_Time", 0, 4) }
                                : new[] { new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3) };
                        suffix = stage == 1 ? "_Projection_" + size : family == Family.ScreenPosition ? "_Time_" + size : "_Camera_144";
                        break;
                    case "UnityShadows":
                        size = 416; fields = new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }; suffix = "_Bias_416"; break;
                    case "UnityPerDraw":
                        size = 160; fields = new[] { new RuntimeBufferParameter("unity_ObjectToWorld", 0, 4, matrixRows: 4) }; break;
                    case "UnityPerFrame":
                        size = 368; fields = new[] { new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4),
                            new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }; suffix = "_ViewVP_368"; break;
                    case "UnityStereoGlobals":
                        size = 1088; fields = stage == 1 ? new[] {
                            new RuntimeBufferParameter("unity_StereoScaleOffset", 1056, 4, arrayCount: 2),
                            new RuntimeBufferParameter("unity_StereoMatrixV", 128, 4, matrixRows: 4, arrayCount: 2),
                            new RuntimeBufferParameter("unity_StereoMatrixVP", 384, 4, matrixRows: 4, arrayCount: 2) }
                            : new[] { new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, arrayCount: 2) };
                        suffix = stage == 1 ? "_ViewVPScale_1056" : "_Camera_1056"; break;
                    default:
                        size = 16; fields = new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }; break;
                }
                result.AddBuffer(group, source, size, fields, suffix, name, properties);
            }
            var textures = Items(record, "m_TextureParams");
            var textureNames = family == Family.ScreenPosition && stage == 0
                ? new[] { "_Distorttex1", "_Distorttex2", "_MainImageMask", "_SecondaryImageMask" } : new string[0];
            Require(textures.Count == textureNames.Length, "Unqualified additional ShadowCaster resource count");
            for (int index = 0; index < textures.Count; index++)
            {
                var texture = textures[index];
                Require(name(Number(texture, "m_NameIndex")) == textureNames[index] && Number(texture, "m_Dim") == 2
                    && Number(texture, "m_Index") == index && Number(texture, "m_SamplerIndex") == index
                    && !Field(texture, "m_MultiSampled").AsBool && properties.TryGetValue(textureNames[index], out var property)
                    && Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2,
                    "Unqualified additional ShadowCaster authored texture or sampler");
            }
            return result;
        }

        private void AddBuffer(AssetTypeValueField buffer, string source, int size, RuntimeBufferParameter[] fields,
            string suffix, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            Require(Number(buffer, "m_Size") == size && Items(buffer, "m_StructParams").Count == 0
                && vectors.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(fields.Where(f => f.MatrixRows == 0).Select(f => f.Semantic))
                && matrices.Select(f => name(Number(f, "m_NameIndex"))).SequenceEqual(fields.Where(f => f.MatrixRows != 0).Select(f => f.Semantic)),
                "Unqualified additional ShadowCaster buffer size or fields: " + source);
            var readable = new int[size / 16];
            foreach (var field in fields)
            {
                var actual = (field.MatrixRows == 0 ? vectors : matrices).Single(f => name(Number(f, "m_NameIndex")) == field.Semantic);
                Require(Number(actual, "m_Index") == field.ByteOffset && Number(actual, "m_Type") == (int)field.NumericType
                    && Number(actual, "m_ArraySize") == field.ArrayCount
                    && Number(actual, field.MatrixRows == 0 ? "m_Dim" : "m_RowCount") == (field.MatrixRows == 0 ? field.ComponentCount : field.MatrixRows),
                    "Unqualified additional ShadowCaster field layout: " + field.Semantic);
                if (source == "$Globals")
                {
                    string propertyName = field.Semantic.EndsWith("_ST", StringComparison.Ordinal) ? field.Semantic.Substring(0, field.Semantic.Length - 3) : field.Semantic;
                    int propertyType = field.Semantic.EndsWith("_ST", StringComparison.Ordinal) ? 4 : field.Semantic == "_Color" ? 0
                        : field.Semantic == "_Whiteout" ? 1 : field.Semantic == "_Glow" ? 3 : 2;
                    Require(properties.TryGetValue(propertyName, out var property) && Number(property, "m_Type") == propertyType,
                        "Additional ShadowCaster input must retain its authored property type: " + propertyName);
                }
                else Require(!properties.ContainsKey(field.Semantic), "Additional ShadowCaster native input cannot shadow an authored property: " + field.Semantic);
                int mask = field.Semantic == "_Time" ? 2 : field.Semantic == "_ProjectionParams" ? 1
                    : field.Semantic == "unity_MatrixV" || field.Semantic == "unity_StereoMatrixV" ? 4
                        : source == "$Globals" && family == Family.Fresnel ? 1 : (1 << field.ComponentCount) - 1;
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                    readable[field.ByteOffset / 16 + row] |= mask << (field.ByteOffset % 16 / 4);
            }
            if (source == "UnityShadows") readable[5] = cube ? 2 : 3;
            masks.Add(source, readable);
            if (suffix == null) return;
            var aliasFields = source == "UnityStereoGlobals" ? fields.Select(f => f.Semantic == "unity_StereoMatrixV"
                ? new RuntimeBufferParameter(f.Semantic, 256, 4, matrixRows: 4, arrayCount: 2)
                : f.Semantic == "unity_StereoMatrixVP" ? new RuntimeBufferParameter(f.Semantic, 512, 4, matrixRows: 4, arrayCount: 2)
                    : f.Semantic == "unity_StereoScaleOffset" ? new RuntimeBufferParameter(f.Semantic, 0, 4, arrayCount: 2) : f).ToArray() : fields;
            Aliases.Add(source, new RuntimeBufferPlan(source, aliasPrefix + suffix, source == "UnityStereoGlobals" ? 1056 : size,
                System.Array.AsReadOnly(aliasFields), RuntimeBufferLifetime.Draw));
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
        {
            string detail = "UNFULFILLED original Unity 2018.1.6f1 additional D3D11 ShadowCaster draw. Preserve the exact original renderer/light/face/slice/pass selection, Float32 words, property precedence, object matrices, resources, original attachments and formats, depth comparison/clear, viewport/scissor, culling, clipping and pass schedule. No URP shadow service or native producer is supplied. ";
            if (family == Family.ScreenPosition)
            {
                detail += stage == 1
                    ? "Retain the compiled legacy-position path: original object-to-world and shadow-view VP, linear bias and screen interpolators. It reads no normal, world-to-object, light position or normal-offset bias.z; do not introduce a normal-offset or radial-distance path. Preserve bias.x/y for Depth or bias.y alone for Cube, with the retained clamp and near-plane blend. Copy the complete original UnityPerCamera group to its draw alias, including unread words/padding; only _ProjectionParams.x is readable. Copy the complete original MONO UnityPerFrame group where reported; only z components of the four stored unity_MatrixV rows and all declared VP words are readable. These are original current shadow-draw values, not host viewer-camera matrices/projection. "
                    : "Preserve all 192 original material-group bytes, defaults and overrides, including the exact _Opaciyclip spelling and movement/ST/glow/clip controls. Retain all four original authored Texture2D identities, contents, views, ordinary samplers and order, the compiled screen-coordinate divide, original red-channel samples/products, movement, comparisons/discard and zero Float32 color with no SV_Depth. Copy the complete original UnityPerCamera group to its draw alias, including unread words/padding; only _Time.y is readable. Do not reconstruct alpha, invent a cutoff, substitute textures or supply a host clock. This fragment declares no camera-position or VP input. Retain its original interpolators and the paired vertex's source-eye/destination correspondence. ";
            }
            else detail += "Preserve the original 96-byte authored material group: _Power Float32, _Color color, _Whiteout vector and _Glow range, retaining defaults and overrides. The compiled fragment reads only their x components; do not substitute color alpha or a conventional Fresnel/cutout function. Retain the original camera-direction normalization, dot, log2/exp2, 0.1 addition, comparisons/discard and zero Float32 color with no SV_Depth. Preserve exact original source shadow-draw camera-position xyz, with no recomputation or host-camera substitution. This fragment declares no texture, dither or VP matrix; do not invent any. The paired original normal-offset vertex remains independently qualified by its existing contract. ";
            if (stereo && stage == 1)
                detail += "Retain the COMPLETE original 1088-byte UnityStereoGlobals group, including unrelated fields and padding. Assemble the independent 1056-byte draw alias by direct four-byte copies without transposition, numerical conversion, inversion or recomputation: source V at 128/192 to alias at 256/320; source VP at 384/448 to alias at 512/576; source scaleOffset at 1056/1072 to alias at 0/16. Preserve original screen packing and pixel phase; never replace scale/offset with identity. Zero only unlisted destination alias padding, never source words. Do not bind this private alias as a host stereo buffer or overwrite the original global group. ";
            if (stereo && StereoCameraPosition)
                detail += "Retain the COMPLETE original 1088-byte UnityStereoGlobals group, including unrelated values and padding. Independently copy original camera xyz from source 1024/1040 to alias 1024/1040 at 16-byte stride without inventing w or a VP field; zero only unlisted private destination padding. Do not overwrite the original group or bind a host stereo buffer as its substitute. ";
            if (stereo)
            {
                detail += stage == 1
                    ? "The existing SPI vertex rewrite uses instanceID & 1 in place of the declared original Int32 eye read. "
                    : StereoCameraPosition
                        ? "The existing SPI fragment rewrite uses the paired vertex's eye carrier in place of the declared original Int32 eye read. "
                        : "This fragment declares no original eye-index read. Retain its paired vertex's original screen-coordinate source-eye and destination-layer correspondence. ";
                detail += "Require agreement with the original source eye and destination layer for every instance and fragment. Layers 0/1 are eye correspondence, never cube-face/cascade selectors. If source-eye/destination correspondence cannot be established, reject the draw. ";
            }
            detail += "Unreported lanes remain unread. Keep original source groups and native property-resolution precedence intact; aliases do not supply a source snapshotter, assembler or producer. Restore affected state before other passes. PassRouting supplies none of these obligations. No shadow targets, native delivery, runtime admission or original appearance parity is proved; reject registration until all original draw obligations are fulfilled.";
            return new ShaderRuntimeRequirement("AdditionalShadowCasterDraw", aliasPrefix, detail, subshader, pass);
        }
    }
}
