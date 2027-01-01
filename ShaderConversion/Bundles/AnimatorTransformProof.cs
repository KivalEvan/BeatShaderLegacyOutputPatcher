using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    /// <summary>Immutable source-derived proof for in-root native Animator bindings and optional owner-qualified extensions.</summary>
    /// <remarks>This is structural evidence for the exact original archive. It does not authorize execution or rendering.</remarks>
    public sealed class AnimatorTransformProof
    {
        internal AnimatorTransformProof(string sourceSha256, IEnumerable<AnimatorTransformPrefabProof> prefabs)
        {
            SourceSha256 = sourceSha256;
            Prefabs = Array.AsReadOnly(prefabs.ToArray());
        }

        /// <summary>SHA-256 of the original archive inspected during the same parse as shader conversion.</summary>
        public string SourceSha256 { get; }

        /// <summary>Exact AssetBundle container addresses inspected in serialized order.</summary>
        public IReadOnlyList<AnimatorTransformPrefabProof> Prefabs { get; }

        /// <summary>Returns the unique exact-address record, or null when the address was absent or ambiguous.</summary>
        public AnimatorTransformPrefabProof FindPrefab(string assetAddress)
        {
            if (assetAddress == null) return null;
            var matches = Prefabs.Where(prefab => string.Equals(prefab.AssetAddress, assetAddress, StringComparison.Ordinal)).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    /// <summary>Source-member and root identity for one exact AssetBundle GameObject address.</summary>
    public sealed class AnimatorTransformPrefabProof
    {
        internal AnimatorTransformPrefabProof(string assetAddress, string serializedFile, string unityVersion,
            long rootGameObjectPathId, long rootTransformPathId, bool hierarchyQualified, string holdReason,
            IEnumerable<AnimatorTransformAnimatorProof> animators, List<LegacyTransformAnimationProof> legacy = null)
        {
            AssetAddress = assetAddress; SerializedFile = serializedFile; SourceUnityVersion = unityVersion;
            RootGameObjectPathId = rootGameObjectPathId; RootTransformPathId = rootTransformPathId;
            HierarchyQualified = hierarchyQualified; HoldReason = holdReason;
            Animators = Array.AsReadOnly(animators.ToArray());
            LegacyTransformAnimations = legacy == null ? (IReadOnlyList<LegacyTransformAnimationProof>)Array.Empty<LegacyTransformAnimationProof>() : legacy.AsReadOnly();
        }

        /// <summary>Exact original AssetBundle container address; names select the already-authored root only.</summary>
        public string AssetAddress { get; }
        /// <summary>Exact serialized member containing the original root and its local proof graph.</summary>
        public string SerializedFile { get; }
        /// <summary>Unity version recorded by the original serialized file.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Original root GameObject path ID.</summary>
        public long RootGameObjectPathId { get; }
        /// <summary>Original root Transform path ID.</summary>
        public long RootTransformPathId { get; }
        /// <summary>True only when the serialized root-to-descendant Transform and RectTransform ownership graph resolved uniquely.</summary>
        public bool HierarchyQualified { get; }
        /// <summary>Why the address could not be qualified, or null after a complete hierarchy proof.</summary>
        public string HoldReason { get; }
        /// <summary>Every Animator found in the root hierarchy, with a separate qualification result.</summary>
        public IReadOnlyList<AnimatorTransformAnimatorProof> Animators { get; }
        /// <summary>Only legacy Animation components with a single local Transform-only clip.</summary>
        public IReadOnlyList<LegacyTransformAnimationProof> LegacyTransformAnimations { get; }
        internal (long Parent, long Root, HashSet<long> Objects)? ScreenOverlay { get; set; }
    }

    /// <summary>Source identity for retaining an authored legacy Animation without remapping its targets.</summary>
    public sealed class LegacyTransformAnimationProof
    {
        internal LegacyTransformAnimationProof(int[] path, int index, string clipName)
        {
            HierarchyPath = Array.AsReadOnly(path);
            ComponentIndex = index;
            ClipName = clipName;
        }
        /// <summary>Child ordinals from the prefab root.</summary>
        public IReadOnlyList<int> HierarchyPath { get; }
        /// <summary>Component ordinal on the resolved GameObject.</summary>
        public int ComponentIndex { get; }
        /// <summary>Name of the single local default clip.</summary>
        public string ClipName { get; }
    }

    /// <summary>Additional obligations for consumers retaining a native component graph.</summary>
    [Flags]
    public enum NativeAnimationRequirements
    {
        /// <summary>No additional component contract. Check the other proof results.</summary>
        None = 0,
        /// <summary>Preserve the local, non-looping sound and its mixer routing.</summary>
        OneShotAudio = 1,
        /// <summary>Resolve and qualify every Animator in the affected hierarchy.</summary>
        NestedAnimator = 2,
        /// <summary>Retain the authored sprite, renderer and material mapping.</summary>
        SpriteRenderer = 4,
        /// <summary>Native curves control the renderer's enabled state.</summary>
        RendererVisibility = 8,
        /// <summary>Verify the continued absence of each unmatched binding path.</summary>
        MissingTargets = 16,
        /// <summary>Prepare the affected descendants for authored activation.</summary>
        Activation = 32,
        /// <summary>Keep the animated native particle system and its paired renderer intact.</summary>
        ParticleParameters = 64,
        /// <summary>Preserve the native line, its width curve and all its material bindings.</summary>
        LineRenderer = 128,
        /// <summary>Preserve the native MeshCollider targeted by an enabled-state curve.</summary>
        MeshCollider = 256,
        /// <summary>Keep the clip and isolate the whole draw group of each animated material slot.</summary>
        MaterialReference = 512,
        /// <summary>Preserve the non-destructive native trails in the activated hierarchy.</summary>
        TrailRenderer = 1024,
        /// <summary>Preserve local particle force fields and their native influence relationships.</summary>
        ParticleForceField = 2048,
        /// <summary>Keep the native collider, rigid body and text components on the same activated objects.</summary>
        NativeActivationPeers = 4096,
        /// <summary>Require all script slots on the animated target or activated subtree to be unresolved at runtime.</summary>
        UnavailableScripts = 8192,
        /// <summary>Retain the native SpriteRenderer and its animated Sprite references.</summary>
        SpriteFrames = 16384
    }

    /// <summary>One serialized Animator identity and its controller/clip closure.</summary>
    public sealed class AnimatorTransformAnimatorProof
    {
        internal AnimatorTransformAnimatorProof(long gameObjectPathId, long animatorPathId, int componentIndex,
            IEnumerable<int> hierarchyPath, bool qualified, string holdReason, bool enabled, int avatarFileId,
            long avatarPathId, bool applyRootMotion,
            int cullingMode, int updateMode, bool linearVelocityBlending, bool keepControllerStateOnDisable,
            bool hasTransformHierarchy, bool allowConstantClipSamplingOptimization, int controllerFileId, long controllerPathId,
            IEnumerable<long> clipPathIds, IEnumerable<AnimatorTransformClipProof> clips, bool passiveAvatar = false)
        {
            GameObjectPathId = gameObjectPathId; AnimatorPathId = animatorPathId; ComponentIndex = componentIndex;
            HierarchyPath = Array.AsReadOnly(hierarchyPath.ToArray()); Qualified = qualified; HoldReason = holdReason; HasPassiveLocalAvatar = passiveAvatar;
            Enabled = enabled; AvatarFileId = avatarFileId; AvatarPathId = avatarPathId;
            ApplyRootMotion = applyRootMotion; CullingMode = cullingMode; UpdateMode = updateMode;
            LinearVelocityBlending = linearVelocityBlending; KeepControllerStateOnDisable = keepControllerStateOnDisable;
            HasTransformHierarchy = hasTransformHierarchy; AllowConstantClipSamplingOptimization = allowConstantClipSamplingOptimization;
            ControllerFileId = controllerFileId; ControllerPathId = controllerPathId;
            ClipPathIds = Array.AsReadOnly(clipPathIds.ToArray());
            Clips = Array.AsReadOnly(clips.ToArray());
            // A consumer must explicitly support the complete graph, including missing targets.
            if (!qualified) return;
            bool activation = false, unbound = false, missing = false;
            var requirements = NativeAnimationRequirements.None;
            for (int i = 0; i < Clips.Count; i++)
            {
                requirements |= Clips[i].Requirements;
                if (Clips[i].HasEmptyEvents)
                {
                    unbound = true;
                    Qualified = false;
                }
                var bindings = Clips[i].Bindings;
                for (int j = 0; j < bindings.Count; j++)
                {
                    var binding = bindings[j];
                    if (binding.IsMissingTargetPath)
                    {
                        // This graph needs its own opt-in, even for a missing Transform curve.
                        Qualified = false;
                        if (avatarPathId != 0)
                        {
                            HoldReason = "Generic Avatar animation requires resolved curve targets.";
                            return;
                        }
                        missing = true;
                        continue;
                    }
                    int type = binding.TypeId;
                    if (type == (int)AssetClassID.Transform) continue;
                    Qualified = false;
                    activation |= type == (int)AssetClassID.GameObject;
                    unbound |= bindings[j].IsUnboundMaterial;
                }
            }
            // A new component must not slip into an older consumer's visual-only opt-in.
            // Accumulate every clip first, including clips after a missing-path binding.
            if (requirements != NativeAnimationRequirements.None)
            {
                Qualified = false;
                if (unbound || avatarPathId != 0 && requirements != NativeAnimationRequirements.UnavailableScripts)
                    HoldReason = "Native component animation requires a bound graph without an Avatar.";
                else
                {
                    if (missing) requirements |= NativeAnimationRequirements.MissingTargets;
                    if (activation) requirements |= NativeAnimationRequirements.Activation;
                    RequiredComponents = requirements;
                }
                return;
            }
            if (missing) { HasMissingTargetPaths = true; return; }
            // Keep Avatar graphs distinct from every pre-existing opt-in. In particular a
            // renderer-only consumer cannot establish the native rig and controller identity.
            if (avatarPathId != 0)
            {
                Qualified = false;
                if (activation || unbound)
                    HoldReason = "Generic Avatar animation requires bound Transform or renderer curves.";
                else HasGenericLocalAvatar = true;
            }
            else if (activation && unbound)
                HoldReason = "A visual activation graph also contains unbound outputs.";
            else if (activation) HasNativeVisualActivation = true;
            else if (unbound) HasUnboundNativeOutputs = true;
            else if (!Qualified) HasNativeRendererCurves = true;
        }

        /// <summary>Original GameObject owning this Animator.</summary>
        public long GameObjectPathId { get; }
        /// <summary>Original Animator object path ID.</summary>
        public long AnimatorPathId { get; }
        /// <summary>Zero-based component ordinal in the serialized owner's m_Component array.</summary>
        public int ComponentIndex { get; }
        /// <summary>Child-index path from the exact loaded prefab root Transform to this Animator's Transform.</summary>
        public IReadOnlyList<int> HierarchyPath { get; }
        /// <summary>True only for the supported no-Avatar, no-root-motion Transform-only graph.</summary>
        public bool Qualified { get; }
        /// <summary>A structurally verified graph with native material components or blend shapes.</summary>
        /// <remarks>Opt-in requires a consumer to verify each encoded property against the retained
        /// renderer's actual shader or mesh before admitting the graph. This never sets Qualified.</remarks>
        public bool HasNativeRendererCurves { get; }
        /// <summary>Native graph contains an empty event or a material channel without a renderer.</summary>
        /// <remarks>Opt in only when both source and clone retain that absence and all other
        /// renderer bindings are verified. The controller and its clips must stay intact.</remarks>
        public bool HasUnboundNativeOutputs { get; }
        /// <summary>At least one known native curve has no matching path below this Animator.</summary>
        /// <remarks>Exclusive opt-in. Verify path absence on every retained hierarchy and handle
        /// the remaining visual activation, renderer and unbound channels before admitting the graph.</remarks>
        public bool HasMissingTargetPaths { get; }
        /// <summary>The graph toggles visual descendants and may also animate native renderer properties.</summary>
        /// <remarks>The owner must preserve the complete visual subtree and validate every renderer
        /// property before opting in. Never applies to the Animator owner itself.</remarks>
        public bool HasNativeVisualActivation { get; }
        /// <summary>A controllerless Animator with its native hierarchy and a verified local Avatar reference.</summary>
        /// <remarks>This does not qualify an animation graph. An owner opting in must keep the Avatar and settings
        /// intact and guard against a controller or playable being attached for the lifetime of the instance.</remarks>
        public bool HasPassiveLocalAvatar { get; }
        /// <summary>Local generic Avatar with a native controller and resolved Transform or renderer curves.</summary>
        /// <remarks>Requires an owner that validates the nonhuman Avatar, preserves its identity,
        /// controller and clips through cloning, and verifies all retained renderer properties.
        /// This never sets Qualified or any other opt-in.</remarks>
        public bool HasGenericLocalAvatar { get; }
        /// <summary>Exclusive opt-in. Retain the full graph and validate every listed requirement
        /// on the original and its clones. Reject unknown flags. None alone never grants admission.</summary>
        public NativeAnimationRequirements RequiredComponents { get; }
        /// <summary>Why this Animator remains held, or null when qualified.</summary>
        public string HoldReason { get; }
        /// <summary>Original serialized enabled state.</summary>
        public bool Enabled { get; }
        /// <summary>Serialized Avatar PPtr FileID, including held nonlocal records.</summary>
        public int AvatarFileId { get; }
        /// <summary>Serialized Avatar PPtr PathID, including held nonlocal records.</summary>
        public long AvatarPathId { get; }
        /// <summary>Original serialized root-motion setting; qualifying records require false.</summary>
        public bool ApplyRootMotion { get; }
        /// <summary>Original serialized culling mode.</summary>
        public int CullingMode { get; }
        /// <summary>Original serialized update mode.</summary>
        public int UpdateMode { get; }
        /// <summary>Original serialized linear-velocity blending setting.</summary>
        public bool LinearVelocityBlending { get; }
        /// <summary>Original serialized state-retention setting.</summary>
        public bool KeepControllerStateOnDisable { get; }
        /// <summary>Serialized Animator transform hierarchy availability; qualifying records require true.</summary>
        public bool HasTransformHierarchy { get; }
        /// <summary>Original native constant-curve sampling optimization setting.</summary>
        public bool AllowConstantClipSamplingOptimization { get; }
        /// <summary>Serialized AnimatorController PPtr FileID; qualified records require zero.</summary>
        public int ControllerFileId { get; }
        /// <summary>Serialized AnimatorController PPtr PathID; zero denotes an authored null controller.</summary>
        public long ControllerPathId { get; }
        /// <summary>AnimatorController.m_AnimationClips path IDs in serialized order.</summary>
        public IReadOnlyList<long> ClipPathIds { get; }
        /// <summary>One verified clip per serialized slot. Slots referencing the same clip share its proof.</summary>
        public IReadOnlyList<AnimatorTransformClipProof> Clips { get; }
    }

    /// <summary>One serialized native AnimationClip whose supported curve bindings target in-root Transforms.</summary>
    public sealed class AnimatorTransformClipProof
    {
        internal AnimatorTransformClipProof(long pathId, string name, IEnumerable<AnimatorTransformBindingProof> bindings, bool hasEmptyEvents,
            NativeAnimationRequirements requirements)
        {
            PathId = pathId; Name = name; Bindings = Array.AsReadOnly(bindings.ToArray());
            HasEmptyEvents = hasEmptyEvents;
            Requirements = requirements;
        }
        internal bool HasEmptyEvents { get; }
        internal NativeAnimationRequirements Requirements { get; }
        /// <summary>Original AnimationClip path ID.</summary>
        public long PathId { get; }
        /// <summary>Diagnostic clip name; it never selects proof behavior.</summary>
        public string Name { get; }
        /// <summary>All source bindings, each tied to one unique Transform path below the Animator owner.</summary>
        public IReadOnlyList<AnimatorTransformBindingProof> Bindings { get; }
    }

    /// <summary>Serialized GenericBinding facts plus its unique child-index target below one Animator.</summary>
    public sealed class AnimatorTransformBindingProof
    {
        internal AnimatorTransformBindingProof(uint pathHash, uint attribute, int typeId, int customType,
            IEnumerable<int> targetPath, int curveComponents, bool isUnboundMaterial)
        {
            TransformPathHash = pathHash; Attribute = attribute; TypeId = typeId; CustomType = customType;
            TargetPath = Array.AsReadOnly(targetPath.ToArray()); CurveComponents = curveComponents;
            IsUnboundMaterial = isUnboundMaterial;
        }
        /// <summary>Unity's serialized Transform path hash, retained exactly.</summary>
        public uint TransformPathHash { get; }
        /// <summary>Transform discriminator, native GameObject field hash, encoded material component or blend-shape hash.</summary>
        public uint Attribute { get; }
        /// <summary>Serialized component type ID; qualified records require native Transform (4).</summary>
        public int TypeId { get; }
        /// <summary>Serialized Transform binding encoding; qualified records accept only the version-known pairing.</summary>
        public int CustomType { get; }
        /// <summary>Child-index path from the owning Animator. Empty means its own Transform only when the path is present.</summary>
        public IReadOnlyList<int> TargetPath { get; }
        /// <summary>No Transform exists at this non-root path. Never resolve this curve to the Animator itself.</summary>
        public bool IsMissingTargetPath => TransformPathHash != 0 && TargetPath.Count == 0;
        /// <summary>Number of scalar curves represented by this binding.</summary>
        public int CurveComponents { get; }
        /// <summary>A native material curve on a Transform with no component except an optional Animator.</summary>
        public bool IsUnboundMaterial { get; }
    }

    // Read through the AssetsFileInstance already opened by BundleConverter.Capture. Unsupported graphs are
    // retained as holds and never change shader conversion success or preservation policy.
    internal sealed class AnimatorTransformProofBuilder
    {
        private const int MaximumHierarchyNodes = 4096;
        private const int MaximumHierarchyDepth = 256;
        private const int MaximumAnimatorProofs = 128;
        private const int MaximumSharedAnimatorWork = 4096;
        private const int MaximumControllerClips = 256;
        private const int MaximumBindingsPerClip = 4096;
        // A clip object is bounded to 64 MiB by its typed read. Its streamed UInt32
        // curve words share that byte budget instead of a smaller fixed word cap.
        private const int MaximumStreamedCurveWords = (64 * 1024 * 1024) / 4;
        private const int KnownMuscleIndexCount = 200;
        private const int MaximumTypedObjectBytes = 64 * 1024 * 1024;
        private const long MaximumTypedMemberBytes = 64L * 1024 * 1024;
        private const int MaximumContainerEntries = 8192;
        private const int MaximumComponentsPerGameObject = 1024;
        private readonly string sourceSha256;
        private readonly List<AnimatorTransformPrefabProof> prefabs = new List<AnimatorTransformPrefabProof>();

        internal AnimatorTransformProofBuilder(string sourceSha256) { this.sourceSha256 = sourceSha256; }

        private static bool IsHierarchyTransform(int type)
            => type == (int)AssetClassID.Transform || type == (int)AssetClassID.RectTransform;

        internal void CaptureMember(AssetsManager manager, AssetsFileInstance assets, string memberName, CancellationToken token,
            Func<long, AssetFileInfo> lookup)
        {
            token.ThrowIfCancellationRequested();
            if (manager == null || assets == null || !assets.file.Metadata.TypeTreeEnabled) return;
            bool hasLegacy = assets.file.GetAssetsOfType(AssetClassID.Animation).Count != 0;
            if (!hasLegacy && assets.file.GetAssetsOfType(AssetClassID.Animator).Count == 0) return;
            var bundleInfos = assets.file.GetAssetsOfType(AssetClassID.AssetBundle);
            if (bundleInfos.Count == 0) return;
            var entries = new List<ContainerEntry>();
            long containerBytes = 0;
            try
            {
                foreach (var bundleInfo in bundleInfos)
                {
                    token.ThrowIfCancellationRequested();
                    containerBytes = checked(containerBytes + bundleInfo.ByteSize);
                    if (containerBytes > MaximumTypedMemberBytes) return;
                    var bundleTree = manager.ReadObjectTree(assets, bundleInfo);
                    foreach (var item in ArrayItems(Field(bundleTree, "m_Container")))
                    {
                        if (entries.Count >= MaximumContainerEntries) return;
                        var address = String(Field(item, "first"));
                        var pointer = Pointer(Field(Field(item, "second"), "asset"));
                        entries.Add(new ContainerEntry(address, pointer.FileId, pointer.PathId));
                    }
                }
            }
            catch (Exception failure) when (Unavailable(failure)) { return; }

            var reader = new MemberReader(manager, assets, lookup, token);
            foreach (var group in entries.GroupBy(entry => entry.Address, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var addresses = group.ToArray();
                if (addresses.Any(entry => entry.FileId != 0 || entry.PathId == 0))
                {
                    prefabs.Add(HeldPrefab(addresses[0].Address, memberName, assets.file.Metadata.UnityVersion,
                        "AssetBundle address contains a null or external object reference."));
                    continue;
                }
                var gameObjects = addresses.Where(entry => reader.Info(entry.PathId, (int)AssetClassID.GameObject) != null).ToArray();
                if (gameObjects.Length == 0) continue;
                if (gameObjects.Length != 1)
                {
                    prefabs.Add(HeldPrefab(addresses[0].Address, memberName, assets.file.Metadata.UnityVersion,
                        "AssetBundle address resolves to multiple local GameObjects."));
                    continue;
                }
                var entry = gameObjects[0];
                try
                {
                    var rootInfo = reader.Info(entry.PathId, (int)AssetClassID.GameObject);
                    if (rootInfo == null)
                    {
                        prefabs.Add(HeldPrefab(entry.Address, memberName, assets.file.Metadata.UnityVersion,
                            "AssetBundle address does not point to one local GameObject."));
                        continue;
                    }
                    var rootTree = reader.Tree(rootInfo);
                    var rootTransform = reader.GameObjectTransform(rootInfo, rootTree);
                    var nodes = new List<TransformNode>();
                    var visitedTransforms = new HashSet<long>();
                    ReadTransform(rootTransform.Info, rootTransform.Tree, Array.Empty<int>(), string.Empty, null);
                    var animatorProofs = new List<AnimatorTransformAnimatorProof>();
                    if (nodes.Count > MaximumHierarchyNodes)
                        throw new ProofRejected("Prefab hierarchy exceeds the bounded 4096-Transform proof limit.");
                    var animators = nodes.SelectMany(node => node.Animators).ToArray();
                    if (animators.Length > MaximumHierarchyNodes)
                        throw new ProofRejected("Animator count exceeds the prefab hierarchy budget.");
                    Dictionary<long, (AnimatorTransformAnimatorProof Proof, int Cost)> leafClips = null;
                    int independentProofs = 0, sharedWork = MaximumSharedAnimatorWork;
                    foreach (var animator in animators)
                    {
                        token.ThrowIfCancellationRequested();
                        // A plain leaf has the same relative Transform targets for every
                        // instance: path zero is self and every other path is absent.
                        bool leaf = animators.Length > 1 && animator.Node.IsLeaf && animator.HasTransformHierarchy && !animator.ApplyRootMotion
                            && animator.AvatarFileId == 0 && animator.AvatarPathId == 0
                            && animator.ControllerFileId == 0 && animator.ControllerPathId != 0
                            && reader.ClassId(animator.Node.TransformInfo) == (int)AssetClassID.Transform;
                        if (leaf && leafClips != null && leafClips.TryGetValue(animator.ControllerPathId, out var shared)
                            && shared.Cost <= sharedWork)
                        {
                            sharedWork -= shared.Cost;
                            animatorProofs.Add(animator.WithClips(shared.Proof.ClipPathIds, shared.Proof.Clips));
                            continue;
                        }
                        if (++independentProofs > MaximumAnimatorProofs)
                            throw new ProofRejected("Prefab exceeds the bounded 128 independent Animator proofs.");
                        try
                        {
                            var proof = QualifyAnimator(reader, animator, nodes);
                            animatorProofs.Add(proof);
                            if (leaf && sharedWork > 0 && (leafClips == null || !leafClips.ContainsKey(animator.ControllerPathId)))
                            {
                                int cost = SharedTransformCost(proof);
                                if (cost <= sharedWork)
                                {
                                    leafClips ??= new Dictionary<long, (AnimatorTransformAnimatorProof, int)>();
                                    leafClips.Add(animator.ControllerPathId, (proof, cost));
                                }
                            }
                        }
                        catch (Exception failure) when (Unavailable(failure))
                        {
                            animatorProofs.Add(new AnimatorTransformAnimatorProof(animator.GameObject.PathId,
                                animator.Info.PathId, animator.ComponentIndex, animator.Node.Path, false,
                                failure.Message, animator.Enabled, animator.AvatarFileId, animator.AvatarPathId,
                                animator.ApplyRootMotion, animator.CullingMode,
                                animator.UpdateMode, animator.LinearVelocityBlending, animator.KeepControllerStateOnDisable,
                                animator.HasTransformHierarchy, animator.AllowConstantClipSamplingOptimization,
                                animator.ControllerFileId, animator.ControllerPathId,
                                Array.Empty<long>(), Array.Empty<AnimatorTransformClipProof>()));
                        }
                    }
                    var prefab = new AnimatorTransformPrefabProof(entry.Address, memberName, assets.file.Metadata.UnityVersion,
                        rootInfo.PathId, rootTransform.Info.PathId, true, null, animatorProofs,
                        hasLegacy ? ReadLegacyAnimations(reader, nodes, token) : null);
                    prefabs.Add(prefab);
                    if (animators.Any(a => a.Node.InCanvas))
                        prefab.ScreenOverlay = FindScreenOverlay(reader, nodes);

                    void ReadTransform(AssetFileInfo transformInfo, AssetTypeValueField transformTree,
                        int[] path, string relativeName, TransformNode parent)
                    {
                        token.ThrowIfCancellationRequested();
                        if (path.Length > MaximumHierarchyDepth)
                            throw new ProofRejected("Prefab hierarchy exceeds the bounded 256-Transform depth proof limit.");
                        if (!visitedTransforms.Add(transformInfo.PathId))
                            throw new ProofRejected("Transform hierarchy contains a cycle or a repeated child.");
                        if (nodes.Count >= MaximumHierarchyNodes)
                            throw new ProofRejected("Prefab hierarchy exceeds the bounded 4096-Transform proof limit.");
                        if (!IsHierarchyTransform(reader.ClassId(transformInfo)))
                            throw new ProofRejected("The hierarchy contains an unsupported transform type.");
                        var gameObjectPointer = Pointer(Field(transformTree, "m_GameObject"));
                        if (gameObjectPointer.FileId != 0 || gameObjectPointer.PathId == 0)
                            throw new ProofRejected("Transform owner is not a local GameObject.");
                        var gameObjectInfo = reader.Info(gameObjectPointer.PathId, (int)AssetClassID.GameObject);
                        if (gameObjectInfo == null)
                            throw new ProofRejected("Transform owner GameObject is missing or ambiguous.");
                        var gameObjectTree = reader.Tree(gameObjectInfo);
                        var name = String(Field(gameObjectTree, "m_Name"));
                        var components = reader.Components(gameObjectInfo, gameObjectTree);
                        var transformComponents = components.Where(component => IsHierarchyTransform(reader.ClassId(component.Info))).ToArray();
                        if (transformComponents.Length != 1 || transformComponents[0].Info.PathId != transformInfo.PathId)
                            throw new ProofRejected("GameObject component list does not have this exact unique Transform or RectTransform.");
                        var node = new TransformNode(transformInfo, transformTree, gameObjectInfo, gameObjectTree,
                            path, relativeName, components, parent, name.IndexOf('/') >= 0);
                        nodes.Add(node);
                        foreach (var component in components)
                        {
                            int componentType = reader.ClassId(component.Info);
                            if (componentType == (int)AssetClassID.Canvas) node.InCanvas = true;
                            if (componentType == (int)AssetClassID.AudioSource)
                            {
                                // Cache per node, not per curve. A direct audio binding requires a
                                // unique receiver, while activation can wake several local sources.
                                if (IsLocalOneShot(reader, component.Info, gameObjectInfo.PathId))
                                {
                                    if (node.OneShotCount >= 0) node.OneShotCount++;
                                    node.ActivationRequirements |= NativeAnimationRequirements.OneShotAudio;
                                }
                                else
                                {
                                    node.OneShotCount = -1;
                                    node.CanActivate = false;
                                }
                            }
                            else if (componentType == (int)AssetClassID.Animator)
                                node.ActivationRequirements |= NativeAnimationRequirements.NestedAnimator;
                            else if (componentType == (int)AssetClassID.SpriteRenderer)
                                node.ActivationRequirements |= NativeAnimationRequirements.SpriteRenderer;
                            else if (componentType == (int)AssetClassID.LineRenderer)
                                node.ActivationRequirements |= NativeAnimationRequirements.LineRenderer;
                            else if (componentType == (int)AssetClassID.TrailRenderer)
                            {
                                // Never let an activated trail destroy its owning hierarchy.
                                if (Flag(Field(reader.Tree(component.Info), "m_Autodestruct"))) node.CanActivate = false;
                                else node.ActivationRequirements |= NativeAnimationRequirements.TrailRenderer;
                            }
                            else if (componentType == (int)AssetClassID.MeshCollider)
                                node.ActivationRequirements |= NativeAnimationRequirements.MeshCollider;
                            else if (componentType == (int)AssetClassID.ParticleSystemForceField)
                            {
                                var force = reader.Tree(component.Info);
                                var forceOwner = Pointer(Field(force, "m_GameObject"));
                                var texture = Pointer(Field(Field(force, "m_Parameters"), "m_VectorField"));
                                if (forceOwner.FileId != 0 || forceOwner.PathId != gameObjectInfo.PathId || texture.FileId != 0 || texture.PathId != 0)
                                    node.CanActivate = false;
                                else node.ActivationRequirements |= NativeAnimationRequirements.ParticleForceField;
                            }
                            else if (componentType == (int)AssetClassID.Rigidbody || componentType == (int)AssetClassID.BoxCollider
                                || componentType == (int)AssetClassID.CapsuleCollider || componentType == (int)AssetClassID.SphereCollider
                                || componentType == (int)AssetClassID.TextMesh)
                                node.ActivationRequirements |= NativeAnimationRequirements.NativeActivationPeers;
                            else if (componentType == (int)AssetClassID.MonoBehaviour)
                                node.ActivationRequirements |= NativeAnimationRequirements.UnavailableScripts;
                            else if (!VisualComponent(componentType)) node.CanActivate = false;
                            if (componentType != (int)AssetClassID.Animator) continue;
                            var componentTree = reader.Tree(component.Info);
                            var owner = Pointer(Field(componentTree, "m_GameObject"));
                            if (owner.FileId != 0 || owner.PathId != gameObjectInfo.PathId)
                                throw new ProofRejected("Animator component does not point back to its exact owner GameObject.");
                            node.Animators.Add(ReadAnimator(component.Info, componentTree, component.Index, node, gameObjectInfo, reader.Layout));
                        }
                        var children = ArrayItems(Field(transformTree, "m_Children"));
                        node.IsLeaf = children.Count == 0;
                        for (int childIndex = 0; childIndex < children.Count; childIndex++)
                        {
                            var childPointer = Pointer(children[childIndex]);
                            if (childPointer.FileId != 0 || childPointer.PathId == 0)
                                throw new ProofRejected("Transform child is not a local nonzero PPtr.");
                            var childInfo = reader.HierarchyTransformInfo(childPointer.PathId);
                            if (childInfo == null)
                                throw new ProofRejected("Transform child is missing or has an unsupported transform type.");
                            var childTree = reader.Tree(childInfo);
                            var father = Pointer(Field(childTree, "m_Father"));
                            if (father.FileId != 0 || father.PathId != transformInfo.PathId)
                                throw new ProofRejected("Transform parent and child ownership do not agree.");
                            string childName = String(Field(reader.Tree(reader.GameObjectForTransform(childInfo, childTree)), "m_Name"));
                            string childPath = relativeName.Length == 0 ? childName : relativeName + "/" + childName;
                            ReadTransform(childInfo, childTree, path.Concat(new[] { childIndex }).ToArray(), childPath, node);
                        }
                        // Propagate once during the existing bounded walk, including inactive descendants.
                        if (parent != null)
                        {
                            parent.CanActivate &= node.CanActivate;
                            parent.ActivationRequirements |= node.ActivationRequirements;
                        }
                    }
                }
                catch (Exception failure) when (Unavailable(failure))
                {
                    prefabs.Add(HeldPrefab(entry.Address, memberName, assets.file.Metadata.UnityVersion, failure.Message));
                }
            }

        }

        internal AnimatorTransformProof Build() => prefabs.Count == 0 ? null : new AnimatorTransformProof(sourceSha256, prefabs);

        // Only a separate screen-space UI branch is optional for a model consumer.
        // Defer the incoming-reference scan until the consumer opts into isolation.
        private static (long, long, HashSet<long>)? FindScreenOverlay(MemberReader reader, List<TransformNode> nodes)
        {
            try
            {
                TransformNode root = null;
                foreach (var node in nodes)
                {
                    if (!node.InCanvas || node.Parent?.InCanvas == true) continue;
                    if (root != null || node.Parent == null) return null;
                    foreach (var component in node.Components)
                        if (reader.ClassId(component.Info) == (int)AssetClassID.Canvas
                            && Number(Field(reader.Tree(component.Info), "m_RenderMode")) == 0) root = node;
                    if (root == null) return null;
                }
                if (root == null) return null;
                for (var parent = root.Parent; parent != null; parent = parent.Parent)
                    if (parent.Animators.Count != 0) return null;
                var ids = new HashSet<long>();
                foreach (var node in nodes)
                {
                    if (!node.InCanvas) continue;
                    ids.Add(node.GameObjectInfo.PathId);
                    foreach (var component in node.Components)
                    {
                        ids.Add(component.Info.PathId);
                        switch ((AssetClassID)reader.ClassId(component.Info))
                        {
                            case AssetClassID.RectTransform:
                            case AssetClassID.CanvasRenderer:
                            case AssetClassID.Animator: break;
                            case AssetClassID.Canvas:
                                if (node != root) return null;
                                break;
                            case AssetClassID.MonoBehaviour:
                                var script = Pointer(Field(reader.Tree(component.Info), "m_Script"));
                                if (script.FileId != 0) return null;
                                var info = reader.Info(script.PathId, (int)AssetClassID.MonoScript);
                                if (info == null) return null;
                                var type = reader.Tree(info);
                                if (String(Field(type, "m_Namespace")) != "UnityEngine.UI"
                                    || String(Field(type, "m_AssemblyName")) != "UnityEngine.UI.dll") return null;
                                break;
                            default: return null;
                        }
                    }
                }
                return (root.Parent.TransformInfo.PathId, root.TransformInfo.PathId, ids);
            }
            catch (Exception failure) when (Unavailable(failure)) { return null; }
        }

        private List<LegacyTransformAnimationProof> ReadLegacyAnimations(MemberReader reader, List<TransformNode> nodes, CancellationToken token)
        {
            var result = new List<LegacyTransformAnimationProof>();
            foreach (var node in nodes)
            foreach (var component in node.Components)
            {
                if (reader.ClassId(component.Info) != (int)AssetClassID.Animation) continue;
                token.ThrowIfCancellationRequested();
                try
                {
                    var animation = reader.Tree(component.Info);
                    var clips = ArrayItems(Field(animation, "m_Animations"));
                    if (clips.Count != 1) continue;
                    var pointer = Pointer(clips[0]);
                    var primary = Pointer(Field(animation, "m_Animation"));
                    if (pointer.FileId != 0 || primary.FileId != 0 || pointer.PathId == 0 || primary.PathId != pointer.PathId) continue;
                    var info = reader.Info(pointer.PathId, (int)AssetClassID.AnimationClip);
                    if (info == null) continue;
                    var clip = reader.Tree(info);
                    if (!Boolean(Field(clip, "m_Legacy")) || Boolean(Field(clip, "m_Compressed"))
                        || Number(Field(clip, "m_MuscleClipSize")) != 0
                        || ArrayItems(Field(clip, "m_Events")).Count != 0
                        || ArrayItems(Field(clip, "m_FloatCurves")).Count != 0
                        || ArrayItems(Field(clip, "m_PPtrCurves")).Count != 0
                        || ArrayItems(Field(clip, "m_CompressedRotationCurves")).Count != 0) continue;
                    var bindings = Field(clip, "m_ClipBindingConstant");
                    if (ArrayItems(Field(bindings, "genericBindings")).Count != 0
                        || ArrayItems(Field(bindings, "pptrCurveMapping")).Count != 0) continue;

                    // Resolve each distinct relative curve path exactly once, including duplicate sibling names.
                    var paths = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var field in new[] { "m_PositionCurves", "m_RotationCurves", "m_EulerCurves", "m_ScaleCurves" })
                        foreach (var curve in ArrayItems(Field(clip, field)))
                            paths.Add(String(Field(curve, "path")));
                    if (paths.Count == 0 || paths.Contains(string.Empty) || paths.Count > nodes.Count) continue;
                    var found = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var child in nodes)
                    {
                        if (!IsPathPrefix(node.Path, child.Path)) continue;
                        string path = RelativePath(node.RootRelativePath, child.RootRelativePath);
                        if (paths.Contains(path) && (HasSlashNameBetween(node, child) || !found.Add(path)))
                            throw new ProofRejected("Ambiguous legacy Transform binding.");
                    }
                    if (found.Count == paths.Count)
                        result.Add(new LegacyTransformAnimationProof(node.Path, component.Index, String(Field(clip, "m_Name"))));
                }
                catch (Exception failure) when (Unavailable(failure))
                {
                    // Missing evidence holds this component only. Keep independent Animator proofs.
                }
            }
            return result;
        }

        private AnimatorTransformAnimatorProof QualifyAnimator(MemberReader reader, AnimatorRecord animator,
            IReadOnlyList<TransformNode> allNodes)
        {
            if (animator.Node.InCanvas && reader.ClassId(animator.Node.TransformInfo) == (int)AssetClassID.RectTransform)
                throw new ProofRejected("Animator on a Canvas RectTransform requires UI layout support.");
            bool passive = animator.ControllerFileId == 0 && animator.ControllerPathId == 0;
            var avatar = animator.AvatarFileId == 0 && animator.AvatarPathId != 0
                ? reader.Info(animator.AvatarPathId, (int)AssetClassID.Avatar) : null;
            bool passiveAvatar = passive && avatar != null;
            if (reader.Layout != AnimatorLayout.NativeTransform
                && !(reader.Layout == AnimatorLayout.PassiveAvatarOnly && passiveAvatar))
                throw new ProofRejected("Serialized Unity version is outside the supported native Transform binding schema.");
            if (!animator.HasTransformHierarchy || animator.AvatarFileId != 0
                || animator.AvatarPathId != 0 && avatar == null || !passiveAvatar && animator.ApplyRootMotion)
                throw new ProofRejected("Animator Avatar or root-motion behavior is outside the Transform-only proof.");
            if (passive)
                return new AnimatorTransformAnimatorProof(animator.GameObject.PathId, animator.Info.PathId,
                    animator.ComponentIndex, animator.Node.Path, !passiveAvatar,
                    passiveAvatar ? "A controllerless local Avatar requires a guarded passive owner." : null, animator.Enabled,
                    animator.AvatarFileId, animator.AvatarPathId, animator.ApplyRootMotion,
                    animator.CullingMode, animator.UpdateMode, animator.LinearVelocityBlending,
                    animator.KeepControllerStateOnDisable, animator.HasTransformHierarchy,
                    animator.AllowConstantClipSamplingOptimization, animator.ControllerFileId, animator.ControllerPathId,
                    Array.Empty<long>(), Array.Empty<AnimatorTransformClipProof>(), passiveAvatar);
            if (animator.ControllerFileId != 0 || animator.ControllerPathId == 0)
                throw new ProofRejected("AnimatorController is not a nonzero local PPtr.");
            if (avatar != null) ValidateGenericAvatar(reader.Tree(avatar));
            var controllerInfo = reader.Info(animator.ControllerPathId, (int)AssetClassID.AnimatorController);
            AssetTypeValueField overrides = null;
            if (controllerInfo == null)
            {
                var wrapper = reader.Info(animator.ControllerPathId, (int)AssetClassID.AnimatorOverrideController);
                if (wrapper == null) throw new ProofRejected("Animator controller is missing or has an unsupported type.");
                overrides = reader.Tree(wrapper);
                var original = Pointer(Field(overrides, "m_Controller"));
                if (original.FileId != 0 || original.PathId == 0
                    || (controllerInfo = reader.Info(original.PathId, (int)AssetClassID.AnimatorController)) == null)
                    throw new ProofRejected("AnimatorOverrideController requires a local base AnimatorController.");
            }
            var controller = reader.Tree(controllerInfo);
            var clipPointers = ArrayItems(Field(controller, "m_AnimationClips")).Select(Pointer).ToArray();
            if (clipPointers.Length > MaximumControllerClips)
                throw new ProofRejected("AnimatorController exceeds the bounded 256-clip proof limit.");
            foreach (var pointer in clipPointers)
                if (pointer.FileId != 0 || pointer.PathId == 0)
                    throw new ProofRejected("AnimatorController clip table contains a null or external PPtr.");
            var stateBehaviours = ArrayItems(Field(controller, "m_StateMachineBehaviours"));
            var behaviourDescription = Field(controller, "m_StateMachineBehaviourVectorDescription");
            if (stateBehaviours.Count != 0
                || ArrayItems(Field(behaviourDescription, "m_StateMachineBehaviourRanges")).Count != 0
                || ArrayItems(Field(behaviourDescription, "m_StateMachineBehaviourIndices")).Count != 0)
                throw new ProofRejected("AnimatorController has StateMachineBehaviour references or ranges.");
            var stateMachine = Field(controller, "m_Controller");
            // A controller with neither layers nor machines can be retained only if
            // the complete no-output proof below also succeeds.
            bool noLayers = ArrayItems(Field(stateMachine, "m_LayerArray")).Count == 0;
            bool noMachines = ArrayItems(Field(stateMachine, "m_StateMachineArray")).Count == 0;
            if (noLayers != noMachines || noLayers && clipPointers.Length != 0)
                throw new ProofRejected("AnimatorController has no supported packed state-machine graph.");
            // Packed motions address slots but can reuse the first slot for a repeated
            // local clip. Resolve each index before comparing the clip identities.
            var referenced = new Dictionary<long, AnimatorTransformClipProof>();
            CollectMotionClips(stateMachine, clipPointers, referenced);
            if (clipPointers.Length == 0) ValidateNoOutputController(stateMachine);
            ValidateControllerPointers(controller, clipPointers.Length);
            if (overrides != null) ResolveOverrides(reader, overrides, clipPointers, referenced);
            var animatorNode = animator.Node;
            var descendants = allNodes.Where(node => IsPathPrefix(animatorNode.Path, node.Path))
                .Select(node => new BindingTarget(node,
                    RelativePath(animatorNode.RootRelativePath, node.RootRelativePath), animatorNode.Path.Length,
                    HasSlashNameBetween(animatorNode, node))).ToArray();
            var clips = new List<AnimatorTransformClipProof>(clipPointers.Length);
            // Bindings are relative to this Animator. Verify each referenced clip once
            // and keep every serialized position in the consumer's original order.
            foreach (var pointer in clipPointers)
            {
                if (!referenced.TryGetValue(pointer.PathId, out var clip))
                    throw new ProofRejected("Packed AnimatorController motions do not close exactly over m_AnimationClips.");
                if (clip == null)
                {
                    var clipInfo = reader.Info(pointer.PathId, (int)AssetClassID.AnimationClip);
                    if (clipInfo == null) throw new ProofRejected("AnimatorController clip is missing or not class 74.");
                    clip = ReadNativeClip(reader, clipInfo, descendants);
                    referenced[pointer.PathId] = clip;
                }
                clips.Add(clip);
            }
            return animator.WithClips(clipPointers.Select(pointer => pointer.PathId), clips);
        }

        // Packed motions address the base table. Resolve replacements by original object
        // identity, once and simultaneously, and retain the base order and repeated slots.
        private static void ResolveOverrides(MemberReader reader, AssetTypeValueField controller, PPtr[] slots,
            Dictionary<long, AnimatorTransformClipProof> referenced)
        {
            var pairs = ArrayItems(Field(controller, "m_Clips"));
            if (pairs.Count > referenced.Count || controller.Children.Count != 3)
                throw new ProofRejected("AnimatorOverrideController has an unsupported table or layout.");
            var replacements = new Dictionary<long, PPtr>(pairs.Count);
            foreach (var pair in pairs)
            {
                var original = Pointer(Field(pair, "m_OriginalClip"));
                var replacement = Pointer(Field(pair, "m_OverrideClip"));
                if (pair.Children.Count != 2 || original.FileId != 0 || !referenced.ContainsKey(original.PathId)
                    || replacements.ContainsKey(original.PathId) || replacement.FileId != 0
                    || reader.Info(original.PathId, (int)AssetClassID.AnimationClip) == null)
                    throw new ProofRejected("AnimatorOverrideController requires unique local base clips and local replacements.");
                replacements.Add(original.PathId, replacement.PathId == 0 ? original : replacement);
            }
            for (int i = 0; i < slots.Length; i++)
            {
                var id = slots[i].PathId;
                if (!referenced.ContainsKey(id))
                    throw new ProofRejected("AnimatorOverrideController base clip is outside the packed motions.");
                if (replacements.TryGetValue(id, out var replacement)) slots[i] = replacement;
            }
            referenced.Clear();
            foreach (var slot in slots) referenced[slot.PathId] = null;
        }

        // Charge the total number of instance, clip and binding records visited
        // by the consumer, including repeated clip slots. Never share a receiver.
        private static int SharedTransformCost(AnimatorTransformAnimatorProof proof)
        {
            int cost = 1 + proof.Clips.Count;
            for (int i = 0; i < proof.Clips.Count; i++)
            {
                var clip = proof.Clips[i];
                cost += clip.Bindings.Count;
                if (cost > MaximumSharedAnimatorWork || clip.HasEmptyEvents
                    || clip.Requirements != NativeAnimationRequirements.None) return int.MaxValue;
                for (int j = 0; j < clip.Bindings.Count; j++)
                    if (clip.Bindings[j].TypeId != (int)AssetClassID.Transform) return int.MaxValue;
            }
            return cost;
        }

        private static void ValidateGenericAvatar(AssetTypeValueField tree)
        {
            var avatar = Field(tree, "m_Avatar");
            var skeleton = Field(Field(avatar, "m_AvatarSkeleton"), "data");
            var nodes = ArrayItems(Field(skeleton, "m_Node"));
            if (nodes.Count == 0 || nodes.Count > MaximumHierarchyNodes
                || ArrayItems(Field(skeleton, "m_ID")).Count != nodes.Count)
                throw new ProofRejected("Generic Avatar has no bounded native skeleton.");
            var human = Field(Field(avatar, "m_Human"), "data");
            if (Number(Field(avatar, "m_RootMotionBoneIndex")) != -1
                || ArrayItems(Field(avatar, "m_RootMotionSkeletonIndexArray")).Count != 0
                || ArrayItems(Field(Field(Field(avatar, "m_RootMotionSkeleton"), "data"), "m_Node")).Count != 0
                || ArrayItems(Field(avatar, "m_HumanSkeletonIndexArray")).Count != 0
                || ArrayItems(Field(avatar, "m_HumanSkeletonReverseIndexArray")).Count != 0
                || ArrayItems(Field(Field(Field(human, "m_Skeleton"), "data"), "m_Node")).Count != 0)
                throw new ProofRejected("Avatar contains humanoid or root-motion mapping.");
            foreach (var bone in ArrayItems(Field(human, "m_HumanBoneIndex")))
                if (Number(bone) != -1) throw new ProofRejected("Avatar contains a humanoid bone mapping.");
        }

        private static void ValidateNoOutputController(AssetTypeValueField controller)
        {
            // An empty clip table alone says nothing about packed motions, defaults or native IK.
            // With all output channels absent, retained state transitions cannot bind a scene property.
            var machines = ArrayItems(Field(controller, "m_StateMachineArray"));
            foreach (var layerPointer in ArrayItems(Field(controller, "m_LayerArray")))
            {
                var layer = Field(layerPointer, "data");
                long machineIndex = Number(Field(layer, "m_StateMachineIndex"));
                if (machineIndex < 0 || machineIndex >= machines.Count || Boolean(Field(layer, "m_IKPass")))
                    throw new ProofRejected("Empty AnimatorController has an invalid state-machine layer or native IK output.");
            }
            foreach (var machinePointer in machines)
            {
                var machine = Field(machinePointer, "data");
                var states = ArrayItems(Field(machine, "m_StateConstantArray"));
                long defaultState = Number(Field(machine, "m_DefaultState"));
                // An empty layer serializes zero as its default even though there is
                // no state to enter. Continue to verify the controller-wide defaults.
                if (states.Count == 0 && defaultState == 0
                    && ArrayItems(Field(machine, "m_AnyStateTransitionConstantArray")).Count == 0) continue;
                if (defaultState < 0 || defaultState >= states.Count)
                    throw new ProofRejected("Empty AnimatorController has no valid default state.");
                foreach (var statePointer in states)
                {
                    var state = Field(statePointer, "data");
                    if (ArrayItems(Field(state, "m_BlendTreeConstantArray")).Count != 0
                        || ArrayItems(Field(state, "m_BlendTreeConstantIndexArray")).Any(index => Number(index) != -1)
                        || Boolean(Field(state, "m_IKOnFeet")))
                        throw new ProofRejected("Empty AnimatorController contains a packed motion or native IK output.");
                }
            }
            if (ArrayItems(Field(Field(Field(controller, "m_Values"), "data"), "m_ValueArray")).Count != 0)
                throw new ProofRejected("Empty AnimatorController contains native value channels.");
            var defaults = Field(Field(controller, "m_DefaultValues"), "data");
            foreach (string name in new[] { "m_PositionValues", "m_QuaternionValues", "m_ScaleValues",
                "m_FloatValues", "m_IntValues", "m_BoolValues" })
                if (ArrayItems(Field(defaults, name)).Count != 0)
                    throw new ProofRejected("Empty AnimatorController contains native default-value outputs.");
        }

        private static readonly uint ActiveProperty = AnimationPathHash("m_IsActive");

        private static readonly uint EnabledProperty = AnimationPathHash("m_Enabled");
        private static readonly uint LineWidthProperty = AnimationPathHash("m_Parameters.widthMultiplier");
        private static readonly uint VolumeProperty = AnimationPathHash("m_Volume");
        private static readonly uint PlayOnAwakeProperty = AnimationPathHash("m_PlayOnAwake");

        // Native particle animation stores a field-path CRC, not a material property ID.
        // Only opt in to scalar parameters the owner preserves on its inactive clone.
        private static readonly Dictionary<uint, string[]> ParticleFields = ParticleFieldPaths();

        private static Dictionary<uint, string[]> ParticleFieldPaths()
        {
            var fields = new Dictionary<uint, string[]>();
            foreach (var path in new[] { "EmissionModule.rateOverTime.scalar", "NoiseModule.strength.scalar",
                "TrailModule.widthOverTrail.scalar", "ShapeModule.m_Scale.x", "ShapeModule.m_Scale.y", "ShapeModule.m_Scale.z" })
                fields.Add(AnimationPathHash(path), path.Split('.'));
            return fields;
        }

        private static void ValidateParticleTarget(MemberReader reader, TransformNode node, string[] path)
        {
            // Components already proved each back-reference. Resolve the paired native
            // receiver on this exact node, including when the system is inactive.
            AssetFileInfo system = null;
            int renderers = 0;
            foreach (var component in node.Components)
            {
                int type = reader.ClassId(component.Info);
                if (type == (int)AssetClassID.ParticleSystemRenderer) renderers++;
                if (type != (int)AssetClassID.ParticleSystem) continue;
                if (system != null) throw new ProofRejected("Particle animation target has multiple systems.");
                system = component.Info;
            }
            if (system == null || renderers != 1)
                throw new ProofRejected("Particle animation requires one system and its same-object renderer.");
            var field = reader.Tree(system);
            foreach (var part in path) field = Field(field, part);
            Float(field);
        }

        private static bool IsLocalOneShot(MemberReader reader, AssetFileInfo info, long gameObject)
        {
            var source = reader.Tree(info);
            var clip = source["m_audioClip"];
            if (clip.IsDummy) return false;
            var owner = Pointer(Field(source, "m_GameObject"));
            var audio = Pointer(clip);
            return owner.FileId == 0 && owner.PathId == gameObject && audio.FileId == 0 && audio.PathId != 0
                && reader.Info(audio.PathId, (int)AssetClassID.AudioClip) != null
                && !Flag(Field(source, "Loop")) && !Flag(Field(source, "Spatialize"));
        }

        private static bool VisualComponent(int type)
            => type == (int)AssetClassID.Transform || type == (int)AssetClassID.MeshFilter
                || type == (int)AssetClassID.MeshRenderer || type == (int)AssetClassID.SkinnedMeshRenderer
                || type == (int)AssetClassID.ParticleSystem || type == (int)AssetClassID.ParticleSystemRenderer;

        private static int NativeCurveWidth(MemberReader reader, TransformNode node, int typeId, int customType, uint attribute,
            ref NativeAnimationRequirements requirements, out bool unboundMaterial)
        {
            unboundMaterial = false;
            if (typeId == (int)AssetClassID.Transform)
            {
                int width = attribute == 2 ? 4 : attribute == 1 || attribute == 3 || attribute == 4 ? 3 : 0;
                if (width == 0 || customType != (attribute == 4 ? 4 : 0))
                    throw new ProofRejected("AnimationClip Transform binding uses an unknown property or curve encoding.");
                return width;
            }

            if (typeId == (int)AssetClassID.GameObject)
            {
                if (customType != 0 || attribute != ActiveProperty || node != null && !node.CanActivate)
                    throw new ProofRejected("GameObject animation requires m_IsActive on a supported descendant.");
                if (node != null) requirements |= node.ActivationRequirements;
                return 1;
            }

            if (typeId == (int)AssetClassID.AudioSource)
            {
                if (node == null || customType != 0 || attribute != EnabledProperty
                    && attribute != VolumeProperty && attribute != PlayOnAwakeProperty)
                    throw new ProofRejected("Audio animation requires a resolved native one-shot property.");
                if (node.OneShotCount != 1)
                    throw new ProofRejected("Audio animation requires exactly one local one-shot source.");
                requirements |= NativeAnimationRequirements.OneShotAudio;
                return 1;
            }

            if (typeId == (int)AssetClassID.ParticleSystem)
            {
                if (customType != 27 || !ParticleFields.TryGetValue(attribute, out var path))
                    throw new ProofRejected("AnimationClip particle binding requires a supported native scalar property.");
                if (node != null) ValidateParticleTarget(reader, node, path);
                requirements |= NativeAnimationRequirements.ParticleParameters;
                return 1;
            }

            // GenericBinding 22 uses the upper nibble for vector (0..3), colour (4..7)
            // or float (8). Each channel is one curve. Binding 20 names one blend shape.
            bool skinned = typeId == (int)AssetClassID.SkinnedMeshRenderer;
            bool material = customType == 22 && (attribute >> 28) <= 8;
            bool shape = customType == 20 && skinned;
            bool visibility = customType == 0 && attribute == EnabledProperty;
            bool line = typeId == (int)AssetClassID.LineRenderer;
            bool collider = typeId == (int)AssetClassID.MeshCollider;
            bool materialReference = typeId == (int)AssetClassID.MeshRenderer && customType == 21;
            bool spriteFrame = typeId == (int)AssetClassID.SpriteRenderer && customType == 23 && attribute == 0;
            bool widthCurve = line && customType == 29 && attribute == LineWidthProperty;
            if (spriteFrame)
                requirements |= NativeAnimationRequirements.SpriteFrames;
            else if (collider)
            {
                if (!visibility || node == null) throw new ProofRejected("MeshCollider animation requires a resolved enabled-state curve.");
                requirements |= NativeAnimationRequirements.MeshCollider;
            }
            else
            {
                if ((!line && !skinned && typeId != (int)AssetClassID.MeshRenderer) || (!material && !shape && !visibility && !widthCurve && !materialReference))
                    throw new ProofRejected("AnimationClip binding is outside the supported native property encodings.");
                if (line) requirements |= NativeAnimationRequirements.LineRenderer;
                if (visibility) requirements |= NativeAnimationRequirements.RendererVisibility;
            }
            if (node == null) return 1;
            // Every node already has exactly one Transform and a complete component list.
            // A clip reused by a different Animator may bind here. Keep its scalar in the
            // curve stream and record absence only for this Animator-relative target.
            if (material && node.Animators.Count <= 1 && node.Components.Length == 1 + node.Animators.Count)
            {
                unboundMaterial = true;
                return 1;
            }
            AssetFileInfo receiver = null;
            foreach (var component in node.Components)
            {
                if (reader.ClassId(component.Info) != typeId) continue;
                if (receiver != null) throw new ProofRejected("AnimationClip property has ambiguous receivers.");
                receiver = component.Info;
            }
            if (receiver == null) throw new ProofRejected("AnimationClip property has no matching receiver on the target.");
            if (materialReference)
            {
                var slots = ArrayItems(Field(reader.Tree(receiver), "m_Materials"));
                if (attribute >= slots.Count) throw new ProofRejected("Animated material slot is outside its renderer array.");
                requirements |= NativeAnimationRequirements.MaterialReference;
            }
            if (widthCurve) Float(Field(Field(reader.Tree(receiver), "m_Parameters"), "widthMultiplier"));
            if (collider) Flag(Field(reader.Tree(receiver), "m_Enabled"));
            return 1;
        }

        private static AnimatorTransformClipProof ReadNativeClip(MemberReader reader, AssetFileInfo info,
            IReadOnlyList<BindingTarget> animatorDescendants)
        {
            if (info.ByteSize > MaximumTypedObjectBytes) throw new ProofRejected("AnimationClip exceeds the bounded typed-read size.");
            var clip = reader.NativeAnimationClip(info, out var streamedWords);
            bool legacyBinding = reader.UnityVersion.StartsWith("2018.1.", StringComparison.Ordinal)
                || reader.UnityVersion.StartsWith("2018.2.", StringComparison.Ordinal);
            if (legacyBinding)
            {
                // The older packed clip has no summary flags. Its separate binding table
                // must be empty. The complete generic bindings and native curve stores
                // below remain the authority on every Transform output.
                var nativeClip = Field(Field(Field(clip, "m_MuscleClip"), "m_Clip"), "data");
                var packed = Field(Field(nativeClip, "m_Binding"), "data");
                if (!clip["m_HasGenericRootTransform"].IsDummy || !clip["m_HasMotionFloatCurves"].IsDummy
                    || ArrayItems(Field(packed, "m_ValueArray")).Count != 0)
                    throw new ProofRejected("The older AnimationClip does not match the empty packed binding profile.");
            }
            bool hasGenericRootTransform = !legacyBinding && Boolean(Field(clip, "m_HasGenericRootTransform"));
            if (Boolean(Field(clip, "m_Legacy")) || Boolean(Field(clip, "m_Compressed"))
                || !legacyBinding && Boolean(Field(clip, "m_HasMotionFloatCurves")))
                throw new ProofRejected("Legacy, compressed or motion-float AnimationClip data is unsupported.");
            foreach (string name in new[] { "m_RotationCurves", "m_CompressedRotationCurves", "m_EulerCurves",
                "m_PositionCurves", "m_ScaleCurves", "m_FloatCurves", "m_PPtrCurves" })
                if (ArrayItems(Field(clip, name)).Count != 0)
                    throw new ProofRejected("AnimationClip contains PPtr, component, material or non-native Transform curves.");
            // Some clips store a default event with no callback or payload. Preserve it
            // under the separate owner opt-in. ValidateClipPointers also checks its PPtr.
            var events = ArrayItems(Field(clip, "m_Events"));
            foreach (var entry in events)
            {
                var reference = Pointer(Field(entry, "objectReferenceParameter"));
                var muscle = Field(clip, "m_MuscleClip");
                float time = Float(Field(entry, "time"));
                float start = Float(Field(muscle, "m_StartTime"));
                float stop = Float(Field(muscle, "m_StopTime"));
                if (String(Field(entry, "functionName")) != "" || String(Field(entry, "data")) != ""
                    || !(start <= time && time <= stop) || float.IsInfinity(start) || float.IsInfinity(stop)
                    || Float(Field(entry, "floatParameter")) != 0
                    || Number(Field(entry, "intParameter")) != 0 || Number(Field(entry, "messageOptions")) != 0
                    || reference.FileId != 0 || reference.PathId != 0)
                    throw new ProofRejected("AnimationClip contains a callback or a non-default event field.");
            }
            var bindingConstant = Field(clip, "m_ClipBindingConstant");
            var mappingField = Field(bindingConstant, "pptrCurveMapping");
            var mappings = ArrayItems(mappingField);
            if (mappings.Count > MaximumBindingsPerClip)
                throw new ProofRejected("AnimationClip exceeds the object mapping limit.");
            // Only a homogeneous local reference table proves the type of every
            // sampled index without decoding ambiguous mixed-object channels.
            bool spriteTable = mappings.Count != 0 && reader.Info(Pointer(mappings[0]).PathId, (int)AssetClassID.Sprite) != null;
            var referenceClass = spriteTable ? AssetClassID.Sprite : AssetClassID.Material;
            foreach (var entry in mappings)
            {
                var pointer = Pointer(entry);
                if (pointer.FileId != 0 || pointer.PathId == 0 || reader.Info(pointer.PathId, (int)referenceClass) == null)
                    throw new ProofRejected("AnimationClip object curves require local " + referenceClass + " references.");
            }
            HashSet<AssetTypeValueField> scriptSlots = null;
            HashSet<int> referenceChannels = null;
            var serializedBindings = ArrayItems(Field(bindingConstant, "genericBindings"));
            if (serializedBindings.Count > MaximumBindingsPerClip)
                throw new ProofRejected("AnimationClip exceeds the bounded binding count.");
            var bindings = new List<AnimatorTransformBindingProof>();
            bool checkedMissingPaths = false;
            var requirements = NativeAnimationRequirements.None;
            bool bindsAnimatorRoot = false;
            int curveComponents = 0;
            foreach (var binding in serializedBindings)
            {
                uint pathHash = Unsigned(Field(binding, "path"));
                uint attribute = Unsigned(Field(binding, "attribute"));
                int typeId = checked((int)Number(Field(binding, "typeID")));
                int customType = checked((int)Number(Field(binding, "customType")));
                bool reference = Flag(Field(binding, "isPPtrCurve"));
                bool spriteFrame = typeId == (int)AssetClassID.SpriteRenderer && customType == 23;
                if (reference != (spriteFrame || typeId == (int)AssetClassID.MeshRenderer && customType == 21)
                    || reference && spriteTable != spriteFrame)
                    throw new ProofRejected("AnimationClip object-reference channel and local resource type differ.");
                var script = Pointer(Field(binding, "script"));
                bool scriptCurve = typeId == (int)AssetClassID.MonoBehaviour;
                if (script.FileId != 0 || (script.PathId != 0) != scriptCurve || scriptCurve &&
                    (customType != 0 || reader.Info(script.PathId, (int)AssetClassID.MonoScript) == null))
                    throw new ProofRejected("AnimationClip binding lacks a supported local script identity.");
                var isIntCurve = binding["isIntCurve"];
                if (isIntCurve != null && !isIntCurve.IsDummy && Flag(isIntCurve))
                    throw new ProofRejected("Integer/discrete curves are outside the supported native property schema.");
                BindingTarget target = null;
                foreach (var candidate in animatorDescendants)
                {
                    if (candidate.PathHash != pathHash) continue;
                    if (target != null) throw new ProofRejected("AnimationClip binding path is ambiguous below its Animator.");
                    target = candidate;
                }
                // A clip can be shared by different hierarchies. Keep every curve in its native
                // stream, but never treat a missing path as a binding on the Animator root.
                if (target == null && pathHash == 0)
                    throw new ProofRejected("AnimationClip has no Animator root.");
                if (target == null && !checkedMissingPaths)
                {
                    foreach (var item in animatorDescendants)
                        if (item.HasSlashName || item.Node.Path.Length != item.AnimatorRootPathLength
                            && String(Field(item.Node.GameObjectTree, "m_Name")).Length == 0)
                            throw new ProofRejected("AnimationClip binding path absence cannot be established below its Animator.");
                    checkedMissingPaths = true;
                }
                // RectTransform inherits Transform. Only accept the inherited native channels
                // outside Canvas layout. NativeCurveWidth still checks each property and encoding.
                if (target != null && reader.ClassId(target.Node.TransformInfo) == (int)AssetClassID.RectTransform
                    && (target.Node.InCanvas || typeId != (int)AssetClassID.Transform))
                    throw new ProofRejected("AnimationClip requires a UI or non-Transform binding on a RectTransform.");
                if (target != null && target.HasSlashName)
                    throw new ProofRejected("AnimationClip binding target contains a '/' inside a Transform name and cannot be resolved unambiguously.");
                if (typeId == (int)AssetClassID.GameObject && pathHash == 0)
                    throw new ProofRejected("An Animator cannot toggle its own GameObject.");
                if (reference)
                {
                    if (target == null || mappings.Count == 0)
                        throw new ProofRejected("Object-reference curves require a resolved target and mapping table.");
                    (referenceChannels ??= new HashSet<int>()).Add(curveComponents);
                }
                bool unboundMaterial = false;
                int components;
                if (scriptCurve)
                {
                    int receivers = 0;
                    if (target != null)
                        foreach (var component in target.Node.Components)
                        {
                            if (reader.ClassId(component.Info) != typeId) continue;
                            var receiver = Pointer(Field(reader.Tree(component.Info), "m_Script"));
                            if (receiver.FileId == 0 && receiver.PathId == script.PathId) receivers++;
                        }
                    if (receivers != 1) throw new ProofRejected("Script curve needs one exact local component.");
                    (scriptSlots ??= new HashSet<AssetTypeValueField>()).Add(Field(binding, "script"));
                    requirements |= NativeAnimationRequirements.UnavailableScripts;
                    components = 1;
                }
                else components = NativeCurveWidth(reader, target?.Node, typeId, customType, attribute,
                    ref requirements, out unboundMaterial);
                if (bindings.Any(existing => existing.TransformPathHash == pathHash && existing.Attribute == attribute
                    && existing.TypeId == typeId && existing.CustomType == customType))
                    throw new ProofRejected("AnimationClip contains a duplicate native property binding.");
                int[] targetPath = target == null ? Array.Empty<int>() : target.Node.Path.Skip(target.AnimatorRootPathLength).ToArray();
                if (typeId == (int)AssetClassID.Transform && pathHash == 0) bindsAnimatorRoot = true;
                bindings.Add(new AnimatorTransformBindingProof(pathHash, attribute, typeId, customType, targetPath, components, unboundMaterial));
                curveComponents = checked(curveComponents + components);
            }
            if (hasGenericRootTransform && !bindsAnimatorRoot)
                throw new ProofRejected("AnimationClip generic-root flag has no uniquely resolved Animator-root Transform binding.");
            if (mappings.Count != 0 && referenceChannels == null)
                throw new ProofRejected("AnimationClip has unused object-reference mappings.");
            ValidateClipPointers(clip, mappingField, scriptSlots);
            ValidateNativeTransformClip(clip, streamedWords, bindings, curveComponents, legacyBinding, referenceChannels, mappings.Count);
            return new AnimatorTransformClipProof(info.PathId, String(Field(clip, "m_Name")), bindings, events.Count != 0, requirements);
        }

        private static void ValidateNativeTransformClip(AssetTypeValueField clip, ArraySegment<byte> streamedWords,
            IReadOnlyList<AnimatorTransformBindingProof> bindings, int curveComponents, bool legacyBinding,
            HashSet<int> referenceChannels, int mappingCount)
        {
            var muscle = Field(clip, "m_MuscleClip");
            var nativeClip = Field(Field(muscle, "m_Clip"), "data");
            var streamed = Field(nativeClip, "m_StreamedClip");
            int streamedCurves = checked((int)Number(Field(streamed, "curveCount")));
            var streamedItems = ArrayItems(Field(streamed, "data"));
            var streamedData = new StreamedCurveWords(streamedItems, streamedWords);
            var constants = ArrayItems(Field(Field(nativeClip, "m_ConstantClip"), "data"));
            if (streamedCurves < 0 || streamedCurves > curveComponents || constants.Count != curveComponents - streamedCurves
                || streamedData.Count > MaximumStreamedCurveWords
                || streamedWords.Array == null && streamedItems.Any(value => value.Value == null || value.Value.ValueType != AssetValueType.UInt32))
                throw new ProofRejected("AnimationClip streamed curve count or dense sample payload is unsupported.");
            var denseClip = Field(nativeClip, "m_DenseClip");
            if (Number(Field(denseClip, "m_CurveCount")) != 0
                || ArrayItems(Field(denseClip, "m_SampleArray")).Count != 0)
                throw new ProofRejected("AnimationClip has dense curves outside the supported streamed Transform encoding.");
            if (constants.Count == 0)
            {
                if (curveComponents == 0 ? streamedData.Count != 0 : streamedData.Count == 0)
                    throw new ProofRejected("AnimationClip streamed curve count or dense sample payload is unsupported.");
                if (legacyBinding || referenceChannels != null)
                    ValidateMixedStreamFrames(streamedData, streamedCurves, referenceChannels, mappingCount);
            }
            else
            {
                // Keep the authored stream and constant suffix. Neither store may split a Transform property.
                int boundary = 0;
                for (int i = 0; i < bindings.Count && boundary < streamedCurves; i++)
                    boundary += bindings[i].CurveComponents;
                if (boundary != streamedCurves)
                    throw new ProofRejected("AnimationClip splits a Transform property across curve stores.");
                int channel = streamedCurves;
                foreach (var item in constants)
                {
                    float value = Float(item);
                    if (referenceChannels != null && referenceChannels.Contains(channel))
                        ValidateReferenceIndex(value, mappingCount);
                    channel++;
                    if (float.IsNaN(value) || float.IsInfinity(value))
                        throw new ProofRejected("AnimationClip has a non-finite constant Transform value.");
                }
                ValidateMixedStreamFrames(streamedData, streamedCurves, referenceChannels, mappingCount);
            }
            var indexArray = ArrayItems(Field(muscle, "m_IndexArray"));
            if (indexArray.Count != KnownMuscleIndexCount || indexArray.Any(value => Number(value) != -1))
                throw new ProofRejected("AnimationClip muscle indices reference unsupported humanoid or root-motion channels.");
            var valueDeltas = ArrayItems(Field(muscle, "m_ValueArrayDelta"));
            if (valueDeltas.Count != curveComponents
                || ArrayItems(Field(muscle, "m_ValueArrayReferencePose")).Count != 0)
                throw new ProofRejected("AnimationClip muscle value arrays do not match the known native Transform encoding.");
            int deltaChannel = 0;
            foreach (var delta in valueDeltas)
            {
                if (delta.TemplateField == null || delta.TemplateField.Type != "ValueDelta"
                    || delta.Children.Count != 2)
                    throw new ProofRejected("AnimationClip value delta does not use the version-known ValueDelta pair struct.");
                float start = Float(Field(delta, "m_Start"));
                float stop = Float(Field(delta, "m_Stop"));
                if (referenceChannels != null && referenceChannels.Contains(deltaChannel))
                {
                    ValidateReferenceIndex(start, mappingCount);
                    ValidateReferenceIndex(stop, mappingCount);
                }
                deltaChannel++;
                if (float.IsNaN(start) || float.IsInfinity(start) || float.IsNaN(stop) || float.IsInfinity(stop))
                    throw new ProofRejected("AnimationClip ValueDelta pair contains a non-finite float.");
            }
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct CurveWord
        {
            [FieldOffset(0)] internal uint Bits;
            [FieldOffset(0)] internal float Value;
        }

        private static void ValidateReferenceIndex(float index, int count)
        {
            if (!(index >= 0 && index < count && index == (int)index))
                throw new ProofRejected("AnimationClip object-reference index is outside its local mapping table.");
        }

        private readonly struct StreamedCurveWords
        {
            private readonly List<AssetTypeValueField> fields;
            private readonly ArraySegment<byte> bytes;

            internal StreamedCurveWords(List<AssetTypeValueField> fields, ArraySegment<byte> bytes)
            {
                this.fields = fields;
                this.bytes = bytes;
            }

            internal int Count => bytes.Array == null ? fields.Count : bytes.Count / sizeof(uint);
            internal uint this[int index] => bytes.Array == null ? Unsigned(fields[index])
                : BitConverter.ToUInt32(bytes.Array, bytes.Offset + index * sizeof(uint));
        }

        private static void ValidateMixedStreamFrames(StreamedCurveWords words, int streamedCurves,
            HashSet<int> referenceChannels, int mappingCount)
        {
            // Frame header is time and key count. Each key has a scalar index and four coefficient words.
            const uint infinity = 0x7f800000;
            const int keyWords = 5;
            var lastFrameByCurve = new int[streamedCurves];
            int cursor = 0, frame = 0, seen = 0;
            uint previousTime = 0;
            while (cursor + 2 <= words.Count)
            {
                uint rawTime = words[cursor++];
                uint keys = words[cursor++];
                if (rawTime == infinity && keys == 0 && cursor == words.Count && seen == streamedCurves)
                    return;
                if ((rawTime & 0x7fffffff) >= infinity || keys == 0 || keys > 2 * streamedCurves
                    || keys > (words.Count - cursor) / keyWords)
                    break;
                // Sort IEEE float words with ordinary unsigned comparisons, treating signed zeros as equal.
                if ((rawTime & 0x7fffffff) == 0) rawTime = 0;
                uint time = (rawTime & 0x80000000) != 0 ? ~rawTime : (rawTime ^ 0x80000000);
                if (frame != 0 && time <= previousTime) break;
                previousTime = time;
                frame++;
                uint previousIndex = uint.MaxValue;
                for (int i = 0; i < keys; i++)
                {
                    uint index = words[cursor];
                    if (index >= streamedCurves)
                        throw new ProofRejected("AnimationClip stream points outside its curve range.");
                    if (referenceChannels != null && referenceChannels.Contains((int)index))
                    {
                        // Object curves are stepped. A polynomial could produce an invalid index between keys.
                        for (int k = 1; k < keyWords - 1; k++)
                            if ((words[cursor + k] & 0x7fffffffu) != 0)
                                throw new ProofRejected("AnimationClip object-reference key must use step interpolation.");
                        var sample = new CurveWord { Bits = words[cursor + keyWords - 1] };
                        ValidateReferenceIndex(sample.Value, mappingCount);
                    }
                    if (lastFrameByCurve[index] == frame)
                    {
                        // A tangent change can store adjacent keys for the same sample.
                        // Preserve both polynomials in their original order. The fourth
                        // coefficient is the value at this frame and must agree exactly.
                        if (frame == 1 || index != previousIndex
                            || words[cursor - 1] != words[cursor + keyWords - 1])
                            throw new ProofRejected("AnimationClip has conflicting or nonadjacent keys for one curve.");
                        for (int k = 1; k < keyWords; k++)
                            if ((words[cursor - keyWords + k] & 0x7fffffff) >= infinity
                                || (words[cursor + k] & 0x7fffffff) >= infinity)
                                throw new ProofRejected("AnimationClip has non-finite paired curve coefficients.");
                        previousIndex = uint.MaxValue; // A third occurrence is not a pair.
                    }
                    else
                    {
                        if (lastFrameByCurve[index] == 0) seen++;
                        lastFrameByCurve[index] = frame;
                        previousIndex = index;
                    }
                    cursor += keyWords;
                }
            }
            if (words.Count != 0 || streamedCurves != 0)
                throw new ProofRejected("AnimationClip has an incomplete or malformed mixed Transform stream.");
        }

        private static void ValidateClipPointers(AssetTypeValueField clip, AssetTypeValueField validatedMappings, HashSet<AssetTypeValueField> scriptSlots)
        {
            Visit(clip);

            void Visit(AssetTypeValueField field)
            {
                if (ReferenceEquals(field, validatedMappings) || scriptSlots?.Contains(field) == true) return;
                if (field.TemplateField != null && field.TemplateField.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                {
                    var pointer = Pointer(field);
                    if (pointer.FileId != 0 || pointer.PathId != 0)
                        throw new ProofRejected("AnimationClip contains a non-null serialized object reference outside supported Transform float curves.");
                    return;
                }
                foreach (var child in field.Children) Visit(child);
            }
        }

        private static AnimatorRecord ReadAnimator(AssetFileInfo info, AssetTypeValueField tree, int componentIndex,
            TransformNode node, AssetFileInfo gameObject, AnimatorLayout layout)
        {
            var avatar = Pointer(Field(tree, "m_Avatar"));
            var controller = Pointer(Field(tree, "m_Controller"));
            var keepState = tree["m_KeepAnimatorStateOnDisable"];
            // The 2017.3/4 player layout predates both keep-state fields. The consumer
            // checks the loaded value on the source and clone before accepting a passive Avatar.
            if (keepState.IsDummy)
                keepState = layout == AnimatorLayout.PassiveAvatarOnly
                    ? tree["m_KeepAnimatorControllerStateOnDisable"] : Field(tree, "m_KeepAnimatorControllerStateOnDisable");
            else if (!tree["m_KeepAnimatorControllerStateOnDisable"].IsDummy)
                throw new ProofRejected("Animator serializes both names of its keep-state-on-disable field.");
            return new AnimatorRecord(info, gameObject, componentIndex, node, Flag(Field(tree, "m_Enabled")),
                avatar.FileId, avatar.PathId, Flag(Field(tree, "m_ApplyRootMotion")),
                checked((int)Number(Field(tree, "m_CullingMode"))), checked((int)Number(Field(tree, "m_UpdateMode"))),
                Flag(Field(tree, "m_LinearVelocityBlending")),
                !keepState.IsDummy && Boolean(keepState),
                Boolean(Field(tree, "m_HasTransformHierarchy")),
                Boolean(Field(tree, "m_AllowConstantClipSamplingOptimization")), controller.FileId, controller.PathId);
        }

        private static void ValidateControllerPointers(AssetTypeValueField controller, int clipCount)
        {
            int allowed = clipCount + ArrayItems(Field(controller, "m_StateMachineBehaviours")).Count;
            int seen = 0;
            Visit(controller, string.Empty);
            if (seen != allowed) throw new ProofRejected("AnimatorController contains unknown serialized PPtr fields.");

            void Visit(AssetTypeValueField field, string path)
            {
                if (field.TemplateField != null && field.TemplateField.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                {
                    if (!path.StartsWith("/m_AnimationClips/", StringComparison.Ordinal)
                        && !path.StartsWith("/m_StateMachineBehaviours/", StringComparison.Ordinal))
                        throw new ProofRejected("AnimatorController contains a PPtr outside its clip and empty behavior tables.");
                    seen++;
                    return;
                }
                foreach (var child in field.Children) Visit(child, path + "/" + child.FieldName);
            }
        }

        private static void CollectMotionClips(AssetTypeValueField field, PPtr[] slots,
            Dictionary<long, AnimatorTransformClipProof> referenced)
        {
            if (field.FieldName == "m_ClipID")
            {
                if (slots.Length == 0)
                    throw new ProofRejected("Empty AnimatorController clip table has packed motion references.");
                long index = Number(field);
                if (index < 0 || index >= slots.Length)
                    throw new ProofRejected("Packed AnimatorController motions do not close exactly over m_AnimationClips.");
                referenced[slots[index].PathId] = null;
                return;
            }
            foreach (var child in field.Children) CollectMotionClips(child, slots, referenced);
        }

        private static AnimatorTransformPrefabProof HeldPrefab(string address, string member, string version, string reason)
            => new AnimatorTransformPrefabProof(address, member, version, 0, 0, false, reason,
                Array.Empty<AnimatorTransformAnimatorProof>());

        private enum AnimatorLayout { Unsupported, PassiveAvatarOnly, NativeTransform }

        private static AnimatorLayout ClassifyAnimatorLayout(string value)
        {
            if (string.IsNullOrEmpty(value)) return AnimatorLayout.Unsupported;
            var parts = value.Split('.');
            if (parts.Length < 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)) return AnimatorLayout.Unsupported;
            if (major == 2017 && (minor == 3 || minor == 4) && parts.Length >= 3 && parts[2].Length != 0)
                return AnimatorLayout.PassiveAvatarOnly;
            return major == 6000 || major >= 2019 && major <= 2023 || major == 2018 && minor >= 1
                ? AnimatorLayout.NativeTransform : AnimatorLayout.Unsupported;
        }

        internal static uint AnimationPathHash(string path)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in Encoding.UTF8.GetBytes(path))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            return ~crc;
        }

        private static List<AssetTypeValueField> ArrayItems(AssetTypeValueField field)
        {
            if (field == null || field.IsDummy) throw new ProofRejected("Required serialized array field is absent.");
            var array = field.TemplateField.IsArray ? field : field["Array"];
            if (array == null || array.IsDummy || !array.TemplateField.IsArray
                || array.Value == null || array.Value.ValueType != AssetValueType.Array)
                throw new ProofRejected("Serialized field is not a readable array.");
            return array.Children;
        }

        private static AssetTypeValueField Field(AssetTypeValueField parent, string name)
        {
            if (parent == null || parent.IsDummy) throw new ProofRejected("Serialized owner field is absent.");
            var field = parent[name];
            if (field == null || field.IsDummy) throw new ProofRejected("Required serialized field '" + name + "' is absent.");
            return field;
        }

        private static string String(AssetTypeValueField field)
        {
            if (field.Value == null || field.Value.ValueType != AssetValueType.String)
                throw new ProofRejected("Serialized field '" + field.FieldName + "' is not a string.");
            return field.AsString;
        }

        private static bool Boolean(AssetTypeValueField field)
        {
            if (field.Value == null || field.Value.ValueType != AssetValueType.Bool)
                throw new ProofRejected("Serialized field '" + field.FieldName + "' is not a Boolean.");
            return field.AsBool;
        }

        private static float Float(AssetTypeValueField field)
        {
            if (field.TemplateField == null || field.TemplateField.Type != "float"
                || field.Value == null || field.Value.ValueType != AssetValueType.Float)
                throw new ProofRejected("Serialized field '" + field.FieldName + "' is not a float.");
            return field.AsFloat;
        }

        private static bool Flag(AssetTypeValueField field)
        {
            if (field.Value == null) throw new ProofRejected("Serialized flag '" + field.FieldName + "' is absent.");
            return field.Value.ValueType == AssetValueType.Bool ? field.AsBool : Number(field) != 0;
        }

        private static long Number(AssetTypeValueField field)
        {
            if (field.Value == null) throw new ProofRejected("Serialized integer field '" + field.FieldName + "' is absent.");
            var value = field.AsObject;
            if (!(value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong))
                throw new ProofRejected("Serialized field '" + field.FieldName + "' is not an integer.");
            if (value is ulong unsigned && unsigned > long.MaxValue)
                throw new ProofRejected("Serialized integer field '" + field.FieldName + "' exceeds Int64.");
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static uint Unsigned(AssetTypeValueField field)
        {
            long value = Number(field);
            if (value < 0 || value > uint.MaxValue) throw new ProofRejected("Serialized unsigned field is outside UInt32.");
            return (uint)value;
        }

        private static PPtr Pointer(AssetTypeValueField field)
            => new PPtr(checked((int)Number(Field(field, "m_FileID"))), Number(Field(field, "m_PathID")));

        private static bool Unavailable(Exception failure) => failure is ProofRejected || failure is InvalidDataException
            || failure is IOException || failure is NotSupportedException || failure is InvalidCastException
            || failure is EndOfStreamException || failure is ArgumentException || failure is InvalidOperationException
            || failure is KeyNotFoundException || failure is OverflowException || failure is FormatException
            || failure is IndexOutOfRangeException || failure is NullReferenceException;

        private sealed class MemberReader
        {
            private readonly AssetsManager manager;
            private readonly AssetsFileInstance assets;
            private readonly CancellationToken token;
            private readonly Func<long, AssetFileInfo> lookup;
            private readonly Dictionary<long, PPtr> projectedOwners = new Dictionary<long, PPtr>();
            private readonly Dictionary<long, AssetTypeValueField> trees = new Dictionary<long, AssetTypeValueField>();
            // A projected clip has an empty array field paired with raw words. Only the native proof reads it.
            private Dictionary<long, (AssetTypeValueField Tree, ArraySegment<byte> Words)> nativeClips;
            // Proof reads only inspect fields. Trees in this member can share template nodes.
            private readonly Dictionary<int, AssetTypeTemplateField> templates = new Dictionary<int, AssetTypeTemplateField>();
            private long typedObjectBytes;
            internal string UnityVersion => assets.file.Metadata.UnityVersion;
            internal AnimatorLayout Layout { get; }
            internal MemberReader(AssetsManager manager, AssetsFileInstance assets, Func<long, AssetFileInfo> lookup, CancellationToken token)
            {
                this.manager = manager; this.assets = assets; this.lookup = lookup; this.token = token;
                Layout = ClassifyAnimatorLayout(UnityVersion);
            }

            internal int ClassId(AssetFileInfo info) => info.GetTypeId(assets.file);
            internal AssetFileInfo Info(long pathId, int expectedType)
            {
                token.ThrowIfCancellationRequested();
                var info = lookup(pathId);
                return info != null && ClassId(info) == expectedType ? info : null;
            }
            internal AssetFileInfo HierarchyTransformInfo(long pathId)
            {
                token.ThrowIfCancellationRequested();
                var info = lookup(pathId);
                return info != null && IsHierarchyTransform(ClassId(info)) ? info : null;
            }

            private bool TryGetTree(AssetFileInfo info, out AssetTypeValueField tree)
            {
                token.ThrowIfCancellationRequested();
                if (info == null || info.ByteSize > MaximumTypedObjectBytes)
                    throw new ProofRejected("Serialized object is absent or exceeds the bounded typed-read size.");
                if (trees.TryGetValue(info.PathId, out tree)) return true;

                // A subsequent check can need the full object. Count a successfully
                // projected payload only once against the member budget.
                if (!projectedOwners.ContainsKey(info.PathId) && nativeClips?.ContainsKey(info.PathId) != true)
                {
                    typedObjectBytes = checked(typedObjectBytes + info.ByteSize);
                    if (typedObjectBytes > MaximumTypedMemberBytes)
                        throw new ProofRejected("Prefab Animator proof exceeds the bounded typed-member byte budget.");
                }
                return false;
            }

            internal AssetTypeValueField Tree(AssetFileInfo info)
            {
                if (!TryGetTree(info, out var tree))
                {
                    trees.Add(info.PathId, tree = manager.ReadObjectTree(assets, info, templates));
                    nativeClips?.Remove(info.PathId);
                }
                return tree;
            }

            internal AssetTypeValueField NativeAnimationClip(AssetFileInfo info, out ArraySegment<byte> streamedWords)
            {
                streamedWords = default;
                if (TryGetTree(info, out var tree)) return tree;
                if (nativeClips != null && nativeClips.TryGetValue(info.PathId, out var clip))
                {
                    streamedWords = clip.Words;
                    return clip.Tree;
                }

                tree = manager.ReadNativeAnimationClip(assets, info, templates, out streamedWords);
                if (streamedWords.Array == null) trees.Add(info.PathId, tree);
                else
                {
                    nativeClips ??= new Dictionary<long, (AssetTypeValueField, ArraySegment<byte>)>();
                    nativeClips.Add(info.PathId, (tree, streamedWords));
                }
                return tree;
            }

            private PPtr ComponentOwner(AssetFileInfo info)
            {
                if ((AssetClassID)ClassId(info) is not (AssetClassID.MeshRenderer or AssetClassID.MeshFilter
                    or AssetClassID.SkinnedMeshRenderer or AssetClassID.ParticleSystem or AssetClassID.ParticleSystemRenderer))
                    return Pointer(Field(Tree(info), "m_GameObject"));

                if (projectedOwners.TryGetValue(info.PathId, out var owner)) return owner;
                if (!TryGetTree(info, out var tree))
                {
                    var field = manager.ReadComponentOwner(assets, info, templates, out tree);
                    if (field != null)
                    {
                        owner = Pointer(field);
                        projectedOwners.Add(info.PathId, owner);
                        return owner;
                    }
                    trees.Add(info.PathId, tree);
                }
                return Pointer(Field(tree, "m_GameObject"));
            }

            internal AssetFileInfo GameObjectForTransform(AssetFileInfo transformInfo, AssetTypeValueField transformTree)
            {
                var pointer = Pointer(Field(transformTree, "m_GameObject"));
                if (pointer.FileId != 0 || pointer.PathId == 0) throw new ProofRejected("Transform owner is not a local GameObject.");
                var info = Info(pointer.PathId, (int)AssetClassID.GameObject);
                if (info == null) throw new ProofRejected("Transform owner GameObject is missing or ambiguous.");
                return info;
            }
            internal (AssetFileInfo Info, AssetTypeValueField Tree) GameObjectTransform(AssetFileInfo gameObjectInfo,
                AssetTypeValueField gameObjectTree)
            {
                var components = Components(gameObjectInfo, gameObjectTree);
                var transforms = components.Where(component => IsHierarchyTransform(ClassId(component.Info))).ToArray();
                if (transforms.Length != 1 || ClassId(transforms[0].Info) != (int)AssetClassID.Transform)
                    throw new ProofRejected("Prefab root must have one native Transform and no RectTransform replacement.");
                var transformTree = Tree(transforms[0].Info);
                var owner = Pointer(Field(transformTree, "m_GameObject"));
                if (owner.FileId != 0 || owner.PathId != gameObjectInfo.PathId)
                    throw new ProofRejected("Prefab root Transform does not point back to its exact GameObject.");
                var father = Pointer(Field(transformTree, "m_Father"));
                if (father.FileId != 0 || father.PathId != 0) throw new ProofRejected("AssetBundle prefab root Transform has an external parent.");
                return (transforms[0].Info, transformTree);
            }
            internal ComponentEntry[] Components(AssetFileInfo gameObjectInfo, AssetTypeValueField gameObjectTree)
            {
                var entries = ArrayItems(Field(gameObjectTree, "m_Component"));
                if (entries.Count > MaximumComponentsPerGameObject)
                    throw new ProofRejected("GameObject exceeds the bounded 1024-component proof limit.");
                var result = new ComponentEntry[entries.Count];
                for (int index = 0; index < entries.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var pointer = Pointer(Field(entries[index], "component"));
                    if (pointer.FileId != 0 || pointer.PathId == 0)
                        throw new ProofRejected("GameObject has an external, null or unsupported component PPtr.");
                    var componentInfo = lookup(pointer.PathId);
                    if (componentInfo == null) throw new ProofRejected("GameObject component PPtr is missing.");
                    var owner = ComponentOwner(componentInfo);
                    if (owner.FileId != 0 || owner.PathId != gameObjectInfo.PathId)
                        throw new ProofRejected("GameObject component does not point back to its exact owner.");
                    result[index] = new ComponentEntry(componentInfo, index);
                }
                return result;
            }
        }

        private sealed class TransformNode
        {
            internal readonly AssetFileInfo TransformInfo, GameObjectInfo;
            internal readonly AssetTypeValueField TransformTree, GameObjectTree;
            internal readonly int[] Path;
            internal readonly string RootRelativePath;
            internal readonly ComponentEntry[] Components;
            // The prefab root has no parent in this traversal.
            internal readonly TransformNode Parent;
            internal readonly bool NameHasSlash;
            internal bool InCanvas, IsLeaf;
            internal bool CanActivate = true;
            internal int OneShotCount;
            internal NativeAnimationRequirements ActivationRequirements;
            internal readonly List<AnimatorRecord> Animators = new List<AnimatorRecord>();
            internal TransformNode(AssetFileInfo transformInfo, AssetTypeValueField transformTree,
                AssetFileInfo gameObjectInfo, AssetTypeValueField gameObjectTree, int[] path,
                string animatorRelativePath, ComponentEntry[] components, TransformNode parent, bool nameHasSlash)
            { TransformInfo = transformInfo; TransformTree = transformTree; GameObjectInfo = gameObjectInfo;
                GameObjectTree = gameObjectTree; Path = path; RootRelativePath = animatorRelativePath; Components = components;
                Parent = parent; InCanvas = parent?.InCanvas == true; NameHasSlash = nameHasSlash; }
        }

        private sealed class BindingTarget
        {
            internal readonly TransformNode Node;
            internal readonly uint PathHash;
            internal readonly int AnimatorRootPathLength;
            internal readonly bool HasSlashName;
            internal BindingTarget(TransformNode node, string relativePath, int animatorRootPathLength, bool hasSlashName)
            { Node = node; PathHash = AnimationPathHash(relativePath); AnimatorRootPathLength = animatorRootPathLength; HasSlashName = hasSlashName; }
        }

        private sealed class AnimatorRecord
        {
            internal readonly AssetFileInfo Info, GameObject;
            internal readonly int ComponentIndex;
            internal readonly TransformNode Node;
            internal readonly bool Enabled, ApplyRootMotion, LinearVelocityBlending, KeepControllerStateOnDisable;
            internal readonly bool HasTransformHierarchy, AllowConstantClipSamplingOptimization;
            internal readonly int CullingMode, UpdateMode, ControllerFileId;
            internal readonly int AvatarFileId;
            internal readonly long AvatarPathId, ControllerPathId;
            internal AnimatorTransformAnimatorProof WithClips(IEnumerable<long> ids, IEnumerable<AnimatorTransformClipProof> clips)
                => new AnimatorTransformAnimatorProof(GameObject.PathId, Info.PathId, ComponentIndex, Node.Path, true, null,
                    Enabled, AvatarFileId, AvatarPathId, ApplyRootMotion, CullingMode, UpdateMode, LinearVelocityBlending,
                    KeepControllerStateOnDisable, HasTransformHierarchy, AllowConstantClipSamplingOptimization,
                    ControllerFileId, ControllerPathId, ids, clips);

            internal AnimatorRecord(AssetFileInfo info, AssetFileInfo gameObject, int componentIndex, TransformNode node,
                bool enabled, int avatarFileId, long avatarPathId, bool applyRootMotion, int cullingMode, int updateMode,
                bool linearVelocityBlending, bool keepControllerStateOnDisable, bool hasTransformHierarchy,
                bool allowConstantClipSamplingOptimization, int controllerFileId, long controllerPathId)
            { Info = info; GameObject = gameObject; ComponentIndex = componentIndex; Node = node; Enabled = enabled;
                AvatarFileId = avatarFileId; AvatarPathId = avatarPathId; ApplyRootMotion = applyRootMotion; CullingMode = cullingMode; UpdateMode = updateMode;
                LinearVelocityBlending = linearVelocityBlending; KeepControllerStateOnDisable = keepControllerStateOnDisable;
                HasTransformHierarchy = hasTransformHierarchy; AllowConstantClipSamplingOptimization = allowConstantClipSamplingOptimization;
                ControllerFileId = controllerFileId; ControllerPathId = controllerPathId; }
        }

        private sealed class ContainerEntry
        {
            internal readonly string Address;
            internal readonly int FileId;
            internal readonly long PathId;
            internal ContainerEntry(string address, int fileId, long pathId) { Address = address; FileId = fileId; PathId = pathId; }
        }

        private sealed class ComponentEntry
        {
            internal readonly AssetFileInfo Info;
            internal readonly int Index;
            internal ComponentEntry(AssetFileInfo info, int index) { Info = info; Index = index; }
        }

        private struct PPtr
        { internal readonly int FileId; internal readonly long PathId; internal PPtr(int fileId, long pathId) { FileId = fileId; PathId = pathId; } }

        private sealed class ProofRejected : Exception
        { internal ProofRejected(string message) : base(message) { } }

        private static bool IsPathPrefix(int[] prefix, int[] path)
        {
            if (prefix.Length > path.Length) return false;
            for (int index = 0; index < prefix.Length; index++) if (prefix[index] != path[index]) return false;
            return true;
        }

        private static bool HasSlashNameBetween(TransformNode animatorRoot, TransformNode target)
        {
            TransformNode current = target;
            while (current != null && current != animatorRoot)
            {
                if (current.NameHasSlash) return true;
                current = current.Parent;
            }
            if (current != animatorRoot)
                throw new ProofRejected("Animation target is outside its owning Animator hierarchy.");
            return false;
        }

        private static string RelativePath(string rootPath, string targetPath)
        {
            if (rootPath == targetPath) return string.Empty;
            if (rootPath.Length == 0) return targetPath;
            string prefix = rootPath + "/";
            if (!targetPath.StartsWith(prefix, StringComparison.Ordinal))
                throw new ProofRejected("Animation target is outside its owning Animator hierarchy.");
            return targetPath.Substring(prefix.Length);
        }
    }
}
