using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Flat source records retain their complete native ABI; this reader supplies no values or aliases.
    internal sealed class OriginalSpiSourceLayout
    {
        internal Original2021StagePlan Plan;
        internal IReadOnlyList<OriginalSpsSourceBuffer> Buffers;
        internal IReadOnlyList<OriginalSpsSourceTexture> Textures;
        internal IReadOnlyList<OriginalSpsSourceSampler> Samplers;
        internal OriginalInstanceStagePlan InstanceStage;
        internal IReadOnlyList<OriginalInstanceSourceArray> InstanceArrays;

        internal OriginalSpiSourceLayout WithOriginalViews(bool enabled)
        {
            var arrays = new HashSet<int>((InstanceArrays ?? System.Array.Empty<OriginalInstanceSourceArray>()).Select(a => a.Register));
            var reserved = new HashSet<int>(Buffers.Where(b => b.Layout.SourceBufferName == "UnityDrawCallInfo"
                || b.Layout.SourceBufferName == "UnityStereoGlobals").Select(b => b.Register));
            var buffers = Plan.Buffers.Select(buffer => new Original2021Buffer(buffer.Register, buffer.Rows, buffer.ReadableMasks,
                buffer.ElementStrideRows, enabled && buffer.ElementStrideRows == 0 && buffer.Register != Plan.StereoBuffer
                    && buffer.Register != Plan.BaseBuffer && !arrays.Contains(buffer.Register) && !reserved.Contains(buffer.Register))).ToArray();
            return new OriginalSpiSourceLayout
            {
                Plan = new Original2021StagePlan(Plan.Stage, Plan.Stereo, buffers, Plan.Textures, Plan.Samplers,
                    Plan.StereoBuffer, Plan.StereoBanks, Plan.BaseBuffer, Plan.StructuredBufferRegister, Plan.StructuredBufferByteStride),
                Buffers = Buffers, Textures = Textures, Samplers = Samplers, InstanceStage = InstanceStage, InstanceArrays = InstanceArrays
            };
        }

        internal static OriginalSpiSourceLayout Read(AssetTypeValueField record, Func<long, string> name, int stage, bool stereo)
            => Read(record, name, stage, stereo, null);

        internal static OriginalSpiSourceLayout ReadInstanced(AssetTypeValueField record, Func<long, string> name, int stage, bool stereo,
            Dictionary<string, AssetTypeValueField> properties, byte[] program)
            => Read(record, name, stage, stereo, OriginalInstanceSourceProfile.ReadMetadataOrMeasured(record, stage, stereo, name, properties, program));

        internal static OriginalSpiSourceLayout ReadMultiview(AssetTypeValueField record, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, byte[] program, bool instanced)
            => Read(record, name, 1, true, instanced
                ? OriginalInstanceSourceProfile.ReadMetadataOrMeasured(record, 1, false, name, properties, program) : null);

        private static OriginalSpiSourceLayout Read(AssetTypeValueField record, Func<long, string> name, int stage, bool stereo,
            OriginalInstanceSourceProfile instances)
        {
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" })
                Require(Items(record, field).Count == 0, "Original flat SPI excludes loose, structured or UAV parameters");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count && groups.Select(g => name(Number(g, "m_NameIndex"))).Distinct(StringComparer.Ordinal).Count() == groups.Count,
                "Original flat SPI group/binding identity mismatch");
            var buffers = new List<Original2021Buffer>(); var sources = new List<OriginalSpsSourceBuffer>();
            var banks = new List<StereoRowMapping>(); int? stereoSlot = null;
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex"));
                var matches = bindings.Where(binding => name(Number(binding, "m_NameIndex")) == semantic).ToArray();
                RequireValid(matches.Length == 1, "Original flat SPI group has ambiguous native binding");
                int slot = checked((int)Number(matches[0], "m_Index"));
                RequireValid(slot >= 0 && slot < 15 && buffers.All(buffer => buffer.Register != slot), "Invalid original flat SPI buffer slot");
                foreach (var matrix in Items(group, "m_MatrixParams"))
                    RequireValid(Number(matrix, "m_Type") == 0, "Invalid original flat SPI matrix numeric type");
                var array = instances?.Arrays.SingleOrDefault(item => item.Register == slot);
                if (array != null)
                {
                    var metadata = array.Layout.Metadata;
                    Require(metadata != null, "Original flat SPI arrays require complete typed original metadata");
                    buffers.Add(new Original2021Buffer(slot, metadata.ByteSize / 16, metadata.DeclaredMasks,
                        array.Layout.UsesStaticIndices ? 0 : metadata.ElementStrideBytes / 16));
                    continue;
                }
                var raw = OriginalUnadmittedNativeBuffer.Read(group, name);
                buffers.Add(new Original2021Buffer(slot, raw.Buffer.ByteSize / 16, raw.ReadableMasks));
                sources.Add(new OriginalSpsSourceBuffer(slot, raw.Buffer, false));
                if (semantic != "UnityStereoGlobals") continue;
                Require(stereo && raw.Buffer.ByteSize == 1088, "Original flat SPI requires its complete paired stereo group");
                stereoSlot = slot;
                foreach (var matrix in Items(group, "m_MatrixParams"))
                {
                    string field = name(Number(matrix, "m_NameIndex")); int offset = checked((int)Number(matrix, "m_Index"));
                    Require(Number(matrix, "m_RowCount") == 4 && Number(matrix, "m_ArraySize") == 2
                        && (field == "unity_StereoMatrixP" && offset == 0 || field == "unity_StereoMatrixV" && offset == 128
                            || field == "unity_StereoMatrixInvV" && offset == 256
                            || field == "unity_StereoMatrixVP" && offset == 384
                            || field == "unity_StereoCameraProjection" && offset == 512
                            || field == "unity_StereoCameraInvProjection" && offset == 640
                            || field == "unity_StereoCameraToWorld" && offset == 896),
                        "Unqualified original flat SPI paired camera matrix");
                    banks.Add(new StereoRowMapping(offset / 16, 8, offset / 16));
                }
                foreach (var vector in Items(group, "m_VectorParams"))
                {
                    Require(name(Number(vector, "m_NameIndex")) == "unity_StereoWorldSpaceCameraPos"
                        && Number(vector, "m_Type") == 0 && Number(vector, "m_Dim") == 3
                        && Number(vector, "m_ArraySize") == 2 && Number(vector, "m_Index") == 1024,
                        "Unqualified original flat SPI paired camera vector");
                    banks.Add(new StereoRowMapping(64, 2, 64));
                }
            }
            Require(!stereo || stage != 1 || stereoSlot.HasValue && banks.Any(bank => bank.SourceRow == 24 && bank.RowCount == 8),
                "Original flat SPI vertex lacks its complete original paired VP bank");
            var textures = new List<TextureSlot>(); var textureSources = new List<OriginalSpsSourceTexture>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                int dimension = checked((int)Number(texture, "m_Dim")), slot = checked((int)Number(texture, "m_Index"));
                int sampler = checked((int)Number(texture, "m_SamplerIndex")); string semantic = name(Number(texture, "m_NameIndex"));
                Require(!Field(texture, "m_MultiSampled").AsBool && dimension >= 2 && dimension <= 5,
                    "Original flat SPI excludes multisampled or unknown texture views");
                RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16
                    && textureSources.All(source => source.Register != slot && source.BindingName != semantic),
                    "Ambiguous original flat SPI texture identity or slot");
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(slot)
                    : new TextureSlot(slot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                textureSources.Add(new OriginalSpsSourceTexture(semantic, slot, dimension, sampler));
            }
            var samplerSources = Items(record, "m_Samplers").Select(sampler => new OriginalSpsSourceSampler(
                checked((int)Number(sampler, "bindPoint")), Number(sampler, "sampler"))).ToArray();
            RequireValid(samplerSources.All(sampler => sampler.Register >= 0 && sampler.Register < 16)
                && samplerSources.Select(sampler => sampler.Register).Distinct().Count() == samplerSources.Length,
                "Invalid original flat SPI inline sampler slots");
            var samplers = textureSources.Select(texture => texture.SamplerRegister).Where(slot => slot >= 0)
                .Concat(samplerSources.Select(sampler => sampler.Register)).Distinct();
            return new OriginalSpiSourceLayout
            {
                Plan = new Original2021StagePlan(stage, stereo, buffers, textures, samplers, stereoSlot, banks, instances?.Plan?.BaseBufferRegister),
                Buffers = sources.AsReadOnly(), Textures = textureSources.AsReadOnly(), Samplers = System.Array.AsReadOnly(samplerSources),
                InstanceStage = instances?.Plan, InstanceArrays = instances?.Arrays.AsReadOnly()
            };
        }
    }
}
