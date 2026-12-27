using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private struct RenderContextScope
        {
            internal ScriptableRenderContext Context;
            internal List<Camera> Cameras;
            internal long Epoch;
            internal int OpenCameras;
            internal bool HadCamera;
        }
        private struct RenderCameraScope
        {
            internal ScriptableRenderContext Context;
            internal Camera Camera;
            internal long ContextEpoch, Token;
            internal int OrdinaryBegun, RetainedBegun;
        }
        private readonly List<RenderContextScope> renderContextScopes = new List<RenderContextScope>(4);
        private readonly List<RenderCameraScope> renderCameraScopes = new List<RenderCameraScope>(8);
        private long renderContextSequence, renderCameraSequence;
        private int contextCameraRecoveries;
        private string renderScopeError;
        private long CurrentOwnedCameraToken => renderCameraScopes.Count == 0 ? 0 : renderCameraScopes[renderCameraScopes.Count - 1].Token;

        private void BeginContext(ScriptableRenderContext context, List<Camera> contextCameras)
        {
            // A constructor can throw after this event, before any camera opens.
            // Merely observing a context never owns a camera or blocks mutation.
            renderContextScopes.Add(new RenderContextScope { Context = context, Cameras = contextCameras, Epoch = ++renderContextSequence });
            if (renderCameraScopes.Count != 0)
                HoldRetainedCameraScopes(new NotSupportedException("Nested render contexts cannot draw a retained original array; keep the outer camera publication gated until its own closure."));
        }

        private int OpenRenderCameraScope(ScriptableRenderContext context, Camera camera)
        {
            int contextIndex = -1;
            var sameContext = PinnedUrpContract.RenderContextsEqual;
            for (int index = renderContextScopes.Count - 1; index >= 0; index--)
                if (sameContext(renderContextScopes[index].Context, context)) { contextIndex = index; break; }
            if (contextIndex < 0)
            {
                var failure = new NotSupportedException("The camera has no observed owning render context; no new camera or Material publication was opened.");
                HoldRetainedCameraScopes(failure, true);
                throw failure;
            }
            var owner = renderContextScopes[contextIndex]; owner.OpenCameras++; owner.HadCamera = true;
            renderContextScopes[contextIndex] = owner;
            renderCameraScopes.Add(new RenderCameraScope { Context = context, Camera = camera, ContextEpoch = owner.Epoch, Token = ++renderCameraSequence });
            renderingCameras++;
            return renderCameraScopes.Count - 1;
        }

        private void RecordCameraBegin(int scopeIndex, int count, bool retained)
        {
            var scope = renderCameraScopes[scopeIndex];
            if (retained) scope.RetainedBegun = count; else scope.OrdinaryBegun = count;
            renderCameraScopes[scopeIndex] = scope;
        }

        private bool MatchesOpenRenderCamera(ScriptableRenderContext context, Camera camera)
        {
            if (renderCameraScopes.Count == 0) return false;
            var scope = renderCameraScopes[renderCameraScopes.Count - 1];
            return renderContextScopes.Count != 0 && renderContextScopes[renderContextScopes.Count - 1].Epoch == scope.ContextEpoch
                && PinnedUrpContract.RenderContextsEqual(scope.Context, context) && ReferenceEquals(scope.Camera, camera);
        }

        private void CloseRenderCameraScope(bool contextRecovery)
        {
            int index = renderCameraScopes.Count - 1;
            var scope = renderCameraScopes[index]; Exception failure = null;
            if (nativeStockParticleToken == scope.Token)
                try { RestoreNativeStockParticles(); }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { failure = error; }
            // The token stays current while each exact owner closes. A partial
            // begin calls only the owners whose begin was actually entered.
            for (int owner = 0; owner < scope.OrdinaryBegun; owner++)
                try { cameraSets[owner].EndCamera(scope.Camera); }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { failure = failure ?? error; }
            for (int owner = 0; owner < scope.RetainedBegun; owner++)
                try { retainedStockCameraSets[owner].EndCamera(scope.Camera); }
                catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { failure = failure ?? error; }
            // Recovery proves CPU closure, not a dormant owner's normal frame
            // validation. Only the ordinary paired callback records that receipt.
            if (!contextRecovery && !ReferenceEquals(scope.Camera, null))
                foreach (var set in preparedCameraSets)
                    try { set.EndDormantCamera(scope.Camera); }
                    catch (Exception error) when (!(error is OutOfMemoryException) && !(error is AccessViolationException)) { failure = failure ?? error; }
            renderCameraScopes.RemoveAt(index);
            renderingCameras--;
            for (int owner = renderContextScopes.Count - 1; owner >= 0; owner--)
                if (renderContextScopes[owner].Epoch == scope.ContextEpoch)
                {
                    var context = renderContextScopes[owner]; context.OpenCameras--;
                    renderContextScopes[owner] = context; break;
                }
            if (contextRecovery) contextCameraRecoveries++;
            if (failure != null) { renderScopeError = failure.ToString(); throw failure; }
        }

        private void EndContext(ScriptableRenderContext context, List<Camera> contextCameras)
        {
            int owner = -1;
            var sameContext = PinnedUrpContract.RenderContextsEqual;
            for (int index = renderContextScopes.Count - 1; index >= 0; index--)
                if (sameContext(renderContextScopes[index].Context, context) && ReferenceEquals(renderContextScopes[index].Cameras, contextCameras))
                { owner = index; break; }
            if (owner < 0)
            {
                if (renderCameraScopes.Count != 0)
                    HoldRetainedCameraScopes(new NotSupportedException("An unpaired render-context end cannot certify another context's open camera scopes."));
                return;
            }
            for (int index = renderContextScopes.Count - 1; index > owner; index--)
            {
                if (renderContextScopes[index].OpenCameras != 0)
                {
                    HoldRetainedCameraScopes(new NotSupportedException("A nested context still owns camera scopes; only its exact context end can recover them."));
                    return;
                }
            }
            long epoch = renderContextScopes[owner].Epoch;
            while (renderCameraScopes.Count != 0 && renderCameraScopes[renderCameraScopes.Count - 1].ContextEpoch == epoch)
            {
                // Installed URP's outer ContextRenderingScope finally certifies
                // CPU completion only. EndCamera retains existing fence frontiers.
                try { CloseRenderCameraScope(true); }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                { HoldRetainedCameraScopes(failure); }
            }
            if (renderContextScopes[owner].OpenCameras != 0)
            {
                HoldRetainedCameraScopes(new NotSupportedException("Another context interleaves the owning camera receipts; retain the remaining scopes."));
                return;
            }
            renderContextScopes.RemoveRange(owner, renderContextScopes.Count - owner);
            // A consumer can keep playing without polling cleanup. Finish the
            // isolation request only after the last matching context closes.
            if (renderContextScopes.Count == 0 && renderingCameras == 0)
                foreach (var set in retainedStockCameraSets)
                    set.CompletePendingIsolation();
        }

        private void HoldRetainedCameraScopes(Exception failure, bool allViews = false)
        {
            renderScopeError = failure.ToString();
            RestoreNativeStockParticles();
            foreach (var set in retainedStockCameraSets) set.HoldCameraScopes(failure, allViews);
        }

        private void PruneEmptyRenderContexts()
        {
            // A failed context constructor never opened a camera or Material
            // owner. Keep contexts that already ran a camera for their next camera.
            if (renderCameraScopes.Count != 0) return;
            for (int index = renderContextScopes.Count - 1; index >= 0; index--)
                if (!renderContextScopes[index].HadCamera) renderContextScopes.RemoveAt(index);
        }
    }
}
