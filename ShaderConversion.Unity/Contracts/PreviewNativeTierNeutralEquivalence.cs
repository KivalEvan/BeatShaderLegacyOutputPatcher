using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // This complete one-pass union retains every native tier. The tier annotation
        // is excluded only from equality hashing, never from a source or private record.
        private static NativeVariantEquivalence ReadNativeTierNeutralEquivalence(byte[] bytes,
            ShaderConversionReport report, AssetTypeValueField tree, AssetsFileInstance assets,
            AssetsManager manager, StructuralStageOccurrenceMap structuralOccurrences)
        {
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null)
                || report.RuntimeRequirements.Any(requirement => requirement.NativeMonoCohort != null
                    || requirement.OriginalInstanceSource != null
                    || requirement.OriginalSpsSource?.RequiresOriginalSourceViewportArray == true)
                || UsesIncompatibleNativeVariantSourcePolicy(bytes, report)) return null;
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return null;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1 || Number(passes[0], "m_Type") != 0
                || Number(passes[0], "m_ProgramMask") != 6) return null;
            var pass = passes[0];
            if (new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                .Any(stage => pass.Children.Any(field => field.FieldName == stage)
                    && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return null;
            PreviewMaterialPassFamily family;
            try
            {
                if (!TryReadSinglePassMaterialFeatureFamily(bytes, report, out family)
                    || family.NativeVariantMaterialGroup != NativeMaterialGroup.None) return null;
                family = ReadNativeVariantSourceFamily(bytes, report, family);
            }
            catch (NotSupportedException) { return null; }
            if (!family.CameraPassIndices.SequenceEqual(new[] { 0 })) return null;
            bool legacy = UsesLegacyKeywordSchema(tree);
            var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
            if (cohorts.RetainsInstancing) return null;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var programs = ReadCaptureVariantPrograms(tree, assets);
            Require(report.OriginalProgramCount > 0 && programs.Length == report.OutputProgramCount
                && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                "Tier-neutral variants require their complete original/added program report.");
            var stages = new List<PreviewEquivalentCameraStage>();
            HashSet<int> pairedTiers = null;
            int? pairedModel = null;
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var all = DistinctNativeVariantOccurrences(Items(Get(pass, stage), "m_SubPrograms"), assets.file.Header.Endianness);
                if (all.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector))) return null;
                var records = all.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                if (records.Length == 0 || records.Length > 2048) return null;
                int sm4 = stage == "progVertex" ? 15 : 17, sm5 = stage == "progVertex" ? 16 : 18;
                var models = records.Select(record => Number(record, "m_GpuProgramType") == sm4 ? 4
                    : Number(record, "m_GpuProgramType") == sm5 ? 5 : 0).Distinct().ToArray();
                if (models.Length != 1 || models[0] == 0 || pairedModel.HasValue && pairedModel != models[0]) return null;
                pairedModel = models[0];
                var tiers = records.GroupBy(record => Number(record, "m_ShaderHardwareTier")).ToArray();
                var tierIds = new HashSet<int>(tiers.Select(tier => tier.Key));
                if (tierIds.Count < 2 || tierIds.Any(tier => tier < 0 || tier > 3)) return null;
                if (pairedTiers == null) pairedTiers = tierIds;
                else if (!pairedTiers.SetEquals(tierIds)) return null;
                string Selector(AssetTypeValueField record) => string.Join(";", Keywords(record, names, legacy)
                    .OrderBy(key => key, StringComparer.Ordinal).Select(key => key.Length + ":" + key));
                var domain = new HashSet<string>(tiers[0].Select(Selector), StringComparer.Ordinal);
                if (tiers.Any(tier => tier.Count() != domain.Count
                    || !domain.SetEquals(tier.Select(Selector)))) return null;
                var indices = records.Select(record => Number(record, "m_BlobIndex")).ToArray();
                Require(indices.Distinct().Count() == indices.Length
                    && all.Count(record => indices.Contains(Number(record, "m_BlobIndex"))) == records.Length,
                    "Tier-neutral variants have ambiguous physical added record ownership.");
                string codeHash = null, envelopeHash = null, metadataHash = null;
                foreach (var record in records)
                {
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= report.OriginalProgramCount && index < programs.Length,
                        "Tier-neutral variant candidate is not an added program.");
                    var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                    Require(ShaderMetadataAccess.EncodeProgram(envelope).SequenceEqual(programs[index]),
                        "Tier-neutral complete added envelope does not roundtrip.");
                    var code = envelope.Dxbc;
                    var validation = D3D11ProgramValidator.Validate(code);
                    Require(validation.Success, "Tier-neutral variant executable is not completely understood: " + string.Join("; ", validation.Diagnostics));
                    envelope.Keywords = Array.Empty<string>();
                    envelope.LocalKeywords = Array.Empty<string>();
                    string candidateCode = PreviewCameraCaptureArtifact.Hash(code);
                    string candidateEnvelope = PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.EncodeProgram(envelope));
                    var normalized = record.Clone();
                    Get(normalized, "m_BlobIndex").AsInt = 0;
                    Get(normalized, "m_ShaderHardwareTier").AsInt = 0;
                    foreach (string name in new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var field = normalized[name]; if (field.IsDummy) continue;
                        var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                        array.Children = new List<AssetTypeValueField>(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                    }
                    string candidateMetadata = PreviewCameraCaptureArtifact.Hash(normalized.WriteToByteArray(assets.file.Header.Endianness));
                    // A different function, envelope or non-tier ABI keeps the exact route.
                    if (codeHash != null && (codeHash != candidateCode || envelopeHash != candidateEnvelope || metadataHash != candidateMetadata)) return null;
                    codeHash = candidateCode; envelopeHash = candidateEnvelope; metadataHash = candidateMetadata;
                }
                var associated = NativeVariantAssociatedPrograms(report, 0, stage, all, names, legacy, structuralOccurrences);
                Require(new HashSet<int>(associated).SetEquals(indices), "Tier-neutral variants lose a complete original/added stage association.");
                stages.Add(new PreviewEquivalentCameraStage(0, stage, indices, codeHash, envelopeHash, metadataHash,
                    records.Select(record => Keywords(record, names, legacy).ToArray()).ToArray(),
                    hardwareTiers: records.Select(record => Number(record, "m_ShaderHardwareTier")).ToArray(), tierNeutralMetadata: true));
            }
            stages = QualifyCrossPassOriginalVariants(tree, assets, report, programs, stages, legacy, structuralOccurrences: structuralOccurrences);
            if (stages == null) return null;
            var contract = ReadNativeClassPass(tree, report, legacy, 0, stages.ToArray(), family.NativeVariantMaterialGroup);
            QualifyNativeVariantMaterialPolicy(family.NativeVariantMaterialGroup, tree, assets, manager, contract, report, stages.ToArray());
            if (contract.Textures.Any(texture => texture.UsesCurrentCameraArrayDepth)
                || contract.LegacyParticleArrayDepth || contract.RequiresNativeGlobalArrayProvider) return null;
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
            {
                var material = manager.GetBaseField(assets, info);
                return Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
            }).Select(info => info.PathId).ToArray();
            Require(owners.Length != 0, "Tier-neutral variants require exact stored local Material owners.");
            var proof = new NativeVariantEquivalence { Passes = new[] { 0 }, Owners = owners, Stages = stages.ToArray(),
                Properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), EquivalentKeywords = cohorts.Features };
            family.CopyNativeVariantPolicy(proof, PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)));
            return proof;
        }
    }
}
