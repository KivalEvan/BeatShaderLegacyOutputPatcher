using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>A source-replayed private ForwardBase projection whose lighting selectors have no observable effect.</summary>
    /// <remarks>This supplies no native material values, integer-loop safety, runtime producer or whole-report admission.
    /// The complete original Shader and report keep every source role, fallback and dependency. Only the separate private one-pass copy
    /// drops fallback/dependency links so its authenticated own ForwardBase program has explicit camera-primary authority.</remarks>
    public sealed class StructuralMaterialCameraRoleProof
    {
        private static readonly HashSet<string> ReducedEngineSelectors = new HashSet<string>(new[] {
            "LIGHTPROBE_SH", "VERTEXLIGHT_ON", "SHADOWS_SCREEN" }, StringComparer.Ordinal);
        private static readonly HashSet<string> UnsupportedDispatch = new HashSet<string>(new[] {
            "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT", "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON",
            "LIGHTMAP_SHADOW_MIXING", "SHADOWS_SHADOWMASK", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SOFT",
            "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON", "STEREO_MULTIVIEW_ON" }, StringComparer.Ordinal);
        private readonly PreparedShaderTreeSnapshot source, projected;
        private readonly string version;
        private readonly OriginalAuthoredSubshaderSelectionData authoredPrimary;
        private readonly HashSet<Tuple<int, int>> pairs;
        private readonly int[] selectedVertices, selectedFragments;
        private readonly int[] primaryFamily;
        private StructuralMaterialCameraRoleProof(SourceReplay replay, AssetTypeValueField projected,
            ShaderConversionReport report, string version, OriginalAuthoredSubshaderSelectionData authoredPrimary,
            int pass, StructuralShaderStageOccurrence[] selected,
            IEnumerable<Tuple<int, int>> pairs, RuntimeBufferPlan[] plans, int equivalentCount, RuntimeNativeBufferPlan authoredMaterialGlobals, int[] primaryFamily)
        {
            var source = replay.Tree;
            this.source = replay.Snapshot; this.projected = new PreparedShaderTreeSnapshot(projected);
            this.version = version; this.authoredPrimary = authoredPrimary;
            Report = report; SourcePassIndex = pass; this.primaryFamily = primaryFamily == null ? null : (int[])primaryFamily.Clone();
            this.pairs = new HashSet<Tuple<int, int>>(pairs);
            selectedVertices = selected.Where(item => item.Stage == "Vertex").Select(item => item.AddedProgramIndex).ToArray();
            selectedFragments = selected.Where(item => item.Stage == "Fragment").Select(item => item.AddedProgramIndex).ToArray();
            SourceShaderSha256 = this.source.Sha256; PrivateShaderSha256 = this.projected.Sha256;
            SourceRoleSha256 = System.Array.AsReadOnly(Items(Field(source, "m_ParsedForm"), "m_SubShaders")
                .SelectMany(sub => Items(sub, "m_Passes")).Select(role => Hash(role.WriteToByteArray(false))).ToArray());
            var roles = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            SourcePassNames = System.Array.AsReadOnly(roles.Select(role => Text(Field(role, "m_State"), "m_Name")).ToArray());
            var tags = roles.Select(role => Items(Field(Field(role, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray()).ToArray();
            Require(tags.All(passTags => passTags.Length <= 1), "Material camera source has an ambiguous LightMode tag");
            SourceLightModeTagNames = System.Array.AsReadOnly(tags.Select(passTags => passTags.Length == 0
                ? "LightMode" : Text(passTags[0], "first")).ToArray());
            SourceLightModes = System.Array.AsReadOnly(tags.Select(passTags => passTags.Length == 0
                ? "" : Text(passTags[0], "second")).ToArray());
            SelectedBufferPlans = System.Array.AsReadOnly(plans); RetainedRequirements = System.Array.AsReadOnly(report.RuntimeRequirements.ToArray());
            EquivalentEngineOccurrenceCount = equivalentCount;
            AuthoredMaterialGlobals = authoredMaterialGlobals;
        }
        /// <summary>Complete structural conversion report retained by the private camera proof.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Zero-based pass index in the complete source subshader, before projection.</summary>
        public int SourcePassIndex { get; }
        /// <summary>Exact source-bound primary witness used only by this private one-pass camera projection.</summary>
        /// <remarks>The complete original Shader, authored roles, fallback, dependencies and runtime requirements stay unchanged and unadmitted.</remarks>
        internal OriginalAuthoredSubshaderSelectionData AuthoredPrimarySelection => authoredPrimary;
        /// <summary>SHA-256 of the complete converted Shader supplied for source replay.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the complete private one-pass camera Shader.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>All actual complete source-converted role hashes, including every unscheduled role.</summary>
        public IReadOnlyList<string> SourceRoleSha256 { get; }
        /// <summary>Serialized pass names of the complete source in pass order.</summary>
        public IReadOnlyList<string> SourcePassNames { get; }
        /// <summary>Stored spelling of each LightMode key. An absent key uses the canonical spelling LightMode.</summary>
        public IReadOnlyList<string> SourceLightModeTagNames { get; }
        /// <summary>Stored LightMode values in source pass order. A pass without the tag has an empty value.</summary>
        public IReadOnlyList<string> SourceLightModes { get; }
        /// <summary>Reported aliases actually declared by selected appended records; producer ownership is still required.</summary>
        public IReadOnlyList<RuntimeBufferPlan> SelectedBufferPlans { get; }
        /// <summary>Exact compatible union of canonical $Globals fields wholly owned by authored Material properties, or null when an external-field descriptor is still required.</summary>
        /// <remarks>This untouched native group is populated by Unity's original Material/renderer property resolution. It authorizes no custom buffer upload, inferred values, padding defaults or whole-report admission.</remarks>
        public RuntimeNativeBufferPlan AuthoredMaterialGlobals { get; }
        /// <summary>Every unchanged original requirement instance, without a fulfilled or reduced report.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> RetainedRequirements { get; }
        /// <summary>Number of qualified SPS-source vertex and fragment occurrences before reducing to the selected camera cohorts.</summary>
        public int EquivalentEngineOccurrenceCount { get; }
        /// <summary>Always false. Native selection and buffer ownership must be checked separately.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent mutable copy of the private one-pass camera Shader.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.CopyTree();
        /// <summary>Checks whether an added D3D11 vertex program-table index is in the selected camera set.</summary>
        /// <param name="index">Zero-based index in the converted D3D11 program table.</param>
        public bool ContainsVertexProgram(int index) => selectedVertices.Contains(index);
        /// <summary>Checks whether an added D3D11 fragment program-table index is in the selected camera set.</summary>
        /// <param name="index">Zero-based index in the converted D3D11 program table.</param>
        public bool ContainsFragmentProgram(int index) => selectedFragments.Contains(index);
        /// <summary>Checks that two added program indices form one authenticated vertex and fragment cohort.</summary>
        /// <param name="vertex">Zero-based index of the selected vertex program in the converted D3D11 table.</param>
        /// <param name="fragment">Zero-based index of the selected fragment program in the converted D3D11 table.</param>
        /// <exception cref="System.IO.InvalidDataException">The indices do not form an authenticated pair.</exception>
        public void ValidateSelection(int vertex, int fragment)
        {
            if (!pairs.Contains(Tuple.Create(vertex, fragment)))
                throw new System.IO.InvalidDataException("Material-camera stages are not one exact source-paired cohort.");
        }

        /// <summary>Authenticates a structurally converted source pass and creates a private single-pass material camera projection.</summary>
        /// <param name="converted">Complete converted Shader tree, including its original stage records.</param>
        /// <param name="report">Structural conversion report for the supplied tree.</param>
        /// <param name="version">Unity version stored with the source Shader.</param>
        /// <param name="passIndex">Zero-based index of the authored ForwardBase pass in the source subshader.</param>
        /// <exception cref="NotSupportedException">The source layout or stage cohorts are outside this route.</exception>
        /// <exception cref="System.IO.InvalidDataException">The source fails preservation validation.</exception>
        public static StructuralMaterialCameraRoleProof Create(AssetTypeValueField converted, ShaderConversionReport report,
            string version, int passIndex) => CreateCore(converted, report, version, passIndex, null);

        internal static StructuralMaterialCameraRoleProof[] CreateCompleteFamily(AssetTypeValueField converted,
            ShaderConversionReport report, string version, int[] family)
        {
            // Only the projected clones are mutated. Keep the replay local to this ordered build.
            SourceReplay replay = null;
            var roles = new StructuralMaterialCameraRoleProof[family.Length];
            for (int index = 0; index < roles.Length; index++)
                roles[index] = CreateCore(converted, report, version, family[index], family, ref replay);
            return roles;
        }

        private sealed class SourceReplay
        {
            internal readonly AssetTypeValueField Tree;
            internal readonly ShaderSerializationSchema Schema;
            internal readonly byte[][] Programs;
            private PreparedShaderTreeSnapshot snapshot;
            internal PreparedShaderTreeSnapshot Snapshot => snapshot ?? (snapshot = new PreparedShaderTreeSnapshot(Tree));

            internal SourceReplay(AssetTypeValueField converted, ShaderConversionReport report, string version)
            {
                Tree = converted.Clone();
                Schema = ShaderSerializationSchema.Read(Tree);
                Require(!Schema.IsPlayer, "Material camera requires complete editor-schema structural source");
                Programs = ShaderProgramLayout.Read(Tree, Schema.EntrySize, version, true).TargetPrograms.ToArray();
                CurrentUrpForwardAdapterProof.VerifyStructuralReplay(Tree, report, version, Programs);
            }
        }

        private static StructuralMaterialCameraRoleProof CreateCore(AssetTypeValueField converted, ShaderConversionReport report,
            string version, int passIndex, int[] primaryFamily)
        {
            SourceReplay replay = null;
            return CreateCore(converted, report, version, passIndex, primaryFamily, ref replay);
        }

        private static StructuralMaterialCameraRoleProof CreateCore(AssetTypeValueField converted, ShaderConversionReport report,
            string version, int passIndex, int[] primaryFamily, ref SourceReplay replay)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                if (replay == null) replay = new SourceReplay(converted, report, version);
                var source = replay.Tree;
                var schema = replay.Schema;
                var programs = replay.Programs;
                var authoredRequirements = report.RuntimeRequirements
                    .Where(requirement => requirement.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind).ToArray();
                Require(authoredRequirements.Length <= 1, "Material camera has ambiguous original authored-primary provenance");
                var sourceForm = Field(source, "m_ParsedForm");
                bool needsPrimary = !string.IsNullOrEmpty(Text(sourceForm, "m_FallbackName"))
                    || Items(source, "m_Dependencies").Count != 0 || Items(sourceForm, "m_Dependencies").Count != 0;
                var authoredPrimary = needsPrimary ? authoredRequirements.SingleOrDefault()?.AuthoredSubshaderSelection : null;
                if (authoredPrimary != null)
                {
                    Require(primaryFamily == null ? passIndex == 0 : primaryFamily.Contains(passIndex),
                        "Authored primary camera authority requires its exact complete primary family");
                    ValidateAuthoredPrimary(source, report, authoredPrimary, primaryFamily);
                }
                var subs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Material camera requires its exact sole authored source SubShader");
                if (authoredPrimary == null)
                    Require(string.IsNullOrEmpty(Text(sourceForm, "m_FallbackName"))
                        && Items(source, "m_Dependencies").Count == 0 && Items(sourceForm, "m_Dependencies").Count == 0,
                        "Material camera requires separate native primary authority before a fallback/dependency can participate");
                var passes = Items(subs[0], "m_Passes");
                if (primaryFamily != null)
                {
                    int[] actualPrimaries = passes.Select((role, index) => new { role, index }).Where(item =>
                        Number(item.role, "m_Type") == 0 && Items(Field(Field(item.role, "m_State"), "m_Tags"), "tags")
                            .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                            .Select(tag => Text(tag, "second").ToUpperInvariant()).SequenceEqual(new[] { "FORWARDBASE" }))
                        .Select(item => item.index).ToArray();
                    Require(primaryFamily.Length >= 2 && primaryFamily.Length <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount
                        && primaryFamily.SequenceEqual(primaryFamily.Distinct().OrderBy(index => index))
                        && actualPrimaries.SequenceEqual(primaryFamily) && primaryFamily.Contains(passIndex),
                        "Material camera requires the exact complete ordered local ForwardBase family");
                    foreach (int primary in primaryFamily)
                    foreach (string kind in new[] { "PassRouting", "PassScheduling" })
                        Require(report.RuntimeRequirements.Count(requirement => requirement.Kind == kind
                            && requirement.SubShaderIndex == 0 && requirement.PassIndex == primary
                            && requirement.BindingName.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1,
                            "Material camera family lacks an exact source routing/scheduling occurrence");
                }
                string[] unsupportedStages = { "progGeometry", "progHull", "progDomain", "progRayTracing" };
                Require(passIndex >= 0 && passIndex < passes.Count, "Material camera pass is outside complete source");
                for (int at = 0; at < passes.Count; at++)
                {
                    var role = passes[at]; var modes = Items(Field(Field(role, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Text(tag, "second").ToUpperInvariant()).ToArray();
                    bool ordinary = Number(role, "m_Type") == 0 && !ShaderSerializationSchema.ProceduralInstancing(role)
                        && unsupportedStages.Where(stage => role.Children.Any(field => field.FieldName == stage))
                            .All(stage => Items(Field(role, stage), "m_SubPrograms").Count == 0);
                    bool onePrimary = (primaryFamily == null ? at == passIndex : primaryFamily.Contains(at))
                        ? modes.Length == 1 && modes[0] == "FORWARDBASE" : !modes.Contains("FORWARDBASE");
                    bool knownRole = modes.Length == 1 && new[] { "FORWARDBASE", "FORWARDADD", "PREPASSBASE", "PREPASSFINAL", "DEFERRED" }.Contains(modes[0]);
                    if (modes.Length == 1)
                    {
                        if (modes[0] == "META") knownRole = report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyMetaPassProducer"
                            && requirement.SubShaderIndex == 0 && requirement.PassIndex == at);
                        if (authoredPrimary != null && modes[0] == "SHADOWCASTER") knownRole = report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyShadowCaster"
                            && requirement.SubShaderIndex == 0 && requirement.PassIndex == at
                            && requirement.BindingName.Equals(modes[0], StringComparison.OrdinalIgnoreCase));
                    }
                    bool supportedRole = ordinary && onePrimary && knownRole;
                    Require(supportedRole,
                        "Material camera cannot account for an ambiguous primary or unsupported source role");
                }
                var pass = passes[passIndex];
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long index) => names[index];
                var all = report.StructuralStageOccurrences.Stages.Where(item => item.SubShaderIndex == 0 && item.PassIndex == passIndex
                    && item.StereoInstancing && (item.Stage == "Vertex" || item.Stage == "Fragment")).ToArray();
                AssetTypeValueField Record(StructuralShaderStageOccurrence item, bool added = false)
                    => Items(Field(pass, item.Stage == "Vertex" ? "progVertex" : "progFragment"), "m_SubPrograms")
                        [added ? item.AddedRecordIndex : item.OriginalRecordIndex];
                string[] Keys(StructuralShaderStageOccurrence item, string field = null)
                    => Record(item).Children.Where(child => field == null
                        ? new[] { "m_KeywordIndices", "m_GlobalKeywordIndices", "m_LocalKeywordIndices" }.Contains(child.FieldName)
                        : child.FieldName == field).SelectMany(child => Items(Record(item), child.FieldName)).Select(Number).Select(Name).ToArray();
                all = all.Where(item => Keys(item).Contains("UNITY_SINGLE_PASS_STEREO")).ToArray();
                // Some ForwardBase families read the primary light vector without compiling
                // light selectors. Accept only a complete, replayed fragment-only direction bank.
                bool fixedMainLight = passes.Count == 1 && all.All(item => HasFixedMainLightLayout(item)
                    && !Keys(item).Any(key => key == "DIRECTIONAL" || ReducedEngineSelectors.Contains(key)));
                Require(all.Length != 0 && all.All(item => (fixedMainLight || Keys(item).Contains("DIRECTIONAL"))
                    && !Keys(item).Any(UnsupportedDispatch.Contains)),
                    "Material camera requires the complete ordinary directional SPS source family without another dispatch service");
                var selected = all.Where(item => !Keys(item).Any(ReducedEngineSelectors.Contains)).ToArray();
                Require(selected.Any(item => item.Stage == "Vertex") && selected.Any(item => item.Stage == "Fragment"),
                    "Material camera has no complete no-light/no-screen canonical source cohort");
                byte[] Code(StructuralShaderStageOccurrence item, bool added = false)
                    => UnityProgram.Parse(programs[added ? item.AddedProgramIndex : item.OriginalProgramIndex]).Dxbc;
                var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(sourceForm, "m_PropInfo"), "m_Props"), version);
                var externalTextures = new HashSet<string>(report.RuntimeRequirements.Where(requirement =>
                    requirement.NativeTexture != null || requirement.Kind == "CameraDepthTexture")
                    .Where(requirement => !requirement.SubShaderIndex.HasValue
                        || requirement.SubShaderIndex == 0 && requirement.PassIndex == passIndex)
                    .Select(requirement => requirement.BindingName), StringComparer.Ordinal);
                // These are authentic SPS source declarations, including optional
                // double-wide scale/offset fields. No original-SPI predicate is used.
                var layouts = all.ToDictionary(item => item, item => ReadSourceStage(Record(item), Name,
                    item.Stage == "Fragment", Code(item), properties, externalTextures));
                foreach (var item in all)
                    Require(SameResourceMetadata(layouts[item].ResourceMetadata, ReadMaterialTextures(Record(item, true), Name,
                        item.Stage == "Fragment", Code(item, true), properties, externalTextures)),
                        "Material camera changed an original texture or native sampler association in its added program");
                bool SameFeatures(StructuralShaderStageOccurrence first, StructuralShaderStageOccurrence second, bool reduced)
                {
                    if (Number(Record(first), "m_ShaderHardwareTier") != Number(Record(second), "m_ShaderHardwareTier")) return false;
                    foreach (string field in schema.EntrySize == 8 ? new[] { "m_KeywordIndices" } : new[] { "m_GlobalKeywordIndices", "m_LocalKeywordIndices" })
                    {
                        var common = new HashSet<string>(all.Where(item => item.Stage == first.Stage).SelectMany(item => Keys(item, field)), StringComparer.Ordinal);
                        common.IntersectWith(all.Where(item => item.Stage == second.Stage).SelectMany(item => Keys(item, field)));
                        string[] Shared(StructuralShaderStageOccurrence item) => Keys(item, field)
                            .Where(key => common.Contains(key) && (!reduced || !ReducedEngineSelectors.Contains(key)))
                            .OrderBy(key => key, StringComparer.Ordinal).ToArray();
                        if (!Shared(first).SequenceEqual(Shared(second))) return false;
                    }
                    return true;
                }
                var sourcePairs = all.Where(item => item.Stage == "Vertex").SelectMany(vertex => all
                    .Where(pixel => pixel.Stage == "Fragment" && SameFeatures(vertex, pixel, false)).Select(pixel => Tuple.Create(vertex, pixel))).ToArray();
                Require(all.All(item => sourcePairs.Any(pair => pair.Item1 == item || pair.Item2 == item)),
                    "Material-camera source stage has no complete exact feature/tier partner");
                foreach (var pair in sourcePairs)
                {
                    var linked = D3D11ProgramRetargeter.ValidateConsumedStageSignatureLink(Code(pair.Item1), Code(pair.Item2));
                    Require(linked.Success, "Material-camera SPS source link is unproved: " + string.Join("; ", linked.Diagnostics));
                }
                var pairs = sourcePairs.Where(pair => selected.Contains(pair.Item1) && selected.Contains(pair.Item2)).ToArray();
                Require(selected.All(item => pairs.Any(pair => pair.Item1 == item || pair.Item2 == item)),
                    "Material-camera canonical stage has no complete exact feature/tier partner");
                foreach (var pair in pairs)
                {
                    // Complete structural replay authenticated each exact generated
                    // SPI occurrence and its eye routing. Check its paired consumer
                    // linkage as well; source SPS is never reclassified as source SPI.
                    var linked = D3D11ProgramRetargeter.ValidateConsumedStageSignatureLink(Code(pair.Item1, true), Code(pair.Item2, true));
                    Require(linked.Success, "Material-camera appended SPI link is unproved: " + string.Join("; ", linked.Diagnostics));
                }
                foreach (var item in all)
                {
                    var canonical = selected.Where(other => other.Stage == item.Stage && SameFeatures(item, other, true)).ToArray();
                    Require(canonical.Length == 1, "Material camera engine cohort lacks one exact canonical source occurrence");
                    var original = canonical[0];
                    if (item.Stage == "Fragment")
                    {
                        Require(SameResources(layouts[item], layouts[original]),
                            "Material-camera engine variant changes native typed/resource associations");
                        var same = D3D11ProgramRetargeter.ValidateSameFragmentExecution(Code(original), Code(item));
                        Require(same.Success, "Canonical fragment " + original.OriginalProgramIndex + " versus engine fragment "
                            + item.OriginalProgramIndex + ": " + string.Join("; ", same.Diagnostics));
                    }
                    else
                    {
                        Require(SameResourceMetadata(layouts[item].ResourceMetadata, layouts[original].ResourceMetadata),
                            "Material-camera vertex engine variant changes native resource associations");
                        var consumers = all.Where(pixel => pixel.Stage == "Fragment" && SameFeatures(item, pixel, false)).ToArray();
                        Require(consumers.Length != 0, "Material-camera vertex has no complete paired source fragments");
                        var same = D3D11ProgramRetargeter.ValidateObservableVertexProjection(Code(original), Words(layouts[original]),
                            Code(item), Words(layouts[item]), consumers.Select(pixel => Code(pixel)).ToArray());
                        Require(same.Success, "Canonical vertex " + original.OriginalProgramIndex + " versus engine vertex "
                            + item.OriginalProgramIndex + ", paired fragments=" + string.Join(",", consumers.Select(pixel => pixel.OriginalProgramIndex))
                            + ": " + string.Join("; ", same.Diagnostics));
                    }
                }
                foreach (var item in selected)
                {
                    var layout = layouts[item];
                    string[] allowed = item.Stage == "Vertex"
                        ? new[] { "$Globals", "UnityPerCamera", "UnityPerDraw", "UnityStereoGlobals", "UnityStereoEyeIndex" }
                        : new[] { "$Globals", "UnityPerCamera", "UnityStereoGlobals", "UnityStereoEyeIndex" };
                    Require(layout.Buffers.All(bank => allowed.Contains(bank.Layout.SourceBufferName)
                            || fixedMainLight && item.Stage == "Fragment" && bank.Layout.SourceBufferName == "UnityLighting")
                        && (item.Stage != "Fragment" || layout.Buffers.Count(bank => bank.Layout.SourceBufferName == "$Globals") == 1),
                        "Material-camera canonical source has another native lighting or input bank");
                    if (item.Stage == "Vertex")
                    {
                        foreach (var bank in layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "$Globals"))
                            Require(bank.Layout.Members.All(member => IsAuthoredMaterialField(member.Parameter, properties)),
                                "Material-camera vertex globals require exact authored native Material fields");
                        foreach (var bank in layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityPerCamera"))
                            RequireCameraScalars(bank.Layout, properties);
                    }
                }
                var authoredMaterialGlobals = ReadAuthoredMaterialGlobals(selected.Select(item => layouts[item]), properties);
                var projected = source.Clone(); var form = Field(projected, "m_ParsedForm");
                var privateSub = Items(form, "m_SubShaders")[0]; var privatePass = Items(privateSub, "m_Passes")[passIndex];
                foreach (string stage in new[] { "Vertex", "Fragment" })
                {
                    string field = stage == "Vertex" ? "progVertex" : "progFragment";
                    var indices = new HashSet<int>(selected.Where(item => item.Stage == stage).Select(item => item.AddedRecordIndex));
                    ReplaceArray(Array(Field(Field(privatePass, field), "m_SubPrograms")), Items(Field(privatePass, field), "m_SubPrograms")
                        .Where((record, index) => indices.Contains(index)).ToList());
                }
                ReplaceArray(Array(Field(privateSub, "m_Passes")), new List<AssetTypeValueField> { privatePass });
                ReplaceArray(Array(Field(form, "m_SubShaders")), new List<AssetTypeValueField> { privateSub });
                string privateName = "Hidden/ShaderConversion/MaterialCamera/" + Hash(source.WriteToByteArray(false));
                Field(projected, "m_Name").AsString = privateName; Field(form, "m_Name").AsString = privateName;
                Field(form, "m_FallbackName").AsString = "";
                ReplaceArray(Array(Field(projected, "m_Dependencies")), new List<AssetTypeValueField>());
                ReplaceArray(Array(Field(form, "m_Dependencies")), new List<AssetTypeValueField>());
                var projectedPrograms = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(projectedPrograms.Count == programs.Length && projectedPrograms.Zip(programs, (a, b) => a.SequenceEqual(b)).All(same => same),
                    "Material-camera private projection changed an original or added program payload");
                var usedAliases = new HashSet<string>(selected.SelectMany(item => Items(Record(item, true), "m_ConstantBuffers"))
                    .Select(bank => Name(Number(bank, "m_NameIndex"))), StringComparer.Ordinal);
                return new StructuralMaterialCameraRoleProof(replay, projected, report, version, authoredPrimary,
                    passIndex, selected,
                    pairs.Select(pair => Tuple.Create(pair.Item1.AddedProgramIndex, pair.Item2.AddedProgramIndex)),
                    report.RuntimeBufferPlans.Where(plan => usedAliases.Contains(plan.BindingName)).ToArray(), all.Length, authoredMaterialGlobals, primaryFamily);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        /// <summary>Checks the exact private Shader identity and reproduces its source roles and material layout.</summary>
        /// <param name="candidate">Private Shader tree to compare with this proof.</param>
        /// <exception cref="System.IO.InvalidDataException">The candidate or replay differs from the authenticated projection.</exception>
        public void Validate(AssetTypeValueField candidate)
        {
            ValidatePrivateTreeIdentity(candidate);
            var replay = CreateCore(source.CopyTree(), Report, version, SourcePassIndex, primaryFamily);
            if (replay.SourceShaderSha256 != SourceShaderSha256 || replay.PrivateShaderSha256 != PrivateShaderSha256
                || !replay.SourceRoleSha256.SequenceEqual(SourceRoleSha256)
                || replay.AuthoredMaterialGlobals?.LayoutId != AuthoredMaterialGlobals?.LayoutId)
                throw new System.IO.InvalidDataException("Material-camera complete structural/private replay changed.");
        }

        internal void ValidatePrivateTreeIdentity(AssetTypeValueField candidate)
        {
            if (candidate == null || Hash(candidate.WriteToByteArray(false)) != PrivateShaderSha256)
                throw new System.IO.InvalidDataException("Material-camera private source identity changed.");
        }

        private static void ValidateAuthoredPrimary(AssetTypeValueField source, ShaderConversionReport report,
            OriginalAuthoredSubshaderSelectionData authored, int[] primaryFamily)
        {
            var requirements = report.RuntimeRequirements
                .Where(requirement => requirement.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind).ToArray();
            var form = Field(source, "m_ParsedForm");
            var roots = Items(source, "m_Dependencies");
            var parsed = Items(form, "m_Dependencies");
            var subs = Items(form, "m_SubShaders");
            var routing = report.RuntimeRequirements.Where(requirement => requirement.Kind == "PassRouting").ToArray();
            var scheduling = report.RuntimeRequirements.Where(requirement => requirement.Kind == "PassScheduling").ToArray();
            Require(subs.Count == 1, "Material camera requires one exact authored source SubShader");
            var passes = Items(subs[0], "m_Passes");
            Require(requirements.Length == 1 && ReferenceEquals(requirements[0].AuthoredSubshaderSelection, authored)
                && authored.AuthoredSubshaderCount == 1 && authored.AuthoredPasses.Count == passes.Count
                && authored.DependencyRootCount == roots.Count
                && authored.FallbackName == Text(form, "m_FallbackName")
                && (roots.Count == 0 || authored.FallbackName.Length != 0)
                && authored.SourceShaderSha256.Length == 64 && authored.TagName.Length != 0
                && authored.TagValues.Count == 1
                && authored.TagValues[0] == "0:" + authored.SourceShaderSha256
                && roots.All(pointer => Number(pointer, "m_FileID") > 0 && Number(pointer, "m_PathID") != 0)
                && parsed.Count == 0
                && (primaryFamily != null || routing.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 0) == 1
                && routing.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                    && string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1
                && scheduling.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 0) == 1
                && scheduling.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                    && string.Equals(requirement.BindingName, "ForwardBase", StringComparison.OrdinalIgnoreCase)) == 1),
                "Material camera lacks a unique exact authored primary or has a local/malformed/parsed dependency");
            for (int index = 0; index < passes.Count; index++)
            {
                var pass = passes[index]; var witness = authored.AuthoredPasses[index];
                var state = Field(pass, "m_State");
                var lightModes = Items(Field(state, "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Text(tag, "second")).ToArray();
                var stages = new[] { "progVertex", "progFragment" }
                    .Where(stage => Items(Field(pass, stage), "m_SubPrograms")
                        .Any(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount)).ToArray();
                Require(witness.SubShaderIndex == 0 && witness.PassIndex == index
                    && witness.SerializedType == Number(pass, "m_Type") && witness.SerializedType == 0
                    && witness.Name == Text(state, "m_Name")
                    && lightModes.Length <= 1
                    && witness.LightMode == (lightModes.Length == 0 ? "" : lightModes[0])
                    && witness.UseName == Text(pass, "m_UseName") && witness.UseName.Length == 0
                    && witness.TextureName == Text(pass, "m_TextureName") && witness.TextureName.Length == 0
                    && routing.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == index) == 1
                    && routing.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == index
                        && string.Equals(requirement.BindingName, witness.LightMode, StringComparison.OrdinalIgnoreCase)) == 1
                    && scheduling.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == index) == 1
                    && scheduling.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == index
                        && string.Equals(requirement.BindingName, witness.LightMode, StringComparison.OrdinalIgnoreCase)) == 1
                    && witness.StoredStages.SequenceEqual(stages)
                    && (stages.Length == 0 || stages.SequenceEqual(new[] { "progVertex", "progFragment" }))
                    && (index != 0 || stages.SequenceEqual(new[] { "progVertex", "progFragment" })),
                    "Material camera authored pass map differs from its exact complete source witness");
            }
        }

        private sealed class SourceStage
        {
            internal IReadOnlyList<OriginalSpsSourceBuffer> Buffers;
            internal byte[] BufferMetadata, BindingMetadata;
            internal byte[][] ResourceMetadata;
        }

        private static SourceStage ReadSourceStage(AssetTypeValueField record, Func<long, string> name,
            bool fragment, byte[] program, IReadOnlyDictionary<string, AssetTypeValueField> properties, ISet<string> externalTextures)
        {
            // Replay owns source/schema/envelope/word validity. This reader retains
            // flat declaration identities only and supplies no native semantics.
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" })
                if (record.Children.Any(child => child.FieldName == field))
                    Require(Items(record, field).Count == 0, "Material camera requires a separate non-CB source resource owner: " + field);
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count && groups.Select(group => name(Number(group, "m_NameIndex")))
                .Distinct(StringComparer.Ordinal).Count() == groups.Count, "Material-camera source group/binding ownership differs");
            var buffers = new List<OriginalSpsSourceBuffer>();
            foreach (var group in groups)
            {
                var matches = bindings.Where(binding => Number(binding, "m_NameIndex") == Number(group, "m_NameIndex")).ToArray();
                RequireValid(matches.Length == 1, "Material-camera source bank has ambiguous binding metadata");
                int slot = checked((int)Number(matches[0], "m_Index"));
                RequireValid(slot >= 0 && slot < 15 && buffers.All(buffer => buffer.Register != slot),
                    "Material-camera source bank register is invalid or repeated");
                Require(Items(group, "m_StructParams").Count == 0
                    && Items(group, "m_MatrixParams").All(matrix => Number(matrix, "m_Type") == 0),
                    "Material-camera source requires flat exact native scalar/vector/Float32-matrix declarations");
                var raw = OriginalUnadmittedNativeBuffer.Read(group, name);
                Require(raw.Buffer.Members.Count != 0, "Material-camera native source bank has no typed declared fields");
                buffers.Add(new OriginalSpsSourceBuffer(slot, raw.Buffer, false));
            }
            return new SourceStage { Buffers = buffers.AsReadOnly(),
                BufferMetadata = Field(record, "m_ConstantBuffers").WriteToByteArray(false),
                BindingMetadata = Field(record, "m_ConstantBufferBindings").WriteToByteArray(false),
                ResourceMetadata = ReadMaterialTextures(record, name, fragment, program, properties, externalTextures) };
        }

        private static bool SameResources(SourceStage first, SourceStage second)
            => first.BufferMetadata.SequenceEqual(second.BufferMetadata) && first.BindingMetadata.SequenceEqual(second.BindingMetadata)
                && SameResourceMetadata(first.ResourceMetadata, second.ResourceMetadata);

        private static byte[][] ReadMaterialTextures(AssetTypeValueField record, Func<long, string> name, bool fragment,
            byte[] program, IReadOnlyDictionary<string, AssetTypeValueField> properties, ISet<string> externalTextures)
        {
            foreach (string field in new[] { "m_Samplers", "m_SamplerParams" })
                if (record.Children.Any(child => child.FieldName == field))
                    Require(Items(record, field).Count == 0, "Material camera requires a separate original inline sampler owner");
            var textures = Items(record, "m_TextureParams");
            Require(fragment || textures.Count == 0, "Material camera requires a separate vertex texture observability proof");
            var slots = new List<TextureSlot>(); var samplers = new List<int>(); var semantics = new HashSet<string>(StringComparer.Ordinal);
            foreach (var texture in textures)
            {
                string semantic = name(Number(texture, "m_NameIndex"));
                int slot = checked((int)Number(texture, "m_Index")), sampler = checked((int)Number(texture, "m_SamplerIndex"));
                long dimension = Number(texture, "m_Dim");
                Require(semantics.Add(semantic) && !externalTextures.Contains(semantic)
                    && properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == 4
                    && Number(Field(property, "m_DefTexture"), "m_TexDim") == dimension
                    && (dimension == 2 || dimension == 4) && !ShaderSerializationSchema.MultisampledTexture(texture),
                    "Material camera texture needs a matching authored 2D or cubemap property; native global/camera/depth inputs require another owner");
                RequireValid(slot >= 0 && slot < 128 && slots.All(existing => existing.Register != slot)
                    && sampler >= 0 && sampler < 16, "Material-camera texture or sampler register is invalid or repeated");
                Require(!samplers.Contains(sampler), "Material camera requires an independent exact texture-owned sampler for each input");
                slots.Add(new TextureSlot(slot, dimension == 2 ? 3 : 6)); samplers.Add(sampler);
            }
            for (int index = 0; index < slots.Count; index++)
            {
                var used = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(program, slots, samplers, slots[index].Register);
                Require(used.Count == 1 && used[0] == samplers[index],
                    "Material camera sample differs from its exact original Material texture/sampler owner");
            }
            return new[] { "m_TextureParams", "m_Samplers", "m_SamplerParams" }.Select(field =>
                record.Children.Any(child => child.FieldName == field) ? Field(record, field).WriteToByteArray(false) : null).ToArray();
        }

        private static bool SameResourceMetadata(IReadOnlyList<byte[]> first, IReadOnlyList<byte[]> second)
            => first.Count == second.Count && first.Zip(second, (left, right) => left == null ? right == null
                : right != null && left.SequenceEqual(right)).All(same => same);

        private static bool HasFixedMainLightLayout(StructuralShaderStageOccurrence item)
        {
            var plans = item.RuntimeBufferPlans;
            if (plans == null) return false;
            if (item.Stage == "Vertex") return plans.Count == 0;
            if (item.Stage != "Fragment" || plans.Count != 1) return false;
            return IsMainLightDirection(plans[0]);
        }

        internal static bool IsMainLightDirection(RuntimeBufferPlan bank)
        {
            if (bank.SourceBufferName != "UnityLighting" || bank.ByteSize != 768 || bank.EyeStrideBytes != 0
                || bank.Lifetime != RuntimeBufferLifetime.Draw || bank.Parameters.Count != 1) return false;
            var field = bank.Parameters[0];
            return field.Semantic == "_WorldSpaceLightPos0" && field.NumericType == UnityShaderNumericType.Float32
                && field.ByteOffset == 0 && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0;
        }

        private static void RequireCameraScalars(RuntimeNativeBufferPlan bank, IReadOnlyDictionary<string, AssetTypeValueField> properties)
        {
            Require((bank.ByteSize == 128 || bank.ByteSize == 144) && bank.Members.Count != 0,
                "Material-camera vertex scalars need their qualified original camera ABI");
            string[] semantics = { "_Time", "_SinTime", "_CosTime", "unity_DeltaTime" };
            foreach (var member in bank.Members)
            {
                var field = member.Parameter; int index = System.Array.IndexOf(semantics, field.Semantic);
                int offset = field.Semantic == "_ProjectionParams" ? (bank.ByteSize == 128 ? 64 : 80) : index * 16;
                Require(!member.IsMaterialProperty && !properties.ContainsKey(field.Semantic)
                    && (index >= 0 || field.Semantic == "_ProjectionParams") && field.ByteOffset == offset
                    && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                    && field.MatrixRows == 0 && field.ArrayCount == 0,
                    "Material-camera vertex bank requires another current camera or lighting producer");
            }
        }

        private static RuntimeNativeBufferPlan ReadAuthoredMaterialGlobals(IEnumerable<SourceStage> stages,
            IReadOnlyDictionary<string, AssetTypeValueField> properties)
        {
            var groups = stages.SelectMany(stage => stage.Buffers).Where(bank => bank.Layout.SourceBufferName == "$Globals")
                .Select(bank => bank.Layout).ToArray();
            if (groups.Length == 0 || groups.Any(group => group.Members.Any(member => !IsAuthoredMaterialField(member.Parameter, properties))))
                return null; // Existing typed external-field descriptors/providers remain independently required.
            var plans = groups.Select(group => new RuntimeBufferPlan("$Globals", "$Globals", group.ByteSize,
                group.Members.Select(member => member.Parameter).ToArray(), RuntimeBufferLifetime.Draw));
            var union = RuntimeBufferPlanAggregation.Create(plans);
            Require(union.ConflictingBindings.Count == 0 && union.Plans.Count == 1,
                "Material-camera authored native globals have incompatible canonical layouts");
            return new RuntimeNativeBufferPlan("$Globals", union.Plans[0].ByteSize,
                System.Array.AsReadOnly(union.Plans[0].Parameters.OrderBy(field => field.ByteOffset)
                    .Select(field => new RuntimeNativeBufferMember(field, true, null)).ToArray()));
        }

        private static bool IsAuthoredMaterialField(RuntimeBufferParameter field, IReadOnlyDictionary<string, AssetTypeValueField> properties)
        {
            if (field.MatrixRows != 0 || field.ArrayCount != 0) return false;
            if (field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                && field.Semantic.EndsWith("_ST", StringComparison.Ordinal)
                && properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture)
                && Number(texture, "m_Type") == 4) return true;
            if (!properties.TryGetValue(field.Semantic, out var property)) return false;
            long type = Number(property, "m_Type");
            return field.NumericType == UnityShaderNumericType.Float32
                && ((type == 0 || type == 1) && field.ComponentCount >= 1 && field.ComponentCount <= 4
                    || (type == 2 || type == 3) && field.ComponentCount == 1)
                || field.NumericType == UnityShaderNumericType.Int32 && field.ComponentCount == 1 && type == 3;
        }

        private static IReadOnlyDictionary<Tuple<int, int>, string> Words(SourceStage layout)
        {
            var result = new Dictionary<Tuple<int, int>, string>();
            foreach (var bank in layout.Buffers)
            foreach (var member in bank.Layout.Members)
            {
                var field = member.Parameter; int rows = field.MatrixRows == 0 ? 1 : field.MatrixRows;
                int count = field.ArrayCount == 0 ? 1 : field.ArrayCount;
                Require(rows > 0 && rows <= 4 && count > 0 && count <= 4096 && field.ComponentCount > 0 && field.ComponentCount <= 4,
                    "Material-camera source field has an unsupported scalar extent");
                int stride = field.MatrixRows == 0 ? (field.ArrayCount == 0 ? field.ComponentCount * 4 : 16) : rows * 16;
                for (int element = 0; element < count; element++)
                for (int row = 0; row < rows; row++)
                for (int lane = 0; lane < field.ComponentCount; lane++)
                {
                    int offset = checked(field.ByteOffset + element * stride + row * 16 + lane * 4);
                    Require(offset >= 0 && offset + 4 <= bank.Layout.ByteSize && offset % 4 == 0,
                        "Material-camera scalar source field leaves its typed native bank");
                    var key = Tuple.Create(bank.Register, offset / 4);
                    Require(!result.ContainsKey(key), "Material-camera typed source words overlap");
                    result.Add(key, bank.Layout.SourceBufferName.Length + "#" + bank.Layout.SourceBufferName + ":"
                        + field.Semantic.Length + "#" + field.Semantic + ":" + (int)field.NumericType
                        + ":" + field.ComponentCount + ":" + field.MatrixRows + ":" + field.ArrayCount + ":" + element + ":" + row + ":" + lane);
                }
            }
            return new ReadOnlyDictionary<Tuple<int, int>, string>(result);
        }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
