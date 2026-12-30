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
    // Native URP exposes these values as loose uniforms. Use the actual occupied
    // rows and lanes, not a particular Unity patch or legacy buffer byte count.
    internal static class NativeCameraGlobals
    {
        private const string Globals = "$Globals";
        internal static bool IsSource(string name) => name == "UnityPerCamera" || name == "UnityPerFrame" || name == "UnityFog";

        // Keep the actual target names so a private draw can reject a property
        // block shadowing an engine input without reparsing the Shader.
        internal static void CollectInputs(AssetTypeValueField record, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, HashSet<string> buffers, HashSet<string> fields)
        {
            foreach (var group in Items(record, "m_ConstantBuffers"))
            {
                buffers.Add(name(Number(group, "m_NameIndex")));
                foreach (var vector in Items(group, "m_VectorParams")) Record(vector);
                foreach (var matrix in Items(group, "m_MatrixParams")) Record(matrix);
            }
            void Record(AssetTypeValueField parameter)
            {
                string field = name(Number(parameter, "m_NameIndex"));
                if (!properties.ContainsKey(field)) fields.Add(field);
            }
        }

        internal static int[] Readable(AssetTypeValueField buffer, Func<long, string> name, bool stereo,
            Dictionary<string, AssetTypeValueField> properties)
        {
            if (name(Number(buffer, "m_NameIndex")) == "UnityFog")
            {
                var fog = LegacyFogLayoutProfile.Readable(buffer, name, properties);
                Require(fog != null, "Unqualified native camera fog fields");
                return fog;
            }
            int[] masks = new int[checked((int)Number(buffer, "m_Size") / 16)];
            foreach (var parameter in Items(buffer, "m_VectorParams"))
            {
                var semantic = name(Number(parameter, "m_NameIndex"));
                int width;
                switch (semantic)
                {
                    case "_Time": case "_SinTime": case "_CosTime": case "unity_DeltaTime":
                    case "_ProjectionParams": case "_ScreenParams": case "_ZBufferParams": case "unity_OrthoParams":
                        width = 4;
                        break;
                    case "_WorldSpaceCameraPos" when !stereo:
                        width = 3;
                        break;
                    default: throw new UnsupportedShaderException("No native per-view vector for " + semantic);
                }
                Require(Number(parameter, "m_Dim") == width, "Camera global width is incompatible");
                Add(parameter, semantic, 1, (1 << width) - 1);
            }
            foreach (var parameter in Items(buffer, "m_MatrixParams"))
            {
                var semantic = name(Number(parameter, "m_NameIndex"));
                Require(!stereo && Number(parameter, "m_RowCount") == 4 && (semantic == "unity_MatrixVP"
                    || semantic == "unity_MatrixV" || semantic == "unity_MatrixInvV" || semantic == "glstate_matrix_projection"),
                    "Native matrix requires a verified per-view producer");
                Add(parameter, semantic, 4, 15);
            }
            return masks;

            void Add(AssetTypeValueField value, string semantic, int rows, int mask)
            {
                long offset = Number(value, "m_Index");
                Require(!properties.ContainsKey(semantic) && Number(value, "m_Type") == 0 && Number(value, "m_ArraySize") == 0
                    && offset >= 0 && offset % 16 == 0 && offset / 16 <= masks.Length - rows,
                    "Native camera field is shadowed, unaligned or outside its declared bank");
                for (int i = 0; i < rows; i++)
                {
                    int row = (int)(offset / 16) + i;
                    Require(masks[row] == 0, "Overlapping camera fields");
                    masks[row] = mask;
                }
            }
        }

        // Work on the destination clone only. UnityBindings still checks the full
        // untouched source envelope before replacing these groups in one edit.
        internal static NativeGlobalLayout Merge(AssetTypeValueField record, Func<long, string> name,
            Func<string, long> index, List<BufferBindingEdit> edits, int version)
        {
            var groups = Items(record, "m_ConstantBuffers");
            string Name(AssetTypeValueField field) => name(Number(field, "m_NameIndex"));
            bool Moves(AssetTypeValueField field) => IsSource(Name(field));
            var sources = groups.Where(Moves).ToList();
            if (sources.Count == 0) return null;

            var bindings = Items(record, "m_ConstantBufferBindings");
            var global = groups.SingleOrDefault(g => Name(g) == Globals);
            var target = global ?? sources[0];
            string oldName = Name(target);
            var binding = bindings.Single(b => Name(b) == oldName);
            int slot = checked((int)Number(binding, "m_Index"));
            var layout = new NativeGlobalLayout(slot, global == null ? 0 : checked((int)Number(global, "m_Size") / 16));
            var vectors = new List<AssetTypeValueField>();
            var matrices = new List<AssetTypeValueField>();
            var fields = new HashSet<string>(StringComparer.Ordinal);
            if (global != null)
            {
                vectors.AddRange(Items(global, "m_VectorParams"));
                matrices.AddRange(Items(global, "m_MatrixParams"));
                foreach (var field in vectors.Concat(matrices)) Require(fields.Add(Name(field)), "Ambiguous global parameter");
            }

            foreach (var group in sources)
            {
                string old = Name(group);
                var sourceBinding = bindings.Single(b => Name(b) == old);
                int[] moved = new int[checked((int)Number(group, "m_Size") / 16)];
                for (int row = 0; row < moved.Length; row++) moved[row] = -1;
                foreach (var parameter in Items(group, "m_VectorParams")) Move(parameter, 1, vectors);
                foreach (var parameter in Items(group, "m_MatrixParams")) Move(parameter, 4, matrices);
                layout.Add(checked((int)Number(sourceBinding, "m_Index")), moved);
                if (group != target)
                    edits.Add(new BufferBindingEdit { SourceName = old, ReplacementGroup = System.Array.Empty<byte>() });

                void Move(AssetTypeValueField parameter, int rows, List<AssetTypeValueField> into)
                {
                    Require(fields.Add(Name(parameter)), "Ambiguous global camera parameter");
                    int source = checked((int)Number(parameter, "m_Index") / 16);
                    SetNumber(Field(parameter, "m_Index"), layout.Rows * 16);
                    for (int i = 0; i < rows; i++) moved[source + i] = layout.Rows++;
                    into.Add(parameter);
                }
            }
            Require(layout.Rows > 0 && layout.Rows <= 4096 && fields.Count <= 1024, "Combined global buffer exceeds D3D11 or Unity bounds");
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), groups.Where(g => g == target || !Moves(g)).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), bindings.Where(b => b == binding || !Moves(b)).ToList());
            ReplaceArray(Array(Field(target, "m_VectorParams")), vectors);
            ReplaceArray(Array(Field(target, "m_MatrixParams")), matrices);
            SetNumber(Field(target, "m_Size"), layout.Rows * 16);
            SetNumber(Field(target, "m_NameIndex"), index(Globals));
            SetNumber(Field(binding, "m_NameIndex"), index(Globals));
            edits.Add(new BufferBindingEdit { SourceName = oldName, TargetName = Globals, TargetSize = layout.Rows * 16,
                ReplacementGroup = EncodeGroup(vectors, matrices, layout.Rows, version, Name) });
            return layout;
        }

        internal static byte[] EncodeGroup(List<AssetTypeValueField> vectors, List<AssetTypeValueField> matrices,
            int rows, int version, Func<AssetTypeValueField, string> name, string group = Globals)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            String(group);
            writer.Write(rows * 16);
            writer.Write(vectors.Count + matrices.Count);
            foreach (var value in vectors) Write(value, false);
            foreach (var value in matrices) Write(value, true);
            if (version != 201609010) writer.Write(0); // no structure members
            return stream.ToArray();

            void String(string value)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(value);
                writer.Write(bytes.Length);
                writer.Write(bytes);
                while (stream.Position % 4 != 0) writer.Write((byte)0);
            }
            void Write(AssetTypeValueField field, bool matrix)
            {
                String(name(field));
                writer.Write((int)Number(field, "m_Type"));
                writer.Write(matrix ? (int)Number(field, "m_RowCount") : 1);
                writer.Write(matrix ? 4 : (int)Number(field, "m_Dim"));
                writer.Write(matrix ? 1 : 0);
                writer.Write((int)Number(field, "m_ArraySize"));
                writer.Write((int)Number(field, "m_Index"));
            }
        }
    }
}
