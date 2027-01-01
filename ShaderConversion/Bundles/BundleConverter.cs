using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AssetsTools.NET;
using ShaderConversion.Core;
using AssetsTools.NET.Extra;
using ObjectSpan = ShaderConversion.BundleScriptStripper.ObjectSpan;

namespace ShaderConversion
{
    /// <summary>Converts supported serialized shaders in caller-supplied UnityFS bundle data before Unity loads it.</summary>
    /// <remarks>No filenames, asset addresses, prefab hierarchies, Unity objects, or preview assets select behavior. Each call owns its readers and state.</remarks>
    public static partial class BundleConverter
    {
        private const int StreamBufferSizeBytes = 65536;
        private const int MaximumDirectoryMetadataSizeBytes = 32 * 1024 * 1024;
        private const int MaximumConcurrentShaderTableEncodes = 2;

        /// <summary>Returns a converted bundle or structured rejection without changing the input or accessing the filesystem.</summary>
        /// <param name="bundleBytes">UnityFS bytes. The caller must not modify this buffer while this method snapshots it.</param>
        /// <param name="options">Limits, optional tags, and partial-conversion opt-in, or null for strict defaults. Values are copied when the call begins.</param>
        /// <param name="cancellationToken">Cancellation checked between parsing, shaders, serialization, and preservation checks.</param>
        /// <returns>New caller-owned bytes after preservation checks pass. By default every shader must convert. With partial conversion enabled, unsupported Shader objects remain byte-identical and at least one shader must convert. Rejections return diagnostics without output.</returns>
        /// <exception cref="ArgumentNullException">The input is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A configured resource limit is not positive.</exception>
        /// <exception cref="OperationCanceledException">Cancellation is requested.</exception>
        /// <remarks>Concurrent calls are independent. The caller owns conversion and publication. Eligible shader tables can compress on workers before this call returns. Unexpected implementation failures propagate.</remarks>
        public static BundleConversionResult Convert(byte[] bundleBytes, BundleConversionOptions options = null, CancellationToken cancellationToken = default)
        {
            var snapshot = SnapshotInput(bundleBytes, options, out var limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Oversized(snapshot);
            return ConvertSnapshot(snapshot, limits, cancellationToken, overlapShaderTables: true);
        }

        /// <summary>Converts independent Shaders whose reported requirements the consumer elects to handle.</summary>
        /// <param name="bundleBytes">UnityFS bytes. The caller must not modify them while they are snapshotted.</param>
        /// <param name="rejectShader">Called once per independently converted candidate, in archive order. Return null to accept, or a diagnostic reason to preserve its original Shader.</param>
        /// <param name="options">Optional resource limits and tags. Calling this method explicitly opts into partial conversion.</param>
        /// <param name="cancellationToken">Cancellation checked between shaders and during output publication.</param>
        /// <remarks>Unsupported and declined Shaders are left byte-identical. The opt-in route does not publish a
        /// converted local Shader dependency closure. Use the existing graph APIs for those owners. Results describe
        /// only converted Shaders; the caller must check native loading, live inputs and outcomes separately.</remarks>
        public static BundleConversionResult ConvertIndependentShaders(byte[] bundleBytes,
            Func<ShaderConversionReport, string> rejectShader, BundleConversionOptions options = null,
            CancellationToken cancellationToken = default)
        {
            if (rejectShader == null) throw new ArgumentNullException(nameof(rejectShader));
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = SnapshotInput(bundleBytes, options, out var limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Oversized(snapshot);
            limits.AllowPartialConversion = true;
            return ConvertSnapshot(snapshot, limits, cancellationToken, rejectShader: rejectShader);
        }

        /// <summary>Converts only through the strict standalone route that needs no additional shader runtime service.</summary>
        /// <param name="bundleBytes">UnityFS bytes. Do not mutate them while the method snapshots them.</param>
        /// <param name="options">Resource limits and optional tags. Partial conversion is not supported by this route.</param>
        /// <param name="cancellationToken">Cancellation checked during preparation, writing and verification.</param>
        /// <returns>Preservation-verified converted bytes or a diagnostic with no output. A direct-route rejection does not rule out general conversion.</returns>
        /// <remarks>Use when the caller will mount only a complete conversion requiring no additional runtime work. The route
        /// skips shader families with mandatory runtime obligations and may stop at the first non-direct shader.
        /// A rejection does not validate the remaining source, or certify that its original bytes are safe to load in a render pipeline.</remarks>
        /// <exception cref="ArgumentException">Partial conversion was requested.</exception>
        public static BundleConversionResult ConvertForDirectLoad(byte[] bundleBytes, BundleConversionOptions options = null,
            CancellationToken cancellationToken = default)
            => ConvertForDirectLoad(bundleBytes, options, cancellationToken, null);

        internal static BundleConversionResult ConvertForDirectLoad(byte[] bundleBytes, BundleConversionOptions options,
            CancellationToken cancellationToken, Action<AssetsManager, AssetsFileInstance, string, BundleFileInstance, string> inspectRejectedMember)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var limits = SnapshotOptions(options);
            if (limits.AllowPartialConversion) throw new ArgumentException("Direct load requires strict shader conversion.", nameof(options));
            var snapshot = SnapshotInput(bundleBytes, limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Oversized(snapshot);
            return ConvertSnapshot(snapshot, limits, cancellationToken, directLoadOnly: true, inspectRejectedMember: inspectRejectedMember);
        }

        /// <summary>Snapshots the input immediately and performs conversion on a thread-pool thread without Unity API calls.</summary>
        /// <param name="bundleBytes">UnityFS bytes. Do not modify them until this method returns its task.</param>
        /// <param name="options">Optional configuration, copied before the task starts.</param>
        /// <param name="cancellationToken">Cancellation checked between conversion stages. Individual compression calls are not interruptible.</param>
        /// <returns>A task containing a candidate or rejection. The consuming mod loads successful bytes on Unity's main thread.</returns>
        /// <exception cref="ArgumentNullException">The input is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource limit is invalid.</exception>
        public static Task<BundleConversionResult> ConvertAsync(byte[] bundleBytes, BundleConversionOptions options = null, CancellationToken cancellationToken = default)
        {
            var snapshot = SnapshotInput(bundleBytes, options, out var limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Task.FromResult(Oversized(snapshot));
            return Task.Run(() => ConvertSnapshot(snapshot, limits, cancellationToken, overlapShaderTables: true), cancellationToken);
        }

        // The preview retains this private immutable source for both conversion and fallback.
        // Only its extra input clone is omitted; ordinary Shader conversion rules still apply.
        internal static Task<BundleConversionResult> ConvertOwnedAsync(byte[] input, BundleConversionOptions options, CancellationToken token)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            var limits = SnapshotOptions(options);
            if (input.Length > limits.MaximumInputBytes) return Task.FromResult(Oversized(input));
            return Task.Run(() => ConvertSnapshot(input, limits, token), token);
        }

        // BundleUpdater owns both snapshots. Even a shader-free bundle can need field upgrades.
        internal static BundleConversionResult ConvertUpdateSnapshot(byte[] input, BundleUpdateOptions policy, CancellationToken token)
        {
            if (input.Length > policy.ShaderOptions.MaximumInputBytes) return Oversized(input);
            return ConvertSnapshot(input, policy.ShaderOptions, token, allowShaderFreeBundle: true, update: policy);
        }

        internal static BundleConversionResult ConvertForPreparation(byte[] input, BundleConversionOptions options,
            CancellationToken token, Action<AssetBundleFile> acceptExpanded, bool recoverUnsupportedShaders = false,
            StandaloneScene scene = null)
        {
            token.ThrowIfCancellationRequested();
            var snapshot = SnapshotInput(input, options, out var limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Oversized(snapshot);
            return ConvertSnapshot(snapshot, limits, token, allowShaderFreeBundle: true, acceptExpanded: acceptExpanded,
                recoverUnsupportedShaders: recoverUnsupportedShaders, scene: scene);
        }

        // Same snapshot/rules/preservation path, with additional write caps for the offline pair's temporary producer.
        internal static BundleConversionResult ConvertBounded(byte[] input, BundleConversionOptions options,
            int maximumUnpackedBytes, int maximumPackedBytes, CancellationToken token,
            IReadOnlyDictionary<string, HashSet<long>> fontExcludedShaders = null)
        {
            if (maximumUnpackedBytes <= 0 || maximumPackedBytes <= 0) throw new ArgumentOutOfRangeException("writeLimits");
            var snapshot = SnapshotInput(input, options, out var limits);
            if (snapshot.Length > limits.MaximumInputBytes) return Oversized(snapshot);
            return ConvertSnapshot(snapshot, limits, token, maximumUnpackedBytes, maximumPackedBytes, fontExcludedShaders);
        }

        private static BundleConversionResult Oversized(byte[] input) => new BundleConversionResult(null, Hash(input), null,
            new List<ShaderConversionReport>().AsReadOnly(),
            new List<BundleDiagnostic> { new BundleDiagnostic("UnsupportedBundle", "Input exceeds MaximumInputBytes.") }.AsReadOnly(), 0);

        private static byte[] SnapshotInput(byte[] input, BundleConversionOptions options, out BundleConversionOptions limits)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            limits = SnapshotOptions(options);
            return SnapshotInput(input, limits);
        }

        private static byte[] SnapshotInput(byte[] input, BundleConversionOptions limits)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.input-snapshot");

            if (input == null) throw new ArgumentNullException(nameof(input));
            // Oversized input is rejected without allocating a second oversized copy.
            if (input.Length <= limits.MaximumInputBytes) { ConversionMeasurements.Add("copy.input-snapshot.operations"); ConversionMeasurements.Add("copy.input-snapshot.bytes", input.LongLength); }
            return input.Length > limits.MaximumInputBytes ? input : (byte[])input.Clone();
        }

        internal static BundleConversionOptions SnapshotOptions(BundleConversionOptions options)
        {
            options = options ?? new BundleConversionOptions();
            var limits = new BundleConversionOptions { AddUrpTags = options.AddUrpTags, AllowPartialConversion = options.AllowPartialConversion, MaximumInputBytes = options.MaximumInputBytes, MaximumDecompressedBundleBytes = options.MaximumDecompressedBundleBytes,
                PreferNativeUrp = options.PreferNativeUrp, AllowNativeUrpCameraDepth = options.AllowNativeUrpCameraDepth,
                PreferOriginalPlayerCamera = options.PreferOriginalPlayerCamera, ProgramCompressionCache = options.ProgramCompressionCache };
            if (limits.MaximumInputBytes <= 0 || limits.MaximumDecompressedBundleBytes <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Resource limits must be positive.");
            return limits;
        }

        private static BundleConversionResult ConvertSnapshot(byte[] input, BundleConversionOptions options, CancellationToken token,
            int? maximumUnpackedBytes = null, int? maximumPackedBytes = null,
            IReadOnlyDictionary<string, HashSet<long>> fontExcludedShaders = null, bool allowShaderFreeBundle = false,
            Action<AssetBundleFile> acceptExpanded = null, bool directLoadOnly = false,
            Func<ShaderConversionReport, string> rejectShader = null, bool recoverUnsupportedShaders = false,
            Action<AssetsManager, AssetsFileInstance, string, BundleFileInstance, string> inspectRejectedMember = null,
            BundleUpdateOptions update = null, StandaloneScene scene = null, bool overlapShaderTables = false)
        {
            using var measurement = ConversionMeasurements.BeginSpan("conversion.standalone");
            var compressionCache = options.ProgramCompressionCache;
            using var compressionScope = new ShaderProgramCompressionCache.Scope(compressionCache);
            int renamed = 0;
            bool convertShaders = update?.ConvertShaders ?? true;

            token.ThrowIfCancellationRequested();
            var sourceHash = Hash(input);
            var reports = new List<ShaderConversionReport>();
            var diagnostics = new List<BundleDiagnostic>();
            var manager = new AssetsManager();
            ReaderOverride sourceReader = null;
            string currentFile = null;
            long? currentShader = null;
            try
            {
                Reject(input.Length <= options.MaximumInputBytes, "UnsupportedBundle", "Input exceeds MaximumInputBytes.");
                var bundle = Load(manager, input, "input.bundle", options, token);
                sourceReader = SelectCanonicalReader(bundle, input, options, token);
                var animatorProofBuilder = convertShaders ? new AnimatorTransformProofBuilder(sourceHash) : null;
                var original = directLoadOnly ? null : Capture(manager, bundle, token, animatorProofBuilder);
                if (scene != null && (!options.PreferNativeUrp || options.AddUrpTags ||
                    original.FindIndex(m => m.Objects != null) != original.FindLastIndex(m => m.Objects != null)))
                    scene = null;
                var animatorTransformProof = directLoadOnly ? null : animatorProofBuilder?.Build();
                var recoverySources = recoverUnsupportedShaders
                    ? new List<(int Member, long Shader, AssetsFileReader Reader, AssetTypeTemplateField Template)>()
                    : null;
                var directMembers = directLoadOnly ? new List<(int Index, AssetsFileInstance Assets, Dictionary<long, byte[]> Replacements)>() : null;
                var rewrites = new Dictionary<string, Dictionary<long, ShaderRewrite>>(StringComparer.Ordinal);
                var reservedPrimaryTags = new Lazy<ISet<string>>(() => OriginalAuthoredSubshaderTagInventory.Read(manager, bundle, token));
                var copyBuffer = new byte[StreamBufferSizeBytes];
                for (var index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    int memberIndex = index;
                    currentFile = bundle.file.GetFileName(index);
                    currentShader = null;
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index)) continue;
                    var assets = ReadAssetsFile(manager, bundle, index);
                    var shaders = convertShaders ? assets.file.GetAssetsOfType(AssetClassID.Shader) : null;
                    int fields = update?.UpgradeSerializedFields == true
                        ? UpgradeSerializedFields(manager, assets, original[index], token, fontOnly: false, out _) : 0;
                    renamed += fields;
                    if (shaders == null || shaders.Count == 0)
                    {
                        if (fields != 0) PublishMember(index, assets);
                        continue;
                    }
                    Reject(assets.file.Metadata.TypeTreeEnabled, "UnsupportedBundle", "Serialized shader type trees are required; no class database is embedded in the library.");
                    using var templateFingerprints = ShaderSerializationSchema.ReuseOwnedTemplateFingerprints();
                    HashSet<long> nativeGrabPasses = null;
                    var fileRewrites = new Dictionary<long, ShaderRewrite>();
                    var directReplacements = directLoadOnly ? new Dictionary<long, byte[]>() : null;
                    rewrites.Add(currentFile, fileRewrites);
                    var shaderTemplates = new Dictionary<int, AssetTypeTemplateField>();
                    var shaderInfos = shaders.ToDictionary(info => info.PathId);
                    var sceneSources = scene != null && !original[index].Endianness
                        ? new Dictionary<long, AssetTypeValueField>(shaders.Count) : null;
                    var classIds = assets.file.AssetInfos.ToDictionary(info => info.PathId, info => info.GetTypeId(assets.file));
                    bool deferProgramTable = (overlapShaderTables || acceptExpanded != null)
                        && Environment.ProcessorCount > 1 && shaders.Count > 1;
                    var pending = deferProgramTable
                        ? new Queue<(AssetFileInfo Info, OriginalShaderDependencyScope.Prepared Shader, Task<ProgramBlob> Encoding, int InputBytes)>()
                        : null;
                    int pendingEncodes = 0;
                    int pendingInputBytes = 0;
                    var scope = new OriginalShaderDependencyScope(sourceHash, currentFile, assets.file.Metadata.UnityVersion, options.AddUrpTags,
                        classIds,
                        pathId =>
                        {
                            currentShader = pathId;
                            Reject(fontExcludedShaders == null || !fontExcludedShaders.TryGetValue(currentFile, out var protectedIds) || !protectedIds.Contains(pathId),
                                "InvalidBundle", "Non-font Shader conversion reached a font-excluded dependency; exclusion closure is not exclusive.");
                            var originalInfo = shaderInfos[pathId];
                            var originalTree = ReadShaderField(manager, assets, originalInfo, shaderTemplates);
                            Reject(originalTree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(ReadObject(assets.file, originalInfo)),
                                "PreservationFailure", "Shader class cannot round-trip exactly");
                            if (options.AllowPartialConversion) ShaderInputValidation.ValidateKnownLayout(originalTree, assets.file.Metadata.UnityVersion);
                            else ShaderInputValidation.ValidateMetaControlBounds(originalTree, assets.file.Metadata.UnityVersion);
                            // A consumer veto arrives after the original tree has been replaced.
                            // Ordinary failures still have their original tree in PublishShader.
                            if (rejectShader != null && BundleNativeGrabPassSafety.RequiresIsolation(originalTree, token))
                                (nativeGrabPasses ??= new HashSet<long>()).Add(pathId);
                            // Record only the exact readable source and template. The ordinary
                            // rewrite owns a clone and can discard the original field tree.
                            recoverySources?.Add((memberIndex, pathId, assets.file.Reader, originalTree.TemplateField));
                            sceneSources?.Add(pathId, originalTree);
                            return new OriginalShaderDependencyScope.Prepared
                            {
                                Tree = originalTree, LayoutValidated = options.AllowPartialConversion
                            };
                        }, token, (pathId, candidate) => OriginalAuthoredSubshaderSelectionRule.Patch(candidate,
                            assets.file.Metadata.UnityVersion, options.AddUrpTags, assets.file.Header.Endianness,
                            sourceHash, currentFile, pathId, assets.file.Metadata.Externals.Count, classIds, ReadReservedTags, deferProgramTable),
                        deferProgramTable, options.PreferOriginalPlayerCamera, directLoadOnly, recoverUnsupportedShaders,
                        options.PreferNativeUrp, options.AllowNativeUrpCameraDepth);
                    try
                    {
                        foreach (var info in shaders)
                        {
                            token.ThrowIfCancellationRequested();
                            if (fontExcludedShaders != null && fontExcludedShaders.TryGetValue(currentFile, out var excludedIds) && excludedIds.Contains(info.PathId)) continue;
                            currentShader = info.PathId;
                            using var shaderMeasurement = ConversionMeasurements.BeginSpan("conversion.shader");
                            OriginalShaderDependencyScope.Prepared prepared;
                            try { prepared = scope.Prepare(info.PathId); }
                            catch (Exception error) when (pending?.Count > 0 && !(error is OperationCanceledException))
                            {
                                // Publish earlier successful owners before reporting a later failure.
                                FinishPending(wait: true);
                                throw;
                            }
                            if (directLoadOnly && prepared.Rewrite == null)
                            {
                                if (inspectRejectedMember != null && bundle.file.BlockAndDirInfo.DirectoryInfos.Count(d => (d.Flags & 4) != 0) == 1)
                                    // Direct shader trees are staged until every program succeeds. This is
                                    // the final user of the unmodified bundle before the rejection returns.
                                    inspectRejectedMember(manager, assets, currentFile, bundle, sourceHash);
                                diagnostics.Add(new BundleDiagnostic("DirectLoadUnavailable", prepared.Rejection, currentFile, info.PathId, prepared.RuleAttempts));
                                return new BundleConversionResult(null, sourceHash, null, reports.AsReadOnly(), diagnostics.AsReadOnly(), 0);
                            }
                            FinishPending(wait: false);
                            currentShader = info.PathId;
                            var rewrite = prepared.Rewrite;
                            if (rewrite?.DeferredProgramTable == null)
                            {
                                if (pending?.Count > 0) pending.Enqueue((info, prepared, null, 0));
                                else PublishShader(info, prepared);
                            }
                            else
                            {
                                int inputBytes = rewrite.DeferredProgramTable.ValidateReplacementSize(rewrite.OutputProgramViews);
                                while (pendingEncodes == MaximumConcurrentShaderTableEncodes
                                    || inputBytes > UnityProgramTable.MaximumDecompressedLength - pendingInputBytes)
                                    FinishOldest();
                                var raw = rewrite.DeferredProgramTable.BuildUncompressed(rewrite.OutputProgramViews);
                                ConversionMeasurements.Add("compression.shader-table.deferred-tables");
                                ConversionMeasurements.Add("compression.shader-table.deferred-input-bytes", raw.LongLength);
                                pending.Enqueue((info, prepared, Task.Run(() => CompressShaderTable(raw, compressionCache), token), inputBytes));
                                pendingEncodes++;
                                pendingInputBytes += inputBytes;
                            }
                        }
                        FinishPending(wait: true);
                    }
                    finally
                    {
                        while (pending?.Count > 0)
                        {
                            // Cancellation or an earlier failure owns the result. Join
                            // the worker without replacing that outcome or publishing.
                            try { pending.Dequeue().Encoding?.GetAwaiter().GetResult(); }
                            catch (Exception) { }
                        }
                    }
                    if (sceneSources != null && sceneSources.Count == shaders.Count)
                        PrepareStandaloneScene(manager, assets, original[index], sceneSources, fileRewrites, scene, token);
                    if (directLoadOnly) directMembers.Add((index, assets, directReplacements));
                    else PublishMember(index, assets);

                    ISet<string> ReadReservedTags()
                    {
                        // The inventory can see installed object replacements.
                        if (!reservedPrimaryTags.IsValueCreated) FinishPending(wait: true);
                        return reservedPrimaryTags.Value;
                    }

                    void FinishPending(bool wait)
                    {
                        while (pending?.Count > 0)
                        {
                            var encoding = pending.Peek().Encoding;
                            if (!wait && encoding != null && !encoding.IsCompleted) break;
                            FinishOldest();
                        }
                    }

                    void FinishOldest()
                    {
                        var work = pending.Dequeue();
                        var callerShader = currentShader;
                        currentShader = work.Info.PathId;
                        if (work.Encoding != null)
                        {
                            pendingEncodes--;
                            pendingInputBytes -= work.InputBytes;
                            ProgramBlob encoded;
                            using (ConversionMeasurements.BeginSpan("compression.shader-table.join"))
                                encoded = work.Encoding.GetAwaiter().GetResult();
                            // A running codec cannot observe cancellation. Check again
                            // before publishing, even when this is the last queued table.
                            token.ThrowIfCancellationRequested();
                            var rewrite = work.Shader.Rewrite;
                            rewrite.DeferredProgramTable.WriteEncoded(encoded);
                            rewrite.DeferredProgramTable = null;
                        }
                        PublishShader(work.Info, work.Shader);
                        currentShader = callerShader;
                    }

                    void PublishShader(AssetFileInfo info, OriginalShaderDependencyScope.Prepared prepared)
                    {
                        var rewrite = prepared.Rewrite;
                        if (rewrite == null)
                        {
                            diagnostics.Add(new BundleDiagnostic("UnsupportedShader", prepared.Rejection, currentFile, info.PathId, prepared.RuleAttempts)
                            {
                                RequiresGrabPassIsolation = (options.AllowPartialConversion || recoverUnsupportedShaders)
                                    && BundleNativeGrabPassSafety.RequiresIsolation(prepared.Tree, token)
                            });
                            return;
                        }
                        rewrite.Report.SerializedFile = currentFile;
                        rewrite.Report.ShaderPathId = info.PathId;
                        // Publish the exact bytes that carry the native proof. Direct
                        // conversion also defers replacing any member until all qualify.
                        byte[] payload = null;
                        if (rewrite.Report.NativeUrpCamera is { } camera)
                        {
                            payload = prepared.Tree.WriteToByteArray(assets.file.Header.Endianness);
                            camera.ShaderSha256 = Hash(payload);
                        }
                        if (rejectShader != null)
                        {
                            string reason = rewrite.Report.RuntimeRequirements.Any(requirement => requirement.DependencyClosure != null)
                                ? "A converted Shader dependency closure requires a jointly admitted graph."
                                : rejectShader(rewrite.Report);
                            if (reason != null)
                            {
                                diagnostics.Add(new BundleDiagnostic("ConsumerShaderHeld", reason, currentFile, info.PathId)
                                {
                                    RequiresGrabPassIsolation = nativeGrabPasses?.Contains(info.PathId) == true
                                });
                                return;
                            }
                        }
                        rewrite.Report.NormalizedDirectionProperty = NormalizedDirection.Find(prepared.Tree, rewrite.OutputProgramViews);
                        reports.Add(rewrite.Report);
                        fileRewrites.Add(info.PathId, rewrite);
                        payload ??= prepared.Tree.WriteToByteArray(assets.file.Header.Endianness);
                        if (directLoadOnly) directReplacements.Add(info.PathId, payload);
                        else info.SetNewData(payload);
                    }
                }
                currentFile = null;
                currentShader = null;
                if (recoverySources != null && diagnostics.Count != 0 && reports.Count > 0
                    && diagnostics.All(diagnostic => diagnostic.Code == "UnsupportedShader"))
                {
                    using var validation = ConversionMeasurements.BeginSpan("conversion.partial-source-validation");
                    foreach (var source in recoverySources)
                    {
                        token.ThrowIfCancellationRequested();
                        var member = original[source.Member];
                        currentFile = member.Name;
                        currentShader = source.Shader;
                        var payload = member.Objects[source.Shader].Payload;
                        Reject(ReferenceEquals(payload.Stream, source.Reader.BaseStream), "PreservationFailure", "Partial validation lost its exact original Shader reader.");
                        // Re-read the immutable range, not the AssetFileInfo that now owns a replacement.
                        var tree = source.Template.MakeValue(source.Reader, payload.Start);
                        Reject(source.Reader.Position == payload.Start + payload.Length, "PreservationFailure", "Partial validation did not read the exact original Shader range.");
                        ShaderInputValidation.ValidateKnownLayout(tree, member.UnityVersion, preserveOnly: ShaderInputValidation.LargeStandaloneStage(tree));
                        ConversionMeasurements.Add("conversion.partial-source-validation.shaders");
                    }
                    currentFile = null;
                    currentShader = null;
                }
                else if (diagnostics.Count > 0 && (!options.AllowPartialConversion || reports.Count == 0))
                    return new BundleConversionResult(null, sourceHash, null, reports.AsReadOnly(), diagnostics.AsReadOnly(), 0);
                if (allowShaderFreeBundle && reports.Count == 0 && renamed == 0)
                {
                    token.ThrowIfCancellationRequested();
                    return new BundleConversionResult(input, sourceHash, sourceHash, reports.AsReadOnly(), diagnostics.AsReadOnly(),
                        original.Where(member => member.Objects != null).Sum(member => member.Objects.Count),
                        animatorTransformProof: animatorTransformProof);
                }
                Reject(reports.Count > 0 || renamed != 0, "UnsupportedBundle", "The bundle contains no serialized Shader objects to convert.");
                if (directLoadOnly)
                {
                    // A non-direct result emits no archive. Capture and validate every retained object
                    // only after the shader route qualifies, before modifying any member or writing output.
                    original = Capture(manager, bundle, token, animatorProofBuilder);
                    animatorTransformProof = animatorProofBuilder.Build();
                    foreach (var member in directMembers)
                    {
                        foreach (var info in member.Assets.file.AssetInfos)
                            if (member.Replacements.TryGetValue(info.PathId, out var replacement)) info.SetNewData(replacement);
                        PublishMember(member.Index, member.Assets);
                    }
                }
                token.ThrowIfCancellationRequested();
                byte[] output = null;
                Stream expandedOutput = null;
                // Partial preparation consumes a verified packed predecessor for its exact hold catalog.
                // Complete outputs still use the existing one-publication expanded route.
                bool publishExpanded = acceptExpanded != null && diagnostics.Count == 0;
                using (ConversionMeasurements.BeginSpan("packaging.archive-write"))
                {
                    if (!publishExpanded)
                    {
                        output = BundleScriptStripper.WriteConvertedBundle(bundle.file, maximumUnpackedBytes, maximumPackedBytes, token);
                        ConversionMeasurements.Add("artifact.output.bytes", output.LongLength);
                    }
                    else
                    {
                        expandedOutput = BundleScriptStripper.OpenWrittenBundle(bundle.file,
                            (long)options.MaximumDecompressedBundleBytes + MaximumDirectoryMetadataSizeBytes + 4096,
                            "Unpacked conversion output", token);
                        ConversionMeasurements.Add("preparation.unpacked.conversion-outputs");
                    }
                }
                using var ownedExpanded = expandedOutput;
                token.ThrowIfCancellationRequested();
                var verificationManager = new AssetsManager();
                int preserved;
                int preservedShaders;
                ReaderOverride outputReader = null;
                try
                {
                    using var verificationMeasurement = ConversionMeasurements.BeginSpan("preservation.output-verification");
                    ConversionMeasurements.Add("verification.archive.complete-attempts");
                    var reopened = expandedOutput == null
                        ? Load(verificationManager, output, "output.bundle", options, token)
                        : verificationManager.LoadBundleFile(expandedOutput, "output.unpacked.bundle", false);
                    if (expandedOutput == null) outputReader = SelectCanonicalReader(reopened, output, options, token, ownedOutput: true);
                    else
                    {
                        Reject(reopened.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize)
                            <= options.MaximumDecompressedBundleBytes, "UnsupportedBundle", "Decompressed bundle exceeds MaximumDecompressedBundleBytes.");
                        for (int i = 0; i < reopened.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            SerializedMemberValidation.Validate(reopened.file, i);
                        }
                    }
                    preserved = Verify(original, Capture(verificationManager, reopened, token), rewrites, verificationManager, reopened, token, out preservedShaders);
                    if (publishExpanded) acceptExpanded(reopened.file);
                }
                finally
                {
                    outputReader?.Restore();
                    verificationManager.UnloadAll(true);
                }
                var result = new BundleConversionResult(output, sourceHash, output == null ? null : Hash(output),
                    reports.AsReadOnly(), diagnostics.AsReadOnly(), preserved, preservedShaders, animatorTransformProof);
                result.RemappedSerializedFields = renamed;
                if (publishExpanded) result.MarkVerifiedForPublication();
                return result;

                void PublishMember(int index, AssetsFileInstance assets)
                {
                    // Only unchanged records borrow their exact captured source. The writer is synchronous.
                    foreach (var info in assets.file.AssetInfos)
                        if (info.Replacer == null)
                            info.Replacer = new BundleScriptStripper.BorrowedObjectReplacer(original[index].Objects[info.PathId].Payload, copyBuffer, token);
                    bundle.file.BlockAndDirInfo.DirectoryInfos[index].SetNewData(assets.file);
                }
            }
            catch (BundleRejected exception)
            { return Failure(exception.Code, exception.Message); }
            catch (ConversionOutputLimitException exception)
            { return Failure("UnsupportedBundle", exception.Message); }
            catch (ShaderValidationException exception)
            { return Failure(exception.Failure == ShaderValidationFailure.ResourceLimit ? "UnsupportedBundle"
                : exception.Failure == ShaderValidationFailure.Preservation ? "PreservationFailure" : "InvalidBundle", exception.Message); }
            catch (SerializedMemberValidation.UnsupportedFormatException exception)
            { return Failure("UnsupportedBundle", exception.Message); }
            catch (Exception exception) when (exception is EndOfStreamException || exception is InvalidDataException || exception is InvalidCastException || exception is FormatException || exception is OverflowException)
            { return Failure("InvalidBundle", exception.Message); }
            finally
            {
                sourceReader?.Restore();
                manager.UnloadAll(true);
            }

            BundleConversionResult Failure(string code, string message)
            {
                diagnostics.Add(new BundleDiagnostic(code, message, currentFile, currentShader));
                return new BundleConversionResult(null, sourceHash, null, reports.AsReadOnly(), diagnostics.AsReadOnly(), 0);
            }
        }

        private static ProgramBlob CompressShaderTable(byte[] raw, ShaderProgramCompressionCache cache)
        {
            using var measurement = ConversionMeasurements.BeginSpan("compression.shader-table.worker");
            return UnityProgramTable.CompressOwned(raw, cache);
        }

        private static AssetsFileInstance ReadAssetsFile(AssetsManager manager, BundleFileInstance bundle, int index)
        {
            ConversionMeasurements.Add("parse.serialized-member.attempts");

            try { return manager.LoadAssetsFileFromBundle(bundle, index, false); }
            catch (Exception exception) when (exception is ArgumentException || exception is IndexOutOfRangeException)
            { throw new InvalidDataException("Bundle member '" + bundle.file.GetFileName(index) + "' has invalid serialized metadata: " + exception.Message, exception); }
        }

        private static AssetTypeValueField ReadShaderField(AssetsManager manager, AssetsFileInstance assets, AssetFileInfo info,
            Dictionary<int, AssetTypeTemplateField> shaderTemplates, bool verifyProgramsOnly = false)
        {
            ConversionMeasurements.Add("parse.shader-object.attempts");

            try { return manager.ReadObjectTree(assets, info, shaderTemplates, verifyProgramsOnly); }
            catch (Exception exception) when (exception is ArgumentException || exception is IndexOutOfRangeException)
            { throw new InvalidDataException("Serialized Shader data or type tree is invalid: " + exception.Message, exception); }
        }

        private static BundleFileInstance Load(AssetsManager manager, byte[] input, string logicalName, BundleConversionOptions options,
            CancellationToken token, Stream unpackedArchive = null)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preparation.archive-load");
            ConversionMeasurements.Add("parse.archive.attempts");
            ConversionMeasurements.Add("parse.archive.input-bytes", input?.LongLength ?? 0);

            Reject(input.Length >= 32 && input.Take(8).SequenceEqual(Encoding.ASCII.GetBytes("UnityFS\0")), "UnsupportedBundle", "Only UnityFS bundle data is supported.");
            using (var reader = new AssetsFileReader(new MemoryStream(input, false)))
            {
                var header = new AssetBundleHeader();
                header.Read(reader);
                Reject(header.FileStreamHeader.TotalFileSize == input.Length, "InvalidBundle", "UnityFS declared size does not match the input.");
                Reject(header.FileStreamHeader.DecompressedSize <= MaximumDirectoryMetadataSizeBytes, "UnsupportedBundle", "Bundle directory metadata exceeds the 32 MiB limit.");
                Reject(header.FileStreamHeader.CompressedSize <= input.Length, "InvalidBundle", "Invalid compressed bundle directory size.");
            }
            var bundle = unpackedArchive != null
                ? ReadBundle(unpackedArchive, logicalName + ".unpacked")
                : ReadBundle(new MemoryStream(input, false), logicalName);
            long decodedSize = 0;
            foreach (var block in bundle.file.BlockAndDirInfo.BlockInfos)
            {
                decodedSize += block.DecompressedSize;
                Reject(decodedSize <= options.MaximumDecompressedBundleBytes, "UnsupportedBundle", "Decompressed bundle exceeds MaximumDecompressedBundleBytes.");
            }
            if (bundle.file.DataIsCompressed)
            {
                ConversionMeasurements.Add("decompression.archive.attempts");
                ConversionMeasurements.Add("decompression.archive.declared-expanded-bytes", decodedSize);
                var unpacked = BundleScriptStripper.OpenUnpackedArchive(bundle.file, options.MaximumDecompressedBundleBytes, token);
                bundle = ReadBundle(unpacked, logicalName + ".unpacked");
            }
            for (var index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                SerializedMemberValidation.Validate(bundle.file, index);
            return bundle;

            BundleFileInstance ReadBundle(Stream stream, string name)
            {
                try { return manager.LoadBundleFile(stream, name, false); }
                catch (Exception exception) when (exception is ArgumentException || exception is IndexOutOfRangeException)
                { throw new InvalidDataException("Invalid UnityFS directory: " + exception.Message, exception); }
            }
        }

        private static byte[] SerializedTypeBytes(TypeTreeType type, AssetsFile file)
        {
            using var stream = new MemoryStream();
            using (var writer = new AssetsFileWriter(stream)) type.Write(writer, file.Header.Version, file.Metadata.TypeTreeEnabled);
            return stream.ToArray();
        }

        private sealed class MemberSnapshot
        {
            internal string Name;
            internal uint Flags;
            internal ObjectSpan Resource;
            internal string UnityVersion;
            internal uint FileVersion;
            internal bool Endianness;
            internal uint Platform;
            internal List<byte[]> Types;
            internal List<byte[]> Externals;
            internal Dictionary<long, ObjectSnapshot> Objects;
        }

        private sealed class ObjectSnapshot
        {
            internal int Type;
            internal int TypeIndex;
            internal ushort ScriptIndex;
            internal int SourceIndex;
            internal ObjectSpan Payload;
        }

        private static List<MemberSnapshot> Capture(AssetsManager manager, BundleFileInstance bundle, CancellationToken token,
            AnimatorTransformProofBuilder animatorProofBuilder = null)
        {
            var snapshots = new List<MemberSnapshot>();
            var scratch = new byte[StreamBufferSizeBytes];
            var names = new HashSet<string>(StringComparer.Ordinal);
            var directory = bundle.file.BlockAndDirInfo.DirectoryInfos;
            for (var index = 0; index < directory.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var member = directory[index];
                Reject(names.Add(member.Name), "InvalidBundle", "Duplicate bundle member name.");
                var snapshot = new MemberSnapshot { Name = member.Name, Flags = member.Flags };
                snapshots.Add(snapshot);
                if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index))
                {
                    bundle.file.GetFileRange(index, out var start, out var size);
                    Reject(size >= 0 && size <= int.MaxValue, "UnsupportedBundle", "Resource member exceeds the supported buffer size.");
                    var stream = bundle.file.DataReader.BaseStream;
                    Reject(start >= 0 && start <= stream.Length && size <= stream.Length - start, "InvalidBundle", "Truncated resource member.");
                    snapshot.Resource = ObjectSpan.Range(stream, start, size);
                    ValidateReadable(snapshot.Resource, scratch, token, "Truncated resource member.");
                    continue;
                }
                var assetsInstance = ReadAssetsFile(manager, bundle, index);
                var assets = assetsInstance.file;
                snapshot.UnityVersion = assets.Metadata.UnityVersion;
                snapshot.FileVersion = assets.Header.Version;
                snapshot.Endianness = assets.Header.Endianness;
                snapshot.Platform = assets.Metadata.TargetPlatform;
                snapshot.Types = new List<byte[]>(assets.Metadata.TypeTreeTypes.Count);
                foreach (var type in assets.Metadata.TypeTreeTypes)
                    snapshot.Types.Add(SerializedTypeBytes(type, assets));
                snapshot.Externals = new List<byte[]>();
                foreach (var external in assets.Metadata.Externals)
                {
                    using (var stream = new MemoryStream())
                    {
                        using (var writer = new AssetsFileWriter(stream)) external.Write(writer);
                        snapshot.Externals.Add(stream.ToArray());
                    }
                }
                var infos = assets.AssetInfos;
                snapshot.Objects = new Dictionary<long, ObjectSnapshot>(infos.Count);
                for (int objectIndex = 0; objectIndex < infos.Count; objectIndex++)
                {
                    var info = infos[objectIndex];
                    Reject(!snapshot.Objects.ContainsKey(info.PathId), "InvalidBundle", "Duplicate serialized object identity.");
                    var payload = ReadObjectSpan(assets, info);
                    ValidateReadable(payload, scratch, token, "Truncated serialized object.");
                    snapshot.Objects.Add(info.PathId, new ObjectSnapshot
                    {
                        SourceIndex = objectIndex, Type = info.GetTypeId(assets), TypeIndex = info.TypeIdOrIndex,
                        ScriptIndex = info.ScriptTypeIndex, Payload = payload
                    });
                }
                // The list is stable during capture. Later scene edits can append objects,
                // so keep this lookup local instead of installing a persistent file index.
                animatorProofBuilder?.CaptureMember(manager, assetsInstance, member.Name, token,
                    id => snapshot.Objects.TryGetValue(id, out var record) ? infos[record.SourceIndex] : null);
            }
            return snapshots;
        }

        // Capture immutable source ranges before AssetsFile.Write relocates object metadata.
        // Their manager-owned readers stay alive through the exact preservation comparison.
        private static ObjectSpan ReadObjectSpan(AssetsFile assets, AssetFileInfo info)
        {
            Reject(info.ByteSize <= int.MaxValue, "UnsupportedBundle", "Serialized object exceeds the supported buffer size.");
            var offset = info.GetAbsoluteByteOffset(assets);
            Reject(offset >= 0 && offset <= assets.Header.FileSize && info.ByteSize <= assets.Header.FileSize - offset, "InvalidBundle", "Serialized object range is invalid.");
            var stream = assets.Reader.BaseStream;
            Reject(offset <= stream.Length && info.ByteSize <= stream.Length - offset, "InvalidBundle", "Truncated serialized object.");
            return ObjectSpan.Range(stream, offset, info.ByteSize);
        }

        internal static byte[] ReadObject(AssetsFile assets, AssetFileInfo info) => ReadObjectSpan(assets, info).Copy();

        // Preserve eager readability validation, including bundles rejected before writing,
        // without retaining a second owned copy of every non-shader payload.
        private static void ValidateReadable(ObjectSpan span, byte[] scratch, CancellationToken token, string truncated)
        {
            span.Stream.Position = span.Start;
            int remaining = span.Length;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                int count = span.Stream.Read(scratch, 0, Math.Min(scratch.Length, remaining));
                Reject(count > 0, "InvalidBundle", truncated);
                remaining -= count;
            }
        }

        private static ReaderOverride SelectCanonicalReader(BundleFileInstance bundle, byte[] bytes,
            BundleConversionOptions options, CancellationToken token, bool ownedOutput = false)
        {
            // Capture retains the existing duplicate-member diagnostic for this invalid case.
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (bundle.file.BlockAndDirInfo.DirectoryInfos.Any(member => !names.Add(member.Name))) return null;
            var canonical = BundleScriptVerificationStream.TryForCanonicalSource(bytes, bundle.file,
                options.MaximumDecompressedBundleBytes, token, ownedOutput);
            if (canonical == null) return null;
            var replacement = new AssetsFileReader(canonical);
            var owner = new ReaderOverride { Bundle = bundle, Original = bundle.file.DataReader, Replacement = replacement };
            bundle.file.DataReader = replacement;
            return owner;
        }

        private sealed class ReaderOverride
        {
            internal BundleFileInstance Bundle;
            internal AssetsFileReader Original, Replacement;
            internal void Restore()
            {
                Bundle.file.DataReader = Original;
                Replacement.Dispose();
            }
        }

        private static int Verify(List<MemberSnapshot> original, List<MemberSnapshot> output,
            Dictionary<string, Dictionary<long, ShaderRewrite>> rewrites, AssetsManager manager, BundleFileInstance bundle, CancellationToken token,
            out int preservedShaders)
        {
            void Check(bool condition, string message) => Reject(condition, "PreservationFailure", message);
            Check(original.Count == output.Count, "Bundle members changed.");
            var preserved = 0;
            var left = new byte[StreamBufferSizeBytes];
            var right = new byte[StreamBufferSizeBytes];
            preservedShaders = 0;
            for (var index = 0; index < original.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var before = original[index];
                var after = output[index];
                Check(before.Name == after.Name && before.Flags == after.Flags, "Bundle member identity or flags changed.");
                Check((before.Resource == null) == (after.Resource == null), "Bundle member type changed.");
                if (before.Resource != null) { Check(before.Resource.Equal(after.Resource, left, right, token), "Streamed resource bytes changed."); continue; }
                Check(before.UnityVersion == after.UnityVersion && before.FileVersion == after.FileVersion && before.Endianness == after.Endianness && before.Platform == after.Platform, "Serialized version or platform changed.");
                Check(before.Types.Count == after.Types.Count && before.Types.Zip(after.Types, (a, b) => a.SequenceEqual(b)).All(equal => equal), "Serialized type trees changed.");
                Check(before.Externals.Count == after.Externals.Count && before.Externals.Zip(after.Externals, (a, b) => a.SequenceEqual(b)).All(equal => equal), "Serialized external references or their order changed.");
                Check(before.Objects.Keys.SequenceEqual(after.Objects.Keys), "Serialized object identities or order changed.");
                rewrites.TryGetValue(before.Name, out var shaders);
                foreach (var pair in before.Objects)
                {
                    var a = pair.Value;
                    var b = after.Objects[pair.Key];
                    Check(a.Type == b.Type && a.TypeIndex == b.TypeIndex && a.ScriptIndex == b.ScriptIndex, "Serialized object type or script identity changed.");
                    if (a.Type == (int)AssetClassID.Shader)
                    {
                        if (shaders != null && shaders.ContainsKey(pair.Key)) continue;
                        Check(a.Payload.Equal(b.Payload, left, right, token), "Unconverted Shader object bytes changed.");
                        preservedShaders++;
                        continue;
                    }
                    Check(a.Payload.Equal(b.Payload, left, right, token), "Non-shader object bytes changed.");
                    preserved++;
                }
                if (shaders == null) continue;
                var assets = ReadAssetsFile(manager, bundle, index);
                using var templateFingerprints = ShaderSerializationSchema.ReuseOwnedTemplateFingerprints();
                var shaderTemplates = new Dictionary<int, AssetTypeTemplateField>();
                foreach (var pair in shaders)
                {
                    token.ThrowIfCancellationRequested();
                    bool standalonePlayer = pair.Value.Report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null
                        || requirement.Unity2021MonoSource != null);
                    var tree = ReadShaderField(manager, assets, assets.file.GetAssetInfo(pair.Key), shaderTemplates,
                        verifyProgramsOnly: !standalonePlayer);
                    var programs = ShaderProgramLayout.Read(tree, LegacyUnlitRule.EntrySize(tree), after.UnityVersion, converted: true).TargetProgramViews;
                    var outputPrograms = pair.Value.OutputProgramViews;
                    Check(programs.Count == outputPrograms.Count, "Patched shader programs changed during serialization.");
                    for (int i = 0; i < outputPrograms.Count; i++)
                        Check(programs[i].Span.SequenceEqual(outputPrograms[i].Span), "Patched shader programs changed during serialization.");
                    var originalPrograms = pair.Value.OriginalProgramViews;
                    Check(programs.Count >= originalPrograms.Count, "Original shader programs changed.");
                    for (int i = 0; i < originalPrograms.Count; i++)
                        Check(programs[i].Span.SequenceEqual(originalPrograms[i].Span), "Original shader programs changed.");
                    bool mixedBackends = ShaderFields.Items(tree, "platforms").Count > 1;
                    if (standalonePlayer || mixedBackends)
                    {
                        using (var reader = new AssetsFileReader(new MemoryStream(before.Objects[pair.Key].Payload.Copy(), false)) { BigEndian = before.Endianness })
                        {
                            var originalTree = tree.TemplateField.MakeValue(reader, 0);
                            if (standalonePlayer)
                                Unity2021OriginalSourceRule.VerifyStandalone(originalTree, tree, pair.Value.Report, after.UnityVersion, before.Endianness);
                            if (mixedBackends)
                                ShaderProgramLayout.VerifyOtherBackends(originalTree, tree, LegacyUnlitRule.EntrySize(tree), after.UnityVersion);
                        }
                    }
                }
            }
            return preserved;
        }

        private sealed class BundleRejected : Exception
        {
            internal readonly string Code;
            internal BundleRejected(string code, string message) : base(message) { Code = code; }
        }

        private static void Reject(bool condition, string code, string message)
        { if (!condition) throw new BundleRejected(code, message); }

        private static string Hash(byte[] bytes)
        {
            ConversionMeasurements.Add("hash.bundle-identity.operations");
            ConversionMeasurements.Add("hash.bundle-identity.bytes", bytes?.LongLength ?? 0);

            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
