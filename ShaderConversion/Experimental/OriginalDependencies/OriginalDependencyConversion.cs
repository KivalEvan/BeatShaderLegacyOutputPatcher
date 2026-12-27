using System.Collections.Generic;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Maps one exact original UnityFS directory entry; payload bytes always come from the parent archive.</summary>
    public sealed class OriginalConsumerMember
    {
        /// <summary>Original zero-based directory ordinal.</summary>
        public int DirectoryIndex { get; }
        /// <summary>Exact original directory name.</summary>
        public string OriginalName { get; }
        /// <summary>Exact original directory flags.</summary>
        public uint Flags { get; }
        /// <summary>Caller-selected binding key.</summary>
        public string Id { get; }
        /// <summary>Selected output name; cannot introduce additional members.</summary>
        public string OutputName { get; }
        /// <summary>Storage kind, agreeing with original serialized flag 4.</summary>
        public OriginalMemberKind Kind { get; }
        /// <summary>Qualified missing-tree records, or null for embedded trees/nonserialized entries.</summary>
        public IReadOnlyList<OriginalTypeTreeRecord> TypeTrees { get; }
        /// <summary>Declares identity and destination without supplying reconstructed consumer bytes.</summary>
        public OriginalConsumerMember(int directoryIndex, string originalName, uint flags, string id,
            string outputName, OriginalMemberKind kind, IReadOnlyList<OriginalTypeTreeRecord> typeTrees = null)
        { DirectoryIndex = directoryIndex; OriginalName = originalName; Flags = flags; Id = id; OutputName = outputName; Kind = kind; TypeTrees = typeTrees; }
    }

    /// <summary>An explicitly supplied original shared serialized resource, before preparation.</summary>
    public sealed class OriginalSharedResource
    {
        /// <summary>Caller-selected binding key.</summary>
        public string Id { get; }
        /// <summary>Original external-table path identifying this resource.</summary>
        public string OriginalName { get; }
        /// <summary>Selected shared archive member name.</summary>
        public string OutputName { get; }
        /// <summary>Original directory flags including serialized flag 4.</summary>
        public uint Flags { get; }
        /// <summary>Original bytes/provenance and any qualified authentic tree records.</summary>
        public OriginalDependencyPreparationRequest Source { get; }
        /// <summary>Declares an original resource, not an already-converted replacement Shader.</summary>
        public OriginalSharedResource(string id, string originalName, string outputName, uint flags, OriginalDependencyPreparationRequest source)
        { Id = id; OriginalName = originalName; OutputName = outputName; Flags = flags; Source = source; }
    }

    /// <summary>A source-facing external binding. Its hash means original supplied bytes, NOT prepared bytes.</summary>
    public sealed class OriginalSourceExternalBinding
    {
        /// <summary>Consumer source key.</summary>
        public string SourceMemberId { get; }
        /// <summary>Original one-based external ordinal.</summary>
        public int ExternalIndex { get; }
        /// <summary>Complete original wire identity.</summary>
        public OriginalExternalIdentity Expected { get; }
        /// <summary>Explicit shared target key.</summary>
        public string TargetMemberId { get; }
        /// <summary>SHA-256 of the ORIGINAL supplied shared bytes; validated before remapping to the verified preparation hash.</summary>
        public string TargetSourceSha256 { get; }
        /// <summary>Explicit referenced IDs/classes, checked by the existing package builder.</summary>
        public IReadOnlyList<OriginalDependencyTarget> Targets { get; }
        /// <summary>Explicitly scopes only this GUID to zero.</summary>
        public bool ScopeGuidToZero { get; }
        /// <summary>Declares a source-hash-bound external relationship.</summary>
        public OriginalSourceExternalBinding(string sourceMemberId, int externalIndex, OriginalExternalIdentity expected,
            string targetMemberId, string targetSourceSha256, IReadOnlyList<OriginalDependencyTarget> targets, bool scopeGuidToZero)
        { SourceMemberId = sourceMemberId; ExternalIndex = externalIndex; Expected = expected; TargetMemberId = targetMemberId;
            TargetSourceSha256 = targetSourceSha256; Targets = targets; ScopeGuidToZero = scopeGuidToZero; }
    }

    /// <summary>Offline composition input. Every original consumer directory entry needs exactly one identity mapping.</summary>
    public sealed class OriginalDependencyConversionRequest
    {
        /// <summary>Actual original UnityFS bytes, snapshotted during Convert.</summary>
        public byte[] ConsumerArchiveBytes { get; }
        /// <summary>Original parent archive assertion and SHA-256.</summary>
        public OriginalMemberProvenance ConsumerProvenance { get; }
        /// <summary>Complete directory mapping; caller list order does not reorder the original archive.</summary>
        public IReadOnlyList<OriginalConsumerMember> ConsumerMembers { get; }
        /// <summary>Explicit original shared resources, in selected shared directory order. An empty list selects a valid empty shared archive.</summary>
        public IReadOnlyList<OriginalSharedResource> SharedResources { get; }
        /// <summary>Original-source-hash bindings; storage does not waive Shader dependency guards.</summary>
        public IReadOnlyList<OriginalSourceExternalBinding> Externals { get; }
        /// <summary>Explicit original stream joins; target hashes mean original extracted stream bytes, which never change.</summary>
        public IReadOnlyList<OriginalStreamBinding> Streams { get; }
        /// <summary>Explicit supported shared outer convention.</summary>
        public OriginalArchiveConvention SharedConvention { get; }
        /// <summary>Consumer namespace; actual outer version/flags/strings come exclusively from input.</summary>
        public string ConsumerNamespace { get; }
        /// <summary>Storage-only mount prefix; no mount or runtime operation occurs.</summary>
        public string ConsumerMountPrefix { get; }
        /// <summary>Declares original input, complete membership and explicit bindings.</summary>
        public OriginalDependencyConversionRequest(byte[] consumerArchiveBytes, OriginalMemberProvenance consumerProvenance,
            IReadOnlyList<OriginalConsumerMember> consumerMembers, IReadOnlyList<OriginalSharedResource> sharedResources,
            IReadOnlyList<OriginalSourceExternalBinding> externals, IReadOnlyList<OriginalStreamBinding> streams,
            OriginalArchiveConvention sharedConvention, string consumerNamespace, string consumerMountPrefix)
        { ConsumerArchiveBytes = consumerArchiveBytes; ConsumerProvenance = consumerProvenance; ConsumerMembers = consumerMembers;
            SharedResources = sharedResources; Externals = externals; Streams = streams; SharedConvention = sharedConvention;
            ConsumerNamespace = consumerNamespace; ConsumerMountPrefix = consumerMountPrefix; }
    }

    /// <summary>Positive resource limits and conservative policy, copied once before allocation.</summary>
    public sealed class OriginalDependencyConversionOptions
    {
        /// <summary>Optional existing URP tag additions. False preserves original tags.</summary>
        public bool AddUrpTags { get; set; }
        /// <summary>Explicit opt-in to preserve unsupported Shaders, including an all-unsupported auxiliary archive. Default false.</summary>
        public bool AllowPartialConversion { get; set; }
        /// <summary>Graph-only opt-in to keep an unnamed, programless consumer Shader as an explicit local hold
        /// when its only incoming references are local AssetBundle catalog/preload entries. Stored Shader
        /// dependencies and Material references still require conversion. No fallback or runtime admission is implied.</summary>
        public bool PreserveIsolatedProgramlessShaders { get; set; }
        /// <summary>Graph-only opt-in. Retain a programless, dependency-free local Shader used solely through
        /// Materials as an explicit hold. Only a projected closure excluding all held references can be drawn.</summary>
        public bool HoldProgramlessMaterialShaders { get; set; }
        /// <summary>Explicit offline-only font exclusion. Preserve all original fonts and their exclusively font-used
        /// pointer closure without converting its Shaders. Verified class-128 Font/$Font comparisons are reported as
        /// EXCLUDED, never aliases. Drawable non-font overlap rejects. Source-proven geometryless renderer slots retain
        /// exact bindings without an executable; native use needs a guarded no-geometry owner lifetime.
        /// Default false retains strict behavior; runtime remains blocked.</summary>
        public bool PreserveFontsExcluded { get; set; }
        /// <summary>Explicit preview policy preserving whole Font records and exclusively font-used dependencies.
        /// Shared dependencies required by non-font owners remain eligible for conversion. Exact TextMesh-owned
        /// Material edges are ignored font draws; native use requires independently guarded suppression ownership.
        /// Font/$Font comparisons remain excluded, not aliases. No font rendering or runtime admission is supplied.
        /// Default false. Cannot be combined with PreserveFontsExcluded, whose whole-closure contract is unchanged.</summary>
        public bool PreserveFontRecords { get; set; }
        /// <summary>Graph-only opt-in to convert stored programs when a named fallback has no stored or parsed dependency roots.
        /// Default false retains rejection. The fallback name and warning flag remain unchanged and are reported as unfulfilled;
        /// no fallback Shader, replacement, native pass service, or runtime admission is supplied.</summary>
        public bool PreserveUnresolvedNamedFallbacks { get; set; }
        /// <summary>Graph-only opt-in to select the separately supplied URP 17.3 stock approximation pack for Toon/Basic,
        /// Transparent and Hidden/Shader Graph/FallbackError. Default false. Main programs, properties and stored fallback
        /// declarations remain unchanged; missing custom or unknown fallbacks remain unresolved.</summary>
        /// <remarks>The report specifies the replacement contract. This does not load the pack, link native Shader objects,
        /// schedule inherited passes or grant runtime admission. Appearance can differ when a replacement fallback is used.</remarks>
        public bool UseStockUrpFallbackApproximations { get; set; }
        /// <summary>Graph-only opt-in to retain opaque parsed dependency labels without object roots in recognized
        /// nonplayer Shader storage. Default false. All stored owner programs must convert.</summary>
        /// <remarks>Labels remain byte-exact and carry mandatory unfulfilled association and execution requirements.
        /// No label-to-object pairing, pass operation, fallback replacement or runtime admission is inferred.</remarks>
        public bool PreserveUnresolvedParsedDependencies { get; set; }
        /// <summary>Graph-only opt-in to derive point-output hull programs when the stored tessellator emits
        /// triangles into a geometry stage that requires points. Default false retains strict rejection.</summary>
        /// <remarks>Original programs remain unchanged. The report identifies each derived program and the
        /// topology approximation, which can change geometry density and placement. No native execution or
        /// runtime admission is supplied; all other stage and selector contracts must still qualify.</remarks>
        public bool AllowTessellationPointTopologyApproximation { get; set; }
        /// <summary>Explicit graph-only opt-in to repair a sole canonical SPI vertex literal-zero rasterizer layer
        /// to genuine physical-instance parity. Default false preserves strict source behavior.</summary>
        /// <remarks>The separately marked derivative changes odd-instance target layer0 to1. All other original
        /// instructions, headers, native bindings, pass state and fragment math remain unchanged. Complete source
        /// cohorts and unused fragment layer inputs must qualify. No native inputs, provider or runtime admission are supplied.</remarks>
        public bool AllowOriginalSpiLayerParityRepair { get; set; }
        /// <summary>Explicit graph-only compatibility choice to bound a qualified opaque camera Float3[2] lookup to raw selectors0/1.
        /// Default false preserves the original native-view requirement.</summary>
        /// <remarks>Outside-element selectors return zero, including negative-NaN wrap reads into hidden native rows.
        /// Original programs remain unchanged; only a separately reported derivative changes. This does not grant native admission.</remarks>
        public bool AllowOriginalSpiTwoElementArrayBoundsRepair { get; set; }
        /// <summary>Aggregate compressed consumer, original shared and authentic record bytes. Default 256 MiB.</summary>
        public int MaximumInputBytes { get; set; } = 256 * 1024 * 1024;
        /// <summary>Aggregate expanded source/prepared/bound/final membership bound per stage. Default 512 MiB; not a process-memory bound.</summary>
        public int MaximumExpandedBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Aggregate bound/final archive pair bound per stage. Default 512 MiB.</summary>
        public int MaximumOutputBytes { get; set; } = 512 * 1024 * 1024;
        /// <summary>Total consumer plus shared members. Default 1024.</summary>
        public int MaximumMembers { get; set; } = 1024;
        /// <summary>Per serialized member objects. Default 65,536.</summary>
        public int MaximumObjectsPerMember { get; set; } = 65536;
        /// <summary>Per-object visited field/complex-array budget. Default two million.</summary>
        public int MaximumFieldsPerObject { get; set; } = 2000000;
    }

    /// <summary>Diagnostic with archive, stage and exact member/Shader identity when known.</summary>
    public sealed class OriginalConversionDiagnostic
    {
        /// <summary>Failed or analyzing pipeline stage.</summary>
        public string Stage { get; internal set; }
        /// <summary>Archive role when known, otherwise null.</summary>
        public OriginalArchiveRole? Archive { get; internal set; }
        /// <summary>Caller member key when known.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Exact serialized member identity when known.</summary>
        public string MemberName { get; internal set; }
        /// <summary>Original Shader object ID when known.</summary>
        public long? ShaderPathId { get; internal set; }
        /// <summary>Machine-readable failure or partial-output category.</summary>
        public string Code { get; internal set; }
        /// <summary>Actionable rejection reason, not a recovery assertion.</summary>
        public string Message { get; internal set; }
        /// <summary>Immutable operation identity when supplied by the graph coordinator; otherwise null.</summary>
        public ShaderConversionLocation Location { get; internal set; }
        /// <summary>Actual source object identity when operation context is available; member/archive operations return null.</summary>
        public long? ObjectPathId => Location?.ObjectPathId ?? ShaderPathId;
        /// <summary>Rejected routes in actual selection order, including their nested rejections. No rejected report grants support.</summary>
        public IReadOnlyList<ShaderRuleAttempt> RuleAttempts { get; internal set; } = System.Array.Empty<ShaderRuleAttempt>();
    }

    /// <summary>Qualified Shader payload producer report; never itself authorizes final output or runtime admission.</summary>
    public sealed class OriginalShaderConversionRecord
    {
        /// <summary>Archive containing this Shader.</summary>
        public OriginalArchiveRole Archive { get; internal set; }
        /// <summary>Caller-selected original member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Exact output member name.</summary>
        public string MemberName { get; internal set; }
        /// <summary>Existing qualified conversion report including original Shader ID and mandatory runtime requirements.
        /// On rejection this reports analysis only, not committed output.</summary>
        public ShaderConversionReport Report { get; internal set; }
    }

    /// <summary>Member lineage across distinct original, prepared, bound and final conversion stages.</summary>
    public sealed class OriginalConversionMemberRecord
    {
        /// <summary>Caller-selected key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Exact source identity.</summary>
        public string OriginalName { get; internal set; }
        /// <summary>Selected emitted identity.</summary>
        public string OutputName { get; internal set; }
        /// <summary>Destination source role. SharedOriginal resources can gain qualified variants at the final conversion stage.</summary>
        public OriginalArchiveRole Archive { get; internal set; }
        /// <summary>Unchanged directory flags.</summary>
        public uint Flags { get; internal set; }
        /// <summary>Caller lineage assertion, or verified original parent archive membership assertion.</summary>
        public string SourceProvenanceAssertion { get; internal set; }
        /// <summary>Verified original extracted/supplied bytes hash.</summary>
        public string SourceSha256 { get; internal set; }
        /// <summary>Verified prepared storage hash.</summary>
        public string PreparedSha256 { get; internal set; }
        /// <summary>Verified explicitly bound member hash, or null before binding completes.</summary>
        public string BoundSha256 { get; internal set; }
        /// <summary>Null unless a final pair passes every release gate.</summary>
        public string ConvertedSha256 { get; internal set; }
        /// <summary>Preparation receipt without intermediate serialized bytes; null for opaque/stream members.</summary>
        public OriginalConversionPreparationRecord Preparation { get; internal set; }
        /// <summary>Bound-to-final objects; empty on rejection.</summary>
        public IReadOnlyList<OriginalObjectPreservationRecord> Objects { get; internal set; }
        /// <summary>Bound-to-final gaps/tail; empty on rejection.</summary>
        public IReadOnlyList<OriginalGapPreservationRecord> Gaps { get; internal set; }
    }

    /// <summary>Preparation evidence only; exposes no intermediate serialized payload buffer.</summary>
    public sealed class OriginalConversionPreparationRecord
    {
        /// <summary>Actual original serialized format.</summary>
        public uint SourceFormat { get; internal set; }
        /// <summary>Unchanged authoring Unity version.</summary>
        public string UnityVersion { get; internal set; }
        /// <summary>Unchanged numeric target.</summary>
        public uint TargetPlatform { get; internal set; }
        /// <summary>Exact original header bytes.</summary>
        public string SourceHeaderHex { get; internal set; }
        /// <summary>Exact prepared header bytes.</summary>
        public string OutputHeaderHex { get; internal set; }
        /// <summary>Original absolute data origin in bytes.</summary>
        public int SourceDataOffset { get; internal set; }
        /// <summary>Prepared absolute data origin in bytes.</summary>
        public int OutputDataOffset { get; internal set; }
        /// <summary>Complete original data region size in bytes.</summary>
        public int DataRegionBytes { get; internal set; }
        /// <summary>Complete preserved data region hash.</summary>
        public string DataRegionSha256 { get; internal set; }
        /// <summary>Original type identities and authentic record insertions, in original order.</summary>
        public IReadOnlyList<OriginalPreparationTypeRecord> Types { get; internal set; }
        /// <summary>Exact envelope copying/insertion/widening records.</summary>
        public IReadOnlyList<OriginalPreparationSpanRecord> Spans { get; internal set; }
        /// <summary>Every original object, unchanged during preparation.</summary>
        public IReadOnlyList<OriginalObjectPreservationRecord> Objects { get; internal set; }
        /// <summary>Complete original data gaps/tail.</summary>
        public IReadOnlyList<OriginalGapPreservationRecord> Gaps { get; internal set; }
    }

    /// <summary>Explicit original-to-prepared binding hash remapping, separate from final converted target lineage.</summary>
    public sealed class OriginalConversionBindingRecord
    {
        /// <summary>Source consumer key.</summary>
        public string SourceMemberId { get; internal set; }
        /// <summary>Unchanged one-based external index.</summary>
        public int ExternalIndex { get; internal set; }
        /// <summary>Explicit shared target key.</summary>
        public string TargetMemberId { get; internal set; }
        /// <summary>Validated original supplied target hash.</summary>
        public string OriginalTargetSha256 { get; internal set; }
        /// <summary>Verified deterministic prepared target hash passed to the existing builder.</summary>
        public string PreparedTargetSha256 { get; internal set; }
    }

    /// <summary>Offline atomic archive-pair result. Not a BundleConversionResult and never admitted for runtime loading.</summary>
    /// <remarks>Analysis/preparation reports can exist on rejection; they are not output. Successful storage alone never
    /// produces HasOutput. Final mutable bytes belong to the caller; mutation invalidates all receipts.</remarks>
    public sealed class OriginalDependencyConversionResult
    {
        /// <summary>True only for a verified pair with at least one genuinely converted Shader.</summary>
        public bool HasOutput => ConsumerArchiveBytes != null && SharedArchiveBytes != null;
        /// <summary>Strict structural pair success, not runtime readiness.</summary>
        public bool Success => HasOutput && !IsPartial;
        /// <summary>True for released output preserving unsupported or explicitly font-excluded objects.
        /// Shaderless archives alone do not make output partial.</summary>
        public bool IsPartial { get; internal set; }
        /// <summary>Always false: native dependency/runtime requirements remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Actual released Shader conversion count; zero on rejection even when qualified analysis reports exist.</summary>
        public int ConvertedShaderCount => HasOutput ? Shaders.Count : 0;
        /// <summary>Caller-owned final consumer archive bytes, or null on rejection.</summary>
        public byte[] ConsumerArchiveBytes { get; internal set; }
        /// <summary>Caller-owned final shared archive bytes, or null on rejection.</summary>
        public byte[] SharedArchiveBytes { get; internal set; }
        /// <summary>Original parent archive hash, or null if snapshot verification fails.</summary>
        public string ConsumerSourceSha256 { get; internal set; }
        /// <summary>Caller assertion of original parent archive lineage; hash agreement is not authenticity proof.</summary>
        public string ConsumerSourceProvenanceAssertion { get; internal set; }
        /// <summary>Released consumer hash, or null on rejection.</summary>
        public string ConsumerOutputSha256 { get; internal set; }
        /// <summary>Released shared hash, or null on rejection.</summary>
        public string SharedOutputSha256 { get; internal set; }
        /// <summary>Structured analysis/failure reasons; no output is implied by their absence.</summary>
        public IReadOnlyList<OriginalConversionDiagnostic> Diagnostics { get; internal set; }
        /// <summary>Qualified producer reports, including analysis-only reports when the whole pair rejects.</summary>
        public IReadOnlyList<OriginalShaderConversionRecord> Shaders { get; internal set; }
        /// <summary>Complete ordered lineage after preparation succeeds.</summary>
        public IReadOnlyList<OriginalConversionMemberRecord> Members { get; internal set; }
        /// <summary>Explicit original-to-prepared hash remappings.</summary>
        public IReadOnlyList<OriginalConversionBindingRecord> BindingHashes { get; internal set; }
        /// <summary>Existing builder's verified prepared-to-bound member evidence; no intermediate archives are exposed.</summary>
        public IReadOnlyList<OriginalMemberPreservationRecord> BoundMembers { get; internal set; }
        /// <summary>Verified ordered full external identities and target assertions.</summary>
        public IReadOnlyList<OriginalExternalBindingRecord> BoundExternals { get; internal set; }
        /// <summary>Verified original stream ranges and path rebases.</summary>
        public IReadOnlyList<OriginalStreamBindingRecord> BoundStreams { get; internal set; }
        /// <summary>Prepared-to-bound table/header relocation edits.</summary>
        public IReadOnlyList<OriginalStorageEditRecord> BindingStorageEdits { get; internal set; }
        /// <summary>Bound-to-final table/header edits required solely by qualified Shader payload sizes.</summary>
        public IReadOnlyList<OriginalStorageEditRecord> ConversionStorageEdits { get; internal set; }
        /// <summary>Unresolved literal font comparisons recorded by offline binding; present even if later conversion rejects.</summary>
        public IReadOnlyList<OriginalFontTypeExclusionRecord> FontTypeExclusions { get; internal set; }
        /// <summary>Successful output explicitly retained Font records and converted all shared non-font demand.
        /// This permits scoped ignored-text preview ownership; it supplies no font rendering or runtime admission.</summary>
        public bool FontRecordsPreserved => HasOutput && fontRecordsPolicySelected;
        internal bool fontRecordsPolicySelected;
        /// <summary>Verified whole bound font/font-only objects. Final output, if released, also protects these objects exactly.</summary>
        public IReadOnlyList<OriginalFontObjectExclusionRecord> FontExcludedObjects { get; internal set; }
        /// <summary>True for explicit font exclusions; not font conversion, recovery or runtime fulfillment.</summary>
        public bool FontExcluded => FontExcludedObjects.Count != 0;
        /// <summary>Always unfulfilled, alongside every Shader report's own runtime requirements.</summary>
        public IReadOnlyList<string> OriginalDependencyRuntimeRequirements { get; internal set; }
        internal OriginalDependencyConversionResult() { }
    }
}
