using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Core;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Exact retained object/type lineage for one selected ContentFile member.</summary>
    public sealed class OriginalSelectedContentMemberProjection
    {
        internal OriginalSelectedContentMemberProjection(OriginalContentLoadPlan.Member member, string before, string after,
            int originalCount, OriginalSharedObjectProjection[] objects,
            Dictionary<long, CaptureRendererEdit> rendererEdits = null)
        { MemberId = member.Id; MemberName = member.Name; OriginalSha256 = before; ProjectedSha256 = after;
            OriginalObjectCount = originalCount; RetainedObjects = Array.AsReadOnly(objects); RendererEdits = rendererEdits; }
        internal readonly IReadOnlyDictionary<long, CaptureRendererEdit> RendererEdits;
        /// <summary>Unchanged owning member key.</summary>
        public string MemberId { get; }
        /// <summary>Unchanged native member name.</summary>
        public string MemberName { get; }
        /// <summary>Exact predecessor member hash.</summary>
        public string OriginalSha256 { get; }
        /// <summary>Exact projected member hash.</summary>
        public string ProjectedSha256 { get; }
        /// <summary>Predecessor object count.</summary>
        public int OriginalObjectCount { get; }
        /// <summary>Retained payloads and type records, in original object order.</summary>
        public IReadOnlyList<OriginalSharedObjectProjection> RetainedObjects { get; }
        /// <summary>Objects outside the selected recursive pointer and Material-owner closure.</summary>
        public int OmittedObjectCount => OriginalObjectCount - RetainedObjects.Count;
    }

    /// <summary>Distinct ContentFile-only preview of an authenticated prefab and its complete retained owner closure.</summary>
    /// <remarks>The complete converted consumer and its original source plan remain unchanged. This derivative omits
    /// unrelated objects, including the AssetBundle container; use ContentFile/GetObject by the authenticated PathID,
    /// never AssetBundle.LoadAsset or address enumeration. Retained payloads, type records, external tables and every
    /// stream member remain byte-exact. Only an unchanged source or tag-only identity predecessor is supported;
    /// named Shader services and nonordinary passes reject by default. The explicit capture-qualified factory can retain
    /// unchanged dependency declarations with complete source roots. No shader execution, capture service or production admission is granted.</remarks>
    public sealed partial class OriginalSelectedPrefabPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        internal readonly PreviewOriginalCaptureScope CaptureScope;
        private OriginalSelectedPrefabPreviewPlan(OriginalContentPlanData data, string consumerSource, string sharedSource,
            OriginalSelectedContentMemberProjection[] members, int qualifiedCaptures = 0, int referencedFallbacks = 0,
            long? cameraCompanionPathId = null, long? cameraTargetPathId = null,
            PreparedVertexOffscreenPreview vertexOffscreen = null, string vertexOffscreenHold = null,
            PreviewOriginalCaptureScope captureScope = null)
        { Data = data; OriginalConsumerSha256 = consumerSource; OriginalSharedSha256 = sharedSource;
            Members = Array.AsReadOnly(members); QualifiedCaptureShaderCount = qualifiedCaptures;
            RetainedFallbackSourceShaderCount = referencedFallbacks;
            CameraCompanionPathId = cameraCompanionPathId; CameraTargetPathId = cameraTargetPathId;
            VertexOffscreen = vertexOffscreen; VertexOffscreenHold = vertexOffscreenHold; CaptureScope = captureScope; }
        /// <summary>Always false.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Always false; unrelated consumer objects are deliberately omitted.</summary>
        public bool PreservesCompleteConsumer => false;
        /// <summary>Exact predecessor consumer hash.</summary>
        public string OriginalConsumerSha256 { get; }
        /// <summary>Exact predecessor shared hash.</summary>
        public string OriginalSharedSha256 { get; }
        /// <summary>Exact private consumer projection hash.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>Exact private shared projection hash.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Address authenticated against the unchanged complete source container.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Authenticated original local GameObject ID used by ContentFile.GetObject.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Optional camera-only companion root in the same consumer member as the selected prefab.</summary>
        public long? CameraCompanionPathId { get; }
        /// <summary>Optional original RenderTexture used by both the companion Camera and a selected Material.</summary>
        public long? CameraTargetPathId { get; }
        /// <summary>Optional ordered VertexLit producer discovered from the selected materials and their original camera.</summary>
        public PreparedVertexOffscreenPreview VertexOffscreen { get; }
        /// <summary>Preparation reason when an identified VertexLit producer could not be retained safely.</summary>
        public string VertexOffscreenHold { get; }
        /// <summary>All projected serialized members and immutable retained-object receipts.</summary>
        public IReadOnlyList<OriginalSelectedContentMemberProjection> Members { get; }
        /// <summary>Typed level requests and their capture preparation results when built from a catalog.</summary>
        public IReadOnlyList<OriginalContentAssetCatalog.Entry> AssetEntries => Data.AssetEntries;
        /// <summary>Exact source Shaders whose programless initial capture has a separately authenticated lineage; no resource or draw is admitted.</summary>
        public int QualifiedCaptureShaderCount { get; }
        /// <summary>Fallback-bearing source Shaders with their complete serialized dependency vector retained; names, selection and execution remain unqualified.</summary>
        public int RetainedFallbackSourceShaderCount { get; }
        /// <summary>Caller-owned consumer bytes; changing them cannot change this plan.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Caller-owned shared bytes; changing them cannot change this plan.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        /// <summary>Projects the source plan's exact selected prefab, recursive PPtrs and stored Material owners.</summary>
        /// <param name="source">Verified complete-consumer source plan, unchanged.</param>
        /// <param name="graph">The exact unedited conversion graph supplying source and all pointer/stream receipts.</param>
        /// <param name="selectedReports">Exact graph report identities already selected by the prefab renderer/material traversal.</param>
        /// <param name="identity">Optional tag-only identity predecessor from this exact source plan.</param>
        /// <param name="limits">Positive existing archive/object/field budgets, or null for defaults.</param>
        /// <returns>A private ContentFile plan with exact closure membership and byte-preservation receipts.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source identity, selected owner, pointer, stream or payload differs.</exception>
        /// <exception cref="NotSupportedException">A retained container, script/type dependency or other unsupported composition is required.</exception>
        public static OriginalSelectedPrefabPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            OriginalSubshaderIdentityPreviewPlan identity = null, OriginalContentPlanLimits limits = null)
            => CreateCore(source, graph, selectedReports, identity, limits, null);

        /// <summary>Qualifies retained capture sources without building unused capture-free archives.</summary>
        /// <remarks>Uses the existing complete capture reader and original source/pass hashes. The returned source projection
        /// preserves the same objects and resource receipts as the capture-artifact overload. It supplies no native capture or draw service.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureQualified(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports)
            => CreateCaptureQualifiedCore(source, graph, selectedReports, null);

        /// <summary>Also retains an explicitly selected camera-only prefab that writes an original texture used by the primary prefab.</summary>
        /// <remarks>Retains the producer and consumer in one lease. Camera activation, render order and feedback prevention belong to the caller.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureQualifiedWithCamera(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, string cameraAddress)
        {
            if (string.IsNullOrEmpty(cameraAddress)) throw new ArgumentException("Supply an exact camera prefab address.", nameof(cameraAddress));
            return CreateCaptureQualifiedCore(source, graph, selectedReports, cameraAddress);
        }

        private static OriginalSelectedPrefabPreviewPlan CreateCaptureQualifiedCore(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, string cameraAddress,
            byte[] vertexCarrier = null, int carrierPass = 0, System.Threading.CancellationToken cancellation = default)
        {
            if (source == null || graph == null || selectedReports == null) throw new ArgumentNullException();
            var reports = selectedReports.Distinct().ToArray();
            var captures = reports.Where(PreviewCameraCaptureArtifact.DeclaresCapture).ToArray();
            cancellation.ThrowIfCancellationRequested();
            var captureScope = captures.Length == 0 ? null : PreviewOriginalCaptureScope.Read(graph);
            var qualified = new Dictionary<(string member, long id), CaptureQualification>();
            foreach (var report in captures)
            {
                cancellation.ThrowIfCancellationRequested();
                var shader = graph.Shaders.SingleOrDefault(record => ReferenceEquals(record.Report, report));
                OriginalContentArchive.Require(shader != null, "Selected capture qualification has no exact original graph report.");
                var member = source.Data.Members.Single(value => value.Id == shader.MemberId);
                var archive = member.Role == OriginalArchiveRole.Consumer ? source.Data.ConsumerBytes : source.Data.SharedBytes;
                qualified.Add((shader.MemberId, shader.PathId), QualifyCaptureSource(archive, shader.OutputPayloadSha256, report, captureScope));
            }
            return CreateCore(source, graph, reports, null, null, qualified, cameraAddress, vertexCarrier, carrierPass, cancellation,
                captureScope: captureScope);
        }

        private static CaptureQualification QualifyCaptureSource(byte[] archive, string shaderHash,
            ShaderConversionReport report, PreviewOriginalCaptureScope captureScope)
        {
            var omission = captureScope?.FindOmission(report);
            return omission != null ? QualifyCaptureOmission(shaderHash, omission)
                : QualifyCapture(shaderHash, report, PreviewMonoShaderContract.ReadCameraCapturePasses(archive, report, null, captureScope));
        }

        /// <summary>Prepares a selected prefab and discovers its authored VertexLit offscreen producer using the supplied player carrier.</summary>
        /// <remarks>The optional camera address remains the independent camera-only scene feed. An unsupported VertexLit
        /// producer yields a hold reason while the rest of the selected prefab retains its normal compatibility plan.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureQualifiedWithVertexOffscreen(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports, string cameraAddress,
            byte[] playerCarrier, int carrierPass, System.Threading.CancellationToken cancellationToken = default)
        {
            if (playerCarrier == null) throw new ArgumentNullException(nameof(playerCarrier));
            if (carrierPass < 0) throw new ArgumentOutOfRangeException(nameof(carrierPass));
            return CreateCaptureQualifiedCore(source, graph, selectedReports, cameraAddress, playerCarrier, carrierPass, cancellationToken);
        }

        /// <summary>Projects unchanged source objects using separate exact capture-omission receipts.</summary>
        /// <remarks>Supply capture artifacts created from this source plan's exact consumer/projected-shared bytes and original selected reports.
        /// Their derivative bytes are never projected or loaded here. Complete original serialized dependency vectors and programless UsePass declarations
        /// may also be retained without resolving names. Controlled native loading may still link source Shaders and compose imported passes;
        /// pass ordinals, fallback selection, camera, scene-color and renderer ownership remain separate runtime obligations.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureQualified(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            IEnumerable<PreviewCameraCaptureArtifact> captures, OriginalContentPlanLimits limits = null)
        {
            if (source == null || graph == null || selectedReports == null || captures == null) throw new ArgumentNullException();
            var reports = selectedReports.Distinct().ToArray();
            var artifacts = captures.ToArray();
            OriginalContentArchive.Require(artifacts.Length <= 2 && artifacts.All(artifact => artifact != null)
                && artifacts.Select(artifact => artifact.OriginalSha256).Distinct(StringComparer.Ordinal).Count() == artifacts.Length
                && artifacts.All(artifact => artifact.OriginalSha256 == source.ConsumerSha256 || artifact.OriginalSha256 == source.SharedSha256),
                "Selected capture qualification needs the exact unchanged consumer/projected-shared archive identities.");
            var qualified = new Dictionary<(string member, long id), CaptureQualification>();
            foreach (var report in reports.Where(PreviewCameraCaptureArtifact.DeclaresCapture))
            {
                var shader = graph.Shaders.SingleOrDefault(record => ReferenceEquals(record.Report, report));
                OriginalContentArchive.Require(shader != null, "Selected capture qualification has no exact original graph report.");
                var member = source.Data.Members.Single(value => value.Id == shader.MemberId);
                string archiveHash = member.Role == OriginalArchiveRole.Consumer ? source.ConsumerSha256 : source.SharedSha256;
                var artifact = artifacts.SingleOrDefault(value => value.OriginalSha256 == archiveHash);
                OriginalContentArchive.Require(artifact != null && artifact.ShaderLineage.TryGetValue(Tuple.Create(member.Name, shader.PathId), out var lineage)
                    && lineage.Item1 == shader.OutputPayloadSha256,
                    "Selected capture qualification differs from its exact source Shader payload.");
                var omission = artifact.Omissions.SingleOrDefault(value => ReferenceEquals(value.Report, report));
                qualified.Add((shader.MemberId, shader.PathId), omission != null
                    ? QualifyCaptureOmission(shader.OutputPayloadSha256, omission)
                    : QualifyCapture(shader.OutputPayloadSha256, report, artifact.Contracts));
            }
            return CreateCore(source, graph, reports, null, limits, qualified);
        }

        private static CaptureQualification QualifyCapture(string shaderHash, ShaderConversionReport report,
            IEnumerable<PreviewMonoShaderContract> sourceContracts)
        {
            var contracts = sourceContracts.Where(contract => ReferenceEquals(contract.Report, report)).ToArray();
            OriginalContentArchive.Require(contracts.Length == 1 && contracts[0].Capture != null,
                "Selected capture qualification requires one complete authenticated continuation.");
            var capture = contracts[0].Capture;
            OriginalContentArchive.Require(capture.SourceCapturePass == 0 && capture.SourceOrdinaryPass == 1
                && capture.DerivativeOrdinaryPass == 0 && (capture.TextureDimension == 2 || capture.TextureDimension == 5),
                "Selected capture qualification requires its initial programless capture and sole ordinary continuation.");
            return new CaptureQualification(shaderHash, capture.CapturePassSha256, capture.ShadowPassSha256 == null
                ? new[] { capture.OrdinaryPassSha256 } : new[] { capture.OrdinaryPassSha256, capture.ShadowPassSha256 });
        }

        private static CaptureQualification QualifyCaptureOmission(string shaderHash, PreviewCameraCaptureOmission omission)
        {
            OriginalContentArchive.Require(omission.SourceShaderSha256 == shaderHash,
                "Selected capture omission differs from its exact source Shader payload.");
            return new CaptureQualification(shaderHash, omission.Pass.CapturePassSha256, omission.RetainedOrdinaryPassSha256);
        }

        private sealed class CaptureQualification
        {
            internal readonly string Shader, Capture;
            internal readonly IReadOnlyList<string> OrdinaryPassHashes;
            internal CaptureQualification(string shader, string capture, IReadOnlyList<string> ordinaryPassHashes)
            { Shader = shader; Capture = capture; OrdinaryPassHashes = ordinaryPassHashes; }
        }

        internal static OriginalSelectedPrefabPreviewPlan CreateMaterialClosure(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> reports,
            IReadOnlyList<OriginalContentAssetCatalog.Entry> entries, OriginalContentPlanLimits limits,
            System.Threading.CancellationToken cancellation)
        {
            OriginalContentArchive.Require(source.PrefabPathId == 0 && entries.Count != 0
                && entries.All(entry => entry.Kind == OriginalContentAssetKind.Material
                    && entry.Status == OriginalContentAssetStatus.Resolved),
                "A Material closure admits only verified Material roots.");
            return CreateCore(source, graph, reports, null, limits, null, cancellation: cancellation,
                assetEntries: entries, materialOnly: true);
        }

        internal static void RequireExactSource(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalSubshaderIdentityPreviewPlan identity = null)
        {
            var data = identity?.Data ?? source.Data;
            OriginalContentArchive.Require(source.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes)
                && (identity == null || identity.IsTagOnly && ReferenceEquals(identity.SourceData, source.Data))
                && data.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(data.ConsumerBytes)
                && data.SharedSha256 == PreviewCameraCaptureArtifact.Hash(data.SharedBytes),
                "Selected ContentFile projection differs from its exact source or tag-only predecessor.");
        }

        private static OriginalSelectedPrefabPreviewPlan CreateCore(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            OriginalSubshaderIdentityPreviewPlan identity, OriginalContentPlanLimits limits,
            IReadOnlyDictionary<(string member, long id), CaptureQualification> qualifiedCaptures, string cameraAddress = null,
            byte[] vertexCarrier = null, int carrierPass = 0, System.Threading.CancellationToken cancellation = default,
            IReadOnlyList<OriginalContentAssetCatalog.Entry> assetEntries = null, PreviewOriginalCaptureScope captureScope = null,
            bool materialOnly = false, CaptureRendererIsolation isolation = null)
        {
            if (source == null || graph == null || selectedReports == null) throw new ArgumentNullException();
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            var data = identity?.Data ?? source.Data;
            RequireExactSource(source, graph, identity);
            var byId = data.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var selected = data.Files.ToDictionary(member => member.Id, member => new HashSet<long>(), StringComparer.Ordinal);
            var retainedEdges = isolation == null || isolation.Empty ? graph.Pointers : graph.Pointers.Where(p => !isolation.Omitted(p));
            var outgoing = retainedEdges.GroupBy(pointer => (pointer.SourceMemberId, pointer.OwnerPathId))
                .ToDictionary(group => group.Key, group => group.ToArray());
            var queue = new Queue<(string member, long id)>();
            void Retain(string member, long id)
            {
                OriginalContentLoadPlan.Member target = null;
                OriginalContentArchive.Require(id != 0 && byId.TryGetValue(member, out target) && target.Serialized
                    && target.Objects.ContainsKey(id), "Selected ContentFile closure reaches an absent object.");
                if (target.Objects[id] == 142) throw new NotSupportedException("A selected ContentFile object requires an AssetBundle container/preload owner.");
                if (selected[member].Add(id)) queue.Enqueue((member, id));
            }
            void Drain(List<OriginalGraphPointerOccurrence> cameraTargets = null)
            {
                while (queue.Count != 0)
                {
                    var owner = queue.Dequeue();
                    if (outgoing.TryGetValue(owner, out var pointers))
                        foreach (var pointer in pointers)
                        {
                            Retain(pointer.TargetMemberId, pointer.PathId);
                            if (cameraTargets != null && IsPrefabCameraTarget(pointer)) cameraTargets.Add(pointer);
                        }
                }
            }
            var primaryCameraTargets = new List<OriginalGraphPointerOccurrence>();
            if (!materialOnly)
            {
                Retain(data.ConsumerMemberId, data.PrefabPathId);
                Drain(primaryCameraTargets);
            }
            var primaryObjects = cameraAddress == null && vertexCarrier == null ? null : new HashSet<long>(selected[data.ConsumerMemberId]);
            if (assetEntries != null)
            {
                foreach (var entry in assetEntries)
                    if (entry.Status == OriginalContentAssetStatus.Resolved) Retain(entry.MemberId, entry.PathId);
                Drain();
            }
            var reports = selectedReports.Distinct().ToArray();
            foreach (var pointer in graph.Pointers.Where(pointer => pointer.OwnerClassId == 21
                && pointer.Field.TrimStart('/') == "m_Shader" && pointer.LiteralTargetType == "Shader"
                && selected[pointer.SourceMemberId].Contains(pointer.OwnerPathId)))
            {
                var shader = graph.Shaders.SingleOrDefault(record => record.MemberId == pointer.TargetMemberId && record.PathId == pointer.PathId);
                OriginalContentArchive.Require(shader?.Report != null && reports.Any(report => ReferenceEquals(report, shader.Report)),
                    "Selected ContentFile Material owner has no exact selected Shader report.");
            }
            if (qualifiedCaptures == null && reports.Any(PreviewCameraCaptureArtifact.DeclaresCapture))
                throw new NotSupportedException("Selected ContentFile capture inputs require their original capture qualification; projection cannot supply that service.");
            foreach (var report in reports)
            {
                var record = graph.Shaders.SingleOrDefault(shader => ReferenceEquals(shader.Report, report));
                OriginalContentArchive.Require(record != null && selected[record.MemberId].Contains(record.PathId)
                    && record.PathId == report.ShaderPathId && record.MemberName == report.SerializedFile,
                    "Selected ContentFile Shader report has no exact reachable prefab owner.");
                // Native owner contracts may retain non-renderer Material owners of the same Shader.
                if (assetEntries == null)
                    foreach (var pointer in graph.Pointers.Where(pointer => pointer.OwnerClassId == 21
                        && pointer.Field.TrimStart('/') == "m_Shader" && pointer.LiteralTargetType == "Shader"
                        && pointer.TargetMemberId == record.MemberId && pointer.PathId == record.PathId))
                        Retain(pointer.SourceMemberId, pointer.OwnerPathId);
            }
            Drain();
            var consumer = OriginalContentArchive.Read(data.ConsumerBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            long? cameraRoot = null, cameraTarget = null;
            OriginalGraphPointerOccurrence companionCameraTarget = null;
            if (cameraAddress != null)
            {
                var member = byId[data.ConsumerMemberId];
                var raw = consumer.Single(item => item.Name == member.Name);
                cameraRoot = OriginalContentLoadPlan.SelectContainer(raw.Bytes, cameraAddress, member.Objects);
                companionCameraTarget = QualifyCameraCompanion(member, cameraRoot.Value, primaryObjects, outgoing);
                cameraTarget = companionCameraTarget.PathId;
                Retain(member.Id, cameraRoot.Value);
                Drain();
            }
            PreparedVertexOffscreenPreview vertexOffscreen = null;
            string vertexOffscreenHold = null;
            if (vertexCarrier != null)
            {
                try
                {
                    var member = byId[data.ConsumerMemberId];
                    var raw = consumer.Single(item => item.Name == member.Name);
                    int available = checked(budgets.MaximumExpandedBytes - consumer.Sum(item => item.Bytes.Length));
                    OriginalContentArchive.Require(available > 0 && (long)data.ConsumerBytes.Length + vertexCarrier.Length <= budgets.MaximumArchiveBytes,
                        "The VertexLit carrier exceeds the remaining preparation budget.");
                    vertexOffscreen = PreparedVertexOffscreenPreview.Prepare(member, raw.Bytes, data.PrefabPathId, primaryObjects,
                        outgoing, cameraTarget, vertexCarrier, carrierPass, budgets, available, cancellation);
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException)
                { vertexOffscreenHold = error.Message; }
                if (vertexOffscreen != null)
                {
                    foreach (var draw in vertexOffscreen.Draws)
                    {
                        Retain(draw.Material.Member, draw.Material.Id);
                        Retain(draw.Mesh.Member, draw.Mesh.Id);
                    }
                    Drain();
                }
            }
            var members = data.Members.Select(member => new OriginalContentLoadPlan.Member {
                Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized, Bytes = member.Bytes,
                Objects = member.Serialized ? member.Objects.Where(pair => selected[member.Id].Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value) : null,
                Dependencies = (string[])member.Dependencies.Clone()
            }).ToArray();
            var projectedById = members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var shared = OriginalContentArchive.Read(data.SharedBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers, true);
            var dependencySources = qualifiedCaptures == null ? null : ReadReferencedShaderSources(graph, data.Files.Select(member =>
                (member.Id, (member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(raw => raw.Name == member.Name).Bytes,
                    selected[member.Id], member.Objects)));
            var receipts = new List<OriginalSelectedContentMemberProjection>();
            var seenStreams = new HashSet<OriginalStreamBindingRecord>();
            // These nonserialized payloads are private archive-read results and stay
            // unchanged throughout this projection. Each range retains its own check.
            var resourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            string ResourceHash(string memberId, byte[] payload)
            {
                if (resourceHashes.TryGetValue(memberId, out var known)) return known;
                string hash;
                using (ConversionMeasurements.BeginSpan("preparation.selected-resource-member-hash"))
                    hash = OriginalContentLoadPlan.Hash(payload);
                ConversionMeasurements.Add("preparation.selected-resource-hash.unique-members");
                ConversionMeasurements.Add("preparation.selected-resource-hash.member-bytes", payload.Length);
                resourceHashes.Add(memberId, hash); return hash;
            }
            foreach (var member in data.Files)
            {
                var raw = (member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(item => item.Name == member.Name);
                string before = OriginalContentLoadPlan.Hash(raw.Bytes);
                ValidateRetainedShaderServices(raw.Bytes, selected[member.Id], member.Objects, member.Id, qualifiedCaptures, dependencySources);
                var pointers = retainedEdges.Where(pointer => pointer.SourceMemberId == member.Id
                    && selected[member.Id].Contains(pointer.OwnerPathId)).ToArray();
                Dictionary<long, CaptureRendererEdit> edits = null;
                var replacements = isolation?.Project(member.Id, raw.Bytes, pointers, out edits);
                raw.Bytes = OriginalSharedSerializedProjection.CreateClosedContent(raw.Bytes, selected[member.Id], pointers,
                    projectedById, budgets, (owner, field, path, offset, size) => {
                        var matches = graph.Streams.Where(stream => stream.SourceMemberId == member.Id && stream.ObjectPathId == owner).ToArray();
                        OriginalContentArchive.Require(matches.Length == 1 && matches[0].Field == field && matches[0].AfterPath == path
                            && matches[0].Offset == offset && matches[0].Size == size && seenStreams.Add(matches[0]),
                            "Selected ContentFile stream differs from its exact original owner/range receipt.");
                        var target = byId[matches[0].TargetMemberId];
                        var payload = (target.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(item => item.Name == target.Name).Bytes;
                        OriginalContentArchive.Require(!target.Serialized && ResourceHash(target.Id, payload) == matches[0].TargetSha256
                            && offset <= (ulong)payload.Length && size <= (ulong)payload.Length - offset
                            && OriginalContentLoadPlan.Hash(payload, checked((int)offset), checked((int)size)) == matches[0].RangeSha256,
                            "Selected ContentFile stream payload or range changed.");
                    }, out var objects, replacements, selectedMember: projectedById[member.Id]);
                projectedById[member.Id].Bytes = (ulong)raw.Bytes.Length;
                receipts.Add(new OriginalSelectedContentMemberProjection(member, before, OriginalContentLoadPlan.Hash(raw.Bytes), member.Objects.Count, objects, edits));
            }
            OriginalContentArchive.Require(seenStreams.SetEquals(graph.Streams.Where(stream => selected[stream.SourceMemberId].Contains(stream.ObjectPathId))),
                "Selected ContentFile stream receipt coverage is incomplete.");
            byte[] consumerBytes = OriginalPreviewArchiveWriter.Write(data.ConsumerBytes, consumer, budgets.MaximumArchiveBytes,
                budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            byte[] sharedBytes = shared.Count == 0 ? (byte[])data.SharedBytes.Clone() : OriginalPreviewArchiveWriter.Write(data.SharedBytes, shared,
                checked(budgets.MaximumArchiveBytes - consumerBytes.Length),
                checked(budgets.MaximumExpandedBytes - consumer.Sum(item => item.Bytes.Length)), budgets.MaximumMembers);
            OriginalContentArchive.Require((long)consumerBytes.Length + sharedBytes.Length <= budgets.MaximumArchiveBytes,
                "Selected ContentFile pair exceeds its archive budget.");
            var streamReads = seenStreams.GroupBy(stream => (stream.SourceMemberId, stream.AfterPath))
                .Select(group => new OriginalContentPlanData.StreamRead(group.Key.SourceMemberId, group.Key.AfterPath)).ToArray();
            var prefabCameraTargets = new Dictionary<(string, long), OriginalGraphPointerOccurrence[]>();
            if (assetEntries != null)
                foreach (var entry in assetEntries)
                    if (entry.CameraTargets != null) prefabCameraTargets[(entry.MemberId, entry.PathId)] = entry.CameraTargets;
            if (primaryCameraTargets.Count != 0)
                prefabCameraTargets[(data.ConsumerMemberId, data.PrefabPathId)] = primaryCameraTargets.ToArray();
            if (companionCameraTarget != null)
                prefabCameraTargets[(data.ConsumerMemberId, cameraRoot.Value)] = new[] { companionCameraTarget };
            var projected = new OriginalContentPlanData(consumerBytes, sharedBytes, members,
                OriginalContentLoadPlan.Hash(consumerBytes), OriginalContentLoadPlan.Hash(sharedBytes), data.SharedPrefix, data.ConsumerPrefix,
                data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, streamReads, assetEntries,
                prefabCameraTargets.Count == 0 ? null : prefabCameraTargets);
            return new OriginalSelectedPrefabPreviewPlan(projected, data.ConsumerSha256, data.SharedSha256, receipts.ToArray(),
                qualifiedCaptures?.Count ?? 0, dependencySources?.Count(entry => entry.Value.fallback) ?? 0, cameraRoot, cameraTarget,
                vertexOffscreen, vertexOffscreenHold, captureScope);
        }

        private static bool IsPrefabCameraTarget(OriginalGraphPointerOccurrence edge)
            => edge.OwnerClassId == (int)AssetClassID.Camera && edge.Field == "/m_TargetTexture"
                && (edge.TargetClassId == (int)AssetClassID.RenderTexture || edge.TargetClassId == (int)AssetClassID.CustomRenderTexture);

        private static OriginalGraphPointerOccurrence QualifyCameraCompanion(OriginalContentLoadPlan.Member member, long root, HashSet<long> consumer,
            Dictionary<(string member, long id), OriginalGraphPointerOccurrence[]> outgoing)
        {
            const int gameObject = 1, transform = 4, camera = 20, material = 21, renderTexture = 84;
            var pending = new Queue<long>();
            var visited = new HashSet<long>();
            OriginalGraphPointerOccurrence target = null;
            int cameraCount = 0;
            pending.Enqueue(root);
            while (pending.Count != 0)
            {
                long id = pending.Dequeue();
                if (!visited.Add(id)) continue;
                int type = member.Objects[id];
                OriginalContentArchive.Require(!consumer.Contains(id) && (type == gameObject || type == transform || type == camera),
                    "The camera companion must be a separate camera-only hierarchy.");
                if (type == camera) cameraCount++;
                if (!outgoing.TryGetValue((member.Id, id), out var pointers)) continue;
                foreach (var pointer in pointers)
                {
                    OriginalContentArchive.Require(pointer.FileId == 0 && pointer.TargetMemberId == member.Id,
                        "The camera companion requires a foreign native object.");
                    if (type == camera && pointer.Field == "/m_TargetTexture" && pointer.TargetClassId == renderTexture)
                    {
                        OriginalContentArchive.Require(target == null && consumer.Contains(pointer.PathId),
                            "The camera companion must target exactly one original texture retained by the primary prefab.");
                        target = pointer;
                    }
                    else pending.Enqueue(pointer.PathId);
                }
            }
            OriginalContentArchive.Require(cameraCount == 1 && target != null && consumer.Any(owner =>
                    member.Objects[owner] == material && outgoing.TryGetValue((member.Id, owner), out var inputs)
                    && inputs.Any(pointer => pointer.TargetMemberId == member.Id && pointer.PathId == target.PathId
                        && pointer.Field.StartsWith("/m_SavedProperties/m_TexEnvs/", StringComparison.Ordinal))),
                "The camera companion must write the original RenderTexture referenced by a selected Material.");
            return target;
        }

        // Pointer receipts cannot authenticate native Shader.Find, named fallback or UsePass lookup.
        internal static void ValidateRetainedShaderServices(byte[] bytes, HashSet<long> selected, Dictionary<long, int> objects)
            => ValidateRetainedShaderServices(bytes, selected, objects, null, null, null);

        private static void ValidateRetainedShaderServices(byte[] bytes, HashSet<long> selected, Dictionary<long, int> objects,
            string memberId, IReadOnlyDictionary<(string member, long id), CaptureQualification> qualifiedCaptures,
            IReadOnlyDictionary<(string member, long id), (string hash, bool fallback)> dependencySources)
        {
            if (!selected.Any(id => objects[id] == 48)) return;
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(bytes, false));
                foreach (var info in file.AssetInfos.Where(info => selected.Contains(info.PathId) && objects[info.PathId] == 48))
                {
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    var tree = template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
                    OriginalContentArchive.Require(ShaderSerializationSchema.TryRead(tree, out _), "Selected ContentFile Shader schema is unknown.");
                    var parsed = PreviewMonoShaderContract.Get(tree, "m_ParsedForm");
                    var passes = PreviewMonoShaderContract.Items(parsed, "m_SubShaders")
                        .SelectMany(sub => PreviewMonoShaderContract.Items(sub, "m_Passes")).ToArray();
                    bool qualified = false;
                    if (qualifiedCaptures != null && qualifiedCaptures.TryGetValue((memberId, info.PathId), out var capture))
                    {
                        OriginalContentArchive.Require(OriginalContentLoadPlan.Hash(tree.WriteToByteArray(file.Header.Endianness)) == capture.Shader
                            && PreviewMonoShaderContract.Items(parsed, "m_SubShaders").Count == 1
                            && passes.Length == capture.OrdinaryPassHashes.Count + 1
                            && PreviewMonoShaderContract.Number(passes[0], "m_Type") == 2
                            && OriginalContentLoadPlan.Hash(passes[0].WriteToByteArray(file.Header.Endianness)) == capture.Capture,
                            "Selected capture source no longer matches its exact original pass lineage.");
                        for (int i = 0; i < capture.OrdinaryPassHashes.Count; i++)
                            OriginalContentArchive.Require(PreviewMonoShaderContract.Number(passes[i + 1], "m_Type") == 0
                                && OriginalContentLoadPlan.Hash(passes[i + 1].WriteToByteArray(file.Header.Endianness)) == capture.OrdinaryPassHashes[i],
                                "Selected capture source no longer matches the ordered ordinary passes.");
                        qualified = true;
                    }
                    string fallback = PreviewMonoShaderContract.Get(parsed, "m_FallbackName").AsString;
                    bool retainedSource = dependencySources != null && dependencySources.TryGetValue((memberId, info.PathId), out var source)
                        && source.hash == OriginalContentLoadPlan.Hash(tree.WriteToByteArray(file.Header.Endianness));
                    int dependencies = PreviewMonoShaderContract.Items(parsed, "m_Dependencies").Count;
                    var nonordinary = passes.Select((pass, index) => new { index, type = PreviewMonoShaderContract.Number(pass, "m_Type"), pass })
                        .Where(value => (!qualified || value.index != 0) && value.type != 0
                            && !(retainedSource && IsProgramlessUsePass(value.pass))).ToArray();
                    if (!string.IsNullOrEmpty(fallback) && !retainedSource || dependencies != 0 || nonordinary.Length != 0)
                        throw new NotSupportedException("Selected ContentFile projection does not supply named Shader dependencies, fallbacks or nonordinary pass services: "
                            + PreviewMonoShaderContract.Get(parsed, "m_Name").AsString + " [" + info.PathId + "]; fallback='" + fallback
                            + "', dependencies=" + dependencies + ", roots=[" + string.Join(",", PreviewMonoShaderContract.Items(tree, "m_Dependencies")
                                .Select(root => PreviewMonoShaderContract.Number(root, "m_FileID") + ":" + PreviewMonoShaderContract.Get(root, "m_PathID").AsLong))
                            + "], nonordinary=" + string.Join(",", nonordinary.Select(pass => pass.index + ":" + pass.type)) + ".");
                }
            }
            finally { file.Reader?.Dispose(); }
        }

        private static bool IsProgramlessUsePass(AssetTypeValueField pass)
            => PreviewMonoShaderContract.Number(pass, "m_Type") == 1 && PreviewMonoShaderContract.Number(pass, "m_ProgramMask") == 0
                && PreviewMonoShaderContract.Get(pass, "m_UseName").AsString.Length != 0
                && PreviewMonoShaderContract.Get(pass, "m_TextureName").AsString.Length == 0
                && pass.Children.Where(stage => stage.TemplateField.Name.StartsWith("prog", StringComparison.Ordinal))
                    .All(stage => PreviewMonoShaderContract.Items(stage, "m_SubPrograms").Count == 0);
    }
}
