using System;
using System.Collections.Generic;
using AssetsTools.NET;

namespace ShaderConversion
{
    internal static class ShaderFields
    {
        // Use only with transactional rules which clone before editing and
        // publish their result by replacing Children and Value on this root.
        internal static AssetTypeValueField PublicationRoot(AssetTypeValueField source)
            => new AssetTypeValueField { TemplateField = source.TemplateField, IsDummy = source.IsDummy,
                Children = source.Children, Value = source.Value };

        // The branch owns its value and child list. Any children returned unchanged
        // by copyChild must remain read-only for the lifetime of both trees.
        internal static AssetTypeValueField CopyBranch(AssetTypeValueField source,
            Func<AssetTypeValueField, AssetTypeValueField> copyChild)
        {
            var children = new List<AssetTypeValueField>(source.Children.Count);
            foreach (var child in source.Children) children.Add(copyChild(child));
            return new AssetTypeValueField { TemplateField = source.TemplateField, IsDummy = source.IsDummy,
                Children = children, Value = source.Value?.Clone() };
        }

        internal static bool SameProgramField(AssetTypeValueField a, AssetTypeValueField b, bool ignoreTier = false)
        {
            if (a.TemplateField != b.TemplateField || a.Children.Count != b.Children.Count) return false;
            if (a.Value?.ValueType != AssetValueType.Array && !Equals(a.Value?.AsObject, b.Value?.AsObject)) return false;
            for (int i = 0; i < a.Children.Count; ++i)
                if (!(ignoreTier && a.Children[i].FieldName == "m_ShaderHardwareTier") &&
                    !SameProgramField(a.Children[i], b.Children[i])) return false;
            return true;
        }

        internal static void Require(bool condition, string message)
        { if (!condition) throw new UnsupportedShaderException(message); }

        internal static void RequireValid(bool condition, string message)
        { if (!condition) throw new ShaderValidationException(message); }

        internal static void RequireLimit(bool condition, string message)
        { if (!condition) throw new ShaderValidationException(message, ShaderValidationFailure.ResourceLimit); }

        internal static void RequirePreserved(bool condition, string message)
        { if (!condition) throw new ShaderValidationException(message, ShaderValidationFailure.Preservation); }

        internal static void RequireProgram(ShaderConversion.Core.ProgramRejectionKind kind, string message)
        {
            if (kind == ShaderConversion.Core.ProgramRejectionKind.InvalidData) throw new ShaderValidationException(message);
            if (kind == ShaderConversion.Core.ProgramRejectionKind.ResourceLimit) throw new ShaderValidationException(message, ShaderValidationFailure.ResourceLimit);
            Require(kind == ShaderConversion.Core.ProgramRejectionKind.None, message);
        }

        internal static AssetTypeValueField Field(AssetTypeValueField parent, string name)
        {
            var field = parent[name];
            if (field.IsDummy) throw new ShaderValidationException("Missing shader field: " + name);
            return field;
        }

        internal static AssetTypeValueField Array(AssetTypeValueField field)
        {
            var array = field.TemplateField.IsArray ? field : Field(field, "Array");
            if (!array.TemplateField.IsArray || array.Value == null || array.Value.ValueType != AssetValueType.Array)
                throw new ShaderValidationException("Expected shader array: " + field.FieldName);
            return array;
        }

        internal static List<AssetTypeValueField> Items(AssetTypeValueField parent, string name) => Array(Field(parent, name)).Children;
        internal static string Text(AssetTypeValueField parent, string name)
        {
            var field = Field(parent, name);
            if (field.Value == null || field.Value.ValueType != AssetValueType.String)
                throw new ShaderValidationException("Expected shader string: " + name);
            return field.AsString;
        }

        internal static long Number(AssetTypeValueField field)
        {
            if (field.Value == null) throw new ShaderValidationException("Missing shader integer value: " + field.FieldName);
            var value = field.AsObject;
            if (!(value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint || value is long || value is ulong))
                throw new ShaderValidationException("Expected shader integer: " + field.FieldName);
            if (value is ulong unsigned && unsigned > long.MaxValue)
                throw new ShaderValidationException("Shader integer exceeds supported range: " + field.FieldName, ShaderValidationFailure.ResourceLimit);
            return Convert.ToInt64(value);
        }

        internal static long Number(AssetTypeValueField parent, string name) => Number(Field(parent, name));

        internal static void SetNumber(AssetTypeValueField field, long value)
        {
            switch (field.AsObject)
            {
                case sbyte _: field.AsSByte = checked((sbyte)value); break;
                case byte _: field.AsByte = checked((byte)value); break;
                case short _: field.AsShort = checked((short)value); break;
                case ushort _: field.AsUShort = checked((ushort)value); break;
                case int _: field.AsInt = checked((int)value); break;
                case uint _: field.AsUInt = checked((uint)value); break;
                case long _: field.AsLong = value; break;
                case ulong _: field.AsULong = checked((ulong)value); break;
                default: throw new ShaderValidationException("Expected writable shader integer: " + field.FieldName);
            }
        }

        internal static void ReplaceArray(AssetTypeValueField array, List<AssetTypeValueField> children)
        {
            array.Children = children;
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(children.Count));
        }

        internal static void SetSingleNumber(AssetTypeValueField array, long value)
        {
            RequireValid(array.Children.Count > 0, "Cannot infer integer array element schema");
            var element = array.Children[0].Clone();
            SetNumber(element, value);
            ReplaceArray(array, new List<AssetTypeValueField> { element });
        }

        internal static void AppendPair(AssetTypeValueField array, string first, object second)
        {
            Require(array.TemplateField.Children.Count == 2, "Unsupported shader map array schema");
            var template = array.TemplateField.Children[1];
            Require(template.Children.Count == 2 && template.Children[0].Name == "first" && template.Children[1].Name == "second",
                "Unsupported shader map pair schema");
            var pair = new AssetTypeValueField { TemplateField = template, Children = new List<AssetTypeValueField>() };
            pair.Children.Add(new AssetTypeValueField { TemplateField = template.Children[0], Value = new AssetTypeValue(first), Children = new List<AssetTypeValueField>() });
            pair.Children.Add(new AssetTypeValueField { TemplateField = template.Children[1], Value = second is string text ? new AssetTypeValue(text) : new AssetTypeValue((int)second), Children = new List<AssetTypeValueField>() });
            array.Children.Add(pair);
            array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
        }
    }
}
