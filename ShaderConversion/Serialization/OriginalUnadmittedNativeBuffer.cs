using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class OriginalUnadmittedNativeBuffer
    {
        internal RuntimeNativeBufferPlan Buffer { get; private set; }
        internal int[] ReadableMasks { get; private set; }

        internal static OriginalUnadmittedNativeBuffer Read(AssetTypeValueField group, Func<long, string> name)
        {
            int size = checked((int)Number(group, "m_Size"));
            RequireValid(size > 0 && size <= 65536 && size % 16 == 0,
                "Invalid retained original engine buffer size");
            Require(Items(group, "m_StructParams").Count == 0,
                "Retained original engine structures need a separate layout proof");
            var members = new List<RuntimeNativeBufferMember>();
            var masks = new int[size / 16];
            foreach (var field in Items(group, "m_VectorParams"))
            {
                int components = checked((int)Number(field, "m_Dim"));
                int type = checked((int)Number(field, "m_Type"));
                RequireValid(components >= 1 && components <= 4
                    && (type == 0 || type == 1 || type == (int)UnityShaderNumericType.Bool32),
                    "Invalid retained original engine vector layout");
                Add(field, components, 0, (UnityShaderNumericType)type);
            }
            foreach (var field in Items(group, "m_MatrixParams"))
            {
                Require(Number(field, "m_RowCount") == 4,
                    "Retained original engine matrix requires its declared four rows");
                Add(field, 4, 4, UnityShaderNumericType.Float32);
            }
            RequireValid(members.Select(m => m.Parameter.Semantic).Distinct(StringComparer.Ordinal).Count() == members.Count,
                "Duplicate retained original engine field name");
            return new OriginalUnadmittedNativeBuffer {
                Buffer = new RuntimeNativeBufferPlan(name(Number(group, "m_NameIndex")), size,
                    members.OrderBy(m => m.Parameter.ByteOffset).ToList().AsReadOnly()),
                ReadableMasks = masks
            };

            void Add(AssetTypeValueField field, int components, int matrixRows, UnityShaderNumericType type)
            {
                string semantic = name(Number(field, "m_NameIndex"));
                int offset = checked((int)Number(field, "m_Index"));
                int arrays = checked((int)Number(field, "m_ArraySize"));
                RequireValid(offset >= 0 && offset % 4 == 0 && arrays >= 0 && arrays <= 4096
                    && offset % 16 / 4 + components <= 4,
                    "Invalid retained original engine field range: " + semantic);
                Require((matrixRows == 0 && arrays == 0) || offset % 16 == 0,
                    "Retained original engine arrays/matrices need aligned source rows");
                int rows = checked(Math.Max(1, matrixRows) * Math.Max(1, arrays));
                RequireValid((long)offset + (long)(rows - 1) * 16 + components * 4 <= size,
                    "Retained original engine field exceeds its group: " + semantic);
                int mask = ((1 << components) - 1) << (offset % 16 / 4);
                for (int i = 0; i < rows; i++)
                {
                    int row = offset / 16 + i;
                    RequireValid((masks[row] & mask) == 0,
                        "Overlapping retained original engine fields: " + semantic);
                    masks[row] |= mask;
                }
                members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter(semantic, offset, components,
                    matrixRows: matrixRows, arrayCount: arrays, numericType: type), false,
                    "UNFULFILLED exact original source draw words for " + semantic
                    + ". Its declaration establishes layout only. Preserve source bits, all unread lanes/padding and original"
                    + " producer, camera/eye/draw association and lifetime; infer no native semantic, value, default or host equivalent."));
            }
        }
    }
}
