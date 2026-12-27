using System;
using System.Collections.Generic;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>One mesh and its complete prepared pass family, in authored order.</summary>
    public readonly struct LegacyOffscreenDraw
    {
        internal readonly PreparedLegacyGraphicsPasses Family;
        internal readonly OriginalContentLease Lease;
        internal readonly Mesh Mesh;
        internal readonly Transform Pose;
        internal readonly Material Material;
        internal readonly int Submesh;
        internal readonly int InstanceCapacity;
        internal readonly bool UsesLiveRenderer;
        internal readonly int? LiveSortQueue;

        /// <summary>Supplies the original mesh, source material, and optional live transform for a prepared draw.</summary>
        /// <remarks>A null transform uses the identity matrix. A live transform follows its owner's active hierarchy.
        /// A null material uses the prepared shader defaults. Use only the selector and inputs already proved for this family.</remarks>
        public LegacyOffscreenDraw(PreparedLegacyGraphicsPasses family, OriginalContentLease lease, Mesh mesh,
            int submesh, Transform pose, Material sourceMaterial)
            : this(family, lease, mesh, submesh, pose, sourceMaterial, 0) { }

        /// <summary>Prepares one shared mesh slot for a bounded number of changing prefab instances.</summary>
        /// <remarks>Instances start empty. Bind their mesh transforms using the offscreen registration.
        /// All instances share the prepared passes, mesh and source material properties.</remarks>
        public LegacyOffscreenDraw(PreparedLegacyGraphicsPasses family, OriginalContentLease lease, Mesh mesh,
            int submesh, Material sourceMaterial, int instanceCapacity)
            : this(family, lease, mesh, submesh, null, sourceMaterial, instanceCapacity)
        {
            if (instanceCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(instanceCapacity));
        }

        private LegacyOffscreenDraw(PreparedLegacyGraphicsPasses family, OriginalContentLease lease, Mesh mesh,
            int submesh, Transform pose, Material sourceMaterial, int instanceCapacity, bool usesLiveRenderer = false,
            int? liveSortQueue = null)
        {
            Family = family; Lease = lease; Mesh = mesh; Submesh = submesh; Pose = pose; Material = sourceMaterial;
            InstanceCapacity = instanceCapacity; UsesLiveRenderer = usesLiveRenderer; LiveSortQueue = liveSortQueue;
        }

        internal static LegacyOffscreenDraw ForPreparedRenderers(PreparedLegacyGraphicsPasses family,
            OriginalContentLease lease, Mesh mesh, int submesh, Material sourceMaterial, int instanceCapacity, int? liveSortQueue)
            => new LegacyOffscreenDraw(family, lease, mesh, submesh, null, sourceMaterial, instanceCapacity, true, liveSortQueue);
    }

    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<LegacyOffscreenRegistration> offscreenGraphics = new List<LegacyOffscreenRegistration>();

        private void PumpOffscreenCleanup()
        {
            for (int index = offscreenGraphics.Count - 1; index >= 0; index--)
                if (offscreenGraphics[index].PumpCleanup()) offscreenGraphics.RemoveAt(index);
        }

        private bool OffscreenCleanupPending(Client client)
        {
            foreach (var route in offscreenGraphics)
                if (route.Closing && (client == null || ReferenceEquals(route.Owner, client))) return true;
            return false;
        }

        private void CloseOffscreenGraphics(Client client)
        {
            foreach (var route in offscreenGraphics)
                if (ReferenceEquals(route.Owner, client)) route.Close();
        }

        public sealed partial class Client
        {
            internal void CheckOffscreenMutation()
            {
                host.CheckThread();
                if (host.changing || host.renderingCameras != 0)
                    throw new InvalidOperationException("Change offscreen instances outside rendering and ownership changes.");
            }

            /// <summary>Registers an ordered legacy graphics chain for an isolated mono producer camera.</summary>
            /// <remarks>The caller supplies the original camera inputs, draw order and target. Use a camera with zero
            /// culling mask and an equally sized scratch target so URP does not filter the authored output. Schedule it
            /// before the receiver cameras. Keep the camera, meshes, transforms and both targets alive until IsReleased.</remarks>
            public LegacyOffscreenRegistration RegisterLegacyOffscreenGraphics(Camera camera, RenderTexture target,
                IReadOnlyList<LegacyOffscreenDraw> draws) => host.Mutate(() =>
            {
                CheckOpen();
                if (draws == null || draws.Count == 0) throw new ArgumentException("Supply the complete ordered draw chain.", nameof(draws));
                for (int index = 0; index < draws.Count; index++)
                    if (draws[index].Family?.IsFullscreen == true)
                        throw new NotSupportedException("A fullscreen pass requires its own per-eye camera buffers and texture inputs.");
                var renderer = RendererFor(camera);
                PinnedUrpContract.ValidateRenderer(renderer, false);
                foreach (var existing in host.offscreenGraphics)
                    if (existing.Camera == camera || existing.Target == target)
                        throw new InvalidOperationException("The producer camera or target already has a live or retiring schedule.");
                var route = new LegacyOffscreenRegistration(this, camera, target, draws.Count);
                host.offscreenGraphics.Add(route);
                host.AttachCallbacks();
                try { route.Initialize(renderer, draws); return route; }
                catch { route.Close(); throw; }
            });
        }

        /// <summary>Owns the shared renderer route, prepared materials and shader borrows for one offscreen target.</summary>
        public sealed class LegacyOffscreenRegistration : IDisposable
        {
            private sealed class Draw
            {
                internal LegacyOffscreenDraw Source;
                internal Material Execution;
                internal IDisposable Borrow;
                internal Transform[] Instances;
                internal MeshRenderer[] Renderers;
                internal int SortThrough;
            }

            private readonly struct OrderedRenderer : IComparable<OrderedRenderer>
            {
                internal readonly Draw Draw;
                internal readonly MeshRenderer Renderer;
                private readonly int layer, order, ordinal;
                private readonly float depth;

                internal OrderedRenderer(Draw draw, MeshRenderer renderer, Vector3 forward, int ordinal)
                {
                    Draw = draw; Renderer = renderer;
                    layer = SortingLayer.GetLayerValueFromID(renderer.sortingLayerID);
                    order = renderer.sortingOrder;
                    depth = Vector3.Dot(renderer.bounds.center, forward);
                    this.ordinal = ordinal;
                }

                public int CompareTo(OrderedRenderer other)
                {
                    int comparison = layer.CompareTo(other.layer);
                    if (comparison != 0) return comparison;
                    comparison = order.CompareTo(other.order);
                    if (comparison != 0) return comparison;
                    comparison = other.depth.CompareTo(depth);
                    return comparison != 0 ? comparison : ordinal.CompareTo(other.ordinal);
                }
            }

            internal readonly Client Owner;
            internal readonly Camera Camera;
            internal readonly RenderTexture Target;
            private readonly UniversalAdditionalCameraData cameraSettings;
            private readonly RenderTexture scratch;
            private readonly int width, height, samples;
            private readonly GraphicsFormat colorFormat, depthFormat;
            private readonly Draw[] draws;
            private List<OrderedRenderer> orderedRenderers;
            private LegacyCameraSetRendererFeature.Attachment attachment;
            private RTHandle targetHandle;
            private GraphicsFence lastFence;
            private bool hasFence, awaitingFence, destroying, released;
            internal bool Closing { get; private set; }
            /// <summary>Last frame that recorded a complete target submission and retirement fence.</summary>
            public int LastSubmittedFrame { get; private set; } = -1;
            /// <summary>Number of completed CPU submissions to the producer target.</summary>
            public int SubmittedFrames { get; private set; }
            /// <summary>First scheduling or retirement failure, if any.</summary>
            public string Error { get; private set; }
            /// <summary>True after pending GPU work and owned material destruction have drained.</summary>
            public bool IsReleased { get { Owner.host.CheckThread(); Owner.host.CollectCleanup(); return released; } }

            internal LegacyOffscreenRegistration(Client owner, Camera camera, RenderTexture target, int drawCount)
            {
                Owner = owner; Camera = camera; Target = target;
                cameraSettings = camera.GetComponent<UniversalAdditionalCameraData>();
                scratch = camera.targetTexture;
                if (!SystemInfo.supportsGraphicsFence || !target || !target.IsCreated() || target == scratch
                    || target.dimension != TextureDimension.Tex2D || target.volumeDepth != 1 || target.bindTextureMS
                    || target.useDynamicScale || target.useMipMap || target.graphicsFormat == GraphicsFormat.None
                    || (target.depthStencilFormat != GraphicsFormat.D24_UNorm_S8_UInt && target.depthStencilFormat != GraphicsFormat.D32_SFloat_S8_UInt))
                    throw new NotSupportedException("Legacy offscreen graphics requires a created, resolved 2D color and stencil target with GPU fence support.");
                width = target.width; height = target.height; samples = target.antiAliasing;
                colorFormat = target.graphicsFormat; depthFormat = target.depthStencilFormat;
                if (!scratch || scratch.width != width || scratch.height != height || !CameraReady())
                    throw new NotSupportedException("Use a dedicated mono URP base camera with a full viewport and equally sized scratch target.");
                draws = new Draw[drawCount];
            }

            internal void Initialize(ScriptableRenderer renderer, IReadOnlyList<LegacyOffscreenDraw> source)
            {
                for (int index = 0; index < draws.Length; index++)
                {
                    var input = source[index];
                    if (input.Family == null || input.Lease == null || !input.Mesh || input.Submesh < 0 || input.Submesh >= input.Mesh.subMeshCount)
                        throw new ArgumentException("Every offscreen draw requires a live mesh slot and its exact prepared shader lease.", nameof(source));
                    var shader = input.Family.GetPrivateShader(input.Lease);
                    var draw = new Draw { Source = input,
                        Instances = input.InstanceCapacity != 0 && !input.UsesLiveRenderer ? new Transform[input.InstanceCapacity] : null,
                        Renderers = input.UsesLiveRenderer ? new MeshRenderer[input.InstanceCapacity] : null };
                    draws[index] = draw;
                    draw.Borrow = input.Lease.BorrowLegacyGraphicsObjects(input.Family);
                    draw.Execution = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    if (input.Material) draw.Execution.CopyPropertiesFromMaterial(input.Material);
                    draw.Execution.shaderKeywords = Array.Empty<string>();
                    draw.Execution.enableInstancing = false;
                }
                int sortCapacity = 0;
                for (int start = 0; start < draws.Length;)
                {
                    int end = start + 1;
                    var queue = draws[start].Source.LiveSortQueue;
                    if (queue.HasValue)
                    {
                        int count = draws[start].Renderers.Length;
                        while (end < draws.Length && draws[end].Source.LiveSortQueue == queue)
                            count = checked(count + draws[end++].Renderers.Length);
                        draws[start].SortThrough = end;
                        sortCapacity = Math.Max(sortCapacity, count);
                    }
                    start = end;
                }
                if (sortCapacity != 0) orderedRenderers = new List<OrderedRenderer>(sortCapacity);
                targetHandle = RTHandles.Alloc(Target, transferOwnership: false);
                attachment = Owner.host.AttachShaderCameraPasses(renderer, Camera, new Route(this));
            }

            /// <summary>Binds an instance's mesh transform, or clears its slot when the instance leaves.</summary>
            /// <remarks>Call on the Unity main thread outside rendering callbacks. Use the same authored mesh slot
            /// and material for each instance. The caller owns the transform. Instance slots draw in index order.</remarks>
            public void SetDrawInstance(int drawIndex, int instanceIndex, Transform pose)
            {
                CheckInstanceMutation();
                if ((uint)drawIndex >= (uint)draws.Length) throw new ArgumentOutOfRangeException(nameof(drawIndex));
                var instances = draws[drawIndex].Instances;
                if (instances == null) throw new InvalidOperationException("The offscreen draw has a fixed transform.");
                if ((uint)instanceIndex >= (uint)instances.Length) throw new ArgumentOutOfRangeException(nameof(instanceIndex));
                instances[instanceIndex] = pose;
            }

            internal void CheckInstanceMutation()
            {
                Owner.CheckOffscreenMutation();
                if (Closing) throw new ObjectDisposedException(nameof(LegacyOffscreenRegistration));
            }

            internal void ApplyPreparedInstance(int instanceIndex, MeshRenderer[] renderers)
            {
                for (int index = 0; index < draws.Length; index++)
                    if (draws[index].Renderers != null) draws[index].Renderers[instanceIndex] = renderers[index];
            }

            private bool CameraReady() => Camera && cameraSettings && cameraSettings.renderType == CameraRenderType.Base
                && !cameraSettings.allowXRRendering && !Camera.stereoEnabled && !Camera.allowDynamicResolution
                && (orderedRenderers == null || Camera.orthographic)
                && Camera.cullingMask == 0 && Camera.targetTexture == scratch && Camera.rect == new Rect(0, 0, 1, 1);

            internal void Close()
            {
                if (Closing) return;
                attachment?.Dispose();
                attachment = null;
                Closing = true;
            }

            internal bool PumpCleanup()
            {
                if (!Closing || awaitingFence) return false;
                if (!destroying)
                {
                    try { if (hasFence && !lastFence.passed) return false; }
                    catch (Exception failure) { Hold(failure.Message); return false; }
                    targetHandle?.Release();
                    targetHandle = null;
                    foreach (var draw in draws) if (draw?.Execution) Object.Destroy(draw.Execution);
                    destroying = true;
                }
                foreach (var draw in draws) if (draw?.Execution) return false;
                foreach (var draw in draws) draw?.Borrow?.Dispose();
                released = true;
                return true;
            }

            /// <summary>Detaches the producer and requests deferred GPU and content retirement.</summary>
            public void Dispose() { if (!Closing) Owner.host.Mutate(() => { Close(); return true; }); }

            private void Hold(string failure) { if (Error == null) Error = failure; }

            private sealed class Route : IShaderCameraPasses
            {
                private readonly LegacyOffscreenRegistration owner;
                private readonly Pass pass;
                internal Route(LegacyOffscreenRegistration owner)
                { this.owner = owner; pass = new Pass(owner) { renderPassEvent = RenderPassEvent.AfterRenderingOpaques }; }
                public ShaderCameraPassOrder Order => ShaderCameraPassOrder.Ordinary;
                public void PreCull(ScriptableRenderer renderer, in CameraData cameraData) { }
                public void CaptureQueue(ScriptableRenderer renderer, LegacyCameraSetRendererFeature dispatcher) { }
                public void Enqueue(ScriptableRenderer renderer, ref RenderingData renderingData)
                {
                    if (owner.Error != null) return;
                    if (!owner.CameraReady()) { owner.Hold("The offscreen producer camera changed after registration."); return; }
                    renderer.EnqueuePass(pass);
                }
            }

            private sealed class Pass : ScriptableRenderPass
            {
                private readonly LegacyOffscreenRegistration owner;
                internal Pass(LegacyOffscreenRegistration owner) { this.owner = owner; }
                private sealed class Data { internal LegacyOffscreenRegistration Owner; }

                private static void DrawMesh(CommandBuffer command, Draw draw, Matrix4x4 matrix)
                {
                    var source = draw.Source;
                    for (int pass = 0; pass < source.Family.PassTags.Count; pass++)
                        command.DrawMesh(source.Mesh, matrix, draw.Execution, source.Submesh, pass);
                }

                private static bool IsActive(MeshRenderer renderer)
                    => renderer && renderer.enabled && renderer.gameObject.activeInHierarchy;

                private static void DrawPreparedRenderer(CommandBuffer command, Draw draw, MeshRenderer renderer)
                {
                    var source = draw.Source;
                    for (int pass = 0; pass < source.Family.PassTags.Count; pass++)
                        command.DrawRenderer(renderer, draw.Execution, source.Submesh, pass);
                }

                private static void DrawSortedQueue(CommandBuffer command, LegacyOffscreenRegistration route, int start, int end)
                {
                    var ordered = route.orderedRenderers;
                    var forward = route.Camera.transform.forward;
                    try
                    {
                        for (int index = start; index < end; index++)
                        {
                            var draw = route.draws[index];
                            foreach (var renderer in draw.Renderers)
                                if (IsActive(renderer)) ordered.Add(new OrderedRenderer(draw, renderer, forward, ordered.Count));
                        }
                        ordered.Sort();
                        foreach (var entry in ordered) DrawPreparedRenderer(command, entry.Draw, entry.Renderer);
                    }
                    finally { ordered.Clear(); }
                }

                public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
                {
                    if (owner.Closing || owner.Error != null) return;
                    if (owner.awaitingFence)
                    { owner.Hold("The previous offscreen submission never recorded its retirement fence."); return; }
                    var target = owner.Target;
                    if (!target || !target.IsCreated() || target.graphicsFormat != owner.colorFormat
                        || target.depthStencilFormat != owner.depthFormat || target.width != owner.width
                        || target.height != owner.height || target.antiAliasing != owner.samples)
                    { owner.Hold("The original offscreen target changed after registration."); return; }
                    var imported = graph.ImportTexture(owner.targetHandle);
                    using (var builder = graph.AddUnsafePass<Data>("Legacy offscreen graphics", out var data))
                    {
                        data.Owner = owner;
                        builder.UseTexture(imported, AccessFlags.Write);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data state, UnsafeGraphContext context) =>
                        {
                            var route = state.Owner;
                            var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                            route.awaitingFence = true;
                            command.SetRenderTarget(route.targetHandle.nameID, RenderBufferLoadAction.DontCare,
                                route.samples > 1 ? RenderBufferStoreAction.StoreAndResolve : RenderBufferStoreAction.Store);
                            command.SetViewport(new Rect(0, 0, route.width, route.height));
                            command.ClearRenderTarget(RTClearFlags.All, route.Camera.backgroundColor, 1f, 0);
                            for (int index = 0; index < route.draws.Length; index++)
                            {
                                var draw = route.draws[index];
                                if (draw.SortThrough != 0)
                                {
                                    DrawSortedQueue(command, route, index, draw.SortThrough);
                                    index = draw.SortThrough - 1;
                                    continue;
                                }
                                var source = draw.Source;
                                if (!source.Mesh) continue;
                                if (draw.Renderers != null)
                                {
                                    foreach (var renderer in draw.Renderers)
                                        if (IsActive(renderer)) DrawPreparedRenderer(command, draw, renderer);
                                }
                                else if (draw.Instances != null)
                                {
                                    foreach (var pose in draw.Instances)
                                        if (pose && pose.gameObject.activeInHierarchy) DrawMesh(command, draw, pose.localToWorldMatrix);
                                }
                                else if (ReferenceEquals(source.Pose, null)) DrawMesh(command, draw, Matrix4x4.identity);
                                else if (source.Pose && source.Pose.gameObject.activeInHierarchy)
                                    DrawMesh(command, draw, source.Pose.localToWorldMatrix);
                            }
                        });
                    }
                    using (var builder = graph.AddUnsafePass<Data>("Legacy offscreen retirement fence", out var data))
                    {
                        data.Owner = owner;
                        builder.UseTexture(imported, AccessFlags.Read);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data state, UnsafeGraphContext context) =>
                        {
                            var route = state.Owner;
                            if (!route.awaitingFence) return;
                            try
                            {
                                route.lastFence = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd)
                                    .CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
                                route.hasFence = true;
                                route.awaitingFence = false;
                                route.LastSubmittedFrame = Time.frameCount;
                                route.SubmittedFrames++;
                            }
                            catch (Exception failure) { route.Hold(failure.Message); }
                        });
                    }
                }
            }
        }
    }
}
