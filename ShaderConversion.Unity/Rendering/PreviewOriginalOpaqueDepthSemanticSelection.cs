using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // An explicit current-frame adapter for the private depth tuple. This does
    // not alter the older selector-only route or equate legacy/URP keyword names.
    internal static class PreviewOriginalOpaqueDepthSemanticSelection
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly Type CollectorType = typeof(UniversalRenderer).Assembly.GetType("UnityEngine.Rendering.Universal.ScreenSpaceShadows", false);
        private static readonly FieldInfo CollectorPassField = CollectorType?.GetField("m_SSShadowsPass", Fields);
        private static readonly FieldInfo CollectorMaterialField = CollectorType?.GetField("m_Material", Fields);
        private static readonly Type CollectorPassType = CollectorType?.GetNestedType("ScreenSpaceShadowsPass", BindingFlags.NonPublic);
        private static readonly FieldInfo PassMaterialField = CollectorPassType?.GetField("m_Material", Fields);
        private static readonly FieldInfo QueueField = typeof(ScriptableRenderer).GetField("m_ActiveRenderPassQueue", Fields);
        private static readonly PropertyInfo UniversalXr = typeof(UniversalCameraData).GetProperty("xrUniversal", Fields);
        private static readonly PropertyInfo LateLatch = UniversalXr?.PropertyType.GetProperty("isLateLatchEnabled", Fields);
        private static readonly Lazy<Func<UniversalCameraData, object>> ReadUniversalXr =
            new Lazy<Func<UniversalCameraData, object>>(() => PinnedUrpContract.BindPropertyGetter<UniversalCameraData, object>(UniversalXr));
        private static readonly Lazy<Func<object, bool>> ReadLateLatch =
            new Lazy<Func<object, bool>>(() => PinnedUrpContract.BindPropertyGetter<object, bool>(LateLatch));
        private static readonly string[] OtherDispatch = { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
            "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", SupportContract.Keyword };
        private static readonly string[] RequiredGlobalSelectors = { "DIRECTIONAL", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON" };
        private static readonly HashSet<string> CurrentDepthFeatures = new HashSet<string>(new[] {
            "DIRECTIONAL", "SHADOWS_SCREEN", "STEREO_INSTANCING_ON", "LIGHTPROBE_SH", "VERTEXLIGHT_ON"
        }, StringComparer.Ordinal);

        internal static void ConfigurePrivateKeywords(PreviewOriginalOpaqueDepthOwner owner, Material material)
        {
            if (!material || material == owner.Material || material.shader != owner.DepthShader)
                throw new NotSupportedException("Depth feature adaptation requires the exact separately owned private Material.");
            ConfigurePrivateKeywordScope(owner, material, owner.RequiredGlobalStates, false);
            ConfigurePrivateKeywordScope(owner, material, owner.RequiredLocalStates, true);
            foreach (string name in OtherDispatch)
            {
                var key = material.shader.keywordSpace.FindKeyword(name);
                if (key.isValid) material.SetKeyword(in key, false);
            }
        }

        private static void ConfigurePrivateKeywordScope(PreviewOriginalOpaqueDepthOwner owner, Material material,
            KeyValuePair<string, bool>[] scope, bool local)
        {
            foreach (var item in scope)
            {
                var source = owner.SourceShader.keywordSpace.FindKeyword(item.Key);
                var key = material.shader.keywordSpace.FindKeyword(item.Key);
                if (!source.isValid || !key.isValid || source.isOverridable == local || key.isOverridable != source.isOverridable)
                    throw new NotSupportedException("Depth private keyword scope differs from its original source receipt: " + item.Key);
                material.SetKeyword(in key, item.Value);
            }
        }

        private static void ValidatePrivateKeywordScope(PreviewOriginalOpaqueDepthOwner owner, Material material,
            KeyValuePair<string, bool>[] scope, bool local)
        {
            foreach (var item in scope)
            {
                var original = owner.SourceShader.keywordSpace.FindKeyword(item.Key); var key = owner.DepthShader.keywordSpace.FindKeyword(item.Key);
                if (!original.isValid || !key.isValid || original.isOverridable == local || key.isOverridable != original.isOverridable
                    || material.IsKeywordEnabled(key) != item.Value || !item.Value && key.isOverridable && Shader.IsKeywordEnabled(item.Key))
                    throw new NotSupportedException("Private original depth scope/state cannot own the exact receipt selector: " + item.Key);
                // Only this bounded current semantic adapter owns engine features.
                // Other source dimensions retain their actual effective state.
                if (!CurrentDepthFeatures.Contains(item.Key)
                    && (owner.Material.IsKeywordEnabled(original) || original.isOverridable && Shader.IsKeywordEnabled(item.Key)) != item.Value)
                    throw new NotSupportedException("Original depth has no current semantic adapter for another source feature: " + item.Key);
            }
        }

        internal static Frame Capture(RenderGraph graph, UniversalCameraData camera, UniversalLightData lights,
            UniversalShadowData shadows, UniversalResourceData resources, ScriptableRenderPass producer,
            PreviewOriginalOpaqueDepthAttachment depth, PreviewOriginalOpaqueDepthRegistration registration)
        {
            PinnedUrpContract.Validate();
            if (CollectorType == null || CollectorPassType == null || CollectorPassField == null || CollectorMaterialField == null
                || PassMaterialField == null || QueueField?.FieldType != typeof(List<ScriptableRenderPass>))
                throw new NotSupportedException("Missing genuine URP17.3 ScreenSpaceShadows collector type or pinned owner/queue fields; no substitute collector is created.");
            var features = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(camera.renderer);
            if (features == null) throw new ArgumentNullException("source");
            ScriptableRendererFeature collector = null;
            foreach (var feature in features)
            {
                if (!feature || !feature.isActive || feature.GetType() != CollectorType) continue;
                if (collector != null)
                    throw new NotSupportedException("This current depth tuple requires one genuine installed collector; none is inferred.");
                collector = feature;
            }
            if (collector == null)
                throw new NotSupportedException("This current depth tuple requires one genuine installed collector; none is inferred.");
            var pass = CollectorPassField.GetValue(collector) as ScriptableRenderPass;
            var material = CollectorMaterialField.GetValue(collector) as Material;
            var queue = (List<ScriptableRenderPass>)QueueField.GetValue(camera.renderer);
            if (pass == null || pass.GetType() != CollectorPassType || !material || PassMaterialField.GetValue(pass) as Material != material
                || !material.shader || !material.shader.isSupported || material.shader.name != "Hidden/Universal Render Pipeline/ScreenSpaceShadows"
                || pass.renderPassEvent != (RenderPassEvent)((int)RenderPassEvent.AfterRenderingPrePasses + 1)
                || (pass.input & ScriptableRenderPassInput.Depth) == 0 || queue == null
                || queue.IndexOf(producer) < 0 || queue.IndexOf(pass) <= queue.IndexOf(producer)
                || !resources.cameraDepthTexture.Equals(depth.FrameOwnedDepth))
                throw new NotSupportedException("The genuine collector is not the exact current queued post-depth pass/Material or does not consume this frame's camera depth.");
            int index = lights.mainLightIndex;
            if (index < 0 || index >= lights.visibleLights.Length || !shadows.supportsMainLightShadows)
                throw new NotSupportedException("Original DIRECTIONAL/SHADOWS_SCREEN tuple has no current shadowing main-Light producer.");
            var visible = lights.visibleLights[index]; var light = visible.light;
            if (!light || !light.isActiveAndEnabled || visible.lightType != LightType.Directional || light.type != LightType.Directional
                || light.cookie || light.shadows == LightShadows.None || light.shadowStrength <= 0)
                throw new NotSupportedException("Original DIRECTIONAL/SHADOWS_SCREEN tuple requires the actual non-cookie directional shadowing main Light.");
            var atlas = resources.mainShadowsTexture;
            if (!atlas.IsValid()) throw new NotSupportedException("The genuine collector has no frame-owned main-Light shadow atlas.");
            var info = graph.GetRenderTargetInfo(atlas);
            if (info.width <= 1 || info.height <= 1 || info.volumeDepth != 1 || info.msaaSamples != 1
                || !GraphicsFormatUtility.IsDepthFormat(info.format)
                || graph.GetTextureDesc(atlas).dimension != TextureDimension.Tex2D)
                throw new NotSupportedException("The current main-Light atlas is empty or outside the installed collector's actual 2D layout.");
            if (shadows.mainLightShadowCascadesCount < 1 || shadows.mainLightShadowCascadesCount > 4)
                throw new NotSupportedException("The genuine current collector has no bounded actual directional cascade count.");
            var frame = new Frame(registration, camera, lights, shadows, collector, pass, material, features, queue, producer,
                depth, atlas, info.width, info.height, info.format, visible, index);
            frame.Validate(registration.Source, registration.Inputs.PrivateMaterial, camera);
            return frame;
        }

        internal sealed class Frame
        {
            private readonly PreviewOriginalOpaqueDepthRegistration registration;
            private readonly UniversalCameraData camera;
            private readonly Camera nativeCamera;
            private readonly UniversalLightData lights;
            private readonly UniversalShadowData shadows;
            private readonly ScriptableRenderer renderer;
            private readonly ScriptableRendererFeature collector;
            private readonly ScriptableRenderPass collectorPass, producer;
            private readonly Material collectorMaterial;
            private readonly Shader collectorShader;
            private readonly List<ScriptableRendererFeature> features;
            private readonly List<ScriptableRenderPass> queue;
            private readonly PreviewOriginalOpaqueDepthAttachment depth;
            private readonly TextureHandle atlas;
            private readonly VisibleLight visible;
            private readonly Light light;
            private readonly int frame, mainIndex, atlasWidth, atlasHeight, cascades, lightMask;
            private readonly GraphicsFormat atlasFormat;
            private readonly int lightLayers;
            private readonly bool supportsLightLayers;
            private readonly Matrix4x4 lightTransform;
            private readonly LightShadows shadowMode;
            private readonly float strength;
            internal Frame(PreviewOriginalOpaqueDepthRegistration registration, UniversalCameraData camera, UniversalLightData lights,
                UniversalShadowData shadows, ScriptableRendererFeature collector, ScriptableRenderPass collectorPass, Material collectorMaterial,
                List<ScriptableRendererFeature> features, List<ScriptableRenderPass> queue, ScriptableRenderPass producer,
                PreviewOriginalOpaqueDepthAttachment depth, TextureHandle atlas, int atlasWidth, int atlasHeight, GraphicsFormat atlasFormat, VisibleLight visible, int mainIndex)
            {
                this.registration = registration; this.camera = camera; nativeCamera = camera.camera; renderer = camera.renderer;
                this.lights = lights; this.shadows = shadows; this.collector = collector; this.collectorPass = collectorPass;
                this.collectorMaterial = collectorMaterial; collectorShader = collectorMaterial.shader;
                this.features = features; this.queue = queue; this.producer = producer; this.depth = depth; this.atlas = atlas;
                this.atlasWidth = atlasWidth; this.atlasHeight = atlasHeight; this.atlasFormat = atlasFormat; this.visible = visible; light = visible.light;
                this.mainIndex = mainIndex; frame = Time.frameCount; lightTransform = light.transform.localToWorldMatrix;
                shadowMode = light.shadows; strength = light.shadowStrength;
                cascades = shadows.mainLightShadowCascadesCount; lightMask = light.cullingMask;
                lightLayers = light.renderingLayerMask; supportsLightLayers = lights.supportsLightLayers;
            }
            internal Material PrivateMaterial => registration.Inputs.PrivateMaterial;
            internal PreviewOriginalOpaqueDepthAttachment DepthAttachment => depth;
            internal void Validate(PreviewOriginalOpaqueDepthOwner owner, Material material, UniversalCameraData current)
            {
                registration.ValidateSource();
                if (current == null) throw new NotSupportedException("Original depth has no current camera frame.");
                if (UniversalXr == null || LateLatch?.PropertyType != typeof(bool))
                    throw new NotSupportedException("Current native eye packing lacks the pinned URP late-latch contract.");
                object xr = ReadUniversalXr.Value(current);
                if (owner.Programs.NativeStereo == null)
                {
                    if (xr == null || ReadLateLatch.Value(xr) || current.xr.supportsFoveatedRendering)
                        throw new NotSupportedException("Original private VP banks require the current unlatched, uniform paired-camera producer; no private late-latch/foveation provider is supplied.");
                }
                else
                {
                    if (xr == null || current.xr.supportsFoveatedRendering)
                        throw new NotSupportedException("Native stereo depth still requires the actual uniform paired-camera producer; foveation remains unsupported.");
                    registration.Inputs.ValidateNativeStereoInputs(current);
                }
                if (registration.IsSuspended || registration.Source != owner || !ReferenceEquals(camera, current) || current.camera != nativeCamera
                    || current.renderer != renderer || frame != Time.frameCount || !nativeCamera || !nativeCamera.isActiveAndEnabled
                    || current.renderType != CameraRenderType.Base || !current.xr.enabled || !current.xr.singlePassEnabled || current.xr.viewCount != 2
                    || SystemInfo.supportsMultiview || !owner.AuthoredReceiveShadows || owner.Material.enableInstancing
                    || lights.mainLightIndex != mainIndex || mainIndex >= lights.visibleLights.Length || !shadows.supportsMainLightShadows
                    || lights.visibleLights[mainIndex].light != light || lights.visibleLights[mainIndex].lightType != LightType.Directional
                    || !lights.visibleLights[mainIndex].localToWorldMatrix.Equals(visible.localToWorldMatrix)
                    || shadows.mainLightShadowCascadesCount != cascades || lights.supportsLightLayers != supportsLightLayers
                    || !light || !light.isActiveAndEnabled || light.type != LightType.Directional || light.cookie
                    || light.shadows != shadowMode || light.shadowStrength != strength || strength <= 0 || float.IsNaN(strength) || float.IsInfinity(strength)
                    || light.cullingMask != lightMask || light.renderingLayerMask != lightLayers
                    || (lightMask & (1 << owner.DrawRenderer.gameObject.layer)) == 0
                    || supportsLightLayers && (unchecked((uint)lightLayers) & owner.DrawRenderer.renderingLayerMask) == 0
                    || !light.transform.localToWorldMatrix.Equals(lightTransform)
                    || !ReferenceEquals(PinnedUrpContract.FeatureList.GetValue(renderer), features) || !features.Contains(collector)
                    || !collector || !collector.isActive || CollectorPassField.GetValue(collector) != collectorPass
                    || CollectorMaterialField.GetValue(collector) as Material != collectorMaterial || !collectorMaterial
                    || collectorMaterial.shader != collectorShader || !collectorShader || !collectorShader.isSupported
                    || PassMaterialField.GetValue(collectorPass) as Material != collectorMaterial
                    || !ReferenceEquals(QueueField.GetValue(renderer), queue) || queue.IndexOf(producer) < 0
                    || queue.IndexOf(collectorPass) <= queue.IndexOf(producer)
                    || producer.renderPassEvent != RenderPassEvent.AfterRenderingPrePasses
                    || collectorPass.renderPassEvent != (RenderPassEvent)((int)RenderPassEvent.AfterRenderingPrePasses + 1)
                    || (collectorPass.input & ScriptableRenderPassInput.Depth) == 0)
                    throw new NotSupportedException("Original depth semantic association lost its exact live source, paired camera, directional Light or queued genuine collector.");
                PinnedUrpContract.ValidateRenderer(renderer, true, true);
                foreach (string required in RequiredGlobalSelectors)
                    if (!owner.Programs.RequiredGlobalStates.TryGetValue(required, out bool enabled) || !enabled)
                        throw new NotSupportedException("This current depth producer has no exact required source selector association: " + required);
                if (!material || material != registration.Inputs.PrivateMaterial || material.shader != owner.DepthShader || material.enableInstancing)
                    throw new NotSupportedException("Original depth semantic association lost its separately owned private Material.");
                ValidatePrivateKeywordScope(owner, material, owner.RequiredGlobalStates, false);
                ValidatePrivateKeywordScope(owner, material, owner.RequiredLocalStates, true);
                foreach (string name in OtherDispatch)
                    if (material.IsKeywordEnabled(name) || Shader.IsKeywordEnabled(name))
                        throw new NotSupportedException("Original depth cannot replace a conflicting current dispatch/compatibility selector: " + name);
                // Complete original banks/read masks remain required. Missing values may use
                // zero-only private storage only when the exact original/emitted depth-role
                // proof establishes that the complete field cannot affect raster outputs.
            }
            internal void ValidateAtlasAllocation()
            {
                RTHandle target = atlas;
                if (target?.rt == null || !target.rt.IsCreated() || target.rt.width != atlasWidth || target.rt.height != atlasHeight
                    || target.rt.depthStencilFormat != atlasFormat
                    || target.rt.dimension != TextureDimension.Tex2D || target.rt.volumeDepth != 1 || target.rt.antiAliasing != 1)
                    throw new NotSupportedException("The genuine collector lost its captured main-Light atlas allocation.");
            }
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
                ["Frame"] = frame, ["CameraId"] = nativeCamera ? nativeCamera.GetInstanceID() : 0,
                ["MainLightId"] = light ? light.GetInstanceID() : 0, ["MainLightIndex"] = mainIndex,
                ["CollectorFeatureId"] = collector ? collector.GetInstanceID() : 0,
                ["CollectorMaterialId"] = collectorMaterial ? collectorMaterial.GetInstanceID() : 0,
                ["CollectorOwnership"] = "ExistingInstalledFeature",
                ["DepthEvent"] = (int)producer.renderPassEvent, ["CollectorEvent"] = (int)collectorPass.renderPassEvent,
                ["GenuineCollectorQueued"] = true, ["CollectorExecutionObserved"] = false,
                ["LightProvenanceAuthenticated"] = false, ["CurrentMainLightObservedThroughCameraCull"] = true,
                ["OriginalMaterialAndGlobalKeywordsMutated"] = false, ["RawAtlasUsedAsScreenAttenuation"] = false,
                ["NativeStereoViewBufferSelected"] = registration.Inputs.UsesNativeStereoViewBuffer,
                ["LegacySamplerOrFadeProvided"] = false, ["RuntimeAdmissionAllowed"] = false
            };
        }
    }
}
