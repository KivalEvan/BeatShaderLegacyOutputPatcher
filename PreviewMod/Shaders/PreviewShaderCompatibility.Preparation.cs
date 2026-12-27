using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    internal sealed partial class PreviewShaderCompatibility
    {
        internal string Prepare(BundleConversionResult result, Camera target)
            => Prepare(result.Shaders, report => result.BundleBytes,
                reports => legacy.CanSupportPreviewReports(result, reports, out var reason) ? null : reason, target);

        internal string Prepare(BundleConversionResult result, Camera target, string assetAddress, bool deferDormantSourceNullShaders)
        {
            try
            {
                var nonParticipating = PreviewShaderIdentity.SelectNonParticipatingMaterialReports(result, assetAddress);
                var selected = (deferDormantSourceNullShaders ? PreviewShaderIdentity.SelectMaterialReports(result, assetAddress, true) : result.Shaders).Except(nonParticipating);
                var reason = Prepare(selected, report => result.BundleBytes,
                    reports => legacy.CanSupportPreviewReports(result, reports, out var failure) ? null : failure, target);
                if (reason == null) camera = target;
                return reason;
            }
            catch (Exception exception) { return "Cannot prepare dormant source-null shader preview: " + exception.Message; }
        }

        internal string Prepare(OriginalUnadmittedShaderGraphResult graph, string assetAddress, Camera target, bool deferDormantSourceNullShaders = false)
        {
            try
            {
                var selected = PreviewShaderIdentity.SelectParticipatingGraphMaterialReports(graph, assetAddress, deferDormantSourceNullShaders);
                var reason = Prepare(selected, report => graph.Members.Single(member => member.OutputName == report.SerializedFile).Archive
                        == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes,
                    reports => legacy.CanSupportPreviewReports(graph, reports, out var failure) ? null : failure, target, graph);
                if (reason == null) camera = target;
                return reason;
            }
            catch (Exception exception) { return "Cannot prepare original shader dependencies: " + exception.Message; }
        }

        internal string PreparePreparedGraph(PreparedCurrentUrpForwardBundle plan, Camera target)
        {
            if (plan?.GraphContentPlan == null || !target) return "Prepared graph preview requires its exact publication and active camera.";
            if (HasPendingCleanup) return "Previous preview resources are still being released.";
            if (!(XRSettings.enabled || target.stereoEnabled)) return "Prepared graph camera views require the paired Mock XR or VR camera.";
            try
            {
                if (preparedGraphRuntime == null) preparedGraphRuntime = new PreviewPreparedGraphRuntime();
                preparedGraphRuntime.Prepare(target); camera = target;
                return null;
            }
            catch (Exception failure) { return "Cannot prepare graph camera views: " + failure.Message; }
        }

        internal string PrepareCurrentUrpForward(OriginalCurrentUrpForwardPreviewPlan plan, Camera target)
        {
            if (plan == null || !target) return "Current-forward preview requires a complete private plan and active camera.";
            if (HasPendingCleanup) return "Previous preview shader resources are still being released. Wait before rebuilding the gallery.";
            if (camera && camera != target) return "The current preview runtime belongs to another camera. Rebuild after the scene settles.";
            if (!(XRSettings.enabled || target.stereoEnabled)) return "Current-forward preview requires the current paired Mock XR or VR camera.";
            try
            {
                if (nativeResources == null) nativeResources = new GameNativeShaderResources();
                if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                if (monoAttachment == null) monoAttachment = mono.Attach(target);
                camera = target;
                return null;
            }
            catch (Exception failure) { return "Cannot prepare current-URP forward preview: " + failure.Message; }
        }

        private string Prepare(IEnumerable<ShaderConversionReport> reports, Func<ShaderConversionReport, byte[]> artifact,
            Func<IEnumerable<ShaderConversionReport>, string> rejectLegacy, Camera target, OriginalUnadmittedShaderGraphResult graph = null)
        {
            if (HasPendingCleanup) return "Previous preview shader resources are still being released. Wait before rebuilding the gallery.";
            if (camera != null && camera != target)
                return "The current preview runtime belongs to another camera. Rebuild the gallery after the scene settles.";
            bool xrActive = XRSettings.enabled || target.stereoEnabled;
            if (nativeResources == null) nativeResources = new GameNativeShaderResources();
            if (legacy == null) legacy = new LegacyShaderRuntime(RenderingLayerBit, nativeResources);
            var selectedLegacy = new List<ShaderConversionReport>();
            var selectedEmpty = new List<ShaderConversionReport>();
            var selectedMono = new List<PreviewMonoShaderContract>();
            var selectedFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            // Arrays use reference identity: one private snapshot for each actual archive
            // in this preparation, shared only by families that retain it.
            var familyArtifacts = new Dictionary<byte[], PreviewMaterialArtifactSnapshot>();
            PreviewMaterialArtifactSnapshot FamilyArtifact(ShaderConversionReport report)
            {
                var bytes = artifact(report);
                if (!familyArtifacts.TryGetValue(bytes, out var snapshot))
                    familyArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                return snapshot;
            }
            ShaderConversionReport preparingReport = null;
            try
            {
                var selectedReports = reports.Distinct().ToArray();
                foreach (var group in selectedReports.Where(report => !geometryProofs.ContainsKey(report)).GroupBy(artifact))
                {
                    var proved = UndisplacedShaderGeometryProof.TryRead(group.Key, group);
                    foreach (var report in group) geometryProofs.Add(report, proved.TryGetValue(report, out var proof) ? proof : null);
                }
                foreach (var report in selectedReports)
                {
                    preparingReport = report;
                    if (IsInputFreeEmptyPrimary(report))
                    {
                        if (xrActive) return "Preserved programless-primary shader previews require FPFC; XR selection remains unverified.";
                        selectedEmpty.Add(report); continue;
                    }
                    if (rejectLegacy(new[] { report }) == null) selectedLegacy.Add(report);
                    else
                    {
                        if (materialPassFamilies.TryGetValue(report, out var preparedFamily))
                        {
                            selectedFamilies.Add(report, preparedFamily); continue;
                        }
                        if (PreviewMonoShaderContract.HasCapturedReflectionPreviewReport(report))
                        {
                            if (!xrActive) return "Native captured reflection requires the current paired Mock XR or VR camera.";
                            selectedFamilies.Add(report, FamilyArtifact(report).ReadNativeReflectionMaterialFamily(report));
                            continue;
                        }
                        var disposition = FamilyArtifact(report).ReadInputDisposition(report, xrActive, graph);
                        if (disposition.Family != null)
                        {
                            if (disposition.RequiresAssociatedCameraBloomFog
                                && !nativeResources.CanSupportBloomFog(out var bloomReason)) return bloomReason;
                            selectedFamilies.Add(report, disposition.Family);
                            continue;
                        }
                        var contract = contracts.TryGetValue(report, out var previousContract) ? previousContract : disposition.Contract;
                        if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                        if (!mono.CanSupport(contract, out var reason)) return reason;
                        selectedMono.Add(contract);
                    }
                }
                preparingReport = null;
                var legacyReason = rejectLegacy(selectedLegacy);
                if (legacyReason != null) return legacyReason;
                if (selectedLegacy.Count != 0 && legacyAttachment == null) legacyAttachment = legacy.Attach(target);
                if (selectedFamilies.Count != 0)
                {
                    if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                }
                if ((selectedMono.Count != 0 || selectedFamilies.Count != 0) && monoAttachment == null) monoAttachment = mono.Attach(target);
                if (selectedLegacy.Count != 0 || selectedMono.Count != 0 || selectedFamilies.Count != 0 || selectedEmpty.Count != 0) camera = target;
                foreach (var report in selectedLegacy) legacyReports.Add(report);
                foreach (var report in selectedEmpty) inputFreeEmptyReports.Add(report);
                foreach (var contract in selectedMono) contracts[contract.Report] = contract;
                foreach (var family in selectedFamilies) materialPassFamilies[family.Key] = family.Value;
                return null;
            }
            catch (Exception exception)
            {
                var subject = preparingReport == null ? "" : " Shader '" + preparingReport.ShaderName + "' at "
                    + preparingReport.SerializedFile + ":" + preparingReport.ShaderPathId + ".";
                return "Cannot prepare converted shader preview: " + exception.Message + subject;
            }
        }

        private static bool IsInputFreeEmptyPrimary(ShaderConversionReport report)
        {
            if (report.RuntimeBufferPlans.Count != 0 || report.OriginalProgramCount == 0
                || report.OutputProgramCount != report.OriginalProgramCount * 2
                || report.StageConversions.Count != report.OriginalProgramCount
                || report.StageConversions.Any(stage => stage.OriginalInputs.Count != 0 || stage.ChangedOriginalInstructionOffsets.Count != 0)) return false;
            var allowed = new[] { "UnadmittedOriginalShaderData", "UnadmittedOriginalEmptyPass", "UnadmittedOriginalSpsSourceData",
                "UnadmittedOriginalSpsPassDraw", "UnadmittedOriginalSpsSelection" };
            if (report.RuntimeRequirements.Any(requirement => !allowed.Contains(requirement.Kind))) return false;
            var empty = report.RuntimeRequirements.Where(requirement => requirement.OriginalEmptyPass != null).ToArray();
            var programs = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpsSource != null)
                .Select(requirement => requirement.OriginalSpsSource).ToArray();
            // The converter preserves this empty primary record and every original program.
            // Keep native selection intact; absence of programs is not an inferred discard/no-op.
            return empty.Length == 1 && empty[0].SubShaderIndex == 0 && empty[0].PassIndex == 0
                && programs.Select(program => program.OriginalProgramIndex).OrderBy(index => index)
                    .SequenceEqual(Enumerable.Range(0, report.OriginalProgramCount))
                && programs.All(program => program.Buffers.Count == 0 && program.Textures.Count == 0
                    && program.InlineSamplers.Count == 0 && program.ProceduralParticle == null && program.VertexId == null
                    && !program.RoutesOriginalSourceViewports);
        }

        private static IReadOnlyDictionary<Material, PreviewNonParticipatingShaderInputs.SourceNullMaterialIdentity> MapSourceNullBodyClones(
            GameObject root, IReadOnlyDictionary<Material, PreviewShaderIdentity.AssetIdentity> sourceMaterials,
            IReadOnlyDictionary<Renderer, Renderer> origins)
        {
            var result = new Dictionary<Material, PreviewNonParticipatingShaderInputs.SourceNullMaterialIdentity>();
            if (sourceMaterials.Count == 0) return result;
            if (origins == null) throw new NotSupportedException("Source-null body0 ownership requires exact source-to-clone renderer origins.");
            var selected = origins.Where(pair => pair.Value && pair.Value.sharedMaterials.Any(material => material && sourceMaterials.ContainsKey(material))).ToArray();
            var bodyStreams = new List<ParticleSystemVertexStream>(); var sourceBodyStreams = new List<ParticleSystemVertexStream>();
            var trailStreams = new List<ParticleSystemVertexStream>(); var sourceTrailStreams = new List<ParticleSystemVertexStream>();
            foreach (var pair in selected)
            {
                var source = pair.Value as ParticleSystemRenderer; var clone = pair.Key as ParticleSystemRenderer;
                var sourceParticle = source ? source.GetComponent<ParticleSystem>() : null;
                var particle = clone ? clone.GetComponent<ParticleSystem>() : null;
                if (!source || !clone || !sourceParticle || !particle || source.renderMode != ParticleSystemRenderMode.None
                    || clone.renderMode != ParticleSystemRenderMode.None || !sourceParticle.trails.enabled || !particle.trails.enabled
                    || clone.transform != root.transform && !clone.transform.IsChildOf(root.transform)
                    || clone.enabled != source.enabled || clone.gameObject.activeSelf != source.gameObject.activeSelf
                    || !clone.gameObject.activeInHierarchy || !clone.sharedMaterials.SequenceEqual(source.sharedMaterials)
                    || clone.enableGPUInstancing != source.enableGPUInstancing || clone.alignment != source.alignment
                    || particle.trails.mode != sourceParticle.trails.mode || particle.trails.generateLightingData != sourceParticle.trails.generateLightingData)
                    throw new NotSupportedException("A source-null Material requires its exact original cloned None-mode body0 and enabled trail1 recipe.");
                bodyStreams.Clear(); sourceBodyStreams.Clear(); trailStreams.Clear(); sourceTrailStreams.Clear();
                clone.GetActiveVertexStreams(bodyStreams); source.GetActiveVertexStreams(sourceBodyStreams);
                clone.GetActiveTrailVertexStreams(trailStreams); source.GetActiveTrailVertexStreams(sourceTrailStreams);
                if (!bodyStreams.SequenceEqual(sourceBodyStreams) || !trailStreams.SequenceEqual(sourceTrailStreams))
                    throw new NotSupportedException("A source-null body0 clone changed its original native stream recipe.");
                var materials = source.sharedMaterials;
                if (materials.Length != 2 || !materials[0] || !sourceMaterials.TryGetValue(materials[0], out var identity)
                    || !materials[1] || !materials[1].shader || clone.sharedMaterial != materials[0] || clone.trailMaterial != materials[1])
                    throw new NotSupportedException("A source-null Material has a participating or incomplete source-to-clone slot owner.");
                result[materials[0]] = new PreviewNonParticipatingShaderInputs.SourceNullMaterialIdentity(identity.File, identity.PathId);
            }
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                if (renderer.sharedMaterials.Any(material => material && sourceMaterials.ContainsKey(material)) && !selected.Any(pair => pair.Key == renderer))
                    throw new NotSupportedException("A source-null Material gained a clone consumer without an exact source renderer origin.");
            return result;
        }

        private static bool HasTypedNativeMaterialFallback(ShaderConversionReport report)
            => PreviewMonoShaderContract.HasNativeMaterialGlobalReport(report)
                && !PreviewCameraCaptureArtifact.DeclaresCapture(report)
                && !PreviewMonoShaderContract.HasNativeStarNestMaterialProfile(report)
                && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalSinglePassBloomFogResource"
                    || requirement.Kind == "OriginalPanoramicMaterial" || requirement.Kind == "OriginalCubemapHdrDecode");

        private PreviewMaterialPassFamily PreparePromotedNativeMaterialFamily(PreviewLoadedBundle loaded, ShaderConversionReport report)
        {
            bool pairedGeometry = report.RuntimeRequirements.Any(requirement => requirement.OriginalTessellationSource?.PairedStaticGeometryCorrection != null);
            bool originalSpiCamera = report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)
                && report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null
                    || requirement.OriginalSpiSource?.LayerParityRepair != null);
            bool establishedNativeGroup = PreviewMonoShaderContract.HasNativeFloatGlobalReport(report)
                || PreviewMonoShaderContract.HasNativeGlobalArrayReport(report);
            bool selectorDepth = report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture");
            bool ordinaryFamily = pairedGeometry || originalSpiCamera || establishedNativeGroup || HasTypedNativeMaterialFallback(report) || selectorDepth;
            bool retainedGroupCandidate = !ordinaryFamily && report.StructuralStageOccurrences?.FormatVersion == 1
                && !PreviewCameraCaptureArtifact.DeclaresCapture(report)
                && !PreviewMonoShaderContract.HasNativeStarNestMaterialProfile(report)
                && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalSinglePassBloomFogResource"
                    || requirement.Kind == "OriginalPanoramicMaterial" || requirement.Kind == "OriginalCubemapHdrDecode");
            if (!ordinaryFamily && !retainedGroupCandidate) return null;
            if (camera == null) throw new InvalidOperationException("Prepare the target preview camera before selecting a controlled material family.");
            if (!materialPassFamilies.TryGetValue(report, out var family))
            {
                var bytes = loaded.IsDependencyGraph
                    ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                    : loaded.Conversion.BundleBytes;
                if (pairedGeometry)
                    family = PreviewMonoShaderContract.ReadPairedStaticGeometryMaterialFamily(bytes, report);
                else if (originalSpiCamera)
                {
                    if (!(XRSettings.enabled || camera.stereoEnabled)
                        || !PreviewMonoShaderContract.TryReadOriginalSpiCameraFamily(bytes, report, out family)) return null;
                }
                else if (retainedGroupCandidate)
                {
                    // Metadata shape only requests proof; the separate certificate must
                    // establish complete native group retention before default Read.
                    if (!PreviewMonoShaderContract.TryReadRetainedNativeMaterialGroupsFamily(bytes, report, out family)) return null;
                }
                // Co-promotion must keep the live source selector cohort rather than
                // adding an inactive soft-depth input to every slot of the same renderer.
                else if (!selectorDepth || !PreviewMonoShaderContract.TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out family))
                {
                    if (!establishedNativeGroup)
                    {
                        if (contracts.ContainsKey(report)) return null;
                        try
                        {
                            // Keep an already-supported default viewer, including native particle
                            // profiles, instead of replacing it with a static material family.
                            contracts.Add(report, PreviewMonoShaderContract.Read(bytes, report));
                            return null;
                        }
                        catch (System.IO.InvalidDataException)
                        {
                            family = PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily(bytes, report);
                        }
                    }
                    else family = (XRSettings.enabled || camera.stereoEnabled) && PreviewMonoShaderContract.HasNativeGlobalArrayReport(report)
                        ? PreviewMonoShaderContract.ReadXrNativeGlobalArrayMaterialFamily(bytes, report)
                        : PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily(bytes, report);
                }
                materialPassFamilies.Add(report, family);
            }
            if (retainedGroupCandidate && !family.RequiresRetainedNativeMaterialGroupOwner) return null;
            if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
            if (monoAttachment == null) monoAttachment = mono.Attach(camera);
            return family;
        }

        private PreviewMonoShaderContract PrepareControlledViewer(PreviewLoadedBundle loaded, ShaderConversionReport report)
        {
            if (camera == null) throw new InvalidOperationException("Prepare the target preview camera before selecting a controlled viewer.");
            if (!contracts.TryGetValue(report, out var contract))
            {
                var bytes = loaded.IsDependencyGraph
                    ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                    : loaded.Conversion.BundleBytes;
                contract = PreviewMonoShaderContract.Read(bytes, report);
            }
            if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
            if (!mono.CanSupport(contract, out var reason)) throw new NotSupportedException(reason);
            if (monoAttachment == null) monoAttachment = mono.Attach(camera);
            contracts[report] = contract;
            return contract;
        }
    }
}
