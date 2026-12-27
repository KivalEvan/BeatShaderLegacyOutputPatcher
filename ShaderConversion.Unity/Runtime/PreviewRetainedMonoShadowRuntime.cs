using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRegistration
    {
        private readonly List<IPreviewRetainedMonoShadowInputs> retainedMonoShadows = new List<IPreviewRetainedMonoShadowInputs>();
        internal List<IPreviewRetainedMonoShadowInputs> RetainedMonoShadows => retainedMonoShadows;

        /// <summary>Adds one resolved retained-MONO shadow selection to its existing exact source-control camera registration.</summary>
        /// <param name="selection">The same resolved camera set's RetainedMonoShadowCaster selection.</param>
        /// <remarks>Shares camera-scoped renderer suppression, original slots and deferred cleanup. Allocates four separate owned
        /// shadow Materials and current-input buffer banks; source Shader/Material/Mesh and authored cast mode/masks are unchanged.
        /// Call outside rendering on the runtime's creating thread and retain borrowed owners until IsReleased.</remarks>
        /// <exception cref="ArgumentNullException">The selection is absent.</exception>
        /// <exception cref="NotSupportedException">The registration, native owner, renderer, pass or input producer is unsupported.</exception>
        /// <exception cref="InvalidOperationException">The registration is disposed, already attached, or a rendering scope is open.</exception>
        public void AttachRetainedMonoShadowCaster(PreviewRetainedMonoShadowCasterSelection selection)
        {
            if (selection == null) throw new ArgumentNullException(nameof(selection));
            owner.CheckMutation();
            if (disposed || retainedMonoShadows.Count != 0) throw new InvalidOperationException("Attach one retained-MONO shadow selection to a live exact camera registration.");
            var passes = selection.CameraPasses;
            PreviewMonoShaderContract.ValidateSourceControlGeometryPassSet(passes);
            var selected = draws.Where(draw => draw.Source == passes.Source && draw.State.ScopedSourceControlGeometry).ToArray();
            if (!diagnosticInputs || selected.Length != passes.Contracts.Length || selected.Length == 0
                || !selected.Select(draw => draw.Bindings.Contract).SequenceEqual(passes.Contracts)
                || selected.Any(draw => draw.State != selected[0].State || draw.Slot != selected[0].Slot || draw.Submesh != selected[0].Submesh)
                || passes.RetainedMonoShadowCaster != selection)
                throw new NotSupportedException("Retained-MONO shadows require the exact resolved camera family's same renderer, original slot and native Material owner.");
            var shadow = new PreviewRetainedMonoShadowInputs(selection, selected[0]);
            retainedMonoShadows.Add(shadow);
            try { shadow.Initialize(); owner.RetainedMonoShadowAttached(this); }
            catch { shadow.Retire(); owner.OwnRetiredShadow(shadow); retainedMonoShadows.Clear(); throw; }
        }

        private void RetireRetainedMonoShadows()
        { foreach (var shadow in retainedMonoShadows) { shadow.Retire(); owner.OwnRetiredShadow(shadow); } }
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly List<IPreviewRetainedMonoShadowInputs> retiredShadows = new List<IPreviewRetainedMonoShadowInputs>();
        internal static bool SameShadowKeywords(string[] expected, string[] current)
        {
            if (current.Length != expected.Length) return false;
            // Material.shaderKeywords returns a fresh array. Sort that copy in place.
            if (current.Length > 1) Array.Sort(current, StringComparer.Ordinal);
            for (int i = 0; i < current.Length; i++)
                if (current[i] != expected[i]) return false;
            return true;
        }

        internal void CollectRetainedMonoShadows(List<IPreviewRetainedMonoShadowInputs> draws, bool native)
        {
            foreach (var registration in registrations)
                foreach (var shadow in registration.RetainedMonoShadows)
                {
                    if (shadow is IPreviewNativeShadowRendererInputs nativeShadow)
                    {
                        if (native && nativeShadow.NativeRenderingEnabled) draws.Add(shadow);
                    }
                    else if (!native) draws.Add(shadow);
                }
        }
        internal bool HasRetainedMonoShadows
        {
            get
            {
                foreach (var registration in registrations)
                    if (registration.RetainedMonoShadows.Count != 0) return true;
                return false;
            }
        }
        internal void RetainedMonoShadowAttached(PreviewMonoShaderRegistration registration)
        {
            if (disposeRequested || !diagnosticNativeInputs || !registrations.Contains(registration))
                throw new NotSupportedException("Retained-MONO shadow attachment lost its exact live diagnostic runtime owner.");
            generation++; lastFrame = -1;
        }
        internal void OwnRetiredShadow(IPreviewRetainedMonoShadowInputs shadow)
        { if (!retiredShadows.Contains(shadow)) retiredShadows.Add(shadow); }
        private void CleanupRetainedMonoShadows()
        {
            if (retiredShadows.Count == 0) return;
            using var lease = UnityEngine.Pool.ListPool<IPreviewRetainedMonoShadowInputs>.Get(out var snapshot);
            snapshot.AddRange(retiredShadows);
            foreach (var shadow in snapshot) if (shadow.TryRelease()) retiredShadows.Remove(shadow);
        }
    }
}
