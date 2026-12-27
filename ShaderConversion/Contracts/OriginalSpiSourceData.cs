using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Unfulfilled native inputs and selection for a preserved original SPI program in flat serialized storage.</summary>
    /// <remarks>No player parameter/bucket, host alias, resource provider or draw admission is inferred. Retain every original buffer bit,
    /// resource view, sampler, source eye/viewport/depth convention, producer timing and lifetime.</remarks>
    public sealed class OriginalSpiSourceData
    {
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye = null, OriginalSpiCameraPositionData cameraPosition = null)
            : this(original, layout, mono, linked, staticFirstEye, cameraPosition, null, null) { }
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye, OriginalSpiCameraPositionData cameraPosition,
            IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairedMonoBufferViews)
            : this(original, layout, mono, linked, staticFirstEye, cameraPosition, originalBufferViewReads, pairedMonoBufferViews, null) { }
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye, OriginalSpiCameraPositionData cameraPosition,
            IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairedMonoBufferViews,
            OriginalSpiConstantCarrierData constantCarrier)
            : this(original, layout, mono, linked, staticFirstEye, cameraPosition, originalBufferViewReads, pairedMonoBufferViews, constantCarrier, null) { }
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye, OriginalSpiCameraPositionData cameraPosition,
            IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairedMonoBufferViews,
            OriginalSpiConstantCarrierData constantCarrier, OriginalSpiUniformClippedExitData uniformClippedExit)
            : this(original, layout, mono, linked, staticFirstEye, cameraPosition, originalBufferViewReads, pairedMonoBufferViews,
                constantCarrier, uniformClippedExit, null) { }
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye, OriginalSpiCameraPositionData cameraPosition,
            IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairedMonoBufferViews,
            OriginalSpiConstantCarrierData constantCarrier, OriginalSpiUniformClippedExitData uniformClippedExit,
            OriginalSpiNativeFreeVaryingPairData nativeFreeVaryingPair)
            : this(original, layout, mono, linked, staticFirstEye, cameraPosition, originalBufferViewReads, pairedMonoBufferViews,
                constantCarrier, uniformClippedExit, nativeFreeVaryingPair, null) { }
        internal OriginalSpiSourceData(int original, OriginalSpiSourceLayout layout, IReadOnlyList<int> mono, IReadOnlyList<int> linked,
            OriginalSpiStaticFirstEyeData staticFirstEye, OriginalSpiCameraPositionData cameraPosition,
            IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads, IEnumerable<OriginalSpiPairedMonoBufferViews> pairedMonoBufferViews,
            OriginalSpiConstantCarrierData constantCarrier, OriginalSpiUniformClippedExitData uniformClippedExit,
            OriginalSpiNativeFreeVaryingPairData nativeFreeVaryingPair, OriginalSpiLayerParityRepairData layerParityRepair,
            OriginalSpiTwoElementArrayBoundsRepairData arrayBoundsRepair = null)
        { OriginalProgramIndex = original; Plan = layout.Plan; Buffers = layout.Buffers; Textures = layout.Textures;
            InlineSamplers = layout.Samplers; PairedMonoProgramIndices = mono; LinkedOriginalProgramIndices = linked;
            LayerParityRepair = layerParityRepair; ArrayBoundsRepair = arrayBoundsRepair;
            StaticFirstEye = staticFirstEye; CameraPosition = cameraPosition; ConstantCarrier = constantCarrier; UniformClippedExit = uniformClippedExit; NativeFreeVaryingPair = nativeFreeVaryingPair;
            OriginalBufferViewReads = Array.AsReadOnly((originalBufferViewReads ?? Array.Empty<OriginalConstantBufferViewRead>()).ToArray());
            PairedMonoBufferViews = Array.AsReadOnly((pairedMonoBufferViews ?? Array.Empty<OriginalSpiPairedMonoBufferViews>()).ToArray()); }
        /// <summary>Index in the immutable original D3D11 program table.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Exact original SM4/SM5 fields/resources; optional descriptors separately identify derivative address/routing corrections. NativeFreeVaryingPair supplies fresh delivery rather than original instance/eye provenance.</summary>
        public Original2021StagePlan Plan { get; }
        /// <summary>Unchanged flat native constant-buffer groups and their complete extents. The companion OriginalInstanceSourceData requirement describes structure arrays.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Every original texture view and sampler association, without a supplied producer.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>Every original inline sampler descriptor.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers { get; }
        /// <summary>Original same-stage MONO programs with the exact model/tier/features of this SPI selector.</summary>
        public IReadOnlyList<int> PairedMonoProgramIndices { get; }
        /// <summary>All feature/tier-compatible original opposite-stage SPI identities whose preserved interfaces and selected derivatives were linked.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Explicitly approved two-element camera-array bounds repair, or null. Outside-element selectors return zero.</summary>
        public OriginalSpiTwoElementArrayBoundsRepairData ArrayBoundsRepair { get; }
        /// <summary>Omits absent repair metadata from existing reports.</summary>
        public bool ShouldSerializeArrayBoundsRepair() => ArrayBoundsRepair != null;
        /// <summary>Explicitly approved literal-zero layer routing repair, or null. This changes authored target-layer behavior.</summary>
        public OriginalSpiLayerParityRepairData LayerParityRepair { get; }
        /// <summary>Omits the optional repair descriptor from unchanged legacy reports.</summary>
        public bool ShouldSerializeLayerParityRepair() => LayerParityRepair != null;
        /// <summary>Complete consumer-qualified literal-carrier binding, or null for ordinary instance transfer/unobserved-carrier proofs.</summary>
        public OriginalSpiConstantCarrierData ConstantCarrier { get; }
        /// <summary>Omits the additive literal binding from legacy reports when absent.</summary>
        public bool ShouldSerializeConstantCarrier() => ConstantCarrier != null;
        /// <summary>Complete native-free MONO/SPI varying cohort and fresh target routing, or null. Original physical/eye provenance is not inferred.</summary>
        public OriginalSpiNativeFreeVaryingPairData NativeFreeVaryingPair { get; }
        /// <summary>Omits the new source/delivery descriptor from existing reports when absent.</summary>
        public bool ShouldSerializeNativeFreeVaryingPair() => NativeFreeVaryingPair != null;
        /// <summary>Separately qualified whole-draw clipped exit; routing origins are proved at rasterizing exits only.</summary>
        public OriginalSpiUniformClippedExitData UniformClippedExit { get; }
        /// <summary>Omits the conditional clipping descriptor from existing reports when absent.</summary>
        public bool ShouldSerializeUniformClippedExit() => UniformClippedExit != null;
        /// <summary>Separately proved original static pair and generated mechanics, or null when that correction is absent.</summary>
        public OriginalSpiStaticFirstEyeData StaticFirstEye { get; }
        /// <summary>Omits the optional descriptor from Json.NET legacy reports when no static pair is adapted.</summary>
        public bool ShouldSerializeStaticFirstEye() => StaticFirstEye != null;
        /// <summary>Separately proved fixed-camera correction in an existing SPI fragment, or null when source camera reads are unchanged.</summary>
        public OriginalSpiCameraPositionData CameraPosition { get; }
        /// <summary>Omits the optional camera descriptor from legacy reports when no camera derivative is generated.</summary>
        public bool ShouldSerializeCameraPosition() => CameraPosition != null;
        /// <summary>Exact unchanged SPI read occurrences requiring original native views, rather than proved field bounds.</summary>
        /// <remarks>Retain resource identity, visible origin/extent including ranged bindings, binding/null state, all accessible bits
        /// including padding and storage beyond nominal metadata, producer timing, draw/eye association and lifetime. No native view is supplied.</remarks>
        public IReadOnlyList<OriginalConstantBufferViewRead> OriginalBufferViewReads { get; }
        /// <summary>Omits unused view obligations from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOriginalBufferViewReads() => OriginalBufferViewReads.Count != 0;
        /// <summary>Actual original-view obligations used when qualifying this selector's retained paired MONO sources.</summary>
        /// <remarks>These do not authorize selecting MONO with the compatibility marker or supplying any native view.</remarks>
        public IReadOnlyList<OriginalSpiPairedMonoBufferViews> PairedMonoBufferViews { get; }
        /// <summary>Omits paired source-view obligations when every paired source had a bounded proof.</summary>
        public bool ShouldSerializePairedMonoBufferViews() => PairedMonoBufferViews.Count != 0;
        /// <summary>Always true: retain unread fields and padding as well as consumed source words.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>Always true: paired dispatch, source native first-instance units and same-eye delivery require independent proof.</summary>
        public bool RequiresOriginalNativeDispatch => true;
        /// <summary>Always false. Offline qualification never grants native registration, producers or rendering.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>Immutable source identities for a complete literal UInt32 carrier cohort; no genuine instance transfer or native admission is asserted.</summary>
    public sealed class OriginalSpiConstantCarrierData
    {
        internal OriginalSpiConstantCarrierData(uint value, int stage, bool indexedFragments, IEnumerable<OriginalConstantCarrierProgram> programs)
        {
            if (value != 0) throw new ArgumentOutOfRangeException(nameof(value), "The qualified base-only carrier is literal UInt32 zero");
            Value = value; Stage = stage; FragmentArrayIndex = indexedFragments ? "B" : null; Programs = Array.AsReadOnly(programs.ToArray());
        }
        /// <summary>Exact original UInt32 zero bits, retained without replacing them with an instance ID.</summary>
        public uint Value { get; }
        /// <summary>Source owner stage: vertex1 or fragment0.</summary>
        public int Stage { get; }
        /// <summary>All compatible original producer and final consumer program/record identities, including paired MONO cohorts.</summary>
        public IReadOnlyList<OriginalConstantCarrierProgram> Programs { get; }
        /// <summary>Actual fragment native-array index. Original zero-carrier shift/add operations select base B, while geometry separately uses B+V.</summary>
        public string FragmentArrayIndex { get; }
        /// <summary>Omits an index expression when no fragment reads indexed arrays.</summary>
        public bool ShouldSerializeFragmentArrayIndex() => FragmentArrayIndex != null;
        /// <summary>Always false: the literal varying does not carry a genuine logical or physical instance ID.</summary>
        public bool TransfersInstanceId => false;
        /// <summary>Always false: literal-source proof supplies no native views, values, producers, draws or rendering permission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>One exact original record and its selected stage program in a constant-carrier cohort.</summary>
    public sealed class OriginalConstantCarrierProgram
    {
        internal OriginalConstantCarrierProgram(int index, int stage, bool stereo, string record, string source, string final)
        { OriginalProgramIndex = index; Stage = stage; Stereo = stereo; RecordSha256 = record; OriginalDxbcSha256 = source; FinalDxbcSha256 = final; }
        /// <summary>Index in the retained original program table.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Vertex1 or fragment0.</summary>
        public int Stage { get; }
        /// <summary>Whether this is an original SPI selector; false identifies a retained MONO selector.</summary>
        public bool Stereo { get; }
        /// <summary>Hash of the whole original serialized record, including model, tier, keywords and native metadata.</summary>
        public string RecordSha256 { get; }
        /// <summary>Hash of the complete original stage bytecode.</summary>
        public string OriginalDxbcSha256 { get; }
        /// <summary>Hash of the exact selected stage bytecode checked by the compound proof.</summary>
        public string FinalDxbcSha256 { get; }
    }

    /// <summary>Actual unchanged native-view read occurrences in one retained original paired MONO program.</summary>
    public sealed class OriginalSpiPairedMonoBufferViews
    {
        internal OriginalSpiPairedMonoBufferViews(int program, IEnumerable<OriginalConstantBufferViewRead> reads)
        { OriginalProgramIndex = program; Reads = Array.AsReadOnly(reads.ToArray()); }
        /// <summary>Exact original D3D11 program-table index; its original selector remains unchanged.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Immutable declaration/read words and occurrence identities; native view delivery remains unfulfilled.</summary>
        public IReadOnlyList<OriginalConstantBufferViewRead> Reads { get; }
    }

    /// <summary>Both immutable source identities and the separately generated static-first-eye SPI contract.</summary>
    /// <remarks>No original program or metadata is rewritten. The mapped derivative requires exact corresponding source-eye
    /// viewport/depth transforms and identical paired non-eye inputs; no value, provider or draw admission is inferred.</remarks>
    public sealed class OriginalSpiStaticFirstEyeData
    {
        internal OriginalSpiStaticFirstEyeData(int mono, OriginalStaticFirstEyePlan plan, IReadOnlyList<OriginalSpsSourceBuffer> buffers,
            string monoRecord, string stereoRecord, string monoEnvelope, string stereoEnvelope, string monoDxbc, string stereoDxbc, string generated)
        { MonoProgramIndex = mono; Plan = plan; MonoBuffers = buffers; MonoRecordSha256 = monoRecord; StereoRecordSha256 = stereoRecord;
            MonoEnvelopeSha256 = monoEnvelope; StereoEnvelopeSha256 = stereoEnvelope; MonoDxbcSha256 = monoDxbc; StereoDxbcSha256 = stereoDxbc; GeneratedDxbcSha256 = generated; }
        /// <summary>Original paired MONO program index in the unchanged prefix.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>Complete original MONO/stereo metadata and exact field-role associations used by the generated derivative.</summary>
        public OriginalStaticFirstEyePlan Plan { get; }
        /// <summary>Every original MONO native group, register, field and whole extent; stereo groups remain in the enclosing descriptor.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> MonoBuffers { get; }
        /// <summary>SHA-256 of the complete unmodified MONO serialized record.</summary>
        public string MonoRecordSha256 { get; }
        /// <summary>SHA-256 of the complete unmodified static stereo serialized record.</summary>
        public string StereoRecordSha256 { get; }
        /// <summary>SHA-256 of the complete original MONO envelope, including opaque prologue and native bindings.</summary>
        public string MonoEnvelopeSha256 { get; }
        /// <summary>SHA-256 of the complete original stereo envelope, including its independently retained opaque prologue and native bindings.</summary>
        public string StereoEnvelopeSha256 { get; }
        /// <summary>SHA-256 of the complete original MONO DXBC.</summary>
        public string MonoDxbcSha256 { get; }
        /// <summary>SHA-256 of the complete original static stereo DXBC.</summary>
        public string StereoDxbcSha256 { get; }
        /// <summary>SHA-256 of the generated same-eye field-indexed derivative: parity/layer/viewport in VS, flat rasterizer-eye input in PS.</summary>
        public string GeneratedDxbcSha256 { get; }
        /// <summary>Always true: supply viewport[E] with its exact original origin, extent, scissor and depth convention.</summary>
        public bool RequiresOriginalSourceViewportArray => true;
        /// <summary>Always true: both paired eyes must retain identical non-eye native bits, resources and source draw association.</summary>
        public bool RequiresIdenticalPairedNonEyeInputs => true;
        /// <summary>Always false. The descriptor supplies no native source data, scheduling or draw admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
}
