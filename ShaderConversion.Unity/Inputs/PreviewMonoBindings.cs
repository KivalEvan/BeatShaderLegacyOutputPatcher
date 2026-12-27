using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Each renderer/material pair has separate buffers: another object's transform can never overwrite this draw's data.
    internal sealed partial class PreviewMonoBindings
    {
        private sealed class Buffer
        {
            internal PreviewMonoShaderContract.Buffer Contract;
            internal GraphicsBuffer Gpu;
            internal Vector4[] Words;
            internal bool PreparedCurrentSh;
            internal GraphicsBufferHandle PreparedShHandle;
            internal bool PreparedCurrentIndirectSpecular;
            internal GraphicsBufferHandle PreparedIndirectSpecularHandle;
            internal bool PreparedCurrentCamera;
            internal GraphicsBufferHandle PreparedCameraHandle;
        }
        private readonly PreviewMonoShaderContract contract;
        private readonly Material source;
        private readonly Shader shader;
        private readonly bool nativeTrailSourceInstancing;
        private readonly ParticleSystemRenderer originalPlayerTrailRenderer;
        private readonly bool originalPlayerTrailGpuInstancing;
        private PreviewNativeShaderPropertyLookup nativeProperties;
        private readonly int[] nativeSubshaderPassCounts;
        private readonly PreviewNativePassProjection nativePassProjection;
        private readonly bool legacyNativeParticleArrayDepth, legacyStaticArrayDepth, staticCameraDepth;
        private readonly bool currentMonoLineArrayDepth;
        private readonly bool retainedParticleCaptureInstancing;
        private readonly bool retainPairedParticleGlobals;
        internal bool UsesPairedParticleNativeMaterialBank => retainPairedParticleGlobals;
        private readonly int pairedDepthSizeId;
        private readonly int fogStartId, fogEndId, staticLightColorId;
        private readonly bool currentScreenHeightRequired;
        private bool nativeAuthoredRetained;
        private bool namedCaptureColorRetained;
        private NativeCameraSelection nativeCameraSelection;
        private readonly bool diagnosticInputs, nativeParticleDraw, nativeSkinnedDraw, nativeMeshParticleDraw, nativeParticleCameraPassDraw, nativeRendererCaptureDraw, nativeMaterialGlobalsProbe, nativeTrailOnlyDraw, nativeBillboardBodyTrailDraw, nativeBillboard160Draw, nativeStaticRendererDraw, objectInverseRequired;
        private readonly PreparedNativeAuthoredSkinnedSlot nativeAuthoredSkinnedSlot;
        private readonly PreparedMonoCaptureSlot preparedMonoCaptureSlot;
        private bool HasPreparedMonoCaptureSourceCapability => preparedMonoCaptureSlot != null
            && ReferenceEquals(contract.PreparedMonoCaptureSlot, preparedMonoCaptureSlot) && preparedMonoCaptureSlot.Supports(contract);
        internal bool HasPreparedNativeAuthoredSkinnedSlot => nativeAuthoredSkinnedSlot != null;
        internal INativeMeshInputReceipt NativeAuthoredSkinnedInputReceipt => nativeAuthoredSkinnedSlot;
        private readonly PreviewNativeSpriteInputs nativeSpriteInputs;
        private readonly bool nativeSpriteMaterialGlobals;
        private readonly PreviewNativeLineInputs nativeLineInputs;
        private readonly PreviewNativeTrailInputs nativeTrailInputs;
        private PreviewMonoShaderRegistration.OriginalSpsCameraBodyInputs originalSpsCameraBodyInputs;
        private readonly PreviewOriginalSpsNativeRoleInputs originalSpsNativeRoleInputs;
        private PreviewCurrentSceneShInputs currentSceneShInputs;
        private readonly Buffer disabledVolume;
        private PreviewCurrentUrpIndirectSpecularInputs currentIndirectSpecularInputs;
        // Only the primary scene cube and its HDR decode word are read. The private
        // material owns the binding. Unity continues to own and update the texture.
        internal sealed class StaticSceneCube
        {
            internal static readonly int Cube = Shader.PropertyToID(OriginalSpiStaticCameraRoleProof.SceneCubeAlias);
            private readonly List<ReflectionProbeBlendInfo> nearby = new List<ReflectionProbeBlendInfo>(2);
            private readonly MeshRenderer owner;
            private readonly int slot;
            private Texture texture;
            private ReflectionProbe probe;
            private Camera camera;
            private int frame = -1;
            internal Vector4 Decode { get; private set; }

            internal StaticSceneCube(MeshRenderer owner, int slot)
            {
                if (!owner || slot < 0)
                    throw new NotSupportedException("Scene reflection requires an owned static slot.");
                this.owner = owner;
                this.slot = slot;
            }

            private Texture Select(Camera target, out ReflectionProbe selected, out Vector4 decode)
            {
                selected = null;
                nearby.Clear();
                if (owner.reflectionProbeUsage == ReflectionProbeUsage.BlendProbes)
                {
                    owner.GetClosestReflectionProbes(nearby);
                    if (nearby.Count != 0)
                    {
                        selected = nearby[0].probe;
                        if (nearby.Count != 1 || !selected || !selected.isActiveAndEnabled || nearby[0].weight != 1f)
                            throw new NotSupportedException("Scene reflection requires a single full-weight probe or the scene default.");
                    }
                }
                else if (owner.reflectionProbeUsage != ReflectionProbeUsage.Off)
                    throw new NotSupportedException("This reflection usage requires a separate selection rule.");
                Texture value = selected ? selected.texture : ReflectionProbe.defaultTexture;
                decode = selected ? selected.textureHDRDecodeValues : ReflectionProbe.defaultTextureHDRDecodeValues;
                if (!target || !value || value.dimension != TextureDimension.Cube || value.width < 1 || value.width != value.height
                    || value.mipmapCount < 1 || value == target.targetTexture
                    || !(value is Cubemap cube && !cube.streamingMipmaps
                        || value is RenderTexture rt && rt.IsCreated() && rt.antiAliasing == 1 && target.cameraType != CameraType.Reflection))
                    throw new NotSupportedException("Scene reflection requires a ready cube independent of the drawing camera.");
                for (int i = 0; i < 4; i++)
                    if (float.IsNaN(decode[i]) || float.IsInfinity(decode[i]))
                        throw new NotSupportedException("Scene reflection has nonfinite HDR decode values.");
                return value;
            }

            internal void Upload(Renderer renderer, int materialSlot, Camera target, Material copy)
            {
                frame = -1;
                if (!owner || renderer != owner || materialSlot != slot)
                    throw new NotSupportedException("Scene reflection lost its original static slot.");
                texture = Select(target, out probe, out var decode);
                Decode = decode;
                copy.SetTexture(Cube, texture);
                camera = target;
                frame = Time.frameCount;
            }

            internal void Validate(Renderer renderer, int materialSlot, Camera target, Material copy)
            {
                if (frame != Time.frameCount || renderer != owner || materialSlot != slot || target != camera
                    || !texture || copy.GetTexture(Cube) != texture || Select(target, out var selected, out var decode) != texture
                    || selected != probe || !decode.Equals(Decode))
                    throw new NotSupportedException("Scene reflection changed after binding and before submission.");
            }
        }

        private StaticSceneCube staticSceneCube;
        private PreviewCurrentSceneReflectionInputs currentSceneReflectionInputs;
        internal PreviewNativeReflectionInputs NativeReflectionInputs { get; private set; }
        internal PreviewCurrentUrpForwardInputs CurrentForwardInputs { get; private set; }
        internal PreviewPreparedMonoCameraInputs MonoCameraInputs { get; private set; }
        internal PreparedMonoRendererListReceipt MonoRendererList { get; private set; }
        internal PreparedMonoDirectDrawReceipt MonoDirectDraw { get; private set; }
        internal void AdmitPreparedMonoDirectDraw(PreviewMonoShaderRegistration.RendererState state, int slot, PreviewNativeStaticMeshInputs nativeInputs)
        {
            if (MonoDirectDraw != null || MonoCameraInputs != null || !nativeStaticRendererDraw
                || contract.NativeAuthoredCamera?.MonoCameraRole == null)
                throw new NotSupportedException("A native mono direct draw must be admitted once through its exact binding.");
            var role = contract.NativeAuthoredCamera.MonoCameraRole;
            MonoDirectDraw = new PreparedMonoDirectDrawReceipt(contract, state, slot, source, Copy, nativeInputs);
            MonoCameraInputs = new PreviewPreparedMonoCameraInputs(role.Artifact, role.Camera, Copy, role.MonoShader, null, MonoDirectDraw);
        }
        internal void AdmitPreparedMonoCaptureDraw()
        {
            if (MonoDirectDraw != null || MonoCameraInputs != null || !nativeStaticRendererDraw || !nativeRendererCaptureDraw
                || !HasPreparedMonoCaptureSourceCapability)
                throw new NotSupportedException("A retained-MONO capture draw needs its exact separately admitted static slot.");
            var role = preparedMonoCaptureSlot.Role;
            MonoDirectDraw = new PreparedMonoDirectDrawReceipt(contract, preparedMonoCaptureSlot, source, Copy);
            MonoCameraInputs = new PreviewPreparedMonoCameraInputs(role.Artifact, role.Camera, Copy, role.MonoShader, null, MonoDirectDraw);
        }
        private RenderTexture currentScreenTarget;
        private Camera currentScreenCamera;
        private Vector4 currentScreenParams;
        private int currentScreenFrame = -1;
        private PreviewStaticPropertyInputs staticPropertyInputs;
        private readonly SkinnedMeshRenderer nativeVariantSkinnedRenderer;
        private readonly Mesh nativeVariantSkinnedMesh;
        private readonly int nativeVariantSkinnedSlot, nativeVariantSkinnedSubmeshCount;
        private readonly List<Material> nativeVariantSkinnedMaterials;
        private readonly MeshRenderer nativeVariantStaticRenderer;
        private readonly MeshFilter nativeVariantStaticFilter;
        private readonly Mesh nativeVariantStaticMesh;
        private readonly int nativeVariantStaticSlot, nativeVariantStaticSubmeshCount;
        private readonly Material[] nativeVariantStaticMaterials;
        private readonly List<Material> currentNativeVariantStaticMaterials;
        private readonly List<Buffer> buffers = new List<Buffer>();
        private readonly Matrix4x4[] uploadViews = new Matrix4x4[2];
        private readonly Matrix4x4[] uploadProjections = new Matrix4x4[2];
        private readonly List<Vector4> nativeMaterialArrayWords = new List<Vector4>();
        private readonly Dictionary<string, Texture> controlledTextures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> nativeShaderTextureDefaults = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> diagnosticFields = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<PreviewMonoShaderContract.TextureInput> inactiveLightmapTextures = new List<PreviewMonoShaderContract.TextureInput>();
        private readonly List<PreviewMonoShaderContract.TextureInput> inactiveShadowTextures = new List<PreviewMonoShaderContract.TextureInput>();
        private readonly List<PreviewMonoShaderContract.Buffer> inactiveInstanceBuffers = new List<PreviewMonoShaderContract.Buffer>();
        private readonly Dictionary<string, string> materialInputSources = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> borrowedGlobalTextureIds = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> borrowedGlobalTextures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly Dictionary<PreviewMonoShaderContract.Field, Vector4> uploadedGlobalValues = new Dictionary<PreviewMonoShaderContract.Field, Vector4>();
        private readonly Dictionary<PreviewMonoShaderContract.Field, Vector4[]> uploadedGlobalArrays = new Dictionary<PreviewMonoShaderContract.Field, Vector4[]>();
        private readonly Dictionary<PreviewMonoShaderContract.Field, Matrix4x4> uploadedGlobalMatrices = new Dictionary<PreviewMonoShaderContract.Field, Matrix4x4>();
        private readonly Dictionary<string, Vector4> texelSizeValues = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture> texelSizeTextures = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private readonly Dictionary<string, PreviewMonoShaderContract.TextureInput> nativeTexelSizeDefaults = new Dictionary<string, PreviewMonoShaderContract.TextureInput>(StringComparer.Ordinal);
        private readonly Dictionary<string, Vector4> nativeTexelSizeValues = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        private readonly Dictionary<string, Vector4> nativeTexelSizeRegistrationWords = new Dictionary<string, Vector4>(StringComparer.Ordinal);
        private readonly Dictionary<string, NativeTextureTexelSizeInput> nativeTextureTexelSizes = new Dictionary<string, NativeTextureTexelSizeInput>(StringComparer.Ordinal);
        // Selector-only player/Sprite families retain their strict input providers;
        // attaching a current Material cohort grants no generic global substitution.
        private bool MaterialProfile => MaterialInputProfile && contract.Capture == null;
        private bool MaterialInputProfile => !RequiresStructuralValidation ? preparedMaterialInputProfile
            : contract.NativeReflection == null && contract.CurrentUrpForward == null && contract.MaterialPassSelection != null && !contract.UsesOriginalSpiNativeGlobals && (!contract.AssociatedCameraFeatureSelection || contract.CurrentBloomFog || contract.NamedGlobalCameraInputs != null) && !contract.Original2021DiagnosticView && !contract.NativeSpriteFeatures && !contract.UsesNativeAuthoredMaterialGroups;
        private readonly bool nativeStaticInstancingCapability, nativeStaticSourceInstancing, nativeParticleMaterialGroups;
        private readonly bool preparedCaptureOrdinaryDispatch;
        private readonly ParticleSystemRenderer nativeMixedGroupRenderer;
        private bool retired, released;
        private Vector4 mainLightColor, mainLightPosition;
        private float? lastObjectDeterminant;
        private bool lastObjectFinite, objectMatrixObserved, lastObjectInverseFromRenderer;
        private int lastCurrentDepthFrame = -1;
        private int lastCurrentDepthCameraId;
        private MaterialPropertyBlock currentDepthProperties;
        private readonly bool consumesCaptureTexture;
        private readonly string captureTexelSizeName;
        private Vector4 captureTexelSize, currentDepthTexelSize;
        private int currentDepthTexelCameraId;
        private int captureBindCount;
        private int lastCaptureUploadFrame = -1, lastCaptureBindFrame = -1, lastCaptureTextureId, lastCaptureCameraId;
        internal bool RequiresCurrentSpsDepth
        {
            get
            {
                if (RequiresCurrentCameraArrayDepth) return true;
                if (!contract.OriginalSpsView && contract.Capture == null) return false;
                foreach (var input in contract.Textures)
                    if (input.Name == "_CameraDepthTexture") return true;
                return false;
            }
        }
        internal bool RequiresCurrentCameraArrayDepth => contract.RequiresCurrentCameraArrayDepth;
        internal bool HasCaptureArrayDepth { get; }
        internal MaterialPropertyBlock SubmissionProperties => currentDepthProperties;
        internal bool NativeStaticRendererDraw => nativeStaticRendererDraw;
        internal int EffectiveNativeQueue => contract.UsesNativeUrpSceneColor ? Math.Max(source.renderQueue, RenderQueueRange.transparent.lowerBound) : source.renderQueue;
        internal bool RequiresCurrentScreenHeight => currentScreenHeightRequired;
        internal Material Copy { get; private set; }
        internal int LastQueuedFrame { get; private set; } = -1;
        internal int UploadCount { get; private set; }
        internal bool LastUploadWasTwoEye { get; private set; }
        internal bool IsReleased => released;
        internal Material Source => source;
        internal PreviewMonoShaderContract Contract => contract;
        internal int NativePassIndex => !RequiresStructuralValidation && contract.NativeAuthoredCamera?.ManualPrimarySelection != null
            && contract.NativeAuthoredMaterialOwnerFamily?.HasEquivalentCameraSurfaceSelectors == true
                ? nativePassProjection.PreparedPassIndex : nativePassProjection.SubmissionPassIndex(RequiresStructuralValidation);

        internal PreviewMonoBindings(Material source, PreviewMonoShaderContract contract, bool diagnosticInputs, Action<PreviewMonoBindings> acquired, bool nativeParticleDraw = false, bool nativeSkinnedDraw = false, bool nativeMeshParticleDraw = false, bool nativeMaterialGlobalsProbe = false, bool nativeTrailOnlyDraw = false, bool nativeBillboard160Draw = false, bool nativeParticleCameraPassDraw = false, PreviewNativeSpriteInputs nativeSpriteInputs = null, PreviewNativeLineInputs nativeLineInputs = null, bool nativeRendererCaptureDraw = false, MeshRenderer staticPropertyRenderer = null, int staticPropertySlot = -1, bool nativeStaticRendererDraw = false, ParticleSystemRenderer originalPlayerTrailRenderer = null, bool nativeBillboardBodyTrailDraw = false, PreviewNativeTrailInputs nativeTrailInputs = null, ParticleSystemRenderer nativeMixedGroupRenderer = null, SkinnedMeshRenderer nativeVariantSkinnedRenderer = null, int nativeVariantSkinnedSlot = -1, PreviewMonoShaderRegistration.OriginalSpsCameraBodyInputs originalSpsCameraBodyInputs = null, int nativeMixedGroupSlot = -1, MeshRenderer nativeVariantStaticRenderer = null, int nativeVariantStaticSlot = -1, PreparedNativeAuthoredSkinnedSlot nativeAuthoredSkinnedSlot = null, StaticSceneCube sceneCube = null)
        {
            if (contract.NamedGlobalTextureProperty?.IsOptionalAudio == true
                && contract.OptionalAudioPolicy != OptionalAudioTexturePolicy.InactiveAudioLinkFallback)
                throw new NotSupportedException("The private optional AudioLink property requires explicit compatible input policy before registration.");
            vertexCameraRenderer = contract.VertexCamera == null ? null : staticPropertyRenderer; vertexCameraSlot = staticPropertySlot;
            namedGlobalRenderer = contract.NamedGlobalCameraInputs == null ? null : staticPropertyRenderer; namedGlobalSlot = staticPropertySlot;
            if (contract.NamedGlobalCameraInputs != null)
            {
                namedGlobalTextureAssignments = new HashSet<string>(StringComparer.Ordinal);
            }
            if (contract.HasLegacyFogEndpoints)
            {
                fogStartId = Shader.PropertyToID("unity_FogStart");
                fogEndId = Shader.PropertyToID("unity_FogEnd");
            }
            if (contract.UsesStaticMainLightColor) staticLightColorId = Shader.PropertyToID("_LightColor0");
            this.source = source; shader = source.shader; this.contract = contract; this.diagnosticInputs = diagnosticInputs; this.nativeParticleDraw = nativeParticleDraw; this.nativeSkinnedDraw = nativeSkinnedDraw; this.nativeMeshParticleDraw = nativeMeshParticleDraw; this.nativeParticleCameraPassDraw = nativeParticleCameraPassDraw; this.nativeMaterialGlobalsProbe = nativeMaterialGlobalsProbe; this.nativeTrailOnlyDraw = nativeTrailOnlyDraw; this.nativeBillboardBodyTrailDraw = nativeBillboardBodyTrailDraw; this.nativeBillboard160Draw = nativeBillboard160Draw;
            staticCameraDepth = contract.HasStaticCameraDepth;
            if (staticCameraDepth && (!nativeStaticRendererDraw || !diagnosticInputs || contract.NativeAuthoredCamera == null
                || contract.NativeAuthoredCamera.MonoCameraRole != null || source.renderQueue <= 2500))
                throw new NotSupportedException("Stereo camera depth requires a prepared transparent native static draw.");
            // The binding owns one prepared layout. Only the texture object and
            // texel size vary across submissions, not the declared inputs.
            if (contract.Capture != null)
                captureTexelSizeName = contract.Capture.TextureName + "_TexelSize";
            foreach (var input in contract.Textures)
            {
                if (input.CurrentCaptureArrayDepth != null) HasCaptureArrayDepth = true;
                if (contract.Capture != null && input.Name == contract.Capture.TextureName)
                    consumesCaptureTexture = true;
            }
            preparedMonoCaptureSlot = contract.PreparedMonoCaptureSlot;
            if (preparedMonoCaptureSlot != null)
            {
                if (!diagnosticInputs || !nativeStaticRendererDraw || !nativeRendererCaptureDraw
                    || preparedMonoCaptureSlot.Source != source || !HasPreparedMonoCaptureSourceCapability)
                    throw new NotSupportedException("Retained-MONO capture bindings require their exact complete static source slot.");
                preparedMonoCaptureSlot.ValidateSource();
            }
            this.nativeAuthoredSkinnedSlot = nativeAuthoredSkinnedSlot;
            if (nativeAuthoredSkinnedSlot != null)
            {
                if (!diagnosticInputs || !nativeSkinnedDraw || nativeParticleDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeRendererCaptureDraw || nativeMaterialGlobalsProbe || nativeStaticRendererDraw || staticPropertyRenderer != null || staticPropertySlot >= 0
                    || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null
                    || nativeVariantSkinnedRenderer != null || nativeVariantSkinnedSlot >= 0 || nativeVariantStaticRenderer != null || nativeVariantStaticSlot >= 0)
                    throw new NotSupportedException("Prepared native-authored skinned groups require their exact separate DrawRenderer slot authority.");
                nativeAuthoredSkinnedSlot.ValidateSource(source, contract);
            }
            if (contract.ParticleRole != null && (!(nativeParticleCameraPassDraw || nativeStaticRendererDraw) || !diagnosticInputs
                || source.enableInstancing && !(contract.HasNativeMixedParticleInstancingCapability || contract.HasNativeParticleRolePairInstancingCapability)
                || !contract.ParticleRoleRenderer || !contract.ParticleRoleShader))
                throw new NotSupportedException("Private native particle roles require their exact diagnostic owner and non-instanced source Material cohort.");
            if (contract.LegacyVertexCameraSelection != null && (!diagnosticInputs
                || nativeParticleDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeRendererCaptureDraw
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeMaterialGlobalsProbe
                || nativeStaticRendererDraw || !nativeSkinnedDraw && (!staticPropertyRenderer || staticPropertySlot < 0)))
                throw new NotSupportedException("Legacy Vertex selection requires the existing exact nonlightmapped static/skinned renderer route.");
            if (originalSpsCameraBodyInputs != null && (!diagnosticInputs || !nativeParticleCameraPassDraw
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeRendererCaptureDraw
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeMaterialGlobalsProbe
                || nativeStaticRendererDraw || staticPropertyRenderer != null || staticPropertySlot >= 0
                || nativeTrailOnlyDraw || nativeBillboard160Draw || nativeBillboardBodyTrailDraw
                || originalPlayerTrailRenderer || nativeMixedGroupRenderer || nativeVariantSkinnedRenderer || nativeVariantSkinnedSlot >= 0))
                throw new NotSupportedException("Original-SPS particle groups require their exact diagnostic native camera-body owner.");
            this.originalSpsCameraBodyInputs = originalSpsCameraBodyInputs;
            originalSpsCameraBodyInputs?.Validate(source, contract);
            if (diagnosticInputs && nativeParticleCameraPassDraw && contract.ParticleRole != null)
                originalSpsNativeRoleInputs = PreviewOriginalSpsNativeRoleInputs.TryCreate(source, contract);
            this.nativeMixedGroupRenderer = nativeMixedGroupRenderer; this.nativeMixedGroupSlot = nativeMixedGroupSlot;
            if ((contract.NativeMixedMaterialGroupsDiagnostic && !contract.NativeStaticMixedMaterialGroupsDiagnostic) != (bool)nativeMixedGroupRenderer)
                throw new NotSupportedException("Diagnostic mixed native groups require their exact unchanged particle renderer witness.");
            currentScreenHeightRequired = contract.HasTessellationCurrentScreenHeight;
            nativeTrailSourceInstancing = source.enableInstancing; this.nativeStaticRendererDraw = nativeStaticRendererDraw;
            this.originalPlayerTrailRenderer = originalPlayerTrailRenderer;
            if (contract.HasSelectedOriginal2021NativeTrailCapability != (bool)originalPlayerTrailRenderer)
                throw new NotSupportedException("Selected Original-2021 native trails require their exact actual emitter witness.");
            originalPlayerTrailGpuInstancing = originalPlayerTrailRenderer && originalPlayerTrailRenderer.enableGPUInstancing;
            nativeParticleMaterialGroups = diagnosticInputs && (nativeParticleDraw && nativeTrailOnlyDraw
                && (contract.HasNativeParticleAuthoredMaterialGroups
                    && contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                    || contract.HasNativeForwardBaseParticleAuthoredMaterialGroups || contract.HasNativeMixedParticleMaterialGroups)
                || nativeParticleCameraPassDraw && contract.HasNativeMixedCameraParticleMaterialGroups);
            nativeSpriteMaterialGlobals = nativeSpriteInputs?.RetainsScalarNativeGlobals == true;
            if (contract.NativeRendererPropertyBlocks != (nativeStaticRendererDraw || nativeParticleMaterialGroups || nativeSpriteMaterialGlobals || nativeAuthoredSkinnedSlot != null) || nativeStaticRendererDraw && (!diagnosticInputs
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeMaterialGlobalsProbe || staticPropertyRenderer != null
                || !CanUseNativeStaticRendererLayout(contract)))
                throw new NotSupportedException("Native renderer property blocks require their exact static, particle, sprite or separately prepared native-authored skinned group delivery.");
            if (contract.PreparedNamedCaptureSlot?.RetainedPublication is PreparedRetainedSkinnedCapturePublication skinnedCapture)
            {
                if (!nativeStaticRendererDraw || !nativeRendererCaptureDraw || nativeSkinnedDraw
                    || !CanUsePreparedCaptureSkinnedSourceLayout(contract))
                    throw new NotSupportedException("Skinned capture groups require their exact retained array publication and native object-bank inheritance.");
                skinnedCapture.ValidateSource(contract);
            }
            nativeStaticSourceInstancing = source.enableInstancing;
            nativeStaticInstancingCapability = diagnosticInputs && staticPropertyRenderer && staticPropertySlot >= 0
                && !nativeParticleDraw && !nativeSkinnedDraw && !nativeMeshParticleDraw && !nativeParticleCameraPassDraw
                && !nativeRendererCaptureDraw && nativeSpriteInputs == null && nativeLineInputs == null && nativeTrailInputs == null && !nativeMaterialGlobalsProbe
                && contract.HasNonInstancedStaticCapability;
            this.nativeSpriteInputs = nativeSpriteInputs;
            if (contract.NativeSpriteFeatures && nativeSpriteInputs == null)
                throw new NotSupportedException("Native Sprite feature selection requires its actual SpriteRenderer input owner.");
            this.nativeLineInputs = nativeLineInputs; this.nativeTrailInputs = nativeTrailInputs;
            this.nativeRendererCaptureDraw = nativeRendererCaptureDraw;
            preparedCaptureOrdinaryDispatch = contract.PreparedCaptureOrdinaryDispatch != null;
            if (preparedCaptureOrdinaryDispatch && (!diagnosticInputs || !nativeStaticRendererDraw || !nativeRendererCaptureDraw
                || !contract.PreparedCaptureOrdinaryDispatch.SupportsBinding(contract)))
                throw new NotSupportedException("Prepared ordinary capture dispatch requires its exact qualified private publication.");
            contract.PreparedCaptureOrdinaryDispatch?.Validate(contract);
            if (nativeRendererCaptureDraw && (!diagnosticInputs || contract.Capture == null || nativeParticleDraw || nativeMeshParticleDraw
                || nativeParticleCameraPassDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeMaterialGlobalsProbe))
                throw new NotSupportedException("Native renderer capture requires its separate complete native draw and owned capture binding.");
            if (PreviewMonoShaderContract.HasSelectedUnqualifiedMonoDepth(contract) && !contract.HasCurrentSpiMonoDepthInputs)
                throw new NotSupportedException("The selected MONO feature cohort needs original array-depth/camera inputs; no qualified native delivery is supplied.");
            bool privateTrailRoute = nativeTrailOnlyDraw && contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                && contract.IsSoleUntaggedPrimaryPass && PreviewNativeParticleProfiles.TrailOnly(contract);
            bool privateBillboardRoute = nativeBillboardBodyTrailDraw
                && contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                && contract.NativeBillboardBodyTrailFamily && contract.HasNonInstancedNativeBillboardBodyTrailCapability
                && PreviewNativeParticleProfiles.BillboardBodyTrail(contract);
            bool billboardPairRoute = nativeBillboardBodyTrailDraw && diagnosticInputs && nativeParticleDraw
                && (privateBillboardRoute || contract.HasNativeBillboardBodyTrailCompanionProfile);
            if (contract.NativeScheduling != null && (!diagnosticInputs || !nativeParticleDraw
                || !(privateTrailRoute ^ privateBillboardRoute) || shader != contract.NativeSchedulingSourceShader))
                throw new NotSupportedException("Private native scheduling requires its exact receipt-associated trail-only or Billboard body-and-trail input route.");
            bool skinnedVariantOwner = nativeSkinnedDraw && nativeVariantSkinnedRenderer && nativeVariantSkinnedSlot >= 0
                && staticPropertyRenderer == null && staticPropertySlot < 0 && !nativeStaticRendererDraw
                && CanUseNativeSkinnedVariantLayout(contract);
            if ((!ReferenceEquals(nativeVariantSkinnedRenderer, null) || nativeVariantSkinnedSlot >= 0) && !skinnedVariantOwner)
                throw new NotSupportedException("A skinned equivalent-variant owner requires its exact noncapture diagnostic slot and canonical native per-draw layout.");
            bool staticVariantOwner = nativeStaticRendererDraw && nativeVariantStaticRenderer && nativeVariantStaticSlot >= 0
                && staticPropertyRenderer == null && staticPropertySlot < 0 && !nativeSkinnedDraw
                && CanUseNativeStaticVariantLayout(contract);
            if ((!ReferenceEquals(nativeVariantStaticRenderer, null) || nativeVariantStaticSlot >= 0) && !staticVariantOwner)
                throw new NotSupportedException("An authored equivalent-variant owner requires its exact native static slot and complete source family.");
            if (contract.NativeVariantSelection != null && (!diagnosticInputs
                || !(staticPropertyRenderer && staticPropertySlot >= 0 && !nativeSkinnedDraw || skinnedVariantOwner || staticVariantOwner)
                || nativeParticleDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || nativeRendererCaptureDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null
                || nativeMaterialGlobalsProbe || shader != contract.NativeVariantSourceShader))
                throw new NotSupportedException("Native equivalent-variant selection requires its exact diagnostic static or prefix-qualified skinned slot and original Material owner.");
            if (contract.UsesControlledPairedAttachments && (!diagnosticInputs || staticPropertyRenderer == null || staticPropertySlot < 0
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                || nativeRendererCaptureDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null
                || nativeStaticRendererDraw || nativeMaterialGlobalsProbe
                || contract.SharedViewport0 != null && shader != contract.SharedViewport0SourceShader
                || contract.PairedGeometry != null && shader != contract.PairedGeometryShader
                || contract.SourceControlGeometry != null && shader != contract.SourceControlGeometryShader
                || contract.UsesTessellationGeometry && shader != contract.TessellationGeometryShader))
                throw new NotSupportedException("Shared viewport0 requires the owned controlled static DrawMesh slot and unchanged source Material.");
            if (contract.OriginalSpiCamera != null) originalSpiCameraMesh = new OriginalSpiCameraMesh(staticPropertyRenderer, source, staticPropertySlot);
            InitializeDirectionalAdditive(staticPropertyRenderer, staticPropertySlot);
            this.nativeVariantSkinnedRenderer = nativeVariantSkinnedRenderer;
            this.nativeVariantSkinnedSlot = nativeVariantSkinnedSlot;
            nativeVariantSkinnedMesh = nativeVariantSkinnedRenderer ? nativeVariantSkinnedRenderer.sharedMesh : null;
            nativeVariantSkinnedSubmeshCount = nativeVariantSkinnedMesh ? nativeVariantSkinnedMesh.subMeshCount : 0;
            nativeVariantSkinnedMaterials = nativeVariantSkinnedRenderer ? new List<Material>() : null;
            ValidateNativeSkinnedVariantSource();
            this.nativeVariantStaticRenderer = nativeVariantStaticRenderer;
            this.nativeVariantStaticSlot = nativeVariantStaticSlot;
            nativeVariantStaticFilter = nativeVariantStaticRenderer ? nativeVariantStaticRenderer.GetComponent<MeshFilter>() : null;
            nativeVariantStaticMesh = nativeVariantStaticFilter ? nativeVariantStaticFilter.sharedMesh : null;
            nativeVariantStaticSubmeshCount = nativeVariantStaticMesh ? nativeVariantStaticMesh.subMeshCount : 0;
            nativeVariantStaticMaterials = nativeVariantStaticRenderer ? nativeVariantStaticRenderer.sharedMaterials : null;
            currentNativeVariantStaticMaterials = nativeVariantStaticRenderer ? new List<Material>() : null;
            ValidateNativeStaticVariantSource();
            if (nativeBillboardBodyTrailDraw && !billboardPairRoute)
                throw new NotSupportedException("Billboard body-and-trail delivery requires its complete pair owner and a receipt-associated or qualified ForwardBase slot.");
            // Native particle geometry alone does not require an emitter inverse; the selected field contract does.
            objectInverseRequired = contract.NativeReflection == null && contract.CurrentUrpForward == null && contract.Buffers.Any(buffer => !buffer.DeferredOriginalInstancing && !((nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeStaticRendererDraw) && buffer.Name == "UnityPerDraw")
                && buffer.Fields.Any(field => field.Name == "unity_WorldToObject" || contract.Capture != null && field.Name == "unity_WorldTransformParams"));
            if (contract.Capture != null && (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw && !nativeRendererCaptureDraw || nativeMeshParticleDraw || MaterialProfile))
                throw new NotSupportedException("Current camera capture requires an owned static-mesh or complete native-renderer capture binding.");
            bool nativeTrailProfile = nativeTrailOnlyDraw && PreviewNativeParticleProfiles.TrailOnly(contract);
            bool legacyArrayDepth = diagnosticInputs && contract.LegacyParticleArrayDepth && contract.LegacyParticleArrayDepthUnexposed;
            if (contract.CurrentMonoLineDepth != null && (!diagnosticInputs || nativeLineInputs == null
                || !contract.CurrentMonoLineDepth.Owns(contract)))
                throw new NotSupportedException("Current MONO line-depth ownership requires its exact native LineRenderer binding.");
            currentMonoLineArrayDepth = legacyArrayDepth && nativeLineInputs != null && contract.CurrentMonoLineDepth?.Owns(contract) == true;
            legacyNativeParticleArrayDepth = legacyArrayDepth
                && (nativeParticleDraw && (nativeTrailProfile || privateBillboardRoute) || nativeParticleCameraPassDraw && PreviewNativeParticleProfiles.CameraPass(contract));
            if (contract.NativeDepthProperty != null && (!(currentMonoLineArrayDepth || legacyNativeParticleArrayDepth
                && (nativeTrailProfile || nativeParticleCameraPassDraw && PreviewNativeParticleProfiles.CameraPass(contract)))
                || shader != contract.NativeDepthPropertySourceShader))
                throw new NotSupportedException("Hidden current-depth exposure requires its exact existing diagnostic native particle route; other renderer paths retain their original declaration policy.");
            // Only this owner/slot path supplies every object buffer and submits its own depth property block to DrawMesh.
            legacyStaticArrayDepth = legacyArrayDepth && staticPropertyRenderer != null && staticPropertySlot >= 0 && contract.NativeScheduling == null
                && !(nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeRendererCaptureDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeMaterialGlobalsProbe);
            if (contract.LegacyParticleArrayDepth && !legacyNativeParticleArrayDepth && !legacyStaticArrayDepth && !currentMonoLineArrayDepth)
                throw new NotSupportedException("Legacy array depth requires its proved native particle route or fully controlled MeshRenderer slot; other renderer delivery remains unqualified.");
            if ((legacyNativeParticleArrayDepth || legacyStaticArrayDepth || currentMonoLineArrayDepth) && !contract.NativeMaterialOwner(source).HasValue)
                throw new NotSupportedException("Legacy array depth requires its exact stored/native source Material owner; matching Shader identity is insufficient.");
            if (contract.Original2021DiagnosticView && (!diagnosticInputs || nativeParticleDraw && !nativeTrailProfile || nativeMeshParticleDraw))
                throw new NotSupportedException("Original-2021 preview requires explicit diagnostic camera/mesh inputs; original native particle/source producers remain unavailable.");
            bool originalSpiParticleCapture = nativeParticleCameraPassDraw && contract.HasOriginalSpiPairedCaptureDepth
                && contract.NativeVertexInputInheritance?.Matches(contract) == true && contract.MaterialPassSelection != null;
            retainedParticleCaptureInstancing = originalSpiParticleCapture && contract.RetainsOriginalInstancingCapability
                && contract.MaterialPassSelection.RetainsSourceInstancingCapability;
            const string depthSize = OriginalSpiCaptureCameraAliasProof.DepthTexelSize;
            if (originalSpiParticleCapture && contract.PairedCaptureNativeMaterialProperties != null && source.HasProperty(depthSize))
            {
                int index = PropertyIndex(depthSize);
                if (shader.GetPropertyType(index) != ShaderPropertyType.Vector
                    || shader.GetPropertyFlags(index) != ShaderPropertyFlags.HideInInspector)
                    throw new NotSupportedException("The paired particle native Material bank requires its exact private depth texel-size Vector declaration.");
                foreach (var property in contract.PairedCaptureNativeMaterialProperties)
                {
                    int nativeIndex = PropertyIndex(property.Key);
                    if ((int)shader.GetPropertyType(nativeIndex) != property.Value
                        || (shader.GetPropertyFlags(nativeIndex) & ShaderPropertyFlags.PerRendererData) != 0)
                        throw new NotSupportedException("The paired particle native Material property changed type or ownership: " + property.Key + ".");
                }
                pairedDepthSizeId = Shader.PropertyToID(depthSize);
                retainPairedParticleGlobals = true;
            }
            if (RequiresCurrentCameraArrayDepth && !legacyNativeParticleArrayDepth && !currentMonoLineArrayDepth && !originalSpiParticleCapture
                && (nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeRendererCaptureDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null))
                throw new NotSupportedException("Current camera array depth requires its qualified static-mesh property-block or exact legacy native-particle delivery; other native renderer delivery remains unqualified.");
            if (HasCaptureArrayDepth && (!diagnosticInputs || contract.Capture == null
                || !originalSpiParticleCapture && (staticPropertyRenderer == null || staticPropertySlot < 0)
                || !contract.NativeMaterialOwner(source).HasValue))
                throw new NotSupportedException("Capture array depth requires its exact stored/native Material owner and controlled static-mesh slot.");
            if (MaterialProfile && (!diagnosticInputs || nativeParticleDraw && !PreviewNativeStarNestParticles.HasLayout(contract) && !nativeTrailProfile && !billboardPairRoute))
                throw new NotSupportedException("Material camera-pass profiles require explicit camera/mesh diagnostics; native particles remain single-pass.");
            if (nativeStaticRendererDraw) ValidateNativeStaticRendererSource();
            if (nativeSkinnedDraw)
            {
                if (!diagnosticInputs || nativeParticleDraw) throw new NotSupportedException("Native skinned per-draw prefix delivery requires its separate diagnostic opt-in and direct DrawRenderer route.");
                if (nativeAuthoredSkinnedSlot == null) ValidateNativeSkinnedLayout(contract);
                if (contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name)))
                    throw new NotSupportedException("Native skinned prefix fields cannot replace authored material properties.");
            }
            if (nativeTrailOnlyDraw && (!diagnosticInputs || !nativeParticleDraw || nativeMeshParticleDraw || nativeSkinnedDraw || MaterialProfile && !PreviewNativeStarNestParticles.HasLayout(contract) && !nativeTrailProfile))
                throw new NotSupportedException("Trail-only delivery requires its explicit FPFC native particle route and single-pass contract.");
            if (nativeBillboard160Draw && (!diagnosticInputs || !nativeParticleDraw
                || nativeMeshParticleDraw || nativeSkinnedDraw || MaterialProfile || nativeTrailOnlyDraw))
                throw new NotSupportedException("The matrix-prefix160 billboard route requires its separate diagnostic admission.");
            if (nativeParticleDraw && !PreviewNativeStarNestParticles.HasLayout(contract)) ValidateNativeParticleLayout(contract, nativeTrailOnlyDraw || billboardPairRoute, nativeBillboard160Draw);
            if (nativeMeshParticleDraw)
            {
                if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || !MaterialProfile || !contract.OriginalSpsView || RequiresCurrentSpsDepth)
                    throw new NotSupportedException("Native mesh-particle probe requires exact single-view material camera passes without a per-draw depth block.");
                ValidateNativeMeshParticleLayout(contract);
                if (contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name)))
                    throw new NotSupportedException("Native mesh-particle prefix fields cannot replace authored material properties.");
            }
            if (nativeParticleCameraPassDraw)
            {
                if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw
                    || !PreviewNativeParticleProfiles.CameraPass(contract))
                    throw new NotSupportedException("Native particle camera passes require their exact non-instanced current-camera and native per-draw contract.");
                if (contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name)))
                    throw new NotSupportedException("Native particle camera-pass prefix fields cannot replace authored material properties.");
            }
            if (nativeSpriteInputs != null)
            {
                if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeMaterialGlobalsProbe || !PreviewNativeSpriteInputs.HasLayout(contract))
                    throw new NotSupportedException("Native Sprite preview requires its distinct current native renderer-input contract.");
                nativeSpriteInputs.Validate();
            }
            if (nativeLineInputs != null)
            {
                if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeMaterialGlobalsProbe || nativeSpriteInputs != null || nativeTrailInputs != null || !PreviewNativeLineInputs.HasLayout(contract))
                    throw new NotSupportedException("Native line preview requires its distinct native renderer-input contract.");
                nativeLineInputs.Validate();
            }
            if (nativeTrailInputs != null)
            {
                if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeMaterialGlobalsProbe || nativeSpriteInputs != null || nativeLineInputs != null || nativeRendererCaptureDraw
                    || nativeStaticRendererDraw || staticPropertyRenderer != null || !PreviewNativeTrailInputs.HasLayout(contract))
                    throw new NotSupportedException("Native TrailRenderer preview requires its separate inherited-geometry input owner and exact no-depth contract.");
                nativeTrailInputs.Validate();
            }
            if (nativeMaterialGlobalsProbe && (!diagnosticInputs || nativeParticleDraw || nativeMeshParticleDraw || nativeSkinnedDraw || !CanUseNativeMaterialGlobalsProbe(source, contract)))
                throw new NotSupportedException("Native material-$Globals probe requires the exact Cherry shade base0 Material profile with its unchanged null _MainTex assignment.");
            if (contract.NativeMaterialGlobalsDiagnostic) ValidateNativeMaterialGlobals();
            ValidateVertexCameraInputs();
            ValidateNamedGlobalCameraInputs(phase: "constructor-preflight");
            nativeSubshaderPassCounts = Enumerable.Range(0, shader.subshaderCount).Select(shader.GetPassCountInSubshader).ToArray(); acquired(this);
            try
            {
                var nativeCameraOwner = contract.NativeAuthoredCamera ?? contract.PreparedNativeStaticSlot?.SourceProfile;
                if (nativeCameraOwner != null)
                {
                    nativeCameraOwner.Retain(); nativeAuthoredRetained = true;
                }
                if (contract.PreparedNamedCaptureColorCopy != null)
                {
                    contract.PreparedNamedCaptureColorCopy.Retain(); namedCaptureColorRetained = true;
                }
                nativePassProjection = PreviewMonoShaderRuntime.PrepareNativeLayout(shader, contract);
                RecordNamedGlobalMutation("Material-copy-create", null, false);
                Copy = new Material(source) { name = source.name + " (controlled MONO preview)", hideFlags = HideFlags.HideAndDontSave };
                if (contract.NativeAuthoredCamera != null)
                {
                    Copy.shader = contract.NativeAuthoredCamera.SubmissionShader;
                    nativeCameraSelection = contract.NativeAuthoredCamera.CreateSelection(Copy);
                    nativeCameraSelection?.Initialize();
                }
                if (contract.CurrentUrpForward != null) { Copy.shader = contract.CurrentUrpForward.PrivateShader; contract.CurrentUrpForward.InitializePrivateCopy(contract, Copy); }
                contract.PublishedCurrentRendererSlot?.BindCopy(Copy);
                nativeAuthoredSkinnedSlot?.BindCopy(Copy);
                RecordNamedGlobalMutation("Material-copy-create", null, true);
                if (contract.NativeScheduling != null) Copy.shader = contract.NativeSchedulingShader;
                if (contract.NativeVariantSelection != null) Copy.shader = contract.NativeVariantShader;
                if (contract.NativeDepthProperty != null) Copy.shader = contract.NativeDepthPropertyShader;
                if (contract.SharedViewport0 != null) Copy.shader = contract.SharedViewport0Shader;
                if (contract.VertexBloomProperty != null) Copy.shader = contract.VertexBloomPropertyShader;
                if (contract.NamedGlobalTextureProperty != null) Copy.shader = contract.NamedGlobalTexturePropertyShader;
                if (contract.ParticleRole != null) Copy.shader = contract.ParticleRoleShader;
                if (contract.PreparedNamedCaptureSlot != null) Copy.shader = contract.NativeStaticRoleShader;
                if (preparedMonoCaptureSlot != null) Copy.shader = preparedMonoCaptureSlot.MonoShader;
                if (contract.RequiresOptionalNativeGlobalTextureOwners) optionalAudioMaterialProperty = Copy.HasProperty("_AudioTexture");
                if (contract.UsesNativeUrpSceneColor) Copy.renderQueue = EffectiveNativeQueue;
                nativePassProjection.InitializeIdentity(Copy);
                if (contract.UsesStaticSceneCube)
                {
                    if (!nativeStaticRendererDraw || !diagnosticInputs || contract.NativeAuthoredCamera == null
                        || contract.NativeAuthoredCamera.MonoCameraRole != null)
                        throw new NotSupportedException("Scene reflection requires a prepared native static draw.");
                    if (sceneCube == null || !Copy.HasProperty(StaticSceneCube.Cube))
                        throw new NotSupportedException("Scene reflection requires a private cube property.");
                    staticSceneCube = sceneCube;
                }
                if (contract.CurrentSceneReflection != null)
                {
                    if (!diagnosticInputs || !staticPropertyRenderer || staticPropertySlot < 0 || nativeStaticRendererDraw
                        || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                        || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeRendererCaptureDraw)
                        throw new NotSupportedException("Current-scene reflection requires the owned controlled static DrawMesh slot.");
                    currentSceneReflectionInputs = new PreviewCurrentSceneReflectionInputs(contract, source, staticPropertyRenderer, staticPropertySlot);
                }
                RefreshMaterial();
                nativePassProjection.CompleteManualPreparation();
                if (contract.NativeReflection != null || contract.CurrentUrpForward != null)
                {
                    if (!diagnosticInputs || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                        || nativeRendererCaptureDraw || nativeStaticRendererDraw
                        || contract.PublishedCurrentRendererSlot == null && (!staticPropertyRenderer || staticPropertySlot < 0))
                        throw new NotSupportedException("Native reflection requires its exact static companion or explicit original skinned publication.");
                    if (contract.PublishedCurrentRendererSlot is PreparedCurrentRendererSlot published)
                    {
                        NativeReflectionInputs = new PreviewNativeReflectionInputs(contract, source, Copy, published);
                        CurrentForwardInputs = new PreviewCurrentUrpForwardInputs(published.Renderer, published.Slot, source, Copy, contract);
                    }
                    else
                    {
                        NativeReflectionInputs = new PreviewNativeReflectionInputs(contract, source, Copy, staticPropertyRenderer, staticPropertySlot);
                        if (contract.CurrentUrpForward != null) CurrentForwardInputs = new PreviewCurrentUrpForwardInputs(staticPropertyRenderer,staticPropertySlot,source,Copy,contract);
                    }
                    if (contract.CurrentUrpForward?.MonoCameraRole is PreparedMonoCameraRoleBinding monoRole)
                    {
                        MonoRendererList = new PreparedMonoRendererListReceipt(contract, NativeReflectionInputs, Copy);
                        MonoCameraInputs = new PreviewPreparedMonoCameraInputs(monoRole.Artifact, monoRole.Camera, Copy, monoRole.MonoShader, MonoRendererList);
                    }
                }
                foreach (var layout in contract.Buffers)
                {
                    if (contract.NativeReflection != null || contract.CurrentUrpForward != null) continue; // These typed routes bind their complete native/current-input providers.
                    if (preparedMonoCaptureSlot != null && contract.PreparedMonoCaptureRecipe.Artifact.Proof.Banks.Any(bank => bank.BindingName == layout.Name))
                        continue; // The exact retained-MONO aliases are command-bound by their separate input owner.
                    if (contract.NativeAuthoredCamera?.MonoCameraRole != null && layout.Name == "UnityStereoViewBuffer")
                        continue; // The exact mono projection reads only its private alias; do not allocate the unused original camera bank.
                    if (contract.PreparedCaptureCamera?.Supplies(layout) == true || IsPreparedCaptureShBank(layout)
                        || contract.PreparedCurrentProbe?.SuppliesIndirectSpecularBank(layout) == true
                        || contract.PreparedCurrentProbe?.SkipsDisabledVolume(layout) == true) continue;
                    if (contract.PreparedNamedCaptureReflection?.Supplies(layout) == true)
                    { contract.PreparedNamedCaptureReflection.Validate(Copy); continue; }
                    if (contract.PreparedNamedCaptureSlot != null && layout.Fields.Length != 0 && layout.Fields.All(field =>
                        (field.UnreadByProgram || field.UnconsumedVarying) && !source.HasProperty(field.Name)))
                        continue; // Existing exact paired-stage liveness proof; no bank or eye/time value is supplied.
                    if ((nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeStaticRendererDraw) && layout.Name == "UnityPerDraw") continue;
                    // This bounded probe leaves the whole compiled group on the native Material copy.
                    // Supplying only a guessed default texel-size word would not preserve native inputs.
                    if ((nativeMaterialGlobalsProbe || retainPairedParticleGlobals) && layout.Name == "$Globals" || contract.RetainsNativeMaterialBuffer(layout.Name)
                        || contract.PreparedCaptureMaterialGroups?.Contains(layout.Name) == true
                        || contract.SourceControlBufferUnread(layout)) continue;
                    if (nativeSpriteInputs?.SuppliesNativeBuffer(layout) == true) continue;
                    if (layout.DeferredOriginalInstancing && !(contract.OriginalSpiInstancedCamera != null && layout.Name == "UnityDrawCallInfo"))
                    {
                        inactiveInstanceBuffers.Add(layout);
                        ValidateVariantInputs();
                        continue;
                    }
                    bool disableVolume = contract.UsesDisabledStaticVolume && layout.Name == "UnityProbeVolume";
                    if (!disableVolume)
                        foreach (var field in layout.Fields) ValidateField(layout.Name, field);
                    var b = new Buffer { Contract = layout, Words = new Vector4[layout.Bytes / 16] };
                    b.Gpu = new GraphicsBuffer(GraphicsBuffer.Target.Constant, b.Words.Length, 16); buffers.Add(b);
                    if (disableVolume)
                    {
                        disabledVolume = b;
                        b.Gpu.SetData(b.Words);
                    }
                    RecordNamedGlobalMutation("SetConstantBuffer-constructor", layout.Name, false);
                    Copy.SetConstantBuffer(Shader.PropertyToID(layout.Name), b.Gpu, 0, layout.Bytes);
                    ObserveNamedGlobalCameraBuffer(layout.Name);
                    ObserveVertexCameraBuffer(layout.Name);
                    ObserveOriginalSpiFeatureBuffer(layout.Name);
                    RecordNamedGlobalMutation("SetConstantBuffer-constructor", layout.Name, true);
                }
                InitializePreparedCaptureProbeInputs();
                InitializePreparedCaptureCameraInputs();
                InitializePreparedCaptureTexelSize();
                PrepareDirectionalTemplates();
                foreach (var texture in contract.Textures) ValidateTexture(texture);
                CompleteNamedGlobalPreparation();
                contract.PublishedCurrentRendererSlot?.SealBuffers();
                if (staticPropertyRenderer != null && contract.NativeReflection == null && contract.CurrentUrpForward == null)
                {
                    if (nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                        || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeRendererCaptureDraw || staticPropertySlot < 0)
                        throw new NotSupportedException("Static property blocks require their separate fully controlled MeshRenderer slot.");
                    staticPropertyInputs = ReadStaticPropertyInputs(staticPropertyRenderer, staticPropertySlot);
                }
            }
            catch (NotSupportedException exception)
            {
                Retire();
                throw new NotSupportedException("Material '" + source.name + "' (native ID " + source.GetInstanceID()
                    + "), Shader '" + shader.name + "' (native ID " + shader.GetInstanceID() + "), member '" + contract.Report.SerializedFile
                    + "', Shader PathID " + contract.Report.ShaderPathId + ", camera pass " + contract.PassIndex + ": " + exception.Message, exception);
            }
            catch { Retire(); throw; }
        }

        private PreviewStaticPropertyInputs ReadStaticPropertyInputs(MeshRenderer renderer, int slot)
        {
            var inputs = new List<PreviewStaticPropertyInputs.Input>();
            // These are only the buffers actually validated and packed by this binding; native-retained and deferred groups are absent.
            foreach (var buffer in buffers)
                foreach (var field in buffer.Contract.Fields)
                {
                    bool authoredLight = (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0") && source.HasProperty(field.Name);
                    if (field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.ArraySize != 0
                        || field.Components < 1 || field.Components > 4 || contract.StateProperties.Contains(field.Name)
                        || field.Name.EndsWith("_TexelSize", StringComparison.Ordinal)
                        || IsCurrentInput(field.Name, contract.OriginalSpsView || contract.Capture != null) && !authoredLight
                        || currentSceneShInputs != null && PreviewCurrentSceneShInputs.IsCoefficient(field.Name)
                        || !MaterialInputProfile && IsDiagnosticBuffer(buffer.Contract.Name) && !authoredLight
                        || MaterialInputProfile && IsStoredCaptureGlobal(field.Name)) continue;
                    bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal);
                    string property = transform ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                    if (!source.HasProperty(property)) continue;
                    var type = shader.GetPropertyType(PropertyIndex(property));
                    if (transform ? type != ShaderPropertyType.Texture || field.Components != 4
                        : field.Components == 1 ? type != ShaderPropertyType.Float && type != ShaderPropertyType.Range
                        : type != ShaderPropertyType.Vector && type != ShaderPropertyType.Color) continue;
                    inputs.Add(new PreviewStaticPropertyInputs.Input { Field = field,
                        Type = transform ? ShaderPropertyType.Vector : type, Id = Shader.PropertyToID(field.Name) });
                }
            // A property is exempt only when every occurrence is supplied, including retained/deferred groups.
            var suppliedFields = new HashSet<PreviewMonoShaderContract.Field>(inputs.Select(input => input.Field));
            var completeInputs = inputs.Where(input => contract.Buffers.SelectMany(buffer => buffer.Fields)
                .Where(field => field.Name == input.Field.Name).All(suppliedFields.Contains)).ToArray();
            return new PreviewStaticPropertyInputs(renderer, source, slot, completeInputs);
        }
        internal bool SuppliesStaticProperty(string name) => staticPropertyInputs?.Supplies(name) == true;
        internal void BindStaticPropertyGuard(PreviewRendererPropertyBlockGuard guard) => staticPropertyInputs?.BindGuard(guard);

        private void ValidateNativeMaterialGlobals()
        {
            bool nativeTypedSkinned = nativeSkinnedDraw && CanUseNativeSkinnedTypedGlobals(contract);
            if (!diagnosticInputs || contract.Original2021DiagnosticView
                || (nativeParticleDraw || nativeSkinnedDraw) && !nativeTypedSkinned && !PreviewNativeStarNestParticles.HasLayout(contract) && !nativeParticleMaterialGroups && nativeAuthoredSkinnedSlot == null || nativeMeshParticleDraw || nativeMaterialGlobalsProbe)
                throw new NotSupportedException("Native material groups require their exact static mesh, prefix-qualified typed/authored skinned or qualified particle diagnostic profile.");
            switch (contract.NativeMaterialGlobals)
            {
                case PreviewMonoShaderContract.NativeMaterialGroup.CubemapHdr80:
                case PreviewMonoShaderContract.NativeMaterialGroup.CubemapHdr96:
                    ValidateNativeCubemapHdrDiagnostic(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.Panoramic112:
                    ValidateNativePanoramicDiagnostic(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.StarNest240:
                case PreviewMonoShaderContract.NativeMaterialGroup.StarNest224:
                    ValidateNativeStarNestMaterialProperties(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.FloatGlobals:
                    ValidateNativeFloatGlobals(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals:
                    ValidateNativeTypedGlobals(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups:
                    ValidateNativeAuthoredMaterialGroups(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpiGlobals:
                    ValidateOriginalSpiNativeGlobals(); break;
                case PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals:
                    ValidateOriginalSpsNativeGlobals(); break;
                default: throw new NotSupportedException("Unqualified native material group profile.");
            }
        }

        private void ValidateNativeFloatGlobals()
        {
            if (!PreviewMonoShaderContract.IsNativeFloatGlobals(contract) || !source || source.shader != shader
                || source.enableInstancing || MaterialProfile || nativeParticleDraw || nativeSkinnedDraw
                || NativeProperties.DistinctPropertyCount != contract.NativeFloatPropertyTypes.Count)
                throw new NotSupportedException("Native float globals require the checked non-instanced static Material and unchanged properties.");
            foreach (var property in contract.NativeFloatPropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Native float-global property type changed: " + property.Key + ".");
            foreach (var name in contract.NativeFloatExternalValues)
                if (source.HasProperty(name))
                    throw new NotSupportedException("Native float-global input became an exposed Material property: " + name + ".");
        }

        internal static bool CanUseNativeSkinnedTypedGlobals(PreviewMonoShaderContract contract)
            => contract != null && PreviewMonoShaderContract.IsNativeTypedGlobals(contract)
                && !contract.RequiresNativeGlobalArrayProvider && CanUseNativeSkinnedLayout(contract);

        internal static bool CanUseNativeStaticRendererLayout(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeRendererPropertyBlocks
                && (!contract.NativeMixedMaterialGroupsDiagnostic || contract.HasNativeStaticMixedMaterialGroups)
                && (contract.PreparedCaptureWithoutGlobals || PreviewMonoShaderContract.IsNativeTypedGlobals(contract)
                    || PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(contract) || PreviewMonoShaderContract.HasNullableOriginalSpsMaterialGroups(contract))
                && !contract.RequiresNativeGlobalArrayProvider && !contract.Original2021DiagnosticView && !contract.LegacyParticleArrayDepth
                && (contract.HasStaticCameraDepth || !contract.Textures.Any(texture => texture.Name == "_CameraDepthTexture"))
                && NativeStaticPrefix(contract)
                && (contract.Capture == null || contract.PreparedCaptureWithoutGlobals || !contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields
                    .Any(field => field.Name == contract.Capture.TextureName + "_TexelSize")
                    || contract.NullableStaticCaptureGroups?.SuppliesNativeCaptureTexelSize(contract) == true);

        internal static bool NativeStaticPrefix(PreviewMonoShaderContract contract)
        {
            var buffers = contract.Buffers ?? throw new ArgumentNullException("source");
            PreviewMonoShaderContract.Buffer draw = null;
            foreach (var buffer in buffers)
            {
                if (buffer.Name != "UnityPerDraw") continue;
                if (draw != null) throw new InvalidOperationException("Sequence contains more than one matching element");
                draw = buffer;
            }

            const PreviewNativePerDrawPrefix.Fields optional =
                PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams;
            if (!PreviewNativePerDrawPrefix.Matches(draw, 160, PreviewNativePerDrawPrefix.Fields.ObjectToWorld, optional)
                && !PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld, optional))
                return false;

            foreach (var buffer in buffers)
            {
                if (buffer == draw) continue;
                foreach (var field in buffer.Fields)
                    if (field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams")
                        return false;
            }
            return true;
        }

        private void ValidateNativeStaticRendererSource()
        {
            preparedMonoCaptureSlot?.ValidateSource();
            if (!source || source.shader != shader || source.enableInstancing && !preparedCaptureOrdinaryDispatch && !contract.HasPreparedNativeCameraStaticCapability
                    && !HasPreparedMonoCaptureSourceCapability
                || !CanUseNativeStaticRendererLayout(contract)
                || contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name))
                || !source.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                || Copy && !Copy.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Native static renderer blocks require the unchanged non-instanced source Material and engine-owned unexposed matrix prefix.");
        }

        private PreviewNativeShaderPropertyLookup preparedCaptureProperties;
        private PreviewNativeShaderPropertyLookup PreparedCaptureProperties
            => preparedCaptureProperties ?? (preparedCaptureProperties = new PreviewNativeShaderPropertyLookup(contract.PreparedNamedCaptureSlot.Owner.PrivateShader));
        private void ValidatePreparedCaptureProperty(string name, int dimension)
        {
            var role = contract.PreparedNamedCaptureSlot; role.ValidateSource();
            if (contract.RetainedNativePropertyTypes.ContainsKey(name) || NativeProperties.Contains(name)
                || !PreparedCaptureProperties.Contains(name) || source.HasProperty(name) && source.GetTexture(name))
                throw new NotSupportedException("Prepared capture needs an originally absent, unassigned input on only its exact private Shader: " + name + ".");
            var projected = role.Owner.PrivateShader; int index = PreparedCaptureProperties.GetIndex(name);
            if (projected.GetPropertyType(index) != ShaderPropertyType.Texture || (int)projected.GetPropertyTextureDimension(index) != dimension
                || Copy && Copy.shader != projected)
                throw new NotSupportedException("Prepared capture private texture declaration lost its exact native type/dimension/getter.");
        }

        private bool preparedMonoCapturePropertiesValidated;
        private void ValidatePreparedMonoCaptureProperty(string name, int dimension)
        {
            var bridge = contract.PreparedMonoCaptureRecipe.Source.TextureBridge;
            var mono = preparedMonoCaptureSlot.MonoShader;
            if (name != bridge.TextureName || dimension != bridge.MonoDimension || NativeProperties.Contains(name)
                || contract.RetainedNativePropertyTypes.ContainsKey(name) || source.HasProperty(name) && source.GetTexture(name)
                || Copy && Copy.shader != mono)
                throw new NotSupportedException("Retained-MONO capture must retain its exact absent source input and private Texture2D bridge.");
            if (preparedMonoCapturePropertiesValidated) return;
            var preparedMonoCaptureProperties = new PreviewNativeShaderPropertyLookup(mono);
            int count = bridge.OriginalPropertyCount;
            if (shader.GetPropertyCount() != count || NativeProperties.DistinctPropertyCount != count
                || contract.RetainedNativePropertyTypes.Count != count || mono.GetPropertyCount() != count + 1
                || preparedMonoCaptureProperties.DistinctPropertyCount != count + 1 || bridge.PropertyIndex != count
                || preparedMonoCaptureProperties.GetIndex(name) != bridge.PropertyIndex
                || mono.GetPropertyType(bridge.PropertyIndex) != ShaderPropertyType.Texture
                || mono.GetPropertyTextureDimension(bridge.PropertyIndex) != TextureDimension.Tex2D
                || mono.GetPropertyTextureDefaultName(bridge.PropertyIndex) != ""
                || mono.GetPropertyFlags(bridge.PropertyIndex) != ShaderPropertyFlags.HideInInspector
                || mono.GetPropertyDescription(bridge.PropertyIndex) != name || mono.GetPropertyAttributes(bridge.PropertyIndex).Length != 0)
                throw new NotSupportedException("Retained-MONO capture lost its exact sole appended Texture2D declaration.");
            for (int index = 0; index < count; index++)
                if (mono.GetPropertyName(index) != shader.GetPropertyName(index)
                    || !PreviewNativeShaderPropertyMetadata.Read(shader, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(mono, index)))
                    throw new NotSupportedException("Retained-MONO capture changed an original native property declaration.");
            preparedMonoCapturePropertiesValidated = true;
        }

        private int NativeStaticCapturePropertyCount()
        {
            if (!nativeStaticRendererDraw || contract.Capture == null) return 0;
            var declarations = contract.NativeRendererCaptureTextureDimensions;
            if (declarations == null)
                throw new NotSupportedException("Native static capture requires its complete audited shader-wide texture declaration map.");
            if (preparedMonoCaptureSlot != null)
            {
                var bridge = contract.PreparedMonoCaptureRecipe.Source.TextureBridge;
                if (declarations.Count != 1 || !declarations.TryGetValue(bridge.TextureName, out int dimension) || dimension != bridge.MonoDimension)
                    throw new NotSupportedException("Retained-MONO capture needs its exact private Texture2D declaration map.");
                ValidatePreparedMonoCaptureProperty(bridge.TextureName, dimension);
                return 0;
            }
            if (contract.PreparedNamedCaptureSlot != null)
            {
                var role = contract.PreparedNamedCaptureSlot; var excluded = role.Owner.Prepared.Shader.ExcludedNativeCaptureInputs;
                if (excluded.Any(input => !declarations.TryGetValue(input.Key, out int dimension) || dimension != input.Value))
                    throw new NotSupportedException("Prepared capture lost the exact shader-wide native-input exclusion map.");
                foreach (var declaration in declarations)
                {
                    if (excluded.ContainsKey(declaration.Key))
                    {
                        if (NativeProperties.Contains(declaration.Key) || PreparedCaptureProperties.Contains(declaration.Key)
                            || contract.Textures.Where(input => input.Name == declaration.Key)
                                .Any(input => contract.PreparedNamedCaptureReflection?.Supplies(input) != true))
                            throw new NotSupportedException("An excluded private capture input is authored, redeclared or lacks its exact selected native producer.");
                    }
                    else ValidatePreparedCaptureProperty(declaration.Key, declaration.Value);
                }
                var texelSize = role.Owner.Prepared.Shader.CaptureTexelSize;
                int generatedVectors = 0;
                if (texelSize != null)
                {
                    if (!contract.UsesNativeUrpSceneColor || !texelSize.Supplies(contract) || NativeProperties.Contains(texelSize.Name)
                        || !PreparedCaptureProperties.Contains(texelSize.Name))
                        throw new NotSupportedException("Prepared capture lost its exact originally absent current texture-size Vector.");
                    texelSize.ValidateDeclaration(role.Owner.PrivateShader);
                    generatedVectors = 1;
                }
                if (PreparedCaptureProperties.DistinctPropertyCount != contract.RetainedNativePropertyTypes.Count + declarations.Count - excluded.Count + generatedVectors)
                    throw new NotSupportedException("Prepared capture private property count differs from its original prefix and exact appended-input audit.");
                foreach (var property in contract.RetainedNativePropertyTypes)
                {
                    int original = PropertyIndex(property.Key), projected = PreparedCaptureProperties.GetIndex(property.Key);
                    if ((int)role.Owner.PrivateShader.GetPropertyType(projected) != property.Value
                        || property.Value == (int)ShaderPropertyType.Texture
                            && role.Owner.PrivateShader.GetPropertyTextureDimension(projected) != shader.GetPropertyTextureDimension(original))
                        throw new NotSupportedException("Prepared capture changed an original private property type/dimension.");
                }
                return 0; // The separately preserved original Shader has no appended properties.
            }
            foreach (var declaration in declarations)
            {
                if (contract.RetainedNativePropertyTypes.ContainsKey(declaration.Key) || !NativeProperties.Contains(declaration.Key))
                    throw new NotSupportedException("A native static capture declaration is missing or replaces an authored property: " + declaration.Key + ".");
                int index = PropertyIndex(declaration.Key);
                if (shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || (int)shader.GetPropertyTextureDimension(index) != declaration.Value || source.GetTexture(declaration.Key))
                    throw new NotSupportedException("A native static capture input differs from its audited private texture declaration: " + declaration.Key + ".");
            }
            return declarations.Count;
        }

        private void ValidateNativeAuthoredMaterialGroups()
        {
            nativeAuthoredSkinnedSlot?.ValidateSource(source, contract);
            nativeAuthoredSkinnedSlot?.ValidateCopy();
            bool controlledDraw = (nativeStaticRendererDraw || nativeAuthoredSkinnedSlot != null || contract.UsesTessellationGeometry || contract.SourceControlGeometry != null || contract.OriginalSpiCamera != null)
                    && (!contract.NativeMixedMaterialGroupsDiagnostic || contract.HasNativeStaticMixedMaterialGroups)
                || nativeParticleMaterialGroups && (contract.HasNativeParticleAuthoredMaterialGroups
                        && contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                        || contract.HasNativeForwardBaseParticleAuthoredMaterialGroups || contract.HasNativeMixedParticleMaterialGroups
                        || contract.HasNativeMixedCameraParticleMaterialGroups);
            bool groupsMatch = PreviewMonoShaderContract.IsNativeAuthoredMaterialGroups(contract);
            bool sourceLive = source;
            var sourceShader = sourceLive ? source.shader : null;
            bool shaderMatches = sourceLive && sourceShader == shader;
            bool sourceInstancing = sourceLive && source.enableInstancing;
            bool instancingAllowed = !sourceInstancing || contract.HasPreparedNativeCameraStaticCapability
                || contract.OriginalSpiCamera != null && contract.HasRetainedInstancingCapabilityProfile
                || nativeParticleMaterialGroups
                && (contract.HasNonInstancedNativeTrailCapability || contract.HasNativeMixedParticleInstancingCapability);
            var owner = contract.NativeMaterialOwner(source);
            int nativePropertyCount = shader ? NativeProperties.DistinctPropertyCount : -1;
            int storedPropertyCount = contract.RetainedNativePropertyTypes?.Count ?? -1;
            if (!controlledDraw || !groupsMatch || !sourceLive || !shaderMatches || !instancingAllowed
                || contract.RetainedNativePropertyTypes == null || !owner.HasValue || nativePropertyCount != storedPropertyCount)
                throw new NotSupportedException("Authored native groups require the exact complete controlled static, prepared native skinned or receipt-qualified particle Material, typed source groups and unchanged properties."
                    + " ControlledDraw=" + controlledDraw + "; GroupMatch=" + groupsMatch
                    + "; Groups=[" + string.Join(",", contract.NativeAuthoredMaterialGroups ?? Array.Empty<string>()) + "]"
                    + "; SourceLive=" + sourceLive + "; ShaderMatch=" + shaderMatches
                    + "; SourceInstancing=" + sourceInstancing + "; InstancingAllowed=" + instancingAllowed
                    + "; NativePropertyCount=" + nativePropertyCount + "; StoredPropertyCount=" + storedPropertyCount
                    + "; MaterialOwner=" + (owner?.ToString() ?? "none") + "; ShaderPathID=" + contract.Report.ShaderPathId
                    + "; SourceShader=" + (sourceShader ? sourceShader.name + "(" + sourceShader.GetInstanceID() + ")" : "none")
                    + "; ExpectedShader=" + (shader ? shader.name + "(" + shader.GetInstanceID() + ")" : "none") + ".");
            contract.MaterialPassSelection.Validate(source);
            contract.NativeMaterialColorCopy?.Validate();
            contract.ValidateOriginalSpiCameraOwner(source, Copy);
            originalSpiCameraMesh?.Validate();
            ValidateNativeMixedGroupSource();
            if (nativeParticleMaterialGroups
                && (contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name))
                    || !source.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                    || contract.NativeMaterialColorCopy != null
                        && !contract.NativeMaterialColorCopy.Original.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException("Retained native trail groups cannot override the original engine-owned object prefix.");
            foreach (var property in contract.RetainedNativePropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("An authored native group property type changed: " + property.Key + ".");
            foreach (var name in contract.NativeAuthoredMaterialGroups)
                if (!source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle))
                    || contract.NativeMaterialColorCopy != null
                        && !contract.NativeMaterialColorCopy.Original.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("An authored native group has an unqualified Material constant-buffer override: " + name + ".");
        }

        private void ValidateNativeTypedGlobals()
        {
            // The prepared slot keeps Unity's complete renderer array and object bank.
            // Only its material ownership differs from the authored-groups path.
            nativeAuthoredSkinnedSlot?.ValidateSource(source, contract);
            nativeAuthoredSkinnedSlot?.ValidateCopy();
            if (!(PreviewMonoShaderContract.IsNativeTypedGlobals(contract)
                    || nativeStaticRendererDraw && (PreviewMonoShaderContract.HasNullableOriginalSpsMaterialGroups(contract)
                        || contract.PreparedCaptureWithoutGlobals && PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract))) || !source || source.shader != shader
                || !(MaterialProfile || nativeStaticRendererDraw && MaterialInputProfile) || contract.RetainedNativePropertyTypes == null
                || source.enableInstancing && !contract.HasRetainedInstancingCapabilityProfile && !nativeStaticInstancingCapability && !preparedCaptureOrdinaryDispatch
                    && !HasPreparedMonoCaptureSourceCapability
                || nativeParticleDraw || nativeSkinnedDraw && (source.enableInstancing || nativeAuthoredSkinnedSlot == null && !CanUseNativeSkinnedTypedGlobals(contract))
                || NativeProperties.DistinctPropertyCount != contract.RetainedNativePropertyTypes.Count + NativeStaticCapturePropertyCount())
                throw new NotSupportedException("Native material globals require the checked static or prefix-qualified skinned Material, feature selection and unchanged properties.");
            foreach (var property in contract.RetainedNativePropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Native material-global property type changed: " + property.Key + ".");
            contract.MaterialPassSelection.Validate(source);
            contract.RetainedNativeMaterialGroupOwner?.Validate(contract);
            if (contract.GraphNativeMaterialOwner != null)
            {
                contract.GraphNativeMaterialOwner.Validate();
                contract.NativeMaterialColorCopy?.Validate();
                if (!contract.NativeMaterialOwner(source).HasValue
                    || !source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || !contract.GraphNativeMaterialOwner.Original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Graph native material groups require their exact live owner and complete unoverridden native group.");
            }
            if (contract.StoredNativeMaterialOwner != null)
            {
                contract.StoredNativeMaterialOwner.Validate();
                contract.NativeMaterialColorCopy?.Validate();
                if (contract.OriginalSpiCamera?.UsesArrayBoundsRepair == true)
                { contract.ValidateOriginalSpiCameraOwner(source, Copy); originalSpiCameraMesh?.Validate(); }
                if (!(nativeStaticRendererDraw || nativeAuthoredSkinnedSlot != null || nativeSpriteMaterialGlobals || contract.PairedGeometry != null
                        || contract.OriginalSpiCamera?.UsesArrayBoundsRepair == true && originalSpiCameraMesh != null)
                    || !contract.NativeMaterialOwner(source).HasValue
                    || !source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || !contract.StoredNativeMaterialOwner.Original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Stored native material fields require their exact static or qualified Sprite renderer, owner and complete unoverridden native group.");
            }
            if (contract.RequiresNativeGlobalArrayProvider)
            {
                contract.NativeMaterialColorCopy?.Validate();
                if (contract.HasXrNativeArrayProfile)
                {
                    contract.XrNativeArrayMaterialOwner.Validate();
                    foreach (var bank in contract.Buffers)
                        if (!source.GetConstantBuffer(bank.Name).Equals(default(GraphicsBufferHandle))
                            || !contract.XrNativeArrayMaterialOwner.Original.GetConstantBuffer(bank.Name).Equals(default(GraphicsBufferHandle)))
                            throw new NotSupportedException("XR native arrays cannot replace an original constant-buffer override: " + bank.Name + ".");
                }
                if (nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw
                    || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || !contract.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("Native external arrays require the exact associated static MeshRenderer Material owner.");
                var original = contract.NativeMaterialColorCopy?.Original;
                if (!source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || original && !original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("A Material constant-buffer override cannot replace the verified native global-array group.");
                foreach (var field in contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields)
                {
                    if (field.ArraySize == 0) continue;
                    if (source.HasProperty(field.Name) || NativeProperties.Contains(field.Name)
                        || !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                        throw new NotSupportedException("A native external array became an authored Material property: " + field.Name + ".");
                    ValidateNativeArrayAbsence(source, field.Name);
                    if (Copy) ValidateNativeArrayAbsence(Copy, field.Name);
                    if (original) ValidateNativeArrayAbsence(original, field.Name);
                }
            }
        }

        private void ValidateOriginalSpsNativeGlobals()
        {
            originalSpsCameraBodyInputs?.Validate(source, contract);
            originalSpsNativeRoleInputs?.Validate(source, contract);
            if (originalSpsCameraBodyInputs != null && Copy && (Copy.shader != shader || Copy.enableInstancing))
                throw new NotSupportedException("Original-SPS camera-body copy lost its exact original non-instanced Shader.");
            if (!contract.OriginalSpsView || !contract.HasNonInstancedViewer || !MaterialProfile
                || contract.Capture != null || contract.CurrentCameraViewport0Diagnostic
                || nativeParticleDraw || nativeSkinnedDraw || nativeMeshParticleDraw || nativeParticleCameraPassDraw && originalSpsCameraBodyInputs == null && originalSpsNativeRoleInputs == null
                || nativeSpriteInputs != null || nativeLineInputs != null || nativeTrailInputs != null || nativeRendererCaptureDraw
                || !source || source.shader != shader || source.enableInstancing && !contract.HasRetainedInstancingCapabilityProfile
                || !contract.NativeMaterialOwner(source).HasValue || contract.RetainedNativePropertyTypes == null
                || NativeProperties.DistinctPropertyCount != contract.RetainedNativePropertyTypes.Count
                || !PreviewMonoShaderContract.OriginalSpsNativeGlobalsShape(contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals")))
                throw new NotSupportedException("Original-SPS native globals require their exact associated static Material and unchanged scalar/vector group.");
            contract.MaterialPassSelection.Validate(source);
            contract.NativeMaterialColorCopy?.Validate();
            foreach (var property in contract.RetainedNativePropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Original-SPS native Material property type changed: " + property.Key + ".");
            var original = contract.NativeMaterialColorCopy?.Original;
            if ((originalSpsCameraBodyInputs != null || originalSpsNativeRoleInputs != null)
                && (!source.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                    || Copy && !Copy.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                    || original && !original.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException(originalSpsNativeRoleInputs != null
                    ? "Original-SPS native role Materials cannot override the engine-owned object prefix."
                    : "Original-SPS camera-body Materials cannot override the engine-owned object prefix.");
            if (!source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || Copy && !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || original && !original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("A Material constant-buffer override cannot replace the retained original-SPS native group.");
        }

        private void ValidateNativeMaterialPropertyCopy()
        {
            if (contract.UsesOriginalSpiNativeGlobals) { ValidateOriginalSpiNativeGlobals(); return; }
            bool originalSps = contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals;
            bool equivalentVariants = contract.NativeVariantSelection != null;
            if (!originalSps && !equivalentVariants && !contract.UsesNativeAuthoredMaterialGroups) return;
            if (originalSps) ValidateOriginalSpsNativeGlobals();
            else if (equivalentVariants)
            {
                if (contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals) ValidateNativeTypedGlobals();
                bool nativeStarNest = contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.StarNest224
                    || contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.StarNest240;
                if (nativeStarNest) ValidateNativeStarNestMaterialProperties();
                contract.ValidateNativeVariantOwner(source);
                if (!Copy || Copy.shader != contract.NativeVariantShader || contract.RetainedNativePropertyTypes == null)
                    throw new NotSupportedException("The equivalent-variant Material copy lost its exact native Shader or property contract.");
                if (nativeVariantProperties == null) nativeVariantProperties = new PreviewNativeShaderPropertyLookup(Copy.shader);
                if (nativeVariantProperties.DistinctPropertyCount != contract.RetainedNativePropertyTypes.Count)
                    throw new NotSupportedException("The private variant Shader changed the authored property set.");
                foreach (var property in contract.RetainedNativePropertyTypes)
                    if ((int)Copy.shader.GetPropertyType(nativeVariantProperties.GetIndex(property.Key)) != property.Value
                        || property.Value == (int)ShaderPropertyType.Texture
                            && Copy.shader.GetPropertyTextureDimension(nativeVariantProperties.GetIndex(property.Key)) != shader.GetPropertyTextureDimension(PropertyIndex(property.Key)))
                        throw new NotSupportedException("The private variant Shader changed an authored property declaration: " + property.Key + ".");
                if ((contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals || nativeStarNest)
                    && (!source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                    || !contract.NativeVariantMaterialOwner.Original.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))))
                    throw new NotSupportedException("A Material constant-buffer override cannot replace the equivalent-variant native group.");
            }
            else ValidateNativeAuthoredMaterialGroups();
            foreach (var property in contract.RetainedNativePropertyTypes)
            {
                // Audited absent capture inputs are controlled by their existing resource/binding guards.
                if (equivalentVariants && contract.Capture != null && contract.Capture.OriginallyUnexposedInputs.Contains(property.Key)) continue;
                bool same;
                switch ((ShaderPropertyType)property.Value)
                {
                    case ShaderPropertyType.Texture:
                        same = source.GetTexture(property.Key) == Copy.GetTexture(property.Key)
                            && SameWords(source.GetTextureScale(property.Key), Copy.GetTextureScale(property.Key))
                            && SameWords(source.GetTextureOffset(property.Key), Copy.GetTextureOffset(property.Key)); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        same = SameWords(new Vector4(source.GetFloat(property.Key), 0, 0, 0), new Vector4(Copy.GetFloat(property.Key), 0, 0, 0)); break;
                    case ShaderPropertyType.Color:
                        same = SameWords(retainedStockColor.HasValue && property.Key == "_Color" ? retainedStockColor.Value : source.GetColor(property.Key), Copy.GetColor(property.Key)); break;
                    case ShaderPropertyType.Vector:
                        same = SameWords(retainedStockColor.HasValue && property.Key == "_Color" ? (Vector4)retainedStockColor.Value : source.GetVector(property.Key), Copy.GetVector(property.Key)); break;
                    default: throw new NotSupportedException(originalSps ? "Original-SPS native Material has an unsupported property type."
                        : "Authored native Material has an unsupported property type.");
                }
                if (!same) throw new NotSupportedException((originalSps ? "The native Material copy changed an authored original-SPS property: "
                    : "The native Material copy changed an authored retained-group property: ") + property.Key + ".");
            }
            contract.MaterialPassSelection?.RetainedTextureHdrOwner?.ValidateCopy(Copy);
        }

        private PreviewNativeShaderPropertyLookup nativeVariantProperties;
        private string[] nativeVariantPassStateNames;

        private void PreserveNativeVariantPassState(bool refresh)
        {
            if (contract.NativeVariantSelection == null) return;
            if (nativeVariantPassStateNames == null)
                nativeVariantPassStateNames = contract.NativePassLayouts[0].SelectMany(pass => new[] { pass.Name, pass.LightMode })
                    .Distinct(StringComparer.Ordinal).ToArray();
            foreach (string name in nativeVariantPassStateNames)
            {
                if (refresh) Copy.SetShaderPassEnabled(name, source.GetShaderPassEnabled(name));
                else if (Copy.GetShaderPassEnabled(name) != source.GetShaderPassEnabled(name))
                    throw new NotSupportedException("The private variant Material changed an authored pass-enabled state.");
            }
            if (refresh) Copy.renderQueue = source.rawRenderQueue;
            else if (Copy.rawRenderQueue != source.rawRenderQueue)
                throw new NotSupportedException("The private variant Material changed the authored render queue.");
        }

        private void ValidateNativeArrayAbsence(Material material, string name)
        {
            nativeMaterialArrayWords.Clear(); material.GetVectorArray(name, nativeMaterialArrayWords);
            if (nativeMaterialArrayWords.Count != 0)
                throw new NotSupportedException("A native external array has a Material override: " + name + ".");
        }

        private void ValidateNativeCubemapHdrDiagnostic()
        {
            if (!PreviewMonoShaderContract.IsNativeCubemapHdrMaterialGlobals(contract)
                || !source || source.shader != shader || source.enableInstancing || contract.PassIndex != 0
                || NativeProperties.DistinctPropertyCount != 4)
                throw new NotSupportedException("Native cubemap HDR requires its exact converted source Material and non-instanced profile.");
            if (!NativeProperties.HasExactly("_Tex", "_Tint", "_Exposure", "_Rotation")
                || shader.GetPropertyType(PropertyIndex("_Tex")) != ShaderPropertyType.Texture
                || shader.GetPropertyTextureDimension(PropertyIndex("_Tex")) != TextureDimension.Cube
                || shader.GetPropertyType(PropertyIndex("_Tint")) != ShaderPropertyType.Color
                || shader.GetPropertyType(PropertyIndex("_Exposure")) != ShaderPropertyType.Range
                || shader.GetPropertyType(PropertyIndex("_Rotation")) != ShaderPropertyType.Range)
                throw new NotSupportedException("Native cubemap HDR source properties differ from the exact authored Cube/tint/exposure/rotation contract.");
            var current = source.GetTexture("_Tex") as Cubemap;
            if (!current || current.dimension != TextureDimension.Cube)
                throw new NotSupportedException("Native cubemap HDR requires the actual authored Cubemap; no default or substitute is supplied.");
            if (ReferenceEquals(nativeHdrCubemap, null)) nativeHdrCubemap = current;
            else if (!nativeHdrCubemap || current != nativeHdrCubemap)
                throw new NotSupportedException("Native cubemap HDR source Cube identity changed; re-establish its exact resource/decode association.");
            if (Copy && Copy.GetTexture("_Tex") != nativeHdrCubemap)
                throw new NotSupportedException("The owned native HDR Material copy no longer retains the source Cube identity.");
        }

        private void ValidateNativePanoramicDiagnostic()
        {
            if (!PreviewMonoShaderContract.IsNativePanoramicMaterialGlobals(contract) || !source || source.shader != shader
                || source.enableInstancing || NativeProperties.DistinctPropertyCount != PreviewMonoShaderContract.PanoramicPropertyTypes.Count)
                throw new NotSupportedException("Native panoramic requires its exact converted non-instanced static Material profile.");
            foreach (var property in PreviewMonoShaderContract.PanoramicPropertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Native panoramic authored property type differs: " + property.Key + ".");
            if (shader.GetPropertyTextureDimension(PropertyIndex("_MainTex")) != TextureDimension.Tex2D)
                throw new NotSupportedException("Native panoramic requires its authored Texture2D property.");
            var current = source.GetTexture("_MainTex") as Texture2D;
            if (!current || current.dimension != TextureDimension.Tex2D)
                throw new NotSupportedException("Native panoramic requires the actual authored Texture2D; no default is supplied.");
            if (ReferenceEquals(nativePanoramicTexture, null)) nativePanoramicTexture = current;
            else if (!nativePanoramicTexture || current != nativePanoramicTexture)
                throw new NotSupportedException("Native panoramic texture identity changed; re-establish its HDR association.");
            if (Copy && Copy.GetTexture("_MainTex") != nativePanoramicTexture)
                throw new NotSupportedException("The owned panoramic Material copy no longer retains the source texture.");
        }

        private void ValidateNativeStarNestMaterialProperties()
        {
            if (!diagnosticInputs || (nativeParticleDraw || nativeSkinnedDraw) && !PreviewNativeStarNestParticles.HasLayout(contract) || nativeMeshParticleDraw || !MaterialProfile
                || !source || source.shader != shader || source.enableInstancing
                || !PreviewMonoShaderContract.IsNativeStarNestMaterialGlobals(contract))
                throw new NotSupportedException("Native material-$Globals diagnostic requires its exact StarNest Material profile.");
            var propertyTypes = PreviewMonoShaderContract.NativeStarNestPropertyTypes(contract);
            if (NativeProperties.DistinctPropertyCount != propertyTypes.Count)
                throw new NotSupportedException("Native StarNest authored property count differs from its exact serialized profile.");
            foreach (var property in propertyTypes)
                if ((int)shader.GetPropertyType(PropertyIndex(property.Key)) != property.Value)
                    throw new NotSupportedException("Native StarNest property type differs from its exact serialized profile: " + property.Key + ".");
            if (source.HasProperty("_PostSat") || !contract.MaterialPassSelection.UnexposedInputs.Contains("_PostSat"))
                throw new NotSupportedException("Native StarNest _PostSat requires exact absent authored-property and stored-owner proof.");
        }

        internal static bool CanUseNativeMaterialGlobalsProbe(Material source, PreviewMonoShaderContract contract)
        {
            if (!source || !source.shader || source.name != "shade" || source.shader.name != ".poiyomi/Poiyomi 7.3/• Poiyomi Toon •"
                || (contract.Report.SerializedFile != "content/CAB-15be79c259734fe43dd17a8d1fc324dd"
                    && contract.Report.SerializedFile != "content/CAB-8c5ba2df030896d8fb5fec686df3909d") || contract.Report.ShaderPathId != 5797005718063725385
                || !contract.HasNonInstancedViewer || !contract.OriginalSpsView || contract.Original2021DiagnosticView || contract.PassIndex != 0
                || contract.MaterialPassSelection == null || contract.MaterialPassSelection.Source != source
                || !source.HasProperty("_MainTex") || source.GetTexture("_MainTex")) return false;
            var group = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            if (group == null || group.Bytes != 1392 || group.DeferredOriginalInstancing
                || group.Fields.Any(field => IsCurrentInput(field.Name, contract.OriginalSpsView) && field.Name != "_LightColor0")) return false;
            var texelSize = group.Fields.Where(field => field.Name == "_MainTex_TexelSize").ToArray();
            return texelSize.Length == 1 && texelSize[0].Offset == 96 && texelSize[0].Type == 0 && texelSize[0].Rows == 0
                && texelSize[0].Components == 4 && texelSize[0].Count == 1 && texelSize[0].ArraySize == 0;
        }

        internal static void ValidateNativeParticleLayout(PreviewMonoShaderContract contract, bool trailOnly = false, bool billboard160 = false)
        {
            var draw = contract.Buffers.SingleOrDefault(b => b.Name == "UnityPerDraw");
            if (billboard160)
            {
                if (!PreviewNativeParticleProfiles.MatrixBillboard160(contract))
                    throw new NotSupportedException("Native matrix-prefix160 billboard layout or selected camera pass differs.");
                return;
            }
            if (trailOnly)
            {
                if (!PreviewNativeParticleProfiles.TrailOnly(contract))
                    throw new NotSupportedException("Trail-only native particles require a noncapture ForwardBase or sole untagged primary viewer with the exact ObjectToWorld0 and optional WorldToObject64 UnityPerDraw160/176 prefix.");
                return;
            }
            if (!PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld, PreviewNativePerDrawPrefix.Fields.WorldToObject))
                throw new NotSupportedException("Native particle preview requires the exact original matrix-only UnityPerDraw prefix at bytes 0/64; other native layouts are not substituted.");
        }

        internal static bool CanUsePreparedCaptureSkinnedSourceLayout(PreviewMonoShaderContract contract)
            => contract != null && contract.PreparedNamedCaptureMaterial != null
                && contract.PreparedNamedCaptureMaterial.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                && contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentCameraClosure != null
                && contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentProbeClosure == null
                && contract.Capture?.TextureDimension == 2 && contract.NativeRendererPropertyBlocks
                && PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract)
                && contract.NativeVertexInputInheritance?.Matches(contract) == true
                && CanUseNativeStaticRendererLayout(contract) && NativeSkinnedMatrixPrefix(contract)
                && contract.PreparedCaptureOrdinaryDispatch == null && contract.PreparedNamedCaptureReflection == null
                && contract.NativeReflection == null && contract.NativeScheduling == null
                && contract.Tessellation == null && !contract.TriangleGeometryStage
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth;

        internal static bool CanUseNativeSkinnedLayout(PreviewMonoShaderContract contract)
            => !contract.NativeRendererPropertyBlocks && NativeSkinnedMatrixPrefix(contract);

        private static bool NativeSkinnedMatrixPrefix(PreviewMonoShaderContract contract)
        {
            var draw = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDraw");
            return contract.HasNonInstancedViewer
                && (PreviewNativePerDrawPrefix.Matches(draw, 160, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                    || (contract.Capture != null || contract.NativeSkinned176ReadProof?.Matches(contract) == true)
                        && PreviewNativePerDrawPrefix.Matches(draw, 176, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                        PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams))
                && !contract.Buffers.Where(buffer => buffer.Name != "UnityPerDraw").SelectMany(buffer => buffer.Fields)
                    .Any(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams");
        }

        internal static bool CanUsePreparedNativeAuthoredSkinnedLayout(PreviewMonoShaderContract contract)
            => HasPreparedNativeAuthoredSkinnedRole(contract)
                && (CanUseNativeSkinnedLayout(contract) || CanUsePreparedNativeAuthoredSkinnedGroupsLayout(contract));

        internal static bool CanUsePreparedNativeAuthoredSkinnedGroupsLayout(PreviewMonoShaderContract contract)
            => HasPreparedNativeAuthoredSkinnedRole(contract) && contract.NativeRendererPropertyBlocks
                && (contract.UsesNativeAuthoredMaterialGroups
                    ? contract.NativeAuthoredMaterialOwnerFamily?.OwnsNativeAuthoredMaterialContract(contract) == true
                    : contract.TypedCameraMaterialOwner != null && contract.NativeCameraExecutionArtifact?.ExecutionPassCount == 1
                        && contract.TypedCameraMaterialGroups?.Matches(contract) == true)
                && CanUseNativeStaticRendererLayout(contract) && NativeSkinnedMatrixPrefix(contract);

        private static bool HasPreparedNativeAuthoredSkinnedRole(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeAuthoredCamera != null && contract.CurrentUrpForward == null
                && contract.CurrentMonoLineDepth == null
                && contract.NativeReflection == null && contract.CurrentSceneReflection == null
                && contract.Capture == null && contract.PreparedCaptureCamera == null && contract.NativeScheduling == null
                && contract.NativeVariantSelection == null && contract.NativeDepthProperty == null
                && contract.SharedViewport0 == null && contract.VertexBloomProperty == null
                && contract.NamedGlobalTextureProperty == null && contract.ParticleRole == null
                && contract.PreparedNamedCaptureSlot == null && contract.PreparedNamedCaptureMaterial == null
                && contract.PublishedCurrentRendererSlot == null && !contract.TriangleGeometryStage
                && !contract.RequiresNativeGlobalArrayProvider;

        internal static void ValidateNativeSkinnedLayout(PreviewMonoShaderContract contract)
        {
            if (!CanUseNativeSkinnedLayout(contract))
                throw new NotSupportedException("Native skinned diagnostic requires the exact UnityPerDraw160/176 prefix: Float32 ObjectToWorld0, optional WorldToObject64 and WorldTransformParams144, without arrays, extra fields or object-matrix aliases. Ordinary176 also requires exact selected-program read confinement.");
        }

        internal static bool CanUseNativeSkinnedVariantLayout(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeVariantSelection != null && !contract.NativeVariantSelection.IsCapture
                && contract.Capture == null && contract.NativeScheduling == null && CanUseNativeSkinnedLayout(contract)
                && (contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.None
                    || CanUseNativeSkinnedTypedGlobals(contract));

        internal static bool CanUseNativeStaticVariantLayout(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeVariantSelection != null && !contract.NativeVariantSelection.IsCapture
                && contract.NativeVariantSelection.CompleteNativeAuthoredCameraPasses
                && contract.NativeVariantSelection.NativeRendererPropertyBlocks
                && contract.Capture == null && contract.NativeScheduling == null
                && contract.NativeAuthoredMaterialOwnerFamily != null
                && contract.NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(contract)
                && CanUseNativeStaticRendererLayout(contract);

        private void ValidateNativeStaticVariantSource()
        {
            if (ReferenceEquals(nativeVariantStaticRenderer, null)) return;
            if (!nativeVariantStaticRenderer || !nativeVariantStaticFilter || !nativeVariantStaticMesh
                || nativeVariantStaticRenderer.GetComponent<MeshFilter>() != nativeVariantStaticFilter
                || nativeVariantStaticFilter.sharedMesh != nativeVariantStaticMesh
                || nativeVariantStaticMesh.subMeshCount != nativeVariantStaticSubmeshCount
                || nativeVariantStaticMaterials.Length < nativeVariantStaticSubmeshCount
                || nativeVariantStaticSlot < 0 || nativeVariantStaticSlot >= nativeVariantStaticMaterials.Length
                || nativeVariantStaticSlot >= nativeVariantStaticSubmeshCount && nativeVariantStaticRenderer.HasPropertyBlock())
                throw new NotSupportedException("The authored equivalent-variant static renderer lost its exact Mesh/submesh slot owner.");
            currentNativeVariantStaticMaterials.Clear();
            nativeVariantStaticRenderer.GetSharedMaterials(currentNativeVariantStaticMaterials);
            if (!currentNativeVariantStaticMaterials.SequenceEqual(nativeVariantStaticMaterials)
                || currentNativeVariantStaticMaterials[nativeVariantStaticSlot] != source)
                throw new NotSupportedException("The authored equivalent-variant static slot lost its exact complete source Material array.");
        }

        private void ValidateNativeSkinnedVariantSource()
        {
            if (ReferenceEquals(nativeVariantSkinnedRenderer, null)) return;
            if (!nativeVariantSkinnedRenderer || !nativeVariantSkinnedMesh
                || nativeVariantSkinnedRenderer.sharedMesh != nativeVariantSkinnedMesh
                || nativeVariantSkinnedMesh.subMeshCount != nativeVariantSkinnedSubmeshCount
                || nativeVariantSkinnedSlot < 0 || nativeVariantSkinnedSlot >= nativeVariantSkinnedSubmeshCount
                || nativeVariantSkinnedRenderer.HasPropertyBlock())
                throw new NotSupportedException("The equivalent-variant skinned renderer lost its exact native mesh/submesh owner or acquired a property block.");
            nativeVariantSkinnedMaterials.Clear();
            nativeVariantSkinnedRenderer.GetSharedMaterials(nativeVariantSkinnedMaterials);
            if (nativeVariantSkinnedSlot >= nativeVariantSkinnedMaterials.Count || nativeVariantSkinnedMaterials[nativeVariantSkinnedSlot] != source)
                throw new NotSupportedException("The equivalent-variant skinned slot no longer contains its exact source Material.");
        }

        internal static void ValidateNativeMeshParticleLayout(PreviewMonoShaderContract contract)
        {
            var draw = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerDraw");
            if (!contract.HasNonInstancedViewer || !PreviewNativePerDrawPrefix.Matches(draw, 176,
                    PreviewNativePerDrawPrefix.Fields.ObjectToWorld | PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                || contract.Buffers.Where(buffer => buffer != draw).SelectMany(buffer => buffer.Fields).Any(field =>
                    field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams"))
                throw new NotSupportedException("Native mesh-particle probe requires the exact 176-byte Object0/Inverse64/WorldTransform144 UnityPerDraw prefix with no private aliases.");
        }

        private void ValidateOriginal2021NativeTrailOwner()
        {
            if (!contract.Original2021DiagnosticView || !nativeParticleDraw || !nativeTrailOnlyDraw) return;
            if (!source || source.shader != shader || !PreviewNativeParticleProfiles.TrailOnly(contract)
                || !contract.NativeMaterialOwner(source).HasValue
                || contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.Any(field => source.HasProperty(field.Name))
                || !source.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle))
                || Copy && !Copy.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Original-2021 native trails require their exact stored/native Material owner and unexposed native matrix prefix without a Material constant-buffer override.");
            contract.NativeMaterialColorCopy?.Validate();
        }

        private void ValidateOriginal2021NativeTrailEmitter()
        {
            if (!contract.HasSelectedOriginal2021NativeTrailCapability) return;
            if (!diagnosticInputs || !nativeParticleDraw || !nativeTrailOnlyDraw || !originalPlayerTrailRenderer)
                throw new NotSupportedException("The selected Original-2021 native trail emitter witness is unavailable.");
            var emitter = originalPlayerTrailRenderer.GetComponent<ParticleSystem>();
            PreviewOriginal2021NativeTrailCohort.RequireEmitterState(emitter
                && originalPlayerTrailRenderer.renderMode == ParticleSystemRenderMode.None && emitter.trails.enabled,
                originalPlayerTrailRenderer.enableGPUInstancing,
                originalPlayerTrailGpuInstancing);
        }

        private void ValidateNativeSchedulingPassState()
        {
            if ((contract.HasNonInstancedNativeTrailCapability || contract.HasNonInstancedNativeBillboardBodyTrailCapability
                    || contract.HasSelectedOriginal2021NativeTrailCapability
                    || nativeBillboardBodyTrailDraw && contract.HasNativeBillboardBodyTrailCompanionProfile)
                && (!source || source.enableInstancing != nativeTrailSourceInstancing))
                throw new NotSupportedException("The original native trail Material instancing capability changed; unregister before selecting another source profile.");
            if (contract.NativeScheduling == null) return;
            if (!source || source.shader != contract.NativeSchedulingSourceShader || !contract.NativeSchedulingShader
                || contract.NativeSchedulingShader.name != contract.NativeScheduling.NativeShaderName || !source.GetShaderPassEnabled("")
                || !source.GetShaderPassEnabled(contract.NativeScheduling.AuthoredPassName)
                || !source.GetShaderPassEnabled(contract.NativeLightMode) || Copy && (Copy.shader != contract.NativeSchedulingShader || !Copy.GetShaderPassEnabled("") || !Copy.GetShaderPassEnabled(contract.NativeLightMode) || !Copy.GetShaderPassEnabled(contract.NativeScheduling.AuthoredPassName)))
                throw new NotSupportedException("Private scheduling cannot reinterpret disabled authored/native pass entries; restore the exact source state and re-register.");
        }

        private void RefreshMaterial(CurrentBloomFogFrame vertexCameraBloomUpdate = null)
        {
            if (retired || !RequiresStructuralValidation && (!source || !Copy)) throw new ObjectDisposedException(nameof(PreviewMonoBindings));
            if (RequiresStructuralValidation)
            {
                if (!source || source.shader != shader) throw new NotSupportedException("The preview source Material/Shader identity changed; unregister and re-establish exact report identity.");
                contract.MaterialPassSelection?.Validate(source);
                if (contract.MaterialPassSelection?.RequiresDepthFreeAssociatedCameraSelection == true)
                    PreviewMaterialPassSet.RequireDepthFreeAssociatedCameraSelection(source, contract);
                contract.ValidateNativeVariantOwner(source);
                contract.ValidateNativeTrailNoShadowOwner(source);
                contract.ValidateNativeDepthPropertyOwner(source, Copy);
                contract.ValidateVertexBloomPropertyOwner(source, Copy);
                contract.ValidateSharedViewport0Owner(source, Copy);
                contract.NativeReflection?.Validate(contract, Copy);
                contract.CurrentUrpForward?.Validate(contract, Copy);
                contract.ValidatePairedGeometryOwner(source, Copy);
                contract.ValidateSourceControlGeometryOwner(source, Copy);
                contract.ValidateOriginalSpiCameraOwner(source, Copy);
                originalSpiCameraMesh?.Validate();
                contract.ValidateNamedGlobalTexturePropertyOwner(source, Copy);
                ValidateNativeMixedGroupSource();
                if (contract.NativeVariantSelection != null && Copy.shader != contract.NativeVariantShader)
                    throw new NotSupportedException("The owned equivalent-variant Material lost its exact private Shader.");
                ValidateCurrentSpiMonoDepthSource();
                ValidateOriginalSpiFeatureInputs();
                ValidateVertexCameraInputs();
                contract.NativeAuthoredCamera?.Validate(contract, source);
                if (contract.NativeAuthoredCamera != null && Copy.shader != contract.NativeAuthoredCamera.SubmissionShader)
                    throw new NotSupportedException("The native-authored camera submission lost its exact original/private Shader.");
                ValidateNamedGlobalCameraInputs(phase: "refresh-entry");
                ValidateTessellationSource();
                if (nativeStaticInstancingCapability && source.enableInstancing != nativeStaticSourceInstancing)
                    throw new NotSupportedException("The source static Material instancing capability changed; re-establish its complete non-instanced source proof.");
                contract.NativeMaterialColorCopy?.Validate();
                if ((legacyNativeParticleArrayDepth || legacyStaticArrayDepth || currentMonoLineArrayDepth) && !contract.NativeMaterialOwner(source).HasValue)
                    throw new NotSupportedException("The exact stored/native legacy depth Material owner is no longer live.");
                ValidateOriginal2021NativeTrailOwner();
                ValidateOriginal2021NativeTrailEmitter();
                ValidateNativeSchedulingPassState();
                nativeLineInputs?.Validate();
                nativeTrailInputs?.Validate();
                if (nativeStaticRendererDraw) ValidateNativeStaticRendererSource();
                if (contract.NativeMaterialGlobalsDiagnostic) ValidateNativeMaterialGlobals();
                if (MaterialProfile && source.enableInstancing && !contract.HasRetainedInstancingCapabilityProfile && !nativeStaticInstancingCapability && !preparedCaptureOrdinaryDispatch)
                    throw new NotSupportedException("Material camera-pass diagnostics require non-instanced original Materials and physical instance0.");
                if (nativeParticleCameraPassDraw && contract.Capture != null && source.enableInstancing && !retainedParticleCaptureInstancing)
                    throw new NotSupportedException("Native particle capture requires the original non-instanced Material and its resolved static source cohort.");
                nativePassProjection.Validate();
                if (contract.ParticleRole != null)
                {
                    if (!contract.ParticleRoleRenderer || !Copy || Copy.shader != contract.ParticleRoleShader
                        || source.enableInstancing && !(contract.HasNativeMixedParticleInstancingCapability || contract.HasNativeParticleRolePairInstancingCapability))
                        throw new NotSupportedException("The private native particle role lost its source/Shader/Material ownership.");
                }
                ValidatePreparedCaptureProbeBufferHandles();
                ValidatePreparedCaptureCameraHandles();
                foreach (var input in contract.Textures)
                {
                    if (contract.IsDisabledStaticVolume(input) || contract.PreparedCurrentProbe?.SkipsDisabledVolume(input) == true) continue;
                    if (contract.PreparedNamedCaptureReflection?.Supplies(input) == true)
                    { contract.PreparedNamedCaptureReflection.Validate(Copy); continue; }
                    if (contract.CurrentUrpForward != null && (input.Name == "unity_SpecCube0" || input.Name == "unity_SpecCube1"
                        || input.Name == "unity_ProbeVolumeSH" || input.Name == "_ScreenSpaceShadowmapTexture")) continue;
                    if (staticSceneCube != null || currentSceneReflectionInputs?.Supplies(input) == true || contract.SourceControlTextureUnread(input)) continue;
                    // The validated Sprite block owns these resources, overriding the source Material default.
                    if (nativeSpriteInputs?.SuppliesTexture(input) == true) continue;
                    if (input.CurrentCaptureArrayDepth != null) { ValidateCaptureArrayDepthInput(input); continue; }
                    if (IsUnexposedCaptureTexture(input)) continue;
                    if (input.UsesCurrentCameraArrayDepth)
                    {
                        if (!diagnosticInputs || input.Name != "_CameraDepthTexture" || input.Dimension != 5 || source.HasProperty(input.Name))
                            throw new NotSupportedException("Current camera array depth cannot replace an authored Material input.");
                        continue;
                    }
                    if (contract.CurrentBloomFog && (contract.VertexCamera != null || contract.CurrentUrpForward?.UsesCurrentBloomFog == true)
                        && input.Name == PreviewMonoShaderContract.BloomTextureName) continue;
                    if (contract.Original2021DiagnosticView && !source.HasProperty(input.Name))
                        throw new NotSupportedException("Original-2021 diagnostic preview requires the exact authored material texture " + input.Name + "; no native resource substitute is supplied.");
                    var texture = source.HasProperty(input.Name) ? source.GetTexture(input.Name) : null;
                    ValidateAuthoredTexture(input, texture);
                }
            }
            if (contract.PublishedCurrentRendererSlot is PreparedCurrentRendererSlot publication && publication.Owner.IsSkinned && publication.IsSealed)
            {
                // This explicit mode publishes the private Material as the live value
                // owner. The borrowed precursor supplies provenance, never a refresh.
                if (RequiresStructuralValidation)
                {
                    contract.PublishedCurrentRendererSlot.ValidateCopy();
                    foreach (var input in contract.Textures)
                        if (!(input.Name == "unity_SpecCube0" || input.Name == "unity_SpecCube1" || input.Name == "unity_ProbeVolumeSH"
                            || input.Name == "_ScreenSpaceShadowmapTexture"))
                            ValidateAuthoredTexture(input, Copy.HasProperty(input.Name) ? Copy.GetTexture(input.Name) : null);
                }
                return;
            }
            BeginNamedGlobalCopyRefresh();
            if (contract.PreparedNamedCaptureSlot?.RetainedPublication?.IsSealed == true)
            {
                ValidateRetainedCaptureLive();
                if (RequiresStructuralValidation) ValidateNativeMaterialPropertyCopy();
                return;
            }
            RecordNamedGlobalMutation("CopyPropertiesFromMaterial", null, false);
            if (staticCameraDepth || staticSceneCube != null || preparedMonoCaptureSlot != null || contract.PreparedNamedCaptureSlot != null || contract.VertexBloomProperty != null
                || contract.CurrentUrpForward?.UsesCurrentBloomFog == true
                || contract.NamedGlobalTextureProperty != null || contract.SharedViewport0?.ReflectionCubePropertySha256 != null
                || contract.ParticleRole?.DepthDeclaration != null || (legacyNativeParticleArrayDepth || currentMonoLineArrayDepth) && (contract.NativeScheduling?.CameraDepthMaterialPropertySha256 != null
                || contract.NativeDepthProperty != null))
            {
                // Full copying while the extended Shader is assigned replaces its
                // native texture table with the source table. Rebuild that table by
                // copying on the source Shader before returning to the private one.
                Copy.shader = shader;
                try { Copy.CopyPropertiesFromMaterial(source); }
                finally { Copy.shader = staticCameraDepth || staticSceneCube != null ? contract.NativeAuthoredCamera.SubmissionShader
                    : preparedMonoCaptureSlot != null ? preparedMonoCaptureSlot.MonoShader
                    : contract.PreparedNamedCaptureSlot != null ? contract.NativeStaticRoleShader
                    : contract.VertexBloomProperty != null ? contract.VertexBloomPropertyShader
                    : contract.CurrentUrpForward?.UsesCurrentBloomFog == true ? contract.CurrentUrpForward.PrivateShader
                    : contract.NamedGlobalTextureProperty != null ? contract.NamedGlobalTexturePropertyShader
                    : contract.SharedViewport0?.ReflectionCubePropertySha256 != null ? contract.SharedViewport0Shader
                    : contract.ParticleRole?.DepthDeclaration != null ? contract.ParticleRoleShader
                    : contract.NativeDepthPropertyShader ? contract.NativeDepthPropertyShader : contract.NativeSchedulingShader; }
                Copy.renderQueue = contract.UsesNativeUrpSceneColor ? EffectiveNativeQueue : source.rawRenderQueue;
            }
            else if (!ForwardValuesUnchanged()) Copy.CopyPropertiesFromMaterial(source);
            RecordNamedGlobalMutation("CopyPropertiesFromMaterial", null, true);
            // A property-sheet refresh can reset even a constant buffer whose
            // zero contents never need another upload.
            if (disabledVolume != null)
                Copy.SetConstantBuffer(Shader.PropertyToID(disabledVolume.Contract.Name), disabledVolume.Gpu, 0, disabledVolume.Contract.Bytes);
            RebindPreparedCaptureProbeBuffers();
            RebindPreparedCaptureCameraBuffers();
            // The property-sheet reset is intentional. Restore only previously owned
            // complete banks; the old handles were validated before the reset.
            if (contract.NamedGlobalTextureProperty != null)
                foreach (var buffer in buffers)
                {
                    RecordNamedGlobalMutation("SetConstantBuffer-refresh", buffer.Contract.Name, false);
                    Copy.SetConstantBuffer(Shader.PropertyToID(buffer.Contract.Name), buffer.Gpu, 0, buffer.Contract.Bytes);
                    ObserveNamedGlobalCameraBuffer(buffer.Contract.Name);
                    RecordNamedGlobalMutation("SetConstantBuffer-refresh", buffer.Contract.Name, true);
                }
            if (vertexCameraBloomUpdate != null) BindVertexCameraBloom(vertexCameraBloomUpdate);
            if (contract.ParticleRole != null)
                for (int pass = 0; pass < contract.ParticleRole.Tags.Count; pass++)
                    Copy.SetShaderPassEnabled(contract.ParticleRole.Tags[pass], source.GetShaderPassEnabled(contract.ParticleRole.SourceLightModes[pass]));
            if (contract.PreparedNamedCaptureSlot != null)
                Copy.SetShaderPassEnabled(contract.NativeLightMode, source.GetShaderPassEnabled(contract.LightMode));
            PreserveNativeVariantPassState(refresh: true);
            PreserveVertexBloomPassState(refresh: true);
            PreserveSharedViewport0State(refresh: true);
            PreserveNamedGlobalPassState(refresh: true);
            if (RequiresStructuralValidation) ValidateNativeMaterialPropertyCopy();
            if (RequiresStructuralValidation && !ReferenceEquals(nativeCaptureBrdf, null))
            {
                PreviewNativeCaptureBrdf.Validate(nativeCaptureBrdf);
            }
            if (nativeParticleDraw)
            {
                for (int pass = 0; pass < nativePassProjection.NativePrimaryPassCount; pass++)
                {
                    var mode = nativePassProjection.NativePrimaryMode(pass);
                    Copy.SetShaderPassEnabled(mode, source.GetShaderPassEnabled(mode));
                }
            }
            if (RequiresStructuralValidation && source.enableInstancing && (nativeParticleDraw && !(diagnosticInputs
                    && (nativeTrailOnlyDraw && (contract.HasNonInstancedNativeTrailCapability || contract.HasSelectedOriginal2021NativeTrailCapability)
                        || nativeBillboardBodyTrailDraw && contract.StoredShaderHasNoObjectInstancingPrograms
                            && PreviewNativeParticleProfiles.BillboardBodyTrailSlot(contract)))
                || nativeSkinnedDraw || !contract.HasNonInstancedViewer && contract.OriginalSpiInstancedCamera == null
                || !(contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing) || contract.OriginalSpsView && diagnosticInputs
                    || contract.HasRetainedInstancingCapabilityProfile || contract.NativeReflection != null || nativeStaticInstancingCapability
                    || retainedParticleCaptureInstancing
                    || preparedCaptureOrdinaryDispatch || HasPreparedMonoCaptureSourceCapability
                    || contract.UsesOriginalSpiNativeGlobals && contract.MaterialPassSelection?.RetainsSourceInstancingCapability == true
                    || nativeTrailOnlyDraw && (contract.HasNonInstancedNativeTrailCapability || contract.HasSelectedOriginal2021NativeTrailCapability)
                    || nativeBillboardBodyTrailDraw && contract.StoredShaderHasNoObjectInstancingPrograms
                        && PreviewNativeParticleProfiles.BillboardBodyTrailSlot(contract))))
                throw new NotSupportedException("Controlled preview does not provide original object-instancing semantics for Shader '"
                    + contract.Report.ShaderName + "', member '" + contract.Report.SerializedFile + "', PathID " + contract.Report.ShaderPathId + ".");
            // Each controlled command owns its Material copy. Preserve the source capability while selecting
            // its converted non-instanced variant on the owned copy; no instance bank or producer is supplied.
            RecordNamedGlobalMutation("viewer-configuration", null, false);
            Copy.enableInstancing = contract.OriginalSpiInstancedCamera != null;
            if (!RequiresStructuralValidation)
            {
                foreach (var local in preparedViewerKeywords) Copy.SetKeyword(in local, true);
            }
            else foreach (string keyword in ViewerKeywordNames())
            {
                var local = Copy.shader.keywordSpace.FindKeyword(keyword);
                if (!local.isValid) throw new NotSupportedException("The exact converted native Shader is missing " + keyword + ".");
                Copy.SetKeyword(in local, true);
            }
            if (RequiresStructuralValidation) foreach (string keyword in new[] { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" })
                if (!(contract.OriginalSpiInstancedCamera != null && keyword == "INSTANCING_ON")
                    && (source.IsKeywordEnabled(keyword) || contract.RequiredViewerKeywords.Contains(keyword))) throw new NotSupportedException("The controlled static MONO preview cannot select original " + keyword + " variants.");
            ConfigurePreparedMonoCaptureMaterial();
            ConfigureDirectionalAdditiveKeywords();
            nativeCameraSelection?.Configure();
            contract.NativeAuthoredCamera?.ConfigureMonoCopy(Copy, RequiresStructuralValidation);
            ConfigurePreparedForwardMaterial(); CurrentForwardInputs?.Rebind();
            RecordNamedGlobalMutation("viewer-configuration", null, true);
            if (contract.NativeReflection != null)
                Copy.SetShaderPassEnabled(contract.NativeLightMode, source.GetShaderPassEnabled(contract.NativeLightMode));
            foreach (var pair in controlledTextures)
            {
                if (optionalAudioInput != null && pair.Key == optionalAudioInput.Input.Name) continue;
                var authored = source.HasProperty(pair.Key) ? source.GetTexture(pair.Key) : null;
                Copy.SetTexture(pair.Key, authored ? authored : pair.Value);
            }
            if (MaterialInputProfile || contract.RequiresOptionalNativeGlobalTextureOwners)
            {
                // Keep both branches array-typed so Mono enumerates without an interface allocation.
                bool validateTextures = RequiresStructuralValidation;
                foreach (var input in validateTextures ? contract.Textures : preparedGlobalTextures)
                {
                    if (validateTextures)
                    {
                        if (!RefreshesGlobalTexture(input)) continue;
                        if (input.OptionalNativeGlobal) ValidateOptionalNativeGlobalTextureOwner(input);
                        else if (!contract.MaterialPassSelection.UnexposedInputs.Contains(input.Name))
                            throw new NotSupportedException("No exact stored-material absence proof exists for current global texture " + input.Name + ".");
                        RequireCaptureMaterialOwner(input.Name);
                    }
                    var native = Shader.GetGlobalTexture(input.Name);
                    bool optionalAudio = ResolveOptionalAudio(input, native, out var texture);
                    if (RequiresStructuralValidation) ValidateBorrowedTexture(input, texture);
                    if (optionalAudio && optionalAudioInput.UsesFallback)
                    { borrowedGlobalTextures.Remove(input.Name); borrowedGlobalTextureIds.Remove(input.Name); }
                    else
                    {
                        borrowedGlobalTextures[input.Name] = native;
                        borrowedGlobalTextureIds[input.Name] = native ? native.GetInstanceID() : 0;
                    }
                    // The stored optional-input proof owns an absent ShaderLab
                    // property. NativeOnly keeps the global binding effective.
                    if (input.OptionalNativeGlobal && !optionalAudioMaterialProperty) continue;
                    BeginNamedGlobalTextureAssignment(input.Name);
                    RecordNamedGlobalMutation("SetTexture-named-global", input.Name, false);
                    Copy.SetTexture(input.Name, texture);
                    RecordNamedGlobalMutation("SetTexture-named-global", input.Name, true);
                    if (optionalAudio && Copy.GetTexture(input.Name) != texture)
                        throw new OptionalAudioInputException("Optional AudioLink private texture binding changed before submission.", true);
                    if (RequiresStructuralValidation && (contract.Capture != null || contract.NamedGlobalCameraInputs?.Textures.Contains(input.Name) == true) && Copy.GetTexture(input.Name) != texture)
                        throw new NotSupportedException("The owned capture global texture binding changed before submission: " + input.Name + ".");
                    CompleteNamedGlobalTextureAssignment(input.Name);
                }
            }
            nativeSpriteInputs?.ApplyTo(Copy);
            if (RequiresStructuralValidation)
            {
                nativeLineInputs?.ValidateDelivery(Copy);
                nativeTrailInputs?.ValidateDelivery(Copy);
            }
            ValidateVariantInputs();
            CompleteNamedGlobalCopyRefresh();
        }

        internal void ValidateVariantInputs()
        {
            contract.PreparedCaptureOrdinaryDispatch?.ValidateCopy(contract, source, Copy);
            preparedMonoCaptureSlot?.ValidateCopy(Copy);
            if (!RequiresStructuralValidation) return;
            if (contract.PreparedNamedCaptureSlot != null)
            {
                contract.PreparedNativeStaticSlot?.ValidateSource();
                var slot = contract.PreparedNamedCaptureSlot;
                // Only this prepared read prefix shares the fresh source check.
                // Standalone operations, callbacks and Material refreshes validate again.
                slot.ValidateSource();
                contract.RequireUnmodifiedPreparedCaptureMaterialGroups(Copy);
                if (contract.PreparedCurrentProbe != null)
                {
                    contract.PreparedCurrentProbe.ValidateCopyAfterSource(Copy);
                    slot.ValidateCurrentProbeStateAfterSource();
                    ValidatePreparedCaptureProbeBufferHandles();
                }
                if (contract.PreparedCaptureCamera != null)
                {
                    contract.PreparedCaptureCamera.ValidateAfterSource(contract, Copy);
                    ValidatePreparedCaptureCameraHandles();
                }
                contract.PreparedNamedCaptureReflection?.ValidateAfterSourceAndProbe(Copy);
                if (!nativeStaticRendererDraw || !nativeRendererCaptureDraw || !Copy
                    || Copy.shader != contract.NativeStaticRoleShader || source.enableInstancing && !preparedCaptureOrdinaryDispatch || Copy.enableInstancing
                    || new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                        .Any(keyword => source.IsKeywordEnabled(keyword) || Copy.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword)))
                    throw new NotSupportedException("Prepared capture lost its complete private non-instanced native static owner.");
            }
            else
            {
                ValidatePreparedCaptureProbeInputs();
                ValidatePreparedCaptureCameraInputs();
                contract.PreparedNativeStaticSlot?.ValidateSource();
                contract.PreparedNamedCaptureReflection?.Validate(Copy);
            }
            contract.LegacyVertexCameraSelection?.Validate(contract, source, Copy, shader);
            ValidateNativeSkinnedVariantSource();
            ValidateNativeStaticVariantSource();
            if (contract.ParticleRole != null && (!contract.ParticleRoleRenderer || !Copy
                || Copy.shader != contract.ParticleRoleShader || Copy.enableInstancing
                || source.enableInstancing && !(contract.HasNativeMixedParticleInstancingCapability || contract.HasNativeParticleRolePairInstancingCapability)))
                throw new NotSupportedException("Native role submission lost its exact private non-instanced Shader/Material owner.");
            if (contract.ParticleRole != null && new[] { "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                .Any(keyword => source.IsKeywordEnabled(keyword) || Copy.IsKeywordEnabled(keyword) || Shader.IsKeywordEnabled(keyword)))
                throw new NotSupportedException("Native roles retain source GPU capability but require the exact converted non-object-instanced executable; active object/procedural/DOTS instancing has no producer.");
            if (retainedParticleCaptureInstancing && (!Copy || Copy.enableInstancing))
                throw new NotSupportedException("The paired particle capture Material must select its proved non-object-instanced pass.");
            if (retainPairedParticleGlobals && (!Copy || Copy.shader != shader
                || !source.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))
                || !Copy.GetConstantBuffer("$Globals").Equals(default(GraphicsBufferHandle))))
                throw new NotSupportedException("Paired particle capture requires the complete native Material bank without a constant-buffer override.");
            contract.ValidateNativeVariantOwner(source);
            contract.ValidateNativeTrailNoShadowOwner(source);
            contract.ValidateNativeDepthPropertyOwner(source, Copy);
            contract.ValidateVertexBloomPropertyOwner(source, Copy);
            contract.ValidateSharedViewport0Owner(source, Copy);
            contract.ValidatePairedGeometryOwner(source, Copy);
            contract.ValidateSourceControlGeometryOwner(source, Copy);
            contract.ValidateOriginalSpiCameraOwner(source, Copy);
            originalSpiCameraMesh?.Validate();
            contract.ValidateNamedGlobalTexturePropertyOwner(source, Copy);
            ValidateNativeMixedGroupSource();
            if (contract.NativeVariantSelection != null && (!Copy || Copy.shader != contract.NativeVariantShader || Copy.enableInstancing))
                throw new NotSupportedException("The equivalent-variant submission lost its exact owned non-instanced private Material.");
            PreserveNativeVariantPassState(refresh: false);
            PreserveVertexBloomPassState(refresh: false);
            PreserveSharedViewport0State(refresh: false);
            PreserveNamedGlobalPassState(refresh: false);
            if (contract.AssociatedCameraFeatureSelection)
            {
                if (contract.AssociatedCameraMaterialOwner == null || !contract.HasRetainedInstancingCapabilityProfile
                    || !Copy || Copy.enableInstancing)
                    throw new NotSupportedException("Associated camera features lost their exact stored/native owner or owned non-instanced submission.");
                contract.AssociatedCameraMaterialOwner.Validate();
                contract.AssociatedCameraColorCopy?.Validate();
            }
            if (nativeParticleMaterialGroups && (!Copy || Copy.enableInstancing))
                throw new NotSupportedException("Retained native trail groups require the owned non-instanced submission; the original source capability is unchanged.");
            if (nativeStaticInstancingCapability && (!source || source.enableInstancing != nativeStaticSourceInstancing || !Copy || Copy.enableInstancing))
                throw new NotSupportedException("The proved static source capability or owned non-instanced submission changed before drawing.");
            nativePassProjection.Validate();
            contract.MaterialPassSelection?.Validate(source);
            if (contract.MaterialPassSelection?.RequiresDepthFreeAssociatedCameraSelection == true)
                PreviewMaterialPassSet.RequireDepthFreeAssociatedCameraSelection(source, contract);
            ValidateCurrentSpiMonoDepthSource();
            ValidateOriginalSpiFeatureInputs();
            ValidateVertexCameraInputs();
            ValidateNamedGlobalCameraInputs(phase: "variant-inputs");
            ValidateTessellationSource();
            ValidateOriginal2021NativeTrailOwner();
            ValidateOriginal2021NativeTrailEmitter();
            ValidateNativeSchedulingPassState();
            nativeSpriteInputs?.ValidateDelivery(Copy);
            nativeLineInputs?.ValidateDelivery(Copy);
            nativeTrailInputs?.ValidateDelivery(Copy);
            if (!ReferenceEquals(nativeCaptureBrdf, null))
            {
                PreviewNativeCaptureBrdf.Validate(nativeCaptureBrdf);
            }
            ValidateDirectionalAdditiveKeywords();
            if (contract.OriginalSpiInstancedCamera != null && (!Copy || !Copy.enableInstancing || !Copy.IsKeywordEnabled("INSTANCING_ON")))
                throw new NotSupportedException("Original-SPI instanced submission requires its exact owned enabled Material and selected ordinary instance variant.");
            if (contract.OriginalSpiInstancedCamera == null && (nativeSkinnedDraw || inactiveInstanceBuffers.Count != 0 || contract.RequiresSingleViewDiagnostic) && (!contract.HasNonInstancedViewer
                || Copy.enableInstancing || Copy.IsKeywordEnabled("INSTANCING_ON") || Shader.IsKeywordEnabled("INSTANCING_ON")))
                throw new NotSupportedException("The selected instanced variant requires original instance buffers; no original producer is available.");
            foreach (var texture in inactiveLightmapTextures)
                if (Copy.IsKeywordEnabled("LIGHTMAP_ON") || Shader.IsKeywordEnabled("LIGHTMAP_ON"))
                    throw new NotSupportedException("The selected lightmap variant requires native texture " + texture.Name + "; no original lightmap provider is available.");
            foreach (var texture in inactiveShadowTextures)
                if (Copy.IsKeywordEnabled("SHADOWS_SCREEN") || Shader.IsKeywordEnabled("SHADOWS_SCREEN"))
                    throw new NotSupportedException("The selected shadow variant requires native texture " + texture.Name + "; no original shadow provider is available.");
        }

        private void ValidateTessellationSource()
        {
            if (contract.Tessellation == null) return;
            if (!diagnosticInputs || nativeStaticRendererDraw != contract.NativeRendererPropertyBlocks || !contract.Tessellation.Matches(contract))
                throw new NotSupportedException("Tessellation requires its unchanged selected stage proof and exact controlled static renderer route.");
            contract.ValidateTessellationGeometryOwner(source);
            foreach (var group in contract.Buffers.Where(buffer => buffer.Name == "UnityPerCamera"
                || buffer.Name == "UnityStereoGlobals" || buffer.Name == "UnityStereoEyeIndex"
                || contract.HasTessellationCurrentSceneSh && buffer.Name == "UnityLighting"))
                if (!source.GetConstantBuffer(group.Name).Equals(default(GraphicsBufferHandle))
                    || contract.NativeMaterialColorCopy != null
                        && !contract.NativeMaterialColorCopy.Original.GetConstantBuffer(group.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Tessellation current input has an original constant-buffer override: " + group.Name + ".");
        }

        private void ValidateCurrentSpiMonoDepthSource()
        {
            if (contract.CurrentSpiMonoDepth == null) return;
            if (!diagnosticInputs || !contract.CurrentSpiMonoDepth.Matches(contract))
                throw new NotSupportedException("Current SPI MONO inputs lost their exact selected source proof.");
            var original = contract.NativeMaterialColorCopy?.Original;
            foreach (var buffer in contract.Buffers)
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || original && !original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Current SPI MONO inputs cannot replace a source Material constant-buffer override: " + buffer.Name + ".");
        }

        private void ValidateField(string bufferName, PreviewMonoShaderContract.Field field)
        {
            if (HasDirectionalAdditive && (contract.SourceControlFieldUnread(bufferName, field) || contract.SourceControlDirectionalField(bufferName, field)))
            {
                if (source.HasProperty(field.Name)) throw new NotSupportedException("Current additive scene input cannot replace an authored Material property: " + field.Name + ".");
                return;
            }

            if (contract.OriginalSpiFeatureSelection && (field.UnconsumedVarying || field.UnreadByProgram)) return;
            if (field.RequiresUnreadProof) return;
            if ((field.UnconsumedVarying || field.UnreadByProgram) && !source.HasProperty(field.Name)) return;
            if (bufferName == "UnityFog" && contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyFogDrawProducer"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex))
                throw new NotSupportedException("The selected fog field requires its unavailable original draw producer: " + bufferName + "/" + field.Name + ".");
            if (contract.IsLegacySceneVector(bufferName, field) && !source.HasProperty(field.Name)) return;
            if (contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly == true && field.Name == "unity_OrthoParams")
            {
                if (bufferName != "UnityPerCamera" || field.Offset != 112 || field.Type != 0 || field.Rows != 0
                    || field.Components != 4 || field.Count != 1 || field.ArraySize != 0 || source.HasProperty(field.Name))
                    throw new NotSupportedException("Conditional orthographic mode requires its exact unexposed current-camera w-only field.");
                materialInputSources[field.Name] = "Exact current owning camera orthographic flag in w; unchanged source/added xyz proved unread";
                return;
            }
            if ((contract.VertexCamera != null || contract.SourceControlGeometry?.ConditionalInputs?.WorldTransformParametersWOnly == true)
                && field.Name == "unity_WorldTransformParams")
            {
                if (contract.VertexCamera != null && !contract.VertexCamera.Matches(contract)
                    || bufferName != "UnityPerDraw" || field.Offset != 144
                    || field.Type != 0 || field.Rows != 0 || field.Components != 4 || field.Count != 1 || field.ArraySize != 0)
                    throw new NotSupportedException("Vertex determinant sign requires its exact source/added w-only Float32 draw field.");
                materialInputSources[field.Name] = "Exact current owning draw determinant sign in w; source/added xyz and padding proved unread";
                return;
            }
            if (contract.VertexCamera != null && contract.CurrentBloomFog && (field.Name == PreviewMonoShaderContract.BloomEyeName
                || field.Name == PreviewMonoShaderContract.BloomRatioName || PreviewMonoShaderContract.BloomFogValueNames.Contains(field.Name)))
            {
                ValidateMaterialProfileField(field); return;
            }
            if (contract.Capture != null)
            {
                if (field.Name == "unity_WorldTransformParams")
                {
                    if (bufferName != "UnityPerDraw" || field.Type != 0 || field.Rows != 0 || field.Components != 4
                        || field.Count != 1 || field.ArraySize != 0 || source.HasProperty(field.Name))
                        throw new NotSupportedException("Capture object-transform parameters require the unexposed Float32x4 per-draw input.");
                    materialInputSources[field.Name] = "Current renderer transform determinant sign in w; reserved xyz zero";
                    return;
                }
                bool stereoInverseView = field.Name == "unity_StereoMatrixInvV";
                bool matrix = stereoInverseView || field.Name == "unity_MatrixV" || field.Name == "unity_MatrixInvV" || field.Name == "unity_MatrixVP";
                bool texel = field.Name == captureTexelSizeName;
                if (matrix || texel)
                {
                    bool privateGeneratedTexel = texel && contract.Capture.StoredUnexposedInputs.Contains(field.Name)
                        && contract.Textures.Any(input => input.Name == contract.Capture.TextureName && IsUnexposedCaptureTexture(input));
                    if (field.Type != 0 || field.Count != (stereoInverseView ? 2 : 1) || field.ArraySize != (stereoInverseView ? 2 : 0)
                        || field.Components != 4 || field.Rows != (matrix ? 4 : 0)
                        || source.HasProperty(field.Name) && !privateGeneratedTexel)
                        throw new NotSupportedException("Unsupported current capture input layout or authored override: " + field.Name + ".");
                    return;
                }
                if (IsDiagnosticBuffer(bufferName) && !IsCurrentInput(field.Name, true) && !MaterialInputProfile)
                    throw new NotSupportedException("Current capture has no provider for " + bufferName + "/" + field.Name + ".");
            }
            if (contract.IsStaticProjection(bufferName, field))
            {
                if (source.HasProperty(field.Name)) throw new NotSupportedException("Static projection requires the current camera to own the projection.");
                return;
            }
            if (staticSceneCube != null && contract.IsStaticSceneDecode(bufferName, field))
            {
                materialInputSources[field.Name] = "HDR decode of the selected scene reflection cube.";
                return;
            }
            if (staticCameraDepth && contract.IsStaticDepthViewMatrix(bufferName, field))
            {
                if (source.HasProperty(field.Name))
                    throw new NotSupportedException("Static depth cannot replace an authored camera matrix: " + field.Name);
                materialInputSources[field.Name] = "Current eye view inverse with the original matrix's camera-space convention";
                return;
            }
            if (contract.OriginalSpsView && contract.Capture == null && field.Name == "unity_StereoMatrixP")
            {
                if (!diagnosticInputs || !PreviewMonoShaderContract.IsOriginalSpsProjectionLayout(contract, bufferName, field)
                    || source.HasProperty(field.Name)
                    || MaterialProfile && !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                    throw new NotSupportedException("Preserved-SPS projection requires the exact unexposed current-camera matrix array in its complete original view layout.");
                materialInputSources[field.Name] = "Current RenderGraph camera GPU projection with actual target flip and jitter; preserved SPS matrix-array address; original source view bits remain unfulfilled";
                return;
            }
            if (contract.OriginalSpsView && contract.Capture == null && field.Name == "unity_StereoMatrixInvV")
            {
                if (!diagnosticInputs || !PreviewMonoShaderContract.IsOriginalSpsInverseViewLayout(contract, bufferName, field)
                    || source.HasProperty(field.Name)
                    || MaterialProfile && !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                    throw new NotSupportedException("Preserved-SPS inverse view requires the exact unexposed current-camera matrix array in its complete original view layout.");
                materialInputSources[field.Name] = "Inverse of each actual current RenderGraph camera view; preserved SPS matrix-array address; original source view bits remain unfulfilled";
                return;
            }
            bool authoredLight = (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0") && source.HasProperty(field.Name);
            if (MaterialProfile && (field.Name == "unity_StereoMatrixP" || field.Name == "unity_StereoMatrixInvV"
                || field.Name == "unity_StereoCameraInvProjection"))
            {
                if (!diagnosticInputs || !IsMaterialCameraMatrixLayout(contract, bufferName, field)
                    || source.HasProperty(field.Name) || !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                    throw new NotSupportedException("Material camera-pass diagnostics require the exact converted current-camera matrix bank and absent authored override: " + field.Name + ".");
                materialInputSources[field.Name] = field.Name == "unity_StereoMatrixP"
                    ? "Current RenderGraph camera GPU projection with actual target flip and jitter; current native view"
                    : field.Name == "unity_StereoMatrixInvV"
                        ? "Inverse of current RenderGraph camera view matrix; current native view"
                        : "Inverse of current RenderGraph camera source projection before GPU target/depth remapping; current native camera";
                return;
            }
            if (IsCurrentInput(field.Name, contract.OriginalSpsView || contract.Capture != null) && !authoredLight)
            {
                bool matrix = field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_StereoMatrixV" || field.Name == "unity_StereoMatrixVP";
                if ((matrix ? field.Rows != 4 || field.Components != 4 : field.Rows != 0)
                    || ((field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0") && field.Components != 4)
                    || (field.Name.StartsWith("unity_Stereo", StringComparison.Ordinal) && field.Count != 2)
                    || (!field.Name.StartsWith("unity_Stereo", StringComparison.Ordinal) && field.Count != 1))
                    throw new NotSupportedException("Current preview input has an unsupported array layout: " + field.Name);
                return;
            }
            if (MaterialInputProfile)
            {
                ValidateMaterialProfileField(field); return;
            }
            if ((contract.Original2021DiagnosticView || contract.HasTessellationCurrentSceneSh || contract.UsesStaticSceneSh || contract.SourceControlGeometry != null) && PreviewCurrentSceneShInputs.IsCoefficient(field.Name))
            {
                if (nativeParticleDraw)
                    throw new NotSupportedException("Original-2021 native trails have no per-emitter SH provider; current-scene SH remains restricted to its registered MeshRenderer owner.");
                if (currentSceneShInputs == null) currentSceneShInputs = new PreviewCurrentSceneShInputs(source);
                currentSceneShInputs.AddField(bufferName, contract.Buffers.Single(buffer => buffer.Name == bufferName).Bytes, field);
                materialInputSources[field.Name] = "Current scene ambient/classic renderer probe; installed SRP SHCoefficients packing; preserved source address";
                return;
            }
            if (contract.Original2021DiagnosticView && IsDiagnosticBuffer(bufferName) && !authoredLight)
                throw new NotSupportedException("Original-2021 diagnostic preview has no native provider for " + bufferName + "/" + field.Name + ".");
            if (IsDiagnosticBuffer(bufferName) && !authoredLight)
            {
                if (!diagnosticInputs) throw new NotSupportedException("Explicit diagnostic native inputs are required for " + bufferName + "/" + field.Name + ".");
                diagnosticFields.Add(bufferName + "/" + field.Name); return;
            }
            if (RegisterNativeTextureTexelSize(bufferName, field)) return;
            if (field.Rows != 0 || field.Count != 1) throw new NotSupportedException("Authored matrix/array material fields need an original provider: " + field.Name);
            string property = field.Name.EndsWith("_ST", StringComparison.Ordinal) ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
            if (!source.HasProperty(property)) throw new NotSupportedException("The source material does not expose required authored field " + field.Name + "; no substitute value is supplied.");
        }
        internal static bool IsMaterialCameraMatrixLayout(PreviewMonoShaderContract contract, string bufferName, PreviewMonoShaderContract.Field field)
            => contract.MaterialPassSelection != null && contract.HasNonInstancedViewer && !contract.OriginalSpsView
                && !contract.Original2021DiagnosticView && bufferName == "UnityStereoViewBuffer"
                && contract.Buffers.Count(buffer => buffer.Name == bufferName && buffer.Bytes == 1056 && !buffer.DeferredOriginalInstancing) == 1
                && field.Type == 0 && field.Rows == 4 && field.Components == 4 && field.Count == 2 && field.ArraySize == 2
                && (field.Name == "unity_StereoMatrixP" && field.Offset == 0
                    || field.Name == "unity_StereoMatrixInvV" && field.Offset == 384
                    || field.Name == "unity_StereoCameraInvProjection" && field.Offset == 128);

        private int PropertyIndex(string name)
        {
            return NativeProperties.GetIndex(name);
        }

        // Build the immutable Shader property map only for a profile that reads native property metadata.
        private PreviewNativeShaderPropertyLookup NativeProperties
        {
            get
            {
                if (nativeProperties == null) nativeProperties = new PreviewNativeShaderPropertyLookup(shader);
                return nativeProperties;
            }
        }

        private void ValidateMaterialProfileField(PreviewMonoShaderContract.Field field)
        {
            if (contract.CurrentBloomFog && (field.Name == PreviewMonoShaderContract.BloomEyeName || field.Name == PreviewMonoShaderContract.BloomRatioName
                || PreviewMonoShaderContract.BloomFogValueNames.Contains(field.Name)))
            {
                materialInputSources[field.Name] = "Observed final current-camera Bloom publication; source scalar uses the proved symmetric horizontal eye correction";
                return;
            }
            if (contract.SinglePassNativeInputs && field.Name == "_DirectionalLightColors")
            {
                RequireSinglePassNativeArray(field);
                if (source.HasProperty(field.Name) || !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                    throw new NotSupportedException("The single-pass native vector array requires its exact stored-owner absence proof.");
                materialInputSources[field.Name] = "Current native Shader.GetGlobalVectorArray Float32x4[5]; original provider/bits unfulfilled";
                return;
            }
            if (field.ArraySize != 0 || field.Count != 1 || field.Rows != 0 && (field.Rows != 4 || field.Components != 4) || field.Type != 0 && !(field.Type == 1 && field.Rows == 0 && field.Components == 1))
                throw new NotSupportedException("Material camera-pass diagnostics do not provide this exact scalar/vector/matrix layout: " + field.Name + ".");
            if (HasCaptureArrayDepth && field.Name == "_CameraDepthTexture_TexelSize")
            {
                RequireCurrentDepthTexelSizeField(field);
                ValidateCaptureArrayDepthInput(contract.Textures.Single(input => input.CurrentCaptureArrayDepth != null));
                if (!contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name) || !IsStoredCaptureGlobal(field.Name))
                    throw new NotSupportedException("Current depth texel size requires exact stored-owner input absence.");
                materialInputSources[field.Name] = "Actual resolved current-camera depth dimensions; equal depth/color origins require no extra Y inversion; refreshed before the same draw's constant-buffer upload";
                return;
            }
            if (TryTexelSizeProperty(field, out var textureName))
            {
                var texture = source.GetTexture(textureName);
                if (!texture)
                {
                    if (RequiresCurrentSpsDepth && textureName == "_CameraDepthTexture"
                        || contract.MaterialTextureDefaults == null || !contract.MaterialTextureDefaults.TryGetValue(textureName, out var input)
                        || !contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name))
                        throw new NotSupportedException("Generated texel size has no exact stored shader-default declaration: " + textureName + ".");
                    int index = PropertyIndex(textureName);
                    RequireNativeGeneratedTexelSizeDefault(input, field, shader.GetPropertyType(index), shader.GetPropertyTextureDimension(index),
                        shader.GetPropertyTextureDefaultName(index), source.HasProperty(field.Name));
                    nativeTexelSizeDefaults.Add(field.Name, input);
                    nativeTexelSizeRegistrationWords.Add(field.Name, ReadNativeGeneratedTexelSize(field.Name));
                    materialInputSources[field.Name] = "Exact current Material.GetVector generated texel-size words; null declared shader default retained; resource dimensions not inferred";
                    return;
                }
                if (texture.width <= 0 || texture.height <= 0) throw new NotSupportedException("Generated texel size needs the exact available authored texture: " + textureName + ".");
                texelSizeTextures[field.Name] = texture;
                materialInputSources[field.Name] = "Exact authored texture dimensions; refreshed each upload"; return;
            }
            if (field.Name.EndsWith("_ST", StringComparison.Ordinal) && source.HasProperty(field.Name.Substring(0, field.Name.Length - 3)))
            {
                if (field.Type != 0 || field.Rows != 0 || field.Count != 1 || field.Components != 4 || shader.GetPropertyType(PropertyIndex(field.Name.Substring(0, field.Name.Length - 3))) != ShaderPropertyType.Texture)
                    throw new NotSupportedException("Authored texture transform has an unsupported exact layout: " + field.Name + ".");
                materialInputSources[field.Name] = "Exact authored texture scale/offset"; return;
            }
            if (!source.HasProperty(field.Name) || IsStoredCaptureGlobal(field.Name))
            {
                if (!contract.MaterialPassSelection.UnexposedInputs.Contains(field.Name)) throw new NotSupportedException("No exact stored-material absence proof exists for current global input " + field.Name + ".");
                RequireCaptureMaterialOwner(field.Name);
                materialInputSources[field.Name] = "Current native Shader.GetGlobal" + (field.Rows == 4 ? "Matrix" : field.Type == 1 ? "Integer" : field.Components == 1 ? "Float" : "Vector") + "; original provider/bits unfulfilled";
                return;
            }
            var type = shader.GetPropertyType(PropertyIndex(field.Name));
            if (field.Type == 1)
            {
                if (type == ShaderPropertyType.Int) materialInputSources[field.Name] = "Native Integer property; exact GetInteger Int32 word";
                else if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range)
                {
                    RequirePositiveZero(source.GetFloat(field.Name), field.Name);
                    materialInputSources[field.Name] = "Float-backed Int32 positive-zero-only diagnostic; nonzero and negative zero rejected; original nonzero encoding unproved";
                }
                else throw new NotSupportedException("Int32 input does not have an exact scalar native property: " + field.Name + ".");
                return;
            }
            bool scalar = field.Rows == 0 && field.Components == 1 && (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range);
            bool vector = field.Rows == 0 && field.Components > 1 && (type == ShaderPropertyType.Vector || type == ShaderPropertyType.Color);
            if (!scalar && !vector) throw new NotSupportedException("Authored native property type differs from compiled input: " + field.Name + ".");
            materialInputSources[field.Name] = "Exact authored native material property";
        }

        internal static void RequireSinglePassNativeArray(PreviewMonoShaderContract.Field field)
        {
            if (field.Name != "_DirectionalLightColors" || field.Type != 0 || field.Offset < 0 || field.Offset % 16 != 0 || field.Components != 4
                || field.Rows != 0 || field.Count != 5 || field.ArraySize != 5)
                throw new NotSupportedException("The single-pass diagnostic requires a metadata-qualified native Float32x4[5] directional-color array.");
        }
        private static Vector4[] ReadSinglePassNativeArray(PreviewMonoShaderContract.Field field)
        {
            RequireSinglePassNativeArray(field);
            var values = Shader.GetGlobalVectorArray(field.Name);
            if (values == null || values.Length != 5)
                throw new NotSupportedException("Current native Shader.GetGlobalVectorArray requires exactly five source vectors for " + field.Name + "; the current provider/array is unavailable.");
            return values;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Int32Word
        {
            [FieldOffset(0)] internal int Integer;
            [FieldOffset(0)] internal float Word;
        }
        private static float IntegerWord(int value) => new Int32Word { Integer = value }.Word;
        private static void RequirePositiveZero(float value, string name)
        {
            if (new Int32Word { Word = value }.Integer != 0)
                throw new NotSupportedException("Float-backed Int32 input requires positive zero until native nonzero encoding is proved: " + name + ".");
        }
        internal void ValidateMaterialProfileInputs()
        {
            ValidateOptionalAudioSnapshot();
            if (!RequiresStructuralValidation) return;
            contract.ValidateNativeTrailNoShadowOwner(source);
            ValidateOriginalSpiFeatureInputs(submission: true);
            ValidateVertexCameraInputs(submission: true);
            ValidateNamedGlobalCameraInputs(submission: true, phase: "submission");
            staticPropertyInputs?.ValidateSnapshot();
            if (nativeStaticRendererDraw) ValidateNativeStaticRendererSource();
            contract.MaterialPassSelection?.Validate(source);
            if (contract.MaterialPassSelection?.RequiresDepthFreeAssociatedCameraSelection == true)
                PreviewMaterialPassSet.RequireDepthFreeAssociatedCameraSelection(source, contract);
            if (contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                || contract.UsesNativeAuthoredMaterialGroups || contract.NativeVariantSelection != null) ValidateNativeMaterialPropertyCopy();
            else if (contract.NativeMaterialGlobalsDiagnostic) ValidateNativeMaterialGlobals();
            if (MaterialInputProfile && nativeMaterialGlobalsProbe && !CanUseNativeMaterialGlobalsProbe(source, contract))
                throw new NotSupportedException("Native material-$Globals probe source identity/default-texture profile changed before submission; re-register its exact current profile.");
            foreach (var pair in borrowedGlobalTextures)
            {
                var input = contract.Textures.Single(value => value.Name == pair.Key);
                if (input.OptionalNativeGlobal) ValidateOptionalNativeGlobalTextureOwner(input);
                var current = Shader.GetGlobalTexture(pair.Key);
                if ((current ? current.GetInstanceID() : 0) != borrowedGlobalTextureIds[pair.Key] || !ReferenceEquals(pair.Value, null) && !pair.Value)
                    throw new NotSupportedException("Current native global texture identity changed before camera-pass submission: " + pair.Key + ".");
                ValidateBorrowedTexture(input, current);
            }
            foreach (var pair in nativeTextureTexelSizes)
                if (pair.Value.UploadedFrame != Time.frameCount || !SameWords(ReadNativeTextureTexelSize(pair.Key, pair.Value), pair.Value.Uploaded))
                    throw new NotSupportedException("Generated native texel-size words changed after this draw's upload: " + pair.Key + ".");
            if (!MaterialInputProfile) return;
            foreach (var pair in uploadedGlobalValues)
                if (!SameWords(ReadGlobalValue(pair.Key), pair.Value))
                    throw new NotSupportedException("Current native global value changed before camera-pass submission: " + pair.Key.Name + ".");
            foreach (var pair in uploadedGlobalArrays)
            {
                var current = ReadSinglePassNativeArray(pair.Key);
                if (!current.Zip(pair.Value, SameWords).All(same => same))
                    throw new NotSupportedException("Current native global vector array changed before camera-pass submission: " + pair.Key.Name + ".");
            }
            foreach (var pair in uploadedGlobalMatrices)
                if (!SameWords(Shader.GetGlobalMatrix(pair.Key.Name), pair.Value))
                    throw new NotSupportedException("Current native global matrix changed before camera-pass submission: " + pair.Key.Name + ".");
            foreach (var pair in nativeTexelSizeValues)
                if (Copy.GetTexture(nativeTexelSizeDefaults[pair.Key].Name) || !SameWords(ReadNativeGeneratedTexelSize(pair.Key), pair.Value))
                    throw new NotSupportedException("Native generated texel-size words or the retained null default changed before camera-pass submission: " + pair.Key + ".");
            foreach (var pair in texelSizeTextures)
            {
                string textureName = pair.Key.Substring(0, pair.Key.Length - 10);
                if (!pair.Value || source.GetTexture(textureName) != pair.Value || texelSizeValues.TryGetValue(pair.Key, out var size) && !size.Equals(new Vector4(1f / pair.Value.width, 1f / pair.Value.height, pair.Value.width, pair.Value.height))) throw new NotSupportedException("Authored texel-size texture identity changed before camera-pass submission: " + textureName + ".");
            }
        }
        private static bool SameWords(Vector2 first, Vector2 second)
            => SameWords(new Vector4(first.x, first.y, 0, 0), new Vector4(second.x, second.y, 0, 0));
        private static bool SameWords(Vector4 first, Vector4 second)
        {
            for (int i = 0; i < 4; i++) if (new Int32Word { Word = first[i] }.Integer != new Int32Word { Word = second[i] }.Integer) return false;
            return true;
        }
        private static bool SameWords(Matrix4x4 first, Matrix4x4 second)
        {
            for (int i = 0; i < 16; i++) if (new Int32Word { Word = first[i] }.Integer != new Int32Word { Word = second[i] }.Integer) return false;
            return true;
        }
        private static Vector4 ReadGlobalValue(PreviewMonoShaderContract.Field field)
            => field.Type == 1 ? new Vector4(IntegerWord(Shader.GetGlobalInteger(field.Name)), 0, 0, 0)
                : field.Components == 1 ? new Vector4(Shader.GetGlobalFloat(field.Name), 0, 0, 0) : Shader.GetGlobalVector(field.Name);

        internal static bool IsCurrentInput(string name, bool originalSpsView = false)
            => name == "unity_ObjectToWorld" || name == "unity_WorldToObject" || name == "unity_StereoMatrixV"
                || name == "unity_StereoMatrixVP" || originalSpsView && name == "unity_StereoScaleOffset" || name == "unity_StereoWorldSpaceCameraPos" || name == "_WorldSpaceCameraPos"
                || name == "_Time" || name == "_SinTime" || name == "_CosTime" || name == "unity_DeltaTime"
                || name == "_LightColor0" || name == "_WorldSpaceLightPos0"
                || name == "_ProjectionParams" || name == "_ScreenParams" || name == "_ZBufferParams" || name == "unity_OrthoParams";
        internal static bool IsDiagnosticBuffer(string name)
            => name.StartsWith("Unity", StringComparison.Ordinal) || name.StartsWith("_ShaderConversion_", StringComparison.Ordinal);

        internal static bool CanSupportLayout(PreviewMonoShaderContract contract, bool diagnosticInputs, out string reason)
        {
            reason = null;
            if (contract.RequiresSingleViewDiagnostic && !diagnosticInputs)
            {
                reason = "The preserved original source layout requires explicit diagnostic camera inputs; original source providers remain unavailable.";
                return false;
            }
            if (diagnosticInputs) return true;
            foreach (var buffer in contract.Buffers)
                foreach (var field in buffer.Fields)
                    if (IsDiagnosticBuffer(buffer.Name) && !IsCurrentInput(field.Name, contract.OriginalSpsView))
                    {
                        reason = "Explicit diagnostic native inputs are required for " + buffer.Name + "/" + field.Name + ".";
                        return false;
                    }
            return true;
        }

        private int preparedCurrentStockCrc, preparedCurrentStockCopyCrc;
        internal void PrepareCurrentTransparentStockMaterial()
        {
            if (contract.CurrentUrpForward?.UsesTransparentStock != true || NativeReflectionInputs == null || CurrentForwardInputs == null)
                throw new NotSupportedException("An exact static transparent current-forward owner is required.");
            RefreshMaterial(); CurrentForwardInputs.Rebind();
            if (RequiresStructuralValidation)
            { preparedCurrentStockCrc = source.ComputeCRC(); preparedCurrentStockCopyCrc = Copy.ComputeCRC(); }
        }
        internal void ValidateCurrentTransparentStockMaterial()
        {
            if (!RequiresStructuralValidation) return;
            contract.CurrentUrpForward.Validate(contract, Copy);
            contract.CurrentUrpForward.ValidateTransparentPublication(Copy, contract.PublishedCurrentRendererSlot != null);
            if (!source || source.ComputeCRC() != preparedCurrentStockCrc
                || contract.PublishedCurrentRendererSlot != null && Copy.ComputeCRC() != preparedCurrentStockCopyCrc)
                throw new NotSupportedException("The transparent current Material changed after native list preparation.");
            NativeReflectionInputs.Validate();
        }
        internal void UploadCurrentTransparentStock(CommandBuffer command, UniversalCameraData camera, bool flipped)
        {
            ValidateCurrentTransparentStockMaterial(); NativeReflectionInputs.Upload(camera);
            CurrentForwardInputs.Upload(command, camera, flipped);
            UploadCount++; LastUploadWasTwoEye = true; LastQueuedFrame = Time.frameCount;
        }

        private int preparedNativeStockCrc;
        internal void PrepareNativeStockMaterial()
        {
            if (!contract.HasNativeStaticRole || !nativeStaticRendererDraw)
                throw new NotSupportedException("Only the exact nullable stock carrier can prepare native Material state before list creation.");
            RefreshMaterial();
            foreach (var buffer in buffers)
            {
                Copy.SetConstantBuffer(Shader.PropertyToID(buffer.Contract.Name), buffer.Gpu, 0, buffer.Contract.Bytes);
                ObserveNamedGlobalCameraBuffer(buffer.Contract.Name);
            }
            if (RequiresStructuralValidation) preparedNativeStockCrc = source.ComputeCRC();
        }
        internal void PrepareNativeStockCaptureMaterial(UniversalCameraData camera, int width, int height, Texture capture)
        {
            if (!contract.HasNativeStaticRole || !nativeStaticRendererDraw
                || !nativeRendererCaptureDraw || RequiresStructuralValidation && !PreviewMonoShaderContract.HasNullableStaticCaptureGroups(contract))
                throw new NotSupportedException("Native stock capture preparation needs its complete nullable native group and separate capture owner.");
            PrepareNativeRoleMaterial(camera, width, height, capture, null);
            if (RequiresStructuralValidation) preparedNativeStockCrc = source.ComputeCRC();
        }
        internal void ValidateNativeStockCaptureMaterial(UniversalCameraData camera, Texture capture)
        {
            ValidateNativeRolePrepared(camera, null); ValidateNativeRoleCapture(capture);
            if (currentIndirectSpecularInputs != null && LastQueuedFrame == Time.frameCount)
            {
                currentIndirectSpecularInputs.ValidateDelivery(contract.NativeStaticRoleRenderer, contract.NativeStaticRoleSlot, camera.camera);
                ValidatePreparedIndirectSpecularBufferHandles();
            }
        }
        internal void Upload(CommandBuffer command, UniversalCameraData camera, bool flipped, Matrix4x4 transform,
            Vector4 currentMainLightColor, Vector4 currentMainLightPosition, int captureWidth = 0, int captureHeight = 0, Matrix4x4? rendererWorldToObject = null,
            Renderer renderer = null, int materialSlot = -1, Texture currentDepth = null, bool depthColorOriginsMatch = false,
            RenderTexture currentColorAttachment = null, bool nativeStockMaterialPrepared = false, long pairedCameraExecution = 0)
        {
            if (retired) throw new ObjectDisposedException(nameof(PreviewMonoBindings));
            if (contract.UsesControlledPairedAttachments && SharedViewport0Camera?.MatchesExecution(pairedCameraExecution) != true
                || contract.HasXrNativeArrayRoute && XrNativeArrayCamera?.MatchesExecution(pairedCameraExecution) != true)
                throw new NotSupportedException("Camera upload has no witness for the recorded graph execution.");
            mainLightColor = currentMainLightColor; mainLightPosition = currentMainLightPosition;
            CurrentBloomFogFrame vertexCameraBloomUpdate = null;
            if (contract.VertexCamera != null)
            {
                if (bloomFrame == null || bloomFrame.Frame != Time.frameCount || !ReferenceEquals(bloomFrame.Camera, camera))
                    throw new NotSupportedException("Current Vertex bloom inputs were not observed before this camera's upload.");
                vertexCameraBloomUpdate = bloomFrame;
            }
            if (nativeStockMaterialPrepared)
            {
                if (!contract.HasNativeStaticRole || !nativeStaticRendererDraw
                    || RequiresStructuralValidation && source.ComputeCRC() != preparedNativeStockCrc)
                    throw new NotSupportedException("Stock carrier source Material changed after native list preparation.");
                ValidateVariantInputs();
                if (contract.Capture != null) ValidateNativeRolePrepared(camera, null);
            }
            else if (contract.ParticleRole != null || contract.PreparedNamedCaptureSlot != null) ValidateNativeRolePrepared(camera, currentDepth);
            else RefreshMaterial(vertexCameraBloomUpdate);
            if (NativeReflectionInputs != null)
            {
                NativeReflectionInputs.Upload(camera);
                CurrentForwardInputs?.Upload(command, camera, flipped, contract.CurrentBloomFog ? bloomFrame : null);
                UploadCount++; LastUploadWasTwoEye = MonoCameraInputs == null; LastQueuedFrame = Time.frameCount;
                return;
            }
            if (contract.UsesStaticMainLightColor) Copy.SetVector(staticLightColorId, currentMainLightColor);
            if (contract.HasLegacyFogEndpoints)
            {
                // URP has no matching legacy endpoint vectors. Use the current
                // linear range, or the visible range when fog is disabled.
                bool fog = RenderSettings.fog;
                float start = fog ? RenderSettings.fogStartDistance : 0f;
                float end = fog ? RenderSettings.fogEndDistance : camera.camera.farClipPlane;
                if (!(end > start)) { start = 0f; end = camera.camera.farClipPlane; }
                Copy.SetVector(fogStartId, new Vector4(start, 0, 0, 0));
                Copy.SetVector(fogEndId, new Vector4(end, 0, 0, 0));
            }
            if (contract.CurrentBloomFog && contract.VertexCamera == null)
            {
                if (bloomFrame == null || bloomFrame.Frame != Time.frameCount || !ReferenceEquals(bloomFrame.Camera, camera))
                    throw new NotSupportedException("Current bloom inputs were not observed before this camera's upload.");
                Copy.SetTexture(PreviewMonoShaderContract.BloomTextureName, bloomFrame.Texture);
            }
            if (currentScreenHeightRequired) SnapshotCurrentScreenHeight(camera.camera, currentColorAttachment);
            if (RequiresCurrentSpsDepth && contract.ParticleRole == null) BindCurrentSpsDepth(currentDepth, camera.camera);
            if (HasCaptureArrayDepth)
            {
                currentDepthTexelSize = CurrentDepthTexelSize(currentDepth.width, currentDepth.height, depthColorOriginsMatch);
                currentDepthTexelCameraId = camera.camera.GetInstanceID();
                if (retainPairedParticleGlobals) Copy.SetVector(pairedDepthSizeId, currentDepthTexelSize);
            }
            staticPropertyInputs?.Snapshot(renderer, materialSlot);
            if (RequiresStructuralValidation) nativeAuthoredSkinnedSlot?.ValidateSubmission(renderer, materialSlot);
            if (!ReferenceEquals(nativeVariantSkinnedRenderer, null)
                && (renderer != nativeVariantSkinnedRenderer || materialSlot != nativeVariantSkinnedSlot))
                throw new NotSupportedException("The equivalent-variant skinned binding cannot be uploaded for another renderer or Material slot.");
            currentSceneShInputs?.Upload(renderer, materialSlot, camera.camera);
            currentIndirectSpecularInputs?.Upload(renderer, materialSlot, camera.camera);
            ValidatePreparedIndirectSpecularBufferHandles();
            staticSceneCube?.Upload(renderer, materialSlot, camera.camera, Copy);
            currentSceneReflectionInputs?.Upload(renderer, materialSlot, camera.camera, Copy);
            if (contract.Capture != null)
            {
                if (captureWidth <= 1 || captureHeight <= 1)
                    throw new NotSupportedException("Current capture requires the actual full-resolution texture dimensions.");
                captureTexelSize = new Vector4(1f / captureWidth, 1f / captureHeight, captureWidth, captureHeight);
                lastCaptureUploadFrame = Time.frameCount; lastCaptureCameraId = camera.camera.GetInstanceID();
            }
            uploadedGlobalValues.Clear(); uploadedGlobalMatrices.Clear(); nativeTexelSizeValues.Clear();
            foreach (var pair in nativeTextureTexelSizes)
            {
                pair.Value.UploadedFrame = -1;
                pair.Value.Uploaded = ReadNativeTextureTexelSize(pair.Key, pair.Value);
                pair.Value.UploadedFrame = Time.frameCount;
            }
            if (contract.CurrentMonoNativeTime)
            {
                // This is the existing current-Unity time convention, sampled once for this camera upload.
                // It is not recovery of the original engine's complete native buffer or historical clock.
                float currentTime = Time.time;
                currentMonoNativeTimeValue = new Vector4(currentTime / 20, currentTime, currentTime * 2, currentTime * 3);
                currentMonoNativeTimeFrame = Time.frameCount; currentMonoNativeTimeCameraId = camera.camera.GetInstanceID();
            }
            bool twoEye = camera.xr.enabled;
            if (RequiresCurrentCameraArrayDepth && !twoEye)
                throw new NotSupportedException("FPFC has no qualified single-slice array-depth producer for the retained SPI depth cohort; the global soft-particle feature is unchanged.");
            if (contract.RequiresSingleViewCamera && twoEye)
                throw new NotSupportedException("Diagnostic original source preview requires a single-view 2D camera; original native source resources and dispatch have no proved two-eye delivery.");
            var firstView = camera.GetViewMatrix(0);
            var firstProjection = PinnedUrpContract.Projection(camera, flipped, 0);
            // A non-XR camera has one view. The unused second shader entry receives that actual view, without requesting an absent XR eye.
            var views = uploadViews; var projections = uploadProjections;
            views[0] = firstView;
            views[1] = twoEye ? camera.GetViewMatrix(1) : firstView;
            projections[0] = firstProjection;
            projections[1] = twoEye ? PinnedUrpContract.Projection(camera, flipped, 1) : firstProjection;
            var objectDeterminant = transform.determinant;
            lastObjectFinite = Finite(transform); objectMatrixObserved = true;
            bool finiteDeterminant = !float.IsNaN(objectDeterminant) && !float.IsInfinity(objectDeterminant);
            lastObjectDeterminant = finiteDeterminant ? objectDeterminant : (float?)null;
            lastObjectInverseFromRenderer = rendererWorldToObject.HasValue;
            ObserveVertexCameraDraw(renderer, materialSlot, transform, rendererWorldToObject, objectDeterminant);
            if (rendererWorldToObject.HasValue && !Finite(rendererWorldToObject.Value))
                throw new NotSupportedException("The owning Renderer's world-to-local matrix is not finite; no inverse is reconstructed.");
            // Static mesh inputs borrow the actual owning Renderer matrix, including its
            // finite value for a singular transform. Other routes retain inverse validation.
            if (!lastObjectFinite || !finiteDeterminant || objectInverseRequired && objectDeterminant == 0 && !lastObjectInverseFromRenderer)
                throw new NotSupportedException("Controlled preview object matrix is not usable: determinant "
                    + objectDeterminant.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                    + ", inverse required=" + objectInverseRequired + ", finite=" + lastObjectFinite + ".");
            if (!Valid(views[0]) || !Valid(views[1]) || !Valid(projections[0]) || !Valid(projections[1]) || (twoEye && views[0].Equals(views[1])))
                throw new NotSupportedException("Controlled preview needs finite invertible current camera matrices; XR additionally requires distinct native eye views.");
            SnapshotOriginalSpiInstances();
            BeginPreparedCaptureCameraUpload(camera);
            Matrix4x4? leftInverse = null, rightInverse = null;
            Matrix4x4 InverseView(int eye) => eye == 0 ? (leftInverse ??= views[0].inverse) : (rightInverse ??= views[1].inverse);
            foreach (var b in buffers)
            {
                if (b == disabledVolume) continue;
                Array.Clear(b.Words, 0, b.Words.Length);
                if (b.PreparedCurrentCamera) FillPreparedCaptureCameraBuffer(b, views, projections, flipped);
                else foreach (var field in b.Contract.Fields)
                {
                    if (b.PreparedCurrentIndirectSpecular)
                    {
                        Put(b.Words, field.Offset, field.Components, currentIndirectSpecularInputs.Value(renderer, materialSlot, camera.camera));
                        continue;
                    }
                    if (b.PreparedCurrentSh)
                    {
                        if (currentSceneShInputs == null || !currentSceneShInputs.TryGetValue(field, out var coefficient))
                            throw new NotSupportedException("A certified current capture SH alias has no exact current renderer field producer.");
                        Put(b.Words, field.Offset, field.Components, coefficient);
                        continue;
                    }
                    if (field.RequiresUnreadProof || HasDirectionalAdditive && contract.SourceControlFieldUnread(b.Contract.Name, field)) continue;
                    if (contract.OriginalSpiFeatureSelection && (field.UnconsumedVarying || field.UnreadByProgram)) continue;
                    if ((field.UnconsumedVarying || field.UnreadByProgram) && !source.HasProperty(field.Name)) continue;
                    if (!MaterialInputProfile && !IsCurrentInput(field.Name, contract.OriginalSpsView || contract.Capture != null) && IsDiagnosticBuffer(b.Contract.Name) && field.Rows != 4 && field.Count > 1) continue;
                    if (MaterialInputProfile && contract.SinglePassNativeInputs && field.Name == "_DirectionalLightColors")
                    {
                        var values = ReadSinglePassNativeArray(field); uploadedGlobalArrays[field] = values;
                        for (int element = 0; element < values.Length; element++) Put(b.Words, field.Offset + element * 16, 4, values[element]);
                        continue;
                    }
                    for (int eye = 0; eye < field.Count; eye++)
                    {
                        int at = field.Offset + eye * (field.Rows == 4 ? 64 : field.Count > 1 ? 16 : 4 * field.Components);
                        if (field.Rows == 4)
                        {
                            Matrix4x4 matrix;
                            switch (field.Name)
                            {
                                case "unity_MatrixV" when contract.Capture != null: matrix = views[0]; break;
                                case "unity_MatrixInvV" when contract.Capture != null: matrix = InverseView(0); break;
                                case "unity_MatrixVP" when contract.Capture != null: matrix = projections[0] * views[0]; break;
                                case "unity_ObjectToWorld": matrix = transform; break;
                                case "unity_WorldToObject": matrix = rendererWorldToObject ?? transform.inverse; break;
                                // Exact material-family or preserved-SPS layout guards admit this current-camera projection.
                                // The projection helper includes current jitter and this RenderGraph target's flip.
                                case "unity_StereoMatrixP" when MaterialProfile || contract.IsStaticProjection(b.Contract.Name, field)
                                    || PreviewMonoShaderContract.IsOriginalSpsProjectionLayout(contract, b.Contract.Name, field): matrix = projections[eye]; break;
                                case "unity_StereoCameraInvProjection" when MaterialProfile: matrix = camera.GetProjectionMatrix(eye).inverse; break;
                                case "unity_StereoMatrixInvV" when staticCameraDepth || MaterialProfile || contract.Capture != null
                                    || PreviewMonoShaderContract.IsOriginalSpsInverseViewLayout(contract, b.Contract.Name, field): matrix = InverseView(eye); break;
                                case "unity_StereoCameraToWorld" when staticCameraDepth:
                                    // Legacy camera space looks along +Z. Flip the copy, leaving InvV intact.
                                    matrix = InverseView(eye);
                                    matrix.SetColumn(2, -matrix.GetColumn(2));
                                    break;
                                case "unity_StereoMatrixV": matrix = views[eye]; break;
                                case "unity_StereoMatrixVP": matrix = projections[eye] * views[eye]; break;
                                case "unity_ProbeVolumeWorldToObject":
                                    matrix = MaterialInputProfile ? Shader.GetGlobalMatrix(field.Name) : Matrix4x4.identity;
                                    if (MaterialInputProfile) uploadedGlobalMatrices[field] = matrix; break;
                                default:
                                    if (!MaterialInputProfile || source.HasProperty(field.Name)) continue;
                                    matrix = Shader.GetGlobalMatrix(field.Name); uploadedGlobalMatrices[field] = matrix; break;
                            }
                            for (int col = 0; col < 4; col++) b.Words[at / 16 + col] = matrix.GetColumn(col);
                        }
                        else Put(b.Words, at, field.Components, Value(field, b.Contract.Name, camera, flipped, (Vector3)InverseView(eye).GetColumn(3), eye));
                    }
                }
                command.SetBufferData(b.Gpu, b.Words);
                if (contract.ParticleRole == null && contract.PreparedNamedCaptureSlot == null)
                {
                    RecordNamedGlobalMutation("SetConstantBuffer-upload", b.Contract.Name, false);
                    Copy.SetConstantBuffer(Shader.PropertyToID(b.Contract.Name), b.Gpu, 0, b.Contract.Bytes);
                    ObserveNamedGlobalCameraBuffer(b.Contract.Name);
                    ObserveVertexCameraBuffer(b.Contract.Name);
                    RecordNamedGlobalMutation("SetConstantBuffer-upload", b.Contract.Name, true);
                }
            }
            CompletePreparedCaptureCameraUpload(camera, flipped, projections);
            UploadDirectionalAdditive(command, renderer, materialSlot, camera.camera);
            if (contract.UsesControlledPairedAttachments)
            {
                if (!twoEye || SharedViewport0Camera == null) throw new NotSupportedException("Shared viewport0 upload has no recorded paired-camera witness.");
                if (SharedViewport0Targets == null) throw new NotSupportedException("Shared viewport0 upload has no recorded attachment-role witness.");
                SharedViewport0Targets.ValidateUpload(camera);
                SharedViewport0Camera.ObserveUpload(camera, pairedCameraExecution, flipped, views, projections);
                ObserveSourceControlConditionalCameraUpload(camera);
                if (contract.SourceControlGeometryMesh != null)
                {
                    var meshRenderer = renderer as MeshRenderer;
                    var filter = meshRenderer ? meshRenderer.GetComponent<MeshFilter>() : null;
                    contract.SourceControlGeometryMesh.Validate(meshRenderer, filter ? filter.sharedMesh : null,
                        materialSlot, materialSlot, "upload");
                }
            }
            if (contract.HasXrNativeArrayRoute)
            {
                if (XrNativeArrayCamera == null)
                    throw new NotSupportedException("XR native array upload has no recorded physical-camera snapshot.");
                XrNativeArrayCamera.ObserveUpload(camera, pairedCameraExecution, flipped, views, projections);
            }
            UploadCount++;
            if (contract.NamedGlobalCameraInputs != null) namedGlobalUploadFrame = Time.frameCount;
            LastQueuedFrame = Time.frameCount; LastUploadWasTwoEye = twoEye;
        }

        internal void ValidateCurrentSceneLighting(Renderer renderer, int materialSlot, Camera camera)
        {
            currentIndirectSpecularInputs?.ValidateDelivery(renderer, materialSlot, camera);
            ValidatePreparedIndirectSpecularBufferHandles();
            currentSceneShInputs?.ValidateDelivery(renderer, materialSlot, camera);
            ValidatePreparedCaptureCameraDelivery(camera);
            staticSceneCube?.Validate(renderer, materialSlot, camera, Copy);
            currentSceneReflectionInputs?.ValidateDelivery(renderer, materialSlot, camera);
            ValidateDirectionalFrame(renderer, materialSlot, camera, true);
        }

        private void SnapshotCurrentScreenHeight(Camera camera, RenderTexture target)
        {
            if (!camera || !target)
                throw new NotSupportedException("Tessellation screen height requires the current camera's actual RenderGraph color attachment.");
            currentScreenParams = CurrentScreenHeightParams(target.width, target.height);
            currentScreenTarget = target; currentScreenCamera = camera; currentScreenFrame = Time.frameCount;
        }

        // Only Y is source-observable in this explicit profile. The other lanes describe
        // the same actual attachment; they do not supply original packed-width semantics.
        internal static Vector4 CurrentScreenHeightParams(int width, int height)
        {
            if (width <= 1 || height <= 1)
                throw new NotSupportedException("Current camera screen dimensions must describe an actual nonempty attachment.");
            return new Vector4(width, height, 1f + 1f / width, 1f + 1f / height);
        }

        internal void ValidateCurrentScreenHeight(Camera camera, RenderTexture target)
        {
            if (!currentScreenHeightRequired) return;
            if (!camera || !target || currentScreenFrame != Time.frameCount || currentScreenCamera != camera
                || currentScreenTarget != target || currentScreenParams.x != target.width || currentScreenParams.y != target.height)
                throw new NotSupportedException("Tessellation screen height camera/frame/attachment ownership changed before submission.");
        }

        internal void BindCameraCapture(Texture texture, bool rendererList = false)
        {
            if (contract.Capture == null || !texture
                || texture.dimension != (contract.Capture.TextureDimension == 5 ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || contract.Capture.TextureDimension == 5 && (!(texture is RenderTexture array) || array.volumeDepth != 2
                    || array.antiAliasing != 1 || array.useMipMap || array.enableRandomWrite)
                || texture.width != (int)captureTexelSize.z || texture.height != (int)captureTexelSize.w)
                throw new NotSupportedException("Capture submission differs from its declared current frame texture.");
            if ((contract.ParticleRole != null || contract.PreparedNamedCaptureSlot != null) && nativeRolePreparedFrame == Time.frameCount)
            { ValidateNativeRoleCapture(texture); return; }
            // RendererList reads the private material directly. A separate draw block
            // is only consumed by explicit mesh commands or the legacy BRDF path.
            if (!rendererList || !ReferenceEquals(nativeCaptureBrdf, null))
            {
                if (currentDepthProperties == null) currentDepthProperties = new MaterialPropertyBlock();
                currentDepthProperties.SetTexture(contract.Capture.TextureName, texture);
            }
            // Direct native renderer draws have no property-block argument. Only the unique
            // owned pass copy receives consumed resources, retained through queued execution.
            if ((nativeParticleCameraPassDraw || nativeRendererCaptureDraw) && consumesCaptureTexture)
            {
                Copy.SetTexture(contract.Capture.TextureName, texture);
                PublishPreparedCaptureTexelSize(texture);
                if (RequiresStructuralValidation && Copy.GetTexture(contract.Capture.TextureName) != texture)
                    throw new NotSupportedException("The owned native renderer capture binding changed before submission.");
            }
            // Bind the actual native BRDF on this owned draw without changing a global.
            if (!ReferenceEquals(nativeCaptureBrdf, null))
            {
                if (RequiresStructuralValidation) PreviewNativeCaptureBrdf.Validate(nativeCaptureBrdf);
                currentDepthProperties.SetTexture("unity_NHxRoughness", nativeCaptureBrdf);
                if (nativeParticleCameraPassDraw || nativeRendererCaptureDraw)
                {
                    Copy.SetTexture("unity_NHxRoughness", nativeCaptureBrdf);
                    if (Copy.GetTexture("unity_NHxRoughness") != nativeCaptureBrdf)
                        throw new NotSupportedException("The owned native renderer capture BRDF binding changed before submission.");
                }
                if (currentDepthProperties.GetTexture("unity_NHxRoughness") != nativeCaptureBrdf)
                    throw new NotSupportedException("The owned capture BRDF binding changed before submission.");
            }
            captureBindCount++; lastCaptureBindFrame = Time.frameCount; lastCaptureTextureId = texture.GetInstanceID();
        }
        internal void ClearCameraCapture()
        {
            if (contract.Capture == null || currentDepthProperties == null) return;
            // Property blocks reject null textures. Remove the draw-only capture/BRDF
            // bindings while retaining the independently validated current depth input.
            // Native renderer commands retain their unique pass Material's texture bindings
            // until the next upload or retirement; clearing them here would precede execution.
            var depth = RequiresCurrentSpsDepth ? currentDepthProperties.GetTexture("_CameraDepthTexture") : null;
            currentDepthProperties.Clear();
            if (depth) currentDepthProperties.SetTexture("_CameraDepthTexture", depth);
        }

        internal void BindCurrentSpsDepth(Texture depth, Camera camera = null)
        {
            if (!RequiresCurrentSpsDepth) return;
            if (!diagnosticInputs || !depth || depth.dimension != (RequiresCurrentCameraArrayDepth ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || RequiresCurrentCameraArrayDepth && (!(depth is RenderTexture array) || array.volumeDepth != 2 || array.antiAliasing != 1))
                throw new NotSupportedException(RequiresCurrentCameraArrayDepth
                    ? "Current camera array-depth submission requires the actual resolved two-slice frame texture; no substitute is supplied."
                    : "Diagnostic original-SPS preview requires the actual current frame-owned Texture2D depth; no fallback is supplied.");
            if (currentDepthProperties == null) currentDepthProperties = new MaterialPropertyBlock();
            if ((currentMonoLineArrayDepth || staticCameraDepth) && !camera)
                throw new NotSupportedException("Depth requires its exact current-camera submission owner.");
            currentDepthProperties.SetTexture("_CameraDepthTexture", depth);
            // DrawRenderer has no per-draw property-block argument. Its unique owned
            // pass copy receives this same validated frame texture without a global binding.
            if (nativeParticleCameraPassDraw || nativeRendererCaptureDraw || legacyNativeParticleArrayDepth || currentMonoLineArrayDepth || staticCameraDepth) Copy.SetTexture("_CameraDepthTexture", depth);
            if (contract.ParticleRole != null && (!Copy.HasProperty("_CameraDepthTexture") || Copy.GetTexture("_CameraDepthTexture") != depth))
                throw new NotSupportedException("Native particle role requires its exact private current-depth declaration before RendererList recording; the source property table is unchanged.");
            lastCurrentDepthFrame = Time.frameCount;
            lastCurrentDepthCameraId = camera ? camera.GetInstanceID() : 0;
        }

        internal void ValidateCurrentSpsDepth(Texture depth, Camera camera)
        {
            if (RequiresCurrentSpsDepth && (!depth || depth.dimension != (RequiresCurrentCameraArrayDepth ? TextureDimension.Tex2DArray : TextureDimension.Tex2D)
                || RequiresCurrentCameraArrayDepth && (!(depth is RenderTexture array) || array.volumeDepth != 2 || array.antiAliasing != 1)
                || lastCurrentDepthFrame != Time.frameCount || HasCaptureArrayDepth && (!camera || camera.GetInstanceID() != currentDepthTexelCameraId
                    || depth.width != currentDepthTexelSize.z || depth.height != currentDepthTexelSize.w)
                || (currentMonoLineArrayDepth || staticCameraDepth) && (!camera || camera.GetInstanceID() != lastCurrentDepthCameraId)
                || currentDepthProperties == null
                || currentDepthProperties.GetTexture("_CameraDepthTexture") != depth
                || retainPairedParticleGlobals && !SameWords(Copy.GetVector(pairedDepthSizeId), currentDepthTexelSize)
                || (nativeParticleCameraPassDraw || nativeRendererCaptureDraw || legacyNativeParticleArrayDepth || currentMonoLineArrayDepth || staticCameraDepth) && Copy.GetTexture("_CameraDepthTexture") != depth))
                throw new NotSupportedException("The current RenderGraph depth binding changed or expired before SPS viewer submission; no fallback is supplied."
                    + $" Frame={Time.frameCount}, boundFrame={lastCurrentDepthFrame}, array={RequiresCurrentCameraArrayDepth}, legacyNative={legacyNativeParticleArrayDepth}."
                    + $" DepthId={(depth ? depth.GetInstanceID() : 0)}, dimension={(depth ? (object)depth.dimension : null)}, type={depth?.GetType().Name}."
                    + $" BlockId={(currentDepthProperties != null && currentDepthProperties.GetTexture("_CameraDepthTexture") ? currentDepthProperties.GetTexture("_CameraDepthTexture").GetInstanceID() : 0)},"
                    + $" copyId={(Copy && Copy.GetTexture("_CameraDepthTexture") ? Copy.GetTexture("_CameraDepthTexture").GetInstanceID() : 0)},"
                    + $" copyProperty={(Copy ? (object)Copy.HasProperty("_CameraDepthTexture") : null)}.");
        }

        private int currentMonoNativeTimeFrame = -1, currentMonoNativeTimeCameraId;
        private Vector4 currentMonoNativeTimeValue;

        private Vector4 Value(PreviewMonoShaderContract.Field field, string buffer, UniversalCameraData camera, bool flipped, Vector3 position, int eye)
        {
            if (contract.CurrentBloomFog && field.Name == PreviewMonoShaderContract.BloomRatioName)
                return new Vector4(bloomFrame.Ratio.x, bloomFrame.Ratio.y, 0, 0);
            if (contract.CurrentBloomFog && field.Name == PreviewMonoShaderContract.BloomEyeName)
                return new Vector4(bloomFrame.EyeOffsets.y, 0, 0, 0);
            if (contract.CurrentBloomFog)
            {
                int fogIndex = Array.IndexOf(PreviewMonoShaderContract.BloomFogValueNames, field.Name);
                if (fogIndex >= 0) return new Vector4(bloomFrame.FogValues.Value[fogIndex], 0, 0, 0);
            }
            if (TryDirectionalValue(buffer, field, out var directionalValue)) return directionalValue;
            if (staticSceneCube != null && contract.IsStaticSceneDecode(buffer, field)) return staticSceneCube.Decode;
            if (currentSceneShInputs != null && currentSceneShInputs.TryGetValue(field, out var coefficient)) return coefficient;
            if (staticPropertyInputs != null && staticPropertyInputs.TryValue(field, out var propertyValue)) return propertyValue;
            if (nativeTextureTexelSizes.TryGetValue(field.Name, out var nativeTexelSize))
            {
                if (nativeTexelSize.UploadedFrame != Time.frameCount)
                    throw new NotSupportedException("Generated native texel size requires this draw's exact input snapshot: " + field.Name + ".");
                return nativeTexelSize.Uploaded;
            }
            float time = contract.CurrentMonoNativeTime ? currentMonoNativeTimeValue.y : Time.time, near = camera.camera.nearClipPlane, far = camera.camera.farClipPlane;
            if (HasCaptureArrayDepth && field.Name == "_CameraDepthTexture_TexelSize") return currentDepthTexelSize;
            if (contract.Capture != null && field.Name == captureTexelSizeName) return captureTexelSize;
            if (contract.SourceControlGeometry?.ConditionalInputs?.OrthographicParametersWOnly == true && field.Name == "unity_OrthoParams")
                return new Vector4(0, 0, 0, SourceControlOrthographicValue(camera));
            if ((contract.Capture != null || contract.VertexCamera != null || contract.SourceControlGeometry?.ConditionalInputs?.WorldTransformParametersWOnly == true) && field.Name == "unity_WorldTransformParams")
                return new Vector4(0, 0, 0, lastObjectDeterminant < 0 ? -1 : 1);
            bool authoredLight = (field.Name == "_LightColor0" || field.Name == "_WorldSpaceLightPos0") && source.HasProperty(field.Name);
            if (contract.Original2021DiagnosticView && IsDiagnosticBuffer(buffer)
                && !IsCurrentInput(field.Name, contract.OriginalSpsView || contract.Capture != null) && !authoredLight)
                throw new NotSupportedException("Original-2021 diagnostic preview has no native value provider for " + buffer + "/" + field.Name + ".");
            switch (field.Name)
            {
                case "unity_FogColor" when contract.HasLegacyFogEndpoints && buffer == "UnityFog":
                    return RenderSettings.fog ? (Vector4)RenderSettings.fogColor : new Vector4(0, 0, 0, 1);
                case "glstate_lightmodel_ambient" when contract.HasLegacyFogEndpoints && buffer == "UnityPerFrame":
                    return (Vector4)RenderSettings.ambientLight * 0.5f;
                case "_LightColor0": if (!source.HasProperty(field.Name)) return mainLightColor; break;
                case "_WorldSpaceLightPos0": if (!source.HasProperty(field.Name)) return mainLightPosition; break;
                // Converted SPI uses the instance/rasterizer eye. The preserved Int32 singleton receives zero bits under diagnostic-input authorization.
                case "unity_StereoEyeIndex": return Vector4.zero;
                case "_Time":
                    if (contract.CurrentMonoNativeTime)
                    {
                        if (currentMonoNativeTimeFrame != Time.frameCount || currentMonoNativeTimeCameraId != camera.camera.GetInstanceID())
                            throw new NotSupportedException("Current MONO native-time inputs lack this exact camera/upload snapshot.");
                        return currentMonoNativeTimeValue;
                    }
                    return new Vector4(time / 20, time, time * 2, time * 3);
                case "_SinTime": return new Vector4(Mathf.Sin(time / 8), Mathf.Sin(time / 4), Mathf.Sin(time / 2), Mathf.Sin(time));
                case "_CosTime": return new Vector4(Mathf.Cos(time / 8), Mathf.Cos(time / 4), Mathf.Cos(time / 2), Mathf.Cos(time));
                case "unity_DeltaTime": return new Vector4(Time.deltaTime, Time.deltaTime > 0 ? 1 / Time.deltaTime : 0, Time.smoothDeltaTime, Time.smoothDeltaTime > 0 ? 1 / Time.smoothDeltaTime : 0);
                // The private Texture2D resource packs the actual current eye slices in eye order.
                // A non-XR camera retains a full-width view in both unused shader entries.
                case "unity_StereoScaleOffset": return camera.xr.enabled ? new Vector4(0.5f, 1, eye * 0.5f, 0) : new Vector4(1, 1, 0, 0);
                case "_WorldSpaceCameraPos": case "unity_StereoWorldSpaceCameraPos": return new Vector4(position.x, position.y, position.z, 0);
                case "_ProjectionParams": return new Vector4(flipped ? -1 : 1, near, far, 1 / far);
                case "_ScreenParams":
                    if (currentScreenHeightRequired)
                    {
                        ValidateCurrentScreenHeight(camera.camera, currentScreenTarget);
                        return currentScreenParams;
                    }
                    return new Vector4(camera.cameraTargetDescriptor.width, camera.cameraTargetDescriptor.height, 1f + 1f / camera.cameraTargetDescriptor.width, 1f + 1f / camera.cameraTargetDescriptor.height);
                case "_ZBufferParams":
                    float x = 1 - far / near, y = far / near;
                    if (SystemInfo.usesReversedZBuffer) { x = -x; y = 1; }
                    return new Vector4(x, y, x / far, y / far);
                case "unity_OrthoParams": return new Vector4(camera.camera.orthographicSize * camera.camera.aspect, camera.camera.orthographicSize, 0, camera.camera.orthographic ? 1 : 0);
                case "unity_SHAr": case "unity_SHAg": case "unity_SHAb": if (!MaterialInputProfile) return new Vector4(0, 0, 0, 0.7f); break;
                case "unity_ProbeVolumeParams": if (!MaterialInputProfile) return new Vector4(1, 0, 1f / 8, 0); break;
                case "unity_ProbeVolumeSizeInv": if (!MaterialInputProfile) return new Vector4(1f / 100, 1f / 100, 1f / 100, 0); break;
                case "unity_ProbeVolumeMin": if (!MaterialInputProfile) return new Vector4(-50, -50, -50, 0); break;
                case "unity_SpecCube0_BoxMax": case "unity_SpecCube1_BoxMax": if (!MaterialInputProfile) return new Vector4(10, 10, 10, 0); break;
                case "unity_SpecCube0_BoxMin": case "unity_SpecCube1_BoxMin": if (!MaterialInputProfile) return new Vector4(-10, -10, -10, 0.5f); break;
                case "unity_SpecCube0_HDR": case "unity_SpecCube1_HDR": if (!MaterialInputProfile) return new Vector4(1, 1, 0, 0); break;
            }
            if (MaterialInputProfile && !IsCurrentInput(field.Name, contract.OriginalSpsView || contract.Capture != null))
            {
                if (TryTexelSizeProperty(field, out var textureName))
                {
                    if (nativeTexelSizeDefaults.ContainsKey(field.Name))
                    {
                        var native = ReadNativeGeneratedTexelSize(field.Name);
                        nativeTexelSizeValues[field.Name] = native;
                        return native;
                    }
                    var texture = source.GetTexture(textureName);
                    if (!texture || texture.width <= 0 || texture.height <= 0) throw new NotSupportedException("Generated texel size requires the exact available authored texture: " + textureName + ".");
                    texelSizeTextures[field.Name] = texture;
                    var size = new Vector4(1f / texture.width, 1f / texture.height, texture.width, texture.height);
                    texelSizeValues[field.Name] = size; return size;
                }
                if (field.Name.EndsWith("_ST", StringComparison.Ordinal) && source.HasProperty(field.Name.Substring(0, field.Name.Length - 3)))
                {
                    string texture = field.Name.Substring(0, field.Name.Length - 3);
                    var scale = source.GetTextureScale(texture); var offset = source.GetTextureOffset(texture);
                    return new Vector4(scale.x, scale.y, offset.x, offset.y);
                }
                if (!source.HasProperty(field.Name) || IsStoredCaptureGlobal(field.Name))
                {
                    var global = ReadGlobalValue(field); uploadedGlobalValues[field] = global; return global;
                }
                if (field.Type == 1)
                {
                    if (shader.GetPropertyType(PropertyIndex(field.Name)) == ShaderPropertyType.Int) return new Vector4(IntegerWord(source.GetInteger(field.Name)), 0, 0, 0);
                    RequirePositiveZero(source.GetFloat(field.Name), field.Name); return Vector4.zero;
                }
            }
            if (!MaterialInputProfile && IsDiagnosticBuffer(buffer) && !authoredLight) return Vector4.zero;
            if (field.Name.EndsWith("_ST", StringComparison.Ordinal))
            {
                string texture = field.Name.Substring(0, field.Name.Length - 3);
                var scale = source.GetTextureScale(texture); var offset = source.GetTextureOffset(texture);
                return new Vector4(scale.x, scale.y, offset.x, offset.y);
            }
            if (field.Components == 1) return new Vector4(source.GetFloat(field.Name), 0, 0, 0);
            int index = PropertyIndex(field.Name);
            return shader.GetPropertyType(index) == ShaderPropertyType.Color ? (Vector4)source.GetColor(field.Name) : source.GetVector(field.Name);
        }
        private static void Put(Vector4[] words, int at, int components, Vector4 value)
        {
            for (int i = 0; i < components; i++) { int word = at / 4 + i; var v = words[word / 4]; v[word % 4] = value[i]; words[word / 4] = v; }
        }
        private static bool Finite(Matrix4x4 matrix)
        {
            for (int i = 0; i < 16; i++) if (float.IsNaN(matrix[i]) || float.IsInfinity(matrix[i])) return false;
            return true;
        }
        internal static bool Valid(Matrix4x4 matrix)
        {
            var determinant = matrix.determinant;
            return Finite(matrix) && determinant != 0 && !float.IsNaN(determinant) && !float.IsInfinity(determinant);
        }
        internal void PrepareNativeReflectionBeforeCull() => PrepareNativeReflectionBeforeCull(null);
        internal void PrepareNativeReflectionBeforeCull(Camera actualCamera)
        {
            if (NativeReflectionInputs == null) return;
            RefreshMaterial(); NativeReflectionInputs.PrepareBeforeCull(actualCamera);
        }

        internal void ValidatePreparedNativeAuthoredSkinnedSlot(Renderer renderer, int slot)
        {
            if (!RequiresStructuralValidation) return;
            if (nativeAuthoredSkinnedSlot == null)
                throw new NotSupportedException("This native-authored binding has no exact skinned Material-group slot authority.");
            nativeAuthoredSkinnedSlot.ValidateSubmission(renderer, slot);
        }

        internal void ValidateManualNativeAuthoredPrimaryBeforeCull()
        {
            if (!RequiresStructuralValidation) return;
            if (contract.NativeAuthoredCamera?.ManualPrimarySelection == null) return;
            nativePassProjection.Validate();
        }

        internal void Queued() { LastQueuedFrame = Time.frameCount; NativeReflectionInputs?.Queued(); CurrentForwardInputs?.Queued(); MonoCameraInputs?.Queued(); }
        internal void Retire()
        {
            if (retired) return; retired = true;
            originalSpsCameraBodyInputs = null;
            staticPropertyInputs?.Retire();
            currentSceneReflectionInputs?.Retire();
            MonoRendererList?.Retire(); MonoDirectDraw?.Retire(); MonoCameraInputs?.Retire();
            NativeReflectionInputs?.Retire(); CurrentForwardInputs?.Retire();
            currentScreenTarget = null; currentScreenCamera = null; currentScreenFrame = -1;
            nativePassProjection?.Dispose();
            nativeCameraSelection?.Retire();
            if (Copy) Object.Destroy(Copy);
            foreach (var texture in controlledTextures.Values) if (texture) Object.Destroy(texture);
        }
        // Only the ordinary runtime owns this terminal release. Retained captures
        // have a separate retirement fence and must keep their normal owner.
        internal void ReleaseBuffersOnQuit()
        {
            if (contract.PreparedNamedCaptureSlot?.RetainedPublication != null || Time.frameCount <= LastQueuedFrame) return;
            foreach (var buffer in buffers)
            {
                try { ReleaseBuffer(buffer); }
                catch (Exception failure) { Debug.LogException(failure); }
            }
        }
        private static void ReleaseBuffer(Buffer buffer)
        {
            buffer.Gpu?.Dispose();
            buffer.Gpu = null;
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || Time.frameCount <= LastQueuedFrame || Copy || controlledTextures.Values.Any(t => t) || nativePassProjection?.IsReleased == false
                || nativeCameraSelection != null && !nativeCameraSelection.IsReleased
                || NativeReflectionInputs != null && !NativeReflectionInputs.TryRelease()
                || CurrentForwardInputs != null && !CurrentForwardInputs.TryRelease()
                || MonoCameraInputs != null && !MonoCameraInputs.TryRelease()) return false;
            currentDepthProperties?.Clear(); currentDepthProperties = null;
            foreach (var buffer in buffers) ReleaseBuffer(buffer);
            buffers.Clear(); controlledTextures.Clear(); namedGlobalBuffers.Clear();
            optionalAudioInput = null;
            namedGlobalTextureAssignments?.Clear(); namedGlobalPendingTexture = null;
            namedGlobalCopyRefreshing = false; namedGlobalPrepared = false; namedGlobalUploadFrame = -1;
            vertexCameraBloomCopy = null; vertexCameraBloomShader = null; vertexCameraBloomPublication = null;
            nativeTextureTexelSizes.Clear();
            ReleaseDirectionalAdditive();
            staticSceneCube = null;
            currentSceneReflectionInputs?.Release(); currentSceneReflectionInputs = null;
            NativeReflectionInputs = null; CurrentForwardInputs = null;
            MonoCameraInputs = null; MonoRendererList = null; MonoDirectDraw = null;
            SharedViewport0Targets = null; SharedViewport0Camera = null; XrNativeArrayCamera = null;
            if (nativeAuthoredRetained)
            {
                (contract.NativeAuthoredCamera ?? contract.PreparedNativeStaticSlot.SourceProfile).Release();
                nativeAuthoredRetained = false;
            }
            if (namedCaptureColorRetained)
            {
                contract.PreparedNamedCaptureColorCopy.Release(); namedCaptureColorRetained = false;
            }
            Copy = null; released = true; return true;
        }
        internal void ValidateNativeAuthoredSelection(Camera camera, bool? activeStereo = null)
            => nativeCameraSelection?.Validate(camera, activeStereo);
        private long[] NativeTextureDefaultOwners(PreviewMonoShaderContract.TextureInput input)
        {
            var owner = contract.NativeMaterialOwner(source);
            return owner.HasValue ? new[] { owner.Value } : input.StoredNullMaterialOwners ?? Array.Empty<long>();
        }

        internal IReadOnlyDictionary<string, object> Diagnostics()
        {
            var result = new Dictionary<string, object>
            {
                ["NativeAuthoredCameraRole"] = contract.NativeAuthoredCamera != null,
                ["PreparedNamedCaptureCallerColorCopy"] = contract.PreparedNamedCaptureColorCopy != null,
                ["RetainedStockCapturePublication"] = contract.PreparedNamedCaptureSlot?.RetainedPublication?.Diagnostics(),
                ["CurrentUrpLineDepthRole"] = contract.CurrentMonoLineDepth != null,
                ["CurrentUrpLineArrayDepth"] = currentMonoLineArrayDepth,
                ["CurrentDepthCameraId"] = lastCurrentDepthCameraId,
                ["PreparedNativeAuthoredSkinnedSlot"] = nativeAuthoredSkinnedSlot?.Diagnostics(),
                ["CurrentMonoNativeTime"] = contract.CurrentMonoNativeTime,
                ["CurrentMonoNativeTimeFrame"] = currentMonoNativeTimeFrame,
                ["CurrentMonoNativeTimeCameraId"] = currentMonoNativeTimeCameraId,
                ["CurrentMonoNativeTimeVector"] = contract.CurrentMonoNativeTime ? new[] { currentMonoNativeTimeValue.x, currentMonoNativeTimeValue.y, currentMonoNativeTimeValue.z, currentMonoNativeTimeValue.w } : null,
                ["OriginalMonoNativeTimeInputsFulfilled"] = false,
                ["NativeCameraSelection"] = nativeCameraSelection?.Diagnostics(),
                ["NativeAuthoredCameraHistoricalInputsFulfilled"] = false,
                ["CurrentCameraViewport0Diagnostic"] = contract.CurrentCameraViewport0Diagnostic,
                ["OriginalSpiInstancedCamera"] = OriginalSpiInstancedDiagnostics(),
                ["OriginalSpiCamera"] = contract.OriginalSpiCamera == null ? null : new Dictionary<string, object>
                { ["CompleteSourceReplay"] = true, ["ControlledStaticMeshSchema"] = originalSpiCameraMesh != null,
                    ["CurrentCameraWitnessRecorded"] = SharedViewport0Camera != null, ["SourceInstancingCapabilityRetained"] = contract.HasRetainedInstancingCapabilityProfile,
                    ["NativeIntegerMarshalingVerified"] = false, ["PhysicalGpuDeliveryVerified"] = false, ["GeneralRuntimeAdmissionAllowed"] = false },
                ["SourceControlGeometry"] = contract.SourceControlGeometry == null ? null : new Dictionary<string, object>
                { ["CameraPassIndex"] = contract.PassIndex, ["CompleteProgramIndices"] = contract.SourceControlGeometry.ProgramIndices,
                    ["ConditionalPositiveZeroInputs"] = contract.SourceControlConditionalDiagnostics(),
                    ["ConditionalCamera"] = SourceControlConditionalCameraDiagnostics(), ["OriginalMesh"] = contract.SourceControlGeometryMesh?.Diagnostics(),
                    ["CurrentCameraWitnessRecorded"] = SharedViewport0Camera != null, ["ExplicitSelectedPassOnly"] = true, ["NativeIntegerMarshalingVerified"] = false,
                    ["HistoricalBatchingVerified"] = false, ["PhysicalIaDeliveryVerified"] = false, ["NativeStageDeliveryVerified"] = false },
                ["PairedStaticGeometry"] = contract.PairedGeometry == null ? null : new Dictionary<string, object>
                { ["CompleteProgramIndices"] = contract.PairedGeometry.ProgramIndices, ["CurrentCameraWitnessRecorded"] = SharedViewport0Camera != null,
                  ["GeneralRuntimeAdmissionAllowed"] = false, ["NativeMaterialWordsCoerced"] = false },
                ["SharedViewport0"] = contract.SharedViewport0 == null ? null : new Dictionary<string, object>
                {
                    ["SourceShaderPathId"] = contract.SharedViewport0.ShaderPathId,
                    ["DerivedShaderPathId"] = contract.SharedViewport0.DerivedShaderPathId,
                    ["SourceShaderSha256"] = contract.SharedViewport0.SourceShaderSha256,
                    ["DerivedShaderSha256"] = contract.SharedViewport0.DerivedShaderSha256,
                    ["SelectedCohort"] = contract.SharedViewport0.SelectedCohort,
                    ["CurrentCameraWitnessRecorded"] = SharedViewport0Camera != null,
                    ["GeneralRuntimeAdmissionAllowed"] = false
                },
                ["MaterialCameraPassProfile"] = contract.MaterialPassSelection?.Diagnostics(contract.AssociatedCameraFeatureSelection, contract.NamedGlobalCameraInputs != null),
                ["StaticPropertyInputs"] = staticPropertyInputs?.Diagnostics(),
                ["PreparedNamedCaptureReflection"] = contract.PreparedNamedCaptureReflection?.Diagnostics(),
                ["PreparedCurrentProbeClosure"] = PreparedCaptureProbeDiagnostics(),
                ["PreparedCaptureCameraAliases"] = buffers.Where(buffer => buffer.PreparedCurrentCamera)
                    .Select(buffer => new { buffer.Contract.Name, buffer.Contract.Bytes,
                        Fields = buffer.Contract.Fields.Select(field => new { field.Name, field.Offset }).ToArray() }).ToArray(),
                ["PreparedCaptureCameraProof"] = contract.PreparedNamedCaptureMaterial?.Prepared.Shader.CurrentCameraClosure == null ? null : new
                {
                    contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentCameraClosure.Proof.SourceShaderSha256,
                    contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentCameraClosure.Proof.PrivateShaderSha256,
                    contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentCameraClosure.Proof.LinkedPairs,
                    CameraOccurrences = contract.PreparedNamedCaptureMaterial.Prepared.Shader.CurrentCameraClosure.Proof.Occurrences.Count,
                    CorrectPackedGrabProjectionFlip = contract.PreparedCaptureCamera?.CorrectPackedGrabProjectionFlip == true,
                    HistoricalSourceWordsFulfilled = false, OriginalProgramsAdmitted = false
                },
                ["UsesNativeUrpSceneColor"] = contract.UsesNativeUrpSceneColor,
                ["EffectiveNativeQueue"] = Copy ? Copy.renderQueue : 0,
                ["PreparedCaptureCameraResourceId"] = captureCameraResource ? captureCameraResource.GetInstanceID() : 0,
                ["PreparedCaptureCameraId"] = captureCameraProducerId,
                ["PreparedCaptureCameraPhysicalEyes"] = captureCameraEyes,
                ["PreparedCaptureCameraEyeWidth"] = captureCameraEyeWidth,
                ["PreparedCaptureCameraHeight"] = captureCameraHeight,
                ["PreparedCaptureCameraProducerFrame"] = captureCameraFrame,
                ["PreparedCaptureCameraUploadFrame"] = captureCameraWrittenFrame,
                ["PreparedCurrentProbeAliasBuffers"] = buffers.Where(buffer => buffer.PreparedCurrentSh)
                    .Select(buffer => new { buffer.Contract.Name, buffer.Contract.Bytes, FieldCount = buffer.Contract.Fields.Length }).ToArray(),
                ["PreparedCurrentIndirectSpecularAliasBuffers"] = buffers.Where(buffer => buffer.PreparedCurrentIndirectSpecular)
                    .Select(buffer => new { buffer.Contract.Name, buffer.Contract.Bytes, FieldCount = buffer.Contract.Fields.Length }).ToArray(),
                ["CurrentUrpIndirectSpecularInputs"] = currentIndirectSpecularInputs?.Diagnostics(),
                ["NativeReflectionInputs"] = NativeReflectionInputs?.Diagnostics(), ["CurrentUrpForwardInputs"] = CurrentForwardInputs?.Diagnostics(),
                ["MonoCameraInputs"] = MonoCameraInputs?.Diagnostics(), ["MonoRendererList"] = MonoRendererList?.Diagnostics(), ["MonoDirectDraw"] = MonoDirectDraw?.Diagnostics(),
                ["NativeVariantSkinnedSlot"] = nativeVariantSkinnedRenderer ? new Dictionary<string, object>
                {
                    ["RendererId"] = nativeVariantSkinnedRenderer.GetInstanceID(), ["MaterialSlot"] = nativeVariantSkinnedSlot,
                    ["MeshId"] = nativeVariantSkinnedMesh.GetInstanceID(), ["SourceMaterialId"] = source.GetInstanceID(),
                    ["NativeDeliveryVerified"] = false
                } : null,
                ["MaterialProfileInputSources"] = new Dictionary<string, string>(materialInputSources),
                ["SinglePassNativeInputDiagnostic"] = contract.SinglePassNativeInputs,
                ["NativeTrailOnlyDraw"] = nativeTrailOnlyDraw,
                ["NativeTrailNoObjectInstancingPrograms"] = nativeTrailOnlyDraw && contract.HasNonInstancedNativeTrailCapability,
                ["NativeTrailSelectedOriginal2021Cohort"] = nativeTrailOnlyDraw && contract.HasSelectedOriginal2021NativeTrailCapability,
                ["OriginalPlayerTrailRendererId"] = originalPlayerTrailRenderer ? (object)originalPlayerTrailRenderer.GetInstanceID() : null,
                ["OriginalPlayerTrailGpuInstancing"] = originalPlayerTrailRenderer ? (object)originalPlayerTrailGpuInstancing : null,
                ["CurrentPlayerTrailGpuInstancing"] = originalPlayerTrailRenderer ? (object)originalPlayerTrailRenderer.enableGPUInstancing : null,
                ["OriginalPlayerTrailInstancingEligibility"] = originalPlayerTrailRenderer
                    ? "Actual enabled None-mode trail slot; Unity 6000.3 particle GPU instancing requires Mesh mode. Authored GPU flag retained; supportsMeshInstancing is not queried." : null,
                ["OriginalNativeTrailMaterialInstancing"] = nativeTrailOnlyDraw ? (object)nativeTrailSourceInstancing : null,
                ["NativeStarNestParticleDraw"] = nativeParticleDraw && PreviewNativeStarNestParticles.HasLayout(contract),
                ["NativeStarNestSkinnedDraw"] = nativeSkinnedDraw && PreviewNativeStarNestParticles.HasLayout(contract),
                ["NativeBillboard160Draw"] = nativeBillboard160Draw,
                ["NativeStaticInstancingCapabilityOnly"] = nativeStaticInstancingCapability,
                ["NativeStaticSourceInstancingCapability"] = nativeStaticInstancingCapability ? (object)nativeStaticSourceInstancing : null,
                ["NativeStaticInstancingCapabilityPolicy"] = nativeStaticInstancingCapability
                    ? "Exact complete source has no object-instancing programs or consumed original InstanceID; source capability retained, owned static MeshRenderer copy remains non-instanced"
                    : null,
                ["OriginalSpsNativeCameraBody"] = originalSpsCameraBodyInputs?.Diagnostics(),
                ["NativeMaterialGlobalsDiagnostic"] = contract.NativeMaterialGlobalsDiagnostic,
                ["NativeFloatGlobalInputs"] = contract.NativeFloatExternalValues ?? Array.Empty<string>(),
                ["NativeMaterialGlobalsProfile"] = contract.NativeMaterialGlobals.ToString(),
                ["StoredNativeMaterialFieldOwner"] = contract.StoredNativeMaterialOwner?.Fields.Owner,
                ["StoredNativeMaterialFields"] = contract.StoredNativeMaterialOwner?.Fields.Names,
                ["StoredNativeMaterialFieldsDeliveryVerified"] = false,
                ["NativeAuthoredMaterialGroups"] = contract.NativeAuthoredMaterialGroups,
                ["NativeParticleAuthoredMaterialGroups"] = nativeParticleMaterialGroups,
                ["DiagnosticNativeMixedMaterialGroups"] = contract.NativeMixedMaterialGroupsDiagnostic,
                ["DiagnosticNativeStaticMixedMaterialGroups"] = contract.NativeStaticMixedMaterialGroupsDiagnostic,
                ["DiagnosticNativeMixedGroupPolicy"] = contract.NativeMixedMaterialGroupsDiagnostic
                    ? "Current native Material/global/renderer precedence retained on the exact controlled static draw or unchanged None-mode trail geometry; no field values are read, synthesized or supplied. Original external producer and numeric/source fidelity remain unfulfilled." : null,
                ["NativeAuthoredMaterialGroupDeliveryVerified"] = false,
                ["NativeMaterialGlobalsDiagnosticPolicy"] = contract.NativeMaterialGlobalsDiagnostic ? "The exact whole native material group stays on the refreshed owned copy; no private buffer, integer cast, HDR decoder values or provider aliases are supplied. Original words, provider values, padding and GPU delivery remain unqualified" : null,
                ["NativePanoramicTextureId"] = nativePanoramicTexture ? (object)nativePanoramicTexture.GetInstanceID() : null,
                ["NativeCubemapHdrCubeId"] = nativeHdrCubemap ? (object)nativeHdrCubemap.GetInstanceID() : null,
                ["NativeGlobalVectorArrays"] = uploadedGlobalArrays.Select(pair => new { Name = pair.Key.Name, ByteOffset = pair.Key.Offset, Components = pair.Key.Components, CurrentElementCount = pair.Value.Length, OriginalProviderVerified = false }).ToArray(),
                ["NativeGlobalTextures"] = borrowedGlobalTextures.Select(pair => new { Name = pair.Key, NativeTextureId = pair.Value ? pair.Value.GetInstanceID() : 0, NativeAbsent = !pair.Value }).ToArray(),
                ["OptionalAudioInput"] = OptionalAudioDiagnostics(),
                ["NativeShaderTextureDefaults"] = nativeShaderTextureDefaults.Select(pair => new { Name = pair.Key, SerializedDefaultName = pair.Value,
                    NativeDefaultName = pair.Value, Dimension = 2, SourceMaterialGetterAbsent = true,
                    StoredNullMaterialOwners = NativeTextureDefaultOwners(contract.Textures.Single(input => input.Name == pair.Key)),
                    ExactNativeMaterialOwner = contract.NativeMaterialOwner(source), NativeMaterialId = source ? source.GetInstanceID() : 0,
                    NativeDeliveryVerified = false }).ToArray(),
                ["NativeShaderTextureDefaultPolicy"] = contract.NativeSpriteFeatures
                    ? "Matching selected Sprite serialized/native texture defaults with live null Material bindings. Stored owner metadata is reported when available. No nonmodifiable texture or effective consumed block override. Null source/copy bindings remain unchanged; engine default pixels/GPU delivery remain unverified"
                    : "Matching Original-2021 serialized/native texture defaults and live null Material bindings; other Materials' stored assignments do not override the engine default. No nonmodifiable texture override. Null bindings remain unchanged; engine default pixels/GPU delivery remain unverified",
                ["OriginalMaterialProfileProvidersVerified"] = false,
                ["ShaderMember"] = contract.Report.SerializedFile, ["ShaderPathId"] = contract.Report.ShaderPathId,
                ["SourceMaterialId"] = source ? source.GetInstanceID() : 0,
                ["OwnedMaterialId"] = Copy ? Copy.GetInstanceID() : 0,
                ["SourceShaderId"] = shader ? shader.GetInstanceID() : 0,
                ["OwnedShaderId"] = Copy && Copy.shader ? Copy.shader.GetInstanceID() : 0,
                ["OwnedShaderName"] = Copy && Copy.shader ? Copy.shader.name : null,
                ["NativeCurrentDepthProperty"] = contract.NativeDepthProperty,
                ["ViewerPass"] = contract.PassIndex, ["NativeViewerPass"] = NativePassIndex,
                ["NativePassProjection"] = nativePassProjection.Diagnostics(), ["NativeNamedMaterialBuffers"] = buffers.Select(buffer => buffer.Contract.Name).ToArray(),
                ["DeclaredNativeBufferNames"] = contract.BufferNames.ToArray(),
                ["Original2021VertexCamera"] = contract.VertexCamera?.Diagnostics(),
                ["Original2021DiagnosticViewPolicy"] = contract.Original2021DiagnosticView ? "Current native paired camera/material inputs at unchanged source addresses; complete original buffer bits, native producers and dispatch remain unfulfilled; native particle bodies rejected and native trails require their separate exact profile" : null,
                ["Original2021NativeDeliveryVerified"] = false,
                ["Original2021NativeTrailDiagnostic"] = contract.Original2021DiagnosticView && nativeParticleDraw && nativeTrailOnlyDraw,
                ["Original2021NativeTrailPolicy"] = contract.Original2021DiagnosticView && nativeParticleDraw && nativeTrailOnlyDraw
                    ? "Existing native None-mode trail RendererList, unchanged streams and exact matrix-only per-draw prefix; private current camera/time and authored Material inputs retain Original-2021 addresses. Original geometry, input words and GPU delivery remain unqualified." : null,
                ["AssociatedCameraFeatureSelection"] = contract.AssociatedCameraFeatureSelection,
                ["NamedGlobalCameraInputs"] = contract.NamedGlobalCameraInputs?.Names,
                ["NamedGlobalCameraUploadFrame"] = contract.NamedGlobalCameraInputs == null ? (int?)null : namedGlobalUploadFrame,
                ["DepthFreeAssociatedCameraSelection"] = contract.MaterialPassSelection?.RequiresDepthFreeAssociatedCameraSelection == true,
                ["AssociatedCameraFeaturePolicy"] = contract.AssociatedCameraFeatureSelection
                    ? "Complete original/output executable and native binding associations; exact stored/native Material owner and all actual varying keyword scopes/states; default input providers retained" : null,
                ["DirectionalAdditive"] = DirectionalAdditiveDiagnostics(),
                ["CurrentSceneShInputs"] = currentSceneShInputs?.Diagnostics(),
                ["CurrentSceneReflectionInputs"] = currentSceneReflectionInputs?.Diagnostics(),
                ["TessellationGeometry"] = contract.UsesTessellationGeometry ? new { GeometryRasterizer = true, DomainArrayOutputRequired = false,
                    CurrentCameraWitnessRecorded = SharedViewport0Camera != null, GeneralRuntimeAdmissionAllowed = false } : null,
                ["TessellationCurrentScreenHeight"] = currentScreenHeightRequired ? new
                {
                    Frame = currentScreenFrame, CameraId = currentScreenCamera ? currentScreenCamera.GetInstanceID() : 0,
                    TargetId = currentScreenTarget ? currentScreenTarget.GetInstanceID() : 0,
                    Width = currentScreenParams.x, Height = currentScreenParams.y,
                    ConsumedScreenMask = 2, NativeDeliveryVerified = false
                } : null,
                ["OriginalSpsViewPolicy"] = contract.OriginalSpsView ? "Current native V/VP/camera arrays at preserved metadata addresses; current XR eye slices are packed in a private Texture2D when a screen resource is consumed. Original source pixels/providers remain unfulfilled" : null,
                ["CameraCapture"] = contract.Capture,
                ["ProvenUnconsumedVertexInputs"] = contract.UnconsumedVertexInputs?.Values.Select(proof => proof.Diagnostics()).ToArray(),
                ["CaptureSourceMaterialId"] = contract.Capture != null && source ? (object)source.GetInstanceID() : null,
                ["CaptureOwnedMaterialId"] = contract.Capture != null && Copy ? (object)Copy.GetInstanceID() : null,
                ["CaptureMainLightColor"] = contract.Capture == null ? null : new[] { mainLightColor.x, mainLightColor.y, mainLightColor.z, mainLightColor.w },
                ["CaptureMainLightPosition"] = contract.Capture == null ? null : new[] { mainLightPosition.x, mainLightPosition.y, mainLightPosition.z, mainLightPosition.w },
                ["CaptureUploadedNumericInputs"] = contract.Capture == null ? null : buffers.SelectMany(buffer => buffer.Contract.Fields
                    .Where(field => field.Rows == 0 && field.Count == 1 && !field.UnreadByProgram && !field.UnconsumedVarying)
                    .Select(field => new { Buffer = buffer.Contract.Name, Field = field.Name,
                        Values = Enumerable.Range(0, field.Components).Select(component => {
                            int word = field.Offset / 4 + component; return buffer.Words[word / 4][word % 4]; }).ToArray() })).ToArray(),
                ["CaptureTextureBindings"] = contract.Capture == null ? null : contract.Textures.Select(input => new
                {
                    input.Name, input.Dimension,
                    SourceTextureId = source.HasProperty(input.Name) && source.GetTexture(input.Name) ? source.GetTexture(input.Name).GetInstanceID() : 0,
                    CopyTextureId = Copy.HasProperty(input.Name) && Copy.GetTexture(input.Name) ? Copy.GetTexture(input.Name).GetInstanceID() : 0
                }).ToArray(),
                ["CameraCaptureBrdfId"] = nativeCaptureBrdf ? (object)nativeCaptureBrdf.GetInstanceID() : null,
                ["CameraCaptureBindCount"] = captureBindCount,
                ["LastCameraCaptureUploadFrame"] = lastCaptureUploadFrame, ["LastCameraCaptureBindFrame"] = lastCaptureBindFrame,
                ["LastCameraCaptureTextureId"] = lastCaptureTextureId, ["LastCameraCaptureCameraId"] = lastCaptureCameraId,
                ["NativeParticleCaptureResourceDelivery"] = nativeParticleCameraPassDraw && contract.Capture != null
                    ? "Consumed capture/BRDF inputs on the unique owned pass Material through queued camera-pass execution; source Materials and renderer blocks unchanged" : null,
                ["NativeRendererCaptureResourceDelivery"] = nativeRendererCaptureDraw
                    ? "Consumed capture/BRDF/depth inputs on the unique owned slot/pass Material through queued native renderer DrawRenderer execution; source materials, renderer blocks and complete slots retained" : null,
                ["CameraCaptureTexelSize"] = new[] { captureTexelSize.x, captureTexelSize.y, captureTexelSize.z, captureTexelSize.w },
                ["CurrentSpsDepthPolicy"] = RequiresCurrentSpsDepth && !RequiresCurrentCameraArrayDepth
                    ? nativeRendererCaptureDraw || nativeParticleCameraPassDraw
                        ? "Current RenderGraph depth on the unique owned native pass Material; frame-owned texture retained through queued execution"
                        : "Current RenderGraph depth in an owned per-draw property block; SPI arrays are copied in native eye order into a frame-owned packed Texture2D with declared read/write dependencies" : null,
                ["CaptureArrayDepthShaderSha256"] = contract.Textures.FirstOrDefault(input => input.CurrentCaptureArrayDepth != null)?.CurrentCaptureArrayDepth.ShaderSha256,
                ["CaptureArrayDepthProgramSha256"] = contract.Textures.FirstOrDefault(input => input.CurrentCaptureArrayDepth != null)?.CurrentCaptureArrayDepth.ProgramSha256,
                ["CaptureArrayDepthHasTexelSizeField"] = contract.Textures.FirstOrDefault(input => input.CurrentCaptureArrayDepth != null)?.CurrentCaptureArrayDepth.HasTexelSizeField,
                ["CurrentDepthTexelSize"] = HasCaptureArrayDepth ? new[] { currentDepthTexelSize.x, currentDepthTexelSize.y, currentDepthTexelSize.z, currentDepthTexelSize.w } : null,
                ["PairedParticleNativeGlobals"] = retainPairedParticleGlobals,
                ["CurrentDepthTexelCameraId"] = HasCaptureArrayDepth ? (int?)currentDepthTexelCameraId : null,
                ["CurrentCameraArrayDepthPolicy"] = HasCaptureArrayDepth
                    ? (contract.HasOriginalSpiPairedCaptureDepth ? "Unchanged Original-SPI sample with linked physical-eye layer. "
                        : "Exact report-associated 2D-to-array rewrite with linked physical-eye layer. ")
                        + "Actual resolved two-slice current-camera depth, matching color/depth origins and camera projection; texel size from that resource before upload. "
                        + (nativeParticleCameraPassDraw ? "Owned particle pass Material." : "Static draw property block.")
                    : RequiresCurrentCameraArrayDepth ? (contract.Textures.Any(input => input.CurrentCameraArrayResourceDepth != null)
                        ? "Exact compiled authored-UV/resource/physical-eye-layer proof; original UV arithmetic retained. "
                        : "Exact compiled UV/layer/view-Z/attenuation proof. ")
                        + "Actual resolved two-slice current-camera depth borrowed without packing. Static meshes retain a per-draw block; the separate legacy particle route uses its owned pass Material and current-frame identity checks" : null,
                ["LegacyNativeParticleArrayDepth"] = legacyNativeParticleArrayDepth,
                ["LegacyStaticArrayDepth"] = legacyStaticArrayDepth,
                ["LastCurrentSpsDepthFrame"] = lastCurrentDepthFrame, ["OriginalSpsNativeDeliveryVerified"] = false,
                ["InactiveLightmapTextures"] = inactiveLightmapTextures.Select(input => input.Name).ToArray(),
                ["ObjectInverseRequired"] = objectInverseRequired, ["ObjectMatrixObserved"] = objectMatrixObserved,
                ["LastObjectMatrixFinite"] = lastObjectFinite, ["LastObjectMatrixDeterminant"] = lastObjectDeterminant,
                ["ObjectInverseFromOwningRenderer"] = lastObjectInverseFromRenderer,
                ["ObjectMatrixPolicy"] = nativeStaticRendererDraw ? "Native static DrawRenderer supplies the canonical engine-owned UnityPerDraw prefix; original transform is observed for submission freshness only"
                    : nativeTrailInputs != null ? "Renderer transform observed for submission freshness only; native TrailRenderer history and canonical object prefix remain engine-owned"
                    : nativeLineInputs != null ? "Renderer transform observed for submission freshness only; native generated line Object0/UnityPerDraw176 remains unobserved and is not privately replaced"
                    : nativeSkinnedDraw ? "Renderer transform observed for submission freshness only; actual engine UnityPerDraw matrix prefix remains unobserved and is not privately replaced"
                    : lastObjectInverseFromRenderer ? "Current owning Renderer.localToWorldMatrix/worldToLocalMatrix retained, including finite singular matrices; both checked again before submission"
                    : "Original forward transform retained, including authored zero scale; inverse-required layouts and current camera matrices remain strictly invertible",
                ["ObjectMatrixDelivery"] = nativeStaticRendererDraw ? "Native static DrawRenderer UnityPerDraw160/176 prefix; original mesh and slot retained; no private matrix group"
                    : nativeTrailInputs != null ? "Native TrailRenderer DrawRenderer with unchanged history, settings and source input ABI; native missing/default values remain unverified"
                    : nativeLineInputs != null ? "Native line DrawRenderer canonical UnityPerDraw160/176 prefix; original generated points/curves/colors/alignment retained; GPU delivery unqualified"
                    : nativeSpriteInputs != null ? "Native Sprite DrawRenderer UnityPerDraw176 prefix; original generated geometry/color/flip retained; GPU delivery unqualified"
                    : nativeParticleCameraPassDraw ? "Native particle DrawRenderer canonical UnityPerDraw160/176 prefix; original emitter/geometry retained; GPU delivery unqualified"
                    : nativeMeshParticleDraw ? "Temporary native mesh-particle DrawRenderer UnityPerDraw176 prefix; no emitter transform override; GPU delivery unverified"
                    : nativeParticleDraw ? "Native particle RendererList UnityPerDraw" + contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Bytes + " matrix prefix; no static transform override"
                    : nativeSkinnedDraw ? "Native DrawRenderer UnityPerDraw consumed prefix; no private renderer/root object-matrix override" : "Private mesh transform buffer",
                ["NativeSkinnedPerDrawDiagnostic"] = nativeSkinnedDraw,
                ["NativeSkinned176ReadProof"] = contract.NativeSkinned176ReadProof?.Diagnostics(),
                ["LegacyVertexCameraSelection"] = contract.LegacyVertexCameraSelection?.Diagnostics(),
                ["NativeStaticRendererPropertyBlocks"] = nativeStaticRendererDraw,
                ["NativeStaticRendererPropertyBlockPolicy"] = nativeStaticRendererDraw && contract.ParticleRole?.Request.StaticMaterialSlot == true
                    ? "Exact original complete renderer array and Material slot remain on the existing stock RendererList. Native null/overlay and block precedence are engine-owned; persistent private camera buffers and state remain guarded. No submesh mapping is asserted."
                    : nativeStaticRendererDraw ? "Exact original renderer/submesh slot submitted with the owned converted pass Material. Whole versus empty/nonempty slot precedence remains engine-owned for retained typed native Material fields; private camera/capture/state and constant-buffer overrides remain guarded. No CPU field reconstruction." : null,
                ["NativeMeshParticleProbe"] = nativeMeshParticleDraw,
                ["NativeSpriteInputs"] = nativeSpriteInputs?.Diagnostics(),
                ["NativeParticleCameraPass"] = nativeParticleCameraPassDraw,
                ["NativeGeneratedTexelSizeDefaults"] = nativeTexelSizeDefaults.Select(pair => new
                {
                    Field = pair.Key, TextureProperty = pair.Value.Name, DefaultName = pair.Value.SerializedDefaultName,
                    RegistrationVector = new[] { nativeTexelSizeRegistrationWords[pair.Key].x, nativeTexelSizeRegistrationWords[pair.Key].y,
                        nativeTexelSizeRegistrationWords[pair.Key].z, nativeTexelSizeRegistrationWords[pair.Key].w },
                    UploadedVector = nativeTexelSizeValues.TryGetValue(pair.Key, out var value) ? new[] { value.x, value.y, value.z, value.w } : null
                }).ToArray(),
                ["NativeGeneratedTexelSizePolicy"] = "Current native Material.GetVector words copied into the exact compiled Float32x4 field; original null texture preserved. No resource, dimensions, singleton mapping or original GPU words are reconstructed.",
                ["NativeMaterialGlobalsProbe"] = nativeMaterialGlobalsProbe,
                ["NativeMaterialGlobalsPolicy"] = nativeMaterialGlobalsProbe ? "Temporary exact Cherry shade base0: whole compiled $Globals remains on the owned native Material copy; no private group binding, guessed default texture, texel-size word or original provider is supplied. Generated default texture/size, native _LightColor0 and other group values/bits/GPU delivery remain unqualified" : null,
                ["NativeMaterialGlobalsSourceMaterialId"] = nativeMaterialGlobalsProbe && source ? (object)source.GetInstanceID() : null,
                ["NativeMaterialGlobalsSourceMainTextureAbsent"] = nativeMaterialGlobalsProbe ? (object)!source.GetTexture("_MainTex") : null,
                ["NativeMaterialGlobalsGroup"] = nativeMaterialGlobalsProbe ? contract.Buffers.Where(buffer => buffer.Name == "$Globals").Select(buffer => new
                    { buffer.Name, buffer.Bytes, Fields = buffer.Fields.Select(field => new { field.Name, field.Offset, field.Type, field.Components, field.Rows, field.Count, field.ArraySize }).ToArray() }).ToArray() : null,
                ["NativeMaterialGlobalsDeliveryVerified"] = false,
                ["OriginalSpsNativeGlobals"] = contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                    ? contract.Buffers.Where(buffer => buffer.Name == "$Globals").Select(buffer => new
                    {
                        buffer.Name, buffer.Bytes, ExactStoredMaterialOwner = contract.NativeMaterialOwner(source),
                        Fields = buffer.Fields.Select(field => new { field.Name, field.Offset, field.Type, field.Components }).ToArray(),
                        Policy = "Complete unchanged original-SPS material group remains engine-owned on the refreshed copy; Float/Range and Int32 encoding, unexposed native values and padding are not privately reconstructed; GPU words/delivery remain unverified"
                    }).ToArray() : null,
                ["NativeSkinnedPerDrawPolicy"] = nativeSkinnedDraw ? "Actual engine DrawRenderer object matrices and WorldTransformParams at exact160/176 prefix addresses; ordinary176 additionally proves selected-program read confinement. Original mesh, skin weights, bones and source material slots retained. Native buffer/GPU delivery requires target-player proof" : null,
                ["NativeSkinnedPerDrawDeliveryVerified"] = false,
                ["PrimarySubshader"] = 0, ["PrimaryPassCount"] = contract.PrimaryPassCount, ["AuthoredFallback"] = contract.AuthoredFallback,
                ["NativeSubshaderPassCountsAtRegistration"] = nativeSubshaderPassCounts.ToArray(), ["AppendedFallbackSubshadersScheduled"] = false,
                ["UnservicedUnconsumedVaryingFields"] = contract.Buffers.SelectMany(b => b.Fields).Where(f => f.UnconsumedVarying && !source.HasProperty(f.Name)).Select(f => f.Name).ToArray(),
                ["RetainedUnreadNativeFields"] = contract.Buffers.SelectMany(b => b.Fields.Where(f => f.UnreadByProgram && (f.RequiresUnreadProof || !source.HasProperty(f.Name)))
                    .Select(f => b.Name + "/" + f.Name)).ToArray(),
                ["UnreadNativeFieldPolicy"] = "Exact selected added SPI stage operands prove no executable read of the retained metadata byte range; relative or ambiguous addressing prevents this exemption",
                ["UnconsumedVaryingPolicy"] = "Exact compiled SPI links prove these reads reach only fragment-unused varyings; no original values, providers or eye-offset aliases are supplied",
                ["DiagnosticNativeFields"] = diagnosticFields.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                ["DiagnosticTextures"] = controlledTextures.Keys.ToArray(), ["UploadCount"] = UploadCount,
                ["RequiredViewerKeywords"] = contract.RequiredViewerKeywords.ToArray(),
                ["InactiveShadowTextures"] = inactiveShadowTextures.Select(t => t.Name).ToArray(),
                ["InactiveOriginalInstanceBuffers"] = inactiveInstanceBuffers.Select(buffer => buffer.Name).ToArray(),
                ["OriginalMaterialPermitsInstancing"] = source && source.enableInstancing,
                ["OriginalInstancingPolicy"] = "Separate static mesh draws select a converted non-instanced variant; typed instance buffers remain unbound and activating INSTANCING_ON rejects. Original instanced execution remains unverified.",
                ["CameraInputMode"] = UploadCount == 0 ? "NotObserved" : LastUploadWasTwoEye ? "TwoEyeSinglePassCamera" : "SingleViewControlledPreview",
                ["DistinctCameraEyesObserved"] = UploadCount > 0 && LastUploadWasTwoEye, ["StereoWitness"] = false,
                ["UnlistedBytes"] = contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals
                    ? "Private camera buffers retain their diagnostic padding policy; the whole native $Globals payload and padding are left to Unity without private replacement. Original native bits remain unverified"
                    : "Controlled zero padding and unconsumed native metadata; original native bytes are not recovered",
                ["AuthoredInputs"] = "Source material getters, original textures/transforms; refreshed each camera frame",
                ["MainLightInputs"] = nativeMaterialGlobalsProbe ? "Private camera-group current inputs remain; shade base0 $Globals/_LightColor0 is left to native current Material state and is unqualified; original lights/shadows are not recovered"
                    : "Current URP main directional light color/world direction, or URP no-light defaults; original lights/shadows are not recovered",
                ["CurrentMainLightColor"] = new[] { mainLightColor.x, mainLightColor.y, mainLightColor.z, mainLightColor.w },
                ["CurrentMainLightPosition"] = new[] { mainLightPosition.x, mainLightPosition.y, mainLightPosition.z, mainLightPosition.w },
                ["OriginalNativeProbeOrCaptureRecovered"] = false, ["GpuProgramSelectionOrBufferDeliveryProven"] = false,
                ["LateLatch"] = "No native late-latch registration; matrix inputs sampled during the current camera's execution",
                ["DeferredRequirements"] = contract.UnfulfilledRequirements.ToArray()
            };
            if (nativeLineInputs != null) result["NativeLineInputs"] = nativeLineInputs.Diagnostics();
            if (nativeTrailInputs != null) result["NativeTrailInputs"] = nativeTrailInputs.Diagnostics();
            return result;
        }
    }
}
