using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // Current native generated line inputs only; source producers and GPU delivery remain unqualified.
    internal sealed class PreviewNativeLineInputs
    {
        internal struct ProfileState
        {
            internal bool StaticBatch, StaticObject, LodGroup, SortingGroup, ReceiveShadows;
            internal int SortingLayer, SortingOrder, Priority, Lightmap, RealtimeLightmap;
            internal ShadowCastingMode Shadows;
            internal LightProbeUsage LightProbes;
            internal ReflectionProbeUsage ReflectionProbes;
            internal uint RenderingLayer;
        }

        internal sealed class GeometryState
        {
            internal Vector3[] Positions;
            internal bool WorldSpace, Loop, LightingData;
            internal LineAlignment Alignment;
            internal LineTextureMode TextureMode;
            internal float Width, ShadowBias;
            internal int Corners, Caps;
            internal Keyframe[] WidthKeys;
            internal WrapMode PreWrap, PostWrap;
            internal GradientMode GradientMode;
            internal ColorSpace GradientColorSpace;
            internal Vector2 TextureScale;
            internal bool? ApplyActiveColorSpace;
            internal GradientColorKey[] Colors;
            internal GradientAlphaKey[] Alphas;
        }

        private static readonly System.Reflection.PropertyInfo applyActiveColorSpace = typeof(LineRenderer)
            .GetProperty("applyActiveColorSpace", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        private readonly LineRenderer renderer;
        private readonly Material source;
        private readonly Shader shader;
        private readonly PreviewMonoShaderContract contract;
        private readonly ProfileState profile;
        private readonly GeometryState geometry;
        private readonly Vector3[] currentPositions;
        private readonly PreviewNativeShaderPropertyLookup nativeProperties;
        private readonly Dictionary<string, Texture> textures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly Dictionary<PreviewMonoShaderContract.TextureInput, int> shaderDefaults = new Dictionary<PreviewMonoShaderContract.TextureInput, int>();
        private readonly MaterialPropertyBlock rendererBlock = new MaterialPropertyBlock(), slotBlock = new MaterialPropertyBlock();
        private readonly string[] properties, constantBuffers;
        private readonly bool[] propertyPresent, bufferPresent;
        private int validationFrame = -1;

        internal PreviewNativeLineInputs(LineRenderer renderer, Material source, PreviewMonoShaderContract contract)
        {
            if (!renderer || !source || !source.shader || contract == null || !HasLayout(contract))
                throw new NotSupportedException("Native line preview requires its exact selected vertex/fragment input contract and canonical native per-draw prefix.");
            this.renderer = renderer; this.source = source; shader = source.shader; this.contract = contract;
            profile = ReadProfile(renderer);
            if (!HasProfile(profile)) throw new NotSupportedException("Native line preview cannot preserve batching, LOD/custom sorting, lightmaps or ShadowsOnly draw conditions.");
            geometry = ReadGeometry(renderer);
            currentPositions = new Vector3[geometry.Positions.Length];
            nativeProperties = new PreviewNativeShaderPropertyLookup(shader);
            var names = PreviewParticlePropertyBlockGuard.InputNames.Read(contract);
            properties = names.Properties; constantBuffers = names.ConstantBuffers;
            propertyPresent = new bool[properties.Length]; bufferPresent = new bool[constantBuffers.Length];
            ValidateFields();
            foreach (var input in contract.Textures)
            {
                if (contract.CurrentMonoLineDepth != null && input.UsesCurrentCameraArrayDepth)
                {
                    if (source.HasProperty(input.Name) || !contract.HasCurrentSpiMonoDepthInputs || contract.NativeDepthProperty == null)
                        throw new NotSupportedException("Current URP line depth cannot replace an authored texture or its proved private declaration.");
                    continue;
                }
                if (!source.HasProperty(input.Name)) throw new NotSupportedException("Native line resource must retain its authored Material owner: " + input.Name + ".");
                int index = nativeProperties.GetIndex(input.Name);
                var texture = source.GetTexture(input.Name);
                if (input.Dimension != 2 || shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || shader.GetPropertyTextureDimension(index) != TextureDimension.Tex2D
                    || texture && texture.dimension != TextureDimension.Tex2D)
                    throw new NotSupportedException("Native line preview requires the exact declared Texture2D input: " + input.Name + ".");
                if (texture) textures.Add(input.Name, texture);
                else
                {
                    ValidateShaderDefault(input, index);
                    shaderDefaults.Add(input, index);
                }
            }
            Validate();
        }

        internal static bool HasLayout(PreviewMonoShaderContract contract)
            => HasLayoutCore(contract, allowInputInheritance: true);

        internal static bool HasLayoutWithoutInheritance(PreviewMonoShaderContract contract)
            => HasLayoutCore(contract, allowInputInheritance: false);

        internal static bool HasCurrentMonoDepthSourceLayout(PreviewMonoShaderContract contract)
            => contract?.CurrentSpiMonoDepth != null && HasLayoutCore(contract, allowInputInheritance: false, currentMonoDepthSource: true);

        private static bool HasLayoutCore(PreviewMonoShaderContract contract, bool allowInputInheritance, bool currentMonoDepthSource = false)
        {
            bool selectedLine = contract?.NativeLineCohort?.Matches(contract) == true;
            bool inheritedInputs = allowInputInheritance && contract?.NativeVertexInputInheritance?.Matches(contract) == true;
            bool currentMonoDepth = currentMonoDepthSource || contract?.CurrentMonoLineDepth?.Owns(contract) == true;
            if (contract == null || !contract.HasNonInstancedViewer
                || contract.Capture != null || contract.OriginalSpsView || contract.Original2021DiagnosticView
                || contract.CurrentCameraViewport0Diagnostic || contract.NativeMaterialGlobalsDiagnostic
                || contract.LightMode.Length != 0 && !contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    && !contract.LightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)
                || contract.Textures.Any(input => !(currentMonoDepth && input.Name == "_CameraDepthTexture"
                    && input.Dimension == 5 && input.CurrentCameraArrayDepth != null) && (input.Dimension != 2 || input.Name == "_CameraDepthTexture"))
                || !contract.Channels.Contains(0) || contract.Channels.Any(channel => channel != 0 && channel != 3 && channel != 4
                    && !inheritedInputs && !(selectedLine && contract.UnconsumedVertexInputs != null && contract.UnconsumedVertexInputs.ContainsKey(channel)))
                || contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing)
                || contract.RequiredViewerKeywords.Any(IsInstancingKeyword)
                || !PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                || contract.Buffers.Where(buffer => buffer.Name != "UnityPerDraw").Any(buffer => !HasInputLayout(buffer)
                    && !(currentMonoDepth && HasCurrentMonoDepthCameraLayout(buffer))
                    && !(selectedLine && HasSelectedCameraInputLayout(buffer))
                    && !(inheritedInputs && HasUnreadEyeIndexLayout(buffer)))) return false;
            // The metadata reader owns program/selector association. Native DrawRenderer supplies
            // only the proved per-draw prefix; the normal binding validator owns every other group.
            // Retained camera/time and named material groups are not an alternate geometry layout.
            // An explicit source/selected-SPI ABI certificate retains the engine's
            // original channel bindings, including authored missing-input semantics.
            // It provides no attribute values and applies only to this unchanged
            // native LineRenderer geometry route, never a reconstructed mesh.
            if (selectedLine || inheritedInputs) return true;
            return contract.Report.StageConversions.Where(stage => stage.Stage == "Vertex").All(stage =>
                stage.OriginalInputs.Where(input => input.ConsumedMask != 0).All(input => input.SystemValue == 0
                    && input.ComponentType == 3 && input.SemanticIndex == 0
                    && (input.Semantic == "POSITION" && (input.ConsumedMask & ~7) == 0
                        || input.Semantic == "COLOR" && (input.ConsumedMask & ~15) == 0
                        || input.Semantic == "TEXCOORD" && (input.ConsumedMask & ~3) == 0)));
        }

        private static bool HasInputLayout(PreviewMonoShaderContract.Buffer buffer)
        {
            if (buffer.Name == "UnityStereoViewBuffer")
                return buffer.Bytes == 1056 && buffer.Fields.All(field => IsMatrix(field, "unity_StereoMatrixVP", 512, 2));
            if (buffer.Name == "UnityPerFrame")
                return buffer.Bytes == 368 && buffer.Fields.All(field => IsMatrix(field, "unity_MatrixVP", 272, 1));
            if (buffer.Name == "UnityPerCamera")
                return buffer.Bytes == 144 && buffer.Fields.All(field => field.Name == "_Time" && field.Offset == 0
                    && field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0);
            return buffer.Fields.All(field => field.Type == 0 && field.Rows == 0
                && field.Components >= 1 && field.Components <= 4 && field.Count == 1 && field.ArraySize == 0);
        }

        private static bool HasSelectedCameraInputLayout(PreviewMonoShaderContract.Buffer buffer)
            => buffer.Name == "UnityPerCamera" && buffer.Bytes == 144 && buffer.Fields.All(field => field.Type == 0
                && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0
                && (field.Name == "_Time" && field.Offset == 0 || field.Name == "_ProjectionParams" && field.Offset == 80));

        private static bool HasCurrentMonoDepthCameraLayout(PreviewMonoShaderContract.Buffer buffer)
            => buffer.Name == "UnityStereoViewBuffer" && buffer.Bytes == 1056
                && buffer.Fields.All(field => IsMatrix(field, "unity_StereoMatrixV", 256, 2) || IsMatrix(field, "unity_StereoMatrixVP", 512, 2))
                || buffer.Name == "UnityPerCamera" && buffer.Bytes == 144 && buffer.Fields.All(field => field.Type == 0
                    && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0
                    && (field.Name == "_ProjectionParams" && field.Offset == 80 || field.Name == "_ZBufferParams" && field.Offset == 112));

        private static bool HasInheritedTimeAlias(PreviewMonoShaderContract.Buffer buffer)
            => (buffer.Name == SupportContract.Camera128 && buffer.Bytes == 128
                || buffer.Name == SupportContract.Camera144 && buffer.Bytes == 144)
                && buffer.Fields.All(field => field.Name == "_Time" && field.Offset == 0 && field.Type == 0
                    && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0);

        private static bool HasUnreadEyeIndexLayout(PreviewMonoShaderContract.Buffer buffer)
            => buffer.Name == "UnityStereoEyeIndex" && buffer.Bytes == 16 && buffer.Fields.Length == 1
                && buffer.Fields.All(field => field.Name == "unity_StereoEyeIndex" && field.Offset == 0 && field.Type == 1
                    && field.Rows == 0 && field.Components == 1 && field.Count == 1 && field.ArraySize == 0 && field.UnreadByProgram);

        private static bool IsMatrix(PreviewMonoShaderContract.Field field, string name, int offset, int count)
            => field.Name == name && field.Offset == offset && field.Type == 0 && field.Rows == 4
                && field.Components == 4 && field.Count == count && field.ArraySize == (count == 1 ? 0 : count);

        internal static bool HasProfile(ProfileState state)
            => !state.StaticBatch && !state.StaticObject && !state.LodGroup && !state.SortingGroup
                && state.SortingLayer == 0 && state.SortingOrder == 0 && state.Priority == 0
                && state.Lightmap < 0 && state.RealtimeLightmap < 0 && state.Shadows != ShadowCastingMode.ShadowsOnly;

        private static ProfileState ReadProfile(LineRenderer line) => new ProfileState
        {
            StaticBatch = line.isPartOfStaticBatch, StaticObject = line.gameObject.isStatic,
            LodGroup = line.GetComponentInParent<LODGroup>(), SortingGroup = line.GetComponentInParent<SortingGroup>(),
            SortingLayer = line.sortingLayerID, SortingOrder = line.sortingOrder, Priority = line.rendererPriority,
            Lightmap = line.lightmapIndex, RealtimeLightmap = line.realtimeLightmapIndex,
            Shadows = line.shadowCastingMode, ReceiveShadows = line.receiveShadows,
            LightProbes = line.lightProbeUsage, ReflectionProbes = line.reflectionProbeUsage, RenderingLayer = line.renderingLayerMask
        };

        private static GeometryState ReadGeometry(LineRenderer line, Vector3[] positions = null)
        {
            if (positions == null) positions = new Vector3[line.positionCount];
            if (line.positionCount != positions.Length) throw new NotSupportedException("Native line point count changed; re-register its original generated geometry.");
            line.GetPositions(positions);
            var width = line.widthCurve; var gradient = line.colorGradient;
            return new GeometryState
            {
                Positions = positions, WorldSpace = line.useWorldSpace, Loop = line.loop,
                Alignment = line.alignment, TextureMode = line.textureMode, LightingData = line.generateLightingData,
                Width = line.widthMultiplier, ShadowBias = line.shadowBias, Corners = line.numCornerVertices, Caps = line.numCapVertices,
                WidthKeys = width.keys, PreWrap = width.preWrapMode, PostWrap = width.postWrapMode,
                GradientMode = gradient.mode, GradientColorSpace = gradient.colorSpace, TextureScale = line.textureScale,
                ApplyActiveColorSpace = applyActiveColorSpace?.PropertyType == typeof(bool) && applyActiveColorSpace.CanRead
                    ? (bool?)applyActiveColorSpace.GetValue(line) : null,
                Colors = gradient.colorKeys, Alphas = gradient.alphaKeys
            };
        }

        internal static bool GeometryMatches(GeometryState original, GeometryState current)
            => original.WorldSpace == current.WorldSpace && original.Loop == current.Loop
                && original.Alignment == current.Alignment && original.TextureMode == current.TextureMode
                && original.LightingData == current.LightingData && original.Width.Equals(current.Width)
                && original.ShadowBias.Equals(current.ShadowBias) && original.Corners == current.Corners && original.Caps == current.Caps
                && original.PreWrap == current.PreWrap && original.PostWrap == current.PostWrap
                && original.GradientMode == current.GradientMode && original.GradientColorSpace == current.GradientColorSpace
                && original.TextureScale.Equals(current.TextureScale) && original.ApplyActiveColorSpace == current.ApplyActiveColorSpace
                && original.Positions.SequenceEqual(current.Positions)
                && original.WidthKeys.SequenceEqual(current.WidthKeys) && original.Colors.SequenceEqual(current.Colors)
                && original.Alphas.SequenceEqual(current.Alphas);

        internal static bool HasNativeFieldGroup(PreviewMonoShaderContract contract, PreviewMonoShaderContract.Buffer buffer)
            => buffer.Name == "UnityPerDraw" || buffer.Name == "UnityStereoViewBuffer"
                || buffer.Name == "UnityPerCamera" || buffer.Name == "UnityPerFrame"
                || contract.NativeVertexInputInheritance?.Matches(contract) == true
                    && (HasInheritedTimeAlias(buffer) || HasUnreadEyeIndexLayout(buffer));

        private void ValidateFields()
        {
            foreach (var buffer in contract.Buffers)
                foreach (var field in buffer.Fields)
                {
                    bool native = buffer.Name == "UnityPerDraw" || buffer.Name == "UnityStereoViewBuffer"
                        || buffer.Name == "UnityPerCamera" || buffer.Name == "UnityPerFrame"
                        || contract.NativeVertexInputInheritance?.Matches(contract) == true
                            && (HasInheritedTimeAlias(buffer) || HasUnreadEyeIndexLayout(buffer));
                    if (native)
                    {
                        if (source.HasProperty(field.Name))
                            throw new NotSupportedException("Native line object/view inputs cannot replace authored Material properties: " + field.Name + ".");
                        continue;
                    }
                    bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal);
                    string property = transform ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                    if (!source.HasProperty(property)) throw new NotSupportedException("Native line preview has no authored field owner for " + field.Name + ".");
                    var type = shader.GetPropertyType(nativeProperties.GetIndex(property));
                    bool scalar = field.Components == 1 && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range);
                    bool vector = field.Components >= 2 && field.Components <= 4 && (type == ShaderPropertyType.Vector || type == ShaderPropertyType.Color);
                    if (transform ? field.Components != 4 || type != ShaderPropertyType.Texture : !scalar && !vector)
                        throw new NotSupportedException("Native line authored property type differs from its compiled field: " + field.Name + ".");
                }
        }

        internal void Validate()
        {
            contract.CurrentMonoLineDepth?.RequireRenderer(renderer, contract, source);
            if (!renderer || !source || source.shader != shader || source.enableInstancing
                || !HasLayout(contract)
                || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial != source
                || !profile.Equals(ReadProfile(renderer)) || !GeometryMatches(geometry, ReadGeometry(renderer, currentPositions)))
                throw new NotSupportedException("Native line material/profile/geometry state changed; unregister and preserve the replacement.");
            if ((contract.NativeLineMaterialOwner != null || contract.NativeInheritedLineMaterialOwner != null)
                && !contract.NativeMaterialOwner(source).HasValue)
                throw new NotSupportedException("Native line selected Material no longer resolves through its exact stored owning getter.");
            contract.MaterialPassSelection?.Validate(source);
            foreach (string keyword in new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" })
            {
                var local = shader.keywordSpace.FindKeyword(keyword);
                if (source.IsKeywordEnabled(keyword) || local.isValid && local.isOverridable && Shader.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Native line preview requires its original non-instanced effective source cohort; re-register after selector changes.");
            }
            foreach (var input in textures)
                if (!input.Value || source.GetTexture(input.Key) != input.Value)
                    throw new NotSupportedException("Native line authored resource identity changed: " + input.Key + "; re-register its original resource.");
            foreach (var input in shaderDefaults) ValidateShaderDefault(input.Key, input.Value);
            renderer.GetPropertyBlock(rendererBlock); renderer.GetPropertyBlock(slotBlock, 0);
            var effective = slotBlock.isEmpty ? rendererBlock : slotBlock;
            for (int index = 0; index < properties.Length; index++) propertyPresent[index] = effective.HasProperty(properties[index]);
            for (int index = 0; index < constantBuffers.Length; index++) bufferPresent[index] = effective.HasConstantBuffer(constantBuffers[index]);
            ValidateConsumedOverrides(properties, constantBuffers, propertyPresent, bufferPresent);
            validationFrame = Time.frameCount;
        }

        internal static void ValidateConsumedOverrides(string[] properties, string[] buffers, bool[] propertyPresent, bool[] bufferPresent)
        {
            if (properties.Length != propertyPresent.Length || buffers.Length != bufferPresent.Length)
                throw new ArgumentException("Consumed line input names and native presence observations must agree.");
            for (int index = 0; index < properties.Length; index++)
                if (propertyPresent[index]) throw new NotSupportedException("Native line has a consumed property-block override: " + properties[index] + ". Original blocks remain untouched.");
            for (int index = 0; index < buffers.Length; index++)
                if (bufferPresent[index]) throw new NotSupportedException("Native line has a consumed constant-buffer override: " + buffers[index] + ". Original blocks remain untouched.");
        }

        internal void ValidateDelivery(Material copy)
        {
            Validate();
            contract.ValidateNativeDepthPropertyOwner(source, copy);
            if (!copy || copy == source || copy.shader != (contract.NativeDepthProperty == null ? shader : contract.NativeDepthPropertyShader) || copy.enableInstancing
                || textures.Any(input => copy.GetTexture(input.Key) != input.Value)
                || shaderDefaults.Keys.Any(input => copy.GetTexture(input.Name)))
                throw new NotSupportedException("Native line private pass/resource bindings changed before submission.");
        }

        private void ValidateShaderDefault(PreviewMonoShaderContract.TextureInput input, int propertyIndex)
        {
            if (!source.HasProperty(input.Name) || source.GetTexture(input.Name) || shader.GetPropertyName(propertyIndex) != input.Name)
                throw new NotSupportedException("Native line retained shader-default assignment changed: " + input.Name + "; re-register its exact resource owner.");
            PreviewMonoBindings.RequireNativeShaderTextureDefaultForOwner(input, shader.GetPropertyType(propertyIndex),
                shader.GetPropertyTextureDimension(propertyIndex), shader.GetPropertyTextureDefaultName(propertyIndex), contract.NativeMaterialOwner(source));
        }

        private static bool IsInstancingKeyword(string keyword)
            => keyword == "INSTANCING_ON" || keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON";

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SelectedLineCohort"] = contract.NativeLineCohort?.Diagnostics(),
            ["NativeVertexInputInheritance"] = contract.NativeVertexInputInheritance?.Diagnostics(
                "Original LineRenderer.DrawRenderer geometry and same native Shader; points, generation settings, channel recipe and Material/slot state retained"),
            ["UnconsumedVertexInputs"] = contract.NativeLineCohort == null ? null
                : contract.UnconsumedVertexInputs?.Values.Select(input => input.Diagnostics()).ToArray(),
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["SourceMaterialId"] = source ? source.GetInstanceID() : 0,
            ["PositionCount"] = geometry.Positions.Length, ["UseWorldSpace"] = geometry.WorldSpace, ["Loop"] = geometry.Loop,
            ["Alignment"] = geometry.Alignment.ToString(), ["TextureMode"] = geometry.TextureMode.ToString(),
            ["WidthMultiplier"] = geometry.Width, ["WidthKeyCount"] = geometry.WidthKeys.Length,
            ["ColorKeyCount"] = geometry.Colors.Length, ["AlphaKeyCount"] = geometry.Alphas.Length,
            ["CornerVertices"] = geometry.Corners, ["CapVertices"] = geometry.Caps, ["GenerateLightingData"] = geometry.LightingData,
            ["ShadowCastingMode"] = profile.Shadows.ToString(), ["ReceiveShadows"] = profile.ReceiveShadows,
            ["EffectiveBlockScope"] = slotBlock.isEmpty ? "wholeRenderer" : "materialSlot0",
            ["WholeRendererBlockEmpty"] = rendererBlock.isEmpty, ["Slot0BlockEmpty"] = slotBlock.isEmpty,
            ["GuardedProperties"] = properties, ["GuardedConstantBuffers"] = constantBuffers,
            ["AuthoredTextures"] = textures.Select(input => new { Name = input.Key, TextureId = input.Value ? input.Value.GetInstanceID() : 0 }).ToArray(),
            ["NativeShaderTextureDefaults"] = shaderDefaults.Keys.Select(input => new
            {
                input.Name, input.SerializedDefaultName, input.Dimension,
                StoredMaterialOwner = contract.NativeMaterialOwner(source), StoredNullMaterialOwners = input.StoredNullMaterialOwners,
                Policy = "Matching serialized/native texture declaration and live null source/copy binding retained for the engine default. Stored null owners are reported when known. No pixels or texture are supplied."
            }).ToArray(),
            ["ValidationFrame"] = validationFrame, ["NativeGeneratedGeometryDeliveryVerified"] = false,
            ["Policy"] = "Original native line geometry, points/curves/colors/alignment/space/lighting/shadows/materials/blocks retained. Complete consumed program/state and constant-buffer overrides reject. Current camera inputs are diagnostic; original full buffer words, producer and GPU delivery remain unqualified."
        };
    }
}
