using System;
using Newtonsoft.Json.Linq;
using ShaderConversion.Unity;

namespace AssetBundlePreview
{
    internal sealed class PreviewShaderRegistration : IDisposable
    {
        private readonly LegacyShaderRegistration legacy;
        private readonly PreviewCurrentUrpForwardRegistration currentForward;
        private readonly PreviewPreparedGraphRegistration preparedGraph;
        private readonly PreviewMonoShaderRegistration mono;
        private readonly PreviewNoGeometryRendererRegistration noGeometry;
        private readonly PreviewIgnoredTextRendererRegistration ignoredText;
        private readonly PreviewStencilClosure stencilClosure;
        private readonly PreviewSkinnedGeometryFraming geometryFraming;
        private PreviewShaderRegistration current;
        private readonly Func<PreviewShaderRegistration, PreviewShaderRegistration> refresh;
        private readonly Action release;
        private string refreshError;
        private bool disposed;
        private int materialTransitions;
        internal PreviewShaderRegistration(PreviewShaderRegistration current,
            Func<PreviewShaderRegistration, PreviewShaderRegistration> refresh, Action release)
        { this.current = current; this.refresh = refresh; this.release = release; }
        internal PreviewShaderRegistration(PreviewPreparedGraphRegistration preparedGraph) { this.preparedGraph = preparedGraph; }
        internal PreviewShaderRegistration(PreviewCurrentUrpForwardRegistration currentForward)
        { this.currentForward = currentForward; }
        internal void RefreshAnimatedMaterials()
        {
            if (disposed || refresh == null || refreshError != null) return;
            try
            {
                var next = refresh(current);
                if (next != null) { current = next; materialTransitions++; }
            }
            catch (Exception failure) { refreshError = failure.Message; }
        }
        internal void ValidateStaticMaterialReplacement(System.Collections.Generic.IReadOnlyDictionary<UnityEngine.MeshRenderer, UnityEngine.Material> previous)
        {
            if (legacy != null || noGeometry != null || ignoredText != null || mono == null)
                throw new NotSupportedException("Animated Material replacement requires one complete controlled-preview owner without legacy or opaque auxiliary registrations.");
            mono.ValidateStaticMaterialReplacement(previous);
        }
        internal PreviewShaderRegistration(LegacyShaderRegistration legacy, PreviewMonoShaderRegistration mono,
            PreviewNoGeometryRendererRegistration noGeometry = null, PreviewIgnoredTextRendererRegistration ignoredText = null, PreviewStencilClosure stencilClosure = null, PreviewSkinnedGeometryFraming geometryFraming = null)
        { this.legacy = legacy; this.mono = mono; this.noGeometry = noGeometry; this.ignoredText = ignoredText; this.stencilClosure = stencilClosure; this.geometryFraming = geometryFraming; }
        internal bool TryFitCurrentGeometry(UnityEngine.Transform wrapper, float size, UnityEngine.Vector3 target, out UnityEngine.Bounds bounds)
        {
            bounds = default(UnityEngine.Bounds);
            // An animated-material lifecycle may later select an unproved Shader; retain the existing framing route.
            return current == null && !disposed && IsReady && geometryFraming != null && geometryFraming.TryFit(wrapper, size, target, out bounds);
        }
        internal bool IsReady => !disposed && refreshError == null && (current != null ? current.IsReady : IsCurrentReady);
        internal bool Owns(PreviewPreparedGraphRegistration owner) => ReferenceEquals(preparedGraph, owner);
        private bool IsCurrentReady => (preparedGraph == null || preparedGraph.IsReady) && (currentForward == null || currentForward.IsReady) && (legacy == null || legacy.IsReady) && (mono == null || mono.IsReady)
            && (noGeometry == null || noGeometry.IsReady) && (ignoredText == null || ignoredText.IsReady) && stencilClosure?.Error == null;
        internal string Error => refreshError ?? (current != null ? current.Error : CurrentError);
        private string CurrentError => preparedGraph?.Error ?? currentForward?.Error ?? stencilClosure?.Error ?? legacy?.Error ?? mono?.Error ?? noGeometry?.Error ?? ignoredText?.Error;
        internal int AppliedMaterialCount => current?.AppliedMaterialCount ?? CurrentAppliedMaterialCount;
        private int CurrentAppliedMaterialCount => preparedGraph?.AppliedMaterialCount ?? currentForward?.AppliedMaterialCount ?? (legacy?.AppliedMaterialCount ?? 0) + (mono?.AppliedMaterialCount ?? 0);
        internal int BoundFrameCount
        {
            get
            {
                if (current != null) return current.BoundFrameCount;
                if (preparedGraph != null) return preparedGraph.BoundFrameCount;
                if (currentForward != null) return currentForward.BoundFrameCount;
                int frames = legacy != null && mono != null ? Math.Min(legacy.BoundFrameCount, mono.BoundFrameCount)
                    : legacy?.BoundFrameCount ?? mono?.BoundFrameCount ?? noGeometry?.BoundFrameCount ?? ignoredText?.BoundFrameCount ?? 0;
                if (noGeometry != null) frames = Math.Min(frames, noGeometry.BoundFrameCount);
                return ignoredText == null ? frames : Math.Min(frames, ignoredText.BoundFrameCount);
            }
        }
        internal int LegacyPassRendererCount => current?.LegacyPassRendererCount ?? CurrentPassRendererCount;
        private int CurrentPassRendererCount => preparedGraph?.PassRendererCount ?? currentForward?.PassRendererCount ?? (legacy?.LegacyPassRendererCount ?? 0) + (mono?.LegacyPassRendererCount ?? 0);
        internal JObject Capture()
        {
            if (preparedGraph != null) return preparedGraph.Capture();
            if (currentForward != null) return currentForward.Capture();
            if (current != null)
            {
                var snapshot = current.Capture();
                snapshot["ready"] = IsReady; snapshot["error"] = Error;
                snapshot["animatedMaterialTransitions"] = materialTransitions;
                return snapshot;
            }
            var result = new JObject
            {
                ["ready"] = IsReady, ["error"] = Error, ["appliedMaterialCount"] = AppliedMaterialCount,
                ["boundFrameCount"] = BoundFrameCount, ["legacyPassRendererCount"] = LegacyPassRendererCount,
                ["controlledPreviewInputs"] = mono != null
            };
            if (mono != null) result["controlledPreview"] = JObject.FromObject(mono.GetDiagnostics());
            if (stencilClosure != null) result["stencilClosure"] = stencilClosure.Diagnostics();
            if (noGeometry != null) result["noGeometryOwners"] = JObject.FromObject(noGeometry.GetDiagnostics());
            if (ignoredText != null) result["ignoredTextOwners"] = JObject.FromObject(ignoredText.GetDiagnostics());
            return result;
        }
        public void Dispose()
        {
            if (disposed) return;
            if (preparedGraph != null) { preparedGraph.Dispose(); disposed = true; return; }
            if (currentForward != null) { currentForward.Dispose(); disposed = true; return; }
            if (current != null)
            {
                current.Dispose(); release?.Invoke(); disposed = true; return;
            }
            stencilClosure?.Dispose();
            try { legacy?.Dispose(); mono?.Dispose(); }
            finally { try { ignoredText?.Dispose(); } finally { noGeometry?.Dispose(); } }
            disposed = true;
        }
    }
}
