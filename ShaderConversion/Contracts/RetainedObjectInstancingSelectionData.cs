using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion
{
    /// <summary>Source and compatibility lineage for a non-object-instanced draw beside preserved original instance cohorts.</summary>
    /// <remarks>No original instanced program is converted or admitted by this profile. The source path must already be qualified as a non-object-instanced draw;
    /// keeping the original instance programs does not prove branch equivalence or authorize redirecting an authored instance draw. Keep object/procedural/DOTS selectors disabled on its owned compatibility material copies, disable native object-instancing dispatch, and preserve those states
    /// through the actual draw. Stereo eye instancing is a separate camera protocol and does not fulfill this requirement.</remarks>
    public sealed class RetainedObjectInstancingSelectionData
    {
        internal RetainedObjectInstancingSelectionData(string version, byte[] properties,
            IEnumerable<RetainedObjectInstancingStageData> retained, IEnumerable<StructuralShaderStageOccurrence> converted)
        {
            FormatVersion = 1; SourceUnityVersion = version;
            OriginalPropertyMetadataSha256 = OriginalDependencyPackageBuilder.Hash(properties);
            RetainedStages = Array.AsReadOnly(retained.ToArray());
            CompatibilityStages = Array.AsReadOnly(converted.ToArray());
        }
        /// <summary>Descriptor format version. Unknown versions supply no admission authority.</summary>
        public int FormatVersion { get; }
        /// <summary>Exact source version parsed through a recognized non-player schema.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>SHA256 of the complete byte-preserved original m_PropInfo value.</summary>
        public string OriginalPropertyMetadataSha256 { get; }
        /// <summary>Every original object-instanced record in affected passes, preserved and excluded from conversion sources.</summary>
        public IReadOnlyList<RetainedObjectInstancingStageData> RetainedStages { get; }
        /// <summary>Exact occurrence objects already contained in the owning report for the affected passes' ordinary MONO/SPS sources.</summary>
        public IReadOnlyList<StructuralShaderStageOccurrence> CompatibilityStages { get; }
        /// <summary>Always true: only the converted non-object-instanced cohort may be used by this conditional profile.</summary>
        public bool RequiresNonInstancedCompatibilityDraw => true;
    }

    /// <summary>One preserved INSTANCING_ON stage record, not a converted or admitted instance program.</summary>
    public sealed class RetainedObjectInstancingStageData
    {
        internal RetainedObjectInstancingStageData(int subshader, int pass, string stage, OriginalShaderStereoMode mode,
            int tier, int model, int program, int record, IEnumerable<string> global, IEnumerable<string> local,
            byte[] recordBytes, byte[] programBytes, byte[] dxbc)
        {
            SubShaderIndex = subshader; PassIndex = pass; Stage = stage; Mode = mode;
            HardwareTier = tier; GpuProgramType = model; OriginalProgramIndex = program; OriginalRecordIndex = record;
            GlobalKeywords = Array.AsReadOnly(global.ToArray()); LocalKeywords = Array.AsReadOnly(local.ToArray());
            OriginalRecordSha256 = OriginalDependencyPackageBuilder.Hash(recordBytes);
            OriginalProgramSha256 = OriginalDependencyPackageBuilder.Hash(programBytes);
            OriginalDxbcSha256 = OriginalDependencyPackageBuilder.Hash(dxbc);
        }
        /// <summary>Original zero-based authored subshader.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Original zero-based serialized pass, including preceding capture entries.</summary>
        public int PassIndex { get; }
        /// <summary>Original Vertex or Fragment stage.</summary>
        public string Stage { get; }
        /// <summary>Original camera mode, independent of its object-instancing selector.</summary>
        public OriginalShaderStereoMode Mode { get; }
        /// <summary>Original m_ShaderHardwareTier selector.</summary>
        public int HardwareTier { get; }
        /// <summary>Original GPU metadata model, validated against its envelope and DXBC.</summary>
        public int GpuProgramType { get; }
        /// <summary>Index in the unchanged original D3D11 program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Index in the original complete authored pass/stage array.</summary>
        public int OriginalRecordIndex { get; }
        /// <summary>Ordered original global selectors, including INSTANCING_ON.</summary>
        public IReadOnlyList<string> GlobalKeywords { get; }
        /// <summary>Ordered original local feature selectors.</summary>
        public IReadOnlyList<string> LocalKeywords { get; }
        /// <summary>SHA256 of the complete original serialized stage record.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>SHA256 of the complete original program envelope.</summary>
        public string OriginalProgramSha256 { get; }
        /// <summary>SHA256 of the complete original DXBC.</summary>
        public string OriginalDxbcSha256 { get; }
    }
}
