using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using System.Linq;
using Unity.IO.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using Logger = IPA.Logging.Logger;

namespace AssetBundlePreview
{
    // Explicit development route for the pinned large consumers. Its native fallback dependency
    // execution is unqualified. The independent session owns every asynchronous request.
    internal sealed class PreviewLegacyGraphLease
    {
        internal const string SourceSha256 = "458a83d4e4ea38926fd4c84b63d318e363f948b12db82608c62b8506b68dae90";
        internal const string ConsumerSha256 = "6398aad46feff4d058e2adf180edba9ae93b362f761fe5cc7842d7d7ad7d2156";
        private const string HimeHinaSourceSha256 = "4dafce2d03359c8024f2ad2867410f7675f6f38cd6b8fd96c682f1dee22497ec";
        private const string HimeHinaConsumerSha256 = "c2f5dd35f601b4eef6966476af7ad1b0fbf66aedac4f33adabd80b8ac77a22c6";
        private const string ClassroomSourceSha256 = "50cc22559403ace6ddda52d3facaf7bb2df512df2132591c22a6d0113f831f5f";
        private const string ClassroomConsumerSha256 = "9335745f87fabd6c3090545bad65e06e5b1ae712bcba3f57cad01585b883a912";

        internal static string GetExpectedConsumerSha256(string sourceSha256)
            => string.Equals(sourceSha256, SourceSha256, StringComparison.OrdinalIgnoreCase) ? ConsumerSha256
                : string.Equals(sourceSha256, HimeHinaSourceSha256, StringComparison.OrdinalIgnoreCase) ? HimeHinaConsumerSha256
                    : string.Equals(sourceSha256, ClassroomSourceSha256, StringComparison.OrdinalIgnoreCase) ? ClassroomConsumerSha256 : null;

        private static readonly HashSet<string> retainedConsumers = new HashSet<string>(StringComparer.Ordinal);
        private readonly OriginalContentLease shared;
        private readonly OriginalSharedDependencyPreviewPlan plan;
        private readonly OriginalSubshaderIdentityPreviewPlan identityPlan;
        private readonly PreviewNativeConsumerReservation nativeReservation;
        private PreviewNativeConsumerArchive.Result identityRouting;
        internal PreviewConsumerSubshaderOwnership IdentityOwnership { get; private set; }
        internal bool OwnsConsumerReceipt(PreviewSubshaderIdentityReceipt receipt) => identityPlan?.Consumer.Receipts.Contains(receipt) == true;
        private string ConsumerHash => identityPlan?.Consumer.Sha256 ?? plan.ConsumerSha256;
        private string SharedHash => identityPlan?.Shared.Sha256 ?? plan.SharedSha256;
        private string ContainerAddress => identityPlan?.ContainerAddress ?? plan.ContainerAddress;
        private bool NativeOwnerRetained => !releaseRequested && !cancellation.IsCancellationRequested && LoadError == null && prefab != null && allAssets?.isDone == true && shared.IsLoaded;
        private readonly CancellationToken cancellation;
        private readonly Logger logger;
        private AssetBundleCreateRequest create;
        private AssetBundleRequest prefabRequest, allAssets;
        private AssetBundleUnloadOperation unload;
        private AssetBundle bundle;
        private GameObject prefab;
        private JobHandle close;
        private string consumerPath;
        private string nativeConsumerSha256;
        private int nativeStreamPathCount;
        private bool nativeConsumerStaged;
        private bool createIssued, createCompleted, prefabIssued, allAssetsIssued;
        private bool unloadIssued, unloaded, closeIssued, closeReturned, closed, releaseRequested, sharedReleaseRequested, released;
        private string phase = "WaitingForSharedDependencies";
        internal Exception LoadError { get; private set; }
        internal Exception CleanupError { get; private set; }
        internal bool IsLoaded => NativeOwnerRetained && (identityPlan == null || IdentityOwnership != null);
        internal bool IsReleased => released;

        internal PreviewLegacyGraphLease(OriginalContentLease shared, OriginalSharedDependencyPreviewPlan plan,
            CancellationToken cancellation, Logger logger)
        {
            this.shared = shared; this.plan = plan; this.cancellation = cancellation; this.logger = logger;
            if (!shared.ControlledPreviewAllowed || shared.IncludesConsumerContentFiles)
                throw new InvalidOperationException("The separate legacy consumer requires an explicit controlled shared-only lease.");
            if (plan.ConsumerSha256 != ConsumerSha256 && plan.ConsumerSha256 != HimeHinaConsumerSha256 && plan.ConsumerSha256 != ClassroomConsumerSha256)
                throw new InvalidOperationException("The pinned legacy consumer changed or its previous native ownership has not drained.");
            nativeReservation = PreviewNativeConsumerReservation.Acquire(plan.ConsumerMemberNames);
            if (!retainedConsumers.Add(plan.ConsumerSha256))
            { nativeReservation.Dispose(); throw new InvalidOperationException("The pinned legacy consumer changed or its previous native ownership has not drained."); }
        }

        internal PreviewLegacyGraphLease(OriginalContentLease shared, OriginalSubshaderIdentityPreviewPlan plan,
            CancellationToken cancellation, Logger logger)
        {
            this.shared = shared; identityPlan = plan; this.cancellation = cancellation; this.logger = logger;
            if (plan == null || !plan.IsTagOnly || plan.Consumer.Receipts.Count == 0
                || !shared.ControlledPreviewAllowed || shared.IncludesConsumerContentFiles)
                throw new NotSupportedException("The explicit consumer route requires a tag-only identity plan and a retained shared-only lease.");
            nativeReservation = PreviewNativeConsumerReservation.Acquire(plan.ConsumerMemberNames);
        }

        internal IEnumerator WaitForLoad()
        {
            bool successful = false;
            try
            {
                while (!IsLoaded)
                {
                    if (LoadError != null) throw new InvalidOperationException("Separate consumer preview loading failed.", LoadError);
                    if (releaseRequested) throw new OperationCanceledException("Separate consumer preview release was requested.");
                    yield return null;
                }
                successful = true;
            }
            finally { if (!successful) RequestRelease(); }
        }

        internal void Pump()
        {
            if (released || CleanupError != null) return;
            if (cancellation.IsCancellationRequested) RequestRelease();
            try
            {
                if (releaseRequested) PumpRelease();
                else PumpLoad();
            }
            catch (Exception error)
            {
                if (releaseRequested) CleanupError = error;
                else { LoadError = error; RequestRelease(); }
                logger.Error("Separate legacy consumer " + phase + ": " + error + ". Pending ownership is retained until complete release.");
            }
        }

        private void PumpLoad()
        {
            if (shared.LoadError != null) throw new InvalidOperationException("Projected shared dependency loading failed.", shared.LoadError);
            if (!shared.IsLoaded) return;
            if (!createIssued)
            {
                phase = "NativeConsumerArchiveRouting";
                var native = identityPlan == null ? PreviewLegacyConsumerArchive.Create(plan.CopyConsumerArtifactBytes(), plan.ConsumerSha256, cancellation) : null;
                if (identityPlan != null) identityRouting = PreviewNativeConsumerArchive.Create(identityPlan, cancellation);
                consumerPath = Path.Combine(shared.StagingDirectory, "native-consumer.bundle");
                nativeConsumerSha256 = identityRouting?.Sha256 ?? native.Sha256;
                nativeStreamPathCount = identityRouting?.StreamPathCount ?? native.StreamPathCount;
                using (var output = new FileStream(consumerPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    nativeConsumerStaged = true;
                    if (identityRouting != null) identityRouting.WriteTo(output);
                    else output.Write(native.Bytes, 0, native.Bytes.Length);
                }
                using (var input = File.OpenRead(consumerPath))
                    if (PreviewLegacyConsumerArchive.Hash(input) != nativeConsumerSha256)
                        throw new InvalidDataException("Native consumer routing bytes changed while staging.");
                cancellation.ThrowIfCancellationRequested();
                phase = "ConsumerBundleLoadPending"; createIssued = true;
                create = AssetBundle.LoadFromFileAsync(consumerPath);
                if (create == null) throw new InvalidOperationException("Consumer loading returned no native request.");
                logger.Info("Separate legacy consumer started: " + ConsumerHash + "; native archive " + nativeConsumerSha256 + "; exact resource routing derivative, consumer ContentFiles omitted, fallback dependency bindings unqualified.");
                return;
            }
            if (!create.isDone) return;
            if (!createCompleted)
            {
                bundle = create.assetBundle; createCompleted = true;
                if (bundle == null) throw new InvalidOperationException("Consumer loading completed without an AssetBundle.");
            }
            if (!prefabIssued)
            {
                phase = "ConsumerPrefabLoadPending"; prefabIssued = true;
                prefabRequest = bundle.LoadAssetAsync<GameObject>(ContainerAddress);
                if (prefabRequest == null) throw new InvalidOperationException("Consumer prefab loading returned no native request.");
                return;
            }
            if (!prefabRequest.isDone) return;
            if (prefab == null)
            {
                prefab = prefabRequest.asset as GameObject;
                if (prefab == null) throw new InvalidOperationException("The exact selected consumer prefab is unavailable.");
            }
            if (!allAssetsIssued)
            {
                phase = "ConsumerAssetsLoadPending"; allAssetsIssued = true;
                allAssets = bundle.LoadAllAssetsAsync();
                if (allAssets == null) throw new InvalidOperationException("Complete consumer asset loading returned no native request.");
                return;
            }
            if (allAssets.isDone)
            {
                if (identityPlan != null && IdentityOwnership == null)
                {
                    phase = "ConsumerIdentityOwnershipProof";
                    IdentityOwnership = PreviewConsumerSubshaderOwnership.Create(identityPlan, shared, identityRouting,
                        create, prefabRequest, allAssets, () => NativeOwnerRetained);
                    identityRouting = null;
                }
                phase = "Loaded";
            }
        }

        internal GameObject GetPrefab(string address)
        {
            RequireLoaded();
            if (address != ContainerAddress) throw new ArgumentException("This lease owns only the exact selected consumer prefab address.", nameof(address));
            return prefab;
        }
        internal string[] GetAllAssetNames() { RequireLoaded(); return bundle.GetAllAssetNames(); }
        internal UnityEngine.Object GetSharedObject(string memberId, long pathId)
        { RequireLoaded(); return shared.GetObject(memberId, pathId); }
        private void RequireLoaded() { if (!IsLoaded) throw new InvalidOperationException("The separate consumer is unavailable before loading or after release."); }

        internal void RequestRelease() => releaseRequested = true;

        private void PumpRelease()
        {
            phase = "ReleasingConsumer";
            if (createIssued && create == null || prefabIssued && prefabRequest == null || allAssetsIssued && allAssets == null)
                throw new InvalidOperationException("An issued consumer request has no returned handle; native ownership is unknown.");
            if (create != null && !createCompleted)
            {
                if (!create.isDone) return;
                bundle = create.assetBundle; createCompleted = true;
            }
            if (prefabRequest != null && !prefabRequest.isDone || allAssets != null && !allAssets.isDone) return;
            if (!unloaded && (bundle != null || unloadIssued))
            {
                if (!unloadIssued)
                {
                    unloadIssued = true; unload = bundle.UnloadAsync(true);
                    if (unload == null) throw new InvalidOperationException("Consumer unloading returned no native completion handle.");
                    return;
                }
                if (unload == null) throw new InvalidOperationException("Consumer unload ownership is unknown.");
                if (!unload.isDone) return;
                unloaded = true; bundle = null; prefab = null;
            }
            if (createIssued && !closed)
            {
                if (!closeIssued)
                {
                    closeIssued = true; close = AsyncReadManager.CloseCachedFileAsync(consumerPath); closeReturned = true;
                    return;
                }
                if (!closeReturned) throw new InvalidOperationException("Consumer cached-file close ownership is unknown.");
                if (!close.IsCompleted) return;
                close.Complete(); closed = true;
            }
            if (nativeConsumerStaged)
            {
                File.Delete(consumerPath);
                if (File.Exists(consumerPath)) return;
                nativeConsumerStaged = false;
            }
            if (!sharedReleaseRequested) { shared.Release(); sharedReleaseRequested = true; }
            if (!shared.IsReleased) { phase = "ReleasingSharedDependenciesAndStaging"; return; }
            released = true; phase = "Released";
            if (plan != null) retainedConsumers.Remove(plan.ConsumerSha256);
            nativeReservation.Dispose();
            logger.Info("Separate legacy consumer fully released: " + ConsumerHash + "; consumer unload/cache close and shared/staging ownership drained.");
        }

        internal JObject Capture() => new JObject
        {
            ["route"] = "Exact-source controlled legacy AssetBundle consumer plus native owned projected shared dependencies",
            ["consumerSha256"] = ConsumerHash, ["sharedSha256"] = SharedHash,
            ["tagOnlyConsumerIdentity"] = identityPlan != null,
            ["consumerIdentityOwnershipProved"] = IdentityOwnership != null,
            ["nativeConsumerSha256"] = nativeConsumerSha256, ["nativeStreamPathCount"] = nativeStreamPathCount,
            ["nativeConsumerStaged"] = nativeConsumerStaged,
            ["nativeResourceRoutingScope"] = "Owned archive-only path/wrapper derivative; managed graph/report identity and original payloads retained",
            ["consumerContentFilesLoaded"] = false, ["phase"] = phase, ["releaseRequested"] = releaseRequested,
            ["loaded"] = IsLoaded, ["released"] = released, ["consumerPath"] = consumerPath,
            ["consumerUnloadCompleted"] = unloaded, ["consumerCacheCloseCompleted"] = closed,
            ["loadError"] = LoadError?.Message, ["cleanupError"] = CleanupError?.Message,
            ["fallbackDependencyBindingsQualified"] = false, ["productionAdmission"] = false
        };
    }
}
