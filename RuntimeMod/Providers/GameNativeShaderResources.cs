using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace BeatShaderRuntime.Providers
{
    // The library owns publication verification; this game consumer owns the
    // subscription to the actual original callback and its Harmony invocation state.
    internal sealed class GameNativeShaderResources : IXrNativeGlobalArrayResources, ICurrentBloomFogSource, IDisposable
    {
        private static GameNativeShaderResources activeLights;
        private readonly BeatSaberDirectionalLightSource lights = new BeatSaberDirectionalLightSource();
        private readonly Harmony lightObserver = new Harmony("BeatShaderRuntime.CurrentGameLights." + Guid.NewGuid().ToString("N"));
        private MethodInfo cameraCallback;
        private GameBloomFogSource bloomFog;
        private string installationFailure;
        private string observationFailure;
        private bool disposed;

        public bool CanSupportBloomFog(out string reason)
        {
            if (disposed) return Reject("The shared runtime game bloom observer has been disposed.", out reason);
            if (bloomFog == null) bloomFog = new GameBloomFogSource();
            return bloomFog.CanSupportBloomFog(out reason);
        }

        public CurrentBloomFogFrame RequireBloomFogFrame(UniversalCameraData camera)
        {
            if (!CanSupportBloomFog(out var reason)) throw new NotSupportedException(reason);
            return bloomFog.RequireBloomFogFrame(camera);
        }

        public void Dispose()
        {
            if (disposed) return;
            RemoveLightObserver(); lights.Dispose(); bloomFog?.Dispose(); disposed = true;
        }

        internal object LightDiagnostics()
        {
            var result = new Dictionary<string, object>();
            foreach (var item in lights.GetDiagnostics()) result.Add(item.Key, item.Value);
            result["installed"] = cameraCallback != null;
            result["installationFailure"] = installationFailure;
            result["observationFailure"] = observationFailure;
            result["provider"] = typeof(BeatSaberDirectionalLightSource).FullName;
            return result;
        }

        internal object BloomFogDiagnostics() => bloomFog?.Diagnostics() ?? new
        {
            installed = false, disposed, observationFailure = "The optional bloom producer observation has not been requested."
        };

        public bool CanSupport(ShaderRuntimeRequirement requirement, out string reason)
            => Healthy(out reason) && lights.CanSupport(requirement, out reason) && EnsureLightObserver(out reason);

        public bool CanSupportXrArray(ShaderRuntimeRequirement requirement, out string reason)
            => Healthy(out reason) && lights.CanSupportXrArray(requirement, out reason) && EnsureLightObserver(out reason);

        public void ValidateFrame(Camera camera, IReadOnlyList<ShaderRuntimeRequirement> requirements)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GameNativeShaderResources));
            if (observationFailure != null) throw new NotSupportedException(observationFailure);
            lights.ValidateFrame(camera, requirements);
        }

        private bool Healthy(out string reason)
        {
            if (disposed) return Reject("The shared game-input source is disposed.", out reason);
            reason = observationFailure;
            return reason == null;
        }

        private bool EnsureLightObserver(out string reason)
        {
            reason = null;
            if (disposed) return Reject("The shared runtime game light verifier has been disposed.", out reason);
            if (installationFailure != null) return Reject(installationFailure, out reason);
            if (cameraCallback != null) return true;
            if (activeLights != null) return Reject("Another verifier owns observation of the original game light callback.", out reason);
            try
            {
                cameraCallback = lights.CameraCallback; activeLights = this;
                lightObserver.Patch(cameraCallback, prefix: LightHook(nameof(BeforeLights)), postfix: LightHook(nameof(AfterLights)), finalizer: LightHook(nameof(FinishLights)));
                return true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            {
                installationFailure = "Cannot observe the verified game light callback: " + error.GetType().Name + ": " + error.Message;
                RemoveLightObserver();
                return Reject(installationFailure, out reason);
            }
        }

        private static HarmonyMethod LightHook(string name)
            => new HarmonyMethod(typeof(GameNativeShaderResources).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        private static void BeforeLights(object __instance, Camera __1, out BeatSaberDirectionalLightSource.CallbackInvocation __state)
        {
            __state = default;
            var owner = activeLights;
            if (owner == null) return;
            try { __state = owner.lights.BeginInvocation(__instance, __1); }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            { owner.observationFailure = "Game light observation failed: " + error.Message; }
        }

        private static void AfterLights(BeatSaberDirectionalLightSource.CallbackInvocation __state, bool __runOriginal)
        {
            var owner = activeLights;
            if (owner == null) return;
            try { owner.lights.CompleteInvocation(__state, __runOriginal); }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            { owner.observationFailure = "Game light observation failed: " + error.Message; }
        }

        private static Exception FinishLights(Exception __exception, BeatSaberDirectionalLightSource.CallbackInvocation __state)
        {
            var owner = activeLights;
            if (owner != null)
                try { owner.lights.EndInvocation(__state, __exception); }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
                { owner.observationFailure = "Game light observation failed: " + error.Message; }
            return __exception;
        }

        private void RemoveLightObserver()
        {
            if (cameraCallback != null) lightObserver.Unpatch(cameraCallback, HarmonyPatchType.All, lightObserver.Id);
            cameraCallback = null;
            if (ReferenceEquals(activeLights, this)) activeLights = null;
        }

        private static bool Reject(string message, out string reason) { reason = message; return false; }
    }
}
