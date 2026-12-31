using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Validates the closed original MONO particle programs, complete observed reads and actual stage producers.</summary>
        /// <param name="vertexProgram">Original complete vertex DXBC; copied.</param>
        /// <param name="fragmentProgram">Original paired fragment DXBC; copied.</param>
        /// <param name="plan">Immutable source metadata and original pass features.</param>
        /// <returns>Typed validation evidence without changed programs or native admission.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateMonoProceduralParticle(byte[] vertexProgram, byte[] fragmentProgram, MonoProceduralParticleVertexPlan plan)
        {
            if (vertexProgram == null) throw new ArgumentNullException(nameof(vertexProgram));
            if (fragmentProgram == null) throw new ArgumentNullException(nameof(fragmentProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                RequireMonoParticleSource((byte[])vertexProgram.Clone(), true, plan);
                RequireMonoParticleSource((byte[])fragmentProgram.Clone(), false, plan);
                return D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertexProgram, plan.Vertex, fragmentProgram, plan.Fragment);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Converts a qualified MONO particle vertex while preserving its original paired fragment contract.</summary>
        /// <remarks>ForwardBase gains input parity/layer and original VP/V addresses in native1056. Procedural input
        /// uses logical input&gt;&gt;1 in fresh y; matrix stride uses distinct fresh z and eye remains x. Original base IADD,
        /// structured56-byte reads, transform/inverse/packed-color/flipbook/projection arithmetic remain intact.
        /// ShadowCaster stays compatibility MONO with the original light/face/slice VP and entry instance IDs.
        /// Native SRV/base/capture/shadow/view draw producers, exact values, paired dispatch and admission are not supplied.</remarks>
        /// <param name="vertexProgram">Original complete vertex DXBC; copied.</param>
        /// <param name="fragmentProgram">Original paired fragment DXBC; copied.</param>
        /// <param name="plan">Immutable original metadata and selector contract.</param>
        /// <returns>Caller-owned converted bytes/report or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static StageConversionResult ConvertMonoProceduralParticle(byte[] vertexProgram, byte[] fragmentProgram, MonoProceduralParticleVertexPlan plan)
        {
            if (vertexProgram == null) throw new ArgumentNullException(nameof(vertexProgram));
            if (fragmentProgram == null) throw new ArgumentNullException(nameof(fragmentProgram));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var source = (byte[])vertexProgram.Clone(); var pixel = (byte[])fragmentProgram.Clone();
            var validation = ValidateMonoProceduralParticle(source, pixel, plan);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            try
            {
                var original = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(source)).Data);
                var particle = plan.Vertex.ProceduralParticle;
                var convertedPlan = plan.ShadowCaster ? plan.Vertex : new ProgramRetargetingPlan(1, plan.Vertex.Buffers,
                    plan.Vertex.Textures, plan.Vertex.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0],
                    false, true, null, new SignedScalarInputRange[0], null, null, particle == null ? null
                        : new OriginalProceduralParticleInstancingPlan(particle.BaseBufferRegister, false, plan.AlphaBlend, true));
                var result = D3D11ProgramRetargeter.Convert(source, convertedPlan);
                if (!result.Success || plan.ShadowCaster) return result;
                var changed = new HashSet<int>(result.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in original.Instructions.Where(i => i.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == plan.FrameRegister)))
                    changed.Add(instruction.Offset);
                result = RewriteMonoParticleMatrices(result, plan, original.Instructions.Length, changed);
                var valid = D3D11ProgramValidator.Validate(result.Program);
                if (!valid.Success) return new StageConversionResult(null, null, valid.Diagnostics.ToArray(), valid.RejectionKind);
                valid = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
                if (!valid.Success) return new StageConversionResult(null, null, valid.Diagnostics.ToArray(), valid.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(result.Program)).Data);
                RequireValid(final.Instructions.Length == result.Report.OriginalInstructionCount + result.Report.InsertedInstructionCount
                    && result.Report.UnchangedOriginalInstructionCount + result.Report.ChangedOriginalInstructionOffsets.Count == result.Report.OriginalInstructionCount,
                    "MONO particle final instruction evidence differs from final DXBC");
                return result;
            }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static Dictionary<Tuple<uint, uint>, int> MonoParticleReads(bool vertex, MonoProceduralParticleVertexPlan plan)
        {
            var reads = new Dictionary<Tuple<uint, uint>, int>(); bool proc = plan.Vertex.ProceduralParticle != null;
            void R(int slot, int row, int mask) => reads.Add(Tuple.Create((uint)slot, (uint)row), mask);
            if (!vertex) { if (!plan.ShadowCaster) R(0, proc ? 7 : 5, plan.AlphaBlend ? 15 : 7); return reads; }
            int at = 0;
            if (plan.ShadowCaster)
            {
                if (plan.AlphaBlend) { if (proc) R(at, 2, 15); R(at++, proc ? 4 : 2, 15); }
                R(at++, 0, 15); R(at++, 5, plan.CubeShadow ? 6 : 7);
                if (!proc) { for (int row = 0; row < 4; row++) R(at, row, 15); for (int row = 4; row < 7; row++) R(at, row, 7); at++; }
            }
            else
            {
                R(at, 4, 15); if (proc) { R(at, 5, 1); R(at, 6, 15); } at++;
                if (plan.SoftParticles) R(at++, 5, 1);
                if (!proc) { for (int row = 0; row < 4; row++) R(at, row, 15); at++; }
            }
            RequireValid(at == plan.FrameRegister, "MONO particle frame slot differs from complete original group order");
            for (int row = 17; row < 21; row++) R(at, row, 15);
            if (plan.SoftParticles) for (int row = 9; row < 13; row++) R(at, row, 4);
            at++; if (proc) R(at++, 0, 1);
            RequireValid(at == plan.Vertex.Buffers.Count, "MONO particle complete original group count differs");
            return reads;
        }

        private static void RequireMonoParticleSource(byte[] bytes, bool vertex, MonoProceduralParticleVertexPlan plan)
        {
            var sourcePlan = vertex ? plan.Vertex : plan.Fragment;
            bool proc = plan.Vertex.ProceduralParticle != null;
            var sections = ParseContainer(bytes); ValidateChecksum(bytes);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == (uint)((vertex ? 0x10000 : 0) | (proc ? 0x50 : 0x40)), "Unqualified MONO particle original model");
            var particle = plan.Vertex.ProceduralParticle;
            Require(particle == null || !particle.PairedStereo && particle.ShadowCaster == plan.ShadowCaster && particle.AlphaBlend == plan.AlphaBlend,
                "Unqualified MONO particle original structured dispatch");
            Require(sourcePlan.EyeLocations.Count == 0 && !sourcePlan.StereoBuffer.HasValue && sourcePlan.StereoRows.Count == 0
                && sourcePlan.ObjectInstancing == null && sourcePlan.InstanceStage == null && sourcePlan.PerEyeScalarTail == null
                && sourcePlan.SignedScalarInputRanges.Count == 0 && !sourcePlan.ForwardEye && !sourcePlan.StereoInstancing,
                "MONO particle source plan contains unqualified adaptation");
            int key = (vertex ? 32 : 0) | (plan.ShadowCaster ? 16 : 0) | (proc ? 2 : 0) | (plan.AlphaBlend ? 4 : 0)
                | (plan.CubeShadow || plan.SoftParticles ? 8 : 0) | (!vertex && !plan.ShadowCaster && plan.ColorOverlay ? 64 : 0);
            Require(MonoParticleOperations.TryGetValue(key, out var operations), "Unqualified MONO particle selector combination");
            var expectedCounts = Enumerable.Range(0, operations.Length / 2).ToDictionary(i => operations[2 * i], i => operations[2 * i + 1]);
            Require(shader.Instructions.GroupBy(i => i.Opcode).Count() == expectedCounts.Count
                && shader.Instructions.GroupBy(i => i.Opcode).All(g => expectedCounts.TryGetValue(g.Key, out int count) && g.Count() == count)
                && shader.Instructions.Last().Opcode == Ret, "Unqualified MONO particle original arithmetic/declaration cohort");
            uint temps = vertex ? plan.ShadowCaster ? proc ? 7u : 3u : proc ? 6u : 2u
                : plan.ShadowCaster && !plan.AlphaBlend ? 0u : !plan.ShadowCaster && plan.ColorOverlay ? 3u : 1u;
            Require(shader.Instructions.Where(i => i.Opcode == DclTemps).Select(i => i.Suffix[0]).SequenceEqual(temps == 0 ? new uint[0] : new[] { temps }),
                "Unqualified MONO particle original temporary declaration");
            RequireMonoParticleSignatures(sections, vertex, proc, plan);
            var expected = MonoParticleReads(vertex, plan); var reads = new Dictionary<Tuple<uint, uint>, int>();
            var declared = new HashSet<uint>();
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb)
                {
                    var operand = instruction.Operands[0]; uint slot = operand.Indices[0].Immediate;
                    uint prefix = expected.Keys.Where(k => k.Item1 == slot).Select(k => k.Item2 + 1).DefaultIfEmpty(0u).Max();
                    Require((instruction.Words[0] & 0x800) == 0 && declared.Add(slot) && prefix == operand.Indices[1].Immediate,
                        "Unqualified MONO particle original static buffer declaration");
                }
                if (instruction.Opcode == 90) Require((instruction.Words[0] & 0x00fff800) == 0, "MONO particles require original default sampler declarations");
                if (instruction.Opcode == 13) Require((instruction.Words[0] & (1u << 18)) != 0, "MONO particle source discard must retain NZ");
                if (IsDeclaration(instruction.Opcode) || instruction.Opcode == Ret) continue;
                for (int index = 0; index < instruction.Operands.Length; index++)
                {
                    var operand = instruction.Operands[index]; Require(operand.Indices.All(i => i.Relative == null), "MONO particle original indices must remain static");
                    if (operand.Kind != Cb) continue;
                    var keyRead = Tuple.Create(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
                    int mask = MonoParticleReadMask(instruction, index);
                    reads.TryGetValue(keyRead, out int before); reads[keyRead] = before | mask;
                }
            }
            Require(declared.SetEquals(sourcePlan.Buffers.Select(b => (uint)b.Register)) && expected.Count == reads.Count
                && expected.All(p => reads.TryGetValue(p.Key, out int value) && value == p.Value),
                "MONO particles require complete original material/native/bias/VP/V/projection/base read closure");
            if (!vertex && plan.ShadowCaster)
            {
                var outputs = shader.Instructions.Where(i => i.Opcode == Mov && i.Operands[0].Kind == Output).ToArray();
                Require(outputs.Length == 1 && outputs[0].Operands[1].Kind == Immediate32 && outputs[0].Operands[1].Literals.All(v => v == 0),
                    "MONO particle ShadowCaster must preserve original zero color output");
            }
        }

        private static void RequireMonoParticleSignatures(Section[] sections, bool vertex, bool proc, MonoProceduralParticleVertexPlan plan)
        {
            var input = new List<Tuple<string, int, uint, uint, int, int>>();
            var output = new List<Tuple<string, int, uint, uint, int, int>>();
            void I(string name, int semantic, uint system, uint type, int mask, int used) => input.Add(Tuple.Create(name, semantic, system, type, mask, used));
            void O(string name, int semantic, uint system, int mask, int unused) => output.Add(Tuple.Create(name, semantic, system, 3u, mask, unused));
            if (vertex)
            {
                I("POSITION", 0, 0, 3, 15, plan.ShadowCaster ? 15 : 7); I("NORMAL", 0, 0, 3, 7, plan.ShadowCaster ? 7 : 0);
                I("COLOR", 0, 0, 3, 15, !plan.ShadowCaster || plan.AlphaBlend ? 15 : 0); I("TEXCOORD", 0, 0, 3, 3, !plan.ShadowCaster || plan.AlphaBlend ? 3 : 0);
                if (proc) I("SV_InstanceID", 0, 8, 1, 1, 1);
                if (plan.ShadowCaster && plan.AlphaBlend) { O("TEXCOORD", 1, 0, 3, 12); O("TEXCOORD", 3, 0, 15, 0); }
                O("SV_POSITION", 0, 1, 15, 0);
                if (!plan.ShadowCaster) { O("COLOR", 0, 0, 15, 0); O("TEXCOORD", 1, 0, 3, 12); if (plan.SoftParticles) O("TEXCOORD", 3, 0, 15, 0); }
            }
            else
            {
                if (plan.ShadowCaster && plan.AlphaBlend)
                { I("TEXCOORD", 1, 0, 3, 3, 3); I("TEXCOORD", 3, 0, 3, 15, 8); if (proc) I("SV_POSITION", 0, 1, 3, 15, 3); }
                else if (!plan.ShadowCaster)
                { I("SV_POSITION", 0, 1, 3, 15, 0); I("COLOR", 0, 0, 3, 15, plan.AlphaBlend ? 15 : 7); I("TEXCOORD", 1, 0, 3, 3, 3); if (plan.SoftParticles) I("TEXCOORD", 3, 0, 3, 15, 0); }
                O("SV_Target", 0, 0, 15, 0);
            }
            void Check(string tag, List<Tuple<string, int, uint, uint, int, int>> expected)
            {
                var actual = DecodeSignature(sections.Single(x => x.Tag == tag).Data);
                Require(actual.Length == expected.Count && actual.Select((row, index) =>
                {
                    var e = expected[index]; return row.Name.Equals(e.Item1, StringComparison.OrdinalIgnoreCase) && row.SemanticIndex == e.Item2
                        && row.SystemValue == e.Item3 && row.ComponentType == e.Item4 && row.Register == index && row.Mask == e.Item5 && row.UsedMask == e.Item6;
                }).All(value => value), "Unqualified MONO particle original " + tag + " signature");
            }
            Check("ISGN", input); Check("OSGN", output);
        }

        private static int MonoParticleReadMask(Instruction instruction, int index)
        {
            var operand = instruction.Operands[index]; if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Unqualified MONO particle original source swizzle");
            int active = instruction.Opcode == 15 ? 3 : instruction.Opcode == 16 ? 7 : instruction.Opcode == 17 ? 15 : instruction.Operands[0].Components;
            int mask = 0; for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (operand.Components >> (2 * lane) & 3);
            return mask;
        }

        private static StageConversionResult RewriteMonoParticleMatrices(StageConversionResult converted, MonoProceduralParticleVertexPlan plan,
            int originalInstructionCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var rewritten = new List<Instruction>(); bool inserted = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == plan.FrameRegister)
                {
                    var words = instruction.Words.ToArray(); words[0] |= 0x800;
                    words[instruction.Operands[0].Indices[1].WordOffset] = 66; rewritten.Add(DecodeOwnedInstruction(words)); continue;
                }
                var replacements = new Dictionary<int, uint[]>();
                if (!IsDeclaration(instruction.Opcode)) foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb && o.Indices[0].Immediate == plan.FrameRegister))
                {
                    var words = operand.Words.ToList(); uint row = operand.Indices[1].Immediate;
                    Require(row >= 17 && row <= 20 || plan.SoftParticles && row >= 9 && row <= 12, "Unqualified MONO particle frame operand");
                    words[0] |= 3u << 25;
                    words[operand.Indices[1].WordOffset - operand.Start] = row >= 17 ? 32 + row - 17 : 16 + row - 9;
                    words.Add(0x10002a); words.Add(temporary); // z is distinct from logical-instance y.
                    replacements.Add(operand.Start, words.ToArray());
                }
                if (replacements.Count == 0) rewritten.Add(instruction);
                else
                {
                    var words = new List<uint> { instruction.Words[0] };
                    foreach (var operand in instruction.Operands) words.AddRange(replacements.TryGetValue(operand.Start, out var replacement) ? replacement : operand.Words);
                    words.AddRange(instruction.Suffix); words[0] = words[0] & 0x00ffffffu | (uint)words.Count << 24;
                    rewritten.Add(DecodeOwnedInstruction(words.ToArray()));
                }
                if (!inserted && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                {
                    Require(instruction.Operands[0].Components == 1, "MONO particle generated parity must occupy fresh x");
                    rewritten.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100042, temporary }, Register(Temp, temporary, false), new uint[] { 0x4001, 2 } }));
                    inserted = true;
                }
            }
            RequireValid(inserted, "Missing MONO particle generated parity initialization");
            var result = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, rewritten)) : s).ToArray());
            var report = converted.Report; report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(o => o).ToArray());
            report.UnchangedOriginalInstructionCount = originalInstructionCount - changed.Count; report.InsertedInstructionCount++;
            return new StageConversionResult(result, report, new string[0]);
        }

        // Measured complete instruction/declaration counts for the original selector domain.
        private static readonly Dictionary<int, int[]> MonoParticleOperations = new Dictionary<int, int[]>
        {
            { 68, new[] { 0, 3, 1, 1, 29, 1, 50, 4, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 70, new[] { 0, 3, 1, 1, 29, 1, 50, 4, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
            { 76, new[] { 0, 3, 1, 1, 29, 1, 50, 4, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 78, new[] { 0, 3, 1, 1, 29, 1, 50, 4, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
            { 48, new[] { 0, 2, 14, 1, 16, 6, 50, 10, 51, 2, 52, 1, 54, 1, 55, 1, 56, 5, 57, 1, 62, 1, 68, 2, 75, 1, 89, 4, 95, 2, 103, 1, 104, 1 } },
            { 60, new[] { 0, 1, 16, 6, 50, 11, 51, 1, 54, 2, 55, 1, 56, 5, 57, 1, 62, 1, 68, 2, 75, 1, 89, 5, 95, 4, 101, 2, 103, 1, 104, 1 } },
            { 56, new[] { 0, 1, 16, 6, 50, 10, 51, 1, 54, 1, 55, 1, 56, 5, 57, 1, 62, 1, 68, 2, 75, 1, 89, 4, 95, 2, 103, 1, 104, 1 } },
            { 52, new[] { 0, 2, 14, 1, 16, 6, 50, 11, 51, 2, 52, 1, 54, 2, 55, 1, 56, 5, 57, 1, 62, 1, 68, 2, 75, 1, 89, 5, 95, 4, 101, 2, 103, 1, 104, 1 } },
            { 50, new[] { 0, 2, 14, 1, 16, 7, 17, 3, 30, 1, 50, 10, 51, 2, 52, 1, 54, 11, 55, 1, 56, 10, 57, 1, 62, 1, 68, 2, 75, 1, 89, 4, 95, 2, 96, 1, 103, 1, 104, 1, 106, 1, 129, 1, 162, 1, 167, 4 } },
            { 62, new[] { 0, 2, 14, 1, 16, 7, 17, 3, 30, 1, 50, 14, 51, 1, 54, 12, 55, 2, 56, 11, 57, 2, 62, 1, 65, 3, 68, 2, 75, 1, 89, 5, 95, 4, 96, 1, 101, 2, 103, 1, 104, 1, 106, 1, 129, 1, 162, 1, 167, 5 } },
            { 58, new[] { 0, 1, 16, 7, 17, 3, 30, 1, 50, 10, 51, 1, 54, 11, 55, 1, 56, 10, 57, 1, 62, 1, 68, 2, 75, 1, 89, 4, 95, 2, 96, 1, 103, 1, 104, 1, 106, 1, 129, 1, 162, 1, 167, 4 } },
            { 54, new[] { 0, 3, 14, 2, 16, 7, 17, 3, 30, 1, 50, 14, 51, 2, 52, 1, 54, 12, 55, 2, 56, 11, 57, 2, 62, 1, 65, 3, 68, 2, 75, 1, 89, 5, 95, 4, 96, 1, 101, 2, 103, 1, 104, 1, 106, 1, 129, 1, 162, 1, 167, 5 } },
            { 16, new[] { 54, 1, 62, 1, 101, 1 } },
            { 28, new[] { 13, 1, 49, 1, 50, 1, 54, 1, 62, 1, 69, 1, 88, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 24, new[] { 54, 1, 62, 1, 101, 1 } },
            { 20, new[] { 13, 1, 49, 1, 50, 1, 54, 1, 62, 1, 69, 1, 88, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 18, new[] { 54, 1, 62, 1, 101, 1, 106, 1 } },
            { 30, new[] { 0, 1, 13, 1, 49, 1, 54, 1, 56, 3, 62, 1, 69, 2, 88, 2, 90, 2, 98, 2, 100, 1, 101, 1, 104, 1, 106, 1 } },
            { 26, new[] { 54, 1, 62, 1, 101, 1, 106, 1 } },
            { 22, new[] { 0, 1, 13, 1, 49, 1, 54, 1, 56, 3, 62, 1, 69, 2, 88, 2, 90, 2, 98, 2, 100, 1, 101, 1, 104, 1, 106, 1 } },
            { 32, new[] { 0, 1, 50, 6, 54, 1, 56, 2, 62, 1, 89, 3, 95, 3, 101, 2, 103, 1, 104, 1 } },
            { 36, new[] { 0, 1, 50, 6, 54, 1, 56, 2, 62, 1, 89, 3, 95, 3, 101, 2, 103, 1, 104, 1 } },
            { 34, new[] { 0, 3, 1, 1, 14, 1, 17, 3, 30, 1, 50, 7, 54, 12, 55, 1, 56, 4, 57, 1, 62, 1, 65, 3, 85, 1, 86, 2, 89, 3, 95, 3, 96, 1, 101, 2, 103, 1, 104, 1, 106, 1, 138, 1, 162, 1, 167, 5 } },
            { 38, new[] { 0, 3, 1, 1, 14, 1, 17, 3, 30, 1, 50, 7, 54, 12, 55, 1, 56, 4, 57, 1, 62, 1, 65, 3, 85, 1, 86, 2, 89, 3, 95, 3, 96, 1, 101, 2, 103, 1, 104, 1, 106, 1, 138, 1, 162, 1, 167, 5 } },
            { 40, new[] { 0, 2, 50, 9, 54, 4, 56, 6, 62, 1, 89, 4, 95, 3, 101, 3, 103, 1, 104, 1 } },
            { 44, new[] { 0, 2, 50, 9, 54, 4, 56, 6, 62, 1, 89, 4, 95, 3, 101, 3, 103, 1, 104, 1 } },
            { 42, new[] { 0, 5, 1, 1, 14, 1, 17, 3, 30, 1, 50, 9, 54, 15, 55, 1, 56, 7, 57, 1, 62, 1, 65, 3, 85, 1, 86, 3, 89, 4, 95, 3, 96, 1, 101, 3, 103, 1, 104, 1, 106, 1, 138, 1, 162, 1, 167, 5 } },
            { 46, new[] { 0, 5, 1, 1, 14, 1, 17, 3, 30, 1, 50, 9, 54, 15, 55, 1, 56, 7, 57, 1, 62, 1, 65, 3, 85, 1, 86, 3, 89, 4, 95, 3, 96, 1, 101, 3, 103, 1, 104, 1, 106, 1, 138, 1, 162, 1, 167, 5 } },
            { 0, new[] { 54, 1, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 4, new[] { 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 2, new[] { 54, 1, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
            { 6, new[] { 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
            { 8, new[] { 54, 1, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 12, new[] { 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1 } },
            { 10, new[] { 54, 1, 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
            { 14, new[] { 56, 2, 62, 1, 69, 1, 88, 1, 89, 1, 90, 1, 98, 2, 101, 1, 104, 1, 106, 1 } },
        };
    }
}
