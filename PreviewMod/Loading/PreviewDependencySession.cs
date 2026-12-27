using System;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace AssetBundlePreview
{
    // This independent host survives a disabled controller and pumps native ownership to completion.
    internal sealed class PreviewDependencySession : MonoBehaviour
    {
        private PreviewShaderCompatibility compatibility;
        private Logger logger;
        private OriginalContentLoader owner;
        private PreviewDependencyGraphFactory factory;
        private bool closing, ownerDisposed;
        private readonly List<PreviewLegacyGraphLease> legacyConsumers = new List<PreviewLegacyGraphLease>();
        private string lastError;
        private float nextOwnerObservation;
        internal PreviewDependencyLoadContext Context { get; private set; }
        internal string ConfigurationError { get; private set; }
        internal bool HasOutstandingOwnership => owner?.HasOutstandingOwnership == true || legacyConsumers.Count != 0
            || PreviewFallbackCompanionCache.HasOutstandingOwnership;

        internal static PreviewDependencySession Create(string directory, PreviewShaderCompatibility compatibility, Logger logger,
            int maximumConcurrentLeases = FolderDiscovery.DefaultPageSize)
        {
            var host = new GameObject("AssetBundlePreview.ResourceLifetime");
            Object.DontDestroyOnLoad(host);
            var session = host.AddComponent<PreviewDependencySession>();
            session.compatibility = compatibility; session.logger = logger;
            string path = Path.Combine(directory, "dependency-resources.json");
            if (!File.Exists(path)) return session;
            try
            {
                var factory = new PreviewDependencyGraphFactory(path);
                session.factory = factory;
                // The configured anchor is an explicit caller trust assertion. The loader repeats
                // its existing no-link and outside-game checks before native staging and cleanup.
                session.owner = new OriginalContentLoader(factory.WorkspaceDirectory, factory.TrustedWorkspaceAnchor,
                    maximumConcurrentLeases: factory.AllowCurrentUrpForwardPreview ? checked(maximumConcurrentLeases * 2) : maximumConcurrentLeases);
                Func<byte[], string, long, System.Threading.CancellationToken, BundleMeshSchemaUpdateResult> meshSchemaUpdate = null;
                if (factory.MeshSchemaCache != null) meshSchemaUpdate = factory.MeshSchemaCache.Update;
                session.Context = new PreviewDependencyLoadContext(session.owner, factory.Convert, factory.StripScripts, session.BeginLegacyConsumerLoad,
                    beginTagOnlyConsumerLoad: session.BeginTagOnlyConsumerLoad, meshSchemaUpdate: meshSchemaUpdate,
                    allowTessellationPointTopologyApproximation: factory.AllowTessellationPointTopologyApproximation,
                    allowCurrentUrpForwardPreview: factory.AllowCurrentUrpForwardPreview,
                    prepareMaterialFallback: factory.HasMaterialFallback ? factory.PrepareMaterialFallback : null,
                    vertexGraphicsCarrier: factory.HasVertexGraphicsCarrier ? factory.GetVertexGraphicsCarrier : null,
                    vertexGraphicsCarrierPass: factory.VertexGraphicsCarrierPass);
            }
            catch (Exception exception)
            {
                session.factory?.Dispose();
                session.factory = null;
                session.ConfigurationError = exception.Message;
                logger.Warn("Converted shader dependencies unavailable: " + exception.Message + " Fix dependency-resources.json and restart; ordinary previews remain available.");
            }
            return session;
        }

        private void Update()
        {
            try
            {
                compatibility.PumpCleanup();
                owner?.Pump();
                foreach (var consumer in legacyConsumers) consumer.Pump();
                legacyConsumers.RemoveAll(consumer => consumer.IsReleased);
                if (closing && legacyConsumers.Count == 0 && !ownerDisposed)
                { owner?.Dispose(); ownerDisposed = true; }
                if (Time.unscaledTime >= nextOwnerObservation)
                {
                    nextOwnerObservation = Time.unscaledTime + 1f;
                    string cleanupError = owner?.GetFirstCleanupError();
                    if (cleanupError != null && cleanupError != lastError)
                        logger.Error("Preview resource ownership could not drain: " + cleanupError + ". Owned resources remain retained.");
                    lastError = cleanupError;
                }
                if (closing && !HasOutstandingOwnership && !compatibility.HasPendingCleanup) Object.Destroy(gameObject);
            }
            catch (Exception exception)
            {
                if (lastError != exception.Message)
                {
                    lastError = exception.Message;
                    logger.Error("Preview resource ownership could not drain: " + exception.Message + ". Keep the game running; owned resources remain retained.");
                }
            }
        }

        internal JObject Capture() => new JObject
        {
            ["configured"] = Context != null, ["configurationError"] = ConfigurationError,
            ["ownershipOutstanding"] = HasOutstandingOwnership, ["cleanupError"] = lastError,
            ["fallbackCompanions"] = JArray.FromObject(PreviewFallbackCompanionCache.Capture()),
            ["leases"] = owner == null ? new JArray() : JArray.FromObject(owner.CaptureLeases()),
            ["legacyGraphConsumers"] = new JArray(legacyConsumers.Select(consumer => consumer.Capture()))
        };

        private PreviewLegacyGraphLease BeginLegacyConsumerLoad(OriginalSharedDependencyPreviewPlan plan, CancellationToken cancellation)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreviewDependencySession));
            // The wrapper owns cancellation. Forwarding it to the shared lease could delete staging
            // underneath a consumer request that cannot be canceled.
            var shared = owner.BeginControlledSharedDependencyPreviewLoad(plan);
            try
            {
                var consumer = new PreviewLegacyGraphLease(shared, plan, cancellation, logger);
                legacyConsumers.Add(consumer);
                return consumer;
            }
            catch { shared.Release(); throw; }
        }

        private PreviewLegacyGraphLease BeginTagOnlyConsumerLoad(OriginalSubshaderIdentityPreviewPlan plan, CancellationToken cancellation)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreviewDependencySession));
            // The consumer owns cancellation until every pending request/unload/cache close has drained.
            var shared = owner.BeginControlledSharedDependencyIdentityPreviewLoad(plan);
            try
            {
                var consumer = new PreviewLegacyGraphLease(shared, plan, cancellation, logger);
                legacyConsumers.Add(consumer); return consumer;
            }
            catch { shared.Release(); throw; }
        }

        // Call only after every owned clone is dead and its loaded handles have requested release.
        internal void Close()
        {
            if (closing) return;
            closing = true;
            factory?.Dispose();
            foreach (var consumer in legacyConsumers) consumer.RequestRelease();
            // A consumer still reading a staged archive must finish unloading/closing before shared release.
            if (legacyConsumers.Count == 0) { owner?.Dispose(); ownerDisposed = true; }
        }
    }
}
