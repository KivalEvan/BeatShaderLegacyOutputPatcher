using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>Inspects or isolates a standalone AssetBundle's UnityFS mount name.</summary>
    /// <remarks>Use the logical prepared archive for shader reports and addresses. A successful isolation only
    /// changes the physical archive member names and proven resource paths used when Unity mounts the bytes.</remarks>
    public static class StandaloneNativeBundleMount
    {
        private const int MaximumArchiveBytes = 512 * 1024 * 1024;
        private const int MaximumMembers = 64;

        /// <summary>Reads a single standard CAB name from the directory without decoding asset payloads.</summary>
        /// <returns>The mount name, or null if this archive layout has no recognized single CAB.</returns>
        public static string ReadCabName(byte[] input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            try
            {
                var directory = OriginalContentArchive.ReadDirectory(input, MaximumArchiveBytes, MaximumMembers);
                return FindSerializedMember(directory)?.Name;
            }
            catch (Exception error) when (IsUnsupportedArchive(error)) { return null; }
        }

        /// <summary>Creates a deterministic native mount copy for a proved standalone archive.</summary>
        /// <remarks>Run during load preparation after finding a collision. Keep the input bytes stable for the call.
        /// On rejection, Bytes, Sha256 and CabName are null. Cancellation propagates.</remarks>
        public static (byte[] Bytes, string Sha256, string CabName, int Streams, string Rejection) TryCreate(
            byte[] input, CancellationToken token = default)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            token.ThrowIfCancellationRequested();
            using var measure = ConversionMeasurements.BeginSpan("preparation.native-mount-identity");
            try
            {
                var members = OriginalContentArchive.Read(input, MaximumArchiveBytes, MaximumMembers);
                var serialized = FindSerializedMember(members);
                if (serialized == null) return (null, null, null, 0, "The archive has no standard standalone CAB");
                string oldName = serialized.Name;
                string inputHash = PreviewNativeConsumerArchive.Hash(input);
                string newName = "CAB-" + PreviewNativeConsumerArchive.Hash(
                    Encoding.UTF8.GetBytes("ShaderConversion.StandaloneMount.v1\0" + inputHash)).Substring(0, 32);
                if (string.Equals(newName, oldName, StringComparison.OrdinalIgnoreCase))
                    return (null, null, null, 0, "Private CAB identity collides with the input");
                var resources = new Dictionary<string, OriginalContentArchive.Member>(StringComparer.Ordinal);
                for (int index = 0; index < members.Count; index++)
                {
                    if (ReferenceEquals(members[index], serialized)) continue;
                    var resource = members[index];
                    if ((resource.Flags & 4) != 0 ||
                        (resource.Name != oldName + ".resS" && resource.Name != oldName + ".resource"))
                        return (null, null, null, 0, "Unexpected serialized or resource member");
                    resources.Add(resource.Name, resource);
                }

                var file = new AssetsFile();
                byte[] updated = null;
                int streamCount = 0;
                try
                {
                    file.Read(new MemoryStream(serialized.Bytes, false));
                    // Version 17 uses 32-bit stream offsets. ReadUnsigned and the same
                    // byte-for-byte typed stream-owner check cover those fields.
                    if ((file.Header.Version != 17 && file.Header.Version != 21 && file.Header.Version != 22)
                        || !file.Metadata.TypeTreeEnabled)
                        return (null, null, null, 0, "Unsupported serialized format or missing embedded types");
                    foreach (var external in file.Metadata.Externals)
                    {
                        if (!OriginalRequiredShaderGraphConverter.TryGetBuiltInResourceKind(
                            (int)external.Type, external.OriginalPathName, out _))
                            return (null, null, null, 0, "The layout has a non-built-in dependency");
                    }

                    var ownerTypes = new Dictionary<int, AssetTypeTemplateField>();
                    byte[] cabToken = Encoding.ASCII.GetBytes(oldName);
                    var editedOffsets = new HashSet<int>();
                    foreach (var info in file.AssetInfos)
                    {
                        token.ThrowIfCancellationRequested();
                        int start = checked((int)info.GetAbsoluteByteOffset(file));
                        int length = checked((int)info.ByteSize);
                        Require(start >= file.Header.DataOffset && start <= serialized.Bytes.Length - length,
                            "Object outside serialized member");
                        if (Find(serialized.Bytes, cabToken, start, length) < 0) continue;

                        int classId = info.GetTypeId(file);
                        if (!ownerTypes.TryGetValue(info.TypeIdOrIndex, out var template))
                        {
                            template = new AssetTypeTemplateField();
                            template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                            ownerTypes.Add(info.TypeIdOrIndex, template);
                        }
                        string field = classId == 83 ? "m_Resource.m_Source" :
                            classId == 329 ? "m_ExternalResources.m_Source" : "m_StreamData.path";
                        Require(PreparedSerializedFile.IsSupportedStreamOwner(classId, template.Type, field),
                            "The original CAB identity is used outside a known stream owner");

                        var original = new byte[length];
                        Buffer.BlockCopy(serialized.Bytes, start, original, 0, length);
                        using var reader = new AssetsFileReader(new MemoryStream(original, false)) { BigEndian = file.Header.Endianness };
                        var owner = template.MakeValue(reader);
                        Require(reader.Position == length && owner.WriteToByteArray(file.Header.Endianness).SequenceEqual(original),
                            "Stream owner cannot round-trip exactly");
                        int dot = field.IndexOf('.');
                        var stream = owner[field.Substring(0, dot)];
                        var pathField = stream[field.Substring(dot + 1)];
                        Require(!stream.IsDummy && !pathField.IsDummy &&
                            pathField.TemplateField.ValueType == AssetValueType.String, "Unknown stream path schema");
                        string path = pathField.AsString;
                        string prefix = "archive:/" + oldName + "/";
                        bool qualified = path.StartsWith(prefix, StringComparison.Ordinal);
                        string name = qualified ? path.Substring(prefix.Length) : path;
                        Require(resources.TryGetValue(name, out var target), "Stream does not resolve to the exact local resource");
                        bool streamingInfo = field == "m_StreamData.path";
                        Require(stream.TemplateField.Type == (streamingInfo ? "StreamingInfo" : "StreamedResource"), "Unknown stream schema");
                        ulong offset = ReadUnsigned(stream[streamingInfo ? "offset" : "m_Offset"]);
                        ulong size = ReadUnsigned(stream[streamingInfo ? "size" : "m_Size"]);
                        Require(offset <= (ulong)target.Bytes.LongLength && size <= (ulong)target.Bytes.LongLength - offset,
                            "Stream range outside the exact local resource");
                        string resourceName = newName + name.Substring(oldName.Length);
                        string mapped = qualified ? "archive:/" + newName + "/" + resourceName : resourceName;
                        byte[] oldPath = Encoding.ASCII.GetBytes(path), newPath = Encoding.ASCII.GetBytes(mapped);
                        int at = Find(original, oldPath, 0, original.Length);
                        Require(at >= 0 && Find(original, oldPath, at + oldPath.Length, original.Length - at - oldPath.Length) < 0
                            && oldPath.Length == newPath.Length && editedOffsets.Add(start + at), "Ambiguous serialized stream path");
                        Buffer.BlockCopy(newPath, 0, original, at, newPath.Length);
                        pathField.AsString = mapped;
                        Require(owner.WriteToByteArray(file.Header.Endianness).SequenceEqual(original),
                            "Typed edit changed bytes outside the stream path");
                        if (updated == null) updated = (byte[])serialized.Bytes.Clone();
                        Buffer.BlockCopy(newPath, 0, updated, start + at, newPath.Length);
                        streamCount++;
                    }

                    Require(Find(updated ?? serialized.Bytes, cabToken, 0, serialized.Bytes.Length) < 0,
                        "An unverified old CAB reference remains in serialized data");
                }
                finally { file.Reader?.Dispose(); }

                token.ThrowIfCancellationRequested();
                serialized.Name = newName;
                if (updated != null) serialized.Bytes = updated;
                foreach (var resource in resources.Values)
                    resource.Name = newName + resource.Name.Substring(oldName.Length);

                byte[] bytes = OriginalPreviewArchiveWriter.Write(input, members, MaximumArchiveBytes, MaximumArchiveBytes, MaximumMembers);
                token.ThrowIfCancellationRequested();
                return (bytes, PreviewNativeConsumerArchive.Hash(bytes), newName, streamCount, null);
            }
            catch (Exception error) when (IsUnsupportedArchive(error))
            {
                return (null, null, null, 0, error.Message);
            }
        }

        private static bool IsUnsupportedArchive(Exception error)
            => error is InvalidDataException || error is IOException || error is NotSupportedException
                || error is OverflowException || error is DecoderFallbackException;

        private static OriginalContentArchive.Member FindSerializedMember(List<OriginalContentArchive.Member> members)
        {
            OriginalContentArchive.Member serialized = null;
            foreach (var member in members)
            {
                if ((member.Flags & 4) == 0) continue;
                if (serialized != null || !IsCabName(member.Name)) return null;
                serialized = member;
            }
            return serialized;
        }

        private static bool IsCabName(string name)
        {
            if (name.Length != 36 || !name.StartsWith("CAB-", StringComparison.Ordinal)) return false;
            for (int index = 4; index < name.Length; index++)
            {
                char c = name[index];
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F'))
                    return false;
            }
            return true;
        }

        private static ulong ReadUnsigned(AssetTypeValueField value)
        {
            Require(!value.IsDummy, "Missing stream range");
            switch (value.TemplateField.ValueType)
            {
                case AssetValueType.UInt32: return value.AsUInt;
                case AssetValueType.UInt64: return value.AsULong;
                default: throw new InvalidDataException("Stream range is not unsigned");
            }
        }

        private static int Find(byte[] input, byte[] pattern, int start, int length)
        {
            int last = start + length - pattern.Length;
            while (start <= last)
            {
                int offset = Array.IndexOf(input, pattern[0], start, last - start + 1);
                if (offset < 0) return -1;
                int index = 1;
                while (index < pattern.Length && input[offset + index] == pattern[index]) index++;
                if (index == pattern.Length) return offset;
                start = offset + 1;
            }
            return -1;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
    }
}
