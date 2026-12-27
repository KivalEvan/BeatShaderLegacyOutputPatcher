using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Relocates metadata-proved stereo buffer banks in an original, already-instanced vertex program.</summary>
    /// <remarks>
    /// Preserves the original instance input, packed layer output, eye calculation, arithmetic and signatures.
    /// This bounded rule accepts straight-line SM4.0/SM5.0 vertex programs without texture resources or object-buffer indexing.
    /// It does not select Unity variants, change binding metadata, or provide runtime buffers.
    /// </remarks>
    public static class D3D11OriginalSpiRetargeter
    {
        /// <summary>Copies an original SPI DXBC program and relocates its stereo reads into the 66-row target buffer.</summary>
        /// <param name="program">Complete original DXBC, copied and never modified or retained.</param>
        /// <param name="plan">Caller-proved original buffer slots/sizes and semantic bank mappings. Must describe a vertex SPI stage, with no eye replacement, texture or sampler edits, signed scalar input ranges, or per-eye scalar tail mapping.</param>
        /// <returns>Caller-owned converted bytes and an instruction-preservation report, or rejection with no partial output. Nonempty signed scalar ranges or a non-null scalar tail mapping return <see cref="ProgramRejectionKind.Unsupported"/> with no program bytes.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>
        /// The caller must establish original SPI (not object/procedural instancing) from serialized metadata and append a new program;
        /// retain the original payload, bind the relocated metadata to UnityStereoViewBuffer and preserve all other resource contracts.
        /// Only matrix banks of eight rows or camera-position banks of two rows are supported. Each relative read must use the
        /// original instance parity, with the correct bank stride for both eyes. Concurrent calls are independent.
        /// Success is structural evidence only, not native program selection, binding or rendering validation.
        /// The report has -1 for appended eye registers because this rule preserves existing registers instead of adding them.
        /// </remarks>
        public static StageConversionResult Convert(byte[] program, ProgramRetargetingPlan plan)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            try { return Rewrite((byte[])program.Clone(), plan); }
            catch (UnsupportedProgramException exception) { return new StageConversionResult(null, null, new[] { exception.Message }, exception.Kind); }
        }

        private static StageConversionResult Rewrite(byte[] data, ProgramRetargetingPlan plan)
        {
            Require(plan.ObjectInstancing == null, "Original SPI relocation does not consume an original object-instancing dispatch contract");
            Require(plan.InstanceStage == null, "Original SPI relocation does not consume an original instance-stage contract");
            Require(plan.SignedScalarInputRanges.Count == 0, "Original SPI relocation does not consume signed scalar input ranges");
            Require(plan.PerEyeScalarTail == null, "Original SPI relocation does not support a per-eye scalar tail mapping");
            Require(plan.Stage == 1 && plan.StereoInstancing && plan.StereoBuffer.HasValue
                && plan.EyeLocations.Count == 0 && plan.Textures.Count == 0 && plan.Samplers.Count == 0,
                "Original SPI relocation requires a vertex buffer-only plan without eye replacement");
            RequireValid(plan.Buffers.All(b => b != null) && plan.Buffers.Select(b => b.Register).Distinct().Count() == plan.Buffers.Count,
                "Missing or duplicate original SPI buffer metadata");
            Require(plan.StereoRows.Count > 0 && plan.StereoRows.All(r => r != null && !r.IdentityScaleOffset && (r.RowCount == 8 || r.RowCount == 2)),
                "Original SPI requires matrix/camera banks, not SPS scale/offset replacement");
            RequireValid(plan.StereoRows.SelectMany(r => Enumerable.Range(r.SourceRow, r.RowCount)).Distinct().Count() == plan.StereoRows.Sum(r => r.RowCount)
                && plan.StereoRows.SelectMany(r => Enumerable.Range(r.TargetRow, r.RowCount)).Distinct().Count() == plan.StereoRows.Sum(r => r.RowCount),
                "Overlapping original SPI semantic banks");
            var stereo = plan.Buffers.SingleOrDefault(b => b.Register == plan.StereoBuffer.Value);
            RequireValid(stereo != null && plan.StereoRows.All(r => r.SourceRow + r.RowCount <= stereo.Rows), "Stereo banks exceed original metadata");

            var sections = ParseContainer(data);
            var code = DxbcProgramModel.ShaderSection(sections);
            ValidateChecksum(data);
            var flags = sections.SingleOrDefault(s => s.Tag == "SFI0");
            Require(flags != null && flags.Data.Length == 8 && ReadUInt32(flags.Data, 0) == 0x2000 && ReadUInt32(flags.Data, 4) == 0,
                "Original SPI requires the exact vertex layer-output feature flag");
            var shader = DecodeShader(code.Data);
            DxbcProgramModel.RequireStage(shader.Version, 1);
            var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
            var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
            var instance = RequireSystem(inputs, "SV_InstanceID", InstanceId);
            var layer = RequireSystem(outputs, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex);
            Require(instance.Mask == 1, "Original SPI instance input must use scalar x");
            Require(inputs.All(e => e.SystemValue == 0 && e.ComponentType == 3 || e == instance), "Unsupported original SPI input semantic");
            Require(outputs.All(e => e.SystemValue == 0 || e.SystemValue == Position && e.ComponentType == 3 || e == layer),
                "Unsupported original SPI output semantic");
            var inputMasks = new Dictionary<uint, int>();
            var outputMasks = new Dictionary<uint, int>();
            var buffers = new Dictionary<uint, Tuple<uint, bool>>();
            uint? temporaryCount = null;
            bool executable = false;
            foreach (var instruction in shader.Instructions)
            {
                if (!IsDeclaration(instruction.Opcode)) { executable = true; continue; }
                RequireValid(!executable, "Declaration after original SPI executable code");
                var opcode = instruction.Opcode;
                if (opcode == DclTemps)
                {
                    RequireValid(!temporaryCount.HasValue, "Duplicate original SPI temporary declaration");
                    RequireLimit(instruction.Suffix[0] <= 4096, "Original SPI temporary count exceeds the 4096-register budget");
                    temporaryCount = instruction.Suffix[0]; continue;
                }
                if (opcode == 106) continue;
                Require(opcode == DclCb || opcode == DclInput || opcode == DclInputSgv || opcode == DclOutput || opcode == DclOutputSiv,
                    "Unsupported original SPI declaration");
                var operand = instruction.Operands[0];
                Require(operand.Modifier == 0 && operand.Indices.All(i => i.Relative == null), "Modified or relative original SPI declaration");
                if (opcode == DclCb)
                {
                    Require(operand.Kind == Cb && operand.Selection == 1 && operand.Components == 0xe4, "Invalid original SPI buffer declaration");
                    var slot = operand.Indices[0].Immediate; var rows = operand.Indices[1].Immediate;
                    var metadata = plan.Buffers.SingleOrDefault(b => b.Register == slot);
                    RequireValid(metadata != null && rows > 0 && rows <= metadata.Rows && !buffers.ContainsKey(slot), "Original SPI buffer declaration/metadata mismatch");
                    buffers.Add(slot, Tuple.Create(rows, (instruction.Words[0] & 0x800) != 0)); continue;
                }
                var input = opcode == DclInput || opcode == DclInputSgv;
                var system = instruction.Suffix.Length == 0 ? 0 : instruction.Suffix[0];
                Require(IsRegister(operand, input ? Input : Output) && operand.Selection == 0, "Invalid original SPI I/O declaration");
                var register = operand.Indices[0].Immediate;
                var signature = input ? inputs : outputs;
                var declared = signature.Where(e => e.Register == register && e.SystemValue == system).Aggregate(0, (m, e) => m | e.Mask);
                Require((operand.Components & ~declared) == 0 && (input ? system == 0 || system == InstanceId : system == 0 || system == Position || system == RenderTargetArrayIndex),
                    "Original SPI signature/declaration semantic mismatch");
                var masks = input ? inputMasks : outputMasks;
                masks.TryGetValue(register, out var previous);
                RequireValid((previous & operand.Components) == 0, "Overlapping original SPI I/O declarations");
                masks[register] = previous | operand.Components;
            }
            Require(executable && shader.Instructions.Last().Opcode == Ret && shader.Instructions.Count(i => i.Opcode == Ret) == 1,
                "Original SPI requires a single terminal return");
            RequireDeclared(inputs, inputMasks, true);
            RequireDeclared(outputs, outputMasks, false);
            RequireValid(plan.Buffers.All(b => buffers.ContainsKey((uint)b.Register)), "Undeclared original SPI metadata buffer");
            Require(buffers[(uint)stereo.Register].Item2, "Original SPI stereo buffer must be dynamically indexed");

            // Track only the two eye values through unmodified MOV, instance & 1,
            // and integer shifts. Any other write invalidates the affected lane.
            // Source reads precede invalidation, including self-overwriting MOVs.
            var eyeValues = new Dictionary<uint, Tuple<uint, uint>[]>();
            var rewritten = new List<Instruction>(); var changed = new List<int>();
            var layerWrites = 0; var stereoReads = 0;
            foreach (var instruction in shader.Instructions)
            {
                var words = (uint[])instruction.Words.Clone();
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == stereo.Register)
                    words[instruction.Operands[0].Indices[1].WordOffset] = 66;
                else if (!IsDeclaration(instruction.Opcode) && instruction.Opcode != Ret)
                {
                    Require(IsArithmetic(instruction.Opcode), "Original SPI relocation requires straight-line arithmetic without resource operations");
                    var destinations = instruction.Opcode == 77 ? 2 : 1;
                    var active = instruction.Operands.Take(destinations).Where(o => o.Kind != Null).Aggregate(0, (m, o) => m | o.Components);
                    for (var index = 0; index < instruction.Operands.Length; index++)
                    {
                        var operand = instruction.Operands[index]; var destination = index < destinations;
                        Require(destination ? (operand.Kind == Temp || operand.Kind == Output) && operand.Selection == 0 && operand.Modifier == 0
                            || operand.Kind == Null && instruction.Opcode == 77 : operand.Kind == Immediate32
                            || (operand.Kind == Temp || operand.Kind == Input || operand.Kind == Cb) && (operand.Selection == 1 || operand.Selection == 2),
                            "Unsupported original SPI arithmetic operand");
                        var mask = destination ? operand.Components : ReadMask(instruction.Opcode, operand, active);
                        foreach (var nested in operand.Walk())
                        {
                            if (nested.Kind == Temp) RequireValid(IsRegister(nested, Temp) && nested.Indices[0].Immediate < (temporaryCount ?? 0), "Undeclared original SPI temporary");
                            else if (nested.Kind == Input || nested.Kind == Output)
                            {
                                var masks = nested.Kind == Input ? inputMasks : outputMasks;
                                RequireValid(IsRegister(nested, nested.Kind) && masks.TryGetValue(nested.Indices[0].Immediate, out var declared) && (mask & ~declared) == 0,
                                    "Undeclared original SPI I/O component");
                            }
                        }
                        if (operand.Kind != Cb) continue;
                        var slot = operand.Indices[0].Immediate; var row = operand.Indices[1].Immediate;
                        Require(operand.Indices[0].Relative == null, "Relative original SPI buffer slot");
                        RequireValid(buffers.TryGetValue(slot, out var buffer), "Undeclared original SPI buffer");
                        var metadata = plan.Buffers.Single(b => b.Register == slot);
                        if (slot != stereo.Register)
                        {
                            Require(operand.Indices[1].Relative == null, "Object/other relative buffer indexing is not supported by original SPI relocation");
                            RequireValid(row < buffer.Item1 && (metadata.ReadableMasks == null || (mask & ~metadata.ReadableMasks[(int)row]) == 0),
                                "Original SPI read exceeds declared fields");
                            continue;
                        }
                        var mapping = plan.StereoRows.SingleOrDefault(r => row >= r.SourceRow && row < r.SourceRow + r.RowCount);
                        Require(mapping != null && operand.Indices[1].Relative != null, "Original SPI read is not an eye-indexed semantic bank");
                        var eye = Value(operand.Indices[1].Relative, 0, eyeValues);
                        var stride = (uint)(mapping.RowCount / 2);
                        Require(eye != null && eye.Item1 == 0 && eye.Item2 == stride
                            && row + stride < mapping.SourceRow + mapping.RowCount && row + stride < buffer.Item1,
                            "Original SPI relative index is not proved for both eyes inside its semantic bank");
                        RequireValid(metadata.ReadableMasks == null || (mask & ~metadata.ReadableMasks[(int)row]) == 0
                            && (mask & ~metadata.ReadableMasks[(int)(row + stride)]) == 0, "Original SPI stereo read includes unreported fields");
                        var representation = operand.Words[0] >> 25 & 7;
                        if (representation == 2) Require(mapping.SourceRow == mapping.TargetRow, "Pure-relative SPI bank cannot be relocated without changing operand structure");
                        else
                        {
                            Require(representation == 3, "Unsupported original SPI relative row encoding");
                            words[operand.Indices[1].WordOffset] = checked((uint)(mapping.TargetRow + row - mapping.SourceRow));
                        }
                        stereoReads++;
                    }
                    var values = new Tuple<uint, uint>[4];
                    for (var lane = 0; lane < 4; lane++) values[lane] = ProducedValue(instruction, lane, instance.Register, eyeValues);
                    foreach (var destination in instruction.Operands.Take(destinations))
                    {
                        if (destination.Kind == Null) continue;
                        if (destination.Kind == Output && destination.Indices[0].Immediate == layer.Register && (destination.Components & layer.Mask) != 0)
                        {
                            var lane = Enumerable.Range(0, 4).Single(l => (layer.Mask & 1 << l) != 0);
                            Require(instruction.Opcode == Mov && (instruction.Words[0] & 0x2000) == 0
                                && values[lane] != null && values[lane].Item1 == 0 && values[lane].Item2 == 1,
                                "Original SPI layer output is not the unmodified instance eye");
                            layerWrites++;
                        }
                        if (destination.Kind != Temp) continue;
                        var register = destination.Indices[0].Immediate;
                        if (!eyeValues.TryGetValue(register, out var lanes)) eyeValues.Add(register, lanes = new Tuple<uint, uint>[4]);
                        for (var lane = 0; lane < 4; lane++) if ((destination.Components & 1 << lane) != 0) lanes[lane] = destinations == 1 ? values[lane] : null;
                    }
                }
                if (!words.SequenceEqual(instruction.Words)) { changed.Add(instruction.Offset); rewritten.Add(DecodeInstruction(words)); }
                else rewritten.Add(instruction);
            }
            Require(layerWrites == 1 && stereoReads > 0, "Original SPI requires one proved layer write and stereo buffer reads");
            var output = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, rewritten)) : s).ToArray());
            return new StageConversionResult(output, new StageConversionReport
            {
                VersionToken = shader.Version, Stage = "Vertex", StereoInstancing = true,
                OriginalInstructionCount = shader.Instructions.Length, UnchangedOriginalInstructionCount = shader.Instructions.Length - changed.Count,
                ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.ToArray()), InsertedInstructionCount = 0,
                EyeInputRegister = -1, EyeOutputRegister = -1, RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer = true
            }, new string[0]);
        }

        private static SignatureElement RequireSystem(SignatureElement[] signature, string name, uint system)
        {
            var entries = signature.Where(e => e.SystemValue == system).ToArray();
            Require(entries.Length == 1 && entries[0].Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                && entries[0].SemanticIndex == 0 && entries[0].ComponentType == 1
                && (entries[0].Mask == 1 || entries[0].Mask == 2 || entries[0].Mask == 4 || entries[0].Mask == 8), "Missing or invalid original SPI " + name);
            return entries[0];
        }

        private static void RequireDeclared(SignatureElement[] signature, Dictionary<uint, int> masks, bool input)
        {
            foreach (var group in signature.GroupBy(e => e.Register))
            {
                var combined = 0;
                foreach (var element in group)
                {
                    RequireValid((combined & element.Mask) == 0 && (!input || (element.UsedMask & ~element.Mask) == 0), "Overlapping or invalid original SPI signature masks");
                    combined |= element.Mask;
                }
                masks.TryGetValue(group.Key, out var declared);
                RequireValid(input ? group.All(e => (e.UsedMask & ~declared) == 0) : combined == declared, "Original SPI used signature component has no declaration");
            }
        }

        private static bool IsArithmetic(int opcode)
            => opcode == Add || opcode == And || opcode == 14 || opcode == 15 || opcode == Dp3 || opcode == 17
                || opcode == 24 || opcode == 25 || opcode == 26 || opcode == 28 || opcode == 29 || opcode == 30
                || opcode == 33 || opcode == Ishl || opcode == 43 || opcode == 47 || opcode == 49 || opcode == Mad
                || opcode == 51 || opcode == 52 || opcode == Mov || opcode == 55 || opcode == Mul || opcode == 57
                || opcode == 60 || opcode == 64 || opcode == 65 || opcode == 66 || opcode == RoundZ || opcode == Rsq
                || opcode == 75 || opcode == 77 || opcode == 79 || opcode == 85 || opcode == 86;

        private static int ReadMask(int opcode, Operand operand, int active)
        {
            if (operand.Kind == Immediate32 || operand.Kind == Null) return 0;
            if (operand.Selection == 2) return 1 << operand.Components;
            active = opcode == 15 ? 3 : opcode == Dp3 ? 7 : opcode == 17 ? 15 : active;
            var mask = 0;
            for (var lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (operand.Components >> (2 * lane) & 3);
            return mask;
        }

        private static Tuple<uint, uint> Value(Operand operand, int lane, Dictionary<uint, Tuple<uint, uint>[]> values)
        {
            if (operand.Modifier != 0) return null;
            if (operand.Kind == Immediate32)
            { var value = operand.Literals[operand.Literals.Length == 1 ? 0 : lane]; return Tuple.Create(value, value); }
            if (!IsRegister(operand, Temp) || !values.TryGetValue(operand.Indices[0].Immediate, out var lanes)) return null;
            return lanes[operand.Selection == 2 ? operand.Components : operand.Components >> (2 * lane) & 3];
        }

        private static Tuple<uint, uint> ProducedValue(Instruction instruction, int lane, uint instance, Dictionary<uint, Tuple<uint, uint>[]> values)
        {
            if ((instruction.Words[0] & 0x2000) != 0) return null;
            var source = instruction.Operands[1];
            if (instruction.Opcode == Mov) return Value(source, lane, values);
            if (instruction.Opcode == And && IsRegister(source, Input, instance) && source.Modifier == 0
                && (source.Selection == 2 ? source.Components : source.Components >> (2 * lane) & 3) == 0)
            {
                var mask = Value(instruction.Operands[2], lane, values);
                if (mask != null && mask.Item1 == 1 && mask.Item2 == 1) return Tuple.Create(0u, 1u);
            }
            if (instruction.Opcode == Ishl)
            {
                var eye = Value(source, lane, values); var shift = Value(instruction.Operands[2], lane, values);
                if (eye != null && shift != null && shift.Item1 == 2 && shift.Item2 == 2 && eye.Item1 == 0 && eye.Item2 == 1)
                    return Tuple.Create(0u, 4u);
            }
            return null;
        }
    }
}
