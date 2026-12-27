using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace ShaderConversion.Unity
{
    /// <summary>A measured managed preparation receipt. No native objects are included.</summary>
    /// <remarks>The cache must remove the entry when the retirement callback runs, and dispose this receipt on eviction.
    /// The size is a cache accounting estimate, not a cap on Unity, the active consumer or process memory.</remarks>
    public sealed partial class PreparedCacheRetention : IDisposable
    {
        private readonly object gate = new object();
        private Action retire;
        private int invalid;

        private PreparedCacheRetention() { }

        /// <summary>Estimated retained bytes for this snapshot, excluding the consumer's cache key and entry.</summary>
        public long EstimatedBytes { get; private set; }
        /// <summary>False after a watched allocation changes the receipt or the owner disposes the watch.</summary>
        public bool IsCurrent => Volatile.Read(ref invalid) == 0;

        /// <summary>Arms one synchronous cache retirement callback if the captured storage is still current.</summary>
        public bool TryArm(Action retireEntry)
        {
            if (retireEntry == null) throw new ArgumentNullException(nameof(retireEntry));
            lock (gate)
            {
                if (invalid != 0 || retire != null) return false;
                retire = retireEntry;
                return true;
            }
        }

        /// <summary>Releases the cache's callback without changing any prepared shader state.</summary>
        public void Dispose()
        {
            lock (gate) { Volatile.Write(ref invalid, 1); retire = null; }
        }

        internal void RetireForGrowth()
        {
            Action action;
            lock (gate)
            {
                Volatile.Write(ref invalid, 1);
                action = retire;
                retire = null;
            }
            // The cache may take its own lock. Never call it under a receipt or producer lock.
            action?.Invoke();
        }
    }

    // Owners of memoized storage on a measured graph enter this scope before publishing a new value.
    // The weak subscriptions do not extend the lifetime of either a receipt or the cache that owns it.
    internal static class PreparedStorageGrowth
    {
        private static readonly ConditionalWeakTable<object, Source> sources = new ConditionalWeakTable<object, Source>();
        private static readonly ConditionalWeakTable<object, Source>.CreateValueCallback create = _ => new Source();

        internal static bool Watch(object owner, PreparedCacheRetention receipt) => sources.GetValue(owner, create).Watch(receipt);
        internal static Scope Begin(object owner) => sources.GetValue(owner, create).Enter();

        internal readonly struct Scope : IDisposable
        {
            private readonly Source source;
            internal Scope(Source source) { this.source = source; }
            public void Dispose() => source.Leave();
        }

        internal sealed class Source
        {
            private readonly object gate = new object();
            private List<WeakReference<PreparedCacheRetention>> watchers;
            private int active;
            private bool notifying;

            internal bool Watch(PreparedCacheRetention receipt)
            {
                lock (gate)
                {
                    if (active != 0) return false;
                    if (watchers == null) watchers = new List<WeakReference<PreparedCacheRetention>>();
                    for (int i = watchers.Count - 1; i >= 0; --i)
                        if (!watchers[i].TryGetTarget(out var prior) || !prior.IsCurrent) watchers.RemoveAt(i);
                    watchers.Add(new WeakReference<PreparedCacheRetention>(receipt));
                    return true;
                }
            }

            internal Scope Enter()
            {
                List<WeakReference<PreparedCacheRetention>> previous;
                lock (gate)
                {
                    while (notifying) Monitor.Wait(gate);
                    ++active;
                    previous = watchers;
                    watchers = null;
                    notifying = previous != null;
                }
                if (previous != null)
                    try
                    {
                        foreach (var watcher in previous)
                            if (watcher.TryGetTarget(out var receipt))
                                try { receipt.RetireForGrowth(); }
                                catch (Exception error) when (!(error is OutOfMemoryException || error is AccessViolationException))
                                {
                                    // A cache callback is advisory to the owner. The receipt is already invalid.
                                }
                    }
                    finally { lock (gate) { notifying = false; Monitor.PulseAll(gate); } }
                return new Scope(this);
            }

            internal void Leave() { lock (gate) --active; }
        }
    }
}
