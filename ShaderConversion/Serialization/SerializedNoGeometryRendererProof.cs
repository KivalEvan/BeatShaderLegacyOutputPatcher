using System;
using AssetsTools.NET;

namespace ShaderConversion
{
    // Linked into the preview: a material edge keeps its binding, but requires no
    // executable only while the matching native owner holds the no-producer lifetime.
    internal static class SerializedNoGeometryRendererProof
    {
        internal sealed class SourceObject
        {
            internal long PathId;
            internal int ClassId;
            internal AssetTypeValueField Tree;
        }

        internal static bool Matches(SourceObject renderer, Func<long, SourceObject> localObject)
        {
            if (renderer.ClassId != 23 || renderer.Tree.TemplateField.Type != "MeshRenderer") return false;
            var owner = renderer.Tree["m_GameObject"];
            if (!Local(owner, out var ownerId) || ownerId == 0) return false;
            var gameObject = localObject(ownerId);
            if (gameObject.ClassId != 1 || gameObject.Tree.TemplateField.Type != "GameObject") return false;
            var components = gameObject.Tree["m_Component"]["Array"];
            if (components.IsDummy || components.Children.Count != 2) return false;
            bool transformFound = false, rendererFound = false;
            foreach (var entry in components.Children)
            {
                if (!Local(entry["component"], out var id) || id == 0) return false;
                var component = localObject(id);
                if (!Local(component.Tree["m_GameObject"], out var componentOwner) || componentOwner != ownerId) return false;
                if (component.ClassId == 4 && component.Tree.TemplateField.Type == "Transform" && !transformFound)
                    transformFound = true;
                else if (component.ClassId == 23 && id == renderer.PathId && !rendererFound)
                    rendererFound = true;
                else return false;
            }
            var batch = renderer.Tree["m_StaticBatchInfo"];
            return transformFound && rendererFound && !batch.IsDummy
                && !batch["firstSubMesh"].IsDummy && batch["firstSubMesh"].AsUInt == 0
                && !batch["subMeshCount"].IsDummy && batch["subMeshCount"].AsUInt == 0
                && Local(renderer.Tree["m_StaticBatchRoot"], out var batchRoot) && batchRoot == 0
                && Local(renderer.Tree["m_AdditionalVertexStreams"], out var streams) && streams == 0;
        }

        private static bool Local(AssetTypeValueField pointer, out long pathId)
        {
            pathId = 0;
            if (pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy
                || pointer["m_FileID"].AsInt != 0) return false;
            pathId = pointer["m_PathID"].AsLong;
            return true;
        }
    }
}
