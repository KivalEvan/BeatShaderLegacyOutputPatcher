using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal LegacyMaterialInstancingCapability LegacyMaterialInstancingSource;

        // Retaining the source capability does not select or provide its original
        // instance banks. Only the exact non-instanced material cohort can use it.
        internal sealed class LegacyMaterialInstancingCapability
        {
            private readonly ShaderConversionReport report;
            private readonly HashSet<int> passes;
            private readonly long[] owners;

            internal LegacyMaterialInstancingCapability(ShaderConversionReport report, int[] passes, long[] owners)
            { this.report = report; this.passes = new HashSet<int>(passes); this.owners = (long[])owners.Clone(); }

            internal void Associate(byte[] artifact, Material source, Material original, Func<long, UnityEngine.Object> getOwner,
                PreviewMaterialColorCopy colorCopy, PreviewMaterialPassSelection selection, PreviewMonoShaderContract[] selected)
            {
                Require(source && original && source.shader == original.shader && getOwner != null
                    && (colorCopy == null ? source == original : colorCopy.Material == source && colorCopy.Original == original),
                    "Legacy material capability requires its exact original or checked color-copy identity.");
                colorCopy?.Validate();
                selection.Validate(source);
                Require(selected.Length == passes.Count && selected.All(contract => ReferenceEquals(contract.Report, report)
                    && passes.Contains(contract.PassIndex) && IsSelectedNonInstanced(contract, selection.States)),
                    "Legacy material capability lost its exact non-instanced camera cohort.");
                var matches = owners.Where(id => getOwner(id) == original).ToArray();
                Require(matches.Length == 1, "Legacy material capability requires one exact stored/native Material owner.");
                WithMaterialTree(artifact, report, (tree, assets, manager) =>
                { ValidateLegacyMaterialInstancingPrograms(tree, assets, report); return true; });
                selection.LegacyMaterialInstancingOwner = new PreviewStoredNativeMaterialOwner(original, source.shader,
                    getOwner, new PreviewStoredNativeMaterialFields(matches[0], Array.Empty<string>()));
                selection.LegacyMaterialInstancingColorCopy = colorCopy;
                foreach (var contract in selected) contract.LegacyMaterialInstancingSource = this;
                selection.Validate(source);
            }

            internal bool Matches(PreviewMonoShaderContract contract)
                => ReferenceEquals(contract.Report, report) && passes.Contains(contract.PassIndex)
                    && contract.MaterialPassSelection?.LegacyMaterialInstancingOwner != null
                    && IsSelectedNonInstanced(contract, contract.MaterialPassSelection.States);

            private static bool IsSelectedNonInstanced(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states)
                => contract.NativeMaterialGlobals == NativeMaterialGroup.TypedGlobals && contract.HasNonInstancedViewer
                    && !contract.OriginalSpsView && !contract.NativeMonoCohortView && contract.Capture == null
                    && contract.NativeScheduling == null && !contract.Original2021DiagnosticView && !contract.NativeRendererPropertyBlocks
                    && contract.NativeVariantSelection == null && !contract.SinglePassNativeInputs
                    && states != null && states.TryGetValue("INSTANCING_ON", out bool instanced) && !instanced
                    && states.Where(state => IsObjectInstancingSelector(state.Key)).All(state => !state.Value)
                    && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing
                        || buffer.Name.StartsWith("UnityInstancing_", StringComparison.Ordinal) || buffer.Name == "UnityDrawCallInfo");
        }

        private static LegacyMaterialInstancingCapability ReadLegacyMaterialInstancingCapability(AssetTypeValueField tree,
            AssetsFileInstance assets, ShaderConversionReport report, int[] cameraPasses, long[] owners)
        {
            var schema = ReadSerializationSchema(tree);
            if (schema.IsPlayer || report.MonoToSpi != null || report.OriginalProgramCount <= 0
                || report.OutputProgramCount != 2L * report.OriginalProgramCount || report.OutputProgramCount > 2048
                || report.StageConversions.Count != report.OriginalProgramCount
                || report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                    || requirement.NativeMonoCohort != null) || owners.Length == 0
                || report.StructuralStageOccurrences?.FormatVersion != 1) return null;
            return new LegacyMaterialInstancingCapability(report, cameraPasses, owners);
        }

        private static void ValidateLegacyMaterialInstancingPrograms(AssetTypeValueField tree,
            AssetsFileInstance assets, ShaderConversionReport report)
        {
            Require(report.StructuralStageOccurrences?.FormatVersion == 1,
                "Legacy material capability requires its complete known structural occurrence receipt.");
            var programs = ReadCaptureVariantPrograms(tree, assets);
            Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0
                && report.OutputProgramCount == 2L * report.OriginalProgramCount
                && report.StageConversions.Count == report.OriginalProgramCount
                && report.StageConversions.Select(stage => stage.OriginalProgramIndex).OrderBy(index => index)
                    .SequenceEqual(Enumerable.Range(0, report.OriginalProgramCount).Select(index => (int?)index)),
                "Legacy material capability does not map each original program exactly once.");
            var schema = ReadSerializationSchema(tree);
            bool legacy = UsesLegacyKeywordSchema(tree);
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1, "Legacy material capability requires one complete primary non-player subshader.");
            var originals = new HashSet<int>();
            foreach (var pass in Items(subs[0], "m_Passes"))
            {
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && (!schema.HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage => !pass.Children.Any(child => child.FieldName == stage)
                        || Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Legacy material capability requires complete ordinary non-procedural vertex/fragment passes.");
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    Require(records.Count > 0 && records.Count <= 2048, "Legacy material capability stage records are incomplete or unbounded.");
                    foreach (var record in records.Where(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)))
                    {
                        int index = Number(record, "m_BlobIndex");
                        Require(index >= 0 && index < report.OriginalProgramCount && originals.Add(index),
                            "Legacy material capability original occurrence is missing or ambiguous.");
                    }
                }
            }
            Require(originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount)),
                "Legacy material capability does not retain every original program occurrence.");
            // The existing converter report is the retargeting authority. This is
            // a complete immutable source/output lineage and ABI check, not a new
            // rewrite or an original-instance/native-value producer.
            Require(ReadStructuralStageOccurrences(tree, assets, report, programs) != null,
                "Legacy material capability has no complete source/output occurrence association.");
        }
    }
}
