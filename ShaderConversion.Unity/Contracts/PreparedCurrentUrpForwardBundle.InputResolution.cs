using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private IReadOnlyList<PreparedInputResolution> CreateInputResolutions()
        {
            var results = new List<PreparedInputResolution>();
            foreach (var report in Source.Reports)
            {
                foreach (var owner in Materials.Where(value => ReferenceEquals(value.Report, report)))
                    results.Add(new PreparedInputResolution(report, owner.MaterialPathId, PreparedInputRole.CurrentUrpForward,
                        PreparedInputAdaptation.CurrentUrpForward, owner.Artifact.PrivateShaderPathId,
                        owner.Artifact.PrivateShaderSha256, owner.Artifact.Proof.PassIndex, materialOwner: owner.SourceOwner));
                foreach (var owner in RetainedCameraMaterials.Where(value => ReferenceEquals(value.Report, report)))
                    results.Add(new PreparedInputResolution(report, owner.MaterialPathId, PreparedInputRole.RetainedCamera,
                        privateShader: owner.Artifact.PrivateShaderPathId, privateShaderSha256: owner.Artifact.PrivateShaderSha256, materialOwner: owner.SourceOwner));
                foreach (var owner in NativeAuthoredCameraMaterials.Where(value => ReferenceEquals(value.Report, report)))
                    results.Add(new PreparedInputResolution(report, owner.MaterialPathId, PreparedInputRole.NativeAuthoredCamera,
                        owner.UsesCurrentUrpLineDepth ? PreparedInputAdaptation.UrpCameraDepth
                            : owner.CoverageAlpha?.Adaptation ?? PreparedInputAdaptation.None,
                        owner.CameraArtifact?.PrivateShaderPathId ?? owner.CurrentMonoLineDepth?.DepthProperty.DerivedShaderPathId ?? owner.CoverageAlpha?.PathId,
                        owner.CameraArtifact?.PrivateShaderSha256 ?? owner.CurrentMonoLineDepth?.DepthProperty.DerivedShaderSha256 ?? owner.CoverageAlpha?.Sha256,
                        materialOwner: owner.SourceOwner));
                foreach (var owner in NamedCaptureMaterials.Where(value => ReferenceEquals(value.Report, report)))
                {
                    var shader = owner.Shader;
                    results.Add(new PreparedInputResolution(report, owner.MaterialPathId, PreparedInputRole.Capture,
                        CaptureInputAdaptations(shader), shader.PrivateShaderPathId, shader.PrivateShaderSha256, shader.Capture.SourceOrdinaryPass,
                        materialOwner: owner.SourceOwner));
                }
                if (PreparationFailures.TryGetValue(report, out var cameraReason))
                    AddInputResolutions(results, report, PreparedInputRole.Camera, holdReason: cameraReason);
                if (MonoCameraCompanions.TryGetValue(report, out var mono))
                    foreach (var owner in Source.NativeMaterialOwners(report))
                        results.Add(new PreparedInputResolution(report, owner.Material.PathId, PreparedInputRole.MonoCamera,
                            PreparedInputAdaptation.MonoCameraAlias, mono.MonoShaderPathId, mono.Proof.MonoShaderSha256, materialOwner: owner));
                if (MonoCameraPreparationFailures.TryGetValue(report, out var monoReason))
                    AddInputResolutions(results, report, PreparedInputRole.MonoCamera, holdReason: monoReason);
            }
            return OrderInputResolutions(results);
        }

        private static PreparedInputAdaptation CaptureInputAdaptations(PreparedNamedCaptureShader shader)
        {
            var result = shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                ? PreparedInputAdaptation.UrpOpaqueSceneColor : PreparedInputAdaptation.None;
            var probes = shader.CurrentProbeClosure?.Programs;
            if (probes != null && (probes.ShBanks.Count != 0 || probes.SourceShBanks.Count != 0))
                result |= PreparedInputAdaptation.CurrentProbeLighting;
            if (probes?.IndirectSpecular != null) result |= PreparedInputAdaptation.UrpEnvironmentIndirectSpecular;
            if (shader.PreservesTargetBloomAlpha) result |= PreparedInputAdaptation.PreserveTargetBloomAlpha;
            return result;
        }

        private void AddRetainedStockInputResolutions(List<PreparedInputResolution> results, PreparedRetainedStockCameraShader shader)
        {
            var adaptations = shader.CaptureRole == null ? PreparedInputAdaptation.None : CaptureInputAdaptations(shader.CaptureRole);
            if (shader.RequiresOpaqueSceneColor) adaptations |= PreparedInputAdaptation.UrpOpaqueSceneColor;
            if (shader.RequiresCameraDepth) adaptations |= PreparedInputAdaptation.UrpCameraDepth;
            AddInputResolutions(results, shader.Report, PreparedInputRole.RetainedStockCamera, adaptations,
                shader.PrivateShaderPathId, shader.PrivateShaderSha256,
                shader.NativeScene ? shader.SceneSourcePass : shader.CaptureRole?.Capture.SourceOrdinaryPass);
        }

        private void AddInputResolutions(List<PreparedInputResolution> results, ShaderConversionReport report, PreparedInputRole role,
            PreparedInputAdaptation adaptations = PreparedInputAdaptation.None, long? privateShader = null,
            string privateShaderSha256 = null, int? sourcePass = null, string holdReason = null, IEnumerable<long> materialIds = null)
        {
            bool any = false;
            var ids = materialIds == null ? null : new HashSet<long>(materialIds);
            foreach (var owner in Source.NativeMaterialOwners(report).Where(owner => ids == null || ids.Contains(owner.Material.PathId)))
            {
                any = true;
                results.Add(new PreparedInputResolution(report, owner.Material.PathId, role, adaptations, privateShader, privateShaderSha256, sourcePass, holdReason, owner));
            }
            if (!any) results.Add(new PreparedInputResolution(report, null, role, adaptations, privateShader, privateShaderSha256, sourcePass, holdReason));
        }

        private void CompleteInputResolutions(List<PreparedInputResolution> additions)
        {
            if (additions.Count == 0) return;
            InputResolutions = OrderInputResolutions(InputResolutions.Concat(additions)
                .GroupBy(value => (value.Report, value.MaterialMemberId, value.MaterialPathId, value.Role)).Select(group => group.Last()));
        }

        private IReadOnlyList<PreparedInputResolution> OrderInputResolutions(IEnumerable<PreparedInputResolution> resolutions)
        {
            var order = Source.Reports.Select((report, index) => (report, index)).ToDictionary(value => value.report, value => value.index);
            return Array.AsReadOnly(resolutions.OrderBy(value => order[value.Report]).ThenBy(value => value.MaterialMemberId, StringComparer.Ordinal).ThenBy(value => value.MaterialPathId)
                .ThenBy(value => value.Role).ToArray());
        }
    }
}
