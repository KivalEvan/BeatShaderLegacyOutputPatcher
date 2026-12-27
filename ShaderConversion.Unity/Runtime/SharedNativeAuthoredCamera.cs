using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRegistration
    {
        private readonly Dictionary<Renderer, RetainedCameraShadowGuard> nativeAuthoredShadowGuards
            = new Dictionary<Renderer, RetainedCameraShadowGuard>();
        private UniversalLightData nativeAuthoredVisibleLights;
        private Camera nativeAuthoredCamera;
        private int nativeAuthoredFrame = -1;
        private bool nativeAuthoredActiveStereo;
        internal bool HasNativeAuthoredCamera => nativeAuthoredShadowGuards.Count != 0;

        internal void InitializeNativeAuthoredCamera()
        {
            // The sealed current-line family has one unlit pass, no fallback and no
            // light/shadow inputs. Its native line guard still preserves cast/receive flags.
            // Neither named fallbacks nor omitted casters are submitted by the controlled DrawRenderer route;
            // the force-off source excludes every ordinary shadow/depth pass. Admit that
            // narrower execution proof only while the complete source array stays owned-off.
            foreach (var draw in draws.Where(draw => draw.Bindings?.Contract.NativeAuthoredCamera != null
                && draw.Bindings.Contract.CurrentMonoLineDepth == null))
                if (!nativeAuthoredShadowGuards.ContainsKey(draw.Renderer))
                {
                    bool noShadow = CompleteArrayHasNoShadowPassOrInputs(draw.State);
                    bool forceOffShadowless = !noShadow && CompleteArrayHasProvenForceOffShadowlessExecution(draw.State);
                    nativeAuthoredShadowGuards.Add(draw.Renderer,
                        new RetainedCameraShadowGuard(draw.Renderer, noShadow || forceOffShadowless, forceOffShadowless));
                }
            ValidateNativeAuthoredOwners();
        }
        private static bool CompleteArrayHasProvenForceOffShadowlessExecution(RendererState state)
        {
            if (!state.Renderer || !state.Renderer.forceRenderingOff) return false;
            if (state.Originals.Length == 1 && state.Draws.Length > 1)
            {
                // Only the exact ordered family owns the entire source slot. A
                // separate draw outside this sequence could still receive shadows.
                var first = state.Draws[0].Bindings?.Contract.NativeCameraExecutionArtifact;
                if (!(first is OriginalSpiStaticCameraArtifact) || first.ExecutionPassCount != state.Draws.Length) return false;
                for (int pass = 0; pass < state.Draws.Length; pass++)
                {
                    var draw = state.Draws[pass];
                    var contract = draw.Bindings?.Contract;
                    if (draw.Slot != 0 || !draw.Source || draw.Source != state.Originals[0]
                        || contract?.PassIndex != pass || !first.OwnsExecutionContract(contract)
                        || contract.NativeAuthoredCamera?.SuppressesForceOffShadowlessExecution != true
                        || PreviewMonoShaderContract.HasShadowOrLightmapExecutionInputs(contract)) return false;
                }
                return true;
            }
            if (state.Draws.Length != state.Originals.Length) return false;
            for (int slot = 0; slot < state.Originals.Length; slot++)
            {
                var draw = state.Draws[slot];
                if (draw.Slot != slot || !draw.Source || draw.Source != state.Originals[slot]
                    || draw.Bindings?.Contract.NativeAuthoredCamera?.SuppressesForceOffShadowlessExecution != true) return false;
            }
            return true;
        }
        private static bool CompleteArrayHasNoShadowPassOrInputs(RendererState state)
        {
            if (state.Draws.Length != state.Originals.Length) return false;
            for (int slot = 0; slot < state.Originals.Length; slot++)
            {
                var draw = state.Draws[slot];
                if (draw.Slot != slot || !draw.Source || draw.Source != state.Originals[slot]
                    || draw.Bindings?.Contract.NativeAuthoredCamera?.HasNoShadowPassOrInputs != true)
                    return false;
            }
            return true;
        }
        private void ValidateNativeAuthoredOwners()
        {
            Validate();
            foreach (var draw in draws.Where(draw => draw.Bindings?.Contract.NativeAuthoredCamera != null))
            {
                bool nativeSkinnedGroups = draw.Bindings.HasPreparedNativeAuthoredSkinnedSlot;
                bool currentLineDepth = draw.NativeLine && draw.Bindings.Contract.CurrentMonoLineDepth != null;
                if (!registeredRoot || !draw.Renderer || !(currentLineDepth || draw.Renderer is MeshRenderer || nativeSkinnedGroups && draw.Renderer is SkinnedMeshRenderer)
                    || draw.Renderer.transform != registeredRoot.transform && !draw.Renderer.transform.IsChildOf(registeredRoot.transform)
                    || !draw.Renderer.forceRenderingOff)
                    throw new NotSupportedException("Native-authored camera execution lost its complete owned source suppression.");
                if (nativeSkinnedGroups) draw.Bindings.ValidatePreparedNativeAuthoredSkinnedSlot(draw.Renderer, draw.Slot);
                else draw.Bindings.Contract.NativeAuthoredCamera.Validate(draw.Bindings.Contract, draw.Source);
                if (currentLineDepth)
                    draw.Bindings.Contract.CurrentMonoLineDepth.RequireRenderer((LineRenderer)draw.Renderer, draw.Bindings.Contract, draw.Source);
                draw.Bindings.ValidateManualNativeAuthoredPrimaryBeforeCull();
                if (!currentLineDepth)
                {
                    INativeMeshInputReceipt nativeInputs = draw.NativeStaticMeshInputs;
                    if (nativeInputs == null && draw.Bindings.Contract.NativeVertexInputInheritance?.Matches(draw.Bindings.Contract) == true)
                        nativeInputs = draw.Bindings.NativeAuthoredSkinnedInputReceipt;
                    NativeAuthoredCameraRole.RequireMesh(draw.State.Mesh, draw.Bindings.Contract, nativeInputs);
                }
            }
        }
        internal void PrepareNativeAuthoredBeforeCull(Camera camera, ref SceneLightSnapshot lights)
        {
            if (!HasNativeAuthoredCamera || IsQuarantinedSharedCurrentForward) return;
            if (RequiresStructuralValidation) ValidateNativeAuthoredOwners();
            foreach (var draw in draws)
                if (draw.Bindings?.Contract.NativeAuthoredCamera != null)
                {
                    var contract = draw.Bindings.Contract;
                    if (contract.StaticCameraInputOwners != null)
                    {
                        if (!draw.Renderer || draw.State.StaticPropertyBlocks == null)
                            throw new NotSupportedException("Static camera inputs lost their original renderer or slot guard.");
                        // A block can contain unrelated values or be empty. The slot
                        // guard already knows which inputs are owned by this pass.
                        if (!RequiresStructuralValidation && draw.Renderer.HasPropertyBlock())
                            draw.State.StaticPropertyBlocks.Validate(draw.Renderer);
                        if ((contract.UsesDisabledStaticVolume || contract.UsesStaticSceneSh)
                            && !PreviewCurrentSceneShInputs.HasNonProxyInputs(draw.Renderer))
                            throw new NotSupportedException("Static native camera lighting acquired a probe override or lightmap.");
                    }
                    draw.Bindings.ValidateNativeAuthoredSelection(camera);
                }
            nativeAuthoredVisibleLights = null; nativeAuthoredFrame = -1;
            foreach (var guard in nativeAuthoredShadowGuards.Values)
                if (guard.Active)
                {
                    if (!lights.IsValid) lights = OriginalShadowDemandScope.SnapshotActiveSceneLights();
                    guard.BeforeCull(camera, lights);
                }
        }
        internal void RecordNativeAuthoredFrame(UniversalCameraData camera, UniversalLightData lights)
        {
            if (!HasNativeAuthoredCamera || IsQuarantinedSharedCurrentForward) return;
            nativeAuthoredVisibleLights = lights; nativeAuthoredCamera = camera.camera; nativeAuthoredFrame = Time.frameCount;
            nativeAuthoredActiveStereo = camera.xr.enabled;
            ValidateNativeAuthoredFrame(camera.camera);
        }
        internal void ValidateNativeAuthoredFrame(Camera camera)
        {
            if (!HasNativeAuthoredCamera || IsQuarantinedSharedCurrentForward) return;
            if (nativeAuthoredFrame != Time.frameCount || nativeAuthoredCamera != camera || nativeAuthoredVisibleLights == null)
                throw new NotSupportedException("Native-authored camera execution has no same-frame actual visible-Light receipt.");
            if (RequiresStructuralValidation) ValidateNativeAuthoredOwners();
            foreach (var draw in draws)
                if (draw.Bindings?.Contract.NativeAuthoredCamera != null)
                    draw.Bindings.ValidateNativeAuthoredSelection(camera, nativeAuthoredActiveStereo);
            foreach (var guard in nativeAuthoredShadowGuards.Values)
                guard.ValidateFrame(camera, nativeAuthoredVisibleLights);
        }
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        private SceneLightSnapshot PrepareNativeAuthoredBeforeCull(Camera target)
        {
            if (target != camera) return default;
            SceneLightSnapshot lights = default;
            foreach (var registration in registrations)
            {
                if (!registration.HasNativeAuthoredCamera || registration.IsQuarantinedSharedCurrentForward) continue;
                try { registration.PrepareNativeAuthoredBeforeCull(target, ref lights); }
                catch (NotSupportedException failure)
                {
                    registration.QuarantineSharedCurrentForward(failure);
                    lights = default;
                }
            }
            return lights;
        }
        internal void RecordNativeAuthoredCamera(UniversalCameraData camera, UniversalLightData lights)
        {
            foreach (var registration in registrations)
                if (registration.HasNativeAuthoredCamera)
                    try { registration.RecordNativeAuthoredFrame(camera, lights); }
                    catch (NotSupportedException failure) { registration.QuarantineSharedCurrentForward(failure); }
        }
        internal void ValidateNativeAuthoredCamera(Camera camera)
        {
            foreach (var registration in registrations)
                if (registration.HasNativeAuthoredCamera)
                    try { registration.ValidateNativeAuthoredFrame(camera); }
                    catch (NotSupportedException failure) { registration.QuarantineSharedCurrentForward(failure); }
        }
    }
}
