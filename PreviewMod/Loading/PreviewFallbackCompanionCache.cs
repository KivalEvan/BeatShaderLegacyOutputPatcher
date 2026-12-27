using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using ShaderConversion.Unity;
using UnityEngine;

namespace AssetBundlePreview
{
    // One Preview-wide owner shares the actual native companion for each prepared identity.
    // All operations, including construction and disposal, belong to the Unity main thread.
    internal sealed class PreviewFallbackCompanionCache
    {
        internal enum EntryState { Loading, Active, Closing, Indeterminate }

        internal sealed class Entry
        {
            internal readonly string Hash;
            internal AssetBundle Bundle;
            internal int Users;
            internal EntryState State;

            internal Entry(string hash) { Hash = hash; State = EntryState.Loading; }
        }

        private static readonly Lazy<PreviewFallbackCompanionCache> shared = new Lazy<PreviewFallbackCompanionCache>(() => new PreviewFallbackCompanionCache());
        internal static PreviewFallbackCompanionCache Shared => shared.Value;
        internal static bool HasOutstandingOwnership => shared.IsValueCreated && shared.Value.entries.Count != 0;
        internal static object[] Capture() => shared.IsValueCreated ? shared.Value.entries.Values.Select(entry => (object)new
            { sha256 = entry.Hash, users = entry.Users, state = entry.State.ToString() }).ToArray() : Array.Empty<object>();
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

        private PreviewFallbackCompanionCache() { }

        // A live lease must outlast the loaded fallback and every mapped native copy.
        internal Lease Acquire(PreparedUrpMaterialFallbackBundle prepared)
        {
            CheckAlive();
            if (prepared == null) throw new ArgumentNullException(nameof(prepared));
            string hash = prepared.CompanionSha256;
            if (string.IsNullOrEmpty(hash))
                throw new ArgumentException("The preparation has no fallback companion.", nameof(prepared));

            if (entries.TryGetValue(hash, out var existing))
            {
                if (existing.State != EntryState.Active || !existing.Bundle)
                    throw new InvalidOperationException("The fallback companion identity is unavailable or still closing.");
                int users = checked(existing.Users + 1);
                var shared = new Lease(this, existing);
                existing.Users = users;
                return shared;
            }

            var bytes = prepared.CopyCompanionBytes();
            if (bytes.Length == 0 || Hash(bytes) != hash)
                throw new InvalidDataException("Fallback companion bytes do not match their prepared identity.");

            // Reserve before the native call so an ambiguous create failure cannot be loaded again.
            var entry = new Entry(hash);
            var lease = new Lease(this, entry);
            entries.Add(hash, entry);
            AssetBundle bundle;
            try { bundle = AssetBundle.LoadFromMemory(bytes); }
            catch
            {
                entry.State = EntryState.Indeterminate;
                throw;
            }
            if (!bundle)
            {
                entries.Remove(hash);
                throw new InvalidOperationException("Loading the fallback companion returned no AssetBundle.");
            }
            entry.Bundle = bundle;
            entry.Users = 1;
            entry.State = EntryState.Active;
            return lease;
        }

        private void Release(Entry entry)
        {
            CheckAlive();
            if (!entries.TryGetValue(entry.Hash, out var current) || !ReferenceEquals(current, entry)
                || entry.Users <= 0 || entry.State != EntryState.Active && entry.State != EntryState.Closing)
                throw new InvalidOperationException("The fallback companion lease no longer owns its cache entry.");
            if (entry.State == EntryState.Active && entry.Users > 1)
            {
                entry.Users--;
                return;
            }

            // An exception may leave native state uncertain. Retain the entry and this last lease
            // for retry, and prevent new users from acquiring it while cleanup is unresolved.
            entry.State = EntryState.Closing;
            entry.Bundle.Unload(true);
            entries.Remove(entry.Hash);
            entry.Bundle = null;
            entry.Users = 0;
        }

        private void CheckAlive() => CheckThread();

        private void CheckThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != thread)
                throw new InvalidOperationException("Use the Preview fallback companion cache on its creating Unity thread.");
        }

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal sealed class Lease : IDisposable
        {
            private PreviewFallbackCompanionCache cache;
            private readonly Entry entry;

            internal Lease(PreviewFallbackCompanionCache cache, Entry entry)
            { this.cache = cache; this.entry = entry; }

            internal AssetBundle Bundle
            {
                get
                {
                    if (cache == null) throw new ObjectDisposedException(nameof(Lease));
                    cache.CheckAlive();
                    if (entry.State != EntryState.Active || !entry.Bundle)
                        throw new InvalidOperationException("The fallback companion is no longer available.");
                    return entry.Bundle;
                }
            }

            public void Dispose()
            {
                if (cache == null) return;
                cache.Release(entry);
                cache = null;
            }
        }
    }
}
