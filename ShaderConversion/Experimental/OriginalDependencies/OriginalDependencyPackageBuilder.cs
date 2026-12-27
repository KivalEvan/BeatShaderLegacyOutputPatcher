using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AssetsTools.NET;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Builds a bounded shared-original/consumer UnityFS archive pair entirely in memory.</summary>
    /// <remarks>This experimental storage API neither converts shader programs nor admits runtime use. It does not
    /// access files, Unity, native APIs, discovery or UI. Concurrent calls have independent snapshots/readers/state.</remarks>
    public static class OriginalDependencyPackageBuilder
    {
        /// <summary>Snapshots supplied bytes and limits, validates explicit bindings, and returns both archives atomically.</summary>
        /// <param name="request">Complete caller-selected membership, original lineage assertions, explicit bindings and outer conventions.
        /// Do not modify any input buffers or lists during this call. The library never edits them in place.</param>
        /// <param name="limits">Positive byte/count budgets, or null for defaults; copied before allocation.</param>
        /// <param name="cancellationToken">Checked during copying, member/object parsing, binding, writing and archive verification.
        /// An individual LZ4 or edited-object codec call is not interruptible.</param>
        /// <returns>New caller-owned archive buffers plus read-only receipts. No output is returned after any failure or cancellation.</returns>
        /// <exception cref="ArgumentNullException">Request or a required collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A configured resource limit is not positive.</exception>
        /// <exception cref="InvalidDataException">Invalid identities, provenance hash, schema/range/count, unresolved or ambiguous bindings,
        /// escaping/colliding destinations, exceeded budgets or a failed preservation check.</exception>
        /// <exception cref="NotSupportedException">An input is not prepared genuine format 22, or the explicit outer convention is unsupported.</exception>
        /// <exception cref="OperationCanceledException">Cancellation is requested; there is no partial output.</exception>
        /// <remarks>Supply authentic trees rather than guessed schemas. A verified provenance hash is not a proof of authenticity.
        /// Inner versions/platforms/type records and all original program bytes stay unchanged. Raw data gaps are retained;
        /// path-length changes may require recorded table offsets/sizes, file size and additional zero alignment bytes.
        /// Local non-null pointers in both archives must target supplied objects; PPtr&lt;Shader&gt; also requires an exact Shader class/type.
        /// This checks stored references, not fallback-label resolution or other native type assignability. Shared externals and streams reject.
        /// Explicit PreserveFontsExcluded records unresolved Font/$Font comparisons only for verified class-128 objects;
        /// all other checks remain active. Fonts and their pointer closure stay whole; drawable non-font overlap rejects.
        /// Exact AssetBundle preload retention and source-proven geometryless MeshRenderer material edges retain original
        /// bindings without selecting a font executable. Native geometryless use requires its own guarded lifetime. No alias is established.
        /// Missing scripts, fallback labels, execution, native dependency ordering/ownership/lifetimes and recovery remain unverified.</remarks>
        public static OriginalDependencyPackage Build(OriginalDependencyPackageRequest request,
            OriginalDependencyPackageLimits limits = null, CancellationToken cancellationToken = default)
            => BuildCore(request, limits, cancellationToken, true);

        // Only the conversion coordinator calls this after preparing private owned members.
        // No caller-owned buffers or public snapshot contract cross this boundary.
        internal static OriginalDependencyPackage BuildOwnedSnapshot(OriginalDependencyPackageRequest request,
            OriginalDependencyPackageLimits limits, CancellationToken cancellationToken)
            => BuildCore(request, limits, cancellationToken, false);

        internal static OriginalDependencyPackage BuildOwnedSnapshot(OriginalDependencyPackageRequest request,
            OriginalDependencyPackageLimits limits, CancellationToken cancellationToken, OriginalUnityFsArchive.PreparedInputs preparedInputs)
            => BuildCore(request, limits, cancellationToken, false, preparedInputs);

        private static OriginalDependencyPackage BuildCore(OriginalDependencyPackageRequest request,
            OriginalDependencyPackageLimits limits, CancellationToken cancellationToken, bool snapshotBytes,
            OriginalUnityFsArchive.PreparedInputs preparedInputs = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var budget = SnapshotLimits(limits);
            cancellationToken.ThrowIfCancellationRequested();
            var members = SnapshotMembers(request, budget, cancellationToken, snapshotBytes, out var memberHashes);
            var externals = SnapshotList(request.Externals, 4096L * members.Count, "external bindings");
            externals = externals.Select(b => new OriginalExternalBinding(b.SourceMemberId, b.ExternalIndex, b.Expected,
                b.TargetMemberId, b.TargetSha256, SnapshotList(b.Targets, budget.MaximumObjectsPerMember,
                    "expected dependency targets").AsReadOnly(), b.ScopeGuidToZero)).ToList();
            var streams = SnapshotList(request.Streams, (long)budget.MaximumObjectsPerMember * members.Count, "stream bindings");
            string sharedPrefix = Convention(request.Shared), consumerPrefix = Convention(request.Consumer);
            Require(!string.Equals(request.Shared.Namespace, request.Consumer.Namespace, StringComparison.OrdinalIgnoreCase), "Shared and consumer namespaces must be distinct.");
            var states = new Dictionary<string, MemberState>(StringComparer.Ordinal);
            var records = new List<OriginalMemberPreservationRecord>();
            var externalRecords = new List<OriginalExternalBindingRecord>();
            var streamRecords = new List<OriginalStreamBindingRecord>();
            var storageRecords = new List<OriginalStorageEditRecord>();
            bool preserveFontsExcluded = request.PreserveFontsExcluded || request.PreserveFontRecords;
            var fontTypes = new List<OriginalFontTypeExclusionRecord>();
            var fontObjects = new List<OriginalFontObjectExclusionRecord>();
            try
            {
                foreach (var member in members)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var state = new MemberState { Input = member, InputSha256 = memberHashes[member.Id], Output = member.Bytes };
                    states.Add(member.Id, state);
                    if (member.Kind != OriginalMemberKind.Serialized) continue;
                    try { state.File = new PreparedSerializedFile(member.Bytes, budget); }
                    catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException || e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException)
                    { throw new InvalidDataException("Member '" + member.Id + "': " + e.Message, e); }
                    if (member.Role == OriginalArchiveRole.SharedOriginal)
                        Require(state.File.Externals.Count == 0, "Shared original member '" + member.Id + "' has externals; shared dependency closure is outside this increment.");
                    state.File.ScanReferences(budget, cancellationToken);
                    if (member.Role == OriginalArchiveRole.SharedOriginal)
                        Require(state.File.Streams.Count == 0, "Shared original member '" + member.Id + "' has unbound resource streams; shared stream binding is unsupported.");
                }
                var bindings = ValidateExternals(externals, states, sharedPrefix, externalRecords, cancellationToken);
                var boundIds = bindings.ToDictionary(p => p.Key, p => new HashSet<long>(p.Value.Targets.Select(t => t.PathId)), StringComparer.Ordinal);
                foreach (var state in members.Select(m => states[m.Id]).Where(s => s.File != null))
                {
                    for (int i = 1; i <= state.File.Externals.Count; i++)
                        Require(bindings.ContainsKey(Key(state.Input.Id, i)), "Member '" + state.Input.Id + "' external " + i + " has no explicit supplied binding.");
                    foreach (var pointer in state.File.Pointers)
                    {
                        if (pointer.FileIndex == 0)
                        {
                            Require(state.File.ById.TryGetValue(pointer.PathId, out var localTarget), "Member '" + state.Input.Id + "' unresolved local pointer " + pointer.Owner + pointer.Field + " -> " + pointer.PathId + ".");
                            if (pointer.TargetType == "Shader")
                                Require(localTarget.ClassId == 48 && state.File.ObjectType(localTarget) == "Shader",
                                    "Member '" + state.Input.Id + "' local Shader pointer " + pointer.Owner + pointer.Field + " -> " + pointer.PathId + " does not target an exact Shader class/type.");
                            if (preserveFontsExcluded && IsFontDeclaration(pointer.TargetType))
                            {
                                Require(localTarget.ClassId == 128, "Explicit font pointer does not target class 128.");
                                if (pointer.TargetType != state.File.ObjectType(localTarget))
                                    RecordFontTypeExclusion(state, pointer, state, localTarget, fontTypes);
                            }
                        }
                        else
                        {
                            var binding = bindings[Key(state.Input.Id, pointer.FileIndex)];
                            Require(boundIds[Key(state.Input.Id, pointer.FileIndex)].Contains(pointer.PathId), "External " + pointer.FileIndex + " pointer " + pointer.Owner + pointer.Field + " -> " + pointer.PathId + " lacks an explicit expected target object/type.");
                            var target = states[binding.TargetMemberId]; var targetObject = target.File.ById[pointer.PathId];
                            if (pointer.TargetType != "Object" && pointer.TargetType != target.File.ObjectType(targetObject))
                            {
                                if (preserveFontsExcluded && IsFontDeclaration(pointer.TargetType) && targetObject.ClassId == 128)
                                    RecordFontTypeExclusion(state, pointer, target, targetObject, fontTypes);
                                else throw new InvalidDataException("External pointer expects " + pointer.TargetType + " but supplied target object is " + target.File.ObjectType(targetObject) +
                                    "; derived-type assignability is not inferred.");
                            }
                            if (preserveFontsExcluded && IsFontDeclaration(pointer.TargetType))
                                Require(targetObject.ClassId == 128, "Explicit font pointer does not target class 128.");
                        }
                    }
                }
                if (preserveFontsExcluded) fontObjects = FontClosure(members, states, bindings, request.PreserveFontRecords, cancellationToken);
                ValidateStreams(streams, states, consumerPrefix, budget, streamRecords, cancellationToken);
                long expanded = 0;
                foreach (var member in members)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var state = states[member.Id]; var gaps = new List<OriginalGapPreservationRecord>();
                    if (state.File != null)
                    {
                        state.Output = state.File.CopyWithEdits(member.Id, state.GuidEdits, state.Payloads,
                            checked(budget.MaximumExpandedBytes - (int)expanded), storageRecords, gaps);
                        VerifySerialized(state, budget, storageRecords, gaps, cancellationToken);
                        foreach (var fontObject in fontObjects.Where(f => f.MemberId == member.Id))
                        {
                            var preserved = state.VerifiedObjects.Single(o => o.PathId == fontObject.PathId);
                            Require(preserved.RawExact, "Font-excluded whole object changed during packaging: '" + member.Id + "'/" + fontObject.PathId + ".");
                            fontObject.AfterSha256 = preserved.AfterSha256;
                        }
                    }
                    expanded += state.Output.Length;
                    Require(expanded <= budget.MaximumExpandedBytes, "Aggregate emitted members exceed MaximumExpandedBytes.");
                    records.Add(Receipt(state, gaps));
                }
                cancellationToken.ThrowIfCancellationRequested();
                byte[] shared = Write(OriginalArchiveRole.SharedOriginal, request.Shared, budget.MaximumOutputBytes, out var sharedHash);
                cancellationToken.ThrowIfCancellationRequested();
                byte[] consumer = Write(OriginalArchiveRole.Consumer, request.Consumer, budget.MaximumOutputBytes - shared.Length, out var consumerHash);
                cancellationToken.ThrowIfCancellationRequested();
                // Table order rather than caller binding-list order defines the static dependency receipt.
                externalRecords = members.SelectMany(m => externalRecords.Where(e => e.SourceMemberId == m.Id).OrderBy(e => e.ExternalIndex)).ToList();
                var result = new OriginalDependencyPackage { SharedArchiveBytes = shared, ConsumerArchiveBytes = consumer,
                    SharedArchiveSha256 = sharedHash ?? Hash(shared), ConsumerArchiveSha256 = consumerHash ?? Hash(consumer), SharedAddressPrefix = sharedPrefix,
                    ConsumerAddressPrefix = consumerPrefix, Members = records.AsReadOnly(), Externals = externalRecords.AsReadOnly(),
                    Streams = streamRecords.AsReadOnly(), StorageEdits = storageRecords.AsReadOnly(),
                    FontTypeExclusions = fontTypes.AsReadOnly(), FontExcludedObjects = fontObjects.AsReadOnly(), fontRecordsPolicySelected = request.PreserveFontRecords };
                cancellationToken.ThrowIfCancellationRequested();
                return result;

                byte[] Write(OriginalArchiveRole role, OriginalArchiveConvention convention, int maximumBytes, out string archiveHash)
                {
                    var output = new List<OriginalUnityFsArchive.Member>();
                    for (int i = 0; i < members.Count; i++)
                    {
                        var member = members[i];
                        if (member.Role == role)
                            output.Add(new OriginalUnityFsArchive.Member(member.OutputName, member.Flags, states[member.Id].Output,
                                records[i].AfterSha256));
                    }
                    if (preparedInputs != null)
                        return preparedInputs.Write(role, convention, output, maximumBytes, cancellationToken, out archiveHash);
                    archiveHash = null;
                    return OriginalUnityFsArchive.Write(convention, output, maximumBytes, cancellationToken);
                }
            }
            catch (DecoderFallbackException exception)
            { throw new InvalidDataException("A serialized string contains invalid UTF-8.", exception); }
            finally { foreach (var state in states.Values) state.File?.Dispose(); }
        }

        private static bool IsFontDeclaration(string type) => type == "Font" || type == "$Font";

        private static void RecordFontTypeExclusion(MemberState source, PreparedSerializedFile.Pointer pointer,
            MemberState target, PreparedSerializedFile.ObjectRow row, List<OriginalFontTypeExclusionRecord> records)
        {
            Require(row.ClassId == 128 && IsFontDeclaration(target.File.ObjectType(row)),
                "Font exclusion requires a genuine class-128 Font/$Font root; no arbitrary target-type exclusion is allowed.");
            records.Add(new OriginalFontTypeExclusionRecord { SourceMemberId = source.Input.Id, OwnerPathId = pointer.Owner,
                Field = pointer.Field, FileIndex = pointer.FileIndex, ExpectedType = pointer.TargetType,
                ActualType = target.File.ObjectType(row), TargetMemberId = target.Input.Id, TargetPathId = row.Id, TargetClassId = row.ClassId });
        }

        private sealed class FontUseObject
        {
            internal MemberState State;
            internal PreparedSerializedFile.ObjectRow Row;
            internal readonly List<FontUseObject> Targets = new List<FontUseObject>();
            internal bool Excluded;
        }

        private sealed class FontUseEdge
        {
            internal FontUseObject Source, Target;
            internal PreparedSerializedFile.Pointer Pointer;
        }

        // The complete already-scanned graph is needed: a font dependency used by any non-font object is not font-only.
        private static List<OriginalFontObjectExclusionRecord> FontClosure(List<OriginalPackageMember> members,
            Dictionary<string, MemberState> states, Dictionary<string, OriginalExternalBinding> bindings, bool preserveFontRecords, CancellationToken token)
        {
            var objects = new List<FontUseObject>();
            var byKey = new Dictionary<string, FontUseObject>(StringComparer.Ordinal);
            var pending = new Queue<FontUseObject>();
            foreach (var member in members.Where(m => states[m.Id].File != null))
            {
                var state = states[member.Id];
                foreach (var row in state.File.Objects)
                {
                    token.ThrowIfCancellationRequested();
                    var item = new FontUseObject { State = state, Row = row, Excluded = row.ClassId == 128 };
                    if (item.Excluded)
                    {
                        Require(IsFontDeclaration(state.File.ObjectType(row)), "Font exclusion requires a genuine class-128 Font/$Font root.");
                        pending.Enqueue(item);
                    }
                    objects.Add(item); byKey.Add(Key(member.Id, row.Id), item);
                }
            }
            var edges = new List<FontUseEdge>();
            foreach (var member in members.Where(m => states[m.Id].File != null))
                foreach (var pointer in states[member.Id].File.Pointers)
                {
                    token.ThrowIfCancellationRequested();
                    string targetMember = pointer.FileIndex == 0 ? member.Id : bindings[Key(member.Id, pointer.FileIndex)].TargetMemberId;
                    var source = byKey[Key(member.Id, pointer.Owner)]; var target = byKey[Key(targetMember, pointer.PathId)];
                    source.Targets.Add(target); edges.Add(new FontUseEdge { Source = source, Target = target, Pointer = pointer });
                }
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                foreach (var target in pending.Dequeue().Targets)
                    if (!target.Excluded) { target.Excluded = true; pending.Enqueue(target); }
            }
            if (preserveFontRecords)
            {
                foreach (var edge in edges.Where(e => !e.Source.Excluded && e.Target.Excluded))
                {
                    token.ThrowIfCancellationRequested();
                    if (RetainsFontOnly(edge) || IsIgnoredTextMaterialEdge(edge, states, bindings)) continue;
                    if (edge.Target.Row.ClassId != 128) { edge.Target.Excluded = false; pending.Enqueue(edge.Target); }
                }
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var target in pending.Dequeue().Targets)
                        if (target.Excluded && target.Row.ClassId != 128)
                        { target.Excluded = false; pending.Enqueue(target); }
                }
            }
            foreach (var edge in edges.Where(e => !e.Source.Excluded && e.Target.Excluded))
            {
                token.ThrowIfCancellationRequested();
                if (RetainsFontOnly(edge) || preserveFontRecords && IsIgnoredTextMaterialEdge(edge, states, bindings)) continue;
                throw new InvalidDataException("Font exclusion overlaps non-font use: '" + edge.Source.State.Input.Id + "'/" +
                    edge.Source.Row.Id + edge.Pointer.Field + " -> '" + edge.Target.State.Input.Id + "'/" + edge.Target.Row.Id +
                    ". The non-font requirement cannot be excluded.");
            }
            return objects.Where(o => o.Excluded).Select(o => new OriginalFontObjectExclusionRecord {
                MemberId = o.State.Input.Id, MemberName = o.State.Input.OutputName, Archive = o.State.Input.Role,
                PathId = o.Row.Id, ClassId = o.Row.ClassId,
                BeforeSha256 = Hash(o.State.File.Raw, o.Row.Start, (int)o.Row.Size) }).ToList();
        }

        private static bool RetainsFontOnly(FontUseEdge edge)
        {
            if (edge.Target.Row.ClassId == 128 && IsFontDeclaration(edge.Pointer.TargetType)) return true;
            string field = edge.Pointer.Field;
            if (edge.Source.Row.ClassId == 142 && edge.Source.State.File.ObjectType(edge.Source.Row) == "AssetBundle"
                && edge.Pointer.TargetType == "Object")
            {
                const string preload = "/m_PreloadTable/Array/";
                if (field.StartsWith(preload, StringComparison.Ordinal) && field.Length > preload.Length
                    && field.Substring(preload.Length).All(c => c >= '0' && c <= '9')) return true;
                // A named Font export retains the Font record; it does not draw it.
                // Other exported font dependencies still count as non-font demand.
                const string container = "/m_Container/Array/", asset = "/second/asset";
                if (edge.Target.Row.ClassId == 128 && field.StartsWith(container, StringComparison.Ordinal)
                    && field.EndsWith(asset, StringComparison.Ordinal) && field.Length > container.Length + asset.Length
                    && field.Substring(container.Length, field.Length - container.Length - asset.Length).All(c => c >= '0' && c <= '9')) return true;
            }
            return IsGeometrylessMaterialEdge(edge);
        }

        private static bool IsIgnoredTextMaterialEdge(FontUseEdge edge, Dictionary<string, MemberState> states,
            Dictionary<string, OriginalExternalBinding> bindings)
        {
            const string materials = "/m_Materials/Array/";
            if (edge.Target.Row.ClassId != 21 || edge.Pointer.TargetType != "Material"
                || !edge.Pointer.Field.StartsWith(materials, StringComparison.Ordinal)
                || edge.Pointer.Field.Length == materials.Length
                || !edge.Pointer.Field.Substring(materials.Length).All(c => c >= '0' && c <= '9')) return false;
            var file = edge.Source.State.File;
            var cache = new Dictionary<long, SerializedTextRendererProof.SourceObject>();
            SerializedTextRendererProof.SourceObject Read(long id)
            {
                if (cache.TryGetValue(id, out var found)) return found;
                var row = file.ById[id];
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.File.Metadata.TypeTreeTypes[row.TypeIndex]);
                var tree = template.MakeValue(file.File.Reader, row.Start);
                Require(tree.WriteToByteArray(file.BigEndian).SequenceEqual(PreparedSerializedFile.Slice(file.Raw, row.Start, (int)row.Size)),
                    "Ignored-text source proof does not reproduce the complete original object.");
                var value = new SerializedTextRendererProof.SourceObject { PathId = id, ClassId = row.ClassId, Tree = tree };
                cache.Add(id, value); return value;
            }
            if (!SerializedTextRendererProof.TryRead(Read(edge.Source.Row.Id), Read, out _, out var fontFile, out var fontId)) return false;
            var target = fontFile == 0 ? edge.Source.State : states[bindings[Key(edge.Source.State.Input.Id, fontFile)].TargetMemberId];
            return target.File.ById.TryGetValue(fontId, out var font) && font.ClassId == 128
                && IsFontDeclaration(target.File.ObjectType(font));
        }

        private static bool IsGeometrylessMaterialEdge(FontUseEdge edge)
        {
            const string materials = "/m_Materials/Array/";
            if (edge.Source.Row.ClassId != 23 || edge.Target.Row.ClassId != 21 || edge.Pointer.TargetType != "Material"
                || !edge.Pointer.Field.StartsWith(materials, StringComparison.Ordinal)
                || edge.Pointer.Field.Length == materials.Length
                || !edge.Pointer.Field.Substring(materials.Length).All(char.IsDigit)) return false;
            var file = edge.Source.State.File;
            var cache = new Dictionary<long, SerializedNoGeometryRendererProof.SourceObject>();
            SerializedNoGeometryRendererProof.SourceObject Read(long id)
            {
                if (cache.TryGetValue(id, out var found)) return found;
                var row = file.ById[id];
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.File.Metadata.TypeTreeTypes[row.TypeIndex]);
                var tree = template.MakeValue(file.File.Reader, row.Start);
                Require(tree.WriteToByteArray(file.BigEndian).SequenceEqual(PreparedSerializedFile.Slice(file.Raw, row.Start, (int)row.Size)),
                    "No-geometry source proof does not reproduce the complete original object.");
                var value = new SerializedNoGeometryRendererProof.SourceObject { PathId = id, ClassId = row.ClassId, Tree = tree };
                cache.Add(id, value); return value;
            }
            return SerializedNoGeometryRendererProof.Matches(Read(edge.Source.Row.Id), Read);
        }

        private sealed class MemberState
        {
            internal OriginalPackageMember Input;
            // The verified private snapshot is unchanged for this BuildCore call.
            internal string InputSha256;
            internal byte[] Output;
            internal PreparedSerializedFile File;
            internal readonly Dictionary<int, bool> GuidEdits = new Dictionary<int, bool>();
            internal readonly Dictionary<long, byte[]> Payloads = new Dictionary<long, byte[]>();
            internal IReadOnlyList<OriginalObjectPreservationRecord> VerifiedObjects;
        }
        private static OriginalDependencyPackageLimits SnapshotLimits(OriginalDependencyPackageLimits source)
        {
            source = source ?? new OriginalDependencyPackageLimits();
            var result = new OriginalDependencyPackageLimits { MaximumInputBytes = source.MaximumInputBytes,
                MaximumExpandedBytes = source.MaximumExpandedBytes, MaximumOutputBytes = source.MaximumOutputBytes,
                MaximumMembers = source.MaximumMembers, MaximumObjectsPerMember = source.MaximumObjectsPerMember,
                MaximumFieldsPerObject = source.MaximumFieldsPerObject };
            if (result.MaximumInputBytes <= 0 || result.MaximumExpandedBytes <= 0 || result.MaximumOutputBytes <= 0 ||
                result.MaximumMembers <= 0 || result.MaximumObjectsPerMember <= 0 || result.MaximumFieldsPerObject <= 0)
                throw new ArgumentOutOfRangeException(nameof(source), "Every resource limit must be positive.");
            return result;
        }
        private static List<T> SnapshotList<T>(IReadOnlyList<T> source, long maximum, string label) where T : class
        {
            if (source == null) throw new ArgumentNullException(label);
            Require(source.Count <= maximum, "Too many " + label + ".");
            var result = new List<T>(source.Count);
            for (int i = 0; i < source.Count; i++) { Require(source[i] != null, "Null " + label + " entry."); result.Add(source[i]); }
            return result;
        }
        private static List<OriginalPackageMember> SnapshotMembers(OriginalDependencyPackageRequest request, OriginalDependencyPackageLimits limits,
            CancellationToken token, bool snapshotBytes, out Dictionary<string, string> hashes)
        {
            var source = SnapshotList(request.Members, limits.MaximumMembers, "members");
            Require(source.Count != 0 && source.Any(m => m.Role == OriginalArchiveRole.Consumer), "The consumer destination archive needs explicit members.");
            var ids = new HashSet<string>(StringComparer.Ordinal); long size = 0;
            foreach (var m in source)
            {
                Text(m.Id, "Member ID", 256); Require(ids.Add(m.Id), "Duplicate member ID '" + m.Id + "'.");
                SafePath(m.OriginalName); SafePath(m.OutputName);
                Require(m.Role == OriginalArchiveRole.SharedOriginal || m.Role == OriginalArchiveRole.Consumer, "Invalid archive role.");
                Require(Enum.IsDefined(typeof(OriginalMemberKind), m.Kind) && ((m.Flags & 4) != 0) == (m.Kind == OriginalMemberKind.Serialized), "Member kind disagrees with serialized directory flag 4.");
                Require(m.Bytes != null && m.Provenance != null, "Member bytes and original provenance are required: " + m.Id + ".");
                Text(m.Provenance.Assertion, "Provenance assertion", 4096); ValidateHex(m.Provenance.Sha256, 64, "Member provenance hash");
                size += m.Bytes.Length; Require(size <= limits.MaximumInputBytes && size <= limits.MaximumExpandedBytes, "Aggregate input exceeds input/expanded byte limits.");
            }
            foreach (var group in source.GroupBy(m => m.Role))
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in group)
                {
                    Require(originals.Add(m.OriginalName), "Duplicate original member identity '" + m.OriginalName + "'.");
                    Require(names.Add(m.OutputName), "Colliding output member path '" + m.OutputName + "'.");
                }
                foreach (var m in group)
                {
                    string name = m.OutputName;
                    for (int at = name.IndexOf('/'); at >= 0; at = name.IndexOf('/', at + 1))
                        Require(!names.Contains(name.Substring(0, at)), "Output file/directory path collision: " + name + ".");
                }
            }
            var result = new List<OriginalPackageMember>();
            hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in source)
            {
                token.ThrowIfCancellationRequested(); byte[] bytes = snapshotBytes ? (byte[])m.Bytes.Clone() : m.Bytes;
                string hash = Hash(bytes);
                Require(EqualHash(hash, m.Provenance.Sha256), "Member '" + m.Id + "' does not match its explicit original provenance hash.");
                hashes.Add(m.Id, hash);
                result.Add(new OriginalPackageMember(m.Id, m.OriginalName, m.OutputName, m.Role, m.Kind, m.Flags, bytes, m.Provenance));
            }
            return result;
        }
        private static Dictionary<string, OriginalExternalBinding> ValidateExternals(List<OriginalExternalBinding> bindings,
            Dictionary<string, MemberState> states, string prefix, List<OriginalExternalBindingRecord> records, CancellationToken token)
        {
            var result = new Dictionary<string, OriginalExternalBinding>(StringComparer.Ordinal);
            foreach (var b in bindings)
            {
                token.ThrowIfCancellationRequested(); var source = State(states, b.SourceMemberId); var target = State(states, b.TargetMemberId);
                Require(source.File != null && source.Input.Role == OriginalArchiveRole.Consumer, "External source must be a consumer serialized member.");
                Require(target.File != null && target.Input.Role == OriginalArchiveRole.SharedOriginal, "External destination must be an unedited supplied shared serialized member.");
                Require(b.ExternalIndex > 0 && b.ExternalIndex <= source.File.Externals.Count, "External index outside source table: " + b.ExternalIndex + ".");
                Require(b.Expected != null, "Complete original external identity is required."); ValidateHex(b.Expected.GuidHex, 32, "External wire GUID");
                var actual = source.File.Externals[b.ExternalIndex - 1];
                Require(SameIdentity(actual.Identity, b.Expected), "Member '" + b.SourceMemberId + "' external " + b.ExternalIndex + " does not match its complete expected original identity.");
                Require(target.Input.OriginalName == b.Expected.Path, "External original path does not equal explicitly supplied target member identity.");
                ValidateHex(b.TargetSha256, 64, "Dependency target hash"); Require(EqualHash(b.TargetSha256, target.Input.Provenance.Sha256), "Dependency target does not match binding provenance hash.");
                Require(b.ScopeGuidToZero || actual.Identity.GuidHex == new string('0', 32), "Nonzero external GUID needs an explicit scoped-zero request; packaging cannot retain an unresolved global binding.");
                string key = Key(b.SourceMemberId, b.ExternalIndex); Require(!result.ContainsKey(key), "Duplicate/ambiguous external binding: " + key + ".");
                var targets = SnapshotList(b.Targets, target.File.Objects.Count, "expected dependency targets"); var seen = new HashSet<long>();
                foreach (var t in targets)
                {
                    Require(seen.Add(t.PathId), "Duplicate expected target object " + t.PathId + ".");
                    Require(target.File.ById.TryGetValue(t.PathId, out var row) && row.ClassId == t.ClassId,
                        "Supplied dependency lacks expected object/type " + t.PathId + "/" + t.ClassId + ".");
                }
                var snapshot = new OriginalExternalBinding(b.SourceMemberId, b.ExternalIndex, b.Expected, b.TargetMemberId, b.TargetSha256, targets.AsReadOnly(), b.ScopeGuidToZero);
                result.Add(key, snapshot); source.GuidEdits.Add(b.ExternalIndex, b.ScopeGuidToZero);
                records.Add(new OriginalExternalBindingRecord { SourceMemberId = b.SourceMemberId, ExternalIndex = b.ExternalIndex,
                    Before = actual.Identity, After = new OriginalExternalIdentity(actual.Identity.TemporaryName,
                        b.ScopeGuidToZero ? new string('0', 32) : actual.Identity.GuidHex, actual.Identity.Type, actual.Identity.Path),
                    GuidOffset = actual.GuidOffset, TargetMemberId = b.TargetMemberId, TargetSha256 = target.InputSha256,
                    DestinationAddress = prefix + target.Input.OutputName, Targets = targets.AsReadOnly() });
            }
            return result;
        }
        private static void ValidateStreams(List<OriginalStreamBinding> bindings, Dictionary<string, MemberState> states, string prefix,
            OriginalDependencyPackageLimits limits, List<OriginalStreamBindingRecord> records, CancellationToken token)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long expanded = states.Values.Sum(s => (long)s.Input.Bytes.Length);
            foreach (var b in bindings)
            {
                token.ThrowIfCancellationRequested(); var source = State(states, b.SourceMemberId); var target = State(states, b.TargetMemberId);
                Require(source.File != null && source.Input.Role == OriginalArchiveRole.Consumer && target.Input.Role == OriginalArchiveRole.Consumer &&
                    target.Input.Kind == OriginalMemberKind.ResourceStream, "Stream owner/destination must be consumer serialized/original stream members.");
                string key = Key(b.SourceMemberId, b.ObjectPathId); Require(seen.Add(key), "Duplicate/ambiguous stream binding for " + key + ".");
                var candidates = source.File.Streams.Where(s => s.Owner.Id == b.ObjectPathId && s.Field == b.Field).ToList();
                Require(candidates.Count == 1, "Missing/ambiguous original owning stream field " + b.ObjectPathId + "/" + b.Field + ".");
                var actual = candidates[0];
                var embeddedType = source.File.File.Metadata.TypeTreeTypes[actual.Owner.TypeIndex];
                Require(source.File.Streams.Count(s => s.Owner.Id == b.ObjectPathId) == 1 &&
                    embeddedType.Nodes.Count(n => n.GetTypeString(embeddedType.StringBufferBytes, AssetsTools.NET.TypeTreeType.COMMON_STRING_TABLE) == "StreamingInfo"
                        || n.GetTypeString(embeddedType.StringBufferBytes, AssetsTools.NET.TypeTreeType.COMMON_STRING_TABLE) == "StreamedResource") == 1,
                    "Multiple stream fields in one object are unsupported in this increment.");
                Require(actual.Owner.ClassId == b.ClassId && PreparedSerializedFile.IsSupportedStreamOwner(b.ClassId, source.File.ObjectType(actual.Owner), b.Field),
                    "Unsupported/wrong owning stream object type or field.");
                Require(actual.StringStart >= 0 && actual.StringEnd >= actual.StringStart && actual.StringEnd <= actual.Owner.Size,
                    "Owning stream path span lies outside its serialized object.");
                Require(actual.Path == b.OriginalPath && actual.Offset == b.Offset && actual.Size == b.Size, "Original stream identity/range differs from explicit binding.");
                Text(b.OriginalPath, "Original stream path", 4096);
                SafePath(b.OriginalPath.StartsWith("archive:/", StringComparison.Ordinal) ? b.OriginalPath.Substring(9) : b.OriginalPath);
                Require(b.OriginalPath == target.Input.OriginalName || b.OriginalPath.EndsWith("/" + target.Input.OriginalName, StringComparison.Ordinal), "Original stream path does not identify supplied original stream member.");
                ValidateHex(b.TargetSha256, 64, "Stream target hash"); Require(EqualHash(b.TargetSha256, target.Input.Provenance.Sha256), "Stream binding provenance hash mismatch.");
                Require(b.Offset <= (ulong)target.Input.Bytes.Length && b.Size <= (ulong)target.Input.Bytes.Length - b.Offset, "Referenced stream range lies outside supplied original stream bytes.");
                SafePath(b.OutputRelativePath);
                int slash = source.Input.OutputName.LastIndexOf('/'); string directory = slash < 0 ? "" : source.Input.OutputName.Substring(0, slash + 1);
                Require(directory + b.OutputRelativePath == target.Input.OutputName, "Rebased path does not join owning output directory to exact supplied destination.");
                int afterBytes = actual.StringEnd - actual.StringStart;
                if (actual.Path != b.OutputRelativePath)
                {
                    long stringEnd = (actual.StringStart + 4L + WireCursor.Utf8.GetByteCount(b.OutputRelativePath) + 3) & ~3L;
                    afterBytes = checked((int)(stringEnd - actual.StringStart));
                    expanded += afterBytes - (actual.StringEnd - actual.StringStart);
                    Require(expanded <= limits.MaximumExpandedBytes, "Stream path edits exceed aggregate expanded-output budget before payload allocation.");
                    byte[] payload = source.File.Rebase(actual, b.OutputRelativePath);
                    source.Payloads.Add(actual.Owner.Id, payload);
                }
                records.Add(new OriginalStreamBindingRecord { SourceMemberId = b.SourceMemberId, ObjectPathId = b.ObjectPathId, ClassId = b.ClassId,
                    Field = b.Field, BeforePath = actual.Path, AfterPath = b.OutputRelativePath, Offset = b.Offset, Size = b.Size,
                    TargetMemberId = b.TargetMemberId, TargetSha256 = target.InputSha256, RangeSha256 = Hash(target.Input.Bytes, (int)b.Offset, (int)b.Size),
                    DestinationAddress = prefix + target.Input.OutputName, StringOffset = actual.StringStart,
                    BeforeStringBytes = actual.StringEnd - actual.StringStart, AfterStringBytes = afterBytes });
            }
            foreach (var s in states.Values.Where(s => s.File != null && s.Input.Role == OriginalArchiveRole.Consumer))
                foreach (var stream in s.File.Streams)
                    Require(seen.Contains(Key(s.Input.Id, stream.Owner.Id)), "Unresolved required stream binding at '" + s.Input.Id + "'/" + stream.Owner.Id + "/" + stream.Field + ".");
        }

        private static void VerifySerialized(MemberState state, OriginalDependencyPackageLimits limits,
            List<OriginalStorageEditRecord> edits, List<OriginalGapPreservationRecord> gaps, CancellationToken token)
        {
            using (var after = new PreparedSerializedFile(state.Output, limits))
            {
                var before = state.File;
                Require(before.DataOffset == after.DataOffset && before.Objects.Count == after.Objects.Count && before.Externals.Count == after.Externals.Count,
                    "Preservation failed: member envelope/object/external counts changed.");
                byte[] allowedPrefix = PreparedSerializedFile.Slice(before.Raw, 0, before.DataOffset);
                foreach (var g in state.GuidEdits) if (g.Value) Array.Clear(allowedPrefix, before.Externals[g.Key - 1].GuidOffset, 16);
                foreach (var e in edits.Where(e => e.MemberId == state.Input.Id))
                {
                    byte[] wire = ParseHex(e.AfterHex); Buffer.BlockCopy(wire, 0, allowedPrefix, e.Offset, wire.Length);
                    Require(Hex(before.Raw, e.Offset, wire.Length) == e.BeforeHex, "Storage receipt before bytes differ from input.");
                }
                Require(EqualSpan(allowedPrefix, 0, after.Raw, 0, allowedPrefix.Length), "Preservation failed outside recorded GUID/storage prefix spans.");
                for (int i = 0; i < before.Objects.Count; i++)
                {
                    token.ThrowIfCancellationRequested(); var a = before.Objects[i]; var b = after.Objects[i];
                    Require(a.Id == b.Id && a.TypeIndex == b.TypeIndex && a.ClassId == b.ClassId, "Original object ID/order/type changed.");
                    byte[] expected = state.Payloads.TryGetValue(a.Id, out var p) ? p : null;
                    Require(expected == null ? a.Size == b.Size && EqualSpan(before.Raw, a.Start, after.Raw, b.Start, (int)a.Size)
                        : b.Size == expected.Length && EqualSpan(expected, 0, after.Raw, b.Start, expected.Length), "Protected object payload changed outside permitted stream path.");
                }
                foreach (var g in gaps)
                {
                    Require(EqualSpan(before.Raw, g.BeforeOffset, after.Raw, g.AfterOffset, g.Bytes), "Original data gap was not preserved.");
                    for (int i = 0; i < g.AddedAlignmentBytes; i++) Require(after.Raw[g.AfterOffset + g.Bytes + i] == 0, "Added storage alignment is nonzero.");
                }
                after.ScanReferences(limits, token);
                Require(before.Pointers.Count == after.Pointers.Count && before.Pointers.Zip(after.Pointers, (a, b) =>
                    a.Owner == b.Owner && a.Field == b.Field && a.FileIndex == b.FileIndex && a.PathId == b.PathId && a.TargetType == b.TargetType).All(equal => equal), "Pointer fields/order/IDs/types changed.");
                Require(before.Streams.Count == after.Streams.Count && before.Streams.Zip(after.Streams, (a, b) =>
                    a.Owner.Id == b.Owner.Id && a.Field == b.Field && a.Offset == b.Offset && a.Size == b.Size).All(equal => equal), "Stream owning identity/offset/size changed.");
                state.VerifiedObjects = before.Objects.Zip(after.Objects, (a, b) => new OriginalObjectPreservationRecord {
                    PathId = a.Id, ClassId = a.ClassId, TypeIndex = a.TypeIndex, BeforeOffset = a.Offset, AfterOffset = b.Offset,
                    BeforeBytes = a.Size, AfterBytes = b.Size, BeforeSha256 = Hash(before.Raw, a.Start, (int)a.Size),
                    AfterSha256 = Hash(after.Raw, b.Start, (int)b.Size), RawExact = a.Size == b.Size && EqualSpan(before.Raw, a.Start, after.Raw, b.Start, (int)a.Size) }).ToList().AsReadOnly();
            }
        }
        private static OriginalMemberPreservationRecord Receipt(MemberState s, List<OriginalGapPreservationRecord> gaps) =>
            new OriginalMemberPreservationRecord { MemberId = s.Input.Id, OriginalName = s.Input.OriginalName, OutputName = s.Input.OutputName,
                Role = s.Input.Role, Flags = s.Input.Flags, ProvenanceAssertion = s.Input.Provenance.Assertion,
                BeforeSha256 = s.InputSha256, AfterSha256 = Hash(s.Output), UnityVersion = s.File?.File.Metadata.UnityVersion,
                Format = s.File == null ? 0u : 22u, TargetPlatform = s.File == null ? 0u : s.File.File.Metadata.TargetPlatform,
                Objects = s.VerifiedObjects ?? new List<OriginalObjectPreservationRecord>().AsReadOnly(), Gaps = gaps.AsReadOnly() };

        private static MemberState State(Dictionary<string, MemberState> states, string id)
        { Require(id != null && states.ContainsKey(id), "Binding member key is not supplied: '" + id + "'."); return states[id]; }
        private static string Key(string id, long index) => id.Length + ":" + id + ":" + index;
        private static bool SameIdentity(OriginalExternalIdentity a, OriginalExternalIdentity b) =>
            a.TemporaryName == b.TemporaryName && string.Equals(a.GuidHex, b.GuidHex, StringComparison.OrdinalIgnoreCase) && a.Type == b.Type && a.Path == b.Path;
        private static string Convention(OriginalArchiveConvention c)
        {
            Require(c != null, "Explicit outer archive convention is required.");
            if (!OriginalUnityFsArchive.SupportsConvention(c.Version, c.DataFlags)) throw new NotSupportedException("Only UnityFS6-8 flags64/67/194/195 and UnityFS7-8 flags579 conventions are supported; no header convention is invented.");
            Text(c.GenerationVersion, "Outer generation version", 256); Text(c.EngineVersion, "Outer engine version", 256);
            SafePath(c.Namespace); Require(!c.Namespace.Contains("/"), "Namespace must be one safe segment."); SafePath(c.MountPrefix);
            return "ns:/" + c.Namespace + "/" + c.MountPrefix + "/";
        }
        private static void Text(string value, string label, int maximum)
        {
            Require(!string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl), label + " is missing, oversized or contains a control character.");
            try { WireCursor.Utf8.GetByteCount(value); }
            catch (EncoderFallbackException exception)
            { throw new InvalidDataException(label + " contains invalid Unicode.", exception); }
        }
        private static void SafePath(string path)
        {
            Text(path, "Member/mount path", 4096);
            Require(!path.Contains("\\") && !path.Contains(":") && path.Split('/').All(p => p.Length != 0 && p != "." && p != ".." && p == p.Trim()), "Escaping or noncanonical member/mount path: '" + path + "'.");
        }
        private static void ValidateHex(string value, int length, string label)
        { Require(value != null && value.Length == length && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')), label + " must have " + length + " hexadecimal characters."); }
        internal static string Hash(byte[] data) => Hash(data, 0, data.Length);
        internal static string Hash(byte[] data, int at, int size)
        {
            ConversionMeasurements.Add("hash.dependency-identity.operations");
            ConversionMeasurements.Add("hash.dependency-identity.bytes", size);
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(data, at, size), 0, 32);
        }
        internal static string Hex(byte[] data, int at, int size) => BitConverter.ToString(data, at, size).Replace("-", "").ToLowerInvariant();
        private static byte[] ParseHex(string hex)
        { byte[] bytes = new byte[hex.Length / 2]; for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16); return bytes; }
        private static bool EqualHash(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        internal static bool EqualSpan(byte[] a, int ai, byte[] b, int bi, int count)
        { for (int i = 0; i < count; i++) if (a[ai + i] != b[bi + i]) return false; return true; }
        private static void Require(bool condition, string message) => PreparedSerializedFile.Require(condition, message);
    }
}
