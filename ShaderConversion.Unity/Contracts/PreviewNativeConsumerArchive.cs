using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Audits an archive-only resource-routing derivative for an explicitly owned native AssetBundle consumer.</summary>
    /// <remarks>No native load or route admission occurs. Original objects, types, externals and resource payloads are verified;
    /// only exact archive-qualified stream paths and the archive wrapper may differ.</remarks>
    public static class PreviewNativeConsumerArchive
    {
        private const long MaximumExpandedBytes = 512L * 1024 * 1024;
        /// <summary>Immutable routing receipt; its input hash binds the exact source snapshot.</summary>
        public sealed class Result
        {
            internal Result() { }
            internal byte[] Bytes;
            /// <summary>Exact complete source archive hash.</summary>
            public string InputSha256 { get; internal set; }
            /// <summary>Exact archive-only routing derivative hash.</summary>
            public string Sha256 { get; internal set; }
            /// <summary>Number of original stream path fields qualified and routed.</summary>
            public int StreamPathCount { get; internal set; }
            /// <summary>Returns a caller-owned copy; retain it until its native load/cache lifetime drains.</summary>
            public byte[] CopyBytes() => (byte[])Bytes.Clone();
            /// <summary>Writes the immutable routed bytes without creating another complete managed archive copy.</summary>
            /// <param name="destination">Caller-owned writable stream; remains open.</param>
            /// <exception cref="ArgumentNullException">The destination is null.</exception>
            public void WriteTo(Stream destination)
            {
                if (destination == null) throw new ArgumentNullException(nameof(destination));
                destination.Write(Bytes, 0, Bytes.Length);
            }
        }
        private sealed class ExpectedMember
        {
            internal string Name;
            internal uint Flags;
            internal string PayloadHash;
            internal AssetsFileInstance Assets;
            internal Dictionary<long, (int type, uint size, string hash)> Objects;
            internal byte[][] Types, Externals;
            internal long[] ObjectIds;
        }

        /// <summary>Routes the exact immutable consumer snapshot of an identity-only composed pair.</summary>
        /// <param name="plan">Exact tag-only identity plan; no capture or scheduling composition.</param>
        /// <param name="token">Managed cancellation.</param>
        /// <returns>An immutable storage receipt bound to the plan's exact consumer hash.</returns>
        /// <exception cref="ArgumentNullException">The plan is null.</exception>
        /// <exception cref="NotSupportedException">The plan includes preceding derivatives.</exception>
        /// <exception cref="InvalidDataException">Archive identity, routing or preservation fails.</exception>
        public static Result Create(OriginalSubshaderIdentityPreviewPlan plan, CancellationToken token)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (!plan.IsTagOnly) throw new NotSupportedException("Consumer archive routing requires an identity-only plan.");
            return Create(plan.Consumer.Snapshot, plan.Consumer.Sha256, token);
        }

        /// <summary>Creates a separately audited storage derivative without changing native route policy.</summary>
        /// <param name="bytes">Complete stable script-free consumer archive; snapshotted for this call.</param>
        /// <param name="expectedConsumerSha256">Exact expected input hash, not a route allowlist.</param>
        /// <param name="token">Cancellation checked before managed work and object visits.</param>
        /// <returns>Immutable exact input/output and stream-routing receipt.</returns>
        /// <exception cref="InvalidDataException">Input identity, bounds, schema or preservation fails.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
        public static Result Create(byte[] bytes, string expectedConsumerSha256, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            bytes = (byte[])bytes.Clone();
            Require(Hash(bytes) == expectedConsumerSha256, "Pinned legacy consumer bytes changed before native archive routing.");
            var manager = new AssetsManager(); var verifier = new AssetsManager();
            try
            {
                var bundle = Load(manager, bytes, token);
                var dirs = bundle.file.BlockAndDirInfo.DirectoryInfos;
                Require(dirs.Count <= 64, "Pinned native consumer exceeds its member limit.");
                var serialized = Enumerable.Range(0, dirs.Count).Where(index => SerializedMemberValidation.IsSerializedFile(bundle.file, index)).ToArray();
                Require(serialized.Length == 1, "Native consumer routing requires exactly one preserved consumer serialized member.");
                string archiveName = NativeName(dirs[serialized[0]].Name);
                Require(archiveName.StartsWith("CAB-", StringComparison.Ordinal), "Native consumer has no original CAB archive identity.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                var resources = new Dictionary<string, long>(StringComparer.Ordinal);
                for (int index = 0; index < dirs.Count; index++)
                {
                    string name = NativeName(dirs[index].Name);
                    Require(names.Add(name), "Native consumer member names would collide.");
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index))
                    { bundle.file.GetFileRange(index, out _, out long size); resources.Add(name, size); }
                }
                int changes = 0; var expected = new List<ExpectedMember>();
                for (int index = 0; index < dirs.Count; index++)
                {
                    token.ThrowIfCancellationRequested(); var dir = dirs[index];
                    var member = new ExpectedMember { Name = NativeName(dir.Name), Flags = dir.Flags }; expected.Add(member);
                    if (index != serialized[0]) member.PayloadHash = Hash(ReadMember(bundle.file, index));
                    else
                    {
                        var assets = manager.LoadAssetsFileFromBundle(bundle, index, false); member.Assets = assets;
                        var file = assets.file;
                        Require(file.Metadata.TypeTreeEnabled && file.Metadata.ScriptTypes.Count == 0 && file.Metadata.RefTypes.Count == 0, "Native archive routing requires authentic script-free embedded metadata.");
                        member.ObjectIds = file.AssetInfos.Select(info => info.PathId).ToArray();
                        member.Types = file.Metadata.TypeTreeTypes.Select(type => WriteType(type, file)).ToArray();
                        member.Externals = file.Metadata.Externals.Select(WriteExternal).ToArray();
                        member.Objects = new Dictionary<long, (int, uint, string)>();
                        foreach (var info in file.AssetInfos)
                        {
                            token.ThrowIfCancellationRequested(); byte[] original = ReadObject(file, info), changed = original;
                            int classId = info.GetTypeId(file);
                            if (classId == 28 || classId == 43 || classId == 89 || classId == 187)
                            {
                                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                                AssetTypeValueField value;
                                using (var reader = new AssetsFileReader(new MemoryStream(original, false)) { BigEndian = file.Header.Endianness })
                                {
                                    value = template.MakeValue(reader);
                                    Require(reader.Position == original.Length && value.WriteToByteArray(file.Header.Endianness).SequenceEqual(original),
                                        "Stream owner cannot round-trip its exact embedded type tree.");
                                }
                                var stream = value["m_StreamData"];
                                if (!stream.IsDummy)
                                {
                                    var fields = stream.TemplateField.Children;
                                    Require(stream.TemplateField.Type == "StreamingInfo" && fields.Count == 3 && fields[0].Name == "offset" &&
                                        (fields[0].ValueType == AssetValueType.UInt32 || fields[0].ValueType == AssetValueType.UInt64) &&
                                        fields[1].Name == "size" && fields[1].ValueType == AssetValueType.UInt32 && fields[2].Name == "path" && fields[2].ValueType == AssetValueType.String,
                                        "Native consumer stream schema is unsupported.");
                                    string path = stream["path"].AsString; uint size = stream["size"].AsUInt;
                                    ulong offset = stream["offset"].TemplateField.ValueType == AssetValueType.UInt64 ? stream["offset"].AsULong : stream["offset"].AsUInt;
                                    if (path.Length != 0 || size != 0)
                                    {
                                        Require(path.Length != 0 && !path.Contains("/") && !path.Contains("\\") && !path.Contains(":"),
                                            "Native consumer stream is not an exact rebased local resource name.");
                                        Require(resources.TryGetValue(path, out long resourceBytes) && offset <= (ulong)resourceBytes && size <= (ulong)resourceBytes - offset,
                                            "Native consumer stream has no exact in-bundle resource range.");
                                        string routed = "archive:/" + archiveName + "/" + path;
                                        stream["path"].AsString = routed; changed = value.WriteToByteArray(file.Header.Endianness);
                                        stream["path"].AsString = path;
                                        Require(value.WriteToByteArray(file.Header.Endianness).SequenceEqual(original), "Native routing changed an unrelated stream-owner field.");
                                        info.SetNewData(changed); changes++;
                                    }
                                }
                            }
                            member.Objects.Add(info.PathId, (info.TypeIdOrIndex, (uint)changed.Length, Hash(changed)));
                        }
                        dir.SetNewData(file);
                    }
                    dir.Name = member.Name;
                }
                byte[] output = Write(bundle.file); var reopened = Load(verifier, output, token);
                Require(reopened.file.BlockAndDirInfo.DirectoryInfos.Count == expected.Count, "Native archive member count changed.");
                for (int index = 0; index < expected.Count; index++)
                {
                    token.ThrowIfCancellationRequested(); var member = expected[index]; var dir = reopened.file.BlockAndDirInfo.DirectoryInfos[index];
                    Require(dir.Name == member.Name && dir.Flags == member.Flags, "Native archive member identity/flags/order changed.");
                    if (member.Assets == null) Require(Hash(ReadMember(reopened.file, index)) == member.PayloadHash, "Native archive resource bytes changed.");
                    else
                    {
                        var file = verifier.LoadAssetsFileFromBundle(reopened, index, false).file; var before = member.Assets.file;
                        Require(file.Header.Version == before.Header.Version && file.Header.Endianness == before.Header.Endianness &&
                            file.Metadata.UnityVersion == before.Metadata.UnityVersion && file.Metadata.TargetPlatform == before.Metadata.TargetPlatform &&
                            file.Metadata.TypeTreeEnabled == before.Metadata.TypeTreeEnabled && file.Metadata.UserInformation == before.Metadata.UserInformation &&
                            file.Metadata.ScriptTypes.Count == before.Metadata.ScriptTypes.Count && file.Metadata.RefTypes.Count == before.Metadata.RefTypes.Count &&
                            file.AssetInfos.Count == member.Objects.Count && file.AssetInfos.Select(info => info.PathId).SequenceEqual(member.ObjectIds), "Native archive serialized metadata/membership changed.");
                        Require(member.Types.Length == file.Metadata.TypeTreeTypes.Count && member.Types.Zip(file.Metadata.TypeTreeTypes.Select(type => WriteType(type, file)), (a, b) => a.SequenceEqual(b)).All(equal => equal), "Native archive embedded types changed.");
                        Require(member.Externals.Length == file.Metadata.Externals.Count && member.Externals.Zip(file.Metadata.Externals.Select(WriteExternal), (a, b) => a.SequenceEqual(b)).All(equal => equal), "Native archive external bindings changed.");
                        foreach (var info in file.AssetInfos)
                            Require(member.Objects.TryGetValue(info.PathId, out var obj) && info.TypeIdOrIndex == obj.type && info.ByteSize == obj.size && Hash(ReadObject(file, info)) == obj.hash,
                                "Native archive changed an object outside its exact stream path routing.");
                    }
                }
                return new Result { Bytes = output, InputSha256 = expectedConsumerSha256, Sha256 = Hash(output), StreamPathCount = changes };
            }
            finally { manager.UnloadAll(); verifier.UnloadAll(); }
        }

        private static string NativeName(string name)
        {
            Require(name.StartsWith("content/", StringComparison.Ordinal), "Pinned native consumer lacks the graph-only content wrapper.");
            string native = name.Substring(8);
            Require(native.Length != 0 && native != "." && native != ".." && native.IndexOfAny(new[] { '/', '\\', ':' }) < 0, "Native archive member is not one safe original name.");
            return native;
        }
        private static BundleFileInstance Load(AssetsManager manager, byte[] bytes, CancellationToken token)
        {
            Require(bytes.Length <= MaximumExpandedBytes, "Native archive input exceeds its byte limit.");
            var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "preview-native-consumer.bundle", false);
            long expanded = bundle.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize);
            Require(expanded <= MaximumExpandedBytes, "Native archive expanded bytes exceed its limit."); token.ThrowIfCancellationRequested();
            if (bundle.file.DataIsCompressed)
            {
                byte[] raw; using (var output = new BoundedStream()) { using (var writer = new AssetsFileWriter(output)) bundle.file.Unpack(writer); raw = output.ToArray(); }
                bundle = manager.LoadBundleFile(new MemoryStream(raw, false), "preview-native-consumer.unpacked", false);
            }
            for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++) SerializedMemberValidation.Validate(bundle.file, index);
            return bundle;
        }
        private static byte[] Write(AssetBundleFile bundle)
        {
            byte[] bytes; using (var output = new BoundedStream()) { using (var writer = new AssetsFileWriter(output)) bundle.Write(writer); bytes = output.ToArray(); }
            var raw = new AssetBundleFile();
            try
            {
                raw.Read(new AssetsFileReader(new MemoryStream(bytes, false)));
                if (raw.Header.Version == 8) raw.Header.Version = 6;
                using (var output = new BoundedStream()) { using (var writer = new AssetsFileWriter(output)) raw.Pack(writer, AssetBundleCompressionType.LZ4, false, null); return output.ToArray(); }
            }
            finally { raw.Close(); }
        }
        private static byte[] ReadMember(AssetBundleFile file, int index)
        { file.GetFileRange(index, out long offset, out long size); file.DataReader.Position = offset; return file.DataReader.ReadBytes(checked((int)size)); }
        private static byte[] ReadObject(AssetsFile file, AssetFileInfo info)
        { file.Reader.Position = info.GetAbsoluteByteOffset(file); return file.Reader.ReadBytes(checked((int)info.ByteSize)); }
        private static byte[] WriteType(TypeTreeType type, AssetsFile file)
        { using (var output = new MemoryStream()) { using (var writer = new AssetsFileWriter(output)) type.Write(writer, file.Header.Version, file.Metadata.TypeTreeEnabled); return output.ToArray(); } }
        private static byte[] WriteExternal(AssetsFileExternal external)
        { using (var output = new MemoryStream()) { using (var writer = new AssetsFileWriter(output)) external.Write(writer); return output.ToArray(); } }
        internal static string Hash(byte[] bytes)
        { using (var input = new MemoryStream(bytes, false)) return Hash(input); }
        internal static string Hash(Stream input)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant(); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
        private sealed class BoundedStream : MemoryStream
        {
            private const long Maximum = MaximumExpandedBytes + 32 * 1024 * 1024 + 4096;
            public override void Write(byte[] bytes, int offset, int count) { Require(count >= 0 && Position <= Maximum - count, "Native archive output exceeds its byte limit."); base.Write(bytes, offset, count); }
            public override void WriteByte(byte value) { Require(Position < Maximum, "Native archive output exceeds its byte limit."); base.WriteByte(value); }
        }
    }
}
