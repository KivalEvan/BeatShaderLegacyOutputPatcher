using System;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal static partial class OriginalReadableMeshProjection
    {
        internal sealed class Info
        {
            internal readonly int ReadableByteOffset, KeepIndicesByteOffset, KeepVerticesByteOffset, SubmeshCount;
            internal readonly long VertexCount;
            internal readonly bool IsReadable, KeepIndices, KeepVertices;
            internal Info(int offset, int indicesOffset, int verticesOffset, bool readable, bool keepIndices, bool keepVertices, int submeshes, long vertices)
            { ReadableByteOffset = offset; KeepIndicesByteOffset = indicesOffset; KeepVerticesByteOffset = verticesOffset; IsReadable = readable;
                KeepIndices = keepIndices; KeepVertices = keepVertices; SubmeshCount = submeshes; VertexCount = vertices; }
        }

        internal static byte[] Create(AssetTypeTemplateField template, byte[] source,
            bool bigEndian, int maximumBytes, int maximumFields, CancellationToken token = default)
        {
            var info = Inspect(template, source, bigEndian, maximumBytes, maximumFields, token);
            Require(!info.IsReadable, "A readable Mesh derivative requires an exact unreadable source.");
            var projected = (byte[])source.Clone();
            projected[info.ReadableByteOffset] = 1;
            projected[info.KeepIndicesByteOffset] = 1;
            projected[info.KeepVerticesByteOffset] = 1;
            Validate(template, source, projected, bigEndian, maximumBytes, maximumFields, token);
            return projected;
        }

        internal static void Validate(AssetTypeTemplateField template, byte[] source, byte[] projected,
            bool bigEndian, int maximumBytes, int maximumFields, CancellationToken token = default)
        {
            var original = Inspect(template, source, bigEndian, maximumBytes, maximumFields, token);
            var copy = Inspect(template, projected, bigEndian, maximumBytes, maximumFields, token);
            Require(!original.IsReadable && copy.IsReadable && copy.KeepIndices && copy.KeepVertices && source.Length == projected.Length
                && original.ReadableByteOffset == copy.ReadableByteOffset && original.KeepIndicesByteOffset == copy.KeepIndicesByteOffset
                && original.KeepVerticesByteOffset == copy.KeepVerticesByteOffset,
                "The private Mesh must enable readability and retain its CPU index and vertex buffers.");
            for (int index = 0; index < source.Length; index++)
            {
                if ((index & 65535) == 0) token.ThrowIfCancellationRequested();
                Require(index == original.ReadableByteOffset || index == original.KeepIndicesByteOffset
                    || index == original.KeepVerticesByteOffset || source[index] == projected[index],
                    "A readable Mesh derivative changed a byte outside its exact readability and CPU-retention fields.");
            }
        }

        internal static Info Inspect(AssetTypeTemplateField template, byte[] bytes, bool bigEndian,
            int maximumBytes, int maximumFields, CancellationToken token = default)
        {
            if (template == null || bytes == null) throw new ArgumentNullException();
            Require(template.Type == "Mesh" && bytes.Length > 0 && bytes.Length <= maximumBytes && maximumFields > 0,
                "The readable Mesh payload lacks its bounded authentic Mesh template.");
            token.ThrowIfCancellationRequested();
            int readableAt = -1, keepIndicesAt = -1, keepVerticesAt = -1, submeshes = -1; long vertices = -1;
            OriginalContentStreamReader.Scan(bytes, 0, bytes.Length, bigEndian, template, 43, maximumFields,
                (field, path, offset, size) => { }, primitiveScalar: (field, type, start, end) => {
                    if (field == "/m_IsReadable")
                    {
                        Require(readableAt < 0 && type.ValueType == AssetValueType.Bool && end - start == 1 && bytes[start] <= 1,
                            "The authentic root Mesh readability field is absent, ambiguous or noncanonical.");
                        readableAt = start;
                    }
                    else if (field == "/m_KeepIndices")
                    {
                        Require(keepIndicesAt < 0 && type.ValueType == AssetValueType.Bool && end - start == 1 && bytes[start] <= 1,
                            "The authentic root Mesh index-retention field is absent, ambiguous or noncanonical.");
                        keepIndicesAt = start;
                    }
                    else if (field == "/m_KeepVertices")
                    {
                        Require(keepVerticesAt < 0 && type.ValueType == AssetValueType.Bool && end - start == 1 && bytes[start] <= 1,
                            "The authentic root Mesh vertex-retention field is absent, ambiguous or noncanonical.");
                        keepVerticesAt = start;
                    }
                    else if (field == "/m_VertexData/m_VertexCount")
                    {
                        Require(vertices < 0 && end - start == 4 && (type.ValueType == AssetValueType.UInt32
                            || type.ValueType == AssetValueType.Int32), "The Mesh vertex-count scalar is ambiguous or unsupported.");
                        vertices = Word(bytes, start, bigEndian);
                        Require(type.ValueType != AssetValueType.Int32 || vertices <= int.MaxValue, "The Mesh vertex count is negative.");
                    }
                    else if (field == "/m_SubMeshes/Array/size")
                    {
                        Require(submeshes < 0 && end - start == 4 && type.ValueType == AssetValueType.Int32,
                            "The Mesh submesh-count scalar is ambiguous or unsupported.");
                        uint count = Word(bytes, start, bigEndian);
                        Require(count <= int.MaxValue, "The Mesh submesh count is negative."); submeshes = (int)count;
                    }
                });
            Require(readableAt >= 0 && keepIndicesAt >= 0 && keepVerticesAt >= 0 && vertices >= 0 && submeshes >= 0,
                "The authentic Mesh lacks its complete unique root readability, CPU-retention, vertex-count or submesh-count fields.");
            token.ThrowIfCancellationRequested();
            return new Info(readableAt, keepIndicesAt, keepVerticesAt, bytes[readableAt] == 1,
                bytes[keepIndicesAt] == 1, bytes[keepVerticesAt] == 1, submeshes, vertices);
        }

        private static uint Word(byte[] bytes, int at, bool bigEndian)
        {
            uint value = 0;
            for (int index = 0; index < 4; index++) value = (value << 8) | bytes[at + (bigEndian ? index : 3 - index)];
            return value;
        }
        private static void Require(bool condition, string message) => OriginalContentArchive.Require(condition, message);
    }
}
