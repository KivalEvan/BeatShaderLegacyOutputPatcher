using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Roles used to prepare private Shader projections for an original dependency graph.</summary>
    public enum OriginalPreparedGraphShaderRole
    {
        /// <summary>Native camera rendering from the prepared source programs.</summary>
        NativeCamera,
        /// <summary>Single-view camera rendering through a prepared MONO artifact.</summary>
        MonoCamera,
        /// <summary>Current URP forward lighting through a private camera Shader.</summary>
        CurrentUrpForward,
        /// <summary>Camera rendering with the source's retained native inputs.</summary>
        RetainedCamera,
        /// <summary>Rendering continuations that sample a named camera capture.</summary>
        NamedCapture
    }

    /// <summary>Exact typed lineage for one appended Shader in a successfully published prepared graph.</summary>
    public sealed class OriginalPreparedGraphShaderProjection
    {
        private readonly AssetTypeValueField tree;
        internal readonly object Artifact;
        internal OriginalPreparedGraphShaderProjection(PreparedBundleSource source, ShaderConversionReport report,
            object artifact, OriginalPreparedGraphShaderRole role, long privateId, string sourceHash, string privateHash,
            AssetTypeValueField tree)
        {
            Source = source; Report = report; Artifact = artifact; Role = role; Identity = source.Shader(report);
            DerivedShaderPathId = privateId; SourceShaderSha256 = sourceHash; DerivedShaderSha256 = privateHash; this.tree = tree.Clone();
        }
        internal PreparedBundleSource Source { get; }
        internal PreparedSourceObjectIdentity Identity { get; }
        internal byte[] CopyPayload(bool bigEndian) => tree.WriteToByteArray(bigEndian);
        internal bool TryObserveCaptureNames(HashSet<string> targets, HashSet<string> observed)
            => PreviewOriginalCaptureScope.TryObserveNames(tree, targets, observed);
        /// <summary>Conversion report for the exact source Shader that was projected.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Intended runtime role of this projection.</summary>
        public OriginalPreparedGraphShaderRole Role { get; }
        /// <summary>Consumer or shared archive containing the source Shader.</summary>
        public OriginalArchiveRole Archive => Identity.Archive == PreparedBundleArchiveKind.Consumer
            ? OriginalArchiveRole.Consumer : OriginalArchiveRole.SharedOriginal;
        /// <summary>Graph member identifier of the serialized Shader owner.</summary>
        public string MemberId => Identity.MemberId;
        /// <summary>Name of the serialized file containing the source Shader.</summary>
        public string SerializedFile => Identity.MemberName;
        /// <summary>Original Shader PathID in the serialized file.</summary>
        public long SourceShaderPathId => Identity.PathId;
        /// <summary>PathID assigned to the appended private Shader.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>SHA-256 of the original Shader payload.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the appended Shader payload.</summary>
        public string DerivedShaderSha256 { get; }
    }

    /// <summary>ContentFile publication of separately proved prepared camera roles.</summary>
    /// <remarks>The source graph remains intact. The native copy can store oversized legacy texture-array images
    /// in owned resource streams while retaining their objects and image bytes. These streamed textures support
    /// shader sampling only. This receipt changes no original Shader requirement and grants no renderer, camera,
    /// input-service or production admission.</remarks>
    public sealed class OriginalPreparedGraphContentPlan
    {
        internal readonly OriginalContentPlanData Data;
        internal readonly PreparedBundleSource Source;
        private OriginalPreparedGraphContentPlan(PreparedBundleSource source, OriginalContentPlanData data,
            OriginalPreparedGraphShaderProjection[] projections, PreparedReadablePartitionMesh[] meshes)
        { Source = source; Data = data; Projections = Array.AsReadOnly(projections); PartitionMeshes = Array.AsReadOnly(meshes); }
        /// <summary>SHA-256 of the prepared consumer archive.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the shared archive paired with the prepared consumer.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Exact container address of the selected consumer prefab.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Object PathID of the selected prefab within its serialized member.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Always false. A prepared archive still requires runtime qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Complete unchanged original report inventory, including reports outside a selected native projection.</summary>
        public IReadOnlyList<ShaderConversionReport> OriginalReports => Source.Reports;
        /// <summary>Exact original reports whose Shader objects are retained by this native graph; private roles have no replacement reports.</summary>
        public IReadOnlyList<ShaderConversionReport> NativeOriginalReports => Source.NativeReports;
        /// <summary>Private Shader projections with their exact source owners and role identities.</summary>
        public IReadOnlyList<OriginalPreparedGraphShaderProjection> Projections { get; }
        /// <summary>Prepared readable meshes required by the requested renderer partitions.</summary>
        public IReadOnlyList<PreparedReadablePartitionMesh> PartitionMeshes { get; }
        /// <summary>Returns a copy of the prepared consumer archive bytes.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Returns a copy of the paired shared archive bytes.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        // Inspect the actual preparation outputs. Never reconstruct a successful substitute after rejecting these bytes.
        internal static OriginalPreparedGraphContentPlan Create(PreparedBundleSource source,
            IReadOnlyDictionary<PreparedBundleArchiveKind, byte[]> finalArchives,
            IEnumerable<NativeCameraArtifact> nativeCameraArtifacts = null,
            IEnumerable<PreparedMonoCameraArtifact> monoCameraArtifacts = null,
            IEnumerable<PreviewCurrentUrpForwardArtifact> currentForwardArtifacts = null,
            IEnumerable<RetainedCameraArtifact> retainedCameraArtifacts = null,
            IEnumerable<PreparedNamedCaptureShader> namedCaptureArtifacts = null,
            IEnumerable<PreparedReadablePartitionMesh> partitionMeshes = null,
            OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
        {
            if (source == null || finalArchives == null) throw new ArgumentNullException();
            if (source.Graph == null || source.ContentPlan == null)
                throw new ArgumentException("Prepared ContentFile publication requires a genuine graph source and verified content plan.", nameof(source));
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            cancellationToken.ThrowIfCancellationRequested();
            if (finalArchives.Count != 2 || !finalArchives.TryGetValue(PreparedBundleArchiveKind.Consumer, out var consumerInput)
                || !finalArchives.TryGetValue(PreparedBundleArchiveKind.SharedOriginal, out var sharedInput)
                || consumerInput == null || sharedInput == null)
                throw new ArgumentException("Supply exactly the actual final consumer and shared graph archives.", nameof(finalArchives));
            Require((long)consumerInput.Length + sharedInput.Length <= budgets.MaximumArchiveBytes,
                "Prepared graph publication exceeds the archive-pair byte budget.");
            var final = new Dictionary<PreparedBundleArchiveKind, byte[]> {
                [PreparedBundleArchiveKind.Consumer] = (byte[])consumerInput.Clone(),
                [PreparedBundleArchiveKind.SharedOriginal] = (byte[])sharedInput.Clone()
            };
            var graphShaders = source.Graph.Shaders.Where(shader => shader.Report != null).ToDictionary(shader => shader.Report);
            var shaderEdges = source.Graph.Pointers.Where(pointer => pointer.OwnerClassId == (int)AssetClassID.Shader)
                .GroupBy(pointer => (pointer.SourceMemberId, pointer.OwnerPathId)).ToDictionary(group => group.Key, group => group.ToArray());
            var projections = new List<OriginalPreparedGraphShaderProjection>();
            foreach (var artifact in nativeCameraArtifacts?.Distinct() ?? Enumerable.Empty<NativeCameraArtifact>())
            {
                if (artifact == null) throw new ArgumentException("A declared native camera artifact is null.", nameof(nativeCameraArtifacts));
                Add(artifact.Report, artifact, OriginalPreparedGraphShaderRole.NativeCamera, artifact.PrivateShaderPathId,
                    artifact.SourceShaderSha256, artifact.PrivateShaderSha256, artifact.CopyPrivateTree());
            }
            foreach (var artifact in currentForwardArtifacts?.Distinct() ?? Enumerable.Empty<PreviewCurrentUrpForwardArtifact>())
            {
                if (artifact == null) throw new ArgumentException("A declared current-forward artifact is null.", nameof(currentForwardArtifacts));
                Add(artifact.Report, artifact, OriginalPreparedGraphShaderRole.CurrentUrpForward, artifact.PrivateShaderPathId,
                    artifact.Proof.SourceShaderSha256, artifact.PrivateShaderSha256, artifact.PrivateTree);
            }
            foreach (var artifact in retainedCameraArtifacts?.Distinct() ?? Enumerable.Empty<RetainedCameraArtifact>())
            {
                if (artifact == null) throw new ArgumentException("A declared retained camera artifact is null.", nameof(retainedCameraArtifacts));
                Add(artifact.Proof.Report, artifact, OriginalPreparedGraphShaderRole.RetainedCamera, artifact.PrivateShaderPathId,
                    artifact.Proof.SourceShaderSha256, artifact.PrivateShaderSha256, artifact.Proof.CopyPrivateTree());
            }
            foreach (var artifact in namedCaptureArtifacts?.Distinct() ?? Enumerable.Empty<PreparedNamedCaptureShader>())
            {
                if (artifact == null) throw new ArgumentException("A declared named-capture artifact is null.", nameof(namedCaptureArtifacts));
                Add(artifact.Report, artifact, OriginalPreparedGraphShaderRole.NamedCapture, artifact.PrivateShaderPathId,
                    artifact.SourceShaderSha256, artifact.PrivateShaderSha256, artifact.CopyPrivateTree());
            }
            foreach (var artifact in monoCameraArtifacts?.Distinct() ?? Enumerable.Empty<PreparedMonoCameraArtifact>())
            {
                if (artifact == null) throw new ArgumentException("A declared mono companion artifact is null.", nameof(monoCameraArtifacts));
                var head = projections.SingleOrDefault(projection => ReferenceEquals(projection.Artifact, artifact.SourceRole));
                Require(head != null && ReferenceEquals(head.Report, artifact.Report)
                    && head.DerivedShaderPathId == artifact.SourceExecutionShaderPathId
                    && head.DerivedShaderSha256 == artifact.Proof.ExecutionShaderSha256,
                    "A mono companion must retain its exact declared prepared source-role artifact and execution identity.");
                Add(artifact.Report, artifact, OriginalPreparedGraphShaderRole.MonoCamera, artifact.MonoShaderPathId,
                    artifact.Proof.OriginalShaderSha256, artifact.Proof.MonoShaderSha256, artifact.Proof.CopyPrivateTree());
            }
            var addedObjects = new HashSet<(string member, long id)>();
            var meshes = partitionMeshes?.ToArray() ?? Array.Empty<PreparedReadablePartitionMesh>();
            foreach (var projection in projections)
                Require(projection.DerivedShaderPathId != 0 && addedObjects.Add((projection.MemberId, projection.DerivedShaderPathId)),
                    "Prepared graph Shader additions need unique nonzero qualified identities.");
            foreach (var mesh in meshes)
                Require(mesh != null && ReferenceEquals(mesh.Source, source) && mesh.PrivateMeshPathId != 0
                    && mesh.Users.Count != 0 && addedObjects.Add((mesh.MemberId, mesh.PrivateMeshPathId)),
                    "Prepared readable Mesh additions need exact source/user authority and unique private identities.");
            var data = source.ContentPlan;
            Require(data.Members.Length <= budgets.MaximumMembers, "Prepared graph publication exceeds the aggregate member budget.");
            var members = data.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var finalMembers = new Dictionary<string, OriginalContentLoadPlan.Member>(StringComparer.Ordinal);
            var nativeMembers = new List<OriginalContentLoadPlan.Member>(data.Members.Length);
            var streamReads = new List<OriginalContentPlanData.StreamRead>(data.StreamReads);
            long expanded = 0, originalExpanded = 0;
            var originalArchives = new Dictionary<PreparedBundleArchiveKind, List<OriginalContentArchive.Member>>();
            List<OriginalContentArchive.Member> OriginalMembers(PreparedBundleArchiveKind kind)
            {
                if (originalArchives.TryGetValue(kind, out var found)) return found;
                cancellationToken.ThrowIfCancellationRequested();
                var input = source.Archives.Single(value => value.Kind == kind);
                found = OriginalContentArchive.Read(input.NativeInput.Snapshot, checked(budgets.MaximumExpandedBytes - (int)originalExpanded),
                    budgets.MaximumMembers, kind == PreparedBundleArchiveKind.SharedOriginal);
                originalExpanded = checked(originalExpanded + found.Sum(value => value.Bytes.LongLength));
                originalArchives.Add(kind, found);
                return found;
            }
            byte[] OriginalResource(string memberId)
            {
                var member = source.ContentPlan.Members.Single(value => value.Id == memberId);
                return OriginalMembers(PreparedBundleSource.ArchiveKind(member.Role)).Single(value => value.Name == member.Name).Bytes;
            }
            foreach (var archive in source.Archives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var originalArchive = archive.NativeInput.CopyBytes(); var candidate = final[archive.Kind];
                RequireHeaderIdentity(originalArchive, candidate);
                int remainingExpanded = checked(budgets.MaximumExpandedBytes - (int)expanded);
                var before = OriginalMembers(archive.Kind);
                Require(before.Sum(value => value.Bytes.LongLength) <= remainingExpanded,
                    "Prepared graph source exceeds the remaining expanded-byte budget.");
                var expectedMembers = data.Members.Where(member => PreparedBundleSource.ArchiveKind(member.Role) == archive.Kind).ToArray();
                Require(before.Count == expectedMembers.Length, "Prepared graph source member membership changed.");
                var publishedMembers = new List<OriginalContentLoadPlan.Member>(expectedMembers.Length);
                for (int index = 0; index < before.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var original = before[index]; var member = expectedMembers[index];
                    Require(original.Name == member.Name, "Prepared graph source changed a member path or order: " + member.Id);
                    var additions = projections.Where(projection => projection.MemberId == member.Id).ToArray();
                    var meshAdditions = meshes.Where(mesh => mesh.MemberId == member.Id).ToArray();
                    byte[] expected = original.Bytes;
                    if (additions.Length != 0)
                    {
                        Require(member.Serialized, "A typed prepared Shader cannot be appended to an opaque resource member.");
                        var file = new AssetsFile();
                        try
                        {
                            file.Read(new MemoryStream(original.Bytes, false));
                            var appends = new List<OriginalSharedSerializedProjection.NativeObjectAddition>();
                            foreach (var projection in additions)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                var info = file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == projection.SourceShaderPathId);
                                Require(Hash(PreviewNativeSchedulingArtifact.ReadObject(file, info)) == projection.SourceShaderSha256,
                                    "A prepared role source differs from its exact retained original Shader: " + member.Id);
                                var payload = projection.CopyPayload(file.Header.Endianness);
                                Require(Hash(payload) == projection.DerivedShaderSha256,
                                    "A prepared role payload differs from its exact typed artifact: " + member.Id);
                                ValidateAddedPointers(shaderEdges, member, members, file, info, projection, payload, budgets);
                                appends.Add(new OriginalSharedSerializedProjection.NativeObjectAddition {
                                    SourceId = projection.SourceShaderPathId, AddedId = projection.DerivedShaderPathId, Payload = payload });
                            }
                            expected = OriginalSharedSerializedProjection.AppendVerifiedShaders(original.Bytes, appends, budgets);
                        }
                        finally { file.Reader?.Dispose(); }
                    }
                    if (meshAdditions.Length != 0)
                    {
                        Require(member.Serialized, "A typed readable Mesh cannot be appended to an opaque resource member.");
                        var file = new AssetsFile();
                        try
                        {
                            file.Read(new MemoryStream(original.Bytes, false));
                            foreach (var mesh in meshAdditions)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                Require(mesh.SerializedFile == member.Name && mesh.ArchiveKind == archive.Kind,
                                    "A readable Mesh addition changed its original member/archive identity.");
                                var info = file.GetAssetsOfType(AssetClassID.Mesh).Single(value => value.PathId == mesh.OriginalMeshPathId);
                                var payload = mesh.CopyPayload();
                                Require(Hash(payload) == mesh.PrivatePayloadSha256,
                                    "A readable Mesh payload changed after typed preparation.");
                                ValidateAddedMeshReferences(source, member, members, file, info, mesh, payload, budgets);
                            }
                            expected = OriginalSharedSerializedProjection.AppendVerifiedReadableMeshes(expected, source, member.Id,
                                meshAdditions, budgets, cancellationToken, OriginalResource);
                        }
                        finally { file.Reader?.Dispose(); }
                    }
                    original.Bytes = expected;
                    expanded = checked(expanded + expected.LongLength);
                    Require(expanded <= budgets.MaximumExpandedBytes, "Prepared graph publication exceeds the expanded pair byte budget.");
                    var published = new OriginalContentLoadPlan.Member {
                        Id = member.Id, Name = member.Name, Role = member.Role, Serialized = member.Serialized, Bytes = (ulong)expected.LongLength,
                        ActivationBindings = member.ActivationBindings,
                        Objects = member.Objects == null ? null : member.Objects.Concat(additions.Select(projection =>
                            new KeyValuePair<long, int>(projection.DerivedShaderPathId, (int)AssetClassID.Shader)))
                            .Concat(meshAdditions.Select(mesh => new KeyValuePair<long, int>(mesh.PrivateMeshPathId, (int)AssetClassID.Mesh)))
                            .ToDictionary(pair => pair.Key, pair => pair.Value),
                        Dependencies = (string[])member.Dependencies.Clone()
                    };
                    publishedMembers.Add(published);
                    finalMembers.Add(member.Id, published);
                }
                // Compare actual output with one bounded block instead of allocating a second expanded archive.
                if (before.Count == 0)
                    Require(candidate.SequenceEqual(originalArchive), "An empty prepared shared archive changed without a declared member.");
                else OriginalContentArchive.VerifyMembers(candidate, remainingExpanded, budgets.MaximumMembers, before);
                if (archive.Kind == PreparedBundleArchiveKind.Consumer)
                {
                    long previousExpanded = before.Sum(value => value.Bytes.LongLength);
                    OriginalLargeTextureArrayStorage.Externalize(before, publishedMembers, streamReads, budgets, cancellationToken);
                    if (publishedMembers.Count != expectedMembers.Length)
                    {
                        expanded = checked(expanded - previousExpanded + before.Sum(value => value.Bytes.LongLength));
                        Require(expanded <= budgets.MaximumExpandedBytes && publishedMembers.Count + data.Members.Length - expectedMembers.Length <= budgets.MaximumMembers,
                            "Texture array storage exceeds the prepared graph byte or member budget.");
                        int remainingArchive = checked(budgets.MaximumArchiveBytes - final[PreparedBundleArchiveKind.SharedOriginal].Length);
                        final[archive.Kind] = OriginalPreviewArchiveWriter.Write(candidate, before, remainingArchive, remainingExpanded, budgets.MaximumMembers);
                    }
                }
                nativeMembers.AddRange(publishedMembers);
            }
            Require(finalMembers.Count == members.Count && projections.All(projection => finalMembers[projection.MemberId].Objects.ContainsKey(projection.DerivedShaderPathId))
                && meshes.All(mesh => finalMembers[mesh.MemberId].Objects.ContainsKey(mesh.PrivateMeshPathId)),
                "Prepared graph publication did not account for every original member and typed Shader/Mesh addition.");
            cancellationToken.ThrowIfCancellationRequested();
            var delivered = new OriginalContentPlanData(final[PreparedBundleArchiveKind.Consumer], final[PreparedBundleArchiveKind.SharedOriginal],
                nativeMembers.ToArray(), Hash(final[PreparedBundleArchiveKind.Consumer]), Hash(final[PreparedBundleArchiveKind.SharedOriginal]),
                data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, streamReads.ToArray(),
                data.AssetEntries, data.PrefabCameraTargets);
            return new OriginalPreparedGraphContentPlan(source, delivered, projections.ToArray(), meshes);

            void Add(ShaderConversionReport report, object artifact, OriginalPreparedGraphShaderRole role, long id,
                string originalHash, string privateHash, AssetTypeValueField privateTree)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Require(source.NativeReports.Any(original => ReferenceEquals(original, report)),
                    "A prepared graph role requires its exact retained original graph report.");
                var identity = source.Shader(report);
                var record = graphShaders[report];
                Require(record.MemberId == identity.MemberId && record.OutputPayloadSha256 == originalHash,
                    "A prepared graph role differs from its complete original graph Shader lineage.");
                projections.Add(new OriginalPreparedGraphShaderProjection(source, report, artifact, role, id, originalHash, privateHash, privateTree));
            }
        }

        private static void ValidateAddedMeshReferences(PreparedBundleSource source, OriginalContentLoadPlan.Member owner,
            IReadOnlyDictionary<string, OriginalContentLoadPlan.Member> members, AssetsFile file, AssetFileInfo original,
            PreparedReadablePartitionMesh mesh, byte[] payload, OriginalContentPlanLimits limits)
        {
            Require(file.Metadata.TypeTreeEnabled && file.Metadata.Externals.Count == owner.Dependencies.Length,
                "Readable Mesh additions require their exact retained schema and external ordinals.");
            var originalEdges = source.Graph.Pointers.Where(edge => edge.SourceMemberId == owner.Id
                && edge.OwnerPathId == mesh.OriginalMeshPathId && edge.OwnerClassId == 43).ToArray();
            var originalStreams = source.Graph.Streams.Where(stream => stream.SourceMemberId == owner.Id
                && stream.ObjectPathId == mesh.OriginalMeshPathId && stream.ClassId == 43).ToArray();
            var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[original.TypeIdOrIndex]);
            Require(mesh.MaterializesVertexData && mesh.Resources.Count == originalStreams.Length,
                "An inline readable Mesh must retain its original source resource receipts.");
            OriginalContentStreamReader.Scan(payload, 0, payload.Length, file.Header.Endianness, template, 43,
                limits.MaximumFieldsPerObject, (field, path, offset, size) => {
                    throw new InvalidDataException("An inline readable Mesh retains an unexpected external stream occurrence.");
                }, (field, type, ordinal, pathId) => {
                    if (pathId == 0) return;
                    Require(ordinal >= 0 && ordinal <= owner.Dependencies.Length,
                        "An added readable Mesh pointer is outside its retained external table.");
                    string target = ordinal == 0 ? owner.Id : owner.Dependencies[ordinal - 1];
                    Require(members.TryGetValue(target, out var destination) && destination.Serialized
                        && destination.Objects.TryGetValue(pathId, out int cls)
                        && originalEdges.Count(edge => edge.Field == field && edge.FileId == ordinal && edge.PathId == pathId
                            && edge.LiteralTargetType == type && edge.TargetMemberId == target && edge.TargetClassId == cls) == 1,
                        "An added readable Mesh pointer lacks its exact original field/edge and retained target.");
                });
        }

        private static void ValidateAddedPointers(IReadOnlyDictionary<(string member, long id), OriginalGraphPointerOccurrence[]> shaderEdges,
            OriginalContentLoadPlan.Member owner,
            IReadOnlyDictionary<string, OriginalContentLoadPlan.Member> members, AssetsFile file, AssetFileInfo original,
            OriginalPreparedGraphShaderProjection projection, byte[] payload, OriginalContentPlanLimits limits)
        {
            Require(file.Metadata.TypeTreeEnabled && file.Metadata.Externals.Count == owner.Dependencies.Length,
                "Prepared graph appends require the unchanged embedded Shader schema and external ordinals.");
            var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[original.TypeIdOrIndex]);
            if (!shaderEdges.TryGetValue((owner.Id, projection.SourceShaderPathId), out var originalEdges))
                originalEdges = Array.Empty<OriginalGraphPointerOccurrence>();
            OriginalContentStreamReader.Scan(payload, 0, payload.Length, file.Header.Endianness, template, (int)AssetClassID.Shader,
                limits.MaximumFieldsPerObject, (field, path, offset, size) => {
                    throw new NotSupportedException("A prepared added Shader introduces an unqualified resource stream: " + owner.Id + "/" + field);
                }, (field, type, ordinal, pathId) => {
                    if (pathId == 0) return;
                    Require(ordinal >= 0 && ordinal <= owner.Dependencies.Length,
                        "An added Shader pointer is outside its unchanged original external table.");
                    string target = ordinal == 0 ? owner.Id : owner.Dependencies[ordinal - 1];
                    Require(members.TryGetValue(target, out var destination) && destination.Serialized
                        && destination.Objects.TryGetValue(pathId, out int cls)
                        && originalEdges.Any(edge => edge.FileId == ordinal && edge.PathId == pathId && edge.LiteralTargetType == type
                            && edge.TargetMemberId == target && edge.TargetClassId == cls),
                        "An added Shader pointer lacks its exact original Shader edge and retained original target: " + owner.Id + "/" + field);
                });
        }
        private static void RequireHeaderIdentity(byte[] original, byte[] actual)
        {
            int before = HeaderPrefix(original), after = HeaderPrefix(actual);
            Require(before == after && original.Take(before).SequenceEqual(actual.Take(after))
                && original.Skip(before + 16).Take(4).SequenceEqual(actual.Skip(after + 16).Take(4)),
                "Prepared graph publication changed its archive version, generation, engine identity or flags.");
        }
        private static int HeaderPrefix(byte[] bytes)
        {
            int at = EndText(bytes, 0);
            Require(at <= bytes.Length - 4, "Prepared archive version is truncated.");
            at = EndText(bytes, at + 4); at = EndText(bytes, at);
            Require(at <= bytes.Length - 20, "Prepared archive header is truncated.");
            return at;
        }
        private static int EndText(byte[] bytes, int at)
        {
            int first = at;
            while (at < bytes.Length && at - first <= 4096 && bytes[at] != 0) at++;
            Require(at < bytes.Length && at - first <= 4096, "Prepared archive header string is invalid.");
            return at + 1;
        }
        private static string Hash(byte[] bytes) => PreviewCameraCaptureArtifact.Hash(bytes);
        private static void Require(bool condition, string message) => OriginalContentArchive.Require(condition, message);
    }
}
