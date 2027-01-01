using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed class BufferBindingEdit
    {
        internal string SourceName, TargetName;
        internal int TargetSize;
        internal Dictionary<string, int?> ParameterOffsets = new Dictionary<string, int?>(StringComparer.Ordinal);
        internal Dictionary<string, string> ParameterNames = new Dictionary<string, string>(StringComparer.Ordinal);
        internal Dictionary<string, int> ParameterArraySizes = new Dictionary<string, int>(StringComparer.Ordinal);
        internal RuntimeBufferParameter AppendedVector;
        // One combined group replaces its source, the remaining merged groups disappear.
        internal byte[] ReplacementGroup;
    }

    // Unity's two verified envelope schemas encode texture fields differently. All edits are
    // span edits after metadata agreement; unrelated binding records and padding stay byte-identical.
    internal static class UnityBindings
    {
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Dictionary<string, AssetTypeValueField> EmptyFields =
            new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);

        private sealed class BindingIndex
        {
            internal readonly Dictionary<string, AssetTypeValueField> Fields = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            internal readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);

            internal void Clear()
            {
                Fields.Clear();
                Seen.Clear();
            }
        }

        // A name resolver can re-enter inspection. Remove the cached scratch until this
        // call ends, and never retain field references or unusually large tables.
        private sealed class Scratch : IDisposable
        {
            [ThreadStatic] private static Scratch available;
            private const int MaximumRetainedEntries = 256;
            private bool oversized;

            internal readonly BindingIndex Groups = new BindingIndex();
            internal readonly BindingIndex Parameters = new BindingIndex();
            internal readonly BindingIndex Structures = new BindingIndex();
            internal readonly BindingIndex Members = new BindingIndex();
            internal readonly BindingIndex Buffers = new BindingIndex();
            internal readonly BindingIndex Textures = new BindingIndex();
            internal readonly BindingIndex Structured = new BindingIndex();
            internal readonly HashSet<long> Samplers = new HashSet<long>();

            internal static Scratch Rent()
            {
                var scratch = available ?? new Scratch();
                available = null;
                return scratch;
            }

            internal void Prepare(BindingIndex index, int count)
            {
                // Each seen name must exist in its map, except for the one loose group.
                if (count > MaximumRetainedEntries) oversized = true;
                index.Fields.Clear();
            }

            public void Dispose()
            {
                if (oversized || Samplers.Count > MaximumRetainedEntries || available != null) return;
                Groups.Clear();
                Parameters.Clear();
                Structures.Clear();
                Members.Clear();
                Buffers.Clear();
                Textures.Clear();
                Structured.Clear();
                Samplers.Clear();
                available = this;
            }
        }

        private sealed class Edit
        {
            internal int Start, End;
            internal byte[] Bytes;
            internal Edit(int start, int end, byte[] bytes) { Start = start; End = end; Bytes = bytes; }
        }

        internal static byte[] Rewrite(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            IReadOnlyList<BufferBindingEdit> bufferEdits, ISet<string> arrayTextures,
            OriginalProceduralParticleInstancingPlan proceduralParticle = null)
        {
            return Inspect(program, record, name, bufferEdits, arrayTextures, IsParticleVertex(proceduralParticle), copyOutput: true, null);
        }

        private static bool IsParticleVertex(OriginalProceduralParticleInstancingPlan particle)
        {
            Require(particle == null || particle is { ResourceRegister: 0, ElementStrideBytes: 56 },
                "Unqualified original particle buffer contract");
            return particle != null;
        }

        internal static void ValidateUnchanged(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            string message, OriginalProceduralParticleInstancingPlan proceduralParticle = null)
        {
            Inspect(program, record, name, null, null, IsParticleVertex(proceduralParticle), copyOutput: false, null,
                unchangedMessage: message);
        }

        // Older readers bind Rewrite by name and invoke the six-parameter signature.
        internal static byte[] RewriteTextureAlias(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            IReadOnlyList<BufferBindingEdit> bufferEdits, string source, string target, int slot)
            => Inspect(program, record, name, bufferEdits, null, false, copyOutput: true, (source, target, slot));

        internal static byte[] BindMainShadow(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            IReadOnlyList<BufferBindingEdit> edits, int slot)
            => Inspect(program, record, name, edits, null, false, true,
                ("_ShadowMapTexture", "_MainLightShadowmapTexture", slot), mainShadow: true);

        // Remove only the authenticated texture span. No surviving register is renumbered.
        internal static byte[] RemoveCapture(UnityProgram program, AssetTypeValueField record,
            Func<long, string> name, string resource)
            => Inspect(program, record, name, null, null, false, copyOutput: true, null, removeCapture: resource);

        internal static void Validate(UnityProgram program, AssetTypeValueField record, Func<long, string> name)
            => Inspect(program, record, name, null, null, false, copyOutput: false, null);

        // The native stage proof checks the compiled stride and the paired instance
        // index. Inspect the same buffer binding here without allocating a rewritten copy.
        internal static void ValidateParticleVertex(UnityProgram program, AssetTypeValueField record, Func<long, string> name)
            => Inspect(program, record, name, null, null, true, copyOutput: false, null);

        internal static byte[] MoveVectorToNewBuffer(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            string sourceBuffer, string sourceVector, string targetBuffer, int targetSize, int targetSlot,
            RuntimeBufferParameter targetVector)
        {
            var source = Items(record, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == sourceBuffer);
            var edit = new BufferBindingEdit { SourceName = sourceBuffer, TargetName = sourceBuffer,
                TargetSize = checked((int)Number(source, "m_Size")) };
            edit.ParameterOffsets.Add(sourceVector, null);
            return Inspect(program, record, name, new[] { edit }, null, false, true, null,
                (targetBuffer, targetSize, targetSlot, targetVector, null));
        }

        internal static byte[] AddConstantBuffer(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            IReadOnlyList<BufferBindingEdit> edits, string group, int size, int slot, byte[] encoded)
            => Inspect(program, record, name, edits, null, false, true, null, (group, size, slot, null, encoded));

        private static void WriteName(BinaryWriter writer, string name)
        {
            var bytes = StrictUtf8.GetBytes(name);
            writer.Write(bytes.Length);
            writer.Write(bytes);
            for (int padding = bytes.Length; padding % 4 != 0; padding++) writer.Write((byte)0);
        }

        private static bool IsAlignedFloat4(RuntimeBufferParameter vector, int size)
            => vector.MatrixRows == 0 && vector.ArrayCount == 0 && vector.ComponentCount == 4
                && vector.NumericType == UnityShaderNumericType.Float32 && vector.ByteOffset >= 0
                && vector.ByteOffset % 16 == 0 && vector.ByteOffset <= size - 16;

        private static void WriteFloat4(BinaryWriter writer, RuntimeBufferParameter vector)
        {
            WriteName(writer, vector.Semantic);
            writer.Write((int)vector.NumericType);
            writer.Write(1);
            writer.Write(vector.ComponentCount);
            writer.Write(0);
            writer.Write(0);
            writer.Write(vector.ByteOffset);
        }

        private static byte[] Inspect(UnityProgram program, AssetTypeValueField record, Func<long, string> name,
            IReadOnlyList<BufferBindingEdit> bufferEdits, ISet<string> arrayTextures,
            bool particleVertex, bool copyOutput,
            (string Source, string Target, int Slot)? textureAlias,
            (string Name, int ByteSize, int Slot, RuntimeBufferParameter Vector, byte[] Encoded)? addition = null,
            string removeCapture = null, bool mainShadow = false, string unchangedMessage = null)
        {
            Require(program.Version == 201609010 || program.Version == 201708220 || program.Version == 201802150 || program.Version == 201806140,
                "Unsupported Unity binding serialization version");
            using var scratch = Scratch.Rent();
            var data = program.Bindings;
            var cursor = 0;
            List<Edit> edits = null;
            int Integer()
            {
                RequireValid(cursor <= data.Length - 4, "Truncated Unity binding record");
                var value = BitConverter.ToInt32(data, cursor); cursor += 4; return value;
            }
            string String()
            {
                var length = Integer();
                RequireValid(length >= 0 && length <= data.Length - cursor, "Invalid Unity binding string length");
                string value;
                try { value = StrictUtf8.GetString(data, cursor, length); }
                catch (DecoderFallbackException) { throw new ShaderValidationException("Invalid UTF-8 in Unity binding name"); }
                var aligned = ((long)cursor + length + 3) & ~3L;
                RequireValid(aligned <= data.Length, "Truncated Unity binding name padding");
                cursor = (int)aligned;
                return value;
            }
            void AddEdit(int start, int end, byte[] bytes)
            {
                if (edits == null) edits = new List<Edit>();
                edits.Add(new Edit(start, end, bytes));
            }
            void Word(int offset, int value) => AddEdit(offset, offset + 4, BitConverter.GetBytes(value));
            void Insert(int offset, Action<BinaryWriter> write)
            {
                using (var encoded = new MemoryStream())
                using (var writer = new BinaryWriter(encoded))
                {
                    write(writer);
                    AddEdit(offset, offset, encoded.ToArray());
                }
            }
            void Rename(int start, int end, string value)
            {
                var text = Encoding.UTF8.GetBytes(value);
                var bytes = new byte[(4 + text.Length + 3) & ~3];
                Buffer.BlockCopy(BitConverter.GetBytes(text.Length), 0, bytes, 0, 4);
                Buffer.BlockCopy(text, 0, bytes, 4, text.Length);
                AddEdit(start, end, bytes);
            }
            (int Type, int Rows, int Columns, int Matrix, int ArraySize, int Offset) ReadLayout()
                => (Integer(), Integer(), Integer(), Integer(), Integer(), Integer());

            (int Type, int Rows, int Columns, int Matrix, int ArraySize, int Offset) MetadataLayout(AssetTypeValueField parameter)
            {
                bool matrix = false;
                foreach (var child in parameter.Children)
                    if (child.FieldName == "m_RowCount") { matrix = true; break; }
                return ((int)Number(parameter, "m_Type"), matrix ? (int)Number(parameter, "m_RowCount") : 1,
                    matrix ? 4 : (int)Number(parameter, "m_Dim"), matrix ? 1 : 0, (int)Number(parameter, "m_ArraySize"), (int)Number(parameter, "m_Index"));
            }
            Integer(); // opaque source map, preserved
            var channels = Integer();
            RequireValid(channels >= 0 && channels <= 32 && channels <= (data.Length - cursor) / 8, "Invalid Unity channel count");
            cursor += channels * 8;
            int groupsOffset = cursor, dropped = 0;
            var groups = Integer();
            RequireValid(groups >= 1, "Invalid Unity parameter group count");
            RequireLimit(groups <= 32, "Invalid Unity parameter group count");
            Dictionary<string, AssetTypeValueField> Named(BindingIndex index, IReadOnlyList<AssetTypeValueField> fields,
                IReadOnlyList<AssetTypeValueField> additional = null)
            {
                int count = fields.Count + (additional?.Count ?? 0);
                scratch.Prepare(index, count);
                var named = index.Fields;
                int nullNames = 0;
                for (int i = 0; i < fields.Count; i++) Add(fields[i]);
                if (additional != null)
                    for (int i = 0; i < additional.Count; i++) Add(additional[i]);
                RequireValid(named.Count + Math.Min(1, nullNames) == count, "Duplicate Unity binding metadata name");
                if (nullNames != 0) throw new ArgumentNullException("key");
                return named;

                void Add(AssetTypeValueField field)
                {
                    string key = name(Number(field, "m_NameIndex"));
                    if (key == null) nullNames++;
                    else named[key] = field;
                }
            }
            var metadataBuffers = Named(scratch.Groups, Items(record, "m_ConstantBuffers"));
            foreach (var buffer in metadataBuffers.Values) UnityConstantBufferStructures.Validate(buffer, name);
            var seenGroups = scratch.Groups.Seen;
            var seenParameters = scratch.Parameters.Seen;
            var seenStructures = scratch.Structures.Seen;
            var seenMembers = scratch.Members.Seen;
            for (var groupIndex = 0; groupIndex < groups; groupIndex++)
            {
                var start = cursor; var group = String(); var end = cursor;
                var sizeOffset = cursor; var size = Integer(); var countOffset = cursor; var count = Integer();
                RequireValid(size >= 0 && count >= 0 && seenGroups.Add(group), "Invalid or duplicate Unity parameter group");
                RequireLimit(count <= 1024, "Invalid or duplicate Unity parameter group");
                var edit = bufferEdits?.SingleOrDefault(e => e.SourceName == group);
                AssetTypeValueField metadata = null;
                if (group != "" && !metadataBuffers.TryGetValue(group, out metadata))
                    throw new ShaderValidationException("Envelope has an undeclared parameter group " + group);
                if (group == "") Require(size == 0 && count == 0, "Unsupported loose Unity parameters");
                else if (Number(metadata, "m_Size") != size)
                    throw new ShaderValidationException("Envelope constant-buffer size mismatch: " + group);
                var parameters = group == "" ? EmptyFields : Named(scratch.Parameters, Items(metadata, "m_VectorParams"), Items(metadata, "m_MatrixParams"));
                seenParameters.Clear();
                var removed = 0;
                for (var parameterIndex = 0; parameterIndex < count; parameterIndex++)
                {
                    var parameterStart = cursor; var parameterName = String(); var fieldsOffset = cursor;
                    var fields = ReadLayout();
                    if (!parameters.TryGetValue(parameterName, out var parameter) || !seenParameters.Add(parameterName))
                        throw new ShaderValidationException("Envelope parameter mismatch: " + parameterName);
                    if (!fields.Equals(MetadataLayout(parameter)))
                        throw new ShaderValidationException("Envelope parameter layout mismatch: " + parameterName);
                    if (edit != null && edit.ParameterOffsets.TryGetValue(parameterName, out var targetOffset))
                    {
                        if (targetOffset.HasValue) { if (targetOffset.Value != fields.Offset) Word(fieldsOffset + 20, targetOffset.Value); }
                        else
                        {
                            if (addition?.Vector != null)
                                Require(fields.Type == (int)UnityShaderNumericType.Float32 && fields.Rows == 1 && fields.Columns == 4
                                    && fields.Matrix == 0 && fields.ArraySize == 0 && fields.Offset >= 0 && fields.Offset % 16 == 0
                                    && fields.Offset <= size - 16, "Split Unity binding requires an aligned source Float4");
                            AddEdit(parameterStart, cursor, System.Array.Empty<byte>());
                            removed++;
                        }
                    }
                    if (edit != null && edit.ParameterNames.TryGetValue(parameterName, out var targetName) && targetName != parameterName)
                        Rename(parameterStart, fieldsOffset, targetName);
                    if (edit != null && edit.ParameterArraySizes.TryGetValue(parameterName, out var targetArraySize) && targetArraySize != fields.ArraySize)
                        Word(fieldsOffset + 16, targetArraySize);
                }
                RequireValid(seenParameters.Count == parameters.Count, "Missing Unity parameters");
                if (edit?.AppendedVector is RuntimeBufferParameter vector)
                {
                    Require(group != "" && !parameters.ContainsKey(vector.Semantic) && count < 1024
                        && IsAlignedFloat4(vector, edit.TargetSize)
                        && ShaderSerializationSchema.ConstantBufferStructures(metadata).Count == 0,
                        "Appended Unity binding must be a new aligned Float4 in a plain constant buffer");
                    Insert(cursor, writer => WriteFloat4(writer, vector));
                }
                var structures = program.Version == 201609010 ? 0 : Integer();
                RequireValid(structures >= 0, "Invalid Unity structured parameter count");
                var structureFields = metadata == null ? null : ShaderSerializationSchema.ConstantBufferStructures(metadata);
                if (structureFields != null)
                    RequireValid(structures == structureFields.Count, "Envelope structured parameter count mismatch");
                RequireLimit(structures <= 1024, "Unity structured parameter budget exceeded");
                var metadataStructures = structureFields == null ? EmptyFields : Named(scratch.Structures, structureFields);
                seenStructures.Clear();
                int totalMembers = 0;
                for (int structureIndex = 0; structureIndex < structures; structureIndex++)
                {
                    var structureName = String();
                    var offset = Integer(); var arraySize = Integer(); var stride = Integer(); var members = Integer();
                    RequireValid(metadataStructures.TryGetValue(structureName, out var structure) && seenStructures.Add(structureName),
                        "Envelope constant-buffer struct name mismatch");
                    RequireValid(offset == Number(structure, "m_Index") && arraySize == Number(structure, "m_ArraySize")
                        && stride == Number(structure, "m_StructSize") && members >= 0, "Envelope constant-buffer struct layout mismatch");
                    RequireLimit(members <= 1024 - totalMembers, "Unity structured member budget exceeded"); totalMembers += members;
                    var memberMetadata = Named(scratch.Members, Items(structure, "m_VectorMembers"), Items(structure, "m_MatrixMembers"));
                    seenMembers.Clear();
                    for (int memberIndex = 0; memberIndex < members; memberIndex++)
                    {
                        var memberName = String(); var fields = ReadLayout();
                        RequireValid(memberMetadata.TryGetValue(memberName, out var member) && seenMembers.Add(memberName),
                            "Envelope constant-buffer struct member mismatch");
                        RequireValid(fields.Equals(MetadataLayout(member)),
                            "Envelope constant-buffer struct member layout mismatch");
                    }
                    RequireValid(seenMembers.Count == memberMetadata.Count, "Missing envelope constant-buffer struct members");
                }
                RequireValid(seenStructures.Count == metadataStructures.Count, "Missing envelope constant-buffer structs");
                Require(structures == 0 || edit == null || edit.TargetSize == size && edit.ParameterOffsets.Count == 0
                    && edit.ParameterNames.Count == 0 && edit.ParameterArraySizes.Count == 0,
                    "Constant-buffer struct edits may only rename the whole unchanged group");
                if (addition?.Vector != null && edit != null)
                    Require(group != "" && structures == 0 && removed == 1 && count > 1,
                        "Split Unity binding requires one vector removed from a shared plain constant buffer");
                if (edit?.ReplacementGroup != null)
                {
                    Require(structures == 0 && edit.ParameterOffsets.Count == 0 && edit.ParameterNames.Count == 0
                        && edit.ParameterArraySizes.Count == 0 && edit.AppendedVector == null,
                        "A combined buffer cannot also be edited in place");
                    if (edit.ReplacementGroup.Length == 0) dropped++;
                    AddEdit(start, cursor, edit.ReplacementGroup);
                }
                else if (edit != null)
                {
                    if (edit.TargetName != group) Rename(start, end, edit.TargetName);
                    if (edit.TargetSize != size) Word(sizeOffset, edit.TargetSize);
                    int targetCount = count - removed + (edit.AppendedVector == null ? 0 : 1);
                    if (targetCount != count) Word(countOffset, targetCount);
                }
            }
            RequireValid(metadataBuffers.Keys.All(seenGroups.Contains), "Envelope is missing a constant-buffer parameter group");
            if (addition is { } added)
            {
                Require(groups < 32 && !string.IsNullOrEmpty(added.Name) && !metadataBuffers.ContainsKey(added.Name)
                    && added.ByteSize > 0 && added.ByteSize <= 65536 && added.ByteSize % 16 == 0,
                    "Unity binding requires a new aligned plain constant buffer");
                if (added.Encoded != null)
                {
                    Require(added.Encoded.Length > 0 && added.Vector == null, "Invalid encoded constant buffer");
                    AddEdit(cursor, cursor, added.Encoded);
                }
                else
                {
                    Require(added.Vector != null && IsAlignedFloat4(added.Vector, added.ByteSize),
                        "Split Unity binding requires one aligned Float4");
                    Insert(cursor, writer =>
                    {
                        WriteName(writer, added.Name);
                        writer.Write(added.ByteSize);
                        writer.Write(1);
                        WriteFloat4(writer, added.Vector);
                        if (program.Version != 201609010) writer.Write(0);
                    });
                }
            }
            int addedGroups = addition.HasValue ? 1 : 0;
            if (dropped != addedGroups) Word(groupsOffset, groups - dropped + addedGroups);
            int bindingCountOffset = cursor, removedBindings = 0;
            var bindingCount = Integer();
            RequireValid(bindingCount >= 0, "Invalid Unity binding count");
            RequireLimit(bindingCount <= 1024, "Invalid Unity binding count");
            var buffers = Named(scratch.Buffers, Items(record, "m_ConstantBufferBindings"));
            var textures = Named(scratch.Textures, Items(record, "m_TextureParams"));
            var structured = Named(scratch.Structured, Items(record, "m_BufferParams"));
            if (particleVertex)
                Require((program.Version == 201806140 || program.Version == 201802150 || program.Version == 201708220) && program.ProgramType == 16 && structured.Count == 1
                    && structured.TryGetValue("unity_ParticleInstanceData", out var particleBuffer)
                    && Number(particleBuffer, "m_Index") == 0, "Unqualified original particle envelope resource metadata");
            var seenBuffers = scratch.Buffers.Seen;
            var seenTextures = scratch.Textures.Seen;
            var seenSamplers = scratch.Samplers;
            bool renamedTexture = false, removedTexture = false;
            var seenStructured = scratch.Structured.Seen;
            for (var index = 0; index < bindingCount; index++)
            {
                var start = cursor; var binding = String(); var end = cursor; var kind = Integer(); var slot = Integer();
                if (kind == 1)
                {
                    if (Integer() != 0)
                        throw new UnsupportedShaderException("Unsupported Unity constant-buffer binding layout: " + binding);
                    if (!buffers.TryGetValue(binding, out var buffer) || Number(buffer, "m_Index") != slot || !seenBuffers.Add(binding))
                        throw new ShaderValidationException("Envelope constant-buffer slot mismatch: " + binding);
                    var edit = bufferEdits?.SingleOrDefault(e => e.SourceName == binding);
                    if (edit?.ReplacementGroup?.Length == 0)
                    {
                        AddEdit(start, cursor, System.Array.Empty<byte>());
                        removedBindings++;
                    }
                    else if (edit != null && edit.TargetName != binding) Rename(start, end, edit.TargetName);
                }
                else if (kind == 0)
                {
                    var fieldsOffset = cursor; var a = Integer(); var b = program.Version == 201609010 ? 0 : Integer();
                    if (!textures.TryGetValue(binding, out var texture) || Number(texture, "m_Index") != slot || !seenTextures.Add(binding))
                        throw new ShaderValidationException("Envelope texture slot mismatch: " + binding);
                    // Only edit an authenticated texture entry, never a matching byte sequence in another field.
                    if (textureAlias is { } alias && binding == alias.Source)
                    {
                        RequirePreserved(slot == alias.Slot && !string.IsNullOrEmpty(alias.Target)
                            && !textures.ContainsKey(alias.Target), "Texture alias has an incorrect slot or a name collision.");
                        Rename(start, end, alias.Target);
                        renamedTexture = true;
                    }
                    var dimension = (int)Number(texture, "m_Dim"); var sampler = (int)Number(texture, "m_SamplerIndex"); var multisampled = ShaderSerializationSchema.MultisampledTexture(texture) ? 1 : 0;
                    if (program.Version == 201609010 || program.Version == 201708220)
                    {
                        if (a != (dimension | (sampler << 8)) || b != multisampled)
                            throw new ShaderValidationException("Legacy envelope texture layout mismatch: " + binding);
                        if (arrayTextures?.Contains(binding) == true) Word(fieldsOffset, 5 | (sampler << 8));
                    }
                    else
                    {
                        if (a != sampler || b != (dimension << 1 | multisampled))
                            throw new ShaderValidationException("Envelope texture layout mismatch: " + binding);
                        if (arrayTextures?.Contains(binding) == true) Word(fieldsOffset + 4, 10);
                    }
                    if (mainShadow && textureAlias.HasValue && binding == textureAlias.Value.Source)
                    {
                        Require(dimension == 5 && sampler >= 0 && multisampled == 0, "Expected a single-sampled shadow texture array");
                        if (program.Version == 201609010 || program.Version == 201708220)
                            Word(fieldsOffset, 2 | (sampler << 8));
                        else Word(fieldsOffset + 4, 4);
                    }
                    if (removeCapture != null && binding == removeCapture)
                    {
                        Require(!removedTexture && multisampled == 0, "Unverified capture binding");
                        AddEdit(start, cursor, System.Array.Empty<byte>());
                        removedTexture = true;
                    }
                }
                else if (kind == 4)
                {
                    var sampler = Integer();
                    RequireValid(binding == "" && seenSamplers.Add(slot) && Items(record, "m_Samplers").Any(s => Number(s, "bindPoint") == slot && Number(s, "sampler") == sampler), "Envelope inline sampler mismatch");
                }
                else if (kind == 2 && particleVertex)
                {
                    Require(binding == "unity_ParticleInstanceData" && slot == 0 && Integer() == 0
                        && seenStructured.Add(binding), "Unqualified original particle structured envelope binding");
                }
                else throw new UnsupportedShaderException("Unsupported Unity resource binding kind " + kind);
            }
            RequireValid(cursor == data.Length && seenBuffers.Count == buffers.Count && seenTextures.Count == textures.Count
                && seenSamplers.Count == Items(record, "m_Samplers").Count && seenStructured.Count == structured.Count, "Trailing or missing Unity binding records");
            RequirePreserved(!textureAlias.HasValue || renamedTexture, "Missing source texture binding for the requested alias.");
            RequirePreserved(dropped == removedBindings, "Merged buffer group and binding counts differ");
            if (addition is { } bindingToAdd)
            {
                Require(bindingCount < 1024 && bindingToAdd.Slot >= 0 && bindingToAdd.Slot < D3D11CurrentUrpForwardAdapter.BindableConstantBufferCount
                    && buffers.Values.All(buffer => Number(buffer, "m_Index") != bindingToAdd.Slot),
                    "New Unity binding requires an unowned constant-buffer slot");
                Insert(cursor, writer =>
                {
                    WriteName(writer, bindingToAdd.Name);
                    writer.Write(1);
                    writer.Write(bindingToAdd.Slot);
                    writer.Write(0);
                });
            }
            if (removeCapture != null)
            {
                Require(removedTexture, "Missing capture texture in Unity program");
                ++removedBindings;
            }
            if (removedBindings != addedGroups) Word(bindingCountOffset, bindingCount - removedBindings + addedGroups);
            if (unchangedMessage != null) RequirePreserved(edits == null, unchangedMessage);
            if (!copyOutput) return null;
            if (edits == null) return (byte[])data.Clone();
            return ApplyEdits(data, edits);
        }

        private static byte[] ApplyEdits(byte[] data, List<Edit> edits)
        {
            // Stable order matters for multiple insertions at the same offset.
            var ordered = edits.OrderBy(edit => edit.Start).ToArray();
            int copied = 0;
            long size = data.Length;
            foreach (var edit in ordered)
            {
                RequirePreserved(edit.Start >= copied && edit.End >= edit.Start && edit.End <= data.Length,
                    "Overlapping Unity binding edits");
                size += edit.Bytes.Length - (edit.End - edit.Start);
                copied = edit.End;
            }
            var output = new byte[checked((int)size)];
            copied = 0;
            int written = 0;
            foreach (var edit in ordered)
            {
                int unchanged = edit.Start - copied;
                Buffer.BlockCopy(data, copied, output, written, unchanged);
                written += unchanged;
                Buffer.BlockCopy(edit.Bytes, 0, output, written, edit.Bytes.Length);
                written += edit.Bytes.Length;
                copied = edit.End;
            }
            Buffer.BlockCopy(data, copied, output, written, data.Length - copied);
            return output;
        }
    }
}
