using System;
using System.Collections.Generic;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Immutable graph snapshot explicitly selected for controlled development preview of original assets.</summary>
    /// <remarks>This separate opt-in permits caller-owned preview clones and exact-identity registration with an explicitly
    /// configured preview runtime. It does not admit production loading, certify dependency execution, fulfill Shader runtime
    /// requirements or qualify visual/stereo correctness. Source objects remain borrowed until the lease is released.</remarks>
    public sealed class OriginalGraphPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalGraphPreviewPlan(OriginalContentPlanData data) { Data = data; }

        /// <summary>Always false. Controlled preview is not production runtime admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>SHA-256 of the private consumer artifact snapshot.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the private shared artifact snapshot.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Exact owning serialized consumer member key.</summary>
        public string ConsumerMemberId => Data.ConsumerMemberId;
        /// <summary>Exact unchanged original m_Container key.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Original local GameObject ID selected through the owning container.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Serialized member keys in dependency-first native load order.</summary>
        public IReadOnlyList<string> LoadOrder => Data.LoadOrder;
        /// <summary>Complete snapshot membership, including retained resource streams.</summary>
        public int MemberCount => Data.Members.Length;
        /// <summary>Shared archive mount prefix, or null when no shared archive is mounted and no explicit prefix was supplied.</summary>
        public string SharedMountPrefix => Data.SharedPrefix;
        /// <summary>Consumer archive mount prefix, checked against every available stream-address receipt.</summary>
        public string ConsumerMountPrefix => Data.ConsumerPrefix;

        /// <summary>Verifies and snapshots the complete graph artifacts for an explicitly controlled preview.</summary>
        /// <param name="graph">Complete, unedited ConvertUnadmitted result with preservation and dependency receipts.</param>
        /// <param name="consumerMemberId">Exact owning consumer member key.</param>
        /// <param name="containerAddress">Exact original container address selecting a local GameObject.</param>
        /// <param name="limits">Positive bounded inspection limits; null uses the established load-plan defaults.</param>
        /// <param name="sharedMountPrefix">Optional exact safe relative backend mount contract for a shared archive without binding receipts.</param>
        /// <param name="consumerMountPrefix">Optional exact safe relative backend mount contract for a consumer archive without stream receipts.</param>
        /// <returns>An independent immutable snapshot; no native handles are allocated.</returns>
        /// <remarks>Uses the same complete artifact, pointer, stream, original container and dependency verification as the
        /// load-only qualification plan. A rejected required Shader, unsupported topology or incomplete receipt still rejects.
        /// Creating this opt-in plan changes no result admission flags and never makes runtime requirements optional.</remarks>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">An inspection budget is not positive.</exception>
        /// <exception cref="System.IO.InvalidDataException">Artifact bytes, identity, receipts or container selection disagree.</exception>
        /// <exception cref="NotSupportedException">Topology or mount-prefix receipts are unsupported.</exception>
        public static OriginalGraphPreviewPlan Create(OriginalUnadmittedShaderGraphResult graph, string consumerMemberId,
            string containerAddress, OriginalContentPlanLimits limits = null,
            string sharedMountPrefix = null, string consumerMountPrefix = null)
        {
            if (graph == null || consumerMemberId == null || containerAddress == null) throw new ArgumentNullException();
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            return new OriginalGraphPreviewPlan(Verify(graph, consumerMemberId, containerAddress, budgets, sharedMountPrefix, consumerMountPrefix));
        }

        internal static OriginalContentPlanData Verify(OriginalUnadmittedShaderGraphResult graph, string consumerMemberId,
            string containerAddress, OriginalContentPlanLimits budgets, string sharedMountPrefix, string consumerMountPrefix, int anchorClass = 1)
        {
            OriginalContentArchive.Require(graph.HasArtifacts && graph.SelectedClosureComplete && !graph.RuntimeAdmissionAllowed
                && graph.Diagnostics != null && graph.Diagnostics.Count == 0 && graph.Members != null && graph.Externals != null
                && graph.Streams != null && graph.Shaders != null && graph.Pointers != null,
                "Only complete offline unadmitted graph artifacts can form a controlled-preview plan.");
            var validation = new OriginalGraphLoadQualificationValidation(graph.Shaders, graph.Pointers);
            return OriginalContentLoadPlan.Verify(graph.ConsumerArtifactBytes, graph.SharedArtifactBytes,
                graph.ConsumerArtifactSha256, graph.SharedArtifactSha256, graph.Members, graph.Externals, graph.Streams,
                consumerMemberId, containerAddress, budgets, validation, sharedMountPrefix, consumerMountPrefix, anchorClass);
        }
    }
}
