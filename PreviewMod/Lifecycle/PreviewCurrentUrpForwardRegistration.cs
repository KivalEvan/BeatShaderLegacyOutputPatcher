using System;
using System.IO;
using Newtonsoft.Json.Linq;
using ShaderConversion.Unity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;

namespace AssetBundlePreview
{
    // One card owns one private lease. Repeated cards must not transfer the same projection lease twice.
    internal sealed class PreviewCurrentUrpForwardRegistration : IDisposable
    {
        private readonly OriginalCurrentUrpForwardPreviewPlan plan;
        private readonly OriginalContentLease source, projection;
        private readonly PreviewMonoShaderRuntime runtime;
        private readonly GameObject root;
        private readonly long materialPathId;
        private PreviewCurrentUrpForwardOwner owner;
        private PreviewCurrentUrpForwardOwner.Observation observation;
        private string error;
        private bool retiring, released;

        internal PreviewCurrentUrpForwardRegistration(OriginalCurrentUrpForwardPreviewPlan plan,
            OriginalContentLoader loader, OriginalContentLease source, PreviewMonoShaderRuntime runtime,
            GameObject root, long materialPathId)
        {
            this.plan = plan; this.source = source; this.runtime = runtime;
            this.root = root; this.materialPathId = materialPathId;
            projection = loader.BeginControlledPreviewLoad(plan);
        }

        internal bool IsReleased => released;
        internal bool IsRetiring => retiring;
        internal bool IsReady => !retiring && error == null && owner != null && observation.RegistrationReady;
        internal string Error => error ?? observation.RegistrationError;
        internal int BoundFrameCount => observation.BoundFrameCount;
        internal int AppliedMaterialCount => observation.AppliedMaterialCount;
        internal int PassRendererCount => observation.LegacyPassRendererCount;

        internal void Pump()
        {
            if (released) return;
            if (!retiring && owner == null)
            {
                try
                {
                    if (!root || !source.IsLoaded)
                        throw new InvalidOperationException("The original current-forward preview owner disappeared during private loading.");
                    if (projection.IsLoaded) owner = plan.Register(runtime, source, projection, root, materialPathId);
                    else if (projection.State != OriginalContentLeaseState.Loading)
                        throw new IOException("The current-forward private shader did not load.", projection.LoadError);
                }
                catch (Exception failure)
                {
                    error = failure.Message;
                    Dispose();
                }
            }
            if (owner != null) observation = owner.CaptureObservation();
            if (retiring && (owner != null ? owner.IsReleased : projection.IsReleased)) released = true;
        }

        internal JObject Capture() => new JObject
        {
            ["ready"] = IsReady, ["error"] = Error, ["boundFrameCount"] = BoundFrameCount,
            ["appliedMaterialCount"] = AppliedMaterialCount, ["legacyPassRendererCount"] = PassRendererCount,
            ["controlledPreviewInputs"] = true,
            ["currentUrpForward"] = owner == null ? new JObject { ["projectionLease"] = projection.State.ToString() }
                : JObject.FromObject(observation.GetDiagnostics()),
            ["lightingSemantics"] = "Current URP directional lighting and current classic SH; original source objects and other roles are retained",
            ["released"] = released
        };

        public void Dispose()
        {
            if (retiring) return;
            retiring = true;
            if (owner != null) owner.Dispose();
            else projection.Release();
        }
    }
}
