using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        internal static IReadOnlyList<AssetIdentity> SelectNonParticipatingShaderIdentities(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress)
            => ReadGraph(graph, (manager, members) =>
            {
                var selected = SelectGraphPrefab(manager, members, graph, assetAddress);
                var demand = new Dictionary<AssetIdentity, bool>();
                var bodies = new Dictionary<AssetIdentity, AssetIdentity>();
                CollectMaterialReports(manager, members, FindAsset(members[selected.MemberName], selected.PathId),
                    IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()),
                    false, false, graph, ignoreUnconverted: true, inputDemand: demand, nonParticipatingBodyMaterials: bodies);
                return CloseShaderConsumers(manager, members, demand, bodies, graph);
            });

        internal static IReadOnlyList<AssetIdentity> SelectNonParticipatingShaderIdentities(BundleConversionResult result, string assetAddress)
        {
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(result.BundleBytes, false), "nonparticipating-body-input-selection", true);
                var members = LoadMembers(manager, bundle); var demand = new Dictionary<AssetIdentity, bool>(); bool missingExternal = false;
                var bodies = new Dictionary<AssetIdentity, AssetIdentity>();
                CollectMaterialReports(manager, members, FindPrefab(manager, members, assetAddress), IndexReports(result.Shaders),
                    false, false, ignoreUnconverted: true, missingExternalDependency: () => missingExternal = true, inputDemand: demand,
                    nonParticipatingBodyMaterials: bodies);
                return missingExternal ? Array.Empty<AssetIdentity>() : CloseShaderConsumers(manager, members, demand, bodies, null);
            }
            finally { manager.UnloadAll(); }
        }

        internal static IReadOnlyList<ShaderConversionReport> SelectParticipatingGraphMaterialReports(
            OriginalUnadmittedShaderGraphResult graph, string assetAddress, bool deferDormantSourceNullShaders = false)
        {
            var deferred = new HashSet<AssetIdentity>(SelectNonParticipatingShaderIdentities(graph, assetAddress));
            return ReadGraph(graph, (manager, members) =>
            {
                var selected = SelectGraphPrefab(manager, members, graph, assetAddress);
                return CollectMaterialReports(manager, members, FindAsset(members[selected.MemberName], selected.PathId),
                    IndexReports(graph.Shaders.Where(shader => shader.Report != null).Select(shader => shader.Report).ToArray()),
                    false, false, graph, deferDormantSourceNullShaders: deferDormantSourceNullShaders, deferredInputShaders: deferred);
            });
        }

        internal static IReadOnlyList<ShaderConversionReport> SelectNonParticipatingMaterialReports(BundleConversionResult result, string assetAddress)
        {
            var deferred = new HashSet<AssetIdentity>(SelectNonParticipatingShaderIdentities(result, assetAddress));
            return result.Shaders.Where(report => deferred.Contains(new AssetIdentity(report.SerializedFile, report.ShaderPathId))).ToArray();
        }

        private static IReadOnlyList<AssetIdentity> CloseShaderConsumers(AssetsManager manager, Dictionary<string, BundleMember> members,
            Dictionary<AssetIdentity, bool> demand, Dictionary<AssetIdentity, AssetIdentity> bodies, OriginalUnadmittedShaderGraphResult graph)
        {
            var candidates = new HashSet<AssetIdentity>(demand.Where(pair => !pair.Value).Select(pair => pair.Key));
            if (candidates.Count == 0) return Array.Empty<AssetIdentity>();
            // A named dependency or UsePass on a participating Shader has no exact target identity here.
            // Leave ordinary input demand intact rather than infer a Shader lookup from its name.
            foreach (var active in demand.Where(pair => pair.Value))
            {
                var shader = FindAsset(members[active.Key.File], active.Key.PathId);
                var parsed = Field(GetBaseField(manager, shader.Member, shader.Info), "m_ParsedForm");
                if (!string.IsNullOrEmpty(Field(parsed, "m_FallbackName").AsString)
                    || ArrayItems(Field(parsed, "m_Dependencies")).Count != 0
                    || ArrayItems(Field(parsed, "m_SubShaders")).Any(sub => ArrayItems(Field(sub, "m_Passes")).Any(pass => Field(pass, "m_Type").AsInt != 0)))
                    return Array.Empty<AssetIdentity>();
            }
            var materialShaders = new Dictionary<AssetIdentity, AssetIdentity>();
            var bodyMaterials = new HashSet<AssetIdentity>(bodies.Values);
            foreach (var member in members.Values.Where(member => member.IsAssetsFile))
                foreach (var info in member.Assets.file.GetAssetsOfType(AssetClassID.Material))
                {
                    var pointer = ReadPointer(Field(GetBaseField(manager, member, info), "m_Shader"));
                    if (pointer.PathId == 0) continue;
                    var shader = TryResolve(members, member, pointer, true);
                    if (shader != null && candidates.Contains(shader.Identity)) materialShaders.Add(new AssetIdentity(member.Name, info.PathId), shader.Identity);
                }
            // A Material/Shader reference is harmless only when its complete incoming set
            // consists of the exact selected body0 occurrences proved above. Unknown owners
            // retain demand even if their class, name or current activity resembles a renderer.
            void ClosePointer(AssetIdentity owner, int ownerClass, string field, AssetIdentity target, bool retentionOnly)
            {
                if (retentionOnly) return;
                if (candidates.Contains(target) && (ownerClass != (int)AssetClassID.Material || field != "/m_Shader"
                    || !materialShaders.TryGetValue(owner, out var materialShader) || !materialShader.Equals(target)
                    || !bodyMaterials.Contains(owner))) candidates.Remove(target);
                if (materialShaders.TryGetValue(target, out var shader) && (ownerClass != (int)AssetClassID.ParticleSystemRenderer
                    || field != "/m_Materials/Array/0" || !bodies.TryGetValue(owner, out var bodyMaterial) || !bodyMaterial.Equals(target))) candidates.Remove(shader);
            }
            if (graph != null)
            {
                var owners = graph.Members.ToDictionary(member => member.MemberId, member => member.OutputName, StringComparer.Ordinal);
                foreach (var pointer in graph.Pointers)
                    ClosePointer(new AssetIdentity(owners[pointer.SourceMemberId], pointer.OwnerPathId), pointer.OwnerClassId, pointer.Field,
                        new AssetIdentity(owners[pointer.TargetMemberId], pointer.PathId), pointer.RetentionOnlyPreload);
            }
            else
            {
                void ReadPointers(BundleMember member, AssetIdentity owner, int ownerClass, AssetTypeValueField tree, string path)
                {
                    if (tree.TemplateField.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                    {
                        var pointer = ReadPointer(tree); if (pointer.PathId == 0) return;
                        var target = TryResolve(members, member, pointer, true);
                        // An absent external target cannot be one of this bundle's exact
                        // local candidates. Its owner's outgoing dependency is not an incoming use.
                        if (target == null) return;
                        bool preload = ownerClass == (int)AssetClassID.AssetBundle && tree.TemplateField.Type == "PPtr<Object>"
                            && path.StartsWith("/m_PreloadTable/Array/", StringComparison.Ordinal);
                        ClosePointer(owner, ownerClass, path, target.Identity, preload);
                        return;
                    }
                    for (int index = 0; index < tree.Children.Count; index++)
                    {
                        var child = tree.Children[index];
                        ReadPointers(member, owner, ownerClass, child, path + "/" + (tree.TemplateField.IsArray
                            ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : child.FieldName));
                    }
                }
                foreach (var member in members.Values.Where(member => member.IsAssetsFile))
                    foreach (var info in member.Assets.file.AssetInfos)
                        ReadPointers(member, new AssetIdentity(member.Name, info.PathId), info.GetTypeId(member.Assets.file),
                            GetBaseField(manager, member, info), string.Empty);
            }
            return candidates.ToArray();
        }

        private static bool HasNonParticipatingInputUse(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset renderer, AssetTypeValueField tree, AssetTypeValueField gameObjectTree,
            int slot, IReadOnlyList<AssetTypeValueField> slots)
        {
            if (renderer.Info.GetTypeId(renderer.Member.Assets.file) != (int)AssetClassID.ParticleSystemRenderer
                || slot != 0 || slots.Count != 2 || Field(tree, "m_RenderMode").AsInt != (int)ParticleSystemRenderMode.None
                || !HasEnabledParticleTrails(manager, members, renderer.Member, gameObjectTree)) return false;
            // A null/missing trail owner cannot obtain the existing complete native slot1 registration.
            var trailPointer = ReadPointer(slots[1]);
            if (trailPointer.PathId == 0) return false;
            var trail = TryResolve(members, renderer.Member, trailPointer, true);
            if (trail == null) return false;
            RequireType(trail, AssetClassID.Material, "nonparticipating body companion trail Material");
            var shader = ReadPointer(Field(GetBaseField(manager, trail.Member, trail.Info), "m_Shader"));
            if (shader.PathId == 0) return false;
            var trailShader = TryResolve(members, trail.Member, shader, true);
            if (trailShader == null) return false;
            RequireType(trailShader, AssetClassID.Shader, "nonparticipating body companion trail Shader");
            return true;
        }
    }
}
