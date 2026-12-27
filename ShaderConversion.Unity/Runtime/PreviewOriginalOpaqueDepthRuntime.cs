using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly List<PreviewOriginalOpaqueDepthRegistration> opaqueDepthProducers = new List<PreviewOriginalOpaqueDepthRegistration>();
        private readonly List<PreviewOriginalOpaqueDepthRegistration> retiredOpaqueDepth = new List<PreviewOriginalOpaqueDepthRegistration>();
        internal bool HasOriginalOpaqueDepth => OriginalOpaqueDepthDraw != null;
        // Registration admits at most one producer for this camera.
        internal PreviewOriginalOpaqueDepthRegistration OriginalOpaqueDepthDraw
        {
            get
            {
                if (opaqueDepthProducers.Count == 0) return null;
                var draw = opaqueDepthProducers[0];
                return draw.IsSuspended ? null : draw;
            }
        }

        /// <summary>Registers one exact original-VS opaque depth producer for the attached paired camera.</summary>
        /// <param name="plan">Receipt-bound complete-consumer private Shader plan; no alternate tuple is selected.</param>
        /// <param name="lease">Exact still-loaded controlled lease created for that plan.</param>
        /// <param name="rendererPathId">Original local MeshRenderer ID in the plan's owning Shader/Material member.</param>
        /// <param name="materialSlot">Original Material slot and triangle submesh index.</param>
        /// <returns>An owned registration; dispose and pump this runtime until IsReleased, then release the content lease.</returns>
        /// <remarks>Requires the explicit diagnostic-input runtime and its existing live camera attachment. Native source and private
        /// getters, active pass mapping, complete typed inputs and effective opaque state are validated before GPU allocation.
        /// Per-frame submission additionally requires a genuine current directional Light, the installed URP collector and its
        /// real camera-depth input. Only the owned Material selects the exact receipt keywords. Source Materials, renderer settings
        /// and global keywords are unchanged. An early content Release closes getters and defers unloading until private users retire.
        /// On failure this runtime retains partial resources for PumpCleanup. Native execution/admission remains unqualified.</remarks>
        /// <exception cref="ArgumentNullException">A plan or lease is absent.</exception>
        /// <exception cref="InvalidOperationException">Wrong thread, rendering scope, attachment, lease or existing producer.</exception>
        /// <exception cref="NotSupportedException">An original input, native owner or current pipeline prerequisite is unsupported.</exception>
        public PreviewOriginalOpaqueDepthRegistration RegisterOriginalOpaqueDepth(OriginalOpaqueDepthPreviewPlan plan,
            OriginalContentLease lease, long rendererPathId, int materialSlot = 0)
            => RegisterOriginalOpaqueDepthCore(plan, lease, rendererPathId, materialSlot, false, default, Quaternion.identity);

        /// <summary>Owns one complete original static preview instance for explicit manual camera-depth submission.</summary>
        /// <param name="plan">Exact complete-consumer original-VS private Shader plan.</param>
        /// <param name="lease">Still-loaded controlled lease for that exact plan.</param>
        /// <param name="rendererPathId">Original MeshRenderer ID; its complete serialized root is instantiated by this registration.</param>
        /// <param name="position">World position, in metres, of an owned placement parent; authored local transforms are preserved.</param>
        /// <param name="rotation">Finite nonzero world rotation of that placement parent.</param>
        /// <param name="materialSlot">Original Material slot and matching triangle submesh.</param>
        /// <returns>Registration owning the full instance, private inputs and exact source-lease borrower.</returns>
        /// <remarks>The complete root must contain only Transform, MeshFilter and MeshRenderer components. No slot or component is dropped.
        /// Every clone renderer is explicitly forceRenderingOff and ShadowCastingMode.Off before its private parent is activated;
        /// these transparent private overrides suppress automatic roles and do not claim authored clone casting/force-off parity.
        /// Source assets and shared original Mesh/Materials remain unchanged. Dispose and PumpCleanup until IsReleased before releasing
        /// ownership. The usual genuine camera/collector/light and selected typed-input prerequisites still apply to manual submission.</remarks>
        /// <exception cref="InvalidOperationException">Thread, rendering scope, attachment, lease or ownership is invalid.</exception>
        /// <exception cref="NotSupportedException">The complete root or an original/native input is unsupported.</exception>
        /// <exception cref="ArgumentException">Placement or required arguments are invalid.</exception>
        public PreviewOriginalOpaqueDepthRegistration RegisterOriginalOpaqueDepthPreview(OriginalOpaqueDepthPreviewPlan plan,
            OriginalContentLease lease, long rendererPathId, Vector3 position, Quaternion rotation, int materialSlot = 0)
            => RegisterOriginalOpaqueDepthCore(plan, lease, rendererPathId, materialSlot, true, position, rotation);

        private PreviewOriginalOpaqueDepthRegistration RegisterOriginalOpaqueDepthCore(OriginalOpaqueDepthPreviewPlan plan,
            OriginalContentLease lease, long rendererPathId, int materialSlot, bool ownPreview, Vector3 position, Quaternion rotation)
        {
            CheckMutation();
            if (disposeRequested) throw new ObjectDisposedException(nameof(PreviewMonoShaderRuntime));
            if (plan == null || lease == null) throw new ArgumentNullException();
            if (!diagnosticNativeInputs || !feature || !camera || !camera.isActiveAndEnabled || opaqueDepthProducers.Count != 0)
                throw new InvalidOperationException("One original depth producer requires the explicit diagnostic runtime and its live attached camera.");
            CompatibilityRuntime.ValidateEnvironment(); PinnedUrpContract.ValidateRenderer(renderer, false, true);
            if (!ReferenceEquals(PinnedUrpContract.FeatureList.GetValue(renderer), features) || !features.Contains(feature))
                throw new InvalidOperationException("Original depth requires its exact still-installed controlled camera feature.");
            plan.RequireLiveLease(lease);
            var registration = new PreviewOriginalOpaqueDepthRegistration(this, plan, lease, rendererPathId, materialSlot, ownPreview, position, rotation);
            // Acquired ownership precedes native getters, Materials and GPU buffers.
            opaqueDepthProducers.Add(registration);
            try { registration.Initialize(); generation++; lastFrame = -1; return registration; }
            catch
            {
                opaqueDepthProducers.Remove(registration); retiredOpaqueDepth.Add(registration);
                registration.Retire(); generation++; lastFrame = -1; throw;
            }
        }

        internal void SetOriginalOpaqueDepthPreviewPose(PreviewOriginalOpaqueDepthRegistration registration, Vector3 position, Quaternion rotation)
        {
            CheckMutation();
            if (disposeRequested || !opaqueDepthProducers.Contains(registration))
                throw new InvalidOperationException("Original depth preview placement requires its live owned registration.");
            registration.SetPose(position, rotation); generation++; lastFrame = -1;
        }

        internal void UnregisterOriginalOpaqueDepth(PreviewOriginalOpaqueDepthRegistration registration)
        {
            CheckMutation();
            if (!opaqueDepthProducers.Remove(registration)) return;
            retiredOpaqueDepth.Add(registration); registration.Retire(); generation++; lastFrame = -1;
        }
        private void CleanupOriginalOpaqueDepth()
        {
            if (opaqueDepthProducers.Count == 0 && retiredOpaqueDepth.Count == 0) return;
            using var lease = UnityEngine.Pool.ListPool<PreviewOriginalOpaqueDepthRegistration>.Get(out var snapshot);
            foreach (var depth in opaqueDepthProducers)
                if (depth.MustRetireOwnedPreview) snapshot.Add(depth);
            foreach (var depth in snapshot) UnregisterOriginalOpaqueDepth(depth);
            snapshot.Clear();
            snapshot.AddRange(retiredOpaqueDepth);
            foreach (var depth in snapshot) if (depth.TryRelease()) retiredOpaqueDepth.Remove(depth);
        }
    }

    /// <summary>Owned private Material/banks for one exact original depth draw; original objects remain borrowed.</summary>
    /// <remarks>Use the creating Unity thread. Dispose outside render callbacks, then keep pumping both the runtime and content
    /// loader until their ownership drains. This receipt records queued work, not selected native executable or observed depth pixels.</remarks>
    public sealed class PreviewOriginalOpaqueDepthRegistration : IDisposable
    {
        private readonly PreviewMonoShaderRuntime runtime;
        private readonly OriginalOpaqueDepthPreviewPlan plan;
        private readonly OriginalContentLease lease;
        private readonly long rendererId;
        private readonly int slot;
        private readonly bool ownPreview;
        private readonly Vector3 initialPosition;
        private readonly Quaternion initialRotation;
        private PreviewOriginalOpaqueDepthPreview preview;
        private IDisposable borrower;
        private PreviewOriginalOpaqueDepthGpuInputs gpu;
        private bool retired, released, suspended;
        private string failure;
        internal PreviewOriginalOpaqueDepthOwner Source { get; private set; }
        internal PreviewOriginalOpaqueDepthGpuInputs Inputs => gpu;
        internal bool IsSuspended => suspended || retired;
        internal bool MustRetireOwnedPreview => ownPreview && (suspended || !lease.IsLoaded);
        internal bool IsCurrent => !IsSuspended && gpu != null && gpu.LastSubmittedFrame >= UnityEngine.Time.frameCount - 1;
        /// <summary>True only after private Materials, queued-frame resource retention and the source-lease borrow have drained.</summary>
        public bool IsReleased { get { runtime.CheckAccess(); return released; } }
        internal PreviewOriginalOpaqueDepthRegistration(PreviewMonoShaderRuntime runtime, OriginalOpaqueDepthPreviewPlan plan,
            OriginalContentLease lease, long rendererId, int slot, bool ownPreview, Vector3 position, Quaternion rotation)
        {
            this.runtime = runtime; this.plan = plan; this.lease = lease; this.rendererId = rendererId; this.slot = slot;
            this.ownPreview = ownPreview; initialPosition = position; initialRotation = rotation;
        }

        internal void Initialize()
        {
            borrower = lease.BorrowOpaqueDepthObjects(plan);
            Source = plan.BindOwner(lease, rendererId, slot, ownPreview);
            if (ownPreview)
            {
                preview = Source.CreatePreview();
                preview.Initialize(initialPosition, initialRotation); Source.BindPreview(preview);
            }
            gpu = new PreviewOriginalOpaqueDepthGpuInputs(Source);
            gpu.Initialize(); preview?.Activate();
        }
        internal void ValidateSource()
        {
            if (retired || released) throw new ObjectDisposedException(nameof(PreviewOriginalOpaqueDepthRegistration));
            plan.RequireLiveLease(lease); Source.Validate();
        }
        /// <summary>Borrowed owned-instance root for inspection only; do not destroy, reparent or mutate it.</summary>
        /// <remarks>Null for the borrowed-source route and after retirement. Move the private placement with SetPreviewPose.</remarks>
        public GameObject PreviewRoot { get { runtime.CheckAccess(); return retired ? null : preview?.Root; } }
        /// <summary>Changes only the owned placement parent's world pose, outside rendering callbacks on the creating thread.</summary>
        /// <param name="position">Finite world position in metres.</param>
        /// <param name="rotation">Finite nonzero world rotation.</param>
        /// <exception cref="InvalidOperationException">No live owned-preview registration exists.</exception>
        /// <exception cref="ArgumentException">The requested pose is invalid.</exception>
        public void SetPreviewPose(Vector3 position, Quaternion rotation) => runtime.SetOriginalOpaqueDepthPreviewPose(this, position, rotation);
        internal void SetPose(Vector3 position, Quaternion rotation)
        {
            if (preview == null || retired || released) throw new InvalidOperationException("This registration owns no live original preview instance.");
            ValidateSource(); preview.SetPose(position, rotation); preview.Validate();
        }
        internal void BeforeCameraCull()
        {
            if (!ownPreview) return;
            try { ValidateSource(); }
            catch { preview?.Close(); throw; }
        }
        internal void Suspend(string reason) { suspended = true; failure = reason; preview?.Close(); }
        internal void Retire()
        {
            if (retired) return;
            retired = true; suspended = true; gpu?.Retire(); preview?.Retire();
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || gpu != null && !gpu.TryRelease() || preview != null && !preview.TryRelease()) return false;
            Source?.Dispose(); borrower?.Dispose(); borrower = null; released = true; return true;
        }
        /// <summary>Detached current owner/queue evidence; all native execution and admission qualifications remain false.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            runtime.CheckAccess();
            return new Dictionary<string, object> {
                ["SourceMemberId"] = plan.ShaderMemberId, ["SourceShaderPathId"] = plan.SourceShaderPathId,
                ["SourceMaterialPathId"] = plan.SourceMaterialPathId, ["PrivateShaderPathId"] = plan.PrivateShaderPathId,
                ["ConsumerSha256"] = plan.ConsumerSha256, ["PrivateShaderSha256"] = plan.PrivateShaderSha256,
                ["SourceAssociationSha256"] = plan.SourceAssociationSha256, ["RendererPathId"] = rendererId, ["MaterialSlot"] = slot,
                ["ContentLeaseBorrowers"] = lease.OpaqueDepthBorrowerCount, ["Suspended"] = suspended, ["Failure"] = failure,
                ["Inputs"] = gpu?.Diagnostics(), ["OwnedPreview"] = preview?.Diagnostics(), ["Released"] = released,
                ["NativeSelectedExecutableVerified"] = false, ["ObservedDepthPixelsVerified"] = false,
                ["LegacyScreenAttenuationProvided"] = false, ["RuntimeAdmissionAllowed"] = false
            };
        }
        /// <summary>Requests private retirement. The owning runtime and loader must continue pumping.</summary>
        public void Dispose() { if (!retired) runtime.UnregisterOriginalOpaqueDepth(this); }
    }
}
