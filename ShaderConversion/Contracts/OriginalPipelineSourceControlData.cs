using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Complete unchanged original source tuples qualified through opaque VertexID and structured control proof.</summary>
    /// <remarks>Routing origins on a uniformly hidden arm are not asserted. Corresponding direct guard fields remain a conditional
    /// consumer obligation: identical original and target raw words with uniform lifetime must be authenticated every draw. Original
    /// native guard values, draw/IA semantics, native clipping or no-emission delivery, exact per-eye source viewport mapping and
    /// complete final-stage selection remain unfulfilled.</remarks>
    public sealed class OriginalPipelineSourceControlData
    {
        internal OriginalPipelineSourceControlData(int output, string pass, string record, IEnumerable<OriginalPipelineControlTuple> tuples,
            OriginalPipelineSourceControlDeclaredLimit declaredLimitTermination = null)
        { CompatibilityProgramIndex = output; OriginalPassSha256 = pass; OriginalRecordSha256 = record; Tuples = System.Array.AsReadOnly(tuples.ToArray()); DeclaredLimitTermination = declaredLimitTermination; }
        /// <summary>Appended compatibility program-table index for the enclosing source occurrence.</summary>
        public int CompatibilityProgramIndex { get; }
        /// <summary>Complete original pass/state/program associations.</summary>
        public string OriginalPassSha256 { get; }
        /// <summary>Whole original stage record, including selectors and native metadata.</summary>
        public string OriginalRecordSha256 { get; }
        /// <summary>Every complete compatible original MONO/SPI tuple using this pass's separate control proof.</summary>
        public IReadOnlyList<OriginalPipelineControlTuple> Tuples { get; }
        /// <summary>Exact generated GS invocation termination, or null for stages without this correction.</summary>
        public OriginalPipelineSourceControlDeclaredLimit DeclaredLimitTermination { get; }
        /// <summary>Always true: retain native source VertexID, vertex/index buffers, start/base/index interpretation and IA/draw association.</summary>
        public bool RequiresOriginalVertexIdAndIaDrawSemantics => true;
        /// <summary>Always false: VertexID remains opaque and establishes no instance, eye, native address or bound fact.</summary>
        public bool VertexIdSuppliesInstanceOrEyeFacts => false;
        /// <summary>Always true: preserve whole native bits and guard uniformity throughout the draw, with independently proved source/target rasterizer delivery.</summary>
        public bool RequiresOriginalNativeGuardAndPipelineDelivery => true;
        /// <summary>True when a retained GS declaration is modeled: genuine source and target D3D11 must include the Nth vertex then terminate that invocation, including strip completion/incomplete-primitive behavior.</summary>
        /// <remarks>Stream zero and original topology/side-effect delivery remain required. Vulkan OutputVertices or DXVK equivalence is not inferred.</remarks>
        public bool RequiresVerifiedSourceAndTargetD3D11DeclaredLimitTermination => Tuples.Any(t => t.Programs.Any(p => p.DeclaredMaxOutputVertices.HasValue));
        /// <summary>Always false: no native input, bound, clipping state, viewport, producer or execution is supplied.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal bool Same(OriginalPipelineSourceControlData other) => other != null && CompatibilityProgramIndex == other.CompatibilityProgramIndex
            && OriginalPassSha256 == other.OriginalPassSha256 && OriginalRecordSha256 == other.OriginalRecordSha256
            && (DeclaredLimitTermination == null ? other.DeclaredLimitTermination == null : DeclaredLimitTermination.Same(other.DeclaredLimitTermination))
            && Tuples.Count == other.Tuples.Count && Tuples.Zip(other.Tuples, (a, b) => a.Same(b)).All(v => v);
    }

    /// <summary>Exact complete source tuple and authenticated conditional hidden-exit premises.</summary>
    public sealed class OriginalPipelineControlTuple
    {
        internal OriginalPipelineControlTuple(IEnumerable<OriginalPipelineControlProgram> programs, IEnumerable<OriginalPipelineHiddenExit> exits,
            OriginalPipelineSourceViewportRoute sourceViewportRoute = null)
        {
            var sourcePrograms = programs.ToArray(); var hiddenExits = exits.ToArray();
            Programs = System.Array.AsReadOnly(sourcePrograms); HiddenExits = System.Array.AsReadOnly(hiddenExits);
            SourceViewportRoute = sourceViewportRoute;
            Require(sourceViewportRoute == null || sourceViewportRoute.IsFor(sourcePrograms),
                "Original pipeline source viewport route is detached from its exact tuple");
            var correspondences = new List<OriginalPipelineGuardCorrespondence>();
            Require(hiddenExits.All(exit => exit.StageIndex >= 0 && exit.StageIndex < sourcePrograms.Length
                && exit.ProgramIdentity(sourcePrograms[exit.StageIndex])),
                "Original pipeline hidden guard is detached from its exact source tuple stage");
            for (int left = 0; left < hiddenExits.Length; left++)
            for (int right = left + 1; right < hiddenExits.Length; right++)
            {
                var a = hiddenExits[left]; var b = hiddenExits[right];
                Require(a.SourceBufferName == b.SourceBufferName && a.SourceFieldName == b.SourceFieldName
                    && a.NumericType == b.NumericType && a.ComponentCount == b.ComponentCount && a.MatrixRows == b.MatrixRows
                    && a.ArrayCount == b.ArrayCount && a.BufferBytes == b.BufferBytes && a.ByteOffset == b.ByteOffset && a.Nonzero == b.Nonzero,
                    "Original pipeline hidden guards do not independently identify the same scalar field contract");
                if (a.StageIndex == b.StageIndex) continue;
                Require(a.StageIndex >= 0 && a.StageIndex < sourcePrograms.Length && b.StageIndex >= 0 && b.StageIndex < sourcePrograms.Length,
                    "Original pipeline hidden guard stage is outside its exact source tuple");
                correspondences.Add(new OriginalPipelineGuardCorrespondence(sourcePrograms[a.StageIndex], a, sourcePrograms[b.StageIndex], b));
            }
            GuardCorrespondences = System.Array.AsReadOnly(correspondences.ToArray());
        }
        /// <summary>Ordered VS, optional GS, PS original occurrences; every body is unchanged.</summary>
        public IReadOnlyList<OriginalPipelineControlProgram> Programs { get; }
        /// <summary>Exact native predicates and literal/no-emission arms. Empty means every original path retains strict routing proof.</summary>
        public IReadOnlyList<OriginalPipelineHiddenExit> HiddenExits { get; }
        /// <summary>Exact conditional links between direct scalar guards in distinct source stages.</summary>
        /// <remarks>Each link retains both stage records, envelopes, DXBC programs and native bindings. A consumer must still prove identical raw words and uniform lifetime for the original and appended bindings on every draw.</remarks>
        public IReadOnlyList<OriginalPipelineGuardCorrespondence> GuardCorrespondences { get; }
        /// <summary>Exact source-position consumer and per-eye viewport routing, or null when no x/y viewport service is needed.</summary>
        /// <remarks>The route changes only SPI vertex output routing. It supplies no viewport/scissor/depth/sample values or native provider.</remarks>
        public OriginalPipelineSourceViewportRoute SourceViewportRoute { get; }
        /// <summary>True when the original pixel stage consumes screen coordinates and the exact source viewport service remains required.</summary>
        public bool RequiresExactOriginalSourceViewportMapping => SourceViewportRoute != null;
        /// <summary>Routing origins are qualified at contributing exits when a hidden partition is present, otherwise at all completed exits.</summary>
        public string RoutingOriginProofScope => HiddenExits.Count == 0 ? "AllCompletedExits" : "ContributingExits";
        /// <summary>True only for a final VS whose complete hidden position has literal positive-zero W.</summary>
        public bool RequiresSourceAndTargetD3D11PositiveWClipping => HiddenExits.Any(e => e.Reason == "PositiveWClipping");
        /// <summary>True when distinct stages have linked direct guard fields. The conditional raw-word and lifetime obligation remains unfulfilled.</summary>
        public bool RequiresEqualUniformGuardBitsAcrossStages => GuardCorrespondences.Count > 0;
        internal bool Same(OriginalPipelineControlTuple other) => other != null && Programs.Count == other.Programs.Count
            && Programs.Zip(other.Programs, (a, b) => a.Same(b)).All(v => v) && HiddenExits.Count == other.HiddenExits.Count
            && HiddenExits.Zip(other.HiddenExits, (a, b) => a.Same(b)).All(v => v)
            && GuardCorrespondences.Count == other.GuardCorrespondences.Count
            && GuardCorrespondences.Zip(other.GuardCorrespondences, (a, b) => a.Same(b)).All(v => v)
            && (SourceViewportRoute == null ? other.SourceViewportRoute == null
                : SourceViewportRoute.Same(other.SourceViewportRoute));
    }

    /// <summary>Exact source viewport consumer and the unchanged Mono or source-proved SPI viewport selector.</summary>
    /// <remarks>The source VS has no VPAI, so the original selector is implicit viewport zero for every physical instance.
    /// SV_POSITION is preserved. SPI adds only VPAI=SV_InstanceID&amp;1, so the consumer must bind each generated target
    /// viewport to the exact original viewport zero for that source draw/context, including origin, extent, depth, scissor
    /// and sampling mapping. This does not infer a separate original viewport one or provide native values or a provider.</remarks>
    public sealed class OriginalPipelineSourceViewportRoute
    {
        internal OriginalPipelineSourceViewportRoute(OriginalPipelineControlProgram vertex, OriginalPipelineControlProgram fragment,
            bool stereo, int positionRegister, int positionConsumedMask, int instanceRegister, int layerRegister, int layerMask,
            int viewportOutputRegister, string outputVertexDxbcSha256)
        {
            Require(vertex != null && fragment != null && vertex.Stage == 1 && fragment.Stage == 0
                && positionRegister >= 0 && (positionConsumedMask & 3) != 0
                && (positionConsumedMask & ~15) == 0 && instanceRegister >= -1 && layerRegister >= -1
                && (layerMask == 0 || layerMask == 1 || layerMask == 2 || layerMask == 4 || layerMask == 8)
                && viewportOutputRegister >= -1 && outputVertexDxbcSha256 != null,
                "Original pipeline source viewport route has invalid source coordinates or stages");
            Require(stereo ? instanceRegister >= 0 && layerRegister >= 0 && layerMask != 0 && viewportOutputRegister >= 0
                    && outputVertexDxbcSha256 != vertex.DxbcSha256
                : instanceRegister == -1 && layerRegister == -1 && layerMask == 0 && viewportOutputRegister == -1
                    && outputVertexDxbcSha256 == vertex.DxbcSha256,
                "Original pipeline Mono/SPI viewport selector differs from its exact source mode");
            StereoInstancing = stereo; VertexOriginalProgramIndex = vertex.OriginalProgramIndex;
            VertexRecordSha256 = vertex.RecordSha256; VertexEnvelopeSha256 = vertex.EnvelopeSha256;
            OriginalVertexDxbcSha256 = vertex.DxbcSha256; OutputVertexDxbcSha256 = outputVertexDxbcSha256;
            FragmentOriginalProgramIndex = fragment.OriginalProgramIndex; FragmentRecordSha256 = fragment.RecordSha256;
            FragmentEnvelopeSha256 = fragment.EnvelopeSha256; FragmentDxbcSha256 = fragment.DxbcSha256;
            PositionInputRegister = positionRegister; PositionConsumedMask = positionConsumedMask;
            InstanceInputRegister = instanceRegister; SourceLayerOutputRegister = layerRegister; SourceLayerOutputMask = layerMask;
            ViewportOutputRegister = viewportOutputRegister;
        }
        internal bool IsFor(IReadOnlyList<OriginalPipelineControlProgram> programs) => programs != null && programs.Count == 2
            && programs[0].OriginalProgramIndex == VertexOriginalProgramIndex && programs[0].Stage == 1
            && programs[0].RecordSha256 == VertexRecordSha256 && programs[0].EnvelopeSha256 == VertexEnvelopeSha256
            && programs[0].DxbcSha256 == OriginalVertexDxbcSha256 && programs[1].OriginalProgramIndex == FragmentOriginalProgramIndex
            && programs[1].Stage == 0 && programs[1].RecordSha256 == FragmentRecordSha256
            && programs[1].EnvelopeSha256 == FragmentEnvelopeSha256 && programs[1].DxbcSha256 == FragmentDxbcSha256;
        /// <summary>True for a source SPI tuple; false for the unchanged source Mono viewport zero.</summary>
        public bool StereoInstancing { get; }
        /// <summary>The source selector is implicit viewport zero because this route accepts no original VPAI output.</summary>
        public int OriginalViewportSelector => 0;
        /// <summary>The generated selector: SV_InstanceID&amp;1 for SPI, or implicit viewport zero for Mono.</summary>
        public string TargetViewportSelectorExpression => StereoInstancing ? "SV_InstanceID & 1" : "0";
        /// <summary>Exact source vertex program-table occurrence.</summary>
        public int VertexOriginalProgramIndex { get; }
        /// <summary>Whole source vertex stage record hash.</summary>
        public string VertexRecordSha256 { get; }
        /// <summary>Whole source vertex Unity envelope hash.</summary>
        public string VertexEnvelopeSha256 { get; }
        /// <summary>Whole unchanged source vertex DXBC hash.</summary>
        public string OriginalVertexDxbcSha256 { get; }
        /// <summary>Expected unchanged Mono or appended SPI viewport-routed vertex DXBC hash.</summary>
        public string OutputVertexDxbcSha256 { get; }
        /// <summary>Exact source pixel program-table occurrence consuming SV_POSITION.</summary>
        public int FragmentOriginalProgramIndex { get; }
        /// <summary>Whole source pixel stage record hash.</summary>
        public string FragmentRecordSha256 { get; }
        /// <summary>Whole source pixel Unity envelope hash.</summary>
        public string FragmentEnvelopeSha256 { get; }
        /// <summary>Whole unchanged source pixel DXBC hash.</summary>
        public string FragmentDxbcSha256 { get; }
        /// <summary>Source SV_POSITION input register.</summary>
        public int PositionInputRegister { get; }
        /// <summary>Consumed source SV_POSITION lane mask. Bits 0 and 1 are x and y.</summary>
        public int PositionConsumedMask { get; }
        /// <summary>Genuine source SV_InstanceID input register; -1 for Mono.</summary>
        public int InstanceInputRegister { get; }
        /// <summary>Original SV_RenderTargetArrayIndex output register; -1 for Mono.</summary>
        public int SourceLayerOutputRegister { get; }
        /// <summary>Original source array-layer output lane mask; zero for Mono.</summary>
        public int SourceLayerOutputMask { get; }
        /// <summary>Generated SV_ViewportArrayIndex output register; -1 for Mono.</summary>
        public int ViewportOutputRegister { get; }
        /// <summary>Always true: generated viewport[E] must match source viewport zero for the exact source draw/context.</summary>
        public bool RequiresExactSourceViewportAndSampleMapping => true;
        /// <summary>Always false: no viewport or native draw values are supplied.</summary>
        public bool NativeViewportValuesSupplied => false;
        /// <summary>Always false: viewport routing creates no native provider or runtime admission.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal bool Same(OriginalPipelineSourceViewportRoute other) => other != null
            && StereoInstancing == other.StereoInstancing && VertexOriginalProgramIndex == other.VertexOriginalProgramIndex
            && VertexRecordSha256 == other.VertexRecordSha256 && VertexEnvelopeSha256 == other.VertexEnvelopeSha256
            && OriginalVertexDxbcSha256 == other.OriginalVertexDxbcSha256 && OutputVertexDxbcSha256 == other.OutputVertexDxbcSha256
            && FragmentOriginalProgramIndex == other.FragmentOriginalProgramIndex && FragmentRecordSha256 == other.FragmentRecordSha256
            && FragmentEnvelopeSha256 == other.FragmentEnvelopeSha256 && FragmentDxbcSha256 == other.FragmentDxbcSha256
            && PositionInputRegister == other.PositionInputRegister && PositionConsumedMask == other.PositionConsumedMask
            && InstanceInputRegister == other.InstanceInputRegister && SourceLayerOutputRegister == other.SourceLayerOutputRegister
            && SourceLayerOutputMask == other.SourceLayerOutputMask && ViewportOutputRegister == other.ViewportOutputRegister
            && OriginalViewportSelector == other.OriginalViewportSelector
            && TargetViewportSelectorExpression == other.TargetViewportSelectorExpression
            && RequiresExactSourceViewportAndSampleMapping == other.RequiresExactSourceViewportAndSampleMapping
            && NativeViewportValuesSupplied == other.NativeViewportValuesSupplied && RuntimeAdmissionAllowed == other.RuntimeAdmissionAllowed;
    }

    /// <summary>One exact original stage occurrence in a complete source-control tuple.</summary>
    public sealed class OriginalPipelineControlProgram
    {
        internal OriginalPipelineControlProgram(int index, int stage, string record, string envelope, string program, int? maximum)
        { OriginalProgramIndex = index; Stage = stage; RecordSha256 = record; EnvelopeSha256 = envelope; DxbcSha256 = program; DeclaredMaxOutputVertices = maximum; }
        /// <summary>Original program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Original DXBC stage1 vertex,2 geometry,0 pixel.</summary>
        public int Stage { get; }
        /// <summary>Whole original serialized record identity.</summary>
        public string RecordSha256 { get; }
        /// <summary>Whole original Unity envelope and native binding bytes.</summary>
        public string EnvelopeSha256 { get; }
        /// <summary>Whole unchanged original DXBC.</summary>
        public string DxbcSha256 { get; }
        /// <summary>Exact unchanged original GS invocation output limit; null for other stages. CUT does not reset this count.</summary>
        public int? DeclaredMaxOutputVertices { get; }
        /// <summary>Omits the unavailable GS declaration from other stages.</summary>
        public bool ShouldSerializeDeclaredMaxOutputVertices() => DeclaredMaxOutputVertices.HasValue;
        internal bool Same(OriginalPipelineControlProgram other) => other != null && OriginalProgramIndex == other.OriginalProgramIndex
            && Stage == other.Stage && RecordSha256 == other.RecordSha256 && EnvelopeSha256 == other.EnvelopeSha256 && DxbcSha256 == other.DxbcSha256 && DeclaredMaxOutputVertices == other.DeclaredMaxOutputVertices;
    }

    /// <summary>One unchanged dominant uniform native predicate and its independently qualified hidden branch.</summary>
    public sealed class OriginalPipelineHiddenExit
    {
        internal OriginalPipelineHiddenExit(DxbcPipelineSourceControlProof.UniformExit exit, OriginalSpiPipelineSourceLayout layout,
            OriginalPipelineControlProgram program)
        {
            StageIndex = exit.StageIndex; OriginalStage = layout.Plan.Stage;
            Reason = exit.PositiveWClipping ? "PositiveWClipping" : layout.Plan.Stage == 2 ? "NoGeometryEmission" : "DownstreamGeometryGuard";
            Require(program != null && program.Stage == layout.Plan.Stage, "Original pipeline hidden guard source stage record differs from its plan");
            OriginalProgramIndex = program.OriginalProgramIndex; RecordSha256 = program.RecordSha256;
            EnvelopeSha256 = program.EnvelopeSha256; DxbcSha256 = program.DxbcSha256;
            Register = exit.Guard.Register; ByteOffset = checked(exit.Guard.Row * 16 + exit.Guard.Component * 4); Nonzero = exit.Nonzero;
            var buffer = layout.Buffers.SingleOrDefault(b => b.Register == Register);
            Require(buffer != null && ByteOffset + 4 <= buffer.Layout.ByteSize, "Original pipeline hidden guard group is absent or short");
            var fields = buffer.Layout.Members.Where(m => m.Parameter.ByteOffset == ByteOffset).ToArray();
            Require(fields.Length == 1 && fields[0].Parameter.NumericType == UnityShaderNumericType.Int32
                && fields[0].Parameter.ComponentCount == 1 && fields[0].Parameter.MatrixRows == 0 && fields[0].Parameter.ArrayCount == 0,
                "Original pipeline hidden guard requires its exact scalar Int32 field");
            SourceBufferName = buffer.Layout.SourceBufferName; SourceFieldName = fields[0].Parameter.Semantic;
            NumericType = fields[0].Parameter.NumericType; ComponentCount = fields[0].Parameter.ComponentCount;
            MatrixRows = fields[0].Parameter.MatrixRows; ArrayCount = fields[0].Parameter.ArrayCount;
            BufferBytes = buffer.Layout.ByteSize; LayoutId = buffer.Layout.LayoutId;
            Instructions = System.Array.AsReadOnly(exit.Instructions.Select(i => new OriginalSpiUniformClipInstruction(i.Offset, i.Words)).ToArray());
        }
        /// <summary>Zero-based position in the complete ordered source tuple.</summary>
        public int StageIndex { get; }
        /// <summary>Original D3D11 stage identifier for this tuple position.</summary>
        public int OriginalStage { get; }
        /// <summary>Exact source program-table index that owns this guard.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>SHA-256 of the complete source stage record.</summary>
        public string RecordSha256 { get; }
        /// <summary>SHA-256 of the complete source Unity program envelope.</summary>
        public string EnvelopeSha256 { get; }
        /// <summary>SHA-256 of the unchanged source DXBC program.</summary>
        public string DxbcSha256 { get; }
        /// <summary>PositiveWClipping, NoGeometryEmission or its linked upstream DownstreamGeometryGuard premise.</summary>
        public string Reason { get; }
        /// <summary>Exact original native slot.</summary>
        public int Register { get; }
        /// <summary>Exact original scalar byte offset.</summary>
        public int ByteOffset { get; }
        /// <summary>True for source IF_NZ, false for source IF_Z. No native bit value is supplied.</summary>
        public bool Nonzero { get; }
        /// <summary>Complete retained native group semantic.</summary>
        public string SourceBufferName { get; }
        /// <summary>Retained native scalar semantic; spelling alone establishes no correspondence or eligibility.</summary>
        public string SourceFieldName { get; }
        /// <summary>Exact scalar representation from this stage's independently parsed native field.</summary>
        public UnityShaderNumericType NumericType { get; }
        /// <summary>Exact field width in four-byte components.</summary>
        public int ComponentCount { get; }
        /// <summary>Exact matrix row count; zero for this scalar field.</summary>
        public int MatrixRows { get; }
        /// <summary>Exact array count; zero for this scalar field.</summary>
        public int ArrayCount { get; }
        /// <summary>Whole original native group byte extent.</summary>
        public int BufferBytes { get; }
        /// <summary>Complete original typed layout identity, independently retained for this stage.</summary>
        public string LayoutId { get; }
        /// <summary>Every unchanged predicate, literal output write or no-emission return and ENDIF token.</summary>
        public IReadOnlyList<OriginalSpiUniformClipInstruction> Instructions { get; }
        internal bool ProgramIdentity(OriginalPipelineControlProgram program) => program != null && OriginalStage == program.Stage
            && OriginalProgramIndex == program.OriginalProgramIndex && RecordSha256 == program.RecordSha256
            && EnvelopeSha256 == program.EnvelopeSha256 && DxbcSha256 == program.DxbcSha256;
        internal bool Same(OriginalPipelineHiddenExit other) => other != null && StageIndex == other.StageIndex && OriginalStage == other.OriginalStage && Reason == other.Reason
            && OriginalProgramIndex == other.OriginalProgramIndex && RecordSha256 == other.RecordSha256
            && EnvelopeSha256 == other.EnvelopeSha256 && DxbcSha256 == other.DxbcSha256
            && Register == other.Register && ByteOffset == other.ByteOffset && Nonzero == other.Nonzero && SourceBufferName == other.SourceBufferName
            && SourceFieldName == other.SourceFieldName && NumericType == other.NumericType && ComponentCount == other.ComponentCount
            && MatrixRows == other.MatrixRows && ArrayCount == other.ArrayCount && BufferBytes == other.BufferBytes && LayoutId == other.LayoutId
            && Instructions.Count == other.Instructions.Count && Instructions.Zip(other.Instructions,
                (a, b) => a.Offset == b.Offset && a.Words.SequenceEqual(b.Words)).All(v => v);
    }

    /// <summary>A conditional raw-word correspondence between two exact source-stage guard bindings.</summary>
    /// <remarks>This identifies source facts only. It provides no guard values, producer, target binding, per-draw equality proof or runtime admission.</remarks>
    public sealed class OriginalPipelineGuardCorrespondence
    {
        internal OriginalPipelineGuardCorrespondence(OriginalPipelineControlProgram leftProgram, OriginalPipelineHiddenExit left,
            OriginalPipelineControlProgram rightProgram, OriginalPipelineHiddenExit right)
        {
            Require(left != null && right != null && leftProgram != null && rightProgram != null
                && left.StageIndex != right.StageIndex && leftProgram.Stage != rightProgram.Stage,
                "Original pipeline guard correspondence must link distinct tuple stages");
            Require(left.StageIndex >= 0 && right.StageIndex >= 0 && left.ProgramIdentity(leftProgram)
                && right.ProgramIdentity(rightProgram), "Original pipeline guard correspondence is detached from its exact stage record");
            Require(left.SourceBufferName == right.SourceBufferName && left.SourceFieldName == right.SourceFieldName
                && left.NumericType == UnityShaderNumericType.Int32 && right.NumericType == UnityShaderNumericType.Int32
                && left.NumericType == right.NumericType && left.ComponentCount == 1 && right.ComponentCount == 1
                && left.ComponentCount == right.ComponentCount && left.MatrixRows == 0 && right.MatrixRows == 0
                && left.MatrixRows == right.MatrixRows && left.ArrayCount == 0 && right.ArrayCount == 0
                && left.ArrayCount == right.ArrayCount && left.ByteOffset == right.ByteOffset
                && left.BufferBytes == right.BufferBytes && left.Nonzero == right.Nonzero,
                "Original pipeline guard correspondence lacks identical independently typed scalar field premises");
            LeftStageIndex = left.StageIndex; RightStageIndex = right.StageIndex;
            LeftStage = leftProgram.Stage; RightStage = rightProgram.Stage;
            LeftOriginalProgramIndex = leftProgram.OriginalProgramIndex; RightOriginalProgramIndex = rightProgram.OriginalProgramIndex;
            LeftRecordSha256 = leftProgram.RecordSha256; RightRecordSha256 = rightProgram.RecordSha256;
            LeftEnvelopeSha256 = leftProgram.EnvelopeSha256; RightEnvelopeSha256 = rightProgram.EnvelopeSha256;
            LeftDxbcSha256 = leftProgram.DxbcSha256; RightDxbcSha256 = rightProgram.DxbcSha256;
            SourceBufferName = left.SourceBufferName; SourceFieldName = left.SourceFieldName; NumericType = left.NumericType;
            ComponentCount = left.ComponentCount; MatrixRows = left.MatrixRows; ArrayCount = left.ArrayCount;
            ByteOffset = left.ByteOffset; BufferBytes = left.BufferBytes; Nonzero = left.Nonzero;
            LeftBindingRegister = left.Register; RightBindingRegister = right.Register;
            LeftLayoutId = left.LayoutId; RightLayoutId = right.LayoutId;
        }
        /// <summary>Left source tuple position for the authenticated guard.</summary>
        public int LeftStageIndex { get; }
        /// <summary>Right source tuple position for the authenticated guard.</summary>
        public int RightStageIndex { get; }
        /// <summary>Original D3D11 stage identifier for the left source program.</summary>
        public int LeftStage { get; }
        /// <summary>Original D3D11 stage identifier for the right source program.</summary>
        public int RightStage { get; }
        /// <summary>Left source program-table index.</summary>
        public int LeftOriginalProgramIndex { get; }
        /// <summary>Right source program-table index.</summary>
        public int RightOriginalProgramIndex { get; }
        /// <summary>Left complete source stage-record SHA-256.</summary>
        public string LeftRecordSha256 { get; }
        /// <summary>Right complete source stage-record SHA-256.</summary>
        public string RightRecordSha256 { get; }
        /// <summary>Left complete Unity program-envelope SHA-256.</summary>
        public string LeftEnvelopeSha256 { get; }
        /// <summary>Right complete Unity program-envelope SHA-256.</summary>
        public string RightEnvelopeSha256 { get; }
        /// <summary>Left unchanged source DXBC SHA-256.</summary>
        public string LeftDxbcSha256 { get; }
        /// <summary>Right unchanged source DXBC SHA-256.</summary>
        public string RightDxbcSha256 { get; }
        /// <summary>Common independently authenticated native buffer semantic.</summary>
        public string SourceBufferName { get; }
        /// <summary>Common independently authenticated native scalar semantic.</summary>
        public string SourceFieldName { get; }
        /// <summary>Common scalar representation read from both source stage layouts.</summary>
        public UnityShaderNumericType NumericType { get; }
        /// <summary>Common scalar component count.</summary>
        public int ComponentCount { get; }
        /// <summary>Common matrix row count, zero for the scalar guard.</summary>
        public int MatrixRows { get; }
        /// <summary>Common array count, zero for the scalar guard.</summary>
        public int ArrayCount { get; }
        /// <summary>Common byte offset of the four-byte guard word.</summary>
        public int ByteOffset { get; }
        /// <summary>Common complete native buffer extent in bytes.</summary>
        public int BufferBytes { get; }
        /// <summary>True when both source programs use the nonzero branch sense.</summary>
        public bool Nonzero { get; }
        /// <summary>Left original native constant-buffer register.</summary>
        public int LeftBindingRegister { get; }
        /// <summary>Right original native constant-buffer register.</summary>
        public int RightBindingRegister { get; }
        /// <summary>Left complete original native buffer layout identity.</summary>
        public string LeftLayoutId { get; }
        /// <summary>Right complete original native buffer layout identity.</summary>
        public string RightLayoutId { get; }
        /// <summary>Requires the consumer to authenticate identical raw four-byte words at both source and target bindings for every draw.</summary>
        public bool RequiresConsumerProofOfIdenticalRawWordsOnEveryDraw => true;
        /// <summary>Requires the consumer to authenticate uniform lifetime across both bindings for every draw.</summary>
        public bool RequiresConsumerProofOfUniformLifetimeOnEveryDraw => true;
        /// <summary>Always false: no actual raw value or runtime proof is carried by this source descriptor.</summary>
        public bool RawWordEqualityProofSupplied => false;
        /// <summary>Always false: no native producer, binding provider or runtime admission is supplied.</summary>
        public bool RuntimeAdmissionAllowed => false;
        internal bool Same(OriginalPipelineGuardCorrespondence other) => other != null
            && LeftStageIndex == other.LeftStageIndex && RightStageIndex == other.RightStageIndex && LeftStage == other.LeftStage && RightStage == other.RightStage
            && LeftOriginalProgramIndex == other.LeftOriginalProgramIndex && RightOriginalProgramIndex == other.RightOriginalProgramIndex
            && LeftRecordSha256 == other.LeftRecordSha256 && RightRecordSha256 == other.RightRecordSha256
            && LeftEnvelopeSha256 == other.LeftEnvelopeSha256 && RightEnvelopeSha256 == other.RightEnvelopeSha256
            && LeftDxbcSha256 == other.LeftDxbcSha256 && RightDxbcSha256 == other.RightDxbcSha256
            && SourceBufferName == other.SourceBufferName && SourceFieldName == other.SourceFieldName && NumericType == other.NumericType
            && ComponentCount == other.ComponentCount && MatrixRows == other.MatrixRows && ArrayCount == other.ArrayCount
            && ByteOffset == other.ByteOffset && BufferBytes == other.BufferBytes && Nonzero == other.Nonzero
            && LeftBindingRegister == other.LeftBindingRegister && RightBindingRegister == other.RightBindingRegister
            && LeftLayoutId == other.LeftLayoutId && RightLayoutId == other.RightLayoutId
            && RequiresConsumerProofOfIdenticalRawWordsOnEveryDraw == other.RequiresConsumerProofOfIdenticalRawWordsOnEveryDraw
            && RequiresConsumerProofOfUniformLifetimeOnEveryDraw == other.RequiresConsumerProofOfUniformLifetimeOnEveryDraw
            && RawWordEqualityProofSupplied == other.RawWordEqualityProofSupplied && RuntimeAdmissionAllowed == other.RuntimeAdmissionAllowed;
    }
}
