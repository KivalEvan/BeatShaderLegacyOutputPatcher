using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Scratch candidate for the existing Core assembly, exercised only by the
    // disposable replay project and excluded from product projects. No program is
    // emitted. A successful receipt qualifies only the bytecode prerequisite
    // for copying the exact original VS into an owned opaque camera-depth draw.
    internal static class DxbcOpaqueDepthEligibility
    {
        // A closed effect-free instruction set prevents future parser extensions
        // from silently admitting atomics, UAV writes or coverage/depth effects.
        private static readonly HashSet<int> ColorInstructions = new HashSet<int>
        {
            0, 1, 11, 12, 14, 15, 16, 17, 24, 25, 26, 27, 28, 29, 30,
            32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 45, 47,
            49, 50, 51, 52, 54, 55, 56, 57, 59, 60, 61, 64, 65, 66,
            67, 68, 69, 71, 72, 73, 74, 75, 77, 78, 79, 80, 84, 85,
            86, 87, 122, 123, 124, 125, 140
        };

        private static readonly HashSet<int> PixelDeclarations = new HashSet<int>
        {
            CustomData, 88, DclCb, 90, 98, 99, 100, DclOutput,
            DclTemps, DclIndexableTemp, 106
        };

        // Caller authenticates the exact original object/slot/pass/tier/keyword
        // association and supplies its pinned receipt hash. This reader then
        // binds the complete bytes and original native plans to that association.
        // It supplies no material/raster-state, native input or scheduling proof.
        internal static ProgramValidationResult Qualify(byte[] originalVertex,
            byte[] originalPixel, OriginalSpiPipelineStagePlan vertexPlan,
            OriginalSpiPipelineStagePlan pixelPlan, string expectedVertexSha256,
            string expectedPixelSha256, string sourceAssociationSha256,
            out Eligibility receipt)
        {
            receipt = null;
            if (originalVertex == null || originalPixel == null || vertexPlan == null || pixelPlan == null)
                throw new ArgumentNullException();
            var vertexBytes = (byte[])originalVertex.Clone();
            var pixelBytes = (byte[])originalPixel.Clone();
            try
            {
                RequireValid(Hash(vertexBytes) == expectedVertexSha256
                    && Hash(pixelBytes) == expectedPixelSha256,
                    "Depth eligibility differs from the authenticated original stage bytes");
                RequireValid(sourceAssociationSha256 != null && sourceAssociationSha256.Length == 64
                    && sourceAssociationSha256.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'),
                    "Depth eligibility requires a pinned original owner/pass/selector association");
                Require(vertexPlan.Stage == 1 && pixelPlan.Stage == 0
                    && vertexPlan.Stereo && pixelPlan.Stereo,
                    "Depth eligibility requires one complete unchanged original SPI vertex/pixel pair");
                foreach (var bytes in new[] { vertexBytes, pixelBytes })
                {
                    var validation = D3D11ProgramValidator.Validate(bytes);
                    if (!validation.Success) return validation;
                }
                var vertex = DxbcOriginalPipelineFormat.Parse(vertexBytes, 1);
                var pixel = DxbcOriginalPipelineFormat.Parse(pixelBytes, 0);
                Require(pixel.Outputs.Length > 0 && pixel.Outputs.All(output =>
                    output.Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase)
                    && output.SystemValue == 0 && output.Register < 8
                    && output.SemanticIndex == output.Register),
                    "Depth eligibility requires original legacy color-only pixel outputs");
                Require(pixel.Outputs.GroupBy(output => output.Register).All(group => group.Count() == 1),
                    "Depth eligibility requires unambiguous original color targets");
                var flags = pixel.Sections.SingleOrDefault(section => section.Tag == "SFI0");
                Require(flags == null || flags.Data.All(value => value == 0),
                    "Depth eligibility has an unqualified pixel feature flag");

                foreach (var instruction in pixel.Shader.Instructions)
                {
                    if (DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode))
                    {
                        Require(PixelDeclarations.Contains(instruction.Opcode),
                            "Depth eligibility has an unqualified pixel declaration");
                        if (instruction.Opcode == CustomData)
                            Require(instruction.Words[0] == (3u << 11 | CustomData),
                                "Depth eligibility permits only the supported readonly immediate constant-buffer CUSTOMDATA class");
                    }
                    else
                    {
                        Require(ColorInstructions.Contains(instruction.Opcode)
                            || instruction.Opcode == 31 || instruction.Opcode == 18
                            || instruction.Opcode == 21 || instruction.Opcode == Ret,
                            "Depth eligibility excludes discard, loops and instructions with unqualified effects");
                        foreach (var destination in instruction.Operands.Take(
                            DxbcStructuredControlFlow.DestinationCount(instruction.Opcode)))
                        {
                            Require(destination.Kind == Temp || destination.Kind == IndexableTemp
                                || destination.Kind == Output || destination.Kind == Null,
                                "Depth eligibility excludes non-color observable pixel writes");
                            if (destination.Kind != Output) continue;
                            Require(destination.Indices.Length == 1 && destination.Indices[0].Relative == null
                                && pixel.Outputs.Any(output => output.Register == destination.Indices[0].Immediate
                                    && (destination.Components & ~output.Mask) == 0),
                                "Depth eligibility writes outside its declared color targets");
                        }
                    }
                    foreach (var operand in instruction.Operands.SelectMany(operand => operand.Walk()))
                        Require(operand.Kind == Temp || operand.Kind == Input || operand.Kind == Output
                            || operand.Kind == IndexableTemp || operand.Kind == Immediate32
                            || operand.Kind == Sampler || operand.Kind == Resource || operand.Kind == Cb
                            || operand.Kind == ImmediateCb || operand.Kind == Null,
                            "Depth eligibility excludes depth, coverage, UAV and unqualified operand kinds");
                }
                // This also rejects early returns and requires every color lane
                // on the one final return; it does not infer safety from keywords.
                var pixelWrites = DxbcAcyclicOutputProof.RequireWritten(pixel.Shader);
                Require(pixel.Outputs.All(output => pixelWrites.TryGetValue(output.Register, out var mask)
                    && ((output.Mask & ~output.UsedMask) & ~mask) == 0),
                    "Depth eligibility lacks definite original color outputs");
                var position = vertex.Outputs.Where(output => output.SystemValue == Position
                    && output.Name.Equals("SV_Position", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(position.Length == 1 && position[0].Mask == 15,
                    "Depth eligibility requires the exact original complete clip-space position");
                var vertexWrites = DxbcAcyclicOutputProof.RequireWritten(vertex.Shader);
                Require(vertexWrites.TryGetValue(position[0].Register, out var positionMask) && positionMask == 15,
                    "Depth eligibility lacks an unconditional complete original position output");
                var link = D3D11OriginalSpiPipelineSource.ValidateLink(
                    new[] { vertexBytes, pixelBytes }, new[] { vertexPlan, pixelPlan }, out var reports);
                if (!link.Success) return link;
                receipt = new Eligibility(Hash(vertexBytes), Hash(pixelBytes), sourceAssociationSha256,
                    vertexPlan, pixelPlan, vertex.Inputs.Select(Describe).ToArray(),
                    vertex.Outputs.Select(Describe).ToArray(), pixel.Shader.Instructions.Length);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error)
            { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static string Describe(SignatureElement element)
            => string.Join("|", element.Name, element.SemanticIndex, element.SystemValue,
                element.ComponentType, element.Register, element.Mask, element.UsedMask);

        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal sealed class Eligibility
        {
            internal Eligibility(string vertex, string pixel, string association,
                OriginalSpiPipelineStagePlan vertexPlan, OriginalSpiPipelineStagePlan pixelPlan,
                string[] vertexInputs, string[] vertexOutputs, int pixelInstructionCount)
            {
                VertexSha256 = vertex; PixelSha256 = pixel; SourceAssociationSha256 = association;
                VertexPlan = vertexPlan; PixelPlan = pixelPlan;
                VertexInputs = Array.AsReadOnly(vertexInputs); VertexOutputs = Array.AsReadOnly(vertexOutputs);
                PixelInstructionCount = pixelInstructionCount;
            }
            internal string VertexSha256 { get; }
            internal string PixelSha256 { get; }
            internal string SourceAssociationSha256 { get; }
            // A future projection must retain every input, matrix/native bank,
            // resource and layer/clip output of the entire unchanged original VS.
            internal OriginalSpiPipelineStagePlan VertexPlan { get; }
            internal OriginalSpiPipelineStagePlan PixelPlan { get; }
            internal IReadOnlyList<string> VertexInputs { get; }
            internal IReadOnlyList<string> VertexOutputs { get; }
            internal int PixelInstructionCount { get; }
            internal bool DepthProgramEmitted => false;
            internal bool AuthoredRasterStatePreservationQualified => false;
            internal bool NativeDepthParticipationQualified => false;
            internal bool RuntimeAdmissionAllowed => false;
        }
    }
}
