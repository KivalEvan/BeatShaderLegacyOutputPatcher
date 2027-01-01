using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;

namespace ShaderConversion
{
    /// <summary>Configuration for the verified Unity 6000.3 / URP 17.3 D3D11 target.</summary>
    public sealed class BundleConversionOptions
    {
        /// <summary>Optional caller-owned cache for repeated HC9 program tables within a batch. Disabled by default.</summary>
        public ShaderProgramCompressionCache ProgramCompressionCache { get; set; }

        /// <summary>Whether to add UniversalPipeline and SRPDEFAULTUNLIT tags when neither tag already exists. Default: false.</summary>
        /// <remarks>Tags are optional routing metadata, not evidence that shader conversion succeeded. Existing tags are preserved when false.</remarks>
        public bool AddUrpTags { get; set; }

        /// <summary>Whether to emit supported shaders while preserving unsupported Shader objects byte-for-byte. Default: false.</summary>
        /// <remarks>At least one shader must convert. Bundle-wide failures still reject the output. Partial output has HasOutput and IsPartial true, but Success false.</remarks>
        public bool AllowPartialConversion { get; set; }

        /// <summary>Maximum input size in bytes. Default: 256 MiB. Must be positive.</summary>
        public int MaximumInputBytes { get; set; } = 256 * 1024 * 1024;

        /// <summary>Maximum sum of decompressed bundle block sizes in bytes. Default: 512 MiB. Must be positive.</summary>
        public long MaximumDecompressedBundleBytes { get; set; } = 512L * 1024 * 1024;

        /// <summary>Use verified native URP camera bindings for eligible standalone color shaders.
        /// A qualified ForwardBase pass is routed through UniversalForwardOnly. The source subshader
        /// and its compiled programs remain available after the native subshader.</summary>
        public bool PreferNativeUrp { get; set; } = true;

        /// <summary>Allows the native URP color route to retain an explicit pre-transparent camera depth requirement.</summary>
        /// <remarks>Also requires PreferNativeUrp. The caller must register the reported camera input before drawing.
        /// Disabled by default and unavailable through ConvertForDirectLoad.</remarks>
        public bool AllowNativeUrpCameraDepth { get; set; }

        internal bool PreferOriginalPlayerCamera { get; set; }
    }

    /// <summary>A complete conversion, an explicitly requested partial conversion, or a rejection without output.</summary>
    /// <remarks>Success establishes structural conversion and preservation, not rendering or headset correctness. Returned bytes belong to the caller.</remarks>
    public sealed class BundleConversionResult
    {
        // The combined preparation owns the verified receipt until it publishes the final bundle.
        private bool awaitingPublication;
        internal void MarkVerifiedForPublication() => awaitingPublication = true;

        internal void Publish(byte[] bundle, string outputHash, int replacedNonShaderObjects)
        {
            if (!awaitingPublication || bundle == null || outputHash == null
                || replacedNonShaderObjects < 0 || replacedNonShaderObjects > PreservedNonShaderObjects)
                throw new System.InvalidOperationException("Invalid final conversion publication.");
            BundleBytes = bundle;
            OutputSha256 = outputHash;
            PreservedNonShaderObjects -= replacedNonShaderObjects;
            awaitingPublication = false;
        }
        internal BundleConversionResult(byte[] bundle, string sourceHash, string outputHash,
            IReadOnlyList<ShaderConversionReport> shaders, IReadOnlyList<BundleDiagnostic> diagnostics, int preservedObjects,
            int preservedUnconvertedShaders = 0, AnimatorTransformProof animatorTransformProof = null)
        {
            BundleBytes = bundle;
            SourceSha256 = sourceHash;
            OutputSha256 = outputHash;
            Shaders = shaders;
            Diagnostics = diagnostics;
            PreservedNonShaderObjects = preservedObjects;
            PreservedUnconvertedShaders = preservedUnconvertedShaders;
            AnimatorTransformProof = animatorTransformProof;
        }

        internal int RemappedSerializedFields { get; set; }

        /// <summary>True when every shader converted and preservation checks passed.</summary>
        public bool Success => HasOutput && !IsPartial;
        /// <summary>True when verified output exists, including an explicitly requested partial conversion.</summary>
        public bool HasOutput => BundleBytes != null || awaitingPublication;
        /// <summary>True when output contains converted Shaders and byte-identical unsupported or consumer-held Shaders.</summary>
        public bool IsPartial => HasOutput && PreservedUnconvertedShaders > 0;
        /// <summary>Caller-owned complete or explicitly requested partial output bytes, or null on rejection.</summary>
        public byte[] BundleBytes { get; private set; }
        /// <summary>Returns a new result whose caller-owned output bytes do not alias this result.</summary>
        /// <remarks>The immutable report and diagnostic graph is shared. Use this before passing a cached result
        /// to an external consumer that receives the mutable output array.</remarks>
        public BundleConversionResult CopyWithOwnedBundleBytes()
            => new BundleConversionResult(BundleBytes == null ? null : (byte[])BundleBytes.Clone(), SourceSha256,
                OutputSha256, Shaders, Diagnostics, PreservedNonShaderObjects, PreservedUnconvertedShaders, AnimatorTransformProof);
        /// <summary>SHA-256 of the supplied input.</summary>
        public string SourceSha256 { get; }
        /// <summary>SHA-256 of the output, or null on rejection.</summary>
        public string OutputSha256 { get; private set; }
        /// <summary>Supported shader reports in serialized-file and object order. Reports in a rejected bundle do not constitute partial output.</summary>
        public IReadOnlyList<ShaderConversionReport> Shaders { get; }
        /// <summary>Unsupported and consumer-held Shader diagnostics in serialized order. Bundle-wide failures stop inspection. Empty on success.</summary>
        public IReadOnlyList<BundleDiagnostic> Diagnostics { get; }
        /// <summary>Number of verified byte-identical non-shader objects. Zero on rejection.</summary>
        public int PreservedNonShaderObjects { get; private set; }
        /// <summary>Number of unsupported or consumer-held Shader objects verified byte-identical in the output. Zero on rejection.</summary>
        public int PreservedUnconvertedShaders { get; }
        /// <summary>Original-address Animator transform-only evidence from the same input parse, or null when unavailable.</summary>
        /// <remarks>Each record is bound to SourceSha256 and exact serialized member/path IDs. It does not grant runtime admission.</remarks>
        public AnimatorTransformProof AnimatorTransformProof { get; }
        /// <summary>The pinned target, independent of the host's installed Unity version.</summary>
        public string Target => "Unity 6000.3 / URP 17.3 / Direct3D11 / Single Pass Instanced";
        /// <summary>Legacy first-plan-per-binding summary, in report order. Structural success does not fulfill these requirements.</summary>
        /// <remarks>This compatibility summary can omit differing same-name schemas. Use RuntimeBufferPlanOccurrences,
        /// RuntimeBufferPlanGroups and RuntimeBufferPlanConflicts for complete requirements and provenance.</remarks>
        public IReadOnlyList<RuntimeBufferPlan> RuntimeBufferPlans => Shaders.SelectMany(s => s.RuntimeBufferPlans)
            .GroupBy(p => p.BindingName).Select(g => g.First()).ToList().AsReadOnly();
        /// <summary>Every complete buffer requirement with its containing report/member/Shader provenance, preserving repeats.</summary>
        public IReadOnlyList<RuntimeBufferPlanOccurrence> RuntimeBufferPlanOccurrences => Shaders.SelectMany((s, report) =>
            s.RuntimeBufferPlans.Select((p, plan) => new RuntimeBufferPlanOccurrence(p, s, report, plan, SourceSha256))).ToList().AsReadOnly();
        /// <summary>Equal complete ABI schemas with every contributing occurrence retained; no allocation or ownership is inferred.</summary>
        public IReadOnlyList<RuntimeBufferPlanGroup> RuntimeBufferPlanGroups => RuntimeBufferPlanReporting.Groups(RuntimeBufferPlanOccurrences);
        /// <summary>Distinct schemas at the same binding name. Existing runtime conflict checks remain mandatory.</summary>
        public IReadOnlyList<RuntimeBufferPlanConflict> RuntimeBufferPlanConflicts => RuntimeBufferPlanReporting.Conflicts(RuntimeBufferPlanGroups);
        /// <summary>Additional rendering or resource actions required before loading and drawing the converted shaders.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> RuntimeRequirements => Shaders.SelectMany(s => s.RuntimeRequirements).ToList().AsReadOnly();
    }

    /// <summary>An actionable, asset-independent conversion diagnostic.</summary>
    public sealed class BundleDiagnostic
    {
        internal BundleDiagnostic(string code, string message, string file = null, long? pathId = null,
            IReadOnlyList<ShaderRuleAttempt> ruleAttempts = null)
        {
            Code = code; Message = message; SerializedFile = file; ShaderPathId = pathId;
            RuleAttempts = ruleAttempts ?? System.Array.Empty<ShaderRuleAttempt>();
        }
        internal bool RequiresGrabPassIsolation { get; set; }
        /// <summary>Machine-readable category, such as UnsupportedShader, ConsumerShaderHeld, UnsupportedBundle, InvalidBundle, or PreservationFailure.</summary>
        public string Code { get; }
        /// <summary>The rejected structure or failed check.</summary>
        public string Message { get; }
        /// <summary>Serialized bundle member, or null for a bundle-wide diagnostic.</summary>
        public string SerializedFile { get; }
        /// <summary>Shader object identity, or null for a bundle-wide diagnostic.</summary>
        public long? ShaderPathId { get; }
        /// <summary>Available rejected conversion routes, in selection order. Empty for bundle-wide or unattempted routes.</summary>
        public IReadOnlyList<ShaderRuleAttempt> RuleAttempts { get; }
    }

    /// <summary>Evidence for one shader's added SPI programs. Shader names are diagnostic only.</summary>
    public sealed class ShaderConversionReport
    {
        internal string NormalizedDirectionProperty { get; set; }
        internal ShaderConversionReport(string name, int before, int after, IReadOnlyList<ConversionReport> vertexConversions,
            IReadOnlyList<StageConversionReport> stageConversions = null, IReadOnlyList<RuntimeBufferPlan> runtimeBufferPlans = null,
            IReadOnlyList<ShaderRuntimeRequirement> runtimeRequirements = null, MonoToSpiDescriptor monoToSpi = null,
            StructuralShaderStageOccurrences structuralStageOccurrences = null)
        {
            ShaderName = name; OriginalProgramCount = before; OutputProgramCount = after; VertexConversions = vertexConversions;
            StageConversions = stageConversions ?? new List<StageConversionReport>().AsReadOnly();
            RuntimeBufferPlans = runtimeBufferPlans ?? new List<RuntimeBufferPlan>().AsReadOnly();
            RuntimeRequirements = runtimeRequirements ?? new List<ShaderRuntimeRequirement>().AsReadOnly();
            MonoToSpi = monoToSpi; StructuralStageOccurrences = structuralStageOccurrences;
        }
        /// <summary>Serialized shader name. It never selects conversion behavior.</summary>
        public string ShaderName { get; }
        /// <summary>Serialized bundle member containing the shader.</summary>
        public string SerializedFile { get; internal set; }
        /// <summary>Unchanged shader object identity.</summary>
        public long ShaderPathId { get; internal set; }
        /// <summary>Number of original, preserved programs in the D3D11 target table.</summary>
        /// <remarks>Includes retained original unmarked stereo modes. Other backend tables are retained but excluded. Standalone Unity 2021 parameter-table entries are not shader programs and are excluded.</remarks>
        public int OriginalProgramCount { get; }
        /// <summary>D3D11 target-table output count, including added compatibility MONO/SPI stage families, or only added SPI families for the original narrow rule.</summary>
        /// <remarks>Retained other backend programs and standalone Unity 2021 parameter-table entries are excluded from this count.</remarks>
        public int OutputProgramCount { get; }
        /// <summary>Verified DXBC transformations in the original stage's serialized SPS vertex order, one report per added SPI vertex.</summary>
        /// <remarks>Vertex and fragment family counts may differ. Each report retains the runtime device requirements. Empty for the metadata-driven path; use StageConversions there.</remarks>
        public IReadOnlyList<ConversionReport> VertexConversions { get; }
        /// <summary>Metadata-driven transformations for vertex, fragment, and geometry programs. Empty for the original narrow rule.</summary>
        public IReadOnlyList<StageConversionReport> StageConversions { get; }
        /// <summary>Legacy constant-buffer layouts which the consumer must supply on every relevant camera frame.</summary>
        public IReadOnlyList<RuntimeBufferPlan> RuntimeBufferPlans { get; }
        /// <summary>Required consumer actions. These are not optional optimizations or completed runtime checks.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> RuntimeRequirements { get; }
        /// <summary>Immutable source-derived MONO-to-SPI facts, or null for another rule or an older report. Does not fulfill native binding requirements.</summary>
        public MonoToSpiDescriptor MonoToSpi { get; }
        /// <summary>Complete structural-rule source/added metadata occurrences, or null for another route or an older report.</summary>
        /// <remarks>Matches each StageConversions entry to its authored pass and full encoded records. This is provenance only; no input, selector, renderer or runtime admission is supplied.</remarks>
        public StructuralShaderStageOccurrences StructuralStageOccurrences { get; }
        /// <summary>Omits unavailable structural provenance from legacy Json.NET reports.</summary>
        public bool ShouldSerializeStructuralStageOccurrences() => StructuralStageOccurrences != null;
        /// <summary>Verified URP camera globals and selector routing for this standalone shader, or null on any other route.</summary>
        public NativeUrpCameraReport NativeUrpCamera { get; internal set; }
        /// <summary>Omit the native camera record for other conversion routes.</summary>
        public bool ShouldSerializeNativeUrpCamera() => NativeUrpCamera != null;
        /// <summary>Stock URP camera-pass stereo repair evidence, or null for other routes.</summary>
        public NativeStockStereoRepairReport NativeStockStereoRepair { get; internal set; }
        /// <summary>Omits this evidence when the stock stereo repair was not used.</summary>
        public bool ShouldSerializeNativeStockStereoRepair() => NativeStockStereoRepair != null;
        /// <summary>First narrow-rule vertex conversion, or null for the metadata-driven path. Use VertexConversions or StageConversions for all families.</summary>
        public ConversionReport Bytecode => VertexConversions.Count == 0 ? null : VertexConversions[0];
    }

    /// <summary>Standalone native color conversion with original subshader and original programs preserved.</summary>
    public sealed class NativeUrpCameraReport
    {
        internal NativeUrpCameraReport(bool forward, int banks, HashSet<string> buffers, HashSet<string> globals,
            bool requiresPreTransparentDepth = false)
        {
            RoutedForwardBase = forward;
            ConvertedBanks = banks;
            RequiresPreTransparentDepth = requiresPreTransparentDepth;
            BufferNames = buffers.OrderBy(name => name, System.StringComparer.Ordinal).ToArray();
            GlobalFields = globals.OrderBy(name => name, System.StringComparer.Ordinal).ToArray();
        }
        internal string[] BufferNames { get; }
        internal string[] GlobalFields { get; }
        /// <summary>Whether a single ForwardBase color pass was rerouted.</summary>
        public bool RoutedForwardBase { get; }
        /// <summary>Legacy bank occurrences combined with native globals across all target stages.</summary>
        public int ConvertedBanks { get; }
        /// <summary>Whether this color pass requires the current resolved URP depth before transparents.</summary>
        public bool RequiresPreTransparentDepth { get; }
        /// <summary>Omits the absent depth obligation from existing Json.NET reports.</summary>
        public bool ShouldSerializeRequiresPreTransparentDepth() => RequiresPreTransparentDepth;
        /// <summary>Identity of the complete converted Shader object after serialization.</summary>
        public string ShaderSha256 { get; internal set; }
    }

    /// <summary>Authored camera roles receiving native SPI variants without additional runtime services.</summary>
    /// <remarks>Describes subshader zero. An unchanged caster or diagnostic fallback does not gain any shadow, fallback-resolution, or visual qualification from this report.</remarks>
    public sealed class NativeStockStereoRepairReport
    {
        internal NativeStockStereoRepairReport(int colorPassIndex, int depthPassIndex, int shadowPassIndex, string fallbackName)
        {
            ColorPassIndex = colorPassIndex;
            DepthPassIndex = depthPassIndex;
            RetainedShadowPassIndex = shadowPassIndex >= 0 ? (int?)shadowPassIndex : null;
            RetainedFallbackName = fallbackName;
        }

        /// <summary>Authored color pass receiving added native stereo variants.</summary>
        public int ColorPassIndex { get; }
        /// <summary>Authored DepthOnly pass receiving added native stereo variants.</summary>
        public int DepthPassIndex { get; }
        /// <summary>Unchanged ShadowCaster pass, if present. Its runtime behavior is not requalified.</summary>
        public int? RetainedShadowPassIndex { get; }
        /// <summary>Exact unchanged diagnostic fallback label or empty when no fallback was declared.</summary>
        public string RetainedFallbackName { get; }
    }

    /// <summary>A custom constant buffer preserving a verified legacy ABI. No Unity object or graphics resource is created by conversion.</summary>
    public sealed class RuntimeBufferPlan
    {
        internal RuntimeBufferPlan(string source, string binding, int bytes, IReadOnlyList<RuntimeBufferParameter> parameters,
            RuntimeBufferLifetime lifetime = RuntimeBufferLifetime.Camera, int eyeStrideBytes = 0)
        { SourceBufferName = source; BindingName = binding; ByteSize = bytes; Parameters = parameters; Lifetime = lifetime; EyeStrideBytes = eyeStrideBytes; }
        /// <summary>Original engine semantic buffer name, not a shader name.</summary>
        public string SourceBufferName { get; }
        /// <summary>Custom name used by the added SPI programs. Bind exactly this name; do not overwrite URP's engine buffers.</summary>
        public string BindingName { get; }
        /// <summary>Required constant-buffer size in bytes, including unused padding.</summary>
        public int ByteSize { get; }
        /// <summary>When values must be refreshed and bound. Camera buffers must not leak another camera's frame data.</summary>
        public RuntimeBufferLifetime Lifetime { get; }
        /// <summary>Byte stride between separate per-eye ABI copies, or zero when fields are not duplicated by eye.</summary>
        public int EyeStrideBytes { get; }
        /// <summary>Declared fields to populate. Offsets and widths are in bytes and four-byte components respectively. Declared unread components are fields, not padding.</summary>
        /// <remarks>Associated runtime requirements govern unlisted bytes. Preserved original draw groups can require every source word, including padding; an absent field does not authorize zeroing it.</remarks>
        public IReadOnlyList<RuntimeBufferParameter> Parameters { get; }
    }

    /// <summary>A required runtime field at an exact legacy buffer offset.</summary>
    public sealed class RuntimeBufferParameter
    {
        internal RuntimeBufferParameter(string semantic, int offset, int components, int matrixRows = 0, int arrayCount = 0,
            UnityShaderNumericType numericType = UnityShaderNumericType.Float32)
        { Semantic = semantic; ByteOffset = offset; ComponentCount = components; MatrixRows = matrixRows; ArrayCount = arrayCount; NumericType = numericType; }
        /// <summary>Unity semantic whose current-camera/current-frame value must be copied without approximation.</summary>
        public string Semantic { get; }
        /// <summary>Byte offset in the containing custom buffer.</summary>
        public int ByteOffset { get; }
        /// <summary>Vector width, or matrix column count. Each component occupies four bytes using NumericType.</summary>
        public int ComponentCount { get; }
        /// <summary>Matrix row count, or zero for a vector/scalar. The verified matrix ABI is column-major: store each matrix column at a 16-byte interval.</summary>
        public int MatrixRows { get; }
        /// <summary>Array element count, or zero for a non-array field.</summary>
        public int ArrayCount { get; }
        /// <summary>Numeric representation. Int32 requires integer bits. Bool32 requires the original four-byte control words without numeric conversion or normalization. Reject unknown values.</summary>
        public UnityShaderNumericType NumericType { get; }
    }

    /// <summary>Lifetime of a required compatibility constant buffer.</summary>
    public enum RuntimeBufferLifetime
    {
        /// <summary>Values are valid only for the active camera frame.</summary>
        Camera,
        /// <summary>Values are valid only for a particular renderer draw.</summary>
        Draw
    }

    /// <summary>Unity serialized shader parameter numeric representation, without Unity runtime types.</summary>
    public enum UnityShaderNumericType
    {
        /// <summary>IEEE 754 single-precision floating point.</summary>
        Float32 = 0,
        /// <summary>Signed 32-bit integer.</summary>
        Int32 = 1,
        /// <summary>Original four-byte Boolean control word: zero is false, any set bit is true. Preserve every declared word, including unread components; do not normalize, convert numerically or pack as a one-byte bool.</summary>
        /// <remarks>Offline original-source descriptors can retain declared Bool32 words without interpreting or changing their bits. Specialized Boolean adaptation remains limited to measured original 2018.1.6f1 SM4/SM5 and 2019.3.15f1 SM4 D3D11 Meta controls, and the offline panoramic scalar toggle with a proved direct MOVC read. This representation supplies no native producer or general type-2 binding support.</remarks>
        Bool32 = 2
    }

    /// <summary>A rendering prerequisite which static bytecode conversion cannot perform.</summary>
    public sealed class ShaderRuntimeRequirement
    {
        /// <summary>Original source/member/owner/root identities for an offline-qualified local closure; null for other requirements. Native fallback selection and execution remain unfulfilled.</summary>
        public OriginalShaderDependencyClosure DependencyClosure { get; internal set; }
        /// <summary>Unfulfilled original parsed-dependency labels and independently qualified object roots; otherwise null.</summary>
        /// <remarks>Neither label order nor spelling establishes a label-to-object association or native execution contract.</remarks>
        public OriginalParsedShaderDependencies ParsedDependencies { get; internal set; }
        internal ShaderRuntimeRequirement(string kind, string binding, string detail, int? subShaderIndex = null, int? passIndex = null,
            RuntimeNativeBufferPlan nativeBuffer = null, RuntimeNativeTexturePlan nativeTexture = null)
        { Kind = kind; BindingName = binding; Detail = detail; SubShaderIndex = subShaderIndex; PassIndex = passIndex; NativeBuffer = nativeBuffer; NativeTexture = nativeTexture; }

        internal static ShaderRuntimeRequirement ForObjectInstancing(string kind, string binding, string detail, int subshader, int pass,
            OriginalObjectInstancingRequirement value)
            => new ShaderRuntimeRequirement(kind, binding, detail, subshader, pass) { ObjectInstancing = value };
        /// <summary>Machine-readable requirement category. NamedGrabPass requires the original named capture side effect, whether or not this shader samples it.</summary>
        /// <remarks>OriginalStereoModeSelection requires native keyword selection and stage-dispatch proof for appended compatibility MONO/SPI programs. Only consumer-owned material copies can enable ASSET_PIPELINE_COMPATIBILITY, with original SPS and multiview selectors disabled. Original unmarked modes remain preserved, not converted or certified. Existing runtime guards reject this unfulfilled kind.</remarks>
        public string Kind { get; }
        /// <summary>Associated buffer, texture, or pass tag, when applicable.</summary>
        public string BindingName { get; }
        /// <summary>Required consumer action; presence is not evidence that the action has been implemented.</summary>
        public string Detail { get; }
        /// <summary>Original zero-based subshader index for a pass requirement, or null for shader-wide requirements.</summary>
        public int? SubShaderIndex { get; }
        /// <summary>Original zero-based serialized pass index within that subshader, or null for shader-wide requirements. GrabPass entries need not have native executable pass indices.</summary>
        public int? PassIndex { get; }
        /// <summary>Preserved native group layout for NativeGlobalBuffer, NativeReflectionProbeBuffer or NativeProbeVolumeBuffer; otherwise null. Never bind a replacement constant buffer over this group.</summary>
        /// <remarks>Game globals require the consumer's native provider. Reflection and LPPV require exact per-object renderer-list flags and current renderer/material readiness checks. A reported layout is not proof of GPU delivery.</remarks>
        public RuntimeNativeBufferPlan NativeBuffer { get; }
        /// <summary>Preserved native resource contract for NativeGlobalTexture, NativeReflectionProbeTexture or NativeProbeVolumeTexture; otherwise null. Keep the original resource name, dimension and sampler.</summary>
        /// <remarks>Game textures require the consumer's native provider. Reflection and LPPV textures require the corresponding preserved native buffer profile and per-object data service. Resource readiness and GPU delivery are separate obligations; this descriptor alone fulfills neither.</remarks>
        public RuntimeNativeTexturePlan NativeTexture { get; }
        /// <summary>Exact authored-time camera/object draw ABI, or null for other requirements.</summary>
        /// <remarks>This typed descriptor preserves producer and device-capability obligations; it supplies no values or runtime admission.</remarks>
        public AuthoredTimeOriginalDrawData AuthoredTimeOriginalDraw { get; internal set; }
        /// <summary>Omits the absent authored-time draw ABI from existing reports.</summary>
        public bool ShouldSerializeAuthoredTimeOriginalDraw() => AuthoredTimeOriginalDraw != null;
        /// <summary>Typed conditional instance/draw/interleaved-buffer contract for OriginalObjectInstancingDraw/Buffer, otherwise null.</summary>
        /// <remarks>This never authorizes a draw or generic native-global provider. All original bits, including unread bytes, must be preserved.</remarks>
        public OriginalObjectInstancingRequirement ObjectInstancing { get; private set; }
        /// <summary>Typed original instance-stage draw, link and all-bit buffer obligations, or null for older and unrelated requirements.</summary>
        /// <remarks>This does not authorize native registration. Every original buffer bit and the proved logical carrier must be preserved.</remarks>
        public OriginalInstanceStageRequirement InstanceStage { get; internal set; }
        /// <summary>Unfulfilled whole-source native data, original resource slots and compiled links for the offline SPS source route; otherwise null.</summary>
        /// <remarks>This mandatory unadmitted descriptor never authorizes a generic native provider or runtime registration.</remarks>
        public OriginalSpsSourceData OriginalSpsSource { get; internal set; }
        /// <summary>Preserved no-program pass metadata with unfulfilled native support and selection, or null for other requirements.</summary>
        /// <remarks>This never supplies executable behavior or authorizes runtime admission.</remarks>
        public OriginalEmptyPassData OriginalEmptyPass { get; internal set; }
        /// <summary>Original named fallback retained by explicit offline graph opt-in, with any selected stock approximation, or null for other requirements.</summary>
        /// <remarks>Conversion of stored programs never proves a fallback equivalent or authorizes runtime admission.</remarks>
        public OriginalNamedFallbackData OriginalNamedFallback { get; internal set; }
        /// <summary>Unadmitted whole-source ordinary-instance layouts and paired entry contract; no native provider or default delivery is supplied.</summary>
        public OriginalInstanceSourceData OriginalInstanceSource { get; internal set; }
        /// <summary>Exact original MONO instance arrays and one complete per-eye native group bank; null outside the unadmitted original-bank routes.</summary>
        public OriginalMonoInstanceBankData OriginalMonoInstanceBank { get; internal set; }
        /// <summary>Exact per-occurrence typed/opaque MONO cohort association, or null for existing routes. This supplies no native producer or runtime admission.</summary>
        public NativeMonoCohortData NativeMonoCohort { get; internal set; }
        /// <summary>Exact original unexposed user-uniform association; null for other requirements. No value or runtime provider is inferred.</summary>
        public OriginalUserUniformData UserUniform { get; internal set; }
        /// <summary>Omits this optional association from existing reports.</summary>
        public bool ShouldSerializeUserUniform() => UserUniform != null;
        /// <summary>Exact opaque inline-sampler state and structural source/added occurrence; null for established or unrelated states.</summary>
        /// <remarks>Preservation does not decode sampler settings or authorize native production, a generic provider, or admission.</remarks>
        public OriginalStructuralInlineSamplerData StructuralInlineSampler { get; internal set; }
        /// <summary>Preserves serialized reports that have no opaque structural sampler state.</summary>
        public bool ShouldSerializeStructuralInlineSampler() => StructuralInlineSampler != null;
        /// <summary>Exact full original stereo group and private field-copy mapping; null for existing paths. No producer or native admission is supplied.</summary>
        public OriginalStereoSourceCopyData StereoSourceCopy { get; internal set; }
        /// <summary>Preserves reports that have no private stereo source copy.</summary>
        public bool ShouldSerializeStereoSourceCopy() => StereoSourceCopy != null;
        /// <summary>Exact own-primary selection obligation with dormant source dependency metadata; otherwise null.</summary>
        /// <remarks>Conversion does not resolve or authorize inherited fallback, dependency, shadow or depth execution.</remarks>
        public OriginalAuthoredSubshaderSelectionData AuthoredSubshaderSelection { get; internal set; }
        /// <summary>Omits the conditional selection descriptor from unrelated reports.</summary>
        public bool ShouldSerializeAuthoredSubshaderSelection() => AuthoredSubshaderSelection != null;
        /// <summary>Exact preserved-mode and appended compatibility selection lineage; null for unrelated or older requirements.</summary>
        /// <remarks>This does not establish actual native keyword selection, selected program identity or camera dispatch.</remarks>
        public OriginalStereoModeSelectionData StereoModeSelection { get; internal set; }
        /// <summary>Typed original instance preservation and non-object-instanced compatibility selection, or null for other routes.</summary>
        /// <remarks>Native material state and non-object-instanced dispatch remain unfulfilled. Original instance programs are not admitted.</remarks>
        public RetainedObjectInstancingSelectionData ObjectInstancingSelection { get; internal set; }
        /// <summary>Omits absent retained-object-instance selection metadata from existing reports.</summary>
        public bool ShouldSerializeObjectInstancingSelection() => ObjectInstancingSelection != null;
        /// <summary>Preserves existing serialized report bytes when no structural stereo selection descriptor is present.</summary>
        public bool ShouldSerializeStereoModeSelection() => StereoModeSelection != null;
        /// <summary>Preserves serialized report bytes for routes without hybrid cohort associations.</summary>
        public bool ShouldSerializeNativeMonoCohort() => NativeMonoCohort != null;
        /// <summary>Mandatory unadmitted original tessellation stage/native/draw requirements, or null for other routes.</summary>
        public OriginalTessellationSourceData OriginalTessellationSource { get; internal set; }
        /// <summary>Unfulfilled unchanged original 2021 SPI programs, parameter composition and bounded native array dispatch; otherwise null.</summary>
        /// <remarks>This mandatory UnadmittedOriginalShaderData descriptor never admits a provider, native selection or drawing.</remarks>
        public Original2021SourceData Original2021Source { get; internal set; }
        /// <summary>Exact original player MONO occurrence and complete per-eye raw native-bank derivative, or null for other routes.</summary>
        /// <remarks>Every original buffer word, source viewport and native dispatch obligation remains unfulfilled; this descriptor never supplies a provider or runtime admission.</remarks>
        public Unity2021MonoSourceData Unity2021MonoSource { get; internal set; }
        /// <summary>Preserves serialized report bytes for routes without player MONO derivatives.</summary>
        public bool ShouldSerializeUnity2021MonoSource() => Unity2021MonoSource != null;
        /// <summary>Exact original player pipeline program, parameter, buffer and complete stage-tuple identities, or null for other routes.</summary>
        /// <remarks>Native stage assembly, source data, dispatch and runtime admission remain unfulfilled.</remarks>
        public Unity2021PipelineSourceData Unity2021PipelineSource { get; internal set; }
        /// <summary>Preserves serialized report bytes for routes without original player pipeline stages.</summary>
        public bool ShouldSerializeUnity2021PipelineSource() => Unity2021PipelineSource != null;
        /// <summary>Proved static MONO/SPI source correspondence and complete raw native banks, or null for other routes.</summary>
        /// <remarks>Source values, viewport interpretation, pass scheduling and runtime admission remain unfulfilled.</remarks>
        public OriginalStaticStereoSourceData OriginalStaticStereoSource { get; internal set; }
        /// <summary>Preserves serialized report bytes for routes without static stereo source derivatives.</summary>
        public bool ShouldSerializeOriginalStaticStereoSource() => OriginalStaticStereoSource != null;
        /// <summary>Unfulfilled preserved original SPI program and native ABI in flat serialized storage; otherwise null.</summary>
        /// <remarks>This mandatory descriptor grants no native producer, registration or draw admission.</remarks>
        public OriginalSpiSourceData OriginalSpiSource { get; internal set; }
        /// <summary>Exact original builtin stereo protocol and generated SPI provenance; null for other routes.</summary>
        /// <remarks>Native producers, source-view dispatch, capability and runtime admission remain unfulfilled.</remarks>
        public OriginalBuiltinMultiviewSourceData OriginalBuiltinMultiview { get; internal set; }
        /// <summary>Omits this optional descriptor from reports for existing conversion modes.</summary>
        public bool ShouldSerializeOriginalBuiltinMultiview() => OriginalBuiltinMultiview != null;
    }
}
