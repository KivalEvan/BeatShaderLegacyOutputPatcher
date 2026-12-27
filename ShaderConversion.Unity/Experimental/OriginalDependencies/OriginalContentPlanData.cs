using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Private snapshots shared by distinct public pair and graph-qualification plans. No admission capability is stored.
    internal sealed class OriginalContentPlanData
    {
        internal sealed class StreamRead
        {
            internal readonly string OwnerMemberId, RelativePath;
            internal StreamRead(string ownerMemberId, string relativePath)
            { OwnerMemberId = ownerMemberId; RelativePath = relativePath; }
        }
        internal readonly StreamRead[] StreamReads;
        internal readonly byte[] ConsumerBytes, SharedBytes;
        internal readonly OriginalContentLoadPlan.Member[] Members, Files;
        internal readonly string ConsumerSha256, SharedSha256, SharedPrefix, ConsumerPrefix, ConsumerMemberId, ContainerAddress;
        internal readonly long PrefabPathId;
        internal readonly IReadOnlyList<string> LoadOrder;
        internal readonly IReadOnlyList<OriginalContentAssetCatalog.Entry> AssetEntries;
        internal readonly IReadOnlyDictionary<(string, long), OriginalGraphPointerOccurrence[]> PrefabCameraTargets;

        internal OriginalContentPlanData(byte[] consumer, byte[] shared, OriginalContentLoadPlan.Member[] members,
            string consumerHash, string sharedHash, string sharedPrefix, string consumerPrefix, string selectedMember, string address,
            long prefab, StreamRead[] streamReads = null, IReadOnlyList<OriginalContentAssetCatalog.Entry> assetEntries = null,
            IReadOnlyDictionary<(string, long), OriginalGraphPointerOccurrence[]> prefabCameraTargets = null)
        {
            StreamReads = streamReads ?? Array.Empty<StreamRead>();
            AssetEntries = assetEntries ?? Array.Empty<OriginalContentAssetCatalog.Entry>();
            PrefabCameraTargets = prefabCameraTargets;
            ConsumerBytes = consumer; SharedBytes = shared; Members = members;
            ConsumerSha256 = consumerHash; SharedSha256 = sharedHash; SharedPrefix = sharedPrefix; ConsumerPrefix = consumerPrefix;
            ConsumerMemberId = selectedMember; ContainerAddress = address; PrefabPathId = prefab;
            Files = members.Where(m => m.Serialized).OrderBy(m => m.Role == OriginalArchiveRole.SharedOriginal ? 0 : 1).ToArray();
            LoadOrder = Array.AsReadOnly(Files.Select(m => m.Id).ToArray());
        }

        internal IReadOnlyList<string> GetDependencyMemberIds(string memberId)
        {
            var member = Files.SingleOrDefault(m => m.Id == memberId);
            if (member == null) throw new ArgumentException("Unknown serialized member key.", nameof(memberId));
            return Array.AsReadOnly(member.Dependencies);
        }
    }
}
