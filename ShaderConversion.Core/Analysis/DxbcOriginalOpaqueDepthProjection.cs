using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    // Scratch Core overlay only. No product project includes this source.
    internal static class DxbcOriginalOpaqueDepthProjection
    {
        internal static Projection Create(byte[] originalVertex, byte[] originalPixel,
            OriginalSpiPipelineStagePlan vertexPlan, OriginalSpiPipelineStagePlan pixelPlan,
            string vertexSha256, string pixelSha256, string sourceAssociationSha256)
        {
            if (originalVertex == null || originalPixel == null) throw new ArgumentNullException();
            var vertex = (byte[])originalVertex.Clone();
            var sourcePixel = (byte[])originalPixel.Clone();
            var eligibility = DxbcOpaqueDepthEligibility.Qualify(vertex, sourcePixel,
                vertexPlan, pixelPlan, vertexSha256, pixelSha256, sourceAssociationSha256, out var receipt);
            if (!eligibility.Success)
                throw new UnsupportedProgramException(string.Join("; ", eligibility.Diagnostics), eligibility.RejectionKind);
            var originalFragment = DxbcOriginalPipelineFormat.Parse(sourcePixel, 0);
            var emptySignature = new byte[8];
            WriteUInt32(emptySignature, 4, 8);
            uint model = originalFragment.Shader.Version;
            Require(model == 0x40u || model == 0x50u, "Opaque depth projection needs its original supported pixel model");
            var pixel = SerializeContainer(new[]
            {
                new Section("ISGN", (byte[])emptySignature.Clone()),
                new Section("OSGN", (byte[])emptySignature.Clone()),
                new Section(model == 0x40u ? "SHDR" : "SHEX",
                    EncodeShader(model, new List<Instruction> { NewInstruction(Ret, new uint[0][]) }))
            });
            var structural = D3D11ProgramValidator.Validate(pixel);
            Require(structural.Success, "Opaque depth fragment structure: " + string.Join("; ", structural.Diagnostics));
            var emptyPixelPlan = new OriginalSpiPipelineStagePlan(0, true, new Original2021Buffer[0],
                new TextureSlot[0], new int[0], null, new StereoRowMapping[0], null);
            var link = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { vertex, pixel },
                new[] { vertexPlan, emptyPixelPlan }, out _);
            Require(link.Success, "Opaque depth unchanged-VS/minimal-PS link: " + string.Join("; ", link.Diagnostics));
            var decoded = DxbcOriginalPipelineFormat.Parse(pixel, 0);
            Require(decoded.Inputs.Length == 0 && decoded.Outputs.Length == 0
                && decoded.Shader.Instructions.Length == 1 && decoded.Shader.Instructions[0].Opcode == Ret,
                "Opaque depth fragment differs from its empty-input/output, effect-free RET body");
            Require(Hash(vertex) == receipt.VertexSha256,
                "Opaque depth projection changed original vertex bytes");
            return new Projection(vertex, pixel, receipt, emptyPixelPlan);
        }

        private static string Hash(byte[] bytes)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal sealed class Projection
        {
            private readonly byte[] vertex, pixel;
            internal Projection(byte[] vertex, byte[] pixel, DxbcOpaqueDepthEligibility.Eligibility source,
                OriginalSpiPipelineStagePlan pixelPlan)
            {
                this.vertex = vertex; this.pixel = pixel; Source = source;
                PixelPlan = pixelPlan; PixelSha256 = Hash(pixel);
            }
            internal DxbcOpaqueDepthEligibility.Eligibility Source { get; }
            internal OriginalSpiPipelineStagePlan VertexPlan => Source.VertexPlan;
            internal OriginalSpiPipelineStagePlan PixelPlan { get; }
            internal string VertexSha256 => Source.VertexSha256;
            internal string OriginalPixelSha256 => Source.PixelSha256;
            internal string PixelSha256 { get; }
            internal byte[] CopyVertex() => (byte[])vertex.Clone();
            internal byte[] CopyPixel() => (byte[])pixel.Clone();
            internal bool PreservesCompleteOriginalVertexInputs => true;
            internal bool HistoricalNativeBufferBitsRecovered => false;
            internal bool RasterStateQualified => false;
            internal bool NativeDepthParticipationQualified => false;
            internal bool RuntimeAdmissionAllowed => false;
        }
    }
}
