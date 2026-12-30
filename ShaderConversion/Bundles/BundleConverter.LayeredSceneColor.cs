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
            private Dictionary<long, (int Queue, bool Alpha, bool Additive)> layers;
            private bool hasAlpha;
            private HashSet<(long Material, long Renderer)> layerOwners;

            // One ambiguous owner invalidates its stack, not other prefab lifetimes.
            private sealed class LayerGroup
            {
                internal long Reader;
                internal readonly Dictionary<long, PrefixSlot> Slots = new();
                internal readonly HashSet<(long Material, long Renderer)> Owners = new();
                internal bool Rejected;
            }

            private Dictionary<long, LayerGroup> linked;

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
                    bool single = canProduce && passes.Count == 1;
                    bool alpha = single && IsLayerProducer(passes[0]);
                    bool additive = single && !alpha && HasLayerBlend(passes[0], 1);
                    (layers ??= new()).Add(id, (RenderQueue(-1, Tag(sub, "Queue")), alpha, additive));
                    hasAlpha |= alpha;
                }
                catch (UnsupportedShaderException) { } // Unknown state cannot establish a layer.
            }

            // Only an ordered pair establishes the route. A tied stack can follow
            // that same route, but cannot by itself establish which draw comes first.
            internal void FindLayers(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member, AssetTypeValueField archive,
                Dictionary<string, long> addresses, Func<string, string> background, CancellationToken token)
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
                    if (pair.Value != 0 && (Type(pair.Value) == AssetClassID.Material ||
                        background != null && Type(pair.Value) == AssetClassID.GameObject))
                        names[pair.Value] = names.ContainsKey(pair.Value) ? null : pair.Key;

                var candidates = new List<LayerSlot>();
                var slots = new List<LayerSlot>();
                var components = new Dictionary<long, AssetTypeValueField>();
                List<(string Address, LayerSlot Reader)> separateReaders = null;
                List<(LayerSlot Reader, LayerSlot[] Stack)> ordered = null;
                string witnessName = null;
                int witnessQueue = 0;
                (long Mesh, long Shader, long Layer, int Queue) route = default;
                var entries = Items(archive, "m_Container");
                foreach (var pair in entries)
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
                    try { Inspect((int)start, end, Local(Field(entry, "asset")), null); }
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
                if (ordered != null)
                    foreach (var (readerSlot, stack) in ordered)
                    {
                        if (readerSlot.Layer != route.Layer || readerSlot.Queue != witnessQueue) continue;
                        bool match = true;
                        foreach (var slot in stack)
                            if (slot.Shader != shell && (slot.Mesh, slot.Shader, slot.Layer, slot.Queue) != route)
                                match = false;
                        if (match) Link(readerSlot, stack);
                    }
                if (separateReaders != null)
                    foreach (var (address, slot) in separateReaders)
                    {
                        token.ThrowIfCancellationRequested();
                        if (slot.Layer != route.Layer || slot.Queue != route.Queue) continue;
                        string earlier = background(address);
                        if (string.IsNullOrEmpty(earlier) || !addresses.TryGetValue(earlier, out long root) ||
                            Type(root) != AssetClassID.GameObject || root == addresses[address] ||
                            !names.TryGetValue(root, out string name) || name != earlier ||
                            slot.Name == witnessName) continue;
                        foreach (var pair in entries)
                        {
                            if (Text(pair, "first") != earlier) continue;
                            var entry = Field(pair, "second");
                            int start = (int)Number(entry, "preloadIndex");
                            // All prefab ranges were checked above. An inconclusive extension
                            // must leave the independently proven sibling stack intact.
                            try { Inspect(start, start + (int)Number(entry, "preloadSize"), root, slot); }
                            catch (UnsupportedShaderException) { }
                            break;
                        }
                    }
                if (linked != null) CheckPreloads();
                string first = group[group.Count - 1];
                group.RemoveAt(group.Count - 1);
                Prefix = new OpaqueColorPrefix(first, witnessName, group.ToArray());

                long Local(AssetTypeValueField ptr) => Number(ptr, "m_FileID") == 0 ? Number(ptr, "m_PathID") : 0;
                AssetClassID Type(long id) => member.Objects.TryGetValue(id, out var obj) ? (AssetClassID)obj.Type : default;
                AssetTypeValueField Read(long id)
                {
                    if (components.TryGetValue(id, out var value)) return value;
                    value = manager.GetBaseField(assets, assets.file.GetAssetInfo(id));
                    if (Type(id) != AssetClassID.Mesh) components.Add(id, value);
                    return value;
                }

                static bool AtOrigin(AssetTypeValueField vector) =>
                    Field(vector, "x").AsFloat == 0 && Field(vector, "y").AsFloat == 0 && Field(vector, "z").AsFloat == 0;

                void Inspect(int start, int end, long root, LayerSlot? linkedReader)
                {
                    bool extending = linkedReader.HasValue;
                    List<long> particles = null;
                    bool multiple = false;
                    components.Clear();
                    slots.Clear();
                    int before = 5001, readerIndex = -1, meshes = 0;
                    for (int i = start; i < end; ++i)
                    {
                        long id = Local(preload[i]);
                        switch (Type(id))
                        {
                            case AssetClassID.MeshRenderer: break;
                            case AssetClassID.ParticleSystemRenderer:
                                if (extending) return;
                                (particles ??= new()).Add(id);
                                continue;
                            case AssetClassID.SkinnedMeshRenderer:
                            case AssetClassID.SpriteRenderer: case AssetClassID.LineRenderer: case AssetClassID.TrailRenderer:
                            case AssetClassID.BillboardRenderer: case AssetClassID.TilemapRenderer:
                            case AssetClassID.CanvasRenderer: case AssetClassID.SpriteMask: case AssetClassID.SortingGroup:
                                return;
                            default: continue;
                        }
                        ++meshes;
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
                        if (extending && (shader != route.Shader || queue != route.Queue || materials.Count != 1)) return;
                        if (shader == shell || extending)
                        {
                            if (Items(material, "disabledShaderPasses").Count != 0 ||
                                Items(material, "stringTagMap").Count != 0 || Field(material, "m_EnableInstancingVariants").AsBool) return;
                            if (extending && !OrdinaryMesh(renderer)) return;
                            if (shader == shell)
                            {
                                if (readerIndex < 0) readerIndex = slots.Count;
                                else if (slots[readerIndex].Name != name) return;
                                else multiple = true;
                            }
                        }
                        long owner = Local(Field(renderer, "m_GameObject"));
                        if (Type(owner) != AssetClassID.GameObject) return;
                        var game = Read(owner);
                        long mesh = 0, parent = 0;
                        bool attached = false, centered = false, hasMesh = false;
                        foreach (var c in Items(game, "m_Component"))
                        {
                            long component = Local(Field(c, "component"));
                            if (component == id) attached = true;
                            var type = Type(component);
                            if (type is not (AssetClassID.Transform or AssetClassID.MeshFilter)) continue;
                            var value = Read(component);
                            if (Local(Field(value, "m_GameObject")) != owner) return;
                            if (type == AssetClassID.MeshFilter)
                            {
                                var pointer = Field(value, "m_Mesh");
                                mesh = Local(pointer);
                                if (extending)
                                {
                                    if (hasMesh || !KnownMesh(pointer)) return;
                                    hasMesh = true;
                                }
                            }
                            else
                            {
                                parent = Local(Field(value, "m_Father"));
                                centered = AtOrigin(Field(value, "m_LocalPosition"));
                            }
                        }
                        if (!attached || extending && (!hasMesh || Number(game, "m_Layer") != route.Layer ||
                            !UnderRoot(parent, root))) return;
                        slots.Add(new LayerSlot { Shader = shader, Queue = queue, Mesh = mesh, Parent = parent,
                            Layer = Number(game, "m_Layer"), Name = name, Renderer = id, Centered = centered });
                    }
                    if (linkedReader is LayerSlot isolated)
                    {
                        if (slots.Count != 0 && CompleteHierarchy(start, end, root)) Link(isolated, slots);
                        return;
                    }
                    if (readerIndex < 0) return;
                    var readerSlot = slots[readerIndex];
                    if (Type(readerSlot.Mesh) != AssetClassID.Mesh || Type(readerSlot.Parent) != AssetClassID.Transform) return;
                    if (multiple)
                    {
                        // One material can refract through several different meshes. The
                        // queue orders the whole group, but only a separate pair can prove
                        // which producer route and which reader queue are eligible.
                        if (before >= readerSlot.Queue || !names.TryGetValue(root, out var key) ||
                            string.IsNullOrEmpty(key) || !CompleteHierarchy(start, end, root)) return;
                        foreach (var slot in slots)
                            if (slot.Layer != readerSlot.Layer || Type(slot.Mesh) != AssetClassID.Mesh ||
                                !UnderRoot(slot.Parent, root) || !OrdinaryMesh(Read(slot.Renderer)) ||
                                slot.Shader != shell && slot.Queue != before) return;
                        if (particles != null)
                            foreach (long id in particles)
                                if (!IndependentParticles(id, root, readerSlot.Layer, before)) return;
                        (ordered ??= new()).Add((readerSlot, slots.ToArray()));
                        return;
                    }
                    if (particles != null) return;
                    if (meshes == 1 && background != null && names.TryGetValue(root, out string address) &&
                        !string.IsNullOrEmpty(address) && UnderRoot(readerSlot.Parent, root) && OrdinaryMesh(Read(readerSlot.Renderer)) &&
                        CompleteHierarchy(start, end, root))
                    {
                        (separateReaders ??= new()).Add((address, readerSlot));
                        return;
                    }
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
                    if (slots.Count == 2) (witnessName, witnessQueue) = (readerSlot.Name, readerSlot.Queue);
                }

                // Preloads are not authoritative renderer lists. Check closure
                // through the actual hierarchy before moving a whole queue.
                bool CompleteHierarchy(int start, int end, long root)
                {
                    var items = new HashSet<long>();
                    for (int i = start; i < end; ++i)
                    {
                        long id = Local(preload[i]);
                        if (id != 0) items.Add(id);
                    }
                    if (!items.Contains(root)) return false;
                    var children = new HashSet<long>();
                    int transforms = 0;
                    foreach (long id in items)
                    {
                        switch (Type(id))
                        {
                            case AssetClassID.GameObject:
                                foreach (var slot in Items(Read(id), "m_Component"))
                                    if (!items.Contains(Local(Field(slot, "component")))) return false;
                                break;
                            case AssetClassID.Transform:
                                ++transforms;
                                var transform = Read(id);
                                long owner = Local(Field(transform, "m_GameObject"));
                                if (!items.Contains(owner) || (owner == root) != (Local(Field(transform, "m_Father")) == 0)) return false;
                                foreach (var child in Items(transform, "m_Children"))
                                {
                                    long childId = Local(child);
                                    if (!items.Contains(childId) || Type(childId) != AssetClassID.Transform ||
                                        !children.Add(childId) || Local(Field(Read(childId), "m_Father")) != id) return false;
                                }
                                break;
                            case AssetClassID.MeshFilter:
                                var mesh = Field(Read(id), "m_Mesh");
                                if (!KnownMesh(mesh) || Number(mesh, "m_FileID") == 0 && !items.Contains(Local(mesh))) return false;
                                break;
                            case AssetClassID.MeshRenderer:
                            case AssetClassID.ParticleSystemRenderer:
                                foreach (var ptr in Items(Read(id), "m_Materials"))
                                {
                                    long mat = Local(ptr);
                                    if (Type(mat) != AssetClassID.Material || !items.Contains(mat) ||
                                        !items.Contains(Local(Field(Read(mat), "m_Shader")))) return false;
                                }
                                break;
                        }
                    }
                    return transforms == children.Count + 1;
                }

                // These particles stay on the native transparent path, including
                // their depth input. Their contribution to refraction is approximate.
                bool IndependentParticles(long id, long root, long layer, int queue)
                {
                    var renderer = Read(id);
                    var materials = Items(renderer, "m_Materials");
                    if (materials.Count == 0 || !UnsortedRenderer(renderer)) return false;
                    long owner = Local(Field(renderer, "m_GameObject"));
                    if (Type(owner) != AssetClassID.GameObject) return false;
                    var game = Read(owner);
                    if (Number(game, "m_Layer") != layer) return false;
                    bool attached = false, child = false;
                    foreach (var component in Items(game, "m_Component"))
                    {
                        long part = Local(Field(component, "component"));
                        if (part == id) attached = true;
                        if (Type(part) == AssetClassID.Transform)
                        {
                            var transform = Read(part);
                            if (Local(Field(transform, "m_GameObject")) != owner) return false;
                            child = UnderRoot(Local(Field(transform, "m_Father")), root);
                        }
                    }
                    if (!attached || !child) return false;
                    foreach (var pointer in materials)
                    {
                        long mat = Local(pointer);
                        if (Type(mat) != AssetClassID.Material) return false;
                        var value = Read(mat);
                        long shader = Local(Field(value, "m_Shader"));
                        if (!layers.TryGetValue(shader, out var state) || !state.Additive ||
                            Items(value, "stringTagMap").Count != 0 || Items(value, "disabledShaderPasses").Count != 0)
                            return false;
                        long custom = Number(value, "m_CustomRenderQueue");
                        if ((custom == -1 ? state.Queue : custom) != queue) return false;
                    }
                    return true;
                }

                void Link(LayerSlot readerSlot, IReadOnlyList<LayerSlot> stack)
                {
                    var link = new LayerGroup { Reader = addresses[readerSlot.Name] };
                    Add(readerSlot);
                    foreach (var slot in stack)
                        if (slot.Renderer != readerSlot.Renderer) Add(slot);
                    linked ??= new();
                    foreach (long mat in link.Slots.Keys)
                    {
                        if (linked.TryGetValue(mat, out var other)) link.Rejected = other.Rejected = true;
                        else linked.Add(mat, link);
                    }

                    void Add(LayerSlot slot)
                    {
                        long mat = addresses[slot.Name];
                        if (!link.Owners.Add((mat, slot.Renderer))) link.Rejected = true;
                        if (!link.Slots.ContainsKey(mat)) link.Slots.Add(mat, new PrefixSlot());
                    }
                }

                // The final archive edit checks all producer preloads together.
                // Reject incomplete groups independently, including their unmodified
                // reader, before they can invalidate that shared edit.
                void CheckPreloads()
                {
                    var seen = new HashSet<long>();
                    for (int i = 0; i <= entries.Count; ++i)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = i == entries.Count ? Field(archive, "m_MainAsset") : Field(entries[i], "second");
                        long start = Number(entry, "preloadIndex"), size = Number(entry, "preloadSize");
                        if (start < 0 || size < 0 || start > preload.Count - size) { linked = null; return; }
                        seen.Clear();
                        int end = (int)(start + size);
                        for (int row = (int)start; row < end; ++row) seen.Add(Local(preload[row]));
                        long asset = Local(Field(entry, "asset"));
                        if (linked.TryGetValue(asset, out var direct) && !seen.Contains(asset)) direct.Rejected = true;
                        foreach (long id in seen)
                            if (linked.TryGetValue(id, out var link) && !seen.Contains(id == link.Reader ? shell : route.Shader))
                                link.Rejected = true;
                    }
                }

                bool UnderRoot(long parent, long root)
                {
                    // Do not trust a preload range as an ownership claim. Bound malformed cycles.
                    for (int i = 0; i < member.Objects.Count && Type(parent) == AssetClassID.Transform; ++i)
                    {
                        var value = Read(parent);
                        if (Local(Field(value, "m_GameObject")) == root) return true;
                        parent = Local(Field(value, "m_Father"));
                    }
                    return false;
                }

                bool KnownMesh(AssetTypeValueField pointer)
                {
                    long file = Number(pointer, "m_FileID");
                    return file == 0 ? Type(Local(pointer)) == AssetClassID.Mesh :
                        Number(pointer, "m_PathID") != 0 && file > 0 &&
                        file == DirectionalLightingPlan.FindDefaultResources(assets.file);
                }
            }
        }
    }
}
