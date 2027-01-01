using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ShaderConversion
{
    /// <summary>Prepares caller-supplied UnityFS bytes and converts supported shaders without Unity or filesystem access.</summary>
    /// <remarks>Uses serialized structure, never asset names. Existing BundleConverter behavior remains unchanged.
    /// This API does not discover dependencies, recreate scripts, fulfill rendering inputs or grant runtime admission.</remarks>
    public static class BundleUpdater
    {
        // Keep the script-strip writer's metadata and additional archive allowances in the input bound.
        private const long ScriptStripDirectoryMetadataAllowanceBytes = 32L * 1024 * 1024;
        private const int ScriptStripAdditionalArchiveAllowanceBytes = 4096;

        /// <summary>Returns an atomic updated bundle or structured rejection, preserving the supplied input.</summary>
        /// <param name="bundleBytes">UnityFS bytes. Do not mutate while the call snapshots them.</param>
        /// <param name="options">Preparation and shader policy; null uses strict shaders with script data preserved.</param>
        /// <param name="cancellationToken">Checked before snapshots and between preparation/conversion stages.</param>
        /// <returns>Final bytes with separate stage reports. Strict shader rejection also withholds script-stripped intermediate bytes.</returns>
        /// <exception cref="ArgumentNullException">Input is null.</exception>
        /// <exception cref="ArgumentException">The removed-script mapping is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A byte budget is not positive.</exception>
        /// <exception cref="OperationCanceledException">Canceled; no intermediate output is returned.</exception>
        public static BundleUpdateResult Update(byte[] bundleBytes, BundleUpdateOptions options = null,
            CancellationToken cancellationToken = default)
        {
            var snapshot = Snapshot(bundleBytes, options, cancellationToken, out var policy);
            return Run(snapshot, policy, cancellationToken);
        }

        /// <summary>Snapshots bytes and policy immediately, then updates on a thread-pool thread without Unity access.</summary>
        /// <param name="bundleBytes">Do not mutate until this method returns its task.</param>
        /// <param name="options">Optional policy; do not mutate its collections until this method returns its task.</param>
        /// <param name="cancellationToken">Checked between stages; individual parser/codec/hash calls are not interruptible.</param>
        /// <returns>A task with the same atomic result as Update. The caller owns loading on Unity's main thread.</returns>
        /// <exception cref="ArgumentNullException">Input is null.</exception>
        /// <exception cref="ArgumentException">The removed-script mapping is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A byte budget is not positive.</exception>
        /// <exception cref="OperationCanceledException">Canceled before scheduling or while updating.</exception>
        public static Task<BundleUpdateResult> UpdateAsync(byte[] bundleBytes, BundleUpdateOptions options = null,
            CancellationToken cancellationToken = default)
        {
            var snapshot = Snapshot(bundleBytes, options, cancellationToken, out var policy);
            if (snapshot.Length > policy.ShaderOptions.MaximumInputBytes)
                return Task.FromResult(Oversized(snapshot));
            return Task.Run(() => Run(snapshot, policy, cancellationToken), cancellationToken);
        }

        private static byte[] Snapshot(byte[] input, BundleUpdateOptions options, CancellationToken token,
            out BundleUpdateOptions policy)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            token.ThrowIfCancellationRequested();
            var source = options?.ShaderOptions ?? new BundleConversionOptions();
            var shaders = new BundleConversionOptions {
                AddUrpTags = source.AddUrpTags, AllowPartialConversion = source.AllowPartialConversion,
                MaximumInputBytes = source.MaximumInputBytes,
                MaximumDecompressedBundleBytes = source.MaximumDecompressedBundleBytes,
                PreferNativeUrp = source.PreferNativeUrp, AllowNativeUrpCameraDepth = source.AllowNativeUrpCameraDepth,
                PreferOriginalPlayerCamera = source.PreferOriginalPlayerCamera,
                ProgramCompressionCache = source.ProgramCompressionCache
            };
            if (shaders.MaximumInputBytes <= 0 || shaders.MaximumDecompressedBundleBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "Resource limits must be positive.");
            policy = new BundleUpdateOptions
            {
                StripScripts = options?.StripScripts == true,
                UpgradeSerializedFields = options?.UpgradeSerializedFields == true,
                ConvertShaders = options?.ConvertShaders ?? true,
                ShaderOptions = shaders
            };
            if (policy.StripScripts && shaders.MaximumDecompressedBundleBytes > int.MaxValue - ScriptStripDirectoryMetadataAllowanceBytes - ScriptStripAdditionalArchiveAllowanceBytes)
                throw new ArgumentOutOfRangeException(nameof(options), "Script stripping requires an expanded-byte limit with room for archive metadata in a managed byte array.");
            if (policy.StripScripts && options.RemovedExternalScripts != null)
            {
                var removed = new Dictionary<string, ISet<long>>(StringComparer.Ordinal);
                foreach (var pair in options.RemovedExternalScripts)
                {
                    if (string.IsNullOrEmpty(pair.Key) || pair.Value == null || pair.Value.Contains(0))
                        throw new ArgumentException("Removed external scripts require exact nonempty paths and nonzero object IDs.", nameof(options));
                    removed.Add(pair.Key, new HashSet<long>(pair.Value));
                }
                policy.RemovedExternalScripts = removed;
            }
            // Reject oversized input without making another oversized allocation.
            return input.Length > shaders.MaximumInputBytes ? input : (byte[])input.Clone();
        }

        private static BundleUpdateResult Run(byte[] snapshot, BundleUpdateOptions policy, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (snapshot.Length > policy.ShaderOptions.MaximumInputBytes) return Oversized(snapshot);
            // With no strip stage the converter hashes the same immutable snapshot.
            var sourceHash = policy.StripScripts ? Hash(snapshot) : null;
            BundleScriptStripper.Report stripping = null;
            if (policy.StripScripts)
            {
                try
                {
                    var stripped = BundleScriptStripper.StripSnapshot(snapshot,
                        policy.ShaderOptions.MaximumDecompressedBundleBytes, token, policy.RemovedExternalScripts);
                    snapshot = stripped.BundleBytes;
                    stripping = stripped.Report;
                }
                catch (SerializedMemberValidation.UnsupportedFormatException exception)
                { return StripFailure("UnsupportedBundle", exception.Message); }
                catch (Exception exception) when (exception is InvalidDataException || exception is EndOfStreamException
                    || exception is InvalidCastException || exception is FormatException || exception is OverflowException)
                { return StripFailure("InvalidBundle", exception.Message); }
            }
            token.ThrowIfCancellationRequested();
            var conversion = BundleConverter.ConvertUpdateSnapshot(snapshot, policy, token);
            var stage = policy.ConvertShaders ? BundleUpdateStage.ShaderConversion : BundleUpdateStage.BundlePreparation;
            var diagnostics = new List<BundleUpdateDiagnostic>(conversion.Diagnostics.Count);
            foreach (var d in conversion.Diagnostics)
                diagnostics.Add(new BundleUpdateDiagnostic(stage, d.Code, d.Message, d.SerializedFile, d.ShaderPathId, d.RuleAttempts));
            return new BundleUpdateResult(conversion.BundleBytes, sourceHash ?? conversion.SourceSha256, conversion.OutputSha256,
                stripping, policy.ConvertShaders ? conversion : null, diagnostics.AsReadOnly(), conversion.RemappedSerializedFields);

            BundleUpdateResult StripFailure(string code, string message) => new BundleUpdateResult(null,
                sourceHash, null, null, null, new[] { new BundleUpdateDiagnostic(BundleUpdateStage.ScriptStripping, code, message) });
        }

        private static BundleUpdateResult Oversized(byte[] input) => new BundleUpdateResult(null, Hash(input), null,
            null, null, new[] { new BundleUpdateDiagnostic(BundleUpdateStage.Input, "UnsupportedBundle", "Input exceeds MaximumInputBytes.") });

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
