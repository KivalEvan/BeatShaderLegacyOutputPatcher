using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static bool HasNoNonModifiableTextures(AssetTypeValueField tree)
        {
            var bindings = tree["m_NonModifiableTextures"];
            if (!bindings.IsDummy) return Items(tree, "m_NonModifiableTextures").Count == 0;
            Require(!tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures"),
                "Declared immutable texture binding table is missing its value.");
            // Complete recognized older templates omit this table. A missing value in
            // a later template, or an unknown template with the field removed, is invalid.
            ReadSerializationSchema(tree);
            return true;
        }
    }
}
