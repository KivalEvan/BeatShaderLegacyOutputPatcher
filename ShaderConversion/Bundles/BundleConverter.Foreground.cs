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
            internal IReadOnlyCollection<string> ForegroundPrefabs;
            internal IReadOnlyCollection<string> AdditionalForeground;
            internal bool HasForeground => ForegroundPrefabs?.Count > 0 || AdditionalForeground?.Count > 0;

            private sealed class ForegroundGroup
            {
                internal readonly Dictionary<long, AssetTypeValueField> Materials = new();
                internal readonly HashSet<long> Renderers = new();
                internal readonly HashSet<long> Owned = new();
                internal readonly HashSet<long> Other = new();

                internal bool RetainPrivate(bool requireAll)
                {
                    foreach (long id in Other)
                        if (Materials.Remove(id) && requireAll) return false;
                    Other.Clear();
                    return Materials.Count != 0 && Renderers.Count != 0;
                }
            }

            private ForegroundGroup legacyForeground, opaqueForeground;
            private int firstTransparentOwner = 5001;

            // The fallback still requires every original foreground material to be private.
            // The opaque draw list can isolate individual slots. Inspect both in one preload walk.
            internal void FindForeground(MemberSnapshot member, AssetTypeValueField archive,
                Dictionary<string, long> addresses, CancellationToken token)
            {
                var roots = new HashSet<long>();
                if (!Resolve(ForegroundPrefabs, roots)) return;
                var selected = new HashSet<long>();
                var legacy = roots.Count != 0 ? new ForegroundGroup() : null;
                HashSet<long> extra = null;
                ForegroundGroup ordered = null;
                if (AdditionalForeground != null && Prefix == null && Resolve(AdditionalForeground, extra = new HashSet<long>()))
                    ordered = new ForegroundGroup();
                if (legacy == null && ordered == null) return;

                var preload = Items(archive, "m_PreloadTable");
                foreach (var pair in Items(archive, "m_Container"))
                {
                    token.ThrowIfCancellationRequested();
                    var entry = Field(pair, "second");
                    var root = Field(entry, "asset");
                    long rootId = Number(root, "m_FileID") == 0 ? Number(root, "m_PathID") : 0;
                    bool original = roots.Contains(rootId);
                    bool additional = ordered != null && extra.Contains(rootId);
                    if ((original || additional) && !selected.Add(rootId))
                    {
                        if (original) return;
                        ordered = null;
                    }
                    if (member.Objects.TryGetValue(rootId, out var asset) && asset.Type == (int)AssetClassID.Material)
                    {
                        legacy?.Other.Add(rootId);
                        ordered?.Other.Add(rootId);
                    }
                    long start = Number(entry, "preloadIndex"), length = Number(entry, "preloadSize");
                    if (start < 0 || length < 0 || start > preload.Count - length) return;
                    for (int i = (int)start; i < start + length; ++i)
                    {
                        var ptr = preload[i];
                        if (Number(ptr, "m_FileID") != 0) continue;
                        long id = Number(ptr, "m_PathID");
                        if (!member.Objects.TryGetValue(id, out var obj)) continue;
                        if (obj.Type == (int)AssetClassID.Material)
                        {
                            if (original) legacy.Materials[id] = null;
                            else legacy?.Other.Add(id);
                            if (ordered == null) continue;
                            if (original || additional) ordered.Materials[id] = null;
                            else ordered.Other.Add(id);
                        }
                        else if (obj.Type == (int)AssetClassID.MeshRenderer)
                        {
                            if (original) legacy.Renderers.Add(id);
                            if (original || additional) ordered?.Renderers.Add(id);
                        }
                    }
                }
                if (legacy?.RetainPrivate(true) == true) legacyForeground = legacy;
                if (ordered?.RetainPrivate(false) == true) opaqueForeground = ordered;

                bool Resolve(IReadOnlyCollection<string> names, HashSet<long> ids)
                {
                    if (names == null) return true;
                    foreach (string name in names)
                    {
                        if (string.IsNullOrEmpty(name) || !addresses.TryGetValue(name, out long id) ||
                            !member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.GameObject) return false;
                        ids.Add(id);
                    }
                    return true;
                }
            }

            internal bool IsForegroundMaterial(long id) =>
                legacyForeground?.Materials.ContainsKey(id) == true || opaqueForeground?.Materials.ContainsKey(id) == true;

            internal void RecordForegroundMaterial(long id, AssetTypeValueField material)
            {
                if (legacyForeground == null && opaqueForeground?.Materials.ContainsKey(id) != true) return;
                var pointer = Field(material, "m_Shader");
                long shader = Number(pointer, "m_PathID");
                long custom = Number(material, "m_CustomRenderQueue");
                int queue = RenderQueue(custom, null);
                if (custom == -1 && Number(pointer, "m_FileID") == 0 && shader != 0)
                    queue = layers != null && layers.TryGetValue(shader, out var layer) ? layer.Queue : -1;
                if (queue < 0) legacyForeground = null;
                if (queue >= FirstTransparent) firstTransparentOwner = Math.Min(queue, firstTransparentOwner);
                Record(legacyForeground, id, material, queue);
                Record(opaqueForeground, id, material, queue);

                static void Record(ForegroundGroup group, long key, AssetTypeValueField mat, int q)
                {
                    if (group?.Materials.ContainsKey(key) != true) return;
                    if (q < 0 || q >= FirstTransparent) group.Materials.Remove(key);
                    else group.Materials[key] = mat;
                }
            }

            private static bool SingleSlot(AssetTypeValueField renderer, string pointer, string path) =>
                renderer != null && pointer == "Material" && path == "/m_Materials/Array/0" &&
                Items(renderer, "m_Materials").Count == 1 && Number(renderer, "m_SortingLayerID") == 0 &&
                Number(renderer, "m_SortingOrder") == 0 &&
                (renderer["m_RendererPriority"].IsDummy || Number(renderer, "m_RendererPriority") == 0) &&
                Number(Field(renderer, "m_StaticBatchInfo"), "subMeshCount") == 0;

            internal void ObserveForegroundOwner(AssetClassID type, long material, string pointer, string path, long id,
                AssetTypeValueField renderer)
            {
                bool single = type == AssetClassID.MeshRenderer && SingleSlot(renderer, pointer, path);
                if (legacyForeground?.Materials.ContainsKey(material) == true)
                {
                    if (single && legacyForeground.Renderers.Contains(id)) legacyForeground.Owned.Add(material);
                    else legacyForeground = null;
                }
                if (opaqueForeground?.Materials.ContainsKey(material) == true)
                {
                    if (single && opaqueForeground.Renderers.Contains(id)) opaqueForeground.Owned.Add(material);
                    else opaqueForeground.Materials.Remove(material);
                }
            }

            private void TryAppendForeground(AssetsManager manager, AssetsFileInstance assets, CancellationToken token)
            {
                var foreground = legacyForeground.Materials;
                if (legacyForeground.Owned.Count != foreground.Count || foreground.Count == 0) return;
                int last = 0;
                foreach (int queue in earlyReaders.Keys) last = queue;
                var extra = new SortedDictionary<int, List<(long, AssetTypeValueField)>>();
                foreach (var pair in foreground)
                {
                    token.ThrowIfCancellationRequested();
                    var material = pair.Value;
                    if (material == null || Items(material, "disabledShaderPasses").Count != 0 ||
                        Items(material, "stringTagMap").Count != 0) return;
                    var pointer = Field(material, "m_Shader");
                    long id = Number(pointer, "m_PathID");
                    if (Number(pointer, "m_FileID") != 0 || records.ContainsKey(id) ||
                        layers == null || !layers.TryGetValue(id, out var layer)) return;
                    var shader = manager.GetBaseField(assets, assets.file.GetAssetInfo(id));
                    var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                    if (subs.Count != 1) return;
                    long custom = Number(material, "m_CustomRenderQueue");
                    int queue = custom == -1 ? layer.Queue : RenderQueue(custom, null);
                    var passes = Items(subs[0], "m_Passes");
                    if (queue <= last || passes.Count != 1 || Number(passes[0], "m_Type") != 0 ||
                        Number(passes[0], "m_ProgramMask") != 6 || !HasIndependentColorInputs(passes[0]) ||
                        !DirectionalLightingPlan.HasResolvedDepthWritingState(material, passes[0], alphaBlend: false)) return;
                    if (!extra.TryGetValue(queue, out var group))
                        extra.Add(queue, group = new List<(long, AssetTypeValueField)>());
                    group.Add((pair.Key, material));
                }
                if (earlyReaders.Count + extra.Count > Math.Min(firstTransparentOwner, firstLateReader) - FirstTransparent) return;
                foreach (var pair in extra) earlyReaders.Add(pair.Key, pair.Value);
            }
        }
    }
}
