using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies complete native-free MONO/SPI VS/PS pairs before adding fresh compatibility routing.</summary>
    public static class D3D11OriginalSpiNativeFreeVaryingPair
    {
        /// <summary>Preserves both original pairs and returns separate compatibility derivatives with proved linked routing.</summary>
        /// <remarks>Ordinary vertex attributes, VertexID, varying operations and original clip coordinates retain their exact words.
        /// Physical P and eye E belong only to the generated delivery contract. The caller must preserve source vertex/start/base/index
        /// semantics and original per-logical-instance IA values identically across both paired invocations, source viewport/scissor/depth,
        /// pass state/order, targets, device capability and every compatible selector. No input, native draw or admission is supplied.</remarks>
        /// <param name="mono">Complete original MONO VS then PS containers.</param>
        /// <param name="stereo">Complete original SPI-selector VS then PS containers, identical per stage to MONO.</param>
        /// <param name="monoPlans">Exact empty-native original MONO metadata, VS then PS.</param>
        /// <param name="stereoPlans">Exact empty-native original SPI metadata, VS then PS.</param>
        /// <param name="converted">Caller-owned generated VS then PS, only on complete success.</param>
        /// <returns>Complete source and generated-link evidence, or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">A collection or element is null.</exception>
        public static ProgramValidationResult Convert(IReadOnlyList<byte[]> mono, IReadOnlyList<byte[]> stereo,
            IReadOnlyList<OriginalSpiPipelineStagePlan> monoPlans, IReadOnlyList<OriginalSpiPipelineStagePlan> stereoPlans,
            out IReadOnlyList<StageConversionResult> converted)
        {
            converted = null;
            if (mono == null || stereo == null || monoPlans == null || stereoPlans == null
                || mono.Any(p => p == null) || stereo.Any(p => p == null) || monoPlans.Any(p => p == null) || stereoPlans.Any(p => p == null))
                throw new ArgumentNullException();
            try
            {
                bool NativeFree(OriginalSpiPipelineStagePlan p) => p.Buffers.Count == 0 && p.Textures.Count == 0
                    && p.Samplers.Count == 0 && !p.BaseBuffer.HasValue && !p.StereoBuffer.HasValue
                    && !p.StructuredBufferRegister.HasValue && p.StereoBanks.Count == 0;
                Require(mono.Count == 2 && stereo.Count == 2 && monoPlans.Count == 2 && stereoPlans.Count == 2
                    && monoPlans.Select(p => p.Stage).SequenceEqual(new[] { 1, 0 })
                    && stereoPlans.Select(p => p.Stage).SequenceEqual(new[] { 1, 0 })
                    && monoPlans.All(p => !p.Stereo && NativeFree(p)) && stereoPlans.All(p => p.Stereo && NativeFree(p)),
                    "Native-free varying pair requires complete VS/PS source tuples and empty native metadata");
                var plans = new[] { StaticPlan(1), StaticPlan(0) };
                for (int i = 0; i < 2; i++)
                {
                    Require(mono[i].SequenceEqual(stereo[i]), "Native-free varying pair changes same-stage original body/model/signatures");
                    var decoded = DxbcOriginalPipelineFormat.Parse((byte[])stereo[i].Clone(), stereoPlans[i].Stage);
                    Require(decoded.Inputs.Concat(decoded.Outputs).All(s => s.SystemValue != InstanceId
                        && s.SystemValue != RenderTargetArrayIndex && s.SystemValue != 5
                        && !s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)
                        && !s.Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                        && !s.Name.Equals("SV_ViewportArrayIndex", StringComparison.OrdinalIgnoreCase)),
                        "Native-free varying pair excludes existing source instance/layer/viewport mechanisms");
                    var source = D3D11ProgramRetargeter.ConvertWithOriginalVertexId(stereo[i], plans[i]);
                    Require(source.Success && source.Program.SequenceEqual(stereo[i]), "Native-free varying original stage: " + string.Join("; ", source.Diagnostics));
                    RequireOutputs(decoded);
                }
                foreach (var pair in new[] { mono, stereo })
                {
                    var link = D3D11ProgramRetargeter.ValidateOriginalSourceVertexIdLink(pair[0], plans[0], pair[1], plans[1]);
                    Require(link.Success, "Native-free varying original link: " + string.Join("; ", link.Diagnostics));
                }
                var result = new StageConversionResult[2];
                for (int i = 0; i < 2; i++)
                {
                    result[i] = D3D11ProgramRetargeter.ConvertWithOriginalVertexId(stereo[i], DeliveryPlan(stereoPlans[i].Stage));
                    Require(result[i].Success, "Native-free varying compatibility stage: " + string.Join("; ", result[i].Diagnostics));
                    if (i == 0) result[i] = D3D11OriginalSourceViewport.Convert(result[i]);
                    Require(result[i].Success, "Native-free varying compatibility viewport: " + string.Join("; ", result[i].Diagnostics));
                }
                var final = D3D11Original2021Source.ValidateLink(result[0].Program, FlatPlan(1), result[1].Program, FlatPlan(0));
                Require(final.Success, "Native-free varying complete generated link: " + string.Join("; ", final.Diagnostics));
                for (int i = 0; i < 2; i++)
                {
                    RequireOutputs(DxbcOriginalPipelineFormat.Parse(result[i].Program, stereoPlans[i].Stage));
                    RequireOriginalWords(stereo[i], result[i].Program);
                }
                converted = Array.AsReadOnly(result);
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        private static void RequireOutputs(DxbcOriginalPipelineFormat.Decoded decoded)
        {
            var written = DxbcAcyclicOutputProof.RequireWritten(decoded.Shader);
            Require(decoded.Outputs.All(s => written.TryGetValue(s.Register, out int mask) && (mask & s.Mask) == s.Mask),
                "Native-free varying pair requires every output lane definitely written at the completed exit");
        }

        private static void RequireOriginalWords(byte[] source, byte[] generated)
        {
            var sourceSections = ParseContainer(source); var targetSections = ParseContainer(generated);
            foreach (string tag in new[] { "ISGN", "OSGN" })
            {
                var a = DecodeSignature(sourceSections.Single(section => section.Tag == tag).Data);
                var b = DecodeSignature(targetSections.Single(section => section.Tag == tag).Data);
                Require(b.Length >= a.Length && a.Zip(b, (x, y) => x.Name == y.Name && x.SemanticIndex == y.SemanticIndex
                    && x.SystemValue == y.SystemValue && x.ComponentType == y.ComponentType && x.Register == y.Register
                    && x.Mask == y.Mask && x.UsedMask == y.UsedMask).All(same => same),
                    "Native-free varying derivative changed an original interface element");
            }
            var original = DecodeShader(DxbcProgramModel.ShaderSection(sourceSections).Data);
            var target = DecodeShader(DxbcProgramModel.ShaderSection(targetSections).Data);
            int cursor = 0;
            foreach (var instruction in original.Instructions)
            {
                if (instruction.Opcode == DclTemps) continue;
                while (cursor < target.Instructions.Length && !target.Instructions[cursor].Words.SequenceEqual(instruction.Words)) cursor++;
                Require(cursor < target.Instructions.Length, "Native-free varying derivative changed an original instruction");
                cursor++;
            }
        }

        private static Original2021StagePlan FlatPlan(int stage) => new Original2021StagePlan(stage, true,
            new Original2021Buffer[0], new TextureSlot[0], new int[0], null, new StereoRowMapping[0], null);
        private static ProgramRetargetingPlan DeliveryPlan(int stage) => new ProgramRetargetingPlan(stage,
            new ConstantBufferSlot[0], new TextureSlot[0], new int[0], new BufferScalarLocation[0], null,
            new StereoRowMapping[0], stereoInstancing: true, forwardEye: true);
        private static ProgramRetargetingPlan StaticPlan(int stage) => new ProgramRetargetingPlan(stage,
            new ConstantBufferSlot[0], new TextureSlot[0], new int[0], new BufferScalarLocation[0], null,
            new StereoRowMapping[0], stereoInstancing: false, forwardEye: false);
    }
}
