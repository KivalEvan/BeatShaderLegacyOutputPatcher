using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves both complete original captured-reflection stages and their static producer link.</summary>
        /// <param name="vertex">Original SM4 vertex DXBC; copied for inspection.</param>
        /// <param name="fragment">Original SM4 fragment DXBC; copied for inspection.</param>
        /// <param name="vertexPlan">Qualified original vertex metadata.</param>
        /// <param name="fragmentPlan">Qualified matching original fragment selector and metadata.</param>
        /// <returns>Typed validation without conversion, native producers or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        public static ProgramValidationResult ValidateCapturedReflectionSource(byte[] vertex, byte[] fragment,
            MonoToSpiCapturedReflectionPlan vertexPlan, MonoToSpiCapturedReflectionPlan fragmentPlan)
        {
            if (vertex == null || fragment == null || vertexPlan == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                RequireCapturedReflectionPair((byte[])vertex.Clone(), (byte[])fragment.Clone(), vertexPlan, fragmentPlan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds SPI eye/layer mechanics and only the proved vertex viewer VP/camera address changes.</summary>
        /// <param name="program">Original stage DXBC; copied immediately.</param>
        /// <param name="pairedProgram">Original opposite stage; copied for complete source/link proof.</param>
        /// <param name="plan">Qualified immutable stage plan.</param>
        /// <param name="pairedPlan">Original paired stage plan.</param>
        /// <returns>Caller-owned converted bytes and final instruction evidence, or rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Any argument is null.</exception>
        /// <remarks>VS cb3 Frame368 becomes Stereo1056 with VP rows32..35+4*eye and camera.xyz row64+eye.
        /// Full source Camera144 at cb1 remains declared and preserved; its one original camera read alone is relocated.
        /// Original material, object/inverse, reflection, SH/LPPV, UV, captured side effect and pixel arithmetic remain intact.
        /// Native values/resources, original capture/dependency scheduling, same-eye delivery, instance parity and OPTIONS3
        /// remain unfulfilled. Calls share no mutable state; source arrays must not be mutated during their copies.</remarks>
        public static StageConversionResult ConvertCapturedReflection(byte[] program, byte[] pairedProgram,
            MonoToSpiCapturedReflectionPlan plan, MonoToSpiCapturedReflectionPlan pairedPlan)
        {
            if (program == null || pairedProgram == null || plan == null || pairedPlan == null) throw new ArgumentNullException();
            try
            {
                var data = (byte[])program.Clone(); var paired = (byte[])pairedProgram.Clone(); bool vertex = plan.Stage == 1;
                RequireCapturedReflectionPair(vertex ? data : paired, vertex ? paired : data,
                    vertex ? plan : pairedPlan, vertex ? pairedPlan : plan);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(data)).Data);
                var result = D3D11ProgramRetargeter.Convert(data, CapturedReflectionStage(plan, true));
                if (!result.Success) return result;
                if (vertex)
                {
                    var changed = new HashSet<int>(result.Report.ChangedOriginalInstructionOffsets);
                    foreach (var instruction in shader.Instructions)
                        if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == 3
                            || !IsDeclaration(instruction.Opcode) && instruction.Operands.Any(o => o.Kind == Cb
                                && (o.Indices[0].Immediate == 3 || o.Indices[0].Immediate == 1))) changed.Add(instruction.Offset);
                    result = RewriteMatrixAddresses(result, 3, false, shader.Instructions.Length, changed);
                    result = RewriteCapturedReflectionCamera(result);
                }
                var check = D3D11ProgramValidator.Validate(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                check = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
                if (!check.Success) return new StageConversionResult(null, null, check.Diagnostics.ToArray(), check.RejectionKind);
                var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(result.Program)).Data);
                RequireValid(final.Instructions.Length == result.Report.OriginalInstructionCount + result.Report.InsertedInstructionCount
                    && result.Report.UnchangedOriginalInstructionCount + result.Report.ChangedOriginalInstructionOffsets.Count == shader.Instructions.Length,
                    "Captured reflection final instruction evidence differs");
                return result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static ProgramRetargetingPlan CapturedReflectionStage(MonoToSpiCapturedReflectionPlan p, bool stereo)
            => new ProgramRetargetingPlan(p.Stage, p.Buffers, p.Stage == 1 ? new TextureSlot[0]
                    : new[] { new TextureSlot(0,3), new TextureSlot(1,3), new TextureSlot(2,6), new TextureSlot(3,6) }
                        .Concat(p.LightProbe ? new[] { new TextureSlot(4,5) } : new TextureSlot[0]),
                p.Stage == 1 ? new int[0] : Enumerable.Range(0,p.LightProbe ? 4 : 3), new BufferScalarLocation[0], null,
                new StereoRowMapping[0], forwardEye: stereo, stereoInstancing: stereo);

        private static void RequireCapturedReflectionPair(byte[] vertex, byte[] fragment,
            MonoToSpiCapturedReflectionPlan vs, MonoToSpiCapturedReflectionPlan ps)
        {
            Require(vs.Stage == 1 && ps.Stage == 0 && vs.LightProbe == ps.LightProbe, "Captured reflection original selector pair differs");
            RequireCapturedReflectionProgram(vertex,vs); RequireCapturedReflectionProgram(fragment,ps);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex,CapturedReflectionStage(vs,false),fragment,CapturedReflectionStage(ps,false));
            RequireProgramResult(link,"Captured reflection original producer/link");
        }

        private static void RequireProgramResult(ProgramValidationResult result,string label)
        {
            if (!result.Success) throw new UnsupportedProgramException(label + ": " + string.Join("; ",result.Diagnostics),result.RejectionKind);
        }

        private static void RequireCapturedReflectionProgram(byte[] data,MonoToSpiCapturedReflectionPlan p)
        {
            var sections = ParseContainer(data); ValidateChecksum(data); bool vertex = p.Stage == 1;
            Require(sections.Select(s=>s.Tag).SequenceEqual(new[] {"ISGN","OSGN","SHDR"}),"Captured reflection original container features differ");
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require(shader.Version == (vertex ? 0x10040u : 0x40u)
                && shader.Instructions.Select(i=>i.Opcode).SequenceEqual(CapturedReflectionOpcodes(vertex,p.LightProbe)),
                "Unqualified captured reflection original model/opcode sequence");
            var expected = CapturedReflectionMasks(vertex,p.LightProbe); int[] sizes = vertex ? new[] {17,9,11,23}
                : p.LightProbe ? new[] {17,48,8,7} : new[] {17,8};
            Require(p.Buffers.Count == sizes.Length && p.Buffers.All(b=>b!=null) && p.Buffers.Select(b=>b.Register).SequenceEqual(Enumerable.Range(0,sizes.Length))
                && p.Buffers.Select((b,i)=>b.Rows==sizes[i]&&b.ReadableMasks!=null&&b.ReadableMasks.SequenceEqual(expected[i])).All(v=>v),
                "Captured reflection full original buffer sizes/masks differ");
            var signatures = CapturedReflectionSignatures(vertex);
            for (int i=0;i<2;i++) Require(DecodeSignature(sections[i].Data).Select(s=>string.Join("|",new object[]{s.Name,s.SemanticIndex,
                s.SystemValue,s.ComponentType,s.Register,s.Mask,s.UsedMask})).SequenceEqual(signatures[i]),"Captured reflection complete original signature differs");
            var declarations = shader.Instructions.Where(i=>i.Opcode==DclCb).ToArray(); int[] prefixes = vertex ? new[] {16,5,7,21}
                : p.LightProbe ? new[] {15,42,8,7} : new[] {14,8};
            Require(declarations.Length==prefixes.Length&&declarations.Select((d,i)=>d.Words.SequenceEqual(new[]{0x4000059u,0x208e46u,(uint)i,(uint)prefixes[i]})).All(v=>v),
                "Captured reflection exact static source declarations differ");
            var reads = sizes.Select(n=>new int[n]).ToArray();
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.SelectMany(o=>o.Walk()).All(o=>o.Indices.All(i=>i.Relative==null)),"Captured reflection original indexing must remain static");
                if (IsDeclaration(instruction.Opcode)) continue;
                foreach (var operand in instruction.Operands.SelectMany(o=>o.Walk()).Where(o=>o.Kind==Cb))
                {
                    RequireValid(operand.Indices.Length==2&&operand.Indices[0].Immediate<reads.Length
                        &&operand.Indices[1].Immediate<reads[operand.Indices[0].Immediate].Length,"Captured reflection read leaves its complete source group");
                    int mask=operand.Selection==2?1<<operand.Components:0;
                    if (operand.Selection!=2)
                    {
                        Require(operand.Selection==1,"Captured reflection source component selection differs");
                        int active=instruction.Opcode==Dp3?7:instruction.Opcode==17?15:instruction.Operands[0].Components;
                        for(int lane=0;lane<4;lane++) if((active&1<<lane)!=0) mask|=1<<(operand.Components>>(2*lane)&3);
                    }
                    reads[operand.Indices[0].Immediate][operand.Indices[1].Immediate]|=mask;
                }
            }
            Require(expected.Select((mask,i)=>mask.SequenceEqual(reads[i])).All(v=>v),"Captured reflection full component-read closure differs");
            if(vertex)
            {
                var body=shader.Instructions.Where(i=>!IsDeclaration(i.Opcode)).ToArray();var math=CapturedReflectionVertexMath();
                Require(body.Length==math.Length&&body.Select((i,n)=>i.Words.SequenceEqual(math[n])).All(v=>v),"Captured reflection original complete viewer/UV/normal/camera producer differs");
            }
            else
            {
                var samples=shader.Instructions.Where(i=>i.Opcode==69||i.Opcode==72).ToArray();var expectedSamples=CapturedReflectionSamples(p.LightProbe);
                Require(samples.Length==expectedSamples.Length&&samples.Select((i,n)=>i.Words.SequenceEqual(expectedSamples[n])).All(v=>v),
                    "Captured reflection original ordinary/cube/LPPV sampling differs");
            }
        }

        private static StageConversionResult RewriteCapturedReflectionCamera(StageConversionResult converted)
        {
            var sections=ParseContainer(converted.Program);var code=DxbcProgramModel.ShaderSection(sections);var shader=DecodeShader(code.Data);
            uint temporary=shader.Instructions.Single(i=>i.Opcode==DclTemps).Suffix[0]-1;var output=new List<Instruction>();int replaced=0;
            foreach(var instruction in shader.Instructions)
            {
                var words=new List<uint>{instruction.Words[0]};bool edited=false;
                foreach(var operand in instruction.Operands)
                {
                    if(!IsDeclaration(instruction.Opcode)&&operand.Kind==Cb&&operand.Indices[0].Immediate==1)
                    {
                        RequireValid(operand.Indices[1].Immediate==4,"Captured reflection camera rewrite left its qualified row");
                        var address=operand.Words.ToList();address[0]|=3u<<25;address[operand.Indices[0].WordOffset-operand.Start]=3;
                        address[operand.Indices[1].WordOffset-operand.Start]=64;address.AddRange(Register(Temp,temporary,false));words.AddRange(address);
                        edited=true;replaced++;
                    }
                    else words.AddRange(operand.Words);
                }
                words.AddRange(instruction.Suffix);if(edited)words[0]=words[0]&0x00ffffffu|(uint)words.Count<<24;
                output.Add(edited?DecodeOwnedInstruction(words.ToArray()):instruction);
            }
            RequireValid(replaced==1,"Captured reflection camera read coverage changed");
            var bytes=SerializeContainer(sections.Select(s=>s==code?new Section(s.Tag,EncodeShader(shader.Version,output)):s).ToArray());
            return new StageConversionResult(bytes,converted.Report,new string[0]);
        }

        private static int[][] CapturedReflectionMasks(bool vertex,bool probe)
        {
            int[] Mask(int size,params (int row,int mask)[] fields){var result=new int[size];foreach(var f in fields)result[f.row]=f.mask;return result;}
            var reflection=new[]{7,15,15,9,7,7,15,9};
            if(vertex)return new[]{Mask(17,(7,15),(8,15),(10,8),(15,15)),Mask(9,(4,7)),new[]{15,15,15,15,7,7,7,0,0,0,0},Mask(23,(17,15),(18,15),(19,15),(20,15))};
            var material=Mask(17,(5,7),(9,12),(10,2),(12,7),(13,7));if(!probe)return new[]{material,reflection};
            material[14]=7;return new[]{material,Mask(48,(39,15),(40,15),(41,15)),reflection,new[]{7,7,7,7,7,7,7}};
        }

        private static int[] CapturedReflectionOpcodes(bool vertex,bool probe)
            => vertex ? new[]{ 89,89,89,89,95,95,95,95,103,101,101,101,101,101,101,104,56,50,50,0,56,50,50,50,24,55,50,50,54,56,50,50,50,0,54,54,54,54,16,16,16,16,68,56,50,62 } : probe ? new[]{ 89,89,89,89,90,90,90,90,88,88,88,88,88,98,98,98,98,98,101,104,69,56,50,50,50,56,16,68,56,16,68,56,16,68,56,69,0,50,0,16,0,50,24,31,24,56,50,50,0,54,54,54,55,0,56,56,56,50,52,51,69,0,69,0,69,54,17,17,17,18,54,17,17,17,21,0,52,47,56,25,50,52,49,31,16,68,56,54,54,54,0,14,0,14,49,55,51,51,0,50,18,54,21,50,56,56,72,0,50,56,56,49,31,49,31,16,68,56,54,54,54,0,14,0,14,49,55,51,51,0,50,21,72,0,50,56,56,50,50,21,56,50,16,52,68,56,16,16,16,16,56,15,0,0,56,56,56,50,0,56,56,56,50,56,56,56,52,0,50,50,56,50,0,14,56,50,50,56,50,14,56,56,52,75,56,56,50,16,57,1,56,0,0,56,50,56,0,56,56,56,0,50,56,50,56,0,50,50,54,62 } : new[]{ 89,89,90,90,90,88,88,88,88,98,98,98,98,98,101,104,69,56,50,50,50,56,16,68,56,16,68,56,16,68,56,69,0,50,0,16,0,50,49,31,16,68,56,54,54,54,0,14,0,14,49,55,51,51,0,50,18,54,21,50,56,56,72,0,50,56,56,49,31,49,31,16,68,56,54,54,54,0,14,0,14,49,55,51,51,0,50,21,72,0,50,56,56,50,50,21,56,50,16,52,68,56,16,16,16,16,56,15,0,0,56,56,56,50,0,56,56,56,50,56,56,56,52,0,50,50,56,50,0,14,56,50,50,56,50,14,56,56,52,75,56,56,50,16,57,1,56,0,0,56,56,0,56,56,56,0,50,56,50,56,0,50,50,54,62 };

        private static uint[][] CapturedReflectionVertexMath()
            => new[]{
                new uint[]{0x8000038u,0x1000f2u,0x0u,0x101556u,0x0u,0x208e46u,0x2u,0x1u},
                new uint[]{0xa000032u,0x1000f2u,0x0u,0x208e46u,0x2u,0x0u,0x101006u,0x0u,0x100e46u,0x0u},
                new uint[]{0xa000032u,0x1000f2u,0x0u,0x208e46u,0x2u,0x2u,0x101aa6u,0x0u,0x100e46u,0x0u},
                new uint[]{0x8000000u,0x1000f2u,0x0u,0x100e46u,0x0u,0x208e46u,0x2u,0x3u},
                new uint[]{0x8000038u,0x1000f2u,0x1u,0x100556u,0x0u,0x208e46u,0x3u,0x12u},
                new uint[]{0xa000032u,0x1000f2u,0x1u,0x208e46u,0x3u,0x11u,0x100006u,0x0u,0x100e46u,0x1u},
                new uint[]{0xa000032u,0x1000f2u,0x1u,0x208e46u,0x3u,0x13u,0x100aa6u,0x0u,0x100e46u,0x1u},
                new uint[]{0xa000032u,0x1020f2u,0x0u,0x208e46u,0x3u,0x14u,0x100ff6u,0x0u,0x100e46u,0x1u},
                new uint[]{0x8000018u,0x100012u,0x0u,0x20803au,0x0u,0xau,0x4001u,0x0u},
                new uint[]{0x9000037u,0x100032u,0x0u,0x100006u,0x0u,0x101046u,0x2u,0x101046u,0x3u},
                new uint[]{0xb000032u,0x1020c2u,0x1u,0x100406u,0x0u,0x208406u,0x0u,0x8u,0x208ea6u,0x0u,0x8u},
                new uint[]{0xb000032u,0x102032u,0x1u,0x101046u,0x2u,0x208046u,0x0u,0x7u,0x208ae6u,0x0u,0x7u},
                new uint[]{0x5000036u,0x102082u,0x2u,0x4001u,0x0u},
                new uint[]{0x8000038u,0x100072u,0x0u,0x101556u,0x0u,0x208246u,0x2u,0x1u},
                new uint[]{0xa000032u,0x100072u,0x0u,0x208246u,0x2u,0x0u,0x101006u,0x0u,0x100246u,0x0u},
                new uint[]{0xa000032u,0x100072u,0x0u,0x208246u,0x2u,0x2u,0x101aa6u,0x0u,0x100246u,0x0u},
                new uint[]{0xa000032u,0x100072u,0x0u,0x208246u,0x2u,0x3u,0x101ff6u,0x0u,0x100246u,0x0u},
                new uint[]{0x9000000u,0x102072u,0x2u,0x100246u,0x0u,0x80208246u,0x41u,0x1u,0x4u},
                new uint[]{0x5000036u,0x100082u,0x0u,0x4001u,0x0u},
                new uint[]{0x5000036u,0x1020f2u,0x3u,0x1003f6u,0x0u},
                new uint[]{0x5000036u,0x1020f2u,0x4u,0x1007f6u,0x0u},
                new uint[]{0x5000036u,0x102082u,0x5u,0x10002au,0x0u},
                new uint[]{0x8000010u,0x100012u,0x0u,0x101246u,0x1u,0x208246u,0x2u,0x4u},
                new uint[]{0x8000010u,0x100022u,0x0u,0x101246u,0x1u,0x208246u,0x2u,0x5u},
                new uint[]{0x8000010u,0x100042u,0x0u,0x101246u,0x1u,0x208246u,0x2u,0x6u},
                new uint[]{0x7000010u,0x100082u,0x0u,0x100246u,0x0u,0x100246u,0x0u},
                new uint[]{0x5000044u,0x100082u,0x0u,0x10003au,0x0u},
                new uint[]{0x7000038u,0x102072u,0x5u,0x100ff6u,0x0u,0x100246u,0x0u},
                new uint[]{0xb000032u,0x102032u,0x6u,0x101046u,0x2u,0x208046u,0x0u,0xfu,0x208ae6u,0x0u,0xfu},
                new uint[]{0x100003eu}
            };

        private static uint[][] CapturedReflectionSamples(bool probe)
            => probe ? new[]{ new uint[]{0x9000045u,0x1000f2u,0x0u,0x101046u,0x1u,0x107e46u,0x0u,0x106000u,0x2u},new uint[]{0x9000045u,0x1000f2u,0x5u,0x101046u,0x1u,0x107e46u,0x1u,0x106000u,0x3u},new uint[]{0x9000045u,0x1000f2u,0x7u,0x100386u,0x6u,0x107e46u,0x4u,0x106000u,0x1u},new uint[]{0x9000045u,0x1000f2u,0x8u,0x100246u,0x8u,0x107e46u,0x4u,0x106000u,0x1u},new uint[]{0x9000045u,0x1000f2u,0x6u,0x100246u,0x6u,0x107e46u,0x4u,0x106000u,0x1u},new uint[]{0xb000048u,0x1000f2u,0x7u,0x100246u,0x7u,0x107e46u,0x2u,0x106000u,0x0u,0x10003au,0x2u},new uint[]{0xb000048u,0x1000f2u,0x9u,0x100246u,0x5u,0x107e46u,0x3u,0x106000u,0x0u,0x10003au,0x2u} } : new[]{ new uint[]{0x9000045u,0x1000f2u,0x0u,0x101046u,0x1u,0x107e46u,0x0u,0x106000u,0x1u},new uint[]{0x9000045u,0x1000f2u,0x5u,0x101046u,0x1u,0x107e46u,0x1u,0x106000u,0x2u},new uint[]{0xb000048u,0x1000f2u,0x6u,0x100246u,0x6u,0x107e46u,0x2u,0x106000u,0x0u,0x10003au,0x4u},new uint[]{0xb000048u,0x1000f2u,0x8u,0x100246u,0x5u,0x107e46u,0x3u,0x106000u,0x0u,0x10003au,0x4u} };

        private static string[][] CapturedReflectionSignatures(bool vertex)
            => vertex ? new[]{new[]{"POSITION|0|0|3|0|15|15","NORMAL|0|0|3|1|7|7","TEXCOORD|0|0|3|2|3|3","TEXCOORD|1|0|3|3|3|3"},new[]{"SV_POSITION|0|1|3|0|15|0","TEXCOORD|0|0|3|1|15|0","TEXCOORD|1|0|3|2|15|0","TEXCOORD|2|0|3|3|15|0","TEXCOORD|3|0|3|4|15|0","TEXCOORD|4|0|3|5|15|0","TEXCOORD|5|0|3|6|3|12"}} : new[]{new[]{"SV_POSITION|0|1|3|0|15|0","TEXCOORD|0|0|3|1|15|3","TEXCOORD|1|0|3|2|15|7","TEXCOORD|2|0|3|3|15|8","TEXCOORD|3|0|3|4|15|8","TEXCOORD|4|0|3|5|15|15","TEXCOORD|5|0|3|6|3|0"},new[]{"SV_Target|0|0|3|0|15|0"}};
    }
}
