using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiNativeFreeVaryingPairProfile
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        private static readonly string[] NativeFields = { "m_VectorParams", "m_MatrixParams", "m_TextureParams", "m_BufferParams",
            "m_ConstantBuffers", "m_ConstantBufferBindings", "m_UAVParams", "m_Samplers" };
        internal sealed class Entry : OriginalSpiSelector
        {
            internal AssetTypeValueField Record, Records;
            internal bool Stereo => Global.Contains(Spi);
            internal StageConversionResult Converted;
            internal List<int> Mono = new List<int>(), Links = new List<int>();
        }

        internal static bool IsCandidate(AssetTypeValueField pass, ShaderProgramLayout storage)
        {
            var records = new[] { "progVertex", "progFragment" }.SelectMany(stage => storage.TargetRecords(pass, stage)).ToArray();
            return records.Length > 0 && records.All(r => NativeFields.All(field => Items(r, field).Count == 0));
        }

        internal static OriginalSpiSourceLayout Layout(int stage, bool stereo) => new OriginalSpiSourceLayout
        {
            Plan = new Original2021StagePlan(stage, stereo, new Original2021Buffer[0], new TextureSlot[0], new int[0], null, new StereoRowMapping[0], null),
            Buffers = new OriginalSpsSourceBuffer[0], Textures = new OriginalSpsSourceTexture[0], Samplers = new OriginalSpsSourceSampler[0],
            InstanceArrays = new OriginalInstanceSourceArray[0]
        };

        internal static List<Entry> Qualify(AssetTypeValueField pass, ShaderProgramLayout storage, UnityProgram[] programs, int entrySize)
        {
            Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == ""
                && IsCandidate(pass, storage), "Native-free varying pair requires complete ordinary empty-native records");
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(pass[stage].IsDummy || !storage.TargetRecords(pass, stage).Any(), "Native-free varying pair excludes an intervening stage");
            var names = Items(pass, "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
            string Name(long index) { RequireValid(names.TryGetValue(index, out var value), "Native-free varying source keyword index is missing"); return value; }
            Require(!names.Values.Contains(Marker), "Native-free varying source is already marked");
            string keys = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var entries = new List<Entry>();
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            foreach (var record in storage.TargetRecords(pass, stage.Item1))
            {
                int index = checked((int)Number(record, "m_BlobIndex"));
                RequireValid(index >= 0 && index < programs.Length, "Native-free varying source program index is invalid");
                var program = programs[index]; var global = Items(record, keys).Select(Number).Select(Name).ToArray();
                var local = entrySize == 8 ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(Number).Select(Name).ToArray();
                RequireValid(global.Distinct().Count() == global.Length && local.Distinct().Count() == local.Length,
                    "Native-free varying source repeats a keyword");
                RequireLimit(global.Length + local.Length < 256, "Native-free varying compatibility keyword limit");
                Require(!global.Concat(local).Any(k => k == Marker || k.Contains("INSTANCING") && k != Spi
                    || IsStereo(k) && k != Spi) && !local.Any(IsStereo),
                    "Native-free varying source has another stereo or instance contract");
                RequireValid(program.ProgramType == Number(record, "m_GpuProgramType") && program.Keywords.SequenceEqual(global)
                    && program.LocalKeywords.SequenceEqual(local), "Native-free varying source metadata/envelope differs");
                Require(program.ProgramType == (stage.Item2 == 1 ? 15 : 17) || program.ProgramType == (stage.Item2 == 1 ? 16 : 18),
                    "Native-free varying source requires matching SM4/SM5 VS/PS");
                int tier = checked((int)Number(record, "m_ShaderHardwareTier")); RequireValid(tier >= 0 && tier <= 3, "Native-free varying source tier is invalid");
                RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                    "Native-free varying complete native binding bytes cannot round-trip");
                entries.Add(new Entry { Record = record, Records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms")), Program = program,
                    Index = index, Stage = stage.Item2, Tier = tier, Global = global, Local = local });
            }
            Require(entries.Any(e => e.Stage == 1) && entries.Any(e => e.Stage == 0), "Native-free varying source lacks complete VS/PS records");
            OriginalSpiSelector.PrepareKeys(entries);
            foreach (var family in entries.GroupBy(e => e.FamilyKey))
            {
                var mono = family.Where(e => !e.Stereo).ToArray(); var spi = family.Where(e => e.Stereo).ToArray();
                Require(mono.Length > 0 && spi.Length > 0, "Native-free varying source lacks complete MONO/SPI family");
                foreach (var duplicates in new[] { mono, spi })
                    RequireValid(duplicates.Skip(1).All(e => e.Record.WriteToByteArray(false).SequenceEqual(duplicates[0].Record.WriteToByteArray(false))
                        && e.Program.Encode().SequenceEqual(duplicates[0].Program.Encode())), "Native-free varying source has conflicting duplicate selectors");
                foreach (var target in spi)
                {
                    target.Mono.AddRange(mono.Select(e => e.Index));
                    Require(OriginalSpiStaticFirstEyeProfile.SameChannelEnvelope(mono[0].Program, target.Program),
                        "Native-free varying pair changes complete source channel envelope");
                }
            }
            int pairs = 0;
            foreach (var vertex in entries.Where(e => e.Stereo && e.Stage == 1))
            foreach (var pixel in entries.Where(e => e.Stage == 0 && e.Stereo && e.LinkKey == vertex.LinkKey))
            {
                RequireLimit(++pairs <= 4096, "Native-free varying complete pair proof budget exceeded");
                var tuple = new[] { vertex, pixel };
                var mono = tuple.Select(e => entries.First(m => !m.Stereo && m.Stage == e.Stage && e.Mono.Contains(m.Index))).ToArray();
                var proof = D3D11OriginalSpiNativeFreeVaryingPair.Convert(mono.Select(e => e.Program.Dxbc).ToArray(), tuple.Select(e => e.Program.Dxbc).ToArray(),
                    mono.Select(e => Plan(e.Stage, false)).ToArray(), tuple.Select(e => Plan(e.Stage, true)).ToArray(), out var generated);
                RequireProgram(proof.RejectionKind, "Native-free varying complete source/delivery pair: " + string.Join("; ", proof.Diagnostics));
                for (int i = 0; i < 2; i++)
                {
                    Require(tuple[i].Converted == null || tuple[i].Converted.Program.SequenceEqual(generated[i].Program),
                        "Native-free varying source has incompatible complete partners"); tuple[i].Converted = generated[i];
                }
                vertex.Links.Add(pixel.Index); pixel.Links.Add(vertex.Index);
            }
            Require(entries.Where(e => e.Stereo).All(e => e.Converted != null && e.Links.Count > 0),
                "Native-free varying SPI selector lacks every complete opposite-stage partner");
            return entries;
        }

        internal static OriginalSpiNativeFreeVaryingPairData Describe(AssetTypeValueField pass, Entry source, List<Entry> entries)
            => new OriginalSpiNativeFreeVaryingPairData(Hash(pass.WriteToByteArray(false)), source.Index, Hash(source.Record.WriteToByteArray(false)),
                entries.Select(e => new OriginalSpiNativeFreeVaryingProgram(e.Index, e.Stage, e.Stereo, Hash(e.Record.WriteToByteArray(false)),
                    Hash(e.Program.Encode()), Hash(e.Program.Dxbc), e.Converted == null ? null : Hash(e.Converted.Program))));

        internal static void Verify(AssetTypeValueField originalPass, AssetTypeValueField appendedPass, ShaderProgramLayout storage,
            UnityProgram[] original, IReadOnlyList<byte[]> output, int entrySize, int outputIndex, OriginalSpiSourceData data, StageConversionReport report)
        {
            var entries = Qualify(originalPass, storage, original, entrySize);
            var matches = entries.Where(e => e.Stereo && e.Index == data.OriginalProgramIndex && e.Stage == data.Plan.Stage
                && Hash(e.Record.WriteToByteArray(false)) == data.NativeFreeVaryingPair.OriginalRecordSha256).ToArray();
            RequirePreserved(matches.Length > 0, "Native-free varying source occurrence disappeared"); var source = matches[0];
            RequirePreserved(Describe(originalPass, source, entries).Same(data.NativeFreeVaryingPair)
                && source.Mono.Distinct().OrderBy(i => i).SequenceEqual(data.PairedMonoProgramIndices)
                && source.Links.Distinct().OrderBy(i => i).SequenceEqual(data.LinkedOriginalProgramIndices)
                && data.StaticFirstEye == null && data.CameraPosition == null && data.ConstantCarrier == null && data.UniformClippedExit == null
                && data.Buffers.Count == 0 && data.Textures.Count == 0 && data.InlineSamplers.Count == 0
                && data.OriginalBufferViewReads.Count == 0 && data.PairedMonoBufferViews.Count == 0
                && data.Plan.Stereo && data.Plan.Buffers.Count == 0 && data.Plan.Textures.Count == 0 && data.Plan.Samplers.Count == 0
                && !data.Plan.StereoBuffer.HasValue && !data.Plan.BaseBuffer.HasValue && data.Plan.StereoBanks.Count == 0
                && !data.Plan.StructuredBufferRegister.HasValue && !data.RuntimeAdmissionAllowed,
                "Native-free varying source descriptor or complete cohort differs from independent replay");
            var marker = Items(appendedPass, "m_NameIndices").Where(n => Text(n, "first") == Marker).ToArray();
            RequirePreserved(marker.Length == 1, "Native-free varying derivative lacks its unique compatibility marker");
            var record = AppendRecord(source.Record, entrySize, Number(marker[0], "second"), outputIndex);
            var actual = Items(Field(appendedPass, source.Stage == 1 ? "progVertex" : "progFragment"), "m_SubPrograms")
                .Where(r => Number(r, "m_BlobIndex") == outputIndex).ToArray();
            var envelope = source.Program.Clone(); envelope.Dxbc = source.Converted.Program; envelope.Keywords = envelope.Keywords.Concat(new[] { Marker }).ToArray();
            RequirePreserved(actual.Length == 1 && actual[0].WriteToByteArray(false).SequenceEqual(record.WriteToByteArray(false))
                && output[outputIndex].SequenceEqual(envelope.Encode()) && report.OriginalProgramIndex == source.Index
                && report.OriginalProgramSha256 == Hash(source.Program.Dxbc) && report.OutputProgramSha256 == Hash(source.Converted.Program),
                "Native-free varying generated record/envelope/report differs from independent replay");
            var reset = appendedPass.Clone(); ReplaceArray(Array(Field(reset, "m_NameIndices")), Items(originalPass, "m_NameIndices").Select(n => n.Clone()).ToList());
            foreach (var stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                if (originalPass[stage].IsDummy) continue;
                var records = Items(Field(originalPass, stage), "m_SubPrograms");
                int additions = stage == "progVertex" ? entries.Count(e => e.Stereo && e.Stage == 1)
                    : stage == "progFragment" ? entries.Count(e => e.Stereo && e.Stage == 0) : 0;
                RequirePreserved(Items(Field(appendedPass, stage), "m_SubPrograms").Count == records.Count + additions,
                    "Native-free varying derivative changed the exact stage occurrence count");
                ReplaceArray(Array(Field(Field(reset, stage), "m_SubPrograms")), Items(Field(reset, stage), "m_SubPrograms").Take(records.Count).Select(r => r.Clone()).ToList());
            }
            RequirePreserved(reset.WriteToByteArray(false).SequenceEqual(originalPass.WriteToByteArray(false)),
                "Native-free varying derivative changed original pass state/topology/records");
        }

        internal static AssetTypeValueField AppendRecord(AssetTypeValueField source, int entrySize, long marker, int index)
        {
            var record = source.Clone(); SetNumber(Field(record, "m_BlobIndex"), index);
            if (Number(record, "m_GpuProgramType") == 15 || Number(record, "m_GpuProgramType") == 16)
                if (!record["m_ShaderRequirements"].IsDummy) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | (1L << 21));
            var indices = Array(Field(record, entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices"));
            ReplaceArray(indices, indices.Children.Concat(new[] { new AssetTypeValueField { TemplateField = indices.TemplateField.Children[1],
                Value = new AssetTypeValue(checked((ushort)marker)), Children = new List<AssetTypeValueField>() } }).ToList()); return record;
        }
        private static OriginalSpiPipelineStagePlan Plan(int stage, bool stereo) => new OriginalSpiPipelineStagePlan(stage, stereo,
            new Original2021Buffer[0], new TextureSlot[0], new int[0], null, new StereoRowMapping[0], null);
        private static bool IsStereo(string key) => key.StartsWith("STEREO_", StringComparison.Ordinal)
            || key.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || key.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);
        internal static string Hash(byte[] data) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }
    }
}
