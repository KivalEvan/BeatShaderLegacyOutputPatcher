using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeReflectionProfile NativeReflection;

        /// <summary>Identifies a retained captured-reflection report eligible for exact source replay.</summary>
        /// <remarks>This is a dispatch hint only. It grants no source, native input or draw qualification.</remarks>
        public static bool HasCapturedReflectionPreviewReport(ShaderConversionReport report)
            => report != null && report.OriginalProgramCount == 24 && report.OutputProgramCount == 48
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "CapturedReflectionOriginalDraw");

        /// <summary>Reads a separate native-renderer reflection family, retaining every source selector and program.</summary>
        /// <param name="bytes">Immutable complete converted archive associated with <paramref name="report"/>.</param>
        /// <param name="report">Exact member/Shader conversion report.</param>
        /// <returns>A family requiring exact Material ownership and the native paired-camera companion route.</returns>
        /// <remarks>Replays the archived originals into byte-identical converted Shader data. This proves the intrinsic conversion
        /// relation, not external source history. Only a currently selected no-SH cohort is usable; SH/LPPV alternatives remain held.
        /// Resolve with the actual owning getter. Source materials/renderers are borrowed through registration drain; no reflection
        /// group, cube, probe weight or native matrix is manufactured. This does not qualify arbitrary gameplay or physical-headset delivery.</remarks>
        public static PreviewMaterialPassFamily ReadNativeReflectionMaterialFamily(byte[] bytes, ShaderConversionReport report)
            => ReadNativeReflectionMaterialFamily(bytes, report, null);

        internal static PreviewMaterialPassFamily ReadNativeReflectionMaterialFamily(byte[] bytes, ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (!HasCapturedReflectionPreviewReport(report)) throw new NotSupportedException("This report has no captured-reflection source relation.");
            var proof = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                CapturedReflectionPreviewProof.Read(tree, assets.file.Metadata.UnityVersion, assets.file.Header.Endianness));
            return ReadCameraCaptureFamily(bytes, report, snapshot).WithNativeReflection(proof);
        }

        // Called before capture removal. Skipping native texture properties is permitted
        // only after the complete archived-source replay, never by a resource name alone.
        internal static HashSet<string> NativeReflectionCaptureResources(AssetTypeValueField tree,
            ShaderConversionReport report, string version, bool bigEndian)
        {
            if (!HasCapturedReflectionPreviewReport(report)) return null;
            CapturedReflectionPreviewProof.Read(tree, version, bigEndian);
            return new HashSet<string>(new[] { "unity_SpecCube0", "unity_SpecCube1", "unity_ProbeVolumeSH" }, StringComparer.Ordinal);
        }
    }

    public sealed partial class PreviewMaterialArtifactSnapshot
    {
        /// <summary>Reads the source-replayed native reflection family from this immutable snapshot.</summary>
        public PreviewMaterialPassFamily ReadNativeReflectionMaterialFamily(ShaderConversionReport report)
            => PreviewMonoShaderContract.ReadNativeReflectionMaterialFamily(bytes, report, this);
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private CapturedReflectionPreviewProof nativeReflectionProof;
        /// <summary>True only for the explicit source-replayed native reflection family.</summary>
        public bool RequiresNativeReflectionOwner => nativeReflectionProof != null;

        internal PreviewMaterialPassFamily WithNativeReflection(CapturedReflectionPreviewProof proof)
        {
            if (proof == null || !cameraCapture || passes.Length != 1 || passes[0] != 1
                || nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.None)
                throw new NotSupportedException("Native reflection requires its sole converted capture continuation.");
            return new PreviewMaterialPassFamily(artifact.Bytes, Report, passes, features, unexposedInputs,
                cameraCapture: true, retainOriginalInstancingCapability: true, snapshot: artifact,
                keywordOverridability: keywordOverridability) { nativeReflectionProof = proof };
        }

        /// <summary>Resolves this family's unchanged effective selectors and exact serialized/native Material owner.</summary>
        /// <param name="source">Borrowed live Material, or the exact Material in <paramref name="colorCopy"/>.</param>
        /// <param name="ownerPathId">Original stored Material PathID in this report's member.</param>
        /// <param name="getter">Member-bound original Material getter, retained through registration drain.</param>
        /// <param name="colorCopy">Optional existing exact tint-copy witness.</param>
        /// <returns>One native reflection continuation with its original named capture.</returns>
        /// <remarks>Call on Unity's main thread. A selected SH/LPPV alternative rejects rather than disabling its keyword.</remarks>
        public PreviewMaterialPassSet ResolveNativeReflection(Material source, long ownerPathId,
            Func<long, Object> getter, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!RequiresNativeReflectionOwner || getter == null || !source || colorCopy != null && colorCopy.Material != source)
                throw new ArgumentException("Native reflection requires this family and its exact live Material/getter.");
            var original = colorCopy?.Original ?? source;
            if (getter(ownerPathId) != original || original.shader != source.shader)
                throw new System.IO.InvalidDataException("Native reflection Material getter does not resolve its original owner.");
            return Resolve(source, getter, colorCopy, ownerPathId);
        }
    }

    internal sealed class PreviewNativeReflectionProfile
    {
        private readonly CapturedReflectionPreviewProof proof;
        private readonly Material source, original;
        private readonly Func<long, Object> getter;
        private readonly long pathId;
        private readonly Shader shader;
        internal ShaderRuntimeRequirement[] Requirements { get; }
        internal PerObjectData NativePerObjectData { get; }
        internal PreviewNativeReflectionProfile(CapturedReflectionPreviewProof proof, PreviewMonoShaderContract contract,
            Material source, Material original, long pathId, Func<long, Object> getter)
        {
            this.proof = proof; this.source = source; this.original = original; this.pathId = pathId; this.getter = getter; shader = source.shader;
            if (contract.Capture == null || !contract.Capture.Named || contract.Capture.SourceCapturePass != 0
                || contract.Capture.SourceOrdinaryPass != 1 || contract.PassIndex != 0 || !contract.HasNonInstancedViewer
                || contract.TriangleGeometryStage || contract.Tessellation != null || !PreviewMonoBindings.NativeStaticPrefix(contract)
                || !string.Equals(contract.NativeLightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || contract.MaterialPassSelection == null || !contract.NativeMaterialOwner(source).HasValue
                || !contract.MaterialPassSelection.States.TryGetValue("LIGHTPROBE_SH", out bool probe) || probe
                || contract.Buffers.Any(buffer => !new[] { "$Globals", "UnityPerDraw", "UnityPerCamera", "UnityStereoViewBuffer", "UnityReflectionProbes" }.Contains(buffer.Name)))
                throw new NotSupportedException("Native reflection requires its observed no-SH static paired-eye capture cohort; SH/LPPV remains unfulfilled.");
            var views = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityStereoViewBuffer");
            var reflections = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityReflectionProbes");
            var fields = new[] { "unity_SpecCube0_BoxMax", "unity_SpecCube0_BoxMin", "unity_SpecCube0_ProbePosition", "unity_SpecCube0_HDR",
                "unity_SpecCube1_BoxMax", "unity_SpecCube1_BoxMin", "unity_SpecCube1_ProbePosition", "unity_SpecCube1_HDR" };
            if (views == null || views.Bytes != 1056 || views.Fields.Length != 2
                || !views.Fields.Any(field => field.Name == "unity_StereoMatrixVP" && field.Offset == 512 && field.Rows == 4 && field.Components == 4 && field.Count == 2 && field.ArraySize == 2 && field.Type == 0)
                || !views.Fields.Any(field => field.Name == "unity_StereoWorldSpaceCameraPos" && field.Offset == 1024 && field.Rows == 0 && field.Components == 3 && field.Count == 2 && field.ArraySize == 2 && field.Type == 0)
                || reflections == null || reflections.Bytes != 128 || reflections.Fields.Length != fields.Length
                || !fields.Select((name, index) => reflections.Fields.Count(field => field.Name == name && field.Offset == index * 16
                    && field.Rows == 0 && field.Components == 4 && field.Count == 1 && field.ArraySize == 0 && field.Type == 0) == 1).All(match => match)
                || contract.Textures.Length != 4 || !contract.Textures.All(texture => texture.Name == "_MainTex" && texture.Dimension == 2
                    || texture.Name == "_OcclusionMap" && texture.Dimension == 2
                    || (texture.Name == "unity_SpecCube0" || texture.Name == "unity_SpecCube1") && texture.Dimension == 4))
                throw new System.IO.InvalidDataException("Native reflection selected bank/resource layout differs from its replayed source.");
            var bank = contract.Report.RuntimeRequirements.First(requirement => requirement.Kind == "CapturedReflectionOriginalBuffer"
                && requirement.NativeBuffer?.SourceBufferName == "UnityReflectionProbes").NativeBuffer;
            if (bank.ByteSize != 128 || bank.Members.Count != fields.Length
                || !fields.Select((name, index) => bank.Members.Count(member => !member.IsMaterialProperty
                    && member.Parameter.Semantic == name && member.Parameter.ByteOffset == index * 16
                    && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0 && member.Parameter.ArrayCount == 0
                    && member.Parameter.NumericType == UnityShaderNumericType.Float32) == 1).All(match => match))
                throw new System.IO.InvalidDataException("Native reflection report omits or changes a consumed native bank field.");
            Requirements = new[] { new ShaderRuntimeRequirement(LegacyNativePerDrawServices.ReflectionBufferRequirement,
                "UnityReflectionProbes", "Actual companion RendererList owns the unchanged native group.", 0, 0, nativeBuffer: bank) }
                .Concat(contract.Report.RuntimeRequirements.Where(requirement => requirement.Kind == "CapturedReflectionOriginalTexture"
                    && (requirement.BindingName == "unity_SpecCube0" || requirement.BindingName == "unity_SpecCube1"))
                    .Select(requirement => new ShaderRuntimeRequirement(LegacyNativePerDrawServices.TextureRequirement, requirement.BindingName,
                        "Actual companion RendererList owns the original native Cube resource and sampler.", 0, 0, nativeTexture: requirement.NativeTexture))).ToArray();
            if (Requirements.Length != 3 || Requirements.Count(requirement => requirement.BindingName == "unity_SpecCube0") != 1
                || Requirements.Count(requirement => requirement.BindingName == "unity_SpecCube1") != 1)
                throw new System.IO.InvalidDataException("Native reflection has no complete typed buffer/two-cube contract.");
            NativePerObjectData = LegacyNativePerDrawServices.ResolvePerObjectData(Requirements);
            Validate(contract, null);
        }
        internal void Validate(PreviewMonoShaderContract contract, Material copy)
        {
            contract.MaterialPassSelection.Validate(source); contract.NativeMaterialColorCopy?.Validate();
            if (!source || !original || getter(pathId) != original || source.shader != shader || original.shader != shader
                || contract.NativeMaterialOwner(source) != pathId || copy && copy.shader != shader
                || source.renderQueue > 2500 || source.renderQueue < 0)
                throw new NotSupportedException("Native reflection lost its exact original Material, primary opaque pass or owner getter.");
            foreach (string name in new[] { "$Globals", "UnityPerDraw", "UnityPerCamera", "UnityStereoViewBuffer", "UnityReflectionProbes" })
                if (!source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                    || !original.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                    || copy && !copy.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Native reflection cannot replace a source/private constant-buffer override: " + name + ".");
            foreach (string name in new[] { "unity_SpecCube0", "unity_SpecCube1", "unity_ProbeVolumeSH" })
            {
                if (Enumerable.Range(0, shader.GetPropertyCount()).Any(index => shader.GetPropertyName(index) == name))
                    throw new NotSupportedException("Native reflection resource became a Material property: " + name + ".");
                if (source.HasProperty(name) && source.GetTexture(name) || original.HasProperty(name) && original.GetTexture(name)
                    || copy && copy.HasProperty(name) && copy.GetTexture(name))
                    throw new NotSupportedException("Native reflection cannot replace a Material probe-texture override: " + name + ".");
            }
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["ArchivedSourceReplay"] = true, ["ShaderSha256"] = proof.ShaderSha256,
            ["ReconstructedSourceSha256"] = proof.ReconstructedSourceSha256,
            ["OriginalProgramSha256"] = proof.OriginalProgramSha256, ["StereoProgramSha256"] = proof.StereoProgramSha256,
            ["SourceHistoryAuthenticityCertified"] = false, ["MaterialOwnerPathId"] = pathId,
            ["NativeBuffer"] = "UnityReflectionProbes/128", ["NativeResources"] = new[] { "unity_SpecCube0", "unity_SpecCube1" },
            ["AllProbeWeightsRetained"] = true, ["GeneralRuntimeAdmissionAllowed"] = false
        };
    }

    // One exact static slot, one owned cullable companion, and borrowed mesh/content.
    // It never writes the caller's renderer, material array, probe selection or native banks.
    internal sealed class PreviewNativeReflectionInputs
    {
        // Unity Renderer lightmap indices use these unsigned 16-bit sentinel values.
        // https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Renderer-lightmapIndex.html
        private const int UnassignedLightmapIndexUnsigned = 65535;
        private const int ZeroScaleLightmapIndex = 65534;

        private delegate void SetCameraMatrices(RasterCommandBuffer command, UniversalCameraData camera, bool inverse, bool flipped);
        private static readonly MethodInfo Setup = typeof(ScriptableRenderer).GetMethod("SetCameraMatrices",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null,
            new[] { typeof(RasterCommandBuffer), typeof(UniversalCameraData), typeof(bool), typeof(bool) }, null);
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly PropertyInfo UniversalXr = typeof(UniversalCameraData).GetProperty("xrUniversal", Instance);
        private static readonly PropertyInfo RecordingScope = UniversalXr?.PropertyType.GetProperty("isLateLatchEnabled", Instance);
        private static readonly PropertyInfo CanMark = UniversalXr?.PropertyType.GetProperty("canMarkLateLatch", Instance);
        private static readonly PropertyInfo Marked = UniversalXr?.PropertyType.GetProperty("hasMarkedLateLatch", Instance);
        private static readonly Lazy<XrAccess> Xr = new Lazy<XrAccess>(() => new XrAccess());
        private sealed class XrAccess
        {
            internal readonly Func<UniversalCameraData, object> ReadPass = PinnedUrpContract.BindPropertyGetter<UniversalCameraData, object>(UniversalXr);
            internal readonly Func<object, bool> IsRecording = PinnedUrpContract.BindPropertyGetter<object, bool>(RecordingScope);
            internal readonly Func<object, bool> CanMarkLateLatch = PinnedUrpContract.BindPropertyGetter<object, bool>(CanMark);
            internal readonly Func<object, bool> HasMarked = PinnedUrpContract.BindPropertyGetter<object, bool>(Marked);
        }
        private readonly SetCameraMatrices setup;
        private readonly XrAccess xrAccess;
        private readonly PreviewMonoShaderContract contract;
        private readonly MeshRenderer source;
        private readonly MeshFilter filter;
        private readonly Mesh mesh;
        private readonly Material material, copy;
        private readonly bool enabled, sourceInstancing, originalForceOff;
        private readonly int layer;
        private readonly uint originalRenderingLayerMask;
        private readonly uint ownedRenderingLayerMask;
        private readonly ReflectionProbeUsage reflectionUsage;
        private readonly LightProbeUsage lightUsage;
        private readonly Transform anchor;
        private readonly GameObject volume;
        private PreviewCurrentUrpForwardTransform forwardTransform;
        private PreparedRegistrationValidation preparedValidationState;
        private bool RequiresStructuralValidation => preparedValidationState == null || preparedValidationState.RequiresStructuralValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation state)
        { preparedValidationState = state; forwardTransform?.SetPreparedValidationState(state); }
        private GameObject companion;
        private Renderer renderer;
        private Camera cameraContext;
        private bool contextSuppressed;
        private readonly PreparedCurrentRendererSlot publishedSlot;
        private int PhysicalSlot => publishedSlot?.Slot ?? 0;
        private MeshFilter companionFilter;
        private readonly List<Component> ownedHelperComponents = new List<Component>(3);
        private int preparedFrame = -1, preparedCamera, queuedFrame = -1;
        private bool retired, recordingScope, matrixPropertiesMarked;
        private int nativeSetups, nativeListsQueued, observationFrame = -1;
        private float nextObservation;
        private IReadOnlyDictionary<string, object> before, after;
        internal Renderer Renderer => renderer;
        internal MeshRenderer SourceRenderer => source;
        internal Camera CameraContext => cameraContext;
        internal bool IsRetired => retired;
        internal bool IsReleased => publishedSlot != null ? retired && publishedSlot.Owner.IsRetired
            : !companion && !renderer && (forwardTransform == null || forwardTransform.IsReleased);

        internal PreviewNativeReflectionInputs(PreviewMonoShaderContract contract, Material material, Material copy,
            MeshRenderer source, int slot)
        {
            this.contract = contract; this.material = material; this.copy = copy; this.source = source;
            cameraContext = contract.CurrentUrpForward?.MonoCameraRole?.Camera;
            if (contract.CurrentUrpForward?.MonoCameraRole != null && !cameraContext)
                throw new NotSupportedException("A mono current-forward helper requires its exact bound camera context.");
            contextSuppressed = !ReferenceEquals(cameraContext, null);
            filter = source ? source.GetComponent<MeshFilter>() : null; mesh = filter ? filter.sharedMesh : null;
            if ((contract.NativeReflection == null && contract.CurrentUrpForward == null) || !source || slot != 0 || source.sharedMaterials.Length != 1
                || source.sharedMaterials[0] != material || !mesh || mesh.subMeshCount != 1 || source.HasPropertyBlock()
                || source.lightmapIndex >= 0 && source.lightmapIndex != ZeroScaleLightmapIndex && source.lightmapIndex != UnassignedLightmapIndexUnsigned)
                throw new NotSupportedException("Native reflection requires one complete original static slot/submesh without unobservable native-bank/property-block or baked-lightmap overrides.");
            originalRenderingLayerMask = source.renderingLayerMask;
            ownedRenderingLayerMask = contract.CurrentUrpForward?.RenderingLayerMask ?? PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask;
            if ((originalRenderingLayerMask & ownedRenderingLayerMask) != 0 && contract.CurrentUrpForward?.SharedService != true)
                throw new NotSupportedException("Native reflection requires the existing consumer-owned rendering-layer reservation.");
            enabled = source.enabled; originalForceOff = contract.CurrentUrpForward == null && source.forceRenderingOff; layer = source.gameObject.layer; sourceInstancing = material.enableInstancing;
            reflectionUsage = source.reflectionProbeUsage; lightUsage = source.lightProbeUsage;
            anchor = source.probeAnchor; volume = source.lightProbeProxyVolumeOverride;
            PinnedUrpContract.Validate();
            if (Setup == null || Setup.ReturnType != typeof(void) || Setup.DeclaringType != typeof(ScriptableRenderer)
                || (contract.CurrentUrpForward?.MonoCameraRole == null
                    && (RecordingScope?.PropertyType != typeof(bool) || CanMark?.PropertyType != typeof(bool) || Marked?.PropertyType != typeof(bool))))
                throw new NotSupportedException("Pinned URP native raster camera setup is unavailable.");
            setup = (SetCameraMatrices)Delegate.CreateDelegate(typeof(SetCameraMatrices), Setup);
            if (contract.CurrentUrpForward?.MonoCameraRole == null) xrAccess = Xr.Value;
            try
            {
                if (contract.CurrentUrpForward != null)
                {
                    forwardTransform = new PreviewCurrentUrpForwardTransform(source.transform, contract.CurrentUrpForward.SharedService
                        ? contract.CurrentUrpForward.RequireSharedOwnedRoot() : null);
                    companion = forwardTransform.Leaf; companion.layer = layer;
                }
                else
                {
                    companion = new GameObject("Owned native reflection companion") { hideFlags = HideFlags.HideAndDontSave, layer = layer };
                    companion.SetActive(false); companion.transform.SetParent(source.transform, false);
                }
                companionFilter = companion.AddComponent<MeshFilter>(); companionFilter.sharedMesh = mesh;
                renderer = companion.AddComponent<MeshRenderer>(); renderer.sharedMaterials = new[] { copy };
                renderer.reflectionProbeUsage = reflectionUsage; renderer.lightProbeUsage = lightUsage;
                renderer.probeAnchor = anchor; renderer.lightProbeProxyVolumeOverride = volume;
                renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = source.receiveShadows;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                renderer.allowOcclusionWhenDynamic = source.allowOcclusionWhenDynamic;
                renderer.sortingLayerID = source.sortingLayerID; renderer.sortingOrder = source.sortingOrder;
                renderer.renderingLayerMask = originalRenderingLayerMask | ownedRenderingLayerMask;
                renderer.localBounds = source.localBounds;
                bool inactiveSharedSource = contract.CurrentUrpForward?.SharedService == true && !source.gameObject.activeInHierarchy;
                renderer.forceRenderingOff = originalForceOff || contextSuppressed || inactiveSharedSource; renderer.enabled = enabled;
                companion.SetActive(true); forwardTransform?.Activate();
                if (inactiveSharedSource) ValidateOwnedState(true);
                else Validate();
                if (contract.CurrentUrpForward?.SharedService == true)
                    contract.CurrentUrpForward.RequireSharedSourceScope().BindCurrentForwardCompanion(this);
            }
            catch { Retire(); throw; }
        }
        internal PreviewNativeReflectionInputs(PreviewMonoShaderContract contract, Material material, Material copy,
            PreparedCurrentRendererSlot slot)
        {
            this.contract = contract; this.material = material; this.copy = copy;
            publishedSlot = slot ?? throw new ArgumentNullException(nameof(slot));
            renderer = slot.Renderer; mesh = slot.Owner.Mesh;
            if (contract.PublishedCurrentRendererSlot != slot
                || (slot.Owner.PublishesOpaque ? contract.CurrentUrpForward?.UsesUnshadowedCurrentInputs != true
                    : contract.CurrentUrpForward?.UsesTransparentStock != true)
                || slot.Source != material || slot.Copy != copy)
                throw new NotSupportedException("Native current inputs require their exact published slot.");
            PinnedUrpContract.Validate();
            if (Setup == null || Setup.ReturnType != typeof(void) || Setup.DeclaringType != typeof(ScriptableRenderer)
                || RecordingScope?.PropertyType != typeof(bool) || CanMark?.PropertyType != typeof(bool) || Marked?.PropertyType != typeof(bool))
                throw new NotSupportedException("Pinned URP native raster camera setup is unavailable.");
            setup = (SetCameraMatrices)Delegate.CreateDelegate(typeof(SetCameraMatrices), Setup);
            xrAccess = Xr.Value;
            Validate();
        }
        internal bool SourceActive => publishedSlot != null
            ? publishedSlot.Renderer && publishedSlot.Renderer.enabled && publishedSlot.Renderer.gameObject.activeInHierarchy
            : source && source.enabled && source.gameObject.activeInHierarchy;
        internal void SetCameraContext(Camera camera)
        {
            if (retired || !renderer) throw new ObjectDisposedException(nameof(PreviewNativeReflectionInputs));
            if (!camera) throw new ArgumentNullException(nameof(camera));
            if (publishedSlot?.Owner.IsSkinned == true)
                throw new NotSupportedException("Camera-local isolation requires an owned static helper, not a published original skinned slot.");
            if (!ReferenceEquals(cameraContext, null))
            {
                if (cameraContext != camera)
                    throw new NotSupportedException("A live native camera helper cannot be retargeted; retire and drain its context first.");
                return;
            }
            if (contract.CurrentUrpForward?.MonoCameraRole != null && contract.CurrentUrpForward.MonoCameraRole.Camera != camera)
                throw new NotSupportedException("A mono helper must retain its exact typed camera binding.");
            if (publishedSlot != null)
            {
                cameraContext = camera;
                return;
            }
            if (contract.CurrentUrpForward?.SharedService == true)
                contract.CurrentUrpForward.RequireSharedSourceScope().ValidateCurrentForwardCompanionCamera(this, camera);
            cameraContext = camera;
            contextSuppressed = true;
            renderer.forceRenderingOff = true;
        }
        internal void PrepareBeforeCull() => PrepareBeforeCull(null);
        internal void SuppressPreparedCamera()
        {
            if (retired) return;
            if (publishedSlot != null)
            {
                if (!publishedSlot.Owner.IsSkinned) publishedSlot.Owner.MaintainSuppression(true);
                return;
            }
            contextSuppressed = true;
            if (renderer) renderer.forceRenderingOff = true;
        }
        internal void PrepareBeforeCull(Camera actualCamera)
        {
            if (publishedSlot != null)
            {
                if (!publishedSlot.Owner.IsSkinned)
                {
                    if (!actualCamera) { publishedSlot.Owner.PrepareStaticCamera(false); return; }
                    if (actualCamera != cameraContext || !SourceActive) return;
                }
                Validate(); return;
            }
            if (retired || !renderer)
                throw new NotSupportedException("The native camera helper was destroyed or retired before culling; retire the affected registration.");
            if (!ReferenceEquals(cameraContext, null))
            {
                contextSuppressed = !cameraContext || !actualCamera || cameraContext != actualCamera;
                renderer.forceRenderingOff = originalForceOff || contextSuppressed
                    || (contract.CurrentUrpForward?.SharedService == true && !SourceActive);
            }
            if (RequiresStructuralValidation) forwardTransform?.ValidateSourceBoundary();
            if (contract.CurrentUrpForward?.SharedService == true && !SourceActive)
            {
                renderer.forceRenderingOff = true;
                return;
            }
            forwardTransform?.Synchronize();
            if (contract.CurrentUrpForward?.SharedService == true)
            {
                renderer.enabled = source && source.enabled;
                renderer.forceRenderingOff = originalForceOff || contextSuppressed || !SourceActive;
                if (!SourceActive) return;
            }
            Validate();
        }
        internal void Validate()
        {
            if (!RequiresStructuralValidation)
            {
                if (retired || !renderer || !copy) throw new ObjectDisposedException(nameof(PreviewNativeReflectionInputs));
                return;
            }
            if (publishedSlot != null)
            {
                if (retired || renderer != publishedSlot.Renderer) throw new NotSupportedException("The original skinned native input owner was retired or replaced.");
                publishedSlot.ValidateBinding();
                LegacyNativePerDrawServices.ValidateRenderer(renderer, PhysicalSlot, contract.CurrentUrpForward.Requirements);
                return;
            }
            forwardTransform?.Validate();
            ValidateOwnedState(false);
            LegacyNativePerDrawServices.ValidateRenderer(renderer, 0, contract.NativeReflection?.Requirements ?? contract.CurrentUrpForward.Requirements);
        }
        internal void ValidateOwnedCompanionMembership(OwnedRootShaderScope scope)
        {
            if (!RequiresStructuralValidation) return;
            if (contract.CurrentUrpForward?.SharedService != true
                || !ReferenceEquals(contract.CurrentUrpForward.RequireSharedSourceScope(), scope))
                throw new NotSupportedException("The inherited camera helper lost its exact shared source scope.");
            if (retired)
            {
                if (renderer && renderer.enabled || companion && companion.activeSelf)
                    throw new NotSupportedException("A retired inherited camera helper became drawable before deferred destruction.");
                if (companion)
                {
                    if (!source || companion.transform.parent != source.transform
                        || !companion.transform.localPosition.Equals(Vector3.zero) || !companion.transform.localRotation.Equals(Quaternion.identity)
                        || !companion.transform.localScale.Equals(Vector3.one))
                        throw new NotSupportedException("A retired inherited camera helper left its exact source parent or identity-local transform.");
                    companion.GetComponents(ownedHelperComponents);
                    if (ownedHelperComponents.Count != 3 || !ownedHelperComponents.Contains(companion.transform)
                        || !ownedHelperComponents.Contains(renderer) || !ownedHelperComponents.Contains(companionFilter)
                        || companion.transform.childCount != 0)
                        throw new NotSupportedException("A retired inherited camera helper changed its exact component or child ownership.");
                }
                return;
            }
            forwardTransform.ValidateSourceBoundary();
            forwardTransform.ValidateInheritedLeaf();
            companion.GetComponents(ownedHelperComponents);
            if (ownedHelperComponents.Count != 3 || !ownedHelperComponents.Contains(companion.transform)
                || !ownedHelperComponents.Contains(renderer) || !ownedHelperComponents.Contains(companionFilter)
                || companion.transform.childCount != 0)
                throw new NotSupportedException("The exact inherited camera helper acquired another component or child owner.");
            ValidateOwnedState(true);
        }
        private void ValidateOwnedState(bool permitSuppressed)
        {
            contract.NativeReflection?.Validate(contract, copy); contract.CurrentUrpForward?.Validate(contract, copy);
            if (retired || !source || !filter || filter.sharedMesh != mesh || !mesh || mesh.subMeshCount != 1
                || source.sharedMaterials.Length != 1 || source.sharedMaterials[0] != material || source.enabled != enabled
                || source.gameObject.layer != layer || material.enableInstancing != sourceInstancing || source.HasPropertyBlock()
                || source.reflectionProbeUsage != reflectionUsage || source.lightProbeUsage != lightUsage
                || source.probeAnchor != anchor || source.lightProbeProxyVolumeOverride != volume
                || !companion || !renderer || !companion.activeSelf || companion.layer != layer
                || forwardTransform == null && (companion.transform.parent != source.transform
                    || !companion.transform.localPosition.Equals(Vector3.zero) || !companion.transform.localRotation.Equals(Quaternion.identity)
                    || !companion.transform.localScale.Equals(Vector3.one))
                || !renderer.localToWorldMatrix.Equals(source.localToWorldMatrix)
                || !companionFilter || renderer.GetComponent<MeshFilter>() != companionFilter || companionFilter.sharedMesh != mesh
                || renderer.sharedMaterials.Length != 1 || renderer.sharedMaterials[0] != copy
                || renderer.enabled != enabled || (renderer.forceRenderingOff != (originalForceOff || contextSuppressed)
                    && !(permitSuppressed && renderer.forceRenderingOff)) || renderer.HasPropertyBlock()
                || !renderer.localBounds.Equals(source.localBounds) || !renderer.bounds.Equals(source.bounds)
                || renderer.motionVectorGenerationMode != MotionVectorGenerationMode.ForceNoMotion || renderer.allowOcclusionWhenDynamic != source.allowOcclusionWhenDynamic
                || source.renderingLayerMask != originalRenderingLayerMask
                || renderer.renderingLayerMask != (originalRenderingLayerMask | ownedRenderingLayerMask)
                || renderer.reflectionProbeUsage != reflectionUsage || renderer.lightProbeUsage != lightUsage
                || renderer.probeAnchor != anchor || renderer.lightProbeProxyVolumeOverride != volume
                || renderer.shadowCastingMode != ShadowCastingMode.Off || renderer.receiveShadows != source.receiveShadows
                || renderer.sortingLayerID != source.sortingLayerID || renderer.sortingOrder != source.sortingOrder)
                throw new NotSupportedException("Native reflection companion/source geometry, Material, probe settings or ownership changed; unregister and drain before replacement.");
            // The native tag is observed, not inferred from a rendering-layer reservation.
            // Stock URP color/depth/normal/motion lists do not select this legacy camera tag.
            if (copy.shader.passCount != 1 || copy.shader.GetPassCountInSubshader(0) != 1
                || !string.Equals(copy.shader.FindPassTagValue(0, new ShaderTagId("LightMode")).name,
                    contract.CurrentUrpForward == null ? "ForwardBase" : contract.LightMode, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Native reflection companion must expose only the exact legacy ForwardBase camera pass; stock/unidentified tags remain held.");
        }
        internal void Upload(UniversalCameraData camera)
        {
            ValidateCamera(camera);
            if (RequiresStructuralValidation && (before == null || Time.unscaledTime >= nextObservation))
            {
                before = LegacyRendererProbeEvidence.Capture(renderer, PhysicalSlot, camera.camera);
                observationFrame = Time.frameCount; nextObservation = Time.unscaledTime + 1f;
            }
            preparedFrame = Time.frameCount; preparedCamera = camera.camera.GetInstanceID();
        }
        internal void PrepareRaster(RasterCommandBuffer command, UniversalCameraData camera, bool flipped, bool prepareCamera)
        {
            ValidateCamera(camera);
            if (preparedFrame != Time.frameCount || preparedCamera != camera.camera.GetInstanceID())
                throw new NotSupportedException("Native reflection lost its same-frame exact camera preparation.");
            if (contract.CurrentUrpForward?.MonoCameraRole != null)
            {
                if (prepareCamera) { setup(command, camera, true, flipped); nativeSetups++; }
                recordingScope = false; matrixPropertiesMarked = false;
                if (RequiresStructuralValidation && observationFrame == Time.frameCount)
                    after = LegacyRendererProbeEvidence.Capture(renderer, PhysicalSlot, camera.camera);
                return;
            }
            // The genuine pinned call pushes UnityStereoViewBuffer and marks the native late-latch properties.
            // There is no private CPU stereo bank or extra XR Begin/End scope.
            object xr = xrAccess.ReadPass(camera);
            if (xr == null) throw new NotSupportedException("Native reflection lost its exact current URP XR pass.");
            if (prepareCamera) { setup(command, camera, true, flipped); nativeSetups++; }
            if (!ReferenceEquals(xr, xrAccess.ReadPass(camera)))
                throw new NotSupportedException("Native reflection XR pass changed during camera setup.");
            recordingScope = xrAccess.IsRecording(xr); matrixPropertiesMarked = xrAccess.HasMarked(xr);
            if (recordingScope && (!xrAccess.CanMarkLateLatch(xr) || !matrixPropertiesMarked))
                throw new NotSupportedException("The native reflection raster scope did not retain genuine URP matrix-property marks.");
            if (RequiresStructuralValidation && observationFrame == Time.frameCount) after = LegacyRendererProbeEvidence.Capture(renderer, PhysicalSlot, camera.camera);
        }
        private void ValidateCamera(UniversalCameraData camera)
        {
            Validate();
            if (RequiresStructuralValidation) PinnedUrpContract.Validate();
            if (!ReferenceEquals(cameraContext, null)
                && (!cameraContext || camera == null || camera.camera != cameraContext))
                throw new NotSupportedException("Native reflection lost its exact camera context.");
            var monoRole = contract.CurrentUrpForward?.MonoCameraRole;
            if (monoRole != null)
            {
                if (!cameraContext || monoRole.Camera != cameraContext || camera == null || !camera.camera
                    || camera.renderType != CameraRenderType.Base || camera.xr.enabled
                    || camera.cameraTargetDescriptor.dimension != TextureDimension.Tex2D || camera.cameraTargetDescriptor.volumeDepth != 1
                    || camera.camera.allowDynamicResolution || !camera.isDefaultViewport)
                    throw new NotSupportedException("A mono current-forward helper requires its exact actual non-XR full-viewport Base Tex2D camera.");
                if (RequiresStructuralValidation) PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
                return;
            }
            if (camera == null || !camera.camera || !camera.camera.stereoEnabled || camera.renderType != CameraRenderType.Base
                || !camera.xr.enabled || !camera.xr.singlePassEnabled || camera.xr.viewCount != 2 || camera.xr.supportsFoveatedRendering
                || SystemInfo.supportsMultiview || camera.camera.allowDynamicResolution || !camera.isDefaultViewport)
                throw new NotSupportedException("Native reflection requires the actual uniform full-viewport paired camera.");
            if (RequiresStructuralValidation) PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
        }
        internal void Queued() { queuedFrame = Time.frameCount; nativeListsQueued++; }
        internal void Retire()
        {
            if (retired) return; retired = true;
            if (publishedSlot != null) return;
            if (renderer) renderer.enabled = false;
            if (forwardTransform != null) forwardTransform.Retire(); else if (companion) Object.Destroy(companion);
        }
        internal bool TryRelease()
        {
            if (!retired || Time.frameCount <= queuedFrame || !IsReleased) return false;
            before = after = null; renderer = null; companion = null; return true;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["SourceRendererId"] = publishedSlot != null ? (publishedSlot.Renderer ? publishedSlot.Renderer.GetInstanceID() : 0) : source ? source.GetInstanceID() : 0,
            ["PublishedOriginalSkinnedSlot"] = publishedSlot?.Owner.IsSkinned == true ? publishedSlot.Slot : (int?)null,
            ["PublishedOriginalStaticSlot"] = publishedSlot?.Owner.IsSkinned == false ? publishedSlot.Slot : (int?)null,
            ["OriginalGeometryAndDeformationRetained"] = publishedSlot != null, ["CompanionRendererId"] = publishedSlot == null && renderer ? renderer.GetInstanceID() : 0,
            ["PhysicalNativeRendererId"] = renderer ? renderer.GetInstanceID() : 0,
            ["CameraContextId"] = cameraContext ? cameraContext.GetInstanceID() : 0, ["CameraContextSuppressed"] = contextSuppressed,
            ["CameraExecutionMode"] = contract.CurrentUrpForward?.MonoCameraRole != null ? "ActualMonoCamera" : "NativePairedCamera",
            ["TransformDelivery"] = publishedSlot != null ? publishedSlot.Owner.IsSkinned ? "OriginalLiveSkinnedRenderer" : "OriginalLiveMeshRenderer" : contract.CurrentUrpForward?.SharedService == true ? "ExactNativeSourceIdentityChild"
                : contract.CurrentUrpForward != null ? "OutsideHierarchyLocalMirror" : "SourceIdentityChild",
            ["SharedOwnedCompanionReceipt"] = publishedSlot == null && contract.CurrentUrpForward?.SharedService == true,
            ["MeshId"] = mesh ? mesh.GetInstanceID() : 0, ["Profile"] = contract.NativeReflection?.Diagnostics() ?? contract.CurrentUrpForward.Diagnostics(),
            ["BeforeRasterCpuObservation"] = before, ["AtRasterCpuObservation"] = after,
            ["PreparedFrame"] = preparedFrame, ["QueuedFrame"] = queuedFrame, ["NativeCameraSetupsRecorded"] = nativeSetups,
            ["UrpRecordingScope"] = recordingScope, ["UrpMatrixPropertiesMarked"] = matrixPropertiesMarked,
            ["NativeRendererListCommandsQueued"] = nativeListsQueued,
            ["PerObjectDataRequested"] = contract.NativeReflection != null || contract.CurrentUrpForward.RequiresReflectionInputs ? "ReflectionProbes" : "None",
            ["AdapterGraphicsBuffersAllocated"] = 0, ["NativeBankOverridesAssigned"] = false, ["ProbeTexturesAssignedByAdapter"] = false,
            ["NativeProducer"] = contract.NativeReflection != null || contract.CurrentUrpForward.RequiresReflectionInputs
                ? "Actual culling/RendererList PerObjectData.ReflectionProbes; no CPU bank or cube replacement"
                : "Actual companion RendererList camera/object setup; selected source has no reflection input",
            ["ExactGpuBufferOrResourceViewCaptured"] = false, ["PhysicalHeadsetLateLatchVerified"] = false,
            ["SourceRendererMutated"] = publishedSlot != null, ["MutationOwned"] = publishedSlot != null ? "Reversible Material publication" : null, ["CompanionRole"] = publishedSlot != null ? "Original live renderer camera role"
                : "Camera only; owned shadow casting disabled and no source shadow/motion role admitted"
        };
    }
}
