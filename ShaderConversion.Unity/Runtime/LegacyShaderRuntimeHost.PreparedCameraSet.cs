using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<PreparedCameraSet> preparedCameraSets = new List<PreparedCameraSet>();

        public sealed partial class Client
        {
            /// <summary>Creates a prepared camera cohort with one source publication and independent mono views.</summary>
            public PreparedCameraSet CreatePreparedCameraSet(Camera primaryCamera)
                => host.Mutate(() =>
                {
                    CheckOpen();
                    if (host.cameras.ContainsKey(primaryCamera))
                        throw new NotSupportedException("A prepared camera set needs its own primary attachment; drain the existing attachment first.");
                    var attachment = host.Attach(this, primaryCamera);
                    var set = new PreparedCameraSet(this, attachment);
                    host.preparedCameraSets.Add(set); return set;
                });
        }

        /// <summary>Shares immutable source ownership across a primary SPI camera and independently owned mono contexts.</summary>
        /// <remarks>Cameras, bundles and source clones remain caller-owned. Unsupported views stay suppressed.
        /// Retain every source until registration disposal and deferred cleanup have completed.</remarks>
        public sealed partial class PreparedCameraSet : IDisposable
        {
            internal sealed class View
            {
                internal Camera Camera;
                internal GameObject SourceRoot;
                internal ScriptableRenderer Renderer;
                internal PreviewMonoShaderRuntime Runtime;
                internal RetainedStockCameraView Trails;
                internal bool Closing;
                internal readonly Dictionary<Registration, PreviewMonoShaderRegistration> Roots = new Dictionary<Registration, PreviewMonoShaderRegistration>();
                internal readonly Dictionary<Registration, string> Errors = new Dictionary<Registration, string>();
                internal bool Includes(Registration head) => ReferenceEquals(SourceRoot, null) || ReferenceEquals(SourceRoot, head.root);
            }
            internal sealed class DormantFrame
            {
                internal int BeforeCull = -1, Completed = -1, Count;
            }
            internal sealed class Root
            {
                internal IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> Roles;
                internal bool Closing;
                internal readonly Dictionary<Camera, DormantFrame> DormantFrames = new Dictionary<Camera, DormantFrame>();
            }
            internal readonly Client client;
            internal readonly CameraAttachment primary;
            internal readonly Dictionary<Camera, View> views = new Dictionary<Camera, View>();
            private readonly Dictionary<Registration, Root> roots = new Dictionary<Registration, Root>();
            private readonly HashSet<PreviewMonoShaderRegistration> retiringHeads = new HashSet<PreviewMonoShaderRegistration>();
            private bool disposed, closing;

            internal PreparedCameraSet(Client client, CameraAttachment primary) { this.client = client; this.primary = primary; }
            /// <summary>Primary camera whose prepared attachment owns the source bindings.</summary>
            public Camera PrimaryCamera => primary.Camera;
            /// <summary>Reserved rendering-layer bit shared by the primary and prepared views.</summary>
            public uint RenderingLayerBit => primary.group.Bit;
            /// <summary>Whether the set has closed its source registrations, views and primary attachment.</summary>
            public bool IsDisposed { get { client.host.CheckThread(); return disposed; } }
            /// <summary>Pumps host cleanup and reports outstanding cleanup for the views or primary attachment.</summary>
            public bool HasPendingCleanup { get { client.host.CheckThread(); client.host.CollectCleanup(); return PendingViews || primary.HasPendingCleanup; } }
            internal bool PendingViews => closing && !disposed || roots.Values.Any(root => root.Closing)
                || retiringHeads.Any(head => !head.IsReleased) || views.Values.Any(view => view.Closing || view.Roots.Values.Any(root => root.CleanupRequested && !root.IsReleased));
            internal IEnumerable<PreviewMonoShaderRuntime> Runtimes => views.Values.Select(view => view.Runtime).Where(runtime => runtime != null);
            internal bool OwnsRuntime(PreviewMonoShaderRuntime runtime)
                => ReferenceEquals(primary.group.CurrentForward, runtime) || views.Values.Any(view => ReferenceEquals(view.Runtime, runtime));
            internal void CollectNativeReservationOwners(HashSet<Renderer> owners, PreviewMonoShaderRuntime scanned)
            {
                // The caller already included its live registrations. Retiring
                // heads can outlive their runtime membership and still own helpers.
                if (!ReferenceEquals(primary.group.CurrentForward, scanned))
                    foreach (var root in roots.Keys) root.currentForwardInner?.CollectNativeReservationOwners(owners);
                foreach (var head in retiringHeads) head.CollectNativeReservationOwners(owners);
                foreach (var view in views.Values)
                    foreach (var child in view.Roots.Values)
                        child.CollectNativeReservationOwners(owners);
            }

            private void CheckOpen()
            { client.CheckOpen(); if (disposed || closing) throw new ObjectDisposedException(nameof(PreparedCameraSet)); }
            internal void CheckMutation() { foreach (var runtime in Runtimes) runtime.CheckMutation(); }

            /// <summary>Publishes the finalized source once and creates fresh materials and buffers for attached mono cameras.</summary>
            public Registration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken cancellationToken = default)
                => RegisterOwnedRoot(root, bundle, authoredForceOff, PreparedInactiveDescendantPolicy.RequireAllRenderers, cancellationToken);

            /// <summary>Owns exact active camera roles and qualifying non-drawing static descendants across attached cameras.</summary>
            /// <remarks>Deferred owners supply no draw or inputs; activation holds the complete root before culling.</remarks>
            public Registration RegisterOwnedRoot(GameObject root, LoadedCurrentUrpForwardBundle bundle,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, PreparedInactiveDescendantPolicy policy,
                CancellationToken cancellationToken = default)
                => client.host.Mutate(() =>
                {
                    CheckOpen(); cancellationToken.ThrowIfCancellationRequested();
                    if (bundle == null) throw new ArgumentNullException(nameof(bundle));
                    var plan = bundle.CreatePreparedCameraSetPlan(root, client.host.nativeResources, out var roles, policy);
                    return RegisterPlan(root, bundle, plan, roles, authoredForceOff, cancellationToken);
                });

            private Registration RegisterPlan(GameObject root, LoadedCurrentUrpForwardBundle bundle, PreparedForwardRootPlan plan,
                IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles,
                IReadOnlyDictionary<Renderer, bool> authoredForceOff, CancellationToken cancellationToken)
            {
                if (plan.CurrentMaterials.Count != 0)
                {
                    client.host.EnsureCurrentCamera(primary.group);
                    primary.group.CurrentForward.PreparedCameraCohort = this;
                }
                var registration = client.host.RegisterPrepared(primary, root, bundle, authoredForceOff, cancellationToken,
                    suppliedPlan: plan, cohort: this);
                roots.Add(registration, new Root { Roles = roles });
                try
                {
                    registration.currentForwardInner?.BindPreparedCameraContext(PrimaryCamera);
                    foreach (var view in views.Values.Where(view => !view.Closing)) AddRoot(view, registration, roles);
                    return registration;
                }
                catch
                {
                    registration.Close(); throw;
                }
            }

            private static void AddRoot(View view, Registration head, IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles)
            {
                if (!view.Includes(head)) return;
                if (head.preparedPlan.PreparedMonoViewHold != null)
                { view.Errors[head] = head.preparedPlan.PreparedMonoViewHold; return; }
                if (roles.Count == 0) return;
                try
                {
                    var child = view.Runtime.RegisterPreparedMonoView(head.currentForwardInner, roles,
                        allocated => view.Roots.Add(head, allocated));
                    child.CompletePreparedMonoAdmission();
                    view.Errors.Remove(head);
                }
                catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                {
                    view.Errors[head] = failure.ToString();
                    if (view.Roots.TryGetValue(head, out var child)) child.Dispose();
                }
            }

            /// <summary>Attaches a caller-owned Base mono camera without registering its sources again.</summary>
            public PreparedCameraSetAttachment Attach(Camera camera) => AttachCore(camera, null);

            /// <summary>Attaches a caller-owned Base mono camera to one exact, already registered source root.</summary>
            /// <remarks>Use this for an authored camera that only consumes the given prefab. Roots outside that owner do not
            /// create auxiliary bindings and keep their existing primary-camera behavior. Keep the returned view until the
            /// camera is retired, and drain cleanup before releasing either the camera or the source.</remarks>
            public PreparedCameraSetAttachment AttachForRoot(Camera camera, GameObject sourceRoot)
            {
                if (!sourceRoot) throw new ArgumentNullException(nameof(sourceRoot));
                return AttachCore(camera, sourceRoot);
            }

            // A root-scoped view must never publish unrelated particle systems.
            // Native trail geometry is shared only by full-set views.
            internal void AttachTrailViews(RetainedStockCameraSet set)
            {
                foreach (var view in views.Values)
                    if (!view.Closing && ReferenceEquals(view.SourceRoot, null))
                        view.Trails = set.AddView(view.Camera, view.Runtime);
            }

            private PreparedCameraSetAttachment AttachCore(Camera camera, GameObject sourceRoot)
                => client.host.Mutate(() =>
                {
                    CheckOpen();
                    if (!camera || camera == PrimaryCamera || views.ContainsKey(camera))
                        throw new ArgumentException("Attach a distinct live camera once.", nameof(camera));
                    if (sourceRoot && !roots.Any(pair => !pair.Value.Closing && ReferenceEquals(pair.Key.root, sourceRoot)))
                        throw new ArgumentException("The scoped view requires a live source root already registered in this camera set.", nameof(sourceRoot));
                    var settings = camera.GetComponent<UniversalAdditionalCameraData>();
                    if (!settings || settings.renderType != CameraRenderType.Base || settings.allowXRRendering
                        || camera.allowDynamicResolution || camera.rect != new Rect(0, 0, 1, 1))
                        throw new NotSupportedException("Prepared extra views require an existing Base mono camera with a full fixed viewport.");
                    var view = new View { Camera = camera, SourceRoot = sourceRoot, Renderer = settings.scriptableRenderer,
                        Runtime = PreviewMonoShaderRuntime.CreateSharedCurrentForward(RenderingLayerBit, client.host.nativeResources) };
                    views.Add(camera, view); view.Runtime.PreparedCameraCohort = this;
                    try
                    {
                        view.Runtime.Attach(camera);
                        foreach (var pair in roots.Where(pair => !pair.Value.Closing)) AddRoot(view, pair.Key, pair.Value.Roles);
                        if (ReferenceEquals(sourceRoot, null) && primary.TrailCompanion is { Closing: false, IsDisposed: false } companion)
                            view.Trails = companion.AddView(camera, view.Runtime);
                        return new PreparedCameraSetAttachment(this, view);
                    }
                    catch
                    {
                        view.Closing = true; CloseView(view); throw;
                    }
                });

            /// <summary>Attempts ordered cleanup and reports whether this camera still has a retiring view.</summary>
            /// <param name="camera">The exact camera previously offered to Attach, including after an unsuccessful attachment.</param>
            /// <returns>True until every child and its runtime release their ownership; do not attach again while true.</returns>
            /// <remarks>Call on the creating thread outside rendering callbacks. This does not retire an open view.</remarks>
            public bool IsCameraCleanupPending(Camera camera)
            {
                client.host.CheckThread();
                client.host.CollectCleanup();
                return views.TryGetValue(camera, out var view) && view.Closing;
            }

            internal bool IsRootDraining(Registration head) => roots.TryGetValue(head, out var root) && root.Closing;
            internal bool RetireViewsFor(Registration head)
            {
                if (!roots.TryGetValue(head, out var root)) return true;
                root.Closing = true; head.currentForwardInner?.BeginPreparedViewDrain();
                bool waiting = false;
                foreach (var view in views.Values)
                {
                    if (view.Roots.TryGetValue(head, out var child))
                    {
                        child.Dispose();
                        if (!child.IsReleased) waiting = true;
                        else { view.Roots.Remove(head); view.Errors.Remove(head); }
                    }
                    else view.Errors.Remove(head);
                }
                if (waiting) return false;
                RetainRetiringHead(head.currentForwardInner);
                roots.Remove(head);
                return true;
            }
            internal void RetainRetiringHead(PreviewMonoShaderRegistration head)
            { if (head != null && !head.IsReleased) retiringHeads.Add(head); }

            internal void QuarantineRoot(Registration head, Exception failure)
            {
                foreach (var view in views.Values)
                    if (view.Roots.TryGetValue(head, out var child)) child.QuarantinePreparedMonoSource(failure);
            }
            internal bool CanExposeOrdinaryFor(Registration head, Camera camera)
            {
                if (disposed || head.preparedFailure != null || !roots.TryGetValue(head, out var root) || root.Closing) return false;
                if (!DormantFrameReady(head, camera)) return false;
                if (camera == PrimaryCamera) return head.CanExposePreparedOrdinary;
                return views.TryGetValue(camera, out var view) && !view.Closing && view.Includes(head) && !view.Errors.ContainsKey(head)
                    && (root.Roles.Count == 0 ? head.CanExposePreparedOrdinary
                        : view.Roots.TryGetValue(head, out var child) && child.HasFreshPreparedCameraFrame);
            }
            internal bool ReadyFor(Registration head, Camera camera)
                => CanExposeOrdinaryFor(head, camera);
            internal string ErrorFor(Registration head, Camera camera)
            {
                if (head.preparedFailure != null) return head.preparedFailure.ToString();
                if (camera == PrimaryCamera) return head.Error;
                if (!views.TryGetValue(camera, out var view) || view.Closing) return "The prepared camera is not attached.";
                if (!view.Includes(head)) return "The prepared camera is scoped to a different source root.";
                if (!roots.TryGetValue(head, out var root) || root.Closing) return "The prepared source root is not attached.";
                if (!DormantFrameReady(head, camera)) return "The prepared camera has no completed current dormant-source validation frame.";
                if (view.Errors.TryGetValue(head, out var failure)) return failure;
                if (root.Roles.Count == 0) return head.Error;
                return view.Roots.TryGetValue(head, out var child) ? child.Error : "The source root has no prepared view.";
            }
            internal int FramesFor(Registration head, Camera camera)
            {
                if (camera == PrimaryCamera) return head.BoundFrameCount;
                if (!views.TryGetValue(camera, out var view) || view.Closing || !view.Includes(head) || view.Errors.ContainsKey(head)
                    || !roots.TryGetValue(head, out var root)) return 0;
                int frames = root.Roles.Count == 0 ? DormantFramesFor(head, camera)
                    : view.Roots.TryGetValue(head, out var child) ? child.BoundFrameCount : 0;
                return ServicesDormant(head) ? Math.Min(frames, DormantFramesFor(head, camera)) : frames;
            }

            internal bool ServicesDormant(Registration head)
                => roots.ContainsKey(head) && head.preparedPlan.DormantStaticDescendants.Count != 0;
            internal bool DormantFrameReady(Registration head, Camera camera)
                => !ServicesDormant(head) || camera && camera.isActiveAndEnabled && roots.TryGetValue(head, out var root)
                    && root.DormantFrames.TryGetValue(camera, out var frame) && frame.Count > 0
                    && frame.Completed >= Time.frameCount - 1 && frame.Completed <= Time.frameCount;
            internal int DormantFramesFor(Registration head, Camera camera)
                => roots.TryGetValue(head, out var root) && root.DormantFrames.TryGetValue(camera, out var frame) ? frame.Count : 0;

            internal void RecordDormantBeforeCull(Registration head, Camera camera)
            {
                if (!roots.TryGetValue(head, out var root) || root.Closing || head.preparedFailure != null
                    || head.preparedPlan.DormantStaticDescendants.Count == 0) return;
                View view = null;
                if (camera != PrimaryCamera && (!views.TryGetValue(camera, out view) || view.Closing || !view.Includes(head))) return;
                var settings = camera ? camera.GetComponent<UniversalAdditionalCameraData>() : null;
                if (!camera || !camera.isActiveAndEnabled || camera.allowDynamicResolution || camera.rect != new Rect(0, 0, 1, 1)
                    || settings && settings.renderType != CameraRenderType.Base
                    || !ReferenceEquals(RendererFor(camera), view == null ? primary.group.Renderer : view.Renderer)
                    || view != null && (!settings || settings.allowXRRendering || camera.stereoEnabled))
                    throw new NotSupportedException("Dormant prepared source validation lost its exact attached active Base camera/renderer scope.");
                if (!root.DormantFrames.TryGetValue(camera, out var frame))
                { frame = new DormantFrame(); root.DormantFrames.Add(camera, frame); }
                frame.BeforeCull = Time.frameCount;
            }

            internal void EndDormantCamera(Camera camera)
            {
                foreach (var pair in roots)
                {
                    var head = pair.Key; var root = pair.Value;
                    if (root.Closing || head.preparedFailure != null || !root.DormantFrames.TryGetValue(camera, out var frame)
                        || frame.BeforeCull != Time.frameCount || frame.Completed == Time.frameCount) continue;
                    try
                    {
                        head.ValidatePreparedDormantFrame();
                        frame.Completed = Time.frameCount; frame.Count++;
                    }
                    catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
                    { head.QuarantinePrepared(failure); }
                }
            }

            internal void CloseView(View view)
            {
                view.Closing = true;
                view.Trails?.Close();
                foreach (var root in roots.Values) root.DormantFrames.Remove(view.Camera);
                foreach (var child in view.Roots.Values) child.Dispose();
                view.Runtime.Dispose();
                if ((view.Trails == null || view.Trails.Released) && view.Roots.Values.All(child => child.IsReleased) && !view.Runtime.HasOutstandingOwnership)
                    views.Remove(view.Camera);
            }
            internal void PumpCleanup()
            {
                retiringHeads.RemoveWhere(head => head.IsReleased);
                foreach (var view in views.Values.ToArray())
                {
                    if (!view.Runtime.OutsideRenderScopes) continue;
                    view.Runtime.PumpCleanup();
                    if (view.Closing) CloseView(view);
                }
            }
            internal void Close()
            {
                if (disposed) return;
                closing = true;
                foreach (var root in roots.Keys.ToArray()) root.Close();
                if (roots.Count != 0) return;
                foreach (var view in views.Values.ToArray()) CloseView(view);
                if (views.Count != 0) return;
                primary.Close();
                if (!primary.IsDisposed) return;
                disposed = true;
            }
            /// <summary>Requests close of every source and view; retry until IsDisposed is true.</summary>
            public void Dispose() { if (!disposed) client.host.Mutate(() => { Close(); return true; }); }
            /// <summary>Returns a snapshot of the prepared source roots, primary runtime and attached view diagnostics.</summary>
            public IReadOnlyDictionary<string, object> GetDiagnostics()
            {
                client.host.CheckThread();
                return new Dictionary<string, object> {
                    ["PrimaryCameraId"] = PrimaryCamera ? PrimaryCamera.GetInstanceID() : 0,
                    ["RenderingLayerBit"] = RenderingLayerBit, ["Disposed"] = disposed, ["Closing"] = closing, ["RootCount"] = roots.Count,
                    ["PrimaryRuntime"] = primary.group.CurrentForward?.GetDiagnostics(),
                    ["DormantSources"] = roots.Select(pair => new Dictionary<string, object> {
                        ["RootId"] = pair.Key.root ? pair.Key.root.GetInstanceID() : 0,
                        ["ActiveCameraRoleCount"] = pair.Value.Roles.Count,
                        ["PrimaryCameraMaterialCount"] = pair.Key.preparedPlan.CurrentMaterials.Count,
                        ["MonoViewHold"] = pair.Key.preparedPlan.PreparedMonoViewHold,
                        ["DeferredRendererCount"] = pair.Key.preparedPlan.DormantStaticDescendants.Count,
                        ["CameraFrames"] = pair.Value.DormantFrames.Select(frame => new Dictionary<string, object> {
                            ["CameraId"] = frame.Key ? frame.Key.GetInstanceID() : 0, ["BeforeCullFrame"] = frame.Value.BeforeCull,
                            ["CompletedFrame"] = frame.Value.Completed, ["CompletedCount"] = frame.Value.Count }).ToArray(),
                        ["DeferredDrawOrInputsSupplied"] = false }).ToArray(),
                    ["Views"] = views.Values.Select(view => new Dictionary<string, object> {
                        ["CameraId"] = view.Camera ? view.Camera.GetInstanceID() : 0, ["Closing"] = view.Closing,
                        ["SourceRootId"] = view.SourceRoot ? view.SourceRoot.GetInstanceID() : 0,
                        ["Errors"] = view.Errors.Values.ToArray(), ["Runtime"] = view.Runtime.GetDiagnostics() }).ToArray()
                };
            }
        }

        /// <summary>Owns one extra prepared view; disposing it never retires the shared source root.</summary>
        public sealed class PreparedCameraSetAttachment : IDisposable
        {
            private readonly PreparedCameraSet set;
            private readonly PreparedCameraSet.View view;
            internal PreparedCameraSetAttachment(PreparedCameraSet set, PreparedCameraSet.View view) { this.set = set; this.view = view; }
            /// <summary>Camera borrowed by this prepared view.</summary>
            public Camera Camera => view.Camera;
            /// <summary>Whether the view is closing, its camera was destroyed, or its URP renderer changed.</summary>
            public bool RequiresReattachment => view.Closing || !view.Camera
                || view.Camera.GetComponent<UniversalAdditionalCameraData>()?.scriptableRenderer != view.Renderer;
            /// <summary>Pumps cleanup and reports whether the view or its retained trail attachment still owns retiring objects.</summary>
            public bool HasPendingCleanup { get { set.client.host.CollectCleanup(); return view.Runtime.HasOutstandingOwnership || view.Trails is { Closing: true, Released: false }; } }
            /// <summary>Closes this prepared view. Source registrations stay owned by the camera set.</summary>
            public void Dispose() => set.client.host.Mutate(() => { set.CloseView(view); return true; });
        }

        public sealed partial class Registration
        {
            internal PreparedCameraSet preparedCohort;
            /// <summary>Reports the fresh completed publication for one admitted view, including at its next cull; rendering scopes still forbid mutation.</summary>
            public bool IsReadyFor(Camera camera) => preparedCohort == null
                ? camera == attachment.group.Camera && IsReady : preparedCohort.ReadyFor(this, camera);
            /// <summary>Returns the current registration error for the prepared view, or the registration's single-camera error outside a cohort.</summary>
            public string ErrorFor(Camera camera) => preparedCohort == null ? Error : preparedCohort.ErrorFor(this, camera);
            /// <summary>Counts completed binding frames for the specified view. A different camera returns zero for a single-camera registration.</summary>
            public int BoundFrameCountFor(Camera camera) => preparedCohort == null
                ? camera == attachment.group.Camera ? BoundFrameCount : 0 : preparedCohort.FramesFor(this, camera);
        }
    }
}
