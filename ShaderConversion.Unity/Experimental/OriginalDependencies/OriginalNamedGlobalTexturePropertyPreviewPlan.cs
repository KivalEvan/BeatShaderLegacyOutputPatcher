using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Explicit hidden-named-global-texture-property derivative of an already verified controlled preview plan.</summary>
    /// <remarks>Original graph/report contracts and earlier capture, scheduling and identity receipts remain separate and unchanged.</remarks>
    public sealed class OriginalNamedGlobalTexturePropertyPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalNamedGlobalTexturePropertyPreviewPlan(OriginalContentPlanData data,
            PreviewNamedGlobalTexturePropertyArtifact consumer, PreviewNamedGlobalTexturePropertyArtifact shared)
        { Data = data; Consumer = consumer; Shared = shared; }
        /// <summary>Always false; this diagnostic derivative grants no production admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Consumer archive and exact private Shader receipts.</summary>
        public PreviewNamedGlobalTexturePropertyArtifact Consumer { get; }
        /// <summary>Projected shared archive and exact private Shader receipts.</summary>
        public PreviewNamedGlobalTexturePropertyArtifact Shared { get; }

        /// <summary>Adds proved private named-global-texture properties after existing audited preview derivatives.</summary>
        /// <param name="source">Verified complete-consumer and projected-shared source plan.</param>
        /// <param name="graph">Exact unchanged graph supplying source and conversion reports.</param>
        /// <param name="selectedReports">Exact original report instances selected from the source prefab Material graph.</param>
        /// <param name="capture">Optional already-audited capture derivative.</param>
        /// <param name="scheduling">Optional already-audited scheduling derivative composed after capture.</param>
        /// <param name="identity">Optional already-audited identity derivative composed after scheduling.</param>
        /// <param name="variants">Optional audited equivalent-variant derivative composed after identity.</param>
        /// <param name="depth">Optional audited depth derivative for separate source Shaders.</param>
        /// <param name="bloom">Optional audited bloom-property predecessor for separate source Shaders.</param>
        /// <returns>A distinct controlled lease plan. No pass tag, program or source Material is changed.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, report identity, composition or preservation checks disagree.</exception>
        public static OriginalNamedGlobalTexturePropertyPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, OriginalCameraCapturePreviewPlan capture = null,
            OriginalNativeSchedulingPreviewPlan scheduling = null, OriginalSubshaderIdentityPreviewPlan identity = null, OriginalNativeVariantSelectionPreviewPlan variants = null, OriginalNativeDepthPropertyPreviewPlan depth = null, OriginalVertexBloomPropertyPreviewPlan bloom = null)
            => CreateCore(source, graph, selectedReports, false, capture, scheduling, identity, variants, depth, bloom);

        /// <summary>Explicitly composes certified optional AudioLink properties into the same owned graph lease.</summary>
        public static OriginalNamedGlobalTexturePropertyPreviewPlan CreateWithOptionalAudio(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            OriginalCameraCapturePreviewPlan capture = null, OriginalNativeSchedulingPreviewPlan scheduling = null,
            OriginalSubshaderIdentityPreviewPlan identity = null, OriginalNativeVariantSelectionPreviewPlan variants = null,
            OriginalNativeDepthPropertyPreviewPlan depth = null, OriginalVertexBloomPropertyPreviewPlan bloom = null)
            => CreateCore(source, graph, selectedReports, true, capture, scheduling, identity, variants, depth, bloom);

        private static OriginalNamedGlobalTexturePropertyPreviewPlan CreateCore(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, bool includeOptionalAudio,
            OriginalCameraCapturePreviewPlan capture, OriginalNativeSchedulingPreviewPlan scheduling,
            OriginalSubshaderIdentityPreviewPlan identity, OriginalNativeVariantSelectionPreviewPlan variants,
            OriginalNativeDepthPropertyPreviewPlan depth, OriginalVertexBloomPropertyPreviewPlan bloom)
        {
            if (source == null || graph == null || selectedReports == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.Data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "Named global property graph differs from its verified source plan.");
            if (capture != null)
                OriginalContentArchive.Require(capture.Consumer.OriginalSha256 == source.Data.ConsumerSha256 && capture.Shared.OriginalSha256 == source.Data.SharedSha256,
                    "Named global property capture belongs to another source plan.");
            if (scheduling != null)
                OriginalContentArchive.Require(scheduling.Consumer.OriginalSha256 == (capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && scheduling.Shared.OriginalSha256 == (capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Named global property scheduling belongs to another input plan.");
            if (identity != null)
                OriginalContentArchive.Require(identity.Consumer.OriginalSha256 == (scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && identity.Shared.OriginalSha256 == (scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Named global property identity derivative belongs to another input plan.");
            if (variants != null)
                OriginalContentArchive.Require(variants.Consumer.OriginalSha256 == (identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && variants.Shared.OriginalSha256 == (identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Named global property variants belong to another input plan.");
            if (depth != null)
                OriginalContentArchive.Require(depth.Consumer.OriginalSha256 == (variants?.Consumer.Sha256 ?? identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && depth.Shared.OriginalSha256 == (variants?.Shared.Sha256 ?? identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Named global property depth predecessor belongs to another input plan.");
            if (bloom != null)
                OriginalContentArchive.Require(bloom.Consumer.OriginalSha256 == (depth?.Consumer.Sha256 ?? variants?.Consumer.Sha256 ?? identity?.Consumer.Sha256 ?? scheduling?.Consumer.Sha256 ?? capture?.Consumer.Sha256 ?? source.Data.ConsumerSha256)
                    && bloom.Shared.OriginalSha256 == (depth?.Shared.Sha256 ?? variants?.Shared.Sha256 ?? identity?.Shared.Sha256 ?? scheduling?.Shared.Sha256 ?? capture?.Shared.Sha256 ?? source.Data.SharedSha256),
                    "Named global property bloom predecessor belongs to another input plan.");
            var data = bloom?.Data ?? depth?.Data ?? variants?.Data ?? identity?.Data ?? scheduling?.Data ?? capture?.Data ?? source.Data;
            var reports = selectedReports.ToArray();
            OriginalContentArchive.Require(reports.All(report => report != null && graph.Shaders.Any(shader => ReferenceEquals(shader.Report, report))),
                "Named global property reports are not the exact selected source graph instances.");
            reports = reports.Where(report => !PreviewCameraCaptureArtifact.DeclaresCapture(report)).ToArray();
            var consumer = PreviewNamedGlobalTexturePropertyArtifact.Create(data.ConsumerBytes, graph.ConsumerArtifactBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)), includeOptionalAudio);
            var shared = PreviewNamedGlobalTexturePropertyArtifact.Create(data.SharedBytes, graph.SharedArtifactBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                    && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))), includeOptionalAudio);
            OriginalContentArchive.Require(consumer.OriginalSha256 == data.ConsumerSha256 && shared.OriginalSha256 == data.SharedSha256,
                "Named global property composition differs from its current verified plan.");
            if (consumer.Receipts.Count == 0 && shared.Receipts.Count == 0)
                return new OriginalNamedGlobalTexturePropertyPreviewPlan(data, consumer, shared);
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
            return new OriginalNamedGlobalTexturePropertyPreviewPlan(new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot, members,
                consumer.Sha256, shared.Sha256, data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId,
                data.ContainerAddress, data.PrefabPathId, data.StreamReads), consumer, shared);
        }
    }
}
