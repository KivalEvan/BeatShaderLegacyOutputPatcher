using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ShaderConversion.Core;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>The original Unity resource families recognized from stored external references.</summary>
    public enum OriginalUnityFsResourceKind
    {
        /// <summary>Original Unity default resources.</summary>
        DefaultResources,
        /// <summary>Original Unity built-in extra resources.</summary>
        BuiltinExtra
    }

    /// <summary>A caller-supplied shared resource snapshot, prepared once for reuse across UnityFS conversions.</summary>
    public sealed class OriginalUnityFsGraphResource
    {
        internal readonly OriginalDependencyPreparationRequest Source;
        internal readonly Dictionary<long, int> ObjectClasses;

        private OriginalUnityFsGraphResource(OriginalDependencyPreparationRequest source, Dictionary<long, int> classes, long[] removed)
        {
            Source = source;
            ObjectClasses = classes;
            RemovedScriptPathIds = Array.AsReadOnly(removed);
        }

        /// <summary>Original script object IDs removed when the caller opted into shared resource script stripping.</summary>
        public IReadOnlyList<long> RemovedScriptPathIds { get; }

        /// <summary>Verifies the source hash, prepares its supplied type records and snapshots the result.</summary>
        /// <remarks>The resource must be self-contained. This operation never reads files or executes Unity scripts.</remarks>
        public static OriginalUnityFsGraphResource Prepare(OriginalDependencyPreparationRequest source,
            bool stripScripts = false, CancellationToken cancellationToken = default)
        {
            var prepared = OriginalDependencyPreparer.Prepare(source, cancellationToken: cancellationToken);
            var bytes = prepared.SerializedBytes;
            var classes = ReadResourceClasses(bytes, cancellationToken);
            long[] removed = Array.Empty<long>();
            string assertion = "Prepared from the explicitly supplied original shared resource.";
            if (stripScripts)
            {
                removed = classes.Where(pair => pair.Value == 114 || pair.Value == 115).Select(pair => pair.Key).OrderBy(id => id).ToArray();
                bytes = BundleScriptStripper.StripSerialized(bytes, 256 * 1024 * 1024, cancellationToken).BundleBytes;
                classes = ReadResourceClasses(bytes, cancellationToken);
                assertion = "Script-free copy of the explicitly supplied original shared resource.";
            }
            return new OriginalUnityFsGraphResource(new OriginalDependencyPreparationRequest(bytes,
                new OriginalMemberProvenance(assertion, OriginalDependencyPackageBuilder.Hash(bytes))), classes, removed);
        }

        private static Dictionary<long, int> ReadResourceClasses(byte[] bytes, CancellationToken token)
        {
            var limits = new OriginalDependencyPackageLimits();
            using var file = new PreparedSerializedFile(bytes, limits);
            file.ScanReferences(limits, token);
            if (file.Externals.Count != 0 || file.Streams.Count != 0)
                throw new InvalidDataException("Original shared resources must have no unresolved external references or streams.");
            return file.Objects.ToDictionary(row => row.Id, row => row.ClassId);
        }
    }

    public static partial class OriginalRequiredShaderGraphConverter
    {
        private const int MaximumUnityFsDiscoveryBytes = 256 * 1024 * 1024;

        /// <summary>Builds and converts an original shader graph from the exact UnityFS archive, its stored references and original resources.</summary>
        /// <param name="bundleBytes">The caller's complete archive. A private snapshot is taken within the configured input budget.</param>
        /// <param name="resolveResource">Supplies a previously prepared original resource on demand. Called at most once per family. May be null if none is required.</param>
        /// <param name="options">Conversion policy and byte, member and object budgets. The strict graph policy applies by default.</param>
        /// <param name="expectedContentCrc32">Optional original Unity content checksum. Checked during archive decoding.</param>
        /// <param name="cancellationToken">Cancels parsing and conversion without returning graph artifacts.</param>
        /// <remarks>Input discovery retains at most 256 MiB of expanded archive data and observes any smaller configured expansion budget.
        /// Member names, type trees and pointer targets must qualify before conversion. Missing resource families and invalid archive
        /// topology throw; unsupported shader programs are reported by the graph result. No Unity assets are loaded or granted runtime admission.</remarks>
        public static OriginalUnadmittedShaderGraphResult ConvertUnityFs(byte[] bundleBytes,
            Func<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource> resolveResource = null,
            OriginalDependencyConversionOptions options = null, uint? expectedContentCrc32 = null,
            CancellationToken cancellationToken = default)
        {
            if (bundleBytes == null) throw new ArgumentNullException(nameof(bundleBytes));
            var settings = OriginalConversionInput.Options(options);
            cancellationToken.ThrowIfCancellationRequested();
            if (bundleBytes.Length > settings.MaximumInputBytes)
                throw new InvalidDataException("Original UnityFS input exceeds the conversion byte budget.");
            var snapshot = (byte[])bundleBytes.Clone();
            using var owned = new OriginalConversionPreparation.OwnedConsumerPreparation(snapshot, Math.Min(settings.MaximumExpandedBytes, MaximumUnityFsDiscoveryBytes),
                settings.MaximumMembers, cancellationToken, expectedContentCrc32);
            var request = BuildUnityFsRequest(snapshot, owned, resolveResource, settings, cancellationToken);
            return ConvertCore(request, settings, cancellationToken, owned);
        }

        private static OriginalDependencyConversionRequest BuildUnityFsRequest(byte[] snapshot,
            OriginalConversionPreparation.OwnedConsumerPreparation owned,
            Func<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource> resolveResource,
            OriginalDependencyConversionOptions options, CancellationToken token)
        {
            var reader = owned.Reader;
            var members = reader.Members;
            var memberIds = new string[members.Count];
            for (int i = 0; i < memberIds.Length; ++i)
                memberIds[i] = "consumer-" + i.ToString("D4", CultureInfo.InvariantCulture);
            var shared = new List<OriginalSharedResource>();
            var families = new Dictionary<OriginalUnityFsResourceKind, OriginalUnityFsGraphResource>();
            var resourcesByPath = new Dictionary<string, (string Id, OriginalUnityFsGraphResource Resource)>(StringComparer.Ordinal);
            var externals = new List<OriginalSourceExternalBinding>();
            var streams = new List<OriginalStreamBinding>();
            var streamHashes = new Dictionary<int, string>();
            var limits = OriginalConversionInput.PackageLimits(options);

            for (int i = 0; i < members.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                if ((members[i].Flags & 4) == 0) continue;
                using var member = new PreparedSerializedFile(owned.PreparedBytes(i), limits);
                member.ScanReferences(limits, token);
                for (int ordinal = 0; ordinal < member.Externals.Count; ++ordinal)
                {
                    var external = member.Externals[ordinal].Identity;
                    if (!resourcesByPath.TryGetValue(external.Path, out var entry))
                    {
                        var kind = GetResourceKind(external);
                        if (!families.TryGetValue(kind, out var resource))
                        {
                            resource = resolveResource?.Invoke(kind);
                            if (resource == null) throw new InvalidDataException("No explicit original dependency resource for external path: " + external.Path);
                            families.Add(kind, resource);
                        }
                        string label = kind == OriginalUnityFsResourceKind.DefaultResources ? "default" : "builtin";
                        string id = "candidate-" + label + "-" + OriginalDependencyPackageBuilder.Hash(Encoding.UTF8.GetBytes(external.Path)).Substring(0, 16);
                        entry = (id, resource);
                        resourcesByPath.Add(external.Path, entry);
                        shared.Add(new OriginalSharedResource(id, external.Path, external.Path, 4, resource.Source));
                    }
                    int fileId = ordinal + 1;
                    var targets = member.Pointers.Where(pointer => pointer.FileIndex == fileId).Select(pointer => pointer.PathId).Distinct()
                        .Select(id => entry.Resource.ObjectClasses.TryGetValue(id, out int classId)
                            ? new OriginalDependencyTarget(id, classId)
                            : throw new InvalidDataException("Original dependency resource lacks referenced object " + id + ": " + external.Path)).ToArray();
                    externals.Add(new OriginalSourceExternalBinding(memberIds[i], fileId, external, entry.Id,
                        entry.Resource.Source.Provenance.Sha256, targets, true));
                }
                foreach (var stream in member.Streams)
                {
                    token.ThrowIfCancellationRequested();
                    int targetIndex = ResolveUnityFsStream(members, stream.Path);
                    var target = members[targetIndex];
                    if (stream.Offset > (ulong)target.Bytes.Length || stream.Size > (ulong)target.Bytes.Length - stream.Offset)
                        throw new InvalidDataException("Original resource stream range exceeds its member: " + stream.Path);
                    if (!streamHashes.TryGetValue(targetIndex, out string hash))
                        streamHashes.Add(targetIndex, hash = OriginalDependencyPackageBuilder.Hash(target.Bytes));
                    streams.Add(new OriginalStreamBinding(memberIds[i], stream.Owner.Id, stream.Owner.ClassId, stream.Field,
                        stream.Path, stream.Offset, stream.Size, memberIds[targetIndex], hash, target.Name));
                }
            }

            var consumers = members.Select((member, index) => new OriginalConsumerMember(index, member.Name, member.Flags, memberIds[index],
                "content/" + member.Name, (member.Flags & 4) != 0 ? OriginalMemberKind.Serialized
                    : streamHashes.ContainsKey(index) || member.Name.EndsWith(".resS", StringComparison.Ordinal)
                        ? OriginalMemberKind.ResourceStream : OriginalMemberKind.Opaque)).ToArray();
            string inputHash = OriginalDependencyPackageBuilder.Hash(snapshot);
            string suffix = inputHash.Substring(0, 16);
            // Preserve the existing native mount identities used in artifact and dependency receipts.
            var convention = new OriginalArchiveConvention(reader.Version, reader.Generation, reader.Engine, reader.Flags,
                "preview-shared-" + suffix, "assets");
            var provenance = new OriginalMemberProvenance("Caller-supplied UnityFS snapshot; original authoring provenance is uncertified.", inputHash);
            return new OriginalDependencyConversionRequest(snapshot, provenance, consumers, shared, externals,
                streams, convention, "preview-consumer-" + suffix, "assets");
        }

        private static int ResolveUnityFsStream(List<OriginalUnityFsArchive.Member> members, string streamPath)
        {
            const string prefix = "archive:/";
            if (!streamPath.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported original resource stream path: " + streamPath);
            string path = streamPath.Substring(prefix.Length);
            int found = -1;
            for (int i = 0; i < members.Count; ++i)
            {
                string name = members[i].Name;
                if (path != name && !path.EndsWith("/" + name, StringComparison.Ordinal)) continue;
                if (found >= 0 || (members[i].Flags & 4) != 0)
                    throw new InvalidDataException("Original stream must identify one supplied resource member: " + streamPath);
                found = i;
            }
            if (found < 0) throw new InvalidDataException("Original stream must identify one supplied resource member: " + streamPath);
            return found;
        }

        private static OriginalUnityFsResourceKind GetResourceKind(OriginalExternalIdentity external)
        {
            if (TryGetBuiltInResourceKind(external.Type, external.Path, out var kind)) return kind;
            throw new InvalidDataException("No explicit original dependency resource for external path: " + external.Path);
        }

        internal static bool TryGetBuiltInResourceKind(int type, string path, out OriginalUnityFsResourceKind kind)
        {
            if (type == 0)
            {
                if (string.Equals(path, "Library/unity default resources", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(path, "Resources/unity default resources", StringComparison.OrdinalIgnoreCase))
                {
                    kind = OriginalUnityFsResourceKind.DefaultResources;
                    return true;
                }
                if (string.Equals(path, "Resources/unity_builtin_extra", StringComparison.OrdinalIgnoreCase))
                {
                    kind = OriginalUnityFsResourceKind.BuiltinExtra;
                    return true;
                }
            }
            kind = default;
            return false;
        }
    }
}
