using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Lifecycle of an explicitly declared engine-owned generated mesh.</summary>
    public enum RetainedStockMeshProducerState
    {
        /// <summary>The renderer has an owner but no initialization has begun.</summary>
        AwaitingInitialization,
        /// <summary>The caller is initializing or replacing the mesh on the registered filter.</summary>
        Initializing,
        /// <summary>The mesh is assigned and still needs a nonempty indexed update.</summary>
        AwaitingUpdate,
        /// <summary>The caller is writing to the current mesh outside camera submission.</summary>
        Updating,
        /// <summary>The latest update published vertex counts, layout and local bounds.</summary>
        Populated,
        /// <summary>An aborted write requires a fresh initialization before further updates.</summary>
        Faulted,
        /// <summary>The producer released its claim on the renderer.</summary>
        Disposed
    }

    /// <summary>Declares one caller-owned MeshRenderer's genuine initialization and mesh-update boundaries.</summary>
    /// <remarks>This owner never creates, reads back, bakes, replaces or destroys a source mesh. The caller writes its original
    /// streams only between BeginUpdate and CompleteUpdate and never during an active camera scope. The producer declares
    /// that normal updates retain its captured topology/stream formats; layout changes require drained BeginInitialization.
    /// Keep this receipt, source renderer, mesh, materials and bundle alive until every registration and pending cleanup drains.</remarks>
    public sealed class RetainedStockMeshProducer : IDisposable
    {
        private static readonly Dictionary<MeshRenderer, RetainedStockMeshProducer> Owners = new Dictionary<MeshRenderer, RetainedStockMeshProducer>();
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly MeshFilter filter;
        private Mesh mesh;
        private Layout layout;
        private int generation, revision, users, cameraScopes, publishedVertices;
        private Bounds publishedBounds;
        private RetainedStockMeshProducerState state;
        /// <summary>The scene renderer reserved by this producer.</summary>
        public MeshRenderer Renderer { get; }
        /// <summary>The mesh last supplied to <see cref="CompleteInitialization"/>, or null before the first completion or after disposal.</summary>
        public Mesh SourceMesh { get { CheckThread(); return mesh; } }
        /// <summary>Increments at each initialization boundary, invalidating earlier layout assumptions.</summary>
        public int Generation { get { CheckThread(); return generation; } }
        /// <summary>Change counter for initialization, completed writes and aborts. Camera scopes require it to stay fixed.</summary>
        public int Revision { get { CheckThread(); return revision; } }
        /// <summary>Number of outstanding registration leases that prevent mesh replacement or disposal.</summary>
        public int ActiveRegistrationCount { get { CheckThread(); return users; } }
        /// <summary>Current phase of the caller's mesh production cycle.</summary>
        public RetainedStockMeshProducerState State { get { CheckThread(); return state; } }
        /// <summary>True in the populated phase. Drawing also requires the recorded mesh and bounds to remain current.</summary>
        public bool IsReady { get { CheckThread(); return state == RetainedStockMeshProducerState.Populated; } }
        /// <summary>Vertex formats, streams, strides, index format and topologies captured on the first populated update of this generation, or null without a layout.</summary>
        public string LayoutSignature { get { CheckThread(); return layout?.Signature; } }

        /// <summary>Reserves one live scene renderer with a MeshFilter on the calling Unity thread.</summary>
        /// <exception cref="InvalidOperationException">Another producer already owns this renderer.</exception>
        public RetainedStockMeshProducer(MeshRenderer renderer)
        {
            if (!renderer || !renderer.gameObject.scene.IsValid()) throw new ArgumentException("Declare an actual owned scene MeshRenderer.", nameof(renderer));
            Renderer = renderer; filter = renderer.GetComponent<MeshFilter>();
            if (!filter) throw new ArgumentException("A generated MeshRenderer needs its actual MeshFilter.", nameof(renderer));
            if (Owners.ContainsKey(renderer)) throw new InvalidOperationException("This source renderer already has a generated-mesh authority.");
            Owners.Add(renderer, this);
        }

        /// <summary>Starts a new mesh generation after prior registrations and camera scopes have drained.</summary>
        public void BeginInitialization()
        {
            CheckOpen();
            if (users != 0 || cameraScopes != 0 || state == RetainedStockMeshProducerState.Initializing || state == RetainedStockMeshProducerState.Updating)
                throw new InvalidOperationException("Drain every generated-mesh registration and camera scope before actual initialization or mesh replacement.");
            RequireOwner(); generation++; revision++; layout = null; publishedVertices = 0;
            state = RetainedStockMeshProducerState.Initializing;
        }
        /// <summary>Records the exact mesh assigned by the caller to the filter. A populated update must follow.</summary>
        public void CompleteInitialization(Mesh actualMesh)
        {
            CheckOpen(); RequireOwner();
            if (state != RetainedStockMeshProducerState.Initializing || !actualMesh || filter.sharedMesh != actualMesh)
                throw new NotSupportedException("The actual producer initialization did not publish its exact source MeshFilter mesh.");
            mesh = actualMesh; revision++; state = RetainedStockMeshProducerState.AwaitingUpdate;
        }
        /// <summary>Opens a write to the initialized mesh once all camera scopes have closed.</summary>
        public void BeginUpdate()
        {
            CheckOpen(); RequireOwner();
            if (cameraScopes != 0 || state != RetainedStockMeshProducerState.AwaitingUpdate && state != RetainedStockMeshProducerState.Populated
                || !mesh || filter.sharedMesh != mesh)
                throw new InvalidOperationException("A genuine same-mesh update requires its initialized owner outside camera culling/submission scopes.");
            state = RetainedStockMeshProducerState.Updating;
        }
        /// <summary>Publishes the mesh counts and bounds. Empty geometry returns to <see cref="RetainedStockMeshProducerState.AwaitingUpdate"/>.</summary>
        public void CompleteUpdate()
        {
            CheckOpen(); RequireOwner();
            if (state != RetainedStockMeshProducerState.Updating || !mesh || filter.sharedMesh != mesh)
                throw new NotSupportedException("A generated update changed its mesh outside the drained initialization boundary.");
            bool indexed = false;
            for (int index = 0; index < mesh.subMeshCount; index++) if (mesh.GetIndexCount(index) != 0) { indexed = true; break; }
            if (mesh.vertexCount <= 0 || mesh.subMeshCount <= 0 || !indexed)
            { revision++; state = RetainedStockMeshProducerState.AwaitingUpdate; return; }
            if (layout == null) layout = new Layout(mesh); else layout.ValidateCounts(mesh);
            publishedVertices = mesh.vertexCount; publishedBounds = Renderer.localBounds;
            revision++; state = RetainedStockMeshProducerState.Populated;
        }
        /// <summary>Holds incomplete or failed producer writes without inferring successful geometry.</summary>
        public void AbortUpdate() { CheckOpen(); revision++; state = RetainedStockMeshProducerState.Faulted; }

        internal void RequireReady(MeshRenderer renderer)
        {
            CheckOpen(); RequireOwner();
            if (renderer != Renderer || !IsReady || !mesh || filter.sharedMesh != mesh || layout == null || mesh.vertexCount != publishedVertices
                || !Renderer.localBounds.Equals(publishedBounds))
                throw new NotSupportedException("The explicit generated-mesh producer has no current real populated update, matching source mesh and published bounds.");
            layout.ValidateCounts(mesh);
        }
        internal RegistrationLease Retain(MeshRenderer renderer)
        { RequireReady(renderer); users++; return new RegistrationLease(this, generation, mesh); }
        private void RequireOwner()
        {
            if (!Renderer || !filter
                || !Owners.TryGetValue(Renderer, out var owner) || !ReferenceEquals(owner, this))
                throw new NotSupportedException("The explicit generated-mesh producer lost its exact live renderer/filter authority.");
        }
        private void CheckThread()
        { if (Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Use generated-mesh authority on its creating Unity thread."); }
        private void CheckOpen()
        { CheckThread(); if (state == RetainedStockMeshProducerState.Disposed) throw new ObjectDisposedException(nameof(RetainedStockMeshProducer)); }
        /// <summary>Releases the renderer reservation after all users drain. The caller retains the mesh and renderer.</summary>
        public void Dispose()
        {
            CheckThread(); if (state == RetainedStockMeshProducerState.Disposed) return;
            if (users != 0 || cameraScopes != 0) throw new InvalidOperationException("Keep generated-mesh authority alive through registration and GPU-fenced cleanup.");
            Owners.Remove(Renderer); mesh = null; layout = null; state = RetainedStockMeshProducerState.Disposed;
        }

        internal sealed class RegistrationLease : IDisposable
        {
            private readonly RetainedStockMeshProducer owner;
            private readonly int generation;
            internal readonly Mesh Mesh;
            private bool disposed;
            internal RegistrationLease(RetainedStockMeshProducer owner, int generation, Mesh mesh) { this.owner = owner; this.generation = generation; Mesh = mesh; }
            internal void Validate()
            {
                if (disposed || generation != owner.generation || Mesh != owner.mesh) throw new NotSupportedException("A generated-mesh registration lost its exact initialized generation.");
                owner.RequireReady(owner.Renderer);
            }
            internal CameraScope CreateCameraScope(Camera camera) => new CameraScope(this, owner, camera);
            public void Dispose()
            { owner.CheckThread(); if (disposed) return; if (owner.cameraScopes != 0) throw new InvalidOperationException("Close actual generated-mesh camera scopes before release."); owner.users--; disposed = true; }
        }
        internal sealed class CameraScope
        {
            private readonly RegistrationLease registration;
            private readonly RetainedStockMeshProducer owner;
            private readonly Camera camera;
            private int frame = -1, revision;
            internal Bounds Bounds { get; private set; }
            internal Bounds WorldBounds { get; private set; }
            internal bool IsOpen { get; private set; }
            internal CameraScope(RegistrationLease registration, RetainedStockMeshProducer owner, Camera camera)
            { this.registration = registration; this.owner = owner; this.camera = camera; }
            internal void Begin()
            {
                if (IsOpen) throw new InvalidOperationException("The generated-mesh camera scope is already open.");
                registration.Validate(); owner.cameraScopes++; IsOpen = true; frame = Time.frameCount; revision = owner.revision;
                Bounds = owner.publishedBounds; WorldBounds = owner.Renderer.bounds;
            }
            internal void Validate(Camera actual)
            {
                if (!IsOpen || actual != camera || frame != Time.frameCount || revision != owner.revision || !owner.Renderer.bounds.Equals(WorldBounds))
                    throw new NotSupportedException("Generated geometry has no matching actual camera/frame/update receipt.");
                registration.Validate();
            }
            internal void Close() { if (!IsOpen) return; owner.cameraScopes--; IsOpen = false; }
        }
        private sealed class Layout
        {
            private readonly VertexAttributeDescriptor[] attributes;
            private readonly int[] strides, offsets;
            private readonly MeshTopology[] topologies;
            private readonly IndexFormat indices;
            internal readonly string Signature;
            internal Layout(Mesh mesh)
            {
                attributes = mesh.GetVertexAttributes(); strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
                offsets = attributes.Select(attribute => mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
                topologies = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTopology).ToArray(); indices = mesh.indexFormat;
                Signature = string.Join(";", attributes.Select((attribute, index) => attribute.attribute + ":" + attribute.format + ":" + attribute.dimension + ":" + attribute.stream + ":" + offsets[index]))
                    + "|strides=" + string.Join(",", strides) + "|indices=" + indices + "|topologies=" + string.Join(",", topologies);
                ValidateCounts(mesh);
            }
            internal void ValidateCounts(Mesh mesh)
            {
                // The declared producer owns format/UV/color writes. Normal updates may vary data/counts,
                // never this initialized layout. Do not enumerate/rebuild its stream inventory per frame.
                if (!mesh || mesh.lodCount > 1 || mesh.vertexAttributeCount != attributes.Length || mesh.vertexBufferCount != strides.Length
                    || mesh.subMeshCount != topologies.Length || mesh.indexFormat != indices)
                    throw new NotSupportedException("A generated source changed its initialized stream/index layout outside the drained initialization boundary.");
            }
        }
    }
}
