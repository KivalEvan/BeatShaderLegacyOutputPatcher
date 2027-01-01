using System;
using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>Shares exact HC9 shader table encodings across conversions in one caller-owned batch.</summary>
    /// <remarks>Thread-safe. Retains at most 128 tables and 32 MiB of raw and compressed payloads combined.
    /// Dispose at the end of the batch. Calls using a disposed cache continue without caching.</remarks>
    public sealed class ShaderProgramCompressionCache : IDisposable
    {
        private const int MaximumEntries = 128;
        private const int MaximumBytes = 32 * 1024 * 1024;
        private const int MinimumTableBytes = 16 * 1024;
        private const int MaximumTableBytes = 4 * 1024 * 1024;

        private readonly LinkedList<(byte[] Raw, byte[] Packed)> entries = new LinkedList<(byte[], byte[])>();
        private int retainedBytes;
        private bool disposed;

        // The synchronous rule pipeline can nest conversions. Deferred encoders receive
        // the captured cache explicitly, so the scope never crosses a thread boundary.
        [ThreadStatic] private static ShaderProgramCompressionCache current;
        internal static ShaderProgramCompressionCache Current => current;

        internal readonly struct Scope : IDisposable
        {
            private readonly ShaderProgramCompressionCache previous;

            internal Scope(ShaderProgramCompressionCache cache)
            {
                previous = current;
                current = cache;
            }

            public void Dispose() => current = previous;
        }

        private static bool Eligible(byte[] raw) => raw.Length >= MinimumTableBytes && raw.Length <= MaximumTableBytes;

        private LinkedListNode<(byte[] Raw, byte[] Packed)> Find(byte[] raw)
        {
            for (var node = entries.First; node != null; node = node.Next)
                if (node.Value.Raw.AsSpan().SequenceEqual(raw)) return node;
            return null;
        }

        internal bool TryGet(byte[] raw, out ProgramBlob result)
        {
            result = null;
            if (!Eligible(raw)) return false;
            byte[] packed;
            lock (entries)
            {
                var node = Find(raw);
                if (node == null) return false;
                packed = node.Value.Packed;
                entries.Remove(node);
                entries.AddFirst(node);
            }
            result = new ProgramBlob((byte[])packed.Clone(), raw.Length);
            return true;
        }

        internal void Remember(byte[] ownedRaw, byte[] packed)
        {
            if (!Eligible(ownedRaw)) return;
            lock (entries)
            {
                // Compression runs outside the lock. Another encoder may have finished first.
                if (disposed || Find(ownedRaw) != null) return;
                int cost = ownedRaw.Length + packed.Length;
                while (entries.Count >= MaximumEntries || retainedBytes + cost > MaximumBytes)
                {
                    var oldest = entries.Last.Value;
                    retainedBytes -= oldest.Raw.Length + oldest.Packed.Length;
                    entries.RemoveLast();
                }
                entries.AddFirst((ownedRaw, (byte[])packed.Clone()));
                retainedBytes += cost;
            }
        }

        /// <summary>Releases all retained tables and prevents further insertions, including from in-flight workers.</summary>
        public void Dispose()
        {
            lock (entries)
            {
                disposed = true;
                entries.Clear();
                retainedBytes = 0;
            }
        }
    }
}
