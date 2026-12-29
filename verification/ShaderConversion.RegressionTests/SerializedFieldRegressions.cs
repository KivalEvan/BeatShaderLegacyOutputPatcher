using System.Text;
using AssetsTools.NET;
using ShaderConversion;
using static TestSupport;

internal static class SerializedFieldRegressions
{
    internal static void Run(Action<string, Action> run)
    {
        run("A TMP font rename preserves the pointer type and original strings and is idempotent", () =>
        {
            var tree = TextTree();
            byte[] original = tree.StringBufferBytes.ToArray();
            Check(Upgrade(tree, "TMP_FontAsset", "Other") == 0, "An unrelated script was changed.");
            Check(Upgrade(tree, "TMP_FontAsset") == 1 && Name(tree, 1) == "m_Material" &&
                tree.Nodes[1].GetTypeString(tree.StringBufferBytes) == "PPtr<$Material>" &&
                original.SequenceEqual(tree.StringBufferBytes.Take(original.Length)), "Pointer type or previous string data changed.");
            byte[] once = tree.StringBufferBytes;
            Check(Upgrade(tree, "TMP_FontAsset") == 0 && once == tree.StringBufferBytes, "The rename was repeated.");
        });
        run("TMP sprite material and glyph table move together only with the complete glyph layout", () =>
        {
            var old = TextTree(sprite: true);
            old.Nodes[7].ByteSize = 60;
            Check(Upgrade(old, "TMP_SpriteAsset") == 0 && Name(old, 1) == "material" && Name(old, 4) == "m_SpriteGlyphTable",
                "A mismatched table produced a partial migration.");
            var tree = TextTree(sprite: true);
            Check(Upgrade(tree, "TMP_SpriteAsset") == 2 && Name(tree, 1) == "m_Material" &&
                Name(tree, 4) == "m_GlyphTable" && Upgrade(tree, "TMP_SpriteAsset") == 0, "Material and glyphs diverged.");
        });
        run("TMP wrapping requires one aligned legacy byte and an unambiguous destination", () =>
        {
            var tree = TextTree();
            tree.Nodes[4].MetaFlags = 0;
            Check(Upgrade(tree, "TextMeshPro") == 0, "Unaligned flag was accepted.");
            Check(Upgrade(TextTree(collision: true), "TextMeshPro") == 0, "A current field was shadowed.");
            tree = TextTree();
            Check(Upgrade(tree, "TextMeshProUGUI") == 1 && Name(tree, 4) == "m_TextWrappingMode" &&
                tree.Nodes[4].ByteSize == 1 && Name(tree, 1) == "material", "Wrapping changed an unrelated field or wire size.");
        });
    }

    private static string Name(TypeTreeBlob tree, int i) => tree.Nodes[i].GetNameString(tree.StringBufferBytes);

    private static int Upgrade(TypeTreeBlob tree, string type, string assembly = "Unity.TextMeshPro.dll")
    {
        static AssetTypeValueField Text(string name, string value) => new()
        {
            TemplateField = new() { Name = name, Type = "string", ValueType = AssetValueType.String },
            Children = [], Value = new AssetTypeValue(value)
        };
        List<AssetTypeValueField> fields = [Text("m_ClassName", type), Text("m_AssemblyName", assembly), Text("m_Namespace", "TMPro")];
        var script = new AssetTypeValueField { TemplateField = new() { Children = fields.Select(f => f.TemplateField).ToList() }, Children = fields };
        var owner = Invoke(typeof(BundleConverter).GetMethod("TextScript", All)!, null, script);
        var names = Invoke(typeof(BundleConverter).GetMethod("FindTextFields", All)!, null, tree);
        return (int)Invoke(typeof(BundleConverter).GetMethod("UpgradeTextFields", All)!, null, tree, owner, names)!;
    }

    private static TypeTreeBlob TextTree(bool sprite = false, bool collision = false)
    {
        var tree = new TypeTreeBlob { Nodes = [] };
        var bytes = new List<byte>();
        uint Store(string value)
        {
            uint offset = (uint)bytes.Count;
            bytes.AddRange(Encoding.ASCII.GetBytes(value + "\0"));
            return offset;
        }
        void Add(byte level, string type, string name, int size) => tree.Nodes.Add(new()
        {
            Level = level, Version = 1, TypeStrOffset = Store(type), NameStrOffset = Store(name), ByteSize = size,
            TypeFlags = type == "Array" ? (TypeTreeNodeFlags)1 : 0
        });
        Add(0, "MonoBehaviour", "Base", -1);
        Add(1, "PPtr<$Material>", "material", 12);
        Add(2, "int", "m_FileID", 4);
        Add(2, "SInt64", "m_PathID", 8);
        if (sprite)
        {
            Add(1, "TMP_SpriteGlyph", "m_SpriteGlyphTable", -1);
            Add(2, "Array", "Array", -1);
            Add(3, "int", "size", 4);
            Add(3, "TMP_SpriteGlyph", "data", 64);
            Add(4, "unsigned int", "m_Index", 4);
            Add(4, "GlyphMetrics", "m_Metrics", 20);
            foreach (var name in new[] { "m_Width", "m_Height", "m_HorizontalBearingX", "m_HorizontalBearingY", "m_HorizontalAdvance" })
                Add(5, "float", name, 4);
            Add(4, "GlyphRect", "m_GlyphRect", 16);
            foreach (var name in new[] { "m_X", "m_Y", "m_Width", "m_Height" }) Add(5, "int", name, 4);
            Add(4, "float", "m_Scale", 4);
            Add(4, "int", "m_AtlasIndex", 4);
            Add(4, "int", "m_ClassDefinitionType", 4);
            Add(4, "PPtr<$Sprite>", "sprite", 12);
            Add(5, "int", "m_FileID", 4);
            Add(5, "SInt64", "m_PathID", 8);
        }
        else
        {
            Add(1, "UInt8", "m_enableWordWrapping", 1);
            tree.Nodes[4].MetaFlags = 0x4000;
            if (collision) Add(1, "int", "m_TextWrappingMode", 4);
        }
        tree.StringBufferBytes = bytes.ToArray();
        return tree;
    }
}
