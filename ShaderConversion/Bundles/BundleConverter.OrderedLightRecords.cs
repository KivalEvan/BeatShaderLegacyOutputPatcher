using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class OrderedLightRecords
        {
            private const string VertexMode = "Vertex", ForwardMode = "ForwardBase";
            private const string NativeMode = "SRPDefaultUnlit", Ortho = "unity_OrthoParams";
            private const int Overlay = 4000, MaxStencil = byte.MaxValue;
            private const int FloatRgba = 52, DepthStencil = 2;
            private const uint FloatOne = 0x3f800000;
            private const int Eq = 24, Ne = 57, If = 31, EndIf = 21, RoundDown = 65, Ftou = 28;

            private readonly AssetsManager manager;
            private readonly AssetsFileInstance assets;
            private readonly MemberSnapshot member;
            private readonly CancellationToken token;
            private readonly HashSet<long> exposed = new();
            private (int Layer, long GameObject, long Target, int Rows) camera;
            private readonly SortedDictionary<long, AssetTypeValueField> renderers = new();
            private readonly Dictionary<long, List<long>> slots = new();
            private readonly List<(AssetFileInfo Info, AssetTypeValueField Value)> added = new();
            private long nextId;
            private string shaderPrefix;
            private long cameraId, builtInClearMesh, earliestCamera;

            private OrderedLightRecords(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                CancellationToken token)
            {
                this.manager = manager;
                this.assets = assets;
                this.member = member;
                this.token = token;
            }

            internal static OrderedLightRecords TryFind(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                CancellationToken token)
            {
                if (member.Endianness || assets.file.GetAssetsOfType(AssetClassID.Camera).Count == 0 ||
                    assets.file.GetAssetsOfType(AssetClassID.RenderTexture).Count == 0) return null;
                var plan = new OrderedLightRecords(manager, assets, member, token);
                try
                {
                    plan.camera = plan.ReadCamera();
                    return plan.camera.Layer < 0 ? null : plan;
                }
                catch (UnsupportedShaderException) { return null; }
                catch (ShaderValidationException) { return null; }
            }

            // External updates still target the original material. Changing a renderer
            // slot to a private clone would silently disconnect those updates.
            internal void ObserveExternalOwner(long id) => exposed.Add(id);

            internal int TryApply(byte[] source, Action<AssetFileInfo, AssetTypeValueField> commit,
                LightRecordCameraFilter filter)
            {
                AssetFileInfo archive;
                AssetTypeValueField preload;
                try
                {
                    if (!TryPrepare(source, filter, out archive, out preload)) return 0;
                }
                catch (UnsupportedShaderException) { return 0; }
                catch (UnsupportedProgramException) { return 0; }
                catch (ShaderValidationException) { return 0; }

                foreach (var (info, value) in added)
                {
                    assets.file.AssetInfos.Add(info);
                    member.Objects.Add(info.PathId, new ObjectSnapshot
                    {
                        Type = info.GetTypeId(assets.file), TypeIndex = info.TypeIdOrIndex, ScriptIndex = info.ScriptTypeIndex
                    });
                    commit(info, value);
                }
                foreach (var renderer in renderers)
                    commit(assets.file.GetAssetInfo(renderer.Key), renderer.Value);
                commit(archive, preload);
                return slots.Count - 1;
            }

            private bool TryPrepare(byte[] source, LightRecordCameraFilter filter,
                out AssetFileInfo archive, out AssetTypeValueField preload)
            {
                archive = null;
                preload = null;
                // The clear writes zero first, then the depth-tested stencil bits
                // of the one-based row number, from the low bit upwards.
                int clearCount = 1;
                for (int bit = 1; bit <= camera.Rows; bit <<= 1) clearCount++;
                var file = assets.file;
                var shaders = new Dictionary<long, AssetTypeValueField>();
                long clear = 0, writer = 0;
                int clearQueue = 0, writerQueue = 0;
                foreach (var info in file.GetAssetsOfType(AssetClassID.Shader))
                {
                    token.ThrowIfCancellationRequested();
                    if (info.Replacer != null) continue;
                    var shader = manager.GetBaseField(assets, info);
                    if (!ShaderSerializationSchema.TryRead(shader, out var schema) || schema.IsPlayer ||
                        !schema.HasLocalKeywordArrays || !Items(shader, "platforms").Select(Number).SequenceEqual(new long[] { 4 })) continue;
                    var form = Field(shader, "m_ParsedForm");
                    var subs = Items(form, "m_SubShaders");
                    if (subs.Count is not (1 or 2)) continue;
                    var passes = Items(subs[0], "m_Passes");
                    bool clearing = subs.Count == 1 && passes.Count == clearCount + 1 &&
                        passes.Take(clearCount).All(pass => IsPass(pass, VertexMode, 6)) && IsPass(passes[clearCount], ForwardMode, 6);
                    bool writing = subs.Count == 2 && passes.Count == 2 && IsPass(passes[0], VertexMode, 14) &&
                        IsPass(passes[1], ForwardMode, 6) && IsLegacyFallback(subs[1]);
                    if (!clearing && !writing) continue;
                    ShaderFields.Require(Text(form, "m_FallbackName").Length == 0 && Items(form, "m_Dependencies").Count == 0 &&
                        Items(shader, "m_Dependencies").Count == 0 && !HasTag(subs[0], "RenderPipeline"), "External light-record shader dependency");
                    int queue = ReadOverlayQueue(subs[0]);
                    ShaderFields.Require(queue >= Overlay && queue <= 5000, "Light-record queue is not in the overlay range");
                    if (clearing)
                    {
                        ShaderFields.Require(clear == 0, "Ambiguous ordered clear family");
                        QualifyClear(shader, schema, passes, clearCount);
                        clear = info.PathId;
                        clearQueue = queue;
                    }
                    else
                    {
                        ShaderFields.Require(writer == 0, "Ambiguous ordered writer family");
                        QualifyWriter(shader, schema, passes[0]);
                        writer = info.PathId;
                        writerQueue = queue;
                    }
                    shaders.Add(info.PathId, shader);
                }
                if (clear == 0 || writer == 0 || writerQueue != clearQueue + 1) return false;

                var materials = new Dictionary<long, AssetTypeValueField>();
                long clearOwner = 0;
                var owners = new SortedDictionary<long, long>();
                foreach (var info in file.AssetInfos)
                {
                    token.ThrowIfCancellationRequested();
                    int type = info.GetTypeId(file);
                    if (type != (int)AssetClassID.MeshRenderer && type != (int)AssetClassID.SkinnedMeshRenderer &&
                        type != (int)AssetClassID.ParticleSystemRenderer && type != (int)AssetClassID.SpriteRenderer &&
                        type != (int)AssetClassID.LineRenderer && type != (int)AssetClassID.TrailRenderer &&
                        type != (int)AssetClassID.BillboardRenderer && type != (int)AssetClassID.TilemapRenderer &&
                        type != (int)AssetClassID.SpriteMask && type != (int)AssetClassID.CanvasRenderer) continue;
                    var renderer = manager.GetBaseField(assets, info);
                    var gameObject = Read(ComponentOwner(renderer), AssetClassID.GameObject);
                    if (Number(gameObject, "m_Layer") != camera.Layer) continue;
                    ShaderFields.Require(info.Replacer == null && type == (int)AssetClassID.MeshRenderer && NativeBool(renderer, "m_Enabled") &&
                        Number(Field(renderer, "m_StaticBatchInfo"), "subMeshCount") == 0 &&
                        Number(renderer, "m_SortingLayerID") == 0 && Number(renderer, "m_SortingOrder") == 0 &&
                        Number(renderer, "m_RendererPriority") == 0, "Unexpected renderer in ordered camera layer");
                    var refs = Items(renderer, "m_Materials");
                    ShaderFields.Require(refs.Count == 1, "Light-record renderer must own one material slot");
                    long material = Local(refs[0]);
                    if (exposed.Contains(material)) return false;
                    if (!materials.TryGetValue(material, out var value))
                    {
                        value = Read(material, AssetClassID.Material);
                        ShaderFields.Require(Number(value, "m_CustomRenderQueue") == -1 && Items(value, "stringTagMap").Count == 0 &&
                            Items(value, "disabledShaderPasses").Count == 0, "Light-record material overrides its pass routing");
                        materials.Add(material, value);
                    }
                    long shader = Local(Field(value, "m_Shader"));
                    if (shader == clear)
                    {
                        ShaderFields.Require(clearOwner == 0 && !NativeBool(value, "m_EnableInstancingVariants") &&
                            Number(renderer, "m_CastShadows") == 0 &&
                            IsClearMesh(gameObject, ComponentOwner(renderer), camera.GameObject), "Ambiguous or batched clear mesh");
                        clearOwner = info.PathId;
                    }
                    else ShaderFields.Require(shader == writer, "Unrelated material shares the light-record camera layer");
                    owners.Add(info.PathId, material);
                    renderers.Add(info.PathId, renderer.Clone());
                }
                if (clearOwner == 0 || owners.Count < 2 || !HasConsumer(camera.Target, materials.Keys, shaders.Keys)) return false;
                long maximumId = member.Objects.Keys.Max();
                if (maximumId >= long.MaxValue - (clearCount * 2 + owners.Count)) return false;
                nextId = maximumId + 1;
                using (var hash = SHA256.Create())
                    shaderPrefix = "Hidden/ShaderConversion/OrderedLightRecords/" +
                        BitConverter.ToString(hash.ComputeHash(source)).Replace("-", "").ToLowerInvariant() + "/";
                var clearMaterial = owners[clearOwner];
                var prep = new List<long>(clearCount);
                for (int i = 0; i < clearCount; i++)
                {
                    var shader = AddClone(clear, Retag(shaders[clear], i, true));
                    prep.Add(AddClone(clearMaterial, Material(materials[clearMaterial], shader, clearQueue - clearCount + 1 + i)));
                }
                slots.Add(clearOwner, prep);
                var writerShader = AddClone(writer, Retag(shaders[writer], 0, false));
                var writers = new Dictionary<long, long>();
                foreach (var owner in owners)
                {
                    if (owner.Key == clearOwner) continue;
                    if (!writers.TryGetValue(owner.Value, out long material))
                    {
                        material = AddClone(owner.Value, Material(materials[owner.Value], writerShader, -1));
                        writers.Add(owner.Value, material);
                    }
                    slots.Add(owner.Key, new List<long> { material });
                }
                foreach (var renderer in renderers)
                {
                    var array = Array(Field(renderer.Value, "m_Materials"));
                    ReplaceArray(array, slots[renderer.Key].Select(id => Pointer(array.Children[0], id)).ToList());
                }

                var archives = file.GetAssetsOfType(AssetClassID.AssetBundle);
                if (archives.Count != 1 || archives[0].Replacer != null) return false;
                archive = archives[0];
                preload = manager.GetBaseField(assets, archive).Clone();
                long root = 0;
                if (filter != null && (cameraId != earliestCamera || !FixedBindings(clearOwner, out root))) return false;
                return PreparePreload(preload, owners, clearOwner, clear, writer, root, filter);
            }

            private (int Layer, long GameObject, long Target, int Rows) ReadCamera()
            {
                int layer = -1, rows = 0;
                long gameObject = 0, target = 0;
                uint orthographic = 0;
                int earliest = 0;
                var targets = new HashSet<long>();
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Camera))
                {
                    token.ThrowIfCancellationRequested();
                    var camera = manager.GetBaseField(assets, info);
                    // URP orders cameras by integer depth. Ties do not establish a producer.
                    var depth = camera["m_Depth"];
                    float value = depth.IsDummy ? float.NaN : depth.AsFloat;
                    int order = value > int.MinValue && value < int.MaxValue ? (int)value : int.MinValue;
                    if (order <= earliest)
                    {
                        earliestCamera = order != int.MinValue && order < earliest ? info.PathId : 0;
                        earliest = order;
                    }
                    var texture = Field(camera, "m_TargetTexture");
                    long id = Number(texture, "m_FileID") == 0 ? Number(texture, "m_PathID") : 0;
                    bool unique = id != 0 && targets.Add(id);
                    if (!unique && target != 0 && id == target) return (-1, 0, 0, 0);
                    if (!NativeBool(camera, "orthographic")) continue;
                    long bits = Number(Field(camera, "m_CullingMask"), "m_Bits");
                    if (bits is < 0 or > uint.MaxValue) return (-1, 0, 0, 0);
                    uint mask = (uint)bits;
                    if (Number(camera, "m_RenderingPath") != 0)
                    {
                        orthographic |= mask;
                        continue;
                    }
                    ShaderFields.Require(unique && layer < 0 && mask != 0 && (mask & (mask - 1)) == 0 && NativeBool(camera, "m_Enabled") &&
                        !NativeBool(camera, "m_HDR") && !NativeBool(camera, "m_AllowDynamicResolution") &&
                        !NativeBool(camera, "m_ForceIntoRT") && NativeBool(camera, "m_AllowMSAA") && FullViewport(camera) &&
                        Number(camera, "m_ClearFlags") == 2 &&
                        Field(camera, "m_Depth").AsFloat < 0, "Light-record camera does not isolate a previous offscreen draw");
                    target = id;
                    var rt = Read(target, AssetClassID.RenderTexture);
                    long height = Number(rt, "m_Height");
                    ShaderFields.Require(height is > 0 and <= MaxStencil && Number(rt, "m_Width") > 0 &&
                        Number(rt, "m_ColorFormat") == FloatRgba && Number(rt, "m_DepthFormat") == DepthStencil &&
                        Number(rt, "m_Dimension") == 2 &&
                        Number(rt, "m_AntiAliasing") == 2 && Number(rt, "m_VolumeDepth") == 1 &&
                        !NativeBool(rt, "m_SRGB") && !NativeBool(rt, "m_MipMap") && !NativeBool(rt, "m_BindMS") &&
                        Number(Field(rt, "m_TextureSettings"), "m_FilterMode") == 0, "Unsupported ordered light-record target");
                    rows = (int)height;
                    layer = 0;
                    while ((mask >> layer) != 1) layer++;
                    gameObject = ComponentOwner(camera);
                    cameraId = info.PathId;
                }
                return layer < 0 || (orthographic & 1u << layer) != 0 ? (-1, 0, 0, 0) : (layer, gameObject, target, rows);
            }

            // A preload reference alone cannot identify the object Unity will instantiate.
            // Check actual parentage and animation paths only for hosts needing prefab proof.
            private bool FixedBindings(long clearOwner, out long root)
            {
                root = 0;
                const int materialSlot = 21;
                var cameraPaths = new HashSet<uint>();
                var writerPaths = new HashSet<uint>();
                var chain = new List<string>();
                var seen = new HashSet<long>();
                foreach (var renderer in renderers)
                {
                    bool clear = renderer.Key == clearOwner;
                    long id = ComponentOwner(renderer.Value);
                    long child = 0, parent = 0;
                    seen.Clear();
                    chain.Clear();
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!seen.Add(id)) return false;
                        var obj = Read(id, AssetClassID.GameObject);
                        var components = Items(obj, "m_Component");
                        if (components.Count == 0 || clear && !NativeBool(obj, "m_IsActive")) return false;
                        long current = Local(Field(components[0], "component"));
                        var transform = Read(current, AssetClassID.Transform);
                        if (ComponentOwner(transform) != id || parent != 0 && current != parent) return false;
                        if (child != 0)
                        {
                            int matches = 0;
                            foreach (var ptr in Items(transform, "m_Children"))
                                if (Local(ptr) == child) ++matches;
                            if (matches != 1) return false;
                        }
                        foreach (var component in components)
                        {
                            long link = Local(Field(component, "component"));
                            if (!member.Objects.TryGetValue(link, out var info)) return false;
                            if (info.Type != (int)AssetClassID.Animator && info.Type != (int)AssetClassID.Animation) continue;
                            string path = string.Empty;
                            if (clear) cameraPaths.Add(0);
                            for (int j = chain.Count - 1; j >= 0; --j)
                            {
                                path = path.Length == 0 ? chain[j] : path + "/" + chain[j];
                                if (clear) cameraPaths.Add(AnimatorTransformProofBuilder.AnimationPathHash(path));
                            }
                            writerPaths.Add(AnimatorTransformProofBuilder.AnimationPathHash(path));
                        }
                        var father = Field(transform, "m_Father");
                        if (Number(father, "m_FileID") != 0) return false;
                        if (Number(father, "m_PathID") == 0) break;
                        string name = Text(obj, "m_Name");
                        if (name.Length == 0 || name.IndexOf('/') >= 0 || clear && exposed.Contains(id)) return false;
                        chain.Add(name);
                        child = current;
                        parent = Local(father);
                        id = ComponentOwner(Read(parent, AssetClassID.Transform));
                    }
                    if (clear) root = id;
                }

                uint zoom = AnimatorTransformProofBuilder.AnimationPathHash("orthographic size");
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.AnimationClip))
                {
                    token.ThrowIfCancellationRequested();
                    var clip = manager.GetBaseField(assets, info);
                    if (NativeBool(clip, "m_Legacy")) return false;
                    foreach (var binding in Items(Field(clip, "m_ClipBindingConstant"), "genericBindings"))
                    {
                        uint path = (uint)Number(binding, "path");
                        if (cameraPaths.Contains(path)) return false;
                        // Another camera may change depth, projection or layer membership.
                        // Optical zoom alone cannot alter the ordering or the draw set's layers.
                        if (Number(binding, "typeID") == (int)AssetClassID.Camera && Number(binding, "attribute") != zoom) return false;
                        if (writerPaths.Contains(path) && Number(binding, "customType") == materialSlot) return false;
                    }
                }
                return root != 0;
            }

            private bool IsClearMesh(AssetTypeValueField gameObject, long id, long camera)
            {
                var components = Items(gameObject, "m_Component").Select(c => Local(Field(c, "component"))).ToArray();
                var filters = components.Where(c => member.Objects[c].Type == (int)AssetClassID.MeshFilter).ToArray();
                var transforms = components.Where(c => member.Objects[c].Type == (int)AssetClassID.Transform).ToArray();
                if (filters.Length != 1 || transforms.Length != 1) return false;
                var transform = Read(transforms[0], AssetClassID.Transform);
                if (ComponentOwner(transform) != id ||
                    ComponentOwner(Read(Local(Field(transform, "m_Father")), AssetClassID.Transform)) != camera) return false;
                var mesh = Field(Read(filters[0], AssetClassID.MeshFilter), "m_Mesh");
                long external = Number(mesh, "m_FileID");
                if (Number(mesh, "m_PathID") == 0) return false;
                if (external != 0) builtInClearMesh = Number(mesh, "m_PathID");
                return external == 0 ? Items(Read(Local(mesh), AssetClassID.Mesh), "m_SubMeshes").Count == 1 :
                    external > 0 && external <= assets.file.Metadata.Externals.Count &&
                    assets.file.Metadata.Externals[(int)external - 1].OriginalPathName.Equals("Library/unity default resources", StringComparison.OrdinalIgnoreCase);
            }

            private bool HasConsumer(long target, IEnumerable<long> producers, IEnumerable<long> producerShaders)
            {
                var excluded = new HashSet<long>(producers);
                var shaderIds = new HashSet<long>(producerShaders);
                foreach (var info in assets.file.GetAssetsOfType(AssetClassID.Material))
                {
                    token.ThrowIfCancellationRequested();
                    if (excluded.Contains(info.PathId)) continue;
                    var tree = manager.GetBaseField(assets, info);
                    var shader = Field(tree, "m_Shader");
                    if (Number(shader, "m_FileID") != 0 || shaderIds.Contains(Number(shader, "m_PathID"))) continue;
                    if (Items(Field(tree, "m_SavedProperties"), "m_TexEnvs").Any(tex =>
                    {
                        var ptr = Field(Field(tex, "second"), "m_Texture");
                        return Number(ptr, "m_FileID") == 0 && Number(ptr, "m_PathID") == target;
                    })) return true;
                }
                return false;
            }

            private bool PreparePreload(AssetTypeValueField archive, SortedDictionary<long, long> owners,
                long clearOwner, long clear, long writer, long root, LightRecordCameraFilter filter)
            {
                var table = Array(Field(archive, "m_PreloadTable"));
                var refs = table.Children;
                if (Number(Field(archive, "m_MainAsset"), "preloadSize") != 0) return false;
                var segments = Items(archive, "m_Container").OrderBy(pair => Number(Field(pair, "second"), "preloadIndex"));
                string address = null;
                var completed = new HashSet<long>();
                var updated = new List<AssetTypeValueField>(refs.Count);
                var materialShaders = added.Where(row => row.Info.GetTypeId(assets.file) == (int)AssetClassID.Material)
                    .ToDictionary(row => row.Info.PathId, row => Number(Field(row.Value, "m_Shader"), "m_PathID"));
                int next = 0;
                foreach (var pair in segments)
                {
                    var segment = Field(pair, "second");
                    int start = checked((int)Number(segment, "preloadIndex"));
                    int size = checked((int)Number(segment, "preloadSize"));
                    if (start != next || size <= 0 || size > refs.Count - start) return false;
                    var source = refs.GetRange(start, size);
                    var contained = new HashSet<long>(source.Where(p => Number(p, "m_FileID") == 0).Select(p => Number(p, "m_PathID")));
                    if (filter != null)
                    {
                        var asset = Field(segment, "asset");
                        bool owner = Number(asset, "m_FileID") == 0 && Number(asset, "m_PathID") == root;
                        if (owner != contained.Contains(cameraId) || owner != contained.Contains(clearOwner)) return false;
                        if (owner)
                        {
                            if (address != null) return false;
                            address = Text(pair, "first");
                        }
                    }
                    var additions = new SortedSet<long>();
                    foreach (var owner in owners)
                    {
                        if (!contained.Contains(owner.Key)) continue;
                        if (!contained.Contains(owner.Value) || !contained.Contains(owner.Key == clearOwner ? clear : writer)) return false;
                        completed.Add(owner.Key);
                        foreach (long material in slots[owner.Key])
                        {
                            additions.Add(material);
                            additions.Add(materialShaders[material]);
                        }
                    }
                    SetNumber(Field(segment, "preloadIndex"), updated.Count);
                    SetNumber(Field(segment, "preloadSize"), size + additions.Count);
                    updated.AddRange(source);
                    updated.AddRange(additions.Select(id => Pointer(refs[0], id)));
                    next += size;
                }
                if (next != refs.Count || !completed.SetEquals(owners.Keys)) return false;
                if (filter != null && (string.IsNullOrEmpty(address) || !filter(address, camera.Layer, builtInClearMesh))) return false;
                ReplaceArray(table, updated);
                return true;
            }

            private long AddClone(long originalId, AssetTypeValueField value)
            {
                var source = assets.file.GetAssetInfo(originalId);
                var info = new AssetFileInfo { PathId = nextId++, TypeIdOrIndex = source.TypeIdOrIndex,
                    OldTypeId = source.OldTypeId, ScriptTypeIndex = source.ScriptTypeIndex, Stripped = source.Stripped };
                added.Add((info, value));
                return info.PathId;
            }

            private AssetTypeValueField Retag(AssetTypeValueField original, int index, bool isolate)
            {
                var shader = original.Clone();
                var form = Field(shader, "m_ParsedForm");
                var sub = Items(form, "m_SubShaders")[0];
                var passes = Array(Field(sub, "m_Passes"));
                var pass = passes.Children[index];
                string name = shaderPrefix + nextId.ToString(CultureInfo.InvariantCulture);
                Field(shader, "m_Name").AsString = Field(form, "m_Name").AsString = name;
                foreach (var tag in Tags(Field(pass, "m_State")).Concat(Tags(sub)))
                    if (IsTag(tag, "LightMode") && Value(tag).Equals(VertexMode, StringComparison.OrdinalIgnoreCase))
                        Field(tag, "second").AsString = NativeMode;
                if (isolate) ReplaceArray(passes, new List<AssetTypeValueField> { pass });
                return shader;
            }

            private AssetTypeValueField Read(long id, AssetClassID type)
            {
                ShaderFields.Require(member.Objects.TryGetValue(id, out var snapshot) && snapshot.Type == (int)type, "Invalid ordered light-record owner");
                var info = assets.file.GetAssetInfo(id);
                ShaderFields.Require(info.Replacer == null, "Ordered light-record dependency was already rewritten");
                return manager.GetBaseField(assets, info);
            }

            private static AssetTypeValueField Material(AssetTypeValueField original, long shader, int queue)
            {
                var tree = original.Clone();
                SetNumber(Field(Field(tree, "m_Shader"), "m_PathID"), shader);
                SetNumber(Field(tree, "m_CustomRenderQueue"), queue);
                return tree;
            }

            private static AssetTypeValueField Pointer(AssetTypeValueField template, long id)
            {
                var result = template.Clone();
                SetNumber(Field(result, "m_FileID"), 0);
                SetNumber(Field(result, "m_PathID"), id);
                return result;
            }

            private static long ComponentOwner(AssetTypeValueField component) => Local(Field(component, "m_GameObject"));
            private static long Local(AssetTypeValueField ptr)
            {
                ShaderFields.Require(Number(ptr, "m_FileID") == 0 && Number(ptr, "m_PathID") != 0, "External light-record owner");
                return Number(ptr, "m_PathID");
            }

            private static bool NativeBool(AssetTypeValueField value, string name) => Field(value, name).AsBool;
            private static List<AssetTypeValueField> Tags(AssetTypeValueField owner) => Items(Field(owner, "m_Tags"), "tags");
            private static string Value(AssetTypeValueField tag) => Text(tag, "second");
            private static bool IsTag(AssetTypeValueField tag, string key) => Text(tag, "first").Equals(key, StringComparison.OrdinalIgnoreCase);
            private static bool HasTag(AssetTypeValueField owner, string key) => Tags(owner).Any(tag => IsTag(tag, key));
            internal static bool FullViewport(AssetTypeValueField camera)
            {
                var rect = Field(camera, "m_NormalizedViewPortRect");
                return Field(rect, "x").AsFloat == 0 && Field(rect, "y").AsFloat == 0 &&
                    Field(rect, "width").AsFloat == 1 && Field(rect, "height").AsFloat == 1;
            }

            private static bool IsLegacyFallback(AssetTypeValueField sub)
            {
                var passes = Items(sub, "m_Passes");
                return passes.Count == 2 && IsPass(passes[0], VertexMode, 6) && IsPass(passes[1], ForwardMode, 6) &&
                    !HasTag(sub, "RenderPipeline");
            }

            private static bool IsPass(AssetTypeValueField pass, string mode, int mask)
                => Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == mask && Tags(pass).Count == 0 &&
                    Tags(Field(pass, "m_State")).Where(tag => IsTag(tag, "LightMode")).Select(Value)
                        .SequenceEqual(new[] { mode }, StringComparer.OrdinalIgnoreCase);

            private static int ReadOverlayQueue(AssetTypeValueField sub)
            {
                var tags = Tags(sub).Where(tag => IsTag(tag, "Queue")).Select(Value).ToArray();
                if (tags.Length != 1) return -1;
                string value = tags[0];
                const string prefix = "Overlay";
                if (value.Equals(prefix, StringComparison.Ordinal)) return Overlay;
                return value.StartsWith(prefix + "+", StringComparison.Ordinal) &&
                    int.TryParse(value.Substring(prefix.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int delta) &&
                    delta <= 1000 ? Overlay + delta : -1;
            }
        }
    }
}
