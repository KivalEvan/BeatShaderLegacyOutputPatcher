using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class CompatibilityRuntime
    {
        internal static void RequireOrdinaryCameraSetReport(ShaderConversionReport report, PreparedOrdinaryCameraShader projection = null)
        {
            if (OwnedShaderSelection.IsRequired(report) || OwnedUnlitMultipass.IsScheduled(report)
                && !(projection?.PassCount == 2 && ReferenceEquals(projection.Report, report)))
                throw new NotSupportedException("This report needs a camera-specific selection or scheduling owner outside the ordinary camera-set profile.");
        }

        internal Registration RegisterCameraSetRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle, bool ownedRoot,
            PreparedForwardRootPlan plan = null)
        {
            CheckAccess();
            if (!ordinaryCameraSet || bundle == null) throw new ArgumentException("An explicit camera set and exact loaded bundle are required.");
            if (!root || !root.scene.IsValid()) throw new ArgumentException("Register an owned scene clone, never an asset prefab.", nameof(root));
            var source = bundle.Prepared.Source;
            var result = source.Conversion;
            if (plan != null)
            {
                if (!ReferenceEquals(plan.Scope.SourceIdentity, source.Identity))
                    throw new NotSupportedException("A camera-set plan belongs to another prepared source identity.");
                return RegisterCore(plan.Scope.Renderers, result, plan.Scope.Mapping, plan.Scope, plan, bundle, source);
            }
            if (ownedRoot)
            {
                var scope = OwnedRootShaderScope.Capture(root, source, bundle.ShaderReports);
                if (!SupportContract.ValidateReports(scope.Reports, out var reason, nativeResources,
                    ordinaryCameraShaders: bundle.Prepared.OrdinaryCameraShaders)) throw new NotSupportedException(reason);
                return RegisterCore(scope.Renderers, result, scope.Mapping, scope, ordinaryBundle: bundle, preparedSource: source);
            }
            if (result == null) throw new NotSupportedException("A graph prepared source requires an explicit owned-root or instance plan; preparation grants no whole-result admission.");
            if (!CanSupport(result, out var failure)) throw new NotSupportedException(failure);
            return RegisterCore(root.GetComponentsInChildren<Renderer>(true), result, bundle.ShaderReports, ordinaryBundle: bundle, preparedSource: source);
        }

        internal RuntimeBufferPlan[] CameraSetPlans => activeCameraPlans;
        internal bool HasCameraSetNativeResources => nativeRequirements.Length != 0;

        internal void BindCameraSetInputs(CommandBuffer command, UniversalCameraData camera, bool flipped,
            CameraBindings bindings, RuntimeBufferPlan[] plans)
        {
            if (!ordinaryCameraSet || disposed) throw new InvalidOperationException("The ordinary camera-set source owner is unavailable.");
            foreach (var registration in registrations) registration.ValidateCameraSetDormant(false);
            if (nativeRequirements.Length != 0)
            {
                if (nativeResources == null) throw new NotSupportedException("The selected shader needs a consumer-owned native resource provider.");
                nativeResources.ValidateFrame(camera.camera, nativeRequirements);
            }
            bindings.Bind(command, camera, flipped, plans);
        }

        internal void ValidateCameraSetSources()
        {
            bool structural = RequiresStructuralAudits;
            bool sampledAudio = false;
            Texture audio = null;
            foreach (var registration in registrations)
            {
                registration.ValidateCameraSetDormant(true);
                if (structural) registration.PrepareShaderSelections(TargetCamera);
                registration.RefreshOrdinaryAudio(ref audio, ref sampledAudio);
            }
        }
    }
}
