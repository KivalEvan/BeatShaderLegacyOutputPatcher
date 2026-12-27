using System;
using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Unfulfilled exact original 2021 native stage inputs and selection; never a provider or draw authorization.</summary>
    /// <remarks>Original arithmetic and native addresses remain unchanged. The ordinary route retains existing source parity;
    /// a separate StaticFirstEye descriptor qualifies derivative vertex parity/layer/VP indexing or pixel flat-eye field indexing. Retain source common/variant composition, every buffer bit including
    /// padding, resource views, samplers, per-eye viewport/depth state, producer timing and draw lifetime. Native stored-program
    /// selection and shader-entry first-instance semantics are unverified. No host aliases, defaults or runtime admission are supplied.</remarks>
    public sealed class Original2021SourceData
    {
        internal Original2021SourceData(int program, int parameter, int bucket, Original2021StagePlan plan,
            IReadOnlyList<Original2021SourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<int> linked, bool appendedLayer)
            : this(program, parameter, bucket, plan, buffers, textures, linked, appendedLayer, null) { }
        internal Original2021SourceData(int program, int parameter, int bucket, Original2021StagePlan plan,
            IReadOnlyList<Original2021SourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<int> linked, bool appendedLayer, Original2021StaticFirstEyeSourceData staticFirstEye, bool unobservedInstanceCarrier = false)
            : this(program, parameter, bucket, plan, buffers, textures, linked, appendedLayer, staticFirstEye,
                  unobservedInstanceCarrier, null) { }
        internal Original2021SourceData(int program, int parameter, int bucket, Original2021StagePlan plan,
            IReadOnlyList<Original2021SourceBuffer> buffers, IReadOnlyList<OriginalSpsSourceTexture> textures,
            IReadOnlyList<int> linked, bool appendedLayer, Original2021StaticFirstEyeSourceData staticFirstEye,
            bool unobservedInstanceCarrier, IReadOnlyList<OriginalConstantBufferViewRead> originalBufferViewReads)
        { OriginalProgramIndex = program; OriginalParameterIndex = parameter; OriginalPlayerBucket = bucket; Plan = plan;
            Buffers = buffers; Textures = textures; LinkedOriginalProgramIndices = linked; AppendedVertexLayer = appendedLayer; StaticFirstEye = staticFirstEye; UnobservedInstanceCarrier = unobservedInstanceCarrier;
            OriginalBufferViewReads = Array.AsReadOnly((originalBufferViewReads ?? Array.Empty<OriginalConstantBufferViewRead>()).ToArray()); }
        /// <summary>Retained original mixed-table executable entry index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Retained original mixed-table parameter entry index; additions reuse this entry exactly.</summary>
        public int OriginalParameterIndex { get; }
        /// <summary>Original player tier bucket. This bounded route requires collapsed bucket 3.</summary>
        public int OriginalPlayerBucket { get; }
        /// <summary>Metadata-bound unchanged source addresses, resource declarations and conditional two-element draw bounds.</summary>
        public Original2021StagePlan Plan { get; }
        /// <summary>Every original native group and both stored layout extents, without flattening or replacing shared metadata.</summary>
        public IReadOnlyList<Original2021SourceBuffer> Buffers { get; }
        /// <summary>All original resource names, dimensions, slots and sampler associations; native views remain unfulfilled.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> Textures { get; }
        /// <summary>All selector-compatible original opposite-stage programs whose compiled linkage was checked.</summary>
        public IReadOnlyList<int> LinkedOriginalProgramIndices { get; }
        /// <summary>Always false. Offline preservation does not provide any native producer or selection/draw service.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>True when the appended SPI vertex gains fresh layer mechanics. Native OPTIONS3 support and same-eye delivery remain mandatory.</summary>
        public bool AppendedVertexLayer { get; }
        /// <summary>Exact paired MONO source and separate fixed-first-eye proof, or null for the unchanged original-instance route.</summary>
        /// <remarks>A non-null descriptor adds derivative vertex parity/layer/VP indexing or pixel flat-eye field indexing at unchanged native offsets.
        /// Every original record and native parameter entry remains immutable; camera values, source textures and native dispatch remain unfulfilled.</remarks>
        public Original2021StaticFirstEyeSourceData StaticFirstEye { get; }
        /// <summary>True only when every compatible original fragment occurrence in this pass/model/tier/keyword cohort independently proves that the flat instance-carrier lane is unconsumed.</summary>
        /// <remarks>LinkedOriginalProgramIndices identifies the complete compatible fragment program set. Preserve original occurrence selection and all other source, layer and native-delivery obligations; no fragment substitution or runtime admission is authorized.</remarks>
        public bool UnobservedInstanceCarrier { get; }
        /// <summary>Always true: include unread fields and padding in every complete original common and variant input.</summary>
        public bool RequiresAllOriginalBufferBits => true;
        /// <summary>Always true: native first/count units, original base values and complete paired-eye draws require independent delivery proof.</summary>
        public bool RequiresOriginalNativeDispatch => true;
        /// <summary>Exact original read occurrences whose unbounded or padding access requires unchanged native views.</summary>
        /// <remarks>These are not bounded-field proofs. Each original resource identity, visible origin/extent (including range
        /// bindings), binding/null state, all accessible bits including padding and storage beyond nominal metadata, producer
        /// timing, draw/eye association and lifetime must be preserved. No view values or native producer are supplied.</remarks>
        public IReadOnlyList<OriginalConstantBufferViewRead> OriginalBufferViewReads { get; }
        /// <summary>Omits unused view obligations from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOriginalBufferViewReads() => OriginalBufferViewReads.Count != 0;
    }

    /// <summary>Report-bound MONO selector needed to reproduce a separately qualified static first-eye derivative.</summary>
    public sealed class Original2021StaticFirstEyeSourceData
    {
        internal Original2021StaticFirstEyeSourceData(int program, int parameter, int bucket, Original2021StaticFirstEyePlan plan)
        { MonoProgramIndex = program; MonoParameterIndex = parameter; MonoPlayerBucket = bucket; Plan = plan; }
        /// <summary>Exact original MONO executable table index, retaining the same nonstereo feature selector as its paired source.</summary>
        public int MonoProgramIndex { get; }
        /// <summary>Exact original MONO native parameter table index.</summary>
        public int MonoParameterIndex { get; }
        /// <summary>Exact collapsed original MONO tier bucket.</summary>
        public int MonoPlayerBucket { get; }
        /// <summary>Independently qualified canonical native layouts for both original selectors.</summary>
        public Original2021StaticFirstEyePlan Plan { get; }
    }

    /// <summary>One original native group, with shared and variant layouts kept distinct.</summary>
    public sealed class Original2021SourceBuffer
    {
        internal Original2021SourceBuffer(string name, int register, int variantBytes, int commonBytes,
            IReadOnlyList<Original2021SourceField> fields)
        { BindingName = name; Register = register; VariantByteSize = variantBytes; CommonByteSize = commonBytes; Fields = fields; }
        /// <summary>Unchanged source group name.</summary>
        public string BindingName { get; }
        /// <summary>Unchanged cb register.</summary>
        public int Register { get; }
        /// <summary>Whole original variant extent in bytes.</summary>
        public int VariantByteSize { get; }
        /// <summary>Whole original shared descriptor extent in bytes, or zero when no shared descriptor exists.</summary>
        public int CommonByteSize { get; }
        /// <summary>Every declared shared, variant and structured field, including unread members.</summary>
        public IReadOnlyList<Original2021SourceField> Fields { get; }
    }

    /// <summary>An unchanged typed source field; structure elements retain their original relative offsets and stride.</summary>
    public sealed class Original2021SourceField
    {
        internal Original2021SourceField(string name, bool common, int type, int rows, int columns, int array, int offset,
            string structure = null, int structureOffset = 0, int structureElements = 0, int structureStride = 0)
        { BindingName = name; Common = common; UnityNumericType = type; Rows = rows; Columns = columns; ArrayElements = array;
            ByteOffset = offset; StructureName = structure; StructureByteOffset = structureOffset;
            StructureElements = structureElements; StructureStrideBytes = structureStride; }
        /// <summary>Original field name; it does not qualify a runtime provider.</summary>
        public string BindingName { get; }
        /// <summary>True for the retained common descriptor; false for variant metadata.</summary>
        public bool Common { get; }
        /// <summary>Exact serialized numeric representation: 0 Float32 or 1 Int32. No conversion is permitted.</summary>
        public int UnityNumericType { get; }
        /// <summary>Original matrix rows, or one for a vector/scalar.</summary>
        public int Rows { get; }
        /// <summary>Original vector columns.</summary>
        public int Columns { get; }
        /// <summary>Original field array count, with zero denoting a non-array field.</summary>
        public int ArrayElements { get; }
        /// <summary>Original byte offset within the group or structure element.</summary>
        public int ByteOffset { get; }
        /// <summary>Original enclosing structure name, or null for a direct group field.</summary>
        public string StructureName { get; }
        /// <summary>Original enclosing structure offset within the group, in bytes.</summary>
        public int StructureByteOffset { get; }
        /// <summary>Original structure element count, or zero for a direct group field.</summary>
        public int StructureElements { get; }
        /// <summary>Original structure element stride in bytes, or zero for a direct group field.</summary>
        public int StructureStrideBytes { get; }
    }
}
