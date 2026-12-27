using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Offline own-program qualification only. No semantic transformation or native
    // input synthesis depends on an Editor release, hardware tier or requirement word.
    internal sealed class OriginalForwardGlobalsProfile
    {
        internal RuntimeNativeBufferPlan Globals { get; }
        internal IReadOnlyList<int> ReadableMasks { get; }
        private readonly bool unresolvedLightSelection;
        private readonly bool materialStorageSubset;

        internal RuntimeNativeTexturePlan Texture(string semantic, int dimension)
        {
            if (semantic != "_LightTexture0" && semantic != "_LightTextureB0") return null;
            Require(dimension == 2 || semantic == "_LightTexture0" && dimension == 4,
                "Original forward source light resource dimension is unsupported: " + semantic);
            return new RuntimeNativeTexturePlan(semantic, dimension,
                "UNFULFILLED exact original externally supplied forward source resource " + semantic
                + ". Preserve its actual serialized view dimension, source contents, format/encoding, mip chain, sampler, coordinates, light/renderer/camera/pass/draw assignment and lifetime. Retain every compiled sample and comparison without inferring attenuation or cookie contents, a host texture, reconstruction, default, projection, normalized coordinates or substitute resource. The complete original producer remains unproved; a generic provider does not fulfill this requirement.");
        }

        private OriginalForwardGlobalsProfile(int bytes, List<RuntimeNativeBufferMember> members, int[] masks,
            bool unresolvedLightSelection, bool materialStorageSubset)
        {
            Globals = new RuntimeNativeBufferPlan("$Globals", bytes, members.OrderBy(member => member.Parameter.ByteOffset).ToList().AsReadOnly());
            ReadableMasks = System.Array.AsReadOnly(masks);
            this.unresolvedLightSelection = unresolvedLightSelection;
            this.materialStorageSubset = materialStorageSubset;
        }

        internal static OriginalForwardGlobalsProfile CreateStandaloneColorIfPresent(AssetTypeValueField record, int stage,
            bool stereo, bool cubemap, AssetTypeValueField pass, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, ShaderSerializationSchema schema, int envelopeVersion)
        {
            if (stage != 0 || cubemap || schema == null || schema.IsPlayer
                || schema.EntrySize != (schema.HasLocalKeywordArrays ? 12 : 8) || !schema.SupportsEnvelope(envelopeVersion)) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Text(tag, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) return null;
            var selectors = Items(record, schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices")
                .Concat(schema.HasLocalKeywordArrays ? Items(record, "m_LocalKeywordIndices") : System.Array.Empty<AssetTypeValueField>())
                .Select(field => name(Number(field))).ToArray();
            var lightSelectors = new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };
            if (selectors.Any(lightSelectors.Contains)) return null;
            var globals = Items(record, "m_ConstantBuffers").Where(group => name(Number(group, "m_NameIndex")) == "$Globals").ToArray();
            if (globals.Any(group => Items(group, "m_MatrixParams").Count != 0)
                || !globals.Any(group => Items(group, "m_VectorParams")
                    .Any(field => name(Number(field, "m_NameIndex")) == "_LightColor0" && !properties.ContainsKey("_LightColor0")))) return null;
            return CreateIfPresent(record, stage, stereo, cubemap, pass, name, properties);
        }

        internal static OriginalForwardGlobalsProfile CreateIfPresent(AssetTypeValueField record, int stage, bool stereo, bool cubemap,
            AssetTypeValueField pass, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties)
        {
            if (cubemap || stage != 0 && stage != 1) return null;
            long type = Number(record, "m_GpuProgramType");
            if (stage == 1 ? type != 15 && type != 16 : type != 17 && type != 18) return null;
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Text(tag, "second").ToUpperInvariant()).ToArray();
            if (modes.Length != 1 || modes[0] != "FORWARDBASE" && modes[0] != "FORWARDADD") return null;
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 || Text(pass, "m_UseName") != ""
                || Text(pass, "m_TextureName") != "" || ShaderSerializationSchema.ProceduralInstancing(pass)) return null;
            var groups = Items(record, "m_ConstantBuffers").Where(group => name(Number(group, "m_NameIndex")) == "$Globals").ToArray();
            if (groups.Length == 0) return null;
            RequireValid(groups.Length == 1, "Duplicate original forward globals");
            var buffer = groups[0];
            var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
            if (!vectors.Any(field => name(Number(field, "m_NameIndex")) == "_LightColor0" && !properties.ContainsKey("_LightColor0"))
                && !matrices.Any(field => name(Number(field, "m_NameIndex")) == "unity_WorldToLight" && !properties.ContainsKey("unity_WorldToLight"))) return null;
            bool split = !record["m_GlobalKeywordIndices"].IsDummy;
            RequireValid(split ? record["m_KeywordIndices"].IsDummy && !record["m_LocalKeywordIndices"].IsDummy
                : !record["m_KeywordIndices"].IsDummy && record["m_LocalKeywordIndices"].IsDummy,
                "Original forward keyword representation is incomplete or ambiguous");
            var global = Items(record, split ? "m_GlobalKeywordIndices" : "m_KeywordIndices").Select(field => name(Number(field))).ToArray();
            var local = split ? Items(record, "m_LocalKeywordIndices").Select(field => name(Number(field))).ToArray() : System.Array.Empty<string>();
            RequireValid(global.Distinct(StringComparer.Ordinal).Count() == global.Length && local.Distinct(StringComparer.Ordinal).Count() == local.Length,
                "Duplicate original forward selector");
            var objectSelectors = new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "STEREO_INSTANCING_ON", "STEREO_MULTIVIEW_ON" };
            Require(!global.Concat(local).Any(objectSelectors.Contains) && global.Contains("UNITY_SINGLE_PASS_STEREO") == stereo
                && !local.Contains("UNITY_SINGLE_PASS_STEREO"), "Original forward source requires its separate instance/view association");
            var lightSelectors = new[] { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };
            var lights = global.Where(lightSelectors.Contains).ToArray();
            // An own-source ForwardBase can consume an externally resolved color
            // without encoding a native light selector. Retain that input as unknown;
            // this does not qualify a directional light or any other lighting field.
            bool unresolvedLightSelection = stage == 0 && modes[0] == "FORWARDBASE"
                && lights.Length == 0 && matrices.Count == 0;
            Require((lights.Length == 1 && (modes[0] == "FORWARDADD" || lights[0] == "DIRECTIONAL") || unresolvedLightSelection)
                && !local.Any(lightSelectors.Contains), "Original forward source has no unique global selected light");
            int bytes = checked((int)Number(buffer, "m_Size"));
            RequireValid(bytes > 0 && bytes % 16 == 0, "Invalid original forward globals size");
            RequireLimit(bytes <= 65536, "Original forward globals exceed the constant-buffer limit");
            Require(ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0, "Original forward source structures require separate qualification");
            RequireValid(vectors.Concat(matrices).Select(field => name(Number(field, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count()
                == vectors.Count + matrices.Count, "Duplicate original forward source field");
            var members = new List<RuntimeNativeBufferMember>(); var masks = new int[bytes / 16];
            bool materialStorageSubset = false;
            foreach (var field in vectors.Concat(matrices))
            {
                string semantic = name(Number(field, "m_NameIndex"));
                bool matrix = matrices.Contains(field);
                int offset = checked((int)Number(field, "m_Index"));
                int width = checked((int)Number(field, matrix ? "m_RowCount" : "m_Dim"));
                long numericType = Number(field, "m_Type"), arrayCount = Number(field, "m_ArraySize");
                bool material = properties.TryGetValue(semantic, out var property);
                bool transform = !material && semantic.EndsWith("_ST", StringComparison.Ordinal)
                    && properties.TryGetValue(semantic.Substring(0, semantic.Length - 3), out property) && Number(property, "m_Type") == 4;
                material |= transform;
                RequireValid(offset >= 0 && offset % 4 == 0 && width >= 1 && width <= 4 && arrayCount >= 0,
                    "Invalid original forward source field: " + semantic);
                RequireLimit(arrayCount <= 4096, "Original forward source field array exceeds its resource limit: " + semantic);
                Require(arrayCount == 0 && (numericType == 0 || !matrix && numericType == 1),
                    "Unqualified original forward source field numeric/array shape: " + semantic);
                int rows = matrix ? 4 : 1;
                RequireValid(offset / 16 + rows <= masks.Length && (matrix ? width == 4 && offset % 16 == 0 : offset % 16 / 4 + width <= 4),
                    "Original forward source field exceeds or straddles its group: " + semantic);
                if (material)
                {
                    long propertyType = Number(property, "m_Type");
                    bool establishedStorage = transform ? numericType == 0 && width == 4
                        : numericType == 1 ? propertyType == 2 && width == 1
                        : propertyType == 0 ? width == 4 : propertyType == 1 ? width >= 2 : (propertyType == 2 || propertyType == 3) && width == 1;
                    // Original source storage may expose only Color/Vector components,
                    // or an Int32 scalar declared against an authored Float/Range.
                    // Preserve those words; native property coercion is not inferred.
                    bool sourceStorage = unresolvedLightSelection && !transform
                        && (numericType == 0 && (propertyType == 0 || propertyType == 1)
                            || numericType == 1 && width == 1 && (propertyType == 2 || propertyType == 3));
                    Require(!matrix && (establishedStorage || sourceStorage),
                        "Original forward source field differs from its authored property: " + semantic);
                    materialStorageSubset |= !establishedStorage && sourceStorage;
                }
                else
                {
                    bool color = !matrix && semantic == "_LightColor0" && numericType == 0 && width == 4;
                    bool texel = !matrix && semantic == "_ShadowMapTexture_TexelSize" && numericType == 0 && width == 4;
                    bool lightMatrix = matrix && semantic == "unity_WorldToLight" && numericType == 0 && width == 4;
                    Require(color || texel || lightMatrix, "Unqualified original forward source native field: " + semantic);
                    Require(!unresolvedLightSelection || color,
                        "Original forward source without a light selector can retain only its exact native color field");
                    Require(!lightMatrix || modes[0] == "FORWARDADD" && lights[0] != "DIRECTIONAL",
                        "Original forward light matrix has no matching additive light selection");
                }
                int mask = ((1 << width) - 1) << (offset % 16 / 4);
                for (int row = 0; row < rows; row++)
                {
                    RequireValid((masks[offset / 16 + row] & mask) == 0, "Overlapping original forward source field: " + semantic);
                    masks[offset / 16 + row] |= mask;
                }
                var parameter = new RuntimeBufferParameter(semantic, offset, width, matrixRows: matrix ? 4 : 0,
                    numericType: (UnityShaderNumericType)numericType);
                members.Add(new RuntimeNativeBufferMember(parameter, material, material ? null :
                    "UNFULFILLED exact original forward draw input " + semantic + " at $Globals byte" + offset
                    + ". Preserve all source words, original native/material/renderer precedence, selected-light/camera/pass/draw assignment and lifetime. The actual serialized typed layout is retained without interpreting or transforming its arithmetic. No host value, reconstruction, transpose, normalization, encoding change, default, replacement mixed group or generic provider establishes the original producer."
                    + (unresolvedLightSelection
                        ? " No original light selector is encoded in this program. Preserve all four original Float32 color words, intensity/encoding and actual source resolution, light association and draw lifetime without interpreting them as a host/URP main light or inferring a missing selector."
                        : "")));
            }
            return new OriginalForwardGlobalsProfile(bytes, members, masks, unresolvedLightSelection, materialStorageSubset);
        }

        internal ShaderRuntimeRequirement Requirement(int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalForwardGlobalsProducer", "$Globals",
                "UNFULFILLED original forward mixed-globals/selected-light producer and complete draw contract. Preserve original source requirement bits, hardware tier, every global/local selector, instancing capability flag, compiled instruction, attachment, pass/depth/blend state, light/pass/draw scheduling and source-eye correspondence. Layout validation establishes no lighting, matrix, shadow, probe, attenuation, cookie, lightmap, capture or instancing service. Preserve the complete source group including unread fields and padding; fill each original native input with its exact source draw value without replacing authored material/renderer values. This offline own-program descriptor supplies no runtime admission and cannot be fulfilled by a generic buffer/resource provider."
                + (unresolvedLightSelection
                    ? " Original light selection is not encoded by this program's global/local selectors. Its native color resolution, light association, intensity/encoding and exact source pass/draw assignment remain explicit unresolved obligations; do not inject a selector, convert color values, assume a host/URP light or treat the typed layout as a value producer."
                    : "")
                + (materialStorageSubset
                    ? " Retain the complete original property declarations, defaults and overrides together with each reported compiled Color/Vector component subset and Float/Range Int32 storage field. Preserve exact native material words, encoding/coercion, resolution precedence and draw lifetime; do not convert a property value, expand a missing component, assume a host setter or replace the mixed group. Original native material storage/resolution remains unfulfilled."
                    : ""),
                subshader, pass, nativeBuffer: Globals);
    }
}
