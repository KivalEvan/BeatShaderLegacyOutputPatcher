using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Core;
using ShaderConversion.Experimental.BundleIdentity;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private IReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> ordinaryCameraShaders
            = new ReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader>(new Dictionary<ShaderConversionReport, PreparedOrdinaryCameraShader>());
        private IReadOnlyDictionary<ShaderConversionReport, string> ordinaryCameraProjectionFailures
            = new ReadOnlyDictionary<ShaderConversionReport, string>(new Dictionary<ShaderConversionReport, string>());
        /// <summary>Private ordinary camera projections keyed by the exact source conversion report.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader> OrdinaryCameraShaders => ordinaryCameraShaders;
        /// <summary>Ordinary camera projection rejection reasons keyed by source report.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, string> OrdinaryCameraProjectionFailures => ordinaryCameraProjectionFailures;

        /// <summary>Tries private ordinary color projections independently, retaining every original report and existing prepared owner.</summary>
        /// <remarks>Pure cold metadata work. Native resource providers, selected Materials and exact loaded pass selection remain runtime admission.
        /// Load only the returned owner's CopyNativeBytes and resolve its complete catalog/address sets. Repeated reports are not appended again.</remarks>
        public PreparedCurrentUrpForwardBundle WithOrdinaryCameraProjections(IEnumerable<ShaderConversionReport> reports,
            CancellationToken cancellationToken = default)
            => WithOrdinaryCameraProjections(reports, cancellationToken, publishPerReport: false);

        private PreparedCurrentUrpForwardBundle WithOrdinaryCameraProjections(IEnumerable<ShaderConversionReport> reports,
            CancellationToken cancellationToken, bool publishPerReport)
        {
            if (reports == null) throw new ArgumentNullException(nameof(reports));
            cancellationToken.ThrowIfCancellationRequested();
            var requested = reports.ToArray();
            if (requested.Any(report => report == null || !OriginalConversion.Shaders.Any(original => ReferenceEquals(original, report)))
                || requested.Distinct().Count() != requested.Length)
                throw new ArgumentException("Supply unique exact report instances from the complete original conversion.", nameof(reports));
            var successes = ordinaryCameraShaders.ToDictionary(pair => pair.Key, pair => pair.Value);
            var failures = ordinaryCameraProjectionFailures.ToDictionary(pair => pair.Key, pair => pair.Value);
            var inputResults = new List<PreparedInputResolution>();
            var addresses = NativeObjectAddresses.ToList();
            var pendingAddresses = new List<ConvertedObjectAddressIdentity>();
            var current = archive;
            var workspace = publishPerReport ? new OriginalPrivateShaderProjection.ArchiveWorkspace() : null;
            var batch = publishPerReport ? null : new OriginalPrivateShaderProjection.ArchiveBatch(current);
            // A mixed current/native static renderer may move to a layer outside
            // the stock list at bind time. Pure native bundles need no copy.
            foreach (var report in OriginalConversion.Shaders.Where(requested.Contains))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Source.NativeUrpCameraProofs.TryGetValue(report, out var native);
                if (report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0
                    && (native == null || !Source.MayRequirePrivateOverlay(report))
                    || successes.ContainsKey(report) || failures.ContainsKey(report)) continue;
                try
                {
                    OptionalAudioTextureProperties.TryGetValue(report, out var optionalAudio);
                    if (optionalAudio?.SupportsInactiveAudioTexture != true) optionalAudio = null;
                    var artifact = PreparedOrdinaryCameraShader.Create(current, report, out var projected, workspace, batch,
                        InputPolicy.AllowDecorativeOutlineOmission ? OriginalConversion.Shaders : null, optionalAudio, native);
                    var additions = new List<ConvertedObjectAddressIdentity>();
                    Add(report.ShaderPathId); Add(artifact.PrivateShaderPathId);
                    if (publishPerReport)
                    {
                        workspace.Clear();
                        current = projected.AddAddresses(additions, cancellationToken, out var entries);
                        addresses.AddRange(entries);
                    }
                    else
                    {
                        if (!batch.TryCommit()) break;
                        pendingAddresses.AddRange(additions);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    successes.Add(report, artifact);
                    AddInputResolutions(inputResults, report, PreparedInputRole.OrdinaryCamera,
                        privateShader: artifact.PrivateShaderPathId, privateShaderSha256: artifact.PrivateShaderSha256);

                    void Add(long id)
                    {
                        var existing = addresses.Select(entry => entry.Identity).Concat(pendingAddresses)
                            .SingleOrDefault(identity => identity.SerializedFile == report.SerializedFile && identity.PathId == id);
                        if (existing != null)
                        {
                            if (existing.ObjectClass != ConvertedAddressObjectClass.Shader)
                                throw new InvalidDataException("An ordinary Shader address conflicts with another object class.");
                            return;
                        }
                        additions.Add(new ConvertedObjectAddressIdentity(report.SerializedFile, id, ConvertedAddressObjectClass.Shader));
                    }
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                {
                    workspace?.Clear();
                    batch?.Discard();
                    failures.Add(report, error.Message);
                    AddInputResolutions(inputResults, report, PreparedInputRole.OrdinaryCamera, holdReason: error.Message);
                }
            }
            workspace?.Clear();
            if (batch?.HasStagedAddition == true)
            {
                batch.Clear();
                return WithOrdinaryCameraProjections(requested, cancellationToken, publishPerReport: true);
            }
            if (pendingAddresses.Count != 0)
            {
                try
                {
                    var published = batch.Publish(cancellationToken);
                    ConversionMeasurements.Add("preparation.ordinary-projection-batch.archive-writes");
                    ConversionMeasurements.Add("preparation.ordinary-projection-batch.shaders", batch.CommittedCount);
                    batch.Clear();
                    current = published.AddAddresses(pendingAddresses, cancellationToken, out var entries);
                    addresses.AddRange(entries);
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                {
                    batch.Clear();
                    // Replay from this unchanged owner to retain report-specific failures
                    // and successful siblings when the batched publication cannot be verified.
                    return WithOrdinaryCameraProjections(requested, cancellationToken, publishPerReport: true);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var result = WithNativeArchive(current, addresses);
            result.ordinaryCameraShaders = new ReadOnlyDictionary<ShaderConversionReport, PreparedOrdinaryCameraShader>(successes);
            result.ordinaryCameraProjectionFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
            result.CompleteInputResolutions(inputResults);
            return result;
        }
    }
}
