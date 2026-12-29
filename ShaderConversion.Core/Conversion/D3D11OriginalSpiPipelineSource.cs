using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.Core.DxbcTessellationFormat;

namespace ShaderConversion.Core
{
    internal sealed class DxbcOriginalPipelineViewportProof
    {
        internal DxbcOriginalPipelineViewportProof(byte[] vertex, byte[] pixel, bool stereo, int instanceRegister,
            int layerRegister, int layerMask, int positionRegister, int positionMask)
        {
            VertexSha256 = Hash(vertex); PixelSha256 = Hash(pixel); StereoInstancing = stereo;
            InstanceInputRegister = instanceRegister; LayerOutputRegister = layerRegister; LayerOutputMask = layerMask;
            PositionInputRegister = positionRegister; PositionConsumedMask = positionMask;
        }
        internal string VertexSha256 { get; }
        internal string PixelSha256 { get; }
        internal bool StereoInstancing { get; }
        internal int InstanceInputRegister { get; }
        internal int LayerOutputRegister { get; }
        internal int LayerOutputMask { get; }
        internal int PositionInputRegister { get; }
        internal int PositionConsumedMask { get; }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }

    /// <summary>Byte-preserving qualification of complete original MONO/SPI graphics-stage chains.</summary>
    /// <remarks>Qualifies VS/PS, VS/GS/PS or implicit-passthrough triangle VS/HS/DS/GS/PS chains. Every compatible
    /// source tuple must be checked by the caller. Integer facts establish indices and routing, never floating shader
    /// results. If complete typed metadata declares no paired VP bank, the original clip/projection/atlas math is retained;
    /// its camera dependence and original pass role are not inferred. Paired reads require the same eye, except an exact
    /// unchanged binocular ADD or camera-position midpoint; those floating results stay opaque.
    /// Native draws, same-instance primitive/patch assembly, original clip/viewport/target/pass-role data and device services remain unfulfilled.</remarks>
    public static class D3D11OriginalSpiPipelineSource
    {
        private enum Role { Constant, Physical, Logical, Object, Eye, Base }
        private sealed class Fact
        {
            internal Role Role; internal uint Value;
            internal Fact(Role role, uint value = 1) { Role = role; Value = value; }
            internal bool Same(Fact other) => other != null && Role == other.Role && Value == other.Value;
        }
        private sealed class Values
        {
            internal Dictionary<ulong, Fact> Temps = new Dictionary<ulong, Fact>(), Outputs = new Dictionary<ulong, Fact>();
            internal Dictionary<uint, int> Written = new Dictionary<uint, int>();
            internal int Emitted;
            internal Values Clone() => new Values { Temps = new Dictionary<ulong, Fact>(Temps), Outputs = new Dictionary<ulong, Fact>(Outputs), Written = new Dictionary<uint, int>(Written), Emitted = Emitted };
        }
        private enum Exit { Next, Return, Break, Discard, Continue }
        private sealed class Path { internal Values State; internal Exit Exit; internal Path(Values state, Exit exit = Exit.Next) { State = state; Exit = exit; } }
        private sealed class Source
        {
            internal OriginalSpiPipelineStagePlan Plan; internal DxbcOriginalPipelineFormat.Decoded Program; internal byte[] Bytes;
            internal Dictionary<uint, Tuple<uint, bool>> Buffers = new Dictionary<uint, Tuple<uint, bool>>();
            internal Dictionary<uint, int> Textures = new Dictionary<uint, int>(); internal HashSet<uint> Samplers = new HashSet<uint>();
            internal Dictionary<uint, int> Reads = new Dictionary<uint, int>(), Written = new Dictionary<uint, int>(), DeclaredInputs = new Dictionary<uint, int>();
            internal Dictionary<ulong, Fact> OutputFacts = new Dictionary<ulong, Fact>();
            internal int VpReads, StructuredLoads; internal bool Hull, StructuredDeclared, SourceControls, AllowScreenPositionReads;
            internal DxbcPipelineSourceControlProof.UniformExit UniformExit;
        }
        private sealed class Phase
        {
            internal Instruction[] Instructions; internal int Invocations = 1;
            internal Dictionary<uint, int> Inputs = new Dictionary<uint, int>(), PatchInputs = new Dictionary<uint, int>(), Outputs = new Dictionary<uint, int>();
            internal IndexableTemporaryLayout Indexable = new IndexableTemporaryLayout();
            internal Instruction[] Ranges; internal uint Temps; internal int Points; internal bool DomainPoint, ForkId, PrimitiveId;
        }

        /// <summary>Validates every stage, native read and adjacent/patch link in one complete original tuple.</summary>
        /// <param name="programs">Exact unchanged DXBC containers, ordered VS, optional HS/DS, optional GS, PS.</param>
        /// <param name="plans">Matching immutable native metadata for every original stage.</param>
        /// <param name="reports">Identity reports only on success; all instruction/native bytes remain original.</param>
        /// <returns>A typed rejection, or complete conditional offline proof. No executable is emitted.</returns>
        /// <exception cref="ArgumentNullException">A required argument or element is null.</exception>
        public static ProgramValidationResult ValidateLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports)
            => ValidateLinkCore(programs, plans, out reports, false);

        /// <summary>Validates generated native-free static compatibility VS/PS stages with fresh proven eye routing.</summary>
        /// <remarks>The caller separately authenticates exact MONO/SPI source pairs and original pass role.
        /// This permits no buffers/resources or camera inputs; genuine instance/layer/viewport and complete link proof remain mandatory.</remarks>
        /// <param name="programs">Complete generated VS and PS compatibility containers.</param>
        /// <param name="plans">Matching original native-free SPI metadata.</param>
        /// <param name="reports">Stage proof on success.</param>
        /// <returns>Typed complete compiled-link evidence, never native admission.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        public static ProgramValidationResult ValidateNativeFreeStaticCompatibilityLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports)
            => ValidateLinkCore(programs, plans, out reports, true);

        // Source-only caller authenticates complete metadata/cohorts and retains native guard/VertexID obligations.
        internal static ProgramValidationResult ValidateOriginalSourceControlLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports,
            out DxbcPipelineSourceControlProof control)
        {
            reports = null; control = null;
            if (programs == null || plans == null || programs.Any(p => p == null) || plans.Any(p => p == null)) throw new ArgumentNullException();
            try
            {
                var witness = DxbcPipelineSourceControlProof.Read(programs, plans);
                var result = ValidateLinkCore(programs, plans, out reports, false, witness);
                if (result.Success) control = witness;
                return result;
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // Narrow source-only composition for complete VS/PS tuples whose pixel stage consumes original
        // SV_POSITION coordinates. The caller still has to provide the exact source viewport mapping.
        internal static ProgramValidationResult ValidateOriginalSourceControlViewportLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports,
            out DxbcPipelineSourceControlProof control, out DxbcOriginalPipelineViewportProof viewportProof)
            => ValidateOriginalSourceControlViewportLinkCore(programs, plans, null, null, null,
                out reports, out control, out viewportProof);

        // The generated route adds exactly one authenticated viewport declaration/write before the original
        // executable prologue. Reconstruct its source and shift the original hidden-exit witness by that
        // exact insertion; the default reader remains strict about the first executable instruction.
        internal static ProgramValidationResult ValidateOriginalSourceControlGeneratedViewportLink(
            IReadOnlyList<byte[]> programs, IReadOnlyList<OriginalSpiPipelineStagePlan> plans,
            byte[] originalVertexProgram, StageConversionReport originalVertexReport,
            DxbcOriginalPipelineViewportProof originalViewportProof,
            out IReadOnlyList<StageConversionReport> reports, out DxbcPipelineSourceControlProof control,
            out DxbcOriginalPipelineViewportProof viewportProof)
            => ValidateOriginalSourceControlViewportLinkCore(programs, plans, originalVertexProgram,
                originalVertexReport, originalViewportProof, out reports, out control, out viewportProof);

        private static ProgramValidationResult ValidateOriginalSourceControlViewportLinkCore(
            IReadOnlyList<byte[]> programs, IReadOnlyList<OriginalSpiPipelineStagePlan> plans,
            byte[] originalVertexProgram, StageConversionReport originalVertexReport,
            DxbcOriginalPipelineViewportProof originalViewportProof,
            out IReadOnlyList<StageConversionReport> reports, out DxbcPipelineSourceControlProof control,
            out DxbcOriginalPipelineViewportProof viewportProof)
        {
            reports = null; control = null; viewportProof = null;
            if (programs == null || plans == null || programs.Any(p => p == null) || plans.Any(p => p == null)) throw new ArgumentNullException();
            try
            {
                Require(programs.Count == 2 && plans.Count == 2 && plans[0].Stage == 1 && plans[1].Stage == 0,
                    "Original source viewport composition supports only a complete vertex/pixel tuple");
                DxbcPipelineSourceControlProof witness;
                if (originalVertexProgram == null)
                {
                    Require(originalVertexReport == null && originalViewportProof == null,
                        "Original source viewport route replay evidence is incomplete");
                    witness = DxbcPipelineSourceControlProof.Read(programs, plans);
                }
                else
                {
                    Require(originalVertexReport != null && originalViewportProof != null
                        && originalViewportProof.StereoInstancing
                        && originalViewportProof.PixelSha256 == new DxbcOriginalPipelineViewportProof(
                            originalVertexProgram, programs[1], true, originalViewportProof.InstanceInputRegister,
                            originalViewportProof.LayerOutputRegister, originalViewportProof.LayerOutputMask,
                            originalViewportProof.PositionInputRegister, originalViewportProof.PositionConsumedMask).PixelSha256,
                        "Generated original source viewport proof does not match its original pixel source");
                    int insertedWords = D3D11OriginalSourceViewport.RequireExactOriginalPipelineSourceRoute(
                        originalVertexProgram, programs[0], originalVertexReport, originalViewportProof);
                    var originalPrograms = new[] { originalVertexProgram, programs[1] };
                    var originalWitness = DxbcPipelineSourceControlProof.Read(originalPrograms, plans);
                    var generatedInstructions = DxbcOriginalPipelineFormat.Parse(programs[0], 1).Shader.Instructions;
                    var shifted = new List<DxbcPipelineSourceControlProof.UniformExit>();
                    foreach (var exit in originalWitness.UniformExits)
                    {
                        int offset = checked(exit.BranchOffset + insertedWords);
                        int index = Array.FindIndex(generatedInstructions, instruction => instruction.Offset == offset);
                        Require(index >= 0 && exit.Instructions.Count > 0
                            && generatedInstructions.Skip(index).Take(exit.Instructions.Count)
                                .Select(instruction => instruction.Words).Zip(exit.Instructions,
                                    (generatedWords, originalInstruction) => generatedWords.SequenceEqual(originalInstruction.Words)).All(equal => equal),
                            "Generated original source viewport changed the authenticated guarded-exit instruction block");
                        shifted.Add(new DxbcPipelineSourceControlProof.UniformExit(exit.StageIndex,
                            generatedInstructions[index], generatedInstructions.Skip(index).Take(exit.Instructions.Count),
                            exit.PositiveWClipping));
                    }
                    witness = new DxbcPipelineSourceControlProof(shifted);
                }
                var result = ValidateLinkCore(programs, plans, out reports, false, witness, true);
                if (!result.Success) return result;
                var sourceVertex = DxbcOriginalPipelineFormat.Parse(originalVertexProgram ?? programs[0], 1);
                Require(!sourceVertex.Outputs.Any(output => output.SystemValue == 5
                    || output.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)),
                    "Original source viewport selector must remain implicit viewport zero");
                var pixel = DxbcOriginalPipelineFormat.Parse(programs[1], 0);
                var positions = pixel.Inputs.Where(input => input.SystemValue == Position
                    && input.Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(positions.Length == 1, "Original source viewport requires one exact pixel SV_POSITION input");
                var positionReport = reports[1].OriginalInputs.Single(input => input.SystemValue == Position && input.Register == positions[0].Register);
                Require((positionReport.ConsumedMask & 3) != 0, "Original source viewport composition requires a consumed pixel x/y coordinate");
                int instanceRegister = -1, layerRegister = -1, layerMask = 0;
                if (plans[0].Stereo)
                {
                    var vertex = DxbcOriginalPipelineFormat.Parse(programs[0], 1);
                    var instance = vertex.Inputs.Where(input => input.SystemValue == InstanceId
                        && input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                    var layers = vertex.Outputs.Where(output => output.SystemValue == RenderTargetArrayIndex
                        && output.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)).ToArray();
                    Require(instance.Length == 1 && instance[0].ComponentType == 1 && instance[0].SemanticIndex == 0 && instance[0].Mask == 1,
                        "Original source viewport requires one genuine scalar UInt32 SV_InstanceID input");
                    var instanceReport = reports[0].OriginalInputs.Single(input => input.SystemValue == InstanceId && input.Register == instance[0].Register);
                    Require(instanceReport.DeclaredMask == 1 && instanceReport.ConsumedMask == 1,
                        "Original source viewport physical instance input is not directly declared and consumed");
                    Require(layers.Length == 1 && layers[0].ComponentType == 1 && layers[0].SemanticIndex == 0
                        && (layers[0].Mask == 1 || layers[0].Mask == 2 || layers[0].Mask == 4 || layers[0].Mask == 8),
                        "Original source viewport requires one source array-layer output");
                    instanceRegister = checked((int)instance[0].Register); layerRegister = checked((int)layers[0].Register); layerMask = layers[0].Mask;
                }
                control = witness;
                viewportProof = new DxbcOriginalPipelineViewportProof(programs[0], programs[1], plans[0].Stereo,
                    instanceRegister, layerRegister, layerMask, checked((int)positions[0].Register), positionReport.ConsumedMask);
                return result;
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // Same proof as ValidateLink, with an explicit host contract for identical viewport,
        // scissor and depth range on both layers. The source keeps implicit viewport zero.
        internal static ProgramValidationResult ValidateSharedViewportLink(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans)
            => ValidateLinkCore(programs, plans, out _, false, null, true);

        private static ProgramValidationResult ValidateLinkCore(IReadOnlyList<byte[]> programs,
            IReadOnlyList<OriginalSpiPipelineStagePlan> plans, out IReadOnlyList<StageConversionReport> reports, bool nativeFreeStatic,
            DxbcPipelineSourceControlProof control = null, bool allowScreenPositionReads = false)
        {
            reports = null;
            if (programs == null || plans == null || programs.Any(p => p == null) || plans.Any(p => p == null)) throw new ArgumentNullException();
            try
            {
                var stages = plans.Select(p => p.Stage).ToArray();
                Require(programs.Count == plans.Count && (stages.SequenceEqual(new[] { 1, 0 }) || stages.SequenceEqual(new[] { 1, 2, 0 })
                    || stages.SequenceEqual(new[] { 1, 3, 4, 2, 0 })), "Original SPI pipeline requires a complete supported stage chain");
                Require(plans.All(p => p.Stereo == plans[0].Stereo), "Original pipeline stage stereo modes differ");
                Require(!nativeFreeStatic || stages.SequenceEqual(new[] { 1, 0 }) && plans.All(p => p.Stereo && p.Buffers.Count == 0
                    && p.Textures.Count == 0 && p.Samplers.Count == 0 && !p.BaseBuffer.HasValue && !p.StereoBuffer.HasValue
                    && !p.StructuredBufferRegister.HasValue && p.StereoBanks.Count == 0), "Native-free static compatibility requires exact empty-native VS/PS metadata");
                Require(!allowScreenPositionReads || stages.SequenceEqual(new[] { 1, 0 }) && (control != null || plans[0].Stereo),
                    "Viewport composition needs an exact source pair");
                var sources = programs.Select((p, i) => Read(p, plans[i], control != null, allowScreenPositionReads)).ToArray();
                if (allowScreenPositionReads && control == null)
                    Require(!sources[0].Program.Outputs.Any(output => output.SystemValue == 5
                        || output.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)),
                        "Shared viewport requires implicit viewport zero");
                if (control != null)
                    foreach (var exit in control.UniformExits) sources[exit.StageIndex].UniformExit = exit;
                if (stages.Contains(3))
                {
                    var declarations = sources.Single(s => s.Plan.Stage == 3).Program.Shader.Instructions.Where(i => i.Opcode == 151).ToArray();
                    RequireValid(declarations.Length == 1, "Original Hull requires exactly one output topology declaration");
                    uint topology = declarations[0].Words[0] >> 11 & 31;
                    uint primitive = sources.Single(s => s.Plan.Stage == 2).Program.Shader.Instructions.Single(i => i.Opcode == 93).Words[0] >> 11 & 31;
                    Require((topology == 3 || topology == 4 ? 3u : topology) == primitive,
                        "Original tessellator output topology does not match the geometry input primitive");
                }
                Source producer = null, hull = null;
                foreach (var source in sources)
                {
                    if (source.Plan.Stage == 3)
                    {
                        Require(producer != null && producer.Plan.Stage == 1, "Hull lacks its original vertex producer");
                        Link(producer, source.Program.Inputs, SignatureMasks(source.Program.Inputs));
                        Require(SignaturesMatch(source.Program.Inputs, source.Program.Outputs), "Original Hull implicit control-point signatures differ");
                        RunHull(source, producer);
                        hull = source;
                        continue;
                    }
                    try { Run(source, producer, hull); }
                    catch (UnsupportedProgramException e) { throw new UnsupportedProgramException("Original stage " + source.Plan.Stage + ": " + e.Message, e.Kind); }
                    if (producer != null) Link(producer, source.Program.Inputs, source.Reads);
                    producer = source;
                }
                if (plans[0].Stereo && !stages.Contains(2))
                {
                    var rasterizer = sources[sources.Length - 2];
                    var layers = rasterizer.Program.Outputs.Where(s => s.SystemValue == RenderTargetArrayIndex).ToArray();
                    Require(layers.Length == 1, "Original SPI rasterizer-feeding vertex lacks one layer output");
                    RequireLayer(rasterizer.OutputFacts, layers[0]);
                }
                // Complete source metadata may contain only camera vectors, or no paired camera fields.
                // Preserve that authored projection contract; declared VP banks must still be consumed at the same eye.
                bool noAuthoredVp = sources.All(s => !s.Plan.StereoBanks.Any(bank => bank.SourceRow == 24 && bank.RowCount == 8));
                Require(!plans[0].Stereo || noAuthoredVp || nativeFreeStatic || sources.Sum(s => s.VpReads) > 0,
                    "Original SPI pipeline declares paired VP input without a proved same-eye paired VP read");
                reports = Array.AsReadOnly(sources.Select(Report).ToArray());
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static Source Read(byte[] bytes, OriginalSpiPipelineStagePlan plan, bool sourceControls = false,
            bool allowScreenPositionReads = false)
        {
            var source = new Source { Plan = plan, Bytes = (byte[])bytes.Clone(), Program = DxbcOriginalPipelineFormat.BorrowForValidation((byte[])bytes.Clone(), plan.Stage), Hull = plan.Stage == 3,
                SourceControls = sourceControls, AllowScreenPositionReads = allowScreenPositionReads };
            var p = source.Program;
            Require(p.Inputs.Concat(p.Outputs).Concat(p.Patch).All(s => (s.Register < 32 || plan.Stage == 2 && p.Inputs.Contains(s) && IsPrimitiveId(s)) && s.SemanticIndex < 32
                && (s.ComponentType == 3 || s.ComponentType == 1) && s.Mask > 0 && s.Mask <= 15), "Unsupported original pipeline signature shape");
            foreach (var signature in new[] { p.Inputs, p.Outputs, p.Patch })
            foreach (var group in signature.GroupBy(s => s.Register))
                RequireValid(group.Sum(s => s.Mask) == group.Aggregate(0, (m, s) => m | s.Mask), "Overlapping original pipeline signature lanes");
            foreach (var s in p.Inputs.Concat(p.Outputs))
            {
                bool ordinary = s.SystemValue == 0;
                bool vertexId = plan.Stage == 1 && p.Inputs.Contains(s) && s.SystemValue == 6
                    && s.Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == 0
                    && s.ComponentType == 1 && s.Mask == 1 && (sourceControls ? s.UsedMask == 1 : s.UsedMask == 0);
                Require(!sourceControls || s.SystemValue != 6 && !s.Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)
                    || vertexId, "Original source VertexID must be one canonical UInt32 scalar-x vertex input");
                bool viewport = s.SystemValue == 5 && s.ComponentType == 1 && s.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)
                    && s.SemanticIndex == 0 && s.Mask == 1 && plan.Stage == 1 && p.Outputs.Contains(s) && plan.Stereo;
                bool system = s.SystemValue == Position && s.ComponentType == 3 && s.Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase) && s.Mask == 15
                    || s.SystemValue == RenderTargetArrayIndex && s.ComponentType == 1 && s.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                        && s.SemanticIndex == 0 && (s.Mask == 1 || s.Mask == 2 || s.Mask == 4 || s.Mask == 8)
                    || s.SystemValue == InstanceId && s.ComponentType == 1 && s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                        && s.SemanticIndex == 0 && s.Mask == 1 && plan.Stage == 1 && p.Inputs.Contains(s)
                    || s.SystemValue == IsFrontFace && s.ComponentType == 1 && s.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)
                        && s.SemanticIndex == 0 && (s.Mask == 1 || s.Mask == 2 || s.Mask == 4 || s.Mask == 8)
                        && plan.Stage == 0 && p.Inputs.Contains(s);
                Require(IsPrimitiveId(s) && plan.Stage == 2 && p.Inputs.Contains(s) || vertexId || viewport || ordinary || system, "Unsupported original pipeline system semantic");
                Require(plan.Stereo || s.SystemValue != RenderTargetArrayIndex, "MONO source contains a stereo layer");
            }
            Require(p.Inputs.Count(s => s.SystemValue == 6) <= 1,
                "Original source VertexID signature must be unique");
            if (sourceControls && plan.Stage == 2)
            {
                var limits = p.Shader.Instructions.Where(i => i.Opcode == 94).ToArray();
                int components = p.Outputs.Sum(output => Enumerable.Range(0, 4).Count(lane => (output.Mask & 1 << lane) != 0));
                Require(limits.Length == 1 && limits[0].Suffix[0] > 0 && (long)limits[0].Suffix[0] * components <= 1024,
                    "Original source GS declared output limit exceeds complete target scalar capacity");
            }
            var genuine = p.Inputs.Where(s => s.SystemValue == InstanceId).ToArray();
            Require(plan.Stage == 1 ? plan.Stereo || plan.BaseBuffer.HasValue ? genuine.Length == 1 : genuine.Length <= 1 : genuine.Length == 0,
                "Original pipeline genuine instance signature differs from native addressing");
            foreach (var i in p.Shader.Instructions)
            {
                int op = i.Opcode;
                if (op == DclCb)
                {
                    var o = i.Operands[0];
                    RequireValid(o.Kind == Cb && o.Indices.Length == 2 && o.Indices.All(n => n.Relative == null), "Invalid pipeline CB declaration");
                    var buffer = plan.Buffers.SingleOrDefault(b => b.Register == o.Indices[0].Immediate);
                    RequireValid(buffer != null && o.Indices[1].Immediate > 0 && o.Indices[1].Immediate <= buffer.Rows, "Original pipeline CB declaration exceeds typed metadata");
                    var declaration = Tuple.Create(o.Indices[1].Immediate, (i.Words[0] & 0x800u) != 0);
                    if (source.Buffers.TryGetValue(o.Indices[0].Immediate, out var old)) RequireValid(old.Equals(declaration), "Conflicting pipeline CB declaration");
                    else source.Buffers.Add(o.Indices[0].Immediate, declaration);
                }
                else if (op == 88)
                {
                    var o = i.Operands[0]; uint dimension = i.Words[0] >> 11 & 31;
                    RequireValid(IsRegister(o, Resource) && i.Suffix.Length == 1 && i.Suffix[0] == 0x5555,
                        "Original pipeline texture requires a direct Float32 resource declaration");
                    Require(plan.Textures.Any(t => t.Register == o.Indices[0].Immediate && t.Dimension == dimension), "Original pipeline resource dimension differs from metadata");
                    RequireValid(!source.Textures.ContainsKey(o.Indices[0].Immediate), "Duplicate pipeline texture declaration"); source.Textures.Add(o.Indices[0].Immediate, (int)dimension);
                }
                else if (op == DxbcStructuredParticleFormat.DclStructured)
                {
                    var o = i.Operands[0];
                    Require(p.Shader.Version == 0x10050u && plan.StructuredBufferRegister.HasValue && !source.StructuredDeclared
                        && IsRegister(o, Resource, (uint)plan.StructuredBufferRegister.Value) && o.Words[0] == 0x00107000u
                        && i.Suffix.Length == 1 && i.Suffix[0] == plan.StructuredBufferByteStride,
                        "Original pipeline structured declaration differs from its exact readonly metadata");
                    source.StructuredDeclared = true;
                }
                else if (op == 90)
                {
                    Require((i.Words[0] & 0x00fff800u) == 0 && IsRegister(i.Operands[0], Sampler), "Original pipeline requires an unmodified default sampler");
                    RequireValid(source.Samplers.Add(i.Operands[0].Indices[0].Immediate), "Duplicate pipeline sampler declaration");
                }
                else if (op == 106) Require((i.Words[0] & 0x00fff800u) == 0x800u, "Original pipeline global flags require only refactoringAllowed");
                Require(plan.Stage == 2 || op != 92 && op != 93 && op != 94 && op != 143 && op != 117 && op != 118 && op != 119 && op != 19 && op != Cut,
                    "Geometry instruction outside original geometry stage");
            }
            RequireValid(plan.Buffers.All(b => source.Buffers.ContainsKey((uint)b.Register)) && plan.Textures.All(t => source.Textures.ContainsKey((uint)t.Register))
                && plan.Samplers.OrderBy(s => s).Select(s => (uint)s).SequenceEqual(source.Samplers.OrderBy(s => s))
                && plan.StructuredBufferRegister.HasValue == source.StructuredDeclared, "Original pipeline native declaration/metadata closure differs");
            if (plan.Stage == 2)
            {
                var primitive = p.Shader.Instructions.Where(i => i.Opcode == 93).ToArray();
                Require(primitive.Length == 1 && (primitive[0].Words.SequenceEqual(new[] { 0x0100085du })
                    || primitive[0].Words.SequenceEqual(new[] { 0x0100185du })), "Original GS requires its exact point or triangle input primitive");
                ExactDeclaration(p.Shader, 92, 5);
                var maximum = p.Shader.Instructions.Where(i => i.Opcode == 94).ToArray();
                Require(maximum.Length == 1 && maximum[0].Suffix[0] > 0 && maximum[0].Suffix[0] <= 1024, "Original GS maximum output vertex count is invalid");
            }
            return source;
        }

        private static void ExactDeclaration(Shader shader, int opcode, uint control)
        {
            var declarations = shader.Instructions.Where(i => i.Opcode == opcode).ToArray();
            Require(declarations.Length == 1 && declarations[0].Words.SequenceEqual(new[] { 0x01000000u | (uint)opcode | control << 11 }), "Original pipeline declaration differs: " + opcode);
        }

        private static Phase ReadPhase(Source source, Instruction[] instructions, bool hull, int marker = 0)
        {
            var phase = new Phase { Instructions = instructions, Ranges = instructions.Where(i => i.Opcode == 91).ToArray() };
            bool executable = false; bool hasTemps = false, hasInvocationCount = false;
            foreach (var i in instructions)
            {
                int op = i.Opcode;
                if (!DxbcOriginalPipelineFormat.IsDeclaration(op)) { executable = true; continue; }
                RequireValid(!executable, "Original pipeline declaration occurs after executable instructions");
                if (op == DclTemps) { RequireValid(!hasTemps && i.Suffix[0] <= 4096, "Invalid pipeline temporary count"); phase.Temps = i.Suffix[0]; hasTemps = true; continue; }
                // Parse authenticated every immediate-buffer payload and original OOB/index form; these are shader-owned bits.
                if (op == CustomData) continue;
                if (op == DclIndexableTemp) { phase.Indexable.Declare(i.Suffix[0], i.Suffix[1], i.Suffix[2]); continue; }
                if (op == 153)
                { Require(hull && marker == 115 && !hasInvocationCount && i.Suffix[0] > 0 && i.Suffix[0] <= 32, "Original Hull fork count is unsupported"); phase.Invocations = (int)i.Suffix[0]; hasInvocationCount = true; continue; }
                if (op == 91) continue;
                if (op == DclInput || op == DclInputSgv || op == 97 || op >= 98 && op <= 100 || op == DclOutput || op == 102 || op == DclOutputSiv)
                {
                    var o = i.Operands[0]; bool input = op <= 100;
                    RequireValid(o.Modifier == 0 && o.Indices.All(n => n.Relative == null), "Modified pipeline I/O declaration");
                    if (o.Kind == 11)
                    {
                        Require(source.Plan.Stage == 2 && op == DclInput && o.Words.SequenceEqual(new[] { 0xb000u })
                            && !phase.PrimitiveId && source.Program.Inputs.Count(IsPrimitiveId) == 1,
                            "Original GS primitive id lacks its canonical scalar native declaration/signature"); phase.PrimitiveId = true; AddWrite(source.DeclaredInputs, uint.MaxValue, 1); continue;
                    }
                    if (o.Kind == DomainPoint) { Require(source.Plan.Stage == 4 && o.Words.SequenceEqual(new[] { 0x1c072u }) && !phase.DomainPoint, "Invalid original triangle Domain location"); phase.DomainPoint = true; continue; }
                    if (o.Kind == ForkId) { Require(hull && o.Words.SequenceEqual(new[] { 0x17000u }) && !phase.ForkId, "Invalid original Hull invocation id"); phase.ForkId = true; continue; }
                    bool cp = o.Kind == ControlPoint || source.Plan.Stage == 2 && input && o.Kind == Input;
                    uint register = o.Indices.Last().Immediate;
                    if (cp)
                    {
                        int points = source.Plan.Stage == 2 ? (int)(source.Program.Shader.Instructions.Single(v => v.Opcode == 93).Words[0] >> 11 & 31) : 3;
                        Require(input && o.Indices.Length == 2 && o.Indices[0].Immediate == points, "Original pipeline input array differs from its primitive/control-point declaration"); phase.Points = points;
                    }
                    else Require(o.Indices.Length == 1 && (input ? o.Kind == Input || hull && o.Kind == PatchConstant : o.Kind == Output), "Original pipeline I/O register file differs");
                    RequireValid(o.Selection == 0 && register < 32, "Invalid original pipeline I/O mask/register");
                    var signatures = o.Kind == PatchConstant || hull && !input ? source.Program.Patch : input ? source.Program.Inputs : source.Program.Outputs;
                    int mask = signatures.Where(s => s.Register == register).Aggregate(0, (m, s) => m | s.Mask);
                    RequireValid((o.Components & ~mask) == 0, "Original pipeline I/O declaration exceeds its signature");
                    // A compiler can retain an unused VertexID signature without declaring an input.
                    // A real declaration still needs the caller that owns the VertexID contract.
                    if (input && signatures.Any(s => s.Register == register && s.SystemValue == 6 && (s.Mask & o.Components) != 0))
                        Require(source.SourceControls && source.Plan.Stage == 1 && op == 96 && i.Suffix.SequenceEqual(new[] { 6u })
                            && o.Components == 1 && o.Modifier == 0 && o.Indices.All(index => index.Relative == null),
                            "Original source VertexID requires its direct genuine scalar declaration");
                    if (input && source.Plan.Stage == 0 && signatures.Any(s => s.Register == register && s.SystemValue == IsFrontFace && (s.Mask & o.Components) != 0))
                        Require(op == 99 && i.Suffix.Length == 1 && i.Suffix[0] == IsFrontFace,
                            "Original pipeline front face requires its rasterizer-generated declaration");
                    if (input && source.Plan.Stage == 0 && signatures.Any(s => s.Register == register && s.ComponentType == 1 && (s.Mask & o.Components) != 0))
                        Require(op >= 98 && op <= 100 && (i.Words[0] >> 11 & 15) == 1,
                            "Original pipeline integer pixel input requires flat interpolation");
                    if (i.Suffix.Length != 0)
                    {
                        uint system = i.Suffix[0];
                        Require(signatures.Where(s => s.Register == register && (s.Mask & o.Components) != 0).All(s => s.SystemValue == system
                            || hull && system >= 17 && system <= 20 && s.SystemValue == (system == 20 ? 14u : 13u)), "Original pipeline I/O system declaration differs from signature");
                    }
                    AddMask(input ? o.Kind == PatchConstant ? phase.PatchInputs : phase.Inputs : phase.Outputs, register, o.Components);
                    continue;
                }
                Require(op == DclCb || op == 88 || op == 90 || op == 106 || op == DxbcStructuredParticleFormat.DclStructured || source.Plan.Stage == 2 && (op == 92 || op == 93 || op == 94 || op == 143),
                    "Unsupported original pipeline phase declaration " + op);
            }
            phase.Indexable.RequireBudget(phase.Temps);
            foreach (var range in phase.Ranges)
            {
                var o = range.Operands[0];
                Require(hull && marker == 115 && phase.Invocations > 1 && o.Kind == Output && o.Selection == 0 && o.Modifier == 0
                    && o.Indices.Length == 1 && o.Indices[0].Relative == null && range.Suffix[0] > 0
                    && (ulong)o.Indices[0].Immediate + range.Suffix[0] <= 32, "Original Hull index range lacks its bounded fork output ownership");
            }
            foreach (var input in phase.Inputs) AddWrite(source.DeclaredInputs, input.Key, input.Value);
            return phase;
        }

        private static void RunHull(Source source, Source vertex)
        {
            var shader = source.Program.Shader;
            ExactDeclaration(shader, 147, 3); ExactDeclaration(shader, 148, 3); ExactDeclaration(shader, 149, 2);
            var partition = shader.Instructions.Where(i => i.Opcode == 150).ToArray();
            Require(partition.Length == 1 && (partition[0].Words[0] >> 11 & 31) >= 1 && (partition[0].Words[0] >> 11 & 31) <= 4
                && partition[0].Words.Length == 1, "Original Hull partition mode is invalid");
            var topology = shader.Instructions.Where(i => i.Opcode == 151).ToArray();
            Require(topology.Length == 1 && (topology[0].Words.SequenceEqual(new[] { 0x01000897u })
                || topology[0].Words.SequenceEqual(new[] { 0x01001897u }) || topology[0].Words.SequenceEqual(new[] { 0x01002097u })),
                "Original Hull output topology must retain its point or triangle winding declaration");
            Require(shader.Instructions[0].Words.SequenceEqual(new[] { 0x01000071u }) && !shader.Instructions.Any(i => i.Opcode == 114 || i.Opcode == 154),
                "Original Hull requires same-count implicit passthrough and bounded fork/join phases");
            Require(source.Program.Patch.Length >= 4 && source.Program.Patch.Take(4).Select((s, n) => s.Register == n && s.ComponentType == 3 && s.Mask == 1
                && s.SystemValue == (n == 3 ? 14u : 13u) && s.SemanticIndex == (n == 3 ? 0u : (uint)n)
                && s.Name.Equals(n == 3 ? "SV_InsideTessFactor" : "SV_TessFactor", StringComparison.OrdinalIgnoreCase)).All(v => v), "Original Hull triangle patch signature is incomplete");
            var globals = new List<Instruction>(); var bodies = new List<Tuple<int, List<Instruction>>>(); List<Instruction> current = null;
            foreach (var i in shader.Instructions.Skip(1))
            {
                if (i.Opcode == 115 || i.Opcode == 116) { current = new List<Instruction>(); bodies.Add(Tuple.Create(i.Opcode, current)); }
                else if (current != null) current.Add(i);
                else { Require(i.Opcode == DclCb || i.Opcode == 106 || i.Opcode >= 147 && i.Opcode <= 151, "Original Hull shared executable instruction"); globals.Add(i); }
            }
            Require(bodies.Count > 0, "Original Hull contains no patch phases");
            var patchWritten = new Dictionary<uint, int>(); var patchFacts = new Dictionary<ulong, Fact>();
            foreach (var body in bodies)
            {
                var phase = ReadPhase(source, globals.Where(i => i.Opcode == DclCb || i.Opcode == 106).Concat(body.Item2).ToArray(), true, body.Item1);
                Require(phase.ForkId == (phase.Invocations > 1), "Original Hull invocation/count mismatch");
                foreach (var input in phase.PatchInputs) Require(patchWritten.TryGetValue(input.Key, out int mask) && (input.Value & ~mask) == 0, "Original patch read precedes its complete phase write");
                for (uint invocation = 0; invocation < phase.Invocations; invocation++)
                {
                    var result = Execute(source, phase, vertex, patchFacts, invocation);
                    Require(result.Returns.Count > 0 && result.Returns.All(p => p.Exit == Exit.Return), "Original Hull phase has no complete terminal execution");
                    var written = IntersectWrites(result.Returns.Select(p => p.State.Written));
                    foreach (var pair in written) AddWrite(patchWritten, pair.Key, pair.Value);
                    foreach (var path in result.Returns)
                    foreach (var write in path.State.Written)
                    for (int lane = 0; lane < 4; lane++) if ((write.Value & 1 << lane) != 0) patchFacts.Remove(Key(write.Key, lane));
                    MergeFacts(patchFacts, IntersectFacts(result.Returns.Select(p => p.State.Outputs)));
                }
            }
            foreach (var field in source.Program.Patch) Require(patchWritten.TryGetValue(field.Register, out int mask) && (field.Mask & ~mask) == 0, "Original Hull patch field lacks a definite invocation/phase write");
            source.Written = patchWritten; source.OutputFacts = patchFacts;
        }

        private static void Run(Source source, Source producer, Source hull)
        {
            if (source.Plan.Stage == 0 && source.Program.Shader.Instructions.Any(i => i.Opcode == 48))
            {
                // The existing raw pixel proof retains opaque loop/SWITCH/CONTINUE behavior and its native index/read rules.
                // Separately require outputs at every reachable RET without granting any definition to opaque loop/arm writes.
                DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(source.Program.Shader, source.Program.Outputs,
                    DxbcStructuredControlFlow.Create(source.Program.Shader));
                var plan = source.Plan;
                var pixel = D3D11Original2021Source.Preserve(source.Bytes, new Original2021StagePlan(0, plan.Stereo,
                    plan.Buffers, plan.Textures, plan.Samplers, plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer));
                Require(pixel.Success, "Original pipeline opaque pixel control proof: " + string.Join("; ", pixel.Diagnostics));
                foreach (var input in pixel.Report.OriginalInputs)
                {
                    AddWrite(source.Reads, input.Register, input.ConsumedMask);
                    AddWrite(source.DeclaredInputs, input.Register, input.DeclaredMask);
                    if (input.ConsumedMask == 0 || input.SystemValue != RenderTargetArrayIndex
                        && !(input.SystemValue == 0 && input.ComponentType == 1 && input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))) continue;
                    Require(producer != null, "Opaque pixel native input lacks its complete producer");
                    var signature = source.Program.Inputs.Single(v => v.Register == input.Register && v.Name == input.Semantic && v.SemanticIndex == input.SemanticIndex);
                    var output = producer.Program.Outputs.SingleOrDefault(v => SameSemantic(v, signature));
                    int lane = Enumerable.Range(0, 4).Single(v => (signature.Mask & 1 << v) != 0);
                    Require(output != null && producer.OutputFacts.TryGetValue(Key(output.Register, lane), out var fact)
                        && fact.Role == (input.SystemValue == RenderTargetArrayIndex ? Role.Eye : source.Plan.Stereo ? Role.Physical : Role.Logical)
                        && fact.Value == 1u,
                        "Opaque pixel native input lacks the original physical-instance or same-eye producer fact");
                }
                source.Written = source.Program.Outputs.GroupBy(v => v.Register).ToDictionary(g => g.Key,
                    g => g.Aggregate(0, (mask, value) => mask | value.Mask & ~value.UsedMask));
                return;
            }

            var instructions = source.Program.Shader.Instructions;
            if (source.Plan.Stage == 4)
            {
                ExactDeclaration(source.Program.Shader, 147, 3); ExactDeclaration(source.Program.Shader, 149, 2);
                Require(hull != null && SignaturesMatch(hull.Program.Patch, source.Program.Patch), "Original Hull/Domain patch signatures differ");
                instructions = instructions.Where(i => i.Opcode != 147 && i.Opcode != 149).ToArray();
            }
            var phase = ReadPhase(source, instructions, false);
            var result = Execute(source, phase, producer, hull?.OutputFacts, 0);
            Require(result.Returns.Count > 0 && result.Returns.All(p => p.Exit == Exit.Return || source.Plan.Stage == 0 && p.Exit == Exit.Discard), "Original pipeline execution does not terminate");
            var outputs = source.Plan.Stage == 2 ? result.Emits : result.Returns.Where(p => p.Exit == Exit.Return).Select(p => p.State).ToList();
            Require(source.Plan.Stage != 2 || outputs.Count > 0, "Original geometry stage has no reachable emission");
            source.Written = IntersectWrites(outputs.Select(p => p.Written)); source.OutputFacts = IntersectFacts(outputs.Select(p => p.Outputs));
            if (source.Plan.Stage != 2 && outputs.Count > 0)
            foreach (var output in source.Program.Outputs)
                Require(source.Written.TryGetValue(output.Register, out int mask) && (output.Mask & ~output.UsedMask & ~mask) == 0, "Original pipeline output lacks a definite written lane at every return");
            foreach (var input in source.Program.Inputs)
            { source.Reads.TryGetValue(input.Register, out int read); RequireValid((read & input.Mask & ~input.UsedMask) == 0, "Original pipeline consumes a signature lane marked unused"); }
            if (source.SourceControls)
                foreach (var vertexId in source.Program.Inputs.Where(s => s.SystemValue == 6))
                    Require(source.DeclaredInputs.TryGetValue(vertexId.Register, out int declared) && declared == 1
                        && source.Reads.TryGetValue(vertexId.Register, out int consumed) && consumed == 1,
                        "Original source VertexID lacks its exact declared/consumed scalar lane");
            if (source.Plan.Stage == 1 && producer == null || source.Plan.Stage == 4)
                foreach (var layer in source.Program.Outputs.Where(s => s.SystemValue == RenderTargetArrayIndex || s.SystemValue == 5))
                    RequireLayer(source.OutputFacts, layer);
        }

        private sealed class Execution
        {
            internal List<Path> Returns = new List<Path>(); internal List<Values> Emits = new List<Values>();
        }

        private static Execution Execute(Source source, Phase phase, Source producer, Dictionary<ulong, Fact> patchFacts, uint invocation)
        {
            var result = new Execution(); var code = phase.Instructions.Where(i => !DxbcOriginalPipelineFormat.IsDeclaration(i.Opcode)).ToArray();
            Require(code.Length > 0 && code.Last().Opcode == Ret, "Original pipeline phase lacks terminal RET");
            var flow = DxbcStructuredControlFlow.Create(new Shader { Version = source.Program.Shader.Version, Instructions = code });
            int work = 0;
            List<Path> Join(IEnumerable<Values> values)
            {
                var states = values.ToArray();
                var groups = source.SourceControls ? states.GroupBy(state => state.Emitted).Select(group => group.ToArray())
                    : states.Length == 0 ? new Values[0][] : new[] { states };
                var resultPaths = groups.Select(group => new Path(new Values {
                    Temps = IntersectFacts(group.Select(v => v.Temps)), Outputs = IntersectFacts(group.Select(v => v.Outputs)),
                    Written = IntersectWrites(group.Select(v => v.Written)), Emitted = group.Max(v => v.Emitted) })).ToList();
                RequireLimit(resultPaths.Count <= 512, "Original source exact emission partitions exceed the proof budget");
                return resultPaths;
            }
            // For a signed uniform bound the test happens before every unit
            // increment. A counter starting at zero cannot wrap. Forget all facts
            // written by the straight-line body, then check one arbitrary iteration.
            // The remaining facts are invariant even when the loop runs zero times.
            bool TryProveCountedVertexLoop(int at, int close, Values state)
            {
                const int SignedGreaterEqual = 33, BreakIf = 3, IntegerAdd = 30;
                if (source.Plan.Stage != 1 || close <= at + 3 || close - at - 1 > 65536 - work) return false;
                var test = code[at + 1];
                var exit = code[at + 2];
                if (test.Opcode != SignedGreaterEqual || exit.Opcode != BreakIf ||
                    (test.Words[0] & 0x00fff800u) != 0 || (exit.Words[0] & 0x00fff800u) != 0x40000u) return false;
                var counter = test.Operands[1];
                var bound = test.Operands[2];
                if (!Scalar(counter) || Value(counter, 0, state) is not { Role: Role.Constant, Value: 0 } ||
                    bound.Kind != Cb || bound.Selection != 2 || bound.Modifier != 0 || bound.Indices.Length != 2 ||
                    bound.Indices[0].Relative != null || bound.Indices[1].Relative != null ||
                    !Scalar(exit.Operands[0]) || !Writes(test.Operands[0], exit.Operands[0])) return false;
                int writes = 0;
                for (int j = at + 1; j < close; ++j)
                {
                    if (j == at + 2) continue;
                    var op = code[j];
                    int count = DxbcStructuredControlFlow.DestinationCount(op.Opcode);
                    if (count == 0 || op.Operands.Length <= count || op.Opcode == 63) return false;
                    for (int n = 0; n < count; ++n)
                    {
                        var dest = op.Operands[n];
                        if (dest.Kind == Null && count == 2) continue;
                        if (!IsRegister(dest, Temp) || dest.Selection != 0) return false;
                        if (dest.Indices[0].Immediate != counter.Indices[0].Immediate ||
                            (dest.Components & (1 << counter.Components)) == 0) continue;
                        if (++writes > 1 || op.Opcode != IntegerAdd || (op.Words[0] & 0x00fff800u) != 0 ||
                            !Writes(dest, counter) || !Scalar(op.Operands[1]) || !Writes(dest, op.Operands[1]) ||
                            op.Operands[2].Kind != Immediate32 || op.Operands[2].Modifier != 0 ||
                            op.Operands[2].Literals.Length != 1 || op.Operands[2].Literals[0] != 1) return false;
                    }
                }
                if (writes != 1) return false;
                for (int j = at + 1; j < close; ++j)
                for (int n = 0; n < DxbcStructuredControlFlow.DestinationCount(code[j].Opcode); ++n)
                {
                    var dest = code[j].Operands[n];
                    if (dest.Kind == Null) continue;
                    for (int k = 0; k < 4; ++k)
                        if ((dest.Components & (1 << k)) != 0) state.Temps.Remove(Key(dest.Indices[0].Immediate, k));
                }
                var arbitrary = state.Clone();
                for (int j = at + 1; j < close; ++j)
                {
                    RequireLimit(++work <= 65536, "Original pipeline control proof exceeds its bounded work budget");
                    Evaluate(j, arbitrary);
                }
                return true;
                static bool Scalar(Operand value) => IsRegister(value, Temp) && value.Selection == 2 && value.Modifier == 0;
                static bool Writes(Operand dest, Operand value) => IsRegister(dest, Temp, value.Indices[0].Immediate)
                    && dest.Selection == 0 && dest.Components == (1 << value.Components);
            }

            List<Path> Block(int start, int end, Values state)
            {
                var active = new List<Path> { new Path(state) }; var completed = new List<Path>();
                for (int at = start; at < end && active.Count > 0; at++)
                {
                    RequireLimit(++work <= 65536 && active.Count + completed.Count <= 512, "Original pipeline control proof exceeds its bounded work budget");
                    var i = code[at]; int op = i.Opcode;
                    if (op == Switch)
                    {
                        if (source.SourceControls)
                        {
                            int sourceClose = flow.Ends[at]; var next = new List<Path>();
                            RequireLimit(flow.Successors[at].Length <= 512, "Original source SWITCH exceeds its bounded arm budget");
                            foreach (var path in active)
                            {
                                Evaluate(at, path.State); var value = Value(i.Operands[0], 0, path.State);
                                var sourceLabels = flow.Successors[at]; IEnumerable<int> targets = sourceLabels;
                                if (value != null && value.Role == Role.Constant)
                                {
                                    var cases = sourceLabels.Where(label => label < sourceClose && code[label].Opcode == Case
                                        && code[label].Operands[0].Literals[0] == value.Value).ToArray();
                                    targets = cases.Length != 0 ? cases : sourceLabels.Where(label => label > sourceClose || code[label].Opcode == Default);
                                }
                                foreach (int target in targets.Select(label => {
                                    while (label < sourceClose && (code[label].Opcode == Case || code[label].Opcode == Default)) label++;
                                    return label; }).Distinct())
                                {
                                    if (target >= sourceClose) { next.Add(new Path(path.State.Clone())); continue; }
                                    int finish = sourceLabels.Where(label => label >= target && label < sourceClose).DefaultIfEmpty(sourceClose).Min();
                                    var outcomes = Block(target, finish, path.State.Clone());
                                    Require(finish == sourceClose || outcomes.All(outcome => outcome.Exit != Exit.Next),
                                        "Original source SWITCH contains nonempty label fallthrough");
                                    RequireLimit(next.Count + completed.Count + outcomes.Count <= 512,
                                        "Original source SWITCH paths exceed the proof budget");
                                    next.AddRange(outcomes.Select(outcome => outcome.Exit == Exit.Break ? new Path(outcome.State) : outcome));
                                }
                            }
                            completed.AddRange(next.Where(path => path.Exit != Exit.Next));
                            var states = next.Where(path => path.Exit == Exit.Next).Select(path => path.State).ToArray();
                            active = Join(states);
                            at = sourceClose; continue;
                        }
                        Require(source.Plan.Stage == 0, "Complete terminal SWITCH proof is limited to the original pixel stage");
                        int close = flow.Ends[at]; var labels = flow.Successors[at];
                        RequireLimit(labels.Length <= 512, "Original pixel SWITCH exceeds its bounded arm budget");
                        Require(labels.Length > 0 && labels.All(label => label > at && label < close
                            && (code[label].Opcode == Case || code[label].Opcode == Default))
                            && labels.Count(label => code[label].Opcode == Default) == 1,
                            "Original pixel terminal SWITCH requires an exhaustive DEFAULT and exact label entries");
                        foreach (var path in active)
                        {
                            Evaluate(at, path.State);
                            foreach (int label in labels)
                            {
                                int body = label + 1; while (body < close && (code[body].Opcode == Case || code[body].Opcode == Default)) body++;
                                int finish = labels.Where(next => next >= body).DefaultIfEmpty(close).Min();
                                var arms = Block(body, finish, path.State.Clone());
                                Require(arms.Count > 0 && arms.All(arm => arm.Exit == Exit.Return || arm.Exit == Exit.Discard),
                                    "Original pixel SWITCH arm must terminate before another label or switch exit");
                                RequireLimit(completed.Count + arms.Count <= 512, "Original pixel SWITCH terminal paths exceed the proof budget");
                                completed.AddRange(arms);
                            }
                        }
                        active.Clear(); at = close; continue;
                    }
                    if (op == 31)
                    {
                        int close = flow.Ends[at], alternate = -1;
                        for (int n = at + 1; n < close; n++) { if (code[n].Opcode == 31 || code[n].Opcode == 48 || source.SourceControls && code[n].Opcode == Switch) n = flow.Ends[n]; else if (code[n].Opcode == 18) { alternate = n; break; } }
                        var next = new List<Path>();
                        foreach (var path in active)
                        {
                            Evaluate(at, path.State);
                            bool? condition = source.UniformExit != null && i.Offset == source.UniformExit.BranchOffset
                                ? false : Condition(Value(i.Operands[0], 0, path.State), i);
                            if (condition != false) next.AddRange(Block(at + 1, alternate < 0 ? close : alternate, path.State.Clone()));
                            if (condition != true) next.AddRange(alternate < 0 ? new[] { new Path(path.State.Clone()) } : Block(alternate + 1, close, path.State.Clone()));
                        }
                        completed.AddRange(next.Where(p => p.Exit != Exit.Next));
                        var converged = next.Where(p => p.Exit == Exit.Next).Select(p => p.State).ToArray();
                        // Opaque branch values remain unknown. Retain only facts and writes true on every continuing arm;
                        // strict mode keeps a conservative maximum; source termination keeps separate exact counts. Each arm was checked above.
                        active = Join(converged);
                        at = close; continue;
                    }
                    if (op == 48)
                    {
                        int close = flow.Ends[at]; var loop = active; var after = new List<Path>();
                        if (loop.Count == 1 && TryProveCountedVertexLoop(at, close, loop[0].State))
                        {
                            at = close;
                            continue;
                        }
                        for (int iteration = 0; loop.Count > 0; iteration++)
                        {
                            RequireLimit(iteration < 64, "Original pipeline loop has no proved finite source bound");
                            var outcomes = loop.SelectMany(p => Block(at + 1, close, p.State)).ToList();
                            completed.AddRange(outcomes.Where(p => p.Exit == Exit.Return || p.Exit == Exit.Discard));
                            after.AddRange(outcomes.Where(p => p.Exit == Exit.Break).Select(p => new Path(p.State)));
                            loop = outcomes.Where(p => p.Exit == Exit.Next || source.SourceControls && p.Exit == Exit.Continue).ToList();
                        }
                        active = after; at = close; continue;
                    }
                    var continuing = new List<Path>();
                    foreach (var path in active)
                    {
                        if (op == Ret) { completed.Add(new Path(path.State, Exit.Return)); continue; }
                        if (source.SourceControls && op == Continue) { completed.Add(new Path(path.State, Exit.Continue)); continue; }
                        if (op == 63)
                        {
                            Require(source.Plan.Stage == 2, "Conditional return outside qualified original geometry stage");
                            Evaluate(at, path.State); bool? condition = Condition(Value(i.Operands[0], 0, path.State), i);
                            if (condition != false) completed.Add(new Path(path.State.Clone(), Exit.Return));
                            if (condition != true) continuing.Add(path); continue;
                        }
                        if (op == Break || op == 3 || op == 13)
                        {
                            Require(op != 13 || source.Plan.Stage == 0, "Discard outside original fragment stage");
                            if (op != Break) Evaluate(at, path.State);
                            bool? condition = op == Break ? true : Condition(Value(i.Operands[0], 0, path.State), i);
                            if (condition != false) completed.Add(new Path(path.State.Clone(), op == 13 ? Exit.Discard : Exit.Break));
                            if (condition != true) continuing.Add(path);
                            continue;
                        }
                        if (op == 19 || op == 117 || op == 119)
                        {
                            Require(source.Plan.Stage == 2, "Emit outside original geometry stage");
                            foreach (var output in source.Program.Outputs) Require(path.State.Written.TryGetValue(output.Register, out int mask)
                                && (output.Mask & ~output.UsedMask & ~mask) == 0, "Original GS output is not definite at every EMIT");
                            var position = source.Program.Outputs.Where(s => s.SystemValue == Position).ToArray();
                            Require(position.Length == 1 && path.State.Written.TryGetValue(position[0].Register, out int positionMask) && (positionMask & 15) == 15, "Original GS EMIT lacks complete position");
                            if (source.Plan.Stereo)
                            {
                                var layer = source.Program.Outputs.Where(s => s.SystemValue == RenderTargetArrayIndex).ToArray();
                                Require(layer.Length == 1, "Original SPI GS EMIT lacks one layer output"); RequireLayer(path.State.Outputs, layer[0]);
                            }
                            int maximum = (int)source.Program.Shader.Instructions.Single(v => v.Opcode == 94).Suffix[0];
                            Require(++path.State.Emitted <= maximum, "Original GS cannot prove its declared maximum output count for every source control-flow path");
                            result.Emits.Add(path.State.Clone());
                            // D3D11 ends this invocation immediately after including its Nth output vertex.
                            // Preserve separate exact counts: another arm may not have reached that boundary.
                            if (source.SourceControls && path.State.Emitted == maximum)
                            { completed.Add(new Path(path.State, Exit.Return)); continue; }
                            // D3D11 EMIT invalidates every output register, including routing lanes.
                            path.State.Written.Clear(); path.State.Outputs.Clear(); continuing.Add(path); continue;
                        }
                        if (op == Cut || op == 118) { continuing.Add(path); continue; }
                        Require(op != Continue && op != 18 && op != 21 && op != 22 && !DxbcStructuredControlFlow.IsSwitchToken(op), "Unsupported original pipeline control instruction");
                        Evaluate(at, path.State); continuing.Add(path);
                    }
                    active = continuing;
                }
                completed.AddRange(active); return completed;
            }

            Fact Value(Operand operand, int lane, Values state)
            {
                if (operand.Modifier != 0) return null;
                int component = operand.Selection == 2 ? operand.Components : operand.Selection == 1 ? operand.Components >> (2 * lane) & 3 : lane;
                if (operand.Kind == Immediate32) return new Fact(Role.Constant, operand.Literals[operand.Literals.Length == 1 ? 0 : lane]);
                if (IsRegister(operand, Temp)) return state.Temps.TryGetValue(Key(operand.Indices[0].Immediate, component), out var temporary) ? temporary : null;
                if (operand.Kind == ForkId) return phase.ForkId ? new Fact(Role.Constant, invocation) : null;
                if (operand.Kind == PatchConstant) return patchFacts != null && patchFacts.TryGetValue(Key(operand.Indices[0].Immediate, component), out var patch) ? patch : null;
                if (operand.Kind == Cb && source.Plan.BaseBuffer == operand.Indices[0].Immediate && operand.Indices[1].Immediate == 0
                    && operand.Indices.All(n => n.Relative == null) && component == 0) return new Fact(Role.Base);
                if (operand.Kind != Input && operand.Kind != ControlPoint) return null;
                uint register = operand.Indices.Last().Immediate;
                var signature = source.Program.Inputs.SingleOrDefault(s => s.Register == register && (s.Mask & 1 << component) != 0);
                if (signature == null) return null;
                if (source.Plan.Stage == 1 && signature.SystemValue == InstanceId) return new Fact(source.Plan.Stereo ? Role.Physical : Role.Logical);
                if (producer == null) return null;
                var origin = producer.Program.Outputs.SingleOrDefault(s => SameSemantic(s, signature));
                int producerComponent = origin != null && signature.SystemValue == RenderTargetArrayIndex
                    && origin.SystemValue == RenderTargetArrayIndex && signature.ComponentType == 1 && origin.ComponentType == 1
                    ? Enumerable.Range(0, 4).Single(lane => (origin.Mask & 1 << lane) != 0) : component;
                return origin != null && producer.OutputFacts.TryGetValue(Key(origin.Register, producerComponent), out var fact) ? fact : null;
            }

            uint Index(OperandIndex index, Values state)
            {
                if (index.Relative == null) return index.Immediate;
                var relative = Value(index.Relative, 0, state);
                Require(relative?.Role == Role.Constant && (ulong)relative.Value + index.Immediate <= uint.MaxValue, "Original pipeline relative control-point/output index lacks an exact bounded integer definition");
                return relative.Value + index.Immediate;
            }

            void Evaluate(int at, Values state)
            {
                var instruction = code[at];
                int op = instruction.Opcode, destinations = op == 63 ? 0 : DxbcStructuredControlFlow.DestinationCount(op);
                Require(op != DerivRtx && op != DerivRty && op != DerivRtxCoarse && op != DerivRtyCoarse && op != 123 && op != 125
                    || source.Plan.Stage == 0, "Derivatives outside original pixel stage");
                Require(op != 69 && op != 71 && op != SampleB || source.Plan.Stage == 0, "Implicit sampling outside original pixel stage");
                if (!ValidateUnchangedSourceTexture3DLoad(source, instruction))
                    DxbcTextureAccess.Validate(instruction, source.Textures, source.Plan.Textures);
                if (op == DxbcStructuredParticleFormat.LoadStructured)
                {
                    DxbcStructuredParticleFormat.OriginalSourceOperandStart(instruction.Words);
                    Require(DxbcStructuredParticleFormat.OriginalSourceStride(instruction.Words) == source.Plan.StructuredBufferByteStride,
                        "Original pipeline structured load stride differs from its declaration");
                    var index = instruction.Operands[1]; var offset = instruction.Operands[2]; var resource = instruction.Operands[3];
                    var fact = Value(index, 0, state);
                    Require(source.StructuredDeclared && index.Selection == 2 && index.Modifier == 0 && fact?.Role == Role.Object && fact.Value == 1
                        && offset.Kind == Immediate32 && offset.Modifier == 0 && offset.Literals.Length == 1 && offset.Literals[0] % 4 == 0
                        && resource.Modifier == 0 && resource.Selection == 1 && IsRegister(resource, Resource, (uint)source.Plan.StructuredBufferRegister.Value),
                        "Original pipeline structured read lacks unchanged B+V and static field offset");
                    for (int lane = 0; lane < 4; lane++) if ((instruction.Operands[0].Components & 1 << lane) != 0)
                        Require((ulong)offset.Literals[0] + 4u * (uint)(resource.Components >> (2 * lane) & 3) < (ulong)source.Plan.StructuredBufferByteStride,
                            "Original pipeline structured read exceeds its exact record stride");
                    source.StructuredLoads++;
                }
                var produced = new Fact[instruction.Operands.Length, 4];
                for (int lane = 0; lane < 4; lane++)
                {
                    if (destinations == 1 && instruction.Operands.Length >= 2)
                        produced[0, lane] = Arithmetic(op, instruction, lane, o => Value(o, lane, state));
                    else if (op == Imul && instruction.Operands[0].Words.SequenceEqual(new[] { (uint)Null << 12 })
                        && (instruction.Words[0] & 0x00fff800u) == 0)
                    {
                        var value = Value(instruction.Operands[2], lane, state); var scale = Value(instruction.Operands[3], lane, state);
                        if (value?.Role == Role.Object && scale?.Role == Role.Constant && scale.Value > 0
                            && (ulong)value.Value * scale.Value <= 2048)
                            produced[1, lane] = new Fact(Role.Object, value.Value * scale.Value);
                    }
                    else if (op == Udiv)
                    {
                        var a = Value(instruction.Operands[2], lane, state); var b = Value(instruction.Operands[3], lane, state);
                        if (a?.Role == Role.Constant && b?.Role == Role.Constant && b.Value != 0)
                        { produced[0, lane] = new Fact(Role.Constant, a.Value / b.Value); produced[1, lane] = new Fact(Role.Constant, a.Value % b.Value); }
                    }
                }
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var operand = instruction.Operands[position]; bool destination = position < destinations;
                    Require(operand.Kind != IndexableTemp || op == Mov, "Original pipeline indexable temporary access requires MOV");
                    Require(destination ? operand.Kind == Temp || operand.Kind == Output || operand.Kind == IndexableTemp || operand.Kind == Null && (op == Imul || op == Udiv || op == 77)
                        : operand.Kind == Temp || operand.Kind == IndexableTemp || operand.Kind == Input || operand.Kind == ControlPoint || operand.Kind == PatchConstant || operand.Kind == DomainPoint
                            || operand.Kind == ForkId || operand.Kind == 11 || operand.Kind == Cb || operand.Kind == ImmediateCb || operand.Kind == Immediate32 || operand.Kind == Resource || operand.Kind == Sampler,
                        "Unsupported original pipeline operand register file");
                    Require(destination ? operand.Kind == Null || operand.Selection == 0 && operand.Modifier == 0
                        : operand.Kind == Immediate32 || operand.Kind == Resource || operand.Kind == Sampler || operand.Kind == ForkId || operand.Kind == 11 && operand.Words.SequenceEqual(new[] { 0xb001u }) || operand.Selection == 1 || operand.Selection == 2,
                        "Invalid original pipeline operand selection");
                    int mask = destination ? operand.Components : ReadMask(instruction, position, source.Plan.Textures);
                    foreach (var nested in operand.Walk())
                    {
                        if (nested.Kind == Temp) RequireValid(IsRegister(nested, Temp) && nested.Indices[0].Immediate < phase.Temps, "Undeclared original pipeline temporary");
                        else if (nested.Kind == IndexableTemp)
                        {
                            RequireValid(phase.Indexable.Banks.TryGetValue(nested.Indices[0].Immediate, out var bank), "Undeclared original pipeline indexable temporary bank");
                            Require(nested.Indices[1].Relative != null || nested.Indices[1].Immediate < bank.Item1,
                                "Original pipeline static indexable temporary access is out of bounds");
                            Require((mask & ~bank.Item2) == 0, "Original pipeline indexable temporary access includes undeclared components");
                            // Native shader-local dynamic/OOB behavior is unchanged; bank loads never establish index or eye facts.
                        }
                        else if (nested.Kind == Input || nested.Kind == ControlPoint)
                        {
                            uint register = nested.Indices.Last().Immediate;
                            RequireValid(phase.Inputs.TryGetValue(register, out int declared) && (mask & ~declared) == 0, "Original pipeline read includes undeclared input lanes");
                            if (nested.Indices.Length == 2) Require(Index(nested.Indices[0], state) < phase.Points, "Original control-point/geometry index is out of bounds");
                            else Require(source.Plan.Stage == 0 || source.Plan.Stage == 1, "Unexpected ordinary input in original middle stage");
                            AddWrite(source.Reads, register, mask);
                            Require(source.Plan.Stage != 0 || source.AllowScreenPositionReads || !source.Program.Inputs.Any(s => s.Register == register && s.SystemValue == Position && (mask & 3) != 0),
                                "Original pipeline fragment x/y requires the unavailable exact source viewport service");
                        }
                        else if (nested.Kind == PatchConstant) Require(phase.PatchInputs.TryGetValue(nested.Indices[0].Immediate, out int patchMask) && (mask & ~patchMask) == 0, "Original patch read is undeclared");
                        else if (nested.Kind == DomainPoint) Require(phase.DomainPoint && (mask & ~7) == 0, "Undeclared triangle Domain location read");
                        else if (nested.Kind == ForkId) Require(phase.ForkId, "Undeclared Hull invocation id");
                        else if (nested.Kind == 11)
                        { Require(phase.PrimitiveId && nested.Indices.Length == 0 && nested.Modifier == 0
                            && nested.Words.SequenceEqual(new[] { 0xb001u }), "Undeclared or modified original GS primitive id"); AddWrite(source.Reads, uint.MaxValue, 1); }
                        else if (nested.Kind == Output)
                        {
                            uint register = Index(nested.Indices[0], state);
                            Require(phase.Outputs.TryGetValue(register, out int declared) && (mask & ~declared) == 0, "Original pipeline writes undeclared output lanes");
                            if (nested.Indices[0].Relative != null) Require(phase.Ranges.Any(r => r.Operands[0].Kind == Output && r.Operands[0].Indices[0].Immediate == nested.Indices[0].Immediate
                                && register >= r.Operands[0].Indices[0].Immediate && register - r.Operands[0].Indices[0].Immediate < r.Suffix[0]
                                && (mask & ~r.Operands[0].Components) == 0), "Original Hull output index exceeds its declared range");
                        }
                        else if (nested.Kind == Resource) RequireValid(IsRegister(nested, Resource) && (source.Textures.ContainsKey(nested.Indices[0].Immediate) || source.StructuredDeclared && op == DxbcStructuredParticleFormat.LoadStructured
                            && nested.Indices[0].Immediate == source.Plan.StructuredBufferRegister), "Undeclared original pipeline resource");
                        else if (nested.Kind == Sampler) RequireValid(IsRegister(nested, Sampler) && source.Samplers.Contains(nested.Indices[0].Immediate), "Undeclared original pipeline sampler");
                        else if (nested.Kind == Cb)
                        {
                            Require(nested == operand && !destination && nested.Indices[0].Relative == null, "Nested/written original pipeline buffer operand");
                            var buffer = source.Plan.Buffers.SingleOrDefault(b => b.Register == nested.Indices[0].Immediate);
                            source.Buffers.TryGetValue(nested.Indices[0].Immediate, out var declaration);
                            RequireValid(buffer != null && declaration != null, "Undeclared original pipeline buffer");
                            uint row = nested.Indices[1].Immediate; var relative = nested.Indices[1].Relative;
                            if (source.Plan.BaseBuffer == buffer.Register)
                                Require(relative == null && row == 0 && mask == 1 && op == 30 && instruction.Operands.Skip(1).Any(o => Value(o, 0, state)?.Role == Role.Logical), "Original instance base read lacks its logical-input addition");
                            if (relative == null)
                            {
                                Require(source.Plan.StereoBuffer != buffer.Register || IsSymmetricCameraPositionAdd(instruction,
                                    source.Plan.StereoBuffer, source.Plan.Buffers, source.Plan.StereoBanks, source.Plan.Textures)
                                    || PermitsCameraMidpointRead(buffer),
                                    "Original stereo camera read lacks a same-eye index or exact binocular camera expression");
                                CheckRow(row); continue;
                            }
                            Require(declaration.Item2, "Original relative buffer read lacks a dynamic declaration");
                            var fact = Value(relative, 0, state);
                            if (source.Plan.StereoBuffer == buffer.Register)
                            {
                                var bank = source.Plan.StereoBanks.SingleOrDefault(b => row >= b.SourceRow && row < b.SourceRow + b.RowCount / 2);
                                Require(bank != null && fact?.Role == Role.Eye && fact.Value == bank.RowCount / 2, "Original camera read lacks its exact same-eye bank index");
                                CheckRow(row); CheckRow(row + fact.Value); if (bank.SourceRow == 24 && bank.RowCount == 8) source.VpReads++;
                            }
                            else if (buffer.ElementStrideRows != 0)
                            {
                                Require(fact?.Role == Role.Object && fact.Value == buffer.ElementStrideRows && row < fact.Value, "Original instance array read lacks exact native base/logical stride");
                                CheckRow(row); CheckRow(row + fact.Value);
                            }
                            else
                            { Require(fact?.Role == Role.Constant, "Original private buffer index has no bounded integer definition"); CheckRow(checked(row + fact.Value)); }
                            void CheckRow(uint actual)
                            { Require(actual < declaration.Item1 && actual < buffer.Rows && (mask & ~buffer.ReadableMasks[(int)actual]) == 0, "Original pipeline buffer read exceeds declared fields or reads padding"); }
                        }
                    }
                }
                for (int position = 0; position < destinations; position++)
                {
                    var output = instruction.Operands[position]; if (output.Kind == Null || output.Kind == IndexableTemp) continue;
                    uint register = output.Kind == Output ? Index(output.Indices[0], state) : output.Indices[0].Immediate;
                    if (output.Kind == Output) AddWrite(state.Written, register, output.Components);
                    var target = output.Kind == Output ? state.Outputs : state.Temps;
                    for (int lane = 0; lane < 4; lane++) if ((output.Components & 1 << lane) != 0)
                    { target.Remove(Key(register, lane)); if (produced[position, lane] != null) target[Key(register, lane)] = produced[position, lane]; }
                }
                bool PermitsCameraMidpointRead(Original2021Buffer buffer)
                    => op == Add && at + 1 < code.Length && DxbcOriginalBinocularCameraExpression.IsCameraPositionMidpoint(
                            instruction, code[at + 1], buffer, source.Plan.StereoBanks)
                        || op == Mad && at > 0 && DxbcOriginalBinocularCameraExpression.IsCameraPositionMidpoint(
                            code[at - 1], instruction, buffer, source.Plan.StereoBanks);
            }
            result.Returns = Block(0, code.Length, new Values());
            Require(!source.StructuredDeclared || source.StructuredLoads > 0, "Original pipeline structured declaration has no proved read");
            return result;
        }

        internal static bool IsSymmetricCameraPositionAdd(Instruction instruction, int? stereoBuffer,
            IReadOnlyList<Original2021Buffer> buffers, IReadOnlyList<StereoRowMapping> banks, IReadOnlyList<TextureSlot> textures)
        {
            if (instruction.Words[0] != 0x09000000u || instruction.Operands.Length != 3 || !stereoBuffer.HasValue) return false;
            var a = instruction.Operands[1]; var b = instruction.Operands[2];
            if (a.Kind != Cb || b.Kind != Cb || a.Modifier != 0 || b.Modifier != 0 || a.Words[0] != b.Words[0]
                || a.Indices.Length != 2 || b.Indices.Length != 2 || a.Indices.Concat(b.Indices).Any(index => index.Relative != null)
                || a.Indices[0].Immediate != stereoBuffer || b.Indices[0].Immediate != stereoBuffer) return false;
            uint first = Math.Min(a.Indices[1].Immediate, b.Indices[1].Immediate);
            uint second = Math.Max(a.Indices[1].Immediate, b.Indices[1].Immediate);
            var fields = banks.Where(bank => !bank.IdentityScaleOffset && bank.SourceRow == bank.TargetRow
                && (bank.RowCount == 2 || bank.RowCount == 8) && first >= bank.SourceRow
                && first < bank.SourceRow + bank.RowCount / 2 && second == first + bank.RowCount / 2).ToArray();
            if (fields.Length != 1) return false;
            var buffer = buffers.Single(bank => bank.Register == stereoBuffer);
            int mask = ReadMask(instruction, 1, textures);
            // Retain the authored ADD of corresponding native field lanes, including its rounding.
            // Both eyes' original words remain required; this establishes no eye or integer-index fact.
            return mask != 0 && mask == ReadMask(instruction, 2, textures) && second < buffer.Rows
                && buffer.ElementStrideRows == 0 && !buffer.PreserveOriginalView
                && buffer.ReadableMasks[(int)first] == buffer.ReadableMasks[(int)second]
                && (mask & ~buffer.ReadableMasks[(int)first]) == 0;
        }

        private static Fact Arithmetic(int op, Instruction i, int lane, Func<Operand, Fact> value)
        {
            if ((i.Words[0] & 0x00fff800u) != 0) return null;
            Fact a = i.Operands.Length > 1 ? value(i.Operands[1]) : null, b = i.Operands.Length > 2 ? value(i.Operands[2]) : null;
            if (op == Mov) return a;
            if (op == 55 && a?.Role == Role.Constant) return value(i.Operands[a.Value != 0 ? 2 : 3]);
            if (op == And)
            {
                if (a?.Role == Role.Constant && b?.Role == Role.Physical && a.Value == b.Value || b?.Role == Role.Constant && a?.Role == Role.Physical && b.Value == a.Value)
                    return new Fact(Role.Eye, a.Role == Role.Constant ? a.Value : b.Value);
                if (a?.Role == Role.Constant && b?.Role == Role.Eye && a.Value == b.Value || b?.Role == Role.Constant && a?.Role == Role.Eye && b.Value == a.Value)
                    return new Fact(Role.Eye, a.Role == Role.Constant ? a.Value : b.Value);
            }
            if (op == 85 && a?.Role == Role.Physical && a.Value == 1 && b?.Role == Role.Constant && b.Value == 1) return new Fact(Role.Logical);
            if (op == 30 && (a?.Role == Role.Logical && b?.Role == Role.Base || b?.Role == Role.Logical && a?.Role == Role.Base)) return new Fact(Role.Object);
            if (op == Ishl && a != null && (a.Role == Role.Eye || a.Role == Role.Object || a.Role == Role.Physical)
                && b?.Role == Role.Constant && b.Value < 12 && (ulong)a.Value << (int)b.Value <= 2048)
                return new Fact(a.Role, a.Value << (int)b.Value);
            if (op == Bfi && i.Operands.Length == 5)
            {
                var width = a; var offset = b; var source = value(i.Operands[3]); var zero = value(i.Operands[4]);
                if (width?.Role == Role.Constant && (width.Value & 31) == 1 && offset?.Role == Role.Constant && (offset.Value & 31) < 12
                    && source?.Role == Role.Physical && source.Value == 1 && zero?.Role == Role.Constant && zero.Value == 0)
                    return new Fact(Role.Eye, 1u << (int)(offset.Value & 31));
            }
            if (a?.Role != Role.Constant || b?.Role != Role.Constant) return null;
            uint x = a.Value, y = b.Value;
            if (op == 30) return new Fact(Role.Constant, unchecked(x + y));
            if (op == And) return new Fact(Role.Constant, x & y);
            if (op == Ishl) return new Fact(Role.Constant, x << (int)(y & 31));
            if (op == 85) return new Fact(Role.Constant, x >> (int)(y & 31));
            if (op == 79) return new Fact(Role.Constant, x < y ? uint.MaxValue : 0);
            if (op == 80) return new Fact(Role.Constant, x >= y ? uint.MaxValue : 0);
            if (op == Ilt) return new Fact(Role.Constant, (int)x < (int)y ? uint.MaxValue : 0);
            if (op == 33) return new Fact(Role.Constant, (int)x >= (int)y ? uint.MaxValue : 0);
            if (op == Ieq) return new Fact(Role.Constant, x == y ? uint.MaxValue : 0);
            if (op == Ine) return new Fact(Role.Constant, x != y ? uint.MaxValue : 0);
            return null;
        }

        private static bool? Condition(Fact value, Instruction instruction)
            => value?.Role == Role.Constant ? (bool?)((value.Value != 0) == ((instruction.Words[0] & 0x40000u) != 0)) : null;

        private static bool ValidateUnchangedSourceTexture3DLoad(Source source, Instruction instruction)
        {
            if (!source.SourceControls || instruction.Opcode != 45) return false;
            var operands = instruction.Operands;
            if (operands.Length != 3 || !IsRegister(operands[2], Resource) || operands[2].Modifier != 0
                || operands[2].Selection != 1 || !source.Textures.TryGetValue(operands[2].Indices[0].Immediate, out int dimension)
                || dimension != 5) return false;

            var coordinate = operands[1];
            Require((coordinate.Kind == Temp || coordinate.Kind == Input || coordinate.Kind == Cb
                    || coordinate.Kind == Immediate32 && coordinate.Literals.Length == 4) && coordinate.Modifier == 0,
                "Original Texture3D LD requires unmodified integer register or four-word literal coordinates");
            var texture = source.Plan.Textures.SingleOrDefault(slot => slot.Register == operands[2].Indices[0].Immediate);
            Require(texture != null && texture.Dimension == 5 && !texture.StereoArray,
                "Original Texture3D LD must retain its exact unchanged non-array resource binding");
            return true;
        }

        internal static int ReadMask(Instruction instruction, int position, IReadOnlyList<TextureSlot> textures)
        {
            var o = instruction.Operands[position]; if (o.Selection == 2) return 1 << o.Components;
            if (o.Kind == Immediate32 || o.Kind == Resource || o.Kind == Sampler) return 0;
            if (o.Kind == ForkId || o.Kind == 11) return 1;
            Require(o.Selection == 1, "Original pipeline source requires a scalar or swizzle");
            int op = instruction.Opcode, active = op == Switch || op == 31 || op == 3 || op == 13 || op == 63 ? 1 : op == 15 ? 3 : op == Dp3 ? 7 : op == 17 ? 15 : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (op == Imul || op == Udiv || op == 77) active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            if (op == 45 && position == 1)
            {
                int register = checked((int)instruction.Operands[2].Indices[0].Immediate);
                var texture = textures.Single(slot => slot.Register == register);
                // Texture3D LD consumes xyz and mip w; Texture2D LD consumes xy and mip w.
                active = texture.Dimension == 5 ? 15 : 11;
            }
            else active = DxbcTextureAccess.ActiveSourceMask(instruction, position, active, textures);
            int mask = 0; for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (o.Components >> (2 * lane) & 3); return mask;
        }
        private static void Link(Source producer, SignatureElement[] inputs, Dictionary<uint, int> consumed)
        {
            foreach (var input in inputs)
            {
                if (IsPrimitiveId(input) || input.SystemValue == IsFrontFace) continue;
                consumed.TryGetValue(input.Register, out int read); read &= input.Mask; if (read == 0) continue;
                var origins = producer.Program.Outputs.Where(s => SameSemantic(s, input)).ToArray();
                int producerMask = origins.Length == 1 && input.SystemValue == RenderTargetArrayIndex
                    && input.ComponentType == 1 && origins[0].ComponentType == 1 ? origins[0].Mask : read;
                Require(origins.Length == 1 && origins[0].SystemValue == input.SystemValue && origins[0].ComponentType == input.ComponentType
                    && (producerMask & ~origins[0].Mask) == 0 && (producerMask & origins[0].UsedMask) == 0
                    && producer.Written.TryGetValue(origins[0].Register, out int written) && (producerMask & ~written) == 0,
                    "Original pipeline consumed signature lacks a definite matching producer");
            }
        }
        private static bool IsPrimitiveId(SignatureElement s) => s.Register == uint.MaxValue && s.SemanticIndex == 0 && s.SystemValue == 7
            && s.ComponentType == 1 && s.Mask == 1 && s.Name.Equals("SV_PrimitiveID", StringComparison.OrdinalIgnoreCase);
        private static bool SameSemantic(SignatureElement a, SignatureElement b) => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && a.SemanticIndex == b.SemanticIndex;
        private static bool SignaturesMatch(SignatureElement[] a, SignatureElement[] b)
            => a.Length == b.Length && a.Zip(b, (x, y) => SameSemantic(x, y) && x.SystemValue == y.SystemValue && x.ComponentType == y.ComponentType && x.Register == y.Register && x.Mask == y.Mask).All(v => v);
        private static Dictionary<uint, int> SignatureMasks(IEnumerable<SignatureElement> signature) => signature.GroupBy(s => s.Register).ToDictionary(g => g.Key, g => g.Aggregate(0, (m, s) => m | s.Mask));
        private static ulong Key(uint register, int lane) => (ulong)register * 4 + (uint)lane;
        private static void AddMask(Dictionary<uint, int> masks, uint register, int mask)
        { masks.TryGetValue(register, out int old); RequireValid((old & mask) == 0, "Overlapping original pipeline declaration"); masks[register] = old | mask; }
        private static void AddWrite(Dictionary<uint, int> masks, uint register, int mask) { masks.TryGetValue(register, out int old); masks[register] = old | mask; }
        private static Dictionary<uint, int> IntersectWrites(IEnumerable<Dictionary<uint, int>> values)
        {
            var rows = values.ToArray(); if (rows.Length == 0) return new Dictionary<uint, int>();
            return rows[0].ToDictionary(v => v.Key, v => rows.Skip(1).Aggregate(v.Value, (mask, row) => row.TryGetValue(v.Key, out int other) ? mask & other : 0));
        }
        private static Dictionary<ulong, Fact> IntersectFacts(IEnumerable<Dictionary<ulong, Fact>> values)
        {
            var rows = values.ToArray(); if (rows.Length == 0) return new Dictionary<ulong, Fact>();
            return rows[0].Where(v => rows.Skip(1).All(row => row.TryGetValue(v.Key, out var other) && v.Value.Same(other))).ToDictionary(v => v.Key, v => v.Value);
        }
        private static void MergeFacts(Dictionary<ulong, Fact> target, Dictionary<ulong, Fact> source)
        { foreach (var value in source) { if (!target.TryGetValue(value.Key, out var old) || old.Same(value.Value)) target[value.Key] = value.Value; else target.Remove(value.Key); } }
        private static void RequireLayer(Dictionary<ulong, Fact> values, SignatureElement layer)
        {
            int lane = Enumerable.Range(0, 4).Single(n => (layer.Mask & 1 << n) != 0);
            Require(values.TryGetValue(Key(layer.Register, lane), out var fact) && fact.Role == Role.Eye && fact.Value == 1, "Original pipeline layer is not the same physical input eye");
        }
        private static StageConversionReport Report(Source source)
            => new StageConversionReport { VersionToken = source.Program.Shader.Version, Stage = new[] { "Fragment", "Vertex", "Geometry", "Hull", "Domain" }[source.Plan.Stage],
                StereoInstancing = source.Plan.Stereo, OriginalInstructionCount = source.Program.Shader.Instructions.Length,
                UnchangedOriginalInstructionCount = source.Program.Shader.Instructions.Length, ChangedOriginalInstructionOffsets = Array.AsReadOnly(new int[0]),
                InsertedInstructionCount = 0, EyeInputRegister = -1, EyeOutputRegister = -1,
                UsesFragmentDiscard = source.Program.Shader.Instructions.Any(i => i.Opcode == 13),
                OriginalInputs = Array.AsReadOnly(source.Program.Inputs.Select(s => new StageInput(s.Name, s.SemanticIndex, s.SystemValue, s.ComponentType,
                    s.Register, s.Mask, s.UsedMask, source.DeclaredInputs.TryGetValue(s.Register, out int declared) ? declared & s.Mask : 0,
                    source.Reads.TryGetValue(s.Register, out int read) ? read & s.Mask : 0)).ToArray()) };
    }
}
