using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    // Cold proof only. The projection does not retag the pass or supply camera,
    // lighting, or depth inputs. The caller owns a private pass and program table.
    internal static class ParticleStockStereoProjection
    {
        private const string SourceBank = "UnityStereoGlobals", TargetBank = "UnityStereoViewBuffer";
        internal const int TargetRows = 66;

        internal static int Apply(AssetTypeValueField pass, IList<byte[]> programs,
            IReadOnlyList<(int Vertex, int Fragment)> pairs, CancellationToken cancellation)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long index) => names[index];
            int NameIndex(string name)
            {
                foreach (var item in names)
                    if (item.Value == name) return checked((int)item.Key);
                int key = checked((int)(names.Keys.Max() + 1));
                AppendPair(ShaderFields.Array(Field(pass, "m_NameIndices")), name, key);
                names.Add(key, name);
                return key;
            }

            var prepared = new Dictionary<(int Program, int Stage), (byte[] Dxbc, OriginalSpiPipelineStagePlan Plan)>();
            int rewritten = 0;
            foreach (var pair in pairs)
            {
                cancellation.ThrowIfCancellationRequested();
                var vs = Prepare(pair.Vertex, 1);
                var ps = Prepare(pair.Fragment, 0);
                Require(D3D11OriginalSpiPipelineSource.ValidateLink(new[] { vs.Dxbc, ps.Dxbc }, new[] { vs.Plan, ps.Plan }, out _).Success,
                    "Stock stereo relocation lost a reciprocal particle stage or physical eye route.");
            }
            Require(rewritten != 0, "Selected particle stages did not prove any stock stereo relocation.");
            return rewritten;

            (byte[] Dxbc, OriginalSpiPipelineStagePlan Plan) Prepare(int index, int stage)
            {
                if (prepared.TryGetValue((index, stage), out var cached)) return cached;
                cancellation.ThrowIfCancellationRequested();
                var records = Items(Field(pass, stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms");
                var record = records.Single(item => Number(item, "m_BlobIndex") == index);
                var program = ShaderMetadataAccess.ParseProgram(programs[index]);
                var source = OriginalSpiPipelineSourceLayout.Read(record, Name, stage, true, false, false, program.Dxbc);
                UnityBindings.Validate(program, record, Name);
                var proof = source.Plan;
                if (proof.StereoBuffer.HasValue)
                {
                    int slot = proof.StereoBuffer.Value;
                    var camera = source.Buffers.Single(item => item.Register == slot).Layout;
                    Require(camera.SourceBufferName == SourceBank && camera.ByteSize == 1088 && camera.Members.Count != 0
                        && source.Buffers.All(bank => bank.Layout.SourceBufferName != TargetBank),
                        "Stock particle stereo needs the exact original bank and an unused stock bank name.");
                    var edit = new BufferBindingEdit { SourceName = SourceBank, TargetName = TargetBank, TargetSize = TargetRows * 16 };
                    var rows = new Dictionary<int, int>();
                    var banks = new List<StereoRowMapping>();
                    var sourceMasks = proof.Buffers.Single(item => item.Register == slot).ReadableMasks;
                    var movedMasks = new int[TargetRows];
                    foreach (var member in camera.Members)
                    {
                        var field = member.Parameter;
                        bool vector = field.Semantic == "unity_StereoWorldSpaceCameraPos";
                        Require(!member.IsMaterialProperty && field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 2
                            && (vector ? field.MatrixRows == 0 && field.ComponentCount == 3 : field.MatrixRows == 4 && field.ComponentCount == 4),
                            "Stock particle stereo field does not match the typed URP layout.");
                        int target = FieldOffset(field.Semantic), current = field.ByteOffset / 16, next = target / 16, count = vector ? 2 : 8;
                        edit.ParameterOffsets.Add(field.Semantic, target);
                        banks.Add(new StereoRowMapping(next, count, next));
                        for (int row = 0; row < count; row++)
                        {
                            rows.Add(current + row, next + row);
                            movedMasks[next + row] = sourceMasks[current + row];
                        }
                    }
                    Require(proof.StereoBanks.Sum(bank => bank.RowCount) == rows.Count
                        && rows.Count == sourceMasks.Count(mask => mask != 0), "Stock particle relocation does not cover the complete typed source bank.");
                    byte[] dxbc = D3D11CurrentUrpStereoAdapter.Relocate(program.Dxbc, stage, slot, rows);
                    var moved = new OriginalSpiPipelineStagePlan(stage, true,
                        proof.Buffers.Select(bank => bank.Register == slot ? new Original2021Buffer(slot, TargetRows, movedMasks) : bank),
                        proof.Textures, proof.Samplers, slot, banks, null);
                    program.Bindings = UnityBindings.Rewrite(program, record, Name, new[] { edit }, null);
                    var group = Items(record, "m_ConstantBuffers").Single(item => Name(Number(item, "m_NameIndex")) == SourceBank);
                    var binding = Items(record, "m_ConstantBufferBindings").Single(item => Name(Number(item, "m_NameIndex")) == SourceBank);
                    int stockName = NameIndex(TargetBank);
                    SetNumber(Field(group, "m_NameIndex"), stockName);
                    SetNumber(Field(binding, "m_NameIndex"), stockName);
                    SetNumber(Field(group, "m_Size"), TargetRows * 16);
                    foreach (var field in Items(group, "m_MatrixParams").Concat(Items(group, "m_VectorParams")))
                        SetNumber(Field(field, "m_Index"), edit.ParameterOffsets[Name(Number(field, "m_NameIndex"))].Value);
                    program.Dxbc = dxbc;
                    UnityBindings.Validate(program, record, Name);
                    programs[index] = program.Encode();
                    proof = moved;
                    rewritten++;
                }
                var result = (program.Dxbc, proof);
                prepared.Add((index, stage), result);
                return result;
            }
        }

        // URP 17.3 UnityInput.hlsl, UnityStereoViewBuffer. Do not infer an
        // equivalent for the original unity_StereoCameraToWorld layout.
        internal static int FieldOffset(string semantic) => semantic switch
        {
            "unity_StereoMatrixP" => 0,
            "unity_StereoMatrixV" => 256,
            "unity_StereoMatrixInvV" => 384,
            "unity_StereoMatrixVP" => 512,
            "unity_StereoCameraProjection" => 768,
            "unity_StereoWorldSpaceCameraPos" => 1024,
            _ => throw new UnsupportedShaderException("No verified URP 17.3 stereo field for " + semantic)
        };
    }
}
