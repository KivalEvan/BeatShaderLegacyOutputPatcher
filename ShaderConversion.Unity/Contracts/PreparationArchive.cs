using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    internal sealed class UnpackedPreparationUnavailableException : Exception { }

    // Edits replace member arrays. Snapshots share untouched arrays and have independent readers.
    internal sealed class PreparationArchive
    {
        private readonly byte[] template;
        private readonly AssetBundleHeader expandedHeader;
        private readonly List<OriginalContentArchive.Member> members;
        private readonly Lazy<byte[]> packed;
        private readonly Lazy<string> hash;
        private readonly Lazy<string> expandedProofHash;
        private readonly string sourceHash;
        private readonly int addressStep;
        private readonly bool isSource;

        private PreparationArchive(byte[] template, List<OriginalContentArchive.Member> members, string sourceHash, int addressStep, bool isSource = false, AssetBundleHeader expandedHeader = null)
        {
            this.template = template; this.expandedHeader = expandedHeader; this.members = members; this.sourceHash = sourceHash; this.addressStep = addressStep; this.isSource = isSource;
            if (members != null && !isSource) packed = new Lazy<byte[]>(Pack);
            hash = new Lazy<string>(() => isSource ? sourceHash : PreviewCameraCaptureArtifact.Hash(Packed));
            if (members != null && !isSource) expandedProofHash = new Lazy<string>(HashExpandedSnapshot);
        }

        internal static PreparationArchive Unpack(byte[] owned, string verifiedHash, bool allowEmpty = false)
        {
            ConversionMeasurements.Add("preparation.unpacked.reads");
            return new PreparationArchive(owned, OriginalContentArchive.Read(owned, 512 * 1024 * 1024, 4096, allowEmpty), verifiedHash, 0, isSource: true);
        }

        internal static PreparationArchive CaptureConverted(AssetBundleFile file, CancellationToken token)
        {
            var members = new List<OriginalContentArchive.Member>();
            for (int i = 0; i < file.BlockAndDirInfo.DirectoryInfos.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var directory = file.BlockAndDirInfo.DirectoryInfos[i];
                file.GetFileRange(i, out long start, out long size);
                file.DataReader.Position = start;
                byte[] bytes = file.DataReader.ReadBytes(checked((int)size));
                if (bytes.LongLength != size) throw new EndOfStreamException("Converted archive member was truncated.");
                members.Add(new OriginalContentArchive.Member { Name = directory.Name, Flags = directory.Flags, Bytes = bytes });
            }
            var header = file.Header;
            return new PreparationArchive(null, members, null, 0, expandedHeader: new AssetBundleHeader
            {
                Signature = header.Signature, Version = header.Version,
                GenerationVersion = header.GenerationVersion, EngineVersion = header.EngineVersion
            });
        }

        internal PreparationArchive AddShaderCatalog(BundleConversionResult conversion, long limit,
            CancellationToken token, out ConvertedShaderAddressCatalog catalog)
        {
            var output = this;
            string name = AddressNamespace(conversion.SourceSha256, 0);
            catalog = ConvertedShaderAddressCatalog.CreateExpandedShaders(conversion, name, limit, token,
                manager => OpenBundle(manager, "unpacked-shader-input"),
                (index, bytes) => output = ReplaceMember(index, bytes, conversion.SourceSha256, 0, limit),
                manager => output.OpenBundle(manager, "unpacked-shader-output"));
            return output;
        }

        public static implicit operator PreparationArchive(byte[] bytes)
            => bytes == null ? null : new PreparationArchive(bytes, null, null, 0);

        internal bool IsUnpacked => members != null;
        internal object Identity => IsUnpacked ? (object)this : template;
        internal byte[] ExistingPackedBytes => IsUnpacked && !isSource ? throw new UnpackedPreparationUnavailableException() : Packed;
        internal byte[] LegacyBytes => IsUnpacked ? throw new UnpackedPreparationUnavailableException() : Packed;
        internal byte[] Packed
        {
            get
            {
                if (packed == null) return template;
                if (packed.IsValueCreated) return packed.Value;
                using (PreparedStorageGrowth.Begin(this)) return packed.Value;
            }
        }
        internal Lazy<byte[]> RetainedPack => packed;
        internal Lazy<string> RetainedHash => hash;
        internal Lazy<string> RetainedExpandedProofHash => expandedProofHash;
        internal string Sha256 => hash.Value;
        internal bool UsesExpandedProofSnapshot => expandedProofHash != null;
        internal string ProofSnapshotSha256 => expandedProofHash == null ? Sha256 : expandedProofHash.Value;

        private string HashExpandedSnapshot()
        {
            using var stream = OpenExpandedStream();
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private byte[] Pack()
        {
            if (expandedHeader != null) return Publish(CancellationToken.None);
            ConversionMeasurements.Add("preparation.unpacked.packs");
            return OriginalPreviewArchiveWriter.Write(template, members, 512 * 1024 * 1024, 512 * 1024 * 1024, 4096);
        }

        internal byte[] Publish(CancellationToken token)
        {
            if (isSource || !IsUnpacked) return Packed;
            ConversionMeasurements.Add("preparation.unpacked.packs");
            var manager = new AssetsManager();
            try
            {
                var bundle = OpenBundle(manager, "unpacked-publication");
                byte[] bytes = BundleScriptStripper.PackExpandedBundle(bundle.file, 512 * 1024 * 1024, token);
                OriginalContentArchive.VerifyMembers(bytes, 512 * 1024 * 1024, 4096, members);
                return bytes;
            }
            finally { manager.UnloadAll(true); }
        }

        internal void AccountForStorage(Action<byte[]> add)
        {
            add(template);
            if (packed?.IsValueCreated == true) add(packed.Value);
            if (members != null)
                foreach (var member in members) add(member.Bytes);
        }

        internal List<OriginalContentArchive.Member> Read(int maxBytes, int maxMembers)
        {
            if (members == null) return OriginalContentArchive.Read(template, maxBytes, maxMembers);
            if (members.Count > maxMembers || members.Sum(m => m.Bytes.LongLength) > maxBytes)
                throw new InvalidDataException("Expanded archive exceeds the load-plan budget.");
            // A projection may replace a member's payload field, including on an aborted edit.
            return members.Select(m => new OriginalContentArchive.Member { Name = m.Name, Flags = m.Flags, Bytes = m.Bytes }).ToList();
        }

        internal PreparationArchive Write(List<OriginalContentArchive.Member> changed, int maximumBytes, int maximumExpanded, int maximumMembers)
        {
            if (members == null) return OriginalPreviewArchiveWriter.Write(template, changed, maximumBytes, maximumExpanded, maximumMembers);
            if (changed.Count > maximumMembers || changed.Sum(m => m.Bytes.LongLength) > maximumExpanded)
                throw new InvalidDataException("Projected archive exceeds its expanded byte budget.");
            return new PreparationArchive(template, changed.Select(m => new OriginalContentArchive.Member
                { Name = m.Name, Flags = m.Flags, Bytes = m.Bytes }).ToList(), sourceHash, addressStep, expandedHeader: expandedHeader);
        }

        internal PreparationArchive AddAddresses(IReadOnlyList<ConvertedObjectAddressIdentity> requests,
            CancellationToken token, out IReadOnlyList<ConvertedObjectAddress> entries)
        {
            if (members == null)
            {
                var catalog = ConvertedObjectAddressCatalog.Create(template, requests, cancellationToken: token);
                entries = catalog.Entries;
                return catalog.CopyBytes();
            }

            PreparationArchive output = this;
            int step = checked(addressStep + 1);
            string key = AddressNamespace(sourceHash, step);
            entries = ConvertedShaderAddressCatalog.CreateExpandedObjects(requests, key, token,
                manager => OpenBundle(manager, "unpacked-address-input"),
                (index, bytes) => output = ReplaceMember(index, bytes, sourceHash, step, 512L * 1024 * 1024),
                manager => output.OpenBundle(manager, "unpacked-address-output"));
            return output;
        }

        private PreparationArchive ReplaceMember(int index, byte[] bytes, string source, int step, long limit)
        {
            var changed = new List<OriginalContentArchive.Member>(members);
            var member = changed[index];
            changed[index] = new OriginalContentArchive.Member { Name = member.Name, Flags = member.Flags, Bytes = bytes };
            if (changed.Sum(value => value.Bytes.LongLength) > limit)
                throw new InvalidDataException("Expanded address catalog exceeds its output byte budget.");
            return new PreparationArchive(template, changed, source, step, expandedHeader: expandedHeader);
        }

        private static string AddressNamespace(string source, int step) => PreviewCameraCaptureArtifact.Hash(
            System.Text.Encoding.UTF8.GetBytes("unpacked-preparation/1/" + source + "/"
                + step.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        internal BundleFileInstance OpenBundle(AssetsManager manager, string name, bool unpack = true)
        {
            if (members == null) return manager.LoadBundleFile(new MemoryStream(template, false), name, unpack);
            return manager.LoadBundleFile(OpenExpandedStream(), name, false);
        }

        private MemberStream OpenExpandedStream()
        {
            // The virtual UnityFS stream builds only the raw envelope. Member payloads
            // remain in their original buffers and are never concatenated for a parser.
            var header = new AssetBundleHeader();
            if (expandedHeader == null)
            {
                using var input = new AssetsFileReader(new MemoryStream(template, false));
                header.Read(input);
            }
            else
            {
                header.Signature = expandedHeader.Signature; header.Version = expandedHeader.Version;
                header.GenerationVersion = expandedHeader.GenerationVersion; header.EngineVersion = expandedHeader.EngineVersion;
            }
            var directory = new List<AssetBundleDirectoryInfo>(members.Count);
            long offset = 0;
            foreach (var member in members)
            {
                directory.Add(new AssetBundleDirectoryInfo { Name = member.Name, Flags = member.Flags, Offset = offset, DecompressedSize = member.Bytes.Length });
                offset += member.Bytes.Length;
            }
            var info = new AssetBundleBlockAndDirInfo
            {
                Hash = default,
                BlockInfos = offset == 0 ? Array.Empty<AssetBundleBlockInfo>() : new[] {
                    new AssetBundleBlockInfo { CompressedSize = checked((uint)offset), DecompressedSize = checked((uint)offset) }
                },
                DirectoryInfos = directory
            };
            byte[] infoBytes;
            using (var buffer = new MemoryStream())
            {
                using (var writer = new AssetsFileWriter(buffer) { BigEndian = true }) info.Write(writer);
                infoBytes = buffer.ToArray();
            }
            header.FileStreamHeader = new AssetBundleFSHeader { Flags = (AssetBundleFSHeaderFlags)64,
                CompressedSize = checked((uint)infoBytes.Length), DecompressedSize = checked((uint)infoBytes.Length) };
            byte[] prefix;
            using (var buffer = new MemoryStream())
            {
                using (var writer = new AssetsFileWriter(buffer) { BigEndian = true })
                {
                    header.Write(writer);
                    if (header.Version >= 7) writer.Align16();
                    header.FileStreamHeader.TotalFileSize = offset + writer.Position + infoBytes.Length;
                    writer.Position = 0;
                    header.Write(writer);
                    if (header.Version >= 7) writer.Align16();
                    writer.Write(infoBytes);
                }
                prefix = buffer.ToArray();
            }

            return new MemberStream(prefix, members);
        }

        private sealed class MemberStream : Stream
        {
            private readonly byte[][] segments;
            private readonly long[] ends;
            private long position;
            private int segment;

            internal MemberStream(byte[] prefix, List<OriginalContentArchive.Member> members)
            {
                segments = new byte[members.Count + 1][];
                ends = new long[segments.Length];
                segments[0] = prefix; ends[0] = prefix.LongLength;
                for (int index = 1; index < segments.Length; index++)
                {
                    segments[index] = members[index - 1].Bytes;
                    ends[index] = ends[index - 1] + segments[index].LongLength;
                }
            }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => ends[ends.Length - 1];
            public override long Position
            {
                get => position;
                set
                {
                    if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
                    position = value;
                    if (segment == ends.Length || value >= ends[segment] || (segment != 0 && value < ends[segment - 1]))
                    {
                        segment = Array.BinarySearch(ends, value);
                        if (segment < 0) segment = ~segment;
                        while (segment < ends.Length && ends[segment] == value) segment++;
                    }
                }
            }
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (offset < 0 || count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException();
                int copied = 0;
                while (count != 0 && segment < segments.Length)
                {
                    int size = (int)Math.Min(ends[segment] - position, count);
                    int start = segments[segment].Length - checked((int)(ends[segment] - position));
                    Buffer.BlockCopy(segments[segment], start, buffer, offset, size);
                    copied += size; offset += size; count -= size; Position = position + size;
                }
                return copied;
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Position = checked(offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length));
                return Position;
            }
            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
