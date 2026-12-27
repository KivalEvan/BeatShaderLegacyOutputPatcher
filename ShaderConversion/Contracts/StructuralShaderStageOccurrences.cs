using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion
{
    /// <summary>Complete append-occurrence provenance emitted by the structural shader rule.</summary>
    /// <remarks>The immutable list follows StageConversions and contains one entry per added program, including MONO and non-camera stages. Original programs may be shared by multiple authored passes. Record hashes use complete WriteToByteArray(false) bytes. This metadata never supplies native inputs or runtime admission.</remarks>
    public sealed class StructuralShaderStageOccurrences
    {
        internal StructuralShaderStageOccurrences(string sourceVersion, IEnumerable<StructuralShaderStageOccurrence> stages)
        { FormatVersion = 1; SourceUnityVersion = sourceVersion; Stages = Array.AsReadOnly(stages.ToArray()); }
        /// <summary>Occurrence format version. Consumers must not interpret an unknown version as this format.</summary>
        public int FormatVersion { get; }
        /// <summary>Exact serialized source Unity version used by the structural rule.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Read-only complete source/added occurrences in added program-table order.</summary>
        public IReadOnlyList<StructuralShaderStageOccurrence> Stages { get; }
    }

    /// <summary>Binds one added structural program to its unchanged source record and authored pass.</summary>
    /// <remarks>Program code identities are the original/output hashes in the corresponding StageConversions entry. Record positions include original and foreign backend records. Hashes identify complete canonical little-endian record bytes, not a subset of fields.</remarks>
    public sealed class StructuralShaderStageOccurrence
    {
        internal StructuralShaderStageOccurrence(int subshader, int pass, string stage, bool stereo,
            int originalProgram, int addedProgram, int originalRecord, int addedRecord, byte[] before, byte[] after,
            IReadOnlyList<RuntimeBufferPlan> runtimeBufferPlans = null)
        {
            SubShaderIndex = subshader; PassIndex = pass; Stage = stage; StereoInstancing = stereo;
            OriginalProgramIndex = originalProgram; AddedProgramIndex = addedProgram;
            OriginalRecordIndex = originalRecord; AddedRecordIndex = addedRecord;
            OriginalRecordSha256 = OriginalDependencyPackageBuilder.Hash(before);
            AddedRecordSha256 = OriginalDependencyPackageBuilder.Hash(after);
            RuntimeBufferPlans = runtimeBufferPlans == null ? null : Array.AsReadOnly(runtimeBufferPlans.ToArray());
        }
        /// <summary>Zero-based authored subshader index.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Zero-based authored pass index, including non-executable records.</summary>
        public int PassIndex { get; }
        /// <summary>Original stage: Vertex, Fragment or Geometry.</summary>
        public string Stage { get; }
        /// <summary>True for an added SPI stage; false for compatibility MONO.</summary>
        public bool StereoInstancing { get; }
        /// <summary>Index in the unchanged original target program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Absolute index in the complete output target program table.</summary>
        public int AddedProgramIndex { get; }
        /// <summary>Zero-based source occurrence in the full authored pass/stage record array.</summary>
        public int OriginalRecordIndex { get; }
        /// <summary>Zero-based appended occurrence in the full output pass/stage record array.</summary>
        public int AddedRecordIndex { get; }
        /// <summary>Lowercase SHA256 of every encoded original record field and array.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Lowercase SHA256 of every encoded added record field and array.</summary>
        public string AddedRecordSha256 { get; }
        /// <summary>Exact ordered buffer-plan contributions from this added program, or null when unavailable in an older report.</summary>
        /// <remarks>An empty list proves no custom buffer contribution. The containing report can summarize compatible field unions or conflicting alternatives; these entries retain each original provider schema. No values, program selection or runtime admission are supplied.</remarks>
        public IReadOnlyList<RuntimeBufferPlan> RuntimeBufferPlans { get; }
        /// <summary>Omits unavailable per-program plans from older reports.</summary>
        public bool ShouldSerializeRuntimeBufferPlans() => RuntimeBufferPlans != null;
    }
}
