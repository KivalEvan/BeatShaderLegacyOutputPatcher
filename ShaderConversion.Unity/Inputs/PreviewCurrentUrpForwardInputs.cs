using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using Unity.Collections;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // The distinct forward profile owns the original Material/getter and adapted Shader
    // receipt. This object owns only current-frame engine lighting and its private buffer.
    internal sealed partial class PreviewCurrentUrpForwardInputs
    {
        // Unity Renderer lightmap indices use these unsigned 16-bit sentinel values.
        // https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-lightmapIndex.html
        private const int UnassignedLightmapIndexUnsigned = 65535;
        private const int ZeroScaleLightmapIndex = 65534;
        // The current-forward proof appends three float4 words; its camera bank is one float4.
        private const int ForwardBufferVectorCount = 3;
        private const int ForwardBufferSizeBytes = 48;
        private const int ConstantBufferVectorSizeBytes = 16;
        private static readonly int BloomTextureId = Shader.PropertyToID(PreviewMonoShaderContract.BloomTextureName);
        private delegate void FadeParameters(float distanceSquared, float border, out float scale, out float bias);
        private static readonly MethodInfo FadeMethod = typeof(UniversalRenderPipeline).Assembly.GetType("UnityEngine.Rendering.Universal.ShadowUtils", true)
            .GetMethod("GetScaleAndBiasForLinearDistanceFade", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(float), typeof(float), typeof(float).MakeByRefType(), typeof(float).MakeByRefType() }, null);
        private static readonly FieldInfo Enabled = typeof(UniversalShadowData).GetField("mainLightShadowsEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Lazy<Func<UniversalShadowData, bool>> ReadShadowEnabled =
            new Lazy<Func<UniversalShadowData, bool>>(() => PinnedUrpContract.BindFieldGetter<UniversalShadowData, bool>(Enabled));
        private readonly FadeParameters fade;
        private readonly Func<UniversalShadowData, bool> shadowEnabled;
        private readonly Renderer renderer;
        private readonly PreparedCurrentRendererSlot publishedSlot;
        private readonly RetainedStockCurrentPublication retainedSlot;
        private readonly Material source, copy;
        private readonly PreviewCurrentUrpForwardProfile profile;
        private readonly bool retainsSourceInstancingCapability;
        private readonly int slot;
        private readonly List<Material> materials = new List<Material>();
        private readonly Vector4[] words = new Vector4[ForwardBufferVectorCount], scratch = new Vector4[ForwardBufferVectorCount];
        private GraphicsBuffer buffer, shBuffer, projectionBuffer;
        private readonly Vector4[] projectionWords;
        private RenderTexture uploadedBloomTexture;
        private bool uploadedFlip;
        private GraphicsBufferHandle projectionHandle;
        private readonly PreviewCurrentSceneShInputs sh;
        private readonly PreviewMonoShaderContract.Field[] shFields;
        private readonly Vector4[] shWords;
        private GraphicsBufferHandle shHandle;
        private PreviewOriginalOpaqueDepthSemanticSelection.Frame shadowFrame;
        private PreviewOriginalOpaqueDepthRegistration shadowDepth;
        private PreviewOriginalOpaqueDepthRegistration validatedShadowDepth;
        private GraphicsBufferHandle ownedHandle;
        private UniversalCameraData camera;
        private UniversalLightData lights;
        private NativeArray<VisibleLight> visibleLights;
        private UniversalShadowData shadows;
        private Light light;
        private Camera nativeCamera;
        private ScriptableRenderer nativeRenderer;
        private int frame = -1, uploaded = -1, queued = -1, mainIndex = -1, selectedLightIndex = -1;
        private int visibleLightCount;
        private LightRenderingMode mainLightMode;
        private bool retired, receiveShadows, supportsShadows, engineShadows, lightLayers, additionalLightsOmitted;
        private Matrix4x4 lightTransform, visibleTransform;
        private Color sourceColor, visibleColor;
        private float intensity, temperature, strength, maxDistance, border;
        private bool useTemperature;
        private PreparedRegistrationValidation preparedValidationState;
        private bool RequiresStructuralValidation => preparedValidationState == null || preparedValidationState.RequiresStructuralValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation state)
        { preparedValidationState = state; sh.SetPreparedValidationState(state); }
        private int cullingMask, renderingLayers, cascades;
        private LightShadows shadowMode;
        private LightBakingOutput baking;
        internal GraphicsBuffer[] Buffers { get; }
        internal bool RequiresScreenShadows => !profile.UsesUnshadowedCurrentInputs && frame == Time.frameCount && words[0].z == 1f;
        internal bool AdditionalLightsOmitted => additionalLightsOmitted;
        internal const string AdditionalLightingDegradation = "Using the prepared ForwardBase pass with one directional Light; additional directional lighting is omitted.";

        internal PreviewCurrentUrpForwardInputs(Renderer renderer, int slot, Material source, Material copy, PreviewMonoShaderContract contract, RetainedStockCurrentPublication retainedSlot = null)
        {
            this.retainedSlot = retainedSlot;
            this.renderer = renderer; this.slot = slot; this.source = source; this.copy = copy; profile=contract.CurrentUrpForward;
            projectionWords = profile.UsesCurrentBloomFog || profile.UsesTypedMonoOrtho
                ? new Vector4[contract.Buffers.Single(bank => bank.Name == CurrentUrpForwardAdapterProof.CameraBufferName).Bytes / ConstantBufferVectorSizeBytes]
                : profile.UsesUnshadowedCurrentInputs ? null : new Vector4[1];
            retainsSourceInstancingCapability = profile.MatchesStaticSourceInstancing(contract);
            publishedSlot = contract.PublishedCurrentRendererSlot;
            if (!(renderer is MeshRenderer) && (publishedSlot == null || renderer != publishedSlot.Renderer || slot != publishedSlot.Slot))
                throw new NotSupportedException("Current skinned lighting requires its exact explicit original-array publication.");
            if (profile.UsesUnshadowedCurrentInputs && renderer)
            {
                structuralSourceCasting = renderer.shadowCastingMode; structuralSourceReceives = renderer.receiveShadows;
            }
            PinnedUrpContract.Validate();
            if (FadeMethod == null || FadeMethod.ReturnType != typeof(void) || Enabled?.FieldType != typeof(bool))
                throw new NotSupportedException("The exact pinned URP shadow fade helper/frame flag is unavailable.");
            fade = (FadeParameters)Delegate.CreateDelegate(typeof(FadeParameters), FadeMethod);
            shadowEnabled = ReadShadowEnabled.Value;
            ValidateRenderer(null, allowInactive: profile.SharedService);
            var lighting = contract.Buffers.Single(bank => bank.Name == "UnityLighting");
            shFields = lighting.Fields.Where(field => PreviewCurrentSceneShInputs.IsCoefficient(field.Name)).ToArray();
            if (shFields.Length == 0 || lighting.Fields.Any(field => !PreviewCurrentSceneShInputs.IsCoefficient(field.Name)
                && field.Name != "_WorldSpaceLightPos0" && field.Name != "unity_OcclusionMaskSelector"
                && !(profile.UsesUnshadowedCurrentInputs && field.Name == CurrentUrpForwardAdapterProof.StructuralMainColorFieldName)
                && !(profile.UsesCurrentBloomFog && field.Name == CurrentUrpForwardAdapterProof.BloomFogFieldName)))
                throw new NotSupportedException("Current forward requires its complete SH cohort and no omitted residual lighting fields.");
            sh = retainedSlot != null ? new PreviewCurrentSceneShInputs(source, retainedSlot)
                : publishedSlot == null ? new PreviewCurrentSceneShInputs(source) : new PreviewCurrentSceneShInputs(source, publishedSlot, copy);
            foreach (var field in shFields) sh.AddField(lighting.Name, lighting.Bytes, field);
            shWords = new Vector4[lighting.Bytes / ConstantBufferVectorSizeBytes];
            try
            {
                shBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, shWords.Length, ConstantBufferVectorSizeBytes);
                copy.SetConstantBuffer(Shader.PropertyToID("UnityLighting"), shBuffer, 0, lighting.Bytes);
                shHandle = copy.GetConstantBuffer("UnityLighting");
                if (!profile.UsesUnshadowedCurrentInputs)
                {
                    buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, ForwardBufferVectorCount, ConstantBufferVectorSizeBytes);
                    copy.SetConstantBuffer(Shader.PropertyToID(CurrentUrpForwardAdapterProof.BufferName), buffer, 0, ForwardBufferSizeBytes);
                    ownedHandle = copy.GetConstantBuffer(CurrentUrpForwardAdapterProof.BufferName);
                }
                if (projectionWords != null)
                {
                    projectionBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, projectionWords.Length, ConstantBufferVectorSizeBytes);
                    BindProjectionBuffer();
                    projectionHandle=copy.GetConstantBuffer(CurrentUrpForwardAdapterProof.CameraBufferName);
                }
                Buffers = new[] { buffer, shBuffer, projectionBuffer }.Where(value => value != null).ToArray();
            }
            catch { buffer?.Dispose(); shBuffer?.Dispose(); projectionBuffer?.Dispose(); throw; }
        }

        internal void Record(UniversalCameraData camera, UniversalLightData lights, UniversalShadowData shadows)
        {
            if (camera == null || lights == null || shadows == null || !camera.camera)
                throw new ArgumentNullException("Current forward requires actual current RenderGraph frame data.");
            if (profile.UsesNativeAudio) PreviewMonoBindings.RequireCurrentAudioTexture();
            ValidateRenderer(camera.camera);
            if (RequiresStructuralValidation) PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
            if (profile.UsesUnshadowedCurrentInputs)
                ValidateStructuralCurrentFrame(camera, shadows);
            this.camera = camera; this.lights = lights; this.shadows = shadows;
            nativeCamera = camera.camera; nativeRenderer = camera.renderer;
            frame = Time.frameCount; uploaded = -1; mainIndex = lights.mainLightIndex; visibleLights = lights.visibleLights;
            visibleLightCount = visibleLights.Length;
            mainLightMode = ((UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline).mainLightRenderingMode;
            selectedLightIndex = SelectDirectionalLight(out additionalLightsOmitted);
            light = selectedLightIndex >= 0 ? lights.visibleLights[selectedLightIndex].light : null;
            if (selectedLightIndex >= 0)
            {
                var visible = lights.visibleLights[selectedLightIndex];
                lightTransform = light.transform.localToWorldMatrix; visibleTransform = visible.localToWorldMatrix;
                sourceColor = light.color; visibleColor = visible.finalColor; intensity = light.intensity;
                useTemperature = light.useColorTemperature; temperature = light.colorTemperature;
                cullingMask = light.cullingMask; renderingLayers = light.renderingLayerMask; baking = light.bakingOutput;
                shadowMode = light.shadows; strength = light.shadowStrength;
            }
            receiveShadows = renderer.receiveShadows;
            supportsShadows = shadows.supportsMainLightShadows; engineShadows = shadowEnabled(shadows);
            maxDistance = camera.maxShadowDistance; border = shadows.mainLightShadowCascadeBorder;
            cascades = shadows.mainLightShadowCascadesCount; lightLayers = lights.supportsLightLayers;
            Compute(words); shadowFrame = null; shadowDepth = null;
        }

        private void Compute(Vector4[] target)
        {
            UniversalRenderPipeline.InitializeLightConstants_Common(lights.visibleLights, selectedLightIndex,
                out var position, out var color, out _, out _, out _);
            if (!Finite(position) || !Finite(color) || position.w != 0f)
                throw new NotSupportedException("Current forward main Light is not a finite actual directional producer.");
            bool enabled = selectedLightIndex >= 0 && light && renderer.receiveShadows && shadows.supportsMainLightShadows && shadowEnabled(shadows)
                && light.shadows != LightShadows.None && light.shadowStrength > 0f && camera.maxShadowDistance > 0f;
            if (profile.UsesUnshadowedCurrentInputs && enabled)
                throw new NotSupportedException("Unshadowed current forward has actual receiver shadow demand; its separate screen-shadow migration is unavailable.");
            float scale = 0f, bias = 0f;
            if (enabled)
            {
                float distance = camera.maxShadowDistance;
                if (!Finite(distance) || !Finite(distance * distance) || !Finite(shadows.mainLightShadowCascadeBorder)
                    || shadows.mainLightShadowCascadeBorder < 0 || shadows.mainLightShadowCascadeBorder > 1
                    || shadows.mainLightShadowCascadesCount < 1 || shadows.mainLightShadowCascadesCount > 4)
                    throw new NotSupportedException("Current forward has no finite actual main shadow distance/cascade contract.");
                fade(distance * distance, shadows.mainLightShadowCascadeBorder, out scale, out bias);
                if (!Finite(scale) || !Finite(bias)) throw new NotSupportedException("The actual current main shadow fade helper returned nonfinite values.");
            }
            // Disabled branch executes neither fade nor SAMPLE. These lanes are an
            // explicit private engine ABI, not fabricated historical shadow words.
            target[0] = new Vector4(scale, bias, enabled ? 1f : 0f, 0f);
            target[1] = color; target[2] = position;
        }

        private int SelectDirectionalLight(out bool omitted)
        {
            omitted = false;
            ValidateStructuralVisibleOwners(lights);
            if (lights.mainLightIndex < -1 || lights.mainLightIndex >= lights.visibleLights.Length
                || lights.mainLightIndex >= 0 && !lights.visibleLights.IsCreated)
                throw new NotSupportedException("Current forward requires the actual selected main-Light index or the current URP no-main index -1.");
            int layer = 1 << renderer.gameObject.layer;
            int selected = lights.mainLightIndex;
            bool choosePrimary = profile.AllowsPrimaryDirectionalOnly && selected == -1 && mainLightMode == LightRenderingMode.Disabled;
            if (profile.UsesUnshadowedCurrentInputs && selected == -1 && mainLightMode == LightRenderingMode.Disabled)
            {
                Light primary = null;
                Light sun = choosePrimary ? RenderSettings.sun : null;
                for (int index = 0; index < lights.visibleLights.Length; index++)
                {
                    var candidate = lights.visibleLights[index].light;
                    if (!AffectsRenderer(candidate)) continue;
                    if (selected != -1 && !choosePrimary)
                        throw new NotSupportedException("Unshadowed current forward requires a complete additional-light producer for multiple affecting visible Lights.");
                    if (choosePrimary)
                    {
                        ValidateDirectionalLight(lights.visibleLights[index], candidate);
                        if (!Finite(candidate.intensity))
                            throw new NotSupportedException("Current forward requires a finite directional Light intensity.");
                    }
                    if (!primary || primary != sun && (candidate == sun || candidate.intensity > primary.intensity
                        || candidate.intensity == primary.intensity && candidate.GetInstanceID() < primary.GetInstanceID()))
                    {
                        primary = candidate;
                        selected = index;
                    }
                }
            }
            if (selected >= 0)
            {
                var main = lights.visibleLights[selected];
                ValidateDirectionalLight(main, main.light);
            }
            for (int index = 0; index < lights.visibleLights.Length; index++)
            {
                if (index == selected) continue;
                var other = lights.visibleLights[index].light;
                if (!other || !other.isActiveAndEnabled)
                    throw new NotSupportedException("A current non-main visible light has no stable actual owner.");
                if ((other.cullingMask & layer) == 0 || lights.supportsLightLayers
                    && (unchecked((uint)other.renderingLayerMask) & renderer.renderingLayerMask) == 0) continue;
                if (!profile.AllowsPrimaryDirectionalOnly || selected < 0)
                    throw new NotSupportedException("Current forward requires a complete additional-light producer for another affecting visible Light.");
                if (!choosePrimary) ValidateDirectionalLight(lights.visibleLights[index], other);
                omitted = true;
            }
            return selected;
        }

        private void ValidateDirectionalLight(VisibleLight visible, Light owner)
        {
            if (!AffectsRenderer(owner) || owner.type != LightType.Directional || visible.lightType != LightType.Directional
                || owner.cookie || owner.bakingOutput.lightmapBakeType != LightmapBakeType.Realtime
                || !Finite(owner.shadowStrength) || owner.shadowStrength < 0 || owner.shadowStrength > 1)
                throw new NotSupportedException("Current forward requires an affecting realtime directional main Light without cookie or Mixed/baked semantics.");
        }

        private bool AffectsRenderer(Light candidate) => candidate && candidate.isActiveAndEnabled
            && (candidate.cullingMask & (1 << renderer.gameObject.layer)) != 0
            && (!lights.supportsLightLayers || (unchecked((uint)candidate.renderingLayerMask) & renderer.renderingLayerMask) != 0);

        private void ValidateRenderer(Camera camera, bool allowInactive = false)
        {
            if (retired || !renderer || !source || !copy || renderer.lightProbeProxyVolumeOverride
                || renderer.lightProbeUsage == LightProbeUsage.UseProxyVolume)
                throw new NotSupportedException("Current forward lost its live owner or has actual proxy-volume demand.");
            retainedSlot?.RequireLive();
            if (!RequiresStructuralValidation) return;
            materials.Clear(); if (renderer) renderer.GetSharedMaterials(materials);
            if (retired || !renderer || !renderer.enabled || !allowInactive && !renderer.gameObject.activeInHierarchy || !source || !copy || copy == source
                || slot < 0 || slot >= materials.Count || materials[slot] != (retainedSlot != null || publishedSlot?.Owner.IsApplied == true ? copy : source)
                || publishedSlot?.Owner.IsSkinned != false && renderer.HasPropertyBlock()
                || source.enableInstancing && !retainsSourceInstancingCapability
                || renderer.lightProbeProxyVolumeOverride || renderer.lightProbeUsage != LightProbeUsage.Off && renderer.lightProbeUsage != LightProbeUsage.BlendProbes
                || renderer.lightmapIndex >= 0 && renderer.lightmapIndex != ZeroScaleLightmapIndex && renderer.lightmapIndex != UnassignedLightmapIndexUnsigned
                || renderer.realtimeLightmapIndex >= 0 && renderer.realtimeLightmapIndex != ZeroScaleLightmapIndex && renderer.realtimeLightmapIndex != UnassignedLightmapIndexUnsigned
                // The prepared mono role can be attached before its first manual request.
                // Its renderer-list receipt checks the submitted target again at execution.
                || camera && ((camera.cullingMask & (1 << renderer.gameObject.layer)) == 0
                    || !camera.isActiveAndEnabled && (profile.MonoCameraRole?.Camera != camera
                        || camera.enabled || !camera.gameObject.activeInHierarchy)))
                throw new NotSupportedException("Current forward lost its exact original static Material slot/no-lightmap/no-proxy renderer. "
                    + DescribeRendererRejection(camera));
            publishedSlot?.ValidateBinding();
            foreach (string name in new[] { CurrentUrpForwardAdapterProof.BufferName, CurrentUrpForwardAdapterProof.CameraBufferName, "UnityShadows", "UnityLighting", "UnityStereoGlobals", "UnityStereoViewBuffer", "UnityReflectionProbes" })
                if (!source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Current forward cannot replace an authored native buffer override: " + name);
        }

        private string DescribeRendererRejection(Camera camera)
        {
            bool currentSlot = renderer && slot >= 0 && slot < materials.Count;
            return "Renderer=" + (renderer ? renderer.GetInstanceID() : 0) + ", retired=" + retired
                + ", enabled=" + (renderer && renderer.enabled) + ", active=" + (renderer && renderer.gameObject.activeInHierarchy)
                + ", slot=" + slot + "/" + materials.Count
                + ", expectedSlot=" + (currentSlot && materials[slot] == (publishedSlot?.Owner.IsApplied == true ? copy : source))
                + ", sourceLive=" + (bool)source + ", copyLive=" + (bool)copy + ", distinctCopy=" + (source != copy)
                + ", sourceInstancing=" + (source && source.enableInstancing)
                + ", propertyBlock=" + (renderer && renderer.HasPropertyBlock())
                + ", lightmap=" + (renderer ? renderer.lightmapIndex : -1)
                + ", realtimeLightmap=" + (renderer ? renderer.realtimeLightmapIndex : -1)
                + ", lightProbes=" + (renderer ? renderer.lightProbeUsage.ToString() : "unavailable")
                + ", proxyVolume=" + (renderer && renderer.lightProbeProxyVolumeOverride)
                + ", camera=" + (camera ? camera.GetInstanceID() : 0)
                + ", cameraActive=" + (camera && camera.isActiveAndEnabled)
                + ", cameraSeesLayer=" + (camera && renderer && (camera.cullingMask & (1 << renderer.gameObject.layer)) != 0) + ".";
        }

        internal void Validate(UniversalCameraData current, bool requireUpload)
        {
            ValidateRenderer(current?.camera);
            // The global producer can be replaced or released between graph recording and execution.
            if (profile.UsesNativeAudio) PreviewMonoBindings.RequireCurrentAudioTexture();
            if (profile.UsesUnshadowedCurrentInputs) ValidateStructuralCurrentFrame(current, shadows);
            if (current == null || !ReferenceEquals(current, camera) || current.camera != nativeCamera || current.renderer != nativeRenderer
                || frame != Time.frameCount || requireUpload && uploaded != frame || lights == null || shadows == null
                || lights.mainLightIndex != mainIndex || !lights.visibleLights.Equals(visibleLights)
                || mainIndex < -1 || mainIndex >= lights.visibleLights.Length
                || selectedLightIndex < -1 || selectedLightIndex >= lights.visibleLights.Length
                || selectedLightIndex >= 0 && (!lights.visibleLights.IsCreated || !light || lights.visibleLights[selectedLightIndex].light != light)
                || selectedLightIndex == -1 && !ReferenceEquals(light, null)
                || ((UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline).mainLightRenderingMode != mainLightMode)
                throw new NotSupportedException("Current forward has no exact camera/frame upload receipt.");
            if (SelectDirectionalLight(out bool omitted) != selectedLightIndex || omitted != additionalLightsOmitted)
                throw new NotSupportedException("Current forward directional-Light selection changed after recording.");
            if (selectedLightIndex >= 0)
            {
                var visible = lights.visibleLights[selectedLightIndex];
                if (!light.transform.localToWorldMatrix.Equals(lightTransform) || !visible.localToWorldMatrix.Equals(visibleTransform)
                    || !light.color.Equals(sourceColor) || !visible.finalColor.Equals(visibleColor) || !Same(light.intensity, intensity)
                    || light.useColorTemperature != useTemperature || !Same(light.colorTemperature, temperature)
                    || light.cullingMask != cullingMask || light.renderingLayerMask != renderingLayers || !SameBakingOutput(light.bakingOutput, baking)
                    || light.shadows != shadowMode || !Same(light.shadowStrength, strength))
                    throw new NotSupportedException("Current forward selected main-Light owner or values changed after recording.");
            }
            if (renderer.receiveShadows != receiveShadows || shadows.supportsMainLightShadows != supportsShadows || shadowEnabled(shadows) != engineShadows
                || !Same(camera.maxShadowDistance, maxDistance) || !Same(shadows.mainLightShadowCascadeBorder, border)
                || shadows.mainLightShadowCascadesCount != cascades || lights.supportsLightLayers != lightLayers)
                throw new NotSupportedException("Current forward main Light, shadow policy or camera fade inputs changed after recording.");
            if (RequiresScreenShadows)
            {
                if (shadowFrame == null || shadowDepth == null) throw new NotSupportedException("Current forward requires its actual same-frame original-depth/collector receipt.");
                profile.ValidateDepth(shadowDepth); shadowFrame.Validate(shadowDepth.Source, shadowDepth.Inputs.PrivateMaterial, current);
                if (requireUpload && shadowDepth.Inputs.LastSubmittedFrame != Time.frameCount)
                    throw new NotSupportedException("Current forward depth producer has not submitted in this camera frame.");
            }
            if (requireUpload) sh.ValidateDelivery(renderer, slot, current.camera);
            Compute(scratch);
            for (int row = 0; row < words.Length; row++) for (int lane = 0; lane < 4; lane++)
                if (!Same(words[row][lane], scratch[row][lane]))
                    throw new NotSupportedException("Current forward exact current engine words changed before submission.");
            RequireOwnedBuffers();
        }

        private static bool SameBakingOutput(LightBakingOutput current, LightBakingOutput recorded)
            => current.probeOcclusionLightIndex == recorded.probeOcclusionLightIndex
                && current.occlusionMaskChannel == recorded.occlusionMaskChannel
                && current.lightmapBakeType == recorded.lightmapBakeType
                && current.mixedLightingMode == recorded.mixedLightingMode
                && current.isBaked == recorded.isBaked;

        private void RequireOwnedBuffers()
        {
            if (retired || shBuffer == null || !shBuffer.IsValid() || RequiresStructuralValidation && copy.GetConstantBuffer("UnityLighting").value != shHandle.value
                || !profile.UsesUnshadowedCurrentInputs && (buffer == null || !buffer.IsValid() || ownedHandle.value == 0
                    || RequiresStructuralValidation && copy.GetConstantBuffer(CurrentUrpForwardAdapterProof.BufferName).value != ownedHandle.value)
                || projectionWords != null && (projectionBuffer == null || !projectionBuffer.IsValid()
                    || RequiresStructuralValidation && copy.GetConstantBuffer(CurrentUrpForwardAdapterProof.CameraBufferName).value != projectionHandle.value))
                throw new NotSupportedException("Current forward lost its owned engine buffer.");
        }

        internal void Upload(CommandBuffer command, UniversalCameraData current, bool flipped, CurrentBloomFogFrame bloom = null)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            Validate(current, false); sh.Upload(renderer, slot, current.camera);
            foreach (var field in shFields)
            {
                if (!sh.TryGetValue(field, out var value)) throw new InvalidOperationException("Current SH coefficient disappeared.");
                shWords[field.Offset / 16] = value;
            }
            if (profile.UsesUnshadowedCurrentInputs)
            {
                shWords[0] = words[2]; shWords[46] = words[1];
            }
            else
            {
                command.SetBufferData(buffer, words);
                copy.SetConstantBuffer(Shader.PropertyToID(CurrentUrpForwardAdapterProof.BufferName), buffer, 0, ForwardBufferSizeBytes);
            }
            if (profile.UsesCurrentBloomFog)
            {
                if (bloom == null || bloom.Frame != Time.frameCount || !ReferenceEquals(bloom.Camera, current) || !bloom.FogValues.HasValue)
                    throw new NotSupportedException("Current forward needs this camera's prepared bloom and fog frame.");
                shWords[48] = bloom.FogValues.Value;
                projectionWords[1] = new Vector4(bloom.Ratio.x, bloom.Ratio.y, bloom.EyeOffsets.y, 0);
                copy.SetTexture(BloomTextureId, bloom.Texture);
                uploadedBloomTexture = bloom.Texture;
            }
            if (projectionWords != null)
            {
                if (projectionWords.Length == 3) projectionWords[2].w = current.camera.orthographic ? 1f : 0f;
                projectionWords[0] = new Vector4(ProjectionSign(current, flipped), 0, 0, 0);
                uploadedFlip = flipped;
                command.SetBufferData(projectionBuffer, projectionWords);
                BindProjectionBuffer();
            }
            command.SetBufferData(shBuffer, shWords);
            copy.SetConstantBuffer(Shader.PropertyToID("UnityLighting"), shBuffer, 0, shWords.Length * 16);
            uploaded = frame;
        }
        internal void ValidateRaster(UniversalCameraData current, bool flipped)
        {
            Validate(current,true);
            if (projectionWords != null && (uploadedFlip != flipped || RequiresStructuralValidation && !Same(projectionWords[0].x,ProjectionSign(current,flipped))))
                throw new NotSupportedException("Current forward projection sign/target orientation changed before native raster setup.");
            if (profile.UsesCurrentBloomFog && (!uploadedBloomTexture || copy.GetTexture(BloomTextureId) != uploadedBloomTexture))
                throw new NotSupportedException("Current forward lost the prepared bloom source before raster setup.");
        }
        private static float ProjectionSign(UniversalCameraData current,bool flipped)
        {
            float selected=0;
            for(int eye=0;eye<2;eye++)
            {
                var source=current.GetProjectionMatrix(eye); var gpu=GL.GetGPUProjectionMatrix(source,flipped);
                var row=source.GetRow(1);var actual=gpu.GetRow(1);
                if(!Finite(row)||!Finite(actual)||row.Equals(Vector4.zero))throw new NotSupportedException("Current XR projection has no finite nonzero Y row.");
                float sign=actual.Equals(row)?1f:actual.Equals(-row)?-1f:0f;
                if(sign==0||eye!=0&&sign!=selected)throw new NotSupportedException("Current GPU projection requires more than the recognized common screen-position Y sign.");
                selected=sign;
            }
            return selected;
        }
        internal bool MatchesDepth(PreviewOriginalOpaqueDepthRegistration depth) => depth != null && depth.Source.DrawRenderer == renderer && depth.Source.Material == source;
        private void BindProjectionBuffer()
            => copy.SetConstantBuffer(Shader.PropertyToID(CurrentUrpForwardAdapterProof.CameraBufferName),
                projectionBuffer, 0, projectionWords.Length * ConstantBufferVectorSizeBytes);

        internal void Rebind()
        {
            if (retired || shBuffer == null || !shBuffer.IsValid() || !profile.UsesUnshadowedCurrentInputs && (buffer == null || !buffer.IsValid())) throw new ObjectDisposedException(nameof(PreviewCurrentUrpForwardInputs));
            copy.SetConstantBuffer(Shader.PropertyToID("UnityLighting"),shBuffer,0,shWords.Length*16);
            if (!profile.UsesUnshadowedCurrentInputs)
            {
                copy.SetConstantBuffer(Shader.PropertyToID(CurrentUrpForwardAdapterProof.BufferName),buffer,0,48);
            }
            if (projectionWords != null) BindProjectionBuffer();
        }
        internal void BindShadowFrame(PreviewOriginalOpaqueDepthRegistration depth, PreviewOriginalOpaqueDepthSemanticSelection.Frame receipt)
        {
            if (!RequiresScreenShadows) return;
            if (depth == null || receipt == null || depth.Source.DrawRenderer != renderer || depth.Source.Material != source)
                throw new NotSupportedException("Current forward shadow receiver needs its own exact original renderer/Material depth producer.");
            if (RequiresStructuralValidation || !ReferenceEquals(validatedShadowDepth, depth))
            { profile.ValidateDepth(depth); validatedShadowDepth = depth; }
            shadowDepth = depth; shadowFrame = receipt;
        }
        internal void Queued() { if (retired) throw new ObjectDisposedException(nameof(PreviewCurrentUrpForwardInputs)); queued = Time.frameCount; }
        internal void Retire() { retired = true; frame = uploaded = -1; uploadedBloomTexture = null; }
        // Called only by the registration's existing queued-command drain owner.
        internal bool TryRelease()
        {
            if (!retired || Time.frameCount <= queued) return false;
            buffer?.Dispose(); shBuffer?.Dispose(); projectionBuffer?.Dispose(); buffer = shBuffer = projectionBuffer = null; camera = null; lights = null; shadows = null; visibleLights = default; return true;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["Policy"] = "Explicit current URP17.3 main directional engine adapter; historical native words and source-native admission unfulfilled",
            ["CameraId"] = nativeCamera ? nativeCamera.GetInstanceID() : 0, ["Frame"] = frame, ["UploadFrame"] = uploaded,
            ["MainLightId"] = light ? light.GetInstanceID() : 0, ["MainLightIndex"] = mainIndex,
            ["SelectedDirectionalLightIndex"] = selectedLightIndex, ["PipelineMainLightMode"] = mainLightMode.ToString(),
            ["MainLightDisposition"] = selectedLightIndex == -1 ? "Actual URP no-main defaults from InitializeLightConstants_Common(-1)"
                : selectedLightIndex == mainIndex ? "Actual realtime directional main Light"
                : additionalLightsOmitted ? "Primary affecting realtime directional Light with URP main lighting disabled"
                    : "Actual sole affecting visible directional Light while URP main-light rendering is disabled",
            ["VisibleLightCount"] = visibleLightCount, ["RequiresScreenShadows"] = RequiresScreenShadows,
            ["FadeScaleBias"] = new[] { words[0].x, words[0].y }, ["AdditionalLightsOmitted"] = additionalLightsOmitted, ["CurrentSceneSh"] = sh.Diagnostics() };
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector4 value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);
        private static bool Same(float a, float b) => new FloatWord { Value = a }.Bits == new FloatWord { Value = b }.Bits;
        [StructLayout(LayoutKind.Explicit)] private struct FloatWord { [FieldOffset(0)] internal float Value; [FieldOffset(0)] internal int Bits; }
    }
}
