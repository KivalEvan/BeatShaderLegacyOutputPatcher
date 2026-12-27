using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Describes only the original two-element matrix-array prefix and optional flat instance transfer.</summary>
    /// <remarks>The complete retargeting and stage-link validators must still prove every read, index definition and consumed varying.
    /// This descriptor supplies no draw range, buffer producer, physical instance mapping or runtime admission.</remarks>
    public static class D3D11SimpleObjectInstancingContract
    {
        /// <summary>Describes an original vertex selector with no instance arrays, base buffer or flat instance transfer.</summary>
        /// <remarks>The caller must independently establish absent instance-buffer metadata. MONO may retain only an undeclared, unread genuine instance signature.
        /// SPI retains its canonical genuine input, but this descriptor does not prove its uses: the complete original-source validator must prove each use and eye routing.
        /// This preservation-only profile cannot authorize generic instance retargeting or native draws.</remarks>
        /// <param name="program">Exact original vertex DXBC, including checksum and signatures.</param>
        /// <param name="mode">Original MONO or paired physical stereo mode.</param>
        /// <returns>An explicit immutable profile with no array, base or carrier ownership.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">The input or carrier shape differs from the preservation-only profile.</exception>
        public static OriginalInstanceStagePlan DescribeIdentityOnly(byte[] program, OriginalObjectInstanceMode mode)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try
            {
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                DxbcProgramModel.RequireStage(shader.Version, 1);
                var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                var outputs = DecodeSignature(sections.Single(s => s.Tag == "OSGN").Data);
                Require(!outputs.Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                    "Identity-only source vertices have no flat instance transfer");
                var identity = inputs.Where(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (mode == OriginalObjectInstanceMode.OriginalMono)
                    Require(identity.Length == 0 || DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, inputs, false, true),
                        "Identity-only MONO vertices require an absent or undeclared and unread genuine input");
                else
                {
                    Require(mode == OriginalObjectInstanceMode.PairedStereo, "Unsupported identity-only source mode");
                    var input = DxbcInstanceStageProof.Carrier(inputs, true);
                    var declarations = shader.Instructions.Where(i => i.Opcode >= 95 && i.Opcode <= 100 && i.Operands[0].Kind == Input
                        && i.Operands[0].Indices.Length == 1 && i.Operands[0].Indices[0].Relative == null && i.Operands[0].Indices[0].Immediate == input.Register).ToArray();
                    Require(input.UsedMask == 1 && declarations.Length == 1 && declarations[0].Opcode == DclInputSgv
                        && declarations[0].Suffix.SequenceEqual(new[] { InstanceId }) && declarations[0].Operands[0].Selection == 0
                        && declarations[0].Operands[0].Components == 1 && declarations[0].Operands[0].Modifier == 0,
                        "Identity-only SPI vertices retain one exact genuine input declaration");
                }
                return OriginalInstanceStagePlan.IdentityOnlyVertex(mode);
            }
            catch (UnsupportedProgramException error) { throw new ArgumentException(error.Message, nameof(program), error); }
        }

        /// <summary>Reads an original vertex or fragment program and constructs its closed matrix-array contract.</summary>
        /// <param name="program">Exact original DXBC bytes, including checksum and signatures.</param>
        /// <param name="stage">Vertex 1 or fragment 0.</param>
        /// <param name="mode">Original MONO or paired physical stereo draw mode.</param>
        /// <param name="baseRegister">Original scalar base buffer for an indexed vertex; null for a fragment or a vertex proved to select only fixed element0.</param>
        /// <param name="objectRegister">Original interleaved matrix buffer for a vertex; null for a fragment.</param>
        /// <returns>An immutable descriptor for the existing index/read proof.</returns>
        /// <exception cref="ArgumentNullException">The program is null.</exception>
        /// <exception cref="ArgumentException">The original program does not have the supported prefix, stage or carrier shape.</exception>
        public static OriginalInstanceStagePlan Describe(byte[] program, int stage, OriginalObjectInstanceMode mode, int? baseRegister, int? objectRegister)
        {
            if (program == null) throw new ArgumentNullException(nameof(program));
            try
            {
                Require(stage == 0 || stage == 1, "Simple object instances require a vertex/fragment stage");
                var sections = ParseContainer(program); ValidateChecksum(program);
                var shader = DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                DxbcProgramModel.RequireStage(shader.Version, stage);
                var signature = DecodeSignature(sections.Single(s => s.Tag == (stage == 1 ? "OSGN" : "ISGN")).Data);
                bool transfer = signature.Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                    && !DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, signature, stage == 1);
                if (transfer) DxbcInstanceStageProof.Carrier(signature, false);
                if (stage == 0)
                {
                    Require(!baseRegister.HasValue && !objectRegister.HasValue, "Unread fragment instances have no arrays or base");
                    return new OriginalInstanceStagePlan(stage, mode, null, new OriginalInstanceArrayBinding[0], transfer);
                }
                Require(objectRegister.HasValue, "Original vertex instances require their matrix array");
                var declarations = shader.Instructions.Where(i => i.Opcode == DclCb && i.Operands[0].Indices[0].Immediate == objectRegister.Value).ToArray();
                if (!baseRegister.HasValue)
                {
                    var inputs = DecodeSignature(sections.Single(s => s.Tag == "ISGN").Data);
                    Require(!transfer && (!inputs.Any(s => s.SystemValue == InstanceId || s.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))
                            || DxbcInstanceStageProof.IsSignatureOnlyCarrier(shader, inputs, false, true))
                        && declarations.Length == 1 && declarations[0].Operands[0].Indices.All(i => i.Relative == null)
                        && declarations[0].Operands[0].Indices[1].Immediate == 4 && (declarations[0].Words[0] & 0x00fff800u) == 0,
                        "Fixed object matrix selection requires no consumed original instance input and one static four-row declaration");
                    return new OriginalInstanceStagePlan(stage, mode, null,
                        new[] { new OriginalInstanceArrayBinding(objectRegister.Value, OriginalInstanceArrayProfile.FixedFirstObjectToWorld) }, false);
                }
                Require(declarations.Length == 1 && declarations[0].Operands[0].Indices.All(i => i.Relative == null)
                    && (declarations[0].Words[0] & 0x00fff800u) == 0x800u, "Original matrix array requires one relative declaration");
                var rows = declarations[0].Operands[0].Indices[1].Immediate;
                Require(rows == 12 || rows == 15 || rows == 16 || rows == 18, "Original matrix array has an unqualified declared prefix");
                return new OriginalInstanceStagePlan(stage, mode, baseRegister,
                    new[] { new OriginalInstanceArrayBinding(objectRegister.Value, rows == 18 ? D3D11OriginalLodContract.Describe(program, stage, objectRegister.Value) : rows == 12 ? OriginalInstanceArrayProfile.ObjectToWorld : rows == 15 ? OriginalInstanceArrayProfile.ObjectMatrices : OriginalInstanceArrayProfile.ObjectMatricesFourNormalRows) }, transfer);
            }
            catch (UnsupportedProgramException e) { throw new ArgumentException(e.Message, nameof(program), e); }
        }
    }
}
