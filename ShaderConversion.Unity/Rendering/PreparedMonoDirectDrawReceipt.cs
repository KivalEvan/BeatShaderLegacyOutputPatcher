using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Native object/material inheritance stays on its original DrawRenderer path.
    // The separate mono shader proof is conditional on this exact non-instanced command.
    internal sealed class PreparedMonoDirectDrawReceipt
    {
        private readonly PreparedMonoCameraRoleBinding role;
        private readonly PreviewMonoShaderContract contract;
        private readonly MeshRenderer renderer;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly Material source, copy;
        private readonly Camera camera;
        private readonly PreviewNativeStaticMeshInputs nativeInputs;
        private readonly PreparedMonoCaptureSlot captureSlot;
        private readonly int materialSlot, submesh;
        private UniversalCameraData producer;
        private long execution;
        private int frame = -1;
        private bool retired;

        internal PreparedMonoDirectDrawReceipt(PreviewMonoShaderContract contract, PreviewMonoShaderRegistration.RendererState state,
            int slot, Material source, Material copy,
            PreviewNativeStaticMeshInputs nativeInputs)
        {
            renderer = state.Renderer as MeshRenderer;
            role = contract?.NativeAuthoredCamera?.MonoCameraRole;
            if (role == null || !role.Camera || !renderer || renderer.GetType() != typeof(MeshRenderer)
                || !source || !copy || copy == source || copy.shader != role.MonoShader
                || contract.CurrentUrpForward != null || !contract.NativeRendererPropertyBlocks
                || !NativeAuthoredCameraRole.HasPreparedPassShape(contract) || contract.Capture != null)
                throw new NotSupportedException("A native mono receipt requires its exact ordered native-authored MeshRenderer binding.");
            this.contract = contract; this.source = source; this.copy = copy; camera = role.Camera;
            this.nativeInputs = nativeInputs;
            filter = renderer.GetComponent<MeshFilter>(); mesh = filter ? filter.sharedMesh : null;
            var materials = state.Originals;
            if (!mesh || mesh != state.Mesh || mesh.subMeshCount < 1 || materials.Length < mesh.subMeshCount
                || slot < 0 || slot >= materials.Length || materials[slot] != source
                || renderer.additionalVertexStreams || renderer.isPartOfStaticBatch || renderer.HasPropertyBlock()
                || !renderer.forceRenderingOff || source.enableInstancing && !contract.HasPreparedNativeCameraStaticCapability || copy.enableInstancing)
                throw new NotSupportedException("Native mono direct execution requires its unchanged suppressed nonbatched source slot.");
            materialSlot = slot;
            submesh = Math.Min(slot, mesh.subMeshCount - 1);
            NativeAuthoredCameraRole.RequireMesh(mesh, contract, nativeInputs);
            role.Artifact.RequireConfiguredCopy(copy, role.MonoShader);
        }

        internal PreparedMonoDirectDrawReceipt(PreviewMonoShaderContract contract, PreparedMonoCaptureSlot slot,
            Material source, Material copy)
        {
            if (slot == null || !slot.Supports(contract) || slot.Source != source || !slot.Role.Camera
                || contract.NativeAuthoredCamera != null || contract.CurrentUrpForward != null
                || contract.PreparedCaptureOrdinaryDispatch != null)
                throw new NotSupportedException("A mono capture direct command requires its distinct complete-array slot authority.");
            this.contract = contract; captureSlot = slot; role = slot.Role;
            renderer = slot.Renderer; mesh = slot.Mesh; submesh = slot.Submesh;
            this.source = source; this.copy = copy; camera = role.Camera;
            filter = renderer.GetComponent<MeshFilter>();
            slot.ValidateCopy(copy);
            NativeAuthoredCameraRole.RequireMesh(mesh, contract, slot);
        }
        internal void RequireBinding(PreparedMonoCameraArtifact artifact, Camera target, Material material, Shader shader)
        {
            if (!ReferenceEquals(artifact, role.Artifact) || target != camera || material != copy || shader != role.MonoShader)
                throw new NotSupportedException("Native mono aliases and their direct command must retain the same exact role and objects.");
        }
        internal long Prepare(UniversalCameraData actual, PreviewMonoShaderRegistration.Draw draw)
        {
            RequireDraw(actual, draw); producer = actual; frame = Time.frameCount; return execution = checked(execution + 1);
        }
        internal void Validate(UniversalCameraData actual, long token)
        {
            RequireCamera(actual);
            if (!ReferenceEquals(producer, actual) || frame != Time.frameCount || token <= 0 || token != execution)
                throw new NotSupportedException("Native mono direct execution lost its exact actual camera/frame receipt.");
        }
        internal void Submit(RasterCommandBuffer command, UniversalCameraData actual, PreviewMonoShaderRegistration.Draw draw,
            PreviewPreparedMonoCameraInputs inputs, long token)
        {
            Validate(actual, token); RequireDraw(actual, draw);
            bool bound = false, retained = false;
            try
            {
                bound = true; inputs.BindForDirectStaticDraw(command, actual, this, token);
                inputs.RetainSubmission(token); retained = true;
                command.DrawRenderer(renderer, copy, submesh, draw.PassIndex);
            }
            finally
            {
                try { if (retained) inputs.ReleaseSubmission(); }
                finally { if (bound) inputs.Unbind(command, actual, token); }
            }
        }
        private void RequireDraw(UniversalCameraData actual, PreviewMonoShaderRegistration.Draw draw)
        {
            RequireCamera(actual);
            if (captureSlot != null)
            {
                captureSlot.RequireSubmission(draw);
                if (draw.Renderer != renderer || draw.State.Mesh != mesh || draw.Source != source || draw.Material != copy
                    || draw.Slot != captureSlot.Slot || draw.Submesh != submesh || draw.PassIndex != contract.PassIndex
                    || !draw.NativeStaticRenderer || draw.NativeNullableStatic || draw.NativeSkinned || draw.NativeParticle
                    || draw.NativeLine || draw.NativeTrail || draw.NativeReflection || draw.NativeStaticMeshInputs != null
                    || !ReferenceEquals(draw.Bindings?.Contract, contract) || !ReferenceEquals(draw.Bindings.MonoDirectDraw, this))
                    throw new NotSupportedException("Mono capture submission does not match its complete admitted array slot.");
                return;
            }
            if (draw == null || draw.Renderer != renderer || draw.State.Mesh != mesh || draw.Source != source || draw.Material != copy
                || draw.Slot != materialSlot || draw.Submesh != submesh || draw.PassIndex != contract.PassIndex || !draw.NativeStaticRenderer
                || draw.NativeSkinned || draw.NativeParticle || draw.NativeLine || draw.NativeTrail || draw.NativeReflection
                || !ReferenceEquals(draw.NativeStaticMeshInputs, nativeInputs)
                || !ReferenceEquals(draw.Bindings?.Contract, contract) || !ReferenceEquals(draw.Bindings?.MonoDirectDraw, this))
                throw new NotSupportedException("Native mono direct submission does not match its admitted complete source draw.");
        }
        private void RequireCamera(UniversalCameraData actual)
        {
            if (retired || !PreviewPreparedMonoCameraInputs.HasLiveSubmission(actual, camera) || actual.xr.enabled
                || actual.renderType != CameraRenderType.Base || !actual.isDefaultViewport || camera.allowDynamicResolution
                || actual.cameraTargetDescriptor.dimension != TextureDimension.Tex2D || actual.cameraTargetDescriptor.volumeDepth != 1
                || actual.cameraTargetDescriptor.useDynamicScale || actual.cameraTargetDescriptor.useDynamicScaleExplicit
                || !renderer || !filter || filter.sharedMesh != mesh || !mesh || !source || !copy
                || copy.shader != role.MonoShader || source.enableInstancing
                    && !(captureSlot != null ? captureSlot.Supports(contract) : contract.HasPreparedNativeCameraStaticCapability)
                || copy.enableInstancing || !renderer.forceRenderingOff)
                throw new NotSupportedException("Native mono direct submission needs its live suppressed source and actual fixed mono Base camera.");
        }
        internal void Retire() { retired = true; }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["CameraId"] = camera ? camera.GetInstanceID() : 0, ["RendererId"] = renderer ? renderer.GetInstanceID() : 0,
            ["MeshId"] = mesh ? mesh.GetInstanceID() : 0, ["MaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["Execution"] = execution, ["Frame"] = frame, ["Retired"] = retired,
            ["ExecutionPassIndex"] = contract.PassIndex,
            ["SourcePassIndex"] = captureSlot != null ? role.Artifact.Proof.RetainedCapture.SourceOrdinaryPassIndex : contract.NativeAuthoredCamera.SourcePassIndex,
            ["RetainedMonoCapture"] = captureSlot != null, ["Submesh"] = submesh,
            ["Command"] = "DrawRenderer(original renderer, owned Material, submesh" + submesh + ", pass" + contract.PassIndex + "); instance multiplier1"
        };
    }
}
