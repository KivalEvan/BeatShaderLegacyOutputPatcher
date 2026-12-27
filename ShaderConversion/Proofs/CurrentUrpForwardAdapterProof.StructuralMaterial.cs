using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class CurrentUrpForwardAdapterProof
    {
        private string[] structuralMaterialNativeInputs;
        internal const string GeneratedTextureHdrSuffix = "_HDR";
        /// <summary>True only for the separate authored-material structural input proof, never the Standard layout proof.</summary>
        public bool UsesStructuralMaterialUnshadowedInputs => structuralMaterialNativeInputs != null;

        // Candidate pruning only. The factory independently replays complete source
        // programs and closes every selected field/resource and executable migration.
        internal static bool IsStructuralMaterialCandidate(ShaderConversionReport report)
            => report?.StructuralStageOccurrences != null
                && report.RuntimeRequirements.Any(requirement => (requirement.Kind == "OriginalAuthoredForwardLightColor" || requirement.Kind == "OriginalForwardLightColor")
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0)
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeGlobalBuffer"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0 && requirement.NativeBuffer?.SourceBufferName == "$Globals"
                    && requirement.NativeBuffer.Members.Any(member => member.IsMaterialProperty))
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "NativeReflectionProbeBuffer"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0);

        /// <summary>Creates a distinct current directional/SH/reflection derivative for proved authored Material layouts.</summary>
        /// <remarks>Every selected native field and texture needs its exact typed source role. The original mixed Material
        /// group and all authored arithmetic remain unchanged. Actual additional-light, shadow, lightmap or proxy demand
        /// requires a separate runtime owner; this proof supplies no original native renderer admission.</remarks>
        public static CurrentUrpForwardAdapterProof CreateStructuralMaterialUnshadowed(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int passIndex)
            => CreateStructuralUnshadowedCore(converted, report, version, passIndex, StructuralCurrentInput.Material);

        internal IReadOnlyList<string> StructuralMaterialNativeInputs => structuralMaterialNativeInputs ?? System.Array.Empty<string>();

        private static RuntimeBufferPlan ReadStructuralMaterialLighting(AssetTypeValueField record, int stage,
            OriginalSpiPipelineSourceLayout layout, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties,
            string version, HashSet<string> nativeInputs, bool originalSpiSource = false, bool bloomFog = false)
        {
            bool vertex = stage == 1;
            int program = checked((int)Number(record, "m_GpuProgramType"));
            Require((stage == 0 || vertex) && (program == (vertex ? 15 : 17) || originalSpiSource && program == (vertex ? 16 : 18))
                && Number(record, "m_ShaderHardwareTier") >= 0 && Number(record, "m_ShaderHardwareTier") <= 3
                && layout.Arrays.Count == 0 && layout.Structured == null && (layout.Samplers.Count == 0 || originalSpiSource),
                $"Structural Material current input has unsupported program type {program}, {layout.Samplers.Count} inline samplers or {layout.Arrays.Count} instance arrays");
            var groups = Items(record, "m_ConstantBuffers").ToDictionary(group => name(Number(group, "m_NameIndex")), StringComparer.Ordinal);
            int globalsCount = layout.Buffers.Count(bank => bank.Layout.SourceBufferName == "$Globals");
            Require(originalSpiSource && vertex ? globalsCount <= 1 : globalsCount == 1 && groups.ContainsKey("UnityLighting"),
                "Structural Material current input needs complete authored globals and its selected SH lighting bank");
            var globals = layout.Buffers.SingleOrDefault(bank => bank.Layout.SourceBufferName == "$Globals")?.Layout;
            foreach (var member in layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "$Globals").SelectMany(bank => bank.Layout.Members))
            {
                var field = member.Parameter;
                if (field.Semantic == "_LightColor0")
                {
                    Require(!vertex && !properties.ContainsKey(field.Semantic) && field.ByteOffset % 16 == 0
                        && PlainVector(field, 4), "Structural Material light color is not one aligned native Float4 in its authenticated authored bank");
                    nativeInputs.Add(field.Semantic);
                }
                else if (bloomFog && (vertex ? field.Semantic == BloomRatioName || field.Semantic == BloomEyeName
                    : BloomFogValueNames.Contains(field.Semantic))) continue; // The selected bloom migration checks shape and consumes these fields.
                else if (!originalSpiSource || !IsNativeCubemapHdr(field, properties, layout.Textures))
                    RequireAuthoredField(field, properties, allowPackedVector: !originalSpiSource,
                        textureArraySources: originalSpiSource ? layout.Textures : null);
            }
            Require((globals?.Members.Count(member => member.Parameter.Semantic == "_LightColor0") ?? 0) == (vertex ? 0 : 1),
                "Structural Material current input needs its complete authored globals and one fragment native light color");
            var lighting = groups.TryGetValue("UnityLighting", out var lightingGroup)
                ? LegacyLightingLayoutProfile.Create(lightingGroup, version, name, properties).Buffer : null;
            Require((lighting != null || originalSpiSource && vertex) && (lighting == null || lighting.Parameters.All(field => IsStructuralSh(field.Semantic)
                || !vertex && (field.Semantic == "_WorldSpaceLightPos0" || field.Semantic == "unity_OcclusionMaskSelector"))),
                "Structural Material lighting has another residual light or occlusion producer");
            bool colorAndShOnly = originalSpiSource && !vertex && lighting.Parameters.All(field => IsStructuralSh(field.Semantic));
            Require(vertex || colorAndShOnly || new[] { "_WorldSpaceLightPos0", "unity_OcclusionMaskSelector" }
                .All(semantic => lighting.Parameters.Count(field => field.Semantic == semantic) == 1),
                "Structural Material fragment needs its exact native directional and occlusion fields");
            Require(!vertex || originalSpiSource || groups.ContainsKey("UnityStereoEyeIndex"),
                "Structural Material vertex needs its authenticated source eye declaration");
            foreach (var bank in layout.Buffers.Where(bank => bank.Layout.SourceBufferName != "$Globals"))
            {
                var source = bank.Layout.SourceBufferName;
                switch (source)
                {
                    case "UnityLighting": break; // Canonical source layout validated above; executable migration follows separately.
                    case "UnityPerDraw":
                        Require(vertex && !bank.Layout.Members.Any(member => member.Parameter.Semantic == "unity_RenderingLayer"),
                            "Structural Material drawing cannot consume a modified routing layer or fragment draw bank");
                        LegacyNativePerDrawProfiles.Create(groups[source], name); break;
                    case "UnityStereoGlobals": break; // OriginalSpiPipelineSourceLayout validates the exact paired source camera ABI.
                    case "UnityStereoEyeIndex":
                        Require(!originalSpiSource && bank.Layout.ByteSize == 16 && bank.Layout.Members.Count == 1
                            && bank.Layout.Members[0].Parameter.Semantic == "unity_StereoEyeIndex"
                            && bank.Layout.Members[0].Parameter.ByteOffset == 0
                            && bank.Layout.Members[0].Parameter.NumericType == UnityShaderNumericType.Int32
                            && bank.Layout.Members[0].Parameter.ComponentCount == 1
                            && bank.Layout.Members[0].Parameter.MatrixRows == 0 && bank.Layout.Members[0].Parameter.ArrayCount == 0,
                            "Structural Material source eye declaration differs from its native singleton ABI");
                        break;
                    case "UnityPerCamera":
                        if (bloomFog && (vertex || originalSpiSource && IsBloomOrthoBank(bank.Layout, properties))) break;
                        Require(!originalSpiSource && !vertex, "Unshadowed Material camera inputs need their separate source-specific current producer proof");
                        var camera = LegacyCameraProfiles.Create(bank.Layout.ByteSize);
                        Require(bank.Layout.ByteSize == 128 && bank.Layout.Members.Count == 1
                            && bank.Layout.Members[0].Parameter.Semantic == "_Time"
                            && SameStructuralField(bank.Layout.Members[0].Parameter, camera.Parameters.Single(field => field.Semantic == "_Time")),
                            "Structural Material camera demand needs the exact time-only source camera alias; its current-frame producer remains required");
                        break;
                    case "UnityReflectionProbes":
                        Require(!vertex, "Structural Material vertex reflection requires a separate native input owner");
                        LegacyNativePerDrawProfiles.PreserveReflection(LegacyNativePerDrawProfiles.Create(groups[source], name)); break;
                    case "UnityProbeVolume":
                        Require(!vertex, "Structural Material vertex proxy sampling requires a separate producer");
                        LegacyProbeVolumeProfiles.Create(groups[source], name);
                        Require(bank.Layout.Members.Count(member => member.Parameter.Semantic == "unity_ProbeVolumeParams") == 1,
                            "Structural Material proxy role has no exact guarded enable field");
                        break;
                    default: throw new UnsupportedShaderException("Structural Material current input has an unowned engine group: " + source);
                }
                foreach (var member in bank.Layout.Members)
                {
                    Require(!properties.ContainsKey(member.Parameter.Semantic),
                        "Structural Material engine field shadows an authored property: " + member.Parameter.Semantic);
                    nativeInputs.Add(member.Parameter.Semantic);
                }
            }
            Require(!vertex || layout.Textures.Count == 0, "Structural Material vertex textures need another producer owner");
            foreach (var texture in layout.Textures)
            {
                if (texture.BindingName == "unity_SpecCube0" || texture.BindingName == "unity_SpecCube1")
                    LegacyNativePerDrawProfiles.Texture(texture.BindingName, texture.UnityDimension);
                else if (texture.BindingName == "unity_ProbeVolumeSH")
                    LegacyProbeVolumeProfiles.Texture(texture.BindingName, texture.UnityDimension);
                else if (bloomFog && texture.BindingName == BloomTextureName)
                    Require(!vertex && texture.UnityDimension == 2, "Current bloom must use a fragment Texture2D");
                else
                {
                    Require(properties.TryGetValue(texture.BindingName, out var property) && Number(property, "m_Type") == 4
                        && Number(Field(property, "m_DefTexture"), "m_TexDim") == texture.UnityDimension
                        && (texture.UnityDimension == 2 || texture.UnityDimension == 4 || originalSpiSource && texture.UnityDimension == 5),
                        "Structural Material texture has no matching authored texture property or native producer: " + texture.BindingName);
                    continue;
                }
                Require(!properties.ContainsKey(texture.BindingName),
                    "Structural Material native resource shadows an authored texture: " + texture.BindingName);
                nativeInputs.Add(texture.BindingName);
            }
            if (!vertex)
            {
                bool reflection = groups.ContainsKey("UnityReflectionProbes")
                    || layout.Textures.Any(texture => texture.BindingName.StartsWith("unity_SpecCube", StringComparison.Ordinal));
                Require(colorAndShOnly
                    ? !reflection && !groups.ContainsKey("UnityProbeVolume") && layout.Textures.All(texture => texture.BindingName != "unity_ProbeVolumeSH")
                    : originalSpiSource && !reflection
                    ? layout.Textures.Count(texture => texture.BindingName == "unity_ProbeVolumeSH") == 1 && groups.ContainsKey("UnityProbeVolume")
                    : new[] { "unity_SpecCube0", "unity_SpecCube1", "unity_ProbeVolumeSH" }
                    .All(semantic => layout.Textures.Count(texture => texture.BindingName == semantic) == 1)
                    && groups.ContainsKey("UnityReflectionProbes") && groups.ContainsKey("UnityProbeVolume"),
                    "Structural Material current fragment needs its complete reflection and guarded proxy resource declarations");
            }
            return lighting;
        }

        private static void RequireStructuralMaterialFragmentMigrationBoundary(AssetTypeValueField original,
            AssetTypeValueField generated, Func<long, string> name, RuntimeBufferPlan lighting)
        {
            // Complete structural replay above authenticates the selected generated instructions,
            // including the SPS eye-to-input rewrite and camera relocation. This separate engine
            // migration uses source addresses only where their exact generated descriptors agree.
            var sourceGroups = Items(original, "m_ConstantBuffers").ToDictionary(group => name(Number(group, "m_NameIndex")), StringComparer.Ordinal);
            var generatedGroups = Items(generated, "m_ConstantBuffers").ToDictionary(group => name(Number(group, "m_NameIndex")), StringComparer.Ordinal);
            foreach (string sourceName in new[] { "$Globals", "UnityLighting", "UnityReflectionProbes", "UnityProbeVolume" })
            {
                var source = sourceGroups[sourceName];
                string targetName = sourceName == "UnityLighting" ? lighting.BindingName : sourceName;
                Require(generatedGroups.TryGetValue(targetName, out var target),
                    "Structural Material fragment changed a migration-owned native bank: " + sourceName);
                var expected = source.Clone();
                SetNumber(Field(expected, "m_NameIndex"), Number(target, "m_NameIndex"));
                RequirePreserved(expected.WriteToByteArray(false).SequenceEqual(target.WriteToByteArray(false)),
                    "Structural Material fragment changed migration-owned native fields: " + sourceName);
                var sourceBinding = Items(original, "m_ConstantBufferBindings").Single(binding => Number(binding, "m_NameIndex") == Number(source, "m_NameIndex")).Clone();
                var targetBinding = Items(generated, "m_ConstantBufferBindings").Single(binding => Number(binding, "m_NameIndex") == Number(target, "m_NameIndex"));
                SetNumber(Field(sourceBinding, "m_NameIndex"), Number(targetBinding, "m_NameIndex"));
                RequirePreserved(sourceBinding.WriteToByteArray(false).SequenceEqual(targetBinding.WriteToByteArray(false)),
                    "Structural Material fragment changed a migration-owned native register: " + sourceName);
            }
            foreach (string resources in new[] { "m_TextureParams", "m_Samplers" })
                RequirePreserved(Field(original, resources).WriteToByteArray(false).SequenceEqual(Field(generated, resources).WriteToByteArray(false)),
                    "Structural Material fragment changed its native/authored resource or sampler bindings");
        }

        internal static void RequireAuthoredField(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties, bool allowPackedVector,
            IReadOnlyList<OriginalSpsSourceTexture> textureArraySources = null)
        {
            bool transform = field.Semantic.EndsWith("_ST", StringComparison.Ordinal);
            bool texel = field.Semantic.EndsWith("_TexelSize", StringComparison.Ordinal);
            string semantic = transform ? field.Semantic.Substring(0, field.Semantic.Length - 3)
                : texel ? field.Semantic.Substring(0, field.Semantic.Length - 10) : field.Semantic;
            Require(properties.TryGetValue(semantic, out var property),
                "Structural Material globals field has no exact authored property: " + field.Semantic);
            long type = Number(property, "m_Type");
            long dimension = (transform || texel) && type == 4 ? Number(Field(property, "m_DefTexture"), "m_TexDim") : 0;
            // The existing texture property owns the generated scale/offset.
            // Require an exact selected-array resource as well as its declared property.
            const int texture2D = 2, texture2DArray = 5;
            bool verifiedArrayTransform = transform && dimension == texture2DArray && field.ByteOffset % 16 == 0
                && !properties.ContainsKey(field.Semantic) && textureArraySources != null
                && textureArraySources.Count(texture => texture.BindingName == semantic && texture.UnityDimension == texture2DArray) == 1;
            Require((transform || texel ? (dimension == texture2D || verifiedArrayTransform) && PlainVector(field, 4)
                : (type == 0 || type == 1) && PlainVector(field, 4)
                    || allowPackedVector && type == 1 && (PlainVector(field, 2) || PlainVector(field, 3))
                    || (type == 2 || type == 3) && PlainVector(field, 1)),
                "Structural Material authored field differs from its native property type: " + field.Semantic);
        }

        private static bool IsNativeCubemapHdr(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties,
            IReadOnlyList<OriginalSpsSourceTexture> textures) => IsNativeTextureHdr(field, properties, textures, false);

        internal static bool IsNativeTextureHdr(RuntimeBufferParameter field, Dictionary<string, AssetTypeValueField> properties,
            IReadOnlyList<OriginalSpsSourceTexture> textures, bool allowTexture2D)
        {
            string name = field.Semantic;
            if (!name.EndsWith(GeneratedTextureHdrSuffix, StringComparison.Ordinal) || properties.ContainsKey(name)) return false;
            string texture = name.Substring(0, name.Length - GeneratedTextureHdrSuffix.Length);
            long dimension = texture.Length != 0 && properties.TryGetValue(texture, out var property) && Number(property, "m_Type") == 4
                ? Number(Field(property, "m_DefTexture"), "m_TexDim") : -1;
            int matches = 0;
            for (int i = 0; i < textures.Count; ++i)
                if (textures[i].BindingName == texture && textures[i].UnityDimension == dimension) ++matches;
            Require(PlainVector(field, 4) && field.ByteOffset % 16 == 0 && matches == 1 &&
                (dimension == 4 || allowTexture2D && dimension == 2), allowTexture2D
                ? "HDR field has no exact authored texture in its selected stage: " + name
                : "Structural Material cubemap HDR field has no exact authored cube in its selected stage: " + name);
            return true;
        }

        private static bool PlainVector(RuntimeBufferParameter field, int components)
            => field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == components
                && field.MatrixRows == 0 && field.ArrayCount == 0;
        private static bool IsStructuralSh(string semantic)
            => new[] { "unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg", "unity_SHBb", "unity_SHC" }.Contains(semantic);
        private static bool SameStructuralField(RuntimeBufferParameter left, RuntimeBufferParameter right)
            => left.Semantic == right.Semantic && left.ByteOffset == right.ByteOffset && left.ComponentCount == right.ComponentCount
                && left.MatrixRows == right.MatrixRows && left.ArrayCount == right.ArrayCount && left.NumericType == right.NumericType;
    }
}
