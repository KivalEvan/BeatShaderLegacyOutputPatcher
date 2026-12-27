using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;

namespace AssetBundlePreview
{
    internal static partial class PreviewShaderIdentity
    {
        private static ISet<AssetIdentity> SelectNonParticipatingSourceNullMaterials(AssetsManager manager,
            Dictionary<string, BundleMember> members, SerializedAsset prefab,
            Dictionary<string, Dictionary<long, ShaderConversionReport>> reports, OriginalUnadmittedShaderGraphResult graph)
        {
            var bodies = new Dictionary<AssetIdentity, AssetIdentity>(); bool missingExternal = false;
            CollectMaterialReports(manager, members, prefab, reports, false, false, graph,
                missingExternalDependency: () => missingExternal = true, ignoreUnconverted: true,
                nonParticipatingSourceNullBodies: bodies);
            var candidates = missingExternal ? new HashSet<AssetIdentity>() : new HashSet<AssetIdentity>(bodies.Values);
            if (candidates.Count == 0) return candidates;
            // The exception belongs to a Material's exact incoming body0 occurrences, never
            // to Unity's shared error Shader getter or to a Material/Shader name.
            void ClosePointer(AssetIdentity owner, int ownerClass, string field, AssetIdentity target, bool retentionOnly)
            {
                if (!retentionOnly && candidates.Contains(target)
                    && (ownerClass != (int)AssetClassID.ParticleSystemRenderer || field != "/m_Materials/Array/0"
                        || !bodies.TryGetValue(owner, out var body) || !body.Equals(target))) candidates.Remove(target);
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
                        var target = TryResolve(members, member, pointer, true); if (target == null) return;
                        bool preload = ownerClass == (int)AssetClassID.AssetBundle && tree.TemplateField.Type == "PPtr<Object>"
                            && path.StartsWith("/m_PreloadTable/Array/", StringComparison.Ordinal);
                        ClosePointer(owner, ownerClass, path, target.Identity, preload); return;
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
            return candidates;
        }
    }
}
