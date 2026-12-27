using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    /// <summary>Explicit offline Mesh-schema preprocessing for the verified Unity6000.3.19 player.</summary>
    /// <remarks>Completes qualified Mesh v8 defaults and updates structurally qualified Mesh v9/v10, independent of asset names or buffer sizes.
    /// No shader, material, geometry, blend-shape, resource, or pointer value is substituted. This is separate
    /// from original-dependency preparation, whose original-schema preservation contract remains unchanged.</remarks>
    public static partial class BundleMeshSchemaUpdater
    {
        /// <summary>Copies a bundle, completing qualified Mesh v8 defaults or replacing qualified v9/v10 storage with native Mesh v12.</summary>
        /// <param name="bundleBytes">Caller-owned UnityFS bytes; do not mutate until the input snapshot completes.</param>
        /// <param name="targetUnityVersion">The actual consuming player version. Currently6000.3.19f1 only.</param>
        /// <param name="maximumExpandedBytes">Positive aggregate member-byte limit, including added fields.</param>
        /// <param name="cancellationToken">Checked between members, objects, and bounded array/schema walks.</param>
        /// <returns>Owned output and exact object/type lineage. With no qualifying Mesh, output is a byte-identical copy.</returns>
        /// <exception cref="ArgumentNullException">Input or target version is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The byte budget cannot fit a managed archive.</exception>
        /// <exception cref="NotSupportedException">The target player version is unproved.</exception>
        /// <exception cref="InvalidDataException">Archive/object bounds, schema, payload, or preservation validation failed.</exception>
        /// <exception cref="OperationCanceledException">Cancellation requested; no partial output is returned.</exception>
        /// <remarks>The qualified2018.4 Mesh v9 profile requires embedded uncompressed vertex streams,
        /// unskinned or fixed-four-weight data, and the complete witnessed VertexData v2 schema. Its channel
        /// format descriptors use the target legacy-read enum translation; vertex payload bytes and decoded
        /// values stay unchanged. Empty bone-bound and variable-weight arrays retain the target's lazy
        /// fixed-weight behavior. All four bone-index slots and blend-shape indices/ranges must be valid.
        /// This opt-in stage widens qualified2018.4/2019.3/2019.4 UInt32 StreamingInfo offsets without changing
        /// values and preserves qualified2021.3 UInt64 StreamingInfo bytes exactly. It retains all other common
        /// fields byte-exact except the recorded v2 channel-format descriptors, and supplies the native
        /// legacy-read defaults: cooking flags30 and one zero LOD
        /// range per original submesh. Cohorts with nonempty legacy cooked collision arrays stay unchanged.
        /// The qualified2018.1 Mesh v8 profile retains its root and VertexData versions, legacy m_Skin data,
        /// and every source field byte. Seven absent fields receive witnessed legacy-read defaults, avoiding
        /// name-lookup scans over preceding large buffers. This retains native legacy skin/vertex/physics
        /// conversion and the source producer hash; the exact target selects readers by embedded tree structure.
        /// Mesh versions other than8/9/10 pass through and gain no runtime admission.
        /// Unqualified source profiles pass through with skipped-type evidence and gain no admission.
        /// Unity authoring versions and unrelated embedded types stay unchanged. A successful update is not
        /// evidence of native loading or rendering. Call before shader/graph conversion and cache by output hash.</remarks>
        public static BundleMeshSchemaUpdateResult Update(byte[] bundleBytes, string targetUnityVersion,
            long maximumExpandedBytes, CancellationToken cancellationToken = default)
            => UpdateCore(bundleBytes, targetUnityVersion, maximumExpandedBytes, cancellationToken, true);

        // The preview retains this private immutable stripped source throughout preparation.
        // Public callers keep their immediate snapshot and independent output contracts.
        internal static BundleMeshSchemaUpdateResult UpdateOwnedSnapshot(byte[] bundleBytes, string targetUnityVersion,
            long maximumExpandedBytes, CancellationToken cancellationToken)
            => UpdateCore(bundleBytes, targetUnityVersion, maximumExpandedBytes, cancellationToken, false);

        internal static void ValidateInput(byte[] bundleBytes, string targetUnityVersion, long maximumExpandedBytes)
        {
            if (bundleBytes == null || targetUnityVersion == null) throw new ArgumentNullException();
            if (targetUnityVersion != "6000.3.19f1") throw new NotSupportedException("Mesh schema target requires the verified Unity6000.3.19f1 player.");
            if (maximumExpandedBytes <= 0 || maximumExpandedBytes > int.MaxValue - 32L * 1024 * 1024 - 4096)
                throw new ArgumentOutOfRangeException(nameof(maximumExpandedBytes));
            Require(bundleBytes.LongLength <= maximumExpandedBytes + 32 * 1024 * 1024 + 4096, "Mesh-updater archive exceeds its input budget.");
        }

        private static BundleMeshSchemaUpdateResult UpdateCore(byte[] bundleBytes, string targetUnityVersion,
            long maximumExpandedBytes, CancellationToken cancellationToken, bool snapshotBytes)
        {
            ValidateInput(bundleBytes, targetUnityVersion, maximumExpandedBytes);
            cancellationToken.ThrowIfCancellationRequested(); var input = snapshotBytes ? (byte[])bundleBytes.Clone() : bundleBytes;
            string sourceHash = Hash(input); var copyBuffer = new byte[65536];
            var manager = new AssetsManager(); var verifier = new AssetsManager();
            var sourceReaders = new List<ReaderOverride>();
            var receipts = new List<BundleMeshSchemaObjectReceipt>();
            var skipped = new List<BundleMeshSchemaSkippedTypeReceipt>();
            try
            {
                var bundle = Load(manager, input, maximumExpandedBytes, cancellationToken, sourceReaders);
                var expected = new List<Member>(); long expanded = 0;
                long projectedExpanded = bundle.file.BlockAndDirInfo.BlockInfos.Sum(b => (long)b.DecompressedSize);
                for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested(); var dir = bundle.file.BlockAndDirInfo.DirectoryInfos[index];
                    var member = new Member { Name = dir.Name, Flags = dir.Flags, Size = dir.DecompressedSize };
                    expected.Add(member);
                    if ((dir.Flags & 4) == 0) member.ResourceHash = MemberRange(bundle.file, index).Hash(copyBuffer, cancellationToken);
                    else
                    {
                        var file = manager.LoadAssetsFileFromBundle(bundle, index, false).file;
                        member.Version = file.Header.Version; member.Endian = file.Header.Endianness;
                        member.Objects = file.AssetInfos.Select(info => new ObjectIdentity { Id = info.PathId, Type = info.TypeIdOrIndex,
                            Offset = info.ByteOffset, Size = info.ByteSize }).ToArray();
                        Require(member.Objects.Select(o => o.Id).Distinct().Count() == member.Objects.Length, "Duplicate source object identity.");
                        bool legacyVertexFormats = file.Metadata.UnityVersion.StartsWith("2018.4.", StringComparison.Ordinal);
                        bool widenStreamOffset = legacyVertexFormats || file.Metadata.UnityVersion.StartsWith("2019.3.", StringComparison.Ordinal)
                            || file.Metadata.UnityVersion.StartsWith("2019.4.", StringComparison.Ordinal);
                        bool nativeStreamOffset = file.Metadata.UnityVersion.StartsWith("2021.3.", StringComparison.Ordinal);
                        var qualified = new Dictionary<int, TypeTreeType>();
                        for (int type = 0; type < file.Metadata.TypeTreeTypes.Count; type++)
                        {
                            var schema = file.Metadata.TypeTreeTypes[type];
                            if (schema.TypeId != 43) continue;
                            int version = schema.TypeBlob?.Nodes.Count > 0 ? schema.TypeBlob.Nodes[0].Version : -1;
                            if (version != 8 && version != 9 && version != 10) continue;
                            if (version == 8)
                            {
                                if (!file.Metadata.UnityVersion.StartsWith("2018.1.", StringComparison.Ordinal)
                                    || !file.Metadata.TypeTreeEnabled || file.Header.Endianness || file.Header.Version < 17 || file.Header.Version > 22
                                    || !QualifyLegacySkinSchema(schema, Unity6MeshSchema.Read()))
                                { skipped.Add(new BundleMeshSchemaSkippedTypeReceipt(dir.Name, type, version, file.Metadata.UnityVersion,
                                    "Source Mesh differs from the complete2018.1-v8 additive-default profile.")); continue; }
                                qualified.Add(type, CompleteLegacySkinSchema(schema, file));
                                continue;
                            }
                            if ((version == 9) != legacyVertexFormats || (!widenStreamOffset && !nativeStreamOffset))
                            { skipped.Add(new BundleMeshSchemaSkippedTypeReceipt(dir.Name, type, version, file.Metadata.UnityVersion, "Authoring version outside the qualified2018.4-v9/2019.3-v10/2019.4-v10/2021.3-v10 profiles.")); continue; }
                            if (!file.Metadata.TypeTreeEnabled || file.Header.Endianness || file.Header.Version < 17 || file.Header.Version > 22)
                            { skipped.Add(new BundleMeshSchemaSkippedTypeReceipt(dir.Name, type, version, file.Metadata.UnityVersion, "Serialized member outside the embedded little-endian format17–22 profile.")); continue; }
                            var native = Unity6MeshSchema.Read();
                            if (!Qualify(schema, native, widenStreamOffset, legacyVertexFormats))
                            { skipped.Add(new BundleMeshSchemaSkippedTypeReceipt(dir.Name, type, version, file.Metadata.UnityVersion, "Source Mesh schema differs from the complete qualified migration profile.")); continue; }
                            qualified.Add(type, native);
                        }
                        // One source type is shared by every owner at that ordinal. Keep the complete cohort
                        // unchanged if any owner carries legacy PhysX cooked bytes; a native-schema label
                        // alone cannot establish cross-version cooking compatibility.
                        foreach (int type in qualified.Keys.ToArray())
                        {
                            // The v8 completion retains the legacy reader, including its physics migration.
                            if (file.Metadata.TypeTreeTypes[type].TypeBlob.Nodes[0].Version == 8) continue;
                            foreach (var info in file.AssetInfos.Where(info => info.TypeIdOrIndex == type))
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                string unsupported = UnsupportedMeshOwner(file, info, legacyVertexFormats, copyBuffer, cancellationToken);
                                if (unsupported == null) continue;
                                qualified.Remove(type);
                                skipped.Add(new BundleMeshSchemaSkippedTypeReceipt(dir.Name, type,
                                    file.Metadata.TypeTreeTypes[type].TypeBlob.Nodes[0].Version, file.Metadata.UnityVersion, unsupported));
                                break;
                            }
                        }
                        member.Types = file.Metadata.TypeTreeTypes.Select(type => WriteType(type, file)).ToArray();
                        foreach (var pair in qualified) member.Types[pair.Key] = WriteType(pair.Value, file);
                        for (int ordinal = 0; ordinal < file.AssetInfos.Count; ordinal++)
                        {
                            cancellationToken.ThrowIfCancellationRequested(); var info = file.AssetInfos[ordinal]; var identity = member.Objects[ordinal];
                            if (qualified.TryGetValue(info.TypeIdOrIndex, out var native))
                            {
                                var receipt = UpgradeMeshObject(file, info, native, dir.Name, Hash(member.Types[info.TypeIdOrIndex]),
                                    widenStreamOffset, legacyVertexFormats, maximumExpandedBytes - projectedExpanded, copyBuffer, cancellationToken);
                                long growth = receipt.OutputBytes - receipt.SourceBytes;
                                projectedExpanded = checked(projectedExpanded + growth); member.Size += growth;
                                receipts.Add(receipt); identity.Hash = receipt.OutputObjectSha256;
                            }
                            else
                            {
                                var originalRange = BundleScriptStripper.ObjectSpan.Read(file, info);
                                identity.Hash = originalRange.Hash(copyBuffer, cancellationToken);
                                if (qualified.Count > 0)
                                    info.Replacer = new BundleScriptStripper.BorrowedObjectReplacer(originalRange, copyBuffer, cancellationToken);
                            }
                        }
                        foreach (var pair in qualified) file.Metadata.TypeTreeTypes[pair.Key] = pair.Value;
                        member.Metadata = WriteMetadata(file);
                        if (qualified.Count > 0) dir.SetNewData(file);
                    }
                    expanded = checked(expanded + member.Size); Require(expanded <= maximumExpandedBytes, "Mesh-updater expanded output exceeds its member-byte budget.");
                }
                if (receipts.Count == 0) return new BundleMeshSchemaUpdateResult(snapshotBytes ? input : (byte[])input.Clone(),
                    sourceHash, sourceHash, targetUnityVersion, receipts, skipped);
                byte[] result = BundleScriptStripper.WriteBundle(bundle.file, maximumExpandedBytes, cancellationToken, "Mesh archive");
                var reopened = Load(verifier, result, maximumExpandedBytes, cancellationToken);
                var originalReader = reopened.file.DataReader;
                using (var verificationReader = new AssetsFileReader(new BundleScriptVerificationStream(result, reopened.file, maximumExpandedBytes, cancellationToken)))
                {
                    try
                    {
                        reopened.file.DataReader = verificationReader;
                        Require(reopened.file.BlockAndDirInfo.DirectoryInfos.Count == expected.Count, "Mesh update changed archive membership.");
                        for (int index = 0; index < expected.Count; index++)
                        {
                            cancellationToken.ThrowIfCancellationRequested(); var member = expected[index]; var dir = reopened.file.BlockAndDirInfo.DirectoryInfos[index];
                            Require(dir.Name == member.Name && dir.Flags == member.Flags, "Mesh update changed member names, flags, or order.");
                            if (member.Objects == null) { Require(MemberRange(reopened.file, index).Hash(copyBuffer, cancellationToken) == member.ResourceHash, "Mesh update changed a resource payload."); continue; }
                            var file = verifier.LoadAssetsFileFromBundle(reopened, index, false).file;
                            Require(file.Header.Version == member.Version && file.Header.Endianness == member.Endian
                                && file.AssetInfos.Count == member.Objects.Length, "Mesh update changed serialized version, endian, or object membership.");
                            Require(file.Metadata.TypeTreeTypes.Count == member.Types.Length && member.Types.Zip(
                                file.Metadata.TypeTreeTypes.Select(type => WriteType(type, file)), (a, b) => a.SequenceEqual(b)).All(equal => equal),
                                "Mesh update changed an unrelated type record or failed to emit the complete native schema.");
                            for (int ordinal = 0; ordinal < member.Objects.Length; ordinal++)
                            {
                                var before = member.Objects[ordinal]; var info = file.AssetInfos[ordinal];
                                Require(info.PathId == before.Id && info.TypeIdOrIndex == before.Type && BundleScriptStripper.ObjectSpan.Read(file, info).Hash(copyBuffer, cancellationToken) == before.Hash,
                                    "Mesh update changed object identity, order, type ordinal, or an unrecorded payload.");
                                // Normalize only recorded storage relocation fields before comparing all metadata, including
                                // scripts, references, externals, authoring version, and user information through the same codec.
                                info.ByteOffset = before.Offset; info.ByteSize = before.Size;
                            }
                            Require(WriteMetadata(file).SequenceEqual(member.Metadata), "Mesh update changed metadata outside its recorded type replacements and object relocation.");
                        }
                    }
                    finally { reopened.file.DataReader = originalReader; }
                }
                return new BundleMeshSchemaUpdateResult(result, sourceHash, Hash(result), targetUnityVersion, receipts, skipped);
            }
            finally
            {
                foreach (var reader in sourceReaders)
                {
                    reader.Bundle.file.DataReader = reader.Original;
                    reader.Replacement.Dispose();
                }
                verifier.UnloadAll(true); manager.UnloadAll(true);
            }
        }

        // Keep large inspection/original arrays inside each cohesive owner operation. The
        // archive loop retains hashes and authorized output replacers, never preflight buffers.
        private static string UnsupportedMeshOwner(AssetsFile file, AssetFileInfo info, bool legacyVertexFormats, byte[] scratch, CancellationToken token)
        {
            var bytes = new MeshData(BundleScriptStripper.ObjectSpan.Read(file, info), scratch, token);
            var spans = InspectData(bytes, file.Metadata.TypeTreeTypes[info.TypeIdOrIndex], token, out _, out _);
            if (spans["m_BakedConvexCollisionMesh"].Length != 4 || spans["m_BakedTriangleCollisionMesh"].Length != 4)
                return "A Mesh owner in this shared type cohort retains nonempty legacy cooked collision data; native physics compatibility is unproved.";
            string unsupported = legacyVertexFormats ? UnsupportedLegacyVertexDataCore(bytes, spans, token) : null;
            return unsupported == null ? null : unsupported + " The shared Mesh v9 type cohort stays unchanged.";
        }
        private static BundleMeshSchemaObjectReceipt UpgradeMeshObject(AssetsFile file, AssetFileInfo info, TypeTreeType native,
            string member, string targetTypeHash, bool widenStreamOffset, bool legacyVertexFormats, long maximumGrowth, byte[] scratch, CancellationToken token)
        {
            var source = file.Metadata.TypeTreeTypes[info.TypeIdOrIndex];
            var original = BundleScriptStripper.ObjectSpan.Read(file, info);
            string sourceHash = original.Hash(scratch, token);
            int submeshes; long shapeVertices;
            var output = source.TypeBlob.Nodes[0].Version == 8
                ? CompleteLegacySkinData(new MeshData(original, scratch, token), source, native, maximumGrowth, token, out submeshes, out shapeVertices)
                : UpgradeData(new MeshData(original, scratch, token), source, native, widenStreamOffset, legacyVertexFormats, maximumGrowth, token,
                    out submeshes, out shapeVertices);
            var receipt = new BundleMeshSchemaObjectReceipt(member, info.PathId, info.TypeIdOrIndex,
                targetTypeHash, Hash(WriteType(source, file)), sourceHash, Hash(output),
                original.Length, output.Length, submeshes, shapeVertices);
            info.SetNewData(output); return receipt;
        }
        private sealed class ReaderOverride
        { internal BundleFileInstance Bundle; internal AssetsFileReader Original, Replacement; }
        private sealed class Member
        {
            internal string Name, ResourceHash; internal uint Flags, Version; internal long Size; internal bool Endian;
            internal ObjectIdentity[] Objects; internal byte[][] Types; internal byte[] Metadata;
        }
        private sealed class ObjectIdentity
        { internal long Id, Offset; internal uint Size; internal int Type; internal string Hash; }
        private sealed class FieldSpan
        { internal int Start, Length; }

        private static bool Qualify(TypeTreeType source, TypeTreeType target, bool widenStreamOffset, bool legacyVertexFormats)
        {
            if (source.IsStrippedType || source.ScriptTypeIndex != ushort.MaxValue || source.TypeDependencies?.Length > 0
                || source.IsRefType || source.TypeBlob.Nodes.Any(n => n.RefTypeHash != 0))
                return false;
            var old = Nodes(source); var current = Nodes(target);
            current.RemoveAll(n => n.Path == "/Base/m_CookingOptions" || n.Path.StartsWith("/Base/m_MeshLodInfo", StringComparison.Ordinal)
                || (legacyVertexFormats && (n.Path.StartsWith("/Base/m_BonesAABB", StringComparison.Ordinal)
                    || n.Path.StartsWith("/Base/m_VariableBoneCountWeights", StringComparison.Ordinal))));
            foreach (var node in current)
            {
                if (node.Path == "/Base") node.Version = (ushort)(legacyVertexFormats ? 9 : 10);
                if (legacyVertexFormats && node.Path == "/Base/m_VertexData") node.Version = 2;
                if (widenStreamOffset && node.Path == "/Base/m_StreamData") node.Version = 1;
                if (widenStreamOffset && node.Path == "/Base/m_StreamData/offset") { node.Type = "unsigned int"; node.Bytes = 4; }
            }
            return old.Count == current.Count && old.Zip(current, (a, b) => a.Same(b)).All(equal => equal);
        }
        private sealed class Node
        {
            internal string Path, Type; internal int Bytes; internal ushort Version; internal byte Level;
            internal TypeTreeNodeFlags Flags; internal uint Meta;
            internal bool Same(Node other) => Path == other.Path && Type == other.Type && Bytes == other.Bytes
                && Version == other.Version && Level == other.Level && Flags == other.Flags && Meta == other.Meta;
        }
        private static List<Node> Nodes(TypeTreeType schema)
        {
            var result = new List<Node>(); var path = new List<string>();
            foreach (var n in schema.TypeBlob.Nodes)
            {
                Require(n.Level <= path.Count, "Mesh tree has an invalid level transition.");
                if (path.Count > n.Level) path.RemoveRange(n.Level, path.Count - n.Level);
                path.Add(n.GetNameString(schema.TypeBlob.StringBufferBytes));
                result.Add(new Node { Path = "/" + string.Join("/", path), Type = n.GetTypeString(schema.TypeBlob.StringBufferBytes),
                    Level = n.Level, Bytes = n.ByteSize, Version = n.Version, Flags = n.TypeFlags, Meta = n.MetaFlags });
            }
            return result;
        }
        private static byte[] Upgrade(byte[] input, TypeTreeType source, TypeTreeType native, bool widenStreamOffset, bool legacyVertexFormats, long maximumGrowth, CancellationToken token,
            out int submeshCount, out long shapeVertices)
            => UpgradeData(new MeshData(input), source, native, widenStreamOffset, legacyVertexFormats, maximumGrowth, token, out submeshCount, out shapeVertices);
        private static byte[] UpgradeData(MeshData input, TypeTreeType source, TypeTreeType native, bool widenStreamOffset, bool legacyVertexFormats, long maximumGrowth, CancellationToken token,
            out int submeshCount, out long shapeVertices)
        {
            var before = InspectData(input, source, token, out submeshCount, out shapeVertices);
            int addedBytes = checked((widenStreamOffset ? 24 : 20) + (legacyVertexFormats ? 8 : 0) + submeshCount * 12);
            Require(addedBytes <= maximumGrowth, "Mesh migration additions exceed the remaining expanded-byte budget.");
            var output = new byte[checked(input.Length + addedBytes)];
            using (var stream = new MemoryStream(output, true))
            using (var writer = new BinaryWriter(stream))
            {
                foreach (var pair in before.OrderBy(pair => pair.Value.Start))
                {
                    if (legacyVertexFormats && pair.Key == "m_MeshCompression") { writer.Write(0); writer.Write(0); }
                    if (pair.Key == "m_BakedConvexCollisionMesh") writer.Write(30);
                    var span = pair.Value;
                    if (widenStreamOffset && pair.Key == "m_StreamData")
                    {
                        writer.Write((ulong)input.UInt32(span.Start));
                        input.WriteTo(writer, span.Start + 4, span.Length - 4);
                    }
                    else if (legacyVertexFormats && pair.Key == "m_VertexData")
                    {
                        input.WriteTo(writer, span.Start, 8);
                        for (int i = 0; i < 14; i++)
                        {
                            int at = span.Start + 8 + i * 4;
                            input.WriteTo(writer, at, 2); writer.Write(LegacyFormat(input[at + 2])); writer.Write(input[at + 3]);
                        }
                        input.WriteTo(writer, span.Start + 64, span.Length - 64);
                    }
                    else input.WriteTo(writer, span.Start, span.Length);
                }
                writer.Write(0f); writer.Write(0f); writer.Write(1); writer.Write(submeshCount);
                for (int i = 0; i < submeshCount; i++) { writer.Write(1); writer.Write(0u); writer.Write(0u); }
                Require(stream.Position == output.Length, "Mesh migration did not write its exact projected object size.");
            }
            var after = Inspect(output, native, token, out int finalSubmeshes, out long finalVertices);
            Require(finalSubmeshes == submeshCount && finalVertices == shapeVertices, "Mesh migration changed submesh or blend-shape counts.");
            foreach (var pair in before)
            {
                var a = pair.Value; var b = after[pair.Key];
                if (widenStreamOffset && pair.Key == "m_StreamData")
                    Require(input.UInt32(a.Start) == BitConverter.ToUInt64(output, b.Start)
                        && input.Equal(a.Start + 4, a.Length - 4, output, b.Start + 8, b.Length - 8), "Mesh migration changed stream offset, size, or path.");
                else if (legacyVertexFormats && pair.Key == "m_VertexData")
                {
                    Require(a.Length == b.Length, "Mesh migration changed vertex-data length.");
                    for (int i = 0; i < 64; i++)
                    {
                        bool format = i >= 10 && i < 64 && ((i - 10) & 3) == 0;
                        Require(output[b.Start + i] == (format ? LegacyFormat(input[a.Start + i]) : input[a.Start + i]),
                            "Mesh migration changed vertex data outside the exact legacy format mapping.");
                    }
                    Require(input.Equal(a.Start + 64, a.Length - 64, output, b.Start + 64, b.Length - 64),
                        "Mesh migration changed vertex data outside the exact legacy format mapping.");
                }
                else Require(input.Equal(a.Start, a.Length, output, b.Start, b.Length), "Mesh migration changed common field " + pair.Key + ".");
            }
            return output;
        }
        private static byte LegacyFormat(byte format) => format <= 2 ? format : (byte)(format - 1);

        // The target's v2 reader maps only format metadata. Its UpdateChannels computes stream
        // strides from component widths and aligns each following nonempty stream to sixteen bytes.
        private static string UnsupportedLegacyVertexData(byte[] bytes, Dictionary<string, FieldSpan> fields, CancellationToken token)
            => UnsupportedLegacyVertexDataCore(new MeshData(bytes), fields, token);
        private static string UnsupportedLegacyVertexDataCore(MeshData bytes, Dictionary<string, FieldSpan> fields, CancellationToken token)
        {
            var vertex = fields["m_VertexData"]; var stream = fields["m_StreamData"];
            if (bytes[fields["m_MeshCompression"].Start] != 0 || fields["m_CompressedMesh"].Length != 164)
                return "Compressed Mesh v9 vertex data is outside the qualified profile.";
            if (bytes.UInt32(stream.Start) != 0 || bytes.UInt32(stream.Start + 4) != 0
                || bytes.Int32(stream.Start + 8) != 0)
                return "External or streamed Mesh v9 vertex data is outside the qualified profile.";
            Require(vertex.Length >= 68, "Truncated legacy vertex data.");
            uint count = bytes.UInt32(vertex.Start);
            Require(count <= int.MaxValue, "Legacy vertex count exceeds its bounded profile.");
            if (bytes.Int32(vertex.Start + 4) != 14) return "Mesh v9 requires fourteen declared channel descriptors.";
            int data = vertex.Start + 68, size = bytes.Int32(data - 4);
            Require(size >= 0 && size <= vertex.Length - 68 && ((68L + size + 3) & ~3L) == vertex.Length,
                "Invalid legacy vertex payload size.");
            int[] widths = { 4, 2, 1, 1, 1, 2, 2, 1, 1, 2, 2, 4, 4 };
            var strides = new int[4]; var starts = new long[4];
            for (int channel = 0; channel < 14; channel++)
            {
                int at = vertex.Start + 8 + channel * 4;
                int s = bytes[at], offset = bytes[at + 1], format = bytes[at + 2], dimension = bytes[at + 3];
                if (format > 12) return "Unknown VertexData v2 channel format has no qualified enum translation.";
                if (dimension > 4 || s >= 4) return "Mesh v9 channel dimension or stream is outside the qualified profile.";
                if (dimension == 0)
                {
                    if (s != 0 || offset != 0 || format != 0) return "Nonzero inactive Mesh v9 channel descriptors are unqualified.";
                    continue;
                }
                if (offset != strides[s]) return "Noncontiguous Mesh v9 stream channel offsets are unqualified.";
                strides[s] += widths[format] * dimension;
            }
            long end = 0;
            for (int i = 0; i < 4; i++)
            {
                if (strides[i] == 0) continue;
                starts[i] = (end + 15) & ~15L; end = checked(starts[i] + (long)count * strides[i]);
            }
            Require(end == size, "Legacy stream extents differ from the vertex payload size.");
            int bones = bytes.Int32(fields["m_BindPose"].Start);
            if (bytes.Int32(fields["m_BoneNameHashes"].Start) != bones) return "Mesh v9 bone hashes do not match its bindpose count.";
            int position = vertex.Start + 8, weights = position + 12 * 4, indices = weights + 4;
            bool IsChannel(int at, int format, int dimension) => bytes[at + 2] == format && bytes[at + 3] == dimension;
            if (bones == 0)
            {
                if (bytes[weights + 3] != 0 || bytes[indices + 3] != 0) return "Mesh v9 skin channels without bindposes are unqualified.";
            }
            else
            {
                if (!IsChannel(position, 0, 3) || !IsChannel(weights, 0, 4) || !IsChannel(indices, 11, 4))
                    return "Mesh v9 skin requires Float32 positions, four Float32 weights and four UInt32 bone indices.";
                for (int i = 0; i < bones * 16; i++) Finite(bytes, fields["m_BindPose"].Start + 4 + i * 4);
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                    int p = checked(data + (int)(starts[bytes[position]] + (long)i * strides[bytes[position]]) + bytes[position + 1]);
                    int w = checked(data + (int)(starts[bytes[weights]] + (long)i * strides[bytes[weights]]) + bytes[weights + 1]);
                    int b = checked(data + (int)(starts[bytes[indices]] + (long)i * strides[bytes[indices]]) + bytes[indices + 1]);
                    for (int j = 0; j < 3; j++) Finite(bytes, p + j * 4);
                    for (int j = 0; j < 4; j++)
                    {
                        Finite(bytes, w + j * 4);
                        Require(bytes.UInt32(b + j * 4) < bones, "Legacy fixed-four bone index is outside bindposes, including zero-weight slots.");
                    }
                }
            }
            int indexFormat = bytes.Int32(fields["m_IndexFormat"].Start);
            if (indexFormat != 0 && indexFormat != 1) return "Mesh v9 index format is outside the qualified UInt16/UInt32 enum values.";
            ValidateLegacyShapes(bytes, fields["m_Shapes"], count, token);
            return null;
        }
        private static void Finite(MeshData bytes, int at)
        { Require((bytes.UInt32(at) & 0x7f800000u) != 0x7f800000u, "Nonfinite legacy skin or blend-shape value."); }
        private static void ValidateLegacyShapes(MeshData bytes, FieldSpan shapes, uint vertices, CancellationToken token)
        {
            int at = shapes.Start, records = bytes.Int32(at); at += 4;
            for (int i = 0; i < records; i++, at += 40)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                for (int j = 0; j < 9; j++) Finite(bytes, at + j * 4);
                Require(bytes.UInt32(at + 36) < vertices, "Legacy blend-shape vertex index is outside vertex data.");
            }
            int frames = bytes.Int32(at); at += 4;
            for (int i = 0; i < frames; i++, at += 12)
                Require((ulong)bytes.UInt32(at) + bytes.UInt32(at + 4) <= (ulong)records,
                    "Legacy blend-shape frame range is outside its flat records.");
            int channels = bytes.Int32(at); at += 4;
            for (int i = 0; i < channels; i++)
            {
                int nameBytes = bytes.Int32(at); at = checked((at + 4 + nameBytes + 3) & ~3);
                int first = bytes.Int32(at + 4), length = bytes.Int32(at + 8); at += 12;
                Require(first >= 0 && length >= 0 && (long)first + length <= frames, "Legacy blend-shape channel range is outside its frames.");
            }
            int fullWeights = bytes.Int32(at); at += 4;
            Require(fullWeights == frames, "Legacy blend-shape frame weights do not match its frames.");
            for (int i = 0; i < fullWeights; i++, at += 4) Finite(bytes, at);
            Require(at == shapes.Start + shapes.Length, "Legacy blend-shape validation did not consume the complete field.");
        }
        private static Dictionary<string, FieldSpan> Inspect(byte[] bytes, TypeTreeType type, CancellationToken token,
            out int submeshes, out long vertices) => InspectData(new MeshData(bytes), type, token, out submeshes, out vertices);
        private static Dictionary<string, FieldSpan> InspectData(MeshData bytes, TypeTreeType type, CancellationToken token,
            out int submeshes, out long vertices)
        {
            var template = new AssetTypeTemplateField(); template.FromTypeTree(type);
            var c = new MeshCursor(bytes, token); var spans = new Dictionary<string, FieldSpan>(StringComparer.Ordinal);
            foreach (var field in template.Children)
            {
                int start = c.At; c.Walk(field, 1, field.Name); spans.Add(field.Name, new FieldSpan { Start = start, Length = c.At - start });
            }
            Require(c.At == bytes.Length, "Mesh tree did not consume the exact complete object.");
            submeshes = c.Submeshes; vertices = c.Vertices; return spans;
        }
        // Preflight borrows a bounded source range and the call's scratch buffer. The same
        // accessors inspect owned codec arrays, so storage changes cannot alter field arithmetic.
        private sealed class MeshData
        {
            private readonly byte[] bytes, scratch;
            private readonly BundleScriptStripper.ObjectSpan range;
            private readonly CancellationToken token;
            private int cachedAt = -1, cachedLength;
            internal int Length { get; }
            internal MeshData(byte[] bytes) { this.bytes = bytes; Length = bytes.Length; }
            internal MeshData(BundleScriptStripper.ObjectSpan range, byte[] scratch, CancellationToken token)
            { this.range = range; this.scratch = scratch; this.token = token; Length = range.Length; }
            private void Cache(int at, int count)
            {
                Require(at >= 0 && count >= 0 && at <= Length - count, "Truncated Mesh object field.");
                if (at >= cachedAt && (long)at + count <= (long)cachedAt + cachedLength) return;
                token.ThrowIfCancellationRequested(); cachedAt = at; cachedLength = Math.Min(scratch.Length, Length - at);
                range.Read(at, scratch, cachedLength);
            }
            internal byte this[int at]
            {
                get
                {
                    if (bytes != null) return bytes[at];
                    Cache(at, 1); return scratch[at - cachedAt];
                }
            }
            internal uint UInt32(int at)
            {
                if (bytes != null) return BitConverter.ToUInt32(bytes, at);
                Cache(at, 4); return BitConverter.ToUInt32(scratch, at - cachedAt);
            }
            internal int Int32(int at) => unchecked((int)UInt32(at));
            internal void WriteTo(BinaryWriter writer, int at, int count)
            {
                if (bytes != null) { writer.Write(bytes, at, count); return; }
                Require(at >= 0 && count >= 0 && at <= Length - count, "Truncated Mesh object field.");
                cachedAt = -1; cachedLength = 0;
                while (count > 0)
                {
                    token.ThrowIfCancellationRequested(); int size = Math.Min(scratch.Length, count);
                    range.Read(at, scratch, size); writer.Write(scratch, 0, size); at += size; count -= size;
                }
            }
            internal bool Equal(int at, int count, byte[] other, int otherAt, int otherCount)
            {
                if (count != otherCount) return false;
                if (bytes != null) return BundleMeshSchemaUpdater.Equal(bytes, at, count, other, otherAt, otherCount);
                Require(at >= 0 && count >= 0 && at <= Length - count, "Truncated Mesh object field.");
                cachedAt = -1; cachedLength = 0;
                while (count > 0)
                {
                    token.ThrowIfCancellationRequested(); int size = Math.Min(scratch.Length, count);
                    range.Read(at, scratch, size);
                    for (int i = 0; i < size; i++) if (scratch[i] != other[otherAt + i]) return false;
                    at += size; otherAt += size; count -= size;
                }
                return true;
            }
        }
        // Bounded schema walk: fixed primitive structs (including forty-byte BlendShapeVertex) are
        // skipped as raw ranges. No vector/vertex/shape is expanded into managed value-field objects.
        private sealed class MeshCursor
        {
            private readonly MeshData bytes; private readonly CancellationToken token; private int budget = 100000;
            internal int At, Submeshes; internal long Vertices;
            internal MeshCursor(MeshData bytes, CancellationToken token) { this.bytes = bytes; this.token = token; }
            internal void Walk(AssetTypeTemplateField t, int depth, string path)
            {
                token.ThrowIfCancellationRequested(); Require(--budget >= 0 && depth <= 64, "Mesh field/depth budget exceeded.");
                if (t.IsArray)
                {
                    Require(t.Children.Count == 2, "Unsupported Mesh array schema."); int count = Number(); Require(count >= 0, "Negative Mesh array length.");
                    if (path == "m_SubMeshes/Array") Submeshes = count;
                    if (path == "m_Shapes/vertices/Array") Vertices = count;
                    int width = FixedWidth(t.Children[1], depth + 1);
                    if (width > 0) Skip(checked((long)width * count));
                    else { Require(count <= budget, "Mesh complex-array budget exceeded."); for (int i = 0; i < count; i++) Walk(t.Children[1], depth + 1, path + "/data"); }
                }
                else if (t.ValueType == AssetValueType.String) { Skip(Number()); Align(); }
                else if (t.ValueType == AssetValueType.None)
                { Require(t.Children.Count > 0, "Unknown zero-width Mesh field."); foreach (var child in t.Children) Walk(child, depth + 1, path + "/" + child.Name); }
                else { int width = Width(t.ValueType); Require(width > 0 && t.Children.Count == 0, "Unknown Mesh primitive field."); Skip(width); }
                if (t.IsAligned) Align();
            }
            private int Number() { int at = At; Skip(4); return bytes.Int32(at); }
            private void Align() => Skip((4 - (At & 3)) & 3);
            private void Skip(long count) { Require(count >= 0 && count <= bytes.Length - At, "Truncated Mesh object field."); At += (int)count; }
            private static int FixedWidth(AssetTypeTemplateField t, int depth)
            {
                if (depth > 64 || t.IsAligned || t.IsArray || t.ValueType == AssetValueType.String) return 0;
                int primitive = Width(t.ValueType); if (primitive > 0) return t.Children.Count == 0 ? primitive : 0;
                if (t.ValueType != AssetValueType.None || t.Children.Count == 0) return 0;
                int sum = 0; foreach (var child in t.Children) { int n = FixedWidth(child, depth + 1); if (n == 0) return 0; sum = checked(sum + n); } return sum;
            }
            private static int Width(AssetValueType t)
            {
                switch (t)
                {
                    case AssetValueType.Int8: case AssetValueType.UInt8: case AssetValueType.Bool: return 1;
                    case AssetValueType.Int16: case AssetValueType.UInt16: return 2;
                    case AssetValueType.Int32: case AssetValueType.UInt32: case AssetValueType.Float: return 4;
                    case AssetValueType.Int64: case AssetValueType.UInt64: case AssetValueType.Double: return 8;
                    default: return 0;
                }
            }
        }
        private static BundleFileInstance Load(AssetsManager manager, byte[] bytes, long limit, CancellationToken token,
            List<ReaderOverride> sourceReaders = null)
        {
            Require(bytes.Length >= 32 && bytes.Take(8).SequenceEqual(Encoding.ASCII.GetBytes("UnityFS\0")), "Only UnityFS bundles are supported for Mesh preprocessing.");
            using (var reader = new AssetsFileReader(new MemoryStream(bytes, false)))
            {
                var header = new AssetBundleHeader(); header.Read(reader);
                Require((header.Version == 6 || header.Version == 7 || header.Version == 8)
                    && header.FileStreamHeader.TotalFileSize == bytes.Length
                    && header.FileStreamHeader.DecompressedSize <= 32 * 1024 * 1024
                    && header.FileStreamHeader.CompressedSize <= bytes.Length, "Invalid or unsupported UnityFS header.");
            }
            var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "mesh-schema-update", false);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in bundle.file.BlockAndDirInfo.DirectoryInfos) Require(names.Add(member.Name), "Duplicate archive member identity.");
            Require(bundle.file.BlockAndDirInfo.BlockInfos.Sum(b => (long)b.DecompressedSize) <= limit, "Mesh-updater expanded input exceeds its budget.");
            bundle = BundleScriptStripper.UnpackBundle(manager, bundle, limit, token, "Mesh archive unpack");
            if (sourceReaders != null)
            {
                var canonical = BundleScriptVerificationStream.TryForCanonicalSource(bytes, bundle.file, limit, token);
                if (canonical != null)
                {
                    var replacement = new AssetsFileReader(canonical);
                    sourceReaders.Add(new ReaderOverride { Bundle = bundle, Original = bundle.file.DataReader, Replacement = replacement });
                    bundle.file.DataReader = replacement;
                }
            }
            for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++) { token.ThrowIfCancellationRequested(); SerializedMemberValidation.Validate(bundle.file, i); }
            return bundle;
        }
        private static BundleScriptStripper.ObjectSpan MemberRange(AssetBundleFile bundle, int index)
        {
            bundle.GetFileRange(index, out long start, out long size);
            return BundleScriptStripper.ObjectSpan.Range(bundle.DataReader.BaseStream, start, size);
        }
        private static byte[] WriteType(TypeTreeType type, AssetsFile file)
        { using (var stream = new MemoryStream()) { using (var writer = new AssetsFileWriter(stream)) type.Write(writer, file.Header.Version, file.Metadata.TypeTreeEnabled); return stream.ToArray(); } }
        private static byte[] WriteMetadata(AssetsFile file)
        { using (var stream = new MemoryStream()) { using (var writer = new AssetsFileWriter(stream)) file.Metadata.Write(writer, file.Header.Version); return stream.ToArray(); } }
        private static bool Equal(byte[] a, int at, int length, byte[] b, int bt, int size)
        { if (length != size) return false; for (int i = 0; i < length; i++) if (a[at + i] != b[bt + i]) return false; return true; }
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
    }
}
