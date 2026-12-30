using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Selection and provenance only. The registration owns slot identity, pre-cull suppression and failure latching.
    internal sealed partial class OwnedShaderSelection : IDisposable
    {
        internal const string AuthoredPrimaryKind = "OriginalAuthoredSubshaderSelection";
        internal const string StereoModeKind = "OriginalStereoModeSelection";
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Multiview = "STEREO_MULTIVIEW_ON";
        private const string PrimaryTagPrefix = "ShaderConversionAuthoredPrimary_";
        private const int MaximumStageRecords = 2048;
        private PreparedRegistrationValidation preparedValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation validation) => preparedValidation = validation;
        private readonly Material material;
        private readonly Shader shader;
        private readonly ShaderConversionReport report;
        private readonly OriginalAuthoredSubshaderSelectionData authored;
        private readonly OriginalStereoModeSelectionData stereoModes;
        private readonly Action<Object> destroy;
        private readonly bool requiresMarker;
        private readonly ShaderRuntimeRequirement[] nativeRoutes;
        private readonly ShaderTagId lightModeTag, authoredTag;
        private readonly string[] keywordNames;
        private readonly StageSelectors[] selectors;
        private Material probe;
        private bool disposed;
        private int validationCount, lastFrame = -1, lastCameraId;
        private bool lastStereo;
        private string lastPhase;
        private string lastRendererType, lastDepthPrimingMode;
        private int lastRendererIdentity;
        private readonly Dictionary<string, object> matchingPrograms = new Dictionary<string, object>();

        private sealed class StageSelectors
        {
            internal string Stage;
            internal OriginalShaderStereoMode Mode;
            internal string[] Globals, Locals;
            internal OriginalStereoModeStageData[] Records;
            internal bool[] CurrentGlobals, CurrentLocals;
            internal bool[][] GlobalStates, LocalStates;
        }

        internal static bool IsRequired(ShaderConversionReport report) => report != null
            && report.RuntimeRequirements.Any(requirement => requirement.Kind == AuthoredPrimaryKind || requirement.Kind == StereoModeKind);

        internal static bool CanSupportReport(ShaderConversionReport report, out string reason, bool staticStereo = false)
        {
            reason = null;
            try { ValidateReport(report, staticStereo); return true; }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
        }

        internal static OwnedShaderSelection Create(Material actualOwnedMaterial, ShaderConversionReport report, Action<Object> destroy)
        {
            if (destroy == null) throw new ArgumentNullException(nameof(destroy));
            ValidateReport(report);
            if (!IsRequired(report)) throw new ArgumentException("A typed owned-selection requirement is required.", nameof(report));
            if (!actualOwnedMaterial || (actualOwnedMaterial.hideFlags & HideFlags.HideAndDontSave) != HideFlags.HideAndDontSave)
                throw new ArgumentException("Selection guards require a caller-owned hidden submission Material copy.", nameof(actualOwnedMaterial));
            var guard = new OwnedShaderSelection(actualOwnedMaterial, report, destroy);
            try
            {
                guard.probe = new Material(guard.shader) { name = "Owned shader selection probe", hideFlags = HideFlags.HideAndDontSave };
                SetKeyword(actualOwnedMaterial, Sps, false); SetKeyword(actualOwnedMaterial, Multiview, false);
                guard.SynchronizeProbeKeywords();
                guard.ValidateNativeMetadata();
                return guard;
            }
            catch (Exception failure)
            {
                try { guard.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException("Selection setup and native probe cleanup failed.", failure, cleanup); }
                throw;
            }
        }

        private OwnedShaderSelection(Material material, ShaderConversionReport report, Action<Object> destroy, RetainedCameraMaterialUse retained = null,
            RetainedStockMaterialUse stock = null, Camera stockCamera = null)
        {
            this.material = material; shader = material.shader; this.report = report; this.destroy = destroy; this.retained = retained;
            stockProjection = stock; this.stockCamera = stockCamera; stockStereo = stockCamera && stockCamera.stereoEnabled;
            if (!shader) throw new NotSupportedException("The owned submission Material has no native Shader.");
            authored = report.RuntimeRequirements.SingleOrDefault(requirement => requirement.Kind == AuthoredPrimaryKind)?.AuthoredSubshaderSelection;
            stereoModes = report.RuntimeRequirements.SingleOrDefault(requirement => requirement.Kind == StereoModeKind)?.StereoModeSelection;
            requiresMarker = report.RuntimeRequirements.Any(requirement => requirement.Kind == "MaterialKeyword");
            nativeRoutes = (retained?.Owner.Owner.Artifact.Proof.CameraRequirements ?? report.RuntimeRequirements)
                .Where(requirement => requirement.Kind == "PassRouting").ToArray();
            lightModeTag = new ShaderTagId("LightMode");
            authoredTag = authored == null ? default(ShaderTagId) : new ShaderTagId(authored.TagName);
            keywordNames = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            selectors = stereoModes == null ? new StageSelectors[0] : stereoModes.Stages
                .Where(stage => (retained == null || stage.SubShaderIndex == 0 && stage.PassIndex == 0)
                    && stage.CompatibilityStage != null)
                .GroupBy(stage => new { stage.Stage, stage.Mode }).Select(group =>
                {
                    var records = group.ToArray();
                    var globals = stock == null ? VariableKeywords(records.Select(record => record.GlobalKeywords))
                        : CompleteFeatureKeywords(records.Select(record => record.GlobalKeywords));
                    var locals = stock == null ? VariableKeywords(records.Select(record => record.LocalKeywords))
                        : CompleteFeatureKeywords(records.Select(record => record.LocalKeywords));
                    return new StageSelectors { Stage = group.Key.Stage, Mode = group.Key.Mode, Records = records,
                        Globals = globals, Locals = locals, CurrentGlobals = new bool[globals.Length], CurrentLocals = new bool[locals.Length],
                        GlobalStates = records.Select(record => globals.Select(record.GlobalKeywords.Contains).ToArray()).ToArray(),
                        LocalStates = records.Select(record => locals.Select(record.LocalKeywords.Contains).ToArray()).ToArray() };
                }).ToArray();
        }

        internal void Validate(Camera camera, bool? activeStereo = null)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OwnedShaderSelection));
            Require(camera && camera.isActiveAndEnabled, "Owned shader selection needs the actual active camera.");
            if (stockProjection != null) { ValidateRetainedStockStereo(camera, activeStereo); return; }
            if (preparedValidation?.RequiresStructuralValidation == false)
            {
                bool approvedStereo = activeStereo ?? camera.stereoEnabled;
                SetKeyword(material, Sps, false); SetKeyword(material, Multiview, false);
                if (stereoModes != null) SetKeyword(material, Spi, approvedStereo);
                RecordCameraSelection(camera, activeStereo, approvedStereo);
                return;
            }
            Require(material && material.shader == shader && probe && probe.shader == shader,
                "An owned shader-selection Material or Shader identity changed; retire its registration.");
            Require(!Shader.IsKeywordEnabled(Sps) && !Shader.IsKeywordEnabled(Multiview),
                "Original SPS or multiview globals conflict with the owned compatibility mode.");
            bool stereo = activeStereo ?? camera.stereoEnabled;
            if (stereo)
                Require(camera.stereoEnabled && XRSettings.enabled
                    && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced,
                    "Owned stereo selection requires the actual two-eye single-pass-instanced camera.");
            if (requiresMarker)
                Require(material.IsKeywordEnabled(SupportContract.Keyword), "The owned compatibility keyword was disabled.");
            SetKeyword(material, Sps, false); SetKeyword(material, Multiview, false);
            if (stereoModes != null)
            {
                Require(shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid && shader.keywordSpace.FindKeyword(Spi).isValid,
                    "The native Shader lost its complete compatibility mode selectors.");
                SetKeyword(material, Spi, stereo);
                matchingPrograms.Clear();
                var sourceMode = stereo ? OriginalShaderStereoMode.Sps : OriginalShaderStereoMode.Mono;
                foreach (var stage in selectors)
                {
                    if (stage.Mode != sourceMode) continue;
                    for (int index = 0; index < stage.Globals.Length; index++) stage.CurrentGlobals[index] = EffectiveGlobal(stage.Globals[index]);
                    for (int index = 0; index < stage.Locals.Length; index++) stage.CurrentLocals[index] = material.IsKeywordEnabled(stage.Locals[index]);
                    int count = 0;
                    for (int index = 0; index < stage.Records.Length; index++)
                        if (stage.CurrentGlobals.SequenceEqual(stage.GlobalStates[index]) && stage.CurrentLocals.SequenceEqual(stage.LocalStates[index])) count++;
                    Require(count != 0, "The owned Material's current feature state has no complete compatibility " + stage.Stage + " cohort.");
                    matchingPrograms[stage.Stage] = count;
                }
                Require(matchingPrograms.ContainsKey("Vertex") && matchingPrograms.ContainsKey("Fragment"),
                    "The current compatibility mode has no complete vertex/fragment cohort.");
            }
            SynchronizeProbeKeywords();
            ValidateNativeMetadata();
            if (authored != null) ValidateColorPassScope(camera);
            RecordCameraSelection(camera, activeStereo, stereo);
        }

        private void RecordCameraSelection(Camera camera, bool? activeStereo, bool stereo)
        {
            lastFrame = Time.frameCount; lastCameraId = camera.GetInstanceID(); lastStereo = stereo;
            lastPhase = activeStereo.HasValue ? "service-frame" : "before-culling"; validationCount++;
        }

        internal void ValidateRenderer(Renderer renderer)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OwnedShaderSelection));
            Require(renderer, "An owned shader-selection renderer was destroyed; retire its registration.");
            if (authored == null) return;
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Require(asset, "Dormant dependency execution requires the current qualified URP pipeline.");
        }

        private void ValidateColorPassScope(Camera camera)
        {
            Require(material.renderQueue >= RenderQueueRange.opaque.lowerBound
                && material.renderQueue <= RenderQueueRange.transparent.upperBound,
                "The authored Material is outside the supported ordinary rendering queues.");
            lastRendererType = null; lastRendererIdentity = 0;
            lastDepthPrimingMode = "NotRequiredTransparent";
            if (material.renderQueue > RenderQueueRange.opaque.upperBound) return;
            var additional = camera.GetComponent<UniversalAdditionalCameraData>();
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            var renderer = additional ? additional.scriptableRenderer : asset ? asset.GetRenderer(-1) : null;
            var universal = renderer as UniversalRenderer;
            lastRendererType = renderer?.GetType().FullName;
            lastRendererIdentity = renderer == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(renderer);
            lastDepthPrimingMode = universal == null ? "Unavailable" : universal.depthPrimingMode.ToString();
            Require(universal != null && universal.depthPrimingMode == DepthPrimingMode.Disabled,
                "Opaque dependency selection without a depth prepass requires depth priming Disabled on the current camera's UniversalRenderer.");
        }

        private bool EffectiveGlobal(string name) => Shader.IsKeywordEnabled(name) || material.IsKeywordEnabled(name);

        private void SynchronizeProbeKeywords()
        {
            foreach (string name in keywordNames) SetKeyword(probe, name, material.IsKeywordEnabled(name));
        }

        private static void SetKeyword(Material target, string name, bool enabled)
        {
            if (target.IsKeywordEnabled(name) == enabled) return;
            if (enabled) target.EnableKeyword(name); else target.DisableKeyword(name);
        }

        private void ValidateNativeMetadata()
        {
            if (stockProjection != null) { ValidateRetainedStockStereoNativeMetadata(); return; }
            if (retained != null) { ValidateRetainedNativeMetadata(); return; }
            Require(shader && shader.isSupported && material && material.shader == shader && probe && probe.shader == shader,
                "The owned Shader has no supported native program or lost its Material identity.");
            Require(shader.subshaderCount > 0 && shader.GetPassCountInSubshader(0) == 1 && material.passCount == 1 && probe.passCount == 1,
                "Owned selection currently requires one active native color pass in authored SubShader zero.");
            string mode = shader.FindPassTagValue(0, 0, lightModeTag).name;
            if (nativeRoutes.Length != 0)
            {
                foreach (var route in nativeRoutes)
                    Require((route.SubShaderIndex ?? 0) == 0 && (route.PassIndex ?? 0) == 0 && Same(mode, route.BindingName) && Same(mode, "ForwardBase"),
                        "Native color-pass routing differs from its exact report.");
            }
            else Require(IsStockColorMode(mode), "The native authored color pass has no supported ordinary route.");
            if (authored == null)
            {
                Require(shader.subshaderCount == 1, "Retained stereo mode selection currently requires one native SubShader.");
                return;
            }
            Require(shader.FindSubshaderTagValue(0, authoredTag).name == authored.TagValue,
                "The native Shader lost its source-bound authored-primary tag.");
            ValidateFallbacks(shader, authoredTag, lightModeTag, FallbackScope.ColorOnly);
            Require(probe.GetTag(authored.TagName, false, "") == authored.TagValue
                && material.GetTag(authored.TagName, false, "") == authored.TagValue,
                "The independent native probe and actual submission Material do not both select the exact authored primary.");
        }

        internal enum FallbackScope { PrimaryTagOnly, ColorOnly, RetainedForward }

        internal static void ValidateFallbacks(Shader shader, ShaderTagId authoredTag, ShaderTagId lightModeTag, FallbackScope scope)
        {
            for (int subshader = 1; subshader < shader.subshaderCount; subshader++)
            {
                Require(string.IsNullOrEmpty(shader.FindSubshaderTagValue(subshader, authoredTag).name),
                    "An appended fallback SubShader carries the private authored-primary key.");
                if (scope == FallbackScope.PrimaryTagOnly) continue;
                for (int pass = 0; pass < shader.GetPassCountInSubshader(subshader); pass++)
                {
                    string mode = shader.FindPassTagValue(subshader, pass, lightModeTag).name;
                    // Only the retained owner checks both primary selections, submits
                    // the private forward draw and guards live shadow demand before
                    // culling. A dormant caster is not a shadow-absence certificate.
                    if (scope == FallbackScope.RetainedForward && (Same(mode, "Deferred") || Same(mode, "ShadowCaster"))) continue;
                    Require(IsDormantColorMode(mode),
                        "A native fallback exposes a non-color or unknown inherited pass; its dependencies remain unresolved.");
                }
            }
        }

        internal IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["RetainedCameraOnly"] = retained != null,
            ["StockPrivateStereoProjection"] = stockProjection != null,
            ["StockSourceShaderSha256"] = stockProjection?.Shader.PreparedShader.StereoSelection?.SourceShaderSha256,
            ["CompleteOriginalShaderFulfilled"] = false,
            ["RetainedSourceShaderSha256"] = retained?.Owner.Owner.Artifact.Proof.SourceShaderSha256,
            ["PrivateShaderPathId"] = retained?.Owner.Owner.Artifact.PrivateShaderPathId ?? stockProjection?.Shader.PreparedShader.PrivateShaderPathId,
            ["PrivateShaderSha256"] = retained?.Owner.Owner.Artifact.PrivateShaderSha256 ?? stockProjection?.Shader.PreparedShader.PrivateShaderSha256,
            ["HeldOriginalRequirements"] = retained?.Owner.Owner.Artifact.Proof.HeldRequirements.Select(requirement => new
                { requirement.Kind, requirement.BindingName, requirement.Detail, requirement.SubShaderIndex, requirement.PassIndex }).ToArray(),
            ["Disposed"] = disposed, ["ShaderInstanceId"] = shader ? shader.GetInstanceID() : 0,
            ["MaterialInstanceId"] = material ? material.GetInstanceID() : 0, ["ProbeInstanceId"] = probe ? probe.GetInstanceID() : 0,
            ["SerializedFile"] = report.SerializedFile, ["ShaderPathId"] = report.ShaderPathId,
            ["SourceShaderSha256"] = authored?.SourceShaderSha256, ["PropertyMetadataSha256"] = stereoModes?.OriginalPropertyMetadataSha256,
            ["ValidationCount"] = validationCount, ["LastValidationFrame"] = lastFrame,
            ["LastValidationCameraId"] = lastCameraId, ["LastValidationMode"] = lastStereo ? "SPI" : "MONO",
            ["LastValidationPhase"] = lastPhase, ["CompatibleProgramCounts"] = stockProjection == null ? new Dictionary<string, object>(matchingPrograms)
                : new Dictionary<string, object> { ["Vertex"] = stockVertexMatches, ["Fragment"] = stockFragmentMatches },
            ["CurrentRendererType"] = lastRendererType, ["CurrentRendererIdentity"] = lastRendererIdentity,
            ["OpaqueDepthPrimingMode"] = lastDepthPrimingMode,
            ["SelectedCompiledProgramGetterAvailable"] = false, ["DrawSubmissionProvedByThisGuard"] = false
        };

        public void Dispose()
        {
            if (disposed) return;
            if (probe) destroy(probe);
            if (originalProbe) destroy(originalProbe);
            if (retainedLease) { retained.Association.Release(material, probe, originalProbe); retainedLease = false; }
            originalProbe = null; probe = null; disposed = true;
        }

        private static bool IsDormantColorMode(string mode) => IsStockColorMode(mode) || Same(mode, "ForwardBase")
            || Same(mode, "ForwardAdd") || Same(mode, "Vertex") || Same(mode, "VertexLM") || Same(mode, "VertexLMRGBM");

        private static void ValidateReport(ShaderConversionReport report, bool staticStereo = false)
        {
            Require(report != null, "An exact conversion report is required for owned shader selection.");
            var authoredRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == AuthoredPrimaryKind).ToArray();
            var stereoRequirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == StereoModeKind).ToArray();
            Require(authoredRequirements.Length <= 1 && stereoRequirements.Length <= 1, "Duplicate typed shader-selection requirements are unsupported.");
            foreach (var requirement in authoredRequirements)
            {
                var data = requirement.AuthoredSubshaderSelection;
                if (data != null && (data.AuthoredSubshaderCount != 1 || data.AuthoredPassLightModes?.Count != 1
                    || data.AuthoredPasses?.Count != 1))
                    throw new NotSupportedException("Ordinary owned shader selection requires one authored SubShader and one complete color pass; this report retains additional authored roles that require a separate execution owner.");
                if (data?.AuthoredPasses?.Count == 1 && data.AuthoredPasses[0] != null && data.AuthoredPasses[0].StoredStages != null
                    && !data.AuthoredPasses[0].StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" }))
                    throw new NotSupportedException("Ordinary owned shader selection requires its complete vertex/fragment pass; additional stored stages require a separately qualified geometry or tessellation execution owner.");
                Require(data != null && requirement.BindingName == data.TagName && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                    && data.AuthoredSubshaderCount == 1 && data.AuthoredPassLightModes != null && data.AuthoredPassLightModes.Count == 1
                    && data.AuthoredPasses != null && data.AuthoredPasses.Count == 1
                    && data.AuthoredPasses[0].SubShaderIndex == 0 && data.AuthoredPasses[0].PassIndex == 0
                    && data.AuthoredPasses[0].SerializedType == 0
                    && data.AuthoredPasses[0].StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" })
                    && Hash(data.SourceShaderSha256) && Hash(data.DependenciesSha256) && Hash(data.ParsedDependenciesSha256)
                    && data.TagName != null && data.TagName.StartsWith(PrimaryTagPrefix, StringComparison.Ordinal)
                    && Hash(data.TagName.Substring(PrimaryTagPrefix.Length))
                    && data.TagValue == "0:" + data.SourceShaderSha256 && data.DependencyRootCount >= 0
                    && (IsStockColorMode(data.AuthoredPassLightModes[0]) || Same(data.AuthoredPassLightModes[0], "ForwardBase")),
                    "Missing or inconsistent source-bound authored-primary selection data.");
            }
            foreach (var requirement in stereoRequirements)
            {
                var data = requirement.StereoModeSelection;
                var occurrences = report.StructuralStageOccurrences;
                Require(requirement.BindingName == SupportContract.Keyword && data != null && data.FormatVersion == 1
                    && Hash(data.OriginalPropertyMetadataSha256) && data.Stages != null && data.Stages.Count > 0 && data.Stages.Count <= MaximumStageRecords
                    && occurrences != null && occurrences.FormatVersion == 1 && occurrences.SourceUnityVersion == data.SourceUnityVersion
                    && occurrences.Stages.Count == report.StageConversions.Count
                    && report.RuntimeRequirements.Count(item => item.Kind == "MaterialKeyword" && item.BindingName == SupportContract.Keyword) == 1,
                    "Missing or inconsistent retained stereo-mode selection provenance.");
                var retained = staticStereo ? report.RuntimeRequirements.FirstOrDefault(value => value.Kind == "RetainedObjectInstancingSelection")?.ObjectInstancingSelection : null;
                var identities = new HashSet<string>(StringComparer.Ordinal);
                foreach (var stage in data.Stages)
                {
                    Require(stage != null && stage.SubShaderIndex == 0 && stage.PassIndex == 0
                        && (stage.Stage == "Vertex" || stage.Stage == "Fragment") && Enum.IsDefined(typeof(OriginalShaderStereoMode), stage.Mode)
                        && stage.HardwareTier >= 0 && stage.HardwareTier <= 3 && stage.OriginalRecordIndex >= 0
                        && stage.OriginalProgramIndex >= 0 && stage.OriginalProgramIndex < report.OriginalProgramCount
                        && (stage.Stage == "Vertex" ? stage.GpuProgramType == 15 || stage.GpuProgramType == 16 : stage.GpuProgramType == 17 || stage.GpuProgramType == 18)
                        && Hash(stage.OriginalRecordSha256) && Hash(stage.OriginalProgramSha256) && Hash(stage.OriginalDxbcSha256)
                        && stage.GlobalKeywords != null && stage.LocalKeywords != null
                        && stage.GlobalKeywords.Count + stage.LocalKeywords.Count <= 256
                        && stage.GlobalKeywords.Concat(stage.LocalKeywords).All(name => !string.IsNullOrEmpty(name) && name != SupportContract.Keyword)
                        && stage.GlobalKeywords.Concat(stage.LocalKeywords).Distinct(StringComparer.Ordinal).Count() == stage.GlobalKeywords.Count + stage.LocalKeywords.Count
                        && !stage.LocalKeywords.Any(IsStereoKeyword)
                        && !stage.LocalKeywords.Any(IsObjectInstancingKeyword)
                        && !stage.GlobalKeywords.Any(name => IsObjectInstancingKeyword(name) && (name != "INSTANCING_ON" || retained == null))
                        && identities.Add(stage.Stage + ":" + stage.OriginalRecordIndex),
                        "Invalid or duplicate retained stereo-mode stage record.");
                    Require(stage.GlobalKeywords.Count(IsStereoKeyword) == (stage.Mode == OriginalShaderStereoMode.Mono ? 0 : 1)
                        && (stage.Mode == OriginalShaderStereoMode.Mono || stage.GlobalKeywords.Contains(stage.Mode == OriginalShaderStereoMode.Sps ? Sps
                            : stage.Mode == OriginalShaderStereoMode.Spi ? Spi : Multiview)), "The typed mode disagrees with its original record selectors.");
                    bool converted = !stage.GlobalKeywords.Contains("INSTANCING_ON")
                        && (stage.Mode == OriginalShaderStereoMode.Mono || stage.Mode == OriginalShaderStereoMode.Sps);
                    var occurrence = stage.CompatibilityStage;
                    Require((occurrence != null) == converted, "A retained original mode has an invalid compatibility occurrence association.");
                    if (!converted) continue;
                    int index = -1;
                    for (int item = 0; item < occurrences.Stages.Count; item++)
                        if (ReferenceEquals(occurrences.Stages[item], occurrence)) { index = item; break; }
                    Require(index >= 0 && occurrence.SubShaderIndex == stage.SubShaderIndex && occurrence.PassIndex == stage.PassIndex
                        && occurrence.Stage == stage.Stage && occurrence.OriginalRecordIndex == stage.OriginalRecordIndex
                        && occurrence.OriginalProgramIndex == stage.OriginalProgramIndex && occurrence.OriginalRecordSha256 == stage.OriginalRecordSha256
                        && Hash(occurrence.AddedRecordSha256) && occurrence.AddedProgramIndex >= report.OriginalProgramCount
                        && occurrence.AddedProgramIndex < report.OutputProgramCount && occurrence.StereoInstancing == (stage.Mode == OriginalShaderStereoMode.Sps),
                        "The typed original mode is not bound to its owning report's exact appended occurrence.");
                    var conversion = report.StageConversions[index];
                    Require(conversion.Stage == stage.Stage && conversion.OriginalProgramIndex == stage.OriginalProgramIndex
                        && conversion.OriginalProgramSha256 == stage.OriginalDxbcSha256 && Hash(conversion.OutputProgramSha256)
                        && conversion.StereoInstancing == occurrence.StereoInstancing, "The appended occurrence disagrees with its verified DXBC transformation.");
                }
                Require(data.Stages.Count(stage => stage.CompatibilityStage != null) == occurrences.Stages.Count,
                    "The typed stereo-selection plan omits or adds report compatibility occurrences.");
                Require(data.Stages.GroupBy(stage => stage.OriginalProgramIndex).All(group => group.Select(stage => stage.OriginalProgramSha256).Distinct(StringComparer.Ordinal).Count() == 1
                    && group.Select(stage => stage.OriginalDxbcSha256).Distinct(StringComparer.Ordinal).Count() == 1),
                    "A shared original program index has inconsistent complete-program identities.");
                foreach (string stage in new[] { "Vertex", "Fragment" })
                {
                    var mono = data.Stages.Where(value => value.Stage == stage && value.Mode == OriginalShaderStereoMode.Mono).ToArray();
                    var sps = data.Stages.Where(value => value.Stage == stage && value.Mode == OriginalShaderStereoMode.Sps).ToArray();
                    Require(mono.Length != 0 && mono.Select(Family).Distinct(StringComparer.Ordinal).Count() == mono.Length
                        && sps.Select(Family).Distinct(StringComparer.Ordinal).Count() == sps.Length
                        && new HashSet<string>(mono.Select(Family), StringComparer.Ordinal).SetEquals(sps.Select(Family)),
                        "Retained stereo selection requires a complete unique MONO/SPS family per stage, model and hardware tier.");
                }
            }
        }

        private static string Family(OriginalStereoModeStageData stage) => stage.HardwareTier + ":" + stage.GpuProgramType + ":"
            + string.Join(",", stage.GlobalKeywords.Where(name => !IsStereoKeyword(name)).OrderBy(name => name, StringComparer.Ordinal))
            + "|" + string.Join(",", stage.LocalKeywords.OrderBy(name => name, StringComparer.Ordinal));
        private static string[] VariableKeywords(IEnumerable<IReadOnlyList<string>> records)
        {
            var values = records.Select(record => new HashSet<string>(record.Where(name => !IsStereoKeyword(name)), StringComparer.Ordinal)).ToArray();
            var common = new HashSet<string>(values[0], StringComparer.Ordinal);
            foreach (var value in values) common.IntersectWith(value);
            return values.SelectMany(value => value).Distinct(StringComparer.Ordinal).Where(name => !common.Contains(name)).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }
        private static bool IsStereoKeyword(string name) => name == Sps || name == Spi || name == Multiview;
        private static bool IsObjectInstancingKeyword(string name) => name == "INSTANCING_ON" || name == "PROCEDURAL_INSTANCING_ON" || name == "DOTS_INSTANCING_ON";
        internal static bool IsStockColorMode(string mode) => string.IsNullOrEmpty(mode) || Same(mode, "SRPDefaultUnlit") || Same(mode, "UniversalForward") || Same(mode, "UniversalForwardOnly");
        private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        private static bool Hash(string value) => value != null && value.Length == 64 && value.All(character => character >= '0' && character <= '9' || character >= 'a' && character <= 'f');
        private static void Require(bool value, string reason) { if (!value) throw new NotSupportedException(reason); }
    }
}
