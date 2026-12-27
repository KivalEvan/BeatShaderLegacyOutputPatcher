using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion
{
    /// <summary>Unfulfilled encoded original inline-sampler state bound to one exact structural source and added occurrence.</summary>
    public sealed class OriginalStructuralInlineSamplerData
    {
        internal OriginalStructuralInlineSamplerData(StructuralShaderStageOccurrence occurrence, IEnumerable<OriginalSpsSourceSampler> samplers)
        {
            Occurrence = occurrence ?? throw new ArgumentNullException(nameof(occurrence));
            Samplers = Array.AsReadOnly(samplers.ToArray());
        }
        /// <summary>Exact authored pass, stage, source/added program and record identity.</summary>
        public StructuralShaderStageOccurrence Occurrence { get; }
        /// <summary>Complete original inline table in occurrence order; all signed descriptor bits remain uninterpreted.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> Samplers { get; }
        /// <summary>Always false; preserving encoded state supplies no native sampler provider or admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
