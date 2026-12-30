using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class SceneColorPlan
        {
            // The caller knows which objects coexist. The bundle proves that moving
            // the requested draw leaves other instances of the shared shader alone.
            internal OpaqueColorPrefix Prefix;
            private sealed class PrefixSlot
            {
                internal AssetFileInfo Renderer;
                internal List<AssetFileInfo> AdditionalRenderers;
                internal AssetTypeValueField Material;
            }

            private long reader, producerShader, readerShader;
            private SortedDictionary<long, PrefixSlot> producers;
            private PrefixSlot witness;
            private AssetTypeValueField preparedProducer;

            private static bool HasReservedMode(AssetTypeValueField pass, string mode = OpaqueColorPrefix.LightMode)
            {
                return Reserved(pass, mode) || Reserved(Field(pass, "m_State"), mode);

                static bool Reserved(AssetTypeValueField owner, string expected)
                {
                    if (owner["m_Tags"].IsDummy) return false;
                    foreach (var tag in Items(Field(owner, "m_Tags"), "tags"))
                        if (Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase) &&
                            Text(tag, "second").Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }
            }

            internal void ResolvePrefix(Dictionary<string, long> addresses, IReadOnlyList<StereoBlit> draws)
            {
                if (Prefix == null) return;
                if (!addresses.TryGetValue(Prefix.ReaderMaterial, out reader) || reader == 0)
                {
                    Prefix = null;
                    return;
                }
                producers = new SortedDictionary<long, PrefixSlot>();
                witness = new PrefixSlot();
                foreach (string name in Prefix.ProducerMaterials)
                {
                    if (!addresses.TryGetValue(name, out long id) || id == 0 || id == reader || producers.ContainsKey(id))
                    {
                        Prefix = null;
                        return;
                    }
                    producers.Add(id, new PrefixSlot());
                }
                if (linked != null)
                    foreach (var pair in linked)
                        if (pair.Key == reader || producers.ContainsKey(pair.Key)) pair.Value.Rejected = true;
                foreach (var draw in draws)
                {
                    if (draw.Material == null || !addresses.TryGetValue(draw.Material, out long id)) continue;
                    if (LinkedGroup(id) is LayerGroup group) group.Rejected = true;
                    if (id == reader || producers.ContainsKey(id)) { Prefix = null; return; }
                }
            }

            private LayerGroup LinkedGroup(long id) =>
                linked != null && linked.TryGetValue(id, out var group) && !group.Rejected ? group : null;

            internal bool PrefixOwner(long id) => id == reader || producers.ContainsKey(id) || LinkedGroup(id) != null;

            private void RecordPrefixMaterial(long shader, long id, AssetTypeValueField material)
            {
                if (LinkedGroup(id) is LayerGroup group)
                {
                    if (Items(material, "disabledShaderPasses").Count != 0 || Items(material, "stringTagMap").Count != 0 ||
                        Field(material, "m_EnableInstancingVariants").AsBool) group.Rejected = true;
                    else group.Slots[id].Material = material;
                    return;
                }
                if (id != reader && !producers.ContainsKey(id)) return;
                if (Items(material, "disabledShaderPasses").Count != 0 || Items(material, "stringTagMap").Count != 0 ||
                    Field(material, "m_EnableInstancingVariants").AsBool ||
                    (id != reader && producerShader != 0 && shader != producerShader))
                {
                    Prefix = null;
                    return;
                }
                if (id == reader) { witness.Material = material; readerShader = shader; }
                else { producers[id].Material = material; producerShader = shader; }
            }

            internal void ObservePrefixOwner(long id, AssetClassID type, string pointer, string path, AssetFileInfo info)
            {
                bool mesh = type == AssetClassID.MeshRenderer && pointer == "Material" && path == "/m_Materials/Array/0";
                if (LinkedGroup(id) is LayerGroup group)
                {
                    if (!mesh || !group.Owners.Remove((id, info.PathId))) group.Rejected = true;
                    else AddRenderer(group.Slots[id]);
                    return;
                }

                var slot = id == reader ? witness : producers[id];
                // Explicit requests and the original witness must have a single owner.
                bool grouped = layerOwners != null && id != reader;
                if (!mesh || (grouped ? !layerOwners.Remove((id, info.PathId)) : slot.Renderer != null))
                    Prefix = null;
                else AddRenderer(slot);

                void AddRenderer(PrefixSlot target)
                {
                    if (target.Renderer == null) target.Renderer = info;
                    else (target.AdditionalRenderers ??= new()).Add(info);
                }
            }

            internal void RecordPrefixShader(long id, AssetTypeValueField value)
            {
                if (id == producerShader) preparedProducer = value;
            }

            internal bool TryPreparePrefix(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                StereoBlitResult result, byte[] original, Action<AssetFileInfo, AssetTypeValueField> commit)
            {
                int mandatory = producers.Count;
                if (linked != null)
                {
                    foreach (var pair in linked)
                    {
                        var group = pair.Value;
                        if (pair.Key != group.Reader || group.Rejected || group.Owners.Count != 0) continue;
                        foreach (var slot in group.Slots)
                        {
                            var value = slot.Value;
                            if (value.Material == null || assets.file.GetAssetInfo(slot.Key).Replacer != null ||
                                value.Renderer == null || value.Renderer.Replacer != null) group.Rejected = true;
                            if (value.AdditionalRenderers != null)
                                foreach (var info in value.AdditionalRenderers)
                                    if (info.Replacer != null) group.Rejected = true;
                        }
                        if (!group.Rejected)
                            foreach (var slot in group.Slots)
                                if (slot.Key != group.Reader) producers.Add(slot.Key, slot.Value);
                    }
                }
                if (TryCommitPrefix(manager, assets, member, result, original, commit)) return true;
                if (mandatory == producers.Count) return false;
                // A failed combined edit has not committed any objects.
                foreach (var pair in linked)
                    if (!pair.Value.Rejected) producers.Remove(pair.Key);
                return TryCommitPrefix(manager, assets, member, result, original, commit);
            }

            private bool TryCommitPrefix(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                StereoBlitResult result, byte[] original, Action<AssetFileInfo, AssetTypeValueField> commit)
            {
                var file = assets.file;
                if (member.Endianness || layerOwners?.Count > 0 || producerShader == 0 || witness.Material == null || records.ContainsKey(producerShader) ||
                    !records.TryGetValue(readerShader, out var capture) || !capture.Reader || capture.Unnamed || capture.Early ||
                    capture.Index != 0 || result.OpaqueColorBindings.Length != 1 || result.OpaqueColorBindings[0] != capture.Binding ||
                    !UniqueMesh(witness.Renderer)) return false;

                var source = file.GetAssetInfo(producerShader);
                var bundle = file.GetAssetsOfType(AssetClassID.AssetBundle).SingleOrDefault();
                if (bundle == null || bundle.Replacer != null ||
                    file.GetAssetInfo(reader).Replacer != null || source.Replacer != null && preparedProducer == null) return false;

                var shader = (preparedProducer ?? manager.GetBaseField(assets, source)).Clone();
                var form = Field(shader, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (subs.Count != 1) return false;
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count != 1 || !TagProducer(passes[0])) return false;
                var targets = new HashSet<long>();
                int after = RenderQueue(Number(witness.Material, "m_CustomRenderQueue"), capture.Queue);
                int queue = 0;
                try
                {
                    string tag = Tag(subs[0], "Queue");
                    foreach (var pair in producers)
                    {
                        var slot = pair.Value;
                        if (slot.Material == null || file.GetAssetInfo(pair.Key).Replacer != null ||
                            !UniqueMesh(slot.Renderer)) return false;
                        if (slot.AdditionalRenderers != null)
                            foreach (var renderer in slot.AdditionalRenderers)
                                if (!UniqueMesh(renderer)) return false;
                        int before = RenderQueue(Number(slot.Material, "m_CustomRenderQueue"), tag);
                        if (before < FirstTransparent || before >= after || queue != 0 && before != queue) return false;
                        queue = before;
                        targets.Add(pair.Key);
                    }
                }
                catch (UnsupportedShaderException) { return false; }

                long clone = NextShaderId(member);
                var archive = DirectionalLightingPlan.ExtendShaderPreload(manager.GetBaseField(assets, bundle),
                    producerShader, clone, targets);
                if (archive == null) return false;
                using var hash = SHA256.Create();
                var name = "Hidden/ShaderConversion/BeforeCopy/" + BitConverter.ToString(hash.ComputeHash(original)) +
                    "/" + producers.First().Key.ToString(CultureInfo.InvariantCulture);
                AddDerivedShader(file, member, source, clone, shader, name, commit);
                foreach (var pair in producers)
                {
                    var material = pair.Value.Material;
                    SetNumber(Field(Field(material, "m_Shader"), "m_PathID"), clone);
                    commit(file.GetAssetInfo(pair.Key), material);
                }
                commit(bundle, archive);
                return true;

                bool UniqueMesh(AssetFileInfo renderer)
                {
                    if (renderer == null || renderer.Replacer != null) return false;
                    var tree = manager.GetBaseField(assets, renderer);
                    return OrdinaryMesh(tree);
                }
            }

            private static bool OrdinaryMesh(AssetTypeValueField tree) =>
                Items(tree, "m_Materials").Count == 1 && Number(Field(tree, "m_StaticBatchInfo"), "subMeshCount") == 0 &&
                UnsortedRenderer(tree);

            private static bool UnsortedRenderer(AssetTypeValueField tree) =>
                Field(tree, "m_Enabled").AsBool &&
                Number(tree, "m_SortingLayerID") == 0 && Number(tree, "m_SortingOrder") == 0 &&
                (tree["m_RendererPriority"].IsDummy || Number(tree, "m_RendererPriority") == 0);

            private static bool IsLayerProducer(AssetTypeValueField pass) =>
                HasLayerBlend(pass, 10) && HasIndependentColorInputs(pass);

            private static bool HasLayerBlend(AssetTypeValueField pass, int destination)
            {
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 ||
                    ShaderSerializationSchema.ProceduralInstancing(pass) ||
                    !pass["m_Tags"].IsDummy && Items(Field(pass, "m_Tags"), "tags").Count != 0) return false;
                var state = Field(pass, "m_State");
                var blend = Field(state, "rtBlend0");
                if (!Fixed(state, "zWrite", 0) || !Fixed(state, "alphaToMask", 0) || !Fixed(state, "zTest", 4) ||
                    Field(state, "rtSeparateBlend").AsBool || !Fixed(blend, "srcBlend", 5) || !Fixed(blend, "destBlend", destination) ||
                    !Fixed(blend, "blendOp", 0) ||
                    !DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOp")) ||
                    !DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOpFront")) ||
                    !DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOpBack"))) return false;
                // Producers replace a complete RGBA layer. A retained additive
                // companion may mask channels, but must also add its alpha.
                return destination == 1
                    ? Fixed(blend, "srcBlendAlpha", 5) && Fixed(blend, "destBlendAlpha", 1) && Fixed(blend, "blendOpAlpha", 0)
                    : Fixed(blend, "colMask", 15);
            }

            private static bool HasIndependentColorInputs(AssetTypeValueField pass)
            {
                foreach (var pair in Items(pass, "m_NameIndices"))
                {
                    string name = Text(pair, "first");
                    if (name is "_CameraOpaqueTexture" or "_DrawObjectPassData" or "_CameraDepthNormalsTexture" ||
                        StereoBlitResult.IsNativeTransparentDepthInput(name)) return false;
                }
                return true;
            }

            private static bool TagProducer(AssetTypeValueField pass)
            {
                if (!IsLayerProducer(pass)) return false;
                var state = Field(pass, "m_State");
                AssetTypeValueField mode = null;
                foreach (var tag in Items(Field(state, "m_Tags"), "tags"))
                {
                    if (!Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)) continue;
                    if (mode != null || Text(tag, "second") != "SRPDefaultUnlit") return false;
                    mode = Field(tag, "second");
                }
                if (mode == null) return false;
                mode.AsString = OpaqueColorPrefix.LightMode;
                return true;
            }
        }
    }
}
