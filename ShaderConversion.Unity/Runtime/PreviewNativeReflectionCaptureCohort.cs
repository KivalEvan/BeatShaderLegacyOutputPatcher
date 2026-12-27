using System;
using System.Linq;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        internal bool HasNullableReflectionCaptureCohort => HasNullableStockCaptures
            && registrations.Exists(static registration => registration.HasNativeReflection);

        private static bool IsCurrentOpaqueReflectionPrefix(PreviewMonoShaderRegistration.Draw draw)
            => draw.NativeReflection && !draw.NativeNullableStatic && draw.Bindings.Contract.CurrentUrpForward != null
                && draw.Bindings.Contract.Capture == null && draw.Source.renderQueue >= RenderQueueRange.opaque.lowerBound
                && draw.Source.renderQueue <= RenderQueueRange.opaque.upperBound;

        private static void RequireCurrentReflectionCaptureCohort(PreviewMonoShaderRegistration.Draw[] all)
        {
            var urpCaptures = all.Where(draw => draw.Bindings?.Contract.Capture != null).ToArray();
            if (urpCaptures.Length != 0 && urpCaptures.All(draw => draw.NativeNullableStatic && draw.Bindings.Contract.UsesNativeUrpSceneColor)) return;
            if (all.Any(draw => draw.NativeParticle || draw.NativeParticleRole
                || draw.NativeReflection && !IsCurrentOpaqueReflectionPrefix(draw)))
                throw new NotSupportedException("A shared stock named capture accepts only current opaque reflection lists without their own capture; particle or archived reflection scopes retain their separate order requirement.");
            var captures = all.Where(draw => draw.Bindings?.Contract.Capture != null
                || draw.NativeNullableStatic && draw.NullablePassContracts.Any(contract => contract.Capture != null)).ToArray();
            // The direct particle path copies scene color in the transparent phase, after
            // current opaque reflection lists. No stock named-capture queue boundary participates.
            if (captures.Length != 0 && captures.All(draw => draw.NativeParticleCameraPass
                && draw.Bindings?.Contract.HasOriginalSpiPairedCaptureDepth == true
                && draw.Bindings.EffectiveNativeQueue > RenderQueueRange.opaque.upperBound)) return;
            if (captures.Length == 0 || captures.Any(draw => !draw.NativeNullableStatic || draw.Bindings.Contract.Capture == null
                || draw.Source.renderQueue <= RenderQueueRange.opaque.upperBound))
                throw new NotSupportedException("Current opaque reflection can precede only one complete transparent nullable named-capture domain; direct or opaque capture order remains unqualified.");
            if (all.Any(draw => !draw.NativeNullableStatic && draw.Source.renderQueue > RenderQueueRange.opaque.upperBound))
                throw new NotSupportedException("A controlled transparent submission outside the native stock array has no proved order within the shared capture prefix.");
            var first = captures[0];
            var queue = PreviewNullableCaptureQueueBoundary.Read(all.Select(draw => draw.Source.renderQueue).ToArray(),
                all.Select(draw => draw.Bindings?.Contract.Capture != null).ToArray());
            foreach (var draw in all)
                ValidateNullableCaptureDraw(draw, queue, first.Bindings.Contract.Capture,
                    first.Renderer.sortingLayerID, first.Renderer.sortingOrder);
        }
    }
}
