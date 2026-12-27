using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static readonly string[] TessellationStages = { "progVertex", "progHull", "progDomain", "progFragment" };
        private static readonly int[] TessellationStageKinds = { 1, 3, 4, 0 };
        private static readonly string[] TessellationGeometryStages = { "progVertex", "progHull", "progDomain", "progGeometry", "progFragment" };
        private static string[] TessellationStagesFor(AssetTypeValueField pass)
            => Items(Get(pass, "progGeometry"), "m_SubPrograms").Count == 0 ? TessellationStages : TessellationGeometryStages;
        private sealed class TessellationProfileException : NotSupportedException
        { internal TessellationProfileException(string message) : base(message) { } }
        private static void TessellationProfile(bool condition, string message)
        { if (!condition) throw new TessellationProfileException(message); }

        internal TessellationMaterialProof Tessellation;
        internal Func<long, UnityEngine.Object> TessellationGeometryGetter;
        internal UnityEngine.Shader TessellationGeometryShader;
        internal bool UsesTessellationGeometry => Tessellation?.GeometryRasterizer == true;
        internal void ValidateTessellationGeometryOwner(UnityEngine.Material source)
        {
            if (!UsesTessellationGeometry) return;
            NativeMaterialColorCopy?.Validate();
            if (!Tessellation.Matches(this) || TessellationGeometryGetter == null || !TessellationGeometryShader
                || !source || source.shader != TessellationGeometryShader || !NativeMaterialOwner(source).HasValue
                || TessellationGeometryGetter(Report.ShaderPathId) != TessellationGeometryShader)
                throw new NotSupportedException("Tessellation geometry lost its exact Shader and stored Material owner.");
        }
        internal bool HasTessellationCurrentSceneSh => Tessellation?.MatchesMetadata(this) == true
            && Buffers.Any(buffer => buffer.Name == "UnityLighting" && buffer.Fields.Any(input => PreviewCurrentSceneShInputs.IsCoefficient(input.Name)));
        internal bool HasTessellationCurrentScreenHeight => Tessellation?.MatchesMetadata(this) == true
            && Buffers.Any(buffer => buffer.Name == "UnityPerCamera" && buffer.Fields.Any(input => input.Name == "_ScreenParams"));
        internal sealed class TessellationMaterialProof
        {
            private readonly ShaderConversionReport report;
            private readonly int pass;
            private readonly string states, metadata;
            internal bool GeometryRasterizer { get; }
            internal TessellationMaterialProof(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, bool> states)
            { report = contract.Report; pass = contract.Capture?.SourceOrdinaryPass ?? contract.PassIndex;
                this.states = CurrentSpiMonoDepthProof.StateKey(states); GeometryRasterizer = contract.TriangleGeometryStage; metadata = Metadata(contract); }
            internal bool MatchesMetadata(PreviewMonoShaderContract contract)
                => ReferenceEquals(report, contract.Report) && pass == (contract.Capture?.SourceOrdinaryPass ?? contract.PassIndex)
                    && metadata == Metadata(contract) && contract.OriginalSpsView && contract.HasNonInstancedViewer;
            internal bool Matches(PreviewMonoShaderContract contract)
                => MatchesMetadata(contract) && contract.MaterialPassSelection != null
                    && states == CurrentSpiMonoDepthProof.StateKey(contract.MaterialPassSelection.States)
                    && contract.UsesNativeAuthoredMaterialGroups && contract.NativeRendererPropertyBlocks == !GeometryRasterizer
                    && !contract.SinglePassNativeInputs && !contract.Original2021DiagnosticView;
            private static string Metadata(PreviewMonoShaderContract contract)
                => string.Join("|", contract.Buffers.Select(buffer => buffer.Name + ":" + buffer.Bytes + ":"
                    + string.Join(",", buffer.Fields.Select(field => field.Key + ":" + field.ArraySize + ":" + field.UnreadByProgram))))
                    + ";" + string.Join("|", contract.Textures.Select(input => input.Name + ":" + input.Dimension))
                    + ";" + string.Join(",", contract.Channels) + ";GS=" + contract.TriangleGeometryStage;
        }

        internal static int ReadNativeTessellationShadowPass(byte[] bytes, ShaderConversionReport report)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Native tessellation shadows require one original SubShader.");
                var matches = Items(subs[0], "m_Passes").Select((pass, index) => new { pass, index })
                    .Where(item => Number(item.pass, "m_Type") == 0 && Items(Get(Get(item.pass, "m_State"), "m_Tags"), "tags")
                        .Any(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                            && Get(tag, "second").AsString.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))).ToArray();
                Require(matches.Length == 1, "Native tessellation shadows require one exact authored ordinary ShadowCaster association.");
                return matches[0].index;
            });

        /// <summary>Tries an explicit triangle-tessellation family with an optional qualified GS with exact source programs and current preview inputs.</summary>
        /// <param name="bytes">Unchanged converted archive retaining its original programs, selectors, passes and local Materials.</param>
        /// <param name="report">Exact original tessellation conversion report for this archive member and Shader.</param>
        /// <param name="family">Qualified metadata family, or null for a valid source needing another input or scheduling service.</param>
        /// <returns>True only after every stored selected cohort proves its complete original/generated stage chain and bounded input providers.</returns>
        /// <remarks>Resolve requires the exact stored Material getter. Native registration additionally requires the unchanged static
        /// triangle renderer, source properties and selectors, current camera/frame inputs and patch/physical-eye delivery.
        /// Four-stage families require Domain-stage array-index support; five-stage families require the qualified GS rasterizer
        /// and paired attachment witness. Declared SH coefficients use the existing current-scene ambient/classic-probe sampler only after
        /// complete original-stage read coverage is proved; each renderer/slot retains its own camera/frame/anchor/MPB guards.
        /// A consumed ScreenParams height additionally requires a full current RenderGraph attachment and matching physical-eye
        /// viewport. Its private vector uses actual attachment coordinates; X/Z/W remain unread by proof and do not replace
        /// packed-source width semantics. No nominal or packed-width estimate supplies the consumed height.
        /// Original whole-native-group providers, padding and pixels remain unfulfilled; this reader allocates no native resources.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source occurrence, program, binding, selector or owner provenance disagrees.</exception>
        public static bool TryReadTessellationMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadTessellationMaterialFeatureFamily(bytes, report, out family, null);

        internal static bool TryReadTessellationMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalTessellationSource?.UsesTessellation == true)) return false;
            try
            {
                family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
                {
                    var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                    TessellationProfile(subs.Count == 1, "Tessellation preview needs one complete primary SubShader.");
                    var passes = Items(subs[0], "m_Passes");
                    // Capture conversion remains separate until its four-stage current resource
                    // addressing and renderer owner have their own complete delivery proof.
                    TessellationProfile(!PreviewCameraCaptureArtifact.DeclaresCapture(report),
                        "Tessellation capture requires a four-stage current resource and renderer delivery proof.");
                    var viewers = passes.Select((pass, index) => new { pass, index }).Where(item => Number(item.pass, "m_Type") == 0
                        && Items(Get(Get(item.pass, "m_State"), "m_Tags"), "tags").Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                            .All(tag => new[] { "ForwardBase", "SRPDefaultUnlit", "" }.Contains(Get(tag, "second").AsString, StringComparer.OrdinalIgnoreCase))).ToArray();
                    TessellationProfile(viewers.Length == 1, "Tessellation preview requires one source camera continuation.");
                    int selectedPass = viewers[0].index; bool legacy = UsesLegacyKeywordSchema(tree);
                    bool geometry = TessellationStagesFor(viewers[0].pass).Length == 5;
                    var cohorts = ReadTessellationFeatureCohorts(viewers[0].pass, legacy);
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    var unexposed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var states in cohorts.States)
                    {
                        var contract = ReadTessellationTree(tree, report, selectedPass, states, assets, manager);
                        foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                            .Concat(contract.Textures.Select(texture => texture.Name)))
                            if (!properties.ContainsKey(name)) unexposed.Add(name);
                    }
                    return new PreviewMaterialPassFamily(bytes, report, new[] { selectedPass }, cohorts.Features, unexposed.ToArray(),
                        nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: properties,
                        nativeRendererPropertyBlocks: !geometry, snapshot: snapshot, tessellationFeatures: true, tessellationGeometryFeatures: geometry);
                });
            }
            catch (NotSupportedException) { family = null; return false; }
            return family != null;
        }

        internal static PreviewMonoShaderContract[] ReadTessellationMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(passes.Length == 1, "Tessellation selection requires its exact sole camera pass.");
                return new[] { ReadTessellationTree(tree, report, passes[0], states, assets, manager) };
            });

        private static PreviewMonoShaderContract ReadTessellationTree(AssetTypeValueField tree, ShaderConversionReport report,
            int selectedPass, IReadOnlyDictionary<string, bool> states, AssetsFileInstance assets, AssetsManager manager)
        {
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[selectedPass];
            var cohorts = ReadTessellationFeatureCohorts(pass, UsesLegacyKeywordSchema(tree));
            Require(states != null && cohorts.States.Any(state => state.Count == states.Count
                && state.All(pair => states.TryGetValue(pair.Key, out var value) && pair.Value == value)),
                "Tessellation selection has no exact complete tessellation feature cohort.");
            bool geometry = TessellationStagesFor(pass).Length == 5;
            var unconsumedInputs = geometry
                ? ValidateTessellationGeometryPrograms(tree, report, selectedPass, states, assets.file.Metadata.UnityVersion)
                : ValidateTessellationPrograms(tree, report, selectedPass, states, assets.file.Metadata.UnityVersion);
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), selectedPass, states,
                NativeMaterialGroup.AuthoredGroups, tessellation: true, tessellationGeometry: geometry);
            var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups; contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
            contract.NativeRendererPropertyBlocks = !geometry;
            TessellationProfile(IsNativeAuthoredMaterialGroups(contract) && PreviewMonoBindings.NativeStaticPrefix(contract)
                && !contract.RequiresCurrentCameraArrayDepth && !contract.LegacyParticleArrayDepth && !contract.RequiresNativeGlobalArrayProvider,
                "Tessellation preview needs complete authored native groups and its exact native object prefix.");
            foreach (var buffer in contract.Buffers)
            foreach (var field in buffer.Fields)
            {
                if (buffer.Name == "UnityStereoEyeIndex")
                {
                    Require(buffer.Bytes == 16 && field.Name == "unity_StereoEyeIndex" && field.Type == 1 && field.Offset == 0
                        && field.Rows == 0 && field.Components == 1 && field.Count == 1, "Tessellation adapted eye metadata changed.");
                    field.UnreadByProgram = true; continue;
                }
                bool camera = buffer.Name == "UnityStereoGlobals" && buffer.Bytes == 1088 && IsSupportedOriginalSpsViewField(field)
                    || buffer.Name == "UnityPerCamera" && field.Type == 0 && field.Rows == 0 && field.Components == 4
                        && field.Count == 1 && field.ArraySize == 0 && (field.Name == "_Time" && field.Offset == 0
                            || field.Name == "_ProjectionParams" && (buffer.Bytes == 128 && field.Offset == 64 || buffer.Bytes == 144 && field.Offset == 80)
                            || field.Name == "_ScreenParams" && buffer.Bytes == 128 && field.Offset == 80);
                bool sceneSh = PreviewCurrentSceneShInputs.HasFieldLayout(buffer.Name, buffer.Bytes, field);
                TessellationProfile(!geometry || !sceneSh && field.Name != "_ScreenParams",
                    "Tessellation geometry does not supply scene-SH or screen-height services.");
                TessellationProfile(contract.RetainsNativeMaterialBuffer(buffer.Name) || buffer.Name == "UnityPerDraw" || camera || sceneSh,
                    "Tessellation has no complete current or native producer for " + buffer.Name + "/" + field.Name + ".");
                TessellationProfile(!(camera || sceneSh) || !properties.ContainsKey(field.Name), "Tessellation current input has an authored Shader property override.");
            }
            TessellationProfile(!geometry || contract.Textures.Length == 0, "Tessellation geometry currently requires a texture-free camera cohort.");
            foreach (var texture in contract.Textures)
                TessellationProfile(texture.Dimension == 2 && properties.TryGetValue(texture.Name, out int type) && type == 4,
                    "Tessellation resource has no exact authored Texture2D owner: " + texture.Name + ".");
            contract.StoredMaterialOwners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
            TessellationProfile(contract.StoredMaterialOwners.Length > 0 && HasNoNonModifiableTextures(tree), "Tessellation requires stored local Material owners without immutable overrides.");
            var supplied = new HashSet<string>(contract.Buffers.Where(buffer => !contract.RetainsNativeMaterialBuffer(buffer.Name)
                && buffer.Name != "UnityPerDraw").SelectMany(buffer => buffer.Fields).Select(field => field.Name), StringComparer.Ordinal);
            foreach (var owner in assets.file.GetAssetsOfType(AssetClassID.Material).Where(info => contract.StoredMaterialOwners.Contains(info.PathId)))
            {
                var saved = Get(manager.GetBaseField(assets, owner), "m_SavedProperties");
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    TessellationProfile(!Items(saved, bank).Any(value => supplied.Contains(Get(value, "first").AsString)),
                        "Tessellation current input has an authored stored Material override.");
            }
            contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
            ReadNativeLineTextureDefaults(contract, tree, assets, manager);
            contract.UnconsumedVertexInputs = unconsumedInputs;
            contract.Tessellation = new TessellationMaterialProof(contract, states);
            return contract;
        }

        private static MaterialFeatureCohorts ReadTessellationFeatureCohorts(AssetTypeValueField pass, bool legacy)
        {
            var stageNames = TessellationStagesFor(pass);
            TessellationProfile(Number(pass, "m_Type") == 0 && stageNames.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count > 0),
                "Tessellation requires its complete VS/HS/DS, optional GS and PS pass.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var stages = stageNames.Select(stage => Items(Get(pass, stage), "m_SubPrograms").Select(record => Keywords(record, names, legacy))
                .Where(keys => keys.Contains(SupportContract.Keyword) && keys.Contains("STEREO_INSTANCING_ON"))
                .GroupBy(keys => string.Join("|", keys.OrderBy(key => key, StringComparer.Ordinal))).Select(group => new HashSet<string>(group.First(), StringComparer.Ordinal)).ToArray()).ToArray();
            Require(stages.All(records => records.Length > 0 && records.Length <= 2048), "Tessellation has missing or excessive added stage cohorts.");
            TessellationProfile(!stages.SelectMany(stage => stage).Any(keys => keys.Any(IsObjectInstancingSelector)), "Tessellation object-instancing input producers are unsupported.");
            var domains = stages.Select(records => new HashSet<string>(records.SelectMany(keys => keys), StringComparer.Ordinal)).ToArray();
            var features = domains.SelectMany(keys => keys).Distinct(StringComparer.Ordinal)
                .Where(key => stages.Any(records => records.Any(keys => keys.Contains(key)) && records.Any(keys => !keys.Contains(key))))
                .OrderBy(key => key, StringComparer.Ordinal).ToArray();
            var candidates = new[] { new HashSet<string>(StringComparer.Ordinal) }; var prior = new HashSet<string>(StringComparer.Ordinal);
            for (int stage = 0; stage < stages.Length; stage++)
            {
                var shared = new HashSet<string>(domains[stage], StringComparer.Ordinal); shared.IntersectWith(prior);
                var next = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var candidate in candidates)
                foreach (var keys in stages[stage])
                {
                    if (shared.Any(key => candidate.Contains(key) != keys.Contains(key))) continue;
                    var joined = new HashSet<string>(candidate, StringComparer.Ordinal); joined.UnionWith(keys);
                    next[string.Join("|", joined.OrderBy(key => key, StringComparer.Ordinal))] = joined;
                    Require(next.Count <= 2048 && (long)next.Count * Math.Max(1, features.Length) <= 32768, "Tessellation selector work exceeds its bound.");
                }
                candidates = next.Values.ToArray(); prior.UnionWith(domains[stage]);
            }
            Require(candidates.Length > 0, "Tessellation has no complete matching selector chain.");
            return new MaterialFeatureCohorts { Features = features, States = candidates.Select(keys => (IReadOnlyDictionary<string, bool>)features.ToDictionary(key => key, keys.Contains, StringComparer.Ordinal)).ToArray() };
        }

        private static IReadOnlyDictionary<int, PreviewVertexInputLivenessProof.Evidence> ValidateTessellationPrograms(AssetTypeValueField tree, ShaderConversionReport report, int selectedPass,
            IReadOnlyDictionary<string, bool> states, string sourceVersion)
        {
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.OriginalTessellationSource != null).ToArray();
            Require(requirements.Length == report.StageConversions.Count && requirements.Length == report.OutputProgramCount - report.OriginalProgramCount,
                "Tessellation source/output report association is incomplete.");
            var schema = ReadSerializationSchema(tree);
            TessellationProfile(!schema.IsPlayer, "Tessellation preview requires its embedded program schema.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, sourceVersion, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Tessellation output table differs from its report.");
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[selectedPass]; bool legacy = UsesLegacyKeywordSchema(tree);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var selected = new List<Tuple<OriginalTessellationSourceData, OriginalTessellationStagePlan, byte[]>>[4];
            var inputReports = new Dictionary<OriginalTessellationSourceData, StageConversionReport>();
            var originalRecords = new Dictionary<OriginalTessellationSourceData, AssetTypeValueField>();
            var programAssociations = new Dictionary<OriginalTessellationSourceData, object>();
            for (int stage = 0; stage < TessellationStages.Length; stage++)
            {
                var records = Items(Get(pass, TessellationStages[stage]), "m_SubPrograms");
                var domain = new HashSet<string>(records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword))
                    .SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                selected[stage] = new List<Tuple<OriginalTessellationSourceData, OriginalTessellationStagePlan, byte[]>>();
                foreach (var added in records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")
                    && states.All(state => !domain.Contains(state.Key) || Keywords(record, names, legacy).Contains(state.Key) == state.Value)))
                {
                    int index = Number(added, "m_BlobIndex"), at = index - report.OriginalProgramCount;
                    Require(at >= 0 && at < requirements.Length, "Tessellation selected output has no positional source report.");
                    var requirement = requirements[at]; var source = requirement.OriginalTessellationSource; var conversion = report.StageConversions[at];
                    Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == selectedPass && source.Stage == TessellationStageKinds[stage]
                        && source.UsesTessellation && source.StereoInstancing && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount
                        && conversion.Stage == new[] { "Vertex", "Hull", "Domain", "Fragment" }[stage] && conversion.StereoInstancing,
                        "Tessellation selected output differs from its exact source pass/stage identity.");
                    var originals = records.Where(record => Number(record, "m_BlobIndex") == source.OriginalProgramIndex
                        && !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToArray();
                    Require(originals.Length > 0, "Tessellation original occurrence is missing.");
                    var original = originals[0]; var expected = original.Clone();
                    Get(expected, "m_BlobIndex").AsInt = index;
                    string keywordField = legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                    var keywords = Get(expected, keywordField); var array = keywords.TemplateField.IsArray ? keywords : Get(keywords, "Array");
                    foreach (var keyword in array.Children) if (names[keyword.AsInt] == "UNITY_SINGLE_PASS_STEREO") keyword.AsInt = checked((int)names.Single(pair => pair.Value == "STEREO_INSTANCING_ON").Key);
                    var marker = array.Children[0].Clone(); marker.AsInt = checked((int)names.Single(pair => pair.Value == SupportContract.Keyword).Key);
                    array.Children = array.Children.Concat(new[] { marker }).ToList(); array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                    Get(expected, "m_ShaderRequirements").AsLong |= (1L << 11) | (source.Stage == 4 ? 1L << 21 : 0);
                    Require(expected.WriteToByteArray(false).SequenceEqual(added.WriteToByteArray(false)), "Tessellation added record changes original bindings, feature selectors or native state metadata.");
                    ValidateTessellationNativeMetadata(original, source, names);
                    var originalEnvelope = ReadTessellationEnvelope(programs[source.OriginalProgramIndex], original, names, legacy, schema);
                    var addedEnvelope = ReadTessellationEnvelope(programs[index], added, names, legacy, schema);
                    var slots = source.Buffers.Select(buffer => new ConstantBufferSlot(buffer.Register, buffer.Layout.ByteSize / 16));
                    var textures = source.Textures.Select(texture => texture.UnityDimension == 5 ? TextureSlot.ForOriginalTexture2DArray(texture.Register)
                        : new TextureSlot(texture.Register, texture.UnityDimension == 2 ? 3 : texture.UnityDimension == 3 ? 5 : texture.UnityDimension == 4 ? 6 : throw new System.IO.InvalidDataException("Unknown tessellation source resource dimension.")));
                    var samplers = source.Textures.Select(texture => texture.SamplerRegister).Where(value => value >= 0).Concat(source.InlineSamplers.Select(sampler => sampler.Register)).Distinct();
                    var eyes = source.Buffers.Where(buffer => buffer.ContainsAdaptedInt32Eye).Select(buffer => new BufferScalarLocation(buffer.Register, 0, 0));
                    var native = new ProgramRetargetingPlan(source.Stage == 0 ? 0 : 1, slots, textures, samplers, eyes, null, new StereoRowMapping[0], false, true);
                    var plan = new OriginalTessellationStagePlan(source.Stage, native, 31);
                    byte[] originalCode = originalEnvelope.Dxbc, outputCode = addedEnvelope.Dxbc;
                    var converted = D3D11OriginalTessellationSource.Convert(originalCode, plan);
                    if (converted.RejectionKind == ProgramRejectionKind.Unsupported) TessellationProfile(false, string.Join("; ", converted.Diagnostics));
                    Require(converted.Success && converted.Program.SequenceEqual(outputCode), "Tessellation executable differs from its exact original four-stage conversion proof.");
                    originalEnvelope.Dxbc = converted.Program;
                    originalEnvelope.Keywords = addedEnvelope.Keywords;
                    Require(EncodeTessellationEnvelope(originalEnvelope).SequenceEqual(programs[index]),
                        "Tessellation added envelope changes original header, native binding bytes or local selectors.");
                    Require((!conversion.OriginalProgramIndex.HasValue || conversion.OriginalProgramIndex == source.OriginalProgramIndex)
                        && (conversion.OriginalProgramSha256 == null || conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(originalCode))
                        && (conversion.OutputProgramSha256 == null || conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(outputCode)),
                        "Tessellation raw source/output program provenance differs.");
                    inputReports[source] = converted.Report;
                    originalRecords[source] = original;
                    programAssociations[source] = new Dictionary<string, object>
                    {
                        ["Stage"] = source.Stage, ["OriginalProgramIndex"] = source.OriginalProgramIndex, ["AddedProgramIndex"] = index,
                        ["OriginalDxbcSha256"] = PreviewCameraCaptureArtifact.Hash(originalCode), ["AddedDxbcSha256"] = PreviewCameraCaptureArtifact.Hash(outputCode),
                        ["OriginalKeywords"] = Keywords(original, names, legacy), ["AddedKeywords"] = Keywords(added, names, legacy),
                        ["OriginalInputReads"] = converted.Report.OriginalInputs
                    };
                    selected[stage].Add(Tuple.Create(source, plan, originalCode));
                }
                Require(selected[stage].Count > 0, "Tessellation selected cohort omits a required stage.");
            }
            bool screenHeight = selected.SelectMany(stage => stage).Any(item => item.Item1.Buffers.Any(buffer => buffer.Layout.SourceBufferName == "UnityPerCamera"
                && buffer.Layout.Members.Any(member => member.Parameter.Semantic == "_ScreenParams")));
            foreach (var item in selected.SelectMany(stage => stage))
            {
                var source = item.Item1; var plan = item.Item2; var native = plan.Native;
                var masks = source.Buffers.ToDictionary(buffer => buffer.Register, buffer => TessellationCurrentReadMasks(buffer, screenHeight));
                if (!masks.Values.Any(value => value != null)) continue;
                var constrained = new ProgramRetargetingPlan(native.Stage,
                    source.Buffers.Select(buffer => new ConstantBufferSlot(buffer.Register, buffer.Layout.ByteSize / 16, masks[buffer.Register])),
                    native.Textures, native.Samplers, native.EyeLocations, null, new StereoRowMapping[0], false, native.StereoInstancing);
                var coverage = D3D11OriginalTessellationSource.ValidateNativeBufferReadCoverage(item.Item3,
                    new OriginalTessellationStagePlan(source.Stage, constrained, plan.EyeControlPointRegister));
                TessellationProfile(coverage.Success, "Tessellation current inputs have no complete actual-read proof: " + string.Join("; ", coverage.Diagnostics));
            }
            Require(selected.Aggregate(1L, (count, stage) => count * stage.Count) <= 32768,
                "Tessellation selected cross-stage proof work exceeds its bound.");
            Dictionary<int, PreviewVertexInputLivenessProof.Evidence> unconsumed = null;
            foreach (var vertex in selected[0]) foreach (var hull in selected[1]) foreach (var domain in selected[2]) foreach (var fragment in selected[3])
            {
                var tuple = new[] { vertex, hull, domain, fragment };
                Require(tuple.All(item => tuple.Where(peer => peer != item).All(peer => item.Item1.LinkedOriginalProgramIndices.Contains(peer.Item1.OriginalProgramIndex))),
                    "Tessellation selected tuple has an unproved cross-stage original link.");
                var linked = D3D11OriginalTessellationSource.ValidateLink(vertex.Item3, vertex.Item2, hull.Item3, hull.Item2, domain.Item3, domain.Item2, fragment.Item3, fragment.Item2);
                Require(linked.Success, "Tessellation selected control-point/patch/eye chain: " + string.Join("; ", linked.Diagnostics));
                var proof = PreviewVertexInputLivenessProof.ReadTessellation(vertex.Item3, originalRecords[vertex.Item1],
                    inputReports[hull.Item1].OriginalInputs, inputReports[domain.Item1].OriginalInputs,
                    tuple.Select(item => programAssociations[item.Item1]).ToArray());
                if (unconsumed == null) unconsumed = proof.ToDictionary(pair => pair.Key, pair => pair.Value);
                else foreach (int channel in unconsumed.Keys.ToArray())
                {
                    var prior = unconsumed[channel];
                    if (!proof.TryGetValue(channel, out var current) || prior.Semantic != current.Semantic || prior.SemanticIndex != current.SemanticIndex)
                        unconsumed.Remove(channel);
                    else prior.Links = prior.Links.Concat(current.Links).ToArray();
                }
            }
            return unconsumed ?? new Dictionary<int, PreviewVertexInputLivenessProof.Evidence>();
        }

        private static int[] TessellationCurrentReadMasks(OriginalSpsSourceBuffer buffer, bool screenHeight)
        {
            var layout = buffer.Layout;
            if (!screenHeight || layout.SourceBufferName != "UnityPerCamera")
                return TessellationShReadMasks(buffer);
            var masks = new int[layout.ByteSize / 16];
            foreach (var member in layout.Members)
            {
                var field = member.Parameter;
                int offset = field.Semantic == "_Time" ? 0
                    : field.Semantic == "_ProjectionParams" ? layout.ByteSize == 128 ? 64 : layout.ByteSize == 144 ? 80 : -1
                    : field.Semantic == "_ScreenParams" && layout.ByteSize == 128 ? 80 : -1;
                TessellationProfile((layout.ByteSize == 128 || layout.ByteSize == 144) && offset >= 0 && field.ByteOffset == offset
                    && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                    && field.MatrixRows == 0 && field.ArrayCount == 0,
                    "Tessellation screen height requires its exact current-camera field layout.");
                masks[offset / 16] = field.Semantic == "_ScreenParams" ? 2 : 15;
            }
            return masks;
        }

        private static int[] TessellationShReadMasks(OriginalSpsSourceBuffer buffer)
        {
            var layout = buffer.Layout;
            if (layout.SourceBufferName != "UnityLighting") return null;
            TessellationProfile(layout.Members.All(member => PreviewCurrentSceneShInputs.IsCoefficient(member.Parameter.Semantic)
                    && member.Parameter.NumericType == UnityShaderNumericType.Float32 && member.Parameter.ComponentCount == 4
                    && member.Parameter.MatrixRows == 0 && member.Parameter.ArrayCount == 0
                    && member.Parameter.ByteOffset >= 0 && member.Parameter.ByteOffset % 16 == 0
                    && member.Parameter.ByteOffset <= layout.ByteSize - 16),
                "Tessellation UnityLighting requires a complete declared current-scene SH producer.");
            var masks = new int[layout.ByteSize / 16];
            foreach (var member in layout.Members) masks[member.Parameter.ByteOffset / 16] = 15;
            return masks;
        }

        private static UnityProgram ReadTessellationEnvelope(byte[] bytes, AssetTypeValueField record,
            Dictionary<long, string> names, bool legacy, ShaderSerializationSchema schema)
        {
            var envelope = ShaderMetadataAccess.ParseProgram(bytes);
            Require(schema.SupportsEnvelope(envelope.Version) && EncodeTessellationEnvelope(envelope).SequenceEqual(bytes),
                "Tessellation program envelope cannot round-trip under its exact embedded schema.");
            var global = Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(index => names[(long)index.AsInt]);
            var local = legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(index => names[(long)index.AsInt]).ToArray();
            Require(Convert.ToInt64(envelope.ProgramType) == Number(record, "m_GpuProgramType")
                && envelope.Keywords.SequenceEqual(global)
                && envelope.LocalKeywords.SequenceEqual(local),
                "Tessellation envelope differs from its exact record model or ordered selectors.");
            var bindings = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.UnityBindings", true);
            var rewrite = bindings.GetMethod("Rewrite", ProofMembers);
            var edits = Array.CreateInstance(rewrite.GetParameters()[3].ParameterType.GetGenericArguments()[0], 0);
            var unchanged = (byte[])InvokeProof(bindings, "Rewrite", envelope, record, (Func<long, string>)(index => names[index]),
                edits, new HashSet<string>(), null);
            Require(unchanged.SequenceEqual(envelope.Bindings),
                "Tessellation envelope native bindings differ from the complete source record.");
            return envelope;
        }

        private static byte[] EncodeTessellationEnvelope(UnityProgram envelope)
        {
            try { return ShaderMetadataAccess.EncodeProgram(envelope); }
            catch (System.Reflection.TargetInvocationException error)
            { throw new System.IO.InvalidDataException("Tessellation envelope round-trip failed.", error.InnerException); }
        }

        private static void ValidateTessellationNativeMetadata(AssetTypeValueField record, OriginalTessellationSourceData source, Dictionary<long, string> names)
        {
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            Require(groups.Count == source.Buffers.Count && groups.Count == bindings.Count, "Tessellation source buffer declarations are incomplete.");
            foreach (var descriptor in source.Buffers)
            {
                var group = groups.Single(value => Name(value, names) == descriptor.Layout.SourceBufferName);
                Require(Number(group, "m_Size") == descriptor.Layout.ByteSize && bindings.Count(value => Name(value, names) == descriptor.Layout.SourceBufferName
                    && Number(value, "m_Index") == descriptor.Register) == 1, "Tessellation native group name, size or slot changed.");
                string FieldKey(string name, int offset, int components, int rows, int count, int type) => name + ":" + offset + ":" + components + ":" + rows + ":" + count + ":" + type;
                var actual = Items(group, "m_VectorParams").Select(field => FieldKey(Name(field, names), Number(field, "m_Index"), Number(field, "m_Dim"), 0, Number(field, "m_ArraySize"), Number(field, "m_Type")))
                    .Concat(Items(group, "m_MatrixParams").Select(field => FieldKey(Name(field, names), Number(field, "m_Index"), 4, Number(field, "m_RowCount"), Number(field, "m_ArraySize"), Number(field, "m_Type"))));
                Require(actual.OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(descriptor.Layout.Members.Select(member => member.Parameter)
                    .Select(field => FieldKey(field.Semantic, field.ByteOffset, field.ComponentCount, field.MatrixRows, field.ArrayCount, (int)field.NumericType)).OrderBy(value => value, StringComparer.Ordinal)),
                    "Tessellation typed source fields changed.");
                var eye = descriptor.Layout.Members.Where(member => member.Parameter.Semantic == "unity_StereoEyeIndex").ToArray();
                Require(descriptor.ContainsAdaptedInt32Eye == (source.StereoInstancing && eye.Length != 0)
                    && (!descriptor.ContainsAdaptedInt32Eye || eye.Length == 1 && descriptor.Layout.ByteSize == 16
                        && descriptor.Layout.Members.Count == 1 && eye[0].Parameter.ByteOffset == 0
                        && eye[0].Parameter.ComponentCount == 1 && eye[0].Parameter.ArrayCount == 0
                        && eye[0].Parameter.MatrixRows == 0 && eye[0].Parameter.NumericType == UnityShaderNumericType.Int32),
                    "Tessellation adapted source eye descriptor changed.");
            }
            var actualTextures = Items(record, "m_TextureParams").Select(texture => Name(texture, names) + ":" + Number(texture, "m_Index") + ":" + Number(texture, "m_Dim") + ":" + Number(texture, "m_SamplerIndex"));
            Require(actualTextures.OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(source.Textures.Select(texture => texture.BindingName + ":" + texture.Register + ":" + texture.UnityDimension + ":" + texture.SamplerRegister).OrderBy(value => value, StringComparer.Ordinal)),
                "Tessellation typed source textures changed.");
            Require(Items(record, "m_Samplers").Select(sampler => Number(sampler, "bindPoint") + ":" + Get(sampler, "sampler").AsLong)
                .OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(source.InlineSamplers.Select(sampler => sampler.Register + ":" + sampler.Descriptor)
                    .OrderBy(value => value, StringComparer.Ordinal)), "Tessellation typed source inline sampler changed.");
        }
    }
}
