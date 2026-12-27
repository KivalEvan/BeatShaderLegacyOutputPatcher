using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewCurrentUrpForwardInputs
    {
        private ShadowCastingMode structuralSourceCasting;
        private bool structuralSourceReceives;
        private SceneLightSnapshot structuralPreCullLights;
        private Camera structuralPreCullCamera;
        private int structuralPreCullFrame = -1;
        internal bool UsesUnshadowedCurrentInputs => profile.UsesUnshadowedCurrentInputs;
        internal bool SourceActive => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;

        internal void ValidateStructuralBeforeCull(Camera target, SceneLightSnapshot activeLights)
        {
            if (!profile.UsesUnshadowedCurrentInputs) return;
            ValidateStructuralNoShadowDemand(target, activeLights, PipelineShadowsDisabled());
            structuralPreCullLights = activeLights; structuralPreCullCamera = target; structuralPreCullFrame = Time.frameCount;
        }

        internal void ValidateStructuralAdmission(Camera target, SceneLightSnapshot activeLights)
            => ValidateStructuralNoShadowDemand(target, activeLights, PipelineShadowsDisabled(), allowInactive: profile.SharedService);

        // A Light can request shadows even when URP renders neither shadow map.
        // Use only the asset-wide zero before culling. Check the actual camera and
        // both shadow paths again when the render graph is recorded and executed.
        private static bool PipelineShadowsDisabled()
            => GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset asset && asset && asset.shadowDistance == 0f;

        private void ValidateStructuralCurrentFrame(UniversalCameraData current, UniversalShadowData frameShadows)
        {
            if (!profile.UsesUnshadowedCurrentInputs) return;
            if (current == null || frameShadows == null || structuralPreCullFrame != Time.frameCount || structuralPreCullCamera != current.camera)
                throw new NotSupportedException("Unshadowed current forward lacks its actual attached-camera pre-cull shadow-demand boundary.");
            ValidateStructuralNoShadowDemand(current.camera, structuralPreCullLights, current.maxShadowDistance == 0f
                && !frameShadows.supportsMainLightShadows && !frameShadows.supportsAdditionalLightShadows);
        }

        private void ValidateStructuralVisibleOwners(UniversalLightData frameLights)
        {
            if (!profile.UsesUnshadowedCurrentInputs) return;
            if (frameLights == null || !structuralPreCullLights.IsValid || structuralPreCullFrame != Time.frameCount)
                throw new NotSupportedException("Unshadowed current forward lost its complete pre-cull/current-frame Light owner association.");
            foreach (var visible in frameLights.visibleLights)
            {
                var owner = visible.light;
                if (!owner || !OriginalShadowDemandScope.ContainsLight(structuralPreCullLights, owner))
                    throw new NotSupportedException("An actual current-frame visible Light was absent from the unshadowed pre-cull shadow-demand scope.");
            }
        }

        private void ValidateStructuralNoShadowDemand(Camera target, SceneLightSnapshot activeLights, bool cameraShadowsDisabled, bool allowInactive = false)
        {
            ValidateRenderer(target, allowInactive);
            OriginalShadowDemandScope.Validate(renderer, structuralSourceCasting, structuralSourceReceives, target, activeLights,
                cameraShadowsDisabled: cameraShadowsDisabled);
        }
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly HashSet<PreviewCurrentUrpForwardInputs> structuralPreCullInputs = new HashSet<PreviewCurrentUrpForwardInputs>();

        private void ValidateStructuralCurrentForwardBeforeCull(Camera target, SceneLightSnapshot active)
        {
            if (target != camera) return;
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                try
                {
                    foreach (var draw in draws)
                    {
                        var input = draw.Bindings?.CurrentForwardInputs;
                        if (input?.UsesUnshadowedCurrentInputs != true || !structuralPreCullInputs.Add(input)
                            || registration.IsSharedCurrentForward && !input.SourceActive) continue;
                        try
                        {
                            if (!active.IsValid) active = OriginalShadowDemandScope.SnapshotActiveSceneLights();
                            input.ValidateStructuralBeforeCull(target, active);
                        }
                        catch (NotSupportedException failure)
                        {
                            if (!registration.IsSharedCurrentForward) throw;
                            registration.QuarantineSharedCurrentForward(failure);
                            active = default;
                            break;
                        }
                    }
                }
                finally { structuralPreCullInputs.Clear(); }
            }
        }
    }
}
