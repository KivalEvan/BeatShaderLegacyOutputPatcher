using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal static byte[][] ReadCaptureVariantPrograms(AssetTypeValueField tree, AssetsFileInstance assets)
        {
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
            return layout.TargetPrograms.ToArray();
        }

        internal static IReadOnlyDictionary<string, int> ReadCaptureVariantProperties(AssetTypeValueField tree)
            => ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));

        internal static NativeVariantEquivalence[] ReadCaptureVariantClasses(byte[] original, ShaderConversionReport report,
            string[] equivalentKeywords)
        {
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpsCapture"))
                return Array.Empty<NativeVariantEquivalence>();
            if (report.StageConversions.Any(conversion => !conversion.OriginalProgramIndex.HasValue
                || conversion.OriginalProgramSha256 == null || conversion.OutputProgramSha256 == null))
                throw new NotSupportedException("Capture classes require freshly associated original/output hashes and indices; reconvert the unchanged source.");
            var family = ReadCameraCaptureFamily(original, report);
            return WithMaterialTree(original, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                if (subs.Count != 1) return Array.Empty<NativeVariantEquivalence>();
                var passes = Items(subs[0], "m_Passes");
                var captures = ReadCameraCapturePasses(original, report).Select(contract => contract.Capture).ToArray();
                // The existing initial-capture family owns one continuation; other topologies retain their own readers.
                if (captures.Length != 1 || captures[0].SourceCapturePass != 0) return Array.Empty<NativeVariantEquivalence>();
                int camera = captures[0].SourceOrdinaryPass;
                var pass = passes[camera];
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.RetainsInstancing || !equivalentKeywords.All(cohorts.Features.Contains)) return Array.Empty<NativeVariantEquivalence>();
                if (Number(pass, "m_ProgramMask") != 6 || new[] { "progGeometry", "progHull", "progDomain" }
                    .Any(stage => Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return Array.Empty<NativeVariantEquivalence>();
                var schema = ReadSerializationSchema(tree);
                var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
                var programs = layout.TargetPrograms.ToArray();
                var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpsSource != null).ToArray();
                Require(programs.Length == report.OutputProgramCount && report.StageConversions.Count == programs.Length - report.OriginalProgramCount
                    && sources.Length == report.StageConversions.Count, "Capture classes require the complete typed original/added program association.");
                if (sources.All(requirement => requirement.OriginalSpsSource.CompatibilityOccurrence != null))
                    ValidateOriginalSourceOccurrences(tree, report, sources, legacy);
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                string[] Keys(AssetTypeValueField record) => Keywords(record, names, legacy).ToArray();
                string NormalizeRecord(AssetTypeValueField record, bool tierNeutral)
                {
                    var normalized = record.Clone(); Get(normalized, "m_BlobIndex").AsInt = 0;
                    if (tierNeutral) Get(normalized, "m_ShaderHardwareTier").AsInt = 0;
                    foreach (string name in new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var field = normalized[name]; if (field.IsDummy) continue;
                        var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                        array.Children = new List<AssetTypeValueField>(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                    }
                    return PreviewCameraCaptureArtifact.Hash(normalized.WriteToByteArray(assets.file.Header.Endianness));
                }
                Tuple<string, string> Envelope(int index, AssetTypeValueField record)
                {
                    Require(index >= 0 && index < programs.Length, "Capture class program index is outside the complete table.");
                    var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                    Require(ShaderMetadataAccess.EncodeProgram(envelope).SequenceEqual(programs[index]),
                        "Capture class complete program envelope does not roundtrip.");
                    Require(Convert.ToInt32(envelope.ProgramType) == Number(record, "m_GpuProgramType"), "Capture class envelope stage differs from its record.");
                    var code = envelope.Dxbc;
                    var validation = D3D11ProgramValidator.Validate(code);
                    Require(validation.Success, "Capture class executable is not completely understood: " + string.Join("; ", validation.Diagnostics));
                    var global = Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(value => names[value.AsInt]).ToArray();
                    var local = legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(value => names[value.AsInt]).ToArray();
                    Require(envelope.Keywords.SequenceEqual(global)
                        && envelope.LocalKeywords.SequenceEqual(local), "Capture class envelope/record selectors differ.");
                    envelope.Keywords = Array.Empty<string>();
                    envelope.LocalKeywords = Array.Empty<string>();
                    return Tuple.Create(PreviewCameraCaptureArtifact.Hash(code), PreviewCameraCaptureArtifact.Hash(
                        ShaderMetadataAccess.EncodeProgram(envelope)));
                }
                var stages = new Dictionary<string, PreviewEquivalentCameraStage[]>(StringComparer.Ordinal);
                var sourceDomains = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                HashSet<int> pairedTiers = null; int? pairedModel = null;
                var tierModes = new HashSet<bool>();
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    if (records.Any(record => Keys(record).Any(IsObjectInstancingSelector))) return Array.Empty<NativeVariantEquivalence>();
                    var added = records.Where(record => Keys(record).Contains(SupportContract.Keyword) && Keys(record).Contains("STEREO_INSTANCING_ON")).ToArray();
                    if (added.Length == 0 || added.Length > 2048 || added.Any(record => equivalentKeywords.Count(Keys(record).Contains) != 1))
                        throw new NotSupportedException("Capture candidate selector family is not complete one-label source data.");
                    sourceDomains.Add(stage, new HashSet<string>(added.SelectMany(Keys), StringComparer.Ordinal));
                    var classes = new List<PreviewEquivalentCameraStage>();
                    foreach (var group in added.GroupBy(record => string.Join(";", Keys(record).Where(key => !equivalentKeywords.Contains(key)).OrderBy(key => key, StringComparer.Ordinal)), StringComparer.Ordinal))
                    {
                        var candidates = group.OrderBy(record => Number(record, "m_BlobIndex")).ToArray();
                        var tiers = new HashSet<int>(candidates.Select(record => Number(record, "m_ShaderHardwareTier")));
                        bool tierNeutral = tiers.Count > 1;
                        tierModes.Add(tierNeutral);
                        if (tiers.Any(tier => tier < 0 || tier > 3) || candidates.Length != equivalentKeywords.Length * tiers.Count
                            || !tiers.All(tier => equivalentKeywords.All(key => candidates.Count(record =>
                                Number(record, "m_ShaderHardwareTier") == tier && Keys(record).Contains(key)) == 1)))
                            throw new NotSupportedException("Capture equivalence class is incomplete or has ambiguous selector ownership.");
                        if (pairedTiers != null && !pairedTiers.SetEquals(tiers))
                            throw new NotSupportedException("Capture equivalent native tiers lack a complete paired stage domain.");
                        pairedTiers = tiers;
                        if (tierNeutral)
                        {
                            int sm4 = stage == "progVertex" ? 15 : 17, sm5 = stage == "progVertex" ? 16 : 18;
                            var models = candidates.Select(record => Number(record, "m_GpuProgramType") == sm4 ? 4
                                : Number(record, "m_GpuProgramType") == sm5 ? 5 : 0).Distinct().ToArray();
                            if (models.Length != 1 || models[0] == 0 || pairedModel.HasValue && pairedModel != models[0])
                                throw new NotSupportedException("Capture equivalent native tiers lack a complete paired stage domain.");
                            pairedModel = models[0];
                        }
                        var originals = new List<int>(); var addedIndices = new List<int>();
                        var sourceOccurrences = new HashSet<string>(StringComparer.Ordinal);
                        string originalCode = null, originalEnvelope = null, originalMetadata = null, addedCode = null, addedEnvelope = null, addedMetadata = null;
                        bool equivalent = true;
                        foreach (var record in candidates)
                        {
                            int index = Number(record, "m_BlobIndex"), conversionIndex = index - report.OriginalProgramCount;
                            Require(conversionIndex >= 0 && conversionIndex < sources.Length && records.Count(item => Number(item, "m_BlobIndex") == index) == 1,
                                "Capture candidate added occurrence is absent or ambiguous.");
                            var requirement = sources[conversionIndex]; var source = requirement.OriginalSpsSource; var conversion = report.StageConversions[conversionIndex];
                            Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == camera && source.Stage == (stage == "progVertex" ? 1 : 0)
                                && source.StereoInstancing && conversion.Stage == (stage == "progVertex" ? "Vertex" : "Fragment") && conversion.StereoInstancing,
                                "Capture candidate differs from its typed report pass/stage/eye association.");
                            var matches = records.Where(item => Number(item, "m_BlobIndex") == source.OriginalProgramIndex
                                && !Keys(item).Contains(SupportContract.Keyword) && MatchesOriginalSourceRecord(item, record, names, legacy, source)).ToArray();
                            Require(matches.Length == 1, "Capture candidate has no unique complete original source occurrence.");
                            Require(sourceOccurrences.Add(source.OriginalProgramIndex + ":" + PreviewCameraCaptureArtifact.Hash(
                                matches[0].WriteToByteArray(assets.file.Header.Endianness))),
                                "Capture class repeats a complete original source occurrence.");
                            var before = Envelope(source.OriginalProgramIndex, matches[0]); var after = Envelope(index, record);
                            Require(conversion.OriginalProgramIndex == source.OriginalProgramIndex
                                && conversion.OriginalProgramSha256 == before.Item1 && conversion.OutputProgramSha256 == after.Item1,
                                "Capture candidate requires freshly associated exact original and output report hashes/indices.");
                            var expected = ShaderMetadataAccess.ParseProgram(programs[source.OriginalProgramIndex]);
                            var output = ShaderMetadataAccess.ParseProgram(programs[index]);
                            expected.Dxbc = output.Dxbc;
                            expected.Keywords = expected.Keywords
                                .Select(key => key == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : key).Concat(new[] { SupportContract.Keyword }).ToArray();
                            Require(ShaderMetadataAccess.EncodeProgram(expected).SequenceEqual(programs[index]),
                                "Capture added envelope changes original fields beyond its audited executable and selector rewrite.");
                            Require(Number(matches[0], "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier"),
                                "Capture candidate original/added native tier ownership differs.");
                            string beforeMetadata = NormalizeRecord(matches[0], tierNeutral), afterMetadata = NormalizeRecord(record, tierNeutral);
                            if (originalCode != null && (originalCode != before.Item1 || originalEnvelope != before.Item2 || originalMetadata != beforeMetadata
                                || addedCode != after.Item1 || addedEnvelope != after.Item2 || addedMetadata != afterMetadata))
                                equivalent = false;
                            originalCode = before.Item1; originalEnvelope = before.Item2; originalMetadata = beforeMetadata;
                            addedCode = after.Item1; addedEnvelope = after.Item2; addedMetadata = afterMetadata;
                            originals.Add(source.OriginalProgramIndex); addedIndices.Add(index);
                        }
                        // Native tiers can share one physical source blob while retaining
                        // distinct complete record owners. Their added occurrences stay unique.
                        Require(tierNeutral ? sourceOccurrences.Count == originals.Count : originals.Distinct().Count() == originals.Count,
                            "Capture class original program ownership is ambiguous.");
                        // Unequal complete classes keep their exact source route. Every
                        // candidate above remains authenticated; no partial stage is certified.
                        if (!equivalent) continue;
                        classes.Add(new PreviewEquivalentCameraStage(camera, stage, addedIndices.ToArray(), addedCode, addedEnvelope, addedMetadata,
                            candidates.Select(Keys).ToArray(), originals.ToArray(), originalCode, originalEnvelope, originalMetadata,
                            tierNeutral ? candidates.Select(record => Number(record, "m_ShaderHardwareTier")).ToArray() : null, tierNeutral));
                    }
                    stages.Add(stage, classes.ToArray());
                }
                if (tierModes.Count > 1)
                    throw new NotSupportedException("Capture equivalent native tiers cannot mix incomplete stage domains.");
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
                {
                    var material = manager.GetBaseField(assets, info);
                    return Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
                }).Select(info => info.PathId).OrderBy(id => id).ToArray();
                Require(owners.Length > 0, "Capture classes require unchanged exact stored local Material owners.");
                var proofs = new List<NativeVariantEquivalence>();
                foreach (var group in cohorts.States.GroupBy(state => string.Join("", cohorts.Features.Where(key => !equivalentKeywords.Contains(key)).Select(key => state[key] ? "1" : "0")), StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    if (group.Count() != equivalentKeywords.Length) throw new NotSupportedException("Capture selector projection loses a complete coherent source cohort.");
                    var representative = group.First(); var selected = new List<PreviewEquivalentCameraStage>();
                    bool qualified = true;
                    foreach (string stageName in new[] { "progVertex", "progFragment" })
                    {
                        var stageClasses = stages[stageName];
                        // Discriminators from unadmitted classes must still constrain
                        // selection; deriving this from receipts would erase their boundary.
                        var domain = sourceDomains[stageName];
                        var matches = stageClasses.Where(item => item.Selectors.All(keys => representative.All(state => !domain.Contains(state.Key)
                            || equivalentKeywords.Contains(state.Key) || keys.Contains(state.Key) == state.Value))).ToArray();
                        Require(matches.Length <= 1, "Capture selector projection has ambiguous complete equivalent stage classes.");
                        if (matches.Length == 0) { qualified = false; continue; }
                        selected.Add(matches[0]);
                    }
                    if (!qualified) continue;
                    // Existing reader validates every full source cohort and every retained resource, coordinate and input guard.
                    ReadCameraCapturePasses(original, report, representative);
                    var proof = new NativeVariantEquivalence { Passes = new[] { camera }, Owners = owners, Stages = selected.ToArray(), Captures = captures,
                        EquivalentKeywords = equivalentKeywords, RepresentativeStates = representative };
                    family.CopyNativeVariantPolicy(proof); proofs.Add(proof);
                }
                return proofs.ToArray();
            });
        }
    }
}
