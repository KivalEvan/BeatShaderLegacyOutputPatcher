using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Execution authority for one owned classic RendererList helper. The cold
    // DirectStatic shader proof alone does not authorize native per-object inputs.
    internal sealed class PreparedMonoRendererListReceipt
    {
        internal const uint ClassicBatchLayerMask = 1u;

        private sealed class GpuDrivenAccess
        {
            internal readonly Func<Renderer, bool> Get;
            internal readonly Action<Renderer, bool> Set;
            internal GpuDrivenAccess()
            {
                PinnedUrpContract.Validate();
                var property = typeof(Renderer).GetProperty("allowGPUDrivenRendering",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var get = property?.GetGetMethod(true);
                var set = property?.GetSetMethod(true);
                if (property?.DeclaringType != typeof(Renderer) || property.PropertyType != typeof(bool)
                    || property.GetIndexParameters().Length != 0 || get == null || set == null
                    || get.DeclaringType != typeof(Renderer) || set.DeclaringType != typeof(Renderer)
                    || get.IsStatic || set.IsStatic || get.ReturnType != typeof(bool) || get.GetParameters().Length != 0
                    || set.ReturnType != typeof(void) || set.GetParameters().Length != 1 || set.GetParameters()[0].ParameterType != typeof(bool))
                    throw new NotSupportedException("Pinned Renderer.allowGPUDrivenRendering accessors are unavailable.");
                try
                {
                    Get = (Func<Renderer, bool>)Delegate.CreateDelegate(typeof(Func<Renderer, bool>), get);
                    Set = (Action<Renderer, bool>)Delegate.CreateDelegate(typeof(Action<Renderer, bool>), set);
                }
                catch (Exception error)
                { throw new NotSupportedException("Pinned Renderer.allowGPUDrivenRendering accessors cannot be bound.", error); }
            }
        }

        private static readonly Lazy<GpuDrivenAccess> GpuDriven = new Lazy<GpuDrivenAccess>(() => new GpuDrivenAccess());
        private readonly PreparedMonoCameraRoleBinding role;
        private readonly PreviewNativeReflectionInputs owner;
        private readonly MeshRenderer renderer;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly Material copy;
        private readonly Shader shader;
        private readonly Camera camera;
        private readonly uint renderingLayerMask;
        private readonly ShaderTagId tag, unusedTag;
        private readonly PerObjectData perObjectData;
        private readonly GpuDrivenAccess gpuDriven;
        private UniversalCameraData producer;
        private int preparedFrame = -1;
        private long execution;
        private bool retired, bound;

        internal PreparedMonoRendererListReceipt(PreviewMonoShaderContract contract, PreviewNativeReflectionInputs owner, Material copy)
        {
            role = contract?.CurrentUrpForward?.MonoCameraRole;
            if (role == null || !role.Camera || owner == null || !(owner.Renderer is MeshRenderer helper)
                || owner.CameraContext != role.Camera || !owner.SourceRenderer || helper == owner.SourceRenderer
                || contract.PassIndex != 0 || contract.PrimaryPassCount != 1 || !copy || copy.shader != role.MonoShader)
                throw new NotSupportedException("A mono RendererList requires its exact camera-bound static current-forward helper and private Material/pass.");
            contract.CurrentUrpForward.Validate(contract, copy);
            owner.Validate();
            this.owner = owner; renderer = helper; this.copy = copy; shader = role.MonoShader; camera = role.Camera;
            filter = renderer.GetComponent<MeshFilter>(); mesh = filter ? filter.sharedMesh : null;
            var materials = renderer.sharedMaterials;
            renderingLayerMask = contract.CurrentUrpForward.RenderingLayerMask;
            tag = new ShaderTagId(PreviewCurrentUrpForwardArtifact.CameraTag);
            unusedTag = new DrawingSettings(tag, default(SortingSettings)).GetShaderPassName(1);
            if (!filter || !mesh || mesh.subMeshCount != 1 || materials.Length != 1 || materials[0] != copy
                || renderer.additionalVertexStreams || renderer.isPartOfStaticBatch || renderingLayerMask == 0
                || (renderingLayerMask & (renderingLayerMask - 1)) != 0 || (renderer.renderingLayerMask & renderingLayerMask) == 0
                || shader.subshaderCount != 1 || shader.passCount != 1 || shader.GetPassCountInSubshader(0) != 1
                || shader.FindPassTagValue(0, new ShaderTagId("LightMode")) != tag
                || new ShaderTagId(PreviewNativePassProjection.RendererListMode(contract.NativeLightMode)) != tag)
                throw new NotSupportedException("The mono RendererList lost its sole private pass, exact owned static geometry or reserved rendering-layer route.");
            perObjectData = LegacyNativePerDrawServices.ApplyPerObjectData(default(DrawingSettings),
                GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset,
                contract.CurrentUrpForward.NativePerObjectData).perObjectData;
            gpuDriven = GpuDriven.Value;
            gpuDriven.Set(renderer, false);
            if (gpuDriven.Get(renderer))
                throw new NotSupportedException("The owned mono helper did not leave the pinned GPU-driven renderer path.");
        }

        internal void RequireBinding(PreparedMonoCameraArtifact artifact, Camera target, Material material, Shader mono)
        {
            if (!ReferenceEquals(role.Artifact, artifact) || target != camera || material != copy || mono != shader)
                throw new NotSupportedException("Mono aliases and their RendererList receipt must retain the same exact admitted role and objects.");
        }

        internal long Prepare(UniversalCameraData actualCamera, DrawingSettings settings, FilteringSettings filtering)
        {
            RequireCamera(actualCamera);
            if (bound || settings.enableInstancing || settings.enableDynamicBatching || settings.overrideMaterial || settings.overrideShader
                || settings.perObjectData != perObjectData || settings.GetShaderPassName(0) != tag
                || filtering.batchLayerMask != ClassicBatchLayerMask || filtering.renderingLayerMask != renderingLayerMask
                || filtering.layerMask != camera.cullingMask || !filtering.renderQueueRange.Equals(RenderQueueRange.opaque))
                throw new NotSupportedException("Mono RendererList execution requires the exact private classic non-instanced opaque list and native per-object inputs.");
            for (int index = 1; index < DrawingSettings.maxShaderPasses; index++)
                if (settings.GetShaderPassName(index) != unusedTag)
                    throw new NotSupportedException("A mono RendererList cannot select another private or stock pass.");
            execution = checked(execution + 1);
            producer = actualCamera; preparedFrame = Time.frameCount;
            return execution;
        }

        internal void Validate(UniversalCameraData actualCamera, long expectedExecution)
        {
            RequireCamera(actualCamera);
            if (!ReferenceEquals(producer, actualCamera) || preparedFrame != Time.frameCount || expectedExecution <= 0 || execution != expectedExecution)
                throw new NotSupportedException("The mono RendererList lost its exact current-camera/frame execution receipt.");
        }

        internal void BeginBinding(UniversalCameraData actualCamera, long expectedExecution)
        {
            Validate(actualCamera, expectedExecution);
            if (bound) throw new NotSupportedException("The mono RendererList aliases already have a live binding.");
            bound = true;
        }

        internal void EndBinding(UniversalCameraData actualCamera, long expectedExecution)
        {
            if (!bound || !ReferenceEquals(producer, actualCamera) || execution != expectedExecution)
                throw new NotSupportedException("Mono RendererList cleanup belongs to another execution.");
            bound = false;
        }

        private void RequireCamera(UniversalCameraData actualCamera)
        {
            if (retired || owner.IsRetired || !PreviewPreparedMonoCameraInputs.HasLiveSubmission(actualCamera, camera)
                || !ReferenceEquals(owner.Renderer, renderer) || owner.CameraContext != camera || !renderer || !filter || !mesh || !copy || !shader
                || copy.shader != shader || (renderer.renderingLayerMask & renderingLayerMask) == 0 || gpuDriven.Get(renderer)
                || renderer.forceRenderingOff != !owner.SourceActive || actualCamera.xr.enabled || actualCamera.renderType != CameraRenderType.Base
                || !actualCamera.isDefaultViewport || camera.allowDynamicResolution || actualCamera.cameraTargetDescriptor.dimension != TextureDimension.Tex2D
                || actualCamera.cameraTargetDescriptor.volumeDepth != 1 || actualCamera.cameraTargetDescriptor.width <= 0
                || actualCamera.cameraTargetDescriptor.height <= 0 || actualCamera.cameraTargetDescriptor.useDynamicScale
                || actualCamera.cameraTargetDescriptor.useDynamicScaleExplicit)
                throw new NotSupportedException("The mono RendererList needs its live gated helper and exact actual non-XR Base Tex2D camera.");
        }

        internal void Retire() { retired = true; }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["CameraId"] = camera ? camera.GetInstanceID() : 0, ["HelperRendererId"] = renderer ? renderer.GetInstanceID() : 0,
            ["MeshId"] = mesh ? mesh.GetInstanceID() : 0, ["MaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["PrivateTag"] = tag.name, ["RenderingLayerMask"] = renderingLayerMask, ["BatchLayerMask"] = ClassicBatchLayerMask,
            ["GpuDrivenHelperOptOut"] = true, ["ExcludesPinnedGrdBatchLayers"] = new[] { 28, 29 },
            ["UniversalBrgExclusionClaimed"] = false, ["PerObjectData"] = perObjectData.ToString(),
            ["Frame"] = preparedFrame, ["Execution"] = execution, ["Bound"] = bound, ["Retired"] = retired
        };
    }
}
