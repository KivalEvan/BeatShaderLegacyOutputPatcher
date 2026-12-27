using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Produces complete, unadmitted offline transport artifacts for a reference-selected original Shader closure.</summary>
    public static partial class OriginalRequiredShaderGraphConverter
    {
        /// <summary>Converts every required non-font consumer Shader and its exact stored dependency closure atomically.</summary>
        /// <param name="request">Complete original consumer archive, shared resources, authentic schemas and explicit original bindings.
        /// Caller bytes and nested lists must remain stable until this synchronous call returns. The call snapshots them and does not mutate them.</param>
        /// <param name="options">Existing positive composition budgets and tag policy, copied once. Font handling requires explicit PreserveFontsExcluded=true or
        /// PreserveFontRecords=true (mutually exclusive). The latter retains Font records and converts shared non-font demand. PreserveUnresolvedNamedFallbacks retains absent named fallbacks as mandatory unfulfilled
        /// requirements while converting all selected stored programs. UseStockUrpFallbackApproximations selects the separately supplied
        /// stock URP pack. PreserveUnresolvedParsedDependencies retains qualified rootless opaque declarations without association.
        /// PreserveIsolatedProgramlessShaders keeps verified catalog-only empty Shader objects as local holds without conversion.
        /// AllowTessellationPointTopologyApproximation explicitly permits a reported triangle-to-point hull derivative
        /// for an otherwise qualified pipeline whose downstream geometry input requires points.
        /// These options never grant runtime admission. AllowPartialConversion has no effect: every selected owner must convert.</param>
        /// <param name="cancellationToken">Checked between bounded parsing, graph, program, preservation and output stages.
        /// Individual existing compression calls are not interruptible. Cancellation releases no artifacts.</param>
        /// <returns>Caller-owned shared and consumer artifacts only after the complete selected closure passes all gates, or diagnostics
        /// with no artifact buffers. RuntimeAdmissionAllowed is always false. Retained unsupported Shaders are never claimed supported.</returns>
        /// <exception cref="ArgumentNullException">Request, its archive bytes or a required nested list is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A configured resource limit is not positive.</exception>
        /// <exception cref="OperationCanceledException">Cancellation is requested; no artifact is returned.</exception>
        /// <remarks>Concurrent calls are independent. Roots comprise all non-font consumer class48 owners and every non-font consumer
        /// PPtr&lt;Shader&gt; occurrence. Full semantic object reachability rejects omitted Shader owners. No name, owner allowlist, provider,
        /// caller capability or evidence receipt selects conversion. All non-font Shaders receive existing recognized-parts preflight.
        /// Known malformed data, cycles, missing targets, budgets, unsupported required owners and preservation failures reject atomically.
        /// Selected graphs have at most 4096 nodes and 4096 occurrences; existing per-owner/depth and byte/program limits also apply.
        /// This entry performs no native operations, input-history certification, target ownership qualification, or whole-asset admission.</remarks>
        public static OriginalUnadmittedShaderGraphResult ConvertUnadmitted(OriginalDependencyConversionRequest request,
            OriginalDependencyConversionOptions options = null, CancellationToken cancellationToken = default)
            => ConvertCore(request, options, cancellationToken, null);

        private static OriginalUnadmittedShaderGraphResult ConvertCore(OriginalDependencyConversionRequest request,
            OriginalDependencyConversionOptions options, CancellationToken cancellationToken, OriginalConversionPreparation.OwnedConsumerPreparation owned)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.ConsumerArchiveBytes == null) throw new ArgumentNullException(nameof(request.ConsumerArchiveBytes));
            var configuration = OriginalConversionInput.Options(options);
            var result = new OriginalUnadmittedShaderGraphResult();
            var receipts = OriginalDependencyConverter.EmptyResult();
            var preparation = new OriginalConversionPreparation();
            using var addressFacts = Core.DxbcAddressRequestScope.Begin();
            using var preparedInputs = new OriginalUnityFsArchive.PreparedInputs();
            OriginalRequiredShaderGraphCoordinator graph = null;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var snapshot = OriginalConversionInput.Snapshot(request, configuration, cancellationToken, owned);
                receipts.ConsumerSourceSha256 = OriginalDependencyPackageBuilder.Hash(snapshot.ConsumerArchiveBytes);
                receipts.ConsumerSourceProvenanceAssertion = snapshot.ConsumerProvenance.Assertion;
                var package = preparation.Build(snapshot, configuration, receipts, cancellationToken, owned, preparedInputs);
                graph = new OriginalRequiredShaderGraphCoordinator(package, receipts, configuration, cancellationToken, preparedInputs);
                graph.Convert();
                graph.Commit(snapshot, preparation.ConsumerConvention, result);
            }
            catch (Exception e) when (e is ShaderValidationException || e is UnsupportedShaderException || e is InvalidDataException
                || e is NotSupportedException || e is EndOfStreamException || e is DecoderFallbackException || e is EncoderFallbackException
                || e is OverflowException || e is IndexOutOfRangeException || e is ArgumentException && !(e is ArgumentNullException))
            {
                string stage = graph?.Stage ?? preparation.Stage;
                string code = e is ShaderValidationException validation ? validation.Failure == ShaderValidationFailure.ResourceLimit ? "ResourceLimit"
                    : validation.Failure == ShaderValidationFailure.Preservation ? "PreservationFailure" : "InvalidInput"
                    : e is UnsupportedShaderException ? "UnsupportedRequiredShader" : e is NotSupportedException ? "UnsupportedInput"
                    : stage == "Preserve" || stage == "Release" ? "PreservationFailure" : "InvalidInput";
                result.Diagnostics = new[] { new OriginalConversionDiagnostic { Stage = stage, Archive = graph == null ? preparation.Role : graph.Role,
                    MemberId = graph == null ? preparation.MemberId : graph.MemberId, MemberName = graph == null ? preparation.MemberName : graph.MemberName,
                    ShaderPathId = graph?.OwnerPathId, Code = code, Message = e.Message, Location = graph?.Location
                        ?? new ShaderConversionLocation(stage, "Prepare", preparation.Role?.ToString(), preparation.MemberId, preparation.MemberName),
                    RuleAttempts = graph?.RuleAttempts ?? (e as UnsupportedShaderException)?.RuleAttempts ?? Array.Empty<ShaderRuleAttempt>() } };
                OriginalDependencyConverter.Rejected(receipts);
            }
            finally { graph?.Dispose(); }
            result.ConsumerSourceSha256 = receipts.ConsumerSourceSha256;
            result.Members = receipts.Members; result.BindingHashes = receipts.BindingHashes; result.Externals = receipts.BoundExternals;
            result.Streams = receipts.BoundStreams; result.BindingStorageEdits = receipts.BindingStorageEdits;
            result.ConversionStorageEdits = receipts.ConversionStorageEdits;
            result.fontRecordsPolicySelected = receipts.fontRecordsPolicySelected;
            result.FontTypeExclusions = receipts.FontTypeExclusions; result.FontExcludedObjects = receipts.FontExcludedObjects;
            return result;
        }
    }
}
