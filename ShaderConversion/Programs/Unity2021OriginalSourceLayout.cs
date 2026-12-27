using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A read-only association of the original two separate parameter sources.
    // It never serializes a flattened layout or invents a native composition producer.
    internal sealed class Unity2021OriginalSourceLayout
    {
        internal Original2021StagePlan Plan;
        internal IReadOnlyList<Original2021SourceBuffer> Buffers;
        internal IReadOnlyList<OriginalSpsSourceTexture> Textures;
        internal bool UsesStaticInstanceArrays;

        internal static Unity2021OriginalSourceLayout Read(Unity2021Parameters parameters, AssetTypeValueField common,
            IReadOnlyDictionary<long, string> names, int stage, bool stereo)
            => ReadCore(parameters, common, names, stage, stereo, false, null);

        internal static Unity2021OriginalSourceLayout ReadWithSource(Unity2021Parameters parameters, AssetTypeValueField common,
            IReadOnlyDictionary<long, string> names, int stage, bool stereo, byte[] program,
            bool allowMaterialArrays = false)
            => ReadCore(parameters, common, names, stage, stereo, false, program, allowMaterialArrays);

        internal static Unity2021OriginalSourceLayout ReadProcedural(Unity2021Parameters parameters, AssetTypeValueField common,
            IReadOnlyDictionary<long, string> names, int stage, bool stereo, byte[] program)
            => ReadCore(parameters, common, names, stage, stereo, true, program);

        private static Unity2021OriginalSourceLayout ReadCore(Unity2021Parameters parameters, AssetTypeValueField common,
            IReadOnlyDictionary<long, string> names, int stage, bool stereo, bool procedural, byte[] program,
            bool allowMaterialArrays = false)
        {
            string Name(AssetTypeValueField field)
            { RequireValid(names.TryGetValue(Number(field, "m_NameIndex"), out var value), "Missing original 2021 source name"); return value; }
            Require(parameters.Groups[0].Parameters.Count == 0 && parameters.Groups[0].Structures.Count == 0,
                "Original 2021 source excludes loose parameters");
            foreach (string kind in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams", "m_Samplers" })
                Require(Items(common, kind).Count == 0, "Original 2021 source excludes loose/buffer/UAV/inline-sampler metadata");
            Require(parameters.Bindings.All(b => b.Kind == 1 && b.Extra == 0 || b.Kind == 0
                && b.Extra >= -1 && b.Extra < 16 && (b.TextureFlags == 4 || b.TextureFlags == 6 || b.TextureFlags == 8 || b.TextureFlags == 10)
                || procedural && stage == 1 && b.Kind == 2 && b.Extra == 1),
                "Original 2021 source requires measured variant buffer/texture bindings");
            var structured = parameters.Bindings.Where(b => b.Kind == 2).ToArray();
            Require(structured.Length == (procedural && stage == 1 ? 1 : 0)
                && structured.All(b => b.Slot >= 0 && b.Slot < 128 && b.Name.Length > 0),
                "Original 2021 procedural source requires exactly one retained structured binding");
            var shared = Items(common, "m_ConstantBuffers").ToArray();
            RequireValid(shared.Select(Name).Distinct(StringComparer.Ordinal).Count() == shared.Length, "Duplicate original 2021 common group");
            var slots = new Dictionary<string, int>(StringComparer.Ordinal);
            void Slot(string name, long slot)
            { RequireValid(slot >= 0 && slot < 15 && !slots.ContainsKey(name), "Duplicate/invalid original 2021 buffer binding"); slots.Add(name, (int)slot); }
            foreach (var b in Items(common, "m_ConstantBufferBindings"))
            { Require(Number(b, "m_ArraySize") == 1, "Arrayed original 2021 buffer binding"); Slot(Name(b), Number(b, "m_Index")); }
            foreach (var b in parameters.Bindings.Where(b => b.Kind == 1)) Slot(b.Name, b.Slot);
            RequireValid(slots.Count == parameters.Groups.Count - 1 && slots.Values.Distinct().Count() == slots.Count
                && parameters.Groups.Skip(1).All(g => slots.ContainsKey(g.Name))
                && shared.All(g => parameters.Groups.Any(p => p.Name == Name(g))), "Original 2021 composed group/binding mismatch");
            var buffers = new List<Original2021Buffer>(); var data = new List<Original2021SourceBuffer>();
            var arrays = new List<OriginalInstanceArrayMetadata>();
            int? stereoSlot = null, baseSlot = null; var banks = new List<StereoRowMapping>();
            foreach (var group in parameters.Groups.Skip(1))
            {
                var masks = new int[group.Size / 16]; var fields = new List<Original2021SourceField>();
                var fieldNames = new HashSet<string>(StringComparer.Ordinal);
                void FieldLayout(Unity2021Parameters.Parameter p, bool isCommon, int extent, Unity2021Parameters.Structure structure = null)
                {
                    Require(p.Type == 0 || p.Type == 1, "Original 2021 native field requires Float32/Int32 words");
                    RequireValid(p.Offset >= 0 && p.Offset % 4 == 0 && p.ArraySize >= 0 && p.Rows >= 1 && p.Rows <= 4 && p.Columns >= 1 && p.Columns <= 4
                        && (p.Matrix == 0 && p.Rows == 1 || p.Matrix == 1), "Invalid original 2021 native field dimensions");
                    Require(p.Matrix == 0 || p.Rows == 4 && p.Columns == 4, "Unsupported original 2021 matrix shape");
                    int stride = p.Matrix == 1 ? 64 : p.ArraySize > 0 ? 16 : p.Columns * 4;
                    RequireValid((long)p.Offset + (long)Math.Max(1, p.ArraySize) * stride <= extent
                        && (p.Matrix == 1 || p.ArraySize > 0 ? p.Offset % 16 == 0 : p.Offset % 16 + stride <= 16), "Original 2021 source field exceeds its extent");
                    RequireValid(fieldNames.Add(p.Name), "Overlapping original 2021 common/variant field names");
                    int elements = structure == null ? 1 : structure.ArraySize;
                    for (int e = 0; e < elements; e++)
                    for (int a = 0; a < Math.Max(1, p.ArraySize); a++)
                    for (int c = 0; c < (p.Matrix == 1 ? 16 : p.Columns); c++)
                    {
                        long address = (long)(structure?.Offset ?? 0) + (long)e * (structure?.Size ?? 0) + p.Offset + (long)a * stride + c * 4;
                        RequireValid(address < group.Size, "Original 2021 common field has no corresponding variant storage");
                        int row = (int)(address / 16), bit = 1 << (int)(address % 16 / 4);
                        RequireValid((masks[row] & bit) == 0, "Overlapping original 2021 source fields"); masks[row] |= bit;
                    }
                    fields.Add(new Original2021SourceField(p.Name, isCommon, p.Type, p.Rows, p.Columns, p.ArraySize, p.Offset,
                        structure?.Name, structure?.Offset ?? 0, structure?.ArraySize ?? 0, structure?.Size ?? 0));
                }
                foreach (var field in group.Parameters) FieldLayout(field, false, group.Size);
                int instanceStride = 0;
                foreach (var structure in group.Structures)
                {
                    Require(group.Structures.Count == 1 && group.Parameters.Count == 0 && structure.Offset == 0 && structure.ArraySize == 2
                        && structure.Size > 0 && structure.Size % 16 == 0 && (long)structure.Size * 2 == group.Size,
                        "Original 2021 source requires its complete two-element structure layout");
                    foreach (var p in structure.Parameters) FieldLayout(p, false, structure.Size, structure);
                    instanceStride = structure.Size / 16;
                    if (group.Name == "UnityInstancing_PerDraw0")
                        Require(structure.Name == "unity_Builtins0Array" && structure.Size == 128 && structure.Parameters.Count == 2
                            && Matrix(structure.Parameters[0], "unity_ObjectToWorldArray", 0, 0)
                            && Matrix(structure.Parameters[1], "unity_WorldToObjectArray", 64, 0), "Unqualified original 2021 object array");
                    else if (group.Name == "UnityInstancing_PerDraw2")
                        Require(SphericalHarmonicsArray(structure), "Unqualified original 2021 spherical-harmonics array");
                    else
                    {
                        const string prefix = "UnityInstancing_";
                        Require(group.Name.StartsWith(prefix, StringComparison.Ordinal) && group.Name.Length > prefix.Length &&
                            (group.Name == "UnityInstancing_Props" || allowMaterialArrays) &&
                            structure.Name == group.Name.Substring(prefix.Length) + "Array" &&
                            structure.Parameters.All(p => p.Type == 0 && p.Matrix == 0 && p.ArraySize == 0),
                            "Unqualified original 2021 property array");
                    }
                    if (stage == 0 && !parameters.Groups.Any(candidate => candidate.Name == "UnityDrawCallInfo"))
                    {
                        try
                        {
                            arrays.Add(new OriginalInstanceArrayMetadata(slots[group.Name], structure.Size,
                                structure.Parameters.Select(p => new OriginalInstanceArrayField(p.Offset, p.Columns, p.Matrix == 1 ? p.Rows : 0))));
                        }
                        catch (ArgumentException error) { throw new UnsupportedShaderException("Original player array metadata: " + error.Message); }
                    }
                }
                int commonSize = 0; var commonGroup = shared.SingleOrDefault(g => Name(g) == group.Name);
                if (commonGroup != null)
                {
                    commonSize = checked((int)Number(commonGroup, "m_Size"));
                    Require(Field(commonGroup, "m_IsPartialCB").AsBool && Items(commonGroup, "m_StructParams").Count == 0
                        && commonSize > 0 && commonSize % 16 == 0,
                        "Unqualified original 2021 common/variant extent composition");
                    foreach (bool matrix in new[] { false, true })
                    foreach (var p in Items(commonGroup, matrix ? "m_MatrixParams" : "m_VectorParams"))
                    {
                        var field = new Unity2021Parameters.Parameter { Name = Name(p), Type = checked((int)Number(p, "m_Type")),
                            Rows = matrix ? checked((int)Number(p, "m_RowCount")) : 1, Columns = matrix ? 4 : checked((int)Number(p, "m_Dim")),
                            Matrix = matrix ? 1 : 0, Offset = checked((int)Number(p, "m_Index")), ArraySize = checked((int)Number(p, "m_ArraySize")) };
                        FieldLayout(field, true, commonSize);
                    }
                }
                if (group.Name == "UnityPerFrame")
                    Require(!stereo && group.Size == 368 && group.Structures.Count == 0 && fields.Count > 0
                        && fields.All(p => SourceMatrix(p, "unity_MatrixV", 144, 0) || SourceMatrix(p, "unity_MatrixVP", 272, 0)
                            || SourceMatrix(p, "glstate_matrix_projection", 80, 0)
                            || p.BindingName == "unity_StereoEyeIndex" && p.UnityNumericType == 1 && p.Rows == 1
                                && p.Columns == 1 && p.ArrayElements == 0 && p.ByteOffset == 336),
                        "Unqualified original player MONO view-camera group");
                if (group.Name == "UnityPerCamera")
                    Require(group.Size == (stereo ? 128 : 144) && group.Structures.Count == 0
                        && fields.All(p => p.UnityNumericType == 0 && p.Rows == 1 && p.ArrayElements == 0
                            && (p.BindingName == "_Time" && p.Columns == 4 && p.ByteOffset == 0
                                || p.BindingName == "_SinTime" && p.Columns == 4 && p.ByteOffset == 16
                                || p.BindingName == "_CosTime" && p.Columns == 4 && p.ByteOffset == 32
                                || p.BindingName == "unity_DeltaTime" && p.Columns == 4 && p.ByteOffset == 48
                                || p.BindingName == "_ProjectionParams" && p.Columns == 4 && p.ByteOffset == (stereo ? 64 : 80)
                                || p.BindingName == "_ScreenParams" && p.Columns == 4 && p.ByteOffset == (stereo ? 80 : 96)
                                || p.BindingName == "_ZBufferParams" && p.Columns == 4 && p.ByteOffset == (stereo ? 96 : 112)
                                || !stereo && p.BindingName == "_WorldSpaceCameraPos" && p.Columns == 3 && p.ByteOffset == 64)),
                        "Unqualified original player composed camera field representation");
                if (group.Name == "UnityPerDraw")
                {
                    // A stage may declare only a used subset of the original native group.
                    // Full storage and every declared field remain exact; compiled reads are checked separately.
                    Require(group.Size == 176 && group.Structures.Count == 0
                        && fields.Count > 0
                        && fields.All(p => p.UnityNumericType == 0 && p.Columns == 4 && p.ArrayElements == 0
                            && (p.Rows == 4 && (p.BindingName == "unity_ObjectToWorld" && p.ByteOffset == 0
                                    || p.BindingName == "unity_WorldToObject" && p.ByteOffset == 64)
                                || p.Rows == 1 && p.BindingName == "unity_WorldTransformParams" && p.ByteOffset == 144)),
                        "Unqualified original 2021 composed static object matrix group");
                }
                if (group.Name == "UnityStereoGlobals")
                {
                    Require(stereo && group.Size == 1088 && group.Structures.Count == 0 && fields.Count > 0,
                        "Unqualified original player composed paired stereo group");
                    stereoSlot = slots[group.Name];
                    foreach (var p in fields)
                    {
                        if (SourceMatrix(p, "unity_StereoMatrixP", 0, 2)) banks.Add(new StereoRowMapping(0, 8, 0));
                        else if (SourceMatrix(p, "unity_StereoMatrixVP", 384, 2)) banks.Add(new StereoRowMapping(24, 8, 24));
                        else if (SourceMatrix(p, "unity_StereoMatrixV", 128, 2)) banks.Add(new StereoRowMapping(8, 8, 8));
                        else if (SourceMatrix(p, "unity_StereoCameraInvProjection", 640, 2)) banks.Add(new StereoRowMapping(40, 8, 40));
                        else if (SourceMatrix(p, "unity_StereoCameraToWorld", 896, 2)) banks.Add(new StereoRowMapping(56, 8, 56));
                        else
                        {
                            Require(p.BindingName == "unity_StereoWorldSpaceCameraPos" && p.UnityNumericType == 0 && p.Rows == 1
                                && p.Columns == 3 && p.ArrayElements == 2 && p.ByteOffset == 1024, "Unqualified original player paired source field");
                            banks.Add(new StereoRowMapping(64, 2, 64));
                        }
                    }
                }
                if (group.Name == "UnityDrawCallInfo")
                {
                    Require(group.Size == 16 && commonGroup == null && group.Structures.Count == 0 && group.Parameters.Count == 1
                        && group.Parameters[0].Name == "unity_BaseInstanceID" && group.Parameters[0].Type == 1 && group.Parameters[0].Matrix == 0
                        && group.Parameters[0].Rows == 1 && group.Parameters[0].Columns == 1 && group.Parameters[0].ArraySize == 0
                        && group.Parameters[0].Offset == 0, "Unqualified original 2021 native base group");
                    baseSlot = slots[group.Name];
                }
                bool originalView = program != null && instanceStride == 0 && slots[group.Name] != stereoSlot
                    && slots[group.Name] != baseSlot && group.Name != "UnityStereoGlobals";
                buffers.Add(new Original2021Buffer(slots[group.Name], group.Size / 16, masks, instanceStride, originalView));
                data.Add(new Original2021SourceBuffer(group.Name, slots[group.Name], group.Size, commonSize, fields.AsReadOnly()));
            }
            var textures = new List<TextureSlot>(); var textureData = new List<OriginalSpsSourceTexture>(); var samplers = new HashSet<int>();
            void Texture(string name, int dimension, int register, int sampler, bool multisampled)
            {
                Require(!multisampled && new[] { 2, 3, 4, 5 }.Contains(dimension), "Unqualified original 2021 texture dimension");
                RequireValid(name.Length != 0 && register >= 0 && register < 128 && sampler >= -1 && sampler < 16, "Invalid original 2021 resource slot");
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(register)
                    : new TextureSlot(register, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                textureData.Add(new OriginalSpsSourceTexture(name, register, dimension, sampler)); if (sampler >= 0) samplers.Add(sampler);
            }
            foreach (var t in Items(common, "m_TextureParams"))
                Texture(Name(t), checked((int)Number(t, "m_Dim")), checked((int)Number(t, "m_Index")),
                    checked((int)Number(t, "m_SamplerIndex")), Field(t, "m_MultiSampled").AsBool);
            // The 2021 parameter envelope stores a sampler in Extra and dimension/multisample bits in TextureFlags.
            foreach (var binding in parameters.Bindings.Where(b => b.Kind == 0))
                Texture(binding.Name, binding.TextureFlags >> 1, binding.Slot, binding.Extra, (binding.TextureFlags & 1) != 0);
            RequireValid(textures.Select(t => t.Register).Distinct().Count() == textures.Count, "Duplicate original 2021 texture slot");
            RequireValid(textureData.Select(t => t.BindingName).Distinct(StringComparer.Ordinal).Count() == textureData.Count, "Duplicate original 2021 texture name");
            bool staticArrays = stage == 0 && !baseSlot.HasValue && arrays.Count > 0;
            if (staticArrays)
            {
                Require(program != null, "Original player arrays without a local base require their complete static source proof");
                try { D3D11OriginalInstanceMetadataContract.DescribeStaticFragmentArrays(program, arrays, textures); }
                catch (ArgumentException error) { throw new UnsupportedShaderException("Original player static arrays: " + error.Message); }
                // The certificate proves literal source addresses and an unused carrier. Preserve the
                // complete two-element storage while requiring no manufactured base or dynamic index.
                buffers = buffers.Select(buffer => buffer.ElementStrideRows == 0 ? buffer
                    : new Original2021Buffer(buffer.Register, buffer.Rows, buffer.ReadableMasks)).ToList();
            }
            // A base-only draw or a literal array without an index producer does
            // not satisfy this plan. Leave the candidate intact for its original owner.
            Require(baseSlot.HasValue == (buffers.Any(b => b.ElementStrideRows != 0) || structured.Length != 0),
                "Original player instance bindings have no matching base and array");
            int structuredStride = 0;
            Require(structured.Length == 0 || program != null
                && D3D11Original2021Source.TryReadStructuredBufferStride(program, structured[0].Slot, out structuredStride),
                "Original structured binding lacks its exact compiled readonly declaration/stride");
            return new Unity2021OriginalSourceLayout { Plan = new Original2021StagePlan(stage, stereo, buffers, textures, samplers,
                stereoSlot, banks, baseSlot, structured.Length == 0 ? (int?)null : structured[0].Slot, structuredStride),
                Buffers = data.AsReadOnly(), Textures = textureData.AsReadOnly(), UsesStaticInstanceArrays = staticArrays };
        }
        private static bool SphericalHarmonicsArray(Unity2021Parameters.Structure structure)
        {
            var names = new[] { "unity_SHArArray", "unity_SHAgArray", "unity_SHAbArray", "unity_SHBrArray",
                "unity_SHBgArray", "unity_SHBbArray", "unity_SHCArray" };
            return structure.Name == "unity_Builtins2Array" && structure.Size == 112 && structure.Parameters.Count == names.Length
                && structure.Parameters.All(p => p.Type == 0 && p.Matrix == 0 && p.Rows == 1 && p.Columns == 4 && p.ArraySize == 0
                    && p.Offset == 16 * System.Array.IndexOf(names, p.Name));
        }
        private static bool SourceMatrix(Original2021SourceField p, string name, int offset, int array)
            => p.BindingName == name && p.UnityNumericType == 0 && p.Rows == 4 && p.Columns == 4 && p.ArrayElements == array && p.ByteOffset == offset;
        private static bool Matrix(Unity2021Parameters.Parameter p, string name, int offset, int array)
            => p.Name == name && p.Type == 0 && p.Matrix == 1 && p.Rows == 4 && p.Columns == 4 && p.ArraySize == array && p.Offset == offset;
    }
}
