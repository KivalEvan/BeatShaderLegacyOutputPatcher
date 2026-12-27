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
        internal bool AssociatedCameraFeatureSelection;
        internal PreviewStoredNativeMaterialOwner AssociatedCameraMaterialOwner;
        internal PreviewMaterialColorCopy AssociatedCameraColorCopy;

        /// <summary>Tries a selector-only ordinary camera family with complete original/output program associations.</summary>
        /// <param name="bytes">Converted artifact retaining every original program, selector and local Material owner.</param>
        /// <param name="report">Exact report with source indices and raw-DXBC hashes for every added vertex/fragment occurrence.</param>
        /// <param name="family">Immutable family on success; null for another source, topology or an older unassociated report.</param>
        /// <returns>True after intrinsic rewrite regeneration and complete program, binding, feature-scope and stored-owner metadata qualification.</returns>
        /// <remarks>Resolve with an exact stored/native owning getter. Preserve the source Material's instancing capability;
        /// the selected ordinary static submission uses an owned non-instanced copy and source programs with no object-instancing selectors. Every varying
        /// feature is resolved from the actual Material/global keyword state and revalidated through release. A separate complete
        /// typed named-global certificate may additionally qualify an undeclared Texture2D and its Float32 transform, including a
        /// zero-feature cohort. Every stored owner must lack both values; exact current global identity/words and native absence are
        /// retained, with no defaults or pixels supplied. Other sources remain selector-only with their existing provider checks.
        /// This grants no other-pass scheduling or native rendering admission.
        /// A standalone structural-SPS camera-depth profile also retains each original MONO/SPS cohort and proves its complete
        /// structural regeneration. It demands array depth only when the effective selected cohort reads it; true-soft native
        /// skinned delivery remains unsupported. No feature keyword is enabled, disabled or assigned a default.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">An eligible source association, binding, scope or selector disagrees.</exception>
        /// <exception cref="NotSupportedException">A stored executable or selected input requires another supported profile.</exception>
        public static bool TryReadAssociatedCameraMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out family, null);

        internal static bool TryReadAssociatedCameraMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!HasNativeAuthoredMaterialGroupReport(report)) return false;
            // This explicit conversion keeps an unexposed producer in the complete native
            // Props group. Its separate mixed-group family must establish owner/slot delivery.
            if (report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoRetainedMixedProps")) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count > 0 && subs.Count <= 64, "Associated camera source has an invalid subshader count.");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count > 0 && passes.Count <= 64, "Associated camera source has an invalid primary pass count.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var cameras = passes.Select((pass, index) => new { pass, index }).Where(item => IsAssociatedCameraPass(item.pass, legacy)).ToArray();
                if (cameras.Length != 1) return null;
                var camera = cameras[0];
                var cohorts = ReadMaterialFeatureCohorts(camera.pass, legacy);
                bool structuralDepth = HasAssociatedCameraSpsDepthSource(tree, report, legacy);
                if (cohorts.Features.Length == 0 && !HasNamedGlobalCameraInputs(report) || cohorts.RetainsInstancing || !HasAssociatedCameraMonoSource(tree, legacy, structuralDepth)) return null;
                ValidateAssociatedCameraProgramsCore(tree, report, legacy, assets.file.Metadata.UnityVersion, structuralDepth);
                var scopes = ReadAssociatedCameraKeywordScopes(camera.pass, legacy, cohorts.Features);
                bool currentBloom = false;
                foreach (var states in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, camera.index, states, namedGlobalCameraInputs: HasNamedGlobalCameraInputs(report));
                    contract.NamedGlobalCameraInputs = ReadNamedGlobalCameraInputs(tree, report, contract, assets, manager);
                    if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                    Require(contract.HasNonInstancedViewer && !contract.Buffers.Any(buffer => buffer.DeferredOriginalInstancing)
                        && contract.Capture == null && !contract.OriginalSpsView && !contract.Original2021DiagnosticView,
                        "Associated camera features require their ordinary non-object-instanced current input contract.");
                    bool qualifiedBloom = QualifyCurrentBloomFog(tree, report, contract, assets.file.Metadata.UnityVersion);
                    if (currentBloom) Require(qualifiedBloom, "Current bloom input qualification differs across selected cohorts.");
                    Require(contract.NamedGlobalCameraInputs == null || !qualifiedBloom, "Named globals cannot replace current-camera bloom inputs.");
                    currentBloom |= qualifiedBloom;
                }
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                    .Where(info =>
                    {
                        var material = manager.GetBaseField(assets, info);
                        return Number(Get(material, "m_Shader"), "m_FileID") == 0
                            && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId;
                    }).Select(info => info.PathId).ToArray();
                Require(owners.Length != 0, "Associated camera features have no exact stored local Material owners.");
                var namedInputs = HasNamedGlobalCameraInputs(report) ? report.RuntimeRequirements.Where(requirement => requirement.Kind == NamedGlobalTextureTransform)
                    .SelectMany(requirement => new[] { requirement.BindingName, requirement.NativeTexture.BindingName }).Distinct(StringComparer.Ordinal).ToArray() : Array.Empty<string>();
                var unexposed = currentBloom ? ReadCurrentBloomUnexposedInputs(tree, assets, manager, report, camera.index, cohorts.States) : namedInputs;
                return new PreviewMaterialPassFamily(bytes, report, new[] { camera.index }, cohorts.Features, unexposed, singlePassNativeInputs: currentBloom || namedInputs.Length != 0,
                    retainOriginalInstancingCapability: true, snapshot: snapshot, keywordOverridability: scopes,
                    associatedCameraMaterialOwners: owners);
            });
            return family != null;
        }

        private static bool HasAssociatedCameraSpsDepthSource(AssetTypeValueField tree, ShaderConversionReport report, bool legacy)
        {
            if (report.MonoToSpi != null || ReadSerializationSchema(tree).IsPlayer
                || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture" && requirement.BindingName == "_CameraDepthTexture")) return false;
            var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
            if (subs.Count != 1 || Items(subs[0], "m_Passes").Count != 1 || Get(parsed, "m_FallbackName").AsString.Length != 0) return false;
            var pass = Items(subs[0], "m_Passes")[0];
            if (!IsAssociatedCameraPass(pass, legacy) || !HasAssociatedCameraMonoSource(tree, legacy, true)) return false;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            return new[] { "progVertex", "progFragment" }.All(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Any(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("UNITY_SINGLE_PASS_STEREO")));
        }

        private static bool HasAssociatedCameraMonoSource(AssetTypeValueField tree, bool legacy, bool allowOriginalSps = false)
        {
            foreach (var sub in Items(Get(tree, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(sub, "m_Passes"))
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(pass, stage), "m_SubPrograms")))
                {
                    var keys = Keywords(record, names, legacy);
                    if (!keys.Contains(SupportContract.Keyword) && keys.Any(key => !allowOriginalSps && key == "UNITY_SINGLE_PASS_STEREO"
                        || key == "STEREO_INSTANCING_ON" || key == "STEREO_MULTIVIEW_ON" || IsObjectInstancingSelector(key))) return false;
                }
            }
            return true;
        }

        private static bool IsAssociatedCameraPass(AssetTypeValueField pass, bool legacy)
        {
            if (Number(pass, "m_Type") != 0) return false;
            var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            Require(modes.Length <= 1, "Associated camera pass has conflicting LightMode tags.");
            string mode = modes.Length == 0 ? "" : modes[0];
            if (mode.Length != 0 && !mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && !mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)) return false;
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            return new[] { "progVertex", "progFragment" }.All(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Any(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")));
        }

        private static IReadOnlyDictionary<string, bool> ReadAssociatedCameraKeywordScopes(AssetTypeValueField pass,
            bool legacy, string[] features) => ReadAssociatedCameraKeywordScopes(new[] { pass }, legacy, features);

        private static IReadOnlyDictionary<string, bool> ReadAssociatedCameraKeywordScopes(IEnumerable<AssetTypeValueField> passes,
            bool legacy, string[] features)
        {
            var global = new HashSet<string>(StringComparer.Ordinal);
            var local = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pass in passes)
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (var stage in new[] { "progVertex", "progFragment" })
                foreach (var record in Items(Get(pass, stage), "m_SubPrograms"))
                {
                    foreach (var index in Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices"))
                        global.Add(names[index.AsInt]);
                    if (!legacy)
                        foreach (var index in Items(record, "m_LocalKeywordIndices")) local.Add(names[index.AsInt]);
                }
            }
            var result = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (string feature in features)
            {
                bool overridable = global.Contains(feature);
                Require(overridable != local.Contains(feature), "Associated camera feature has missing or conflicting native keyword scope: " + feature);
                result.Add(feature, overridable);
            }
            return result;
        }

        internal static PreviewMonoShaderContract[] ReadAssociatedCameraMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                Require(HasNativeAuthoredMaterialGroupReport(report), "Associated camera features require complete original/output program associations.");
                bool legacy = UsesLegacyKeywordSchema(tree);
                var primary = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                var cameras = primary.Select((pass, index) => new { pass, index }).Where(item => IsAssociatedCameraPass(item.pass, legacy)).ToArray();
                Require(passes.Length == 1 && cameras.Length == 1 && cameras[0].index == passes[0],
                    "Associated camera features lost their unique exact primary camera pass.");
                var cohorts = ReadMaterialFeatureCohorts(cameras[0].pass, legacy);
                bool structuralDepth = HasAssociatedCameraSpsDepthSource(tree, report, legacy);
                Require(!cohorts.RetainsInstancing && HasAssociatedCameraMonoSource(tree, legacy, structuralDepth),
                    "Associated camera features cannot retain original object-instancing selectors or producers.");
                var features = cohorts.Features;
                Require(states != null && new HashSet<string>(features, StringComparer.Ordinal).SetEquals(states.Keys),
                    "Associated camera features require every actual varying selector, without extra or missing dimensions.");
                ValidateAssociatedCameraProgramsCore(tree, report, legacy, assets.file.Metadata.UnityVersion, structuralDepth);
                var contract = ReadTree(tree, report, legacy, passes[0], states, namedGlobalCameraInputs: HasNamedGlobalCameraInputs(report));
                if (contract.LegacyParticleArrayDepth) ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                contract.CurrentBloomFog = QualifyCurrentBloomFog(tree, report, contract, assets.file.Metadata.UnityVersion);
                if (contract.CurrentBloomFog)
                    contract.CurrentBloomNeedsFogValues = contract.Buffers.SelectMany(buffer => buffer.Fields).Any(field => BloomFogValueNames.Contains(field.Name));
                contract.NamedGlobalCameraInputs = ReadNamedGlobalCameraInputs(tree, report, contract, assets, manager);
                RequireAssociatedCameraFieldProviders(contract, Get(tree, "m_ParsedForm"), states);
                contract.AssociatedCameraFeatureSelection = true;
                return new[] { contract };
            });

        private static void RequireAssociatedCameraFieldProviders(PreviewMonoShaderContract contract, AssetTypeValueField parsed,
            IReadOnlyDictionary<string, bool> states)
        {
            var properties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            foreach (var buffer in contract.Buffers)
            foreach (var field in buffer.Fields)
            {
                if (field.UnreadByProgram || field.UnconsumedVarying) continue;
                if (buffer.Name == "UnityFog")
                    throw new NotSupportedException("Selected ordinary camera fog field requires its unavailable original draw producer: "
                        + buffer.Name + "/" + field.Name + ".");
                if (PreviewMonoBindings.IsCurrentInput(field.Name) || PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name)
                    || contract.NamedGlobalCameraInputs?.Contains(buffer.Name, field) == true) continue;
                string property = field.Name.EndsWith("_ST", StringComparison.Ordinal) ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                if (contract.CurrentBloomFog && (field.Name == BloomRatioName || field.Name == BloomEyeName
                    || BloomFogValueNames.Contains(field.Name) || field.Name == "_DirectionalLightColors")) continue;
                if (contract.CurrentBloomFog && HasDeclaredScalarGlobal(contract, buffer, field)) continue;
                if (!properties.Contains(property))
                    throw new NotSupportedException("Selected ordinary camera field is unexposed and has no default preview input provider: "
                        + buffer.Name + "/" + field.Name + ". Effective selectors={" + string.Join(", ", states.OrderBy(state => state.Key, StringComparer.Ordinal)
                            .Select(state => state.Key + "=" + (state.Value ? "true" : "false"))) + "}.");
            }
        }

        private static bool HasDeclaredScalarGlobal(PreviewMonoShaderContract contract, Buffer buffer, Field field)
        {
            // Ordinary mod uniforms use the same named Unity global property before
            // and after conversion. An absent writer is native state, not a reason
            // to invent a value. The family and bindings separately guard stored
            // values, native Material properties, property blocks and draw lifetime.
            if (buffer.Name != "$Globals" || field.Type != 0 || field.Rows != 0 || field.ArraySize != 0
                || field.Count != 1 || field.Components < 1 || field.Components > 4) return false;
            return contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalGameValue"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == contract.PassIndex
                && requirement.BindingName == field.Name && requirement.NativeBuffer?.SourceBufferName == buffer.Name
                && requirement.NativeBuffer.ByteSize == buffer.Bytes && requirement.NativeBuffer.Members.Count == 1
                && requirement.NativeBuffer.Members.All(member => !member.IsMaterialProperty && member.Parameter != null
                    && member.Parameter.Semantic == field.Name && member.Parameter.ByteOffset == field.Offset
                    && member.Parameter.ComponentCount == field.Components && member.Parameter.MatrixRows == 0
                    && member.Parameter.ArrayCount == 0 && member.Parameter.NumericType == UnityShaderNumericType.Float32));
        }

        private static void ValidateAssociatedCameraPrograms(AssetTypeValueField tree, ShaderConversionReport report, bool legacy, string version)
            => ValidateAssociatedCameraProgramsCore(tree, report, legacy, version, false);

        private static void ValidateAssociatedCameraProgramsCore(AssetTypeValueField tree, ShaderConversionReport report, bool legacy, string version, bool structuralDepth, bool typedMonoCapture = false)
        {
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Associated camera complete program table differs from its report.");
            var envelopes = new Dictionary<int, UnityProgram>();
            var originals = new HashSet<int>(); var added = new HashSet<int>(); int sourceOccurrences = 0;
            foreach (var sub in Items(Get(tree, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(sub, "m_Passes"))
            {
                if (typedMonoCapture && Number(pass, "m_Type") == 2)
                {
                    Require(ReferenceEquals(sub, Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0])
                        && ReferenceEquals(pass, Items(sub, "m_Passes")[0]) && Number(pass, "m_ProgramMask") == 0
                        && Get(pass, "m_TextureName").AsString == "" && Get(pass, "m_UseName").AsString == ""
                        && pass.Children.Where(field => field.FieldName.StartsWith("prog", StringComparison.Ordinal))
                            .All(stage => Items(stage, "m_SubPrograms").Count == 0),
                        "Typed MONO capture association cannot skip an unknown or executable capture record.");
                    continue;
                }
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && (!schema.HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage => !pass.Children.Any(child => child.FieldName == stage)
                        || Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Associated camera proof requires complete ordinary vertex/fragment pass records without capture, UsePass or extra stages.");
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Items(Get(pass, stage), "m_SubPrograms");
                    Require(records.Count > 0 && records.Count <= 2048, "Associated camera stage record count is outside its complete bounded table.");
                    foreach (var record in records)
                    {
                        int index = Number(record, "m_BlobIndex");
                        Require(index >= 0 && index < programs.Length, "Associated camera record has no exact physical program.");
                        UnityProgram Envelope(int at)
                        {
                            if (!envelopes.TryGetValue(at, out var value))
                            {
                                value = ShaderMetadataAccess.ParseProgram(programs[at]);
                                var code = value.Dxbc;
                                var valid = D3D11ProgramValidator.Validate(code);
                                Require(valid.Success, "Associated camera executable is not completely understood: " + string.Join("; ", valid.Diagnostics));
                                envelopes.Add(at, value);
                            }
                            return value;
                        }
                        var envelope = Envelope(index);
                        ValidateAssociatedCameraEnvelope(envelope, programs[index], record, names, legacy, schema);
                        if (!Keywords(record, names, legacy).Contains(SupportContract.Keyword))
                        {
                            Require(index < report.OriginalProgramCount && !Keywords(record, names, legacy).Any(key => !structuralDepth && key == "UNITY_SINGLE_PASS_STEREO"
                                || key == "STEREO_INSTANCING_ON" || key == "STEREO_MULTIVIEW_ON" || IsObjectInstancingSelector(key)),
                                "Associated camera source is not an ordinary retained non-object-instanced MONO record.");
                            originals.Add(index); sourceOccurrences++; continue;
                        }
                        int conversionIndex = index - report.OriginalProgramCount;
                        Require(conversionIndex >= 0 && conversionIndex < report.StageConversions.Count && added.Add(index),
                            "Associated camera added program occurrence is missing or ambiguous.");
                        var conversion = report.StageConversions[conversionIndex];
                        bool vertex = stage == "progVertex"; int type = Number(record, "m_GpuProgramType");
                        uint token = (vertex ? 0x10000u : 0u) | (type == (vertex ? 15 : 17) ? 0x40u : 0x50u);
                        Require(conversion.OriginalProgramIndex.HasValue && conversion.Stage == (vertex ? "Vertex" : "Fragment")
                            && (type == (vertex ? 15 : 17) || type == (vertex ? 16 : 18)) && conversion.VersionToken == token
                            && conversion.StereoInstancing == Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON"),
                            "Associated camera report differs from its exact stage/model/stereo occurrence.");
                        int originalIndex = conversion.OriginalProgramIndex.Value;
                        var source = records.Where(candidate => Number(candidate, "m_BlobIndex") == originalIndex
                            && !Keywords(candidate, names, legacy).Contains(SupportContract.Keyword)
                            && Number(candidate, "m_GpuProgramType") == type && Number(candidate, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                            && AssociatedCameraSelectorsMatch(candidate, record, names, legacy, conversion.StereoInstancing, structuralDepth)).ToArray();
                        Require(source.Length == 1, "Associated camera program lacks one exact retained source selector/model/tier occurrence.");
                        int required = Number(source[0], "m_ShaderRequirements");
                        if (conversion.StereoInstancing)
                        {
                            required |= 1 << 11;
                            if (vertex) required |= 1 << 21;
                        }
                        if (typedMonoCapture && Items(record, "m_TextureParams").Any(texture => Name(texture, names) == "_GrabTexture"))
                            required |= 1 << 10;
                        Require((structuralDepth || Number(record, "m_ShaderRequirements") == required)
                            && (!structuralDepth || conversion.StereoInstancing == Keywords(source[0], names, legacy).Contains("UNITY_SINGLE_PASS_STEREO"))
                            && conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(Envelope(originalIndex).Dxbc)
                            && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(envelope.Dxbc),
                            "Associated camera source/output executable or native capability requirements differ from the report.");
                    }
                }
            }
            Require(sourceOccurrences == report.StageConversions.Count
                && originals.SetEquals(Enumerable.Range(0, report.OriginalProgramCount))
                && added.SetEquals(Enumerable.Range(report.OriginalProgramCount, report.StageConversions.Count)),
                "Associated camera report does not cover every retained original and added occurrence.");
            ValidateAssociatedCameraRegeneration(tree, report, legacy, version, programs, structuralDepth);
        }

        private static void ValidateAssociatedCameraRegeneration(AssetTypeValueField tree, ShaderConversionReport report,
            bool legacy, string version, byte[][] programs, bool structuralDepth = false)
        {
            // Retained source programs/records are the input witness. Replaying the existing
            // intrinsic/structural rule also checks its arithmetic/link proof; report hashes alone do not.
            var source = tree.Clone(); var schema = ReadSerializationSchema(source);
            foreach (var sub in Items(Get(source, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(sub, "m_Passes"))
            {
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var array = Get(Get(pass, stage), "m_SubPrograms")["Array"];
                    array.Children = array.Children.Where(record => !Keywords(record, names, legacy).Contains(SupportContract.Keyword)).ToList();
                }
                var nameArray = Get(pass, "m_NameIndices")["Array"];
                nameArray.Children = nameArray.Children.Where(pair => Get(pair, "first").AsString != SupportContract.Keyword
                    && Get(pair, "first").AsString != "STEREO_INSTANCING_ON").ToList();
            }
            var assembly = typeof(ShaderConversionReport).Assembly;
            var layout = ShaderMetadataAccess.ReadLayout(source, schema.EntrySize, version, true, false);
            ShaderMetadataAccess.WritePrograms(layout, programs.Take(report.OriginalProgramCount).ToArray());
            var regenerated = structuralDepth
                ? InvokeProof(assembly.GetType("ShaderConversion.StructuralShaderRule", true), "Patch", source, version, false)
                : InvokeProof(assembly.GetType("ShaderConversion.MonoToSpiShaderRule", true), "PrepareIntrinsic", source, version, false);
            var expected = ((IEnumerable)ProofMember(regenerated, "OutputPrograms")).Cast<byte[]>().ToArray();
            Require(expected.Length == programs.Length && expected.Select((program, index) => program.SequenceEqual(programs[index])).All(equal => equal),
                "Associated camera output differs from the intrinsic rewrite of its retained source programs.");
            var expectedSubs = Items(Get(source, "m_ParsedForm"), "m_SubShaders");
            var actualSubs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(expectedSubs.Count == actualSubs.Count, "Associated camera intrinsic rewrite changed subshader topology.");
            for (int sub = 0; sub < expectedSubs.Count; sub++)
            {
                var expectedPasses = Items(expectedSubs[sub], "m_Passes"); var actualPasses = Items(actualSubs[sub], "m_Passes");
                Require(expectedPasses.Count == actualPasses.Count, "Associated camera intrinsic rewrite changed pass topology.");
                for (int pass = 0; pass < expectedPasses.Count; pass++)
                {
                    var expectedNames = Items(expectedPasses[pass], "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    var actualIndices = Items(actualPasses[pass], "m_NameIndices").ToDictionary(pair => Get(pair, "first").AsString, pair => Number(pair, "second"), StringComparer.Ordinal);
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var before = Items(Get(expectedPasses[pass], stage), "m_SubPrograms"); var after = Items(Get(actualPasses[pass], stage), "m_SubPrograms");
                        Require(before.Count == after.Count, "Associated camera intrinsic stage occurrence count differs.");
                        for (int record = 0; record < before.Count; record++)
                        {
                            var normalized = before[record].Clone();
                            RemapAssociatedCameraNames(normalized, expectedNames, actualIndices);
                            Require(normalized.WriteToByteArray(false).SequenceEqual(after[record].WriteToByteArray(false)),
                                "Associated camera native record differs from the intrinsic rewrite of its retained source occurrence.");
                        }
                    }
                }
            }
        }

        private static void RemapAssociatedCameraNames(AssetTypeValueField field, Dictionary<long, string> names,
            Dictionary<string, int> indices)
        {
            if (field.FieldName == "m_NameIndex") field.AsInt = indices[names[field.AsInt]];
            else if (field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                foreach (var index in field["Array"].Children) index.AsInt = indices[names[index.AsInt]];
            else foreach (var child in field.Children) RemapAssociatedCameraNames(child, names, indices);
        }

        private static bool AssociatedCameraSelectorsMatch(AssetTypeValueField source, AssetTypeValueField added,
            Dictionary<long, string> names, bool legacy, bool stereo, bool structuralDepth = false)
        {
            string[] Global(AssetTypeValueField record) => Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(index => names[(long)index.AsInt]).ToArray();
            string[] Local(AssetTypeValueField record) => legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(index => names[(long)index.AsInt]).ToArray();
            var expected = Global(source).Select(key => structuralDepth && key == "UNITY_SINGLE_PASS_STEREO" ? "STEREO_INSTANCING_ON" : key)
                .Concat(stereo && !structuralDepth ? new[] { "STEREO_INSTANCING_ON", SupportContract.Keyword } : new[] { SupportContract.Keyword });
            return expected.OrderBy(key => key, StringComparer.Ordinal).SequenceEqual(Global(added).OrderBy(key => key, StringComparer.Ordinal))
                && Local(source).SequenceEqual(Local(added));
        }

        private static void ValidateAssociatedCameraEnvelope(UnityProgram envelope, byte[] bytes, AssetTypeValueField record,
            Dictionary<long, string> names, bool legacy, ShaderSerializationSchema schema)
        {
            Require(schema.SupportsEnvelope(envelope.Version)
                && ShaderMetadataAccess.EncodeProgram(envelope).SequenceEqual(bytes),
                "Associated camera program cannot round-trip under its exact embedded envelope schema.");
            var global = Items(record, legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(index => names[(long)index.AsInt]);
            var local = legacy ? Array.Empty<string>() : Items(record, "m_LocalKeywordIndices").Select(index => names[(long)index.AsInt]).ToArray();
            Require(Convert.ToInt64(envelope.ProgramType) == Number(record, "m_GpuProgramType")
                && envelope.Keywords.SequenceEqual(global)
                && envelope.LocalKeywords.SequenceEqual(local),
                "Associated camera envelope model or ordered selector scope differs from its exact record.");
            var bindings = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.UnityBindings", true);
            var rewrite = bindings.GetMethod("Rewrite", ProofMembers);
            var edits = Array.CreateInstance(rewrite.GetParameters()[3].ParameterType.GetGenericArguments()[0], 0);
            var unchanged = (byte[])InvokeProof(bindings, "Rewrite", envelope, record, (Func<long, string>)(index => names[index]), edits, new HashSet<string>(), null);
            Require(unchanged.SequenceEqual(envelope.Bindings),
                "Associated camera envelope native bindings differ from the complete metadata record.");
        }
    }
}
