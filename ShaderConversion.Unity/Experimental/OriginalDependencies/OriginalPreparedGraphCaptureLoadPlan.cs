using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using Shader = UnityEngine.Shader;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>A same-identity Shader carrier whose audited programless capture records were removed for loading.</summary>
    public sealed class OriginalPreparedGraphCaptureShaderLineage
    {
        internal OriginalPreparedGraphCaptureShaderLineage(PreparedSourceObjectIdentity identity,
            string sourceHash, string loadedHash, PreviewMonoShaderContract[] contracts, PreviewCameraCaptureOmission omission)
        {
            Archive = identity.Archive == PreparedBundleArchiveKind.Consumer ? OriginalArchiveRole.Consumer : OriginalArchiveRole.SharedOriginal;
            MemberId = identity.MemberId; SerializedFile = identity.MemberName; ShaderPathId = identity.PathId;
            SourceShaderSha256 = sourceHash; LoadedShaderSha256 = loadedHash; Contracts = Array.AsReadOnly(contracts); Omission = omission;
        }
        /// <summary>Archive containing the original and derivative Shader at the same object identity.</summary>
        public OriginalArchiveRole Archive { get; }
        /// <summary>Graph member identifier used to resolve the Shader within its archive.</summary>
        public string MemberId { get; }
        /// <summary>Serialized file name containing the Shader.</summary>
        public string SerializedFile { get; }
        /// <summary>Shader object PathID retained by the load derivative.</summary>
        public long ShaderPathId { get; }
        /// <summary>SHA-256 of the Shader payload before capture preparation.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the Shader payload in the native-load derivative.</summary>
        public string LoadedShaderSha256 { get; }
        /// <summary>Original capture and ordinary pass indices, with their corresponding loaded ordinary indices.</summary>
        public IReadOnlyList<PreviewMonoShaderContract> Contracts { get; }
        /// <summary>Pass omission receipt when the closed graph has no consumer and no capture contract is needed.</summary>
        public PreviewCameraCaptureOmission Omission { get; }
    }

    /// <summary>An exact private particle Shader appended to one capture-load plan.</summary>
    public sealed class PreparedParticleForwardCohort
    {
        internal PreparedParticleForwardCohort(string memberId, ShaderConversionReport report, long privatePathId,
            string name, int sourcePass, (int Vertex, int Fragment)[] originalPairs, (int Vertex, int Fragment)[] privatePairs,
            bool usesStockStereoBank, bool usesNativeTransparentTag)
        {
            MemberId = memberId; Report = report; PrivateShaderPathId = privatePathId; ShaderName = name; SourcePass = sourcePass;
            OriginalProgramPairs = Array.AsReadOnly(originalPairs); PrivateProgramPairs = Array.AsReadOnly(privatePairs);
            UsesStockStereoBank = usesStockStereoBank;
            UsesNativeTransparentTag = usesNativeTransparentTag;
        }
        /// <summary>Graph member that owns the appended particle Shader.</summary>
        public string MemberId { get; }
        /// <summary>Conversion report for the exact original Shader and its source program family.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>PathID of the appended Shader in the owning member.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Name assigned to the appended Shader for native identity checks.</summary>
        public string ShaderName { get; }
        /// <summary>Zero-based pass index in the original Shader.</summary>
        public int SourcePass { get; }
        /// <summary>Linked vertex and fragment program indices in the source pass.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> OriginalProgramPairs { get; }
        /// <summary>Corresponding vertex and fragment program indices in the private Shader.</summary>
        public IReadOnlyList<(int Vertex, int Fragment)> PrivateProgramPairs { get; }
        /// <summary>True when only the compiled stereo bank has been adapted to the URP 17.3 layout.</summary>
        public bool UsesStockStereoBank { get; }
        /// <summary>True for the input-qualified, soft-off native transparent carrier. Camera and occurrence ownership are still required.</summary>
        public bool UsesNativeTransparentTag { get; }
    }

    /// <summary>Separate native-load derivative of an authenticated append-only prepared graph.</summary>
    /// <remarks>Audited programless capture records are removed and proved paired capture/depth inputs can receive
    /// private Material texture declarations. Original reports describe historical source
    /// lineage for changed carriers, not their loaded payloads. This plan supplies no rendering or runtime admission.
    /// Inspect its actual bytes with the normal native GrabPass safety scan before loading.</remarks>
    public sealed class OriginalPreparedGraphCaptureLoadPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalPreparedGraphCaptureLoadPlan(OriginalPreparedGraphContentPlan source, OriginalContentPlanData data,
            PreviewCameraCaptureArtifact consumer, PreviewCameraCaptureArtifact shared,
            OriginalPreparedGraphCaptureShaderLineage[] shaders, PreparedParticleForwardCohort[] cohorts,
            PreparedParticleForwardMaterial[] materials, PreparedStableStockParticleMaterial[] stableParticles)
        {
            Source = source; Data = data; Consumer = consumer; Shared = shared;
            CaptureShaders = Array.AsReadOnly(shaders); ParticleForwardCohorts = Array.AsReadOnly(cohorts);
            ParticleForwardMaterials = Array.AsReadOnly(materials);
            StableStockParticleMaterials = Array.AsReadOnly(stableParticles);
        }

        /// <summary>Authenticated predecessor from which this load derivative was prepared.</summary>
        public OriginalPreparedGraphContentPlan Source { get; }
        /// <summary>Consumer archive after audited capture removal and private Shader preparation.</summary>
        public PreviewCameraCaptureArtifact Consumer { get; }
        /// <summary>Shared archive paired with the consumer derivative.</summary>
        public PreviewCameraCaptureArtifact Shared { get; }
        /// <summary>Source and loaded identity receipts for the changed capture Shaders.</summary>
        public IReadOnlyList<OriginalPreparedGraphCaptureShaderLineage> CaptureShaders { get; }
        /// <summary>Private particle Shader variants prepared for exact source program cohorts.</summary>
        public IReadOnlyList<PreparedParticleForwardCohort> ParticleForwardCohorts { get; }
        /// <summary>Stored Material receipts associated with the prepared particle forward cohorts.</summary>
        public IReadOnlyList<PreparedParticleForwardMaterial> ParticleForwardMaterials { get; }
        /// <summary>Stored particle Material receipts, including local preparation holds.</summary>
        public IReadOnlyList<PreparedStableStockParticleMaterial> StableStockParticleMaterials { get; }
        /// <summary>SHA-256 of the derivative consumer archive.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the derivative shared archive paired with the consumer.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Exact container address of the selected consumer prefab.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Object PathID of the selected prefab within its serialized member.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Always false. Preparation alone grants no runtime admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent copy of the consumer archive bytes for inspection or loading.</summary>
        public byte[] CopyConsumerArtifactBytes() => Consumer.CopyBytes();
        /// <summary>Returns an independent copy of the paired shared archive bytes.</summary>
        public byte[] CopySharedArtifactBytes() => Shared.CopyBytes();

        /// <summary>Removes audited capture declarations from a private load copy; preserves the exact predecessor.</summary>
        public static OriginalPreparedGraphCaptureLoadPlan Create(OriginalPreparedGraphContentPlan source,
            CancellationToken cancellationToken = default)
            => CreateCore(source, null, false, cancellationToken);

        /// <summary>Appends verified particle Shaders without rebinding any authored materials or changing capture ownership.</summary>
        /// <remarks>Pass only exact reports and linked source pairs for the materials the consumer has independently
        /// qualified. A rejected request does not modify the source or the ordinary capture-load path.</remarks>
        public static OriginalPreparedGraphCaptureLoadPlan CreateWithParticleForwardCohorts(OriginalPreparedGraphContentPlan source,
            IReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<(int Vertex, int Fragment)>> cohorts,
            CancellationToken cancellationToken = default)
            => CreateCore(source, cohorts ?? throw new ArgumentNullException(nameof(cohorts)), false, cancellationToken);

        /// <summary>Derives private particle candidates from exact retained Material selectors at map preparation time.</summary>
        /// <remarks>Supported stored owners and local holds are reported separately. The candidate contains no
        /// proof of live camera keywords, lighting, vertex streams, or renderer scheduling.</remarks>
        public static OriginalPreparedGraphCaptureLoadPlan CreateWithStoredParticleForwardMaterials(OriginalPreparedGraphContentPlan source,
            CancellationToken cancellationToken = default)
            => CreateCore(source, null, true, cancellationToken);

        /// <summary>Appends stock-stereo carriers for stored particle materials without changing native draw admission.</summary>
        /// <remarks>Holds an unsupported shader cohort locally. Camera, light and depth inputs still need a live owner.</remarks>
        public static OriginalPreparedGraphCaptureLoadPlan CreateWithStoredParticleStockStereoBanks(OriginalPreparedGraphContentPlan source,
            CancellationToken cancellationToken = default)
            => CreateCore(source, null, true, cancellationToken, stockParticleStereo: true);

        /// <summary>Prepares the exact soft-off unlit Material owners for native transparent color and holds the rest independently.</summary>
        public static OriginalPreparedGraphCaptureLoadPlan CreateWithNativeStockParticleTransparency(OriginalPreparedGraphContentPlan source,
            CancellationToken cancellationToken = default)
            => CreateCore(source, null, true, cancellationToken, stockParticleStereo: true, nativeParticleTransparency: true);

        /// <summary>Prepares stable ordinary transparent particle Shaders alongside the normal capture derivative.</summary>
        /// <remarks>Resolve every authored Material address in the catalog before calling. List addresses that may
        /// change compiled selectors or have a separate rendering role. Their exact stored owners remain unchanged.
        /// This only publishes private Shaders and does not reassign authored Materials or grant drawing authority.</remarks>
        public static OriginalPreparedGraphCaptureLoadPlan CreateWithStableStockParticleMaterials(PreparedCurrentUrpForwardBundle prepared,
            OriginalContentAssetCatalog catalog, IEnumerable<string> dynamicOrOtherRoleMaterialAddresses, CancellationToken cancellationToken = default)
        {
            if (prepared == null) throw new ArgumentNullException(nameof(prepared));
            cancellationToken.ThrowIfCancellationRequested();
            var selected = new PreparedStableStockParticles(prepared, catalog, dynamicOrOtherRoleMaterialAddresses, cancellationToken);
            return CreateCore(prepared.GraphContentPlan, null, false, cancellationToken, stableParticles: selected);
        }

        /// <summary>Borrows one exact stock particle Shader on the loaded graph's owning thread.</summary>
        /// <remarks>Dispose the borrow after all Materials and renderers using this Shader have retired.</remarks>
        public IDisposable BorrowStableStockParticleShader(OriginalContentLease lease, PreparedStableStockParticleMaterial material, out Shader shader)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (material == null || material.HoldReason != null || material.PrivateShaderPathId == 0 || !StableStockParticleMaterials.Contains(material))
                throw new ArgumentException("Use an available stock particle receipt from this exact plan.", nameof(material));
            var borrow = lease.BorrowPreparedGraphObjects(this, Source.Source);
            try
            {
                shader = lease.GetObject(material.ShaderMemberId, material.PrivateShaderPathId) as Shader;
                if (!shader || !shader.isSupported || shader.name != material.ShaderName)
                    throw new NotSupportedException("The private stock particle Shader is missing or unsupported on the current device.");
                return borrow;
            }
            catch { borrow.Dispose(); throw; }
        }

        /// <summary>Resolves a carrier once during main-thread setup from its exact live lease.</summary>
        /// <remarks>The Shader is owned by the lease. Dispose the returned borrow on the lease thread after the last use.
        /// Shader resolution is not proof that material selection, particle inputs or drawing are correct.</remarks>
        public IDisposable BorrowParticleForwardShader(OriginalContentLease lease, PreparedParticleForwardCohort cohort, out Shader shader)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (cohort == null || !ParticleForwardCohorts.Contains(cohort))
                throw new ArgumentException("Particle Shader carrier belongs to another load plan.", nameof(cohort));
            var borrow = lease.BorrowPreparedGraphObjects(this, Source.Source);
            try
            {
                shader = lease.GetObject(cohort.MemberId, cohort.PrivateShaderPathId) as Shader;
                if (!shader || shader.name != cohort.ShaderName || !shader.isSupported)
                    throw new NotSupportedException("The private particle Shader is missing or unsupported on the current device.");
                return borrow;
            }
            catch
            {
                borrow.Dispose();
                throw;
            }
        }

        private static OriginalPreparedGraphCaptureLoadPlan CreateCore(OriginalPreparedGraphContentPlan source,
            IReadOnlyDictionary<ShaderConversionReport, IReadOnlyList<(int Vertex, int Fragment)>> cohorts,
            bool deriveFromStoredMaterials,
            CancellationToken cancellationToken, bool stockParticleStereo = false, bool nativeParticleTransparency = false,
            PreparedStableStockParticles stableParticles = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            cancellationToken.ThrowIfCancellationRequested();
            var original = source.Data;
            var reports = source.NativeOriginalReports;
            var consumerReports = reports.Where(report => source.Source.Shader(report).Archive == PreparedBundleArchiveKind.Consumer).ToArray();
            var sharedReports = reports.Where(report => source.Source.Shader(report).Archive == PreparedBundleArchiveKind.SharedOriginal).ToArray();
            var scope = (source.Source.ContentPlanIdentity as OriginalSelectedPrefabPreviewPlan)?.CaptureScope
                ?? PreviewOriginalCaptureScope.Read(source.Source.Graph);
            scope?.ValidateAddedShaders(source.Projections, reports);
            var derived = deriveFromStoredMaterials ? PreparedParticleForwardSelection.Read(source, scope, cancellationToken, nativeParticleTransparency) : null;
            if (derived != null) cohorts = derived.Requests;
            if (cohorts != null && cohorts.Count != 0)
                foreach (var request in cohorts)
                    if (request.Key == null || request.Value == null || !reports.Any(report => ReferenceEquals(report, request.Key))
                        || scope?.FindOmission(request.Key) == null)
                        throw new ArgumentException("Particle Shader cohort needs an exact retained report with an unused-capture proof.", nameof(cohorts));
            var consumer = PreviewCameraCaptureArtifact.Create(original.ConsumerBytes, consumerReports, false, scope, exposePairedCaptureInputs: true);
            cancellationToken.ThrowIfCancellationRequested();
            var shared = PreviewCameraCaptureArtifact.Create(original.SharedBytes, sharedReports, false, scope, exposePairedCaptureInputs: true);
            cancellationToken.ThrowIfCancellationRequested();
            var lineage = new List<OriginalPreparedGraphCaptureShaderLineage>();
            AddLineage(consumer, consumerReports);
            AddLineage(shared, sharedReports);
            List<PreparedParticleForwardCohort> carriers = null;
            if (cohorts != null && cohorts.Count != 0)
            {
                carriers = new List<PreparedParticleForwardCohort>(cohorts.Count);
                var omittedNames = scope.OmittedCaptureNames(reports);
                consumer = AddCohorts(original.ConsumerBytes, consumer, consumerReports, omittedNames);
                shared = AddCohorts(original.SharedBytes, shared, sharedReports, omittedNames);
            }
            if (stableParticles != null)
            {
                var omittedNames = scope?.OmittedCaptureNames(reports) ?? new HashSet<string>(StringComparer.Ordinal);
                consumer = stableParticles.Append(source, consumer, PreparedBundleArchiveKind.Consumer, omittedNames, cancellationToken);
                shared = stableParticles.Append(source, shared, PreparedBundleArchiveKind.SharedOriginal, omittedNames, cancellationToken);
            }
            var consumerRaw = OriginalContentArchive.Read(consumer.Snapshot, 256 * 1024 * 1024, 4096);
            var sharedRaw = OriginalContentArchive.Read(shared.Snapshot, 256 * 1024 * 1024, 4096, true);
            var members = original.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized,
                ActivationBindings = member.ActivationBindings,
                Bytes = (ulong)(member.Role == OriginalArchiveRole.Consumer ? consumerRaw : sharedRaw).Single(raw => raw.Name == member.Name).Bytes.Length,
                Objects = member.Objects == null ? null : new Dictionary<long, int>(member.Objects),
                Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            if (carriers != null)
                foreach (var carrier in carriers)
                    members.Single(member => member.Id == carrier.MemberId).Objects.Add(carrier.PrivateShaderPathId, (int)AssetClassID.Shader);
            var addedStableShaders = new HashSet<(string, long)>();
            if (stableParticles != null)
                foreach (var material in stableParticles.Materials)
                    if (material.HoldReason == null && addedStableShaders.Add((material.ShaderMemberId, material.PrivateShaderPathId)))
                        members.Single(member => member.Id == material.ShaderMemberId).Objects.Add(material.PrivateShaderPathId, (int)AssetClassID.Shader);
            return new OriginalPreparedGraphCaptureLoadPlan(source, new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot,
                members, consumer.Sha256, shared.Sha256, original.SharedPrefix, original.ConsumerPrefix,
                original.ConsumerMemberId, original.ContainerAddress, original.PrefabPathId, original.StreamReads, original.AssetEntries,
                original.PrefabCameraTargets),
                consumer, shared, lineage.ToArray(), carriers?.ToArray() ?? Array.Empty<PreparedParticleForwardCohort>(),
                derived?.Owners.ToArray() ?? Array.Empty<PreparedParticleForwardMaterial>(),
                stableParticles?.Materials.ToArray() ?? Array.Empty<PreparedStableStockParticleMaterial>());

            PreviewCameraCaptureArtifact AddCohorts(PreparationArchive input, PreviewCameraCaptureArtifact artifact,
                ShaderConversionReport[] archiveReports, HashSet<string> omittedNames)
            {
                var requests = archiveReports.Where(cohorts.ContainsKey)
                    .OrderBy(report => source.Source.Shader(report).MemberId, StringComparer.Ordinal)
                    .ThenBy(report => report.ShaderPathId).ToArray();
                if (requests.Length == 0) return artifact;
                var batch = new OriginalPrivateShaderProjection.ArchiveBatch(input);
                var observed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var report in requests)
                {
                    try
                    {
                        var identity = source.Source.Shader(report);
                        var projection = PreviewParticleForwardCohortArtifact.Prepare(input, scope.FindOmission(report),
                            cohorts[report], cancellationToken, batch, out int sourcePass, out var originalPairs, out var privatePairs,
                            stockParticleStereo, nativeParticleTransparency);
                        observed.Clear();
                        if (!PreviewOriginalCaptureScope.TryObserveNames(projection.PrivateTree, omittedNames, observed) || observed.Count != 0)
                            throw new NotSupportedException("A private particle Shader may observe an omitted named capture.");
                        if (!batch.TryCommit()) throw new InvalidDataException("Particle Shader additions exceed the expanded archive budget.");
                        carriers.Add(new PreparedParticleForwardCohort(identity.MemberId, report, projection.PrivateId,
                            projection.PrivateTree["m_Name"].AsString, sourcePass, originalPairs, privatePairs, stockParticleStereo, nativeParticleTransparency));
                    }
                    catch (Exception failure) when (derived != null && (failure is NotSupportedException || failure is InvalidDataException))
                    {
                        batch.Discard();
                        foreach (var owner in derived.Owners)
                            if (ReferenceEquals(owner.Report, report) && owner.HoldReason == null) owner.HoldReason = failure.Message;
                    }
                }
                return batch.CommittedCount == 0 ? artifact
                    : artifact.WithVerifiedShaderAdditions(batch.PublishIntoVerifiedDerivative(artifact.Archive, cancellationToken));
            }

            void AddLineage(PreviewCameraCaptureArtifact artifact, ShaderConversionReport[] archiveReports)
            {
                foreach (var pair in artifact.ShaderLineage)
                {
                    var report = archiveReports.Single(value => value.SerializedFile == pair.Key.Item1 && value.ShaderPathId == pair.Key.Item2);
                    var contracts = artifact.Contracts.Where(value => ReferenceEquals(value.Report, report)).ToArray();
                    var omission = artifact.Omissions.SingleOrDefault(value => ReferenceEquals(value.Report, report));
                    OriginalContentArchive.Require(contracts.Length != 0 || omission != null, "A changed capture carrier has no exact pass lineage.");
                    lineage.Add(new OriginalPreparedGraphCaptureShaderLineage(source.Source.Shader(report),
                        pair.Value.Item1, pair.Value.Item2, contracts, omission));
                }
            }
        }
    }
}
