using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Authored VertexLit camera and ordered mesh slots retained by a selected preview graph.</summary>
    public sealed class PreparedVertexOffscreenPreview
    {
        /// <summary>One serialized renderer/material slot and its private executable pass family.</summary>
        public sealed class Draw
        {
            internal Draw(long renderer, int slot, int queue, (string, long) mesh, (string, long) material,
                int[] clonePath, Vector3 position, Quaternion rotation, PreparedLegacyGraphicsPasses family)
            {
                RendererPathId = renderer; Slot = slot; Queue = queue; Mesh = mesh; Material = material;
                ClonePath = clonePath == null ? null : Array.AsReadOnly(clonePath);
                Position = position; Rotation = rotation; Family = family;
            }
            /// <summary>Exact source renderer identity.</summary>
            public long RendererPathId { get; }
            /// <summary>Original material slot and corresponding mesh submesh.</summary>
            public int Slot { get; }
            /// <summary>Original effective render queue.</summary>
            public int Queue { get; }
            /// <summary>Mesh identity in the selected graph lease.</summary>
            public (string Member, long Id) Mesh { get; }
            /// <summary>Material identity in the selected graph lease.</summary>
            public (string Member, long Id) Material { get; }
            /// <summary>Child ordinals from the selected clone, or null for a camera-owned initializer.</summary>
            public IReadOnlyList<int> ClonePath { get; }
            /// <summary>Authored initializer world position.</summary>
            public Vector3 Position { get; }
            /// <summary>Authored initializer world rotation.</summary>
            public Quaternion Rotation { get; }
            /// <summary>Converted source passes in their authored order.</summary>
            public PreparedLegacyGraphicsPasses Family { get; }
        }

        private PreparedVertexOffscreenPreview(string member, long camera, long target, Vector3 position, Quaternion rotation,
            Color background, float size, float near, float far, float depth, bool msaa, Draw[] draws)
        {
            Member = member; CameraPathId = camera; TargetPathId = target;
            Position = position; Rotation = rotation; Background = background; OrthographicSize = size;
            Near = near; Far = far; Depth = depth; AllowMsaa = msaa; Draws = Array.AsReadOnly(draws);
        }
        /// <summary>Owning serialized member key for the camera and shared render target.</summary>
        public string Member { get; }
        /// <summary>Original authored producer camera identity.</summary>
        public long CameraPathId { get; }
        /// <summary>Exact shared producer and receiver texture identity.</summary>
        public long TargetPathId { get; }
        /// <summary>Authored camera world position.</summary>
        public Vector3 Position { get; }
        /// <summary>Authored camera world rotation.</summary>
        public Quaternion Rotation { get; }
        /// <summary>Authored solid clear color.</summary>
        public Color Background { get; }
        /// <summary>Authored orthographic half-height.</summary>
        public float OrthographicSize { get; }
        /// <summary>Authored near plane.</summary>
        public float Near { get; }
        /// <summary>Authored far plane.</summary>
        public float Far { get; }
        /// <summary>Authored camera order.</summary>
        public float Depth { get; }
        /// <summary>Whether the authored camera allowed multisampling.</summary>
        public bool AllowMsaa { get; }
        /// <summary>Draws ordered by the authored render queues and material slots.</summary>
        public IReadOnlyList<Draw> Draws { get; }

        internal static PreparedVertexOffscreenPreview Prepare(OriginalContentLoadPlan.Member member, byte[] bytes,
            long prefab, HashSet<long> selected, Dictionary<(string member, long id), OriginalGraphPointerOccurrence[]> outgoing,
            long? companionTarget, byte[] carrier, int carrierPass, OriginalContentPlanLimits budget, int available, CancellationToken cancellation)
        {
            var targets = new HashSet<long>();
            foreach (long owner in selected)
                if (member.Objects[owner] == 21 && outgoing.TryGetValue((member.Id, owner), out var inputs))
                    foreach (var edge in inputs)
                        if (edge.TargetMemberId == member.Id && edge.TargetClassId == 84
                            && edge.Field.StartsWith("/m_SavedProperties/m_TexEnvs/", StringComparison.Ordinal)) targets.Add(edge.PathId);
            if (targets.Count == 0) return null;
            var possible = member.Objects.Where(entry => entry.Value == 20 && outgoing.TryGetValue((member.Id, entry.Key), out var edges)
                && edges.Any(edge => edge.Field == "/m_TargetTexture" && edge.TargetMemberId == member.Id && targets.Contains(edge.PathId)))
                .Select(entry => entry.Key).ToArray();
            if (possible.Length == 0) return null;

            var manager = new AssetsManager();
            try
            {
                var source = manager.LoadAssetsFile(new MemoryStream(bytes, false), member.Name, false);
                var cache = new Dictionary<long, AssetTypeValueField>();
                AssetTypeValueField Read(long id)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!cache.TryGetValue(id, out var value))
                        cache.Add(id, value = manager.GetBaseField(source, source.file.GetAssetInfo(id)));
                    return value;
                }
                var enabled = possible.Where(id => Read(id)["m_Enabled"].AsBool).ToArray();
                if (!enabled.Any(id => Read(id)["m_RenderingPath"].AsInt == 0)) return null;
                var transforms = member.Objects.Where(entry => entry.Value == 4)
                    .ToDictionary(entry => Local(Read(entry.Key)["m_GameObject"]), entry => entry.Key);
                List<long> Chain(long start)
                {
                    var chain = new List<long>();
                    var seen = new HashSet<long>();
                    for (long current = start; current != 0; current = Local(Read(current)["m_Father"]))
                    {
                        Require(seen.Add(current) && member.Objects.TryGetValue(current, out int kind) && kind == 4,
                            "The VertexLit producer has an invalid transform hierarchy.");
                        chain.Add(current);
                    }
                    return chain;
                }
                bool Active(IEnumerable<long> chain) => chain.All(id => Read(Local(Read(id)["m_GameObject"]))["m_IsActive"].AsBool);
                long CameraTransform(long id) => transforms[Local(Read(id)["m_GameObject"])];
                var candidates = enabled.Where(id => Read(id)["m_RenderingPath"].AsInt == 0 && Active(Chain(CameraTransform(id)))).ToArray();
                if (candidates.Length == 0) return null;
                Require(candidates.Length == 1, "The selected materials have multiple active VertexLit texture cameras.");
                long cameraId = candidates[0];
                var camera = Read(cameraId);
                long target = Local(camera["m_TargetTexture"]);
                Require(!selected.Contains(cameraId), "The VertexLit producer must be separate from the selected prefab.");
                Require(target != companionTarget && !enabled.Any(id => id != cameraId
                    && Local(Read(id)["m_TargetTexture"]) == target && Active(Chain(CameraTransform(id)))),
                    "The VertexLit producer shares its render target with another active preview camera.");
                long root = transforms[prefab], cameraTransform = CameraTransform(cameraId);
                (Vector3 position, Quaternion rotation) Pose(List<long> chain)
                {
                    var position = Vector3.zero;
                    var rotation = Quaternion.identity;
                    for (int index = chain.Count - 1; index >= 0; index--)
                    {
                        var transform = Read(chain[index]);
                        var scale = Vector(transform["m_LocalScale"]);
                        var local = transform["m_LocalRotation"];
                        Require(scale.x == 1 && scale.y == 1 && scale.z == 1, "The VertexLit camera branch needs unscaled authored transforms.");
                        position += rotation * Vector(transform["m_LocalPosition"]);
                        rotation *= new Quaternion(Float(local, "x"), Float(local, "y"), Float(local, "z"), Float(local, "w"));
                    }
                    return (position, rotation);
                }
                var cameraChain = Chain(cameraTransform);
                var viewport = camera["m_NormalizedViewPortRect"];
                Require(camera["orthographic"].AsBool && camera["m_ClearFlags"].AsInt == 2 && !camera["m_AllowDynamicResolution"].AsBool
                    && Float(viewport, "x") == 0 && Float(viewport, "y") == 0 && Float(viewport, "width") == 1 && Float(viewport, "height") == 1,
                    "The VertexLit producer requires an authored orthographic solid clear and full viewport.");
                uint mask = camera["m_CullingMask"]["m_Bits"].AsUInt;
                var filters = member.Objects.Where(entry => entry.Value == 33)
                    .ToDictionary(entry => Local(Read(entry.Key)["m_GameObject"]), entry => entry.Key);
                var families = new Dictionary<long, PreparedLegacyGraphicsPasses>();
                var draws = new List<Draw>();
                foreach (var entry in member.Objects.Where(entry => entry.Value == 23 || entry.Value == 137 || entry.Value == 199))
                {
                    var renderer = Read(entry.Key);
                    long owner = Local(renderer["m_GameObject"]);
                    bool inClone = selected.Contains(entry.Key);
                    if (!renderer["m_Enabled"].AsBool || (mask & (1u << Read(owner)["m_Layer"].AsInt)) == 0) continue;
                    var chain = Chain(transforms[owner]);
                    // Selected prefab emitters may become active after the consumer starts its Animator.
                    // The live instance scope checks their activity at submission. Camera-owned
                    // initializers have no corresponding live clone and must already be active.
                    if (!inClone && (!chain.Contains(cameraTransform) || !Active(chain))) continue;
                    var materials = Items(renderer, "m_Materials");
                    for (int slot = 0; slot < materials.Count; slot++)
                    {
                        var materialEdge = Edge(entry.Key, "/m_Materials/Array/" + slot, 21);
                        if (materialEdge == null) continue;
                        Require(materialEdge.TargetMemberId == member.Id, "The VertexLit producer material is external.");
                        long material = materialEdge.PathId;
                        var materialTree = Read(material);
                        long shader = Local(materialTree["m_Shader"]);
                        Require(shader != 0, "The VertexLit producer shader is external.");
                        var subshader = Items(Get(Read(shader), "m_ParsedForm"), "m_SubShaders")[0];
                        var passes = Items(subshader, "m_Passes");
                        var indices = Enumerable.Range(0, passes.Count).Where(index =>
                            string.Equals(Tag(Get(passes[index], "m_State"), "LightMode"), "Vertex", StringComparison.OrdinalIgnoreCase)).ToArray();
                        if (indices.Length == 0) continue;
                        Require(entry.Value == 23 && filters.ContainsKey(owner) && indices.Length <= 64,
                            "The VertexLit pass family requires a static MeshRenderer with a complete supported pass list.");
                        var mesh = Edge(filters[owner], "/m_Mesh", 43);
                        Require(mesh != null, "The VertexLit mesh has no exact dependency receipt.");
                        int queue = materialTree["m_CustomRenderQueue"].AsInt;
                        if (queue == -1) queue = QueueOf(Tag(subshader, "Queue"));
                        if (!families.TryGetValue(shader, out var family))
                        {
                            family = PreparedLegacyGraphicsPasses.PrepareMember(bytes, shader, 0, indices, carrier,
                                carrierPass, false, budget, available, cancellation);
                            families.Add(shader, family);
                        }
                        var pose = inClone ? (Vector3.zero, Quaternion.identity) : Pose(chain);
                        int[] path = null;
                        if (inClone)
                        {
                            int rootIndex = chain.IndexOf(root);
                            Require(rootIndex >= 0, "The VertexLit draw is outside the selected prefab hierarchy.");
                            path = new int[rootIndex];
                            for (int index = 0; index < rootIndex; index++)
                            {
                                int child = Items(Read(chain[index + 1]), "m_Children").FindIndex(pointer => Local(pointer) == chain[index]);
                                Require(child >= 0, "The VertexLit draw has no exact child ordinal.");
                                path[rootIndex - index - 1] = child;
                            }
                        }
                        draws.Add(new Draw(entry.Key, slot, queue, (mesh.TargetMemberId, mesh.PathId), (member.Id, material),
                            path, pose.Item1, pose.Item2, family));
                    }
                }
                if (!draws.Any(draw => draw.ClonePath != null)) return null;
                foreach (var group in draws.GroupBy(draw => draw.Queue))
                {
                    if (group.Select(draw => draw.RendererPathId).Distinct().Count() <= 1) continue;
                    Require(group.Key > (int)UnityEngine.Rendering.RenderQueue.GeometryLast && group.All(draw => draw.ClonePath != null),
                        "Shared VertexLit queue " + group.Key.ToString(CultureInfo.InvariantCulture)
                        + " needs an ordering policy for opaque or camera-owned renderers.");
                }
                var cameraPose = Pose(cameraChain);
                var color = camera["m_BackGroundColor"];
                return new PreparedVertexOffscreenPreview(member.Id, cameraId, target, cameraPose.position, cameraPose.rotation,
                    new Color(Float(color, "r"), Float(color, "g"), Float(color, "b"), Float(color, "a")),
                    Float(camera, "orthographic size"), Float(camera, "near clip plane"), Float(camera, "far clip plane"),
                    Float(camera, "m_Depth"), camera["m_AllowMSAA"].AsBool,
                    draws.OrderBy(draw => draw.Queue)
                        .ThenBy(draw => draw.ClonePath, Comparer<IReadOnlyList<int>>.Create(CompareClonePaths))
                        .ThenBy(draw => draw.Slot).ToArray());

                OriginalGraphPointerOccurrence Edge(long id, string field, int type)
                    => outgoing.TryGetValue((member.Id, id), out var edges)
                        ? edges.SingleOrDefault(edge => edge.Field == field && edge.TargetClassId == type) : null;
            }
            finally { manager.UnloadAll(); }
        }

        private static int CompareClonePaths(IReadOnlyList<int> left, IReadOnlyList<int> right)
        {
            if (left == null) return right == null ? 0 : -1;
            if (right == null) return 1;
            for (int index = 0; index < Math.Min(left.Count, right.Count); index++)
            {
                int comparison = left[index].CompareTo(right[index]);
                if (comparison != 0) return comparison;
            }
            return left.Count.CompareTo(right.Count);
        }

        private static long Local(AssetTypeValueField pointer)
            => pointer["m_FileID"].AsInt == 0 ? pointer["m_PathID"].AsLong : 0;
        private static float Float(AssetTypeValueField owner, string key)
        {
            float value = Get(owner, key).AsFloat;
            Require(!float.IsInfinity(value) && !float.IsNaN(value), "The VertexLit producer contains a non-finite camera or transform value.");
            return value;
        }
        private static Vector3 Vector(AssetTypeValueField field)
            => new Vector3(Float(field, "x"), Float(field, "y"), Float(field, "z"));
        private static string Tag(AssetTypeValueField owner, string name)
            => Items(Get(owner, "m_Tags"), "tags").Where(tag => string.Equals(Get(tag, "first").AsString, name, StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).SingleOrDefault();
        private static int QueueOf(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return 2000;
            foreach (var queue in new[] { ("Background", 1000), ("Geometry", 2000), ("AlphaTest", 2450), ("Transparent", 3000), ("Overlay", 4000) })
            {
                if (tag == queue.Item1) return queue.Item2;
                if (tag.StartsWith(queue.Item1, StringComparison.Ordinal) && tag.Length > queue.Item1.Length
                    && (tag[queue.Item1.Length] == '+' || tag[queue.Item1.Length] == '-')
                    && int.TryParse(tag.Substring(queue.Item1.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int offset))
                    return checked(queue.Item2 + offset);
            }
            throw new NotSupportedException("Unsupported authored VertexLit queue: " + tag);
        }
        private static void Require(bool condition, string reason)
        { if (!condition) throw new NotSupportedException(reason); }
    }
}
