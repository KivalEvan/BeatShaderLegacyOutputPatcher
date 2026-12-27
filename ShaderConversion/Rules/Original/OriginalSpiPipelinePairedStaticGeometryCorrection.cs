using System.Collections.Generic;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Exact original paired stage identities and a generated same-eye geometry compatibility copy.</summary>
    /// <remarks>The field map describes complete original native roles, never values or providers. Original physical
    /// draw association, identical non-eye native bits, primitive assembly, rasterizer/state/order, per-eye viewport
    /// and pixel extent, array targets and geometry support remain unfulfilled. A VS carrier is ordinary UInt data;
    /// only the GS writes the rasterizer layer. This descriptor grants no runtime admission.</remarks>
    public sealed class OriginalSpiPipelinePairedStaticGeometryCorrection
    {
        internal OriginalSpiPipelinePairedStaticGeometryCorrection(int mono, int compatibility, string passHash, string monoRecord, string stereoRecord,
            string monoEnvelope, string stereoEnvelope, string monoHash, string stereoHash, string outputHash,
            IReadOnlyList<OriginalStaticFirstEyeField> fields, int input, int output)
        { MonoProgramIndex = mono; CompatibilityProgramIndex = compatibility; OriginalPassSha256 = passHash; MonoRecordSha256 = monoRecord; StereoRecordSha256 = stereoRecord;
            MonoEnvelopeSha256 = monoEnvelope; StereoEnvelopeSha256 = stereoEnvelope; MonoProgramSha256 = monoHash;
            StereoProgramSha256 = stereoHash; OutputProgramSha256 = outputHash; Fields = fields;
            GeneratedEyeInputRegister = input; GeneratedEyeOutputRegister = output; }
        /// <summary>Exact same-pass original MONO program index.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>Index of the separately appended compatibility program in the emitted target table.</summary>
        public int CompatibilityProgramIndex { get; }
        /// <summary>Hash of the complete original pass, including state/culling and every original stage record.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>Hash of its complete original serialized stage record.</summary>
        public string MonoRecordSha256 { get; }
        /// <summary>Hash of the original SPI-selector stage record.</summary>
        public string StereoRecordSha256 { get; }
        /// <summary>Hash of the full original MONO program envelope.</summary>
        public string MonoEnvelopeSha256 { get; }
        /// <summary>Hash of the full original SPI-selector program envelope.</summary>
        public string StereoEnvelopeSha256 { get; }
        /// <summary>Hash of the unchanged original MONO DXBC.</summary>
        public string MonoProgramSha256 { get; }
        /// <summary>Hash of the unchanged original SPI-selector DXBC.</summary>
        public string StereoProgramSha256 { get; }
        /// <summary>Hash of the separately appended compatibility DXBC.</summary>
        public string OutputProgramSha256 { get; }
        /// <summary>Complete original typed field correspondence, including both elements of paired camera fields.</summary>
        public IReadOnlyList<OriginalStaticFirstEyeField> Fields { get; }
        /// <summary>Fresh VS physical input or ordinary GS eye input register; minus one for the unchanged pixel stage.</summary>
        public int GeneratedEyeInputRegister { get; }
        /// <summary>Fresh ordinary VS eye output or GS rasterizer layer register; minus one for the unchanged pixel stage.</summary>
        public int GeneratedEyeOutputRegister { get; }
        /// <summary>Exact authored GS limit, authenticated explicit compatibility counter and remaining native stream/topology obligations; null for the strict route.</summary>
        public OriginalPairedStaticGeometryDeclaredLimit DeclaredLimitTermination { get; internal set; }
        /// <summary>Omits the separate invocation-termination contract from existing strict-route reports.</summary>
        public bool ShouldSerializeDeclaredLimitTermination() => DeclaredLimitTermination != null;
        /// <summary>Always true: geometry support and exact original GS bindings/emissions remain required.</summary>
        public bool RequiresGeometryShaderSupport => true;
        /// <summary>False: the generated VS carries an ordinary varying and does not write a rasterizer array index.</summary>
        public bool RequiresVertexArrayIndexDeviceCapability => false;
        /// <summary>Always false: no native provider, selector activation or draw service is supplied.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
