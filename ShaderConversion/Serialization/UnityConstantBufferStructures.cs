using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Serialized constant-buffer structs, not structured GPU resources. This validates
    // known metadata ranges independently of conversion eligibility and envelope edits.
    internal static class UnityConstantBufferStructures
    {
        private const int ConstantBufferRegisterSizeBytes = 16;
        private const int ScalarWordSizeBytes = 4;
        // These are the converter's existing validation budgets, not new engine limits.
        private const int MaximumBufferSizeBytes = 65536;
        private const int MaximumStructureCount = 1024;
        private const int MaximumStructureArrayElements = 4096;
        private const int MaximumStructureStrideBytes = 65536;
        private const int MaximumStructureMemberCount = 1024;
        private const int MaximumMemberArrayElements = 4096;

        internal static void Validate(AssetTypeValueField buffer, Func<long, string> name)
        {
            var structures = ShaderSerializationSchema.ConstantBufferStructures(buffer);
            if (structures.Count == 0) return;
            var size = Number(buffer, "m_Size");
            RequireValid(size > 0 && size % ConstantBufferRegisterSizeBytes == 0, "Invalid structured constant-buffer byte size");
            RequireLimit(size <= MaximumBufferSizeBytes && structures.Count <= MaximumStructureCount, "Structured constant-buffer budget exceeded");
            var names = new HashSet<string>(StringComparer.Ordinal);
            var occupied = new bool[(int)size];
            foreach (var field in Items(buffer, "m_VectorParams").Concat(Items(buffer, "m_MatrixParams")))
            {
                RequireValid(names.Add(name(Number(field, "m_NameIndex"))), "Duplicate structured constant-buffer field name");
                Mark(field, size, occupied);
            }
            int memberCount = 0;
            foreach (var structure in structures)
            {
                RequireValid(names.Add(name(Number(structure, "m_NameIndex"))), "Duplicate structured constant-buffer field name");
                var offset = Number(structure, "m_Index"); var count = Number(structure, "m_ArraySize"); var stride = Number(structure, "m_StructSize");
                RequireValid(offset >= 0 && offset % ConstantBufferRegisterSizeBytes == 0 && count >= 0 && stride > 0 && stride % ConstantBufferRegisterSizeBytes == 0,
                    "Invalid constant-buffer struct offset, count or stride");
                RequireLimit(count <= MaximumStructureArrayElements && stride <= MaximumStructureStrideBytes, "Constant-buffer struct array exceeds its budget");
                var end = offset + Math.Max(1, count) * stride;
                RequireValid(end <= size, "Constant-buffer struct array exceeds its buffer");
                for (long at = offset; at < end; at++)
                { RequireValid(!occupied[(int)at], "Overlapping constant-buffer arrays or fields"); occupied[(int)at] = true; }
                var members = Items(structure, "m_VectorMembers").Concat(Items(structure, "m_MatrixMembers")).ToArray();
                memberCount += members.Length;
                RequireLimit(memberCount <= MaximumStructureMemberCount, "Constant-buffer struct member budget exceeded");
                RequireValid(members.Select(m => name(Number(m, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == members.Length,
                    "Duplicate constant-buffer struct member");
                var used = new bool[(int)stride];
                foreach (var member in members) Mark(member, stride, used);
            }
        }

        private static void Mark(AssetTypeValueField field, long extent, bool[] occupied)
        {
            bool matrix = field.Children.Any(c => c.FieldName == "m_RowCount");
            var offset = Number(field, "m_Index"); var count = Number(field, "m_ArraySize");
            var width = Number(field, matrix ? "m_RowCount" : "m_Dim"); var type = Number(field, "m_Type");
            RequireValid(offset >= 0 && offset % ScalarWordSizeBytes == 0 && offset < extent && count >= 0, "Invalid constant-buffer struct member range");
            RequireLimit(count <= MaximumMemberArrayElements, "Constant-buffer struct member array exceeds its budget");
            // Unknown numeric shapes remain unsupported, without guessing their width.
            Require((type == 0 || type == 1) && width >= 1 && width <= 4, "Unsupported constant-buffer struct numeric shape");
            var bytes = Math.Max(1, count) * (matrix ? width * ConstantBufferRegisterSizeBytes : count > 0 ? ConstantBufferRegisterSizeBytes : width * ScalarWordSizeBytes);
            RequireValid(offset + bytes <= extent, "Constant-buffer struct member exceeds its element");
            for (long at = offset; at < offset + bytes; at++)
            { RequireValid(!occupied[(int)at], "Overlapping constant-buffer struct members"); occupied[(int)at] = true; }
        }
    }
}
