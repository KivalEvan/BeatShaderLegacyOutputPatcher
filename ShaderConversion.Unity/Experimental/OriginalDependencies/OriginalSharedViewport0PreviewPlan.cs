using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Explicit hidden-shared-viewport0 derivative of an already verified controlled preview plan.</summary>
    /// <remarks>Original graph/report contracts and earlier capture, scheduling and identity receipts remain separate and unchanged.</remarks>
    public sealed class OriginalSharedViewport0PreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalSharedViewport0PreviewPlan(OriginalContentPlanData data,
            PreviewSharedViewport0Artifact consumer, PreviewSharedViewport0Artifact shared)
        { Data = data; Consumer = consumer; Shared = shared; }
        /// <summary>Always false; this diagnostic derivative grants no production admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Consumer archive and exact private Shader receipts.</summary>
        public PreviewSharedViewport0Artifact Consumer { get; }
        /// <summary>Projected shared archive and exact private Shader receipts.</summary>
        public PreviewSharedViewport0Artifact Shared { get; }

        /// <summary>Adds proved private shared-viewport0 Shaders after existing audited preview derivatives.</summary>
        /// <param name="source">Verified complete-consumer and projected-shared source plan.</param>
        /// <param name="graph">Exact unchanged graph supplying source and conversion reports.</param>
        /// <param name="selectedReports">Exact original report instances selected from the source prefab Material graph.</param>
        /// <param name="capture">Optional already-audited capture derivative.</param>
        /// <param name="scheduling">Optional already-audited scheduling derivative composed after capture.</param>
        /// <param name="identity">Optional already-audited identity derivative composed after scheduling.</param>
        /// <param name="variants">Optional audited equivalent-variant derivative composed after identity.</param>
        /// <param name="depth">Optional audited depth derivative for separate source Shaders.</param>
        /// <param name="bloom">Optional audited bloom-property predecessor for separate source Shaders.</param>
        /// <param name="named">Optional audited named-global predecessor for separate source Shaders.</param>
        /// <returns>A distinct controlled lease plan. Original objects, pass tags and source Materials remain unchanged.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, report identity, composition or preservation checks disagree.</exception>
        public static OriginalSharedViewport0PreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, OriginalCameraCapturePreviewPlan capture = null,
            OriginalNativeSchedulingPreviewPlan scheduling = null, OriginalSubshaderIdentityPreviewPlan identity = null, OriginalNativeVariantSelectionPreviewPlan variants = null, OriginalNativeDepthPropertyPreviewPlan depth = null, OriginalVertexBloomPropertyPreviewPlan bloom = null, OriginalNamedGlobalTexturePropertyPreviewPlan named = null)
        {
            if (source == null || graph == null || selectedReports == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.Data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "Shared viewport0 graph differs from its verified source plan.");
            if (capture != null)
                OriginalContentArchive.Require(capture.Consumer.OriginalSha256 == source.Data.ConsumerSha256 && capture.Shared.OriginalSha256 == source.Data.SharedSha256,
                    "Shared viewport0 capture belongs to another source plan.");
            if (scheduling != null)
                OriginalContentArchive.Require(scheduling.Consumer.OriginalSha256 == (capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && scheduling.Shared.OriginalSha256 == (capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 scheduling belongs to another input plan.");
            if (identity != null)
                OriginalContentArchive.Require(identity.Consumer.OriginalSha256 == (scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && identity.Shared.OriginalSha256 == (scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 identity derivative belongs to another input plan.");
            if (variants != null)
                OriginalContentArchive.Require(variants.Consumer.OriginalSha256 == (identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && variants.Shared.OriginalSha256 == (identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 variants belong to another input plan.");
            if (depth != null)
                OriginalContentArchive.Require(depth.Consumer.OriginalSha256 == (variants?.Consumer.Sha256 ?? identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && depth.Shared.OriginalSha256 == (variants?.Shared.Sha256 ?? identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 depth predecessor belongs to another input plan.");
            if (bloom != null)
                OriginalContentArchive.Require(bloom.Consumer.OriginalSha256 == (depth?.Consumer.Sha256 ?? variants?.Consumer.Sha256 ?? identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && bloom.Shared.OriginalSha256 == (depth?.Shared.Sha256 ?? variants?.Shared.Sha256 ?? identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 bloom predecessor belongs to another input plan.");
            if (named != null)
                OriginalContentArchive.Require(named.Consumer.OriginalSha256 == (bloom?.Consumer.Sha256 ?? depth?.Consumer.Sha256 ?? variants?.Consumer.Sha256 ?? identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && named.Shared.OriginalSha256 == (bloom?.Shared.Sha256 ?? depth?.Shared.Sha256 ?? variants?.Shared.Sha256 ?? identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Shared viewport0 predecessor belongs to another input plan.");
            var data = named?.Data ?? bloom?.Data ?? depth?.Data ?? variants?.Data ?? identity?.Data ?? scheduling?.Data ?? capture?.Data ?? source.Data;
            var reports = selectedReports.ToArray();
            OriginalContentArchive.Require(reports.All(report => report != null && graph.Shaders.Any(shader => ReferenceEquals(shader.Report, report))),
                "Shared viewport0 reports are not the exact selected source graph instances.");
            reports = reports.Where(report => !PreviewCameraCaptureArtifact.DeclaresCapture(report)).ToArray();
            var consumer = PreviewSharedViewport0Artifact.Create(data.ConsumerBytes, graph.ConsumerArtifactBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)));
            var shared = PreviewSharedViewport0Artifact.Create(data.SharedBytes, graph.SharedArtifactBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                    && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))));
            OriginalContentArchive.Require(consumer.OriginalSha256 == data.ConsumerSha256 && shared.OriginalSha256 == data.SharedSha256,
                "Shared viewport0 composition differs from its current verified plan.");
            if (consumer.Receipts.Count == 0 && shared.Receipts.Count == 0)
                return new OriginalSharedViewport0PreviewPlan(data, consumer, shared);
            var consumerRaw = OriginalContentArchive.Read(consumer.Snapshot, 256 * 1024 * 1024, 4096);
            var sharedRaw = OriginalContentArchive.Read(shared.Snapshot, 256 * 1024 * 1024, 4096, true);
            var members = data.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized,
                Bytes = (ulong)(member.Role == OriginalArchiveRole.Consumer ? consumerRaw : sharedRaw).Single(raw => raw.Name == member.Name).Bytes.Length,
                Objects = member.Objects == null ? null : member.Objects.Concat((member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Receipts
                    .Where(receipt => receipt.SerializedFile == member.Name).Select(receipt => new KeyValuePair<long, int>(receipt.DerivedShaderPathId,
                        (int)AssetsTools.NET.Extra.AssetClassID.Shader))).ToDictionary(pair => pair.Key, pair => pair.Value),
                Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            return new OriginalSharedViewport0PreviewPlan(new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot, members,
                consumer.Sha256, shared.Sha256, data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId,
                data.ContainerAddress, data.PrefabPathId, data.StreamReads), consumer, shared);
        }
    }
}
