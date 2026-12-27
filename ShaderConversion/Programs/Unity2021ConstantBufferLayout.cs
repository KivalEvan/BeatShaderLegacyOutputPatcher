using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // An isolated view of the measured partial-CB composition, not a replacement
    // parameter payload. Encoding this view against unchanged common metadata
    // would duplicate shared fields and is not a verified append operation.
    internal sealed class Unity2021ConstantBufferLayout
    {
        internal IReadOnlyList<Unity2021Parameters.Group> Buffers;
        internal IReadOnlyDictionary<string, int> Slots;

        internal static Unity2021ConstantBufferLayout Read(Unity2021Parameters parameters,
            AssetTypeValueField common, IReadOnlyDictionary<long, string> names)
        {
            string Name(AssetTypeValueField field)
            {
                Require(names.TryGetValue(Number(field, "m_NameIndex"), out var value), "Missing 2021 common buffer name");
                return value;
            }
            Unity2021Parameters.Parameter Copy(Unity2021Parameters.Parameter field)
                => new Unity2021Parameters.Parameter { Name = field.Name, Type = field.Type, Rows = field.Rows,
                    Columns = field.Columns, Matrix = field.Matrix, ArraySize = field.ArraySize, Offset = field.Offset };
            Unity2021Parameters.Parameter Shared(AssetTypeValueField field, bool matrix)
            {
                var dimension = Number(field, matrix ? "m_RowCount" : "m_Dim");
                Require(matrix ? dimension == 4 : dimension >= 1 && dimension <= 4,
                    "Unsupported 2021 common buffer field dimensions");
                return new Unity2021Parameters.Parameter
                {
                    Name = Name(field), Type = checked((int)Number(field, "m_Type")), Rows = matrix ? 4 : 1,
                    Columns = matrix ? 4 : (int)dimension, Matrix = matrix ? 1 : 0,
                    ArraySize = checked((int)Number(field, "m_ArraySize")), Offset = checked((int)Number(field, "m_Index"))
                };
            }
            var sharedBuffers = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            foreach (var buffer in Items(common, "m_ConstantBuffers"))
            {
                var name = Name(buffer);
                Require(!sharedBuffers.ContainsKey(name), "Duplicate 2021 common buffer");
                sharedBuffers.Add(name, buffer);
            }
            var buffers = new List<Unity2021Parameters.Group>();
            foreach (var source in parameters.Groups.Skip(1))
            {
                Require(source.Structures.Count == 0, "Structured 2021 constant buffers require a separate conversion rule");
                var buffer = new Unity2021Parameters.Group { Name = source.Name, Size = source.Size,
                    Parameters = source.Parameters.Select(Copy).ToList(), Structures = new List<Unity2021Parameters.Structure>() };
                if (sharedBuffers.TryGetValue(source.Name, out var shared))
                {
                    Require(Field(shared, "m_IsPartialCB").AsBool && Number(shared, "m_Size") == source.Size
                        && Items(shared, "m_StructParams").Count == 0, "Unsupported 2021 common/variable buffer composition");
                    buffer.Parameters.AddRange(Items(shared, "m_VectorParams").Select(f => Shared(f, false)));
                    buffer.Parameters.AddRange(Items(shared, "m_MatrixParams").Select(f => Shared(f, true)));
                }
                RequireValid(buffer.Parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == buffer.Parameters.Count,
                    "2021 common/variable buffer fields overlap");
                var occupied = new bool[buffer.Size / 4];
                foreach (var field in buffer.Parameters)
                {
                    Require(field.Type >= 0 && field.Type <= 4 && field.ArraySize >= 0 && field.Offset >= 0
                        && field.Offset % 4 == 0 && (field.Matrix == 0 || field.Rows == 4 && field.Columns == 4),
                        "Unsupported 2021 composed buffer field layout");
                    var stride = field.Matrix != 0 ? 64 : field.ArraySize != 0 ? 16 : field.Columns * 4;
                    Require(field.Offset + (long)Math.Max(1, field.ArraySize) * stride <= buffer.Size
                        && (field.Matrix != 0 || field.ArraySize != 0 ? field.Offset % 16 == 0
                            : field.Offset % 16 + stride <= 16), "2021 composed buffer field exceeds its layout");
                    // Names do not prove that common and variant fields occupy
                    // disjoint storage. Array padding is not a declared value.
                    for (var element = 0; element < Math.Max(1, field.ArraySize); element++)
                    for (var component = 0; component < (field.Matrix != 0 ? 16 : field.Columns); component++)
                    {
                        var word = (field.Offset + element * stride) / 4 + component;
                        RequireValid(!occupied[word], "Overlapping 2021 composed buffer fields: " + field.Name);
                        occupied[word] = true;
                    }
                }
                buffers.Add(buffer);
            }
            Require(sharedBuffers.Keys.All(name => buffers.Any(b => b.Name == name)), "Unmatched 2021 common buffer");
            var slots = new Dictionary<string, int>(StringComparer.Ordinal);
            void Binding(string name, long slot)
            {
                Require(slot >= 0 && slot < 15 && !slots.ContainsKey(name), "Unsupported 2021 common/variable buffer binding");
                slots.Add(name, (int)slot);
            }
            foreach (var binding in Items(common, "m_ConstantBufferBindings"))
            {
                Require(Number(binding, "m_ArraySize") == 1, "Arrayed 2021 constant-buffer binding is unsupported");
                Binding(Name(binding), Number(binding, "m_Index"));
            }
            foreach (var binding in parameters.Bindings.Where(b => b.Kind == 1))
            {
                Require(binding.Extra == 0, "Unsupported 2021 variable constant-buffer binding flags");
                Binding(binding.Name, binding.Slot);
            }
            Require(slots.Count == buffers.Count && buffers.All(b => slots.ContainsKey(b.Name))
                && slots.Values.Distinct().Count() == slots.Count, "2021 buffer/binding association mismatch");
            return new Unity2021ConstantBufferLayout { Buffers = buffers.AsReadOnly(), Slots = slots };
        }
    }
}
