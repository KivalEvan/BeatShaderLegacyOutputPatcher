using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using static ShaderConversion.Core.DxbcFormat;
using static ShaderConversion.Core.DxbcTessellationFormat;

namespace ShaderConversion.Core
{
    /// <summary>Closed offline SPS triangle tessellation conversion preserving original phases, patch constants and native arithmetic.</summary>
    /// <remarks>Only zero-control-point-phase, three-input/three-output triangle, fractional-odd, clockwise SM5 Hull programs
    /// are qualified. D3D11.3 section 10.6 specifies their implicit control-point passthrough. The generated VS supplies one
    /// UInt32 eye per patch; every control point must originate from that same physical instance. Native execution is unadmitted.</remarks>
    public static class D3D11OriginalTessellationSource
    {
        private const string Carrier = "ASSET_PIPELINE_TESS_EYE";
        private sealed class Program
        {
            internal Section[] Sections; internal Shader Shader;
            internal SignatureElement[] Inputs, Outputs, Patch;
            internal List<Phase> Phases; internal StageInput[] InputFacts;
            internal Dictionary<uint, int> DeclaredInputs = new Dictionary<uint, int>(), ConsumedInputs = new Dictionary<uint, int>();
            internal Dictionary<uint, int> Written = new Dictionary<uint, int>();
        }
        private sealed class Phase
        {
            internal Instruction Marker;
            internal List<Instruction> Instructions = new List<Instruction>();
            internal Dictionary<uint, int> Written = new Dictionary<uint, int>();
        }

        /// <summary>Proves that an original four-stage-family program reads only supplied lanes of explicitly constrained native buffers.</summary>
        /// <param name="program">Unchanged original SM5 VS, HS, DS or PS bytes. No executable is emitted or modified.</param>
        /// <param name="plan">Original stage/binding plan. A non-null ReadableMasks array constrains that buffer; other buffers remain opaque native obligations.</param>
        /// <returns>Success only after the closed original-stage qualification and every constrained read, including each native Hull phase, validate.</returns>
        /// <remarks>This proves read coverage, not values, padding preservation, providers, draw delivery or admission. All original native-group obligations remain separate.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        public static ProgramValidationResult ValidateNativeBufferReadCoverage(byte[] program, OriginalTessellationStagePlan plan)
        {
            if (program == null || plan == null) throw new ArgumentNullException();
            try
            {
                var native = plan.Native;
                RequireValid(native.Buffers.All(buffer => buffer != null), "Null original tessellation buffer descriptor");
                Require(native.Buffers.Any(buffer => buffer.ReadableMasks != null), "Native read coverage requires an explicit constrained buffer");
                var opaque = new ProgramRetargetingPlan(native.Stage, native.Buffers.Select(buffer => new ConstantBufferSlot(buffer.Register, buffer.Rows)),
                    native.Textures, native.Samplers, native.EyeLocations, native.StereoBuffer, native.StereoRows, native.ForwardEye,
                    native.StereoInstancing, native.PerEyeScalarTail, native.SignedScalarInputRanges, native.ObjectInstancing,
                    native.InstanceStage, native.ProceduralParticle);
                Qualify(program, new OriginalTessellationStagePlan(plan.Stage, opaque, plan.EyeControlPointRegister));
                if (plan.Stage == 3 || plan.Stage == 4) ValidateTessellation(Read(program, plan.Stage), plan);
                else
                {
                    var check = D3D11ProgramRetargeter.Convert(program, IdentityPlan(native)); RequireProgram(check);
                    RequireValid(check.Program.SequenceEqual(program), "Native read-coverage validation changed original stage bytes");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Converts one original stage. Original MONO bytes remain exact; SPS adapts only eye delivery and fresh VS/DS mechanics.</summary>
        /// <param name="program">Original DXBC bytes, copied and never modified.</param>
        /// <param name="plan">Closed original stage/native/eye contract; cross-stage validation is independently mandatory.</param>
        /// <returns>Converted bytes and preservation report, or a typed rejection without bytes.</returns>
        public static StageConversionResult Convert(byte[] program, OriginalTessellationStagePlan plan)
            => QualifiedStageLink.Convert(program, plan, false, out _);

        private static StageConversionResult ConvertQualified(byte[] program, OriginalTessellationStagePlan plan, Program source)
        {
            if (!plan.Native.StereoInstancing) return Identity(program, source, plan);
            if (plan.Stage == 0) return D3D11OriginalSpsSource.Convert(program, plan.Native);
            var sections = source.Sections.Select(s => new Section(s.Tag, (byte[])s.Data.Clone())).ToArray();
            var changes = new List<int>(); var output = new List<Instruction>(); int reads = 0, inserted = 0;
            int carrier = plan.EyeControlPointRegister;
            int layer = plan.Stage == 4 ? checked((int)source.Outputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1) : -1;
            RequireLimit(layer < 32, "No free Domain layer output register");
            int instance = plan.Stage == 1 ? checked((int)source.Inputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1) : -1;
            RequireLimit(instance < 16, "No free tessellation Vertex instance input");
            void Insert(Instruction i) { output.Add(i); inserted++; }
            bool insertedDeclarations = false;
            foreach (var instruction in source.Shader.Instructions)
            {
                if (plan.Stage == 1 && !insertedDeclarations && !DxbcFormat.IsDeclaration(instruction.Opcode))
                {
                    Insert(NewInstruction(DclInputSgv, new[] { Register(Input, (uint)instance, true) }, new[] { InstanceId }));
                    Insert(NewInstruction(DclOutput, new[] { Register(Output, (uint)carrier, true) }));
                    insertedDeclarations = true;
                }
                if (plan.Stage == 4 && !insertedDeclarations && !DxbcTessellationFormat.IsDeclaration(instruction.Opcode))
                {
                    Insert(Create(DclInput, new[] { Cp((uint)carrier, true, 3) }));
                    Insert(Create(DclOutputSiv, new[] { Register(Output, (uint)layer, true) }, new[] { RenderTargetArrayIndex }));
                    insertedDeclarations = true;
                }
                if (plan.Stage == 3 && (instruction.Opcode == 115 || instruction.Opcode == 116))
                {
                    output.Add(instruction);
                    var phase = source.Phases.Single(p => p.Marker == instruction);
                    if (phase.Instructions.Any(i => i.Operands.Any(o => Eye(o, plan.Native))))
                        Insert(Create(DclInput, new[] { Cp((uint)carrier, true, 3) }));
                    continue;
                }
                if (instruction.Opcode == Ret && plan.Stage == 1)
                    Insert(NewInstruction(And, new[] { Register(Output, (uint)carrier, true), Register(Input, (uint)instance, false), new uint[] { 0x4001, 1 } }));
                if (instruction.Opcode == Ret && plan.Stage == 4)
                    Insert(Create(Mov, new[] { Register(Output, (uint)layer, true), Cp((uint)carrier, false, 0) }));
                var operands = instruction.Operands.Select(o => Eye(o, plan.Native) && !DxbcTessellationFormat.IsDeclaration(instruction.Opcode)
                    ? Cp((uint)carrier, false, 0, o) : o.Words).ToArray();
                int changed = instruction.Operands.Count(o => Eye(o, plan.Native) && !DxbcTessellationFormat.IsDeclaration(instruction.Opcode));
                if (changed == 0) output.Add(instruction);
                else
                {
                    Require(plan.Stage == 3 || plan.Stage == 4, "Tessellation Vertex cannot consume original eye");
                    output.Add(Create(instruction.Opcode, operands, instruction.Suffix, instruction.Words[0] & 0x00fff800u));
                    changes.Add(instruction.Offset); reads += changed;
                }
            }
            foreach (var section in sections)
            {
                if (section.Tag == "SHEX") section.Data = plan.Stage == 1 ? EncodeShader(source.Shader.Version, output) : Encode(source.Shader.Version, output);
                if (section.Tag == "ISGN" && plan.Stage == 1) section.Data = AppendSignature(section.Data, "SV_InstanceID", InstanceId, instance, 1);
                if ((section.Tag == "OSGN" && (plan.Stage == 1 || plan.Stage == 3)) || (section.Tag == "ISGN" && (plan.Stage == 3 || plan.Stage == 4)))
                    section.Data = AppendSignature(section.Data, Carrier, 0, carrier, section.Tag == "ISGN" ? 1 : 0);
                if (section.Tag == "OSGN" && plan.Stage == 4) section.Data = AppendSignature(section.Data, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, layer, 0);
            }
            var bytes = SerializeContainer(sections);
            VerifyPreservation(source, bytes, plan, output, changes, inserted);
            return new StageConversionResult(bytes, Report(source, plan, changes, inserted, reads,
                plan.Stage == 1 ? instance : carrier, plan.Stage == 1 || plan.Stage == 3 ? carrier : layer), new string[0]);
        }

        /// <summary>Proves the complete original VS→HS→DS→PS chain, all implicit control-point and patch-constant links.</summary>
        /// <remarks>Call for every tuple permitted by adjacent original shared keyword domains, model, tier and stereo selector.
        /// Every stage is independently requalified. This proves neither native draw delivery nor device capability.</remarks>
        public static ProgramValidationResult ValidateLink(byte[] vertex, OriginalTessellationStagePlan vertexPlan,
            byte[] hull, OriginalTessellationStagePlan hullPlan, byte[] domain, OriginalTessellationStagePlan domainPlan,
            byte[] pixel, OriginalTessellationStagePlan pixelPlan)
            => QualifiedStageLink.Validate(vertex, vertexPlan, hull, hullPlan, domain, domainPlan, pixel, pixelPlan);

        // Keep only the completed source proof needed to check each authored tuple. The decoded
        // instructions and byte arrays are local to conversion and never enter the link evidence.
        internal sealed class QualifiedStageLink
        {
            private readonly OriginalTessellationStagePlan plan;
            private readonly SignatureElement[] inputs, outputs, patch;
            private readonly Dictionary<uint, int> written, consumedInputs;
            private readonly StageInput[] inputFacts;

            internal bool MatchesStage(OriginalTessellationStagePlan other)
                => other != null && plan.Stage == other.Stage && plan.EyeControlPointRegister == other.EyeControlPointRegister;

            internal long RetainedBytes()
            {
                long size = 512L + DxbcParsingScope.SignatureBytes(inputs) + DxbcParsingScope.SignatureBytes(outputs)
                    + DxbcParsingScope.SignatureBytes(patch) + 96L * (written.Count + consumedInputs.Count);
                if (inputFacts != null)
                    foreach (var input in inputFacts) size += 192L + 2L * input.Semantic.Length;
                return size;
            }

            private QualifiedStageLink(Program source, OriginalTessellationStagePlan plan)
            {
                this.plan = plan;
                inputs = source.Inputs;
                outputs = source.Outputs;
                patch = source.Patch;
                written = source.Written;
                consumedInputs = source.ConsumedInputs;
                inputFacts = source.InputFacts;
            }

            internal static StageConversionResult Convert(byte[] program, OriginalTessellationStagePlan plan, out QualifiedStageLink link)
                => Convert(program, plan, true, out link);

            internal static StageConversionResult Convert(byte[] program, OriginalTessellationStagePlan plan, bool keepLink, out QualifiedStageLink link)
            {
                if (program == null || plan == null) throw new ArgumentNullException();
                link = null;
                try
                {
                    // Reuse the immutable evidence for one stage only. Every authored
                    // tuple still passes through RequireMatchingPlans and ValidateQualified.
                    var scope = keepLink ? DxbcParsingScope.Current : null;
                    var key = scope == null ? default : new DxbcParsingScope.ByteKey(program);
                    var cached = scope == null ? null : CachedStageConversion.Find(key, plan.Native, plan);
                    if (cached != null)
                    {
                        link = cached.Link;
                        return cached.CopyResult();
                    }
                    var source = Qualify(program, plan);
                    var result = ConvertQualified(program, plan, source);
                    if (keepLink && result.Success)
                    {
                        link = new QualifiedStageLink(source, plan);
                        if (scope != null) CachedStageConversion.Store(key, plan.Native, result, link);
                    }
                    return result;
                }
                catch (UnsupportedProgramException e) { return new StageConversionResult(null, null, new[] { e.Message }, e.Kind); }
            }

            internal static ProgramValidationResult Validate(byte[] vertex, OriginalTessellationStagePlan vertexPlan,
                byte[] hull, OriginalTessellationStagePlan hullPlan, byte[] domain, OriginalTessellationStagePlan domainPlan,
                byte[] pixel, OriginalTessellationStagePlan pixelPlan)
            {
                if (vertex == null || hull == null || domain == null || pixel == null || vertexPlan == null || hullPlan == null || domainPlan == null || pixelPlan == null) throw new ArgumentNullException();
                try
                {
                    RequireMatchingPlans(vertexPlan, hullPlan, domainPlan, pixelPlan);
                    return ValidateQualified(new QualifiedStageLink(Qualify(vertex, vertexPlan), vertexPlan),
                        new QualifiedStageLink(Qualify(hull, hullPlan), hullPlan), new QualifiedStageLink(Qualify(domain, domainPlan), domainPlan),
                        new QualifiedStageLink(Qualify(pixel, pixelPlan), pixelPlan));
                }
                catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
            }

            internal static ProgramValidationResult Validate(QualifiedStageLink vertex, QualifiedStageLink hull, QualifiedStageLink domain, QualifiedStageLink pixel)
            {
                if (vertex == null || hull == null || domain == null || pixel == null) throw new ArgumentNullException();
                try
                {
                    RequireMatchingPlans(vertex.plan, hull.plan, domain.plan, pixel.plan);
                    return ValidateQualified(vertex, hull, domain, pixel);
                }
                catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
            }

            private static void RequireMatchingPlans(OriginalTessellationStagePlan vertex, OriginalTessellationStagePlan hull,
                OriginalTessellationStagePlan domain, OriginalTessellationStagePlan pixel)
            {
                bool Matches(OriginalTessellationStagePlan other) => other.Native.StereoInstancing == vertex.Native.StereoInstancing
                    && other.EyeControlPointRegister == vertex.EyeControlPointRegister;
                Require(vertex.Stage == 1 && hull.Stage == 3 && domain.Stage == 4 && pixel.Stage == 0
                    && Matches(hull) && Matches(domain) && Matches(pixel),
                    "Original tessellation link requires matching four-stage eye dispatch");
            }

            private static ProgramValidationResult ValidateQualified(QualifiedStageLink v, QualifiedStageLink h, QualifiedStageLink d, QualifiedStageLink p)
            {
                Link(v.outputs, h.inputs, v.written, false, h.inputs.GroupBy(s => s.Register).ToDictionary(g => g.Key, g => g.Aggregate(0, (m, s) => m | s.Mask)));
                Require(SignaturesMatch(h.inputs, h.outputs), "Original Hull implicit passthrough changes control-point signature");
                Link(h.outputs, d.inputs, v.written, false, d.consumedInputs);
                Require(SignaturesMatch(h.patch, d.patch), "Original Hull/Domain patch-constant signatures differ");
                foreach (var field in h.patch)
                    Require(h.written.TryGetValue(field.Register, out int mask) && (field.Mask & ~mask) == 0,
                        "Original Hull patch constant lacks an unconditional phase write");
                Link(d.outputs, p.inputs, d.written, true, p.inputFacts.GroupBy(s => s.Register).ToDictionary(g => g.Key, g => g.Aggregate(0, (m, s) => m | s.ConsumedMask)));
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
        }

        private static Program Qualify(byte[] bytes, OriginalTessellationStagePlan plan)
        {
            var native = plan.Native;
            RequireValid(native.Buffers.All(b => b != null) && native.Textures.All(t => t != null) && native.EyeLocations.All(e => e != null), "Null original tessellation native descriptor");
            Require(native.EyeLocations.Count <= 1 && (native.StereoInstancing || native.EyeLocations.Count == 0)
                && native.EyeLocations.All(e => e.Row == 0 && e.Component == 0 && native.Buffers.Count(b => b.Register == e.Register && b.Rows == 1) == 1),
                "Original tessellation eye requires one exclusive singleton native slot");
            Require(native.Stage == (plan.Stage == 0 ? 0 : 1) && !native.StereoBuffer.HasValue && native.StereoRows.Count == 0
                && native.Buffers.All(b => b.ReadableMasks == null) && native.Textures.All(t => !t.StereoArray)
                && native.PerEyeScalarTail == null && native.SignedScalarInputRanges.Count == 0 && native.ObjectInstancing == null
                && native.InstanceStage == null && native.ProceduralParticle == null && !native.ForwardEye,
                "Original tessellation rejects relocated resources or instance contracts");
            var result = Read(bytes, plan.Stage);
            Require(!result.Inputs.Concat(result.Outputs).Concat(result.Patch).Any(s => s.Name.Equals(Carrier, StringComparison.OrdinalIgnoreCase)
                || s.SystemValue == InstanceId || s.SystemValue == RenderTargetArrayIndex || s.ComponentType != 3),
                "Original tessellation requires fresh carriers and original float signatures");
            if (plan.Stage != 0)
                Require(!result.Inputs.Concat(plan.Stage == 4 ? new SignatureElement[0] : result.Outputs).Any(s => s.Register == plan.EyeControlPointRegister),
                    "Tessellation eye carrier collides with original control-point signature");
            ValidateEyeOperands(result.Shader.Instructions, native);
            if (plan.Stage == 0 || plan.Stage == 1)
            {
                var check = D3D11ProgramRetargeter.Convert(bytes, IdentityPlan(native));
                RequireProgram(check);
                RequireValid(check.Program.SequenceEqual(bytes), "Original tessellation ordinary-stage identity changed");
                result.InputFacts = check.Report.OriginalInputs.ToArray();
                if (plan.Stage == 0)
                    Require(!check.Report.OriginalInputs.Any(i => i.SystemValue == Position && (i.ConsumedMask & 3) != 0),
                        "Tessellation pixel x/y requires unavailable original viewport routing");
                else
                {
                    Require(native.EyeLocations.Count == 0 && !result.Outputs.Any(s => s.SystemValue == Position),
                        "Tessellation Vertex must retain authored pre-rasterizer control points");
                    result.Written = UnconditionalWrites(result.Shader.Instructions);
                }
                return result;
            }
            ValidateTessellation(result, plan);
            return result;
        }

        private static void ValidateEyeOperands(Instruction[] instructions, ProgramRetargetingPlan native)
        {
            if (native.EyeLocations.Count == 0) return;

            // Check all declarations before reporting any malformed executable read.
            foreach (var instruction in instructions)
            {
                if (!DxbcTessellationFormat.IsDeclaration(instruction.Opcode) || instruction.Opcode == DclCb) continue;
                foreach (var operand in instruction.Operands) ValidateEyeOperand(instruction, operand, native, true);
            }
            foreach (var instruction in instructions)
            {
                if (DxbcTessellationFormat.IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands) ValidateEyeOperand(instruction, operand, native, false);
            }
        }

        private static void ValidateEyeOperand(Instruction instruction, Operand operand, ProgramRetargetingPlan native, bool declaration)
        {
            if (Eye(operand, native))
            {
                Require(!declaration, "Original tessellation eye appears in an unknown declaration");
                Require(instruction.Operands.Contains(operand) && operand.Modifier == 0 && ScalarX(operand)
                    && !operand.HasRelativeIndex && operand.Indices[1].Immediate == 0
                    && native.EyeLocations.Any(e => e.Component == 0 && e.Row == 0 && e.Register == operand.Indices[0].Immediate),
                    "Original tessellation eye requires an unmodified direct scalar Int32 x read");
            }
            foreach (var index in operand.Indices)
                if (index.Relative != null) ValidateEyeOperand(instruction, index.Relative, native, declaration);
        }

        private static Program Read(byte[] bytes, int stage)
        {
            var sections = ParseContainer((byte[])bytes.Clone()); ValidateChecksum(bytes);
            Require(sections.Select(s => s.Tag).All(t => t == "ISGN" || t == "OSGN" || t == "SHEX" || t == "PCSG"), "Unknown original tessellation chunks");
            RequireValid(sections.Count(s => s.Tag == "ISGN") == 1 && sections.Count(s => s.Tag == "OSGN") == 1
                && sections.Count(s => s.Tag == "SHEX") == 1 && sections.Count(s => s.Tag == "PCSG") == (stage == 3 || stage == 4 ? 1 : 0), "Original tessellation chunk set mismatch");
            var shader = stage == 3 || stage == 4 ? Decode(sections.Single(s => s.Tag == "SHEX").Data) : DecodeShader(sections.Single(s => s.Tag == "SHEX").Data);
            RequireValid(shader.Version == ((uint)stage << 16 | 0x50u), "Original tessellation metadata/model mismatch");
            return new Program { Sections = sections, Shader = shader,
                Inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data), Outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data),
                Patch = stage == 3 || stage == 4 ? DecodeSignature(sections.Single(s => s.Tag == "PCSG").Data) : new SignatureElement[0] };
        }

        private static void ValidateTessellation(Program source, OriginalTessellationStagePlan plan)
        {
            var instructions = source.Shader.Instructions;
            void Declaration(int opcode, uint control)
            {
                uint expectedWord = 0x1000000u | (uint)opcode | control << 11;
                bool found = false;
                foreach (var instruction in instructions)
                {
                    if (instruction.Opcode != opcode) continue;
                    if (found || instruction.Words.Length != 1 || instruction.Words[0] != expectedWord)
                        throw new UnsupportedProgramException("Unqualified original tessellation declaration " + opcode);
                    found = true;
                }
                if (!found) throw new UnsupportedProgramException("Unqualified original tessellation declaration " + opcode);
            }
            Declaration(147, 3); Declaration(149, 2);
            Require(source.Patch.Length >= 4 && source.Patch.Take(4).Select((s, i) => s.Register == i && s.ComponentType == 3 && s.Mask == 1
                && s.SystemValue == (i == 3 ? 14u : 13u) && s.SemanticIndex == (i == 3 ? 0u : (uint)i)
                && s.Name.Equals(i == 3 ? "SV_InsideTessFactor" : "SV_TessFactor", StringComparison.OrdinalIgnoreCase)).All(v => v),
                "Original triangle patch signature lacks its four exact tessfactor elements");
            if (plan.Stage == 3)
            {
                Declaration(148, 3); Declaration(150, 3); Declaration(151, 3);
                Require(instructions.Take(6).Select(i => i.Opcode).SequenceEqual(new[] { 113, 147, 148, 149, 150, 151 }) && instructions[0].Opcode == 113 && instructions[0].Words.SequenceEqual(new[] { 0x1000071u })
                    && !instructions.Any(i => i.Opcode == 114 || i.Opcode == 154), "Original Hull requires implicit control-point passthrough and bounded phases");
                Require(SignaturesMatch(source.Inputs, source.Outputs), "Original Hull control-point passthrough signature mismatch");
                var global = new List<Instruction>(); var phases = new List<Phase>(); Phase current = null;
                foreach (var instruction in instructions.Skip(1))
                {
                    if (instruction.Opcode == 115 || instruction.Opcode == 116)
                    { current = new Phase { Marker = instruction }; phases.Add(current); }
                    else if (current == null) global.Add(instruction);
                    else current.Instructions.Add(instruction);
                }
                Require(phases.Count > 0 && global.All(i => DxbcTessellationFormat.IsDeclaration(i.Opcode)) && global.All(i => i.Opcode == DclCb || i.Opcode == 106 || i.Opcode >= 147 && i.Opcode <= 151),
                    "Original Hull has executable or unqualified shared declarations");
                foreach (var phase in phases)
                {
                    ValidatePhase(source, phase, global, plan);
                    foreach (var write in phase.Written) { source.Written.TryGetValue(write.Key, out int old); source.Written[write.Key] = old | write.Value; }
                }
                source.Phases = phases;
            }
            else
            {
                Require(instructions.Take(2).Select(i => i.Opcode).SequenceEqual(new[] { 147, 149 }), "Domain stage declarations must precede executable code");
                Require(!instructions.Any(i => i.Opcode == 113 || i.Opcode == 115 || i.Opcode == 116 || i.Opcode == 148 || i.Opcode >= 150 && i.Opcode <= 154), "Domain contains Hull phase declarations");
                var phase = new Phase { Instructions = instructions.Where(i => i.Opcode != 147 && i.Opcode != 149).ToList() };
                ValidatePhase(source, phase, new List<Instruction>(), plan); source.Phases = new List<Phase> { phase }; source.Written = phase.Written;
                var position = source.Outputs.Where(s => s.SystemValue == Position).ToArray();
                Require(position.Length == 1 && position[0].Name.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase) && position[0].Mask == 15
                    && source.Written.TryGetValue(position[0].Register, out int mask) && (mask & 15) == 15, "Original Domain must write the final position");
            }
        }
        private static void ValidatePhase(Program source, Phase phase, List<Instruction> global, OriginalTessellationStagePlan plan)
        {
            var all = global.Where(i => i.Opcode == DclCb || i.Opcode == 106).Concat(phase.Instructions).ToArray();
            var body = phase.Instructions.Where(i => !DxbcTessellationFormat.IsDeclaration(i.Opcode)).ToArray();
            Require(body.Length > 0 && body.Last().Opcode == Ret && body.Count(i => i.Opcode == Ret) == 1
                && body.All(i => i.Opcode == Ret || DxbcStructuredControlFlow.DestinationCount(i.Opcode) > 0),
                "Original tessellation phase requires unconditional bounded arithmetic and one terminal return");
            bool executable = false;
            var cpMasks = new Dictionary<uint, int>(); var patchMasks = new Dictionary<uint, int>(); var outMasks = new Dictionary<uint, int>();
            int nextInput = checked((int)source.Inputs.Select(s => s.Register).DefaultIfEmpty(0u).Max() + 1), domainRegister = -1, forkRegister = -1;
            var patchRegisters = new Dictionary<uint, int>();
            var counts = all.Where(i => i.Opcode == 153).ToArray();
            int instances = counts.Length == 0 ? 1 : checked((int)counts[0].Suffix[0]);
            Require(counts.Length <= 1 && (counts.Length == 0 || plan.Stage == 3 && phase.Marker.Opcode == 115 && instances > 0 && instances <= 32),
                "Unqualified original Hull fork instance count");
            var ranges = all.Where(i => i.Opcode == 91).ToArray();
            var normalized = new List<Instruction>();
            var normalizedInputs = new Dictionary<uint, int>();
            foreach (var instruction in all)
            {
                if (!DxbcTessellationFormat.IsDeclaration(instruction.Opcode)) { executable = true; continue; }
                RequireValid(!executable, "Tessellation phase declaration after executable code");
                if (instruction.Opcode == 153) continue;
                if (instruction.Opcode == 91)
                {
                    var r = instruction.Operands[0];
                    Require(plan.Stage == 3 && instances > 1 && r.Kind == Output && r.Modifier == 0 && r.Selection == 0
                        && r.Indices.Length == 1 && r.Indices[0].Relative == null && instruction.Suffix[0] > 0
                        && (ulong)r.Indices[0].Immediate + instruction.Suffix[0] <= 32,
                        "Original Hull index range is not a bounded fork output range");
                    continue;
                }
                if (instruction.Opcode == DclInput)
                {
                    var operand = instruction.Operands[0];
                    RequireValid(operand.Modifier == 0 && !operand.HasRelativeIndex, "Modified tessellation input declaration");
                    uint register; int mask;
                    if (operand.Kind == ControlPoint)
                    {
                        Require(operand.Indices.Length == 2 && operand.Indices[0].Immediate == 3 && operand.Selection == 0,
                            "Original tessellation control-point declaration requires exactly three points");
                        register = operand.Indices[1].Immediate; mask = operand.Components;
                        RequireSignature(source.Inputs, register, mask, 0); AddMask(cpMasks, register, mask);
                    }
                    else if (operand.Kind == PatchConstant)
                    {
                        Require(plan.Stage == 3 && operand.Selection == 0 && operand.Indices.Length == 1, "Original patch input requires a Hull phase");
                        uint patch = operand.Indices[0].Immediate; mask = operand.Components;
                        RequireSignature(source.Patch, patch, mask, patch < 3 ? 13u : patch == 3 ? 14u : 0u);
                        Require(source.Written.TryGetValue(patch, out int written) && (mask & ~written) == 0,
                            "Original Hull patch read precedes a complete earlier phase write");
                        AddMask(patchMasks, patch, mask); register = (uint)nextInput++; patchRegisters.Add(patch, (int)register);
                    }
                    else if (operand.Kind == DomainPoint)
                    {
                        Require(plan.Stage == 4 && operand.Words.SequenceEqual(new[] { 0x1c072u }) && domainRegister == -1,
                            "Original triangle Domain location must be the declared unindexed xyz input");
                        register = (uint)nextInput++; domainRegister = (int)register; mask = 7;
                    }
                    else if (operand.Kind == ForkId)
                    {
                        Require(plan.Stage == 3 && instances > 1 && operand.Words.SequenceEqual(new[] { 0x17000u }) && forkRegister == -1,
                            "Original Hull fork id requires its exact unindexed scalar declaration");
                        register = (uint)nextInput++; forkRegister = (int)register; mask = 1;
                    }
                    else throw new UnsupportedProgramException("Unknown original tessellation input operand");
                    RequireLimit(register < 32, "Normalized tessellation input register budget exceeded");
                    AddMask(normalizedInputs, register, mask);
                    normalized.Add(NewInstruction(DclInput, new[] { MaskRegister(Input, register, mask) })); continue;
                }
                if (instruction.Opcode == DclOutput || instruction.Opcode == DclOutputSiv)
                {
                    var o = instruction.Operands[0];
                    Require(o.Kind == Output && o.Selection == 0 && o.Modifier == 0 && o.Indices.Length == 1 && o.Indices[0].Relative == null,
                        "Invalid original tessellation output declaration");
                    uint r = o.Indices[0].Immediate; uint system = instruction.Suffix.Length == 0 ? 0 : instruction.Suffix[0];
                    uint signatureSystem = plan.Stage == 3 ? r < 3 ? 13u : r == 3 ? 14u : 0u : system;
                    Require(plan.Stage == 4 ? system == 0 || system == Position : system == (r < 4 ? 17u + r : 0u),
                        "Original triangle phase output system value mismatch");
                    RequireSignature(plan.Stage == 3 ? source.Patch : source.Outputs, r, o.Components, signatureSystem);
                    AddMask(outMasks, r, o.Components);
                    normalized.Add(NewInstruction(plan.Stage == 4 && system == Position ? DclOutputSiv : DclOutput, new[] { o.Words },
                        plan.Stage == 4 && system == Position ? new[] { Position } : null)); continue;
                }
                Require(instruction.Opcode == DclCb || instruction.Opcode == 88 || instruction.Opcode == 90 || instruction.Opcode == DclTemps || instruction.Opcode == 106,
                    "Unqualified original tessellation phase declaration " + instruction.Opcode);
                normalized.Add(instruction);
            }
            Require(forkRegister >= 0 == (instances > 1) && (instances > 1 || ranges.Length == 0), "Original fork id/count/index-range mismatch");
            if (instances > 1)
                phase.Written = ProveForkWrites(body, instances, outMasks, ranges);
            else phase.Written = UnconditionalWrites(body);
            foreach (var write in phase.Written)
                Require(outMasks.TryGetValue(write.Key, out int mask) && (write.Value & ~mask) == 0, "Original tessellation writes undeclared output components");
            foreach (var instruction in body)
            {
                var operands = instruction.Operands;
                var rewritten = operands.Length == 0 ? Array.Empty<WordView>() : new WordView[operands.Length];
                for (int i = 0; i < operands.Length; i++)
                {
                    var operand = operands[i];
                    ValidatePhaseOperand(operand, cpMasks, patchMasks, domainRegister, forkRegister);
                    if (operand.Kind == ControlPoint) rewritten[i] = Normalize(operand, Input, operand.Indices[1].Immediate);
                    else if (operand.Kind == PatchConstant) rewritten[i] = Normalize(operand, Input, (uint)patchRegisters[operand.Indices[0].Immediate]);
                    else if (operand.Kind == DomainPoint) rewritten[i] = Normalize(operand, Input, (uint)domainRegister);
                    else if (operand.Kind == ForkId) rewritten[i] = Normalize(operand, Input, (uint)forkRegister, true);
                    else if (operand.Kind == Output && operand.Indices[0].Relative != null) rewritten[i] = Normalize(operand, Output, operand.Indices[0].Immediate);
                    else rewritten[i] = operand.Words;
                }
                var changed = NewInstruction(instruction.Opcode, rewritten, instruction.Suffix);
                var controls = instruction.Words[0] & 0x00fff800u;
                if (controls != 0)
                {
                    var words = changed.Words.ToArray();
                    words[0] |= controls;
                    changed = DecodeOwnedInstruction(words);
                }
                normalized.Add(changed);
            }
            var inputSignature = normalizedInputs.Select(k => Synthetic(k.Key, k.Value, false)).ToArray();
            var outputSignature = outMasks.Select(k => Synthetic(k.Key, k.Value, true,
                plan.Stage == 4 && source.Outputs.Any(s => s.Register == k.Key && s.SystemValue == Position) ? Position : 0u)).ToArray();
            // This disposable validation image projects separate native register files onto ordinary registers.
            // It proves masks, bounds and existing opcode/resource rules; native phases, fork ranges and
            // original links are proved separately. It is never emitted as executable shader data.
            var fake = SerializeContainer(new[] { new Section("ISGN", Signature(inputSignature)), new Section("OSGN", Signature(outputSignature)), new Section("SHEX", EncodeShader(0x10050u, normalized)) });
            var check = D3D11ProgramRetargeter.Convert(fake, IdentityPlan(plan.Native)); RequireProgram(check);
            foreach (var input in check.Report.OriginalInputs.Where(i => cpMasks.ContainsKey(i.Register)))
            { AddWrite(source.DeclaredInputs, input.Register, input.DeclaredMask); AddWrite(source.ConsumedInputs, input.Register, input.ConsumedMask); }
            RequireValid(check.Program.SequenceEqual(fake), "Original tessellation phase native validation changed its validation image");
        }

        private static void ValidatePhaseOperand(Operand operand, Dictionary<uint, int> cpMasks, Dictionary<uint, int> patchMasks,
            int domainRegister, int forkRegister)
        {
            if (operand.Kind == ControlPoint)
                Require(operand.Indices.Length == 2 && !operand.HasRelativeIndex && operand.Indices[0].Immediate < 3
                    && cpMasks.ContainsKey(operand.Indices[1].Immediate), "Original control-point read exceeds its phase declaration");
            if (operand.Kind == PatchConstant) Require(operand.Indices.Length == 1 && operand.Indices[0].Relative == null && patchMasks.ContainsKey(operand.Indices[0].Immediate), "Undeclared original phase patch read");
            if (operand.Kind == DomainPoint) Require(domainRegister >= 0 && operand.Indices.Length == 0 && operand.Modifier == 0, "Undeclared original Domain location");
            if (operand.Kind == ForkId) Require(forkRegister >= 0 && operand.Indices.Length == 0 && operand.Modifier == 0, "Undeclared original fork instance id");
            foreach (var index in operand.Indices)
                if (index.Relative != null) ValidatePhaseOperand(index.Relative, cpMasks, patchMasks, domainRegister, forkRegister);
        }

        private static Dictionary<uint, int> ProveForkWrites(Instruction[] body, int count, Dictionary<uint, int> declarations, Instruction[] ranges)
        {
            // Each original invocation is at most 32; enumerate the exact UInt32 arithmetic,
            // never float shader math or an inferred input range. No program bytes change.
            Require(body.All(i => i.Opcode == Mov || i.Opcode == 30 || i.Opcode == 79 || i.Opcode == 55 || i.Opcode == Ret),
                "Original fork indexed writes require the bounded UInt MOV/IADD/ULT/MOVC path");
            var writes = new Dictionary<uint, int>();
            for (uint instance = 0; instance < count; instance++)
            {
                var values = new Dictionary<ulong, uint>();
                uint Value(Operand o)
                {
                    Require(o.Modifier == 0, "Modified Hull fork integer source");
                    if (o.Kind == ForkId) { Require(o.Indices.Length == 0 && ScalarX(o), "Hull fork id source is not scalar x"); return instance; }
                    if (o.Kind == Immediate32) { Require(o.Literals.Length == 1, "Hull fork source requires one exact UInt32 word"); return o.Literals[0]; }
                    Require(IsRegister(o, Temp) && o.Selection == 2 && values.ContainsKey((ulong)o.Indices[0].Immediate * 4 + (uint)o.Components), "Hull fork index reads an undefined scalar temporary");
                    return values[(ulong)o.Indices[0].Immediate * 4 + (uint)o.Components];
                }
                foreach (var instruction in body.Where(i => i.Opcode != Ret))
                {
                    Require((instruction.Words[0] & 0x00fff800u) == 0, "Modified Hull fork integer instruction");
                    uint value = instruction.Opcode == Mov ? Value(instruction.Operands[1])
                        : instruction.Opcode == 30 ? unchecked(Value(instruction.Operands[1]) + Value(instruction.Operands[2]))
                        : instruction.Opcode == 79 ? Value(instruction.Operands[1]) < Value(instruction.Operands[2]) ? uint.MaxValue : 0
                        : Value(instruction.Operands[1]) != 0 ? Value(instruction.Operands[2]) : Value(instruction.Operands[3]);
                    var destination = instruction.Operands[0];
                    Require(destination.Selection == 0 && destination.Modifier == 0 && destination.Indices.Length == 1, "Invalid Hull fork integer destination");
                    if (destination.Kind == Temp)
                    {
                        Require(destination.Indices[0].Relative == null && destination.Components > 0 && (destination.Components & destination.Components - 1) == 0, "Hull fork integer destination is not one direct lane");
                        for (uint lane = 0; lane < 4; lane++) if ((destination.Components & 1 << (int)lane) != 0) values[(ulong)destination.Indices[0].Immediate * 4 + lane] = value;
                    }
                    else
                    {
                        Require(destination.Kind == Output && instruction.Opcode == Mov, "Hull fork index path has an unsupported output instruction");
                        uint register = destination.Indices[0].Immediate;
                        if (destination.Indices[0].Relative != null)
                        {
                            register = unchecked(register + Value(destination.Indices[0].Relative));
                            Require(ranges.Any(r => r.Operands[0].Indices[0].Immediate == destination.Indices[0].Immediate
                                && r.Operands[0].Components == destination.Components && register >= r.Operands[0].Indices[0].Immediate
                                && register - r.Operands[0].Indices[0].Immediate < r.Suffix[0]), "Hull fork output index exceeds the original index range");
                        }
                        Require(declarations.TryGetValue(register, out int mask) && (destination.Components & ~mask) == 0, "Hull fork output index selects undeclared original components");
                        AddWrite(writes, register, destination.Components);
                    }
                }
            }
            return writes;
        }

        private static Dictionary<uint, int> UnconditionalWrites(IEnumerable<Instruction> instructions)
        {
            var body = instructions.Where(i => !DxbcFormat.IsDeclaration(i.Opcode)).ToArray();
            Require(body.Length > 0 && body.Last().Opcode == Ret && body.Count(i => i.Opcode == Ret) == 1
                && body.All(i => i.Opcode == Ret || DxbcStructuredControlFlow.DestinationCount(i.Opcode) > 0), "Original stage output proof requires an unconditional terminal arithmetic path");
            var result = new Dictionary<uint, int>();
            foreach (var instruction in body)
            foreach (var o in instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Where(o => o.Kind == Output))
            { Require(o.Indices.Length == 1 && o.Indices[0].Relative == null, "Unproved relative original output write"); AddWrite(result, o.Indices[0].Immediate, o.Components); }
            return result;
        }
        private static void AddMask(Dictionary<uint, int> masks, uint register, int mask)
        { RequireValid(mask > 0 && mask <= 15 && (!masks.TryGetValue(register, out int old) || (old & mask) == 0), "Overlapping original phase declaration"); masks[register] = (masks.TryGetValue(register, out old) ? old : 0) | mask; }
        private static void AddWrite(Dictionary<uint, int> masks, uint register, int mask)
        { masks.TryGetValue(register, out int old); masks[register] = old | mask; }
        private static void RequireSignature(SignatureElement[] signature, uint register, int mask, uint system)
        { var found = signature.Where(s => s.Register == register).ToArray(); Require(found.Length > 0 && found.All(s => s.ComponentType == 3 && s.SystemValue == system) && (mask & ~found.Aggregate(0, (a, s) => a | s.Mask)) == 0, "Original tessellation declaration/signature mismatch"); }
        private static bool SignaturesMatch(SignatureElement[] a, SignatureElement[] b)
            => a.Length == b.Length && a.Zip(b, (x, y) => x.Name.Equals(y.Name, StringComparison.OrdinalIgnoreCase) && x.SemanticIndex == y.SemanticIndex
                && x.SystemValue == y.SystemValue && x.ComponentType == y.ComponentType && x.Register == y.Register && x.Mask == y.Mask).All(x => x);
        private static void Link(SignatureElement[] producer, SignatureElement[] consumer, Dictionary<uint, int> written, bool rasterizer, Dictionary<uint, int> consumed)
        {
            foreach (var input in consumer.Where(s => consumed.TryGetValue(s.Register, out int read) && (read & s.Mask) != 0 && !(rasterizer && s.SystemValue == IsFrontFace)))
            {
                int required = consumed[input.Register] & input.Mask;
                var matches = producer.Where(s => s.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase) && s.SemanticIndex == input.SemanticIndex).ToArray();
                Require(matches.Length == 1 && matches[0].ComponentType == input.ComponentType && matches[0].SystemValue == input.SystemValue
                    && (required & ~matches[0].Mask) == 0 && (required & matches[0].UsedMask) == 0
                    && written.TryGetValue(matches[0].Register, out int mask) && (required & ~mask) == 0,
                    "Consumed original tessellation signature lacks a compatible unconditional producer");
            }
        }
        private static ProgramRetargetingPlan IdentityPlan(ProgramRetargetingPlan native)
            => new ProgramRetargetingPlan(native.Stage, native.Buffers, native.Textures, native.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], false, false);
        private static bool Eye(Operand operand, ProgramRetargetingPlan native)
        {
            if (operand.Kind != Cb || operand.Indices.Length != 2) return false;
            var locations = native.EyeLocations;
            for (int i = 0; i < locations.Count; i++)
                if (locations[i].Register == operand.Indices[0].Immediate) return true;
            return false;
        }
        private static uint[] Cp(uint register, bool declaration, uint point, Operand original = null)
        {
            uint token = 2u | (declaration ? 0x10u : original == null || original.Selection == 2 ? 0xau : 6u) | (uint)ControlPoint << 12 | 2u << 20;
            return new[] { token, point, register };
        }
        private static uint[] MaskRegister(int kind, uint register, int mask) => new[] { 2u | (uint)mask << 4 | (uint)kind << 12 | 1u << 20, register };
        private static uint[] Normalize(Operand operand, int kind, uint register, bool scalar = false)
        {
            uint token = scalar ? 0x10000au | (uint)kind << 12 : operand.Words[0] & 0x80000fffu | (uint)kind << 12 | 1u << 20;
            return (token & 0x80000000u) != 0 ? new[] { token, operand.Words[1], register } : new[] { token, register };
        }
        private static SignatureElement Synthetic(uint register, int mask, bool output, uint system = 0)
            => new SignatureElement { Name = system == Position ? "SV_POSITION" : "TESS_VALIDATION" + register, SemanticIndex = 0, SystemValue = system, ComponentType = 3, Register = register, Mask = mask, UsedMask = output ? 0 : mask };
        private static byte[] Signature(SignatureElement[] elements)
        {
            int names = 8 + 24 * elements.Length; var strings = elements.Select(s => Encoding.ASCII.GetBytes(s.Name + "\0")).ToArray();
            var data = new byte[(names + strings.Sum(s => s.Length) + 3) & ~3]; WriteUInt32(data, 0, (uint)elements.Length); WriteUInt32(data, 4, 8);
            for (int i = 0; i < elements.Length; i++)
            {
                var e = elements[i]; int row = 8 + i * 24; WriteUInt32(data, row, (uint)names); WriteUInt32(data, row + 4, e.SemanticIndex);
                WriteUInt32(data, row + 8, e.SystemValue); WriteUInt32(data, row + 12, e.ComponentType); WriteUInt32(data, row + 16, e.Register);
                data[row + 20] = (byte)e.Mask; data[row + 21] = (byte)e.UsedMask; Buffer.BlockCopy(strings[i], 0, data, names, strings[i].Length); names += strings[i].Length;
            }
            return data;
        }
        private static void RequireProgram(StageConversionResult result)
        { if (!result.Success) throw new UnsupportedProgramException("Original tessellation native validation: " + string.Join("; ", result.Diagnostics), result.RejectionKind); }
        private static StageConversionResult Identity(byte[] bytes, Program source, OriginalTessellationStagePlan plan)
            => new StageConversionResult((byte[])bytes.Clone(), Report(source, plan, new List<int>(), 0, 0, -1, -1), new string[0]);
        private static StageConversionReport Report(Program source, OriginalTessellationStagePlan plan, List<int> changed, int inserted, int reads, int input, int output)
            => new StageConversionReport { VersionToken = source.Shader.Version, Stage = plan.Stage == 1 ? "Vertex" : plan.Stage == 3 ? "Hull" : plan.Stage == 4 ? "Domain" : "Fragment",
                StereoInstancing = plan.Native.StereoInstancing, OriginalInstructionCount = source.Shader.Instructions.Length,
                UnchangedOriginalInstructionCount = source.Shader.Instructions.Length - changed.Count, ChangedOriginalInstructionOffsets = changed.AsReadOnly(), InsertedInstructionCount = inserted,
                EyeInputRegister = input, EyeOutputRegister = output, EyeReadCount = reads, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = plan.Stage == 4 && plan.Native.StereoInstancing,
                OriginalInputs = (source.InputFacts ?? source.Inputs.Select(s => new StageInput(s.Name, s.SemanticIndex, s.SystemValue, s.ComponentType, s.Register, s.Mask, s.UsedMask, source.DeclaredInputs.TryGetValue(s.Register, out int declared) ? declared & s.Mask : 0, source.ConsumedInputs.TryGetValue(s.Register, out int consumed) ? consumed & s.Mask : 0)).ToArray()).ToList().AsReadOnly() };
        private static void VerifyPreservation(Program source, byte[] targetBytes, OriginalTessellationStagePlan plan, List<Instruction> expected, List<int> changed, int inserted)
        {
            var target = Read(targetBytes, plan.Stage);
            RequireValid(target.Shader.Instructions.Length == source.Shader.Instructions.Length + inserted
                && target.Shader.Instructions.Zip(expected, (a, b) => a.Words.SequenceEqual(b.Words)).All(x => x), "Tessellation appended token readback mismatch");
            RequireValid(source.Sections.Where(s => s.Tag != "SHEX" && s.Tag != "ISGN" && s.Tag != "OSGN").All(s => target.Sections.Single(t => t.Tag == s.Tag).Data.SequenceEqual(s.Data)), "Tessellation patch/native section changed");
            int cursor = 0;
            foreach (var original in source.Shader.Instructions)
            {
                Instruction match = null;
                while (cursor < target.Shader.Instructions.Length)
                {
                    var candidate = target.Shader.Instructions[cursor++];
                    if (!changed.Contains(original.Offset) ? candidate.Words.SequenceEqual(original.Words)
                        : candidate.Opcode == original.Opcode && candidate.Words[0] == original.Words[0]
                            && candidate.Operands.Length == original.Operands.Length && candidate.Suffix.SequenceEqual(original.Suffix)
                            && candidate.Operands.Zip(original.Operands, (a, b) => Eye(b, plan.Native)
                                ? a.Words.SequenceEqual(Cp((uint)plan.EyeControlPointRegister, false, 0, b)) : a.Words.SequenceEqual(b.Words)).All(x => x)) { match = candidate; break; }
                }
                RequireValid(match != null, "Tessellation original instruction/native address preservation failed");
            }
        }
    }
}
