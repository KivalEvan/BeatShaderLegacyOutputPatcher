using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    public static partial class D3D11MonoToSpiRetargeter
    {
        /// <summary>Converts the closed original SM4 additive plain/soft vertex layouts while preserving all arithmetic.</summary>
        /// <param name="program">Original DXBC, copied before validation and not retained.</param>
        /// <param name="plan">Independently proved original material/native binding metadata.</param>
        /// <returns>Caller-owned SPI bytes and final instruction evidence, or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">Program or plan is null.</exception>
        /// <remarks>Only VP and soft V addresses plus eye/layer plumbing change. Material80, Camera144 and Draw176
        /// words remain original. Native1056 VP[2] at512 and soft V[2] at256 use64-byte eye strides.
        /// Source depth/camera equivalence, all source words/lifetimes, transparent ordering, same-eye delivery and
        /// runtime admission remain unfulfilled. Concurrent calls are independent.</remarks>
        public static StageConversionResult ConvertAdditive(byte[] program, MonoToSpiAdditiveVertexPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try
            {
                var source = (byte[])program.Clone(); var shader = RequireAdditiveVertex(source, plan);
                var stagePlan = AdditiveVertexSourcePlan(plan, true);
                var converted = D3D11ProgramRetargeter.Convert(source, stagePlan);
                if (!converted.Success) return converted;
                var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets);
                foreach (var instruction in shader.Instructions)
                    if (instruction.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == plan.ViewProjectionBuffer))
                        changed.Add(instruction.Offset);
                return RewriteMatrixAddresses(converted, plan.ViewProjectionBuffer, plan.SoftParticles, shader.Instructions.Length, changed);
            }
            catch (UnsupportedProgramException exception)
            { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        /// <summary>Proves one exact original additive selector pair, including genuine consumed vertex writes.</summary>
        /// <param name="vertex">Original vertex DXBC, copied during validation.</param>
        /// <param name="fragment">Original fragment DXBC, copied during validation.</param>
        /// <param name="vertexPlan">Original plain/soft metadata and component domain.</param>
        /// <param name="fragmentPlan">Independently proved original material/camera/resources; must be MONO.</param>
        /// <param name="multiply">True only for the qualified original One/OneMinusSrcAlpha additive-multiply pass.</param>
        /// <returns>Typed complete source proof or rejection; no rewriting or native value production.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        /// <remarks>Preserve original variants and separately convert soft depth sampling to an eye slice. This proof
        /// cannot establish source draw, matrix/camera/depth producers, transparent pass scheduling or runtime admission.</remarks>
        public static ProgramValidationResult ValidateAdditiveSource(byte[] vertex, byte[] fragment,
            MonoToSpiAdditiveVertexPlan vertexPlan, ProgramRetargetingPlan fragmentPlan, bool multiply)
            => ValidateAdditiveSource(vertex, fragment, vertexPlan, fragmentPlan, multiply, vertexAlphaCoverage: false);

        // Same native vertex/depth ABI, distinct untinted fragment input domain.
        internal static ProgramValidationResult ValidateAdditiveSource(byte[] vertex, byte[] fragment,
            MonoToSpiAdditiveVertexPlan vertexPlan, ProgramRetargetingPlan fragmentPlan, bool multiply, bool vertexAlphaCoverage)
        {
            if (vertex == null) throw new ArgumentNullException(nameof(vertex));
            if (fragment == null) throw new ArgumentNullException(nameof(fragment));
            if (vertexPlan == null) throw new ArgumentNullException(nameof(vertexPlan));
            if (fragmentPlan == null) throw new ArgumentNullException(nameof(fragmentPlan));
            try
            {
                RequireAdditiveVertex((byte[])vertex.Clone(), vertexPlan);
                Require(fragmentPlan.Stage == 0 && !fragmentPlan.StereoInstancing, "Additive source fragment plan must be original MONO");
                if (vertexAlphaCoverage)
                {
                    Require(multiply, "Vertex-alpha particle requires premultiplied blend state");
                    if (!vertexPlan.SoftParticles) Require(fragmentPlan.Buffers.Count == 0, "Plain vertex-alpha particle has no fragment constant bank");
                }
                if (!vertexAlphaCoverage || vertexPlan.SoftParticles)
                {
                    int[] materialMasks = { 0, 0, vertexAlphaCoverage ? 0 : 15, 0, vertexPlan.SoftParticles ? 1 : 0 };
                    Require(fragmentPlan.Buffers.Count == (vertexPlan.SoftParticles ? 2 : 1)
                        && fragmentPlan.Buffers[0].Register == 0 && fragmentPlan.Buffers[0].Rows == 5
                        && fragmentPlan.Buffers[0].ReadableMasks != null && fragmentPlan.Buffers[0].ReadableMasks.SequenceEqual(materialMasks)
                        && (!vertexPlan.SoftParticles || fragmentPlan.Buffers[1].Register == 1 && fragmentPlan.Buffers[1].Rows == 9
                            && fragmentPlan.Buffers[1].ReadableMasks != null && fragmentPlan.Buffers[1].ReadableMasks.SequenceEqual(Enumerable.Range(0, 9).Select(r => r == 7 ? 12 : 0))),
                        "Unqualified original particle fragment buffer domain");
                }
                var data = (byte[])fragment.Clone(); var sections = ParseContainer(data); ValidateChecksum(data);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                int[] opcodes = vertexAlphaCoverage
                    ? vertexPlan.SoftParticles
                        ? new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 14, 69, 50, 14, 0, 56, 56, 69, 54, 56, 56, 62 }
                        : new[] { 90, 88, 98, 98, 101, 104, 69, 56, 56, 62 }
                    : vertexPlan.SoftParticles ? multiply
                    ? new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 14, 69, 50, 14, 0, 56, 56, 69, 56, 0, 56, 15, 56, 0, 62 }
                    : new[] { 89, 89, 90, 90, 88, 88, 98, 98, 98, 101, 104, 14, 69, 50, 14, 0, 56, 56, 54, 0, 56, 69, 56, 54, 54, 62 }
                    : multiply ? new[] { 89, 90, 88, 98, 98, 101, 104, 69, 56, 0, 56, 0, 15, 56, 62 }
                    : new[] { 89, 90, 88, 98, 98, 101, 104, 0, 56, 69, 56, 54, 54, 62 };
                Require(shader.Version == 0x40 && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes),
                    "Unqualified additive original fragment arithmetic/model cohort");
                RequireAdditiveReads(shader, fragmentPlan.Buffers, vertexPlan.SoftParticles ? new[] { 5, 8 }
                    : vertexAlphaCoverage ? Array.Empty<int>() : new[] { 3 });
                return D3D11ProgramRetargeter.ValidateOriginalParticleLink(vertex, AdditiveVertexSourcePlan(vertexPlan, false), data, fragmentPlan);
            }
            catch (UnsupportedProgramException exception)
            { return new ProgramValidationResult(exception.Kind, new[] { exception.Message }); }
        }

        private static ProgramRetargetingPlan AdditiveVertexSourcePlan(MonoToSpiAdditiveVertexPlan plan, bool spi) =>
            new ProgramRetargetingPlan(1, plan.Buffers, new TextureSlot[0], new int[0], new BufferScalarLocation[0], null,
                new StereoRowMapping[0], stereoInstancing: spi);

        private static Shader RequireAdditiveVertex(byte[] program, MonoToSpiAdditiveVertexPlan plan)
        {
            int count = plan.SoftParticles ? 4 : 3;
            Require(plan.Buffers.Count == count && plan.Buffers.All(b => b != null)
                && plan.Buffers.Select(b => b.Register).SequenceEqual(Enumerable.Range(0, count)), "Unqualified additive original vertex slots");
            foreach (var b in plan.Buffers)
            {
                int rows = b.Register == 0 ? 5 : b.Register == plan.ObjectToWorldBuffer ? 11 : b.Register == plan.ViewProjectionBuffer ? 23 : 9;
                Require(b.Rows == rows && b.ReadableMasks != null && b.ReadableMasks.SequenceEqual(Enumerable.Range(0, rows).Select(r =>
                    b.Register == 0 ? r == 3 ? 15 : 0 : b.Register == plan.ObjectToWorldBuffer ? r < 4 ? 15 : 0
                    : b.Register == plan.ViewProjectionBuffer ? r >= 17 && r <= 20 ? 15 : plan.SoftParticles && r >= 9 && r <= 12 ? 4 : 0
                    : r == 5 ? 1 : 0)), "Unqualified additive original vertex size/read masks");
            }
            var sections = ParseContainer(program); ValidateChecksum(program); var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            int[] opcodes = plan.SoftParticles
                ? new[] { 89, 89, 89, 89, 95, 95, 95, 103, 101, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 54, 54, 50, 56, 50, 50, 50, 54, 56, 56, 56, 54, 0, 62 }
                : new[] { 89, 89, 89, 95, 95, 95, 103, 101, 101, 104, 56, 50, 50, 0, 56, 50, 50, 50, 54, 50, 62 };
            Require(shader.Version == 0x10040 && shader.Instructions.Select(i => i.Opcode).SequenceEqual(opcodes)
                && DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data).All(s => s.SystemValue == 0),
                "Unqualified additive original static vertex arithmetic/model/inputs");
            RequireAdditiveReads(shader, plan.Buffers, plan.SoftParticles ? new[] { 4, 6, 4, 21 } : new[] { 4, 4, 21 });
            return shader;
        }

        private static void RequireAdditiveReads(Shader shader, IReadOnlyList<ConstantBufferSlot> buffers, int[] prefixes)
        {
            var declarations = shader.Instructions.Where(i => i.Opcode == DclCb).ToArray();
            Require(declarations.Length == prefixes.Length && buffers.Count == prefixes.Length, "Unqualified additive source buffer declarations");
            for (int i = 0; i < prefixes.Length; i++)
                Require((declarations[i].Words[0] & 0x800) == 0 && declarations[i].Operands[0].Indices.Length == 2
                    && declarations[i].Operands[0].Indices[0].Immediate == i && declarations[i].Operands[0].Indices[1].Immediate == prefixes[i],
                    "Unqualified additive source static declaration prefix");
            var reads = buffers.Select(b => new int[b.Rows]).ToArray();
            foreach (var instruction in shader.Instructions)
            {
                Require(instruction.Operands.All(o => o.Indices.All(i => i.Relative == null)), "Relative additive source indexing is unsupported");
                if (instruction.Opcode == DclCb) continue;
                foreach (var operand in instruction.Operands.Where(o => o.Kind == Cb))
                {
                    RequireValid(operand.Indices.Length == 2 && operand.Indices[0].Immediate < reads.Length
                        && operand.Indices[1].Immediate < reads[operand.Indices[0].Immediate].Length, "Additive read leaves original buffer");
                    int mask = 0;
                    if (operand.Selection == 2) mask = 1 << operand.Components;
                    else
                    {
                        Require(operand.Selection == 1, "Unsupported additive source component selection");
                        for (int lane = 0; lane < 4; lane++)
                            if ((instruction.Operands[0].Components & (1 << lane)) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3);
                    }
                    reads[operand.Indices[0].Immediate][operand.Indices[1].Immediate] |= mask;
                }
            }
            Require(buffers.All(b => b.ReadableMasks != null && reads[b.Register].SequenceEqual(b.ReadableMasks)),
                "Unqualified additive exact original component-read closure");
        }
    }
}
