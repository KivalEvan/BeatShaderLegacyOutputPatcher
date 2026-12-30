using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Dormant declarations are retained. Native selection and execution scope remain mandatory runtime obligations.
    internal static class OriginalAuthoredSubshaderSelectionRule
    {
        private const string TagPrefix = "ShaderConversionAuthoredPrimary_";
        internal const string RequirementKind = "OriginalAuthoredSubshaderSelection";

        internal sealed class Context
        {
            private readonly AssetTypeValueField source;
            private readonly string version;
            private readonly byte[] roots, parsed, fallback;
            internal Context(AssetTypeValueField source, string version)
            {
                this.source = source; this.version = version;
                var form = Field(source, "m_ParsedForm");
                roots = Field(source, "m_Dependencies").WriteToByteArray(false);
                parsed = Field(form, "m_Dependencies").WriteToByteArray(false);
                fallback = Field(form, "m_FallbackName").WriteToByteArray(false);
            }
            internal void Validate(AssetTypeValueField candidate, string candidateVersion)
            {
                var form = Field(candidate, "m_ParsedForm");
                RequireValid(ReferenceEquals(source, candidate) && version == candidateVersion
                    && roots.SequenceEqual(Field(candidate, "m_Dependencies").WriteToByteArray(false))
                    && parsed.SequenceEqual(Field(form, "m_Dependencies").WriteToByteArray(false))
                    && fallback.SequenceEqual(Field(form, "m_FallbackName").WriteToByteArray(false)),
                    "Own-program context does not identify the current unchanged source declarations");
            }
        }

        internal static ShaderRewrite Patch(AssetTypeValueField original, string version, bool addTags,
            bool bigEndian, string sourceBundleSha256, string serializedMember, long shaderPathId,
            int externalCount, IReadOnlyDictionary<long, int> localClasses, Func<ISet<string>> reservedTagKeys, bool deferProgramTable = false)
        {
            RequireValid(original != null && localClasses != null && reservedTagKeys != null,
                "Authored primary conversion requires its current serialized-file owner context");
            RequireValid(sourceBundleSha256 != null && sourceBundleSha256.Length == 64 && serializedMember != null,
                "Authored primary conversion requires exact source/member identity");
            var form = Field(original, "m_ParsedForm");
            var roots = Items(original, "m_Dependencies");
            var parsed = Items(form, "m_Dependencies");
            string fallback = Text(form, "m_FallbackName");
            Require(roots.Count != 0 || parsed.Count != 0 || fallback.Length != 0,
                "Authored primary qualification requires retained dependency or fallback metadata");
            Require(parsed.Count == 0, "Authored primary conversion has no qualified parsed-dependency execution service");
            bool local = false, external = false;
            foreach (var pointer in roots)
            {
                long file = Number(pointer, "m_FileID"), path = Number(pointer, "m_PathID");
                RequireValid(file >= 0 && file <= externalCount && path != 0, "Malformed original Shader dependency PPtr");
                if (file == 0)
                {
                    RequireValid(localClasses.TryGetValue(path, out int type) && type == 48,
                        "Original Shader dependency is missing or is not class48 in this member");
                    local = true;
                }
                else external = true;
            }
            // A mixed list cannot be traversed as a local closure. Only the stored
            // primary passes are eligible here. All fallback pointers stay unresolved.
            Require(!local || external, "Authored primary conversion retains the existing dependency-first local closure route");
            var subs = Items(form, "m_SubShaders");
            Require(subs.Count > 0, "Authored source conversion requires an authored SubShader");
            RequireLimit(subs.Count <= 16, "Authored source SubShader limit exceeded");
            var schema = ShaderSerializationSchema.Read(original);
            int entrySize = schema.EntrySize;
            var layout = schema.IsPlayer ? null : ShaderProgramLayout.Read(original, entrySize, version);
            bool HasStage(AssetTypeValueField pass, string stage) => schema.IsPlayer
                ? Items(Field(pass, stage), "m_PlayerSubPrograms").Any(bucket => Array(bucket).Children.Count != 0)
                : layout.TargetRecords(pass, stage).Any();
            Require(!schema.IsPlayer || subs.Count == 1,
                "Authored-primary player conversion requires one complete authored SubShader.");
            var sourcePasses = new List<OriginalAuthoredShaderPassData>();
            int ordinaryPasses = 0;
            bool tessellatedSource = false;
            for (int subIndex = 0; subIndex < subs.Count; subIndex++)
            {
                var passes = Items(subs[subIndex], "m_Passes");
                Require(passes.Count > 0, "Authored source SubShader has no stored passes");
                RequireLimit(passes.Count <= 64, "Authored source pass limit exceeded");
                for (int passIndex = 0; passIndex < passes.Count; passIndex++)
                {
                    var pass = passes[passIndex];
                    int type = checked((int)Number(pass, "m_Type"));
                    string useName = Text(pass, "m_UseName"), textureName = Text(pass, "m_TextureName");
                    var stages = new List<string>();
                    if (type == 2)
                    {
                        if (!schema.IsPlayer) LegacyCapturePassProfile.RequireCapture(pass, entrySize);
                    }
                    else
                    {
                        Require(type == 0 && useName.Length == 0 && textureName.Length == 0,
                            "Authored source conversion excludes required UsePass or unknown pass code");
                        bool empty = !schema.IsPlayer && OriginalStoredPassPrograms.IsOrdinaryEmpty(pass, entrySize);
                        Require(empty || HasStage(pass, "progVertex") && HasStage(pass, "progFragment"),
                            "Authored source conversion requires complete stored V/F programs or exact absence in every stored stage/backend");
                        foreach (string stage in entrySize == 8 ? new[] { "progGeometry" } : new[] { "progGeometry", "progRayTracing" })
                            Require(!HasStage(pass, stage), "Authored source conversion excludes stage " + stage);
                        bool hull = HasStage(pass, "progHull"), domain = HasStage(pass, "progDomain");
                        Require(hull == domain && (!schema.IsPlayer || !hull),
                            "Authored tessellation source requires complete supported Hull and Domain stage trees");
                        if (!empty)
                        {
                            stages.Add("progVertex");
                            if (hull) { stages.Add("progHull"); stages.Add("progDomain"); tessellatedSource = true; }
                            stages.Add("progFragment"); ordinaryPasses++;
                        }
                    }
                    var state = Field(pass, "m_State");
                    var modes = Items(Field(state, "m_Tags"), "tags")
                        .Where(pair => Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(pair => Text(pair, "second")).ToArray();
                    RequireValid(modes.Length <= 1, "Duplicate source pass LightMode");
                    sourcePasses.Add(new OriginalAuthoredShaderPassData(subIndex, passIndex, type, Text(state, "m_Name"),
                        modes.Length == 0 ? "" : modes[0], useName, textureName, Hash(pass.WriteToByteArray(bigEndian)), stages));
                }
            }
            Require(ordinaryPasses > 0, "Authored source conversion has no complete stored executable pass");
            Require(!TagNames(original).Any(key => key.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase)),
                "Authored primary metadata is already present");

            byte[] originalBytes = original.WriteToByteArray(bigEndian);
            string originalHash = Hash(originalBytes);
            string tagName = TagPrefix + Hash(Encoding.UTF8.GetBytes(sourceBundleSha256 + "\n" + serializedMember + "\n"
                + shaderPathId.ToString(CultureInfo.InvariantCulture) + "\n" + originalHash));
            var tagValues = Enumerable.Range(0, subs.Count)
                .Select(index => index.ToString(CultureInfo.InvariantCulture) + ":" + originalHash).ToArray();
            var rootField = Field(original, "m_Dependencies");
            var parsedField = Field(form, "m_Dependencies");
            var fallbackField = Field(form, "m_FallbackName");
            byte[] rootBytes = rootField.WriteToByteArray(bigEndian), parsedBytes = parsedField.WriteToByteArray(bigEndian),
                fallbackBytes = fallbackField.WriteToByteArray(bigEndian);

            // Clear only the analysis copy so existing ABI/program rules can qualify every complete own pass.
            // Legacy dispatch creates a private rewrite before editing any passes.
            // Only the declarations cleared below need independent storage here.
            var candidate = schema.IsPlayer || tessellatedSource ? original.Clone()
                : CopyBranch(original, field => field == rootField ? field.Clone()
                    : field == form ? CopyBranch(form, child =>
                        child == parsedField || child == fallbackField ? child.Clone() : child)
                    : field);
            if (!tessellatedSource)
            {
                ReplaceArray(Array(Field(candidate, "m_Dependencies")), new List<AssetTypeValueField>());
                var analysisForm = Field(candidate, "m_ParsedForm");
                ReplaceArray(Array(Field(analysisForm, "m_Dependencies")), new List<AssetTypeValueField>());
                Field(analysisForm, "m_FallbackName").AsString = "";
            }
            ShaderRewrite rewrite;
            if (schema.IsPlayer)
                rewrite = Unity2021OriginalSourceRule.PatchStandalone(candidate, version, addTags);
            else if (tessellatedSource)
            {
                // The complete existing VS/HS/DS/PS proof retains every source role
                // and leaves native dispatch/resources explicitly unadmitted.
                rewrite = OriginalTessellationSourceRule.PatchOwnPrograms(candidate, version, addTags, new Context(candidate, version));
            }
            else try { rewrite = LegacyUnlitRule.Patch(candidate, version, addTags, deferProgramTable); }
            catch (UnsupportedShaderException analysisRejection)
            {
                // Some existing profiles qualify the original declaration shape. Keep it visible
                // while the same source-bound context defers only native dependency execution.
                candidate = StructuralShaderRule.CopyCandidate(original);
                try { rewrite = StructuralShaderRule.PatchOwnPrograms(candidate, version, addTags, new Context(candidate, version), deferProgramTable); }
                catch (UnsupportedShaderException originalRejection)
                {
                    bool procedural = subs.SelectMany(sub => Items(sub, "m_Passes"))
                        .Any(pass => LegacyUnlitRule.HasProceduralInstancingVariant(pass));
                    if (procedural)
                    {
                        candidate = original.Clone();
                        try { rewrite = OriginalProceduralSourceRule.PatchOwnPrograms(candidate, version, addTags, new Context(candidate, version)); }
                        catch (UnsupportedShaderException proceduralRejection)
                        {
                            throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("standalone own programs", analysisRejection),
                                new ShaderRuleAttempt("declared own programs", originalRejection),
                                new ShaderRuleAttempt("original procedural own programs", proceduralRejection));
                        }
                    }
                    else
                    {
                        if (!StructuralShaderRule.HasOriginalObjectInstancingLabel(original))
                            throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("standalone own programs", analysisRejection),
                                new ShaderRuleAttempt("declared own programs", originalRejection));
                        candidate = StructuralShaderRule.CopyCandidate(original);
                        try { rewrite = StructuralShaderRule.PatchOwnProgramsRetainingObjectInstancing(candidate, version, addTags, new Context(candidate, version), deferProgramTable); }
                        catch (UnsupportedShaderException instanceSelectionRejection)
                        {
                            throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("standalone own programs", analysisRejection),
                                new ShaderRuleAttempt("declared own programs", originalRejection),
                                new ShaderRuleAttempt("retained object-instancing own programs", instanceSelectionRejection));
                        }
                    }
                }
            }
            var candidateForm = Field(candidate, "m_ParsedForm");
            RestoreField(candidate, "m_Dependencies", rootField);
            RestoreField(candidateForm, "m_Dependencies", parsedField);
            RestoreField(candidateForm, "m_FallbackName", fallbackField);
            RequirePreserved(Field(candidate, "m_Dependencies").WriteToByteArray(bigEndian).SequenceEqual(rootBytes)
                && Field(candidateForm, "m_Dependencies").WriteToByteArray(bigEndian).SequenceEqual(parsedBytes)
                && Field(candidateForm, "m_FallbackName").WriteToByteArray(bigEndian).SequenceEqual(fallbackBytes),
                "Authored primary conversion changed retained dependency or fallback declarations");
            var derivedSub = Items(candidateForm, "m_SubShaders");
            RequirePreserved(derivedSub.Count == subs.Count, "Authored source conversion changed the authored SubShader count");
            for (int subIndex = 0; subIndex < subs.Count; subIndex++)
                RequirePreserved(Items(derivedSub[subIndex], "m_Passes").Count == Items(subs[subIndex], "m_Passes").Count,
                    "Authored source conversion changed the complete source pass layout");
            foreach (var sourcePass in sourcePasses)
            {
                var derivedPass = Items(derivedSub[sourcePass.SubShaderIndex], "m_Passes")[sourcePass.PassIndex];
                RequirePreserved(Number(derivedPass, "m_Type") == sourcePass.SerializedType
                    && Text(derivedPass, "m_UseName") == sourcePass.UseName
                    && Text(derivedPass, "m_TextureName") == sourcePass.TextureName
                    && Text(Field(derivedPass, "m_State"), "m_Name") == sourcePass.Name,
                    "Authored source conversion changed ordered source pass identity");
                if (sourcePass.SerializedType == 2)
                {
                    RequirePreserved(Hash(derivedPass.WriteToByteArray(bigEndian)) == sourcePass.SourcePassSha256,
                        "Authored source conversion changed a stored capture record");
                    bool named = sourcePass.TextureName.Length != 0;
                    RequirePreserved(rewrite.Report.RuntimeRequirements.Any(requirement =>
                        requirement.SubShaderIndex == sourcePass.SubShaderIndex && requirement.PassIndex == sourcePass.PassIndex
                        && (requirement.Kind == "UnadmittedOriginalSpsCapture" || requirement.Kind == "UnadmittedOriginalSpiCapture"
                            ? requirement.BindingName == sourcePass.TextureName
                            : requirement.BindingName == (named ? sourcePass.TextureName : "_GrabTexture")
                                && (named ? requirement.Kind == "NamedGrabPass"
                                    : requirement.Kind == "PerObjectGrabPass" || requirement.Kind == "OriginalPerObjectPackedCapture"
                                        || requirement.Kind == "OriginalFresnelPerObjectPackedCapture"
                                        || requirement.Kind == "TypedMonoArrayCapture" && sourcePass.SubShaderIndex == 0
                                            && sourcePass.PassIndex == 0 && requirement.NativeTexture?.BindingName == "_GrabTexture"
                                            && requirement.NativeTexture.TextureDimension == 5))),
                        "Authored source conversion lost its original capture runtime obligation");
                }
                else if (sourcePass.StoredStages.Count == 0)
                {
                    RequirePreserved(Hash(derivedPass.WriteToByteArray(bigEndian)) == sourcePass.SourcePassSha256,
                        "Authored source conversion changed an original programless pass");
                    RequirePreserved(rewrite.Report.RuntimeRequirements.Any(requirement =>
                        (requirement.Kind == "UnadmittedOriginalEmptyPass" || requirement.Kind == "UnadmittedOriginalProceduralProgramlessPass")
                        && requirement.SubShaderIndex == sourcePass.SubShaderIndex && requirement.PassIndex == sourcePass.PassIndex
                        && requirement.OriginalEmptyPass != null
                        && requirement.OriginalEmptyPass.ProgramMask == Number(derivedPass, "m_ProgramMask")
                        && requirement.OriginalEmptyPass.MetadataSha256 == Hash(derivedPass.WriteToByteArray(false))),
                        "Authored source conversion lost its typed programless-pass selection obligation");
                }
            }
            var existingTags = reservedTagKeys();
            Require(!existingTags.Any(key => string.Equals(key, tagName, StringComparison.OrdinalIgnoreCase)), "Authored primary key collides with an existing Shader or Material override tag");
            for (int subIndex = 0; subIndex < derivedSub.Count; subIndex++)
                AppendPair(Array(Field(Field(derivedSub[subIndex], "m_Tags"), "tags")), tagName, tagValues[subIndex]);
            RequirePreserved(original.WriteToByteArray(bigEndian).SequenceEqual(originalBytes),
                "Authored primary conversion mutated its source tree");

            var data = new OriginalAuthoredSubshaderSelectionData(originalHash, tagName, tagValues, Hash(rootBytes), Hash(parsedBytes),
                fallback, Field(form, "m_DisableNoSubshadersMessage").AsBool, roots.Count, sourcePasses);
            var requirement = new ShaderRuntimeRequirement(RequirementKind, tagName,
                "Every authored SubShader and pass remains retained; complete stored program cohorts have their own conversion and explicit runtime obligations. "
                + "Programless ordinary passes retain their exact bytes and separate unmet native selection/execution obligations; no executable is recovered for them. "
                + "Dependency PPtrs, fallback literal and warning flag are not resolved or made executable by that conversion. "
                + "Before exposing each owned renderer, require exact native selection and ordered pass/resource execution proof. "
                + "The current ordinary adapter admits only its independently checked single-SubShader/single-VF color subset; "
                + "all additional authored roles remain unfulfilled. Reject fallback/private-tag ambiguity or source identity loss. "
                + "Revalidate before camera culling and every service frame. This does not resolve dependencies or permit inherited shadow, "
                + "depth, alternate-camera, baking, parsed-dependency or fallback execution. Such execution must be excluded by an exact owned "
                + "native scope or remain blocked. Other material, pass and input requirements are unchanged.", 0, 0)
                { AuthoredSubshaderSelection = data };
            var report = rewrite.Report;
            rewrite.Report = new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans,
                report.RuntimeRequirements.Concat(new[] { requirement }).ToList().AsReadOnly(), report.MonoToSpi,
                report.StructuralStageOccurrences);
            existingTags.Add(tagName);
            original.Children = candidate.Children;
            original.Value = candidate.Value;
            return rewrite;
        }

        internal static AssetTypeValueField VerifyAndRemovePlayerSelectionTag(AssetTypeValueField before,
            AssetTypeValueField after, OriginalAuthoredSubshaderSelectionData selection, bool bigEndian)
        {
            RequirePreserved(selection.SourceShaderSha256 == Hash(before.WriteToByteArray(bigEndian)),
                "Player authored-primary selection differs from its preserved source Shader");
            return VerifyPlayerSelectionMetadataAndRemoveTag(before, after, selection, bigEndian);
        }

        // Runtime reconstructs the retained table entries, without the historical compressed representation.
        internal static AssetTypeValueField VerifyPlayerSelectionMetadataAndRemoveTag(AssetTypeValueField before,
            AssetTypeValueField after, OriginalAuthoredSubshaderSelectionData selection, bool bigEndian)
        {
            var form = Field(before, "m_ParsedForm");
            RequirePreserved(selection.AuthoredSubshaderCount == 1
                && selection.SourceShaderSha256?.Length == 64 && selection.SourceShaderSha256.All(Uri.IsHexDigit)
                && selection.DependenciesSha256 == Hash(Field(before, "m_Dependencies").WriteToByteArray(bigEndian))
                && selection.ParsedDependenciesSha256 == Hash(Field(form, "m_Dependencies").WriteToByteArray(bigEndian))
                && selection.DependencyRootCount == Items(before, "m_Dependencies").Count
                && selection.FallbackName == Text(form, "m_FallbackName")
                && selection.DisableNoSubshadersMessage == Field(form, "m_DisableNoSubshadersMessage").AsBool
                && selection.TagName.StartsWith(TagPrefix, StringComparison.Ordinal)
                && selection.TagValues.Count == 1 && selection.TagValue == "0:" + selection.SourceShaderSha256,
                "Player authored-primary selection differs from its preserved source declarations");
            var originalSubshaders = Items(form, "m_SubShaders");
            RequirePreserved(originalSubshaders.Count == 1, "Player authored-primary source SubShader count differs");
            var originalPasses = Items(originalSubshaders[0], "m_Passes");
            RequirePreserved(originalPasses.Count == selection.AuthoredPasses.Count
                && selection.AuthoredPassLightModes.SequenceEqual(selection.AuthoredPasses.Select(pass => pass.LightMode)),
                "Player authored-primary source pass count or routing differs");
            for (int passIndex = 0; passIndex < originalPasses.Count; passIndex++)
            {
                var pass = originalPasses[passIndex];
                var witness = selection.AuthoredPasses[passIndex];
                var state = Field(pass, "m_State");
                var modes = Items(Field(state, "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                RequirePreserved(witness.SubShaderIndex == 0 && witness.PassIndex == passIndex
                    && witness.SerializedType == Number(pass, "m_Type")
                    && witness.Name == Text(state, "m_Name") && witness.UseName == Text(pass, "m_UseName")
                    && witness.TextureName == Text(pass, "m_TextureName") && modes.Length <= 1
                    && witness.LightMode == (modes.Length == 0 ? "" : Text(modes[0], "second"))
                    && (witness.SerializedType == 2 && witness.StoredStages.Count == 0
                        || witness.SerializedType == 0 && witness.StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" }))
                    && witness.SourcePassSha256 == Hash(pass.WriteToByteArray(bigEndian)),
                    "Player authored-primary selection differs from its preserved source pass");
            }
            var normalized = after.Clone();
            var subshaders = Items(Field(normalized, "m_ParsedForm"), "m_SubShaders");
            RequirePreserved(subshaders.Count == 1, "Player authored-primary output SubShader count differs");
            var tags = Array(Field(Field(subshaders[0], "m_Tags"), "tags")).Children;
            RequirePreserved(tags.Count(tag => Text(tag, "first").Equals(selection.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                && Text(tags[tags.Count - 1], "first") == selection.TagName
                && Text(tags[tags.Count - 1], "second") == selection.TagValue,
                "Player authored-primary output lost its exact appended tag");
            tags.RemoveAt(tags.Count - 1);
            return normalized;
        }

        private static void RestoreField(AssetTypeValueField owner, string name, AssetTypeValueField source)
        {
            int index = owner.Children.FindIndex(child => child.FieldName == name);
            RequireValid(index >= 0, "Missing retained authored primary field " + name);
            owner.Children[index] = source.Clone();
        }

        private static IEnumerable<string> TagNames(AssetTypeValueField tree)
        {
            foreach (var sub in Items(Field(tree, "m_ParsedForm"), "m_SubShaders"))
            {
                foreach (var pair in Items(Field(sub, "m_Tags"), "tags")) yield return Text(pair, "first");
                foreach (var pass in Items(sub, "m_Passes"))
                    foreach (var pair in Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")) yield return Text(pair, "first");
            }
        }

        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
