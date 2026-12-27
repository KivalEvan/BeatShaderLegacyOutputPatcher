using System;
using System.Linq;
using System.Collections.Generic;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Explicit private pass-scheduling derivative of a verified controlled preview plan.</summary>
    public sealed class OriginalNativeSchedulingPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalNativeSchedulingPreviewPlan(OriginalContentPlanData data, PreviewNativeSchedulingArtifact consumer, PreviewNativeSchedulingArtifact shared)
        { Data = data; Consumer = consumer; Shared = shared; }
        /// <summary>Always false; private preview scheduling does not grant production admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Private consumer archive with the prepared native scheduling records.</summary>
        public PreviewNativeSchedulingArtifact Consumer { get; }
        /// <summary>Private shared archive paired with this consumer. Load both through the same dependency owner.</summary>
        public PreviewNativeSchedulingArtifact Shared { get; }
        /// <summary>Creates an owned scheduling derivative, optionally composing an already-audited capture derivative.</summary>
        /// <param name="source">Verified complete-consumer projected-shared source plan.</param>
        /// <param name="graph">Exact unchanged conversion graph that supplied the source.</param>
        /// <param name="selectedTrailReports">Exact reports selected by original None-mode native trail slots; unchanged original Shader companions remain allowed.</param>
        /// <param name="capture">Optional capture plan prepared from this source graph.</param>
        /// <returns>A distinct controlled plan with unchanged object identities, programs and source input contracts.</returns>
        public static OriginalNativeSchedulingPreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph,
            IEnumerable<ShaderConversionReport> selectedTrailReports, OriginalCameraCapturePreviewPlan capture = null)
            => Create(source, graph, selectedTrailReports, capture, Array.Empty<ShaderConversionReport>());

        /// <summary>Composes the unchanged None-mode trail route with a distinct Billboard body-and-trail scheduling route.</summary>
        /// <param name="source">Verified complete-consumer projected-shared source plan.</param>
        /// <param name="graph">Exact unchanged conversion graph that supplied the source.</param>
        /// <param name="selectedTrailReports">Reports selected by exact original None-mode active trail slots.</param>
        /// <param name="capture">Optional capture plan prepared from this source graph.</param>
        /// <param name="selectedBillboardBodyTrailReports">Reports selected from source Billboard body/trail Material slots.</param>
        /// <returns>A distinct private plan retaining exact source and receipt lineage for both independent owner kinds.</returns>
        public static OriginalNativeSchedulingPreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph,
            IEnumerable<ShaderConversionReport> selectedTrailReports, OriginalCameraCapturePreviewPlan capture,
            IEnumerable<ShaderConversionReport> selectedBillboardBodyTrailReports)
            => Create(source, graph, selectedTrailReports, capture, selectedBillboardBodyTrailReports, null);

        /// <summary>Composes exact per-renderer role/pass projections with the existing source-preserving scheduling plan.</summary>
        /// <remarks>Capture-owned reports retain their separate capture route. A capture-free projection must not be
        /// reclassified as an ordinary noncapture trail family; its report still identifies the original serialized passes.</remarks>
        public static OriginalNativeSchedulingPreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph,
            IEnumerable<ShaderConversionReport> selectedTrailReports, OriginalCameraCapturePreviewPlan capture,
            IEnumerable<ShaderConversionReport> selectedBillboardBodyTrailReports,
            IEnumerable<PreviewNativeParticleRoleRequest> particleRoles)
        {
            if (source == null || graph == null || selectedTrailReports == null || selectedBillboardBodyTrailReports == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.Data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes), "Scheduling graph differs from its verified source plan.");
            var data = capture?.Data ?? source.Data;
            if (capture != null)
                OriginalContentArchive.Require(capture.Consumer.OriginalSha256 == source.Data.ConsumerSha256 && capture.Shared.OriginalSha256 == source.Data.SharedSha256,
                    "Scheduling capture composition differs from its verified source plan.");
            // Removing an audited GrabPass can make a source multipass Shader appear
            // sole-pass. Its unchanged source report belongs to the capture owner.
            var captureReports = capture == null ? Array.Empty<ShaderConversionReport>()
                : capture.Consumer.Contracts.Concat(capture.Shared.Contracts).Select(contract => contract.Report)
                    .Concat(capture.Consumer.Omissions.Concat(capture.Shared.Omissions).Select(omission => omission.Report))
                    .Distinct().ToArray();
            var reports = selectedTrailReports.Where(report => !captureReports.Any(captured => ReferenceEquals(captured, report))).ToArray();
            string originalConsumerHash = PreviewCameraCaptureArtifact.Hash(data.ConsumerBytes);
            string originalSharedHash = PreviewCameraCaptureArtifact.Hash(data.SharedBytes);
            var consumerTrail = PreviewNativeSchedulingArtifact.Create(data.ConsumerBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)));
            var sharedTrail = PreviewNativeSchedulingArtifact.Create(data.SharedBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                    && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))));
            var bodyTrailReports = selectedBillboardBodyTrailReports.Where(report => !captureReports.Any(captured => ReferenceEquals(captured, report))).ToArray();
            var consumerBodyTrail = PreviewNativeSchedulingArtifact.CreateBillboardBodyAndTrail(consumerTrail.Snapshot,
                bodyTrailReports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)));
            var sharedBodyTrail = PreviewNativeSchedulingArtifact.CreateBillboardBodyAndTrail(sharedTrail.Snapshot,
                bodyTrailReports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                    && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))));
            var roles = (particleRoles ?? Array.Empty<PreviewNativeParticleRoleRequest>()).ToArray();
            var consumerRoles = PreviewNativeParticleRoleArtifact.Create(consumerBodyTrail.Snapshot,
                roles.Where(role => data.Members.Any(member => member.Name == role.Report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)), capture?.Consumer);
            var sharedRoles = PreviewNativeParticleRoleArtifact.Create(sharedBodyTrail.Snapshot,
                roles.Where(role => data.Members.Any(member => member.Name == role.Report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal)), capture?.Shared);
            var consumer = PreviewNativeSchedulingArtifact.Compose(consumerRoles.Snapshot, originalConsumerHash,
                consumerTrail.Receipts.Concat(consumerBodyTrail.Receipts), consumerRoles.ParticleRoles);
            var shared = PreviewNativeSchedulingArtifact.Compose(sharedRoles.Snapshot, originalSharedHash,
                sharedTrail.Receipts.Concat(sharedBodyTrail.Receipts), sharedRoles.ParticleRoles);
            var consumerRaw = OriginalContentArchive.Read(consumer.Snapshot, 256 * 1024 * 1024, 4096);
            var sharedRaw = OriginalContentArchive.Read(shared.Snapshot, 256 * 1024 * 1024, 4096, true);
            var members = data.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized,
                Bytes = (ulong)(member.Role == OriginalArchiveRole.Consumer ? consumerRaw : sharedRaw).Single(raw => raw.Name == member.Name).Bytes.Length,
                Objects = member.Objects == null ? null : member.Objects.Concat((member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Receipts
                    .Where(receipt => receipt.SerializedFile == member.Name).Select(receipt => new KeyValuePair<long, int>(receipt.DerivedShaderPathId, (int)AssetsTools.NET.Extra.AssetClassID.Shader)))
                    .Concat((member.Role == OriginalArchiveRole.Consumer ? consumer : shared).ParticleRoles.Where(receipt => receipt.Request.Report.SerializedFile == member.Name)
                        .Select(receipt => new KeyValuePair<long, int>(receipt.DerivedShaderPathId, (int)AssetsTools.NET.Extra.AssetClassID.Shader)))
                    .Distinct().ToDictionary(pair => pair.Key, pair => pair.Value), Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            return new OriginalNativeSchedulingPreviewPlan(new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot, members,
                consumer.Sha256, shared.Sha256, data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, data.StreamReads), consumer, shared);
        }
    }
}
