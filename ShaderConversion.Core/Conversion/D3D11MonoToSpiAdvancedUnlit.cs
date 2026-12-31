using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves both bounded original advanced-unlit stages and their actual static producer link.</summary>
        /// <param name="vertex">Complete original SM4 vertex DXBC; copied before inspection.</param>
        /// <param name="fragment">Complete original SM4 fragment DXBC; copied before inspection.</param>
        /// <param name="vertexPlan">Independently qualified original vertex bindings and selectors.</param>
        /// <param name="fragmentPlan">Qualified paired fragment bindings; only vertex-light selection may differ.</param>
        /// <returns>Typed validation without conversion or partial output.</returns>
        /// <exception cref="ArgumentNullException">Any program or plan is null.</exception>
        public static ProgramValidationResult ValidateAdvancedUnlitSource(byte[] vertex, byte[] fragment,
            MonoToSpiAdvancedUnlitPlan vertexPlan, MonoToSpiAdvancedUnlitPlan fragmentPlan)
        {
            if (vertex == null || fragment == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                RequireAdvancedUnlitPair((byte[])vertex.Clone(), (byte[])fragment.Clone(), vertexPlan, fragmentPlan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds only SPI eye/layer mechanics, viewer VP indexing and same-eye fragment camera indexing.</summary>
        /// <param name="program">Complete original stage DXBC; copied immediately.</param>
        /// <param name="pairedProgram">Complete original opposite stage; copied immediately.</param>
        /// <param name="plan">Qualified immutable source stage plan.</param>
        /// <param name="pairedPlan">Original matching selector plan.</param>
        /// <returns>Caller-owned bytes and final instruction evidence, or typed rejection with no partial output.</returns>
        /// <exception cref="ArgumentNullException">Any program or plan is null.</exception>
        /// <remarks>All original math, SH/four-light and unused light coordinates, native Time and material/resource
        /// inputs remain intact. VS Frame368 becomes native Stereo1056 with VP rows32..35+4*eye. PS camera.xyz
        /// alone moves from cb1 row4 to added cb2 row64+eye; the full source Camera144 remains declared.
        /// Source native values, complete groups/padding, paired-eye delivery, selection, scheduling and OPTIONS3
        /// remain unfulfilled. No reconstruction, defaults or runtime admission is supplied. Calls are independent;
        /// callers must not mutate arrays during copies. Returned arrays belong to the caller.</remarks>
        public static StageConversionResult ConvertAdvancedUnlit(byte[] program, byte[] pairedProgram,
            MonoToSpiAdvancedUnlitPlan plan, MonoToSpiAdvancedUnlitPlan pairedPlan)
        {
            if (program == null || pairedProgram == null || plan == null || pairedPlan == null) throw new ArgumentNullException();
            try
            {
                var data = (byte[])program.Clone(); var paired = (byte[])pairedProgram.Clone(); bool vertex = plan.Stage == 1;
                RequireAdvancedUnlitPair(vertex ? data : paired, vertex ? paired : data,
                    vertex ? plan : pairedPlan, vertex ? pairedPlan : plan);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
                var result = D3D11ProgramRetargeter.Convert(data, AdvancedUnlitStage(plan, true));
                if (!result.Success) return result;
                var changed = new HashSet<int>(result.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in shader.Instructions)
                    if (instruction.Opcode == DclCb && vertex && instruction.Operands[0].Indices[0].Immediate == plan.FrameSlot
                        || !IsDeclaration(instruction.Opcode) && instruction.Operands.Any(o => o.Kind == Cb
                            && (vertex ? o.Indices[0].Immediate == plan.FrameSlot : o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 4)))
                        changed.Add(instruction.Offset);
                result = vertex ? RewriteMatrixAddresses(result, plan.FrameSlot, false, shader.Instructions.Length, changed)
                    : RewriteAdvancedUnlitCamera(result, shader.Instructions.Length, changed);
                var check = D3D11ProgramValidator.Validate(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                check = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(result.Program)).Data);
                RequireValid(final.Instructions.Length == result.Report.OriginalInstructionCount + result.Report.InsertedInstructionCount
                    && result.Report.UnchangedOriginalInstructionCount + result.Report.ChangedOriginalInstructionOffsets.Count == result.Report.OriginalInstructionCount,
                    "Advanced unlit final instruction evidence differs from final DXBC");
                return result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static int AdvancedUnlitKind(MonoToSpiAdvancedUnlitPlan p)
            => p.Pass == 0 ? p.Stage == 1 ? p.LightProbe ? p.VertexLights ? 5 : 1 : p.VertexLights ? 3 : 0 : p.Gradient ? 9 : 8
                : p.Stage == 1 ? p.Light == "DIRECTIONAL" ? 13 : p.Light == "SPOT" ? 15 : p.Light == "DIRECTIONAL_COOKIE" ? 19 : 12
                    : p.Light == "DIRECTIONAL" ? 23 : p.Light == "SPOT" ? 25 : p.Light == "DIRECTIONAL_COOKIE" ? 29 : 22;

        private static ConstantBufferSlot[] AdvancedUnlitBuffers(MonoToSpiAdvancedUnlitPlan p)
        {
            bool vertex = p.Stage == 1, lighting = vertex && p.Pass == 0 && (p.LightProbe || p.VertexLights);
            bool matrix = p.Pass == 1 && p.Light != "DIRECTIONAL"; int globals = matrix ? 13 : 9;
            int[] rows = vertex ? lighting ? new[] { globals, 48, 11, 23 } : new[] { globals, 11, 23 } : new[] { globals, 9 };
            return rows.Select((count, slot) => new ConstantBufferSlot(slot, count, Enumerable.Range(0, count).Select(row =>
            {
                if (!vertex) return slot == 1 ? row == 0 ? 2 : row == 4 ? 7 : 0
                    : row == (matrix ? 10 : 6) ? 15 : row == (matrix ? 11 : 7) ? 7
                        : p.Pass == 0 && !p.Gradient && row == 5 ? 7 : 0;
                if (slot == 0) return row == globals - 1 ? 15 : matrix && row >= 4 && row <= 7
                    ? p.Light == "SPOT" ? 15 : p.Light == "DIRECTIONAL_COOKIE" ? 3 : 7 : 0;
                if (lighting && slot == 1) return p.LightProbe && row >= 39 && row <= 44 ? 15
                    : p.LightProbe && row == 45 ? 7 : p.VertexLights && row >= 3 && row <= 6 ? 15
                        : p.VertexLights && row >= 7 && row <= 10 ? 7 : 0;
                return slot == p.DrawSlot ? row < 4 ? 15 : row < 7 ? 7 : 0 : row >= 17 && row <= 20 ? 15 : 0;
            }))).ToArray();
        }

        private static ProgramRetargetingPlan AdvancedUnlitStage(MonoToSpiAdvancedUnlitPlan p, bool stereo)
            => new ProgramRetargetingPlan(p.Stage, p.Buffers, p.Stage == 1 ? new TextureSlot[0] : new[] { new TextureSlot(0, 3), new TextureSlot(1, 3) },
                p.Stage == 1 ? new int[0] : new[] { 0, 1 }, new BufferScalarLocation[0], null, new StereoRowMapping[0],
                forwardEye: stereo, stereoInstancing: stereo);

        private static void RequireAdvancedUnlitPair(byte[] vertex, byte[] fragment, MonoToSpiAdvancedUnlitPlan vs, MonoToSpiAdvancedUnlitPlan ps)
        {
            Require(vs.Stage == 1 && ps.Stage == 0 && vs.Pass == ps.Pass && vs.Light == ps.Light
                && vs.LightProbe == ps.LightProbe && vs.Gradient == ps.Gradient, "Unqualified advanced unlit original selector link");
            RequireAdvancedUnlitProgram(vertex, vs); RequireAdvancedUnlitProgram(fragment, ps);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, AdvancedUnlitStage(vs, false), fragment, AdvancedUnlitStage(ps, false));
            Require(link.Success, "Advanced unlit actual original producer: " + string.Join("; ", link.Diagnostics));
        }

        private static void RequireAdvancedUnlitProgram(byte[] data, MonoToSpiAdvancedUnlitPlan plan)
        {
            var sections = ParseContainer(data); ValidateChecksum(data); bool vertex = plan.Stage == 1; int kind = AdvancedUnlitKind(plan);
            Require(sections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" }), "Unqualified advanced unlit original sections/features");
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); var expected = AdvancedUnlitBuffers(plan);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u)
                && shader.Instructions.Select(i => i.Opcode).SequenceEqual(AdvancedUnlitOpcodes(kind)), "Unqualified advanced unlit source model/opcode sequence");
            RequireValid(plan.Buffers.Count == expected.Length && plan.Buffers.Select(b => b.Register).SequenceEqual(Enumerable.Range(0, expected.Length)),
                "Advanced unlit requires its complete ordered source slots");
            foreach (var b in plan.Buffers) Require(b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks), "Unqualified advanced unlit source metadata lengths/masks");
            var signature = AdvancedUnlitSignatures(kind);
            for (int i = 0; i < 2; i++)
                Require(DecodeSignature(sections[i].Data).Select(s => string.Join("|", new object[] { s.Name, s.SemanticIndex, s.SystemValue,
                    s.ComponentType, s.Register, s.Mask, s.UsedMask })).SequenceEqual(signature[i]), "Unqualified advanced unlit complete source signature");
            int[] prefixes = vertex ? plan.FrameSlot == 3 ? new[] { 9, plan.LightProbe ? 46 : 11, 7, 21 }
                : new[] { expected[0].Rows, 7, 21 } : new[] { expected[0].Rows - 1, 5 };
            var reads = expected.Select(b => new int[b.Rows]).ToArray();
            var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
            Require(declarations.Length == prefixes.Length, "Unqualified advanced unlit source buffer declarations");
            for (int i = 0; i < declarations.Length; i++) Require((declarations[i].Words[0] & 0x800) == 0
                && declarations[i].Operands[0].Indices[0].Immediate == i && declarations[i].Operands[0].Indices[1].Immediate == prefixes[i],
                "Unqualified advanced unlit static declaration prefix");
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.All(o => o.Indices.All(index => index.Relative == null)), "Advanced unlit source indices must be static");
                if (instruction.Opcode == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "Advanced unlit requires its default sampler");
                if (IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    int slot = (int)operand.Indices[0].Immediate, row = (int)operand.Indices[1].Immediate;
                    RequireValid(slot < reads.Length && row < reads[slot].Length, "Advanced unlit source read leaves its complete buffer");
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified advanced unlit component selection");
                        int active = instruction.Opcode == Dp3 ? 7 : instruction.Opcode == 17 ? 15 : instruction.Operands[0].Components;
                        for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (operand.Components >> (2 * lane) & 3);
                    }
                    reads[slot][row] |= mask;
                }
            }
            Require(expected.All(b => reads[b.Register].SequenceEqual(b.ReadableMasks)), "Advanced unlit requires exact original component-read closure");
            uint temp = vertex ? plan.Pass == 1 ? plan.Light == "DIRECTIONAL" ? 2u : 3u
                : plan.LightProbe ? plan.VertexLights ? 6u : 4u : plan.VertexLights ? 5u : 2u : plan.Pass == 0 && plan.Gradient ? 3u : 2u;
            Require(shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] == temp, "Unqualified advanced unlit source temporaries");
            if (vertex) RequireAdvancedUnlitViewerProducer(shader, plan);
            else
            {
                var samples = shader.Instructions.Where(i => i.Opcode == 69).ToArray();
                Require(samples.Length == 2 && samples[0].Operands[2].Indices[0].Immediate == 1 && samples[0].Operands[3].Indices[0].Immediate == 1
                    && samples[1].Operands[2].Indices[0].Immediate == 0 && samples[1].Operands[3].Indices[0].Immediate == 0,
                    "Unqualified advanced unlit authored sample/sampler correspondence");
                var cameraReads = shader.Instructions.Where(i => i.Operands.Any(o => o.Kind == Cb
                    && o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 4)).ToArray();
                var cameraProducer = plan.Pass == 0
                    ? new uint[] { 150994944, 1048690, 0, 2148536902, 65, 3, 2130502, 1, 4 }
                    : new uint[] { 150994944, 1048802, 0, 2148538630, 65, 3, 2132230, 1, 4 };
                Require(cameraReads.Length == 1 && cameraReads[0].Words.SequenceEqual(cameraProducer),
                    "Unqualified advanced unlit exact camera-minus-world-position producer");
                if (plan.Pass == 1) Require(shader.Instructions.Any(i => i.Opcode == Mov && IsRegister(i.Operands[0], Output, 0)
                    && i.Operands[0].Components == 7 && i.Operands[1].Kind == Immediate32 && i.Operands[1].Literals.Length == 4
                    && i.Operands[1].Literals.All(word => word == 0)), "Advanced unlit must preserve original additive zero RGB output");
            }
        }

        private static void RequireAdvancedUnlitViewerProducer(Shader shader, MonoToSpiAdvancedUnlitPlan plan)
        {
            // Native selector variants use different live temporaries and scheduling. Prove each
            // complete measured producer, including normal/SH/light and unused coordinate math.
            var body = shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Opcode != Ret).ToArray();
            var expected = AdvancedUnlitVertexMath(AdvancedUnlitKind(plan));
            Require(body.Length == expected.Length && body.Select((instruction, i) => instruction.Words.SequenceEqual(expected[i])).All(equal => equal),
                "Unqualified advanced unlit complete original vertex producer math");
        }

        private static StageConversionResult RewriteAdvancedUnlitCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var lastBuffer = shader.Instructions.Last(i => i.Opcode == DclCb); var declaration = lastBuffer.Words.ToArray();
            declaration[0] |= 0x800; declaration[lastBuffer.Operands[0].Indices[0].WordOffset] = 2;
            declaration[lastBuffer.Operands[0].Indices[1].WordOffset] = 66; var output = new List<Instruction>();
            foreach (var instruction in shader.Instructions)
            {
                var words = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 1 && operand.Indices[1].Immediate == 4)
                    {
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[0].WordOffset - operand.Start] = 2; address[operand.Indices[1].WordOffset - operand.Start] = 64;
                        address.AddRange(Register(Temp, temporary, false)); words.AddRange(address); edited = true;
                    }
                    else words.AddRange(operand.Words);
                }
                words.AddRange(instruction.Suffix); if (edited) words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                output.Add(edited ? DecodeOwnedInstruction(words.ToArray()) : instruction);
                if (instruction == lastBuffer) output.Add(DecodeOwnedInstruction(declaration));
            }
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            converted.Report.InsertedInstructionCount++; converted.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
            converted.Report.UnchangedOriginalInstructionCount = originalCount - changed.Count;
            return new StageConversionResult(bytes, converted.Report, new string[0]);
        }

        private static int[] AdvancedUnlitOpcodes(int kind)
        {
            switch (kind)
            {
                case 0: return new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 0, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 54, 54, 62 };
                case 1: return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 0, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 54, 56, 50, 56, 17, 17, 17, 50, 54, 17, 17, 17, 0, 52, 47, 56, 25, 50, 52, 54, 62 };
                case 3: return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 0, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 54, 54, 0, 56, 56, 0, 0, 50, 50, 50, 50, 52, 68, 50, 14, 56, 52, 56, 56, 50, 50, 50, 54, 62 };
                case 5: return new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 101, 104, 56, 50, 50, 0, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 54, 54, 56, 50, 56, 17, 17, 17, 50, 54, 17, 17, 17, 0, 52, 47, 56, 25, 50, 52, 0, 56, 56, 0, 0, 50, 50, 50, 50, 52, 68, 50, 14, 56, 52, 56, 56, 50, 50, 50, 0, 54, 62 };
                case 8: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 0, 1, 50, 69, 56, 56, 56, 56, 62 };
                case 9: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 1, 0, 50, 69, 56, 56, 56, 56, 62 };
                case 12: return new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 50, 50, 56, 50, 50, 50, 62 };
                case 13: return new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 56, 50, 50, 0, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 62 };
                case 15: return new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 50, 50, 56, 50, 50, 50, 62 };
                case 19: return new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 50, 50, 56, 50, 50, 50, 50, 16, 16, 16, 16, 68, 56, 62 };
                case 22: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 0, 1, 50, 69, 56, 56, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 54, 62 };
                case 23: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 0, 1, 50, 69, 56, 56, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 54, 62 };
                case 25: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 0, 1, 50, 69, 56, 56, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 54, 62 };
                case 29: return new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 56, 56, 29, 26, 55, 56, 57, 55, 50, 69, 29, 1, 0, 50, 29, 0, 1, 50, 69, 56, 56, 0, 16, 68, 56, 16, 0, 47, 56, 25, 50, 56, 54, 62 };
                default: throw new UnsupportedProgramException("Unqualified advanced unlit source kind");
            }
        }

        private static string[][] AdvancedUnlitSignatures(int kind)
        {
            switch (kind)
            {
                case 0: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|7|8", "TEXCOORD|6|0|3|5|15|0" } };
                case 1: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|7|8", "TEXCOORD|6|0|3|5|15|0" } };
                case 3: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|7|8", "TEXCOORD|6|0|3|5|15|0" } };
                case 5: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|7|8", "TEXCOORD|6|0|3|5|15|0" } };
                case 8: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7", "TEXCOORD|3|0|3|4|7|0", "TEXCOORD|6|0|3|5|15|0" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                case 9: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7", "TEXCOORD|3|0|3|4|7|0", "TEXCOORD|6|0|3|5|15|0" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                case 12: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|7|8" } };
                case 13: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8" } };
                case 15: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8", "TEXCOORD|3|0|3|4|15|0" } };
                case 19: return new[] { new[] { "POSITION|0|0|3|0|15|15", "TANGENT|0|0|3|1|15|0", "NORMAL|0|0|3|2|7|7", "TEXCOORD|0|0|3|3|15|3", "TEXCOORD|1|0|3|4|15|0", "TEXCOORD|2|0|3|5|15|0", "TEXCOORD|3|0|3|6|15|0", "COLOR|0|0|3|7|15|0" }, new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|12", "TEXCOORD|3|0|3|1|12|3", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|7|8" } };
                case 22: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7", "TEXCOORD|3|0|3|4|7|0" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                case 23: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                case 25: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7", "TEXCOORD|3|0|3|4|15|0" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                case 29: return new[] { new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|3|3", "TEXCOORD|3|0|3|1|12|0", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|7|7" }, new[] { "SV_Target|0|0|3|0|15|0" } };
                default: throw new UnsupportedProgramException("Unqualified advanced unlit source signature kind");
            }
        }

        private static uint[][] AdvancedUnlitVertexMath(int kind)
        {
            switch (kind)
            {
                case 0: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048818u, 0u, 1049942u, 1u, 2133574u, 2u, 18u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 0u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 8u, 2132710u, 0u, 8u }, new uint[] { 134217744u, 1048594u, 0u, 1053254u, 2u, 2130502u, 1u, 4u }, new uint[] { 134217744u, 1048610u, 0u, 1053254u, 2u, 2130502u, 1u, 5u }, new uint[] { 134217744u, 1048642u, 0u, 1053254u, 2u, 2130502u, 1u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 0u, 1049158u, 0u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1056882u, 2u, 1052662u, 0u, 1049158u, 0u }, new uint[] { 134217782u, 1056882u, 4u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 134217782u, 1057010u, 5u, 16386u, 0u, 0u, 0u, 0u } };
                case 1: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 2u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 2u, 3u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 2u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048818u, 0u, 1049942u, 1u, 2133574u, 3u, 18u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 3u, 17u, 1048582u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 3u, 19u, 1051302u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 3u, 20u, 1052662u, 1u, 1052230u, 0u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 8u, 2132710u, 0u, 8u }, new uint[] { 134217744u, 1048594u, 0u, 1053254u, 2u, 2130502u, 2u, 4u }, new uint[] { 134217744u, 1048610u, 0u, 1053254u, 2u, 2130502u, 2u, 5u }, new uint[] { 134217744u, 1048642u, 0u, 1053254u, 2u, 2130502u, 2u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 0u, 1049158u, 0u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1048690u, 0u, 1052662u, 0u, 1049158u, 0u }, new uint[] { 83886134u, 1056882u, 2u, 1049158u, 0u }, new uint[] { 117440568u, 1048594u, 1u, 1048602u, 0u, 1048602u, 0u }, new uint[] { 167772210u, 1048594u, 1u, 1048586u, 0u, 1048586u, 0u, 2148532234u, 65u, 1u }, new uint[] { 117440568u, 1048818u, 2u, 1049238u, 0u, 1051206u, 0u }, new uint[] { 134217745u, 1048594u, 3u, 2133574u, 1u, 42u, 1052230u, 2u }, new uint[] { 134217745u, 1048610u, 3u, 2133574u, 1u, 43u, 1052230u, 2u }, new uint[] { 134217745u, 1048642u, 3u, 2133574u, 1u, 44u, 1052230u, 2u }, new uint[] { 167772210u, 1048690u, 1u, 2130502u, 1u, 45u, 1048582u, 1u, 1049158u, 3u }, new uint[] { 83886134u, 1048706u, 0u, 16385u, 1065353216u }, new uint[] { 134217745u, 1048594u, 2u, 2133574u, 1u, 39u, 1052230u, 0u }, new uint[] { 134217745u, 1048610u, 2u, 2133574u, 1u, 40u, 1052230u, 0u }, new uint[] { 134217745u, 1048642u, 2u, 2133574u, 1u, 41u, 1052230u, 0u }, new uint[] { 117440512u, 1048690u, 0u, 1049158u, 1u, 1049158u, 2u }, new uint[] { 167772212u, 1048690u, 0u, 1049158u, 0u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 83886127u, 1048690u, 0u, 1049158u, 0u }, new uint[] { 167772216u, 1048690u, 0u, 1049158u, 0u, 16386u, 1054168405u, 1054168405u, 1054168405u, 0u }, new uint[] { 83886105u, 1048690u, 0u, 1049158u, 0u }, new uint[] { 251658290u, 1048690u, 0u, 1049158u, 0u, 16386u, 1065814589u, 1065814589u, 1065814589u, 0u, 16386u, 3177269166u, 3177269166u, 3177269166u, 0u }, new uint[] { 167772212u, 1056882u, 4u, 1049158u, 0u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 134217782u, 1057010u, 5u, 16386u, 0u, 0u, 0u, 0u } };
                case 3: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 2u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 2u, 3u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 2u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048818u, 2u, 1049942u, 1u, 2133574u, 3u, 18u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 3u, 17u, 1048582u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 3u, 19u, 1051302u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 3u, 20u, 1052662u, 1u, 1052230u, 2u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 8u, 2132710u, 0u, 8u }, new uint[] { 134217744u, 1048594u, 1u, 1053254u, 2u, 2130502u, 2u, 4u }, new uint[] { 134217744u, 1048610u, 1u, 1053254u, 2u, 2130502u, 2u, 5u }, new uint[] { 134217744u, 1048642u, 1u, 1053254u, 2u, 2130502u, 2u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 1u, 1049158u, 1u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1048690u, 1u, 1052662u, 0u, 1049158u, 1u }, new uint[] { 83886134u, 1056882u, 2u, 1049158u, 1u }, new uint[] { 83886134u, 1056882u, 3u, 1049158u, 0u }, new uint[] { 150994944u, 1048818u, 2u, 2148533590u, 65u, 0u, 2133574u, 1u, 4u }, new uint[] { 117440568u, 1048818u, 3u, 1049942u, 1u, 1052230u, 2u }, new uint[] { 117440568u, 1048818u, 2u, 1052230u, 2u, 1052230u, 2u }, new uint[] { 150994944u, 1048818u, 4u, 2148532230u, 65u, 0u, 2133574u, 1u, 3u }, new uint[] { 150994944u, 1048818u, 0u, 2148534950u, 65u, 0u, 2133574u, 1u, 5u }, new uint[] { 150994994u, 1048818u, 3u, 1052230u, 4u, 1048582u, 1u, 1052230u, 3u }, new uint[] { 150994994u, 1048818u, 1u, 1052230u, 0u, 1051302u, 1u, 1052230u, 3u }, new uint[] { 150994994u, 1048818u, 2u, 1052230u, 4u, 1052230u, 4u, 1052230u, 2u }, new uint[] { 150994994u, 1048818u, 0u, 1052230u, 0u, 1052230u, 0u, 1052230u, 2u }, new uint[] { 167772212u, 1048818u, 0u, 1052230u, 0u, 16386u, 897988541u, 897988541u, 897988541u, 897988541u }, new uint[] { 83886148u, 1048818u, 2u, 1052230u, 0u }, new uint[] { 218103858u, 1048818u, 0u, 1052230u, 0u, 2133574u, 1u, 6u, 16386u, 1065353216u, 1065353216u, 1065353216u, 1065353216u }, new uint[] { 167772174u, 1048818u, 0u, 16386u, 1065353216u, 1065353216u, 1065353216u, 1065353216u, 1052230u, 0u }, new uint[] { 117440568u, 1048818u, 1u, 1052230u, 1u, 1052230u, 2u }, new uint[] { 167772212u, 1048818u, 1u, 1052230u, 1u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 117440568u, 1048818u, 0u, 1052230u, 0u, 1052230u, 1u }, new uint[] { 134217784u, 1048690u, 1u, 1049942u, 0u, 2130502u, 1u, 8u }, new uint[] { 167772210u, 1048690u, 1u, 2130502u, 1u, 7u, 1048582u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 1u, 9u, 1051302u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1056882u, 4u, 2130502u, 1u, 10u, 1052662u, 0u, 1049158u, 0u }, new uint[] { 134217782u, 1057010u, 5u, 16386u, 0u, 0u, 0u, 0u } };
                case 5: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 2u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 2u, 3u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 2u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048818u, 2u, 1049942u, 1u, 2133574u, 3u, 18u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 3u, 17u, 1048582u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 3u, 19u, 1051302u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 3u, 20u, 1052662u, 1u, 1052230u, 2u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 8u, 2132710u, 0u, 8u }, new uint[] { 134217744u, 1048594u, 1u, 1053254u, 2u, 2130502u, 2u, 4u }, new uint[] { 134217744u, 1048610u, 1u, 1053254u, 2u, 2130502u, 2u, 5u }, new uint[] { 134217744u, 1048642u, 1u, 1053254u, 2u, 2130502u, 2u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 1u, 1049158u, 1u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1048690u, 1u, 1052662u, 0u, 1049158u, 1u }, new uint[] { 83886134u, 1056882u, 2u, 1049158u, 1u }, new uint[] { 83886134u, 1056882u, 3u, 1049158u, 0u }, new uint[] { 117440568u, 1048706u, 0u, 1048602u, 1u, 1048602u, 1u }, new uint[] { 167772210u, 1048706u, 0u, 1048586u, 1u, 1048586u, 1u, 2148532282u, 65u, 0u }, new uint[] { 117440568u, 1048818u, 2u, 1049238u, 1u, 1051206u, 1u }, new uint[] { 134217745u, 1048594u, 3u, 2133574u, 1u, 42u, 1052230u, 2u }, new uint[] { 134217745u, 1048610u, 3u, 2133574u, 1u, 43u, 1052230u, 2u }, new uint[] { 134217745u, 1048642u, 3u, 2133574u, 1u, 44u, 1052230u, 2u }, new uint[] { 167772210u, 1048690u, 2u, 2130502u, 1u, 45u, 1052662u, 0u, 1049158u, 3u }, new uint[] { 83886134u, 1048706u, 1u, 16385u, 1065353216u }, new uint[] { 134217745u, 1048594u, 3u, 2133574u, 1u, 39u, 1052230u, 1u }, new uint[] { 134217745u, 1048610u, 3u, 2133574u, 1u, 40u, 1052230u, 1u }, new uint[] { 134217745u, 1048642u, 3u, 2133574u, 1u, 41u, 1052230u, 1u }, new uint[] { 117440512u, 1048690u, 2u, 1049158u, 2u, 1049158u, 3u }, new uint[] { 167772212u, 1048690u, 2u, 1049158u, 2u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 83886127u, 1048690u, 2u, 1049158u, 2u }, new uint[] { 167772216u, 1048690u, 2u, 1049158u, 2u, 16386u, 1054168405u, 1054168405u, 1054168405u, 0u }, new uint[] { 83886105u, 1048690u, 2u, 1049158u, 2u }, new uint[] { 251658290u, 1048690u, 2u, 1049158u, 2u, 16386u, 1065814589u, 1065814589u, 1065814589u, 0u, 16386u, 3177269166u, 3177269166u, 3177269166u, 0u }, new uint[] { 167772212u, 1048690u, 2u, 1049158u, 2u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 150994944u, 1048818u, 3u, 2148533590u, 65u, 0u, 2133574u, 1u, 4u }, new uint[] { 117440568u, 1048818u, 4u, 1049942u, 1u, 1052230u, 3u }, new uint[] { 117440568u, 1048818u, 3u, 1052230u, 3u, 1052230u, 3u }, new uint[] { 150994944u, 1048818u, 5u, 2148532230u, 65u, 0u, 2133574u, 1u, 3u }, new uint[] { 150994944u, 1048818u, 0u, 2148534950u, 65u, 0u, 2133574u, 1u, 5u }, new uint[] { 150994994u, 1048818u, 4u, 1052230u, 5u, 1048582u, 1u, 1052230u, 4u }, new uint[] { 150994994u, 1048818u, 1u, 1052230u, 0u, 1051302u, 1u, 1052230u, 4u }, new uint[] { 150994994u, 1048818u, 3u, 1052230u, 5u, 1052230u, 5u, 1052230u, 3u }, new uint[] { 150994994u, 1048818u, 0u, 1052230u, 0u, 1052230u, 0u, 1052230u, 3u }, new uint[] { 167772212u, 1048818u, 0u, 1052230u, 0u, 16386u, 897988541u, 897988541u, 897988541u, 897988541u }, new uint[] { 83886148u, 1048818u, 3u, 1052230u, 0u }, new uint[] { 218103858u, 1048818u, 0u, 1052230u, 0u, 2133574u, 1u, 6u, 16386u, 1065353216u, 1065353216u, 1065353216u, 1065353216u }, new uint[] { 167772174u, 1048818u, 0u, 16386u, 1065353216u, 1065353216u, 1065353216u, 1065353216u, 1052230u, 0u }, new uint[] { 117440568u, 1048818u, 1u, 1052230u, 1u, 1052230u, 3u }, new uint[] { 167772212u, 1048818u, 1u, 1052230u, 1u, 16386u, 0u, 0u, 0u, 0u }, new uint[] { 117440568u, 1048818u, 0u, 1052230u, 0u, 1052230u, 1u }, new uint[] { 134217784u, 1048690u, 1u, 1049942u, 0u, 2130502u, 1u, 8u }, new uint[] { 167772210u, 1048690u, 1u, 2130502u, 1u, 7u, 1048582u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 1u, 9u, 1051302u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 1u, 10u, 1052662u, 0u, 1049158u, 0u }, new uint[] { 117440512u, 1056882u, 4u, 1049158u, 0u, 1049158u, 2u }, new uint[] { 134217782u, 1057010u, 5u, 16386u, 0u, 0u, 0u, 0u } };
                case 12: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u }, new uint[] { 134217784u, 1048818u, 2u, 1049942u, 1u, 2133574u, 2u, 18u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 2u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 12u, 2132710u, 0u, 12u }, new uint[] { 134217744u, 1048594u, 1u, 1053254u, 2u, 2130502u, 1u, 4u }, new uint[] { 134217744u, 1048610u, 1u, 1053254u, 2u, 2130502u, 1u, 5u }, new uint[] { 134217744u, 1048642u, 1u, 1053254u, 2u, 2130502u, 1u, 6u }, new uint[] { 117440528u, 1048706u, 1u, 1049158u, 1u, 1049158u, 1u }, new uint[] { 83886148u, 1048706u, 1u, 1048634u, 1u }, new uint[] { 117440568u, 1056882u, 2u, 1052662u, 1u, 1049158u, 1u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 3u, 1056758u, 0u, 1052230u, 0u }, new uint[] { 134217784u, 1048690u, 1u, 1049942u, 0u, 2130502u, 0u, 5u }, new uint[] { 167772210u, 1048690u, 1u, 2130502u, 0u, 4u, 1048582u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1048690u, 0u, 2130502u, 0u, 6u, 1051302u, 0u, 1049158u, 1u }, new uint[] { 167772210u, 1056882u, 4u, 2130502u, 0u, 7u, 1052662u, 0u, 1049158u, 0u } };
                case 13: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048818u, 0u, 1049942u, 1u, 2133574u, 2u, 18u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 0u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 0u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 8u, 2132710u, 0u, 8u }, new uint[] { 134217744u, 1048594u, 0u, 1053254u, 2u, 2130502u, 1u, 4u }, new uint[] { 134217744u, 1048610u, 0u, 1053254u, 2u, 2130502u, 1u, 5u }, new uint[] { 134217744u, 1048642u, 0u, 1053254u, 2u, 2130502u, 1u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 0u, 1049158u, 0u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1056882u, 2u, 1052662u, 0u, 1049158u, 0u } };
                case 15: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u }, new uint[] { 134217784u, 1048818u, 2u, 1049942u, 1u, 2133574u, 2u, 18u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 2u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 12u, 2132710u, 0u, 12u }, new uint[] { 134217744u, 1048594u, 1u, 1053254u, 2u, 2130502u, 1u, 4u }, new uint[] { 134217744u, 1048610u, 1u, 1053254u, 2u, 2130502u, 1u, 5u }, new uint[] { 134217744u, 1048642u, 1u, 1053254u, 2u, 2130502u, 1u, 6u }, new uint[] { 117440528u, 1048706u, 1u, 1049158u, 1u, 1049158u, 1u }, new uint[] { 83886148u, 1048706u, 1u, 1048634u, 1u }, new uint[] { 117440568u, 1056882u, 2u, 1052662u, 1u, 1049158u, 1u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 3u, 1056758u, 0u, 1052230u, 0u }, new uint[] { 134217784u, 1048818u, 1u, 1049942u, 0u, 2133574u, 0u, 5u }, new uint[] { 167772210u, 1048818u, 1u, 2133574u, 0u, 4u, 1048582u, 0u, 1052230u, 1u }, new uint[] { 167772210u, 1048818u, 1u, 2133574u, 0u, 6u, 1051302u, 0u, 1052230u, 1u }, new uint[] { 167772210u, 1057010u, 4u, 2133574u, 0u, 7u, 1052662u, 0u, 1052230u, 1u } };
                case 19: return new[] { new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u }, new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u }, new uint[] { 134217784u, 1048818u, 2u, 1049942u, 1u, 2133574u, 2u, 18u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 2u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1057010u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 2u }, new uint[] { 167772210u, 1048818u, 1u, 2133574u, 1u, 3u, 1056758u, 0u, 1052230u, 0u }, new uint[] { 167772210u, 1056882u, 3u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u }, new uint[] { 134217784u, 1048626u, 0u, 1049942u, 1u, 2129990u, 0u, 5u }, new uint[] { 167772210u, 1048626u, 0u, 2129990u, 0u, 4u, 1048582u, 1u, 1048646u, 0u }, new uint[] { 167772210u, 1048626u, 0u, 2129990u, 0u, 6u, 1051302u, 1u, 1048646u, 0u }, new uint[] { 167772210u, 1056962u, 1u, 2130950u, 0u, 7u, 1052662u, 1u, 1049606u, 0u }, new uint[] { 184549426u, 1056818u, 1u, 1052742u, 3u, 2129990u, 0u, 12u, 2132710u, 0u, 12u }, new uint[] { 134217744u, 1048594u, 0u, 1053254u, 2u, 2130502u, 1u, 4u }, new uint[] { 134217744u, 1048610u, 0u, 1053254u, 2u, 2130502u, 1u, 5u }, new uint[] { 134217744u, 1048642u, 0u, 1053254u, 2u, 2130502u, 1u, 6u }, new uint[] { 117440528u, 1048706u, 0u, 1049158u, 0u, 1049158u, 0u }, new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u }, new uint[] { 117440568u, 1056882u, 2u, 1052662u, 0u, 1049158u, 0u } };
                default: throw new UnsupportedProgramException("Unqualified advanced unlit vertex producer kind");
            }
        }
    }
}
