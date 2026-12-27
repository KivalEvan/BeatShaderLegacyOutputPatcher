using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewSourceControlGeometryMesh SourceControlGeometryMesh;
        internal static PreviewSourceControlGeometryMesh ReadSourceControlGeometryMesh(byte[] bytes, ShaderConversionReport report,
            long rendererPathId, long materialPathId, MeshRenderer source, MeshRenderer preview, int slot, Material material,
            Func<long, UnityEngine.Object> getter, int cameraPassIndex)
            => ReadSourceControlGeometryMesh(bytes, report, rendererPathId, materialPathId, source, preview, slot,
                material, getter, cameraPassIndex, false);

        internal static PreviewSourceControlGeometryMesh ReadSourceControlGeometryMesh(byte[] bytes, ShaderConversionReport report,
            long rendererPathId, long materialPathId, MeshRenderer source, MeshRenderer preview, int slot, Material material,
            Func<long, UnityEngine.Object> getter, int cameraPassIndex, bool directionalAdditive)
            => WithSourceControlGeometryTree(bytes, report, cameraPassIndex, (tree, assets, manager, proof) =>
            {
                var info = assets.file.GetAssetsOfType(AssetClassID.MeshRenderer).Single(item => item.PathId == rendererPathId);
                var renderer = manager.GetBaseField(assets, info);
                bool Null(AssetsTools.NET.AssetTypeValueField pointer) => Number(pointer, "m_FileID") == 0 && Get(pointer, "m_PathID").AsLong == 0;
                var batch = Get(renderer, "m_StaticBatchInfo");
                Require(Null(Get(renderer, "m_AdditionalVertexStreams")) && Null(Get(renderer, "m_StaticBatchRoot"))
                    && (!renderer.Children.Any(field => field.FieldName == "m_EnlightenVertexStream") || Null(Get(renderer, "m_EnlightenVertexStream")))
                    && Number(batch, "firstSubMesh") == 0 && Number(batch, "subMeshCount") == 0,
                    "Source-control IA cannot use additional streams or a serialized static batch.");
                var slots = Items(renderer, "m_Materials");
                Require(slot >= 0 && slot < slots.Count && Number(slots[slot], "m_FileID") == 0
                    && Get(slots[slot], "m_PathID").AsLong == materialPathId, "Source-control IA requires the exact original Material slot.");
                var go = Get(renderer, "m_GameObject");
                Require(Number(go, "m_FileID") == 0, "Source-control IA requires local component ownership.");
                long gameObject = Get(go, "m_PathID").AsLong;
                var filters = assets.file.GetAssetsOfType(AssetClassID.MeshFilter).Select(filter => new
                    { Info = filter, Tree = manager.GetBaseField(assets, filter) }).Where(filter => Number(Get(filter.Tree, "m_GameObject"), "m_FileID") == 0
                        && Get(Get(filter.Tree, "m_GameObject"), "m_PathID").AsLong == gameObject).ToArray();
                Require(filters.Length == 1, "Source-control IA requires one original MeshFilter on its exact GameObject.");
                var pointer = Get(filters[0].Tree, "m_Mesh");
                Require(Number(pointer, "m_FileID") == 0, "Source-control IA currently requires its local original Mesh.");
                long meshId = Get(pointer, "m_PathID").AsLong;
                var mesh = manager.GetBaseField(assets, assets.file.GetAssetsOfType(AssetClassID.Mesh).Single(item => item.PathId == meshId));
                int indexFormat = Number(mesh, "m_IndexFormat"), indexSize = indexFormat == 0 ? 2 : 4;
                Require(indexFormat == 0 || indexFormat == 1, "Source-control IA has an unsupported index format.");
                var vertex = Get(mesh, "m_VertexData");
                int vertices = checked((int)Get(vertex, "m_VertexCount").AsUInt);
                var attributes = new List<VertexAttributeDescriptor>(); var offsets = new List<int>();
                var channels = Items(vertex, "m_Channels");
                Require(channels.Count == 14, "Source-control IA requires the complete original vertex channel schema.");
                for (int channel = 0; channel < channels.Count; channel++)
                {
                    int dimension = Number(channels[channel], "dimension"); if (dimension == 0) continue;
                    int format = Number(channels[channel], "format"), stream = Number(channels[channel], "stream");
                    Require(dimension >= 1 && dimension <= 4 && stream >= 0 && stream <= 3 && Enum.IsDefined(typeof(VertexAttributeFormat), format),
                        "Source-control IA has an unsupported original vertex attribute.");
                    attributes.Add(new VertexAttributeDescriptor((VertexAttribute)channel, (VertexAttributeFormat)format, dimension, stream));
                    offsets.Add(Number(channels[channel], "offset"));
                }
                var indices = Get(Get(mesh, "m_IndexBuffer"), "Array").AsByteArray;
                Require(vertices > 0 && indices.Length % indexSize == 0 && indices.Length <= 64 * 1024 * 1024,
                    "Source-control IA requires a bounded complete original index buffer.");
                var submeshes = Items(mesh, "m_SubMeshes").Select(submesh =>
                {
                    uint firstByte = Get(submesh, "firstByte").AsUInt;
                    int count = checked((int)Get(submesh, "indexCount").AsUInt), first = checked((int)Get(submesh, "firstVertex").AsUInt);
                    int vertexCount = checked((int)Get(submesh, "vertexCount").AsUInt), baseVertex = checked((int)Get(submesh, "baseVertex").AsUInt);
                    Require(Number(submesh, "topology") == 0 && firstByte % indexSize == 0 && count % 3 == 0
                        && (long)firstByte + (long)count * indexSize <= indices.Length && (long)first + vertexCount <= vertices,
                        "Source-control IA requires complete original triangle submesh/index ranges.");
                    var descriptor = new SubMeshDescriptor(checked((int)(firstByte / indexSize)), count, MeshTopology.Triangles)
                        { baseVertex = baseVertex, firstVertex = first, vertexCount = vertexCount };
                    var sequence = new int[count];
                    for (int index = 0; index < count; index++)
                    {
                        int at = checked((int)firstByte + index * indexSize);
                        uint value = (uint)(indices[at] | indices[at + 1] << 8);
                        if (indexSize == 4) value |= (uint)indices[at + 2] << 16 | (uint)indices[at + 3] << 24;
                        Require((long)value + baseVertex >= first && (long)value + baseVertex < (long)first + vertexCount,
                            "Source-control IA index sequence exceeds its original vertex range.");
                        sequence[index] = checked((int)value);
                    }
                    return Tuple.Create(descriptor, sequence);
                }).ToArray();
                Require(slot < submeshes.Length, "Source-control IA requires the original slot/submesh mapping.");
                return new PreviewSourceControlGeometryMesh(source, preview, slot, material, getter, rendererPathId,
                    filters[0].Info.PathId, meshId, vertices, (IndexFormat)indexFormat, slots.Count,
                    attributes.ToArray(), offsets.ToArray(), submeshes);
            }, directionalAdditive);
    }

    internal sealed class PreviewSourceControlGeometryMesh
    {
        private readonly MeshRenderer source, preview;
        private readonly MeshFilter sourceFilter, previewFilter;
        private readonly Mesh mesh;
        private readonly int slot, vertexCount;
        private readonly IndexFormat indexFormat;
        private readonly Material material;
        private readonly Material[] sourceMaterials, previewMaterials;
        private readonly Func<long, UnityEngine.Object> getter;
        private readonly long rendererId, filterId, meshId;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly int[] offsets, strides;
        private readonly Tuple<SubMeshDescriptor, int[]>[] submeshes;
        private readonly bool readable;
        private readonly List<int> currentIndices = new List<int>();
        private readonly List<Material> currentSourceMaterials = new List<Material>(), currentPreviewMaterials = new List<Material>();
        private int recordingValidations, uploadValidations, submissionValidations, lastValidationFrame = -1;
        internal PreviewSourceControlGeometryMesh(MeshRenderer source, MeshRenderer preview, int slot, Material material,
            Func<long, UnityEngine.Object> getter, long rendererId, long filterId, long meshId, int vertexCount,
            IndexFormat indexFormat, int materialCount, VertexAttributeDescriptor[] attributes, int[] offsets,
            Tuple<SubMeshDescriptor, int[]>[] submeshes)
        {
            if (!source || !preview || getter == null || !material) throw new ArgumentException("Exact source/preview IA owners are required.");
            this.source = source; this.preview = preview; this.slot = slot; this.material = material; this.getter = getter;
            this.rendererId = rendererId; this.filterId = filterId; this.meshId = meshId; this.vertexCount = vertexCount;
            this.indexFormat = indexFormat; this.attributes = attributes; this.offsets = offsets; this.submeshes = submeshes;
            sourceFilter = source.GetComponent<MeshFilter>(); previewFilter = preview.GetComponent<MeshFilter>();
            mesh = sourceFilter ? sourceFilter.sharedMesh : null;
            sourceMaterials = source.sharedMaterials; previewMaterials = preview.sharedMaterials;
            if (!mesh || sourceMaterials.Length != materialCount || previewMaterials.Length != materialCount)
                throw new InvalidDataException("Source-control IA lost its complete original Material array or Mesh.");
            strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray(); readable = mesh.isReadable;
            Validate(preview, mesh, slot, slot);
        }
        internal void Validate(MeshRenderer renderer, Mesh currentMesh, int materialSlot, int submesh, string phase = "owner")
        {
            if (!source || !preview) throw new NotSupportedException("Source-control IA renderer ownership expired.");
            source.GetSharedMaterials(currentSourceMaterials); preview.GetSharedMaterials(currentPreviewMaterials);
            if (!source || !preview || !sourceFilter || !previewFilter || !mesh || renderer != preview || currentMesh != mesh
                || materialSlot != slot || submesh != slot || getter(rendererId) != source || getter(filterId) != sourceFilter || getter(meshId) != mesh
                || source.GetComponent<MeshFilter>() != sourceFilter || preview.GetComponent<MeshFilter>() != previewFilter
                || sourceFilter.sharedMesh != mesh || previewFilter.sharedMesh != mesh || source.additionalVertexStreams || preview.additionalVertexStreams
                || source.enlightenVertexStream || preview.enlightenVertexStream || source.isPartOfStaticBatch || preview.isPartOfStaticBatch
                || !currentSourceMaterials.SequenceEqual(sourceMaterials) || !currentPreviewMaterials.SequenceEqual(previewMaterials)
                || previewMaterials[slot] != material || mesh.vertexCount != vertexCount || mesh.indexFormat != indexFormat
                || mesh.subMeshCount != submeshes.Length || mesh.vertexBufferCount != strides.Length || mesh.isReadable != readable
                || !mesh.GetVertexAttributes().SequenceEqual(attributes))
                throw new NotSupportedException("Source-control IA changed its exact original Mesh, source/preview owner, complete slots or schema.");
            for (int at = 0; at < attributes.Length; at++)
                if (mesh.GetVertexAttributeOffset(attributes[at].attribute) != offsets[at]) throw new NotSupportedException("Source-control IA changed an original attribute offset.");
            for (int at = 0; at < strides.Length; at++)
                if (mesh.GetVertexBufferStride(at) != strides[at]) throw new NotSupportedException("Source-control IA changed an original vertex stride.");
            for (int at = 0; at < submeshes.Length; at++)
            {
                var expected = submeshes[at].Item1; var actual = mesh.GetSubMesh(at);
                if (actual.topology != expected.topology || actual.indexStart != expected.indexStart || actual.indexCount != expected.indexCount
                    || actual.baseVertex != expected.baseVertex || actual.firstVertex != expected.firstVertex || actual.vertexCount != expected.vertexCount
                    || mesh.GetIndexStart(at) != (uint)expected.indexStart || mesh.GetIndexCount(at) != (uint)expected.indexCount
                    || mesh.GetBaseVertex(at) != unchecked((uint)expected.baseVertex))
                    throw new NotSupportedException("Source-control IA changed original index start/base/count or vertex ranges.");
                if (!readable) continue;
                mesh.GetIndices(currentIndices, at, applyBaseVertex: false);
                if (!currentIndices.SequenceEqual(submeshes[at].Item2)) throw new NotSupportedException("Source-control IA changed its readable original index sequence.");
            }
            if (phase == "recording") recordingValidations++;
            else if (phase == "upload") uploadValidations++;
            else if (phase == "submission") submissionValidations++;
            lastValidationFrame = Time.frameCount;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        { ["RendererPathId"] = rendererId, ["MeshPathId"] = meshId, ["MaterialSlot"] = slot, ["VertexCount"] = vertexCount,
            ["IndexFormat"] = indexFormat.ToString(), ["RecordingValidationCount"] = recordingValidations,
            ["UploadValidationCount"] = uploadValidations, ["SubmissionValidationCount"] = submissionValidations,
            ["LastValidationFrame"] = lastValidationFrame, ["ReadableIndexSequenceCompared"] = readable,
            ["Submeshes"] = submeshes.Select(value => new { value.Item1.indexStart, value.Item1.indexCount, value.Item1.baseVertex,
                value.Item1.firstVertex, value.Item1.vertexCount }).ToArray(), ["GpuIndexBytesVerified"] = false,
            ["HistoricalBatchingVerified"] = false, ["PhysicalIaDeliveryVerified"] = false };
    }
}
