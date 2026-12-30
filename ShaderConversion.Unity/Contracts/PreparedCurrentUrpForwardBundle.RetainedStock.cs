using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Core;
using ShaderConversion.Experimental.BundleIdentity;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private IReadOnlyDictionary<ShaderConversionReport, PreparedRetainedStockCameraShader> retainedStockCameraShaders
            = new ReadOnlyDictionary<ShaderConversionReport, PreparedRetainedStockCameraShader>(new Dictionary<ShaderConversionReport, PreparedRetainedStockCameraShader>());
        private IReadOnlyDictionary<ShaderConversionReport, string> retainedStockCameraProjectionFailures
            = new ReadOnlyDictionary<ShaderConversionReport, string>(new Dictionary<ShaderConversionReport, string>());
        internal IReadOnlyDictionary<ShaderConversionReport, PreparedRetainedCurrentUrpForwardShader> RetainedCurrentShaders
            = new ReadOnlyDictionary<ShaderConversionReport, PreparedRetainedCurrentUrpForwardShader>(new Dictionary<ShaderConversionReport, PreparedRetainedCurrentUrpForwardShader>());
        /// <summary>Private retained stock camera projections keyed by the exact source conversion report.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, PreparedRetainedStockCameraShader> RetainedStockCameraShaders => retainedStockCameraShaders;
        /// <summary>Retained stock camera projection rejection reasons keyed by source report.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, string> RetainedStockCameraProjectionFailures => retainedStockCameraProjectionFailures;
        /// <summary>Metadata pruning only; every native sole-camera source still needs its complete alias/link proof.</summary>
        public bool HasNativeAuthoredSoleCameraSources => NativeAuthoredCameraMaterials.Any(owner => CanPrepareNativeStock(owner));

        private static bool CanPrepareNativeStock(PreparedNativeAuthoredCameraMaterial owner, bool includeTimedSurface = false)
            => owner.CurrentMonoLineDepth == null && (owner.CameraArtifact == null
                ? NativeAuthoredSoleCameraArtifact.IsCandidate(owner.Report, includeTimedSurface)
                : NativeAuthoredSoleCameraArtifact.CanProject(owner.CameraArtifact));
        /// <summary>Metadata eligibility for separately authenticated URP scene-color capture stock projections.</summary>
        public bool HasPreparedNamedCaptureStockSources => NamedCaptureMaterials.Any(owner =>
            owner.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture);
        /// <summary>Metadata eligibility only; standalone typed stereo sources still need the complete stock projection proof.</summary>
        public bool HasRetainedStockStereoSelectionSources => OriginalConversion.Shaders.Any(RetainedStockStereoSelection.IsCandidate);

        // A private two-pass body cannot join an exclusive camera. Try the existing
        // retained primary proof for its siblings before falling back to a partial root.
        private bool NeedsShellCompanion(IEnumerable<ShaderConversionReport> reports)
        {
            foreach (var projection in ordinaryCameraShaders.Values)
                if (projection.DrawShell && reports.Contains(projection.Report))
                    return reports.Any(PreparedRetainedStockCameraShader.IsStructuralPrimaryCandidate);
            return false;
        }

        /// <summary>Explicitly prepares full-array color companions for a selected retained-camera source scope.</summary>
        /// <remarks>Supply only the exact original reports needed by that scope, including service-free slots.
        /// At least one requested source must have an exact unshadowed current-forward role, a retained-camera proof, an authenticated direct native-authored owner,
        /// a standalone typed stereo-selection source, or a prepared Texture2D capture with its certified current-camera and explicit URP scene-image inputs.
        /// Native sole-camera inputs need their separate typed alias/link proof. No runtime stock capability is granted.</remarks>
        public PreparedCurrentUrpForwardBundle WithRetainedStockCameraProjections(IEnumerable<ShaderConversionReport> reports,
            CancellationToken cancellationToken = default)
            => WithRetainedStockCameraProjections(reports, cancellationToken, publishPerReport: false);

        /// <summary>Opt in to independently verified static programs even when the bundle has no
        /// eligible camera owner. This grants no camera inputs, dispatch or renderer ownership.
        /// Check the resulting ServiceFreeCompanion role and bind its exact loaded shader before use.</summary>
        public PreparedCurrentUrpForwardBundle WithServiceFreeStaticCompanions(CancellationToken cancellationToken = default)
            => WithIndependentStockCompanions(false, cancellationToken);

        /// <summary>Also consider independently proved single-pass ordinary camera programs and native HDR materials for the
        /// retained renderer path. Their inputs still require a stock camera registration at runtime.
        /// Resolve the returned archive's addresses and retain its exact shader receipts.</summary>
        public PreparedCurrentUrpForwardBundle WithIndependentStockCompanions(CancellationToken cancellationToken = default)
            => WithIndependentStockCompanions(true, cancellationToken);

        private PreparedCurrentUrpForwardBundle WithIndependentStockCompanions(bool includeOrdinary, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reports = new List<ShaderConversionReport>();
            foreach (var report in OriginalConversion.Shaders)
            {
                if (retainedStockCameraShaders.ContainsKey(report) || retainedStockCameraProjectionFailures.ContainsKey(report) ||
                    RetainedCurrentShaders.ContainsKey(report)) continue;
                if ((report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0) ||
                    (includeOrdinary && (ordinaryCameraShaders.TryGetValue(report, out var ordinary) && ordinary.PassCount == 1
                        || Source.Graph == null && PreparedRetainedStockCameraShader.HasNativeHdrInputs(report))))
                    reports.Add(report);
            }
            return reports.Count == 0 ? this : WithRetainedStockCameraProjections(reports, cancellationToken,
                publishPerReport: false, independentOnly: true);
        }

        private PreparedCurrentUrpForwardBundle WithRetainedStockCameraProjections(IEnumerable<ShaderConversionReport> reports,
            CancellationToken cancellationToken, bool publishPerReport, bool independentOnly = false,
            BundleConverter.StandaloneScene scene = null, bool sceneOnly = false)
        {
            if (reports == null) throw new ArgumentNullException(nameof(reports));
            cancellationToken.ThrowIfCancellationRequested();
            var requested = reports.ToArray();
            if (requested.Any(report => report == null || !OriginalConversion.Shaders.Any(original => ReferenceEquals(original, report)))
                || requested.Distinct().Count() != requested.Length)
                throw new ArgumentException("Supply unique exact report instances from the complete original conversion.", nameof(reports));
            if (!independentOnly && !(scene?.Count > 0) && !NamedCaptureMaterials.Any(owner => requested.Contains(owner.Report)
                    && owner.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture)
                && !Materials.Any(owner => requested.Contains(owner.Report) && owner.Artifact.UsesUnshadowedCurrentInputs)
                && !RetainedCameraMaterials.Any(owner => requested.Contains(owner.Report))
                && !ParticleTrailMaterials.Any(owner => requested.Contains(owner.Report))
                && !requested.Any(RetainedStockStereoSelection.IsCandidate) && !NeedsShellCompanion(requested)
                && !NativeAuthoredCameraMaterials.Any(owner => requested.Contains(owner.Report)
                    && CanPrepareNativeStock(owner, includeTimedSurface: true)))
                throw new ArgumentException("Stock preparation needs an explicitly selected current-forward, retained-camera, ordinary particle-trail, typed stereo-selection, direct native-authored sole-camera or prepared URP named-capture source.", nameof(reports));
            var currentSuccesses = RetainedCurrentShaders.ToDictionary(pair => pair.Key, pair => pair.Value);
            var successes = retainedStockCameraShaders.ToDictionary(pair => pair.Key, pair => pair.Value);
            var failures = retainedStockCameraProjectionFailures.ToDictionary(pair => pair.Key, pair => pair.Value);
            var inputResults = new List<PreparedInputResolution>();
            var addresses = NativeObjectAddresses.ToList();
            var pendingAddresses = new List<ConvertedObjectAddressIdentity>();
            var current = archive;
            var workspace = new OriginalPrivateShaderProjection.ArchiveWorkspace();
            foreach (var report in OriginalConversion.Shaders.Where(requested.Contains))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (successes.ContainsKey(report) || currentSuccesses.ContainsKey(report) || failures.ContainsKey(report)) continue;
                bool retainedCurrentAttempt = false;
                try
                {
                    var currentRole = Materials.FirstOrDefault(owner => ReferenceEquals(owner.Report, report));
                    if (independentOnly && currentRole != null) continue;
                    if (currentRole != null)
                    {
                        retainedCurrentAttempt = true;
                        if (!MonoCameraCompanions.TryGetValue(report, out var mono))
                            throw new NotSupportedException("Retained current color needs the exact separately prepared mono companion.");
                        var currentArtifact = PreparedRetainedCurrentUrpForwardShader.Create(current, currentRole.Artifact, mono, out var projectedCurrent,
                            workspace, cancellationToken);
                        var currentAddresses = new[] { currentArtifact.HeadPathId, currentArtifact.MonoPathId }
                            .Select(id => new ConvertedObjectAddressIdentity(report.SerializedFile, id, ConvertedAddressObjectClass.Shader)).ToArray();
                        if (publishPerReport)
                        {
                            workspace.Clear();
                            current = projectedCurrent.AddAddresses(currentAddresses, cancellationToken, out var entries);
                            addresses.AddRange(entries);
                        }
                        else
                        {
                            current = projectedCurrent; pendingAddresses.AddRange(currentAddresses);
                        }
                        currentSuccesses.Add(report, currentArtifact);
                        AddInputResolutions(inputResults, report, PreparedInputRole.RetainedCurrentHead,
                            PreparedInputAdaptation.CurrentUrpForward, currentArtifact.HeadPathId, currentArtifact.HeadSha256,
                            currentArtifact.Head.Proof.PassIndex);
                        AddInputResolutions(inputResults, report, PreparedInputRole.RetainedCurrentMono,
                            PreparedInputAdaptation.CurrentUrpForward | PreparedInputAdaptation.MonoCameraAlias,
                            currentArtifact.MonoPathId, currentArtifact.MonoSha256, currentArtifact.Head.Proof.PassIndex);
                        continue;
                    }
                    PreparedRetainedStockCameraShader artifact = null;
                    PreparationArchive projected = null;
                    var capture = NamedCaptureMaterials.FirstOrDefault(owner => ReferenceEquals(owner.Report, report))?.Shader;
                    if (independentOnly && capture != null) continue;
                    BundleConverter.ScenePass draw = null;
                    if (scene != null && !OptionalAudioTextureProperties.ContainsKey(report) &&
                        (capture == null || !capture.PreservesTargetBloomAlpha && capture.CurrentProbeClosure == null &&
                            capture.StaticReflectionSource == null))
                        scene.TryGetValue(report, out draw);
                    // Keep ordinary stock roles when they already have an owner.
                    // A proved capture can read URP directly without a second copy.
                    if (draw != null && (sceneOnly || draw.SourcePass != 0))
                    {
                        try
                        {
                            artifact = PreparedRetainedStockCameraShader.CreateScene(current, report, draw,
                                Source.NativeMaterialOwners(report), out projected, workspace);
                        }
                        catch (NotSupportedException)
                        {
                            workspace.Clear();
                            draw = null;
                            ConversionMeasurements.Add("preparation.scene.non-native");
                        }
                    }
                    if (artifact == null && capture != null)
                    {
                        successes.Add(report, PreparedRetainedStockCameraShader.FromPreparedCapture(capture));
                        AddRetainedStockInputResolutions(inputResults, successes[report]);
                        continue;
                    }
                    var retained = RetainedCameraMaterials.FirstOrDefault(owner => ReferenceEquals(owner.Report, report))?.Artifact;
                    NativeAuthoredSoleCameraArtifact native = null;
                    StructuralMaterialCameraArtifact light = null;
                    if (artifact == null && retained == null)
                    {
                        foreach (var owner in NativeAuthoredCameraMaterials)
                        {
                            if (!ReferenceEquals(owner.Report, report)) continue;
                            if (owner.CameraArtifact is StructuralMaterialCameraArtifact camera && camera.UrpMainLightBinding != null)
                            { light = camera; break; }
                            if (!CanPrepareNativeStock(owner, includeTimedSurface: true)) continue;
                            native = owner.CameraArtifact is StructuralMaterialCameraArtifact material
                                ? NativeAuthoredSoleCameraArtifact.FromMaterialCamera(material)
                                : NativeAuthoredSoleCameraArtifact.Create(current.LegacyBytes, report);
                            break;
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    OptionalAudioTextureProperties.TryGetValue(report, out var audio);
                    Source.NativeUrpCameraProofs.TryGetValue(report, out var nativeProof);
                    if (artifact == null)
                    {
                        try
                        {
                            artifact = PreparedRetainedStockCameraShader.Create(current, report, retained, native, out projected, workspace,
                                mainLight: light, optionalAudio: audio, nativeProof: nativeProof,
                                allowPointLights: InputPolicy.UseVisiblePointLights,
                                nativeHdrSource: Source.Graph == null && PreparedRetainedStockCameraShader.HasNativeHdrInputs(report)
                                    ? archive : null);
                        }
                        catch (NotSupportedException) when (draw != null && retained == null && native == null && light == null)
                        {
                            workspace.Clear();
                            artifact = PreparedRetainedStockCameraShader.CreateScene(current, report, draw,
                                Source.NativeMaterialOwners(report), out projected, workspace);
                        }
                    }
                    if (independentOnly && !(artifact.Role == RetainedStockCameraShaderRole.ServiceFreeCompanion && artifact.ServiceFreeRole != null)
                        && !(artifact.Role == RetainedStockCameraShaderRole.OrdinaryCamera && (ordinaryCameraShaders.ContainsKey(report) || artifact.NativeHdrTexture != null)))
                        throw new NotSupportedException("The selected shader requires a separate runtime owner.");
                    var additions = new List<ConvertedObjectAddressIdentity>();
                    Add(report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                    Add(artifact.PrivateShaderPathId, ConvertedAddressObjectClass.Shader);
                    if (artifact.AddressedMaterialIds != null)
                        foreach (long id in artifact.AddressedMaterialIds) Add(id, ConvertedAddressObjectClass.Material);
                    if (Source.Graph == null && artifact.Role == RetainedStockCameraShaderRole.OrdinaryCamera)
                        foreach (var owner in Source.NativeMaterialOwners(report))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            Add(owner.Material.PathId, ConvertedAddressObjectClass.Material);
                        }
                    if (publishPerReport)
                    {
                        workspace.Clear();
                        current = projected.AddAddresses(additions, cancellationToken, out var entries);
                        addresses.AddRange(entries);
                    }
                    else
                    {
                        current = projected; pendingAddresses.AddRange(additions);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    successes.Add(report, artifact);
                    AddRetainedStockInputResolutions(inputResults, artifact);
                    void Add(long id, ConvertedAddressObjectClass objectClass)
                    {
                        var existing = addresses.Select(entry => entry.Identity).Concat(pendingAddresses).Concat(additions)
                            .SingleOrDefault(identity => identity.SerializedFile == report.SerializedFile && identity.PathId == id);
                        if (existing != null)
                        {
                            if (existing.ObjectClass != objectClass)
                                throw new InvalidDataException("A retained stock object address conflicts with another object class.");
                            return;
                        }
                        additions.Add(new ConvertedObjectAddressIdentity(report.SerializedFile, id, objectClass));
                    }
                }
                catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                {
                    workspace.Clear();
                    cancellationToken.ThrowIfCancellationRequested(); failures.Add(report, failure.Message);
                    if (retainedCurrentAttempt)
                    {
                        AddInputResolutions(inputResults, report, PreparedInputRole.RetainedCurrentHead, holdReason: failure.Message);
                        AddInputResolutions(inputResults, report, PreparedInputRole.RetainedCurrentMono, holdReason: failure.Message);
                    }
                    else AddInputResolutions(inputResults, report, PreparedInputRole.RetainedStockCamera, holdReason: failure.Message);
                }
            }
            workspace.Clear();
            cancellationToken.ThrowIfCancellationRequested();
            if (pendingAddresses.Count != 0)
            {
                try
                {
                    current = current.AddAddresses(pendingAddresses, cancellationToken, out var entries);
                    addresses.AddRange(entries);
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                {
                    // Replay from this unchanged owner to retain report-specific catalog failures
                    // and successful siblings when the single publication cannot be verified.
                    return WithRetainedStockCameraProjections(requested, cancellationToken, publishPerReport: true,
                        independentOnly: independentOnly, scene: scene, sceneOnly: sceneOnly);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var result = WithNativeArchive(current, addresses);
            result.RetainedCurrentShaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedRetainedCurrentUrpForwardShader>(currentSuccesses);
            result.retainedStockCameraShaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedRetainedStockCameraShader>(successes);
            result.retainedStockCameraProjectionFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
            result.CompleteInputResolutions(inputResults);
            return result;
        }
    }
}
