using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion
{
    /// <summary>One original unmarked stereo-selection mode retained by the structural conversion route.</summary>
    public enum OriginalShaderStereoMode
    {
        /// <summary>Original non-stereo selector.</summary>
        Mono,
        /// <summary>Original single-pass packed-stereo selector.</summary>
        Sps,
        /// <summary>Original instanced-stereo selector, preserved rather than executed by this conversion.</summary>
        Spi,
        /// <summary>Original multiview selector, preserved rather than executed by this conversion.</summary>
        Multiview
    }

    /// <summary>Complete original-mode and appended-record lineage for structural compatibility mode selection.</summary>
    /// <remarks>The descriptor supplies no native material, keyword state, selected-program getter or draw admission.
    /// Fulfill the associated OriginalStereoModeSelection requirement on consumer-owned material copies and the actual active camera.
    /// Retained original SPI/multiview programs remain unmarked and must not become compatibility execution sources.</remarks>
    public sealed class OriginalStereoModeSelectionData
    {
        internal OriginalStereoModeSelectionData(string sourceVersion, byte[] properties,
            IEnumerable<OriginalStereoModeStageData> stages)
        {
            FormatVersion = 1;
            SourceUnityVersion = sourceVersion;
            OriginalPropertyMetadataSha256 = OriginalDependencyPackageBuilder.Hash(properties);
            Stages = Array.AsReadOnly(stages.ToArray());
        }
        /// <summary>Descriptor representation version. Reject unknown versions.</summary>
        public int FormatVersion { get; }
        /// <summary>Exact source version whose recognized embedded storage was parsed.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>SHA256 of the complete unchanged m_PropInfo value, retaining every property and Inspector attribute.</summary>
        public string OriginalPropertyMetadataSha256 { get; }
        /// <summary>Every original D3D11 record in the affected pass/stages, including retained unmarked modes.</summary>
        public IReadOnlyList<OriginalStereoModeStageData> Stages { get; }
    }

    /// <summary>One exact original stage record and its optional appended compatibility occurrence.</summary>
    /// <remarks>Feature keyword arrays preserve their original order and global/local domains. Model and hardware tier are selectors.
    /// CompatibilityStage is the same immutable occurrence object contained in its owning report; otherwise it is null.
    /// The consumer must join the descriptor to that exact report and native Shader/catalog owner, not a Shader name.</remarks>
    public sealed class OriginalStereoModeStageData
    {
        internal OriginalStereoModeStageData(int subshader, int pass, string stage, OriginalShaderStereoMode mode,
            int tier, int model, int program, int record, IEnumerable<string> global, IEnumerable<string> local,
            byte[] recordBytes, byte[] programBytes, byte[] dxbc, StructuralShaderStageOccurrence compatibility)
        {
            SubShaderIndex = subshader; PassIndex = pass; Stage = stage; Mode = mode;
            HardwareTier = tier; GpuProgramType = model; OriginalProgramIndex = program; OriginalRecordIndex = record;
            GlobalKeywords = Array.AsReadOnly(global.ToArray()); LocalKeywords = Array.AsReadOnly(local.ToArray());
            OriginalRecordSha256 = OriginalDependencyPackageBuilder.Hash(recordBytes);
            OriginalProgramSha256 = OriginalDependencyPackageBuilder.Hash(programBytes);
            OriginalDxbcSha256 = OriginalDependencyPackageBuilder.Hash(dxbc);
            CompatibilityStage = compatibility;
        }
        /// <summary>Original zero-based authored subshader index.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Original zero-based serialized pass index.</summary>
        public int PassIndex { get; }
        /// <summary>Original stage: Vertex, Fragment or Geometry.</summary>
        public string Stage { get; }
        /// <summary>Original unmarked source mode, never inferred from a shader name.</summary>
        public OriginalShaderStereoMode Mode { get; }
        /// <summary>Original m_ShaderHardwareTier selector.</summary>
        public int HardwareTier { get; }
        /// <summary>Original metadata model, validated against the program envelope and DXBC.</summary>
        public int GpuProgramType { get; }
        /// <summary>Index in the immutable original D3D11 program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Occurrence in the complete original pass/stage array, including foreign backend records.</summary>
        public int OriginalRecordIndex { get; }
        /// <summary>Ordered original global keyword names.</summary>
        public IReadOnlyList<string> GlobalKeywords { get; }
        /// <summary>Ordered original local keyword names.</summary>
        public IReadOnlyList<string> LocalKeywords { get; }
        /// <summary>SHA256 of the complete original WriteToByteArray(false) stage record.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>SHA256 of the complete original program envelope.</summary>
        public string OriginalProgramSha256 { get; }
        /// <summary>SHA256 of the original DXBC, matching StageConversions for a compatibility source.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Appended occurrence for ordinary MONO/SPS. Preserved SPI, multiview and object-instanced records have none.</summary>
        public StructuralShaderStageOccurrence CompatibilityStage { get; }
        /// <summary>Omits absent compatibility association for retained original modes.</summary>
        public bool ShouldSerializeCompatibilityStage() => CompatibilityStage != null;
    }
}
