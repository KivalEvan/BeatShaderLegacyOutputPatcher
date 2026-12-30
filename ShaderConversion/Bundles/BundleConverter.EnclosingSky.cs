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
            internal AssetTypeValueField SkyArchive;

            // Opaque sorting can submit a fading shell first. Even at zero opacity
            // it writes depth, hiding the enclosing sky. Give only the latter a
            // renderer sort key. A material or shader can also belong to other prefabs.
            internal bool OrderEnclosingSky(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                long outer, Func<string, float, bool> stable, Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                var file = assets.file;
                int resources = DirectionalLightingPlan.FindDefaultResources(file);
                if (resources == 0 || file.GetAssetsOfType(AssetClassID.Camera).Count != 0 ||
                    file.GetAssetsOfType(AssetClassID.SortingGroup).Count != 0 || file.GetAssetInfo(outer).Replacer != null) return false;
                var fields = new Dictionary<long, AssetTypeValueField>();
                string address;
                float radius = 0;
                var owners = new HashSet<long>();
                string yawProperty = null;
                try
                {
                    var game = Owner(Read(outer, AssetClassID.MeshRenderer));
                    long transform = Component(game, AssetClassID.Transform);
                    long parent = Local(Read(transform, AssetClassID.Transform), "m_Father");
                    if (parent == 0) return false;
                    long inner = 0, inside = 0;
                    long first = 0, second = 0;
                    float outerScale = 0, innerScale = 0;
                    foreach (var child in Items(Read(parent, AssetClassID.Transform), "m_Children"))
                    {
                        token.ThrowIfCancellationRequested();
                        long id = Pointer(child);
                        var node = Read(id, AssetClassID.Transform);
                        long owner = Owner(node);
                        long filter = Component(owner, AssetClassID.MeshFilter);
                        if (filter == 0) continue;
                        var source = Read(filter, AssetClassID.MeshFilter);
                        var mesh = Field(source, "m_Mesh");
                        const long sphere = 10207; // Unity default resources, one closed, outward-wound submesh.
                        if (Number(mesh, "m_FileID") != resources || Number(mesh, "m_PathID") != sphere) continue;
                        long renderer = Component(owner, AssetClassID.MeshRenderer);
                        if (renderer == 0) continue;
                        var tree = Read(renderer, AssetClassID.MeshRenderer);
                        bool far = renderer == outer;
                        if (!OrdinaryMesh(tree) || Number(tree, "m_RenderingLayerMask") != 1 ||
                            Number(tree, "m_SortingLayer") != 0 || !DirectionalLightingPlan.NullPointer(tree, "m_StaticBatchRoot")) continue;
                        long material = Pointer(Items(tree, "m_Materials")[0]);
                        var value = Read(material, AssetClassID.Material);
                        long shader = Local(value, "m_Shader");
                        if (Overrides(value) || Number(value, "m_CustomRenderQueue") != -1 ||
                            Field(value, "m_EnableInstancingVariants").AsBool ||
                            !SkyPass(Read(shader, AssetClassID.Shader), far)) continue;
                        if (!DirectionalLightingPlan.RigidShell(fields[shader], value, member.UnityVersion, out string yaw) ||
                            far && yaw != null) return false;
                        if (!far) yawProperty = yaw;
                        var go = Read(owner, AssetClassID.GameObject);
                        if (Owner(tree) != owner || Owner(source) != owner || Component(owner, AssetClassID.Transform) != id ||
                            Local(node, "m_Father") != parent || Number(go, "m_Layer") != 0 || !Field(go, "m_IsActive").AsBool ||
                            Component(owner, AssetClassID.Animator) != 0 || Component(owner, AssetClassID.MonoBehaviour) != 0 ||
                            Component(owner, AssetClassID.Animation) != 0 || !Centered(node, out float scale)) return false;
                        if (far)
                        {
                            if (first != 0 || id != transform) return false;
                            first = material;
                            outerScale = scale;
                        }
                        else
                        {
                            if (inner != 0) return false;
                            inner = renderer;
                            inside = owner;
                            second = material;
                            innerScale = scale;
                        }
                    }
                    // Conservative bounds include the built-in sphere's facets under arbitrary rotation.
                    if (inner == 0 || first == 0 || first == second || outerScale * .493 <= innerScale * .501) return false;
                    radius = innerScale * .493f;
                    long root = CheckHierarchy(parent, game, inside);
                    address = null;
                    var preload = Items(SkyArchive, "m_PreloadTable");
                    foreach (var pair in Items(SkyArchive, "m_Container"))
                    {
                        var entry = Field(pair, "second");
                        long asset = Local(entry, "asset");
                        if (asset == first || asset == second || asset == game || asset == inside ||
                            asset != root && owners.Contains(asset)) return false;
                        if (asset != root) continue;
                        if (address != null) return false;
                        address = Text(pair, "first");
                        long start = Number(entry, "preloadIndex"), count = Number(entry, "preloadSize");
                        if (start < 0 || count <= 0 || start > preload.Count - count) return false;
                        int mask = 0;
                        for (int i = (int)start; i < start + count; ++i)
                        {
                            var ptr = preload[i];
                            if (Number(ptr, "m_FileID") != 0) continue;
                            long id = Number(ptr, "m_PathID");
                            if (id == outer) mask |= 1;
                            if (id == inner) mask |= 2;
                        }
                        if (mask != 3) return false;
                    }
                    if (string.IsNullOrEmpty(address)) return false;
                    foreach (var pair in Items(SkyArchive, "m_Container"))
                        if (Text(pair, "first") == address && Local(Field(pair, "second"), "asset") != root) return false;
                }
                catch (UnsupportedShaderException) { return false; }
                if (!(radius > 0) || float.IsInfinity(radius) || !stable(address, radius)) return false;
                var shell = fields[outer];
                SetNumber(Field(shell, "m_SortingOrder"), -1);
                commit(file.GetAssetInfo(outer), shell);
                return true;

                AssetTypeValueField Read(long id, AssetClassID type)
                {
                    Require(id != 0 && member.Objects.TryGetValue(id, out var obj) && obj.Type == (int)type, "Unresolved sky component");
                    if (!fields.TryGetValue(id, out var value))
                        fields.Add(id, value = manager.GetBaseField(assets, file.GetAssetInfo(id)));
                    return value;
                }
                long Component(long id, AssetClassID type)
                {
                    long found = 0;
                    foreach (var entry in Items(Read(id, AssetClassID.GameObject), "m_Component"))
                    {
                        long part = Local(entry, "component");
                        Require(member.Objects.TryGetValue(part, out var item), "Unresolved component");
                        if (item.Type != (int)type) continue;
                        Require(found == 0, "Ambiguous sky component");
                        found = part;
                    }
                    return found;
                }
                long CheckHierarchy(long current, long far, long near)
                {
                    string outside = Name(far), insideName = Name(near);
                    Require(outside != insideName, "Ambiguous shell names");
                    long child = 0;
                    while (true)
                    {
                        var node = Read(current, AssetClassID.Transform);
                        long owner = Owner(node);
                        Require(owners.Add(owner) && owners.Count <= 64, "Invalid sky chain");
                        Require(Centered(node, out float scale) && Component(owner, AssetClassID.Transform) == current &&
                            Component(owner, AssetClassID.MonoBehaviour) == 0 && Component(owner, AssetClassID.Animation) == 0, "Mutable sky root");
                        radius *= scale;
                        if (child != 0)
                        {
                            int count = 0;
                            foreach (var ptr in Items(node, "m_Children"))
                                if (Pointer(ptr) == child) ++count;
                            Require(count == 1, "Detached sky parent");
                        }
                        long animator = Component(owner, AssetClassID.Animator);
                        if (DirectionalLightingPlan.NullPointer(node, "m_Father"))
                        {
                            if (animator != 0)
                            {
                                var animation = Read(animator, AssetClassID.Animator);
                                Require(Owner(animation) == owner, "Detached sky animator");
                                var controller = Read(Local(animation, "m_Controller"), AssetClassID.AnimatorController);
                                Require(FixedSkyBindings(controller, Read, insideName, outside, yawProperty, token), "Mutable sky shell");
                            }
                            return owner;
                        }
                        Require(animator == 0, "Nested sky animator");
                        string prefix = Name(owner) + "/";
                        outside = prefix + outside;
                        insideName = prefix + insideName;
                        child = current;
                        current = Local(node, "m_Father");
                    }
                }
                string Name(long id)
                {
                    string name = Text(Read(id, AssetClassID.GameObject), "m_Name");
                    Require(name.Length != 0 && name.IndexOf('/') < 0, "Ambiguous animation path");
                    return name;
                }
                static long Owner(AssetTypeValueField tree) => Local(tree, "m_GameObject");
                static long Local(AssetTypeValueField tree, string name) => Pointer(Field(tree, name));
                static long Pointer(AssetTypeValueField ptr)
                {
                    Require(Number(ptr, "m_FileID") == 0 && Number(ptr, "m_PathID") != 0, "External sky dependency");
                    return Number(ptr, "m_PathID");
                }
            }

            private static bool Centered(AssetTypeValueField transform, out float scale)
            {
                var position = Field(transform, "m_LocalPosition");
                var size = Field(transform, "m_LocalScale");
                scale = Field(size, "x").AsFloat;
                var rotation = Field(transform, "m_LocalRotation");
                float x = Field(rotation, "x").AsFloat, y = Field(rotation, "y").AsFloat;
                float z = Field(rotation, "z").AsFloat, w = Field(rotation, "w").AsFloat;
                if (!(Math.Abs(x * x + y * y + z * z + w * w - 1f) < .0001f)) return false;
                return scale > 0 && !float.IsInfinity(scale) && Field(size, "y").AsFloat == scale && Field(size, "z").AsFloat == scale &&
                    Field(position, "x").AsFloat == 0 && Field(position, "y").AsFloat == 0 && Field(position, "z").AsFloat == 0;
            }

            private static bool SkyPass(AssetTypeValueField shader, bool outer)
            {
                var subs = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1 || RenderQueue(-1, Tag(subs[0], "Queue")) != 2000) return false;
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count != 1) return false;
                var p = passes[0];
                var state = Field(p, "m_State");
                var blend = Field(state, "rtBlend0");
                int source = outer ? 1 : 5, dest = outer ? 0 : 10;
                return Number(p, "m_Type") == 0 && Number(p, "m_ProgramMask") == 6 &&
                    CaptureMode(p) is "Always" or "SRPDefaultUnlit" && !ShaderSerializationSchema.ProceduralInstancing(p) &&
                    !Field(p, "m_HasInstancingVariant").AsBool && Fixed(state, "culling", 1) && Fixed(state, "zClip", 1) &&
                    Fixed(state, "zTest", 4) && Fixed(state, "zWrite", 1) && Fixed(state, "alphaToMask", 0) &&
                    Fixed(state, "offsetFactor", 0) && Fixed(state, "offsetUnits", 0) && !Field(state, "rtSeparateBlend").AsBool &&
                    Fixed(blend, "srcBlend", source) && Fixed(blend, "destBlend", dest) && Fixed(blend, "blendOp", 0) &&
                    Fixed(blend, "srcBlendAlpha", source) && Fixed(blend, "destBlendAlpha", dest) && Fixed(blend, "blendOpAlpha", 0) &&
                    (Fixed(blend, "colMask", 15) || !outer && Fixed(blend, "colMask", 14)) &&
                    DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOp")) &&
                    DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOpFront")) &&
                    DirectionalLightingPlan.KeepsStencil(Field(state, "stencilOpBack"));
            }

            private static bool FixedSkyBindings(AssetTypeValueField controller, Func<long, AssetClassID, AssetTypeValueField> read,
                string inside, string outside, string yawProperty, CancellationToken token)
            {
                uint inner = AnimatorTransformProofBuilder.AnimationPathHash(inside);
                uint outer = AnimatorTransformProofBuilder.AnimationPathHash(outside);
                if (inner == outer || Items(controller, "m_StateMachineBehaviours").Count != 0) return false;
                // Generic material bindings reserve their upper nibble for the channel.
                const uint NameMask = 0x0fffffff;
                uint yaw = yawProperty == null ? uint.MaxValue : AnimatorTransformProofBuilder.AnimationPathHash(yawProperty) & NameMask;
                var ancestors = new HashSet<uint> { 0 };
                for (int i = 0; i < inside.Length; i++)
                    if (inside[i] == '/') ancestors.Add(AnimatorTransformProofBuilder.AnimationPathHash(inside.Substring(0, i)));
                foreach (var ptr in Items(controller, "m_AnimationClips"))
                {
                    token.ThrowIfCancellationRequested();
                    if (Number(ptr, "m_FileID") != 0) return false;
                    var clip = read(Number(ptr, "m_PathID"), AssetClassID.AnimationClip);
                    var table = Field(clip, "m_ClipBindingConstant");
                    if (Field(clip, "m_Legacy").AsBool || Items(clip, "m_Events").Count != 0 ||
                        Items(table, "pptrCurveMapping").Count != 0) return false;
                    foreach (var binding in Items(table, "genericBindings"))
                    {
                        uint path = (uint)Number(binding, "path");
                        if (path == outer) return false;
                        long type = Number(binding, "typeID"), key = Number(binding, "attribute");
                        if (path == inner)
                        {
                            // Only rotations and material properties can vary. The pass
                            // state is literal, so a color/opacity curve cannot change it.
                            if (type == (int)AssetClassID.Transform && key is 2 or 4 ||
                                type == (int)AssetClassID.MeshRenderer && Number(binding, "customType") == 22 &&
                                ((uint)key >> 28) <= 8 && ((uint)key & NameMask) != yaw) continue;
                            return false;
                        }
                        if (ancestors.Contains(path) && (type != (int)AssetClassID.GameObject ||
                            key != AnimatorTransformProofBuilder.AnimationPathHash("m_IsActive"))) return false;
                    }
                }
                return true;
            }
        }
    }
}
