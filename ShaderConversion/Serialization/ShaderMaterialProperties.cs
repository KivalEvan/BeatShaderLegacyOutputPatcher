using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class ShaderMaterialProperties
    {
        private const uint HideInInspector = 1u << 0;

        internal static Dictionary<string, AssetTypeValueField> Read(IEnumerable<AssetTypeValueField> records, string version)
        {
            var properties = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            foreach (var property in records)
            {
                string name = Text(property, "m_Name");
                if (!properties.TryGetValue(name, out var existing))
                {
                    properties.Add(name, property);
                    continue;
                }
                if (SameFullRecord(existing, property)) continue;

                RequireValid(SameRenderingFields(existing, property), "Duplicate shader material property");
                Require(SameAttributes(existing, property),
                    "Duplicate Inspector metadata requires the unchanged original-source property route");
            }
            return properties;
        }

        // Whole-source routes preserve every property occurrence and every authored attribute.
        // This lookup only verifies rendering-equivalent declarations; it does not interpret Inspector metadata.
        internal static Dictionary<string, AssetTypeValueField> ReadOriginal(IEnumerable<AssetTypeValueField> records, string version)
        {
            var properties = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            foreach (var property in records)
            {
                string name = Text(property, "m_Name");
                if (!properties.TryGetValue(name, out var existing)) properties.Add(name, property);
                else if (SameFullRecord(existing, property)) continue;
                else RequireValid(SameRenderingFields(existing, property),
                    "Duplicate shader material property has conflicting rendering fields");
            }
            return properties;
        }

        private static bool SameFullRecord(AssetTypeValueField first, AssetTypeValueField second)
            => first.WriteToByteArray().SequenceEqual(second.WriteToByteArray());

        private static bool SameRenderingFields(AssetTypeValueField first, AssetTypeValueField second)
        {
            if (first.Children.Count != second.Children.Count
                || !HasOneField(first, "m_Name") || !HasOneField(first, "m_Description")
                || !HasOneField(first, "m_Attributes") || !HasOneField(first, "m_Type")
                || !HasOneField(first, "m_Flags")) return false;

            for (int index = 0; index < first.Children.Count; index++)
            {
                var left = first.Children[index];
                var right = second.Children[index];
                if (left.FieldName != right.FieldName || left.TypeName != right.TypeName) return false;

                switch (left.FieldName)
                {
                    case "m_Name":
                        if (!IsString(left) || !IsString(right)
                            || !left.WriteToByteArray().SequenceEqual(right.WriteToByteArray())) return false;
                        break;
                    case "m_Description":
                        if (!IsString(left) || !IsString(right)) return false;
                        break;
                    case "m_Attributes":
                        if (!IsStringVector(left) || !IsStringVector(right)) return false;
                        break;
                    case "m_Type":
                        if (!IsInt32(left) || !IsInt32(right)
                            || !left.WriteToByteArray().SequenceEqual(right.WriteToByteArray())) return false;
                        break;
                    case "m_Flags":
                        if (!IsUInt32(left) || !IsUInt32(right)
                            || (left.AsUInt & ~HideInInspector) != (right.AsUInt & ~HideInInspector)) return false;
                        break;
                    default:
                        if (!SameFieldSchema(left, right)
                            || !left.WriteToByteArray().SequenceEqual(right.WriteToByteArray())) return false;
                        break;
                }
            }
            return true;
        }

        private static bool SameAttributes(AssetTypeValueField first, AssetTypeValueField second)
        {
            var left = first.Children.Single(field => field.FieldName == "m_Attributes");
            var right = second.Children.Single(field => field.FieldName == "m_Attributes");
            return left.WriteToByteArray().SequenceEqual(right.WriteToByteArray());
        }

        private static bool HasOneField(AssetTypeValueField property, string name)
            => property.Children.Count(field => field.FieldName == name) == 1;

        private static bool IsString(AssetTypeValueField field)
            => field.TypeName == "string" && field.TemplateField.Type == "string" && !field.TemplateField.IsArray
                && field.Value?.ValueType == AssetValueType.String && field.Children.Count == 0;

        private static bool IsInt32(AssetTypeValueField field)
            => field.TypeName == "int" && field.TemplateField.Type == "int" && !field.TemplateField.IsArray
                && field.Value?.ValueType == AssetValueType.Int32 && field.Children.Count == 0;

        private static bool IsUInt32(AssetTypeValueField field)
            => field.TypeName == "unsigned int" && field.TemplateField.Type == "unsigned int" && !field.TemplateField.IsArray
                && field.Value?.ValueType == AssetValueType.UInt32 && field.Children.Count == 0;

        private static bool IsStringVector(AssetTypeValueField field)
        {
            if (field.TypeName != "vector" || field.TemplateField.Type != "vector" || field.TemplateField.IsArray || field.Value != null
                || field.TemplateField.Children.Count != 1 || field.Children.Count != 1) return false;

            var array = field.Children[0];
            if (array.FieldName != "Array" || array.TypeName != "Array" || array.TemplateField.Type != "Array" || !array.TemplateField.IsArray
                || array.Value?.ValueType != AssetValueType.Array || array.TemplateField.Children.Count != 2) return false;

            var size = array.TemplateField.Children[0];
            var item = array.TemplateField.Children[1];
            if (size.Name != "size" || size.Type != "int" || size.IsArray || size.Children.Count != 0
                || item.Name != "data" || item.Type != "string" || item.IsArray) return false;

            return array.Children.All(IsStringArrayElement);
        }

        private static bool IsStringArrayElement(AssetTypeValueField field)
            => field.FieldName == "data" && IsString(field);

        private static bool SameFieldSchema(AssetTypeValueField first, AssetTypeValueField second)
        {
            if (first.FieldName != second.FieldName || first.TypeName != second.TypeName
                || !SameTemplateSchema(first.TemplateField, second.TemplateField)
                || first.Value?.ValueType != second.Value?.ValueType
                || first.Children.Count != second.Children.Count) return false;

            for (int index = 0; index < first.Children.Count; index++)
                if (!SameFieldSchema(first.Children[index], second.Children[index])) return false;
            return true;
        }

        private static bool SameTemplateSchema(AssetTypeTemplateField first, AssetTypeTemplateField second)
        {
            if (first.Name != second.Name || first.Type != second.Type || first.IsArray != second.IsArray
                || first.Children.Count != second.Children.Count) return false;

            for (int index = 0; index < first.Children.Count; index++)
                if (!SameTemplateSchema(first.Children[index], second.Children[index])) return false;
            return true;
        }
    }
}
