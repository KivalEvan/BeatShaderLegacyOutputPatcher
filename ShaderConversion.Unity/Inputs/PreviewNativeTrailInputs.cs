using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // The original TrailRenderer owns its history and generated vertex values; this owner never bakes or replaces them.
    internal sealed class PreviewNativeTrailInputs
    {
        private struct ProfileState
        {
            internal bool StaticBatch, StaticObject, LodGroup, SortingGroup, ReceiveShadows;
            internal int SortingLayer, SortingOrder, Priority, Lightmap, RealtimeLightmap;
            internal ShadowCastingMode Shadows;
            internal LightProbeUsage LightProbes;
            internal ReflectionProbeUsage ReflectionProbes;
            internal uint RenderingLayer;
        }

        private sealed class RecipeState
        {
            internal bool LightingData, AutoDestruct, Emitting;
            internal LineAlignment Alignment;
            internal LineTextureMode TextureMode;
            internal Vector2 TextureScale;
            internal float Width, ShadowBias, Time, MinimumVertexDistance;
            internal int Corners, Caps;
            internal Keyframe[] WidthKeys;
            internal WrapMode PreWrap, PostWrap;
            internal GradientMode GradientMode;
            internal GradientColorKey[] Colors;
            internal GradientAlphaKey[] Alphas;
        }

        private readonly TrailRenderer renderer;
        private readonly Material source;
        private readonly Shader shader;
        private readonly PreviewMonoShaderContract contract;
        private readonly ProfileState profile;
        private readonly RecipeState recipe;
        private readonly PreviewNativeShaderPropertyLookup nativeProperties;
        private readonly Dictionary<string, Texture> textures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly Dictionary<PreviewMonoShaderContract.TextureInput, int> shaderDefaults = new Dictionary<PreviewMonoShaderContract.TextureInput, int>();
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), slotBlock = new MaterialPropertyBlock();
        private readonly string[] properties, constantBuffers;
        private int validationFrame = -1, observedPositionCount;

        internal PreviewNativeTrailInputs(TrailRenderer renderer, Material source, PreviewMonoShaderContract contract)
        {
            if (!renderer || !source || !source.shader || !HasLayout(contract))
                throw new NotSupportedException("Native trail preview requires its exact noncapture vertex-input inheritance certificate and canonical engine-owned matrix prefix.");
            this.renderer = renderer; this.source = source; shader = source.shader; this.contract = contract;
            profile = ReadProfile(renderer);
            if (!HasProfile(profile))
                throw new NotSupportedException("Native trail preview cannot preserve batching, LOD/sorting groups, lightmaps or ShadowsOnly draw conditions.");
            recipe = ReadRecipe(renderer);
            nativeProperties = new PreviewNativeShaderPropertyLookup(shader);
            var names = PreviewParticlePropertyBlockGuard.InputNames.Read(contract);
            properties = names.Properties; constantBuffers = names.ConstantBuffers;
            ValidateFields();
            foreach (var input in contract.Textures)
            {
                if (!source.HasProperty(input.Name))
                    throw new NotSupportedException("Native trail resource has no authored Material owner: " + input.Name + ".");
                int index = nativeProperties.GetIndex(input.Name);
                var texture = source.GetTexture(input.Name);
                if (!HasTextureDimension(input.Dimension) || shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || (int)shader.GetPropertyTextureDimension(index) != input.Dimension
                    || texture && (int)texture.dimension != input.Dimension)
                    throw new NotSupportedException("Native trail preview requires its declared texture dimension: " + input.Name + ".");
                if (texture) textures.Add(input.Name, texture);
                else { ValidateShaderDefault(input, index); shaderDefaults.Add(input, index); }
            }
            Validate();
        }

        internal static bool HasLayout(PreviewMonoShaderContract contract)
            => HasLayoutCore(contract, requireInheritance: true);

        // Parsed defaults are metadata only; native registration still needs its ABI certificate.
        internal static bool HasLayoutWithoutInheritance(PreviewMonoShaderContract contract)
            => HasLayoutCore(contract, requireInheritance: false);

        private static bool HasLayoutCore(PreviewMonoShaderContract contract, bool requireInheritance)
            => contract != null && (!requireInheritance || contract.NativeVertexInputInheritance?.Matches(contract) == true)
                && contract.HasNonInstancedViewer && contract.Capture == null && !contract.OriginalSpsView
                && !contract.Original2021DiagnosticView && !contract.CurrentCameraViewport0Diagnostic
                && !contract.NativeMaterialGlobalsDiagnostic && !contract.RequiresNativeGlobalArrayProvider
                && contract.Channels.Contains(0)
                && (contract.LightMode.Length == 0 || contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || contract.LightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                && !contract.Textures.Any(input => !HasTextureDimension(input.Dimension) || input.Name == "_CameraDepthTexture")
                && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing)
                && !contract.RequiredViewerKeywords.Any(IsInstancingKeyword)
                && PreviewMonoBindings.NativeStaticPrefix(contract)
                && contract.Buffers.Where(buffer => buffer.Name != "UnityPerDraw").All(HasInputLayout);

        private static bool HasTextureDimension(int dimension) => dimension == 2 || dimension == 4;

        private static bool HasInputLayout(PreviewMonoShaderContract.Buffer buffer)
        {
            if (HasUnreadEyeIndexLayout(buffer)) return true;
            if (buffer.Name == "UnityStereoViewBuffer")
                return buffer.Bytes == 1056 && buffer.Fields.All(field => IsMatrix(field, "unity_StereoMatrixVP", 512, 2)
                    || field.Name == "unity_StereoWorldSpaceCameraPos" && field.Offset == 1024 && field.Type == 0
                        && field.Rows == 0 && field.Components == 3 && field.Count == 2 && field.ArraySize == 2);
            if (buffer.Name == "UnityPerFrame")
                return buffer.Bytes == 368 && buffer.Fields.All(field => IsMatrix(field, "unity_MatrixVP", 272, 1));
            if (buffer.Name == "UnityPerCamera")
                return (buffer.Bytes == 128 || buffer.Bytes == 144) && buffer.Fields.All(field => CurrentVector(field)
                    && PreviewMonoBindings.IsCurrentInput(field.Name));
            return buffer.Fields.All(field => field.Type == 0 && field.Rows == 0
                && field.Components >= 1 && field.Components <= 4 && field.Count == 1 && field.ArraySize == 0);
        }

        private static bool IsMatrix(PreviewMonoShaderContract.Field field, string name, int offset, int count)
            => field.Name == name && field.Offset == offset && field.Type == 0 && field.Rows == 4
                && field.Components == 4 && field.Count == count && field.ArraySize == (count == 1 ? 0 : count);

        private static bool CurrentVector(PreviewMonoShaderContract.Field field)
            => field.Type == 0 && field.Rows == 0 && field.Components >= 1 && field.Components <= 4
                && field.Count == 1 && field.ArraySize == 0;

        private static bool HasUnreadEyeIndexLayout(PreviewMonoShaderContract.Buffer buffer)
            => buffer.Name == "UnityStereoEyeIndex" && buffer.Bytes == 16 && buffer.Fields.Length == 1
                && buffer.Fields.All(field => field.Name == "unity_StereoEyeIndex" && field.Offset == 0
                    && field.Type == 1 && field.Rows == 0 && field.Components == 1 && field.Count == 1
                    && field.ArraySize == 0 && field.UnreadByProgram);

        private static bool HasProfile(ProfileState state)
            => !state.StaticBatch && !state.StaticObject && !state.LodGroup && !state.SortingGroup
                && state.Priority == 0 && state.Lightmap < 0 && state.RealtimeLightmap < 0
                && state.Shadows != ShadowCastingMode.ShadowsOnly;

        private static ProfileState ReadProfile(TrailRenderer trail) => new ProfileState
        {
            StaticBatch = trail.isPartOfStaticBatch, StaticObject = trail.gameObject.isStatic,
            LodGroup = trail.GetComponentInParent<LODGroup>(), SortingGroup = trail.GetComponentInParent<SortingGroup>(),
            SortingLayer = trail.sortingLayerID, SortingOrder = trail.sortingOrder, Priority = trail.rendererPriority,
            Lightmap = trail.lightmapIndex, RealtimeLightmap = trail.realtimeLightmapIndex,
            Shadows = trail.shadowCastingMode, ReceiveShadows = trail.receiveShadows,
            LightProbes = trail.lightProbeUsage, ReflectionProbes = trail.reflectionProbeUsage, RenderingLayer = trail.renderingLayerMask
        };

        private static RecipeState ReadRecipe(TrailRenderer trail)
        {
            var width = trail.widthCurve; var gradient = trail.colorGradient;
            return new RecipeState
            {
                Alignment = trail.alignment, TextureMode = trail.textureMode, TextureScale = trail.textureScale,
                LightingData = trail.generateLightingData, Width = trail.widthMultiplier, ShadowBias = trail.shadowBias,
                Time = trail.time, MinimumVertexDistance = trail.minVertexDistance, AutoDestruct = trail.autodestruct,
                Emitting = trail.emitting, Corners = trail.numCornerVertices, Caps = trail.numCapVertices,
                WidthKeys = width.keys, PreWrap = width.preWrapMode, PostWrap = width.postWrapMode,
                GradientMode = gradient.mode, Colors = gradient.colorKeys, Alphas = gradient.alphaKeys
            };
        }

        private static bool RecipeMatches(RecipeState original, RecipeState current)
            => original.Alignment == current.Alignment && original.TextureMode == current.TextureMode
                && original.TextureScale.Equals(current.TextureScale) && original.LightingData == current.LightingData
                && original.Width.Equals(current.Width) && original.ShadowBias.Equals(current.ShadowBias)
                && original.Time.Equals(current.Time) && original.MinimumVertexDistance.Equals(current.MinimumVertexDistance)
                && original.AutoDestruct == current.AutoDestruct && original.Emitting == current.Emitting
                && original.Corners == current.Corners && original.Caps == current.Caps
                && original.PreWrap == current.PreWrap && original.PostWrap == current.PostWrap
                && original.GradientMode == current.GradientMode && original.WidthKeys.SequenceEqual(current.WidthKeys)
                && original.Colors.SequenceEqual(current.Colors) && original.Alphas.SequenceEqual(current.Alphas);

        private void ValidateFields()
        {
            foreach (var buffer in contract.Buffers)
                foreach (var field in buffer.Fields)
                {
                    if (HasUnreadEyeIndexLayout(buffer) && !source.HasProperty(field.Name)) continue;
                    bool authoredLight = field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0";
                    if (CurrentVector(field) && PreviewMonoBindings.IsCurrentInput(field.Name) && !authoredLight)
                    {
                        if (source.HasProperty(field.Name))
                            throw new NotSupportedException("Native trail current inputs cannot replace authored Material properties: " + field.Name + ".");
                        continue;
                    }
                    bool native = buffer.Name == "UnityPerDraw" || buffer.Name == "UnityStereoViewBuffer"
                        || buffer.Name == "UnityPerCamera" || buffer.Name == "UnityPerFrame";
                    if (native)
                    {
                        if (source.HasProperty(field.Name))
                            throw new NotSupportedException("Native trail object/view inputs cannot replace authored Material properties: " + field.Name + ".");
                        continue;
                    }
                    if (!source.HasProperty(field.Name) && (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0")
                        && field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0)
                        continue; // The existing binding supplies the current URP main light; no original light values are recovered.
                    bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal);
                    string property = transform ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                    if (!source.HasProperty(property))
                        throw new NotSupportedException("Native trail preview has no authored field owner for " + field.Name + ".");
                    var type = shader.GetPropertyType(nativeProperties.GetIndex(property));
                    bool scalar = field.Components == 1 && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range);
                    bool vector = field.Components >= 2 && field.Components <= 4 && (type == ShaderPropertyType.Vector || type == ShaderPropertyType.Color);
                    if (transform ? field.Components != 4 || type != ShaderPropertyType.Texture : !scalar && !vector)
                        throw new NotSupportedException("Native trail authored property type differs from its compiled field: " + field.Name + ".");
                }
        }

        internal void Validate()
        {
            if (!renderer || !source || source.shader != shader || source.enableInstancing
                || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != source
                || !profile.Equals(ReadProfile(renderer)) || !RecipeMatches(recipe, ReadRecipe(renderer))
                || contract.NativeVertexInputInheritance?.Matches(contract) != true
                || !source.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Native trail material/profile/generation recipe changed; unregister and preserve the replacement.");
            contract.NativeTrailMaterialOwner?.Validate();
            contract.ValidateGraphTrailAuthoredOwner(source, nativeProperties);
            contract.NativeMaterialColorCopy?.Validate();
            contract.MaterialPassSelection?.Validate(source);
            foreach (string keyword in new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" })
            {
                var local = shader.keywordSpace.FindKeyword(keyword);
                if (source.IsKeywordEnabled(keyword) || local.isValid && local.isOverridable && Shader.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Native trail preview requires its original non-instanced effective source cohort.");
            }
            foreach (var input in textures)
                if (!input.Value || source.GetTexture(input.Key) != input.Value)
                    throw new NotSupportedException("Native trail authored resource identity changed: " + input.Key + ".");
            foreach (var input in shaderDefaults) ValidateShaderDefault(input.Key, input.Value);
            renderer.GetPropertyBlock(rendererBlock); renderer.GetPropertyBlock(slotBlock, 0);
            // Neither block is resolved or replaced: an empty slot copy may represent an explicit override.
            foreach (string property in properties)
                if (rendererBlock.HasProperty(property) || slotBlock.HasProperty(property))
                    throw new NotSupportedException("Native trail has a consumed property-block override: " + property + ". Original blocks remain untouched.");
            foreach (string buffer in constantBuffers)
                if (rendererBlock.HasConstantBuffer(buffer) || slotBlock.HasConstantBuffer(buffer))
                    throw new NotSupportedException("Native trail has a consumed constant-buffer override: " + buffer + ". Original blocks remain untouched.");
            observedPositionCount = renderer.positionCount;
            validationFrame = Time.frameCount;
        }

        internal void ValidateDelivery(Material copy)
        {
            Validate();
            if (!copy || copy == source || copy.shader != shader || copy.enableInstancing
                || !copy.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                || textures.Any(input => copy.GetTexture(input.Key) != input.Value)
                || shaderDefaults.Keys.Any(input => copy.GetTexture(input.Name)))
                throw new NotSupportedException("Native trail private pass/resource bindings changed before submission.");
        }

        private void ValidateShaderDefault(PreviewMonoShaderContract.TextureInput input, int propertyIndex)
        {
            if (!source.HasProperty(input.Name) || source.GetTexture(input.Name) || shader.GetPropertyName(propertyIndex) != input.Name)
                throw new NotSupportedException("Native trail shader-default assignment changed: " + input.Name + ".");
            PreviewMonoBindings.RequireNativeShaderTextureDefaultForOwner(input, shader.GetPropertyType(propertyIndex),
                shader.GetPropertyTextureDimension(propertyIndex), shader.GetPropertyTextureDefaultName(propertyIndex), contract.NativeMaterialOwner(source));
        }

        private static bool IsInstancingKeyword(string keyword)
            => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["SourceMaterialId"] = source ? source.GetInstanceID() : 0,
            ["NativeVertexInputInheritance"] = contract.NativeVertexInputInheritance?.Diagnostics("Original TrailRenderer generated geometry and native history through DrawRenderer"),
            ["ObservedPositionCount"] = observedPositionCount, ["GenerateLightingData"] = recipe.LightingData,
            ["Alignment"] = recipe.Alignment.ToString(), ["TextureMode"] = recipe.TextureMode.ToString(),
            ["TextureScale"] = new[] { recipe.TextureScale.x, recipe.TextureScale.y }, ["WidthMultiplier"] = recipe.Width,
            ["Time"] = recipe.Time, ["MinimumVertexDistance"] = recipe.MinimumVertexDistance,
            ["Emitting"] = recipe.Emitting, ["AutoDestruct"] = recipe.AutoDestruct,
            ["SortingLayer"] = profile.SortingLayer, ["SortingOrder"] = profile.SortingOrder, ["RendererPriority"] = profile.Priority,
            ["WholeRendererBlockEmpty"] = rendererBlock.isEmpty, ["Slot0BlockEmpty"] = slotBlock.isEmpty,
            ["GuardedProperties"] = properties, ["GuardedConstantBuffers"] = constantBuffers,
            ["ValidationFrame"] = validationFrame, ["NativeGeneratedGeometryDeliveryVerified"] = false,
            ["Policy"] = "The unchanged native TrailRenderer retains history, points, curves, colors, emission, alignment, lighting generation and source slot. No positions, streams, normals, UV values or default vertex values are supplied. Native missing/default semantics remain engine-owned after exact original/selected input-ABI proof. Numeric values and GPU delivery are unverified."
        };
    }
}
