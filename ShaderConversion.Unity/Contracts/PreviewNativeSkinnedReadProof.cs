using System;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    // Preparation-time proof for the selected 176-byte extension. Geometry cohorts
    // also retain complete source occurrences and an unchanged per-draw stage ABI.
    internal sealed class PreviewNativeSkinnedReadProof
    {
        private readonly ShaderConversionReport report;
        private readonly int passIndex;
        private readonly PreviewMonoShaderContract.Buffer draw;
        private readonly PreviewMonoShaderContract.Field[] fields;
        private readonly IReadOnlyList<string> programs;
        private readonly IReadOnlyList<int> observedMasks;
        private readonly bool geometry;

        internal PreviewNativeSkinnedReadProof(ShaderConversionReport report, int passIndex,
            PreviewMonoShaderContract.Buffer draw, IEnumerable<string> programs, int[] observedMasks, bool geometry = false)
        {
            this.report = report; this.passIndex = passIndex; this.draw = draw; fields = draw.Fields;
            this.programs = Array.AsReadOnly(programs.ToArray());
            this.observedMasks = Array.AsReadOnly((int[])observedMasks.Clone());
            this.geometry = geometry;
        }

        internal bool Matches(PreviewMonoShaderContract contract)
            => ReferenceEquals(contract.Report, report) && contract.PassIndex == passIndex && contract.Capture == null
                && contract.TriangleGeometryStage == geometry
                && contract.Buffers.Contains(draw) && ReferenceEquals(draw.Fields, fields);

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SerializedFile"] = report.SerializedFile, ["ShaderPathId"] = report.ShaderPathId,
            ["SourcePassIndex"] = passIndex, ["SelectedProgramIdentities"] = programs,
            ["ObservedRowReadMasks"] = observedMasks,
            ["TriangleGeometryStage"] = geometry,
            ["Scope"] = "Exact selected original/added programs; fixed native matrix-field reads only. Padding, unknown addressing and unqualified bindings reject. Native GPU delivery remains unverified."
        };
    }
}
