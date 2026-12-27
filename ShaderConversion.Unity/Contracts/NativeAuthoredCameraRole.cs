using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>An exact stored Material owner retaining its complete authored single camera-pass family.</summary>
    public sealed class PreparedNativeAuthoredCameraMaterial
    {
        internal PreparedNativeAuthoredCameraMaterial(string member, long material, ShaderConversionReport report, PreviewMaterialPassFamily family,
            NativeCameraArtifact cameraArtifact = null, CurrentMonoLineDepthRole currentMonoLineDepth = null, PreparedMaterialSourceOwner sourceOwner = null,
            PreparedCoverageAlphaShader coverageAlpha = null)
        {
            SerializedFile = member; MaterialPathId = material; Report = report; Family = family; CameraArtifact = cameraArtifact;
            CurrentMonoLineDepth = currentMonoLineDepth; SourceOwner = sourceOwner; CoverageAlpha = coverageAlpha;
        }
        /// <summary>Exact serialized member retaining the original Material and Shader.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged local stored Material identity.</summary>
        public long MaterialPathId { get; }
        /// <summary>The complete original report instance; historical source obligations remain attached.</summary>
        public ShaderConversionReport Report { get; }
        internal PreviewMaterialPassFamily Family { get; }
        internal PreparedMaterialSourceOwner SourceOwner { get; }
        internal string MaterialMemberId => SourceOwner?.Material.MemberId ?? SerializedFile;
        internal string ShaderMemberId => SourceOwner?.Shader.MemberId ?? Report.SerializedFile;
        internal CurrentMonoLineDepthRole CurrentMonoLineDepth { get; }
        /// <summary>Optional independently replayed private camera projection; the original source roles remain unadmitted.</summary>
        public NativeCameraArtifact CameraArtifact { get; }
        /// <summary>True for the explicit target-URP depth role, restricted to original one-slot native LineRenderers.</summary>
        public bool UsesCurrentUrpLineDepth => CurrentMonoLineDepth != null;
        internal PreparedCoverageAlphaShader CoverageAlpha { get; }
        /// <summary>True when a verified coverage-only color pass leaves the opted-in host's bloom alpha untouched.</summary>
        public bool PreservesTargetBloomAlpha => CoverageAlpha?.Adaptation == PreparedInputAdaptation.PreserveTargetBloomAlpha;
    }

    // This capability does not fulfill historical source inputs. It binds the unchanged complete source
    // family to the existing current-camera/DrawRenderer adapter, independently of whole-report admission.
    internal static class NativeAuthoredCameraRole
    {
        internal static PreviewMaterialPassFamily Read(byte[] bytes, ShaderConversionReport report,
            PreviewMaterialArtifactSnapshot snapshot = null)
        {
            if (AuthoredTimeNativeCameraRole.Applies(report)) AuthoredTimeNativeCameraRole.Authenticate(bytes, report);
            if (CurrentMonoNativeTimeRole.Applies(report)) PreviewMonoShaderContract.AuthenticateCurrentMonoNativeTime(bytes, report);
            bool currentMonoCamera = CurrentMonoNativeCameraRole.Applies(report);
            if (currentMonoCamera) PreviewMonoShaderContract.AuthenticateCurrentMonoNativeCamera(bytes, report);
            bool timedSurface = CurrentMonoRainbowSurfaceRole.Applies(report);
            if (timedSurface) PreviewMonoShaderContract.AuthenticateTimedSurfaceCamera(bytes, report);
            bool cameraSurface = report.RuntimeRequirements.Any(requirement => requirement.Kind == "MonoToSpiCameraSurfaceSelection");
            if (cameraSurface) RequireEquivalentCameraSurface(report);
            var family = (cameraSurface || timedSurface)
                ? PreviewMonoShaderContract.ReadEquivalentCameraSurfaceFamily(bytes, report, snapshot, timedSurface)
                : PreviewMonoShaderContract.ReadNativeAuthoredMaterialGroupsFamily(bytes, report, snapshot);
            foreach (var requirement in report.RuntimeRequirements)
                switch (requirement.Kind)
                {
                    case "StaticMonoOriginalPassSelection":
                    case "StaticMonoOriginalBuffer":
                    case "StaticMonoRetainedMixedProps" when requirement.BindingName == "$Globals" && requirement.PassIndex == 0 && requirement.SubShaderIndex == 0:
                    case "StaticMonoSameEyeNativeFields":
                    case "StaticMonoOriginalResource":
                        break;
                    case "MonoToSpiNativeBinding":
                    case "MonoToSpiLitGlowSiblingBindings":
                        RequireSoleMonoRequirement(report, requirement, requirement.Kind == "MonoToSpiNativeBinding"
                            ? "UnityStereoViewBuffer" : "OriginalLitGlowSiblingDraw");
                        break;
                    case "MonoToSpiLitGlowBindings":
                    case CurrentMonoNativeCameraRole.Metallic:
                    case CurrentMonoNativeCameraRole.MatCap:
                    case "MonoToSpiMatCapBindings":
                    case "MonoToSpiMatCapMaterialDraw":
                    case "MonoToSpiFresnelSelection":
                    case "MonoToSpiFresnelBindings":
                    case "MonoToSpiFresnelProperties":
                        // Authentication above already checked every entry in this report.
                        if (!currentMonoCamera) throw new NotSupportedException("Camera requirement lacks its matching source selection.");
                        break;
                    case "OriginalTextureTransformDraw":
                        RequireSoleMonoRequirement(report, requirement, "Original2019_3TextureTransform");
                        if (!report.MonoToSpi.Variants.Any(variant => !variant.Vertex)
                            || report.MonoToSpi.Variants.Any(variant => !variant.Vertex
                                && (!variant.MaterialOnlyFragment || !variant.FragmentProgramUnchanged)))
                            throw new NotSupportedException("The texture-transform camera role requires unchanged Material-only fragments.");
                        break;
                    case "MonoToSpiTextureColorBindings":
                        RequireSoleMonoRequirement(report, requirement, "OriginalTextureColorDraw");
                        if (!report.MonoToSpi.Variants.Any(variant => !variant.Vertex)
                            || report.MonoToSpi.Variants.Any(variant => !variant.Vertex
                                && (!variant.MaterialOnlyFragment || !variant.FragmentProgramUnchanged)))
                            throw new NotSupportedException("The texture-color camera role requires unchanged Material-only fragments.");
                        break;
                    case "MonoToSpiDebrisBindings":
                    case "MonoToSpiDebrisPassScheduling":
                        RequireSoleMonoRequirement(report, requirement, requirement.Kind == "MonoToSpiDebrisBindings"
                            ? "UnityPerDraw" : "RenderTypeOpaque");
                        if (!string.IsNullOrEmpty(report.MonoToSpi.Pass.LightMode)
                            || !report.MonoToSpi.Variants.Any(variant => !variant.Vertex)
                            || report.MonoToSpi.Variants.Any(variant => !variant.Vertex
                                && (variant.MaterialOnlyFragment || !variant.FragmentProgramUnchanged || !variant.UsesFragmentDiscard)))
                            throw new NotSupportedException("The retained object-fragment camera role requires its unchanged opaque discard family.");
                        break;
                    case "MonoToSpiSurfaceSelection":
                    case "MonoToSpiSurfaceBindings":
                    case "MonoToSpiSurfaceProperties":
                        RequireSurfaceCameraRequirement(report, requirement); break;
                    case "MonoToSpiCameraSurfaceSelection" when family.HasEquivalentCameraSurfaceSelectors:
                    case "MonoToSpiCameraSurfaceBindings" when family.HasEquivalentCameraSurfaceSelectors:
                    case "MonoToSpiCameraSurfaceMaterialDraw" when family.HasEquivalentCameraSurfaceSelectors:
                        break;
                    case CurrentMonoRainbowSurfaceRole.Selection when timedSurface:
                    case CurrentMonoRainbowSurfaceRole.Bindings when timedSurface:
                    case CurrentMonoRainbowSurfaceRole.Properties when timedSurface:
                        break;
                    case "PassRouting":
                        if (family.HasEquivalentCameraSurfaceSelectors) RequireSoleMonoRequirement(report, requirement, report.MonoToSpi.Pass.LightMode);
                        else if (CurrentMonoNativeTimeRole.Applies(report)) CurrentMonoNativeTimeRole.RequireRequirement(report, requirement);
                        else if (!currentMonoCamera) RequireSurfaceCameraRequirement(report, requirement);
                        break;
                    case "MonoToSpiFragmentNativeTime":
                    case "MonoToSpiNativeTimeTrailInputs":
                    case "MonoToSpiNativeTimeTrailInstancingCapability":
                    case "MonoToSpiRegularNativeTimeInputs":
                    case "MonoToSpiRegularNativeTimeInstancingCapability":
                    case "MonoToSpiNativeTimeTextureInputs":
                    case "MonoToSpiNativeTimeTextureInstancingCapability":
                        CurrentMonoNativeTimeRole.RequireRequirement(report, requirement); break;
                    case "AuthoredTimeOriginalDraw":
                    case "AuthoredTimeOriginalBuffer":
                        AuthoredTimeNativeCameraRole.RequireRequirement(report, requirement); break;
                    case "MaterialKeyword":
                        if (requirement.BindingName != SupportContract.Keyword
                            || requirement.SubShaderIndex.HasValue || requirement.PassIndex.HasValue)
                            throw new NotSupportedException("Native-authored camera execution cannot own another global Material selector.");
                        break;
                    case "OriginalAuthoredSubshaderSelection":
                        var selection = requirement.AuthoredSubshaderSelection;
                        if (selection == null || selection.AuthoredSubshaderCount != 1 || selection.AuthoredPasses?.Count != 1
                            || selection.AuthoredPasses[0].SubShaderIndex != 0 || selection.AuthoredPasses[0].PassIndex != 0)
                            throw new NotSupportedException("Native-authored camera execution requires the complete sole authored source role.");
                        break;
                    default:
                        throw new NotSupportedException("Native-authored camera execution supplies no producer for " + requirement.Kind + ".");
                }
            return family;
        }

        private static void RequireEquivalentCameraSurface(ShaderConversionReport report)
        {
            var descriptor = report.MonoToSpi;
            if (descriptor == null || !descriptor.OriginalMonoOnly || descriptor.Pass.Lighting
                || !string.Equals(descriptor.Pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Equivalent camera surface execution requires its original unlit ForwardBase pass.");
            RequireWide("MonoToSpiCameraSurfaceSelection", "OriginalCameraSurfaceSelectors");
            RequireWide("MonoToSpiCameraSurfaceBindings", "UnityStereoViewBuffer");
            RequireWide("MonoToSpiCameraSurfaceMaterialDraw", "OriginalCameraSurfaceMaterial");
            if (report.RuntimeRequirements.Count(requirement => requirement.Kind == "PassRouting") != 1)
                throw new NotSupportedException("Equivalent camera surface execution requires its sole original pass routing obligation.");

            void RequireWide(string kind, string name)
            {
                var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == kind).ToArray();
                if (requirements.Length != 1 || requirements[0].BindingName != name
                    || requirements[0].SubShaderIndex.HasValue || requirements[0].PassIndex.HasValue)
                    throw new NotSupportedException("Equivalent camera surface execution lacks its complete original obligation: " + kind + ".");
            }
        }

        private static void RequireSurfaceCameraRequirement(ShaderConversionReport report, ShaderRuntimeRequirement requirement)
        {
            var bindings = new Dictionary<string, string>(StringComparer.Ordinal) {
                ["MonoToSpiSurfaceSelection"] = "DIRECTIONAL", ["MonoToSpiSurfaceBindings"] = "UnityStereoViewBuffer",
                ["MonoToSpiSurfaceProperties"] = "Props", ["PassRouting"] = report.MonoToSpi?.Pass.LightMode
            };
            foreach (var expected in bindings)
            {
                var matches = report.RuntimeRequirements.Where(item => item.Kind == expected.Key).ToArray();
                if (matches.Length != 1) throw new NotSupportedException("Surface camera execution requires its complete exact source selection/binding/property/routing obligations.");
                RequireSoleMonoRequirement(report, matches[0], expected.Value);
            }
            var descriptor = report.MonoToSpi;
            if (!string.Equals(descriptor.Pass.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                || descriptor.Variants.Count != report.StageConversions.Count
                || !descriptor.Variants.Any(variant => variant.Vertex) || !descriptor.Variants.Any(variant => !variant.Vertex)
                || descriptor.Variants.Any(variant => !variant.GlobalKeywords.Contains("DIRECTIONAL") || variant.LocalKeywords.Count != 0
                    || variant.GlobalKeywords.Any(key => key != "DIRECTIONAL" && key != "LIGHTPROBE_SH" && key != "SHADOWS_SCREEN" && key != "VERTEXLIGHT_ON")
                    || !variant.Vertex && (variant.MaterialOnlyFragment || variant.FragmentProgramUnchanged)))
                throw new NotSupportedException("Surface camera execution lacks its complete native object/current-camera/material source family.");
            RequireSoleMonoRequirement(report, requirement, bindings[requirement.Kind]);
        }

        internal static OriginalAuthoredSubshaderSelectionData ReadManualPrimary(PreviewMonoShaderContract contract)
        {
            if (string.IsNullOrEmpty(contract.AuthoredFallback) || string.Equals(contract.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase)) return null;
            if (contract.SubshaderIdentity != null || contract.ConsumerSubshaderOwnership != null
                || !OwnedShaderSelection.CanSupportReport(contract.Report, out var reason))
                throw new NotSupportedException("Manual native-authored primary selection lacks its exact sole authored source authority.");
            var selection = contract.Report.RuntimeRequirements.SingleOrDefault(item => item.Kind == OwnedShaderSelection.AuthoredPrimaryKind)?.AuthoredSubshaderSelection;
            if (selection == null || selection.FallbackName != contract.AuthoredFallback || contract.PassIndex != 0
                || !string.Equals(selection.AuthoredPasses[0].LightMode, contract.LightMode, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Manual native-authored primary selection differs from its retained fallback/pass witness.");
            return selection;
        }

        private static void RequireSoleMonoRequirement(ShaderConversionReport report,
            ShaderRuntimeRequirement requirement, string binding)
        {
            if (report.MonoToSpi == null || !report.MonoToSpi.OriginalMonoOnly
                || report.MonoToSpi.Pass.SubShaderIndex != 0 || report.MonoToSpi.Pass.PassIndex != 0
                || requirement.SubShaderIndex != 0 || requirement.PassIndex != 0 || requirement.BindingName != binding)
                throw new NotSupportedException("Native-authored camera execution lacks its exact sole-pass MONO source descriptor.");
        }

        internal static void RequireInputs(LoadedNativeAuthoredCameraMaterial owner, PreviewMonoShaderContract contract, Material source,
            OriginalAuthoredSubshaderSelectionData manualPrimary, NativeCameraPrimarySelection primarySelection, bool admittedManual = false)
        {
            var shader = source ? source.shader : null;
            if (!shader || shader != owner.OriginalShader || contract == null
                || source.enableInstancing && !contract.HasPreparedNativeCameraStaticCapability)
                throw new NotSupportedException("The selected native-authored camera role needs another source, scheduling or native-input service.");

            // Admission authenticates the report, native layout and buffer declarations.
            // The live texture assignments, material owners and driver inputs below still
            // need checking at submission, including after the graph was recorded.
            if (!admittedManual && (!HasPreparedPassShape(contract)
                || !(string.IsNullOrEmpty(contract.LightMode) || string.Equals(contract.LightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || (contract.NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact
                        || contract.NativeCameraExecutionArtifact is Original2021PlayerCameraArtifact player && player.OwnsQualifiedContract(contract))
                        && string.Equals(contract.LightMode, "SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                || !(string.IsNullOrEmpty(contract.AuthoredFallback) || string.Equals(contract.AuthoredFallback, "False", StringComparison.OrdinalIgnoreCase)
                    || manualPrimary != null && ReferenceEquals(manualPrimary, ReadManualPrimary(contract))
                    || primarySelection?.Owns(contract, source) == true)
                || !(contract.NativeAuthoredMaterialOwnerFamily?.OwnsNativeAuthoredMaterialContract(contract) == true
                    || contract.TypedCameraMaterialOwner?.Owns(contract, source) == true)
                || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)
                || contract.CurrentUrpForward != null || contract.NativeReflection != null || contract.Capture != null
                || contract.NativeScheduling != null || contract.NativeVariantSelection != null || contract.OriginalSpiCamera != null
                || contract.Original2021DiagnosticView || contract.OriginalSpsView || contract.RequiresSingleViewCamera
                || contract.RequiresNativeGlobalArrayProvider || contract.RequiresCurrentCameraArrayDepth && !contract.HasStaticCameraDepth || contract.LegacyParticleArrayDepth
                || contract.CurrentBloomFog || contract.NativeMixedMaterialGroupsDiagnostic || contract.TriangleGeometryStage
                || contract.Tessellation != null || contract.PairedGeometry != null || contract.SourceControlGeometry != null))
                throw new NotSupportedException("The selected native-authored camera role needs another source, scheduling or native-input service.");

            if (contract.NativeCameraExecutionArtifact?.ExecutionPassCount > 1 && !source.GetShaderPassEnabled(contract.LightMode))
                throw new NotSupportedException("An ordered camera primary LightMode was disabled; re-register the complete family.");
            if (CurrentMonoNativeTimeRole.Applies(contract.Report)) CurrentMonoNativeTimeRole.RequireInputs(contract, source);
            if (AuthoredTimeNativeCameraRole.Applies(contract.Report)) AuthoredTimeNativeCameraRole.RequireInputs(contract, source);
            if (CurrentMonoNativeCameraRole.Applies(contract.Report)) CurrentMonoNativeCameraRole.RequireInputs(contract, source);
            if (contract.StaticCameraInputOwners != null && (!(contract.NativeMaterialOwner(source) is long inputOwner)
                || Array.IndexOf(contract.StaticCameraInputOwners, inputOwner) < 0))
                throw new NotSupportedException("The static camera input has no matching stored Material owner.");
            if (!admittedManual) RequireBufferLayout(contract, source);
            foreach (var input in contract.Textures)
            {
                if ((contract.HasStaticCameraDepth || contract.UsesStaticSceneCube || contract.IsDisabledStaticVolume(input)) && !source.HasProperty(input.Name))
                    continue;
                if (input.OptionalNativeGlobal && (contract.NativeCameraExecutionArtifact is OriginalSpiStaticCameraArtifact
                        || contract.NativeCameraExecutionArtifact == null && contract.NativeAuthoredMaterialOwnerFamily != null)
                    && !source.HasProperty(input.Name) && contract.NativeMaterialOwner(source) is long ownerId
                    && contract.OptionalNativeGlobalMaterialOwners.Contains(ownerId))
                    continue;
                if (input.UsesCurrentCameraArrayDepth || input.CurrentCaptureArrayDepth != null || input.OptionalNativeGlobal
                    || !source.HasProperty(input.Name))
                    throw new NotSupportedException("Native-authored camera execution requires an exact authored texture property: " + input.Name + ".");
                int index = owner.AuthoredTexturePropertyIndex(input.Name);
                if (shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || (int)shader.GetPropertyTextureDimension(index) != input.Dimension)
                    throw new NotSupportedException("Native-authored texture declaration changed: " + input.Name + ".");
                var texture = source.GetTexture(input.Name);
                if (texture)
                {
                    if ((int)texture.dimension != input.Dimension)
                        throw new NotSupportedException("Native-authored texture assignment has another dimension: " + input.Name + ".");
                }
                else
                {
                    if (contract.MaterialTextureDefaults == null || !contract.MaterialTextureDefaults.TryGetValue(input.Name, out var declaration))
                        throw new NotSupportedException("A null authored texture lacks its exact stored default: " + input.Name + ".");
                    PreviewMonoBindings.RequireNativeShaderTextureDefaultForOwner(declaration, shader.GetPropertyType(index),
                        shader.GetPropertyTextureDimension(index), shader.GetPropertyTextureDefaultName(index), contract.NativeMaterialOwner(source));
                }
            }
        }

        private static void RequireBufferLayout(PreviewMonoShaderContract contract, Material source)
        {
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.Bytes <= 0 || buffer.Bytes > 65536 || buffer.Bytes % 16 != 0 || buffer.Fields.Length == 0)
                    throw new NotSupportedException("Native-authored camera execution requires a complete bounded declared buffer: " + buffer.Name + ".");
                if (buffer.DeferredOriginalInstancing)
                    throw new NotSupportedException("Native-authored camera execution has no object-instancing producer.");
                if (contract.UsesDisabledStaticVolume && buffer.Name == "UnityProbeVolume") continue;
                if (buffer.Name == "UnityPerDraw" || contract.RetainsNativeMaterialBuffer(buffer.Name)) continue;
                if (!PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name))
                    throw new NotSupportedException("A non-native Material buffer has no complete producer: " + buffer.Name + ".");
                foreach (var field in buffer.Fields)
                {
                    if (!source.HasProperty(field.Name) && (field.UnreadByProgram || field.UnconsumedVarying)) continue;
                    if (source.HasProperty(field.Name) || !CurrentCameraField(field) && !contract.IsLegacySceneVector(buffer.Name, field)
                        && !(buffer.Bytes == 1088 && contract.IsStaticDepthViewMatrix(buffer.Name, field))
                        && !contract.IsStaticLightingField(buffer, field) && !contract.IsStaticSceneDecode(buffer.Name, field)
                        && !(buffer.Bytes == 1088 && contract.IsStaticProjection(buffer.Name, field))
                        && !(contract.NativeCameraExecutionArtifact is StructuralMaterialCameraArtifact camera
                            && camera.UrpMainLightBinding == buffer.Name && field.Name == "_WorldSpaceLightPos0"))
                        throw new NotSupportedException("Native-authored camera execution has no exact current producer for " + buffer.Name + "/" + field.Name + ".");
                }
            }
        }

        internal static bool HasPreparedPassShape(PreviewMonoShaderContract contract)
        {
            var artifact = contract?.NativeCameraExecutionArtifact ?? contract?.TypedCameraMaterialGroups?.Artifact;
            if (artifact?.ExecutionPassCount > 1)
                return artifact.OwnsExecutionContract(contract);
            return contract != null && contract.PrimaryPassCount == 1 && contract.PassIndex == 0
                && contract.AuthoredSubshaderPassCounts != null && contract.AuthoredSubshaderPassCounts.Length == 1
                && contract.AuthoredSubshaderPassCounts[0] == 1 && contract.SerializedPassTypes != null
                && contract.SerializedPassTypes.Length == 1 && contract.SerializedPassTypes[0] == 0;
        }

        internal static bool CurrentCameraField(PreviewMonoShaderContract.Field field)
        {
            if (field.Type != 0 || field.RequiresUnreadProof || field.Components < 1 || field.Components > 4) return false;
            bool stereo = field.Name == "unity_StereoMatrixV" || field.Name == "unity_StereoMatrixVP" || field.Name == "unity_StereoWorldSpaceCameraPos";
            bool matrix = field.Name == "unity_StereoMatrixV" || field.Name == "unity_StereoMatrixVP";
            if (field.Count != (stereo ? 2 : 1) || field.ArraySize != (stereo ? 2 : 0)
                || field.Rows != (matrix ? 4 : 0)) return false;
            if (matrix) return field.Components == 4;
            switch (field.Name)
            {
                case "unity_StereoWorldSpaceCameraPos": case "_WorldSpaceCameraPos": return field.Components == 3 || field.Components == 4;
                case "_Time": case "_SinTime": case "_CosTime": case "unity_DeltaTime":
                case "_ProjectionParams": case "_ScreenParams": case "_ZBufferParams": case "unity_OrthoParams": return field.Components == 4;
                default: return false;
            }
        }

        internal static bool NeedsInheritedChannel(Mesh mesh, PreviewMonoShaderContract contract)
        {
            foreach (int channel in contract.Channels)
                if (!mesh.HasVertexAttribute(SourceAttribute(channel))) return true;
            return false;
        }

        private static VertexAttribute SourceAttribute(int channel)
        {
            switch (channel)
            {
                case 0: return VertexAttribute.Position;
                case 1: return VertexAttribute.Normal;
                case 2: return VertexAttribute.Tangent;
                case 3: return VertexAttribute.Color;
                case 4: return VertexAttribute.TexCoord0;
                case 5: return VertexAttribute.TexCoord1;
                case 6: return VertexAttribute.TexCoord2;
                case 7: return VertexAttribute.TexCoord3;
                default: throw new NotSupportedException("Native-authored camera execution has no source vertex-channel provider for " + channel + ".");
            }
        }

        internal static void RequireMesh(Mesh mesh, PreviewMonoShaderContract contract, INativeMeshInputReceipt nativeInputs = null)
            => CheckMesh(mesh, contract, nativeInputs, retainMissingUvs: false);

        // Only the retained Forward helper republishes this exact, unlightmapped
        // static Mesh with the original vertex selection for both camera roles.
        // Leave missing UVs to Unity's native binding, without inventing UV values.
        internal static bool RequireRetainedCurrentMesh(Mesh mesh, PreviewMonoShaderContract contract,
            RetainedCurrentMaterialUse use, RetainedStockMeshProducer producer, int materialCount)
            => CheckMesh(mesh, contract, null, producer == null && mesh && materialCount >= mesh.subMeshCount
                && contract.CurrentUrpForward != null && ReferenceEquals(contract.Channels, use.OriginalSelection.Contracts[0].Channels), use);

        private static bool CheckMesh(Mesh mesh, PreviewMonoShaderContract contract, INativeMeshInputReceipt nativeInputs, bool retainMissingUvs,
            RetainedCurrentMaterialUse currentUse = null)
        {
            if (!mesh) throw new NotSupportedException("Native-authored camera execution requires its original static mesh.");
            if (!mesh.HasVertexAttribute(VertexAttribute.Position))
                throw new NotSupportedException("Native-authored camera execution requires the original mesh Position attribute.");
            nativeInputs?.Validate(mesh, contract);
            bool inherited = false;
            foreach (int channel in contract.Channels)
            {
                var attribute = SourceAttribute(channel);
                if (mesh.HasVertexAttribute(attribute) || nativeInputs?.RetainsMissing(attribute) == true) continue;
                if (!retainMissingUvs || attribute < VertexAttribute.TexCoord0 || attribute > VertexAttribute.TexCoord3)
                    throw new NotSupportedException("Native-authored camera execution requires the declared original mesh channel " + attribute + ".");
                if (currentUse != null && currentUse.IsProvedUnconsumedVertexChannel(channel)) continue;
                inherited = true;
            }
            return inherited;
        }
    }

    internal sealed class LoadedNativeAuthoredCameraMaterial
    {
        internal readonly LoadedCurrentUrpForwardBundle Bundle;
        internal readonly PreparedNativeAuthoredCameraMaterial Prepared;
        internal readonly Material Source;
        internal readonly Shader OriginalShader;
        internal readonly Shader PrivateShader;
        private Dictionary<string, int> authoredTexturePropertyIndices;

        internal LoadedNativeAuthoredCameraMaterial(LoadedCurrentUrpForwardBundle bundle, PreparedNativeAuthoredCameraMaterial prepared)
        {
            Bundle = bundle; Prepared = prepared;
            Source = bundle.Get(prepared.MaterialMemberId, prepared.MaterialPathId) as Material;
            OriginalShader = bundle.Get(prepared.ShaderMemberId, prepared.Report.ShaderPathId) as Shader;
            if (prepared.CameraArtifact != null)
                PrivateShader = bundle.Get(prepared.ShaderMemberId, prepared.CameraArtifact.PrivateShaderPathId) as Shader;
            else if (prepared.CurrentMonoLineDepth != null)
                PrivateShader = bundle.Get(prepared.ShaderMemberId, prepared.CurrentMonoLineDepth.DepthProperty.DerivedShaderPathId) as Shader;
            else if (prepared.CoverageAlpha != null)
                PrivateShader = bundle.Get(prepared.ShaderMemberId, prepared.CoverageAlpha.PathId) as Shader;
            Validate();
        }
        internal void Validate()
        {
            if (!Source || !OriginalShader || Source.shader != OriginalShader
                || Bundle.Get(Prepared.MaterialMemberId, Prepared.MaterialPathId) != Source
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.Report.ShaderPathId) != OriginalShader
                || !Bundle.ShaderReports.TryGetValue(OriginalShader, out var report) || !ReferenceEquals(report, Prepared.Report))
                throw new NotSupportedException("A native-authored camera Material lost its exact loaded source/report getters.");
            if (Prepared.CameraArtifact != null && (!PrivateShader || PrivateShader == OriginalShader || !PrivateShader.isSupported
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.CameraArtifact.PrivateShaderPathId) != PrivateShader
                || PrivateShader.name != Prepared.CameraArtifact.PrivateShaderName
                || !ReferenceEquals(Prepared.CameraArtifact.Report, Prepared.Report)))
                throw new NotSupportedException("A projected native-authored camera Material lost its exact private Shader getter/proof.");
            if (Prepared.CurrentMonoLineDepth != null && (!PrivateShader || PrivateShader == OriginalShader || !PrivateShader.isSupported
                || Bundle.Get(Prepared.ShaderMemberId, Prepared.CurrentMonoLineDepth.DepthProperty.DerivedShaderPathId) != PrivateShader
                || PrivateShader.name != Prepared.CurrentMonoLineDepth.DepthProperty.NativeShaderName
                || !ReferenceEquals(Prepared.CurrentMonoLineDepth.Family.Report, Prepared.Report)))
                throw new NotSupportedException("A current MONO line-depth Material lost its exact private Shader getter/proof.");
            if (Prepared.CoverageAlpha is { } coverage && (!PrivateShader || PrivateShader == OriginalShader || !PrivateShader.isSupported
                || Bundle.Get(Prepared.ShaderMemberId, coverage.PathId) != PrivateShader || PrivateShader.name != coverage.Name
                || !ReferenceEquals(coverage.Report, Prepared.Report) || PrivateShader.subshaderCount != 1 || PrivateShader.passCount != 1
                || PrivateShader.GetPassCountInSubshader(0) != 1))
                throw new NotSupportedException("A coverage-alpha Material lost its exact private Shader getter/proof.");
        }
        // Admission proves unique declared indices on the immutable loaded Shader. Live values and ownership are still checked on use.
        internal int AuthoredTexturePropertyIndex(string name)
        {
            if (authoredTexturePropertyIndices != null && authoredTexturePropertyIndices.TryGetValue(name, out int cached))
                return cached;
            int found = -1;
            int count = OriginalShader.GetPropertyCount();
            for (int index = 0; index < count; index++)
                if (OriginalShader.GetPropertyName(index) == name)
                {
                    if (found >= 0) throw new NotSupportedException("An authored texture property has ambiguous native declarations: " + name + ".");
                    found = index;
                }
            if (found < 0) throw new NotSupportedException("A native authored texture declaration is absent: " + name + ".");
            (authoredTexturePropertyIndices ??= new Dictionary<string, int>(StringComparer.Ordinal)).Add(name, found);
            return found;
        }

        internal PreviewMaterialPassSet Resolve(Material source, NativeAuthoredCameraMaterialAssociation association)
        {
            Validate(); association?.Validate();
            if (association == null ? source != Source : association.Owner != this || association.Copy != source)
                throw new NotSupportedException("Native-authored camera selection lacks its exact original/caller-copy provenance.");
            Func<long, Object> getter = id => Bundle.Get(Prepared.MaterialMemberId, id);
            var colorCopy = association == null ? null : Source.HasProperty("_Color")
                ? PreviewMaterialColorCopy.Borrow(Source, source) : PreviewMaterialColorCopy.BorrowUnchanged(Source, source);
            var passes = Bundle.Prepared.Source.Graph == null
                ? colorCopy == null ? Prepared.Family.Resolve(source, getter) : Prepared.Family.Resolve(colorCopy, getter)
                : Prepared.Family.ResolvePreparedNativeCamera(source, Prepared.SourceOwner, Bundle.Get, colorCopy);
            int count = Prepared.CameraArtifact?.ExecutionPassCount ?? 1;
            if (passes.Contracts.Length != count || !passes.Contracts.Select(contract => contract.PassIndex).SequenceEqual(Enumerable.Range(0, count)))
                throw new NotSupportedException("Native-authored camera execution requires its complete ordered pass set.");
            if (Prepared.CurrentMonoLineDepth != null)
            {
                var contract = passes.Contracts.Single().WithCurrentMonoLineDepthOwner(Prepared.CurrentMonoLineDepth, source, Source,
                    Prepared.MaterialPathId, getter, PrivateShader, colorCopy);
                contract.NativeAuthoredCamera = new NativeAuthoredCameraProfile(this, source, contract, association, null);
                passes = new PreviewMaterialPassSet(source, new[] { contract });
            }
            else
            {
                var primaries = passes.Contracts.Select(contract => NativeCameraPrimarySelection.Prepare(this, source, contract)).ToArray();
                var manuals = passes.Contracts.Select((contract, index) => primaries[index] == null
                    ? NativeAuthoredCameraRole.ReadManualPrimary(contract) : null).ToArray();
                for (int index = 0; index < passes.Contracts.Length; index++)
                    NativeAuthoredCameraRole.RequireInputs(this, passes.Contracts[index], source, manuals[index], primaries[index]);
                passes = Prepared.Family.CertifyNativeStaticMeshInputs(passes);
                for (int index = 0; index < passes.Contracts.Length; index++)
                {
                    var contract = passes.Contracts[index];
                    contract.NativeAuthoredCamera = new NativeAuthoredCameraProfile(this, source, contract, association, manuals[index], primaries[index]);
                }
            }
            return passes;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal NativeAuthoredCameraProfile NativeAuthoredCamera;
    }

    internal sealed class NativeAuthoredCameraProfile
    {
        private readonly LoadedNativeAuthoredCameraMaterial owner;
        private readonly Material source;
        private readonly PreviewMonoShaderContract contract;
        private readonly NativeAuthoredCameraMaterialAssociation association;
        private readonly int originalCrc, queue;
        private readonly bool doubleSided;
        private readonly MaterialGlobalIlluminationFlags gi;
        internal OriginalAuthoredSubshaderSelectionData ManualPrimarySelection { get; }
        private readonly NativeCameraPrimarySelection primarySelection;
        private readonly LocalKeyword[] manualKeywords;
        private static readonly string[] UnsupportedManualPrimarySelectors =
        {
            "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON"
        };
        internal PreparedMonoCameraRoleBinding MonoCameraRole { get; }
        internal bool UsesImplicitVertexPass { get; }
        internal bool IsOrderedPrimaryFamily => owner.Prepared.CameraArtifact?.ExecutionPassCount > 1;
        internal bool AdaptsTargetBloomAlpha => owner.Prepared.CoverageAlpha != null;
        internal bool HasNoShadowPassOrInputs => owner.Prepared.Family.HasNoShadowPassOrInputs
            || owner.Prepared.CameraArtifact is Original2021PlayerCameraArtifact player && player.HasNoShadowPassOrInputs;
        /// <summary>One shadowless authored pass executes from an owned force-off source; the named fallback cannot reach the controlled draw.</summary>
        internal bool SuppressesForceOffShadowlessExecution => owner.Prepared.Family.SuppressesForceOffShadowlessExecution;
        internal bool IsTransparentSinglePass => source.renderQueue > RenderQueueRange.opaque.upperBound
            && (contract.NativeAuthoredMaterialOwnerFamily?.HasEquivalentCameraSurfaceSelectors == true
                || owner.Prepared.CameraArtifact is OriginalSpiStaticCameraArtifact
                || owner.Prepared.CameraArtifact is Original2021PlayerCameraArtifact player
                    && player.ExecutionPassCount == 1 && player.OwnsExecutionContract(contract));
        internal int SourcePassIndex => owner.Prepared.CameraArtifact?.SourcePassIndex(contract.PassIndex) ?? contract.PassIndex;
        internal IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses => owner.Prepared.CameraArtifact?.OmittedPasses ?? Array.Empty<CameraAuxiliaryPassOmission>();
        private NativeAuthoredCameraProfile(NativeAuthoredCameraProfile head, PreviewMonoShaderContract contract,
            PreparedMonoCameraRoleBinding binding)
        {
            owner = head.owner; source = head.source; association = head.association; this.contract = contract;
            originalCrc = head.originalCrc; queue = head.queue; doubleSided = head.doubleSided; gi = head.gi;
            ManualPrimarySelection = head.ManualPrimarySelection; manualKeywords = head.manualKeywords; MonoCameraRole = binding;
            primarySelection = head.primarySelection;
        }
        internal void RequireMonoSource(PreviewMonoShaderContract head, PreparedMonoCameraRoleBinding binding)
        {
            if (MonoCameraRole != null || binding == null || !ReferenceEquals(head, contract)
                || !ReferenceEquals(binding.HeadRole.Contracts[head.PassIndex], head) || binding.HeadRole.Source != source
                || binding.Owner.Source != source || owner.Prepared.CameraArtifact == null
                || !ReferenceEquals(binding.Artifact.SourceRole, owner.Prepared.CameraArtifact)
                || binding.Owner.Shader.SourceExecutionShader != owner.PrivateShader
                || binding.Artifact.SourceExecutionShaderPathId != owner.Prepared.CameraArtifact.PrivateShaderPathId
                || source.enableInstancing && !head.HasPreparedNativeCameraStaticCapability
                || source.renderQueue < 0 || source.renderQueue > RenderQueueRange.transparent.upperBound
                || source.renderQueue > RenderQueueRange.opaque.upperBound && !IsTransparentSinglePass || ManualPrimarySelection != null)
                throw new NotSupportedException("A native mono profile requires its exact private artifact and a supported static Material pass.");
            Validate(head, source);
        }
        internal NativeAuthoredCameraProfile ForMono(PreviewMonoShaderContract clone, PreparedMonoCameraRoleBinding binding)
        {
            var head = PreviewMonoShaderContract.RequirePreparedMonoCameraRole(binding, contract.PassIndex);
            if (!ReferenceEquals(head.NativeAuthoredCamera, this) || ReferenceEquals(clone, head)
                || !ReferenceEquals(clone.NativeAuthoredCamera, this) || !binding.Camera)
                throw new NotSupportedException("A native mono profile requires a distinct clone and its exact bound camera.");
            return new NativeAuthoredCameraProfile(this, clone, binding);
        }
        internal void ConfigureMonoCopy(Material copy, bool validate)
        {
            if (MonoCameraRole == null) return;
            owner.Prepared.CameraArtifact.Configure(copy);
            if (validate)
            {
                owner.Prepared.CameraArtifact.ValidateEngineSelectors(copy);
                MonoCameraRole.Artifact.RequireConfiguredCopy(copy, MonoCameraRole.MonoShader);
            }
        }
        internal NativeAuthoredCameraProfile(LoadedNativeAuthoredCameraMaterial owner, Material source,
            PreviewMonoShaderContract contract, NativeAuthoredCameraMaterialAssociation association, OriginalAuthoredSubshaderSelectionData manualPrimary,
            NativeCameraPrimarySelection primarySelection = null)
        {
            this.owner = owner; this.source = source; this.contract = contract; this.association = association;
            contract.CurrentMonoNativeTime = CurrentMonoNativeTimeRole.Applies(contract.Report)
                || AuthoredTimeNativeCameraRole.Applies(contract.Report)
                || CurrentMonoNativeCameraRole.UsesNativeTime(contract.Report)
                || CurrentMonoRainbowSurfaceRole.Applies(contract.Report)
                || owner.Prepared.CameraArtifact?.UsesCurrentMonoNativeTime == true;
            originalCrc = source.ComputeCRC(); queue = source.renderQueue; doubleSided = source.doubleSidedGI; gi = source.globalIlluminationFlags;
            ManualPrimarySelection = manualPrimary;
            this.primarySelection = primarySelection;
            // Unity may resolve an untagged legacy Lighting On pass as Vertex.
            // Keep the authored tag intact and schedule only the confirmed native pass.
            if (owner.Prepared.CameraArtifact == null && !owner.PrivateShader && contract.IsSoleUntaggedPrimaryPass
                && contract.NativePassLayouts?.Length == 1 && contract.NativePassLayouts[0].Length == 1
                && contract.NativePassLayouts[0][0].UntaggedLighting && source.shader.subshaderCount == 1
                && source.shader.passCount == 1 && source.shader.GetPassCountInSubshader(0) == 1)
            {
                var tag = new ShaderTagId("LightMode");
                var vertex = new ShaderTagId("Vertex");
                UsesImplicitVertexPass = source.shader.FindPassTagValue(0, tag) == vertex
                    && source.shader.FindPassTagValue(0, 0, tag) == vertex;
            }
            manualKeywords = manualPrimary == null ? Array.Empty<LocalKeyword>() : source.shader.keywordSpace.keywords;
        }
        internal void Validate(PreviewMonoShaderContract actual, Material material)
            => Validate(actual, material, admittedManual: false);

        private void Validate(PreviewMonoShaderContract actual, Material material, bool admittedManual)
        {
            owner.Validate(); association?.Validate();
            if (!ReferenceEquals(actual, contract) || material != source || !source || source.shader != owner.OriginalShader
                || !ReferenceEquals(actual.Report, owner.Prepared.Report))
                throw new NotSupportedException("Native-authored camera execution lost its sealed exact owner/selected-family identity.");
            if (UsesImplicitVertexPass && !source.GetShaderPassEnabled("Vertex"))
                throw new NotSupportedException("The native vertex pass has been disabled.");
            if (source.renderQueue != queue || source.doubleSidedGI != doubleSided || source.globalIlluminationFlags != gi
                || association == null && source.ComputeCRC() != originalCrc)
                throw new NotSupportedException("The exact native-authored source changed; use its explicit caller-copy provenance for live _Color.");
            contract.MaterialPassSelection.Validate(source);
            contract.NativeMaterialColorCopy?.Validate();
            if (contract.CurrentMonoLineDepth != null) contract.CurrentMonoLineDepth.RequireInputs(contract, source);
            else
            {
                NativeAuthoredCameraRole.RequireInputs(owner, contract, source, ManualPrimarySelection, primarySelection, admittedManual);
                if (MonoCameraRole != null) primarySelection?.Validate(owner, source);
            }
            foreach (var buffer in contract.Buffers)
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || !owner.Source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("A native-authored camera source cannot replace the exact native/current bank: " + buffer.Name + ".");
        }
        internal void ValidateManualPrimary(Shader actualShader, Material submission = null, Material probe = null,
            bool configured = false, bool admitted = false)
        {
            var selection = ManualPrimarySelection;
            // Typed owners and projected artifacts have additional live getter proofs.
            bool admittedManual = admitted && configured && selection != null && primarySelection == null
                && contract.NativeAuthoredMaterialOwnerFamily != null && contract.TypedCameraMaterialOwner == null
                && contract.NativeCameraExecutionArtifact == null && MonoCameraRole == null;
            Validate(contract, source, admittedManual);
            if (selection == null || actualShader != owner.OriginalShader || !actualShader || !actualShader.isSupported
                || actualShader.subshaderCount < 1 || actualShader.GetPassCountInSubshader(0) != 1
                || actualShader.passCount != 1 || source.passCount != 1 || owner.Source.passCount != 1 || contract.PassIndex != 0)
                throw new NotSupportedException("Manual native-authored execution lost its exact sole active primary camera pass.");
            var tag = new ShaderTagId(selection.TagName); var modeTag = new ShaderTagId("LightMode");
            if (actualShader.FindSubshaderTagValue(0, tag) != new ShaderTagId(selection.TagValue)
                || source.GetTag(selection.TagName, false, "") != selection.TagValue
                || owner.Source.GetTag(selection.TagName, false, "") != selection.TagValue
                || !MatchesMode(actualShader.FindPassTagValue(0, 0, modeTag), contract.LightMode)
                || !MatchesMode(actualShader.FindPassTagValue(0, modeTag), contract.LightMode))
                throw new NotSupportedException("The actual native source does not select its authenticated authored primary; fallback execution remains held.");
            for (int sub = 1; sub < actualShader.subshaderCount; sub++)
                if (!string.IsNullOrEmpty(actualShader.FindSubshaderTagValue(sub, tag).name))
                    throw new NotSupportedException("A native fallback acquired the original primary selection tag.");
            if (ReferenceEquals(submission, null) && ReferenceEquals(probe, null)) return;
            if (!submission || !probe || submission == source || submission == owner.Source || probe == submission || probe == source || probe == owner.Source
                || submission.shader != actualShader || probe.shader != actualShader || submission.passCount != 1 || probe.passCount != 1
                || (submission.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave
                || (probe.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave
                || submission.GetShaderPassEnabled(contract.LightMode) != source.GetShaderPassEnabled(contract.LightMode))
                throw new NotSupportedException("Manual native-authored execution lost its separate owned submission/probe camera-pass scope.");
            foreach (var keyword in manualKeywords)
            {
                bool enabled = submission.IsKeywordEnabled(keyword);
                if (configured)
                {
                    bool expected = source.IsKeywordEnabled(keyword) || keyword.name == SupportContract.Keyword || keyword.name == "STEREO_INSTANCING_ON"
                        || contract.RequiredViewerKeywords.Contains(keyword.name);
                    if (enabled != expected) throw new NotSupportedException("The manual primary submission changed an exact source/viewer selector: " + keyword.name);
                }
                probe.SetKeyword(in keyword, enabled);
            }
            if (configured)
                foreach (var name in UnsupportedManualPrimarySelectors)
                    if (Shader.IsKeywordEnabled(name) || submission.IsKeywordEnabled(name))
                        throw new NotSupportedException("Manual native-authored primary execution has an unsupported original stereo/instance selector.");
            if (submission.GetTag(selection.TagName, false, "") != selection.TagValue || probe.GetTag(selection.TagName, false, "") != selection.TagValue)
                throw new NotSupportedException("The independent probe and actual manual submission do not both select the authenticated source primary.");
        }
        private static bool MatchesMode(ShaderTagId actual, string mode)
            => !string.IsNullOrEmpty(mode) && actual == new ShaderTagId(mode)
                || string.Equals(actual.name, mode, StringComparison.OrdinalIgnoreCase);

        internal void Retain() { Validate(contract, source); association?.Retain(); }
        internal void Release() { association?.Release(); }
        internal Shader SubmissionShader => MonoCameraRole != null ? MonoCameraRole.MonoShader : contract.CurrentMonoLineDepth != null && !contract.RequiresCurrentCameraArrayDepth
            ? owner.OriginalShader : owner.PrivateShader ? owner.PrivateShader : owner.OriginalShader;
        internal string SubmissionLightModeTagName => owner.Prepared.CameraArtifact?.LightModeTagName(contract.PassIndex) ?? "LightMode";
        internal NativeCameraSelection CreateSelection(Material copy)
            => MonoCameraRole != null || owner.Prepared.CameraArtifact == null ? null
                : new NativeCameraSelection(owner, source, copy, contract.PassIndex, primarySelection);
    }
}
