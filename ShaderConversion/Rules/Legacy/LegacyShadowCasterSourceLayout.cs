using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class LegacyShadowCasterProfile
    {
        private bool sourceLayoutOnly;
        private readonly List<RuntimeNativeBufferPlan> sourceLayoutBuffers = new List<RuntimeNativeBufferPlan>();
        internal bool StereoView { get; private set; }

        internal static LegacyShadowCasterProfile CreateWithSourceIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, string version, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, bool bloomFog,
            ShaderSerializationSchema schema, int envelopeVersion, string precedingCapture)
        {
            UnsupportedShaderException establishedRejection = null;
            try
            {
                var established = CreateIfPresent(record, stage, stereo, cubemap, version, pass, name, properties, bloomFog);
                if (established != null) return established;
            }
            catch (UnsupportedShaderException rejection) { establishedRejection = rejection; }

            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(t => Text(t, "second")).ToArray();
            if (!modes.Any(m => m.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)))
            {
                if (establishedRejection != null) throw establishedRejection;
                return null;
            }
            Require(modes.Length == 1 && !cubemap && (stage == 0 || stage == 1),
                "Original shadow source layout requires one ordinary ShadowCaster stage");
            Require(schema != null && !schema.IsPlayer && schema.SupportsEnvelope(envelopeVersion)
                && (schema.EntrySize == 8 && !schema.HasLocalKeywordArrays
                    || schema.EntrySize == 12 && schema.HasLocalKeywordArrays)
                && (Number(record, "m_GpuProgramType") == (stage == 1 ? 15 : 17)
                    || Number(record, "m_GpuProgramType") == (stage == 1 ? 16 : 18)
                        && ShaderSerializationSchema.IsKnownSm5Requirements(Number(record, "m_ShaderRequirements"))),
                "Original shadow source layout requires a recognized embedded static V/F storage shape");
            Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .All(s => pass[s].IsDummy || Items(pass[s], "m_SubPrograms").Count == 0),
                "Original shadow source layout requires an ordinary V/F pass");
            var keywords = Items(record, schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices")
                .Select(k => name(Number(k))).ToArray();
            var local = schema.HasLocalKeywordArrays ? Items(record, "m_LocalKeywordIndices").Select(k => name(Number(k))).ToArray()
                : new string[0];
            RequireValid(keywords.Distinct(StringComparer.Ordinal).Count() == keywords.Length
                && local.Distinct(StringComparer.Ordinal).Count() == local.Length,
                "Duplicate original shadow source selector");
            Require(keywords.Concat(local).All(k => k != "INSTANCING_ON" && k != "PROCEDURAL_INSTANCING_ON" && k != "DOTS_INSTANCING_ON"
                    && k != "STEREO_INSTANCING_ON" && k != "STEREO_MULTIVIEW_ON")
                && !local.Contains("UNITY_SINGLE_PASS_STEREO")
                && keywords.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && !(keywords.Contains("SHADOWS_DEPTH") && keywords.Contains("SHADOWS_CUBE")),
                "Original shadow source layout requires an ordinary MONO/SPS selector");
            Require(Items(record, "m_Samplers").Count == 0
                && new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }
                    .All(key => Items(record, key).Count == 0),
                "Original shadow source layout does not qualify loose parameters, inline samplers or UAVs");

            var result = new LegacyShadowCasterProfile(stereo, keywords.Contains("SHADOWS_CUBE"), version, false, false)
            { sourceLayoutOnly = true, StereoViewProjection = false };
            var groups = Items(record, "m_ConstantBuffers");
            var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count
                && bindings.Count == groups.Count, "Duplicate or unmatched original shadow constant-buffer declaration");
            var slots = new HashSet<long>();
            Require(!groups.Any(group => name(Number(group, "m_NameIndex")) == "UnityStereoGlobals")
                || groups.Any(group => name(Number(group, "m_NameIndex")) == "UnityStereoEyeIndex"),
                "Original shadow stereo layout requires its declared Int32 eye selector");
            foreach (var group in groups)
            {
                string source = name(Number(group, "m_NameIndex"));
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(matches.Length == 1 && Number(matches[0], "m_Index") >= 0 && Number(matches[0], "m_Index") < 15
                    && slots.Add(Number(matches[0], "m_Index")), "Invalid or repeated original shadow constant-buffer register");
                var vectors = Items(group, "m_VectorParams");
                var matrices = Items(group, "m_MatrixParams");
                if (!source.StartsWith("Unity", StringComparison.Ordinal))
                {
                    Require(matrices.Count == 0, "Original shadow authored matrix needs a separate property-resolution contract");
                    var fields = vectors.Select(field => MaterialField(field, properties, name)).ToArray();
                    ValidateBuffer(group, checked((int)Number(group, "m_Size")), fields, name);
                    result.masks.Add(source, DeclaredMasks(checked((int)Number(group, "m_Size")), fields));
                    continue;
                }

                int size;
                RuntimeBufferParameter[] expected;
                switch (source)
                {
                    case "UnityLighting":
                        size = 768; expected = new[] { new RuntimeBufferParameter("_WorldSpaceLightPos0", 0, 4) }; break;
                    case "UnityShadows":
                        size = 416; expected = new[] { new RuntimeBufferParameter("unity_LightShadowBias", 80, 4) }; break;
                    case "UnityPerDraw":
                        size = checked((int)Number(group, "m_Size"));
                        Require(size == 160 || size == 176, "Unsupported original shadow object group size");
                        expected = matrices.Select(field =>
                        {
                            string semantic = name(Number(field, "m_NameIndex"));
                            Require(semantic == "unity_ObjectToWorld" || semantic == "unity_WorldToObject",
                                "Unsupported original shadow object matrix: " + semantic);
                            return new RuntimeBufferParameter(semantic, semantic == "unity_ObjectToWorld" ? 0 : 64, 4, matrixRows: 4);
                        }).Concat(vectors.Select(field =>
                        {
                            Require(name(Number(field, "m_NameIndex")) == "unity_WorldTransformParams",
                                "Unsupported original shadow object vector");
                            return new RuntimeBufferParameter("unity_WorldTransformParams", 144, 4);
                        })).ToArray();
                        Require(expected.Any(field => field.Semantic == "unity_ObjectToWorld"),
                            "Original shadow object group requires its declared object-to-world matrix");
                        break;
                    case "UnityPerFrame":
                        Require(!stereo, "Original SPS shadow cannot retain a MONO shadow VP group");
                        size = 368;
                        expected = matrices.Count == 2 && stage == 1
                            ? new[] { new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4),
                                new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) }
                            : new[] { new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4) };
                        break;
                    case "UnityPerCamera":
                        size = stereo ? 128 : 144;
                        expected = vectors.Select(field =>
                        {
                            string semantic = name(Number(field, "m_NameIndex"));
                            Require(semantic == "_Time" || semantic == "_ProjectionParams" || !stereo && semantic == "_WorldSpaceCameraPos",
                                "Unsupported original shadow camera field: " + semantic);
                            return semantic == "_Time" ? new RuntimeBufferParameter(semantic, 0, 4)
                                : semantic == "_ProjectionParams" ? new RuntimeBufferParameter(semantic, stereo ? 64 : 80, 4)
                                : new RuntimeBufferParameter(semantic, 64, 3);
                        }).ToArray();
                        break;
                    case "UnityStereoGlobals":
                        Require(stereo, "Original MONO shadow cannot consume an SPS matrix group");
                        size = 1088;
                        expected = matrices.Select(field =>
                        {
                            string semantic = name(Number(field, "m_NameIndex"));
                            Require(semantic == "unity_StereoMatrixVP" || semantic == "unity_StereoMatrixV",
                                "Unsupported original shadow stereo matrix: " + semantic);
                            return new RuntimeBufferParameter(semantic, semantic == "unity_StereoMatrixVP" ? 384 : 128, 4, matrixRows: 4, arrayCount: 2);
                        }).Concat(vectors.Select(field =>
                        {
                            string semantic = name(Number(field, "m_NameIndex"));
                            Require(semantic == "unity_StereoWorldSpaceCameraPos" || semantic == "unity_StereoScaleOffset",
                                "Unsupported original shadow stereo vector: " + semantic);
                            return semantic == "unity_StereoWorldSpaceCameraPos" ? new RuntimeBufferParameter(semantic, 1024, 3, arrayCount: 2)
                                : new RuntimeBufferParameter(semantic, 1056, 4, arrayCount: 2);
                        })).ToArray();
                        result.StereoView = expected.Any(field => field.Semantic == "unity_StereoMatrixV");
                        result.StereoViewProjection = expected.Any(field => field.Semantic == "unity_StereoMatrixVP");
                        result.StereoScaleOffset = expected.Any(field => field.Semantic == "unity_StereoScaleOffset");
                        result.StereoCameraPosition = expected.Any(field => field.Semantic == "unity_StereoWorldSpaceCameraPos");
                        break;
                    case "UnityStereoEyeIndex":
                        Require(stereo, "Original MONO shadow cannot consume an SPS eye selector");
                        size = 16; expected = new[] { new RuntimeBufferParameter("unity_StereoEyeIndex", 0, 1, numericType: UnityShaderNumericType.Int32) }; break;
                    default: throw new UnsupportedShaderException("Original shadow engine group has no qualified layout: " + source);
                }
                Require(expected.Length != 0, "Empty original shadow native group has no producer layout");
                ValidateBuffer(group, size, expected, name);
                foreach (var field in expected)
                    Require(!properties.ContainsKey(field.Semantic), "Original shadow native field cannot shadow an authored property: " + field.Semantic);
                result.masks.Add(source, DeclaredMasks(size, expected));
                if (source == "UnityStereoEyeIndex") continue;
                var original = OriginalUnadmittedNativeBuffer.Read(group, name).Buffer;
                result.sourceLayoutBuffers.Add(original);
                var targetFields = expected.Select(field => source != "UnityStereoGlobals" ? field
                    : new RuntimeBufferParameter(field.Semantic,
                        field.Semantic == "unity_StereoMatrixVP" ? 512 : field.Semantic == "unity_StereoMatrixV" ? 256
                            : field.Semantic == "unity_StereoScaleOffset" ? 0 : 1024,
                        field.ComponentCount, field.MatrixRows, field.ArrayCount, field.NumericType)).ToArray();
                result.Aliases.Add(source, new RuntimeBufferPlan(source,
                    "_ShaderConversion_OriginalShadowLayout_" + original.LayoutId,
                    source == "UnityStereoGlobals" ? 1056 : size, System.Array.AsReadOnly(targetFields), RuntimeBufferLifetime.Draw));
            }

            foreach (var texture in Items(record, "m_TextureParams"))
            {
                string semantic = name(Number(texture, "m_NameIndex"));
                if (properties.TryGetValue(semantic, out var property))
                {
                    Require(Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == Number(texture, "m_Dim"),
                        "Original shadow texture must retain its authored dimension: " + semantic);
                    continue;
                }
                // StructuralShaderRule records the matching earlier GrabPass as a
                // required producer. Its texture is independent of shadow dithering.
                if (stage == 0 && semantic == precedingCapture && Number(texture, "m_Dim") == 2
                    && !ShaderSerializationSchema.MultisampledTexture(texture)) continue;
                Require(semantic == "_DitherMaskLOD" && Number(texture, "m_Dim") == 3
                    && !ShaderSerializationSchema.MultisampledTexture(texture) && result.DitherTexture == null,
                    "Original shadow native texture needs a separate producer: " + semantic);
                result.DitherTexture = new RuntimeNativeTexturePlan(semantic, 3,
                    "UNFULFILLED original ShadowCaster Texture3D, content, view, mip chain, sampler and draw assignment. "
                    + "Preserve the compiled coordinates, arithmetic, sampled channels and discard instructions, original viewport/pixel phase and attachments. "
                    + "The serialized dimension is not a resource producer; do not generate a mask, bind a default, reconstruct coverage or admit runtime drawing.");
            }
            return result;
        }

        internal IEnumerable<ShaderRuntimeRequirement> SourceLayoutRequirements(int subshader, int pass)
            => sourceLayoutBuffers.Select(buffer => new ShaderRuntimeRequirement("OriginalShadowNativeBuffer", buffer.SourceBufferName,
                "UNFULFILLED original ShadowCaster native group. Retain its complete original source words, declaration, native/material/renderer precedence, "
                + "shadow-view/face/slice/eye/draw association and lifetime. The separate private alias is draw-scoped and does not authorize overwriting "
                + "the original engine group. A layout descriptor supplies no native values, host equivalent, default or runtime admission.",
                subshader, pass, nativeBuffer: buffer));

        private ShaderRuntimeRequirement SourceLayoutRequirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalShadowCasterDraw", aliasPrefix,
                "UNFULFILLED original Unity " + sourceVersion + " ShadowCaster draw and all reported exact native producers. "
                + "Preserve original authored material fields and overrides, every native group word including unread fields/padding, resources/samplers, "
                + "compiled instructions, selectors, source-eye correspondence, shadow camera/view/face/slice, attachments, depth/raster state and scheduling. "
                + "No bias, normal-offset, depth/cube or alpha model is inferred from a field name, pass name, keyword absence or this layout qualification. "
                + "Do not supply viewer-camera inputs, URP lights/shadows, recomputed matrices, normalized values, zeros or defaults. "
                + "For a retained stereo group, preserve the complete original 1088-byte group separately and copy declared fields without numeric conversion "
                + "to the independent private alias: V 128/192 to 256/320, VP 384/448 to 512/576, camera xyz 1024/1040 unchanged, "
                + "and packing vectors 1056/1072 to 0/16. Only zero unlisted alias padding, never original words. "
                + "The SPI eye derived from instanceID must correspond to the original source eye and shadow destination layer for this draw; "
                + "it is not a face/cascade selector. No native shadow service, selected-program proof or runtime admission is supplied.", subshader, pass);

        private static RuntimeBufferParameter MaterialField(AssetTypeValueField field,
            Dictionary<string, AssetTypeValueField> properties, Func<long, string> name)
        {
            string semantic = name(Number(field, "m_NameIndex"));
            bool transform = semantic.EndsWith("_ST", StringComparison.Ordinal);
            string propertyName = transform ? semantic.Substring(0, semantic.Length - 3) : semantic;
            Require(properties.TryGetValue(propertyName, out var property),
                "Original shadow non-engine field must retain an authored property: " + semantic);
            int components = checked((int)Number(field, "m_Dim"));
            long propertyType = Number(property, "m_Type");
            Require(Number(field, "m_Type") == (int)UnityShaderNumericType.Float32 && Number(field, "m_ArraySize") == 0
                && (transform ? propertyType == 4 && components == 4
                    : propertyType == 0 || propertyType == 1 ? components >= 1 && components <= 4
                    : (propertyType == 2 || propertyType == 3) && components == 1),
                "Original shadow authored field type differs from its property: " + semantic);
            return new RuntimeBufferParameter(semantic, checked((int)Number(field, "m_Index")), components);
        }

        private static int[] DeclaredMasks(int size, RuntimeBufferParameter[] fields)
        {
            var masks = new int[size / 16];
            foreach (var field in fields)
            {
                int mask = ((1 << field.ComponentCount) - 1) << (field.ByteOffset % 16 / 4);
                for (int row = 0; row < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); row++)
                    masks[field.ByteOffset / 16 + row] |= mask;
            }
            return masks;
        }
    }
}
