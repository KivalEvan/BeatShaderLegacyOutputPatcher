using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal SourceControlGeometryPreviewProof SourceControlGeometry;
        internal Func<long, UnityEngine.Object> SourceControlGeometryGetter;
        internal Shader SourceControlGeometryShader;
        internal void ValidateSourceControlGeometryOwner(Material source, Material copy = null)
        {
            if (SourceControlGeometry == null) return;
            StoredNativeMaterialOwner?.Validate(); NativeMaterialColorCopy?.Validate();
            ValidateSourceControlPositiveZero(source, copy);
            if (SourceControlGeometryMesh == null || StoredNativeMaterialOwner == null || SourceControlGeometryGetter == null || !SourceControlGeometryShader
                || !source || source.shader != SourceControlGeometryShader || !NativeMaterialOwner(source).HasValue
                || SourceControlGeometryGetter(Report.ShaderPathId) != SourceControlGeometryShader || copy && copy.shader != SourceControlGeometryShader)
                throw new NotSupportedException("Source-control geometry lost its exact stored/native Shader and Material owner.");
        }

        /// <summary>Reads a separately authenticated source-control VS/PS or VS/GS/PS native Material family.</summary>
        /// <param name="bytes">Converted archive with retained original programs and exact local Shader/Material objects.</param>
        /// <param name="report">Exact complete conversion report for that Shader.</param>
        /// <param name="cameraPassIndex">Explicit original ordinary camera pass; no default or whole-Shader scheduling is inferred.</param>
        /// <returns>A controlled preview family requiring exact stored/native ownership, direct static DrawMesh and current paired attachments.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Source, cohort, report, resource or stored ownership disagrees.</exception>
        /// <exception cref="NotSupportedException">The source needs an unsupported stage, termination or input service.</exception>
        /// <remarks>No native load or GPU operation occurs. Complete typed UnityPerMaterial stays on Unity's owned Material without
        /// reading or coercing saved values. Other source obligations and general admission=false remain unchanged.</remarks>
        public static PreviewMaterialPassFamily ReadSourceControlGeometryMaterialFamily(byte[] bytes, ShaderConversionReport report, int cameraPassIndex)
            => ReadSourceControlGeometryMaterialFamily(bytes, report, cameraPassIndex, null);

        internal static PreviewMaterialPassFamily ReadSourceControlGeometryMaterialFamily(byte[] bytes, ShaderConversionReport report, int cameraPassIndex,
            PreviewMaterialArtifactSnapshot snapshot)
            => ReadSourceControlGeometryMaterialPassFamily(bytes, report, new[] { cameraPassIndex }, snapshot);

        /// <summary>Reads explicitly selected source-control VS/PS or VS/GS/PS camera passes in their original order.</summary>
        /// <param name="bytes">Converted archive preserving every original program and exact local Shader/Material owner.</param>
        /// <param name="report">Exact complete conversion report for that Shader.</param>
        /// <param name="cameraPassIndices">Nonempty, strictly increasing original ordinary camera pass indices; copied during this call.</param>
        /// <returns>One selector-guarded family retaining each selected pass's independent replay and current-input requirements.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Pass order, source, selector, resource or ownership differs.</exception>
        /// <exception cref="NotSupportedException">A selected pass needs an unsupported stage or input service.</exception>
        /// <remarks>Only the explicit passes are scheduled. This supplies no whole-Material admission and does not discard
        /// base, additive, shadow or other unselected programs. Resolve and register with the same exact original static slot
        /// using ResolveSourceControlGeometry and RegisterSourceControlGeometryPreview. Native Material contents remain Unity-owned.</remarks>
        public static PreviewMaterialPassFamily ReadSourceControlGeometryMaterialPassFamily(byte[] bytes,
            ShaderConversionReport report, IReadOnlyList<int> cameraPassIndices)
            => ReadSourceControlGeometryMaterialPassFamily(bytes, report, cameraPassIndices, null);

        private static PreviewMaterialPassFamily ReadSourceControlGeometryMaterialPassFamily(byte[] bytes, ShaderConversionReport report,
            IReadOnlyList<int> cameraPassIndices, PreviewMaterialArtifactSnapshot snapshot, bool directionalAdditive = false)
        {
            if (bytes == null || report == null || cameraPassIndices == null) throw new ArgumentNullException();
            var selectedPasses = cameraPassIndices.ToArray();
            Require(selectedPasses.Length != 0 && selectedPasses.SequenceEqual(selectedPasses.Distinct().OrderBy(index => index)),
                "Source-control camera passes must be nonempty, unique and in original authored order.");
            return WithSourceControlGeometryTree(bytes, report, selectedPasses[0], (tree, assets, manager, firstProof) =>
            {
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Source-control geometry has an unsupported native property type.");
                var contracts = new List<PreviewMonoShaderContract>();
                var features = new HashSet<string>(StringComparer.Ordinal);
                IReadOnlyDictionary<string, bool>[] supportedStates = { new Dictionary<string, bool>(StringComparer.Ordinal) };
                foreach (int passIndex in selectedPasses)
                {
                    var proof = passIndex == firstProof.PassIndex ? firstProof
                        : CreateSourceControlCameraProof(tree, report, assets.file.Metadata.UnityVersion, passIndex, directionalAdditive);
                    var pass = passes[passIndex];
                    var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    Require(modes.Length == 0 || modes.Length == 1 && (modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)
                        || directionalAdditive && proof.DirectionalAdditive != null && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)),
                        "Source-control geometry currently qualifies ordinary camera roles only; additive/shadow scheduling remains held.");
                    var cohorts = ReadSourceControlGeometryFeatureCohorts(pass, legacy);
                    features.UnionWith(cohorts.Features);
                    if (proof.DirectionalAdditive != null) cohorts = DirectionalAdditiveCohorts(cohorts);
                    Require(features.Count <= 256, "Source-control camera-pass family exceeds its bounded feature domain.");
                    var passContracts = cohorts.States.Select(states => ReadSourceControlGeometryContract(tree, report, states, properties, proof, assets, manager, requireCurrentInputs: false)).ToArray();
                    contracts.AddRange(passContracts);
                    var merged = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
                    for (int index = 0; index < passContracts.Length; index++)
                    {
                        if (UnsupportedSourceControlCurrentInput(passContracts[index]) != null) continue;
                        var state = proof.DirectionalAdditive != null ? DirectionalAdditiveSourceStates(cohorts.States[index]) : cohorts.States[index];
                        foreach (var previous in supportedStates)
                        {
                            if (state.Any(pair => previous.TryGetValue(pair.Key, out bool enabled) && enabled != pair.Value)) continue;
                            var combined = previous.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                            foreach (var pair in state) combined[pair.Key] = pair.Value;
                            string key = string.Join(";", combined.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
                            merged[key] = combined;
                            Require(merged.Count <= 4096, "Source-control camera-pass selector intersection exceeds its bounded source cohort.");
                        }
                    }
                    Require(merged.Count != 0, "Source-control camera passes have no shared complete supported current-input selector cohort.");
                    supportedStates = merged.Values.ToArray();
                }
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new
                    { info.PathId, Tree = manager.GetBaseField(assets, info) }).Where(owner =>
                        Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0, "Source-control geometry requires exact stored local Material owners.");
                var nonMaterial = contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name != "UnityPerMaterial")
                    .SelectMany(buffer => buffer.Fields).Select(field => field.Name)).Distinct(StringComparer.Ordinal).ToArray();
                Require(nonMaterial.All(name => !properties.ContainsKey(name)), "Source-control geometry cannot replace authored object or camera properties.");
                RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), new HashSet<string>(nonMaterial, StringComparer.Ordinal));
                return new PreviewMaterialPassFamily(bytes, report, selectedPasses, features.OrderBy(name => name, StringComparer.Ordinal).ToArray(), nonMaterial,
                    nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: properties, snapshot: snapshot)
                    .WithSourceControlGeometryOwners(owners.Select(owner => owner.PathId).ToArray(),
                        contracts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "UnityPerMaterial").Fields).Select(field => field.Name), directionalAdditive);
            }, directionalAdditive);
        }

        internal static void ValidateSourceControlGeometryPassSet(PreviewMaterialPassSet passes)
        {
            if (passes == null || passes.Contracts.Length == 0)
                throw new NotSupportedException("Source-control inspection requires a nonempty exact resolved pass family.");
            var first = passes.Contracts[0];
            if (first.SourceControlGeometryMesh == null || first.MaterialPassSelection == null
                || passes.Contracts.Any(contract => contract.SourceControlGeometry == null
                    || contract.PassIndex != contract.SourceControlGeometry.PassIndex
                    || !ReferenceEquals(contract.Report, first.Report)
                    || !ReferenceEquals(contract.SourceControlGeometryMesh, first.SourceControlGeometryMesh)
                    || !ReferenceEquals(contract.MaterialPassSelection, first.MaterialPassSelection))
                || !passes.Contracts.Select(contract => contract.PassIndex).SequenceEqual(
                    passes.Contracts.Select(contract => contract.PassIndex).Distinct().OrderBy(index => index)))
                throw new NotSupportedException("Source-control inspection requires one exact owner/selector/Mesh family in original unique camera-pass order.");
        }

        private static T WithSourceControlGeometryTree<T>(byte[] bytes, ShaderConversionReport report, int cameraPassIndex,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, SourceControlGeometryPreviewProof, T> read)
            => WithSourceControlGeometryTree(bytes, report, cameraPassIndex, read, false);

        private static T WithSourceControlGeometryTree<T>(byte[] bytes, ShaderConversionReport report, int cameraPassIndex,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, SourceControlGeometryPreviewProof, T> read, bool directionalAdditive)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            Require(bytes.Length >= 32 && bytes.Length <= 512 * 1024 * 1024 && !string.IsNullOrEmpty(report.SerializedFile),
                "Source-control geometry requires an exact bounded report archive.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "paired-geometry-preview.bundle", true);
                var members = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Where(index => bundle.file.GetFileName(index) == report.SerializedFile).ToArray();
                Require(members.Length == 1, "Source-control geometry requires the exact unique report member.");
                var assets = manager.LoadAssetsFileFromBundle(bundle, members[0], false);
                Require(assets.file.Metadata.TypeTreeEnabled, "Source-control geometry requires embedded type trees.");
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).SingleOrDefault(info => info.PathId == report.ShaderPathId);
                Require(shader != null, "Source-control geometry requires its exact local Shader PathID.");
                var tree = manager.GetBaseField(assets, shader);
                var proof = CreateSourceControlCameraProof(tree, report, assets.file.Metadata.UnityVersion, cameraPassIndex, directionalAdditive);
                RequireDiagnosticBufferViews(report, sourceControlGeometry: proof);
                return read(tree, assets, manager, proof);
            }
            finally { manager.UnloadAll(); }
        }

        internal static PreviewMonoShaderContract[] ReadSourceControlGeometryMaterialPassContracts(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyList<int> cameraPassIndices)
            => ReadSourceControlGeometryMaterialPassContracts(bytes, report, states, cameraPassIndices, false);

        internal static PreviewMonoShaderContract[] ReadSourceControlGeometryMaterialPassContracts(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyList<int> cameraPassIndices, bool directionalAdditive)
        {
            if (cameraPassIndices == null) throw new ArgumentNullException(nameof(cameraPassIndices));
            var selectedPasses = cameraPassIndices.ToArray();
            Require(selectedPasses.Length != 0, "Source-control camera resolution requires explicit selected passes.");
            return WithSourceControlGeometryTree(bytes, report, selectedPasses[0], (tree, assets, manager, firstProof) =>
            {
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
                bool legacy = UsesLegacyKeywordSchema(tree);
                return selectedPasses.Select(passIndex =>
                {
                    var proof = passIndex == firstProof.PassIndex ? firstProof
                        : CreateSourceControlCameraProof(tree, report, assets.file.Metadata.UnityVersion, passIndex, directionalAdditive);
                    RequireDiagnosticBufferViews(report, sourceControlGeometry: proof);
                    var passStates = states;
                    if (directionalAdditive)
                    {
                        var domain = ReadSourceControlGeometryFeatureCohorts(passes[passIndex], legacy).Features;
                        Require(states != null && domain.All(states.ContainsKey), "Source-control additive resolution requires every selected pass's complete source feature domain.");
                        passStates = domain.ToDictionary(name => name, name => states[name], StringComparer.Ordinal);
                    }
                    return ReadSourceControlGeometryContract(tree, report,
                        proof.DirectionalAdditive != null ? DirectionalAdditiveTargetStates(passStates) : passStates, properties, proof, assets, manager);
                }).ToArray();
            }, directionalAdditive);
        }

        internal static PreviewMonoShaderContract[] ReadSourceControlGeometryPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, int cameraPassIndex)
            => WithSourceControlGeometryTree(bytes, report, cameraPassIndex, (tree, assets, manager, proof) => new[] {
                ReadSourceControlGeometryContract(tree, report, states, ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), proof, assets, manager) });

        private static PreviewMonoShaderContract ReadSourceControlGeometryContract(AssetTypeValueField tree, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, SourceControlGeometryPreviewProof proof, AssetsFileInstance assets, AssetsManager manager, bool requireCurrentInputs = true)
        {
            if (proof.DirectionalAdditive != null)
                Require(states != null && states.TryGetValue("DIRECTIONAL", out bool directional) && directional
                    && DirectionalAdditiveLightSelectors.Where(key => key != "DIRECTIONAL").All(key => !states.TryGetValue(key, out bool enabled) || !enabled),
                    "Directional additive requires its exact true directional target and false unsupported light selectors.");
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), proof.PassIndex, states,
                NativeMaterialGroup.AuthoredGroups, sourceControlGeometry: proof);
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
            ReadOptionalNativeGlobalTextures(contract, tree, assets, manager);
            Require((contract.TriangleGeometryStage || contract.HasSourceControlConditionalInputs) && contract.HasNonInstancedViewer && IsNativeAuthoredMaterialGroups(contract)
                && PreviewMonoBindings.NativeStaticPrefix(contract) && !contract.Original2021DiagnosticView && contract.Capture == null
                && !contract.CurrentCameraViewport0Diagnostic && contract.Tessellation == null && HasNoNonModifiableTextures(tree)
                && contract.Textures.All(texture => contract.SourceControlTextureUnread(texture)
                    || texture.Dimension == 2 && (texture.OptionalNativeGlobal || properties.TryGetValue(texture.Name, out int type) && type == 4)),
                "Source-control geometry requires exact static object/current-camera inputs, native Material storage and ordinary 2D resources.");
            var stereo = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityStereoGlobals");
            Require(stereo != null && stereo.Bytes == 1088 && stereo.Fields.All(IsSupportedOriginalSpsViewField)
                && stereo.Fields.Any(field => field.Name == "unity_StereoMatrixVP"),
                "Source-control geometry requires the preserved current paired view layout.");
            var material = contract.Buffers.Single(buffer => buffer.Name == "UnityPerMaterial");
            Require(IsSourceControlMaterialGroup(material, properties, contract), "Source-control geometry requires complete typed authored native Material storage.");
            contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
            string unsupported = UnsupportedSourceControlCurrentInput(contract);
            if (requireCurrentInputs && unsupported != null)
                throw new NotSupportedException("Source-control geometry has no current input provider for " + unsupported + ". The source cohort remains retained and unqualified.");
            return contract;
        }

        private static void ValidateSourceControlGeometrySelection(SourceControlGeometryPreviewProof proof, ShaderConversionReport report,
            Dictionary<string, AssetTypeValueField[]> selected)
        {
            Require(selected.Count == (proof.ConditionalInputs == null ? 3 : 2) && selected.Values.All(records => records.Length == 1),
                "Source-control geometry requires one exact selected complete camera-stage occurrence.");
            var sources = report.RuntimeRequirements.Where(r => r.OriginalTessellationSource?.SourceControl != null)
                .Select(r => r.OriginalTessellationSource).ToArray();
            var stages = proof.ConditionalInputs == null
                ? new[] { Tuple.Create("progVertex", 1), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) }
                : new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) };
            var chosen = stages.Select(stage =>
            {
                int index = Number(selected[stage.Item1].Single(), "m_BlobIndex");
                Require(proof.ProgramIndices.Contains(index), "Selected paired stage is outside complete replay.");
                return sources.Single(source => source.Stage == stage.Item2 && source.SourceControl.CompatibilityProgramIndex == index);
            }).ToArray();
            Require(chosen.All(source => chosen.Where(peer => peer != source).All(peer => source.LinkedOriginalProgramIndices.Contains(peer.OriginalProgramIndex))),
                "Selected source-control geometry stage lacks its complete original source partners.");
            Require(chosen.All(source => source.SourceControl.Tuples.Any(tuple => tuple.Programs.Select(program => program.OriginalProgramIndex)
                .SequenceEqual(chosen.Select(peer => peer.OriginalProgramIndex)) && tuple.SourceViewportRoute == null
                && (proof.ConditionalInputs != null || tuple.HiddenExits.Count == 0 || tuple.GuardCorrespondences.Count == 1))),
                "Selected source-control stages do not have one complete independently linked native guard tuple.");
        }

        private static string UnsupportedSourceControlCurrentInput(PreviewMonoShaderContract contract)
        {
            foreach (var buffer in contract.Buffers)
            foreach (var field in buffer.Fields)
            {
                if (buffer.Name == "UnityPerMaterial" || buffer.Name == "UnityPerDraw" || contract.SourceControlFieldUnread(buffer.Name, field)
                    || contract.SourceControlDirectionalField(buffer.Name, field)) continue;
                if (buffer.Name == "UnityStereoGlobals" && IsSupportedOriginalSpsViewField(field)) continue;
                if (buffer.Name == "UnityLighting" && PreviewCurrentSceneShInputs.HasFieldLayout(buffer.Name, buffer.Bytes, field)) continue;
                bool vector = field.Type == 0 && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0;
                if (vector && (buffer.Name == "$Globals" && field.Name == "_LightColor0"
                    || buffer.Name == "UnityLighting" && field.Name == "_WorldSpaceLightPos0"
                    || buffer.Name == "UnityPerCamera" && (field.Name == "_Time"
                        || contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly == true && field.Name == "unity_OrthoParams" && buffer.Bytes == 128 && field.Offset == 112)
                    || buffer.Name == "UnityFog" && field.Name == "unity_FogColor")) continue;
                return buffer.Name + "/" + field.Name;
            }
            return null;
        }

        private static bool IsSourceControlMaterialGroup(Buffer group, IReadOnlyDictionary<string, int> properties, PreviewMonoShaderContract contract)
        {
            if (group == null || group.Name != "UnityPerMaterial" || group.DeferredOriginalInstancing || group.MergedDeclaredExtents
                || group.Bytes <= 0 || group.Bytes > 65536 || group.Bytes % 16 != 0 || group.Fields.Length == 0) return false;
            foreach (var field in group.Fields)
                if (field.Rows != 0 || field.Count != 1 || field.ArraySize != 0 || field.Offset < 0 || field.Offset % 4 != 0
                    || field.Components < 1 || field.Components > 4 || field.Offset % 16 + 4 * field.Components > 16
                    || field.Offset + 4 * field.Components > group.Bytes || field.RequiresUnreadProof
                    || !(contract.SourceControlFieldUnread(group.Name, field) || IsAuthoredNativeMaterialField(field, properties) || field.Type == 1 && field.Components == 1
                        && properties.TryGetValue(field.Name, out int type) && (type == 2 || type == 3))) return false;
            var sorted = group.Fields.OrderBy(field => field.Offset).ToArray();
            return sorted.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() == sorted.Length
                && sorted.Zip(sorted.Skip(1), (left, right) => left.Offset + 4 * left.Components <= right.Offset).All(value => value);
        }

        private static MaterialFeatureCohorts ReadSourceControlGeometryFeatureCohorts(AssetTypeValueField pass, bool legacy)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(value => (long)Number(value, "second"), value => Get(value, "first").AsString);
            var stageNames = Items(Get(pass, "progGeometry"), "m_SubPrograms").Count == 0
                ? new[] { "progVertex", "progFragment" } : new[] { "progVertex", "progGeometry", "progFragment" };
            var stages = stageNames.Select(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Select(record => new HashSet<string>(Keywords(record, names, legacy), StringComparer.Ordinal))
                .Where(keys => keys.Contains(SupportContract.Keyword) && keys.Contains("STEREO_INSTANCING_ON")).ToArray()).ToArray();
            Require(stages.All(stage => stage.Length != 0) && stages.Aggregate(1L, (count, stage) => checked(count * stage.Length)) <= 4096,
                "Source-control geometry feature tuple proof exceeds its bounded source cohort.");
            var domains = stages.Select(stage => new HashSet<string>(stage.SelectMany(keys => keys), StringComparer.Ordinal)).ToArray();
            var all = stages.SelectMany(stage => stage).ToArray(); var common = new HashSet<string>(all[0], StringComparer.Ordinal);
            foreach (var keys in all) common.IntersectWith(keys);
            var features = all.SelectMany(keys => keys).Distinct(StringComparer.Ordinal).Where(key => !common.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            var states = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
            void Visit(int stage, List<HashSet<string>> selected)
            {
                if (stage < stages.Length)
                {
                    foreach (var keys in stages[stage])
                    {
                        if (keys.Any(IsObjectInstancingSelector) || selected.Where((peer, index) => domains[index].Intersect(domains[stage])
                            .Any(key => peer.Contains(key) != keys.Contains(key))).Any()) continue;
                        selected.Add(keys); Visit(stage + 1, selected); selected.RemoveAt(selected.Count - 1);
                    }
                    return;
                }
                var state = features.ToDictionary(key => key, key => selected.Any(keys => keys.Contains(key)), StringComparer.Ordinal);
                states[string.Concat(features.Select(key => state[key] ? "1" : "0"))] = state;
            }
            Visit(0, new List<HashSet<string>>());
            Require(states.Count != 0 && features.Length <= 256, "Source-control geometry lacks a bounded complete non-instanced selector cohort.");
            return new MaterialFeatureCohorts { Features = features, States = states.Values.ToArray(), RetainsInstancing = false };
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private long[] sourceControlGeometryOwners;
        private string[] sourceControlGeometryFields;
        private bool sourceControlDirectionalAdditive;
        /// <summary>True for the dedicated complete-source source-control camera preview family.</summary>
        public bool RequiresSourceControlGeometryOwner => sourceControlGeometryOwners != null;
        internal PreviewMaterialPassFamily WithSourceControlGeometryOwners(long[] owners, IEnumerable<string> fields, bool directionalAdditive = false)
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.sourceControlDirectionalAdditive = directionalAdditive;
            copy.sourceControlGeometryOwners = (long[])owners.Clone(); copy.sourceControlGeometryFields = fields.Distinct(StringComparer.Ordinal).ToArray();
            return copy;
        }
        /// <summary>Resolves one exact stored/native Material for controlled source-control geometry.</summary>
        /// <param name="source">Original Material or the supplied checked _Color-only copy.</param>
        /// <param name="ownerPathId">Original local Material PathID established by prefab PPtr traversal.</param>
        /// <param name="getter">Exact owning member getter; must also return Report.ShaderPathId's original Shader.</param>
        /// <param name="rendererPathId">Exact local source MeshRenderer established by the authenticated selected prefab.</param>
        /// <param name="sourceRenderer">Borrowed original prefab MeshRenderer returned by the owning getter.</param>
        /// <param name="previewRenderer">Owned clone retaining the complete original Mesh and Material array.</param>
        /// <param name="materialSlot">Original Material slot, also used as the unchanged submesh index.</param>
        /// <param name="colorCopy">Optional existing checked tint witness.</param>
        /// <returns>Selected contracts retaining the complete native typed Material group.</returns>
        /// <exception cref="InvalidDataException">Owner, Shader, selector or tint association disagrees.</exception>
        /// <remarks>Call on Unity's creating thread. Keep content, source, getter and tint witness alive until release.
        /// No saved field is read into a private buffer or numerically converted. Readable Mesh indices are compared without applying baseVertex; non-readable Meshes retain the supported original-owner/schema premise without forcing readability. Keep all borrowed native owners alive until deferred registration cleanup. Historical batching, native integer marshaling and physical IA/GPU delivery remain unverified.</remarks>
        public PreviewMaterialPassSet ResolveSourceControlGeometry(Material source, long ownerPathId,
            Func<long, UnityEngine.Object> getter, long rendererPathId, MeshRenderer sourceRenderer, MeshRenderer previewRenderer,
            int materialSlot, PreviewMaterialColorCopy colorCopy = null)
        {
            colorCopy?.Validate(); var original = colorCopy?.Original ?? source;
            if (!RequiresSourceControlGeometryOwner || getter == null || !source || !original
                || !sourceControlGeometryOwners.Contains(ownerPathId) || getter(ownerPathId) != original
                || original.shader != source.shader || getter(Report.ShaderPathId) != source.shader
                || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Source-control geometry requires exact stored/native Shader and Material getters.");
            var result = Resolve(source, getter, colorCopy, ownerPathId,
                storedNativeMaterialFields: new PreviewStoredNativeMaterialFields(ownerPathId, sourceControlGeometryFields));
            var mesh = PreviewMonoShaderContract.ReadSourceControlGeometryMesh(artifact.Bytes, Report, rendererPathId,
                ownerPathId, sourceRenderer, previewRenderer, materialSlot, source, getter, passes[0], sourceControlDirectionalAdditive);
            foreach (var contract in result.Contracts) contract.SourceControlGeometryMesh = mesh;
            ResolveRetainedMonoShadowCaster(result);
            return result;
        }
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        /// <summary>Registers explicitly selected source-control camera passes in authored order for one original static slot.</summary>
        /// <param name="root">Owned preview root containing exactly the selected MeshRenderer and no other Renderer.</param>
        /// <param name="renderer">Owned clone retaining its complete original Mesh and Material array.</param>
        /// <param name="materialSlot">Exact original slot/submesh certified during ResolveSourceControlGeometry.</param>
        /// <param name="passes">Exact owner-resolved camera contracts from one family, with their shared original Mesh and selector owner.</param>
        /// <returns>Reversible renderer suppression and ordered direct Mesh draws; other slots and passes remain unscheduled.</returns>
        /// <remarks>Requires the attached diagnostic XR camera. This explicitly scoped inspection supplies no whole-Material admission.
        /// No Mesh, source Material array, native field, pass state or source program is changed. Retain the root, original content,
        /// exact getters and borrowed owners until deferred registration release.</remarks>
        /// <exception cref="ArgumentException">Root, renderer, slot or selected contract association disagrees.</exception>
        /// <exception cref="NotSupportedException">The camera, source proof, live Mesh/Material ownership or input contract is unavailable.</exception>
        public PreviewMonoShaderRegistration RegisterSourceControlGeometryPreview(GameObject root, MeshRenderer renderer,
            int materialSlot, PreviewMaterialPassSet passes)
        {
            if (!diagnosticNativeInputs || !IsXrPreview)
                throw new NotSupportedException("Scoped source-control inspection requires the exact resolved diagnostic XR camera contract.");
            PreviewMonoShaderContract.ValidateSourceControlGeometryPassSet(passes);
            if (!root || !renderer || !passes.Source || materialSlot < 0)
                throw new ArgumentException("An exact original renderer, slot and Material are required.");
            var filter = renderer.GetComponent<MeshFilter>();
            passes.Contracts[0].SourceControlGeometryMesh.Validate(renderer, filter ? filter.sharedMesh : null, materialSlot, materialSlot);
            return RegisterCore(root, new Dictionary<Shader, PreviewMonoShaderContract>(), false, null, false,
                new Dictionary<Material, PreviewMaterialPassSet> { [passes.Source] = passes },
                sourceControlGeometrySlot: Tuple.Create(renderer, materialSlot));
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        private void PrepareSourceControlGeometryScope(Renderer candidate, Material[] originals, Tuple<MeshRenderer, int> scope,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> selections, bool diagnosticInputs)
        {
            var renderer = candidate as MeshRenderer;
            var filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
            var mesh = filter ? filter.sharedMesh : null;
            int slot = scope.Item2;
            if (renderer != scope.Item1 || !mesh || renderer.HasPropertyBlock() || slot < 0 || slot >= originals.Length
                || slot >= mesh.subMeshCount || originals.Length < mesh.subMeshCount || originals.Any(material => !material || !material.shader)
                || selections == null || selections.Count != 1 || !selections.TryGetValue(originals[slot], out var selected)
                || selected.Contracts.Length == 0)
                throw new NotSupportedException("Scoped source-control inspection lost its complete original static slots or selected passes.");
            PreviewMonoShaderContract.ValidateSourceControlGeometryPassSet(selected);
            selected.Contracts[0].SourceControlGeometryMesh.Validate(renderer, mesh, slot, slot);
            ValidateProfile(renderer, mesh, true);
            var state = new RendererState { Renderer = renderer, Mesh = mesh, OriginalSubmeshCount = mesh.subMeshCount,
                Originals = originals, OriginalForceOff = renderer.forceRenderingOff, Routed = new[] { slot }, ScopedSourceControlGeometry = true };
            states.Add(state);
            var bindings = new Dictionary<Tuple<Material, PreviewMonoShaderContract>, PreviewMonoBindings>();
            foreach (var contract in selected.Contracts)
                AddViewerDraw(state, slot, originals[slot], contract, diagnosticInputs, bindings);
            ValidateStaticPropertyBlocks(state);
        }
    }
}
