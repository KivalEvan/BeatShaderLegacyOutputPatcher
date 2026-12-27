using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<Shader, LoadedOrdinaryCameraShader> ordinaryCameraShaders = new Dictionary<Shader, LoadedOrdinaryCameraShader>();
        private readonly Dictionary<Material, OrdinaryOptionalAudioMaterialCopy> ordinaryAudioCopies = new Dictionary<Material, OrdinaryOptionalAudioMaterialCopy>();

        /// <summary>Resolves one exact source/private ordinary Shader pair from this loaded prepared archive.</summary>
        /// <remarks>Main-thread admission only; no name join, native load, Material mutation or input producer is supplied.</remarks>
        public bool TryGetOrdinaryCameraShader(Shader originalShader, out LoadedOrdinaryCameraShader receipt)
        {
            CheckOwnerThread(); receipt = null;
            if (!originalShader || !ShaderReports.TryGetValue(originalShader, out var report)
                || !Prepared.OrdinaryCameraShaders.TryGetValue(report, out var artifact)) return false;
            if (!ordinaryCameraShaders.TryGetValue(originalShader, out receipt))
            {
                receipt = new LoadedOrdinaryCameraShader(this, artifact, originalShader,
                    Get(ShaderMemberId(report), artifact.PrivateShaderPathId) as Shader);
                ordinaryCameraShaders.Add(originalShader, receipt);
            }
            receipt.Validate(); return true;
        }

        /// <summary>Checks the complete selected scene root for existing ordinary camera-set projections.</summary>
        /// <remarks>The full conversion and native map remain authoritative. Unselected reports do not grant or reject
        /// this scope; every selected report and its exact loaded private projection must independently qualify.
        /// Registration still validates and publishes the complete original renderer arrays before any draw.</remarks>
        public bool CanSupportOrdinaryCameraSetOwnedRoot(GameObject root, INativeShaderResources nativeResources, out string reason)
            => CanSupportOrdinaryCameraSetOwnedRoot(root, nativeResources, out reason, PreparedInactiveDescendantPolicy.RequireAllRenderers);

        /// <summary>Checks exact ordinary roles while separately owning explicitly deferred static descendants.</summary>
        public bool CanSupportOrdinaryCameraSetOwnedRoot(GameObject root, INativeShaderResources nativeResources, out string reason,
            PreparedInactiveDescendantPolicy policy)
            => CanSupportOrdinaryCameraSetScope(root, nativeResources, null, true, out reason, policy);

        /// <summary>Checks a cached prefab's actual renderer and declared Material sources for ordinary cohort planning.</summary>
        /// <remarks>Cold source eligibility only. Scene clones and every created trail still need independent registration.</remarks>
        public bool CanSupportOrdinaryCameraSetPrefab(GameObject prefab, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials, out string reason)
            => CanSupportOrdinaryCameraSetPrefab(prefab, nativeResources, additionalMaterials, out reason,
                PreparedInactiveDescendantPolicy.RequireAllRenderers);

        /// <summary>Plans exact ordinary prefab and descriptor roles with the caller's explicit static deferral policy.</summary>
        public bool CanSupportOrdinaryCameraSetPrefab(GameObject prefab, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials, out string reason, PreparedInactiveDescendantPolicy policy)
            => CanSupportOrdinaryCameraSetScope(prefab, nativeResources, additionalMaterials, false, out reason, policy);

        private bool CanSupportOrdinaryCameraSetScope(GameObject root, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials, bool requireScene, out string reason, PreparedInactiveDescendantPolicy policy)
        {
            CheckOwnerThread();
            try
            {
                if (!root || root.scene.IsValid() != requireScene)
                    throw new NotSupportedException(requireScene ? "Ordinary camera sets require a finalized caller-owned scene root."
                        : "Ordinary prefab planning requires the exact loaded non-scene source.");
                var plan = policy == PreparedInactiveDescendantPolicy.RequireAllRenderers ? null
                    : CreateOrdinaryCameraSetPlan(root, nativeResources, additionalMaterials, policy);
                var scope = plan?.Scope ?? OwnedRootShaderScope.Capture(root, Prepared.Source, ShaderReports, additionalMaterials);
                IReadOnlyList<ShaderConversionReport> reports = plan != null ? plan.LegacyReports : scope.Reports;
                if (plan == null)
                {
                    foreach (var report in reports) RequirePreparedOrdinaryCameraSetReport(report);
                    if (!SupportContract.ValidateReports(reports, out reason, nativeResources,
                        ordinaryCameraShaders: Prepared.OrdinaryCameraShaders)) return false;
                }
                foreach (var report in reports)
                {
                    if (report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0) continue;
                    var source = scope.Mapping.Single(pair => ReferenceEquals(pair.Value, report)).Key;
                    if (!TryGetOrdinaryCameraShader(source, out var projection) || !ReferenceEquals(projection.Report, report))
                        throw new NotSupportedException("Selected ordinary camera-set source has no exact loaded private projection for "
                            + report.ShaderName + ": " + (Prepared.OrdinaryCameraProjectionFailures.TryGetValue(report, out var failure)
                                ? failure : "No matching loaded projection receipt."));
                }
                reason = null; return true;
            }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            catch (System.IO.InvalidDataException failure) { reason = failure.Message; return false; }
        }

        internal PreparedForwardRootPlan CreateOrdinaryCameraSetPlan(GameObject root, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials, PreparedInactiveDescendantPolicy policy,
            PreparedRendererGroupSelection rendererGroup = null,
            Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions = null)
            => CreateOrdinaryCameraSetPlan(root, nativeResources, additionalMaterials, policy, rendererGroup, ordinaryOmissions, null);

        internal PreparedForwardRootPlan CreateOrdinaryCameraSetPlan(GameObject root, INativeShaderResources nativeResources,
            IEnumerable<Material> additionalMaterials, PreparedInactiveDescendantPolicy policy,
            PreparedRendererGroupSelection rendererGroup, Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions,
            IReadOnlyDictionary<ParticleSystemRenderer, ParticleSystemRenderMode> ordinaryModes,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed)
        {
            if (policy != PreparedInactiveDescendantPolicy.RequireAllRenderers && policy != PreparedInactiveDescendantPolicy.DeferStaticMeshRenderers
                && policy != PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers)
                throw new ArgumentOutOfRangeException(nameof(policy));
            var dormant = new PreparedDormantStaticScope(root, dormantTransformPolicy);
            if (policy != PreparedInactiveDescendantPolicy.RequireAllRenderers)
                foreach (var renderer in rendererGroup == null ? root.GetComponentsInChildren<Renderer>(true) : rendererGroup.CaptureRenderers())
                    dormant.TryCapture(renderer, ShaderReports,
                        allowDisabledRenderer: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers,
                        allowEmptyGeometry: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers);
            var scope = OwnedRootShaderScope.Capture(root, Prepared.Source, ShaderReports, additionalMaterials, rendererGroup: rendererGroup, dormant: dormant);
            scope.PrepareOrdinaryParticleOmissions(ordinaryOmissions, ordinaryModes);
            var selected = new HashSet<ShaderConversionReport>();
            HashSet<Material> checkedOptionalAudio = null;
            foreach (var renderer in scope.Renderers)
            {
                if (dormant.Contains(renderer)) continue;
                foreach (var material in renderer.sharedMaterials) Select(material, renderer);
            }
            if (additionalMaterials != null) foreach (var material in additionalMaterials) Select(material);
            var reports = Prepared.Source.Reports.Where(selected.Contains).ToArray();
            foreach (var report in reports) RequirePreparedOrdinaryCameraSetReport(report);
            if (!SupportContract.ValidateReports(reports, out var reason, nativeResources,
                ordinaryCameraShaders: Prepared.OrdinaryCameraShaders)) throw new NotSupportedException(reason);
            var omissions = new List<CameraAuxiliaryPassOmission>();
            foreach (var report in reports.Where(value => value.RuntimeRequirements.Count != 0 || value.RuntimeBufferPlans.Count != 0))
            {
                var source = scope.Mapping.Single(pair => ReferenceEquals(pair.Value, report)).Key;
                if (!TryGetOrdinaryCameraShader(source, out var projection) || !ReferenceEquals(projection.Report, report))
                    throw new NotSupportedException("The selected ordinary plan lacks its exact loaded private projection for " + report.ShaderName + ".");
                if (projection.PreparedShader.OmittedOutline != null)
                    omissions.Add(projection.PreparedShader.OmittedOutline);
            }
            return new PreparedForwardRootPlan(scope, reports, new Dictionary<Material, PreviewMaterialPassSet>(), new HashSet<Renderer>(),
                new Dictionary<Material, RetainedCameraMaterialUse>(), dormant,
                new Dictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>(), null,
                new Dictionary<Renderer, PreparedCurrentRendererArrayOwner>())
                { SourceBundle = this, Kind = PreparedForwardRootPlanKind.OrdinaryCameraSet,
                    UsesOptionalOrdinaryAudio = reports.Any(report => Prepared.OrdinaryCameraShaders.TryGetValue(report, out var projection)
                        && projection.OptionalAudio != null),
                    OrdinaryCameraPassOmissions = omissions.Count == 0 ? Array.Empty<CameraAuxiliaryPassOmission>() : omissions.AsReadOnly() };

            void Select(Material material, Renderer renderer = null)
            {
                if (!material || !scope.Mapping.TryGetValue(material.shader, out var report)) return;
                if (Prepared.OrdinaryCameraShaders.TryGetValue(report, out var projection) && projection.NonInstancedDraw != null)
                {
                    if (!(renderer is MeshRenderer))
                        throw new NotSupportedException("A non-instanced camera variant requires a native MeshRenderer.");
                    LoadedOrdinaryCameraShader.RequireOrdinaryDispatch(material);
                }
                if (projection?.ExcludesCubemap == true) LoadedOrdinaryCameraShader.RequireOrdinaryView(material);
                if (projection?.OptionalAudio != null)
                {
                    if (checkedOptionalAudio == null) checkedOptionalAudio = new HashSet<Material>();
                    if (checkedOptionalAudio.Add(material))
                    {
                        if (!TryGetOrdinaryCameraShader(material.shader, out var loaded))
                            throw new NotSupportedException("Optional AudioLink has no exact loaded ordinary shader.");
                        loaded.RequireOptionalAudioMaterial(material);
                    }
                }
                selected.Add(report);
            }
        }

        internal void RequirePreparedOrdinaryCameraSetReport(ShaderConversionReport report)
        {
            Prepared.OrdinaryCameraShaders.TryGetValue(report, out var prepared);
            CompatibilityRuntime.RequireOrdinaryCameraSetReport(report, prepared);
        }

        internal void ValidateOrdinaryCameraShader(LoadedOrdinaryCameraShader receipt)
        {
            CheckOwnerThread();
            var artifact = receipt.PreparedShader; var report = artifact.Report;
            if (!Prepared.OrdinaryCameraShaders.TryGetValue(report, out var expected) || !ReferenceEquals(expected, artifact)
                || !ShaderReports.TryGetValue(receipt.OriginalShader, out var actual) || !ReferenceEquals(actual, report)
                || Get(ShaderMemberId(report), report.ShaderPathId) != receipt.OriginalShader
                || Get(ShaderMemberId(report), artifact.PrivateShaderPathId) != receipt.PrivateShader)
                throw new NotSupportedException("Ordinary projection lost its exact loaded source/private Shader and report getters.");
        }

        internal bool OwnsOptionalOrdinaryAudioMaterial(PreviewNamedGlobalTexturePropertyReceipt receipt, Material source)
            => TryFindOptionalOrdinaryMaterialPath(receipt, source, out _);

        internal bool TryFindOptionalOrdinaryMaterialPath(PreviewNamedGlobalTexturePropertyReceipt receipt, Material source, out long pathId)
        {
            CheckOwnerThread();
            var member = ShaderMemberId(receipt.Report);
            foreach (long id in receipt.SourceMaterialSha256.Keys)
                if (Get(member, id) == source) { pathId = id; return true; }
            pathId = 0;
            return false;
        }

        internal OrdinaryOptionalAudioMaterialCopy ResolveOptionalOrdinaryAudioCopy(PreviewNamedGlobalTexturePropertyReceipt receipt, Material source)
        {
            if (OwnsOptionalOrdinaryAudioMaterial(receipt, source)) return null;
            if (ordinaryAudioCopies.TryGetValue(source, out var copy) && OwnsOptionalOrdinaryAudioMaterial(receipt, copy.Original))
            {
                copy.Validate();
                return copy;
            }
            throw new NotSupportedException("Optional AudioLink requires the original native Material or its exact associated consumer copy.");
        }
    }

    /// <summary>Borrowed exact ordinary source/private Shader association; retain its loaded bundle through registration cleanup.</summary>
    public sealed class LoadedOrdinaryCameraShader
    {
        private readonly LoadedCurrentUrpForwardBundle owner;
        internal LoadedOrdinaryCameraShader(LoadedCurrentUrpForwardBundle owner, PreparedOrdinaryCameraShader artifact,
            Shader original, Shader projection)
        {
            this.owner = owner; PreparedShader = artifact; OriginalShader = original; PrivateShader = projection;
            Validate();
            if (artifact.OptionalAudio != null)
                PreviewMonoShaderContract.ValidateNamedGlobalTextureDeclaration(original, projection, artifact.OptionalAudio.TextureNames,
                    artifact.OptionalAudio.SavedGlow == null ? null : OrdinarySavedGlow.Name);
        }
        /// <summary>Preparation receipt naming the original and private Shader payloads.</summary>
        public PreparedOrdinaryCameraShader PreparedShader { get; }
        /// <summary>Exact conversion report used to associate the loaded original Shader.</summary>
        public ShaderConversionReport Report => PreparedShader.Report;
        /// <summary>Borrowed original Shader from the loaded archive.</summary>
        public Shader OriginalShader { get; }
        /// <summary>Borrowed private execution Shader for the registered ordinary camera color route.</summary>
        public Shader PrivateShader { get; }
        /// <summary>Private pass tag selected by the ordinary camera renderer list.</summary>
        public string LightMode => PreparedOrdinaryCameraShader.ColorPassTag;
        /// <summary>SHA-256 of the loaded standalone archive or the consumer archive of a loaded graph.</summary>
        public string NativeLoadSha256 => owner.NativeLoadSha256;

        internal OrdinaryOptionalAudioMaterialCopy RequireOptionalAudioMaterial(Material source)
        {
            var proof = PreparedShader.OptionalAudio;
            if (proof == null) return null;
            if (!source || source.shader != OriginalShader || source.HasProperty("_AudioTexture"))
                throw new NotSupportedException("Optional AudioLink requires its exact unexposed original input before private publication.");
            return owner.ResolveOptionalOrdinaryAudioCopy(proof, source);
        }

        internal void ApplySavedGlow(Material material, Material privateCopy, OrdinaryOptionalAudioMaterialCopy consumer)
        {
            var proof = PreparedShader.OptionalAudio;
            if (proof?.SavedGlow == null) return;
            if (!owner.TryFindOptionalOrdinaryMaterialPath(proof, consumer?.Original ?? material, out long pathId))
                throw new NotSupportedException("Saved glow lost its exact original material owner.");
            proof.SavedGlow.Apply(privateCopy, pathId);
        }

        /// <summary>Checks loaded identities, the active pass and all retained keyword declarations at admission.</summary>
        public void Validate()
        {
            owner.ValidateOrdinaryCameraShader(this);
            int passCount = PreparedShader.PassCount;
            bool native = PreparedShader.Report.NativeUrpCamera != null;
            int subshaders = native ? 2 : 1;
            if (!OriginalShader || !PrivateShader || OriginalShader == PrivateShader
                || !OriginalShader.isSupported || !PrivateShader.isSupported
                || PrivateShader.name != PreparedShader.PrivateShaderName
                || OriginalShader.subshaderCount != subshaders || PrivateShader.subshaderCount != subshaders
                || native && (!PreparedNativeUrpCameraSlots.MatchesShader(OriginalShader) || PrivateShader.GetPassCountInSubshader(1) != 1
                    || PrivateShader.FindPassTagValue(0, new ShaderTagId("LightMode")) != new ShaderTagId(LightMode))
                || OriginalShader.GetPassCountInSubshader(0) != passCount || PrivateShader.GetPassCountInSubshader(0) != passCount
                || OriginalShader.passCount != passCount || PrivateShader.passCount != passCount)
                throw new NotSupportedException("Ordinary projection requires its exact supported source/private native pass layout.");
            var key = new ShaderTagId(PreparedShader.SourceLightModeTagName);
            var original = OriginalShader.FindPassTagValue(0, 0, key);
            if ((PreparedShader.SourceLightMode == "" ? !string.IsNullOrEmpty(original.name) : original != new ShaderTagId(PreparedShader.SourceLightMode))
                || PrivateShader.FindPassTagValue(0, 0, key) != new ShaderTagId(LightMode))
                throw new NotSupportedException("Ordinary projection lost its exact source role or reserved private color tag.");
            if (PreparedShader.DrawShell && (!string.IsNullOrEmpty(OriginalShader.FindPassTagValue(0, 1, key).name)
                || PrivateShader.FindPassTagValue(0, 1, key) != new ShaderTagId(PreparedOrdinaryCameraShader.ShellPassTag)))
                throw new NotSupportedException("The private shell pass differs from its prepared source or tag.");
            if (PreparedShader.OmittedOutline is CameraAuxiliaryPassOmission outline)
            {
                var outlineKey = new ShaderTagId(outline.LightModeTagName);
                if (!string.Equals(OriginalShader.FindPassTagValue(0, 1, outlineKey).name ?? "", outline.LightMode, StringComparison.Ordinal)
                    || PrivateShader.FindPassTagValue(0, 1, outlineKey) != new ShaderTagId(OrdinaryOutlineCompanion.HoldTag))
                    throw new NotSupportedException("The ordinary outline fallback lost its distinct unscheduled native pass.");
            }
            var sourceKeywords = OriginalShader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            var privateKeywords = PrivateShader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            if (PreparedShader.ExcludesCubemap && !PrivateShader.keywordSpace.FindKeyword(PreparedOrdinaryCameraShader.CubemapKeyword).isValid)
                sourceKeywords = sourceKeywords.Where(keyword => keyword.name != PreparedOrdinaryCameraShader.CubemapKeyword).ToArray();
            if (sourceKeywords.Length != privateKeywords.Length || sourceKeywords.Where((keyword, index) => keyword.name != privateKeywords[index].name
                    || keyword.isOverridable != privateKeywords[index].isOverridable).Any()
                || OriginalShader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid != PreparedShader.RequiresCompatibilityKeyword
                || PrivateShader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid != PreparedShader.RequiresCompatibilityKeyword)
                throw new NotSupportedException("Ordinary projection changed the native keyword declaration/override domain.");
        }

        internal static void RequireOrdinaryView(Material material)
        {
            if (!material || material.IsKeywordEnabled(PreparedOrdinaryCameraShader.CubemapKeyword))
                throw new NotSupportedException("An active cubemap material requires its own camera and separation.");
        }

        internal static void RequireOrdinaryDispatch(Material material)
        {
            if (!material || material.enableInstancing || material.IsKeywordEnabled("INSTANCING_ON")
                || material.IsKeywordEnabled("PROCEDURAL_INSTANCING_ON") || material.IsKeywordEnabled("DOTS_INSTANCING_ON"))
                throw new NotSupportedException("A retained object-instanced draw cannot use an ordinary compatibility variant.");
        }

        /// <summary>Checks an already caller-created private Material copy before publication. Does not change either Material.</summary>
        /// <remarks>The caller still owns exact new-Material/source property copying and complete renderer/slot admission.
        /// Preserve any original disabled-pass state on the owned copy; this is no per-camera pass-enable safety toggle.</remarks>
        public void ValidateMaterialCopy(Material originalSource, Material ownedCopy)
        {
            Validate();
            if (PreparedShader.ExcludesCubemap) RequireOrdinaryView(originalSource);
            if (PreparedShader.NonInstancedDraw != null)
            {
                RequireOrdinaryDispatch(originalSource);
                RequireOrdinaryDispatch(ownedCopy);
            }
            int passCount = PreparedShader.PassCount;
            if (!originalSource || !ownedCopy || originalSource == ownedCopy || originalSource.shader != OriginalShader
                || ownedCopy.shader != PrivateShader || originalSource.passCount != passCount || ownedCopy.passCount != passCount
                || originalSource.renderQueue != ownedCopy.renderQueue || originalSource.enableInstancing != ownedCopy.enableInstancing
                || originalSource.doubleSidedGI != ownedCopy.doubleSidedGI || originalSource.globalIlluminationFlags != ownedCopy.globalIlluminationFlags
                || originalSource.GetPassName(0) != ownedCopy.GetPassName(0)
                || PreparedShader.DrawShell && (originalSource.GetPassName(1) != ownedCopy.GetPassName(1)
                    || ownedCopy.GetShaderPassEnabled(PreparedOrdinaryCameraShader.ShellPassTag) != originalSource.GetShaderPassEnabled("")
                    || ownedCopy.GetShaderPassEnabled(ownedCopy.GetPassName(1)) != originalSource.GetShaderPassEnabled(originalSource.GetPassName(1)))
                || PreparedShader.RequiresCompatibilityKeyword && !ownedCopy.IsKeywordEnabled(SupportContract.Keyword)
                || ownedCopy.GetShaderPassEnabled(LightMode) != originalSource.GetShaderPassEnabled(PreparedShader.SourceLightMode)
                || ownedCopy.GetShaderPassEnabled(ownedCopy.GetPassName(0)) != originalSource.GetShaderPassEnabled(originalSource.GetPassName(0)))
                throw new NotSupportedException("Ordinary projection lacks its exact source/private Material copy, marker or source pass-enabled state.");
            foreach (var keyword in OriginalShader.keywordSpace.keywords)
                if ((!PreparedShader.RequiresCompatibilityKeyword || keyword.name != SupportContract.Keyword)
                    && originalSource.IsKeywordEnabled(keyword.name) != ownedCopy.IsKeywordEnabled(keyword.name))
                    throw new NotSupportedException("Ordinary projection changed another source Material keyword: " + keyword.name + ".");
            var sourceNames = originalSource.shaderKeywords.Where(name => !PreparedShader.RequiresCompatibilityKeyword || name != SupportContract.Keyword).OrderBy(name => name, StringComparer.Ordinal);
            var copyNames = ownedCopy.shaderKeywords.Where(name => !PreparedShader.RequiresCompatibilityKeyword || name != SupportContract.Keyword).OrderBy(name => name, StringComparer.Ordinal);
            if (!sourceNames.SequenceEqual(copyNames))
                throw new NotSupportedException("Ordinary projection changed the source Material's enabled keyword set outside its compatibility marker.");
        }
    }
}
