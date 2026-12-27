using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Distinct handle-and-prefab ownership for unchanged consumer objects in a tag-only identity derivative.</summary>
    /// <remarks>This is not a signed PathID getter. A trusted host retains the exact plan, audited staged routing receipt and native requests.
    /// It must issue prefab/all-assets requests from the completed create result, retain all borrowed objects and keep ownership alive
    /// through renderer release. Call on the Unity main thread outside rendering. Native lifetime and the complete unambiguous local
    /// prefab/Material/Shader association are validated here; native dependency/fallback execution and other inputs are not qualified.</remarks>
    public sealed class PreviewConsumerSubshaderOwnership
    {
        private sealed class Node
        {
            internal Transform Transform, Parent;
            internal Transform[] Children;
            internal Component[] Components;
            internal string Name;
            internal bool Active;
            internal Renderer[] Renderers;
        }
        private sealed class Slots
        {
            internal Renderer Renderer;
            internal Material[] Materials;
            internal Shader[] Shaders;
            internal bool Enabled;
        }
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly OriginalSubshaderIdentityPreviewPlan plan;
        private readonly OriginalContentLease shared;
        private readonly AssetBundleCreateRequest create;
        private readonly AssetBundleRequest prefabRequest, allAssetsRequest;
        private readonly AssetBundle bundle;
        private readonly GameObject prefab;
        private readonly Func<bool> ownerRetained;
        private readonly UObject[] assets;
        private readonly List<Node> nodes = new List<Node>();
        private readonly List<Slots> slots = new List<Slots>();
        private readonly Dictionary<Shader, ShaderConversionReport> reports = new Dictionary<Shader, ShaderConversionReport>();
        private readonly Dictionary<Shader, Node[]> shaderNodes = new Dictionary<Shader, Node[]>();
        private readonly Dictionary<long, Shader> shaderIds = new Dictionary<long, Shader>();
        private readonly Dictionary<Shader, long> nativeShaderIds = new Dictionary<Shader, long>();
        private readonly Dictionary<long, Material> materialIds = new Dictionary<long, Material>();
        private readonly Dictionary<Material, long> nativeMaterialIds = new Dictionary<Material, long>();
        private string failure;

        private PreviewConsumerSubshaderOwnership(OriginalSubshaderIdentityPreviewPlan plan, OriginalContentLease shared,
            AssetBundleCreateRequest create, AssetBundleRequest prefabRequest, AssetBundleRequest allAssetsRequest, Func<bool> ownerRetained)
        {
            this.plan = plan; this.shared = shared; this.create = create; this.prefabRequest = prefabRequest;
            this.allAssetsRequest = allAssetsRequest; this.ownerRetained = ownerRetained;
            bundle = create.assetBundle; prefab = prefabRequest.asset as GameObject; assets = (UObject[])allAssetsRequest.allAssets.Clone();
        }
        /// <summary>Proves one completed exact-plan consumer owner by parsing its entire selected original prefab.</summary>
        /// <param name="plan">Exact identity-only pair staged by the shared-only lease.</param>
        /// <param name="shared">Loaded retained shared-only lease for this exact plan instance.</param>
        /// <param name="routing">Audited consumer routing receipt used for the native create request.</param>
        /// <param name="create">Completed native create issued from the exact staged routing bytes.</param>
        /// <param name="prefabRequest">Completed selected-address request issued from that create result.</param>
        /// <param name="allAssetsRequest">Completed all-assets request issued from the same result.</param>
        /// <param name="ownerRetained">Host ownership check; false immediately on release, cancellation or native-owner failure. Must not mutate or reenter the loader.</param>
        /// <returns>An immutable association capability borrowing the exact native request lifetime.</returns>
        /// <exception cref="ArgumentException">A required owner or completed request is missing.</exception>
        /// <exception cref="InvalidDataException">An archive, prefab, local PPtr or native association disagrees or is ambiguous.</exception>
        /// <exception cref="NotSupportedException">A preceding derivative, external selected owner, changed lifetime or unsupported native owner is present.</exception>
        public static PreviewConsumerSubshaderOwnership Create(OriginalSubshaderIdentityPreviewPlan plan, OriginalContentLease shared,
            PreviewNativeConsumerArchive.Result routing, AssetBundleCreateRequest create, AssetBundleRequest prefabRequest,
            AssetBundleRequest allAssetsRequest, Func<bool> ownerRetained)
        {
            if (plan == null || shared == null || routing == null || create == null || prefabRequest == null || allAssetsRequest == null || ownerRetained == null)
                throw new ArgumentException("Exact retained plan, routing and native request owners are required.");
            if (!plan.IsTagOnly || !shared.OwnsTagOnlyPair(plan) || routing.InputSha256 != plan.Consumer.Sha256)
                throw new NotSupportedException("Consumer identity ownership requires the exact tag-only composed pair and routed consumer.");
            if (!create.isDone || !create.assetBundle || !prefabRequest.isDone || !(prefabRequest.asset is GameObject)
                || !allAssetsRequest.isDone || allAssetsRequest.allAssets == null || !ownerRetained() || !shared.IsLoaded)
                throw new ArgumentException("Complete retained consumer create, prefab and all-assets requests are required.");
            var result = new PreviewConsumerSubshaderOwnership(plan, shared, create, prefabRequest, allAssetsRequest, ownerRetained);
            result.ReadPrefab(); result.Validate();
            if (!plan.Consumer.Receipts.Any(receipt => result.shaderIds.ContainsKey(receipt.ShaderPathId)))
                throw new NotSupportedException("This consumer capability needs a selected original Shader with a reversible SubShader identity receipt.");
            return result;
        }
        private static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
        private static AssetTypeValueField Field(AssetTypeValueField value, string name)
        { var field = value[name]; Require(!field.IsDummy, "Consumer prefab field is absent: " + name); return field; }
        private static IList<AssetTypeValueField> Items(AssetTypeValueField value)
        { return value.TemplateField.IsArray ? value.Children : Field(value, "Array").Children; }
        private static long LocalPointer(AssetTypeValueField value, bool nullable = false)
        {
            Require(Field(value, "m_FileID").AsInt == 0, "Consumer identity requires every selected prefab, Material and Shader pointer to be local.");
            long id = Field(value, "m_PathID").AsLong; Require(nullable || id != 0, "A required consumer prefab pointer is null."); return id;
        }
        private void ReadPrefab()
        {
            var data = plan.Data;
            var members = data.Members.Where(member => member.Serialized && member.Role == ShaderConversion.Experimental.OriginalDependencies.OriginalArchiveRole.Consumer).ToArray();
            Require(members.Length == 1 && members[0].Id == data.ConsumerMemberId, "Consumer identity requires one exact serialized consumer member.");
            var manager = new AssetsManager();
            try
            {
                var archive = manager.LoadBundleFile(new MemoryStream(data.ConsumerBytes, false), "consumer-subshader-owner", true);
                int index = Enumerable.Range(0, archive.file.BlockAndDirInfo.DirectoryInfos.Count).Single(i => archive.file.GetFileName(i) == members[0].Name);
                var file = manager.LoadAssetsFileFromBundle(archive, index, false);
                var objects = file.file.AssetInfos.ToDictionary(info => info.PathId);
                AssetTypeValueField Tree(long id, int expected)
                {
                    Require(objects.TryGetValue(id, out var info) && info.GetTypeId(file.file) == expected, "Consumer prefab object identity/class differs.");
                    return manager.GetBaseField(file, info);
                }
                string Class(long id)
                {
                    Require(objects.TryGetValue(id, out var info), "Consumer component is absent.");
                    return Enum.GetName(typeof(AssetClassID), info.GetTypeId(file.file)) ?? info.GetTypeId(file.file).ToString();
                }
                long TransformId(long gameObject)
                {
                    var ids = Items(Field(Tree(gameObject, 1), "m_Component")).Select(component => LocalPointer(Field(component, "component"), true))
                        .Where(id => id != 0 && (Class(id) == "Transform" || Class(id) == "RectTransform")).ToArray();
                    Require(ids.Length == 1, "Consumer prefab needs one exact Transform per GameObject."); return ids[0];
                }
                Require(assets.All(value => value) && assets.Distinct().Count() == assets.Length && assets.Contains(prefab), "Consumer all-assets result has a missing/duplicate owner or omits its selected prefab.");
                var visited = new HashSet<long>(); var stack = new Stack<Tuple<long, Transform, long>>();
                stack.Push(Tuple.Create(TransformId(data.PrefabPathId), prefab.transform, 0L));
                while (stack.Count != 0)
                {
                    var item = stack.Pop(); Require(visited.Add(item.Item1), "Consumer prefab has a repeated/cyclic Transform.");
                    var transform = manager.GetBaseField(file, objects[item.Item1]);
                    Require(LocalPointer(Field(transform, "m_Father"), true) == item.Item3, "Consumer prefab Transform parent differs.");
                    var go = Tree(LocalPointer(Field(transform, "m_GameObject")), 1); var native = item.Item2;
                    Require(native && native.gameObject.name == Field(go, "m_Name").AsString && (item.Item3 != 0 || native.parent == null), "Consumer native prefab name or root parent differs.");
                    var children = Items(Field(transform, "m_Children")).Select(child => LocalPointer(child)).ToArray();
                    Require(children.Length == native.childCount, "Consumer serialized/native child counts differ.");
                    var rendererIds = Items(Field(go, "m_Component")).Select(component => LocalPointer(Field(component, "component"), true))
                        .Where(id => id != 0 && Class(id) != "CanvasRenderer" && Class(id).EndsWith("Renderer", StringComparison.Ordinal)).ToArray();
                    var renderers = native.GetComponents<Renderer>();
                    Require(renderers.Length == rendererIds.Length, "Consumer serialized/native renderer counts differ.");
                    var node = new Node { Transform = native, Parent = native.parent, Name = native.gameObject.name, Active = native.gameObject.activeSelf,
                        Children = Enumerable.Range(0, native.childCount).Select(native.GetChild).ToArray(), Components = native.GetComponents<Component>(), Renderers = renderers };
                    Require(node.Components.All(component => component), "Consumer prefab contains a missing native component.");
                    Require(Field(go, "m_IsActive").AsBool == node.Active, "Consumer native original activity differs."); nodes.Add(node);
                    for (int r = 0; r < rendererIds.Length; r++)
                    {
                        var renderer = renderers[r]; var tree = manager.GetBaseField(file, objects[rendererIds[r]]);
                        Require(renderer && renderer.GetType().Name == Class(rendererIds[r]), "Consumer native renderer type/order differs.");
                        var pointers = Items(Field(tree, "m_Materials")); var materials = renderer.sharedMaterials;
                        Require(pointers.Count == materials.Length && renderer.enabled == Field(tree, "m_Enabled").AsBool, "Consumer original renderer slots/enabled state differ.");
                        var owner = new Slots { Renderer = renderer, Materials = materials, Shaders = new Shader[materials.Length], Enabled = renderer.enabled }; slots.Add(owner);
                        for (int slot = 0; slot < pointers.Count; slot++)
                        {
                            long id = LocalPointer(pointers[slot], true); var material = materials[slot];
                            if (id == 0) { Require(ReferenceEquals(material, null), "Consumer authored-null Material is not literally null natively."); continue; }
                            Require(material && assets.Contains(material), "Consumer Material is absent from its completed native all-assets owner.");
                            Require(!materialIds.TryGetValue(id, out var priorMaterial) || priorMaterial == material, "One consumer Material ID maps to different native objects.");
                            Require(!nativeMaterialIds.TryGetValue(material, out long priorMaterialId) || priorMaterialId == id, "One native Material maps to different consumer IDs.");
                            materialIds[id] = material; nativeMaterialIds[material] = id;
                            long shaderId = LocalPointer(Field(Tree(id, 21), "m_Shader")); var shaderTree = Tree(shaderId, 48); var shader = material.shader;
                            Require(shader && assets.Contains(shader), "Consumer Shader is absent from its completed native all-assets owner.");
                            Require(!shaderIds.TryGetValue(shaderId, out var priorShader) || priorShader == shader, "One consumer Shader ID maps to different native objects.");
                            Require(!nativeShaderIds.TryGetValue(shader, out long priorShaderId) || priorShaderId == shaderId, "One native Shader maps to different consumer IDs.");
                            Require(shader.name == Field(Field(shaderTree, "m_ParsedForm"), "m_Name").AsString, "Consumer native Shader name differs from its serialized object.");
                            shaderIds[shaderId] = shader; nativeShaderIds[shader] = shaderId; owner.Shaders[slot] = shader;
                            var report = plan.Reports.SingleOrDefault(value => value.SerializedFile == members[0].Name && value.ShaderPathId == shaderId);
                            if (report != null) reports[shader] = report;
                        }
                    }
                    for (int child = children.Length - 1; child >= 0; child--) stack.Push(Tuple.Create(children[child], native.GetChild(child), item.Item1));
                }
            }
            finally { manager.UnloadAll(); }
            foreach (var shader in reports.Keys)
            {
                var ancestry = new HashSet<Transform>();
                foreach (var owner in slots.Where(owner => owner.Shaders.Contains(shader)))
                    for (var current = owner.Renderer.transform; current; current = current.parent) ancestry.Add(current);
                shaderNodes.Add(shader, nodes.Where(node => ancestry.Contains(node.Transform)).ToArray());
            }
        }
        private void CheckOwner()
        {
            if (Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Consumer identity ownership is Unity-main-thread scoped.");
            if (failure != null) throw new NotSupportedException(failure);
            if (!ownerRetained() || !shared.IsLoaded || !shared.OwnsTagOnlyPair(plan) || !create.isDone || create.assetBundle != bundle
                || !bundle || !prefab || !prefabRequest.isDone || prefabRequest.asset != prefab || !allAssetsRequest.isDone
                || !allAssetsRequest.allAssets.SequenceEqual(assets))
                throw new NotSupportedException("Consumer identity native request/plan ownership changed or release was requested.");
        }
        /// <summary>Revalidates the entire captured native prefab and request lifetime before Cull; failure latches.</summary>
        /// <exception cref="NotSupportedException">An original native binding, hierarchy/component owner or lifetime changed.</exception>
        public void Validate()
        {
            try
            {
                CheckOwner();
                foreach (var node in nodes) ValidateNode(node);
                foreach (var owner in slots) ValidateSlots(owner);
                foreach (var receipt in plan.Consumer.Receipts)
                    if (shaderIds.TryGetValue(receipt.ShaderPathId, out var shader)) receipt.ValidateTags(shader);
            }
            catch (NotSupportedException error) { failure = failure ?? error.Message; throw; }
        }
        private static void ValidateNode(Node node)
        {
            if (!node.Transform || node.Transform.parent != node.Parent || node.Transform.gameObject.name != node.Name
                || node.Transform.gameObject.activeSelf != node.Active || !node.Transform.GetComponents<Component>().SequenceEqual(node.Components)
                || !node.Transform.GetComponents<Renderer>().SequenceEqual(node.Renderers) || node.Transform.childCount != node.Children.Length
                || node.Children.Where((child, index) => !child || node.Transform.GetChild(index) != child).Any())
                throw new NotSupportedException("Consumer identity original prefab hierarchy/components changed.");
        }
        private static void ValidateSlots(Slots owner)
        {
            if (!owner.Renderer || owner.Renderer.enabled != owner.Enabled || !owner.Renderer.sharedMaterials.SequenceEqual(owner.Materials)
                || owner.Materials.Where((material, index) => ReferenceEquals(material, null)
                    ? !ReferenceEquals(owner.Shaders[index], null) : !material || material.shader != owner.Shaders[index] || !owner.Shaders[index]).Any())
                throw new NotSupportedException("Consumer identity original Material/Shader binding changed.");
        }
        internal void ValidateShader(Shader shader, ShaderConversionReport report)
        {
            try
            {
                CheckOwner();
                if (!shader || !reports.TryGetValue(shader, out var expected) || !ReferenceEquals(report, expected))
                    throw new NotSupportedException("Consumer identity Shader lost its exact original report/object association.");
                foreach (var node in shaderNodes[shader]) ValidateNode(node);
                foreach (var owner in slots.Where(owner => owner.Shaders.Contains(shader))) ValidateSlots(owner);
            }
            catch (NotSupportedException error) { failure = failure ?? error.Message; throw; }
        }
        internal PreviewSubshaderIdentityReceipt Receipt(Shader shader, ShaderConversionReport report)
        {
            ValidateShader(shader, report);
            return plan.Consumer.Receipts.Single(receipt => ReferenceEquals(receipt.Report, report));
        }
        internal byte[] SourceArtifact => plan.SourceData.ConsumerBytes;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewConsumerSubshaderOwnership ConsumerSubshaderOwnership;
        /// <summary>Associates tag-only identity through the distinct retained consumer-prefab capability, without claiming a signed PathID getter.</summary>
        /// <param name="ownership">Complete exact-plan native consumer proof, retained through registration release.</param>
        /// <param name="nativeShader">Exact original consumer Shader selected by its serialized prefab Material bindings.</param>
        /// <returns>A contract copy preserving all input policies; active primary selection still requires native GetTag(false).</returns>
        /// <exception cref="NotSupportedException">The ownership lifetime, bindings or existing input/scheduling policy does not qualify.</exception>
        /// <exception cref="InvalidDataException">The exact report, reversible source receipt or native tags disagree.</exception>
        public PreviewMonoShaderContract WithConsumerSubshaderIdentity(PreviewConsumerSubshaderOwnership ownership, Shader nativeShader)
        {
            if (ownership == null) throw new ArgumentNullException(nameof(ownership));
            if (Capture != null || NativeScheduling != null || NativeVariantSelection != null || NativeDepthProperty != null || ParticleRole != null)
                throw new NotSupportedException("Consumer identity association accepts tag-only original Shader contracts; other derivatives require their existing owning getters.");
            ownership.Validate();
            var receipt = ownership.Receipt(nativeShader, Report);
            var copy = BindSubshaderIdentity(receipt, ownership.SourceArtifact, nativeShader);
            copy.ConsumerSubshaderOwnership = ownership; return copy;
        }
    }
}
