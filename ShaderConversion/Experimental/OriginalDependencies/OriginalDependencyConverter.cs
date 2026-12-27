using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Composes original UnityFS extraction, preparation, explicit binding and existing qualified Shader conversion offline.</summary>
    public static class OriginalDependencyConverter
    {
        /// <summary>Returns a verified atomic consumer/shared pair only when at least one Shader really converts under existing rules.</summary>
        /// <param name="request">Actual original consumer archive, complete exact directory mapping, supplied shared originals and bindings.
        /// Do not mutate buffers, lists or options during this synchronous call.</param>
        /// <param name="options">Positive stage budgets and opt-in partial/tag/font-exclusion policy, snapshotted before allocation;
        /// null uses strict defaults.</param>
        /// <param name="cancellationToken">Checked between snapshots, decompression blocks, members, Shaders and preservation stages.
        /// Individual codec/hash/library parse calls cannot be interrupted.</param>
        /// <returns>Caller-owned final pair, or structured rejection with no archive bytes. Intermediate preparation/binding reports are not output.</returns>
        /// <exception cref="ArgumentNullException">Required request, bytes or collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A resource limit is not positive.</exception>
        /// <exception cref="OperationCanceledException">Canceled; no partial result is returned.</exception>
        /// <remarks>Concurrent calls use independent snapshots and readers. This API performs no file, discovery, native or Unity access.
        /// It retains all original consumer members/order/flags and actual supported outer headers. Source binding hashes mean original
        /// supplied bytes and are explicitly remapped after verification. Existing standalone/dependency/fallback/lighting/GrabPass/SPI
        /// guards remain active. Only reported qualified Shader payloads are imported from BundleConverter; its normalized storage is discarded.
        /// Original programs, pointers, metadata strings/types/externals, unsupported/nonShader payloads and raw gaps remain protected.
        /// PreserveFontsExcluded keeps whole original fonts and their exclusively font-used pointer closure, records unresolved literal
        /// font comparisons as EXCLUDED and makes released output partial. It does not assert Font/$Font equivalence or waive non-font
        /// checks. A non-font use of the excluded closure rejects; original AssetBundle Object preload entries are retention only.
        /// Strict rejection in either archive suppresses the entire pair. Partial output requires explicit opt-in, no fatal diagnostics and at
        /// least one real conversion across the pair. Runtime admission is always blocked; reported requirements are not fulfilled by storage.</remarks>
        public static OriginalDependencyConversionResult Convert(OriginalDependencyConversionRequest request,
            OriginalDependencyConversionOptions options = null, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.ConsumerArchiveBytes == null) throw new ArgumentNullException(nameof(request.ConsumerArchiveBytes));
            var o = OriginalConversionInput.Options(options);
            var result = EmptyResult(); string stage = "Snapshot"; string memberId = null;
            OriginalArchiveRole? role = null;
            var preparation = new OriginalConversionPreparation();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var r = OriginalConversionInput.Snapshot(request, o, cancellationToken);
                result.ConsumerSourceSha256 = Hash(r.ConsumerArchiveBytes);
                result.ConsumerSourceProvenanceAssertion = r.ConsumerProvenance.Assertion;
                var package = preparation.Build(r, o, result, cancellationToken);
                var records = result.Members.ToList();
                var consumerConvention = preparation.ConsumerConvention;
                memberId = null; role = null;
                stage = "Convert";
                var candidateMembers = new List<OriginalUnityFsArchive.Member>();
                var convertedMembers = new List<OriginalUnityFsArchive.Member>();
                var reports = new List<OriginalShaderConversionRecord>(); var diagnostics = new List<OriginalConversionDiagnostic>();
                result.Shaders = reports.AsReadOnly(); result.Diagnostics = diagnostics.AsReadOnly();
                bool acceptedShared = ConvertArchive(OriginalArchiveRole.SharedOriginal, package.SharedArchiveBytes, candidateMembers);
                bool acceptedConsumer = ConvertArchive(OriginalArchiveRole.Consumer, package.ConsumerArchiveBytes, convertedMembers);
                if (!acceptedShared || !acceptedConsumer || reports.Count == 0)
                {
                    if (reports.Count == 0) diagnostics.Add(Diagnostic("Convert", null, "ZeroConversion", "No Shader converted across the archive pair."));
                    return Rejected(result);
                }
                stage = "Release"; role = null;
                cancellationToken.ThrowIfCancellationRequested();
                Require(candidateMembers.Sum(m => (long)m.Bytes.Length) + convertedMembers.Sum(m => (long)m.Bytes.Length) <= o.MaximumExpandedBytes,
                    "Final aggregate expanded membership exceeds MaximumExpandedBytes.");
                byte[] sharedOutput = OriginalUnityFsArchive.Write(r.SharedConvention, candidateMembers, o.MaximumOutputBytes, cancellationToken);
                byte[] consumerOutput = OriginalUnityFsArchive.Write(consumerConvention, convertedMembers, o.MaximumOutputBytes - sharedOutput.Length, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                result.SharedOutputSha256 = Hash(sharedOutput); result.ConsumerOutputSha256 = Hash(consumerOutput);
                result.IsPartial = diagnostics.Count != 0 || result.FontExcluded;
                foreach (var record in records)
                {
                    var list = record.Archive == OriginalArchiveRole.Consumer ? convertedMembers : candidateMembers;
                    record.ConvertedSha256 = Hash(list.Single(m => m.Name == record.OutputName).Bytes);
                }
                cancellationToken.ThrowIfCancellationRequested();
                result.SharedArchiveBytes = sharedOutput; result.ConsumerArchiveBytes = consumerOutput;
                return result;

                bool ConvertArchive(OriginalArchiveRole archiveRole, byte[] boundBytes, List<OriginalUnityFsArchive.Member> finalMembers)
                {
                    role = archiveRole;
                    int remainingExpanded = o.MaximumExpandedBytes - (archiveRole == OriginalArchiveRole.Consumer ? (int)candidateMembers.Sum(m => (long)m.Bytes.Length) : 0);
                    Require(remainingExpanded > 0, "No remaining aggregate expanded conversion budget.");
                    var bound = new OriginalConversionArchiveReader(boundBytes, o.MaximumExpandedBytes, o.MaximumMembers, cancellationToken);
                    var excludedShaders = package.FontExcludedObjects.Where(f => f.Archive == archiveRole && f.ClassId == 48)
                        .GroupBy(f => f.MemberName).ToDictionary(g => g.Key, g => new HashSet<long>(g.Select(f => f.PathId)), StringComparer.Ordinal);
                    int shaders = 0;
                    foreach (var m in bound.Members.Where(m => (m.Flags & 4) != 0))
                        using (var f = new PreparedSerializedFile(m.Bytes, OriginalConversionInput.PackageLimits(o)))
                        {
                            f.ScanReferences(OriginalConversionInput.PackageLimits(o), cancellationToken);
                            excludedShaders.TryGetValue(m.Name, out var excluded);
                            shaders += f.Objects.Count(ob => ob.ClassId == 48 && (excluded == null || !excluded.Contains(ob.Id)));
                        }
                    if (shaders == 0)
                    {
                        PreserveAuxiliary();
                        return true;
                    }
                    // Member data plus independently bounded directory/header storage, not a whole-process memory bound.
                    int unpackedCap = (int)Math.Min(int.MaxValue, o.MaximumExpandedBytes + 32L * 1024 * 1024 + 8192);
                    var producer = BundleConverter.ConvertBounded(boundBytes, new BundleConversionOptions { AddUrpTags = o.AddUrpTags,
                        AllowPartialConversion = o.AllowPartialConversion, MaximumInputBytes = o.MaximumOutputBytes,
                        MaximumDecompressedBundleBytes = o.MaximumExpandedBytes }, unpackedCap, o.MaximumOutputBytes, cancellationToken, excludedShaders);
                    foreach (var d in producer.Diagnostics)
                    {
                        var record = records.SingleOrDefault(m => m.Archive == archiveRole && m.OutputName == d.SerializedFile);
                        diagnostics.Add(new OriginalConversionDiagnostic { Stage = "Convert", Archive = archiveRole, MemberId = record?.MemberId,
                            MemberName = d.SerializedFile, ShaderPathId = d.ShaderPathId, Code = d.Code, Message = d.Message,
                            RuleAttempts = d.RuleAttempts, Location = new ShaderConversionLocation("Convert", "BundleConverter",
                                archiveRole.ToString(), record?.MemberId, d.SerializedFile, d.ShaderPathId) });
                    }
                    foreach (var report in producer.Shaders)
                    {
                        var record = records.Single(m => m.Archive == archiveRole && m.OutputName == report.SerializedFile);
                        reports.Add(new OriginalShaderConversionRecord { Archive = archiveRole, MemberId = record.MemberId, MemberName = record.OutputName, Report = report });
                    }
                    if (producer.Diagnostics.Any(d => d.Code != "UnsupportedShader")) return false;
                    if (!producer.HasOutput)
                    {
                        // Strictly unsupported archives never count attempted reports as committed conversions.
                        bool allowed = o.AllowPartialConversion && producer.Shaders.Count == 0 && producer.Diagnostics.Count == shaders;
                        if (allowed) PreserveAuxiliary();
                        return allowed;
                    }
                    stage = "Preserve";
                    var produced = new OriginalConversionArchiveReader(producer.BundleBytes, o.MaximumExpandedBytes, o.MaximumMembers, cancellationToken);
                    OriginalConversionPreservation.Import(bound.Members, produced.Members, archiveRole, producer.Shaders, records,
                        finalMembers, result, o, remainingExpanded, cancellationToken);
                    foreach (var fontObject in package.FontExcludedObjects.Where(f => f.Archive == archiveRole))
                    {
                        var preserved = records.Single(m => m.MemberId == fontObject.MemberId).Objects.Single(ob => ob.PathId == fontObject.PathId);
                        Require(preserved.RawExact && preserved.AfterSha256 == fontObject.AfterSha256,
                            "Font-excluded whole object changed during conversion.");
                    }
                    stage = "Convert"; return true;

                    void PreserveAuxiliary()
                    {
                        stage = "Preserve";
                        OriginalConversionPreservation.Import(bound.Members, bound.Members, archiveRole, new List<ShaderConversionReport>(), records,
                            finalMembers, result, o, remainingExpanded, cancellationToken);
                        stage = "Convert";
                    }
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is NotSupportedException || e is EndOfStreamException ||
                e is DecoderFallbackException || e is EncoderFallbackException || e is OverflowException || e is IndexOutOfRangeException || e is ArgumentException && !(e is ArgumentNullException))
            {
                if (stage == "Snapshot") { stage = preparation.Stage; role = preparation.Role; memberId = preparation.MemberId; }
                var diagnostics = result.Diagnostics.ToList();
                var d = Diagnostic(stage, role, stage == "Preserve" ? "PreservationFailure" : e is NotSupportedException ? "UnsupportedInput" : "InvalidInput", e.Message);
                d.MemberId = memberId; diagnostics.Add(d); result.Diagnostics = diagnostics.AsReadOnly(); return Rejected(result);
            }
        }

        private static OriginalConversionDiagnostic Diagnostic(string stage, OriginalArchiveRole? role, string code, string message) =>
            new OriginalConversionDiagnostic { Stage = stage, Archive = role, Code = code, Message = message };
        internal static OriginalDependencyConversionResult Rejected(OriginalDependencyConversionResult result)
        {
            result.ConsumerArchiveBytes = null; result.SharedArchiveBytes = null;
            result.ConsumerOutputSha256 = null; result.SharedOutputSha256 = null; result.IsPartial = false;
            foreach (var record in result.Members)
            {
                record.ConvertedSha256 = null;
                record.Objects = new List<OriginalObjectPreservationRecord>().AsReadOnly(); record.Gaps = new List<OriginalGapPreservationRecord>().AsReadOnly();
            }
            result.ConversionStorageEdits = new List<OriginalStorageEditRecord>().AsReadOnly(); return result;
        }
        internal static OriginalDependencyConversionResult EmptyResult() => new OriginalDependencyConversionResult {
            Diagnostics = new List<OriginalConversionDiagnostic>().AsReadOnly(), Shaders = new List<OriginalShaderConversionRecord>().AsReadOnly(),
            Members = new List<OriginalConversionMemberRecord>().AsReadOnly(), BindingHashes = new List<OriginalConversionBindingRecord>().AsReadOnly(),
            BoundMembers = new List<OriginalMemberPreservationRecord>().AsReadOnly(), BoundExternals = new List<OriginalExternalBindingRecord>().AsReadOnly(),
            BoundStreams = new List<OriginalStreamBindingRecord>().AsReadOnly(), BindingStorageEdits = new List<OriginalStorageEditRecord>().AsReadOnly(),
            ConversionStorageEdits = new List<OriginalStorageEditRecord>().AsReadOnly(), OriginalDependencyRuntimeRequirements = new List<string> {
                "Native dependency load order, scoped reference binding, ownership and lifetimes remain unproved.",
                "Missing scripts, parsed fallback/dependency execution and original asset dependency closure remain unfulfilled.",
                "Original streams must be opened and all reported Shader buffers/textures/pass requirements supplied by the actual runtime.",
                "URP lighting/shadows/GrabPass and SPI rendering require independent native/GPU evidence; this offline pair is not admitted." }.AsReadOnly(),
            FontTypeExclusions = new List<OriginalFontTypeExclusionRecord>().AsReadOnly(),
            FontExcludedObjects = new List<OriginalFontObjectExclusionRecord>().AsReadOnly() };
        private static string Hash(byte[] b) => OriginalDependencyPackageBuilder.Hash(b);
        private static void Require(bool value, string message) => PreparedSerializedFile.Require(value, message);
    }

}
