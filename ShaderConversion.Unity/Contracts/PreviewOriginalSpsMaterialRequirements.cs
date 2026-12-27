using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ShaderConversion.Unity
{
    /// <summary>Immutable serialized qualification of all ordinary camera passes of one original-SPS Shader.</summary>
    /// <remarks>This is an offline description, not a native rendering or Material-binding certificate. The consumer still
    /// needs exact live Material/Shader getters, feature selection, pass enablement, object/camera inputs, ordered pass
    /// scheduling and complete renderer-array ownership. No source bytes or Unity objects are retained.</remarks>
    public sealed class PreviewOriginalSpsMaterialRequirements
    {
        /// <summary>SHA-256 of the exact converted artifact supplied to the reader.</summary>
        public string ArtifactSha256 { get; }
        /// <summary>Exact serialized member containing the Shader and its local Material owners.</summary>
        public string SerializedFile { get; }
        /// <summary>Serialized Shader PathID within <see cref="SerializedFile"/>.</summary>
        public long ShaderPathId { get; }
        /// <summary>SHA-256 of the complete serialized Shader payload.</summary>
        public string ShaderSha256 { get; }
        /// <summary>All primary camera passes in their authored order; none is omitted or scheduled by this description.</summary>
        public IReadOnlyList<int> CameraPassIndices { get; }
        /// <summary>Every complete stored feature cohort, ordered by pass and then the existing feature reader.</summary>
        public IReadOnlyList<PreviewOriginalSpsMaterialCohort> Cohorts { get; }
        /// <summary>Local serialized Material PathIDs pointing to this exact Shader; live getters remain required.</summary>
        public IReadOnlyList<long> StoredMaterialOwners { get; }

        internal PreviewOriginalSpsMaterialRequirements(string artifactHash, ShaderConversionReport report, string shaderHash,
            int[] passes, IEnumerable<PreviewOriginalSpsMaterialCohort> cohorts, long[] owners)
        {
            ArtifactSha256 = artifactHash; SerializedFile = report.SerializedFile; ShaderPathId = report.ShaderPathId;
            ShaderSha256 = shaderHash; CameraPassIndices = Array.AsReadOnly((int[])passes.Clone());
            Cohorts = Array.AsReadOnly(cohorts.ToArray()); StoredMaterialOwners = Array.AsReadOnly((long[])owners.Clone());
        }
    }

    /// <summary>Exact feature state and material-group presence for one qualified camera-pass cohort.</summary>
    public sealed class PreviewOriginalSpsMaterialCohort
    {
        /// <summary>Authored primary pass index.</summary>
        public int PassIndex { get; }
        /// <summary>Complete feature state for this pass's cohort, not a live native keyword observation.</summary>
        public IReadOnlyDictionary<string, bool> FeatureStates { get; }
        /// <summary>Complete retained $Globals size in bytes, or null when every selected original and added stage proves absence.</summary>
        public int? MaterialGlobalsByteSize { get; }
        /// <summary>Names of retained native Material fields; their complete layouts remain in the authenticated shader/report.</summary>
        public IReadOnlyList<string> MaterialFields { get; }

        internal PreviewOriginalSpsMaterialCohort(int pass, IReadOnlyDictionary<string, bool> states, PreviewMonoShaderContract.Buffer group)
        {
            PassIndex = pass;
            FeatureStates = new ReadOnlyDictionary<string, bool>(states.ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal));
            MaterialGlobalsByteSize = group?.Bytes;
            MaterialFields = Array.AsReadOnly(group == null ? Array.Empty<string>() : group.Fields.Select(field => field.Name).ToArray());
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Qualifies complete original-SPS camera-pass material requirements, including cohorts with no $Globals buffer.</summary>
        /// <param name="bytes">Exact converted archive containing the report's Shader and local Material owners; borrowed for this call only.</param>
        /// <param name="report">Complete original/added stage and original-SPS reports for that exact serialized Shader.</param>
        /// <returns>An immutable offline description. All primary camera passes, selectors and physical programs are covered.</returns>
        /// <remarks>Populated groups retain the existing typed/authored and original-SPS proofs. A missing group requires absence
        /// in every selected original/added declaration, binding and original-SPS report across both stages. The canonical native
        /// object prefix and existing camera/input restrictions still apply. This creates no Material, provider, derivative Shader
        /// or draw schedule and does not broaden the nullable renderer's single-pass admission.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Artifact, report, selector, program or layout provenance is inconsistent.</exception>
        /// <exception cref="NotSupportedException">The Shader needs another topology, group or native input service.</exception>
        public static PreviewOriginalSpsMaterialRequirements ReadOriginalSpsMaterialRequirements(byte[] bytes, ShaderConversionReport report)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (!HasOriginalSpsNativeMaterialReport(report))
                throw new NotSupportedException("Original-SPS material requirements need complete non-instanced original/added stage reports.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                if (subs.Count != 1 || !HasNoNonModifiableTextures(tree))
                    throw new NotSupportedException("Original-SPS material requirements need one primary subshader without immutable texture overrides.");
                var passes = Items(subs[0], "m_Passes"); bool legacy = UsesLegacyKeywordSchema(tree);
                if (passes.Count == 0 || passes.Count > 8 || passes.Any(pass => Number(pass, "m_Type") != 0
                    || !IsAssociatedCameraPass(pass, legacy) || Number(pass, "m_ProgramMask") != 6
                    || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)))
                    throw new NotSupportedException("Original-SPS material requirements need one to eight complete ordinary vertex/fragment camera passes.");
                var properties = ReadNativeMaterialPropertyTypes(parsed);
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported serialized material property type.");
                var originals = new HashSet<int>(); var added = new HashSet<int>();
                var result = new List<PreviewOriginalSpsMaterialCohort>();
                for (int index = 0; index < passes.Count; index++)
                {
                    var pass = passes[index]; var features = ReadMaterialFeatureCohorts(pass, legacy);
                    if (features.RetainsInstancing)
                        throw new NotSupportedException("Original-SPS material requirements do not supply object-instancing selectors.");
                    ValidateAuthoredMaterialStageAssociations(tree, pass, report, legacy, assets.file.Metadata.UnityVersion,
                        properties, requireWholeShaderCoverage: false, passIndex: index);
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms")))
                    {
                        var keys = Keywords(record, names, legacy);
                        if (keys.Any(IsObjectInstancingSelector))
                            throw new NotSupportedException("Original-SPS material requirements retain an unsupported object-instancing program.");
                        (keys.Contains(SupportContract.Keyword) ? added : originals).Add(Number(record, "m_BlobIndex"));
                    }
                    foreach (var states in features.States)
                    {
                        var contract = ReadTree(tree, report, legacy, index, states, NativeMaterialGroup.TypedGlobals);
                        contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
                        if (!contract.OriginalSpsView || contract.CurrentCameraViewport0Diagnostic || contract.Original2021DiagnosticView
                            || contract.RequiresNativeGlobalArrayProvider || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth
                            || contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture") || !PreviewMonoBindings.NativeStaticPrefix(contract))
                            throw new NotSupportedException("Original-SPS material requirements need the existing scalar/vector camera inputs and canonical native object prefix.");
                        var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
                        if (group != null && (!IsNativeTypedGlobals(contract) || !IsNativeAuthoredMaterialGroup(group, properties)))
                            throw new NotSupportedException("Original-SPS material requirements need complete typed authored Material fields.");
                        QualifyOriginalSpsMaterialInputs(tree, contract, states, legacy, null, group == null);
                        result.Add(new PreviewOriginalSpsMaterialCohort(index, states, group));
                    }
                }
                Require(originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))
                    && added.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.OutputProgramCount - report.OriginalProgramCount)),
                    "Original-SPS material requirements do not cover every original and added physical program.");
                var owners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                Require(owners.Length != 0, "Original-SPS material requirements have no exact local Material owner.");
                return new PreviewOriginalSpsMaterialRequirements(PreviewCameraCaptureArtifact.Hash(bytes), report,
                    PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)),
                    Enumerable.Range(0, passes.Count).ToArray(), result, owners);
            });
        }

        private static bool HasOriginalSpsNativeMaterialReport(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null)
                && report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && report.StageConversions.Count != 0
                && report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count
                && report.StageConversions.All(stage => (stage.Stage == "Vertex" || stage.Stage == "Fragment")
                    && stage.OriginalProgramIndex.HasValue && stage.OriginalProgramIndex >= 0 && stage.OriginalProgramIndex < report.OriginalProgramCount
                    && stage.OriginalProgramSha256?.Length == 64 && stage.OutputProgramSha256?.Length == 64
                    && stage.OriginalInputs != null && !stage.OriginalInputs.Any(input => input.ConsumedMask != 0
                        && (input.SystemValue == 8 || input.Semantic.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase))))
                && !report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null
                    || requirement.Kind == "OriginalStereoModeSelection" || requirement.ObjectInstancing != null
                    || requirement.InstanceStage != null || requirement.OriginalInstanceSource != null
                    || requirement.OriginalMonoInstanceBank != null
                    || requirement.Kind.StartsWith("OriginalProceduralParticle", StringComparison.Ordinal));
    }
}
