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
            private Dictionary<long, AssetTypeValueField> foreground;
            private HashSet<long> foregroundRenderers, ownedForeground;
            private int firstTransparentOwner = 5001;

            // The caller knows which prefabs stay in front of the scene. Prove the
            // selected materials are private using both preloads and actual PPtrs.
            internal void FindForeground(MemberSnapshot member, AssetTypeValueField archive,
                Dictionary<string, long> addresses, CancellationToken token)
            {
                var roots = new HashSet<long>();
                foreach (string address in ForegroundPrefabs)
                {
                    if (string.IsNullOrEmpty(address) || !addresses.TryGetValue(address, out long id) ||
                        !member.Objects.TryGetValue(id, out var obj) || obj.Type != (int)AssetClassID.GameObject) return;
                    roots.Add(id);
                }
                var preload = Items(archive, "m_PreloadTable");
                var candidates = new Dictionary<long, AssetTypeValueField>();
                var renderers = new HashSet<long>();
                var other = new HashSet<long>();
                var selectedRoots = new HashSet<long>();
                foreach (var pair in Items(archive, "m_Container"))
                {
                    token.ThrowIfCancellationRequested();
                    var entry = Field(pair, "second");
                    var root = Field(entry, "asset");
                    long rootId = Number(root, "m_FileID") == 0 ? Number(root, "m_PathID") : 0;
                    bool selected = roots.Contains(rootId);
                    if (selected && !selectedRoots.Add(rootId)) return;
                    // A separately addressable material can be animated independently.
                    if (member.Objects.TryGetValue(rootId, out var asset) && asset.Type == (int)AssetClassID.Material)
                        other.Add(rootId);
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
                            if (selected) candidates[id] = null;
                            else other.Add(id);
                        }
                        else if (selected && obj.Type == (int)AssetClassID.MeshRenderer) renderers.Add(id);
                    }
                }
                if (candidates.Count == 0 || renderers.Count == 0) return;
                foreach (long id in candidates.Keys)
                    if (other.Contains(id)) return;
                foreground = candidates;
                foregroundRenderers = renderers;
                ownedForeground = new HashSet<long>();
            }

            internal bool IsForegroundMaterial(long id) => foreground != null && foreground.ContainsKey(id);

            internal void RecordForegroundMaterial(long id, AssetTypeValueField material)
            {
                if (foreground == null) return;
                var pointer = Field(material, "m_Shader");
                long shader = Number(pointer, "m_PathID");
                long custom = Number(material, "m_CustomRenderQueue");
                int queue = RenderQueue(custom, null);
                if (custom == -1 && Number(pointer, "m_FileID") == 0 && shader != 0)
                {
                    // A shader tag can occupy the proposed queue even when the
                    // material has no override. Do not overwrite an unknown order.
                    queue = layers != null && layers.TryGetValue(shader, out var layer) ? layer.Queue : -1;
                }
                if (queue < 0) { foreground = null; return; }
                if (queue >= FirstTransparent) firstTransparentOwner = Math.Min(queue, firstTransparentOwner);
                if (!foreground.ContainsKey(id)) return;
                if (queue >= FirstTransparent) foreground.Remove(id);
                else foreground[id] = material;
            }

            internal void ObserveForegroundOwner(AssetClassID type, long material, string pointer, string path, long id,
                AssetTypeValueField renderer)
            {
                if (type != AssetClassID.MeshRenderer || !foregroundRenderers.Contains(id) ||
                    pointer != "Material" || path != "/m_Materials/Array/0" || Items(renderer, "m_Materials").Count != 1 ||
                    Number(renderer, "m_SortingLayerID") != 0 || Number(renderer, "m_SortingOrder") != 0 ||
                    !renderer["m_RendererPriority"].IsDummy && Number(renderer, "m_RendererPriority") != 0 ||
                    Number(Field(renderer, "m_StaticBatchInfo"), "subMeshCount") != 0)
                    foreground = null;
                else ownedForeground.Add(material);
            }

            private void TryAppendForeground(AssetsManager manager, AssetsFileInstance assets, CancellationToken token)
            {
                if (ownedForeground.Count != foreground.Count || foreground.Count == 0) return;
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
