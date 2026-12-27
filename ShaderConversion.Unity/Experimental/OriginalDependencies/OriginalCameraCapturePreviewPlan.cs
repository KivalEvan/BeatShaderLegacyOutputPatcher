using System;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Distinct preview plan for owned capture-pass derivatives. Complete original-consumer preservation is not claimed.</summary>
    public sealed class OriginalCameraCapturePreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalCameraCapturePreviewPlan(OriginalContentPlanData data, PreviewCameraCaptureArtifact consumer, PreviewCameraCaptureArtifact shared)
        { Data = data; Consumer = consumer; Shared = shared; }
        /// <summary>Always false; current-camera preview never grants production admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Consumer derivative with auditable original and output hashes.</summary>
        public PreviewCameraCaptureArtifact Consumer { get; }
        /// <summary>Required shared projection derivative with auditable original and output hashes.</summary>
        public PreviewCameraCaptureArtifact Shared { get; }
        /// <summary>Creates a private derivative plan from an already verified shared-dependency plan and exact graph reports.</summary>
        /// <param name="source">Complete-consumer projected-shared plan, unchanged.</param>
        /// <param name="graph">Exact graph from which source was prepared; its report identities are checked against source artifacts.</param>
        /// <returns>A controlled preview-only plan retaining all identities, material and program bytes.</returns>
        /// <exception cref="System.IO.InvalidDataException">Source plan, derivative or graph member association disagrees.</exception>
        /// <exception cref="NotSupportedException">A capture has no supported current-camera service.</exception>
        public static OriginalCameraCapturePreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph)
            => Create(source, graph, false);

        /// <summary>Creates a private capture plan with optional metadata declarations for consumed native Material inputs.</summary>
        /// <param name="source">Verified complete-consumer projected-shared plan, unchanged.</param>
        /// <param name="graph">Exact graph from which source was prepared.</param>
        /// <param name="exposeNativeMaterialInputs">True adds only audited absent texture declarations with original dimensions on private capture Shader derivatives; it supplies no textures or providers.</param>
        /// <returns>A controlled preview plan with per-artifact appended-property audits.</returns>
        /// <exception cref="System.IO.InvalidDataException">Source identity, derivative preservation or input ownership disagrees.</exception>
        /// <exception cref="NotSupportedException">A capture has no supported current-camera service.</exception>
        public static OriginalCameraCapturePreviewPlan Create(OriginalSharedDependencyPreviewPlan source, OriginalUnadmittedShaderGraphResult graph,
            bool exposeNativeMaterialInputs)
        {
            if (source == null || graph == null) throw new ArgumentNullException();
            var data = source.Data;
            OriginalContentArchive.Require(data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "Capture preview graph differs from the verified source plan.");
            var reports = graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray();
            var original2021Scope = PreviewOriginalCaptureScope.Read(graph);
            var consumer = PreviewCameraCaptureArtifact.Create(data.ConsumerBytes, reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.Consumer)), exposeNativeMaterialInputs, original2021Scope);
            var shared = PreviewCameraCaptureArtifact.Create(data.SharedBytes, reports.Where(report => data.Members.Any(member => member.Name == report.SerializedFile && member.Role == OriginalArchiveRole.SharedOriginal
                && member.Serialized && member.Objects.ContainsKey(report.ShaderPathId))), exposeNativeMaterialInputs, original2021Scope);
            var consumerRaw = OriginalContentArchive.Read(consumer.Snapshot, 256 * 1024 * 1024, 4096);
            var sharedRaw = OriginalContentArchive.Read(shared.Snapshot, 256 * 1024 * 1024, 4096, true);
            var members = data.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized,
                Bytes = (ulong)(member.Role == OriginalArchiveRole.Consumer ? consumerRaw : sharedRaw).Single(raw => raw.Name == member.Name).Bytes.Length,
                Objects = member.Objects == null ? null : new System.Collections.Generic.Dictionary<long, int>(member.Objects),
                Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            return new OriginalCameraCapturePreviewPlan(new OriginalContentPlanData(consumer.Snapshot, shared.Snapshot, members,
                consumer.Sha256, shared.Sha256, data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, data.StreamReads), consumer, shared);
        }
    }
}
