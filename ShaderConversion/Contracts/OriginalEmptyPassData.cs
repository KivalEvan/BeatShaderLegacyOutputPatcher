namespace ShaderConversion
{
    /// <summary>Original no-program pass metadata retained by an offline source conversion.</summary>
    /// <remarks>This records absence of executable data, not a no-op or discard. Original native support, subshader selection and execution remain unfulfilled.</remarks>
    public sealed class OriginalEmptyPassData
    {
        internal OriginalEmptyPassData(long programMask, string metadataSha256)
        { ProgramMask = programMask; MetadataSha256 = metadataSha256; }
        /// <summary>Unchanged serialized program mask. It does not establish an executable producer.</summary>
        public long ProgramMask { get; }
        /// <summary>SHA-256 of the unchanged pass metadata serialized in normalized little-endian form.</summary>
        public string MetadataSha256 { get; }
    }
}
