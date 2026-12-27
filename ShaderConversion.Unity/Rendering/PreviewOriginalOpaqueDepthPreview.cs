using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using C = ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Complete, local, script-free static hierarchy. Other component families
    // require their own activation/simulation owners; none are removed here.
    internal sealed class PreviewOriginalOpaqueDepthPreviewSource
    {
        internal sealed class Node
        {
            internal long GameObjectId, TransformId;
            internal int Parent, Sibling, Children;
            internal GameObject Source;
            internal Transform Transform;
            internal Component[] Components;
            internal string Name;
            internal bool Active;
            internal int Layer;
            internal Vector3 Position, Scale;
            internal Quaternion Rotation;
            internal readonly List<Component> Current = new List<Component>();
            internal readonly List<Filter> Filters = new List<Filter>();
            internal readonly List<RendererState> Renderers = new List<RendererState>();
        }
        internal sealed class Filter
        {
            internal int Component;
            internal Mesh Mesh;
        }
        internal sealed class RendererState
        {
            internal int Component;
            internal Material[] Materials;
            internal readonly List<Material> CurrentMaterials = new List<Material>();
            internal bool Enabled, Receive, ForceOff;
            internal ShadowCastingMode Cast;
            internal uint Layers;
            internal LightProbeUsage Probes;
            internal ReflectionProbeUsage Reflections;
            internal Transform Anchor;
            internal GameObject Proxy;
            internal int SortingLayer, SortingOrder;
        }
        internal readonly Node[] Nodes;
        internal readonly int SelectedNode, SelectedComponent;
        internal readonly MeshRenderer SelectedSource;
        private PreviewOriginalOpaqueDepthPreviewSource(Node[] nodes, int selectedNode, int selectedComponent, MeshRenderer selected)
        { Nodes = nodes; SelectedNode = selectedNode; SelectedComponent = selectedComponent; SelectedSource = selected; }

        internal static PreviewOriginalOpaqueDepthPreviewSource Read(AssetsFileInstance assets, AssetsManager manager,
            long rendererId, Func<long, Object> getter)
        {
            void Require(bool value, string message) { if (!value) throw new NotSupportedException(message); }
            var infos = assets.file.AssetInfos.ToDictionary(info => info.PathId);
            AssetTypeValueField Tree(long id, AssetClassID type)
            {
                Require(infos.TryGetValue(id, out var info) && info.GetTypeId(assets.file) == (int)type,
                    "Original depth preview requires exact local typed hierarchy objects.");
                return manager.GetBaseField(assets, info);
            }
            long Pointer(AssetTypeValueField pointer, bool allowNull = false)
            {
                long id = C.Get(pointer, "m_PathID").AsLong;
                Require(C.Number(pointer, "m_FileID") == 0 && (allowNull || id != 0),
                    "Original depth preview hierarchy requires local original pointers.");
                return id;
            }
            long[] Components(AssetTypeValueField go) => C.Items(go, "m_Component")
                .Select(item => Pointer(C.Get(item, "component"))).ToArray();
            long TransformId(long goId)
            {
                var ids = Components(Tree(goId, AssetClassID.GameObject));
                Require(ids.Length > 0 && ids.Length <= 1024 && ids.Distinct().Count() == ids.Length
                    && ids.All(id => infos.ContainsKey(id)), "Original depth preview component membership is incomplete.");
                var transforms = ids.Where(id => infos[id].GetTypeId(assets.file) == (int)AssetClassID.Transform).ToArray();
                Require(transforms.Length == 1, "Original depth preview requires one original Transform per GameObject.");
                return transforms[0];
            }
            Vector3 Vector(AssetTypeValueField value) => new Vector3(C.Get(value, "x").AsFloat,
                C.Get(value, "y").AsFloat, C.Get(value, "z").AsFloat);
            Quaternion Rotation(AssetTypeValueField value) => new Quaternion(C.Get(value, "x").AsFloat,
                C.Get(value, "y").AsFloat, C.Get(value, "z").AsFloat, C.Get(value, "w").AsFloat);
            long selectedGo = Pointer(C.Get(Tree(rendererId, AssetClassID.MeshRenderer), "m_GameObject"));
            long root = TransformId(selectedGo); var ancestors = new HashSet<long>();
            for (;;)
            {
                Require(ancestors.Count < 128 && ancestors.Add(root), "Original depth preview has a cyclic or excessive parent chain.");
                long parent = Pointer(C.Get(Tree(root, AssetClassID.Transform), "m_Father"), true);
                if (parent == 0) break;
                root = parent;
            }
            var nodes = new List<Node>(); var visited = new HashSet<long>();
            int selectedNode = -1, selectedComponent = -1;
            void Read(long transformId, int parent, int sibling, int depth)
            {
                Require(nodes.Count < 4096 && depth < 128 && visited.Add(transformId),
                    "Original depth preview hierarchy is cyclic or outside its bounded complete-root profile.");
                var transform = Tree(transformId, AssetClassID.Transform);
                long goId = Pointer(C.Get(transform, "m_GameObject")); var go = Tree(goId, AssetClassID.GameObject);
                Require(TransformId(goId) == transformId
                    && Pointer(C.Get(transform, "m_Father"), true) == (parent < 0 ? 0 : nodes[parent].TransformId),
                    "Original depth preview parent/component links disagree.");
                var ids = Components(go); var components = new Component[ids.Length];
                for (int at = 0; at < ids.Length; at++)
                {
                    int type = infos[ids[at]].GetTypeId(assets.file);
                    Require(type == (int)AssetClassID.Transform || type == (int)AssetClassID.MeshFilter
                        || type == (int)AssetClassID.MeshRenderer,
                        "Complete original depth preview has an unsupported component; none is dropped or activated.");
                    components[at] = getter(ids[at]) as Component;
                    Require(components[at], "Original depth preview component owning getter is missing.");
                }
                var source = getter(goId) as GameObject; var nativeTransform = getter(transformId) as Transform;
                var children = C.Items(transform, "m_Children").Select(pointer => Pointer(pointer)).ToArray();
                var node = new Node { GameObjectId = goId, TransformId = transformId, Parent = parent, Sibling = sibling,
                    Children = children.Length, Source = source, Transform = nativeTransform, Components = components,
                    Name = C.Get(go, "m_Name").AsString, Active = C.Get(go, "m_IsActive").AsBool,
                    Layer = Convert.ToInt32(C.Get(go, "m_Layer").AsObject), Position = Vector(C.Get(transform, "m_LocalPosition")),
                    Rotation = Rotation(C.Get(transform, "m_LocalRotation")), Scale = Vector(C.Get(transform, "m_LocalScale")) };
                Require(source && nativeTransform && source.transform == nativeTransform && nativeTransform.gameObject == source
                    && source.GetComponents<Component>().SequenceEqual(components), "Original depth preview lost its complete native component order.");
                int index = nodes.Count; nodes.Add(node);
                for (int at = 0; at < components.Length; at++)
                {
                    Require(components[at].gameObject == source, "Original depth preview component has another native GameObject.");
                    if (components[at] is MeshFilter filter)
                    {
                        var tree = Tree(ids[at], AssetClassID.MeshFilter); long mesh = Pointer(C.Get(tree, "m_Mesh"), true);
                        if (mesh != 0) Tree(mesh, AssetClassID.Mesh);
                        Require(filter.sharedMesh == (mesh == 0 ? null : getter(mesh) as Mesh), "Original depth preview MeshFilter differs from its stored Mesh.");
                        node.Filters.Add(new Filter { Component = at, Mesh = filter.sharedMesh });
                    }
                    if (!(components[at] is MeshRenderer renderer)) continue;
                    var stored = Tree(ids[at], AssetClassID.MeshRenderer);
                    var materials = C.Items(stored, "m_Materials").Select(pointer => Pointer(pointer, true)).Select(id => {
                        if (id == 0) return null;
                        Tree(id, AssetClassID.Material);
                        var value = getter(id) as Material;
                        Require(value, "Original preview stored Material getter is missing."); return value;
                    }).ToArray();
                    Require(renderer.sharedMaterials.SequenceEqual(materials) && !renderer.HasPropertyBlock()
                        && renderer.enabled == C.Get(stored, "m_Enabled").AsBool
                        && renderer.receiveShadows == (Convert.ToInt32(C.Get(stored, "m_ReceiveShadows").AsObject) != 0)
                        && (int)renderer.shadowCastingMode == Convert.ToInt32(C.Get(stored, "m_CastShadows").AsObject)
                        && renderer.renderingLayerMask == C.Get(stored, "m_RenderingLayerMask").AsUInt
                        && !renderer.additionalVertexStreams && !renderer.enlightenVertexStream && !renderer.isPartOfStaticBatch,
                        "Original depth preview requires unchanged complete native renderer arrays and authored state.");
                    node.Renderers.Add(new RendererState { Component = at, Materials = materials, Enabled = renderer.enabled,
                        Receive = renderer.receiveShadows, Cast = renderer.shadowCastingMode, Layers = renderer.renderingLayerMask,
                        ForceOff = renderer.forceRenderingOff, Probes = renderer.lightProbeUsage, Reflections = renderer.reflectionProbeUsage,
                        Anchor = renderer.probeAnchor, Proxy = renderer.lightProbeProxyVolumeOverride,
                        SortingLayer = renderer.sortingLayerID, SortingOrder = renderer.sortingOrder });
                    if (ids[at] == rendererId) { selectedNode = index; selectedComponent = at; }
                }
                for (int at = 0; at < children.Length; at++) Read(children[at], index, at, depth + 1);
            }
            Read(root, -1, 0, 0);
            Require(selectedNode >= 0 && selectedComponent >= 0, "Original depth renderer is outside the complete authored root.");
            var selected = nodes[selectedNode].Components[selectedComponent] as MeshRenderer;
            Require(selected && !selected.forceRenderingOff, "An already suppressed source renderer is not an authored manual-depth visibility witness.");
            var result = new PreviewOriginalOpaqueDepthPreviewSource(nodes.ToArray(), selectedNode, selectedComponent, selected);
            result.Validate(); return result;
        }

        internal void Validate()
        {
            foreach (var node in Nodes)
            {
                ValidateNode(node, node.Transform, node.Components, node.Parent < 0 ? null : Nodes[node.Parent].Transform);
                node.Source.GetComponents(node.Current);
                if (!node.Current.SequenceEqual(node.Components)) throw new NotSupportedException("Original preview source component membership changed.");
                foreach (var filter in node.Filters)
                    if (((MeshFilter)node.Components[filter.Component]).sharedMesh != filter.Mesh)
                        throw new NotSupportedException("Original preview source Mesh changed.");
                foreach (var renderer in node.Renderers) ValidateRenderer(renderer, (MeshRenderer)node.Components[renderer.Component], false, value => value);
            }
        }
        internal static void ValidateNode(Node node, Transform transform, Component[] components, Transform parent)
        {
            if (!transform || transform.parent != parent || transform.childCount != node.Children
                || transform.gameObject.name != node.Name || transform.gameObject.activeSelf != node.Active
                || transform.gameObject.layer != node.Layer || !transform.localPosition.Equals(node.Position)
                || !transform.localRotation.Equals(node.Rotation) || !transform.localScale.Equals(node.Scale)
                || components.Any(component => !component || component.gameObject != transform.gameObject))
                throw new NotSupportedException("Original depth preview changed a complete authored node or local hierarchy.");
            if (parent && transform.GetSiblingIndex() != node.Sibling)
                throw new NotSupportedException("Original depth preview changed authored sibling ordering.");
        }
        internal static void ValidateRenderer(RendererState source, MeshRenderer renderer, bool suppressed, Func<Object, Object> remap)
        {
            if (renderer) renderer.GetSharedMaterials(source.CurrentMaterials);
            if (!renderer || !source.CurrentMaterials.SequenceEqual(source.Materials) || renderer.HasPropertyBlock()
                || renderer.enabled != source.Enabled || renderer.receiveShadows != source.Receive
                || renderer.shadowCastingMode != (suppressed ? ShadowCastingMode.Off : source.Cast)
                || renderer.renderingLayerMask != source.Layers || renderer.forceRenderingOff != (suppressed || source.ForceOff)
                || renderer.lightProbeUsage != source.Probes || renderer.reflectionProbeUsage != source.Reflections
                || renderer.probeAnchor != remap(source.Anchor) || renderer.lightProbeProxyVolumeOverride != remap(source.Proxy)
                || renderer.sortingLayerID != source.SortingLayer || renderer.sortingOrder != source.SortingOrder
                || renderer.additionalVertexStreams || renderer.enlightenVertexStream || renderer.isPartOfStaticBatch)
                throw new NotSupportedException("Original depth preview changed complete renderer/Material state or its explicit automatic-draw suppression.");
        }
    }

    // Own the root before touching its components. All renderers are explicitly
    // suppressed while the placement parent is inactive, before scene exposure.
    internal sealed class PreviewOriginalOpaqueDepthPreview
    {
        private readonly PreviewOriginalOpaqueDepthPreviewSource source;
        private GameObject placement, root;
        private Transform[] transforms;
        private Component[][] components;
        private readonly Dictionary<Object, Object> remap = new Dictionary<Object, Object>();
        private readonly List<Component> current = new List<Component>();
        private Vector3 position;
        private Quaternion rotation;
        private bool active, retired, released, suppressionApplied;
        private readonly Func<Object, Object> remapper;
        internal MeshRenderer Renderer { get; private set; }
        internal GameObject Root => root;
        internal PreviewOriginalOpaqueDepthPreviewSource Source => source;
        internal PreviewOriginalOpaqueDepthPreview(PreviewOriginalOpaqueDepthPreviewSource source)
        { this.source = source ?? throw new ArgumentNullException(nameof(source)); remapper = Remap; }

        internal void Initialize(Vector3 position, Quaternion rotation)
        {
            if (placement || retired) throw new InvalidOperationException("Initialize the owned original preview once.");
            source.Validate(); RequirePose(position, rotation);
            placement = new GameObject("Controlled original depth placement");
            placement.SetActive(false); placement.hideFlags = HideFlags.HideAndDontSave;
            SetPose(position, rotation);
            root = Object.Instantiate(source.Nodes[0].Source, placement.transform, false);
            root.name = source.Nodes[0].Name;
            transforms = new Transform[source.Nodes.Length]; components = new Component[source.Nodes.Length][];
            for (int at = 0; at < source.Nodes.Length; at++)
            {
                var node = source.Nodes[at]; var transform = at == 0 ? root.transform : transforms[node.Parent].GetChild(node.Sibling);
                transforms[at] = transform; components[at] = transform.GetComponents<Component>();
                if (components[at].Length != node.Components.Length || !components[at].Select(value => value.GetType())
                    .SequenceEqual(node.Components.Select(value => value.GetType())))
                    throw new NotSupportedException("Object.Instantiate did not preserve the complete original component schema.");
                remap.Add(node.Source, transform.gameObject);
                for (int component = 0; component < node.Components.Length; component++) remap.Add(node.Components[component], components[at][component]);
                foreach (var state in node.Renderers)
                {
                    var renderer = (MeshRenderer)components[at][state.Component];
                    renderer.forceRenderingOff = true; renderer.shadowCastingMode = ShadowCastingMode.Off;
                }
            }
            Renderer = (MeshRenderer)components[source.SelectedNode][source.SelectedComponent];
            suppressionApplied = true; Validate();
        }
        internal void Activate()
        {
            Validate(); placement.SetActive(true); active = true; Validate();
        }
        internal void SetPose(Vector3 position, Quaternion rotation)
        {
            if (retired || !placement) throw new InvalidOperationException("Owned preview placement is unavailable.");
            RequirePose(position, rotation); placement.transform.SetPositionAndRotation(position, rotation);
            this.position = placement.transform.position; this.rotation = placement.transform.rotation;
            RequirePose(this.position, this.rotation);
        }
        private static void RequirePose(Vector3 position, Quaternion rotation)
        {
            bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) || !Finite(rotation.x) || !Finite(rotation.y)
                || !Finite(rotation.z) || !Finite(rotation.w) || !Finite(Quaternion.Dot(rotation, rotation)) || Quaternion.Dot(rotation, rotation) <= 0)
                throw new ArgumentException("Original depth preview placement requires a finite position and nonzero finite rotation.");
        }
        internal void Validate()
        {
            source.Validate();
            if (retired || !placement || !root || !suppressionApplied || placement.transform.parent || placement.activeSelf != active
                || !placement.transform.position.Equals(position) || !placement.transform.rotation.Equals(rotation)
                || !placement.transform.localScale.Equals(Vector3.one) || placement.transform.childCount != 1
                || placement.transform.GetChild(0) != root.transform || transforms.Length != source.Nodes.Length)
                throw new NotSupportedException("Original depth preview lost its exact owned placement/root or suppression receipt.");
            for (int at = 0; at < source.Nodes.Length; at++)
            {
                var node = source.Nodes[at]; var transform = transforms[at];
                PreviewOriginalOpaqueDepthPreviewSource.ValidateNode(node, transform, components[at], at == 0 ? placement.transform : transforms[node.Parent]);
                transform.GetComponents(current);
                if (!current.SequenceEqual(components[at])) throw new NotSupportedException("Original depth preview component identities changed.");
                foreach (var filter in node.Filters)
                    if (((MeshFilter)components[at][filter.Component]).sharedMesh != filter.Mesh)
                        throw new NotSupportedException("Original depth preview changed a shared original Mesh.");
                foreach (var renderer in node.Renderers)
                    PreviewOriginalOpaqueDepthPreviewSource.ValidateRenderer(renderer, (MeshRenderer)components[at][renderer.Component], true, remapper);
            }
            if (Renderer != components[source.SelectedNode][source.SelectedComponent])
                throw new NotSupportedException("Original depth preview lost its exact selected renderer correspondence.");
        }
        private Object Remap(Object value) => value && remap.TryGetValue(value, out var mapped) ? mapped : value;
        // Called only after the owner's complete current validation in the draw path.
        internal bool OwnsSuppressedRenderer(MeshRenderer renderer)
            => !retired && suppressionApplied && renderer && renderer == Renderer && active && renderer.forceRenderingOff
                && renderer.shadowCastingMode == ShadowCastingMode.Off && !source.SelectedSource.forceRenderingOff;
        internal void Close()
        {
            // A failed ownership check must close scene exposure before the next cull.
            // These remain explicit private overrides, never source-asset changes.
            if (components != null)
                foreach (var list in components)
                    if (list != null) foreach (var component in list)
                        if (component is MeshRenderer renderer && renderer)
                        { renderer.forceRenderingOff = true; renderer.shadowCastingMode = ShadowCastingMode.Off; }
            if (placement) placement.SetActive(false);
            if (root && (!placement || root.transform.parent != placement.transform)) root.SetActive(false);
            active = false;
        }
        internal void Retire()
        {
            if (retired) return;
            Close(); retired = true;
            if (transforms != null)
                foreach (var transform in transforms)
                    if (transform && (!root || !transform.IsChildOf(root.transform))) Object.Destroy(transform.gameObject);
            if (root) Object.Destroy(root);
            if (placement) Object.Destroy(placement);
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retired || placement || root || transforms != null && transforms.Any(transform => transform)) return false;
            transforms = null; components = null; remap.Clear(); current.Clear(); Renderer = null; released = true; return true;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["SourceRootGameObjectPathId"] = source.Nodes[0].GameObjectId, ["CompleteNodes"] = source.Nodes.Length,
            ["OwnedRootId"] = root ? root.GetInstanceID() : 0, ["OwnedRendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
            ["AllAutomaticRendererSubmissionsSuppressed"] = suppressionApplied, ["AuthoredForceRenderingOffParity"] = false,
            ["AuthoredCloneCastingParity"] = false, ["OwnedCloneShadowCastingMode"] = "Off",
            ["PrivateSuppressionOverride"] = true, ["ActivePlacement"] = active, ["Retired"] = retired, ["Released"] = released,
            ["NativeDepthOrReceivingQualified"] = false
        };
    }
}
