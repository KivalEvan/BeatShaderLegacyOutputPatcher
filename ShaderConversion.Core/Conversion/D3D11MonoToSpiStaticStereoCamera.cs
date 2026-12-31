using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves the closed static native-stereo camera vertex/fragment pair without rewriting.</summary>
        /// <param name="program">Complete original SM4 vertex DXBC, copied before validation.</param>
        /// <param name="fragment">Complete original paired SM4 fragment DXBC, copied before validation.</param>
        /// <param name="plan">Independently qualified original native vertex metadata.</param>
        /// <param name="originalFragmentPlan">Original material-only static fragment bindings, independently qualified from metadata.</param>
        /// <returns>Typed source validation, without native values, draw services or runtime admission.</returns>
        /// <exception cref="ArgumentNullException">An argument is null, checked in parameter order.</exception>
        public static ProgramValidationResult ValidateStaticStereoCameraSource(byte[] program, byte[] fragment,
            MonoToSpiStaticStereoCameraVertexPlan plan, ProgramRetargetingPlan originalFragmentPlan)
        {
            RequireStaticStereoCameraArguments(program, fragment, plan, originalFragmentPlan);
            try
            {
                RequireStaticStereoCameraSource((byte[])program.Clone(), (byte[])fragment.Clone(), plan, originalFragmentPlan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Adds SPI eye/layer mechanics and per-eye VP/camera addresses to a proved static source pair.</summary>
        /// <param name="program">Complete original vertex DXBC, copied and not retained or modified.</param>
        /// <param name="fragment">Original paired fragment DXBC, copied for source/link proof; never rewritten.</param>
        /// <param name="plan">Independently qualified original native vertex metadata.</param>
        /// <param name="originalFragmentPlan">Original static material-only fragment binding proof.</param>
        /// <returns>Caller-owned converted vertex bytes and final instruction evidence, or rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">An argument is null, checked in parameter order.</exception>
        /// <remarks>Preserves every original arithmetic instruction, object/inverse word and output, including the
        /// unconsumed camera-derived output. The native stereo slot becomes UnityStereoViewBuffer1056: VP[2] at512
        /// with64-byte stride and camera.xyz[2] at1024 with16-byte stride. Source first-eye addresses gain explicit eye
        /// indexing. Original native values, whole-group words/precedence/lifetime, paired-eye instance mapping and
        /// OPTIONS3 layer delivery remain unfulfilled caller obligations. Preserve original variants and append separate
        /// variants. Calls share no mutable state; do not mutate source arrays during their copies.</remarks>
        public static StageConversionResult ConvertStaticStereoCamera(byte[] program, byte[] fragment,
            MonoToSpiStaticStereoCameraVertexPlan plan, ProgramRetargetingPlan originalFragmentPlan)
        {
            RequireStaticStereoCameraArguments(program, fragment, plan, originalFragmentPlan);
            try
            {
                var data = (byte[])program.Clone(); var pixel = (byte[])fragment.Clone();
                var source = RequireStaticStereoCameraSource(data, pixel, plan, originalFragmentPlan);
                var stage = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0]);
                var converted = D3D11ProgramRetargeter.Convert(data, stage);
                if (!converted.Success) return converted;
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in source.Instructions)
                    if (instruction.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == 1)) changed.Add(instruction.Offset);
                return RewriteStaticStereoCameraAddresses(converted, source.Instructions.Length, changed);
            }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static void RequireStaticStereoCameraArguments(byte[] program, byte[] fragment,
            MonoToSpiStaticStereoCameraVertexPlan plan, ProgramRetargetingPlan originalFragmentPlan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (originalFragmentPlan == null) throw new ArgumentNullException(nameof(originalFragmentPlan));
        }

        private static Shader RequireStaticStereoCameraSource(byte[] vertex, byte[] fragment,
            MonoToSpiStaticStereoCameraVertexPlan plan, ProgramRetargetingPlan pixelPlan)
        {
            RequireValid(plan.Buffers.Count == 2 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(new[] { 0, 1 }),
                "Static stereo camera requires its complete ordered source slots");
            foreach (var buffer in plan.Buffers)
            {
                Require(buffer.Rows == (buffer.Register == 0 ? 11 : 68), "Unqualified static stereo camera source buffer size");
                var readableMasks = Enumerable.Range(0, buffer.Rows).Select(r => buffer.Register == 0 ? r < 4 ? 15 : r < 7 ? 7 : 0
                    : r >= 24 && r <= 27 ? 15 : r == 64 ? 7 : 0);
                RequireValid(buffer.ReadableMasks != null && buffer.ReadableMasks.SequenceEqual(readableMasks),
                    "Static stereo camera requires exact original object, inverse, first-eye VP and camera masks");
            }
            Require(pixelPlan.Stage == 0 && !pixelPlan.StereoInstancing && !pixelPlan.ForwardEye
                && pixelPlan.StereoBuffer == null && pixelPlan.StereoRows.Count == 0 && pixelPlan.EyeLocations.Count == 0
                && pixelPlan.PerEyeScalarTail == null && pixelPlan.SignedScalarInputRanges.Count == 0
                && pixelPlan.ObjectInstancing == null && pixelPlan.InstanceStage == null && pixelPlan.ProceduralParticle == null
                && pixelPlan.Buffers.Count == 1 && pixelPlan.Buffers[0] != null && pixelPlan.Buffers[0].Register == 0
                && pixelPlan.Buffers[0].Rows == 6 && pixelPlan.Buffers[0].ReadableMasks != null
                && pixelPlan.Buffers[0].ReadableMasks.SequenceEqual(new[] { 0, 0, 15, 3, 15, 15 })
                && pixelPlan.Textures.Count == 1 && pixelPlan.Textures[0] != null && pixelPlan.Textures[0].Register == 0
                && pixelPlan.Textures[0].Dimension == 3 && !pixelPlan.Textures[0].StereoArray
                && pixelPlan.Samplers.SequenceEqual(new[] { 0 }), "Unqualified static stereo camera original fragment bindings");
            var vertexPlan = new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, fragment, pixelPlan);
            if (!link.Success) throw new UnsupportedProgramException(string.Join("; ", link.Diagnostics), link.RejectionKind);
            var sections = ParseContainer(vertex); var pixelSections = ParseContainer(fragment);
            Require(sections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" })
                && pixelSections.Select(s => s.Tag).SequenceEqual(new[] { "ISGN", "OSGN", "SHDR" }),
                "Static stereo camera source excludes feature flags and other container sections");
            var source = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            var pixel = DecodeShader(DxbcProgramModel.ShaderSection(pixelSections).Data);
            Require(source.Version == 0x10040 && source.Instructions.Select(i => i.Opcode).SequenceEqual(new[] {
                89, 89, 95, 95, 95, 101, 103, 101, 101, 101, 104, 54, 56, 50, 50, 0, 50, 56, 50, 50, 50,
                54, 0, 16, 68, 56, 16, 16, 16, 16, 68, 56, 62 })
                && pixel.Version == 0x40 && pixel.Instructions.Select(i => i.Opcode).SequenceEqual(new[] {
                89, 90, 88, 98, 98, 101, 104, 16, 68, 56, 16, 52, 50, 69, 56, 50, 56, 54, 56, 62 }),
                "Unqualified static stereo camera original arithmetic/model");
            RequireStaticStereoCameraSignature(DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data),
                new[] { "POSITION", "TEXCOORD", "NORMAL" }, new uint[] { 0, 0, 0 }, new uint[] { 0, 0, 0 },
                new[] { 15, 3, 7 }, new[] { 15, 3, 7 });
            var names = new[] { "TEXCOORD", "SV_POSITION", "TEXCOORD", "TEXCOORD", "NORMAL" };
            var indices = new uint[] { 0, 0, 1, 2, 0 }; var systems = new uint[] { 0, 1, 0, 0, 0 };
            var masks = new[] { 3, 15, 15, 7, 7 };
            RequireStaticStereoCameraSignature(DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data),
                names, indices, systems, masks, new[] { 12, 0, 0, 8, 8 });
            RequireStaticStereoCameraSignature(DecodeSignature(pixelSections.Single(s => s.Tag == "ISGN").Data),
                names, indices, systems, masks, new[] { 3, 0, 0, 0, 7 });
            RequireStaticStereoCameraSignature(DecodeSignature(pixelSections.Single(s => s.Tag == "OSGN").Data),
                new[] { "SV_Target" }, new uint[] { 0 }, new uint[] { 0 }, new[] { 15 }, new[] { 0 });
            RequireStaticStereoCameraReads(source, plan.Buffers, new[] { 7, 65 });
            RequireStaticStereoCameraReads(pixel, new[] { new ConstantBufferSlot(0, 6, new[] { 0, 0, 15, 3, 7, 15 }) }, new[] { 6 });
            return source;
        }

        private static void RequireStaticStereoCameraSignature(SignatureElement[] signature, string[] names,
            uint[] indices, uint[] systems, int[] masks, int[] usedMasks)
        {
            Require(signature.Length == names.Length && signature.Select(s => s.Name).SequenceEqual(names)
                && signature.Select(s => s.SemanticIndex).SequenceEqual(indices) && signature.Select(s => s.SystemValue).SequenceEqual(systems)
                && signature.Select(s => s.Register).SequenceEqual(Enumerable.Range(0, names.Length).Select(r => (uint)r))
                && signature.Select(s => s.Mask).SequenceEqual(masks) && signature.Select(s => s.UsedMask).SequenceEqual(usedMasks)
                && signature.All(s => s.ComponentType == 3), "Unqualified static stereo camera original signature");
        }

        private static void RequireStaticStereoCameraReads(Shader shader, IReadOnlyList<ConstantBufferSlot> buffers, int[] prefixes)
        {
            var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
            Require(declarations.Length == prefixes.Length, "Unqualified static stereo camera declarations");
            for (int i = 0; i < prefixes.Length; i++)
                Require((declarations[i].Words[0] & 0x800) == 0 && declarations[i].Operands[0].Indices[0].Immediate == i
                    && declarations[i].Operands[0].Indices[1].Immediate == prefixes[i], "Unqualified static stereo camera static declaration prefix");
            var reads = buffers.Select(b => new int[b.Rows]).ToArray();
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)), "Relative static stereo camera source indexing is unsupported");
                if (instruction.Opcode == DclCb) continue;
                foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    RequireValid(operand.Indices.Length == 2 && operand.Indices[0].Immediate < reads.Length
                        && operand.Indices[1].Immediate < reads[operand.Indices[0].Immediate].Length, "Static stereo camera read leaves its source buffer");
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unsupported static stereo camera component selection");
                        for (int lane = 0; lane < (instruction.Opcode == Dp3 ? 3 : 4); lane++)
                            if (instruction.Opcode == Dp3 || (instruction.Operands[0].Components & 1 << lane) != 0)
                                mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    reads[operand.Indices[0].Immediate][operand.Indices[1].Immediate] |= mask;
                }
            }
            Require(buffers.All(b => reads[b.Register].SequenceEqual(b.ReadableMasks)), "Unqualified static stereo camera exact compiled read closure");
        }

        private static StageConversionResult RewriteStaticStereoCameraAddresses(StageConversionResult converted,
            int originalInstructionCount, HashSet<int> changed)
        {
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data); uint temporary = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0] - 1;
            var output = new List<Instruction>(); bool inserted = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == 1)
                {
                    var words = instruction.Words.ToArray(); words[0] |= 0x800;
                    words[instruction.Operands[0].Indices[1].WordOffset] = 66;
                    output.Add(DecodeOwnedInstruction(words)); continue;
                }
                var wordsOut = new List<uint> { instruction.Words[0] }; bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    if (!IsDeclaration(instruction.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == 1)
                    {
                        uint row = operand.Indices[1].Immediate;
                        RequireValid(row >= 24 && row <= 27 || row == 64, "Static stereo camera rewrite left its qualified source banks");
                        var address = operand.Words.ToList(); address[0] |= 3u << 25;
                        address[operand.Indices[1].WordOffset - operand.Start] = row == 64 ? 64 : 32 + row - 24;
                        address.AddRange(row == 64 ? Register(Temp, temporary, false) : new uint[] { 0x10001a, temporary });
                        wordsOut.AddRange(address); edited = true;
                    }
                    else wordsOut.AddRange(operand.Words);
                }
                wordsOut.AddRange(instruction.Suffix);
                if (edited) wordsOut[0] = wordsOut[0] & 0x00ffffffu | (uint)wordsOut.Count << 24;
                output.Add(edited ? DecodeOwnedInstruction(wordsOut.ToArray()) : instruction);
                if (!inserted && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, temporary))
                {
                    output.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100022, temporary },
                        Register(Temp, temporary, false), new uint[] { 0x4001, 2 } })); inserted = true;
                }
            }
            RequireValid(inserted, "Missing generated static stereo camera eye initialization");
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, output)) : s).ToArray());
            var validation = D3D11ProgramValidator.Validate(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(bytes);
            if (!validation.Success) return new StageConversionResult(null, null, validation.Diagnostics.ToArray(), validation.RejectionKind);
            var final = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(bytes)).Data);
            foreach (var operand in final.Instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                .Where(o => o.Kind == Cb && o.Indices[0].Immediate == 1))
            {
                uint row = operand.Indices[1].Immediate; var relative = operand.Indices[1].Relative;
                RequireValid(relative != null && IsRegister(relative, Temp, temporary) && relative.Selection == 2
                    && relative.Components == (row == 64 ? 0 : 1) && (row == 64 || row >= 32 && row <= 35)
                    && row + (row == 64 ? 1u : 4u) < 66, "Static stereo camera final address does not cover both exact eyes");
            }
            var report = converted.Report;
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(o => o).ToArray());
            report.UnchangedOriginalInstructionCount = originalInstructionCount - changed.Count; report.InsertedInstructionCount++;
            RequireValid(final.Instructions.Length == report.OriginalInstructionCount + report.InsertedInstructionCount
                && report.UnchangedOriginalInstructionCount + report.ChangedOriginalInstructionOffsets.Count == originalInstructionCount,
                "Static stereo camera final report differs from final DXBC");
            return new StageConversionResult(bytes, report, new string[0]);
        }
    }
}
