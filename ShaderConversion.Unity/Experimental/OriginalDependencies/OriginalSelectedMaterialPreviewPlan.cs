using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>A resolved Material root that requires an unsupported serialized object class.</summary>
    public sealed class OriginalMaterialClosureHold
    {
        internal OriginalMaterialClosureHold(string address, string memberId, long pathId, int classId)
        {
            Address = address; MemberId = memberId; PathId = pathId; ClassId = classId;
        }
        /// <summary>Exact authored Material address.</summary>
        public string Address { get; }
        /// <summary>Exact member of the unsupported object.</summary>
        public string MemberId { get; }
        /// <summary>Exact PathID of the unsupported object.</summary>
        public long PathId { get; }
        /// <summary>Actual class of the unsupported object.</summary>
        public int ClassId { get; }
        /// <summary>First unsupported object reached in verified pointer order.</summary>
        public string Reason => Describe(MemberId, PathId, ClassId);

        internal static string Describe(string memberId, long pathId, int classId)
            => "Material closure reaches unsupported object class " + classId + " at " + memberId + "/" + pathId + ".";
    }

    /// <summary>One Material-only projection and its individually held roots, in ordinal address order.</summary>
    public sealed class OriginalMaterialClosurePartition
    {
        internal OriginalMaterialClosurePartition(OriginalSelectedMaterialPreviewPlan plan,
            string[] selectedAddresses, OriginalMaterialClosureHold[] holds)
        {
            Plan = plan; SelectedAddresses = Array.AsReadOnly(selectedAddresses); Holds = Array.AsReadOnly(holds);
        }
        /// <summary>The union of accepted closures, or null when every requested root is held.</summary>
        public OriginalSelectedMaterialPreviewPlan Plan { get; }
        /// <summary>The resolved authored addresses retained by the projection.</summary>
        public IReadOnlyList<string> SelectedAddresses { get; }
        /// <summary>The individually held roots. No part of a held root is projected solely on its behalf.</summary>
        public IReadOnlyList<OriginalMaterialClosureHold> Holds { get; }
    }

    /// <summary>Controlled ContentFile projection of exact local Material roots and their verified dependencies.</summary>
    /// <remarks>The authored archives and typed address/path identities are unchanged. The private load derivative
    /// excludes unselected native objects. Mutable textures, renderer roots and unsupported Shader services are
    /// rejected. This is a load capability only. Callers still qualify input delivery and prepared draw execution.</remarks>
    public sealed class OriginalSelectedMaterialPreviewPlan
    {
        private readonly OriginalSelectedPrefabPreviewPlan projection;
        internal OriginalContentPlanData Data => projection.Data;

        private OriginalSelectedMaterialPreviewPlan(OriginalSelectedPrefabPreviewPlan projection)
        {
            this.projection = projection;
        }

        /// <summary>SHA-256 of the exact consumer derivative owned by this plan.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the exact shared derivative owned by this plan.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Byte-exact retained object and type receipts, grouped by serialized file.</summary>
        public IReadOnlyList<OriginalSelectedContentMemberProjection> Members => projection.Members;
        /// <summary>Copies the verified consumer derivative without exposing the private load snapshot.</summary>
        public byte[] CopyConsumerArtifactBytes() => projection.CopyConsumerArtifactBytes();
        /// <summary>Copies the verified shared derivative without exposing the private load snapshot.</summary>
        public byte[] CopySharedArtifactBytes() => projection.CopySharedArtifactBytes();

        /// <summary>Projects a verified set of typed Material roots and scans both complete load outputs for native GrabPass.</summary>
        public static OriginalSelectedMaterialPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog,
            IEnumerable<string> materialAddresses, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
            => Prepare(source, graph, catalog, materialAddresses, limits, false, cancellationToken).Plan;

        /// <summary>Holds roots with unsupported object classes, then projects and scans the remaining union once.</summary>
        /// <remarks>Every request must resolve in the source's exact catalog. Source, schema, pointer, report,
        /// projection and whole-output native scan failures remain fatal. This does not supply inputs or execution.</remarks>
        public static OriginalMaterialClosurePartition CreatePartitioned(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog,
            IEnumerable<string> materialAddresses, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
            => Prepare(source, graph, catalog, materialAddresses, limits, true, cancellationToken);

        private static OriginalMaterialClosurePartition Prepare(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog,
            IEnumerable<string> materialAddresses, OriginalContentPlanLimits limits, bool partition,
            CancellationToken cancellationToken)
        {
            if (source == null || graph == null || catalog == null || materialAddresses == null)
                throw new ArgumentNullException();
            if (source.PrefabPathId != 0 || !catalog.Owns(source.Data))
                throw new ArgumentException("Use a Material-anchored source and its exact typed catalog.");
            cancellationToken.ThrowIfCancellationRequested();
            OriginalContentArchive.Require(source.ConsumerSha256 == graph.ConsumerArtifactSha256
                && source.OriginalFullSharedSha256 == graph.SharedArtifactSha256, "Material closure source and graph differ.");
            var addresses = materialAddresses.Distinct(StringComparer.Ordinal).OrderBy(address => address, StringComparer.Ordinal).ToArray();
            if (addresses.Length == 0 || addresses.Any(string.IsNullOrEmpty))
                throw new ArgumentException("Supply at least one exact authored Material address.", nameof(materialAddresses));

            var members = source.Data.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var edges = graph.Pointers.ToLookup(edge => (edge.SourceMemberId, edge.OwnerPathId));
            var shaders = graph.Shaders.Where(shader => shader.Report != null)
                .ToDictionary(shader => (shader.MemberId, shader.PathId));
            var entries = new OriginalContentAssetCatalog.Entry[addresses.Length];
            for (int i = 0; i < addresses.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!catalog.TryGetEntry(addresses[i], OriginalContentAssetKind.Material, out var entry)
                    || entry.Status != OriginalContentAssetStatus.Resolved)
                    throw new NotSupportedException("No exact local Material resolved for [" + addresses[i] + "].");
                entries[i] = entry;
            }
            IReadOnlyList<OriginalContentAssetCatalog.Entry> selected;
            string[] selectedAddresses;
            OriginalMaterialClosureHold[] holds;
            var reports = new List<ShaderConversionReport>();
            var rootReports = partition ? new List<ShaderConversionReport>() : reports;
            var seen = new HashSet<(string Member, long Path)>();
            var pending = new Queue<(string Member, long Path)>();

            // Strict Create traverses the complete selection as before. The partition isolates
            // root walks while reusing the verified index and scratch. A held path cannot hide
            // a shared dependency from a later root, or contribute reports to the projection.
            if (!partition)
            {
                foreach (var entry in entries) pending.Enqueue((entry.MemberId, entry.PathId));
                Walk(null);
                selected = Array.AsReadOnly(entries);
                selectedAddresses = addresses;
                holds = Array.Empty<OriginalMaterialClosureHold>();
            }
            else
            {
                var accepted = new List<OriginalContentAssetCatalog.Entry>(entries.Length);
                var held = new List<OriginalMaterialClosureHold>();
                foreach (var entry in entries)
                {
                    seen.Clear(); rootReports.Clear();
                    pending.Enqueue((entry.MemberId, entry.PathId));
                    var hold = Walk(entry.Address);
                    if (hold != null) held.Add(hold);
                    else
                    {
                        accepted.Add(entry);
                        reports.AddRange(rootReports);
                    }
                }
                selected = accepted.AsReadOnly();
                selectedAddresses = accepted.Select(entry => entry.Address).ToArray();
                holds = held.ToArray();
            }
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            if (selected.Count == 0)
            {
                // The projection normally authenticates the actual bytes. Do not return an
                // apparently recoverable all-held result without that same identity check.
                OriginalSelectedPrefabPreviewPlan.RequireExactSource(source, graph);
                cancellationToken.ThrowIfCancellationRequested();
                return new OriginalMaterialClosurePartition(null, selectedAddresses, holds);
            }
            OriginalSelectedPrefabPreviewPlan projection;
            using (ConversionMeasurements.BeginSpan("preparation.material-closure-projection"))
                projection = OriginalSelectedPrefabPreviewPlan.CreateMaterialClosure(source, graph,
                    reports, selected, budgets, cancellationToken);
            var reason = BundleNativeGrabPassSafety.Inspect(projection.Data.ConsumerBytes, budgets.MaximumExpandedBytes, cancellationToken)
                ?? BundleNativeGrabPassSafety.Inspect(projection.Data.SharedBytes, budgets.MaximumExpandedBytes, cancellationToken);
            if (reason != null) throw new NotSupportedException(reason);
            return new OriginalMaterialClosurePartition(new OriginalSelectedMaterialPreviewPlan(projection), selectedAddresses, holds);

            OriginalMaterialClosureHold Walk(string address)
            {
                OriginalMaterialClosureHold hold = null;
                while (pending.Count != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var owner = pending.Dequeue();
                    if (!seen.Add(owner)) continue;
                    int classId = 0;
                    OriginalContentArchive.Require(members.TryGetValue(owner.Member, out var member) && member.Serialized
                        && member.Objects.TryGetValue(owner.Path, out classId), "Material closure reaches an absent verified object.");
                    var pointers = edges[owner];
                    switch ((AssetClassID)classId)
                    {
                        case AssetClassID.Material:
                            OriginalContentArchive.Require(pointers.Count(pointer => pointer.OwnerClassId == classId
                                && pointer.Field.TrimStart('/') == "m_Shader" && pointer.LiteralTargetType == "Shader"
                                && pointer.TargetClassId == (int)AssetClassID.Shader) == 1,
                                "Material closure requires one exact Shader owner pointer.");
                            break;
                        case AssetClassID.Shader:
                            OriginalContentArchive.Require(shaders.TryGetValue(owner, out var shader),
                                "Material closure Shader lacks an exact graph report.");
                            rootReports.Add(shader.Report);
                            break;
                        case AssetClassID.Texture2D:
                        case AssetClassID.Texture3D:
                        case AssetClassID.Cubemap:
                        case AssetClassID.Texture2DArray:
                        case AssetClassID.CubemapArray:
                            break;
                        default:
                            if (!partition)
                                throw new NotSupportedException(OriginalMaterialClosureHold.Describe(owner.Member, owner.Path, classId));
                            if (hold == null) hold = new OriginalMaterialClosureHold(address, owner.Member, owner.Path, classId);
                            break;
                    }
                    foreach (var pointer in pointers)
                    {
                        if (partition)
                            OriginalContentArchive.Require(pointer.OwnerClassId == classId && pointer.PathId != 0
                                && members.TryGetValue(pointer.TargetMemberId, out var target) && target.Serialized
                                && target.Objects.TryGetValue(pointer.PathId, out int targetClass) && targetClass == pointer.TargetClassId,
                                "Material closure pointer differs from its exact owner or target receipt.");
                        pending.Enqueue((pointer.TargetMemberId, pointer.PathId));
                    }
                }
                return hold;
            }
        }
    }
}
