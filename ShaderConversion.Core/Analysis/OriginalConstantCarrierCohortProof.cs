using System;
namespace ShaderConversion.Core
{
    // A coupled source proof, never standalone source qualification or native admission.
    internal sealed class OriginalConstantCarrierCohortProof
    {
        internal OriginalConstantCarrierCohortProof(uint value, StageConversionResult[] vertices, StageConversionResult[] fragments)
        { Value = value; Vertices = Array.AsReadOnly(vertices); Fragments = Array.AsReadOnly(fragments); Diagnostics = Array.Empty<string>(); }
        internal OriginalConstantCarrierCohortProof(ProgramRejectionKind kind, string diagnostic)
        { RejectionKind = kind; Diagnostics = new[] { diagnostic }; }
        internal bool Success => RejectionKind == ProgramRejectionKind.None;
        internal uint Value { get; }
        internal System.Collections.Generic.IReadOnlyList<StageConversionResult> Vertices { get; }
        internal System.Collections.Generic.IReadOnlyList<StageConversionResult> Fragments { get; }
        internal ProgramRejectionKind RejectionKind { get; }
        internal System.Collections.Generic.IReadOnlyList<string> Diagnostics { get; }
    }
}
