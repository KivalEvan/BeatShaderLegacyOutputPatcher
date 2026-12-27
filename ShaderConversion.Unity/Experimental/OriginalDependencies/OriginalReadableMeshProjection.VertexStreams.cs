using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal static partial class OriginalReadableMeshProjection
    {
        private const int VertexStreamAlignment = 16;
        private const int HashBlockBytes = 64 * 1024;

        internal sealed class VertexStorage
        {
            internal readonly ArraySegment<byte> Bytes;
            internal readonly PreparedPartitionMeshVertexStream[] Streams;
            internal VertexStorage(ArraySegment<byte> bytes, PreparedPartitionMeshVertexStream[] streams)
            { Bytes = bytes; Streams = streams; }
        }

        // VertexData v3 reconstructs streams from canonical channel order and aligns
        // each following stream to sixteen bytes. This matches the source reader and
        // the updater's existing stream-extent qualification; no vertex is decoded.
        internal static PreparedPartitionMeshVertexStream[] ReadVertexStreams(AssetTypeTemplateField template,
            byte[] payload, bool bigEndian, int maximumBytes, int maximumFields,
            Func<string, ulong, uint, ArraySegment<byte>> resource, CancellationToken token = default)
            => ReadVertexStorage(template, payload, bigEndian, maximumBytes, maximumFields, resource, token).Streams;

        internal static VertexStorage ReadVertexStorage(AssetTypeTemplateField template,
            byte[] payload, bool bigEndian, int maximumBytes, int maximumFields,
            Func<string, ulong, uint, ArraySegment<byte>> resource, CancellationToken token = default)
        {
            if (template == null || payload == null || resource == null) throw new ArgumentNullException();
            VertexRequire(!bigEndian && template.Type == "Mesh" && payload.Length > 0 && payload.Length <= maximumBytes
                && maximumFields > 0, "Partition vertex receipts require a bounded little-endian Mesh payload.");
            var vertex = template.Children.Where(field => field.Name == "m_VertexData").ToArray();
            VertexRequire(vertex.Length == 1 && vertex[0].Type == "VertexData" && vertex[0].Version == 3
                && vertex[0].Children.Select(field => field.Name).SequenceEqual(new[] { "m_VertexCount", "m_Channels", "m_DataSize" }),
                "Partition vertex receipts require the canonical VertexData v3 channel/byte-array layout.");
            var data = vertex[0].Children.Single(field => field.Name == "m_DataSize");
            VertexRequire(data.Type == "TypelessData" && data.ValueType == AssetValueType.ByteArray && data.IsArray
                && data.Children.Count == 2 && data.Children[0].Name == "size" && data.Children[0].ValueType == AssetValueType.Int32,
                "Partition vertex bytes require their canonical direct TypelessData array schema.");
            int compression = -1, vertices = -1, inlineAt = -1, inlineCount = -1, channelsAt = -1, channelCount = -1;
            string streamPath = null; ulong streamOffset = 0; uint streamSize = 0;
            OriginalContentStreamReader.Scan(payload, 0, payload.Length, bigEndian, template, 43, maximumFields,
                (field, path, offset, size) => {
                    token.ThrowIfCancellationRequested();
                    VertexRequire(field == "m_StreamData.path" && streamPath == null,
                        "Partition vertex bytes have an ambiguous external stream declaration.");
                    streamPath = path; streamOffset = offset; streamSize = size;
                }, primitiveArray: (field, element, start, end, count) => {
                    token.ThrowIfCancellationRequested();
                    if (field == "/m_VertexData/m_Channels/Array")
                    {
                        VertexRequire(channelsAt < 0 && element.Type == "ChannelInfo" && element.Version == 1
                            && !element.IsArray && !element.IsAligned && element.Children.Count == 4
                            && element.Children.Select(child => child.Name).SequenceEqual(new[] { "stream", "offset", "format", "dimension" })
                            && element.Children.All(child => child.ValueType == AssetValueType.UInt8
                                && !child.IsAligned && !child.IsArray && child.Children.Count == 0)
                            && end - start == checked(count * 4),
                            "Partition vertex channels lack their exact four-byte source descriptor schema.");
                        channelsAt = start; channelCount = count;
                    }
                    else if (field == "/m_VertexData/m_DataSize")
                    {
                        VertexRequire(inlineAt < 0 && element.ValueType == AssetValueType.UInt8
                            && !element.IsArray && !element.IsAligned && element.Children.Count == 0 && end - start == count,
                            "Partition vertex data lacks its exact uncompressed byte-array schema.");
                        inlineAt = start; inlineCount = count;
                    }
                }, primitiveScalar: (field, type, start, end) => {
                    token.ThrowIfCancellationRequested();
                    if (field == "/m_MeshCompression")
                    {
                        VertexRequire(compression < 0 && type.ValueType == AssetValueType.UInt8 && end - start == 1,
                            "Partition vertex receipts require one authentic Mesh compression scalar.");
                        compression = payload[start];
                    }
                    else if (field == "/m_VertexData/m_VertexCount")
                    {
                        VertexRequire(vertices < 0 && (type.ValueType == AssetValueType.UInt32 || type.ValueType == AssetValueType.Int32)
                            && end - start == 4 && Word(payload, start, bigEndian) <= int.MaxValue,
                            "Partition vertex count is absent, ambiguous or outside its bounded source layout.");
                        vertices = (int)Word(payload, start, bigEndian);
                    }
                });
            VertexRequire(compression == 0 && vertices >= 0 && channelsAt >= 0 && inlineAt >= 0,
                "Partition vertex receipts require complete uncompressed source vertex metadata.");

            var strides = new List<int>();
            for (int channel = 0; channel < channelCount; channel++)
            {
                token.ThrowIfCancellationRequested();
                int at = checked(channelsAt + channel * 4);
                int stream = payload[at], offset = payload[at + 1], format = payload[at + 2], dimension = payload[at + 3] & 0xf;
                if (dimension == 0)
                    continue;
                VertexRequire(Enum.IsDefined(typeof(VertexAttribute), channel) && stream <= 3 && dimension <= 4,
                    "Partition vertex channels require recognized native attributes, streams and component counts.");
                while (strides.Count <= stream) strides.Add(0);
                int width = checked(VertexComponentBytes(format) * dimension);
                VertexRequire(offset == strides[stream],
                    "Partition vertex channels require their exact contiguous source semantic order.");
                strides[stream] = checked(strides[stream] + width);
            }
            VertexRequire(strides.Count != 0, "Partition vertex receipts require a declared native vertex stream.");
            var bytes = streamPath == null ? new ArraySegment<byte>(payload, inlineAt, inlineCount)
                : resource(streamPath, streamOffset, streamSize);
            VertexRequire(streamPath == null || inlineCount == 0,
                "Partition vertex bytes cannot combine inline data and an external stream.");
            VertexRequire(bytes.Array != null && bytes.Count <= maximumBytes,
                "Partition vertex bytes are outside their authenticated bounded source span.");
            var result = new List<PreparedPartitionMeshVertexStream>();
            long cursor = 0;
            for (int stream = 0; stream < strides.Count; stream++)
            {
                token.ThrowIfCancellationRequested();
                long byteCount = (long)vertices * strides[stream];
                VertexRequire(byteCount <= maximumBytes, "Partition vertex stream exceeds the source byte budget.");
                int count = checked((int)byteCount);
                if (strides[stream] != 0) cursor = checked((cursor + VertexStreamAlignment - 1) & ~(VertexStreamAlignment - 1L));
                VertexRequire(cursor <= bytes.Count && count <= bytes.Count - cursor,
                    "Partition vertex stream extents exceed the exact source byte span.");
                result.Add(new PreparedPartitionMeshVertexStream(stream, strides[stream], count,
                    HashVertexRange(bytes.Array, checked(bytes.Offset + (int)cursor), count, token)));
                cursor = checked(cursor + count);
            }
            VertexRequire(cursor == bytes.Count,
                "Partition vertex stream extents do not consume the exact source vertex bytes.");
            return new VertexStorage(bytes, result.ToArray());
        }

        private static int VertexComponentBytes(int format)
        {
            switch ((VertexAttributeFormat)format)
            {
                case VertexAttributeFormat.Float32: case VertexAttributeFormat.UInt32: case VertexAttributeFormat.SInt32: return 4;
                case VertexAttributeFormat.Float16: case VertexAttributeFormat.UNorm16: case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16: case VertexAttributeFormat.SInt16: return 2;
                case VertexAttributeFormat.UNorm8: case VertexAttributeFormat.SNorm8:
                case VertexAttributeFormat.UInt8: case VertexAttributeFormat.SInt8: return 1;
                default: throw new NotSupportedException("Partition vertex channels have an unqualified native component format.");
            }
        }

        internal static string HashVertexRange(byte[] bytes, int offset, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var sha = SHA256.Create())
            {
                int end = checked(offset + count);
                for (int at = offset; at < end;)
                {
                    token.ThrowIfCancellationRequested();
                    int block = Math.Min(HashBlockBytes, end - at);
                    sha.TransformBlock(bytes, at, block, null, 0); at += block;
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static void VertexRequire(bool condition, string message)
        { if (!condition) throw new NotSupportedException(message); }
    }
}
