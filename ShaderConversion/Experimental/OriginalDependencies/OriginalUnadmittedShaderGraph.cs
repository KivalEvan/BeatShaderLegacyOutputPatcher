using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    /// <summary>Storage disposition derived from complete original object references, never from Shader names.</summary>
    public enum OriginalGraphShaderDisposition
    {
        /// <summary>All programs must convert before any graph artifact is released.</summary>
        Required,
        /// <summary>Whole original transport object; not converted or certified as supported.</summary>
        RetainedOutsideSelectedClosure,
        /// <summary>Whole object retained under the explicitly requested, verified font exclusion policy.</summary>
        FontExcluded
    }

    /// <summary>One stored non-null pointer occurrence in original object/field order.</summary>
    /// <remarks>Signed path IDs, external ordinals and repeated occurrences are not normalized or deduplicated.</remarks>
    public sealed class OriginalGraphPointerOccurrence
    {
        /// <summary>Source member binding key.</summary>
        public string SourceMemberId { get; internal set; }
        /// <summary>Signed source object ID.</summary>
        public long OwnerPathId { get; internal set; }
        /// <summary>Actual source serialized class.</summary>
        public int OwnerClassId { get; internal set; }
        /// <summary>Exact field path in the supplied embedded schema.</summary>
        public string Field { get; internal set; }
        /// <summary>Literal declared pointer target type, without native assignability inference.</summary>
        public string LiteralTargetType { get; internal set; }
        /// <summary>Original file ID: zero for local or the unchanged one-based external ordinal.</summary>
        public int FileId { get; internal set; }
        /// <summary>Original signed 64-bit destination ID.</summary>
        public long PathId { get; internal set; }
        /// <summary>Destination binding key, proved by the existing package validation.</summary>
        public string TargetMemberId { get; internal set; }
        /// <summary>Actual destination class, checked against every external declaration.</summary>
        public int TargetClassId { get; internal set; }
        /// <summary>True only for the exact original class-142 Object preload-table occurrence.</summary>
        public bool RetentionOnlyPreload { get; internal set; }
    }

    /// <summary>A generic consumer root occurrence; duplicate roots still have separate records.</summary>
    public sealed class OriginalGraphRootOccurrence
    {
        /// <summary>ConsumerClass48Owner or ConsumerShaderPointer; neither is a caller-selected allowlist.</summary>
        public string Kind { get; internal set; }
        /// <summary>Selected destination member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Selected signed destination ID.</summary>
        public long PathId { get; internal set; }
        /// <summary>Stored consumer occurrence for a pointer root, otherwise null for an owner root.</summary>
        public OriginalGraphPointerOccurrence Pointer { get; internal set; }
    }

    /// <summary>Exact offline dependency-owner subject and ordered direct dependencies. All native obligations remain unfulfilled.</summary>
    /// <remarks>This descriptor is not the private conversion capability and cannot grant association or target ownership.</remarks>
    public sealed class OriginalUnadmittedExternalClosure
    {
        /// <summary>Original owner member binding key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Signed owner object ID.</summary>
        public long OwnerPathId { get; internal set; }
        /// <summary>Exact serialized authoring version.</summary>
        public string SourceUnityVersion { get; internal set; }
        /// <summary>Verified original extracted/supplied member hash, not an archive or native certificate.</summary>
        public string OriginalMemberSha256 { get; internal set; }
        /// <summary>Actual bound input archive used for this offline evaluation, distinct from the raw source hash.</summary>
        public string EvaluationArchiveSha256 { get; internal set; }
        /// <summary>Exact bound member name in that evaluation archive.</summary>
        public string EvaluationMemberName { get; internal set; }
        /// <summary>Exact original owner payload hash.</summary>
        public string OwnerPayloadSha256 { get; internal set; }
        /// <summary>Direct serialized dependencies in order, including local and repeated references.</summary>
        public IReadOnlyList<OriginalGraphPointerOccurrence> Roots { get; internal set; }
        /// <summary>Always false. Offline descendant conversion is not native original association proof.</summary>
        public bool OriginalAssociationCertified => false;
        /// <summary>Always false. No target owner or resolver executes here.</summary>
        public bool RuntimeOwnershipCertified => false;
    }

    /// <summary>One supplied class-48 object, including retained and font-excluded objects.</summary>
    public sealed class OriginalGraphShaderRecord
    {
        /// <summary>Original member key.</summary>
        public string MemberId { get; internal set; }
        /// <summary>Exact bound member identity.</summary>
        public string MemberName { get; internal set; }
        /// <summary>Original signed object ID.</summary>
        public long PathId { get; internal set; }
        /// <summary>Actual class; always 48.</summary>
        public int ClassId => 48;
        /// <summary>Unchanged serialized authoring version.</summary>
        public string SourceUnityVersion { get; internal set; }
        /// <summary>Verified original member hash; preparation and evaluation hashes remain separate in Members.</summary>
        public string OriginalMemberSha256 { get; internal set; }
        /// <summary>Actual prepared/bound archive input hash used for evaluation.</summary>
        public string EvaluationArchiveSha256 { get; internal set; }
        /// <summary>Original prepared/bound whole Shader payload hash.</summary>
        public string OriginalPayloadSha256 { get; internal set; }
        /// <summary>Final payload hash, or null when the graph releases no artifacts.</summary>
        public string OutputPayloadSha256 { get; internal set; }
        /// <summary>Reference-derived conversion or retention classification.</summary>
        public OriginalGraphShaderDisposition Disposition { get; internal set; }
        /// <summary>Reason an explicitly held consumer Shader stays byte-exact, or null for ordinary graph records.</summary>
        public string LocalHoldReason { get; internal set; }
        /// <summary>Recognized parts checked by the existing preflight, or FontExcluded. This is never an all-features validity certificate.</summary>
        public string StructuralPreflight { get; internal set; }
        /// <summary>Complete selected owner report, or null for retained objects and rejected calls.</summary>
        public ShaderConversionReport Report { get; internal set; }
        /// <summary>Additional unfulfilled external-closure record, or null for standalone/local owners and rejected calls.</summary>
        public OriginalUnadmittedExternalClosure UnfulfilledExternalClosure { get; internal set; }
    }

    /// <summary>Atomic, explicitly unadmitted offline artifacts for the complete reference-selected Shader closure.</summary>
    /// <remarks>This is not a bundle result, pair result, load plan or certificate. Retained resource Shaders are not claimed converted or supported.
    /// Returned buffers belong to the caller. Mutating them invalidates their hashes. No native or Unity runtime operation occurs.</remarks>
    public sealed class OriginalUnadmittedShaderGraphResult
    {
        internal OriginalUnadmittedShaderGraphResult() { }
        /// <summary>True only after every selected owner and all preservation/reparse/output gates succeed.</summary>
        public bool HasArtifacts => SharedArtifactBytes != null && ConsumerArtifactBytes != null;
        /// <summary>True only for the selected serialized closure; never a whole-resource or whole-asset recovery assertion.</summary>
        public bool SelectedClosureComplete => HasArtifacts;
        /// <summary>True when an emitted stored-program closure retains at least one unresolved named fallback under explicit opt-in.</summary>
        /// <remarks>Inspect each report's OriginalNamedFallback requirement before attempting native fallback/pass delivery.</remarks>
        public bool HasUnresolvedNamedFallbacks => HasArtifacts && Shaders.Any(s => s.Report != null
            && s.Report.RuntimeRequirements.Any(r => r.OriginalNamedFallback != null && r.OriginalNamedFallback.Approximation == null));
        /// <summary>True when at least one retained declaration explicitly selects the separate stock URP approximation pack.
        /// This does not certify native linkage, execution or original visual equivalence.</summary>
        public bool HasStockUrpFallbackApproximations => HasArtifacts && Shaders.Any(s => s.Report != null
            && s.Report.RuntimeRequirements.Any(r => r.OriginalNamedFallback?.Approximation != null));
        /// <summary>Always false, regardless of artifact availability or caller assertions.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Always false. Verified hashes do not certify input-load history or ownership.</summary>
        public bool OriginalSourceHistoryCertified => false;
        /// <summary>Caller-owned complete shared transport artifact, or null on rejection.</summary>
        public byte[] SharedArtifactBytes { get; internal set; }
        /// <summary>Caller-owned complete consumer transport artifact, or null on rejection.</summary>
        public byte[] ConsumerArtifactBytes { get; internal set; }
        /// <summary>Verified original consumer archive SHA-256.</summary>
        public string ConsumerSourceSha256 { get; internal set; }
        /// <summary>Final shared artifact hash, or null on rejection.</summary>
        public string SharedArtifactSha256 { get; internal set; }
        /// <summary>Final consumer artifact hash, or null on rejection.</summary>
        public string ConsumerArtifactSha256 { get; internal set; }
        /// <summary>Diagnostic target only; no fallback to MONO rendering is supplied.</summary>
        public string Target => "Unity 6000.3 / URP 17.3 / Direct3D11 / Single Pass Instanced";
        /// <summary>Failures with the exact available stage/member/owner identity; empty for a complete selected artifact.</summary>
        public IReadOnlyList<OriginalConversionDiagnostic> Diagnostics { get; internal set; } = new List<OriginalConversionDiagnostic>().AsReadOnly();
        /// <summary>Whole member lineage and preservation receipts; no intermediate byte buffers. Final receipts are empty on rejection.</summary>
        public IReadOnlyList<OriginalConversionMemberRecord> Members { get; internal set; } = new List<OriginalConversionMemberRecord>().AsReadOnly();
        /// <summary>Original-source versus prepared-target binding identities.</summary>
        public IReadOnlyList<OriginalConversionBindingRecord> BindingHashes { get; internal set; } = new List<OriginalConversionBindingRecord>().AsReadOnly();
        /// <summary>Complete verified external identities, original ordinals and declared target classes.</summary>
        public IReadOnlyList<OriginalExternalBindingRecord> Externals { get; internal set; } = new List<OriginalExternalBindingRecord>().AsReadOnly();
        /// <summary>Complete original stream joins and permitted path-only edits.</summary>
        public IReadOnlyList<OriginalStreamBindingRecord> Streams { get; internal set; } = new List<OriginalStreamBindingRecord>().AsReadOnly();
        /// <summary>Preparation-to-bound storage changes; independent of Shader transformations.</summary>
        public IReadOnlyList<OriginalStorageEditRecord> BindingStorageEdits { get; internal set; } = new List<OriginalStorageEditRecord>().AsReadOnly();
        /// <summary>Bound-to-final relocation changes; empty on rejection.</summary>
        public IReadOnlyList<OriginalStorageEditRecord> ConversionStorageEdits { get; internal set; } = new List<OriginalStorageEditRecord>().AsReadOnly();
        /// <summary>Every Shader object, in supplied member/object order; rejected calls publish no descendant reports or payload hashes.</summary>
        public IReadOnlyList<OriginalGraphShaderRecord> Shaders { get; internal set; } = new List<OriginalGraphShaderRecord>().AsReadOnly();
        /// <summary>Every selected reported buffer requirement and its exact graph member/Shader occurrence. Empty on rejection.</summary>
        public IReadOnlyList<RuntimeBufferPlanOccurrence> RuntimeBufferPlanOccurrences => Shaders.SelectMany((s, report) =>
            s.Report == null ? Enumerable.Empty<RuntimeBufferPlanOccurrence>() : s.Report.RuntimeBufferPlans.Select((p, plan) =>
                new RuntimeBufferPlanOccurrence(p, s.Report, report, plan, s.OriginalMemberSha256,
                    Members.FirstOrDefault(m => m.MemberId == s.MemberId)?.Archive.ToString(), s.MemberId))).ToList().AsReadOnly();
        /// <summary>Complete equal schemas and all their graph owners, without runtime allocation or admission.</summary>
        public IReadOnlyList<RuntimeBufferPlanGroup> RuntimeBufferPlanGroups => RuntimeBufferPlanReporting.Groups(RuntimeBufferPlanOccurrences);
        /// <summary>Unequal complete schemas at one binding name; no field union or ownership inference is performed.</summary>
        public IReadOnlyList<RuntimeBufferPlanConflict> RuntimeBufferPlanConflicts => RuntimeBufferPlanReporting.Conflicts(RuntimeBufferPlanGroups);
        /// <summary>Every generic consumer root occurrence, preserving repeats.</summary>
        public IReadOnlyList<OriginalGraphRootOccurrence> Roots { get; internal set; } = new List<OriginalGraphRootOccurrence>().AsReadOnly();
        /// <summary>Every supplied non-null pointer occurrence in original member/object/field order.</summary>
        public IReadOnlyList<OriginalGraphPointerOccurrence> Pointers { get; internal set; } = new List<OriginalGraphPointerOccurrence>().AsReadOnly();
        /// <summary>Selected dependency occurrences in depth-first order, without deduplication.</summary>
        public IReadOnlyList<OriginalGraphPointerOccurrence> SelectedDependencies { get; internal set; } = new List<OriginalGraphPointerOccurrence>().AsReadOnly();
        /// <summary>Original literal font comparisons recorded as excluded, never aliases or assignability proof.</summary>
        public IReadOnlyList<OriginalFontTypeExclusionRecord> FontTypeExclusions { get; internal set; } = new List<OriginalFontTypeExclusionRecord>().AsReadOnly();
        /// <summary>Successful output explicitly retained Font records and converted all shared non-font demand.
        /// This permits scoped ignored-text preview ownership; it supplies no font rendering or runtime admission.</summary>
        public bool FontRecordsPreserved => HasArtifacts && fontRecordsPolicySelected;
        internal bool fontRecordsPolicySelected;
        /// <summary>Whole original font-use objects retained by the explicit accepted policy.</summary>
        public IReadOnlyList<OriginalFontObjectExclusionRecord> FontExcludedObjects { get; internal set; } = new List<OriginalFontObjectExclusionRecord>().AsReadOnly();
    }
}
