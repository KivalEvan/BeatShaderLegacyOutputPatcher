using System;

namespace ShaderConversion
{
    internal enum ShaderValidationFailure
    {
        InvalidData,
        ResourceLimit,
        Preservation
    }

    // Deliberately unrelated to UnsupportedShaderException: fallback and partial
    // conversion must never turn a failed safety check into preserved output.
    internal sealed class ShaderValidationException : Exception
    {
        internal ShaderValidationFailure Failure { get; }
        internal ShaderValidationException(string message, ShaderValidationFailure failure = ShaderValidationFailure.InvalidData)
            : base(message) { Failure = failure; }
    }
}
