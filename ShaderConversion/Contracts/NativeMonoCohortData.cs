using System.Collections.Generic;
using System.Security.Cryptography;

namespace ShaderConversion
{
    /// <summary>Immutable exact source/compatibility association for one retained MONO metadata occurrence.</summary>
    /// <remarks>TypedNativeFields identifies a proved static native-field retargeting, never a native input producer.
    /// Other cohorts retain complete original opaque buffer/instance obligations and cannot use typed static delivery.
    /// SHA-256 values cover complete serialized records/envelopes, including unconsumed fields and source struct metadata.</remarks>
    public sealed class NativeMonoCohortData
    {
        internal NativeMonoCohortData(int original, int stage, int program, int record, bool typed, int[] linked,
            string sourceRecord, string targetRecord, string sourceProgram, string targetProgram)
        { OriginalProgramIndex = original; Stage = stage; CompatibilityProgramIndex = program; RecordIndex = record;
            TypedNativeFields = typed; LinkedOriginalProgramIndices = System.Array.AsReadOnly((int[])linked.Clone());
            SourceRecordSha256 = sourceRecord; RecordSha256 = targetRecord; SourceProgramSha256 = sourceProgram; ProgramSha256 = targetProgram; }
        /// <summary>Index in the unchanged original program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Original stage, 1 vertex or 0 fragment.</summary>
        public int Stage { get; }
        /// <summary>Absolute appended program index.</summary>
        public int CompatibilityProgramIndex { get; }
        /// <summary>Absolute record index in the enclosing pass/stage array.</summary>
        public int RecordIndex { get; }
        /// <summary>True only for independently qualified native-field static cohorts; false retains unsupported opaque source delivery.</summary>
        public bool TypedNativeFields { get; }
        /// <summary>Complete proved opposite-stage source links in the same pass and cohort.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>SHA-256 of the complete original serialized metadata record.</summary>
        public string SourceRecordSha256 { get; }
        /// <summary>SHA-256 of the complete appended serialized metadata record.</summary>
        public string RecordSha256 { get; }
        /// <summary>SHA-256 of the complete unchanged original program envelope.</summary>
        public string SourceProgramSha256 { get; }
        /// <summary>SHA-256 of the complete appended program envelope.</summary>
        public string ProgramSha256 { get; }
        internal static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return System.BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
