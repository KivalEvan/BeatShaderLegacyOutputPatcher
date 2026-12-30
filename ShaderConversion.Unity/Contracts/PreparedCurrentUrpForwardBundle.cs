using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>One original stored Material and its separately proved private current-engine Shader.</summary>
    public sealed class PreparedCurrentUrpForwardMaterial
    {
        internal PreparedCurrentUrpForwardMaterial(string member, long material, ShaderConversionReport report,
            PreviewCurrentUrpForwardArtifact artifact, PreparedMaterialSourceOwner sourceOwner = null)
        { SerializedFile = member; MaterialPathId = material; Report = report; Artifact = artifact; SourceOwner = sourceOwner; }
        /// <summary>Exact owning serialized member for the Material and original/private Shaders.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged original Material PathID.</summary>
        public long MaterialPathId { get; }
        /// <summary>The same original report instance in OriginalConversion.Shaders.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Private camera-role derivative; original native-lighting and other-role obligations remain unfulfilled.</summary>
        public PreviewCurrentUrpForwardArtifact Artifact { get; }
        internal PreparedMaterialSourceOwner SourceOwner { get; }
        internal string MaterialMemberId => SourceOwner?.Material.MemberId ?? SerializedFile;
        internal string ShaderMemberId => SourceOwner?.Shader.MemberId ?? Report.SerializedFile;
    }

    /// <summary>Pure metadata preparation for explicit current-engine roles and exact native object getters.</summary>
    /// <remarks>This receipt neither loads assets nor admits a root. Native callers must validate every selected Material,
    /// retain the complete original conversion/catalog, and register actual owned roots with the shared runtime.
    /// Unsupported report proofs are retained as failures; they do not block unrelated selected owners or grant missing roles.</remarks>
    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        private PreparationArchive archive;
        private PreparedCurrentUrpForwardBundle(PreparedBundleSource source, PreparationArchive nativeBytes,
            IReadOnlyList<ConvertedObjectAddress> addresses, List<PreparedCurrentUrpForwardMaterial> materials, List<PreparedRetainedCameraMaterial> retained, List<PreparedNativeAuthoredCameraMaterial> nativeAuthored,
            Dictionary<ShaderConversionReport, string> failures, List<PreparedNamedCaptureMaterial> namedCaptures = null,
            PreparedMonoCameraPolicy monoCameraPolicy = PreparedMonoCameraPolicy.Disabled,
            Dictionary<ShaderConversionReport, PreparedMonoCameraArtifact> monoCameraCompanions = null,
            Dictionary<ShaderConversionReport, string> monoCameraFailures = null,
            PreparedShaderInputPolicy inputPolicy = null, OriginalPreparedGraphContentPlan graphContentPlan = null)
        {
            Source = source; ShaderCatalog = source.Catalog; OriginalConversion = source.Conversion; archive = nativeBytes;
            GraphContentPlan = graphContentPlan;
            NativeObjectAddresses = addresses;
            Materials = materials.AsReadOnly(); RetainedCameraMaterials = retained.AsReadOnly(); NativeAuthoredCameraMaterials = nativeAuthored.AsReadOnly();
            PreparationFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(failures);
            NamedCaptureMaterials = (namedCaptures ?? new List<PreparedNamedCaptureMaterial>()).AsReadOnly();
            MonoCameraPolicy = monoCameraPolicy;
            MonoCameraCompanions = new ReadOnlyDictionary<ShaderConversionReport, PreparedMonoCameraArtifact>(
                monoCameraCompanions ?? new Dictionary<ShaderConversionReport, PreparedMonoCameraArtifact>());
            MonoCameraPreparationFailures = new ReadOnlyDictionary<ShaderConversionReport, string>(
                monoCameraFailures ?? new Dictionary<ShaderConversionReport, string>());
            InputPolicy = inputPolicy;
            InputResolutions = CreateInputResolutions();
        }
        /// <summary>Original standalone conversion identity, or null for a genuine dependency graph; graph reports remain in GraphContentPlan.</summary>
        public BundleConversionResult OriginalConversion { get; }
        internal PreparedBundleSource Source { get; }
        /// <summary>Exact final ContentFile publication for a dependency graph, or null for a standalone address catalog.</summary>
        public OriginalPreparedGraphContentPlan GraphContentPlan { get; }
        /// <summary>Complete original Shader address catalog; every original address remains in the final native bytes.</summary>
        public ConvertedShaderAddressCatalog ShaderCatalog { get; }
        /// <summary>Exact standalone or graph-consumer archive hash. GraphContentPlan also identifies the shared archive.</summary>
        public string NativeLoadSha256 => GraphContentPlan?.ConsumerSha256 ?? archive.Sha256;
        /// <summary>Exact native Material/original Shader/private Shader addresses in the final archive.</summary>
        public IReadOnlyList<ConvertedObjectAddress> NativeObjectAddresses { get; private set; }
        /// <summary>All qualified local original Material owners; no native object is inferred from a name.</summary>
        public IReadOnlyList<PreparedCurrentUrpForwardMaterial> Materials { get; }
        /// <summary>Exact original Material owners with a separately proved retained camera-only role.</summary>
        public IReadOnlyList<PreparedRetainedCameraMaterial> RetainedCameraMaterials { get; }
        /// <summary>Whether an independent prepared role has exact additional native object owners.</summary>
        public bool HasPreparedMaterials => Materials.Count != 0 || RetainedCameraMaterials.Count != 0 || NativeAuthoredCameraMaterials.Count != 0
            || NamedCaptureMaterials.Count != 0 || OrdinaryCameraShaders.Count != 0 || RetainedStockCameraShaders.Count != 0;
        internal IReadOnlyList<PreparedNamedCaptureMaterial> NamedCaptureMaterials { get; }
        /// <summary>Exact original owners with a complete separately qualified native-authored single camera role.</summary>
        public IReadOnlyList<PreparedNativeAuthoredCameraMaterial> NativeAuthoredCameraMaterials { get; }
        /// <summary>Readable storage candidates for exact complete static slot partitions; runtime ownership remains separate.</summary>
        public IReadOnlyList<PreparedReadablePartitionMesh> PartitionMeshes => GraphContentPlan?.PartitionMeshes
            ?? Array.AsReadOnly(Array.Empty<PreparedReadablePartitionMesh>());
        /// <summary>Reasons specific source meshes could not receive a private readable partition copy.</summary>
        public IReadOnlyList<PreparedPartitionMeshFinding> PartitionMeshFindings { get; private set; }
            = Array.AsReadOnly(Array.Empty<PreparedPartitionMeshFinding>());
        /// <summary>Sum of serialized bytes for the private partition Mesh payloads.</summary>
        public long PartitionMeshSerializedBytes => PartitionMeshes.Sum(mesh => (long)mesh.PrivateSerializedBytes);
        /// <summary>Logical referenced ranges per added Mesh; shared resource bytes are retained, not duplicated.</summary>
        public long PartitionMeshReferencedStreamBytes => PartitionMeshes.Sum(mesh => mesh.ReferencedStreamBytes);
        /// <summary>Unprepared candidate reports and actionable proof/topology reasons, with unchanged source obligations.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, string> PreparationFailures { get; }
        /// <summary>Explicit optional mono preparation policy; no execution or camera-set capability is implied.</summary>
        public PreparedMonoCameraPolicy MonoCameraPolicy { get; }
        internal IReadOnlyDictionary<ShaderConversionReport, PreparedMonoCameraArtifact> MonoCameraCompanions { get; }
        /// <summary>Separate mono companion holds; a successful prepared head role remains available.</summary>
        public IReadOnlyDictionary<ShaderConversionReport, string> MonoCameraPreparationFailures { get; }
        /// <summary>Immutable choices used by the initial preparation stage, including existing overload defaults.</summary>
        public PreparedShaderInputPolicy InputPolicy { get; }
        /// <summary>Cold typed owner outcomes from Prepare and completed With* stages; native fulfillment remains independent.</summary>
        public IReadOnlyList<PreparedInputResolution> InputResolutions { get; private set; }
        /// <summary>Returns independent bytes for the exact archive described by NativeLoadSha256.</summary>
        public byte[] CopyNativeBytes() => (byte[])NativeArchive.Clone();
        /// <summary>Reads the standalone UnityFS mount name without copying the prepared archive.</summary>
        /// <returns>The recognized CAB name, or null for a graph or unrecognized directory.</returns>
        public string ReadStandaloneCabName()
            => GraphContentPlan == null ? StandaloneNativeBundleMount.ReadCabName(NativeArchive) : null;
        internal PreparationArchive PreparationSnapshot => archive;
        internal byte[] NativeArchive => archive?.Packed
            ?? throw new NotSupportedException("A prepared dependency graph must be loaded through its exact ContentFile plan.");
        /// <summary>Length of the retained native archive, without making a byte-array copy.</summary>
        public int NativeByteLength => archive?.Packed.Length ?? checked(GraphContentPlan.Data.ConsumerBytes.Length + GraphContentPlan.Data.SharedBytes.Length);
        /// <summary>Distinct retained archive-array bytes in this receipt, including the native archive but excluding proof and tree graphs.</summary>
        /// <remarks>This cold ownership total counts array references by identity. It does not estimate AssetTypeValueField or proof-graph memory.</remarks>
        public long RetainedArchiveStorageBytes
        {
            get
            {
                var retained = new HashSet<byte[]>();
                long total = 0;
                void Add(byte[] archive)
                {
                    if (archive != null && retained.Add(archive)) total = checked(total + archive.LongLength);
                }

                archive?.AccountForStorage(Add);
                foreach (var archive in Source.Archives) { archive.Original.AccountForStorage(Add); archive.NativeInput.AccountForStorage(Add); }
                if (GraphContentPlan != null) { Add(GraphContentPlan.Data.ConsumerBytes); Add(GraphContentPlan.Data.SharedBytes); }
                foreach (var owner in Materials) owner.Artifact.AccountForStorage(Add);
                foreach (var owner in NativeAuthoredCameraMaterials)
                {
                    owner.Family.AccountForStorage(Add);
                    if (owner.CurrentMonoLineDepth is { } lineDepth)
                    {
                        Add(lineDepth.Family.Snapshot);
                        Add(lineDepth.QualificationBytes);
                    }
                }
                foreach (var owner in NamedCaptureMaterials)
                    owner.Shader.Family.AccountForStorage(Add);
                foreach (var companion in MonoCameraCompanions.Values)
                    if (companion.SourceRole is PreviewCurrentUrpForwardArtifact current) current.AccountForStorage(Add);
                foreach (var mesh in PartitionMeshes) Add(mesh.Snapshot);
                return total;
            }
        }

        // Additional cold projections retain every immutable source/role collection.
        // The caller independently proves the append and complete address catalog.
        internal PreparedCurrentUrpForwardBundle WithNativeArchive(byte[] nativeBytes, IReadOnlyList<ConvertedObjectAddress> addresses)
            => WithNativeArchive((PreparationArchive)(byte[])nativeBytes?.Clone(), addresses);

        internal PreparedCurrentUrpForwardBundle WithNativeArchive(PreparationArchive nativeBytes, IReadOnlyList<ConvertedObjectAddress> addresses)
        {
            if (nativeBytes == null || addresses == null) throw new ArgumentNullException();
            var result = (PreparedCurrentUrpForwardBundle)MemberwiseClone();
            result.archive = nativeBytes;
            result.particleShaderEvidence = null;
            result.NativeObjectAddresses = Array.AsReadOnly(addresses.ToArray());
            return result;
        }

        /// <summary>Prepares exact current-engine, retained and native-authored camera owners without native calls.</summary>
        /// <param name="shaderCatalog">Complete genuine converted Shader catalog; keep its caller-owned data stable during preparation.</param>
        /// <param name="cancellationToken">Checked between members, objects, proofs and metadata projections.</param>
        /// <returns>An immutable preparation receipt; selected-root/native input qualification remains separate.</returns>
        public static PreparedCurrentUrpForwardBundle Prepare(ConvertedShaderAddressCatalog shaderCatalog,
            CancellationToken cancellationToken = default)
            => Prepare(shaderCatalog, PreviewSceneColorSource.ControlledFirstUse, cancellationToken);

        /// <summary>Prepares camera owners with an explicit target-pipeline policy for their capture materials.</summary>
        /// <param name="shaderCatalog">Complete genuine converted Shader catalog.</param>
        /// <param name="sceneColorSource">URP opaque color replaces original GrabPass timing and moves opaque capture consumers to the transparent queue.
        /// This opt-in also permits separately proved transparent native LineRenderer families to use the current URP camera-depth array.</param>
        /// <param name="cancellationToken">Checked throughout preparation.</param>
        /// <returns>Prepared immutable owners retaining the original reports and objects.</returns>
        public static PreparedCurrentUrpForwardBundle Prepare(ConvertedShaderAddressCatalog shaderCatalog,
            PreviewSceneColorSource sceneColorSource, CancellationToken cancellationToken = default)
            => Prepare(shaderCatalog, sceneColorSource, PreparedMonoCameraPolicy.Disabled, cancellationToken);

        /// <summary>Additionally prepares exact same-bundle companions for a separately admitted direct static mono camera.</summary>
        /// <remarks>This preserves ordinary and head-SPI behavior. A companion supplies only its private camera-bank alias;
        /// complete Material/renderer/native-input/no-shadow and actual direct-draw admission remain required.</remarks>
        public static PreparedCurrentUrpForwardBundle Prepare(ConvertedShaderAddressCatalog shaderCatalog,
            PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy, CancellationToken cancellationToken)
            => Prepare(shaderCatalog, sceneColorSource, monoCameraPolicy, CurrentIndirectSpecularPolicy.Disabled, cancellationToken);

        /// <summary>Explicitly permits a separately proved current-URP environment fallback for capture fragments.</summary>
        /// <remarks>Disabled preserves existing preparation behavior. The optional producer samples URP ambient-probe L0 RGB,
        /// reflection intensity and active color space at the owned camera upload; original raw frame obligations remain unfulfilled.</remarks>
        public static PreparedCurrentUrpForwardBundle Prepare(ConvertedShaderAddressCatalog shaderCatalog,
            PreviewSceneColorSource sceneColorSource, PreparedMonoCameraPolicy monoCameraPolicy,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy, CancellationToken cancellationToken)
            => Prepare(shaderCatalog, new PreparedShaderInputPolicy(sceneColorSource, monoCameraPolicy, indirectSpecularPolicy), cancellationToken);

        /// <summary>Prepares existing typed input roles with shared explicit choices and owner-scoped cold outcomes.</summary>
        /// <remarks>A policy requests proofs; it supplies no missing resource, default, renderer or runtime admission.</remarks>
        public static PreparedCurrentUrpForwardBundle Prepare(ConvertedShaderAddressCatalog shaderCatalog,
            PreparedShaderInputPolicy inputPolicy, CancellationToken cancellationToken)
        {
            var result = PrepareCore(PreparedBundleSource.FromCatalog(shaderCatalog, cancellationToken), inputPolicy, cancellationToken);
            return inputPolicy.OptionalAudioTexture == OptionalAudioTexturePolicy.InactiveAudioLinkFallback
                ? result.WithOptionalAudioTextureProperties(cancellationToken) : result;
        }

        /// <summary>Prepares the same typed camera roles over a genuine consumer/shared graph and its exact retained native source.</summary>
        /// <remarks>The complete original report inventory remains distinct from retained native reports. Load GraphContentPlan,
        /// then bind its exact live lease with LoadedCurrentUrpForwardBundle.BindGraph. Unsupported compositions remain owner-scoped holds.</remarks>
        public static PreparedCurrentUrpForwardBundle PrepareGraph(OriginalUnadmittedShaderGraphResult graph,
            OriginalSharedDependencyPreviewPlan sourcePlan, PreparedShaderInputPolicy inputPolicy,
            OriginalSelectedPrefabPreviewPlan selectedPlan = null, CancellationToken cancellationToken = default)
        {
            var source = PreparedBundleSource.FromGraph(graph, sourcePlan, selectedPlan, cancellationToken);
            PreparedCurrentUrpForwardBundle result;
            try { result = PrepareCore(source, inputPolicy, cancellationToken, expandGraphArchives: true); }
            catch (UnpackedPreparationUnavailableException)
            {
                result = PrepareCore(source, inputPolicy, cancellationToken);
            }
            return inputPolicy.OptionalAudioTexture == OptionalAudioTexturePolicy.InactiveAudioLinkFallback
                ? result.WithOptionalAudioTextureProperties(cancellationToken) : result;
        }

        internal static PreparedCurrentUrpForwardBundle PrepareCore(PreparedBundleSource source,
            PreparedShaderInputPolicy inputPolicy, CancellationToken cancellationToken, PreparationArchive unpacked = null,
            bool expandGraphArchives = false)
        {
            if (inputPolicy == null) throw new ArgumentNullException(nameof(inputPolicy));
            var sceneColorSource = inputPolicy.SceneColorSource;
            var monoCameraPolicy = inputPolicy.MonoCameraPolicy;
            var indirectSpecularPolicy = inputPolicy.IndirectSpecularPolicy;
            if (source == null) throw new ArgumentNullException(nameof(source));
            cancellationToken.ThrowIfCancellationRequested();
            var reports = source.NativeReports;
            var currentArchives = source.Archives.ToDictionary(archive => archive.Kind, archive => unpacked
                ?? (expandGraphArchives
                    ? PreparationArchive.Unpack(archive.NativeInput.Snapshot, archive.NativeInput.Sha256,
                        allowEmpty: archive.Kind == PreparedBundleArchiveKind.SharedOriginal)
                    : (PreparationArchive)archive.NativeInput.Snapshot));
            var structural = reports.Where(report => report.StructuralStageOccurrences != null
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyStandardLightingProducer"
                    || requirement.Kind == "OriginalAuthoredSubshaderSelection" && IsRetainedTopology(report))).ToArray();
            var monoStandard = reports.Where(report => report.StructuralStageOccurrences == null && report.MonoToSpi == null
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalStandardStereoModeSelection")).ToArray();
            var nativeCandidates = reports.Where(report => !structural.Contains(report) && !monoStandard.Contains(report)
                && (StaticMonoCameraRoleProof.IsStandaloneHybridCandidate(report)
                    || (report.MonoToSpi != null || report.RuntimeRequirements.Any(requirement => requirement.Kind.StartsWith("StaticMono", StringComparison.Ordinal))
                    || AuthoredTimeNativeCameraRole.Applies(report))
                    && PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report))).ToArray();
            var intrinsicCameraCandidates = reports.Where(report => report.StructuralStageOccurrences == null && report.MonoToSpi == null
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalStereoModeSelection" && requirement.StereoModeSelection == null)
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "TwoPassViewerNativeBinding")).ToArray();
            // Pruning only: the separate proof replays all source roles and rejects any
            // live lighting, unsupported native input or changed paired expression.
            var materialCameraCandidates = reports.Where(report => report.StructuralStageOccurrences != null
                && !structural.Contains(report) && (PreviewMonoShaderContract.HasNativeMaterialGlobalReport(report)
                    || IsLegacyLightingCameraCandidate(report))).ToArray();
            var materialCurrentCandidates = materialCameraCandidates.Where(CurrentUrpForwardAdapterProof.IsStructuralMaterialCandidate).ToArray();
            // The history still contains GrabPass, but this exact selected graph proved that no loaded Shader reads it.
            // Try the ordinary source on its original ordinals. The separately verified capture-load plan omits the declaration.
            var captureScope = (source.ContentPlanIdentity as OriginalSelectedPrefabPreviewPlan)?.CaptureScope;
            var captureCandidates = reports.Where(report => PreviewCameraCaptureArtifact.DeclaresCapture(report)
                && captureScope?.FindOmission(report) == null).ToArray();
            var originalSpiCameraCandidates = reports.Where(report => !structural.Contains(report)
                && !monoStandard.Contains(report) && report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)).ToArray();
            var playerCameraCandidates = reports.Where(Original2021PlayerCameraArtifact.IsCandidate).ToArray();
            var typedMono = inputPolicy.CurrentForwardPreference == CurrentForwardInputPreference.PreferUnshadowed
                ? reports.Where(CurrentUrpForwardAdapterProof.IsTypedMonoCandidate).ToArray() : Array.Empty<ShaderConversionReport>();
            var candidates = structural.Concat(monoStandard).Concat(typedMono).Concat(nativeCandidates).Concat(intrinsicCameraCandidates)
                .Concat(materialCameraCandidates).Concat(captureCandidates).Concat(originalSpiCameraCandidates).Concat(playerCameraCandidates).Distinct().ToArray();
            // These roles still consume a packed archive and may publish another packed projection.
            if (expandGraphArchives && sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                && nativeCandidates.Any(CurrentMonoLineDepthRole.Applies))
                throw new UnpackedPreparationUnavailableException();
            var materials = new List<PreparedCurrentUrpForwardMaterial>();
            var nativeAuthored = new List<PreparedNativeAuthoredCameraMaterial>();
            var retained = new List<PreparedRetainedCameraMaterial>();
            var namedCaptures = new List<PreparedNamedCaptureMaterial>();
            var failures = new Dictionary<ShaderConversionReport, string>();
            var monoCompanions = new Dictionary<ShaderConversionReport, PreparedMonoCameraArtifact>();
            var monoFailures = new Dictionary<ShaderConversionReport, string>();
            var owners = reports.ToDictionary(report => report, source.NativeMaterialOwners);
            if (candidates.Length == 0)
                return Complete();

            var materialSnapshots = new Dictionary<PreparedBundleArchiveKind, PreviewMaterialArtifactSnapshot>();
            PreviewMaterialArtifactSnapshot MaterialSnapshot(PreparedBundleArchive archive)
            {
                if (!materialSnapshots.TryGetValue(archive.Kind, out var snapshot))
                    materialSnapshots.Add(archive.Kind, snapshot = unpacked != null ? PreviewMaterialArtifactSnapshot.FromArchive(unpacked) : PreviewMaterialArtifactSnapshot.FromPreparedSource(archive.NativeInput));
                return snapshot;
            }
            foreach (var report in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var archive = source.Archive(report);
                var current = currentArchives[archive.Kind];
                try
                {
                    if (owners[report].Count == 0)
                    {
                        failures.Add(report, "The current-engine report has no retained stored Material owner in the exact source plan.");
                        continue;
                    }
                    if (captureCandidates.Contains(report))
                    {
                        var localOwners = owners[report].Where(owner => owner.Material.MemberId == owner.Shader.MemberId).ToArray();
                        if (localOwners.Length == 0)
                        { failures.Add(report, "Prepared capture requires its exact local Material/Shader group; nonlocal capture ownership needs a separate graph binding."); continue; }
                        PreparedNamedCaptureShader capture;
                        try { capture = PreparedNamedCaptureShader.Create(current, report, MaterialSnapshot(archive), out current,
                            sceneColorSource, indirectSpecularPolicy, inputPolicy.BloomInCameraTargetAlpha); }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        { failures.Add(report, failure.Message); continue; }
                        PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, capture));
                        foreach (var owner in localOwners)
                            namedCaptures.Add(new PreparedNamedCaptureMaterial(owner.Material.MemberName, owner.Material.PathId, report, capture, owner));
                        if (localOwners.Length != owners[report].Count)
                            failures.Add(report, "Nonlocal capture Material owners need a separate exact-member graph binding; qualified local owners remain prepared.");
                        continue;
                    }
                    if (originalSpiCameraCandidates.Contains(report) || playerCameraCandidates.Contains(report))
                    {
                        NativeCameraArtifact camera; PreviewMaterialPassFamily family; PreparationArchive projected;
                        try
                        {
                            if (originalSpiCameraCandidates.Contains(report))
                                camera = OriginalSpiStaticCameraArtifact.Create(current, report, out projected,
                                    inputPolicy.AllowUnlitColorProjection, inputPolicy.IndirectSpecularPolicy == CurrentIndirectSpecularPolicy.UrpEnvironmentFallback);
                            else
                                camera = Original2021PlayerCameraArtifact.Create(current, report, out projected);
                            family = BindNativeOwners(PreviewMonoShaderContract.ReadNativeCameraFamily(current, report, camera,
                                readLocalMaterialOwners: source.Graph == null, independentStates: inputPolicy.AllowIndependentCameraStates), report);
                        }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        {
                            if (!originalSpiCameraCandidates.Contains(report)) { failures.Add(report, failure.Message); continue; }
                            PreviewCurrentUrpForwardArtifact counterpart;
                            string unshadowedHold = null;
                            try
                            {
                                counterpart = null;
                                if (inputPolicy.CurrentForwardPreference == CurrentForwardInputPreference.PreferUnshadowed)
                                    try { counterpart = PreviewCurrentUrpForwardArtifact.CreateOriginalSpiUnshadowedForwardBase(current, report); }
                                    catch (Exception unshadowedFailure) when (unshadowedFailure is NotSupportedException || unshadowedFailure is InvalidDataException)
                                    { unshadowedHold = unshadowedFailure.Message; }
                                if (counterpart == null) counterpart = PreviewCurrentUrpForwardArtifact.CreateOriginalSpiForwardBase(current, report);
                            }
                            catch (Exception currentFailure) when (currentFailure is NotSupportedException || currentFailure is InvalidDataException)
                            {
                                failures.Add(report, "Direct camera proof: " + failure.Message
                                    + (unshadowedHold == null ? "" : " Current unshadowed URP counterpart: " + unshadowedHold)
                                    + " Current URP counterpart: " + currentFailure.Message);
                                continue;
                            }
                            current = counterpart.Archive;
                            PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, counterpart));
                            foreach (var owner in owners[report])
                                materials.Add(new PreparedCurrentUrpForwardMaterial(owner.Material.MemberName, owner.Material.PathId, report, counterpart, owner));
                            continue;
                        }
                        current = projected;
                        PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, camera));
                        foreach (var owner in owners[report])
                            nativeAuthored.Add(new PreparedNativeAuthoredCameraMaterial(owner.Material.MemberName, owner.Material.PathId, report, family, camera, sourceOwner: owner));
                        continue;
                    }
                    if (nativeCandidates.Contains(report))
                    {
                        if (sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture && StaticMonoCameraRoleProof.IsCandidate(report))
                        {
                            StaticMonoCameraArtifact camera; PreviewMaterialPassFamily cameraFamily; PreparationArchive projected;
                            try
                            {
                                camera = StaticMonoCameraArtifact.Create(current, report, out projected);
                                cameraFamily = BindNativeOwners(PreviewMonoShaderContract.ReadNativeCameraFamily(current, report, camera, readLocalMaterialOwners: source.Graph == null), report);
                            }
                            catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                            { failures.Add(report, failure.Message); continue; }
                            current = projected;
                            PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, camera));
                            foreach (var owner in owners[report])
                                nativeAuthored.Add(new PreparedNativeAuthoredCameraMaterial(owner.Material.MemberName, owner.Material.PathId, report, cameraFamily, camera, sourceOwner: owner));
                            continue;
                        }
                        if (sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture && CurrentMonoLineDepthRole.Applies(report))
                        {
                            if (source.Graph != null)
                            {
                                failures.Add(report, "Prepared graph line-depth requires its explicit changed/added-object publication lineage.");
                                continue;
                            }
                            CurrentMonoLineDepthRole depth;
                            try { depth = CurrentMonoLineDepthRole.Create(current.LegacyBytes, MaterialSnapshot(archive), report, out var depthBytes); current = depthBytes; }
                            catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                            { failures.Add(report, failure.Message); continue; }
                            foreach (long id in depth.MaterialOwners)
                                nativeAuthored.Add(new PreparedNativeAuthoredCameraMaterial(report.SerializedFile, id, report, depth.Family, currentMonoLineDepth: depth));
                            HoldMono(report, "Current line-depth execution needs a qualified actual mono depth/resource producer; the SPI array is not a mono texture.");
                            continue;
                        }
                        PreviewMaterialPassFamily family;
                        try
                        {
                            var snapshot = MaterialSnapshot(archive);
                            family = BindNativeOwners(NativeAuthoredCameraRole.Read(snapshot.Archive.ExistingPackedBytes, report, snapshot), report);
                        }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        { failures.Add(report, failure.Message); continue; }
                        PreparedCoverageAlphaShader coverageAlpha = null;
                        if (source.Graph == null && inputPolicy.BloomInCameraTargetAlpha && owners[report].Count != 0)
                            coverageAlpha = PreparedCoverageAlphaShader.TryPrepare(current, report, out current);
                        foreach (var owner in owners[report])
                            nativeAuthored.Add(new PreparedNativeAuthoredCameraMaterial(owner.Material.MemberName, owner.Material.PathId, report, family,
                                sourceOwner: owner, coverageAlpha: coverageAlpha));
                        HoldMono(report, "This direct converted-family role has no typed NativeCameraArtifact companion source; its raw tree is not a mono preparation authority.");
                        continue;
                    }
                    string materialCurrentFailure = null;
                    if (materialCurrentCandidates.Contains(report))
                    {
                        PreviewCurrentUrpForwardArtifact currentMaterial = null;
                        try { currentMaterial = PreviewCurrentUrpForwardArtifact.CreateCore(current, report, 0, PreviewCurrentUrpForwardArtifact.CurrentForwardSource.StructuralMaterial); }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        { materialCurrentFailure = failure.Message; }
                        if (currentMaterial != null)
                        {
                            current = currentMaterial.Archive;
                            PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, currentMaterial));
                            foreach (var owner in owners[report])
                                materials.Add(new PreparedCurrentUrpForwardMaterial(owner.Material.MemberName, owner.Material.PathId, report, currentMaterial, owner));
                            continue;
                        }
                    }
                    if (intrinsicCameraCandidates.Contains(report) || materialCameraCandidates.Contains(report))
                    {
                        NativeCameraArtifact camera; PreviewMaterialPassFamily family; PreparationArchive projected;
                        try
                        {
                            camera = intrinsicCameraCandidates.Contains(report)
                                ? IntrinsicMonoCameraArtifact.CreateTwoPass(current, report, out projected)
                                : StructuralMaterialCameraArtifact.CreateCompleteFamily(current, report, out projected);
                            family = BindNativeOwners(PreviewMonoShaderContract.ReadNativeCameraFamily(current, report, camera, readLocalMaterialOwners: source.Graph == null), report);
                        }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        {
                            failures.Add(report, materialCurrentFailure == null ? failure.Message
                                : "Current-engine proof: " + materialCurrentFailure + " Material-camera proof: " + failure.Message);
                            continue;
                        }
                        current = projected;
                        PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, camera));
                        foreach (var owner in owners[report])
                            nativeAuthored.Add(new PreparedNativeAuthoredCameraMaterial(owner.Material.MemberName, owner.Material.PathId, report, family, camera, sourceOwner: owner));
                        continue;
                    }
                    if (!typedMono.Contains(report) && !monoStandard.Contains(report) && !report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyStandardLightingProducer"))
                    {
                        RetainedCameraArtifact camera;
                        try { camera = RetainedCameraArtifact.Create(current, report, out current); }
                        catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                        { failures.Add(report, failure.Message); continue; }
                        HoldMono(report, "Retained/ordinary camera execution uses its separate camera-set input service; it has no prepared native mono companion here.");
                        foreach (var owner in owners[report]) retained.Add(new PreparedRetainedCameraMaterial(owner.Material.MemberName, owner.Material.PathId, report, camera, owner));
                        continue;
                    }
                    PreviewCurrentUrpForwardArtifact artifact;
                    var route = monoStandard.Contains(report) ? PreviewCurrentUrpForwardArtifact.CurrentForwardSource.MonoStandard
                        : typedMono.Contains(report) ? PreviewCurrentUrpForwardArtifact.CurrentForwardSource.TypedMono
                        : PreviewCurrentUrpForwardArtifact.CurrentForwardSource.Structural;
                    try { artifact = PreviewCurrentUrpForwardArtifact.CreateCore(current, report, 0, route); }
                    catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                    { failures.Add(report, failure.Message); continue; }
                    current = artifact.Archive;
                    PrepareMono(report, () => PreparedMonoCameraArtifact.Create(current, artifact));
                    foreach (var owner in owners[report])
                        materials.Add(new PreparedCurrentUrpForwardMaterial(owner.Material.MemberName, owner.Material.PathId, report, artifact, owner));
                }
                finally { currentArchives[archive.Kind] = current; }
                void PrepareMono(ShaderConversionReport monoReport, Func<(PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes)> prepare)
                {
                    if (monoCameraPolicy == PreparedMonoCameraPolicy.Disabled) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    (PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes) companion;
                    try { companion = prepare(); }
                    catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                    { monoFailures.Add(monoReport, failure.Message); return; }
                    // Append immediately: every later role must inherit these same bytes and IDs.
                    current = companion.Bytes; monoCompanions.Add(monoReport, companion.Artifact);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (materials.Count == 0 && retained.Count == 0 && nativeAuthored.Count == 0 && namedCaptures.Count == 0)
                return Complete();
            if (source.Graph != null) return Complete();
            var currentStandalone = currentArchives[PreparedBundleArchiveKind.Standalone];
            var requested = new Dictionary<Tuple<string, long>, ConvertedObjectAddressIdentity>();
            foreach (var material in materials)
            {
                Add(material.SerializedFile, material.MaterialPathId, ConvertedAddressObjectClass.Material);
                Add(material.SerializedFile, material.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                Add(material.SerializedFile, material.Artifact.PrivateShaderPathId, ConvertedAddressObjectClass.Shader);
            }
            foreach (var material in retained)
            {
                Add(material.SerializedFile, material.MaterialPathId, ConvertedAddressObjectClass.Material);
                Add(material.SerializedFile, material.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                Add(material.SerializedFile, material.Artifact.PrivateShaderPathId, ConvertedAddressObjectClass.Shader);
            }
            foreach (var material in nativeAuthored)
            {
                Add(material.SerializedFile, material.MaterialPathId, ConvertedAddressObjectClass.Material);
                Add(material.SerializedFile, material.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                if (material.CameraArtifact != null)
                    Add(material.SerializedFile, material.CameraArtifact.PrivateShaderPathId, ConvertedAddressObjectClass.Shader);
                if (material.CoverageAlpha != null)
                    Add(material.SerializedFile, material.CoverageAlpha.PathId, ConvertedAddressObjectClass.Shader);
                if (material.CurrentMonoLineDepth != null)
                {
                    Add(material.SerializedFile, material.CurrentMonoLineDepth.DepthProperty.DerivedShaderPathId, ConvertedAddressObjectClass.Shader);
                    foreach (long id in material.CurrentMonoLineDepth.DepthProperty.SourceMaterialSha256.Keys)
                        Add(material.SerializedFile, id, ConvertedAddressObjectClass.Material);
                }
            }
            foreach (var material in namedCaptures)
            {
                Add(material.SerializedFile, material.MaterialPathId, ConvertedAddressObjectClass.Material);
                Add(material.SerializedFile, material.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                Add(material.SerializedFile, material.Shader.PrivateShaderPathId, ConvertedAddressObjectClass.Shader);
            }
            foreach (var companion in monoCompanions.Values)
            {
                Add(companion.Report.SerializedFile, companion.Report.ShaderPathId, ConvertedAddressObjectClass.Shader);
                Add(companion.Report.SerializedFile, companion.SourceExecutionShaderPathId, ConvertedAddressObjectClass.Shader);
                Add(companion.Report.SerializedFile, companion.MonoShaderPathId, ConvertedAddressObjectClass.Shader);
            }
            var projectedStandalone = currentStandalone.AddAddresses(requested.Values.ToArray(), cancellationToken, out var entries);
            cancellationToken.ThrowIfCancellationRequested();
            return Complete(projectedStandalone, entries);

            PreviewMaterialPassFamily BindNativeOwners(PreviewMaterialPassFamily family, ShaderConversionReport report)
                => source.Graph == null ? family : family.WithPreparedNativeCameraOwners(source, report);

            PreparedCurrentUrpForwardBundle Complete(PreparationArchive standalone = null, IReadOnlyList<ConvertedObjectAddress> addresses = null)
            {
                var graphArchives = source.Graph == null ? null : currentArchives.ToDictionary(pair => pair.Key, pair => pair.Value.Packed);
                var partitionMeshes = PreparedPartitionMeshPreparation.Prepare(source, graphArchives, materials,
                    nativeAuthored, out var partitionFindings, cancellationToken);
                var graphPlan = source.Graph == null ? null : OriginalPreparedGraphContentPlan.Create(source, graphArchives,
                    nativeAuthored.Select(owner => owner.CameraArtifact).Where(artifact => artifact != null).Distinct(), monoCompanions.Values,
                    materials.Select(owner => owner.Artifact).Distinct(), retained.Select(owner => owner.Artifact).Distinct(),
                    namedCaptures.Select(owner => owner.Shader).Distinct(), partitionMeshes: partitionMeshes,
                    cancellationToken: cancellationToken);
                var nativeAddresses = addresses ?? Array.Empty<ConvertedObjectAddress>();
                if (source.Catalog?.HeldMaterials.Count > 0)
                    nativeAddresses = Array.AsReadOnly(nativeAddresses.Concat(source.Catalog.HeldMaterials).ToArray());
                return new PreparedCurrentUrpForwardBundle(source,
                    source.Graph == null ? standalone ?? currentArchives[PreparedBundleArchiveKind.Standalone] : null,
                    nativeAddresses, materials, retained, nativeAuthored, failures, namedCaptures,
                    monoCameraPolicy, monoCompanions, monoFailures, inputPolicy, graphPlan)
                    { PartitionMeshFindings = partitionFindings };
            }

            void HoldMono(ShaderConversionReport report, string reason)
            {
                if (monoCameraPolicy == PreparedMonoCameraPolicy.DirectStatic) monoFailures.Add(report, reason);
            }

            void Add(string member, long id, ConvertedAddressObjectClass kind)
            {
                var key = Tuple.Create(member, id);
                if (requested.TryGetValue(key, out var previous))
                {
                    if (previous.ObjectClass != kind) throw new InvalidDataException("A prepared object has conflicting serialized classes.");
                    return;
                }
                requested.Add(key, new ConvertedObjectAddressIdentity(member, id, kind));
            }
        }

        private static bool IsRetainedTopology(ShaderConversionReport report)
        {
            // Candidate pruning only; Create replays the full source before granting any role association.
            var declarations = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            var authored = declarations.Length == 1 ? declarations[0].AuthoredSubshaderSelection : null;
            return authored != null && authored.AuthoredSubshaderCount == 1 && authored.AuthoredPasses?.Count == 2
                && authored.AuthoredPasses[0].SubShaderIndex == 0 && authored.AuthoredPasses[0].PassIndex == 0
                && authored.AuthoredPasses[1].SubShaderIndex == 0 && authored.AuthoredPasses[1].PassIndex == 1
                && string.Equals(authored.AuthoredPasses[0].LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                && string.Equals(authored.AuthoredPasses[1].LightMode, "ShadowCaster", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsLegacyLightingCameraCandidate(ShaderConversionReport report)
        {
            // Some fully authored materials have no native-global report. Try
            // the same material-camera proof for their tagged ForwardBase
            // programs without offering to synthesize omitted lighting.
            bool hasLighting = false, forward = false;
            foreach (var requirement in report.RuntimeRequirements)
                switch (requirement.Kind)
                {
                    case "LegacyLightingLayoutProducer":
                        if (requirement.SubShaderIndex != 0 || requirement.PassIndex != 0) return false;
                        hasLighting = true;
                        break;
                    case "PassRouting":
                        if (forward || requirement.SubShaderIndex != 0 || requirement.PassIndex != 0
                            || !string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase)) return false;
                        forward = true;
                        break;
                    case "ConstantBuffer":
                    case "MaterialKeyword":
                        break;
                    default:
                        return false;
                }
            return hasLighting && forward;
        }

    }
}
