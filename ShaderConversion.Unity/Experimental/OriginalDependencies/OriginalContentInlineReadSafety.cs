using System;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    // Temporary boundary for the witnessed Windows6000.3.19f1 ContentFile reader, whose default
    // pool allocates sixteen 2MiB pages. This refuses the demonstrated legacy typed-array span;
    // it neither rewrites clips nor certifies remaining cache occupancy and parent read lifetimes.
    internal static class OriginalContentInlineReadSafety
    {
        private const int PageBytes = 2 * 1024 * 1024, MaximumPages = 16;
        private const string ArrayPath = "/m_MuscleClip/m_Clip/data/m_StreamedClip/data/Array";

        internal static void Validate(OriginalContentPlanData plan, bool sharedDependenciesOnly)
        {
            var loaded = plan.Files.Where(file => !sharedDependenciesOnly || file.Role == OriginalArchiveRole.SharedOriginal).ToArray();
            if (!loaded.Any(file => file.Objects.Values.Contains(74))) return;
            string blocked = null;
            try
            {
                foreach (var role in new[] { OriginalArchiveRole.SharedOriginal, OriginalArchiveRole.Consumer })
                {
                    var clips = loaded.Where(file => file.Role == role && file.Objects.Values.Contains(74)).ToArray();
                    if (clips.Length == 0) continue;
                    var expected = plan.Members.Where(member => member.Role == role).ToArray();
                    byte[] bytes = role == OriginalArchiveRole.Consumer ? plan.ConsumerBytes : plan.SharedBytes;
                    var members = OriginalContentArchive.Read(bytes, checked((int)expected.Sum(member => checked((long)member.Bytes))), expected.Length);
                    Require(members.Count == expected.Length, "Final native read-span archive membership changed.");
                    for (int index = 0; index < members.Count; index++)
                    {
                        var member = members[index]; var receipt = expected[index];
                        Require(member.Name == receipt.Name && (ulong)member.Bytes.Length == receipt.Bytes &&
                            ((member.Flags & 4) != 0) == receipt.Serialized, "Final native read-span member identity changed.");
                        if (!clips.Contains(receipt)) continue;
                        using (var file = new ReadOnlySerializedFile())
                        {
                            file.Read(new MemoryStream(member.Bytes, false));
                            Require(file.Header.Version == 22 && file.Header.FileSize == member.Bytes.Length && file.Metadata.TypeTreeEnabled,
                                "Native read-span inspection requires the final prepared format22 authentic tree.");
                            Require(file.AssetInfos.Count == receipt.Objects.Count && file.AssetInfos.All(info =>
                                receipt.Objects.TryGetValue(info.PathId, out int type) && type == info.GetTypeId(file)),
                                "Final native read-span object ownership changed.");
                            foreach (var info in file.AssetInfos.Where(info => info.GetTypeId(file) == 74))
                            {
                                var template = new AssetTypeTemplateField();
                                try { template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]); }
                                catch (ArgumentOutOfRangeException error)
                                { throw new InvalidDataException("Final native read-span authentic tree is malformed.", error); }
                                if (template.Type != "AnimationClip" || template.Version != 6) continue;
                                var element = LegacyStreamedElement(template);
                                int offset = checked((int)(file.Header.DataOffset + info.ByteOffset)), size = checked((int)info.ByteSize);
                                // The final plan already applied its caller budgets. This extra walk skips fixed arrays
                                // and adds no smaller field budget that could reject a previously supported plan.
                                OriginalContentStreamReader.Scan(member.Bytes, offset, size, file.Header.Endianness, template,
                                    74, int.MaxValue, (field, path, streamOffset, streamSize) => { }, primitiveArray:
                                    (field, actualElement, first, end, count) =>
                                    {
                                        if (element == null || !ReferenceEquals(actualElement, element) || field != ArrayPath) return;
                                        Require(first >= offset + 4 && end >= first && end <= (long)offset + size &&
                                            (long)end - first == (long)count * 4, "Legacy AnimationClip inline array span is inconsistent.");
                                        // Keep the count header's page: when data starts on a page boundary, that
                                        // header belongs to the preceding page of the same native array read.
                                        long start = first - 4L;
                                        long pages = (end - 1L) / PageBytes - start / PageBytes + 1;
                                        if (pages > MaximumPages && blocked == null)
                                            blocked = role + " member '" + receipt.Name + "', AnimationClip " + info.PathId
                                                + ", field '" + field + "' bytes [" + start + ", " + end + ") spans " + pages
                                                + " cache pages; the witnessed limit is " + MaximumPages + " pages of " + PageBytes + " bytes.";
                                    });
                            }
                        }
                    }
                }
            }
            catch (OverflowException error)
            { throw new InvalidDataException("Final native read-span count or byte range exceeds its authenticated bounds.", error); }
            if (blocked != null)
                throw new NotSupportedException("Native Windows6000.3.19f1 ContentFile legacy inline read is unsupported: " + blocked
                    + " The complete source is retained; no new native lease was acquired. This is a temporary read-span mitigation, not an AnimationClip transformation.");
        }

        private static AssetTypeTemplateField LegacyStreamedElement(AssetTypeTemplateField root)
        {
            var muscle = Child(root, "m_MuscleClip", "ClipMuscleConstant", 3);
            var pointer = Child(muscle, "m_Clip", "OffsetPtr", 1);
            var clip = Child(pointer, "data", "Clip", 1);
            var streamed = Child(clip, "m_StreamedClip", "StreamedClip", 1);
            if (streamed == null) return null;
            var vector = Child(streamed, "data", "vector", 1);
            var array = Child(vector, "Array", "Array", 1);
            var curveCount = Child(streamed, "curveCount", "unsigned int", 1);
            Require(array != null && array.IsArray && array.Children.Count == 2 &&
                array.Children[0].Name == "size" && array.Children[0].ValueType == AssetValueType.Int32 &&
                array.Children[0].Children.Count == 0 && array.Children[1].Name == "data" &&
                array.Children[1].Type == "unsigned int" && array.Children[1].ValueType == AssetValueType.UInt32 &&
                array.Children[1].Children.Count == 0 && !array.Children[1].IsAligned &&
                curveCount != null && curveCount.ValueType == AssetValueType.UInt32 && curveCount.Children.Count == 0,
                "Legacy StreamedClip v1 UInt32 array schema is inconsistent.");
            return array.Children[1];
        }

        private static AssetTypeTemplateField Child(AssetTypeTemplateField parent, string name, string type, int version)
        {
            if (parent == null) return null;
            var matches = parent.Children.Where(child => child.Name == name).ToArray();
            Require(matches.Length <= 1, "Legacy AnimationClip tree has duplicate owned field names.");
            var child = matches.SingleOrDefault();
            return child != null && child.Type == type && child.Version == version ? child : null;
        }

        private static void Require(bool value, string message) => OriginalContentArchive.Require(value, message);
        private sealed class ReadOnlySerializedFile : AssetsFile, IDisposable
        { public void Dispose() => Reader?.Dispose(); }
    }
}
