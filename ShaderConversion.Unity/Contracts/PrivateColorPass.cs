using System;
using System.Collections.Generic;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Shared by ordinary and retained color projections. Each owner still decides
    // which passes it can run, which keywords it owns and which inputs it supplies.
    internal static class PrivateColorPass
    {
        internal static int ReadMode(List<AssetTypeValueField> tags, out string key, out string mode,
            string ambiguous, string unsupported)
        {
            int found = -1;
            key = "LightMode";
            mode = "";
            for (int i = 0; i < tags.Count; i++)
            {
                string name = Get(tags[i], "first").AsString;
                if (!name.Equals("LightMode", StringComparison.OrdinalIgnoreCase)) continue;
                Require(found < 0, ambiguous);
                found = i;
                key = name;
                mode = Get(tags[i], "second").AsString;
            }
            Require(mode != null && (OwnedShaderSelection.IsStockColorMode(mode)
                || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)), unsupported);
            return found;
        }

        internal static void AppendTag(AssetTypeValueField field, string key, string value, string context)
        {
            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
            Require(array.TemplateField.Children.Count == 2, context + " tag array has another schema.");
            var template = array.TemplateField.Children[1];
            Require(template.Children.Count == 2 && template.Children[0].Name == "first" && template.Children[1].Name == "second",
                context + " tag pair has another schema.");
            var pair = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Get(pair, "first").AsString = key;
            Get(pair, "second").AsString = value;
            array.Children.Add(pair);
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
        }

        // The private tree has not escaped yet. Borrow only the permitted source fields
        // during the byte comparison, then put every private field back before publication.
        internal static bool MatchesColorSource(AssetTypeValueField source, AssetTypeValueField projected,
            byte[] sourceBytes, bool bigEndian, bool projectsProperties = false)
        {
            var form = Get(source, "m_ParsedForm");
            var privateForm = Get(projected, "m_ParsedForm");
            var passes = Items(Items(form, "m_SubShaders")[0], "m_Passes");
            var privatePasses = Items(Items(privateForm, "m_SubShaders")[0], "m_Passes");
            if (passes.Count != privatePasses.Count) return false;
            var edits = new (AssetTypeValueField parent, int index, AssetTypeValueField field)[3 + passes.Count];
            int count = 0;
            try
            {
                Borrow(projected, source, "m_Name");
                Borrow(privateForm, form, "m_Name");
                if (projectsProperties) Borrow(privateForm, form, "m_PropInfo");
                for (int i = 0; i < passes.Count; i++)
                    Borrow(Get(privatePasses[i], "m_State"), Get(passes[i], "m_State"), "m_Tags");
                return projected.WriteToByteArray(bigEndian).AsSpan().SequenceEqual(sourceBytes);
            }
            finally
            {
                while (count > 0)
                {
                    var edit = edits[--count];
                    edit.parent.Children[edit.index] = edit.field;
                }
            }

            void Borrow(AssetTypeValueField parent, AssetTypeValueField original, string name)
            {
                var field = Get(parent, name);
                int index = parent.Children.IndexOf(field);
                edits[count++] = (parent, index, field);
                parent.Children[index] = Get(original, name);
            }
        }

        internal static bool SamePrograms(IReadOnlyList<byte[]> projected, byte[][] original)
        {
            if (projected.Count != original.Length) return false;
            for (int i = 0; i < original.Length; i++)
                if (!projected[i].AsSpan().SequenceEqual(original[i])) return false;
            return true;
        }
    }
}
