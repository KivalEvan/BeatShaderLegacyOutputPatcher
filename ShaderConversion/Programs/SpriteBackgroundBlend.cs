using System;
using System.Collections.Generic;
using ShaderConversion.Core;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion
{
    // The owning material plan qualifies draw state, bindings and finite [0,1] opacity.
    internal static class SpriteBackgroundBlend
    {
        private const int Div = 14, Sample = 69, Utof = 86, DclResource = 88, DclSampler = 90;
        private const int DclLinearInput = 98, DclSystemInput = 100;
        private const int Mask = 0, Swizzle = 1, SelectOne = 2;
        private const int X = 1, XY = 3, Z = 4, RGB = 7, W = 8, XYW = 11, RGBA = 15;
        private const int Xyxx = 4, Xyzx = 36, Xyzw = 228, Wwww = 255;
        private const uint InstructionControls = 0x80fff800u, Texture2D = 3, Texture2DArray = 8, FloatResource = 0x5555;
        private const uint UnmodifiedSampler = 0x00106000, UnmodifiedResourceDeclaration = 0x00107000;
        private const uint Float32 = 3, UInt32 = 1;
        private const int SignatureHeader = 8, SignatureStride = 24, SignatureUsedMask = 21;

        internal readonly struct Address
        {
            internal readonly uint Slot;
            internal readonly uint Row;

            internal Address(uint slot, uint row)
            {
                Slot = slot;
                Row = row;
            }
        }

        internal static byte[] Lower(byte[] vertex, byte[] input, (int Register, int Row)? projectionSign,
            bool stereo, uint background, uint backgroundSampler,
            uint sprite, uint spriteSampler, out Address tint, out Address weight)
        {
            Require(input != null, "Missing sprite background pixel program");
            Require(D3D11ProgramRetargeter.ValidateConsumedStageSignatureLink(vertex, input).Success,
                "Unlinked sprite stages");
            Require(background < 128 && sprite < 128 && background != sprite &&
                backgroundSampler < 16 && spriteSampler < 16 && backgroundSampler != spriteSampler,
                "Sprite and destination must use distinct bounded textures and samplers");
            Validate(input);
            var sections = ParseContainer(input);
            var code = DxbcProgramModel.ShaderSection(sections);
            Require(sections.Length == 3, "Sprite background shader has additional DXBC sections");
            Section inputSignature = null, outputSignature = null;
            foreach (var section in sections)
            {
                if (section.Tag == "ISGN") inputSignature = section;
                if (section.Tag == "OSGN") outputSignature = section;
            }
            Require(inputSignature != null && outputSignature != null, "Missing sprite input or output signature");
            var outputs = DecodeSignature(outputSignature.Data);
            Require(outputs.Length == 1 && IsSemantic(outputs[0], "SV_Target", 0) && outputs[0].Register == 0 &&
                outputs[0].Mask == RGBA && outputs[0].UsedMask == 0 && outputs[0].ComponentType == Float32,
                "Sprite background shader must write exactly one Float32 RGBA target");

            var shader = BorrowDecodedShader(code.Data);
            DxbcProgramModel.RequireStage(shader.Version, 0);
            var instructions = shader.Instructions;
            int declarationCount = 0;
            while (declarationCount < instructions.Length && IsDeclaration(instructions[declarationCount].Opcode))
                declarationCount++;
            Require(instructions.Length - declarationCount == (stereo ? 9 : 8),
                "Expected only the projective sprite color lerp and one return");
            int next = declarationCount;
            var project = Operands(instructions[next++], Div);
            var chooseLayer = stereo ? Operands(instructions[next++], Utof) : null;
            var destinationSample = Operands(instructions[next++], Sample);
            var spriteSample = instructions[next++];
            var spriteColorSample = Operands(spriteSample, Sample);
            var difference = Operands(instructions[next++], Mad);
            var scale = Operands(instructions[next++], Mul);
            var blend = Operands(instructions[next++], Mad);
            var zeroAlpha = Operands(instructions[next++], Mov);
            var exit = instructions[next];
            Operands(exit, Ret);

            uint projected = RegisterIndex(project[0], Temp), screen = RegisterIndex(project[1], Input);
            uint layer = stereo ? RegisterIndex(chooseLayer[1], Input) : uint.MaxValue;
            uint uv = RegisterIndex(spriteColorSample[1], Input);
            uint destinationColor = RegisterIndex(destinationSample[0], Temp);
            uint spriteColor = RegisterIndex(spriteColorSample[0], Temp);
            uint opacity = RegisterIndex(scale[0], Temp);
            // The projector may be reused by its sample, and opacity may occupy the destination's dead W lane.
            Require(projected != spriteColor && destinationColor != spriteColor && opacity != spriteColor &&
                screen != uv && layer != screen && layer != uv, "Sprite background roles have aliased registers");
            Require(MatchRegister(project[0], Temp, projected, Mask, XY) &&
                MatchRegister(project[1], Input, screen, Swizzle, Xyxx) && MatchRegister(project[2], Input, screen, Swizzle, Wwww) &&
                (!stereo || MatchRegister(chooseLayer[0], Temp, projected, Mask, Z) &&
                    MatchRegister(chooseLayer[1], Input, layer, SelectOne, 0)),
                "Expected projective XY divided by W and, for SPI, one flat array layer");
            Require(MatchSample(destinationSample, destinationColor, Temp, projected, stereo ? Xyzx : Xyxx, background, backgroundSampler) &&
                MatchSample(spriteColorSample, spriteColor, Input, uv, Xyxx, sprite, spriteSampler),
                "Expected two plain texture samples with the supplied textures and samplers");

            Address tintAddress = Field(difference[2], Swizzle, Xyzx);
            Address weightAddress = Field(scale[2], SelectOne, 0);
            Require(tintAddress.Slot != weightAddress.Slot || tintAddress.Row != weightAddress.Row,
                "Sprite tint and opacity scale must use distinct buffer rows");
            Require(MatchRegister(difference[0], Temp, spriteColor, Mask, RGB) &&
                MatchRegister(difference[1], Temp, spriteColor, Swizzle, Xyzx) &&
                MatchRegister(difference[3], Temp, destinationColor, Swizzle, Xyzx, modifier: 1),
                "Expected sprite RGB times tint minus destination RGB");
            Require(MatchRegister(scale[0], Temp, opacity, Mask, W) && MatchRegister(scale[1], Temp, spriteColor, SelectOne, 3),
                "Expected sprite alpha times an unsaturated direct opacity scale");
            Require(MatchRegister(blend[0], Output, 0, Mask, RGB) && MatchRegister(blend[1], Temp, opacity, Swizzle, Wwww) &&
                MatchRegister(blend[2], Temp, spriteColor, Swizzle, Xyzx) && MatchRegister(blend[3], Temp, destinationColor, Swizzle, Xyzx) &&
                MatchRegister(zeroAlpha[0], Output, 0, Mask, W) && zeroAlpha[1].Kind == Immediate32 &&
                zeroAlpha[1].Literals.Length == 1 && zeroAlpha[1].Literals[0] == 0,
                "Expected the destination color lerp and positive zero output alpha");

            var replacement = new List<Instruction>(declarationCount + 4);
            bool spriteTexture = false, oldTexture = false, spriteSamplerDeclaration = false, oldSampler = false;
            bool uvInput = false, screenInput = false, layerInput = false, targetOutput = false, temps = false;
            bool tintDeclared = false, weightDeclared = false;
            for (int i = 0; i < declarationCount; i++)
            {
                var declaration = instructions[i];
                var operand = declaration.Operands.Length == 1 ? declaration.Operands[0] : null;
                uint controls = Controls(declaration);
                switch (declaration.Opcode)
                {
                    case DclResource:
                        if (MatchIndexed(operand, UnmodifiedResourceDeclaration, background))
                        {
                            Mark(ref oldTexture, controls == (stereo ? Texture2DArray : Texture2D) << 11 &&
                                declaration.Suffix[0] == FloatResource, "destination texture");
                            continue;
                        }
                        Mark(ref spriteTexture, MatchIndexed(operand, UnmodifiedResourceDeclaration, sprite) &&
                            controls == Texture2D << 11 && declaration.Suffix[0] == FloatResource, "sprite texture");
                        break;
                    case DclSampler:
                        if (MatchIndexed(operand, UnmodifiedSampler, backgroundSampler))
                        {
                            Mark(ref oldSampler, controls == 0, "destination sampler");
                            continue;
                        }
                        Mark(ref spriteSamplerDeclaration, MatchIndexed(operand, UnmodifiedSampler, spriteSampler) && controls == 0,
                            "sprite sampler");
                        break;
                    case DclLinearInput:
                        if (IsRegister(operand, Input, screen))
                        {
                            Mark(ref screenInput, controls == 2u << 11 && MatchRegister(operand, Input, screen, Mask, XYW),
                                "projective screen input");
                            continue;
                        }
                        Mark(ref uvInput, controls == 2u << 11 && MatchRegister(operand, Input, uv, Mask, XY), "sprite UV input");
                        break;
                    case DclSystemInput:
                        Mark(ref layerInput, stereo && controls == 1u << 11 && MatchRegister(operand, Input, layer, Mask, X) &&
                            declaration.Suffix[0] == RenderTargetArrayIndex, "flat rasterizer layer input");
                        continue;
                    case DclCb:
                        Address buffer = Field(operand, Swizzle, Xyzw);
                        Require(controls == 0 && (buffer.Slot == tintAddress.Slot || buffer.Slot == weightAddress.Slot),
                            "Expected only the directly indexed tint and opacity buffers");
                        if (buffer.Slot == tintAddress.Slot) Mark(ref tintDeclared, buffer.Row > tintAddress.Row, "tint buffer");
                        if (buffer.Slot == weightAddress.Slot) Mark(ref weightDeclared, buffer.Row > weightAddress.Row, "opacity buffer");
                        break;
                    case DclOutput:
                        Mark(ref targetOutput, controls == 0 && MatchRegister(operand, Output, 0, Mask, RGBA), "RGBA output");
                        break;
                    case DclTemps:
                        uint count = declaration.Suffix[0];
                        Mark(ref temps, controls == 0 && projected < count && destinationColor < count && spriteColor < count && opacity < count,
                            "temporary count");
                        break;
                    default:
                        throw new UnsupportedProgramException("Additional sprite background shader declaration");
                }
                replacement.Add(declaration);
            }
            Require(spriteTexture && oldTexture && spriteSamplerDeclaration && oldSampler && uvInput && screenInput && layerInput == stereo &&
                targetOutput && temps && tintDeclared && weightDeclared, "Missing sprite background shader declaration");

            var inputs = DecodeSignature(inputSignature.Data);
            ClearCaptureInputUses(inputSignature.Data, inputs, uv, screen, layer);
            try
            {
                D3D11SpiCaptureArray.RequireSpriteProjection(vertex, shader, inputs, instructions[declarationCount], projectionSign);
            }
            catch (UnsupportedProgramException error) when (error.Kind == ProgramRejectionKind.ResourceLimit)
            {
                throw new UnsupportedShaderException("Sprite projection exceeded the optional analysis budget");
            }
            catch (InvalidOperationException)
            {
                throw new UnsupportedShaderException("Ambiguous sprite projection");
            }
            // Fixed-function RGB blending uses the rewritten alpha as its factor; the separate alpha blend writes zero.
            replacement.Add(spriteSample);
            replacement.Add(NewInstruction(Mul, new[] { blend[0].Words, difference[1].Words, difference[2].Words }));
            replacement.Add(NewInstruction(Mul, new[] { zeroAlpha[0].Words, scale[1].Words, scale[2].Words }));
            replacement.Add(exit);
            code.Data = EncodeShader(shader.Version, replacement);
            byte[] result = SerializeContainer(sections);
            Validate(result);
            Require(D3D11ProgramRetargeter.ValidateConsumedStageSignatureLink(vertex, result).Success,
                "Rewritten sprite stages no longer link");
            tint = tintAddress;
            weight = weightAddress;
            return result;
        }

        private static void ClearCaptureInputUses(byte[] signature, SignatureElement[] inputs, uint uv, uint screen, uint layer)
        {
            uint seenRegisters = 0;
            bool foundUv = false, foundScreen = false, foundLayer = false;
            for (int i = 0; i < inputs.Length; i++)
            {
                var input = inputs[i];
                Require(input.Register < 32 && (seenRegisters & 1u << (int)input.Register) == 0,
                    "Sprite background shader has aliased signature registers");
                seenRegisters |= 1u << (int)input.Register;
                if (input.Register == uv || input.Register == screen)
                {
                    int lanes = input.Register == uv ? XY : XYW;
                    Require(input.SystemValue == 0 && input.ComponentType == Float32 && input.UsedMask == lanes &&
                        (input.Mask & lanes) == lanes, "Expected an exclusive Float32 sprite or projective screen varying");
                    if (input.Register == uv)
                    {
                        foundUv = true;
                        continue;
                    }
                    foundScreen = true;
                }
                else if (input.Register == layer)
                {
                    Require(IsSemantic(input, "SV_RenderTargetArrayIndex", RenderTargetArrayIndex) && input.ComponentType == UInt32 &&
                        input.Mask == X && input.UsedMask == X, "Expected the rasterizer's UInt32 array layer varying");
                    foundLayer = true;
                }
                else
                {
                    Require(IsSemantic(input, "SV_Position", Position) && input.UsedMask == 0 && input.Mask == RGBA &&
                        input.ComponentType == Float32, "Additional sprite background shader input semantic");
                    continue;
                }
                signature[SignatureHeader + i * SignatureStride + SignatureUsedMask] = 0;
            }
            Require(foundUv && foundScreen && foundLayer == (layer != uint.MaxValue), "Missing sprite background shader input semantic");
        }

        private static bool IsSemantic(SignatureElement element, string name, uint system)
            => element.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && element.SemanticIndex == 0 && element.SystemValue == system;

        private static bool MatchSample(Operand[] operands, uint color, int coordinateKind, uint coordinate, int swizzle,
            uint resource, uint sampler)
            => MatchRegister(operands[0], Temp, color, Mask, RGBA) && MatchRegister(operands[1], coordinateKind, coordinate, Swizzle, swizzle) &&
                MatchRegister(operands[2], Resource, resource, Swizzle, Xyzw) && MatchIndexed(operands[3], UnmodifiedSampler, sampler);

        private static bool MatchIndexed(Operand operand, uint token, uint register)
            => operand.Words.Length == 2 && operand.Words[0] == token && operand.Words[1] == register;

        private static bool MatchRegister(Operand operand, int kind, uint register, int selection, int components, int modifier = 0)
            => IsRegister(operand, kind, register) && operand.Selection == selection && operand.Components == components &&
                operand.Modifier == modifier && operand.Words.Length == (modifier == 0 ? 2 : 3);

        private static uint RegisterIndex(Operand operand, int kind)
        {
            Require(IsRegister(operand, kind), "Expected a direct sprite background shader register");
            return operand.Indices[0].Immediate;
        }

        private static Address Field(Operand operand, int selection, int components)
        {
            Require(operand.Kind == Cb && operand.Words.Length == 3 && operand.Modifier == 0 &&
                operand.Selection == selection && operand.Components == components,
                "Expected a direct, unmodified sprite material buffer row with the required lanes");
            return new Address(operand.Indices[0].Immediate, operand.Indices[1].Immediate);
        }

        private static void Mark(ref bool declared, bool valid, string role)
        {
            Require(!declared && valid, "Invalid or duplicate sprite background " + role + " declaration");
            declared = true;
        }

        private static Operand[] Operands(Instruction instruction, int opcode)
        {
            Require(instruction.Opcode == opcode && Controls(instruction) == 0,
                "Unexpected opcode, extension or arithmetic modifier in the sprite background lerp");
            return instruction.Operands;
        }

        private static uint Controls(Instruction instruction) => instruction.Words[0] & InstructionControls;

        private static void Validate(byte[] program)
        {
            var proof = D3D11ProgramValidator.Validate(program);
            if (!proof.Success) throw new UnsupportedProgramException(string.Join(" / ", proof.Diagnostics), proof.RejectionKind);
        }
    }
}
