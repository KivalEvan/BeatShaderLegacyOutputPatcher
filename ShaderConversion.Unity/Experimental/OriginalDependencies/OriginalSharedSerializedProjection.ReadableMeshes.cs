using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Integration requires making the existing class declaration partial.
    internal static partial class OriginalSharedSerializedProjection
    {
        internal static string ReadableMeshSourceTypeSha256(byte[] original, long sourceId, OriginalContentPlanLimits limits)
        {
            var layout = ReadLayout(original, limits, true, allowLegacyObjectAppend: true, allowOpaqueTypeTrees: true);
            var source = layout.Objects.Single(item => item.Id == sourceId);
            var type = layout.Types[source.Type];
            Require(type.ClassId == 43, "Readable Mesh source must retain its authentic class43 type.");
            var bytes = new byte[type.Length]; Buffer.BlockCopy(original, type.Start, bytes, 0, bytes.Length);
            return PreviewCameraCaptureArtifact.Hash(bytes);
        }

        // Storage-changing additions require complete typed source/resource replay;
        // the plain NativeObjectAddition overload below remains flags-only.
        internal static byte[] AppendVerifiedReadableMeshes(byte[] original, PreparedBundleSource source, string memberId,
            IReadOnlyList<PreparedReadablePartitionMesh> additions, OriginalContentPlanLimits limits,
            CancellationToken token = default, Func<string, byte[]> originalResource = null)
        {
            if (original == null || source == null || memberId == null || additions == null || limits == null)
                throw new ArgumentNullException();
            Require(additions.Count != 0, "Supply at least one typed private inline Mesh addition.");
            token.ThrowIfCancellationRequested();
            var before = ReadLayout(original, limits, true, allowLegacyObjectAppend: true, allowOpaqueTypeTrees: true);
            var objects = before.Objects.ToDictionary(item => item.Id);
            var addedIds = new HashSet<long>();
            var sourceIds = new HashSet<long>();
            var appends = new List<NativeObjectAddition>();
            foreach (var addition in additions)
            {
                token.ThrowIfCancellationRequested();
                Require(addition != null && ReferenceEquals(addition.Source, source) && addition.MemberId == memberId
                    && addition.MaterializesVertexData && addition.Users.Count != 0
                    && objects.TryGetValue(addition.OriginalMeshPathId, out var owner) && before.Types[owner.Type].ClassId == 43
                    && sourceIds.Add(addition.OriginalMeshPathId) && addition.PrivateMeshPathId != 0
                    && !objects.ContainsKey(addition.PrivateMeshPathId) && addedIds.Add(addition.PrivateMeshPathId),
                    "A private inline Mesh append lost its exact source/member/user authority or unused native identity.");
                addition.ValidateSourceMember(source, original, limits, token, originalResource);
                Require(PreviewCameraCaptureArtifact.Hash(addition.Snapshot) == addition.PrivatePayloadSha256,
                    "A typed private inline Mesh payload changed after source replay.");
                appends.Add(new NativeObjectAddition { SourceId = addition.OriginalMeshPathId,
                    AddedId = addition.PrivateMeshPathId, Payload = addition.Snapshot });
            }
            return RewriteNativeObjects(original, before, appends, new Dictionary<long, byte[]>(), limits, optionalResourceBudget: true);
        }
        // Called only with Mesh additions already bound to the owning prepared
        // source/member, original graph object and retained stream receipts.
        internal static byte[] AppendVerifiedReadableMeshes(byte[] original,
            IReadOnlyList<NativeObjectAddition> additions, OriginalContentPlanLimits limits,
            CancellationToken token = default)
        {
            if (original == null || additions == null || limits == null) throw new ArgumentNullException();
            Require(additions.Count != 0, "Supply at least one typed private readable Mesh addition.");
            token.ThrowIfCancellationRequested();
            var before = ReadLayout(original, limits, true, allowLegacyObjectAppend: true,
                allowOpaqueTypeTrees: true);
            var objects = before.Objects.ToDictionary(item => item.Id);
            var addedIds = new HashSet<long>();
            var sourceIds = new HashSet<long>();
            var sourceFile = new AssetsFile();
            try
            {
                sourceFile.Read(new MemoryStream(original, false));
                foreach (var addition in additions)
                {
                    token.ThrowIfCancellationRequested();
                    Require(addition != null && objects.TryGetValue(addition.SourceId, out var source)
                        && before.Types[source.Type].ClassId == 43 && sourceIds.Add(addition.SourceId)
                        && addition.AddedId != 0 && !objects.ContainsKey(addition.AddedId)
                        && addedIds.Add(addition.AddedId) && addition.Payload != null && addition.Payload.Length > 0,
                        "A private readable Mesh requires its retained class43 source and one unused private identity.");
                    // Require() is not annotated as a compiler flow predicate.
                    var sourceObject = objects[addition.SourceId];
                    var template = new AssetTypeTemplateField();
                    template.FromTypeTree(sourceFile.Metadata.TypeTreeTypes[sourceObject.Type]);
                    var sourcePayload = new byte[sourceObject.Size];
                    Buffer.BlockCopy(original, checked(before.DataOffset + (int)sourceObject.Offset),
                        sourcePayload, 0, sourcePayload.Length);
                    OriginalReadableMeshProjection.Validate(template, sourcePayload, addition.Payload,
                        before.BigEndian, limits.MaximumExpandedBytes, limits.MaximumFieldsPerObject, token);
                }
            }
            finally { sourceFile.Reader?.Dispose(); }
            // Reuse the existing raw-span writer and its complete retained
            // object/type/header replay. No original payload is replaced.
            return RewriteNativeObjects(original, before, additions, new Dictionary<long, byte[]>(),
                limits, optionalResourceBudget: true);
        }
    }
}
