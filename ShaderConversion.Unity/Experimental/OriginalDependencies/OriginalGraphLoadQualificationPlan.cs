using System;
using System.Collections.Generic;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Immutable experimental LOAD-ONLY snapshot of a complete offline, unadmitted original Shader graph.</summary>
    /// <remarks>This distinct type is not an ordinary pair plan or a renderer certificate. It does not permit rendering,
    /// spawning, registration, dependency execution, font/script recovery or whole-asset recovery. A caller needs a separate
    /// live-run release before BeginQualificationLoad. Creation performs managed inspection only and allocates no native handles.
    /// Keep graph bytes, receipts and limits stable during Create. Concurrent calls with stable inputs are independent.</remarks>
    public sealed class OriginalGraphLoadQualificationPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalGraphLoadQualificationPlan(OriginalContentPlanData data) { Data = data; }

        /// <summary>SHA-256 of the independent private consumer artifact snapshot.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the independent private shared artifact snapshot.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Exact owning serialized consumer member key.</summary>
        public string ConsumerMemberId => Data.ConsumerMemberId;
        /// <summary>Exact original m_Container key selected during creation.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Signed original local GameObject ID derived from the owning container, not a caller-supplied ID.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Serialized member keys in dependency-first order. Opaque members are retained but never loaded as content files.</summary>
        public IReadOnlyList<string> LoadOrder => Data.LoadOrder;
        /// <summary>Complete snapshot member count, including streams and opaque members.</summary>
        public int MemberCount => Data.Members.Length;
        /// <summary>Shared mount prefix, or null when no shared archive is mounted and no explicit prefix was supplied.</summary>
        public string SharedMountPrefix => Data.SharedPrefix;
        /// <summary>Consumer mount prefix derived from exact storage receipts, independent of the lease's fresh namespace.</summary>
        public string ConsumerMountPrefix => Data.ConsumerPrefix;
        /// <summary>Returns an owning file's dependency keys in its unchanged one-based external-table order.</summary>
        /// <exception cref="ArgumentException">The member key is not a serialized member in this snapshot.</exception>
        public IReadOnlyList<string> GetDependencyMemberIds(string memberId) => Data.GetDependencyMemberIds(memberId);

        /// <summary>Snapshots and verifies complete graph artifacts for bounded LOAD-ONLY observation, never renderer admission.</summary>
        /// <param name="graph">Actual complete ConvertUnadmitted result. Rejected, incomplete or edited artifact evidence is refused.</param>
        /// <param name="consumerMemberId">Exact owning consumer member key.</param>
        /// <param name="containerAddress">Exact m_Container address whose unchanged local target is an original GameObject.</param>
        /// <param name="limits">Positive managed inspection budgets, copied once. Null uses existing pair-plan defaults.</param>
        /// <returns>A distinct plan holding independent private snapshots, not the caller's mutable buffers or reports.</returns>
        /// <remarks>Does not change RuntimeAdmissionAllowed, certify source history, fulfill SupportContract or execute dependencies.
        /// Unsupported reference topology fails before staging. Shared files must have no external dependencies or nonempty streams.
        /// Native loading, object wrappers and cleanup remain unqualified until a separately released live observation.</remarks>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource budget is not positive.</exception>
        /// <exception cref="System.IO.InvalidDataException">Artifacts, required reports, identities, receipts, references or container selection disagree.</exception>
        /// <exception cref="NotSupportedException">Unsupported topology or missing mount-prefix receipts.</exception>
        /// <exception cref="OverflowException">An inspected size, offset or count exceeds the supported managed range.</exception>
        public static OriginalGraphLoadQualificationPlan Create(OriginalUnadmittedShaderGraphResult graph, string consumerMemberId,
            string containerAddress, OriginalContentPlanLimits limits = null)
        {
            if (graph == null || consumerMemberId == null || containerAddress == null) throw new ArgumentNullException();
            var o = OriginalContentLoadPlan.SnapshotLimits(limits);
            OriginalContentArchive.Require(graph.HasArtifacts && graph.SelectedClosureComplete && !graph.RuntimeAdmissionAllowed &&
                graph.Diagnostics != null && graph.Diagnostics.Count == 0 && graph.Members != null && graph.Externals != null &&
                graph.Streams != null && graph.Shaders != null && graph.Pointers != null,
                "Only complete offline unadmitted graph artifacts with all receipts can form a qualification plan.");
            var validation = new OriginalGraphLoadQualificationValidation(graph.Shaders, graph.Pointers);
            return new OriginalGraphLoadQualificationPlan(OriginalContentLoadPlan.Verify(graph.ConsumerArtifactBytes, graph.SharedArtifactBytes,
                graph.ConsumerArtifactSha256, graph.SharedArtifactSha256, graph.Members, graph.Externals, graph.Streams,
                consumerMemberId, containerAddress, o, validation));
        }
    }
}
