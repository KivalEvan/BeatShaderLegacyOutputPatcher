using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Constructed only from this opened artifact's complete original selector domain.
        // The ordinary SPI/native-array readers never receive this separate source proof.
        private sealed class OriginalSpiCarrierProofs
        {
            private sealed class Entry
            {
                internal OriginalSpiSourceData[] Peers;
                internal byte[] Vertex;
                internal byte[][] Originals, Added;
                internal StageConversionResult Proof;
            }
            private readonly Dictionary<OriginalSpiSourceData, Entry> entries = new Dictionary<OriginalSpiSourceData, Entry>();
            internal byte[][] Programs(OriginalSpiSourceData source, bool added) => added ? entries[source].Added : entries[source].Originals;
            internal Original2021StagePlan[] Plans(OriginalSpiSourceData source) => entries[source].Peers.Select(peer => peer.Plan).ToArray();
            internal OriginalSpiSourceData[] Peers(OriginalSpiSourceData source) => (OriginalSpiSourceData[])entries[source].Peers.Clone();
            internal StageConversionResult Preserve(OriginalSpiSourceData source, byte[] code)
            {
                if (!entries.TryGetValue(source, out var entry) || entry.Proof == null) return D3D11Original2021Source.Preserve(code, source.Plan);
                Require(entry.Vertex.SequenceEqual(code), "Unobserved original-SPI carrier changed its complete vertex program.");
                return entry.Proof;
            }
            internal bool OwnsLink(OriginalSpiSourceData vertex, OriginalSpiSourceData pixel, byte[] vertexCode, byte[] pixelCode)
            {
                if (!entries.TryGetValue(vertex, out var entry) || entry.Proof == null) return false;
                int peer = Array.FindIndex(entry.Peers, source => ReferenceEquals(source, pixel));
                return peer >= 0 && entry.Vertex.SequenceEqual(vertexCode) && entry.Originals[peer].SequenceEqual(pixelCode);
            }
            internal void Add(OriginalSpiSourceData source, OriginalSpiSourceData[] peers, byte[] code, byte[][] originals, byte[][] added,
                StageConversionResult proof)
                => entries.Add(source, new Entry { Peers = peers, Vertex = code, Originals = originals, Added = added, Proof = proof });
        }

        private static OriginalSpiCarrierProofs ReadOriginalSpiCarrierProofs(AssetTypeValueField tree, AssetTypeValueField pass,
            ShaderConversionReport report, bool legacy)
        {
            var result = new OriginalSpiCarrierProofs();
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && requirements.Length != 0 && requirements.Length == report.StageConversions.Count
                && report.OutputProgramCount - report.OriginalProgramCount == requirements.Length,
                "Original-SPI carrier family requires complete source associations.");
            var sources = requirements.Select(requirement => requirement.OriginalSpiSource).ToArray();
            var programs = ReadFlatSpiCapturePrograms(tree, ReadSerializationSchema(tree).EntrySize);
            Require(programs.Length == report.OutputProgramCount && sources.All(source => source.OriginalProgramIndex >= 0
                && source.OriginalProgramIndex < report.OriginalProgramCount && source.StaticFirstEye == null),
                "Original-SPI carrier family has an absent or adapted original program.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var records = new[] { "progVertex", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount
                    && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray()).ToArray();
            var global = new HashSet<string>(records[0].SelectMany(record => Scope(record, true)), StringComparer.Ordinal);
            global.IntersectWith(records[1].SelectMany(record => Scope(record, true)));
            var local = new HashSet<string>(records[0].SelectMany(record => Scope(record, false)), StringComparer.Ordinal);
            local.IntersectWith(records[1].SelectMany(record => Scope(record, false)));
            string[] Scope(AssetTypeValueField record, bool globals)
                => !globals && legacy ? Array.Empty<string>() : Items(record, globals
                    ? legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices" : "m_LocalKeywordIndices")
                    .Select(index => names[(long)index.AsInt]).ToArray();
            bool SameSelectors(AssetTypeValueField first, AssetTypeValueField second)
                => Scope(first, true).Where(global.Contains).OrderBy(key => key, StringComparer.Ordinal)
                        .SequenceEqual(Scope(second, true).Where(global.Contains).OrderBy(key => key, StringComparer.Ordinal))
                    && Scope(first, false).Where(local.Contains).OrderBy(key => key, StringComparer.Ordinal)
                        .SequenceEqual(Scope(second, false).Where(local.Contains).OrderBy(key => key, StringComparer.Ordinal));
            foreach (var source in sources)
            {
                Require(source.Plan.Stage == 0 || source.Plan.Stage == 1, "Original-SPI carrier family requires vertex/fragment source stages.");
                var originals = records[source.Plan.Stage == 1 ? 0 : 1].Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                Require(originals.Length != 0 && originals.All(record => record.WriteToByteArray(false).SequenceEqual(originals[0].WriteToByteArray(false))),
                    "Original-SPI carrier has no unique complete original selector record.");
                var original = originals[0]; int type = Number(original, "m_GpuProgramType");
                int oppositeType = source.Plan.Stage == 1 ? type == 15 ? 17 : 18 : type == 17 ? 15 : 16;
                var compatible = records[source.Plan.Stage == 1 ? 1 : 0].Where(record => Number(record, "m_GpuProgramType") == oppositeType
                    && Number(record, "m_ShaderHardwareTier") == Number(original, "m_ShaderHardwareTier")
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON") && SameSelectors(original, record))
                    .Select(record => Number(record, "m_BlobIndex")).Distinct().OrderBy(index => index).ToArray();
                Require(compatible.Length != 0 && source.LinkedOriginalProgramIndices != null
                    && source.LinkedOriginalProgramIndices.OrderBy(index => index).SequenceEqual(compatible),
                    "Original-SPI links differ from the complete original model/tier/shared-selector companion cohort.");
                var peers = sources.Where(peer => peer.Plan.Stage != source.Plan.Stage && compatible.Contains(peer.OriginalProgramIndex)).ToArray();
                Require(new HashSet<int>(peers.Select(peer => peer.OriginalProgramIndex)).SetEquals(compatible)
                    && peers.All(peer => peer.LinkedOriginalProgramIndices != null && peer.LinkedOriginalProgramIndices.Contains(source.OriginalProgramIndex)),
                    "Original-SPI carrier requires every exact mutually linked added companion.");
                if (source.Plan.Stage != 1) continue;
                var code = FlatSpiCode(programs[source.OriginalProgramIndex]);
                var strict = D3D11Original2021Source.Preserve(code, source.Plan);
                var originalPeers = peers.Select(peer => FlatSpiCode(programs[peer.OriginalProgramIndex])).ToArray();
                var addedPeers = peers.Select(peer => FlatSpiCode(programs[report.OriginalProgramCount + Array.IndexOf(sources, peer)])).ToArray();
                var plans = peers.Select(peer => peer.Plan).ToArray();
                if (strict.Success)
                {
                    result.Add(source, peers, code, originalPeers, addedPeers, null);
                    continue;
                }
                var proof = D3D11Original2021Source.PreserveWithUnobservedCarrier(code, source.Plan, originalPeers, plans);
                Require(proof.Success && proof.Program.SequenceEqual(code), "Original-SPI complete unobserved-carrier proof failed: " + string.Join("; ", proof.Diagnostics));
                var addedCode = FlatSpiCode(programs[report.OriginalProgramCount + Array.IndexOf(sources, source)]);
                var addedProof = D3D11Original2021Source.PreserveWithUnobservedCarrier(addedCode, source.Plan, addedPeers, plans);
                Require(addedProof.Success && addedCode.SequenceEqual(code) && originalPeers.Zip(addedPeers, (first, second) => first.SequenceEqual(second)).All(equal => equal),
                    "Original-SPI added unobserved-carrier companions differ from their complete unchanged source proof.");
                result.Add(source, peers, code, originalPeers, addedPeers, proof);
            }
            return result;
        }
    }
}
