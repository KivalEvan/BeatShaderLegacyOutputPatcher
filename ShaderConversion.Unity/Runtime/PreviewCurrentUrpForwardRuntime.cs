using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly List<PreviewCurrentUrpForwardOwner> currentForwardOwners = new List<PreviewCurrentUrpForwardOwner>();
        private readonly Dictionary<PreviewOriginalOpaqueDepthRegistration, PreviewOriginalOpaqueDepthSemanticSelection.Frame> currentForwardDepth
            = new Dictionary<PreviewOriginalOpaqueDepthRegistration, PreviewOriginalOpaqueDepthSemanticSelection.Frame>();
        private int currentForwardDepthFrame = -1;
        private void CertifyCurrentForwardVisibility(GameObject root, PreviewMonoShaderRegistration registration)
        {
            foreach (var draw in registration.Draws.Where(item => item.State.OriginalForceOff))
            {
                var profile = draw.Bindings?.Contract.CurrentUrpForward;
                var matches = opaqueDepthProducers.Where(depth => !depth.IsSuspended && depth.PreviewRoot == root
                    && depth.Source.DrawRenderer == draw.Renderer && depth.Source.Material == draw.Source
                    && depth.Source.Slot == draw.Slot).ToArray();
                if (profile == null || matches.Length != 1)
                    throw new NotSupportedException("Current forward cannot make caller-hidden content visible; only this runtime's exact owned-depth suppression is eligible.");
                draw.CurrentForwardDepthVisibility = new PreviewCurrentUrpForwardDepthVisibility(matches[0], profile,
                    root, draw.Renderer, draw.Source, draw.Slot);
            }
        }
        internal void RetainCurrentForwardOwner(PreviewCurrentUrpForwardOwner owner)
        { CheckMutation(); currentForwardOwners.Add(owner); }
        internal bool HasCurrentForwardResources(PreviewCurrentUrpForwardArtifact artifact)
        {
            foreach (var binding in retired)
                if (binding.Contract.CurrentUrpForward?.Owns(artifact) == true && !binding.IsReleased) return true;
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                    if (draw.Bindings?.Contract.CurrentUrpForward?.Owns(artifact) == true) return true;
            }
            return false;
        }
        private void CleanupCurrentForward()
        {
            if (currentForwardOwners.Count != 0)
            {
                using var lease = UnityEngine.Pool.ListPool<PreviewCurrentUrpForwardOwner>.Get(out var snapshot);
                snapshot.AddRange(currentForwardOwners);
                foreach (var owner in snapshot)
                {
                    if (disposeRequested) owner.Dispose();
                    owner.PumpCleanup();
                    if (owner.IsReleased) currentForwardOwners.Remove(owner);
                }
            }
            if (currentForwardDepthFrame != Time.frameCount) currentForwardDepth.Clear();
        }
        internal void RecordCurrentForwardDepth(PreviewOriginalOpaqueDepthRegistration depth, PreviewOriginalOpaqueDepthSemanticSelection.Frame receipt)
        {
            if(currentForwardDepthFrame!=Time.frameCount){currentForwardDepth.Clear();currentForwardDepthFrame=Time.frameCount;}
            currentForwardDepth[depth]=receipt;
        }
        internal void RecordCurrentForward(PreviewMonoBindings binding, UniversalCameraData camera, UniversalLightData lights, UniversalShadowData shadows)
        {
            var inputs=binding?.CurrentForwardInputs;if(inputs==null)return;
            try { inputs.Record(camera,lights,shadows); }
            catch (NotSupportedException failure)
            {
                if (!QuarantineSharedCurrentBinding(binding, failure)) throw;
                return;
            }
            if(!inputs.RequiresScreenShadows)return;
            if(currentForwardDepthFrame!=Time.frameCount)throw new NotSupportedException("Current forward has no same-frame original depth/collector producer.");
            var matchCount=0;
            PreviewOriginalOpaqueDepthRegistration matchKey=null;
            PreviewOriginalOpaqueDepthSemanticSelection.Frame matchValue=default;
            foreach(KeyValuePair<PreviewOriginalOpaqueDepthRegistration,PreviewOriginalOpaqueDepthSemanticSelection.Frame> pair in currentForwardDepth)
            {
                if(!inputs.MatchesDepth(pair.Key))continue;
                matchCount++;
                matchKey=pair.Key;
                matchValue=pair.Value;
            }
            if(matchCount!=1)throw new NotSupportedException("Current forward requires exactly its own original renderer/Material depth receipt.");
            inputs.BindShadowFrame(matchKey,matchValue);
        }
    }
}
