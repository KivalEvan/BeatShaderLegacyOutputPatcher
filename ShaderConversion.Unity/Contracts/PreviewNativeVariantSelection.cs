using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeVariantSelectionReceipt NativeVariantSelection;
        internal Shader NativeVariantSourceShader, NativeVariantShader;
        internal PreviewStoredNativeMaterialOwner NativeVariantMaterialOwner;
        internal PreviewMaterialColorCopy NativeVariantColorCopy;
        internal Func<long, UnityEngine.Object> NativeVariantObjectGetter;

        internal sealed class NativeVariantEquivalence
        {
            internal int[] Passes;
            internal long[] Owners;
            internal PreviewEquivalentCameraStage[] Stages;
            internal IReadOnlyDictionary<string, int> Properties;
            internal NativeMaterialGroup MaterialGroup;
            internal PreviewNativeVariantMaterialPolicy NativeMaterialPolicy;
            internal bool SinglePassNativeInputs;
            internal bool NativeRendererPropertyBlocks, CompleteNativeAuthoredCameraPasses;
            internal int NativeAuthoredPrimaryPassCount;
            internal bool RetainsOriginalInstancingCapability, RetainedSourceWithoutObjectInstancing;
            internal string[] Features, UnexposedInputs;
            internal PreviewCameraCapturePlan[] Captures;
            internal string[] EquivalentKeywords;
            internal IReadOnlyDictionary<string, bool> RepresentativeStates;
        }

        internal static T WithNativeVariantTree<T>(byte[] bytes, ShaderConversionReport report,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, T> read) => WithMaterialTree(bytes, report, read);

        private static bool HasProvedMetaOnlyNativeGlobals(AssetTypeValueField tree, AssetsFileInstance assets,
            ShaderConversionReport report)
        {
            var globals = report.RuntimeRequirements.Where(requirement => requirement.NativeBuffer?.SourceBufferName == "$Globals").ToArray();
            if (globals.Length == 0 || report.StructuralStageOccurrences?.FormatVersion != 1) return false;
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Count > 64 || passes.Any(pass => Number(pass, "m_Type") != 0)) return false;
            bool legacy = UsesLegacyKeywordSchema(tree);
            var camera = passes.Where(pass => IsAssociatedCameraPass(pass, legacy)).ToArray();
            if (camera.Length == 0 || camera.Length > 8) return false;
            foreach (var pass in camera)
            {
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Get(pass, "m_UseName").AsString.Length != 0 || Get(pass, "m_TextureName").AsString.Length != 0
                    || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage => pass.Children.Any(field => field.FieldName == stage)
                        && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return false;
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    if (!records.Any(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword))
                        || !records.Any(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword))
                        || records.Any(record => Items(record, "m_ConstantBuffers").Any(buffer => Name(buffer, names) == "$Globals")
                            || Items(record, "m_ConstantBufferBindings").Any(binding => Name(binding, names) == "$Globals"))) return false;
                }
            }
            // Only a positively associated Meta descriptor can exclude this optional
            // camera derivative. Missing scope or a real camera group keeps prior policy.
            foreach (var requirement in globals)
            {
                if (requirement.Kind != "LegacyMetaNativeGlobals" || requirement.BindingName != "$Globals"
                    || requirement.SubShaderIndex != 0 || !requirement.PassIndex.HasValue
                    || requirement.PassIndex.Value < 0 || requirement.PassIndex.Value >= passes.Count
                    || globals.Count(other => other.SubShaderIndex == requirement.SubShaderIndex && other.PassIndex == requirement.PassIndex) != 1)
                    return false;
                var pass = passes[requirement.PassIndex.Value];
                var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Get(tag, "second").AsString).ToArray();
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6 || camera.Contains(pass)
                    || Get(pass, "m_UseName").AsString.Length != 0 || Get(pass, "m_TextureName").AsString.Length != 0
                    || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage => pass.Children.Any(field => field.FieldName == stage)
                        && Items(Get(pass, stage), "m_SubPrograms").Count != 0)
                    || modes.Length != 1 || !modes[0].Equals("Meta", StringComparison.OrdinalIgnoreCase)) return false;
            }
            var programs = ReadCaptureVariantPrograms(tree, assets);
            Require(ReadStructuralStageOccurrences(tree, assets, report, programs) != null,
                "Meta-only native globals require complete original/added stage occurrences.");
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            foreach (var requirement in globals)
            {
                var descriptor = requirement.NativeBuffer;
                Require(descriptor.ByteSize > 0 && descriptor.ByteSize <= 65536 && descriptor.ByteSize % 16 == 0
                    && descriptor.Members != null && descriptor.Members.Count > 0
                    && descriptor.Members.All(member => member != null && member.Parameter != null),
                    "Meta-only native globals have an incomplete native descriptor.");
                var pass = passes[requirement.PassIndex.Value];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                bool original = false, added = false;
                foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms")))
                {
                    var banks = Items(record, "m_ConstantBuffers").Where(buffer => Name(buffer, names) == "$Globals").ToArray();
                    if (banks.Length == 0) continue;
                    Require(banks.Length == 1 && Number(banks[0], "m_Size") == descriptor.ByteSize
                        && Items(banks[0], "m_StructParams").Count == 0
                        && Items(record, "m_ConstantBufferBindings").Count(binding => Name(binding, names) == "$Globals") == 1,
                        "Meta-only native globals differ from their exact declared bank or binding.");
                    var fields = Items(banks[0], "m_VectorParams").Select(field => ReadField(field, names, false, "$Globals", descriptor.ByteSize))
                        .Concat(Items(banks[0], "m_MatrixParams").Select(field => ReadField(field, names, true, "$Globals", descriptor.ByteSize))).ToArray();
                    Require(fields.Length == descriptor.Members.Count && fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() == fields.Length
                        && fields.All(field => descriptor.Members.Count(member => SameNativeField(member.Parameter, field)
                            && member.IsMaterialProperty == IsAuthoredNativeMaterialField(field, properties)) == 1),
                        "Meta-only native globals differ from their complete typed source fields.");
                    if (Keywords(record, names, legacy).Contains(SupportContract.Keyword)) added = true;
                    else original = true;
                }
                Require(original && added, "Meta-only native globals lack both retained and added bank declarations.");
            }
            return true;
        }

        internal static NativeVariantEquivalence ReadNativeVariantEquivalence(byte[] bytes, ShaderConversionReport report,
            AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager, out StructuralStageOccurrenceMap structuralOccurrences)
        {
            structuralOccurrences = null;
            if (HasProvedMetaOnlyNativeGlobals(tree, assets, report)) return null;
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return null;
            bool legacy = UsesLegacyKeywordSchema(tree);
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count == 0 || passes.Count > 64 || passes.Any(pass => Number(pass, "m_Type") != 0)) return null;
            var camera = passes.Select((pass, index) => new { pass, index }).Where(item => IsAssociatedCameraPass(item.pass, legacy)).ToArray();
            if (camera.Length == 0 || camera.Length > 8) return null;
            bool typedGlobals = HasNativeMaterialGlobalReport(report);
            // Ordinary one-camera sources keep their existing default or feature reader.
            // This derivative does not manufacture a multipass family for them.
            if (!typedGlobals && camera.Length < 2) return null;
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, assets.file.Metadata.UnityVersion, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0
                && report.OutputProgramCount > report.OriginalProgramCount, "Native variant report differs from its complete program table.");
            structuralOccurrences = ReadStructuralStageOccurrences(tree, assets, report, programs);
            var stages = new List<PreviewEquivalentCameraStage>();
            bool incompleteFeatureDomain = false;
            foreach (var item in camera)
            {
                var pass = item.pass;
                if (Number(pass, "m_ProgramMask") != 6 || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .Any(stage => pass.Children.Any(field => field.FieldName == stage) && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return null;
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.RetainsInstancing) return null;
                long possibleStates = 1;
                foreach (string feature in cohorts.Features)
                {
                    if (possibleStates > cohorts.States.Length) break;
                    possibleStates *= 2;
                }
                incompleteFeatureDomain |= possibleStates > cohorts.States.Length;
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var all = DistinctNativeVariantOccurrences(Items(Get(pass, stage), "m_SubPrograms"), assets.file.Header.Endianness);
                    if (all.Any(record => Keywords(record, names, legacy).Any(IsObjectInstancingSelector))) return null;
                    var records = all.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                    Require(records.Length > 0 && records.Length <= 2048, "Native variant camera stage is outside its bounded complete candidate set.");
                    string codeHash = null, envelopeHash = null, metadataHash = null;
                    var indices = new List<int>();
                    foreach (var record in records)
                    {
                        int index = Number(record, "m_BlobIndex");
                        Require(index >= report.OriginalProgramCount && index < programs.Length, "Native variant candidate is not an added program.");
                        var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                        var code = envelope.Dxbc;
                        var validation = D3D11ProgramValidator.Validate(code);
                        Require(validation.Success, "Native variant executable is not completely understood: " + string.Join("; ", validation.Diagnostics));
                        var normalizedEnvelope = envelope.Clone();
                        normalizedEnvelope.Keywords = Array.Empty<string>();
                        normalizedEnvelope.LocalKeywords = Array.Empty<string>();
                        string candidateCode = PreviewCameraCaptureArtifact.Hash(code);
                        string candidateEnvelope = PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.EncodeProgram(normalizedEnvelope));
                        var normalizedRecord = record.Clone();
                        Get(normalizedRecord, "m_BlobIndex").AsInt = 0;
                        foreach (string name in new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                        {
                            var field = normalizedRecord[name]; if (field.IsDummy) continue;
                            var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                            array.Children = new List<AssetTypeValueField>(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                        }
                        string candidateMetadata = PreviewCameraCaptureArtifact.Hash(normalizedRecord.WriteToByteArray(assets.file.Header.Endianness));
                        if (codeHash != null && (codeHash != candidateCode || envelopeHash != candidateEnvelope || metadataHash != candidateMetadata)) return null;
                        codeHash = candidateCode; envelopeHash = candidateEnvelope; metadataHash = candidateMetadata; indices.Add(index);
                    }
                    // A duplicate physical candidate could also retain an unqualified record through index filtering.
                    Require(indices.Distinct().Count() == indices.Count && all.Where(record => indices.Contains(Number(record, "m_BlobIndex"))).Count() == records.Length,
                        "Native variant camera records have ambiguous physical program ownership.");
                    stages.Add(new PreviewEquivalentCameraStage(item.index, stage, indices.ToArray(), codeHash, envelopeHash, metadataHash,
                        records.Select(record => Keywords(record, names, legacy).ToArray()).ToArray()));
                }
            }
            var selectors = stages.SelectMany(stage => stage.Selectors).ToArray();
            var common = new HashSet<string>(selectors[0], StringComparer.Ordinal);
            foreach (var keys in selectors) common.IntersectWith(keys);
            var familyFeatures = selectors.SelectMany(keys => keys).Distinct(StringComparer.Ordinal).Where(key => !common.Contains(key)).ToArray();
            // A label can be constant in one pass yet vary across the camera family.
            // The family then observes its actual false state even though that pass has
            // only true-labelled candidates. Full stage equality qualifies native fallback.
            bool crossPassLabel = stages.Any(stage => familyFeatures.Any(feature => stage.Selectors.All(keys => keys.Contains(feature))));
            if (!incompleteFeatureDomain && !crossPassLabel) return null;
            if (!incompleteFeatureDomain)
            {
                if (report.StageConversions.Any(conversion => !conversion.OriginalProgramIndex.HasValue
                    || conversion.OriginalProgramSha256 == null || conversion.OutputProgramSha256 == null)) return null;
                stages = QualifyCrossPassOriginalVariants(tree, assets, report, programs, stages, legacy, structuralOccurrences: structuralOccurrences);
            }
            // This existing reader validates every authored camera cohort, the complete typed native groups,
            // stored defaults/owners and exact original-to-added report associations. Equivalence grants no new producer.
            PreviewMaterialPassFamily family;
            try { family = typedGlobals ? ReadNativeMaterialGlobalsFamily(bytes, report) : ReadMaterialCameraPassFamily(bytes, report); }
            catch (NotSupportedException) { return null; }
            try { family = ReadNativeVariantSourceFamily(bytes, report, family); }
            catch (NotSupportedException) { return null; }
            if (!family.CameraPassIndices.SequenceEqual(camera.Select(item => item.index)))
                throw new InvalidDataException("Native variant closure does not cover every existing camera pass.");
            foreach (var item in camera)
            {
                // Family qualification retains its existing scalar providers even when exact
                // variant equivalence makes feature-state filtering unnecessary.
                var contract = ReadTree(tree, report, legacy, item.index, null, family.NativeVariantMaterialGroup,
                    nativeVariantMaterialProfile: true);
                if (family.NativeVariantMaterialGroup == NativeMaterialGroup.TypedGlobals) ReadNativeGlobalArrays(contract, tree, assets, manager);
                QualifyNativeVariantMaterialPolicy(family.NativeVariantMaterialGroup, tree, assets, manager, contract, report,
                    stages.Where(stage => stage.PassIndex == item.index).ToArray());
                if (family.NativeVariantMaterialGroup == NativeMaterialGroup.TypedGlobals && !IsNativeTypedGlobals(contract) || contract.Textures.Any(texture => texture.UsesCurrentCameraArrayDepth)
                    || contract.LegacyParticleArrayDepth || contract.RequiresNativeGlobalArrayProvider) return null;
            }
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
            {
                var material = manager.GetBaseField(assets, info);
                return Number(Get(material, "m_Shader"), "m_FileID") == 0 && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
            }).Select(info => info.PathId).ToArray();
            Require(owners.Length > 0, "Native variant closure has no stored local Material owner.");
            var proof = new NativeVariantEquivalence { Passes = camera.Select(item => item.index).ToArray(), Owners = owners, Stages = stages.ToArray(),
                Properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")) };
            family.CopyNativeVariantPolicy(proof, PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)));
            return proof;
        }

        private static List<AssetTypeValueField> DistinctNativeVariantOccurrences(IEnumerable<AssetTypeValueField> records, bool bigEndian)
            // Full encoded equality proves repeated occurrence aliases, including program index,
            // selector order and every ABI field. Serialized source/derivative lists stay intact.
            => records.GroupBy(record => Convert.ToBase64String(record.WriteToByteArray(bigEndian)), StringComparer.Ordinal)
                .Select(group => group.First()).ToList();

        private static int[] NativeVariantAssociatedPrograms(ShaderConversionReport report, int passIndex, string stage,
            List<AssetTypeValueField> records, Dictionary<long, string> names, bool legacy, StructuralStageOccurrenceMap structuralOccurrences = null)
        {
            if (structuralOccurrences != null) return structuralOccurrences.Expected(report, passIndex, stage);
            var sources = report.RuntimeRequirements.Where(requirement => SelectedOriginalSource(requirement) != null).ToArray();
            bool positional = sources.Length != 0 && sources.All(requirement => SelectedOriginalSource(requirement).CompatibilityOccurrence == null);
            if (positional)
            {
                Require(sources.Length == report.StageConversions.Count, "Native variant positional source associations are incomplete.");
                for (int index = 0; index < sources.Length; index++)
                {
                    var requirement = sources[index]; var source = SelectedOriginalSource(requirement); var conversion = report.StageConversions[index];
                    Require(requirement.SubShaderIndex.HasValue && requirement.SubShaderIndex.Value >= 0
                        && requirement.PassIndex.HasValue && requirement.PassIndex.Value >= 0
                        && (source.Stage == 0 || source.Stage == 1)
                        && source.OriginalProgramIndex == conversion.OriginalProgramIndex
                        && source.StereoInstancing == conversion.StereoInstancing
                        && conversion.Stage == (source.Stage == 1 ? "Vertex" : "Fragment"),
                        "Native variant positional source associations differ from the complete stage report.");
                }
            }
            // Positional source reports bind a reused original blob to its authored pass.
            // Other report shapes keep the existing physical-record association contract.
            return report.StageConversions.Select((conversion, index) => new { conversion, index })
                .Where(item => item.conversion.StereoInstancing && item.conversion.Stage == (stage == "progVertex" ? "Vertex" : "Fragment")
                    && (!positional || sources[item.index].SubShaderIndex == 0 && sources[item.index].PassIndex == passIndex)
                    && records.Any(record => Number(record, "m_BlobIndex") == item.conversion.OriginalProgramIndex
                        && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)))
                .Select(item => report.OriginalProgramCount + item.index).ToArray();
        }

        private static List<PreviewEquivalentCameraStage> QualifyCrossPassOriginalVariants(AssetTypeValueField tree,
            AssetsFileInstance assets, ShaderConversionReport report, byte[][] programs,
            List<PreviewEquivalentCameraStage> stages, bool legacy, bool completeStage = true, StructuralStageOccurrenceMap structuralOccurrences = null)
        {
            Require(report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                "Cross-pass variants require a complete original/added program report.");
            var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            var result = new List<PreviewEquivalentCameraStage>();
            bool monoProducerValidated = false;
            foreach (var stage in stages)
            {
                var pass = passes[stage.PassIndex];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                var records = DistinctNativeVariantOccurrences(Items(Get(pass, stage.Stage), "m_SubPrograms"), assets.file.Header.Endianness);
                var associated = NativeVariantAssociatedPrograms(report, stage.PassIndex, stage.Stage, records, names, legacy, structuralOccurrences);
                Require(completeStage ? new HashSet<int>(associated).SetEquals(stage.ProgramIndices)
                    : new HashSet<int>(associated).IsSupersetOf(stage.ProgramIndices), "Cross-pass variant stage loses an original/added source association.");
                var originals = new List<int>(); string codeHash = null, envelopeHash = null, metadataHash = null;
                foreach (int index in stage.ProgramIndices)
                {
                    int position = index - report.OriginalProgramCount;
                    Require(position >= 0 && position < report.StageConversions.Count, "Cross-pass variant has no added program association.");
                    var conversion = report.StageConversions[position]; int originalIndex = conversion.OriginalProgramIndex.Value;
                    Require(originalIndex >= 0 && originalIndex < report.OriginalProgramCount && conversion.StereoInstancing
                        && conversion.Stage == (stage.Stage == "progVertex" ? "Vertex" : "Fragment")
                        && conversion.OutputProgramSha256 == stage.DxbcSha256, "Cross-pass variant report differs from its complete added stage.");
                    var after = records.Where(record => Number(record, "m_BlobIndex") == index).ToArray();
                    Require(after.Length == 1, "Cross-pass variant original/added occurrence is absent or ambiguous.");
                    // Reused blobs can have distinct authored model/tier owners.
                    var before = records.Where(record => Number(record, "m_BlobIndex") == originalIndex
                        && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                        && Number(record, "m_GpuProgramType") == Number(after[0], "m_GpuProgramType")
                        && Number(record, "m_ShaderHardwareTier") == Number(after[0], "m_ShaderHardwareTier")).ToArray();
                    Require(before.Length == 1, "Cross-pass variant original/added occurrence is absent or ambiguous.");
                    var original = ShaderMetadataAccess.ParseProgram(programs[originalIndex]);
                    var added = ShaderMetadataAccess.ParseProgram(programs[index]);
                    Require(ShaderMetadataAccess.EncodeProgram(original).SequenceEqual(programs[originalIndex])
                        && ShaderMetadataAccess.EncodeProgram(added).SequenceEqual(programs[index]),
                        "Cross-pass variant complete envelope does not roundtrip.");
                    var code = original.Dxbc; var validation = D3D11ProgramValidator.Validate(code);
                    Require(validation.Success && PreviewCameraCaptureArtifact.Hash(code) == conversion.OriginalProgramSha256,
                        "Cross-pass variant original executable differs from its exact report.");
                    string[] Global(AssetTypeValueField record) => Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices")
                        .Select(value => names[value.AsInt]).ToArray();
                    string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices")
                        .Select(value => names[value.AsInt]).ToArray();
                    Require(original.Keywords.SequenceEqual(Global(before[0]))
                        && original.LocalKeywords.SequenceEqual(Local(before[0]))
                        && added.Keywords.SequenceEqual(Global(after[0]))
                        && added.LocalKeywords.SequenceEqual(Local(after[0]))
                        && Number(before[0], "m_GpuProgramType") == Number(after[0], "m_GpuProgramType")
                        && Number(before[0], "m_ShaderHardwareTier") == Number(after[0], "m_ShaderHardwareTier"),
                        "Cross-pass variant envelope selectors or original stage identity disagree.");
                    var schema = ReadSerializationSchema(tree);
                    ValidateAssociatedCameraEnvelope(original, programs[originalIndex], before[0], names, legacy, schema);
                    ValidateAssociatedCameraEnvelope(added, programs[index], after[0], names, legacy, schema);
                    var originalKeywords = original.Keywords;
                    var addedKeywords = added.Keywords;
                    var expectedKeywords = originalKeywords.Select(key => key == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : key)
                        .Concat(new[] { SupportContract.Keyword }).ToArray();
                    if (!expectedKeywords.SequenceEqual(addedKeywords)
                        && originalKeywords.Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }).SequenceEqual(addedKeywords))
                    {
                        Require(HasNativeAuthoredMaterialGroupReport(report), "Native variant MONO append lacks its complete original stage report.");
                        if (!monoProducerValidated)
                        {
                            // Regenerate every program and record from the retained MONO source;
                            // the added stereo label alone does not establish its producer.
                            ValidateAssociatedCameraPrograms(tree, report, legacy, assets.file.Metadata.UnityVersion);
                            monoProducerValidated = true;
                        }
                        expectedKeywords = originalKeywords.Concat(new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword }).ToArray();
                    }
                    // Structural retargeting rewrites native bindings as well as executable words.
                    // Each full binding table is checked against its own record, then both source
                    // and output envelopes must be equal within the complete candidate class.
                    Require(((byte[])ProofMember(original, "Header")).SequenceEqual((byte[])ProofMember(added, "Header"))
                        && ((byte[])ProofMember(original, "CodeHeader")).SequenceEqual((byte[])ProofMember(added, "CodeHeader"))
                        && expectedKeywords.SequenceEqual(addedKeywords)
                        && original.LocalKeywords.SequenceEqual(added.LocalKeywords),
                        "Cross-pass variant changes original envelope fields beyond executable/binding/selector retargeting.");
                    original.Keywords = Array.Empty<string>();
                    original.LocalKeywords = Array.Empty<string>();
                    string envelope = PreviewCameraCaptureArtifact.Hash(ShaderMetadataAccess.EncodeProgram(original));
                    var normalized = before[0].Clone(); Get(normalized, "m_BlobIndex").AsInt = 0;
                    if (stage.TierNeutralMetadata)
                    {
                        Require(stage.HardwareTiers.Count == stage.ProgramIndices.Count
                            && stage.HardwareTiers[originals.Count] == Number(before[0], "m_ShaderHardwareTier"),
                            "Tier-neutral source association lost its exact retained tier annotation.");
                        Get(normalized, "m_ShaderHardwareTier").AsInt = 0;
                    }
                    foreach (string name in new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var field = normalized[name]; if (field.IsDummy) continue;
                        var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                        array.Children = new List<AssetTypeValueField>(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(0));
                    }
                    string metadata = PreviewCameraCaptureArtifact.Hash(normalized.WriteToByteArray(assets.file.Header.Endianness));
                    if (codeHash != null && (codeHash != conversion.OriginalProgramSha256 || envelopeHash != envelope || metadataHash != metadata))
                    {
                        if (stage.TierNeutralMetadata) return null;
                        Require(false, "Cross-pass variant candidates have different complete original executable/envelope/layout objects.");
                    }
                    codeHash = conversion.OriginalProgramSha256; envelopeHash = envelope; metadataHash = metadata; originals.Add(originalIndex);
                }
                // Separate added occurrences may come from repeated identical original
                // records. Each added program above still has one exact report association.
                Require(originals.Count == stage.ProgramIndices.Count, "Cross-pass variant original program ownership is ambiguous.");
                result.Add(new PreviewEquivalentCameraStage(stage.PassIndex, stage.Stage, stage.ProgramIndices.ToArray(), stage.DxbcSha256,
                    stage.EnvelopeSha256, stage.MetadataSha256, stage.Selectors, originals.ToArray(), codeHash, envelopeHash, metadataHash,
                    stage.TierNeutralMetadata ? stage.HardwareTiers.ToArray() : null, stage.TierNeutralMetadata));
            }
            return result;
        }

        internal PreviewMonoShaderContract WithNativeVariantSelection(PreviewNativeVariantSelectionReceipt receipt,
            Material original, Shader derived, long ownerId, Func<long, UnityEngine.Object> getter,
            PreviewMaterialColorCopy colorCopy)
        {
            if (!original || !derived || original.shader == derived || derived.name != receipt.NativeShaderName
                || !receipt.CameraPassIndices.Contains(Capture?.SourceOrdinaryPass ?? PassIndex) || !receipt.StoredLocalMaterialIds.Contains(ownerId)
                || getter == null || getter(ownerId) != original || getter(receipt.ShaderPathId) != original.shader
                || getter(receipt.DerivedShaderPathId) != derived
                || NativeMaterialGlobals != receipt.MaterialGroup || SinglePassNativeInputs != receipt.SinglePassNativeInputs
                || NativeRendererPropertyBlocks != receipt.NativeRendererPropertyBlocks
                || receipt.CompleteNativeAuthoredCameraPasses && (NativeAuthoredMaterialOwnerFamily == null
                    || !NativeAuthoredMaterialOwnerFamily.OwnsNativeAuthoredMaterialContract(this))
                || RetainsOriginalInstancingCapability != receipt.RetainsOriginalInstancingCapability
                || RetainedSourceHasNoObjectInstancingPrograms != receipt.RetainedSourceWithoutObjectInstancing
                || NativeScheduling != null || (Capture != null) != receipt.IsCapture || MaterialPassSelection == null
                || !receipt.AcceptsStates(MaterialPassSelection.States)
                || receipt.IsCapture && !receipt.CapturePasses.Any(pass => pass.SourceOrdinaryPass == Capture.SourceOrdinaryPass
                    && pass.DerivativeOrdinaryPass == PassIndex && pass.CapturePassSha256 == Capture.CapturePassSha256
                    && pass.OrdinaryPassSha256 == Capture.OrdinaryPassSha256))
                throw new InvalidDataException("Native variant closure requires its exact original native Material, private Shader and qualified union pass.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.NativeVariantSelection = receipt;
            if (receipt.IsCapture || receipt.RepresentativeStates != null) copy.RequiredViewerKeywords = RequiredViewerKeywords.Where(keyword => !receipt.EquivalentKeywords.Contains(keyword)).ToArray();
            copy.NativeVariantSourceShader = original.shader; copy.NativeVariantShader = derived;
            copy.NativeVariantMaterialOwner = new PreviewStoredNativeMaterialOwner(original, original.shader, getter,
                new PreviewStoredNativeMaterialFields(ownerId, Array.Empty<string>()));
            copy.NativeVariantColorCopy = colorCopy;
            copy.NativeVariantObjectGetter = getter;
            copy.RetainedNativePropertyTypes = receipt.PropertyTypes;
            return copy;
        }

        internal void ValidateNativeVariantOwner(Material material)
        {
            if (NativeVariantSelection == null) return;
            NativeVariantMaterialOwner.Validate(); NativeVariantColorCopy?.Validate(); MaterialPassSelection.Validate(material);
            var original = NativeVariantColorCopy?.Original ?? material;
            if (!original || (!NativeVariantSelection.IsCapture && (original.enableInstancing || material.enableInstancing)
                    && !(NativeVariantSelection.SinglePassNativeInputs && HasRetainedInstancingCapabilityProfile))
                || original.shader != NativeVariantSourceShader || NativeVariantMaterialOwner.Original != original
                || !NativeVariantShader || NativeVariantShader == NativeVariantSourceShader || NativeVariantShader.name != NativeVariantSelection.NativeShaderName)
                throw new NotSupportedException("Native variant source or private Shader ownership changed; unregister the preview.");
            if (NativeVariantObjectGetter(NativeVariantSelection.ShaderPathId) != NativeVariantSourceShader
                || NativeVariantObjectGetter(NativeVariantSelection.DerivedShaderPathId) != NativeVariantShader)
                throw new NotSupportedException("Native variant source or private Shader no longer resolves through its exact owning graph getter.");
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private bool nativeEquivalentVariantUnion;
        private IReadOnlyDictionary<string, bool> nativeEquivalentCaptureStates;
        private PreviewNativeVariantSelectionReceipt nativeEquivalentClass;

        private PreviewMaterialPassSelection CaptureNativeMaterialSelection(Material source)
            => new PreviewMaterialPassSelection(source, features, unexposedInputs, singlePassNativeInputs
                || nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.None
                    && nativeMaterialGlobals != PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups && !(nativeRendererPropertyBlocks && cameraCapture),
                original2021Features, keywordOverridability, nativeSpriteFeatures,
                retainOriginalInstancingCapability || nativeEquivalentVariantUnion && (cameraCapture || singlePassNativeInputs),
                nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.AuthoredGroups);

        /// <summary>Tests exact added-SPI stage availability for the current Material/global selector snapshot.</summary>
        /// <param name="source">Borrowed Material independently associated with this exact report and its source Shader.</param>
        /// <param name="receipt">Exact immutable camera-candidate metadata and family policy from the loaded derivative.</param>
        /// <returns>True when every camera pass has an exact selected vertex and fragment record. This grants no input or renderer admission.</returns>
        /// <remarks>Uses the same selector capture and stage-domain matching as Resolve. The existing exact route remains preferred on success.
        /// Call on Unity's main thread; selector or source changes during inspection reject.</remarks>
        /// <exception cref="InvalidDataException">Stored camera stages or exact report identity disagree.</exception>
        /// <exception cref="NotSupportedException">The native Shader lacks a required selector or its captured state changes.</exception>
        public bool HasExactNativeCameraVariantSelection(Material source, PreviewNativeVariantSelectionReceipt receipt)
        {
            if (receipt == null) throw new ArgumentNullException(nameof(receipt));
            if (!MatchesNativeVariantPolicy(receipt)) throw new InvalidDataException("Native variant availability requires its exact source family policy and candidate receipt.");
            var selection = CaptureNativeMaterialSelection(source);
            bool exact = receipt.AcceptsStates(selection.States) && receipt.Stages.All(stage => stage.HasExactSelection(selection.States));
            selection.Validate(source);
            return exact;
        }

        /// <summary>Selects the unique proved class compatible with every effective non-equivalent selector.</summary>
        /// <param name="source">Exact borrowed native Material for this family.</param>
        /// <param name="receipts">Immutable candidate receipts for this exact report.</param>
        /// <returns>The compatible receipt, or null if no class covers the effective state. No keyword or source property changes.</returns>
        /// <exception cref="InvalidDataException">A receipt has another policy or more than one class matches.</exception>
        public PreviewNativeVariantSelectionReceipt SelectNativeEquivalentVariantReceipt(Material source,
            IEnumerable<PreviewNativeVariantSelectionReceipt> receipts)
        {
            if (receipts == null) throw new ArgumentNullException(nameof(receipts));
            var candidates = receipts.ToArray();
            if (candidates.Any(receipt => receipt == null || !MatchesNativeVariantPolicy(receipt)))
                throw new InvalidDataException("Native variant class requires its exact source family policy.");
            if (candidates.Length == 0) return null;
            var selection = CaptureNativeMaterialSelection(source);
            var matches = candidates.Where(receipt => receipt.AcceptsStates(selection.States)).ToArray();
            selection.Validate(source);
            if (matches.Length > 1) throw new InvalidDataException("Native variant classes overlap for the effective source selectors.");
            return matches.SingleOrDefault();
        }

        private bool MatchesNativeVariantPolicy(PreviewNativeVariantSelectionReceipt receipt)
            => (nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.TypedGlobals
                    || nativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.None
                    || receipt.NativeMaterialPolicy != null && receipt.NativeMaterialPolicy.Matches(this))
                && singlePassNativeInputs == receipt.SinglePassNativeInputs && cameraCapture == receipt.IsCapture
                && nativeRendererPropertyBlocks == receipt.NativeRendererPropertyBlocks
                && completeNativeAuthoredCameraPasses == receipt.CompleteNativeAuthoredCameraPasses
                && nativeAuthoredPrimaryPassCount == receipt.NativeAuthoredPrimaryPassCount
                && retainOriginalInstancingCapability == receipt.RetainsOriginalInstancingCapability
                && retainedSourceWithoutObjectInstancing == receipt.RetainedSourceWithoutObjectInstancing
                && retainOriginalInstancingCapability == retainedSourceWithoutObjectInstancing
                && (!retainOriginalInstancingCapability || singlePassNativeInputs && !cameraCapture)
                && ReferenceEquals(Report, receipt.Report) && !original2021Features && !nativeSpriteFeatures && !nativeLineFeatures
                && !nativeBillboardBodyTrail && !currentSpiMonoDepthFeatures && !tessellationFeatures
                && associatedCameraMaterialOwners == null && keywordOverridability == null && nativeMaterialGlobals == receipt.MaterialGroup
                && features.SequenceEqual(receipt.Features) && unexposedInputs.SequenceEqual(receipt.UnexposedInputs)
                && passes.SequenceEqual(receipt.CameraPassIndices);

        internal void CopyNativeVariantPolicy(PreviewMonoShaderContract.NativeVariantEquivalence proof, string sourceShaderSha256 = null)
        { proof.MaterialGroup = nativeMaterialGlobals; proof.SinglePassNativeInputs = singlePassNativeInputs;
            proof.NativeRendererPropertyBlocks = nativeRendererPropertyBlocks;
            proof.CompleteNativeAuthoredCameraPasses = completeNativeAuthoredCameraPasses;
            proof.NativeAuthoredPrimaryPassCount = nativeAuthoredPrimaryPassCount;
            proof.RetainsOriginalInstancingCapability = retainOriginalInstancingCapability;
            proof.RetainedSourceWithoutObjectInstancing = retainedSourceWithoutObjectInstancing;
            proof.Features = (string[])features.Clone(); proof.UnexposedInputs = (string[])unexposedInputs.Clone();
            proof.NativeMaterialPolicy = PreviewNativeVariantMaterialPolicy.Create(this, sourceShaderSha256); }

        /// <summary>Resolves the complete equivalent candidate union without changing the source Material's feature selectors.</summary>
        /// <param name="source">Borrowed original Material or the Material retained by colorCopy, already associated with this exact report.</param>
        /// <param name="receipt">Immutable exact source and private Shader closure from the loaded plan.</param>
        /// <param name="originalArtifact">Unchanged original converted report archive associated with the native graph.</param>
        /// <param name="derivedShader">Borrowed private Shader obtained through its exact owning member getter.</param>
        /// <param name="storedOwnerPathId">Original local Material identity established by source-prefab traversal.</param>
        /// <param name="getStoredMaterial">Exact owning-member getter resolving the Material and both original and private Shader IDs. Keep it and its lease alive through release.</param>
        /// <param name="colorCopy">Optional checked _Color-only witness for source; every other property remains original.</param>
        /// <returns>Authored-order union contracts with retained source, keyword-state and private-Shader ownership guards.</returns>
        /// <remarks>Requires an exact private Shader receipt and owning graph getter. Native closest selection remains in control;
        /// strict matching failures remain failures. Registration requires an exact controlled static slot, or a noncapture slot
        /// under the explicit diagnostic native skinned-prefix route with unchanged geometry, bones and source Materials.
        /// Ordinary single-camera SPS feature families retain their existing selected texture, depth and reflection-probe input checks.
        /// Complete native original-SPS and StarNest groups additionally require their source-family certificate,
        /// unchanged unexposed-input obligations and selected-class group requalification. No group is admitted by its enum label.
        /// Their exact non-instanced original-SPS closure may retain the source Material's capability flag under a lifetime snapshot;
        /// controlled copies still select non-instanced programs. Authenticated authored multipass receipts retain their complete camera/deferred,
        /// input, native Material and property-block policy before separately qualified Normal or Tangent inheritance.
        /// This supplies no new instance, texture, lighting, property-block or renderer services.</remarks>
        /// <exception cref="ArgumentNullException">A required receipt, archive or getter is null.</exception>
        /// <exception cref="InvalidDataException">Source, family, Shader or native owner identity disagrees.</exception>
        /// <exception cref="NotSupportedException">The family uses another provider policy or the source requires object instancing.</exception>
        public PreviewMaterialPassSet ResolveNativeEquivalentVariants(Material source, PreviewNativeVariantSelectionReceipt receipt,
            byte[] originalArtifact, Shader derivedShader, long storedOwnerPathId, Func<long, UnityEngine.Object> getStoredMaterial,
            PreviewMaterialColorCopy colorCopy = null)
        {
            if (receipt == null || originalArtifact == null || getStoredMaterial == null) throw new ArgumentNullException();
            if (!MatchesNativeVariantPolicy(receipt))
                throw new NotSupportedException("Native variant closure requires its unchanged ordinary, single-pass source, typed-global or authenticated authored camera family.");
            receipt.ValidateSource(artifact.Bytes, Report);
            receipt.ValidateSource(originalArtifact, Report);
            if (!source || (!receipt.IsCapture && source.enableInstancing && !receipt.SinglePassNativeInputs) || !derivedShader || source.shader == derivedShader)
                throw new NotSupportedException("Native variant closure requires its exact original Material and separate private Shader; ordinary closures also require disabled instancing capability.");
            if (colorCopy != null && colorCopy.Material != source) throw new InvalidDataException("Native variant tint witness belongs to another Material.");
            var original = colorCopy?.Original ?? source;
            if (!receipt.StoredLocalMaterialIds.Contains(storedOwnerPathId) || getStoredMaterial(storedOwnerPathId) != original)
                throw new InvalidDataException("Native variant Material does not resolve through its exact stored owner.");
            var family = (PreviewMaterialPassFamily)MemberwiseClone(); family.nativeEquivalentVariantUnion = true;
            var selection = family.CaptureNativeMaterialSelection(source);
            if (!receipt.AcceptsStates(selection.States)) throw new InvalidDataException("Native variant class differs from the effective non-equivalent selectors.");
            selection.Validate(source);
            family.nativeEquivalentCaptureStates = receipt.RepresentativeStates;
            if (!receipt.IsCapture && receipt.RepresentativeStates != null) family.nativeEquivalentClass = receipt;
            var selected = family.Resolve(source, getStoredMaterial, colorCopy, storedOwnerPathId);
            var contracts = selected.Contracts.Select(contract => contract.WithNativeVariantSelection(receipt,
                original, derivedShader, storedOwnerPathId, getStoredMaterial, colorCopy)).ToArray();
            if (!receipt.IsCapture && source.enableInstancing && contracts.Any(contract => !contract.HasRetainedInstancingCapabilityProfile))
                throw new NotSupportedException("Single-pass native variant capability requires its exact non-instanced original-SPS inputs and retained source selection.");
            return new PreviewMaterialPassSet(source, contracts);
        }
    }
}
