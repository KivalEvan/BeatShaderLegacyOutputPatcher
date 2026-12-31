using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Retargets bounded original SM4.0/SM5.0 stages using metadata-proved buffer/resource semantics; never recompiles or substitutes programs.</summary>
    public static partial class D3D11ProgramRetargeter
    {
        /// <summary>Copies and validates a DXBC container, applies only requested stereo/binding edits, and recomputes its checksum.</summary>
        /// <remarks>Concurrent calls are independent. Structured IF, LOOP and scalar-integer SWITCH blocks are preserved;
        /// SWITCH permits consecutive labels, not nonempty fallthrough to another label. CONTINUE targets the innermost LOOP;
        /// native induction proofs reject it when it could skip their required terminal increment. Relative-read proofs remain bounded:
        /// native induction bodies and pure-relative eye-matrix proofs do not infer ranges through SWITCH.
        /// Switched programs require relocated relative stereo reads to use a direct eye-derived index before control starts.
        /// Relocated stereo reads, including unmasked plans, must stay in their original declared semantic bank and its target bank.
        /// Relative indices require a MOV/ISHL proof for both original source eyes 0 and 1. No native eye values are inferred.
        /// An incoming lane can be read inside a branch before its first possible overwrite. A loop must
        /// preserve it across every iteration. Acyclic paths can reestablish matching values at a join.
        /// Success proves structural edits only. The caller must implement reported runtime buffer/resource/pass requirements.</remarks>
        /// <param name="program">Complete original DXBC bytes, not retained or modified.</param>
        /// <param name="plan">Immutable binding plan proved against the original envelope and serialized program metadata.</param>
        /// <returns>A caller-owned program/report or an explicit rejection without partial output.</returns>
        public static StageConversionResult Convert(byte[] program, ProgramRetargetingPlan plan)
            => ConvertCore(program, plan, false);

        // Only for a full-eye viewport. The caller validates the resulting
        // vertex/pixel link against its mesh, instance or capture contract.
        internal static StageConversionResult ConvertDoubleWide(byte[] program, ProgramRetargetingPlan plan)
            => ConvertCore(program, plan, false, doubleWide: true);

        // Source-only graph qualification supplies a mandatory exact original draw/ID contract.
        internal static StageConversionResult ConvertWithOriginalVertexId(byte[] program, ProgramRetargetingPlan plan)
            => ConvertCore(program, plan, true);

        internal static StageConversionResult ConvertWithTypedOriginalVertexId(byte[] program, ProgramRetargetingPlan plan)
            => ConvertCore(program, plan, true, typedOriginalVertexId: true);

        internal static StageConversionResult ConvertWithNativeGlobals(byte[] program, ProgramRetargetingPlan plan,
            NativeGlobalLayout globals) => ConvertCore(program, plan, false, globals);

        private static StageConversionResult ConvertCore(byte[] program, ProgramRetargetingPlan plan, bool originalVertexId, NativeGlobalLayout globals = null, bool typedOriginalVertexId = false, bool doubleWide = false)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                var bytes = (byte[])program.Clone();
                // Only the ordinary route is determined by the bytes and binding plan.
                // Native global remaps and special input modes have additional context.
                if (DxbcParsingScope.Current == null || globals != null || originalVertexId || typedOriginalVertexId || doubleWide)
                    return Rewrite(bytes, plan, originalVertexId, globals, typedOriginalVertexId, doubleWide);

                var key = new DxbcParsingScope.ByteKey(bytes);
                var cached = CachedStageConversion.Find(key, plan);
                if (cached != null) return cached.CopyResult();
                var result = Rewrite(bytes, plan, false);
                CachedStageConversion.Store(key, plan, result);
                return result;
            }
            catch (UnsupportedProgramException exception) { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        /// <summary>Checks understood constant-buffer declarations and direct read bounds without requesting conversion.</summary>
        /// <param name="program">Original DXBC bytes, copied immediately and not retained.</param>
        /// <returns>Typed validation. Unknown instructions remain unsupported, but do not hide errors in independently decoded declarations or reads.</returns>
        /// <remarks>This does not prove relative index ranges, metadata agreement, runtime values, or conversion eligibility.</remarks>
        public static ProgramValidationResult ValidateConstantBufferAccesses(byte[] program)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            var data = (byte[])program.Clone();
            try
            {
                var sections = ParseContainer(data); ValidateChecksum(data);
                var section = DxbcProgramModel.ShaderSection(sections);
                RequireValid(section.Data.Length % 4 == 0, "Token data is not DWORD-aligned");
                var words = new uint[section.Data.Length / 4];
                for (var i = 0; i < words.Length; i++) words[i] = ReadUInt32(section.Data, i * 4);
                RequireValid(words.Length >= 2 && words[1] == words.Length, "Invalid shader token count");
                var stream = new WordView(words);
                var instructions = new List<Instruction>(); UnsupportedProgramException unsupported = null;
                for (var cursor = 2; cursor < words.Length;)
                {
                    int length = InstructionLength(words[cursor], words.Length - cursor > 1 ? words[cursor + 1] : 0, words.Length - cursor);
                    try { instructions.Add(DecodeInstruction(stream.Slice(cursor, length), cursor)); }
                    catch (UnsupportedProgramException exception) when (exception.Kind == ProgramRejectionKind.Unsupported)
                    { if (unsupported == null) unsupported = exception; }
                    cursor += length;
                }
                DxbcImmediateConstantBuffer.Validate(instructions);
                var buffers = new Dictionary<uint, Tuple<uint, bool>>();
                foreach (var instruction in instructions.Where(i => i.Opcode == DclCb))
                {
                    var operand = instruction.Operands[0];
                    Require(operand.Kind == Cb && operand.Modifier == 0 && operand.Indices.All(i => i.Relative == null), "Unsupported constant-buffer declaration operand");
                    var slot = operand.Indices[0].Immediate; var rows = operand.Indices[1].Immediate;
                    RequireValid(slot < 15 && rows > 0 && !buffers.ContainsKey(slot), "Invalid or duplicate constant-buffer declaration");
                    RequireLimit(rows <= 4096, "Constant-buffer declaration exceeds the 4096-row limit");
                    buffers.Add(slot, Tuple.Create(rows, (instruction.Words[0] & 0x800u) != 0));
                }
                foreach (var operand in instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands.SelectMany(o => o.Walk())).Where(o => o.Kind == Cb))
                    RequireValid(buffers.TryGetValue(operand.Indices[0].Immediate, out var buffer)
                        && operand.Indices[1].Immediate < buffer.Item1 && (operand.Indices[1].Relative == null || buffer.Item2),
                        "Undeclared buffer row or indexing mode");
                return new ProgramValidationResult(unsupported?.Kind ?? ProgramRejectionKind.None,
                    unsupported == null ? new string[0] : new[] { unsupported.Message });
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        /// <summary>Proves an original vertex/fragment instance-carrier link after checking both stage plans and their closed index uses.</summary>
        /// <remarks>The caller must invoke this for every pairing allowed by the original pass, tier and keyword selectors.
        /// Registers can differ across stages; semantic name, index, type and written/read components must agree.
        /// Validated SV_IsFrontFace is generated by the rasterizer and needs no vertex output.
        /// This does not supply a native draw, pipeline binding, original buffers or source-eye resources.</remarks>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalInstanceLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
        {
            if (vertexProgram == null || fragmentProgram == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                Require(vertexPlan.Stage == 1 && fragmentPlan.Stage == 0 && vertexPlan.InstanceStage != null && fragmentPlan.InstanceStage != null
                    && vertexPlan.InstanceStage.Mode == fragmentPlan.InstanceStage.Mode
                    && vertexPlan.InstanceStage.TransfersInstanceId == fragmentPlan.InstanceStage.TransfersInstanceId, "Instance link requires matching original vertex/fragment modes");
                SignatureElement[] Read(byte[] data, ProgramRetargetingPlan plan, bool output)
                {
                    var bytes = (byte[])data.Clone(); var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                    var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                    var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                    var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
                    Validate(shader, inputs, outputs, plan);
                    return output ? outputs : inputs;
                }
                var producer = Read(vertexProgram, vertexPlan, true); var consumer = Read(fragmentProgram, fragmentPlan, false);
                if (vertexPlan.InstanceStage.TransfersInstanceId)
                {
                    var source = DxbcInstanceStageProof.Carrier(producer, false); var target = DxbcInstanceStageProof.Carrier(consumer, false);
                    Require(source.SemanticIndex == target.SemanticIndex && source.ComponentType == target.ComponentType && source.Mask == target.Mask,
                        "Original instance carrier signatures do not link");
                }
                // The validated scalar front-face input is generated by the rasterizer.
                foreach (var input in consumer.Where(s => s.UsedMask != 0 && s.SystemValue != IsFrontFace))
                {
                    var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                    Require(matches.Length == 1 && matches[0].ComponentType == input.ComponentType && matches[0].SystemValue == input.SystemValue
                        && (input.UsedMask & ~matches[0].Mask) == 0 && (input.UsedMask & matches[0].UsedMask) == 0,
                        "Consumed original fragment signature lacks a compatible written vertex output");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        /// <summary>Validates both original particle stages and consumed vertex varyings against their written producers.</summary>
        /// <remarks>The caller must qualify and invoke every original static/procedural selector pair. An explicitly qualified UInt32 ordinary carrier may remain signature-only and unread in the fragment.
        /// Validated SV_IsFrontFace comes from the rasterizer.
        /// Native draw, structured resource, base, capture and same-eye delivery remain unfulfilled obligations.</remarks>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalParticleLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, false);

        /// <summary>Validates original noninstanced SM4 or SM5 stages and consumed vertex varyings against their written producers.</summary>
        /// <remarks>Both models must match. Validated SV_IsFrontFace comes from the rasterizer.
        /// Original buffers/resources and dispatch must be independently qualified; no native values or admission are supplied.</remarks>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalStaticLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true);

        /// <summary>Validates an original whole-source static stage pair using only varying definitions outside loops.</summary>
        /// <remarks>Requires matching SM4/SM5 models and a single final return. Structured loops are retained verbatim but
        /// contribute no definite output writes; every consumed varying must be written outside all loops on both sides of each IF.
        /// This proves definitions on completed paths, not loop termination or native execution. Original inputs, resources,
        /// selectors and draw association remain independently qualified, mandatory unfulfilled caller obligations.</remarks>
        /// <param name="vertexProgram">Complete original vertex DXBC, copied and never retained.</param>
        /// <param name="vertexPlan">Qualified original static vertex bindings and eye contract.</param>
        /// <param name="fragmentProgram">Complete original fragment DXBC, copied and never retained.</param>
        /// <param name="fragmentPlan">Qualified original static fragment bindings and matching eye contract.</param>
        /// <returns>A typed qualification or rejection; no bytecode modification or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalSourceStaticLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true, retainSourceLoops: true);

        /// <summary>Proves an original ordinary-instance vertex linked to a fragment with no instance input, carrier, base or arrays.</summary>
        /// <remarks>The vertex must retain its closed index proof. An emitted instance carrier may link only to its matching
        /// signature-only fragment input with no declaration or executable use. Both stages require the same model and dispatch.
        /// Every consumed original varying must have a compatible output written on every vertex path. Existing link entry points retain their guards.
        /// Original selectors, native buffers, resources, draw association and runtime admission remain caller obligations.</remarks>
        /// <param name="vertexProgram">Complete original vertex DXBC, copied and never retained.</param>
        /// <param name="vertexPlan">Proved original ordinary-instance vertex bindings and index contract.</param>
        /// <param name="fragmentProgram">Complete original fragment DXBC, copied and never retained.</param>
        /// <param name="fragmentPlan">Original fragment bindings with no instance-dependent input or arrays.</param>
        /// <returns>A typed qualification or rejection; no native inputs or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalVertexInstanceStaticFragmentLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true, vertexInstanceStaticFragment: true);

        internal static ProgramValidationResult ValidateOriginalSourceVertexIdLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true, true);

        internal static ProgramValidationResult ValidatePackedMeshVertexIdLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true, true,
                retainSourceLoops: true, typedOriginalVertexId: true);

        internal static ProgramValidationResult ValidatePackedMeshVertexInstanceStaticFragmentLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan)
            => ValidateOriginalStaticOrParticleLink(vertexProgram, vertexPlan, fragmentProgram, fragmentPlan, true,
                vertexInstanceStaticFragment: true, retainSourceLoops: true);

        private static ProgramValidationResult ValidateOriginalStaticOrParticleLink(byte[] vertexProgram, ProgramRetargetingPlan vertexPlan,
            byte[] fragmentProgram, ProgramRetargetingPlan fragmentPlan, bool allowStaticSm5, bool originalVertexId = false, bool vertexInstanceStaticFragment = false, bool retainSourceLoops = false, bool typedOriginalVertexId = false)
        {
            if (vertexProgram == null || fragmentProgram == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                Require(vertexPlan.Stage == 1 && fragmentPlan.Stage == 0 && fragmentPlan.ProceduralParticle == null
                    && (!allowStaticSm5 || vertexPlan.ProceduralParticle == null)
                    && vertexPlan.ObjectInstancing == null && fragmentPlan.ObjectInstancing == null
                    && (vertexInstanceStaticFragment ? vertexPlan.InstanceStage != null
                        && vertexPlan.ProceduralParticle == null : vertexPlan.InstanceStage == null)
                    && fragmentPlan.InstanceStage == null
                    && vertexPlan.StereoInstancing == fragmentPlan.StereoInstancing,
                    "Particle link requires matching original vertex/fragment dispatch");
                var written = new Dictionary<uint, int>();
                uint sourceModel = 0;
                SignatureElement[] Read(byte[] data, ProgramRetargetingPlan plan, bool output)
                {
                    var bytes = (byte[])data.Clone(); var sections = ParseContainer(bytes); ValidateChecksum(bytes);
                    var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                    uint model = shader.Version & 0xffffu;
                    Require(allowStaticSm5 ? model == 0x40u || model == 0x50u : model == (vertexPlan.ProceduralParticle == null ? 0x40u : 0x50u), "Original stages require a qualified static/procedural model");
                    if (output) sourceModel = model;
                    else Require(model == sourceModel, "Original vertex/fragment shader models must match");
                    var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                    var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
                    Validate(shader, inputs, outputs, plan, originalVertexId, typedOriginalVertexId);
                    if (!output && vertexInstanceStaticFragment && vertexPlan.InstanceStage.TransfersInstanceId)
                        Require(DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, inputs, false),
                            "Original static fragment requires an unread, undeclared instance carrier");
                    if (!output && (vertexPlan.ProceduralParticle?.TransfersUnusedInstanceId ?? false))
                        DxbcProceduralParticleProof.RequireUnusedConsumer(shader, inputs);
                    if (output)
                    {
                        written = retainSourceLoops
                            ? DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(shader)
                            : DxbcAcyclicOutputProof.RequireWritten(shader);
                    }
                    return output ? outputs : inputs;
                }
                var producer = Read(vertexProgram, vertexPlan, true); var consumer = Read(fragmentProgram, fragmentPlan, false);
                if (vertexInstanceStaticFragment && vertexPlan.InstanceStage.TransfersInstanceId)
                {
                    var source = DxbcInstanceStageProof.Carrier(producer, false);
                    var target = DxbcInstanceStageProof.Carrier(consumer, false);
                    Require(source.SemanticIndex == target.SemanticIndex && source.ComponentType == target.ComponentType
                        && source.Mask == target.Mask && written.TryGetValue(source.Register, out int mask) && (mask & source.Mask) == source.Mask,
                        "Unread original fragment instance carrier lacks its exact written vertex output");
                }
                if (vertexPlan.ProceduralParticle?.TransfersUnusedInstanceId ?? false)
                foreach (var input in consumer.Where(DxbcProceduralParticleProof.IsOrdinaryCarrier))
                {
                    var output = producer.Where(DxbcProceduralParticleProof.IsOrdinaryCarrier).ToArray();
                    Require(output.Length == 1 && output[0].SemanticIndex == input.SemanticIndex && output[0].ComponentType == input.ComponentType
                        && output[0].Mask == input.Mask && written.TryGetValue(output[0].Register, out int mask) && mask == 1,
                        "Unused original particle carrier lacks its exact written UInt32 vertex output");
                }
                if (originalVertexId)
                foreach (var input in consumer.Where(s => s.SystemValue == 0 && s.ComponentType == 1))
                {
                    var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                    Require(input.Mask == 1 && input.UsedMask == 0 && matches.Length == 1 && matches[0].SystemValue == 0
                        && matches[0].ComponentType == 1 && matches[0].Mask == 1
                        && written.TryGetValue(matches[0].Register, out int mask) && (mask & 1) != 0,
                        "Unread original UInt32 source carrier lacks its exact written vertex output");
                }
                // The validated scalar front-face input is generated by the rasterizer.
                foreach (var input in consumer.Where(s => s.UsedMask != 0 && s.SystemValue != IsFrontFace))
                {
                    var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                    Require(matches.Length == 1 && matches[0].ComponentType == input.ComponentType && matches[0].SystemValue == input.SystemValue
                        && (input.UsedMask & ~matches[0].Mask) == 0 && (input.UsedMask & matches[0].UsedMask) == 0
                        && written.TryGetValue(matches[0].Register, out int mask) && (input.UsedMask & ~mask) == 0,
                        "Consumed original particle fragment signature lacks a compatible written vertex output");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException exception) { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        private sealed class Layout
        {
            internal uint Temporaries, TotalTemporaryRegisters, InputVertices;
            internal Dictionary<uint, Tuple<uint, bool>> Buffers;
            internal Dictionary<uint, int> Inputs, Outputs, InputReads;
            internal Instruction FirstExecutable;
            internal Instruction ObjectInstanceRead;
            internal DxbcInstanceStageProof InstanceStageProof;
            internal Instruction ParticleInstanceRead;
            internal Instruction ParticleCarrierWrite;
            internal bool CheckedStereoRows;
        }

        private static Layout Validate(Shader shader, SignatureElement[] inputs, SignatureElement[] outputs, ProgramRetargetingPlan plan, bool originalVertexId = false, bool typedOriginalVertexId = false, bool doubleWide = false)
        {
            DxbcProgramModel.RequireStage(shader.Version, plan.Stage);
            RequireValid(plan.Buffers.All(b => b != null) && plan.Textures.All(t => t != null)
                && plan.EyeLocations.All(e => e != null) && plan.StereoRows.All(r => r != null)
                && plan.SignedScalarInputRanges.All(r => r != null), "Null metadata binding descriptor");
            Require(!originalVertexId || (plan.Stage == 0 || plan.Stage == 1) && !plan.StereoBuffer.HasValue
                && plan.StereoRows.Count == 0 && (typedOriginalVertexId || plan.Buffers.All(b => b.ReadableMasks == null))
                && plan.Textures.All(t => !t.StereoArray) && plan.PerEyeScalarTail == null
                && plan.SignedScalarInputRanges.Count == 0 && plan.ObjectInstancing == null
                && plan.InstanceStage == null && plan.ProceduralParticle == null,
                "Original VertexID requires a whole-source noninstanced native plan");
            RequireValid(plan.Buffers.Select(b => b.Register).Distinct().Count() == plan.Buffers.Count
                && plan.Textures.Select(t => t.Register).Distinct().Count() == plan.Textures.Count
                && plan.Samplers.Distinct().Count() == plan.Samplers.Count, "Duplicate metadata resource slots");
            RequireValid(plan.EyeLocations.Select(e => Tuple.Create(e.Register, e.Row, e.Component)).Distinct().Count() == plan.EyeLocations.Count,
                "Duplicate eye binding locations");
            RequireValid(plan.Samplers.All(s => s >= 0 && s < 16), "Invalid metadata sampler slot");
            var buffers = new Dictionary<uint, Tuple<uint, bool>>();
            var textures = new Dictionary<uint, int>(); var samplers = new HashSet<uint>();
            var defaultSamplers = new HashSet<uint>();
            var inputMasks = new Dictionary<uint, int>(); var outputMasks = new Dictionary<uint, int>();
            var inputReads = new Dictionary<uint, int>();
            var inputSystems = new Dictionary<uint, uint>(); var outputSystems = new Dictionary<uint, uint>();
            uint? temps = null; uint vertices = 0; bool primitive = false;
            var indexableTemps = new IndexableTemporaryLayout();
            Instruction firstExecutable = null;
            foreach (var instruction in shader.Instructions)
            {
                if (!IsDeclaration(instruction.Opcode)) { if (firstExecutable == null) firstExecutable = instruction; continue; }
                RequireValid(firstExecutable == null, "Declaration after executable code");
                var opcode = instruction.Opcode;
                if (opcode == CustomData) continue; // Shader-owned words validated by DecodeShader and retained verbatim.
                if (opcode == DclTemps)
                {
                    RequireValid(!temps.HasValue, "Duplicate or invalid temporary declaration");
                    RequireLimit(instruction.Suffix[0] <= 4094, "Duplicate or invalid temporary declaration");
                    temps = instruction.Suffix[0]; continue;
                }
                if (opcode == DclIndexableTemp)
                {
                    indexableTemps.Declare(instruction.Suffix[0], instruction.Suffix[1], instruction.Suffix[2]);
                    continue;
                }
                if (opcode == 92 || opcode == 93 || opcode == 94)
                { Require(plan.Stage == 2 && (opcode != 94 || instruction.Suffix[0] > 0 && instruction.Suffix[0] <= 1024), "Invalid geometry declaration"); continue; }
                if (opcode == 106) { Require(plan.Stage != 2, "Unsupported geometry global flags"); continue; }
                var operand = instruction.Operands[0];
                Require(operand.Modifier == 0 && operand.Indices.All(i => i.Relative == null), "Modified or relative declaration operand");
                if (opcode == DclOutput && operand.Kind == OutputDepth) continue; // Validated separately; never enter the o# mask table.
                if (opcode == DclCb)
                {
                    Require(operand.Kind == Cb && operand.Selection == 1 && operand.Components == 0xe4, "Invalid constant-buffer declaration");
                    var slot = operand.Indices[0].Immediate; var rows = operand.Indices[1].Immediate;
                    var metadata = plan.Buffers.SingleOrDefault(b => b.Register == slot);
                    RequireValid(metadata != null && rows > 0 && rows <= metadata.Rows && !buffers.ContainsKey(slot), "Constant-buffer declaration/metadata mismatch");
                    buffers.Add(slot, Tuple.Create(rows, (instruction.Words[0] & 0x800) != 0)); continue;
                }
                if (opcode == 88)
                {
                    Require(IsRegister(operand, Resource), "Invalid texture declaration");
                    var slot = operand.Indices[0].Immediate; var dimension = (int)(instruction.Words[0] >> 11 & 31);
                    var metadata = plan.Textures.SingleOrDefault(t => t.Register == slot);
                    RequireValid(metadata != null && metadata.Dimension == dimension && !textures.ContainsKey(slot), "Texture declaration/metadata mismatch or unsupported return type");
                    Require(instruction.Suffix[0] == 0x5555, "Texture declaration/metadata mismatch or unsupported return type");
                    textures.Add(slot, dimension); continue;
                }
                if (opcode == 90)
                {
                    RequireValid(IsRegister(operand, Sampler) && plan.Samplers.Contains((int)operand.Indices[0].Immediate)
                        && samplers.Add(operand.Indices[0].Immediate), "Sampler declaration/metadata mismatch");
                    if ((instruction.Words[0] & 0x800) == 0) defaultSamplers.Add(operand.Indices[0].Immediate);
                    continue;
                }
                if (opcode == DxbcStructuredParticleFormat.DclStructured)
                {
                    Require(plan.ProceduralParticle != null && plan.Stage == 1 && plan.Textures.Count == 0
                        && operand.Words[0] == 0x00107000u && operand.Indices[0].Immediate == plan.ProceduralParticle.ResourceRegister
                        && instruction.Suffix[0] == plan.ProceduralParticle.ElementStrideBytes,
                        "Structured resource requires the exact original procedural-particle contract");
                    continue;
                }
                var input = opcode == DclInput || opcode == DclInputSgv || opcode == 97 || opcode >= 98 && opcode <= 100;
                if (operand.Kind == PrimitiveId)
                { Require(plan.Stage == 2 && opcode == DclInput && !primitive, "Unsupported primitive-id declaration"); primitive = true; continue; }
                Require(operand.Kind == (input ? Input : Output) && operand.Selection == 0 && operand.Components > 0, "Invalid input/output declaration");
                Require(operand.Indices.Length == (input && plan.Stage == 2 ? 2 : 1), "Input/output dimensions do not match the stage");
                if (input && plan.Stage == 2)
                { var count = operand.Indices[0].Immediate; Require(count > 0 && count <= 32 && (vertices == 0 || vertices == count), "Inconsistent geometry input vertex count"); vertices = count; }
                var register = operand.Indices.Last().Immediate;
                var masks = input ? inputMasks : outputMasks; var systems = input ? inputSystems : outputSystems;
                var system = instruction.Suffix.Length == 0 ? 0 : instruction.Suffix[0];
                var face = input && plan.Stage == 0 && opcode == 99 && system == IsFrontFace;
                var instance = input && plan.Stage == 1 && opcode == DclInputSgv && system == InstanceId
                    && (plan.ObjectInstancing != null && register == plan.ObjectInstancing.InputRegister
                        || plan.InstanceStage != null && register == DxbcInstanceStageProof.Carrier(inputs, true).Register
                        || plan.ProceduralParticle != null && register == plan.ProceduralParticle.InputRegister) && operand.Components == 1;
                var vertexId = originalVertexId && input && plan.Stage == 1 && opcode == DclInputSgv && system == 6 && operand.Components == 1;
                Require(register < 32 && (system == 0 || system == Position || (face || instance || vertexId) && operand.Components == 1), "Unsupported original input/output semantic");
                Require((opcode != DclInputSgv || instance || vertexId) && (opcode != 99 || face) && opcode != 102, "Already instanced/system-generated program");
                // Compilers can declare disjoint packed semantics separately (for example o0.xy and o0.zw).
                if (masks.TryGetValue(register, out var previousMask))
                {
                    RequireValid((previousMask & operand.Components) == 0 && systems[register] == system, "Overlapping or incompatible input/output declarations");
                    masks[register] = previousMask | operand.Components;
                }
                else { masks.Add(register, operand.Components); systems.Add(register, system); }
            }
            Require(firstExecutable != null && shader.Instructions.Last().Opcode == Ret, "A terminal return is required");
            ValidateIo(inputs, inputMasks, inputSystems, primitive, true, plan.Stage, plan.ObjectInstancing, plan.InstanceStage, plan.ProceduralParticle, originalVertexId);
            var particleCarrier = DxbcProceduralParticleProof.RequireCarrierWrite(shader, outputs, plan);
            ValidateIo(outputs, outputMasks, outputSystems, false, false, plan.Stage, null, plan.InstanceStage, plan.ProceduralParticle, originalVertexId && inputs.Any(e => e.SystemValue == 6 && e.UsedMask != 0), doubleWide);
            var temporaryCount = temps ?? 0;
            indexableTemps.RequireBudget(temporaryCount);
            var control = DxbcStructuredControlFlow.Create(shader);
            var scalarRanges = new Dictionary<ulong, SignedScalarInputRange>();
            foreach (var range in plan.SignedScalarInputRanges)
            {
                RequireValid(!scalarRanges.ContainsKey(range.LocationKey), "Duplicate signed scalar input range location");
                var metadata = plan.Buffers.SingleOrDefault(b => b.Register == range.Register);
                RequireValid(metadata != null && range.Row < metadata.Rows && metadata.ReadableMasks != null
                    && (metadata.ReadableMasks[range.Row] & (1 << range.Component)) != 0
                    && buffers.TryGetValue((uint)range.Register, out var declaration) && range.Row < declaration.Item1,
                    "Signed scalar input range has no declared readable metadata component");
                Require(plan.StereoBuffer != range.Register
                    && !plan.EyeLocations.Any(e => e.Register == range.Register && e.Row == range.Row)
                    && (plan.PerEyeScalarTail == null || plan.PerEyeScalarTail.Register != range.Register || plan.PerEyeScalarTail.SourceRow != range.Row),
                    "Signed scalar input range overlaps a rewritten stereo field");
                scalarRanges.Add(range.LocationKey, range);
            }
            var relativeReads = new List<Tuple<Instruction, Operand, uint, IReadOnlyList<int>, int>>();
            var stereoReads = new List<Tuple<Instruction, Operand, int>>();
            foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
            {
                var opcode = instruction.Opcode;
                if (doubleWide && opcode == DxbcStructuredParticleFormat.Rcp)
                {
                    var src = instruction.Operands[1];
                    Require(plan.Stage == 0 && instruction.Operands[0].Kind == Temp && src.Kind == Temp &&
                        (src.Modifier == 0 || src.Modifier == 2), "Unqualified reciprocal in packed color fragment");
                }
                else if (opcode == DxbcStructuredParticleFormat.Rcp || opcode == DxbcStructuredParticleFormat.Ubfe || opcode == DxbcStructuredParticleFormat.LoadStructured)
                {
                    Require(plan.ProceduralParticle != null, "SM5 particle arithmetic/resources require the original procedural-particle contract");
                    if (opcode == DxbcStructuredParticleFormat.Rcp || opcode == DxbcStructuredParticleFormat.Ubfe)
                        foreach (var source in instruction.Operands.Skip(1))
                            Require((source.Kind == Temp || source.Kind == Input || source.Kind == Cb || source.Kind == Immediate32)
                                && source.Modifier == 0, "Unqualified particle reciprocal/unsigned-bitfield source");
                }
                if (opcode == Ieq || opcode == Ilt || opcode == Imad || opcode == Imax || opcode == Imin || opcode == Imul || opcode == Ine || opcode == Ineg || opcode == Ishr || opcode == Udiv || opcode == Uge || opcode == Umin || opcode == Not || opcode == Xor)
                {
                    foreach (var source in instruction.Operands.Skip(opcode == Imul || opcode == Udiv ? 2 : 1))
                    {
                        Require(source.Kind == Temp || source.Kind == Input || source.Kind == Cb || source.Kind == Immediate32,
                            "Invalid integer source operand");
                        // IMAD, IMAX, IMIN and IMUL document source NEG as integer
                        // two's complement. Float ABS/ABSNEG are never equivalent.
                        Require(source.Modifier == 0 || (opcode == Imad || opcode == Imax || opcode == Imin || opcode == Imul) && source.Modifier == 1,
                            "Unsupported integer source modifier");
                    }
                }
                if (opcode == Ftoi)
                {
                    // FTOI applies float NEG/ABS before the original GPU conversion.
                    // It does not establish an integer range for relative-read proofs.
                    var source = instruction.Operands[1];
                    Require(source.Kind == Temp || source.Kind == Input || source.Kind == Cb || source.Kind == Immediate32,
                        "Invalid FTOI source operand");
                }
                if (opcode == DerivRtx || opcode == DerivRty || opcode == DerivRtxCoarse || opcode == DerivRtyCoarse || opcode == DerivRtxFine || opcode == DerivRtyFine)
                {
                    // Component-wise float derivatives retain their source modifiers,
                    // swizzle and result saturation; never replace them with CPU math.
                    var source = instruction.Operands[1];
                    Require(source.Kind == Temp || source.Kind == Input || source.Kind == Cb || source.Kind == Immediate32,
                        "Invalid derivative source operand");
                }
                DxbcTextureAccess.Validate(instruction, textures, plan.Textures);
                if (opcode == SampleD)
                {
                    var resource = instruction.Operands[2]; var sampler = instruction.Operands[3];
                    RequireValid(samplers.Contains(sampler.Indices[0].Immediate), "Undeclared sampler");
                    Require((resource.Words[0] & 3) == 2 && resource.Selection == 1,
                        "SAMPLE_D resource must use a four-component swizzle");
                    Require((sampler.Words[0] & 3) == 0 && defaultSamplers.Contains(sampler.Indices[0].Immediate),
                        "SAMPLE_D requires a default sampler with no component selection");
                    foreach (var index in new[] { 1, 4, 5 })
                    {
                        var source = instruction.Operands[index];
                        Require(source.Kind == Temp || source.Kind == Input || source.Kind == Cb || source.Kind == Immediate32,
                            "Invalid SAMPLE_D coordinate or gradient operand");
                        Require(source.Modifier == 0, "Unsupported SAMPLE_D source modifier");
                    }
                }
                if (opcode == SampleB)
                {
                    Require(plan.Stage == 0, "SAMPLE_B requires a pixel shader");
                    var coordinate = instruction.Operands[1];
                    Require(coordinate.Kind == Temp || coordinate.Kind == Input || coordinate.Kind == Cb || coordinate.Kind == Immediate32,
                        "Invalid SAMPLE_B coordinate operand");
                    var bias = instruction.Operands[4];
                    Require(bias.Kind == Immediate32 ? bias.Literals.Length == 1
                        : (bias.Kind == Temp || bias.Kind == Input || bias.Kind == Cb) && bias.Selection == 2,
                        "SAMPLE_B bias must be a scalar immediate or single-component source");
                }
                Require(opcode != 19 && opcode != Cut || plan.Stage == 2, "Emit/cut outside a geometry shader");
                Require(opcode != 13 || plan.Stage == 0, "Discard outside a fragment shader");
                var destinationCount = DxbcStructuredControlFlow.DestinationCount(opcode);
                for (var index = 0; index < instruction.Operands.Length; index++)
                {
                    var operand = instruction.Operands[index];
                    Require(operand.Kind != IndexableTemp || opcode == Mov, "Indexable temporary access is supported only by MOV");
                    if (index < destinationCount)
                        Require((operand.Kind == Temp || operand.Kind == Output || operand.Kind == OutputDepth || operand.Kind == IndexableTemp || operand.Kind == Null && (opcode == 77 || opcode == Imul || opcode == Udiv))
                            && (operand.Kind == Null || operand.Selection == 0 && operand.Modifier == 0), "Invalid instruction destination");
                    else Require(operand.Kind != Output && operand.Kind != OutputDepth && operand.Kind != Null && (operand.Kind != Temp && operand.Kind != Input && operand.Kind != Cb && operand.Kind != ImmediateCb && operand.Kind != IndexableTemp || operand.Selection == 1 || operand.Selection == 2), "Invalid instruction source");
                    foreach (var nested in operand.Traverse())
                    {
                        if (nested.Kind == Temp) RequireValid(IsRegister(nested, Temp) && nested.Indices[0].Immediate < temporaryCount, "Undeclared temporary");
                        else if (nested.Kind == IndexableTemp)
                        {
                            RequireValid(indexableTemps.Banks.TryGetValue(nested.Indices[0].Immediate, out var bank), "Undeclared indexable temporary bank");
                            var element = nested.Indices[1];
                            // Dynamic indices retain GPU arithmetic and bounds semantics.
                            // Do not turn bank loads into host range or eye-value proofs.
                            Require(element.Relative != null || element.Immediate < bank.Item1, "Static indexable temporary access is out of bounds");
                            var mask = index < destinationCount ? nested.Components : ReadMask(instruction, index, plan);
                            Require((mask & ~bank.Item2) == 0, "Indexable temporary access includes undeclared components");
                        }
                        else if (nested.Kind == Input)
                        {
                            RequireValid(inputMasks.TryGetValue(nested.Indices.Last().Immediate, out var mask), "Undeclared input");
                            // Sampling coordinates and multiple results consume lanes independently
                            // of the first destination's mask. Use the same opcode contract as CB reads.
                            var read = ReadMask(instruction, index, plan);
                            Require((read & ~mask) == 0, "Read from undeclared input components");
                            var register = nested.Indices.Last().Immediate;
                            inputReads.TryGetValue(register, out var previousRead);
                            inputReads[register] = previousRead | read;
                            if (inputSystems[nested.Indices.Last().Immediate] == IsFrontFace)
                            {
                                var destination = instruction.Operands[0];
                                var unsignedFaceToFloat = opcode == 86 && index == 1
                                    && IsRegister(destination, Temp) && destination.Selection == 0 && destination.Modifier == 0
                                    && (destination.Components == 1 || destination.Components == 2 || destination.Components == 4 || destination.Components == 8)
                                    && (instruction.Words[0] & 0x80fff800u) == 0;
                                // The rasterizer supplies one UInt32 x lane. A source swizzle
                                // may replicate it into every consumed lane; retain the complete
                                // encoded operand, including swizzles in lanes the instruction does not read.
                                Require((opcode == 55 && index == 1 || opcode == And && (index == 1 || index == 2) || unsignedFaceToFloat)
                                    && nested == operand && IsRegister(nested, Input) && read == 1
                                    && (ScalarX(nested) || nested.Selection == 1) && nested.Modifier == 0,
                                    "Front-face input requires an unmodified scalar MOVC condition, AND source or scalar temporary UTOF");
                            }
                            if (plan.Stage == 2) RequireValid(nested.Indices[0].Immediate < vertices, "Geometry input vertex index exceeds its declaration");
                        }
                        else if (nested.Kind == Output) RequireValid(outputMasks.TryGetValue(nested.Indices[0].Immediate, out var mask) && (nested.Components & ~mask) == 0, "Write to undeclared output components");
                        else if (nested.Kind == Cb)
                        {
                            RequireValid(buffers.TryGetValue(nested.Indices[0].Immediate, out var buffer) && nested.Indices[1].Immediate < buffer.Item1 && (nested.Indices[1].Relative == null || buffer.Item2), "Undeclared buffer row or indexing mode");
                            var metadata = plan.Buffers.Single(b => b.Register == nested.Indices[0].Immediate);
                            var stereo = plan.StereoBuffer == metadata.Register && !plan.EyeLocations.Any(e => e.Register == metadata.Register && e.Row == nested.Indices[1].Immediate);
                            // Relative operands are scalar temporaries in this decoder. A CB read's
                            // lane mask belongs to the outer operand, not its index temporary.
                            var read = stereo || metadata.ReadableMasks != null ? ReadMask(instruction, index, plan) : 0;
                            if (stereo) stereoReads.Add(Tuple.Create(instruction, nested, read));
                            if (metadata.ReadableMasks != null)
                            {
                                if (nested.Indices[1].Relative != null)
                                {
                                    if (!stereo && plan.ObjectInstancing?.ObjectBufferRegister != metadata.Register
                                        && !(plan.InstanceStage?.Arrays.Any(a => a.Register == metadata.Register) ?? false))
                                        relativeReads.Add(Tuple.Create(instruction, nested, buffer.Item1, metadata.ReadableMasks, read));
                                }
                                else Require((read & ~metadata.ReadableMasks[(int)nested.Indices[1].Immediate]) == 0,
                                        "Native buffer read includes an unreported field or padding at row " + nested.Indices[1].Immediate);
                            }
                        }
                        else if (nested.Kind == Resource) RequireValid(IsRegister(nested, Resource)
                            && (textures.ContainsKey(nested.Indices[0].Immediate)
                                || plan.ProceduralParticle != null && opcode == DxbcStructuredParticleFormat.LoadStructured && index == 3
                                    && nested == operand && nested.Indices[0].Immediate == plan.ProceduralParticle.ResourceRegister), "Undeclared texture");
                        else if (nested.Kind == Sampler) RequireValid(IsRegister(nested, Sampler) && samplers.Contains(nested.Indices[0].Immediate), "Undeclared sampler");
                        else if (nested.Kind == PrimitiveId) RequireValid(primitive, "Undeclared primitive id");
                    }
                }
                if (opcode == Imul)
                {
                    // The signed high-result form is valid DXBC, but remains outside
                    // this native-checked low-result support subset.
                    Require(instruction.Operands[0].Kind == Null && instruction.Operands[0].Words[0] == (uint)Null << 12,
                        "IMUL requires a canonical NULL high destination; retained high results are unsupported");
                    Require(instruction.Operands[1].Kind != Null, "IMUL requires a retained low result");
                }
                if (opcode == Udiv)
                {
                    var quotient = instruction.Operands[0]; var remainder = instruction.Operands[1];
                    Require(instruction.Operands.Take(2).All(o => o.Kind != Null || o.Words[0] == (uint)Null << 12),
                        "Unsupported UDIV null destination encoding");
                    Require(quotient.Kind != Null || remainder.Kind != Null, "UDIV must retain a result");
                    Require(quotient.Kind == Null || remainder.Kind == Null || quotient.Kind != remainder.Kind
                        || quotient.Indices[0].Immediate != remainder.Indices[0].Immediate,
                        "UDIV destinations must use distinct registers");
                }
            }
            var usedRanges = new HashSet<SignedScalarInputRange>();
            foreach (var read in relativeReads)
            {
                var range = DxbcRelativeBufferProof.RequireReadable(shader, control, read.Item1, read.Item2, read.Item3, read.Item4, read.Item5, scalarRanges);
                if (range != null) usedRanges.Add(range);
            }
            Require(usedRanges.Count == scalarRanges.Count, "Unused signed scalar input range precondition");
            RequireValid(plan.Buffers.All(b => buffers.ContainsKey((uint)b.Register)) && plan.Textures.All(t => textures.ContainsKey((uint)t.Register))
                && plan.Samplers.All(s => samplers.Contains((uint)s)), "Serialized metadata has undeclared resource slots");
            Require(plan.EyeLocations.All(e => buffers.TryGetValue((uint)e.Register, out var buffer) && e.Row < buffer.Item1), "Eye binding has an undeclared buffer row");
            DxbcStereoIndexProof.RequireReadable(shader, control, plan, buffers, stereoReads, doubleWide);
            if (doubleWide) DxbcPackedCaptureProjection.Validate(shader, inputs, outputs, plan, control);
            var objectRead = DxbcObjectInstanceProof.RequireReadable(shader, plan, buffers, (i, p) => ReadMask(i, p, plan));
            var instanceProof = DxbcInstanceStageProof.RequireReadable(shader, inputs, outputs, plan, buffers, (i, p) => ReadMask(i, p, plan));
            var particleRead = DxbcProceduralParticleProof.RequireReadable(shader, plan, buffers, particleCarrier);
            return new Layout { Temporaries = temporaryCount, TotalTemporaryRegisters = temporaryCount + indexableTemps.RegisterCount, InputVertices = vertices, Buffers = buffers, Inputs = inputMasks, Outputs = outputMasks, InputReads = inputReads, FirstExecutable = firstExecutable, ObjectInstanceRead = objectRead, InstanceStageProof = instanceProof, ParticleInstanceRead = particleRead, ParticleCarrierWrite = particleCarrier, CheckedStereoRows = stereoReads.Count != 0 };
        }

        internal static int ReadMask(Instruction instruction, int operandIndex, ProgramRetargetingPlan plan)
        {
            var operand = instruction.Operands[operandIndex];
            if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Native buffer source must use swizzle or select-one");
            var opcode = instruction.Opcode;
            var active = opcode == Switch || opcode == 3 || opcode == 13 || opcode == 31 ? 1
                : opcode == 15 ? 3 : opcode == Dp3 ? 7 : opcode == 17 ? 15
                : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (opcode == 77 || opcode == Imul || opcode == Udiv)
                active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            active = DxbcTextureAccess.ActiveSourceMask(instruction, operandIndex, active, plan?.Textures);
            var read = 0;
            for (var lane = 0; lane < 4; lane++)
                if ((active & 1 << lane) != 0) read |= 1 << (operand.Components >> (2 * lane) & 3);
            return read;
        }

        private static void ValidateIo(SignatureElement[] signature, Dictionary<uint, int> masks, Dictionary<uint, uint> systems, bool primitive, bool input, int stage, OriginalObjectInstancingPlan instancing, OriginalInstanceStagePlan instanceStage, OriginalProceduralParticleInstancingPlan particle, bool originalVertexId = false, bool doubleWide = false)
        {
            var vertexIds = signature.Where(e => e.SystemValue == 6 || e.Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (originalVertexId && vertexIds.Any(e => e.UsedMask != 0 || masks.ContainsKey(e.Register)))
                Require(input && stage == 1 && vertexIds.Length == 1 && vertexIds[0].SystemValue == 6
                    && vertexIds[0].Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)
                    && vertexIds[0].SemanticIndex == 0 && vertexIds[0].ComponentType == 1
                    && vertexIds[0].Mask == 1 && vertexIds[0].UsedMask == 1 && vertexIds[0].Register < 32
                    && masks.TryGetValue(vertexIds[0].Register, out var vertexMask) && vertexMask == 1
                    && systems[vertexIds[0].Register] == 6,
                    "Source VertexID requires one genuine declared consumed UInt32 scalar-x input");
            if (particle != null && input)
            {
                var entries = signature.Where(e => e.SystemValue == InstanceId || e.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(input && stage == 1 && entries.Length == 1 && entries[0].SystemValue == InstanceId
                    && entries[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && entries[0].Register == particle.InputRegister
                    && entries[0].ComponentType == 1 && entries[0].SemanticIndex == 0 && entries[0].Mask == 1 && entries[0].UsedMask == 1
                    && masks.TryGetValue(entries[0].Register, out var mask) && mask == 1,
                    "Procedural particles require their genuine declared UInt32 scalar-x SV_InstanceID");
            }
            if (instancing != null)
            {
                var entries = signature.Where(e => e.SystemValue == InstanceId || e.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(input && stage == 1 && entries.Length == 1 && entries[0].SystemValue == InstanceId
                    && entries[0].Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                    && entries[0].Register == instancing.InputRegister && entries[0].ComponentType == 1
                    && entries[0].SemanticIndex == 0 && entries[0].Mask == 1 && entries[0].UsedMask == 1
                    && masks.TryGetValue(entries[0].Register, out var instanceMask) && instanceMask == 1,
                    "Object instancing requires its genuine declared UInt32 scalar-x SV_InstanceID signature");
            }
            Require(signature.Where(e => e.SystemValue == IsFrontFace).All(e => input && stage == 0 && e.Register < 32
                && e.ComponentType == 1 && e.Mask == 1 && e.SemanticIndex == 0
                && e.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)), "Invalid front-face signature");
            var declared = signature.Where(e => e.Register != uint.MaxValue).GroupBy(e => e.Register).ToArray();
            var carrier = instanceStage != null && (input && instanceStage.RequiresGenuineVertexInstanceId || instanceStage.TransfersInstanceId && (input || stage == 1)) ? DxbcInstanceStageProof.Carrier(signature, input && stage == 1) : null;
            Require(masks.Keys.All(register => declared.Any(g => g.Key == register)), "Declaration has no signature register");
            foreach (var group in declared)
            {
                var face = input && stage == 0 && group.All(e => e.SystemValue == IsFrontFace);
                var instance = input && stage == 1 && instancing != null && group.Key == instancing.InputRegister
                    || carrier != null && group.Key == carrier.Register || input && stage == 1 && particle != null && group.Key == particle.InputRegister
                    || !input && stage == 1 && (particle?.TransfersUnusedInstanceId ?? false) && group.All(DxbcProceduralParticleProof.IsOrdinaryCarrier);
                var vertexId = originalVertexId && input && stage == 1 && group.All(e => e.SystemValue == 6);
                var sourceUIntOutput = (originalVertexId || doubleWide) && !input && stage == 1 && group.Count() == 1
                    && group.All(e => e.SystemValue == 0 && e.ComponentType == 1 && e.Mask == 1);
                if (face || instance || vertexId)
                    Require(group.Count() == 1, "Invalid front-face signature");
                if (!masks.TryGetValue(group.Key, out var mask))
                {
                    // Output ReadWriteMask means never-written components, not read
                    // components. Retain signature-only float vertex varyings without
                    // inventing a declaration or value; executable writes still reject.
                    var unused = input ? group.All(e => e.UsedMask == 0)
                        : stage == 1 && group.Key < 32 && group.Count() == 1 && group.All(e => e.SystemValue == 0 && e.ComponentType == 3
                            && (e.UsedMask & e.Mask) == e.Mask);
                    Require(unused, "Used signature register has no declaration");
                    continue;
                }
                Require((group.Aggregate(0, (m, e) => m | e.Mask) & mask) == mask
                    && group.All(e => !input || (e.UsedMask & ~e.Mask) == 0)
                    && group.All(e => e.SystemValue == systems[group.Key] && e.ComponentType == (face || instance || vertexId || sourceUIntOutput ? 1u : 3u)), "Signature/register semantic mismatch");
            }
            Require(signature.Count(e => e.Register == uint.MaxValue && e.SystemValue == 7 && e.ComponentType == 1) == (primitive ? 1 : 0), "Primitive-id signature mismatch");
            Require(signature.All(e => e.SystemValue == 0 || e.SystemValue == Position || primitive && e.SystemValue == 7
                || input && stage == 1 && instancing != null && e.SystemValue == InstanceId && e.Register == instancing.InputRegister
                || input && stage == 1 && carrier != null && e.SystemValue == InstanceId && e.Register == carrier.Register
                || input && stage == 1 && particle != null && e.SystemValue == InstanceId && e.Register == particle.InputRegister
                || input && stage == 0 && e.SystemValue == IsFrontFace
                || originalVertexId && input && stage == 1 && e.SystemValue == 6
                || input && stage == 1 && e.SystemValue == 6 && e.ComponentType == 1 && e.Mask == 1 && e.UsedMask == 0
                    && e.SemanticIndex == 0 && e.Register < 32 && !masks.ContainsKey(e.Register)
                    && e.Name.Equals("SV_VertexID", StringComparison.OrdinalIgnoreCase)
                || input && stage == 0 && e.SystemValue == RenderTargetArrayIndex && e.ComponentType == 1 && e.Mask == 1 && e.UsedMask == 0
                    && e.SemanticIndex == 0 && e.Register < 32 && !masks.ContainsKey(e.Register)
                    && e.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)), "Unsupported original system semantic");
            // These signature-only system values are retained verbatim, without
            // declarations or reads. Consumed VertexID is qualified only by the separate
            // whole-source graph route; it supplies no draw or native values. Pixel layer inputs remain unsupported.
        }

        private static uint[] EyeOperand(Operand original, uint temporary, int opcode)
        {
            Require(original.Indices[1].Relative == null && (original.Modifier == 0 || original.Modifier == 1 && opcode == 30 && ScalarX(original))
                && (original.Selection == 2 || original.Selection == 1 && original.Components == 0), "Eye read must be scalar x; only integer IADD can retain NEG");
            var token = 2u | (original.Selection == 2 ? 0xau : 6u) | 1u << 20;
            // Keep integer NEG for the compiled IADD (1-eye) path. A float negate
            // or a dropped modifier would change its bit-level arithmetic.
            return original.Modifier == 1 ? new[] { token | 0x80000000u, 0x41u, temporary } : new[] { token, temporary };
        }

        private static uint[] IdentityOperand(Operand original)
        {
            var values = new uint[] { 0x3f800000, 0x3f800000, 0, 0 };
            if (original.Modifier == 1 || original.Modifier == 3)
                for (var index = 0; index < values.Length; index++) values[index] ^= 0x80000000;
            if (original.Selection == 2) return new[] { 0x4001u, values[original.Components] };
            Require(original.Selection == 1, "Stereo scale/offset source must use swizzle or select-one");
            return new[] { 0x4002u }.Concat(Enumerable.Range(0, 4).Select(lane => values[original.Components >> (lane * 2) & 3])).ToArray();
        }

        private static bool IsPreservedEyeIndexedMatrixRowZero(Operand operand, StereoRowMapping mapping,
            Instruction consumer, Shader shader, Layout layout, ProgramRetargetingPlan plan)
        {
            var relative = operand.Indices[1].Relative;
            if (plan.Stage != 1 || !plan.StereoInstancing || mapping.IdentityScaleOffset
                || mapping.SourceRow != 0 || mapping.TargetRow != 0 || mapping.RowCount != 8
                || (operand.Words[0] >> 22 & 7) != 0 || (operand.Words[0] >> 25 & 7) != 2
                || operand.Indices[1].Immediate != 0 || relative == null || !IsRegister(relative, Temp)
                || !ScalarX(relative) || relative.Modifier != 0
                || layout.Buffers[operand.Indices[0].Immediate].Item1 < 8) return false;

            Instruction producer = null;
            foreach (var instruction in shader.Instructions)
            {
                if (IsDeclaration(instruction.Opcode)) continue;
                // This bounded route has one dominating index definition and no
                // control flow; do not infer arbitrary index arithmetic or ranges.
                if (instruction.Opcode == 31 || instruction.Opcode == 48 || DxbcStructuredControlFlow.IsSwitchToken(instruction.Opcode)
                    || instruction.Opcode == Ret && instruction != shader.Instructions.Last()) return false;
                if (instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Any(destination =>
                    IsRegister(destination, Temp, relative.Indices[0].Immediate) && (destination.Components & 1) != 0))
                {
                    if (producer != null || instruction.Offset >= consumer.Offset) return false;
                    producer = instruction;
                }
                foreach (var read in instruction.Operands.Where(o => o.Kind == Cb
                    && o.Indices[0].Immediate == operand.Indices[0].Immediate && o.Indices[1].Relative != null))
                {
                    var index = read.Indices[1].Relative; var row = read.Indices[1].Immediate;
                    var bank = plan.StereoRows.SingleOrDefault(r => row >= r.SourceRow && row < r.SourceRow + r.RowCount);
                    if (producer == null || !IsRegister(index, Temp, relative.Indices[0].Immediate)
                        || !ScalarX(index) || index.Modifier != 0 || bank == null || bank.IdentityScaleOffset
                        || bank.RowCount != 8 || row + 4 >= bank.SourceRow + bank.RowCount
                        || row + 4 >= layout.Buffers[operand.Indices[0].Immediate].Item1) return false;
                }
            }
            if (producer == null || producer.Opcode != Ishl || producer.Operands[0].Components != 1) return false;
            var eye = producer.Operands[1]; var shift = producer.Operands[2];
            return eye.Kind == Cb && ScalarX(eye) && eye.Modifier == 0 && eye.Indices.All(i => i.Relative == null)
                && plan.EyeLocations.Any(e => e.Component == 0 && e.Register == eye.Indices[0].Immediate && e.Row == eye.Indices[1].Immediate)
                && shift.Kind == Immediate32 && shift.Literals.Length == 1 && shift.Literals[0] == 2;
        }

        private static StageConversionResult Rewrite(byte[] data, ProgramRetargetingPlan plan, bool originalVertexId, NativeGlobalLayout globals = null, bool typedOriginalVertexId = false, bool doubleWide = false)
        {
            var sections = ParseContainer(data); var tags = new HashSet<string>(sections.Select(s => s.Tag), StringComparer.Ordinal);
            var codeSection = DxbcProgramModel.ShaderSection(sections);
            var byTag = sections.ToDictionary(s => s.Tag, s => s.Data, StringComparer.Ordinal);
            if (tags.Contains("SFI0"))
            {
                RequireValid(byTag["SFI0"].Length == 8, "Unsupported original feature flags");
                Require(ReadUInt32(byTag["SFI0"], 0) == 0 && ReadUInt32(byTag["SFI0"], 4) == 0, "Unsupported original feature flags");
            }
            ValidateChecksum(data);
            var shader = BorrowDecodedShader(codeSection.Data); var inputs = DecodeSignature(byTag["ISGN"]); var outputs = DecodeSignature(byTag["OSGN"]);
            var writesDepth = DxbcDepthOutput.Validate(shader, inputs, outputs);
            var layout = Validate(shader, inputs, outputs, plan, originalVertexId, typedOriginalVertexId, doubleWide);
            IEnumerable<Operand> ExecutableOperands()
            {
                foreach (var instruction in shader.Instructions)
                {
                    if (IsDeclaration(instruction.Opcode)) continue;
                    foreach (var operand in instruction.Operands)
                    foreach (var nested in operand.Traverse())
                        yield return nested;
                }
            }
            var scalarTail = plan.PerEyeScalarTail;
            if (scalarTail != null)
            {
                Require(plan.StereoInstancing && plan.Stage == 1, "Per-eye scalar expansion requires an SPI vertex stage");
                Require(plan.StereoBuffer != scalarTail.Register && !plan.EyeLocations.Any(e => e.Register == scalarTail.Register),
                    "Per-eye scalar buffer overlaps a stereo or eye-index buffer");
                var source = plan.Buffers.SingleOrDefault(b => b.Register == scalarTail.Register);
                RequireValid(source != null && source.Rows == scalarTail.SourceRow + 1 && source.ReadableMasks != null
                    && source.ReadableMasks[scalarTail.SourceRow] == (1 << scalarTail.Component)
                    && layout.Buffers.TryGetValue((uint)scalarTail.Register, out var declaration) && declaration.Item1 == source.Rows,
                    "Per-eye scalar requires an exactly declared scalar-only final source row");
                Require(ExecutableOperands().Where(o => o.Kind == Cb && o.Indices[0].Immediate == scalarTail.Register)
                    .All(o => o.Indices[1].Relative == null), "Per-eye scalar expansion rejects relative original buffer reads");
            }
            bool IsEye(Operand o) => o.Kind == Cb && plan.EyeLocations.Any(e => o.Indices[0].Immediate == e.Register && o.Indices[1].Immediate == e.Row);
            bool hasStereoTextures = plan.Textures.Any(t => t.StereoArray);
            Require(plan.StereoInstancing || plan.EyeLocations.Count == 0 && !plan.StereoBuffer.HasValue && !hasStereoTextures, "A MONO plan cannot request stereo operand edits");
            var needsEye = plan.StereoInstancing && (plan.Stage != 0 || plan.ForwardEye || ExecutableOperands().Any(IsEye) || hasStereoTextures);
            var existingInstance = plan.ObjectInstancing;
            var originalVertexInput = existingInstance != null ? (int?)existingInstance.InputRegister
                : plan.Stage == 1 && layout.InstanceStageProof != null && layout.InstanceStageProof.InputRegister >= 0 ? layout.InstanceStageProof.InputRegister
                : plan.ProceduralParticle != null ? plan.ProceduralParticle.InputRegister : (int?)null;
            var eyeInput = needsEye ? originalVertexInput.HasValue ? originalVertexInput.Value
                : checked((int)inputs.Where(e => e.Register != uint.MaxValue).Select(e => e.Register).DefaultIfEmpty(0u).Max() + 1) : -1;
            var eyeOutput = plan.StereoInstancing && plan.Stage != 0 ? checked((int)outputs.Select(e => e.Register).DefaultIfEmpty(0u).Max() + 1) : -1;
            Require(eyeInput < (plan.Stage == 1 ? 16 : 32) && eyeOutput < 32, "No free signature register for stereo");
            Require(!plan.StereoBuffer.HasValue || layout.Buffers.ContainsKey((uint)plan.StereoBuffer.Value), "Metadata stereo buffer is undeclared");
            if (!layout.CheckedStereoRows)
                Require(plan.StereoRows.SelectMany(r => Enumerable.Range(r.SourceRow, r.RowCount)).Distinct().Count() == plan.StereoRows.Sum(r => r.RowCount), "Overlapping stereo semantic banks");
            var temporary = layout.Temporaries;
            var arrayTemporary = temporary + (needsEye ? 1u : 0u);
            var additionalTemps = (needsEye ? 1u : 0u) + (hasStereoTextures ? 1u : 0u);
            RequireLimit(layout.TotalTemporaryRegisters + additionalTemps <= 4096, "Stereo temporaries exceed the combined 4096-register budget");
            if (!plan.StereoInstancing && globals == null)
            {
                ConversionMeasurements.Add("dxbc.retarget.no-edit-mono");
                // Canonicalize even an unedited container, preserving the same
                // section order, alignment and checksum as the rewrite path.
                return Finish(sections, Array.Empty<int>());
            }
            // Track direct eye definitions only in the initial straight-line prefix.
            // No branch join or loop iteration carries them.
            var switchEyeStrides = shader.Instructions.Any(i => i.Opcode == Switch) ? new Dictionary<ulong, uint>() : null;
            var beforeControl = true;
            uint[] eyeReadInput = plan.Stage == 2 ? new[] { 0x20100au, 0u, (uint)eyeInput } : Register(Input, (uint)eyeInput, false);
            Instruction inputDeclaration = null, outputDeclaration = null;
            if (needsEye && !originalVertexInput.HasValue)
                inputDeclaration = plan.Stage == 1 ? NewInstruction(DclInputSgv, new[] { Register(Input, (uint)eyeInput, true) }, new[] { InstanceId })
                    : plan.Stage == 2 ? NewInstruction(97, new[] { new[] { 0x201012u, layout.InputVertices, (uint)eyeInput } }, new[] { RenderTargetArrayIndex })
                    : WithControls(NewInstruction(100, new[] { Register(Input, (uint)eyeInput, true) }, new[] { RenderTargetArrayIndex }), 0x800);
            if (eyeOutput >= 0) outputDeclaration = NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)eyeOutput, true) }, new[] { RenderTargetArrayIndex });
            var eyeValue = Register(Temp, temporary, false);
            var eyeInitialize = needsEye ? NewInstruction(And, new[] { Register(Temp, temporary, true), eyeReadInput, new uint[] { 0x4001, 1 } }) : null;
            // Keep x for the source eye and y for the original logical instance.
            // Original IADD/ISHL arithmetic remains intact after this one input adaptation.
            var logicalInstance = new uint[] { 0x10001au, temporary };
            var logicalInitialize = needsEye && originalVertexInput.HasValue
                ? NewInstruction(85, new[] { new uint[] { 0x100022u, temporary }, eyeReadInput, new uint[] { 0x4001, 1 } }) : null;
            var eyeWrite = eyeOutput < 0 ? null : NewInstruction(Mov, new[] { Register(Output, (uint)eyeOutput, true), eyeValue });
            var lastInput = shader.Instructions.LastOrDefault(i => i.Opcode >= 95 && i.Opcode <= 100);
            var lastOutput = shader.Instructions.LastOrDefault(i => i.Opcode >= 101 && i.Opcode <= 103);
            var patched = new List<Instruction>(shader.Instructions.Length); var changed = new List<int>();
            var replacements = new Dictionary<int, uint[]>();
            var eyeReads = 0; var identityReads = 0; var stereoSamples = 0; var inserted = 0;
            void Insert(Instruction i) { if (i != null) { patched.Add(i); inserted++; } }
            foreach (var instruction in shader.Instructions)
            {
                if (instruction == layout.FirstExecutable)
                {
                    if (lastInput == null) Insert(inputDeclaration);
                    if (lastOutput == null) Insert(outputDeclaration);
                    if (!shader.Instructions.Any(i => i.Opcode == DclTemps) && additionalTemps > 0) Insert(NewInstruction(DclTemps, new uint[0][], new[] { additionalTemps }));
                    Insert(eyeInitialize);
                    Insert(logicalInitialize);
                }
                uint[] words = null;
                if (instruction.Opcode == DclCb && (doubleWide && instruction.Operands[0].Indices[0].Immediate == plan.EyeLocations[0].Register ||
                    globals != null && !globals.KeepDeclaration(instruction, ref words)))
                {
                    changed.Add(instruction.Offset);
                    continue;
                }
                if (instruction.Opcode == DclTemps && additionalTemps > 0)
                {
                    words ??= instruction.Words.ToArray();
                    words[1] += additionalTemps;
                }
                if (instruction.Opcode == DclCb && plan.StereoBuffer.HasValue && instruction.Operands[0].Indices[0].Immediate == plan.StereoBuffer.Value)
                {
                    var sizeOffset = instruction.Operands[0].Indices[1].WordOffset;
                    if ((words == null ? instruction.Words[sizeOffset] : words[sizeOffset]) != 66)
                    {
                        words ??= instruction.Words.ToArray();
                        words[sizeOffset] = 66;
                    }
                }
                if (instruction.Opcode == DclCb && scalarTail != null && instruction.Operands[0].Indices[0].Immediate == scalarTail.Register)
                {
                    words ??= instruction.Words.ToArray();
                    words[instruction.Operands[0].Indices[1].WordOffset] = (uint)scalarTail.SourceRow + 2;
                    words[0] |= 0x800u; // The added eye index requires dynamic-indexed access.
                }
                if (hasStereoTextures && instruction.Opcode == 88 && plan.Textures.Any(t => t.StereoArray && instruction.Operands[0].Indices[0].Immediate == t.Register))
                {
                    words ??= instruction.Words.ToArray();
                    words[0] = words[0] & ~0xf800u | 8u << 11;
                }
                if (!IsDeclaration(instruction.Opcode))
                {
                    replacements.Clear();
                    if (logicalInitialize != null && (instruction == layout.ObjectInstanceRead || instruction == layout.ParticleInstanceRead || instruction == layout.ParticleCarrierWrite || (layout.InstanceStageProof?.VertexInputUses.Contains(instruction) ?? false)))
                        replacements.Add(instruction.Operands[1].Start, logicalInstance);
                    foreach (var operand in instruction.Operands)
                    {
                        if (operand.Kind != Cb) continue;
                        globals?.Rebind(operand, replacements);
                        if (IsEye(operand))
                        {
                            var location = plan.EyeLocations.Single(e => operand.Indices[0].Immediate == e.Register && operand.Indices[1].Immediate == e.Row);
                            Require(location.Component == 0 && (operand.Selection != 2 || operand.Components == 0), "Unsupported eye component");
                            replacements.Add(operand.Start, EyeOperand(operand, temporary, instruction.Opcode)); eyeReads++;
                        }
                        else if (scalarTail != null && operand.Indices[0].Immediate == scalarTail.Register
                            && operand.Indices[1].Immediate == scalarTail.SourceRow)
                        {
                            // Preserve selection and modifiers. Only the row address gains
                            // the fresh, initialized SPI eye temporary; no ODS math changes.
                            var indexed = new List<uint>(operand.Words);
                            indexed[0] = indexed[0] & ~(7u << 25) | 3u << 25;
                            indexed.AddRange(eyeValue);
                            replacements.Add(operand.Start, indexed.ToArray());
                        }
                        else if (plan.StereoBuffer.HasValue && operand.Indices[0].Immediate == plan.StereoBuffer.Value)
                        {
                            var row = operand.Indices[1].Immediate;
                            var mapping = plan.StereoRows.SingleOrDefault(r => row >= r.SourceRow && row < r.SourceRow + r.RowCount);
                            Require(mapping != null, "Stereo read is outside a declared semantic bank: row " + row);
                            var relative = operand.Indices[1].Relative;
                            if (switchEyeStrides != null && relative != null)
                            {
                                var key = (ulong)relative.Indices[0].Immediate * 4 + (uint)relative.Components;
                                Require(!mapping.IdentityScaleOffset && (mapping.RowCount == 2 || mapping.RowCount == 8)
                                    && switchEyeStrides.TryGetValue(key, out var stride) && stride == mapping.RowCount / 2
                                    && (ulong)row + stride < (ulong)mapping.SourceRow + (uint)mapping.RowCount
                                    && (ulong)row + stride < layout.Buffers[operand.Indices[0].Immediate].Item1,
                                    "SWITCH relative stereo read requires a direct eye index before control starts, inside its original bank and declaration");
                            }
                            if ((operand.Words[0] >> 25 & 7) == 2)
                            {
                                // The packed route already checked both reaching values against this exact bank.
                                Require(doubleWide || IsPreservedEyeIndexedMatrixRowZero(operand, mapping, instruction, shader, layout, plan),
                                    "Pure-relative stereo row requires a preserved zero-base eye-indexed matrix bank");
                                // SPI masks the eye to 0/1, so the proved shift reads
                                // row 0/4 inside the unchanged eight-row bank. There
                                // is no immediate DWORD to patch in this encoding.
                                continue;
                            }
                            if (mapping.IdentityScaleOffset) { replacements.Add(operand.Start, IdentityOperand(operand)); identityReads++; }
                            else
                            {
                                var relocated = operand.Words.ToArray();
                                Require((relocated[0] >> 22 & 7) == 0 && ((relocated[0] >> 25 & 7) == 0 || (relocated[0] >> 25 & 7) == 3), "Unsupported stereo row representation");
                                var rowOffset = operand.Indices[1].WordOffset - operand.Start;
                                relocated[rowOffset] = checked((uint)(mapping.TargetRow + row - mapping.SourceRow));
                                if (!relocated.SequenceEqual(operand.Words)) replacements.Add(operand.Start, relocated);
                            }
                        }
                    }
                    var array = !hasStereoTextures || plan.ProceduralParticle != null && instruction.Opcode == DxbcStructuredParticleFormat.LoadStructured ? null
                        : instruction.Operands.Where(o => o.Kind == Resource).Select(o => plan.Textures.Single(t => t.Register == o.Indices[0].Immediate)).SingleOrDefault(t => t.StereoArray);
                    if (array != null)
                    {
                        Require(instruction.Opcode == 69 || instruction.Opcode == 71 || instruction.Opcode == 72 || instruction.Opcode == SampleD || instruction.Opcode == SampleB, "Unsupported stereo texture operation " + instruction.Opcode);
                        words ??= instruction.Words.ToArray();
                        DxbcSampleExtensions.RetargetDimension(words, 8);
                        var coordinate = instruction.Operands[1];
                        Require(!replacements.ContainsKey(coordinate.Start), "Overlapping stereo texture coordinate edit");
                        Insert(NewInstruction(Mov, new[] { new[] { 0x100032u, arrayTemporary }, coordinate.Words }));
                        Insert(NewInstruction(86, new[] { new[] { 0x100042u, arrayTemporary }, eyeValue }));
                        replacements.Add(coordinate.Start, new[] { 0x100e46u, arrayTemporary }); stereoSamples++;
                    }
                    if (replacements.Count > 0)
                    {
                        var rewritten = DxbcSampleExtensions.CopyPrefix(words == null ? instruction.Words : words, instruction);
                        foreach (var operand in instruction.Operands) rewritten.AddRange(replacements.TryGetValue(operand.Start, out var replacement) ? replacement : operand.Words);
                        rewritten.AddRange(instruction.Suffix);
                        rewritten[0] = rewritten[0] & 0x80ffffffu | (uint)rewritten.Count << 24;
                        words = rewritten.ToArray();
                    }
                    if (instruction.Opcode == 19 || plan.Stage == 1 && instruction.Opcode == Ret) Insert(eyeWrite);
                    if (switchEyeStrides != null && beforeControl)
                    {
                        var opcode = instruction.Opcode;
                        if (opcode == 31 || opcode == 48 || opcode == Switch || opcode == Ret)
                        { switchEyeStrides.Clear(); beforeControl = false; }
                        else
                        {
                            uint stride = 0;
                            if (opcode == Mov || opcode == Ishl)
                            {
                                var source = instruction.Operands[1];
                                if (IsEye(source) && ScalarX(source) && source.Modifier == 0 && source.Indices.All(i => i.Relative == null)
                                    && (opcode == Mov && (instruction.Words[0] & 0x2000) == 0 || opcode == Ishl
                                        && instruction.Operands[2].Kind == Immediate32 && instruction.Operands[2].Literals.Length == 1
                                        && instruction.Operands[2].Literals[0] == 2)) stride = opcode == Mov ? 1u : 4u;
                            }
                            // Read operands before invalidating writes, including
                            // a consumer that overwrites its own index register.
                            foreach (var destination in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(opcode)).Where(o => IsRegister(o, Temp)))
                                for (var lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0)
                                {
                                    var key = (ulong)destination.Indices[0].Immediate * 4 + (uint)lane;
                                    if (stride == 0) switchEyeStrides.Remove(key); else switchEyeStrides[key] = stride;
                                }
                        }
                    }
                }
                if (words == null) patched.Add(instruction);
                else
                {
                    patched.Add(DecodeOwnedInstruction(words));
                    changed.Add(instruction.Offset);
                }
                if (instruction == lastInput) Insert(inputDeclaration);
                if (instruction == lastOutput) Insert(outputDeclaration);
            }
            var replacementChunks = new Dictionary<string, byte[]>();
            if (changed.Count != 0 || inserted != 0)
                replacementChunks.Add(codeSection.Tag, EncodeDecodedShader(shader.Version, patched));
            if (needsEye && !originalVertexInput.HasValue) replacementChunks["ISGN"] = AppendSignature(byTag["ISGN"], plan.Stage == 1 ? "SV_InstanceID" : "SV_RenderTargetArrayIndex", plan.Stage == 1 ? InstanceId : RenderTargetArrayIndex, eyeInput, 1);
            if (eyeOutput >= 0) replacementChunks["OSGN"] = AppendSignature(byTag["OSGN"], "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, eyeOutput, 14);
            if (plan.Stage == 1 && plan.StereoInstancing)
            { var flags = new byte[8]; WriteUInt32(flags, 0, 0x2000); replacementChunks["SFI0"] = flags; }
            var outputSections = sections.Select(s => new Section(s.Tag, replacementChunks.TryGetValue(s.Tag, out var replacement) ? replacement : s.Data)).ToList();
            if (!tags.Contains("SFI0") && replacementChunks.ContainsKey("SFI0")) outputSections.Add(new Section("SFI0", replacementChunks["SFI0"]));
            return Finish(outputSections.ToArray(), changed.ToArray(), inserted, eyeInput, eyeOutput, eyeReads, identityReads, stereoSamples);

            StageConversionResult Finish(Section[] finalSections, int[] changedOffsets, int insertedInstructions = 0,
                int eyeInputRegister = -1, int eyeOutputRegister = -1, int eyeReadCount = 0, int identityReadCount = 0, int stereoSampleCount = 0)
            {
                var result = SerializeContainer(finalSections);
                var report = new StageConversionReport
                {
                    VersionToken = shader.Version, Stage = plan.Stage == 1 ? "Vertex" : plan.Stage == 0 ? "Fragment" : "Geometry", StereoInstancing = plan.StereoInstancing,
                    OriginalInstructionCount = shader.Instructions.Length, UnchangedOriginalInstructionCount = shader.Instructions.Length - changedOffsets.Length,
                    ChangedOriginalInstructionOffsets = Array.AsReadOnly(changedOffsets), InsertedInstructionCount = insertedInstructions,
                    EyeInputRegister = eyeInputRegister, EyeOutputRegister = eyeOutputRegister, EyeReadCount = eyeReadCount, IdentityScaleOffsetReadCount = identityReadCount,
                    StereoTextureSampleCount = stereoSampleCount, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = plan.Stage == 1 && plan.StereoInstancing,
                    UsesFragmentDiscard = shader.Instructions.Any(i => i.Opcode == 13),
                    WritesFragmentDepth = writesDepth,
                    OriginalInputs = Array.AsReadOnly(inputs.Select(e => new StageInput(e.Name, e.SemanticIndex, e.SystemValue, e.ComponentType, e.Register,
                        e.Mask, e.UsedMask, layout.Inputs.TryGetValue(e.Register, out var declared) ? declared & e.Mask : 0,
                        layout.InputReads.TryGetValue(e.Register, out var consumed) ? consumed & e.Mask : 0)).ToArray())
                };
                return new StageConversionResult(result, report, Array.Empty<string>());
            }
        }

        private static Instruction WithControls(Instruction instruction, uint controls)
        { var words = instruction.Words.ToArray(); words[0] |= controls; return DecodeOwnedInstruction(words); }
    }
}
