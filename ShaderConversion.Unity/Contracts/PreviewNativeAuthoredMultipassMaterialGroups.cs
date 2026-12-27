using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Reads a complete ordinary camera-pass family retaining each pass's authored native Material groups.</summary>
        /// <param name="bytes">Exact converted archive retaining all original and added programs.</param>
        /// <param name="report">Complete source/added report for its exact Shader member and PathID.</param>
        /// <returns>A distinct ordered two-to-eight-pass static-renderer family; no native objects or input values are created.</returns>
        /// <remarks>Every selected camera pass must already belong to the existing ordinary camera family. Retained ordinary ForwardAdd
        /// passes keep their original programs and deferred scheduling policy; they receive no input service or draw. Each camera cohort must separately
        /// prove complete typed authored groups, the canonical native object prefix and existing input services. Resolve requires the
        /// exact stored/native Material getter and retains all passes, source selectors, state and property-block precedence.
        /// This metadata qualification supplies no missing vertex value and grants no default or DrawMesh admission.</remarks>
        /// <exception cref="ArgumentNullException">The archive or report is absent.</exception>
        /// <exception cref="NotSupportedException">A pass, source cohort, native input producer or authored group is unsupported.</exception>
        /// <exception cref="System.IO.InvalidDataException">Exact source, program, selector, channel or layout provenance disagrees.</exception>
        public static PreviewMaterialPassFamily ReadNativeAuthoredMultipassMaterialGroupsFamily(byte[] bytes, ShaderConversionReport report)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (!HasNativeAuthoredMaterialGroupReport(report))
                throw new NotSupportedException("Native authored camera passes require a complete ordinary source/stage association report.");
            var ordinary = ReadMaterialCameraPassFamily(bytes, report);
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm");
                var subshaders = Items(parsed, "m_SubShaders");
                Require(subshaders.Count == 1 && HasNoNonModifiableTextures(tree),
                    "Native authored camera passes require one complete source subshader without immutable texture overrides.");
                var passes = Items(subshaders[0], "m_Passes");
                var selected = ordinary.CameraPassIndices.ToArray();
                Require(selected.Length >= 2 && selected.Length <= 8 && passes.Count <= 8
                    && selected.SequenceEqual(Enumerable.Range(0, passes.Count).Where(index => IsAssociatedCameraPass(passes[index], UsesLegacyKeywordSchema(tree)))),
                    "Native authored camera passes require the complete ordered selected camera-pass set.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                if (selected.Length != passes.Count)
                {
                    if (report.StructuralStageOccurrences?.FormatVersion != 1)
                        throw new NotSupportedException("Retained deferred camera composition requires complete source/added record occurrences.");
                    var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, assets.file.Metadata.UnityVersion, true, false);
                    var programs = layout.TargetPrograms.ToArray();
                    Require(ReadStructuralStageOccurrences(tree, assets, report, programs) != null,
                        "Retained deferred camera composition lost its complete source/added occurrence proof.");
                }
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4),
                    "Native authored camera passes have an unsupported Material property type.");
                var originalPrograms = new HashSet<int>();
                var addedPrograms = new HashSet<int>();
                var retainedFields = new HashSet<string>(StringComparer.Ordinal);
                for (int index = 0; index < passes.Count; index++)
                {
                    var pass = passes[index];
                    bool camera = selected.Contains(index);
                    var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    Require(camera || modes.Length == 1 && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase),
                        "Native authored camera composition retains only its existing deferred ordinary ForwardAdd role.");
                    Require(camera || report.RuntimeRequirements.Count(requirement => requirement.Kind == "PassRouting"
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == index
                        && string.Equals(requirement.BindingName, modes[0], StringComparison.OrdinalIgnoreCase)) == 1,
                        "Native authored deferred ForwardAdd metadata differs from its exact reported pass role.");
                    Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                        && (!ReadSerializationSchema(tree).HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                        && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                        "Native authored camera passes require complete non-procedural vertex/fragment stages.");
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms")))
                    {
                        if (Keywords(record, names, legacy).Any(IsObjectInstancingSelector))
                            throw new NotSupportedException("Native authored camera passes do not supply original object-instancing selectors.");
                        int blob = Number(record, "m_BlobIndex");
                        if (Keywords(record, names, legacy).Contains(SupportContract.Keyword)) addedPrograms.Add(blob);
                        else originalPrograms.Add(blob);
                    }
                    if (report.MonoToSpi != null) ValidateMonoFeatureAssociations(pass, report, legacy);
                    Require(report.MonoToSpi == null || assets.file.Metadata.UnityVersion == report.MonoToSpi.SourceVersion,
                        "Native authored camera passes differ from their exact MONO source version.");
                    ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                        properties, requireWholeShaderCoverage: false, passIndex: index);
                    if (!camera) continue;
                    // Keep the existing one-pass proof strict. Composition qualifies each
                    // pass independently and never substitutes a default-pass selection.
                    var proof = ReadNativeRendererMaterialGroupProof(bytes, report, new[] { index }, false, true);
                    Require(proof.Properties.Count == properties.Count
                        && properties.All(property => proof.Properties.TryGetValue(property.Key, out int type) && type == property.Value),
                        "Native authored camera passes disagree on their complete native property schema.");
                    retainedFields.UnionWith(proof.NativeFields);
                }
                Require(originalPrograms.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))
                    && addedPrograms.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount)),
                    "Native authored camera passes do not cover the complete original and added physical program table.");
                return ordinary.WithCompleteNativeAuthoredCameraGroups(properties, retainedFields, passes.Count);
            });
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        internal PreviewMaterialPassFamily WithCompleteNativeAuthoredCameraGroups(IReadOnlyDictionary<string, int> properties,
            ISet<string> retainedFields, int primaryPassCount)
            => new PreviewMaterialPassFamily(artifact.Bytes, Report, passes, features,
                unexposedInputs.Where(name => !retainedFields.Contains(name)).ToArray(),
                nativeMaterialGlobals: PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups,
                nativePropertyTypes: properties, nativeRendererPropertyBlocks: true, snapshot: artifact,
                completeNativeAuthoredCameraPasses: true, nativeAuthoredPrimaryPassCount: primaryPassCount);
    }
}
