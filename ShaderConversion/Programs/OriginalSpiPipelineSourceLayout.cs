using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Typed byte occupancy supplies no native values, aliases or producers.
    internal sealed class OriginalSpiPipelineSourceLayout
    {
        internal OriginalSpiPipelineStagePlan Plan;
        internal IReadOnlyList<OriginalSpsSourceBuffer> Buffers;
        internal IReadOnlyList<OriginalSpsSourceTexture> Textures;
        internal IReadOnlyList<OriginalSpsSourceSampler> Samplers;
        internal IReadOnlyList<OriginalSpiPipelineArray> Arrays;
        internal OriginalSpiPipelineStructured Structured;

        internal static OriginalSpiPipelineSourceLayout Read(AssetTypeValueField record, Func<long, string> name, int stage, bool stereo, bool instanced)
            => Read(record, name, stage, stereo, instanced, false, null);

        internal static OriginalSpiPipelineSourceLayout Read(AssetTypeValueField record, Func<long, string> name, int stage, bool stereo,
            bool instanced, bool procedural, byte[] program, bool allowStockParticleViewBank = false)
        {
            Require(!(instanced && procedural), "Original pipeline selector mixes ordinary and procedural instances");
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_UAVParams" })
                Require(Items(record, field).Count == 0, "Original pipeline excludes loose or UAV parameters");
            var structured = Items(record, "m_BufferParams");
            Require(structured.Count == (stage == 1 && procedural ? 1 : 0)
                && (structured.Count == 0 || name(Number(structured[0], "m_NameIndex")) == "unity_ParticleInstanceData"
                    && Number(structured[0], "m_Index") == 0), "Original pipeline structured resource lacks its exact native particle owner");
            int strideBytes = 0;
            if (structured.Count != 0) Require(program != null && D3D11Original2021Source.TryReadStructuredBufferStride(program, 0, out strideBytes)
                && strideBytes == 56, "Original pipeline particle source requires its exact compiled readonly stride56");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count && groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Original pipeline group/binding identity mismatch");
            var buffers = new List<Original2021Buffer>(); var sources = new List<OriginalSpsSourceBuffer>(); var arrays = new List<OriginalSpiPipelineArray>();
            int? stereoBuffer = null, baseBuffer = null; var banks = new List<StereoRowMapping>();
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex"));
                var matches = bindings.Where(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(matches.Length == 1, "Original pipeline native group binding is ambiguous"); int slot = checked((int)Number(matches[0], "m_Index"));
                RequireValid(slot >= 0 && slot < 15 && buffers.All(b => b.Register != slot), "Original pipeline native register is invalid");
                foreach (var matrix in Items(group, "m_MatrixParams")) RequireValid(Number(matrix, "m_Type") == 0, "Original pipeline matrix type is invalid");
                var structures = Items(group, "m_StructParams");
                if (structures.Count != 0)
                {
                    UnityConstantBufferStructures.Validate(group, name);
                    Require(instanced && structures.Count == 1 && Items(group, "m_VectorParams").Count == 0 && Items(group, "m_MatrixParams").Count == 0,
                        "Original pipeline structure needs an authored instance selector and one complete native array");
                    var structure = structures[0]; int stride = checked((int)Number(structure, "m_StructSize"));
                    Require(Number(structure, "m_Index") == 0 && Number(structure, "m_ArraySize") == 2 && Number(group, "m_Size") == (long)stride * 2,
                        "Original pipeline structure requires its exact two-element native extent");
                    var fields = new List<OriginalInstanceArrayField>(); var members = new List<RuntimeBufferParameter>();
                    foreach (var field in Items(structure, "m_VectorMembers").Concat(Items(structure, "m_MatrixMembers")))
                    {
                        bool matrix = field.Children.Any(child => child.FieldName == "m_RowCount");
                        int width = checked((int)Number(field, matrix ? "m_RowCount" : "m_Dim")), offset = checked((int)Number(field, "m_Index"));
                        int numericType = checked((int)Number(field, "m_Type"));
                        Require((numericType == 0 || !matrix && numericType == 1) && Number(field, "m_ArraySize") == 0,
                            "Original pipeline structures require flat original Float32 matrices or Float32/Int32 vectors");
                        fields.Add(new OriginalInstanceArrayField(offset, matrix ? 4 : width, matrix ? width : 0));
                        members.Add(new RuntimeBufferParameter(name(Number(field, "m_NameIndex")), offset, matrix ? 4 : width, matrixRows: matrix ? width : 0, numericType: (UnityShaderNumericType)numericType));
                    }
                    OriginalInstanceArrayMetadata metadata;
                    try { metadata = new OriginalInstanceArrayMetadata(slot, stride, fields); }
                    catch (ArgumentException e) { throw new UnsupportedShaderException("Original pipeline typed structure: " + e.Message); }
                    // A source stage without a native base can read this storage only at statically proved rows.
                    // Keep the full two-element descriptor; zero here grants no dynamic instance address.
                    bool nativeIndex = groups.Any(g => name(Number(g, "m_NameIndex")) == "UnityDrawCallInfo");
                    buffers.Add(new Original2021Buffer(slot, metadata.ByteSize / 16, metadata.DeclaredMasks, nativeIndex ? stride / 16 : 0));
                    arrays.Add(new OriginalSpiPipelineArray(semantic, name(Number(structure, "m_NameIndex")), slot, stride, members.AsReadOnly()));
                    continue;
                }
                var raw = OriginalUnadmittedNativeBuffer.Read(group, name);
                buffers.Add(new Original2021Buffer(slot, raw.Buffer.ByteSize / 16, raw.ReadableMasks)); sources.Add(new OriginalSpsSourceBuffer(slot, raw.Buffer, false));
                if (semantic == "UnityDrawCallInfo")
                {
                    var fields = Items(group, "m_VectorParams");
                    Require((instanced || procedural) && raw.Buffer.ByteSize == 16 && fields.Count == 1 && Items(group, "m_MatrixParams").Count == 0
                        && name(Number(fields[0], "m_NameIndex")) == "unity_BaseInstanceID" && Number(fields[0], "m_Index") == 0
                        && Number(fields[0], "m_Dim") == 1 && Number(fields[0], "m_Type") == 1 && Number(fields[0], "m_ArraySize") == 0,
                        "Original pipeline base needs its exact native singleton Int32 layout"); baseBuffer = slot;
                }
                if (allowStockParticleViewBank && semantic == "UnityStereoViewBuffer")
                {
                    var matrices = Items(group, "m_MatrixParams");
                    Require(stage == 1 && stereo && !stereoBuffer.HasValue && raw.Buffer.ByteSize == 1056
                        && matrices.Count == 1 && Items(group, "m_VectorParams").Count == 0
                        && Number(matrices[0], "m_RowCount") == 4 && Number(matrices[0], "m_ArraySize") == 2
                        && name(Number(matrices[0], "m_NameIndex")) == "unity_StereoMatrixVP" && Number(matrices[0], "m_Index") == 512,
                        "The stock particle paired VP bank does not match its exact Unity layout");
                    stereoBuffer = slot;
                    banks.Add(new StereoRowMapping(32, 8, 32));
                    continue;
                }
                if (semantic != "UnityStereoGlobals") continue;
                Require(!stereoBuffer.HasValue, "The original pipeline declares more than one paired camera bank");
                Require(stereo && raw.Buffer.ByteSize == 1088, "Original pipeline paired camera group extent differs"); stereoBuffer = slot;
                foreach (var matrix in Items(group, "m_MatrixParams"))
                {
                    string field = name(Number(matrix, "m_NameIndex")); int offset = checked((int)Number(matrix, "m_Index"));
                    Require(Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_ArraySize") == 2
                        && (field == "unity_StereoMatrixP" && offset == 0 || field == "unity_StereoMatrixV" && offset == 128
                            || field == "unity_StereoMatrixInvV" && offset == 256 || field == "unity_StereoMatrixVP" && offset == 384
                            || field == "unity_StereoCameraProjection" && offset == 512 || field == "unity_StereoCameraToWorld" && offset == 896),
                        "Original pipeline paired matrix semantic/layout differs"); banks.Add(new StereoRowMapping(offset / 16, 8, offset / 16));
                }
                foreach (var vector in Items(group, "m_VectorParams"))
                {
                    Require(name(Number(vector, "m_NameIndex")) == "unity_StereoWorldSpaceCameraPos" && Number(vector, "m_Type") == 0
                        && Number(vector, "m_Dim") == 3 && Number(vector, "m_ArraySize") == 2 && Number(vector, "m_Index") == 1024,
                        "Original pipeline paired vector semantic/layout differs"); banks.Add(new StereoRowMapping(64, 2, 64));
                }
            }
            var textures = new List<TextureSlot>(); var textureSources = new List<OriginalSpsSourceTexture>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim")), slot = checked((int)Number(texture, "m_Index")), sampler = checked((int)Number(texture, "m_SamplerIndex"));
                Require(!Field(texture, "m_MultiSampled").AsBool && dimension >= 2 && dimension <= 5, "Original pipeline resource dimension/multisampling is unsupported");
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(slot) : new TextureSlot(slot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                textureSources.Add(new OriginalSpsSourceTexture(name(Number(texture, "m_NameIndex")), slot, dimension, sampler));
            }
            var samplers = Items(record, "m_Samplers").Select(s => new OriginalSpsSourceSampler(checked((int)Number(s, "bindPoint")), Number(s, "sampler"))).ToArray();
            var samplerSlots = textureSources.Select(t => t.SamplerRegister).Where(s => s >= 0).Concat(samplers.Select(s => s.Register)).Distinct();
            return new OriginalSpiPipelineSourceLayout { Plan = new OriginalSpiPipelineStagePlan(stage, stereo, buffers, textures, samplerSlots, stereoBuffer, banks, baseBuffer,
                    structured.Count == 0 ? (int?)null : 0, strideBytes),
                Buffers = sources.AsReadOnly(), Textures = textureSources.AsReadOnly(), Samplers = System.Array.AsReadOnly(samplers), Arrays = arrays.AsReadOnly(), Structured = structured.Count == 0 ? null : new OriginalSpiPipelineStructured("unity_ParticleInstanceData", 0, strideBytes) };
        }
    }
}
