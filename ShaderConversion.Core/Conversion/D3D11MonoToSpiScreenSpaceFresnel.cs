using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves the exact original screen producer, pixel arithmetic and consumed component links.</summary>
        /// <param name="vertex">Complete original SM4 vertex bytes, copied before inspection.</param>
        /// <param name="fragment">Complete original SM4 fragment bytes, copied before inspection.</param>
        /// <param name="vertexPlan">Qualified original vertex metadata.</param>
        /// <param name="fragmentPlan">Qualified original fragment metadata.</param>
        /// <returns>Typed validation without conversion or partial output.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        public static ProgramValidationResult ValidateScreenSpaceFresnelSource(byte[] vertex, byte[] fragment,
            MonoToSpiScreenSpaceFresnelPlan vertexPlan, MonoToSpiScreenSpaceFresnelPlan fragmentPlan)
        {
            if (vertex == null || fragment == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                RequireScreenSpaceFresnelPair((byte[])vertex.Clone(), (byte[])fragment.Clone(), vertexPlan, fragmentPlan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds eye/layer mechanics and per-eye VP and fragment camera reads to the qualified source.</summary>
        /// <param name="program">Original stage bytes, copied immediately.</param>
        /// <param name="pairedProgram">Original opposite stage bytes, copied immediately.</param>
        /// <param name="plan">Qualified original stage metadata.</param>
        /// <param name="pairedPlan">Qualified paired original stage metadata.</param>
        /// <returns>Caller-owned final bytes and evidence, or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        /// <remarks>The original screen varying is recomputed from same-eye VP by its unchanged clip/projection/V.z math.
        /// Camera144 ProjectionParams.x remains native and unchanged. Only VS cb2 V rows9..12 and VP rows17..20
        /// become rows16..19/32..35+4*eye and PS cb1 camera.xyz row4 becomes added cb3 row64+eye. Native full groups,
        /// orientation/viewport agreement, same-eye delivery and OPTIONS3 remain unfulfilled. No producer,
        /// reconstructed values, defaults or runtime admission is provided. Do not mutate inputs during copying.</remarks>
        public static StageConversionResult ConvertScreenSpaceFresnel(byte[] program, byte[] pairedProgram,
            MonoToSpiScreenSpaceFresnelPlan plan, MonoToSpiScreenSpaceFresnelPlan pairedPlan)
        {
            if (program == null || pairedProgram == null || plan == null || pairedPlan == null) throw new ArgumentNullException();
            try
            {
                var data = (byte[])program.Clone(); var paired = (byte[])pairedProgram.Clone(); bool vertex = plan.Stage == 1;
                RequireScreenSpaceFresnelPair(vertex ? data : paired, vertex ? paired : data,
                    vertex ? plan : pairedPlan, vertex ? pairedPlan : plan);
                var source = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
                var converted = D3D11ProgramRetargeter.Convert(data, ScreenSpaceFresnelStage(plan, true));
                if (!converted.Success) return converted;
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var i in source.Instructions)
                    if (vertex && i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == 2
                        || !IsDeclaration(i.Opcode) && i.Operands.Any(o => o.Kind == Cb
                            && (vertex ? o.Indices[0].Immediate == 2 : o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 4)))
                        changed.Add(i.Offset);
                converted = vertex ? RewriteMatrixAddresses(converted, 2, true, source.Instructions.Length, changed)
                    : RewriteScreenSpaceFresnelCamera(converted, source.Instructions.Length, changed);
                var check = D3D11ProgramValidator.Validate(converted.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                check = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(converted.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(converted.Program)).Data);
                RequireValid(final.Instructions.Length == converted.Report.OriginalInstructionCount + converted.Report.InsertedInstructionCount
                    && converted.Report.UnchangedOriginalInstructionCount + converted.Report.ChangedOriginalInstructionOffsets.Count == converted.Report.OriginalInstructionCount,
                    "Screen-space final instruction evidence differs from final bytes");
                return converted;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static ConstantBufferSlot[] ScreenSpaceFresnelBuffers(int stage)
        {
            int[][] masks = stage == 1 ? new[] { new[] { 0,0,0,0,0,1,0,0,0 }, new[] { 15,15,15,15,7,7,7,0,0,0,0 },
                new[] { 0,0,0,0,0,0,0,0,0,4,4,4,4,0,0,0,0,15,15,15,15,0,0 } }
                : new[] { new[] { 0,0,15 }, new[] { 0,0,0,0,7,0,0,0,0 }, new[] { 1,15,3 } };
            return masks.Select((mask, slot) => new ConstantBufferSlot(slot, mask.Length, mask)).ToArray();
        }

        private static ProgramRetargetingPlan ScreenSpaceFresnelStage(MonoToSpiScreenSpaceFresnelPlan plan, bool stereo)
            => new ProgramRetargetingPlan(plan.Stage, plan.Buffers,
                plan.Stage == 1 ? new TextureSlot[0] : new[] { new TextureSlot(0, 3) },
                plan.Stage == 1 ? new int[0] : new[] { 0 }, new BufferScalarLocation[0], null, new StereoRowMapping[0],
                forwardEye: stereo, stereoInstancing: stereo);

        private static void RequireScreenSpaceFresnelPair(byte[] vertex, byte[] fragment, MonoToSpiScreenSpaceFresnelPlan vs, MonoToSpiScreenSpaceFresnelPlan ps)
        {
            Require(vs.Stage == 1 && ps.Stage == 0, "Screen-space requires its original VS/PS pair");
            RequireScreenSpaceFresnelProgram(vertex, vs); RequireScreenSpaceFresnelProgram(fragment, ps);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, ScreenSpaceFresnelStage(vs, false), fragment, ScreenSpaceFresnelStage(ps, false));
            Require(link.Success, "Screen-space actual original producer: " + string.Join("; ", link.Diagnostics));
        }

        private static void RequireScreenSpaceFresnelProgram(byte[] data, MonoToSpiScreenSpaceFresnelPlan plan)
        {
            var sections = ParseContainer(data); ValidateChecksum(data);
            Require(sections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" }), "Unqualified screen-space Fresnel sections/features");
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); bool vertex = plan.Stage == 1;
            var expected = ScreenSpaceFresnelBuffers(plan.Stage);
            Require(plan.Buffers.Count == expected.Length && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(Enumerable.Range(0, expected.Length)),
                "Screen-space requires its complete original ordered buffers");
            foreach (var b in plan.Buffers) Require(b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks), "Unqualified screen-space Fresnel native sizes/component-read masks");
            // The closed producer preserves UV/normal/world/screen and every material/sample instruction,
            // including literal lanes and the original background sample. No source instance/eye/relative input is admitted.
            var words = vertex ? ScreenSpaceFresnelVertexWords : ScreenSpaceFresnelFragmentWords;
            Require(shader.Version == (vertex ? 0x10040u : 0x40u) && shader.Instructions.Length == words.Length
                && shader.Instructions.Select((i, index) => i.Words.SequenceEqual(words[index])).All(equal => equal),
                "Unqualified screen-space Fresnel complete original producer/sample arithmetic");
            var signatures = vertex ? ScreenSpaceFresnelVertexSignatures : ScreenSpaceFresnelFragmentSignatures;
            for (int i = 0; i < 2; i++) Require(DecodeSignature(sections[i].Data).Select(s => string.Join("|", new object[] { s.Name,
                s.SemanticIndex, s.SystemValue, s.ComponentType, s.Register, s.Mask, s.UsedMask })).SequenceEqual(signatures[i]),
                "Unqualified screen-space Fresnel complete original signature");
        }

        private static StageConversionResult RewriteScreenSpaceFresnelCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var lastBuffer = shader.Instructions.Last(i => i.Opcode == DclCb); var declaration = lastBuffer.Words.ToArray();
            declaration[0] |= 0x800; declaration[lastBuffer.Operands[0].Indices[0].WordOffset] = 3;
            declaration[lastBuffer.Operands[0].Indices[1].WordOffset] = 66; var output = new List<Instruction>();
            foreach (var instruction in shader.Instructions)
            {
                var words = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 1 && operand.Indices[1].Immediate == 4)
                    {
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[0].WordOffset - operand.Start] = 3; address[operand.Indices[1].WordOffset - operand.Start] = 64;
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

        private static readonly uint[][] ScreenSpaceFresnelVertexWords =
        {
            new uint[] { 67108953u, 2133574u, 0u, 6u },
            new uint[] { 67108953u, 2133574u, 1u, 7u },
            new uint[] { 67108953u, 2133574u, 2u, 21u },
            new uint[] { 50331743u, 1052914u, 0u },
            new uint[] { 50331743u, 1052786u, 1u },
            new uint[] { 67108967u, 1057010u, 0u, 1u },
            new uint[] { 50331749u, 1057010u, 1u },
            new uint[] { 50331749u, 1056882u, 2u },
            new uint[] { 50331749u, 1057010u, 3u },
            new uint[] { 33554536u, 3u },
            new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u },
            new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u },
            new uint[] { 167772210u, 1057010u, 1u, 2133574u, 1u, 3u, 1056758u, 0u, 1052230u, 0u },
            new uint[] { 134217784u, 1048818u, 0u, 1049942u, 1u, 2133574u, 2u, 18u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 0u },
            new uint[] { 83886134u, 1057010u, 0u, 1052230u, 0u },
            new uint[] { 134217744u, 1048594u, 2u, 1053254u, 1u, 2130502u, 1u, 4u },
            new uint[] { 134217744u, 1048610u, 2u, 1053254u, 1u, 2130502u, 1u, 5u },
            new uint[] { 134217744u, 1048642u, 2u, 1053254u, 1u, 2130502u, 1u, 6u },
            new uint[] { 117440528u, 1048642u, 0u, 1049158u, 2u, 1049158u, 2u },
            new uint[] { 83886148u, 1048642u, 0u, 1048618u, 0u },
            new uint[] { 117440568u, 1056882u, 2u, 1051302u, 0u, 1049158u, 2u },
            new uint[] { 134217784u, 1048642u, 0u, 1048602u, 1u, 2129962u, 2u, 10u },
            new uint[] { 167772210u, 1048642u, 0u, 2129962u, 2u, 9u, 1048586u, 1u, 1048618u, 0u },
            new uint[] { 167772210u, 1048642u, 0u, 2129962u, 2u, 11u, 1048618u, 1u, 1048618u, 0u },
            new uint[] { 167772210u, 1048642u, 0u, 2129962u, 2u, 12u, 1048634u, 1u, 1048618u, 0u },
            new uint[] { 100663350u, 1056834u, 3u, 2148532266u, 65u, 0u },
            new uint[] { 134217784u, 1048610u, 0u, 1048602u, 0u, 2129930u, 0u, 5u },
            new uint[] { 167772216u, 1048786u, 1u, 1050374u, 0u, 16386u, 1056964608u, 0u, 1056964608u, 1056964608u },
            new uint[] { 83886134u, 1056898u, 3u, 1048634u, 0u },
            new uint[] { 117440512u, 1056818u, 3u, 1051302u, 1u, 1048774u, 1u },
            new uint[] { 16777278u },
        };

        private static readonly string[][] ScreenSpaceFresnelVertexSignatures =
        {
            new[] { "POSITION|0|0|3|0|15|15", "NORMAL|0|0|3|1|7|7" },
            new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|15|0", "TEXCOORD|1|0|3|2|7|8", "TEXCOORD|2|0|3|3|15|0" },
        };

        private static readonly uint[][] ScreenSpaceFresnelFragmentWords =
        {
            new uint[] { 67108953u, 2133574u, 0u, 3u },
            new uint[] { 67108953u, 2133574u, 1u, 5u },
            new uint[] { 67108953u, 2133574u, 2u, 3u },
            new uint[] { 50331738u, 1073152u, 0u },
            new uint[] { 67115096u, 1077248u, 0u, 21845u },
            new uint[] { 50335842u, 1052786u, 1u },
            new uint[] { 50335842u, 1052786u, 2u },
            new uint[] { 50335842u, 1052850u, 3u },
            new uint[] { 50331749u, 1057010u, 0u },
            new uint[] { 33554536u, 3u },
            new uint[] { 150994944u, 1048690u, 0u, 2148536902u, 65u, 1u, 2130502u, 1u, 4u },
            new uint[] { 117440528u, 1048706u, 0u, 1049158u, 0u, 1049158u, 0u },
            new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u },
            new uint[] { 117440568u, 1048690u, 0u, 1052662u, 0u, 1049158u, 0u },
            new uint[] { 117440528u, 1048706u, 0u, 1053254u, 2u, 1053254u, 2u },
            new uint[] { 83886148u, 1048706u, 0u, 1048634u, 0u },
            new uint[] { 117440568u, 1048690u, 1u, 1052662u, 0u, 1053254u, 2u },
            new uint[] { 117440528u, 1048594u, 0u, 1049158u, 1u, 1049158u, 0u },
            new uint[] { 117440564u, 1048594u, 0u, 1048586u, 0u, 16385u, 0u },
            new uint[] { 134217728u, 1048594u, 0u, 2148532234u, 65u, 0u, 16385u, 1065353216u },
            new uint[] { 83886127u, 1048594u, 0u, 1048586u, 0u },
            new uint[] { 134217784u, 1048594u, 0u, 1048586u, 0u, 2129930u, 2u, 0u },
            new uint[] { 83886105u, 1048594u, 0u, 1048586u, 0u },
            new uint[] { 134217784u, 1048802u, 0u, 1048582u, 0u, 2132230u, 2u, 1u },
            new uint[] { 83886134u, 1056898u, 0u, 1048586u, 0u },
            new uint[] { 134217784u, 1048690u, 0u, 1050518u, 0u, 2131286u, 2u, 2u },
            new uint[] { 117440526u, 1048626u, 1u, 1052742u, 3u, 1056758u, 3u },
            new uint[] { 184549426u, 1048626u, 1u, 1048646u, 1u, 2129990u, 0u, 2u, 2132710u, 0u, 2u },
            new uint[] { 150995013u, 1048818u, 1u, 1048646u, 1u, 1080902u, 0u, 1073152u, 0u },
            new uint[] { 167772176u, 1048706u, 0u, 1049158u, 1u, 16386u, 1050253722u, 1058474557u, 1038174126u, 0u },
            new uint[] { 134217728u, 1048690u, 2u, 2148532806u, 65u, 1u, 1052662u, 0u },
            new uint[] { 167772210u, 1048690u, 1u, 2129926u, 2u, 2u, 1049158u, 2u, 1049158u, 1u },
            new uint[] { 167772210u, 1056882u, 0u, 2130502u, 2u, 1u, 1049158u, 1u, 1049158u, 0u },
            new uint[] { 16777278u },
        };

        private static readonly string[][] ScreenSpaceFresnelFragmentSignatures =
        {
            new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|15|7", "TEXCOORD|1|0|3|2|7|7", "TEXCOORD|2|0|3|3|15|11" },
            new[] { "SV_Target|0|0|3|0|15|0" },
        };

    }
}
