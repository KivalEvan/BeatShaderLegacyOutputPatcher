using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Measured original ForwardAdd declarations; no light or matrix producer.
    internal static class LegacyForwardAddWorldToLightProfile
    {
        private static readonly Dictionary<int, int[]> MatrixOffsets = new Dictionary<int, int[]>
        {
            [176] = new[] { 32 }, [192] = new[] { 64 }, [208] = new[] { 64 }, [224] = new[] { 32 },
            [256] = new[] { 32, 112 }, [272] = new[] { 32, 64 }, [288] = new[] { 64 },
            [304] = new[] { 64, 112 }, [336] = new[] { 112 }, [352] = new[] { 112 }
        };
        private static readonly string[] LocalSelectors =
        {
            "", "_CUSTOMCOLORS_ON", "_GLOWREMAPMULTIPLIER_X1", "_CustomColors|_GLOWREMAPMULTIPLIER_X5",
            "_GAMMACORRECTEDVERTEXCOLOR_ON|_USEVERTEXCOLOR_ON", "_GRADIENT_ON", "_CUSTOMCOLORS_ON|_GRADIENT_ON",
            "_COLORGRADIENT1_ON|_CUSTOMCOLORS_ON|_GRADIENT_ON"
        };
        private static readonly string[] NativeSelectors =
        {
            "POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SCREEN", "SHADOWS_SOFT",
            "UNITY_SINGLE_PASS_STEREO"
        };

        internal static RuntimeNativeBufferMember Create(AssetTypeValueField buffer, AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties, false, false);

        internal static RuntimeNativeBufferMember CreateWithSource(AssetTypeValueField buffer, AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, ShaderSerializationSchema schema, int envelopeVersion)
            => CreateCore(buffer, record, stage, stereo, cubemap, version, pass, name, properties,
                schema != null && schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag
                    && !schema.IsPlayer && envelopeVersion == 201806140 && schema.SupportsEnvelope(envelopeVersion)
                    && record["m_KeywordIndices"].IsDummy
                    && !record["m_GlobalKeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy,
                LegacyVertexSourceShape.IsGlobalSource(schema, envelopeVersion, record, stage));

        private static RuntimeNativeBufferMember CreateCore(AssetTypeValueField buffer, AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, bool localSourceShape, bool globalSourceShape)
        {
            bool sourceShape = localSourceShape || globalSourceShape;
            Require((version == "2019.3.15f1" || version == "2019.3.1f1" || version == "2019.3.2f1" || sourceShape) && stage == 1 && !cubemap
                && name(Number(buffer, "m_NameIndex")) == "$Globals" && Number(record, "m_ShaderHardwareTier") == 3
                && !Field(pass, "m_HasInstancingVariant").AsBool && !Field(pass, "m_HasProceduralInstancingVariant").AsBool,
                "Unqualified original ForwardAdd matrix version/stage/capability");
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            Require(modes.Length == 1 && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase),
                "Original native light matrix requires the measured ForwardAdd pass");
            var matrices = Items(buffer, "m_MatrixParams");
            Require(matrices.Count == 1 && Items(buffer, "m_StructParams").Count == 0,
                "Unqualified original ForwardAdd matrix fields");
            var matrix = matrices[0]; int bytes = (int)Number(buffer, "m_Size"), offset = (int)Number(matrix, "m_Index");
            bool establishedPacking = MatrixOffsets.TryGetValue(bytes, out var offsets) && offsets.Contains(offset);
            Require((establishedPacking || sourceShape)
                && name(Number(matrix, "m_NameIndex")) == "unity_WorldToLight" && Number(matrix, "m_Type") == 0
                && Number(matrix, "m_ArraySize") == 0 && Number(matrix, "m_RowCount") == 4
                && !properties.ContainsKey("unity_WorldToLight"), "Unqualified original ForwardAdd matrix layout/ownership");
            Require(sourceShape || version != "2019.3.1f1" || bytes == 272 && offset == 32 || bytes == 352 && offset == 112,
                "Unqualified original 2019.3.1 ForwardAdd matrix layout");
            Require(sourceShape || version != "2019.3.2f1" || bytes == 288 && offset == 64,
                "Unqualified original 2019.3.2 ForwardAdd matrix layout");
            long model = Number(record, "m_GpuProgramType"), requirements = Number(record, "m_ShaderRequirements");
            bool measuredModel = sourceShape
                ? model == 15 && (requirements == 33 || requirements == 227)
                    || model == 16 && ShaderSerializationSchema.IsKnownSm5Requirements(requirements)
                : bytes == 192 ? model == 16 && requirements == 1052651 : model == 15 && requirements == (bytes == 288 ? 33 : 227);
            bool typedSource = !measuredModel && sourceShape && model == 15 && Number(pass, "m_Type") == 0
                && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .All(key => ShaderSerializationSchema.IsProgramStageEmpty(pass, key))
                && OriginalForwardGlobalsProfile.CreateIfPresent(record, stage, stereo, cubemap, pass, name, properties) != null;
            Require(measuredModel || typedSource, "Unqualified original ForwardAdd matrix model/requirements");
            Require(sourceShape || Items(record, "m_TextureParams").Count == 0 && Items(record, "m_Samplers").Count == 0,
                "Unqualified original ForwardAdd vertex resources");
            ValidateSelectors(record, stereo, version, requirements, name, globalSourceShape, sourceShape, properties);

            var vectors = Items(buffer, "m_VectorParams");
            // Unchanged mixed groups validate every other field independently in the structural
            // planner. Their packing does not change this matrix's original-value obligation.
            if (sourceShape)
            {
                RequireValid(bytes > 0 && bytes <= 65536 && bytes % 16 == 0
                    && offset >= 0 && offset % 16 == 0 && (long)offset + 64 <= bytes,
                    "Original ForwardAdd matrix lies outside its native group");
                return Member(version, bytes, offset);
            }
            bool transform = bytes != 176 && bytes != 192 && bytes != 288 && !(bytes == 256 && offset == 112);
            Require(vectors.Count == (transform ? 1 : 0), "Unqualified original ForwardAdd material declarations");
            foreach (var vector in vectors)
            {
                string semantic = name(Number(vector, "m_NameIndex")); long position = Number(vector, "m_Index");
                Require(semantic.EndsWith("_ST", StringComparison.Ordinal) && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out var property)
                    && Number(property, "m_Type") == 4 && !properties.ContainsKey(semantic)
                    && Number(vector, "m_Type") == 0 && Number(vector, "m_Dim") == 4 && Number(vector, "m_ArraySize") == 0
                    && position == bytes - 16, "Unqualified original ForwardAdd authored texture transform");
                RequireValid(position >= offset + 64 || position + 16 <= offset, "Overlapping original ForwardAdd matrix/material fields");
            }
            RequireValid(offset >= 0 && offset % 16 == 0 && offset + 64 <= bytes,
                "Original ForwardAdd matrix lies outside its native group");
            return Member(version, bytes, offset);
        }

        private static RuntimeNativeBufferMember Member(string version, int bytes, int offset)
        {
            var field = new RuntimeBufferParameter("unity_WorldToLight", offset, 4, matrixRows: 4);
            return new RuntimeNativeBufferMember(field, false,
                "UNFULFILLED exact original Unity " + version + " ForwardAdd per-light/per-renderer/per-camera/per-draw Float32 unity_WorldToLight matrix at $Globals byte"
                + offset + " in the unchanged " + bytes + "-byte native group. Preserve all16 original coefficients, stored row convention, world-space coordinates, original selected-light transform/projection/cookie/attenuation convention, native/material/renderer override precedence and source-eye correspondence. Preserve unused original light-coordinate calculations and all other group words, authored texture transforms and material values. No transposed/reconstructed host light matrix, URP light, default/identity matrix, replacement constant buffer, native producer or original draw scheduling is supplied or admitted.");
        }

        internal static ShaderRuntimeRequirement Requirement(RuntimeNativeBufferMember member, int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalForwardAddWorldToLight", member.Parameter.Semantic,
                member.RequiredValue + " Keep the original ForwardAdd selectors, additive draw order, blend/depth state, timing and renderer/light/camera association. This retained declaration does not prove original object instancing, lighting delivery, resource production or original-reference parity. Reject runtime registration and generic-provider admission until this independent original draw/producer obligation is fulfilled.", subshader, pass);

        internal static void ValidateSourceSelectors(AssetTypeValueField record, bool stereo, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, ShaderSerializationSchema schema)
        {
            bool globalSourceShape = !schema.HasLocalKeywordArrays;
            var global = Items(record, globalSourceShape ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = globalSourceShape ? System.Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            Require(global.All(keyword => NativeSelectors.Contains(keyword) || LegacySourceToggleSelectors.IsDeclared(properties, keyword))
                && local.All(keyword => LegacySourceToggleSelectors.IsDeclared(properties, keyword)),
                "Original ForwardAdd source selector lacks its native cohort or explicit scalar Toggle owner");
            ValidateSelectors(record, stereo, "", Number(record, "m_ShaderRequirements"), name, globalSourceShape, true, properties);
        }

        private static void ValidateSelectors(AssetTypeValueField record, bool stereo, string version, long requirements, Func<long, string> name,
            bool globalSourceShape, bool sourceShape, Dictionary<string, AssetTypeValueField> properties)
        {
            var keys = Items(record, globalSourceShape ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var local = globalSourceShape ? System.Array.Empty<string>()
                : Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray();
            var allowed = NativeSelectors.Concat(new[] { "CLAMPOUT", "Enable3DRotation", "_CUSTOMCOLORS_ON" }).ToArray();
            bool sourceSelection = sourceShape && keys.All(keyword => NativeSelectors.Contains(keyword)
                    || LegacySourceToggleSelectors.IsDeclared(properties, keyword))
                && local.All(keyword => LegacySourceToggleSelectors.IsDeclared(properties, keyword));
            Require(keys.Distinct(StringComparer.Ordinal).Count() == keys.Length && local.Distinct(StringComparer.Ordinal).Count() == local.Length
                && (sourceSelection || keys.All(allowed.Contains)) && keys.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && (sourceSelection || LocalSelectors.Contains(string.Join("|", local.OrderBy(k => k, StringComparer.Ordinal)))), "Unqualified original ForwardAdd matrix selectors");
            var lights = keys.Where(k => k == "POINT" || k == "SPOT" || k == "POINT_COOKIE" || k == "DIRECTIONAL_COOKIE").ToArray();
            Require(lights.Length == 1, "Original ForwardAdd matrix requires one original light selector");
            bool depth = keys.Contains("SHADOWS_DEPTH"), cube = keys.Contains("SHADOWS_CUBE"), screen = keys.Contains("SHADOWS_SCREEN");
            Require((depth ? 1 : 0) + (cube ? 1 : 0) + (screen ? 1 : 0) <= 1 && (!depth || lights[0] == "SPOT")
                && (!cube || lights[0] == "POINT" || lights[0] == "POINT_COOKIE") && (!screen || lights[0] == "DIRECTIONAL_COOKIE")
                && (!keys.Contains("SHADOWS_SOFT") || depth || cube), "Unqualified original ForwardAdd matrix shadow selectors");
            Require(sourceSelection || requirements == 33 || !keys.Contains("CLAMPOUT") && !keys.Contains("Enable3DRotation"),
                "Unqualified original ForwardAdd authored global selectors");
            Require(sourceSelection || requirements == 227 || local.Length == 0 && !depth && !cube && !screen && !keys.Contains("_CUSTOMCOLORS_ON"),
                "Unqualified original ForwardAdd matrix model selectors");
            Require(sourceSelection || version != "2019.3.1f1" || (local.Length == 0 || local.Length == 1 && local[0] == "_CUSTOMCOLORS_ON") && !keys.Contains("_CUSTOMCOLORS_ON"),
                "Unqualified original 2019.3.1 ForwardAdd authored selectors");
        }
    }
}
