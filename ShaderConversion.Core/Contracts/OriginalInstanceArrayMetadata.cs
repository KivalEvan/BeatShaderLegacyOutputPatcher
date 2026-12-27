using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Core
{
    /// <summary>One declared Float32 scalar/vector or matrix member inside an original instance-array element.</summary>
    /// <remarks>This describes byte occupancy only. The source adapter must prove each member's authored or native ownership and exact numeric type.</remarks>
    public sealed class OriginalInstanceArrayField
    {
        private const int Float32SizeBytes = 4;
        private const int MatrixRowSizeBytes = 16;

        /// <summary>Creates an immutable member range. Matrices occupy four Float32 components per row.</summary>
        /// <param name="byteOffset">Original offset within one element, in bytes; must be four-byte aligned.</param>
        /// <param name="componentCount">Declared scalar/vector width, one through four; matrices require four.</param>
        /// <param name="matrixRows">Zero for a scalar/vector, otherwise one through four original sixteen-byte rows.</param>
        /// <exception cref="ArgumentOutOfRangeException">The offset, width or matrix shape is invalid.</exception>
        public OriginalInstanceArrayField(int byteOffset, int componentCount, int matrixRows = 0)
        {
            if (byteOffset < 0 || byteOffset % Float32SizeBytes != 0 || componentCount < 1 || componentCount > 4
                || matrixRows < 0 || matrixRows > 4 || matrixRows != 0 && (componentCount != 4 || byteOffset % MatrixRowSizeBytes != 0))
                throw new ArgumentOutOfRangeException();
            ByteOffset = byteOffset; ComponentCount = componentCount; MatrixRows = matrixRows;
        }
        /// <summary>Original member offset within one element, in bytes.</summary>
        public int ByteOffset { get; }
        /// <summary>Original declared scalar/vector components; four for a matrix row.</summary>
        public int ComponentCount { get; }
        /// <summary>Original matrix row count, or zero for a scalar/vector.</summary>
        public int MatrixRows { get; }
        internal int WordCount => MatrixRows == 0 ? ComponentCount : MatrixRows * 4;
    }

    /// <summary>Typed byte occupancy of exactly two original interleaved Float32 instance-array elements.</summary>
    /// <remarks>Element count two is metadata, not native capacity. All words, including absent/unread fields and padding, remain original data.
    /// This descriptor grants no index proof, native producer, replacement values, source draw bounds or runtime admission.</remarks>
    public sealed class OriginalInstanceArrayMetadata
    {
        // These are the descriptor's existing bounded metadata limits, not native instance capacity.
        private const int ConstantBufferRegisterCount = 15;
        private const int ElementRowSizeBytes = 16;
        private const int MaximumElementStrideBytes = 32768;
        private const int MaximumDeclaredFieldCount = 1024;

        /// <summary>Copies and validates the complete declared member ranges without choosing a measured whole-layout profile.</summary>
        /// <param name="register">Original constant-buffer register, zero through fourteen.</param>
        /// <param name="elementStrideBytes">Original sixteen-byte-aligned element stride, at most 32768 bytes.</param>
        /// <param name="fields">One through 1024 non-null, non-overlapping Float32 member ranges within the element.</param>
        /// <exception cref="ArgumentNullException">The field collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Register, stride or member budget is invalid.</exception>
        /// <exception cref="ArgumentException">Members are absent, overlap or leave the element.</exception>
        public OriginalInstanceArrayMetadata(int register, int elementStrideBytes, IEnumerable<OriginalInstanceArrayField> fields)
        {
            if (register < 0 || register >= ConstantBufferRegisterCount || elementStrideBytes < ElementRowSizeBytes
                || elementStrideBytes > MaximumElementStrideBytes || elementStrideBytes % ElementRowSizeBytes != 0)
                throw new ArgumentOutOfRangeException();
            var members = (fields ?? throw new ArgumentNullException(nameof(fields))).ToArray();
            if (members.Length > MaximumDeclaredFieldCount) throw new ArgumentOutOfRangeException(nameof(fields));
            if (members.Length == 0 || members.Any(field => field == null)) throw new ArgumentException("Original array requires declared member ranges.", nameof(fields));
            var masks = new int[elementStrideBytes / ElementRowSizeBytes];
            foreach (var field in members)
            {
                if ((long)field.ByteOffset + field.WordCount * 4 > elementStrideBytes) throw new ArgumentException("Original member exceeds its element.", nameof(fields));
                for (int word = field.ByteOffset / 4; word < field.ByteOffset / 4 + field.WordCount; word++)
                {
                    int row = word / 4, lane = 1 << (word % 4);
                    if ((masks[row] & lane) != 0) throw new ArgumentException("Original member ranges overlap.", nameof(fields));
                    masks[row] |= lane;
                }
            }
            Register = register; ElementStrideBytes = elementStrideBytes; Fields = Array.AsReadOnly(members);
            DeclaredMasks = Array.AsReadOnly(masks.Concat(masks).ToArray());
        }
        /// <summary>Original constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Original element stride in bytes.</summary>
        public int ElementStrideBytes { get; }
        /// <summary>Original metadata element count; always two.</summary>
        public int ElementCount => 2;
        /// <summary>Complete original group extent in bytes, including every unread word and padding lane.</summary>
        public int ByteSize => ElementStrideBytes * ElementCount;
        /// <summary>Immutable declared member occupancy, including members unused by the compiled program.</summary>
        public IReadOnlyList<OriginalInstanceArrayField> Fields { get; }
        /// <summary>Allowed Float32 member lanes in both original elements. Zero lanes are padding and cannot be read by this proof.</summary>
        public IReadOnlyList<int> DeclaredMasks { get; }
    }
}
