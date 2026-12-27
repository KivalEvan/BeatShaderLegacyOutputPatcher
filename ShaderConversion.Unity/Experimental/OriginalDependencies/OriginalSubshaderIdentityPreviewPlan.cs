using System;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Private SubShader identity metadata composed after existing audited capture and native scheduling derivatives.</summary>
    public sealed class OriginalSubshaderIdentityPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        internal readonly OriginalContentPlanData SourceData;
        internal readonly ShaderConversionReport[] Reports;
        private OriginalSubshaderIdentityPreviewPlan(OriginalContentPlanData data, PreviewSubshaderIdentityArtifact consumer, PreviewSubshaderIdentityArtifact shared,
            OriginalContentPlanData sourceData, ShaderConversionReport[] reports, bool tagOnly)
        { Data = data; Consumer = consumer; Shared = shared; SourceData = sourceData; Reports = reports; IsTagOnly = tagOnly; }
        /// <summary>True only when no capture or scheduling derivative preceded these identity tags.</summary>
        public bool IsTagOnly { get; }
        /// <summary>Exact original container address retained by this composed pair.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Original consumer serialized member names; copies differing only in tags share these native identities.</summary>
        public System.Collections.Generic.IReadOnlyList<string> ConsumerMemberNames => Array.AsReadOnly(Data.Members
            .Where(member => member.Role == OriginalArchiveRole.Consumer && member.Serialized).Select(member => member.Name).ToArray());
        /// <summary>Always false; identifying a native SubShader grants no production admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Consumer archive copy and exact reversible identity lineage.</summary>
        public PreviewSubshaderIdentityArtifact Consumer { get; }
        /// <summary>Projected shared archive copy and exact reversible identity lineage.</summary>
        public PreviewSubshaderIdentityArtifact Shared { get; }
        /// <summary>Creates a tag-only identity derivative retaining the existing verified plan's objects, programs and input policies.</summary>
        /// <param name="source">Verified source graph plan.</param>
        /// <param name="graph">Exact graph that supplied source.</param>
        /// <param name="capture">Optional already-audited capture plan for this source graph.</param>
        /// <param name="scheduling">Optional already-audited scheduling plan composed after capture, if present.</param>
        /// <returns>A distinct controlled plan. Active primary identity remains a native registration obligation.</returns>
        /// <exception cref="System.IO.InvalidDataException">A composition or source hash differs.</exception>
        public static OriginalSubshaderIdentityPreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph,
            OriginalCameraCapturePreviewPlan capture = null, OriginalNativeSchedulingPreviewPlan scheduling = null)
        {
            if (source == null || graph == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.Data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "SubShader identity graph differs from its verified source plan.");
            var data = scheduling?.Data ?? capture?.Data ?? source.Data;
            var reports = graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray();
            var consumer = PreviewSubshaderIdentityArtifact.Create(source.Data.ConsumerBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)),
                capture?.Consumer, scheduling?.Consumer);
            var shared = PreviewSubshaderIdentityArtifact.Create(source.Data.SharedBytes,
                reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                    && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))), capture?.Shared, scheduling?.Shared);
            OriginalContentArchive.Require(consumer.OriginalSha256 == data.ConsumerSha256 && shared.OriginalSha256 == data.SharedSha256,
                "SubShader identity composition differs from its verified current plan.");
            if (consumer.Receipts.Count == 0 && shared.Receipts.Count == 0)
                return new OriginalSubshaderIdentityPreviewPlan(data, consumer, shared, source.Data, reports, capture == null && scheduling == null);
            var consumerRaw = OriginalContentArchive.Read(consumer.Snapshot, 256 * 1024 * 1024, 4096);
            var sharedRaw = OriginalContentArchive.Read(shared.Snapshot, 256 * 1024 * 1024, 4096, true);
            var members = data.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized,
                Bytes = (ulong)(member.Role == OriginalArchiveRole.Consumer ? consumerRaw : sharedRaw).Single(raw => raw.Name == member.Name).Bytes.Length,
                Objects = member.Objects == null ? null : new System.Collections.Generic.Dictionary<long, int>(member.Objects),
                Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            return new OriginalSubshaderIdentityPreviewPlan(new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot, members,
                consumer.Sha256, shared.Sha256, data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, data.StreamReads), consumer, shared, source.Data, reports, capture == null && scheduling == null);
        }
    }
}
