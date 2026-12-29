using System;
using System.Linq;
using static ShaderConversion.Core.DxbcFormat;

namespace ShaderConversion.Core
{
    /// <summary>Composes exact original player MONO proof with whole-source-bank SPI adaptation.</summary>
    public static class D3D11Unity2021MonoSource
    {
        /// <summary>Copies and proves the original source, then adds only source-eye bank addressing and SPI routing.</summary>
        /// <param name="source">Exact original player MONO DXBC; copied by each proof and never modified.</param>
        /// <param name="plan">Complete original metadata and fresh full-buffer bank associations.</param>
        /// <returns>A caller-owned derivative/report or typed rejection without partial output.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>Arithmetic, original storage, resources and complete native source-eye words remain preserved obligations.
        /// Both source viewports, same-eye dispatch, OPTIONS3 and resource equality remain unfulfilled; no native producer is supplied.</remarks>
        public static StageConversionResult Convert(byte[] source, Unity2021MonoSourcePlan plan)
        {
            if (source == null || plan == null) throw new ArgumentNullException();
            var bytes = (byte[])source.Clone();
            var original = D3D11Original2021Source.Preserve(bytes, plan.Source);
            if (!original.Success) return original;
            return D3D11MonoToSpiRetargeter.ConvertOriginalBanks(bytes, plan.Bindings, plan.Banks);
        }

        /// <summary>Checks every consumed fragment signature component against a unique definitely written vertex output.</summary>
        /// <param name="vertex">Independently source-qualified generated or retained SPI vertex DXBC.</param>
        /// <param name="fragment">Independently source-qualified generated or retained SPI fragment DXBC.</param>
        /// <returns>Typed complete interface evidence; this does not qualify native inputs or the stage bodies.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <remarks>Callers must reproduce both stage-body proofs and complete source selector associations separately.
        /// Rasterizer front-face inputs need no vertex producer; every other consumed component retains exact semantic, type and written-lane checks.</remarks>
        public static ProgramValidationResult ValidateInterface(byte[] vertex, byte[] fragment)
            => ValidateInterface(vertex, fragment, false);

        internal static ProgramValidationResult ValidatePackedMeshInterface(byte[] vertex, byte[] fragment)
            => ValidateInterface(vertex, fragment, true);

        private static ProgramValidationResult ValidateInterface(byte[] vertex, byte[] fragment, bool rasterizedMesh)
        {
            if (vertex == null || fragment == null) throw new ArgumentNullException();
            try
            {
                var vertexBytes = (byte[])vertex.Clone(); var fragmentBytes = (byte[])fragment.Clone();
                foreach (var bytes in new[] { vertexBytes, fragmentBytes })
                {
                    var valid = D3D11ProgramValidator.Validate(bytes);
                    Require(valid.Success, "Player MONO derivative interface DXBC: " + string.Join("; ", valid.Diagnostics));
                    ValidateChecksum(bytes);
                }
                var v = ParseContainer(vertexBytes); var p = ParseContainer(fragmentBytes);
                var vs = DecodeShader(DxbcProgramModel.ShaderSection(v).Data); var ps = DecodeShader(DxbcProgramModel.ShaderSection(p).Data);
                Require(vs.Version >> 16 == 1 && ps.Version >> 16 == 0 && (vs.Version & 0xffffu) == (ps.Version & 0xffffu),
                    "Player MONO derivative stage models do not link");
                var outputs = DecodeSignature(v.Single(section => section.Tag == "OSGN").Data);
                var inputs = DecodeSignature(p.Single(section => section.Tag == "ISGN").Data);
                var eye = outputs.Where(output => output.SystemValue == RenderTargetArrayIndex).ToArray();
                Require(eye.Length == 1 && eye[0].Name.Equals("SV_RenderTargetArrayIndex", StringComparison.OrdinalIgnoreCase)
                    && eye[0].SemanticIndex == 0 && eye[0].ComponentType == 1 && eye[0].Mask == 1,
                    "Player MONO derivative vertex lacks its scalar UInt32 layer output");
                var written = DxbcAcyclicOutputProof.RequireWrittenOutsideLoops(vs);
                if (rasterizedMesh)
                {
                    // Position feeds the rasterizer even if the fragment has no position input.
                    bool found = false;
                    foreach (var output in outputs)
                    {
                        if (output.SystemValue != Position) continue;
                        Require(!found && output.Name.Equals("SV_Position", StringComparison.OrdinalIgnoreCase) &&
                            output.SemanticIndex == 0 && output.ComponentType == 3 && output.Mask == 15 &&
                            (output.UsedMask & 15) == 0 && written.TryGetValue(output.Register, out int lanes) && (lanes & 15) == 15,
                            "Packed mesh needs one definitely written float4 position outside loops");
                        found = true;
                    }
                    Require(found, "Packed mesh has no rasterizer position");
                }
                foreach (var input in inputs.Where(input => input.UsedMask != 0))
                {
                    if (input.SystemValue == IsFrontFace && input.Name.Equals("SV_IsFrontFace", StringComparison.OrdinalIgnoreCase)
                        && input.SemanticIndex == 0 && input.ComponentType == 1
                        && (input.Mask == 1 || input.Mask == 2 || input.Mask == 4 || input.Mask == 8)) continue;
                    var matches = outputs.Where(output => output.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase)
                        && output.SemanticIndex == input.SemanticIndex).ToArray();
                    Require(matches.Length == 1 && matches[0].SystemValue == input.SystemValue && matches[0].ComponentType == input.ComponentType
                        && (input.UsedMask & ~matches[0].Mask) == 0 && (input.UsedMask & matches[0].UsedMask) == 0
                        && written.TryGetValue(matches[0].Register, out int mask) && (input.UsedMask & ~mask) == 0,
                        "Player MONO derivative fragment lacks a unique written matching vertex producer");
                }
                return new ProgramValidationResult(ProgramRejectionKind.None, new string[0]);
            }
            catch (UnsupportedProgramException error) { return new ProgramValidationResult(error.Kind, new[] { error.Message }); }
        }
    }
}
