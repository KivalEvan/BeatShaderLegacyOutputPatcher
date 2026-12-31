using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace ShaderConversion.Core
{
    /// <summary>Metadata-proved resources and semantic edits for a compiled SM4 program. No shader names select behavior.</summary>
    public sealed class ProgramRetargetingPlan
    {
        /// <summary>Creates an immutable plan. Collections are copied. A stage is vertex (1), pixel (0), or geometry (2).</summary>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye = false, bool stereoInstancing = true)
            : this(stage, buffers, textures, samplers, eyeLocations, stereoBuffer, stereoRows, forwardEye, stereoInstancing, null) { }

        /// <summary>Creates a plan with an optional scalar tail expansion. Collections are copied; the immutable mapping is retained.</summary>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye, bool stereoInstancing,
            PerEyeScalarTailMapping perEyeScalarTail)
            : this(stage, buffers, textures, samplers, eyeLocations, stereoBuffer, stereoRows, forwardEye, stereoInstancing, perEyeScalarTail,
                new SignedScalarInputRange[0]) { }

        /// <summary>Creates a plan with explicit signed Int32 draw-input preconditions, separate from readable buffer masks.</summary>
        /// <remarks>The caller must prove the original metadata type and require the exact original value to lie in each inclusive range before drawing.
        /// Conversion does not test, clamp, replace, or supply runtime values. Only direct, unmodified scalar loop-bound reads use these assumptions.
        /// Each assumption must participate in a successful bounded read proof. Collections are copied; descriptors are immutable.</remarks>
        /// <exception cref="ArgumentNullException">A required collection is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The stage is outside 0..2.</exception>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye, bool stereoInstancing,
            PerEyeScalarTailMapping perEyeScalarTail, IEnumerable<SignedScalarInputRange> signedScalarInputRanges)
            : this(stage, buffers, textures, samplers, eyeLocations, stereoBuffer, stereoRows, forwardEye, stereoInstancing,
                perEyeScalarTail, signedScalarInputRanges, null) { }

        /// <summary>Creates a plan with an optional exact original object-instancing contract. Collections are copied.</summary>
        /// <remarks>The instancing descriptor supplies conditional draw requirements, not a range assertion for arbitrary bytecode.
        /// Core must prove the original signature, base addition, element stride, sole instance use, index lifetime and every array read.
        /// Native source draws, buffer contents and paired-eye dispatch remain unfulfilled caller obligations.</remarks>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye, bool stereoInstancing,
            PerEyeScalarTailMapping perEyeScalarTail, IEnumerable<SignedScalarInputRange> signedScalarInputRanges,
            OriginalObjectInstancingPlan objectInstancing)
            : this(stage, buffers, textures, samplers, eyeLocations, stereoBuffer, stereoRows, forwardEye, stereoInstancing,
                perEyeScalarTail, signedScalarInputRanges, objectInstancing, null) { }

        /// <summary>Creates a plan with an optional exact original instance-stage contract, independent of the existing ShadowCaster descriptor.</summary>
        /// <remarks>Collections are copied. Core proves this stage only; every allowed original cross-stage link must also pass offline validation.</remarks>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye, bool stereoInstancing,
            PerEyeScalarTailMapping perEyeScalarTail, IEnumerable<SignedScalarInputRange> signedScalarInputRanges,
            OriginalObjectInstancingPlan objectInstancing, OriginalInstanceStagePlan instanceStage)
            : this(stage, buffers, textures, samplers, eyeLocations, stereoBuffer, stereoRows, forwardEye, stereoInstancing,
                perEyeScalarTail, signedScalarInputRanges, objectInstancing, instanceStage, null) { }

        /// <summary>Creates a plan with an independent exact original procedural-particle structured-SRV contract.</summary>
        /// <remarks>Collections are copied. The descriptor is conditional source evidence, not native SRV, base-buffer or paired-draw delivery.</remarks>
        public ProgramRetargetingPlan(int stage, IEnumerable<ConstantBufferSlot> buffers, IEnumerable<TextureSlot> textures,
            IEnumerable<int> samplers, IEnumerable<BufferScalarLocation> eyeLocations, int? stereoBuffer,
            IEnumerable<StereoRowMapping> stereoRows, bool forwardEye, bool stereoInstancing,
            PerEyeScalarTailMapping perEyeScalarTail, IEnumerable<SignedScalarInputRange> signedScalarInputRanges,
            OriginalObjectInstancingPlan objectInstancing, OriginalInstanceStagePlan instanceStage,
            OriginalProceduralParticleInstancingPlan proceduralParticle)
        {
            if (stage < 0 || stage > 2) throw new ArgumentOutOfRangeException(nameof(stage));
            Stage = stage;
            Buffers = Array.AsReadOnly((buffers ?? throw new ArgumentNullException(nameof(buffers))).ToArray());
            Textures = Array.AsReadOnly((textures ?? throw new ArgumentNullException(nameof(textures))).ToArray());
            Samplers = Array.AsReadOnly((samplers ?? throw new ArgumentNullException(nameof(samplers))).ToArray());
            EyeLocations = Array.AsReadOnly((eyeLocations ?? throw new ArgumentNullException(nameof(eyeLocations))).ToArray());
            StereoRows = Array.AsReadOnly((stereoRows ?? throw new ArgumentNullException(nameof(stereoRows))).ToArray());
            StereoBuffer = stereoBuffer;
            ForwardEye = forwardEye;
            StereoInstancing = stereoInstancing;
            PerEyeScalarTail = perEyeScalarTail;
            SignedScalarInputRanges = Array.AsReadOnly((signedScalarInputRanges ?? throw new ArgumentNullException(nameof(signedScalarInputRanges))).ToArray());
            ObjectInstancing = objectInstancing;
            InstanceStage = instanceStage;
            ProceduralParticle = proceduralParticle;
        }
        /// <summary>DXBC stage identifier: 0 pixel, 1 vertex, 2 geometry.</summary>
        public int Stage { get; }
        /// <summary>Original constant-buffer slots and metadata sizes, in float4 rows.</summary>
        public IReadOnlyList<ConstantBufferSlot> Buffers { get; }
        /// <summary>Original texture slots, resource dimensions, and optional stereo-array conversion.</summary>
        public IReadOnlyList<TextureSlot> Textures { get; }
        /// <summary>Declared sampler slots proved by material/inline sampler metadata.</summary>
        public IReadOnlyList<int> Samplers { get; }
        /// <summary>Locations of integer eye-index fields; every read must use the declared component.</summary>
        public IReadOnlyList<BufferScalarLocation> EyeLocations { get; }
        /// <summary>Original UnityStereoGlobals slot, or null when absent.</summary>
        public int? StereoBuffer { get; }
        /// <summary>Allowed original stereo row banks and their exact bounded destination mapping, including an explicitly qualified private stereo alias.</summary>
        public IReadOnlyList<StereoRowMapping> StereoRows { get; }
        /// <summary>Whether this stage must forward an eye to the next stage even if it performs no eye reads.</summary>
        public bool ForwardEye { get; }
        /// <summary>True for an SPI stage; false validates and preserves an original MONO stage while the adapter retargets its ABI bindings.</summary>
        public bool StereoInstancing { get; }
        /// <summary>Optional vertex-stage scalar tail expansion, independent of UnityStereoGlobals. Null preserves the original buffer.</summary>
        public PerEyeScalarTailMapping PerEyeScalarTail { get; }
        /// <summary>Unfulfilled inclusive signed Int32 input preconditions for exact original buffer locations. Empty for older constructors.</summary>
        public IReadOnlyList<SignedScalarInputRange> SignedScalarInputRanges { get; }
        /// <summary>Optional original nonprocedural instance/base/interleaved-array contract. Null retains the closed original-input guards.</summary>
        public OriginalObjectInstancingPlan ObjectInstancing { get; }
        /// <summary>Optional original UInt32 carrier and fixed-array contract. Null preserves all older constructors and guards.</summary>
        public OriginalInstanceStagePlan InstanceStage { get; }
        /// <summary>Optional exact original particle index/structured-SRV contract. Null preserves every older resource and instance guard.</summary>
        public OriginalProceduralParticleInstancingPlan ProceduralParticle { get; }
    }

    /// <summary>An inclusive signed Int32 precondition on one original constant-buffer component, valid for the entire draw.</summary>
    /// <remarks>Rows contain sixteen bytes; components contain four original integer bits-as-stored bytes. No float conversion is permitted.
    /// The caller proves a non-array Int32 metadata field and enforces the range without changing its value. Negative and zero bounds keep their original loop behavior.</remarks>
    public sealed class SignedScalarInputRange
    {
        /// <summary>Creates an immutable exact-location range. Register is 0..14, row 0..4095, component 0..3; minimum must not exceed maximum.</summary>
        /// <exception cref="ArgumentOutOfRangeException">A location is outside D3D11 limits or the range is inverted.</exception>
        public SignedScalarInputRange(int register, int row, int component, int minimum, int maximum)
        {
            if (register < 0 || register >= 15 || row < 0 || row >= 4096 || component < 0 || component > 3 || minimum > maximum)
                throw new ArgumentOutOfRangeException();
            Register = register; Row = row; Component = component; Minimum = minimum; Maximum = maximum;
        }
        /// <summary>Original constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Original sixteen-byte row index.</summary>
        public int Row { get; }
        /// <summary>Original four-byte component index.</summary>
        public int Component { get; }
        /// <summary>Inclusive signed Int32 lower bound on the unchanged original value.</summary>
        public int Minimum { get; }
        /// <summary>Inclusive signed Int32 upper bound on the unchanged original value.</summary>
        public int Maximum { get; }
        internal ulong LocationKey => ((ulong)Register * 4096 + (uint)Row) * 4 + (uint)Component;
    }

    /// <summary>Expands a defined scalar in a buffer's final row into two eye-indexed rows at the same binding.</summary>
    public sealed class PerEyeScalarTailMapping
    {
        /// <summary>All offsets use float4 rows/components. The source buffer must end at sourceRow + 1 and expose only the stated tail component.</summary>
        /// <remarks>The output adds one row. Eye 0 reads sourceRow and eye 1 reads sourceRow + 1. The caller must provide each eye's exact source-equivalent scalar bits. Other tail components remain undefined and unread. Only SPI vertex stages and direct original reads are supported. The mapping cannot share an eye-index or UnityStereoGlobals buffer.</remarks>
        public PerEyeScalarTailMapping(int register, int sourceRow, int component)
        {
            if (register < 0 || register >= 15 || sourceRow < 0 || sourceRow >= 4095 || component < 0 || component > 3)
                throw new ArgumentOutOfRangeException();
            Register = register; SourceRow = sourceRow; Component = component;
        }
        /// <summary>Original and output constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Final original row and first output eye row.</summary>
        public int SourceRow { get; }
        /// <summary>The only defined and readable tail component, 0 through 3.</summary>
        public int Component { get; }
    }

    /// <summary>A declared original constant-buffer slot.</summary>
    public sealed class ConstantBufferSlot
    {
        /// <summary>Metadata size includes unused padding; actual declarations may use a shorter prefix.</summary>
        public ConstantBufferSlot(int register, int rows, IEnumerable<int> readableMasks = null)
        {
            if (register < 0 || register >= 15 || rows < 1 || rows > 4096) throw new ArgumentOutOfRangeException();
            Register = register; Rows = rows;
            if (readableMasks == null) return;
            var masks = readableMasks.ToArray();
            if (masks.Length != rows || masks.Any(mask => mask < 0 || mask > 15)) throw new ArgumentException("A buffer mask is required for every row, using only four component bits.", nameof(readableMasks));
            ReadableMasks = Array.AsReadOnly(masks);
        }
        /// <summary>D3D11 constant-buffer register.</summary>
        public int Register { get; }
        /// <summary>Original metadata size in float4 rows.</summary>
        public int Rows { get; }
        /// <summary>Optional metadata-proved readable component mask for every row. Zero means an unlisted gap. Relative reads require a bounded proof covering every reachable row and component.</summary>
        public IReadOnlyList<int> ReadableMasks { get; }
    }

    /// <summary>A material or explicitly supported engine texture binding.</summary>
    public sealed class TextureSlot
    {
        /// <summary>Dimensions use the D3D token enum (3 Texture2D, 5 Texture3D, 6 TextureCube). Stereo arrays are only supported for Texture2D.</summary>
        public TextureSlot(int register, int dimension, bool stereoArray = false)
        { if (register < 0 || register >= 128 || (dimension != 3 && dimension != 5 && dimension != 6) || (stereoArray && dimension != 3)) throw new ArgumentOutOfRangeException(); Register = register; Dimension = dimension; StereoArray = stereoArray; }
        private TextureSlot(int register)
        {
            if (register < 0 || register >= 128) throw new ArgumentOutOfRangeException(nameof(register));
            Register = register; Dimension = 8; StereoArray = false;
        }
        /// <summary>Describes an existing non-multisampled Texture2DArray declaration without requesting a texture or coordinate conversion.</summary>
        /// <param name="register">Original D3D11 texture register, from zero through 127.</param>
        /// <returns>An immutable original resource descriptor with DXBC token dimension eight and no retargeting flag.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The register is outside its range.</exception>
        /// <remarks>The caller must prove the original metadata, declaration and sample coordinates. This descriptor supplies no native texture, eye mapping or runtime admission.</remarks>
        public static TextureSlot ForOriginalTexture2DArray(int register) => new TextureSlot(register);
        /// <summary>D3D11 texture register.</summary>
        public int Register { get; }
        /// <summary>Original token dimension.</summary>
        public int Dimension { get; }
        /// <summary>Retarget this Texture2D and its sampling coordinates to Texture2DArray using the rasterizer eye.</summary>
        public bool StereoArray { get; }
    }

    /// <summary>An integer scalar eye index in a legacy constant buffer.</summary>
    public sealed class BufferScalarLocation
    {
        /// <summary>All units are float4 rows/components, not bytes.</summary>
        public BufferScalarLocation(int register, int row, int component)
        { if (register < 0 || register >= 15 || row < 0 || row >= 4096 || component < 0 || component > 3) throw new ArgumentOutOfRangeException(); Register = register; Row = row; Component = component; }
        /// <summary>Buffer register.</summary>
        public int Register { get; }
        /// <summary>Row in the original buffer.</summary>
        public int Row { get; }
        /// <summary>Integer component, 0 through 3.</summary>
        public int Component { get; }
    }

    /// <summary>A semantic stereo bank relocation, or the SPI identity scale/offset bank.</summary>
    public sealed class StereoRowMapping
    {
        /// <summary>Identity mappings replace SPS packed-screen scale/offset reads with (1,1,0,0); other mappings preserve operand indexing and arithmetic.</summary>
        public StereoRowMapping(int sourceRow, int rowCount, int targetRow, bool identityScaleOffset = false)
        { if (sourceRow < 0 || rowCount < 1 || sourceRow + rowCount > 4096 || targetRow < 0 || (!identityScaleOffset && targetRow + rowCount > 66)) throw new ArgumentOutOfRangeException(); SourceRow = sourceRow; RowCount = rowCount; TargetRow = targetRow; IdentityScaleOffset = identityScaleOffset; }
        /// <summary>First original row.</summary>
        public int SourceRow { get; }
        /// <summary>Number of rows in both eyes' bank.</summary>
        public int RowCount { get; }
        /// <summary>First target row in the 66-row destination: UnityStereoViewBuffer or an explicitly qualified private stereo alias.</summary>
        public int TargetRow { get; }
        /// <summary>True only when the qualified input coordinate domain permits identity scale/offset. False preserves original packed-input values through the mapped destination, even with SPI output.</summary>
        public bool IdentityScaleOffset { get; }
    }

    /// <summary>Outcome of a metadata-driven stage rewrite. No partial program is returned on rejection.</summary>
    public sealed class StageConversionResult
    {
        internal StageConversionResult(byte[] program, StageConversionReport report, string[] diagnostics,
            ProgramRejectionKind rejectionKind = ProgramRejectionKind.Unsupported)
        { Program = program; Report = report; Diagnostics = diagnostics; RejectionKind = program != null ? ProgramRejectionKind.None : rejectionKind; }
        /// <summary>True after all structural checks and checksum serialization completed.</summary>
        public bool Success => Program != null;
        /// <summary>Caller-owned converted DXBC, or null on rejection.</summary>
        public byte[] Program { get; }
        /// <summary>Structural evidence, or null on rejection.</summary>
        public StageConversionReport Report { get; }
        /// <summary>First unsupported or malformed structure; empty on success.</summary>
        public string[] Diagnostics { get; }
        /// <summary>Typed rejection category, or None on success. Diagnostic text is not a machine-readable category.</summary>
        public ProgramRejectionKind RejectionKind { get; }
    }

    /// <summary>One original DXBC input signature element and its validated declaration and executable reads.</summary>
    public sealed class StageInput
    {
        internal StageInput(string semantic, uint semanticIndex, uint systemValue, uint componentType, uint register,
            int signatureMask, int usedMask, int declaredMask, int consumedMask)
        {
            Semantic = semantic; SemanticIndex = semanticIndex; SystemValue = systemValue; ComponentType = componentType; Register = register;
            SignatureMask = signatureMask; UsedMask = usedMask; DeclaredMask = declaredMask; ConsumedMask = consumedMask;
        }
        /// <summary>Original signature semantic name, not a shader or asset name.</summary>
        public string Semantic { get; }
        /// <summary>Original semantic index.</summary>
        public uint SemanticIndex { get; }
        /// <summary>Original DXBC system-value code; zero denotes a user semantic.</summary>
        public uint SystemValue { get; }
        /// <summary>Original DXBC component-type code (3 denotes Float32).</summary>
        public uint ComponentType { get; }
        /// <summary>Original register-slot index, not a byte offset; uint.MaxValue denotes no register.</summary>
        public uint Register { get; }
        /// <summary>Original signature component mask; bits 0 through 3 denote x through w.</summary>
        public int SignatureMask { get; }
        /// <summary>Original ISGN UsedMask, not inferred executable consumption.</summary>
        public int UsedMask { get; }
        /// <summary>Validated declaration mask intersected with this signature element's mask; zero for no declaration.</summary>
        public int DeclaredMask { get; }
        /// <summary>Union of validated executable reads intersected with this signature element's mask; zero for no reads. Not a liveness analysis.</summary>
        public int ConsumedMask { get; }
    }

    /// <summary>Evidence for a compiled stage transformation; it is not a rendering or device validation claim.</summary>
    public sealed class StageConversionReport
    {
        internal StageConversionReport() { }
        // The two stage converters expose read-only collections of immutable values.
        // Each occurrence must still own its later program association and hashes.
        internal StageConversionReport CopyForOccurrence() => (StageConversionReport)MemberwiseClone();
        /// <summary>Actually used unchanged native-view reads, or null when no such preservation contract was used.</summary>
        /// <remarks>Each occurrence requires the exact original view, all accessible bits and producer/draw lifetime.
        /// This does not authorize native execution or establish an in-bounds field read.</remarks>
        public IReadOnlyList<OriginalConstantBufferViewRead> OriginalBufferViewReads { get; internal set; }
        /// <summary>Omits unused view-preservation obligations from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOriginalBufferViewReads() => OriginalBufferViewReads != null && OriginalBufferViewReads.Count != 0;
        /// <summary>Logical retained D3D11 program-table source index, or null when this route did not record an exact append association.</summary>
        public int? OriginalProgramIndex { get; private set; }
        /// <summary>SHA256 of the complete original raw DXBC container, excluding its Unity envelope, or null without source association.</summary>
        public string OriginalProgramSha256 { get; private set; }
        /// <summary>SHA256 of the complete added raw DXBC container, excluding its Unity envelope, or null without source association.</summary>
        public string OutputProgramSha256 { get; private set; }
        /// <summary>Omits unavailable source association from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOriginalProgramIndex() => OriginalProgramIndex.HasValue;
        /// <summary>Omits unavailable source DXBC evidence from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOriginalProgramSha256() => OriginalProgramSha256 != null;
        /// <summary>Omits unavailable output DXBC evidence from legacy Json.NET reports.</summary>
        public bool ShouldSerializeOutputProgramSha256() => OutputProgramSha256 != null;
        internal void AssociatePrograms(int sourceIndex, byte[] original, byte[] output)
        {
            OriginalProgramIndex = sourceIndex;
            using (var sha = SHA256.Create())
            {
                OriginalProgramSha256 = BitConverter.ToString(sha.ComputeHash(original)).Replace("-", "").ToLowerInvariant();
                OutputProgramSha256 = BitConverter.ToString(sha.ComputeHash(output)).Replace("-", "").ToLowerInvariant();
            }
        }
        /// <summary>Original and retained DXBC version token.</summary>
        public uint VersionToken { get; internal set; }
        /// <summary>Stage: Vertex, Fragment, Geometry, Hull, or Domain.</summary>
        public string Stage { get; internal set; }
        /// <summary>True for an added SPI stage, false for an added compatibility MONO stage.</summary>
        public bool StereoInstancing { get; internal set; }
        /// <summary>Original program instruction count including declarations.</summary>
        public int OriginalInstructionCount { get; internal set; }
        /// <summary>Number of original instructions retained word-for-word.</summary>
        public int UnchangedOriginalInstructionCount { get; internal set; }
        /// <summary>Original DWORD offsets of edited instructions, in original order.</summary>
        public IReadOnlyList<int> ChangedOriginalInstructionOffsets { get; internal set; }
        /// <summary>Number of added instructions.</summary>
        public int InsertedInstructionCount { get; internal set; }
        /// <summary>Eye input register, or -1 if none is needed. A qualified object-instance contract reuses its genuine input instead of appending a conflicting one.</summary>
        public int EyeInputRegister { get; internal set; }
        /// <summary>Appended eye/layer output register, or -1 for fragment or a stage without eye forwarding.</summary>
        public int EyeOutputRegister { get; internal set; }
        /// <summary>Number of eye constant-buffer reads replaced with the instance/rasterizer eye.</summary>
        public int EyeReadCount { get; internal set; }
        /// <summary>Number of old packed-screen scale/offset reads replaced with identity values.</summary>
        public int IdentityScaleOffsetReadCount { get; internal set; }
        /// <summary>Number of Texture2D sampling instructions retargeted to an eye-indexed Texture2DArray.</summary>
        public int StereoTextureSampleCount { get; internal set; }
        /// <summary>True when the generated vertex or domain layer output requires the D3D11 OPTIONS3 capability.</summary>
        public bool RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer { get; internal set; }
        /// <summary>True if the validated original program contains a fragment discard instruction. This is not a pass-state or runtime claim.</summary>
        public bool UsesFragmentDiscard { get; internal set; }
        /// <summary>True when the pixel program declares scalar SV_Depth and preserves its original scalar MOV/MOVC writes and control paths. Requires the original depth convention, depth/stencil target and comparison/write state; not runtime admission.</summary>
        public bool WritesFragmentDepth { get; internal set; }
        /// <summary>Immutable original input facts in signature order, before stereo insertion; null when unavailable in older reports.</summary>
        public IReadOnlyList<StageInput> OriginalInputs { get; internal set; }
        /// <summary>Always false: conversion performs no Unity or graphics-device checks.</summary>
        public bool RuntimeVerified => false;
    }
}
