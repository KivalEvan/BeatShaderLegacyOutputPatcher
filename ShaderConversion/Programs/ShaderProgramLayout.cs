using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // One target table, with platform-local indices. Foreign tables are bounded opaque
    // programs, not DXBC. Every platform retains its own complete original record associations.
    internal sealed class ShaderProgramLayout
    {
        private const int MinimumDeferredTableBytes = 64 * 1024;

        private sealed class Segment
        {
            internal long Platform;
            internal int Offset, Size, DecodedLength;
            internal ProgramEntries Programs;
            internal List<Tuple<string[], string[]>> Keywords;
        }

        private readonly AssetTypeValueField tree;
        private readonly int entrySize;
        private readonly List<Segment> segments;
        private readonly Segment target;
        internal bool IsMixed => segments.Count > 1;
        internal List<byte[]> TargetPrograms => TargetProgramViews.AsArrays();
        internal ProgramEntries TargetProgramViews => target.Programs;
        internal string SourceVersion { get; }

        private ShaderProgramLayout(AssetTypeValueField tree, int entrySize, List<Segment> segments, Segment target, string version)
        { this.tree = tree; this.entrySize = entrySize; this.segments = segments; this.target = target; SourceVersion = version; }

        internal static ShaderProgramLayout Read(AssetTypeValueField tree, int entrySize, string version = null,
            bool converted = false, bool allowEmpty = false, bool preserveOnly = false)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            RequireValid(schema.EntrySize == entrySize, "Program table width differs from the embedded Shader serialization shape");
            var platforms = Items(tree, "platforms").Select(Number).ToArray();
            var offsets = Items(tree, "offsets"); var compressed = Items(tree, "compressedLengths"); var decoded = Items(tree, "decompressedLengths");
            RequireValid(offsets.Count == platforms.Length && compressed.Count == platforms.Length && decoded.Count == platforms.Length,
                "Shader blob platform/segment metadata count mismatch");
            var blobField = Field(Field(tree, "compressedBlob"), "Array");
            Require(blobField.Value?.ValueType == AssetValueType.ByteArray, "Unsupported shader blob field type");
            byte[] blob = blobField.AsByteArray;
            var segments = new List<Segment>(); long total = 0;
            for (int p = 0; p < platforms.Length; p++)
            {
                var starts = entrySize == 8 ? new List<AssetTypeValueField> { offsets[p] } : Array(offsets[p]).Children;
                var sizes = entrySize == 8 ? new List<AssetTypeValueField> { compressed[p] } : Array(compressed[p]).Children;
                var lengths = entrySize == 8 ? new List<AssetTypeValueField> { decoded[p] } : Array(decoded[p]).Children;
                RequireValid(starts.Count == sizes.Count && starts.Count == lengths.Count, "Shader blob segment metadata count mismatch");
                for (int s = 0; s < starts.Count; s++)
                {
                    long at = Number(starts[s]), size = Number(sizes[s]), length = Number(lengths[s]);
                    RequireValid(at >= 0 && size >= 0 && at <= blob.Length && size <= blob.Length - at, "Shader compressed blob range is invalid");
                    RequireValid(length >= 0, "Invalid decompressed shader length");
                    RequireLimit(length <= UnityProgramTable.MaximumDecompressedLength - total, "Invalid shader program table length"); total += length;
                    segments.Add(new Segment { Platform = platforms[p], Offset = (int)at, Size = (int)size, DecodedLength = (int)length });
                }
            }
            bool mixed = platforms.Length > 1;
            if (!mixed) Require(platforms.SequenceEqual(new long[] { 4 }), "Only a D3D11 target shader is supported");
            else Require(!schema.IsPlayer, "Mixed player program/parameter tables require a separate verified association");
            if (mixed)
            {
                RequireValid(platforms.Distinct().Count() == platforms.Length, "Duplicate shader compiler platform");
                var ordered = segments.OrderBy(s => s.Offset).ToArray(); long end = 0;
                foreach (var s in ordered)
                { RequireValid(s.Offset >= end, "Overlapping shader compressed segments"); end = (long)s.Offset + s.Size; }
            }
            Require(segments.Count == platforms.Length && (entrySize == 8 || offsets.All(o => Array(o).Children.Count == 1)),
                "Only a single shader blob segment per platform is supported");
            if (mixed)
            {
                long end = 0;
                foreach (var s in segments.OrderBy(s => s.Offset))
                { Require(s.Offset == end, "Mixed shader compressed segments require contiguous full coverage"); end += s.Size; }
                Require(end == blob.Length, "Mixed shader compressed segments require contiguous full coverage");
            }
            else RequireValid(segments[0].Offset == 0 && segments[0].Size == blob.Length, "Unexpected shader blob trailing data");
            int limit = preserveOnly ? UnityProgramTable.MaximumPreservedProgramCount : InputProgramLimit(version);
            // An executable route can encounter valid serialized absence. Prove
            // that absence from metadata before distinguishing it from corruption.
            bool canDecodeEmpty = allowEmpty || segments.Any(s => s.DecodedLength == 4)
                && ShaderInputValidation.HasNoStoredStageRecords(tree, entrySize);
            foreach (var s in segments)
            {
                RequireValid(s.DecodedLength > 0, "Invalid decompressed shader length");
                s.Programs = UnityProgramTable.DecodeSegment(blob, s.Offset, s.Size, s.DecodedLength, entrySize,
                    converted, canDecodeEmpty, limit);
                Require(allowEmpty || s.Programs.Count != 0,
                    "Programless shader has no stored executable to convert; pass behavior cannot be reconstructed from empty program data");
            }
            Require(platforms.Contains(4), "Shader has no D3D11 target platform");
            if (mixed)
                Require(platforms.All(p => p == 1 || p == 4 || p == 5 || p == 9 || p == 14 || p == 15 || p == 18), "Unqualified mixed shader compiler platform");
            if (mixed)
                foreach (var s in segments.Where(s => s.Platform != 4)) s.Keywords = s.Programs.Select(UnityProgram.ReadOpaqueKeywords).ToList();
            var result = new ShaderProgramLayout(tree, entrySize, segments, segments.Single(s => s.Platform == 4), version);
            if (mixed) result.ValidateRecordTables(converted);
            return result;
        }

        // UnityPy 1.25.3 ShaderCompilerPlatform/ShaderGpuProgramType enums establish
        // these associations. GLES and SPIRV entries can be shared between stages.
        private static long Platform(long type)
        {
            if (type >= 15 && type <= 22) return 4;
            switch (type)
            {
                case 9: case 10: case 11: case 12: return 1; // D3D9 SM2/SM3 VS / PS
                case 5: return 5;  // GLES
                case 4: return 9;  // GLES3
                case 23: case 24: return 14; // Metal VS / FS
                case 6: return 15; // GLCore32
                case 25: return 18; // SPIRV
                default: throw new UnsupportedShaderException("Unqualified mixed shader GPU program type " + type);
            }
        }

        internal bool IsTarget(AssetTypeValueField record) => !IsMixed || Platform(Number(record, "m_GpuProgramType")) == 4;
        internal IEnumerable<AssetTypeValueField> TargetRecords(AssetTypeValueField pass, string stage)
            => Items(Field(pass, stage), "m_SubPrograms").Where(IsTarget);
        internal IEnumerable<long> TargetKeywords(AssetTypeValueField pass)
            => StoredStageNames.SelectMany(stage => TargetRecords(pass, stage)).SelectMany(record =>
                entrySize == 8 ? Items(record, "m_KeywordIndices")
                    : Items(record, "m_GlobalKeywordIndices").Concat(Items(record, "m_LocalKeywordIndices"))).Select(Number);

        private void ValidateRecordTables(bool converted)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            var used = segments.ToDictionary(s => s.Platform, s => new HashSet<long>());
            foreach (var sub in Items(Field(tree, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(sub, "m_Passes"))
            {
                var names = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pair in Items(pass, "m_NameIndices"))
                {
                    long index = Number(pair, "second"); string value = Text(pair, "first");
                    RequireValid(index >= 0 && index <= int.MaxValue && !names.ContainsKey(index) && values.Add(value), "Invalid shader name indices"); names.Add(index, value);
                }
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing shader name index " + index); return name; }
                foreach (var stage in StoredStageNames)
                {
                    var records = Items(Field(pass, stage), "m_SubPrograms");
                    RequireLimit(records.Count <= (converted ? UnityProgramTable.MaximumOutputProgramCount : UnityProgramTable.MaximumInputProgramCount), "Stage variant limit exceeded");
                    foreach (var record in records)
                    {
                        long type = Number(record, "m_GpuProgramType"), platform = Platform(type), index = Number(record, "m_BlobIndex");
                        var s = segments.SingleOrDefault(v => v.Platform == platform);
                        RequireValid(s != null, "GPU program type has no shader compiler platform");
                        RequireValid(index >= 0 && index < s.Programs.Count, "Invalid platform-local subprogram blob index");
                        var bytes = s.Programs[(int)index].Span;
                        RequireValid(bytes.Length >= 8 && schema.SupportsEnvelope(checked((int)UInt32(bytes, 0))) && UInt32(bytes, 4) == type,
                            "Platform-local program metadata/envelope mismatch");
                        if (platform != 4)
                        {
                            var keywords = s.Keywords[(int)index];
                            RequireValid(keywords.Item1.SequenceEqual(Items(record, entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).Select(Name))
                                && keywords.Item2.SequenceEqual(entrySize == 8 ? Enumerable.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(Number).Select(Name)), "Foreign program keyword metadata/envelope mismatch");
                        }
                        used[platform].Add(index);
                    }
                }
            }
            foreach (var s in segments) RequireValid(used[s.Platform].Count == s.Programs.Count, "Unreferenced platform-local original program indices");
        }

        private static uint UInt32(ReadOnlySpan<byte> bytes, int at) => (uint)(bytes[at] | bytes[at + 1] << 8 | bytes[at + 2] << 16 | bytes[at + 3] << 24);
        internal static bool HasNoStageRecords(AssetTypeValueField pass)
        {
            foreach (string stage in StageNames)
                if (!pass[stage].IsDummy && Items(pass[stage], "m_SubPrograms").Count != 0) return false;
            return true;
        }

        private IEnumerable<string> StoredStageNames => entrySize == 8 ? StageNames.Take(5) : StageNames;
        private static readonly string[] StageNames = { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" };
        private static int InputProgramLimit(string version)
            => version == "2019.4.11f1" || version == "2019.4.28f1"
                ? UnityProgramTable.Maximum2019_4InputProgramCount : UnityProgramTable.MaximumInputProgramCount;

        // The replay tree is private and its program table is never serialized.
        // Mixed layouts still use the serialized path for foreign segment validation.
        internal void RestoreReplayPrograms(List<byte[]> programs)
        {
            UnityProgramTable.Measure(programs, entrySize);
            RequireLimit(programs.Count <= InputProgramLimit(SourceVersion), "Shader input program count exceeds converter budget");
            target.Programs = new ProgramEntries(programs);
        }

        internal int ValidateReplacementSize(IReadOnlyList<ReadOnlyMemory<byte>> programs)
        {
            int decodedLength = UnityProgramTable.MeasureViews(programs, entrySize);
            long total = segments.Sum(s => (long)s.DecodedLength) - target.DecodedLength + decodedLength;
            RequireLimit(total <= UnityProgramTable.MaximumDecompressedLength, "Invalid shader program table length");
            return decodedLength;
        }

        internal void Write(IReadOnlyList<byte[]> programs) => WriteViews(new ProgramEntries(programs));

        internal void WriteViews(IReadOnlyList<ReadOnlyMemory<byte>> programs)
        {
            ValidateReplacementSize(programs);
            WriteEncoded(UnityProgramTable.CompressOwned(BuildUncompressed(programs), ShaderProgramCompressionCache.Current));
        }

        // Only standalone structural conversion can hold a private tree with
        // pending storage. Other callers read or verify its serialized bytes.
        internal bool TryDeferWrite(IReadOnlyList<ReadOnlyMemory<byte>> programs, bool deferProgramTable)
            => deferProgramTable && !IsMixed && ValidateReplacementSize(programs) >= MinimumDeferredTableBytes;

        internal byte[] BuildUncompressed(IReadOnlyList<ReadOnlyMemory<byte>> programs) => UnityProgramTable.BuildUncompressedViews(programs, entrySize);

        internal void WriteEncoded(ProgramBlob replacement)
        {
            var field = Field(Field(tree, "compressedBlob"), "Array"); var original = field.AsByteArray;
            if (!IsMixed) field.AsByteArray = replacement.Compressed;
            else
            {
                long size = (long)original.Length - target.Size + replacement.Compressed.Length;
                RequireLimit(size <= int.MaxValue, "Shader compressed blob exceeds the supported size");
                var bytes = new byte[(int)size];
                Buffer.BlockCopy(original, 0, bytes, 0, target.Offset);
                Buffer.BlockCopy(replacement.Compressed, 0, bytes, target.Offset, replacement.Compressed.Length);
                Buffer.BlockCopy(original, target.Offset + target.Size, bytes, target.Offset + replacement.Compressed.Length, original.Length - target.Offset - target.Size);
                field.AsByteArray = bytes;
            }
            for (int p = 0; p < segments.Count; p++)
            {
                var s = segments[p];
                long offset = s.Offset > target.Offset ? (long)s.Offset + replacement.Compressed.Length - target.Size : s.Offset;
                SetScalar("offsets", p, offset);
                if (s == target) { SetScalar("compressedLengths", p, replacement.Compressed.Length); SetScalar("decompressedLengths", p, replacement.DecompressedLength); }
            }
        }

        private void SetScalar(string name, int platform, long number)
        {
            var scalar = Items(tree, name)[platform];
            if (entrySize == 12) scalar = Array(scalar).Children[0];
            SetNumber(scalar, number);
        }

        internal static void VerifyOtherBackends(AssetTypeValueField before, AssetTypeValueField after, int width, string version)
        {
            if (Items(before, "platforms").Count == 1 && Items(after, "platforms").Count == 1) return;
            var a = Read(before, width, version); var b = Read(after, width, version, converted: true);
            RequirePreserved(a.segments.Select(s => s.Platform).SequenceEqual(b.segments.Select(s => s.Platform)), "Shader compiler platforms changed");
            var oldBlob = Field(Field(before, "compressedBlob"), "Array").AsByteArray;
            var newBlob = Field(Field(after, "compressedBlob"), "Array").AsByteArray;
            long delta = (long)b.target.Size - a.target.Size;
            for (int p = 0; p < a.segments.Count; p++)
            {
                var x = a.segments[p]; var y = b.segments[p];
                RequirePreserved(y.Offset == x.Offset + (x.Offset > a.target.Offset ? delta : 0), "Unexpected shader segment offset change");
                if (x == a.target) continue;
                RequirePreserved(x.Size == y.Size && x.DecodedLength == y.DecodedLength
                    && oldBlob.Skip(x.Offset).Take(x.Size).SequenceEqual(newBlob.Skip(y.Offset).Take(y.Size)), "Foreign shader compressed segment changed");
            }
            var oldSubs = Items(Field(before, "m_ParsedForm"), "m_SubShaders"); var newSubs = Items(Field(after, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(oldSubs.Count == newSubs.Count, "Shader subshader membership changed");
            for (int s = 0; s < oldSubs.Count; s++)
            {
                var oldPasses = Items(oldSubs[s], "m_Passes"); var newPasses = Items(newSubs[s], "m_Passes");
                RequirePreserved(oldPasses.Count == newPasses.Count, "Shader pass membership changed");
                for (int p = 0; p < oldPasses.Count; p++)
                foreach (var stage in a.StoredStageNames)
                {
                    var x = Items(Field(oldPasses[p], stage), "m_SubPrograms"); var y = Items(Field(newPasses[p], stage), "m_SubPrograms");
                    RequirePreserved(y.Count >= x.Count && x.Zip(y, (u, v) => u.WriteToByteArray().SequenceEqual(v.WriteToByteArray())).All(v => v)
                        && y.Skip(x.Count).All(b.IsTarget), "Original backend records changed or foreign variants were appended");
                }
            }
        }
    }
}
