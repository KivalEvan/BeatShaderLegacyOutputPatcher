using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal enum ShaderCameraPassOrder { Ordinary, RetainedStock }

    internal interface IShaderCameraPasses
    {
        ShaderCameraPassOrder Order { get; }
        void PreCull(ScriptableRenderer renderer, in CameraData cameraData);
        void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData);
        void CaptureQueue(ScriptableRenderer renderer, LegacyCameraSetRendererFeature dispatcher);
    }

    /// <summary>Shares automatic ordinary and retained-stock camera-set dispatch on one actual renderer.</summary>
    /// <remarks>Only explicitly attached cameras contribute passes. Each route keeps its own pass, input and retirement owners.</remarks>
    public sealed class LegacyCameraSetRendererFeature : ScriptableRendererFeature
    {
        private static readonly Dictionary<ScriptableRenderer, LegacyCameraSetRendererFeature> Installed
            = new Dictionary<ScriptableRenderer, LegacyCameraSetRendererFeature>();
        private readonly Dictionary<Camera, List<Attachment>> cameras = new Dictionary<Camera, List<Attachment>>();
        private ScriptableRenderer renderer;
        private List<ScriptableRendererFeature> features;
        private int routeCount, ownerCount;
        private bool retired;
        internal int CameraCount => cameras.Count;
        internal int RouteCount => routeCount;

        internal static RendererLease Retain(ScriptableRenderer renderer, Action<Object> destroy)
        {
            var features = (List<ScriptableRendererFeature>)PinnedUrpContract.FeatureList.GetValue(renderer);
            if (features == null) throw new NotSupportedException("The actual renderer feature list is unavailable.");
            if (!Installed.TryGetValue(renderer, out var feature))
            {
                feature = CreateInstance<LegacyCameraSetRendererFeature>();
                feature.hideFlags = HideFlags.HideAndDontSave;
                feature.renderer = renderer; feature.features = features;
                try
                {
                    feature.Create(); feature.SetActive(false); Installed.Add(renderer, feature);
                }
                catch { features.Remove(feature); feature.Dispose(); destroy(feature); throw; }
            }
            else if (!feature || feature.retired || !ReferenceEquals(feature.features, features)
                || feature.routeCount != 0 && (!feature.isActive || !features.Contains(feature)))
                throw new NotSupportedException("The shared camera-set dispatcher lost its exact active renderer installation; retire its existing camera routes.");

            feature.ownerCount++;
            return new RendererLease(feature, destroy);
        }

        internal static void AddMonoFeature(ScriptableRenderer renderer, List<ScriptableRendererFeature> features,
            PreviewMonoShaderRendererFeature feature)
        {
            // A late companion camera must enqueue before the dispatcher takes its final queue snapshot.
            int tail = features.Count - 1;
            if (tail >= 0 && Installed.TryGetValue(renderer, out var dispatcher) && dispatcher && !dispatcher.retired
                && dispatcher.routeCount > 0 && ReferenceEquals(dispatcher.features, features) && ReferenceEquals(features[tail], dispatcher))
                features.Insert(tail, feature);
            else features.Add(feature);
        }

        private Attachment AttachCamera(Camera camera, IShaderCameraPasses passes)
        {
            if (!camera) throw new ArgumentException("Attach an existing camera.", nameof(camera));
            if (retired || !this || !ReferenceEquals(PinnedUrpContract.FeatureList.GetValue(renderer), features)
                || routeCount != 0 && (!isActive || !features.Contains(this)))
                throw new NotSupportedException("The shared camera-set dispatcher lost its exact renderer installation.");
            if (routeCount == 0) { features.Add(this); SetActive(true); }
            var attachment = new Attachment(this, camera, passes);
            if (!cameras.TryGetValue(camera, out var routes))
            { routes = new List<Attachment>(); cameras.Add(camera, routes); }
            int index = 0;
            while (index < routes.Count && routes[index].Passes.Order <= passes.Order) index++;
            routes.Insert(index, attachment); routeCount++;
            return attachment;
        }

        /// <summary>Initializes the feature. Specific camera passes are supplied by runtime attachments.</summary>
        public override void Create() { }

        /// <summary>Prepares attached routes in order for the exact renderer and camera before culling.</summary>
        public override void OnCameraPreCull(ScriptableRenderer actual, in CameraData cameraData)
        {
            if (retired || !ReferenceEquals(actual, renderer) || !cameras.TryGetValue(cameraData.camera, out var routes)) return;
            for (int index = 0; index < routes.Count; index++) routes[index].Passes.PreCull(actual, in cameraData);
        }

        /// <summary>Enqueues passes for the exact renderer and camera, then lets each route inspect the resulting queue.</summary>
        public override void AddRenderPasses(ScriptableRenderer actual, ref RenderingData renderingData)
        {
            if (retired || !ReferenceEquals(actual, renderer) || !cameras.TryGetValue(renderingData.cameraData.camera, out var routes)) return;
            for (int index = 0; index < routes.Count; index++) routes[index].Passes.Enqueue(actual, ref renderingData);
            // Retained stock witnesses the final owned queue, after ordinary inputs
            // and every other route for this exact camera have contributed.
            for (int index = 0; index < routes.Count; index++) routes[index].Passes.CaptureQueue(actual, this);
        }

        /// <summary>Retires the feature so subsequent camera callbacks skip its routes.</summary>
        protected override void Dispose(bool disposing) { retired = true; base.Dispose(disposing); }

        private void Detach(Attachment attachment)
        {
            if (cameras.TryGetValue(attachment.Camera, out var routes) && routes.Remove(attachment))
            {
                routeCount--;
                if (routes.Count == 0) cameras.Remove(attachment.Camera);
            }
            if (routeCount != 0) return;
            features.Remove(this); SetActive(false);
        }

        private void ReleaseRenderer(Action<Object> destroy)
        {
            if (ownerCount == 1 && routeCount != 0)
                throw new InvalidOperationException("Retire shared camera routes before releasing their final renderer owner.");
            if (ownerCount > 1) { ownerCount--; return; }
            features.Remove(this); Dispose(); destroy(this); Installed.Remove(renderer); ownerCount = 0;
        }

        internal sealed class RendererLease : IDisposable
        {
            private LegacyCameraSetRendererFeature owner;
            private readonly Action<Object> destroy;
            internal LegacyCameraSetRendererFeature Feature => owner;
            internal RendererLease(LegacyCameraSetRendererFeature owner, Action<Object> destroy) { this.owner = owner; this.destroy = destroy; }
            internal Attachment Attach(Camera camera, IShaderCameraPasses passes)
            {
                if (ReferenceEquals(owner, null)) throw new ObjectDisposedException(nameof(RendererLease));
                return owner.AttachCamera(camera, passes);
            }
            public void Dispose() { if (!ReferenceEquals(owner, null)) { owner.ReleaseRenderer(destroy); owner = null; } }
        }

        internal sealed class Attachment : IDisposable
        {
            private LegacyCameraSetRendererFeature owner;
            internal readonly Camera Camera;
            internal readonly IShaderCameraPasses Passes;
            internal LegacyCameraSetRendererFeature Feature => owner;
            internal bool IsActive => owner && !owner.retired && owner.isActive && owner.features.Contains(owner);
            internal Attachment(LegacyCameraSetRendererFeature owner, Camera camera, IShaderCameraPasses passes)
            { this.owner = owner; Camera = camera; Passes = passes; }
            public void Dispose() { if (!ReferenceEquals(owner, null)) { owner.Detach(this); owner = null; } }
        }
    }
}
