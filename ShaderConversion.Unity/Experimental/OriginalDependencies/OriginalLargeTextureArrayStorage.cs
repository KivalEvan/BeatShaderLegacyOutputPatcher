using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    internal static class OriginalLargeTextureArrayStorage
    {
        private const int CachePageBytes = 2 * 1024 * 1024;
        private const int CachePages = 16;
        private const int TextureClass = (int)AssetClassID.Texture2D;
        private const int TextureArrayClass = (int)AssetClassID.Texture2DArray;
        private const int MinimumCandidateBytes = (CachePages - 1) * CachePageBytes;

        internal static void Externalize(List<OriginalContentArchive.Member> archive,
            List<OriginalContentLoadPlan.Member> members, List<OriginalContentPlanData.StreamRead> reads,
            OriginalContentPlanLimits limits, CancellationToken token)
        {
            for (int index = 0, count = archive.Count; index < count; index++)
            {
                var raw = archive[index];
                var member = members[index];
                if (!member.Serialized || raw.Bytes.Length <= MinimumCandidateBytes
                    || !member.Objects.ContainsValue(TextureArrayClass) && !member.Objects.ContainsValue(TextureClass))
                    continue;

                using var file = new PreparedSerializedFile(raw.Bytes, new OriginalDependencyPackageLimits
                { MaximumObjectsPerMember = limits.MaximumObjectsPerMember });
                var replacements = new Dictionary<long, byte[]>();
                var images = new List<ArraySegment<byte>>();
                var templates = new Dictionary<int, AssetTypeTemplateField>();
                string resourcePath = raw.Name + ".legacy-texture-arrays.resS";
                int nameStart = resourcePath.LastIndexOf('/') + 1;
                string relativeName = resourcePath.Substring(nameStart);
                OriginalContentLoadPlan.SafeRelative(relativeName);
                byte[] relativePath = Encoding.UTF8.GetBytes(relativeName);
                int streamBytes = 0;
                foreach (var row in file.Objects)
                {
                    token.ThrowIfCancellationRequested();
                    if (row.Size <= MinimumCandidateBytes || row.ClassId != TextureArrayClass && row.ClassId != TextureClass)
                        continue;
                    if (!templates.TryGetValue(row.TypeIndex, out var type))
                    {
                        type = new AssetTypeTemplateField();
                        type.FromTypeTree(file.File.Metadata.TypeTreeTypes[row.TypeIndex]);
                        templates.Add(row.TypeIndex, type);
                    }
                    bool array = row.ClassId == TextureArrayClass;
                    if (type.Type != (array ? "Texture2DArray" : "Texture2D") || type.Version != 2) continue;
                    int countAt = 0, first = 0, end = 0, sizeAt = 0, streamAt = 0, readableAt = 0;
                    bool hasStream = false;
                    OriginalContentStreamReader.Scan(raw.Bytes, row.Start, checked((int)row.Size), file.BigEndian, type,
                        row.ClassId, limits.MaximumFieldsPerObject, (_, _, _, _) => hasStream = true,
                        primitiveArray: (path, element, dataStart, dataEnd, _) =>
                        {
                            if (path == "/image data" && element.ValueType == AssetValueType.UInt8)
                            { first = dataStart; end = dataEnd; countAt = dataStart - 4; }
                        },
                        primitiveScalar: (path, field, start, _) =>
                        {
                            if (array ? path == "/m_DataSize" && field.ValueType == AssetValueType.UInt32
                                : path == "/m_CompleteImageSize" && field.ValueType == AssetValueType.Int32)
                                sizeAt = start;
                            else if (path == "/m_IsReadable" && field.ValueType == AssetValueType.Bool)
                                readableAt = start;
                        },
                        fieldSpan: (path, field, start, finish) =>
                        {
                            if (path == "/m_StreamData" && field.Type == "StreamingInfo" && field.Version == 1
                                && field.Children[0].ValueType == AssetValueType.UInt32 && finish - start == 12)
                                streamAt = start;
                        });
                    // The legacy ContentFile reader can lock all sixteen 2 MiB pages on one
                    // inline read. The equivalent resource stream leaves the image bytes intact.
                    if (countAt == 0 || end <= first || (end - 1) / CachePageBytes - countAt / CachePageBytes < CachePages)
                        continue;
                    if (hasStream || sizeAt == 0 || readableAt <= row.Start || readableAt >= countAt
                        || streamAt != end || streamAt + 12 != row.Start + row.Size
                        || (end - first) % 4 != 0 || relativePath.Length > 4096
                        || new WireCursor(raw.Bytes, sizeAt, sizeAt + 4, file.BigEndian).U32() != end - first
                        || new WireCursor(raw.Bytes, streamAt, streamAt + 12, file.BigEndian).U64() != 0)
                        throw new NotSupportedException("Oversized " + type.Type + " lacks a complete empty legacy stream field: " + member.Name + ":" + row.Id + ".");

                    int prefix = first - row.Start;
                    int imageBytes = end - first;
                    var payload = new byte[checked(prefix + 12 + ((relativePath.Length + 3) & ~3))];
                    Buffer.BlockCopy(raw.Bytes, row.Start, payload, 0, prefix - 4);
                    // This legacy streamed layout supplies a GPU image without a safe CPU pixel view.
                    payload[readableAt - row.Start] = 0;
                    PreparedSerializedFile.Put(payload, prefix, streamBytes, 4, file.BigEndian);
                    PreparedSerializedFile.Put(payload, prefix + 4, imageBytes, 4, file.BigEndian);
                    PreparedSerializedFile.Put(payload, prefix + 8, relativePath.Length, 4, file.BigEndian);
                    Buffer.BlockCopy(relativePath, 0, payload, prefix + 12, relativePath.Length);
                    replacements.Add(row.Id, payload);
                    images.Add(new ArraySegment<byte>(raw.Bytes, first, imageBytes));
                    streamBytes = checked(streamBytes + imageBytes);
                }
                if (replacements.Count == 0) continue;
                if (archive.Any(value => value.Name == resourcePath) || members.Any(value => value.Id == resourcePath))
                    throw new InvalidDataException("Texture resource path conflicts with a retained graph member: " + resourcePath + ".");
                raw.Bytes = file.CopyWithEdits(member.Id, new Dictionary<int, bool>(), replacements,
                    limits.MaximumExpandedBytes, new List<OriginalStorageEditRecord>(), new List<OriginalGapPreservationRecord>());
                member.Bytes = (ulong)raw.Bytes.Length;
                var resource = new byte[streamBytes];
                int destination = 0;
                foreach (var image in images)
                {
                    Buffer.BlockCopy(image.Array, image.Offset, resource, destination, image.Count);
                    destination += image.Count;
                }
                archive.Add(new OriginalContentArchive.Member { Name = resourcePath, Bytes = resource });
                members.Add(new OriginalContentLoadPlan.Member
                { Name = resourcePath, Id = resourcePath, Role = member.Role, Bytes = (ulong)resource.Length });
                reads.Add(new OriginalContentPlanData.StreamRead(member.Id, relativeName));
            }
        }
    }
}
