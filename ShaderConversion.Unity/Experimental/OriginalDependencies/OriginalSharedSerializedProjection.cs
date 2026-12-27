using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Retained types and undeclared payloads are copied as raw spans; typed entry points supply explicit payload edits.
    internal static partial class OriginalSharedSerializedProjection
    {
        private sealed class TypeSpan
        { internal int Start, Length, ClassId, Dependencies; internal short ScriptIndex; }
        private sealed class ObjectSpan
        { internal long Id, Offset; internal int Size, Type; }
        private sealed class Layout
        {
            internal bool BigEndian, AllowOpaqueTypeTrees;
            internal int HeaderSize, ObjectOffsetBytes;
            internal int PrefixEnd, DataOffset, ScriptsStart, TailStart, ExternalCount;
            internal TypeSpan[] Types;
            internal ObjectSpan[] Objects;
        }

        internal static byte[] Create(byte[] original, HashSet<long> selected, OriginalGraphPointerOccurrence[] pointers,
            Dictionary<string, OriginalContentLoadPlan.Member> members, OriginalContentPlanLimits limits,
            out OriginalSharedObjectProjection[] lineage)
            => Create(original, selected, pointers, members, limits, null, false, out lineage);

        // A separately verified ContentFile plan supplies the complete cross-member closure
        // and stream receipts. The existing shared-only projection keeps its stricter profile.
        internal static byte[] CreateClosedContent(byte[] original, HashSet<long> selected, OriginalGraphPointerOccurrence[] pointers,
            Dictionary<string, OriginalContentLoadPlan.Member> members, OriginalContentPlanLimits limits,
            Action<long, string, string, ulong, uint> stream, out OriginalSharedObjectProjection[] lineage,
            Dictionary<long, byte[]> componentEdits = null, OriginalContentLoadPlan.Member selectedMember = null)
            => Create(original, selected, pointers, members, limits, stream, true, out lineage, componentEdits, selectedMember);

        internal sealed class NativeObjectAddition
        {
            internal long SourceId, AddedId;
            internal byte[] Payload;
        }
        // The Shader entry point retains its class48 proof; resource inputs use their own typed entry point.
        internal static byte[] AppendVerifiedShader(byte[] original, long sourceShader, long addedId, byte[] payload,
            OriginalContentPlanLimits limits)
        {
            var before = ReadLayout(original, limits, true, allowLegacyObjectAppend: true);
            var owner = before.Objects.SingleOrDefault(item => item.Id == sourceShader);
            Require(owner != null && before.Types[owner.Type].ClassId == 48 && addedId != 0
                && before.Objects.All(item => item.Id != addedId) && payload != null && payload.Length > 0,
                "Selected ContentFile shadow addition lacks its retained Shader type or unused private identity.");
            return RewriteNativeObjects(original, before,
                new[] { new NativeObjectAddition { SourceId = sourceShader, AddedId = addedId, Payload = payload } },
                new Dictionary<long, byte[]>(), limits);
        }
        // Batch the same class48 append proof so final graph publication replays each changed member once.
        internal static byte[] AppendVerifiedShaders(byte[] original, IReadOnlyList<NativeObjectAddition> additions,
            OriginalContentPlanLimits limits)
        {
            if (additions == null || additions.Count == 0) throw new ArgumentException("Supply at least one typed private Shader addition.", nameof(additions));
            var before = ReadLayout(original, limits, true, allowLegacyObjectAppend: true);
            var objects = before.Objects.ToDictionary(item => item.Id);
            var ids = new HashSet<long>();
            foreach (var addition in additions)
                Require(addition != null && objects.TryGetValue(addition.SourceId, out var source)
                    && before.Types[source.Type].ClassId == 48 && addition.AddedId != 0 && !objects.ContainsKey(addition.AddedId)
                    && ids.Add(addition.AddedId) && addition.Payload != null && addition.Payload.Length != 0,
                    "A typed Shader addition lacks its retained class48 type, unique private identity or complete payload.");
            return RewriteNativeObjects(original, before, additions, new Dictionary<long, byte[]>(), limits);
        }

        internal static byte[] ProjectVerifiedShapeTextures(byte[] original, IReadOnlyList<NativeObjectAddition> additions,
            IReadOnlyDictionary<long, byte[]> particlePayloads, OriginalContentPlanLimits limits, CancellationToken token = default)
        {
            Require(original != null && original.Length >= 20, "Particle texture serialized header is truncated.");
            long version = Get(original, 8, 4, true);
            if (version < 17 || version > 22)
                throw new NotSupportedException("Particle texture additions require serialized format17 through22.");
            var before = ReadLayout(original, limits, true, allowLegacyObjectAppend: true, allowOpaqueTypeTrees: true);
            Require(additions != null && additions.Count != 0 && particlePayloads != null && particlePayloads.Count != 0,
                "A particle texture projection requires its exact added Texture2D and particle pointer payloads.");
            if (!before.Objects.Select(item => item.Id).SequenceEqual(before.Objects.Select(item => item.Id).OrderBy(id => id))
                || before.Objects.Length + (long)additions.Count > limits.MaximumObjectsPerMember)
                throw new NotSupportedException("Particle texture additions require native signed-PathID ordering within the existing object budget.");
            var sourceFile = new AssetsFile();
            try
            {
                sourceFile.Read(new MemoryStream(original, false));
                foreach (var addition in additions)
                {
                    token.ThrowIfCancellationRequested();
                    var source = before.Objects.SingleOrDefault(item => item.Id == addition.SourceId);
                    Require(source != null && before.Types[source.Type].ClassId == 28 && addition.AddedId != 0
                        && before.Objects.All(item => item.Id != addition.AddedId) && addition.Payload != null && addition.Payload.Length > 0,
                        "A particle texture addition must retain one authentic class28 type and its verified inline payload.");
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(sourceFile.Metadata.TypeTreeTypes[source.Type]);
                    var sourcePayload = new byte[source.Size];
                    Buffer.BlockCopy(original, checked(before.DataOffset + (int)source.Offset), sourcePayload, 0, source.Size);
                    OriginalInlineShapeTextureProjection.Validate(template, sourcePayload, addition.Payload,
                        before.BigEndian, limits.MaximumExpandedBytes, token);
                }
            }
            finally { sourceFile.Reader?.Dispose(); }
            foreach (var pair in particlePayloads)
            {
                var source = before.Objects.SingleOrDefault(item => item.Id == pair.Key);
                Require(source != null && before.Types[source.Type].ClassId == 198 && pair.Value != null
                    && pair.Value.Length == source.Size,
                    "Only complete same-size native ParticleSystem pointer projections may replace original payloads.");
            }
            return RewriteNativeObjects(original, before, additions, particlePayloads, limits, optionalResourceBudget: true);
        }
        private static byte[] RewriteNativeObjects(byte[] original, Layout before, IReadOnlyList<NativeObjectAddition> additions,
            IReadOnlyDictionary<long, byte[]> replacements, OriginalContentPlanLimits limits, bool optionalResourceBudget = false)
        {
            Require(before.Objects.Select(item => item.Id).SequenceEqual(before.Objects.Select(item => item.Id).OrderBy(id => id)),
                "Private native additions require the native signed-PathID object-table order.");
            var addedPayloads = additions.ToDictionary(item => item.AddedId, item => item.Payload);
            Require(before.Objects.Length + (long)additions.Count <= limits.MaximumObjectsPerMember,
                "Private native additions exceed the existing member object budget.");
            var objects = before.Objects.Concat(additions.Select(item => new ObjectSpan { Id = item.AddedId,
                Type = before.Objects.Single(source => source.Id == item.SourceId).Type, Size = item.Payload.Length }))
                .OrderBy(item => item.Id).ToArray();
            var offsets = new long[objects.Length];
            long dataLength = 0;
            for (int index = 0; index < objects.Length; index++)
            {
                offsets[index] = (dataLength + 7) & ~7L;
                dataLength = checked(offsets[index] + objects[index].Size);
            }
            OriginalPreviewArchiveWriter.Budget(dataLength <= limits.MaximumExpandedBytes,
                "Projection output exceeds its byte budget.", optionalResourceBudget);
            byte[] metadata;
            using (var output = new OriginalPreviewBoundedStream(32 * 1024 * 1024, optionalResourceBudget))
            {
                output.Write(original, before.HeaderSize, before.PrefixEnd - before.HeaderSize);
                Number(output, before.Types.Length, 4, before.BigEndian);
                foreach (var type in before.Types) output.Write(original, type.Start, type.Length);
                Number(output, objects.Length, 4, before.BigEndian);
                for (int index = 0; index < objects.Length; index++)
                {
                    var item = objects[index];
                    Align(output, 4); Number(output, item.Id, 8, before.BigEndian); Number(output, offsets[index], before.ObjectOffsetBytes, before.BigEndian);
                    Number(output, item.Size, 4, before.BigEndian); Number(output, item.Type, 4, before.BigEndian);
                }
                output.Write(original, before.ScriptsStart, before.TailStart - before.ScriptsStart);
                output.Write(original, before.TailStart, checked(before.HeaderSize + MetadataSize(original) - before.TailStart));
                metadata = output.ToArray();
            }
            int dataOffset = checked((before.HeaderSize + metadata.Length + 15) & ~15);
            long resultLength = dataOffset + dataLength;
            OriginalPreviewArchiveWriter.Budget(resultLength <= limits.MaximumExpandedBytes,
                "Projection output exceeds its byte budget.", optionalResourceBudget);
            var result = new byte[checked((int)resultLength)];
            Buffer.BlockCopy(original, 0, result, 0, before.HeaderSize);
            Buffer.BlockCopy(metadata, 0, result, before.HeaderSize, metadata.Length);
            for (int index = 0; index < objects.Length; index++)
            {
                var item = objects[index];
                int destination = checked(dataOffset + (int)offsets[index]);
                if (addedPayloads.TryGetValue(item.Id, out var addedPayload))
                    Buffer.BlockCopy(addedPayload, 0, result, destination, item.Size);
                else if (replacements.TryGetValue(item.Id, out var replacement))
                    Buffer.BlockCopy(replacement, 0, result, destination, item.Size);
                else Buffer.BlockCopy(original, checked(before.DataOffset + (int)item.Offset), result, destination, item.Size);
            }
            if (before.HeaderSize == 48)
            {
                Put(result, 20, metadata.Length, 4, true); Put(result, 24, result.Length, 8, true); Put(result, 32, dataOffset, 8, true);
            }
            else
            {
                Put(result, 0, metadata.Length, 4, true); Put(result, 4, result.Length, 4, true); Put(result, 12, dataOffset, 4, true);
            }
            var after = ReadLayout(result, limits, true, allowLegacyObjectAppend: true, allowOpaqueTypeTrees: before.AllowOpaqueTypeTrees);
            VerifyNativeAppendLayout(original, before);
            VerifyNativeAppendLayout(result, after);
            Require(before.BigEndian == after.BigEndian && before.Types.Length == after.Types.Length && after.Objects.Length == objects.Length
                && before.HeaderSize == after.HeaderSize && before.ObjectOffsetBytes == after.ObjectOffsetBytes
                && before.PrefixEnd == after.PrefixEnd && Equal(original, before.HeaderSize, result, after.HeaderSize, before.PrefixEnd - before.HeaderSize)
                && before.TailStart - before.ScriptsStart == after.TailStart - after.ScriptsStart
                && Equal(original, before.ScriptsStart, result, after.ScriptsStart, before.TailStart - before.ScriptsStart)
                && before.HeaderSize + MetadataSize(original) - before.TailStart == after.HeaderSize + MetadataSize(result) - after.TailStart
                && Equal(original, before.TailStart, result, after.TailStart, checked(before.HeaderSize + MetadataSize(original) - before.TailStart)),
                "Selected ContentFile shadow addition changes unrelated member metadata.");
            for (int index = 0; index < before.HeaderSize; index++)
                if (before.HeaderSize == 48 ? index < 20 || index >= 40 : index >= 8 && index < 12 || index >= 16)
                    Require(original[index] == result[index], "Selected shadow addition changes an unrelated serialized header.");
            for (int index = 0; index < before.Types.Length; index++)
                Require(before.Types[index].Length == after.Types[index].Length
                    && Equal(original, before.Types[index].Start, result, after.Types[index].Start, before.Types[index].Length),
                    "Selected ContentFile shadow addition changes an existing type record.");
            var retained = after.Objects.Where(item => !addedPayloads.ContainsKey(item.Id)).ToArray();
            Require(after.Objects.Select(item => item.Id).SequenceEqual(after.Objects.Select(item => item.Id).OrderBy(id => id)),
                "Private Shader addition lost native signed-PathID object-table order.");
            for (int index = 0; index < before.Objects.Length; index++)
            {
                var left = before.Objects[index]; var right = retained[index];
                bool replaced = replacements.TryGetValue(left.Id, out var replacement);
                Require(left.Id == right.Id && left.Type == right.Type && left.Size == right.Size
                    && (replaced ? Equal(replacement, 0, result, checked(after.DataOffset + (int)right.Offset), replacement.Length)
                        : Equal(original, checked(before.DataOffset + (int)left.Offset), result, checked(after.DataOffset + (int)right.Offset), left.Size)),
                    "Private native additions changed an object outside the exact declared payload projection.");
            }
            foreach (var addition in additions)
            {
                var owner = before.Objects.Single(item => item.Id == addition.SourceId);
                var added = after.Objects.Single(item => item.Id == addition.AddedId);
                Require(added.Type == owner.Type && added.Size == addition.Payload.Length
                    && Equal(addition.Payload, 0, result, checked(after.DataOffset + (int)added.Offset), addition.Payload.Length),
                    "Private native addition lost its exact declared type or payload.");
            }
            return result;
        }

        private static void VerifyNativeAppendLayout(byte[] bytes, Layout layout)
        {
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(bytes, false));
                Require(file.Header.Version == Get(bytes, 8, 4, true) && file.Header.FileSize == bytes.Length
                    && file.Header.DataOffset == layout.DataOffset && file.Header.Endianness == layout.BigEndian
                    && file.Metadata.TypeTreeEnabled && file.Metadata.TypeTreeTypes.Count == layout.Types.Length
                    && file.Metadata.Externals.Count == layout.ExternalCount && file.AssetInfos.Count == layout.Objects.Length,
                    "Private Shader append wire layout disagrees with the independent serialized reader.");
                for (int index = 0; index < layout.Types.Length; index++)
                {
                    var type = file.Metadata.TypeTreeTypes[index];
                    Require(type.TypeId == layout.Types[index].ClassId && unchecked((short)type.ScriptTypeIndex) == layout.Types[index].ScriptIndex
                        && (type.TypeDependencies?.Length ?? 0) == layout.Types[index].Dependencies,
                        "Private Shader append type layout disagrees with the independent serialized reader.");
                }
                for (int index = 0; index < layout.Objects.Length; index++)
                {
                    var expected = layout.Objects[index]; var actual = file.AssetInfos[index];
                    Require(actual.PathId == expected.Id && actual.TypeIdOrIndex == expected.Type
                        && actual.ByteOffset == expected.Offset && actual.ByteSize == expected.Size
                        && actual.GetTypeId(file) == layout.Types[expected.Type].ClassId,
                        "Private Shader append object layout disagrees with the independent serialized reader.");
                }
            }
            finally { file.Reader?.Dispose(); }
        }

        private static byte[] Create(byte[] original, HashSet<long> selected, OriginalGraphPointerOccurrence[] pointers,
            Dictionary<string, OriginalContentLoadPlan.Member> members, OriginalContentPlanLimits limits,
            Action<long, string, string, ulong, uint> stream, bool closedContent, out OriginalSharedObjectProjection[] lineage,
            Dictionary<long, byte[]> componentEdits = null, OriginalContentLoadPlan.Member selectedMember = null)
        {
            var source = ReadLayout(original, limits, closedContent);
            var kept = source.Objects.Where(o => selected.Contains(o.Id)).ToArray();
            Require(kept.Length == selected.Count, "Projection selection contains a missing or duplicate object identity.");
            var typeIndices = kept.Select(o => o.Type).Distinct().OrderBy(i => i).ToArray();
            foreach (int i in typeIndices)
                if (source.Types[i].ScriptIndex != -1 || source.Types[i].Dependencies != 0)
                    throw new NotSupportedException("A required shared type uses script indices or type dependencies that cannot be projected without metadata rewriting.");
            var remap = typeIndices.Select((type, index) => (type, index)).ToDictionary(p => p.type, p => p.index);
            byte[] data;
            var offsets = new Dictionary<long, long>();
            using (var payloads = new OriginalPreviewBoundedStream(limits.MaximumExpandedBytes))
            {
                foreach (var obj in kept)
                {
                    Align(payloads, 8); offsets.Add(obj.Id, payloads.Position);
                    if (componentEdits != null && componentEdits.TryGetValue(obj.Id, out var edited))
                    {
                        Require(source.Types[obj.Type].ClassId == 1 && edited.Length < obj.Size, "Only GameObject component removals are allowed.");
                        payloads.Write(edited, 0, edited.Length);
                    }
                    else payloads.Write(original, checked(source.DataOffset + (int)obj.Offset), obj.Size);
                }
                data = payloads.ToArray();
            }
            byte[] metadata;
            using (var output = new OriginalPreviewBoundedStream(32 * 1024 * 1024))
            {
                output.Write(original, 48, source.PrefixEnd - 48);
                Number(output, typeIndices.Length, 4, source.BigEndian);
                foreach (int index in typeIndices) output.Write(original, source.Types[index].Start, source.Types[index].Length);
                Number(output, kept.Length, 4, source.BigEndian);
                foreach (var obj in kept)
                {
                    // Metadata alignment is relative to the serialized file; its 48-byte header is aligned.
                    Align(output, 4); Number(output, obj.Id, 8, source.BigEndian); Number(output, offsets[obj.Id], 8, source.BigEndian);
                    int size = componentEdits != null && componentEdits.TryGetValue(obj.Id, out var edited) ? edited.Length : obj.Size;
                    Number(output, size, 4, source.BigEndian); Number(output, remap[obj.Type], 4, source.BigEndian);
                }
                Number(output, 0, 4, source.BigEndian); // No retained type refers to the omitted script-index table.
                output.Write(original, source.TailStart, checked(48 + MetadataSize(original) - source.TailStart));
                metadata = output.ToArray();
            }
            int dataOffset = checked((48 + metadata.Length + 15) & ~15);
            byte[] result;
            using (var output = new OriginalPreviewBoundedStream(limits.MaximumExpandedBytes))
            {
                output.Write(original, 0, 48); output.Write(metadata, 0, metadata.Length); Align(output, 16);
                output.Write(data, 0, data.Length); result = output.ToArray();
            }
            Put(result, 20, metadata.Length, 4, true); Put(result, 24, result.Length, 8, true); Put(result, 32, dataOffset, 8, true);
            Verify(original, result, source, kept, remap, pointers, members, limits, stream, closedContent, componentEdits, selectedMember);
            lineage = kept.Select(o => new OriginalSharedObjectProjection(o.Id, source.Types[o.Type].ClassId,
                componentEdits != null && componentEdits.TryGetValue(o.Id, out var edited) ? OriginalContentLoadPlan.Hash(edited)
                    : OriginalContentLoadPlan.Hash(original, checked(source.DataOffset + (int)o.Offset), o.Size),
                OriginalContentLoadPlan.Hash(original, source.Types[o.Type].Start, source.Types[o.Type].Length), o.Type, remap[o.Type])).ToArray();
            return result;
        }

        private static void Verify(byte[] original, byte[] projected, Layout before, ObjectSpan[] kept, Dictionary<int, int> remap,
            OriginalGraphPointerOccurrence[] pointers, Dictionary<string, OriginalContentLoadPlan.Member> members, OriginalContentPlanLimits limits,
            Action<long, string, string, ulong, uint> stream, bool closedContent, Dictionary<long, byte[]> componentEdits,
            OriginalContentLoadPlan.Member selectedMember)
        {
            var after = ReadLayout(projected, limits, closedContent);
            Require(before.BigEndian == after.BigEndian && Equal(original, 48, projected, 48, before.PrefixEnd - 48) &&
                before.PrefixEnd == after.PrefixEnd && before.Types.Length >= after.Types.Length && after.Objects.Length == kept.Length,
                "Projected authoring metadata or object membership changed unexpectedly.");
            for (int i = 0; i < 48; i++)
                if (i < 20 || i >= 40) Require(original[i] == projected[i], "Projection changed an unrelated serialized header field.");
            Require(Equal(original, before.TailStart, projected, after.TailStart, checked(48 + MetadataSize(original) - before.TailStart)) &&
                48 + MetadataSize(original) - before.TailStart == 48 + MetadataSize(projected) - after.TailStart,
                "Projection changed external/reference/user metadata.");
            foreach (var pair in remap)
            {
                var a = before.Types[pair.Key]; var b = after.Types[pair.Value];
                Require(a.Length == b.Length && Equal(original, a.Start, projected, b.Start, a.Length), "Projection changed a retained embedded type record.");
            }
            int nextPointer = 0;
            var projectedObjects = after.Objects.ToDictionary(o => o.Id, o => after.Types[o.Type].ClassId);
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(projected, false));
                Require(file.Header.Version == 22 && file.Header.FileSize == projected.Length && file.Header.DataOffset == after.DataOffset &&
                    file.Header.Endianness == after.BigEndian && file.Metadata.TypeTreeEnabled && file.Metadata.ScriptTypes.Count == 0 &&
                    file.Metadata.Externals.Count == before.ExternalCount && file.Metadata.RefTypes.Count == 0 && file.AssetInfos.Count == kept.Length &&
                    file.Metadata.TypeTreeTypes.Count == remap.Count, "Projected wire and embedded reader interpretations disagree.");
                for (int i = 0; i < kept.Length; i++)
                {
                    var a = kept[i]; var b = after.Objects[i]; var native = file.AssetInfos[i];
                    byte[] edit = null;
                    componentEdits?.TryGetValue(a.Id, out edit);
                    Require(a.Id == b.Id && b.Type == remap[a.Type] && (edit?.Length ?? a.Size) == b.Size && native.PathId == b.Id && native.TypeIdOrIndex == b.Type &&
                        native.ByteOffset == b.Offset && native.ByteSize == b.Size && native.GetTypeId(file) == before.Types[a.Type].ClassId &&
                        Equal(edit ?? original, edit == null ? checked(before.DataOffset + (int)a.Offset) : 0, projected, checked(after.DataOffset + (int)b.Offset), b.Size),
                        "Projection changed retained object order, identity, class or payload.");
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[b.Type]);
                    OriginalContentStreamReader.Scan(projected, checked(after.DataOffset + (int)b.Offset), b.Size, after.BigEndian,
                        template, native.GetTypeId(file), limits.MaximumFieldsPerObject, (field, path, offset, size) => {
                            if (!closedContent || stream == null) throw new NotSupportedException("Projected shared resource streams remain unsupported.");
                            stream(b.Id, field, path, offset, size);
                        }, (field, type, fileId, pathId) => {
                            if (pathId == 0) return;
                            Require(nextPointer < pointers.Length, "Projected shared pointer has no full graph receipt.");
                            var expected = pointers[nextPointer++];
                            Require(expected.OwnerPathId == b.Id && expected.OwnerClassId == native.GetTypeId(file) &&
                                expected.Field == field && expected.LiteralTargetType == type && expected.FileId == fileId && expected.PathId == pathId &&
                                fileId >= 0 && fileId <= after.ExternalCount &&
                                (fileId != 0 && closedContent || expected.SourceMemberId == expected.TargetMemberId &&
                                    projectedObjects.TryGetValue(pathId, out int targetClass) && targetClass == expected.TargetClassId) &&
                                members[expected.TargetMemberId].Objects[pathId] == expected.TargetClassId,
                                "Projected pointer differs from its receipt or reaches an omitted shared object.");
                        }, fieldSpan: selectedMember != null && native.GetTypeId(file) == 74 && template.Type == "AnimationClip"
                            ? ObserveActivity(selectedMember, b.Id, projected, after.BigEndian) : null);
                }
                Require(nextPointer == pointers.Length, "Projected shared pointer receipt coverage is incomplete.");
            }
            finally { file.Reader?.Dispose(); }
        }

        // Observe only the typed GenericBinding record during the existing pointer walk.
        // Unrelated curves need no interpretation and cannot grant a native animation role.
        private static readonly uint ActiveProperty = AnimatorTransformProofBuilder.AnimationPathHash("m_IsActive");
        private static Action<string, AssetTypeTemplateField, int, int> ObserveActivity(
            OriginalContentLoadPlan.Member member, long clip, byte[] bytes, bool bigEndian)
        {
            const string prefix = "/m_ClipBindingConstant/genericBindings/Array/";
            var cursor = new WireCursor(bytes, 0, bytes.Length, bigEndian);
            return (path, type, start, end) =>
            {
                if (type.Type != "GenericBinding" || !path.StartsWith(prefix, StringComparison.Ordinal)
                    || path.Length == prefix.Length || path.IndexOf('/', prefix.Length) >= 0) return;
                var fields = type.Children;
                if (fields.Count < 6 || fields.Count > 7 || end - start < 26
                    || fields[0].Name != "path" || fields[0].ValueType != AssetValueType.UInt32
                    || fields[1].Name != "attribute" || fields[1].ValueType != AssetValueType.UInt32
                    || fields[2].Name != "script" || fields[2].Type != "PPtr<Object>"
                    || fields[3].Name != "typeID" || fields[3].ValueType != AssetValueType.Int32
                    || fields[4].Name != "customType" || fields[4].ValueType != AssetValueType.UInt8
                    || fields[5].Name != "isPPtrCurve" || fields[5].ValueType != AssetValueType.UInt8
                    || fields.Count == 7 && (fields[6].Name != "isIntCurve" || fields[6].ValueType != AssetValueType.UInt8)) return;
                for (int i = 0; i < fields.Count; i++)
                    if (fields[i].IsArray || i < fields.Count - 1 && fields[i].IsAligned) return;
                if (fields[2].Children[0].IsAligned || fields[2].Children[1].IsAligned || end - start < 20 + fields.Count) return;
                cursor.Position = start;
                uint hash = cursor.U32();
                if (hash == 0 || cursor.U32() != ActiveProperty || cursor.I32() != 0 || cursor.I64() != 0
                    || cursor.I32() != 1 || cursor.Byte() != 0 || cursor.Byte() != 0 || fields.Count == 7 && cursor.Byte() != 0) return;
                (member.ActivationBindings ??= new List<(long, uint)>()).Add((clip, hash));
            };
        }

        private static Layout ReadLayout(byte[] bytes, OriginalContentPlanLimits limits, bool closedContent = false,
            bool allowLegacyObjectAppend = false, bool allowOpaqueTypeTrees = false)
        {
            if (!allowLegacyObjectAppend)
                Require(bytes.Length >= 48 && Get(bytes, 8, 4, true) == 22 && Get(bytes, 24, 8, true) == bytes.Length && bytes[16] <= 1,
                    "Projection requires a complete genuine serialized format22 file.");
            Require(bytes.Length >= 20, "Projection serialized header is truncated.");
            int version = checked((int)Get(bytes, 8, 4, true));
            bool extended = version == 22;
            int headerSize = extended ? 48 : 20, objectOffsetBytes = extended ? 8 : 4;
            Require(bytes.Length >= headerSize && (extended || allowLegacyObjectAppend && version >= 17 && version <= 21)
                && Get(bytes, extended ? 24 : 4, extended ? 8 : 4, true) == bytes.Length && bytes[16] <= 1,
                "Projection requires a complete genuine serialized format22 file, or format17 through21 for a verified native object append.");
            int metadataSize = MetadataSize(bytes), dataOffset = checked((int)Get(bytes, extended ? 32 : 12, objectOffsetBytes, true));
            Require(metadataSize <= 32 * 1024 * 1024 && metadataSize <= bytes.Length - headerSize && dataOffset >= headerSize + metadataSize && dataOffset <= bytes.Length,
                "Projection metadata/data ranges are outside the verified serialized file.");
            var c = new Cursor(bytes, headerSize, checked(headerSize + metadataSize), bytes[16] != 0);
            c.Text(); c.Skip(4); Require(c.Number(1) == 1, "Projection requires authentic embedded trees.");
            var result = new Layout { PrefixEnd = c.At, DataOffset = dataOffset, BigEndian = c.BigEndian,
                HeaderSize = headerSize, ObjectOffsetBytes = objectOffsetBytes, AllowOpaqueTypeTrees = allowOpaqueTypeTrees };
            int types = c.Count(1024, 25); result.Types = new TypeSpan[types];
            for (int i = 0; i < types; i++)
            {
                var type = new TypeSpan { Start = c.At, ClassId = unchecked((int)c.Number(4)) };
                Require(c.Number(1) <= 1, "Invalid projected stripped-type flag."); type.ScriptIndex = unchecked((short)c.Number(2));
                if (type.ClassId == 114) c.Skip(16);
                int nodeBytes = version >= 18 ? 32 : 24;
                c.Skip(16); int nodes = c.Count(65536, nodeBytes), strings = checked((int)c.Number(4));
                Require((nodes > 0 || allowOpaqueTypeTrees && nodes == 0) && strings >= 0 && strings <= c.End - c.At - (long)nodes * nodeBytes,
                    "Invalid projected embedded tree bounds.");
                c.Skip(checked(nodes * nodeBytes + strings));
                if (version >= 21)
                {
                    type.Dependencies = c.Count(65536, 4); c.Skip(checked(type.Dependencies * 4));
                }
                type.Length = c.At - type.Start; result.Types[i] = type;
            }
            int objects = c.Count(limits.MaximumObjectsPerMember, 16 + objectOffsetBytes); result.Objects = new ObjectSpan[objects];
            var ids = new HashSet<long>(); var ranges = new List<(long start, long end)>();
            for (int i = 0; i < objects; i++)
            {
                c.Align(4); var obj = new ObjectSpan { Id = unchecked((long)c.Number(8)), Offset = checked((long)c.Number(objectOffsetBytes)),
                    Size = checked((int)c.Number(4)), Type = checked((int)c.Number(4)) };
                Require(obj.Id != 0 && ids.Add(obj.Id) && obj.Type < types && obj.Offset <= bytes.Length - dataOffset &&
                    obj.Size <= bytes.Length - dataOffset - obj.Offset, "Projection contains invalid object identity/type/payload bounds.");
                ranges.Add((obj.Offset, checked(obj.Offset + obj.Size))); result.Objects[i] = obj;
            }
            long end = 0;
            foreach (var range in ranges.OrderBy(r => r.start)) { Require(range.start >= end, "Projection has overlapping object payloads."); end = range.end; }
            result.ScriptsStart = c.At;
            int scripts = c.Count(limits.MaximumObjectsPerMember, 12);
            for (int i = 0; i < scripts; i++) { c.Skip(4); c.Align(4); c.Skip(8); }
            result.TailStart = c.At;
            result.ExternalCount = c.Count(limits.MaximumMembers, 22);
            if (!closedContent && result.ExternalCount != 0)
                throw new NotSupportedException("Projection of shared external tables is unsupported.");
            for (int i = 0; i < result.ExternalCount; i++) { c.Text(); c.Skip(20); c.Text(); }
            if (version >= 20 && c.Number(4) != 0) throw new NotSupportedException("Projection of reference-type metadata is unsupported.");
            c.Text(); Require(c.At == c.End, "Projection refuses unaccounted serialized metadata.");
            return result;
        }

        private static int MetadataSize(byte[] bytes) => checked((int)Get(bytes, Get(bytes, 8, 4, true) == 22 ? 20 : 0, 4, true));
        private static bool Equal(byte[] a, int aAt, byte[] b, int bAt, int count)
            => count >= 0 && aAt >= 0 && bAt >= 0 && aAt <= a.Length - count && bAt <= b.Length - count
                && a.AsSpan(aAt, count).SequenceEqual(b.AsSpan(bAt, count));
        internal static void Number(Stream stream, long value, int width, bool bigEndian)
        { var data = new byte[width]; Put(data, 0, value, width, bigEndian); stream.Write(data, 0, width); }
        private static void Put(byte[] bytes, int at, long value, int width, bool bigEndian)
        { for (int i = 0; i < width; i++) bytes[at + (bigEndian ? width - 1 - i : i)] = (byte)((ulong)value >> (i * 8)); }
        private static long Get(byte[] bytes, int at, int width, bool bigEndian)
        { Require(at >= 0 && at <= bytes.Length - width, "Truncated projection metadata."); ulong value = 0;
            for (int i = 0; i < width; i++) value |= (ulong)bytes[at + (bigEndian ? width - 1 - i : i)] << (i * 8); return unchecked((long)value); }
        private static void Align(Stream stream, int alignment) { while ((stream.Position & (alignment - 1)) != 0) stream.WriteByte(0); }
        private static void Require(bool condition, string message) => OriginalContentArchive.Require(condition, message);

        private sealed class Cursor
        {
            private readonly byte[] bytes;
            internal readonly int End;
            internal readonly bool BigEndian;
            internal int At;
            internal Cursor(byte[] bytes, int at, int end, bool bigEndian) { this.bytes = bytes; At = at; End = end; BigEndian = bigEndian; }
            internal ulong Number(int width) { Require(At <= End - width, "Truncated projection metadata field."); long value = Get(bytes, At, width, BigEndian); At += width; return unchecked((ulong)value); }
            internal void Skip(int length) { Require(length >= 0 && At <= End - length, "Truncated projection metadata span."); At += length; }
            internal int Count(int maximum, int minimum) { int count = checked((int)Number(4)); Require(count <= maximum && count <= (End - At) / minimum, "Projection metadata count exceeds bounds."); return count; }
            internal void Align(int alignment) => Skip((-At) & (alignment - 1));
            internal void Text() { int start = At; while (At < End && At - start <= 4096 && bytes[At] != 0) At++;
                Require(At < End && At - start <= 4096, "Invalid projection metadata string."); At++; }
        }
    }
}
