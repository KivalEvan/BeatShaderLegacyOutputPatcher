using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal static partial class OriginalReadableMeshProjection
    {
        internal static byte[] CreateInline(AssetTypeTemplateField template, byte[] source, bool bigEndian,
            VertexStorage storage, int maximumBytes, int maximumFields, CancellationToken token = default)
            => InlineProjection(template, source, null, bigEndian, storage, maximumBytes, maximumFields, token);

        internal static void ValidateInline(AssetTypeTemplateField template, byte[] source, byte[] projected,
            bool bigEndian, VertexStorage storage, int maximumBytes, int maximumFields, CancellationToken token = default)
        {
            if (projected == null) throw new ArgumentNullException(nameof(projected));
            InlineProjection(template, source, projected, bigEndian, storage, maximumBytes, maximumFields, token);
        }

        private sealed class StorageField
        {
            internal int Start, Length;
            internal AssetTypeTemplateField Template;
        }
        private sealed class StorageEdit
        {
            internal int Start, Length, ResultLength;
            internal byte[] Replacement;
            internal bool Vertex;
        }

        private static byte[] InlineProjection(AssetTypeTemplateField template, byte[] source, byte[] projected,
            bool bigEndian, VertexStorage storage, int maximumBytes, int maximumFields, CancellationToken token)
        {
            if (storage == null || storage.Bytes.Array == null) throw new ArgumentNullException(nameof(storage));
            token.ThrowIfCancellationRequested();
            Require(!bigEndian, "Private inline vertex storage requires the qualified little-endian source layout.");
            var original = Inspect(template, source, bigEndian, maximumBytes, maximumFields, token);
            Require(!original.IsReadable, "A private inline Mesh requires its exact unreadable source.");
            StorageField inline = null, streamed = null;
            OriginalContentStreamReader.Scan(source, 0, source.Length, bigEndian, template, 43, maximumFields,
                (field, path, offset, size) => { }, fieldSpan: (field, type, start, end) => {
                    token.ThrowIfCancellationRequested();
                    if (field == "/m_VertexData/m_DataSize")
                    {
                        Require(inline == null && type.Type == "TypelessData" && type.IsArray && type.IsAligned
                            && type.ValueType == AssetValueType.ByteArray && start % 4 == 0 && end % 4 == 0,
                            "Private inline Mesh lacks its unique aligned vertex byte-array field.");
                        inline = new StorageField { Start = start, Length = end - start, Template = type };
                    }
                    else if (field == "/m_StreamData")
                    {
                        Require(streamed == null && type.Type == "StreamingInfo" && start % 4 == 0 && end % 4 == 0
                            && type.Children.Count == 3 && (type.Children[0].ValueType == AssetValueType.UInt32
                                || type.Children[0].ValueType == AssetValueType.UInt64),
                            "Private inline Mesh lacks its unique canonical root stream binding.");
                        streamed = new StorageField { Start = start, Length = end - start, Template = type };
                    }
                });
            Require(inline != null && streamed != null, "Private inline Mesh lacks complete source storage spans.");
            long inlineLength = (4L + storage.Bytes.Count + 3) & ~3L;
            Require(inlineLength <= maximumBytes, "Private inline Mesh vertex storage exceeds its byte budget.");
            int emptyStreamLength = (streamed.Template.Children[0].ValueType == AssetValueType.UInt64 ? 8 : 4) + 8;
            var edits = new List<StorageEdit> {
                new StorageEdit { Start = original.ReadableByteOffset, Length = 1, ResultLength = 1, Replacement = new byte[] { 1 } },
                new StorageEdit { Start = original.KeepIndicesByteOffset, Length = 1, ResultLength = 1, Replacement = new byte[] { 1 } },
                new StorageEdit { Start = original.KeepVerticesByteOffset, Length = 1, ResultLength = 1, Replacement = new byte[] { 1 } },
                new StorageEdit { Start = inline.Start, Length = inline.Length, ResultLength = (int)inlineLength, Vertex = true },
                new StorageEdit { Start = streamed.Start, Length = streamed.Length, ResultLength = emptyStreamLength, Replacement = new byte[emptyStreamLength] }
            };
            edits.Sort((a, b) => a.Start.CompareTo(b.Start));
            long length = source.Length;
            int previousEnd = 0;
            foreach (var edit in edits)
            {
                Require(edit.Start >= previousEnd && edit.Length <= source.Length - edit.Start,
                    "Private inline Mesh storage edits overlap or leave the authentic source payload.");
                previousEnd = checked(edit.Start + edit.Length);
                length = checked(length + edit.ResultLength - edit.Length);
            }
            Require(length > 0 && length <= maximumBytes,
                "Private inline Mesh payload growth exceeds the remaining byte budget.");
            Require(projected == null || projected.Length == length,
                "Private inline Mesh differs from its exact source-projected payload size.");
            var result = projected ?? new byte[(int)length];
            int destination = 0;
            void Emit(byte[] bytes, int start, int count)
            {
                for (int at = 0; at < count;)
                {
                    token.ThrowIfCancellationRequested();
                    int block = Math.Min(HashBlockBytes, count - at);
                    if (projected == null) Buffer.BlockCopy(bytes, start + at, result, destination + at, block);
                    else for (int index = 0; index < block; index++)
                        Require(bytes[start + at + index] == result[destination + at + index],
                            "Private inline Mesh changed an unqualified field, framing byte or authenticated vertex byte.");
                    at += block;
                }
                destination = checked(destination + count);
            }
            bool existingInline = ReferenceEquals(storage.Bytes.Array, source) && storage.Bytes.Offset == inline.Start + 4
                && Word(source, inline.Start, false) == storage.Bytes.Count;
            int cursor = 0;
            foreach (var edit in edits)
            {
                Emit(source, cursor, edit.Start - cursor);
                if (!edit.Vertex) Emit(edit.Replacement, 0, edit.ResultLength);
                else if (existingInline)
                {
                    Require(edit.Length == edit.ResultLength, "Retained inline Mesh framing differs from the exact source span.");
                    Emit(source, edit.Start, edit.Length);
                }
                else
                {
                    int count = storage.Bytes.Count;
                    var header = new byte[] { (byte)count, (byte)(count >> 8), (byte)(count >> 16), (byte)(count >> 24) };
                    Emit(header, 0, header.Length);
                    Emit(storage.Bytes.Array, storage.Bytes.Offset, count);
                    Emit(new byte[3], 0, edit.ResultLength - header.Length - count);
                }
                cursor = checked(edit.Start + edit.Length);
            }
            Emit(source, cursor, source.Length - cursor);
            Require(destination == result.Length, "Private inline Mesh did not consume its exact projected payload.");
            var copy = Inspect(template, result, bigEndian, maximumBytes, maximumFields, token);
            Require(copy.IsReadable && copy.KeepIndices && copy.KeepVertices && copy.SubmeshCount == original.SubmeshCount
                && copy.VertexCount == original.VertexCount,
                "Private inline Mesh lost its exact retained geometry counts or CPU storage flags.");
            return result;
        }
    }
}
