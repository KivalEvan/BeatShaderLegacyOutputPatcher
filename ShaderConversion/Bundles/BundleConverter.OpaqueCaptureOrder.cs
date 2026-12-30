using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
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
            private bool pendingOpaqueOrder;
            private HashSet<long> readerOwners;

            internal bool TracksOpaqueReader(long shader) =>
                opaqueForeground != null && records.TryGetValue(shader, out var c) && c.Early;

            internal void ObserveOpaqueOwner(long material, string pointer, string path, AssetTypeValueField renderer)
            {
                if (!SingleSlot(renderer, pointer, path)) opaqueForeground = null;
                else (readerOwners ??= new HashSet<long>()).Add(material);
            }

            // Run after the regular shader plans. Retain the legacy plan in full if a reader
            // would have to draw in two lists or we cannot isolate any foreground material.
            internal void FinishOpaqueOrder(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                StereoBlitResult result, byte[] source, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (!pendingOpaqueOrder) return;
                if (TryOrderOpaque(manager, assets, member, source, commit, token))
                    result.RequiredInputs |= StereoRenderingInputs.OpaqueCaptureOrder;
                else DeferQueues(manager, assets, member, result, token);
                foreach (var c in records.Values)
                    if (c.Early) commit(assets.file.GetAssetInfo(c.Id), c.Shader);
            }

            private sealed class OpaqueGroup
            {
                internal AssetTypeValueField Shader, Pass;
                internal readonly List<long> Materials = new();
                internal long Derived;
            }

            private bool TryOrderOpaque(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                byte[] source, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                var file = assets.file;
                var roots = file.GetAssetsOfType(AssetClassID.AssetBundle);
                if (roots.Count != 1 || roots[0].Replacer != null) return false;
                var readers = new List<AssetTypeValueField>();
                var selected = new SortedDictionary<long, OpaqueGroup>();
                AssetTypeValueField archive;
                try
                {
                    int last = 0, readerCount = 0;
                    foreach (var group in earlyReaders)
                    {
                        last = group.Key;
                        foreach (var item in group.Value)
                        {
                            if (!readerOwners.Contains(item.id) || Overrides(item.material) ||
                                file.GetAssetInfo(item.id).Replacer != null) return false;
                            ++readerCount;
                        }
                    }
                    foreach (var c in records.Values)
                    {
                        if (!c.Early) continue;
                        if (c.Index != 0 || c.Unnamed || !c.Enabled || !c.Reader || c.Schema.IsPlayer ||
                            c.ProjectedPrograms != null || file.GetAssetInfo(c.Id).Replacer != null) return false;
                        var pass = UntaggedColor(c.Shader);
                        if (pass == null) return false;
                        readers.Add(pass);
                        readerCount -= c.Owners;
                    }
                    if (readerCount != 0) return false;

                    // A shader can also draw unrelated scenery on either side of the capture.
                    // Only privately owned foreground slots may use its tagged copy.
                    foreach (var pair in opaqueForeground.Materials)
                    {
                        token.ThrowIfCancellationRequested();
                        var material = pair.Value;
                        if (!opaqueForeground.Owned.Contains(pair.Key) || material == null || Overrides(material) ||
                            file.GetAssetInfo(pair.Key).Replacer != null) continue;
                        var ptr = Field(material, "m_Shader");
                        long id = Number(ptr, "m_PathID");
                        if (Number(ptr, "m_FileID") != 0 || records.ContainsKey(id) ||
                            layers == null || !layers.TryGetValue(id, out var layer)) continue;
                        long custom = Number(material, "m_CustomRenderQueue");
                        int queue = custom == -1 ? layer.Queue : RenderQueue(custom, null);
                        if (queue <= last || queue >= FirstTransparent || file.GetAssetInfo(id).Replacer != null) continue;
                        if (!selected.TryGetValue(id, out var group))
                        {
                            var shader = manager.GetBaseField(assets, file.GetAssetInfo(id));
                            if (!ShaderSerializationSchema.TryRead(shader, out var schema) || schema.IsPlayer) continue;
                            group = new OpaqueGroup { Shader = shader, Pass = UntaggedColor(shader) };
                        }
                        if (group.Pass == null ||
                            !DirectionalLightingPlan.HasResolvedDepthWritingState(material, group.Pass, alphaBlend: false)) continue;
                        group.Materials.Add(pair.Key);
                        selected[id] = group;
                    }
                    if (selected.Count == 0) return false;

                    // AssetBundle entries can overlap. Extend the original ranges once, in
                    // ascending source-ID order, before mutating any shader or material.
                    long next = long.MaxValue - selected.Count;
                    var links = new Dictionary<long, (long Source, long Derived)>();
                    foreach (var pair in selected)
                    {
                        if (member.Objects.ContainsKey(++next)) return false;
                        pair.Value.Derived = next;
                        foreach (long id in pair.Value.Materials) links.Add(id, (pair.Key, next));
                    }
                    archive = DirectionalLightingPlan.ExtendShaderPreload(manager.GetBaseField(assets, roots[0]), links);
                    if (archive == null) return false;
                }
                catch (UnsupportedShaderException) { return false; }

                using var hash = SHA256.Create();
                string prefix = "Hidden/ShaderConversion/AfterOpaque/" + BitConverter.ToString(hash.ComputeHash(source)) + "/";
                foreach (var pass in readers) TagAfter(pass);
                foreach (var pair in selected)
                {
                    token.ThrowIfCancellationRequested();
                    var group = pair.Value;
                    TagAfter(group.Pass);
                    AddDerivedShader(file, member, file.GetAssetInfo(pair.Key), group.Derived, group.Shader,
                        prefix + pair.Key.ToString(CultureInfo.InvariantCulture), commit);
                    foreach (long id in group.Materials)
                    {
                        var mat = opaqueForeground.Materials[id];
                        SetNumber(Field(Field(mat, "m_Shader"), "m_PathID"), group.Derived);
                        commit(file.GetAssetInfo(id), mat);
                    }
                }
                commit(roots[0], archive);
                return true;
            }

            private static bool Overrides(AssetTypeValueField material) =>
                Items(material, "disabledShaderPasses").Count != 0 || Items(material, "stringTagMap").Count != 0;

            private static AssetTypeValueField UntaggedColor(AssetTypeValueField shader)
            {
                var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1) return null;
                AssetTypeValueField color = null;
                foreach (var pass in Items(subs[0], "m_Passes"))
                {
                    if (Number(pass, "m_Type") != 0) return null;
                    if (string.Equals(CaptureMode(pass), "ShadowCaster", StringComparison.OrdinalIgnoreCase)) continue;
                    if (color != null || Number(pass, "m_ProgramMask") != 6 || !HasIndependentColorInputs(pass) ||
                        !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0 ||
                        Tag(Field(pass, "m_State"), "LightMode") != null) return null;
                    color = pass;
                }
                return color;
            }

            private static void TagAfter(AssetTypeValueField pass) =>
                AppendPair(ShaderFields.Array(Field(Field(Field(pass, "m_State"), "m_Tags"), "tags")), "LIGHTMODE",
                    StereoBlitResult.AfterOpaqueCopyLightMode);
        }
    }
}
