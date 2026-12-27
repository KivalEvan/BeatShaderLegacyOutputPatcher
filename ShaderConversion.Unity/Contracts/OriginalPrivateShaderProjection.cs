using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    // The shared exact append/reopen boundary for separately proved execution Shaders.
    internal sealed class OriginalPrivateShaderProjection
    {
        private const int MaximumExpandedArchiveBytes = 256 * 1024 * 1024;

        // Only synchronous projection loops with private immutable archive inputs use this workspace.
        internal sealed class ArchiveWorkspace
        {
            private PreparationArchive archive;
            private List<OriginalContentArchive.Member> members;

            internal List<OriginalContentArchive.Member> Take(PreparationArchive input)
            {
                var result = ReferenceEquals(archive, input) ? members : null;
                Clear();
                return result;
            }

            internal void Publish(PreparationArchive output, List<OriginalContentArchive.Member> verifiedMembers)
            {
                archive = output;
                members = verifiedMembers;
            }

            internal void Clear()
            {
                archive = null;
                members = null;
            }
        }

        // Projections that read only original objects can stage their private additions
        // in report order and verify the complete member and archive once at publication.
        internal sealed class ArchiveBatch
        {
            private readonly PreparationArchive source;
            private List<OriginalContentArchive.Member> members;
            private readonly Dictionary<int, List<OriginalSharedSerializedProjection.NativeObjectAddition>> additions
                = new Dictionary<int, List<OriginalSharedSerializedProjection.NativeObjectAddition>>();
            private int stagedMember;
            private long committedPayloadBytes;
            private OriginalSharedSerializedProjection.NativeObjectAddition staged;
            internal int CommittedCount { get; private set; }

            internal ArchiveBatch(PreparationArchive source, ArchiveWorkspace workspace = null)
            { this.source = source; members = workspace?.Take(source); }

            internal List<OriginalContentArchive.Member> Read(PreparationArchive input)
            {
                if (!ReferenceEquals(source, input))
                    throw new ArgumentException("A projection batch requires its exact unchanged source archive.", nameof(input));
                return members ?? (members = source.Read(MaximumExpandedArchiveBytes, 4096));
            }

            internal void IncludeReservedIds(int member, HashSet<long> occupied)
            {
                if (additions.TryGetValue(member, out var pending))
                    foreach (var addition in pending) occupied.Add(addition.AddedId);
            }

            internal void Stage(int member, long sourceId, long privateId, byte[] payload)
            {
                stagedMember = member;
                staged = new OriginalSharedSerializedProjection.NativeObjectAddition { SourceId = sourceId, AddedId = privateId, Payload = payload };
            }

            internal bool TryCommit()
            {
                if (staged.Payload.LongLength > MaximumExpandedArchiveBytes - committedPayloadBytes)
                    return false;
                if (!additions.TryGetValue(stagedMember, out var pending))
                    additions.Add(stagedMember, pending = new List<OriginalSharedSerializedProjection.NativeObjectAddition>());
                pending.Add(staged);
                committedPayloadBytes += staged.Payload.LongLength;
                CommittedCount++;
                Discard();
                return true;
            }

            internal void Discard() => staged = null;
            internal bool HasStagedAddition => staged != null;

            internal void Clear()
            {
                Discard();
                members = null;
                additions.Clear();
                committedPayloadBytes = 0;
                CommittedCount = 0;
            }

            internal PreparationArchive Publish(CancellationToken token, ArchiveWorkspace workspace = null)
                => Publish(source, members, token, workspace);

            // The caller owns both stages of this derivative. Stage proofs used the unchanged
            // source; only the new objects may be written into its separately verified successor.
            internal PreparationArchive PublishIntoVerifiedDerivative(PreparationArchive derivative, CancellationToken token)
            {
                if (ReferenceEquals(source, derivative)) return Publish(token);
                var target = derivative.Read(MaximumExpandedArchiveBytes, 4096);
                if (target.Count != members.Count)
                    throw new InvalidDataException("Shader projection derivative changed the archive member count.");
                for (int i = 0; i < target.Count; i++)
                    if (target[i].Name != members[i].Name || target[i].Flags != members[i].Flags)
                        throw new InvalidDataException("Shader projection derivative changed the archive member order or identity.");
                return Publish(derivative, target, token, null);
            }

            private PreparationArchive Publish(PreparationArchive destination, List<OriginalContentArchive.Member> target,
                CancellationToken token, ArchiveWorkspace workspace)
            {
                var projected = new List<OriginalContentArchive.Member>(target);
                var limits = OriginalContentLoadPlan.SnapshotLimits(null);
                var manager = new AssetsManager();
                try
                {
                    for (int index = 0; index < target.Count; index++)
                    {
                        if (!additions.TryGetValue(index, out var pending)) continue;
                        token.ThrowIfCancellationRequested();
                        var member = target[index];
                        var bytes = OriginalSharedSerializedProjection.AppendVerifiedShaders(member.Bytes, pending, limits);
                        var reopened = manager.LoadAssetsFile(new MemoryStream(bytes, false), member.Name, false);
                        var shaders = reopened.file.GetAssetsOfType(AssetClassID.Shader).ToDictionary(info => info.PathId);
                        foreach (var addition in pending)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!shaders.TryGetValue(addition.AddedId, out var shader))
                                throw new InvalidDataException("Private forward Shader is missing after appending.");
                            VerifyAppended(manager, reopened, shader, addition.Payload, reopened.file.Header.Endianness);
                        }
                        manager.UnloadAll();
                        projected[index] = new OriginalContentArchive.Member { Name = member.Name, Flags = member.Flags, Bytes = bytes };
                    }
                    token.ThrowIfCancellationRequested();
                    var result = destination.Write(projected, 512 * 1024 * 1024, MaximumExpandedArchiveBytes, 4096);
                    workspace?.Publish(result, projected);
                    return result;
                }
                finally { manager.UnloadAll(); }
            }
        }

        internal readonly PreparationArchive Archive, Source;
        internal byte[] Bytes => Archive?.Packed;
        internal readonly AssetTypeValueField PrivateTree, SourceTree;
        internal readonly long PrivateId;
        internal readonly bool BigEndian;
        // These are the exact roundtripped and appended payloads. Only this short-lived
        // projection borrows them. Published artifacts keep the digests they need.
        private readonly byte[] sourcePayload, privatePayload;
        private string sourceSha256, privateSha256;
        internal string SourceSha256 => sourceSha256 ??= PreviewCameraCaptureArtifact.Hash(sourcePayload);
        internal string PrivateSha256 => privateSha256 ??= PreviewCameraCaptureArtifact.Hash(privatePayload);
        internal bool MatchesPrivate(byte[] expected) => privatePayload.AsSpan().SequenceEqual(expected);

        private OriginalPrivateShaderProjection(PreparationArchive archive, PreparationArchive source, AssetTypeValueField projected,
            AssetTypeValueField original, long id, bool bigEndian, byte[] sourcePayload, byte[] privatePayload)
        {
            Archive = archive; Source = source; PrivateTree = projected; SourceTree = original; PrivateId = id; BigEndian = bigEndian;
            this.sourcePayload = sourcePayload; this.privatePayload = privatePayload;
        }

        // The callback reads the locally parsed source and transfers an independently owned tree.
        // Consumers borrow both trees for reading and copy them before editing.
        internal static OriginalPrivateShaderProjection Create(PreparationArchive sourceBytes, ShaderConversionReport report,
            Func<AssetTypeValueField, string, AssetTypeValueField> project)
            => Create(sourceBytes, report, (tree, version, bigEndian) => project(tree, version));
        internal static OriginalPrivateShaderProjection Create(PreparationArchive sourceBytes, ShaderConversionReport report,
            Func<AssetTypeValueField, string, bool, AssetTypeValueField> project, ArchiveWorkspace workspace = null, ArchiveBatch batch = null)
            => CreateCore(sourceBytes, report, project ?? throw new ArgumentNullException(nameof(project)), null, workspace, batch);

        internal static OriginalPrivateShaderProjection Create(PreparationArchive sourceBytes, ShaderConversionReport report,
            Func<AssetTypeValueField, string, bool, Func<long, AssetTypeValueField>, AssetTypeValueField> project,
            ArchiveWorkspace workspace = null, ArchiveBatch batch = null)
            => CreateCore(sourceBytes, report, null, project ?? throw new ArgumentNullException(nameof(project)), workspace, batch);

        private static OriginalPrivateShaderProjection CreateCore(PreparationArchive sourceBytes, ShaderConversionReport report,
            Func<AssetTypeValueField, string, bool, AssetTypeValueField> project,
            Func<AssetTypeValueField, string, bool, Func<long, AssetTypeValueField>, AssetTypeValueField> projectWithSibling,
            ArchiveWorkspace workspace, ArchiveBatch batch)
        {
            if (sourceBytes == null || report == null) throw new ArgumentNullException();
            var source = !sourceBytes.IsUnpacked && workspace == null && batch == null
                ? (PreparationArchive)(byte[])sourceBytes.Packed.Clone() : sourceBytes;
            var members = batch?.Read(source) ?? workspace?.Take(sourceBytes)
                ?? source.Read(MaximumExpandedArchiveBytes, 4096);
            int index = members.FindIndex(member => member.Name == report.SerializedFile);
            if (index < 0 || members.Count(member => member.Name == report.SerializedFile) != 1)
                throw new InvalidDataException("Current forward report has no exact archive member.");
            var manager = new AssetsManager();
            OriginalPrivateShaderProjection result;
            try
            {
                var memberBytes = members[index].Bytes;
                var assets = manager.LoadAssetsFile(new MemoryStream(memberBytes, false), members[index].Name, false);
                var shaderInfo = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == report.ShaderPathId);
                var tree = manager.GetBaseField(assets, shaderInfo);
                bool bigEndian = assets.file.Header.Endianness;
                var original = tree.WriteToByteArray(bigEndian);
                if (!original.AsSpan().SequenceEqual(ReadObject(memberBytes, assets.file, shaderInfo)))
                    throw new InvalidDataException("Current forward Shader cannot roundtrip its exact serialized source.");
                var projected = project != null ? project(tree, assets.file.Metadata.UnityVersion, bigEndian)
                    : projectWithSibling(tree, assets.file.Metadata.UnityVersion, bigEndian, ReadSibling);
                var changed = projected.WriteToByteArray(bigEndian);
                var occupied = new HashSet<long>(assets.file.AssetInfos.Select(info => info.PathId));
                batch?.IncludeReservedIds(index, occupied);
                long privateId = OriginalPrivateObjectIdentity.Allocate(occupied);
                if (batch != null)
                {
                    batch.Stage(index, report.ShaderPathId, privateId, changed);
                    return new OriginalPrivateShaderProjection(null, source, projected, tree, privateId, bigEndian, original, changed);
                }
                members[index].Bytes = OriginalSharedSerializedProjection.AppendVerifiedShader(members[index].Bytes,
                    report.ShaderPathId, privateId, changed, OriginalContentLoadPlan.SnapshotLimits(null));
                var output = source.Write(members, 512 * 1024 * 1024, MaximumExpandedArchiveBytes, 4096);
                // AppendVerifiedShader checks every object and its layout. The archive writer
                // checks the packed member against these bytes, so only the new typed tree needs replay.
                manager.UnloadAll();
                var reloaded = manager.LoadAssetsFile(new MemoryStream(members[index].Bytes, false), members[index].Name, false);
                VerifyAppended(manager, reloaded, reloaded.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == privateId), changed, bigEndian);
                result = new OriginalPrivateShaderProjection(output, source, projected, tree, privateId, bigEndian, original, changed);

                AssetTypeValueField ReadSibling(long id)
                {
                    var sibling = assets.file.GetAssetsOfType(AssetClassID.Shader).SingleOrDefault(info => info.PathId == id);
                    if (sibling == null) return null;
                    var value = manager.GetBaseField(assets, sibling);
                    if (!value.WriteToByteArray(bigEndian).AsSpan().SequenceEqual(ReadObject(memberBytes, assets.file, sibling)))
                        throw new InvalidDataException("The primary-pass witness Shader cannot roundtrip its exact serialized source.");
                    return value;
                }
            }
            finally { manager.UnloadAll(); }
            workspace?.Publish(result.Archive, members);
            return result;
        }

        private static void VerifyAppended(AssetsManager manager, AssetsFileInstance file, AssetFileInfo shader, byte[] expected, bool bigEndian)
        {
            if (!manager.GetBaseField(file, shader).WriteToByteArray(bigEndian).AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("Private forward Shader payload changed while appending.");
        }

        internal static ReadOnlySpan<byte> ReadObject(byte[] member, AssetsFile file, AssetFileInfo info)
        {
            long offset = info.GetAbsoluteByteOffset(file);
            if (offset < 0 || offset > member.LongLength - info.ByteSize)
                throw new InvalidDataException("Truncated current forward source object.");
            return member.AsSpan((int)offset, (int)info.ByteSize);
        }
    }
}
