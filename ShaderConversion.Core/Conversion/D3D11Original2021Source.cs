using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Validates unchanged original 2021 MONO/SPI stages and their paired native array addresses.</summary>
    public static partial class D3D11Original2021Source
    {
        /// <summary>Reads one original SM5 vertex readonly structured declaration's byte stride without granting source conversion or native admission.</summary>
        /// <param name="program">Complete original DXBC; copied before parsing and never retained or modified.</param>
        /// <param name="register">Original structured SRV register in 0..127.</param>
        /// <param name="byteStride">Exact aligned 4..2048 byte declaration stride on success; zero on rejection.</param>
        /// <returns>True only for one canonical readonly structured declaration at this register in a valid SM5 vertex container.
        /// The complete stage and every load still require the separate metadata/index/extension/footprint proof.</returns>
        /// <exception cref="ArgumentNullException">Program is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Register is outside its range.</exception>
        public static bool TryReadStructuredBufferStride(byte[] program, int register, out int byteStride)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (register < 0 || register >= 128) throw new ArgumentOutOfRangeException(nameof(register));
            byteStride = 0;
            try
            {
                var bytes = (byte[])program.Clone();
                var validity = D3D11ProgramValidator.Validate(bytes); if (!validity.Success) return false;
                var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                if (shader.Version != 0x10050u) return false;
                var declarations = shader.Instructions.Where(i => i.Opcode == DxbcStructuredParticleFormat.DclStructured).ToArray();
                if (declarations.Length != 1) return false;
                var declaration = declarations[0]; var operand = declaration.Operands[0];
                if (!IsRegister(operand, Resource, (uint)register) || operand.Words[0] != 0x00107000u
                    || declaration.Suffix.Length != 1 || declaration.Suffix[0] < 4 || declaration.Suffix[0] > 2048
                    || declaration.Suffix[0] % 4 != 0) return false;
                byteStride = (int)declaration.Suffix[0]; return true;
            }
            catch (UnsupportedProgramException) { return false; }
        }

        private enum Role { Physical, Logical, Eye, Object, Literal, ConstantBaseObject }
        private sealed class Fact { internal Role Role; internal int Stride; internal uint Bits; }
        private sealed class Branch { internal Dictionary<ulong, Fact> Entry, Then; }
        private sealed class Source
        { internal Shader Shader; internal SignatureElement[] Inputs, Outputs; internal Dictionary<uint, int> Reads, DeclaredInputs; internal int VpReads; internal bool WritesDepth; internal IReadOnlyList<OriginalConstantBufferViewRead> ViewReads; internal Dictionary<uint, int> ExitWrites; }

        // Link-only facts originate in strict Preserve or completed public link reads
        // (vertex allowMissingLayer, strict pixel). Preserve never consumes them.
        // They retain no decoded Shader/caller report and never prove a later pair.
        internal sealed class LinkSource
        {
            internal readonly uint Version;
            internal readonly SignatureElement[] Signature;
            internal readonly int VpReads;
            internal readonly IReadOnlyDictionary<uint, int> Written;
            internal LinkSource(uint version, SignatureElement[] signature, int vpReads, Dictionary<uint, int> written)
            {
                Version = version; Signature = DxbcParsingScope.Copy(signature); VpReads = vpReads;
                Written = written == null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<uint, int>(new Dictionary<uint, int>(written));
            }
            internal long RetainedBytes => checked(512L + DxbcParsingScope.SignatureBytes(Signature)
                + (Written == null ? 0 : 256L + 256L * Written.Count));
        }

        private static void RetainLinkSource(DxbcParsingScope scope, DxbcParsingScope.ByteKey key,
            DxbcParsingScope.Original2021PlanKey planKey, Original2021StagePlan plan, Source source, Dictionary<uint, int> knownWrites = null)
        {
            if (scope.Find(key)?.Original2021LinkSources?.ContainsKey(planKey) == true) return;
            long start = ConversionMeasurements.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try
            {
                Dictionary<uint, int> written = null;
                if (plan.Stage == 1)
                {
                    try { written = knownWrites ?? source.ExitWrites ?? DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(source.Shader); }
                    catch (UnsupportedProgramException)
                    {
                        // A successful stage need not pass this separate link-output proof.
                        // Leave the real pair check on its original path and failure order.
                        ConversionMeasurements.Add("dxbc.cache.original2021-link-source.unavailable-writes"); return;
                    }
                }
                var witness = new LinkSource(source.Shader.Version, plan.Stage == 1 ? source.Outputs : source.Inputs, source.VpReads, written);
                var facts = scope.Admit(key, checked(witness.RetainedBytes + LinkPlanBytes(plan)), "original2021-link-source");
                if (facts == null) return;
                if (facts.Original2021LinkSources == null)
                    facts.Original2021LinkSources = new Dictionary<DxbcParsingScope.Original2021PlanKey, LinkSource>();
                facts.Original2021LinkSources.Add(planKey, witness);
            }
            finally { if (start != 0) ConversionMeasurements.Add("dxbc.cache.original2021-link-source.build-ticks", System.Diagnostics.Stopwatch.GetTimestamp() - start); }
        }

        // A link-only key may retain a plan before any preservation report does.
        // Charge its complete constructor-owned metadata even if another key shares it.
        private static long LinkPlanBytes(Original2021StagePlan plan)
        {
            long bytes = 512L + DxbcParsingScope.ArrayBytes(plan.Buffers.Count, 8)
                + DxbcParsingScope.ArrayBytes(plan.Textures.Count, 8) + DxbcParsingScope.ArrayBytes(plan.Samplers.Count, 4)
                + DxbcParsingScope.ArrayBytes(plan.StereoBanks.Count, 8)
                + 256L * (plan.Buffers.Count + plan.Textures.Count + plan.StereoBanks.Count);
            foreach (var buffer in plan.Buffers) bytes = checked(bytes + DxbcParsingScope.ArrayBytes(buffer.ReadableMasks.Count, 4));
            return bytes;
        }

        private static LinkSource FindLinkSource(byte[] bytes, Original2021StagePlan plan)
        {
            var scope = DxbcParsingScope.Current;
            if (scope == null) return null;
            ConversionMeasurements.Add("dxbc.cache.original2021-link-source.requests");
            var sources = scope.Find(new DxbcParsingScope.ByteKey(bytes))?.Original2021LinkSources;
            if (sources == null || !sources.TryGetValue(new DxbcParsingScope.Original2021PlanKey(plan), out var witness)) return null;
            ConversionMeasurements.Add("dxbc.cache.original2021-link-source.hits"); return witness;
        }

        /// <summary>Returns an exact copy of the source DXBC after metadata, eye/layer, instance and read-bound validation.</summary>
        /// <param name="program">Complete original DXBC, copied before validation and not retained; do not mutate during the copy.</param>
        /// <param name="plan">Immutable exact source metadata and conditional dispatch bounds.</param>
        /// <returns>Caller-owned byte-identical program/report, or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null.</exception>
        /// <remarks>No arithmetic, address, resource, signature or declaration changes are permitted. Texture LD is limited to unchanged
        /// ordinary Texture2D resources; sampling extensions must agree with their resource declarations.
        /// Repeated base reads and routing writes are accepted only when each retains its required origin/stride and every routing lane is written at exit.
        /// Conditional pixel returns outside loops and acyclic vertex returns require definite writes of every required signature output lane at each exit.
        /// Canonical vertex SV_VertexID remains an unchanged native input; it never establishes eye, instance or bounded-address facts.
        /// MOV-only shader-local indexable temporaries retain their original GPU indices and bounds behavior; their values never establish native index or eye facts.
        /// Vertex loops retain their complete original control flow and one terminal return. Required vertex outputs must be written
        /// outside every opaque loop; loop-written temporary facts never survive the entry or exit. Native index facts still intersect every syntactic IF arm.
        /// Conditional native draw and delivery remain unfulfilled.</remarks>
        public static StageConversionResult Preserve(byte[] program, Original2021StagePlan plan)
        {
            ConversionMeasurements.Add("proof.original2021.stage-preserve.attempts");

            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                var bytes = (byte[])program.Clone();
                var scope = DxbcParsingScope.Current;
                long timing = scope != null && ConversionMeasurements.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                var key = scope == null ? default : new DxbcParsingScope.ByteKey(bytes);
                var planKey = scope == null ? default : new DxbcParsingScope.Original2021PlanKey(plan);
                if (timing != 0)
                {
                    long next = System.Diagnostics.Stopwatch.GetTimestamp();
                    ConversionMeasurements.Add("dxbc.cache.original2021-preserve.key-ticks", next - timing); timing = next;
                }
                var prior = scope?.Find(key)?.Original2021Preservations;
                StageConversionReport retained = null;
                bool hit = prior != null && prior.TryGetValue(planKey, out retained);
                if (timing != 0) ConversionMeasurements.Add("dxbc.cache.original2021-preserve.lookup-ticks", System.Diagnostics.Stopwatch.GetTimestamp() - timing);
                if (hit)
                {
                    ConversionMeasurements.Add("dxbc.cache.original2021-preserve.hits");
                    return new StageConversionResult(bytes, CopyPreservedReport(retained), new string[0]);
                }
                var source = Read(bytes, plan);
                var result = Preserved(bytes, plan, source);
                if (scope != null)
                {
                    var facts = scope.Admit(key, PreservedReportBytes(result.Report, plan), "original2021-preserve");
                    if (facts != null)
                    {
                        if (facts.Original2021Preservations == null)
                            facts.Original2021Preservations = new Dictionary<DxbcParsingScope.Original2021PlanKey, StageConversionReport>();
                        facts.Original2021Preservations.Add(planKey, CopyPreservedReport(result.Report));
                        RetainLinkSource(scope, key, planKey, plan, source);
                    }
                }
                return result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        // The cache owns this intrinsic report copy. Callers receive a fresh report
        // for later occurrence/hash association; nested descriptors are immutable.
        // The plan key compares its complete constructor-copied metadata. Only
        // strict Preserve results enter here; links and cohort proofs rerun normally.
        private static StageConversionReport CopyPreservedReport(StageConversionReport report) => new StageConversionReport
        {
            VersionToken = report.VersionToken, Stage = report.Stage, StereoInstancing = report.StereoInstancing,
            OriginalInstructionCount = report.OriginalInstructionCount, UnchangedOriginalInstructionCount = report.UnchangedOriginalInstructionCount,
            ChangedOriginalInstructionOffsets = report.ChangedOriginalInstructionOffsets, InsertedInstructionCount = report.InsertedInstructionCount,
            EyeInputRegister = report.EyeInputRegister, EyeOutputRegister = report.EyeOutputRegister,
            RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = report.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer,
            OriginalBufferViewReads = report.OriginalBufferViewReads, UsesFragmentDiscard = report.UsesFragmentDiscard,
            WritesFragmentDepth = report.WritesFragmentDepth, OriginalInputs = report.OriginalInputs
        };

        private static long PreservedReportBytes(StageConversionReport report, Original2021StagePlan plan)
        {
            long bytes = 1536L + 128L * plan.Buffers.Count + 64L * plan.Textures.Count
                + 4L * plan.Samplers.Count + 64L * plan.StereoBanks.Count
                + DxbcParsingScope.ArrayBytes(report.OriginalInputs.Count, 8) + 128L * report.OriginalInputs.Count;
            foreach (var input in report.OriginalInputs) bytes = checked(bytes + DxbcParsingScope.ArrayBytes(input.Semantic.Length, 2));
            foreach (var buffer in plan.Buffers) bytes = checked(bytes + DxbcParsingScope.ArrayBytes(buffer.ReadableMasks.Count, 4));
            if (report.OriginalBufferViewReads != null)
            {
                bytes = checked(bytes + DxbcParsingScope.ArrayBytes(report.OriginalBufferViewReads.Count, 8));
                foreach (var read in report.OriginalBufferViewReads)
                    bytes = checked(bytes + 256L + DxbcParsingScope.ArrayBytes(read.DeclarationWords.Count, 4)
                        + DxbcParsingScope.ArrayBytes(read.InstructionWords.Count, 4));
            }
            return bytes;
        }

        /// <summary>Preserves a vertex source whose flat instance carrier is unobserved by its complete compatible original fragment cohort.</summary>
        /// <param name="vertex">Complete original vertex DXBC, copied before validation.</param>
        /// <param name="vertexPlan">Exact original SPI vertex metadata. All native index, layer and declaration proofs still apply.</param>
        /// <param name="fragments">Every compatible original fragment selected by the caller's complete model/tier/keyword-domain proof; no partner may be omitted. Bytes are copied, not retained.</param>
        /// <param name="fragmentPlans">Exact original metadata for each supplied fragment, in the same order.</param>
        /// <returns>Byte-identical vertex code/report only after every strict fragment proof and consumed stage link succeeds and each partner either omits the carrier or retains a matching carrier lane without executable reads; otherwise typed rejection.</returns>
        /// <exception cref="ArgumentNullException">A program, plan, collection or collection entry is null.</exception>
        /// <remarks>The caller owns completeness of the selector cohort; this method does not infer missing partners or native selection.
        /// Only the unobserved carrier's source-origin fact is relaxed. Packed layer lanes, interface writes, all other reads and original instructions remain proved and unchanged.
        /// The default Preserve, Convert and ValidateLink carrier-origin contracts remain strict. Keep programs and collections unchanged while they are snapshotted.
        /// No native producer, dispatch or runtime admission is supplied.</remarks>
        public static StageConversionResult PreserveWithUnobservedCarrier(byte[] vertex, Original2021StagePlan vertexPlan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans)
            => PreserveWithUnobservedCarrierCore(vertex, vertexPlan, fragments, fragmentPlans, true);

        /// <summary>Preserves a MONO vertex whose flat instance carrier is unobserved by its complete compatible original MONO fragment cohort.</summary>
        /// <param name="vertex">Complete original vertex DXBC, copied before validation.</param>
        /// <param name="vertexPlan">Exact original MONO metadata; all native index, declaration and definite output-write proofs remain required.</param>
        /// <param name="fragments">Every compatible original MONO fragment identified by the caller's complete model/tier/keyword-domain proof. Bytes are copied, not retained.</param>
        /// <param name="fragmentPlans">Exact original MONO metadata for each fragment, in the same order.</param>
        /// <returns>Byte-identical vertex code/report after every strict fragment proof, unused carrier check and full stage link succeeds; otherwise typed rejection.</returns>
        /// <exception cref="ArgumentNullException">A program, plan, collection or collection entry is null.</exception>
        /// <remarks>Only the unused carrier's source-origin fact is relaxed. Each partner may omit the carrier or retain one carrier signature lane with no used or executable-read bits.
        /// The caller proves complete source selection. Default standalone proofs and the separate SPI entry point retain their existing contracts.
        /// No native source values, resource producers, dispatch or runtime admission are supplied.</remarks>
        public static StageConversionResult PreserveWithUnobservedMonoCarrier(byte[] vertex, Original2021StagePlan vertexPlan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans)
            => PreserveWithUnobservedCarrierCore(vertex, vertexPlan, fragments, fragmentPlans, false);

        private static StageConversionResult PreserveWithUnobservedCarrierCore(byte[] vertex, Original2021StagePlan vertexPlan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans, bool stereo)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (vertexPlan == null) throw new ArgumentNullException(nameof(vertexPlan));
            if (fragments == null) throw new ArgumentNullException(nameof(fragments));
            if (fragmentPlans == null) throw new ArgumentNullException(nameof(fragmentPlans));
            var programs = fragments.Select(p => p == null ? throw new ArgumentNullException(nameof(fragments)) : (byte[])p.Clone()).ToArray();
            var plans = fragmentPlans.ToArray();
            if (plans.Any(p => p == null)) throw new ArgumentNullException(nameof(fragmentPlans));
            try
            {
                string mode = stereo ? "SPI" : "MONO";
                Require(vertexPlan.Stage == 1 && vertexPlan.Stereo == stereo && programs.Length > 0 && programs.Length == plans.Length,
                    "Unobserved carrier proof requires the complete nonempty " + mode + " fragment cohort and matching plans");
                var pixels = new Source[programs.Length];
                for (int i = 0; i < pixels.Length; i++)
                {
                    Require(plans[i].Stage == 0 && plans[i].Stereo == stereo,
                        "Unobserved carrier partner must be an original " + mode + " fragment");
                    pixels[i] = Read(programs[i], plans[i]);
                    var carrier = pixels[i].Inputs.Where(IsCarrier).ToArray();
                    Require(carrier.Length == 0 || carrier.Length == 1 && carrier[0].UsedMask == 0
                        && (!pixels[i].Reads.TryGetValue(carrier[0].Register, out var reads) || (reads & carrier[0].Mask) == 0),
                        "Unobserved carrier has an ambiguous or consumed fragment lane");
                }
                var bytes = (byte[])vertex.Clone();
                var source = Read(bytes, vertexPlan, unobservedCarrier: true);
                Require(source.Outputs.Count(IsCarrier) == 1, "Unobserved carrier proof requires one exact vertex carrier lane");
                for (int i = 0; i < pixels.Length; i++) RequireLink(source, vertexPlan, pixels[i], plans[i]);
                return Preserved(bytes, vertexPlan, source);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        // Every selected producer and consumer is required together. Literal facts never enter
        // the standalone source/link APIs or acquire physical-instance or eye provenance.
        internal static OriginalConstantCarrierCohortProof PreserveConstantCarrierCohort(
            IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> vertexPlans,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans)
        {
            if (vertices == null || vertexPlans == null || fragments == null || fragmentPlans == null) throw new ArgumentNullException();
            var vertexBytes = vertices.Select(p => p == null ? throw new ArgumentNullException(nameof(vertices)) : (byte[])p.Clone()).ToArray();
            var pixelBytes = fragments.Select(p => p == null ? throw new ArgumentNullException(nameof(fragments)) : (byte[])p.Clone()).ToArray();
            try
            {
                Require(vertexBytes.Length > 0 && pixelBytes.Length > 0 && vertexBytes.Length == vertexPlans.Count
                    && pixelBytes.Length == fragmentPlans.Count && vertexPlans.All(p => p != null && p.Stage == 1)
                    && fragmentPlans.All(p => p != null && p.Stage == 0), "Constant carrier requires complete nonempty matching stage cohorts");
                uint? literal = null;
                foreach (var bytes in vertexBytes)
                {
                    var sections = ParseContainer(bytes); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                    var carrier = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data).Where(IsCarrier).ToArray();
                    Require(carrier.Length == 1 && carrier[0].ComponentType == 1 && carrier[0].SemanticIndex == 0
                        && new[] { 1, 2, 4, 8 }.Contains(carrier[0].Mask), "Constant carrier producer requires one scalar UInt32 lane");
                    var writes = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Operands.Take(DxbcStructuredControlFlow.DestinationCount(i.Opcode))
                        .Any(o => o.Kind == Output && o.Indices[0].Immediate == carrier[0].Register && (o.Components & carrier[0].Mask) != 0)).ToArray();
                    Require(writes.Length > 0 && writes.All(i => i.Opcode == Mov && i.Operands[1].Kind == Immediate32
                        && i.Operands[1].Modifier == 0 && i.Operands[1].Literals.Length == 1),
                        "Constant carrier requires unchanged scalar literal MOV writes");
                    uint value = writes[0].Operands[1].Literals[0];
                    Require(value == 0, "Constant carrier requires literal zero for the base-only native index contract");
                    Require(writes.All(i => i.Operands[1].Literals[0] == value) && (!literal.HasValue || literal.Value == value),
                        "Constant carrier differs across writes or compatible producers");
                    literal = value;
                }
                var vs = vertexBytes.Select((bytes, i) => Read(bytes, vertexPlans[i], constantCarrier: literal)).ToArray();
                var ps = pixelBytes.Select((bytes, i) => Read(bytes, fragmentPlans[i], constantCarrier: literal)).ToArray();
                foreach (var vertex in vs.Select((source, index) => new { Source = source, Index = index }))
                foreach (var pixel in ps.Select((source, index) => new { Source = source, Index = index }))
                    RequireLink(vertex.Source, vertexPlans[vertex.Index], pixel.Source, fragmentPlans[pixel.Index]);
                return new OriginalConstantCarrierCohortProof(literal.Value,
                    vs.Select((source, i) => Preserved(vertexBytes[i], vertexPlans[i], source)).ToArray(),
                    ps.Select((source, i) => Preserved(pixelBytes[i], fragmentPlans[i], source)).ToArray());
            }
            catch (UnsupportedProgramException error) { return new OriginalConstantCarrierCohortProof(error.Kind, error.Message); }
        }

        private static bool IsCarrier(SignatureElement element)
            => element.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && element.SystemValue == 0;

        // Conditional on original and target D3D11 positive-W clipping and direct VS-to-rasterizer delivery.
        // Standalone APIs retain their all-path routing-origin contract. Only this complete-consumer proof
        // can retain zero routing bits on a witnessed whole-draw clipped exit; it supplies no native state.
        internal static StageConversionResult PreserveWithUniformClippedExit(byte[] vertex, Original2021StagePlan vertexPlan,
            IReadOnlyList<byte[]> fragments, IReadOnlyList<Original2021StagePlan> fragmentPlans,
            out DxbcUniformClippedExitProof.Witness witness)
        {
            if (vertex == null || vertexPlan == null || fragments == null || fragmentPlans == null) throw new ArgumentNullException();
            witness = null;
            var bytes = (byte[])vertex.Clone();
            var pixels = fragments.Select(p => p == null ? throw new ArgumentNullException(nameof(fragments)) : (byte[])p.Clone()).ToArray();
            var plans = fragmentPlans.ToArray();
            if (plans.Any(p => p == null)) throw new ArgumentNullException(nameof(fragmentPlans));
            try
            {
                Require(pixels.Length > 0 && pixels.Length == plans.Length && plans.All(p => p.Stage == 0 && p.Stereo),
                    "Uniform clipped exit requires the complete nonempty original SPI fragment cohort");
                var validity = D3D11ProgramValidator.Validate(bytes);
                if (!validity.Success) throw new UnsupportedProgramException(string.Join("; ", validity.Diagnostics), validity.RejectionKind);
                var candidate = DxbcUniformClippedExitProof.Read(bytes, vertexPlan);
                var source = Read(bytes, vertexPlan, clippedExit: candidate);
                for (int i = 0; i < pixels.Length; i++) RequireLink(source, vertexPlan, Read(pixels[i], plans[i]), plans[i]);
                witness = candidate;
                return Preserved(bytes, vertexPlan, source);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static StageConversionResult Preserved(byte[] bytes, Original2021StagePlan plan, Source source)
        {
            return new StageConversionResult(bytes, new StageConversionReport
            {
                VersionToken = source.Shader.Version, Stage = plan.Stage == 1 ? "Vertex" : "Fragment", StereoInstancing = plan.Stereo,
                OriginalInstructionCount = source.Shader.Instructions.Length, UnchangedOriginalInstructionCount = source.Shader.Instructions.Length,
                ChangedOriginalInstructionOffsets = Array.AsReadOnly(new int[0]), InsertedInstructionCount = 0,
                EyeInputRegister = -1, EyeOutputRegister = -1, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = plan.Stereo && plan.Stage == 1,
                OriginalBufferViewReads = source.ViewReads,
                UsesFragmentDiscard = source.Shader.Instructions.Any(i => i.Opcode == 13),
                WritesFragmentDepth = source.WritesDepth,
                OriginalInputs = Array.AsReadOnly(source.Inputs.Select(i => new StageInput(i.Name, i.SemanticIndex, i.SystemValue, i.ComponentType,
                    i.Register, i.Mask, i.UsedMask, source.DeclaredInputs.TryGetValue(i.Register, out var declared) ? declared & i.Mask : 0,
                    source.Reads.TryGetValue(i.Register, out var mask) ? mask & i.Mask : 0)).ToArray())
            }, new string[0]);
        }

        /// <summary>Preserves original code, or appends only a fresh vertex parity/layer output when the original SPI VS lacks one.</summary>
        /// <param name="program">Complete original DXBC, copied and never modified or retained.</param>
        /// <param name="plan">Immutable exact original native fields and conditional dispatch bounds.</param>
        /// <returns>Caller-owned program/report, or typed rejection without partial output. Existing layer stages return byte-identical code.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null.</exception>
        /// <remarks>The missing-layer case requires a genuine original physical instance input and a proved original paired VP read.
        /// It retains every original instruction except the widened temporary declaration, all original native addresses and signature elements.
        /// Native OPTIONS3 capability, paired draw delivery, source producers and runtime admission remain unfulfilled.</remarks>
        public static StageConversionResult Convert(byte[] program, Original2021StagePlan plan)
        {
            ConversionMeasurements.Add("proof.original2021.stage-convert.attempts");

            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (!plan.Stereo || plan.Stage != 1) return Preserve(program, plan);
            try
            {
                var data = (byte[])program.Clone(); var source = Read(data, plan, allowMissingLayer: true);
                if (source.Outputs.Any(o => o.SystemValue == RenderTargetArrayIndex)) return Preserve(data, plan);
                Require(source.VpReads > 0, "Original 2021 missing-layer source has no proved original paired VP read");
                var sections = ParseContainer(data); var code = DxbcProgramModel.ShaderSection(sections);
                uint temp = source.Shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0];
                RequireLimit(temp < 4096, "Original 2021 missing-layer temporary budget exceeded");
                int output = (int)source.Outputs.Max(o => o.Register) + 1;
                RequireLimit(output < 32 && source.Outputs.Length < 32, "Original 2021 missing-layer output budget exceeded");
                uint input = source.Inputs.Single(i => i.SystemValue == InstanceId).Register;
                var instructions = new List<Instruction>(); int declarationOffset = 0; bool introduced = false;
                foreach (var instruction in source.Shader.Instructions)
                {
                    if (instruction.Opcode == DclTemps)
                    { var words = (uint[])instruction.Words.Clone(); words[1]++; instructions.Add(DecodeInstruction(words)); declarationOffset = instruction.Offset; continue; }
                    if (!introduced && !IsDeclaration(instruction.Opcode))
                    { instructions.Add(NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)output, true) }, new[] { RenderTargetArrayIndex })); introduced = true; }
                    if (instruction.Opcode == Ret)
                    {
                        instructions.Add(NewInstruction(And, new[] { Register(Temp, temp, true), Register(Input, input, false), new[] { 0x4001u, 1u } }));
                        instructions.Add(NewInstruction(Mov, new[] { Register(Output, (uint)output, true), Register(Temp, temp, false) }));
                    }
                    instructions.Add(instruction);
                }
                var flags = new byte[8]; WriteUInt32(flags, 0, 0x2000);
                var resultSections = sections.Select(s => new Section(s.Tag, s.Tag == code.Tag ? EncodeShader(source.Shader.Version, instructions)
                    : s.Tag == "OSGN" ? AppendSignature(s.Data, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, output, 14) : s.Data)).ToList();
                resultSections.Add(new Section("SFI0", flags)); var result = SerializeContainer(resultSections.ToArray());
                Read(result, plan);
                return new StageConversionResult(result, new StageConversionReport
                {
                    VersionToken = source.Shader.Version, Stage = "Vertex", StereoInstancing = true,
                    OriginalInstructionCount = source.Shader.Instructions.Length, UnchangedOriginalInstructionCount = source.Shader.Instructions.Length - 1,
                    ChangedOriginalInstructionOffsets = Array.AsReadOnly(new[] { declarationOffset }), InsertedInstructionCount = 3,
                    EyeInputRegister = (int)input, EyeOutputRegister = output, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = true,
                    OriginalBufferViewReads = source.ViewReads,
                    UsesFragmentDiscard = source.Shader.Instructions.Any(i => i.Opcode == 13),
                    WritesFragmentDepth = source.WritesDepth,
                    OriginalInputs = Array.AsReadOnly(source.Inputs.Select(i => new StageInput(i.Name, i.SemanticIndex, i.SystemValue, i.ComponentType,
                        i.Register, i.Mask, i.UsedMask, source.DeclaredInputs.TryGetValue(i.Register, out var declared) ? declared & i.Mask : 0,
                    source.Reads.TryGetValue(i.Register, out var mask) ? mask & i.Mask : 0)).ToArray())
                }, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Checks every consumed source fragment component against a uniquely matching written source vertex output.</summary>
        /// <returns>Original consumed-signature/link evidence or typed rejection; does not certify native delivery. Concurrent calls are independent.</returns>
        /// <exception cref="ArgumentNullException">Any source program or plan is null.</exception>
        public static ProgramValidationResult ValidateLink(byte[] vertex, Original2021StagePlan vertexPlan, byte[] pixel, Original2021StagePlan pixelPlan)
            => ValidateLinkCore(vertex, vertexPlan, pixel, pixelPlan, null);

        // A native derivative that only relocates buffers cannot add a missing eye route.
        internal static ProgramValidationResult ValidateRoutedLink(byte[] vertex, Original2021StagePlan vertexPlan,
            byte[] pixel, Original2021StagePlan pixelPlan)
            => ValidateLinkCore(vertex, vertexPlan, pixel, pixelPlan, null, requireLayer: true);

        // Only callers that have proved the exact flat UInt32 lanes from the paired
        // vertex program may pass these pixel-input masks.
        internal static ProgramValidationResult ValidateLinkWithFlatEyeInputs(byte[] vertex, Original2021StagePlan vertexPlan,
            byte[] pixel, Original2021StagePlan pixelPlan, IReadOnlyDictionary<uint, int> flatEyeInputs)
            => ValidateLinkCore(vertex, vertexPlan, pixel, pixelPlan, flatEyeInputs.Count == 0 ? null : flatEyeInputs);

        // The draw-scoped fullscreen alias supplies the scene camera basis at the original rows.
        // Literal reads keep their authored eye on both slices and establish no address or routing facts.
        internal static ProgramValidationResult ValidateFullscreenCameraAliasLink(byte[] vertex, Original2021StagePlan vertexPlan,
            byte[] pixel, Original2021StagePlan pixelPlan)
            => ValidateLinkCore(vertex, vertexPlan, pixel, pixelPlan, null, preserveLiteralCameraBasis: true);

        private static ProgramValidationResult ValidateLinkCore(byte[] vertex, Original2021StagePlan vertexPlan,
            byte[] pixel, Original2021StagePlan pixelPlan, IReadOnlyDictionary<uint, int> flatEyeInputs,
            bool preserveLiteralCameraBasis = false, bool requireLayer = false)
        {
            ConversionMeasurements.Add("proof.original2021.link.attempts");

            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (pixel == null) throw new ArgumentNullException(nameof(pixel));
            if (vertexPlan == null) throw new ArgumentNullException(nameof(vertexPlan));
            if (pixelPlan == null) throw new ArgumentNullException(nameof(pixelPlan));
            try
            {
                Require(vertexPlan.Stage == 1 && pixelPlan.Stage == 0 && vertexPlan.Stereo == pixelPlan.Stereo, "Original 2021 stage modes do not link");
                var vertexBytes = (byte[])vertex.Clone(); var pixelBytes = (byte[])pixel.Clone();
                var vertexSource = FindLinkSource(vertexBytes, vertexPlan);
                // A caller-qualified pixel proof must never populate the unqualified pixel cache.
                bool cachePixel = flatEyeInputs == null && !preserveLiteralCameraBasis;
                var pixelSource = cachePixel ? FindLinkSource(pixelBytes, pixelPlan) : null;
                // Omit only previously successful reads with exact bytes and plan.
                // Missing sides retain vertex-then-pixel validation and failure order.
                var v = vertexSource == null ? Read(vertexBytes, vertexPlan, allowMissingLayer: true) : null;
                var p = pixelSource == null ? ReadWithArrayBounds(pixelBytes, pixelPlan, flatEyeInputs: flatEyeInputs,
                    preserveLiteralCameraBasis: preserveLiteralCameraBasis) : null;
                var outputs = vertexSource == null ? v.Outputs : vertexSource.Signature;
                if (requireLayer) Require(outputs.Any(output => output.SystemValue == RenderTargetArrayIndex),
                    "Native SPI requires an authored render-target array layer");
                var inputs = pixelSource == null ? p.Inputs : pixelSource.Signature;
                RequireLinkModes(vertexSource == null ? v.Shader.Version : vertexSource.Version,
                    pixelSource == null ? p.Shader.Version : pixelSource.Version,
                    vertexPlan, pixelPlan, outputs, vertexSource == null ? v.VpReads : vertexSource.VpReads);
                Dictionary<uint, int> newWrites = vertexSource == null
                    ? v.ExitWrites ?? DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(v.Shader) : null;
                RequireLinkSignatures(outputs, inputs, vertexSource == null ? newWrites : vertexSource.Written);
                var scope = DxbcParsingScope.Current;
                if (scope != null)
                {
                    // Fixed link-read modes never become strict preservation evidence.
                    if (v != null) RetainLinkSource(scope, new DxbcParsingScope.ByteKey(vertexBytes), new DxbcParsingScope.Original2021PlanKey(vertexPlan), vertexPlan, v, newWrites);
                    if (p != null && cachePixel) RetainLinkSource(scope, new DxbcParsingScope.ByteKey(pixelBytes), new DxbcParsingScope.Original2021PlanKey(pixelPlan), pixelPlan, p);
                }
                if (vertexSource != null) ConversionMeasurements.Add("proof.original2021.link.cached-vertex-reads");
                if (pixelSource != null) ConversionMeasurements.Add("proof.original2021.link.cached-pixel-reads");
                if (vertexSource != null && pixelSource != null) ConversionMeasurements.Add("proof.original2021.link.cached-source-pairs");
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        // Only a complete original VS/PS cohort may preserve an opaque stereo-buffer
        // address. It acquires no eye or bounds fact; exact native view delivery remains
        // an explicit reported obligation, including binding/null state and OOB behavior.
        internal static StageConversionResult PreserveWithOriginalStereoBufferViews(byte[] pixel, Original2021StagePlan pixelPlan,
            IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> vertexPlans)
        {
            if (pixel == null || pixelPlan == null || vertices == null || vertexPlans == null) throw new ArgumentNullException();
            try
            {
                Require(pixelPlan.Stage == 0 && pixelPlan.Stereo && pixelPlan.StereoBuffer.HasValue
                    && !pixelPlan.BaseBuffer.HasValue && !pixelPlan.StructuredBufferRegister.HasValue
                    && pixelPlan.Buffers.All(b => b.ElementStrideRows == 0), "Original stereo-view proof requires an unchanged non-object SPI fragment");
                Require(vertices.Count > 0 && vertices.Count == vertexPlans.Count,
                    "Original stereo-view proof requires the complete nonempty original vertex cohort");
                var bytes = (byte[])pixel.Clone();
                var source = Read(bytes, pixelPlan, preserveStereoView: true);
                Require(source.ViewReads != null && source.ViewReads.Any(read => read.Register == pixelPlan.StereoBuffer),
                    "Original stereo-view proof has no opaque original stereo-buffer read");
                for (int i = 0; i < vertices.Count; i++)
                {
                    if (vertices[i] == null || vertexPlans[i] == null) throw new ArgumentNullException();
                    Require(vertexPlans[i].Stage == 1 && vertexPlans[i].Stereo,
                        "Original stereo-view companion must be a complete original SPI vertex");
                    var vertex = Read((byte[])vertices[i].Clone(), vertexPlans[i]);
                    RequireLink(vertex, vertexPlans[i], source, pixelPlan);
                }
                return Preserved(bytes, pixelPlan, source);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static void RequireLink(Source v, Original2021StagePlan vertexPlan, Source p, Original2021StagePlan pixelPlan)
        {
            RequireLinkModes(v.Shader.Version, p.Shader.Version, vertexPlan, pixelPlan, v.Outputs, v.VpReads);
            // Only writes definite at the qualified exit can feed a fragment.
            // Conditional writes intersect their arms; loops establish no output.
            var written = v.ExitWrites ?? DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(v.Shader);
            RequireLinkSignatures(v.Outputs, p.Inputs, written);
        }

        private static void RequireLinkModes(uint vertexVersion, uint pixelVersion, Original2021StagePlan vertexPlan,
            Original2021StagePlan pixelPlan, SignatureElement[] outputs, int vpReads)
        {
            Require(vertexPlan.Stage == 1 && pixelPlan.Stage == 0 && vertexPlan.Stereo == pixelPlan.Stereo
                && (vertexVersion & 0xffffu) == (pixelVersion & 0xffffu), "Original source stage models/modes do not link");
            Require(!vertexPlan.Stereo || outputs.Any(o => o.SystemValue == RenderTargetArrayIndex) || vpReads > 0,
                "Original 2021 missing-layer link lacks a proved original paired VP read");
        }

        private static void RequireLinkSignatures(SignatureElement[] outputs, SignatureElement[] inputs, IReadOnlyDictionary<uint, int> written)
        {
            foreach (var input in inputs.Where(i => i.UsedMask != 0 && !IsRasterizerFrontFace(i)))
            {
                var matches = outputs.Where(o => o.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && o.SemanticIndex == input.SemanticIndex).ToArray();
                int producerMask = matches.Length == 1 && input.SystemValue == RenderTargetArrayIndex
                    && input.ComponentType == 1 && matches[0].ComponentType == 1 ? matches[0].Mask : input.UsedMask;
                Require(matches.Length == 1 && matches[0].ComponentType == input.ComponentType && matches[0].SystemValue == input.SystemValue
                    && (producerMask & ~matches[0].Mask) == 0 && (producerMask & matches[0].UsedMask) == 0
                    && written.TryGetValue(matches[0].Register, out var mask) && (producerMask & ~mask) == 0, "Original 2021 stage signature lacks a written matching producer");
            }
        }

        private static bool IsRasterizerFrontFace(SignatureElement element)
            => element.SystemValue == IsFrontFace && element.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == 0 && element.ComponentType == 1
                && (element.Mask == 1 || element.Mask == 2 || element.Mask == 4 || element.Mask == 8);

        private static bool IsVertexId(SignatureElement element)
            => element.SystemValue == 6 && element.Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == 0 && element.ComponentType == 1 && element.Mask == 1;

        private static bool IsViewport(SignatureElement element)
            => element.SystemValue == 5 && element.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == 0 && element.ComponentType == 1 && element.Mask == 1;

        private static Source Read(byte[] bytes, Original2021StagePlan plan, bool allowMissingLayer = false, bool unobservedCarrier = false,
            uint? constantCarrier = null, DxbcUniformClippedExitProof.Witness clippedExit = null, bool preserveStereoView = false)
            => ReadWithArrayBounds(bytes, plan, allowMissingLayer, unobservedCarrier, constantCarrier, clippedExit, preserveStereoView);

        private static Source ReadWithArrayBounds(byte[] bytes, Original2021StagePlan plan, bool allowMissingLayer = false, bool unobservedCarrier = false,
            uint? constantCarrier = null, DxbcUniformClippedExitProof.Witness clippedExit = null, bool preserveStereoView = false,
            D3D11OriginalTwoElementArrayBoundsRepair.Witness boundedCamera = null, IReadOnlyDictionary<uint, int> flatEyeInputs = null,
            bool preserveLiteralCameraBasis = false)
        {
            long start = ConversionMeasurements.IsEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try { return ReadCore(bytes, plan, allowMissingLayer, unobservedCarrier, constantCarrier, clippedExit, preserveStereoView, boundedCamera, flatEyeInputs,
                preserveLiteralCameraBasis); }
            finally { if (start != 0) ConversionMeasurements.Add("proof.original2021.source-read.elapsed-ticks", System.Diagnostics.Stopwatch.GetTimestamp() - start); }
        }

        private static Source ReadCore(byte[] bytes, Original2021StagePlan plan, bool allowMissingLayer, bool unobservedCarrier,
            uint? constantCarrier, DxbcUniformClippedExitProof.Witness clippedExit, bool preserveStereoView,
            D3D11OriginalTwoElementArrayBoundsRepair.Witness boundedCamera, IReadOnlyDictionary<uint, int> flatEyeInputs,
            bool preserveLiteralCameraBasis)
        {
            boundedCamera?.ValidateProgram(bytes);
            ConversionMeasurements.Add("proof.original2021.source-read.analyses");
            var validity = D3D11ProgramValidator.Validate(bytes);
            if (!validity.Success) throw new UnsupportedProgramException("Original 2021 DXBC: " + string.Join("; ", validity.Diagnostics), validity.RejectionKind);
            var sections = ParseContainer(bytes); ValidateChecksum(bytes);
            // Source is local to the proof. Conversion clones changed words and
            // emitted view witnesses copy both declaration and instruction words.
            var shader = BorrowDecodedShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version >> 16 == (uint)plan.Stage && ((shader.Version & 0xffffu) == 0x40u || (shader.Version & 0xffffu) == 0x50u),
                "Original source requires an exact SM4/SM5 VS/PS model for its metadata stage");
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data); var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            // The structural validator already proved the canonical scalar depth declaration and signature.
            bool writesDepth = plan.Stage == 0 && Array.Exists(outputs, output => output.Register == uint.MaxValue && output.SystemValue == 0);
            var binocularCameraReads = DxbcOriginalBinocularCameraExpression.ReadOffsets(shader, plan);
            bool literalCameraBasis = preserveLiteralCameraBasis && plan.Stage == 0 && plan.Stereo
                && plan.StereoBanks.Any(bank => bank.SourceRow == 56 && bank.RowCount == 8);
            bool sourceLoop = shader.Instructions.Any(i => i.Opcode == 48)
                && !shader.Instructions.Any(i => i.Opcode == Cut || i.Opcode == 19);
            bool pixelLoop = plan.Stage == 0 && sourceLoop;
            bool vertexLoop = plan.Stage == 1 && sourceLoop;
            bool sourceSwitch = shader.Instructions.Any(i => i.Opcode == Switch);
            bool pixelSwitch = plan.Stage == 0 && sourceSwitch;
            bool vertexSwitch = plan.Stage == 1 && sourceSwitch;
            int returns = shader.Instructions.Count(i => i.Opcode == Ret);
            Require((returns == 1 || returns > 1 && (plan.Stage == 0 || !sourceLoop)) && shader.Instructions.Last().Opcode == Ret
                && (sourceLoop || !shader.Instructions.Any(i => i.Opcode == 48 || i.Opcode == 22))
                && (sourceLoop || sourceSwitch || !shader.Instructions.Any(i => i.Opcode == Break || i.Opcode == 3 || DxbcStructuredControlFlow.IsSwitchToken(i.Opcode))),
                "Original 2021 source requires supported structured control flow and a qualified terminal return");
            Require(!vertexLoop || !shader.Instructions.Any(i => i.Opcode == Continue || DxbcStructuredControlFlow.IsSwitchToken(i.Opcode)),
                "Original vertex loop output proof does not support CONTINUE or SWITCH");
            var flow = DxbcStructuredControlFlow.Create(shader);
            flow.FlatEyeInputs = flatEyeInputs;
            Dictionary<uint, int> definiteOutputs = null;
            if (plan.Stage == 1 && (vertexLoop || returns > 1 || vertexSwitch || shader.Instructions.Any(i => i.Opcode == 31)))
            {
                definiteOutputs = returns > 1 || vertexSwitch ? RequireVertexWrittenAtReturns(shader, flow)
                    : vertexLoop ? DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(shader)
                    : DxbcAcyclicOutputProof.RequireWritten(shader);
                Require(outputs.All(output => (output.Mask & ~output.UsedMask) == 0
                    || definiteOutputs.TryGetValue(output.Register, out var mask) && (output.Mask & ~output.UsedMask & ~mask) == 0),
                    "Original vertex control flow lacks a definite written output outside opaque loops at its exit");
            }
            if (plan.Stage == 0 && (returns > 1 || pixelSwitch || writesDepth)) DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(shader, outputs, flow);
            var controlWrites = new Dictionary<int, HashSet<ulong>>();
            if (sourceLoop || sourceSwitch)
            for (int start = 0; start < shader.Instructions.Length; start++)
            {
                if (shader.Instructions[start].Opcode != 48 && shader.Instructions[start].Opcode != Switch) continue;
                var writes = new HashSet<ulong>();
                // Include every path and nested block, and both destinations of multi-destination instructions.
                for (int body = start + 1; body < flow.Ends[start]; body++)
                foreach (var destination in shader.Instructions[body].Operands.Take(DxbcStructuredControlFlow.DestinationCount(shader.Instructions[body].Opcode))
                    .Where(o => IsRegister(o, Temp)))
                for (int lane = 0; lane < 4; lane++)
                    if ((destination.Components & 1 << lane) != 0) writes.Add(destination.Indices[0].Immediate * 4UL + (uint)lane);
                controlWrites.Add(shader.Instructions[start].Offset, writes);
            }
            var genuine = inputs.Where(i => i.SystemValue == InstanceId).ToArray();
            bool unusedMonoIdentity = plan.Stage == 1 && !plan.Stereo && !plan.BaseBuffer.HasValue
                && DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, inputs, false, true);
            Require(genuine.Length == (plan.Stage == 1 && (plan.Stereo || plan.BaseBuffer.HasValue) ? 1 : 0)
                || unusedMonoIdentity && genuine.Length == 1, "Original 2021 genuine instance signature mismatch");
            var carrier = (plan.Stage == 1 ? outputs : inputs).Where(i => i.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && i.SystemValue == 0).ToArray();
            Require(carrier.Length <= 1, "Ambiguous original 2021 flat instance carrier");
            foreach (var i in genuine) Require(i.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && i.SemanticIndex == 0
                && i.ComponentType == 1 && i.Mask == 1, "Original 2021 instance input/carrier is not scalar UInt32 x");
            foreach (var i in carrier) Require(i.SemanticIndex == 0 && i.ComponentType == 1 && new[] { 1, 2, 4, 8 }.Contains(i.Mask),
                "Original 2021 flat instance carrier is not one scalar UInt32 lane");
            var layer = (plan.Stage == 1 ? outputs : inputs).Where(i => i.SystemValue == RenderTargetArrayIndex).ToArray();
            var viewport = outputs.Where(i => i.SystemValue == 5).ToArray();
            Require(viewport.Length <= (plan.Stage == 1 && plan.Stereo ? 1 : 0) && viewport.All(IsViewport),
                "Original source viewport signature must be one scalar SPI vertex routing output");
            Require(plan.Stereo ? plan.Stage == 0 || layer.Length == 1 || allowMissingLayer && layer.Length == 0 : layer.Length == 0, "Original 2021 SPI layer signature mismatch");
            Require(layer.Length <= 1 && layer.All(i => i.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                && i.SemanticIndex == 0 && i.ComponentType == 1 && new[] { 1, 2, 4, 8 }.Contains(i.Mask)), "Original 2021 layer must be scalar UInt32");
            var feature = sections.SingleOrDefault(s => s.Tag == "SFI0");
            Require(plan.Stage != 1 || !plan.Stereo || allowMissingLayer && layer.Length == 0 && feature == null || feature != null && feature.Data.Length == 8 && ReadUInt32(feature.Data, 0) == 0x2000 && ReadUInt32(feature.Data, 4) == 0,
                "Original 2021 SPI vertex lacks its original layer-output feature flag");
            uint? temporaryCount = null; var declarations = new Dictionary<uint, Tuple<uint, bool>>();
            var indexableTemps = new IndexableTemporaryLayout();
            var inputMasks = new Dictionary<uint, int>(); var outputMasks = new Dictionary<uint, int>(); var textures = new Dictionary<uint, int>(); var samplers = new HashSet<uint>();
            bool structuredDeclared = false; int structuredLoads = 0;
            bool executable = false;
            foreach (var i in shader.Instructions)
            {
                if (!IsDeclaration(i.Opcode)) { executable = true; continue; }
                RequireValid(!executable, "Original 2021 declaration follows executable code");
                if (i.Opcode == DclTemps) { RequireValid(!temporaryCount.HasValue, "Duplicate original 2021 temporary declaration"); temporaryCount = i.Suffix[0]; RequireLimit(temporaryCount <= 4096, "Original 2021 temporary budget exceeded"); continue; }
                if (i.Opcode == DclIndexableTemp)
                { indexableTemps.Declare(i.Suffix[0], i.Suffix[1], i.Suffix[2]); continue; }
                // Decode/validator has proved the shader-owned immediate constants.
                // Keep every word and its existing dynamic/OOB-zero behavior unchanged.
                if (i.Opcode == 106 || i.Opcode == CustomData) continue;
                Require(i.Operands.Length == 1, "Unsupported original 2021 declaration");
                var o = i.Operands[0]; Require(o.Modifier == 0 && o.Indices.All(n => n.Relative == null), "Modified original 2021 declaration");
                if (i.Opcode == DclCb)
                {
                    RequireValid(o.Kind == Cb && o.Indices.Length == 2, "Invalid original 2021 buffer declaration");
                    var b = plan.Buffers.SingleOrDefault(b => b.Register == o.Indices[0].Immediate);
                    RequireValid(b != null && o.Indices[1].Immediate > 0 && o.Indices[1].Immediate <= b.Rows
                        && !declarations.ContainsKey(o.Indices[0].Immediate), "Original 2021 buffer declaration/metadata mismatch");
                    declarations.Add(o.Indices[0].Immediate, Tuple.Create(o.Indices[1].Immediate, (i.Words[0] & 0x800u) != 0)); continue;
                }
                if (i.Opcode == DxbcStructuredParticleFormat.DclStructured)
                {
                    Require((shader.Version & 0xffffu) == 0x50u && plan.Stage == 1 && plan.StructuredBufferRegister.HasValue
                        && !structuredDeclared && IsRegister(o, Resource, (uint)plan.StructuredBufferRegister.Value)
                        && o.Words[0] == 0x00107000u && i.Suffix.Length == 1 && i.Suffix[0] == plan.StructuredBufferByteStride,
                        "Original structured source requires its exact retained SM5 readonly declaration/stride");
                    structuredDeclared = true; continue;
                }
                if (i.Opcode == 88)
                {
                    var t = plan.Textures.SingleOrDefault(t => t.Register == o.Indices[0].Immediate);
                    RequireValid(IsRegister(o, Resource) && t != null && t.Dimension == (int)(i.Words[0] >> 11 & 31) && !textures.ContainsKey(o.Indices[0].Immediate), "Original 2021 texture declaration/metadata mismatch");
                    textures.Add(o.Indices[0].Immediate, t.Dimension);
                    Require(i.Suffix[0] == 0x5555, "Original 2021 source requires original FLOAT texture declarations"); continue;
                }
                if (i.Opcode == 90) { RequireValid(IsRegister(o, Sampler) && plan.Samplers.Contains((int)o.Indices[0].Immediate) && samplers.Add(o.Indices[0].Immediate), "Original 2021 sampler declaration/metadata mismatch"); continue; }
                if (i.Opcode == DclOutput && o.Kind == OutputDepth)
                {
                    // The scalar special register and exact signature were checked by DxbcDepthOutput.
                    outputMasks.Add(uint.MaxValue, 1);
                    continue;
                }
                bool input = i.Opcode >= 95 && i.Opcode <= 100;
                Require(input || i.Opcode == DclOutput || i.Opcode == DclOutputSiv, "Unsupported original 2021 I/O declaration");
                Require(IsRegister(o, input ? Input : Output) && o.Selection == 0, "Invalid original 2021 I/O declaration");
                uint system = i.Suffix.Length == 0 ? 0 : i.Suffix[0];
                var signature = input ? inputs : outputs; var matches = signature.Where(s => s.Register == o.Indices[0].Immediate && s.SystemValue == system).ToArray();
                Require(matches.Length > 0 && (o.Components & ~matches.Aggregate(0, (m, s) => m | s.Mask)) == 0, "Original 2021 signature/declaration mismatch");
                Require(matches.All(s => s.SystemValue == 0 || s.SystemValue == Position && s.ComponentType == 3
                    || s.SystemValue == InstanceId && s.ComponentType == 1 || s.SystemValue == RenderTargetArrayIndex && s.ComponentType == 1
                    || input && plan.Stage == 1 && i.Opcode == 96 && IsVertexId(s)
                    || !input && plan.Stage == 1 && plan.Stereo && IsViewport(s)
                    || input && plan.Stage == 0 && i.Opcode == 99 && (i.Words[0] & 0x00fff800u) == 0x800u && IsRasterizerFrontFace(s)),
                    "Unsupported original 2021 system semantic");
                if (input && plan.Stage == 0 && carrier.Any(s => s.Register == o.Indices[0].Immediate && (s.Mask & o.Components) != 0))
                    Require(i.Opcode == 98 && (i.Words[0] & 0x00fff800u) == 0x800u, "Original 2021 fragment carrier must be flat");
                var masks = input ? inputMasks : outputMasks; masks.TryGetValue(o.Indices[0].Immediate, out var previous);
                RequireValid((previous & o.Components) == 0, "Overlapping original 2021 I/O declarations"); masks[o.Indices[0].Immediate] = previous | o.Components;
            }
            indexableTemps.RequireBudget(temporaryCount ?? 0);
            RequireValid(plan.Buffers.All(b => declarations.ContainsKey((uint)b.Register)) && plan.Textures.All(t => textures.ContainsKey((uint)t.Register))
                && plan.Samplers.All(s => samplers.Contains((uint)s)) && plan.StructuredBufferRegister.HasValue == structuredDeclared,
                "Undeclared original 2021 native binding");
            foreach (var i in inputs) { inputMasks.TryGetValue(i.Register, out var mask); RequireValid((i.UsedMask & ~mask) == 0, "Original 2021 used input is undeclared"); }
            foreach (var group in outputs.GroupBy(i => i.Register))
            {
                outputMasks.TryGetValue(group.Key, out int declared);
                int all = group.Aggregate(0, (mask, output) => mask | output.Mask);
                int required = group.Aggregate(0, (mask, output) => mask | (output.SystemValue == 0
                    && (output.ComponentType == 3 || unobservedCarrier && IsCarrier(output))
                    ? output.Mask & ~output.UsedMask : output.Mask));
                RequireValid((declared & ~all) == 0 && (required & ~declared) == 0, "Original 2021 output declaration is incomplete");
            }
            var state = new Dictionary<ulong, Fact>(); var branches = new Stack<Branch>();
            var loops = new Stack<Dictionary<ulong, Fact>>(); var switches = new Stack<Dictionary<ulong, Fact>>();
            var reads = new Dictionary<uint, int>(); int baseReads = 0, vpReads = 0;
            var viewReads = new List<OriginalConstantBufferViewRead>();
            void PreserveViewRead(Original2021Buffer buffer, Instruction instruction, uint rows, int mask)
            {
                if (mask == 0 || viewReads.Any(read => read.Register == buffer.Register && read.InstructionOffset == instruction.Offset && read.ReadMask == mask)) return;
                var declaration = shader.Instructions.Single(d => d.Opcode == DclCb && d.Operands[0].Indices[0].Immediate == buffer.Register);
                viewReads.Add(new OriginalConstantBufferViewRead(buffer.Register, rows, instruction.Offset, mask, declaration.Words, instruction.Words));
            }
            ulong Key(Operand o, int lane) => o.Indices[0].Immediate * 4UL + (uint)lane;
            int Lane(Operand o, int lane) => o.Selection == 2 ? o.Components : o.Components >> (lane * 2) & 3;
            Fact Value(Operand o, int lane)
            {
                if (o.Modifier != 0) return null;
                int component = Lane(o, lane);
                if (IsRegister(o, Temp)) return state.TryGetValue(Key(o, component), out var f) ? f : null;
                if (constantCarrier.HasValue && plan.Stage == 0 && IsRegister(o, Input)
                    && carrier.Any(s => s.Register == o.Indices[0].Immediate && (s.Mask & 1 << component) != 0))
                    return new Fact { Role = Role.Literal, Bits = constantCarrier.Value, Stride = 1 };
                if (IsRegister(o, Input) && (plan.Stage == 1 ? genuine : carrier).Any(s => s.Register == o.Indices[0].Immediate && (s.Mask & 1 << component) != 0))
                    return new Fact { Role = plan.Stereo ? Role.Physical : Role.Logical, Stride = 1 };
                if (IsRegister(o, Input) && layer.Any(s => s.Register == o.Indices[0].Immediate && (s.Mask & 1 << component) != 0)) return new Fact { Role = Role.Eye, Stride = 1 };
                return null;
            }
            bool Literal(Operand o, uint value) => o.Kind == Immediate32 && o.Modifier == 0 && o.Literals.Length == 1 && o.Literals[0] == value;
            bool Base(Operand o) => plan.BaseBuffer.HasValue && o.Kind == Cb && o.Modifier == 0 && o.Selection == 2 && o.Components == 0
                && o.Indices.All(n => n.Relative == null) && o.Indices[0].Immediate == plan.BaseBuffer && o.Indices[1].Immediate == 0;
            foreach (var i in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
            {
                // RET never establishes an index fact or prunes an arm here. Treating it
                // as fall-through overapproximates execution; both IF arms still intersect.
                // The separate output proof checks every actual exit before later writes.
                int op = i.Opcode, destinations = DxbcStructuredControlFlow.DestinationCount(op);
                DxbcTextureAccess.Validate(i, textures, plan.Textures);
                if (sourceLoop && op == 48)
                {
                    // Only untouched entry lanes survive any number of iterations; loop-produced facts never escape.
                    state = state.Where(value => !controlWrites[i.Offset].Contains(value.Key)).ToDictionary(value => value.Key, value => value.Value);
                    loops.Push(new Dictionary<ulong, Fact>(state));
                }
                else if (sourceLoop && op == 22) state = loops.Pop();
                if (op == Switch)
                {
                    // Every arm starts from untouched entry facts. No value written in
                    // any arm, nested block or loop can cross a label or the merge.
                    state = state.Where(value => !controlWrites[i.Offset].Contains(value.Key)).ToDictionary(value => value.Key, value => value.Value);
                    switches.Push(new Dictionary<ulong, Fact>(state));
                }
                else if (op == Case || op == Default) state = new Dictionary<ulong, Fact>(switches.Peek());
                else if (op == EndSwitch) state = switches.Pop();
                if (op == 31) branches.Push(new Branch { Entry = new Dictionary<ulong, Fact>(state) });
                else if (op == 18) { var b = branches.Peek(); b.Then = state; state = new Dictionary<ulong, Fact>(b.Entry); }
                else if (op == 21) { var b = branches.Pop(); var other = b.Then ?? b.Entry; state = state.Where(v => other.TryGetValue(v.Key, out var f) && f.Role == v.Value.Role && f.Stride == v.Value.Stride && f.Bits == v.Value.Bits).ToDictionary(v => v.Key, v => v.Value); }
                var produced = new Fact[4];
                for (int lane = 0; lane < 4 && destinations == 1; lane++)
                {
                    if (i.Operands.Length < 2) continue;
                    var source = Value(i.Operands[1], lane);
                    if ((i.Words[0] & 0x00fff800u) != 0) continue;
                    if (op == Mov) produced[lane] = source;
                    else if (op == And && source != null && (source.Role == Role.Physical || source.Role == Role.Eye) && Literal(i.Operands[2], (uint)source.Stride)) produced[lane] = new Fact { Role = Role.Eye, Stride = source.Stride };
                    else if (op == 85 && source?.Role == Role.Physical && Literal(i.Operands[2], 1)) produced[lane] = new Fact { Role = Role.Logical, Stride = 1 };
                    else if (op == 85 && constantCarrier.HasValue && source?.Role == Role.Literal
                        && i.Operands[2].Kind == Immediate32 && i.Operands[2].Literals.Length == 1)
                        produced[lane] = new Fact { Role = Role.Literal, Bits = source.Bits >> (int)(i.Operands[2].Literals[0] & 31), Stride = 1 };
                    else if (op == 30 && source?.Role == Role.Logical && Base(i.Operands[2])) produced[lane] = new Fact { Role = Role.Object, Stride = 1 };
                    else if (op == 30 && constantCarrier.HasValue && plan.Stage == 0 && source?.Role == Role.Literal
                        && source.Bits == 0 && Base(i.Operands[2])) produced[lane] = new Fact { Role = Role.ConstantBaseObject, Stride = 1 };
                    else if (op == Bfi && Literal(i.Operands[4], 0)
                        && i.Operands[1].Kind == Immediate32 && i.Operands[1].Literals.Length == 1
                        && (i.Operands[1].Literals[0] & 31u) == 1
                        && i.Operands[2].Kind == Immediate32 && i.Operands[2].Literals.Length == 1)
                    {
                        // BFI(width1,offset,P,0) is exactly (P&1)<<offset; other expressions acquire no eye fact.
                        var physical = Value(i.Operands[3], lane); uint offset = i.Operands[2].Literals[0] & 31u;
                        if (physical?.Role == Role.Physical && physical.Stride == 1 && offset < 31)
                            produced[lane] = new Fact { Role = Role.Eye, Stride = (int)(1u << (int)offset) };
                    }
                    else if (op == Ishl && source != null && (source.Role == Role.Eye || source.Role == Role.Object || source.Role == Role.Physical || source.Role == Role.ConstantBaseObject) && i.Operands[2].Kind == Immediate32 && i.Operands[2].Literals.Length == 1 && i.Operands[2].Literals[0] < 12 && ((long)source.Stride << (int)i.Operands[2].Literals[0]) <= 2048)
                        produced[lane] = new Fact { Role = source.Role, Stride = source.Stride << (int)i.Operands[2].Literals[0] };
                }
                if (op == DxbcStructuredParticleFormat.LoadStructured)
                {
                    DxbcStructuredParticleFormat.OriginalSourceOperandStart(i.Words);
                    Require(DxbcStructuredParticleFormat.OriginalSourceStride(i.Words) == plan.StructuredBufferByteStride,
                        "Original structured load extension stride differs from its declaration/plan");
                    var index = i.Operands[1]; var offset = i.Operands[2]; var resource = i.Operands[3];
                    var indexFact = Value(index, 0);
                    Require(structuredDeclared && index.Selection == 2 && index.Modifier == 0
                        && indexFact?.Role == Role.Object && indexFact.Stride == 1
                        && offset.Kind == Immediate32 && offset.Modifier == 0 && offset.Literals.Length == 1
                        && offset.Literals[0] % 4 == 0 && resource.Modifier == 0 && resource.Selection == 1
                        && IsRegister(resource, Resource, (uint)plan.StructuredBufferRegister.Value),
                        "Original structured read requires its unchanged logical-instance/base index and static field offset");
                    for (int lane = 0; lane < 4; lane++)
                    if ((i.Operands[0].Components & 1 << lane) != 0)
                        Require((ulong)offset.Literals[0] + 4u * (uint)(resource.Components >> (2 * lane) & 3) < (ulong)plan.StructuredBufferByteStride,
                            "Original structured field read crosses its retained record stride");
                    structuredLoads++;
                }
                if (op == Imul && i.Operands[0].Words.SequenceEqual(new[] { (uint)Null << 12 }) && i.Operands[3].Kind == Immediate32
                    && i.Operands[3].Literals.Length == 1 && i.Operands[3].Literals[0] > 0 && i.Operands[3].Literals[0] <= 2048
                    && (i.Words[0] & 0x00fff800u) == 0)
                {
                    // Read every selected lane before a destination can overwrite an aliased source.
                    for (int lane = 0; lane < 4; lane++) if ((i.Operands[1].Components & 1 << lane) != 0)
                    {
                        var source = Value(i.Operands[2], lane);
                        if ((source?.Role == Role.Object || source?.Role == Role.ConstantBaseObject) && source.Stride == 1)
                            produced[lane] = new Fact { Role = source.Role, Stride = (int)i.Operands[3].Literals[0] };
                    }
                }
                for (int position = 0; position < i.Operands.Length; position++)
                {
                    var o = i.Operands[position]; bool destination = position < destinations;
                    Require(o.Kind != IndexableTemp || op == Mov, "Original 2021 indexable temporary access requires MOV");
                    Require(destination ? (o.Kind == Temp || o.Kind == Output || o.Kind == IndexableTemp) && o.Selection == 0 && o.Modifier == 0
                        || o.Kind == OutputDepth && writesDepth || o.Kind == Null && (op == Imul || op == Udiv || op == 77)
                        : o.Kind == Immediate32 || o.Kind == Resource || o.Kind == Sampler || (o.Kind == Temp || o.Kind == Input || o.Kind == Cb || o.Kind == ImmediateCb || o.Kind == IndexableTemp) && (o.Selection == 1 || o.Selection == 2), "Unsupported original 2021 operand");
                    int mask = destination ? o.Components : ReadMask(i, position, plan);
                    foreach (var n in o.Walk())
                    {
                        if (n.Kind == Temp) RequireValid(IsRegister(n, Temp) && n.Indices[0].Immediate < (temporaryCount ?? 0), "Undeclared original 2021 temporary");
                        else if (n.Kind == IndexableTemp)
                        {
                            RequireValid(indexableTemps.Banks.TryGetValue(n.Indices[0].Immediate, out var bank), "Undeclared original 2021 indexable temporary bank");
                            var element = n.Indices[1];
                            // Preserve dynamic GPU indexing; neither stored nor loaded bank values acquire native facts.
                            Require(element.Relative != null || element.Immediate < bank.Item1, "Original 2021 static indexable temporary access is out of bounds");
                            Require((mask & ~bank.Item2) == 0, "Original 2021 indexable temporary access includes undeclared components");
                        }
                        else if (n.Kind == Input || n.Kind == Output)
                        {
                            var masks = n.Kind == Input ? inputMasks : outputMasks;
                            RequireValid(IsRegister(n, n.Kind) && masks.TryGetValue(n.Indices[0].Immediate, out var declared) && (mask & ~declared) == 0, "Undeclared original 2021 I/O component");
                            if (n.Kind == Input) { reads.TryGetValue(n.Indices[0].Immediate, out var previous); reads[n.Indices[0].Immediate] = previous | mask; }
                        }
                        else if (n.Kind == Resource) RequireValid(IsRegister(n, Resource)
                            && (textures.ContainsKey(n.Indices[0].Immediate) || structuredDeclared
                                && n.Indices[0].Immediate == plan.StructuredBufferRegister && op == DxbcStructuredParticleFormat.LoadStructured
                                && position == 3 && n == o), "Undeclared or misused original 2021 resource");
                        else if (n.Kind == Sampler) RequireValid(IsRegister(n, Sampler) && samplers.Contains(n.Indices[0].Immediate), "Undeclared original 2021 sampler");
                        if (n.Kind != Cb) continue;
                        Require(n == o && position >= destinations && n.Indices[0].Relative == null, "Nested or written original 2021 buffer operand");
                        var b = plan.Buffers.SingleOrDefault(b => b.Register == n.Indices[0].Immediate); var row = n.Indices[1].Immediate;
                        declarations.TryGetValue(n.Indices[0].Immediate, out var declaration);
                        RequireValid(b != null && declaration != null && row < declaration.Item1, "Original 2021 buffer read exceeds its declaration");
                        Require(!pixelLoop || loops.Count == 0 || plan.BaseBuffer != b.Register && b.ElementStrideRows == 0,
                            "Original pixel loop cannot read native base or instance arrays");
                        if (plan.BaseBuffer == b.Register)
                        {
                            var index = Value(i.Operands[1], 0);
                            Require(Base(n) && op == 30 && position == 2 && (index?.Role == Role.Logical
                                || constantCarrier.HasValue && plan.Stage == 0 && index?.Role == Role.Literal && index.Bits == 0),
                                constantCarrier.HasValue ? "Original 2021 base read lacks the exact qualified zero-carrier addition"
                                    : "Original 2021 base read lacks the exact logical-input addition"); baseReads++;
                        }
                        var relative = n.Indices[1].Relative;
                        if (relative == null)
                        {
                            Require(b.ElementStrideRows == 0 && (plan.StereoBuffer != b.Register
                                || D3D11OriginalSpiPipelineSource.IsSymmetricCameraPositionAdd(i, plan.StereoBuffer, plan.Buffers, plan.StereoBanks, plan.Textures)
                                || binocularCameraReads.Contains(i.Offset)
                                || literalCameraBasis && b.Rows == 68 && (mask & ~7) == 0
                                    && (row >= 56 && row <= 58 || row >= 60 && row <= 62)
                                || boundedCamera?.AllowsDirectRead(i, n, mask) == true),
                                "Original 2021 paired array read has no proved dynamic source index or exact symmetric camera-position ADD");
                            if ((mask & ~b.ReadableMasks[(int)row]) != 0)
                            {
                                Require(b.PreserveOriginalView, "Original 2021 static read includes padding without an unchanged original-view contract");
                                PreserveViewRead(b, i, declaration.Item1, mask);
                            }
                            continue;
                        }
                        Require(declaration.Item2, "Original 2021 relative read requires dynamic declaration");
                        if (b.ElementStrideRows == 0 && plan.StereoBuffer != b.Register)
                        {
                            if (!DxbcRelativeBufferProof.TryRequireReadable(shader, flow, i, n, declaration.Item1, b.ReadableMasks, mask,
                                new Dictionary<ulong, SignedScalarInputRange>(), out _, out var reason))
                            {
                                Require(b.PreserveOriginalView, reason);
                                PreserveViewRead(b, i, declaration.Item1, mask);
                            }
                            continue;
                        }
                        var fact = Value(relative, 0);
                        if (preserveStereoView && plan.Stage == 0 && plan.StereoBuffer == b.Register
                            && b.ElementStrideRows == 0 && (fact == null || fact.Role != Role.Eye
                                || !plan.StereoBanks.Any(bank => row >= bank.SourceRow && row < bank.SourceRow + bank.RowCount / 2
                                    && fact.Stride == bank.RowCount / 2)))
                        {
                            // Keep the original integer/raw-bit address and its native CB view.
                            // No field, valid-eye, address-range, or value fact follows from it.
                            PreserveViewRead(b, i, declaration.Item1, mask);
                            continue;
                        }
                        Require(fact != null && relative.Modifier == 0 && relative.Selection == 2, "Original 2021 relative address has an unknown reaching definition");
                        int stride;
                        if (plan.StereoBuffer == b.Register)
                        { var bank = plan.StereoBanks.SingleOrDefault(a => row >= a.SourceRow && row < a.SourceRow + a.RowCount / 2); Require(bank != null && fact.Role == Role.Eye && fact.Stride == bank.RowCount / 2, "Original 2021 stereo bank is not indexed by the same source eye"); stride = bank.RowCount / 2; if (bank.SourceRow == 24 && bank.RowCount == 8) vpReads++; }
                        else { Require(b.ElementStrideRows != 0 && (fact.Role == Role.Object
                            || constantCarrier.HasValue && plan.Stage == 0 && fact.Role == Role.ConstantBaseObject) && fact.Stride == b.ElementStrideRows && row < b.ElementStrideRows, "Original 2021 object array address lacks its exact source stride"); stride = b.ElementStrideRows; }
                        Require((ulong)row + (uint)stride < declaration.Item1 && (ulong)row + (uint)stride < (ulong)b.Rows
                            && (mask & ~b.ReadableMasks[(int)row]) == 0 && (mask & ~b.ReadableMasks[(int)row + stride]) == 0, "Original 2021 paired read exceeds fields/declaration bounds");
                    }
                }
                foreach (var destination in i.Operands.Take(destinations).Where(o => o.Kind != Null && o.Kind != OutputDepth))
                {
                    var register = destination.Indices[0].Immediate;
                    bool clippedRoutingWrite = clippedExit != null && clippedExit.RoutingWriteOffsets.Contains(i.Offset);
                    if (!clippedRoutingWrite && plan.Stage == 1 && destination.Kind == Output && layer.Any(s => s.Register == register && (s.Mask & destination.Components) != 0))
                    { int lane = Enumerable.Range(0, 4).Single(l => (layer[0].Mask & 1 << l) != 0); Require(produced[lane]?.Role == Role.Eye && produced[lane].Stride == 1, "Original 2021 layer output is not original input parity"); }
                    if (!clippedRoutingWrite && destination.Kind == Output && viewport.Any(s => s.Register == register && (s.Mask & destination.Components) != 0))
                    { Require(produced[0]?.Role == Role.Eye && produced[0].Stride == 1, "Original viewport output does not route the proved source eye"); }
                    if (!clippedRoutingWrite && plan.Stage == 1 && destination.Kind == Output && carrier.Any(s => s.Register == register && (s.Mask & destination.Components) != 0))
                    { int lane = Enumerable.Range(0, 4).Single(l => (carrier[0].Mask & 1 << l) != 0); Require(op == Mov && (constantCarrier.HasValue ? Literal(i.Operands[1], constantCarrier.Value)
                            : unobservedCarrier && plan.Stage == 1 || produced[lane]?.Role == (plan.Stereo ? Role.Physical : Role.Logical) && produced[lane].Stride == 1),
                            constantCarrier.HasValue ? "Original 2021 flat carrier does not retain the qualified literal bits"
                                : "Original 2021 flat carrier does not retain the original source input"); }
                    if (destination.Kind != Temp) continue;
                    for (int lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                    { state.Remove(Key(destination, lane)); var value = destinations == 1 || System.Array.IndexOf(i.Operands, destination) == 1 ? produced[lane] : null; if (value != null) state[Key(destination, lane)] = value; }
                }
            }
            Require(loops.Count == 0 && branches.Count == 0, "Original 2021 source control flow is unbalanced");
            var routingOutputs = layer.Concat(carrier.Where(output => !unobservedCarrier || (output.Mask & ~output.UsedMask) != 0)).Concat(viewport).ToArray();
            if (plan.Stage == 1 && routingOutputs.Length != 0)
            {
                var written = definiteOutputs ?? DxbcAcyclicOutputProof.RequireWritten(shader);
                Require(routingOutputs.All(output => written.TryGetValue(output.Register, out var mask) && (output.Mask & ~mask) == 0),
                    "Original 2021 source lacks a definite written routing lane at its exit");
            }
            Require(!plan.BaseBuffer.HasValue || baseReads > 0, "Original 2021 base source has no independently proved read");
            Require(!structuredDeclared || structuredLoads > 0, "Original structured source has no proved original record read");
            foreach (var input in inputs)
            { reads.TryGetValue(input.Register, out var mask); RequireValid((mask & input.Mask & ~input.UsedMask) == 0, "Original 2021 input read exceeds the signature used mask"); }
            return new Source { Shader = shader, Inputs = inputs, Outputs = outputs, Reads = reads, DeclaredInputs = inputMasks, VpReads = vpReads, WritesDepth = writesDepth,
                ViewReads = viewReads.Count == 0 ? null : Array.AsReadOnly(viewReads.ToArray()),
                ExitWrites = plan.Stage == 1 && (returns > 1 || vertexSwitch) ? definiteOutputs : null };
        }

        // Each syntactic conditional path is possible. Terminated arms contribute
        // their own exit writes, but cannot establish outputs in a continuing arm.
        private static Dictionary<uint, int> RequireVertexWrittenAtReturns(Shader shader, DxbcStructuredControlFlow flow)
        {
            var instructions = shader.Instructions;
            Dictionary<uint, int> exits = null;
            Visit(0, instructions.Length, new Dictionary<uint, int>(), 0);
            Require(exits != null, "Original vertex source lacks a qualified return");
            return exits;

            bool Visit(int start, int end, Dictionary<uint, int> state, int depth)
            {
                for (int index = start; index < end; index++)
                {
                    var instruction = instructions[index];
                    if (IsDeclaration(instruction.Opcode)) continue;
                    if (instruction.Opcode == Ret)
                    {
                        Require(index == instructions.Length - 1 || depth > 0,
                            "Original vertex early return requires a conditional arm");
                        if (exits == null) exits = new Dictionary<uint, int>(state);
                        else Intersect(exits, state);
                        return false;
                    }
                    if (instruction.Opcode == Switch)
                    {
                        int close = flow.Ends[index];
                        Require(!Enumerable.Range(index + 1, close - index - 1).Any(i => instructions[i].Opcode == Ret),
                            "Original vertex early return cannot leave an opaque switch");
                        index = close;
                        continue;
                    }
                    if (instruction.Opcode == 31)
                    {
                        int close = flow.Ends[index];
                        int alternate = Enumerable.Range(index + 1, close - index - 1)
                            .Where(i => instructions[i].Opcode == 18 && flow.Ends[i] == close).DefaultIfEmpty(close).Single();
                        var yes = new Dictionary<uint, int>(state); var no = new Dictionary<uint, int>(state);
                        bool yesContinues = Visit(index + 1, alternate, yes, depth + 1);
                        bool noContinues = alternate == close || Visit(alternate + 1, close, no, depth + 1);
                        state.Clear();
                        if (yesContinues || noContinues)
                        {
                            foreach (var item in yesContinues ? yes : no) state[item.Key] = item.Value;
                            if (yesContinues && noContinues) Intersect(state, no);
                        }
                        if (!yesContinues && !noContinues) return false;
                        index = close;
                        continue;
                    }
                    foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Where(o => o.Kind == Output))
                    {
                        uint register = destination.Indices[0].Immediate;
                        state.TryGetValue(register, out int mask); state[register] = mask | destination.Components;
                    }
                }
                return true;
            }

            void Intersect(Dictionary<uint, int> target, Dictionary<uint, int> other)
            {
                foreach (uint register in target.Keys.ToArray())
                {
                    int mask = other.TryGetValue(register, out int value) ? target[register] & value : 0;
                    if (mask == 0) target.Remove(register); else target[register] = mask;
                }
            }
        }

        internal static int ReadMask(Instruction i, int position, Original2021StagePlan plan)
        {
            var o = i.Operands[position]; if (o.Selection == 2) return 1 << o.Components; if (o.Kind == Immediate32 || o.Kind == Resource || o.Kind == Sampler) return 0;
            Require(o.Selection == 1, "Original 2021 source requires a swizzle or scalar selection");
            int op = i.Opcode; int active = op == 31 || op == 13 || op == 3 ? 1 : op == 15 ? 3 : op == Dp3 ? 7 : op == 17 ? 15 : i.Operands[0].Kind == Null ? 0 : i.Operands[0].Components;
            if (op == Imul || op == Udiv || op == 77) active |= i.Operands[1].Kind == Null ? 0 : i.Operands[1].Components;
            active = DxbcTextureAccess.ActiveSourceMask(i, position, active, plan.Textures);
            int mask = 0; for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (o.Components >> (lane * 2) & 3); return mask;
        }
    }
}
