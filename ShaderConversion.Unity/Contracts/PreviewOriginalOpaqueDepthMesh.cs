using System;
using System.Collections.Generic;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Reuse the existing native IA guard with the exact source as both
        // borrowed owners. Depth eligibility is separate from the geometry-stage
        // reader's proof; no Mesh, channel, index or bounds are manufactured.
        internal static PreviewSourceControlGeometryMesh ReadOriginalOpaqueDepthMesh(AssetTypeValueField mesh,
            MeshRenderer renderer, Material material, Func<long, UnityEngine.Object> getter,
            long rendererId, long filterId, long meshId, int slot, int materialCount)
        {
            int indexFormat = Number(mesh, "m_IndexFormat"), indexSize = indexFormat == 0 ? 2 : 4;
            Require(indexFormat == 0 || indexFormat == 1, "Original depth IA has an unsupported index format.");
            var vertex = Get(mesh, "m_VertexData"); int vertices = checked((int)Get(vertex, "m_VertexCount").AsUInt);
            var channels = Items(vertex, "m_Channels");
            Require(channels.Count == 14, "Original depth IA requires its complete original vertex-channel schema.");
            var attributes = new List<VertexAttributeDescriptor>(); var offsets = new List<int>();
            for (int channel = 0; channel < channels.Count; channel++)
            {
                int packedDimension = Number(channels[channel], "dimension"); if (packedDimension == 0) continue;
                // ChannelInfo's component count occupies the low nibble; preserve every serialized bit.
                int dimension = packedDimension & 0x0f;
                int format = Number(channels[channel], "format"), stream = Number(channels[channel], "stream");
                Require(packedDimension >= 0 && packedDimension <= byte.MaxValue && dimension >= 1 && dimension <= 4
                    && stream >= 0 && stream <= 3 && Enum.IsDefined(typeof(VertexAttributeFormat), format),
                    "Original depth IA has an unsupported original vertex attribute.");
                attributes.Add(new VertexAttributeDescriptor((VertexAttribute)channel, (VertexAttributeFormat)format, dimension, stream));
                offsets.Add(Number(channels[channel], "offset"));
            }
            var indices = Get(Get(mesh, "m_IndexBuffer"), "Array").AsByteArray;
            Require(vertices > 0 && indices.Length % indexSize == 0 && indices.Length <= 64 * 1024 * 1024,
                "Original depth IA requires its bounded complete original index buffer.");
            var submeshes = new List<Tuple<SubMeshDescriptor, int[]>>();
            foreach (var submesh in Items(mesh, "m_SubMeshes"))
            {
                uint firstByte = Get(submesh, "firstByte").AsUInt;
                int count = checked((int)Get(submesh, "indexCount").AsUInt), first = checked((int)Get(submesh, "firstVertex").AsUInt);
                int vertexCount = checked((int)Get(submesh, "vertexCount").AsUInt), baseVertex = checked((int)Get(submesh, "baseVertex").AsUInt);
                Require(Number(submesh, "topology") == 0 && firstByte % indexSize == 0 && count % 3 == 0
                    && (long)firstByte + (long)count * indexSize <= indices.Length && (long)first + vertexCount <= vertices,
                    "Original depth IA requires its complete original triangle submesh/index ranges.");
                var descriptor = new SubMeshDescriptor(checked((int)(firstByte / indexSize)), count, MeshTopology.Triangles)
                    { baseVertex = baseVertex, firstVertex = first, vertexCount = vertexCount };
                var sequence = new int[count];
                for (int index = 0; index < count; index++)
                {
                    int at = checked((int)firstByte + index * indexSize);
                    uint value = (uint)(indices[at] | indices[at + 1] << 8);
                    if (indexSize == 4) value |= (uint)indices[at + 2] << 16 | (uint)indices[at + 3] << 24;
                    Require((long)value + baseVertex >= first && (long)value + baseVertex < (long)first + vertexCount,
                        "Original depth IA index sequence leaves its original vertex range.");
                    sequence[index] = checked((int)value);
                }
                submeshes.Add(Tuple.Create(descriptor, sequence));
            }
            Require(slot >= 0 && slot < submeshes.Count, "Original depth IA lost its exact slot/submesh association.");
            return new PreviewSourceControlGeometryMesh(renderer, renderer, slot, material, getter, rendererId, filterId, meshId,
                vertices, (IndexFormat)indexFormat, materialCount, attributes.ToArray(), offsets.ToArray(), submeshes.ToArray());
        }
    }
}
