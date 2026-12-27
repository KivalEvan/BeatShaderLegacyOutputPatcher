using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion
{
    /// <summary>Exact native-free source cohort and separate generated paired-eye delivery; never original instance provenance or native admission.</summary>
    public sealed class OriginalSpiNativeFreeVaryingPairData
    {
        internal OriginalSpiNativeFreeVaryingPairData(string pass, int source, string record, IEnumerable<OriginalSpiNativeFreeVaryingProgram> programs)
        { OriginalPassSha256 = pass; OriginalProgramIndex = source; OriginalRecordSha256 = record; Programs = Array.AsReadOnly(programs.ToArray()); }
        /// <summary>Whole original pass including state, topology metadata, all backends and stage records.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>Original SPI stage index in the retained program prefix.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Complete original serialized SPI record, including model, tier, keywords and native metadata.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Every original MONO/SPI VS/PS occurrence and generated SPI stage in this completely linked pass cohort.</summary>
        public IReadOnlyList<OriginalSpiNativeFreeVaryingProgram> Programs { get; }
        /// <summary>Fresh target physical instance P=2*V+E; this is not an original source physical/eye origin proof.</summary>
        public string GeneratedInstanceContract => "P=2*V+E; E=P&1";
        /// <summary>Always false: original source programs contain no instance or layer mechanism.</summary>
        public bool HasOriginalInstanceOrEyeProvenance => false;
        /// <summary>Always true: retain source VertexID and indexed/nonindexed start/base/index interpretation.</summary>
        public bool RequiresOriginalVertexIdAndDrawInterpretation => true;
        /// <summary>Always true: each paired eye invocation must receive identical original per-logical-instance IA attributes and association.</summary>
        public bool RequiresIdenticalPairedOriginalIaInputs => true;
        /// <summary>Always true: preserve original clip coordinates and corresponding viewport origin/extent, scissor and depth transform.</summary>
        public bool RequiresOriginalSourceViewportAndRasterizerState => true;
        /// <summary>Always true: preserve pass selection/state, topology, targets, source ordering and scheduling; no inert-pass claim is made.</summary>
        public bool RequiresOriginalPassAndPipelineDelivery => true;
        /// <summary>Always true: genuine generated physical dispatch, complete even pairs and OPTIONS3 layer/viewport capability need independent native proof.</summary>
        public bool RequiresGeneratedPairedDispatchAndOptions3 => true;
        /// <summary>Always false: no source values, input assembler, draw, viewport, capability or registration are supplied.</summary>
        public bool RuntimeAdmissionAllowed => false;

        internal bool Same(OriginalSpiNativeFreeVaryingPairData other) => other != null && OriginalPassSha256 == other.OriginalPassSha256
            && OriginalProgramIndex == other.OriginalProgramIndex && OriginalRecordSha256 == other.OriginalRecordSha256
            && Programs.Count == other.Programs.Count && Programs.Zip(other.Programs, (a, b) => a.Same(b)).All(same => same);
    }

    /// <summary>Immutable exact original native-free stage occurrence and its separately generated compatibility hash.</summary>
    public sealed class OriginalSpiNativeFreeVaryingProgram
    {
        internal OriginalSpiNativeFreeVaryingProgram(int index, int stage, bool stereo, string record, string envelope, string original, string generated)
        { OriginalProgramIndex = index; Stage = stage; Stereo = stereo; RecordSha256 = record; EnvelopeSha256 = envelope;
            OriginalDxbcSha256 = original; GeneratedDxbcSha256 = generated; }
        /// <summary>Original D3D11 program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Vertex1 or fragment0.</summary>
        public int Stage { get; }
        /// <summary>True for an original SPI selector; false for its retained MONO partner.</summary>
        public bool Stereo { get; }
        /// <summary>Whole original serialized occurrence.</summary>
        public string RecordSha256 { get; }
        /// <summary>Whole original Unity envelope including keywords, native bindings and opaque prologue.</summary>
        public string EnvelopeSha256 { get; }
        /// <summary>Whole unchanged original DXBC.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Generated compatibility derivative for SPI, or null for unmodified/unmarked MONO.</summary>
        public string GeneratedDxbcSha256 { get; }
        /// <summary>Omits the absent generated hash for retained MONO selectors.</summary>
        public bool ShouldSerializeGeneratedDxbcSha256() => GeneratedDxbcSha256 != null;
        internal bool Same(OriginalSpiNativeFreeVaryingProgram other) => other != null && OriginalProgramIndex == other.OriginalProgramIndex
            && Stage == other.Stage && Stereo == other.Stereo && RecordSha256 == other.RecordSha256 && EnvelopeSha256 == other.EnvelopeSha256
            && OriginalDxbcSha256 == other.OriginalDxbcSha256 && GeneratedDxbcSha256 == other.GeneratedDxbcSha256;
    }
}
