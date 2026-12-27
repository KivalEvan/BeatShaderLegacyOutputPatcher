using System.Collections.Generic;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Original source identities and complete native-field evidence for an existing SPI fragment's camera-position correction.</summary>
    /// <remarks>The derivative computes only E=P&amp;1 for the original paired camera-position vector. Other physical/logical uses remain unchanged.
    /// Every compatible original vertex in the enclosing LinkedOriginalProgramIndices must deliver its proved physical carrier and layer.
    /// Values, resource producers, selection and paired draw delivery remain unfulfilled; this descriptor grants no native admission.</remarks>
    public sealed class OriginalSpiCameraPositionData
    {
        internal OriginalSpiCameraPositionData(int mono, OriginalStaticFirstEyePlan plan, IReadOnlyList<OriginalSpsSourceBuffer> buffers,
            string monoRecord, string stereoRecord, string monoEnvelope, string stereoEnvelope, string monoDxbc, string stereoDxbc, string generated)
        {
            MonoProgramIndex = mono; Plan = plan; MonoBuffers = buffers; MonoRecordSha256 = monoRecord; StereoRecordSha256 = stereoRecord;
            MonoEnvelopeSha256 = monoEnvelope; StereoEnvelopeSha256 = stereoEnvelope; MonoDxbcSha256 = monoDxbc;
            StereoDxbcSha256 = stereoDxbc; GeneratedDxbcSha256 = generated;
        }
        internal OriginalSpiCameraPositionData(int mono, OriginalSpiCameraFieldPlan plan, IReadOnlyList<OriginalSpsSourceBuffer> buffers,
            string monoRecord, string stereoRecord, string monoEnvelope, string stereoEnvelope, string monoDxbc, string stereoDxbc, string generated)
        {
            MonoProgramIndex = mono; OriginalResourcePlan = plan; MonoBuffers = buffers; MonoRecordSha256 = monoRecord; StereoRecordSha256 = stereoRecord;
            MonoEnvelopeSha256 = monoEnvelope; StereoEnvelopeSha256 = stereoEnvelope; MonoDxbcSha256 = monoDxbc;
            StereoDxbcSha256 = stereoDxbc; GeneratedDxbcSha256 = generated;
        }
        /// <summary>Original complete MONO counterpart index in the retained source-program prefix.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>Complete legacy MONO/SPI field associations, or null when OriginalResourcePlan supplies the explicit independent-resource contract.</summary>
        public OriginalStaticFirstEyePlan Plan { get; }
        /// <summary>Complete separate original resource layouts and only canonical camera-field associations, or null for the legacy complete-pair contract.</summary>
        public OriginalSpiCameraFieldPlan OriginalResourcePlan { get; }
        /// <summary>Omits the additive independent-resource plan from existing Json.NET reports when absent.</summary>
        public bool ShouldSerializeOriginalResourcePlan() => OriginalResourcePlan != null;
        /// <summary>Every original MONO native group, field, register and whole extent, without supplied values.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> MonoBuffers { get; }
        /// <summary>SHA-256 of the complete unmodified MONO serialized record.</summary>
        public string MonoRecordSha256 { get; }
        /// <summary>SHA-256 of the complete unmodified SPI serialized record.</summary>
        public string StereoRecordSha256 { get; }
        /// <summary>SHA-256 of the complete original MONO program envelope.</summary>
        public string MonoEnvelopeSha256 { get; }
        /// <summary>SHA-256 of the complete original SPI program envelope.</summary>
        public string StereoEnvelopeSha256 { get; }
        /// <summary>SHA-256 of the complete original MONO DXBC.</summary>
        public string MonoDxbcSha256 { get; }
        /// <summary>SHA-256 of the complete original SPI DXBC.</summary>
        public string StereoDxbcSha256 { get; }
        /// <summary>SHA-256 of the separately generated camera-position derivative.</summary>
        public string GeneratedDxbcSha256 { get; }
        /// <summary>Always false: source qualification supplies no runtime provider or native admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
