using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalAuthoredSubshaderTagInventory
    {
        // Invoke lazily only after an existing rule rejects a dependent owner. The archive limits were checked by BundleConverter.
        internal static ISet<string> Read(AssetsManager manager, BundleFileInstance bundle, CancellationToken token)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var shaderKeys = new List<string>();
            for (int index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index)) continue;
                var file = manager.LoadAssetsFileFromBundle(bundle, index, false);
                foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
                {
                    token.ThrowIfCancellationRequested();
                    Require(file.file.Metadata.TypeTreeEnabled,
                        "Authored primary identity requires inspectable Shader and Material tag metadata across the archive");
                    shaderKeys.Clear();
                    if (SerializedShaderTagReader.TryRead(manager, file, info, shaderKeys))
                    {
                        keys.UnionWith(shaderKeys);
                        continue;
                    }
                    var tree = manager.GetBaseField(file, info);
                    foreach (var sub in Items(Field(tree, "m_ParsedForm"), "m_SubShaders"))
                    {
                        Add(Field(sub, "m_Tags"), "tags");
                        foreach (var pass in Items(sub, "m_Passes")) Add(Field(Field(pass, "m_State"), "m_Tags"), "tags");
                    }
                }
                foreach (var info in file.file.GetAssetsOfType(AssetClassID.Material))
                {
                    token.ThrowIfCancellationRequested();
                    Require(file.file.Metadata.TypeTreeEnabled,
                        "Authored primary identity requires inspectable Shader and Material tag metadata across the archive");
                    var tree = manager.GetBaseField(file, info);
                    var overrides = tree["stringTagMap"];
                    if (!overrides.IsDummy)
                        foreach (var pair in Array(overrides).Children) keys.Add(Text(pair, "first"));
                }
            }
            return keys;

            void Add(AssetTypeValueField owner, string name)
            { foreach (var pair in Items(owner, name)) keys.Add(Text(pair, "first")); }
        }
    }
}
