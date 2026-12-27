using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal static class PreviewNativeParticleProfiles
    {
        internal static bool IsCameraBodyBillboardMode(UnityEngine.ParticleSystemRenderMode mode)
            => mode == UnityEngine.ParticleSystemRenderMode.Billboard
                || mode == UnityEngine.ParticleSystemRenderMode.Stretch
                || mode == UnityEngine.ParticleSystemRenderMode.VerticalBillboard
                || mode == UnityEngine.ParticleSystemRenderMode.HorizontalBillboard;

        internal static bool IsOrdinaryBodyMode(ParticleSystemRenderMode mode)
            => mode == ParticleSystemRenderMode.Billboard || mode == ParticleSystemRenderMode.Stretch
                || mode == ParticleSystemRenderMode.Mesh;

        // Meta is an editor baking role. Its exact ordinary source pass remains
        // preserved even when the player retains it beside a selected trail camera pass.
        internal static bool IsOrdinarySourceMetaPass(PreviewMonoShaderContract contract, int pass)
            => contract != null && pass >= 0 && pass < contract.PrimaryPassCount
                && contract.NativePassLayouts != null && contract.NativePassLayouts.Length != 0
                && contract.NativePassLayouts[0].Length == contract.PrimaryPassCount
                && contract.NativePassLayouts[0][pass].EditorOnlyOrdinary
                && string.Equals(contract.NativePassLayouts[0][pass].LightMode, "Meta", StringComparison.OrdinalIgnoreCase);

        internal static bool MatchesMaterialSlots<T>(T[] current, T[] expected, bool trailsEnabled, bool dormantBillboardTrail = false) where T : class
        {
            if (current == null || expected == null) return false;
            if (current.Length == expected.Length)
            {
                for (int slot = 0; slot < current.Length; slot++)
                    if (!MatchesMaterialSlot(current[slot], expected[slot])) return false;
                return true;
            }
            // Omitting a non-null disabled trail slot requires a separately captured body role.
            return !trailsEnabled && expected.Length == 2 && current.Length == 1
                && expected[0] != null && (ReferenceEquals(expected[1], null) || dormantBillboardTrail)
                && EqualityComparer<T>.Default.Equals(current[0], expected[0]);
        }

        internal static bool HasDormantBillboardTrail(ParticleSystemRenderer renderer, ParticleSystem system, IReadOnlyList<Material> slots)
            => renderer && renderer.renderMode == ParticleSystemRenderMode.Billboard
                && HasDormantOrdinaryBodyTrail(renderer, system, slots);

        // Slot normalization is separate from shader/geometry admission and from mapped Billboard ownership.
        internal static bool HasDormantOrdinaryBodyTrail(ParticleSystemRenderer renderer, ParticleSystem system, IReadOnlyList<Material> slots,
            bool cameraBillboardModes = false)
            => renderer && renderer.GetType() == typeof(ParticleSystemRenderer) && system && system.gameObject == renderer.gameObject
                && (cameraBillboardModes ? IsCameraBodyBillboardMode(renderer.renderMode) : IsOrdinaryBodyMode(renderer.renderMode))
                && !system.trails.enabled
                && slots != null && slots.Count == 2 && slots[0] && slots[0].shader
                && (ReferenceEquals(slots[1], null) || slots[1] && slots[1].shader);

        // Unity can drop the trailing trail Material slot of an exact disabled-trail
        // ParticleSystemRenderer when a renderer property is synchronized. The omission
        // loses no active body slot; accept it only while the system/trails role is unchanged
        // and the dropped slot is either null or an intact ordinary dormant trail material.
        internal static bool CanOmitDormantTrailSlot(ParticleSystemRenderer renderer, IReadOnlyList<Material> expected)
        {
            if (!renderer || renderer.GetType() != typeof(ParticleSystemRenderer)
                || expected == null || expected.Count != 2) return false;
            var system = renderer.GetComponent<ParticleSystem>();
            if (!system || system.gameObject != renderer.gameObject || system.trails.enabled) return false;
            if (ReferenceEquals(expected[1], null)) return true;
            // With neither body nor trails, Unity can collapse a duplicated material on clone.
            // The retained slot still has to match the original at the call site.
            if (renderer.renderMode == ParticleSystemRenderMode.None)
                return expected[0] && expected[0].shader && ReferenceEquals(expected[0], expected[1]);
            bool cameraBillboard = IsCameraBodyBillboardMode(renderer.renderMode);
            if (cameraBillboard) return HasDormantOrdinaryBodyTrail(renderer, system, expected, cameraBillboardModes: true);
            return IsOrdinaryBodyMode(renderer.renderMode) && HasDormantOrdinaryBodyTrail(renderer, system, expected);
        }

        internal static bool HasOmittedDormantTrailSlot(ParticleSystemRenderer renderer,
            IReadOnlyList<Material> actual, IReadOnlyList<Material> expected)
            => actual != null && actual.Count == 1 && CanOmitDormantTrailSlot(renderer, expected)
                && MatchesMaterialSlot(actual[0], expected[0]);

        internal static bool MatchesMaterialSlot<T>(T current, T expected) where T : class
            => ReferenceEquals(current, null) || ReferenceEquals(expected, null)
                ? ReferenceEquals(current, expected) : EqualityComparer<T>.Default.Equals(current, expected);

        internal static bool HasActiveMaterialSlots<T>(T[] originals, int[] routed, bool trailOnly, bool trailsEnabled,
            Func<T, bool> hasShader, bool sourceNullBodyOwned = false, bool dormantBillboardTrail = false) where T : class
        {
            if (originals == null || routed == null) return false;
            int slots = trailsEnabled ? 2 : 1;
            bool dormantTrail = !trailsEnabled && originals.Length == 2 && (ReferenceEquals(originals[1], null)
                || dormantBillboardTrail && hasShader(originals[1]));
            if (originals.Length != slots && !dormantTrail
                || (trailOnly ? !trailsEnabled || !routed.Contains(1) : routed.Length != slots)) return false;
            for (int slot = 0; slot < slots; slot++)
            {
                // None supplies no body geometry. A non-null source-null Material needs
                // its separate exact source/current body0 certificate, never a Shader alias.
                if (trailOnly && slot == 0 && routed.Length == 1
                    && (ReferenceEquals(originals[slot], null) || sourceNullBodyOwned)) continue;
                if (!hasShader(originals[slot])) return false;
            }
            return true;
        }

        // Layout proof only. The caller still owns renderer, pass and diagnostic admission.
        internal static bool HasMatrixPrefix160(PreviewMonoShaderContract contract)
        {
            var groups = contract.Buffers.Where(buffer => buffer.Name == "UnityPerDraw").ToArray();
            if (groups.Length != 1) return false;
            var draw = groups[0];
            return !draw.DeferredOriginalInstancing
                && PreviewNativePerDrawPrefix.Matches(draw, 160, PreviewNativePerDrawPrefix.Fields.ObjectToWorld | PreviewNativePerDrawPrefix.Fields.WorldToObject)
                && !contract.Buffers.Where(buffer => buffer != draw).SelectMany(buffer => buffer.Fields)
                    .Any(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject");
        }

        private static bool DirectCameraPass(PreviewMonoShaderContract contract)
            => contract.HasNonInstancedViewer && !contract.OriginalSpsView && !contract.Original2021DiagnosticView
                && !contract.CurrentCameraViewport0Diagnostic && contract.Capture == null && contract.MaterialPassSelection == null
                && !contract.NativeMaterialGlobalsDiagnostic && contract.PassIndex == 0;

        internal static bool MatrixBillboard160(PreviewMonoShaderContract contract)
            => DirectCameraPass(contract) && HasMatrixPrefix160(contract)
                && contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);

        internal static bool HasNativeDrawPrefix(PreviewMonoShaderContract contract)
        {
            if (contract == null) return false;
            var groups = contract.Buffers.Where(buffer => buffer.Name == "UnityPerDraw").ToArray();
            if (groups.Length != 1) return false;
            var draw = groups[0];
            return !draw.DeferredOriginalInstancing
                && (draw.Bytes == 160 || draw.Bytes == 176)
                && PreviewNativePerDrawPrefix.Matches(draw, draw.Bytes, PreviewNativePerDrawPrefix.Fields.ObjectToWorld,
                    PreviewNativePerDrawPrefix.Fields.WorldToObject | PreviewNativePerDrawPrefix.Fields.WorldTransformParams)
                && !contract.Buffers.Where(buffer => buffer != draw).SelectMany(buffer => buffer.Fields)
                    .Any(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject" || field.Name == "unity_WorldTransformParams");
        }

        // The existing native RendererList owns both matrices for trail geometry. Keep
        // current camera inputs on private buffers; never replace per-draw words.
        internal static bool TrailOnly(PreviewMonoShaderContract contract)
            => contract != null && contract.HasNonInstancedViewer && contract.Capture == null
                && !contract.CurrentCameraViewport0Diagnostic
                && (!contract.Original2021DiagnosticView || !contract.OriginalSpsView
                    && (contract.MaterialPassSelection == null || contract.MaterialPassSelection.Original2021Features)
                    && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture"))
                && (!contract.NativeMaterialGlobalsDiagnostic || contract.HasNativeParticleAuthoredMaterialGroups
                    || contract.HasNativeForwardBaseParticleAuthoredMaterialGroups || contract.HasNativeMixedParticleMaterialGroups)
                && (contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || contract.IsSoleUntaggedPrimaryPass)
                && HasNativeDrawPrefix(contract)
                && contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields
                    .All(field => field.Name == "unity_ObjectToWorld" || field.Name == "unity_WorldToObject")
                // Preserve the earlier Object0-only authored-texture route. New matrix-pair
                // and material/SPS profiles need their separate proved array-depth delivery.
                && (!contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                    || contract.LegacyParticleArrayDepth && contract.LegacyParticleArrayDepthUnexposed
                    || !contract.OriginalSpsView && contract.MaterialPassSelection == null
                        && contract.Buffers.Single(buffer => buffer.Name == "UnityPerDraw").Fields.All(field => field.Name == "unity_ObjectToWorld"));

        internal static bool BillboardBodyTrail(PreviewMonoShaderContract contract)
            => contract != null && contract.PrimaryPassCount == 1
                && (contract.IsSoleUntaggedPrimaryPass || contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))
                && TrailOnly(contract);

        internal static bool BillboardBodyTrailSlot(PreviewMonoShaderContract contract)
            => contract != null && (contract.HasNonInstancedNativeBillboardBodyTrailCapability
                || contract.HasNativeBillboardBodyTrailCompanionProfile);

        internal static bool BillboardCameraCompanion(PreviewMonoShaderContract contract)
            => contract != null && contract.NativeScheduling == null && contract.Capture == null
                && !contract.NativeMaterialGlobalsDiagnostic && !contract.NativeRendererPropertyBlocks
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth
                && contract.PassIndex == 0 && contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && !contract.Textures.Any(input => input.Name == "_CameraDepthTexture")
                && TrailOnly(contract) && CameraPass(contract);

        // BlendProbes has no producer obligation when the selected executable consumes
        // only native camera/draw inputs and authored Material values. Unknown buffers,
        // lighting/probe fields and non-Material textures stay unsupported.
        internal static bool TrailDoesNotConsumeLightProbes(PreviewMonoShaderContract contract, Func<string, bool> hasMaterialProperty)
            => DoesNotConsumeLightProbes(contract, hasMaterialProperty, trailOnly: true);

        // Camera-pass emitters use the same proof, with the native body's exact draw
        // prefix and camera/frame matrices included in the admitted input vocabulary.
        internal static bool CameraPassDoesNotConsumeLightProbes(PreviewMonoShaderContract contract, Func<string, bool> hasMaterialProperty)
            => DoesNotConsumeLightProbes(contract, hasMaterialProperty, trailOnly: false);

        // Source shadow flags have no executable effect for this complete one-pass
        // Shader only when its selected ordinary camera cohort has no lighting inputs.
        // A retained cubemap variant never supplies a half-stereo producer here.
        internal static bool CameraPassHasNoShadowDemand(PreviewMonoShaderContract contract, Func<string, bool> hasMaterialProperty)
            => contract != null && contract.Capture == null && contract.IsSoleUntaggedPrimaryPass
                && contract.NativePassLayouts != null && contract.NativePassLayouts.Length == 1
                && contract.NativePassLayouts[0].Length == 1 && contract.NativePassLayouts[0][0].Type == 0
                && contract.NativePassLayouts[0][0].LightMode == ""
                && (string.IsNullOrEmpty(contract.AuthoredFallback) || contract.AuthoredFallback.Equals("off", StringComparison.OrdinalIgnoreCase))
                && !contract.RequiredViewerKeywords.Contains("STEREO_CUBEMAP_RENDER_ON")
                && (contract.MaterialPassSelection == null
                    || !contract.MaterialPassSelection.States.TryGetValue("STEREO_CUBEMAP_RENDER_ON", out bool activeCubemap) || !activeCubemap)
                && (!contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == "StereoCubemapCamera")
                    || contract.MaterialPassSelection != null
                        && contract.MaterialPassSelection.States.TryGetValue("STEREO_CUBEMAP_RENDER_ON", out bool cubemap) && !cubemap)
                && CameraPassDoesNotConsumeLightProbes(contract, hasMaterialProperty);

        private static bool DoesNotConsumeLightProbes(PreviewMonoShaderContract contract, Func<string, bool> hasMaterialProperty, bool trailOnly)
        {
            if (!(trailOnly ? TrailOnly(contract) : CameraPass(contract)) || hasMaterialProperty == null
                || contract.RequiredViewerKeywords.Any(IsLightProbeSelector)
                || !trailOnly && contract.MaterialPassSelection != null
                    && contract.MaterialPassSelection.States.Any(state => state.Value && IsLightProbeSelector(state.Key))) return false;
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.DeferredOriginalInstancing) return false;
                switch (buffer.Name)
                {
                    case "UnityPerDraw":
                        if (trailOnly)
                        {
                            // TrailOnly already proves the exact matrix-only native prefix.
                            break;
                        }
                        if (buffer.Fields.Any(field => field.Name != "unity_ObjectToWorld" && field.Name != "unity_WorldToObject"
                            && field.Name != "unity_WorldTransformParams")) return false;
                        break;
                    case "UnityStereoViewBuffer":
                        if (buffer.Fields.Any(field => field.Name != "unity_StereoMatrixVP" && field.Name != "unity_StereoMatrixV"
                            && field.Name != "unity_StereoMatrixP" && field.Name != "unity_StereoCameraProjection"
                            && field.Name != "unity_StereoCameraInvProjection" && field.Name != "unity_StereoWorldSpaceCameraPos"
                            && field.Name != "unity_StereoScaleOffset")) return false;
                        break;
                    case "UnityStereoGlobals":
                        if (trailOnly || buffer.Fields.Any(field => field.Name != "unity_StereoMatrixVP" && field.Name != "unity_StereoMatrixV"
                            && field.Name != "unity_StereoMatrixP" && field.Name != "unity_StereoCameraProjection"
                            && field.Name != "unity_StereoCameraInvProjection" && field.Name != "unity_StereoWorldSpaceCameraPos"
                            && field.Name != "unity_StereoScaleOffset")) return false;
                        break;
                    case "UnityStereoEyeIndex":
                        if (buffer.Fields.Any(field => field.Name != "unity_StereoEyeIndex" || !field.UnreadByProgram)) return false;
                        break;
                    case "_ShaderConversion_LegacyUnityPerCamera_128":
                    case "UnityPerCamera":
                        if (trailOnly && buffer.Name == "UnityPerCamera"
                            || buffer.Fields.Any(field => field.Name != "_ProjectionParams" && field.Name != "_ScreenParams"
                            && field.Name != "_ZBufferParams" && (trailOnly || field.Name != "unity_OrthoParams"))) return false;
                        break;
                    case "UnityPerFrame":
                    case "_ShaderConversion_LegacyUnityPerFrame_368":
                        if (trailOnly || buffer.Fields.Any(field => field.Name != "unity_MatrixV" && field.Name != "unity_MatrixVP")) return false;
                        break;
                    case "$Globals":
                        if (!trailOnly && buffer.Fields.Any(field => IsLightProbeInput(field.Name))) return false;
                        if (buffer.Fields.Any(field => !hasMaterialProperty(field.Name)
                            && (trailOnly || !IsKnownNonProbeParticleInput(field.Name))
                            && !(field.Name.EndsWith("_ST", StringComparison.Ordinal)
                                && hasMaterialProperty(field.Name.Substring(0, field.Name.Length - 3))))) return false;
                        break;
                    default:
                        if (!trailOnly || !contract.HasNativeMixedParticleMaterialGroups || !contract.RetainsNativeMaterialBuffer(buffer.Name)
                            || buffer.Fields.Any(field => IsLightProbeInput(field.Name))) return false;
                        break;
                }
            }
            return contract.Textures.All(input => (trailOnly || !IsLightProbeInput(input.Name))
                && (input.Name == "_CameraDepthTexture" || hasMaterialProperty(input.Name)));
        }

        private static bool IsLightProbeSelector(string keyword)
            => keyword == "LIGHTPROBE_SH" || keyword == "VERTEXLIGHT_ON";

        private static bool IsLightProbeInput(string name)
            => name.StartsWith("unity_SH", StringComparison.Ordinal)
                || name.StartsWith("unity_ProbeVolume", StringComparison.Ordinal)
                || name == "unity_ProbesOcclusion" || name == "unity_OcclusionMaskSelector";

        private static bool IsKnownNonProbeParticleInput(string name)
            => name == "_CameraFadeParams" || name == "_SoftParticleFadeParams"
                || name == "unity_ParticleUVShiftData" || name == "unity_ParticleUseMeshColors";

        internal static bool CameraPass(PreviewMonoShaderContract contract)
            => contract != null && contract.HasNonInstancedViewer
                && !contract.Original2021DiagnosticView && !contract.CurrentCameraViewport0Diagnostic
                && HasNativeDrawPrefix(contract)
                && (!contract.NativeMaterialGlobalsDiagnostic || contract.MaterialPassSelection != null)
                && (contract.LightMode.Length == 0 || contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || contract.LightMode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));


    }
}
