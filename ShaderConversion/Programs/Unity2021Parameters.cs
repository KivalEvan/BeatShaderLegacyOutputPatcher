using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // 2021.2+ separates this version-prefixed payload from program data and channels.
    // Field order follows AssetRipper ShaderSubProgram.ReadParameters (2021.3 branch).
    internal sealed class Unity2021Parameters
    {
        internal sealed class Parameter
        {
            internal string Name;
            internal int Type, Rows, Columns, Matrix, ArraySize, Offset;
        }

        internal sealed class Structure
        {
            internal string Name;
            internal int Offset, ArraySize, Size;
            internal List<Parameter> Parameters;
        }

        internal sealed class Group
        {
            internal string Name;
            internal int Size;
            internal List<Parameter> Parameters;
            internal List<Structure> Structures;
        }

        internal sealed class Binding
        {
            internal string Name;
            internal int Kind, Slot, Extra, TextureFlags;
        }

        internal readonly List<Group> Groups = new List<Group>();
        internal readonly List<Binding> Bindings = new List<Binding>();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static Unity2021Parameters Parse(byte[] data)
        {
            var result = new Unity2021Parameters();
            var cursor = 0;
            int Integer()
            {
                RequireValid(cursor <= data.Length - 4, "Truncated 2021 parameter entry");
                var value = BitConverter.ToInt32(data, cursor); cursor += 4; return value;
            }
            int Count(int maximum)
            {
                var value = Integer();
                RequireValid(value >= 0 && value <= (data.Length - cursor) / 4, "Invalid 2021 parameter count");
                RequireLimit(value <= maximum, "Invalid 2021 parameter count");
                return value;
            }
            string String()
            {
                var length = Integer();
                RequireValid(length >= 0 && length <= data.Length - cursor, "Invalid 2021 parameter string length");
                string value;
                try { value = Utf8.GetString(data, cursor, length); }
                catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid 2021 parameter UTF-8"); }
                var end = cursor + length;
                var aligned = ((long)end + 3) & ~3L;
                RequireValid(aligned <= data.Length, "Truncated 2021 parameter string padding");
                cursor = (int)aligned;
                RequirePreserved(Enumerable.Range(end, cursor - end).All(i => data[i] == 0), "Noncanonical 2021 parameter string padding");
                return value;
            }
            List<Parameter> Parameters()
            {
                var count = Count(4096); var values = new List<Parameter>(count);
                for (var i = 0; i < count; i++)
                {
                    var parameter = new Parameter { Name = String(), Type = Integer(), Rows = Integer(), Columns = Integer(), Matrix = Integer(), ArraySize = Integer(), Offset = Integer() };
                    RequireValid(parameter.Name.Length > 0 && parameter.ArraySize >= 0 && parameter.Offset >= 0
                        && parameter.Rows >= 1 && parameter.Columns >= 1 && (parameter.Matrix != 0 || parameter.Rows == 1),
                        "Invalid 2021 parameter layout: " + parameter.Name);
                    Require(parameter.Type >= 0 && parameter.Type <= 4
                        && parameter.Rows <= 4 && parameter.Columns <= 4
                        && (parameter.Matrix == 0 || parameter.Matrix == 1),
                        "Unsupported 2021 parameter layout: " + parameter.Name);
                    values.Add(parameter);
                }
                RequireValid(values.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == values.Count, "Duplicate 2021 parameter name");
                return values;
            }
            Require(Integer() == 202012090, "Unsupported 2021 parameter serialization version");
            var groupCount = Count(32); RequireValid(groupCount > 0, "Missing 2021 loose parameter group");
            for (var i = 0; i < groupCount; i++)
            {
                var group = new Group { Name = String(), Size = Integer(), Parameters = Parameters(), Structures = new List<Structure>() };
                RequireValid(i == 0 ? group.Name == "" && group.Size == 0 : group.Name.Length > 0 && group.Size > 0 && group.Size % 16 == 0,
                    "Invalid 2021 parameter group: " + group.Name);
                RequireLimit(group.Size <= 65536, "Invalid 2021 parameter group: " + group.Name);
                var structureCount = Count(1024);
                for (var j = 0; j < structureCount; j++)
                {
                    var structure = new Structure { Name = String(), Offset = Integer(), ArraySize = Integer(), Size = Integer(), Parameters = Parameters() };
                    RequireValid(structure.Name.Length > 0 && structure.Offset >= 0 && structure.ArraySize >= 0 && structure.Size > 0, "Invalid 2021 structured parameter");
                    group.Structures.Add(structure);
                }
                result.Groups.Add(group);
            }
            RequireValid(result.Groups.Select(g => g.Name).Distinct(StringComparer.Ordinal).Count() == groupCount, "Duplicate 2021 parameter group");
            var bindingCount = Count(4096);
            for (var i = 0; i < bindingCount; i++)
            {
                var binding = new Binding { Name = String(), Kind = Integer(), Slot = Integer(), Extra = Integer() };
                Require(binding.Kind >= 0 && binding.Kind <= 4, "Unsupported 2021 resource binding kind");
                RequireValid(binding.Slot >= 0, "Invalid 2021 resource binding");
                if (binding.Kind == 0) binding.TextureFlags = Integer();
                result.Bindings.Add(binding);
            }
            RequireValid(cursor == data.Length, "Trailing 2021 parameter data");
            RequirePreserved(result.Encode().SequenceEqual(data), "2021 parameter entry cannot round-trip exactly");
            return result;
        }

        internal byte[] Encode()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8, true))
            {
                void String(string value)
                {
                    var bytes = Utf8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes);
                    while ((stream.Position & 3) != 0) writer.Write((byte)0);
                }
                void Parameters(List<Parameter> values)
                {
                    writer.Write(values.Count);
                    foreach (var p in values)
                    { String(p.Name); writer.Write(p.Type); writer.Write(p.Rows); writer.Write(p.Columns); writer.Write(p.Matrix); writer.Write(p.ArraySize); writer.Write(p.Offset); }
                }
                writer.Write(202012090); writer.Write(Groups.Count);
                foreach (var group in Groups)
                {
                    String(group.Name); writer.Write(group.Size); Parameters(group.Parameters); writer.Write(group.Structures.Count);
                    foreach (var structure in group.Structures)
                    { String(structure.Name); writer.Write(structure.Offset); writer.Write(structure.ArraySize); writer.Write(structure.Size); Parameters(structure.Parameters); }
                }
                writer.Write(Bindings.Count);
                foreach (var b in Bindings)
                { String(b.Name); writer.Write(b.Kind); writer.Write(b.Slot); writer.Write(b.Extra); if (b.Kind == 0) writer.Write(b.TextureFlags); }
                return stream.ToArray();
            }
        }
    }
}
