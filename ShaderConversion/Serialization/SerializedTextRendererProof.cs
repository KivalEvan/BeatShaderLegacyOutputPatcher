using System;
using AssetsTools.NET;

namespace ShaderConversion
{
    // This proves a text producer, not absent geometry. Native use needs separate ignored-text ownership.
    internal static class SerializedTextRendererProof
    {
        internal sealed class SourceObject
        {
            internal long PathId;
            internal int ClassId;
            internal AssetTypeValueField Tree;
        }

        internal static bool TryRead(SourceObject renderer, Func<long, SourceObject> localObject,
            out long textMeshId, out int fontFileId, out long fontPathId)
        {
            textMeshId = fontPathId = 0; fontFileId = 0;
            if (renderer.ClassId != 23 || renderer.Tree.TemplateField.Type != "MeshRenderer"
                || !Local(renderer.Tree["m_GameObject"], out var ownerId) || ownerId == 0) return false;
            var owner = localObject(ownerId);
            if (owner.ClassId != 1 || owner.Tree.TemplateField.Type != "GameObject") return false;
            var components = owner.Tree["m_Component"]["Array"];
            if (components.IsDummy || components.Children.Count != 3) return false;
            bool transformFound = false, rendererFound = false; SourceObject text = null;
            foreach (var entry in components.Children)
            {
                if (!Local(entry["component"], out var id) || id == 0) return false;
                var component = localObject(id);
                if (!Local(component.Tree["m_GameObject"], out var componentOwner) || componentOwner != ownerId) return false;
                if (component.ClassId == 4 && component.Tree.TemplateField.Type == "Transform" && !transformFound)
                    transformFound = true;
                else if (component.ClassId == 23 && id == renderer.PathId && !rendererFound)
                    rendererFound = true;
                else if (component.ClassId == 102 && component.Tree.TemplateField.Type == "TextMesh" && text == null)
                    text = component;
                else return false;
            }
            if (!transformFound || !rendererFound || text == null) return false;
            var batch = renderer.Tree["m_StaticBatchInfo"];
            if (batch.IsDummy || batch["firstSubMesh"].IsDummy || batch["firstSubMesh"].AsUInt != 0
                || batch["subMeshCount"].IsDummy || batch["subMeshCount"].AsUInt != 0
                || !Local(renderer.Tree["m_StaticBatchRoot"], out var batchRoot) || batchRoot != 0
                || !Local(renderer.Tree["m_AdditionalVertexStreams"], out var streams) || streams != 0) return false;
            var font = text.Tree["m_Font"];
            if (font.IsDummy || (font.TemplateField.Type != "PPtr<Font>" && font.TemplateField.Type != "PPtr<$Font>")
                || font["m_FileID"].IsDummy || font["m_PathID"].IsDummy
                || font["m_FileID"].AsInt < 0 || font["m_PathID"].AsLong == 0) return false;
            textMeshId = text.PathId; fontFileId = font["m_FileID"].AsInt; fontPathId = font["m_PathID"].AsLong;
            return true;
        }

        private static bool Local(AssetTypeValueField pointer, out long pathId)
        {
            pathId = 0;
            if (pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy
                || pointer["m_FileID"].AsInt != 0) return false;
            pathId = pointer["m_PathID"].AsLong; return true;
        }
    }
}
