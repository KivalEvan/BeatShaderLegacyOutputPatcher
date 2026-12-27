using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Reuses original-bank conversion for exact native-free static MONO/SPI stage pairs.</summary>
    public static class D3D11OriginalSpiNativeFreePair
    {
        /// <summary>Preserves both source programs and adds fresh eye routing only to a compatibility copy.</summary>
        /// <remarks>Both exact same-stage bodies and metadata must be native-free, with empty original inputs.
        /// Complete compatible generated links, original pass/clip/viewport/draw services and device capability remain required.
        /// Constant output is not classified as inert. No producer or native admission is supplied.</remarks>
        /// <param name="mono">Exact original MONO stage.</param>
        /// <param name="stereo">Exact original SPI-selector stage.</param>
        /// <param name="monoPlan">Complete original MONO metadata.</param>
        /// <param name="stereoPlan">Complete original SPI-selector metadata.</param>
        /// <returns>A caller-owned compatibility derivative or typed rejection.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        public static StageConversionResult Convert(byte[] mono, byte[] stereo, OriginalSpiPipelineStagePlan monoPlan, OriginalSpiPipelineStagePlan stereoPlan)
        {
            if (mono == null || stereo == null || monoPlan == null || stereoPlan == null) throw new ArgumentNullException();
            try
            {
                bool NativeFree(OriginalSpiPipelineStagePlan p) => (p.Stage == 0 || p.Stage == 1) && p.Buffers.Count == 0
                    && p.Textures.Count == 0 && p.Samplers.Count == 0 && !p.BaseBuffer.HasValue && !p.StereoBuffer.HasValue
                    && !p.StructuredBufferRegister.HasValue && p.StereoBanks.Count == 0;
                Require(NativeFree(monoPlan) && NativeFree(stereoPlan) && monoPlan.Stage == stereoPlan.Stage
                    && !monoPlan.Stereo && stereoPlan.Stereo && mono.SequenceEqual(stereo),
                    "Native-free static pair requires exact matching original model/body and empty native metadata");
                var decoded = DxbcOriginalPipelineFormat.Parse((byte[])stereo.Clone(), stereoPlan.Stage);
                Require(decoded.Inputs.Length == 0, "Native-free static pair requires empty original input signatures");
                var plan = new ProgramRetargetingPlan(stereoPlan.Stage, new ConstantBufferSlot[0], new TextureSlot[0], new int[0],
                    new BufferScalarLocation[0], null, new StereoRowMapping[0], stereoInstancing: false, forwardEye: false);
                var pair = D3D11OriginalStaticSourcePair.Validate(mono, plan, stereo, plan, new OriginalStaticFirstEyeField[0]);
                Require(pair.Success, "Native-free complete static source pair: " + string.Join("; ", pair.Diagnostics));
                var converted = D3D11MonoToSpiRetargeter.ConvertOriginalBanks(stereo, plan, new MonoOriginalBufferBank[0]);
                Require(converted.Success, "Native-free original-bank conversion: " + string.Join("; ", converted.Diagnostics));
                return stereoPlan.Stage == 1 ? D3D11OriginalSourceViewport.Convert(converted) : converted;
            }
            catch (UnsupportedProgramException e) { return new StageConversionResult(null, null, new[] { e.Message }, e.Kind); }
        }
    }
}
