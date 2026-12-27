using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ShaderConversion;
using ShaderConversion.Unity;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace AssetBundlePreview
{
    // The library owns publication verification; this game consumer owns the
    // subscription to the actual original callback and its Harmony invocation state.
    internal sealed class GameNativeShaderResources : IXrNativeGlobalArrayResources, ICurrentBloomFogSource, IDisposable
    {
        private static GameNativeShaderResources activeLights;
        private readonly BeatSaberDirectionalLightSource lights = new BeatSaberDirectionalLightSource();
        private readonly Harmony lightObserver = new Harmony("AssetBundlePreview.CurrentGameLights." + Guid.NewGuid().ToString("N"));
        private MethodInfo cameraCallback;
        private GameBloomFogSource bloomFog;
        private string installationFailure;
        private bool disposed;

        public bool CanSupportBloomFog(out string reason)
        {
            if (disposed) return Reject("The preview's game bloom observer has been disposed.", out reason);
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
            disposed = true; RemoveLightObserver(); lights.Dispose(); bloomFog?.Dispose();
        }

        internal object LightDiagnostics()
        {
            var result = new Dictionary<string, object>();
            foreach (var item in lights.GetDiagnostics()) result.Add(item.Key, item.Value);
            result["installed"] = cameraCallback != null;
            result["installationFailure"] = installationFailure;
            result["provider"] = typeof(BeatSaberDirectionalLightSource).FullName;
            return result;
        }

        internal object BloomFogDiagnostics() => bloomFog?.Diagnostics() ?? new
        {
            installed = false, disposed, observationFailure = "The optional bloom producer observation has not been requested."
        };

        public bool CanSupport(ShaderRuntimeRequirement requirement, out string reason)
            => lights.CanSupport(requirement, out reason) && EnsureLightObserver(out reason);

        public bool CanSupportXrArray(ShaderRuntimeRequirement requirement, out string reason)
            => lights.CanSupportXrArray(requirement, out reason) && EnsureLightObserver(out reason);

        public void ValidateFrame(Camera camera, IReadOnlyList<ShaderRuntimeRequirement> requirements)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GameNativeShaderResources));
            lights.ValidateFrame(camera, requirements);
        }

        private bool EnsureLightObserver(out string reason)
        {
            reason = null;
            if (disposed) return Reject("The preview's game light verifier has been disposed.", out reason);
            if (cameraCallback != null) return true;
            if (activeLights != null) return Reject("Another verifier owns observation of the original game light callback.", out reason);
            try
            {
                cameraCallback = lights.CameraCallback; activeLights = this;
                lightObserver.Patch(cameraCallback, prefix: LightHook(nameof(BeforeLights)), postfix: LightHook(nameof(AfterLights)), finalizer: LightHook(nameof(FinishLights)));
                return true;
            }
            catch (Exception error)
            {
                RemoveLightObserver();
                installationFailure = "Cannot observe the verified game light callback: " + error.GetType().Name + ": " + error.Message;
                return Reject(installationFailure, out reason);
            }
        }

        private static HarmonyMethod LightHook(string name)
            => new HarmonyMethod(typeof(GameNativeShaderResources).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));

        private static void BeforeLights(object __instance, Camera __1, out BeatSaberDirectionalLightSource.CallbackInvocation __state)
            => __state = activeLights?.lights.BeginInvocation(__instance, __1) ?? default;

        private static void AfterLights(BeatSaberDirectionalLightSource.CallbackInvocation __state, bool __runOriginal)
        {
            activeLights?.lights.CompleteInvocation(__state, __runOriginal);
        }

        private static Exception FinishLights(Exception __exception, BeatSaberDirectionalLightSource.CallbackInvocation __state)
        {
            activeLights?.lights.EndInvocation(__state, __exception);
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
