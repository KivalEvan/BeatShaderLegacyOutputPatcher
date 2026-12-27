using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Proves complete paired static VS/PS sources before correcting only eye-indexed native reads and SPI routing.</summary>
    public static class D3D11OriginalStaticFirstEyeSource
    {
        /// <summary>Copies and qualifies both originals, then generates same-eye paired field reads and stage routing.</summary>
        /// <param name="mono">Exact original MONO SM4/SM5 stage bytes; its stage must match the paired static source.</param>
        /// <param name="stereo">Exact original static first-eye SM4/SM5 stage bytes, with no existing eye-routing mechanism.</param>
        /// <param name="plan">Complete independently qualified native field/address associations.</param>
        /// <returns>A caller-owned derivative and report, or a typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>Signatures and opaque chunks must match. Non-buffer-declaration words must match after the proved native role mapping,
        /// with an optional exchange of ADD's complete source operands only in the pair comparison. A scalar rasterizer front face may
        /// move from MONO x into a disjoint SPI lane beside an unused layer; exact declaration/read correspondence is checked in a canonical
        /// validation image, then the derivative restores the complete original SPI signature and front-face locations.
        /// The derivative always retains original SPI operand order.
        /// Native source addresses remain static; shader-owned immediate constants and their validated dynamic/OOB-zero behavior remain unchanged.
        /// VS derivatives emit physical parity/layer/viewport; PS derivatives consume the same flat rasterizer eye. Original parity/layer/viewport mechanisms, other eyes,
        /// incomplete VP consumption and ambiguous fields reject. Exact original viewport[E] origin, extent, scissor and depth,
        /// native buffer bits, producers, paired dispatch and OPTIONS3 remain unfulfilled caller obligations.</remarks>
        public static StageConversionResult Convert(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan)
        {
            if (mono == null || stereo == null || plan == null) throw new ArgumentNullException();
            try
            {
                var source = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
                var result = Generate(source, plan);
                Require(result.Success, "Static paired source derivative: " + string.Join("; ", result.Diagnostics));
                return plan.Stereo.Stage == 1 ? D3D11OriginalSourceViewport.Convert(result) : result;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Creates the static paired vertex derivative before its additional source-viewport output is introduced.</summary>
        /// <param name="mono">Exact original MONO vertex bytes.</param>
        /// <param name="stereo">Exact original static first-eye vertex bytes.</param>
        /// <param name="plan">The independently qualified paired source plan.</param>
        /// <param name="convertedVertex">Exact ordinary conversion, including the added viewport routing; replay must reproduce it.</param>
        /// <param name="fragment">One complete selected linked fragment program.</param>
        /// <param name="fragmentPlan">That fragment's original source plan.</param>
        /// <returns>Independent vertex bytes with layer parity retained and implicit viewport zero, or a typed rejection.</returns>
        /// <exception cref="ArgumentNullException">A required byte array or plan is null.</exception>
        /// <remarks>The consumer must prove this for every selected vertex/fragment link and supply an identical full current-camera
        /// viewport for both physical eyes. Existing viewport signatures, fragment viewport consumers and other original source
        /// obligations remain unsupported. This is a separate controlled derivative; it changes no ordinary conversion or admission.</remarks>
        public static StageConversionResult CreateSharedViewportZero(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan,
            byte[] convertedVertex, byte[] fragment, Original2021StagePlan fragmentPlan)
        {
            if (mono == null || stereo == null || plan == null || convertedVertex == null || fragment == null || fragmentPlan == null)
                throw new ArgumentNullException();
            try
            {
                Require(plan.Stereo.Stage == 1 && fragmentPlan.Stage == 0 && fragmentPlan.Stereo,
                    "Shared viewport zero requires a static paired vertex and linked SPI fragment");
                RequireNoViewport(new[] { mono, stereo, fragment });
                var link = ValidateLink(mono, stereo, plan, fragment, fragmentPlan);
                Require(link.Success, "Shared viewport zero complete source link: " + string.Join("; ", link.Diagnostics));
                return GenerateSharedViewportZero(mono, stereo, plan, convertedVertex);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Creates the shared-viewport vertex derivative while retaining an exactly replayed paired fragment correction.</summary>
        /// <param name="mono">Exact original MONO vertex bytes.</param>
        /// <param name="stereo">Exact original static first-eye vertex bytes.</param>
        /// <param name="plan">The independently qualified paired vertex plan.</param>
        /// <param name="convertedVertex">Exact ordinary converted vertex bytes, including added viewport routing.</param>
        /// <param name="monoFragment">Exact original MONO fragment bytes.</param>
        /// <param name="stereoFragment">Exact original static first-eye fragment bytes.</param>
        /// <param name="fragmentPlan">The independently qualified paired fragment plan.</param>
        /// <param name="convertedFragment">Exact ordinary paired fragment correction, retained without changes.</param>
        /// <returns>Independent vertex bytes with layer parity retained and implicit viewport zero, or a typed rejection.</returns>
        /// <exception cref="ArgumentNullException">A required byte array or plan is null.</exception>
        /// <remarks>Both complete original stage pairs and both ordinary conversions must replay exactly. The complete original static
        /// link and corrected same-eye link are independently checked. The consumer must qualify every selected fragment partner and
        /// prove the same current-camera viewport, scissor, depth, target and projection obligations as the unchanged-fragment overload.</remarks>
        public static StageConversionResult CreateSharedViewportZero(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan,
            byte[] convertedVertex, byte[] monoFragment, byte[] stereoFragment, OriginalStaticFirstEyePlan fragmentPlan,
            byte[] convertedFragment)
        {
            if (mono == null || stereo == null || plan == null || convertedVertex == null || monoFragment == null
                || stereoFragment == null || fragmentPlan == null || convertedFragment == null) throw new ArgumentNullException();
            try
            {
                Require(plan.Stereo.Stage == 1 && fragmentPlan.Stereo.Stage == 0,
                    "Shared viewport zero requires complete paired vertex and fragment plans");
                RequireNoViewport(new[] { mono, stereo, monoFragment, stereoFragment, convertedFragment });
                var vertexSource = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
                var fragmentSource = RequirePair((byte[])monoFragment.Clone(), (byte[])stereoFragment.Clone(), fragmentPlan);
                var original = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertexSource.Bytes, StaticPlan(plan),
                    fragmentSource.Bytes, StaticPlan(fragmentPlan));
                Require(original.Success, "Shared viewport zero original paired link: " + string.Join("; ", original.Diagnostics));
                var pixel = Convert(monoFragment, stereoFragment, fragmentPlan);
                Require(pixel.Success && pixel.Program.SequenceEqual(convertedFragment),
                    "Shared viewport zero fragment differs from the complete ordinary conversion replay");
                var generated = GenerateSharedViewportZero(mono, stereo, plan, convertedVertex);
                var linked = D3D11Original2021Source.ValidateLink(generated.Program, plan.Stereo, pixel.Program, fragmentPlan.Stereo);
                Require(linked.Success, "Shared viewport zero corrected paired link: " + string.Join("; ", linked.Diagnostics));
                return generated;
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        private static void RequireNoViewport(IEnumerable<byte[]> programs)
        {
            foreach (var bytes in programs)
            {
                ValidateChecksum(bytes);
                foreach (var signature in ParseContainer(bytes).Where(section => section.Tag == "ISGN" || section.Tag == "OSGN"))
                    Require(!DecodeSignature(signature.Data).Any(element => element.SystemValue == 5
                        || element.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)),
                        "Shared viewport zero cannot replace an authored or observed viewport semantic");
            }
        }

        private static StageConversionResult GenerateSharedViewportZero(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan,
            byte[] convertedVertex)
        {
            var ordinary = Convert(mono, stereo, plan);
            Require(ordinary.Success && ordinary.Program.SequenceEqual(convertedVertex),
                "Shared viewport zero source differs from the complete ordinary conversion replay");
            var source = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
            var generated = Generate(source, plan);
            Require(generated.Success, "Shared viewport zero source generation failed");
            RequireNoViewport(new[] { generated.Program });
            var replay = D3D11OriginalSourceViewport.Convert(generated);
            Require(replay.Success && replay.Program.SequenceEqual(convertedVertex),
                "Shared viewport zero does not recover the exact ordinary routing when replayed");
            return generated;
        }

        /// <summary>Checks original static linkage and corrected SPI linkage before separately proving the added viewport routing.</summary>
        /// <param name="mono">Exact original paired MONO vertex.</param>
        /// <param name="stereo">Exact original static stereo vertex.</param>
        /// <param name="plan">Complete native field associations.</param>
        /// <param name="fragment">Exact unchanged original SPI fragment.</param>
        /// <param name="fragmentPlan">Its unchanged native fields and resources.</param>
        /// <returns>Typed complete original/generated link evidence without source values or native admission.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static ProgramValidationResult ValidateLink(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan,
            byte[] fragment, Original2021StagePlan fragmentPlan)
        {
            if (mono == null || stereo == null || plan == null || fragment == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                var source = RequirePair((byte[])mono.Clone(), (byte[])stereo.Clone(), plan);
                Require(fragmentPlan.Stage == 0 && fragmentPlan.Stereo && !fragmentPlan.StereoBuffer.HasValue && !fragmentPlan.BaseBuffer.HasValue,
                    "Static paired source requires a static original SPI fragment");
                var preserved = D3D11Original2021Source.Preserve(fragment, fragmentPlan);
                Require(preserved.Success, "Static paired source fragment: " + string.Join("; ", preserved.Diagnostics));
                var original = D3D11ProgramRetargeter.ValidateOriginalStaticLink(source.Bytes, StaticPlan(plan), fragment,
                    new ProgramRetargetingPlan(0, fragmentPlan.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows, b.ReadableMasks)),
                        fragmentPlan.Textures, fragmentPlan.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false));
                Require(original.Success, "Static paired original link: " + string.Join("; ", original.Diagnostics));
                var generated = Generate(source, plan);
                Require(generated.Success, "Static paired generated source: " + string.Join("; ", generated.Diagnostics));
                var linked = D3D11Original2021Source.ValidateLink(generated.Program, plan.Stereo, fragment, fragmentPlan);
                Require(linked.Success, "Static paired generated link: " + string.Join("; ", linked.Diagnostics));
                var routed = D3D11OriginalSourceViewport.Convert(generated);
                Require(routed.Success, "Static paired viewport proof: " + string.Join("; ", routed.Diagnostics));
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static ProgramRetargetingPlan StaticPlan(OriginalStaticFirstEyePlan plan, bool mechanics = false)
        {
            var masks = plan.Stereo.Buffers.ToDictionary(b => b.Register, b => new int[b.Rows]);
            foreach (var field in plan.Fields)
                for (int row = 0; row < field.Rows; row++) masks[field.StereoRegister][field.StereoRow + row] |= field.Mask;
            return new ProgramRetargetingPlan(plan.Stereo.Stage, plan.Stereo.Buffers.Select(b => new ConstantBufferSlot(b.Register, b.Rows, masks[b.Register])),
                plan.Stereo.Textures, plan.Stereo.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: mechanics, forwardEye: mechanics && plan.Stereo.Stage == 0);
        }

        private sealed class Source
        {
            internal byte[] Bytes, InputSignature; internal Shader Shader; internal bool UnusedEyeInputTail;
            internal int EyeInputIndex = -1; internal SignatureElement PackedFace;
            internal byte[] OutputSignature;
            internal Dictionary<int, int> OriginalOffsets;
            internal Instruction OriginalLayerDeclaration, OriginalLayerWrite;
            internal Dictionary<uint, uint> OriginalInputRegisters;
        }

        private static Source RequirePair(byte[] mono, byte[] stereo, OriginalStaticFirstEyePlan plan)
        {
            var preserved = D3D11Original2021Source.Preserve(mono, plan.Mono);
            Require(preserved.Success, "Static paired MONO source: " + string.Join("; ", preserved.Diagnostics));
            var monoSections = ParseContainer(mono); var stereoSections = ParseContainer(stereo); ValidateChecksum(stereo);
            var originalStereoShader = DecodeShader(DxbcProgramModel.ShaderSection(stereoSections).Data);
            byte[] originalInputSignature = stereoSections.Single(section => section.Tag == "ISGN").Data;
            byte[] originalOutputSignature = stereoSections.Single(section => section.Tag == "OSGN").Data;
            bool sharedUnusedVertexInput = false;
            Instruction originalLayerDeclaration = null, originalLayerWrite = null;
            if (plan.Stereo.Stage == 1)
                ProjectStaticVertex(ref monoSections, ref stereoSections, out sharedUnusedVertexInput,
                    out originalLayerDeclaration, out originalLayerWrite);
            var monoSignature = monoSections.Single(section => section.Tag == "ISGN").Data;
            var originalStereoSignature = originalInputSignature;
            var stereoSignature = stereoSections.Single(section => section.Tag == "ISGN").Data;
            if (plan.Stereo.Stage == 0 && DecodeSignature(stereoSignature).Any(element => element.SystemValue == RenderTargetArrayIndex
                && element.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase) && element.SemanticIndex == 0
                && element.ComponentType == 1 && element.Mask == 1 && element.UsedMask == 0))
            {
                // Only validation images omit unconsumed, undeclared rasterizer lanes.
                // Generated code restores every original packed signature element.
                monoSignature = ProjectUnusedFrontFace(monoSignature, monoSections);
                stereoSignature = ProjectUnusedFrontFace(stereoSignature, stereoSections);
            }
            var monoInputs = DecodeSignature(monoSignature); var stereoInputs = DecodeSignature(stereoSignature);
            var originalStereoCode = DxbcProgramModel.ShaderSection(stereoSections);
            byte[] packedProjection = null; SignatureElement packedFace = null, packedEye = null;
            Dictionary<uint, uint> originalInputRegisters = null;
            if (plan.Stereo.Stage == 0)
            {
                packedProjection = ProjectPixelInputRegisters(monoSignature, stereoSignature, stereoSections,
                    out originalInputRegisters, out packedEye);
                if (packedProjection != null)
                {
                    stereoSignature = monoSignature;
                    stereoInputs = DecodeSignature(stereoSignature);
                }
                var eyes = stereoInputs.Where(element => element.SystemValue == RenderTargetArrayIndex
                    && element.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase) && element.SemanticIndex == 0
                    && element.ComponentType == 1 && element.Mask == 1 && element.UsedMask == 0).ToArray();
                var monoFaces = monoInputs.Where(IsConsumedFrontFace).ToArray();
                var stereoFaces = stereoInputs.Where(IsConsumedFrontFace).ToArray();
                if (eyes.Length == 1 && monoFaces.Length == 1 && stereoFaces.Length == 1 && monoFaces[0].Mask == 1
                    && monoFaces[0].Register == stereoFaces[0].Register && eyes[0].Register == stereoFaces[0].Register
                    && (eyes[0].Mask & stereoFaces[0].Mask) == 0
                    && monoInputs.Count(element => element.Register == monoFaces[0].Register) == 1
                    && stereoInputs.Count(element => element.Register == stereoFaces[0].Register) == 2)
                {
                    packedFace = stereoFaces[0]; packedEye = eyes[0];
                    // Canonicalize only the comparison/checker image. Original SPI face locations and every original
                    // signature record are restored in the derivative; no ordinary varying is relocated.
                    stereoSignature = ProjectSignature(stereoSignature, element => element.SystemValue == RenderTargetArrayIndex, packedFace, monoFaces[0]);
                    var code = DecodeShader(originalStereoCode.Data);
                    var normalized = code.Instructions.Select(instruction => RemapInput(instruction, packedFace.Register, packedFace.Mask,
                        monoFaces[0].Register, monoFaces[0].Mask)).ToList();
                    packedProjection = SerializeContainer(stereoSections.Select(section => section.Tag == "ISGN" ? new Section(section.Tag, stereoSignature)
                        : section == originalStereoCode ? new Section(section.Tag, EncodeShader(code.Version, normalized)) : section).ToArray());
                    stereoInputs = DecodeSignature(stereoSignature);
                }
            }
            Require(plan.Mono.Stage != 1 || monoInputs.Length > 0, "Static paired vertex source requires original vertex inputs");
            bool Same(SignatureElement a, SignatureElement b) => a.Name == b.Name && a.SemanticIndex == b.SemanticIndex
                && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register
                && a.Mask == b.Mask && a.UsedMask == b.UsedMask;
            bool shared = stereoInputs.Length >= monoInputs.Length && stereoInputs.Take(monoInputs.Length).Zip(monoInputs, Same).All(same => same);
            Require(plan.Stereo.Stage != 1 || stereoInputs.Length > 0, "Static paired vertex source requires original stereo inputs");
            var tail = stereoInputs.LastOrDefault();
            bool unusedTail = packedProjection != null && shared && stereoInputs.Length == monoInputs.Length
                || stereoInputs.Length == monoInputs.Length + 1 && shared && monoInputs.Length > 0
                && tail.Name.Equals(plan.Stereo.Stage == 1 ? "SV_InstanceID" : "SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                && tail.SystemValue == (plan.Stereo.Stage == 1 ? InstanceId : RenderTargetArrayIndex)
                && tail.SemanticIndex == 0 && tail.ComponentType == 1 && tail.Register == monoInputs.Max(input => input.Register) + 1
                && tail.Mask == 1 && tail.UsedMask == 0;
            Require(stereoInputs.Length == monoInputs.Length && shared || unusedTail,
                plan.Stereo.Stage == 1 ? "Static paired source permits only identical inputs or one canonical unused instance signature tail"
                    : "Static paired source permits only identical inputs or one canonical unused layer signature tail");
            Require(unusedTail || monoSignature.SequenceEqual(stereoSignature), "Static paired unchanged input signature bytes differ");
            byte[] projected = packedProjection ?? SerializeContainer(stereoSections.Select(section => section.Tag == "ISGN"
                ? new Section(section.Tag, unusedTail ? monoSignature : stereoSignature) : section).ToArray());
            // The static checker proves complete compiled absence of a declaration/read for the projected unused tail.
            // The derivative restores every original signature record and activates that exact stage-eye tail.
            var staticProof = D3D11ProgramRetargeter.Convert(projected, StaticPlan(plan));
            Require(staticProof.Success && staticProof.Program.SequenceEqual(projected),
                "Static paired stereo source: " + string.Join("; ", staticProof.Diagnostics));
            var monoCode = DxbcProgramModel.ShaderSection(monoSections); var stereoCode = DxbcProgramModel.ShaderSection(stereoSections);
            Require(monoSections.Where(s => s != monoCode && s.Tag != "ISGN").Select(s => s.Tag).SequenceEqual(stereoSections.Where(s => s != stereoCode && s.Tag != "ISGN").Select(s => s.Tag))
                && monoSections.Where(s => s != monoCode && s.Tag != "ISGN").Zip(stereoSections.Where(s => s != stereoCode && s.Tag != "ISGN"), (a, b) => a.Data.SequenceEqual(b.Data)).All(same => same),
                "Static paired source signatures or opaque chunks differ");
            var m = DecodeShader(monoCode.Data);
            var s = DecodeShader(packedProjection == null ? stereoCode.Data : DxbcProgramModel.ShaderSection(ParseContainer(packedProjection)).Data);
            Require(m.Version >> 16 == (uint)plan.Mono.Stage && ((m.Version & 0xffffu) == 0x40 || (m.Version & 0xffffu) == 0x50) && s.Version == m.Version
                && s.Instructions.Last().Opcode == Ret && (plan.Stereo.Stage == 0 || s.Instructions.Count(i => i.Opcode == Ret) == 1),
                "Static paired source requires matching qualified SM4/SM5 stage control flow");
            if (plan.Stereo.Stage == 0)
            {
                // Native-field correspondence below retains every original control-flow word.
                // Qualify each original pixel exit as well as the generated shader's exit proof.
                var outputs = DecodeSignature(stereoSections.Single(section => section.Tag == "OSGN").Data);
                DxbcAcyclicOutputProof.RequirePixelWrittenAtReturns(s, outputs, DxbcStructuredControlFlow.Create(s));
            }
            var monoInstructions = m.Instructions.Where(i => i.Opcode != DclCb).ToArray();
            var stereoInstructions = s.Instructions.Where(i => i.Opcode != DclCb).ToArray();
            Require(monoInstructions.Length == stereoInstructions.Length, "Static paired source non-buffer instruction counts differ");
            var vpReads = new int[4]; var staticPlan = StaticPlan(plan);
            var monoPlan = new ProgramRetargetingPlan(plan.Mono.Stage,
                plan.Mono.Buffers.Select(buffer => new ConstantBufferSlot(buffer.Register, buffer.Rows, buffer.ReadableMasks)),
                plan.Mono.Textures, plan.Mono.Samplers, new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false);
            for (int index = 0; index < monoInstructions.Length; index++)
            {
                var a = monoInstructions[index]; var b = stereoInstructions[index]; var expected = (uint[])a.Words.Clone();
                Require(a.Operands.All(o => o.Indices.All(i => i.Relative == null) || o.Kind == ImmediateCb)
                    && b.Operands.All(o => o.Indices.All(i => i.Relative == null) || o.Kind == ImmediateCb),
                    "Static paired source excludes relative original native addresses");
                if (!IsDeclaration(a.Opcode))
                {
                    for (int position = 0; position < a.Operands.Length; position++)
                    {
                        var operand = a.Operands[position]; if (operand.Kind != Cb) continue;
                        int mask = D3D11ProgramRetargeter.ReadMask(a, position, monoPlan);
                        var matches = plan.Fields.Where(f => f.MonoRegister == operand.Indices[0].Immediate
                            && operand.Indices[1].Immediate >= f.MonoRow && operand.Indices[1].Immediate < f.MonoRow + f.Rows
                            && (mask & f.Mask) != 0).ToArray();
                        Require(matches.Length > 0 && (mask & ~matches.Aggregate(0, (defined, field) => defined | field.Mask)) == 0,
                            "Static paired source read lacks complete field associations");
                        var addresses = matches.Select(field => Tuple.Create(field.StereoRegister,
                            field.StereoRow + operand.Indices[1].Immediate - field.MonoRow)).Distinct().ToArray();
                        Require(addresses.Length == 1, "Static paired packed read maps its consumed components to different addresses");
                        expected[operand.Indices[0].WordOffset] = (uint)addresses[0].Item1;
                        expected[operand.Indices[1].WordOffset] = (uint)addresses[0].Item2;
                    }
                }
                bool same = expected.SequenceEqual(b.Words);
                if (!same && a.Opcode == 0 && b.Opcode == 0 && a.Operands.Length == 3 && b.Operands.Length == 3)
                {
                    // Compilers may exchange ADD's complete source operands when slot
                    // assignment changes. This correspondence check never reorders the
                    // stereo program or claims bit-identical MONO/SPI floating outputs.
                    var left = a.Operands[1]; var right = a.Operands[2];
                    var exchanged = expected.Take(left.Start).Concat(expected.Skip(right.Start).Take(right.End - right.Start))
                        .Concat(expected.Skip(left.Start).Take(left.End - left.Start)).Concat(expected.Skip(right.End));
                    same = exchanged.SequenceEqual(b.Words);
                }
                Require(same, "Static paired source words differ outside proved native role addresses and complete ADD source exchange");
                for (int position = 0; position < b.Operands.Length; position++)
                {
                    var operand = b.Operands[position];
                    if (!IsDeclaration(b.Opcode) && operand.Kind == Cb && operand.Indices[0].Immediate == plan.Stereo.StereoBuffer
                        && operand.Indices[1].Immediate >= 24 && operand.Indices[1].Immediate < 28)
                        vpReads[operand.Indices[1].Immediate - 24] |= D3D11ProgramRetargeter.ReadMask(b, position, staticPlan);
                }
            }
            Require(plan.Stereo.Stage != 1 || vpReads.All(mask => mask == 15), "Static paired source does not consume its complete first-eye VP matrix");
            int eyeIndex = sharedUnusedVertexInput ? Array.FindIndex(DecodeSignature(originalStereoSignature), element => element.SystemValue == InstanceId)
                : unusedTail ? Array.FindIndex(DecodeSignature(originalStereoSignature), element => Same(element, packedEye ?? tail)) : -1;
            RequireValid(!(unusedTail || sharedUnusedVertexInput) || eyeIndex >= 0, "Static paired original unused layer/instance association is missing");
            var projectedShader = DecodeShader(DxbcProgramModel.ShaderSection(ParseContainer(projected)).Data);
            var retained = originalStereoShader.Instructions.Where(instruction => instruction.Offset != originalLayerDeclaration?.Offset && instruction.Offset != originalLayerWrite?.Offset).ToArray();
            RequireValid(retained.Length == projectedShader.Instructions.Length, "Static paired instruction projection changed unrelated source words");
            return new Source { Bytes = projected, Shader = originalStereoShader, InputSignature = originalStereoSignature,
                UnusedEyeInputTail = unusedTail || sharedUnusedVertexInput, EyeInputIndex = eyeIndex, PackedFace = packedFace,
                OutputSignature = originalLayerDeclaration == null ? null : originalOutputSignature,
                OriginalLayerDeclaration = originalLayerDeclaration, OriginalLayerWrite = originalLayerWrite,
                OriginalInputRegisters = originalInputRegisters,
                OriginalOffsets = projectedShader.Instructions.Select((instruction, index) => new { instruction.Offset, Original = retained[index].Offset })
                    .ToDictionary(row => row.Offset, row => row.Original) };
        }

        private static byte[] ProjectPixelInputRegisters(byte[] monoSignature, byte[] stereoSignature, Section[] sections,
            out Dictionary<uint, uint> originalRegisters, out SignatureElement eye)
        {
            originalRegisters = null; eye = null;
            var mono = DecodeSignature(monoSignature); var stereo = DecodeSignature(stereoSignature);
            var eyes = stereo.Where(element => element.SystemValue == RenderTargetArrayIndex
                && element.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == 0 && element.ComponentType == 1 && element.Mask == 1 && element.UsedMask == 0).ToArray();
            if (eyes.Length != 1 || stereo.Count(element => element.Register == eyes[0].Register) != 1) return null;
            var layer = eyes[0]; var ordinary = stereo.Where(element => element != layer).ToArray();
            if (mono.Length != ordinary.Length || mono.Length == 0) return null;
            bool Same(SignatureElement a, SignatureElement b) => a.Name == b.Name && a.SemanticIndex == b.SemanticIndex
                && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Mask == b.Mask && a.UsedMask == b.UsedMask;
            // Existing exact tail handling remains authoritative when no register correspondence is needed.
            if (stereo.Last() == layer && layer.Register == mono.Max(element => element.Register) + 1
                && ordinary.Zip(mono, (a, b) => Same(a, b) && a.Register == b.Register).All(same => same)) return null;
            var pairs = ordinary.Select(element => new { Original = element, Matches = mono.Where(candidate => Same(element, candidate)).ToArray() }).ToArray();
            Require(pairs.All(pair => pair.Matches.Length == 1) && pairs.Select(pair => pair.Matches[0]).Distinct().Count() == mono.Length,
                "Static paired pixel input semantics, types or complete lane masks are not a bijection");
            var groups = pairs.GroupBy(pair => pair.Original.Register).ToArray();
            Require(groups.All(group => group.Select(pair => pair.Matches[0].Register).Distinct().Count() == 1),
                "Static paired pixel register mapping splits a packed input group");
            var mapping = groups.ToDictionary(group => group.Key, group => group.First().Matches[0].Register);
            Require(mapping.Values.Distinct().Count() == mapping.Count,
                "Static paired pixel register mapping overlaps original packed groups");
            var code = DxbcProgramModel.ShaderSection(sections); var shader = DecodeShader(code.Data);
            Require(!shader.Instructions.SelectMany(instruction => instruction.Operands.SelectMany(operand => operand.Walk()))
                .Any(operand => operand.Kind == Input && (operand.Indices.Length != 1 || operand.Indices[0].Relative != null
                    || operand.Indices[0].Immediate == layer.Register)),
                "Static paired pixel layer must have no original declaration or executable read");
            var instructions = shader.Instructions.Select(instruction => RemapInputRegisters(instruction, mapping)).ToList();
            // Declaration/interpolation words and every mapped operand are subsequently compared to MONO in RequirePair.
            // This checker image never changes the original SPI interface or admits a new source value.
            originalRegisters = mapping.ToDictionary(pair => pair.Value, pair => pair.Key); eye = layer;
            return SerializeContainer(sections.Select(section => section == code ? new Section(section.Tag, EncodeShader(shader.Version, instructions))
                : section.Tag == "ISGN" ? new Section(section.Tag, monoSignature) : section).ToArray());
        }

        private static void ProjectStaticVertex(ref Section[] mono, ref Section[] stereo, out bool sharedUnusedInput,
            out Instruction layerDeclaration, out Instruction layerWrite)
        {
            var monoCode = DxbcProgramModel.ShaderSection(mono); var stereoCode = DxbcProgramModel.ShaderSection(stereo);
            var monoShader = DecodeShader(monoCode.Data); var stereoShader = DecodeShader(stereoCode.Data);
            var monoInputs = DecodeSignature(mono.Single(section => section.Tag == "ISGN").Data);
            var stereoInputs = DecodeSignature(stereo.Single(section => section.Tag == "ISGN").Data);
            sharedUnusedInput = DxbcInstanceStageProof.IsSignatureOnlyCarrier(monoShader, monoInputs, false, true)
                && DxbcInstanceStageProof.IsSignatureOnlyCarrier(stereoShader, stereoInputs, false, true);
            if (sharedUnusedInput)
            {
                var a = monoInputs.Single(input => input.SystemValue == InstanceId); var b = stereoInputs.Single(input => input.SystemValue == InstanceId);
                Require(a.Register == b.Register && a.Register == monoInputs.Max(input => input.Register)
                    && b.Register == stereoInputs.Max(input => input.Register)
                    && monoInputs.Where(input => input != a).All(input => input.Register < a.Register)
                    && stereoInputs.Where(input => input != b).All(input => input.Register < b.Register),
                    "Static paired shared unused instance input must occupy the same fresh tail register");
                mono = mono.Select(section => section.Tag == "ISGN" ? new Section(section.Tag, ProjectSignature(section.Data, element => element.SystemValue == InstanceId)) : section).ToArray();
                stereo = stereo.Select(section => section.Tag == "ISGN" ? new Section(section.Tag, ProjectSignature(section.Data, element => element.SystemValue == InstanceId)) : section).ToArray();
            }
            layerDeclaration = layerWrite = null;
            var outputs = DecodeSignature(stereo.Single(section => section.Tag == "OSGN").Data);
            var layers = outputs.Where(element => element.SystemValue == RenderTargetArrayIndex
                || element.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (layers.Length == 0) return;
            var monoOutputs = DecodeSignature(mono.Single(section => section.Tag == "OSGN").Data);
            Require(layers.Length == 1 && !monoOutputs.Any(element => element.SystemValue == RenderTargetArrayIndex),
                "Static paired vertex has ambiguous original layer routing");
            var layer = layers[0]; var ordinary = outputs.Where(element => element != layer).ToArray();
            Require(layer.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase) && layer.SystemValue == RenderTargetArrayIndex
                && layer.SemanticIndex == 0 && layer.ComponentType == 1 && layer.Mask == 1 && layer.UsedMask == 14
                && ordinary.Length > 0 && layer.Register == ordinary.Max(element => element.Register) + 1
                && ordinary.Length == monoOutputs.Length && ordinary.Zip(monoOutputs, (a, b) => a.Name == b.Name && a.SemanticIndex == b.SemanticIndex
                    && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register && a.Mask == b.Mask && a.UsedMask == b.UsedMask).All(same => same),
                "Static paired constant layer must be the sole fresh scalar output after unchanged ordinary outputs");
            var references = stereoShader.Instructions.Where(instruction => instruction.Operands.SelectMany(operand => operand.Walk())
                .Any(operand => operand.Kind == Output && operand.Indices[0].Immediate == layer.Register)).ToArray();
            var declarations = references.Where(instruction => IsDeclaration(instruction.Opcode)).ToArray();
            var writes = references.Where(instruction => !IsDeclaration(instruction.Opcode)).ToArray();
            Require(declarations.Length == 1 && writes.Length == 1 && declarations[0].Opcode == DclOutputSiv
                && declarations[0].Suffix.SequenceEqual(new[] { RenderTargetArrayIndex }) && declarations[0].Operands[0].Components == 1
                && writes[0].Opcode == Mov && (writes[0].Words[0] & 0x00fff800u) == 0 && writes[0].Operands.Length == 2
                && writes[0].Operands[0].Selection == 0 && writes[0].Operands[0].Components == 1 && writes[0].Operands[0].Modifier == 0
                && writes[0].Operands[1].Kind == Immediate32 && writes[0].Operands[1].Modifier == 0
                && writes[0].Operands[1].Literals.SequenceEqual(new[] { 0u }),
                "Static paired vertex requires one original unchanged literal-zero layer write");
            var definite = DxbcAcyclicOutputProof.RequireWritten(stereoShader);
            Require(definite.TryGetValue(layer.Register, out int written) && (written & 1) != 0,
                "Static paired literal layer is not written at every original exit");
            var feature = stereo.SingleOrDefault(section => section.Tag == "SFI0");
            Require(feature != null && feature.Data.SequenceEqual(new byte[] { 0, 32, 0, 0, 0, 0, 0, 0 })
                && !mono.Any(section => section.Tag == "SFI0"), "Static paired constant layer requires only its exact original OPTIONS3 feature");
            layerDeclaration = declarations[0]; layerWrite = writes[0];
            var declaration = layerDeclaration; var write = layerWrite;
            byte[] outputSignature = mono.Single(section => section.Tag == "OSGN").Data;
            stereo = stereo.Where(section => section != feature).Select(section => section.Tag == "OSGN" ? new Section(section.Tag, outputSignature)
                : section == stereoCode ? new Section(section.Tag, EncodeShader(stereoShader.Version,
                    stereoShader.Instructions.Where(instruction => instruction != declaration && instruction != write).ToList())) : section).ToArray();
        }

        private static byte[] ProjectUnusedFrontFace(byte[] signature, Section[] sections)
        {
            var elements = DecodeSignature(signature);
            bool Face(SignatureElement s) => s.SystemValue == IsFrontFace && s.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)
                && s.SemanticIndex == 0 && s.ComponentType == 1 && s.UsedMask == 0
                && (s.Mask == 1 || s.Mask == 2 || s.Mask == 4 || s.Mask == 8);
            var faces = elements.Where(Face).ToArray(); Require(faces.Length <= 1, "Static pixel has ambiguous unused front-face metadata");
            if (faces.Length == 0) return signature;
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data); var face = faces[0];
            foreach (var instruction in shader.Instructions)
            for (int position = 0; position < instruction.Operands.Length; position++)
            {
                var operand = instruction.Operands[position];
                if (operand.Kind != Input || operand.Indices.Length != 1 || operand.Indices[0].Immediate != face.Register) continue;
                int mask = IsDeclaration(instruction.Opcode) ? operand.Components : ReadInputMask(instruction, position);
                Require((mask & face.Mask) == 0, "Static paired unused front-face lane has an original declaration or read");
            }
            return ProjectSignature(signature, Face);
        }

        private static bool IsConsumedFrontFace(SignatureElement element)
            => element.SystemValue == IsFrontFace && element.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)
                && element.SemanticIndex == 0 && element.ComponentType == 1 && element.UsedMask == element.Mask
                && (element.Mask == 1 || element.Mask == 2 || element.Mask == 4 || element.Mask == 8);

        private static byte[] ProjectSignature(byte[] signature, Func<SignatureElement, bool> remove,
            SignatureElement replace = null, SignatureElement replacement = null)
        {
            var elements = DecodeSignature(signature);
            var retained = elements.Select((element, index) => new { element, index }).Where(row => !remove(row.element)).ToArray();
            int delta = checked((elements.Length - retained.Length) * 24), oldEnd = 8 + elements.Length * 24, newEnd = oldEnd - delta;
            var projected = new byte[signature.Length - delta];
            Buffer.BlockCopy(signature, 0, projected, 0, 8); WriteUInt32(projected, 0, (uint)retained.Length);
            for (int n = 0; n < retained.Length; n++)
            {
                Buffer.BlockCopy(signature, 8 + retained[n].index * 24, projected, 8 + n * 24, 24);
                uint name = ReadUInt32(projected, 8 + n * 24); RequireValid(name >= oldEnd, "Static paired semantic string overlaps signature records");
                WriteUInt32(projected, 8 + n * 24, name - (uint)delta);
                if (replace != null && retained[n].element.SystemValue == replace.SystemValue
                    && retained[n].element.Register == replace.Register && retained[n].element.Mask == replace.Mask)
                {
                    WriteUInt32(projected, 8 + n * 24 + 16, replacement.Register);
                    projected[8 + n * 24 + 20] = (byte)replacement.Mask;
                    projected[8 + n * 24 + 21] = (byte)replacement.UsedMask;
                }
            }
            Buffer.BlockCopy(signature, oldEnd, projected, newEnd, signature.Length - oldEnd);
            DecodeSignature(projected); return projected;
        }

        // The rasterizer connects registers and components directly (D3D11.3 section 24.4).
        // Some fullscreen PS signatures omit the VS's unused instance carrier and pack
        // the layer into its lane. Reuse the VS interface with the PS read masks.
        internal static byte[] AlignFullscreenLayer(byte[] vertex, byte[] pixel)
        {
            var outputs = ParseContainer(vertex).FirstOrDefault(s => s.Tag == "OSGN");
            if (outputs == null) return null;
            var vs = DecodeSignature(outputs.Data);
            if (vs.Length < 2) return null;
            var layer = vs[vs.Length - 1];
            var carrier = vs[vs.Length - 2];
            if (layer.SystemValue != RenderTargetArrayIndex || layer.Mask != 2 || layer.UsedMask != (15 ^ layer.Mask) ||
                carrier.SystemValue != 0 || !carrier.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) ||
                carrier.Mask != 1 || carrier.ComponentType != 1 || carrier.SemanticIndex != 0 ||
                carrier.Register != layer.Register) return null;

            var sections = ParseContainer(pixel);
            var inputs = sections.FirstOrDefault(s => s.Tag == "ISGN");
            if (inputs == null) return null;
            var ps = DecodeSignature(inputs.Data);
            if (ps.Length != vs.Length - 1) return null;
            var eye = ps[ps.Length - 1];
            if (eye.SystemValue != RenderTargetArrayIndex || eye.Register != layer.Register ||
                eye.Mask != carrier.Mask || eye.UsedMask != eye.Mask || eye.ComponentType != 1 ||
                eye.SemanticIndex != 0 || !eye.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase))
                return null;
            const int firstUsage = 8 + 21, elementSize = 24;
            var aligned = (byte[])outputs.Data.Clone();
            for (int i = 0; i < ps.Length - 1; i++)
            {
                var a = vs[i]; var b = ps[i];
                if (a.Register == layer.Register || a.Register != b.Register || a.Mask != b.Mask ||
                    a.SystemValue != b.SystemValue || a.SemanticIndex != b.SemanticIndex ||
                    a.ComponentType != b.ComponentType || !a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase)) return null;
                aligned[firstUsage + i * elementSize] = (byte)b.UsedMask;
            }
            aligned[firstUsage + (vs.Length - 2) * elementSize] = 0;
            aligned[firstUsage + (vs.Length - 1) * elementSize] = (byte)layer.Mask;
            var code = DxbcProgramModel.ShaderSection(sections);
            var shader = DecodeShader(code.Data);
            var instructions = new List<Instruction>(shader.Instructions.Length);
            foreach (var instruction in shader.Instructions)
            {
                foreach (var operand in instruction.Operands)
                foreach (var index in operand.Indices)
                    if (index.Relative != null && index.Relative.Walk().Any(o => o.Kind == Input)) return null;
                instructions.Add(RemapInput(instruction, eye.Register, eye.Mask, layer.Register, layer.Mask));
            }
            inputs.Data = aligned;
            code.Data = EncodeShader(shader.Version, instructions);
            return SerializeContainer(sections);
        }

        private static Instruction RemapInput(Instruction instruction, uint fromRegister, int fromMask, uint toRegister, int toMask)
        {
            var words = (uint[])instruction.Words.Clone();
            int fromLane = Enumerable.Range(0, 4).Single(lane => (fromMask & 1 << lane) != 0);
            int toLane = Enumerable.Range(0, 4).Single(lane => (toMask & 1 << lane) != 0);
            foreach (var operand in instruction.Operands)
            {
                if (operand.Kind != Input || operand.Indices.Length != 1 || operand.Indices[0].Relative != null
                    || operand.Indices[0].Immediate != fromRegister) continue;
                if (IsDeclaration(instruction.Opcode))
                {
                    Require(operand.Components == fromMask, "Static paired rasterizer input declaration overlaps another lane");
                    words[operand.Start] = words[operand.Start] & ~0xf0u | (uint)toMask << 4;
                }
                else
                {
                    Require((ReadInputMask(instruction, Array.IndexOf(instruction.Operands, operand)) & ~fromMask) == 0,
                        "Static paired rasterizer input read includes another lane");
                    if (operand.Selection == 2) words[operand.Start] = words[operand.Start] & ~0x30u | (uint)toLane << 4;
                    else
                    {
                        Require(operand.Selection == 1, "Static paired rasterizer input requires scalar/swizzled reads");
                        for (int lane = 0; lane < 4; lane++) if ((operand.Components >> (2 * lane) & 3) == fromLane)
                            words[operand.Start] = words[operand.Start] & ~(3u << (4 + 2 * lane)) | (uint)toLane << (4 + 2 * lane);
                    }
                }
                words[operand.Indices[0].WordOffset] = toRegister;
            }
            return words.SequenceEqual(instruction.Words) ? instruction : DecodeInstruction(words);
        }

        private static int ReadInputMask(Instruction instruction, int position)
        {
            var operand = instruction.Operands[position]; if (operand.Selection == 2) return 1 << operand.Components;
            Require(operand.Selection == 1, "Static paired input read requires a scalar or swizzle");
            int op = instruction.Opcode, active = op == 31 || op == 3 || op == 13 ? 1 : op == 15 ? 3 : op == Dp3 ? 7 : op == 17 ? 15
                : instruction.Operands[0].Kind == Null ? 0 : instruction.Operands[0].Components;
            if (op == Imul || op == Udiv || op == 77) active |= instruction.Operands[1].Kind == Null ? 0 : instruction.Operands[1].Components;
            // Conservatively include all selected coordinate/gradient lanes for texture instructions.
            if (op == 45 || op == ResInfo || op == 69 || op == 71 || op == 72 || op == SampleD || op == SampleB) active = 15;
            int mask = 0; for (int lane = 0; lane < 4; lane++) if ((active & 1 << lane) != 0) mask |= 1 << (operand.Components >> (lane * 2) & 3); return mask;
        }

        private static StageConversionResult Generate(Source source, OriginalStaticFirstEyePlan plan)
        {
            var converted = D3D11ProgramRetargeter.Convert(source.Bytes, StaticPlan(plan, true));
            Require(converted.Success, "Static paired SPI mechanics: " + string.Join("; ", converted.Diagnostics));
            var sections = ParseContainer(converted.Program); var code = DxbcProgramModel.ShaderSection(sections); var shader = DecodeShader(code.Data);
            uint matrix = shader.Instructions.Single(i => i.Opcode == DclTemps).Suffix[0]; uint eye = matrix - 1;
            RequireLimit(matrix < 4096, "Static paired matrix-index temporary budget exceeded");
            var instructions = new List<Instruction>(); bool initialized = false;
            foreach (var instruction in shader.Instructions)
            {
                if (instruction.Opcode == DclTemps)
                { var words = (uint[])instruction.Words.Clone(); words[1]++; instructions.Add(DecodeInstruction(words)); continue; }
                if (instruction.Opcode == DclCb && instruction.Operands[0].Indices[0].Immediate == plan.Stereo.StereoBuffer)
                {
                    var words = (uint[])instruction.Words.Clone(); words[0] |= 0x800u;
                    var extent = plan.Fields.Where(f => f.EyeStrideRows != 0).Max(f => f.StereoRow + f.Rows + f.EyeStrideRows);
                    words[instruction.Operands[0].Indices[1].WordOffset] = Math.Max((uint)extent, instruction.Operands[0].Indices[1].Immediate);
                    instructions.Add(DecodeInstruction(words)); continue;
                }
                var output = DxbcSampleExtensions.CopyPrefix(instruction.Words, instruction); bool edited = false;
                foreach (var operand in instruction.Operands)
                {
                    var field = !IsDeclaration(instruction.Opcode) && operand.Kind == Cb
                        ? plan.Fields.SingleOrDefault(f => f.EyeStrideRows != 0 && f.StereoRegister == operand.Indices[0].Immediate
                            && operand.Indices[1].Immediate >= f.StereoRow && operand.Indices[1].Immediate < f.StereoRow + f.Rows) : null;
                    if (field == null) output.AddRange(operand.Words);
                    else
                    {
                        var words = operand.Words.ToList(); words[0] = words[0] & ~(7u << 25) | 3u << 25;
                        words.AddRange(new uint[] { 0x10000au, field.EyeStrideRows == 4 ? matrix : eye });
                        output.AddRange(words); edited = true;
                    }
                }
                output.AddRange(instruction.Suffix);
                if (edited) output[0] = output[0] & 0x80ffffffu | (uint)output.Count << 24;
                instructions.Add(edited ? DecodeInstruction(output.ToArray()) : instruction);
                if (!initialized && instruction.Opcode == And && IsRegister(instruction.Operands[0], Temp, eye))
                {
                    instructions.Add(NewInstruction(Ishl, new[] { new uint[] { 0x100012u, matrix }, Register(Temp, eye, false), new uint[] { 0x4001u, 2u } }));
                    initialized = true;
                }
            }
            RequireValid(initialized, "Static paired derivative lacks dominating physical parity");
            var inputSignature = sections.Single(section => section.Tag == "ISGN").Data;
            if (source.PackedFace != null)
            {
                var originalEye = DecodeSignature(source.InputSignature)[source.EyeInputIndex];
                // The checker allocated a fresh eye register. Rebind only that new register, then restore
                // the original face lane. Fresh-register allocation ensures neither rewrite aliases source data.
                instructions = instructions.Select(instruction => RemapInput(RemapInput(instruction, source.PackedFace.Register, 1,
                    source.PackedFace.Register, source.PackedFace.Mask), (uint)converted.Report.EyeInputRegister, 1,
                    originalEye.Register, originalEye.Mask)).ToList();
                converted.Report.EyeInputRegister = (int)originalEye.Register;
            }
            if (source.OriginalInputRegisters != null)
            {
                var mapping = new Dictionary<uint, uint>(source.OriginalInputRegisters);
                var originalEye = DecodeSignature(source.InputSignature)[source.EyeInputIndex];
                Require(!mapping.ContainsKey((uint)converted.Report.EyeInputRegister)
                    && !mapping.Values.Contains(originalEye.Register), "Static paired generated eye aliases an original input correspondence");
                mapping.Add((uint)converted.Report.EyeInputRegister, originalEye.Register);
                instructions = instructions.Select(instruction => RemapInputRegisters(instruction, mapping)).ToList();
                converted.Report.EyeInputRegister = (int)originalEye.Register;
            }
            if (source.UnusedEyeInputTail)
            {
                inputSignature = (byte[])source.InputSignature.Clone();
                Require(converted.Report.EyeInputRegister == DecodeSignature(inputSignature)[source.EyeInputIndex].Register,
                    "Static paired derivative must activate the exact original unused input slot");
                inputSignature[8 + source.EyeInputIndex * 24 + 21] = 1;
            }
            if (source.OriginalLayerDeclaration != null)
                Require(converted.Report.EyeOutputRegister == source.OriginalLayerDeclaration.Operands[0].Indices[0].Immediate
                    && instructions.Any(instruction => instruction.Words.SequenceEqual(source.OriginalLayerDeclaration.Words)),
                    "Static paired derivative must retain its original layer declaration and slot");
            var bytes = SerializeContainer(sections.Select(s => s == code ? new Section(s.Tag, EncodeShader(shader.Version, instructions))
                : s.Tag == "ISGN" ? new Section(s.Tag, inputSignature)
                : s.Tag == "OSGN" && source.OutputSignature != null ? new Section(s.Tag, source.OutputSignature) : s).ToArray());
            var final = D3D11Original2021Source.Preserve(bytes, plan.Stereo);
            Require(final.Success, "Static paired generated field/parity/layer proof: " + string.Join("; ", final.Diagnostics));
            var changed = new HashSet<int>(converted.Report.ChangedOriginalInstructionOffsets.Select(offset => source.OriginalOffsets[offset]));
            if (source.OriginalLayerWrite != null) changed.Add(source.OriginalLayerWrite.Offset);
            foreach (var instruction in source.Shader.Instructions)
                if (instruction.Operands.Any(o => o.Kind == Cb && o.Indices[0].Immediate == plan.Stereo.StereoBuffer)) changed.Add(instruction.Offset);
            var report = converted.Report;
            if (source.UnusedEyeInputTail)
            {
                var inputs = report.OriginalInputs;
                report.OriginalInputs = Array.AsReadOnly(DecodeSignature(source.InputSignature).Select(original =>
                    source.PackedFace != null && original.SystemValue == IsFrontFace
                        ? new StageInput(original.Name, original.SemanticIndex, original.SystemValue, original.ComponentType,
                            original.Register, original.Mask, original.UsedMask, original.Mask, original.UsedMask)
                        : source.OriginalInputRegisters != null
                            ? RestoreInput(original, inputs.SingleOrDefault(input => input.Semantic.Equals(original.Name, StringComparison.OrdinalIgnoreCase)
                                && input.SemanticIndex == original.SemanticIndex))
                        : inputs.SingleOrDefault(input => input.Semantic.Equals(original.Name, StringComparison.OrdinalIgnoreCase)
                            && input.SemanticIndex == original.SemanticIndex)
                    ?? new StageInput(original.Name, original.SemanticIndex, original.SystemValue, original.ComponentType,
                        original.Register, original.Mask, original.UsedMask, 0, 0)).ToArray());
            }
            report.ChangedOriginalInstructionOffsets = Array.AsReadOnly(changed.OrderBy(offset => offset).ToArray());
            report.OriginalInstructionCount = source.Shader.Instructions.Length;
            report.UnchangedOriginalInstructionCount = source.Shader.Instructions.Length - changed.Count;
            report.InsertedInstructionCount += source.OriginalLayerDeclaration == null ? 1 : -1;
            RequireValid(instructions.Count == source.Shader.Instructions.Length + report.InsertedInstructionCount, "Static paired derivative/report count differs");
            return new StageConversionResult(bytes, report, new string[0]);
        }

        private static StageInput RestoreInput(SignatureElement original, StageInput projected)
            => new StageInput(original.Name, original.SemanticIndex, original.SystemValue, original.ComponentType,
                original.Register, original.Mask, original.UsedMask, projected?.DeclaredMask ?? 0, projected?.ConsumedMask ?? 0);
    }
}
