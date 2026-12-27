using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Exact static-MONO replay and a separate ForwardBase camera projection with all other source roles held.</summary>
    /// <remarks>All original source roles, programs, reports and dependency/fallback obligations remain unchanged.
    /// The private object supplies no shadow service or historical native inputs. Runtime admission must separately
    /// prove exact Material/renderer/input ownership and exclude actual shadow demand.</remarks>
    public sealed partial class StaticMonoCameraRoleProof
    {
        private readonly AssetTypeValueField projected;
        private StaticMonoCameraRoleProof(AssetTypeValueField source, AssetTypeValueField projected,
            ShaderConversionReport report, OriginalAuthoredSubshaderSelectionData authored,
            string reconstructed, StructuralShaderStageOccurrence[] occurrences, bool retainsSourceInstancingCapability = false)
        {
            this.projected = projected; Report = report; AuthoredSelection = authored;
            SourceShaderSha256 = Hash(source.WriteToByteArray(false)); PrivateShaderSha256 = Hash(projected.WriteToByteArray(false));
            ReconstructedStaticSourceSha256 = reconstructed; Occurrences = System.Array.AsReadOnly(occurrences);
            RetainsSourceInstancingCapability = retainsSourceInstancingCapability;
            HeldRequirements = System.Array.AsReadOnly(report.RuntimeRequirements.Where(requirement =>
                requirement.PassIndex.HasValue && requirement.PassIndex != 0
                || retainsSourceInstancingCapability && requirement.OriginalMonoInstanceBank != null).ToArray());
            var roles = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            SourcePassNames = System.Array.AsReadOnly(roles.Select(role => Text(Field(role, "m_State"), "m_Name")).ToArray());
            var tags = roles.Select(role => Items(Field(Field(role, "m_State"), "m_Tags"), "tags")
                .Single(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))).ToArray();
            SourceLightModeTagNames = System.Array.AsReadOnly(tags.Select(tag => Text(tag, "first")).ToArray());
            SourceLightModes = System.Array.AsReadOnly(tags.Select(tag => Text(tag, "second")).ToArray());
            UsesCurrentMonoNativeTime = report.RuntimeRequirements.Where(requirement => requirement.SubShaderIndex == 0
                && requirement.PassIndex == 0 && requirement.NativeBuffer != null)
                .SelectMany(requirement => requirement.NativeBuffer.Members).Any(member => member.Parameter.Semantic == "_Time");
        }
        /// <summary>Complete conversion report retained by the private ForwardBase projection.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Authored-primary selection witness, or null for a standalone Shader.</summary>
        public OriginalAuthoredSubshaderSelectionData AuthoredSelection { get; }
        /// <summary>SHA-256 of the complete converted Shader supplied for replay.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the separate ForwardBase camera Shader.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Historical compressed original Shader identity when an authored-primary witness exists; null for a standalone source.</summary>
        public string ReportedOriginalShaderSha256 => AuthoredSelection?.SourceShaderSha256;
        /// <summary>SHA-256 of the reconstructed Shader used for static-MONO replay.</summary>
        public string ReconstructedStaticSourceSha256 { get; }
        /// <summary>Authenticated stage occurrences from the source replay. The standalone hybrid route reports only its selected typed camera cohort.</summary>
        public IReadOnlyList<StructuralShaderStageOccurrence> Occurrences { get; }
        /// <summary>Unmet requirements for nonprimary passes and any omitted original instance-bank delivery.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements { get; }
        /// <summary>Serialized source pass names in original subshader pass order.</summary>
        public IReadOnlyList<string> SourcePassNames { get; }
        /// <summary>Original LightMode key spelling for each pass, indexed by source pass order.</summary>
        public IReadOnlyList<string> SourceLightModeTagNames { get; }
        /// <summary>Original LightMode tag values indexed by source pass order.</summary>
        public IReadOnlyList<string> SourceLightModes { get; }
        /// <summary>Whether the source camera pass reports a native buffer containing the _Time field.</summary>
        public bool UsesCurrentMonoNativeTime { get; }
        /// <summary>The original capability stays on the source Shader. The private camera Shader excludes object-instanced records.</summary>
        public bool RetainsSourceInstancingCapability { get; }
        /// <summary>Always false. The caller must qualify native draw ownership, inputs and absence of shadow demand.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent mutable copy of the private ForwardBase Shader.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.Clone();

        /// <summary>Metadata pruning only. Create authenticates every source and converter association.</summary>
        public static bool IsCandidate(ShaderConversionReport report)
        {
            if (IsAuthoredTwoPassCandidate(report) || IsStandaloneHybridCandidate(report)) return true;
            if (report == null || report.MonoToSpi != null || report.StructuralStageOccurrences != null || report.RuntimeBufferPlans.Count != 0
                || report.RuntimeRequirements.Any(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection")) return false;
            var roles = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalPassSelection")
                .OrderBy(requirement => requirement.PassIndex).ToArray();
            return roles.Length >= 2 && roles.Length <= 4 && roles.Select((role, index) => role.SubShaderIndex == 0 && role.PassIndex == index
                && (index == 0 ? string.Equals(role.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase) : HeldRole(role.BindingName))).All(valid => valid)
                && roles.Select(role => role.BindingName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == roles.Length;
        }

        private static bool HeldRole(string mode) => string.Equals(mode, "ForwardAdd", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "Deferred", StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "ShadowCaster", StringComparison.OrdinalIgnoreCase);

        private static bool IsAuthoredTwoPassCandidate(ShaderConversionReport report)
        {
            if (report == null || report.MonoToSpi != null || report.StructuralStageOccurrences != null
                || report.RuntimeBufferPlans.Count != 0) return false;
            var own = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
            var authored = own.Length == 1 ? own[0].AuthoredSubshaderSelection : null;
            return authored != null && authored.AuthoredSubshaderCount == 1 && authored.AuthoredPasses.Count == 2
                && authored.AuthoredPasses.Where((pass, index) => pass.SubShaderIndex != 0 || pass.PassIndex != index
                    || pass.SerializedType != 0 || pass.UseName != "" || pass.TextureName != ""
                    || !pass.StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" })
                    || !pass.LightMode.Equals(index == 0 ? "ForwardBase" : "ShadowCaster", StringComparison.OrdinalIgnoreCase)).Count() == 0
                && report.RuntimeRequirements.Count(requirement => requirement.Kind == "StaticMonoOriginalPassSelection"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                    && string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1
                && report.RuntimeRequirements.Count(requirement => requirement.Kind == "StaticMonoOriginalPassSelection"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 1
                    && string.Equals(requirement.BindingName, "ShadowCaster", StringComparison.OrdinalIgnoreCase)) == 1;
        }

        /// <summary>Replays a complete standalone static-MONO role family or the existing authored two-pass family before projecting ForwardBase0.</summary>
        public static StaticMonoCameraRoleProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version)
            => IsStandaloneHybridCandidate(report) ? CreateStandaloneHybrid(converted, report, version)
                : CreateCore(converted, report, version, false);

        /// <summary>Replays the existing exact authored ForwardBase0/ShadowCaster1 family before projecting only its camera pass.</summary>
        public static StaticMonoCameraRoleProof CreateTwoPass(AssetTypeValueField converted, ShaderConversionReport report, string version)
            => CreateCore(converted, report, version, true);

        private static StaticMonoCameraRoleProof CreateCore(AssetTypeValueField converted, ShaderConversionReport report, string version, bool authoredTwoPassOnly)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                Require(authoredTwoPassOnly ? IsAuthoredTwoPassCandidate(report) : IsCandidate(report), "Static-MONO camera requires its exact standalone role family or authored ForwardBase0/ShadowCaster1 native-field report");
                var source = converted.Clone(); var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer && (schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag
                    || schema.EntrySize == 8 && !schema.HasLocalKeywordArrays),
                    "Static-MONO camera requires the native-field converter's complete editor schema");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                RequirePreserved(report.OriginalProgramCount > 0 && programs.Length == report.OutputProgramCount
                    && programs.Length <= 2048 && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                    "Static-MONO camera has incomplete original/appended program coverage");
                var own = report.RuntimeRequirements.SingleOrDefault(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection");
                var authored = own?.AuthoredSubshaderSelection;
                var normalized = source.Clone(); var form = Field(normalized, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                var roleRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "StaticMonoOriginalPassSelection")
                    .OrderBy(requirement => requirement.PassIndex).ToArray();
                RequirePreserved(report.ShaderName == Text(form, "m_Name") && subs.Count == 1
                    && Items(subs[0], "m_Passes").Count == roleRequirements.Length,
                    "Static-MONO camera changed its complete source role scope");
                if (authored == null)
                    ShaderDependencyRequirements.RequireStandalone(normalized, version);
                else
                {
                    string history = authored.SourceShaderSha256;
                    RequirePreserved(history?.Length == 64 && history.All(Uri.IsHexDigit) && !string.IsNullOrEmpty(authored.TagName)
                        && own.BindingName == authored.TagName && own.SubShaderIndex == 0 && own.PassIndex == 0
                        && authored.TagValues.Count == 1 && authored.TagValues[0] == "0:" + history
                        && authored.AuthoredPassLightModes.SequenceEqual(authored.AuthoredPasses.Select(pass => pass.LightMode))
                        && own.NativeBuffer == null && own.NativeTexture == null && NativeDescriptorsOnly(own, true),
                        "Static-MONO camera lost its exact authored source witness");
                    RequirePreserved(Items(subs[0], "m_Passes").Count == 2
                        && Hash(Field(normalized, "m_Dependencies").WriteToByteArray(false)) == authored.DependenciesSha256
                        && Items(normalized, "m_Dependencies").Count == authored.DependencyRootCount
                        && Hash(Field(form, "m_Dependencies").WriteToByteArray(false)) == authored.ParsedDependenciesSha256
                        && Text(form, "m_FallbackName") == authored.FallbackName
                        && Field(form, "m_DisableNoSubshadersMessage").AsBool == authored.DisableNoSubshadersMessage,
                        "Static-MONO camera changed its complete source/dependency/fallback scope");
                    var tags = Items(Field(subs[0], "m_Tags"), "tags");
                    RequirePreserved(tags.Count(tag => Text(tag, "first").Equals(authored.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                        && tags.Count(tag => Text(tag, "first") == authored.TagName && Text(tag, "second") == authored.TagValues[0]) == 1,
                        "Static-MONO camera lost its exact authored-primary tag");
                    ReplaceArray(Array(Field(Field(subs[0], "m_Tags"), "tags")), tags.Where(tag => Text(tag, "first") != authored.TagName).ToList());
                }
                var restored = normalized.Clone(); var originalPasses = Items(Items(Field(restored, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                for (int passIndex = 0; passIndex < originalPasses.Count; passIndex++)
                {
                    var pass = originalPasses[passIndex];
                    var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Text(tag, "second")).ToArray();
                    RequirePreserved(Number(pass, "m_Type") == 0 && modes.Length == 1
                        && string.Equals(modes[0], roleRequirements[passIndex].BindingName, StringComparison.OrdinalIgnoreCase),
                        "Static-MONO camera source role differs from its original report");
                    bool viewer = !string.Equals(modes[0], "ShadowCaster", StringComparison.OrdinalIgnoreCase);
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    var marker = names.Where(pair => pair.Value == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
                    var stereo = names.Where(pair => pair.Value == "STEREO_INSTANCING_ON").ToArray();
                    RequirePreserved(marker.Length == 1 && (viewer ? stereo.Length == 1 && stereo[0].Key + 1 == marker[0].Key : stereo.Length == 0),
                        "Static-MONO camera lacks its exact appended name boundary");
                    long boundary = viewer ? stereo[0].Key : marker[0].Key;
                    RequirePreserved(names.Keys.Where(index => index < boundary).DefaultIfEmpty(-1).Max() == boundary - 1,
                        "Static-MONO source names do not precede the appended native-field suffix");
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                        ReplaceArray(Array(Field(Field(pass, stage), "m_SubPrograms")), Items(Field(pass, stage), "m_SubPrograms")
                            .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                    ReplaceArray(Array(Field(pass, "m_NameIndices")), Items(pass, "m_NameIndices").Where(pair => Number(pair, "second") < boundary).ToList());
                    if (authored != null)
                    {
                        var witness = authored.AuthoredPasses[passIndex];
                        RequirePreserved(Text(Field(pass, "m_State"), "m_Name") == witness.Name
                            && Hash(pass.WriteToByteArray(false)) == witness.SourcePassSha256,
                            "Static-MONO camera changed an original complete pass, selector, raster state or resource declaration");
                    }
                }
                ShaderProgramLayout.Read(restored, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
                string reconstructed = Hash(restored.WriteToByteArray(false)); var replayTree = restored.Clone();
                var replay = MonoToSpiNativeFieldsRule.PrepareIntrinsic(replayTree, version, false);
                RequirePreserved(replay.OutputPrograms.Count == programs.Length && replay.OriginalPrograms.Count == report.OriginalProgramCount
                    && replay.OutputPrograms.Select((bytes, index) => bytes.SequenceEqual(programs[index])).All(same => same)
                    && replayTree.WriteToByteArray(false).SequenceEqual(normalized.WriteToByteArray(false)),
                    "Static-MONO complete source/program/selector/property/native-field replay differs");
                RequirePreserved(replay.Report.StageConversions.Count == report.StageConversions.Count
                    && replay.Report.StageConversions.Zip(report.StageConversions, SameStage).All(same => same),
                    "Static-MONO complete stage evidence differs from its converter replay");
                var requirements = report.RuntimeRequirements.Where(requirement => requirement != own).ToArray();
                RequirePreserved(requirements.Length == replay.Report.RuntimeRequirements.Count
                    && requirements.Zip(replay.Report.RuntimeRequirements, SameRequirement).All(same => same),
                    "Static-MONO complete runtime obligations differ from their exact replay");
                var occurrences = new List<StructuralShaderStageOccurrence>();
                var originals = new HashSet<int>(); var added = new HashSet<int>();
                var sourcePasses = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                for (int passIndex = 0; passIndex < sourcePasses.Count; passIndex++)
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Field(sourcePasses[passIndex], stage), "m_SubPrograms");
                    var before = records.Select((record, index) => new { record, index })
                        .Where(item => Number(item.record, "m_BlobIndex") < report.OriginalProgramCount).ToArray();
                    var after = records.Select((record, index) => new { record, index })
                        .Where(item => Number(item.record, "m_BlobIndex") >= report.OriginalProgramCount).ToArray();
                    RequirePreserved(before.Length > 0 && before.Length == after.Length,
                        "Static-MONO original/appended stage occurrence coverage differs");
                    for (int index = 0; index < before.Length; index++)
                    {
                        int original = checked((int)Number(before[index].record, "m_BlobIndex"));
                        int output = checked((int)Number(after[index].record, "m_BlobIndex"));
                        var conversion = report.StageConversions[output - report.OriginalProgramCount];
                        RequirePreserved(original >= 0 && original < report.OriginalProgramCount && added.Add(output)
                            && conversion.OriginalProgramIndex == original && conversion.Stage == (stage == "progVertex" ? "Vertex" : "Fragment")
                            && conversion.StereoInstancing == !string.Equals(roleRequirements[passIndex].BindingName, "ShadowCaster", StringComparison.OrdinalIgnoreCase),
                            "Static-MONO original/appended occurrence differs from its exact report association");
                        originals.Add(original);
                        occurrences.Add(new StructuralShaderStageOccurrence(0, passIndex, conversion.Stage, conversion.StereoInstancing,
                            original, output, before[index].index, after[index].index, before[index].record.WriteToByteArray(false),
                            after[index].record.WriteToByteArray(false), System.Array.Empty<RuntimeBufferPlan>()));
                    }
                }
                RequirePreserved(originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))
                    && added.SetEquals(Enumerable.Range(report.OriginalProgramCount, programs.Length - report.OriginalProgramCount)),
                    "Static-MONO camera does not cover every original and appended physical program");
                var projected = source.Clone(); var privateForm = Field(projected, "m_ParsedForm");
                var primary = Items(privateForm, "m_SubShaders")[0];
                ReplaceArray(Array(Field(primary, "m_Passes")), new List<AssetTypeValueField> { Items(primary, "m_Passes")[0] });
                string privateName = "Hidden/ShaderConversion/StaticMonoCamera/" + Hash(source.WriteToByteArray(false));
                Field(projected, "m_Name").AsString = privateName; Field(privateForm, "m_Name").AsString = privateName;
                Field(privateForm, "m_FallbackName").AsString = "";
                ReplaceArray(Array(Field(projected, "m_Dependencies")), new List<AssetTypeValueField>());
                ReplaceArray(Array(Field(privateForm, "m_Dependencies")), new List<AssetTypeValueField>());
                var privatePrograms = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(privatePrograms.Count == programs.Length && privatePrograms.Zip(programs,
                    (left, right) => left.SequenceEqual(right)).All(same => same),
                    "Static-MONO camera projection changed an original or appended executable");
                return new StaticMonoCameraRoleProof(source, projected, report, authored, reconstructed, occurrences.ToArray());
            }
            catch (UnsupportedProgramException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new System.IO.InvalidDataException(failure.Message, failure); }
        }

        private static bool SameRequirement(ShaderRuntimeRequirement actual, ShaderRuntimeRequirement expected)
            => NativeDescriptorsOnly(actual, false) && actual.Kind == expected.Kind && actual.BindingName == expected.BindingName
                && actual.Detail == expected.Detail && actual.SubShaderIndex == expected.SubShaderIndex && actual.PassIndex == expected.PassIndex
                && SameNativeBuffer(actual.NativeBuffer, expected.NativeBuffer)
                && (actual.NativeTexture == null ? expected.NativeTexture == null : expected.NativeTexture != null
                    && actual.NativeTexture.BindingName == expected.NativeTexture.BindingName
                    && actual.NativeTexture.TextureDimension == expected.NativeTexture.TextureDimension
                    && actual.NativeTexture.RequiredValue == expected.NativeTexture.RequiredValue);

        private static bool SameNativeBuffer(RuntimeNativeBufferPlan actual, RuntimeNativeBufferPlan expected)
            => actual == null ? expected == null : expected != null && actual.SourceBufferName == expected.SourceBufferName
                && actual.ByteSize == expected.ByteSize && actual.LayoutId == expected.LayoutId
                && actual.Members.Count == expected.Members.Count && actual.Members.Zip(expected.Members, (left, right) =>
                    left.IsMaterialProperty == right.IsMaterialProperty && left.RequiredValue == right.RequiredValue
                    && left.Parameter.Semantic == right.Parameter.Semantic && left.Parameter.ByteOffset == right.Parameter.ByteOffset
                    && left.Parameter.ComponentCount == right.Parameter.ComponentCount && left.Parameter.MatrixRows == right.Parameter.MatrixRows
                    && left.Parameter.ArrayCount == right.Parameter.ArrayCount && left.Parameter.NumericType == right.Parameter.NumericType).All(same => same);

        private static bool NativeDescriptorsOnly(ShaderRuntimeRequirement value, bool authored)
            => value.DependencyClosure == null && value.ParsedDependencies == null && value.AuthoredTimeOriginalDraw == null
                && value.ObjectInstancing == null && value.InstanceStage == null && value.OriginalSpsSource == null
                && value.OriginalEmptyPass == null && value.OriginalNamedFallback == null && value.OriginalInstanceSource == null
                && value.OriginalMonoInstanceBank == null && value.NativeMonoCohort == null && value.UserUniform == null
                && value.StructuralInlineSampler == null && value.StereoSourceCopy == null
                && (value.AuthoredSubshaderSelection != null) == authored && value.StereoModeSelection == null
                && value.ObjectInstancingSelection == null && value.OriginalTessellationSource == null && value.Original2021Source == null
                && value.Unity2021MonoSource == null && value.Unity2021PipelineSource == null && value.OriginalStaticStereoSource == null
                && value.OriginalSpiSource == null && value.OriginalBuiltinMultiview == null;

        private static bool SameStage(StageConversionReport left, StageConversionReport right)
            => left != null && right != null && left.Stage == right.Stage && left.VersionToken == right.VersionToken
                && left.StereoInstancing == right.StereoInstancing && left.OriginalInstructionCount == right.OriginalInstructionCount
                && left.UnchangedOriginalInstructionCount == right.UnchangedOriginalInstructionCount
                && left.InsertedInstructionCount == right.InsertedInstructionCount && left.EyeInputRegister == right.EyeInputRegister
                && left.EyeOutputRegister == right.EyeOutputRegister && left.EyeReadCount == right.EyeReadCount
                && left.IdentityScaleOffsetReadCount == right.IdentityScaleOffsetReadCount && left.StereoTextureSampleCount == right.StereoTextureSampleCount
                && left.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer == right.RequiresVpAndRtArrayIndexFromAnyShaderFeedingRasterizer
                && left.UsesFragmentDiscard == right.UsesFragmentDiscard && left.WritesFragmentDepth == right.WritesFragmentDepth
                && left.OriginalProgramIndex == right.OriginalProgramIndex && left.OriginalProgramSha256 == right.OriginalProgramSha256
                && left.OutputProgramSha256 == right.OutputProgramSha256
                && left.ChangedOriginalInstructionOffsets.SequenceEqual(right.ChangedOriginalInstructionOffsets)
                && left.OriginalBufferViewReads == null && right.OriginalBufferViewReads == null
                && left.OriginalInputs != null && right.OriginalInputs != null && left.OriginalInputs.Count == right.OriginalInputs.Count
                && left.OriginalInputs.Zip(right.OriginalInputs, (a, b) => a.Semantic == b.Semantic && a.SemanticIndex == b.SemanticIndex
                    && a.SystemValue == b.SystemValue && a.ComponentType == b.ComponentType && a.Register == b.Register
                    && a.SignatureMask == b.SignatureMask && a.UsedMask == b.UsedMask && a.DeclaredMask == b.DeclaredMask
                    && a.ConsumedMask == b.ConsumedMask).All(same => same);

        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
