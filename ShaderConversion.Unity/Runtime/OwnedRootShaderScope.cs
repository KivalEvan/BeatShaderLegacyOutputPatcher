using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // A current native-owner snapshot, never a reduced conversion or a claim about future script references.
    internal sealed partial class OwnedRootShaderScope
    {
        internal readonly PreparedRegistrationValidation Validation = new PreparedRegistrationValidation();
        internal GameObject Root { get; }
        internal object SourceIdentity { get; }
        internal PreparedBundleSource PreparedSource { get; }
        internal IReadOnlyList<ShaderConversionReport> Reports { get; }
        internal IReadOnlyDictionary<Shader, ShaderConversionReport> Mapping { get; }
        internal Renderer[] Renderers { get; }
        internal PreparedMixedMaterialSlots MixedSlots { get; private set; }
        private IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies;
        private Dictionary<ParticleSystemRenderer, OrdinaryParticleSource> ordinaryParticleSources;
        private Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions;
        private bool ordinaryPublicationFinalized;
        private Renderer[] appliedRenderers;
        private Material[][] appliedMaterials;
        private Shader[][] appliedShaders;
        private readonly Dictionary<Renderer, IOwnedMaterialArrayPublication> nativeStaticPublications
            = new Dictionary<Renderer, IOwnedMaterialArrayPublication>();
        private PreparedDormantStaticScope dormantScope;
        private readonly List<Renderer> currentRenderers = new List<Renderer>();
        private readonly List<Material> currentMaterials = new List<Material>();
        private readonly List<CanvasRenderer> currentCanvasRenderers = new List<CanvasRenderer>();

        private OwnedRootShaderScope(GameObject root, Renderer[] renderers,
            IReadOnlyList<ShaderConversionReport> reports, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping,
            PreparedRegistrationValidation validation, object sourceIdentity, PreparedBundleSource preparedSource)
        {
            Root = root; Renderers = renderers; Reports = reports; Mapping = mapping;
            SourceIdentity = sourceIdentity; PreparedSource = preparedSource;
            if (validation != null) Validation = validation;
        }

        internal static OwnedRootShaderScope Capture(GameObject root, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping, IEnumerable<Material> additionalMaterials = null,
            PreparedRegistrationValidation validation = null,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedNonDrawingParticleBody> nonDrawingParticleBodies = null,
            PreparedRendererGroupSelection rendererGroup = null,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies = null,
            PreparedMixedMaterialSlots mixedSlots = null,
            PreparedDormantStaticScope dormant = null)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            var mapping = rendererGroup == null ? CaptureReportMapping(result, fullMapping)
                : rendererGroup.RequireMapping(root, result, fullMapping);
            return CaptureCore(root, result, null, result.Shaders, mapping, additionalMaterials, validation,
                nonDrawingParticleBodies, rendererGroup, drawingParticleBodies, mixedSlots, dormant);
        }

        internal static OwnedRootShaderScope Capture(GameObject root, PreparedBundleSource source,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping, IEnumerable<Material> additionalMaterials = null,
            PreparedRegistrationValidation validation = null,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedNonDrawingParticleBody> nonDrawingParticleBodies = null,
            PreparedRendererGroupSelection rendererGroup = null,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies = null,
            PreparedMixedMaterialSlots mixedSlots = null,
            PreparedDormantStaticScope dormant = null)
        {
            if (!root) throw new ArgumentNullException(nameof(root));
            if (source == null) throw new ArgumentNullException(nameof(source));
            var mapping = rendererGroup == null ? CaptureReportMapping(source, fullMapping)
                : rendererGroup.RequireMapping(root, source, fullMapping);
            return CaptureCore(root, source.Identity, source, source.Reports, mapping, additionalMaterials, validation,
                nonDrawingParticleBodies, rendererGroup, drawingParticleBodies, mixedSlots, dormant);
        }

        private static OwnedRootShaderScope CaptureCore(GameObject root, object sourceIdentity, PreparedBundleSource preparedSource,
            IReadOnlyList<ShaderConversionReport> completeReports, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping,
            IEnumerable<Material> additionalMaterials, PreparedRegistrationValidation validation,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedNonDrawingParticleBody> nonDrawingParticleBodies,
            PreparedRendererGroupSelection rendererGroup,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies, PreparedMixedMaterialSlots mixedSlots,
            PreparedDormantStaticScope dormant)
        {
            if (rendererGroup == null && root.GetComponentsInChildren<CanvasRenderer>(true).Length != 0)
                throw new NotSupportedException("Owned-root admission cannot scope CanvasRenderer material uses; keep whole-result admission for this owner.");
            var renderers = rendererGroup == null ? root.GetComponentsInChildren<Renderer>(true) : rendererGroup.CaptureRenderers();
            var selected = new HashSet<ShaderConversionReport>();
            foreach (var renderer in renderers)
            {
                if (dormant != null && dormant.Contains(renderer)) continue;
                var slots = renderer.sharedMaterials;
                PreparedNonDrawingParticleBody body = null;
                if (renderer is ParticleSystemRenderer particle && nonDrawingParticleBodies != null)
                    nonDrawingParticleBodies.TryGetValue(particle, out body);
                body?.Validate(slots);
                PreparedDrawingParticleBody drawingBody = null;
                if (renderer is ParticleSystemRenderer drawing && drawingParticleBodies != null)
                    drawingParticleBodies.TryGetValue(drawing, out drawingBody);
                drawingBody?.Validate(drawingBody.OriginalSlots, slots);
                for (int slot = 0; slot < slots.Length; slot++)
                    if ((body == null || !body.Matches(renderer, slot)) && (drawingBody == null || !drawingBody.IsDormantSlot(renderer, slot))) Select(slots[slot]);
            }
            if (additionalMaterials != null)
                foreach (var material in additionalMaterials) Select(material);
            // Keep original report order and every requirement of each selected report.
            var scope = new OwnedRootShaderScope(root, renderers,
                completeReports.Where(selected.Contains).ToArray(), mapping, validation, sourceIdentity, preparedSource)
                { rendererGroup = rendererGroup, drawingParticleBodies = drawingParticleBodies, MixedSlots = mixedSlots, dormantScope = dormant };
            scope.CaptureRendererGroupAdmission();
            rendererGroup?.Inventory.TrackScope(scope);
            return scope;

            void Select(Material material)
            {
                if (!material || mixedSlots?.Contains(material) == true) return;
                if (!material.shader) throw new NotSupportedException("An owned-root Material has no native Shader.");
                if (mapping.TryGetValue(material.shader, out var report)) selected.Add(report);
                else if (rendererGroup != null || material.shader.keywordSpace.FindKeyword(SupportContract.Keyword).isValid || HasForwardBase(material.shader))
                    throw new NotSupportedException("An owned-root compatibility or ForwardBase Material has no exact conversion report.");
            }
        }

        internal bool HasPreparedDormantDrawingTrail(Renderer renderer, IReadOnlyList<Material> slots)
        {
            if (slots.Count != 2 || !(renderer is ParticleSystemRenderer particle) || drawingParticleBodies == null
                || !drawingParticleBodies.TryGetValue(particle, out var body) || !body.IsDormantSlot(renderer, 1))
                return false;
            body.Validate(body.OriginalSlots, slots);
            return true;
        }

        private bool ValidateDrawingParticleSlots(Renderer renderer, IReadOnlyList<Material> actual, IReadOnlyList<Material> expected)
        {
            if (renderer is ParticleSystemRenderer ordinary && ordinaryParticleSources != null
                && ordinaryParticleSources.TryGetValue(ordinary, out var source))
            {
                if (ordinaryOmissions.TryGetValue(ordinary, out var omission)) omission.ValidateRole();
                // After publication the exact applied array owns slot identity and shape.
                if (ordinaryPublicationFinalized || actual.Count == expected.Count) return false;
                if (source.OmissionEligible && expected.Count == 2 && actual.Count == 1)
                {
                    ConsumeOrdinaryOmission(ordinary, source, expected, actual);
                    return true;
                }
                if (!PreviewNativeParticleProfiles.HasOmittedDormantTrailSlot(ordinary, actual, expected)) return false;
                source.ValidateBorrowedInputs(ordinary);
                return true;
            }
            if (renderer is ParticleSystemRenderer particle && drawingParticleBodies != null
                && drawingParticleBodies.TryGetValue(particle, out var body))
            {
                body.Validate(expected, actual); return true;
            }
            return renderer is ParticleSystemRenderer dormantTrail
                && PreviewNativeParticleProfiles.HasOmittedDormantTrailSlot(dormantTrail, actual, expected);
        }

        internal void PrepareOrdinaryParticleOmissions(Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> inherited,
            IReadOnlyDictionary<ParticleSystemRenderer, ParticleSystemRenderMode> originalModes = null)
        {
            ordinaryOmissions = inherited ?? new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody>();
            ordinaryParticleSources = new Dictionary<ParticleSystemRenderer, OrdinaryParticleSource>();
            for (int index = 0; index < Renderers.Length; index++)
            {
                if (!(Renderers[index] is ParticleSystemRenderer renderer)) continue;
                if (ordinaryOmissions.TryGetValue(renderer, out var body)
                    && (!ReferenceEquals(body.Root, Root) || !ReferenceEquals(body.Renderer, renderer)))
                    throw new NotSupportedException("An ordinary particle omission belongs to another exact root/renderer owner.");
                body?.ValidateRole();
                ParticleSystemRenderMode capturedMode;
                ParticleSystemRenderMode? expectedMode = originalModes != null && originalModes.TryGetValue(renderer, out capturedMode)
                    ? capturedMode : (ParticleSystemRenderMode?)null;
                ordinaryParticleSources.Add(renderer, new OrdinaryParticleSource(renderer,
                    preparedGroupMaterials == null ? renderer.sharedMaterials : preparedGroupMaterials[index],
                    preparedGroupShaders == null ? null : preparedGroupShaders[index], expectedMode));
            }
        }

        private void ConsumeOrdinaryOmission(ParticleSystemRenderer renderer, OrdinaryParticleSource source,
            IReadOnlyList<Material> expected, IReadOnlyList<Material> actual)
        {
            if (!source.OmissionEligible || expected.Count != 2 || actual.Count != 1
                || !ReferenceEquals(actual[0], expected[0]) || !ReferenceEquals(expected[1], source.Materials[1]))
                throw new NotSupportedException("An ordinary particle publication lost its exact complete source array or body0 copy association.");
            source.ValidateBorrowedInputs(renderer);
            if (!ordinaryOmissions.TryGetValue(renderer, out var body))
            {
                bool cameraBillboard = PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(renderer.renderMode);
                body = new PreparedDrawingParticleBody(Root, renderer, true, source.Materials, expected,
                    allowOrdinaryModes: !cameraBillboard, allowCameraBillboardModes: cameraBillboard);
                body.Validate(expected, actual);
                ordinaryOmissions.Add(renderer, body);
            }
            else body.Validate(expected, actual);
        }

        internal void ValidateOrdinaryPublicationSource(Renderer renderer, Material[] materials)
        {
            if (!(renderer is ParticleSystemRenderer particle) || ordinaryParticleSources == null
                || !ordinaryParticleSources.TryGetValue(particle, out var source)) return;
            if (ordinaryOmissions.TryGetValue(particle, out var body)) body.ValidateRole();
            if (materials.Length != source.Materials.Length)
            {
                if (source.OmissionEligible && source.Materials.Length == 2 && materials.Length == 1)
                    ConsumeOrdinaryOmission(particle, source, source.Materials, materials);
                else if (PreviewNativeParticleProfiles.HasOmittedDormantTrailSlot(particle, materials, source.Materials))
                    source.ValidateBorrowedInputs(particle);
                else ConsumeOrdinaryOmission(particle, source, source.Materials, materials);
            }
            source.PublicationSource = (Material[])materials.Clone();
        }

        private void ValidateOrdinaryApplied(ParticleSystemRenderer renderer, OrdinaryParticleSource source,
            Material[] actual, IReadOnlyDictionary<Material, Material> copies)
        {
            if (ordinaryOmissions.TryGetValue(renderer, out var body)) body.ValidateRole();
            var original = source.PublicationSource ?? source.Materials;
            var expected = original.Select(material => material && copies != null && copies.TryGetValue(material, out var copy) ? copy : material).ToArray();
            if (actual.Length != expected.Length)
            {
                if (original.Length != source.Materials.Length
                    || original.Where((material, slot) => !ReferenceEquals(material, source.Materials[slot])).Any())
                    throw new NotSupportedException("An ordinary particle omission lost its exact complete publication source.");
                // Only body0 is published; dormant1 remains the borrowed source input.
                if (expected.Length == 2) expected[1] = source.Materials[1];
                ConsumeOrdinaryOmission(renderer, source, expected, actual);
            }
            for (int slot = 0; slot < actual.Length; slot++)
                if (!ReferenceEquals(actual[slot], expected[slot]))
                    throw new NotSupportedException("An ordinary particle publication lost its exact source-to-private Material copy association.");
        }

        private sealed class OrdinaryParticleSource
        {
            internal readonly Material[] Materials;
            private readonly Shader[] shaders;
            private readonly ParticleSystem system;
            private readonly ParticleSystemRenderMode originalMode;
            internal readonly bool OmissionEligible;
            internal Material[] PublicationSource;
            internal OrdinaryParticleSource(ParticleSystemRenderer renderer, Material[] materials, Shader[] capturedShaders, ParticleSystemRenderMode? expectedMode)
            {
                Materials = materials;
                shaders = capturedShaders ?? Materials.Select(material => material ? material.shader : null).ToArray();
                system = renderer.GetComponent<ParticleSystem>();
                originalMode = expectedMode ?? renderer.renderMode;
                OmissionEligible = PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(renderer, system, Materials,
                    PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(renderer.renderMode));
            }
            internal void ValidateBorrowedInputs(ParticleSystemRenderer renderer)
            {
                if (!renderer || !system || !ReferenceEquals(renderer.GetComponent<ParticleSystem>(), system))
                    throw new NotSupportedException("An ordinary particle omission lost its captured ParticleSystem lifetime.");
                if (renderer.renderMode != originalMode || system.trails.enabled)
                    throw new NotSupportedException("Particle body0 or its retained dormant trail input changed; retire before selecting the new role.");
                for (int slot = 0; slot < Materials.Length; slot++)
                    if (!ReferenceEquals(Materials[slot], null) && (!Materials[slot] || Materials[slot].shader != shaders[slot])
                        || !ReferenceEquals(shaders[slot], null) && !shaders[slot])
                        throw new NotSupportedException("An ordinary particle omission lost its retained source Material/Shader identity.");
            }
        }

        internal static IReadOnlyDictionary<Shader, ShaderConversionReport> CaptureReportMapping(BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping)
        {
            if (result == null || !result.HasOutput)
                throw new NotSupportedException("Owned-root admission requires the complete verified conversion output.");
            return CaptureReportMappingCore(result.Shaders, fullMapping);
        }

        internal static IReadOnlyDictionary<Shader, ShaderConversionReport> CaptureReportMapping(PreparedBundleSource source,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return CaptureReportMappingCore(source.NativeReports, fullMapping);
        }

        private static IReadOnlyDictionary<Shader, ShaderConversionReport> CaptureReportMappingCore(
            IReadOnlyList<ShaderConversionReport> nativeReports, IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping)
        {
            if (fullMapping == null)
                throw new ArgumentNullException(nameof(fullMapping), "Supply the complete exact native Shader-to-report map, including unselected reports.");
            var mapping = new Dictionary<Shader, ShaderConversionReport>();
            var mappedReports = new HashSet<ShaderConversionReport>();
            foreach (var pair in fullMapping)
            {
                if (!pair.Key || pair.Value == null || !nativeReports.Any(report => ReferenceEquals(report, pair.Value))
                    || !mappedReports.Add(pair.Value))
                    throw new NotSupportedException("Owned-root admission requires one live native Shader per exact owning conversion report.");
                mapping.Add(pair.Key, pair.Value);
            }
            if (mapping.Count != nativeReports.Count)
                throw new NotSupportedException("Owned-root admission requires the full conversion's native Shader provenance map.");
            return mapping;
        }

        internal void CaptureApplied() => CaptureApplied(null);

        internal void CaptureApplied(IReadOnlyDictionary<Material, Material> ordinaryCopies)
        {
            if (!Root) throw new NotSupportedException("The finalized owned root disappeared during registration.");
            ValidateCanvasScope();
            appliedRenderers = rendererGroup == null ? Root.GetComponentsInChildren<Renderer>(true) : Renderers;
            appliedMaterials = new Material[appliedRenderers.Length][];
            appliedShaders = new Shader[appliedRenderers.Length][];
            for (int index = 0; index < appliedRenderers.Length; index++)
            {
                var renderer = appliedRenderers[index];
                var published = renderer.sharedMaterials;
                if (renderer is ParticleSystemRenderer particle)
                {
                    if (ordinaryParticleSources != null && ordinaryParticleSources.TryGetValue(particle, out var source))
                    {
                        appliedMaterials[index] = published;
                        ValidateOrdinaryApplied(particle, source, published, ordinaryCopies);
                    }
                    else if (drawingParticleBodies != null && drawingParticleBodies.TryGetValue(particle, out var drawingBody))
                    {
                        // Unity can drop the trailing disabled trail slot when an active drawing
                        // body is published. Keep the complete expected array so admission still
                        // verifies the active body0 slot and retained source trail1 identity.
                        var complete = drawingBody.OriginalSlots.Length == 2 && published.Length == 1
                            ? new[] { published[0], drawingBody.OriginalSlots[1] } : published;
                        drawingBody.Validate(complete, published);
                        appliedMaterials[index] = complete;
                    }
                    else appliedMaterials[index] = published;
                }
                else appliedMaterials[index] = published;
                appliedShaders[index] = appliedMaterials[index].Select(material => material ? material.shader : null).ToArray();
            }
            ordinaryPublicationFinalized = true;
        }

        internal void BindNativeMaterialPublication(IOwnedMaterialArrayPublication owner)
        {
            if (owner == null || owner.SourceRoot != Root || appliedRenderers == null
                || nativeStaticPublications.ContainsKey(owner.SourceRenderer))
                throw new NotSupportedException("A native static publication needs one finalized exact original root owner.");
            int index = Array.IndexOf(appliedRenderers, owner.SourceRenderer);
            if (index < 0 || !owner.MatchesOriginalArray(appliedMaterials[index], appliedShaders[index]))
                throw new NotSupportedException("A native static publication differs from the finalized original Material array.");
            nativeStaticPublications.Add(owner.SourceRenderer, owner);
        }
        internal void UnbindNativeMaterialPublication(IOwnedMaterialArrayPublication owner)
        {
            if (!nativeStaticPublications.TryGetValue(owner.SourceRenderer, out var actual) || !ReferenceEquals(actual, owner))
                throw new NotSupportedException("A native static publication lost its exact scope owner before restoration.");
            nativeStaticPublications.Remove(owner.SourceRenderer);
        }

        internal bool ValidatePublishedReplacement(Renderer renderer, IReadOnlyList<Material> expected, IReadOnlyList<Material> actual)
        {
            if (!nativeStaticPublications.TryGetValue(renderer, out var owner)) return false;
            if (!owner.MatchesOriginalMaterials(expected))
                throw new NotSupportedException("A native publication differs from the ordinary registration's exact complete original array.");
            owner.ValidatePublishedArray(actual, false); return true;
        }
        internal void Validate()
            => Validate(false);

        internal void ValidateForRetirement()
            => Validate(true);

        private void Validate(bool permitDestroyedRenderers)
        {
            if (!permitDestroyedRenderers && !Validation.RequiresStructuralValidation) return;
            ValidateCurrentForwardCompanions();
            if (permitDestroyedRenderers && !Root && appliedRenderers != null && appliedRenderers.All(renderer => !renderer)) return;
            if (!Root || appliedRenderers == null)
                throw new NotSupportedException("The finalized owned root is unavailable; retire its registration.");
            ValidateCanvasScope(permitDestroyedRenderers);
            if (rendererGroup?.Inventory.LocalOnly == true) Root.GetComponents(currentRenderers);
            else Root.GetComponentsInChildren(true, currentRenderers);
            rendererGroup?.FilterToOwnedRenderers(currentRenderers);
            currentRenderers.RemoveAll(renderer => currentForwardCompanions.ContainsKey(renderer));
            if (currentRenderers.Count != (permitDestroyedRenderers ? appliedRenderers.Count(renderer => renderer) : appliedRenderers.Length))
                throw new NotSupportedException("The finalized owned root's renderer membership changed; retire and register its new complete owner.");
            int currentIndex = 0;
            for (int index = 0; index < appliedRenderers.Length; index++)
            {
                var renderer = appliedRenderers[index];
                if (permitDestroyedRenderers && !renderer) continue;
                if (!ReferenceEquals(currentRenderers[currentIndex++], renderer))
                    throw new NotSupportedException("The finalized owned root's renderer membership changed; retire and register its new complete owner.");
                if (!renderer) throw new NotSupportedException("A finalized owned renderer was destroyed before retirement.");
                renderer.GetSharedMaterials(currentMaterials);
                // The native publication owns its complete live array, including a
                // particle body whose private carrier replaces the borrowed slot.
                if (nativeStaticPublications.TryGetValue(renderer, out var publication))
                {
                    publication.ValidatePublishedArray(currentMaterials, permitDestroyedRenderers);
                    continue;
                }
                bool drawingBody = ValidateDrawingParticleSlots(renderer, currentMaterials, appliedMaterials[index]);
                if (currentMaterials.Count != appliedMaterials[index].Length && !drawingBody)
                    throw new NotSupportedException("A finalized owned renderer's Material slots changed; retire and register its new complete owner.");
                for (int slot = 0; slot < currentMaterials.Count; slot++)
                {
                    var current = currentMaterials[slot];
                    if (!ReferenceEquals(current, appliedMaterials[index][slot]))
                        throw new NotSupportedException("A finalized owned renderer's Material identity changed; retire and register its new complete owner.");
                    if (!ReferenceEquals(current, null) && (!current || !appliedShaders[index][slot]
                        || current.shader != appliedShaders[index][slot]))
                        throw new NotSupportedException("A finalized owned Material or Shader was destroyed or replaced; retire and register its new exact report association.");
                }
            }
        }

        internal List<Renderer> CollectQuarantineRenderers()
        {
            currentRenderers.Clear();
            // A group-local failure cannot take suppression ownership from its peers.
            // Whole-root quarantine also catches additions after a failure.
            if (rendererGroup == null && Root)
            {
                Root.GetComponentsInChildren(true, currentCanvasRenderers);
                // CanvasRenderer has no forceRenderingOff. A newly introduced UI owner is outside
                // this registration's material scope, so quarantine its complete owned scene root.
                if (currentCanvasRenderers.Count != 0) Root.SetActive(false);
                Root.GetComponentsInChildren(true, currentRenderers);
            }
            currentRenderers.AddRange(Renderers);
            foreach (var pair in currentForwardCompanions) currentRenderers.Add(pair.Key);
            return currentRenderers;
        }

        private void ValidateCanvasScope(bool permitDestroyedRenderers = false)
        {
            if (rendererGroup != null) { rendererGroup.ValidateOwnership(permitDestroyedRenderers); return; }
            Root.GetComponentsInChildren(true, currentCanvasRenderers);
            if (currentCanvasRenderers.Count != 0)
                throw new NotSupportedException("A finalized owned root acquired an unscoped CanvasRenderer; retire it and remove the UI owner before registering again.");
        }

        private static bool HasForwardBase(Shader shader)
        {
            var tag = new UnityEngine.Rendering.ShaderTagId("LightMode");
            for (int subshader = 0; subshader < shader.subshaderCount; subshader++)
                for (int pass = 0; pass < shader.GetPassCountInSubshader(subshader); pass++)
                    if (string.Equals(shader.FindPassTagValue(subshader, pass, tag).name, "ForwardBase", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
