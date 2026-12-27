using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        private const string Provenance = "Serialized prefab renderer/material PPtr graph";

        internal sealed class GraphPrefabSelection
        {
            internal string MemberId, MemberName;
            internal long PathId;
        }

        internal static GraphPrefabSelection SelectGraphPrefab(OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => ReadGraph(graph, (manager, members) => SelectGraphPrefab(manager, members, graph, assetAddress));

        internal static IReadOnlyList<string> GraphAssetAddresses(OriginalUnadmittedShaderGraphResult graph)
            => ReadGraph(graph, (manager, members) => (IReadOnlyList<string>)GraphContainers(manager, members, graph)
                .Select(entry => entry.Address).ToArray());

        internal static ShaderConversionReport SelectCurrentUrpForwardOwnerReport(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var stack = new Stack<SerializedAsset>();
                stack.Push(FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId)));
                var transforms = new HashSet<AssetIdentity>();
                var components = new HashSet<AssetIdentity>();
                SerializedAsset material = null;
                int rendererCount = 0;
                while (stack.Count != 0)
                {
                    var transform = stack.Pop();
                    if (!transforms.Add(transform.Identity))
                        throw new InvalidDataException("Current-forward original hierarchy has a cyclic or duplicate child Transform.");
                    var gameObject = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    RequireType(gameObject, AssetClassID.GameObject, "current-forward Transform GameObject");
                    var tree = GetBaseField(manager, gameObject.Member, gameObject.Info);
                    bool ownsTransform = false;
                    foreach (var entry in ArrayItems(Field(tree, "m_Component")))
                    {
                        var pointer = ReadPointer(Field(entry, "component"));
                        if (pointer.PathId == 0)
                            throw new NotSupportedException("Current-forward source hierarchy contains a null component.");
                        var component = Resolve(members, gameObject.Member, pointer, false);
                        if (!components.Add(component.Identity))
                            throw new InvalidDataException("Current-forward original hierarchy repeats a component owner.");
                        int type = component.Info.GetTypeId(component.Member.Assets.file);
                        if (type != (int)AssetClassID.Transform && type != (int)AssetClassID.MeshFilter && type != (int)AssetClassID.MeshRenderer)
                            throw new NotSupportedException("Current-forward source hierarchy requires only Transform, MeshFilter and MeshRenderer components.");
                        var componentTree = GetBaseField(manager, component.Member, component.Info);
                        var owner = Resolve(members, component.Member, ReadPointer(Field(componentTree, "m_GameObject")), false);
                        if (!owner.Identity.Equals(gameObject.Identity))
                            throw new InvalidDataException("Current-forward component differs from its owning original GameObject.");
                        if (type == (int)AssetClassID.Transform)
                        {
                            if (ownsTransform || !component.Identity.Equals(transform.Identity))
                                throw new InvalidDataException("Current-forward GameObject has a different or duplicate original Transform.");
                            ownsTransform = true;
                        }
                        if (type != (int)AssetClassID.MeshRenderer) continue;
                        rendererCount++;
                        foreach (var slot in ArrayItems(Field(componentTree, "m_Materials")))
                        {
                            var materialPointer = ReadPointer(slot);
                            if (materialPointer.PathId == 0)
                                throw new NotSupportedException("Current-forward source hierarchy contains a null Material slot.");
                            var selected = Resolve(members, component.Member, materialPointer, false);
                            RequireType(selected, AssetClassID.Material, "current-forward original Material");
                            if (material != null && !material.Identity.Equals(selected.Identity))
                                throw new NotSupportedException("Current-forward source hierarchy requires exactly one original Material identity.");
                            material = selected;
                        }
                    }
                    if (!ownsTransform)
                        throw new InvalidDataException("Current-forward child Transform is absent from its owning GameObject.");
                    foreach (var pointer in ArrayItems(Field(transform.Tree, "m_Children")))
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(pointer), false);
                        RequireTransformType(child, "current-forward child Transform");
                        child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform);
                        stack.Push(child);
                    }
                }
                if (rendererCount == 0 || material == null)
                    throw new NotSupportedException("Current-forward source hierarchy requires a renderer and one nonnull original Material.");
                var materialTree = GetBaseField(manager, material.Member, material.Info);
                var shaderPointer = ReadPointer(Field(materialTree, "m_Shader"));
                if (shaderPointer.PathId == 0)
                    throw new NotSupportedException("Current-forward source Material has no original Shader.");
                var shader = Resolve(members, material.Member, shaderPointer, false);
                RequireType(shader, AssetClassID.Shader, "current-forward original Material Shader");
                var owners = graph.Shaders.Where(record => record.MemberId == shader.Member.MemberId && record.PathId == shader.Info.PathId).ToArray();
                if (owners.Length != 1)
                    throw new InvalidDataException("Current-forward original Shader has no unique graph owner receipt.");
                var report = owners[0].Report;
                if (report == null)
                    throw new NotSupportedException("Current-forward original Material selects an unconverted Shader.");
                if (report.SerializedFile != shader.Member.Name || report.ShaderPathId != shader.Info.PathId)
                    throw new InvalidDataException("Current-forward Shader report differs from its original graph owner.");
                if (material.Member.Name != report.SerializedFile)
                    throw new NotSupportedException("Current-forward source Material must belong to the proved Shader's serialized member.");
                return report;
            });

        // Runtime preflight needs only shaders directly selected by original prefab renderer materials.
        // Converted dependency owners are transported unchanged in their original dependency graph;
        // retaining them does not claim that their fallback/pass execution has been qualified.
        internal static IReadOnlyList<ShaderConversionReport> SelectGraphMaterialReports(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool deferDormantSourceNullShaders = false)
            => SelectGraphMaterialReports(graph, assetAddress, false, deferDormantSourceNullShaders);

        internal static IReadOnlyList<ShaderConversionReport> SelectConsumerLocalGraphMaterialReports(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool deferDormantSourceNullShaders = false)
            => SelectGraphMaterialReports(graph, assetAddress, true, deferDormantSourceNullShaders);

        internal static IReadOnlyList<ShaderConversionReport> SelectGraphNativeTrailReports(OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool deferDormantSourceNullShaders = false)
        {
            var deferred = new HashSet<AssetIdentity>(SelectNonParticipatingShaderIdentities(graph, assetAddress));
            return ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                return CollectMaterialReports(manager, members, FindAsset(members[selection.MemberName], selection.PathId),
                    IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()), false, true, graph,
                    deferDormantSourceNullShaders: deferDormantSourceNullShaders, deferredInputShaders: deferred);
            });
        }

        internal static IReadOnlyList<ShaderConversionReport> SelectGraphNativeBillboardBodyTrailReports(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool deferDormantSourceNullShaders = false)
        {
            var deferred = new HashSet<AssetIdentity>(SelectNonParticipatingShaderIdentities(graph, assetAddress));
            return ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                return CollectMaterialReports(manager, members, FindAsset(members[selection.MemberName], selection.PathId),
                    IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()),
                    false, false, graph, deferDormantSourceNullShaders: deferDormantSourceNullShaders,
                    nativeBillboardBodyTrailOnly: true, deferredInputShaders: deferred);
            });
        }

        internal static IReadOnlyList<ShaderConversionReport> SelectNativeTrailReports(BundleConversionResult result, string assetAddress, bool deferDormantSourceNullShaders = false)
            => SelectNativeTrailReports(result, assetAddress, null, deferDormantSourceNullShaders);

        internal static bool TrySelectLocalNativeTrailReports(BundleConversionResult result, string assetAddress,
            out IReadOnlyList<ShaderConversionReport> reports, bool deferDormantSourceNullShaders = false)
        {
            bool externalRequired = false;
            reports = SelectNativeTrailReports(result, assetAddress, () => externalRequired = true, deferDormantSourceNullShaders);
            return !externalRequired;
        }

        private static IReadOnlyList<ShaderConversionReport> SelectNativeTrailReports(BundleConversionResult result,
            string assetAddress, Action missingExternalDependency, bool deferDormantSourceNullShaders)
        {
            var deferred = new HashSet<AssetIdentity>(SelectNonParticipatingShaderIdentities(result, assetAddress));
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(result.BundleBytes, false), "native-scheduling-selection", true);
                var members = LoadMembers(manager, bundle);
                return CollectMaterialReports(manager, members, FindPrefab(manager, members, assetAddress), IndexReports(result.Shaders),
                    false, true, missingExternalDependency: missingExternalDependency, deferDormantSourceNullShaders: deferDormantSourceNullShaders, deferredInputShaders: deferred);
            }
            finally { manager.UnloadAll(); }
        }

        private static IReadOnlyList<ShaderConversionReport> SelectGraphMaterialReports(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool consumerLocalOnly, bool deferDormantSourceNullShaders = false)
            => ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                return CollectMaterialReports(manager, members, FindAsset(members[selection.MemberName], selection.PathId),
                    IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()), consumerLocalOnly, false, graph, deferDormantSourceNullShaders: deferDormantSourceNullShaders);
            });

        private static IReadOnlyList<ShaderConversionReport> CollectMaterialReports(AssetsManager manager,
            Dictionary<string, BundleMember> members, SerializedAsset prefab,
            Dictionary<string, Dictionary<long, ShaderConversionReport>> reports, bool consumerLocalOnly, bool nativeTrailsOnly,
            OriginalUnadmittedShaderGraphResult graph = null, Action missingExternalDependency = null, bool deferDormantSourceNullShaders = false,
            bool ignoreUnconverted = false, bool nativeBillboardBodyTrailOnly = false, Dictionary<AssetIdentity, bool> inputDemand = null,
            ISet<AssetIdentity> deferredInputShaders = null, Dictionary<AssetIdentity, AssetIdentity> nonParticipatingBodyMaterials = null,
            Dictionary<AssetIdentity, AssetIdentity> nonParticipatingSourceNullBodies = null, ISet<AssetIdentity> materialOwnerIdentities = null)
        {
                var selected = new List<ShaderConversionReport>();
                var trailReports = new HashSet<ShaderConversionReport>();
                var billboardBodyTrailReports = new HashSet<ShaderConversionReport>();
                var visited = new HashSet<AssetIdentity>();
                var stack = new Stack<SerializedAsset>();
                stack.Push(FindTransform(manager, members, prefab));
                while (stack.Count != 0)
                {
                    var transform = stack.Pop();
                    if (!visited.Add(transform.Identity))
                        throw new InvalidDataException("Original graph prefab Transform child references contain a cycle or duplicate.");
                    var gameObject = Resolve(members, transform.Member, ReadPointer(Field(transform.Tree, "m_GameObject")), false);
                    RequireType(gameObject, AssetClassID.GameObject, "graph Transform GameObject");
                    var gameObjectTree = GetBaseField(manager, gameObject.Member, gameObject.Info);
                    foreach (var component in ArrayItems(Field(gameObjectTree, "m_Component")))
                    {
                        var pointer = ReadPointer(Field(component, "component"));
                        if (pointer.PathId == 0) continue;
                        var renderer = Resolve(members, gameObject.Member, pointer, false);
                        if (renderer.Info.GetTypeId(renderer.Member.Assets.file) == (int)AssetClassID.CanvasRenderer
                            || !ClassName(renderer).EndsWith("Renderer", StringComparison.Ordinal)) continue;
                        var tree = GetBaseField(manager, renderer.Member, renderer.Info);
                        var slots = ArrayItems(Field(tree, "m_Materials"));
                        bool billboardBodyTrail = nativeBillboardBodyTrailOnly
                            && renderer.Info.GetTypeId(renderer.Member.Assets.file) == (int)AssetClassID.ParticleSystemRenderer
                            && !Field(tree, "m_RenderMode").IsDummy
                            && Field(tree, "m_RenderMode").AsInt == (int)ParticleSystemRenderMode.Billboard
                            && slots.Count == 2
                            && HasEnabledParticleTrails(manager, members, gameObject.Member, gameObjectTree);
                        var rendererBillboardReports = new Dictionary<int, ShaderConversionReport>();
                        if (!consumerLocalOnly && graph != null && (IsNoGeometryFontRenderer(manager, members, renderer, graph)
                            || TryGetIgnoredTextSource(manager, members, renderer, graph, out _, out _))) continue;
                        bool deferredRenderer = deferDormantSourceNullShaders
                            && HasAuthoredDormantSourceNullShader(manager, members, transform, renderer, tree, slots);
                        if (deferredRenderer && materialOwnerIdentities == null) continue;
                        for (int slot = 0; slot < slots.Count; slot++)
                        {
                            var materialPointer = ReadPointer(slots[slot]);
                            if (materialPointer.PathId == 0) continue;
                            if (consumerLocalOnly && materialPointer.FileId != 0)
                                throw new NotSupportedException("The separate legacy consumer requires every selected Material to be consumer-local.");
                            var material = TryResolve(members, renderer.Member, materialPointer, missingExternalDependency != null);
                            if (material == null)
                            {
                                missingExternalDependency();
                                continue;
                            }
                            RequireType(material, AssetClassID.Material, "graph renderer Material");
                            materialOwnerIdentities?.Add(material.Identity);
                            if (deferredRenderer) continue;
                            var materialTree = GetBaseField(manager, material.Member, material.Info);
                            var shaderPointer = ReadPointer(Field(materialTree, "m_Shader"));
                            if (shaderPointer.PathId == 0)
                            {
                                if (shaderPointer.FileId == 0 && nonParticipatingSourceNullBodies != null
                                    && HasNonParticipatingInputUse(manager, members, renderer, tree, gameObjectTree, slot, slots)
                                    && Field(tree, "m_Enabled").AsBool
                                    && !HasAuthoredDormantSourceNullShader(manager, members, transform, renderer, tree, slots))
                                    nonParticipatingSourceNullBodies[renderer.Identity] = material.Identity;
                                continue;
                            }
                            if (consumerLocalOnly && shaderPointer.FileId != 0)
                                throw new NotSupportedException("The separate legacy consumer requires every selected Material Shader to be consumer-local.");
                            var shader = TryResolve(members, material.Member, shaderPointer, missingExternalDependency != null);
                            if (shader == null)
                            {
                                missingExternalDependency();
                                continue;
                            }
                            RequireType(shader, AssetClassID.Shader, "graph Material Shader");
                            if (consumerLocalOnly && (graph.Members.Single(record => record.MemberId == material.Member.MemberId).Archive != OriginalArchiveRole.Consumer
                                || graph.Members.Single(record => record.MemberId == shader.Member.MemberId).Archive != OriginalArchiveRole.Consumer))
                                throw new NotSupportedException("The separate legacy consumer selected a Material or Shader outside its consumer archive.");
                            if (inputDemand != null)
                            {
                                bool participates = !HasNonParticipatingInputUse(manager, members, renderer, tree, gameObjectTree, slot, slots);
                                inputDemand[shader.Identity] = participates || inputDemand.TryGetValue(shader.Identity, out bool priorDemand) && priorDemand;
                                if (!participates && nonParticipatingBodyMaterials != null) nonParticipatingBodyMaterials[renderer.Identity] = material.Identity;
                            }
                            if (deferredInputShaders?.Contains(shader.Identity) == true) continue;
                            if (!reports.TryGetValue(shader.Member.Name, out var fileReports)
                                || !fileReports.TryGetValue(shader.Info.PathId, out var report))
                            {
                                if (ignoreUnconverted) continue;
                                throw new InvalidDataException("An original graph renderer Material selects an unconverted Shader at " + Describe(shader) + ".");
                            }
                            if (!selected.Contains(report)) selected.Add(report);
                            if (billboardBodyTrail && slot < 2) rendererBillboardReports[slot] = report;
                            bool trail = renderer.Info.GetTypeId(renderer.Member.Assets.file) == (int)AssetClassID.ParticleSystemRenderer
                                && slot == 1 && !Field(tree, "m_RenderMode").IsDummy
                                && Field(tree, "m_RenderMode").AsInt == (int)ParticleSystemRenderMode.None;
                            if (trail)
                            {
                                trailReports.Add(report);
                            }
                        }
                        if (billboardBodyTrail && rendererBillboardReports.Count == 2)
                        {
                            billboardBodyTrailReports.Add(rendererBillboardReports[0]);
                            billboardBodyTrailReports.Add(rendererBillboardReports[1]);
                        }
                    }
                    foreach (var childPointerField in ArrayItems(Field(transform.Tree, "m_Children")))
                    {
                        var child = Resolve(members, transform.Member, ReadPointer(childPointerField), false);
                        RequireTransformType(child, "graph prefab child Transform");
                        child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, transform);
                        stack.Push(child);
                    }
                }
                return (IReadOnlyList<ShaderConversionReport>)(nativeTrailsOnly ? selected.Where(trailReports.Contains).ToList()
                    : nativeBillboardBodyTrailOnly ? selected.Where(billboardBodyTrailReports.Contains).ToList() : selected).AsReadOnly();
        }

        private static bool HasEnabledParticleTrails(AssetsManager manager,
            Dictionary<string, BundleMember> members, BundleMember gameObjectMember, AssetTypeValueField gameObjectTree)
        {
            var particleSystems = new List<SerializedAsset>();
            foreach (var component in ArrayItems(Field(gameObjectTree, "m_Component")))
            {
                var pointer = ReadPointer(Field(component, "component"));
                if (pointer.PathId == 0) continue;
                var asset = Resolve(members, gameObjectMember, pointer, false);
                if (asset.Info.GetTypeId(asset.Member.Assets.file) == (int)AssetClassID.ParticleSystem)
                    particleSystems.Add(asset);
            }

            // A serialized renderer uses GetComponent<ParticleSystem>() at runtime. With
            // multiple systems on one object, the source-to-runtime association is not
            // established by this graph reader, so leave the special route unselected.
            if (particleSystems.Count != 1) return false;
            var particleTree = GetBaseField(manager, particleSystems[0].Member, particleSystems[0].Info);
            var trailModule = particleTree["TrailModule"];
            if (trailModule == null || trailModule.IsDummy) return false;
            var enabled = Field(trailModule, "enabled");
            if (enabled.Value == null || enabled.Value.ValueType != AssetValueType.Bool)
                throw new InvalidDataException("The serialized ParticleSystem TrailModule.enabled field is not a Boolean.");
            return enabled.AsBool;
        }

        private static bool IsNoGeometryFontRenderer(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset renderer, OriginalUnadmittedShaderGraphResult graph)
        {
            SerializedNoGeometryRendererProof.SourceObject Read(long id)
            {
                var asset = FindAsset(renderer.Member, id);
                return new SerializedNoGeometryRendererProof.SourceObject { PathId = id,
                    ClassId = asset.Info.GetTypeId(asset.Member.Assets.file), Tree = GetBaseField(manager, asset.Member, asset.Info) };
            }
            var source = Read(renderer.Info.PathId);
            if (!SerializedNoGeometryRendererProof.Matches(source, Read)) return false;
            var slots = ArrayItems(Field(source.Tree, "m_Materials"));
            if (slots.Count == 0) return false;
            bool nonNull = false;
            foreach (var slot in slots)
            {
                var pointer = ReadPointer(slot);
                if (pointer.PathId == 0) continue;
                var material = Resolve(members, renderer.Member, pointer, false);
                RequireType(material, AssetClassID.Material, "geometryless renderer Material");
                if (!graph.FontExcludedObjects.Any(record => record.MemberId == material.Member.MemberId
                    && record.PathId == material.Info.PathId && record.ClassId == 21)) return false;
                nonNull = true;
            }
            return nonNull;
        }

        internal static IReadOnlyList<ShaderConversionReport> SelectMaterialReports(BundleConversionResult result, string assetAddress,
            bool deferDormantSourceNullShaders)
        {
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(result.BundleBytes, false), "dormant-shader-selection", true);
                var members = LoadMembers(manager, bundle);
                var prefab = FindPrefab(manager, members, assetAddress); var reports = IndexReports(result.Shaders);
                var selected = new HashSet<ShaderConversionReport>(CollectMaterialReports(manager, members, prefab, reports, false, false,
                    deferDormantSourceNullShaders: deferDormantSourceNullShaders, ignoreUnconverted: true, missingExternalDependency: () => { }));
                return (IReadOnlyList<ShaderConversionReport>)result.Shaders.Where(selected.Contains).ToArray();
            }
            finally { manager.UnloadAll(); }
        }

        private static bool HasAuthoredDormantSourceNullShader(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset transform, SerializedAsset renderer, AssetTypeValueField tree, IReadOnlyList<AssetTypeValueField> slots)
        {
            var type = ClassName(renderer);
            if (type != nameof(MeshRenderer) && type != nameof(ParticleSystemRenderer)) return false;
            bool dormant = !Field(tree, "m_Enabled").AsBool;
            var current = transform; var visited = new HashSet<AssetIdentity>();
            while (!dormant)
            {
                if (!visited.Add(current.Identity)) throw new InvalidDataException("Dormant source-null ancestry contains a cycle.");
                var father = ReadPointer(Field(current.Tree, "m_Father"));
                if (father.PathId == 0) break;
                var go = Resolve(members, current.Member, ReadPointer(Field(current.Tree, "m_GameObject")), false);
                dormant = !Field(GetBaseField(manager, go.Member, go.Info), "m_IsActive").AsBool;
                current = Resolve(members, current.Member, father, false);
                RequireTransformType(current, "dormant source-null ancestor");
                current.Tree = GetBaseField(manager, current.Member, current.Info);
            }
            if (!dormant) return false;
            foreach (var slot in slots)
            {
                var pointer = ReadPointer(slot); if (pointer.PathId == 0) continue;
                var material = TryResolve(members, renderer.Member, pointer, true);
                if (material == null) continue;
                RequireType(material, AssetClassID.Material, "dormant source-null Material");
                var shader = ReadPointer(Field(GetBaseField(manager, material.Member, material.Info), "m_Shader"));
                if (shader.FileId == 0 && shader.PathId == 0) return true;
            }
            return false;
        }

        internal static IReadOnlyDictionary<Shader, ShaderConversionReport> Map(GameObject sourcePrefab,
            string assetAddress, OriginalUnadmittedShaderGraphResult graph, JObject diagnostics,
            Func<string, long, UnityEngine.Object> graphObjectResolver, IDictionary<Material, AssetIdentity> materialOwners = null, IDictionary<Material, Shader> deferredSourceNullShaders = null,
            IDictionary<MeshRenderer, Material[]> noGeometryOwners = null, IDictionary<Shader, AssetIdentity> shaderOwners = null,
            IDictionary<MeshRenderer, TextMesh> ignoredTextOwners = null,
            IDictionary<Material, AssetIdentity> nonParticipatingSourceNullMaterials = null,
            IDictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity> sourceNullSprites = null)
        {
            if (!sourcePrefab) throw new ArgumentNullException(nameof(sourcePrefab));
            if (diagnostics == null) throw new ArgumentNullException(nameof(diagnostics));
            if (graphObjectResolver == null) throw new ArgumentNullException(nameof(graphObjectResolver));
            return ReadGraph(graph, (manager, members) =>
            {
                var reports = IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray());
                var unchanged = new HashSet<AssetIdentity>(graph.Shaders.Where(shader => shader.Report == null)
                    .Select(shader => new AssetIdentity(shader.MemberName, shader.PathId)));
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var prefab = FindAsset(members[selection.MemberName], selection.PathId);
                var map = new Dictionary<Shader, ShaderConversionReport>();
                var entries = new JArray();
                var attempt = BeginIdentityAttempt(diagnostics, entries);
                TraversePrefab(manager, members, prefab, sourcePrefab, reports, unchanged, map, entries, graphObjectResolver, materialOwners, deferredSourceNullShaders,
                    graph, noGeometryOwners, shaderOwners, ignoredTextOwners, nonParticipatingSourceNullMaterials, sourceNullSprites);
                attempt["complete"] = true;
                diagnostics["nativeShaderIdentityMap"] = entries;
                diagnostics["nativeShaderIdentityScope"] = "Complete controlled-preview consumer/shared artifacts; exact external ordinals and owning native Material/Shader getters";
                return (IReadOnlyDictionary<Shader, ShaderConversionReport>)
                    new System.Collections.ObjectModel.ReadOnlyDictionary<Shader, ShaderConversionReport>(map);
            });
        }

        internal static IReadOnlyDictionary<Shader, ShaderConversionReport> MapLegacyGraphConsumer(GameObject sourcePrefab,
            string assetAddress, OriginalUnadmittedShaderGraphResult graph, JObject diagnostics, IDictionary<Material, Shader> deferredSourceNullShaders = null,
            IDictionary<Material, AssetIdentity> nonParticipatingSourceNullMaterials = null,
            IDictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity> sourceNullSprites = null)
        {
            if (!sourcePrefab) throw new ArgumentNullException(nameof(sourcePrefab));
            if (diagnostics == null) throw new ArgumentNullException(nameof(diagnostics));
            SelectConsumerLocalGraphMaterialReports(graph, assetAddress, deferredSourceNullShaders != null);
            return ReadGraph(graph, (manager, members) =>
            {
                var reports = IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray());
                var unchanged = new HashSet<AssetIdentity>(graph.Shaders.Where(shader => shader.Report == null)
                    .Select(shader => new AssetIdentity(shader.MemberName, shader.PathId)));
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var map = new Dictionary<Shader, ShaderConversionReport>();
                var entries = new JArray();
                var attempt = BeginIdentityAttempt(diagnostics, entries);
                TraversePrefab(manager, members, FindAsset(members[selection.MemberName], selection.PathId), sourcePrefab,
                    reports, unchanged, map, entries, deferredSourceNullShaders: deferredSourceNullShaders, graph: graph,
                    nonParticipatingSourceNullMaterials: nonParticipatingSourceNullMaterials, sourceNullSprites: sourceNullSprites);
                attempt["complete"] = true;
                diagnostics["nativeShaderIdentityMap"] = entries;
                diagnostics["nativeShaderIdentityScope"] = "Complete serialized/native prefab traversal; selected consumer-local Material/Shader provenance, without consumer owning ContentFile getters";
                diagnostics["nativeShaderOwningGettersVerified"] = false;
                diagnostics["nativeFallbackDependencyBindingsQualified"] = false;
                return (IReadOnlyDictionary<Shader, ShaderConversionReport>)
                    new System.Collections.ObjectModel.ReadOnlyDictionary<Shader, ShaderConversionReport>(map);
            });
        }

        internal static void RestoreLegacyExternalMeshes(OriginalUnadmittedShaderGraphResult graph, string assetAddress,
            GameObject sourcePrefab, GameObject clone, Func<string, long, UnityEngine.Object> sharedResolver, JObject diagnostics)
        {
            if (!sourcePrefab || !clone || clone == sourcePrefab || clone.transform.IsChildOf(sourcePrefab.transform)
                || clone.transform.parent == null || clone.activeInHierarchy)
                throw new InvalidOperationException("Exact shared meshes can be restored only on an inactive owned clone with a separate source prefab.");
            ReadGraph(graph, (manager, members) =>
            {
                var selection = SelectGraphPrefab(manager, members, graph, assetAddress);
                var root = FindTransform(manager, members, FindAsset(members[selection.MemberName], selection.PathId));
                var stack = new Stack<(SerializedAsset asset, Transform source, Transform clone)>();
                stack.Push((root, sourcePrefab.transform, clone.transform));
                var visited = new HashSet<AssetIdentity>();
                var nativeShared = new Dictionary<AssetIdentity, Mesh>();
                var restored = new JArray();
                while (stack.Count != 0)
                {
                    var node = stack.Pop();
                    if (!visited.Add(node.asset.Identity)) throw new InvalidDataException("Duplicate serialized mesh hierarchy Transform.");
                    var go = Resolve(members, node.asset.Member, ReadPointer(Field(node.asset.Tree, "m_GameObject")), false);
                    var owners = ArrayItems(Field(GetBaseField(manager, go.Member, go.Info), "m_Component"))
                        .Select(component => ReadPointer(Field(component, "component"))).Where(pointer => pointer.PathId != 0)
                        .Select(pointer => Resolve(members, go.Member, pointer, false))
                        .Where(component => new[] { "MeshFilter", "SkinnedMeshRenderer", "MeshCollider" }.Contains(ClassName(component))).ToArray();
                    var sourceOwners = node.source.GetComponents<Component>().Where(IsMeshOwner).ToArray();
                    var cloneOwners = node.clone.GetComponents<Component>().Where(IsMeshOwner).ToArray();
                    if (owners.Length != sourceOwners.Length || owners.Length != cloneOwners.Length)
                        throw new InvalidDataException("Serialized/source/clone mesh component counts differ at " + Describe(go) + ".");
                    for (int i = 0; i < owners.Length; i++)
                    {
                        var owner = owners[i];
                        if (ClassName(owner) != sourceOwners[i].GetType().Name || ClassName(owner) != cloneOwners[i].GetType().Name
                            || sourceOwners[i] == cloneOwners[i])
                            throw new InvalidDataException("Serialized/source/owned-clone mesh component order or type differs at " + Describe(owner) + ".");
                        var pointer = ReadPointer(Field(GetBaseField(manager, owner.Member, owner.Info), "m_Mesh"));
                        var sourceMesh = GetSharedMesh(sourceOwners[i]);
                        if (GetSharedMesh(cloneOwners[i]) != sourceMesh)
                            throw new InvalidDataException("The owned clone did not retain its source mesh association at " + Describe(owner) + ".");
                        if (pointer.PathId == 0)
                        {
                            if (sourceMesh != null) throw new InvalidDataException("An authored null mesh is non-null natively at " + Describe(owner) + ".");
                            continue;
                        }
                        if (sourceMesh == null) throw new InvalidDataException("A non-null source mesh is unavailable natively at " + Describe(owner) + ".");
                        var mesh = Resolve(members, owner.Member, pointer, false);
                        RequireType(mesh, AssetClassID.Mesh, "source mesh");
                        if (pointer.FileId == 0) continue;
                        if (graph.Members.Single(record => record.MemberId == mesh.Member.MemberId).Archive != OriginalArchiveRole.SharedOriginal)
                            throw new NotSupportedException("An external mesh does not select the exact owned shared projection.");
                        if (!nativeShared.TryGetValue(mesh.Identity, out var exact))
                        {
                            exact = sharedResolver(mesh.Member.MemberId, mesh.Info.PathId) as Mesh;
                            if (exact == null) throw new InvalidDataException("The exact owning shared Mesh getter is unavailable at " + Describe(mesh) + ".");
                            nativeShared.Add(mesh.Identity, exact);
                        }
                        SetSharedMesh(cloneOwners[i], exact);
                        if (GetSharedMesh(cloneOwners[i]) != exact || GetSharedMesh(sourceOwners[i]) != sourceMesh)
                            throw new InvalidDataException("Owned mesh restoration did not preserve its exact owner or untouched source.");
                        restored.Add(new JObject
                        {
                            ["path"] = PreviewDiagnostics.Path(node.clone), ["component"] = ClassName(owner),
                            ["ownerMemberId"] = owner.Member.MemberId, ["ownerPathId"] = owner.Info.PathId,
                            ["externalOrdinal"] = pointer.FileId, ["meshMemberId"] = mesh.Member.MemberId,
                            ["meshPathId"] = mesh.Info.PathId, ["sourceNativeMeshInstanceId"] = sourceMesh.GetInstanceID(),
                            ["ownedSharedMeshInstanceId"] = exact.GetInstanceID(), ["nativeSharedOwningGetterVerified"] = true,
                            ["sourceMeshUnchanged"] = true
                        });
                    }
                    var children = ArrayItems(Field(node.asset.Tree, "m_Children"));
                    if (children.Count != node.source.childCount || children.Count != node.clone.childCount)
                        throw new InvalidDataException("Serialized/source/clone mesh hierarchy child counts differ.");
                    for (int i = children.Count - 1; i >= 0; i--)
                    {
                        var child = Resolve(members, node.asset.Member, ReadPointer(children[i]), false);
                        RequireTransformType(child, "mesh hierarchy child");
                        child.Tree = GetBaseField(manager, child.Member, child.Info);
                        ValidateFather(members, child, node.asset);
                        stack.Push((child, node.source.GetChild(i), node.clone.GetChild(i)));
                    }
                }
                diagnostics["ownedCloneExternalMeshBindings"] = restored;
                return true;
            });
        }

        private static bool IsMeshOwner(Component component)
            => component is MeshFilter || component is SkinnedMeshRenderer || component is MeshCollider;
        private static Mesh GetSharedMesh(Component component)
            => component is MeshFilter filter ? filter.sharedMesh : component is SkinnedMeshRenderer skinned
                ? skinned.sharedMesh : ((MeshCollider)component).sharedMesh;
        private static void SetSharedMesh(Component component, Mesh mesh)
        {
            if (component is MeshFilter filter) filter.sharedMesh = mesh;
            else if (component is SkinnedMeshRenderer skinned) skinned.sharedMesh = mesh;
            else ((MeshCollider)component).sharedMesh = mesh;
        }

        private sealed class GraphContainerEntry
        {
            internal BundleMember Member;
            internal OriginalConversionMemberRecord Record;
            internal string Address;
            internal PPtr Pointer;
        }

        private static IEnumerable<GraphContainerEntry> GraphContainers(AssetsManager manager,
            Dictionary<string, BundleMember> members, OriginalUnadmittedShaderGraphResult graph)
        {
            foreach (var record in graph.Members.Where(record => record.Archive == OriginalArchiveRole.Consumer && (record.Flags & 4) != 0))
            {
                var member = members[record.OutputName];
                foreach (var info in member.Assets.file.GetAssetsOfType(AssetClassID.AssetBundle))
                {
                    var tree = GetBaseField(manager, member, info);
                    foreach (var entry in ArrayItems(Field(tree, "m_Container")))
                        yield return new GraphContainerEntry { Member = member, Record = record,
                            Address = Text(Field(entry, "first")), Pointer = ReadPointer(Field(Field(entry, "second"), "asset")) };
                }
            }
        }

        private static GraphPrefabSelection SelectGraphPrefab(AssetsManager manager, Dictionary<string, BundleMember> members,
            OriginalUnadmittedShaderGraphResult graph, string assetAddress)
        {
            if (string.IsNullOrEmpty(assetAddress)) throw new ArgumentException("An exact selected prefab address is required.", nameof(assetAddress));
            var entries = GraphContainers(manager, members, graph).Where(entry => entry.Address == assetAddress).ToArray();
            if (entries.Any(entry => entry.Pointer.FileId != 0 || entry.Pointer.PathId == 0))
                throw new InvalidDataException("Exact-address graph container entries must select local original objects before typed prefab selection.");
            // Imported models can store their GameObject, Material and Mesh under the same address.
            // Match the GameObject getter's type without choosing between duplicate GameObject entries.
            var prefabs = entries.Select(entry => new { Entry = entry, Asset = FindAsset(entry.Member, entry.Pointer.PathId) })
                .Where(value => value.Asset.Info.GetTypeId(value.Asset.Member.Assets.file) == (int)AssetClassID.GameObject).ToArray();
            if (prefabs.Length != 1)
                throw new InvalidDataException("The controlled-preview graph has no unique exact original GameObject container entry for '" + assetAddress + "'.");
            var selected = prefabs[0].Entry;
            var prefab = prefabs[0].Asset;
            RequireType(prefab, AssetClassID.GameObject, "selected graph prefab");
            var preserved = selected.Record.Objects.SingleOrDefault(record => record.PathId == selected.Pointer.PathId);
            if (preserved == null || !preserved.RawExact || preserved.BeforeSha256 != preserved.AfterSha256)
                throw new InvalidDataException("The selected graph prefab does not have unchanged original-object preservation evidence.");
            return new GraphPrefabSelection { MemberId = selected.Record.MemberId, MemberName = selected.Member.Name,
                PathId = selected.Pointer.PathId };
        }

        private static T ReadGraph<T>(OriginalUnadmittedShaderGraphResult graph,
            Func<AssetsManager, Dictionary<string, BundleMember>, T> read)
        {
            if (graph == null || !graph.HasArtifacts || !graph.SelectedClosureComplete || graph.Diagnostics.Count != 0)
                throw new InvalidOperationException("Controlled-preview identity requires complete verified original graph artifacts.");
            var manager = new AssetsManager();
            var streams = new List<MemoryStream>();
            try
            {
                var members = new Dictionary<string, BundleMember>(StringComparer.Ordinal);
                LoadGraphArchive(manager, graph.ConsumerArtifactBytes, "preview-graph-consumer", members, streams);
                LoadGraphArchive(manager, graph.SharedArtifactBytes, "preview-graph-shared", members, streams);
                var records = graph.Members.ToDictionary(record => record.MemberId, StringComparer.Ordinal);
                foreach (var record in records.Values)
                {
                    if (!members.TryGetValue(record.OutputName, out var member) || member.MemberId != null)
                        throw new InvalidDataException("A graph member receipt has no unique output member ownership.");
                    member.MemberId = record.MemberId;
                }
                foreach (var member in members.Values.Where(member => member.IsAssetsFile))
                {
                    if (member.MemberId == null)
                        throw new InvalidDataException("A graph serialized member has no exact owning member receipt.");
                    member.ExactExternals = new Dictionary<long, BundleMember>();
                }
                foreach (var external in graph.Externals)
                {
                    var source = members[records[external.SourceMemberId].OutputName];
                    var target = members[records[external.TargetMemberId].OutputName];
                    if (external.ExternalIndex <= 0 || external.ExternalIndex > source.Assets.file.Metadata.Externals.Count
                        || source.Assets.file.Metadata.Externals[external.ExternalIndex - 1].OriginalPathName != external.After.Path
                        || external.After.Path != target.Name || !target.IsAssetsFile)
                        throw new InvalidDataException("A graph external ordinal differs from its exact bound owning member ("
                            + source.Name + ":" + external.ExternalIndex + "; serialized path '"
                            + (external.ExternalIndex > 0 && external.ExternalIndex <= source.Assets.file.Metadata.Externals.Count
                                ? source.Assets.file.Metadata.Externals[external.ExternalIndex - 1].OriginalPathName : "<invalid ordinal>")
                            + "', receipt path '" + external.After.Path + "', target '" + target.Name + "').");
                    source.ExactExternals.Add(external.ExternalIndex, target);
                }
                foreach (var member in members.Values.Where(member => member.IsAssetsFile))
                    if (member.ExactExternals.Count != member.Assets.file.Metadata.Externals.Count)
                        throw new InvalidDataException("A graph serialized member has an external without complete exact binding provenance.");
                return read(manager, members);
            }
            catch (InvalidDataException) { throw; }
            catch (Exception exception) when (exception is EndOfStreamException || exception is InvalidCastException
                || exception is FormatException || exception is OverflowException || exception is ArgumentException
                || exception is KeyNotFoundException || exception is IndexOutOfRangeException)
            {
                throw new InvalidDataException("Cannot establish controlled-preview graph identity: " + exception.Message, exception);
            }
            finally
            {
                try { manager.UnloadAll(true); }
                finally { foreach (var stream in streams) stream.Dispose(); }
            }
        }

        private static void LoadGraphArchive(AssetsManager manager, byte[] bytes, string label,
            Dictionary<string, BundleMember> members, List<MemoryStream> streams)
        {
            var input = new MemoryStream(bytes, false);
            streams.Add(input);
            var bundle = manager.LoadBundleFile(input, label + ".bundle", false);
            if (bundle.file.DataIsCompressed)
            {
                byte[] unpackedBytes;
                using (var unpacked = new MemoryStream())
                {
                    using (var writer = new AssetsFileWriter(unpacked)) bundle.file.Unpack(writer);
                    unpackedBytes = unpacked.ToArray();
                }
                var unpackedInput = new MemoryStream(unpackedBytes, false);
                streams.Add(unpackedInput);
                bundle = manager.LoadBundleFile(unpackedInput, label + ".unpacked.bundle", false);
            }
            foreach (var member in LoadMembers(manager, bundle))
            {
                if (members.ContainsKey(member.Key))
                    throw new InvalidDataException("Consumer and shared graph artifacts have an ambiguous duplicate member name.");
                members.Add(member.Key, member.Value);
            }
        }

        internal static IReadOnlyDictionary<Shader, ShaderConversionReport> Map(GameObject sourcePrefab,
            string assetAddress, BundleConversionResult result, JObject diagnostics, IDictionary<Material, AssetIdentity> materialOwners = null, IDictionary<Material, Shader> deferredSourceNullShaders = null, IDictionary<Shader, AssetIdentity> shaderOwners = null,
            IDictionary<Material, AssetIdentity> nonParticipatingSourceNullMaterials = null,
            IDictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity> sourceNullSprites = null)
        {
            if (!sourcePrefab) throw new ArgumentNullException(nameof(sourcePrefab));
            if (string.IsNullOrEmpty(assetAddress)) throw new ArgumentException("A selected prefab asset address is required.", nameof(assetAddress));
            if (result == null || !result.HasOutput)
                throw new InvalidOperationException("Native shader identity requires a verified conversion output.");
            if (diagnostics == null) throw new ArgumentNullException(nameof(diagnostics));

            var reports = IndexReports(result.Shaders);
            var unchanged = new HashSet<AssetIdentity>(result.Diagnostics
                .Where(d => d.Code == "UnsupportedShader" && d.SerializedFile != null && d.ShaderPathId.HasValue)
                .Select(d => new AssetIdentity(d.SerializedFile, d.ShaderPathId.Value)));
            if (unchanged.Count != result.PreservedUnconvertedShaders)
                throw new InvalidDataException("Unchanged shader identities do not match the partial conversion's preservation count.");
            var manager = new AssetsManager();
            var streams = new List<MemoryStream>();
            try
            {
                var input = new MemoryStream(result.BundleBytes, false);
                streams.Add(input);
                var bundle = manager.LoadBundleFile(input, "preview-converted.bundle", false);
                if (bundle.file.DataIsCompressed)
                {
                    byte[] unpackedBytes;
                    using (var unpacked = new MemoryStream())
                    {
                        using (var writer = new AssetsFileWriter(unpacked)) bundle.file.Unpack(writer);
                        unpackedBytes = unpacked.ToArray();
                    }
                    var unpackedInput = new MemoryStream(unpackedBytes, false);
                    streams.Add(unpackedInput);
                    bundle = manager.LoadBundleFile(unpackedInput, "preview-converted.unpacked.bundle", false);
                }

                var members = LoadMembers(manager, bundle);
                var prefab = FindPrefab(manager, members, assetAddress);
                var map = new Dictionary<Shader, ShaderConversionReport>();
                var entries = new JArray();
                var attempt = BeginIdentityAttempt(diagnostics, entries);
                TraversePrefab(manager, members, prefab, sourcePrefab, reports, unchanged, map, entries, materialOwners: materialOwners, deferredSourceNullShaders: deferredSourceNullShaders, shaderOwners: shaderOwners,
                    nonParticipatingSourceNullMaterials: nonParticipatingSourceNullMaterials, sourceNullSprites: sourceNullSprites);
                attempt["complete"] = true;
                diagnostics["nativeShaderIdentityMap"] = entries;
                return new System.Collections.ObjectModel.ReadOnlyDictionary<Shader, ShaderConversionReport>(map);
            }
            catch (InvalidDataException) { throw; }
            catch (Exception exception) when (exception is EndOfStreamException || exception is InvalidCastException
                || exception is FormatException || exception is OverflowException || exception is ArgumentException)
            {
                throw new InvalidDataException("Cannot establish native shader identity from the converted prefab's serialized PPtr graph: " + exception.Message, exception);
            }
            finally
            {
                try { manager.UnloadAll(true); }
                finally { foreach (var stream in streams) stream.Dispose(); }
            }
        }

        private static Dictionary<string, Dictionary<long, ShaderConversionReport>> IndexReports(
            IReadOnlyList<ShaderConversionReport> shaderReports)
        {
            var indexed = new Dictionary<string, Dictionary<long, ShaderConversionReport>>(StringComparer.Ordinal);
            foreach (var report in shaderReports)
            {
                if (report == null || string.IsNullOrEmpty(report.SerializedFile))
                    throw new InvalidDataException("A successful conversion contains a shader report without serialized-file identity.");
                if (!indexed.TryGetValue(report.SerializedFile, out var fileReports))
                {
                    fileReports = new Dictionary<long, ShaderConversionReport>();
                    indexed.Add(report.SerializedFile, fileReports);
                }
                if (fileReports.ContainsKey(report.ShaderPathId))
                    throw new InvalidDataException("The conversion contains duplicate shader report identity " + report.SerializedFile + ":" + report.ShaderPathId + ".");
                fileReports.Add(report.ShaderPathId, report);
            }
            return indexed;
        }

        private static Dictionary<string, BundleMember> LoadMembers(AssetsManager manager, BundleFileInstance bundle)
        {
            var members = new Dictionary<string, BundleMember>(StringComparer.Ordinal);
            for (var index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
            {
                var name = bundle.file.GetFileName(index);
                if (string.IsNullOrEmpty(name) || members.ContainsKey(name))
                    throw new InvalidDataException("The converted UnityFS bundle has an empty or duplicate member name.");
                var member = new BundleMember(name, (bundle.file.BlockAndDirInfo.DirectoryInfos[index].Flags & 4) != 0);
                members.Add(name, member);
                if (member.IsAssetsFile)
                    member.Assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
            }
            return members;
        }

        private static SerializedAsset FindPrefab(AssetsManager manager, Dictionary<string, BundleMember> members,
            string assetAddress)
        {
            BundleMember manifestMember = null;
            AssetFileInfo manifestInfo = null;
            foreach (var member in members.Values)
            {
                if (!member.IsAssetsFile) continue;
                foreach (var info in member.Assets.file.AssetInfos)
                {
                    if (info.GetTypeId(member.Assets.file) != (int)AssetClassID.AssetBundle) continue;
                    if (manifestInfo != null)
                        throw new InvalidDataException("The converted UnityFS bundle contains more than one AssetBundle container object.");
                    manifestMember = member;
                    manifestInfo = info;
                }
            }
            if (manifestMember == null)
                throw new InvalidDataException("The converted UnityFS bundle has no serialized AssetBundle container object.");

            var manifest = GetBaseField(manager, manifestMember, manifestInfo);
            var container = ArrayItems(Field(manifest, "m_Container"));
            AssetTypeValueField selectedPointer = null;
            foreach (var entry in container)
            {
                var address = Text(Field(entry, "first"));
                if (!string.Equals(address, assetAddress, StringComparison.Ordinal)) continue;
                if (selectedPointer != null)
                    throw new InvalidDataException("The AssetBundle container has duplicate entries for selected prefab address '" + assetAddress + "'.");
                selectedPointer = Field(Field(entry, "second"), "asset");
            }
            if (selectedPointer == null)
                throw new InvalidDataException("The converted AssetBundle container has no exact entry for selected prefab address '" + assetAddress + "'.");

            var pointer = ReadPointer(selectedPointer);
            if (pointer.PathId == 0)
                throw new InvalidDataException("The AssetBundle container entry for selected prefab address '" + assetAddress + "' has a null asset PPtr.");
            var prefab = Resolve(members, manifestMember, pointer, false);
            RequireType(prefab, AssetClassID.GameObject, "selected prefab asset");
            return prefab;
        }

        private static void TraversePrefab(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset prefab, GameObject sourcePrefab,
            Dictionary<string, Dictionary<long, ShaderConversionReport>> reports,
            HashSet<AssetIdentity> unchanged,
            Dictionary<Shader, ShaderConversionReport> mappings, JArray diagnostics,
            Func<string, long, UnityEngine.Object> graphObjectResolver = null, IDictionary<Material, AssetIdentity> materialOwners = null, IDictionary<Material, Shader> deferredSourceNullShaders = null,
            OriginalUnadmittedShaderGraphResult graph = null, IDictionary<MeshRenderer, Material[]> noGeometryOwners = null, IDictionary<Shader, AssetIdentity> shaderOwners = null,
            IDictionary<MeshRenderer, TextMesh> ignoredTextOwners = null,
            IDictionary<Material, AssetIdentity> nonParticipatingSourceNullMaterials = null,
            IDictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity> sourceNullSprites = null)
        {
            var sourceNullBodies = nonParticipatingSourceNullMaterials == null ? new HashSet<AssetIdentity>()
                : SelectNonParticipatingSourceNullMaterials(manager, members, prefab, reports, graph);
            if ((deferredSourceNullShaders != null || nonParticipatingSourceNullMaterials != null) && materialOwners == null)
                materialOwners = new Dictionary<Material, AssetIdentity>();
            var rootTransform = FindTransform(manager, members, prefab);
            var sourceRoot = sourcePrefab.transform;
            if (sourceRoot.parent != null)
                throw new InvalidDataException("The selected native source prefab root has a parent; it does not match the serialized prefab root.");
            var serializedRoot = ReadPointer(Field(rootTransform.Tree, "m_Father"));
            if (serializedRoot.PathId != 0)
                throw new InvalidDataException("The selected serialized prefab root Transform has a parent.");

            var stack = new Stack<TransformNode>();
            var visited = new HashSet<AssetIdentity>();
            var nativeIdentities = new Dictionary<Shader, AssetIdentity>();
            stack.Push(new TransformNode(rootTransform, sourceRoot));
            while (stack.Count != 0)
            {
                var node = stack.Pop();
                if (!visited.Add(node.Transform.Identity))
                    throw new InvalidDataException("The serialized prefab Transform child graph contains a cycle or duplicate child reference at " + Describe(node.Transform) + ".");

                MapGameObjectRenderers(manager, members, node, reports, unchanged, nativeIdentities, mappings, diagnostics, graphObjectResolver, materialOwners, deferredSourceNullShaders,
                    graph, noGeometryOwners, ignoredTextOwners, sourceNullBodies, nonParticipatingSourceNullMaterials, sourceNullSprites);

                var children = ArrayItems(Field(node.Transform.Tree, "m_Children"));
                if (children.Count != node.Native.childCount)
                    throw new InvalidDataException("Serialized/native prefab child counts differ at " + Describe(node.Transform) + ".");
                for (var childIndex = children.Count - 1; childIndex >= 0; childIndex--)
                {
                    var pointer = ReadPointer(children[childIndex]);
                    if (pointer.PathId == 0)
                        throw new InvalidDataException("A serialized prefab Transform has a null child at sibling index " + childIndex + ".");
                    var child = Resolve(members, node.Transform.Member, pointer, false);
                    RequireTransformType(child, "prefab child Transform");
                    child.Tree = GetBaseField(manager, child.Member, child.Info);
                    ValidateFather(members, child, node.Transform);
                    var nativeChild = node.Native.GetChild(childIndex);
                    stack.Push(new TransformNode(child, nativeChild));
                }
            }
            if (deferredSourceNullShaders != null && deferredSourceNullShaders.Values.Any(nativeIdentities.ContainsKey))
                throw new InvalidDataException("An opaque source-null Shader is also selected by a non-null serialized Shader pointer; no report association can be inferred for the missing pointer.");
            if (shaderOwners != null)
                foreach (var identity in nativeIdentities) shaderOwners.Add(identity.Key, identity.Value);
        }

        private static SerializedAsset FindTransform(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset gameObject)
        {
            var tree = GetBaseField(manager, gameObject.Member, gameObject.Info);
            var components = ArrayItems(Field(tree, "m_Component"));
            SerializedAsset found = null;
            foreach (var component in components)
            {
                var pointer = ReadPointer(Field(component, "component"));
                if (pointer.PathId == 0) continue;
                var target = Resolve(members, gameObject.Member, pointer, false);
                var className = ClassName(target);
                if (className != "Transform" && className != "RectTransform") continue;
                if (found != null)
                    throw new InvalidDataException("A serialized prefab GameObject has more than one Transform component at " + Describe(gameObject) + ".");
                found = target;
            }
            if (found == null)
                throw new InvalidDataException("A serialized prefab GameObject has no Transform component at " + Describe(gameObject) + ".");
            var transformTree = GetBaseField(manager, found.Member, found.Info);
            var ownerPointer = ReadPointer(Field(transformTree, "m_GameObject"));
            var owner = Resolve(members, found.Member, ownerPointer, false);
            if (!owner.Identity.Equals(gameObject.Identity))
                throw new InvalidDataException("A serialized Transform does not belong to its GameObject at " + Describe(gameObject) + ".");
            found.Tree = transformTree;
            return found;
        }

        private static void ValidateFather(Dictionary<string, BundleMember> members, SerializedAsset child,
            SerializedAsset expectedParent)
        {
            var fatherPointer = ReadPointer(Field(child.Tree, "m_Father"));
            if (fatherPointer.PathId == 0)
                throw new InvalidDataException("A serialized non-root prefab Transform has no father at " + Describe(child) + ".");
            var father = Resolve(members, child.Member, fatherPointer, false);
            if (!father.Identity.Equals(expectedParent.Identity))
                throw new InvalidDataException("A serialized prefab Transform father does not match its child-list parent at " + Describe(child) + ".");
        }

        private static void MapGameObjectRenderers(AssetsManager manager, Dictionary<string, BundleMember> members,
            TransformNode node, Dictionary<string, Dictionary<long, ShaderConversionReport>> reports,
            HashSet<AssetIdentity> unchanged, Dictionary<Shader, AssetIdentity> nativeIdentities,
            Dictionary<Shader, ShaderConversionReport> mappings, JArray diagnostics,
            Func<string, long, UnityEngine.Object> graphObjectResolver, IDictionary<Material, AssetIdentity> materialOwners, IDictionary<Material, Shader> deferredSourceNullShaders,
            OriginalUnadmittedShaderGraphResult graph, IDictionary<MeshRenderer, Material[]> noGeometryOwners,
            IDictionary<MeshRenderer, TextMesh> ignoredTextOwners,
            ISet<AssetIdentity> sourceNullBodies, IDictionary<Material, AssetIdentity> nonParticipatingSourceNullMaterials,
            IDictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity> sourceNullSprites)
        {
            var gameObjectPointer = ReadPointer(Field(node.Transform.Tree, "m_GameObject"));
            if (gameObjectPointer.PathId == 0)
                throw new InvalidDataException("A serialized prefab Transform has a null GameObject PPtr at " + Describe(node.Transform) + ".");
            var gameObject = Resolve(members, node.Transform.Member, gameObjectPointer, false);
            RequireType(gameObject, AssetClassID.GameObject, "prefab Transform GameObject");
            var gameObjectTree = GetBaseField(manager, gameObject.Member, gameObject.Info);
            var rendererAssets = new List<SerializedAsset>();
            foreach (var component in ArrayItems(Field(gameObjectTree, "m_Component")))
            {
                var pointer = ReadPointer(Field(component, "component"));
                if (pointer.PathId == 0) continue;
                var target = Resolve(members, gameObject.Member, pointer, false);
                // CanvasRenderer derives from Component, not UnityEngine.Renderer.
                if (target.Info.GetTypeId(target.Member.Assets.file) != (int)AssetClassID.CanvasRenderer
                    && ClassName(target).EndsWith("Renderer", StringComparison.Ordinal)) rendererAssets.Add(target);
            }

            var nativeRenderers = node.Native.gameObject.GetComponents<Renderer>();
            if (rendererAssets.Count != nativeRenderers.Length)
                throw new InvalidDataException("Serialized/native renderer component counts differ at " + Describe(gameObject) + ".");
            for (var rendererIndex = 0; rendererIndex < rendererAssets.Count; rendererIndex++)
            {
                var serializedRenderer = rendererAssets[rendererIndex];
                var nativeRenderer = nativeRenderers[rendererIndex];
                var serializedClassName = ClassName(serializedRenderer);
                if (!string.Equals(serializedClassName, nativeRenderer.GetType().Name, StringComparison.Ordinal))
                    throw new InvalidDataException("Serialized/native renderer component order or concrete class differs at "
                        + Describe(serializedRenderer) + " (component " + rendererIndex + ").");

                var rendererTree = GetBaseField(manager, serializedRenderer.Member, serializedRenderer.Info);
                var serializedMaterials = ArrayItems(Field(rendererTree, "m_Materials"));
                var nativeMaterials = nativeRenderer.sharedMaterials;
                if (serializedMaterials.Count != nativeMaterials.Length)
                    throw new InvalidDataException("Serialized/native renderer material slot counts differ at " + Describe(serializedRenderer) + ".");
                bool noGeometry = noGeometryOwners != null && graph != null
                    && IsNoGeometryFontRenderer(manager, members, serializedRenderer, graph);
                if (noGeometry)
                {
                    var components = nativeRenderer.GetComponents<Component>();
                    if (!(nativeRenderer is MeshRenderer meshRenderer) || components.Length != 2
                        || components.Count(component => component && component.GetType() == typeof(Transform)) != 1
                        || components.Count(component => component == nativeRenderer) != 1
                        || meshRenderer.GetComponent<MeshFilter>() || meshRenderer.additionalVertexStreams || meshRenderer.isPartOfStaticBatch
                        || meshRenderer.enabled != Field(rendererTree, "m_Enabled").AsBool
                        || node.Native.gameObject.activeSelf != Field(gameObjectTree, "m_IsActive").AsBool)
                        throw new InvalidDataException("Serialized/native no-geometry renderer components, activity or producer differ at " + Describe(serializedRenderer) + ".");
                }
                SerializedAsset textAsset = null, fontAsset = null;
                TextMesh ignoredText = null;
                if (ignoredTextOwners != null && TryGetIgnoredTextSource(manager, members, serializedRenderer, graph, out textAsset, out fontAsset))
                {
                    ignoredText = nativeRenderer.GetComponent<TextMesh>();
                    var components = nativeRenderer.GetComponents<Component>();
                    if (!(nativeRenderer is MeshRenderer textRenderer) || components.Length != 3
                        || components.Count(component => component && component.GetType() == typeof(Transform)) != 1
                        || components.Count(component => component == nativeRenderer) != 1
                        || !ignoredText || ignoredText.GetType() != typeof(TextMesh)
                        || components.Count(component => component == ignoredText) != 1
                        || textRenderer.GetComponent<MeshFilter>() || textRenderer.additionalVertexStreams || textRenderer.isPartOfStaticBatch
                        || textRenderer.enabled != Field(rendererTree, "m_Enabled").AsBool
                        || node.Native.gameObject.activeSelf != Field(gameObjectTree, "m_IsActive").AsBool
                        || ignoredText.text != Field(GetBaseField(manager, textAsset.Member, textAsset.Info), "m_Text").AsString)
                        throw new InvalidDataException("Serialized/native ignored TextMesh producer, owner, text or activity differs at " + Describe(serializedRenderer) + ".");
                    RequireGraphObject(fontAsset, ignoredText.font, graphObjectResolver, "TextMesh.font");
                }
                for (var materialIndex = 0; materialIndex < serializedMaterials.Count; materialIndex++)
                {
                    var materialPointer = ReadPointer(serializedMaterials[materialIndex]);
                    var nativeMaterial = nativeMaterials[materialIndex];
                    if (materialPointer.PathId == 0)
                    {
                        if (nativeMaterial != null)
                            throw new InvalidDataException("A serialized null material slot is non-null natively at " + Describe(serializedRenderer) + ", slot " + materialIndex + ".");
                        continue;
                    }
                    if (nativeMaterial == null)
                        throw new InvalidDataException("A serialized non-null material slot is null natively at " + Describe(serializedRenderer) + ", slot " + materialIndex + ".");

                    var material = TryResolve(members, serializedRenderer.Member, materialPointer, true);
                    if (material == null)
                    {
                        // External engine materials have no bundle-owned shader identity. The runtime
                        // rejects unmapped marker/ForwardBase shaders instead of inventing a report.
                        if (nativeMaterial.shader && nativeMaterial.shader.keywordSpace.FindKeyword("ASSET_PIPELINE_COMPATIBILITY").isValid)
                            throw new InvalidDataException("An external material selects a compatibility shader without serialized bundle provenance.");
                        continue;
                    }
                    RequireType(material, AssetClassID.Material, "prefab renderer material");
                    RequireGraphObject(material, nativeMaterial, graphObjectResolver, "renderer Material");
                    if (materialOwners != null)
                    {
                        if (materialOwners.TryGetValue(nativeMaterial, out var previousOwner) && !previousOwner.Equals(material.Identity)
                            || materialOwners.Any(owner => owner.Value.Equals(material.Identity) && owner.Key != nativeMaterial))
                            throw new InvalidDataException("Serialized/native prefab Material ownership is ambiguous at " + Describe(material) + ".");
                        materialOwners[nativeMaterial] = material.Identity;
                    }
                    var materialTree = GetBaseField(manager, material.Member, material.Info);
                    var shaderPointer = ReadPointer(Field(materialTree, "m_Shader"));
                    var nativeShader = nativeMaterial.shader;
                    if (shaderPointer.PathId == 0)
                    {
                        if (shaderPointer.FileId == 0 && sourceNullBodies.Contains(material.Identity)
                            && HasNonParticipatingInputUse(manager, members, serializedRenderer, rendererTree, gameObjectTree, materialIndex, serializedMaterials))
                        {
                            var particleRenderer = nativeRenderer as ParticleSystemRenderer;
                            var particle = particleRenderer ? particleRenderer.GetComponent<ParticleSystem>() : null;
                            if (!particleRenderer || !particle || particleRenderer.renderMode != ParticleSystemRenderMode.None || !particle.trails.enabled
                                || particleRenderer.enabled != Field(rendererTree, "m_Enabled").AsBool
                                || particleRenderer.sharedMaterial != nativeMaterial || particleRenderer.trailMaterial != nativeMaterials[1]
                                || nativeShader && nativeShader.keywordSpace.FindKeyword("ASSET_PIPELINE_COMPATIBILITY").isValid)
                                throw new InvalidDataException("A source-null Material lost its exact native None-mode body0 and enabled trail1 owner.");
                            InactiveAuthoredDescendants(manager, members, node);
                            nonParticipatingSourceNullMaterials[nativeMaterial] = material.Identity;
                            diagnostics.Add(new JObject
                            {
                                ["conversionState"] = "Nonparticipating: exact source-null body0 Material",
                                ["serializedFile"] = material.Member.Name, ["materialPathId"] = material.Info.PathId,
                                ["serializedShaderFileId"] = 0, ["serializedShaderPathId"] = 0,
                                ["rendererSerializedFile"] = serializedRenderer.Member.Name, ["rendererPathId"] = serializedRenderer.Info.PathId,
                                ["rendererPath"] = PreviewDiagnostics.Path(nativeRenderer.transform), ["materialSlot"] = 0,
                                ["nativeMaterialInstanceId"] = nativeMaterial.GetInstanceID(), ["nativeShaderInstanceId"] = nativeShader ? nativeShader.GetInstanceID() : 0,
                                ["nativeGraphMaterialOwningGetterVerified"] = graphObjectResolver != null,
                                ["shaderReportAssociated"] = false, ["runtimeQualified"] = false,
                                ["policy"] = "Complete serialized Material incoming uses are exact None-mode body0 with enabled trail1. Preserve original Material and opaque Shader getter without report association; require separate current clone and native trail ownership.",
                                ["provenance"] = Provenance
                            });
                            continue;
                        }
                        if (nativeShader != null)
                        {
                            bool sourceEnabled = Field(rendererTree, "m_Enabled").AsBool;
                            if (nativeRenderer.enabled != sourceEnabled)
                                throw new InvalidDataException("Serialized/native Renderer enabled state differs while proving source-null Shader dormancy.");
                            bool authoredDisabled = !sourceEnabled;
                            var inactive = InactiveAuthoredDescendants(manager, members, node);
                            bool deferred = deferredSourceNullShaders != null && shaderPointer.FileId == 0
                                && (nativeRenderer is MeshRenderer || nativeRenderer is ParticleSystemRenderer)
                                && (authoredDisabled || inactive.Count != 0)
                                && !nativeShader.keywordSpace.FindKeyword("ASSET_PIPELINE_COMPATIBILITY").isValid;
                            diagnostics.Add(new JObject
                            {
                                ["conversionState"] = deferred ? "Deferred: dormant source-null Shader" : "Rejected: missing source Shader executable",
                                ["serializedFile"] = material.Member.Name, ["materialPathId"] = material.Info.PathId,
                                ["serializedShaderFileId"] = shaderPointer.FileId, ["serializedShaderPathId"] = shaderPointer.PathId,
                                ["rendererSerializedFile"] = serializedRenderer.Member.Name, ["rendererPathId"] = serializedRenderer.Info.PathId,
                                ["rendererPath"] = PreviewDiagnostics.Path(nativeRenderer.transform), ["rendererClass"] = serializedClassName,
                                ["materialSlot"] = materialIndex, ["nativeMaterialInstanceId"] = nativeMaterial.GetInstanceID(),
                                ["nativeShaderInstanceId"] = nativeShader.GetInstanceID(), ["nativeShaderName"] = nativeShader.name,
                                ["nativeShaderSupported"] = nativeShader.isSupported, ["nativeRendererEnabled"] = nativeRenderer.enabled,
                                ["authoredRendererDisabled"] = authoredDisabled, ["authoredInactiveDescendants"] = inactive,
                                ["nativeMaterialGetter"] = "Exact matched Renderer.sharedMaterials slot",
                                ["nativeGraphMaterialOwningGetterVerified"] = graphObjectResolver != null,
                                ["shaderReportAssociated"] = false, ["runtimeQualified"] = false,
                                ["policy"] = deferred ? "Opaque untouched Material/Shader state only. Runtime must own whole-renderer dormancy and stock-draw suppression; activation or identity changes require re-registration."
                                    : "Original Material has no serialized Shader executable; no replacement or report association is invented.",
                                ["provenance"] = Provenance
                            });
                            if (!deferred)
                                throw new InvalidDataException("A serialized null Material shader is non-null natively at " + Describe(material)
                                    + ". Its referenced renderer has no supported dormant ownership handoff; the missing source Shader cannot be reconstructed.");
                            if (deferredSourceNullShaders.TryGetValue(nativeMaterial, out var previousOpaque) && previousOpaque != nativeShader)
                                throw new InvalidDataException("A source-null Material changed its opaque native Shader during identity traversal.");
                            deferredSourceNullShaders[nativeMaterial] = nativeShader;
                        }
                        else if (deferredSourceNullShaders != null)
                            throw new InvalidDataException("A source-null Material has no live opaque native Shader getter to pin at " + Describe(material) + ".");
                        continue;
                    }
                    if (nativeShader == null)
                        throw new InvalidDataException("A serialized non-null Material shader is null natively at " + Describe(material) + ".");

                    var shader = TryResolve(members, material.Member, shaderPointer, true);
                    if (shader == null) continue;
                    RequireType(shader, AssetClassID.Shader, "prefab Material shader");
                    RequireGraphObject(shader, nativeShader, graphObjectResolver, "Material.shader");
                    if (nativeIdentities.TryGetValue(nativeShader, out var previousIdentity))
                    {
                        if (!previousIdentity.Equals(shader.Identity))
                            throw new InvalidDataException("One native Shader object maps to conflicting serialized shader identities at " + Describe(shader) + ".");
                    }
                    else nativeIdentities.Add(nativeShader, shader.Identity);
                    if (!reports.TryGetValue(shader.Member.Name, out var fileReports)
                        || !fileReports.TryGetValue(shader.Info.PathId, out var report))
                    {
                        if (unchanged.Contains(shader.Identity))
                        {
                            var inheritedMarker = nativeShader.keywordSpace.FindKeyword("ASSET_PIPELINE_COMPATIBILITY").isValid
                                ? TraceInheritedMarker(manager, members, shader, reports, unchanged) : null;
                            if (!diagnostics.OfType<JObject>().Any(entry => (int?)entry["nativeShaderInstanceId"] == nativeShader.GetInstanceID()))
                            {
                                var entry = new JObject
                                {
                                    ["serializedFile"] = shader.Member.Name, ["shaderPathId"] = shader.Info.PathId,
                                    ["nativeShaderInstanceId"] = nativeShader.GetInstanceID(), ["provenance"] = Provenance,
                                    ["conversionState"] = shader.Member.ExactExternals == null ? "Unchanged: unsupported" : "Unchanged: retained outside converted closure"
                                };
                                if (inheritedMarker != null)
                                {
                                    entry["inheritedCompatibilityMarker"] = inheritedMarker;
                                    entry["runtimeQualified"] = false;
                                }
                                diagnostics.Add(entry);
                            }
                            continue;
                        }
                        throw new InvalidDataException("The converted bundle contains referenced Shader " + Describe(shader)
                            + " without a matching conversion report identity.");
                    }
                    if (mappings.TryGetValue(nativeShader, out var previous))
                    {
                        if (!ReferenceEquals(previous, report))
                            throw new InvalidDataException("One native Shader object maps to conflicting serialized shader reports ("
                                + shader.Member.Name + ":" + shader.Info.PathId + ").");
                        continue;
                    }
                    mappings.Add(nativeShader, report);
                    diagnostics.Add(new JObject
                    {
                        ["serializedFile"] = shader.Member.Name,
                        ["shaderPathId"] = shader.Info.PathId,
                        ["nativeShaderInstanceId"] = nativeShader.GetInstanceID(),
                        ["conversionState"] = "Converted",
                        ["provenance"] = Provenance
                    });
                }
                if (sourceNullSprites != null && nativeRenderer is SpriteRenderer spriteRenderer)
                {
                    var spritePointer = ReadPointer(Field(rendererTree, "m_Sprite"));
                    if (spritePointer.FileId == 0 && spritePointer.PathId == 0)
                    {
                        if (spriteRenderer.sprite)
                            throw new InvalidDataException("A source-null Sprite acquired native geometry at " + Describe(serializedRenderer) + ".");
                        if (graphObjectResolver != null) RequireGraphObject(serializedRenderer, spriteRenderer, graphObjectResolver, "source-null SpriteRenderer");
                        sourceNullSprites.Add(spriteRenderer, new PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity(
                            serializedRenderer.Member.Name, serializedRenderer.Info.PathId, spriteRenderer, checked((int)spritePointer.FileId), spritePointer.PathId));
                    }
                    else if (!spriteRenderer.sprite)
                        throw new InvalidDataException("A serialized non-null Sprite reference is unavailable natively at " + Describe(serializedRenderer) + "; no no-geometry proof was granted.");
                }
                if (noGeometry) noGeometryOwners.Add((MeshRenderer)nativeRenderer, nativeMaterials);
                if (ignoredText) ignoredTextOwners.Add((MeshRenderer)nativeRenderer, ignoredText);
            }
        }

        private static JObject BeginIdentityAttempt(JObject diagnostics, JArray entries)
        {
            var attempt = new JObject { ["complete"] = false, ["entries"] = entries, ["provenance"] = Provenance };
            diagnostics["nativeShaderIdentityAttempt"] = attempt;
            return attempt;
        }

        private static JArray InactiveAuthoredDescendants(AssetsManager manager, Dictionary<string, BundleMember> members, TransformNode node)
        {
            var inactive = new JArray();
            var current = node.Transform; var native = node.Native;
            var visited = new HashSet<AssetIdentity>();
            while (true)
            {
                if (!visited.Add(current.Identity)) throw new InvalidDataException("Source-null Shader ancestry contains a cycle.");
                var father = ReadPointer(Field(current.Tree, "m_Father"));
                if (father.PathId == 0) return inactive;
                var go = Resolve(members, current.Member, ReadPointer(Field(current.Tree, "m_GameObject")), false);
                bool active = Field(GetBaseField(manager, go.Member, go.Info), "m_IsActive").AsBool;
                if (!native || native.gameObject.activeSelf != active)
                    throw new InvalidDataException("Serialized/native authored activity differs while proving source-null Shader dormancy at " + Describe(go) + ".");
                if (!active) inactive.Add(new JObject { ["serializedFile"] = go.Member.Name, ["gameObjectPathId"] = go.Info.PathId,
                    ["nativeTransformInstanceId"] = native.GetInstanceID(), ["path"] = PreviewDiagnostics.Path(native) });
                current = Resolve(members, current.Member, father, false);
                RequireTransformType(current, "source-null Shader ancestor");
                current.Tree = GetBaseField(manager, current.Member, current.Info); native = native.parent;
            }
        }

        // keywordSpace includes Fallback/UsePass dependency keywords. A native keyword
        // alone cannot identify which serialized Shader owns its converted variants.
        private static JObject TraceInheritedMarker(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset owner, Dictionary<string, Dictionary<long, ShaderConversionReport>> reports, HashSet<AssetIdentity> unchanged)
        {
            var ownerMetadata = ReadMarkerMetadata(GetBaseField(manager, owner.Member, owner.Info));
            if (ownerMetadata.Declared || ownerMetadata.Selected)
                throw new InvalidDataException("An unchanged shader owns the compatibility marker without a converted report at " + Describe(owner) + ".");
            var active = new HashSet<AssetIdentity>();
            var visited = new HashSet<AssetIdentity>();
            var markerOwners = new JArray();
            var path = new JArray();
            void Visit(SerializedAsset shader)
            {
                if (!active.Add(shader.Identity))
                    throw new InvalidDataException("Compatibility marker dependency provenance contains a cycle at " + Describe(shader) + ".");
                if (!visited.Add(shader.Identity)) { active.Remove(shader.Identity); return; }
                var tree = GetBaseField(manager, shader.Member, shader.Info);
                var metadata = ReadMarkerMetadata(tree);
                ShaderConversionReport report = null;
                bool converted = reports.TryGetValue(shader.Member.Name, out var fileReports)
                    && fileReports.TryGetValue(shader.Info.PathId, out report);
                if (!converted && !unchanged.Contains(shader.Identity))
                    throw new InvalidDataException("Compatibility marker dependency has no conversion or preservation identity at " + Describe(shader) + ".");
                if (metadata.Declared || metadata.Selected)
                {
                    if (!converted || !metadata.Declared || !metadata.Selected)
                        throw new InvalidDataException("Compatibility marker dependency lacks its own converted variants/report at " + Describe(shader) + ".");
                    var addedPrograms = ValidateConvertedMarkerPrograms(metadata, report);
                    markerOwners.Add(new JObject { ["serializedFile"] = shader.Member.Name, ["shaderPathId"] = shader.Info.PathId,
                        ["dependencyPPtrPath"] = path.DeepClone(),
                        ["originalProgramCount"] = report.OriginalProgramCount, ["outputProgramCount"] = report.OutputProgramCount,
                        ["addedMarkerPrograms"] = new JArray(addedPrograms.Select(program => new JObject
                        { ["stage"] = program.Stage, ["gpuProgramType"] = program.GpuProgramType, ["blobIndex"] = program.BlobIndex })) });
                }
                foreach (var pointerField in ArrayItems(Field(tree, "m_Dependencies")))
                {
                    var pointer = ReadPointer(pointerField);
                    if (pointer.PathId == 0)
                        throw new InvalidDataException("Compatibility marker provenance has a null Shader dependency at " + Describe(shader) + ".");
                    var target = Resolve(members, shader.Member, pointer, false);
                    RequireType(target, AssetClassID.Shader, "compatibility marker dependency");
                    path.Add(new JObject { ["sourceSerializedFile"] = shader.Member.Name, ["sourceShaderPathId"] = shader.Info.PathId,
                        ["fileId"] = pointer.FileId, ["pathId"] = pointer.PathId,
                        ["targetSerializedFile"] = target.Member.Name, ["targetShaderPathId"] = target.Info.PathId });
                    Visit(target);
                    path.RemoveAt(path.Count - 1);
                }
                active.Remove(shader.Identity);
            }
            Visit(owner);
            if (markerOwners.Count == 0)
                throw new InvalidDataException("An unchanged shader exposes the compatibility marker without a proved converted dependency owner at " + Describe(owner) + ".");
            return new JObject { ["ownerHasSerializedMarker"] = false, ["convertedDependencyOwners"] = markerOwners,
                ["scope"] = "Retained unchanged owner; marker availability traced through exact Shader dependency PPtrs to report-mapped converted variants. Native fallback association, selection and rendering remain unqualified; no parent conversion or keyword enablement." };
        }

        private sealed class MarkerMetadata
        {
            internal bool Declared, Selected;
            internal readonly List<MarkerProgram> Programs = new List<MarkerProgram>();
        }

        private sealed class MarkerProgram
        {
            internal string Stage;
            internal long GpuProgramType, BlobIndex;
        }

        private static MarkerProgram[] ValidateConvertedMarkerPrograms(MarkerMetadata metadata, ShaderConversionReport report)
        {
            if (report.OriginalProgramCount < 0 || report.OutputProgramCount <= report.OriginalProgramCount)
                throw new InvalidDataException("Compatibility marker dependency report has no added program range.");
            foreach (var program in metadata.Programs)
            {
                bool d3d11 = program.Stage == "progVertex" && (program.GpuProgramType == 15 || program.GpuProgramType == 16)
                    || program.Stage == "progFragment" && (program.GpuProgramType == 17 || program.GpuProgramType == 18)
                    || program.Stage == "progGeometry" && (program.GpuProgramType == 19 || program.GpuProgramType == 20)
                    || program.Stage == "progHull" && program.GpuProgramType == 21
                    || program.Stage == "progDomain" && program.GpuProgramType == 22;
                if (!d3d11 || program.BlobIndex < 0 || program.BlobIndex >= report.OutputProgramCount)
                    throw new InvalidDataException("Compatibility marker selector has an unsupported D3D11 stage/type or lies outside the reported program table.");
            }
            var added = metadata.Programs.Where(program => program.BlobIndex >= report.OriginalProgramCount).ToArray();
            if (added.Length == 0)
                throw new InvalidDataException("Compatibility marker selectors do not reference any added D3D11 program in the reported conversion range.");
            return added;
        }

        private static MarkerMetadata ReadMarkerMetadata(AssetTypeValueField tree)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema))
                throw new InvalidDataException("Compatibility marker provenance requires a recognized complete Shader serialization shape.");
            const string marker = "ASSET_PIPELINE_COMPATIBILITY";
            var form = Field(tree, "m_ParsedForm");
            var result = new MarkerMetadata();
            var playerNames = schema.IsPlayer ? ArrayItems(Field(form, "m_KeywordNames")).Select(Text).ToArray() : null;
            if (playerNames != null && playerNames.Distinct(StringComparer.Ordinal).Count() != playerNames.Length)
                throw new InvalidDataException("Compatibility marker provenance contains duplicate player keyword names.");
            foreach (var subshader in ArrayItems(Field(form, "m_SubShaders")))
                foreach (var pass in ArrayItems(Field(subshader, "m_Passes")))
                {
                    var names = new Dictionary<long, string>();
                    if (playerNames != null)
                        for (int index = 0; index < playerNames.Length; index++) names.Add(index, playerNames[index]);
                    else
                        foreach (var pair in ArrayItems(Field(pass, "m_NameIndices")))
                        {
                            long index = Number(Field(pair, "second"));
                            if (index < 0 || names.ContainsKey(index))
                                throw new InvalidDataException("Compatibility marker provenance contains invalid or duplicate name indices.");
                            names.Add(index, Text(Field(pair, "first")));
                        }
                    result.Declared |= names.Values.Contains(marker, StringComparer.Ordinal);
                    foreach (var stageName in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" })
                        foreach (var program in ArrayItems(Field(Field(pass, stageName), "m_SubPrograms")))
                        {
                            bool selected = false;
                            foreach (var fieldName in schema.HasLocalKeywordArrays
                                ? new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" } : new[] { "m_KeywordIndices" })
                                foreach (var keyword in ArrayItems(Field(program, fieldName)))
                                {
                                    if (!names.TryGetValue(Number(keyword), out var name))
                                        throw new InvalidDataException("Compatibility marker provenance contains an undeclared keyword index.");
                                    selected |= string.Equals(name, marker, StringComparison.Ordinal);
                                }
                            if (selected)
                            {
                                result.Selected = true;
                                result.Programs.Add(new MarkerProgram { Stage = stageName,
                                    GpuProgramType = Number(Field(program, "m_GpuProgramType")), BlobIndex = Number(Field(program, "m_BlobIndex")) });
                            }
                        }
                }
            return result;
        }

        private static void RequireGraphObject(SerializedAsset serialized, UnityEngine.Object native,
            Func<string, long, UnityEngine.Object> graphObjectResolver, string role)
        {
            if (graphObjectResolver == null) return;
            if (serialized.Member.MemberId == null)
                throw new InvalidDataException("The graph " + role + " has no exact owning member receipt at " + Describe(serialized) + ".");
            var expected = graphObjectResolver(serialized.Member.MemberId, serialized.Info.PathId);
            if (expected == null || expected != native)
                throw new InvalidDataException("The native " + role + " differs from its exact graph owning getter at " + Describe(serialized) + ".");
        }

        private static SerializedAsset TryResolve(Dictionary<string, BundleMember> members,
            BundleMember sourceMember, PPtr pointer, bool allowUnbundledExternal)
        {
            if (pointer.PathId == 0) return null;
            if (sourceMember == null || !sourceMember.IsAssetsFile)
                throw new InvalidDataException("A serialized PPtr source file is not a serialized member of the converted bundle.");
            var sourceFile = sourceMember.Assets;
            if (pointer.FileId == 0) return FindAsset(sourceMember, pointer.PathId);
            if (pointer.FileId < 0 || pointer.FileId > sourceFile.file.Metadata.Externals.Count)
                throw new InvalidDataException("A serialized PPtr has an invalid external file ID " + pointer.FileId + ".");

            if (sourceMember.ExactExternals != null)
            {
                if (!sourceMember.ExactExternals.TryGetValue(pointer.FileId, out var target))
                    throw new InvalidDataException("A graph PPtr has no exact external ordinal binding.");
                return FindAsset(target, pointer.PathId);
            }

            var external = sourceFile.file.Metadata.Externals[(int)pointer.FileId - 1];
            var basename = Basename(external.PathName);
            var matches = members.Values.Where(member => string.Equals(member.Name, basename, StringComparison.Ordinal)).ToArray();
            if (matches.Length == 0)
            {
                if (allowUnbundledExternal) return null;
                throw new InvalidDataException("A required prefab PPtr resolves outside the converted bundle (external '" + external.PathName + "', path ID " + pointer.PathId + ").");
            }
            if (matches.Length != 1)
                throw new InvalidDataException("An external PPtr basename matches multiple UnityFS members ('" + basename + "').");
            if (!matches[0].IsAssetsFile)
                throw new InvalidDataException("An external PPtr resolves to a non-serialized UnityFS member ('" + basename + "').");
            return FindAsset(matches[0], pointer.PathId);
        }

        private static SerializedAsset Resolve(Dictionary<string, BundleMember> members,
            BundleMember sourceMember, PPtr pointer, bool allowUnbundledExternal)
        {
            var asset = TryResolve(members, sourceMember, pointer, allowUnbundledExternal);
            if (asset == null)
                throw new InvalidDataException("A required serialized PPtr could not be resolved in the converted bundle (file ID "
                    + pointer.FileId + ", path ID " + pointer.PathId + ").");
            return asset;
        }

        private static SerializedAsset FindAsset(BundleMember member, long pathId)
        {
            if (!member.IsAssetsFile)
                throw new InvalidDataException("A serialized PPtr resolves to a non-serialized UnityFS member ('" + member.Name + "').");
            var info = member.Assets.file.GetAssetInfo(pathId);
            if (info == null)
                throw new InvalidDataException("A serialized PPtr references missing path ID " + pathId + " in bundle member '" + member.Name + "'.");
            return new SerializedAsset(member, info);
        }

        private static AssetTypeValueField GetBaseField(AssetsManager manager, BundleMember member, AssetFileInfo info)
        {
            var file = member.Assets;
            if (!file.file.Metadata.TypeTreeEnabled)
                throw new InvalidDataException("Serialized type trees are required to establish shader identity in bundle member '" + member.Name + "'.");
            return manager.GetBaseField(file, info);
        }

        private static AssetTypeValueField Field(AssetTypeValueField parent, string name)
        {
            var field = parent[name];
            if (field == null || field.IsDummy)
                throw new InvalidDataException("Missing serialized field '" + name + "' while resolving prefab shader identity.");
            return field;
        }

        private static List<AssetTypeValueField> ArrayItems(AssetTypeValueField field)
        {
            var array = field.TemplateField.IsArray ? field : Field(field, "Array");
            if (!array.TemplateField.IsArray || array.Value == null || array.Value.ValueType != AssetValueType.Array)
                throw new InvalidDataException("Expected serialized array field '" + field.FieldName + "'.");
            return array.Children;
        }

        private static string Text(AssetTypeValueField field)
        {
            if (field.Value == null || field.Value.ValueType != AssetValueType.String)
                throw new InvalidDataException("Expected serialized string field '" + field.FieldName + "'.");
            return field.AsString;
        }

        private static PPtr ReadPointer(AssetTypeValueField field)
            => new PPtr(Number(Field(field, "m_FileID")), Number(Field(field, "m_PathID")));

        private static long Number(AssetTypeValueField field)
        {
            if (field.Value == null) throw new InvalidDataException("Missing serialized integer field '" + field.FieldName + "'.");
            var value = field.AsObject;
            if (value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong)
            {
                if (value is ulong unsigned && unsigned > long.MaxValue)
                    throw new InvalidDataException("Serialized integer field '" + field.FieldName + "' exceeds the supported range.");
                return Convert.ToInt64(value);
            }
            throw new InvalidDataException("Expected serialized integer field '" + field.FieldName + "'.");
        }

        private static void RequireType(SerializedAsset asset, AssetClassID expected, string role)
        {
            var actual = asset.Info.GetTypeId(asset.Member.Assets.file);
            if (actual != (int)expected)
                throw new InvalidDataException("The " + role + " PPtr resolves to class ID " + actual + " instead of " + expected + " at " + Describe(asset) + ".");
        }

        private static void RequireTransformType(SerializedAsset asset, string role)
        {
            var className = ClassName(asset);
            if (className != "Transform" && className != "RectTransform")
                throw new InvalidDataException("The " + role + " PPtr resolves to class '" + className + "' instead of Transform at " + Describe(asset) + ".");
        }

        private static string ClassName(SerializedAsset asset)
        {
            var typeId = asset.Info.GetTypeId(asset.Member.Assets.file);
            return Enum.GetName(typeof(AssetClassID), typeId) ?? typeId.ToString();
        }

        private static string Basename(string path)
        {
            var normalized = (path ?? string.Empty).Replace('\\', '/');
            var separator = normalized.LastIndexOf('/');
            return separator < 0 ? normalized : normalized.Substring(separator + 1);
        }

        private static string Describe(SerializedAsset asset) => asset.Member.Name + ":" + asset.Info.PathId;

        private sealed class BundleMember
        {
            internal BundleMember(string name, bool isAssetsFile)
            { Name = name; IsAssetsFile = isAssetsFile; }
            internal string Name { get; }
            internal string MemberId { get; set; }
            internal bool IsAssetsFile { get; }
            internal AssetsFileInstance Assets { get; set; }
            internal Dictionary<long, BundleMember> ExactExternals { get; set; }
        }

        private sealed class SerializedAsset
        {
            internal SerializedAsset(BundleMember member, AssetFileInfo info)
            { Member = member; Info = info; Identity = new AssetIdentity(member.Name, info.PathId); }
            internal BundleMember Member { get; }
            internal AssetFileInfo Info { get; }
            internal AssetIdentity Identity { get; }
            internal AssetTypeValueField Tree { get; set; }
        }

        private sealed class TransformNode
        {
            internal TransformNode(SerializedAsset transform, Transform native)
            { Transform = transform; Native = native; }
            internal SerializedAsset Transform { get; }
            internal Transform Native { get; }
        }

        private struct PPtr
        {
            internal PPtr(long fileId, long pathId) { FileId = fileId; PathId = pathId; }
            internal long FileId { get; }
            internal long PathId { get; }
        }

        internal struct AssetIdentity : IEquatable<AssetIdentity>
        {
            internal AssetIdentity(string file, long pathId) { File = file; PathId = pathId; }
            internal string File { get; }
            internal long PathId { get; }
            public bool Equals(AssetIdentity other) => PathId == other.PathId && string.Equals(File, other.File, StringComparison.Ordinal);
            public override bool Equals(object obj) => obj is AssetIdentity other && Equals(other);
            public override int GetHashCode() => unchecked((StringComparer.Ordinal.GetHashCode(File) * 397) ^ PathId.GetHashCode());
        }
    }
}
