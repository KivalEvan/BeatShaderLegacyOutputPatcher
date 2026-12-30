using System;
using System.Collections.Generic;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public sealed partial class StereoDirectionalLightingRequirement
    {
        /// <summary>Selected subshader tag whose value is BindingName for a verified direct-and-SH receiver.</summary>
        public const string LayeredDirectionalTag = "BSLOPLayeredDirectional";

        /// <summary>GameObject layer bits with a committed receiver and a serialized directional sibling pair.
        /// The caller must still qualify its mounted instance and live camera-visible lights.</summary>
        public uint LayeredDirectionalMask { get; internal set; }
    }

    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string LayeredTag = StereoDirectionalLightingRequirement.LayeredDirectionalTag;
            private LayeredOwnerProof layeredOwners;
            private Dictionary<(long Parent, uint Mask), int> layeredPairs;
            private Dictionary<long, (uint Layer, bool Stable)> layeredReceivers;
            private uint layeredLightMask;

            private void RecordLayeredLight(AssetsManager manager, AssetsFileInstance assets, long id, AssetTypeValueField light)
            {
                try
                {
                    uint mask = Field(Field(light, "m_CullingMask"), "m_Bits").AsUInt;
                    if (mask == 0 || (mask & (mask - 1)) != 0 ||
                        !Field(light, "m_Enabled").AsBool || Number(light, "m_Lightmapping") != 4 ||
                        Number(light, "m_RenderMode") != 0 || Number(light, "m_RenderingLayerMask") != 1 ||
                        Number(Field(light, "m_Shadows"), "m_Type") != 0 ||
                        !NullPointer(light, "m_Cookie") || Field(light, "m_UseColorTemperature").AsBool)
                        return;
                    layeredOwners ??= new LayeredOwnerProof(manager, assets);
                    if (!layeredOwners.TryOwner(id, light, AssetClassID.Light, out var transform, out _) ||
                        !layeredOwners.HasStableBindings(transform, AssetClassID.Light) || transform.Parent == 0)
                        return;
                    layeredPairs ??= new Dictionary<(long, uint), int>();
                    var group = (transform.Parent, mask);
                    layeredPairs.TryGetValue(group, out int count);
                    layeredPairs[group] = count + 1;
                }
                catch (ShaderValidationException) { }
            }

            private void FinishLayeredLightGroups(AssetsFileInstance assets)
            {
                if (layeredPairs == null) return;
                foreach (var pair in layeredPairs)
                    if (pair.Value == 2)
                        layeredLightMask |= pair.Key.Mask;
                layeredPairs = null;
                if (layeredLightMask != 0)
                    foreach (var info in assets.file.AssetInfos)
                        if ((AssetClassID)info.GetTypeId(assets.file) is AssetClassID.MonoBehaviour or AssetClassID.LightProbeGroup)
                        {
                            layeredLightMask = 0;
                            break;
                        }
                if (layeredLightMask == 0) layeredOwners = null;
            }

            internal void ObserveLayeredShaderTags(List<AssetTypeValueField> subshaders)
            {
                if (layeredLightMask == 0) return;
                foreach (var subshader in subshaders)
                    if (OwnsLayeredTag(Field(subshader, "m_Tags"), "tags"))
                    {
                        layeredLightMask = 0;
                        return;
                    }
            }

            internal void ObserveLayeredMaterialTag(AssetTypeValueField material)
            {
                if (layeredLightMask != 0 && (OwnsLayeredTag(material, "stringTagMap") ||
                    Number(Field(material, "m_Shader"), "m_FileID") != 0)) layeredLightMask = 0;
            }

            private static bool OwnsLayeredTag(AssetTypeValueField owner, string name)
            {
                foreach (var tag in Items(owner, name))
                    if (Text(tag, "first").Equals(LayeredTag, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }

            internal bool NeedsLayeredMeshOwner(long shader) =>
                layeredLightMask != 0 && candidates.TryGetValue(shader, out var c) &&
                !c.LayeredReceiverBlocked && (c.Route == ForwardRoute.Standard ||
                    c.Route == ForwardRoute.UnshadowedMesh && !c.Schema.IsPlayer) && c.Next == null &&
                !c.Unlit && !c.DirectionOnly && c.CaptureBinding == null && !c.PackedStereo &&
                c.LitParticle == LitParticleRole.None && !c.OptionalVolume;

            internal void RecordLayeredRenderer(long shader, AssetClassID type, long id, AssetTypeValueField renderer)
            {
                var candidate = candidates[shader];
                if (type != AssetClassID.MeshRenderer)
                {
                    candidate.LayeredReceiverBlocked = true;
                    return;
                }
                layeredReceivers ??= new Dictionary<long, (uint, bool)>();
                if (!layeredReceivers.TryGetValue(id, out var result))
                {
                    result = CheckLayeredRenderer(id, renderer);
                    layeredReceivers.Add(id, result);
                }
                candidate.LayeredReceiverLayers |= result.Layer;
                candidate.LayeredReceiverBlocked = !result.Stable;
            }

            private (uint Layer, bool Stable) CheckLayeredRenderer(long id, AssetTypeValueField renderer)
            {
                try
                {
                    if (layeredOwners.TryOwner(id, renderer, AssetClassID.MeshRenderer, out var transform, out uint layer) &&
                        layeredOwners.HasStableBindings(transform, AssetClassID.MeshRenderer) &&
                        ((layer & layeredLightMask) == 0 || IsUnbakedMesh(renderer) &&
                            !renderer["m_ProbeAnchor"].IsDummy && NullPointer(renderer, "m_ProbeAnchor")))
                        return (layer & layeredLightMask, true);
                }
                catch (ShaderValidationException) { }
                return default;
            }

            private uint TagLayeredDirectional(Candidate candidate)
            {
                if (!candidate.LayeredDirectionalAbi || candidate.LayeredReceiverBlocked ||
                    candidate.NativeMainShadow || candidate.StereoVertexLight || candidate.UsesOffscreenLights) return 0;
                uint mask = candidate.LayeredReceiverLayers & layeredLightMask;
                if (mask == 0) return 0;
                var subshader = Items(Field(candidate.Shader, "m_ParsedForm"), "m_SubShaders")[0];
                try
                {
                    AppendPair(Array(Field(Field(subshader, "m_Tags"), "tags")), LayeredTag, BufferName);
                    return mask;
                }
                catch (UnsupportedShaderException) { return 0; }
            }

            // A selected program pair can split the SH evaluation between stages.
            // Require direction, color and at least one coefficient in that same pair.
            private static bool HasLayeredDirectionalReads(ulong rows)
            {
                const ulong direct = 1UL | (1UL << ColorRow);
                ulong sh = ((1UL << ShFields.Length) - 1) << FirstShRow;
                return (rows & direct) == direct && (rows & sh) != 0;
            }

            private sealed class LayeredOwnerProof
            {
                private static readonly uint Intensity = AnimatorTransformProofBuilder.AnimationPathHash("m_Intensity");
                private static readonly uint Layer = AnimatorTransformProofBuilder.AnimationPathHash("m_Layer");
                private readonly AssetsManager manager;
                private readonly AssetsFileInstance assets;
                private readonly Dictionary<long, Node> nodes = new Dictionary<long, Node>();
                private readonly Dictionary<long, List<AssetTypeValueField>> controllers = new Dictionary<long, List<AssetTypeValueField>>();

                internal LayeredOwnerProof(AssetsManager manager, AssetsFileInstance assets)
                { this.manager = manager; this.assets = assets; }

                internal readonly struct Node
                {
                    internal readonly long Id, Parent, OwnerId;
                    internal readonly string Name;
                    internal readonly AssetTypeValueField Owner;
                    internal readonly List<AssetTypeValueField> Children;

                    internal Node(long id, long parent, long ownerId, AssetTypeValueField owner, AssetTypeValueField transform)
                    {
                        Id = id;
                        Parent = parent;
                        OwnerId = ownerId;
                        Owner = owner;
                        Name = Text(owner, "m_Name");
                        Children = Items(transform, "m_Children");
                    }
                }

                internal bool TryOwner(long id, AssetTypeValueField component, AssetClassID kind, out Node node, out uint layer)
                {
                    layer = 0;
                    node = default;
                    long ownerId = Local(Field(component, "m_GameObject"));
                    var owner = Read(ownerId, AssetClassID.GameObject);
                    if (owner == null) return false;
                    long number = Number(owner, "m_Layer");
                    if (number < 0 || number >= 32) return false;
                    layer = 1u << (int)number;
                    long transform = 0;
                    int componentCount = 0;
                    foreach (var row in Items(owner, "m_Component"))
                    {
                        long pointer = Local(Field(row, "component"));
                        if (pointer == 0) return false;
                        var type = Kind(pointer);
                        if (type == AssetClassID.Transform)
                        {
                            if (transform != 0) return false;
                            transform = pointer;
                        }
                        if (type == kind)
                        {
                            if (pointer != id) return false;
                            ++componentCount;
                        }
                    }
                    return componentCount == 1 && TryNode(transform, out node, ownerId, owner) && node.OwnerId == ownerId;
                }

                internal bool HasStableBindings(Node subject, AssetClassID kind)
                {
                    string path = "";
                    // A depth cap also rejects cycles without allocating a visited set.
                    for (int depth = 0; depth < 128; ++depth)
                    {
                        uint hash = AnimatorTransformProofBuilder.AnimationPathHash(path);
                        foreach (var row in Items(subject.Owner, "m_Component"))
                        {
                            long id = Local(Field(row, "component"));
                            if (id == 0) return false;
                            switch (Kind(id))
                            {
                                case AssetClassID.Animation:
                                case AssetClassID.MonoBehaviour:
                                    return false;
                                case AssetClassID.Animator:
                                    var animator = Read(id, AssetClassID.Animator);
                                    var controller = Field(animator, "m_Controller");
                                    if (NullPointer(animator, "m_Controller")) break;
                                    long key = Local(controller);
                                    if (key == 0 || !GetBindings(key, out var bindings)) return false;
                                    foreach (var binding in bindings)
                                    {
                                        if (Field(binding, "path").AsUInt != hash) continue;
                                        int type = (int)Number(binding, "typeID");
                                        uint attribute = Field(binding, "attribute").AsUInt;
                                        if (type == (int)AssetClassID.GameObject && attribute == Layer ||
                                            kind == AssetClassID.MeshRenderer && type is 23 or 25 ||
                                            kind == AssetClassID.Light && type == (int)kind &&
                                            (attribute != Intensity || Number(binding, "customType") != 25 ||
                                             !NullPointer(binding, "script"))) return false;
                                    }
                                    break;
                            }
                        }
                        if (subject.Parent == 0) return true;
                        if (string.IsNullOrEmpty(subject.Name) || subject.Name.IndexOf('/') >= 0) return false;
                        path = path.Length == 0 ? subject.Name : subject.Name + "/" + path;
                        if (!TryNode(subject.Parent, out var parent)) return false;
                        int occurrences = 0;
                        foreach (var child in parent.Children)
                            if (Local(child) == subject.Id) ++occurrences;
                        if (occurrences != 1) return false;
                        subject = parent;
                    }
                    return false;
                }

                private bool GetBindings(long id, out List<AssetTypeValueField> bindings)
                {
                    if (controllers.TryGetValue(id, out bindings)) return bindings != null;
                    controllers.Add(id, null);
                    var controller = Read(id, AssetClassID.AnimatorController);
                    if (controller == null || Items(controller, "m_StateMachineBehaviours").Count != 0) return false;
                    var result = new List<AssetTypeValueField>();
                    foreach (var pointer in Items(controller, "m_AnimationClips"))
                    {
                        var clip = Read(Local(pointer), AssetClassID.AnimationClip);
                        if (clip == null || Items(clip, "m_Events").Count != 0 || Items(clip, "m_PPtrCurves").Count != 0)
                            return false;
                        var bindingsTree = Field(clip, "m_ClipBindingConstant");
                        if (Items(bindingsTree, "pptrCurveMapping").Count != 0) return false;
                        foreach (var record in Items(bindingsTree, "genericBindings"))
                        {
                            if (Field(record, "isPPtrCurve").AsBool) return false;
                            int type = (int)Number(record, "typeID");
                            if (type is 1 or 23 or 25 or 108) result.Add(record);
                            else if (type == (int)AssetClassID.MonoBehaviour) return false;
                        }
                    }
                    controllers[id] = bindings = result;
                    return true;
                }

                private bool TryNode(long id, out Node node, long expectedOwner = 0, AssetTypeValueField knownOwner = null)
                {
                    if (nodes.TryGetValue(id, out node)) return true;
                    var transform = Read(id, AssetClassID.Transform);
                    if (transform == null) return false;
                    var parent = Field(transform, "m_Father");
                    if (Number(parent, "m_FileID") != 0) return false;
                    long ownerId = Local(Field(transform, "m_GameObject"));
                    if (ownerId == 0 || expectedOwner != 0 && expectedOwner != ownerId) return false;
                    var owner = knownOwner ?? Read(ownerId, AssetClassID.GameObject);
                    if (owner == null) return false;
                    node = new Node(id, Local(parent), ownerId, owner, transform);
                    nodes.Add(id, node);
                    return true;
                }

                private AssetClassID Kind(long id)
                {
                    var info = assets.file.GetAssetInfo(id);
                    return info == null ? (AssetClassID)0 : (AssetClassID)info.GetTypeId(assets.file);
                }

                private AssetTypeValueField Read(long id, AssetClassID kind)
                {
                    var info = assets.file.GetAssetInfo(id);
                    return info != null && info.GetTypeId(assets.file) == (int)kind ? manager.GetBaseField(assets, info) : null;
                }

                private static long Local(AssetTypeValueField pointer) =>
                    Number(pointer, "m_FileID") == 0 ? Number(pointer, "m_PathID") : 0;
            }
        }
    }
}
