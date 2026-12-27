using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalPipelineSourceControlProfile
    {
        internal const string Kind = "UnadmittedOriginalPipelineSourceControl";
        internal static ProgramValidationResult Qualify(AssetTypeValueField[] records, UnityProgram[] programs,
            OriginalSpiPipelineSourceLayout[] layouts, out IReadOnlyList<StageConversionReport> reports, out OriginalPipelineControlTuple tuple)
            => QualifyCore(records, programs, layouts, false, out reports, out tuple, out _);

        internal static ProgramValidationResult QualifyWithSourceViewport(AssetTypeValueField[] records, UnityProgram[] programs,
            OriginalSpiPipelineSourceLayout[] layouts, out IReadOnlyList<StageConversionReport> reports,
            out OriginalPipelineControlTuple tuple, out StageConversionResult viewportConversion)
            => QualifyCore(records, programs, layouts, true, out reports, out tuple, out viewportConversion);

        private static ProgramValidationResult QualifyCore(AssetTypeValueField[] records, UnityProgram[] programs,
            OriginalSpiPipelineSourceLayout[] layouts, bool sourceViewport,
            out IReadOnlyList<StageConversionReport> reports, out OriginalPipelineControlTuple tuple,
            out StageConversionResult viewportConversion)
        {
            reports = null; tuple = null; viewportConversion = null;
            try
            {
                var code = programs.Select(p => p.Dxbc).ToArray(); var plans = layouts.Select(l => l.Plan).ToArray();
                var sourcePrograms = records.Select((record, i) => new OriginalPipelineControlProgram(
                    checked((int)Number(record, "m_BlobIndex")), plans[i].Stage, Hash(record.WriteToByteArray(false)),
                    Hash(programs[i].Encode()), Hash(code[i]), plans[i].Stage == 2
                        ? (int?)DxbcOriginalPipelineFormat.Parse(code[i], 2).Shader.Instructions.Single(instruction => instruction.Opcode == 94).Suffix[0] : null)).ToArray();
                var witness = DxbcPipelineSourceControlProof.Read(code, plans);
                var exits = witness.UniformExits.Select(exit => new OriginalPipelineHiddenExit(exit, layouts[exit.StageIndex], sourcePrograms[exit.StageIndex])).ToArray();
                DxbcPipelineSourceControlProof replayed;
                DxbcOriginalPipelineViewportProof viewportProof = null;
                var result = sourceViewport
                    ? D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlViewportLink(code, plans, out reports, out replayed, out viewportProof)
                    : D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlLink(code, plans, out reports, out replayed);
                if (result.Success)
                {
                    var repeated = replayed.UniformExits.Select(exit => new OriginalPipelineHiddenExit(exit, layouts[exit.StageIndex], sourcePrograms[exit.StageIndex])).ToArray();
                    RequirePreserved(exits.Length == repeated.Length && exits.Zip(repeated, (a, b) => a.Same(b)).All(v => v),
                        "Original pipeline native control witness changed during complete proof");
                    OriginalPipelineSourceViewportRoute route = null;
                    if (sourceViewport)
                    {
                        string outputVertexHash = sourcePrograms[0].DxbcSha256; int viewportRegister = -1;
                        if (viewportProof.StereoInstancing)
                        {
                            viewportConversion = D3D11OriginalSourceViewport.RouteOriginalPipelineSource(code[0], reports[0], viewportProof);
                            if (!viewportConversion.Success)
                                return new ProgramValidationResult(viewportConversion.RejectionKind, viewportConversion.Diagnostics);
                            viewportRegister = viewportConversion.Report.EyeOutputRegister;
                            outputVertexHash = Hash(viewportConversion.Program);
                            var routed = new[] { viewportConversion.Program, code[1] };
                            var generated = D3D11OriginalSpiPipelineSource.ValidateOriginalSourceControlGeneratedViewportLink(
                                routed, plans, code[0], reports[0], viewportProof, out _, out _, out _);
                            if (!generated.Success)
                                return new ProgramValidationResult(generated.RejectionKind,
                                    new[] { "Original pipeline generated viewport route: " + string.Join("; ", generated.Diagnostics) });
                        }
                        route = new OriginalPipelineSourceViewportRoute(sourcePrograms[0], sourcePrograms[1], viewportProof.StereoInstancing,
                            viewportProof.PositionInputRegister, viewportProof.PositionConsumedMask, viewportProof.InstanceInputRegister,
                            viewportProof.LayerOutputRegister, viewportProof.LayerOutputMask, viewportRegister, outputVertexHash);
                        if (viewportConversion != null)
                        {
                            var routedReports = reports.ToArray(); routedReports[0] = viewportConversion.Report;
                            reports = System.Array.AsReadOnly(routedReports);
                        }
                    }
                    tuple = new OriginalPipelineControlTuple(sourcePrograms, exits, route);
                }
                return result;
            }
            catch (UnsupportedProgramException e) { return new ProgramValidationResult(e.Kind, new[] { e.Message }); }
            catch (UnsupportedShaderException e) { return new ProgramValidationResult(ProgramRejectionKind.Unsupported, new[] { e.Message }); }
        }
        internal static string Hash(byte[] bytes) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
