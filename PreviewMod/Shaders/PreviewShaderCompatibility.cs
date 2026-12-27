using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ShaderConversion;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.XR;

namespace AssetBundlePreview
{
    // File selection, fallback policy, and preview lifetimes stay in this consumer.
    internal sealed partial class PreviewShaderCompatibility : IDisposable
    {
        private const uint RenderingLayerBit = 0x80000000;
        private readonly List<PreviewShaderRegistration> registrations = new List<PreviewShaderRegistration>();
        private readonly Dictionary<ShaderConversionReport, PreviewMonoShaderContract> contracts = new Dictionary<ShaderConversionReport, PreviewMonoShaderContract>();
        private readonly Dictionary<ShaderConversionReport, UndisplacedShaderGeometryProof> geometryProofs = new Dictionary<ShaderConversionReport, UndisplacedShaderGeometryProof>();
        private readonly HashSet<ShaderConversionReport> legacyReports = new HashSet<ShaderConversionReport>();
        private readonly HashSet<ShaderConversionReport> inputFreeEmptyReports = new HashSet<ShaderConversionReport>();
        private readonly Dictionary<ShaderConversionReport, PreviewMaterialPassFamily> materialPassFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
        private readonly List<PreviewShaderResourceRetirement> retiring = new List<PreviewShaderResourceRetirement>();
        private GameNativeShaderResources nativeResources;
        private LegacyShaderRuntime legacy;
        private PreviewMonoShaderRuntime mono;
        private IDisposable legacyAttachment, monoAttachment;
        private Camera camera;
        private readonly List<PreviewCurrentUrpForwardRegistration> currentForward = new List<PreviewCurrentUrpForwardRegistration>();
        private PreviewPreparedGraphRuntime preparedGraphRuntime;
        private readonly List<PreviewPreparedGraphRuntime> retiringGraphs = new List<PreviewPreparedGraphRuntime>();

        internal bool HasPendingCleanup => retiring.Count != 0 || retiringGraphs.Count != 0 || RequiresBorrowedRootDrain;
        internal bool RequiresBorrowedRootDrain => currentForward.Any(owner => owner.IsRetiring && !owner.IsReleased)
            || preparedGraphRuntime?.HasBorrowedRootDrain == true || retiringGraphs.Any(owner => owner.HasBorrowedRootDrain);

        internal static void ReserveCloneLayer(GameObject root, JObject diagnostics)
        {
            var changed = new JArray();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var original = renderer.renderingLayerMask;
                renderer.renderingLayerMask &= ~(RenderingLayerBit | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask | PreviewPreparedGraphRuntime.RenderingLayerBit);
                if (renderer.renderingLayerMask != original)
                    changed.Add(new JObject { ["path"] = PreviewDiagnostics.Path(renderer.transform),
                        ["from"] = original, ["to"] = renderer.renderingLayerMask });
            }
            diagnostics["previewRenderingLayerReservation"] = new JObject
                { ["reservedBit"] = RenderingLayerBit, ["nativeParticleReservedBit"] = PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask, ["ownedCloneChanges"] = changed };
        }

        internal Action<Material, Material> PrepareGraphFallback(GameObject root, PreviewLoadedBundle loaded,
            IReadOnlyDictionary<Renderer, bool> authored, out PreviewShaderRegistration registration)
        {
            registration = null;
            if (loaded?.UsesPreparedFallback != true) return null;
            if (preparedGraphRuntime == null) throw new InvalidOperationException("The prepared graph runtime has not been prepared.");
            var owner = preparedGraphRuntime.PrepareFallback(root, loaded.GetPreparedGraphObjects(), loaded.GetPreparedFallbackObjects(), authored);
            registration = new PreviewShaderRegistration(owner);
            registrations.Add(registration);
            return owner.AssociateColorCopy;
        }

        internal PreviewShaderRegistration Register(GameObject root, GameObject sourcePrefab, string assetAddress,
            PreviewLoadedBundle loaded, JObject diagnostics, IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies, bool deferDormantSourceNullShaders = false,
            IReadOnlyDictionary<Renderer, Renderer> sourceRendererOrigins = null, ICollection<Material> ownedMaterials = null,
            IReadOnlyDictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate> noGeometryParticleActivations = null,
            PreviewShaderRegistrationAttempt registrationAttempt = null)
        {
            using var measurement = ConversionMeasurements.BeginSpan("native.renderer-registration");
            if (loaded?.UsesPreparedGraph == true)
            {
                if (preparedGraphRuntime == null) throw new InvalidOperationException("The prepared graph camera runtime was not prepared.");
                var owner = preparedGraphRuntime.Register(root, loaded.GetPreparedGraphObjects(), materialColorCopies, loaded);
                var registration = registrations.FirstOrDefault(value => value.Owns(owner));
                if (registration == null) { registration = new PreviewShaderRegistration(owner); registrations.Add(registration); }
                return registration;
            }
            if (loaded?.UsesCurrentUrpForward == true)
            {
                if (mono == null || monoAttachment == null) throw new InvalidOperationException("The current-forward paired camera runtime was not prepared.");
                var owner = loaded.RegisterCurrentUrpForward(mono, root, sourcePrefab, assetAddress, diagnostics, registrationAttempt);
                currentForward.Add(owner);
                var registration = new PreviewShaderRegistration(owner);
                registrations.Add(registration);
                return registration;
            }

            var current = RegisterCurrent(root, sourcePrefab, assetAddress, loaded, diagnostics, materialColorCopies,
                deferDormantSourceNullShaders, sourceRendererOrigins, noGeometryParticleActivations, registrationAttempt);
            if (current == null) return null;
            if (!loaded.IsDependencyGraph || loaded.IsLegacyGraphConsumer || sourceRendererOrigins == null)
            { registrations.Add(current); return current; }
            if (root.GetComponentsInChildren<Animator>(true).Length == 0) { registrations.Add(current); return current; }
            PreviewShaderIdentity.AnimatedMaterialSource[] sources;
            try { sources = PreviewShaderIdentity.ReadAnimatedMaterialSources(loaded.GraphConversion, assetAddress); }
            catch (Exception failure) when (failure is NotSupportedException || failure is System.IO.InvalidDataException)
            {
                diagnostics["animatedMaterialLifecycleUnavailable"] = failure.Message;
                registrations.Add(current); return current;
            }
            if (sources.Length == 0) { registrations.Add(current); return current; }
            try
            {
                var copies = materialColorCopies == null ? new Dictionary<Material, PreviewMaterialColorCopy>()
                    : materialColorCopies.ToDictionary(pair => pair.Key, pair => pair.Value);
                var slots = new PreviewAnimatedMaterialSlots(root, sourcePrefab, sources, sourceRendererOrigins,
                    loaded.GetGraphObject, copies, ownedMaterials);
                var wrapper = new PreviewShaderRegistration(current, old => slots.Refresh(old,
                    () => RegisterCurrent(root, sourcePrefab, assetAddress, loaded, diagnostics, copies,
                        deferDormantSourceNullShaders, sourceRendererOrigins, noGeometryParticleActivations)), slots.Release);
                registrations.Add(wrapper);
                return wrapper;
            }
            catch (Exception failure) when (failure is NotSupportedException || failure is System.IO.InvalidDataException)
            {
                diagnostics["animatedMaterialLifecycleUnavailable"] = failure.Message;
                registrations.Add(current); return current;
            }
            catch { current.Dispose(); throw; }
        }

        internal void RefreshAnimatedMaterials()
        {
            foreach (var registration in registrations) registration.RefreshAnimatedMaterials();
        }

        private PreviewShaderRegistration RegisterCurrent(GameObject root, GameObject sourcePrefab, string assetAddress,
            PreviewLoadedBundle loaded, JObject diagnostics, IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies,
            bool deferDormantSourceNullShaders, IReadOnlyDictionary<Renderer, Renderer> sourceRendererOrigins,
            IReadOnlyDictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate> noGeometryParticleActivations,
            PreviewShaderRegistrationAttempt registrationAttempt = null)
        {
            if (loaded == null || loaded.Conversion == null && loaded.GraphConversion == null) return null;
            if (!deferDormantSourceNullShaders && !loaded.IsDependencyGraph && loaded.Conversion.RuntimeRequirements.Count == 0
                && loaded.Conversion.RuntimeBufferPlans.Count == 0) return null;
            var materialOwners = new Dictionary<Material, PreviewShaderIdentity.AssetIdentity>();
            PreviewShaderIdentity.AnimatedMaterialSource[] animatedMaterialSources = null;
            var animatedOwnerGetters = new Dictionary<Material, Func<long, UnityEngine.Object>>();
            var deferredSourceNullShaders = deferDormantSourceNullShaders ? new Dictionary<Material, Shader>() : null;
            var sourceNoGeometryOwners = new Dictionary<MeshRenderer, Material[]>();
            var sourceIgnoredTextOwners = new Dictionary<MeshRenderer, TextMesh>();
            var sourceShaderOwners = new Dictionary<Shader, PreviewShaderIdentity.AssetIdentity>();
            var sourceNullBodyMaterials = new Dictionary<Material, PreviewShaderIdentity.AssetIdentity>();
            var sourceNullSprites = new Dictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity>();
            registrationAttempt?.BeginIdentityMapping(loaded, root);
            IReadOnlyDictionary<Shader, ShaderConversionReport> identities;
            try
            {
                identities = loaded.IsLegacyGraphConsumer
                    ? PreviewShaderIdentity.MapLegacyGraphConsumer(sourcePrefab, assetAddress, loaded.GraphConversion, diagnostics, deferredSourceNullShaders, sourceNullBodyMaterials, sourceNullSprites)
                    : loaded.IsDependencyGraph ? PreviewShaderIdentity.Map(sourcePrefab, assetAddress, loaded.GraphConversion, diagnostics, loaded.GetGraphObject, materialOwners, deferredSourceNullShaders, sourceNoGeometryOwners, sourceShaderOwners, sourceIgnoredTextOwners, sourceNullBodyMaterials, sourceNullSprites)
                    : PreviewShaderIdentity.Map(sourcePrefab, assetAddress, loaded.Conversion, diagnostics, materialOwners, deferredSourceNullShaders, sourceShaderOwners, sourceNullBodyMaterials, sourceNullSprites);
            }
            catch
            {
                registrationAttempt?.RecordIdentityMappingFailure(loaded, root);
                throw;
            }
            registrationAttempt?.CompleteIdentityMapping(loaded, root);
            registrationAttempt?.BeginRendererMaterialHandoff(loaded, root);
            var geometryFraming = PreviewSkinnedGeometryFraming.Prepare(root, sourcePrefab, sourceRendererOrigins,
                identities, geometryProofs, materialColorCopies, diagnostics);
            var noGeometryParticleSources = new JArray();
            var certifiedNoGeometryParticles = new Dictionary<ParticleSystemRenderer, PreviewNoGeometryParticleActivationCertificate>();
            var certifiedNoGeometryObservations = new Dictionary<ParticleSystemRenderer, JObject>();
            diagnostics["nativeNoGeometryParticleSources"] = noGeometryParticleSources;
            JArray NoGeometryMaterialSlots(Material[] observed) => new JArray(observed.Select(material => new JObject
            {
                ["referenceIsNull"] = ReferenceEquals(material, null), ["nativeAlive"] = material != null,
                ["materialId"] = material ? material.GetInstanceID() : 0, ["materialName"] = material ? material.name : null,
                ["shaderReferenceIsNull"] = material ? (bool?)ReferenceEquals(material.shader, null) : null,
                ["shaderId"] = material && material.shader ? material.shader.GetInstanceID() : 0,
                ["shaderName"] = material && material.shader ? material.shader.name : null
            }));
            void RequireNoGeometryRetainedSlots(ParticleSystemRenderer particle, Material[] sourceSlots, Material[] slots, JObject sourceObservation)
            {
                sourceObservation["sourceMaterialSlotCount"] = sourceSlots.Length;
                sourceObservation["cloneMaterialSlotCount"] = slots.Length;
                sourceObservation["sourceMaterials"] = NoGeometryMaterialSlots(sourceSlots);
                sourceObservation["cloneMaterials"] = NoGeometryMaterialSlots(slots);
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    PreviewMaterialColorCopy colorCopy = null; if (slots[slot]) materialColorCopies?.TryGetValue(slots[slot], out colorCopy);
                    if ((colorCopy?.Original ?? slots[slot]) != sourceSlots[slot] || colorCopy != null && colorCopy.Material != slots[slot])
                    {
                        sourceObservation["validation"] = "rejected-slot-owner"; sourceObservation["rejectedSlot"] = slot;
                        sourceObservation["colorCopyOriginalId"] = colorCopy?.Original ? colorCopy.Original.GetInstanceID() : 0;
                        sourceObservation["colorCopyMaterialId"] = colorCopy?.Material ? colorCopy.Material.GetInstanceID() : 0;
                        throw new System.IO.InvalidDataException("A no-geometry particle slot lost its exact source Material getter: '"
                            + PreviewDiagnostics.Path(particle.transform) + "', slot " + slot + ". Exact source/clone and tint-copy identities are recorded in nativeNoGeometryParticleSources.");
                    }
                }
            }
            if (noGeometryParticleActivations != null)
                foreach (var pair in noGeometryParticleActivations)
                {
                    if (!pair.Key || pair.Value == null || sourceRendererOrigins == null
                        || !sourceRendererOrigins.TryGetValue(pair.Key, out var source)
                        || !(source is ParticleSystemRenderer sourceParticle))
                        throw new System.IO.InvalidDataException("A native activation certificate lost its exact current source renderer getter.");
                    pair.Value.RequireCurrent(root, sourceParticle, pair.Key, sourceParticle.sharedMaterials, pair.Key.sharedMaterials);
                }
            foreach (var particle in root.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                var emitter = particle.GetComponent<ParticleSystem>();
                if (particle.renderMode != ParticleSystemRenderMode.None || !emitter || emitter.trails.enabled) continue;
                if (sourceRendererOrigins == null || !sourceRendererOrigins.TryGetValue(particle, out var sourceRenderer)
                    || !(sourceRenderer is ParticleSystemRenderer sourceParticle) || sourceParticle.renderMode != ParticleSystemRenderMode.None
                    || !sourceParticle.GetComponent<ParticleSystem>() || sourceParticle.GetComponent<ParticleSystem>().trails.enabled)
                    throw new System.IO.InvalidDataException("A None-mode disabled-trails clone has no exact unchanged source particle owner.");
                var sourceSlots = sourceParticle.sharedMaterials; var slots = particle.sharedMaterials;
                var sourceObservation = new JObject { ["renderer"] = PreviewDiagnostics.Path(particle.transform),
                    ["sourceRendererId"] = sourceParticle.GetInstanceID(), ["cloneRendererId"] = particle.GetInstanceID(),
                    ["sourceBodyMode"] = "None", ["sourceTrailsEnabled"] = false,
                    ["sourceMaterialSlotCount"] = sourceSlots.Length, ["cloneMaterialSlotCount"] = slots.Length,
                    ["sourceMaterials"] = NoGeometryMaterialSlots(sourceSlots), ["cloneMaterials"] = NoGeometryMaterialSlots(slots),
                    ["validation"] = "source-and-clone-observed" };
                noGeometryParticleSources.Add(sourceObservation);
                PreviewNoGeometryParticleActivationCertificate activation = null;
                if (noGeometryParticleActivations?.TryGetValue(particle, out activation) == true)
                {
                    activation.RequireCurrent(root, sourceParticle, particle, sourceSlots, slots);
                    certifiedNoGeometryParticles.Add(particle, activation);
                    certifiedNoGeometryObservations.Add(particle, sourceObservation);
                    sourceObservation["activationCertificate"] = activation.Diagnostics();
                }
                if (sourceSlots.Length != slots.Length && activation == null)
                {
                    sourceObservation["validation"] = "rejected-array-shape";
                    throw new System.IO.InvalidDataException("A no-geometry particle clone changed its complete original Material array: '"
                        + PreviewDiagnostics.Path(particle.transform) + "', source renderer " + sourceParticle.GetInstanceID()
                        + " has " + sourceSlots.Length + " slots; clone renderer " + particle.GetInstanceID() + " has " + slots.Length
                        + ". Exact native slot identities are recorded in nativeNoGeometryParticleSources; no array restoration or truncation was performed.");
                }
                RequireNoGeometryRetainedSlots(particle, sourceSlots, slots, sourceObservation);
                sourceObservation["validation"] = activation == null ? "exact-source-owner" : "certified-native-activation-owner";
                sourceObservation["originalMaterialSlotCount"] = sourceSlots.Length;
                sourceObservation["materialSlotCount"] = slots.Length;
                sourceObservation["scope"] = "Exact original source/clone None body and disabled trails; no renderer geometry or Shader input delivery is required. Simulation, Lights, Materials and all original settings remain native.";
            }
            // Only exact source Materials survive this handoff. A replacement/color copy cannot
            // inherit a missing serialized Shader executable or its dormancy proof.
            var selectedMaterials = new HashSet<Material>(root.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials));
            var nonParticipatingSources = new HashSet<PreviewShaderIdentity.AssetIdentity>(loaded.IsLegacyGraphConsumer
                ? Array.Empty<PreviewShaderIdentity.AssetIdentity>() : loaded.IsDependencyGraph
                    ? PreviewShaderIdentity.SelectNonParticipatingShaderIdentities(loaded.GraphConversion, assetAddress)
                    : PreviewShaderIdentity.SelectNonParticipatingShaderIdentities(loaded.Conversion, assetAddress));
            var nonParticipatingShaders = new HashSet<Shader>(sourceShaderOwners.Where(pair => nonParticipatingSources.Contains(pair.Value)).Select(pair => pair.Key));
            var nonParticipatingNative = sourceShaderOwners.Where(pair => nonParticipatingShaders.Contains(pair.Key)
                && selectedMaterials.Any(material => material && material.shader == pair.Key))
                .ToDictionary(pair => pair.Key, pair => new PreviewNonParticipatingShaderInputs.SourceIdentity(pair.Value.File, pair.Value.PathId));
            var sourceNullCloneMaterials = MapSourceNullBodyClones(root, sourceNullBodyMaterials, sourceRendererOrigins);
            var nonParticipatingInputs = nonParticipatingNative.Count == 0 && sourceNullCloneMaterials.Count == 0 ? null
                : PreviewNonParticipatingShaderInputs.Create(root, nonParticipatingNative,
                    materialOwners.Keys.Concat(sourceNullBodyMaterials.Keys).Where(material => material).Distinct()
                        .ToDictionary(material => material, material => material.shader), materialColorCopies,
                    allowOrphanCanvasRenderers: true, sourceNullMaterials: sourceNullCloneMaterials);
            var selectedNullSprites = new Dictionary<SpriteRenderer, PreviewNonParticipatingShaderInputs.SourceNullSpriteIdentity>();
            foreach (var origin in sourceRendererOrigins ?? new Dictionary<Renderer, Renderer>())
                if (origin.Value is SpriteRenderer sourceSprite && sourceNullSprites.TryGetValue(sourceSprite, out var identity))
                {
                    if (!(origin.Key is SpriteRenderer cloneSprite))
                        throw new System.IO.InvalidDataException("A source-null Sprite clone changed its concrete renderer type.");
                    selectedNullSprites.Add(cloneSprite, identity);
                }
            if (selectedNullSprites.Count != 0)
                nonParticipatingInputs = PreviewNonParticipatingShaderInputs.CreateForSourceNullSprites(
                    root, selectedNullSprites, nonParticipatingInputs, materialColorCopies);
            else if (sourceNullSprites.Count != 0 && sourceRendererOrigins == null)
                throw new System.IO.InvalidDataException("Source-null Sprites require exact source-to-clone renderer receipts.");
            diagnostics["sourceNullSpriteOwners"] = new JObject
            {
                ["sourceOwnerCount"] = sourceNullSprites.Count, ["selectedCloneCount"] = selectedNullSprites.Count,
                ["scope"] = "Literal source Sprite PPtr(0,0), complete matched source prefab/Material/Shader owners and exact selected-clone origins; no Sprite, geometry, input or draw is supplied. Lifetime producer/owner drift rejects before Cull."
            };
            diagnostics["nonParticipatingSourceNullBodyMaterials"] = new JArray(sourceNullCloneMaterials.Select(pair => new JObject
            {
                ["serializedFile"] = pair.Value.SerializedFile, ["materialPathId"] = pair.Value.MaterialPathId,
                ["nativeMaterialInstanceId"] = pair.Key.GetInstanceID(), ["serializedShaderFileId"] = 0, ["serializedShaderPathId"] = 0,
                ["shaderReportAssociated"] = false,
                ["scope"] = "Exact source Material and source-to-clone None-mode body0 occurrences only; original opaque Shader getter retained without selection by shared error Shader identity. Existing qualified trail1 registration required."
            }));
            diagnostics["nonParticipatingShaderInputDemand"] = new JArray(sourceShaderOwners.Where(pair => nonParticipatingShaders.Contains(pair.Key))
                .Select(pair => new JObject { ["serializedFile"] = pair.Value.File, ["shaderPathId"] = pair.Value.PathId,
                    ["nativeShaderInstanceId"] = pair.Key.GetInstanceID(), ["hasCurrentCloneUse"] = nonParticipatingNative.ContainsKey(pair.Key),
                    ["convertedReportAssociated"] = identities.ContainsKey(pair.Key),
                    ["scope"] = "Every selected source use is exact None-mode body0; current native original Material consumers independently closed. No report is invented for an unconverted Shader. Existing qualified trail1 registration is required; original body Shader/Material retained without supplying inputs or draws." }));
            if (deferredSourceNullShaders != null && selectedMaterials.Any(material => material
                && deferredSourceNullShaders.Values.Contains(material.shader) && !deferredSourceNullShaders.ContainsKey(material)))
                throw new System.IO.InvalidDataException("A replacement Material cannot inherit a source-null Shader's exact original dormancy proof.");
            var selectedSourceNullShaders = deferredSourceNullShaders?.Where(pair => selectedMaterials.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            var dormantSourceNullHandoff = selectedSourceNullShaders != null && selectedSourceNullShaders.Count != 0
                ? PreviewDormantSourceNullShaderHandoff.Create(root, selectedSourceNullShaders) : null;
            var noGeometryClones = new HashSet<MeshRenderer>();
            foreach (var pair in sourceRendererOrigins ?? new Dictionary<Renderer, Renderer>())
            {
                if (!(pair.Value is MeshRenderer sourceRenderer) || !sourceNoGeometryOwners.TryGetValue(sourceRenderer, out var slots)) continue;
                if (!(pair.Key is MeshRenderer cloneRenderer) || !cloneRenderer
                    || cloneRenderer.transform != root.transform && !cloneRenderer.transform.IsChildOf(root.transform)
                    || !cloneRenderer.sharedMaterials.SequenceEqual(slots)
                    || cloneRenderer.enabled != sourceRenderer.enabled
                    || cloneRenderer.gameObject.activeSelf != sourceRenderer.gameObject.activeSelf)
                    throw new System.IO.InvalidDataException("A source-proven no-geometry clone changed its exact renderer or complete original Material owners.");
                noGeometryClones.Add(cloneRenderer);
            }
            if (sourceNoGeometryOwners.Count != 0)
            {
                if (sourceRendererOrigins == null)
                    throw new System.IO.InvalidDataException("Source-proven no-geometry font owners require exact clone origin receipts.");
                var opaqueSourceMaterials = new HashSet<Material>(sourceNoGeometryOwners.Values.SelectMany(slots => slots).Where(material => material));
                if (root.GetComponentsInChildren<Renderer>(true).Any(renderer => renderer.sharedMaterials.Any(opaqueSourceMaterials.Contains)
                    && (!(renderer is MeshRenderer meshRenderer) || !noGeometryClones.Contains(meshRenderer))))
                    throw new System.IO.InvalidDataException("A clone renderer without exact source origin receipts references a no-geometry font Material owner.");
            }
            var ignoredTextClones = new HashSet<MeshRenderer>();
            foreach (var pair in sourceRendererOrigins ?? new Dictionary<Renderer, Renderer>())
            {
                if (!(pair.Value is MeshRenderer sourceRenderer) || !sourceIgnoredTextOwners.TryGetValue(sourceRenderer, out var sourceText)) continue;
                var clone = pair.Key as MeshRenderer;
                if (!clone || clone.transform != root.transform && !clone.transform.IsChildOf(root.transform)
                    || !clone.sharedMaterials.SequenceEqual(sourceRenderer.sharedMaterials)
                    || clone.enabled != sourceRenderer.enabled || clone.gameObject.activeSelf != sourceRenderer.gameObject.activeSelf
                    || !PreviewIgnoredTextRendererRegistration.SourceStateMatches(sourceText, clone.GetComponent<TextMesh>()))
                    throw new System.IO.InvalidDataException("An ignored-text clone changed its exact source TextMesh, Font, Material or activity owners.");
                ignoredTextClones.Add(clone);
            }
            if (sourceIgnoredTextOwners.Count != 0 && sourceRendererOrigins == null)
                throw new System.IO.InvalidDataException("Ignored TextMesh owners require exact selected-clone origin receipts.");
            diagnostics["ignoredTextOwners"] = new JObject
            {
                ["sourceOwnerCount"] = sourceIgnoredTextOwners.Count, ["selectedCloneCount"] = ignoredTextClones.Count,
                ["sourceRendererIds"] = new JArray(sourceIgnoredTextOwners.Keys.Select(renderer => renderer.GetInstanceID())),
                ["scope"] = "Exact TextMesh/Font producer and complete original Material/Shader owners; only selected proven text draws are suppressed. Shared non-font users retain their required executable and inputs."
            };
            diagnostics["noGeometryFontOwners"] = new JObject
            {
                ["sourceOwnerCount"] = sourceNoGeometryOwners.Count, ["selectedCloneCount"] = noGeometryClones.Count,
                ["sourceRendererIds"] = new JArray(sourceNoGeometryOwners.Keys.Select(renderer => renderer.GetInstanceID())),
                ["scope"] = "Exact source-proven font Material owners without a geometry producer; full bindings preserved and selected clones require suppression/mutation ownership."
            };
            if (identities.Count == 0 && dormantSourceNullHandoff == null && noGeometryClones.Count == 0 && ignoredTextClones.Count == 0 && nonParticipatingInputs == null) return null;
            var legacyMap = new Dictionary<Shader, ShaderConversionReport>();
            var monoMap = new Dictionary<Shader, PreviewMonoShaderContract>();
            var familyMap = new Dictionary<Shader, PreviewMaterialPassFamily>();
            var materialPassMap = new Dictionary<Material, PreviewMaterialPassSet>();
            var nativeShadowGetters = new Dictionary<Material, Func<long, UnityEngine.Object>>();
            var materialPassIdentities = new Dictionary<PreviewMaterialPassSet, Tuple<Shader, ShaderConversionReport>>();
            var resolvedMaterialFamilies = new Dictionary<Material, PreviewMaterialPassFamily>();
            var retainedEmpty = new JArray();
            Dictionary<Renderer, Material[]> runtimeMaterials = null;
            bool IsControlled(Shader shader) => monoMap.ContainsKey(shader) || familyMap.ContainsKey(shader);
            void ResolveMaterialFamily(Material material, PreviewMaterialPassFamily family)
            {
                if (resolvedMaterialFamilies.TryGetValue(material, out var resolvedFamily))
                {
                    if (!ReferenceEquals(resolvedFamily, family))
                        throw new InvalidOperationException("An exact Material was assigned incompatible camera-pass families.");
                    return;
                }
                if (materialPassMap.TryGetValue(material, out var existing))
                {
                    if (existing.Source != material || !family.PreservesNativeSchedulingTrailProfile(existing))
                        throw new InvalidOperationException("An exact Material already has an incompatible private camera-pass profile.");
                    resolvedMaterialFamilies.Add(material, family);
                    return;
                }
                var report = identities[material.shader];
                // Exact native stages still need the selected receipt's source owner
                // when it certifies an ordinary trail's unconsumed shadow inputs.
                if (family.RequiresNativeReflectionOwner || family.RequiresRetainedNativeMaterialGroupOwner || family.RequiresGraphNativeMaterialOwner || family.RequiresOriginalSpsNativeMaterialOwner || family.RequiresOriginalSpiNativeMaterialOwner || family.RequiresOriginalSpiScalarNativeMaterialOwner || family.RequiresOriginalSpiCameraOwner || family.RequiresPairedStaticGeometryOwner || family.RequiresNativeAuthoredMaterialOwner || family.RequiresNativeGlobalArrayProvider || family.RequiresLegacyMaterialInstancingOwner && material.enableInstancing
                    || loaded.HasSelectedNativeEquivalentVariant(family, material, report)
                    || family.UsesAssociatedCameraFeatureSelection
                    || family.UsesOriginal2021FeatureSelection || family.UsesNativeSpriteFeatureSelection || family.UsesNativeLineFeatureSelection)
                {
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                    var original = colorCopy?.Original ?? material;
                    bool hasMaterialOwner = materialOwners.TryGetValue(original, out var materialOwner);
                    // These existing families retain and revalidate the owning getter during submission.
                    bool retainsOwnerGetter = family.RequiresNativeReflectionOwner || family.RequiresRetainedNativeMaterialGroupOwner || family.RequiresGraphNativeMaterialOwner || family.UsesAssociatedCameraFeatureSelection || family.RequiresNativeAuthoredMaterialOwner || family.RequiresOriginalSpiNativeMaterialOwner || family.RequiresOriginalSpiScalarNativeMaterialOwner || family.RequiresOriginalSpiCameraOwner || family.RequiresPairedStaticGeometryOwner || family.RequiresLegacyMaterialInstancingOwner && material.enableInstancing
                        || loaded.HasSelectedNativeEquivalentVariant(family, material, report);
                    if (!hasMaterialOwner && retainsOwnerGetter && loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer && sourceRendererOrigins != null)
                    {
                        if (animatedMaterialSources == null)
                            animatedMaterialSources = PreviewShaderIdentity.ReadAnimatedMaterialSources(loaded.GraphConversion, assetAddress);
                        var getter = PreviewShaderIdentity.MapAnimatedMaterialOwner(sourcePrefab, root, sourceRendererOrigins,
                            animatedMaterialSources, original, material, report, loaded.GetGraphObject, materialOwners, diagnostics);
                        animatedOwnerGetters.Add(original, getter);
                        hasMaterialOwner = materialOwners.TryGetValue(original, out materialOwner);
                    }
                    if (!hasMaterialOwner || animatedOwnerGetters.ContainsKey(original) && !retainsOwnerGetter
                        || (materialOwner.File != report.SerializedFile && !family.UsesNativeSpriteRendererFields && !family.RequiresGraphNativeMaterialOwner) || original.shader != material.shader)
                        throw new System.IO.InvalidDataException("Material family has no exact source-prefab Material owner association."
                            + " Current Material '" + material.name + "' (instance " + material.GetInstanceID()
                            + "), original '" + original.name + "' (instance " + original.GetInstanceID()
                            + "), Shader '" + material.shader.name + "' (instance " + material.shader.GetInstanceID()
                            + "), report '" + report.SerializedFile + "':" + report.ShaderPathId
                            + ", hasMaterialOwner=" + hasMaterialOwner
                            + ", owner=" + (hasMaterialOwner ? "'" + materialOwner.File + "':" + materialOwner.PathId : "<none>")
                            + ", tintWitness=" + (colorCopy == null ? "<none>" : "current=" + colorCopy.Material.GetInstanceID()
                                + ", original=" + colorCopy.Original.GetInstanceID()) + ".");
                    Func<long, UnityEngine.Object> getOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter)
                        ? animatedGetter : pathId => pathId == materialOwner.PathId ? original : null;
                    if ((family.RequiresNativeReflectionOwner || family.RequiresRetainedNativeMaterialGroupOwner || family.UsesNativeLineFeatureSelection || family.RequiresOriginalSpsNativeMaterialOwner)
                        && loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
                    {
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        if (family.RequiresNativeReflectionOwner || family.RequiresRetainedNativeMaterialGroupOwner || family.UsesNativeLineFeatureSelection)
                            getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                        else
                            // Preserve the selected source-prefab Material association while
                            // additionally resolving the generated HDR input's local Cube.
                            getOwner = pathId => pathId == materialOwner.PathId ? original : loaded.GetGraphObject(member.MemberId, pathId);
                    }
                    if ((family.UsesDiagnosticNativeMixedMaterialGroups || family.RequiresPairedStaticGeometryOwner || family.UsesTessellationGeometryFeatureSelection)
                        && loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
                    {
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        // These groups need the original Shader as well as the selected
                        // source-prefab Material; keep that existing Material witness.
                        var getMaterialOwner = getOwner;
                        getOwner = family.UsesTessellationGeometryFeatureSelection && loaded.NativeShadowArtifact(report) != null
                            ? (Func<long, UnityEngine.Object>)(pathId => pathId == materialOwner.PathId
                                ? getMaterialOwner(pathId) : loaded.GetGraphObject(member.MemberId, pathId))
                            : pathId => pathId == report.ShaderPathId
                                ? loaded.GetGraphObject(member.MemberId, pathId) : getMaterialOwner(pathId);
                        if (family.UsesTessellationGeometryFeatureSelection) nativeShadowGetters[material] = getOwner;
                    }
                    if (family.RequiresNativeReflectionOwner)
                        materialPassMap.Add(material, family.ResolveNativeReflection(material, materialOwner.PathId, getOwner, colorCopy));
                    else if (family.RequiresRetainedNativeMaterialGroupOwner)
                    {
                        if (!loaded.IsDependencyGraph || loaded.IsLegacyGraphConsumer)
                            throw new System.IO.InvalidDataException("Retained native material groups require their exact graph Material and Shader getters.");
                        materialPassMap.Add(material, family.ResolveRetainedNativeMaterialGroups(material, materialOwner.PathId, getOwner, colorCopy));
                    }
                    else if (family.RequiresGraphNativeMaterialOwner)
                        materialPassMap.Add(material, family.ResolveGraphNativeMaterialGlobals(material, materialOwner.File,
                            materialOwner.PathId, loaded.GetGraphObject, colorCopy));
                    else if (loaded.TryResolveNativeEquivalentVariants(family, material, report, materialOwner.PathId, colorCopy, out var equivalentVariants,
                        animatedOwnerGetters.TryGetValue(original, out var variantOwnerGetter) ? variantOwnerGetter : null))
                        materialPassMap.Add(material, equivalentVariants);
                    else if (family.UsesNativeLineFeatureSelection)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveNativeLineFeatures(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveNativeLineFeatures(material, materialOwner.PathId, getOwner));
                    else if (family.UsesNativeSpriteRendererFields)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveNativeSpriteFeatures(colorCopy, materialOwner.File, materialOwner.PathId, getOwner)
                            : family.ResolveNativeSpriteFeatures(material, materialOwner.File, materialOwner.PathId, getOwner));
                    else if (family.UsesNativeSpriteFeatureSelection)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveNativeSpriteFeatures(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveNativeSpriteFeatures(material, materialOwner.PathId, getOwner));
                    else if (family.UsesOriginal2021FeatureSelection)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveOriginal2021Features(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveOriginal2021Features(material, materialOwner.PathId, getOwner));
                    else if (family.RequiresPairedStaticGeometryOwner)
                        materialPassMap.Add(material, family.ResolvePairedStaticGeometry(material, materialOwner.PathId, getOwner, colorCopy));
                    else if (family.RequiresOriginalSpiCameraOwner)
                        materialPassMap.Add(material, family.ResolveOriginalSpiCamera(material, materialOwner.PathId, getOwner, colorCopy));
                    else if (family.RequiresOriginalSpiScalarNativeMaterialOwner)
                        materialPassMap.Add(material, family.ResolveOriginalSpiScalarNativeGlobals(material, materialOwner.PathId, getOwner, colorCopy));
                    else if (family.RequiresOriginalSpiNativeMaterialOwner)
                        materialPassMap.Add(material, family.ResolveOriginalSpiNativeGlobals(material, materialOwner.PathId, getOwner, colorCopy));
                    else if (family.RequiresOriginalSpsNativeMaterialOwner)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveOriginalSpsNativeGlobals(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveOriginalSpsNativeGlobals(material, materialOwner.PathId, getOwner));
                    else if (family.RequiresNativeAuthoredMaterialOwner || family.UsesAssociatedCameraFeatureSelection || family.RequiresLegacyMaterialInstancingOwner && material.enableInstancing)
                        materialPassMap.Add(material, colorCopy != null
                            ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner));
                    else
                        materialPassMap.Add(material, colorCopy != null
                            ? family.ResolveNativeGlobalArrays(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveNativeGlobalArrays(material, materialOwner.PathId, getOwner));
                }
                else if ((PreviewCameraCaptureArtifact.DeclaresCapture(report)
                    || report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture")
                    || family.UsesCurrentSpiMonoDepthFeatureSelection)
                    && loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
                {
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                    Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                    materialPassMap.Add(material, materialColorCopies != null && materialColorCopies.TryGetValue(material, out var colorCopy)
                        ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner));
                }
                else if (!loaded.IsDependencyGraph && PreviewCameraCaptureArtifact.DeclaresCapture(report))
                {
                    // The serialized/native prefab map already proved these original owners.
                    // Unreferenced stored owners remain unresolved and fail the capture family's all-owner check.
                    var owners = materialOwners.Where(pair => pair.Value.File == report.SerializedFile)
                        .ToDictionary(pair => pair.Value.PathId, pair => pair.Key);
                    Func<long, UnityEngine.Object> getOwner = pathId => owners.TryGetValue(pathId, out var owner) ? owner : null;
                    materialPassMap.Add(material, materialColorCopies != null && materialColorCopies.TryGetValue(material, out var colorCopy)
                        ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner));
                }
                else materialPassMap.Add(material, family.Resolve(material));
                materialPassMap[material] = loaded.AssociateSubshaderIdentity(materialPassMap[material], report);
                if (loaded.HasVertexBloomProperty(report) && materialPassMap[material].HasVertexBloomPropertySource)
                {
                    PreviewMaterialColorCopy bloomColorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out bloomColorCopy);
                    if (!materialOwners.TryGetValue(bloomColorCopy?.Original ?? material, out var bloomOwner)
                        || bloomOwner.File != report.SerializedFile)
                        throw new System.IO.InvalidDataException("Private bloom exposure lost its exact source-prefab Material owner.");
                    materialPassMap[material] = loaded.AssociateVertexBloomProperty(materialPassMap[material], report, bloomOwner.PathId, bloomColorCopy);
                }
                if (loaded.HasNamedGlobalTextureProperty(report) && materialPassMap[material].HasNamedGlobalTexturePropertySource)
                {
                    PreviewMaterialColorCopy namedColorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out namedColorCopy);
                    if (!materialOwners.TryGetValue(namedColorCopy?.Original ?? material, out var namedOwner)
                        || namedOwner.File != report.SerializedFile)
                        throw new System.IO.InvalidDataException("Private named-global exposure lost its exact source-prefab Material owner.");
                    materialPassMap[material] = loaded.AssociateNamedGlobalTextureProperty(materialPassMap[material], report, namedOwner.PathId, namedColorCopy);
                }
                materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                resolvedMaterialFamilies.Add(material, family);
            }
            PreviewMonoShaderContract AssociateControlledViewer(Shader shader, PreviewMonoShaderContract contract)
            {
                contract = loaded.AssociateSubshaderIdentity(shader, contract);
                if (XRSettings.enabled || camera && camera.stereoEnabled) contract = loaded.AssociateSharedViewport0(shader, contract,
                    (materialColorCopies?.Values ?? Enumerable.Empty<PreviewMaterialColorCopy>()).Where(copy => copy != null && copy.Original && copy.Original.shader == shader).Distinct());
                if (!(contract.UsesOriginal2021DiagnosticViewLayout || contract.UsesLegacyParticleArrayDepthLayout || contract.RequiresOptionalNativeGlobalTextureOwners
                        || contract.RequiresNativeTextureTexelSizeDefaultOwners)
                    || loaded.IsLegacyGraphConsumer || !loaded.IsDependencyGraph && !contract.UsesLegacyParticleArrayDepthLayout
                        && !contract.RequiresNativeTextureTexelSizeDefaultOwners && !contract.RequiresOptionalNativeGlobalTextureOwners) return contract;
                Func<long, UnityEngine.Object> getOwner;
                if (loaded.IsDependencyGraph)
                {
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == contract.Report.SerializedFile);
                    getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                }
                else
                {
                    var owners = materialOwners.Where(pair => pair.Value.File == contract.Report.SerializedFile)
                        .ToDictionary(pair => pair.Value.PathId, pair => pair.Key);
                    getOwner = pathId => owners.TryGetValue(pathId, out var owner) ? owner : null;
                }
                if (!contract.UsesLegacyParticleArrayDepthLayout && !contract.RequiresOptionalNativeGlobalTextureOwners
                    && !contract.RequiresNativeTextureTexelSizeDefaultOwners)
                    return contract.WithNativeMaterialOwners(shader, getOwner);
                var colorCopies = (materialColorCopies?.Values ?? Enumerable.Empty<PreviewMaterialColorCopy>())
                    .Where(copy => copy != null && copy.Original && copy.Original.shader == shader).Distinct().ToArray();
                foreach (var copy in colorCopies)
                    if (!materialOwners.TryGetValue(copy.Original, out var owner) || owner.File != contract.Report.SerializedFile
                        || getOwner(owner.PathId) != copy.Original)
                        throw new System.IO.InvalidDataException("Legacy depth color copy has no exact source-prefab and owning-member Material association.");
                var associated = contract.WithNativeMaterialOwners(shader, getOwner, colorCopies);
                return associated.RequiresOptionalNativeGlobalTextureOwners
                    ? loaded.AssociateOptionalAudioTextureProperty(shader, associated).WithOptionalInputPolicy(PreparedShaderInputPolicy.UrpCompatible) : associated;
            }
            void PromoteControlledViewer(Shader shader, ShaderConversionReport report)
            {
                var family = PreparePromotedNativeMaterialFamily(loaded, report);
                if (family == null) monoMap.Add(shader, AssociateControlledViewer(shader, PrepareControlledViewer(loaded, report)));
                else
                {
                    familyMap.Add(shader, family);
                    // Early trail promotions precede dormant-body selection. The original
                    // family pass resolves them once runtimeMaterials has been established.
                    if (runtimeMaterials != null)
                        foreach (var material in runtimeMaterials.Values.SelectMany(materials => materials)
                            .Where(material => material && material.shader == shader).Distinct())
                            ResolveMaterialFamily(material, family);
                }
                legacyMap.Remove(shader);
            }
            var renderers = root.GetComponentsInChildren<Renderer>(true)
                .Where(renderer => dormantSourceNullHandoff?.ContainsRenderer(renderer) != true
                    && nonParticipatingInputs?.OwnsSourceNullSprite(renderer) != true
                    && (!(renderer is MeshRenderer meshRenderer) || !noGeometryClones.Contains(meshRenderer) && !ignoredTextClones.Contains(meshRenderer))).ToArray();
            var originals = renderers.ToDictionary(renderer => renderer, renderer => renderer.sharedMaterials);
            var sourceNullBodyRenderers = new HashSet<Renderer>(renderers.Where(renderer =>
                nonParticipatingInputs?.OwnsSourceNullBody(renderer, originals[renderer].ElementAtOrDefault(0)) == true));
            var remainingShaders = new HashSet<Shader>(originals.Values.SelectMany(materials => materials)
                .Where(material => material && material.shader).Select(material => material.shader));
            foreach (var identity in identities)
            {
                if (nonParticipatingShaders.Contains(identity.Key)) continue;
                if (dormantSourceNullHandoff != null && !remainingShaders.Contains(identity.Key)) continue;
                if (inputFreeEmptyReports.Contains(identity.Value))
                {
                    if (!identity.Key || !identity.Key.isSupported)
                        throw new NotSupportedException("The native target does not support the preserved programless-primary shader.");
                    retainedEmpty.Add(new JObject { ["serializedFile"] = identity.Value.SerializedFile,
                        ["shaderPathId"] = identity.Value.ShaderPathId, ["nativeShaderInstanceId"] = identity.Key.GetInstanceID(),
                        ["scope"] = "Stored input-free programs converted; empty primary metadata and native material/pass selection retained without replacement executable or input bindings. FPFC only." });
                    continue;
                }
                if (materialPassFamilies.TryGetValue(identity.Value, out var spriteFamily) && spriteFamily.UsesNativeSpriteFeatureSelection)
                    familyMap.Add(identity.Key, spriteFamily);
                else if (contracts.TryGetValue(identity.Value, out var contract))
                {
                    monoMap.Add(identity.Key, AssociateControlledViewer(identity.Key, contract));
                }
                else if (materialPassFamilies.TryGetValue(identity.Value, out var family)) familyMap.Add(identity.Key, family);
                else if (legacyReports.Contains(identity.Value)) legacyMap.Add(identity.Key, identity.Value);
                else throw new InvalidOperationException("A mapped converted Shader was not prepared before native loading.");
            }
            diagnostics["preservedEmptyPrimaryShaders"] = retainedEmpty;
            diagnostics["dormantSourceNullShaderHandoff"] = new JObject
            {
                ["optIn"] = deferDormantSourceNullShaders, ["rendererCount"] = dormantSourceNullHandoff?.RendererCount ?? 0,
                ["sourceMaterialIds"] = new JArray(selectedSourceNullShaders?.Keys.Select(material => material.GetInstanceID()) ?? Enumerable.Empty<int>()),
                ["scope"] = "Whole authored-dormant renderer owners excluded from viewer/pass selection; exact opaque Shader getters have no conversion report or executable association."
            };
            if (dormantSourceNullHandoff != null || nonParticipatingInputs != null)
            {
                if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                if (monoAttachment == null) monoAttachment = mono.Attach(camera);
            }
            var graphTrailAuthoredMaterials = new HashSet<Material>();
            var graphTrailAuthoredProfiles = new JArray();
            diagnostics["graphTrailAuthoredMaterialProfiles"] = graphTrailAuthoredProfiles;
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
                foreach (var shader in familyMap.Keys.Where(shader => familyMap[shader].UsesNativeSpriteRendererFields).ToArray())
                {
                    var trailMaterials = originals.Where(pair => pair.Key is TrailRenderer && pair.Value.Length == 1)
                        .Select(pair => pair.Value[0]).Where(material => material && material.shader == shader).Distinct().ToArray();
                    if (trailMaterials.Length == 0 || !PreviewMonoShaderContract.TryReadGraphTrailAuthoredMaterialFeatureFamily(
                        loaded.GraphConversion, identities[shader], out var trailFamily)) continue;
                    foreach (var material in trailMaterials)
                    {
                        // Selection belongs to exact Trail owners; a shared Material cannot borrow this provider in another renderer role.
                        if (originals.Any(pair => !(pair.Key is TrailRenderer) && pair.Value.Contains(material)))
                            throw new NotSupportedException("Graph TrailRenderer authored fields share an exact Material with another renderer kind; preserve its original owner.");
                        if (materialPassMap.ContainsKey(material))
                            throw new InvalidOperationException("An exact TrailRenderer Material already has a camera-pass profile.");
                        PreviewMaterialColorCopy colorCopy = null;
                        if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                        var original = colorCopy?.Original ?? material;
                        if (!materialOwners.TryGetValue(original, out var owner))
                            throw new System.IO.InvalidDataException("Graph TrailRenderer lacks its exact source-prefab Material owner.");
                        var selected = loaded.AssociateSubshaderIdentity(trailFamily.Resolve(material, owner.File, owner.PathId,
                            loaded.GetGraphObject, colorCopy), identities[shader]);
                        materialPassMap.Add(material, selected);
                        materialPassIdentities[selected] = Tuple.Create(shader, identities[shader]);
                        graphTrailAuthoredMaterials.Add(material);
                        graphTrailAuthoredProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(),
                            ["storedOwnerMember"] = owner.File, ["storedOwnerPathId"] = owner.PathId,
                            ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                            ["scope"] = "Exact graph-owned one-slot TrailRenderer; selected ordinary Material Color/Flip fields and unchanged compiled reads. PerRendererData/instancing inputs remain held; consumed property/constant-buffer overrides reject. Native generated geometry and numeric delivery remain unverified." });
                    }
                }
            foreach (var shader in familyMap.Keys.Where(shader => familyMap[shader].UsesNativeSpriteFeatureSelection).ToArray())
            {
                var spriteMaterials = originals.Where(pair => pair.Key is SpriteRenderer).SelectMany(pair => pair.Value)
                    .Where(material => material && material.shader == shader).Distinct().ToArray();
                foreach (var material in spriteMaterials)
                {
                    if (originals.Any(pair => !(pair.Key is SpriteRenderer) && pair.Value.Contains(material)))
                        throw new NotSupportedException("Native Sprite feature selection cannot share one Material pass set with another renderer kind; preserve the original shared owner.");
                    ResolveMaterialFamily(material, familyMap[shader]);
                }
                // Selection belongs to exact Sprite slots. Other Materials using this
                // Shader keep the existing default contract and input/scheduling policy.
                if ((spriteMaterials.Length != 0 && !familyMap[shader].UsesNativeSpriteRendererFields) || originals.Any(pair => !(pair.Key is SpriteRenderer)
                    && pair.Value.Any(material => material && material.shader == shader && !graphTrailAuthoredMaterials.Contains(material))))
                    monoMap.Add(shader, AssociateControlledViewer(shader, PrepareControlledViewer(loaded, identities[shader])));
                familyMap.Remove(shader);
            }
            // A None-mode emitter never draws body0. Resolve its converted active trail
            // under one native owner before deciding which body shaders are dormant-only.
            // Otherwise the still-legacy trail can keep an unused body capture family active.
            var privateTrailShaders = new HashSet<Shader>();
            var privateTrailMaterials = new HashSet<Material>();
            var originalPlayerTrailFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var nativeTrailGroupFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var nativeTrailGroupRejections = new HashSet<ShaderConversionReport>();
            var mixedNativeTrailFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var mixedNativeTrailRejections = new HashSet<ShaderConversionReport>();
            var forwardBaseNativeTrailFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var forwardBaseNativeTrailRejections = new HashSet<ShaderConversionReport>();
            var forwardBaseNativeTrailProfiles = new JArray();
            diagnostics["nativeForwardBaseAuthoredTrailProfiles"] = forwardBaseNativeTrailProfiles;
            var nativeTrailGroupProfiles = new JArray();
            var nativeTrailGroupDispatch = new JArray();
            diagnostics["nativeTrailAuthoredMaterialGroupDispatch"] = nativeTrailGroupDispatch;
            var nativeBlockTrailMaterials = new HashSet<Material>(renderers.OfType<ParticleSystemRenderer>()
                .Where(particle => particle.renderMode == ParticleSystemRenderMode.None && particle.GetComponent<ParticleSystem>() is ParticleSystem emitter
                    && emitter.trails.enabled && originals[particle].Length == 2 && originals[particle][1] && particle.HasPropertyBlock())
                .Select(particle => originals[particle][1]));
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var materials = originals[particle]; var emitter = particle.GetComponent<ParticleSystem>();
                if (particle.renderMode != ParticleSystemRenderMode.None || !emitter || !emitter.trails.enabled || materials.Length != 2
                    || !materials[1] || !materials[1].shader) continue;
                bool hasReport = identities.TryGetValue(materials[1].shader, out var report);
                bool hasReceipt = hasReport && loaded.HasNativeScheduling(report);
                var dispatch = new JObject
                {
                    ["rendererId"] = particle.GetInstanceID(), ["sourceMaterialId"] = materials[1].GetInstanceID(),
                    ["sourceInstancingEnabled"] = materials[1].enableInstancing,
                    ["materialBlockObservedInPrepass"] = nativeBlockTrailMaterials.Contains(materials[1]),
                    ["hasPropertyBlockAtDispatch"] = particle.HasPropertyBlock(),
                    ["exactShaderReport"] = hasReport,
                    ["serializedFile"] = hasReport ? report.SerializedFile : null,
                    ["shaderPathId"] = hasReport ? (JToken)new JValue(report.ShaderPathId) : JValue.CreateNull(),
                    ["authoredGroupReportEligible"] = hasReport && PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report),
                    ["original2021Source"] = hasReport && report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null),
                    ["noneModeSchedulingReceipt"] = hasReceipt, ["existingMaterialProfile"] = materialPassMap.ContainsKey(materials[1]),
                    ["selectedRoute"] = materialPassMap.ContainsKey(materials[1]) ? "existingMaterialProfile" : "pending"
                };
                nativeTrailGroupDispatch.Add(dispatch);
                // This diagnostic route keeps the source ForwardBase scheduling and
                // native trail geometry. It never borrows a private untagged-pass receipt.
                if (loaded.IsDependencyGraph && hasReport && !materialPassMap.ContainsKey(materials[1])
                    && originals.All(pair => pair.Value.Select((material, slot) => new { material, slot })
                        .Where(value => value.material == materials[1]).All(value => pair.Key is ParticleSystemRenderer owner
                            && owner.renderMode == ParticleSystemRenderMode.None && owner.GetComponent<ParticleSystem>() is ParticleSystem system
                            && system.trails.enabled && pair.Value.Length == 2 && (value.slot == 0 || value.slot == 1))))
                {
                    if (!mixedNativeTrailFamilies.ContainsKey(report) && !mixedNativeTrailRejections.Contains(report))
                    {
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        var bytes = member.Archive == OriginalArchiveRole.Consumer
                            ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                        if (PreviewMonoShaderContract.TryReadDiagnosticNativeMixedMaterialGroupsFamily(bytes, report, out var discoveredMixedFamily))
                            mixedNativeTrailFamilies.Add(report, discoveredMixedFamily);
                        else mixedNativeTrailRejections.Add(report);
                    }
                    if (mixedNativeTrailFamilies.TryGetValue(report, out var mixedFamily))
                    {
                        PreviewMaterialColorCopy colorCopy = null;
                        if (materialColorCopies != null) materialColorCopies.TryGetValue(materials[1], out colorCopy);
                        if (!materialOwners.TryGetValue(colorCopy?.Original ?? materials[1], out var mixedOwner) || mixedOwner.File != report.SerializedFile)
                            throw new System.IO.InvalidDataException("Diagnostic mixed native trail groups require the exact local stored Material owner.");
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                        var selected = colorCopy != null ? mixedFamily.Resolve(colorCopy, getOwner) : mixedFamily.Resolve(materials[1], getOwner);
                        selected = loaded.AssociateSubshaderIdentity(selected, report);
                        materialPassMap.Add(materials[1], selected);
                        materialPassIdentities[selected] = Tuple.Create(materials[1].shader, report);
                        dispatch["selectedRoute"] = "diagnosticNativeMixedTrailGroups";
                        nativeTrailGroupProfiles.Add(new JObject { ["sourceMaterialId"] = materials[1].GetInstanceID(),
                            ["storedOwnerPathId"] = mixedOwner.PathId,
                            ["scope"] = "Complete typed native mixed Material/global groups retained on the unchanged ForwardBase None-mode trail slot1. Current native precedence retained; no CPU field lookup, replacement buffer or supplied producer. Source values and GPU delivery unqualified." });
                    }
                }
                // Authored ForwardBase already has a distinct native route. It must not
                // borrow the private untagged-pass receipt or enter a static mesh partition.
                if (loaded.IsDependencyGraph && hasReport && !hasReceipt && !materialPassMap.ContainsKey(materials[1])
                    && nonParticipatingInputs != null && legacyMap.TryGetValue(materials[1].shader, out var forwardBaseReport)
                    && ReferenceEquals(forwardBaseReport, report))
                {
                    var shader = materials[1].shader;
                    var uses = originals.SelectMany(pair => pair.Value.Select((material, slot) => new { renderer = pair.Key, slots = pair.Value, material, slot }))
                        .Where(use => use.material && use.material.shader == shader).ToArray();
                    bool exactTrailClosure = uses.Length != 0 && uses.All(use => use.slot == 1 && use.renderer is ParticleSystemRenderer owner
                        && use.slots.Length == 2 && !use.material.enableInstancing
                        && nonParticipatingInputs.OwnsBodyTrail(owner, use.slots[0], use.material));
                    if (exactTrailClosure)
                    {
                        if (!forwardBaseNativeTrailFamilies.ContainsKey(report) && !forwardBaseNativeTrailRejections.Contains(report))
                        {
                            var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                            var bytes = member.Archive == OriginalArchiveRole.Consumer
                                ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                            try { forwardBaseNativeTrailFamilies.Add(report, PreviewMonoShaderContract.ReadNativeForwardBaseTrailMaterialGroupsFamily(bytes, report)); }
                            catch (NotSupportedException exception)
                            {
                                forwardBaseNativeTrailRejections.Add(report);
                                forwardBaseNativeTrailProfiles.Add(new JObject { ["shaderPathId"] = report.ShaderPathId,
                                    ["metadataRejected"] = exception.Message, ["scope"] = "Optional exact ForwardBase trail policy unsupported; source and existing guards retained." });
                            }
                        }
                        if (forwardBaseNativeTrailFamilies.TryGetValue(report, out var family))
                        {
                            var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                            Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                            var selected = new Dictionary<Material, PreviewMaterialPassSet>();
                            foreach (var material in uses.Select(use => use.material).Distinct())
                            {
                                PreviewMaterialColorCopy colorCopy = null;
                                if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                                if (!materialOwners.TryGetValue(colorCopy?.Original ?? material, out var owner) || owner.File != report.SerializedFile)
                                    throw new System.IO.InvalidDataException("ForwardBase native trails require their exact local stored Material owner.");
                                var passes = colorCopy != null ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner);
                                selected.Add(material, loaded.AssociateSubshaderIdentity(passes, report).WithNativeForwardBaseTrailMaterialGroups(getOwner));
                            }
                            // Commit only after every source use and selected Material has
                            // its exact native owner, complete ABI and unchanged selectors.
                            familyMap.Add(shader, family);
                            legacyMap.Remove(shader);
                            foreach (var pair in selected)
                            {
                                materialPassMap.Add(pair.Key, pair.Value);
                                materialPassIdentities[pair.Value] = Tuple.Create(shader, report);
                                resolvedMaterialFamilies.Add(pair.Key, family);
                                forwardBaseNativeTrailProfiles.Add(new JObject { ["serializedFile"] = report.SerializedFile,
                                    ["shaderPathId"] = report.ShaderPathId, ["sourceMaterialId"] = pair.Key.GetInstanceID(),
                                    ["sourceRendererIds"] = new JArray(uses.Where(use => use.material == pair.Key).Select(use => use.renderer.GetInstanceID())),
                                    ["scope"] = "Exact source-proven unused body0 and native ForwardBase trail1. Complete authored group ABI, native property-block precedence and selector/owner lifetime retained; no private pass receipt or input values supplied." });
                            }
                            if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                            if (monoAttachment == null) monoAttachment = mono.Attach(camera);
                            dispatch["selectedRoute"] = "nativeForwardBaseAuthoredTrail";
                        }
                    }
                }
                if (!hasReport || !hasReceipt)
                {
                    if (!materialPassMap.ContainsKey(materials[1]))
                        dispatch["selectedRoute"] = hasReport ? "noNoneModeSchedulingReceipt" : "noExactShaderReport";
                    continue;
                }
                if (PreviewCameraCaptureArtifact.DeclaresCapture(report))
                {
                    if (!materialPassFamilies.TryGetValue(report, out var preparedCaptureFamily)
                        || !familyMap.TryGetValue(materials[1].shader, out var captureFamily)
                        || !ReferenceEquals(captureFamily, preparedCaptureFamily))
                        throw new System.IO.InvalidDataException("Native capture trails require their exact prepared camera-capture family; ordinary scheduling cannot replace capture.");
                    // Keep the capture map and effective selectors. The separate capture-trail
                    // service must qualify this renderer; an ordinary receipt supplies neither.
                    ResolveMaterialFamily(materials[1], captureFamily);
                    dispatch["selectedRoute"] = "nativeCaptureTrailFamily";
                    continue;
                }
                if (!materialPassMap.ContainsKey(materials[1]))
                {
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(materials[1], out colorCopy);
                    if (!materialOwners.TryGetValue(colorCopy?.Original ?? materials[1], out var materialOwner) || materialOwner.File != report.SerializedFile)
                        throw new NotSupportedException("Private scheduling requires an exact local stored trail Material owner; external/ambiguous owners remain unsupported.");
                    dispatch["storedOwnerPathId"] = materialOwner.PathId;
                    if (familyMap.TryGetValue(materials[1].shader, out var currentSpiFamily)
                        && currentSpiFamily.UsesCurrentSpiMonoDepthFeatureSelection)
                    {
                        dispatch["selectedRoute"] = "currentSpiMonoDepthTrail";
                        ResolveMaterialFamily(materials[1], currentSpiFamily);
                        materialPassMap[materials[1]] = loaded.NativeSchedulingTrail(materialPassMap[materials[1]], report,
                            materialOwner.PathId, colorCopy, currentSpiMonoDepth: true);
                    }
                    else if (materials[1].enableInstancing && report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null))
                    {
                        dispatch["selectedRoute"] = "original2021Trail";
                        if (!originalPlayerTrailFamilies.TryGetValue(report, out var family))
                        {
                            var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                            var bytes = member.Archive == OriginalArchiveRole.Consumer
                                ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                            family = PreviewMonoShaderContract.ReadOriginal2021NativeTrailFeatureFamily(bytes, report);
                            originalPlayerTrailFamilies.Add(report, family);
                        }
                        var original = colorCopy?.Original ?? materials[1];
                        Func<long, UnityEngine.Object> getOwner = pathId => pathId == materialOwner.PathId ? original : null;
                        var selected = colorCopy != null
                            ? family.ResolveOriginal2021Features(colorCopy, materialOwner.PathId, getOwner)
                            : family.ResolveOriginal2021Features(materials[1], materialOwner.PathId, getOwner);
                        materialPassMap.Add(materials[1], loaded.NativeSchedulingTrail(selected, report, materialOwner.PathId, colorCopy));
                    }
                    else
                    {
                        if (nativeBlockTrailMaterials.Contains(materials[1])
                            && PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report))
                        {
                            if (!nativeTrailGroupFamilies.ContainsKey(report) && !nativeTrailGroupRejections.Contains(report))
                            {
                                var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                                var bytes = member.Archive == OriginalArchiveRole.Consumer
                                    ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                                try { nativeTrailGroupFamilies.Add(report, PreviewMonoShaderContract.ReadNativeAuthoredMaterialGroupsFamily(bytes, report)); }
                                catch (Exception exception) when (exception is NotSupportedException || exception is System.IO.InvalidDataException)
                                {
                                    nativeTrailGroupRejections.Add(report);
                                    nativeTrailGroupProfiles.Add(new JObject { ["shaderPathId"] = report.ShaderPathId,
                                        ["metadataRejected"] = exception.Message,
                                        ["scope"] = "Optional complete native trail Material-group proof rejected; original trail and property-block guards retained." });
                                }
                            }
                            dispatch["authoredGroupMetadataRejected"] = nativeTrailGroupRejections.Contains(report);
                            if (nativeTrailGroupFamilies.TryGetValue(report, out var family))
                            {
                                var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                                Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                                var selected = colorCopy != null ? family.Resolve(colorCopy, getOwner) : family.Resolve(materials[1], getOwner);
                                var scheduled = loaded.NativeSchedulingTrail(selected, report, materialOwner.PathId, colorCopy,
                                    retainAuthoredMaterialGroups: true);
                                dispatch["authoredGroupCompositionAccepted"] = scheduled != null;
                                if (scheduled != null)
                                {
                                    dispatch["selectedRoute"] = "nativeAuthoredMaterialTrail";
                                    materialPassMap.Add(materials[1], scheduled);
                                    nativeTrailGroupProfiles.Add(new JObject { ["sourceMaterialId"] = materials[1].GetInstanceID(),
                                        ["storedOwnerPathId"] = materialOwner.PathId,
                                        ["scope"] = "Complete original authored native Material groups retained on exact receipt-qualified None-mode trail slot1. Unity retains source property-block precedence; source body, programs, streams and all other guards unchanged. Native group delivery unverified." });
                                }
                            }
                        }
                        if (!materialPassMap.ContainsKey(materials[1]))
                        {
                            dispatch["selectedRoute"] = "ordinaryNativeTrail";
                            materialPassMap.Add(materials[1], loaded.NativeSchedulingTrail(materials[1], PrepareControlledViewer(loaded, report), materialOwner.PathId, colorCopy));
                        }
                    }
                    materialPassIdentities[materialPassMap[materials[1]]] = Tuple.Create(materials[1].shader, report);
                    privateTrailMaterials.Add(materials[1]);
                }
                privateTrailShaders.Add(materials[1].shader);
            }
            diagnostics["nativeTrailAuthoredMaterialGroupProfiles"] = nativeTrailGroupProfiles;
            var trailPromotions = new JArray();
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var materials = originals[particle];
                var emitter = particle.GetComponent<ParticleSystem>();
                if (particle.renderMode != ParticleSystemRenderMode.None || !emitter || !emitter.trails.enabled
                    || materials.Length != 2 || materials.Any(material => !material || !material.shader)
                    || (!materials.Any(material => IsControlled(material.shader))
                        && nonParticipatingInputs?.OwnsBodyTrail(particle, materials[0], materials[1]) != true)
                    || privateTrailShaders.Contains(materials[1].shader)
                    || !legacyMap.TryGetValue(materials[1].shader, out var report)
                    || !report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing)) continue;
                var shader = materials[1].shader;
                // A source-deferred body also needs this exact controlled trail owner;
                // the separate legacy runtime would replace its slot before handoff.
                PromoteControlledViewer(shader, report);
                trailPromotions.Add(new JObject
                {
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                    ["renderer"] = PreviewDiagnostics.Path(particle.transform), ["materialSlot"] = 1,
                    ["scope"] = "Exact converted active trail viewer resolved before None-mode dormant body analysis; original full material array and native generated trail retained"
                });
            }
            diagnostics["nativeTrailViewerPromotions"] = trailPromotions;
            // Exact inverse mixed emitters retain their active native narrow trail. Its
            // dormant body is excluded on this emitter only, even when shared elsewhere.
            // Select from exact source services too: a shared legacy body can be promoted
            // later by another emitter. Requirement-free native body/trail pairs stay unchanged.
            var nativeLegacyTrailRenderers = renderers.OfType<ParticleSystemRenderer>().Where(renderer =>
            {
                var materials = originals[renderer]; var particle = renderer.GetComponent<ParticleSystem>();
                return particle && renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled
                    && materials.Length == 2 && materials.All(material => material && material.shader)
                    && (sourceNullBodyRenderers.Contains(renderer) || IsControlled(materials[0].shader) || nonParticipatingShaders.Contains(materials[0].shader)
                        || identities.TryGetValue(materials[0].shader, out var bodyReport)
                            && (bodyReport.RuntimeBufferPlans.Count != 0 || bodyReport.RuntimeRequirements.Any(requirement =>
                                requirement.Kind != "OriginalShaderDependencyClosure" && requirement.Kind != "UnadmittedOriginalShaderGraph")))
                    && !IsControlled(materials[1].shader)
                    && legacyMap.TryGetValue(materials[1].shader, out var report)
                    && !string.IsNullOrEmpty(report.SerializedFile) && report.VertexConversions.Count != 0
                    && report.StageConversions.Count == 0 && report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0;
            }).ToArray();
            var nativeLegacyTrailHandoff = nativeLegacyTrailRenderers.Length != 0
                ? PreviewNativeLegacyTrailHandoff.Create(root, legacyMap, nativeLegacyTrailRenderers) : null;
            diagnostics["nativeLegacyTrailHandoff"] = new JObject
            {
                ["rendererIds"] = new JArray(nativeLegacyTrailRenderers.Select(renderer => renderer.GetInstanceID())),
                ["scope"] = "Exact None-mode dormant body0 excluded per emitter; active service-free narrow trail1 retains original native route and guarded lifetime"
            };
            var dormantBodies = renderers.OfType<ParticleSystemRenderer>()
                .Where(renderer => !sourceNullBodyRenderers.Contains(renderer) && (nativeLegacyTrailRenderers.Contains(renderer)
                    || CanDeferParticleBody(renderer, originals[renderer], shader => IsControlled(shader) || privateTrailShaders.Contains(shader)))).ToArray();
            var drawableShaders = new HashSet<Shader>(renderers.SelectMany(renderer => sourceNullBodyRenderers.Contains(renderer) || dormantBodies.Contains(renderer)
                    ? originals[renderer].Skip(1) : originals[renderer])
                .Where(material => material && material.shader).Select(material => material.shader));
            // Defer only shaders used exclusively by None-mode body slots. A use on any other
            // renderer/slot retains its existing route and validation, even when currently inactive.
            var dormantOnlyShaders = new HashSet<Shader>(dormantBodies.Select(renderer => originals[renderer][0].shader)
                .Where(shader => !drawableShaders.Contains(shader)));
            runtimeMaterials = renderers.ToDictionary(renderer => renderer, renderer =>
                (sourceNullBodyRenderers.Contains(renderer) || nativeLegacyTrailRenderers.Contains(renderer)
                    || dormantBodies.Contains(renderer) && dormantOnlyShaders.Contains(originals[renderer][0].shader))
                    ? originals[renderer].Skip(1).ToArray() : originals[renderer]);
            foreach (var shader in dormantOnlyShaders)
            {
                legacyMap.Remove(shader); monoMap.Remove(shader); familyMap.Remove(shader);
            }
            diagnostics["dormantParticleBodySlots"] = new JArray(dormantBodies
                .Where(renderer => dormantOnlyShaders.Contains(originals[renderer][0].shader)).Select(renderer => new JObject
                {
                    ["renderer"] = PreviewDiagnostics.Path(renderer.transform), ["materialSlot"] = 0,
                    ["materialInstanceId"] = originals[renderer][0].GetInstanceID(),
                    ["nativeShaderInstanceId"] = originals[renderer][0].shader.GetInstanceID(),
                    ["scope"] = "Original None-mode body Material retained without runtime promotion; controlled enabled trail owns emitter lifetime; complete converted metadata retained"
                }));
            // The legacy service's report-wide depth guard remains authoritative unless
            // exact live selectors prove every use of this Shader has no depth input.
            var depthFreePromotions = new JArray();
            var depthFreeMaterials = new HashSet<Material>();
            diagnostics["depthFreeAssociatedCameraPromotions"] = depthFreePromotions;
            foreach (var shader in legacyMap.Keys.ToArray())
            {
                var report = legacyMap[shader];
                if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture")) continue;
                var materials = runtimeMaterials.Values.SelectMany(slots => slots)
                    .Where(material => material && material.shader == shader).Distinct().ToArray();
                // Legacy registration includes disabled/inactive MeshRenderers and all their slots.
                // Native particle handoffs can exclude whole emitters, so they cannot trigger this promotion.
                if (!renderers.OfType<MeshRenderer>().Any(renderer => runtimeMaterials[renderer]
                    .Any(material => material && material.shader == shader
                        && material.renderQueue <= UnityEngine.Rendering.RenderQueueRange.opaque.upperBound))) continue;
                var bytes = loaded.IsDependencyGraph
                    ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                    : loaded.Conversion.BundleBytes;
                if (!PreviewMonoShaderContract.TryReadAssociatedCameraMaterialFeatureFamily(bytes, report, out var family)) continue;
                foreach (var material in materials)
                {
                    ResolveMaterialFamily(material, family);
                    materialPassMap[material].RequireDepthFreeAssociatedCameraSelection();
                    depthFreeMaterials.Add(material);
                    depthFreePromotions.Add(new JObject
                    {
                        ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                        ["materialInstanceId"] = material.GetInstanceID(), ["renderQueue"] = material.renderQueue,
                        ["cameraPassIndices"] = new JArray(materialPassMap[material].CameraPassIndices),
                        ["selectedCameraDepthInput"] = false,
                        ["scope"] = "Exact associated camera family and live effective selectors prove no consumed depth. Source queue unchanged; original owner/selector/slot and input guards remain required through submission."
                    });
                }
                if (mono == null) mono = new PreviewMonoShaderRuntime(enableDiagnosticNativeInputs: true, nativeResources: nativeResources);
                if (monoAttachment == null) monoAttachment = mono.Attach(camera);
                familyMap.Add(shader, family);
                legacyMap.Remove(shader);
            }
            var nativeTrailFeatures = new Dictionary<ShaderConversionReport, PreviewNativeTrailMaterialFeatureFamily>();
            var nativeTrailFeatureMaterials = new HashSet<Material>(graphTrailAuthoredMaterials);
            var rejectedNativeTrailFeatures = new HashSet<ShaderConversionReport>();
            var nativeTrailFeatureProfiles = new JArray();
            foreach (var renderer in renderers.OfType<TrailRenderer>())
            {
                var slots = originals[renderer];
                if (slots.Length != 1 || !slots[0] || !slots[0].shader || materialPassMap.ContainsKey(slots[0])
                    || !monoMap.TryGetValue(slots[0].shader, out var shaderDefault)) continue;
                var source = slots[0]; var report = shaderDefault.Report;
                if (rejectedNativeTrailFeatures.Contains(report)) continue;
                if (!nativeTrailFeatures.TryGetValue(report, out var trailFamily))
                {
                    var bytes = loaded.IsDependencyGraph
                        ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                            ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                        : loaded.Conversion.BundleBytes;
                    if (!PreviewMonoShaderContract.TryReadNativeTrailMaterialFeatureFamily(bytes, report, out trailFamily))
                    { rejectedNativeTrailFeatures.Add(report); continue; }
                    nativeTrailFeatures.Add(report, trailFamily);
                }
                PreviewMaterialColorCopy colorCopy = null;
                if (materialColorCopies != null) materialColorCopies.TryGetValue(source, out colorCopy);
                var original = colorCopy?.Original ?? source;
                if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile
                    || original.shader != source.shader)
                    throw new System.IO.InvalidDataException("Native TrailRenderer feature selection has no exact source-prefab Material owner.");
                Func<long, UnityEngine.Object> getOwner = pathId => pathId == owner.PathId ? original : null;
                var selected = loaded.AssociateSubshaderIdentity(trailFamily.Resolve(source, owner.PathId, getOwner, colorCopy), report);
                materialPassMap.Add(source, selected);
                nativeTrailFeatureMaterials.Add(source);
                materialPassIdentities[selected] = Tuple.Create(source.shader, report);
                nativeTrailFeatureProfiles.Add(new JObject { ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                    ["sourceMaterialId"] = source.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                    ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                    ["scope"] = "Exact one-camera Material feature selection on original native TrailRenderer history. Unrelated source consumers retain their default route; numeric generated inputs remain unverified." });
            }
            diagnostics["nativeTrailMaterialFeatureProfiles"] = nativeTrailFeatureProfiles;
            var inheritedLineFamilies = new Dictionary<ShaderConversionReport, PreviewNativeLineInheritedMaterialFeatureFamily>();
            var inheritedLineMaterials = new HashSet<Material>();
            var rejectedInheritedLineFamilies = new HashSet<ShaderConversionReport>();
            var inheritedLineProfiles = new JArray();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
                foreach (var renderer in renderers.OfType<LineRenderer>())
                {
                    var slots = originals[renderer];
                    if (slots.Length != 1 || !slots[0] || !slots[0].shader || materialPassMap.ContainsKey(slots[0])
                        || !monoMap.TryGetValue(slots[0].shader, out var shaderDefault)
                        || !PreviewNativeVertexInputInheritance.IsRequired(renderer, shaderDefault)) continue;
                    var source = slots[0]; var report = shaderDefault.Report;
                    // Material pass sets are shared. Other renderer kinds retain their
                    // existing source route, even if their current source is inactive.
                    if (originals.Any(pair => !(pair.Key is LineRenderer) && pair.Value.Contains(source))) continue;
                    if (rejectedInheritedLineFamilies.Contains(report)) continue;
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                    if (!inheritedLineFamilies.TryGetValue(report, out var lineFamily))
                    {
                        var bytes = member.Archive == OriginalArchiveRole.Consumer
                            ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                        if (!PreviewMonoShaderContract.TryReadNativeLineInheritedMaterialFeatureFamily(bytes, report, out lineFamily))
                        { rejectedInheritedLineFamilies.Add(report); continue; }
                        inheritedLineFamilies.Add(report, lineFamily);
                    }
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(source, out colorCopy);
                    var original = colorCopy?.Original ?? source;
                    if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile
                        || original.shader != source.shader)
                        throw new System.IO.InvalidDataException("Inherited native LineRenderer selection has no exact source-prefab Material owner.");
                    Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                    var selected = loaded.AssociateSubshaderIdentity(lineFamily.Resolve(source, owner.PathId, getOwner, colorCopy), report);
                    materialPassMap.Add(source, selected); inheritedLineMaterials.Add(source);
                    materialPassIdentities[selected] = Tuple.Create(source.shader, report);
                    inheritedLineProfiles.Add(new JObject { ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                        ["sourceMaterialId"] = source.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                        ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                        ["featureDomain"] = new JArray(lineFamily.FeatureKeywords),
                        ["scope"] = "Exact effective native Material/global feature state and original one-slot LineRenderer owner; selected input ABI retained. Other cohorts and all source side passes remain unchanged and unsupported services still reject." });
                }
            diagnostics["inheritedNativeLineMaterialFeatureProfiles"] = inheritedLineProfiles;
            var nativeGroupPromotions = new JArray();
            foreach (var shader in monoMap.Keys.ToArray())
            {
                var contract = monoMap[shader];
                if (nativeTrailFeatureMaterials.Any(material => material.shader == shader)) continue;
                var materials = runtimeMaterials.Values.SelectMany(values => values)
                    .Where(material => material && material.shader == shader && !materialPassMap.ContainsKey(material)).Distinct().ToArray();
                if (!materials.Any(contract.NeedsNativeMaterialGlobals)) continue;
                var report = contract.Report;
                var bytes = loaded.IsDependencyGraph
                    ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                    : loaded.Conversion.BundleBytes;
                bool graphOwners = loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer && materials.Any(material =>
                {
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                    return materialOwners.TryGetValue(colorCopy?.Original ?? material, out var owner) && owner.File != report.SerializedFile;
                });
                var family = graphOwners
                    ? PreviewMonoShaderContract.ReadGraphNativeMaterialGlobalsFamily(loaded.GraphConversion, report)
                    : PreviewMonoShaderContract.ReadNativeMaterialGlobalsFamily(bytes, report);
                familyMap.Add(shader, family); monoMap.Remove(shader);
                nativeGroupPromotions.Add(new JObject
                {
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                    ["sourceMaterialIds"] = new JArray(materials.Select(material => material.GetInstanceID())),
                    ["scope"] = "Exact typed native material group retained on its owned copy; live unexposed fields are not replaced with current globals or guessed values"
                });
            }
            diagnostics["retainedNativeMaterialGroupPromotions"] = nativeGroupPromotions;
            var particleRoleSources = new Dictionary<ParticleSystemRenderer, PreviewNativeParticleRoleReceipt[]>();
            void RequireParticleRoleMaterial(ParticleSystemRenderer renderer, PreviewNativeParticleRoleReceipt receipt)
            {
                var material = originals[renderer][receipt.Request.Slot];
                PreviewMaterialColorCopy colorCopy = null; materialColorCopies?.TryGetValue(material, out colorCopy);
                var original = colorCopy?.Original ?? material;
                if (!material || !identities.TryGetValue(material.shader, out var report)
                    || report.SerializedFile != receipt.Request.Report.SerializedFile || report.ShaderPathId != receipt.Request.Report.ShaderPathId
                    || !materialOwners.TryGetValue(original, out var stored) || stored.File != receipt.Request.MaterialFile || stored.PathId != receipt.Request.MaterialPathId
                    || loaded.ParticleRoleObject(stored.File, stored.PathId) != original)
                    throw new System.IO.InvalidDataException("Private particle role lost its exact original Material/Shader graph getter.");
            }
            var particleRoleReceipts = loaded.ParticleRoles.ToArray();
            if (particleRoleReceipts.Length != 0)
            {
                if (sourceRendererOrigins == null) throw new InvalidOperationException("Private particle roles require exact original source-to-clone renderer origins.");
                foreach (var renderer in renderers.OfType<ParticleSystemRenderer>())
                {
                    if (!sourceRendererOrigins.TryGetValue(renderer, out var sourceRenderer)) continue;
                    var selected = particleRoleReceipts.Where(receipt => loaded.ParticleRoleObject(receipt.Request.RendererFile, receipt.Request.RendererPathId) == sourceRenderer).ToArray();
                    if (selected.Length == 0) continue;
                    if (selected.Length != 2 || !selected.Select(receipt => receipt.Request.Slot).OrderBy(slot => slot).SequenceEqual(new[] { 0, 1 }))
                        throw new System.IO.InvalidDataException("A private particle owner requires both exact serialized role receipts.");
                    if (originals[renderer].Length != 2) throw new NotSupportedException("A private particle role owner changed its original two-slot array.");
                    foreach (var receipt in selected) RequireParticleRoleMaterial(renderer, receipt);
                    particleRoleSources.Add(renderer, selected);
                }
                // Establish ordinary shared-consumer families before scheduling snapshots
                // replace their selections. Per-renderer roles retain the separate source pass sets.
                var roleShaders = particleRoleSources.SelectMany(pair => pair.Value.Select(receipt => originals[pair.Key][receipt.Request.Slot].shader)).Distinct().ToArray();
                foreach (var shader in roleShaders)
                    if (legacyMap.TryGetValue(shader, out var report)) PromoteControlledViewer(shader, report);
            }
            foreach (var material in runtimeMaterials.Values.SelectMany(materials => materials).Where(material => material && material.shader).Distinct())
                if (familyMap.TryGetValue(material.shader, out var family)) ResolveMaterialFamily(material, family);
            var privateBillboardBodyTrailShaders = new HashSet<Shader>();
            var privateBillboardBodyTrailMaterials = new HashSet<Material>();
            var billboardBodyTrailFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var billboardCompanionFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var billboardSourcePassSets = new Dictionary<Material, PreviewMaterialPassSet>();
            // Keep qualified scheduling selections separate until ordinary routing is complete.
            var pendingBillboardSelections = new Dictionary<Material, PreviewMaterialPassSet>();
            var pendingBillboardFamilies = new Dictionary<Material, PreviewMaterialPassFamily>();
            var billboardPriorSelections = new Dictionary<Material, Tuple<PreviewMaterialPassSet, Tuple<Shader, ShaderConversionReport>, PreviewMaterialPassFamily>>();
            var billboardCompanionRejections = new Dictionary<ShaderConversionReport, string>();
            var billboardCameraCompanions = new Dictionary<Material, PreviewMaterialPassSet>();
            var billboardCameraCompanionRejections = new Dictionary<Material, string>();
            bool HasBillboardCompanion(Material material, ShaderConversionReport report)
            {
                if (billboardCameraCompanions.ContainsKey(material)) return true;
                try
                {
                    var companion = materialPassMap.TryGetValue(material, out var selected)
                        ? PreviewMonoShaderContract.CreateBillboardBodyTrailCameraCompanion(selected)
                        : PreviewMonoShaderContract.CreateBillboardBodyTrailCameraCompanion(material,
                            monoMap.TryGetValue(material.shader, out var current) ? current
                                : AssociateControlledViewer(material.shader, PrepareControlledViewer(loaded, report)));
                    billboardCameraCompanions.Add(material, companion);
                    return true;
                }
                catch (NotSupportedException failure) { billboardCameraCompanionRejections[material] = failure.Message; }
                if (billboardCompanionFamilies.ContainsKey(report)) return true;
                if (billboardCompanionRejections.ContainsKey(report)) return false;
                var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                var bytes = member.Archive == OriginalArchiveRole.Consumer
                    ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                try
                {
                    billboardCompanionFamilies.Add(report,
                        PreviewMonoShaderContract.ReadBillboardParticleBodyTrailCompanionFeatureFamily(bytes, report));
                    return true;
                }
                catch (NotSupportedException failure)
                {
                    billboardCompanionRejections.Add(report, failure.Message);
                    return false;
                }
            }
            var billboardPairs = new List<Tuple<ParticleSystemRenderer, Material, Material, ShaderConversionReport, ShaderConversionReport>>();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
            {
                foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
                {
                    var materials = originals[particle];
                    var emitter = particle.GetComponent<ParticleSystem>();
                    if (particle.renderMode != ParticleSystemRenderMode.Billboard || !emitter || !emitter.trails.enabled
                        || materials.Length != 2 || materials.Any(material => !material || !material.shader)
                        || !identities.TryGetValue(materials[0].shader, out var bodyReport)
                        || !identities.TryGetValue(materials[1].shader, out var trailReport)) continue;
                    bool bodyPrivate = loaded.HasNativeBillboardBodyTrailScheduling(bodyReport);
                    bool trailPrivate = loaded.HasNativeBillboardBodyTrailScheduling(trailReport);
                    if (!bodyPrivate && !trailPrivate
                        || !bodyPrivate && !HasBillboardCompanion(materials[0], bodyReport)
                        || !trailPrivate && !HasBillboardCompanion(materials[1], trailReport)) continue;
                    billboardPairs.Add(Tuple.Create(particle, materials[0], materials[1], bodyReport, trailReport));
                }
            }
            var selectedBillboardPairs = billboardPairs.ToList();
            var deferredBillboardBodyDefaults = new Dictionary<Shader, PreviewMonoShaderContract>();
            var unsupportedBillboardBodyDefaults = new Dictionary<Shader, string>();
            bool IsSelectedBillboardSlot(Renderer renderer, int slot, Material material)
                => renderer is ParticleSystemRenderer particle && selectedBillboardPairs.Any(pair => pair.Item1 == particle
                    && (slot == 0 && pair.Item2 == material || slot == 1 && pair.Item3 == material));
            string RetainedDefaultBillboardBodyRouteRejection(Renderer renderer, int slot, Material material)
            {
                if (!(renderer is ParticleSystemRenderer particle)) return "Shared consumer is not a ParticleSystemRenderer.";
                if (slot != 0 || !material) return "Shared consumer is not an original non-null body0 slot.";
                if (!originals.TryGetValue(particle, out var slots) || slots.Length == 0 || slots[0] != material)
                    return "Shared consumer has no matching original body0 Material.";
                if (particle.renderMode != ParticleSystemRenderMode.Billboard) return "Shared consumer is not a Billboard body.";
                var emitter = particle.GetComponent<ParticleSystem>();
                if (!emitter || emitter.trails.enabled) return "Shared consumer is not a trails-disabled particle body.";
                if (!identities.TryGetValue(material.shader, out var report)) return "Shared consumer has no exact Shader report.";
                if (!monoMap.TryGetValue(material.shader, out var contract))
                {
                    if (!legacyMap.TryGetValue(material.shader, out var legacyReport) || !ReferenceEquals(legacyReport, report))
                        return "Shared consumer has neither a matching default nor a matching promotable legacy report.";
                    if (PreviewMonoShaderContract.HasNativeFloatGlobalReport(report) || PreviewMonoShaderContract.HasNativeGlobalArrayReport(report))
                        return "Shared consumer requires a Material family instead of the existing default camera-body route.";
                    if (unsupportedBillboardBodyDefaults.TryGetValue(material.shader, out var unsupported)) return unsupported;
                    if (!deferredBillboardBodyDefaults.TryGetValue(material.shader, out contract))
                    {
                        try
                        {
                            if (!contracts.TryGetValue(report, out contract))
                            {
                                var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                                var bytes = member.Archive == OriginalArchiveRole.Consumer
                                    ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                                contract = PreviewMonoShaderContract.Read(bytes, report);
                            }
                            deferredBillboardBodyDefaults.Add(material.shader, contract);
                        }
                        catch (NotSupportedException failure)
                        {
                            unsupported = "Shared consumer's existing default reader is unsupported: " + failure.Message;
                            unsupportedBillboardBodyDefaults.Add(material.shader, unsupported);
                            return unsupported;
                        }
                    }
                }
                if (!ReferenceEquals(contract.Report, report)) return "Shared consumer's default report identity differs.";
                return contract.HasNativeParticleCameraPassProfile ? null : "Shared consumer's default lacks the native camera-body metadata profile.";
            }
            JObject BillboardUseDiagnostic(Renderer renderer, int slot, Material material)
            {
                ShaderConversionReport report = null;
                PreviewMonoShaderContract contract = null;
                bool mappedDefault = material && material.shader && monoMap.TryGetValue(material.shader, out contract);
                bool stagedDefault = !mappedDefault && material && material.shader && deferredBillboardBodyDefaults.TryGetValue(material.shader, out contract);
                if (material && material.shader) identities.TryGetValue(material.shader, out report);
                var particle = renderer as ParticleSystemRenderer;
                var emitter = particle ? particle.GetComponent<ParticleSystem>() : null;
                return new JObject
                {
                    ["renderer"] = PreviewDiagnostics.Path(renderer.transform), ["rendererInstanceId"] = renderer.GetInstanceID(),
                    ["rendererType"] = renderer.GetType().Name, ["active"] = renderer.gameObject.activeInHierarchy,
                    ["materialSlot"] = slot, ["materialInstanceId"] = material ? (int?)material.GetInstanceID() : null,
                    ["nativeShaderInstanceId"] = material && material.shader ? (int?)material.shader.GetInstanceID() : null,
                    ["serializedFile"] = report?.SerializedFile, ["shaderPathId"] = report == null ? (long?)null : report.ShaderPathId,
                    ["renderMode"] = particle ? particle.renderMode.ToString() : null, ["hasParticleSystem"] = (bool)emitter,
                    ["trailsEnabled"] = emitter ? (bool?)emitter.trails.enabled : null,
                    ["originalSlotMatches"] = originals.TryGetValue(renderer, out var slots) && slot < slots.Length && slots[slot] == material,
                    ["monoMapDefault"] = mappedDefault, ["stagedLegacyDefault"] = stagedDefault,
                    ["legacyMapReportMatches"] = material && material.shader && legacyMap.TryGetValue(material.shader, out var legacyReport)
                        && ReferenceEquals(legacyReport, report),
                    ["defaultReportMatches"] = contract != null && ReferenceEquals(contract.Report, report),
                    ["nativeCameraPassProfile"] = contract == null ? (bool?)null : contract.HasNativeParticleCameraPassProfile,
                    ["defaultSerializedFile"] = contract?.Report.SerializedFile,
                    ["defaultShaderPathId"] = contract == null ? (long?)null : contract.Report.ShaderPathId
                };
            }
            var billboardPairInventory = new JArray();
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var materials = originals[particle]; var emitter = particle.GetComponent<ParticleSystem>();
                ShaderConversionReport bodyReport = null, trailReport = null;
                bool bodyIdentity = materials.Length > 0 && materials[0] && materials[0].shader && identities.TryGetValue(materials[0].shader, out bodyReport);
                bool trailIdentity = materials.Length > 1 && materials[1] && materials[1].shader && identities.TryGetValue(materials[1].shader, out trailReport);
                bool bodyReceipt = bodyIdentity && loaded.HasNativeBillboardBodyTrailScheduling(bodyReport);
                bool trailReceipt = trailIdentity && loaded.HasNativeBillboardBodyTrailScheduling(trailReport);
                bool bodyCompanion = bodyIdentity && (billboardCameraCompanions.ContainsKey(materials[0]) || billboardCompanionFamilies.ContainsKey(bodyReport));
                bool trailCompanion = trailIdentity && (billboardCameraCompanions.ContainsKey(materials[1]) || billboardCompanionFamilies.ContainsKey(trailReport));
                string rejection = !loaded.IsDependencyGraph || loaded.IsLegacyGraphConsumer ? "Loader does not own the typed dependency graph route."
                    : particle.renderMode != ParticleSystemRenderMode.Billboard ? "Renderer mode is not Billboard."
                    : !emitter || !emitter.trails.enabled ? "ParticleSystem is absent or trails are disabled."
                    : materials.Length != 2 || materials.Any(material => !material || !material.shader) ? "Two complete original Material slots are required."
                    : !bodyIdentity || !trailIdentity ? "An original slot has no exact Shader report."
                    : !bodyReceipt && !trailReceipt ? "No original slot has a Billboard scheduling receipt."
                    : !(bodyReceipt || bodyCompanion) || !(trailReceipt || trailCompanion)
                        ? "An original slot has neither its Billboard receipt nor a qualified ForwardBase companion profile." : null;
                billboardPairInventory.Add(new JObject
                {
                    ["renderer"] = PreviewDiagnostics.Path(particle.transform), ["rendererInstanceId"] = particle.GetInstanceID(),
                    ["acceptedByInventory"] = billboardPairs.Any(pair => pair.Item1 == particle), ["rejectionReason"] = rejection,
                    ["materialSlotCount"] = materials.Length, ["bodySchedulingReceipt"] = bodyReceipt, ["trailSchedulingReceipt"] = trailReceipt,
                    ["bodyForwardBaseCompanion"] = bodyCompanion, ["trailForwardBaseCompanion"] = trailCompanion,
                    ["slots"] = new JArray(materials.Select((material, slot) => BillboardUseDiagnostic(particle, slot, material)))
                });
            }
            var billboardSharedUseDecisions = new JArray();
            // Private scheduling changes only the owned Material copies. Original Material
            // consumers outside these exact pairs retain their previous/default contracts;
            // runtime closure is checked against the added private Shader identities.
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    var material = slots[slot];
                    if (!material || !selectedBillboardPairs.Any(pair => pair.Item2 == material || pair.Item3 == material)) continue;
                    bool selectedSlot = IsSelectedBillboardSlot(renderer, slot, material);
                    var decision = BillboardUseDiagnostic(renderer, slot, material);
                    decision["selectedPairSlot"] = selectedSlot;
                    decision["retainedOriginalUse"] = !selectedSlot;
                    billboardSharedUseDecisions.Add(decision);
                }
            }
            // The ordinary mixed-particle promotion runs later. Stage its exact default
            // reader above, then promote only shared body uses of the selected pairs.
            var retainedBillboardBodyPromotions = new JArray();
            var survivingBillboardMaterials = new HashSet<Material>(selectedBillboardPairs.SelectMany(pair => new[] { pair.Item2, pair.Item3 }));
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var materials = originals[particle];
                if (materials.Length == 0 || !materials[0] || !survivingBillboardMaterials.Contains(materials[0])
                    || IsSelectedBillboardSlot(particle, 0, materials[0]) || monoMap.ContainsKey(materials[0].shader)
                    || RetainedDefaultBillboardBodyRouteRejection(particle, 0, materials[0]) != null) continue;
                var shader = materials[0].shader; var report = identities[shader];
                if (!contracts.ContainsKey(report)) contracts.Add(report, deferredBillboardBodyDefaults[shader]);
                PromoteControlledViewer(shader, report);
                retainedBillboardBodyPromotions.Add(BillboardUseDiagnostic(particle, 0, materials[0]));
            }
            foreach (var pair in selectedBillboardPairs)
            {
                foreach (var slot in new[] { Tuple.Create(pair.Item2, pair.Item4), Tuple.Create(pair.Item3, pair.Item5) })
                {
                    var material = slot.Item1;
                    var report = slot.Item2;
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                    var original = colorCopy?.Original ?? material;
                    if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile)
                        throw new System.IO.InvalidDataException("Billboard body-and-trail scheduling requires an exact local stored Material owner for each active slot.");
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                    var bytes = member.Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                    bool privateScheduling = loaded.HasNativeBillboardBodyTrailScheduling(report);
                    if (!privateScheduling && billboardCameraCompanions.TryGetValue(material, out var companion))
                    {
                        pendingBillboardSelections[material] = companion;
                        privateBillboardBodyTrailShaders.Add(material.shader);
                        privateBillboardBodyTrailMaterials.Add(material);
                        continue;
                    }
                    var families = privateScheduling ? billboardBodyTrailFamilies : billboardCompanionFamilies;
                    if (!families.TryGetValue(report, out var family))
                    {
                        family = privateScheduling
                            ? PreviewMonoShaderContract.ReadBillboardParticleBodyTrailFeatureFamily(bytes, report)
                            : PreviewMonoShaderContract.ReadBillboardParticleBodyTrailCompanionFeatureFamily(bytes, report);
                        families.Add(report, family);
                    }
                    Func<long, UnityEngine.Object> getOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                    var selected = family.ResolveNativeBillboardBodyTrail(material, owner.PathId, getOwner, colorCopy);
                    // Shared source Materials may also serve a per-renderer role. Keep its
                    // original selector/owner proof before adding the older scheduling owner.
                    billboardSourcePassSets[material] = selected;
                    pendingBillboardSelections[material] = privateScheduling
                        ? loaded.NativeSchedulingBillboardBodyTrail(selected, report, owner.PathId, colorCopy) : selected;
                    pendingBillboardFamilies[material] = family;
                    privateBillboardBodyTrailShaders.Add(material.shader);
                    privateBillboardBodyTrailMaterials.Add(material);
                }
            }
            diagnostics["nativeBillboardBodyTrailScheduling"] = new JObject
            {
                ["candidateEmitterCount"] = billboardPairs.Count, ["selectedEmitterCount"] = selectedBillboardPairs.Count,
                ["isDependencyGraph"] = loaded.IsDependencyGraph, ["isLegacyGraphConsumer"] = loaded.IsLegacyGraphConsumer,
                ["pairInventory"] = billboardPairInventory, ["sharedUseDecisions"] = billboardSharedUseDecisions,
                ["retainedDefaultBodyPromotions"] = retainedBillboardBodyPromotions,
                ["selectedCameraCompanionMaterialIds"] = new JArray(billboardCameraCompanions.Keys.Select(material => material.GetInstanceID())),
                ["selectedCameraCompanionRejections"] = new JArray(billboardCameraCompanionRejections.Select(pair => new JObject
                { ["materialInstanceId"] = pair.Key.GetInstanceID(), ["reason"] = pair.Value })),
                ["forwardBaseCompanionRejections"] = new JArray(billboardCompanionRejections.Select(pair => new JObject
                { ["serializedFile"] = pair.Key.SerializedFile, ["shaderPathId"] = pair.Key.ShaderPathId, ["reason"] = pair.Value })),
                ["sourceMaterialIds"] = new JArray(selectedBillboardPairs.SelectMany(pair => new[] { pair.Item2, pair.Item3 }).Distinct().Select(material => material.GetInstanceID())),
                ["scope"] = "Exact enabled-trail Billboard body0/trail1 Material pairs with source-selected SPI cohorts, per-slot bindings and one owner handoff; all other source Material uses keep their existing route."
            };
            var nativeParticleRoles = new Dictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>();
            var particleRoleDiagnostics = new JArray();
            if (particleRoleSources.Count != 0)
            {
                using (var roleInputs = new PreviewNativeVertexInputInheritance())
                foreach (var roleSource in particleRoleSources)
                {
                    var renderer = roleSource.Key; var selected = roleSource.Value;
                    var sourceRenderer = sourceRendererOrigins[renderer];
                    var slots = originals[renderer];
                    if (slots.Length != 2) throw new NotSupportedException("A private particle role owner changed its original two-slot array.");
                    var passesBySlot = new Dictionary<int, PreviewMaterialPassSet>();
                    foreach (var receipt in selected)
                    {
                        int slot = receipt.Request.Slot; var material = slots[slot];
                        RequireParticleRoleMaterial(renderer, receipt);
                        var report = identities[material.shader];
                        var derived = loaded.ParticleRoleObject(report.SerializedFile, receipt.DerivedShaderPathId) as Shader;
                        if (!derived || derived.name != receipt.NativeShaderName) throw new System.IO.InvalidDataException("Private particle role Shader getter differs from its receipt.");
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        var bytes = member.Archive == OriginalArchiveRole.Consumer ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                        Func<long, UnityEngine.Object> getRoleOwner = pathId => loaded.GetGraphObject(member.MemberId, pathId);
                        PreviewMaterialColorCopy roleColorCopy = null;
                        if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out roleColorCopy);
                        PreviewMaterialPassSet passes;
                        if (billboardSourcePassSets.TryGetValue(material, out var sourcePasses))
                            passes = roleInputs.Apply(bytes, sourcePasses).WithNativeParticleRole(receipt, derived, renderer, bytes, getRoleOwner, roleColorCopy);
                        else if (pendingBillboardSelections.TryGetValue(material, out var pendingPasses))
                            passes = roleInputs.Apply(bytes, pendingPasses).WithNativeParticleRole(receipt, derived, renderer, bytes, getRoleOwner, roleColorCopy);
                        else if (materialPassMap.TryGetValue(material, out var selectedPasses))
                            passes = roleInputs.Apply(bytes, selectedPasses).WithNativeParticleRole(receipt, derived, renderer, bytes, getRoleOwner, roleColorCopy);
                        else if (monoMap.TryGetValue(material.shader, out var shaderDefault))
                            passes = PreviewMaterialPassSet.ForNativeParticleRole(material, roleInputs.Apply(bytes, shaderDefault), receipt, derived, renderer, bytes, getRoleOwner, roleColorCopy);
                        else throw new NotSupportedException("Private particle role has no complete existing camera/input contract.");
                        passesBySlot.Add(slot, passes);
                        particleRoleDiagnostics.Add(new JObject { ["renderer"] = PreviewDiagnostics.Path(renderer.transform), ["materialSlot"] = slot,
                            ["sourceRendererId"] = sourceRenderer.GetInstanceID(), ["serializedRenderer"] = receipt.Request.RendererFile + ":" + receipt.Request.RendererPathId,
                            ["privateShaderId"] = derived.GetInstanceID(), ["receipt"] = new JObject
                            { ["shaderFile"] = report.SerializedFile, ["sourceShaderPathId"] = report.ShaderPathId, ["derivedShaderPathId"] = receipt.DerivedShaderPathId,
                                ["nativeShaderName"] = receipt.NativeShaderName, ["sourceShaderSha256"] = receipt.SourceShaderSha256,
                                ["derivedShaderSha256"] = receipt.DerivedShaderSha256,
                                ["cameraDepthMaterialPropertySha256"] = receipt.CameraDepthMaterialPropertySha256,
                                ["passTags"] = new JArray(receipt.Tags), ["sourceLightModes"] = new JArray(receipt.SourceLightModes) },
                            ["nativeGeometryQualified"] = false, ["scope"] = "Native engine body/trail role selection via private pass tags; independent per-pass override Material and current capture binding. Original streams/modules/GPU flags and shared source users retained." });
                    }
                    nativeParticleRoles.Add(renderer, passesBySlot);
                }
            }
            diagnostics["nativeParticleRoleScheduling"] = particleRoleDiagnostics;
            // Match the prior post-role view for stencil discovery without installing
            // scheduling families into the ordinary Material maps. A shared Material keeps
            // its pending selection while any older pair still owns it.
            var survivingBillboardMaterialsForStencil = new HashSet<Material>(selectedBillboardPairs
                .Where(pair => !nativeParticleRoles.ContainsKey(pair.Item1)).SelectMany(pair => new[] { pair.Item2, pair.Item3 }));
            bool TryPostRoleMaterialPassSet(Material material, out PreviewMaterialPassSet passes)
                => survivingBillboardMaterialsForStencil.Contains(material)
                    ? pendingBillboardSelections.TryGetValue(material, out passes)
                    : materialPassMap.TryGetValue(material, out passes);
            var promoted = new JArray();
            foreach (var shader in legacyMap.Keys.ToArray())
            {
                var report = legacyMap[shader];
                if (shader.subshaderCount == 1 && shader.GetPassCountInSubshader(0) == 1) continue;
                if (!report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing)) continue;
                // The legacy RendererList route requires one native pass. Use the metadata-checked
                // primary viewer for authored shadow passes or appended fallbacks; neither is scheduled.
                PromoteControlledViewer(shader, report);
                promoted.Add(new JObject
                {
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                    ["nativeSubshaderPassCounts"] = new JArray(Enumerable.Range(0, shader.subshaderCount).Select(shader.GetPassCountInSubshader)),
                    ["nativeActivePassCount"] = shader.passCount,
                    ["scope"] = "Exact converted primary viewer only; other authored and fallback passes retained without scheduling"
                });
            }
            diagnostics["controlledViewerRoutePromotions"] = promoted;
            byte[] StencilArtifactFor(ShaderConversionReport report) => loaded.IsDependencyGraph
                ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                    ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                : loaded.Conversion.BundleBytes;
            PreviewStencilClosure stencilClosure = null;
            var stencilCandidate = legacyMap.Count != 0 && (monoMap.Count != 0 || materialPassMap.Count != 0 || survivingBillboardMaterialsForStencil.Count != 0)
                ? PreviewStencilClosure.TryCreate(root, camera, renderers, originals, identities, StencilArtifactFor,
                material => TryPostRoleMaterialPassSet(material, out _) || monoMap.ContainsKey(material.shader),
                material => TryPostRoleMaterialPassSet(material, out var selected) ? selected.CameraPassIndices.SequenceEqual(new[] { 0 })
                    : monoMap.TryGetValue(material.shader, out var current) ? current.PassIndex == 0 : legacyMap.ContainsKey(material.shader),
                legacyMap.ContainsKey, diagnostics) : null;
            if (stencilCandidate != null)
            {
                var preparedStencilWriters = new Dictionary<Shader, PreviewMonoShaderContract>();
                try
                {
                    foreach (var shader in stencilCandidate.Writers)
                    {
                        var report = identities[shader];
                        var contract = contracts.TryGetValue(report, out var existing) ? existing : PreviewMonoShaderContract.Read(StencilArtifactFor(report), report);
                        string reason = null;
                        if (mono == null || !mono.CanSupport(contract, out reason))
                            throw new NotSupportedException("Stencil writer inputs have no existing controlled service: " + (mono == null ? "runtime unavailable" : reason));
                        foreach (var pair in originals.Where(pair => pair.Value.Any(material => material && material.shader == shader)))
                        {
                            if (pair.Value.Length != 1 || !pair.Value[0] || pair.Value[0].enableInstancing)
                                throw new NotSupportedException("Stencil writer promotion requires a complete sole non-instanced Material slot.");
                            if (pair.Key is ParticleSystemRenderer particle)
                            {
                                var emitter = particle.GetComponent<ParticleSystem>();
                                if (!contract.HasNativeParticleCameraPassProfile || !emitter || emitter.trails.enabled
                                    || particle.renderMode != ParticleSystemRenderMode.Billboard)
                                    throw new NotSupportedException("Stencil writer particle requires the existing complete Billboard/no-trails camera contract.");
                            }
                            else if (pair.Key is MeshRenderer meshRenderer)
                            {
                                var filter = meshRenderer.GetComponent<MeshFilter>();
                                if (!filter || !filter.sharedMesh || filter.sharedMesh.subMeshCount != 1)
                                    throw new NotSupportedException("Stencil writer mesh requires its complete original one-slot/submesh input owner.");
                            }
                            else throw new NotSupportedException("Stencil writer renderer inputs have no existing complete controlled route.");
                        }
                        preparedStencilWriters.Add(shader, AssociateControlledViewer(shader, contract));
                    }
                    foreach (var pair in preparedStencilWriters) { monoMap.Add(pair.Key, pair.Value); legacyMap.Remove(pair.Key); }
                    stencilClosure = stencilCandidate;
                }
                catch (NotSupportedException reason)
                {
                    stencilCandidate.Dispose(); diagnostics["nativeStencilClosure"]["decline"] = reason.Message;
                }
            }
            // A promotion changes every use of its Shader. Revisit particle and static/skinned
            // arrays until no legacy report is removed, independent of renderer traversal order.
            // Each promotion retains its existing source and input-owner qualification.
            int remainingLegacyShaders;
            do
            {
                remainingLegacyShaders = legacyMap.Count;
                // Particle body/trail materials share one native emitter. Give their converted viewer
                // passes one owner; a mesh partition cannot preserve Unity's generated particle geometry.
                foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
                {
                    var materials = runtimeMaterials[particle];
                    var shaders = materials.Where(m => m && m.shader).Select(m => m.shader).Distinct().ToArray();
                    if (!shaders.Any(IsControlled)) continue;
                    foreach (var shader in shaders.Where(legacyMap.ContainsKey).ToArray())
                    {
                        var report = legacyMap[shader];
                        if (!string.IsNullOrEmpty(report.SerializedFile) && report.VertexConversions.Count != 0
                            && report.StageConversions.Count == 0 && report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0)
                            throw new NotSupportedException("Mixed native particle body/trail registration requires a guarded route for the valid preexisting-SPI Shader report at '"
                                + report.SerializedFile + "':" + report.ShaderPathId + ". This report has no controlled MONO/SPI layout. Renderer '"
                                + PreviewDiagnostics.Path(particle.transform) + "'.");
                        PromoteControlledViewer(shader, report);
                    }
                }
                foreach (var renderer in renderers)
                {
                    if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
                    var shaders = runtimeMaterials[renderer].Where(material => material && material.shader).Select(material => material.shader).ToArray();
                    if (!shaders.Any(legacyMap.ContainsKey) || !shaders.Any(IsControlled)) continue;
                    var companions = shaders.Where(legacyMap.ContainsKey).Distinct().ToArray();
                    // One native geometry owner retains the complete material array and original
                    // slot/submesh indices; each companion uses its exact converted contract.
                    foreach (var shader in companions.Where(shader => legacyMap[shader].StageConversions
                        .Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing)))
                    {
                        var report = legacyMap[shader];
                        PromoteControlledViewer(shader, report);
                        promoted.Add(new JObject
                        {
                            ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                            ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                            ["scope"] = "Exact converted viewer co-promotion; complete native geometry, source slots and submesh associations retained under one owner"
                        });
                    }
                }
            }
            while (legacyMap.Count < remainingLegacyShaders);
            // Snapshot the completed ordinary view, then install the exact prepared
            // scheduling selections. No ordinary and Billboard family are equated.
            foreach (var pair in pendingBillboardSelections)
            {
                var material = pair.Key; var selected = pair.Value;
                var report = identities[material.shader];
                if (!billboardPriorSelections.ContainsKey(material))
                {
                    materialPassMap.TryGetValue(material, out var priorPasses);
                    resolvedMaterialFamilies.TryGetValue(material, out var priorFamily);
                    billboardPriorSelections.Add(material, Tuple.Create(priorPasses,
                        priorPasses == null ? null : materialPassIdentities[priorPasses], priorFamily));
                }
                if (materialPassMap.TryGetValue(material, out var previous))
                {
                    if (previous.Source != material)
                        throw new InvalidOperationException("A Billboard body/trail owner cannot replace a camera-pass set for another source Material.");
                    materialPassIdentities.Remove(previous);
                }
                materialPassMap[material] = selected;
                materialPassIdentities[selected] = Tuple.Create(material.shader, report);
                if (pendingBillboardFamilies.TryGetValue(material, out var family))
                    resolvedMaterialFamilies[material] = family;
            }
            var roleBillboardPairs = selectedBillboardPairs.Where(pair => nativeParticleRoles.ContainsKey(pair.Item1)).ToArray();
            if (roleBillboardPairs.Length != 0)
            {
                // Explicit renderer roles own both applied slots. Keep older scheduling
                // only for the remaining exact renderer uses of these shared Materials.
                selectedBillboardPairs.RemoveAll(pair => nativeParticleRoles.ContainsKey(pair.Item1));
                var remainingMaterials = new HashSet<Material>(selectedBillboardPairs.SelectMany(pair => new[] { pair.Item2, pair.Item3 }));
                foreach (var material in privateBillboardBodyTrailMaterials.Where(material => !remainingMaterials.Contains(material)))
                {
                    var prior = billboardPriorSelections[material];
                    materialPassIdentities.Remove(materialPassMap[material]);
                    if (prior.Item1 == null) materialPassMap.Remove(material);
                    else
                    {
                        materialPassMap[material] = prior.Item1;
                        materialPassIdentities[prior.Item1] = prior.Item2;
                    }
                    if (prior.Item3 == null) resolvedMaterialFamilies.Remove(material);
                    else resolvedMaterialFamilies[material] = prior.Item3;
                }
                privateBillboardBodyTrailMaterials.IntersectWith(remainingMaterials);
                privateBillboardBodyTrailShaders.Clear();
                privateBillboardBodyTrailShaders.UnionWith(privateBillboardBodyTrailMaterials.Select(material => material.shader));
                diagnostics["nativeBillboardBodyTrailScheduling"]["selectedEmitterCount"] = selectedBillboardPairs.Count;
                diagnostics["nativeBillboardBodyTrailScheduling"]["sourceMaterialIds"] = new JArray(remainingMaterials.Select(material => material.GetInstanceID()));
                diagnostics["nativeBillboardBodyTrailScheduling"]["perRendererRoleOwnerIds"] = new JArray(roleBillboardPairs.Select(pair => pair.Item1.GetInstanceID()));
            }
            // Validate final specialized selections after ordinary co-promotion and the
            // role handoff. Every native particle input/profile guard remains required.
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var materials = runtimeMaterials[particle];
                var shaders = materials.Where(m => m && m.shader).Select(m => m.shader).Distinct().ToArray();
                if (!shaders.Any(IsControlled)) continue;
                bool hasOtherParticleFamily = materials.Where(material => material && material.shader && familyMap.ContainsKey(material.shader))
                    .Any(material => !materialPassMap.TryGetValue(material, out var passes)
                        || !(passes.HasNativeStarNestParticleLayout || passes.HasNativeParticleCameraPassLayout
                            || passes.HasNativeBillboardBodyTrailProfile));
                if (hasOtherParticleFamily && !PreviewCherryParticleProbe.Enabled(diagnostics))
                    throw new NotSupportedException("Native particle camera passes require a complete native per-draw prefix and supported current-camera inputs.");
            }
            // One owner retains complete mixed material arrays. Exact service-free native
            // companions need no invented viewer contract, on static or skinned geometry.
            var nativeCompanionMap = new Dictionary<Shader, ShaderConversionReport>();
            var nativeStaticSlots = new JArray();
            bool hasNativeStaticCompanions = false;
            var nativeSkinnedSlots = new JArray();
            bool hasControlledSkinnedRenderers = false;
            foreach (var renderer in renderers)
            {
                var shaders = runtimeMaterials[renderer].Where(material => material && material.shader).Select(material => material.shader).ToArray();
                if (renderer is SkinnedMeshRenderer && shaders.Any(IsControlled))
                {
                    hasControlledSkinnedRenderers = true;
                    if (!shaders.Any(legacyMap.ContainsKey))
                    {
                        nativeSkinnedSlots.Add(new JObject
                        {
                            ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                            ["scope"] = "Original native skinned geometry; every serviced slot uses its exact converted viewer contract",
                            ["materialSlotCount"] = renderer.sharedMaterials.Length,
                            ["serviceFreeCompanionShaderPathIds"] = new JArray()
                        });
                        continue;
                    }
                }
                if (!shaders.Any(legacyMap.ContainsKey) || !shaders.Any(IsControlled)) continue;
                var companions = shaders.Where(legacyMap.ContainsKey).Distinct().ToArray();
                if ((!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) || companions.Any(shader =>
                    legacyMap[shader].VertexConversions.Count == 0 || legacyMap[shader].StageConversions.Count != 0
                    || legacyMap[shader].RuntimeRequirements.Count != 0 || legacyMap[shader].RuntimeBufferPlans.Count != 0))
                    throw new NotSupportedException("Renderer " + PreviewDiagnostics.Path(renderer.transform)
                        + " mixes two incompatible preview runtime routes. Its original material slots were preserved.");
                foreach (var shader in companions) nativeCompanionMap[shader] = legacyMap[shader];
                if (renderer is MeshRenderer)
                {
                    hasNativeStaticCompanions = true;
                    nativeStaticSlots.Add(new JObject
                    {
                        ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                        ["scope"] = "Original static mesh and complete material array; exact native companion slots and viewer bindings under one visibility owner",
                        ["materialSlotCount"] = renderer.sharedMaterials.Length,
                        ["serviceFreeCompanionShaderPathIds"] = new JArray(companions.Select(shader => legacyMap[shader].ShaderPathId))
                    });
                    continue;
                }
                nativeSkinnedSlots.Add(new JObject
                {
                    ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                    ["scope"] = "Original native skinned geometry and material slots; one controlled visibility owner",
                    ["materialSlotCount"] = renderer.sharedMaterials.Length,
                    ["serviceFreeCompanionShaderPathIds"] = new JArray(companions.Select(shader => legacyMap[shader].ShaderPathId))
                });
            }
            // These shaders require no legacy runtime services anywhere in the clone. Other
            // renderers using them keep their original stock route and material arrays.
            foreach (var shader in nativeCompanionMap.Keys) legacyMap.Remove(shader);
            diagnostics["controlledNativeSkinnedSlots"] = nativeSkinnedSlots;
            diagnostics["controlledNativeStaticCompanionSlots"] = nativeStaticSlots;
            var verifiedCompanions = new Dictionary<Shader, PreviewNativeStaticCompanionProfile>();
            // Retain capability only for actual static slots whose complete narrow
            // source and exact owning graph Shader can be proved independently.
            foreach (var shader in renderers.OfType<MeshRenderer>().SelectMany(renderer => originals[renderer])
                .Where(material => material && material.shader && material.enableInstancing && nativeCompanionMap.ContainsKey(material.shader))
                .Select(material => material.shader).Distinct())
                verifiedCompanions.Add(shader, loaded.NativeStaticCompanion(shader, nativeCompanionMap[shader]));

            var storedNativeFieldProfiles = new JArray();
            foreach (var material in materialPassMap.Keys.ToArray())
            {
                if (!resolvedMaterialFamilies.TryGetValue(material, out var family)) continue;
                PreviewMaterialColorCopy colorCopy = null;
                if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                var original = colorCopy?.Original ?? material;
                var report = identities[material.shader];
                if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile) continue;
                var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                    .Where(consumer => consumer.source == material).ToArray();
                if (consumers.Length == 0 || !consumers.All(consumer => consumer.renderer is MeshRenderer staticRenderer
                    && staticRenderer.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh
                    && runtimeMaterials[consumer.renderer].Length >= filter.sharedMesh.subMeshCount
                    && consumer.slot < filter.sharedMesh.subMeshCount
                    && runtimeMaterials[consumer.renderer].All(source => source && source.shader && IsControlled(source.shader)))) continue;
                Func<long, UnityEngine.Object> getOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter)
                    ? animatedGetter : pathId => pathId == owner.PathId ? original : null;
                if (!family.TryResolveNativeStoredMaterialFields(materialPassMap[material], owner.PathId, getOwner, out var retained, colorCopy)) continue;
                materialPassMap[material] = loaded.AssociateSubshaderIdentity(retained, report);
                materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                storedNativeFieldProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                    ["rendererIds"] = new JArray(consumers.Select(consumer => consumer.renderer.GetInstanceID()).Distinct()),
                    ["scope"] = "Exact saved unexposed field owner; complete typed native $Globals retained on original static DrawRenderer slots. No scalar/global substitution; current native material and property-block precedence preserved. Native group bytes/delivery remain unverified." });
            }
            diagnostics["storedNativeMaterialFieldProfiles"] = storedNativeFieldProfiles;

            var authoredGroupProfiles = new JArray();
            var authoredGroupFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var authoredGroupRejections = new HashSet<ShaderConversionReport>();
            var authoredGroupArtifacts = new Dictionary<byte[], PreviewMaterialArtifactSnapshot>();
            foreach (var material in runtimeMaterials.Values.SelectMany(materials => materials)
                .Where(source => source && source.shader && IsControlled(source.shader) && !source.enableInstancing).Distinct())
            {
                var report = identities[material.shader];
                if (!PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report) || authoredGroupRejections.Contains(report)) continue;
                var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                    .Where(consumer => consumer.source == material).ToArray();
                if (!consumers.Any(consumer => consumer.renderer.HasPropertyBlock())
                    || !consumers.All(consumer => consumer.renderer is MeshRenderer staticRenderer
                        && staticRenderer.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh
                        && runtimeMaterials[consumer.renderer].Length >= filter.sharedMesh.subMeshCount
                        && consumer.slot < filter.sharedMesh.subMeshCount
                        && runtimeMaterials[consumer.renderer].All(source => source && source.shader && IsControlled(source.shader)))) continue;
                PreviewMaterialColorCopy colorCopy = null;
                if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                var original = colorCopy?.Original ?? material;
                if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile) continue;
                if (!authoredGroupFamilies.TryGetValue(report, out var family))
                {
                    var bytes = loaded.IsDependencyGraph
                        ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                            ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                        : loaded.Conversion.BundleBytes;
                    try
                    {
                        if (!authoredGroupArtifacts.TryGetValue(bytes, out var snapshot))
                            authoredGroupArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                        family = snapshot.ReadNativeAuthoredMaterialFeatureFamily(report);
                        authoredGroupFamilies.Add(report, family);
                    }
                    catch (Exception exception) when (exception is NotSupportedException || exception is System.IO.InvalidDataException)
                    {
                        authoredGroupRejections.Add(report);
                        authoredGroupProfiles.Add(new JObject { ["shaderPathId"] = report.ShaderPathId,
                            ["metadataRejected"] = exception.Message, ["scope"] = "Optional native group profile rejected; existing viewer and input guards retained." });
                        continue;
                    }
                }
                Func<long, UnityEngine.Object> getOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter)
                    ? animatedGetter : pathId => pathId == owner.PathId ? original : null;
                var selected = colorCopy != null ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner);
                materialPassMap[material] = loaded.AssociateSubshaderIdentity(selected, report);
                materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                resolvedMaterialFamilies[material] = family;
                authoredGroupProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                    ["rendererIds"] = new JArray(consumers.Select(consumer => consumer.renderer.GetInstanceID()).Distinct()),
                    ["scope"] = "Complete original named Material groups retained on exact controlled static renderer/submesh slots; other inputs and overrides keep their guards. Native group words remain unverified." });
            }
            diagnostics["nativeAuthoredMaterialGroupProfiles"] = authoredGroupProfiles;

            var selectedCameraGroupProfiles = new JArray();
            var selectedCameraGroupDispatch = new JArray();
            var selectedCameraGroupFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var selectedCameraGroupRejections = new HashSet<ShaderConversionReport>();
            var selectedStaticMixedGroupFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var selectedStaticMixedGroupRejections = new HashSet<ShaderConversionReport>();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
            foreach (var material in runtimeMaterials.Values.SelectMany(materials => materials)
                .Where(source => source && source.shader && IsControlled(source.shader) && !source.enableInstancing
                    && (!materialPassMap.ContainsKey(source) || resolvedMaterialFamilies.TryGetValue(source, out var currentFamily)
                        && currentFamily.UsesAssociatedCameraFeatureSelection)).Distinct())
            {
                var report = identities[material.shader];
                monoMap.TryGetValue(material.shader, out var defaultContract);
                PreviewMaterialPassSet associatedSelection = null;
                if (defaultContract == null && materialPassMap.TryGetValue(material, out var currentSelection)
                    && resolvedMaterialFamilies.TryGetValue(material, out var currentFamily) && currentFamily.UsesAssociatedCameraFeatureSelection)
                    associatedSelection = currentSelection;
                if (defaultContract == null && associatedSelection == null
                    || !PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report)) continue;
                var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                    .Where(consumer => consumer.source == material).ToArray();
                var consumerDispatch = consumers.Select(consumer =>
                {
                    var staticRenderer = consumer.renderer as MeshRenderer;
                    var filter = staticRenderer ? staticRenderer.GetComponent<MeshFilter>() : null;
                    var staticMesh = filter ? filter.sharedMesh : null;
                    bool blockObserved = consumer.renderer.HasPropertyBlock();
                    bool exactStaticSlot = staticMesh && staticMesh.subMeshCount > 0
                        && runtimeMaterials[consumer.renderer].Length >= staticMesh.subMeshCount
                        && (consumer.slot < staticMesh.subMeshCount || !blockObserved)
                        && runtimeMaterials[consumer.renderer].All(source => source && source.shader && IsControlled(source.shader));
                    return new JObject { ["rendererId"] = consumer.renderer.GetInstanceID(), ["materialSlot"] = consumer.slot,
                        ["originalGeometrySubmesh"] = staticMesh && staticMesh.subMeshCount > 0 ? Math.Min(consumer.slot, staticMesh.subMeshCount - 1) : -1,
                        ["usesLastSubmeshOverlay"] = staticMesh && consumer.slot >= staticMesh.subMeshCount,
                        ["exactControlledStaticSlot"] = exactStaticSlot, ["hasPropertyBlockAtSelection"] = blockObserved,
                        ["needsNativeGroupForConsumedWholeBlock"] = exactStaticSlot
                            && (associatedSelection != null
                                ? associatedSelection.NeedsNativeRendererPropertyBlocks((MeshRenderer)consumer.renderer, consumer.slot)
                                : defaultContract.NeedsNativeRendererPropertyBlocks(material, (MeshRenderer)consumer.renderer, consumer.slot)) };
                }).ToArray();
                bool completeStaticConsumers = consumerDispatch.Length != 0
                    && consumerDispatch.All(consumer => consumer["exactControlledStaticSlot"].Value<bool>());
                bool consumedWholeBlock = consumerDispatch.Any(consumer => consumer["needsNativeGroupForConsumedWholeBlock"].Value<bool>());
                bool needsMixedGroup = defaultContract?.NeedsDiagnosticNativeMixedMaterialGroups(material) == true;
                var dispatch = new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["sourceInstancingEnabled"] = material.enableInstancing,
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                    ["defaultCameraPass"] = associatedSelection != null ? associatedSelection.CameraPassIndices.Single() : defaultContract.PassIndex,
                    ["consumers"] = new JArray(consumerDispatch),
                    ["completeStaticConsumerClosure"] = completeStaticConsumers, ["hasConsumedWholeBlockNeed"] = consumedWholeBlock,
                    ["needsDiagnosticNativeMixedGroups"] = needsMixedGroup,
                    ["selectedRoute"] = "priorDefault" };
                selectedCameraGroupDispatch.Add(dispatch);
                // Retain the complete native group for every static user of this exact Material
                // when its default route cannot resolve a consumed block or an unexposed mixed-group field.
                if (!completeStaticConsumers || !(consumedWholeBlock || needsMixedGroup)) continue;
                var candidateFamilies = needsMixedGroup ? selectedStaticMixedGroupFamilies : selectedCameraGroupFamilies;
                var candidateRejections = needsMixedGroup ? selectedStaticMixedGroupRejections : selectedCameraGroupRejections;
                if (candidateRejections.Contains(report)) continue;
                PreviewMaterialColorCopy colorCopy = null;
                if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                var original = colorCopy?.Original ?? material;
                if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile)
                { dispatch["exactLocalOwnerAvailable"] = false; continue; }
                dispatch["exactLocalOwnerAvailable"] = true; dispatch["storedOwnerPathId"] = owner.PathId;
                var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                Func<long, UnityEngine.Object> getOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter)
                    ? animatedGetter : pathId => loaded.GetGraphObject(member.MemberId, pathId);
                if (getOwner(owner.PathId) != original || getOwner(report.ShaderPathId) != material.shader)
                    throw new System.IO.InvalidDataException("Selected native renderer groups differ from their exact source Material/Shader graph owners.");
                if (!candidateFamilies.TryGetValue(report, out var family))
                {
                    var bytes = member.Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                    PreviewMaterialArtifactSnapshot snapshot = null;
                    if (!needsMixedGroup && !authoredGroupArtifacts.TryGetValue(bytes, out snapshot))
                        authoredGroupArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                    bool supported = needsMixedGroup
                        ? PreviewMonoShaderContract.TryReadDiagnosticNativeStaticMixedMaterialGroupsFamily(bytes, report, out family)
                        : snapshot.TryReadNativeRendererAuthoredMaterialGroupsFamily(report, out family);
                    if (!supported)
                    {
                        candidateRejections.Add(report); dispatch["metadataUnsupported"] = true;
                        selectedCameraGroupProfiles.Add(new JObject { ["shaderPathId"] = report.ShaderPathId,
                            ["metadataUnsupported"] = true, ["scope"] = "Selected camera native group profile unavailable; prior route and guards retained." });
                        continue;
                    }
                    candidateFamilies.Add(report, family);
                }
                var selected = colorCopy != null ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner);
                materialPassMap[material] = loaded.AssociateSubshaderIdentity(selected, report);
                materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                resolvedMaterialFamilies[material] = family;
                dispatch["selectedRoute"] = needsMixedGroup ? "diagnosticNativeStaticMixedMaterialGroups" : "selectedCameraNativeAuthoredMaterialGroup";
                selectedCameraGroupProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                    ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                    ["rendererIds"] = new JArray(consumers.Select(consumer => consumer.renderer.GetInstanceID()).Distinct()),
                    ["scope"] = "Default ordinary camera pass only, with complete typed native Material group and exact local graph owner. Full pass projection and deferred services preserved; native Material/global/renderer precedence and delivery remain unverified." });
            }
            diagnostics["selectedCameraNativeAuthoredMaterialGroupProfiles"] = selectedCameraGroupProfiles;
            diagnostics["selectedCameraNativeAuthoredMaterialGroupDispatch"] = selectedCameraGroupDispatch;

            var inheritedStaticInputs = new JArray();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer && sourceRendererOrigins != null)
            using (var inheritance = new PreviewNativeVertexInputInheritance())
            {
                PreviewShaderIdentity.StaticMeshInputSource[] normalSources = null;
                var normalMaterials = materialPassMap.Keys.Concat(runtimeMaterials.Values.SelectMany(materials => materials)
                    .Where(material => material && material.shader && monoMap.TryGetValue(material.shader, out var contract)
                        && contract.RequiresOriginalNormalChannel)).Distinct().ToArray();
                foreach (var material in normalMaterials)
                {
                    bool requiresNormal = materialPassMap.TryGetValue(material, out var current)
                        ? current.RequiresOriginalNormalChannel : monoMap[material.shader].RequiresOriginalNormalChannel;
                    if (!requiresNormal || material.enableInstancing) continue;
                    var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                        .Where(use => use.source == material).ToArray();
                    if (consumers.Length == 0 || !consumers.All(use => use.renderer is MeshRenderer staticRenderer
                        && sourceRendererOrigins.ContainsKey(staticRenderer) && staticRenderer.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh
                        && runtimeMaterials[staticRenderer].Length >= filter.sharedMesh.subMeshCount && use.slot < filter.sharedMesh.subMeshCount
                        && runtimeMaterials[staticRenderer].All(source => source && source.shader && IsControlled(source.shader)))
                        || !consumers.Any(use => use.renderer.GetComponent<MeshFilter>().sharedMesh.vertexCount > 0
                            && !use.renderer.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal))) continue;
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                    var original = colorCopy?.Original ?? material; var report = identities[material.shader];
                    if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile) continue;
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                    var bytes = member.Archive == OriginalArchiveRole.Consumer ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                    if (!authoredGroupArtifacts.TryGetValue(bytes, out var snapshot))
                        authoredGroupArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                    PreviewMaterialPassFamily nativeFamily;
                    if (current != null && current.CameraPassIndices.Count > 1)
                    {
                        try { nativeFamily = PreviewMonoShaderContract.ReadNativeAuthoredMultipassMaterialGroupsFamily(bytes, report); }
                        catch (NotSupportedException) { continue; }
                    }
                    else if (!snapshot.TryReadNativeRendererAuthoredMaterialGroupsFamily(report, out nativeFamily)) continue;
                    var priorNormalPasses = current != null ? current.CameraPassIndices : new[] { monoMap[material.shader].PassIndex };
                    if (!nativeFamily.CameraPassIndices.SequenceEqual(priorNormalPasses))
                        throw new System.IO.InvalidDataException("Static Normal inheritance changed the complete selected camera-pass set.");
                    if (normalSources == null) normalSources = PreviewShaderIdentity.ReadStaticNormalSources(loaded.GraphConversion, assetAddress);
                    bool retainsAnimatedOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter);
                    var ownsNormal = PreviewShaderIdentity.MapStaticNormalSources(sourcePrefab, root, sourceRendererOrigins, normalSources,
                        consumers.Select(use => (MeshRenderer)use.renderer).Distinct().ToArray(), material, owner, animatedMaterialSources,
                        retainsAnimatedOwner, loaded.GetGraphObject, out var validateSource);
                    Func<long, UnityEngine.Object> storedOwner = retainsAnimatedOwner
                        ? animatedGetter : pathId => loaded.GetGraphObject(member.MemberId, pathId);
                    Func<long, UnityEngine.Object> getOwner = pathId => { validateSource(); return storedOwner(pathId); };
                    if (!loaded.TryResolveNativeAuthoredEquivalentVariants(nativeFamily, material, report, owner.PathId, colorCopy, getOwner, out var selected))
                        selected = colorCopy != null ? nativeFamily.Resolve(colorCopy, getOwner) : nativeFamily.Resolve(material, getOwner);
                    selected = inheritance.ApplyStatic(bytes, selected, ownsNormal);
                    materialPassMap[material] = loaded.AssociateSubshaderIdentity(selected, report);
                    materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                    resolvedMaterialFamilies[material] = nativeFamily;
                    inheritedStaticInputs.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                        ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                        ["rendererIds"] = new JArray(consumers.Select(use => use.renderer.GetInstanceID()).Distinct()),
                        ["nativeMeshIds"] = new JArray(consumers.Select(use => use.renderer.GetComponent<MeshFilter>().sharedMesh.GetInstanceID()).Distinct()),
                        ["scope"] = "Exact serialized absent Normal and unchanged source/clone Mesh schema; existing complete native static DrawRenderer family and source/SPI input ABI. Native missing-input values/source-engine parity remain unverified; no input values or geometry supplied." });
                }
            }
            diagnostics["inheritedNativeStaticMeshInputs"] = inheritedStaticInputs;

            var inheritedStaticTangents = new JArray();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer && sourceRendererOrigins != null)
            using (var inheritance = new PreviewNativeVertexInputInheritance())
            {
                PreviewShaderIdentity.StaticMeshInputSource[] tangentSources = null;
                var tangentFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
                var tangentFamilyRejections = new HashSet<ShaderConversionReport>();
                foreach (var material in materialPassMap.Keys.ToArray())
                {
                    var current = materialPassMap[material];
                    if (!current.RequiresOriginalTangentChannel || current.CameraPassIndices.Count < 2 || material.enableInstancing) continue;
                    var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                        .Where(use => use.source == material).ToArray();
                    if (consumers.Length == 0 || !consumers.All(use => use.renderer is MeshRenderer staticRenderer
                        && sourceRendererOrigins.ContainsKey(staticRenderer) && staticRenderer.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh
                        && runtimeMaterials[staticRenderer].Length >= filter.sharedMesh.subMeshCount && use.slot < filter.sharedMesh.subMeshCount
                        && runtimeMaterials[staticRenderer].All(source => source && source.shader && IsControlled(source.shader)))
                        || !consumers.Any(use => use.renderer.GetComponent<MeshFilter>().sharedMesh.vertexCount > 0
                            && !use.renderer.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent))) continue;
                    var report = identities[material.shader];
                    if (!PreviewMonoShaderContract.HasNativeAuthoredMaterialGroupReport(report) || tangentFamilyRejections.Contains(report)) continue;
                    PreviewMaterialColorCopy colorCopy = null;
                    if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                    var original = colorCopy?.Original ?? material;
                    if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile) continue;
                    var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                    var bytes = member.Archive == OriginalArchiveRole.Consumer ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                    if (!tangentFamilies.TryGetValue(report, out var nativeFamily))
                    {
                        try { nativeFamily = PreviewMonoShaderContract.ReadNativeAuthoredMultipassMaterialGroupsFamily(bytes, report); }
                        catch (NotSupportedException) { tangentFamilyRejections.Add(report); continue; }
                        tangentFamilies.Add(report, nativeFamily);
                    }
                    // The bridge changes input ownership only. Never discard another
                    // already-selected camera pass to obtain a native renderer profile.
                    if (!nativeFamily.CameraPassIndices.SequenceEqual(current.CameraPassIndices))
                        throw new System.IO.InvalidDataException("Static Tangent inheritance changed the complete selected camera-pass set.");
                    if (tangentSources == null) tangentSources = PreviewShaderIdentity.ReadStaticTangentSources(loaded.GraphConversion, assetAddress);
                    bool retainsAnimatedOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter);
                    var ownsTangent = PreviewShaderIdentity.MapStaticTangentSources(sourcePrefab, root, sourceRendererOrigins, tangentSources,
                        consumers.Select(use => (MeshRenderer)use.renderer).Distinct().ToArray(), material, owner, animatedMaterialSources,
                        retainsAnimatedOwner, loaded.GetGraphObject, out var validateSource);
                    Func<long, UnityEngine.Object> storedOwner = retainsAnimatedOwner
                        ? animatedGetter : pathId => loaded.GetGraphObject(member.MemberId, pathId);
                    Func<long, UnityEngine.Object> getOwner = pathId => { validateSource(); return storedOwner(pathId); };
                    if (!loaded.TryResolveNativeAuthoredEquivalentVariants(nativeFamily, material, report, owner.PathId, colorCopy, getOwner, out var selected))
                        selected = colorCopy != null ? nativeFamily.Resolve(colorCopy, getOwner) : nativeFamily.Resolve(material, getOwner);
                    selected = inheritance.ApplyStaticTangents(bytes, selected, ownsTangent);
                    materialPassMap[material] = loaded.AssociateSubshaderIdentity(selected, report);
                    materialPassIdentities[materialPassMap[material]] = Tuple.Create(material.shader, report);
                    resolvedMaterialFamilies[material] = nativeFamily;
                    inheritedStaticTangents.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = owner.PathId,
                        ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                        ["rendererIds"] = new JArray(consumers.Select(use => use.renderer.GetInstanceID()).Distinct()),
                        ["nativeMeshIds"] = new JArray(consumers.Select(use => use.renderer.GetComponent<MeshFilter>().sharedMesh.GetInstanceID()).Distinct()),
                        ["scope"] = "Complete native-authored camera family and exact serialized/packed/streamed Tangent absence; original Mesh/Material/Shader getters and selected SPI ABI retained. Native missing-input values and rendered delivery remain unverified." });
                }
            }
            diagnostics["inheritedNativeStaticTangents"] = inheritedStaticTangents;

            var nativeBlockProfiles = new JArray();
            var nativeBlockFamilies = new Dictionary<PreviewMaterialPassFamily, PreviewMaterialPassFamily>();
            foreach (var material in materialPassMap.Keys.ToArray())
            {
                if (!resolvedMaterialFamilies.TryGetValue(material, out var family)) continue;
                var consumers = renderers.SelectMany(renderer => runtimeMaterials[renderer].Select((source, slot) => new { renderer, source, slot }))
                    .Where(consumer => consumer.source == material).ToArray();
                // A Material-wide family cannot divert a working user. Every owned use
                // must have this exact failing ambiguity and complete static slot mapping.
                if (consumers.Length == 0 || !consumers.All(consumer => consumer.renderer is MeshRenderer staticRenderer
                    && staticRenderer.GetComponent<MeshFilter>() is MeshFilter filter && filter.sharedMesh
                    && runtimeMaterials[consumer.renderer].Length >= filter.sharedMesh.subMeshCount
                    && consumer.slot < filter.sharedMesh.subMeshCount
                    && runtimeMaterials[consumer.renderer].All(source => source && source.shader && IsControlled(source.shader))
                    && materialPassMap[material].NeedsNativeRendererPropertyBlocks(staticRenderer, consumer.slot))) continue;
                if (!nativeBlockFamilies.TryGetValue(family, out var nativeFamily))
                {
                    nativeFamily = family.WithNativeRendererPropertyBlocks(); nativeBlockFamilies.Add(family, nativeFamily);
                }
                materialPassMap.Remove(material); resolvedMaterialFamilies.Remove(material);
                ResolveMaterialFamily(material, nativeFamily);
                nativeBlockProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(),
                    ["rendererIds"] = new JArray(consumers.Select(consumer => consumer.renderer.GetInstanceID()).Distinct()),
                    ["scope"] = "Explicit complete typed native material group and canonical160/176 object prefix on original static DrawRenderer slots. Whole/empty slot precedence retained by Unity; private camera/capture/state and constant-buffer overrides remain guarded." });
            }
            diagnostics["nativeStaticRendererBlockProfiles"] = nativeBlockProfiles;
            var nullableStaticSlots = new Dictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>();
            var nullableStaticDiagnostics = new JArray();
            if (loaded.NullableStaticRoles.Any())
            {
                if (sourceRendererOrigins == null) throw new InvalidOperationException("Nullable native slots require exact source-to-clone renderer origins.");
                using (var inheritance = new PreviewNativeVertexInputInheritance())
                foreach (var renderer in renderers.OfType<MeshRenderer>())
                {
                    if (!sourceRendererOrigins.TryGetValue(renderer, out var sourceRenderer)) continue;
                    var receipts = loaded.NullableStaticRoles.Where(receipt =>
                        loaded.ParticleRoleObject(receipt.Request.RendererFile, receipt.Request.RendererPathId) == sourceRenderer).ToArray();
                    if (receipts.Length == 0) continue;
                    var sourceArray = sourceRenderer.sharedMaterials; var cloneArray = originals[renderer];
                    var first = receipts[0].Request;
                    if (sourceArray.Length != first.MaterialSlotCount || cloneArray.Length != sourceArray.Length
                        || !Enumerable.Range(0, sourceArray.Length).Where(slot => ReferenceEquals(sourceArray[slot], null)).SequenceEqual(first.NullSlots)
                        || receipts.Length != sourceArray.Count(material => !ReferenceEquals(material, null))
                        || receipts.Select(receipt => receipt.Request.Slot).Distinct().Count() != receipts.Length
                        || receipts.Any(receipt => receipt.Request.MaterialSlotCount != first.MaterialSlotCount || !receipt.Request.NullSlots.SequenceEqual(first.NullSlots)))
                        throw new System.IO.InvalidDataException("Native nullable arrays differ from the complete serialized slot/null closure.");
                    var sourceMesh = sourceRenderer.GetComponent<MeshFilter>(); var cloneMesh = renderer.GetComponent<MeshFilter>();
                    if (!sourceMesh || !cloneMesh || !sourceMesh.sharedMesh || cloneMesh.sharedMesh != sourceMesh.sharedMesh)
                        throw new System.IO.InvalidDataException("Native nullable source and clone lost the exact original Mesh getter.");
                    var mesh = sourceMesh.sharedMesh;
                    var sourceObjects = new Dictionary<int, Material>();
                    foreach (int slot in Enumerable.Range(0, sourceArray.Length))
                    {
                        var material = cloneArray[slot]; PreviewMaterialColorCopy copy = null; if (material) materialColorCopies?.TryGetValue(material, out copy);
                        if ((copy?.Original ?? material) != sourceArray[slot]) throw new System.IO.InvalidDataException("Nullable clone slot differs from its exact source Material/tint owner.");
                    }
                    foreach (var receipt in receipts)
                    {
                        var material = sourceArray[receipt.Request.Slot];
                        if (!material || loaded.ParticleRoleObject(receipt.Request.MaterialFile, receipt.Request.MaterialPathId) != material)
                            throw new System.IO.InvalidDataException("Nullable role Material getter differs from its original array slot.");
                        sourceObjects.Add(receipt.Request.Slot, material);
                    }
                    Action sourceWitness = () =>
                    {
                        if (!sourceRenderer || !renderer || sourceRenderer.GetComponent<MeshFilter>() != sourceMesh
                            || renderer.GetComponent<MeshFilter>() != cloneMesh || sourceMesh.sharedMesh != mesh || cloneMesh.sharedMesh != mesh
                            || !sourceRenderer.sharedMaterials.SequenceEqual(sourceArray)
                            || receipts.Any(receipt => loaded.ParticleRoleObject(receipt.Request.RendererFile, receipt.Request.RendererPathId) != sourceRenderer
                                || loaded.ParticleRoleObject(receipt.Request.MaterialFile, receipt.Request.MaterialPathId) != sourceObjects[receipt.Request.Slot]))
                            throw new NotSupportedException("Nullable source Renderer, Mesh or complete array/getter authority changed.");
                    };
                    sourceWitness();
                    var selectedSlots = new Dictionary<int, PreviewMaterialPassSet>();
                    foreach (var receipt in receipts)
                    {
                        int slot = receipt.Request.Slot; var material = cloneArray[slot];
                        var original = sourceArray[slot];
                        if (!material || !identities.TryGetValue(material.shader, out var report)
                            || report.SerializedFile != receipt.Request.Report.SerializedFile || report.ShaderPathId != receipt.Request.Report.ShaderPathId
                            || loaded.ParticleRoleObject(report.SerializedFile, report.ShaderPathId) != material.shader)
                            throw new System.IO.InvalidDataException("Nullable role lost the exact converted Shader source getter.");
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        var bytes = member.Archive == OriginalArchiveRole.Consumer ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                        if (!authoredGroupArtifacts.TryGetValue(bytes, out var snapshot)) authoredGroupArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                        PreviewMaterialPassFamily family;
                        bool eligible = PreviewCameraCaptureArtifact.DeclaresCapture(report)
                            ? snapshot.TryReadNativeNullableStaticCaptureFamily(report, out family)
                            : snapshot.TryReadNativeNullableStaticMaterialGroupsFamily(report, out family);
                        if (!eligible)
                            throw new NotSupportedException("Nullable source lost its complete certified native camera material-group family.");
                        Func<long, UnityEngine.Object> getter = id => loaded.GetGraphObject(member.MemberId, id);
                        PreviewMaterialColorCopy colorCopy = null; materialColorCopies?.TryGetValue(material, out colorCopy);
                        var selected = colorCopy != null ? family.Resolve(colorCopy, getter) : family.Resolve(material, getter);
                        var derived = loaded.ParticleRoleObject(report.SerializedFile, receipt.DerivedShaderPathId) as Shader;
                        if (!derived || derived.name != receipt.NativeShaderName) throw new System.IO.InvalidDataException("Nullable private Shader getter differs from its receipt.");
                        selected = inheritance.Apply(bytes, selected).WithNativeParticleRole(receipt, derived, renderer).WithNullableStaticSourceOwner(sourceWitness);
                        if (legacyMap.ContainsKey(material.shader)) PromoteControlledViewer(material.shader, report);
                        selectedSlots.Add(slot, selected);
                    }
                    nullableStaticSlots.Add(renderer, selectedSlots);
                    nullableStaticDiagnostics.Add(new JObject { ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                        ["serializedRenderer"] = first.RendererFile + ":" + first.RendererPathId, ["slotCount"] = first.MaterialSlotCount,
                        ["retainedNullSlots"] = new JArray(first.NullSlots), ["servicedSlots"] = new JArray(selectedSlots.Keys),
                    ["nativeDrawingObserved"] = false, ["policy"] = "Stock native lists retain complete arrays, null matching and final-submesh overlays. Named capture slots require a separately closed native queue/sorting domain and current frame/eye resource owner; preparation is not observed drawing." });
                }
            }
            diagnostics["nativeNullableStaticSlots"] = nullableStaticDiagnostics;
            var staticMaterialSlots = new Dictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>>();
            var scopedStaticGroups = new JArray();
            var scopedStaticSelections = new Dictionary<Material, PreviewMaterialPassSet>();
            if (loaded.IsDependencyGraph && !loaded.IsLegacyGraphConsumer)
            foreach (var renderer in renderers.OfType<MeshRenderer>())
            {
                var filter = renderer.GetComponent<MeshFilter>();
                var mesh = filter ? filter.sharedMesh : null;
                var materials = runtimeMaterials[renderer];
                if (!mesh || materials.Length < mesh.subMeshCount || !renderer.HasPropertyBlock()
                    || materials.Any(source => !source || !source.shader || !IsControlled(source.shader))) continue;
                var selectedSlots = new Dictionary<int, PreviewMaterialPassSet>();
                for (int slot = 0; slot < materials.Length && slot < mesh.subMeshCount; slot++)
                {
                    var material = materials[slot];
                    if (material.enableInstancing) continue;
                    materialPassMap.TryGetValue(material, out var prior);
                    monoMap.TryGetValue(material.shader, out var defaultContract);
                    bool needsGroups = prior != null
                        ? prior.NeedsNativeRendererAuthoredGroups(renderer, slot) || prior.NeedsNativeRendererPropertyBlocks(renderer, slot)
                        : defaultContract != null && (defaultContract.NeedsNativeRendererAuthoredGroups(material, renderer, slot)
                            || defaultContract.NeedsNativeRendererPropertyBlocks(material, renderer, slot));
                    if (!needsGroups) continue;
                    if (!scopedStaticSelections.TryGetValue(material, out var selected))
                    {
                        var report = identities[material.shader];
                        if (selectedCameraGroupRejections.Contains(report)) continue;
                        PreviewMaterialColorCopy colorCopy = null;
                        if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                        var original = colorCopy?.Original ?? material;
                        if (!materialOwners.TryGetValue(original, out var owner) || owner.File != report.SerializedFile) continue;
                        var member = loaded.GraphConversion.Members.Single(value => value.OutputName == report.SerializedFile);
                        Func<long, UnityEngine.Object> getOwner = animatedOwnerGetters.TryGetValue(original, out var animatedGetter)
                            ? animatedGetter : pathId => loaded.GetGraphObject(member.MemberId, pathId);
                        if (!selectedCameraGroupFamilies.TryGetValue(report, out var family))
                        {
                            var bytes = member.Archive == OriginalArchiveRole.Consumer
                                ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes;
                            if (!authoredGroupArtifacts.TryGetValue(bytes, out var snapshot))
                                authoredGroupArtifacts.Add(bytes, snapshot = PreviewMaterialArtifactSnapshot.Create(bytes));
                            if (!snapshot.TryReadNativeRendererAuthoredMaterialGroupsFamily(report, out family))
                            { selectedCameraGroupRejections.Add(report); continue; }
                            selectedCameraGroupFamilies.Add(report, family);
                        }
                        selected = colorCopy != null ? family.Resolve(colorCopy, getOwner) : family.Resolve(material, getOwner);
                        var priorPasses = prior != null ? prior.CameraPassIndices : new[] { defaultContract.PassIndex };
                        if (!selected.CameraPassIndices.SequenceEqual(priorPasses)) continue;
                        selected = loaded.AssociateSubshaderIdentity(selected, report);
                        scopedStaticSelections.Add(material, selected);
                    }
                    selectedSlots.Add(slot, selected);
                    scopedStaticGroups.Add(new JObject { ["rendererId"] = renderer.GetInstanceID(), ["materialSlot"] = slot,
                        ["sourceMaterialId"] = material.GetInstanceID(), ["cameraPassIndices"] = new JArray(selected.CameraPassIndices),
                        ["scope"] = "Exact complete static slot with a consumed Material-group whole-block ambiguity. Existing authored-group proof and native DrawRenderer retain block precedence; other users keep prior profiles. No block values supplied; native delivery remains unverified." });
                }
                if (selectedSlots.Count != 0) staticMaterialSlots.Add(renderer, selectedSlots);
            }
            diagnostics["nativeStaticRendererScopedMaterialGroups"] = scopedStaticGroups;
            diagnostics["materialCameraPassProfiles"] = new JArray(materialPassMap.Select(pair => new JObject
            {
                ["material"] = pair.Key.name, ["materialInstanceId"] = pair.Key.GetInstanceID(),
                ["cameraPassIndices"] = new JArray(pair.Value.CameraPassIndices),
                ["scope"] = "Exact native Material selectors; ordered source camera passes; explicit FPFC inputs with original providers/bits unfulfilled"
            }));
            var skinnedMaterials = renderers.OfType<SkinnedMeshRenderer>().SelectMany(renderer => renderer.sharedMaterials)
                .Where(material => material && material.shader && IsControlled(material.shader)).Distinct().ToArray();
            bool nativeSkinnedPrefix = skinnedMaterials.Length != 0 && skinnedMaterials.All(material =>
                materialPassMap.TryGetValue(material, out var passes) ? mono.CanUseNativeSkinnedPerDraw(passes)
                    : monoMap.TryGetValue(material.shader, out var contract) && mono.CanUseNativeSkinnedPerDraw(contract));
            diagnostics["nativeSkinnedPerDrawPrefix"] = new JObject
            {
                ["optIn"] = nativeSkinnedPrefix,
                ["scope"] = "Exact engine-owned UnityPerDraw160/176 prefix for native skinned DrawRenderer slots only; ordinary176 also proves selected-program read confinement. Native delivery remains unverified"
            };
            bool inheritOriginalNativeVertexInputs = nativeTrailFeatureMaterials.Count != 0 || inheritedLineMaterials.Count != 0;
            var inheritedNativeInputs = new JArray();
            using (var inputInheritance = new PreviewNativeVertexInputInheritance())
            {
                byte[] ArtifactFor(ShaderConversionReport report) => loaded.IsDependencyGraph
                    ? loaded.GraphConversion.Members.Single(member => member.OutputName == report.SerializedFile).Archive == OriginalArchiveRole.Consumer
                        ? loaded.GraphConversion.ConsumerArtifactBytes : loaded.GraphConversion.SharedArtifactBytes
                    : loaded.Conversion.BundleBytes;
                var certifiedPasses = new HashSet<PreviewMaterialPassSet>();
                var certifiedDefaults = new HashSet<Shader>();
                foreach (var renderer in renderers)
                {
                    if (!(renderer is ParticleSystemRenderer || renderer is LineRenderer || renderer is TrailRenderer)) continue;
                    var slots = originals[renderer];
                    var particle = renderer as ParticleSystemRenderer;
                    var emitter = particle ? particle.GetComponent<ParticleSystem>() : null;
                    for (int slot = 0; slot < slots.Length; slot++)
                    {
                        if (particle && (slot == 0 && particle.renderMode == ParticleSystemRenderMode.None
                            || slot == 1 && (!emitter || !emitter.trails.enabled))) continue;
                        var material = slots[slot];
                        if (!material || !material.shader) continue;
                        ShaderConversionReport report;
                        if (materialPassMap.TryGetValue(material, out var passes))
                        {
                            // The exact Trail feature family already reuses its immutable selected-cohort proof.
                            if (nativeTrailFeatureMaterials.Contains(material) || inheritedLineMaterials.Contains(material)) continue;
                            if (certifiedPasses.Contains(passes) || !PreviewNativeVertexInputInheritance.IsRequired(renderer, slot, passes)) continue;
                            if (!materialPassIdentities.TryGetValue(passes, out var identity) || identity.Item1 != material.shader)
                                throw new System.IO.InvalidDataException("Native vertex input inheritance has no exact selected Material/report association.");
                            report = identity.Item2;
                            var certified = inputInheritance.Apply(ArtifactFor(report), passes);
                            materialPassMap[material] = certified;
                            materialPassIdentities[certified] = identity;
                            certifiedPasses.Add(certified);
                        }
                        else
                        {
                            if (certifiedDefaults.Contains(material.shader) || !monoMap.TryGetValue(material.shader, out var contract)
                                || !PreviewNativeVertexInputInheritance.IsRequired(renderer, slot, contract)) continue;
                            if (!identities.TryGetValue(material.shader, out report) || !ReferenceEquals(report, contract.Report))
                                throw new System.IO.InvalidDataException("Native vertex input inheritance has no exact default Shader/report association.");
                            monoMap[material.shader] = inputInheritance.Apply(ArtifactFor(report), contract);
                            certifiedDefaults.Add(material.shader);
                        }
                        inheritOriginalNativeVertexInputs = true;
                        inheritedNativeInputs.Add(new JObject { ["renderer"] = PreviewDiagnostics.Path(renderer.transform),
                            ["rendererType"] = renderer.GetType().Name, ["materialSlot"] = slot,
                            ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                            ["scope"] = "Exact original/selected SPI input ABI and serialized channel map; original native geometry and input recipe retained. Authored missing/default input values remain native-owned and unverified." });
                    }
                }
            }
            diagnostics["nativeVertexInputInheritance"] = inheritedNativeInputs;
            var currentDepthPropertyProfiles = new JArray();
            var currentDepthPropertyMaterials = new HashSet<Material>();
            foreach (var particle in renderers.OfType<ParticleSystemRenderer>())
            {
                var emitter = particle.GetComponent<ParticleSystem>();
                var slots = originals[particle];
                if (!emitter) continue;
                bool trailSlot = particle.renderMode == ParticleSystemRenderMode.None && emitter.trails.enabled && slots.Length == 2;
                bool bodySlot = !emitter.trails.enabled && slots.Length >= 1 && slots.Length <= 2;
                if (!trailSlot && !bodySlot) continue;
                var material = slots[trailSlot ? 1 : 0];
                if (!material || !material.shader || currentDepthPropertyMaterials.Contains(material)) continue;
                if (!identities.TryGetValue(material.shader, out var report) || !loaded.HasNativeDepthProperty(report)) continue;
                materialPassMap.TryGetValue(material, out var selected);
                monoMap.TryGetValue(material.shader, out var contract);
                bool retainSchedulingDefault = selected != null && selected.CanRetainNativeCurrentArrayDepthDefault(contract);
                if (retainSchedulingDefault && !bodySlot) continue;
                if (!retainSchedulingDefault && (selected != null ? !selected.HasNativeCurrentArrayDepthPropertySource
                    : contract == null || !contract.HasNativeCurrentArrayDepthPropertySource)) continue;
                // Pass sets are Material-wide. Every use must keep an existing native
                // particle route; dormant body/trail slots retain their original state.
                bool allActiveUsesAreNativeParticles = originals.SelectMany(pair => pair.Value.Select((value, slot) => new { renderer = pair.Key, value, slot }))
                    .Where(use => use.value == material).All(use => use.renderer is ParticleSystemRenderer owner
                        && owner.GetComponent<ParticleSystem>() is ParticleSystem system
                        && (owner.renderMode == ParticleSystemRenderMode.None && system.trails.enabled && originals[owner].Length == 2
                            || !system.trails.enabled && originals[owner].Length >= 1 && originals[owner].Length <= 2
                            || retainSchedulingDefault && IsSelectedBillboardSlot(owner, use.slot, material))
                        && (use.slot == 0 || use.slot == 1));
                if (!allActiveUsesAreNativeParticles)
                {
                    currentDepthPropertyProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(),
                        ["applied"] = false, ["reason"] = "Shared active non-particle Material use retains its original declaration/route." });
                    continue;
                }
                PreviewMaterialColorCopy colorCopy = null;
                if (materialColorCopies != null) materialColorCopies.TryGetValue(material, out colorCopy);
                if (!materialOwners.TryGetValue(colorCopy?.Original ?? material, out var ownerIdentity) || ownerIdentity.File != report.SerializedFile)
                    throw new NotSupportedException("Current-depth declaration requires an exact local stored particle Material owner.");
                var associated = loaded.NativeDepthPropertyParticle(material, contract, selected, report, ownerIdentity.PathId, colorCopy);
                materialPassMap[material] = associated;
                materialPassIdentities[associated] = Tuple.Create(material.shader, report);
                currentDepthPropertyMaterials.Add(material);
                currentDepthPropertyProfiles.Add(new JObject { ["sourceMaterialId"] = material.GetInstanceID(), ["storedOwnerPathId"] = ownerIdentity.PathId,
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId, ["applied"] = true,
                    ["separateCameraDefault"] = retainSchedulingDefault,
                    ["scope"] = retainSchedulingDefault
                        ? "Existing Billboard scheduling and selectors retained; separate receipt-bound hidden depth declaration only for the original no-trails body0 camera default."
                        : "Receipt-bound hidden current-depth property on an owned copy for existing native particle trail or body camera-pass slots; authored pass tags and source Shader/Material identities retained." });
            }
            diagnostics["nativeCurrentDepthPropertyProfiles"] = currentDepthPropertyProfiles;
            var nativeTrailHandoff = privateTrailShaders.Count != 0 || privateBillboardBodyTrailShaders.Count != 0
                ? PreviewNativeSchedulingHandoff.CreateCombined(root, materialPassMap, selectedBillboardPairs.Select(pair => pair.Item1).ToArray(), nonParticipatingInputs) : null;
            if (nativeTrailHandoff != null && selectedBillboardPairs.Any(pair => pair.Item1.sortingOrder != 0))
            {
                if (sourceRendererOrigins == null || !sourcePrefab || !loaded.IsDependencyGraph || loaded.IsLegacyGraphConsumer)
                    throw new NotSupportedException("Native transparent Billboard order requires exact retained graph prefab and clone origins.");
                nativeTrailHandoff = nativeTrailHandoff.WithNativeTransparentBillboardOrder(sourcePrefab, clone =>
                {
                    if (!loaded.IsLoaded || loaded.LoadPrefab(assetAddress) != sourcePrefab
                        || !sourceRendererOrigins.TryGetValue(clone, out var original)) return null;
                    return original as ParticleSystemRenderer;
                }, materialColorCopies);
            }
            bool IsOwnedMaterialPassUse(Renderer renderer, int slot, Material material, Shader shader, ShaderConversionReport report)
            {
                if (!originals.ContainsKey(renderer) || !materialPassMap.TryGetValue(material, out var passes) || passes.Source != material
                    || !materialPassIdentities.TryGetValue(passes, out var identity) || identity.Item1 != shader
                    || !ReferenceEquals(identity.Item2, report)) return false;
                bool billboardScheduled = privateBillboardBodyTrailMaterials.Contains(material);
                bool trailScheduled = privateTrailMaterials.Contains(material);
                if (nativeTrailFeatureMaterials.Contains(material) && !(renderer is TrailRenderer)) return false;
                if (inheritedLineMaterials.Contains(material) && !(renderer is LineRenderer)) return false;
                if (!billboardScheduled && !trailScheduled) return true;
                if (billboardScheduled && !trailScheduled) return IsSelectedBillboardSlot(renderer, slot, material);
                if (trailScheduled && billboardScheduled || !(renderer is ParticleSystemRenderer particle)
                    || slot != 1 || particle.renderMode != ParticleSystemRenderMode.None
                    || !originals.TryGetValue(particle, out var slots) || slots.Length != 2 || slots[1] != material) return false;
                var emitter = particle.GetComponent<ParticleSystem>();
                return emitter && emitter.trails.enabled;
            }
            var retiredShaderDefaults = new JArray();
            foreach (var pair in monoMap.ToArray())
            {
                if (!pair.Key || !identities.TryGetValue(pair.Key, out var report) || !ReferenceEquals(report, pair.Value.Report)) continue;
                var uses = new List<Tuple<Renderer, int, Material>>();
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer is MeshRenderer ignored && ignoredTextClones.Contains(ignored)) continue;
                    var slots = renderer.sharedMaterials;
                    for (int slot = 0; slot < slots.Length; slot++)
                        if (slots[slot] && slots[slot].shader == pair.Key)
                            uses.Add(Tuple.Create(renderer, slot, slots[slot]));
                }
                // Shader defaults are retired only when every exact renderer slot is
                // covered by its pass set or the matching native scheduling owner.
                // A shared Material can still need the default on another renderer.
                if (uses.Count == 0 || uses.Any(use => !IsOwnedMaterialPassUse(use.Item1, use.Item2, use.Item3, pair.Key, report))) continue;
                monoMap.Remove(pair.Key);
                retiredShaderDefaults.Add(new JObject
                {
                    ["serializedFile"] = report.SerializedFile, ["shaderPathId"] = report.ShaderPathId,
                    ["nativeShaderInstanceId"] = pair.Key.GetInstanceID(),
                    ["sourceMaterialIds"] = new JArray(uses.Select(use => use.Item3.GetInstanceID()).Distinct()),
                    ["scope"] = "Every current renderer/material slot is covered by its exact selected pass set and captured source Shader/report; no Shader default use remains."
                });
            }
            diagnostics["retiredFullySelectedShaderDefaults"] = retiredShaderDefaults;
            foreach (var material in depthFreeMaterials)
            {
                if (!materialPassMap.TryGetValue(material, out var selected))
                    throw new NotSupportedException("Depth-free associated camera promotion lost its exact Material selection.");
                selected.RequireDepthFreeAssociatedCameraSelection();
                foreach (var slots in staticMaterialSlots.Values)
                    foreach (var scoped in slots.Values.Where(value => value.Source == material))
                        scoped.RequireDepthFreeAssociatedCameraSelection();
            }
            LegacyShaderRegistration legacyRegistration = null;
            PreviewMonoShaderRegistration monoRegistration = null;
            PreviewNoGeometryRendererRegistration noGeometryRegistration = null;
            PreviewIgnoredTextRendererRegistration ignoredTextRegistration = null;
            var noGeometryParticleHandoff = certifiedNoGeometryParticles.Count == 0 ? null
                : PreviewNativeNoGeometryParticleHandoff.Create(root,
                    certifiedNoGeometryParticles.ToDictionary(pair => pair.Key,
                        pair => (ParticleSystemRenderer)sourceRendererOrigins[pair.Key]),
                    certifiedNoGeometryParticles.ToDictionary(pair => pair.Key, pair => (Action)(() =>
                    {
                        var source = (ParticleSystemRenderer)sourceRendererOrigins[pair.Key];
                        var sourceSlots = source.sharedMaterials; var slots = pair.Key.sharedMaterials;
                        pair.Value.RequireCurrent(root, source, pair.Key, sourceSlots, slots);
                        RequireNoGeometryRetainedSlots(pair.Key, sourceSlots, slots, certifiedNoGeometryObservations[pair.Key]);
                    })), materialColorCopies);
            try
            {
                if (noGeometryClones.Count != 0)
                    noGeometryRegistration = PreviewNoGeometryRendererRegistration.Create(root, camera, noGeometryClones.ToArray());
                if (ignoredTextClones.Count != 0)
                    ignoredTextRegistration = PreviewIgnoredTextRendererRegistration.Create(root, camera, loaded.GraphConversion, ignoredTextClones.ToArray());
                if (legacyMap.Count != 0) legacyRegistration = noGeometryParticleHandoff != null
                    ? loaded.IsDependencyGraph
                        ? legacy.RegisterPreviewMappedWithNoGeometryParticles(root, loaded.GraphConversion, legacyMap, noGeometryParticleHandoff,
                            ignoredTextRegistration, nativeTrailHandoff, dormantSourceNullHandoff)
                        : legacy.RegisterPreviewMappedWithNoGeometryParticles(root, loaded.Conversion, legacyMap, noGeometryParticleHandoff,
                            nativeTrailHandoff, dormantSourceNullHandoff)
                    : ignoredTextRegistration != null
                    ? legacy.RegisterPreviewMappedWithIgnoredTextOwners(root, loaded.GraphConversion, legacyMap, ignoredTextRegistration, nativeTrailHandoff, dormantSourceNullHandoff)
                    : dormantSourceNullHandoff != null
                    ? loaded.IsDependencyGraph
                        ? legacy.RegisterPreviewMappedWithDormantSourceNullShaders(root, loaded.GraphConversion, legacyMap, dormantSourceNullHandoff, nativeTrailHandoff)
                        : legacy.RegisterPreviewMappedWithDormantSourceNullShaders(root, loaded.Conversion, legacyMap, dormantSourceNullHandoff)
                    : nativeTrailHandoff != null
                    ? legacy.RegisterPreviewMappedWithNativeSchedulingHandoff(root, loaded.GraphConversion, legacyMap, nativeTrailHandoff)
                    : loaded.IsDependencyGraph
                    ? legacy.RegisterPreviewMapped(root, loaded.GraphConversion, legacyMap)
                    : legacy.RegisterPreviewMapped(root, loaded.Conversion, legacyMap);
                // Particle capture dispatch is explicit. Other registration overloads retain
                // their previous strict capture-trail rejection and native scheduling scope.
                bool nativeCaptureTrails = renderers.OfType<ParticleSystemRenderer>().Any(renderer =>
                {
                    var emitter = renderer.GetComponent<ParticleSystem>(); var materials = originals[renderer];
                    return emitter && renderer.renderMode == ParticleSystemRenderMode.None && emitter.trails.enabled && materials.Length == 2
                        && materials[1] && identities.TryGetValue(materials[1].shader, out var report)
                        && PreviewCameraCaptureArtifact.DeclaresCapture(report);
                });
                if (loaded.NullableStaticRoles.Any(receipt => receipt.Request.IsCompleteStaticCaptureArray))
                    monoRegistration = mono.RegisterWithNativeStaticCaptureArrays(root, ignoredTextRegistration, monoMap, nullableStaticSlots, materialPassMap, nativeCompanionMap,
                        staticMaterialSlots: staticMaterialSlots.Count == 0 ? null : staticMaterialSlots,
                        particleRoles: nativeParticleRoles.Count == 0 ? null : nativeParticleRoles, scheduling: nativeTrailHandoff,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 ? null : verifiedCompanions, nonParticipatingInputs: nonParticipatingInputs,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs);
                else if (nullableStaticSlots.Values.SelectMany(slots => slots.Values).Any(selection =>
                    identities.TryGetValue(selection.Source.shader, out var report) && PreviewCameraCaptureArtifact.DeclaresCapture(report)))
                    monoRegistration = mono.RegisterWithNativeNullableStaticCaptureSlots(root, ignoredTextRegistration, monoMap, nullableStaticSlots, materialPassMap, nativeCompanionMap,
                        staticMaterialSlots: staticMaterialSlots.Count == 0 ? null : staticMaterialSlots,
                        particleRoles: nativeParticleRoles.Count == 0 ? null : nativeParticleRoles, scheduling: nativeTrailHandoff,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 ? null : verifiedCompanions, nonParticipatingInputs: nonParticipatingInputs,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs);
                else if (monoMap.Count != 0 || materialPassMap.Count != 0 || dormantSourceNullHandoff != null || nativeLegacyTrailHandoff != null || nonParticipatingInputs != null
                    || noGeometryParticleHandoff != null)
                    monoRegistration = nullableStaticSlots.Count != 0
                    ? mono.RegisterWithNativeNullableStaticSlots(root, ignoredTextRegistration, monoMap, nullableStaticSlots, materialPassMap, nativeCompanionMap,
                        staticMaterialSlots: staticMaterialSlots.Count == 0 ? null : staticMaterialSlots,
                        particleRoles: nativeParticleRoles.Count == 0 ? null : nativeParticleRoles, scheduling: nativeTrailHandoff,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 ? null : verifiedCompanions, nonParticipatingInputs: nonParticipatingInputs,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs)
                    : nativeParticleRoles.Count != 0
                    ? mono.RegisterWithNativeParticleRoles(root, ignoredTextRegistration, monoMap, nativeParticleRoles, materialPassMap, nativeCompanionMap,
                        staticMaterialSlots: staticMaterialSlots.Count == 0 ? null : staticMaterialSlots, scheduling: nativeTrailHandoff,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 ? null : verifiedCompanions, nonParticipatingInputs: nonParticipatingInputs,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs)
                    : staticMaterialSlots.Count != 0
                    ? mono.RegisterWithNativeStaticMaterialGroups(root, ignoredTextRegistration, monoMap, staticMaterialSlots, materialPassMap, nativeCompanionMap,
                        scheduling: nativeTrailHandoff, nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 || PreviewCherryParticleProbe.Enabled(diagnostics) ? null : verifiedCompanions,
                        nonParticipatingInputs: nonParticipatingInputs, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix,
                        enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        enableNativeMeshParticleProbe: PreviewCherryParticleProbe.Enabled(diagnostics),
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs)
                    : nonParticipatingInputs != null
                    ? mono.RegisterWithNonParticipatingParticleBodies(root, ignoredTextRegistration, monoMap, nonParticipatingInputs, nativeTrailHandoff, materialPassMap, nativeCompanionMap,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 || PreviewCherryParticleProbe.Enabled(diagnostics) ? null : verifiedCompanions,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix,
                        enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        enableNativeMeshParticleProbe: PreviewCherryParticleProbe.Enabled(diagnostics),
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs)
                    : nativeTrailHandoff != null || inheritOriginalNativeVertexInputs
                    ? mono.RegisterWithNativeParticleScheduling(root, ignoredTextRegistration, monoMap, nativeTrailHandoff, materialPassMap, nativeCompanionMap,
                        nativeLegacyTrails: nativeLegacyTrailHandoff, dormantSourceNullHandoff: dormantSourceNullHandoff,
                        verifiedCompanions: verifiedCompanions.Count == 0 || PreviewCherryParticleProbe.Enabled(diagnostics) ? null : verifiedCompanions,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix,
                        enableGeneratedTrailLighting: nativeLegacyTrailHandoff != null || nativeCaptureTrails,
                        enableNativeMeshParticleProbe: PreviewCherryParticleProbe.Enabled(diagnostics),
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs)
                    : nativeLegacyTrailHandoff != null || nativeCaptureTrails
                    ? mono.RegisterWithGeneratedTrailLighting(root, ignoredTextRegistration, monoMap, nativeLegacyTrailHandoff,
                        materialPasses: materialPassMap.Count == 0 ? null : materialPassMap, nativeCompanionShaderReports: nativeCompanionMap,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, dormantSourceNullHandoff: dormantSourceNullHandoff)
                    : dormantSourceNullHandoff != null
                    ? mono.RegisterWithDormantSourceNullShaders(root, ignoredTextRegistration, monoMap, dormantSourceNullHandoff, materialPassMap.Count == 0 ? null : materialPassMap,
                        nativeCompanionMap, enableNativeParticleViewer: true, enableNativeStaticCompanions: hasNativeStaticCompanions || materialPassMap.Count != 0,
                        enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix, enableNativeMeshParticleProbe: PreviewCherryParticleProbe.Enabled(diagnostics))
                    : verifiedCompanions.Count != 0 && !PreviewCherryParticleProbe.Enabled(diagnostics)
                    ? mono.RegisterWithVerifiedNativeCompanionSlots(root, ignoredTextRegistration, monoMap, nativeCompanionMap, verifiedCompanions,
                        materialPasses: materialPassMap.Count == 0 ? null : materialPassMap, enableNativeParticleViewer: true, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix)
                    : materialPassMap.Count != 0
                    ? PreviewCherryParticleProbe.Enabled(diagnostics)
                        ? mono.RegisterWithNativeMeshParticleProbe(root, ignoredTextRegistration, monoMap, materialPassMap, nativeCompanionMap, enableNativeParticleViewer: true, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix)
                        : mono.RegisterWithMaterialCameraPasses(root, ignoredTextRegistration, monoMap, materialPassMap, nativeCompanionMap, enableNativeParticleViewer: true, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix)
                    : hasNativeStaticCompanions
                    ? mono.RegisterWithNativeCompanionSlots(root, ignoredTextRegistration, monoMap, nativeCompanionMap, enableNativeParticleViewer: true, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix)
                    : hasControlledSkinnedRenderers
                        ? mono.RegisterWithNativeSkinnedSlots(root, ignoredTextRegistration, monoMap, nativeCompanionMap, enableNativeParticleViewer: true, enableDiagnosticNativeSkinnedPerDraw: nativeSkinnedPrefix)
                        : mono.Register(root, ignoredTextRegistration, monoMap, enableNativeParticleViewer: true);
                nativeLegacyTrailHandoff?.RequireRegistration(monoRegistration);
                nativeTrailHandoff?.RequireRegistration(monoRegistration);
                dormantSourceNullHandoff?.RequireRegistration(monoRegistration);
                noGeometryParticleHandoff?.RequireRegistration(monoRegistration);
                foreach (var pair in certifiedNoGeometryParticles)
                {
                    var source = (ParticleSystemRenderer)sourceRendererOrigins[pair.Key];
                    var sourceSlots = source.sharedMaterials; var slots = pair.Key.sharedMaterials;
                    pair.Value.RequireCurrent(root, source, pair.Key, sourceSlots, slots);
                    RequireNoGeometryRetainedSlots(pair.Key, sourceSlots, slots, certifiedNoGeometryObservations[pair.Key]);
                    pair.Value.RequireRuntimeOwner(monoRegistration);
                }
                diagnostics["nativeNoGeometryActivationRuntimeOwners"] = new JArray(certifiedNoGeometryParticles.Values.Select(certificate => certificate.Diagnostics()));
                diagnostics["nativeRendererShadowDispatch"] = PreviewNativeShadowDispatch.Attach(root, loaded, monoRegistration,
                    sourceRendererOrigins, materialPassMap, materialPassIdentities, nativeShadowGetters, materialColorCopies);
                stencilClosure?.Install(monoRegistration, diagnostics);
                geometryFraming?.ConfirmRegisteredOwners();
                var registration = new PreviewShaderRegistration(legacyRegistration, monoRegistration, noGeometryRegistration, ignoredTextRegistration, stencilClosure, geometryFraming);
                return registration;
            }
            catch (Exception exception)
            {
                // Registration may throw before returning a handle. Preserve its cached
                // guard observations in this failed item before caller cleanup.
                var bodyOwnerFailure = exception.Data[nameof(PreviewNonParticipatingShaderInputs) + ".BodyOwnerFailure"];
                if (bodyOwnerFailure != null)
                    diagnostics["nonParticipatingBodyOwnerFailure"] = JObject.FromObject(bodyOwnerFailure);
                stencilClosure?.Dispose();
                // Retire the failed caller-owned clone before restoring original text visibility.
                if (ignoredTextClones.Count != 0 && root) root.SetActive(false);
                try { monoRegistration?.Dispose(); legacyRegistration?.Dispose(); }
                finally { try { ignoredTextRegistration?.Dispose(); } finally { noGeometryRegistration?.Dispose(); } }
                throw;
            }
        }

        private static bool CanDeferParticleBody(ParticleSystemRenderer renderer, Material[] materials, Func<Shader, bool> isControlled)
        {
            if (renderer.renderMode != ParticleSystemRenderMode.None || materials.Length != 2
                || !materials[0] || !materials[0].shader || !materials[1] || !materials[1].shader || !isControlled(materials[1].shader)) return false;
            var particle = renderer.GetComponent<ParticleSystem>();
            return particle && particle.trails.enabled;
        }

        internal static void CaptureRegistration(PreviewShaderRegistration registration, JObject diagnostics)
        { if (registration != null) diagnostics["shaderRuntime"] = registration.Capture(); }

        internal JObject Capture()
        {
            var result = legacy == null ? new JObject() : JObject.FromObject(legacy.GetDiagnostics());
            if (mono != null) result["controlledPreview"] = JObject.FromObject(mono.GetDiagnostics());
            if (nativeResources != null)
            {
                result["currentBloomFogProducer"] = JObject.FromObject(nativeResources.BloomFogDiagnostics());
                result["currentGameLightProducer"] = JObject.FromObject(nativeResources.LightDiagnostics());
            }
            if (preparedGraphRuntime != null) result["preparedGraph"] = preparedGraphRuntime.Capture();
            result["pendingCleanup"] = HasPendingCleanup;
            return result;
        }

        internal void PumpCleanup()
        {
            preparedGraphRuntime?.Pump();
            foreach (var owner in retiringGraphs) owner.Pump();
            retiringGraphs.RemoveAll(owner => owner.IsReleased);
            mono?.PumpCleanup();
            foreach (var owner in currentForward) owner.Pump();
            currentForward.RemoveAll(owner => owner.IsReleased);
            retiring.RemoveAll(ownership => ownership.TryRelease());
        }

        public void Dispose()
        {
            foreach (var registration in registrations) registration.Dispose();
            registrations.Clear();
            if (preparedGraphRuntime != null)
            {
                preparedGraphRuntime.Dispose(); retiringGraphs.Add(preparedGraphRuntime);
                preparedGraphRuntime = null;
            }
            legacyAttachment?.Dispose(); legacyAttachment = null;
            monoAttachment?.Dispose(); monoAttachment = null;
            legacy?.Dispose(); legacy = null;
            if (mono != null)
            {
                mono.Dispose(); retiring.Add(new PreviewShaderResourceRetirement(mono, nativeResources));
                mono = null; nativeResources = null;
            }
            nativeResources?.Dispose(); nativeResources = null;
            contracts.Clear(); materialPassFamilies.Clear(); geometryProofs.Clear(); legacyReports.Clear(); inputFreeEmptyReports.Clear(); camera = null;
        }
    }
}
