using System.Collections.Generic;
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
        private static bool TryGetIgnoredTextSource(AssetsManager manager, Dictionary<string, BundleMember> members,
            SerializedAsset renderer, OriginalUnadmittedShaderGraphResult graph, out SerializedAsset text, out SerializedAsset font)
        {
            text = font = null;
            if (graph?.FontRecordsPreserved != true) return false;
            SerializedTextRendererProof.SourceObject Read(long id)
            {
                var asset = FindAsset(renderer.Member, id);
                return new SerializedTextRendererProof.SourceObject { PathId = id,
                    ClassId = asset.Info.GetTypeId(asset.Member.Assets.file), Tree = GetBaseField(manager, asset.Member, asset.Info) };
            }
            if (!SerializedTextRendererProof.TryRead(Read(renderer.Info.PathId), Read, out var textId, out _, out _)) return false;
            text = FindAsset(renderer.Member, textId);
            font = Resolve(members, text.Member, ReadPointer(Field(GetBaseField(manager, text.Member, text.Info), "m_Font")), false);
            RequireType(font, AssetClassID.Font, "ignored TextMesh Font");
            var resolvedFont = font;
            return graph.FontExcludedObjects.Any(record => record.MemberId == resolvedFont.Member.MemberId
                && record.PathId == resolvedFont.Info.PathId && record.ClassId == 128);
        }
    }
}
