using System.Collections.Generic;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>One explicit authentic serialized-type record for a missing original embedded tree.</summary>
    /// <remarks>The ordinal selects the original type, never a class or Shader name alone. The caller asserts the
    /// source format/version/platform qualification. The preparer checks the record hash and complete original prefix.
    /// Hash agreement does not prove the assertion's authenticity.</remarks>
    public sealed class OriginalTypeTreeRecord
    {
        /// <summary>Zero-based original type-table ordinal.</summary>
        public int TypeIndex { get; }
        /// <summary>Qualified source serialized format and supplied record wire layout (21 in this increment).</summary>
        public uint SourceFormat { get; }
        /// <summary>Exact original inner Unity version for which the record was qualified.</summary>
        public string UnityVersion { get; }
        /// <summary>Exact original target platform for which the record was qualified.</summary>
        public uint TargetPlatform { get; }
        /// <summary>Complete native type record: original identity prefix, embedded tree and dependency vector.</summary>
        public byte[] Bytes { get; }
        /// <summary>Caller lineage assertion and SHA-256 of the complete supplied record.</summary>
        public OriginalMemberProvenance Provenance { get; }
        /// <summary>Declares one qualified record and its exact original ordinal.</summary>
        public OriginalTypeTreeRecord(int typeIndex, uint sourceFormat, string unityVersion, uint targetPlatform,
            byte[] bytes, OriginalMemberProvenance provenance)
        { TypeIndex = typeIndex; SourceFormat = sourceFormat; UnityVersion = unityVersion;
            TargetPlatform = targetPlatform; Bytes = bytes; Provenance = provenance; }
    }

    /// <summary>Original serialized bytes and optional explicit authentic tree records.</summary>
    public sealed class OriginalDependencyPreparationRequest
    {
        /// <summary>Original standalone serialized bytes, not compressed bundle bytes.</summary>
        public byte[] Bytes { get; }
        /// <summary>Caller original lineage assertion and expected source SHA-256.</summary>
        public OriginalMemberProvenance Provenance { get; }
        /// <summary>Explicit missing-tree records, or null/empty when embedded trees already exist.</summary>
        public IReadOnlyList<OriginalTypeTreeRecord> TypeTrees { get; }
        /// <summary>Declares the source and optional qualified records without opening any file.</summary>
        public OriginalDependencyPreparationRequest(byte[] bytes, OriginalMemberProvenance provenance,
            IReadOnlyList<OriginalTypeTreeRecord> typeTrees = null)
        { Bytes = bytes; Provenance = provenance; TypeTrees = typeTrees; }
    }

    /// <summary>Positive preparation budgets, copied before input allocation.</summary>
    public sealed class OriginalDependencyPreparationLimits
    {
        /// <summary>Aggregate original and supplied record bytes (default 256 MiB).</summary>
        public int MaximumInputBytes { get; set; } = 256 * 1024 * 1024;
        /// <summary>Single prepared serialized output byte limit (default 512 MiB).</summary>
        public int MaximumOutputBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Original/output object count limit (default 65536).</summary>
        public int MaximumObjects { get; set; } = 65536;
    }

    /// <summary>Exact type identity, original wire storage, and any qualified-record insertion.</summary>
    public sealed class OriginalPreparationTypeRecord
    {
        /// <summary>Preserved original ordinal.</summary>
        public int TypeIndex { get; internal set; }
        /// <summary>Preserved original class ID.</summary>
        public int ClassId { get; internal set; }
        /// <summary>Preserved original stripped flag.</summary>
        public bool IsStripped { get; internal set; }
        /// <summary>Preserved original signed script index, including -1.</summary>
        public short ScriptTypeIndex { get; internal set; }
        /// <summary>Preserved original script ID wire bytes as hex, or null when absent.</summary>
        public string ScriptIdHex { get; internal set; }
        /// <summary>Preserved original type hash wire bytes as hex.</summary>
        public string TypeHashHex { get; internal set; }
        /// <summary>Absolute original type record start.</summary>
        public int SourceOffset { get; internal set; }
        /// <summary>Original type record byte length.</summary>
        public int SourceBytes { get; internal set; }
        /// <summary>Absolute prepared type record start.</summary>
        public int OutputOffset { get; internal set; }
        /// <summary>Prepared type record byte length.</summary>
        public int OutputBytes { get; internal set; }
        /// <summary>Complete authoritative original identity-prefix hash.</summary>
        public string OriginalPrefixSha256 { get; internal set; }
        /// <summary>Original raw type-record hash.</summary>
        public string SourceSha256 { get; internal set; }
        /// <summary>Prepared raw type-record hash.</summary>
        public string OutputSha256 { get; internal set; }
        /// <summary>True only when the input lacked trees and a qualified record supplied this suffix.</summary>
        public bool TreeInserted { get; internal set; }
        /// <summary>Verified complete supplied record hash, or null for an existing authoritative embedded tree.</summary>
        public string SuppliedRecordSha256 { get; internal set; }
        /// <summary>Caller record lineage assertion, or null for an existing embedded tree.</summary>
        public string SuppliedRecordAssertion { get; internal set; }
    }

    /// <summary>One exact copied or changed envelope span, including insertion and offset widening.</summary>
    public sealed class OriginalPreparationSpanRecord
    {
        /// <summary>Header, Copied, TreeFlag, TreeInsertion, NodeReferenceHash, TypeDependencies, ReferenceTypes,
        /// ObjectOffsetWidening, MetadataAlignment or DataAlignment.</summary>
        public string Operation { get; internal set; }
        /// <summary>Original absolute start; -1 denotes newly inserted bytes.</summary>
        public int SourceOffset { get; internal set; }
        /// <summary>Original span length; zero denotes insertion.</summary>
        public int SourceBytes { get; internal set; }
        /// <summary>Prepared absolute start.</summary>
        public int OutputOffset { get; internal set; }
        /// <summary>Prepared span length.</summary>
        public int OutputBytes { get; internal set; }
        /// <summary>Hash of original span, or null for insertion.</summary>
        public string SourceSha256 { get; internal set; }
        /// <summary>Hash of prepared span.</summary>
        public string OutputSha256 { get; internal set; }
    }

    /// <summary>A new genuine format22 serialized member plus complete preparation/preservation receipts.</summary>
    /// <remarks>New caller-owned mutable bytes can feed OriginalPackageMember. Mutating them invalidates these receipts.
    /// This result establishes storage preparation, not authenticity, shader conversion, dependency closure, native loading,
    /// execution, reference ownership/lifetime, URP/SPI rendering or recovery.</remarks>
    public sealed class OriginalDependencyPreparation
    {
        /// <summary>New format22 bytes; already prepared supported inputs are copied exactly.</summary>
        public byte[] SerializedBytes { get; internal set; }
        /// <summary>Verified original input hash.</summary>
        public string SourceSha256 { get; internal set; }
        /// <summary>Verified complete prepared member hash.</summary>
        public string OutputSha256 { get; internal set; }
        /// <summary>Original caller lineage assertion.</summary>
        public string SourceProvenanceAssertion { get; internal set; }
        /// <summary>Actual original serialized format.</summary>
        public uint SourceFormat { get; internal set; }
        /// <summary>Actual prepared format (22).</summary>
        public uint OutputFormat { get; internal set; }
        /// <summary>Exact unchanged inner Unity version.</summary>
        public string UnityVersion { get; internal set; }
        /// <summary>Exact unchanged target platform.</summary>
        public uint TargetPlatform { get; internal set; }
        /// <summary>Exact original header bytes as hex.</summary>
        public string SourceHeaderHex { get; internal set; }
        /// <summary>Exact prepared header bytes as hex.</summary>
        public string OutputHeaderHex { get; internal set; }
        /// <summary>Original metadata size excluding header.</summary>
        public int SourceMetadataBytes { get; internal set; }
        /// <summary>Prepared metadata size excluding header.</summary>
        public int OutputMetadataBytes { get; internal set; }
        /// <summary>Original absolute data origin.</summary>
        public int SourceDataOffset { get; internal set; }
        /// <summary>Prepared absolute data origin.</summary>
        public int OutputDataOffset { get; internal set; }
        /// <summary>Complete unchanged original data-region byte length, including gaps and tail.</summary>
        public int DataRegionBytes { get; internal set; }
        /// <summary>Hash of the complete original/prepared data region.</summary>
        public string DataRegionSha256 { get; internal set; }
        /// <summary>Exact type identity and supplied-record receipts, in original order.</summary>
        public IReadOnlyList<OriginalPreparationTypeRecord> Types { get; internal set; }
        /// <summary>Every original object identity and unchanged raw payload, in original table order.</summary>
        public IReadOnlyList<OriginalObjectPreservationRecord> Objects { get; internal set; }
        /// <summary>Exact original data gaps/tail, with no added object alignment.</summary>
        public IReadOnlyList<OriginalGapPreservationRecord> Gaps { get; internal set; }
        /// <summary>Exact envelope copying/insertion/widening/alignment spans, including original pre-data padding.</summary>
        public IReadOnlyList<OriginalPreparationSpanRecord> Spans { get; internal set; }
        internal OriginalDependencyPreparation() { }
    }
}
