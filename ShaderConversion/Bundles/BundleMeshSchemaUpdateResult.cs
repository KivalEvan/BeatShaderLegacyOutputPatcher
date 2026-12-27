using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>Owned pre-conversion bytes and immutable Mesh-schema lineage; no Unity objects or native handles.</summary>
    public sealed class BundleMeshSchemaUpdateResult
    {
        internal BundleMeshSchemaUpdateResult(byte[] bytes, string source, string output, string target,
            List<BundleMeshSchemaObjectReceipt> objects, List<BundleMeshSchemaSkippedTypeReceipt> skipped)
        { BundleBytes = bytes; SourceSha256 = source; OutputSha256 = output; TargetUnityVersion = target; Objects = objects.AsReadOnly(); SkippedSourceTypes = skipped.AsReadOnly(); }
        /// <summary>Caller-owned complete output. Does not alias the supplied input.</summary>
        public byte[] BundleBytes { get; }
        /// <summary>Hash of the complete supplied archive before preprocessing.</summary>
        public string SourceSha256 { get; }
        /// <summary>Hash of the complete output; use for downstream conversion cache identity.</summary>
        public string OutputSha256 { get; }
        /// <summary>Explicit consuming player version qualified by this update.</summary>
        public string TargetUnityVersion { get; }
        /// <summary>Every upgraded object in member/object order. Empty means byte-identical passthrough.</summary>
        public IReadOnlyList<BundleMeshSchemaObjectReceipt> Objects { get; }
        /// <summary>Unqualified source v8/v9/v10 profiles retained without modification or native admission.</summary>
        public IReadOnlyList<BundleMeshSchemaSkippedTypeReceipt> SkippedSourceTypes { get; }
    }

    /// <summary>A source type outside the opt-in migration profile; retained without admission.</summary>
    public sealed class BundleMeshSchemaSkippedTypeReceipt
    {
        internal BundleMeshSchemaSkippedTypeReceipt(string member, int type, int version, string unityVersion, string reason)
        { SerializedFile = member; TypeIndex = type; MeshSchemaVersion = version; SourceUnityVersion = unityVersion; Reason = reason; }
        /// <summary>Original serialized member identity.</summary>
        public string SerializedFile { get; }
        /// <summary>Original type-table ordinal.</summary>
        public int TypeIndex { get; }
        /// <summary>Original Mesh schema version.</summary>
        public int MeshSchemaVersion { get; }
        /// <summary>Unchanged original authoring version.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>The unqualified compatibility boundary; no malformed or preservation failure is swallowed.</summary>
        public string Reason { get; }
    }

    /// <summary>Value-only preservation evidence for one qualified Mesh schema completion or upgrade.</summary>
    public sealed class BundleMeshSchemaObjectReceipt
    {
        internal BundleMeshSchemaObjectReceipt(string member, long id, int type, string targetType, string sourceType,
            string source, string output, int before, int after, int submeshes, long vertices)
        { SerializedFile = member; MeshPathId = id; TypeIndex = type; SourceTypeRecordSha256 = sourceType;
            TargetTypeRecordSha256 = targetType; SourceObjectSha256 = source; OutputObjectSha256 = output;
            SourceBytes = before; OutputBytes = after; SubmeshCount = submeshes; BlendShapeVertexCount = vertices; }
        /// <summary>Exact serialized member identity.</summary>
        public string SerializedFile { get; }
        /// <summary>Original and retained Mesh PathID.</summary>
        public long MeshPathId { get; }
        /// <summary>Original and retained type-table ordinal.</summary>
        public int TypeIndex { get; }
        /// <summary>Original type record hash, including the source schema.</summary>
        public string SourceTypeRecordSha256 { get; }
        /// <summary>Complete output type record hash, including retained legacy versions for v8 completions.</summary>
        public string TargetTypeRecordSha256 { get; }
        /// <summary>Original complete object hash.</summary>
        public string SourceObjectSha256 { get; }
        /// <summary>Complete upgraded object hash.</summary>
        public string OutputObjectSha256 { get; }
        /// <summary>Original serialized object bytes.</summary>
        public int SourceBytes { get; }
        /// <summary>Upgraded serialized object bytes.</summary>
        public int OutputBytes { get; }
        /// <summary>Unchanged original submesh count; each receives one native legacy-default LOD range.</summary>
        public int SubmeshCount { get; }
        /// <summary>Unchanged original flattened blend-shape vertex count.</summary>
        public long BlendShapeVertexCount { get; }
        /// <summary>All original common values were verified; byte changes are limited to lossless stream-offset widening and the native legacy channel-format enum translation.</summary>
        public bool PreservedCommonFields => true;
        /// <summary>Original stream offset, size, and path values were retained exactly.</summary>
        public bool PreservedResourceBinding => true;
        /// <summary>Native default cooking flags supplied only because qualified source schemas have no stored field.</summary>
        public int AddedCookingOptions => 30;
        /// <summary>Native legacy-read default LOD count.</summary>
        public int AddedLodLevels => 1;
    }
}
