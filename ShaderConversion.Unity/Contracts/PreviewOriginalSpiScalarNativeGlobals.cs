using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Metadata eligibility only; Sprite registration must still own the original
        // Material, generated geometry, textures, selector state and property blocks.
        internal bool ScalarNativeSpriteInputs;

        /// <summary>Tries whole native Material-group retention for live scalar Int32 controls in unchanged original-SPI camera programs.</summary>
        /// <param name="bytes">Converted artifact retaining the complete original Shader and local Material owners.</param>
        /// <param name="report">Complete source-index and DXBC-hash associations for every appended original-SPI stage.</param>
        /// <param name="family">Separate owner-resolved native-renderer family on success; otherwise null.</param>
        /// <returns>True when one ordinary camera pass and every retained unscheduled ForwardAdd pass have complete unchanged source proofs.</returns>
        /// <remarks>The entire scalar/vector $Globals group stays on the refreshed owned native Material. Float/Range-backed Int32 controls
        /// are never read into a private buffer or numerically converted. Exact stored/native ownership, unchanged properties and selectors,
        /// controlled static slots or qualified Sprite inputs, constant-buffer overrides and renderer property-block policy remain independently guarded.
        /// Unexposed Float32 fields keep current native Material/global resolution without an inferred value or original producer.
        /// No current fog/bloom texture, eye-offset publication or named-global camera service is supplied.
        /// Arrays, object instancing, capture, other stages and missing input services retain their existing separate readers.
        /// Original producers, complete native words and GPU delivery are not established by offline qualification.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">An eligible source, report, selector, stage, buffer or stored-owner association disagrees.</exception>
        public static bool TryReadOriginalSpiScalarNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadOriginalSpiScalarNativeGlobalsFamily(bytes, report, out family, null);

        internal static bool TryReadOriginalSpiScalarNativeGlobalsFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource?.Buffers.Any(buffer =>
                buffer.Layout.SourceBufferName == "$Globals" && buffer.Layout.Members.Any(member =>
                    member.Parameter.NumericType == UnityShaderNumericType.Int32 && member.Parameter.MatrixRows == 0
                    && member.Parameter.ArrayCount == 0 && member.Parameter.ComponentCount == 1)) == true)) return false;
            // Legacy reports without this append-point witness keep their prior readers.
            if (report.StageConversions.All(stage => !stage.OriginalProgramIndex.HasValue
                && stage.OriginalProgramSha256 == null && stage.OutputProgramSha256 == null)) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var schema = ReadSerializationSchema(tree);
                    var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                    if (schema.IsPlayer || subs.Count != 1 || !HasNoNonModifiableTextures(tree))
                        throw new NotSupportedException("Original-SPI scalar native groups require one flat subshader without immutable textures.");
                    var passes = Items(subs[0], "m_Passes");
                    if (passes.Count == 0)
                        throw new NotSupportedException("Original-SPI scalar native groups require complete ordinary passes.");
                    var viewers = new List<int>();
                    for (int index = 0; index < passes.Count; index++)
                    {
                        var pass = passes[index];
                        if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                            || schema.HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                            || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0))
                            throw new NotSupportedException("Original-SPI scalar native groups retain only ordinary vertex/fragment passes.");
                        var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                            .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                            .Select(tag => Get(tag, "second").AsString).ToArray();
                        if (modes.Length > 1) throw new InvalidDataException("Original-SPI scalar native pass role is ambiguous.");
                        string mode = modes.SingleOrDefault() ?? "";
                        if (mode.Length == 0 || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                            || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)) viewers.Add(index);
                        else if (!mode.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase))
                            throw new NotSupportedException("Original-SPI scalar native groups do not schedule the retained pass role: " + mode);
                    }
                    if (viewers.Count != 1) throw new NotSupportedException("Original-SPI scalar native groups require exactly one ordinary camera pass.");
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    ValidateOriginalSpiScalarNativeSources(tree, passes, report, legacy);
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported original-SPI native property declaration.");
                    var cohorts = ReadMaterialFeatureCohorts(passes[viewers[0]], legacy);
                    if (cohorts.RetainsInstancing || cohorts.Features.Any(IsObjectInstancingSelector))
                        throw new NotSupportedException("Original-SPI scalar native groups do not supply object-instancing cohorts.");
                    var contracts = cohorts.States.Select(states => ReadOriginalSpiScalarNativeContract(tree, report,
                        viewers[0], states, properties)).ToArray();
                    if (!contracts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields)
                        .Any(field => field.Type == 1 && !field.UnreadByProgram && !field.UnconsumedVarying))
                        throw new NotSupportedException("Original-SPI scalar native retention is unnecessary without a consumed Int32 control.");
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info =>
                        new { info.PathId, Tree = manager.GetBaseField(assets, info) }).Where(owner =>
                            Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    Require(owners.Length != 0, "Original-SPI scalar native groups require exact stored local Material owners.");
                    var unexposed = new HashSet<string>(contracts.SelectMany(contract => contract.Buffers
                            .Where(buffer => buffer.Name != "$Globals").SelectMany(buffer => buffer.Fields).Select(field => field.Name))
                        .Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                    RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), unexposed);
                    return new PreviewMaterialPassFamily(bytes, report, new[] { viewers[0] }, cohorts.Features, unexposed.ToArray(),
                        nativeMaterialGlobals: NativeMaterialGroup.TypedGlobals, nativePropertyTypes: properties, snapshot: snapshot,
                        nativeRendererPropertyBlocks: true)
                        .WithOriginalSpiScalarNativeOwners(owners.Select(owner => owner.PathId).ToArray(),
                            contracts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields)
                                .Select(field => field.Name));
                });
            }
            catch (NotSupportedException) { return false; }
            return family != null;
        }

        private static PreviewMonoShaderContract ReadOriginalSpiScalarNativeContract(AssetTypeValueField tree,
            ShaderConversionReport report, int pass, IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties)
        {
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), pass, states, NativeMaterialGroup.TypedGlobals);
            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
            if (!IsNativeTypedGlobals(contract) || !PreviewMonoBindings.NativeStaticPrefix(contract)
                || contract.Capture != null || contract.NativeScheduling != null || contract.OriginalSpsView
                || contract.Original2021DiagnosticView || contract.CurrentCameraViewport0Diagnostic
                || contract.RequiresNativeGlobalArrayProvider || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth
                || contract.CurrentBloomFog || contract.NamedGlobalCameraInputs != null
                || contract.TriangleGeometryStage || contract.Tessellation != null)
                throw new NotSupportedException("Original-SPI scalar native groups require their complete controlled static input prefix.");
            var globals = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
            if (globals.MergedDeclaredExtents || globals.Fields.Any(field => field.ArraySize != 0 || field.Count != 1
                || field.Type != 0 && field.Type != 1 || field.Type == 1 && field.Components != 1
                || field.Name.StartsWith("unity_", StringComparison.Ordinal) || PreviewMonoBindings.IsCurrentInput(field.Name, true)
                || !(field.Type == 0 && !properties.ContainsKey(field.Name)
                    || IsAuthoredNativeMaterialField(field, properties)
                    || field.Type == 1 && properties.TryGetValue(field.Name, out int type) && type == 2)))
                throw new NotSupportedException("Original-SPI scalar native groups require complete typed scalar/vector native Material storage.");
            if (contract.Textures.Any(texture => !properties.TryGetValue(texture.Name, out int type) || type != 4
                || texture.Dimension != 2 && texture.Dimension != 3 && texture.Dimension != 4))
                throw new NotSupportedException("Original-SPI scalar native groups do not supply undeclared resources.");
            var normals = report.StageConversions.Where(stage => stage.Stage == "Vertex")
                .SelectMany(stage => stage.OriginalInputs).Where(input => input.Semantic == "NORMAL" && input.ConsumedMask != 0).ToArray();
            contract.ScalarNativeSpriteInputs = SpriteLightingDisabled(states) && !HasSpriteLightingBuffer(contract)
                && (!contract.Channels.Contains(1) || normals.Length != 0 && normals.All(input => input.SemanticIndex == 0
                    && input.ComponentType == 3 && input.ConsumedMask == 7 && input.SignatureMask == 7));
            return contract;
        }

        internal static PreviewMonoShaderContract[] ReadOriginalSpiScalarNativeGlobalsPasses(byte[] bytes,
            ShaderConversionReport report, int[] selected, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
                ValidateOriginalSpiScalarNativeSources(tree, passes, report, UsesLegacyKeywordSchema(tree));
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                var contract = ReadOriginalSpiScalarNativeContract(tree, report, selected.Single(), states, properties);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                return new[] { contract };
            });

        private static void ValidateOriginalSpiScalarNativeSources(AssetTypeValueField tree,
            IReadOnlyList<AssetTypeValueField> passes, ShaderConversionReport report, bool legacy)
        {
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && sources.Length == report.StageConversions.Count && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                && sources.Length != 0 && !report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null
                    || requirement.Original2021Source != null || requirement.OriginalTessellationSource != null),
                "Original-SPI scalar native groups require complete unmixed source reports.");
            var programs = ReadFlatSpiCapturePrograms(tree, ReadSerializationSchema(tree).EntrySize);
            Require(programs.Length == report.OutputProgramCount, "Original-SPI scalar native program table differs from its report.");
            var added = new HashSet<int>(); var originalCoverage = new HashSet<int>(); var validated = new Dictionary<int, byte[]>();
            for (int passIndex = 0; passIndex < passes.Count; passIndex++)
            {
                var pass = passes[passIndex];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var stages = new[] { "progVertex", "progFragment" };
                var originalRecords = stages.ToDictionary(stage => stage, stage => Items(Get(pass, stage), "m_SubPrograms")
                    .Where(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray(), StringComparer.Ordinal);
                string[] Global(AssetTypeValueField record) => Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices")
                    .Select(value => names[(long)value.AsInt]).ToArray();
                string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices")
                    .Select(value => names[(long)value.AsInt]).ToArray();
                bool Stereo(AssetTypeValueField record) => Global(record).Contains("STEREO_INSTANCING_ON");
                string Words(IEnumerable<string> words) => string.Concat(words.OrderBy(word => word, StringComparer.Ordinal)
                    .Select(word => word.Length + ":" + word));
                var sharedGlobal = new HashSet<string>(originalRecords[stages[0]].SelectMany(Global), StringComparer.Ordinal);
                sharedGlobal.IntersectWith(originalRecords[stages[1]].SelectMany(Global));
                var sharedLocal = new HashSet<string>(originalRecords[stages[0]].SelectMany(Local), StringComparer.Ordinal);
                sharedLocal.IntersectWith(originalRecords[stages[1]].SelectMany(Local));
                string LinkKey(AssetTypeValueField record) => (Number(record, "m_GpuProgramType") == 15 || Number(record, "m_GpuProgramType") == 17 ? 0x40u : 0x50u)
                    + ":" + Number(record, "m_ShaderHardwareTier") + ":" + Words(Global(record).Where(sharedGlobal.Contains))
                    + "|" + Words(Local(record).Where(sharedLocal.Contains));
                string FamilyKey(AssetTypeValueField record) => Number(record, "m_GpuProgramType") + ":" + Number(record, "m_ShaderHardwareTier")
                    + ":" + Words(Global(record).Where(keyword => keyword != "STEREO_INSTANCING_ON")) + "|" + Words(Local(record));
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    var marked = records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    Require(originalRecords[stage].Any(Stereo) && marked.Length != 0,
                        "Every retained original-SPI scalar native pass requires complete original and added vertex/fragment stages.");
                    foreach (var original in originalRecords[stage])
                    {
                        int originalIndex = Number(original, "m_BlobIndex");
                        Require(originalIndex >= 0 && originalIndex < report.OriginalProgramCount,
                            "An unmarked original-SPI scalar native record has no retained original program.");
                        originalCoverage.Add(originalIndex);
                    }
                    if (records.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector)))
                        throw new NotSupportedException("Original-SPI scalar native groups retain no object-instancing selectors.");
                    foreach (var record in marked)
                    {
                        int index = Number(record, "m_BlobIndex");
                        Require(index >= report.OriginalProgramCount && index < programs.Length && added.Add(index),
                            "Original-SPI scalar native added occurrence is absent or repeated.");
                        var requirement = sources[index - report.OriginalProgramCount]; var source = requirement.OriginalSpiSource;
                        var conversion = report.StageConversions[index - report.OriginalProgramCount];
                        Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == passIndex
                            && source.Plan.Stage == (stage == "progVertex" ? 1 : 0) && source.Plan.Stereo
                            && source.StaticFirstEye == null && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                            && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                            && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount,
                            "Original-SPI scalar native source has a mismatched pass, stage or instance dependency.");
                        var originals = records.Where(original => Number(original, "m_BlobIndex") == source.OriginalProgramIndex
                            && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                            && MatchesFlatSpiCaptureRecord(original, record, names, legacy, source)).ToArray();
                        Require(originals.Length != 0 && originals.All(original => original.WriteToByteArray(false)
                            .SequenceEqual(originals[0].WriteToByteArray(false))), "Original-SPI scalar native source record is absent or conflicting.");
                        string opposite = stage == "progVertex" ? "progFragment" : "progVertex";
                        var peers = originalRecords[opposite].Where(peer => Stereo(peer) && LinkKey(peer) == LinkKey(originals[0]))
                            .Select(peer => Number(peer, "m_BlobIndex")).Distinct().ToArray();
                        Require(peers.Length != 0 && source.LinkedOriginalProgramIndices != null
                            && source.LinkedOriginalProgramIndices.Count == source.LinkedOriginalProgramIndices.Distinct().Count()
                            && new HashSet<int>(source.LinkedOriginalProgramIndices).SetEquals(peers),
                            "Original-SPI scalar native links differ from the complete compatible source occurrence cohort.");
                        var mono = originalRecords[stage].Where(peer => !Stereo(peer) && !Global(peer).Contains("UNITY_SINGLE_PASS_STEREO")
                            && FamilyKey(peer) == FamilyKey(originals[0])).Select(peer => Number(peer, "m_BlobIndex")).Distinct().ToArray();
                        Require(mono.Length != 0 && source.PairedMonoProgramIndices != null
                            && source.PairedMonoProgramIndices.Count == source.PairedMonoProgramIndices.Distinct().Count()
                            && new HashSet<int>(source.PairedMonoProgramIndices).SetEquals(mono),
                            "Original-SPI scalar native MONO association differs from its complete same-stage source cohort.");
                        byte[] code = ValidateFlatSpiCaptureProgram(programs, originals[0], index, source, names, legacy);
                        var preserved = D3D11Original2021Source.Preserve(code, source.Plan);
                        Require(preserved.Success, "Original-SPI scalar native source bounds or physical-eye proof failed.");
                        var expected = preserved.Report;
                        Require(conversion.OriginalProgramIndex == source.OriginalProgramIndex
                            && conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(code)
                            && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(code)
                            && conversion.VersionToken == expected.VersionToken && conversion.Stage == expected.Stage
                            && conversion.StereoInstancing == expected.StereoInstancing
                            && conversion.OriginalInstructionCount == expected.OriginalInstructionCount
                            && conversion.UnchangedOriginalInstructionCount == expected.UnchangedOriginalInstructionCount
                            && conversion.InsertedInstructionCount == 0 && conversion.ChangedOriginalInstructionOffsets != null
                            && conversion.ChangedOriginalInstructionOffsets.Count == 0 && conversion.OriginalInputs != null
                            && conversion.OriginalInputs.Select(InputKey).SequenceEqual(expected.OriginalInputs.Select(InputKey)),
                            "Original-SPI scalar native stage differs from its exact source/added association.");
                        ValidateOriginalSpiNativeBufferMetadata(record, source, names);
                        Require(!validated.TryGetValue(source.OriginalProgramIndex, out var previous) || previous.SequenceEqual(code),
                            "Original-SPI scalar native source identity has conflicting executable bytes.");
                        validated[source.OriginalProgramIndex] = code;
                    }
                    foreach (var original in originalRecords[stage].Where(Stereo))
                        Require(marked.Any(record =>
                        {
                            int index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                            return index >= 0 && index < sources.Length
                                && sources[index].OriginalSpiSource.OriginalProgramIndex == Number(original, "m_BlobIndex")
                                && MatchesFlatSpiCaptureRecord(original, record, names, legacy, sources[index].OriginalSpiSource);
                        }), "A retained original-SPI scalar native source selector has no exact added occurrence.");
                }
            }
            Require(added.SetEquals(Enumerable.Range(report.OriginalProgramCount, sources.Length)),
                "Original-SPI scalar native source coverage omits an added occurrence, including retained unscheduled passes.");
            Require(originalCoverage.SetEquals(Enumerable.Range(0, report.OriginalProgramCount)),
                "Original-SPI scalar native source records do not cover the complete retained original program table.");
            foreach (var requirement in sources)
            {
                var source = requirement.OriginalSpiSource;
                Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                    && source.LinkedOriginalProgramIndices.All(index => sources.Any(peer => peer.SubShaderIndex == requirement.SubShaderIndex
                        && peer.PassIndex == requirement.PassIndex && peer.OriginalSpiSource.OriginalProgramIndex == index
                        && peer.OriginalSpiSource.Plan.Stage != source.Plan.Stage)), "Original-SPI scalar native stage links are incomplete.");
                if (source.Plan.Stage != 0) continue;
                foreach (var vertex in sources.Where(peer => peer.PassIndex == requirement.PassIndex).Select(peer => peer.OriginalSpiSource)
                    .Where(peer => peer.Plan.Stage == 1 && source.LinkedOriginalProgramIndices.Contains(peer.OriginalProgramIndex)))
                    Require(D3D11Original2021Source.ValidateLink(validated[vertex.OriginalProgramIndex], vertex.Plan,
                        validated[source.OriginalProgramIndex], source.Plan).Success, "Original-SPI scalar native source interface proof failed.");
            }
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private long[] originalSpiScalarNativeOwners;
        private string[] originalSpiScalarNativeFields;

        internal PreviewMaterialPassFamily WithOriginalSpiScalarNativeOwners(long[] owners, IEnumerable<string> fields)
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.originalSpiScalarNativeOwners = (long[])owners.Clone();
            copy.originalSpiScalarNativeFields = fields.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            return copy;
        }

        /// <summary>True when this separate scalar original-SPI family requires exact stored/native ownership at resolution.</summary>
        public bool RequiresOriginalSpiScalarNativeMaterialOwner => originalSpiScalarNativeOwners != null;

        /// <summary>Resolves complete scalar/vector native group retention through its exact source-prefab Material owner.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked tint copy.</param>
        /// <param name="storedOwnerPathId">Exact local Material PathID established through the original prefab PPtrs.</param>
        /// <param name="getStoredMaterial">Owning getter retained with the source content through registration release.</param>
        /// <param name="colorCopy">Optional existing _Color-only witness whose Material is source.</param>
        /// <returns>Selected contracts retaining the exact unchanged native group without field encoding.</returns>
        /// <exception cref="ArgumentNullException">The owning getter is absent.</exception>
        /// <exception cref="InvalidDataException">The owner, Shader, selection or tint witness disagrees.</exception>
        /// <exception cref="NotSupportedException">The family lacks the dedicated scalar original-SPI certificate.</exception>
        /// <remarks>Call on Unity's creating main thread. Keep the original Material, content, getter and optional witness alive until release.
        /// No group bytes are read or uploaded. Native constant-buffer overrides and controlled static-renderer or qualified Sprite checks still apply.</remarks>
        public PreviewMaterialPassSet ResolveOriginalSpiScalarNativeGlobals(Material source, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredMaterial, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!RequiresOriginalSpiScalarNativeMaterialOwner) throw new NotSupportedException("This family has no scalar original-SPI native group proof.");
            if (getStoredMaterial == null) throw new ArgumentNullException(nameof(getStoredMaterial));
            colorCopy?.Validate();
            var original = colorCopy?.Original ?? source;
            if (!source || !original || original.shader != source.shader || !originalSpiScalarNativeOwners.Contains(storedOwnerPathId)
                || getStoredMaterial(storedOwnerPathId) != original || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Scalar original-SPI native groups require their exact unchanged stored/native Material owner.");
            return Resolve(source, getStoredMaterial, colorCopy, storedOwnerPathId,
                storedNativeMaterialFields: new PreviewStoredNativeMaterialFields(storedOwnerPathId, originalSpiScalarNativeFields));
        }
    }
}
