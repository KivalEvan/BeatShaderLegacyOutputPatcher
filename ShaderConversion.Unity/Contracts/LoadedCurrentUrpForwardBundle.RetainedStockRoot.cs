using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        /// <summary>Checks a complete root's retained or ordinary camera roles in the explicitly prepared stock family.</summary>
        /// <remarks>Every participating slot needs an exact private projection, including service-free companions.
        /// The default exempts only actual owned None-mode particle body0; explicit static deferral also suppresses certified non-drawing descendants.
        /// Each drawing body0, trail1 or static slot remains fully qualified.
        /// This admission check does not establish native camera execution or a rendered frame.</remarks>
        public bool CanSupportRetainedStockCameraSetOwnedRoot(GameObject root, out string reason)
            => CanSupportRetainedStockCameraSetOwnedRoot(root, null, out reason);

        /// <summary>Checks a generated root only through its explicit ready producer authority.</summary>
        public bool CanSupportRetainedStockCameraSetOwnedRoot(GameObject root, RetainedStockMeshProducer meshProducer, out string reason)
            => CanSupportRetainedStockCameraSetOwnedRoot(root, meshProducer, out reason, PreparedInactiveDescendantPolicy.RequireAllRenderers);

        /// <summary>Checks a complete root with explicit non-drawing static-descendant ownership.</summary>
        public bool CanSupportRetainedStockCameraSetOwnedRoot(GameObject root, out string reason, PreparedInactiveDescendantPolicy policy)
            => CanSupportRetainedStockCameraSetOwnedRoot(root, null, out reason, policy);

        /// <summary>Checks exact generated or static roles with explicit non-drawing descendant deferral.</summary>
        public bool CanSupportRetainedStockCameraSetOwnedRoot(GameObject root, RetainedStockMeshProducer meshProducer, out string reason,
            PreparedInactiveDescendantPolicy policy)
        {
            CheckOwnerThread();
            try { CreateRetainedStockRootPlan(root, meshProducer, policy); reason = null; return true; }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
        }

        /// <summary>Checks a loaded prefab's complete stock projection and declared Material sources without creating scene ownership.</summary>
        /// <remarks>This is a cold eligibility check only. Every finalized scene clone must independently pass
        /// CanSupportRetainedStockCameraSetOwnedRoot and normal registration before any helper or draw is created.</remarks>
        public bool CanSupportRetainedStockCameraSetPrefab(GameObject prefab, IEnumerable<Material> additionalMaterials, out string reason)
            => CanSupportRetainedStockCameraSetPrefab(prefab, additionalMaterials, out reason, PreparedInactiveDescendantPolicy.RequireAllRenderers);

        /// <summary>Checks a loaded prefab with explicit non-drawing static-descendant deferral, without publishing suppression.</summary>
        public bool CanSupportRetainedStockCameraSetPrefab(GameObject prefab, IEnumerable<Material> additionalMaterials, out string reason,
            PreparedInactiveDescendantPolicy policy)
        {
            CheckOwnerThread();
            try
            {
                CreateRetainedStockRootPlan(prefab, null, RetainedStockRootBoundary.CachedPrefab, additionalMaterials, policy);
                reason = null; return true;
            }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
        }

        private enum RetainedStockRootBoundary { OwnedSceneClone, CachedPrefab }

        internal RetainedStockRootPlan CreateRetainedStockRootPlan(GameObject root, RetainedStockMeshProducer meshProducer = null,
            PreparedInactiveDescendantPolicy policy = PreparedInactiveDescendantPolicy.RequireAllRenderers,
            PreparedRendererGroupSelection rendererGroup = null, IReadOnlyCollection<Material> mappedMaterials = null,
            LoadedUrpMaterialFallbackBundle fallback = null, bool requireMappedCopies = false,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies = null,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed)
            => CreateRetainedStockRootPlan(root, meshProducer, RetainedStockRootBoundary.OwnedSceneClone, null, policy, rendererGroup,
                mappedMaterials, fallback, requireMappedCopies, drawingParticleBodies, dormantTransformPolicy);

        private RetainedStockRootPlan CreateRetainedStockRootPlan(GameObject root, RetainedStockMeshProducer meshProducer,
            RetainedStockRootBoundary boundary, IEnumerable<Material> additionalMaterials, PreparedInactiveDescendantPolicy policy,
            PreparedRendererGroupSelection rendererGroup = null, IReadOnlyCollection<Material> mappedMaterials = null,
            LoadedUrpMaterialFallbackBundle fallback = null, bool requireMappedCopies = false,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> drawingParticleBodies = null,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed)
        {
            CheckOwnerThread();
            if (policy != PreparedInactiveDescendantPolicy.RequireAllRenderers && policy != PreparedInactiveDescendantPolicy.DeferStaticMeshRenderers
                && policy != PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers)
                throw new ArgumentOutOfRangeException(nameof(policy));
            bool requireScene = boundary == RetainedStockRootBoundary.OwnedSceneClone;
            if (!root || root.scene.IsValid() != requireScene)
                throw new NotSupportedException(requireScene ? "Retained stock requires a finalized caller-owned scene clone."
                    : "Retained stock prefab preflight requires the exact loaded non-scene prefab source.");
            var particleBodies = new Dictionary<ParticleSystemRenderer, PreparedNonDrawingParticleBody>();
            var drawingBodies = new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody>();
            var drawingPairs = new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBodyAndTrail>();
            var selectedRenderers = rendererGroup == null ? root.GetComponentsInChildren<Renderer>(true) : rendererGroup.CaptureRenderers();
            var mixed = mappedMaterials == null ? null : new PreparedMixedMaterialSlots(mappedMaterials, fallback, requireMappedCopies);
            if (mixed != null && (rendererGroup == null))
                throw new NotSupportedException("Mixed arrays require the existing exact original renderer-group geometry owner.");
            foreach (var particle in selectedRenderers.OfType<ParticleSystemRenderer>())
            {
                if (mixed != null && particle.sharedMaterials.Any(mixed.Contains))
                    throw new NotSupportedException("The retained particle body/trail owner has no complete mixed-slot publication contract.");
                var system = particle.GetComponent<ParticleSystem>();
                if (system && particle.renderMode == ParticleSystemRenderMode.None && system.trails.enabled)
                    particleBodies.Add(particle, new PreparedNonDrawingParticleBody(root, particle, requireScene));
                else if (system && (particle.renderMode == ParticleSystemRenderMode.Billboard || particle.renderMode == ParticleSystemRenderMode.Stretch)
                    && !system.trails.enabled)
                {
                    PreparedDrawingParticleBody drawingBody;
                    if (drawingParticleBodies != null && drawingParticleBodies.TryGetValue(particle, out drawingBody))
                    {
                        if (!ReferenceEquals(drawingBody.Root, root) || !ReferenceEquals(drawingBody.Renderer, particle))
                            throw new NotSupportedException("A retained particle body belongs to another exact root/renderer owner.");
                        drawingBody.Validate(drawingBody.OriginalSlots);
                    }
                    else drawingBody = new PreparedDrawingParticleBody(root, particle, requireScene, null, null, allowOrdinaryModes: true);
                    drawingBodies.Add(particle, drawingBody);
                }
                else if (system && particle.renderMode == ParticleSystemRenderMode.Billboard && system.trails.enabled)
                    drawingPairs.Add(particle, new PreparedDrawingParticleBodyAndTrail(root, particle, requireScene));
                else throw new NotSupportedException("Retained stock particles require an actual None-mode enabled trail, Billboard/Stretch body with disabled trails, or exact Billboard body0/enabled trail1 pair.");
            }
            var dormant = new PreparedDormantStaticScope(root, dormantTransformPolicy);
            if (meshProducer == null && policy != PreparedInactiveDescendantPolicy.RequireAllRenderers)
                foreach (var renderer in selectedRenderers)
                    dormant.TryCapture(renderer, ShaderReports,
                        allowDisabledRenderer: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers,
                        allowEmptyGeometry: policy == PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers);
            var scope = OwnedRootShaderScope.Capture(root, Prepared.Source, ShaderReports, additionalMaterials,
                nonDrawingParticleBodies: particleBodies, rendererGroup: rendererGroup, drawingParticleBodies: drawingBodies, mixedSlots: mixed, dormant: dormant);
            if (meshProducer != null && (scope.Renderers.Length != 1 || scope.Renderers[0] != meshProducer.Renderer))
                throw new NotSupportedException("A generated stock root requires its one exact declared producer renderer; other roots retain their existing static contract.");
            var uses = new Dictionary<Material, RetainedStockMaterialUse>();
            var nativeInputs = new Dictionary<Renderer, RetainedStockNativeMeshInputs[]>();
            bool retained = false, missingUvs = false;
            var particles = new List<PreparedParticleTrailPlan>();
            var skinned = new List<RetainedStockSkinnedPlan>();
            var skinnedInputs = new Dictionary<Material, PreparedRetainedSkinnedInputs>();
            byte[] skinnedArchive = null;
            foreach (var renderer in scope.Renderers)
            {
                if (dormant.Contains(renderer)) continue;
                if (renderer is ParticleSystemRenderer particle)
                {
                    if (meshProducer != null) throw new NotSupportedException("A generated-mesh source cannot grant a particle geometry role.");
                    PreparedParticleTrailPlan particlePlan;
                    if (particleBodies.TryGetValue(particle, out var body)) particlePlan = CreateParticleTrailPlan(body);
                    else if (drawingBodies.TryGetValue(particle, out var drawingBody)) particlePlan = CreateParticleBodyPlan(drawingBody);
                    else if (drawingPairs.TryGetValue(particle, out var pair)) particlePlan = CreateParticleBodyAndTrailPlan(pair);
                    else throw new NotSupportedException("The complete retained particle scope changed during role admission.");
                    particles.Add(particlePlan);
                    foreach (var slot in particlePlan.Slots)
                    {
                        var use = slot.Inputs.Use;
                        if (use.Shader?.PreparedShader.RequiresTriangleMesh == true)
                            throw new NotSupportedException("A particle stream cannot supply the stock geometry pass's static triangle mesh.");
                        if (!uses.ContainsKey(use.Source)) uses.Add(use.Source, use);
                        retained |= use.Retained != null;
                    }
                    continue;
                }
                if (renderer is SkinnedMeshRenderer skin)
                {
                    if (mixed != null && skin.sharedMaterials.Any(mixed.Contains))
                        throw new NotSupportedException("The retained skinned deformation owner requires a private retained role for every slot; mapped native skinning proof is unavailable.");
                    if (meshProducer != null) throw new NotSupportedException("A generated-mesh producer cannot replace an original skinned deformation owner.");
                    foreach (var material in skin.sharedMaterials)
                    {
                        SelectMaterial(material);
                        if (uses[material].Shader?.PreparedShader.TextureOnlyReflection != null)
                            throw new NotSupportedException("A discarded-pass reflection companion requires its exact static mesh publication.");
                        if (uses[material].Shader?.PreparedShader.NativeHdrTexture != null)
                            throw new NotSupportedException("Native HDR requires its original static mesh.");
                        if (uses[material].Shader?.PreparedShader.NativeScene == true)
                            throw new NotSupportedException("A scene projection requires a static mesh slot.");
                        if (uses[material].Shader?.PreparedShader.RequiresTriangleMesh == true)
                            throw new NotSupportedException("A skinned renderer needs a separate geometry deformation proof.");
                        if (uses[material].Shader?.PreparedShader.StaticMonoTrailRole != null)
                            throw new NotSupportedException("The static-MONO trail projection has no skinned vertex-input receipt.");
                    }
                    if (skinnedArchive == null) skinnedArchive = Prepared.CopyNativeBytes();
                    skinned.Add(new RetainedStockSkinnedPlan(scope, skin, uses, skinnedInputs, skinnedArchive, requireScene));
                    continue;
                }
                if (renderer is SpriteRenderer sprite && rendererGroup?.Inventory.LocalOnly == true)
                {
                    RetainedStockSourceRenderer.RequireSprite(sprite);
                    var material = sprite.sharedMaterial;
                    if (IsHeldSourceMaterial(material) || RequiresNativeGrabPassIsolation(material))
                        throw new NotSupportedException("The sprite cannot bypass a held source or capture dependency.");
                    SelectMaterial(material);
                    var use = uses[material];
                    if (use.Retained == null || use.Shader.PreparedShader.RequiresTriangleMesh)
                        throw new NotSupportedException("A native sprite requires its addressed retained color pass without mesh geometry stages.");
                    continue;
                }
                RetainedStockSourceRenderer.RequireSupported(renderer, meshProducer, requireScene);
                var originals = renderer.sharedMaterials;
                foreach (var source in originals) SelectMaterial(source);
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                RetainedStockNativeMeshInputs[] rendererInputs = null;
                for (int slot = 0; slot < originals.Length; slot++)
                {
                    if (mixed?.Contains(originals[slot]) == true) continue;
                    var use = uses[originals[slot]];
                    if (use.Shader?.PreparedShader.NativeScene == true && (meshProducer != null || renderer.HasPropertyBlock()))
                        throw new NotSupportedException("Scene projection cannot replace generated geometry or renderer property overrides.");
                    if (use.Shader?.PreparedShader.TextureOnlyReflection != null
                        && (meshProducer != null || originals[slot].renderQueue > UnityEngine.Rendering.RenderQueueRange.opaque.upperBound
                            || originals[slot].enableInstancing))
                        throw new NotSupportedException("A discarded-pass reflection companion requires a static, non-instanced opaque renderer-list slot.");
                    if (use.Shader?.PreparedShader.NativeHdrTexture != null && (meshProducer != null || renderer.HasPropertyBlock()))
                        throw new NotSupportedException("Native HDR cannot override the authored mesh or material inputs.");
                    if (use.Shader?.PreparedShader.RequiresTriangleMesh == true)
                    {
                        // Extra material slots redraw the last submesh.
                        int submesh = Math.Min(slot, mesh.subMeshCount - 1);
                        if (meshProducer != null || !SystemInfo.supportsGeometryShaders
                            || mesh.GetTopology(submesh) != MeshTopology.Triangles || mesh.GetIndexCount(submesh) % 3 != 0)
                            throw new NotSupportedException("The retained geometry pass needs a supported static triangle draw.");
                    }
                    if (use.Shader?.PreparedShader.StaticMonoTrailRole != null)
                    {
                        if (renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off || renderer.receiveShadows)
                            throw new NotSupportedException("Static-MONO trail mesh cannot discard actual source shadow demand.");
                        var authored = nativeAuthoredOwners.TryGetValue(use.Source, out var owner)
                            ? owner : use.NativeAssociation?.Owner;
                        if (authored == null || !ReferenceEquals(use.Shader.PreparedShader.StaticMonoTrailRole, authored.Prepared.CameraArtifact))
                            throw new NotSupportedException("Static-MONO trail mesh lost its exact prepared original/caller-copy Material owner.");
                        NativeAuthoredCameraRole.RequireMesh(mesh, authored.Resolve(use.Source, use.NativeAssociation).Contracts.Single());
                    }
                    if (use.Current != null)
                        missingUvs |= NativeAuthoredCameraRole.RequireRetainedCurrentMesh(mesh,
                            use.Current.OriginalSelection.Contracts[0], use.Current, meshProducer, originals.Length);
                    if (use.CaptureOwner != null)
                        RetainedStockCapturePublication.RequireSource(scope, (MeshRenderer)renderer, slot, use, meshProducer, requireScene);
                    if (use.NativeContract == null) continue;
                    RetainedStockNativeMeshInputs inputs = null;
                    if (originals.Length >= mesh.subMeshCount
                        && (meshProducer == null || NativeAuthoredCameraRole.NeedsInheritedChannel(mesh, use.NativeContract))
                        && use.NativeContract.NativeVertexInputInheritance?.Matches(use.NativeContract) == true)
                    {
                        inputs = new RetainedStockNativeMeshInputs(scope, (MeshRenderer)renderer, originals, slot, use, requireScene, meshProducer);
                        if (rendererInputs == null) rendererInputs = new RetainedStockNativeMeshInputs[originals.Length];
                        rendererInputs[slot] = inputs;
                    }
                    NativeAuthoredCameraRole.RequireMesh(mesh, use.NativeContract, inputs);
                }
                if (rendererInputs != null) nativeInputs.Add(renderer, rendererInputs);
            }
            if (additionalMaterials != null)
                foreach (var material in additionalMaterials)
                {
                    SelectMaterial(material);
                    if (material && (uses[material].CaptureOwner != null || uses[material].Shader?.PreparedShader.RequiresTriangleMesh == true
                        || uses[material].Shader?.PreparedShader.NativeScene == true)
                        && !scope.Renderers.Any(renderer => renderer.sharedMaterials.Contains(material)))
                        throw new NotSupportedException("A prepared stock capture or geometry descriptor needs its complete selected static array; non-renderer delivery remains held.");
                }
            // Exact groups may own service-free companions or only certified non-drawing static descendants.
            bool dormantOnlyGroup = rendererGroup != null && uses.Count == 0 && scope.Renderers.Length != 0
                && scope.Renderers.All(dormant.Contains);
            if (!dormantOnlyGroup && !retained && !uses.Values.Any(use => use.Current != null || use.Shader.PreparedShader.Role == RetainedStockCameraShaderRole.OrdinaryCamera
                || use.Shader.PreparedShader.NativeScene || use.Shader.PreparedShader.Role == RetainedStockCameraShaderRole.NativeAuthoredSoleCamera
                || use.Shader.PreparedShader.Role == RetainedStockCameraShaderRole.StaticMonoParticleTrail || use.CaptureOwner != null
                || use.Shader.PreparedShader.IsNativeCameraCompanion
                || rendererGroup != null && use.Shader.PreparedShader.Role == RetainedStockCameraShaderRole.ServiceFreeCompanion))
                throw new NotSupportedException("Use the existing service-free route for a root without an exact retained, ordinary or native sole-camera Material.");
            mixed?.AuthenticateDirectWrites(uses.Values);
            return new RetainedStockRootPlan(scope, uses, meshProducer, nativeInputs, dormant, particles, skinned, this, rendererGroup, mixed, missingUvs);

            void SelectMaterial(Material source)
            {
                if (!source || mixed?.Contains(source) == true) return;
                if (uses.TryGetValue(source, out var existing))
                {
                    if (existing.Shader?.PreparedShader.TrailOnly == true)
                        throw new NotSupportedException("A particle trail cannot publish its private color role to a mesh slot.");
                    return;
                }
                if (TryGetRetainedCurrentMaterial(source, out var current))
                { uses.Add(source, new RetainedStockMaterialUse(current)); return; }
                if (!TryGetRetainedStockCameraShader(source.shader, out var shader))
                {
                    string reason = "No exact private color projection was prepared.";
                    if (source.shader && ShaderReports.TryGetValue(source.shader, out var report)
                        && Prepared.RetainedStockCameraProjectionFailures.TryGetValue(report, out var failure)) reason = failure;
                    throw new NotSupportedException("A complete retained stock Material array is held: " + reason);
                }
                if (shader.PreparedShader.TrailOnly)
                    throw new NotSupportedException("The private trail shader belongs only to its active particle trail slot.");
                RetainedCameraMaterialUse camera = null;
                if (shader.PreparedShader.Role == RetainedStockCameraShaderRole.RetainedCamera)
                {
                    if (retainedOwners.TryGetValue(source, out var owner)) camera = new RetainedCameraMaterialUse(owner, source, null);
                    else if (retainedCopies.TryGetValue(source, out var association)) camera = new RetainedCameraMaterialUse(association.Owner, source, association);
                    else throw new NotSupportedException("A retained stock slot needs its exact addressed Material or creation-boundary caller-copy association.");
                    camera.Validate();
                    if (!ReferenceEquals(camera.Owner.Owner.Report, shader.Report)
                        || camera.Owner.Owner.Artifact.Proof.SourceShaderSha256 != shader.PreparedShader.RetainedRole.SourceShaderSha256)
                        throw new NotSupportedException("The retained Material owner and stock projection have different source proofs.");
                    retained = true;
                }
                PreviewMonoShaderContract native = null;
                NativeAuthoredCameraMaterialAssociation nativeAssociation = null;
                LoadedNamedCaptureMaterial captureOwner = null;
                NamedCaptureMaterialColorAssociation captureAssociation = null;
                PreviewMaterialPassSet captureSelection = null;
                if (shader.PreparedShader.CaptureRole != null)
                {
                    if (!namedCaptureOwners.TryGetValue(source, out captureOwner))
                    {
                        if (!namedCaptureCopies.TryGetValue(source, out captureAssociation))
                            throw new NotSupportedException("Prepared stock capture needs the exact addressed source or creation-boundary caller copy.");
                        captureOwner = captureAssociation.Owner;
                    }
                    if (!ReferenceEquals(captureOwner.Prepared.Shader, shader.PreparedShader.CaptureRole))
                        throw new NotSupportedException("Prepared stock capture requires its exact prepared execution artifact.");
                    if (meshProducer != null && (captureOwner.Prepared.Shader.CurrentProbeClosure != null
                        || captureOwner.Prepared.Shader.StaticReflectionSource != null))
                        throw new NotSupportedException("Generated stock capture requires a separate ownership proof for per-object probes or static reflection.");
                    captureSelection = captureOwner.ResolveRetainedStock(source, captureAssociation);
                    captureSelection = captureVertexInputs.Apply(captureOwner.Bundle.Prepared.NativeArchive, captureSelection);
                }
                if (shader.PreparedShader.NativeRole != null)
                {
                    if (!nativeAuthoredOwners.TryGetValue(source, out var nativeOwner))
                    {
                        if (!nativeAuthoredCopies.TryGetValue(source, out nativeAssociation))
                            throw new NotSupportedException("A native sole-camera stock slot needs its exact addressed Material or creation-boundary caller-copy association.");
                        nativeOwner = nativeAssociation.Owner;
                    }
                    if (!ReferenceEquals(nativeOwner.Prepared.Report, shader.Report)
                        || !ReferenceEquals(nativeOwner.Prepared.CameraArtifact, shader.PreparedShader.NativeRole.MaterialCamera)
                        || nativeOwner.Prepared.CurrentMonoLineDepth != null)
                        throw new NotSupportedException("A native sole-camera stock slot belongs to another prepared execution owner.");
                    var selected = nativeOwner.Resolve(source, nativeAssociation);
                    native = selected.Contracts.Single();
                    if (native.NativeAuthoredCamera == null)
                        throw new NotSupportedException("A native sole-camera stock slot lost its sealed native Material/input profile.");
                }
                var materialIds = shader.PreparedShader.AddressedMaterialIds;
                RetainedStockMaterialAssociation stockAssociation = null;
                if (shader.PreparedShader.StaticMonoTrailRole != null
                    && !nativeAuthoredOwners.ContainsKey(source)
                    && !nativeAuthoredCopies.TryGetValue(source, out nativeAssociation))
                    throw new NotSupportedException("The static-MONO mesh trail needs its exact addressed Material or a creation-boundary caller-copy receipt.");
                if (materialIds != null)
                {
                    var addressed = source;
                    if (nativeAuthoredCopies.TryGetValue(source, out var authoredCopy))
                    {
                        authoredCopy.Validate();
                        if (!ReferenceEquals(authoredCopy.Owner.Prepared.Report, shader.Report))
                            throw new NotSupportedException("The stock Material copy belongs to another exact source report.");
                        nativeAssociation = authoredCopy; addressed = authoredCopy.Owner.Source;
                    }
                    else if (shader.PreparedShader.NativeScene && namedCaptureCopies.TryGetValue(source, out var sceneCopy))
                    {
                        sceneCopy.Validate();
                        if (!ReferenceEquals(sceneCopy.Owner.Prepared.Report, shader.Report))
                            throw new NotSupportedException("The capture copy belongs to another scene source.");
                        captureAssociation = sceneCopy; addressed = sceneCopy.Owner.Source;
                    }
                    else if (retainedStockCopies.TryGetValue(source, out var stockCopy))
                    {
                        stockCopy.Validate();
                        if (!ReferenceEquals(stockCopy.Owner, shader))
                            throw new NotSupportedException("The stock Material copy belongs to another exact prepared stock family.");
                        stockAssociation = stockCopy; addressed = stockCopy.Original;
                    }
                    if (!materialIds.Any(id => Get(ShaderMemberId(shader.Report), id) == addressed))
                        throw new NotSupportedException("Retained stock needs its exact addressed Material or existing creation-boundary copy association.");
                }
                var audioCopy = shader.PreparedShader.OptionalAudio == null ? null
                    : ResolveOptionalOrdinaryAudioCopy(shader.PreparedShader.OptionalAudio, source);
                Texture hdr = null;
                if (shader.PreparedShader.NativeHdrTexture is { } input)
                {
                    if (!Prepared.Source.NativeMaterialOwners(shader.Report).Any(owner =>
                        Get(ShaderMemberId(shader.Report), owner.Material.PathId) == source))
                        throw new NotSupportedException("Native HDR needs an addressed original material.");
                    int index = shader.OriginalShader.FindPropertyIndex(input.Name);
                    if (index < 0 || shader.PrivateShader.FindPropertyIndex(input.Name) != index
                        || (int)shader.OriginalShader.GetPropertyTextureDimension(index) != input.Dimension
                        || (int)shader.PrivateShader.GetPropertyTextureDimension(index) != input.Dimension)
                        throw new NotSupportedException("Native HDR shader texture declaration changed.");
                    hdr = source.GetTexture(input.Name);
                    if (!hdr || (int)hdr.dimension != input.Dimension || !(hdr is Cubemap || hdr is Texture2D))
                        throw new NotSupportedException("Native HDR lost the authored texture type.");
                }
                uses.Add(source, new RetainedStockMaterialUse(source, shader, camera, native, nativeAssociation,
                    captureOwner, captureSelection, stockAssociation, audioCopy, hdr,
                    shader.PreparedShader.NativeScene ? captureAssociation : null));
            }
        }
    }

    internal sealed class RetainedStockRootPlan
    {
        internal readonly OwnedRootShaderScope Scope;
        internal readonly IReadOnlyList<PreparedParticleTrailPlan> ParticleTrails;
        internal readonly ShaderRuntimeRequirement[] LightArrays;

        internal void RequireLightSource(INativeShaderResources provider)
        {
            if (LightArrays.Length == 0) return;
            if (!(provider is IXrNativeGlobalArrayResources source))
                throw new NotSupportedException("Retained light arrays require a camera-aware native source.");
            foreach (var requirement in LightArrays)
                if (!source.CanSupportXrArray(requirement, out var reason)) throw new NotSupportedException(reason);
        }
        internal readonly IReadOnlyList<RetainedStockSkinnedPlan> Skinned;
        internal readonly Renderer[] StaticRenderers;
        internal readonly bool RetainsMissingUvs;
        internal RetainedTextureAnimation Animation;
        internal readonly IReadOnlyDictionary<Material, RetainedStockMaterialUse> Materials;
        internal readonly RetainedStockMeshProducer MeshProducer;
        internal readonly IReadOnlyDictionary<Renderer, RetainedStockNativeMeshInputs[]> NativeInputs;
        internal readonly PreparedDormantStaticScope DormantStaticDescendants;
        internal bool SuppressionOnly => Scope.IsRendererGroup && Materials.Count == 0
            && DormantStaticDescendants.Count != 0 && DormantStaticDescendants.Count == Scope.Renderers.Length;
        internal readonly LoadedCurrentUrpForwardBundle SourceBundle;
        internal readonly PreparedRendererGroupSelection RendererGroup;
        internal readonly bool RequiresSharedViewInputs;
        internal readonly PreparedMixedMaterialSlots Mixed;
        // A complete native camera array may miss the stock layer mask. Its
        // supplemental list shares the existing camera without adding inputs.
        internal bool IsNativeStockCompanion => Scope.IsRendererGroup && Scope.Renderers.Length == 1
            && Mixed == null && !RequiresSharedViewInputs && MeshProducer == null && Animation == null
            && StaticRenderers.Length == 1 && StaticRenderers[0] is MeshRenderer
            && Materials.Count != 0 && Materials.Values.All(use => use.Shader?.Report.NativeUrpCamera != null
                && use.Shader.PreparedShader.ServiceFreeRole != null && !use.RequiresCameraDepth);
        internal bool IsExclusiveTrailCompanion => Mixed == null && !RequiresSharedViewInputs && MeshProducer == null
            && StaticRenderers.Length == 0 && Skinned.Count == 0 && ParticleTrails.Count != 0
            && ParticleTrails.Count == Scope.Renderers.Length
            && ParticleTrails.All(particle => particle.Slots.All(slot => slot.Inputs.Use.Source.renderQueue > 2500)
                && (particle.DrawingPair != null
                    ? particle.Slots[0].Inputs.Use.Shader.PreparedShader.CurrentMonoParticleBody != null
                        && particle.Slots[1].Inputs.Use.Shader.PreparedShader.StaticMonoTrailRole != null
                    : !particle.HasBody && particle.Slots.Length == 1 && (particle.Slots[0].Inputs.Use.Shader.PreparedShader.StaticMonoTrailRole != null
                        || particle.Slots[0].Inputs.Use.Shader.PreparedShader.PlayerTrailRole != null)));
        private bool rendererGroupRegistrationStarted;
        private bool shadowCopiesBound;
        internal IReadOnlyDictionary<Material, PreviewMaterialColorCopy> ShadowCallerCopies { get; private set; }
            = new Dictionary<Material, PreviewMaterialColorCopy>();

        internal void BindStockNoShadowCallerCopies(IReadOnlyDictionary<Material, PreviewMaterialColorCopy> copies)
        {
            if (rendererGroupRegistrationStarted || shadowCopiesBound)
                throw new InvalidOperationException("Bind the no-shadow caller-copy provenance once before retained group admission.");
            var selected = new Dictionary<Material, PreviewMaterialColorCopy>();
            foreach (var material in Materials.Keys)
                if (copies.TryGetValue(material, out var copy))
                {
                    if (!ReferenceEquals(copy.Material, material)) throw new InvalidOperationException("A no-shadow copy witness has another actual Material.");
                    selected.Add(material, copy);
                }
            ShadowCallerCopies = selected; shadowCopiesBound = true;
        }
        private readonly List<Material> retirementMaterials = new List<Material>();

        internal void ClaimRendererGroup(LoadedCurrentUrpForwardBundle bundle, GameObject root)
        {
            if (rendererGroupRegistrationStarted || RendererGroup == null || !Scope.IsRendererGroup
                || !ReferenceEquals(SourceBundle, bundle) || !ReferenceEquals(Scope.Root, root))
                throw new NotSupportedException("A retained renderer group requires one fresh exact instance-bound source bundle plan.");
            Scope.ValidateRendererGroupAdmission();
            foreach (var use in Materials.Values) use.Validate();
            rendererGroupRegistrationStarted = true;
        }

        internal void RequireRendererGroupMaterialRetirement(ICollection<Material> copies)
        {
            if (RendererGroup == null) return;
            RendererGroup.ValidateOwnership(permitDestroyedRenderers: true);
            if (!copies.Any(copy => copy)) return;
            foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!renderer) continue;
                renderer.GetSharedMaterials(retirementMaterials);
                if (retirementMaterials.Any(material => material && copies.Contains(material)))
                    throw new NotSupportedException("A retained renderer-group private Material remains on an actual Renderer; retain its source claim and resources until detached.");
            }
        }

        internal RetainedStockRootPlan(OwnedRootShaderScope scope, IReadOnlyDictionary<Material, RetainedStockMaterialUse> materials,
            RetainedStockMeshProducer meshProducer, IReadOnlyDictionary<Renderer, RetainedStockNativeMeshInputs[]> nativeInputs,
            PreparedDormantStaticScope dormantStaticDescendants,
            IReadOnlyList<PreparedParticleTrailPlan> particleTrails = null, IReadOnlyList<RetainedStockSkinnedPlan> skinned = null,
            LoadedCurrentUrpForwardBundle sourceBundle = null, PreparedRendererGroupSelection rendererGroup = null, PreparedMixedMaterialSlots mixed = null,
            bool missingUvs = false)
        {
            RetainsMissingUvs = missingUvs;
            LightArrays = materials.Values.SelectMany(use => use.Shader?.PreparedShader.StereoSelection?.LightArrays
                ?? Array.Empty<ShaderRuntimeRequirement>()).Distinct().ToArray();
            Scope = scope; Materials = materials; MeshProducer = meshProducer; NativeInputs = nativeInputs; DormantStaticDescendants = dormantStaticDescendants;
            SourceBundle = sourceBundle; RendererGroup = rendererGroup; Mixed = mixed;
            RequiresSharedViewInputs = materials.Values.Any(use => use.Current != null || use.CaptureOwner != null
                || use.Shader.PreparedShader.RequiresOpaqueSceneColor);
            ParticleTrails = particleTrails ?? Array.Empty<PreparedParticleTrailPlan>();
            Skinned = skinned ?? Array.Empty<RetainedStockSkinnedPlan>();
            var particleRenderers = new HashSet<Renderer>(ParticleTrails.Select(plan => (Renderer)plan.Renderer));
            StaticRenderers = scope.Renderers.Where(renderer => !particleRenderers.Contains(renderer)
                && !Skinned.Any(plan => plan.Renderer == renderer) && !DormantStaticDescendants.Contains(renderer)).ToArray();
        }
    }

    internal sealed class RetainedStockMaterialUse
    {
        internal static readonly int ColorPropertyId = UnityEngine.Shader.PropertyToID("_Color");
        internal readonly Material Source;
        internal readonly RetainedCurrentMaterialUse Current;
        internal readonly LoadedRetainedStockCameraShader Shader;
        internal readonly RetainedCameraMaterialUse Retained;
        internal readonly PreviewMonoShaderContract NativeContract;
        internal readonly NativeAuthoredCameraMaterialAssociation NativeAssociation;
        internal readonly RetainedStockMaterialAssociation StockAssociation;
        internal readonly NamedCaptureMaterialColorAssociation SceneCopy;
        internal readonly OrdinaryOptionalAudioMaterialCopy AudioCopy;
        internal readonly LoadedNamedCaptureMaterial CaptureOwner;
        internal readonly PreviewMaterialPassSet CaptureSelection;
        private readonly string[] bufferNames;
        private readonly UnityEngine.Rendering.LocalKeyword[] nativeKeywords;
        private readonly bool[] nativeKeywordStates;
        private readonly UnityEngine.Rendering.ShaderPropertyType? colorType;
        private readonly bool colorInputAbsent;
        internal bool UsesOpaqueCapture => Shader?.PreparedShader.RequiresOpaqueSceneColor == true
            || CaptureOwner?.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture;
        internal bool RequiresCameraDepth => Current == null && Shader.PreparedShader.RequiresCameraDepth;
        internal bool RequiresCameraImage => Current == null && (Shader.PreparedShader.RequiresCameraDepth
            || Shader.PreparedShader.RequiresOpaqueSceneColor);
        internal readonly int CameraImageQueue;
        internal RetainedStockMaterialUse(RetainedCurrentMaterialUse current)
        {
            Current = current; Source = current.Source;
            bufferNames = Array.Empty<string>(); nativeKeywords = Array.Empty<UnityEngine.Rendering.LocalKeyword>();
            nativeKeywordStates = Array.Empty<bool>(); current.Validate();
        }
        private readonly Texture nativeHdr;
        internal RetainedStockMaterialUse(Material source, LoadedRetainedStockCameraShader shader, RetainedCameraMaterialUse retained,
            PreviewMonoShaderContract nativeContract = null, NativeAuthoredCameraMaterialAssociation nativeAssociation = null,
            LoadedNamedCaptureMaterial captureOwner = null, PreviewMaterialPassSet captureSelection = null,
            RetainedStockMaterialAssociation stockAssociation = null, OrdinaryOptionalAudioMaterialCopy audioCopy = null, Texture nativeHdr = null,
            NamedCaptureMaterialColorAssociation sceneCopy = null)
        {
            this.nativeHdr = nativeHdr;
            Source = source; Shader = shader; Retained = retained; NativeContract = nativeContract; NativeAssociation = nativeAssociation;
            StockAssociation = stockAssociation; AudioCopy = audioCopy; SceneCopy = sceneCopy;
            CaptureOwner = captureOwner; CaptureSelection = captureSelection;
            if (RequiresCameraImage) CameraImageQueue = source.renderQueue;
            var colors = Enumerable.Range(0, shader.OriginalShader.GetPropertyCount())
                .Where(index => shader.OriginalShader.GetPropertyNameId(index) == ColorPropertyId).ToArray();
            colorType = colors.Length == 1 ? shader.OriginalShader.GetPropertyType(colors[0]) : (UnityEngine.Rendering.ShaderPropertyType?)null;
            var colorContract = nativeContract ?? captureSelection?.Contracts.Single();
            colorInputAbsent = colors.Length == 0 && (shader.PreparedShader.HasNoColorInput
                || colorContract != null && !colorContract.Buffers.Any(buffer => buffer.Fields.Any(field => field.Name == "_Color"))
                    && !colorContract.Textures.Any(texture => texture.Name == "_Color")
                    && !colorContract.StateProperties.Contains("_Color"));
            var nativeStates = (nativeContract ?? captureSelection?.Contracts.Single())?.MaterialPassSelection.States.ToArray();
            nativeKeywords = nativeStates == null ? Array.Empty<UnityEngine.Rendering.LocalKeyword>()
                : nativeStates.Select(pair => shader.OriginalShader.keywordSpace.FindKeyword(pair.Key)).ToArray();
            nativeKeywordStates = nativeStates == null ? Array.Empty<bool>() : nativeStates.Select(pair => pair.Value).ToArray();
            if (nativeKeywords.Any(keyword => !keyword.isValid))
                throw new NotSupportedException("A native sole-camera source lost its exact cached feature declarations.");
            bufferNames = shader.PreparedShader.CameraBufferPlans.SelectMany(plan => new[] { plan.SourceBufferName, plan.BindingName })
                .Concat(shader.PreparedShader.NativeRole?.NativeBufferNames ?? Array.Empty<string>())
                .Concat(new[] { "$Globals", "UnityPerDraw", "UnityStereoViewBuffer", "UnityStereoEyeIndex" }).Distinct(StringComparer.Ordinal).ToArray();
            Validate();
        }
        private PreparedCaptureOrdinaryDispatch CaptureOrdinaryDispatch => CaptureSelection?.Contracts[0].PreparedCaptureOrdinaryDispatch;
        internal void ValidateLiveNativeSelection()
        {
            if (Current != null) { Current.ValidateLiveSelection(); return; }
            StockAssociation?.ValidateLive();
            if (RequiresCameraImage && (!Source || Source.renderQueue != CameraImageQueue))
                throw new NotSupportedException("The camera image Material changed its admitted transparent queue; retire and register again.");
            if (NativeContract == null && CaptureOwner == null) return;
            CaptureOrdinaryDispatch?.ValidateSource();
            if (!Source || Source.shader != Shader.OriginalShader || Source.enableInstancing && CaptureOrdinaryDispatch == null)
                throw new NotSupportedException("A native sole-camera source lost its exact non-instanced Material identity.");
            for (int index = 0; index < nativeKeywords.Length; index++)
            {
                var keyword = nativeKeywords[index];
                bool selected = keyword.isOverridable && UnityEngine.Shader.IsKeywordEnabled(keyword.name) || Source.IsKeywordEnabled(keyword);
                if (selected != nativeKeywordStates[index])
                    throw new NotSupportedException("A native sole-camera source changed its cached effective feature: " + keyword.name + ".");
            }
        }
        internal bool CanUseOwnedColorInput()
        {
            if (Current != null) return Current.CanUseOwnedColor();
            if (!Source || Source.shader != Shader.OriginalShader)
                throw new NotSupportedException("Owned retained stock tint requires the exact admitted source Material and its unique declared Color/Vector _Color property.");
            if (colorInputAbsent) { ValidateLiveNativeSelection(); return false; }
            if (colorType != UnityEngine.Rendering.ShaderPropertyType.Color && colorType != UnityEngine.Rendering.ShaderPropertyType.Vector)
                throw new NotSupportedException("Owned retained stock tint requires the exact admitted source Material and its unique declared Color/Vector _Color property.");
            return true;
        }
        internal void RequireOwnedColorInput()
        {
            if (!CanUseOwnedColorInput())
                throw new NotSupportedException("Owned retained stock tint requires the exact admitted source Material and its unique declared Color/Vector _Color property.");
        }
        internal void Validate()
        {
            if (Current != null) { Current.Validate(); return; }
            Shader.Validate(); Retained?.Validate();
            if (CaptureOwner != null)
            {
                if (CaptureSelection?.Source != Source || CaptureSelection.Contracts.Length != 1
                    || !ReferenceEquals(CaptureOwner.Prepared.Shader, Shader.PreparedShader.CaptureRole))
                    throw new NotSupportedException("Prepared stock capture lost its exact resolved source family.");
                CaptureOwner.ValidateSourceMaterial(CaptureSelection.Contracts[0], Source);
            }
            if (Shader.PreparedShader.NativeRole != null)
            {
                if (NativeContract?.NativeAuthoredCamera == null || !ReferenceEquals(NativeContract.Report, Shader.Report))
                    throw new NotSupportedException("A native sole-camera stock use lost its complete exact Material/input authority.");
                NativeContract.NativeAuthoredCamera.Validate(NativeContract, Source);
            }
            CaptureOrdinaryDispatch?.ValidateSource();
            if (!Source || Source.shader != Shader.OriginalShader || Source.enableInstancing && CaptureOrdinaryDispatch == null
                    && (Shader.PreparedShader.NativeScene || !Shader.PreparedShader.RequiresStaticCopy)
                || Source.IsKeywordEnabled("INSTANCING_ON") || Source.IsKeywordEnabled("PROCEDURAL_INSTANCING_ON")
                || Source.IsKeywordEnabled("DOTS_INSTANCING_ON")
                || Source.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO") || Source.IsKeywordEnabled("STEREO_MULTIVIEW_ON")
                || Source.IsKeywordEnabled("STEREO_INSTANCING_ON")
                || Source.renderQueue < UnityEngine.Rendering.RenderQueueRange.opaque.lowerBound
                || Source.renderQueue > UnityEngine.Rendering.RenderQueueRange.transparent.upperBound)
                throw new NotSupportedException("Retained stock requires the exact non-object-instanced source Material in a stock color queue without forced object or original stereo selectors.");
            if (RequiresCameraImage)
            {
                if (Source.renderQueue <= UnityEngine.Rendering.RenderQueueRange.opaque.upperBound || Source.renderQueue != CameraImageQueue)
                    throw new NotSupportedException("A retained camera image requires its admitted transparent queue after opaque rendering.");
            }
            if (Shader.PreparedShader.AddressedMaterialIds != null)
            {
                NativeAssociation?.Validate();
                StockAssociation?.Validate();
                SceneCopy?.Validate();
            }
            if (Shader.PreparedShader.NativeHdrTexture is { } input && (!nativeHdr || Source.GetTexture(input.Name) != nativeHdr))
                throw new NotSupportedException("Native HDR texture identity changed. Register the original material again.");
            foreach (string name in bufferNames)
                if (!Source.GetConstantBuffer(name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Retained stock cannot replace a source native constant-buffer override: " + name);
        }
    }
}
