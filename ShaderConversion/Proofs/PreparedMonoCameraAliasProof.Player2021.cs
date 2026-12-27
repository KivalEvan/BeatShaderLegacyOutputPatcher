using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class PreparedMonoCameraAliasProof
    {
        // Called only by a separately sealed Original-2021 camera role. This conditional
        // instance0/slice0 companion grants no native source inputs or execution admission.
        internal static PreparedMonoCameraAliasProof CreateOriginal2021Player(AssetTypeValueField original,
            AssetTypeValueField execution, ShaderConversionReport report, string version, bool bigEndian, string expectedExecutionHash,
            out OriginalAuthoredSubshaderSelectionData authoredSelection)
        {
            authoredSelection = null;
            if (original == null || execution == null || report == null || version == null) throw new ArgumentNullException();
            Require(!bigEndian && Hash(execution.WriteToByteArray(false)) == expectedExecutionHash,
                "Player mono aliases require the exact authenticated little-endian execution Shader");
            try
            {
                var schema = ShaderSerializationSchema.Read(original);
                Require(schema.IsPlayer && ReferenceEquals(schema, ShaderSerializationSchema.Read(execution))
                    && (version == "2021.3.16f1" || schema.HasStageKeywordMasks),
                    "Player mono aliases require the recognized complete Original-2021 storage schema");
                var sourceInspection = Unity2021ShaderSchema.Inspect(original);
                var occurrences = AuthenticatePlayerAliasSource(original, report, schema, sourceInspection, out authoredSelection, out bool baseOnly);
                RequirePlayerExecutionDelta(original, execution);
                var target = execution.Clone(); var form = Field(target, "m_ParsedForm");
                var inspection = Unity2021ShaderSchema.Inspect(target);
                var marked = inspection.Variants.Where(variant => PlayerMarked(inspection.Programs[variant.ProgramIndex]))
                    .ToDictionary(variant => variant.ProgramIndex);
                Require(marked.Count == occurrences.Count, "Player execution lost its complete authenticated added cohort");
                string alias = "_ShaderConversion_MonoCamera_" + expectedExecutionHash;
                Require(!Items(Field(form, "m_PropInfo"), "m_Props").Any(property => Text(property, "m_Name") == alias)
                    && !inspection.KeywordNames.Contains(alias)
                    && inspection.Parameters.Values.All(parameters => !parameters.Groups.Any(group => group.Name == alias)
                        && !parameters.Bindings.Any(binding => binding.Name == alias)),
                    "Player mono alias collides with retained source metadata");
                var output = new List<byte[]>(inspection.Entries);
                bool sharedCamera = false;
                var aliases = new Dictionary<int, int>();
                var retargets = new Dictionary<int, int>();
                var fields = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
                foreach (var occurrence in occurrences)
                {
                    if (!occurrence.CanAlias) continue;
                    var variant = marked[occurrence.Added.ProgramIndex];
                    var program = inspection.Programs[variant.ProgramIndex];
                    Require(!DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                        "Player mono aliases have no qualified RDEF name rewrite");
                    var names = Items(occurrence.Pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    Require(!names.Values.Contains(alias), "Player mono alias collides with an authored pass name index");
                    // Disabled lighting variants still participate in link and camera-bank proofs.
                    if (!baseOnly || !program.Keywords.Any(IsPlayerLightingSelector))
                        RequirePlayerAliasInputs(occurrence.Layout, form);
                    var common = variant.CommonParameters;
                    var camera = occurrence.Layout.Buffers.SingleOrDefault(buffer => buffer.BindingName == "UnityStereoGlobals");
                    if (camera == null) continue;
                    bool shared = camera.CommonByteSize == 1088;
                    Require(camera.VariantByteSize == 1088 && (shared || camera.CommonByteSize == 0)
                        && camera.Fields.Count != 0 && camera.Fields.All(field => field.Common == shared),
                        "Player mono camera requires a complete common or variant-owned 1088-byte bank");
                    foreach (var field in camera.Fields)
                    {
                        var parameter = new RuntimeBufferParameter(field.BindingName, field.ByteOffset, field.Columns,
                            field.Rows == 4 ? 4 : 0, field.ArrayElements, (UnityShaderNumericType)field.UnityNumericType);
                        RequireCameraField(parameter, "UnityStereoGlobals");
                        if (fields.TryGetValue(parameter.Semantic, out var prior)) Require(Same(parameter, prior), "Player mono camera fields differ across cohorts");
                        else fields.Add(parameter.Semantic, parameter);
                    }
                    if (shared)
                    {
                        sharedCamera = true;
                        continue;
                    }
                    Require(!Items(common, "m_ConstantBufferBindings").Any(binding => names[Number(binding, "m_NameIndex")] == camera.BindingName),
                        "Player variant-owned camera also has a common binding");
                    var parameters = inspection.Parameters[variant.ParameterIndex];
                    var cameraGroups = parameters.Groups.Where(group => group.Name == camera.BindingName).ToArray();
                    var cameraBindings = parameters.Bindings.Where(binding => binding.Name == camera.BindingName).ToArray();
                    Require(cameraGroups.Length == 1 && cameraGroups[0].Size == camera.VariantByteSize
                        && cameraBindings.Length == 1 && cameraBindings[0].Kind == 1 && cameraBindings[0].Extra == 0
                        && cameraBindings[0].Slot == camera.Register,
                        "Player mono camera declaration and variant register binding disagree");
                    if (!aliases.TryGetValue(variant.ParameterIndex, out int replacement))
                    {
                        var renamed = Unity2021Parameters.Parse(inspection.Entries[variant.ParameterIndex]);
                        renamed.Groups.Single(group => group.Name == camera.BindingName).Name = alias;
                        renamed.Bindings.Single(binding => binding.Name == camera.BindingName).Name = alias;
                        var encoded = renamed.Encode();
                        RequirePreserved(Unity2021Parameters.Parse(encoded).Encode().SequenceEqual(encoded), "Player mono parameter alias does not round-trip exactly");
                        var restoredParameters = Unity2021Parameters.Parse(encoded);
                        restoredParameters.Groups.Single(group => group.Name == alias).Name = camera.BindingName;
                        restoredParameters.Bindings.Single(binding => binding.Name == alias).Name = camera.BindingName;
                        RequirePreserved(restoredParameters.Encode().SequenceEqual(inspection.Entries[variant.ParameterIndex]),
                            "Player mono parameter copy changed data outside its exact camera group and binding names");
                        RequireLimit(output.Count < UnityProgramTable.MaximumOutputProgramCount, "Player mono parameter aliases exceed the mixed-table limit");
                        replacement = output.Count; output.Add(encoded); aliases.Add(variant.ParameterIndex, replacement);
                    }
                    retargets.Add(variant.ProgramIndex, variant.ParameterIndex);
                    SetNumber(variant.ParameterReference, replacement);
                }
                Require(fields.ContainsKey("unity_StereoMatrixVP"), "Player mono aliases have no complete camera VP producer");
                var aliased = occurrences.Where(occurrence => occurrence.CanAlias).ToList();
                int pairs = ValidatePlayerAliasPairs(aliased, sourceInspection);
                if (sharedCamera)
                {
                    Require(aliases.Count == 0, "Player camera mixes common and variant-owned stereo banks across stages");
                    RenameSharedPlayerCamera(target, inspection, output, "UnityStereoGlobals", alias);
                }
                WritePlayerAliasEntries(target, output);
                string shaderName = "Hidden/ShaderConversion/MonoCamera/" + expectedExecutionHash;
                Field(target, "m_Name").AsString = Field(form, "m_Name").AsString = shaderName;
                VerifyPlayerAliasDelta(execution, target, inspection, output, aliases, retargets, sharedCamera ? alias : null);
                if (baseOnly)
                {
                    // Only private copies drop auxiliary passes. First prove the
                    // full source and every alias, including shared parameter references.
                    RetainPlayerBasePass(execution, sourceInspection.Entries);
                    RetainPlayerBasePass(target, output);
                }
                var banks = new[] { new RuntimeBufferPlan("UnityStereoGlobals", alias, 1088,
                    System.Array.AsReadOnly(fields.Values.OrderBy(field => field.ByteOffset).ToArray()), RuntimeBufferLifetime.Camera) };
                return new PreparedMonoCameraAliasProof(original, execution, target, report, banks, pairs, aliased.Count);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        internal static bool IsPlayerLightingSelector(string name) => name == "LIGHTPROBE_SH" || name == "VERTEXLIGHT_ON";

        // Return the source length only for an exact forward primary and its
        // independently owned auxiliary passes. Recheck the records on replay.
        internal static int PlayerForwardSourcePassCount(ShaderConversionReport report)
        {
            int routes = 0;
            bool light = false, shadow = false;
            foreach (var requirement in report.RuntimeRequirements)
            {
                var kind = requirement.Kind;
                if (kind != "PassRouting" && kind != "Original2021AdditiveLightPass" && kind != "Original2021ShadowCasterPass") continue;
                if (requirement.SubShaderIndex != 0 || !requirement.PassIndex.HasValue) return 0;
                int index = requirement.PassIndex.Value;
                string mode = index == 0 ? "ForwardBase" : index == 1 ? "ForwardAdd" : index == 2 ? "ShadowCaster" : null;
                if (mode == null || !mode.Equals(requirement.BindingName, StringComparison.OrdinalIgnoreCase)) return 0;
                if (kind == "PassRouting")
                {
                    if ((routes & (1 << index)) != 0) return 0;
                    routes |= 1 << index;
                }
                else if (kind == "Original2021AdditiveLightPass" && index == 1 && !light) light = true;
                else if (kind == "Original2021ShadowCasterPass" && index == 2 && !shadow) shadow = true;
                else return 0;
            }
            int count = shadow ? 3 : 2;
            return light && routes == (1 << count) - 1 ? count : 0;
        }

        private static void RequireOptionalPlayerLighting(AssetTypeValueField pass)
        {
            var state = Field(pass, "m_State");
            var blend = Field(state, "rtBlend0");
            bool Literal(AssetTypeValueField owner, string name, float value)
            {
                var field = Field(owner, name);
                string property = Text(field, "name");
                return (property.Length == 0 || property == "<noninit>") && Field(field, "val").AsFloat == value;
            }
            Require(!Field(state, "rtSeparateBlend").AsBool && Literal(state, "zWrite", 0)
                && Literal(blend, "srcBlend", 1) && Literal(blend, "destBlend", 1) && Literal(blend, "blendOp", 0),
                "Player additional-light pass is not an independent additive color pass");
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
            {
                var stencil = Field(state, face);
                Require(Literal(stencil, "pass", 0) && Literal(stencil, "fail", 0) && Literal(stencil, "zFail", 0),
                    "Player additional-light pass writes stencil");
            }
        }

        private static void RetainPlayerBasePass(AssetTypeValueField tree, IReadOnlyList<byte[]> source)
        {
            var sub = Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single();
            var passes = Array(Field(sub, "m_Passes"));
            var first = passes.Children[0];
            ReplaceArray(passes, new List<AssetTypeValueField> { first });
            var entries = new List<byte[]>();
            var remap = new Dictionary<int, int>();
            void Remap(AssetTypeValueField reference)
            {
                int index = checked((int)Number(reference));
                if (!remap.TryGetValue(index, out int dest))
                {
                    dest = entries.Count;
                    remap.Add(index, dest);
                    entries.Add(source[index]);
                }
                SetNumber(reference, dest);
            }
            foreach (string name in new[] { "progVertex", "progFragment" })
            {
                var stage = Field(first, name);
                foreach (var bucket in Items(stage, "m_PlayerSubPrograms"))
                    foreach (var record in Array(bucket).Children) Remap(Field(record, "m_BlobIndex"));
                foreach (var bucket in Items(stage, "m_ParameterBlobIndices"))
                    foreach (var reference in Array(bucket).Children) Remap(reference);
            }
            WritePlayerAliasEntries(tree, entries);
            var check = Unity2021ShaderSchema.Inspect(tree);
            Require(check.Entries.Count == entries.Count && check.Entries.Zip(entries, (a, b) => a.SequenceEqual(b)).All(equal => equal),
                "Player base pass projection changed a retained program or parameter");
        }

        private sealed class PlayerAliasOccurrence
        {
            internal AssetTypeValueField Pass;
            internal int PassIndex;
            internal Unity2021PlayerVariant Added;
            internal Original2021SourceData Source;
            internal Unity2021OriginalSourceLayout Layout;
            internal bool CanAlias;
        }

        private static List<PlayerAliasOccurrence> AuthenticatePlayerAliasSource(AssetTypeValueField converted,
            ShaderConversionReport report, ShaderSerializationSchema schema, Unity2021ShaderInspection inspection,
            out OriginalAuthoredSubshaderSelectionData authoredSelection, out bool baseOnly)
        {
            int forwardPasses = PlayerForwardSourcePassCount(report);
            baseOnly = forwardPasses != 0;
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.Original2021Source != null).ToArray();
            var authoredRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind).ToArray();
            authoredSelection = authoredRequirements.Length == 1 ? authoredRequirements[0].AuthoredSubshaderSelection : null;
            Require(authoredRequirements.Length == 0 || authoredSelection != null && authoredRequirements[0].BindingName == authoredSelection.TagName
                && authoredRequirements[0].SubShaderIndex == 0 && authoredRequirements[0].PassIndex == 0,
                "Player mono aliases require one exact authored-primary selection receipt");
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048
                && report.RuntimeBufferPlans.Count == 0 && inspection.Programs.Count == report.OutputProgramCount
                && inspection.StageCounts.SequenceEqual(new long[] { 2 })
                && requirements.Length != 0 && requirements.Length == report.StageConversions.Count
                && requirements.Length == report.OutputProgramCount - report.OriginalProgramCount
                && report.RuntimeRequirements.All(requirement => requirement.Unity2021PipelineSource == null && requirement.Unity2021MonoSource == null
                    && requirement.OriginalSpiSource == null && requirement.OriginalSpsSource == null && requirement.OriginalTessellationSource == null
                    && requirement.NativeMonoCohort == null && requirement.OriginalMonoInstanceBank == null
                    && requirement.ObjectInstancing == null && requirement.InstanceStage == null && requirement.OriginalInstanceSource == null)
                && report.RuntimeRequirements.All(requirement => requirement.Kind == "UnadmittedOriginalShaderData"
                    || forwardPasses != 0 && requirement.Kind == "Original2021AdditiveLightPass"
                    || forwardPasses == 3 && requirement.Kind == "Original2021ShadowCasterPass"
                    || requirement.Kind == "Original2021UnobservedInstanceCarrier"
                    || requirement.Kind == "Original2021InstancingCapability" || requirement.Kind == "PassRouting"
                    || requirement.Kind == "UnadmittedRetainedPlayerSps" || requirement.Kind == "Original2021StaticFirstEyeDraw"
                    || requirement.Kind == "MaterialKeyword" || requirement.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind),
                "Player mono aliases require the complete unmixed Original-2021 VS/PS source receipt");
            Require(requirements.All(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex.HasValue
                && !requirement.Original2021Source.RuntimeAdmissionAllowed
                && (requirement.Original2021Source.Plan.Stage == 0 || requirement.Original2021Source.Plan.Stage == 1)
                && requirement.Original2021Source.OriginalBufferViewReads.Count == 0),
                "Player mono aliases require proved vertex routing without original buffer views");
            var form = Field(converted, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1, "Player mono aliases require one complete authored subshader");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count >= 1 && passes.Count <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount,
                "Player mono aliases require a complete bounded ordered source family");
            // Preserved SPS records are not executable companions. Only additions
            // paired to an exact non-SPS instanced source below can enter this role.
            bool retainedSps = inspection.Variants.Any(v => inspection.Programs[v.ProgramIndex].Keywords.Contains("UNITY_SINGLE_PASS_STEREO"));
            int sps = System.Array.IndexOf(inspection.KeywordNames, "UNITY_SINGLE_PASS_STEREO");
            var obligations = report.RuntimeRequirements.Where(r => r.Kind == "UnadmittedRetainedPlayerSps").ToArray();
            Require(retainedSps ? schema.HasStageKeywordMasks && sps >= 0 && inspection.KeywordFlags[sps] == 0
                && obligations.Length == 1 && obligations[0].BindingName == "OriginalPlayerSpsOccurrences"
                && !obligations[0].SubShaderIndex.HasValue && !obligations[0].PassIndex.HasValue
                : obligations.Length == 0, "Retained player SPS records differ from their storage-only obligation");
            int marker = inspection.KeywordNames.Length - 1;
            int stereo = System.Array.IndexOf(inspection.KeywordNames, "STEREO_INSTANCING_ON");
            Require(stereo >= 0 && inspection.KeywordFlags[stereo] == 0, "Player mono source requires its retained global SPI selector");
            Require(marker >= 0 && inspection.KeywordNames[marker] == "ASSET_PIPELINE_COMPATIBILITY" && inspection.KeywordFlags[marker] == 1,
                "Player mono source lost its exact appended local selector");
            int firstAdded = inspection.Entries.Count - requirements.Length;
            Require(firstAdded > 0 && inspection.Parameters.Keys.All(index => index < firstAdded)
                && inspection.Variants.All(variant => PlayerMarked(inspection.Programs[variant.ProgramIndex]) || variant.ProgramIndex < firstAdded),
                "Player mono source additions must follow the complete retained program/parameter bank");
            var before = converted.Clone(); var beforeInspection = Unity2021ShaderSchema.Inspect(before);
            var byRecord = beforeInspection.Variants.ToDictionary(variant => variant.Record);
            var originalPasses = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            if (baseOnly)
            {
                Require(passes.Count == forwardPasses, "Player lighting receipt has another pass layout");
                RequireOptionalPlayerLighting(passes[1]);
            }
            var occurrences = new List<PlayerAliasOccurrence>(); int associated = 0;
            for (int passIndex = 0; passIndex < passes.Count; passIndex++)
            {
                var pass = passes[passIndex]; var originalPass = originalPasses[passIndex];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && !ShaderSerializationSchema.ProceduralInstancing(pass),
                    "Player mono source requires ordinary non-procedural vertex/fragment passes");
                var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(tag => Text(tag, "second")).ToArray();
                Require(modes.Length <= 1 && (modes.Length == 0 || modes[0].Length == 0
                    || modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)
                    || baseOnly && passIndex == 1 && modes[0].Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                    || forwardPasses == 3 && passIndex == 2 && modes[0].Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)),
                    "Player mono source has another authored scheduling role");
                string mode = modes.SingleOrDefault() ?? "";
                Require(report.RuntimeRequirements.Count(requirement => requirement.Kind == "PassRouting" && requirement.SubShaderIndex == 0
                    && requirement.PassIndex == passIndex && requirement.BindingName == mode) == 1,
                    "Player mono source routing receipt differs from its exact authored pass");
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                foreach (string stageName in PlayerKeywordSelection.Stages)
                {
                    var stage = Field(originalPass, stageName);
                    Require(Items(stage, "m_SubPrograms").Count == 0, "Player mono aliases do not accept editor stage records");
                    if (stageName != "progVertex" && stageName != "progFragment")
                    {
                        Require(Items(stage, "m_PlayerSubPrograms").SelectMany(bucket => Items(bucket, "Array")).Count() == 0,
                            "Player mono aliases do not schedule geometry, tessellation or ray stages");
                        continue;
                    }
                    int kind = stageName == "progVertex" ? 1 : 0;
                    var descriptors = requirements.Where(requirement => requirement.PassIndex == passIndex
                        && requirement.Original2021Source.Plan.Stage == kind).ToArray();
                    string pairing = kind == 1 ? "CanonicalPairedVP" : "PairedNativeFields";
                    Require(descriptors.Count(descriptor => descriptor.Original2021Source.StaticFirstEye != null)
                        == report.RuntimeRequirements.Count(requirement => requirement.Kind == "Original2021StaticFirstEyeDraw"
                            && requirement.SubShaderIndex == 0 && requirement.PassIndex == passIndex && requirement.BindingName == pairing),
                        "Player mono first-eye obligations differ from their same-pass stage receipts");
                    int occurrence = 0;
                    var buckets = Items(stage, "m_PlayerSubPrograms"); var references = Items(stage, "m_ParameterBlobIndices");
                    for (int bucket = 0; bucket < buckets.Count; bucket++)
                    {
                        var records = Array(buckets[bucket]); var parameters = Array(references[bucket]);
                        var variants = records.Children.Select(record => byRecord[record]).ToArray();
                        var retained = variants.TakeWhile(variant => !PlayerMarked(beforeInspection.Programs[variant.ProgramIndex])).ToArray();
                        var additions = variants.Skip(retained.Length).ToArray();
                        var sources = retained.Where(variant => beforeInspection.Programs[variant.ProgramIndex].Keywords.Contains("STEREO_INSTANCING_ON")
                            && !beforeInspection.Programs[variant.ProgramIndex].Keywords.Contains("UNITY_SINGLE_PASS_STEREO")).ToArray();
                        Require(additions.All(variant => PlayerMarked(beforeInspection.Programs[variant.ProgramIndex])) && additions.Length == sources.Length,
                            "Player mono source lacks one ordered addition per retained SPI occurrence");
                        for (int index = 0; index < additions.Length; index++)
                        {
                            Require(occurrence < descriptors.Length, "Player mono source is missing an exact stage receipt");
                            var retainedVariant = sources[index]; var added = additions[index]; var data = descriptors[occurrence++].Original2021Source;
                            var addedProgram = beforeInspection.Programs[added.ProgramIndex];
                            bool canAlias = !addedProgram.Keywords.Contains("INSTANCING_ON") && (!baseOnly || passIndex == 0);
                            Require(bucket == 3 && added.ProgramIndex == firstAdded + associated && added.ParameterIndex == retainedVariant.ParameterIndex
                                && ReferenceEquals(added.CommonParameters, retainedVariant.CommonParameters)
                                && data.OriginalProgramIndex == retainedVariant.ProgramIndex && data.OriginalParameterIndex == retainedVariant.ParameterIndex
                                && data.OriginalPlayerBucket == bucket && data.Plan.Stage == kind && data.Plan.Stereo
                                && !addedProgram.Keywords.Any(PlayerUnsupportedSelector),
                                "Player mono addition differs from its exact static source/pass/parameter occurrence");
                            var layout = Unity2021OriginalSourceLayout.ReadWithSource(beforeInspection.Parameters[retainedVariant.ParameterIndex],
                                retainedVariant.CommonParameters, names, kind, true, beforeInspection.Programs[retainedVariant.ProgramIndex].Dxbc);
                            Require(SamePlayerPlan(layout.Plan, data.Plan) && layout.Buffers.Count == data.Buffers.Count
                                && layout.Buffers.Zip(data.Buffers, SamePlayerBuffer).All(same => same)
                                && layout.Textures.Count == data.Textures.Count && layout.Textures.Zip(data.Textures, (a, b) => a.BindingName == b.BindingName
                                    && a.Register == b.Register && a.UnityDimension == b.UnityDimension && a.SamplerRegister == b.SamplerRegister).All(same => same),
                                "Player mono source layout differs from its complete report-bound metadata");
                            if (data.StaticFirstEye != null)
                                RequirePlayerFirstEyePair(retained, retainedVariant, beforeInspection, names, layout, data.StaticFirstEye);
                            var exactAdded = inspection.Variants.Single(variant => variant.ProgramIndex == added.ProgramIndex);
                            occurrences.Add(new PlayerAliasOccurrence { Pass = pass, PassIndex = passIndex, Added = exactAdded,
                                Source = data, Layout = layout, CanAlias = canAlias });
                            associated++;
                        }
                        ReplaceArray(records, retained.Select(variant => variant.Record).ToList());
                        ReplaceArray(parameters, parameters.Children.Take(retained.Length).ToList());
                    }
                    Require(occurrence == descriptors.Length && occurrence > 0, "Player mono source has an extra or absent camera stage receipt");
                    var mask = Array(Field(schema.HasStageKeywordMasks ? stage : originalPass, "m_SerializedKeywordStateMask"));
                    if (schema.HasStageKeywordMasks || stageName == "progVertex")
                    {
                        Require(mask.Children.Count != 0 && Number(mask.Children.Last()) == marker
                            && mask.Children.Count(value => Number(value) == marker) == 1,
                            "Player mono source lacks its exact appended stage selector mask");
                        ReplaceArray(mask, mask.Children.Take(mask.Children.Count - 1).ToList());
                    }
                }
            }
            Require(associated == requirements.Length && inspection.Variants.Count(variant => PlayerMarked(inspection.Programs[variant.ProgramIndex])) == associated,
                "Player mono source receipts do not exactly cover every added occurrence");
            Require(report.RuntimeRequirements.Count(requirement => requirement.Kind == "Original2021StaticFirstEyeDraw")
                == requirements.Count(requirement => requirement.Original2021Source.StaticFirstEye != null),
                "Player mono first-eye requirements contain another scheduling or source role");
            RequirePlayerCarrierReceipts(report, requirements, passes.Count);
            var beforeForm = Field(before, "m_ParsedForm"); var keywordArray = Array(Field(beforeForm, "m_KeywordNames"));
            ReplaceArray(keywordArray, keywordArray.Children.Take(marker).ToList());
            var flags = Field(beforeForm, "m_KeywordFlags"); var flagArray = flags.TemplateField.IsArray ? flags : Field(flags, "Array");
            if (flagArray.Value.ValueType == AssetValueType.ByteArray) flagArray.AsByteArray = inspection.KeywordFlags.Take(marker).ToArray();
            else ReplaceArray(flagArray, flagArray.Children.Take(marker).ToList());
            WritePlayerAliasEntries(before, inspection.Entries.Take(firstAdded).ToList());
            var normalized = authoredSelection == null ? converted
                : OriginalAuthoredSubshaderSelectionRule.VerifyPlayerSelectionMetadataAndRemoveTag(before, converted, authoredSelection, false);
            Unity2021OriginalSourcePreservation.Verify(before, normalized, report);
            return occurrences;
        }

        // Unity2021OriginalSourcePreservation replays the linked fragment
        // programs. Each proved vertex still needs its own same-pass receipt.
        private static void RequirePlayerCarrierReceipts(ShaderConversionReport report,
            ShaderRuntimeRequirement[] sources, int passCount)
        {
            int[] counts = null;
            foreach (var role in report.RuntimeRequirements)
            {
                if (role.Kind != "Original2021UnobservedInstanceCarrier") continue;
                int pass = role.PassIndex ?? -1;
                Require(role.BindingName == "CompleteOriginalFragmentCohort" && role.SubShaderIndex == 0
                    && pass >= 0 && pass < passCount, "Unexpected player carrier receipt");
                if (counts == null) counts = new int[passCount];
                counts[pass]++;
            }
            foreach (var source in sources)
            {
                if (!source.Original2021Source.UnobservedInstanceCarrier) continue;
                int pass = source.PassIndex ?? -1;
                Require(source.Original2021Source.Plan.Stage == 1 && counts != null && pass >= 0 && pass < passCount
                    && counts[pass] > 0, "A player vertex carrier is missing its fragment cohort receipt");
                counts[pass]--;
            }
            if (counts != null)
                foreach (int count in counts) Require(count == 0, "Unmatched player carrier receipt");
        }

        private static void RequirePlayerFirstEyePair(Unity2021PlayerVariant[] retained, Unity2021PlayerVariant stereo,
            Unity2021ShaderInspection inspection, Dictionary<long, string> names, Unity2021OriginalSourceLayout stereoLayout,
            Original2021StaticFirstEyeSourceData descriptor)
        {
            var mono = retained.SingleOrDefault(variant => variant.ProgramIndex == descriptor.MonoProgramIndex
                && variant.ParameterIndex == descriptor.MonoParameterIndex && variant.Bucket == descriptor.MonoPlayerBucket);
            var stereoProgram = inspection.Programs[stereo.ProgramIndex];
            Require(mono != null && ReferenceEquals(mono.CommonParameters, stereo.CommonParameters),
                "Player mono first-eye stage lost its exact retained paired MONO occurrence");
            var monoProgram = inspection.Programs[mono.ProgramIndex];
            Require(monoProgram.Keywords.SequenceEqual(stereoProgram.Keywords.Where(key => key != "STEREO_INSTANCING_ON"))
                && monoProgram.Bindings.SequenceEqual(stereoProgram.Bindings),
                "Player mono first-eye stage differs from its retained paired selector or bindings");
            var monoLayout = Unity2021OriginalSourceLayout.ReadWithSource(inspection.Parameters[mono.ParameterIndex], mono.CommonParameters,
                names, stereoLayout.Plan.Stage, false, monoProgram.Dxbc);
            var plan = Unity2021StaticFirstEyeProfile.Read(monoLayout, stereoLayout);
            var expected = descriptor.Plan;
            Require(SamePlayerPlan(plan.Mono, expected.Mono) && SamePlayerPlan(plan.Stereo, expected.Stereo),
                "Player mono first-eye pair differs from its source layouts");
            // The vertex profile proves the canonical two-eye VP bank directly.
            // Only the fragment profile needs a field-by-field mapping.
            Require(plan.PairedFields == null ? expected.PairedFields == null
                : expected.PairedFields != null && plan.PairedFields.Fields.Count == expected.PairedFields.Fields.Count
                && plan.PairedFields.Fields.Zip(expected.PairedFields.Fields, (a, b) => a.MonoRegister == b.MonoRegister
                    && a.MonoRow == b.MonoRow && a.StereoRegister == b.StereoRegister && a.StereoRow == b.StereoRow
                    && a.Rows == b.Rows && a.Mask == b.Mask && a.EyeStrideRows == b.EyeStrideRows).All(same => same),
                "Player mono first-eye stage field map differs from its complete native layouts");
        }

        private static bool PlayerMarked(UnityProgram program) => program.Keywords.Contains("ASSET_PIPELINE_COMPATIBILITY");
        private static bool PlayerUnsupportedSelector(string key) => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON" || key == "STEREO_CUBEMAP_RENDER_ON"
            || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON";

        private static void RequirePlayerExecutionDelta(AssetTypeValueField original, AssetTypeValueField execution)
        {
            var normalized = execution.Clone();
            Field(normalized, "m_Name").AsString = Text(original, "m_Name");
            Field(Field(normalized, "m_ParsedForm"), "m_Name").AsString = Text(Field(original, "m_ParsedForm"), "m_Name");
            var originalPasses = Items(Items(Field(original, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            var targetSubs = Items(Field(normalized, "m_ParsedForm"), "m_SubShaders");
            Require(targetSubs.Count == 1 && Items(targetSubs[0], "m_Passes").Count == originalPasses.Count,
                "Player execution changed its complete authored pass partition");
            var targetPasses = Items(targetSubs[0], "m_Passes");
            for (int pass = 0; pass < originalPasses.Count; pass++)
            {
                var sourceTags = Items(Field(Field(originalPasses[pass], "m_State"), "m_Tags"), "tags");
                var targetTags = Array(Field(Field(Field(targetPasses[pass], "m_State"), "m_Tags"), "tags"));
                if (sourceTags.Any(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))) continue;
                var added = targetTags.Children.Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(added.Length <= 1 && added.All(tag => Text(tag, "second").Length == 0),
                    "Player private execution can add only an explicit empty camera LightMode");
                ReplaceArray(targetTags, targetTags.Children.Except(added).ToList());
            }
            RequirePreserved(normalized.WriteToByteArray(false).SequenceEqual(original.WriteToByteArray(false)),
                "Player execution changed source data outside its private name and optional empty camera tags");
        }

        private static void RequirePlayerAliasInputs(Unity2021OriginalSourceLayout layout, AssetTypeValueField form)
        {
            Require(layout.Plan.Stereo && !layout.Plan.BaseBuffer.HasValue && !layout.Plan.StructuredBufferRegister.HasValue
                && !layout.UsesStaticInstanceArrays && layout.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0),
                "Player mono aliases have no instance, structured or original-view producer");
            var properties = Items(Field(form, "m_PropInfo"), "m_Props").ToDictionary(property => Text(property, "m_Name"), property => property);
            foreach (var buffer in layout.Buffers)
            {
                if (buffer.BindingName == "UnityStereoGlobals" || buffer.BindingName == "UnityPerDraw") continue;
                // Unity2021OriginalSourceLayout already checks each composed field's
                // type and stereo byte offset. Projection is not at the mono offset.
                if (buffer.BindingName == "UnityPerCamera" && buffer.VariantByteSize == 128
                    && (buffer.CommonByteSize == 0 || buffer.CommonByteSize == 128 || buffer.CommonByteSize == 144)
                    && buffer.Fields.Count != 0 && buffer.Fields.All(field => !properties.ContainsKey(field.BindingName)
                        && (field.BindingName == "_Time"
                            || field.BindingName == "_ProjectionParams" && (!field.Common || buffer.CommonByteSize == 128))))
                    continue;
                Require(!buffer.BindingName.StartsWith("Unity", StringComparison.Ordinal) && !buffer.BindingName.StartsWith("_ShaderConversion_", StringComparison.Ordinal)
                    && buffer.Fields.Count != 0 && buffer.Fields.All(field => field.UnityNumericType == 0 && field.Rows == 1 && field.ArrayElements == 0
                        && field.StructureName == null && field.Columns >= 1 && field.Columns <= 4
                        && IsMaterialInput(field.BindingName, field.Columns)),
                    "Player mono source requires another native bank or non-scalar/vector Material input producer");
            }
            foreach (var texture in layout.Textures)
                Require((texture.UnityDimension == 2 || texture.UnityDimension == 4)
                    && IsTexture(texture.BindingName, texture.UnityDimension),
                    "Player mono source requires a dimension-matched authored texture property");

            bool IsMaterialInput(string name, int columns)
            {
                if (properties.TryGetValue(name, out var property))
                {
                    long type = Number(property, "m_Type");
                    return type == 0 || type == 1 || columns == 1 && (type == 2 || type == 3);
                }
                return columns == 4 && name.EndsWith("_ST", StringComparison.Ordinal)
                    && IsTexture(name.Substring(0, name.Length - 3), 2);
            }

            bool IsTexture(string name, int dimension) => properties.TryGetValue(name, out var property)
                && Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == dimension;
        }

        private static int ValidatePlayerAliasPairs(List<PlayerAliasOccurrence> occurrences, Unity2021ShaderInspection inspection)
        {
            Require(occurrences.Count != 0 && occurrences.Count <= 4096, "Player mono stage occurrences exceed the bounded source family");
            var domains = occurrences.GroupBy(occurrence => occurrence.PassIndex).ToDictionary(group => group.Key, group =>
            {
                var vertexKeys = group.Where(occurrence => occurrence.Source.Plan.Stage == 1).SelectMany(occurrence => inspection.Programs[occurrence.Added.ProgramIndex].Keywords);
                var pixelKeys = group.Where(occurrence => occurrence.Source.Plan.Stage == 0).SelectMany(occurrence => inspection.Programs[occurrence.Added.ProgramIndex].Keywords);
                return new HashSet<string>(vertexKeys.Intersect(pixelKeys, StringComparer.Ordinal), StringComparer.Ordinal);
            });
            string Key(PlayerAliasOccurrence occurrence)
            {
                var program = inspection.Programs[occurrence.Added.ProgramIndex];
                int model = program.ProgramType == 15 || program.ProgramType == 17 ? 4 : 5;
                return occurrence.PassIndex + "/" + occurrence.Added.Bucket + "/" + model + "/" + string.Concat(program.Keywords
                    .Where(domains[occurrence.PassIndex].Contains).OrderBy(key => key, StringComparer.Ordinal)
                    .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
            }
            var pixels = occurrences.Where(occurrence => occurrence.Source.Plan.Stage == 0).GroupBy(Key).ToDictionary(group => group.Key, group => group.ToArray());
            var pairs = occurrences.Where(occurrence => occurrence.Source.Plan.Stage == 1).SelectMany(vertex => pixels.TryGetValue(Key(vertex), out var matches)
                ? matches.Select(pixel => Tuple.Create(vertex, pixel)) : Enumerable.Empty<Tuple<PlayerAliasOccurrence, PlayerAliasOccurrence>>()).Take(2049).ToArray();
            var paired = new HashSet<PlayerAliasOccurrence>(pairs.SelectMany(pair => new[] { pair.Item1, pair.Item2 }));
            Require(pairs.Length != 0 && pairs.Length <= 2048 && occurrences.All(paired.Contains), "Player mono family lacks complete same-pass selector pairs");
            foreach (var occurrence in occurrences)
            {
                var peers = pairs.Where(pair => pair.Item1 == occurrence || pair.Item2 == occurrence)
                    .Select(pair => pair.Item1 == occurrence ? pair.Item2.Source.OriginalProgramIndex : pair.Item1.Source.OriginalProgramIndex).Distinct().OrderBy(index => index);
                Require(occurrence.Source.LinkedOriginalProgramIndices.OrderBy(index => index).SequenceEqual(peers),
                    "Player mono source link receipts differ from the complete same-pass selector family");
            }
            OriginalSpiPipelineStagePlan Plan(PlayerAliasOccurrence occurrence)
            {
                var sourcePlan = occurrence.Layout.Plan;
                // Reprove declared-read confinement without the retained source-view permission.
                return new OriginalSpiPipelineStagePlan(sourcePlan.Stage, true, sourcePlan.Buffers.Select(buffer =>
                    new Original2021Buffer(buffer.Register, buffer.Rows, buffer.ReadableMasks)), sourcePlan.Textures,
                    sourcePlan.Samplers, sourcePlan.StereoBuffer, sourcePlan.StereoBanks, null);
            }
            foreach (var pair in pairs)
            {
                var result = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { inspection.Programs[pair.Item1.Added.ProgramIndex].Dxbc,
                    inspection.Programs[pair.Item2.Added.ProgramIndex].Dxbc }, new[] { Plan(pair.Item1), Plan(pair.Item2) }, out _);
                Require(result.Success, "Player mono physical-eye/native-read/fragment link proof failed: " + string.Join("; ", result.Diagnostics));
            }
            return pairs.Length;
        }

        private static bool SamePlayerPlan(Original2021StagePlan a, Original2021StagePlan b)
            => a.Stage == b.Stage && a.Stereo == b.Stereo && a.StereoBuffer == b.StereoBuffer && a.BaseBuffer == b.BaseBuffer
                && a.StructuredBufferRegister == b.StructuredBufferRegister && a.StructuredBufferByteStride == b.StructuredBufferByteStride
                && a.Samplers.SequenceEqual(b.Samplers) && a.Buffers.Count == b.Buffers.Count
                && a.Buffers.Zip(b.Buffers, (x, y) => x.Register == y.Register && x.Rows == y.Rows && x.ElementStrideRows == y.ElementStrideRows
                    && x.PreserveOriginalView == y.PreserveOriginalView && x.ReadableMasks.SequenceEqual(y.ReadableMasks)).All(same => same)
                && a.Textures.Count == b.Textures.Count && a.Textures.Zip(b.Textures, (x, y) => x.Register == y.Register && x.Dimension == y.Dimension && x.StereoArray == y.StereoArray).All(same => same)
                && a.StereoBanks.Count == b.StereoBanks.Count && a.StereoBanks.Zip(b.StereoBanks, (x, y) => x.SourceRow == y.SourceRow
                    && x.RowCount == y.RowCount && x.TargetRow == y.TargetRow && x.IdentityScaleOffset == y.IdentityScaleOffset).All(same => same);

        internal static bool SamePlayerBuffer(Original2021SourceBuffer a, Original2021SourceBuffer b)
            => a.BindingName == b.BindingName && a.Register == b.Register && a.VariantByteSize == b.VariantByteSize && a.CommonByteSize == b.CommonByteSize
                && a.Fields.Count == b.Fields.Count && a.Fields.Zip(b.Fields, (x, y) => x.BindingName == y.BindingName && x.Common == y.Common
                    && x.UnityNumericType == y.UnityNumericType && x.Rows == y.Rows && x.Columns == y.Columns && x.ArrayElements == y.ArrayElements
                    && x.ByteOffset == y.ByteOffset && x.StructureName == y.StructureName && x.StructureByteOffset == y.StructureByteOffset
                    && x.StructureElements == y.StructureElements && x.StructureStrideBytes == y.StructureStrideBytes).All(same => same);

        internal static void WritePlayerAliasEntries(AssetTypeValueField tree, List<byte[]> entries)
        {
            var blob = UnityProgramTable.Encode(entries, 12); Field(Field(tree, "compressedBlob"), "Array").AsByteArray = blob.Compressed;
            foreach (var value in new[] { Tuple.Create("offsets", 0L), Tuple.Create("compressedLengths", (long)blob.Compressed.Length), Tuple.Create("decompressedLengths", (long)blob.DecompressedLength) })
                SetSingleNumber(Array(Array(Field(tree, value.Item1)).Children[0]), value.Item2);
        }

        // Every variant of a stage shares its common declaration. Rename it and
        // the matching parameter groups together, only in the private mono copy.
        // Shared positional parameter entries are rewritten once, in place.
        internal static void RenameSharedPlayerCamera(AssetTypeValueField tree, Unity2021ShaderInspection inspection,
            List<byte[]> entries, string from, string to, int size = 1088, int alternate = -1)
        {
            var passes = Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            foreach (var pass in passes)
            {
                var names = Items(pass, "m_NameIndices");
                var source = names.SingleOrDefault(pair => Text(pair, "first") == from);
                if (source == null) continue;
                Require(!names.Any(pair => Text(pair, "first") == to), "Shared player camera name collision");
                // Only the shared constant buffer and its register binding may use
                // this index. Material or texture references must keep their names.
                long index = Number(source, "second");
                foreach (string stage in PlayerKeywordSelection.Stages)
                {
                    var common = Field(Field(pass, stage), "m_CommonParameters");
                    Require(!Items(common, "m_TextureParams").Any(t => Number(t, "m_NameIndex") == index)
                        && !Items(common, "m_ConstantBuffers").Any(b => Items(b, "m_VectorParams").Concat(Items(b, "m_MatrixParams"))
                            .Any(field => Number(field, "m_NameIndex") == index)), "Shared player camera index also names a resource or field");
                }
                Field(source, "first").AsString = to;
            }
            int renamed = 0;
            foreach (var pair in inspection.Parameters)
            {
                var parameters = pair.Value;
                var group = parameters.Groups.SingleOrDefault(g => g.Name == from);
                if (group == null) continue;
                Require((group.Size == size || alternate > 0 && group.Size == alternate) && !parameters.Groups.Any(g => g.Name == to)
                    && !parameters.Bindings.Any(b => b.Name == to), "Shared camera alias has conflicting storage");
                group.Name = to;
                foreach (var binding in parameters.Bindings)
                {
                    if (binding.Name != from) continue;
                    Require(binding.Kind == 1 && binding.Extra == 0, "Shared camera binding is not a constant buffer");
                    binding.Name = to;
                }
                entries[pair.Key] = parameters.Encode();
                renamed++;
            }
            Require(renamed != 0, "Shared player camera has no matching parameter storage");
        }

        private static void VerifyPlayerAliasDelta(AssetTypeValueField execution, AssetTypeValueField target,
            Unity2021ShaderInspection before, List<byte[]> expectedEntries, Dictionary<int, int> aliases, Dictionary<int, int> retargets, string sharedAlias)
        {
            var after = Unity2021ShaderSchema.Inspect(target);
            RequirePreserved(after.Programs.Count == before.Programs.Count && after.Variants.Count == before.Variants.Count
                && after.Entries.Count == before.Entries.Count + aliases.Count && after.Entries.Count == expectedEntries.Count
                && after.Entries.Zip(expectedEntries, (a, b) => a.SequenceEqual(b)).All(same => same),
                "Player mono alias changed an existing mixed-table entry or added an unexpected payload");
            var normalized = target.Clone(); var normalizedInspection = Unity2021ShaderSchema.Inspect(normalized);
            if (sharedAlias != null)
                RenameSharedPlayerCamera(normalized, normalizedInspection, normalizedInspection.Entries, sharedAlias, "UnityStereoGlobals");
            RequirePreserved(normalizedInspection.Entries.Take(before.Entries.Count).Zip(before.Entries, (a, b) => a.SequenceEqual(b)).All(same => same),
                "Player mono alias changed data outside the verified camera names");
            int restored = 0;
            foreach (var variant in normalizedInspection.Variants)
                if (retargets.TryGetValue(variant.ProgramIndex, out int sourceParameter))
                {
                    RequirePreserved(variant.ParameterIndex == aliases[sourceParameter], "Player mono alias retargeted the wrong positional parameter reference");
                    SetNumber(variant.ParameterReference, sourceParameter); restored++;
                }
            RequirePreserved(restored == retargets.Count, "Player mono alias lost an exact marked parameter occurrence");
            Field(normalized, "m_Name").AsString = Text(execution, "m_Name");
            Field(Field(normalized, "m_ParsedForm"), "m_Name").AsString = Text(Field(execution, "m_ParsedForm"), "m_Name");
            foreach (string storage in new[] { "compressedBlob", "offsets", "compressedLengths", "decompressedLengths" })
            {
                int index = normalized.Children.FindIndex(field => field.FieldName == storage);
                normalized.Children[index] = Field(execution, storage).Clone();
            }
            RequirePreserved(normalized.WriteToByteArray(false).SequenceEqual(execution.WriteToByteArray(false)),
                "Player mono alias changed records, keywords, common tables, properties, state or source data outside its exact parameter retargets");
        }
    }
}
