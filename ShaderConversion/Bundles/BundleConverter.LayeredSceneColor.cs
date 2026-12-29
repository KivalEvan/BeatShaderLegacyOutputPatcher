using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class SceneColorPlan
        {
            internal bool DiscoverLayers;
            private Dictionary<long, (int Queue, bool Alpha)> layers;
            private bool hasAlpha;
            private HashSet<(long Material, long Renderer)> layerOwners;

            private struct LayerSlot
            {
                internal long Shader, Mesh, Parent, Layer, Renderer;
                internal int Queue;
                internal string Name;
                internal bool Centered;
            }

            private void ObserveLayerShader(long id, AssetTypeValueField sub, bool canProduce)
            {
                try
                {
                    var passes = Items(sub, "m_Passes");
                    bool alpha = canProduce && passes.Count == 1 && IsLayerProducer(passes[0]);
                    (layers ??= new()).Add(id, (RenderQueue(-1, Tag(sub, "Queue")), alpha));
                    hasAlpha |= alpha;
                }
                catch (UnsupportedShaderException) { } // Unknown state cannot establish a layer.
            }

            // Only an ordered pair establishes the route. A tied stack can follow
            // that same route, but cannot by itself establish which draw comes first.
            internal void FindLayers(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member, AssetTypeValueField archive,
                Dictionary<string, long> addresses, CancellationToken token)
            {
                if (archive == null || !hasAlpha || member.Endianness || assets.file.GetAssetsOfType(AssetClassID.Camera).Count != 0) return;
                long shell = 0;
                foreach (var capture in records.Values)
                {
                    if (!capture.Reader) continue;
                    if (shell != 0 || capture.Unnamed || capture.Index != 0 || capture.Passes.Children.Count != 2) return;
                    shell = capture.Id;
                }
                if (shell == 0) return;
                var preload = Items(archive, "m_PreloadTable");
                var names = new Dictionary<long, string>();
                foreach (var pair in addresses)
                    if (pair.Value != 0 && Type(pair.Value) == AssetClassID.Material)
                        names[pair.Value] = names.ContainsKey(pair.Value) ? null : pair.Key;

                var candidates = new List<LayerSlot>();
                var slots = new List<LayerSlot>();
                string witnessName = null;
                (long Mesh, long Shader, long Layer, int Queue) route = default;
                foreach (var pair in Items(archive, "m_Container"))
                {
                    token.ThrowIfCancellationRequested();
                    var entry = Field(pair, "second");
                    if (Type(Local(Field(entry, "asset"))) != AssetClassID.GameObject) continue;
                    long start = Number(entry, "preloadIndex"), count = Number(entry, "preloadSize");
                    if (start < 0 || count < 1 || start > preload.Count - count) return;
                    int end = (int)(start + count);
                    int i = (int)start;
                    while (i < end && Local(preload[i]) != shell) ++i;
                    if (i == end) continue;
                    try { Inspect((int)start, end, Local(Field(entry, "asset"))); }
                    catch (UnsupportedShaderException) { return; }
                }
                if (!DiscoverLayers || witnessName == null) return;
                var group = new List<string>();
                layerOwners = new();
                foreach (var slot in candidates)
                {
                    if ((slot.Mesh, slot.Shader, slot.Layer, slot.Queue) != route) continue;
                    if (!layerOwners.Add((addresses[slot.Name], slot.Renderer))) return;
                    if (!group.Contains(slot.Name)) group.Add(slot.Name);
                }
                if (group.Count == 0) return;
                string first = group[group.Count - 1];
                group.RemoveAt(group.Count - 1);
                Prefix = new OpaqueColorPrefix(first, witnessName, group.ToArray());

                long Local(AssetTypeValueField ptr) => Number(ptr, "m_FileID") == 0 ? Number(ptr, "m_PathID") : 0;
                AssetClassID Type(long id) => member.Objects.TryGetValue(id, out var obj) ? (AssetClassID)obj.Type : default;
                AssetTypeValueField Read(long id) => manager.GetBaseField(assets, assets.file.GetAssetInfo(id));

                static bool AtOrigin(AssetTypeValueField vector) =>
                    Field(vector, "x").AsFloat == 0 && Field(vector, "y").AsFloat == 0 && Field(vector, "z").AsFloat == 0;

                void Inspect(int start, int end, long root)
                {
                    slots.Clear();
                    int before = 5001, readerIndex = -1;
                    for (int i = start; i < end; ++i)
                    {
                        long id = Local(preload[i]);
                        switch (Type(id))
                        {
                            case AssetClassID.MeshRenderer: break;
                            case AssetClassID.ParticleSystemRenderer: case AssetClassID.SkinnedMeshRenderer:
                            case AssetClassID.SpriteRenderer: case AssetClassID.LineRenderer: case AssetClassID.TrailRenderer:
                            case AssetClassID.BillboardRenderer: case AssetClassID.TilemapRenderer:
                            case AssetClassID.CanvasRenderer: case AssetClassID.SpriteMask: case AssetClassID.SortingGroup:
                                return;
                            default: continue;
                        }
                        var renderer = Read(id);
                        var materials = Items(renderer, "m_Materials");
                        int queue = -1;
                        AssetTypeValueField material = null;
                        long mat = 0, shader = 0;
                        foreach (var pointer in materials)
                        {
                            long candidate = Local(pointer);
                            if (Type(candidate) != AssetClassID.Material) return;
                            var source = Read(candidate);
                            long shaderId = Local(Field(source, "m_Shader"));
                            if (!layers.TryGetValue(shaderId, out var state)) return;
                            long custom = Number(source, "m_CustomRenderQueue");
                            int order = custom == -1 ? state.Queue : RenderQueue(custom, null);
                            if (order < 0) return;
                            if (order < FirstTransparent) continue;
                            if (queue >= 0 || shaderId == shell && materials.Count != 1) return;
                            queue = order;
                            shader = shaderId;
                            mat = candidate;
                            material = source;
                        }
                        if (queue < 0) continue;
                        if (!Field(renderer, "m_Enabled").AsBool || Number(renderer, "m_SortingLayerID") != 0 ||
                            Number(renderer, "m_SortingOrder") != 0 || !names.TryGetValue(mat, out var name) ||
                            string.IsNullOrEmpty(name)) return;
                        before = Math.Min(before, queue);
                        if (shader == shell)
                        {
                            if (readerIndex >= 0 || Items(material, "disabledShaderPasses").Count != 0 ||
                                Items(material, "stringTagMap").Count != 0 || Field(material, "m_EnableInstancingVariants").AsBool) return;
                            readerIndex = slots.Count;
                        }
                        long owner = Local(Field(renderer, "m_GameObject"));
                        if (Type(owner) != AssetClassID.GameObject) return;
                        var game = Read(owner);
                        long mesh = 0, parent = 0;
                        bool attached = false, centered = false;
                        foreach (var c in Items(game, "m_Component"))
                        {
                            long component = Local(Field(c, "component"));
                            if (component == id) attached = true;
                            var type = Type(component);
                            if (type is not (AssetClassID.Transform or AssetClassID.MeshFilter)) continue;
                            var value = Read(component);
                            if (Local(Field(value, "m_GameObject")) != owner) return;
                            if (type == AssetClassID.MeshFilter) mesh = Local(Field(value, "m_Mesh"));
                            else
                            {
                                parent = Local(Field(value, "m_Father"));
                                centered = AtOrigin(Field(value, "m_LocalPosition"));
                            }
                        }
                        if (!attached) return;
                        slots.Add(new LayerSlot { Shader = shader, Queue = queue, Mesh = mesh, Parent = parent,
                            Layer = Number(game, "m_Layer"), Name = name, Renderer = id, Centered = centered });
                    }
                    if (readerIndex < 0) return;
                    var readerSlot = slots[readerIndex];
                    if (Type(readerSlot.Mesh) != AssetClassID.Mesh || Type(readerSlot.Parent) != AssetClassID.Transform) return;
                    if (before == readerSlot.Queue)
                    {
                        // Equal queues do not imply an order. Require an entire concentric
                        // stack with the same producer shader, under one prefab root.
                        long producer = 0;
                        foreach (var slot in slots)
                        {
                            if (slot.Queue != before || slot.Layer != readerSlot.Layer || slot.Mesh != readerSlot.Mesh ||
                                !slot.Centered || Type(slot.Parent) != AssetClassID.Transform) return;
                            var parent = Read(slot.Parent);
                            if (Local(Field(parent, "m_GameObject")) != root)
                            {
                                long ancestor = Local(Field(parent, "m_Father"));
                                if (!AtOrigin(Field(parent, "m_LocalPosition")) || Type(ancestor) != AssetClassID.Transform ||
                                    Local(Field(Read(ancestor), "m_GameObject")) != root) return;
                            }
                            if (slot.Shader == shell) continue;
                            if (!layers[slot.Shader].Alpha || producer != 0 && slot.Shader != producer) return;
                            producer = slot.Shader;
                        }
                        // Scaling the same off-centre mesh can reverse distance sorting.
                        if (producer == 0 || !AtOrigin(Field(Field(Read(readerSlot.Mesh), "m_LocalAABB"), "m_Center"))) return;
                        foreach (var slot in slots)
                            if (slot.Shader == producer) candidates.Add(slot);
                        return;
                    }
                    // Take the whole first queue or none. A split stack of alpha siblings
                    // cannot be reconstructed by one copy. Later independent draws stay put.
                    foreach (var slot in slots)
                    {
                        bool sibling = slot.Parent == readerSlot.Parent && slot.Mesh == readerSlot.Mesh &&
                            slot.Layer == readerSlot.Layer && layers[slot.Shader].Alpha;
                        if (sibling != (slot.Queue == before)) return;
                    }
                    foreach (var slot in slots)
                    {
                        if (slot.Queue != before) continue;
                        var key = (slot.Mesh, slot.Shader, slot.Layer, before);
                        if (route != default && key != route)
                        {
                            DiscoverLayers = false;
                            return;
                        }
                        route = key;
                        candidates.Add(slot);
                    }
                    if (slots.Count == 2) witnessName = readerSlot.Name;
                }
            }
        }
    }
}
