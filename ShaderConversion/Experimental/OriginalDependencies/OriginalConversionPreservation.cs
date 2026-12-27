using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    internal static class OriginalConversionPreservation
    {
        internal static void Import(List<OriginalUnityFsArchive.Member> bound, List<OriginalUnityFsArchive.Member> produced,
            OriginalArchiveRole role, IReadOnlyList<ShaderConversionReport> reports, List<OriginalConversionMemberRecord> records,
            List<OriginalUnityFsArchive.Member> final, OriginalDependencyConversionResult result,
            OriginalDependencyConversionOptions options, int maximumExpandedBytes, CancellationToken token,
            Action<string, long?> locate = null)
            => ImportCore(bound, produced, role, reports, records, final, result, options, maximumExpandedBytes, token, locate, false);

        // Graph production owns these candidates. Adoption still checks their complete
        // canonical splice and runs the ordinary independent preservation proofs.
        internal static void ImportOwned(List<OriginalUnityFsArchive.Member> bound, List<OriginalUnityFsArchive.Member> produced,
            OriginalArchiveRole role, IReadOnlyList<ShaderConversionReport> reports, List<OriginalConversionMemberRecord> records,
            List<OriginalUnityFsArchive.Member> final, OriginalDependencyConversionResult result,
            OriginalDependencyConversionOptions options, int maximumExpandedBytes, CancellationToken token,
            Action<string, long?> locate = null)
            => ImportCore(bound, produced, role, reports, records, final, result, options, maximumExpandedBytes, token, locate, true);

        private static void ImportCore(List<OriginalUnityFsArchive.Member> bound, List<OriginalUnityFsArchive.Member> produced,
            OriginalArchiveRole role, IReadOnlyList<ShaderConversionReport> reports, List<OriginalConversionMemberRecord> records,
            List<OriginalUnityFsArchive.Member> final, OriginalDependencyConversionResult result,
            OriginalDependencyConversionOptions options, int maximumExpandedBytes, CancellationToken token,
            Action<string, long?> locate, bool adoptProduced)
        {
            locate?.Invoke(null, null);
            Require(bound.Count == produced.Count, "Shader producer changed archive membership.");
            var edits = result.ConversionStorageEdits.ToList(); long expanded = 0; int imported = 0;
            var limits = OriginalConversionInput.PackageLimits(options);
            for (int index = 0; index < bound.Count; index++)
            {
                token.ThrowIfCancellationRequested(); var a = bound[index]; var b = produced[index];
                locate?.Invoke(a.Name, null);
                Require(a.Name == b.Name && a.Flags == b.Flags, "Shader producer changed directory identity/order/flags.");
                var record = records.Single(r => r.Archive == role && r.OutputName == a.Name);
                byte[] output = a.Bytes;
                if ((a.Flags & 4) == 0) Require(a.Bytes.SequenceEqual(b.Bytes), "Shader producer changed a stream/opaque member.");
                else
                {
                    using (var before = new PreparedSerializedFile(a.Bytes, limits))
                    using (var candidate = new PreparedSerializedFile(b.Bytes, limits))
                    {
                        Require(before.File.Metadata.UnityVersion == candidate.File.Metadata.UnityVersion &&
                            before.File.Metadata.TargetPlatform == candidate.File.Metadata.TargetPlatform && before.Objects.Count == candidate.Objects.Count,
                            "Shader producer changed serialized interpretation/object count.");
                        before.ScanReferences(limits, token); candidate.ScanReferences(limits, token);
                        var payloads = new Dictionary<long, byte[]>();
                        var memberReports = reports.Where(r => r.SerializedFile == a.Name).ToDictionary(r => r.ShaderPathId);
                        for (int i = 0; i < before.Objects.Count; i++)
                        {
                            token.ThrowIfCancellationRequested(); var old = before.Objects[i]; var changed = candidate.Objects[i];
                            locate?.Invoke(a.Name, old.Id);
                            Require(old.Id == changed.Id && old.TypeIndex == changed.TypeIndex && old.ClassId == changed.ClassId,
                                "Shader producer changed original object identity/order/type.");
                            if (!memberReports.TryGetValue(old.Id, out var report))
                            {
                                Require(old.Size == changed.Size && Equal(before.Raw, old.Start, candidate.Raw, changed.Start, (int)old.Size),
                                    "Shader producer changed an unsupported Shader or nonShader payload.");
                                continue;
                            }
                            Require(old.ClassId == 48 && report.OutputProgramCount > report.OriginalProgramCount,
                                "A reported object is not a genuinely converted Shader with program additions.");
                            VerifyPrograms(before, old, candidate, changed, report, options.AddUrpTags, options.AllowOriginalSpiLayerParityRepair, options.AllowOriginalSpiTwoElementArrayBoundsRepair, token);
                            payloads.Add(old.Id, PreparedSerializedFile.Slice(candidate.Raw, changed.Start, (int)changed.Size)); imported++;
                        }
                        locate?.Invoke(a.Name, null);
                        Require(payloads.Count == memberReports.Count, "A producer report has no matching original Shader object.");
                        var gaps = new List<OriginalGapPreservationRecord>();
                        Require(a.Bytes.Length <= maximumExpandedBytes - expanded, "Protected member cannot fit the remaining aggregate expanded budget.");
                        output = adoptProduced
                            ? before.VerifyAndAdoptEdits(record.MemberId, new Dictionary<int, bool>(), payloads,
                                checked(maximumExpandedBytes - (int)expanded), edits, gaps, b.Bytes)
                            : before.CopyWithEdits(record.MemberId, new Dictionary<int, bool>(), payloads,
                                checked(maximumExpandedBytes - (int)expanded), edits, gaps);
                        Require(!adoptProduced || ReferenceEquals(output, candidate.Raw),
                            "Adopted member does not own the independently verified candidate bytes.");
                        using (var after = new PreparedSerializedFile(output, limits))
                        {
                            Require(before.DataOffset == after.DataOffset, "Shader splice relocated original metadata/data origin.");
                            byte[] prefix = PreparedSerializedFile.Slice(before.Raw, 0, before.DataOffset);
                            foreach (var edit in edits.Where(e => e.MemberId == record.MemberId))
                            {
                                Require(Hex(before.Raw, edit.Offset, edit.BeforeHex.Length / 2) == edit.BeforeHex, "Storage receipt original bytes disagree.");
                                byte[] wire = ParseHex(edit.AfterHex); Buffer.BlockCopy(wire, 0, prefix, edit.Offset, wire.Length);
                            }
                            Require(Equal(prefix, 0, after.Raw, 0, prefix.Length), "Unrecorded metadata/header/padding edit during Shader splice.");
                            var objects = new List<OriginalObjectPreservationRecord>();
                            for (int i = 0; i < before.Objects.Count; i++)
                            {
                                token.ThrowIfCancellationRequested(); var old = before.Objects[i]; var emitted = after.Objects[i];
                                locate?.Invoke(a.Name, old.Id);
                                Require(old.Id == emitted.Id && old.TypeIndex == emitted.TypeIndex && old.ClassId == emitted.ClassId,
                                    "Shader splice changed object identity/order/type.");
                                if (payloads.TryGetValue(old.Id, out var payload))
                                {
                                    Require(emitted.Size == payload.Length && Equal(payload, 0, after.Raw, emitted.Start, payload.Length), "Qualified Shader payload changed during splice.");
                                    // Adoption compared the complete canonical member and retained the exact
                                    // candidate already proved above. Copying still receives its separate proof.
                                    if (!adoptProduced)
                                        VerifyPrograms(before, old, after, emitted, memberReports[old.Id], options.AddUrpTags, options.AllowOriginalSpiLayerParityRepair, options.AllowOriginalSpiTwoElementArrayBoundsRepair, token);
                                }
                                else Require(old.Size == emitted.Size && Equal(before.Raw, old.Start, after.Raw, emitted.Start, (int)old.Size), "Protected raw object changed during splice.");
                                objects.Add(new OriginalObjectPreservationRecord { PathId = old.Id, ClassId = old.ClassId, TypeIndex = old.TypeIndex,
                                    BeforeOffset = old.Offset, AfterOffset = emitted.Offset, BeforeBytes = old.Size, AfterBytes = emitted.Size,
                                    BeforeSha256 = Hash(before.Raw, old.Start, (int)old.Size), AfterSha256 = Hash(after.Raw, emitted.Start, (int)emitted.Size),
                                    RawExact = old.Size == emitted.Size && Equal(before.Raw, old.Start, after.Raw, emitted.Start, (int)old.Size) });
                            }
                            locate?.Invoke(a.Name, null);
                            foreach (var gap in gaps)
                            {
                                Require(Equal(before.Raw, gap.BeforeOffset, after.Raw, gap.AfterOffset, gap.Bytes), "Original data gap/tail changed.");
                                for (int i = 0; i < gap.AddedAlignmentBytes; i++) Require(after.Raw[gap.AfterOffset + gap.Bytes + i] == 0, "New alignment byte is nonzero.");
                            }
                            after.ScanReferences(limits, token);
                            Require(before.Pointers.Count == after.Pointers.Count && before.Pointers.Zip(after.Pointers, (p, q) =>
                                p.Owner == q.Owner && p.FileIndex == q.FileIndex && p.PathId == q.PathId && p.Field == q.Field && p.TargetType == q.TargetType).All(v => v),
                                "Original pointer identity/fields/order changed.");
                            Require(before.Streams.Count == after.Streams.Count && before.Streams.Zip(after.Streams, (p, q) =>
                                p.Owner.Id == q.Owner.Id && p.Field == q.Field && p.Path == q.Path && p.Offset == q.Offset && p.Size == q.Size).All(v => v),
                                "Original bound stream path/range changed during Shader conversion.");
                            record.Objects = objects.AsReadOnly(); record.Gaps = gaps.AsReadOnly();
                        }
                    }
                }
                expanded += output.Length; Require(expanded <= maximumExpandedBytes, "Final archive membership exceeds expanded budget.");
                final.Add(new OriginalUnityFsArchive.Member(a.Name, a.Flags, output));
            }
            locate?.Invoke(null, null);
            Require(imported == reports.Count, "Not every reported Shader payload was imported exactly once.");
            result.ConversionStorageEdits = edits.AsReadOnly();
        }

        private static void VerifyPrograms(PreparedSerializedFile before, PreparedSerializedFile.ObjectRow original,
            PreparedSerializedFile after, PreparedSerializedFile.ObjectRow converted, ShaderConversionReport report, bool addTags, bool allowLayerParityRepair, bool allowArrayBoundsRepair, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Core.ConversionMeasurements.Add("verification.imported-shader-programs.attempts");
            OriginalSpiLayerParityRepairData.RequireApproval(report, allowLayerParityRepair);
            OriginalSpiTwoElementArrayBoundsRepairData.RequireApproval(report, allowArrayBoundsRepair);
            using var parsing = Core.DxbcParsingScope.Begin();
            var a = Tree(before, original); var b = Tree(after, converted);
            int width = LegacyUnlitRule.EntrySize(a);
            var oldPrograms = LegacyUnlitRule.Programs(a, width, version: before.File.Metadata.UnityVersion);
            var newPrograms = LegacyUnlitRule.Programs(b, width, converted: true, version: after.File.Metadata.UnityVersion);
            bool player2021 = ShaderSerializationSchema.Read(a).IsPlayer;
            if (player2021)
            {
                if (report.RuntimeRequirements.Any(r => r.Unity2021PipelineSource != null)) Unity2021OriginalPipelineSourcePreservation.Verify(a, b, report);
                else if (report.RuntimeRequirements.Any(r => r.Original2021Source != null || r.Unity2021MonoSource != null)) Unity2021OriginalSourcePreservation.Verify(a, b, report);
                else Unity2021OriginalSpiPreservation.Verify(a, b, report);
            }
            else if (report.RuntimeRequirements.Any(r => r.OriginalSpiSource != null))
                OriginalSpiSourcePreservation.Verify(a, b, report, before.File.Metadata.UnityVersion);
            if (!player2021) OriginalMultiviewSourceRule.Verify(a, b, report, before.File.Metadata.UnityVersion);
            if (!player2021) OriginalPairedStaticGeometryReplay.Verify(a, b, report, before.File.Metadata.UnityVersion);
            if (!player2021) OriginalPipelineSourceControlReplay.Verify(a, b, report, before.File.Metadata.UnityVersion);
            if (!player2021) OriginalSourceInlineSamplers.Verify(a, b, report);
            if (!player2021) OriginalSourceSignedScalarRanges.Verify(a, b, report, before.File.Metadata.UnityVersion);
            if (!player2021) OriginalMixedSpiRetention.Verify(a, b, report, before.File.Metadata.UnityVersion);
            Require((player2021 || oldPrograms.Count == report.OriginalProgramCount && newPrograms.Count == report.OutputProgramCount) &&
                oldPrograms.Zip(newPrograms.Take(oldPrograms.Count), (p, q) => p.SequenceEqual(q)).All(v => v),
                "Original Shader programs were not retained byte-exact in original order.");
            ShaderProgramLayout.VerifyOtherBackends(a, b, width, before.File.Metadata.UnityVersion);
            if (!addTags) Require(Tags(a).SequenceEqual(Tags(b)), "Original Shader tags changed without explicit AddUrpTags.");
            token.ThrowIfCancellationRequested();
        }
        private static AssetTypeValueField Tree(PreparedSerializedFile file, PreparedSerializedFile.ObjectRow row)
        {
            var template = new AssetTypeTemplateField(); template.FromTypeTree(file.File.Metadata.TypeTreeTypes[row.TypeIndex]);
            return template.MakeValue(file.File.Reader, row.Start);
        }
        private static IEnumerable<string> Tags(AssetTypeValueField value)
        {
            if (value.FieldName == "m_Tags") yield return OriginalDependencyPackageBuilder.Hash(value.WriteToByteArray());
            else foreach (var child in value.Children) foreach (var tag in Tags(child)) yield return tag;
        }
        private static byte[] ParseHex(string value)
        { var result = new byte[value.Length / 2]; for (int i = 0; i < result.Length; i++) result[i] = Convert.ToByte(value.Substring(i * 2, 2), 16); return result; }
        private static bool Equal(byte[] a, int at, byte[] b, int bt, int size) => OriginalDependencyPackageBuilder.EqualSpan(a, at, b, bt, size);
        private static string Hash(byte[] a, int at, int size) => OriginalDependencyPackageBuilder.Hash(a, at, size);
        private static string Hex(byte[] a, int at, int size) => OriginalDependencyPackageBuilder.Hex(a, at, size);
        private static void Require(bool value, string message) => PreparedSerializedFile.Require(value, message);
    }
}
