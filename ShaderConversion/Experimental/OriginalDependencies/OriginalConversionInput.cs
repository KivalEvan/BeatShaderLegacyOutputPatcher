using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    internal static class OriginalConversionInput
    {
        internal static OriginalDependencyConversionOptions Options(OriginalDependencyConversionOptions o)
        {
            o = o ?? new OriginalDependencyConversionOptions();
            var result = new OriginalDependencyConversionOptions { AddUrpTags = o.AddUrpTags, AllowPartialConversion = o.AllowPartialConversion,
                PreserveIsolatedProgramlessShaders = o.PreserveIsolatedProgramlessShaders,
                HoldProgramlessMaterialShaders = o.HoldProgramlessMaterialShaders,
                PreserveFontsExcluded = o.PreserveFontsExcluded, PreserveFontRecords = o.PreserveFontRecords,
                PreserveUnresolvedNamedFallbacks = o.PreserveUnresolvedNamedFallbacks,
                UseStockUrpFallbackApproximations = o.UseStockUrpFallbackApproximations,
                PreserveUnresolvedParsedDependencies = o.PreserveUnresolvedParsedDependencies,
                AllowTessellationPointTopologyApproximation = o.AllowTessellationPointTopologyApproximation,
                AllowOriginalSpiLayerParityRepair = o.AllowOriginalSpiLayerParityRepair,
                AllowOriginalSpiTwoElementArrayBoundsRepair = o.AllowOriginalSpiTwoElementArrayBoundsRepair,
                MaximumInputBytes = o.MaximumInputBytes, MaximumExpandedBytes = o.MaximumExpandedBytes, MaximumOutputBytes = o.MaximumOutputBytes,
                MaximumMembers = o.MaximumMembers, MaximumObjectsPerMember = o.MaximumObjectsPerMember, MaximumFieldsPerObject = o.MaximumFieldsPerObject };
            if (result.MaximumInputBytes <= 0 || result.MaximumExpandedBytes <= 0 || result.MaximumOutputBytes <= 0 ||
                result.MaximumMembers <= 0 || result.MaximumObjectsPerMember <= 0 || result.MaximumFieldsPerObject <= 0)
                throw new ArgumentOutOfRangeException(nameof(o), "All offline composition resource limits must be positive.");
            if (result.PreserveFontsExcluded && result.PreserveFontRecords)
                throw new ArgumentException("Choose either whole-closure font exclusion or Font-record preservation.", nameof(o));
            return result;
        }

        internal static OriginalDependencyConversionRequest Snapshot(OriginalDependencyConversionRequest r,
            OriginalDependencyConversionOptions o, CancellationToken token, OriginalConversionPreparation.OwnedConsumerPreparation owned = null)
        {
            var consumers = List(r.ConsumerMembers, o.MaximumMembers, "consumer mappings");
            var shared = List(r.SharedResources, o.MaximumMembers, "shared resources");
            Require(consumers.Count > 0 && consumers.Count + (long)shared.Count <= o.MaximumMembers,
                "Consumer archive needs complete membership within MaximumMembers.");
            var externals = List(r.Externals, 4096L * consumers.Count, "source external bindings");
            var streams = List(r.Streams, (long)o.MaximumObjectsPerMember * consumers.Count, "source stream bindings");
            long size = r.ConsumerArchiveBytes.Length;
            ValidateProvenance(r.ConsumerProvenance);
            var treeLists = new Dictionary<OriginalConsumerMember, List<OriginalTypeTreeRecord>>();
            var sharedTrees = new Dictionary<OriginalSharedResource, List<OriginalTypeTreeRecord>>();
            foreach (var m in consumers)
            {
                Require(!treeLists.ContainsKey(m), "Duplicate consumer directory mapping entry.");
                treeLists.Add(m, Trees(m.TypeTrees, ref size));
            }
            foreach (var m in shared)
            {
                Require(m.Source != null && m.Source.Bytes != null, "Shared original source bytes are required.");
                Require(!sharedTrees.ContainsKey(m), "Duplicate original shared resource entry.");
                ValidateProvenance(m.Source.Provenance); size += m.Source.Bytes.Length;
                sharedTrees.Add(m, Trees(m.Source.TypeTrees, ref size));
            }
            Require(size <= o.MaximumInputBytes, "Aggregate original archive/resource/record bytes exceed MaximumInputBytes before snapshots.");
            token.ThrowIfCancellationRequested();
            byte[] input = owned == null ? Copy(r.ConsumerArchiveBytes, r.ConsumerProvenance, token)
                : owned.BorrowArchiveSnapshot(r.ConsumerArchiveBytes, r.ConsumerProvenance, token);
            var copiedConsumers = consumers.Select(m => new OriginalConsumerMember(m.DirectoryIndex, m.OriginalName, m.Flags, m.Id,
                m.OutputName, m.Kind, CopyTrees(treeLists[m], token))).ToList();
            var copiedShared = shared.Select(m => new OriginalSharedResource(m.Id, m.OriginalName, m.OutputName, m.Flags,
                new OriginalDependencyPreparationRequest(Copy(m.Source.Bytes, m.Source.Provenance, token), m.Source.Provenance,
                    CopyTrees(sharedTrees[m], token)))).ToList();
            var copiedBindings = externals.Select(b => new OriginalSourceExternalBinding(b.SourceMemberId, b.ExternalIndex, b.Expected,
                b.TargetMemberId, b.TargetSourceSha256, List(b.Targets, o.MaximumObjectsPerMember, "target identities").AsReadOnly(), b.ScopeGuidToZero)).ToList();
            token.ThrowIfCancellationRequested();
            return new OriginalDependencyConversionRequest(input, r.ConsumerProvenance, copiedConsumers.AsReadOnly(), copiedShared.AsReadOnly(),
                copiedBindings.AsReadOnly(), streams.AsReadOnly(), r.SharedConvention, r.ConsumerNamespace, r.ConsumerMountPrefix);
        }

        internal static OriginalDependencyPackageLimits PackageLimits(OriginalDependencyConversionOptions o) => new OriginalDependencyPackageLimits {
            MaximumInputBytes = o.MaximumExpandedBytes, MaximumExpandedBytes = o.MaximumExpandedBytes, MaximumOutputBytes = o.MaximumOutputBytes,
            MaximumMembers = o.MaximumMembers, MaximumObjectsPerMember = o.MaximumObjectsPerMember, MaximumFieldsPerObject = o.MaximumFieldsPerObject };

        internal static void ValidateProvenance(OriginalMemberProvenance p)
        {
            Require(p != null && !string.IsNullOrWhiteSpace(p.Assertion) && p.Assertion.Length <= 4096 && !p.Assertion.Any(char.IsControl), "Complete original lineage assertion is required.");
            WireCursor.Utf8.GetByteCount(p.Assertion);
            Require(p.Sha256 != null && p.Sha256.Length == 64 && p.Sha256.All(c => Uri.IsHexDigit(c)), "Complete original provenance SHA-256 is required.");
        }
        internal static bool SameHash(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static List<T> List<T>(IReadOnlyList<T> source, long maximum, string label) where T : class
        {
            if (source == null) throw new ArgumentNullException(label);
            Require(source.Count <= maximum, "Exceeded " + label + " count limit.");
            var result = new List<T>(source.Count);
            for (int i = 0; i < source.Count; i++) { Require(source[i] != null, "Null " + label + " entry."); result.Add(source[i]); }
            return result;
        }
        private static List<OriginalTypeTreeRecord> Trees(IReadOnlyList<OriginalTypeTreeRecord> source, ref long size)
        {
            var result = source == null ? new List<OriginalTypeTreeRecord>() : List(source, 1024, "qualified tree records");
            foreach (var tree in result)
            { Require(tree.Bytes != null, "Qualified record bytes are required."); ValidateProvenance(tree.Provenance); size += tree.Bytes.Length; }
            return result;
        }
        private static IReadOnlyList<OriginalTypeTreeRecord> CopyTrees(List<OriginalTypeTreeRecord> trees, CancellationToken token) =>
            trees.Select(t => new OriginalTypeTreeRecord(t.TypeIndex, t.SourceFormat, t.UnityVersion, t.TargetPlatform,
                Copy(t.Bytes, t.Provenance, token), t.Provenance)).ToList().AsReadOnly();
        private static byte[] Copy(byte[] data, OriginalMemberProvenance p, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); byte[] copy = (byte[])data.Clone();
            Require(SameHash(OriginalDependencyPackageBuilder.Hash(copy), p.Sha256), "Original input bytes differ from their supplied provenance SHA-256.");
            return copy;
        }
        private static void Require(bool value, string message) => PreparedSerializedFile.Require(value, message);
    }
}
