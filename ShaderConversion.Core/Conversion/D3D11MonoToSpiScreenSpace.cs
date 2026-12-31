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
        public static ProgramValidationResult ValidateScreenSpaceSource(byte[] vertex, byte[] fragment,
            MonoToSpiScreenSpacePlan vertexPlan, MonoToSpiScreenSpacePlan fragmentPlan)
        {
            if (vertex == null || fragment == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                RequireScreenSpacePair((byte[])vertex.Clone(), (byte[])fragment.Clone(), vertexPlan, fragmentPlan);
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
        /// <remarks>The original screen varying is recomputed from same-eye VP by its unchanged clip/projection math.
        /// Camera144 ProjectionParams.x and original Time.y remain native and unchanged. Only VS cb2 VP rows17..20
        /// become rows32..35+4*eye and PS cb1 camera.xyz row4 becomes added cb2 row64+eye. Native full groups,
        /// orientation/viewport agreement, same-eye delivery and OPTIONS3 remain unfulfilled. No producer,
        /// reconstructed values, defaults or runtime admission is provided. Do not mutate inputs during copying.</remarks>
        public static StageConversionResult ConvertScreenSpace(byte[] program, byte[] pairedProgram,
            MonoToSpiScreenSpacePlan plan, MonoToSpiScreenSpacePlan pairedPlan)
        {
            if (program == null || pairedProgram == null || plan == null || pairedPlan == null) throw new ArgumentNullException();
            try
            {
                var data = (byte[])program.Clone(); var paired = (byte[])pairedProgram.Clone(); bool vertex = plan.Stage == 1;
                RequireScreenSpacePair(vertex ? data : paired, vertex ? paired : data,
                    vertex ? plan : pairedPlan, vertex ? pairedPlan : plan);
                var source = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
                var converted = D3D11ProgramRetargeter.Convert(data, ScreenSpaceStage(plan, true));
                if (!converted.Success) return converted;
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var i in source.Instructions)
                    if (vertex && i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == 2
                        || !IsDeclaration(i.Opcode) && i.Operands.Any(o => o.Kind == Cb
                            && (vertex ? o.Indices[0].Immediate == 2 : o.Indices[0].Immediate == 1 && o.Indices[1].Immediate == 4)))
                        changed.Add(i.Offset);
                converted = vertex ? RewriteMatrixAddresses(converted, 2, false, source.Instructions.Length, changed)
                    : RewriteScreenSpaceCamera(converted, source.Instructions.Length, changed);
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

        private static ConstantBufferSlot[] ScreenSpaceBuffers(int stage)
        {
            int[][] masks = stage == 1 ? new[] { new[] { 0,0,0,0,0,1,0,0,0 }, new[] { 15,15,15,15,7,7,7,0,0,0,0 },
                new[] { 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,15,15,15,15,0,0 } }
                : new[] { new[] { 0,0,3,11,15,1,3,3,3,3,3,3,15,0 }, new[] { 2,0,0,0,7,0,0,0,0 } };
            return masks.Select((mask, slot) => new ConstantBufferSlot(slot, mask.Length, mask)).ToArray();
        }

        private static ProgramRetargetingPlan ScreenSpaceStage(MonoToSpiScreenSpacePlan plan, bool stereo)
            => new ProgramRetargetingPlan(plan.Stage, plan.Buffers,
                plan.Stage == 1 ? new TextureSlot[0] : Enumerable.Range(0, 4).Select(slot => new TextureSlot(slot, 3)),
                plan.Stage == 1 ? new int[0] : new[] { 0,1,2,3 }, new BufferScalarLocation[0], null, new StereoRowMapping[0],
                forwardEye: stereo, stereoInstancing: stereo);

        private static void RequireScreenSpacePair(byte[] vertex, byte[] fragment, MonoToSpiScreenSpacePlan vs, MonoToSpiScreenSpacePlan ps)
        {
            Require(vs.Stage == 1 && ps.Stage == 0, "Screen-space requires its original VS/PS pair");
            RequireScreenSpaceProgram(vertex, vs); RequireScreenSpaceProgram(fragment, ps);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, ScreenSpaceStage(vs, false), fragment, ScreenSpaceStage(ps, false));
            Require(link.Success, "Screen-space actual original producer: " + string.Join("; ", link.Diagnostics));
        }

        private static void RequireScreenSpaceProgram(byte[] data, MonoToSpiScreenSpacePlan plan)
        {
            var sections = ParseContainer(data); ValidateChecksum(data);
            Require(sections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" }), "Unqualified screen-space sections/features");
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); bool vertex = plan.Stage == 1;
            var expected = ScreenSpaceBuffers(plan.Stage);
            Require(plan.Buffers.Count == expected.Length && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(Enumerable.Range(0, expected.Length)),
                "Screen-space requires its complete original ordered buffers");
            foreach (var b in plan.Buffers) Require(b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks), "Unqualified screen-space native sizes/component-read masks");
            // The closed producer preserves UV/normal/world/screen and every material/sample instruction,
            // including literal lanes and unequal sampler correspondence. No source instance/eye/relative input is admitted.
            var words = vertex ? ScreenSpaceVertexWords : ScreenSpaceFragmentWords;
            Require(shader.Version == (vertex ? 0x10040u : 0x40u) && shader.Instructions.Length == words.Length
                && shader.Instructions.Select((i, index) => i.Words.SequenceEqual(words[index])).All(equal => equal),
                "Unqualified screen-space complete original producer/sample arithmetic");
            var signatures = vertex ? ScreenSpaceVertexSignatures : ScreenSpaceFragmentSignatures;
            for (int i = 0; i < 2; i++) Require(DecodeSignature(sections[i].Data).Select(s => string.Join("|", new object[] { s.Name,
                s.SemanticIndex, s.SystemValue, s.ComponentType, s.Register, s.Mask, s.UsedMask })).SequenceEqual(signatures[i]),
                "Unqualified screen-space complete original signature");
        }

        private static StageConversionResult RewriteScreenSpaceCamera(StageConversionResult converted, int originalCount, HashSet<int> changed)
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

        private static readonly uint[][] ScreenSpaceVertexWords =
        {
            new uint[] { 67108953u, 2133574u, 0u, 6u },
            new uint[] { 67108953u, 2133574u, 1u, 7u },
            new uint[] { 67108953u, 2133574u, 2u, 21u },
            new uint[] { 50331743u, 1052914u, 0u },
            new uint[] { 50331743u, 1052722u, 2u },
            new uint[] { 50331743u, 1052786u, 3u },
            new uint[] { 67108967u, 1057010u, 0u, 1u },
            new uint[] { 50331749u, 1056882u, 1u },
            new uint[] { 50331749u, 1057010u, 2u },
            new uint[] { 50331749u, 1057010u, 3u },
            new uint[] { 50331749u, 1057010u, 4u },
            new uint[] { 33554536u, 2u },
            new uint[] { 134217784u, 1048818u, 0u, 1054038u, 0u, 2133574u, 1u, 1u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 0u, 1052678u, 0u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 1u, 2u, 1055398u, 0u, 1052230u, 0u },
            new uint[] { 134217728u, 1048818u, 1u, 1052230u, 0u, 2133574u, 1u, 3u },
            new uint[] { 167772210u, 1056882u, 1u, 2130502u, 1u, 3u, 1056758u, 0u, 1049158u, 0u },
            new uint[] { 134217784u, 1048818u, 0u, 1049942u, 1u, 2133574u, 2u, 18u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 17u, 1048582u, 1u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 19u, 1051302u, 1u, 1052230u, 0u },
            new uint[] { 167772210u, 1048818u, 0u, 2133574u, 2u, 20u, 1052662u, 1u, 1052230u, 0u },
            new uint[] { 83886134u, 1057010u, 0u, 1052230u, 0u },
            new uint[] { 83886134u, 1056818u, 2u, 1052742u, 2u },
            new uint[] { 134217782u, 1056962u, 2u, 16386u, 0u, 0u, 0u, 0u },
            new uint[] { 134217744u, 1048594u, 1u, 1053254u, 3u, 2130502u, 1u, 4u },
            new uint[] { 134217744u, 1048610u, 1u, 1053254u, 3u, 2130502u, 1u, 5u },
            new uint[] { 134217744u, 1048642u, 1u, 1053254u, 3u, 2130502u, 1u, 6u },
            new uint[] { 117440528u, 1048706u, 1u, 1049158u, 1u, 1049158u, 1u },
            new uint[] { 83886148u, 1048706u, 1u, 1048634u, 1u },
            new uint[] { 117440568u, 1056882u, 3u, 1052662u, 1u, 1049158u, 1u },
            new uint[] { 83886134u, 1056898u, 3u, 16385u, 0u },
            new uint[] { 134217784u, 1048610u, 0u, 1048602u, 0u, 2129930u, 0u, 5u },
            new uint[] { 167772216u, 1048786u, 1u, 1050374u, 0u, 16386u, 1056964608u, 0u, 1056964608u, 1056964608u },
            new uint[] { 83886134u, 1056962u, 4u, 1052326u, 0u },
            new uint[] { 117440512u, 1056818u, 4u, 1051302u, 1u, 1048774u, 1u },
            new uint[] { 16777278u },
        };

        private static readonly string[][] ScreenSpaceVertexSignatures =
        {
            new[] { "POSITION|0|0|3|0|15|15", "COLOR|0|0|3|1|15|0", "TEXCOORD|0|0|3|2|15|3", "NORMAL|0|0|3|3|7|7" },
            new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|7|8", "TEXCOORD|1|0|3|2|15|0", "TEXCOORD|2|0|3|3|15|0", "TEXCOORD|3|0|3|4|15|0" },
        };

        private static readonly uint[][] ScreenSpaceFragmentWords =
        {
            new uint[] { 67108953u, 2133574u, 0u, 13u },
            new uint[] { 67108953u, 2133574u, 1u, 5u },
            new uint[] { 50331738u, 1073152u, 0u },
            new uint[] { 50331738u, 1073152u, 1u },
            new uint[] { 50331738u, 1073152u, 2u },
            new uint[] { 50331738u, 1073152u, 3u },
            new uint[] { 67115096u, 1077248u, 0u, 21845u },
            new uint[] { 67115096u, 1077248u, 1u, 21845u },
            new uint[] { 67115096u, 1077248u, 2u, 21845u },
            new uint[] { 67115096u, 1077248u, 3u, 21845u },
            new uint[] { 50335842u, 1052786u, 1u },
            new uint[] { 50335842u, 1052722u, 2u },
            new uint[] { 50335842u, 1052786u, 3u },
            new uint[] { 50335842u, 1052850u, 4u },
            new uint[] { 50331749u, 1057010u, 0u },
            new uint[] { 33554536u, 3u },
            new uint[] { 134217784u, 1048626u, 0u, 1052742u, 2u, 2129990u, 0u, 10u },
            new uint[] { 184549426u, 1048626u, 0u, 2131286u, 1u, 0u, 2129990u, 0u, 9u, 1048646u, 0u },
            new uint[] { 150995013u, 1048818u, 0u, 1048646u, 0u, 1080902u, 2u, 1073152u, 3u },
            new uint[] { 117440568u, 1048770u, 0u, 1049606u, 0u, 1053702u, 2u },
            new uint[] { 184549426u, 1048770u, 0u, 2131286u, 1u, 0u, 2130950u, 0u, 8u, 1052326u, 0u },
            new uint[] { 117440526u, 1048626u, 1u, 1052742u, 4u, 1056758u, 4u },
            new uint[] { 167772160u, 1048626u, 1u, 1048646u, 1u, 16386u, 3204448256u, 3204448256u, 0u, 0u },
            new uint[] { 167772210u, 1048770u, 1u, 1053702u, 2u, 2130950u, 0u, 7u, 1049606u, 1u },
            new uint[] { 167772210u, 1048626u, 1u, 1052742u, 2u, 2129990u, 0u, 6u, 1048646u, 1u },
            new uint[] { 150995013u, 1048818u, 2u, 1048646u, 1u, 1080902u, 1u, 1073152u, 1u },
            new uint[] { 167772176u, 1048594u, 1u, 1049158u, 2u, 16386u, 1046562734u, 1060437492u, 1032939635u, 0u },
            new uint[] { 117440512u, 1048770u, 0u, 1052326u, 0u, 1052326u, 1u },
            new uint[] { 167772210u, 1048626u, 0u, 1048646u, 0u, 2129926u, 0u, 11u, 1051366u, 0u },
            new uint[] { 150995013u, 1048818u, 0u, 1048646u, 0u, 1080902u, 3u, 1073152u, 2u },
            new uint[] { 167772176u, 1048594u, 0u, 1049158u, 0u, 16386u, 1046562734u, 1060437492u, 1032939635u, 0u },
            new uint[] { 150994944u, 1048802u, 0u, 2148538630u, 65u, 1u, 2132230u, 1u, 4u },
            new uint[] { 117440528u, 1048610u, 1u, 1050518u, 0u, 1050518u, 0u },
            new uint[] { 83886148u, 1048610u, 1u, 1048602u, 1u },
            new uint[] { 117440568u, 1048802u, 0u, 1052246u, 0u, 1049942u, 1u },
            new uint[] { 117440528u, 1048610u, 0u, 1053254u, 3u, 1050518u, 0u },
            new uint[] { 134217728u, 1048610u, 0u, 2148532250u, 65u, 0u, 16385u, 1065353216u },
            new uint[] { 83886127u, 1048610u, 0u, 1048602u, 0u },
            new uint[] { 150994944u, 1048642u, 0u, 2149613578u, 65u, 0u, 5u, 16385u, 1065353216u },
            new uint[] { 117440568u, 1048642u, 0u, 1048602u, 0u, 1048618u, 0u },
            new uint[] { 134217784u, 1048610u, 0u, 1048602u, 0u, 2129946u, 0u, 4u },
            new uint[] { 83886105u, 1048610u, 0u, 1048602u, 0u },
            new uint[] { 134217784u, 1048610u, 0u, 1048602u, 0u, 2129930u, 0u, 4u },
            new uint[] { 83886105u, 1048642u, 0u, 1048618u, 0u },
            new uint[] { 184549426u, 1048642u, 0u, 2129978u, 0u, 4u, 1048618u, 0u, 2129962u, 0u, 4u },
            new uint[] { 117440568u, 1048642u, 0u, 1048586u, 1u, 1048618u, 0u },
            new uint[] { 117440568u, 1048594u, 0u, 1048586u, 0u, 1048618u, 0u },
            new uint[] { 150994994u, 1048594u, 0u, 1048586u, 0u, 1048586u, 0u, 1048586u, 0u },
            new uint[] { 150995000u, 1048770u, 0u, 2130950u, 0u, 3u, 2131286u, 1u, 0u },
            new uint[] { 167772210u, 1048770u, 0u, 1053702u, 2u, 2130950u, 0u, 2u, 1052326u, 0u },
            new uint[] { 150995013u, 1048818u, 1u, 1051366u, 0u, 1080902u, 0u, 1073152u, 0u },
            new uint[] { 134217784u, 1048690u, 1u, 1049158u, 1u, 2134006u, 0u, 3u },
            new uint[] { 117440568u, 1048802u, 0u, 1049942u, 0u, 1050886u, 1u },
            new uint[] { 167772176u, 1048610u, 0u, 1050518u, 0u, 16386u, 1046562734u, 1060437492u, 1032939635u, 0u },
            new uint[] { 117440512u, 1048610u, 0u, 1048586u, 0u, 1048602u, 0u },
            new uint[] { 83894326u, 1048594u, 0u, 1048586u, 0u },
            new uint[] { 134217728u, 1048642u, 0u, 2129946u, 0u, 11u, 16385u, 3219128320u },
            new uint[] { 150994994u, 1048594u, 0u, 1048618u, 0u, 1048586u, 0u, 1048602u, 0u },
            new uint[] { 150994944u, 1048610u, 0u, 2129962u, 0u, 12u, 2129930u, 0u, 12u },
            new uint[] { 134217728u, 1048610u, 0u, 1048602u, 0u, 2129946u, 0u, 12u },
            new uint[] { 117440512u, 1048610u, 0u, 1048618u, 0u, 1048602u, 0u },
            new uint[] { 134217784u, 1048818u, 1u, 1049942u, 0u, 2133574u, 0u, 12u },
            new uint[] { 117440568u, 1057010u, 0u, 1048582u, 0u, 1052230u, 1u },
            new uint[] { 16777278u },
        };

        private static readonly string[][] ScreenSpaceFragmentSignatures =
        {
            new[] { "SV_POSITION|0|1|3|0|15|0", "TEXCOORD|0|0|3|1|7|7", "TEXCOORD|1|0|3|2|15|3", "TEXCOORD|2|0|3|3|15|7", "TEXCOORD|3|0|3|4|15|11" },
            new[] { "SV_Target|0|0|3|0|15|0" },
        };

    }
}
