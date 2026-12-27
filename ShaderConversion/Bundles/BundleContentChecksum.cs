using System;
using System.IO;
using System.Threading;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion
{
    /// <summary>Computes Unity's content checksum for supported UnityFS bundles.</summary>
    public static class BundleContentChecksum
    {
        private const int MaximumMembers = 4096;

        /// <summary>Computes the CRC-32 of expanded directory member bytes in physical offset order.</summary>
        /// <remarks>Archive headers and padding between members are excluded. Keep the input stable for the
        /// duration of this synchronous call. Unity interprets a zero CRC argument as disabling validation.</remarks>
        /// <param name="bundleBytes">The complete UnityFS archive.</param>
        /// <param name="maximumExpandedBytes">Upper bound on expanded block data. The default is 512 MiB.</param>
        /// <param name="cancellationToken">Cancels verification and decoding between blocks or within large members.</param>
        /// <exception cref="InvalidDataException">The archive is malformed or exceeds the expanded data or directory bounds.</exception>
        /// <exception cref="NotSupportedException">The UnityFS storage convention is unsupported.</exception>
        public static uint ComputeCrc32(byte[] bundleBytes, int maximumExpandedBytes = 512 * 1024 * 1024,
            CancellationToken cancellationToken = default)
        {
            if (bundleBytes == null) throw new ArgumentNullException(nameof(bundleBytes));
            if (maximumExpandedBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumExpandedBytes));
            cancellationToken.ThrowIfCancellationRequested();
            return OriginalConversionArchiveReader.ComputeContentCrc32(bundleBytes, maximumExpandedBytes, MaximumMembers, cancellationToken);
        }

        internal static Stream VerifyCrc32ForLoad(byte[] bundleBytes, int maximumExpandedBytes, uint expectedCrc32,
            CancellationToken cancellationToken)
            => OriginalConversionArchiveReader.VerifyContentCrc32ForLoad(bundleBytes, maximumExpandedBytes, MaximumMembers,
                expectedCrc32, cancellationToken);

        internal sealed class Accumulator
        {
            private const int ChunkBytes = 64 * 1024;
            private static readonly uint[] Table = CreateTable();
            private readonly CancellationToken token;
            private uint state = uint.MaxValue;

            internal Accumulator(CancellationToken token) => this.token = token;

            internal uint Value => ~state;

            internal void Append(byte[] bytes, int offset, int count)
            {
                int end = offset + count;
                uint crc = state;
                while (offset < end)
                {
                    token.ThrowIfCancellationRequested();
                    int chunkEnd = offset + Math.Min(ChunkBytes, end - offset);
                    for (; offset < chunkEnd; offset++)
                        crc = Table[(byte)(crc ^ bytes[offset])] ^ (crc >> 8);
                }
                state = crc;
            }

            private static uint[] CreateTable()
            {
                const uint polynomial = 0xedb88320;
                var table = new uint[256];
                for (uint i = 0; i < table.Length; i++)
                {
                    uint entry = i;
                    for (int bit = 0; bit < 8; bit++)
                        entry = (entry >> 1) ^ ((entry & 1) == 0 ? 0 : polynomial);
                    table[i] = entry;
                }
                return table;
            }
        }
    }
}
