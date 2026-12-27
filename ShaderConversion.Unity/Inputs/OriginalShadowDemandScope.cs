using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed class OriginalShadowDemandException : NotSupportedException
    {
        private readonly WeakReference<Renderer> renderer;
        private readonly WeakReference<Camera> camera;
        internal OriginalShadowDemandException(Renderer renderer, Camera camera, string message)
            : base(message + " Renderer instance " + renderer.GetInstanceID() + "; camera instance " + camera.GetInstanceID() + ".")
        { this.renderer = new WeakReference<Renderer>(renderer); this.camera = new WeakReference<Camera>(camera); }
        internal bool Matches(Renderer source, Camera target)
            => renderer.TryGetTarget(out var actualRenderer) && ReferenceEquals(actualRenderer, source)
                && camera.TryGetTarget(out var actualCamera) && ReferenceEquals(actualCamera, target);
    }

    // Keep the native query result for this cull only. Unity's generic overload
    // allocates a second array to cast each object, even when every entry passes.
    internal readonly struct SceneLightSnapshot
    {
        private readonly UnityEngine.Object[] entries;
        internal bool IsValid => entries != null;
        internal int Count { get; }
        internal Light this[int index] => (Light)entries[index];

        internal SceneLightSnapshot(UnityEngine.Object[] entries, int count)
        { this.entries = entries; Count = count; }
    }

    // Shared negative-demand predicate; it supplies no light/shadow values and never changes source flags.
    internal static class OriginalShadowDemandScope
    {
        internal static SceneLightSnapshot SnapshotActiveSceneLights()
        {
            // FindObjectsByType omits DontSave lights even when native camera culling includes them.
            // The engine returns a fresh array. A custom ResourcesAPI can own its array,
            // so keep Unity's copying overload in that case.
            var entries = ResourcesAPI.overrideAPI == null
                ? Resources.FindObjectsOfTypeAll(typeof(Light))
                : Resources.FindObjectsOfTypeAll<Light>();
            int count = 0;
            foreach (Light light in entries)
            {
                if (!light) continue;
                var owner = light.gameObject;
                var scene = owner.scene;
                if (scene.IsValid() && scene.isLoaded && owner.activeInHierarchy)
                    entries[count++] = light;
            }
            if (count == 0) return new SceneLightSnapshot(Array.Empty<Light>(), 0);
            if (count != entries.Length) Array.Clear(entries, count, entries.Length - count);
            return new SceneLightSnapshot(entries, count);
        }

        internal static void Validate(Renderer renderer, ShadowCastingMode casting, bool receives, Camera camera, SceneLightSnapshot lights,
            string profile = "Structural current forward", bool requiresDirectionalLighting = true, bool attributeShadowDemand = false,
            bool hasNoShadowPassOrInputs = false, bool cameraShadowsDisabled = false)
            => ValidateCore(renderer, casting, receives, camera, lights, profile, requiresDirectionalLighting, attributeShadowDemand,
                null, hasNoShadowPassOrInputs || cameraShadowsDisabled);

        internal static void ValidateStock(Renderer renderer, ShadowCastingMode casting, bool receives, Camera camera, SceneLightSnapshot lights,
            RetainedStockNoShadowArray absence, bool attributeShadowDemand = false)
            => ValidateCore(renderer, casting, receives, camera, lights, "Retained camera", false, attributeShadowDemand, absence, false);

        private static void ValidateCore(Renderer renderer, ShadowCastingMode casting, bool receives, Camera camera, SceneLightSnapshot lights,
            string profile, bool requiresDirectionalLighting, bool attributeShadowDemand, RetainedStockNoShadowArray absence,
            bool shadowsUnavailable)
        {
            if (!renderer || !camera || renderer.shadowCastingMode != casting || renderer.receiveShadows != receives
                || casting != ShadowCastingMode.Off && casting != ShadowCastingMode.On && casting != ShadowCastingMode.TwoSided)
                throw new NotSupportedException(profile + " lost its exact original cast/receive policy.");
            try { absence?.ValidateLive(renderer); }
            catch (NotSupportedException error) when (attributeShadowDemand)
            {
                var failure = new OriginalShadowDemandException(renderer, camera,
                    "Retained stock no-shadow proof lost its admitted native scope; keep the original root held. " + error.Message);
                failure.Data["NoShadowProofFailure"] = error.ToString(); throw failure;
            }
            bool casterDemand = !shadowsUnavailable && casting != ShadowCastingMode.Off && absence?.CastingAbsent != true;
            bool receiverDemand = !shadowsUnavailable && receives && absence?.ReceivingAbsent != true;
            if (!lights.IsValid)
            {
                // A stock view can omit the scene scan only when no active slot
                // can use light data. Recheck source flags and live proof above.
                if (!requiresDirectionalLighting && !casterDemand && !receiverDemand) return;
                throw new NotSupportedException(profile + " needs its current pre-cull scene light snapshot.");
            }
            int layer = 1 << renderer.gameObject.layer;
            for (int index = 0; index < lights.Count; index++)
            {
                var light = lights[index];
                if (!light || !light.isActiveAndEnabled || (light.cullingMask & layer) == 0) continue;
                if ((requiresDirectionalLighting ? light.type != LightType.Directional || light.cookie
                        : light.type != LightType.Directional && light.type != LightType.Point && light.type != LightType.Spot)
                    || light.bakingOutput.lightmapBakeType != LightmapBakeType.Realtime
                    || float.IsNaN(light.shadowStrength) || float.IsInfinity(light.shadowStrength) || light.shadowStrength < 0 || light.shadowStrength > 1
                    || light.shadows != LightShadows.None && light.shadows != LightShadows.Hard && light.shadows != LightShadows.Soft)
                    throw new NotSupportedException(profile + " has an unsupported potentially affecting Light before culling.");
                if ((receiverDemand || casterDemand) && light.shadows != LightShadows.None && light.shadowStrength > 0)
                {
                    string message = profile + " has affecting original caster or receiver shadow demand; keep the original root held.";
                    string rejection = absence?.RejectionFor(casting != ShadowCastingMode.Off, receives);
                    NotSupportedException failure = attributeShadowDemand ? new OriginalShadowDemandException(renderer, camera, message)
                        : new NotSupportedException(message);
                    if (rejection != null) failure.Data["StockNoShadowRejection"] = rejection;
                    throw failure;
                }
            }
        }
        internal static void ValidateVisibleOwners(SceneLightSnapshot beforeCull, UniversalLightData current)
        {
            if (!beforeCull.IsValid || current == null)
                throw new NotSupportedException("Camera-only execution lost its actual pre-cull/current-frame Light owner association.");
            foreach (var visible in current.visibleLights)
            {
                var owner = visible.light;
                if (!owner || !ContainsLight(beforeCull, owner))
                    throw new NotSupportedException("An actual visible Light was absent from the camera-only pre-cull scope.");
            }
        }

        internal static bool ContainsLight(SceneLightSnapshot lights, Light owner)
        {
            for (int index = 0; index < lights.Count; index++)
                if (ReferenceEquals(lights[index], owner)) return true;
            return false;
        }
    }

    internal sealed class RetainedCameraShadowGuard
    {
        private readonly Renderer renderer;
        private readonly ShadowCastingMode casting;
        private readonly bool receives;
        private readonly bool hasNoShadowPassOrInputs, requiresForceOff;
        private SceneLightSnapshot lights;
        private Camera camera;
        private int frame = -1;
        private RetainedStockNoShadowArray stockAbsence;
        internal IReadOnlyDictionary<string, object> StockNoShadowEvidence => stockAbsence?.Evidence;
        internal void BindStockNoShadow(RetainedStockNoShadowArray absence)
        {
            if (frame != -1 || stockAbsence != null || absence == null)
                throw new InvalidOperationException("Bind the exact complete stock no-shadow array once before camera admission.");
            absence.ValidateLive(renderer); stockAbsence = absence;
        }
        internal RetainedCameraShadowGuard(Renderer renderer, bool hasNoShadowPassOrInputs = false, bool requiresForceOff = false)
        {
            this.renderer = renderer; casting = renderer.shadowCastingMode; receives = renderer.receiveShadows;
            this.hasNoShadowPassOrInputs = hasNoShadowPassOrInputs; this.requiresForceOff = requiresForceOff;
        }
        internal bool Owns(Renderer value) => renderer == value;
        internal bool Active => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;
        internal bool RequiresStockLightSnapshot => casting != ShadowCastingMode.Off && stockAbsence?.CastingAbsent != true
            || receives && stockAbsence?.ReceivingAbsent != true;
        internal void BeforeCull(Camera target, SceneLightSnapshot active) => BeforeCullCore(target, active, false);
        internal void BeforeCullStockAttributed(Camera target, SceneLightSnapshot active) => BeforeCullCore(target, active, true);
        private void BeforeCullCore(Camera target, SceneLightSnapshot active, bool attributeShadowDemand)
        {
            // The force-off execution certificate covers only the owned suppression
            // interval; a restored source can execute its authored fallback caster.
            if (requiresForceOff && !(renderer && renderer.forceRenderingOff))
                throw new NotSupportedException("The force-off shadowless native-authored source became visible or lost its suppression; keep the original root held.");
            // Light activity and shadow demand can change after structural admission.
            if (stockAbsence == null) OriginalShadowDemandScope.Validate(renderer, casting, receives, target, active, "Retained camera", false,
                attributeShadowDemand, hasNoShadowPassOrInputs);
            else OriginalShadowDemandScope.ValidateStock(renderer, casting, receives, target, active, stockAbsence, attributeShadowDemand);
            camera = target; lights = active; frame = Time.frameCount;
        }
        internal void ValidateFrame(Camera target, UniversalLightData current)
        {
            if (!Active) return;
            if (frame != Time.frameCount || camera != target)
                throw new NotSupportedException("Retained camera requires its actual attached-camera pre-cull demand receipt.");
            if (requiresForceOff && !(renderer && renderer.forceRenderingOff))
                throw new NotSupportedException("The force-off shadowless native-authored source became visible or lost its suppression; keep the original root held.");
            if (stockAbsence == null) OriginalShadowDemandScope.Validate(renderer, casting, receives, target, lights, "Retained camera", false,
                hasNoShadowPassOrInputs: hasNoShadowPassOrInputs);
            else OriginalShadowDemandScope.ValidateStock(renderer, casting, receives, target, lights, stockAbsence);
            if (lights.IsValid || RequiresStockLightSnapshot)
                OriginalShadowDemandScope.ValidateVisibleOwners(lights, current);
        }
    }
}
