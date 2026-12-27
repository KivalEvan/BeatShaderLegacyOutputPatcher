using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Proves an exact original native-time texture selector pair without rewriting.</summary>
        /// <param name="vertex">Original vertex DXBC, copied during validation.</param>
        /// <param name="fragment">Original paired fragment DXBC, copied during validation.</param>
        /// <param name="plan">Independently qualified original metadata.</param>
        /// <returns>Typed source proof or rejection; no native input values are supplied.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateNativeTimeTextureSource(byte[] vertex, byte[] fragment,
            MonoToSpiNativeTimeTexturePlan plan)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                RequireNativeTimeTextureSource((byte[])vertex.Clone(), (byte[])fragment.Clone(), plan);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        /// <summary>Appends SPI mechanics to an exact static native-time texture vertex program.</summary>
        /// <param name="vertex">Original vertex DXBC, copied before validation.</param>
        /// <param name="fragment">Original paired fragment DXBC, copied before validation.</param>
        /// <param name="plan">Independently qualified original metadata and interface layout.</param>
        /// <returns>Caller-owned converted bytes and final evidence, or rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        /// <remarks>Reuses the unchanged static matrix converter after genuine source read, producer
        /// and fragment-link proof. Only VP indexing and eye/layer plumbing change. Native1056
        /// VP[2] at512 uses64-byte eye strides. Time144, Draw176, all material words, texture samples
        /// and arithmetic remain original. Native producers, variant selection, scheduling,
        /// layer delivery and runtime admission remain unfulfilled. Calls share no mutable state;
        /// do not mutate input bytes while their copies are made.</remarks>
        public static StageConversionResult ConvertNativeTimeTexture(byte[] vertex, byte[] fragment,
            MonoToSpiNativeTimeTexturePlan plan)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                var source = (byte[])vertex.Clone();
                RequireNativeTimeTextureSource(source, (byte[])fragment.Clone(), plan);
                var result = Convert(source, new MonoToSpiVertexPlan(plan.Buffers, 0, 1));
                if (!result.Success) return result;
                var valid = D3D11ProgramValidator.Validate(result.Program);
                if (valid.Success) valid = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(result.Program);
                return valid.Success ? result : new StageConversionResult(null, null, valid.Diagnostics.ToArray(), valid.RejectionKind);
            }
            catch (UnsupportedProgramException error)
            { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static void RequireNativeTimeTextureSource(byte[] vertex, byte[] fragment, MonoToSpiNativeTimeTexturePlan plan)
        {
            var expected = new[] {
                new ConstantBufferSlot(0, 11, Enumerable.Range(0, 11).Select(r => r < 4 ? 15 : 0)),
                new ConstantBufferSlot(1, 23, Enumerable.Range(0, 23).Select(r => r >= 17 && r <= 20 ? 15 : 0))
            };
            Require(plan.Buffers.Count == 2 && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(new[] { 0, 1 })
                && plan.Buffers.All(b => b.Rows == expected[b.Register].Rows && b.ReadableMasks != null
                    && b.ReadableMasks.SequenceEqual(expected[b.Register].ReadableMasks)),
                "Unqualified native-time texture original vertex slots/sizes/masks");
            var pixelMasks = plan.PreservesVertexColor ? new[] { 0, 0, 7, 15, 15, 15, 15, 15 }
                : new[] { 0, 0, 0, 7, 3, 3, 3, 15 };
            var pixels = new[] { new ConstantBufferSlot(0, 8, pixelMasks),
                new ConstantBufferSlot(1, 9, new[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }) };
            var vertexPlan = new ProgramRetargetingPlan(1, expected, new TextureSlot[0], new int[0],
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var pixelPlan = new ProgramRetargetingPlan(0, pixels,
                Enumerable.Range(0, plan.PreservesVertexColor ? 3 : 2).Select(i => new TextureSlot(i, 3)),
                plan.PreservesVertexColor ? new[] { 1, 0, 2 } : new[] { 0, 1 },
                new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            var link = D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, vertexPlan, fragment, pixelPlan);
            if (!link.Success) throw new UnsupportedProgramException(string.Join("; ", link.Diagnostics), link.RejectionKind);
            var vertexSections = ParseContainer(vertex); var pixelSections = ParseContainer(fragment);
            Require(vertexSections.All(s => s.Tag != "SFI0") && pixelSections.All(s => s.Tag != "SFI0"),
                "Native-time texture source must not contain pre-existing feature flags");
            var vs = DecodeShader(DxbcProgramModel.ShaderSection(vertexSections).Data);
            var ps = DecodeShader(DxbcProgramModel.ShaderSection(pixelSections).Data);
            int[] vertexOps = plan.PreservesVertexColor
                ? new[] { 89, 89, 95, 95, 95, 103, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 54, 54, 54, 62 }
                : new[] { 89, 89, 95, 95, 103, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 54, 54, 62 };
            int[] pixelOps = plan.PreservesVertexColor
                ? new[] { 89, 89, 90, 90, 90, 88, 88, 88, 98, 101, 104, 50, 50, 69, 56, 50, 50, 50, 69, 56, 56, 56, 50, 69, 56, 62 }
                : new[] { 89, 89, 90, 90, 88, 88, 98, 101, 104, 56, 0, 50, 69, 56, 50, 69, 56, 56, 56, 62 };
            Require(vs.Version == 0x10040 && ps.Version == 0x40
                && vs.Instructions.Select(i => i.Opcode).SequenceEqual(vertexOps)
                && ps.Instructions.Select(i => i.Opcode).SequenceEqual(pixelOps),
                "Unqualified native-time texture original model/arithmetic cohort");
            var samples = ps.Instructions.Where(i => i.Opcode == 69).ToArray();
            int[] resourceOrder = plan.PreservesVertexColor ? new[] { 0, 1, 2 } : new[] { 1, 0 };
            int[] samplerOrder = plan.PreservesVertexColor ? new[] { 1, 0, 2 } : new[] { 1, 0 };
            Require(samples.Length == resourceOrder.Length && samples.Select((sample, i) =>
                sample.Operands[2].Kind == Resource && sample.Operands[2].Indices.Length == 1
                && sample.Operands[2].Indices[0].Immediate == resourceOrder[i]
                && sample.Operands[3].Kind == Sampler && sample.Operands[3].Indices.Length == 1
                && sample.Operands[3].Indices[0].Immediate == samplerOrder[i]).All(v => v),
                "Unqualified native-time texture original sample/sampler correspondence");
            RequireNativeTimeTextureInputs(DecodeSignature(vertexSections.Single(s => s.Tag == "ISGN").Data),
                true, plan.PreservesVertexColor);
            RequireNativeTimeTextureInputs(DecodeSignature(pixelSections.Single(s => s.Tag == "ISGN").Data),
                false, plan.PreservesVertexColor);
            var outputs = DecodeSignature(vertexSections.Single(s => s.Tag == "OSGN").Data);
            string[] names = plan.PreservesVertexColor ? new[] { "SV_POSITION", "COLOR", "TEXCOORD" } : new[] { "SV_POSITION", "TEXCOORD" };
            Require(outputs.Length == names.Length && outputs.Select(s => s.Name).SequenceEqual(names)
                && outputs.Select(s => s.Register).SequenceEqual(Enumerable.Range(0, names.Length).Select(i => (uint)i))
                && outputs.All(s => s.Mask == 15 && s.UsedMask == 0 && s.ComponentType == 3
                    && s.SystemValue == (s.Name == "SV_POSITION" ? 1 : 0) && s.SemanticIndex == (s.Name == "TEXCOORD" ? 1 : 0)),
                "Unqualified native-time texture original outputs");
            var targets = DecodeSignature(pixelSections.Single(s => s.Tag == "OSGN").Data);
            Require(targets.Length == 1 && targets[0].Name == "SV_Target" && targets[0].Register == 0
                && targets[0].SemanticIndex == 0 && targets[0].SystemValue == 0 && targets[0].ComponentType == 3
                && targets[0].Mask == 15 && targets[0].UsedMask == 0, "Unqualified native-time texture fragment target");
            RequireNativeTimeTextureReads(vs, expected, new[] { 4, 21 });
            RequireNativeTimeTextureReads(ps, pixels, new[] { 8, 1 });
            RequireNativeTimeTextureProducer(vs, plan.PreservesVertexColor);
        }

        private static void RequireNativeTimeTextureInputs(SignatureElement[] inputs, bool vertex, bool color)
        {
            string[] names = vertex ? new[] { "POSITION", "COLOR", "TEXCOORD" }
                : color ? new[] { "SV_POSITION", "COLOR", "TEXCOORD" } : new[] { "SV_POSITION", "TEXCOORD" };
            int[] masks = vertex ? new[] { 7, color ? 15 : 0, 3 } : color ? new[] { 0, 0, 3 } : new[] { 0, 3 };
            Require(inputs.Length == names.Length && inputs.Select((s, i) => s.Name == names[i] && s.Register == i
                && s.Mask == 15 && s.UsedMask == masks[i] && s.ComponentType == 3
                && s.SystemValue == (!vertex && i == 0 ? 1 : 0)
                && s.SemanticIndex == (!vertex && s.Name == "TEXCOORD" ? 1 : 0)).All(v => v),
                "Unqualified native-time texture original consumed signatures");
        }

        private static void RequireNativeTimeTextureReads(Shader shader, IReadOnlyList<ConstantBufferSlot> buffers, int[] prefixes)
        {
            var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
            Require(declarations.Length == prefixes.Length, "Unqualified native-time texture CB declarations");
            for (int i = 0; i < prefixes.Length; i++)
                Require((declarations[i].Words[0] & 0x800) == 0 && declarations[i].Operands[0].Indices.Length == 2
                    && declarations[i].Operands[0].Indices[0].Immediate == i && declarations[i].Operands[0].Indices[1].Immediate == prefixes[i],
                    "Unqualified native-time texture static CB prefix");
            var reads = buffers.Select(b => new int[b.Rows]).ToArray();
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)),
                    "Relative native-time texture source indexing is unsupported");
                if (instruction.Opcode == DclCb) continue;
                foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    RequireValid(operand.Indices.Length == 2 && operand.Indices[0].Immediate < reads.Length
                        && operand.Indices[1].Immediate < reads[operand.Indices[0].Immediate].Length,
                        "Native-time texture source read leaves its original buffer");
                    int mask = operand.Selection == 2 ? 1 << operand.Components : 0;
                    if (operand.Selection != 2)
                    {
                        Require(operand.Selection == 1, "Unqualified native-time texture source component selection");
                        for (int lane = 0; lane < 4; lane++)
                            if ((instruction.Operands[0].Components & 1 << lane) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    reads[operand.Indices[0].Immediate][operand.Indices[1].Immediate] |= mask;
                }
            }
            Require(buffers.All(b => reads[b.Register].SequenceEqual(b.ReadableMasks)),
                "Unqualified native-time texture exact compiled component-read closure");
        }

        private static void RequireNativeTimeTextureProducer(Shader shader, bool color)
        {
            var nodes = new Dictionary<Tuple<string, int, int, int>, int>();
            int Node(string op, int a = 0, int b = 0, int c = 0)
            {
                var key = Tuple.Create(op, a, b, c);
                if (!nodes.TryGetValue(key, out int id)) { id = nodes.Count + 1; nodes.Add(key, id); }
                return id;
            }
            var values = new Dictionary<Tuple<int, uint, int>, int>();
            int MeshInput(uint register, int lane) => Node("in:" + register + ":" + lane);
            int Buffer(uint slot, uint row, int lane) => Node("cb:" + slot + ":" + row + ":" + lane);
            int Read(Operand o, int lane)
            {
                int component = o.Kind == Immediate32 && o.Selection == 0 ? lane : o.Selection == 2 ? o.Components : o.Components >> (2 * lane) & 3;
                Require(o.Modifier == 0, "Unqualified native-time texture vertex source modifier");
                if (o.Kind == Input && o.Indices.Length == 1) return MeshInput(o.Indices[0].Immediate, component);
                if (o.Kind == Cb && o.Indices.Length == 2) return Buffer(o.Indices[0].Immediate, o.Indices[1].Immediate, component);
                if (o.Kind == Immediate32) return Node("bits:" + o.Literals[(o.Words[0] & 3) == 1 ? 0 : component]);
                Require(o.Kind == Temp && o.Indices.Length == 1
                    && values.ContainsKey(Tuple.Create(Temp, o.Indices[0].Immediate, component)),
                    "Native-time texture vertex temporary has no genuine producer");
                return values[Tuple.Create(Temp, o.Indices[0].Immediate, component)];
            }
            foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && i.Opcode != Ret))
            {
                Require((instruction.Words[0] & 0x00fff800) == 0, "Unqualified native-time texture vertex arithmetic controls");
                var dest = instruction.Operands[0]; var result = new int[4];
                Require((dest.Kind == Temp || dest.Kind == Output) && dest.Indices.Length == 1 && dest.Selection == 0,
                    "Unqualified native-time texture vertex destination");
                for (int lane = 0; lane < 4; lane++) if ((dest.Components & 1 << lane) != 0)
                {
                    int a = Read(instruction.Operands[1], lane);
                    result[lane] = instruction.Opcode == Mov ? a : Node(instruction.Opcode == Mul ? "mul" : instruction.Opcode == Mad ? "mad" : "add",
                        a, Read(instruction.Operands[2], lane), instruction.Opcode == Mad ? Read(instruction.Operands[3], lane) : 0);
                }
                for (int lane = 0; lane < 4; lane++) if ((dest.Components & 1 << lane) != 0)
                    values[Tuple.Create(dest.Kind, dest.Indices[0].Immediate, lane)] = result[lane];
            }
            int Written(uint register, int lane)
            {
                Require(values.TryGetValue(Tuple.Create(Output, register, lane), out int value),
                    "Native-time texture vertex output has no genuine write");
                return value;
            }
            var world = Enumerable.Range(0, 4).Select(c => Node("add", Node("mad", Buffer(0, 2, c), MeshInput(0, 2),
                Node("mad", Buffer(0, 0, c), MeshInput(0, 0), Node("mul", MeshInput(0, 1), Buffer(0, 1, c)))), Buffer(0, 3, c))).ToArray();
            for (int c = 0; c < 4; c++)
                Require(Written(0, c) == Node("mad", Buffer(1, 20, c), world[3], Node("mad", Buffer(1, 19, c), world[2],
                    Node("mad", Buffer(1, 17, c), world[0], Node("mul", world[1], Buffer(1, 18, c))))),
                    "Unproved native-time texture original object/VP producer");
            uint uv = color ? 2u : 1u;
            for (int c = 0; c < 4; c++)
            {
                Require(Written(uv, c) == (c < 2 ? MeshInput(2, c) : Node("bits:0")), "Unproved native-time texture original UV/zero producer");
                if (color) Require(Written(1, c) == MeshInput(1, c), "Unproved native-time texture independent full COLOR producer");
            }
        }
    }
}
