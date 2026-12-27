namespace ShaderConversion
{
    /// <summary>An unchanged named fallback whose executable source was not supplied.</summary>
    /// <remarks>The graph converted every selected stored program, but this name does not identify an available Shader object.
    /// Original fallback selection and any inherited shadow/depth passes remain unfulfilled. No original equivalence is inferred. A separately selected stock approximation never recovers the original source.</remarks>
    public sealed class OriginalNamedFallbackData
    {
        internal OriginalNamedFallbackData(string name, bool disableWarning, string originalOwnerPayloadSha256, StockUrpNamedFallbackApproximation approximation = null)
        { Name = name; DisableNoSubshadersMessage = disableWarning; OriginalOwnerPayloadSha256 = originalOwnerPayloadSha256; Approximation = approximation; }
        /// <summary>Original literal fallback name, including values such as False. This is not an object identity or a disabled-fallback marker.</summary>
        public string Name { get; }
        /// <summary>Original serialized flag suppressing the no-supported-subshader warning.</summary>
        public bool DisableNoSubshadersMessage { get; }
        /// <summary>SHA-256 of the complete original Shader payload containing the unresolved declaration.</summary>
        public string OriginalOwnerPayloadSha256 { get; }
        /// <summary>Explicit replacement contract from the stock URP approximation pack, or null when the original fallback
        /// remains unresolved. Its presence never proves the replacement is loaded or linked to this owner.</summary>
        public StockUrpNamedFallbackApproximation Approximation { get; }
        /// <summary>Always false. Neither preserved declarations nor replacement selection grants native admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
