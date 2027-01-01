using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ShaderConversion.URP;

// Unity may keep a directly loaded stream alive for the bundle's entire lifetime.
// Copy just the remaining region so the caller owns its stream again on return.
internal sealed class BundleReader : IDisposable
{
    private const int BlockSize = 64 * 1024;
    private static readonly int Limit = new BundleConversionOptions().MaximumInputBytes;
    private readonly Stream _source;
    private readonly long? _start;
    private byte[] _buffer;
    private List<byte[]>? _blocks;
    private int _used;
    private int _total;

    internal static void CheckLength(long size)
    {
        if (size <= 0 || size > Limit)
            throw new InvalidDataException("Bundle length outside the converter's input limit.");
    }

    private BundleReader(Stream source)
    {
        if (!source.CanRead) throw new ArgumentException("A readable stream is required.", nameof(source));
        _source = source;
        if (source.CanSeek)
        {
            long start = source.Position;
            long size = checked(source.Length - start);
            CheckLength(size);
            _start = start;
            _buffer = new byte[(int)size];
        }
        else _buffer = new byte[Math.Min(BlockSize, Limit)];
    }

    internal static byte[] Read(Stream source, CancellationToken token = default)
    {
        using var reader = new BundleReader(source);
        while (reader.Next(out int count))
        {
            token.ThrowIfCancellationRequested();
            if (!reader.Advance(source.Read(reader._buffer, reader._used, count), count)) break;
        }
        return reader.Finish();
    }

    internal static async Task<byte[]> ReadAsync(Stream source, CancellationToken token)
    {
        using var reader = new BundleReader(source);
        while (reader.Next(out int count))
        {
            token.ThrowIfCancellationRequested();
            int read = await source.ReadAsync(reader._buffer, reader._used, count, token).ConfigureAwait(false);
            if (!reader.Advance(read, count)) break;
        }
        return reader.Finish();
    }

    private bool Next(out int count)
    {
        if (_used == _buffer.Length && !_start.HasValue)
        {
            // Retain full blocks until EOF. One extra byte distinguishes an exact fit
            // from an oversized stream without doubling a nearly full allocation.
            (_blocks ??= new List<byte[]>()).Add(_buffer);
            _buffer = new byte[Math.Min(BlockSize, Limit - _total + 1)];
            _used = 0;
        }
        count = Math.Min(BlockSize, _buffer.Length - _used);
        return count != 0;
    }

    private bool Advance(int read, int requested)
    {
        if ((uint)read > (uint)requested) throw new IOException("Invalid stream read count.");
        if (read == 0)
        {
            if (_start.HasValue) throw new EndOfStreamException("Truncated source bundle.");
            return false;
        }
        _used += read;
        _total += read;
        CheckLength(_total);
        return true;
    }

    private byte[] Finish()
    {
        CheckLength(_total);
        if (_blocks == null && _used == _buffer.Length) return _buffer;
        if (_blocks?.Count == 1 && _used == 0) return _blocks[0];
        var bytes = new byte[_total];
        int offset = 0;
        if (_blocks != null)
            foreach (byte[] block in _blocks)
            {
                Buffer.BlockCopy(block, 0, bytes, offset, block.Length);
                offset += block.Length;
            }
        Buffer.BlockCopy(_buffer, 0, bytes, offset, _used);
        return bytes;
    }

    public void Dispose()
    {
        if (_start.HasValue && _source.Position != _start.Value) _source.Position = _start.Value;
    }
}
