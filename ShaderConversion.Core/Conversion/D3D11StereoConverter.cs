using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Deterministically patches the verified, bounded legacy SPS vertex-token layout for SPI.</summary>
    /// <remarks>
    /// Does not load assets, compile HLSL, infer shader names, replace shaders, or call native libraries.
    /// Unity keywords, pass conditions, constant-buffer binding metadata, and device validation belong to the caller.
    /// All calls are independent and thread-safe; the caller must not modify an input array while it is being copied.
    /// </remarks>
    public static class D3D11StereoConverter
    {
        /// <summary>Converts a supported legacy vs_4_0 DXBC container, preserving all unrelated arithmetic and varying semantics.</summary>
        /// <param name="program">Complete DXBC bytes, without a Unity envelope. Copied before parsing; never modified or retained.</param>
        /// <param name="target">Caller-verified float4 layout, or null for <see cref="StereoTargetLayout.Urp17_3"/>.</param>
        /// <returns>A new caller-owned program and typed report on success; null program/report plus diagnostics on unsupported or malformed input.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="program"/> is null.</exception>
        /// <exception cref="OverflowException">The serialized result cannot fit in a managed array.</exception>
        /// <remarks>
        /// This is not idempotent: already-instanced inputs are rejected. Unknown layouts, control flow, register lifetimes,
        /// chunks, signatures, and nonzero original feature flags are rejected rather than passed through.
        /// Validates and recomputes the DXBC checksum, section offsets, sizes, token count, and SFI0 flag.
        /// Runtime/resource/programming exceptions propagate; only a known domain rejection becomes Success=false.
        /// Successful conversion does not prove SPI VR compatibility or the required D3D11 device capability.
        /// </remarks>
        public static ConversionResult Convert(byte[] program, StereoTargetLayout target = null)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            target = target ?? StereoTargetLayout.Urp17_3;
            var copy = (byte[])program.Clone();
            try { return ConvertSupported(copy, target); }
            catch (UnsupportedProgramException exception)
            {
                return new ConversionResult(null, null, new[] { exception.Message }, exception.Kind);
            }
        }

        private sealed class Layout
        {
            internal Instruction[] Executable;
            internal Dictionary<uint, Tuple<uint, bool>> ConstantBuffers;
            internal uint TemporaryCount, PositionRegister;
        }

        private static Layout ValidateLayout(Shader shader, SignatureElement[] inputs, SignatureElement[] outputs)
        {
            var constantBuffers = new Dictionary<uint, Tuple<uint, bool>>();
            var inputDeclarations = new Dictionary<uint, Tuple<int, uint>>();
            var outputDeclarations = new Dictionary<uint, Tuple<int, uint>>();
            uint? temporaryCount = null;
            var executable = new List<Instruction>();
            var declarationsDone = false;
            foreach (var instruction in shader.Instructions)
            {
                var opcode = instruction.Opcode;
                if (!IsDeclaration(opcode))
                {
                    declarationsDone = true;
                    Require(opcode == Add || opcode == Dp3 || opcode == Ishl || opcode == Mad || opcode == Mov
                        || opcode == Mul || opcode == Ret || opcode == Rsq, "Unsupported original arithmetic/control flow");
                    executable.Add(instruction);
                    continue;
                }
                Require(!declarationsDone, "Declaration after executable code");
                if (opcode == DclTemps)
                {
                    RequireValid(!temporaryCount.HasValue, "Duplicate/invalid temporary declaration");
                    Require(instruction.Suffix[0] > 0, "Duplicate/invalid temporary declaration");
                    RequireLimit(instruction.Suffix[0] < 4096, "Duplicate/invalid temporary declaration");
                    temporaryCount = instruction.Suffix[0];
                    continue;
                }
                Require(opcode != DclIndexableTemp, "Indexable temporaries are unsupported by the legacy vertex converter");
                var operand = instruction.Operands[0];
                Require(operand.Modifier == 0, "Modified declaration operand");
                if (opcode == DclCb)
                {
                    Require(operand.Kind == Cb && operand.Indices.All(i => i.Relative == null), "Unsupported cbuffer declaration");
                    Require(operand.Selection == 1 && operand.Components == 0xe4, "Unsupported cbuffer declaration component encoding");
                    var register = operand.Indices[0].Immediate;
                    var size = operand.Indices[1].Immediate;
                    Require(register < 15 && size > 0 && size <= 4096 && !constantBuffers.ContainsKey(register), "Duplicate/invalid cbuffer declaration");
                    constantBuffers.Add(register, Tuple.Create(size, (instruction.Words[0] & 0x800) != 0));
                    continue;
                }
                var isInput = opcode == DclInput || opcode == DclInputSgv;
                Require(opcode != DclInputSgv, "Already system-generated/instanced input");
                var declarations = isInput ? inputDeclarations : outputDeclarations;
                Require(IsRegister(operand, isInput ? Input : Output) && operand.Selection == 0, "Unsupported input/output declaration");
                var ioRegister = operand.Indices[0].Immediate;
                Require(ioRegister < 16 && !declarations.ContainsKey(ioRegister), "Duplicate/invalid register declaration");
                var system = instruction.Suffix.Length > 0 ? instruction.Suffix[0] : 0;
                Require(system == 0 || system == Position, "Unsupported original output system value");
                declarations.Add(ioRegister, Tuple.Create(operand.Components, system));
            }
            Require(temporaryCount.HasValue && executable.Count > 0 && executable[executable.Count - 1].Opcode == Ret
                && executable.Count(i => i.Opcode == Ret) == 1, "A single terminal ret is required");
            ValidateSignatureDeclarations(inputs, inputDeclarations, true);
            ValidateSignatureDeclarations(outputs, outputDeclarations, false);
            var positions = outputs.Where(e => e.SystemValue == Position).ToArray();
            Require(positions.Length == 1 && positions[0].Mask == 15, "A full position output is required");
            foreach (var instruction in executable.Take(executable.Count - 1))
            {
                var destination = instruction.Operands[0];
                Require((destination.Kind == Temp || destination.Kind == Output) && destination.Selection == 0
                    && destination.Modifier == 0, "Invalid arithmetic destination");
                if (destination.Kind == Output)
                {
                    Tuple<int, uint> declaration;
                    Require(outputDeclarations.TryGetValue(destination.Indices[0].Immediate, out declaration)
                        && (destination.Components & ~declaration.Item1) == 0, "Write to undeclared output components");
                }
                for (var index = 0; index < instruction.Operands.Length; index++)
                {
                    var operand = instruction.Operands[index];
                    if (index > 0 && operand.Kind != Immediate32)
                        Require(operand.Selection == 1 || operand.Selection == 2, "Arithmetic sources must use swizzle/select-one encoding");
                    if (operand.Kind == Input)
                    {
                        var register = operand.Indices[0].Immediate;
                        var readMask = operand.Selection == 2 ? 1 << operand.Components : 0;
                        if (operand.Selection == 1)
                            for (var lane = 0; lane < 4; lane++)
                                if (instruction.Opcode == Dp3 ? lane < 3 : (destination.Components & (1 << lane)) != 0)
                                    readMask |= 1 << ((operand.Components >> (2 * lane)) & 3);
                        Tuple<int, uint> declaration;
                        Require(inputDeclarations.TryGetValue(register, out declaration) && (readMask & ~declaration.Item1) == 0,
                            "Read from undeclared input components");
                    }
                    foreach (var nested in operand.Walk())
                    {
                        if (nested.Kind == Temp)
                            Require(nested.Indices[0].Immediate < temporaryCount.Value, "Undeclared temporary register");
                        if (nested.Kind == Input)
                            Require(inputDeclarations.ContainsKey(nested.Indices[0].Immediate), "Undeclared input register");
                        if (nested.Kind == Cb)
                        {
                            Tuple<uint, bool> buffer;
                            Require(constantBuffers.TryGetValue(nested.Indices[0].Immediate, out buffer)
                                && nested.Indices[1].Immediate < buffer.Item1, "Undeclared cbuffer/row");
                            Require(nested.Indices[1].Relative == null || buffer.Item2, "Relative indexing of immediate-indexed cbuffer");
                        }
                    }
                    Require(index == 0 || operand.Kind != Output, "Reading output registers is unsupported");
                }
            }
            return new Layout
            {
                Executable = executable.ToArray(), ConstantBuffers = constantBuffers,
                TemporaryCount = temporaryCount.Value, PositionRegister = positions[0].Register
            };
        }

        private static void ValidateSignatureDeclarations(SignatureElement[] signature, Dictionary<uint, Tuple<int, uint>> declarations, bool isInput)
        {
            Require(signature.Length == declarations.Count, "Signature/declaration count mismatch");
            foreach (var element in signature)
            {
                Require(element.ComponentType == 3 && (element.SystemValue == 0 || element.SystemValue == Position)
                    && (!isInput || element.SystemValue == 0), "Unsupported original signature type");
                Tuple<int, uint> declaration;
                Require(declarations.TryGetValue(element.Register, out declaration) && declaration.Item2 == element.SystemValue
                    && (isInput ? (declaration.Item1 & ~element.Mask) == 0 && (element.UsedMask & ~declaration.Item1) == 0
                        : declaration.Item1 == element.Mask), "Signature/declaration mask or system-value mismatch");
                Require(!element.Name.StartsWith("SV_", StringComparison.OrdinalIgnoreCase) || element.SystemValue == Position,
                    "Unrecognized system semantic name");
            }
        }

        private static Instruction CameraEyeInstruction(Instruction[] executable, List<Tuple<Instruction, Operand>> eyeReads,
            Instruction shift, List<Tuple<Instruction, Operand>> cameraReads)
        {
            if (cameraReads.Count == 0)
            {
                Require(eyeReads.Count == 1 && eyeReads[0].Item1 == shift, "Additional eye cbuffer uses are unsupported");
                return null;
            }
            Require(cameraReads.Count == 1 && eyeReads.Count == 2, "Only one stereo camera-position lookup is supported");
            var other = eyeReads.Where(i => i.Item1 != shift).ToArray();
            Require(other.Length == 1, "Missing camera eye selection");
            var move = other[0].Item1;
            var source = other[0].Item2;
            var cameraAdd = cameraReads[0].Item1;
            var camera = cameraReads[0].Item2;
            var destination = move.Operands[0];
            var moveIndex = Array.IndexOf(executable, move);
            Require(move.Opcode == Mov && IsRegister(destination, Temp) && destination.Modifier == 0
                && (destination.Components == 1 || destination.Components == 2 || destination.Components == 4 || destination.Components == 8)
                && ScalarX(source) && source.Indices[1].Immediate == 0 && source.Indices.All(i => i.Relative == null)
                && moveIndex > Array.IndexOf(executable, shift) + 4 && moveIndex + 1 < executable.Length && executable[moveIndex + 1] == cameraAdd,
                "Camera eye must be a scalar move immediately before its lookup, after VP");
            var relative = camera.Indices[1].Relative;
            Require(cameraAdd.Opcode == Add && cameraAdd.Operands[2] == camera && cameraAdd.Operands[0].Components == 7
                && camera.Indices[1].Immediate == 64 && camera.Modifier == 0 && camera.Selection == 1
                && Enumerable.Range(0, 3).All(lane => ((camera.Components >> (lane * 2)) & 3) == lane)
                && relative != null && relative.Modifier == 0 && IsRegister(relative, Temp, destination.Indices[0].Immediate)
                && relative.Selection == 2 && (1 << relative.Components) == destination.Components,
                "Unsupported camera position row, components, or relative eye index");
            return move;
        }

        private static ConversionResult ConvertSupported(byte[] data, StereoTargetLayout target)
        {
            var sections = ParseContainer(data);
            var tags = new HashSet<string>(sections.Select(s => s.Tag), StringComparer.Ordinal);
            Require(tags.IsSupersetOf(new[] { "ISGN", "OSGN", "SHDR" }) && tags.IsSubsetOf(new[] { "ISGN", "OSGN", "SHDR", "SFI0" }),
                "Only legacy ISGN/OSGN/SHDR with optional SFI0 are supported");
            var byTag = sections.ToDictionary(s => s.Tag, s => s.Data, StringComparer.Ordinal);
            if (tags.Contains("SFI0"))
                Require(byTag["SFI0"].Length == 8 && ReadUInt32(byTag["SFI0"], 0) == 0 && ReadUInt32(byTag["SFI0"], 4) == 0,
                    "Original shader feature flags are unsupported");
            var inputs = DecodeSignature(byTag["ISGN"]);
            var outputs = DecodeSignature(byTag["OSGN"]);
            var shader = DecodeShader(byTag["SHDR"]);
            Require(shader.Version == 0x00010040, "Only vs_4_0 is supported by the bounded vertex rule");
            var layout = ValidateLayout(shader, inputs, outputs);
            var executable = layout.Executable;
            var shifts = executable.Where(i => i.Opcode == Ishl).ToArray();
            Require(shifts.Length == 1, "Expected exactly one stereo eye shift");
            var shift = shifts[0];
            var destination = shift.Operands[0];
            var source = shift.Operands[1];
            var literal = shift.Operands[2];
            Require(IsRegister(destination, Temp) && destination.Components == 1 && source.Kind == Cb && ScalarX(source)
                && source.Indices.All(i => i.Relative == null) && source.Indices[1].Immediate == 0
                && literal.Kind == Immediate32 && literal.Literals.SequenceEqual(new uint[] { 2 }),
                "Unsupported eye selection; expected ishl rN.x, cbN[0].x, l(2)");
            var eyeBuffer = source.Indices[0].Immediate;
            var offsetTemporary = destination.Indices[0].Immediate;
            Require(layout.ConstantBuffers[eyeBuffer].Equals(Tuple.Create(1u, false)), "Eye cbuffer must be a single immediate-indexed vector");
            var allOperands = executable.SelectMany(i => i.Operands.SelectMany(top => top.Walk()).Select(o => Tuple.Create(i, o))).ToList();
            var eyeReads = allOperands.Where(i => i.Item2.Kind == Cb && i.Item2.Indices[0].Immediate == eyeBuffer).ToList();
            var start = Array.IndexOf(executable, shift);
            var group = executable.Skip(start + 1).Take(4).ToArray();
            Require(group.Select(i => i.Opcode).SequenceEqual(new[] { Mul, Mad, Mad, Mad }),
                "Eye shift must immediately precede the four-row matrix multiply");
            var relativeReads = allOperands.Where(i => i.Item2.Kind == Cb && i.Item2.Indices[1].Relative != null).ToList();
            var matrixReads = relativeReads.Where(i => group.Contains(i.Item1)).ToList();
            Require(matrixReads.Count == 4 && matrixReads.Select(i => i.Item1).SequenceEqual(group), "Non-contiguous relative matrix reads are unsupported");
            var stereoBuffer = matrixReads[0].Item2.Indices[0].Immediate;
            var cameraReads = relativeReads.Where(i => !group.Contains(i.Item1)).ToList();
            var cameraMove = CameraEyeInstruction(executable, eyeReads, shift, cameraReads);
            var expectedVectors = cameraMove != null ? 66 : 32;
            Require(stereoBuffer != eyeBuffer && layout.ConstantBuffers[stereoBuffer].Equals(Tuple.Create((uint)expectedVectors, true)),
                "Stereo matrix cbuffer must be " + expectedVectors + " dynamic-indexed vectors");
            Require(cameraMove == null || target.BufferVectorCount == 66, "The camera-position rule requires the verified 66-vector target buffer");
            var stereoReads = allOperands.Where(i => i.Item2.Kind == Cb && i.Item2.Indices[0].Immediate == stereoBuffer).ToList();
            Require(stereoReads.SequenceEqual(relativeReads) && relativeReads.All(i => i.Item2.Indices[0].Immediate == stereoBuffer),
                "Additional stereo cbuffer reads are unsupported");
            Require(matrixReads.Select(i => i.Item2.Indices[1].Immediate).SequenceEqual(new uint[] { 25, 24, 26, 27 }), "Unsupported stereo matrix rows/order");
            foreach (var read in matrixReads)
            {
                var operand = read.Item2;
                var relative = operand.Indices[1].Relative;
                Require(operand.Indices[0].Immediate == stereoBuffer && operand.Selection == 1 && operand.Components == 0xe4
                    && relative != null && IsRegister(relative, Temp, offsetTemporary) && ScalarX(relative), "Unsupported stereo matrix operand");
            }
            Require(allOperands.Count(i => IsRegister(i.Item2, Temp, offsetTemporary)) == 5, "Eye matrix offset temporary has additional uses");
            Require(IsRegister(group[3].Operands[0], Output, layout.PositionRegister) && group[3].Operands[0].Components == 15,
                "Stereo matrix multiply must produce the full position output");
            var inputRegister = (int)inputs.Max(e => e.Register) + 1;
            var outputRegister = (int)outputs.Max(e => e.Register) + 1;
            Require(inputRegister < 16 && outputRegister < 16, "No free SM4 signature register");
            ValidateChecksum(data);

            var inputDeclaration = NewInstruction(DclInputSgv, new[] { Register(Input, (uint)inputRegister, true) }, new[] { InstanceId });
            var outputDeclaration = NewInstruction(DclOutputSiv, new[] { Register(Output, (uint)outputRegister, true) }, new[] { RenderTargetArrayIndex });
            var eye = Register(Temp, layout.TemporaryCount, false);
            var eyeAnd = NewInstruction(And, new[] { Register(Temp, layout.TemporaryCount, true), Register(Input, (uint)inputRegister, false), new uint[] { 0x4001, 1 } });
            var eyeOutput = NewInstruction(Mov, new[] { Register(Output, (uint)outputRegister, true), eye });
            var newShift = NewInstruction(Ishl, new[] { destination.Words, eye, literal.Words });
            var newCameraMove = cameraMove == null ? null : NewInstruction(Mov, new[] { cameraMove.Operands[0].Words, eye });
            var relocated = new Dictionary<int, Instruction>();
            var relocation = target.ViewProjectionRow - 24;
            if (relocation != 0)
                foreach (var read in matrixReads)
                {
                    var words = (uint[])read.Item1.Words.Clone();
                    words[read.Item2.Start + 2] = (uint)((int)words[read.Item2.Start + 2] + relocation);
                    relocated.Add(read.Item1.Offset, DecodeInstruction(words));
                }
            var patched = new List<Instruction>();
            var changed = new List<int>();
            var firstOutput = shader.Instructions.First(i => i.Opcode == DclOutput || i.Opcode == DclOutputSiv);
            var insertedInput = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction == firstOutput) { patched.Add(inputDeclaration); insertedInput = true; }
                if (instruction.Opcode == DclTemps)
                {
                    Require(insertedInput, "Unsupported declaration ordering");
                    patched.Add(outputDeclaration);
                    patched.Add(NewInstruction(DclTemps, new uint[0][], new[] { layout.TemporaryCount + 1 }));
                    changed.Add(instruction.Offset);
                }
                else if (instruction == shift) { patched.Add(eyeAnd); patched.Add(newShift); changed.Add(instruction.Offset); }
                else if (instruction == cameraMove) { patched.Add(newCameraMove); changed.Add(instruction.Offset); }
                else if (instruction.Opcode == Ret) { patched.Add(eyeOutput); patched.Add(instruction); }
                else if (relocated.ContainsKey(instruction.Offset)) { patched.Add(relocated[instruction.Offset]); changed.Add(instruction.Offset); }
                else if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == stereoBuffer && target.BufferVectorCount != expectedVectors)
                {
                    var words = (uint[])instruction.Words.Clone();
                    words[instruction.Operands[0].Indices[1].WordOffset] = (uint)target.BufferVectorCount;
                    patched.Add(DecodeInstruction(words));
                    changed.Add(instruction.Offset);
                }
                else patched.Add(instruction);
            }
            var newCode = EncodeShader(shader.Version, patched);
            var flags = new byte[8];
            WriteUInt32(flags, 0, 0x2000);
            var replacements = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["ISGN"] = AppendSignature(byTag["ISGN"], "SV_InstanceID", InstanceId, inputRegister, 1),
                ["OSGN"] = AppendSignature(byTag["OSGN"], "SV_RenderTargetArrayIndex", RenderTargetArrayIndex, outputRegister, 14),
                ["SHDR"] = newCode, ["SFI0"] = flags
            };
            var newSections = sections.Select(s => new Section(s.Tag, replacements[s.Tag])).ToList();
            if (!tags.Contains("SFI0")) newSections.Add(new Section("SFI0", flags));
            var result = SerializeContainer(newSections.ToArray());
            var report = new ConversionReport
            {
                TokenCountBefore = byTag["SHDR"].Length / 4, TokenCountAfter = newCode.Length / 4,
                InputRegister = inputRegister, OutputRegister = outputRegister, EyeTemporaryRegister = (int)layout.TemporaryCount,
                EyeBufferRegister = (int)eyeBuffer, StereoBufferRegister = (int)stereoBuffer,
                ViewProjectionRowsBefore = Array.AsReadOnly(new[] { 24, 25, 26, 27 }),
                ViewProjectionRowsAfter = Array.AsReadOnly(Enumerable.Range(target.ViewProjectionRow, 4).ToArray()),
                StereoBufferVectorsBefore = expectedVectors, StereoBufferVectorsAfter = target.BufferVectorCount,
                ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.ToArray()),
                UnchangedOriginalInstructionCount = shader.Instructions.Length - changed.Count,
                StereoCameraPositionPreserved = cameraMove != null, CameraEyeInstructionOffset = cameraMove?.Offset
            };
            return new ConversionResult(result, report, new string[0]);
        }
    }
}
