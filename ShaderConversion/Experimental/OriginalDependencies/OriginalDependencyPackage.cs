using System;
using System.Collections.Generic;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>The explicitly selected destination archive; list order is retained within each archive.</summary>
    public enum OriginalArchiveRole
    {
        /// <summary>Unedited supplied original dependencies.</summary>
        SharedOriginal,
        /// <summary>Consumer copies and their supplied streams or opaque members.</summary>
        Consumer
    }

    /// <summary>An input member's declared storage kind, not inferred from its bytes.</summary>
    public enum OriginalMemberKind
    {
        /// <summary>A prepared genuine format-22 serialized file with embedded trees.</summary>
        Serialized,
        /// <summary>Original resource-stream bytes.</summary>
        ResourceStream,
        /// <summary>An unknown original member to retain byte-for-byte.</summary>
        Opaque
    }

    /// <summary>Caller assertion of original lineage plus the expected SHA-256 of the supplied bytes.</summary>
    /// <remarks>A verified hash establishes input identity, not authenticity of an arbitrary caller assertion.</remarks>
    public sealed class OriginalMemberProvenance
    {
        /// <summary>Caller-maintained lineage or evidence identifier; the library never opens it.</summary>
        public string Assertion { get; }
        /// <summary>Expected SHA-256 as 64 hexadecimal characters.</summary>
        public string Sha256 { get; }
        /// <summary>Declares the lineage and expected content hash.</summary>
        public OriginalMemberProvenance(string assertion, string sha256)
        { Assertion = assertion; Sha256 = sha256; }
    }

    /// <summary>One explicitly supplied member. Every listed member is emitted; no discovery occurs.</summary>
    public sealed class OriginalPackageMember
    {
        /// <summary>Unique caller-selected key used by bindings, independent of filenames.</summary>
        public string Id { get; }
        /// <summary>Original archive member identity, before output renaming.</summary>
        public string OriginalName { get; }
        /// <summary>Safe relative output member path.</summary>
        public string OutputName { get; }
        /// <summary>Explicit destination archive.</summary>
        public OriginalArchiveRole Role { get; }
        /// <summary>Explicit storage kind; must agree with directory flag 4.</summary>
        public OriginalMemberKind Kind { get; }
        /// <summary>Original directory flags, copied exactly.</summary>
        public uint Flags { get; }
        /// <summary>Caller bytes, copied by Build. Do not mutate during Build's input snapshot.</summary>
        public byte[] Bytes { get; }
        /// <summary>Caller lineage and expected input hash.</summary>
        public OriginalMemberProvenance Provenance { get; }
        /// <summary>Declares a member and its destination without reading any file.</summary>
        public OriginalPackageMember(string id, string originalName, string outputName, OriginalArchiveRole role,
            OriginalMemberKind kind, uint flags, byte[] bytes, OriginalMemberProvenance provenance)
        { Id = id; OriginalName = originalName; OutputName = outputName; Role = role; Kind = kind; Flags = flags; Bytes = bytes; Provenance = provenance; }
    }

    /// <summary>The complete expected external-table identity, in original wire spelling.</summary>
    public sealed class OriginalExternalIdentity
    {
        /// <summary>Original temporary/asset-path string preceding the GUID.</summary>
        public string TemporaryName { get; }
        /// <summary>Original 16 wire GUID bytes as 32 hexadecimal characters, not a System.Guid string.</summary>
        public string GuidHex { get; }
        /// <summary>Original external type.</summary>
        public int Type { get; }
        /// <summary>Exact original path; normalized AssetsTools paths are not used.</summary>
        public string Path { get; }
        /// <summary>Declares all original external identity fields.</summary>
        public OriginalExternalIdentity(string temporaryName, string guidHex, int type, string path)
        { TemporaryName = temporaryName; GuidHex = guidHex; Type = type; Path = path; }
    }

    /// <summary>An expected referenced object in the explicitly selected dependency member.</summary>
    public sealed class OriginalDependencyTarget
    {
        /// <summary>Original target object ID.</summary>
        public long PathId { get; }
        /// <summary>Expected serialized class ID, verified against target bytes.</summary>
        public int ClassId { get; }
        /// <summary>Declares an original object ID and expected class.</summary>
        public OriginalDependencyTarget(long pathId, int classId) { PathId = pathId; ClassId = classId; }
    }

    /// <summary>Binds one consumer external slot to one exact supplied shared member.</summary>
    /// <remarks>Every consumer external needs exactly one binding. Every non-null pointer through it needs a declared target.
    /// Target class assertions establish static presence, not native assignability or reference ownership.</remarks>
    public sealed class OriginalExternalBinding
    {
        /// <summary>Source member key.</summary>
        public string SourceMemberId { get; }
        /// <summary>One-based original external-table index; never reordered.</summary>
        public int ExternalIndex { get; }
        /// <summary>Complete expected identity read from source bytes.</summary>
        public OriginalExternalIdentity Expected { get; }
        /// <summary>Exact shared destination member key.</summary>
        public string TargetMemberId { get; }
        /// <summary>Expected destination input/provenance SHA-256.</summary>
        public string TargetSha256 { get; }
        /// <summary>Explicit target object/type assertions for referenced IDs.</summary>
        public IReadOnlyList<OriginalDependencyTarget> Targets { get; }
        /// <summary>Requests only this consumer slot's GUID be changed to 16 zero bytes; paths/types stay unchanged.</summary>
        public bool ScopeGuidToZero { get; }
        /// <summary>Declares an external binding and optional scoped-GUID edit.</summary>
        public OriginalExternalBinding(string sourceMemberId, int externalIndex, OriginalExternalIdentity expected,
            string targetMemberId, string targetSha256, IReadOnlyList<OriginalDependencyTarget> targets, bool scopeGuidToZero)
        { SourceMemberId = sourceMemberId; ExternalIndex = externalIndex; Expected = expected; TargetMemberId = targetMemberId;
            TargetSha256 = targetSha256; Targets = targets; ScopeGuidToZero = scopeGuidToZero; }
    }

    /// <summary>Explicit original stream identity, owning field, range, and supplied output destination.</summary>
    /// <remarks>Supports exact class/type pairs Texture2D (28), Mesh (43), Cubemap (89), and Texture2DArray (187), with one
    /// embedded StreamingInfo and the exact m_StreamData.path field, or AudioClip (83) with one authentic root
    /// StreamedResource and m_Resource.m_Source, or VideoClip (329) with one authentic root StreamedResource
    /// and m_ExternalResources.m_Source. Nonterminal path fields are rebased by preserving their
    /// original serialized suffix byte-for-byte and verifying the embedded type-tree writer reproduces that exact splice.
    /// StreamingInfo offset is unsigned 32/64-bit and size is unsigned 32-bit. StreamedResource offset/size are unsigned
    /// 64-bit wire fields; length must fit this bounded UInt32 binding and the supplied member range. Other owners or schemas reject.</remarks>
    public sealed class OriginalStreamBinding
    {
        /// <summary>Owning consumer serialized member key.</summary>
        public string SourceMemberId { get; }
        /// <summary>Original owning object ID.</summary>
        public long ObjectPathId { get; }
        /// <summary>Expected owning class ID: 28 (Texture2D), 43 (Mesh), 83 (AudioClip), 89 (Cubemap), 187 (Texture2DArray), or 329 (VideoClip).</summary>
        public int ClassId { get; }
        /// <summary>Exact owning field path: m_StreamData.path, m_Resource.m_Source for AudioClip, or m_ExternalResources.m_Source for VideoClip.</summary>
        public string Field { get; }
        /// <summary>Exact original embedded resource path, not a texture or mesh name.</summary>
        public string OriginalPath { get; }
        /// <summary>Expected unchanged byte offset into the supplied original stream.</summary>
        public ulong Offset { get; }
        /// <summary>Expected unchanged byte length.</summary>
        public uint Size { get; }
        /// <summary>Supplied original stream member key.</summary>
        public string TargetMemberId { get; }
        /// <summary>Expected stream input/provenance SHA-256.</summary>
        public string TargetSha256 { get; }
        /// <summary>Explicit safe relative path which must join the owner's output directory to the supplied destination.</summary>
        public string OutputRelativePath { get; }
        /// <summary>Declares a validated stream reference and optional path rebase (equal paths perform no edit).</summary>
        public OriginalStreamBinding(string sourceMemberId, long objectPathId, int classId, string field, string originalPath,
            ulong offset, uint size, string targetMemberId, string targetSha256, string outputRelativePath)
        { SourceMemberId = sourceMemberId; ObjectPathId = objectPathId; ClassId = classId; Field = field; OriginalPath = originalPath;
            Offset = offset; Size = size; TargetMemberId = targetMemberId; TargetSha256 = targetSha256; OutputRelativePath = outputRelativePath; }
    }

    /// <summary>Explicit outer UnityFS convention and a storage-only mounted address prefix.</summary>
    public sealed class OriginalArchiveConvention
    {
        /// <summary>Outer archive format; genuine UnityFS versions 6 through 8 are supported with the declared flag conventions.</summary>
        public uint Version { get; }
        /// <summary>Original outer player/generation string, not an inner serialized version.</summary>
        public string GenerationVersion { get; }
        /// <summary>Original outer engine string, copied without changing inner versions.</summary>
        public string EngineVersion { get; }
        /// <summary>Outer data flags: versions 6 through 8 support 64 (uncompressed), 67 (LZ4HC directory before data), 194 (LZ4 directory at end), or 195 (LZ4HC directory at end); versions 7 and 8 also support 579 (LZ4HC directory before aligned data).</summary>
        public uint DataFlags { get; }
        /// <summary>Caller-selected namespace segment; no namespace is actually created.</summary>
        public string Namespace { get; }
        /// <summary>Safe relative mount prefix; no mount is performed.</summary>
        public string MountPrefix { get; }
        /// <summary>Declares the original outer convention and output address space.</summary>
        public OriginalArchiveConvention(uint version, string generationVersion, string engineVersion, uint dataFlags,
            string @namespace, string mountPrefix)
        { Version = version; GenerationVersion = generationVersion; EngineVersion = engineVersion; DataFlags = dataFlags;
            Namespace = @namespace; MountPrefix = mountPrefix; }
    }

    /// <summary>Bounded packaging input. List order determines member order in each output archive.</summary>
    /// <remarks>Supply the complete intended membership, including unknown members as Opaque. Build does not parse a parent
    /// bundle or certify that a caller supplied every historical member. Shared serialized members must have no externals
    /// or nonempty resource-stream references. All local non-null pointers require supplied targets; local PPtr&lt;Shader&gt;
    /// targets must have exact Shader class/type. Other native assignability and fallback-label resolution are not established.</remarks>
    public sealed class OriginalDependencyPackageRequest
    {
        /// <summary>Every supplied member, each emitted exactly once.</summary>
        public IReadOnlyList<OriginalPackageMember> Members { get; }
        /// <summary>Explicit consumer external bindings.</summary>
        public IReadOnlyList<OriginalExternalBinding> Externals { get; }
        /// <summary>Bindings for every nonempty supported consumer StreamingInfo, AudioClip StreamedResource or VideoClip StreamedResource reference.</summary>
        public IReadOnlyList<OriginalStreamBinding> Streams { get; }
        /// <summary>Shared original archive convention.</summary>
        public OriginalArchiveConvention Shared { get; }
        /// <summary>Consumer archive convention.</summary>
        public OriginalArchiveConvention Consumer { get; }
        /// <summary>Explicit offline-only opt-in to retain fonts and their closed, exclusively font-used dependency objects.
        /// Literal Font/$Font comparisons can be recorded as excluded only for verified class-128 targets; no alias,
        /// native assignability or runtime fulfillment is asserted. Non-font use of that closure rejects packaging.</summary>
        public bool PreserveFontsExcluded { get; }
        /// <summary>Explicit preview policy preserving Font records and exclusively font-used dependencies while
        /// allowing shared required non-font dependencies to convert. Typed TextMesh drawing is ignored only with
        /// separate native ownership. No font rendering, type alias or runtime admission is established.</summary>
        public bool PreserveFontRecords { get; }
        /// <summary>Declares all members, bindings and archive destinations.</summary>
        public OriginalDependencyPackageRequest(IReadOnlyList<OriginalPackageMember> members,
            IReadOnlyList<OriginalExternalBinding> externals, IReadOnlyList<OriginalStreamBinding> streams,
            OriginalArchiveConvention shared, OriginalArchiveConvention consumer)
            : this(members, externals, streams, shared, consumer, false) { }
        /// <summary>Declares offline storage with explicit font exclusion. All identity, hash, class, pointer,
        /// stream, preservation and resource checks still apply; overlapping non-font use rejects.</summary>
        public OriginalDependencyPackageRequest(IReadOnlyList<OriginalPackageMember> members,
            IReadOnlyList<OriginalExternalBinding> externals, IReadOnlyList<OriginalStreamBinding> streams,
            OriginalArchiveConvention shared, OriginalArchiveConvention consumer, bool preserveFontsExcluded)
            : this(members, externals, streams, shared, consumer, preserveFontsExcluded, false) { }
        /// <summary>Declares one explicit font policy. Whole-closure exclusion and Font-record preservation are
        /// mutually exclusive. All identity, binding, stream and preservation validation remains active.</summary>
        /// <exception cref="System.ArgumentException">Both font policies are enabled.</exception>
        public OriginalDependencyPackageRequest(IReadOnlyList<OriginalPackageMember> members,
            IReadOnlyList<OriginalExternalBinding> externals, IReadOnlyList<OriginalStreamBinding> streams,
            OriginalArchiveConvention shared, OriginalArchiveConvention consumer, bool preserveFontsExcluded, bool preserveFontRecords)
        {
            if (preserveFontsExcluded && preserveFontRecords)
                throw new System.ArgumentException("Choose either whole-closure font exclusion or Font-record preservation.");
            Members = members; Externals = externals; Streams = streams; Shared = shared; Consumer = consumer;
            PreserveFontsExcluded = preserveFontsExcluded; PreserveFontRecords = preserveFontRecords;
        }
    }

    /// <summary>Resource budgets, snapshotted before input copying. All limits must be positive.</summary>
    public sealed class OriginalDependencyPackageLimits
    {
        /// <summary>Aggregate supplied byte limit (default 256 MiB).</summary>
        public int MaximumInputBytes { get; set; } = 256 * 1024 * 1024;
        /// <summary>Aggregate expanded output member limit (default 512 MiB); no compressed input is accepted.</summary>
        public int MaximumExpandedBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Aggregate output archive limit including compression overhead (default 512 MiB).</summary>
        public int MaximumOutputBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Total member limit (default 1024).</summary>
        public int MaximumMembers { get; set; } = 1024;
        /// <summary>Per-member object limit (default 65536).</summary>
        public int MaximumObjectsPerMember { get; set; } = 65536;
        /// <summary>Per-object visited field/complex-array-element budget (default 2 million); fixed-width primitive arrays use bounded raw spans.</summary>
        public int MaximumFieldsPerObject { get; set; } = 2000000;
    }

    /// <summary>A verified binding, including exact GUID before/after and supplied destination.</summary>
    public sealed class OriginalExternalBindingRecord
    {
        /// <summary>Source key.</summary>
        public string SourceMemberId { get; internal set; }
        /// <summary>Unchanged one-based file index.</summary>
        public int ExternalIndex { get; internal set; }
        /// <summary>Complete original identity.</summary>
        public OriginalExternalIdentity Before { get; internal set; }
        /// <summary>Complete emitted identity.</summary>
        public OriginalExternalIdentity After { get; internal set; }
        /// <summary>Absolute GUID span start in the serialized member; length is 16.</summary>
        public int GuidOffset { get; internal set; }
        /// <summary>Exact supplied target key.</summary>
        public string TargetMemberId { get; internal set; }
        /// <summary>Verified target input hash.</summary>
        public string TargetSha256 { get; internal set; }
        /// <summary>Storage address of the supplied destination, not an executed mount.</summary>
        public string DestinationAddress { get; internal set; }
        /// <summary>Verified object/type assertions in the destination.</summary>
        public IReadOnlyList<OriginalDependencyTarget> Targets { get; internal set; }
    }

    /// <summary>A proved stream join and exact allowed string delta.</summary>
    public sealed class OriginalStreamBindingRecord
    {
        /// <summary>Owning member key.</summary>
        public string SourceMemberId { get; internal set; }
        /// <summary>Owning object ID.</summary>
        public long ObjectPathId { get; internal set; }
        /// <summary>Owning class.</summary>
        public int ClassId { get; internal set; }
        /// <summary>Owning field path.</summary>
        public string Field { get; internal set; }
        /// <summary>Exact original path.</summary>
        public string BeforePath { get; internal set; }
        /// <summary>Exact emitted path.</summary>
        public string AfterPath { get; internal set; }
        /// <summary>Original/emitted unchanged stream offset.</summary>
        public ulong Offset { get; internal set; }
        /// <summary>Original/emitted unchanged stream size.</summary>
        public uint Size { get; internal set; }
        /// <summary>Destination stream key.</summary>
        public string TargetMemberId { get; internal set; }
        /// <summary>Verified full stream hash.</summary>
        public string TargetSha256 { get; internal set; }
        /// <summary>Verified referenced-range hash.</summary>
        public string RangeSha256 { get; internal set; }
        /// <summary>Exact joined storage destination.</summary>
        public string DestinationAddress { get; internal set; }
        /// <summary>Object-relative original encoded string span start.</summary>
        public int StringOffset { get; internal set; }
        /// <summary>Original encoded length including 32-bit length and alignment.</summary>
        public int BeforeStringBytes { get; internal set; }
        /// <summary>Emitted encoded length including 32-bit length and alignment.</summary>
        public int AfterStringBytes { get; internal set; }
    }

    /// <summary>One exact storage relocation/envelope edit required by a path-length change.</summary>
    public sealed class OriginalStorageEditRecord
    {
        /// <summary>Member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Header.fileSize or object-table.offset/size; not an asset-semantic edit.</summary>
        public string Field { get; internal set; }
        /// <summary>Absolute metadata/header offset.</summary>
        public int Offset { get; internal set; }
        /// <summary>Exact original wire bytes.</summary>
        public string BeforeHex { get; internal set; }
        /// <summary>Exact emitted wire bytes.</summary>
        public string AfterHex { get; internal set; }
    }

    /// <summary>Preservation of one original object identity and payload.</summary>
    public sealed class OriginalObjectPreservationRecord
    {
        /// <summary>Original/emitted ID.</summary>
        public long PathId { get; internal set; }
        /// <summary>Original/emitted serialized class.</summary>
        public int ClassId { get; internal set; }
        /// <summary>Original/emitted type-table index.</summary>
        public int TypeIndex { get; internal set; }
        /// <summary>Original data-relative offset.</summary>
        public long BeforeOffset { get; internal set; }
        /// <summary>Emitted data-relative offset.</summary>
        public long AfterOffset { get; internal set; }
        /// <summary>Original payload size.</summary>
        public uint BeforeBytes { get; internal set; }
        /// <summary>Emitted payload size.</summary>
        public uint AfterBytes { get; internal set; }
        /// <summary>Original raw payload hash.</summary>
        public string BeforeSha256 { get; internal set; }
        /// <summary>Emitted raw payload hash.</summary>
        public string AfterSha256 { get; internal set; }
        /// <summary>True unless this object's explicitly bound terminal stream path changed.</summary>
        public bool RawExact { get; internal set; }
    }

    /// <summary>Preserved original data-gap bytes, with any separately added alignment zeros.</summary>
    public sealed class OriginalGapPreservationRecord
    {
        /// <summary>Original gap absolute start.</summary>
        public int BeforeOffset { get; internal set; }
        /// <summary>Emitted gap absolute start.</summary>
        public int AfterOffset { get; internal set; }
        /// <summary>Count of original bytes copied exactly.</summary>
        public int Bytes { get; internal set; }
        /// <summary>Hash of original/copied bytes.</summary>
        public string Sha256 { get; internal set; }
        /// <summary>Separate new zero bytes after this gap, solely for eight-byte object alignment.</summary>
        public int AddedAlignmentBytes { get; internal set; }
    }

    /// <summary>Member identity, inner version interpretation, and complete raw preservation records.</summary>
    public sealed class OriginalMemberPreservationRecord
    {
        /// <summary>Caller member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Original member identity.</summary>
        public string OriginalName { get; internal set; }
        /// <summary>Emitted archive name.</summary>
        public string OutputName { get; internal set; }
        /// <summary>Destination archive.</summary>
        public OriginalArchiveRole Role { get; internal set; }
        /// <summary>Copied directory flags.</summary>
        public uint Flags { get; internal set; }
        /// <summary>Caller lineage assertion, not certified authenticity.</summary>
        public string ProvenanceAssertion { get; internal set; }
        /// <summary>Verified supplied member hash.</summary>
        public string BeforeSha256 { get; internal set; }
        /// <summary>Verified extracted emitted member hash.</summary>
        public string AfterSha256 { get; internal set; }
        /// <summary>Actual unmodified inner Unity version, or null for nonserialized members.</summary>
        public string UnityVersion { get; internal set; }
        /// <summary>Actual inner format (22), or zero for nonserialized members.</summary>
        public uint Format { get; internal set; }
        /// <summary>Actual unchanged inner target, or zero for nonserialized members.</summary>
        public uint TargetPlatform { get; internal set; }
        /// <summary>Complete object-table order and payload records.</summary>
        public IReadOnlyList<OriginalObjectPreservationRecord> Objects { get; internal set; }
        /// <summary>Data gaps and tail; metadata-to-data padding is copied with the raw prefix.</summary>
        public IReadOnlyList<OriginalGapPreservationRecord> Gaps { get; internal set; }
    }

    /// <summary>An unresolved literal font type comparison, explicitly EXCLUDED rather than validated as equivalent.</summary>
    public sealed class OriginalFontTypeExclusionRecord
    {
        /// <summary>Owning member, original object and exact field path.</summary>
        public string SourceMemberId { get; internal set; }
        /// <summary>Original owning object ID.</summary>
        public long OwnerPathId { get; internal set; }
        /// <summary>Unchanged literal pointer field path.</summary>
        public string Field { get; internal set; }
        /// <summary>Unchanged file ordinal (zero is local).</summary>
        public int FileIndex { get; internal set; }
        /// <summary>Original literal expected target type; not normalized.</summary>
        public string ExpectedType { get; internal set; }
        /// <summary>Original literal target root type; not normalized.</summary>
        public string ActualType { get; internal set; }
        /// <summary>Verified supplied destination key.</summary>
        public string TargetMemberId { get; internal set; }
        /// <summary>Verified original target ID.</summary>
        public long TargetPathId { get; internal set; }
        /// <summary>Verified class 128, including the declared external binding class where applicable.</summary>
        public int TargetClassId { get; internal set; }
        /// <summary>Always EXCLUDED; not proof of type assignability or font rendering.</summary>
        public string Status => "EXCLUDED";
    }

    /// <summary>A whole object protected by the original font-use pointer closure, in member/object-table order.</summary>
    public sealed class OriginalFontObjectExclusionRecord
    {
        /// <summary>Supplied member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Output archive member identity.</summary>
        public string MemberName { get; internal set; }
        /// <summary>Destination archive role.</summary>
        public OriginalArchiveRole Archive { get; internal set; }
        /// <summary>Original object ID.</summary>
        public long PathId { get; internal set; }
        /// <summary>Original serialized class.</summary>
        public int ClassId { get; internal set; }
        /// <summary>Whole original payload hash before packaging.</summary>
        public string BeforeSha256 { get; internal set; }
        /// <summary>Verified exact whole packaged payload hash.</summary>
        public string AfterSha256 { get; internal set; }
        /// <summary>Always EXCLUDED; the original object is stored, not converted or runtime-admitted.</summary>
        public string Status => "EXCLUDED";
    }

    /// <summary>Atomic offline storage output, separate from BundleConversionResult and runtime admission.</summary>
    /// <remarks>Archives are new caller-owned mutable buffers. Mutating them invalidates these receipts. No shaders are
    /// converted; original programs remain exact. Availability proves neither dependency closure nor native loading,
    /// execution, stream opening, ownership, lifetimes, rendering, SPI correctness, or asset recovery.</remarks>
    public sealed class OriginalDependencyPackage
    {
        /// <summary>New shared-original UnityFS archive bytes.</summary>
        public byte[] SharedArchiveBytes { get; internal set; }
        /// <summary>New consumer UnityFS archive bytes.</summary>
        public byte[] ConsumerArchiveBytes { get; internal set; }
        /// <summary>SHA-256 of the shared archive.</summary>
        public string SharedArchiveSha256 { get; internal set; }
        /// <summary>SHA-256 of the consumer archive.</summary>
        public string ConsumerArchiveSha256 { get; internal set; }
        /// <summary>Storage-only shared address prefix.</summary>
        public string SharedAddressPrefix { get; internal set; }
        /// <summary>Storage-only consumer address prefix.</summary>
        public string ConsumerAddressPrefix { get; internal set; }
        /// <summary>Member/payload preservation evidence.</summary>
        public IReadOnlyList<OriginalMemberPreservationRecord> Members { get; internal set; }
        /// <summary>Binding records in source member/external-table order; no loading is performed.</summary>
        public IReadOnlyList<OriginalExternalBindingRecord> Externals { get; internal set; }
        /// <summary>Stream identities, ranges and exact path changes.</summary>
        public IReadOnlyList<OriginalStreamBindingRecord> Streams { get; internal set; }
        /// <summary>Necessary storage offset/size edits, separate from semantic reference edits.</summary>
        public IReadOnlyList<OriginalStorageEditRecord> StorageEdits { get; internal set; }
        /// <summary>Unresolved literal font comparisons, separate from non-font validation and preservation evidence.</summary>
        public IReadOnlyList<OriginalFontTypeExclusionRecord> FontTypeExclusions { get; internal set; }
        /// <summary>Successful output explicitly retained Font records and converted all shared non-font demand.
        /// This permits scoped ignored-text preview ownership; it supplies no font rendering or runtime admission.</summary>
        public bool FontRecordsPreserved => SharedArchiveBytes != null && ConsumerArchiveBytes != null && fontRecordsPolicySelected;
        internal bool fontRecordsPolicySelected;
        /// <summary>Verified exact font/font-only closure objects. Empty in default strict mode.</summary>
        public IReadOnlyList<OriginalFontObjectExclusionRecord> FontExcludedObjects { get; internal set; }
        /// <summary>True when original font-use objects are explicitly excluded from conversion, not recovered.</summary>
        public bool FontExcluded => FontExcludedObjects.Count != 0;
        /// <summary>Always false; this package does not fulfill native runtime requirements.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal OriginalDependencyPackage() { }
    }
}
