using System;
using System.Linq;
using System.Threading;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Optional, session-owned reuse of one successful Mesh-schema preparation.</summary>
    /// <remarks>
    /// Entries match the complete input bytes, target player version and expanded-byte limit. The updater,
    /// embedded schemas and Core assembly are fixed by this instance's loaded build; entries never cross
    /// instances or processes. No file, Unity object, shader conversion or runtime decision is cached.
    /// Calls serialize per instance. Clear and Dispose do not wait for an active update; that call may
    /// finish for its caller, but cannot repopulate an entry invalidated while it was running.
    /// </remarks>
    public sealed class BundleMeshSchemaUpdateCache : IDisposable
    {
        private readonly object gate = new object();
        private readonly SemaphoreSlim updates = new SemaphoreSlim(1, 1);
        private Entry entry;
        private long generation;
        private bool disposed;

        private sealed class Entry
        {
            internal byte[] Input;
            internal long MaximumExpandedBytes, RetainedBytes;
            internal BundleMeshSchemaUpdateResult Result;
        }

        /// <summary>Creates an empty cache. Creating a cache is the caller's explicit opt-in.</summary>
        /// <param name="maximumRetainedBytes">Positive byte budget for the retained entry. Accounting includes
        /// exact input/output lengths and conservative bookkeeping, receipt and string estimates; it is not
        /// an allocator or process-memory limit. In-flight work and returned caller-owned copies are excluded.</param>
        /// <exception cref="ArgumentOutOfRangeException">The budget is not positive.</exception>
        public BundleMeshSchemaUpdateCache(long maximumRetainedBytes)
        {
            if (maximumRetainedBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumRetainedBytes));
            MaximumRetainedBytes = maximumRetainedBytes;
        }

        /// <summary>The configured retained-entry budget, in bytes.</summary>
        public long MaximumRetainedBytes { get; }
        /// <summary>The current retained estimate, in bytes; zero after eviction, Clear or Dispose.</summary>
        public long RetainedBytes { get { lock (gate) return entry?.RetainedBytes ?? 0; } }

        /// <summary>Prepares an independent output, reusing one byte-exact successful preparation when available.</summary>
        /// <param name="bundleBytes">Caller-owned UnityFS input. Do not mutate it until this method returns.</param>
        /// <param name="targetUnityVersion">Actual target player version supported by the updater.</param>
        /// <param name="maximumExpandedBytes">Positive aggregate expanded-byte limit, included in the key.</param>
        /// <param name="cancellationToken">Checked while waiting, comparing, preparing and before publication.
        /// Individual array copies and existing compression calls are not interruptible.</param>
        /// <returns>A fresh caller-owned output array and immutable value receipts. No returned mutable
        /// array aliases this cache or another result. An oversized result is returned without retention.</returns>
        /// <exception cref="ObjectDisposedException">The cache was disposed before this call started work.</exception>
        /// <exception cref="OperationCanceledException">Cancellation was observed; this call publishes no new entry.</exception>
        /// <exception cref="ArgumentNullException">Input or target version is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The expanded-byte limit is unsupported.</exception>
        /// <exception cref="NotSupportedException">The target player version is unproved.</exception>
        /// <exception cref="System.IO.InvalidDataException">Input, schema or preservation validation fails.</exception>
        public BundleMeshSchemaUpdateResult Update(byte[] bundleBytes, string targetUnityVersion,
            long maximumExpandedBytes, CancellationToken cancellationToken = default)
        {
            BundleMeshSchemaUpdater.ValidateInput(bundleBytes, targetUnityVersion, maximumExpandedBytes);
            cancellationToken.ThrowIfCancellationRequested();
            updates.Wait(cancellationToken);
            try
            {
                Entry previous;
                long observedGeneration;
                lock (gate)
                {
                    if (disposed) throw new ObjectDisposedException(nameof(BundleMeshSchemaUpdateCache));
                    previous = entry; observedGeneration = generation;
                }
                using var measurement = ConversionMeasurements.BeginSpan("preparation.mesh-schema-cache");
                cancellationToken.ThrowIfCancellationRequested();
                if (Matches(previous, bundleBytes, targetUnityVersion, maximumExpandedBytes, cancellationToken))
                {
                    var reused = Copy(previous.Result);
                    cancellationToken.ThrowIfCancellationRequested();
                    ConversionMeasurements.Add("mesh-schema-cache.hits");
                    ConversionMeasurements.Add("mesh-schema-cache.output-copy.bytes", reused.BundleBytes.LongLength);
                    return reused;
                }
                lock (gate)
                {
                    // Discard the previous input before preparing a different one. A concurrent
                    // Clear/Dispose changes the generation and prevents this miss from publishing.
                    if (generation == observedGeneration)
                    { entry = null; observedGeneration = ++generation; }
                }
                previous = null;
                var input = (byte[])bundleBytes.Clone();
                ConversionMeasurements.Add("mesh-schema-cache.key-snapshot.bytes", input.LongLength);
                cancellationToken.ThrowIfCancellationRequested();
                ConversionMeasurements.Add("mesh-schema-cache.misses");
                var result = BundleMeshSchemaUpdater.UpdateOwnedSnapshot(input, targetUnityVersion,
                    maximumExpandedBytes, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                bool mayRetain;
                lock (gate) mayRetain = !disposed && generation == observedGeneration;
                if (mayRetain && TryRetainedBytes(input, result, out long retained))
                {
                    var replacement = new Entry { Input = input, MaximumExpandedBytes = maximumExpandedBytes,
                        RetainedBytes = retained, Result = Copy(result) };
                    cancellationToken.ThrowIfCancellationRequested();
                    lock (gate)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!disposed && generation == observedGeneration)
                        {
                            entry = replacement;
                            ConversionMeasurements.Add("mesh-schema-cache.retained-bytes", retained);
                        }
                    }
                }
                else if (mayRetain) ConversionMeasurements.Add("mesh-schema-cache.budget-bypasses");
                return result;
            }
            finally { updates.Release(); }
        }

        private static bool Matches(Entry candidate, byte[] bytes, string target, long maximumExpanded,
            CancellationToken cancellation)
        {
            if (candidate == null || candidate.MaximumExpandedBytes != maximumExpanded
                || candidate.Result.TargetUnityVersion != target || candidate.Input.Length != bytes.Length) return false;
            for (int i = 0; i < bytes.Length; i++)
            {
                if ((i & 65535) == 0) cancellation.ThrowIfCancellationRequested();
                if (candidate.Input[i] != bytes[i]) return false;
            }
            return true;
        }

        private static BundleMeshSchemaUpdateResult Copy(BundleMeshSchemaUpdateResult source)
            => new BundleMeshSchemaUpdateResult((byte[])source.BundleBytes.Clone(), source.SourceSha256,
                source.OutputSha256, source.TargetUnityVersion, source.Objects.ToList(), source.SkippedSourceTypes.ToList());

        private bool TryRetainedBytes(byte[] input, BundleMeshSchemaUpdateResult result, out long bytes)
        {
            // Receipt objects expose only get-only primitive/string values. Count repeated strings
            // separately and use conservative fixed overhead rather than retain mutable DTO graphs.
            long total = 512;
            bool Add(long amount)
            {
                if (amount > MaximumRetainedBytes - total) return false;
                total += amount; return true;
            }
            bool Text(string text) => Add(64L + 2L * (text?.Length ?? 0));
            bool fits = total <= MaximumRetainedBytes && Add(input.LongLength) && Add(result.BundleBytes.LongLength)
                && Add(256L + 8L * (result.Objects.Count + (long)result.SkippedSourceTypes.Count))
                && Text(result.SourceSha256) && Text(result.OutputSha256) && Text(result.TargetUnityVersion);
            foreach (var item in result.Objects)
            {
                if (!fits) break;
                fits = Add(192) && Text(item.SerializedFile) && Text(item.SourceTypeRecordSha256)
                    && Text(item.TargetTypeRecordSha256) && Text(item.SourceObjectSha256) && Text(item.OutputObjectSha256);
            }
            foreach (var item in result.SkippedSourceTypes)
            {
                if (!fits) break;
                fits = Add(160) && Text(item.SerializedFile) && Text(item.SourceUnityVersion) && Text(item.Reason);
            }
            bytes = fits ? total : 0; return fits;
        }

        /// <summary>Evicts the retained entry and prevents an already-running miss from publishing it again.</summary>
        /// <remarks>Active calls can retain their own snapshots until they return. The cache remains usable.</remarks>
        public void Clear() { lock (gate) { entry = null; generation++; } }

        /// <summary>Evicts the entry and rejects later calls. Does not wait for active preparation or cancel it.</summary>
        public void Dispose() { lock (gate) { disposed = true; entry = null; generation++; } }
    }
}
