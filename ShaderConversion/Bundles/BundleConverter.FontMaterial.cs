using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private enum TextOwner { Unknown, Font, Sprite, Component, Ui }

        private static TextOwner TextScript(AssetTypeValueField identity)
        {
            string name = ScriptText(identity, "m_ClassName");
            string assembly = ScriptText(identity, "m_AssemblyName");
            string ns = ScriptText(identity, "m_Namespace");
            if (ns == "TMPro" && assembly is "Unity.TextMeshPro.dll" or "Unity.TextMeshPro")
                return name switch
                {
                    "TMP_FontAsset" => TextOwner.Font,
                    "TMP_SpriteAsset" => TextOwner.Sprite,
                    "TextMeshPro" => TextOwner.Component,
                    "TextMeshProUGUI" => TextOwner.Ui,
                    _ => TextOwner.Unknown
                };
            return name == "CurvedTextMeshPro" && ns == "HMUI" &&
                assembly is "BeatSaber.ViewSystem" or "BeatSaber.ViewSystem.dll" ? TextOwner.Ui : TextOwner.Unknown;
        }

        private static AssetFileInfo LocalComponentScript(AssetsFile file, MemberSnapshot member, int typeIndex)
        {
            var type = file.Metadata.TypeTreeTypes[typeIndex];
            var scripts = file.Metadata.ScriptTypes;
            if (type.TypeId != (int)AssetClassID.MonoBehaviour || type.IsStrippedType || type.IsRefType ||
                type.ScriptTypeIndex == ushort.MaxValue || type.ScriptTypeIndex >= scripts.Count) return null;
            var script = scripts[type.ScriptTypeIndex];
            return script.FileId == 0 && member.Objects.TryGetValue(script.PathId, out var owner) &&
                owner.Type == (int)AssetClassID.MonoScript ? file.GetAssetInfo(script.PathId) : null;
        }

        // FormerlySerializedAs is editor-only. Resolve the actual local MonoScript and
        // change only the expected type metadata. Publication still checks all payloads.
        private static int UpgradeSerializedFields(AssetsManager manager, AssetsFileInstance assets,
            MemberSnapshot member, CancellationToken token, bool fontOnly, out int fontMaterials)
        {
            int count = 0;
            fontMaterials = 0;
            var file = assets.file;
            if (!file.Metadata.TypeTreeEnabled) return 0;
            var types = file.Metadata.TypeTreeTypes;
            for (int i = 0; i < types.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                var script = LocalComponentScript(file, member, i);
                if (script == null) continue;
                var type = types[i];
                var tree = type.TypeBlob;
                var fields = FindTextFields(tree);
                if (!fields.material.Legacy && (fontOnly || !fields.glyphs.Legacy && !fields.wrapping.Legacy)) continue;
                var role = TextScript(manager.ReadObjectTree(assets, script));
                if (fontOnly && role != TextOwner.Font) continue;
                int renamed = UpgradeTextFields(tree, role, fields);
                if (renamed == 0) continue;
                if (role == TextOwner.Font) ++fontMaterials;
                member.Types[i] = SerializedTypeBytes(type, file);
                count += renamed;
            }
            return count;
        }

        // The root is node zero. A second occurrence of either spelling makes
        // the field ambiguous, regardless of whether the names are identical.
        private struct FieldAlias
        {
            internal int Index;
            internal bool Legacy;
            internal void Record(int index, bool legacy)
            {
                Index = Index == 0 ? index : -1;
                Legacy = Index > 0 && legacy;
            }
        }

        private static (FieldAlias material, FieldAlias glyphs, FieldAlias wrapping) FindTextFields(TypeTreeBlob tree)
        {
            FieldAlias material = default, glyphs = default, wrapping = default;
            for (int i = 1; i < tree.Nodes.Count; ++i)
            {
                var node = tree.Nodes[i];
                if (node.Level != 1) continue;
                switch (node.GetNameString(tree.StringBufferBytes))
                {
                    case "material": material.Record(i, true); break;
                    case "m_Material": material.Record(i, false); break;
                    case "m_SpriteGlyphTable": glyphs.Record(i, true); break;
                    case "m_GlyphTable": glyphs.Record(i, false); break;
                    case "m_enableWordWrapping": wrapping.Record(i, true); break;
                    case "m_TextWrappingMode": wrapping.Record(i, false); break;
                }
            }
            return (material, glyphs, wrapping);
        }

        private static int UpgradeTextFields(TypeTreeBlob tree, TextOwner role,
            (FieldAlias material, FieldAlias glyphs, FieldAlias wrapping) fields)
        {
            bool pointer = false, table = false, wrap = false;
            if (role is TextOwner.Font or TextOwner.Sprite)
            {
                if (fields.material.Index <= 0 || !IsTextMaterial(tree, fields.material.Index)) return 0;
                pointer = fields.material.Legacy;
                if (role == TextOwner.Sprite)
                {
                    // TMP needs both the material and the glyph list. Moving only
                    // one when the other is incompatible still breaks mesh creation.
                    if (fields.glyphs.Index <= 0 || !IsSpriteGlyphTable(tree, fields.glyphs)) return 0;
                    table = fields.glyphs.Legacy;
                }
            }
            else if (role is TextOwner.Component or TextOwner.Ui)
                wrap = fields.wrapping.Legacy && IsTextWrapping(tree, fields.wrapping.Index);
            if (!pointer && !table && !wrap) return 0;

            // Multiple nodes can share a string. Append names once per type and
            // redirect only the qualified nodes, retaining the original wire types.
            const string materialName = "m_Material\0", glyphName = "m_GlyphTable\0", wrappingName = "m_TextWrappingMode\0";
            var bytes = tree.StringBufferBytes;
            int pos = bytes.Length;
            System.Array.Resize(ref bytes, checked(pos + (pointer ? materialName.Length : 0) +
                (table ? glyphName.Length : 0) + (wrap ? wrappingName.Length : 0)));
            if (pointer) Rename(fields.material.Index, materialName);
            if (table) Rename(fields.glyphs.Index, glyphName);
            if (wrap) Rename(fields.wrapping.Index, wrappingName);
            tree.StringBufferBytes = bytes;
            return pointer && table ? 2 : 1;

            void Rename(int index, string name)
            {
                tree.Nodes[index].NameStrOffset = (uint)pos;
                pos += Encoding.ASCII.GetBytes(name, 0, name.Length, bytes, pos);
            }
        }

        // TMP maps false to NoWrap (0) and true to Normal (1). Unity reads the
        // old aligned byte as the new enum. Never consume the padding as data.
        private static bool IsTextWrapping(TypeTreeBlob tree, int index)
        {
            var n = tree.Nodes[index];
            return n.ByteSize == 1 && n.Version == 1 && (int)n.TypeFlags == 0 &&
                (n.MetaFlags & 0x4000) != 0 && n.GetTypeString(tree.StringBufferBytes) == "UInt8" &&
                EndOfField(tree, index + 1);
        }

        private static bool IsTextMaterial(TypeTreeBlob tree, int start)
        {
            var n = tree.Nodes[start];
            return n.ByteSize == 12 && n.Version == 1 && (int)n.TypeFlags == 0 && (n.MetaFlags & 0x4000) == 0 &&
                n.GetTypeString(tree.StringBufferBytes) is "PPtr<Material>" or "PPtr<$Material>" &&
                FieldShape(tree, start + 1, 2, "m_FileID", "int", 4) &&
                FieldShape(tree, start + 2, 2, "m_PathID", "SInt64", 8) &&
                EndOfField(tree, start + 3);
        }

        // The list element must have the target TextCore.Glyph layout followed
        // by the Sprite reference. The same managed list type has older layouts.
        private static bool IsSpriteGlyphTable(TypeTreeBlob tree, FieldAlias field)
        {
            int index = field.Index;
            bool Match(int level, string name, string type, int size, int flags = 0) =>
                FieldShape(tree, index++, level, name, type, size, flags);

            return Match(1, field.Legacy ? "m_SpriteGlyphTable" : "m_GlyphTable", "TMP_SpriteGlyph", -1) &&
                Match(2, "Array", "Array", -1, 1) && Match(3, "size", "int", 4) &&
                Match(3, "data", "TMP_SpriteGlyph", 64) && Match(4, "m_Index", "unsigned int", 4) &&
                Match(4, "m_Metrics", "GlyphMetrics", 20) && Match(5, "m_Width", "float", 4) &&
                Match(5, "m_Height", "float", 4) && Match(5, "m_HorizontalBearingX", "float", 4) &&
                Match(5, "m_HorizontalBearingY", "float", 4) && Match(5, "m_HorizontalAdvance", "float", 4) &&
                Match(4, "m_GlyphRect", "GlyphRect", 16) && Match(5, "m_X", "int", 4) && Match(5, "m_Y", "int", 4) &&
                Match(5, "m_Width", "int", 4) && Match(5, "m_Height", "int", 4) &&
                Match(4, "m_Scale", "float", 4) && Match(4, "m_AtlasIndex", "int", 4) &&
                Match(4, "m_ClassDefinitionType", "int", 4) && Match(4, "sprite", "PPtr<$Sprite>", 12) &&
                Match(5, "m_FileID", "int", 4) && Match(5, "m_PathID", "SInt64", 8) && EndOfField(tree, index);
        }

        private static bool EndOfField(TypeTreeBlob tree, int index) =>
            index == tree.Nodes.Count || tree.Nodes[index].Level == 1;

        private static bool FieldShape(TypeTreeBlob tree, int index, int level, string name, string type, int size, int flags = 0)
        {
            if (index >= tree.Nodes.Count) return false;
            var n = tree.Nodes[index];
            return n.Level == level && n.Version == 1 && n.ByteSize == size && (int)n.TypeFlags == flags &&
                (n.MetaFlags & 0x4000) == 0 && n.GetNameString(tree.StringBufferBytes) == name &&
                n.GetTypeString(tree.StringBufferBytes) == type;
        }
    }
}
