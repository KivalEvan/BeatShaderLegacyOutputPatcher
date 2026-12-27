using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Current native Sprite inputs only. Original source buffer words and GPU delivery remain unqualified.
    internal sealed class PreviewNativeSpriteInputs
    {
        private sealed class TextureBinding
        {
            internal string Name;
            internal Texture Texture;
        }

        private readonly SpriteRenderer renderer;
        private readonly Material source;
        private readonly Shader shader;
        private readonly Sprite sprite;
        private readonly PreviewMonoShaderContract contract;
        private readonly Color color;
        private readonly bool flipX, flipY;
        private readonly SpriteDrawMode drawMode;
        private readonly Vector2 size;
        private readonly SpriteTileMode tileMode;
        private readonly float adaptiveThreshold;
        private readonly uint renderingLayerMask;
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), slotBlock = new MaterialPropertyBlock();
        private readonly string[] properties, constantBuffers;
        private readonly TextureBinding[] spriteTextures;
        private readonly Dictionary<PreviewMonoShaderContract.TextureInput, int> shaderDefaults = new Dictionary<PreviewMonoShaderContract.TextureInput, int>();
        private int validationFrame = -1;
        internal bool RetainsScalarNativeGlobals => contract.ScalarNativeSpriteInputs;

        internal PreviewNativeSpriteInputs(SpriteRenderer renderer, Material source, PreviewMonoShaderContract contract)
        {
            ValidateProfile(renderer);
            if (!source || !source.shader || !HasLayout(contract))
                throw new NotSupportedException("Native Sprite preview requires its exact converted non-instanced camera contract and canonical per-draw prefix.");
            this.renderer = renderer; this.source = source; shader = source.shader; sprite = renderer.sprite; this.contract = contract;
            color = renderer.color; flipX = renderer.flipX; flipY = renderer.flipY; drawMode = renderer.drawMode;
            size = renderer.size; tileMode = renderer.tileMode; adaptiveThreshold = renderer.adaptiveModeThreshold;
            renderingLayerMask = renderer.renderingLayerMask;
            if (contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name)))
                throw new NotSupportedException("Native Sprite per-draw fields cannot replace authored Material properties.");
            properties = contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                .Concat(contract.Buffers.SelectMany(buffer => buffer.Fields).Where(field => field.Name.EndsWith("_ST", StringComparison.Ordinal))
                    .Select(field => field.Name.Substring(0, field.Name.Length - 3)))
                .Concat(contract.Textures.Select(input => input.Name)).Concat(contract.StateProperties)
                .Distinct(StringComparer.Ordinal).ToArray();
            constantBuffers = contract.Buffers.Select(buffer => buffer.Name).Concat(contract.Report.RuntimeBufferPlans
                .Where(plan => contract.Buffers.Any(buffer => buffer.Name == plan.BindingName)).Select(plan => plan.SourceBufferName))
                .Distinct(StringComparer.Ordinal).ToArray();
            spriteTextures = contract.Textures.Where(input => input.Name == "_MainTex" || input.Name == "_AlphaTex")
                .Select(input =>
                {
                    RequireSpriteTextureDeclaration(shader, input);
                    var texture = input.Name == "_MainTex" ? sprite.texture : sprite.associatedAlphaSplitTexture;
                    if (input.Name == "_AlphaTex" && !texture && contract.NativeSpriteFeatures
                        && source.HasProperty(input.Name) && !source.GetTexture(input.Name)) return null;
                    RequireTexture(input, texture);
                    return new TextureBinding { Name = input.Name, Texture = texture };
                }).Where(binding => binding != null).ToArray();
            if (contract.NativeSpriteFeatures)
                foreach (var input in contract.Textures.Where(input => !spriteTextures.Any(binding => binding.Name == input.Name)
                    && source.HasProperty(input.Name) && !source.GetTexture(input.Name)))
                {
                    var indices = Enumerable.Range(0, shader.GetPropertyCount()).Where(index => shader.GetPropertyName(index) == input.Name).ToArray();
                    if (indices.Length != 1)
                        throw new NotSupportedException("Native Sprite shader defaults require one exact declared texture property: " + input.Name + ".");
                    shaderDefaults.Add(input, indices[0]);
                }
            ValidateFields();
            Validate();
        }

        internal static bool HasLayout(PreviewMonoShaderContract contract)
        {
            if (contract == null || !contract.HasNonInstancedViewer || contract.Capture != null || contract.Original2021DiagnosticView
                || contract.CurrentCameraViewport0Diagnostic || contract.NativeMaterialGlobalsDiagnostic && !contract.ScalarNativeSpriteInputs
                || contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                || !(contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || contract.IsSoleUntaggedPrimaryPass)
                || !contract.Channels.Contains(0) || contract.Channels.Any(channel => channel != 0 && channel != 3 && channel != 4
                    && !(channel == 1 && (contract.NativeSpriteFeatures || contract.ScalarNativeSpriteInputs)))) return false;
            var groups = contract.Buffers.Where(buffer => buffer.Name == "UnityPerDraw").ToArray();
            return groups.Length == 1 && !groups[0].DeferredOriginalInstancing
                && PreviewNativePerDrawPrefix.Matches(groups[0], 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                && !contract.Buffers.Where(buffer => buffer != groups[0]).SelectMany(buffer => buffer.Fields)
                    .Any(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams");
        }

        private static void ValidateProfile(SpriteRenderer renderer)
        {
            if (!renderer || !renderer.sprite || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>()
                || renderer.maskInteraction != SpriteMaskInteraction.None || renderer.spriteSortPoint != SpriteSortPoint.Center
                || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0
                || renderer.shadowCastingMode != ShadowCastingMode.Off || renderer.receiveShadows)
                throw new NotSupportedException("Native Sprite preview requires a real original Sprite without batching/LOD/mask/custom sorting/lightmaps/shadows; source settings remain unchanged.");
        }

        private void ValidateFields()
        {
            foreach (var buffer in contract.Buffers.Where(buffer => buffer.Name != "UnityPerDraw" && !buffer.DeferredOriginalInstancing
                && !SuppliesNativeBuffer(buffer) && !(RetainsScalarNativeGlobals && buffer.Name == "$Globals")))
                foreach (var field in buffer.Fields)
                {
                    if ((field.UnreadByProgram || field.UnconsumedVarying) && !source.HasProperty(field.Name)) continue;
                    if (IsCurrentCameraField(field))
                    {
                        if (source.HasProperty(field.Name))
                            throw new NotSupportedException("Native Sprite current-camera fields cannot replace an authored override: " + field.Name + ".");
                        continue;
                    }
                    bool authoredLight = (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0") && source.HasProperty(field.Name);
                    if ((buffer.Name.StartsWith("Unity", StringComparison.Ordinal) || buffer.Name.StartsWith("_ShaderConversion_", StringComparison.Ordinal)) && !authoredLight)
                        throw new NotSupportedException("Native Sprite preview has no consumed native field provider for " + buffer.Name + "/" + field.Name + ".");
                    string property = field.Name.EndsWith("_ST", StringComparison.Ordinal) ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                    if (!source.HasProperty(property) || field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0)
                        throw new NotSupportedException("Native Sprite preview has no exact current producer for " + buffer.Name + "/" + field.Name + ".");
                    var indices = Enumerable.Range(0, shader.GetPropertyCount()).Where(index => shader.GetPropertyName(index) == property).ToArray();
                    var type = indices.Length == 1 ? shader.GetPropertyType(indices[0]) : (ShaderPropertyType)(-1);
                    bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal) && field.Components == 4 && type == ShaderPropertyType.Texture;
                    bool scalar = field.Components == 1 && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range);
                    bool vector = field.Components >= 2 && field.Components <= 4 && (type == ShaderPropertyType.Vector || type == ShaderPropertyType.Color);
                    if (!transform && !scalar && !vector)
                        throw new NotSupportedException("Native Sprite authored property type differs from its compiled field: " + field.Name + ".");
                }
        }

        // Every name here has an existing explicit camera/frame uploader; unknown diagnostic fields are not zero-filled for Sprites.
        private static bool IsCurrentCameraField(PreviewMonoShaderContract.Field field)
        {
            if (field.Type != 0) return false;
            if (field.Name == "unity_StereoMatrixV" || field.Name == "unity_StereoMatrixVP")
                return field.Rows == 4 && field.Components == 4 && field.Count == 2 && field.ArraySize == 2;
            if (field.Name == "unity_StereoWorldSpaceCameraPos")
                return field.Rows == 0 && (field.Components == 3 || field.Components == 4) && field.Count == 2 && field.ArraySize == 2;
            if (field.Rows != 0 || field.Count != 1 || field.ArraySize != 0) return false;
            if (field.Name == "_WorldSpaceCameraPos") return field.Components == 3 || field.Components == 4;
            return field.Components == 4 && (field.Name == "_Time" || field.Name == "_SinTime" || field.Name == "_CosTime"
                || field.Name == "unity_DeltaTime" || field.Name == "_ProjectionParams" || field.Name == "_ScreenParams"
                || field.Name == "_ZBufferParams" || field.Name == "unity_OrthoParams");
        }

        private static void RequireSpriteTextureDeclaration(Shader shader, PreviewMonoShaderContract.TextureInput input)
        {
            var indices = Enumerable.Range(0, shader.GetPropertyCount()).Where(index => shader.GetPropertyName(index) == input.Name).ToArray();
            if (indices.Length != 1 || input.Dimension != 2 || shader.GetPropertyType(indices[0]) != ShaderPropertyType.Texture
                || shader.GetPropertyTextureDimension(indices[0]) != TextureDimension.Tex2D)
                throw new NotSupportedException("Native Sprite resource has no exact Texture2D declaration: " + input.Name + ".");
            // Validate pins the actual Sprite resource and preserves any effective native texture override.
        }

        private static void RequireTexture(PreviewMonoShaderContract.TextureInput input, Texture texture)
        {
            if (!texture || (int)texture.dimension != input.Dimension || texture.width <= 0 || texture.height <= 0)
                throw new NotSupportedException("Native Sprite preview requires the actual available resource for " + input.Name + "; no texture/default is manufactured.");
        }

        internal void Validate()
        {
            ValidateProfile(renderer);
            ValidateNativeSpriteBuffer(source);
            if (RetainsScalarNativeGlobals)
            {
                if (!contract.NativeRendererPropertyBlocks || contract.StoredNativeMaterialOwner == null
                    || contract.MaterialPassSelection == null || !contract.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("Scalar native Sprite inputs require their exact stored Material owner and complete selected native group.");
                contract.StoredNativeMaterialOwner.Validate();
                contract.MaterialPassSelection.Validate(source);
                contract.NativeMaterialColorCopy?.Validate();
            }
            if (contract.NativeSpriteFeatures)
            {
                if (contract.MaterialPassSelection == null || !contract.MaterialPassSelection.NativeSpriteFeatures
                    || !contract.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("Native Sprite inputs require their exact stored/native owner and lighting-disabled selector guard.");
                contract.MaterialPassSelection.Validate(source);
                contract.NativeMaterialColorCopy?.Validate();
            }
            if (!source || source.shader != shader || source.enableInstancing || renderer.sprite != sprite
                || !renderer.color.Equals(color) || renderer.flipX != flipX || renderer.flipY != flipY
                || renderer.drawMode != drawMode || renderer.size != size || renderer.tileMode != tileMode
                || renderer.adaptiveModeThreshold != adaptiveThreshold || renderer.renderingLayerMask != renderingLayerMask
                || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != source)
                throw new NotSupportedException("Native Sprite identity/resource/profile state changed; unregister and preserve the replacement.");
            foreach (string keyword in new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" })
            {
                var local = shader.keywordSpace.FindKeyword(keyword);
                if (source.IsKeywordEnabled(keyword) || local.isValid && local.isOverridable && Shader.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Native Sprite preview requires its original non-instanced source cohort; re-register after selector changes.");
            }
            renderer.GetPropertyBlock(rendererBlock); renderer.GetPropertyBlock(slotBlock, 0);
            var effective = slotBlock.isEmpty ? rendererBlock : slotBlock;
            foreach (var input in contract.Textures)
            {
                var binding = spriteTextures.SingleOrDefault(candidate => candidate.Name == input.Name);
                if (binding != null)
                {
                    var current = input.Name == "_MainTex" ? sprite.texture : sprite.associatedAlphaSplitTexture;
                    RequireTexture(input, current);
                    bool hasBlockTexture = effective.HasTexture(input.Name);
                    var blockTexture = hasBlockTexture ? effective.GetTexture(input.Name) : null;
                    var materialTexture = source.GetTexture(input.Name);
                    if (current != binding.Texture || hasBlockTexture && blockTexture != current
                        || !hasBlockTexture && materialTexture)
                        throw new NotSupportedException("Native Sprite texture ownership differs for " + input.Name
                            + ": Sprite=" + current.GetInstanceID() + ", bound=" + binding.Texture.GetInstanceID()
                            + ", nativeBlock=" + (hasBlockTexture ? (blockTexture ? blockTexture.GetInstanceID().ToString() : "null") : "absent")
                            + ", sourceMaterial=" + (materialTexture ? materialTexture.GetInstanceID().ToString() : "null")
                            + ". Re-register its exact ownership.");
                }
                else ValidateMaterialTexture(input);
            }
            foreach (string property in properties.Where(property => effective.HasProperty(property)))
                if (!IsNativeSpriteField(property) && !spriteTextures.Any(binding => binding.Name == property && effective.HasTexture(property) && effective.GetTexture(property) == binding.Texture))
                    throw new NotSupportedException("Native Sprite has an unsupported consumed property-block override: " + property + ". Original blocks remain untouched.");
            foreach (string buffer in constantBuffers)
                if (effective.HasConstantBuffer(buffer))
                    throw new NotSupportedException("Native Sprite has an unsupported consumed constant-buffer override: " + buffer + ". Original blocks remain untouched.");
            validationFrame = Time.frameCount;
        }

        internal void ApplyTo(Material copy)
        {
            Validate();
            if (!copy || copy == source || copy.shader != shader)
                throw new NotSupportedException("Native Sprite resources require the unique owned pass Material; source Material is never a binding target.");
            ValidateNativeSpriteBuffer(copy);
            foreach (var binding in spriteTextures) copy.SetTexture(binding.Name, binding.Texture);
            ValidateNullShaderDefaults(copy);
        }

        internal bool SuppliesTexture(PreviewMonoShaderContract.TextureInput input)
            => spriteTextures.Any(binding => binding.Name == input.Name);

        internal void ValidateDelivery(Material copy)
        {
            Validate();
            if (!copy || copy == source || copy.shader != shader || spriteTextures.Any(binding => copy.GetTexture(binding.Name) != binding.Texture))
                throw new NotSupportedException("Native Sprite owned resource bindings changed before submission.");
            ValidateNativeSpriteBuffer(copy);
            ValidateNullShaderDefaults(copy);
        }

        internal bool SuppliesNativeBuffer(PreviewMonoShaderContract.Buffer buffer)
            => contract.NativeSpriteRendererFields && buffer.Name == "UnityPerDrawSprite";

        private bool IsNativeSpriteField(string name)
            => contract.NativeSpriteRendererFields && !contract.StateProperties.Contains(name) && contract.Buffers.Where(SuppliesNativeBuffer).SelectMany(buffer => buffer.Fields).Any(field => field.Name == name);

        private void ValidateNativeSpriteBuffer(Material material)
        {
            if (contract.NativeSpriteRendererFields && (!material || !material.GetConstantBuffer("UnityPerDrawSprite").Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException("A Material constant-buffer override cannot replace the owned native Sprite renderer bank.");
            if (RetainsScalarNativeGlobals && (!material
                || !material.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || !material.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException("Scalar native Sprite inputs retain the complete Material group and engine-owned object prefix without constant-buffer overrides.");
        }

        private void ValidateNullShaderDefaults(Material copy)
        {
            foreach (var input in shaderDefaults.Keys)
                if (copy.GetTexture(input.Name))
                    throw new NotSupportedException("The owned Sprite copy must retain its exact null shader-default binding: " + input.Name + ".");
        }

        private void ValidateMaterialTexture(PreviewMonoShaderContract.TextureInput input)
        {
            if (!shaderDefaults.TryGetValue(input, out int propertyIndex))
            {
                RequireTexture(input, source.HasProperty(input.Name) ? source.GetTexture(input.Name) : null);
                return;
            }
            if (input.Name == "_AlphaTex" && sprite.associatedAlphaSplitTexture)
                throw new NotSupportedException("Native Sprite split-alpha resource appeared after retaining its null shader default; re-register its exact resource owner.");
            var owner = contract.NativeMaterialOwner(source);
            if (!owner.HasValue || !source.HasProperty(input.Name) || source.GetTexture(input.Name) || shader.GetPropertyName(propertyIndex) != input.Name)
                throw new NotSupportedException("Native Sprite retained shader-default assignment changed: " + input.Name + "; re-register its exact resource owner.");
            PreviewMonoBindings.RequireNativeShaderTextureDefaultForOwner(input, shader.GetPropertyType(propertyIndex),
                shader.GetPropertyTextureDimension(propertyIndex), shader.GetPropertyTextureDefaultName(propertyIndex), owner);
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["SpriteId"] = sprite ? sprite.GetInstanceID() : 0,
            ["SourceMaterialId"] = source ? source.GetInstanceID() : 0, ["ValidationFrame"] = validationFrame,
            ["ConsumedVertexChannels"] = contract.Channels,
            ["NativeShaderTextureDefaults"] = shaderDefaults.Keys.Select(input => new
            {
                input.Name, input.SerializedDefaultName, input.Dimension,
                StoredMaterialOwner = contract.NativeMaterialOwner(source),
                Policy = "Matching source/native declaration and live null source/copy bindings retained for the engine default"
            }).ToArray(),
            ["Color"] = new[] { color.r, color.g, color.b, color.a }, ["FlipX"] = flipX, ["FlipY"] = flipY,
            ["NativeSpriteTextures"] = spriteTextures.Select(binding => new
            {
                binding.Name, TextureId = binding.Texture ? binding.Texture.GetInstanceID() : 0,
                Producer = (slotBlock.isEmpty ? rendererBlock : slotBlock).HasTexture(binding.Name)
                    ? "matching effective native block" : "current Sprite resource with empty source Material texture"
            }).ToArray(),
            ["EffectiveBlockScope"] = slotBlock.isEmpty ? "wholeRenderer" : "materialSlot0",
            ["Policy"] = "Real Sprite geometry/color/flip and canonical native per-draw prefix; NORMAL is retained only by an exact lighting-disabled selector profile. Actual Sprite resources use a unique owned pass copy. A matching effective native texture block is retained; with no such override, the current Sprite supplies an otherwise empty Material texture input. Source slots/blocks/settings untouched; original native delivery remains unqualified.",
            ["NativeSpriteRendererBank"] = contract.NativeSpriteRendererFields ? "Engine-owned 32-byte UnityPerDrawSprite through original SpriteRenderer DrawRenderer; no private Color/Flip/external-alpha upload" : null,
            ["RetainedScalarNativeGlobals"] = RetainsScalarNativeGlobals,
            ["NativeGeneratedGeometryDeliveryVerified"] = false
        };
    }
}
