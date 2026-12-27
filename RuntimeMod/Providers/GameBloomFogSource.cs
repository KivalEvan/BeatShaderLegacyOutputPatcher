using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ShaderConversion.Unity;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace BeatShaderRuntime.Providers
{
    // The reusable verifier owns observation state; the runtime mod bridge
    // owns Harmony subscriptions and forwards the actual original invocation results.
    internal sealed class GameBloomFogSource : ICurrentBloomFogSource, IDisposable
    {
        private static GameBloomFogSource active;
        private readonly BeatSaberBloomFogSource source = new BeatSaberBloomFogSource();
        private readonly Harmony harmony = new Harmony("BeatShaderRuntime.CurrentBloomFog." + Guid.NewGuid().ToString("N"));
        private MethodInfo executePass, setData, setFog;
        private string installationFailure, bridgeFailure;
        private bool installed, disposed;

        internal object Diagnostics()
        {
            var values = new Dictionary<string, object>();
            foreach (var item in source.GetDiagnostics()) values.Add(item.Key, item.Value);
            values["installed"] = installed; values["installationFailure"] = installationFailure;
            values["bridgeFailure"] = bridgeFailure; values["provider"] = typeof(BeatSaberBloomFogSource).FullName;
            return values;
        }

        public bool CanSupportBloomFog(out string reason)
        {
            if (disposed) { reason = "The game bloom observer is disposed. " + installationFailure; return false; }
            if (installed) { reason = null; return true; }
            if (installationFailure != null) { reason = installationFailure; return false; }
            try
            {
                if (active != null) throw new NotSupportedException("Another observer owns the game bloom observation; dispose it before creating a second observer.");
                if (!source.CanSupportBloomFog(out reason)) return false;
                executePass = source.ExecuteCallback; setData = source.PublicationCallback; setFog = source.FogCallback;
                active = this;
                harmony.Patch(executePass, prefix: Hook(nameof(BeforeExecute)), postfix: Hook(nameof(AfterExecute)), finalizer: Hook(nameof(FinishExecute)));
                harmony.Patch(setData, prefix: Hook(nameof(BeforePublication)), postfix: Hook(nameof(AfterPublication)), finalizer: Hook(nameof(FinishPublication)));
                harmony.Patch(setFog, prefix: Hook(nameof(BeforeFogParams)), postfix: Hook(nameof(AfterFogParams)), finalizer: Hook(nameof(FinishFogParams)));
                installed = true; reason = null; return true;
            }
            catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException))
            {
                installationFailure = "Cannot observe the verified game bloom producer: " + error.GetType().Name + ": " + error.Message;
                RemoveHooks(); reason = installationFailure; return false;
            }
        }

        public CurrentBloomFogFrame RequireBloomFogFrame(UniversalCameraData camera)
        {
            if (!CanSupportBloomFog(out var reason)) throw new NotSupportedException(reason);
            if (bridgeFailure != null) throw new NotSupportedException(bridgeFailure);
            return source.RequireBloomFogFrame(camera);
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(GameBloomFogSource).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static));
        private void Record(Exception error)
        {
            bridgeFailure = "Bloom observation bridge failed.";
            try { bridgeFailure += " " + error.GetType().Name + ": " + error.Message; }
            catch { /* Preserve the original game exception even if diagnostic formatting fails. */ }
        }

        private static void BeforeExecute(object __0, UnsafeGraphContext __1, out BeatSaberBloomFogSource.PassObservation __state)
        {
            __state = null; var owner = active; if (owner == null) return;
            try { __state = owner.source.BeginPass(__0, __1); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static void AfterExecute(object __0, BeatSaberBloomFogSource.PassObservation __state, bool __runOriginal)
        {
            var owner = active; if (owner == null) return;
            try { owner.source.CompletePass(__state, __0, __runOriginal); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static Exception FinishExecute(Exception __exception, BeatSaberBloomFogSource.PassObservation __state)
        {
            var owner = active;
            if (owner != null) try { owner.source.EndPass(__state, __exception); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
            return __exception;
        }
        private static void BeforePublication(CommandBuffer __0, out BeatSaberBloomFogSource.PublicationObservation __state)
        {
            __state = null; var owner = active; if (owner == null) return;
            try { __state = owner.source.BeginPublication(__0); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static void AfterPublication(CommandBuffer __0, UnityEngine.Vector4 __1, UnityEngine.Vector2 __2,
            BeatSaberBloomFogSource.PublicationObservation __state, bool __runOriginal)
        {
            var owner = active; if (owner == null) return;
            try { owner.source.CompletePublication(__state, __0, __1, __2, __runOriginal); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static Exception FinishPublication(Exception __exception, BeatSaberBloomFogSource.PublicationObservation __state)
        {
            var owner = active;
            if (owner != null) try { owner.source.EndPublication(__state, __exception); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
            return __exception;
        }
        private static void BeforeFogParams(object __instance, out BeatSaberBloomFogSource.FogObservation __state)
        {
            __state = null; var owner = active; if (owner == null) return;
            try { __state = owner.source.BeginFog(__instance); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static void AfterFogParams(object __instance, float __0, float __1, float __2, float __3,
            BeatSaberBloomFogSource.FogObservation __state, bool __runOriginal)
        {
            var owner = active; if (owner == null) return;
            try { owner.source.CompleteFog(__state, __instance, __0, __1, __2, __3, __runOriginal); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
        }
        private static Exception FinishFogParams(Exception __exception, BeatSaberBloomFogSource.FogObservation __state)
        {
            var owner = active;
            if (owner != null) try { owner.source.EndFog(__state, __exception); } catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { owner.Record(error); }
            return __exception;
        }

        public void Dispose()
        {
            if (disposed) return;
            RemoveHooks(); source.Dispose(); disposed = true;
        }
        private void RemoveHooks()
        {
            var failures = new List<Exception>();
            foreach (var method in new[] { executePass, setData, setFog })
            {
                if (method == null) continue;
                try
                {
                    harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id);
                    if (method == executePass) executePass = null;
                    if (method == setData) setData = null;
                    if (method == setFog) setFog = null;
                }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { failures.Add(error); }
            }
            if (failures.Count != 0) throw new AggregateException("Owned bloom observer cleanup is incomplete.", failures);
            if (ReferenceEquals(active, this)) active = null;
            installed = false;
        }
    }
}
