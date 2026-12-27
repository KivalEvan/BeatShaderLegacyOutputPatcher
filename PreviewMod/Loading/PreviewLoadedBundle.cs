using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Unity;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using PreviewScriptStripper = ShaderConversion.BundleScriptStripper;

namespace AssetBundlePreview
{
    // The host outlives controller coroutines and keeps pumping after release or cancellation.
    internal sealed class PreviewDependencyLoadContext
    {
        internal PreviewDependencyLoadContext(OriginalContentLoader owner,
            Func<PreviewBundleSource, CancellationToken, OriginalUnadmittedShaderGraphResult> convertGraph,
            Func<byte[], long, CancellationToken, PreviewScriptStripper.Result> stripScripts,
            Func<OriginalSharedDependencyPreviewPlan, CancellationToken, PreviewLegacyGraphLease> beginLegacyConsumerLoad,
            string sharedMountPrefix = "assets", string consumerMountPrefix = "assets",
            Func<OriginalSubshaderIdentityPreviewPlan, CancellationToken, PreviewLegacyGraphLease> beginTagOnlyConsumerLoad = null,
            Func<byte[], string, long, CancellationToken, BundleMeshSchemaUpdateResult> meshSchemaUpdate = null,
            bool allowTessellationPointTopologyApproximation = false, bool allowCurrentUrpForwardPreview = false,
            Func<PreparedCurrentUrpForwardBundle, CancellationToken, PreparedUrpMaterialFallbackBundle> prepareMaterialFallback = null,
            Func<byte[]> vertexGraphicsCarrier = null, int vertexGraphicsCarrierPass = 0)
        {
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            ConvertGraph = convertGraph ?? throw new ArgumentNullException(nameof(convertGraph));
            StripScripts = stripScripts ?? throw new ArgumentNullException(nameof(stripScripts));
            BeginLegacyConsumerLoad = beginLegacyConsumerLoad ?? throw new ArgumentNullException(nameof(beginLegacyConsumerLoad));
            BeginTagOnlyConsumerLoad = beginTagOnlyConsumerLoad;
            SharedMountPrefix = sharedMountPrefix;
            ConsumerMountPrefix = consumerMountPrefix;
            MeshSchemaUpdate = meshSchemaUpdate;
            AllowTessellationPointTopologyApproximation = allowTessellationPointTopologyApproximation;
            AllowCurrentUrpForwardPreview = allowCurrentUrpForwardPreview;
            PrepareMaterialFallback = prepareMaterialFallback;
            VertexGraphicsCarrier = vertexGraphicsCarrier; VertexGraphicsCarrierPass = vertexGraphicsCarrierPass;
        }

        internal Func<OriginalSubshaderIdentityPreviewPlan, CancellationToken, PreviewLegacyGraphLease> BeginTagOnlyConsumerLoad { get; }
        internal OriginalContentLoader Owner { get; }
        internal Func<OriginalSharedDependencyPreviewPlan, CancellationToken, PreviewLegacyGraphLease> BeginLegacyConsumerLoad { get; }
        internal Func<PreviewBundleSource, CancellationToken, OriginalUnadmittedShaderGraphResult> ConvertGraph { get; }
        internal Func<byte[], long, CancellationToken, PreviewScriptStripper.Result> StripScripts { get; }
        internal string SharedMountPrefix { get; }
        internal string ConsumerMountPrefix { get; }
        internal Func<byte[], string, long, CancellationToken, BundleMeshSchemaUpdateResult> MeshSchemaUpdate { get; }
        internal bool AllowTessellationPointTopologyApproximation { get; }
        internal bool AllowCurrentUrpForwardPreview { get; }
        internal Func<PreparedCurrentUrpForwardBundle, CancellationToken, PreparedUrpMaterialFallbackBundle> PrepareMaterialFallback { get; }
        internal Func<byte[]> VertexGraphicsCarrier { get; }
        internal int VertexGraphicsCarrierPass { get; }
    }

    // Controllers destroy owned clones before disposing this handle. Graph release is asynchronous;
    // its independent context owner retains every native handle and staged path until Pump drains them.
    internal sealed class PreviewLoadedBundle : IDisposable
    {
        // Accessed only by preview loading/disposal on Unity's main thread. Keep a
        // failed unload registered because its global AssetBundle identity is still owned.
        private static readonly HashSet<PreviewLoadedBundle> StandaloneBundles = new HashSet<PreviewLoadedBundle>();
        private static readonly List<PreviewNativeConsumerReservation> UnresolvedStandaloneCreates = new List<PreviewNativeConsumerReservation>();
        private readonly string[] standaloneMembers = Array.Empty<string>();
        private readonly PreviewNativeConsumerReservation nativeReservation;
        private AssetBundle bundle;
        private OriginalContentLease lease;
        private PreviewLegacyGraphLease legacyConsumer;
        private OriginalContentLease releasingLease;
        private PreviewLegacyGraphLease releasingLegacyConsumer;
        private readonly Dictionary<string, GameObject> graphPrefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly (string Member, long Prefab, long Target)? cameraCompanion;
        private Dictionary<PreparedLegacyGraphicsPasses, OriginalContentLease> vertexLeases;
        internal PreparedVertexOffscreenPreview VertexOffscreen { get; private set; }
        internal PreparedVertexOffscreenRegistration RegisterVertexOffscreen(LegacyShaderRuntimeHost.Client client,
            float receiverDepth, int instanceCapacity, GameObject initialInstance = null)
        {
            RequireLive();
            return new PreparedVertexOffscreenRegistration(client, VertexOffscreen, lease, vertexLeases,
                receiverDepth, instanceCapacity, initialInstance);
        }
        internal void SetVertexOffscreen(PreparedVertexOffscreenPreview plan,
            Dictionary<PreparedLegacyGraphicsPasses, OriginalContentLease> shaders)
        {
            VertexOffscreen = plan; vertexLeases = shaders;
        }
        private bool disposed;
        private OriginalCurrentUrpForwardPreviewPlan currentForwardPlan;
        private PreparedCurrentUrpForwardBundle preparedGraph;
        private OriginalPreparedGraphCaptureLoadPlan preparedGraphCaptureLoad;
        private LoadedCurrentUrpForwardBundle preparedGraphObjects;
        private PreparedUrpMaterialFallbackBundle preparedFallback;
        private LoadedUrpMaterialFallbackBundle loadedFallback;
        private PreviewFallbackCompanionCache.Lease fallbackCompanion;
        private ShaderConversionReport currentForwardReport;
        private OriginalContentLoader currentForwardLoader;
        private readonly PreviewNativeSchedulingReceipt[] scheduling;
        private readonly PreviewSubshaderIdentityReceipt[] subshaderIdentities;
        private readonly PreviewNativeVariantSelectionReceipt[] nativeVariantSelections;
        private readonly PreviewNativeDepthPropertyReceipt[] nativeDepthProperties;
        private readonly PreviewSharedViewport0Receipt[] sharedViewport0 = Array.Empty<PreviewSharedViewport0Receipt>();
        private readonly PreviewVertexBloomPropertyReceipt[] vertexBloomProperties = Array.Empty<PreviewVertexBloomPropertyReceipt>();
        private readonly PreviewNamedGlobalTexturePropertyReceipt[] namedGlobalTextureProperties = Array.Empty<PreviewNamedGlobalTexturePropertyReceipt>();
        private readonly PreviewNativeParticleRoleReceipt[] particleRoles = Array.Empty<PreviewNativeParticleRoleReceipt>();

        internal PreviewLoadedBundle(AssetBundle bundle, BundleConversionResult conversion, IEnumerable<string> serializedMemberNames,
            IEnumerable<PreviewSubshaderIdentityReceipt> subshaderIdentities = null, PreviewNativeConsumerReservation reservation = null)
        { this.bundle = bundle; Conversion = conversion; scheduling = Array.Empty<PreviewNativeSchedulingReceipt>();
            nativeVariantSelections = Array.Empty<PreviewNativeVariantSelectionReceipt>();
            nativeDepthProperties = Array.Empty<PreviewNativeDepthPropertyReceipt>();
            this.subshaderIdentities = subshaderIdentities?.ToArray() ?? Array.Empty<PreviewSubshaderIdentityReceipt>();
            standaloneMembers = serializedMemberNames.ToArray();
            nativeReservation = reservation ?? PreviewNativeConsumerReservation.Acquire(standaloneMembers);
            StandaloneBundles.Add(this); }

        internal static PreviewLoadedBundle LoadStandalone(byte[] bytes, BundleConversionResult conversion,
            string[] members, IEnumerable<PreviewSubshaderIdentityReceipt> identities)
        {
            var reservation = PreviewNativeConsumerReservation.Acquire(members);
            AssetBundle nativeBundle;
            try { nativeBundle = AssetBundle.LoadFromMemory(bytes); }
            catch
            {
                // No returned handle can establish release. Keep the native identities blocked.
                UnresolvedStandaloneCreates.Add(reservation); throw;
            }
            if (!nativeBundle) { reservation.Dispose(); return null; }
            return new PreviewLoadedBundle(nativeBundle, conversion, members, identities, reservation);
        }

        internal static string[] FindStandaloneMemberConflicts(IEnumerable<string> serializedMemberNames)
        {
            var liveMembers = new HashSet<string>(StandaloneBundles.SelectMany(owner => owner.standaloneMembers), StringComparer.Ordinal);
            return serializedMemberNames.Where(liveMembers.Contains).Concat(PreviewNativeConsumerReservation.FindConflicts(serializedMemberNames)).Distinct().ToArray();
        }

        internal PreviewLoadedBundle(OriginalContentLease lease, OriginalUnadmittedShaderGraphResult graph, IEnumerable<PreviewNativeSchedulingReceipt> scheduling = null,
            IEnumerable<PreviewSubshaderIdentityReceipt> subshaderIdentities = null,
            IEnumerable<PreviewNativeVariantSelectionReceipt> nativeVariantSelections = null,
            IEnumerable<PreviewNativeDepthPropertyReceipt> nativeDepthProperties = null,
            IEnumerable<PreviewNativeParticleRoleReceipt> particleRoles = null,
            IEnumerable<PreviewVertexBloomPropertyReceipt> vertexBloomProperties = null,
            IEnumerable<PreviewNamedGlobalTexturePropertyReceipt> namedGlobalTextureProperties = null,
            IEnumerable<PreviewSharedViewport0Receipt> sharedViewport0 = null,
            OriginalRetainedMonoTessellationShadowPreviewPlan nativeShadowPlan = null, string nativeShadowStatus = null,
            OriginalCurrentUrpForwardPreviewPlan currentForwardPlan = null, ShaderConversionReport currentForwardReport = null,
            OriginalContentLoader currentForwardLoader = null, PreparedCurrentUrpForwardBundle preparedGraph = null,
            PreparedUrpMaterialFallbackBundle preparedFallback = null, OriginalPreparedGraphCaptureLoadPlan preparedGraphCaptureLoad = null,
            (string Member, long Prefab, long Target)? cameraCompanion = null)
        {
            NativeShadowPlan = nativeShadowPlan; NativeShadowStatus = nativeShadowStatus;
            this.currentForwardPlan = currentForwardPlan; this.currentForwardReport = currentForwardReport;
            this.currentForwardLoader = currentForwardLoader;
            this.preparedGraph = preparedGraph;
            this.preparedGraphCaptureLoad = preparedGraphCaptureLoad;
            this.preparedFallback = preparedFallback;
            this.cameraCompanion = cameraCompanion;
            this.scheduling = scheduling?.ToArray() ?? Array.Empty<PreviewNativeSchedulingReceipt>();
            this.subshaderIdentities = subshaderIdentities?.ToArray() ?? Array.Empty<PreviewSubshaderIdentityReceipt>();
            this.nativeVariantSelections = nativeVariantSelections?.ToArray() ?? Array.Empty<PreviewNativeVariantSelectionReceipt>();
            this.nativeDepthProperties = nativeDepthProperties?.ToArray() ?? Array.Empty<PreviewNativeDepthPropertyReceipt>();
            this.vertexBloomProperties = vertexBloomProperties?.ToArray() ?? Array.Empty<PreviewVertexBloomPropertyReceipt>();
            this.namedGlobalTextureProperties = namedGlobalTextureProperties?.ToArray() ?? Array.Empty<PreviewNamedGlobalTexturePropertyReceipt>();
            this.particleRoles = particleRoles?.ToArray() ?? Array.Empty<PreviewNativeParticleRoleReceipt>();
            this.sharedViewport0 = sharedViewport0?.ToArray() ?? Array.Empty<PreviewSharedViewport0Receipt>();
            this.lease = lease ?? throw new ArgumentNullException(nameof(lease));
            if (!lease.ControlledPreviewAllowed)
                throw new InvalidOperationException("A load-only qualification lease cannot supply rendered preview assets.");
            GraphConversion = graph ?? throw new ArgumentNullException(nameof(graph));
        }

        internal PreviewLoadedBundle(PreviewLegacyGraphLease consumer, OriginalUnadmittedShaderGraphResult graph,
            IEnumerable<PreviewSubshaderIdentityReceipt> identities = null)
        {
            scheduling = Array.Empty<PreviewNativeSchedulingReceipt>();
            subshaderIdentities = identities?.ToArray() ?? Array.Empty<PreviewSubshaderIdentityReceipt>();
            nativeVariantSelections = Array.Empty<PreviewNativeVariantSelectionReceipt>();
            nativeDepthProperties = Array.Empty<PreviewNativeDepthPropertyReceipt>();
            legacyConsumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
            GraphConversion = graph ?? throw new ArgumentNullException(nameof(graph));
        }

        internal OriginalRetainedMonoTessellationShadowPreviewPlan NativeShadowPlan { get; private set; }
        internal string NativeShadowStatus { get; }
        internal PreviewRetainedMonoTessellationShadowArtifact NativeShadowArtifact(ShaderConversionReport report)
        {
            RequireLive();
            var plan = NativeShadowPlan;
            if (plan == null) return null;
            var receipt = plan.Artifact.Receipt;
            var record = GraphConversion.Shaders.SingleOrDefault(value => value.MemberId == plan.ShaderMemberId
                && value.PathId == receipt.ShaderPathId);
            if (record == null || !ReferenceEquals(record.Report, report)) return null;
            if (report.SerializedFile != receipt.SerializedFile || report.ShaderPathId != receipt.ShaderPathId)
                throw new System.IO.InvalidDataException("Native shadow plan lost its exact original graph report association.");
            return plan.Artifact;
        }
        internal bool UsesPreparedGraph => preparedGraph != null;
        internal bool UsesPreparedFallback => preparedFallback?.CompanionByteLength > 0;
        internal LoadedUrpMaterialFallbackBundle GetPreparedFallbackObjects()
        {
            RequireLive();
            if (!UsesPreparedFallback) return null;
            if (loadedFallback != null) return loadedFallback;
            var source = GetPreparedGraphObjects();
            if (fallbackCompanion == null) fallbackCompanion = PreviewFallbackCompanionCache.Shared.Acquire(preparedFallback);
            loadedFallback = new LoadedUrpMaterialFallbackBundle(preparedFallback, source, fallbackCompanion.Bundle);
            return loadedFallback;
        }
        internal LoadedCurrentUrpForwardBundle GetPreparedGraphObjects()
        {
            RequireLive();
            if (preparedGraph == null) throw new InvalidOperationException("This preview has no prepared graph source.");
            return preparedGraphObjects ?? (preparedGraphObjects = preparedGraphCaptureLoad == null
                ? LoadedCurrentUrpForwardBundle.BindGraph(preparedGraph, lease)
                : LoadedCurrentUrpForwardBundle.BindGraph(preparedGraph, preparedGraphCaptureLoad, lease));
        }
        internal BundleConversionResult Conversion { get; private set; }
        internal OriginalUnadmittedShaderGraphResult GraphConversion { get; private set; }
        internal IEnumerable<PreviewNativeParticleRoleReceipt> ParticleRoles => particleRoles.Where(receipt => !receipt.Request.StaticMaterialSlot);
        internal IEnumerable<PreviewNativeParticleRoleReceipt> NullableStaticRoles => particleRoles.Where(receipt => receipt.Request.StaticMaterialSlot);
        internal UnityEngine.Object ParticleRoleObject(string file, long id)
            => GetGraphObject(GraphConversion.Members.Single(member => member.OutputName == file).MemberId, id);
        private PreviewSubshaderIdentityReceipt IdentityReceipt(ShaderConversionReport report)
            => subshaderIdentities.SingleOrDefault(receipt => receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);
        internal PreviewMonoShaderContract AssociateSubshaderIdentity(Shader shader, PreviewMonoShaderContract contract)
        {
            var receipt = IdentityReceipt(contract.Report);
            return receipt == null ? contract : legacyConsumer?.IdentityOwnership != null && legacyConsumer.OwnsConsumerReceipt(receipt)
                ? contract.WithConsumerSubshaderIdentity(legacyConsumer.IdentityOwnership, shader)
                : contract.WithSubshaderIdentity(receipt, SchedulingSource(contract.Report, shader), shader);
        }
        internal PreviewMaterialPassSet AssociateSubshaderIdentity(PreviewMaterialPassSet passes, ShaderConversionReport report)
        {
            var receipt = IdentityReceipt(report);
            return receipt == null ? passes : legacyConsumer?.IdentityOwnership != null && legacyConsumer.OwnsConsumerReceipt(receipt)
                ? passes.WithConsumerSubshaderIdentity(legacyConsumer.IdentityOwnership)
                : passes.WithSubshaderIdentity(receipt, SchedulingSource(report, passes.Source.shader));
        }
        internal PreviewMonoShaderContract AssociateSharedViewport0(Shader shader, PreviewMonoShaderContract contract,
            IEnumerable<PreviewMaterialColorCopy> colors)
        {
            var receipt = sharedViewport0.SingleOrDefault(value => value.SerializedFile == contract.Report.SerializedFile && value.ShaderPathId == contract.Report.ShaderPathId);
            if (receipt == null) return contract;
            if (!IsDependencyGraph || IsLegacyGraphConsumer) throw new NotSupportedException("Shared viewport0 requires exact owning graph getters.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            return contract.WithSharedViewport0(receipt, SchedulingSource(contract.Report, shader), shader, derived,
                id => GetGraphObject(member.MemberId, id), colors);
        }

        internal bool HasVertexBloomProperty(ShaderConversionReport report)
            => vertexBloomProperties.Any(receipt => receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);

        internal PreviewMaterialPassSet AssociateVertexBloomProperty(PreviewMaterialPassSet selected, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy)
        {
            if (!IsDependencyGraph || IsLegacyGraphConsumer || !selected.HasVertexBloomPropertySource)
                throw new NotSupportedException("Private bloom declarations require their qualified static slot and exact typed graph getters.");
            var receipt = vertexBloomProperties.Single(value => value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId);
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            return selected.WithVertexBloomProperty(receipt, SchedulingSource(report, selected.Source.shader), derived, materialPathId,
                pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
        }

        internal bool HasNativeDepthProperty(ShaderConversionReport report)
            => nativeDepthProperties.Any(receipt => receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);

        internal bool HasNamedGlobalTextureProperty(ShaderConversionReport report)
            => namedGlobalTextureProperties.Any(receipt => !receipt.IsOptionalAudio && receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);

        internal PreviewMonoShaderContract AssociateOptionalAudioTextureProperty(Shader shader, PreviewMonoShaderContract contract)
        {
            if (!IsDependencyGraph || IsLegacyGraphConsumer || !contract.RequiresOptionalNativeGlobalTextureOwners)
                throw new NotSupportedException("Optional AudioLink properties require their exact source contract and graph-owned private Shader getter.");
            var receipt = namedGlobalTextureProperties.SingleOrDefault(value => value.IsOptionalAudio
                && value.SerializedFile == contract.Report.SerializedFile && value.ShaderPathId == contract.Report.ShaderPathId);
            if (receipt == null)
                throw new NotSupportedException("No exact optional AudioLink private texture-property projection was prepared.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            Func<long, UnityEngine.Object> getter = pathId => GetGraphObject(member.MemberId, pathId);
            long ownerId = receipt.SourceMaterialSha256.Keys.First();
            var original = getter(ownerId) as Material;
            if (!original || original.shader != shader || getter(receipt.ShaderPathId) != shader)
                throw new System.IO.InvalidDataException("Optional AudioLink private property lost its exact original Shader and stored Material getter.");
            return contract.WithOptionalAudioTextureProperty(receipt, SchedulingSource(contract.Report, shader), original,
                getter(receipt.DerivedShaderPathId) as Shader, ownerId, getter);
        }

        internal PreviewMaterialPassSet AssociateNamedGlobalTextureProperty(PreviewMaterialPassSet selected, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy)
        {
            if (!IsDependencyGraph || IsLegacyGraphConsumer || !selected.HasNamedGlobalTexturePropertySource)
                throw new NotSupportedException("Private named-global declarations require their exact static source and owning graph getters.");
            var receipt = namedGlobalTextureProperties.Single(value => value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId);
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            return selected.WithNamedGlobalTextureProperty(receipt, SchedulingSource(report, selected.Source.shader), derived, materialPathId,
                pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
        }

        internal PreviewMaterialPassSet NativeDepthPropertyParticle(Material source, PreviewMonoShaderContract contract,
            PreviewMaterialPassSet selected, ShaderConversionReport report, long materialPathId, PreviewMaterialColorCopy colorCopy)
        {
            var receipt = nativeDepthProperties.Single(value => value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId);
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Private current-depth declarations require exact typed graph getters and their owned added-Shader lease.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!source || !derived || source.shader == derived || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The private current-depth Shader differs from its exact member/PathID receipt.");
            var artifact = SchedulingSource(report, source.shader);
            Func<long, UnityEngine.Object> getter = pathId => GetGraphObject(member.MemberId, pathId);
            if (selected != null && selected.CanRetainNativeCurrentArrayDepthDefault(contract))
            {
                var cameraDefault = PreviewMaterialPassSet.ForNativeDepthProperty(source, contract, receipt, artifact,
                    derived, materialPathId, getter, colorCopy);
                return selected.WithNativeCurrentArrayDepthDefault(cameraDefault);
            }
            return selected == null
                ? PreviewMaterialPassSet.ForNativeDepthProperty(source, contract, receipt, artifact, derived, materialPathId, getter, colorCopy)
                : selected.WithNativeDepthProperty(receipt, artifact, derived, materialPathId, getter, colorCopy);
        }

        internal bool HasNativeScheduling(ShaderConversionReport report)
            => SchedulingReceipt(report, PreviewNativeSchedulingOwnerKind.NoneModeTrail) != null;
        internal bool HasNativeEquivalentVariants(ShaderConversionReport report)
            => nativeVariantSelections.Any(receipt => receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);
        internal bool HasSelectedNativeEquivalentVariant(PreviewMaterialPassFamily family, Material source, ShaderConversionReport report)
        {
            var receipt = family.SelectNativeEquivalentVariantReceipt(source, nativeVariantSelections.Where(value => value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId));
            return receipt != null;
        }

        internal bool TryResolveNativeEquivalentVariants(PreviewMaterialPassFamily family, Material source, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy, out PreviewMaterialPassSet selected,
            Func<long, UnityEngine.Object> sourceOwnerGetter = null)
        {
            selected = null;
            var receipt = family.SelectNativeEquivalentVariantReceipt(source, nativeVariantSelections.Where(value => value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId));
            if (receipt == null) return false;
            if (family.HasExactNativeCameraVariantSelection(source, receipt))
            {
                if (!IsDependencyGraph || IsLegacyGraphConsumer) return false;
                var originalMember = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
                // Keep the exact source Shader. The class receipt can also prove
                // absent shadow demand without selecting its private derivative.
                return family.TryResolveNativeTrailNoShadowDemand(source, receipt, SchedulingSource(report, source.shader),
                    materialPathId, sourceOwnerGetter ?? (pathId => GetGraphObject(originalMember.MemberId, pathId)),
                    out selected, colorCopy);
            }
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Native variant closure requires exact typed graph getters and the owned added-Shader lease.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!source || !derived || source.shader == derived || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The private native variant Shader differs from its exact member/PathID receipt.");
            selected = family.ResolveNativeEquivalentVariants(source, receipt, SchedulingSource(report, source.shader), derived,
                materialPathId, sourceOwnerGetter ?? (pathId => GetGraphObject(member.MemberId, pathId)), colorCopy);
            return true;
        }
        internal bool TryResolveNativeAuthoredEquivalentVariants(PreviewMaterialPassFamily family, Material source, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy, Func<long, UnityEngine.Object> sourceOwnerGetter,
            out PreviewMaterialPassSet selected)
        {
            selected = null;
            var receipts = family.ProjectNativeAuthoredEquivalentVariantReceipts(nativeVariantSelections.Where(value =>
                value.SerializedFile == report.SerializedFile && value.ShaderPathId == report.ShaderPathId));
            var receipt = family.SelectNativeEquivalentVariantReceipt(source, receipts);
            if (receipt == null || family.HasExactNativeCameraVariantSelection(source, receipt)) return false;
            if (!IsDependencyGraph || IsLegacyGraphConsumer || sourceOwnerGetter == null)
                throw new NotSupportedException("Authored native variant projection requires the exact typed graph and inherited source-owner lease.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!source || !derived || source.shader == derived || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The authored private variant Shader differs from its exact member/PathID receipt.");
            selected = family.ResolveNativeEquivalentVariants(source, receipt, SchedulingSource(report, source.shader), derived,
                materialPathId, sourceOwnerGetter, colorCopy);
            return true;
        }
        internal bool HasNativeBillboardBodyTrailScheduling(ShaderConversionReport report)
            => SchedulingReceipt(report, PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail) != null;
        private PreviewNativeSchedulingReceipt SchedulingReceipt(ShaderConversionReport report, PreviewNativeSchedulingOwnerKind ownerKind)
            => scheduling.SingleOrDefault(receipt => receipt.OwnerKind == ownerKind
                && receipt.SerializedFile == report.SerializedFile && receipt.ShaderPathId == report.ShaderPathId);
        private byte[] SchedulingSource(ShaderConversionReport report, Shader nativeShader)
        {
            RequireLive();
            if (!IsDependencyGraph) return Conversion.BundleBytes;
            var member = GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
            if (GetGraphObject(member.MemberId, report.ShaderPathId) != nativeShader)
                throw new System.IO.InvalidDataException("Private scheduling Shader differs from its exact owning native graph getter.");
            return member.Archive == OriginalArchiveRole.Consumer ? GraphConversion.ConsumerArtifactBytes : GraphConversion.SharedArtifactBytes;
        }
        internal PreviewMaterialPassSet NativeSchedulingTrail(Material source, PreviewMonoShaderContract contract, long materialPathId, PreviewMaterialColorCopy colorCopy)
        {
            var receipt = SchedulingReceipt(contract.Report, PreviewNativeSchedulingOwnerKind.NoneModeTrail) ?? throw new InvalidOperationException("The selected trail has no private scheduling receipt.");
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Private native scheduling requires exact typed graph Shader getters; standalone and legacy-consumer loaders remain unsupported.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!derived || derived == source.shader || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The added private Shader differs from its exact member/PathID/name receipt.");
            return PreviewMaterialPassSet.ForNativeScheduling(source, contract, receipt, SchedulingSource(contract.Report, source.shader), derived, materialPathId, pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
        }

        internal PreviewMaterialPassSet NativeSchedulingTrail(PreviewMaterialPassSet selected, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy, bool retainAuthoredMaterialGroups = false,
            bool currentSpiMonoDepth = false)
        {
            var receipt = SchedulingReceipt(report, PreviewNativeSchedulingOwnerKind.NoneModeTrail) ?? throw new InvalidOperationException("The selected trail has no private scheduling receipt.");
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Private native scheduling requires exact typed graph Shader getters; standalone and legacy-consumer loaders remain unsupported.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!derived || derived == selected.Source.shader || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The added private Shader differs from its exact member/PathID/name receipt.");
            if (currentSpiMonoDepth)
                return selected.WithCurrentSpiMonoDepthNativeScheduling(receipt, SchedulingSource(report, selected.Source.shader), derived,
                    materialPathId, pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
            if (retainAuthoredMaterialGroups)
                return selected.TryWithNativeAuthoredMaterialTrailScheduling(receipt, SchedulingSource(report, selected.Source.shader), derived,
                    materialPathId, pathId => GetGraphObject(member.MemberId, pathId), out var scheduled, colorCopy) ? scheduled : null;
            return selected.WithOriginal2021NativeScheduling(receipt, SchedulingSource(report, selected.Source.shader), derived,
                materialPathId, pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
        }

        internal PreviewMaterialPassSet NativeSchedulingBillboardBodyTrail(PreviewMaterialPassSet selected, ShaderConversionReport report,
            long materialPathId, PreviewMaterialColorCopy colorCopy)
        {
            var receipt = SchedulingReceipt(report, PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail)
                ?? throw new InvalidOperationException("The selected Billboard body/trail Material has no private scheduling receipt.");
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Private Billboard body-and-trail scheduling requires exact typed graph Shader getters.");
            var member = GraphConversion.Members.Single(value => value.OutputName == receipt.SerializedFile);
            var derived = GetGraphObject(member.MemberId, receipt.DerivedShaderPathId) as Shader;
            if (!derived || derived == selected.Source.shader || derived.name != receipt.NativeShaderName)
                throw new System.IO.InvalidDataException("The added Billboard body-and-trail Shader differs from its exact member/PathID/name receipt.");
            return selected.WithNativeSchedulingBillboardBodyTrail(receipt, SchedulingSource(report, selected.Source.shader), derived,
                materialPathId, pathId => GetGraphObject(member.MemberId, pathId), colorCopy);
        }

        internal PreviewNativeStaticCompanionProfile NativeStaticCompanion(Shader shader, ShaderConversionReport report)
        {
            RequireLive();
            if (!IsDependencyGraph || IsLegacyGraphConsumer)
                throw new NotSupportedException("Verified static companions require exact typed graph Shader ownership; standalone and legacy-consumer loaders retain strict flags.");
            var member = GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
            var proof = ServiceFreeStaticShaderProof.Read(SchedulingSource(report, shader), report);
            return PreviewNativeStaticCompanionProfile.Bind(proof, shader, (name, pathId) => name == member.OutputName
                ? GetGraphObject(member.MemberId, pathId) : null);
        }

        internal bool UsesCurrentUrpForward => currentForwardPlan != null;

        internal PreviewCurrentUrpForwardRegistration RegisterCurrentUrpForward(PreviewMonoShaderRuntime runtime,
            GameObject root, GameObject sourcePrefab, string assetAddress, JObject diagnostics,
            PreviewShaderRegistrationAttempt attempt)
        {
            RequireLive();
            if (currentForwardPlan == null || currentForwardReport == null || currentForwardLoader == null || lease == null)
                throw new InvalidOperationException("No complete current-forward plan and original lease are owned by this preview.");
            var materials = new Dictionary<Material, PreviewShaderIdentity.AssetIdentity>();
            IReadOnlyDictionary<Shader, ShaderConversionReport> shaders;
            attempt?.BeginIdentityMapping(this, root);
            try { shaders = PreviewShaderIdentity.Map(sourcePrefab, assetAddress, GraphConversion, diagnostics, GetGraphObject, materials); }
            catch { attempt?.RecordIdentityMappingFailure(this, root); throw; }
            attempt?.CompleteIdentityMapping(this, root);
            attempt?.BeginRendererMaterialHandoff(this, root);
            if (shaders.Count != 1 || !ReferenceEquals(shaders.Values.Single(), currentForwardReport))
                throw new NotSupportedException("Current-forward preview requires one complete structurally proved source shader family.");
            if (root.GetComponentsInChildren<Component>(true).Any(component => !(component is Transform)
                && !(component is MeshFilter) && !(component is MeshRenderer)))
                throw new NotSupportedException("Current-forward preview requires a complete static Transform/MeshFilter/MeshRenderer hierarchy; other source behavior is retained and held.");
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            var selected = renderers.SelectMany(renderer => renderer.sharedMaterials).Distinct().ToArray();
            if (renderers.Length == 0 || selected.Length != 1 || !selected[0]
                || !materials.TryGetValue(selected[0], out var identity) || identity.File != currentForwardReport.SerializedFile)
                throw new NotSupportedException("Current-forward preview requires one exact original source Material for the complete static root; mixed or replaced slots are retained and held.");
            diagnostics["currentUrpForwardPreview"] = new JObject
            {
                ["sourceObjectsReplaced"] = false, ["currentEngineLighting"] = true,
                ["sourceMaterialPathId"] = identity.PathId, ["projectionSha256"] = currentForwardPlan.ConsumerSha256,
                ["collectorOwnershipClaimed"] = false
            };
            return new PreviewCurrentUrpForwardRegistration(currentForwardPlan, currentForwardLoader, lease, runtime, root, identity.PathId);
        }

        internal bool IsDependencyGraph => GraphConversion != null;
        internal bool IsLegacyGraphConsumer => legacyConsumer != null;
        internal bool IsLoaded => !disposed && (legacyConsumer != null ? legacyConsumer.IsLoaded : lease != null ? lease.IsLoaded : bundle != null);
        internal string ReleaseCleanupError => releasingLease?.CleanupError?.Message
            ?? releasingLegacyConsumer?.CleanupError?.Message
            ?? vertexLeases?.Values.FirstOrDefault(value => value.CleanupError != null)?.CleanupError?.Message;
        internal bool IsReleaseComplete
        {
            get
            {
                if (!disposed || releasingLease != null && !releasingLease.IsReleased
                    || releasingLegacyConsumer != null && !releasingLegacyConsumer.IsReleased
                    || vertexLeases?.Values.Any(value => !value.IsReleased) == true) return false;
                vertexLeases = null; VertexOffscreen = null;
                releasingLease = null;
                releasingLegacyConsumer = null;
                // Queued draw-data pools can retain an owning getter after native release.
                // Its dead wrapper must not keep complete conversion archives alive.
                Conversion = null;
                GraphConversion = null; NativeShadowPlan = null;
                currentForwardPlan = null; currentForwardReport = null; currentForwardLoader = null;
                return true;
            }
        }

        internal GameObject LoadPrefab(string assetAddress)
        {
            using var measurement = ConversionMeasurements.BeginSpan("native.object-load.prefab-getter");

            RequireLive();
            if (legacyConsumer != null) return legacyConsumer.GetPrefab(assetAddress);
            if (lease == null) return bundle.LoadAsset<GameObject>(assetAddress);
            if (graphPrefabs.TryGetValue(assetAddress, out var cached)) return cached;
            var selected = PreviewShaderIdentity.SelectGraphPrefab(GraphConversion, assetAddress);
            var prefab = lease.GetObject(selected.MemberId, selected.PathId) as GameObject;
            graphPrefabs.Add(assetAddress, prefab);
            return prefab;
        }

        internal UnityEngine.Object GetGraphObject(string memberId, long pathId)
        {
            using var measurement = ConversionMeasurements.BeginSpan("native.object-load.graph-getter");

            RequireLive();
            if (legacyConsumer != null) return legacyConsumer.GetSharedObject(memberId, pathId);
            if (lease == null)
                throw new InvalidOperationException("Exact graph object ownership is unavailable for a standalone AssetBundle.");
            return lease.GetObject(memberId, pathId);
        }

        internal (GameObject Prefab, RenderTexture Target) LoadCameraCompanion()
        {
            RequireLive();
            if (!cameraCompanion.HasValue)
                throw new InvalidOperationException("The loaded graph has no prepared camera companion.");
            var owner = cameraCompanion.Value;
            var prefab = lease.GetObject(owner.Member, owner.Prefab) as GameObject;
            var target = lease.GetObject(owner.Member, owner.Target) as RenderTexture;
            if (!prefab || !target)
                throw new InvalidOperationException("The prepared camera companion or shared texture did not load.");
            return (prefab, target);
        }

        internal string[] GetAllAssetNames()
        {
            RequireLive();
            return legacyConsumer != null ? legacyConsumer.GetAllAssetNames() : lease == null ? bundle.GetAllAssetNames()
                : PreviewShaderIdentity.GraphAssetAddresses(GraphConversion).ToArray();
        }

        internal void PrepareOwnedClone(GameObject sourcePrefab, GameObject clone, string assetAddress, JObject diagnostics)
        {
            RequireLive();
            if (legacyConsumer != null)
                PreviewShaderIdentity.RestoreLegacyExternalMeshes(GraphConversion, assetAddress, sourcePrefab, clone,
                    legacyConsumer.GetSharedObject, diagnostics);
        }

        public void Dispose()
        {
            if (disposed) return;
            // Keep the reference if the native release call fails, allowing the controller to retry.
            if (loadedFallback != null)
            {
                if (!loadedFallback.TryDispose(out var reason)) throw new InvalidOperationException(reason);
                loadedFallback = null;
            }
            fallbackCompanion?.Dispose(); fallbackCompanion = null;
            preparedGraphObjects?.Dispose(); preparedGraphObjects = null;
            if (vertexLeases != null)
                foreach (var shader in vertexLeases.Values) shader.Release();
            if (legacyConsumer != null)
            {
                legacyConsumer.RequestRelease();
                releasingLegacyConsumer = legacyConsumer;
            }
            else if (lease != null)
            {
                lease.Release();
                releasingLease = lease;
            }
            else
            {
                if (bundle != null) bundle.Unload(true);
                StandaloneBundles.Remove(this); nativeReservation?.Dispose();
            }
            legacyConsumer = null; lease = null; bundle = null; graphPrefabs.Clear(); disposed = true;
        }

        private void RequireLive()
        {
            if (!IsLoaded) throw new InvalidOperationException("Preview source assets are unavailable after release or before native loading completes.");
        }
    }
}
