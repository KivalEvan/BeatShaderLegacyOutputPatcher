using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Explicit opt-in repair. Complete source/cohort replay remains in the paired entry point.
    internal static class D3D11OriginalTwoElementArrayBoundsRepair
    {
        internal sealed class Witness
        {
            internal readonly int Register, FirstRow, Mask, ReadOffset, TemporaryDeclarationOffset;
            internal readonly int MaxOffset, AddOffset, ConditionRegister, ValueRegister;
            internal readonly string OriginalSha256, GeneratedSha256;
            internal readonly IReadOnlyList<uint> OriginalReadWords, ReplacementReadWords, AddWords, MaxWords;
            internal readonly IReadOnlyList<int> DirectReadOffsets;
            internal readonly OriginalConstantBufferViewRead OriginalViewRead;
            private readonly IReadOnlyDictionary<int, IReadOnlyList<uint>> directReadWords;
            internal readonly IReadOnlyDictionary<int, int> OriginalToGeneratedOffsets;

            internal Witness(int register, int firstRow, int mask, Instruction read, Instruction temps,
                Instruction maximum, Instruction add, int condition, int value, byte[] source, byte[] generated,
                uint[] replacement, int[] directReads, Dictionary<int, int> offsets, OriginalConstantBufferViewRead originalView)
            {
                OriginalViewRead = originalView;
                Register = register; FirstRow = firstRow; Mask = mask; ReadOffset = read.Offset;
                TemporaryDeclarationOffset = temps.Offset; MaxOffset = maximum.Offset; AddOffset = add.Offset;
                ConditionRegister = condition; ValueRegister = value;
                OriginalSha256 = Hash(source); GeneratedSha256 = Hash(generated);
                AddWords = Array.AsReadOnly(add.Words.ToArray()); MaxWords = Array.AsReadOnly(maximum.Words.ToArray());
                OriginalReadWords = Array.AsReadOnly(read.Words.ToArray());
                ReplacementReadWords = Array.AsReadOnly(replacement.ToArray());
                DirectReadOffsets = Array.AsReadOnly(directReads.ToArray());
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(generated)).Data);
                directReadWords = new System.Collections.ObjectModel.ReadOnlyDictionary<int, IReadOnlyList<uint>>(
                    directReads.ToDictionary(offset => offset, offset => (IReadOnlyList<uint>)Array.AsReadOnly(
                        shader.Instructions.Single(instruction => instruction.Offset == offset).Words.ToArray())));
                OriginalToGeneratedOffsets = new System.Collections.ObjectModel.ReadOnlyDictionary<int, int>(
                    new Dictionary<int, int>(offsets));
            }
            internal void ValidateProgram(byte[] bytes)
                => Require(Hash(bytes) == GeneratedSha256, "Bounded camera witness belongs to another complete generated program");
            internal bool AllowsDirectRead(Instruction instruction, Operand operand, int mask)
                => directReadWords.TryGetValue(instruction.Offset, out var words) && words.SequenceEqual(instruction.Words)
                    && instruction.Opcode == MovC && operand.Kind == Cb && operand.Modifier == 0
                    && operand.Selection == 1 && operand.Components == 0xe4 && operand.Indices.Length == 2
                    && operand.Indices.All(index => index.Relative == null) && operand.Indices[0].Immediate == Register
                    && (operand.Indices[1].Immediate == FirstRow || operand.Indices[1].Immediate == FirstRow + 1)
                    && mask == Mask;
        }

        // The backend must derive field and opaqueRead from complete authentic metadata and
        // PreserveWithOriginalStereoBufferViews over the complete compatible original cohort.
        // This method deliberately does not invent missing metadata or return a preservation report.
        internal static byte[] Prepare(byte[] original, Original2021StagePlan plan,
            OriginalStaticFirstEyeField field, OriginalConstantBufferViewRead opaqueRead, out Witness witness)
        {
            if (original == null || plan == null || field == null || opaqueRead == null)
                throw new ArgumentNullException();
            witness = null;
            var source = (byte[])original.Clone();
            var valid = D3D11ProgramValidator.Validate(source);
            Require(valid.Success, "Array-bounds repair requires valid original DXBC: " + string.Join("; ", valid.Diagnostics));
            Require(plan.Stage == 0 && plan.Stereo && plan.StereoBuffer == field.StereoRegister
                && !plan.BaseBuffer.HasValue && !plan.StructuredBufferRegister.HasValue
                && plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                && field.Rows == 1 && field.EyeStrideRows == 1 && field.Mask == 7,
                "Array-bounds repair requires one authenticated paired Float32x3 camera field");
            var bank = plan.Buffers.Single(buffer => buffer.Register == field.StereoRegister);
            Require(field.StereoRow >= 0 && field.StereoRow + 1 < bank.Rows
                && bank.ReadableMasks[field.StereoRow] == field.Mask
                && bank.ReadableMasks[field.StereoRow + 1] == field.Mask
                && plan.StereoBanks.Count(mapping => mapping.SourceRow == field.StereoRow
                    && mapping.TargetRow == field.StereoRow && mapping.RowCount == 2) == 1,
                "Array-bounds repair lacks complete two-element field masks");
            var sections = ParseContainer(source);
            var section = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(section.Data); var code = shader.Instructions;
            Require(shader.Version >> 16 == 0 && (shader.Version & 0xffffu) == 0x40u,
                "The narrow draft accepts original SM4 fragments only");
            var reads = code.Where(instruction => instruction.Offset == opaqueRead.InstructionOffset).ToArray();
            Require(reads.Length == 1, "Array-bounds repair has no unique original read occurrence");
            var read = reads[0]; int site = Array.IndexOf(code, read);
            Require(read.Words.SequenceEqual(opaqueRead.InstructionWords)
                && opaqueRead.Register == field.StereoRegister && opaqueRead.ReadMask == field.Mask
                && (read.Words[0] & 0x00ffffffu) == Add && read.Operands.Length == 3 && read.Suffix.Length == 0
                && IsRegister(read.Operands[0], Temp) && read.Operands[0].Selection == 0,
                "Array-bounds repair requires one exact ordinary ADD source operand");
            var matches = read.Operands.Select((operand, index) => new { operand, index }).Where(item => item.index > 0
                && item.operand.Kind == Cb && item.operand.Indices.Length == 2
                && item.operand.Indices[0].Relative == null && item.operand.Indices[0].Immediate == field.StereoRegister
                && item.operand.Indices[1].Immediate == field.StereoRow
                && item.operand.Indices[1].Relative != null).ToArray();
            Require(matches.Length == 1, "Array-bounds repair has no unique opaque paired-field ADD operand");
            var operand = matches[0].operand; int position = matches[0].index;
            Require(operand.Selection == 1 && operand.Modifier >= 0 && operand.Modifier <= 3
                && SourceMask(operand, read.Operands[0].Components) == field.Mask,
                "Array-bounds repair would consume another field lane");
            var index = operand.Indices[1].Relative;
            Require(IsRegister(index, Temp) && index.Selection == 2 && index.Modifier == 0,
                "Array-bounds repair requires unchanged scalar raw temporary bits");
            var declaration = code.Single(instruction => instruction.Opcode == DclCb
                && instruction.Operands[0].Indices[0].Immediate == field.StereoRegister);
            Require(declaration.Words.SequenceEqual(opaqueRead.DeclarationWords)
                && declaration.Operands[0].Indices[1].Immediate == opaqueRead.DeclarationRows
                && field.StereoRow + 1 < opaqueRead.DeclarationRows,
                "Array-bounds repair cannot extend the original declaration");

            // Domain evidence bounds the behavioral difference; it is not needed to
            // justify raw==0/1 bit-preservation. Keep arbitrary NaN payloads and wrap.
            var flow = DxbcStructuredControlFlow.Create(shader);
            int maxAt = UniqueDefinition(code, flow, site, index.Indices[0].Immediate, index.Components);
            var maximum = code[maxAt];
            Require((maximum.Words[0] & 0x00ffffffu) == 52 && maximum.Operands.Length == 3
                && maximum.Suffix.Length == 0 && maximum.Operands.Skip(1).All(value =>
                    IsRegister(value, Temp) && value.Selection == 2 && value.Modifier == 0),
                "Array-bounds repair requires its exact unsaturated MAX reaching definition");
            var a = maximum.Operands[1]; var b = maximum.Operands[2];
            int addAt = UniqueDefinition(code, flow, maxAt, a.Indices[0].Immediate, a.Components);
            Require(addAt == UniqueDefinition(code, flow, maxAt, b.Indices[0].Immediate, b.Components),
                "Array-bounds repair MAX inputs do not share one ADD producer");
            var add = code[addAt];
            Require((add.Words[0] & 0x00ffffffu) == Add && add.Operands.Length == 3 && add.Suffix.Length == 0
                && IsRegister(add.Operands[0], Temp) && add.Operands[0].Selection == 0
                && a.Indices[0].Immediate == b.Indices[0].Immediate
                && add.Operands[0].Indices[0].Immediate == a.Indices[0].Immediate
                && a.Components != b.Components
                && (add.Operands[0].Components & (1 << a.Components | 1 << b.Components))
                    == (1 << a.Components | 1 << b.Components)
                && add.Operands.Skip(1).All(value => value.Modifier == 2),
                "Array-bounds repair requires the original ABS-plus-ABS floating ADD producer");

            var temporaries = code.Where(instruction => instruction.Opcode == DclTemps).ToArray();
            Require(temporaries.Length == 1 && temporaries[0].Words.Length == 2
                && temporaries[0].Words[0] == (2u << 24 | DclTemps)
                && temporaries[0].Suffix.Length == 1 && temporaries[0].Suffix[0] <= 4094,
                "Array-bounds repair has no two fresh temporary registers");
            var temps = temporaries[0]; uint condition = temps.Suffix[0], selected = condition + 1;
            var output = new List<uint> { shader.Version, 0u };
            var offsets = new Dictionary<int, int>(); var directReads = new List<int>(); uint[] replacement = null;
            foreach (var instruction in code)
            {
                if (instruction == read)
                {
                    output.AddRange(EncodeInstruction(Ieq, Destination(condition, 1), index.Words, Literal(0)));
                    output.AddRange(EncodeInstruction(Ieq, Destination(condition, 2), index.Words, Literal(1)));
                    directReads.Add(output.Count);
                    output.AddRange(EncodeInstruction(MovC, Destination(selected, field.Mask), Scalar(condition, 1),
                        Direct(field.StereoRegister, field.StereoRow + 1), Literal(0)));
                    directReads.Add(output.Count);
                    output.AddRange(EncodeInstruction(MovC, Destination(selected, field.Mask), Scalar(condition, 0),
                        Direct(field.StereoRegister, field.StereoRow), Vector(selected)));
                    var operands = instruction.Operands.Select((value, n) => n == position
                        ? AsTemporary(value, selected) : value.Words).ToArray();
                    replacement = EncodeInstruction(Add, operands);
                    offsets.Add(instruction.Offset, output.Count); output.AddRange(replacement);
                }
                else
                {
                    offsets.Add(instruction.Offset, output.Count);
                    output.AddRange(instruction == temps ? new[] { instruction.Words[0], condition + 2 } : instruction.Words);
                }
            }
            output[1] = (uint)output.Count;
            var generated = SerializeContainer(sections.Select(value => value == section
                ? new Section(value.Tag, output.SelectMany(BitConverter.GetBytes).ToArray()) : value).ToArray());
            var generatedValidity = D3D11ProgramValidator.Validate(generated);
            Require(generatedValidity.Success, "Array-bounds repair generated invalid DXBC: " + string.Join("; ", generatedValidity.Diagnostics));
            witness = new Witness(field.StereoRegister, field.StereoRow, field.Mask, read, temps,
                maximum, add, (int)condition, (int)selected, source, generated, replacement, directReads.ToArray(), offsets, opaqueRead);
            return generated;
        }

        internal static byte[] TrySelectEye(byte[] source, Witness proof)
        {
            try { return SelectEye(source, proof); }
            catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.Unsupported)
            { return null; }
        }

        // Only a witnessed paired camera read with a second use of the same array
        // through an authentic raster layer can be projected to the physical eye.
        private static byte[] SelectEye(byte[] source, Witness proof)
        {
            RequireValid(Hash(source) == proof.OriginalSha256, "Camera proof belongs to another source");
            var sections = ParseContainer(source);
            var section = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(section.Data);
            var code = shader.Instructions;
            var flow = DxbcStructuredControlFlow.Create(shader);
            var read = code.Single(i => i.Offset == proof.ReadOffset);
            var add = code.Single(i => i.Offset == proof.AddOffset);
            var maximum = code.Single(i => i.Offset == proof.MaxOffset);
            var temps = code.Single(i => i.Offset == proof.TemporaryDeclarationOffset);
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var layers = inputs.Where(i => i.SystemValue == RenderTargetArrayIndex).ToArray();
            Require(layers.Length == 1 && layers[0].ComponentType == 1, "Camera read needs an existing UInt32 raster layer");
            var layer = layers[0];

            // The two absolute-value inputs to the witnessed ADD must be the
            // screen derivatives of one vector, on both lanes used by MAX.
            int addAt = Array.IndexOf(code, add);
            int firstAxis = -1;
            uint vector = uint.MaxValue;
            int x = -1, y = -1;
            for (int axis = 0; axis < 2; ++axis)
            {
                var operand = add.Operands[axis + 1];
                Require(IsRegister(operand, Temp) && operand.Selection == 1, "Missing derivative vector");
                int axisOpcode = -1;
                for (int component = 1; component <= 2; ++component)
                {
                    int lane = operand.Components >> (2 * maximum.Operands[component].Components) & 3;
                    var derivative = code[UniqueDefinition(code, flow, addAt, operand.Indices[0].Immediate, lane)];
                    Require(derivative.Opcode == DerivRtx || derivative.Opcode == DerivRty, "Expected a screen derivative");
                    Require(component == 1 || axisOpcode == derivative.Opcode, "Mixed derivative axis");
                    axisOpcode = derivative.Opcode;
                    var sourceVector = derivative.Operands[1];
                    Require(IsRegister(sourceVector, Input) && sourceVector.Selection == 1 && sourceVector.Modifier == 0,
                        "Screen derivative does not use an interpolated vector");
                    int swizzle = sourceVector.Components >> (2 * lane) & 3;
                    if (axis == 0 && component == 1) vector = sourceVector.Indices[0].Immediate;
                    Require(sourceVector.Indices[0].Immediate == vector, "Different source vectors");
                    if (axis == 0)
                    {
                        if (component == 1) x = swizzle; else y = swizzle;
                    }
                    else Require(swizzle == (component == 1 ? x : y), "Derivative components differ");
                }
                if (axis == 0) firstAxis = axisOpcode;
                else Require(firstAxis != axisOpcode && x != y, "Expected orthogonal screen derivatives");
            }

            // Distinct lanes can belong to packed scalars, a position or a flat varying.
            // Require one Float32 TEXCOORD pair with a matching interpolated PS declaration.
            const int dclInputPs = 98;
            int pair = (1 << x) | (1 << y);
            Require(inputs.Count(i => i.Register == vector && i.SystemValue == 0 && i.ComponentType == 3
                && i.Mask == pair && (i.UsedMask & pair) == pair
                && string.Equals(i.Name, "TEXCOORD", StringComparison.OrdinalIgnoreCase)) == 1
                && code.Count(i => i.Opcode == dclInputPs && i.Operands.Length == 1
                    && IsRegister(i.Operands[0], Input, vector) && i.Operands[0].Selection == 0
                    && i.Operands[0].Components == pair && (i.Words[0] & 0x7800u) >= (2u << 11)
                    && (i.Words[0] & 0x7800u) <= (7u << 11)) == 1,
                "Camera selector requires an interpolated two-component texture coordinate");

            bool FromCamera(Operand o) => o.Kind == Cb && o.Indices.Length == 2 && o.Indices[0].Relative == null
                && o.Indices[0].Immediate == proof.Register && o.Indices[1].Immediate == proof.FirstRow
                && o.Indices[1].Relative != null;
            var lookup = read.Operands.Single(FromCamera);
            var originalIndex = lookup.Indices[1].Relative;
            var otherReads = code.Where(i => i != read && i.Opcode == Add && i.Operands.Count(FromCamera) == 1).ToArray();
            Require(otherReads.Length > 0, "Missing second stereo camera read");
            WordView eye = null;
            foreach (var peer in otherReads)
            {
                var paired = peer.Operands.Single(FromCamera);
                var relative = paired.Indices[1].Relative;
                Require(paired.Selection == 1 && SourceMask(paired, peer.Operands[0].Components) == proof.Mask &&
                    IsRegister(relative, Temp) && relative.Selection == 2 && relative.Modifier == 0,
                    "Other camera read has another element layout");
                var def = code[UniqueDefinition(code, flow, Array.IndexOf(code, peer), relative.Indices[0].Immediate, relative.Components)];
                Require((def.Words[0] & 0xffffff) == Mov && def.Operands.Length == 2
                    && IsRegister(def.Operands[1], Input, layer.Register) && def.Operands[1].Modifier == 0
                    && def.Operands[1].Selection == 2 && layer.Mask == 1 << def.Operands[1].Components,
                    "Second camera read does not use the proved raster layer");
                eye = def.Operands[1].Words;
            }

            uint fresh = temps.Suffix[0];
            Require(lookup.Words.Skip(lookup.Words.Length - originalIndex.Words.Length).SequenceEqual(originalIndex.Words),
                "Unexpected relative operand encoding");
            var camera = lookup.Words.Take(lookup.Words.Length - originalIndex.Words.Length).Concat(Scalar(fresh, 0)).ToArray();
            var output = new List<uint> { shader.Version, 0u };
            foreach (var instruction in code)
            {
                if (instruction == read)
                {
                    output.AddRange(EncodeInstruction(Mov, Destination(fresh, 1), eye));
                    output.AddRange(EncodeInstruction(Add, read.Operands.Select(o => o == lookup ? camera : o.Words).ToArray()));
                }
                else output.AddRange(instruction == temps ? new[] { instruction.Words[0], fresh + 1 } : instruction.Words);
            }
            output[1] = (uint)output.Count;
            return SerializeContainer(sections.Select(s => s == section
                ? new Section(s.Tag, output.SelectMany(BitConverter.GetBytes).ToArray()) : s).ToArray());
        }

        private static int SourceMask(Operand operand, int destinationMask)
            => Enumerable.Range(0, 4).Where(lane => (destinationMask & 1 << lane) != 0)
                .Aggregate(0, (mask, lane) => mask | 1 << (operand.Components >> (lane * 2) & 3));

        private static int UniqueDefinition(Instruction[] code, DxbcStructuredControlFlow flow,
            int use, uint register, int lane)
        {
            var predecessors = Enumerable.Range(0, code.Length + 1).Select(_ => new List<int>()).ToArray();
            for (int index = 0; index < code.Length; index++)
                foreach (int successor in flow.Successors[index]) predecessors[successor].Add(index);
            var pending = new Stack<int>(predecessors[use]); var visited = new HashSet<int>(); var definitions = new HashSet<int>();
            if (predecessors[use].Count == 0) definitions.Add(-1);
            while (pending.Count != 0)
            {
                int at = pending.Pop(); if (!visited.Add(at)) continue;
                var instruction = code[at];
                if (!DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode)
                    && instruction.Operands.Take(DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)).Any(value =>
                        IsRegister(value, Temp) && value.Selection == 0 && value.Indices[0].Immediate == register
                        && (value.Components & 1 << lane) != 0)) definitions.Add(at);
                else if (predecessors[at].Count == 0) definitions.Add(-1);
                else foreach (int predecessor in predecessors[at]) pending.Push(predecessor);
            }
            Require(definitions.Count == 1 && definitions.Single() >= 0,
                "Array-bounds repair needs one complete reaching definition on every control-flow path");
            return definitions.Single();
        }

        private static uint[] AsTemporary(Operand original, uint register)
        {
            // Preserve selection, swizzle and the complete ordinary NEG/ABS modifier.
            // Put modifiers back on the original arithmetic operand, never on MOVC.
            var prefix = new List<uint> { original.Words[0] & 0x80000fffu | 1u << 20 };
            if ((original.Words[0] & 0x80000000u) != 0)
            {
                Require(original.Words.Length > 1 && original.Words[1] == (1u | (uint)original.Modifier << 6),
                    "Array-bounds repair does not support another extended operand control");
                prefix.Add(original.Words[1]);
            }
            else Require(original.Modifier == 0, "Array-bounds repair modifier encoding differs");
            prefix.Add(register); return prefix.ToArray();
        }

        private static uint[] Destination(uint register, int mask) => new[] { 0x00100002u | (uint)mask << 4, register };
        private static uint[] Scalar(uint register, int lane) => new[] { 0x0010000au | (uint)lane << 4, register };
        private static uint[] Vector(uint register) => new[] { 0x00100e46u, register };
        private static uint[] Direct(int register, int row) => new[] { 0x00208e46u, (uint)register, (uint)row };
        private static uint[] Literal(uint bits) => new[] { 0x00004001u, bits };
        private static uint[] EncodeInstruction(int opcode, params WordView[] operands)
        {
            var words = new List<uint> { (uint)opcode };
            foreach (var operand in operands) words.AddRange(operand);
            words[0] |= (uint)words.Count << 24; return words.ToArray();
        }
        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
