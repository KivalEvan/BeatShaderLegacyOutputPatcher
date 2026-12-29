using System;
using System.Collections.Generic;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Qualifies a fixed element0 object source with one undeclared, unread instance signature tail.</summary>
    /// <remarks>The tail supplies no original logical instance. Only a derivative's fresh physical eye input may activate it.
    /// Complete original metadata, source-stage linkage and native draw/resource delivery remain separate requirements.</remarks>
    public static class D3D11OriginalSignatureOnlyInstanceSource
    {
        /// <summary>Describes the unchanged fixed matrix array after proving the instance signature has no compiled use.</summary>
        /// <param name="program">Complete original SM4/SM5 vertex DXBC, copied before inspection.</param>
        /// <param name="objectRegister">Original two-element interleaved matrix array slot.</param>
        /// <returns>The existing fixed element0 descriptor, with no base or logical instance input.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">The signature or original fixed matrix contract is unsupported.</exception>
        public static OriginalInstanceStagePlan Describe(byte[] program, int objectRegister)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try { return D3D11SimpleObjectInstancingContract.Describe(Project((byte[])program.Clone()).Bytes, 1,
                OriginalObjectInstanceMode.OriginalMono, null, objectRegister); }
            catch (UnsupportedProgramException error) { throw new ArgumentException(error.Message, nameof(program), error); }
        }

        /// <summary>Proves the complete original source and returns byte-identical original bytes and original input evidence.</summary>
        /// <param name="program">Complete original vertex DXBC.</param>
        /// <param name="plan">Complete original MONO proof plan retaining its fixed array and every native group/resource.</param>
        /// <returns>A caller-owned unchanged source and report, or a typed rejection without output.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static StageConversionResult Preserve(byte[] program, ProgramRetargetingPlan plan)
        {
            if (program == null || plan == null) throw new ArgumentNullException();
            try
            {
                var source = RequireSource(program, plan);
                RestoreInputEvidence(source.Proof.Report, source.Tail);
                return new StageConversionResult((byte[])program.Clone(), source.Proof.Report, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Appends paired native flat banks and activates the exact unused tail solely as physical eye parity.</summary>
        /// <param name="program">Complete original vertex DXBC, never modified.</param>
        /// <param name="plan">Complete original fixed element0 source plan.</param>
        /// <param name="banks">Complete flat-group banks; the unchanged original instance array cannot be banked.</param>
        /// <returns>Caller-owned SPI bytes/report, or a typed rejection with no partial output.</returns>
        /// <remarks>All original array rows and executable words remain governed by the existing bank proof. No logical shift,
        /// source base, carrier or instance-dependent array selection is inferred. Within the input-signature section, only the original tail UsedMask changes from
        /// zero to one; its declaration is fresh. Native per-eye groups, resources, paired dispatch, source viewports and OPTIONS3
        /// remain unfulfilled. This API supplies no native producer, source camera interpretation or runtime admission.</remarks>
        /// <exception cref="ArgumentNullException">A program, plan or bank sequence is null.</exception>
        public static StageConversionResult ConvertOriginalInstanceBanks(byte[] program, ProgramRetargetingPlan plan,
            IEnumerable<MonoOriginalBufferBank> banks)
        {
            if (program == null || plan == null || banks == null) throw new ArgumentNullException();
            try
            {
                var source = RequireSource(program, plan);
                var converted = D3D11MonoToSpiRetargeter.ConvertOriginalInstanceBanks(source.Bytes, plan, banks);
                Require(converted.Success, "Signature-only source paired banks: " + string.Join("; ", converted.Diagnostics));
                var sections = ParseContainer(converted.Program);
                var inputs = DecodeSignature(sections.Single(section => section.Tag == "ISGN").Data);
                Require(inputs.Length == DecodeSignature(source.Signature).Length && inputs.Last().Register == source.Tail.Register
                    && inputs.Last().SystemValue == InstanceId && converted.Report.EyeInputRegister == source.Tail.Register,
                    "Signature-only derivative did not allocate the exact fresh physical eye slot");
                var signature = (byte[])source.Signature.Clone(); signature[8 + (inputs.Length - 1) * 24 + 21] = 1;
                var bytes = SerializeContainer(sections.Select(section => section.Tag == "ISGN" ? new Section(section.Tag, signature) : section).ToArray());
                var valid = D3D11ProgramValidator.Validate(bytes);
                Require(valid.Success, "Signature-only derivative validation: " + string.Join("; ", valid.Diagnostics));
                valid = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(bytes);
                Require(valid.Success, "Signature-only derivative buffers: " + string.Join("; ", valid.Diagnostics));
                RestoreInputEvidence(converted.Report, source.Tail);
                return new StageConversionResult(bytes, converted.Report, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new StageConversionResult(null, null, new[] { error.Message }, error.Kind); }
        }

        /// <summary>Proves the complete original fixed vertex/static fragment link after qualifying the inert signature tail.</summary>
        /// <param name="vertex">Complete original signature-only fixed vertex.</param>
        /// <param name="vertexPlan">Its complete original metadata plan.</param>
        /// <param name="fragment">Complete original static fragment.</param>
        /// <param name="fragmentPlan">Its complete original metadata/resource plan.</param>
        /// <returns>The existing full consumed-varying and model proof, or a typed rejection.</returns>
        /// <exception cref="ArgumentNullException">A program or plan is null.</exception>
        public static ProgramValidationResult ValidateOriginalLink(byte[] vertex, ProgramRetargetingPlan vertexPlan,
            byte[] fragment, ProgramRetargetingPlan fragmentPlan)
        {
            if (vertex == null || vertexPlan == null || fragment == null || fragmentPlan == null) throw new ArgumentNullException();
            try
            {
                var source = RequireSource(vertex, vertexPlan);
                return D3D11ProgramRetargeter.ValidateOriginalVertexInstanceStaticFragmentLink(source.Bytes, vertexPlan, fragment, fragmentPlan);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }

        internal static byte[] ProjectUnusedMeshInstanceTail(byte[] program) => Project(program).Bytes;

        private sealed class Source
        { internal byte[] Bytes, Signature; internal SignatureElement Tail; internal StageConversionResult Proof; }

        private static Source RequireSource(byte[] program, ProgramRetargetingPlan plan)
        {
            Require(plan.Stage == 1 && !plan.StereoInstancing && !plan.ForwardEye && plan.EyeLocations.Count == 0
                && !plan.StereoBuffer.HasValue && plan.StereoRows.Count == 0 && plan.ObjectInstancing == null
                && plan.InstanceStage != null && plan.InstanceStage.Mode == OriginalObjectInstanceMode.OriginalMono
                && plan.InstanceStage.UsesFixedFirstObjectElement && !plan.InstanceStage.BaseBufferRegister.HasValue
                && !plan.InstanceStage.TransfersInstanceId && plan.InstanceStage.Arrays.Count == 1,
                "Signature-only source requires the complete original fixed element0 vertex plan");
            var source = Project((byte[])program.Clone());
            source.Proof = D3D11ProgramRetargeter.Convert(source.Bytes, plan);
            Require(source.Proof.Success && source.Proof.Program.SequenceEqual(source.Bytes),
                "Signature-only fixed source: " + string.Join("; ", source.Proof.Diagnostics));
            return source;
        }

        private static Source Project(byte[] program)
        {
            var sections = ParseContainer(program); ValidateChecksum(program);
            var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
            Require((shader.Version >> 16) == 1 && ((shader.Version & 0xffffu) == 0x40u || (shader.Version & 0xffffu) == 0x50u),
                "Signature-only fixed source requires an original SM4/SM5 vertex");
            var signature = sections.Single(section => section.Tag == "ISGN").Data; var inputs = DecodeSignature(signature);
            Require(inputs.Length > 1, "Signature-only source requires original ordinary inputs and one unused tail");
            var tail = inputs.Last();
            Require(tail.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && tail.SemanticIndex == 0
                && tail.SystemValue == InstanceId && tail.ComponentType == 1 && tail.Mask == 1 && tail.UsedMask == 0
                && tail.Register < 16 && tail.Register == inputs.Take(inputs.Length - 1).Max(input => input.Register) + 1
                && !inputs.Take(inputs.Length - 1).Any(input => input.SystemValue == InstanceId
                    || input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                "Signature-only source requires exactly one canonical unused fresh-register instance tail");
            Require(!shader.Instructions.SelectMany(instruction => instruction.Operands.SelectMany(operand => operand.Walk()))
                .Any(operand => operand.Kind == Input && (operand.Indices.Any(index => index.Relative != null)
                    || operand.Indices.Last().Immediate == tail.Register)),
                "Signature-only instance tail must have no original declaration or executable read");
            // Remove only the inert record for existing closed proofs. Keep the complete original section for restoration.
            int removal = 8 + (inputs.Length - 1) * 24; var projected = new byte[signature.Length - 24];
            Buffer.BlockCopy(signature, 0, projected, 0, removal);
            Buffer.BlockCopy(signature, removal + 24, projected, removal, signature.Length - removal - 24);
            WriteUInt32(projected, 0, (uint)inputs.Length - 1);
            for (int index = 0; index < inputs.Length - 1; index++)
                WriteUInt32(projected, 8 + index * 24, ReadUInt32(signature, 8 + index * 24) - 24);
            return new Source { Signature = signature, Tail = tail, Bytes = SerializeContainer(sections.Select(section =>
                section.Tag == "ISGN" ? new Section(section.Tag, projected) : section).ToArray()) };
        }

        private static void RestoreInputEvidence(StageConversionReport report, SignatureElement tail)
            => report.OriginalInputs = Array.AsReadOnly(report.OriginalInputs.Concat(new[] { new StageInput(tail.Name, tail.SemanticIndex,
                tail.SystemValue, tail.ComponentType, tail.Register, tail.Mask, tail.UsedMask, 0, 0) }).ToArray());
    }
}
