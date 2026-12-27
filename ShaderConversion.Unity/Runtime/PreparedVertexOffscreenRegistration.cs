using System;
using System.Collections.Generic;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Runs one prepared VertexLit producer for a set of live instances of the selected prefab.</summary>
    public sealed class PreparedVertexOffscreenRegistration : IDisposable
    {
        private readonly PreparedVertexOffscreenPreview plan;
        private readonly int capacity;
        private readonly Mesh[] meshes;
        private readonly MeshRenderer[] pendingRenderers;
        private readonly GameObject owner;
        private readonly Camera camera;
        private readonly RenderTexture scratch;
        private readonly LegacyShaderRuntimeHost.LegacyOffscreenRegistration schedule;
        private bool destructionRequested;

        /// <summary>Registers the prepared producer with its authored target and optional first clone. The camera starts disabled.</summary>
        /// <remarks>Use the loaded graph that supplied the plan and the live shader lease for each draw family. The
        /// receiver depth is the earliest camera depth that samples this target. Shared transparent queues sort
        /// by layer, order and back-to-front camera depth. Equal keys use prepared hierarchy, slot and instance order.
        /// Call on the Unity main thread.
        /// The caller owns the graph, shader leases, and clones. Keep the graph and shader leases alive until release.</remarks>
        public PreparedVertexOffscreenRegistration(LegacyShaderRuntimeHost.Client client, PreparedVertexOffscreenPreview plan,
            OriginalContentLease graph, IReadOnlyDictionary<PreparedLegacyGraphicsPasses, OriginalContentLease> shaders,
            float earliestReceiverDepth, int instanceCapacity, GameObject initialInstance = null)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            this.plan = plan ?? throw new ArgumentNullException(nameof(plan));
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (shaders == null) throw new ArgumentNullException(nameof(shaders));
            if (instanceCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(instanceCapacity));
            if (!(plan.Depth < earliestReceiverDepth))
                throw new NotSupportedException("The authored VertexLit camera must render before its earliest receiver.");
            client.CheckOffscreenMutation();
            client.CheckOpen();
            if (!graph.ControlledPreviewAllowed)
                throw new InvalidOperationException("The VertexLit producer needs a live graph qualified for controlled rendering.");

            capacity = instanceCapacity;
            var draws = new LegacyOffscreenDraw[plan.Draws.Count];
            meshes = new Mesh[draws.Length];
            pendingRenderers = new MeshRenderer[draws.Length];
            var materials = new Material[draws.Length];
            var leases = new OriginalContentLease[draws.Length];
            for (int index = 0; index < draws.Length; index++)
            {
                var draw = plan.Draws[index];
                meshes[index] = graph.GetObject(draw.Mesh.Member, draw.Mesh.Id) as Mesh;
                materials[index] = graph.GetObject(draw.Material.Member, draw.Material.Id) as Material;
                if (!meshes[index] || !materials[index] || !shaders.TryGetValue(draw.Family, out leases[index]) || leases[index] == null)
                    throw new NotSupportedException("An authored VertexLit mesh, material, or shader lease is unavailable.");
            }
            if (initialInstance) ResolveInstance(initialInstance);

            Target = graph.GetObject(plan.Member, plan.TargetPathId) as RenderTexture;
            if (!Target || !Target.IsCreated() && !Target.Create())
                throw new NotSupportedException("The original VertexLit target is unavailable.");
            owner = new GameObject("ShaderConversion.VertexLitProducer");
            Object.DontDestroyOnLoad(owner);
            owner.SetActive(false);
            try
            {
                owner.transform.SetPositionAndRotation(plan.Position, plan.Rotation);
                camera = owner.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = plan.Background;
                camera.cullingMask = 0;
                camera.depth = plan.Depth;
                camera.orthographic = true;
                camera.orthographicSize = plan.OrthographicSize;
                camera.nearClipPlane = plan.Near;
                camera.farClipPlane = plan.Far;
                camera.allowHDR = false;
                camera.allowMSAA = plan.AllowMsaa;
                camera.allowDynamicResolution = false;
                scratch = new RenderTexture(Target.width, Target.height, 16, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                    { name = "ShaderConversion.VertexLitScratch" };
                camera.targetTexture = scratch;
                camera.GetUniversalAdditionalCameraData().allowXRRendering = false;
                for (int index = 0; index < draws.Length; index++)
                {
                    var draw = plan.Draws[index];
                    if (draw.ClonePath == null)
                    {
                        var pose = new GameObject("Authored initializer").transform;
                        pose.SetParent(owner.transform, false);
                        pose.SetPositionAndRotation(draw.Position, draw.Rotation);
                        draws[index] = new LegacyOffscreenDraw(draw.Family, leases[index], meshes[index], draw.Slot, pose, materials[index]);
                    }
                    else
                        draws[index] = LegacyOffscreenDraw.ForPreparedRenderers(draw.Family, leases[index],
                            meshes[index], draw.Slot, materials[index], capacity, UsesLiveOrder(index) ? (int?)draw.Queue : null);
                }
                schedule = client.RegisterLegacyOffscreenGraphics(camera, Target, draws);
                if (initialInstance) schedule.ApplyPreparedInstance(0, pendingRenderers);
                Array.Clear(pendingRenderers, 0, pendingRenderers.Length);
            }
            catch
            {
                schedule?.Dispose();
                if (camera && scratch && camera.targetTexture == scratch) camera.targetTexture = null;
                Object.Destroy(owner);
                if (scratch) Object.Destroy(scratch);
                throw;
            }
        }

        /// <summary>Original texture borrowed from the graph.</summary>
        public RenderTexture Target { get; }
        /// <summary>Instance ID of the owned producer camera.</summary>
        public int CameraId => camera.GetInstanceID();
        /// <summary>Number of submitted producer frames.</summary>
        public int SubmittedFrames => schedule.SubmittedFrames;
        /// <summary>Last frame with a completed submission and retirement fence.</summary>
        public int LastSubmittedFrame => schedule.LastSubmittedFrame;
        /// <summary>First scheduling or retirement failure, if any.</summary>
        public string Error => schedule.Error;

        /// <summary>Binds every prepared emitter slot of one clone, or clears that index when the clone leaves.</summary>
        /// <remarks>Bind during preload. Keep the bound renderer's mesh and vertex streams unchanged. Inactive
        /// clones do not draw. A mesh or hierarchy mismatch leaves the prior binding intact.</remarks>
        public void SetInstance(int index, GameObject root)
        {
            schedule.CheckInstanceMutation();
            if ((uint)index >= (uint)capacity) throw new ArgumentOutOfRangeException(nameof(index));
            try
            {
                if (root) ResolveInstance(root);
                schedule.ApplyPreparedInstance(index, pendingRenderers);
            }
            finally { Array.Clear(pendingRenderers, 0, pendingRenderers.Length); }
        }

        private void ResolveInstance(GameObject root)
        {
            for (int index = 0; index < pendingRenderers.Length; index++)
            {
                var path = plan.Draws[index].ClonePath;
                if (path == null) continue;
                var pose = root.transform;
                for (int child = 0; child < path.Count; child++)
                {
                    int ordinal = path[child];
                    if (ordinal >= pose.childCount)
                        throw new NotSupportedException("The VertexLit renderer child path changed in the prefab clone.");
                    pose = pose.GetChild(ordinal);
                }
                var filter = pose.GetComponent<MeshFilter>();
                var renderer = pose.GetComponent<MeshRenderer>();
                if (!filter || filter.sharedMesh != meshes[index] || !renderer || renderer.isPartOfStaticBatch
                    || renderer.additionalVertexStreams || renderer.enlightenVertexStream)
                    throw new NotSupportedException("The VertexLit renderer lost its exact mesh in the prefab clone.");
                if (UsesLiveOrder(index) && renderer.GetComponentInParent<SortingGroup>(true))
                    throw new NotSupportedException("A VertexLit emitter in a SortingGroup requires group-aware ordering.");
                pendingRenderers[index] = renderer;
            }
        }

        private bool UsesLiveOrder(int index)
        {
            int queue = plan.Draws[index].Queue;
            return queue > (int)RenderQueue.GeometryLast && (capacity > 1
                || index > 0 && plan.Draws[index - 1].Queue == queue
                || index + 1 < plan.Draws.Count && plan.Draws[index + 1].Queue == queue);
        }

        /// <summary>Enables or disables the producer camera without rebuilding its schedule.</summary>
        public void SetEnabled(bool enabled)
        {
            if (!owner || schedule.Closing || owner.activeSelf == enabled) return;
            schedule.Owner.CheckOffscreenMutation();
            owner.SetActive(enabled);
        }

        /// <summary>Stops submission and requests deferred cleanup.</summary>
        public void Dispose()
        {
            schedule.Dispose();
            if (owner && owner.activeSelf) owner.SetActive(false);
        }

        /// <summary>Pumps cleanup and confirms that the GPU schedule, camera, and scratch texture have been released.</summary>
        public bool IsReleased
        {
            get
            {
                if (!schedule.IsReleased) return false;
                if (!destructionRequested)
                {
                    camera.targetTexture = null;
                    Object.Destroy(owner);
                    Object.Destroy(scratch);
                    destructionRequested = true;
                }
                return !owner && !scratch;
            }
        }
    }
}
