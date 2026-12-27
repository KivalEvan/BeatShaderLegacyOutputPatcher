using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private Cubemap nativeHdrCubemap;
        private Texture2D nativePanoramicTexture;
        private Texture2D nativeCaptureBrdf;
        private sealed class NativeTextureTexelSizeInput
        {
            internal string TextureName;
            internal Texture2D Texture;
            internal PreviewMonoShaderContract.TextureInput Default;
            internal PreviewMonoShaderContract.Field DefaultField;
            internal Shader DefaultCopyShader;
            internal int DefaultCopyPropertyIndex;
            internal PreviewStoredNativeMaterialOwner DefaultOwner;
            internal readonly HashSet<string> Buffers = new HashSet<string>(StringComparer.Ordinal);
            internal int Width, Height, UploadedFrame = -1;
            internal Vector4 Uploaded;
        }
        private void ValidateCaptureArrayDepthInput(PreviewMonoShaderContract.TextureInput input)
        {
            if (!diagnosticInputs || !HasCaptureArrayDepth || input.Name != "_CameraDepthTexture" || input.Dimension != 5
                || input.CurrentCaptureArrayDepth == null || !ReferenceEquals(input.CurrentCaptureArrayDepth.Report, contract.Report)
                || contract.Capture == null || !contract.NativeMaterialOwner(source).HasValue
                || input.CurrentCaptureArrayDepth.HasTexelSizeField && !contract.Capture.StoredUnexposedInputs.Contains(input.Name + "_TexelSize")
                || !IsUnexposedCaptureTexture(input))
                throw new NotSupportedException("Capture array depth requires its exact program/Shader artifact and stored/native Material owner without authored overrides.");
        }
        internal static void RequireCurrentDepthTexelSizeField(PreviewMonoShaderContract.Field field)
        {
            if (field.Name != "_CameraDepthTexture_TexelSize" || field.Type != 0 || field.Rows != 0 || field.Components != 4
                || field.Count != 1 || field.ArraySize != 0 || field.Offset % 16 != 0)
                throw new NotSupportedException("Current depth texel size requires its exact compiled Float32x4 field.");
        }
        internal static Vector4 CurrentDepthTexelSize(int width, int height, bool depthColorOriginsMatch)
        {
            if (width <= 1 || height <= 1 || !depthColorOriginsMatch)
                throw new NotSupportedException("Current depth texel size requires actual resolved dimensions and matching depth/color origins.");
            return new Vector4(1f / width, 1f / height, width, height);
        }

        private bool TryTexelSizeProperty(PreviewMonoShaderContract.Field field, out string textureName)
        {
            textureName = null;
            if (!field.Name.EndsWith("_TexelSize", StringComparison.Ordinal)) return false;
            textureName = field.Name.Substring(0, field.Name.Length - 10);
            if (field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.Components != 4 || !source.HasProperty(textureName)
                || shader.GetPropertyType(PropertyIndex(textureName)) != ShaderPropertyType.Texture)
                throw new NotSupportedException("Generated texel size has no exact authored texture input: " + field.Name + ".");
            return true;
        }

        internal static string NativeTextureTexelSizeName(PreviewMonoShaderContract.Field field, bool explicitlyDeclared)
        {
            if (explicitlyDeclared || !field.Name.EndsWith("_TexelSize", StringComparison.Ordinal)) return null;
            if (field.Name.Length == 10 || field.Type != 0 || field.Rows != 0 || field.Components != 4
                || field.Count != 1 || field.ArraySize != 0)
                throw new NotSupportedException("Generated native texel size requires its exact compiled Float32x4 field: " + field.Name + ".");
            return field.Name.Substring(0, field.Name.Length - 10);
        }
        internal static void RequireNativeTextureTexelSizeOwner(bool hasGeneratedVector, bool hasTextureProperty,
            ShaderPropertyType propertyType, TextureDimension declaredDimension, bool isTexture2D, TextureDimension textureDimension)
        {
            if (!hasGeneratedVector || !hasTextureProperty || propertyType != ShaderPropertyType.Texture
                || declaredDimension != TextureDimension.Tex2D || !isTexture2D || textureDimension != TextureDimension.Tex2D)
                throw new NotSupportedException("Generated native texel size requires its available native vector and exact ordinary Texture2D property assignment; null defaults, RenderTextures and other dimensions need separate providers.");
        }
        internal static void RequireNativeTextureTexelSizeDefault(PreviewMonoShaderContract.TextureInput input,
            PreviewMonoShaderContract.Field field, ShaderPropertyType nativeType, TextureDimension nativeDimension,
            string nativeDefaultName, bool hasGeneratedProperty, long? materialOwner)
        {
            if (input == null || !materialOwner.HasValue || input.StoredNullMaterialOwnerCandidates == null
                || !input.StoredNullMaterialOwnerCandidates.Contains(materialOwner.Value))
                throw new NotSupportedException("Generated native texel size requires its exact declared Texture2D default and stored-null Material owner.");
            RequireNativeGeneratedTexelSizeDefault(input, field, nativeType, nativeDimension, nativeDefaultName, hasGeneratedProperty);
        }
        private bool RegisterNativeTextureTexelSize(string bufferName, PreviewMonoShaderContract.Field field)
        {
            string textureName = NativeTextureTexelSizeName(field, NativeProperties.Contains(field.Name));
            if (textureName == null) return false;
            bool hasTexture = source.HasProperty(textureName) && NativeProperties.Contains(textureName);
            int index = hasTexture ? PropertyIndex(textureName) : -1;
            var texture = hasTexture ? source.GetTexture(textureName) : null;
            if (hasTexture && ReferenceEquals(texture, null))
            {
                if (contract.MaterialTextureDefaults == null || !contract.MaterialTextureDefaults.TryGetValue(textureName, out var input))
                    throw new NotSupportedException("Generated native texel size has no qualified declared Texture2D default: " + textureName + ".");
                var owner = contract.NativeTextureTexelSizeDefaultOwner(source, input);
                RequireNativeTextureTexelSizeDefault(input, field, shader.GetPropertyType(index), shader.GetPropertyTextureDimension(index),
                    shader.GetPropertyTextureDefaultName(index), source.HasProperty(field.Name), owner.Fields.Owner);
                if (!nativeTextureTexelSizes.TryGetValue(field.Name, out var registered))
                {
                    registered = new NativeTextureTexelSizeInput { TextureName = textureName, Default = input,
                        DefaultField = field, DefaultOwner = owner, DefaultCopyShader = Copy.shader,
                        DefaultCopyPropertyIndex = new PreviewNativeShaderPropertyLookup(Copy.shader).GetIndex(textureName) };
                    ValidateNativeTextureTexelSizeDefault(field.Name, registered);
                    nativeTextureTexelSizes.Add(field.Name, registered);
                }
                registered.Buffers.Add(bufferName);
                materialInputSources[field.Name] = "Exact native Material.GetVector words for its authenticated declared Texture2D default; null resource retained, no dimensions or vector values inferred";
                return true;
            }
            RequireNativeTextureTexelSizeOwner(source.HasProperty(field.Name), hasTexture,
                hasTexture ? shader.GetPropertyType(index) : (ShaderPropertyType)(-1),
                hasTexture ? shader.GetPropertyTextureDimension(index) : TextureDimension.Unknown,
                texture is Texture2D, texture ? texture.dimension : TextureDimension.Unknown);
            if (!texture || texture.width <= 0 || texture.height <= 0)
                throw new NotSupportedException("Generated native texel size requires its live positive-size Texture2D assignment: " + textureName + ".");
            if (!nativeTextureTexelSizes.ContainsKey(field.Name))
                nativeTextureTexelSizes.Add(field.Name, new NativeTextureTexelSizeInput { TextureName = textureName,
                    Texture = (Texture2D)texture, Width = texture.width, Height = texture.height });
            nativeTextureTexelSizes[field.Name].Buffers.Add(bufferName);
            materialInputSources[field.Name] = "Exact native Material.GetVector words for the declared Texture2D's generated input; no dimensions, Y sign or explicit vector values reconstructed";
            return true;
        }
        private Vector4 ReadNativeTextureTexelSize(string fieldName, NativeTextureTexelSizeInput input)
        {
            if (!source || source.shader != shader || !source.HasProperty(fieldName))
                throw new NotSupportedException("Generated native texel-size Material or Shader identity changed: " + fieldName + ".");
            if (input.Default != null) ValidateNativeTextureTexelSizeDefault(fieldName, input);
            else if (!input.Texture || source.GetTexture(input.TextureName) != input.Texture || input.Texture.dimension != TextureDimension.Tex2D
                || input.Texture.width != input.Width || input.Texture.height != input.Height
                || Copy && Copy.GetTexture(input.TextureName) != input.Texture)
                throw new NotSupportedException("Generated native texel-size Texture2D identity or dimensions changed; re-register its exact inputs: " + fieldName + ".");
            foreach (string buffer in input.Buffers)
                if (!source.GetConstantBuffer(buffer).Equals(default(GraphicsBufferHandle))
                    || input.DefaultOwner != null && !input.DefaultOwner.Original.GetConstantBuffer(buffer).Equals(default(GraphicsBufferHandle))
                    || contract.NativeMaterialColorCopy != null
                        && !contract.NativeMaterialColorCopy.Original.GetConstantBuffer(buffer).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Generated native texel size cannot replace an authored constant-buffer override: " + buffer + ".");
            // Unity can retain explicitly supplied words, including after Texture2D.Reinitialize.
            // Reading its vector preserves those words instead of rebuilding a size or Y sign.
            var value = source.GetVector(fieldName);
            if (input.Default != null && !ReferenceEquals(source, input.DefaultOwner.Original))
                ValidateNativeTextureTexelSizeDefaultWords(fieldName, input.DefaultOwner.Original, value);
            return value;
        }

        private static void ValidateNativeTextureTexelSizeDefaultWords(string fieldName, Material original, Vector4 value)
        {
            if (!SameWords(original.GetVector(fieldName), value))
                throw new NotSupportedException("The checked Material copy changed its generated texel-size words beyond its declared color override: " + fieldName + ".");
        }

        private void ValidateNativeTextureTexelSizeDefault(string fieldName, NativeTextureTexelSizeInput input)
        {
            if (!source || source.shader != shader || !source.HasProperty(input.TextureName) || !source.HasProperty(fieldName)
                || !Copy || !input.DefaultCopyShader || Copy.shader != input.DefaultCopyShader
                || !Copy.HasProperty(input.TextureName) || !Copy.HasProperty(fieldName))
                throw new NotSupportedException("Generated native texel-size default lost its source or copied Material/Shader property identity: " + fieldName + ".");
            int index = PropertyIndex(input.TextureName);
            RequireNativeTextureTexelSizeDefault(input.Default, input.DefaultField,
                shader.GetPropertyType(index), shader.GetPropertyTextureDimension(index), shader.GetPropertyTextureDefaultName(index),
                source.HasProperty(fieldName), input.DefaultOwner.Fields.Owner);
            int copyIndex = input.DefaultCopyPropertyIndex;
            RequireNativeTextureTexelSizeDefault(input.Default, input.DefaultField,
                input.DefaultCopyShader.GetPropertyType(copyIndex), input.DefaultCopyShader.GetPropertyTextureDimension(copyIndex),
                input.DefaultCopyShader.GetPropertyTextureDefaultName(copyIndex), Copy.HasProperty(fieldName), input.DefaultOwner.Fields.Owner);
            if (!ReferenceEquals(contract.NativeTextureTexelSizeDefaultOwner(source, input.Default), input.DefaultOwner)
                || !ReferenceEquals(source.GetTexture(input.TextureName), null)
                || !ReferenceEquals(input.DefaultOwner.Original.GetTexture(input.TextureName), null)
                || !ReferenceEquals(Copy.GetTexture(input.TextureName), null))
                throw new NotSupportedException("Generated native texel-size default, Material owner or managed-null assignment changed: " + fieldName + ".");
        }

        internal static void RequireNativeGeneratedTexelSizeDefault(PreviewMonoShaderContract.TextureInput input, PreviewMonoShaderContract.Field field,
            ShaderPropertyType nativeType, TextureDimension nativeDimension, string nativeDefaultName, bool hasGeneratedProperty)
        {
            if (field.Name != input.Name + "_TexelSize" || field.Type != 0 || field.Rows != 0 || field.Components != 4
                || field.Count != 1 || field.ArraySize != 0 || !hasGeneratedProperty
                || input.Dimension != 2 || !MatchesNativeShaderTextureDefault(input, nativeType, nativeDimension, nativeDefaultName))
                throw new NotSupportedException("Null-authored texel size has no exact available native generated-property/default contract: " + field.Name + ".");
        }
        internal static void RequireNativeTexelSizeVector(Vector4 value)
        {
            for (int lane = 0; lane < 4; lane++)
                if (float.IsNaN(value[lane]) || float.IsInfinity(value[lane]) || value[lane] <= 0)
                    throw new NotSupportedException("The native generated texel-size getter has no finite positive vector; no dimensions or default words are supplied.");
        }
        private Vector4 ReadNativeGeneratedTexelSize(string fieldName)
        {
            var input = nativeTexelSizeDefaults[fieldName];
            if (source.GetTexture(input.Name))
                throw new NotSupportedException("A null-authored native texel-size assignment changed; re-register the exact current texture inputs: " + input.Name + ".");
            var value = source.GetVector(fieldName);
            RequireNativeTexelSizeVector(value);
            if (nativeTexelSizeRegistrationWords.TryGetValue(fieldName, out var registered) && !SameWords(value, registered))
                throw new NotSupportedException("Native null-default texel-size words changed; re-register the exact current native inputs: " + fieldName + ".");
            return value;
        }

        private static void ValidateBorrowedTexture(PreviewMonoShaderContract.TextureInput input, Texture texture)
        {
            if (input.Dimension != 2 && input.Dimension != 3 && input.Dimension != 4 && input.Dimension != 5 && input.Dimension != 6)
                throw new NotSupportedException("Current native global texture has an unsupported compiled dimension: " + input.Name + ".");
            if (texture && (int)texture.dimension != input.Dimension)
                throw new NotSupportedException("Current native global texture dimension differs from exact compiled input: " + input.Name + ".");
        }
        private void ValidateAuthoredTexture(PreviewMonoShaderContract.TextureInput input, Texture texture)
        {
            if (texture && (int)texture.dimension != input.Dimension)
                throw new NotSupportedException("Authored texture dimension differs from exact converted metadata: " + input.Name);
            if (!contract.Original2021DiagnosticView && !contract.NativeSpriteFeatures) return;
            if (texture) { nativeShaderTextureDefaults.Remove(input.Name); return; }
            if (!diagnosticInputs) throw new NotSupportedException(contract.NativeSpriteFeatures
                ? "Native Sprite shader texture defaults require explicit diagnostic inputs."
                : "Native shader texture defaults require the explicit Original-2021 diagnostic profile.");
            int index = PropertyIndex(input.Name);
            RequireNativeShaderTextureDefaultForOwner(input, shader.GetPropertyType(index), shader.GetPropertyTextureDimension(index),
                shader.GetPropertyTextureDefaultName(index), contract.NativeMaterialOwner(source));
            nativeShaderTextureDefaults[input.Name] = input.SerializedDefaultName;
            // Keep the copied null Material property. The engine supplies its declared default;
            // no default pixels or source GPU resource delivery are reconstructed here.
        }

        internal static void RequireNativeShaderTextureDefault(PreviewMonoShaderContract.TextureInput input,
            ShaderPropertyType nativeType, TextureDimension nativeDimension, string nativeDefaultName)
            => RequireNativeShaderTextureDefaultForOwner(input, nativeType, nativeDimension, nativeDefaultName, null);

        internal static void RequireNativeShaderTextureDefaultForOwner(PreviewMonoShaderContract.TextureInput input,
            ShaderPropertyType nativeType, TextureDimension nativeDimension, string nativeDefaultName, long? materialOwner)
        {
            // Callers already require a live null Material slot. Unity applies this
            // declared default regardless of other Materials' stored assignments.
            if (!MatchesNativeShaderTextureDefault(input, nativeType, nativeDimension, nativeDefaultName))
                throw new NotSupportedException("Missing authored texture has no matching native Shader default contract: " + input.Name
                    + "; owner=" + (materialOwner?.ToString() ?? "native owner unavailable")
                    + ", serialized type/dimension/default=" + input.SerializedPropertyType + "/" + input.SerializedDefaultDimension + "/'" + input.SerializedDefaultName
                    + "', compiled dimension=" + input.Dimension + ", native type/dimension/default=" + nativeType + "/" + nativeDimension + "/'" + nativeDefaultName + "'.");
        }

        private static bool MatchesNativeShaderTextureDefault(PreviewMonoShaderContract.TextureInput input,
            ShaderPropertyType nativeType, TextureDimension nativeDimension, string nativeDefaultName)
        {
            if (input.SerializedPropertyType != 4 || input.Dimension < 2 || input.Dimension > 6
                || input.SerializedDefaultDimension != input.Dimension || nativeType != ShaderPropertyType.Texture
                || (int)nativeDimension != input.Dimension || input.SerializedDefaultName == null || nativeDefaultName == null)
                return false;
            if (input.Dimension != 2)
                return string.Equals(input.SerializedDefaultName, nativeDefaultName, StringComparison.Ordinal);
            // ShaderLab maps empty and unrecognized 2D default tokens to gray.
            // The copied null property lets Unity provide its own resource and dimensions.
            string EffectiveDefault(string name) => name == "white" || name == "black" || name == "bump" || name == "red" ? name : "gray";
            return EffectiveDefault(input.SerializedDefaultName) == EffectiveDefault(nativeDefaultName);
        }

        private bool IsUnexposedCaptureTexture(PreviewMonoShaderContract.TextureInput input)
        {
            if (contract.Capture == null || !contract.Capture.OriginallyUnexposedInputs.Contains(input.Name)) return false;
            if (!contract.Capture.StoredUnexposedInputs.Contains(input.Name)
                || !contract.Capture.OriginallyUnexposedTextureDimensions.TryGetValue(input.Name, out var dimension) || dimension != input.Dimension)
                throw new NotSupportedException("Private capture input has no exact stored-owner absence and dimension proof: " + input.Name + ".");
            // The original tree and its stored Materials prove absence. The private derivative
            // may expose that same typed resource solely for owned DrawRenderer delivery.
            if (preparedMonoCaptureSlot != null)
            {
                ValidatePreparedMonoCaptureProperty(input.Name, input.Dimension);
                return true;
            }
            if (contract.PreparedNamedCaptureSlot != null)
            {
                ValidatePreparedCaptureProperty(input.Name, input.Dimension);
                return true;
            }
            if (source.HasProperty(input.Name))
            {
                int index = PropertyIndex(input.Name);
                if (shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || (int)shader.GetPropertyTextureDimension(index) != input.Dimension)
                    throw new NotSupportedException("Private capture input differs from the original compiled texture dimension: " + input.Name + ".");
                if (source.GetTexture(input.Name))
                    throw new NotSupportedException("A private capture input gained a native source Material assignment: " + input.Name + "; re-establish its original provider.");
            }
            else if (nativeParticleCameraPassDraw || nativeRendererCaptureDraw || MaterialInputProfile)
                throw new NotSupportedException("The native capture route requires its audited private texture property: " + input.Name + ".");
            return true;
        }

        private void RequireCaptureMaterialOwner(string input)
        {
            if (!RequiresStructuralValidation) return;
            if (contract.Capture != null && !contract.NativeMaterialOwner(source).HasValue)
                throw new NotSupportedException("Current capture global input requires this exact stored local Material owner: " + input + "; external or unresolved owner proof is unavailable.");
        }

        private bool IsStoredCaptureGlobal(string name)
        {
            if (contract.Capture == null || !contract.Capture.StoredUnexposedInputs.Contains(name)) return false;
            RequireCaptureMaterialOwner(name);
            // HasProperty can include implicit engine values that GetPropertyCount omits.
            // Original stored absence and exact native ownership select the global provider;
            // a newly exposed ShaderLab property must never be mistaken for that implicit input.
            if (RequiresStructuralValidation && NativeProperties.Contains(name))
                throw new NotSupportedException("A stored unexposed capture value became a native Shader property: " + name + ".");
            return true;
        }

        private void ValidateTexture(PreviewMonoShaderContract.TextureInput input)
        {
            if (contract.IsDisabledStaticVolume(input)) return;
            if (contract.PreparedCurrentProbe?.SkipsDisabledVolume(input) == true)
            { contract.PreparedCurrentProbe.Validate(contract); return; }
            if (contract.PreparedNamedCaptureReflection?.Supplies(input) == true)
            { contract.PreparedNamedCaptureReflection.Validate(Copy); return; }
            if (contract.CurrentUrpForward?.UsesNativeAudio == true && input.Name == "_AudioTexture")
            {
                RequireCurrentAudioTexture();
                return;
            }
            if (contract.CurrentUrpForward != null && (input.Name == "unity_SpecCube0" || input.Name == "unity_SpecCube1"
                || input.Name == "unity_ProbeVolumeSH" || input.Name == "_ScreenSpaceShadowmapTexture"))
            { contract.CurrentUrpForward.Validate(contract, Copy); return; }
            if (staticSceneCube != null || currentSceneReflectionInputs?.Supplies(input) == true || contract.SourceControlTextureUnread(input)) return;
            if (contract.NativeReflection != null && (input.Name == "unity_SpecCube0" || input.Name == "unity_SpecCube1"))
            {
                contract.NativeReflection.Validate(contract, Copy);
                return; // The actual native RendererList owns both original Cube bindings and sampler precedence.
            }
            if (contract.CurrentBloomFog && input.Name == PreviewMonoShaderContract.BloomTextureName)
            {
                if (input.Dimension != 2 || source.HasProperty(input.Name))
                    throw new NotSupportedException("Current bloom requires its unexposed original Texture2D binding.");
                return;
            }
            if (nativeSpriteInputs?.SuppliesTexture(input) == true) return;
            if (input.CurrentCaptureArrayDepth != null) { ValidateCaptureArrayDepthInput(input); return; }
            if (input.UsesCurrentCameraArrayDepth)
            {
                if (!diagnosticInputs || !(contract.Original2021DiagnosticView || legacyNativeParticleArrayDepth || legacyStaticArrayDepth || currentMonoLineArrayDepth || staticCameraDepth)
                    || input.Name != "_CameraDepthTexture" || input.Dimension != 5 || source.HasProperty(input.Name))
                    throw new NotSupportedException("Current camera array depth requires its exact unexposed original source contract.");
                return;
            }
            if (contract.Capture != null && input.Name == contract.Capture.TextureName)
            {
                if (!diagnosticInputs || input.Dimension != 2 && input.Dimension != 5
                    || input.Dimension != contract.Capture.TextureDimension || !IsUnexposedCaptureTexture(input))
                    throw new NotSupportedException("Camera capture requires an unowned global Texture2D input without authored property override.");
                return;
            }
            if (input.OptionalNativeGlobal)
            {
                if (PrepareOptionalAudio(input)) return;
                ValidateOptionalNativeGlobalTextureOwner(input);
                ValidateBorrowedTexture(input, Shader.GetGlobalTexture(input.Name));
                materialInputSources[input.Name] = "Current native Shader.GetGlobalTexture, including native absence; original producer/pixels unfulfilled";
                return;
            }
            bool unexposedCapture = IsUnexposedCaptureTexture(input);
            if (source.HasProperty(input.Name) && !unexposedCapture)
            {
                var texture = source.GetTexture(input.Name);
                if (contract.Capture != null && input.Name == "unity_NHxRoughness"
                    && (!texture || texture.dimension != TextureDimension.Tex2D || input.Dimension != 2))
                    throw new NotSupportedException("An authored BRDF override must supply its actual Texture2D; no replacement is allowed.");
                ValidateAuthoredTexture(input, texture);
                return;
            }
            if (contract.Capture != null && input.Name == "unity_NHxRoughness")
            {
                if (input.Dimension != 2) throw new NotSupportedException("The declared BRDF resource must remain Texture2D.");
                nativeCaptureBrdf = PreviewNativeCaptureBrdf.Borrow();
                return;
            }
            if (RequiresCurrentSpsDepth && diagnosticInputs && input.Name == "_CameraDepthTexture" && input.Dimension == 2)
                return; // The existing per-draw service borrows the real current frame depth.
            if (contract.Capture != null && !MaterialInputProfile)
                throw new NotSupportedException("Current capture has no actual provider for texture " + input.Name + "; no diagnostic replacement is supplied.");
            if (MaterialInputProfile && !(RequiresCurrentSpsDepth && input.Name == "_CameraDepthTexture"))
            {
                if (!contract.MaterialPassSelection.UnexposedInputs.Contains(input.Name)) throw new NotSupportedException("No exact stored-material absence proof exists for current global texture " + input.Name + ".");
                // Preserve native absence so the original program can select its missing-texture path.
                ValidateBorrowedTexture(input, Shader.GetGlobalTexture(input.Name));
                materialInputSources[input.Name] = "Current native Shader.GetGlobalTexture, including native absence; original producer/pixels unfulfilled";
                return;
            }
            if (contract.Original2021DiagnosticView)
                throw new NotSupportedException("Original-2021 diagnostic preview requires the exact authored material texture " + input.Name + "; no native resource substitute is supplied.");
            if ((input.Name == "unity_Lightmap" || input.Name == "unity_LightmapInd") && input.Dimension == 2
                && input.RequiredKeywords.Contains("LIGHTMAP_ON") && !Copy.IsKeywordEnabled("LIGHTMAP_ON") && !Shader.IsKeywordEnabled("LIGHTMAP_ON"))
            {
                inactiveLightmapTextures.Add(input); return;
            }
            if (contract.OriginalSpsView && diagnosticInputs && input.Name == "_CameraDepthTexture" && input.Dimension == 2)
                return; // Borrow the actual single-view frame depth during execution; never create a substitute.
            // Every stored SPI program declaring this texture requires SHADOWS_SCREEN. Keep that variant unavailable without inventing shadow data.
            if (input.Name == "_ShadowMapTexture" && input.RequiredKeywords.Contains("SHADOWS_SCREEN")
                && !Copy.IsKeywordEnabled("SHADOWS_SCREEN") && !Shader.IsKeywordEnabled("SHADOWS_SCREEN"))
            {
                inactiveShadowTextures.Add(input); return;
            }
            if (!diagnosticInputs) throw new NotSupportedException("A native texture provider or explicit diagnostic input is required for " + input.Name + ".");
            Texture control;
            if ((input.Name == "unity_SpecCube0" || input.Name == "unity_SpecCube1") && input.Dimension == 4)
            {
                var cube = new Cubemap(2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, name = "Controlled preview " + input.Name };
                controlledTextures.Add(input.Name, cube);
                for (int face = 0; face < 6; face++) cube.SetPixels(Enumerable.Repeat(new Color(0.15f + face * 0.03f, 0.18f, 0.22f, 1), 4).ToArray(), (CubemapFace)face);
                cube.Apply(false, true); control = cube;
            }
            else if (input.Name == "unity_ProbeVolumeSH" && input.Dimension == 3)
            {
                var volume = new Texture3D(8, 4, 4, TextureFormat.RGBAHalf, false) { hideFlags = HideFlags.HideAndDontSave, name = "Controlled preview LPPV", wrapMode = TextureWrapMode.Clamp };
                controlledTextures.Add(input.Name, volume);
                var values = new Color[128];
                for (int i = 0; i < values.Length; i++) values[i] = i % 8 < 6 ? new Color(0, 0, 0, 0.7f) : Color.white;
                volume.SetPixels(values); volume.Apply(false, true); control = volume;
            }
            else throw new NotSupportedException("The controlled preview has no provider for native texture " + input.Name + "; capture/depth/game resource inputs remain unsupported.");
            Copy.SetTexture(input.Name, control);
        }

        private void ValidateOptionalNativeGlobalTextureOwner(PreviewMonoShaderContract.TextureInput input)
        {
            var owner = contract.NativeMaterialOwner(source);
            if (!diagnosticInputs || !input.OptionalNativeGlobal || input.Name != "_AudioTexture" || input.Dimension != 2
                || contract.Capture != null || input.UsesCurrentCameraArrayDepth || input.CurrentCaptureArrayDepth != null
                || !owner.HasValue || contract.OptionalNativeGlobalMaterialOwners == null
                || !contract.OptionalNativeGlobalMaterialOwners.Contains(owner.Value)
                || source.HasProperty(input.Name) || NativeProperties.Contains(input.Name))
                throw new NotSupportedException("Optional native global texture lost its exact unexposed Material owner: " + input.Name + ".");
        }

    }
}
