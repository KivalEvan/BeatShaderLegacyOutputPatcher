using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        // TMP's default atlas material and a text component's styled material can
        // be different. Preserve both PPtrs. The player needs the current field
        // name to deserialize the former, even when it knows the legacy alias.
        private static int RemapFontMaterialTypes(AssetsManager manager, AssetsFileInstance assets,
            MemberSnapshot member, CancellationToken token)
        {
            var file = assets.file;
            var types = file.Metadata.TypeTreeTypes;
            var scripts = file.Metadata.ScriptTypes;
            int changed = 0;
            for (int i = 0; i < types.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                var type = types[i];
                if (type.TypeId != (int)AssetClassID.MonoBehaviour || type.IsStrippedType || type.IsRefType ||
                    type.ScriptTypeIndex == ushort.MaxValue || type.ScriptTypeIndex >= scripts.Count) continue;
                var script = scripts[type.ScriptTypeIndex];
                if (script.FileId != 0 || !member.Objects.TryGetValue(script.PathId, out var owner) ||
                    owner.Type != (int)AssetClassID.MonoScript) continue;
                var node = LegacyMaterialPointer(type.TypeBlob);
                if (node == null) continue;
                var identity = manager.GetBaseField(assets, file.GetAssetInfo(script.PathId));
                if (ScriptText(identity, "m_AssemblyName") != "Unity.TextMeshPro.dll" ||
                    ScriptText(identity, "m_Namespace") != "TMPro" ||
                    ScriptText(identity, "m_ClassName") != "TMP_FontAsset") continue;

                // The old string can be shared with other nodes. Append a name
                // and redirect only this field, leaving every object byte intact.
                var bytes = type.TypeBlob.StringBufferBytes;
                const string current = "m_Material\0";
                int start = bytes.Length;
                System.Array.Resize(ref bytes, checked(start + current.Length));
                Encoding.ASCII.GetBytes(current, 0, current.Length, bytes, start);
                type.TypeBlob.StringBufferBytes = bytes;
                node.NameStrOffset = (uint)start;
                member.Types[i] = SerializedTypeBytes(type, file);
                ++changed;
            }
            return changed;
        }

        private static TypeTreeNode LegacyMaterialPointer(TypeTreeBlob tree)
        {
            TypeTreeNode found = null;
            foreach (var node in tree.Nodes)
            {
                if (node.Level != 1) continue;
                string name = node.GetNameString(tree.StringBufferBytes);
                if (name == "m_Material") return null;
                if (name != "material") continue;
                if (found != null || node.ByteSize != 12 ||
                    node.GetTypeString(tree.StringBufferBytes) is not ("PPtr<Material>" or "PPtr<$Material>")) return null;
                found = node;
            }
            return found;
        }
    }
}
