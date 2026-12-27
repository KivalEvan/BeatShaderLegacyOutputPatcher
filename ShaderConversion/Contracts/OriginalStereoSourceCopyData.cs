using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact original paired source group and independently packed private destination. Supplies no values or native admission.</summary>
    public sealed class OriginalStereoSourceCopyData
    {
        internal OriginalStereoSourceCopyData(int original, int stage, int register, RuntimeNativeBufferPlan source,
            RuntimeBufferPlan target, IEnumerable<StereoRowMapping> mappings)
        {
            OriginalProgramIndex = original; Stage = stage; SourceRegister = register; Source = source;
            Target = new RuntimeBufferPlanSchema(target); Rows = Array.AsReadOnly(mappings.ToArray());
        }
        /// <summary>Original target-program index; no source program is replaced.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Original stage: vertex1 or pixel0.</summary>
        public int Stage { get; }
        /// <summary>Original and added program's constant-buffer register.</summary>
        public int SourceRegister { get; }
        /// <summary>Complete unchanged1088-byte original layout. Preserve every word, including undeclared fields and padding.</summary>
        public RuntimeNativeBufferPlan Source { get; }
        /// <summary>Complete private1056-byte draw-lifetime destination; it is not UnityStereoViewBuffer.</summary>
        public RuntimeBufferPlanSchema Target { get; }
        /// <summary>Direct source-to-target sixteen-byte row copies, ordered by original byte offset. Each paired element keeps its source row stride; no identity scale/offset replacement is permitted.</summary>
        public IReadOnlyList<StereoRowMapping> Rows { get; }
        /// <summary>Always true: retain the entire original source group separately, including unread words and padding.</summary>
        public bool RequiresAllOriginalSourceBits => true;
        /// <summary>Always false. A layout/mapping supplies no source producer, copy service or native delivery.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
