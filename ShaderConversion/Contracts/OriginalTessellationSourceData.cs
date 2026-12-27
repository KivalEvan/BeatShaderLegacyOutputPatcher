using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>Mandatory unfulfilled original native inputs and draw services for an offline tessellation owner.</summary>
    /// <remarks>Keep all original buffer bits including padding, texture/view/sampler identity, producer timing and lifetime.
    /// This descriptor never certifies a generic native provider, host camera meaning or runtime registration.</remarks>
    public sealed class OriginalTessellationSourceData
    {
        internal OriginalTessellationSourceData(int original, int stage, bool stereo, bool tessellation,
            IReadOnlyList<OriginalSpsSourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<OriginalSpsSourceSampler> samplers, IReadOnlyList<int> linked)
        { OriginalProgramIndex = original; Stage = stage; StereoInstancing = stereo; UsesTessellation = tessellation;
            Buffers = buffers; Textures = textures; InlineSamplers = samplers; LinkedOriginalProgramIndices = linked; }
        internal OriginalTessellationSourceData(int original, int stage, bool stereo, bool tessellation, bool geometry,
            IReadOnlyList<OriginalSpsSourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<OriginalSpsSourceSampler> samplers, IReadOnlyList<int> linked, IReadOnlyList<OriginalSpiPipelineArray> arrays,
            IReadOnlyList<int> stages, IReadOnlyList<int> mono, OriginalSpiStaticFirstEyeData staticFirstEye,
            OriginalSpiPipelineStructured structured = null, OriginalSpiPipelineTopologyApproximation topologyApproximation = null, OriginalSpiPipelineHullCameraCorrection hullCameraCorrection = null, OriginalSpiPipelineNativeFreeStaticCorrection nativeFreeStaticCorrection = null,
            OriginalSpiPipelinePairedStaticGeometryCorrection pairedStaticGeometryCorrection = null)
            : this(original, stage, stereo, tessellation, buffers, textures, samplers, linked)
        { PreservesOriginalPipeline = true; UsesGeometry = geometry; OriginalInstanceArrays = arrays;
            OriginalPipelineStages = stages; PairedMonoProgramIndices = mono; StaticFirstEye = staticFirstEye; StructuredSource = structured; TopologyApproximation = topologyApproximation; HullCameraCorrection = hullCameraCorrection; NativeFreeStaticCorrection = nativeFreeStaticCorrection; PairedStaticGeometryCorrection = pairedStaticGeometryCorrection; }
        /// <summary>True only for the separate preserved-source MONO/SPI pipeline contract. Compatibility code may carry the explicit static-pixel, Hull-camera, native-free static-routing or topology correction below; original programs remain unchanged.</summary>
        public bool PreservesOriginalPipeline { get; }
        /// <summary>Omits the new contract identity from existing SPS report serialization.</summary>
        public bool ShouldSerializePreservesOriginalPipeline() => PreservesOriginalPipeline;
        /// <summary>True when the complete original chain includes a geometry stage. Original GS stream/emission topology stays unchanged; TopologyApproximation describes any explicitly opted-in Hull output repair.</summary>
        public bool UsesGeometry { get; }
        /// <summary>Omits unavailable geometry evidence from existing SPS reports.</summary>
        public bool ShouldSerializeUsesGeometry() => PreservesOriginalPipeline;
        /// <summary>Complete original two-element native structures, or null for the older SPS contract.</summary>
        public IReadOnlyList<OriginalSpiPipelineArray> OriginalInstanceArrays { get; }
        /// <summary>Omits unavailable native-structure metadata from existing SPS reports.</summary>
        public bool ShouldSerializeOriginalInstanceArrays() => PreservesOriginalPipeline;
        /// <summary>Exact full original stage order, including geometry; null for the older four-stage SPS contract.</summary>
        public IReadOnlyList<int> OriginalPipelineStages { get; }
        /// <summary>Omits unavailable pipeline identity from existing SPS reports.</summary>
        public bool ShouldSerializeOriginalPipelineStages() => PreservesOriginalPipeline;
        /// <summary>Every exact original MONO partner of this SPI stage; null for the older SPS contract.</summary>
        public IReadOnlyList<int> PairedMonoProgramIndices { get; }
        /// <summary>Omits unavailable source pairing from existing SPS reports.</summary>
        public bool ShouldSerializePairedMonoProgramIndices() => PreservesOriginalPipeline;
        /// <summary>Exact paired field/source hashes for a corrected first-eye pixel derivative, or null for byte-identical compatibility code.</summary>
        public OriginalSpiStaticFirstEyeData StaticFirstEye { get; }
        /// <summary>Omits absent static-pixel corrections from existing and byte-preserving reports.</summary>
        public bool ShouldSerializeStaticFirstEye() => StaticFirstEye != null;
        /// <summary>Complete retained original readonly structured SRV, or null.</summary>
        public OriginalSpiPipelineStructured StructuredSource { get; }
        /// <summary>Omits absent structured input obligations from existing reports.</summary>
        public bool ShouldSerializeStructuredSource() => StructuredSource != null;
        /// <summary>Explicitly opted-in Hull topology approximation, or null. This does not claim source visual parity.</summary>
        public OriginalSpiPipelineTopologyApproximation TopologyApproximation { get; }
        /// <summary>Omits absent topology approximations from existing reports.</summary>
        public bool ShouldSerializeTopologyApproximation() => TopologyApproximation != null;
        /// <summary>Complete paired native-field/source correspondence for a corrected Hull first-eye read, or null.</summary>
        public OriginalSpiPipelineHullCameraCorrection HullCameraCorrection { get; }
        /// <summary>Omits absent Hull camera corrections from existing reports.</summary>
        public bool ShouldSerializeHullCameraCorrection() => HullCameraCorrection != null;
        /// <summary>Exact native-free static MONO/SPI pair and compatibility routing correction, or null. Constant source output is not declared inert.</summary>
        public OriginalSpiPipelineNativeFreeStaticCorrection NativeFreeStaticCorrection { get; }
        /// <summary>Omits absent static-pair corrections from existing reports.</summary>
        public bool ShouldSerializeNativeFreeStaticCorrection() => NativeFreeStaticCorrection != null;
        /// <summary>Separately qualified complete source control/opaque VertexID and conditional contributing-exit proof, or null.</summary>
        public OriginalPipelineSourceControlData SourceControl { get; internal set; }
        /// <summary>Omits the separate source-control contract from legacy reports when absent.</summary>
        public bool ShouldSerializeSourceControl() => SourceControl != null;
        /// <summary>Exact original MONO/static-SPI geometry correspondence and generated routing, without native admission.</summary>
        public OriginalSpiPipelinePairedStaticGeometryCorrection PairedStaticGeometryCorrection { get; }
        /// <summary>Omits unavailable paired geometry evidence from existing reports.</summary>
        public bool ShouldSerializePairedStaticGeometryCorrection() => PairedStaticGeometryCorrection != null;
        /// <summary>Index in the retained original target program table.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Original DXBC stage: 1 vertex, 2 geometry, 3 hull, 4 domain or 0 pixel.</summary>
        public int Stage { get; }
        /// <summary>True for SPS-derived SPI or, under PreservesOriginalPipeline, retained original SPI; false for MONO.</summary>
        public bool StereoInstancing { get; }
        /// <summary>True for a complete Hull/Domain chain; the explicit pipeline flag distinguishes retained five-stage GS chains from the older four-stage SPS route.</summary>
        public bool UsesTessellation { get; }
        /// <summary>Whole original native groups and slots, including padding and unread words.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>All original texture dimensions, native view identities and sampler associations.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>All original inline sampler descriptors.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers { get; }
        /// <summary>Every original cross-stage partner in a qualified complete chain permitted by every shared stage keyword domain.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Always false. Offline compilation establishes no native producers or runtime draw services.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Always true: retain all original native source bits and resource views.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>Always true: paired source draws must have identical non-eye native inputs; only the adapted exclusive singleton eye word is excepted.</summary>
        public bool RequiresIdenticalPairedNonEyeInputs => true;
        /// <summary>Always true: retain original per-eye pixel extent, derivative/sample footprint and depth convention. Direct consumed pixel x/y is rejected.</summary>
        public bool RequiresOriginalPerEyePixelExtent => true;
        /// <summary>True for tessellation passes: native three-control-point patch topology, original stage bindings, phases and patch/tessfactor execution remain unfulfilled.</summary>
        public bool RequiresOriginalPatchDrawAndStageBindings => UsesTessellation;
        /// <summary>True for tessellation passes: every patch control point must share its physical instance and eye; preserve original control-point order.</summary>
        public bool RequiresConsistentPatchInstanceAndEye => UsesTessellation;
        /// <summary>True for SPS Domain shaders: native OPTIONS3 VPAndRTArrayIndexFromAnyShaderFeedingRasterizer must permit the generated Domain layer output.</summary>
        public bool RequiresDomainArrayIndexDeviceCapability => !PreservesOriginalPipeline && UsesTessellation && StereoInstancing && Stage == 4;
    }

    /// <summary>Unfulfilled original interleaved native array layout. Every element bit and padding word remains source data.</summary>
    public sealed class OriginalSpiPipelineArray
    {
        internal OriginalSpiPipelineArray(string group, string structure, int register, int stride, IReadOnlyList<RuntimeBufferParameter> fields)
        { GroupName = group; StructureName = structure; Register = register; ElementStrideBytes = stride; Fields = fields; }
        /// <summary>Exact original native group name.</summary>
        public string GroupName { get; }
        /// <summary>Exact original structure name.</summary>
        public string StructureName { get; }
        /// <summary>Original constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Unchanged original element stride, in bytes.</summary>
        public int ElementStrideBytes { get; }
        /// <summary>Original metadata element count; always two.</summary>
        public int ElementCount => 2;
        /// <summary>Original field names, types, offsets and shapes within each unchanged element.</summary>
        public IReadOnlyList<RuntimeBufferParameter> Fields { get; }
        /// <summary>Always false. Native bits, base/count bounds, ownership and lifetime remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }
    /// <summary>Unfulfilled original readonly structured source; no native producer, capacity or values are supplied.</summary>
    public sealed class OriginalSpiPipelineStructured
    {
        internal OriginalSpiPipelineStructured(string name, int register, int stride)
        { Name = name; Register = register; ElementStrideBytes = stride; }
        /// <summary>Exact retained native resource name.</summary>
        public string Name { get; }
        /// <summary>Exact original readonly SRV register.</summary>
        public int Register { get; }
        /// <summary>Exact declaration/load stride in bytes.</summary>
        public int ElementStrideBytes { get; }
        /// <summary>Always false. Original view, bits, capacity, modulo-UInt32 B+V and OOB behavior remain required.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>Explicit opt-in compatibility repair of the stored triangle-Hull to point-GS contradiction.</summary>
    public sealed class OriginalSpiPipelineTopologyApproximation
    {
        internal OriginalSpiPipelineTopologyApproximation(int original, string source, string output, IReadOnlyList<int> offsets)
        { OriginalProgramIndex = original; OriginalProgramSha256 = source; OutputProgramSha256 = output; ChangedInstructionOffsets = offsets; }
        /// <summary>Unchanged retained original Hull program index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>SHA-256 of the retained original Hull DXBC.</summary>
        public string OriginalProgramSha256 { get; }
        /// <summary>SHA-256 of the appended point-output Hull compatibility DXBC.</summary>
        public string OutputProgramSha256 { get; }
        /// <summary>Exact source token offsets changed from triangle-CW/CCW to point output.</summary>
        public IReadOnlyList<int> ChangedInstructionOffsets { get; }
        /// <summary>Always true: tessellation density and placement may differ from the intended original triangle pipeline.</summary>
        public bool MayChangeDensityAndPlacement => true;
        /// <summary>Always false. Complete native stages, draws, inputs and explicit approximation acceptance remain required.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>Paired source proof for Hull camera reads indexed by the original control-point physical carrier.</summary>
    public sealed class OriginalSpiPipelineHullCameraCorrection
    {
        internal OriginalSpiPipelineHullCameraCorrection(int mono, string monoHash, string stereoHash, string outputHash,
            IReadOnlyList<ShaderConversion.Core.OriginalStaticFirstEyeField> fields)
        { MonoProgramIndex = mono; MonoProgramSha256 = monoHash; StereoProgramSha256 = stereoHash; OutputProgramSha256 = outputHash; Fields = fields; }
        /// <summary>Exact retained MONO Hull partner.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>SHA-256 of the exact original MONO Hull.</summary>
        public string MonoProgramSha256 { get; }
        /// <summary>SHA-256 of the exact original static-first-eye SPI Hull.</summary>
        public string StereoProgramSha256 { get; }
        /// <summary>SHA-256 of the final appended compatibility Hull, including an explicit topology repair when present.</summary>
        public string OutputProgramSha256 { get; }
        /// <summary>Complete original native-field associations; these supply no values or provider.</summary>
        public IReadOnlyList<ShaderConversion.Core.OriginalStaticFirstEyeField> Fields { get; }
        /// <summary>Always false. Consistent physical instance across every patch CP, original native fields and stage delivery remain required.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>Exact native-free original static source pair; generated routing supplies no native draw or pass role.</summary>
    public sealed class OriginalSpiPipelineNativeFreeStaticCorrection
    {
        internal OriginalSpiPipelineNativeFreeStaticCorrection(int mono, string monoHash, string stereoHash, string outputHash)
        { MonoProgramIndex = mono; MonoProgramSha256 = monoHash; StereoProgramSha256 = stereoHash; OutputProgramSha256 = outputHash; }
        /// <summary>Original MONO partner index in the retained source table.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>SHA-256 of the exact original MONO program.</summary>
        public string MonoProgramSha256 { get; }
        /// <summary>SHA-256 of the byte-identical original SPI-selector program.</summary>
        public string StereoProgramSha256 { get; }
        /// <summary>SHA-256 of the appended compatibility program with fresh routing.</summary>
        public string OutputProgramSha256 { get; }
        /// <summary>Always false. Exact original clip, viewport, target, pass selection and draw services remain unfulfilled.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

}
