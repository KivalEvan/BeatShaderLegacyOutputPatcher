using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Corrects a fixed first-eye camera position in an otherwise proved original SPI fragment.</summary>
    public static class D3D11OriginalSpiCameraPositionSource
    {
        /// <summary>Copies both complete sources and corrects only the derivative's canonical paired camera-vector reads.</summary>
        /// <param name="mono">The complete matching original MONO fragment.</param>
        /// <param name="stereo">The complete original SPI fragment with a consumed physical-instance carrier.</param>
        /// <param name="pair">Complete independently qualified native field associations and original layouts.</param>
        /// <param name="vertices">Every compatible original SPI vertex producer; keep the collection and programs unchanged during the call.</param>
        /// <param name="vertexPlans">Matching complete metadata for each vertex producer.</param>
        /// <returns>A caller-owned derivative and preservation report, or a typed rejection with no partial output.</returns>
        /// <exception cref="ArgumentNullException">An input or collection is null.</exception>
        /// <remarks>Each original vertex must prove physical P transfer and its exact generated-fragment link.
        /// The new private temporary derives E=P&amp;1 only for the canonical camera-position bank. Existing eye, logical/object,
        /// arithmetic, texture and control-flow instructions remain unchanged. Native values, views, selectors, complete peer
        /// delivery and paired draws remain unfulfilled; this offline proof grants no runtime admission.</remarks>
        public static StageConversionResult Convert(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan pair,
            IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> vertexPlans)
        {
            if (mono == null || stereo == null || pair == null || vertices == null || vertexPlans == null)
                throw new ArgumentNullException();
            return ConvertCore(mono, stereo, pair.Mono, pair.Stereo, pair.Fields, vertices, vertexPlans);
        }

        /// <summary>Corrects only associated canonical first-eye camera-field addresses while retaining both original resource contracts.</summary>
        /// <param name="mono">Complete independently validated original MONO fragment.</param>
        /// <param name="stereo">Complete original SPI fragment, with its original physical carrier or scalar rasterizer-layer signature.</param>
        /// <param name="plan">Both complete original layouts and exact typed native camera-field associations.</param>
        /// <param name="vertices">Every compatible original SPI vertex producer; each must prove the actual source eye and generated link.</param>
        /// <param name="vertexPlans">Complete original metadata for the corresponding vertex producers.</param>
        /// <returns>A caller-owned derivative and report, or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">An input or collection is null.</exception>
        /// <remarks>Only addresses, required private temporaries and an existing exact scalar layer-input lane are adapted.
        /// Every original floating-point/control/resource instruction and both original resource contracts remain retained.
        /// Native values, views, source eye/draw delivery and runtime admission remain unfulfilled.</remarks>
        public static StageConversionResult ConvertWithOriginalResources(byte[] mono, byte[] stereo, OriginalSpiCameraFieldPlan plan,
            IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> vertexPlans)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ConvertCore(mono, stereo, plan.Mono, plan.Stereo, plan.Fields, vertices, vertexPlans, true);
        }

        // The serialized selector owner must derive every compatible fragment before it can prove
        // an unused vertex carrier against the final cohort. This step supplies no companion proof;
        // only that owner's complete subsequent link check can qualify the prepared derivative.
        internal static StageConversionResult PrepareWithOriginalResources(byte[] mono, byte[] stereo, OriginalSpiCameraFieldPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            return ConvertCore(mono, stereo, plan.Mono, plan.Stereo, plan.Fields,
                Array.Empty<byte[]>(), Array.Empty<Original2021StagePlan>(), true, false);
        }

        /// <summary>Identifies an unchanged first-eye read of an explicitly associated original camera matrix.</summary>
        /// <param name="program">Original fragment DXBC; never changed or retained.</param>
        /// <param name="plan">Authenticated original native associations, not supplied values or runtime permission.</param>
        /// <returns>True only for valid original fragment bytecode with a direct first-eye read of an associated matrix.
        /// False grants no fallback or admission; complete conversion must independently validate both originals and every vertex peer.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static bool HasFixedOriginalCameraMatrixRead(byte[] program, OriginalSpiCameraFieldPlan plan)
        {
            if (program == null || plan == null) throw new ArgumentNullException();
            if (!D3D11ProgramValidator.Validate(program).Success) return false;
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(program)).Data);
            var binocular = DxbcOriginalBinocularCameraExpression.ReadOffsets(shader, plan.Stereo);
            return shader.Version >> 16 == 0 && shader.Instructions.Where(i => !IsDeclaration(i.Opcode) && !binocular.Contains(i.Offset)).SelectMany(i => i.Operands)
                .Any(o => o.Kind == Cb && o.Indices.All(index => index.Relative == null)
                    && o.Indices[0].Immediate == plan.Stereo.StereoBuffer && plan.Fields.Any(field => field.Rows == 4
                        && o.Indices[1].Immediate >= field.StereoRow && o.Indices[1].Immediate < field.StereoRow + field.Rows));
        }

        private static StageConversionResult ConvertCore(byte[] mono, byte[] stereo, Original2021StagePlan monoPlan,
            Original2021StagePlan stereoPlan, IReadOnlyList<OriginalStaticFirstEyeField> fieldMaps,
            IReadOnlyList<byte[]> vertices, IReadOnlyList<Original2021StagePlan> vertexPlans, bool independentFields = false,
            bool validateCompanions = true)
        {
            if (mono == null || stereo == null || vertices == null || vertexPlans == null) throw new ArgumentNullException();
            try
            {
                Require(monoPlan.Stage == 0 && stereoPlan.Stage == 0 && stereoPlan.Stereo
                    && stereoPlan.StereoBuffer.HasValue && !stereoPlan.BaseBuffer.HasValue
                    && !stereoPlan.StructuredBufferRegister.HasValue && stereoPlan.Buffers.All(b => b.ElementStrideRows == 0),
                    "Camera correction requires complete non-object fragment layouts");
                var monoBytes = (byte[])mono.Clone(); var original = (byte[])stereo.Clone();
                var monoProof = D3D11Original2021Source.Preserve(monoBytes, monoPlan);
                Require(monoProof.Success, "Camera correction MONO counterpart: " + string.Join("; ", monoProof.Diagnostics));
                var validity = D3D11ProgramValidator.Validate(original);
                Require(validity.Success, "Camera correction original SPI: " + string.Join("; ", validity.Diagnostics));
                var sections = ParseContainer(original); var code = DxbcProgramModel.ShaderSection(sections);
                var shader = DecodeShader(code.Data);
                Require(shader.Version >> 16 == 0, "Camera correction requires an original fragment");
                var inputSection = sections.Single(s => s.Tag == "ISGN"); var inputs = DecodeSignature(inputSection.Data);
                var carriers = inputs.Where(i => i.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && i.SystemValue == 0).ToArray();
                var carrier = carriers.Length == 1 && carriers[0].SemanticIndex == 0 && carriers[0].ComponentType == 1
                    && new[] { 1, 2, 4, 8 }.Contains(carriers[0].Mask) && carriers[0].UsedMask == carriers[0].Mask ? carriers[0] : null;
                if (!independentFields) Require(carrier != null && carrier.Mask == 1,
                    "Camera-position source requires its consumed scalar physical-instance carrier");
                var layers = inputs.Where(i => i.SystemValue == RenderTargetArrayIndex).ToArray();
                var layer = layers.Length == 1 && layers[0].Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                    && layers[0].SemanticIndex == 0 && layers[0].ComponentType == 1 && new[] { 1, 2, 4, 8 }.Contains(layers[0].Mask)
                    && (layers[0].UsedMask == 0 || layers[0].UsedMask == layers[0].Mask) ? layers[0] : null;
                Require(carrier != null || independentFields && layer != null,
                    "Camera correction requires its actual original physical carrier or scalar rasterizer-layer input");
                var sourceInput = carrier ?? layer; int sourceLane = Enumerable.Range(0, 4).Single(lane => (sourceInput.Mask & 1 << lane) != 0);
                var fields = fieldMaps.Where(f => f.StereoRegister == stereoPlan.StereoBuffer && f.EyeStrideRows > 0
                    && (independentFields || f.StereoRow == 64 && f.Rows == 1 && f.EyeStrideRows == 1 && f.Mask == 7)).ToArray();
                Require(fields.Length > 0 && (independentFields || fields.Length == 1), "Camera correction lacks its complete original typed paired fields");
                var monoShader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(monoBytes)).Data);
                if (!independentFields)
                    Require(shader.Instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                        .Any(o => o.Kind == Cb && o.Indices[0].Immediate == stereoPlan.StereoBuffer && o.Indices[1].Relative != null
                            && stereoPlan.StereoBanks.Any(b => b.SourceRow != 64 && o.Indices[1].Immediate >= b.SourceRow
                                && o.Indices[1].Immediate < b.SourceRow + b.RowCount / 2)),
                        "Camera-position correction requires existing original dynamic stereo-camera addressing");
                var binocular = independentFields ? DxbcOriginalBinocularCameraExpression.ReadOffsets(shader, stereoPlan) : new HashSet<int>();
                OriginalStaticFirstEyeField Field(Instruction instruction, Operand operand)
                    => !IsDeclaration(instruction.Opcode) && !binocular.Contains(instruction.Offset) && operand.Kind == Cb
                        && operand.Indices[0].Relative == null && operand.Indices[0].Immediate == stereoPlan.StereoBuffer
                        && operand.Indices[1].Relative == null ? fields.SingleOrDefault(f => operand.Indices[1].Immediate >= f.StereoRow
                            && operand.Indices[1].Immediate < f.StereoRow + f.Rows) : null;
                var reads = shader.Instructions.SelectMany(i => i.Operands.Select(o => new { Instruction = i, Operand = o, Mapping = Field(i, o) }))
                    .Where(read => read.Mapping != null).ToArray();
                Require(reads.Length > 0, "Camera correction has no fixed original camera read to correct");
                foreach (var read in reads)
                {
                    uint monoRow = (uint)read.Mapping.MonoRow + read.Operand.Indices[1].Immediate - (uint)read.Mapping.StereoRow;
                    Require(monoShader.Instructions.Where(i => !IsDeclaration(i.Opcode)).SelectMany(i => i.Operands)
                        .Any(o => o.Kind == Cb && o.Indices.All(index => index.Relative == null)
                            && o.Indices[0].Immediate == read.Mapping.MonoRegister && o.Indices[1].Immediate == monoRow),
                        "Camera correction MONO counterpart does not read the corresponding original field row");
                }
                bool matrices = reads.Any(read => read.Mapping.EyeStrideRows == 4);
                var temporary = shader.Instructions.Where(i => i.Opcode == DclTemps).ToArray(); int privateCount = matrices ? 2 : 1;
                Require(temporary.Length == 1 && temporary[0].Suffix[0] <= 4096 - privateCount, "Camera correction has no private temporary capacity");
                uint eye = temporary[0].Suffix[0], matrixEye = eye + 1;
                bool addLayerDeclaration = false, activateLayer = carrier == null && layer.UsedMask == 0;
                if (carrier == null)
                {
                    var declarations = shader.Instructions.Where(i => IsDeclaration(i.Opcode) && i.Operands.Any(o => o.Kind == Input
                        && o.Indices.Length == 1 && o.Indices[0].Immediate == layer.Register && (o.Components & layer.Mask) != 0)).ToArray();
                    Require(declarations.Length <= 1 && declarations.All(i => i.Opcode == 100 && i.Operands[0].Components == layer.Mask
                        && (i.Words[0] & 0x00fff800u) == 0x800 && i.Suffix.SequenceEqual(new[] { RenderTargetArrayIndex })),
                        "Camera correction layer input has an incompatible original declaration");
                    addLayerDeclaration = declarations.Length == 0;
                }
                var output = new List<Instruction>(); var changed = new HashSet<int>(); int corrected = 0, inserted = 0; bool initialized = false;
                foreach (var instruction in shader.Instructions)
                {
                    if (instruction.Opcode == DclTemps)
                    {
                        var words = (uint[])instruction.Words.Clone(); words[1] += (uint)privateCount;
                        output.Add(DecodeInstruction(words)); changed.Add(instruction.Offset); continue;
                    }
                    if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == stereoPlan.StereoBuffer)
                    {
                        var words = (uint[])instruction.Words.Clone(); words[0] |= 0x800u;
                        words[instruction.Operands[0].Indices[1].WordOffset] = System.Math.Max((uint)reads.Max(read => read.Mapping.StereoRow + 2 * read.Mapping.Rows),
                            instruction.Operands[0].Indices[1].Immediate);
                        output.Add(DecodeInstruction(words)); if (!words.SequenceEqual(instruction.Words)) changed.Add(instruction.Offset); continue;
                    }
                    if (!IsDeclaration(instruction.Opcode) && !initialized)
                    {
                        if (addLayerDeclaration)
                        {
                            output.Add(DecodeInstruction(new uint[] { 0x04000864, 0x00101002u | (uint)layer.Mask << 4, layer.Register, RenderTargetArrayIndex })); inserted++;
                        }
                        output.Add(DecodeInstruction(carrier != null
                            ? new uint[] { 0x07000001, 0x00100012, eye, 0x0010100au | (uint)sourceLane << 4, sourceInput.Register, 0x00004001, 1 }
                            : new uint[] { 0x05000036, 0x00100012, eye, 0x0010100au | (uint)sourceLane << 4, sourceInput.Register })); inserted++;
                        if (matrices)
                        { output.Add(DecodeInstruction(new uint[] { 0x07000029, 0x00100012, matrixEye, 0x0010000a, eye, 0x00004001, 2 })); inserted++; }
                        initialized = true;
                    }
                    var rewritten = new List<uint> { instruction.Words[0] }; bool edited = false;
                    foreach (var operand in instruction.Operands)
                    {
                        var mapping = Field(instruction, operand);
                        if (mapping != null)
                        {
                            Require(((operand.Words[0] >> 25) & 7) == 0, "Camera correction is not a direct original first-eye address");
                            var address = (uint[])operand.Words.Clone(); address[0] |= 3u << 25;
                            rewritten.AddRange(address); rewritten.AddRange(new uint[] { 0x0010000a, mapping.EyeStrideRows == 4 ? matrixEye : eye }); edited = true; corrected++;
                        }
                        else rewritten.AddRange(operand.Words);
                    }
                    rewritten.AddRange(instruction.Suffix);
                    if (edited)
                    { rewritten[0] = rewritten[0] & 0x00ffffffu | (uint)rewritten.Count << 24; output.Add(DecodeInstruction(rewritten.ToArray())); changed.Add(instruction.Offset); }
                    else output.Add(instruction);
                }
                byte[] inputSignature = inputSection.Data;
                if (activateLayer)
                {
                    inputSignature = (byte[])inputSignature.Clone(); int index = System.Array.IndexOf(inputs, layer);
                    inputSignature[8 + index * 24 + 21] = (byte)layer.Mask;
                }
                Require(initialized && corrected == reads.Length, "Camera correction changed a different set of original read occurrences");
                var result = SerializeContainer(sections.Select(section => section == code ? new Section(section.Tag, EncodeShader(shader.Version, output))
                    : section == inputSection ? new Section(section.Tag, inputSignature) : section).ToArray());
                var proof = D3D11Original2021Source.Preserve(result, stereoPlan);
                Require(proof.Success, "Camera correction derivative: " + string.Join("; ", proof.Diagnostics));
                if (validateCompanions)
                {
                    Require(vertices.Count > 0 && vertices.Count == vertexPlans.Count, "Camera correction requires every compatible original vertex producer");
                    for (int i = 0; i < vertices.Count; i++)
                    {
                        Require(vertices[i] != null && vertexPlans[i] != null && vertexPlans[i].Stage == 1 && vertexPlans[i].Stereo,
                            "Camera correction companion is not an original SPI vertex");
                        var link = D3D11Original2021Source.ValidateLink(vertices[i], vertexPlans[i], result, stereoPlan);
                        Require(link.Success, "Camera correction original source-eye companion: " + string.Join("; ", link.Diagnostics));
                    }
                }
                // Preserve(result) reports the derivative. Public source facts must describe the
                // original declaration/read masks, including an originally inactive layer input.
                var originalInputs = shader.Instructions.Where(i => i.Opcode == 98 || i.Opcode == 99 || i.Opcode == 100)
                    .SelectMany(i => i.Operands).Where(o => o.Kind == Input && o.Indices.Length == 1)
                    .GroupBy(o => o.Indices[0].Immediate).ToDictionary(g => g.Key, g => g.Aggregate(0, (mask, o) => mask | o.Components));
                var originalReads = new Dictionary<uint, int>();
                foreach (var instruction in shader.Instructions.Where(i => !IsDeclaration(i.Opcode)))
                for (int position = 0; position < instruction.Operands.Length; position++)
                {
                    var root = instruction.Operands[position];
                    bool destination = position < DxbcStructuredControlFlow.DestinationCount(instruction.Opcode);
                    foreach (var operand in root.Walk().Where(o => o.Kind == Input))
                    {
                        int mask = operand != root ? 1 << operand.Components
                            : destination ? 0 : D3D11Original2021Source.ReadMask(instruction, position, stereoPlan);
                        originalReads.TryGetValue(operand.Indices[0].Immediate, out var previous);
                        originalReads[operand.Indices[0].Immediate] = previous | mask;
                    }
                }
                proof.Report.OriginalInputs = Array.AsReadOnly(inputs.Select(input => new StageInput(input.Name, input.SemanticIndex,
                    input.SystemValue, input.ComponentType, input.Register, input.Mask, input.UsedMask,
                    originalInputs.TryGetValue(input.Register, out var declared) ? declared & input.Mask : 0,
                    originalReads.TryGetValue(input.Register, out var consumed) ? consumed & input.Mask : 0)).ToArray());
                proof.Report.EyeInputRegister = (int)sourceInput.Register;
                proof.Report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(i => i).ToArray());
                proof.Report.OriginalInstructionCount = shader.Instructions.Length;
                proof.Report.UnchangedOriginalInstructionCount = shader.Instructions.Length - changed.Count;
                proof.Report.InsertedInstructionCount = inserted;
                RequireValid(output.Count == proof.Report.OriginalInstructionCount + inserted
                    && proof.Report.UnchangedOriginalInstructionCount + changed.Count == proof.Report.OriginalInstructionCount,
                    "Camera correction derivative instruction report differs");
                return new StageConversionResult(result, proof.Report, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }
    }
}
