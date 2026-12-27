using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Unity object families accepted by the typed container lookup.</summary>
    public enum OriginalContentAssetKind
    {
        /// <summary>GameObject, including a prefab root.</summary>
        GameObject,
        /// <summary>Material.</summary>
        Material,
        /// <summary>Concrete Texture, including arrays and render targets.</summary>
        Texture
    }

    /// <summary>Result of resolving one exact address and expected type.</summary>
    public enum OriginalContentAssetStatus
    {
        /// <summary>One verified local object matches the expected type.</summary>
        Resolved,
        /// <summary>The address is absent from the consumer plan.</summary>
        Missing,
        /// <summary>The address exists, but its local objects have other types.</summary>
        TypeMismatch,
        /// <summary>More than one container occurrence matches the requested type.</summary>
        Ambiguous,
        /// <summary>An occurrence points outside its member or has no verified local target.</summary>
        UnresolvedPointer,
        /// <summary>A capture shader in this asset's dependency closure could not be qualified.</summary>
        CaptureHeld,
        /// <summary>A retained object's serialized type cannot be projected by the current loader.</summary>
        ProjectionHeld
    }

    /// <summary>Typed asset addresses prepared against one verified consumer archive.</summary>
    public sealed class OriginalContentAssetCatalog
    {
        /// <summary>Address resolution and exact native object identity for one request.</summary>
        public sealed class Entry
        {
            internal Entry(string address, OriginalContentAssetKind kind, OriginalContentAssetStatus status, string member, long id,
                string reason = null, OriginalGraphPointerOccurrence[] cameraTargets = null)
            { Address = address; Kind = kind; Status = status; MemberId = member; PathId = id; Reason = reason; CameraTargets = cameraTargets; }
            internal OriginalGraphPointerOccurrence[] CameraTargets { get; }
            /// <summary>Case-sensitive original container address.</summary>
            public string Address { get; }
            /// <summary>Expected Unity object family.</summary>
            public OriginalContentAssetKind Kind { get; }
            /// <summary>Resolution result. Only Resolved entries have an owning object.</summary>
            public OriginalContentAssetStatus Status { get; }
            /// <summary>Serialized member key for a resolved entry.</summary>
            public string MemberId { get; }
            /// <summary>Original signed PathID for a resolved entry.</summary>
            public long PathId { get; }
            /// <summary>Preparation failure for a held entry.</summary>
            public string Reason { get; }
        }

        private sealed class Match
        {
            internal bool Found, Unresolved;
            internal int Count;
            internal string Member;
            internal long PathId;
        }

        private readonly OriginalContentPlanData data;
        private readonly Dictionary<(string, OriginalContentAssetKind), Entry> entries;

        private OriginalContentAssetCatalog(OriginalContentPlanData data, Entry[] entries)
        {
            this.data = data;
            this.entries = entries.ToDictionary(entry => (entry.Address, entry.Kind));
            Entries = Array.AsReadOnly(entries);
        }

        /// <summary>One result per distinct request, ordered by ordinal address and kind.</summary>
        public IReadOnlyList<Entry> Entries { get; }

        internal bool Owns(OriginalContentPlanData source) => ReferenceEquals(data, source);

        internal bool TryGetEntry(string address, OriginalContentAssetKind kind, out Entry entry)
            => entries.TryGetValue((address, kind), out entry);

        /// <summary>Resolves typed addresses against the unchanged complete consumer, before runtime preparation.</summary>
        public static OriginalContentAssetCatalog Prepare(OriginalSharedDependencyPreviewPlan source,
            IEnumerable<(string Address, OriginalContentAssetKind Kind)> requests, OriginalContentPlanLimits limits = null)
            => PrepareCore(source?.Data ?? throw new ArgumentNullException(nameof(source)), requests, limits);

        /// <summary>Resolves only typed Materials retained by the exact independent ContentFile projection.</summary>
        public static OriginalContentAssetCatalog Prepare(OriginalSelectedMaterialPreviewPlan source,
            IEnumerable<(string Address, OriginalContentAssetKind Kind)> requests, OriginalContentPlanLimits limits = null)
            => PrepareCore(source?.Data ?? throw new ArgumentNullException(nameof(source)), requests, limits);

        /// <summary>Resolves typed addresses retained by the prepared graph that the caller intends to load.</summary>
        public static OriginalContentAssetCatalog Prepare(OriginalPreparedGraphContentPlan source,
            IEnumerable<(string Address, OriginalContentAssetKind Kind)> requests, OriginalContentPlanLimits limits = null)
            => PrepareCore(source?.Data ?? throw new ArgumentNullException(nameof(source)), requests, limits);

        /// <summary>Resolves typed addresses against the exact capture-load derivative the caller intends to load.</summary>
        public static OriginalContentAssetCatalog Prepare(OriginalPreparedGraphCaptureLoadPlan source,
            IEnumerable<(string Address, OriginalContentAssetKind Kind)> requests, OriginalContentPlanLimits limits = null)
            => PrepareCore(source?.Data ?? throw new ArgumentNullException(nameof(source)), requests, limits);

        private static OriginalContentAssetCatalog PrepareCore(OriginalContentPlanData source,
            IEnumerable<(string Address, OriginalContentAssetKind Kind)> requests, OriginalContentPlanLimits limits)
        {
            if (requests == null) throw new ArgumentNullException(nameof(requests));
            var wanted = new Dictionary<string, Dictionary<OriginalContentAssetKind, Match>>(StringComparer.Ordinal);
            foreach (var request in requests)
            {
                if (string.IsNullOrEmpty(request.Address) || (uint)request.Kind > (uint)OriginalContentAssetKind.Texture)
                    throw new ArgumentException("Supply an exact container address and a supported Unity object kind.", nameof(requests));
                if (!wanted.TryGetValue(request.Address, out var kinds))
                    wanted.Add(request.Address, kinds = new Dictionary<OriginalContentAssetKind, Match>());
                if (!kinds.ContainsKey(request.Kind)) kinds.Add(request.Kind, new Match());
            }

            if (source.AssetEntries.Count != 0)
            {
                var retained = source.AssetEntries.ToDictionary(entry => (entry.Address, entry.Kind));
                return new OriginalContentAssetCatalog(source, wanted.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SelectMany(pair => pair.Value.Keys.OrderBy(kind => kind).Select(kind =>
                        retained.TryGetValue((pair.Key, kind), out var entry) ? entry
                        : new Entry(pair.Key, kind, OriginalContentAssetStatus.Missing, null, 0))).ToArray());
            }

            if (wanted.Count != 0)
            {
                var budget = OriginalContentLoadPlan.SnapshotLimits(limits);
                OriginalContentArchive.Require(source.ConsumerBytes.Length <= budget.MaximumArchiveBytes,
                    "The asset catalog exceeds its consumer archive byte budget.");
                var raw = OriginalContentArchive.Read(source.ConsumerBytes, budget.MaximumExpandedBytes, budget.MaximumMembers)
                    .ToDictionary(member => member.Name, StringComparer.Ordinal);
                foreach (var member in source.Files)
                {
                    if (member.Role != OriginalArchiveRole.Consumer || !member.Objects.ContainsValue((int)AssetClassID.AssetBundle)) continue;
                    OriginalContentLoadPlan.VisitContainer(raw[member.Name].Bytes, (address, fileId, pathId) =>
                    {
                        if (!wanted.TryGetValue(address, out var kinds)) return;
                        int type = 0;
                        bool local = fileId == 0 && pathId != 0 && member.Objects.TryGetValue(pathId, out type);
                        foreach (var entry in kinds)
                        {
                            var match = entry.Value;
                            match.Found = true;
                            if (!local) match.Unresolved = true;
                            else if (Matches(entry.Key, (AssetClassID)type))
                            {
                                match.Count++;
                                match.Member = member.Id;
                                match.PathId = pathId;
                            }
                        }
                    });
                }
            }

            var entries = new List<Entry>();
            foreach (var address in wanted.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                foreach (var kind in address.Value.OrderBy(pair => pair.Key))
                {
                    var match = kind.Value;
                    var status = !match.Found ? OriginalContentAssetStatus.Missing
                        : match.Unresolved ? OriginalContentAssetStatus.UnresolvedPointer
                        : match.Count == 0 ? OriginalContentAssetStatus.TypeMismatch
                        : match.Count == 1 ? OriginalContentAssetStatus.Resolved : OriginalContentAssetStatus.Ambiguous;
                    bool resolved = status == OriginalContentAssetStatus.Resolved;
                    entries.Add(new Entry(address.Key, kind.Key, status, resolved ? match.Member : null, resolved ? match.PathId : 0));
                }
            return new OriginalContentAssetCatalog(source, entries.ToArray());
        }

        private static bool Matches(OriginalContentAssetKind kind, AssetClassID type)
        {
            switch (kind)
            {
                case OriginalContentAssetKind.GameObject: return type == AssetClassID.GameObject;
                case OriginalContentAssetKind.Material: return type == AssetClassID.Material;
                default: return type == AssetClassID.Texture2D || type == AssetClassID.Texture3D || type == AssetClassID.Cubemap
                    || type == AssetClassID.RenderTexture || type == AssetClassID.CustomRenderTexture
                    || type == AssetClassID.Texture2DArray || type == AssetClassID.CubemapArray;
            }
        }

        /// <summary>Visits native GameObject activity keys in the selected prefab graph during preload.</summary>
        /// <remarks>The object is the retained AnimationClip. Resolve its relative path hash only under
        /// an Animator that owns the clip. A match requests preparation, never permission to draw or play a clip.
        /// The visitor must not outlive or release the graph lease.</remarks>
        public void VisitActivationBindings(OriginalContentLease lease, Action<Object, uint> visit)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (visit == null) throw new ArgumentNullException(nameof(visit));
            if (!lease.OwnsConsumerContent(data) || !lease.IsLoaded)
                throw new InvalidOperationException("Activation lookup requires the catalog's exact live consumer lease.");
            foreach (var member in data.Files)
            {
                if (member.ActivationBindings == null) continue;
                long previous = 0;
                Object clip = null;
                foreach (var binding in member.ActivationBindings)
                {
                    if (binding.Clip != previous)
                    {
                        clip = lease.GetObject(member.Id, binding.Clip);
                        previous = binding.Clip;
                    }
                    if (clip) visit(clip, binding.Path);
                }
            }
        }

        /// <summary>Gets a resolved native asset from this catalog's exact live graph lease.</summary>
        /// <remarks>Call during preload and keep the lease alive while using the returned object. An unresolved request or
        /// unavailable native object returns false. Catalog resolution supplies no shader admission or runtime services.</remarks>
        public bool TryGetAsset(OriginalContentLease lease, string address, OriginalContentAssetKind kind, out Object asset)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (!lease.OwnsConsumerContent(data) || !lease.IsLoaded)
                throw new InvalidOperationException("Asset lookup requires the catalog's exact live consumer lease.");
            asset = null;
            if (!TryGetEntry(address, kind, out var entry) || entry.Status != OriginalContentAssetStatus.Resolved) return false;
            var found = lease.GetObject(entry.MemberId, entry.PathId);
            if (!found || !(kind == OriginalContentAssetKind.GameObject ? found is GameObject
                : kind == OriginalContentAssetKind.Material ? found is Material : found is Texture)) return false;
            asset = found;
            return true;
        }
    }
}
