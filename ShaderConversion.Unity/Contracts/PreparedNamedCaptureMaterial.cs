using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Preparation preserves the original Shader, Material and all original programs.
    // Only the appended private Shader omits the authenticated programless capture.
    internal sealed class PreparedNamedCaptureMaterial
    {
        internal readonly string SerializedFile;
        internal readonly long MaterialPathId;
        internal readonly ShaderConversionReport Report;
        internal readonly PreparedNamedCaptureShader Shader;
        internal PreparedNamedCaptureMaterial(string member, long material, ShaderConversionReport report,
            PreparedNamedCaptureShader shader, PreparedMaterialSourceOwner sourceOwner = null)
        { SerializedFile = member; MaterialPathId = material; Report = report; Shader = shader; SourceOwner = sourceOwner; }
        internal PreparedMaterialSourceOwner SourceOwner { get; }
        internal string MaterialMemberId => SourceOwner?.Material.MemberId ?? SerializedFile;
        internal string ShaderMemberId => SourceOwner?.Shader.MemberId ?? Report.SerializedFile;
    }

    internal sealed class PreparedNamedCaptureShader
    {
        private readonly AssetTypeValueField privateTree;
        internal readonly PreviewMaterialPassFamily Family;
        internal readonly ShaderConversionReport Report;
        internal readonly long PrivateShaderPathId;
        internal readonly string SourceShaderSha256, PrivateShaderSha256, PrivateShaderName;
        internal readonly string SourceLightMode, SourceLightModeTagName;
        internal readonly IReadOnlyList<string> ProgramEnvelopeSha256;
        internal readonly PreviewCameraCapturePlan Capture;
        internal readonly IReadOnlyDictionary<string, int> ExcludedNativeCaptureInputs;
        internal readonly PreparedCurrentProbeClosure CurrentProbeClosure;
        internal readonly PreparedNamedCaptureCameraClosure CurrentCameraClosure;
        internal readonly OriginalSpiCaptureCameraAliasProof OriginalSpiCamera;
        internal readonly StaticMonoCaptureReflectionProof StaticReflectionSource;
        internal readonly IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> OriginalSpiReflectionSources;
        internal readonly PreviewSceneColorSource SceneColorSource;
        internal readonly PreparedCaptureTexelSize CaptureTexelSize;
        internal bool PreservesTargetBloomAlpha => CurrentCameraClosure?.Proof.PreservesTargetBloomAlpha == true;
        private PreparedNamedCaptureShader(OriginalPrivateShaderProjection projection,
            ShaderConversionReport report, PreviewMaterialPassFamily family, PreviewCameraCapturePlan capture,
            Dictionary<string, int> excludedNativeInputs, PreparedCurrentProbeClosure currentProbeClosure,
            PreparedNamedCaptureCameraClosure currentCameraClosure, StaticMonoCaptureReflectionProof staticReflectionSource,
            PreviewSceneColorSource sceneColorSource, PreparedCaptureTexelSize captureTexelSize, string[] programHashes,
            OriginalSpiCaptureCameraAliasProof originalSpiCamera,
            IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiReflectionSources)
        {
            OriginalSpiCamera = originalSpiCamera;
            OriginalSpiReflectionSources = originalSpiReflectionSources;
            privateTree = projection.PrivateTree.Clone();
            SceneColorSource = sceneColorSource;
            CaptureTexelSize = captureTexelSize;
            ProgramEnvelopeSha256 = Array.AsReadOnly(programHashes);
            CurrentProbeClosure = currentProbeClosure; CurrentCameraClosure = currentCameraClosure; StaticReflectionSource = staticReflectionSource;
            Report = report; Family = family; Capture = capture;
            ExcludedNativeCaptureInputs = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(
                new Dictionary<string, int>(excludedNativeInputs, StringComparer.Ordinal));
            PrivateShaderPathId = projection.PrivateId;
            SourceShaderSha256 = projection.SourceSha256;
            PrivateShaderSha256 = projection.PrivateSha256;
            PrivateShaderName = Get(projection.PrivateTree, "m_Name").AsString;
            var sourcePass = Items(Items(Get(projection.SourceTree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[capture.SourceOrdinaryPass];
            var sourceModes = Items(Get(Get(sourcePass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (sourceModes.Length > 1) throw new NotSupportedException("Prepared capture has ambiguous source scheduling tags.");
            SourceLightMode = sourceModes.Length == 0 ? "" : Get(sourceModes[0], "second").AsString;
            SourceLightModeTagName = sourceModes.Length == 0 ? "LightMode" : Get(sourceModes[0], "first").AsString;
            StaticReflectionSource?.Validate(report, SourceShaderSha256, capture.SourceOrdinaryPass);
        }
        // A named capture can publish for other consumers without reading the image.
        // CurrentNamedCaptureCameraProof.Create returns null only when there is no
        // private UnityStereoGlobals alias. Keep the normal current-probe proof.
        internal bool CanUseNativeCameraForProbePass => Capture.Named && CurrentProbeClosure?.Programs.IndirectSpecular != null
            && CurrentCameraClosure == null && CaptureTexelSize == null && Report.StructuralStageOccurrences != null;

        internal AssetTypeValueField CopyPrivateTree() => privateTree.Clone();

        internal bool OwnsInitialCapture(PreviewMonoShaderContract contract)
            => contract.Capture?.Named == true || contract.Capture?.Named == false
                && SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                && (CaptureTexelSize?.Supplies(contract) ?? CurrentCameraClosure?.Proof.UrpOpaqueUnnamedCapture == true);

        internal static PreparedNamedCaptureShader Create(PreparationArchive source, ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot,
            out PreparationArchive output,
            PreviewSceneColorSource sceneColorSource = PreviewSceneColorSource.ControlledFirstUse,
            CurrentIndirectSpecularPolicy indirectSpecularPolicy = CurrentIndirectSpecularPolicy.Disabled, bool bloomInCameraTargetAlpha = false)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var originalSpiCamera = report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpiCapture")
                ? ReadOriginalSpiCaptureCamera(snapshot.Archive, report)
                : null;
            if (!TryReadNativeNullableStaticCaptureFamily(snapshot.Archive, report, out var family, out var captureFailure, snapshot,
                allowUrpOpaqueCapture: sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture, originalCamera: originalSpiCamera,
                allowMissingCaptureGlobals: bloomInCameraTargetAlpha))
                throw new NotSupportedException(captureFailure);
            var capture = PreviewCameraCaptureArtifact.CreatePrepared(snapshot.Archive, new[] { report }, true, null, false);
            var contracts = capture.Contracts.Where(contract => ReferenceEquals(contract.Report, report)).ToArray();
            if (contracts.Length != 1 || !contracts[0].Capture.Named && sceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture
                || contracts[0].Capture.RequiresSingleViewCamera
                || contracts[0].Capture.SourceCapturePass != 0 || contracts[0].Capture.SourceOrdinaryPass != 1
                || contracts[0].Capture.DerivativeOrdinaryPass != 0)
                throw new NotSupportedException("Prepared capture requires one initial named capture or an explicit URP opaque-color adaptation, and one complete current-camera continuation.");
            var plan = contracts[0].Capture;
            var staticReflectionSource = ReadStaticMonoCaptureReflectionSource(snapshot.Archive, report);
            var excludedNativeInputs = new Dictionary<string, int>(StringComparer.Ordinal);
            CurrentNonProxyCaptureProgramClosure currentProbePrograms = null;
            CurrentNamedCaptureCameraProof currentCameraProof = null;
            PreparedCaptureTexelSize captureTexelSize = null;
            string[] programHashes = null;
            IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiReflectionSources = null;
            var projection = OriginalPrivateShaderProjection.Create(source, report, (original, version, bigEndian) =>
            {
                if (originalSpiCamera != null)
                    originalSpiReflectionSources = PreparedNamedCaptureReflectionProof.ReadOriginalSpiSources(originalSpiCamera, original, version);
                var tree = ClonePreparedNamedCaptureTree(capture, report, original, contracts, excludedNativeInputs,
                    staticReflectionSource, originalSpiReflectionSources);
                var subshaders = Get(Get(tree, "m_ParsedForm"), "m_SubShaders");
                var subArray = subshaders.TemplateField.IsArray ? subshaders : Get(subshaders, "Array");
                if (subArray.Children.Count > 1)
                {
                    var authored = Items(Get(original, "m_ParsedForm"), "m_SubShaders");
                    if (authored.Count != subArray.Children.Count || !CurrentNamedCaptureCameraProof.HasIsolatedCaptureSource(authored)
                        || plan.Named || sceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture || originalSpiCamera != null)
                        throw new NotSupportedException("The private capture cannot select among alternative camera passes.");
                    // Strip only the legacy alternative from the private camera
                    // copy. The authored shader and its full blob table stay intact.
                    subArray.Children.RemoveAt(1);
                    subArray.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(1));
                }
                captureTexelSize = PreparedCaptureTexelSize.Append(original, tree, report, family.NullableStaticCaptureGroups,
                    plan, version, bigEndian);
                if (sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture && report.RuntimeRequirements.Any(requirement =>
                    requirement.Kind == "StaticMonoOriginalBuffer" && requirement.BindingName == "UnityLighting"))
                    currentProbePrograms = CurrentNonProxyCaptureProgramClosure.CreateStaticMono(original, tree, report, version, bigEndian, staticReflectionSource);
                else if (report.RuntimeRequirements.Any(requirement => requirement.Kind == LegacyNativePerDrawServices.VolumeBufferRequirement))
                    currentProbePrograms = CurrentNonProxyCaptureProgramClosure.CreateWithIndirectSpecularPolicy(original, tree, report, version, bigEndian, indirectSpecularPolicy);
                if (currentProbePrograms != null) tree = currentProbePrograms.CopyShaderTree();
                if (originalSpiCamera != null) tree = originalSpiCamera.ApplyToCaptureDerivative(tree);
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                var passes = subs.Count == 1 ? Items(subs[0], "m_Passes") : null;
                if (passes == null || passes.Count != (originalSpiCamera?.DerivativePassCount ?? 1) || Number(passes[0], "m_Type") != 0)
                    throw new NotSupportedException("The authenticated capture derivative lost its sole complete ordinary pass.");
                var tags = Get(Get(Get(passes[0], "m_State"), "m_Tags"), "tags");
                var array = tags.TemplateField.IsArray ? tags : Get(tags, "Array");
                var modes = array.Children.Where(pair => Get(pair, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (modes.Length > 1 || Items(parsed, "m_SubShaders").SelectMany(sub => Items(sub, "m_Passes"))
                    .SelectMany(pass => Items(Get(Get(pass, "m_State"), "m_Tags"), "tags"))
                    .Any(pair => Get(pair, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                        && PreviewNativeStockTagHandoff.IsCameraTag(Get(pair, "second").AsString)))
                    throw new NotSupportedException("The source capture cannot already own or ambiguously replace a private stock camera tag.");
                var tag = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
                Get(tag, "first").AsString = "LightMode";
                Get(tag, "second").AsString = PreviewNativeStockTagHandoff.CameraPassTag(0);
                array.Children = array.Children.Where(pair => !modes.Contains(pair)).Concat(new[] { tag }).ToList();
                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                string identity = PreviewCameraCaptureArtifact.Hash(original.WriteToByteArray(false)) + "\n" + report.SerializedFile + "\n"
                    + report.ShaderPathId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (currentProbePrograms != null) identity += "\n" + currentProbePrograms.MigratedShaderSha256;
                if (sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture) identity += "\nURPOpaqueTexture";
                string name = "Hidden/ShaderConversion/NamedCapture/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(identity));
                Get(tree, "m_Name").AsString = Get(parsed, "m_Name").AsString = name;
                currentCameraProof = originalSpiCamera == null
                    ? CurrentNamedCaptureCameraProof.Create(original, tree, report, version, bigEndian,
                        allowUrpOpaqueCapture: sceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture && (!plan.Named || captureTexelSize != null),
                        bloomAlphaPrivateName: bloomInCameraTargetAlpha && plan.Named && currentProbePrograms == null
                            ? "Hidden/ShaderConversion/NamedCapture/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(identity + "\nPreserveTargetBloomAlpha"))
                            : null)
                    : CurrentNamedCaptureCameraProof.BindOriginalSpi(originalSpiCamera, original, tree, version, bigEndian,
                        PreviewNativeStockTagHandoff.CameraPassTag(0));
                if (family.NullableStaticCaptureGroups.NeedsTargetAlphaProof && currentCameraProof?.PreservesTargetBloomAlpha != true)
                    throw new NotSupportedException("Capture without material globals has no proved RGB complement with preserved camera bloom alpha.");
                if (!ShaderSerializationSchema.TryRead(tree, out var schema) || schema.IsPlayer)
                    throw new NotSupportedException("Prepared capture requires its complete editor-schema program metadata.");
                programHashes = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false)
                    .TargetPrograms.Select(PreviewCameraCaptureArtifact.Hash).ToArray();
                return tree;
            });
            if (!capture.ShaderLineage.TryGetValue(Tuple.Create(report.SerializedFile, report.ShaderPathId), out var lineage)
                || lineage.Item1 != projection.SourceSha256
                || family.NullableStaticCaptureGroups == null || family.NullableStaticCaptureGroups.SourceShaderSha256 != lineage.Item1)
                throw new NotSupportedException("The private capture projection differs from its exact retained original Shader/group lineage.");
            var currentProbeClosure = PreparedCurrentProbeClosure.BindProjection(currentProbePrograms, report, projection);
            var currentCameraClosure = PreparedNamedCaptureCameraClosure.BindProjection(currentCameraProof, report, projection);
            RequirePreparedNamedCaptureInputs(snapshot.Archive, report, family.NativePropertyTypes, currentProbeClosure, currentCameraClosure, staticReflectionSource,
                captureTexelSize, originalSpiReflectionSources);
            var artifact = new PreparedNamedCaptureShader(projection, report, family, plan, excludedNativeInputs, currentProbeClosure, currentCameraClosure,
                staticReflectionSource, sceneColorSource, captureTexelSize, programHashes, originalSpiCamera, originalSpiReflectionSources);
            output = projection.Archive;
            return artifact;
        }
    }

    internal sealed class LoadedNamedCaptureMaterial
    {
        internal readonly LoadedCurrentUrpForwardBundle Bundle;
        internal readonly PreparedNamedCaptureMaterial Prepared;
        internal readonly Material Source;
        internal readonly Shader OriginalShader, PrivateShader;
        internal LoadedNamedCaptureMaterial(LoadedCurrentUrpForwardBundle bundle, PreparedNamedCaptureMaterial prepared)
        {
            Bundle = bundle; Prepared = prepared;
            Source = bundle.Get(prepared.MaterialMemberId, prepared.MaterialPathId) as Material;
            OriginalShader = bundle.Get(prepared.ShaderMemberId, prepared.Report.ShaderPathId) as Shader;
            PrivateShader = bundle.Get(prepared.ShaderMemberId, prepared.Shader.PrivateShaderPathId) as Shader;
            Validate();
        }
        internal void Validate()
        {
            if (!Source || !OriginalShader || !PrivateShader || OriginalShader == PrivateShader || Source.shader != OriginalShader
                || Bundle.Get(Prepared.MaterialMemberId, Prepared.MaterialPathId) != Source
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.Report.ShaderPathId) != OriginalShader
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.Shader.PrivateShaderPathId) != PrivateShader
                || PrivateShader.name != Prepared.Shader.PrivateShaderName || !PrivateShader.isSupported
                || !Bundle.ShaderReports.TryGetValue(OriginalShader, out var report) || !ReferenceEquals(report, Prepared.Report))
                throw new NotSupportedException("Prepared capture lost its exact original Material/Shader/private Shader getters.");
        }
        internal PreviewMaterialPassSet Resolve()
            => Resolve(Source, null);

        internal PreviewMaterialPassSet Resolve(Material source, NamedCaptureMaterialColorAssociation association)
            => Resolve(source, association, false);
        internal PreviewMaterialPassSet ResolveRetainedStock(Material source, NamedCaptureMaterialColorAssociation association)
            => Resolve(source, association, true);
        private PreviewMaterialPassSet Resolve(Material source, NamedCaptureMaterialColorAssociation association, bool retainedStock)
        {
            Validate(); association?.Validate();
            if (association == null ? source != Source : !ReferenceEquals(association.Owner, this) || association.Copy != source)
                throw new NotSupportedException("Prepared capture selection lost its exact original/caller-copy provenance.");
            Func<long, UnityEngine.Object> getter = id => Bundle.Get(Prepared.MaterialMemberId, id);
            var dispatch = source.enableInstancing && (retainedStock || Prepared.Shader.OriginalSpiCamera != null)
                ? new PreparedCaptureOrdinaryDispatch(this, source, association,
                    retainedStock ? PreparedCaptureDispatchRole.RetainedStockUrp : PreparedCaptureDispatchRole.OriginalSpiPaired) : null;
            var family = dispatch != null
                ? Prepared.Shader.Family.ResolvePreparedOrdinaryCapture(source, getter, association?.ColorCopy, dispatch)
                : association == null ? Prepared.Shader.Family.Resolve(Source, getter)
                    : Prepared.Shader.Family.Resolve(association.ColorCopy, getter);
            if (family.Contracts.Length != 1 || !HasNullableStaticCaptureGroups(family.Contracts[0]))
                throw new NotSupportedException("Prepared capture lost its complete sole certified native Material group.");
            var contract = family.Contracts[0];
            if (retainedStock && Prepared.Shader.CanUseNativeCameraForProbePass)
            {
                // Feature selection is material-specific. A packed scene-color read
                // still needs the certified camera and eye mapping.
                foreach (var input in contract.Textures)
                    if (input.Name == Prepared.Shader.Capture.TextureName)
                        throw new NotSupportedException("The selected probe pass needs a certified scene-color camera binding.");
            }
            if (Prepared.Shader.OriginalSpiCamera != null)
            {
                contract = WithOriginalSpiCaptureCameraAlias(contract, Prepared.Shader.OriginalSpiCamera);
                family = new PreviewMaterialPassSet(source, new[] { contract });
            }
            // Both converted and original SPI captures retain the authored Material declarations.
            // Keep the selected cohort's fully typed banks under Unity's control.
            List<string> groups = null;
            foreach (var buffer in contract.Buffers)
                if (IsPreparedCaptureMaterialGroup(buffer, contract.RetainedNativePropertyTypes))
                    (groups ??= new List<string>()).Add(buffer.Name);
            contract.PreparedCaptureMaterialGroups = groups?.ToArray();
            contract.PreparedNamedCaptureMaterial = this;
            contract.PreparedNamedCaptureColorCopy = association;
            ValidateSourceMaterial(contract, source);
            return family;
        }

        internal void ValidateSourceMaterial(PreviewMonoShaderContract contract, Material source)
        {
            Validate();
            var association = contract.PreparedNamedCaptureColorCopy;
            association?.Validate();
            if (!ReferenceEquals(contract.PreparedNamedCaptureMaterial, this) || !ReferenceEquals(contract.Report, Prepared.Report)
                || !source || source.shader != OriginalShader
                || (association == null ? source != Source : !ReferenceEquals(association.Owner, this) || association.Copy != source)
                || contract.NativeMaterialOwner(source) != Prepared.MaterialPathId)
                throw new NotSupportedException("Prepared capture lost its exact stored original Material or associated caller copy.");
            contract.MaterialPassSelection.Validate(source);
            // The association already checked this same copy in this read-only operation.
            if (association == null || !ReferenceEquals(contract.NativeMaterialColorCopy, association.ColorCopy))
                contract.NativeMaterialColorCopy?.Validate();
            contract.RequireUnmodifiedPreparedCaptureMaterialGroups(Source);
            if (source != Source) contract.RequireUnmodifiedPreparedCaptureMaterialGroups(source);
            if (association != null)
                foreach (var bank in contract.Buffers)
                    if (!source.GetConstantBuffer(bank.Name).Equals(default(GraphicsBufferHandle)))
                        throw new NotSupportedException("A named-capture caller copy cannot replace a consumed source/native buffer: " + bank.Name + ".");
        }

        internal bool HasSourceBufferOverride(PreviewMonoShaderContract contract, string name)
        {
            var association = contract.PreparedNamedCaptureColorCopy;
            if (association != null && !ReferenceEquals(association.Owner, this))
                throw new NotSupportedException("A prepared capture buffer guard has another caller-copy owner.");
            return !Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                || association != null && !association.Copy.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle));
        }
    }

    // Bound to one current root/renderer/complete original array. No serialized
    // Renderer identity is invented, and no authority is inferred from its name.
    internal sealed class PreparedNamedCaptureSlot
    {
        private readonly OwnedRootShaderScope scope;
        private readonly PreparedRegistrationValidation validation;
        private readonly Material[] sources;
        private readonly Shader[] shaders;
        private readonly LightProbeUsage lightProbeUsage;
        private readonly Transform probeAnchor;
        private readonly GameObject proxyVolume;
        private readonly Action nullableSourceOwnerValidationReceipt;
        private readonly List<Material> currentMaterials = new List<Material>();
        internal readonly LoadedNamedCaptureMaterial Owner;
        internal readonly Renderer Renderer;
        internal readonly int Slot;
        internal readonly PreviewMonoShaderContract Contract;
        internal IPreparedRetainedCapturePublication RetainedPublication { get; private set; }
        internal Renderer PublishedRenderer => RetainedPublication?.Renderer ?? Renderer;
        internal PreparedRegistrationValidation Validation => validation;
        internal Material Source => sources[Slot];
        internal string NativeLightMode => Tags[0];
        internal readonly string[] Tags, SourceLightModes;
        private PreparedNamedCaptureSlot(OwnedRootShaderScope scope, Renderer renderer, Material[] sources,
            int slot, LoadedNamedCaptureMaterial owner, PreviewMonoShaderContract contract, PreparedRegistrationValidation validation)
        {
            this.scope = scope; this.validation = validation; Renderer = renderer; this.sources = (Material[])sources.Clone();
            shaders = sources.Select(material => material ? material.shader : null).ToArray();
            Slot = slot; Owner = owner; Contract = contract;
            lightProbeUsage = renderer.lightProbeUsage; probeAnchor = renderer.probeAnchor;
            proxyVolume = renderer.lightProbeProxyVolumeOverride;
            Tags = new[] { PreviewNativeStockTagHandoff.CameraPassTag(0) }; SourceLightModes = new[] { contract.LightMode };
            nullableSourceOwnerValidationReceipt = () =>
            {
                ValidateSource();
                contract.PreparedCaptureCamera?.ValidateAfterSource(contract);
                if (contract.PreparedCurrentProbe != null)
                {
                    contract.PreparedCurrentProbe.ValidateAfterSource(contract);
                    ValidateCurrentProbeStateAfterSource();
                }
                contract.PreparedNamedCaptureReflection?.ValidateAfterSourceAndProbe(null);
            };
        }
        internal PreparedNamedParticleCapture ParticleBody { get; private set; }
        internal static PreviewMaterialPassSet Bind(OwnedRootShaderScope scope, Renderer renderer, Material[] sources,
            int slot, PreviewMaterialPassSet family, PreparationArchive originalBytes, PreviewNativeVertexInputInheritance inputs,
            PreparedDrawingParticleBody body = null)
            => BindWithValidation(scope, renderer, sources, slot, family, scope?.Validation, originalBytes: originalBytes, inputs: inputs, body: body);

        private static PreviewMaterialPassSet BindWithValidation(OwnedRootShaderScope scope, Renderer renderer, Material[] sources,
            int slot, PreviewMaterialPassSet family, PreparedRegistrationValidation validation,
            IPreparedRetainedCapturePublication publication = null, PreparationArchive originalBytes = null,
            PreviewNativeVertexInputInheritance inputs = null, PreparedDrawingParticleBody body = null)
        {
            if (!renderer || scope == null || validation == null || !scope.Renderers.Contains(renderer) || sources == null
                || slot < 0 || slot >= sources.Length || !sources[slot] || family?.Source != sources[slot]
                || family.Contracts.Length != 1 || family.Contracts[0].PreparedNamedCaptureMaterial == null)
                throw new NotSupportedException("Prepared capture needs its exact static root/array/slot/Material owner.");
            if (inputs != null) family = inputs.Apply(originalBytes, family);
            var source = family.Contracts[0];
            if (source.NativeVertexInputInheritance?.Matches(source) != true)
                throw new NotSupportedException("Prepared capture needs its exact native vertex input certificate.");
            var preparedShader = source.PreparedNamedCaptureMaterial.Prepared.Shader;
            if (!HasNullableStaticCaptureGroups(source) || !preparedShader.OwnsInitialCapture(source) || source.RequiresSingleViewCamera
                || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(source)
                || renderer is SkinnedMeshRenderer && !PreviewMonoBindings.CanUsePreparedCaptureSkinnedSourceLayout(source))
                throw new NotSupportedException("Prepared capture needs the unchanged complete native static input ABI.");
            var contract = source.ClonePreparedNamedCapture();
            if (contract.AuthoredSubshaderPassCounts.Length > 1)
            {
                // The private Shader was projected to the sole camera continuation.
                // Keep the full layout on the source used for material selection.
                contract.NativePassLayouts = new[] { source.NativePassLayouts[0] };
                contract.AuthoredSubshaderPassCounts = new[] { source.PrimaryPassCount };
            }
            var owner = new PreparedNamedCaptureSlot(scope, renderer, sources, slot, source.PreparedNamedCaptureMaterial, contract, validation);
            contract.PreparedNamedCaptureSlot = owner;
            owner.RetainedPublication = publication;
            if (body != null)
            {
                if (body.Renderer != renderer || publication != null || slot != 0 || sources.Length != 1
                    || body.OriginalSlots[0] != sources[0] || body.Root != scope.Root)
                    throw new NotSupportedException("The capture does not own the original particle body slot.");
                owner.ParticleBody = new PreparedNamedParticleCapture(body, contract);
            }
            contract.SubshaderIdentity = null; contract.SubshaderIdentityShader = null;
            owner.ValidateSource();
            contract.PreparedCurrentProbe = owner.Owner.Prepared.Shader.CurrentProbeClosure?.Bind(contract);
            contract.PreparedCaptureCamera = owner.Owner.Prepared.Shader.CurrentCameraClosure?.Bind(contract);
            if (contract.PreparedCurrentProbe != null) owner.ValidateCurrentProbeState();
            if (PreparedNamedCaptureReflectionProof.TryRead(contract) != null)
                contract.PreparedNamedCaptureReflection = new PreparedNamedCaptureReflectionInputs(owner);
            if (body != null && (contract.PreparedCurrentProbe != null || contract.PreparedNamedCaptureReflection != null))
                throw new NotSupportedException("Named particle captures cannot borrow a static reflection or probe input.");
            contract.NullableSourceOwnerValidation = owner.nullableSourceOwnerValidationReceipt;
            return new PreviewMaterialPassSet(family.Source, new[] { contract });
        }
        internal static PreviewMaterialPassSet BindRetainedView(OwnedRootShaderScope sourceScope, RetainedStockSourceRenderer source,
            int slot, PreviewMaterialPassSet family, RetainedStockCapturePublication publication)
        {
            if (publication == null)
                throw new NotSupportedException("Prepared stock capture requires a distinct source-to-helper publication.");
            var conversion = publication.Bundle.Prepared.OriginalConversion;
            if (sourceScope == null || sourceScope.Mapping.Count != conversion.Shaders.Count
                || sourceScope.Mapping.Any(pair => !pair.Key || !conversion.Shaders.Any(report => ReferenceEquals(report, pair.Value))))
                throw new NotSupportedException("Prepared stock capture lost its exact complete original root/report scope.");
            // The parent admitted the complete original root before publishing other owned roles.
            // Each view still starts with fresh validation of its exact source slot.
            var result = BindWithValidation(sourceScope, source.Source, source.Materials, slot, family,
                new PreparedRegistrationValidation(), publication);
            publication.Bind(result.Contracts[0].PreparedNamedCaptureSlot);
            return result;
        }
        internal static PreviewMaterialPassSet BindRetainedSkinnedView(OwnedRootShaderScope scope, RetainedStockSkinnedPlan source,
            int slot, PreviewMaterialPassSet family, PreparedRetainedSkinnedCapturePublication publication)
        {
            if (publication == null || source == null || !ReferenceEquals(source.Scope, scope))
                throw new NotSupportedException("Prepared skinned capture needs its exact complete original array owner.");
            var conversion = publication.Bundle.Prepared.OriginalConversion;
            if (scope.Mapping.Count != conversion.Shaders.Count
                || scope.Mapping.Any(pair => !pair.Key || !conversion.Shaders.Any(report => ReferenceEquals(report, pair.Value))))
                throw new NotSupportedException("Prepared skinned capture lost its complete original root/report scope.");
            var result = BindWithValidation(scope, source.Renderer, source.Materials, slot, family,
                new PreparedRegistrationValidation(), publication);
            publication.Bind(result.Contracts[0].PreparedNamedCaptureSlot);
            return result;
        }

        internal bool HasLiveNullableSourceOwnerValidationReceipt(PreviewMonoShaderContract contract)
            => ReferenceEquals(Contract, contract)
                && ReferenceEquals(contract.NullableSourceOwnerValidation, nullableSourceOwnerValidationReceipt);

        internal void ValidateCurrentProbeState()
        {
            ValidateSource();
            ValidateCurrentProbeStateAfterSource();
        }
        // Requires this slot's fresh ValidateSource in the same callback-free read prefix.
        internal void ValidateCurrentProbeStateAfterSource()
        {
            if (!Validation.RequiresStructuralValidation) return;
            if (Contract.PreparedCurrentProbe == null || Renderer.lightProbeUsage != lightProbeUsage
                || Renderer.probeAnchor != probeAnchor || Renderer.lightProbeProxyVolumeOverride != proxyVolume)
                throw new NotSupportedException("Current capture probes lost their exact renderer/probe configuration.");
            if (!(Renderer is MeshRenderer staticRenderer))
                throw new NotSupportedException("Current probe capture needs its separately qualified static renderer owner.");
            PreviewCurrentSceneShInputs.ValidatePreparedRenderer(staticRenderer, (RetainedPublication as RetainedStockCapturePublication)?.Animation);
        }
        internal void ValidatePublishedCopy(Material copy)
        {
            ValidateSource();
            ValidatePublishedCopyAfterSource(copy);
        }
        // Requires this slot's fresh source check in the same callback-free read operation.
        internal void ValidatePublishedCopyAfterSource(Material copy)
        {
            if (!Validation.RequiresStructuralValidation) return;
            if (Contract.PreparedCurrentProbe != null) ValidateCurrentProbeStateAfterSource();
            if (RetainedPublication != null) { RetainedPublication.ValidateCopy(copy); return; }
            scope.Validate();
            Renderer.GetSharedMaterials(currentMaterials);
            if (!copy || copy.shader != Owner.PrivateShader || currentMaterials.Count != sources.Length
                || Slot < 0 || Slot >= currentMaterials.Count || currentMaterials[Slot] != copy)
                throw new NotSupportedException("Current capture inputs need their exact private copy in the certified complete published array.");
        }
        internal void ValidateSource()
        {
            if (!Validation.RequiresStructuralValidation) return;
            Owner.ValidateSourceMaterial(Contract, Source);
            if (!scope.Root || !Renderer || Renderer.GetType() != typeof(MeshRenderer) && ParticleBody == null
                    && !(Renderer.GetType() == typeof(SkinnedMeshRenderer) && RetainedPublication is PreparedRetainedSkinnedCapturePublication)
                || Renderer.transform != scope.Root.transform && !Renderer.transform.IsChildOf(scope.Root.transform)
                || !scope.Renderers.Contains(Renderer)
                || !ReferenceEquals(Contract.PreparedNamedCaptureSlot, this)
                || !ReferenceEquals(Contract.PreparedNamedCaptureMaterial, Owner)
                || !HasNullableStaticCaptureGroups(Contract) || Contract.PassIndex != 0 || Contract.PrimaryPassCount != Contract.Capture?.DerivativePassCount
                || Contract.NativeVertexInputInheritance?.Matches(Contract) != true)
                throw new NotSupportedException("Prepared capture lost its sealed root/slot/input/Material-family ownership.");
            if (RetainedPublication is PreparedRetainedSkinnedCapturePublication skinned) skinned.ValidateSource(Contract);
            for (int slot = 0; slot < sources.Length; slot++)
            {
                var material = sources[slot];
                if (!ReferenceEquals(material, null) && (!material || !shaders[slot] || material.shader != shaders[slot]
                    || !scope.Mapping.ContainsKey(shaders[slot]) && !(slot != Slot
                        && RetainedPublication is RetainedStockCapturePublication
                        && scope.MixedSlots?.OwnsRetainedCopy(material, scope.Mapping) == true)))
                    throw new NotSupportedException("A prepared capture source array lost an original Material/Shader/report owner.");
            }
            if (Source.enableInstancing && Contract.PreparedCaptureOrdinaryDispatch == null || Source.passCount < 1)
                throw new NotSupportedException("Prepared capture cannot replace an instanced or unavailable original source pass.");
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static StaticMonoCaptureReflectionProof ReadStaticMonoCaptureReflectionSource(PreparationArchive bytes, ShaderConversionReport report)
        {
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalBuffer"
                && requirement.BindingName == "UnityReflectionProbes")
                || report.RuntimeRequirements.Any(requirement => requirement.Kind == LegacyNativePerDrawServices.ReflectionBufferRequirement))
                return null;
            return WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                if (assets.file.Header.Endianness)
                    throw new NotSupportedException("Static capture reflection requires the existing little-endian D3D11 source boundary.");
                return StaticMonoCaptureReflectionProof.Create(tree, report, assets.file.Metadata.UnityVersion, 1);
            });
        }

        internal static AssetTypeValueField ClonePreparedNamedCaptureTree(byte[] bytes, ShaderConversionReport report)
            => WithMaterialTree(bytes, report, (tree, assets, manager) => tree.Clone());

        internal static AssetTypeValueField ClonePreparedNamedCaptureTree(PreviewCameraCaptureArtifact capture, ShaderConversionReport report,
            AssetTypeValueField original, PreviewMonoShaderContract[] contracts, IDictionary<string, int> excludedNativeInputs,
            StaticMonoCaptureReflectionProof staticReflectionSource,
            IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiReflectionSources)
        {
            return WithMaterialTree(capture.Archive, report, (tree, assets, manager) =>
            {
                var clone = tree.Clone();
                var native = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var contract in contracts)
                {
                    var reflection = PreparedNamedCaptureReflectionProof.TryReadStaticSource(contract, staticReflectionSource, originalSpiReflectionSources);
                    if (reflection == null) continue;
                    foreach (var input in contract.Textures.Where(reflection.Supplies))
                    {
                        if (native.TryGetValue(input.Name, out int prior) && prior != input.Dimension)
                            throw new NotSupportedException("Native reflection cohorts disagree on their exact resource dimensions.");
                        native[input.Name] = input.Dimension;
                    }
                }
                if (originalSpiReflectionSources != null)
                    foreach (var input in originalSpiReflectionSources.Values.SelectMany(requirements => requirements)
                        .Where(requirement => requirement.Kind == LegacyNativePerDrawServices.TextureRequirement))
                        native[input.BindingName] = input.NativeTexture.TextureDimension;
                if (native.Count == 0) return clone;
                var originalProperties = Items(Get(Get(original, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                var properties = Get(Get(Get(clone, "m_ParsedForm"), "m_PropInfo"), "m_Props");
                var array = properties.TemplateField.IsArray ? properties : Get(properties, "Array");
                var before = array.Children.ToArray();
                bool bigEndian = assets.file.Header.Endianness;
                var removed = new HashSet<AssetTypeValueField>();
                foreach (var input in native)
                {
                    if (originalProperties.Any(property => Get(property, "m_Name").AsString == input.Key))
                        throw new NotSupportedException("Native reflection cannot remove or replace an authored Shader property.");
                    var audits = capture.AppendedMaterialInputs.Where(audit => audit.SerializedFile == report.SerializedFile
                        && audit.ShaderPathId == report.ShaderPathId && audit.PropertyName == input.Key).ToArray();
                    var additions = before.Where(property => Get(property, "m_Name").AsString == input.Key).ToArray();
                    if (audits.Length != 1 || additions.Length != 1 || audits[0].TextureDimension != input.Value
                        || Get(additions[0], "m_Type").AsInt != audits[0].PropertyType
                        || Get(Get(additions[0], "m_DefTexture"), "m_TexDim").AsInt != input.Value
                        || PreviewCameraCaptureArtifact.Hash(additions[0].WriteToByteArray(bigEndian)) != audits[0].PropertyMetadataSha256)
                        throw new NotSupportedException("Native reflection exclusion needs one exact audit-proved newly appended cube declaration.");
                    removed.Add(additions[0]);
                }
                array.Children = before.Where(property => !removed.Contains(property)).ToList();
                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                if (array.Children.Count < originalProperties.Count || !originalProperties.Select((property, index) =>
                    property.WriteToByteArray(bigEndian).SequenceEqual(array.Children[index].WriteToByteArray(bigEndian))).All(value => value))
                    throw new NotSupportedException("Native reflection exclusion changed the complete original property prefix.");
                foreach (var input in native) excludedNativeInputs.Add(input.Key, input.Value);
                return clone;
            });
        }

        internal static void RequirePreparedNamedCaptureInputs(PreparationArchive bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, int> properties,
            PreparedCurrentProbeClosure currentProbes = null, PreparedNamedCaptureCameraClosure currentCamera = null,
            StaticMonoCaptureReflectionProof staticReflectionSource = null, PreparedCaptureTexelSize captureTexelSize = null,
            IReadOnlyDictionary<int, ShaderRuntimeRequirement[]> originalSpiReflectionSources = null)
        {
            WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                staticReflectionSource?.Validate(report, PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)), 1);
                if (currentProbes != null && (!ReferenceEquals(currentProbes.Report, report)
                    || currentProbes.OriginalShaderSha256 != PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness))))
                    throw new NotSupportedException("Current capture input closure belongs to another exact source Shader/report.");
                if (currentCamera != null && (!ReferenceEquals(currentCamera.Proof.Report, report)
                    || currentCamera.Proof.SourceShaderSha256 != PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness))))
                    throw new NotSupportedException("Current capture camera input proof belongs to another exact source Shader/report.");
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                var passes = CurrentNamedCaptureCameraProof.HasIsolatedCaptureSource(subs) ? Items(subs[0], "m_Passes") : null;
                if (passes == null || passes.Count != 1 + (currentCamera?.Proof.OriginalSpiSource?.DerivativePassCount ?? 1) || Number(passes[0], "m_Type") != 2 || Number(passes[1], "m_Type") != 0)
                    throw new NotSupportedException("Prepared capture needs the complete initial-capture/sole-continuation source topology.");
                var originalCamera = currentCamera?.Proof.OriginalSpiSource;
                var cohorts = ReadMaterialFeatureCohorts(passes[1], UsesLegacyKeywordSchema(tree));
                var storedOwners = new Lazy<StoredMaterialOwner[]>(() => ReadStoredMaterialOwners(assets, manager, report.ShaderPathId));
                foreach (var states in cohorts.States)
                {
                    var contract = ReadInitialCapture(tree, assets, manager, report, states, originalCamera != null,
                        originalCamera?.CaptureTextureDimension ?? 2, storedOwners, originalCamera).Item1.Single();
                    if (originalCamera != null) contract = WithOriginalSpiCaptureCameraAlias(contract, originalCamera);
                    var reflection = PreparedNamedCaptureReflectionProof.TryReadStaticSource(contract, staticReflectionSource, originalSpiReflectionSources);
                    if (!contract.Capture.Named && !(captureTexelSize?.SuppliesSource(contract)
                            ?? (currentCamera?.Proof.UrpOpaqueUnnamedCapture == true && ReadRetainedCaptureTexelSizeField(contract) == null))
                        || contract.RequiresSingleViewCamera || contract.RequiresNativeGlobalArrayProvider
                        || contract.CurrentBloomFog || contract.Tessellation != null || contract.NativeReflection != null)
                        throw new NotSupportedException("Prepared capture supplies no unrelated draw, lighting, bloom or native-global producer.");
                    foreach (var buffer in contract.Buffers)
                    {
                        if (buffer.Name == "$Globals")
                        {
                            if (buffer.Fields.Any(field => field.Type == 1))
                                throw new NotSupportedException("Prepared capture requires a separate native integer/control-word qualification for this Material group.");
                            continue;
                        }
                        if (buffer.Name == "UnityPerDraw" && PreviewMonoBindings.NativeStaticPrefix(contract)) continue;
                        if (IsPreparedCaptureMaterialGroup(buffer, properties)) continue;
                        if (currentCamera?.Supplies(buffer) == true || reflection?.Supplies(buffer) == true || currentProbes?.SuppliesShBank(buffer) == true
                            || currentProbes?.SuppliesSourceShBank(buffer) == true || currentProbes?.SuppliesIndirectSpecularBank(buffer) == true
                            || currentProbes?.SkipsDisabledVolume(buffer) == true) continue;
                        if (buffer.Fields.Length == 0 || buffer.Fields.Any(field => !field.UnreadByProgram && !field.UnconsumedVarying
                            && (!PreviewMonoBindings.IsCurrentInput(field.Name)
                                || field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0")))
                            throw new NotSupportedException("Prepared capture has a live or unqualified additional buffer input: " + buffer.Name + ".");
                    }
                    var unprovidedTextures = contract.Textures.Where(texture => texture.Name != contract.Capture.TextureName
                        && !properties.ContainsKey(texture.Name) && !texture.OptionalNativeGlobal && reflection?.Supplies(texture) != true
                        // Admission borrows and validates this existing engine LUT; preparation does not invent its pixels.
                        && !(texture.Name == "unity_NHxRoughness" && texture.Dimension == 2)
                        && currentProbes?.SkipsDisabledVolume(texture) != true).Select(texture => texture.Name).ToArray();
                    if (unprovidedTextures.Length != 0)
                        throw new NotSupportedException("Prepared capture requires a separate producer for unexposed noncapture textures: "
                            + string.Join(", ", unprovidedTextures) + ".");
                }
                return true;
            });
        }

        internal PreparedNamedCaptureReflectionInputs PreparedNamedCaptureReflection;
        internal PreparedCurrentProbeBinding PreparedCurrentProbe;
        internal PreparedNamedCaptureCameraBinding PreparedCaptureCamera;
        internal LoadedNamedCaptureMaterial PreparedNamedCaptureMaterial;
        internal PreparedNamedCaptureSlot PreparedNamedCaptureSlot;
        internal string[] PreparedCaptureMaterialGroups;
        internal static bool IsPreparedCaptureMaterialGroup(Buffer buffer, IReadOnlyDictionary<string, int> properties)
            => buffer.Name != "$Globals" && IsNativeAuthoredMaterialGroup(buffer, properties);
        internal void RequireUnmodifiedPreparedCaptureMaterialGroups(Material material)
        {
            if (PreparedCaptureMaterialGroups == null || !material) return;
            foreach (string group in PreparedCaptureMaterialGroups)
                if (!material.GetConstantBuffer(group).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Prepared capture cannot replace an authored Material bank override: " + group + ".");
        }
        internal bool UsesNativeUrpSceneColor => PreparedNamedCaptureSlot?.Owner.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
            || PreparedMonoCaptureSlot?.Supports(this) == true;
        internal PreviewMonoShaderContract ClonePreparedNamedCapture() => (PreviewMonoShaderContract)MemberwiseClone();
        internal PreparedNativeStaticSlot PreparedNativeStaticSlot;
        internal bool HasNativeStaticRole => ParticleRole?.Request.StaticMaterialSlot == true || PreparedNamedCaptureSlot != null || PreparedNativeStaticSlot != null || PreparedMonoCaptureSlot != null;
        internal bool HasCompleteNativeStaticArray => ParticleRole?.Request.IsCompleteStaticCaptureArray == true || PreparedNamedCaptureSlot != null || PreparedNativeStaticSlot != null || PreparedMonoCaptureSlot != null;
        internal int NativeStaticRoleSlot => PreparedMonoCaptureSlot?.Slot ?? PreparedNamedCaptureSlot?.Slot ?? PreparedNativeStaticSlot?.Slot ?? ParticleRole.Request.Slot;
        internal Renderer NativeStaticRoleRenderer => (Renderer)PreparedMonoCaptureSlot?.Renderer ?? PreparedNamedCaptureSlot?.PublishedRenderer ?? PreparedNativeStaticSlot?.Renderer ?? ParticleRoleRenderer;
        internal Shader NativeStaticRoleShader => PreparedMonoCaptureSlot?.MonoShader ?? PreparedNamedCaptureSlot?.Owner.PrivateShader ?? PreparedNativeStaticSlot?.SourceShader ?? ParticleRoleShader;
        internal IReadOnlyList<string> NativeStaticRoleTags => PreparedMonoCaptureSlot != null ? PreparedMonoCaptureSlot.Tags : PreparedNamedCaptureSlot != null ? PreparedNamedCaptureSlot.Tags : PreparedNativeStaticSlot != null ? PreparedNativeStaticSlot.Tags : ParticleRole?.Tags;
        internal IReadOnlyList<string> NativeStaticSourceLightModes => PreparedMonoCaptureSlot != null ? PreparedMonoCaptureSlot.SourceLightModes : PreparedNamedCaptureSlot != null ? PreparedNamedCaptureSlot.SourceLightModes : PreparedNativeStaticSlot != null ? PreparedNativeStaticSlot.SourceLightModes : ParticleRole?.SourceLightModes;
    }
}
