using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>Unfulfilled whole-source native inputs for one original SPS stage; never a generic native-provider contract.</summary>
    /// <remarks>Keep every original bit, including unread fields and padding, resource views, samplers, native resolution,
    /// producer timing and lifetime. Packed screen coordinates and source stereo rows are unchanged. No camera semantics,
    /// defaults, host aliases or runtime admission are inferred. The consumer must independently prove paired draw delivery.</remarks>
    public sealed class OriginalSpsSourceData
    {
        internal OriginalSpsSourceData(int original, int stage, bool stereo, IReadOnlyList<OriginalSpsSourceBuffer> buffers,
            IReadOnlyList<OriginalSpsSourceTexture> textures, IReadOnlyList<OriginalSpsSourceSampler> samplers,
            IReadOnlyList<int> linked, ShaderConversion.Core.OriginalProceduralParticleInstancingPlan proceduralParticle = null, bool routesOriginalSourceViewports = false, OriginalSpsSourceVertexId vertexId = null, OriginalSpsSourceOccurrence compatibilityOccurrence = null)
        { OriginalProgramIndex = original; Stage = stage; StereoInstancing = stereo; Buffers = buffers; Textures = textures; InlineSamplers = samplers; LinkedOriginalProgramIndices = linked; ProceduralParticle = proceduralParticle; RoutesOriginalSourceViewports = routesOriginalSourceViewports; VertexId = vertexId; CompatibilityOccurrence = compatibilityOccurrence; }
        /// <summary>Index in the retained original target program table.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Exact added metadata occurrence when complete encoded compatibility payloads are shared, or null for the unchanged positional report contract.</summary>
        public OriginalSpsSourceOccurrence CompatibilityOccurrence { get; }
        /// <summary>Omits the optional occurrence from Json.NET output for legacy positional reports, preserving their existing serialized bytes.</summary>
        public bool ShouldSerializeCompatibilityOccurrence() => CompatibilityOccurrence != null;
        /// <summary>Original stage: 1 vertex or 0 pixel.</summary>
        public int Stage { get; }
        /// <summary>True when the described stage uses stereo instancing; false for a retained non-SPI source.</summary>
        public bool StereoInstancing { get; }
        /// <summary>Every original native group and slot; no group is renamed or resized.</summary>
        public IReadOnlyList<OriginalSpsSourceBuffer> Buffers { get; }
        /// <summary>Every original texture slot, dimension and sampler association.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>All original inline sampler descriptors.</summary>
        public IReadOnlyList<OriginalSpsSourceSampler> InlineSamplers { get; }
        /// <summary>Every source-stage pairing permitted by shared keyword domains, matching model and hardware tier, whose compiled linkage was checked.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Always false. No original input producer or source-to-host delivery is certified.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Exact compiled structured-SRV/index contract for an original procedural vertex, or null. Shadow animation-frame reads require a unique complete compiled proof; its source producer, resource, draw and paired entry sequences remain unfulfilled.</summary>
        public ShaderConversion.Core.OriginalProceduralParticleInstancingPlan ProceduralParticle { get; }
        /// <summary>Consumed original IA-generated UInt32 VertexID and its unfulfilled native draw/association contract, or null.</summary>
        public OriginalSpsSourceVertexId VertexId { get; }
        /// <summary>Always true: whole native groups, including padding and unused words, must remain bit-exact for the original draw.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>True for the existing source route: SPI layers retain the original SPS per-eye pixel extent, sampling footprint and depth convention, with consumed pixel x/y rejected. False only for the explicit original-source viewport array route.</summary>
        public bool RequiresOriginalPerEyePixelExtent => !RoutesOriginalSourceViewports;
        /// <summary>True only for the separately qualified source route whose VS writes both viewport E and render-target layer E. Supply viewport[E] with the actual original source origin, extent and depth transform; no source placement or producer is inferred.</summary>
        public bool RoutesOriginalSourceViewports { get; }
        /// <summary>True requires a two-entry native viewport array with exact original source x/y origins, width/height and MinDepth/MaxDepth. This unfulfilled data contract depends on the concrete generated SV_ViewportArrayIndex write.</summary>
        public bool RequiresOriginalSourceViewportArray => RoutesOriginalSourceViewports;
        /// <summary>Always true: paired source draws must have identical non-eye native buffer bits (including padding), resource views and samplers. The adapted singleton eye word is the sole exception. A differing source input requires another proved route.</summary>
        public bool RequiresIdenticalPairedNonEyeInputs => true;
    }

    /// <summary>Binds one retained metadata occurrence and its source obligation to a shared complete compatibility envelope.</summary>
    /// <remarks>The enclosing requirement supplies the subshader/pass and source stage/program identity. This association
    /// never combines metadata records or native obligations and supplies no original inputs or runtime admission.</remarks>
    public sealed class OriginalSpsSourceOccurrence
    {
        internal OriginalSpsSourceOccurrence(int program, int record, string hash)
        { CompatibilityProgramIndex = program; RecordIndex = record; RecordSha256 = hash; }
        /// <summary>Absolute index in the complete target program table; it is beyond the unchanged original prefix.</summary>
        public int CompatibilityProgramIndex { get; }
        /// <summary>Zero-based position in this pass/stage's full m_SubPrograms array, including original and foreign records.</summary>
        public int RecordIndex { get; }
        /// <summary>Lowercase SHA-256 of the complete added record encoded by WriteToByteArray(false), including every field and array in canonical little-endian order.</summary>
        public string RecordSha256 { get; }
    }

    /// <summary>An unchanged genuine scalar-x SV_VertexID input. This describes an unfulfilled source draw, never a supplied attribute.</summary>
    /// <remarks>Both paired instances must retain the exact original topology, vertex/index buffers and index format, indexed/nonindexed mode,
    /// count, start/base parameters, IA-generated UInt32 ID sequence and association with vertex data. No source draw parameters,
    /// ID rebasing/clamping, indirect argument producer or native delivery are inferred. Differing source-eye draws must reject.</remarks>
    public sealed class OriginalSpsSourceVertexId
    {
        internal OriginalSpsSourceVertexId(uint register) { InputRegister = register; }
        /// <summary>Retained original v register; its UInt32 scalar-x declaration, signature and every compiled read remain unchanged.</summary>
        public uint InputRegister { get; }
        /// <summary>Always true: retain each complete original IA-generated ID sequence and its vertex-data association for both paired eyes.</summary>
        public bool RequiresExactOriginalDrawAndIdAssociation => true;
        /// <summary>Always false. No original draw or native ID producer has been certified.</summary>
        public bool RuntimeAdmissionAllowed => false;
    }

    /// <summary>An unchanged original native constant-buffer group and its compiled binding.</summary>
    public sealed class OriginalSpsSourceBuffer
    {
        internal OriginalSpsSourceBuffer(int register, RuntimeNativeBufferPlan layout, bool eye)
        { Register = register; Layout = layout; ContainsAdaptedInt32Eye = eye; }
        /// <summary>Unchanged cb register.</summary>
        public int Register { get; }
        /// <summary>Original whole-group size and declared vector/matrix layout. All members remain source data, not provider eligibility.</summary>
        public RuntimeNativeBufferPlan Layout { get; }
        /// <summary>Only a proved direct singleton Int32 unity_StereoEyeIndex read is replaced; the original group itself remains intact.</summary>
        public bool ContainsAdaptedInt32Eye { get; }
    }

    /// <summary>An unchanged original resource binding; content, view, mips and producer remain unfulfilled.</summary>
    public sealed class OriginalSpsSourceTexture
    {
        internal OriginalSpsSourceTexture(string name, int register, int dimension, int sampler)
        { BindingName = name; Register = register; UnityDimension = dimension; SamplerRegister = sampler; }
        /// <summary>Original native property name.</summary>
        public string BindingName { get; }
        /// <summary>Original t register.</summary>
        public int Register { get; }
        /// <summary>Original serialized Unity resource dimension.</summary>
        public int UnityDimension { get; }
        /// <summary>Original s register, or -1 for loads without an associated sampler.</summary>
        public int SamplerRegister { get; }
    }

    /// <summary>An unchanged original inline sampler descriptor.</summary>
    public sealed class OriginalSpsSourceSampler
    {
        internal OriginalSpsSourceSampler(int register, long descriptor) { Register = register; Descriptor = descriptor; }
        /// <summary>Original s register.</summary>
        public int Register { get; }
        /// <summary>Exact serialized sampler settings; no default state is inferred.</summary>
        public long Descriptor { get; }
    }
}
