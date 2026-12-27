using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Unity.Collections;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<PreparedReadablePartitionMesh, LoadedReadablePartitionMeshInput> readablePartitionInputs
            = new Dictionary<PreparedReadablePartitionMesh, LoadedReadablePartitionMeshInput>();
        internal LoadedReadablePartitionMeshInput BindReadablePartitionMesh(OwnedRootShaderScope scope,
            MeshRenderer renderer, MeshFilter filter, Mesh mesh, Material[] materials)
        {
            CheckOwnerThread(); RequireNativeObjectsAvailable();
            if (graphLease == null || !ReferenceEquals(scope.PreparedSource, Prepared.Source))
                throw new NotSupportedException("A readable partition input requires its exact prepared graph source and live lease.");
            foreach (var artifact in Prepared.PartitionMeshes)
            {
                if (!artifact.OwnsPublishedPlan(Prepared.GraphContentPlan))
                    throw new NotSupportedException("A readable partition input lost its exact published source plan.");
                if (Get(artifact.MemberId, artifact.OriginalMeshPathId) != mesh) continue;
                foreach (var user in artifact.Users)
                {
                    var target = scope.Root.transform;
                    foreach (int child in user.ChildIndexPath)
                    {
                        if (child < 0 || child >= target.childCount) { target = null; break; }
                        target = target.GetChild(child);
                    }
                    if (!target || target != renderer.transform) continue;
                    var originalRoot = Get(user.PrefabMemberId, user.PrefabPathId) as GameObject;
                    var originalObject = Get(user.MemberId, user.GameObjectPathId) as GameObject;
                    var originalRenderer = Get(user.MemberId, user.RendererPathId) as MeshRenderer;
                    var originalFilter = Get(user.MemberId, user.MeshFilterPathId) as MeshFilter;
                    if (!originalRoot || !originalObject || !originalRenderer || !originalFilter
                        || originalRenderer.GetType() != typeof(MeshRenderer)
                        || originalRenderer.gameObject != originalObject || originalFilter.gameObject != originalObject
                        || originalObject.GetComponent<MeshRenderer>() != originalRenderer
                        || originalObject.GetComponent<MeshFilter>() != originalFilter || originalFilter.sharedMesh != mesh
                        || renderer.GetComponent<MeshFilter>() != filter || filter.sharedMesh != mesh
                        || materials.Length != user.Slots.Count)
                        throw new NotSupportedException("A readable partition input lost its exact original component and complete-array user.");
                    var originalTarget = originalRoot.transform;
                    foreach (int child in user.ChildIndexPath)
                    {
                        if (child < 0 || child >= originalTarget.childCount)
                            throw new NotSupportedException("The prepared readable-Mesh source hierarchy changed.");
                        originalTarget = originalTarget.GetChild(child);
                    }
                    if (originalTarget != originalObject.transform)
                        throw new NotSupportedException("The readable-Mesh component belongs to another prepared prefab path.");
                    var originals = originalRenderer.sharedMaterials;
                    if (originals.Length != materials.Length)
                        throw new NotSupportedException("The readable-Mesh source changed its complete original Material array.");
                    for (int slot = 0; slot < materials.Length; slot++)
                    {
                        var expected = user.Slots[slot];
                        var original = Get(expected.MaterialMemberId, expected.MaterialPathId) as Material;
                        var shader = Get(expected.ShaderMemberId, expected.ShaderPathId) as Shader;
                        if (expected.Slot != slot || !original || originals[slot] != original
                            || !shader || original.shader != shader
                            || !ShaderReports.TryGetValue(shader, out var report) || !ReferenceEquals(report, expected.Report)
                            || !MatchesPartitionMaterialSource(materials[slot], original))
                            throw new NotSupportedException("A readable partition slot lost its exact original Material, Shader/report or admitted caller-copy association.");
                    }
                    var readable = Get(artifact.MemberId, artifact.PrivateMeshPathId) as Mesh;
                    if (readablePartitionInputs.TryGetValue(artifact, out var input))
                    {
                        input.Validate();
                        return input;
                    }
                    input = new LoadedReadablePartitionMeshInput(this, artifact, mesh, readable);
                    readablePartitionInputs.Add(artifact, input);
                    return input;
                }
            }
            throw new NotSupportedException("No published readable-Mesh input owns this exact selected static array and prefab path.");
        }

        private bool MatchesPartitionMaterialSource(Material candidate, Material original)
        {
            if (candidate == original) return true;
            if (currentCopies.TryGetValue(candidate, out var current))
            { current.Validate(); return current.Owner.Source == original; }
            if (nativeAuthoredCopies.TryGetValue(candidate, out var native))
            { native.Validate(); return native.Owner.Source == original; }
            return false;
        }
    }

    // The serialized replay owns geometry provenance. Runtime metadata checks do
    // not compare the unreadable original's GPU buffer contents.
    internal sealed class LoadedReadablePartitionMeshInput
    {
        private readonly LoadedCurrentUrpForwardBundle owner;
        private readonly PreparedReadablePartitionMesh artifact;
        internal readonly Mesh Original, Readable;
        private const int VertexHashChunkBytes = 64 * 1024;
        private byte[] vertexHashScratch;
        private readonly long verifiedVertexBytes;
        internal LoadedReadablePartitionMeshInput(LoadedCurrentUrpForwardBundle owner,
            PreparedReadablePartitionMesh artifact, Mesh original, Mesh readable)
        {
            this.owner = owner; this.artifact = artifact; Original = original; Readable = readable; Validate();
            using (var data = Mesh.AcquireReadOnlyMeshData(new[] { readable }))
                verifiedVertexBytes = VerifyVertexStreams(readable, data[0]);
        }
        internal void Validate()
        {
            if (!artifact.OwnsPublishedPlan(owner.Prepared.GraphContentPlan)
                || owner.Get(artifact.MemberId, artifact.OriginalMeshPathId) != Original
                || owner.Get(artifact.MemberId, artifact.PrivateMeshPathId) != Readable
                || !Original || !Readable || Original == Readable || Original.isReadable || !Readable.isReadable
                || Original.vertexCount != artifact.VertexCount || Readable.vertexCount != artifact.VertexCount
                || Original.subMeshCount != artifact.SubmeshCount || Readable.subMeshCount != artifact.SubmeshCount)
                throw new NotSupportedException("A readable partition input lost its exact live original/private Mesh and prepared graph ownership.");
        }
        internal long VerifyVertexStreams(Mesh clone, Mesh.MeshData data)
        {
            var streams = artifact.VertexStreams;
            if (clone.vertexBufferCount != streams.Count)
                throw new NotSupportedException("A static subset differs from its prepared source vertex stream count.");
            long verified = 0;
            for (int stream = 0; stream < streams.Count; stream++)
            {
                var expected = streams[stream];
                var bytes = data.GetVertexData<byte>(stream);
                if (expected.Stream != stream || clone.GetVertexBufferStride(stream) != expected.Stride || bytes.Length != expected.ByteCount
                    || bytes.Length != 0 && !bytes.IsCreated)
                    throw new NotSupportedException($"Static subset vertex stream {stream} differs from its prepared source layout or has no CPU data.");
                string actualHash = HashVertexStream(bytes);
                if (actualHash != expected.Sha256)
                {
                    var prefix = new byte[Math.Min(64, bytes.Length)];
                    if (prefix.Length != 0) NativeArray<byte>.Copy(bytes, 0, prefix, 0, prefix.Length);
                    throw new NotSupportedException($"Static subset vertex stream {stream} does not match its stored source bytes."
                        + $" Expected={expected.Sha256}, actual={actualHash}, bytes={bytes.Length}, stride={expected.Stride}, prefix={BitConverter.ToString(prefix)}.");
                }
                verified = checked(verified + bytes.Length);
            }
            return verified;
        }
        private string HashVertexStream(NativeArray<byte> bytes)
        {
            using (var hash = SHA256.Create())
            {
                if (bytes.Length != 0 && vertexHashScratch == null) vertexHashScratch = new byte[VertexHashChunkBytes];
                for (int at = 0; at < bytes.Length;)
                {
                    int count = Math.Min(VertexHashChunkBytes, bytes.Length - at);
                    NativeArray<byte>.Copy(bytes, at, vertexHashScratch, 0, count);
                    hash.TransformBlock(vertexHashScratch, 0, count, vertexHashScratch, 0);
                    at += count;
                }
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["OriginalMeshId"] = Original ? Original.GetInstanceID() : 0,
            ["ReadableInputMeshId"] = Readable ? Readable.GetInstanceID() : 0,
            ["OriginalMeshPathId"] = artifact.OriginalMeshPathId,
            ["PrivateMeshPathId"] = artifact.PrivateMeshPathId,
            ["SourcePayloadSha256"] = artifact.OriginalPayloadSha256,
            ["PrivatePayloadSha256"] = artifact.PrivatePayloadSha256,
            ["OriginalGpuStreamBytesCompared"] = false,
            ["SourceVertexBytesVerifiedOnce"] = verifiedVertexBytes,
            ["VertexSourceHashesCheckedPerFrame"] = false,
            ["PrivateChange"] = "CPU retention and typed inline vertex storage; original object and resource ranges preserved"
        };
    }
}
