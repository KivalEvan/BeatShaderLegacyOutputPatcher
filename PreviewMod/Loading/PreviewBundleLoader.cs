using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Core;
using ShaderConversion.Unity;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;
using Logger = IPA.Logging.Logger;
using PreviewScriptStripper = ShaderConversion.BundleScriptStripper;

namespace AssetBundlePreview
{
    // This development consumer owns file access and Unity loading. Neither belongs in the conversion library.
    internal static class PreviewBundleLoader
    {
        private const int MaximumDecompressedPreviewBundleBytes = 256 * 1024 * 1024;

        // Cancellation cannot interrupt a native compression call. Serialize until that call
        // really completes, even when its coroutine has already been disposed as stale.
        private static readonly SemaphoreSlim ConversionGate = new SemaphoreSlim(1, 1);

        // One immutable choice supplies safety inspection, logged identities and native dispatch.
        // Plan snapshots remain their owners; shared preflight copies are made only while inspected.
        private sealed class SelectedArtifact
        {
            internal SelectedArtifact(string route, byte[] consumer, string expectedConsumerHash, string sharedHash,
                Func<byte[]> sharedCopy, Func<CancellationToken, OriginalContentLease> graphLoad,
                Func<CancellationToken, PreviewLegacyGraphLease> legacyLoad, JArray transformations, string obligationsPath)
            {
                Route = route; ConsumerBytes = consumer; ConsumerSha256 = Hash(consumer);
                if (ConsumerSha256 != expectedConsumerHash) throw new InvalidDataException("Selected consumer differs from its native load plan.");
                SharedSha256 = sharedHash; copyShared = sharedCopy; BeginGraphLoad = graphLoad; BeginLegacyLoad = legacyLoad;
                Transformations = transformations; ObligationsPath = obligationsPath;
            }
            internal string Route { get; }
            internal byte[] ConsumerBytes { get; }
            internal string ConsumerSha256 { get; }
            internal string SharedSha256 { get; }
            internal JArray Transformations { get; }
            internal string ObligationsPath { get; }
            private readonly Func<byte[]> copyShared;
            internal Func<CancellationToken, OriginalContentLease> BeginGraphLoad { get; }
            internal Func<CancellationToken, PreviewLegacyGraphLease> BeginLegacyLoad { get; }
            internal byte[] CopySharedBytes()
            {
                var bytes = copyShared();
                if (Hash(bytes) != SharedSha256) throw new InvalidDataException("Selected shared preflight bytes differ from the native load plan.");
                return bytes;
            }
            private static string Hash(byte[] bytes)
            {
                using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        private sealed class PreparedBundle
        {
            internal PreviewBundleSource Source;
            internal PreviewBundleSource NativeSource;
            internal PreviewScriptStripper.Report ScriptStripping;
            internal BundleMeshSchemaUpdateResult MeshSchemaUpdate;
            internal string AssetAddress;
            internal string CameraPrefabAddress;
            internal bool WholeAsset;
            internal string VertexOffscreenError;
            internal int[] WallRendererPath;
            internal BundleConversionResult Conversion;
            internal IReadOnlyList<ShaderConversionReport> NativeTrailReports;
            internal OriginalUnadmittedShaderGraphResult Graph;
            internal string GraphShaderDiagnosticsJson;
            internal ExceptionDispatchInfo GraphShaderDiagnosticsFailure;
            internal OriginalSharedDependencyPreviewPlan GraphPlan;
            internal PreparedCurrentUrpForwardBundle PreparedGraph;
            internal OriginalPreparedGraphCaptureLoadPlan PreparedGraphCaptureLoad;
            internal PreparedUrpMaterialFallbackBundle PreparedFallback;
            internal string PreparedGraphError;
            internal OriginalCurrentUrpForwardPreviewPlan CurrentForwardPlan;
            internal ShaderConversionReport CurrentForwardReport;
            internal string CurrentForwardPreparationError;
            internal bool UseCurrentForward;
            internal OriginalCameraCapturePreviewPlan CapturePlan;
            internal PreviewCameraCaptureArtifact CaptureArtifact;
            internal OriginalNativeSchedulingPreviewPlan SchedulingPlan;
            internal OriginalSubshaderIdentityPreviewPlan IdentityPlan;
            internal OriginalNativeVariantSelectionPreviewPlan VariantSelectionPlan;
            internal OriginalNativeDepthPropertyPreviewPlan DepthPropertyPlan;
            internal OriginalVertexBloomPropertyPreviewPlan BloomPropertyPlan;
            internal OriginalNamedGlobalTexturePropertyPreviewPlan NamedGlobalPropertyPlan;
            internal OriginalSharedViewport0PreviewPlan SharedViewport0Plan;
            internal OriginalSelectedPrefabPreviewPlan SelectedPrefabPlan;
            internal OriginalRetainedMonoTessellationShadowPreviewPlan NativeShadowPlan;
            internal string NativeShadowStatus = "NoNativeShadowSourcePlan";
            internal PreviewSubshaderIdentityArtifact IdentityArtifact;
            internal bool GraphAttempted;
            internal string GraphPreparationError;
            internal long Started;
            internal JArray MemoryStages = new JArray();

            internal void RecordMemory(string stage) => MemoryStages.Add(new JObject
            {
                ["stage"] = stage, ["elapsedMilliseconds"] = (Stopwatch.GetTimestamp() - Started) * 1000d / Stopwatch.Frequency,
                ["managedHeapBytes"] = GC.GetTotalMemory(false), ["fullCollectionCount"] = GC.CollectionCount(GC.MaxGeneration)
            });

            internal void ReleaseBuffers()
            {
                if (MemoryStages == null) return;
                // Transferred bundles, leases and shader families retain their own objects.
                // The completed task must not keep every unused preparation copy alive.
                Source = null; NativeSource = null; ScriptStripping = null; MeshSchemaUpdate = null; Conversion = null; NativeTrailReports = null;
                Graph = null; GraphPlan = null; PreparedGraph = null; PreparedGraphCaptureLoad = null; PreparedFallback = null; CurrentForwardPlan = null; CurrentForwardReport = null; CapturePlan = null; CaptureArtifact = null; SchedulingPlan = null; IdentityPlan = null; IdentityArtifact = null; SelectedPrefabPlan = null; NativeShadowPlan = null;
                GraphShaderDiagnosticsJson = null; GraphShaderDiagnosticsFailure = null;
                VariantSelectionPlan = null; DepthPropertyPlan = null; BloomPropertyPlan = null; NamedGlobalPropertyPlan = null; SharedViewport0Plan = null;
                MemoryStages = null;
            }
        }

        internal static IEnumerator Load(PreviewRequest request, JObject diagnostics, Action<PreviewLoadedBundle> receive,
            Func<bool> cancelled, Logger logger, Action<BundleConversionResult> receiveConversion,
            Func<BundleConversionResult, string> runtimeRejection, PreviewDependencyLoadContext dependencies = null,
            Func<OriginalUnadmittedShaderGraphResult, string> graphRuntimeRejection = null,
            Func<OriginalCurrentUrpForwardPreviewPlan, string> currentForwardRuntimeRejection = null,
            Func<PreparedCurrentUrpForwardBundle, string> preparedGraphRuntimeRejection = null)
        {
            if (request.CameraPrefabAddress != null && dependencies == null)
                throw new NotSupportedException("A camera companion requires the configured dependency graph loader.");
            diagnostics["wholePrefab"] = request.WholePrefab;
            diagnostics["convertShaders"] = request.ConvertShaders;
            var preparationAttempts = new JArray();
            diagnostics["preparationAttempts"] = preparationAttempts;
            var targetUnityVersion = Application.unityVersion;
            var options = new BundleConversionOptions { AllowPartialConversion = true };
            if (request.ExpectedSourceSha256 != null || request.Kind != PreviewKind.Asset)
            {
                options.MaximumInputBytes = FolderDiscovery.MaximumFileBytes;
                options.MaximumDecompressedBundleBytes = MaximumDecompressedPreviewBundleBytes;
            }
            using (var cancellation = new CancellationTokenSource())
            {
                var token = cancellation.Token;
                OriginalContentLease pendingLease = null;
                Dictionary<PreparedLegacyGraphicsPasses, OriginalContentLease> pendingVertex = null;
                PreviewLegacyGraphLease pendingLegacyConsumer = null;
                byte[] selectedBytes = null;
                SelectedArtifact selectedArtifact = null;
                Task<string> inspection = null;
                var queueWait = ConversionMeasurements.CurrentSession?.StartSpan("queue.wait");
                var conversion = Task.Run(async () =>
                {
                    try
                    {
                        await ConversionGate.WaitAsync(token).ConfigureAwait(false);
                        ConversionMeasurements.Add("queue.worker-acquired");
                    }
                    catch (OperationCanceledException) { ConversionMeasurements.Add("queue.cancelled-before-acquisition"); throw; }
                    finally { queueWait?.Dispose(); }
                    try
                    {
                        using var preparationMeasurement = ConversionMeasurements.BeginSpan("preparation.source-and-routes");
                        var started = Stopwatch.GetTimestamp();
                        var prepared = ReadSnapshot(request, options.MaximumInputBytes, token);
                        prepared.Started = started;
                        prepared.RecordMemory("Source inspection");
                        logger.Debug("Preview source snapshot ready: " + prepared.Source.BundleSha256);
                        var stripped = dependencies == null
                            ? PreviewDependencyGraphFactory.StripOwnedSnapshot(prepared.Source.BundleBytes, options.MaximumDecompressedBundleBytes, token)
                            : dependencies.StripScripts(prepared.Source.BundleBytes, options.MaximumDecompressedBundleBytes, token);
                        prepared.ScriptStripping = stripped.Report;
                        prepared.RecordMemory("Script stripping");
                        logger.Debug("Preview script stripping finished: " + stripped.Report.OutputSha256);
                        byte[] nativeBytes = stripped.BundleBytes;
                        if (targetUnityVersion == "6000.3.19f1")
                        {
                            prepared.MeshSchemaUpdate = UpdateOwnedSnapshot(nativeBytes, targetUnityVersion,
                                options.MaximumDecompressedBundleBytes, token, dependencies?.MeshSchemaUpdate);
                            nativeBytes = prepared.MeshSchemaUpdate.BundleBytes;
                            prepared.RecordMemory("Mesh schema update");
                            logger.Debug("Preview mesh schema update finished: " + prepared.MeshSchemaUpdate.SourceSha256
                                + "; output=" + prepared.MeshSchemaUpdate.OutputSha256 + "; upgraded=" + prepared.MeshSchemaUpdate.Objects.Count);
                        }
                        prepared.NativeSource = prepared.Source.ForPreview(nativeBytes, token);
                        if (request.ConvertShaders)
                        {
                            if (prepared.CameraPrefabAddress != null || dependencies?.PrepareMaterialFallback != null
                                || prepared.WholeAsset && dependencies?.VertexGraphicsCarrier != null)
                                PrepareGraph(prepared, dependencies, token, logger);
                            else
                            {
                                await PrepareStandaloneAsync(prepared, options, token, logger).ConfigureAwait(false);
                                if (dependencies != null && RequiresShaderGraph(prepared))
                                    PrepareGraph(prepared, dependencies, token, logger);
                            }
                        }
                        return prepared;
                    }
                    finally { ConversionGate.Release(); }
                }, token);
                try
                {
                    while (!conversion.IsCompleted)
                    {
                        if (cancelled()) throw new OperationCanceledException("Preview changed while shader conversion was running.");
                        yield return null;
                    }
                    if (cancelled()) throw new OperationCanceledException("Preview changed before loading converted data.");
                    var prepared = conversion.GetAwaiter().GetResult();
                    diagnostics["memoryStages"] = prepared.MemoryStages;
                    diagnostics["sourceSha256"] = prepared.Source.SourceSha256;
                    diagnostics["selectedBundleSha256"] = prepared.Source.BundleSha256;
                    diagnostics["previewScriptStripping"] = JObject.FromObject(prepared.ScriptStripping);
                    diagnostics["scriptFreeBundleSha256"] = prepared.ScriptStripping.OutputSha256;
                    diagnostics["meshSchemaUpdate"] = prepared.MeshSchemaUpdate == null
                        ? new JObject { ["status"] = "not-applied", ["targetUnityVersion"] = targetUnityVersion,
                            ["reason"] = "The mesh update has no verified profile for this player patch; existing preparation is unchanged." }
                        : new JObject { ["status"] = "completed", ["targetUnityVersion"] = prepared.MeshSchemaUpdate.TargetUnityVersion,
                            ["sourceSha256"] = prepared.MeshSchemaUpdate.SourceSha256,
                            ["outputSha256"] = prepared.MeshSchemaUpdate.OutputSha256,
                            ["objects"] = JArray.FromObject(prepared.MeshSchemaUpdate.Objects),
                            ["skippedSourceTypes"] = JArray.FromObject(prepared.MeshSchemaUpdate.SkippedSourceTypes) };
                    diagnostics["archiveEntry"] = prepared.Source.ArchiveEntry;
                    diagnostics["assetAddress"] = prepared.AssetAddress;
                    diagnostics["previewKind"] = PreviewKinds.Name(request.Kind);
                    diagnostics["wallRendererPath"] = prepared.WallRendererPath == null ? null : new JArray(prepared.WallRendererPath);
                    if (prepared.Conversion != null)
                        preparationAttempts.Add(new JObject
                        {
                            ["stage"] = "StandaloneConversion", ["sourceSha256"] = prepared.Conversion.SourceSha256,
                            ["outputSha256"] = prepared.Conversion.OutputSha256, ["hasOutput"] = prepared.Conversion.HasOutput,
                            ["isPartial"] = prepared.Conversion.IsPartial, ["diagnostics"] = JArray.FromObject(prepared.Conversion.Diagnostics)
                        });
                    // Stripping reports every serialized member, including files without
                    // scripts or Shaders, and verifies names against the output directory.
                    // Query live ownership here; no Unity-owned state crosses the task boundary.
                    var standaloneMembers = prepared.ScriptStripping.Members.Select(member => member.Member).ToArray();
                    var standaloneConflicts = PreviewLoadedBundle.FindStandaloneMemberConflicts(standaloneMembers);
                    if (standaloneConflicts.Length != 0)
                    {
                        diagnostics["standaloneNamespaceIsolation"] = new JObject
                        {
                            ["conflictingSerializedMembers"] = new JArray(standaloneConflicts),
                            ["scope"] = "Live preview-owned standalone bundles only; exact serialized member identities; separate original graph namespace required"
                        };
                        if (!request.ConvertShaders || dependencies == null)
                            throw new NotSupportedException("Serialized member(s) already belong to a live preview AssetBundle: "
                                + string.Join(", ", standaloneConflicts) + ". An explicitly configured converted graph preview is required for isolated coexistence.");
                        if (!prepared.GraphAttempted)
                        {
                            // Reuse the preparation task's retained-buffer cleanup for this
                            // second managed phase, including cancellation during compression.
                            conversion = Task.Run(async () =>
                            {
                                await ConversionGate.WaitAsync(token).ConfigureAwait(false);
                                try { PrepareGraph(prepared, dependencies, token, logger); return prepared; }
                                finally { ConversionGate.Release(); }
                            }, token);
                            while (!conversion.IsCompleted)
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while isolated graph preparation was running.");
                                yield return null;
                            }
                            if (cancelled()) throw new OperationCanceledException("Preview changed before receiving isolated graph preparation.");
                            prepared = conversion.GetAwaiter().GetResult();
                        }
                    }
                    selectedBytes = prepared.NativeSource.BundleBytes;
                    var useConvertedBytes = false;
                    var useGraph = false;
                    if (request.ConvertShaders && prepared.GraphAttempted)
                    {
                        var graph = prepared.Graph;
                        var rejection = prepared.GraphPreparationError;
                        if (prepared.CameraPrefabAddress != null && prepared.PreparedGraph == null)
                            rejection = prepared.PreparedGraphError ?? rejection ?? "No prepared camera companion graph is available.";
                        if (rejection == null && graph?.HasArtifacts == true)
                        {
                            logger.Debug("Preparing original dependency viewer runtime: " + prepared.Source.BundleSha256);
                            rejection = prepared.PreparedGraph != null
                                ? preparedGraphRuntimeRejection == null ? "Prepared graph camera runtime preparation was not supplied."
                                    : preparedGraphRuntimeRejection(prepared.PreparedGraph)
                                : graphRuntimeRejection == null ? "Controlled graph preview runtime preparation was not supplied."
                                    : graphRuntimeRejection(graph);
                            if (prepared.PreparedGraph == null && dependencies.AllowCurrentUrpForwardPreview)
                            {
                                // Ordinary readiness also admits diagnostic native inputs. An explicit
                                // opt-in prefers the proved current-lighting plan when one is available.
                                var forwardRejection = prepared.CurrentForwardPreparationError;
                                if (prepared.CurrentForwardPlan != null)
                                {
                                    forwardRejection = currentForwardRuntimeRejection == null
                                        ? "The consuming preview did not supply current-forward runtime preparation."
                                        : currentForwardRuntimeRejection(prepared.CurrentForwardPlan);
                                    if (forwardRejection == null) { prepared.UseCurrentForward = true; rejection = null; }
                                }
                                diagnostics["currentUrpForwardPreparation"] = new JObject
                                {
                                    ["optIn"] = true, ["selected"] = prepared.UseCurrentForward,
                                    ["rejection"] = forwardRejection, ["sourceObjectsReplaced"] = false,
                                    ["collectorOwnershipClaimed"] = false
                                };
                            }
                        }
                        var graphDiagnostics = GraphDiagnostics(graph, rejection,
                            prepared.GraphShaderDiagnosticsJson, prepared.GraphShaderDiagnosticsFailure);
                        preparationAttempts.Add(new JObject
                        {
                            ["stage"] = "GraphRuntimePreparation", ["sourceSha256"] = graph?.ConsumerSourceSha256,
                            ["consumerSha256"] = graph?.ConsumerArtifactSha256, ["sharedSha256"] = graph?.SharedArtifactSha256,
                            ["hasArtifacts"] = graph?.HasArtifacts == true,
                            ["diagnostics"] = graph == null ? new JArray() : JArray.FromObject(graph.Diagnostics),
                            ["runtimeRejection"] = rejection,
                            ["preparedGraphRejection"] = prepared.PreparedGraphError
                        });
                        prepared.RecordMemory("Graph runtime preparation and diagnostics");
                        if (prepared.GraphPlan != null)
                            graphDiagnostics["sharedDependencyProjection"] = new JObject
                            {
                                ["scope"] = "Complete consumer; required shared targets and recursive PPtr closure only",
                                ["preservesCompleteConsumer"] = true, ["preservesCompleteSharedResources"] = false,
                                ["originalFullSharedSha256"] = prepared.GraphPlan.OriginalFullSharedSha256,
                                ["projectedSharedSha256"] = prepared.GraphPlan.SharedSha256,
                                ["retainedObjectCount"] = prepared.GraphPlan.RetainedSharedObjectCount,
                                ["omittedObjectCount"] = prepared.GraphPlan.OmittedSharedObjectCount,
                                ["members"] = JArray.FromObject(prepared.GraphPlan.SharedMembers),
                                ["runtimeAdmissionAllowed"] = false
                            };
                        diagnostics["dependencyGraphConversion"] = graphDiagnostics;
                        if (graph?.HasArtifacts == true && prepared.GraphPlan != null && rejection == null)
                        {
                            diagnostics["conversion"] = graphDiagnostics;
                            selectedBytes = prepared.PreparedGraph == null ? prepared.GraphPlan.CopyConsumerArtifactBytes()
                                : prepared.PreparedGraphCaptureLoad?.CopyConsumerArtifactBytes() ?? prepared.PreparedGraph.GraphContentPlan.CopyConsumerArtifactBytes();
                            useConvertedBytes = true;
                            useGraph = true;
                        }
                        else
                        {
                            if (graph != null)
                                foreach (var diagnostic in graph.Diagnostics) logger.Warn("Preview dependency graph rejected: " + diagnostic.Message);
                            if (rejection != null) logger.Warn("Preview dependency graph unavailable: " + rejection);
                        }
                    }
                    if (prepared.CameraPrefabAddress != null && !useGraph)
                    {
                        var reason = (string)diagnostics["dependencyGraphConversion"]?["runtimeRejection"]
                            ?? "No prepared camera companion graph is available.";
                        throw new NotSupportedException("The selected camera companion needs a prepared graph that retains both prefabs. " + reason);
                    }
                    if (standaloneConflicts.Length != 0 && !useGraph)
                    {
                        var rejection = (string)diagnostics["dependencyGraphConversion"]?["runtimeRejection"]
                            ?? prepared.GraphPreparationError
                            ?? string.Join("; ", prepared.Graph?.Diagnostics.Select(diagnostic => diagnostic.Message) ?? Array.Empty<string>());
                        if (string.IsNullOrEmpty(rejection)) rejection = "No complete isolated graph artifact was prepared";
                        throw new NotSupportedException("Isolated coexistence for serialized member(s) " + string.Join(", ", standaloneConflicts)
                            + " was rejected: " + rejection + ". No standalone load was attempted.");
                    }
                    if (request.ConvertShaders && !useGraph)
                    {
                        if (prepared.Conversion == null)
                        {
                            conversion = Task.Run(async () =>
                            {
                                await ConversionGate.WaitAsync(token).ConfigureAwait(false);
                                try
                                {
                                    await PrepareStandaloneAsync(prepared, options, token, logger).ConfigureAwait(false);
                                    return prepared;
                                }
                                finally { ConversionGate.Release(); }
                            }, token);
                            while (!conversion.IsCompleted)
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while standalone recovery was running.");
                                yield return null;
                            }
                            if (cancelled()) throw new OperationCanceledException("Preview changed before loading standalone recovery.");
                            prepared = conversion.GetAwaiter().GetResult();
                            preparationAttempts.Add(new JObject
                            {
                                ["stage"] = "StandaloneConversion", ["sourceSha256"] = prepared.Conversion.SourceSha256,
                                ["outputSha256"] = prepared.Conversion.OutputSha256, ["hasOutput"] = prepared.Conversion.HasOutput,
                                ["isPartial"] = prepared.Conversion.IsPartial, ["diagnostics"] = JArray.FromObject(prepared.Conversion.Diagnostics)
                            });
                        }
                        var result = prepared.Conversion;
                        receiveConversion(result);
                        var rejection = result.HasOutput ? runtimeRejection(result) : null;
                        preparationAttempts.Add(new JObject
                        {
                            ["stage"] = "StandaloneRuntimePreparation", ["sourceSha256"] = result.SourceSha256,
                            ["outputSha256"] = result.OutputSha256, ["hasOutput"] = result.HasOutput,
                            ["runtimeRejection"] = rejection
                        });
                        diagnostics["conversion"] = new JObject
                        {
                            ["success"] = result.Success, ["hasOutput"] = result.HasOutput, ["isPartial"] = result.IsPartial, ["target"] = result.Target,
                            ["sourceSha256"] = result.SourceSha256, ["outputSha256"] = result.OutputSha256,
                            ["preservedNonShaderObjects"] = result.PreservedNonShaderObjects,
                            ["preservedUnconvertedShaders"] = result.PreservedUnconvertedShaders,
                            ["shaders"] = PreviewDiagnosticJson.Snapshot(result.Shaders), ["diagnostics"] = JArray.FromObject(result.Diagnostics),
                            ["runtimeBufferPlans"] = PreviewDiagnosticJson.Snapshot(result.RuntimeBufferPlans),
                            ["runtimeBufferPlanOccurrences"] = PreviewDiagnosticJson.Snapshot(result.RuntimeBufferPlanOccurrences),
                            ["runtimeBufferPlanGroups"] = PreviewDiagnosticJson.Snapshot(result.RuntimeBufferPlanGroups),
                            ["runtimeBufferPlanConflicts"] = PreviewDiagnosticJson.Snapshot(result.RuntimeBufferPlanConflicts),
                            ["runtimeRequirements"] = PreviewDiagnosticJson.Snapshot(result.RuntimeRequirements),
                            ["runtimePreflightReady"] = result.HasOutput && rejection == null,
                            ["runtimePreflightScope"] = "Converted shaders only; unchanged shaders are unverified",
                            ["runtimeRejection"] = rejection,
                            ["libraryModuleVersionId"] = typeof(BundleConverter).Module.ModuleVersionId.ToString(),
                            ["coreModuleVersionId"] = typeof(ShaderConversion.Core.D3D11StereoConverter).Module.ModuleVersionId.ToString(),
                            ["loadedConvertedBytes"] = false
                        };
                        if (result.HasOutput && rejection == null)
                        {
                            foreach (var diagnostic in result.Diagnostics) logger.Warn("Preview shader left unchanged: " + diagnostic.Message);
                            selectedBytes = result.BundleBytes;
                            useConvertedBytes = true;
                        }
                        else
                        {
                            foreach (var diagnostic in result.Diagnostics) logger.Warn("Preview conversion rejected: " + diagnostic.Message);
                            if (rejection != null) logger.Warn("Preview runtime requirements unavailable: " + rejection);
                            // Showing the original is an explicit preview-only policy, never conversion success.
                        }
                        prepared.RecordMemory("Standalone runtime preparation and diagnostics");
                    }
                    var useTagOnlyConsumerIdentity = request.AllowTagOnlyConsumerIdentity;
                    if (useTagOnlyConsumerIdentity && (!useGraph || !useConvertedBytes))
                        throw new NotSupportedException("Tag-only consumer identity requires a complete converted dependency graph.");
                    var expectedLegacyConsumerSha256 = PreviewLegacyGraphLease.GetExpectedConsumerSha256(prepared.Source.SourceSha256);
                    var useLegacyConsumer = useTagOnlyConsumerIdentity || useGraph && expectedLegacyConsumerSha256 != null;
                    if (prepared.UseCurrentForward && useLegacyConsumer)
                        throw new NotSupportedException("Current-forward preview cannot replace the separately requested legacy-consumer ownership route.");
                    if (useLegacyConsumer)
                    {
                        if (!useTagOnlyConsumerIdentity && prepared.GraphPlan.ConsumerSha256 != expectedLegacyConsumerSha256)
                            throw new InvalidDataException("The exact-source legacy consumer probe requires the pinned unchanged converted consumer artifact.");
                        PreviewShaderIdentity.SelectConsumerLocalGraphMaterialReports(prepared.Graph, prepared.AssetAddress);
                        diagnostics["legacyGraphConsumerRoute"] = new JObject
                        {
                            ["scope"] = useTagOnlyConsumerIdentity ? "Explicit tag-only consumer identity capability; exact composed pair and complete native prefab association" : "Exact-source development preview; complete consumer preserved via AssetBundle API",
                            ["tagOnlyConsumerIdentityOptIn"] = useTagOnlyConsumerIdentity,
                            ["sourceSha256"] = prepared.Source.SourceSha256,
                            ["consumerSha256"] = prepared.GraphPlan.ConsumerSha256,
                            ["consumerContentFilesLoaded"] = false, ["selectedMaterialShaderProvenance"] = "Consumer-local complete serialized/native prefab traversal",
                            ["externalMeshPolicy"] = "Exact original external PPtrs restored only on inactive owned clones from native owned projected shared Mesh getters",
                            ["offlineSelectedClosureComplete"] = prepared.Graph.SelectedClosureComplete,
                            ["fallbackDependencyBindingsQualified"] = false, ["productionAdmission"] = false
                        };
                    }
                    // The coroutine owns all Unity API access. Inspect exactly the buffer selected
                    // above, including raw/original fallback bytes, before the single native load.
                    if (GraphicsSettings.currentRenderPipeline != null)
                    {
                        inspection = Task.Run(async () =>
                        {
                            await ConversionGate.WaitAsync(token).ConfigureAwait(false);
                            try
                            {
                                if (!prepared.UseCurrentForward && prepared.PreparedGraph == null)
                                {
                                    var selectedGraphReports = useConvertedBytes && useGraph
                                        ? PreviewShaderIdentity.SelectParticipatingGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true)
                                        : null;
                                    bool unrelatedCaptureProjection = useConvertedBytes && useGraph && !useLegacyConsumer
                                        && prepared.Graph.Shaders.Any(shader => PreviewCameraCaptureArtifact.DeclaresCapture(shader.Report))
                                        && !selectedGraphReports.Any(PreviewCameraCaptureArtifact.DeclaresCapture);
                                    if (useConvertedBytes)
                                    {
                                        bool needsCapture = useGraph ? !unrelatedCaptureProjection && prepared.Graph.Shaders.Any(shader => PreviewCameraCaptureArtifact.DeclaresCapture(shader.Report))
                                            : prepared.Conversion.Shaders.Any(PreviewCameraCaptureArtifact.DeclaresCapture);
                                        if (needsCapture)
                                        {
                                            if (useLegacyConsumer) throw new NotSupportedException("The separate legacy-consumer route cannot load a capture derivative.");
                                            if (useGraph)
                                            {
                                                prepared.CapturePlan = OriginalCameraCapturePreviewPlan.Create(prepared.GraphPlan, prepared.Graph, exposeNativeMaterialInputs: true);
                                                selectedBytes = prepared.CapturePlan.Consumer.CopyBytes();
                                            }
                                            else
                                            {
                                                prepared.CaptureArtifact = PreviewCameraCaptureArtifact.Create(selectedBytes, prepared.Conversion.Shaders, exposeNativeMaterialInputs: true);
                                                selectedBytes = prepared.CaptureArtifact.CopyBytes();
                                            }
                                        }
                                    }
                                    if (useConvertedBytes)
                                    {
                                        var trails = useGraph ? PreviewShaderIdentity.SelectGraphNativeTrailReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true)
                                            : prepared.NativeTrailReports ?? PreviewShaderIdentity.SelectNativeTrailReports(prepared.Conversion, prepared.AssetAddress, deferDormantSourceNullShaders: true);
                                        var billboardBodyTrails = useGraph
                                            ? PreviewShaderIdentity.SelectGraphNativeBillboardBodyTrailReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true)
                                            : Array.Empty<ShaderConversionReport>();
                                        var completeCaptureArrays = useGraph ? PreviewShaderIdentity.SelectGraphCompleteStaticCaptureRoles(prepared.Graph, prepared.AssetAddress)
                                            : Array.Empty<PreviewNativeParticleRoleRequest>();
                                        var completeCaptureOwners = new HashSet<Tuple<string, long>>(completeCaptureArrays
                                            .Select(role => Tuple.Create(role.RendererFile, role.RendererPathId)));
                                        IReadOnlyList<PreviewNativeParticleRoleRequest> particleRoles = useGraph ? PreviewShaderIdentity.SelectGraphParticleRoles(prepared.Graph, prepared.AssetAddress)
                                            .Concat(PreviewShaderIdentity.SelectGraphNullableStaticRoles(prepared.Graph, prepared.AssetAddress)
                                                .Where(role => !completeCaptureOwners.Contains(Tuple.Create(role.RendererFile, role.RendererPathId))))
                                            .Concat(completeCaptureArrays.Count != 0 ? completeCaptureArrays
                                                : PreviewShaderIdentity.SelectGraphNullableStaticCaptureRoles(prepared.Graph, prepared.AssetAddress)).ToArray()
                                            : Array.Empty<PreviewNativeParticleRoleRequest>();
                                        if (trails.Count != 0 || billboardBodyTrails.Count != 0 || particleRoles.Count != 0)
                                        {
                                            if (useGraph)
                                            {
                                                var plan = OriginalNativeSchedulingPreviewPlan.Create(prepared.GraphPlan, prepared.Graph, trails,
                                                    prepared.CapturePlan, billboardBodyTrails, particleRoles);
                                                if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0
                                                    || plan.Consumer.ParticleRoles.Count != 0 || plan.Shared.ParticleRoles.Count != 0)
                                                {
                                                    if (useLegacyConsumer) throw new NotSupportedException("The separate legacy-consumer route cannot own added private Shader identities.");
                                                    prepared.SchedulingPlan = plan;
                                                    selectedBytes = plan.Consumer.CopyBytes();
                                                }
                                            }
                                            else if (PreviewNativeSchedulingArtifact.Create(selectedBytes, trails).Receipts.Count != 0
                                                || billboardBodyTrails.Count != 0 && PreviewNativeSchedulingArtifact.CreateBillboardBodyAndTrail(selectedBytes, billboardBodyTrails).Receipts.Count != 0)
                                                throw new NotSupportedException("Private native scheduling requires exact typed graph Shader getters; the standalone loader cannot qualify an added Shader identity.");
                                        }
                                    }
                                    if (useConvertedBytes)
                                    {
                                        if (useGraph)
                                        {
                                            var plan = OriginalSubshaderIdentityPreviewPlan.Create(prepared.GraphPlan, prepared.Graph, prepared.CapturePlan, prepared.SchedulingPlan);
                                            if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0 || useTagOnlyConsumerIdentity)
                                            {
                                                if (useLegacyConsumer && !useTagOnlyConsumerIdentity) throw new NotSupportedException("The separate legacy-consumer route cannot qualify a private SubShader identity derivative.");
                                                if (useTagOnlyConsumerIdentity && (!plan.IsTagOnly || plan.Consumer.Receipts.Count == 0))
                                                    throw new NotSupportedException("Explicit consumer identity requires a selected tag-only consumer Shader derivative.");
                                                prepared.IdentityPlan = plan; selectedBytes = plan.Consumer.CopyBytes();
                                            }
                                        }
                                        else
                                        {
                                            var artifact = PreviewSubshaderIdentityArtifact.Create(prepared.Conversion.BundleBytes, prepared.Conversion.Shaders, prepared.CaptureArtifact);
                                            if (artifact.Receipts.Count != 0) { prepared.IdentityArtifact = artifact; selectedBytes = artifact.CopyBytes(); }
                                        }
                                    }
                                    if (useConvertedBytes && useGraph)
                                    {
                                        var plan = OriginalNativeVariantSelectionPreviewPlan.Create(prepared.GraphPlan, prepared.Graph,
                                            PreviewShaderIdentity.SelectParticipatingGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true),
                                            prepared.CapturePlan, prepared.SchedulingPlan, prepared.IdentityPlan);
                                        if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0)
                                        {
                                            if (useLegacyConsumer) throw new NotSupportedException("The separate legacy-consumer route cannot own private equivalent-variant Shader identities.");
                                            prepared.VariantSelectionPlan = plan; selectedBytes = plan.Consumer.CopyBytes();
                                        }
                                    }
                                    if (useConvertedBytes && useGraph)
                                    {
                                        var plan = OriginalNativeDepthPropertyPreviewPlan.Create(prepared.GraphPlan, prepared.Graph,
                                            PreviewShaderIdentity.SelectGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true),
                                            prepared.CapturePlan, prepared.SchedulingPlan, prepared.IdentityPlan, prepared.VariantSelectionPlan);
                                        if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0)
                                        {
                                            if (useLegacyConsumer) throw new NotSupportedException("The separate legacy-consumer route cannot own private current-depth Shader declarations.");
                                            prepared.DepthPropertyPlan = plan; selectedBytes = plan.Consumer.CopyBytes();
                                        }
                                    }
                                    if (useConvertedBytes && useGraph && !useLegacyConsumer
                                        && prepared.Graph.Shaders.Any(shader => shader.Report != null && shader.Report.RuntimeRequirements.Any(requirement =>
                                            requirement.Original2021Source != null && requirement.Original2021Source.Textures.Any(texture =>
                                                texture.BindingName == "_BloomPrePassTexture" && texture.UnityDimension == 2))))
                                    {
                                        var plan = OriginalVertexBloomPropertyPreviewPlan.Create(prepared.GraphPlan, prepared.Graph,
                                            PreviewShaderIdentity.SelectGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true),
                                            prepared.CapturePlan, prepared.SchedulingPlan, prepared.IdentityPlan, prepared.VariantSelectionPlan, prepared.DepthPropertyPlan);
                                        if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0)
                                        { prepared.BloomPropertyPlan = plan; selectedBytes = plan.Consumer.CopyBytes(); }
                                    }
                                    if (useConvertedBytes && useGraph && !useLegacyConsumer
                                        && prepared.Graph.Shaders.Any(shader => shader.Report != null && shader.Report.RuntimeRequirements.Any(requirement =>
                                            requirement.Kind == "StaticMonoNamedGlobalTextureTransform"
                                                || requirement.BindingName == "_AudioTexture" && requirement.NativeTexture?.TextureDimension == 2)))
                                    {
                                        var plan = OriginalNamedGlobalTexturePropertyPreviewPlan.CreateWithOptionalAudio(prepared.GraphPlan, prepared.Graph,
                                            PreviewShaderIdentity.SelectGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true),
                                            prepared.CapturePlan, prepared.SchedulingPlan, prepared.IdentityPlan, prepared.VariantSelectionPlan,
                                            prepared.DepthPropertyPlan, prepared.BloomPropertyPlan);
                                        if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0)
                                        { prepared.NamedGlobalPropertyPlan = plan; selectedBytes = plan.Consumer.CopyBytes(); }
                                    }
                                    if (useConvertedBytes && useGraph && !useLegacyConsumer
                                        && prepared.Graph.Shaders.Any(shader => shader.Report?.RuntimeRequirements.Any(r => r.OriginalSpiSource?.StaticFirstEye != null) == true))
                                    {
                                        var selectedReports = PreviewShaderIdentity.SelectGraphMaterialReports(prepared.Graph, prepared.AssetAddress, deferDormantSourceNullShaders: true)
                                            .Where(report => report.RuntimeRequirements.Any(r => r.OriginalSpiSource?.StaticFirstEye != null)).ToArray();
                                        if (selectedReports.Length != 0)
                                        {
                                            var plan = OriginalSharedViewport0PreviewPlan.Create(prepared.GraphPlan, prepared.Graph, selectedReports,
                                                prepared.CapturePlan, prepared.SchedulingPlan, prepared.IdentityPlan, prepared.VariantSelectionPlan,
                                                prepared.DepthPropertyPlan, prepared.BloomPropertyPlan, prepared.NamedGlobalPropertyPlan);
                                            if (plan.Consumer.Receipts.Count != 0 || plan.Shared.Receipts.Count != 0)
                                            { prepared.SharedViewport0Plan = plan; selectedBytes = plan.Consumer.CopyBytes(); }
                                        }
                                    }
                                    if (unrelatedCaptureProjection)
                                    {
                                        if (prepared.CapturePlan != null || prepared.SchedulingPlan != null || prepared.VariantSelectionPlan != null
                                            || prepared.DepthPropertyPlan != null || prepared.BloomPropertyPlan != null
                                            || prepared.NamedGlobalPropertyPlan != null || prepared.SharedViewport0Plan != null)
                                            throw new NotSupportedException("Selected-prefab ContentFile projection currently composes only the source or tag-only identity plan.");
                                        prepared.SelectedPrefabPlan = OriginalSelectedPrefabPreviewPlan.Create(prepared.GraphPlan, prepared.Graph,
                                            selectedGraphReports, prepared.IdentityPlan);
                                        selectedBytes = prepared.SelectedPrefabPlan.CopyConsumerArtifactBytes();
                                    }
                                    if (useConvertedBytes && useGraph && !useLegacyConsumer && dependencies.AllowTessellationPointTopologyApproximation)
                                    {
                                        if (prepared.CapturePlan != null || prepared.SchedulingPlan != null || prepared.IdentityPlan != null
                                            || prepared.VariantSelectionPlan != null || prepared.DepthPropertyPlan != null || prepared.BloomPropertyPlan != null
                                            || prepared.NamedGlobalPropertyPlan != null || prepared.SharedViewport0Plan != null)
                                            prepared.NativeShadowStatus = "ExistingPrivatePredecessorPreserved";
                                        else if (OriginalRetainedMonoTessellationShadowPreviewPlan.TryCreateForNativeRenderer(prepared.GraphPlan, prepared.Graph,
                                            selectedGraphReports, dependencies.AllowTessellationPointTopologyApproximation,
                                            out var nativePlan, out var nativeStatus))
                                        {
                                            prepared.NativeShadowPlan = nativePlan; prepared.SelectedPrefabPlan = null;
                                            prepared.NativeShadowStatus = nativeStatus; selectedBytes = nativePlan.CopyConsumerArtifactBytes();
                                        }
                                        else prepared.NativeShadowStatus = nativeStatus;
                                    }
                                }
                                selectedArtifact = SelectArtifact(prepared, selectedBytes, useConvertedBytes, useGraph,
                                    useLegacyConsumer, useTagOnlyConsumerIdentity, dependencies);
                                var rejection = PreviewGrabPassSafety.Inspect(selectedArtifact.ConsumerBytes, options.MaximumDecompressedBundleBytes, token);
                                if (rejection == null && useGraph)
                                    rejection = PreviewGrabPassSafety.Inspect(selectedArtifact.CopySharedBytes(),
                                        options.MaximumDecompressedBundleBytes, token);
                                if (rejection == null && prepared.UseCurrentForward)
                                    rejection = PreviewGrabPassSafety.Inspect(prepared.CurrentForwardPlan.CopyConsumerArtifactBytes(),
                                        options.MaximumDecompressedBundleBytes, token);
                                return rejection;
                            }
                            finally { ConversionGate.Release(); }
                        }, token);
                        try
                        {
                            while (!inspection.IsCompleted)
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while bundle safety inspection was running.");
                                yield return null;
                            }
                            if (cancelled()) throw new OperationCanceledException("Preview changed before loading inspected data.");
                            var safetyRejection = inspection.GetAwaiter().GetResult();
                            preparationAttempts.Add(new JObject
                            {
                                ["stage"] = "SelectedArtifactSafety", ["route"] = selectedArtifact.Route,
                                ["consumerSha256"] = selectedArtifact.ConsumerSha256, ["sharedSha256"] = selectedArtifact.SharedSha256,
                                ["rejection"] = safetyRejection
                            });
                            prepared.RecordMemory("Safety inspection");
                            if (prepared.CapturePlan != null || prepared.CaptureArtifact != null)
                            {
                                var captureArtifacts = prepared.CapturePlan == null ? new[] { prepared.CaptureArtifact }
                                    : new[] { prepared.CapturePlan.Consumer, prepared.CapturePlan.Shared };
                                diagnostics["cameraCaptureDerivative"] = new JObject
                                {
                                    ["scope"] = "Owned FPFC preview derivative: remove audited programless GrabPass records and expose proved absent typed resource inputs for owned native draws; preserve all ordinary passes/programs/materials/geometry. Current camera capture inside controlled draw order; original pixels/host-transparent interleave/XR unqualified.",
                                    ["artifacts"] = new JArray(captureArtifacts.Select(artifact => new JObject {
                                        ["originalSha256"] = artifact.OriginalSha256, ["derivativeSha256"] = artifact.Sha256,
                                        ["appendedMaterialInputs"] = JArray.FromObject(artifact.AppendedMaterialInputs),
                                        ["omittedPasses"] = JArray.FromObject(artifact.Omissions),
                                        ["passes"] = new JArray(artifact.Contracts.Select(contract => new JObject {
                                            ["serializedFile"] = contract.Report.SerializedFile, ["shaderPathId"] = contract.Report.ShaderPathId,
                                            ["capture"] = JObject.FromObject(contract.CameraCapture) })) }))
                                };
                            }
                            if (prepared.SelectedPrefabPlan != null)
                                diagnostics["selectedPrefabProjection"] = new JObject
                                {
                                    ["scope"] = "ContentFile/GetObject only; authenticated source address/PathID and complete recursive pointer/Material-owner closure. Container omitted; no AssetBundle/address enumeration.",
                                    ["preservesCompleteConsumer"] = false, ["runtimeAdmissionAllowed"] = false,
                                    ["containerAddress"] = prepared.SelectedPrefabPlan.ContainerAddress, ["prefabPathId"] = prepared.SelectedPrefabPlan.PrefabPathId,
                                    ["consumerSourceSha256"] = prepared.SelectedPrefabPlan.OriginalConsumerSha256,
                                    ["consumerSha256"] = prepared.SelectedPrefabPlan.ConsumerSha256,
                                    ["sharedSourceSha256"] = prepared.SelectedPrefabPlan.OriginalSharedSha256,
                                    ["sharedSha256"] = prepared.SelectedPrefabPlan.SharedSha256,
                                    ["members"] = JArray.FromObject(prepared.SelectedPrefabPlan.Members)
                                };
                            if (prepared.IdentityPlan != null || prepared.IdentityArtifact != null)
                            {
                                var artifacts = prepared.IdentityPlan != null ? new[] { prepared.IdentityPlan.Consumer, prepared.IdentityPlan.Shared } : new[] { prepared.IdentityArtifact };
                                diagnostics["subshaderIdentityDerivative"] = new JObject
                                {
                                    ["scope"] = "Private reversible SubShader tags only; active primary requires native GetTag(false); alternate inputs remain unsupported",
                                    ["artifacts"] = new JArray(artifacts.Select(artifact => new JObject {
                                        ["originalSha256"] = artifact.OriginalSha256, ["derivativeSha256"] = artifact.Sha256,
                                        ["receipts"] = JArray.FromObject(artifact.Receipts) }))
                                };
                            }
                            if (prepared.SchedulingPlan != null)
                            {
                                var artifacts = new[] { prepared.SchedulingPlan.Consumer, prepared.SchedulingPlan.Shared };
                                diagnostics["nativeSchedulingDerivative"] = new JObject
                                {
                                    ["scope"] = "Private native trail scheduling only; authored LightMode/input contracts and every original object/PPtr retained; one private Shader added with recorded private names and native tag; programs, selectors, render state and stock companions preserved. Live exclusive private-Shader consumer closure required.",
                                    ["artifacts"] = new JArray(artifacts.Select(artifact => new JObject {
                                        ["sourceSha256"] = artifact.OriginalSha256, ["derivativeSha256"] = artifact.Sha256,
                                        ["receipts"] = JArray.FromObject(artifact.Receipts) }))
                                };
                            }
                            if (prepared.VariantSelectionPlan != null)
                            {
                                var artifacts = new[] { prepared.VariantSelectionPlan.Consumer, prepared.VariantSelectionPlan.Shared };
                                diagnostics["nativeEquivalentVariantDerivative"] = new JObject
                                {
                                    ["scope"] = "Added private camera Shader copies; every remaining SPI candidate has identical executable, envelope, bindings and serialized ABI. Original objects, full program tables, authored state and non-camera passes are retained. Native keyword and strict matching policy unchanged; native errors remain failures.",
                                    ["artifacts"] = new JArray(artifacts.Select(artifact => new JObject {
                                        ["sourceSha256"] = artifact.OriginalSha256, ["derivativeSha256"] = artifact.Sha256,
                                        ["receipts"] = JArray.FromObject(artifact.Receipts) }))
                                };
                            }
                            diagnostics["grabPassSafety"] = new JObject
                            {
                                ["scope"] = useGraph ? "Complete consumer and projected required shared dependency bytes; native GrabPass presence only"
                                    : "Selected bundle bytes; native GrabPass presence only",
                                ["selectedConvertedBytes"] = useConvertedBytes,
                                ["consumerSha256"] = selectedArtifact.ConsumerSha256,
                                ["sharedSha256"] = selectedArtifact.SharedSha256,
                                ["rejection"] = safetyRejection
                            };
                            // Recheck the actual active pipeline after the managed task, not a
                            // quality/default pipeline setting or a task-thread Unity getter.
                            if (GraphicsSettings.currentRenderPipeline != null && safetyRejection != null)
                            {
                                string preparationRejection = !useConvertedBytes
                                    ? (string)diagnostics["dependencyGraphConversion"]?["runtimeRejection"]
                                        ?? (string)diagnostics["conversion"]?["runtimeRejection"]
                                    : null;
                                string message = string.IsNullOrEmpty(preparationRejection) ? safetyRejection
                                    : "Converted preview runtime preparation was rejected: " + preparationRejection
                                        + " Original-byte fallback is blocked: " + safetyRejection;
                                throw new PreviewGrabPassBlockedException(message);
                            }
                        }
                        finally
                        {
                            if (!inspection.IsCompleted) cancellation.Cancel();
                            inspection.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                        }
                    }
                    if (useTagOnlyConsumerIdentity && prepared.IdentityPlan == null)
                        throw new NotSupportedException("Explicit consumer identity requires completed tag-only graph runtime preparation.");
                    if (cancelled()) throw new OperationCanceledException("Preview changed before native bundle loading.");
                    if (selectedArtifact == null) selectedArtifact = SelectArtifact(prepared, selectedBytes, useConvertedBytes,
                        useGraph, useLegacyConsumer, useTagOnlyConsumerIdentity, dependencies);
                    if (prepared.PreparedGraphCaptureLoad != null)
                    {
                        var plan = prepared.PreparedGraphCaptureLoad;
                        diagnostics["preparedGraphCaptureLoad"] = new JObject
                        {
                            ["sourceConsumerSha256"] = plan.Source.ConsumerSha256, ["consumerSha256"] = plan.ConsumerSha256,
                            ["sourceSharedSha256"] = plan.Source.SharedSha256, ["sharedSha256"] = plan.SharedSha256,
                            ["runtimeAdmissionAllowed"] = false,
                            ["captureShaders"] = new JArray(plan.CaptureShaders.Select(shader => new JObject
                            {
                                ["archive"] = shader.Archive.ToString(), ["memberId"] = shader.MemberId,
                                ["serializedFile"] = shader.SerializedFile, ["shaderPathId"] = shader.ShaderPathId,
                                ["sourceShaderSha256"] = shader.SourceShaderSha256, ["loadedShaderSha256"] = shader.LoadedShaderSha256,
                                ["omittedCapture"] = shader.Omission == null ? null : JObject.FromObject(shader.Omission.Pass),
                                ["contracts"] = new JArray(shader.Contracts.Select(contract => new JObject
                                { ["sourceOrdinaryPass"] = contract.CameraCapture.SourceOrdinaryPass,
                                    ["loadedOrdinaryPass"] = contract.PassIndex, ["capture"] = JObject.FromObject(contract.CameraCapture) }))
                            }))
                        };
                    }
                    diagnostics["preparedGraphCameraRoles"] = new JObject
                    {
                        ["selected"] = prepared.PreparedGraph != null, ["preparationError"] = prepared.PreparedGraphError,
                        ["projections"] = prepared.PreparedGraph == null ? new JArray() : new JArray(prepared.PreparedGraph.GraphContentPlan.Projections.Select(projection => new JObject
                        {
                            ["memberId"] = projection.MemberId, ["serializedFile"] = projection.SerializedFile,
                            ["sourceShaderPathId"] = projection.SourceShaderPathId, ["derivedShaderPathId"] = projection.DerivedShaderPathId,
                            ["role"] = projection.Role.ToString(), ["sourceSha256"] = projection.SourceShaderSha256,
                            ["derivedSha256"] = projection.DerivedShaderSha256
                        })),
                        ["inputs"] = prepared.PreparedGraph == null ? new JArray() : new JArray(prepared.PreparedGraph.InputResolutions.Select(input => new JObject
                        {
                            ["shaderFile"] = input.Report.SerializedFile, ["shaderPathId"] = input.Report.ShaderPathId,
                            ["materialMemberId"] = input.MaterialMemberId, ["materialPathId"] = input.MaterialPathId,
                            ["role"] = input.Role.ToString(), ["outcome"] = input.Outcome.ToString(),
                            ["adaptations"] = input.Adaptations.ToString(), ["privateShaderPathId"] = input.PrivateShaderPathId,
                            ["privateShaderSha256"] = input.PrivateShaderSha256, ["holdReason"] = input.HoldReason
                        }))
                    };
                    diagnostics["nativeShadowSource"] = new JObject
                    {
                        ["status"] = prepared.NativeShadowStatus,
                        ["receipt"] = prepared.NativeShadowPlan == null ? null : JObject.FromObject(prepared.NativeShadowPlan.Artifact.Receipt),
                        ["scope"] = "Source eligibility only; complete native renderer/getter and actual light demand are checked independently."
                    };
                    diagnostics["nativeCurrentDepthPropertyArtifacts"] = prepared.DepthPropertyPlan == null ? new JArray()
                        : new JArray(prepared.DepthPropertyPlan.Consumer.Receipts.Concat(prepared.DepthPropertyPlan.Shared.Receipts).Select(receipt => new JObject
                        {
                            ["serializedFile"] = receipt.SerializedFile, ["shaderPathId"] = receipt.ShaderPathId,
                            ["derivedShaderPathId"] = receipt.DerivedShaderPathId, ["cameraPassIndex"] = receipt.CameraPassIndex,
                            ["sourceShaderSha256"] = receipt.SourceShaderSha256, ["derivedShaderSha256"] = receipt.DerivedShaderSha256,
                            ["hiddenDepthPropertySha256"] = receipt.CameraDepthMaterialPropertySha256,
                            ["scope"] = "One hidden current-camera Texture2DArray declaration; every original object, pass tag/order and complete program table retained."
                        }));
                    diagnostics["nativeVertexBloomPropertyArtifacts"] = prepared.BloomPropertyPlan == null ? new JArray()
                        : new JArray(prepared.BloomPropertyPlan.Consumer.Receipts.Concat(prepared.BloomPropertyPlan.Shared.Receipts).Select(receipt => new JObject
                        {
                            ["serializedFile"] = receipt.SerializedFile, ["shaderPathId"] = receipt.ShaderPathId,
                            ["derivedShaderPathId"] = receipt.DerivedShaderPathId, ["cameraPassIndex"] = receipt.CameraPassIndex,
                            ["sourceShaderSha256"] = receipt.SourceShaderSha256, ["derivedShaderSha256"] = receipt.DerivedShaderSha256,
                            ["hiddenBloomPropertySha256"] = receipt.BloomMaterialPropertySha256,
                            ["scope"] = "Property-only private Vertex bloom Shader; original objects/programs/state retained. No default texture or rendering admission."
                        }));
                    diagnostics["nativeNamedGlobalTexturePropertyArtifacts"] = prepared.NamedGlobalPropertyPlan == null ? new JArray()
                        : new JArray(prepared.NamedGlobalPropertyPlan.Consumer.Receipts.Concat(prepared.NamedGlobalPropertyPlan.Shared.Receipts).Select(receipt => new JObject
                        {
                            ["serializedFile"] = receipt.SerializedFile, ["shaderPathId"] = receipt.ShaderPathId,
                            ["derivedShaderPathId"] = receipt.DerivedShaderPathId, ["cameraPassIndex"] = receipt.CameraPassIndex,
                            ["sourceShaderSha256"] = receipt.SourceShaderSha256, ["derivedShaderSha256"] = receipt.DerivedShaderSha256,
                            ["textureProperties"] = JObject.FromObject(receipt.TexturePropertySha256),
                            ["optionalAudio"] = receipt.IsOptionalAudio,
                            ["scope"] = receipt.IsOptionalAudio
                                ? "Property-only optional AudioLink Shader; originals and raw producer requirements retained. Explicit compatible input policy and owned resource admission remain required."
                                : "Property-only private named-global Shader; original objects/programs/state retained. Exact current texture and full-bank inputs remain required."
                        }));
                    diagnostics["sharedViewport0Artifacts"] = prepared.SharedViewport0Plan == null ? new JArray()
                        : new JArray(prepared.SharedViewport0Plan.Consumer.Receipts.Concat(prepared.SharedViewport0Plan.Shared.Receipts).Select(receipt => new JObject
                        {
                            ["serializedFile"] = receipt.SerializedFile, ["shaderPathId"] = receipt.ShaderPathId,
                            ["derivedShaderPathId"] = receipt.DerivedShaderPathId, ["cameraPassIndex"] = receipt.CameraPassIndex,
                            ["sourceShaderSha256"] = receipt.SourceShaderSha256, ["derivedShaderSha256"] = receipt.DerivedShaderSha256,
                            ["selectedCohort"] = JArray.FromObject(receipt.SelectedCohort),
                            ["scope"] = "Authenticated current paired-camera shared viewport0 derivative; original objects and obligations retained, no general native admission."
                        }));
                    var nativeLoadStart = new JObject
                    {
                        ["utc"] = DateTime.UtcNow.ToString("O"), ["frame"] = Time.frameCount,
                        ["assetAddress"] = prepared.AssetAddress,
                        ["sourceSha256"] = prepared.Source.SourceSha256,
                        ["scriptFreeBundleSha256"] = prepared.ScriptStripping.OutputSha256,
                        ["nativeSourceBundleSha256"] = prepared.NativeSource.BundleSha256,
                        ["meshSchemaOutputSha256"] = prepared.MeshSchemaUpdate?.OutputSha256,
                        ["route"] = selectedArtifact.Route,
                        ["consumerSha256"] = selectedArtifact.ConsumerSha256,
                        ["sharedSha256"] = selectedArtifact.SharedSha256,
                        ["transformations"] = selectedArtifact.Transformations,
                        ["runtimeObligationsPath"] = selectedArtifact.ObligationsPath
                    };
                    diagnostics["nativeLoadStart"] = nativeLoadStart;
                    logger.Debug("Preview native-load-start: " + nativeLoadStart.ToString(Newtonsoft.Json.Formatting.None));
                    if (useLegacyConsumer)
                    {
                        using var nativeMeasurement = ConversionMeasurements.CurrentSession?.StartSpan("native.bundle-load.legacy-graph");
                        pendingLegacyConsumer = selectedArtifact.BeginLegacyLoad(token);
                        var loading = pendingLegacyConsumer.WaitForLoad();
                        try
                        {
                            while (loading.MoveNext())
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while separate consumer loading was pending.");
                                yield return loading.Current;
                            }
                        }
                        finally { (loading as IDisposable)?.Dispose(); nativeMeasurement?.Dispose(); }
                        if (cancelled()) throw new OperationCanceledException("Preview changed before receiving the separate consumer.");
                        var loaded = new PreviewLoadedBundle(pendingLegacyConsumer, prepared.Graph,
                            useTagOnlyConsumerIdentity ? prepared.IdentityPlan.Consumer.Receipts.Concat(prepared.IdentityPlan.Shared.Receipts) : null);
                        diagnostics["conversion"]["loadedConvertedBytes"] = loaded.IsLoaded;
                        diagnostics["legacyGraphConsumerRoute"]["nativeLoad"] = pendingLegacyConsumer.Capture();
                        receive(loaded);
                        pendingLegacyConsumer = null;
                    }
                    else if (useGraph)
                    {
                        logger.Debug("Starting native original dependency preview load: " + prepared.AssetAddress);
                        using var nativeMeasurement = ConversionMeasurements.CurrentSession?.StartSpan("native.bundle-load.content-graph");
                        pendingLease = selectedArtifact.BeginGraphLoad(token);
                        var loading = pendingLease.WaitForLoad();
                        try
                        {
                            while (loading.MoveNext())
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while native dependency loading was pending.");
                                yield return loading.Current;
                            }
                        }
                        finally { (loading as IDisposable)?.Dispose(); nativeMeasurement?.Dispose(); }
                        if (cancelled()) throw new OperationCanceledException("Preview changed before receiving the dependency graph lease.");
                        var vertex = prepared.SelectedPrefabPlan?.VertexOffscreen;
                        string vertexError = prepared.VertexOffscreenError ?? prepared.SelectedPrefabPlan?.VertexOffscreenHold;
                        if (vertex != null)
                        {
                            pendingVertex = new Dictionary<PreparedLegacyGraphicsPasses, OriginalContentLease>();
                            try
                            {
                                foreach (var family in vertex.Draws.Select(draw => draw.Family).Distinct())
                                    pendingVertex.Add(family, dependencies.Owner.BeginControlledPreviewLoad(family, token));
                            }
                            catch (Exception failure) when (failure is NotSupportedException || failure is InvalidOperationException)
                            { vertexError = failure.Message; }
                            while (vertexError == null && pendingVertex.Values.Any(shader => !shader.IsLoaded))
                            {
                                if (cancelled()) throw new OperationCanceledException("Preview changed while offscreen shaders were loading.");
                                vertexError = pendingVertex.Values.FirstOrDefault(shader => shader.LoadError != null)?.LoadError?.Message;
                                if (vertexError == null) yield return null;
                            }
                            if (vertexError != null)
                            {
                                foreach (var shader in pendingVertex.Values) shader.Release();
                                pendingVertex = null;
                            }
                        }
                        if (vertexError != null)
                            diagnostics["vertexOffscreen"] = new JObject { ["status"] = "held", ["reason"] = vertexError };
                        var loaded = new PreviewLoadedBundle(pendingLease, prepared.Graph,
                            prepared.SchedulingPlan == null ? null : prepared.SchedulingPlan.Consumer.Receipts.Concat(prepared.SchedulingPlan.Shared.Receipts),
                            prepared.IdentityPlan == null ? null : prepared.IdentityPlan.Consumer.Receipts.Concat(prepared.IdentityPlan.Shared.Receipts),
                            prepared.VariantSelectionPlan == null ? null : prepared.VariantSelectionPlan.Consumer.Receipts.Concat(prepared.VariantSelectionPlan.Shared.Receipts),
                            prepared.DepthPropertyPlan == null ? null : prepared.DepthPropertyPlan.Consumer.Receipts.Concat(prepared.DepthPropertyPlan.Shared.Receipts),
                            prepared.SchedulingPlan == null ? null : prepared.SchedulingPlan.Consumer.ParticleRoles.Concat(prepared.SchedulingPlan.Shared.ParticleRoles),
                            prepared.BloomPropertyPlan == null ? null : prepared.BloomPropertyPlan.Consumer.Receipts.Concat(prepared.BloomPropertyPlan.Shared.Receipts),
                            prepared.NamedGlobalPropertyPlan == null ? null : prepared.NamedGlobalPropertyPlan.Consumer.Receipts.Concat(prepared.NamedGlobalPropertyPlan.Shared.Receipts),
                            prepared.SharedViewport0Plan == null ? null : prepared.SharedViewport0Plan.Consumer.Receipts.Concat(prepared.SharedViewport0Plan.Shared.Receipts),
                            prepared.NativeShadowPlan, prepared.NativeShadowStatus,
                            prepared.UseCurrentForward ? prepared.CurrentForwardPlan : null,
                            prepared.UseCurrentForward ? prepared.CurrentForwardReport : null,
                            prepared.UseCurrentForward ? dependencies.Owner : null, prepared.PreparedGraph, prepared.PreparedFallback, prepared.PreparedGraphCaptureLoad,
                            prepared.SelectedPrefabPlan?.CameraCompanionPathId is long cameraRoot
                                && prepared.SelectedPrefabPlan.CameraTargetPathId is long cameraTarget
                                ? (prepared.GraphPlan.ConsumerMemberId, cameraRoot, cameraTarget) : ((string, long, long)?)null);
                        diagnostics["conversion"]["loadedConvertedBytes"] = loaded.IsLoaded;
                        diagnostics["dependencyLease"] = new JObject
                        {
                            ["scope"] = "Controlled development preview; production runtime admission remains false",
                            ["namespaces"] = new JArray(pendingLease.NamespaceNames),
                            ["loadOrder"] = new JArray(prepared.GraphPlan.LoadOrder),
                            ["stagingDirectory"] = pendingLease.StagingDirectory,
                            ["consumerMemberId"] = prepared.GraphPlan.ConsumerMemberId,
                            ["prefabPathId"] = prepared.GraphPlan.PrefabPathId,
                            ["sharedDeliveryScope"] = "Required shared targets and recursive PPtr closure; unrelated shared resources omitted",
                            ["originalFullSharedSha256"] = prepared.GraphPlan.OriginalFullSharedSha256,
                            ["projectedSharedSha256"] = prepared.GraphPlan.SharedSha256
                        };
                        if (pendingVertex != null) loaded.SetVertexOffscreen(vertex, pendingVertex);
                        receive(loaded);
                        pendingVertex = null;
                        pendingLease = null;
                    }
                    else
                    {
                        // Other preview controllers can load while managed inspection yields.
                        // Do not issue a native load against ownership acquired in that interval.
                        var currentConflicts = PreviewLoadedBundle.FindStandaloneMemberConflicts(standaloneMembers);
                        if (currentConflicts.Length != 0)
                            throw new NotSupportedException("Standalone serialized-member ownership changed during preparation: "
                                + string.Join(", ", currentConflicts) + ". Reload the preview to request isolated graph coexistence; no native load was attempted.");
                        using var nativeMeasurement = ConversionMeasurements.CurrentSession?.StartSpan("native.bundle-load.memory");
                        var loaded = PreviewLoadedBundle.LoadStandalone(selectedArtifact.ConsumerBytes,
                            useConvertedBytes ? prepared.Conversion : null, standaloneMembers, prepared.IdentityArtifact?.Receipts);
                        nativeMeasurement?.Dispose();
                        if (useConvertedBytes) diagnostics["conversion"]["loadedConvertedBytes"] = loaded != null;
                        try { receive(loaded); }
                        catch { loaded?.Dispose(); throw; }
                    }
                }
                finally
                {
                    if (pendingVertex != null)
                        foreach (var shader in pendingVertex.Values) shader.Release();
                    if (pendingLegacyConsumer != null)
                    {
                        cancellation.Cancel();
                        pendingLegacyConsumer.RequestRelease();
                    }
                    if (pendingLease != null)
                    {
                        cancellation.Cancel();
                        pendingLease.Release();
                    }
                    if (!conversion.IsCompleted) { ConversionMeasurements.Add("cancellation.requested"); cancellation.Cancel(); }
                    if (queueWait != null)
                        conversion.ContinueWith(_ => queueWait.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    if (conversion.IsCompleted && (inspection == null || inspection.IsCompleted))
                    {
                        selectedBytes = null;
                        ReleaseCompletedPreparation(conversion);
                    }
                    else
                    {
                        // Both compression and safety inspection can outlive cancellation.
                        // Their captured arrays and prepared objects stay valid until both finish.
                        var work = inspection == null ? new Task[] { conversion } : new Task[] { conversion, inspection };
                        Task.WhenAll(work).ContinueWith(task =>
                        {
                            selectedBytes = null;
                            ReleaseCompletedPreparation(conversion);
                            _ = task.Exception;
                        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                }
            }
        }

        private static BundleMeshSchemaUpdateResult UpdateOwnedSnapshot(byte[] bytes, string targetUnityVersion,
            long maximumExpandedBytes, CancellationToken token,
            Func<byte[], string, long, CancellationToken, BundleMeshSchemaUpdateResult> reuse = null)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.mesh-schema-update");
            if (reuse != null) return reuse(bytes, targetUnityVersion, maximumExpandedBytes, token);

            var method = typeof(BundleMeshSchemaUpdater).GetMethod("UpdateOwnedSnapshot", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(byte[]), typeof(string), typeof(long), typeof(CancellationToken) }, null);
            if (method == null) throw new MissingMethodException(typeof(BundleMeshSchemaUpdater).FullName, "UpdateOwnedSnapshot");
            try { return (BundleMeshSchemaUpdateResult)method.Invoke(null, new object[] { bytes, targetUnityVersion, maximumExpandedBytes, token }); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }

        private static async Task PrepareStandaloneAsync(PreparedBundle prepared, BundleConversionOptions options,
            CancellationToken token, Logger logger)
        {
            prepared.Conversion = await ConvertOwnedAsync(prepared.NativeSource, options, token).ConfigureAwait(false);
            prepared.RecordMemory("Standalone conversion");
            logger.Debug("Preview standalone conversion finished: " + prepared.Source.BundleSha256 + "; output=" + prepared.Conversion.HasOutput);
        }

        // NativeSource is a private owned buffer and remains immutable through the gated
        // preparation task, including cancellation cleanup and fallback selection.
        private static Task<BundleConversionResult> ConvertOwnedAsync(PreviewBundleSource source, BundleConversionOptions options, CancellationToken token)
        {
            var method = typeof(BundleConverter).GetMethod("ConvertOwnedAsync", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(byte[]), typeof(BundleConversionOptions), typeof(CancellationToken) }, null);
            if (method == null) throw new MissingMethodException(typeof(BundleConverter).FullName, "ConvertOwnedAsync");
            try { return (Task<BundleConversionResult>)method.Invoke(null, new object[] { source.BundleBytes, options, token }); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }

        private static void ReleaseCompletedPreparation(Task<PreparedBundle> task)
        {
            if (task.Status == TaskStatus.RanToCompletion) task.Result.ReleaseBuffers();
            _ = task.Exception;
        }

        private static void PrepareGraph(PreparedBundle prepared, PreviewDependencyLoadContext dependencies, CancellationToken token, Logger logger)
        {
            try
            {
                prepared.Graph = dependencies.ConvertGraph(prepared.NativeSource, token);
                prepared.RecordMemory("Dependency graph conversion");
                logger.Debug("Preview original dependency conversion finished: " + prepared.Source.BundleSha256 + "; artifacts=" + prepared.Graph?.HasArtifacts);
                prepared.GraphAttempted = prepared.Graph != null;
                if (prepared.Graph?.HasArtifacts == true)
                {
                    var selected = PreviewShaderIdentity.SelectGraphPrefab(prepared.Graph, prepared.AssetAddress);
                    using (ConversionMeasurements.BeginSpan("preparation.shared-dependency-projection"))
                        prepared.GraphPlan = OriginalSharedDependencyPreviewPlan.Create(prepared.Graph, selected.MemberId, prepared.AssetAddress,
                            sharedMountPrefix: dependencies.SharedMountPrefix, consumerMountPrefix: dependencies.ConsumerMountPrefix);
                    prepared.RecordMemory("Shared dependency projection");
                    ShaderConversionReport[] reports;
                    using (ConversionMeasurements.BeginSpan("preparation.participating-material-reports"))
                        reports = PreviewShaderIdentity.SelectParticipatingGraphMaterialReports(prepared.Graph, prepared.AssetAddress,
                            deferDormantSourceNullShaders: true).ToArray();
                    if (reports.Length != 0 && (dependencies.PrepareMaterialFallback != null || reports.All(IsPreparedCameraSource)))
                    {
                        try
                        {
                            OriginalSelectedPrefabPreviewPlan selectedPlan;
                            using (ConversionMeasurements.BeginSpan("preparation.selected-prefab-projection"))
                            {
                                byte[] vertexCarrier = null;
                                if (prepared.WholeAsset && dependencies.VertexGraphicsCarrier != null)
                                {
                                    try { vertexCarrier = dependencies.VertexGraphicsCarrier(); }
                                    catch (Exception error) when (error is IOException || error is InvalidDataException)
                                    { prepared.VertexOffscreenError = error.Message; }
                                }
                                if (vertexCarrier != null)
                                    selectedPlan = OriginalSelectedPrefabPreviewPlan.CreateCaptureQualifiedWithVertexOffscreen(
                                        prepared.GraphPlan, prepared.Graph, reports, prepared.CameraPrefabAddress,
                                        vertexCarrier, dependencies.VertexGraphicsCarrierPass, token);
                                else if (prepared.CameraPrefabAddress != null)
                                    selectedPlan = OriginalSelectedPrefabPreviewPlan.CreateCaptureQualifiedWithCamera(
                                        prepared.GraphPlan, prepared.Graph, reports, prepared.CameraPrefabAddress);
                                else
                                    selectedPlan = dependencies.PrepareMaterialFallback != null
                                        ? OriginalSelectedPrefabPreviewPlan.CreateCaptureQualified(prepared.GraphPlan, prepared.Graph, reports)
                                        : OriginalSelectedPrefabPreviewPlan.Create(prepared.GraphPlan, prepared.Graph, reports);
                            }
                            PreparedCurrentUrpForwardBundle candidate;
                            using (ConversionMeasurements.BeginSpan("preparation.prepared-graph-roles"))
                                candidate = PreparedCurrentUrpForwardBundle.PrepareGraph(prepared.Graph, prepared.GraphPlan,
                                    PreparedShaderInputPolicy.UrpCompatible, selectedPlan, token);
                            bool complete = reports.All(report => candidate.NativeAuthoredCameraMaterials.Any(owner => ReferenceEquals(owner.Report, report)
                                    && (owner.CameraArtifact?.Lineage == NativeCameraSourceLineage.OriginalSpiStatic
                                        || owner.CameraArtifact?.Lineage == NativeCameraSourceLineage.Original2021Player))
                                && candidate.InputResolutions.Any(input => ReferenceEquals(input.Report, report) && input.Role == PreparedInputRole.MonoCamera
                                    && input.Outcome != PreparedInputOutcome.Held));
                            PreparedUrpMaterialFallbackBundle fallback;
                            using (ConversionMeasurements.BeginSpan("preparation.prepared-material-fallback"))
                                fallback = dependencies.PrepareMaterialFallback?.Invoke(candidate, token);
                            if (complete || fallback?.CompanionByteLength > 0)
                            {
                                OriginalPreparedGraphCaptureLoadPlan captureLoad;
                                using (ConversionMeasurements.BeginSpan("preparation.prepared-capture-load"))
                                    captureLoad = candidate.GraphContentPlan.NativeOriginalReports.Any(PreviewCameraCaptureArtifact.DeclaresCapture)
                                        ? OriginalPreparedGraphCaptureLoadPlan.Create(candidate.GraphContentPlan, token) : null;
                                prepared.PreparedGraph = candidate; prepared.SelectedPrefabPlan = selectedPlan;
                                prepared.PreparedGraphCaptureLoad = captureLoad;
                                prepared.PreparedFallback = fallback;
                            }
                        }
                        catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                        { prepared.PreparedGraphError = error.Message; }
                    }

                    if (prepared.CameraPrefabAddress == null && prepared.PreparedGraph == null && dependencies.AllowCurrentUrpForwardPreview)
                    {
                        try
                        {
                            var report = PreviewShaderIdentity.SelectCurrentUrpForwardOwnerReport(prepared.Graph, prepared.AssetAddress);
                            prepared.CurrentForwardReport = report;
                            prepared.CurrentForwardPlan = OriginalCurrentUrpForwardPreviewPlan.Create(prepared.GraphPlan, prepared.Graph, report);
                        }
                        catch (Exception failure) when (failure is IOException && !(failure is InvalidDataException)
                            || failure is NotSupportedException || failure is ArgumentException && !(failure is ArgumentNullException))
                        { prepared.CurrentForwardPreparationError = failure.Message; }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException || exception is NotSupportedException
                || exception is ArgumentException && !(exception is ArgumentNullException))
            {
                prepared.GraphAttempted = true;
                prepared.GraphPreparationError = exception.Message;
            }
            if (!prepared.GraphAttempted) return;
            try
            {
                using var measurement = ConversionMeasurements.BeginSpan("diagnostics.graph-shaders-serialization");
                prepared.GraphShaderDiagnosticsJson = PreviewDiagnosticJson.SerializeStandardSnapshot(prepared.Graph?.Shaders
                    .Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()
                    ?? Array.Empty<ShaderConversionReport>());
            }
            catch (Exception exception)
            {
                // Runtime preparation still runs first. Re-throw only at the original
                // main-thread snapshot point, rather than turning this into a graph rejection.
                prepared.GraphShaderDiagnosticsFailure = ExceptionDispatchInfo.Capture(exception);
            }
        }

        private static bool IsPreparedCameraSource(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)
                || Original2021PlayerCameraArtifact.IsCandidate(report);

        private static bool RequiresShaderGraph(PreparedBundle prepared)
        {
            var result = prepared.Conversion;
            // Graph-bound rules also handle independent owners. Let those rules prove
            // unsupported shaders instead of recognizing individual rejection messages.
            if (result.Diagnostics.Any(diagnostic => diagnostic.Code == "UnsupportedShader")
                || result.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalShaderDependencyClosure"
                    || requirement.Kind == "UnadmittedOriginalShaderGraph")) return true;
            if (!result.HasOutput) return false;
            if (result.Shaders.Any(Original2021PlayerCameraArtifact.IsCandidate)
                && PreviewShaderIdentity.SelectMaterialReports(result, prepared.AssetAddress, true)
                    .Any(Original2021PlayerCameraArtifact.IsCandidate)) return true;
            // The compatible optional input needs an added private Shader and exact
            // Material/Shader getters; use the existing graph-owned load lifetime.
            if (result.Shaders.Any(report => report.RuntimeRequirements.Any(requirement => requirement.BindingName == "_AudioTexture"
                && requirement.NativeTexture?.TextureDimension == 2))) return true;
            if (PreviewShaderIdentity.RequiresCaptureMaterialOwnerGraph(result, prepared.AssetAddress)) return true;
            if (PreviewShaderIdentity.RequiresNativeTextureTexelSizeDefaultOwnerGraph(result, prepared.AssetAddress)) return true;
            // A complete local shader conversion can still select an external engine Material/Shader.
            // Request the existing explicitly bound graph instead of rejecting during trail discovery.
            if (!PreviewShaderIdentity.TrySelectLocalNativeTrailReports(result, prepared.AssetAddress, out var trails, deferDormantSourceNullShaders: true))
                return true;
            prepared.NativeTrailReports = trails;
            if (PreviewNativeSchedulingArtifact.HasSchedulingCandidates(result.BundleBytes, trails)) return true;
            if (!trails.Any(PreviewCameraCaptureArtifact.DeclaresCapture)) return false;
            // Capture removal can expose a sole untagged continuation that needs an
            // added scheduling Shader. Select its typed owner before native loading.
            var capture = PreviewCameraCaptureArtifact.Create(result.BundleBytes, result.Shaders, exposeNativeMaterialInputs: true);
            return PreviewNativeSchedulingArtifact.HasSchedulingCandidates(capture.CopyBytes(), trails);
        }

        private static SelectedArtifact SelectArtifact(PreparedBundle prepared, byte[] consumerBytes, bool converted,
            bool graph, bool legacyConsumer, bool tagOnlyConsumerIdentity, PreviewDependencyLoadContext dependencies)
        {
            var chain = new JArray();
            void Add(string stage, string source, string output, string sharedSource = null, string sharedOutput = null,
                string receipts = null) => chain.Add(new JObject
                {
                    ["stage"] = stage, ["consumerSourceSha256"] = source, ["consumerOutputSha256"] = output,
                    ["sharedSourceSha256"] = sharedSource, ["sharedOutputSha256"] = sharedOutput, ["receiptsPath"] = receipts
                });
            Add("ScriptStripping", prepared.Source.BundleSha256, prepared.ScriptStripping.OutputSha256,
                receipts: "previewScriptStripping");
            if (prepared.MeshSchemaUpdate != null)
                Add("MeshSchemaUpdate", prepared.MeshSchemaUpdate.SourceSha256, prepared.MeshSchemaUpdate.OutputSha256,
                    receipts: "meshSchemaUpdate");
            if (converted)
            {
                if (graph)
                {
                    Add("GraphConversion", prepared.Graph.ConsumerSourceSha256, prepared.Graph.ConsumerArtifactSha256,
                        sharedOutput: prepared.Graph.SharedArtifactSha256, receipts: "dependencyGraphConversion");
                    Add("SharedProjection", prepared.Graph.ConsumerArtifactSha256, prepared.GraphPlan.ConsumerSha256,
                        prepared.GraphPlan.OriginalFullSharedSha256, prepared.GraphPlan.SharedSha256,
                        "dependencyGraphConversion.sharedDependencyProjection");
                }
                else Add("StandaloneConversion", prepared.Conversion.SourceSha256, prepared.Conversion.OutputSha256,
                    receipts: "conversion");
            }
            if (prepared.CapturePlan != null)
                Add("CameraCapture", prepared.CapturePlan.Consumer.OriginalSha256, prepared.CapturePlan.Consumer.Sha256,
                    prepared.CapturePlan.Shared.OriginalSha256, prepared.CapturePlan.Shared.Sha256, "cameraCaptureDerivative");
            else if (prepared.CaptureArtifact != null)
                Add("CameraCapture", prepared.CaptureArtifact.OriginalSha256, prepared.CaptureArtifact.Sha256, receipts: "cameraCaptureDerivative");
            if (prepared.SchedulingPlan != null)
                Add("NativeScheduling", prepared.SchedulingPlan.Consumer.OriginalSha256, prepared.SchedulingPlan.Consumer.Sha256,
                    prepared.SchedulingPlan.Shared.OriginalSha256, prepared.SchedulingPlan.Shared.Sha256, "nativeSchedulingDerivative");
            if (prepared.IdentityPlan != null)
                Add("SubshaderIdentity", prepared.IdentityPlan.Consumer.OriginalSha256, prepared.IdentityPlan.Consumer.Sha256,
                    prepared.IdentityPlan.Shared.OriginalSha256, prepared.IdentityPlan.Shared.Sha256, "subshaderIdentityDerivative");
            else if (prepared.IdentityArtifact != null)
                Add("SubshaderIdentity", prepared.IdentityArtifact.OriginalSha256, prepared.IdentityArtifact.Sha256, receipts: "subshaderIdentityDerivative");
            if (prepared.VariantSelectionPlan != null)
                Add("NativeEquivalentVariant", prepared.VariantSelectionPlan.Consumer.OriginalSha256, prepared.VariantSelectionPlan.Consumer.Sha256,
                    prepared.VariantSelectionPlan.Shared.OriginalSha256, prepared.VariantSelectionPlan.Shared.Sha256, "nativeEquivalentVariantDerivative");
            if (prepared.DepthPropertyPlan != null)
                Add("NativeCurrentDepthProperty", prepared.DepthPropertyPlan.Consumer.OriginalSha256, prepared.DepthPropertyPlan.Consumer.Sha256,
                    prepared.DepthPropertyPlan.Shared.OriginalSha256, prepared.DepthPropertyPlan.Shared.Sha256, "nativeCurrentDepthPropertyArtifacts");
            if (prepared.BloomPropertyPlan != null)
                Add("NativeVertexBloomProperty", prepared.BloomPropertyPlan.Consumer.OriginalSha256, prepared.BloomPropertyPlan.Consumer.Sha256,
                    prepared.BloomPropertyPlan.Shared.OriginalSha256, prepared.BloomPropertyPlan.Shared.Sha256, "nativeVertexBloomPropertyArtifacts");
            if (prepared.NamedGlobalPropertyPlan != null)
                Add("NativeNamedGlobalTextureProperty", prepared.NamedGlobalPropertyPlan.Consumer.OriginalSha256, prepared.NamedGlobalPropertyPlan.Consumer.Sha256,
                    prepared.NamedGlobalPropertyPlan.Shared.OriginalSha256, prepared.NamedGlobalPropertyPlan.Shared.Sha256, "nativeNamedGlobalTexturePropertyArtifacts");

            if (prepared.SharedViewport0Plan != null)
                Add("SharedViewport0", prepared.SharedViewport0Plan.Consumer.OriginalSha256, prepared.SharedViewport0Plan.Consumer.Sha256,
                    prepared.SharedViewport0Plan.Shared.OriginalSha256, prepared.SharedViewport0Plan.Shared.Sha256, "sharedViewport0Artifacts");
            if (prepared.SelectedPrefabPlan != null)
                Add("SelectedPrefabProjection", prepared.SelectedPrefabPlan.OriginalConsumerSha256, prepared.SelectedPrefabPlan.ConsumerSha256,
                    prepared.SelectedPrefabPlan.OriginalSharedSha256, prepared.SelectedPrefabPlan.SharedSha256, "selectedPrefabProjection");
            if (prepared.PreparedGraph != null)
                Add("PreparedGraphCameraRoles", prepared.SelectedPrefabPlan.ConsumerSha256, prepared.PreparedGraph.GraphContentPlan.ConsumerSha256,
                    prepared.SelectedPrefabPlan.SharedSha256, prepared.PreparedGraph.GraphContentPlan.SharedSha256, "preparedGraphCameraRoles");

            if (prepared.PreparedGraphCaptureLoad != null)
            {
                var plan = prepared.PreparedGraphCaptureLoad;
                Add("PreparedGraphCaptureLoad", plan.Source.ConsumerSha256, plan.ConsumerSha256,
                    plan.Source.SharedSha256, plan.SharedSha256, "preparedGraphCaptureLoad");
            }
            if (prepared.NativeShadowPlan != null)
            {
                var plan = prepared.NativeShadowPlan;
                Add("SelectedPrefabProjection", plan.Source.OriginalConsumerSha256, plan.Source.ConsumerSha256,
                    plan.Source.OriginalSharedSha256, plan.Source.SharedSha256, "nativeShadowSource");
                Add("NativeRetainedMonoShadow", plan.Source.ConsumerSha256, plan.ConsumerSha256,
                    plan.Source.SharedSha256, plan.SharedSha256, "nativeShadowSource");
            }
            string route = prepared.UseCurrentForward ? "current-urp-forward" : legacyConsumer ? "legacy-consumer" : graph ? "dependency-graph"
                : converted ? "converted-standalone" : "script-free-source";
            string obligations = !converted ? null : graph ? "dependencyGraphConversion.runtimeRequirements" : "conversion.runtimeRequirements";
            SelectedArtifact Choose(string consumerHash, string sharedHash, Func<byte[]> sharedCopy,
                Func<CancellationToken, OriginalContentLease> load, Func<CancellationToken, PreviewLegacyGraphLease> legacy = null)
                => new SelectedArtifact(route, consumerBytes, consumerHash, sharedHash, sharedCopy, load, legacy, chain, obligations);
            if (legacyConsumer)
            {
                if (tagOnlyConsumerIdentity)
                {
                    var plan = prepared.IdentityPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes, null,
                        token => (dependencies.BeginTagOnlyConsumerLoad
                            ?? throw new NotSupportedException("No explicit consumer identity owner is configured."))(plan, token));
                }
                var original = prepared.GraphPlan;
                return Choose(original.ConsumerSha256, original.SharedSha256, original.CopySharedArtifactBytes, null,
                    token => dependencies.BeginLegacyConsumerLoad(original, token));
            }
            if (graph)
            {
                if (prepared.PreparedGraph != null)
                {
                    if (prepared.PreparedGraphCaptureLoad != null)
                    {
                        var captureLoad = prepared.PreparedGraphCaptureLoad;
                        return Choose(captureLoad.ConsumerSha256, captureLoad.SharedSha256, captureLoad.CopySharedArtifactBytes,
                            token => dependencies.Owner.BeginControlledPreviewLoad(captureLoad, token));
                    }
                    var plan = prepared.PreparedGraph.GraphContentPlan;
                    return Choose(plan.ConsumerSha256, plan.SharedSha256, plan.CopySharedArtifactBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.NativeShadowPlan != null)
                {
                    var plan = prepared.NativeShadowPlan;
                    return Choose(plan.ConsumerSha256, plan.SharedSha256, plan.CopySharedArtifactBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.SelectedPrefabPlan != null)
                {
                    var plan = prepared.SelectedPrefabPlan;
                    return Choose(plan.ConsumerSha256, plan.SharedSha256, plan.CopySharedArtifactBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.SharedViewport0Plan != null)
                {
                    var plan = prepared.SharedViewport0Plan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.NamedGlobalPropertyPlan != null)
                {
                    var plan = prepared.NamedGlobalPropertyPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.BloomPropertyPlan != null)
                {
                    var plan = prepared.BloomPropertyPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.DepthPropertyPlan != null)
                {
                    var plan = prepared.DepthPropertyPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.VariantSelectionPlan != null)
                {
                    var plan = prepared.VariantSelectionPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.IdentityPlan != null)
                {
                    var plan = prepared.IdentityPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.SchedulingPlan != null)
                {
                    var plan = prepared.SchedulingPlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                if (prepared.CapturePlan != null)
                {
                    var plan = prepared.CapturePlan;
                    return Choose(plan.Consumer.Sha256, plan.Shared.Sha256, plan.Shared.CopyBytes,
                        token => dependencies.Owner.BeginControlledPreviewLoad(plan, token));
                }
                var original = prepared.GraphPlan;
                return Choose(original.ConsumerSha256, original.SharedSha256, original.CopySharedArtifactBytes,
                    token => dependencies.Owner.BeginControlledPreviewLoad(original, token));
            }
            return Choose(!converted ? prepared.NativeSource.BundleSha256
                : prepared.IdentityArtifact?.Sha256 ?? prepared.CaptureArtifact?.Sha256 ?? prepared.Conversion.OutputSha256,
                null, null, null);
        }

        private static JObject GraphDiagnostics(OriginalUnadmittedShaderGraphResult graph, string rejection,
            string shadersJson, ExceptionDispatchInfo shadersFailure)
        {
            var converted = graph?.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()
                ?? Array.Empty<ShaderConversionReport>();
            var retained = graph?.Shaders.Count(shader => shader.Disposition != OriginalGraphShaderDisposition.Required) ?? 0;
            return new JObject
            {
                ["mode"] = "Controlled original dependency graph preview",
                ["success"] = graph?.HasArtifacts == true && retained == 0,
                ["hasOutput"] = graph?.HasArtifacts == true, ["isPartial"] = graph?.HasArtifacts == true && retained != 0,
                ["selectedClosureComplete"] = graph?.SelectedClosureComplete == true,
                ["runtimeAdmissionAllowed"] = false, ["target"] = graph?.Target,
                ["sourceSha256"] = graph?.ConsumerSourceSha256, ["outputSha256"] = graph?.ConsumerArtifactSha256,
                ["sharedOutputSha256"] = graph?.SharedArtifactSha256,
                ["preservedUnconvertedShaders"] = retained,
                ["shaders"] = PreviewDiagnosticJson.AttachSerializedSnapshot(converted, shadersJson, shadersFailure),
                ["shaderDisposition"] = graph == null ? (JToken)new JArray() : PreviewDiagnosticJson.Snapshot(graph.Shaders.Select(shader => new
                    { shader.MemberId, shader.MemberName, shader.PathId, shader.Disposition })),
                ["diagnostics"] = graph == null ? new JArray() : JArray.FromObject(graph.Diagnostics),
                ["runtimeBufferPlans"] = PreviewDiagnosticJson.Snapshot(converted.SelectMany(shader => shader.RuntimeBufferPlans)
                    .GroupBy(plan => plan.BindingName).Select(group => group.First())),
                ["runtimeBufferPlanOccurrences"] = graph == null ? (JToken)new JArray() : PreviewDiagnosticJson.Snapshot(graph.RuntimeBufferPlanOccurrences),
                ["runtimeBufferPlanGroups"] = graph == null ? (JToken)new JArray() : PreviewDiagnosticJson.Snapshot(graph.RuntimeBufferPlanGroups),
                ["runtimeBufferPlanConflicts"] = graph == null ? (JToken)new JArray() : PreviewDiagnosticJson.Snapshot(graph.RuntimeBufferPlanConflicts),
                ["runtimeRequirements"] = PreviewDiagnosticJson.Snapshot(converted.SelectMany(shader => shader.RuntimeRequirements)),
                ["runtimePreflightReady"] = graph?.HasArtifacts == true && rejection == null,
                ["runtimePreflightScope"] = "Converted selected shader closure in controlled preview; retained shaders and original scripts/fonts remain unqualified",
                ["runtimeRejection"] = rejection,
                ["libraryModuleVersionId"] = typeof(BundleConverter).Module.ModuleVersionId.ToString(),
                ["coreModuleVersionId"] = typeof(ShaderConversion.Core.D3D11StereoConverter).Module.ModuleVersionId.ToString(),
                ["loadedConvertedBytes"] = false
            };
        }

        private static PreparedBundle ReadSnapshot(PreviewRequest request, int maximumBytes, CancellationToken token)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.source-read-and-selection");

            var source = PreviewBundleSource.Read(request.BundlePath, maximumBytes, token, true,
                request.ExpectedSourceSha256, request.ExpectedBundleSha256, request.ExpectedArchiveEntry);
            if (source == null) throw new InvalidDataException("Preview input must be a UnityFS bundle or a .whacker PC package.");
            var address = request.AssetAddress;
            int[] wallRendererPath = null;
            if (source.IsWhacker || request.Kind != PreviewKind.Asset || PreviewKinds.IsShortAddress(address))
            {
                if (source.IsWhacker && (!request.SaberPair || request.WholePrefab || request.Scale != 1f || request.NoteColor != null))
                    throw new InvalidDataException("Whacker preview requires separate LeftSaber/RightSaber roots at unit scale, without note coloring.");
                var inspected = FolderDiscovery.ReadPrefab(source, request.BundlePath, token, address, request.Kind, request.WallRendererPath).Preview;
                if (request.SaberPair && !inspected.SaberPair)
                    throw new InvalidDataException("Selected saber prefab must have exactly one direct LeftSaber and RightSaber child.");
                address = inspected.AssetAddress;
                wallRendererPath = inspected.WallRendererPath;
            }
            return new PreparedBundle { Source = source, AssetAddress = address, WallRendererPath = wallRendererPath,
                CameraPrefabAddress = request.CameraPrefabAddress,
                WholeAsset = request.Kind == PreviewKind.Asset && request.WholePrefab && !request.SaberPair };
        }
    }
}
