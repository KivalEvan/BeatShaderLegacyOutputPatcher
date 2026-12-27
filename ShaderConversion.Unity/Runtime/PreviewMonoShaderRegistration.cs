using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Reversible controlled-preview renderer state with a deferred native-resource release receipt.</summary>
    public sealed partial class PreviewMonoShaderRegistration : IDisposable
    {
        internal sealed class DeferredInactiveNullRenderer
        {
            internal readonly Renderer Renderer;
            private readonly GameObject root;
            private readonly MeshFilter filter;
            private readonly Mesh mesh;
            private readonly ParticleSystemRenderer particleRenderer;
            private readonly ParticleSystem particle;
            private readonly ParticleSystemVertexStream[] bodyStreams, trailStreams;
            private readonly List<ParticleSystemVertexStream> currentBodyStreams, currentTrailStreams;
            private readonly PreviewMonoShaderContract[] trailContracts, capturedBodyContracts;
            private readonly bool originalGpuInstancing;
            private readonly uint originalRenderingLayerMask;
            private readonly Material[] originals;
            private readonly Shader[] shaders;
            private readonly Transform[] ancestors;
            private readonly string[] inactiveDescendantPaths;
            private readonly bool originalForceOff;
            private readonly bool sourceNull, dormantNullTrail, dormantCapturedParticle, dormantMeshCapture, originalEnabled;
            private bool PinnedDormancy => sourceNull || dormantNullTrail || HasDormantCapturedParticle;
            internal bool HasDormantCapturedParticle => dormantCapturedParticle || dormantMeshCapture;
            private string ParticleDormancyKind => dormantMeshCapture ? "mesh-capture-body" : dormantCapturedParticle ? "captured-particle" : "null-trail";
            private readonly bool[] ancestorActivity;
            private readonly bool[] materialInstancing;
            private readonly string[][] materialKeywords;
            private readonly int[] materialQueues;
            private readonly Transform rootParent;
            private readonly ParticleSystemRenderMode originalRenderMode;
            private readonly ParticleSystemRenderSpace originalAlignment;
            private readonly ParticleSystemSortMode originalSortMode;
            private readonly ParticleSystemSimulationSpace originalSimulationSpace;
            private readonly ParticleSystemScalingMode originalScalingMode;
            private readonly bool originalTrailsEnabled;
            private readonly Mesh originalParticleMesh;
            private readonly int originalParticleMeshVertices, originalParticleMeshLods, originalParticleSortingOrder;
            private readonly uint originalParticleMeshIndices;
            private readonly LightProbeUsage originalLightProbeUsage;
            private readonly ShadowCastingMode originalShadowCastingMode;
            private readonly bool originalReceiveShadows;
            private bool applied, suppressionOwned;
            private string sourceNullRejection;
            private int beforeCullValidations, lastBeforeCullFrame = -1;

            private DeferredInactiveNullRenderer(GameObject root, Renderer renderer, Material[] originals, Transform[] ancestors,
                Mesh mesh = null, ParticleSystem particle = null, PreviewMonoShaderContract[] trailContracts = null, bool sourceNull = false,
                bool dormantNullTrail = false, bool dormantCapturedParticle = false,
                PreviewMonoShaderContract[] capturedBodyContracts = null, bool dormantMeshCapture = false)
            {
                this.root = root; Renderer = renderer; this.mesh = mesh; this.sourceNull = sourceNull; this.dormantNullTrail = dormantNullTrail;
                this.dormantCapturedParticle = dormantCapturedParticle; this.capturedBodyContracts = capturedBodyContracts;
                this.dormantMeshCapture = dormantMeshCapture;
                originalEnabled = renderer.enabled; rootParent = root.transform.parent;
                ancestorActivity = ancestors.Select(ancestor => ancestor.gameObject.activeSelf).ToArray();
                if (PinnedDormancy)
                {
                    materialInstancing = originals.Select(material => material && material.enableInstancing).ToArray();
                    materialKeywords = originals.Select(material => material ? material.shaderKeywords : null).ToArray();
                    materialQueues = originals.Select(material => material ? material.renderQueue : 0).ToArray();
                }
                filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
                this.particle = particle; particleRenderer = renderer as ParticleSystemRenderer; this.trailContracts = trailContracts;
                this.originals = originals; shaders = originals.Select(material => material ? material.shader : null).ToArray();
                this.ancestors = ancestors; originalForceOff = renderer.forceRenderingOff;
                inactiveDescendantPaths = ancestors.Where(ancestor => !ancestor.gameObject.activeSelf).Select(NativeRendererPath).ToArray();
                if (particleRenderer)
                {
                    originalRenderMode = particleRenderer.renderMode; originalAlignment = particleRenderer.alignment;
                    originalSortMode = particleRenderer.sortMode; originalTrailsEnabled = particle.trails.enabled;
                    originalSimulationSpace = particle.main.simulationSpace; originalScalingMode = particle.main.scalingMode;
                    if (PinnedDormancy) originalParticleMesh = particleRenderer.mesh;
                    if (dormantMeshCapture)
                    {
                        originalParticleMeshVertices = originalParticleMesh.vertexCount;
                        originalParticleMeshIndices = originalParticleMesh.GetIndexCount(0);
                        originalParticleMeshLods = originalParticleMesh.lodCount;
                        originalParticleSortingOrder = particleRenderer.sortingOrder;
                        originalLightProbeUsage = particleRenderer.lightProbeUsage;
                        originalShadowCastingMode = particleRenderer.shadowCastingMode;
                        originalReceiveShadows = particleRenderer.receiveShadows;
                    }
                    originalGpuInstancing = particleRenderer.enableGPUInstancing;
                    originalRenderingLayerMask = particleRenderer.renderingLayerMask;
                    currentBodyStreams = new List<ParticleSystemVertexStream>(); currentTrailStreams = new List<ParticleSystemVertexStream>();
                    particleRenderer.GetActiveVertexStreams(currentBodyStreams); particleRenderer.GetActiveTrailVertexStreams(currentTrailStreams);
                    bodyStreams = currentBodyStreams.ToArray(); trailStreams = currentTrailStreams.ToArray();
                }
            }

            internal static DeferredInactiveNullRenderer CreateSourceNull(GameObject root, Renderer renderer, Material[] originals)
            {
                if (!(renderer is MeshRenderer) && !(renderer is ParticleSystemRenderer))
                    throw new NotSupportedException("Source-null dormancy supports complete static or particle renderer owners only.");
                var ancestors = new List<Transform>(); var current = renderer.transform;
                while (current && current != root.transform) { ancestors.Add(current); current = current.parent; }
                if (!current || renderer.enabled && !ancestors.Any(ancestor => !ancestor.gameObject.activeSelf))
                    throw new NotSupportedException("A source-null renderer must remain disabled or below an authored inactive descendant of its active root.");
                var particle = renderer is ParticleSystemRenderer ? renderer.GetComponent<ParticleSystem>() : null;
                if (renderer is ParticleSystemRenderer && !particle)
                    throw new NotSupportedException("A dormant source-null particle renderer requires its original ParticleSystem identity.");
                var filter = renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>() : null;
                return new DeferredInactiveNullRenderer(root, renderer, originals, ancestors.ToArray(),
                    mesh: filter ? filter.sharedMesh : null, particle: particle, sourceNull: true);
            }

            internal void ValidatePending()
            {
                ValidateUnchanged();
                if (applied || !root.activeInHierarchy || Renderer.forceRenderingOff != originalForceOff)
                    throw new NotSupportedException("Dormant source-null ownership changed before registration.");
            }

            internal static DeferredInactiveNullRenderer TryCreateStatic(GameObject root, MeshRenderer renderer, Mesh mesh, Material[] originals,
                IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports,
                IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            {
                if (!root || !root.activeInHierarchy || originals.Length < mesh.subMeshCount || !originals.Any(material => !material)
                    || originals.Any(material => material && (!material.shader || material.enableInstancing
                        || !IsViewer(material, contracts, materialPasses) && (nativeReports == null || !nativeReports.ContainsKey(material.shader)))))
                    return null;
                var ancestors = InactiveOwnedAncestors(root, renderer);
                return ancestors == null ? null : new DeferredInactiveNullRenderer(root, renderer, originals, ancestors, mesh: mesh);
            }

            internal static DeferredInactiveNullRenderer TryCreateParticle(GameObject root, ParticleSystemRenderer renderer, Material[] originals,
                IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs, bool enableNativeParticles,
                IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            {
                // None supplies no body geometry. An authored inactive emitter with a
                // genuine null trail has no active input contract; retain it under the
                // same pinned activity/profile lifetime as source-null dormancy.
                if (diagnosticInputs && enableNativeParticles && root && root.activeInHierarchy && renderer
                    && renderer.renderMode == ParticleSystemRenderMode.None && originals.Length == 2
                    && originals[0] && originals[0].shader && ReferenceEquals(originals[1], null)
                    && IsViewer(originals[0], contracts, materialPasses))
                {
                    var dormantParticle = renderer.GetComponent<ParticleSystem>();
                    var dormantAncestors = InactiveOwnedAncestors(root, renderer);
                    if (dormantParticle && dormantParticle.trails.enabled && dormantAncestors != null
                        && renderer.sharedMaterial == originals[0] && ReferenceEquals(renderer.trailMaterial, null))
                        return new DeferredInactiveNullRenderer(root, renderer, originals, dormantAncestors,
                            particle: dormantParticle, dormantNullTrail: true);
                }
                if (!diagnosticInputs || !enableNativeParticles || !root || !root.activeInHierarchy || !renderer
                    || renderer.renderMode != ParticleSystemRenderMode.Billboard || originals.Length != 2
                    || !ReferenceEquals(originals[0], null) || !originals[1] || !originals[1].shader || originals[1].enableInstancing
                    || !IsViewer(originals[1], contracts, materialPasses)) return null;
                var particle = renderer.GetComponent<ParticleSystem>();
                if (!particle || !particle.trails.enabled || !ReferenceEquals(renderer.sharedMaterial, null)
                    || renderer.trailMaterial != originals[1]) return null;
                var ancestors = InactiveOwnedAncestors(root, renderer);
                if (ancestors == null) return null;
                ValidateParticleProfile(renderer, particle);
                var trailContracts = ViewerContracts(originals[1], contracts, materialPasses).ToArray();
                if (trailContracts.Length != 1) return null;
                trailContracts[0].MaterialPassSelection?.Validate(originals[1]);
                return new DeferredInactiveNullRenderer(root, renderer, originals, ancestors, particle: particle, trailContracts: trailContracts);
            }

            internal static DeferredInactiveNullRenderer TryCreateCapturedParticle(GameObject root, ParticleSystemRenderer renderer, Material[] originals,
                IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs, bool enableNativeParticles,
                IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            {
                if (!diagnosticInputs || !enableNativeParticles || !root || !root.activeInHierarchy || !renderer
                    || renderer.renderMode != ParticleSystemRenderMode.Billboard || originals.Length != 2
                    || originals.Any(material => !material || !material.shader || !IsViewer(material, contracts, materialPasses))) return null;
                var particle = renderer.GetComponent<ParticleSystem>();
                if (!particle || !particle.trails.enabled || renderer.sharedMaterial != originals[0]
                    || renderer.trailMaterial != originals[1]) return null;
                var ancestors = InactiveOwnedAncestors(root, renderer);
                if (ancestors == null) return null;
                var body = ViewerContracts(originals[0], contracts, materialPasses).ToArray();
                var trail = ViewerContracts(originals[1], contracts, materialPasses).ToArray();
                if (body.Length == 0 || body.Any(contract => contract.Capture == null || !PreviewNativeParticleProfiles.CameraPass(contract))
                    || trail.Length != 1 || !PreviewNativeParticleProfiles.TrailOnly(trail[0])) return null;
                ValidateParticleProfile(renderer, particle);
                foreach (var contract in body) contract.MaterialPassSelection?.Validate(originals[0]);
                foreach (var contract in trail) contract.MaterialPassSelection?.Validate(originals[1]);
                // Both native geometries and the authored capture remain unserviced while
                // this authored descendant stays inactive. Pin the entire emitter; no
                // body/trail input, scheduling copy, capture or draw is created.
                return new DeferredInactiveNullRenderer(root, renderer, originals, ancestors, particle: particle,
                    trailContracts: trail, dormantCapturedParticle: true, capturedBodyContracts: body);
            }

            internal static DeferredInactiveNullRenderer TryCreateMeshCaptureBody(GameObject root, ParticleSystemRenderer renderer,
                Material[] originals, PreviewMonoShaderContract[] bodyContracts, bool diagnosticInputs, bool inheritOriginalNativeVertexInputs)
            {
                // Preserve supported inactive bodies on their existing live route. Only the
                // live capture-channel producer rejection qualifies this separate dormancy.
                if (!diagnosticInputs || !CanDeferMeshCaptureContracts(bodyContracts, inheritOriginalNativeVertexInputs)
                    || !root || !root.activeInHierarchy || !renderer || renderer.renderMode != ParticleSystemRenderMode.Mesh
                    || originals.Length < 1 || originals.Length > 2 || !originals[0] || !originals[0].shader
                    || originals.Any(material => !ReferenceEquals(material, null) && (!material || !material.shader))) return null;
                var particle = renderer.GetComponent<ParticleSystem>();
                if (!particle || particle.trails.enabled) return null;
                var ancestors = InactiveOwnedAncestors(root, renderer);
                if (ancestors == null) return null;
                var mesh = renderer.mesh;
                ValidateParticleCameraBodyProfile(renderer, particle, mesh, originals, bodyContracts, diagnosticInputs, out _, out _);
                ValidateMeshCaptureSlots(renderer, originals);
                foreach (var contract in bodyContracts) contract.MaterialPassSelection?.Validate(originals[0]);
                return new DeferredInactiveNullRenderer(root, renderer, originals, ancestors, mesh: mesh, particle: particle,
                    capturedBodyContracts: bodyContracts, dormantMeshCapture: true);
            }

            private static bool CanDeferMeshCaptureContracts(PreviewMonoShaderContract[] contracts, bool inheritOriginalNativeVertexInputs)
                => contracts != null && contracts.Length != 0
                    && contracts.All(contract => PreviewNativeParticleProfiles.CameraPass(contract)
                        && contract.Channels != null && contract.Channels.All(channel => channel >= 0 && channel <= 7)
                        && !(inheritOriginalNativeVertexInputs && contract.NativeVertexInputInheritance != null))
                    && contracts.Any(HasUnmappedParticleCaptureChannels);

            private static void ValidateMeshCaptureSlots(ParticleSystemRenderer renderer, Material[] originals)
            {
                var current = renderer.sharedMaterials;
                if (current.Length != originals.Length || current.Where((material, slot) =>
                    !PreviewNativeParticleProfiles.MatchesMaterialSlot(material, originals[slot])).Any()
                    || renderer.sharedMaterial != originals[0])
                    throw new NotSupportedException("A dormant mesh-capture body changed its complete original body/trail slots; unregister and re-register.");
                // Trails are disabled. Reading trailMaterial could instantiate an unused
                // Material; exact shared slots retain both a live owner and literal null.
            }

            private static Transform[] InactiveOwnedAncestors(GameObject root, Renderer renderer)
            {
                var ancestors = new List<Transform>();
                var current = renderer.transform;
                while (current && current != root.transform) { ancestors.Add(current); current = current.parent; }
                // The root and its outside staging ancestors do not qualify as inactive descendants.
                return !current || !ancestors.Any(ancestor => !ancestor.gameObject.activeSelf) ? null : ancestors.ToArray();
            }

            private void ValidateUnchanged()
            {
                if (!root || !Renderer || !Renderer.sharedMaterials.SequenceEqual(originals)
                    || !particleRenderer && (Renderer.GetComponent<MeshFilter>() != filter || filter && filter.sharedMesh != mesh
                        || !PinnedDormancy && !filter))
                    throw new NotSupportedException("A deferred inactive null-slot renderer changed ownership, mesh or material slots; unregister and re-register before drawing.");
                for (int index = 0; index < ancestors.Length; index++)
                    if (!ancestors[index] || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : root.transform))
                        throw new NotSupportedException("A deferred inactive null-slot renderer changed its owned ancestry; unregister and re-register before drawing.");
                for (int slot = 0; slot < originals.Length; slot++)
                    if (!ReferenceEquals(shaders[slot], null) && (!shaders[slot] || !originals[slot] || originals[slot].shader != shaders[slot] || !PinnedDormancy && originals[slot].enableInstancing))
                        throw new NotSupportedException("A deferred inactive null-slot renderer changed a non-null Material's Shader or instancing state; unregister and re-register before drawing.");
                if (PinnedDormancy)
                {
                    if (!root.activeInHierarchy || root.transform.parent != rootParent || Renderer.enabled != originalEnabled
                        || !ReferenceEquals(filter, null) && !filter || !ReferenceEquals(mesh, null) && !mesh
                        || originals.Any(material => !ReferenceEquals(material, null) && !material)
                        || ancestors.Where((ancestor, index) => ancestor.gameObject.activeSelf != ancestorActivity[index]).Any())
                        throw new NotSupportedException(sourceNull
                            ? "A dormant source-null renderer changed original activity, enabled state or root ancestry; unregister and re-register while stock draws remain suppressed."
                            : $"A dormant {ParticleDormancyKind} emitter changed original activity, enabled state or root ancestry; unregister and re-register while stock draws remain suppressed.");
                    for (int slot = 0; slot < originals.Length; slot++)
                        if (originals[slot] && (originals[slot].shader != shaders[slot]
                            || originals[slot].enableInstancing != materialInstancing[slot]
                            || originals[slot].renderQueue != materialQueues[slot]
                            || !originals[slot].shaderKeywords.SequenceEqual(materialKeywords[slot])))
                            throw new NotSupportedException(sourceNull
                                ? "A dormant source-null renderer changed a pinned Material/Shader profile; unregister and re-register."
                                : $"A dormant {ParticleDormancyKind} emitter changed a pinned Material/Shader profile; unregister and re-register.");
                }
                if (!PinnedDormancy && ancestors.All(ancestor => ancestor.gameObject.activeSelf))
                    throw new NotSupportedException("Deferred inactive null-slot renderer '" + NativeRendererPath(Renderer.transform)
                        + "' became active below its registration root; stock draws remain suppressed. Unregister and re-register before drawing; active null slots remain unsupported.");
                if (particleRenderer && PinnedDormancy)
                {
                    if (!particle || particleRenderer.GetComponent<ParticleSystem>() != particle
                        || particleRenderer.renderMode != originalRenderMode || particleRenderer.alignment != originalAlignment
                        || particleRenderer.sortMode != originalSortMode || particle.trails.enabled != originalTrailsEnabled
                        || particle.main.simulationSpace != originalSimulationSpace || particle.main.scalingMode != originalScalingMode
                        || !ReferenceEquals(originalParticleMesh, null) && !originalParticleMesh
                        || particleRenderer.mesh != originalParticleMesh || particleRenderer.enableGPUInstancing != originalGpuInstancing
                        || particleRenderer.renderingLayerMask != originalRenderingLayerMask)
                        throw new NotSupportedException(sourceNull
                            ? "A dormant source-null emitter changed its original particle profile; unregister and re-register."
                            : $"A dormant {ParticleDormancyKind} emitter changed its original particle profile; unregister and re-register.");
                    if (dormantNullTrail && (particleRenderer.sharedMaterial != originals[0]
                        || !ReferenceEquals(particleRenderer.trailMaterial, null)))
                        throw new NotSupportedException("A dormant null-trail emitter changed its exact body/trail getters; unregister and re-register.");
                    if (dormantCapturedParticle)
                    {
                        if (particleRenderer.sharedMaterial != originals[0] || particleRenderer.trailMaterial != originals[1])
                            throw new NotSupportedException("A dormant captured-particle emitter changed its exact body/trail getters; unregister and re-register.");
                        ValidateParticleProfile(particleRenderer, particle);
                        foreach (var contract in capturedBodyContracts) contract.MaterialPassSelection?.Validate(originals[0]);
                        foreach (var contract in trailContracts) contract.MaterialPassSelection?.Validate(originals[1]);
                    }
                    if (dormantMeshCapture)
                    {
                        ValidateParticleCameraBodyProfile(particleRenderer, particle, originalParticleMesh, originals, capturedBodyContracts,
                            diagnosticInputs: true, out _, out _);
                        if (particleRenderer.meshCount != 1 || originalParticleMesh.vertexCount != originalParticleMeshVertices
                            || originalParticleMesh.GetIndexCount(0) != originalParticleMeshIndices || originalParticleMesh.lodCount != originalParticleMeshLods
                            || particleRenderer.sortingOrder != originalParticleSortingOrder || particleRenderer.lightProbeUsage != originalLightProbeUsage
                            || particleRenderer.shadowCastingMode != originalShadowCastingMode || particleRenderer.receiveShadows != originalReceiveShadows)
                            throw new NotSupportedException("A dormant mesh-capture body changed its original mesh counts or camera profile; unregister and re-register.");
                        ValidateMeshCaptureSlots(particleRenderer, originals);
                        foreach (var contract in capturedBodyContracts) contract.MaterialPassSelection?.Validate(originals[0]);
                    }
                    particleRenderer.GetActiveVertexStreams(currentBodyStreams); particleRenderer.GetActiveTrailVertexStreams(currentTrailStreams);
                    if (!currentBodyStreams.SequenceEqual(bodyStreams) || !currentTrailStreams.SequenceEqual(trailStreams))
                        throw new NotSupportedException(sourceNull
                            ? "A dormant source-null emitter changed its original body or trail streams; unregister and re-register."
                            : $"A dormant {ParticleDormancyKind} emitter changed its original body or trail streams; unregister and re-register.");
                }
                else if (particleRenderer)
                {
                    if (!particle || particleRenderer.GetComponent<ParticleSystem>() != particle
                        || particleRenderer.renderMode != ParticleSystemRenderMode.Billboard || !particle.trails.enabled
                        || !ReferenceEquals(particleRenderer.sharedMaterial, null) || particleRenderer.trailMaterial != originals[1]
                        || particleRenderer.enableGPUInstancing != originalGpuInstancing || particleRenderer.renderingLayerMask != originalRenderingLayerMask)
                        throw new NotSupportedException("A deferred inactive null-body emitter changed its ParticleSystem identity, source slots, Billboard/trail mode, GPU setting or layer mask; unregister and re-register before drawing.");
                    ValidateParticleProfile(particleRenderer, particle);
                    particleRenderer.GetActiveVertexStreams(currentBodyStreams); particleRenderer.GetActiveTrailVertexStreams(currentTrailStreams);
                    if (!currentBodyStreams.SequenceEqual(bodyStreams) || !currentTrailStreams.SequenceEqual(trailStreams))
                        throw new NotSupportedException("A deferred inactive null-body emitter changed its original body or trail streams; unregister and re-register before drawing.");
                    foreach (var contract in trailContracts) contract.MaterialPassSelection?.Validate(originals[1]);
                }
            }

            internal void Apply()
            {
                ValidateUnchanged();
                if (!root.activeInHierarchy || Renderer.forceRenderingOff != originalForceOff)
                    throw new NotSupportedException("A deferred inactive null-slot renderer changed activation or visibility during registration; re-register from an active root.");
                applied = true; suppressionOwned = true; Renderer.forceRenderingOff = true;
            }

            internal void Validate(bool beforeNativeCull = false)
            {
                if (applied && (!Renderer || !Renderer.forceRenderingOff)) suppressionOwned = false;
                try
                {
                    if (sourceNullRejection != null) throw new NotSupportedException(sourceNullRejection);
                    if (!applied || !Renderer || !Renderer.forceRenderingOff)
                    {
                        suppressionOwned = false;
                        throw new NotSupportedException("A deferred dormant renderer lost owned stock-draw suppression; unregister and re-register before drawing.");
                    }
                    ValidateUnchanged();
                    if (HasDormantCapturedParticle && beforeNativeCull) { beforeCullValidations++; lastBeforeCullFrame = Time.frameCount; }
                }
                catch (NotSupportedException failure)
                {
                    if (PinnedDormancy) sourceNullRejection = failure.Message;
                    // Retire must not restore another writer's visibility value, but
                    // unsupported activation must stay suppressed before native Cull.
                    if (HasDormantCapturedParticle && applied && Renderer && !Renderer.forceRenderingOff) Renderer.forceRenderingOff = true;
                    throw;
                }
            }

            internal void Retire()
            {
                if (applied && suppressionOwned && Renderer && Renderer.forceRenderingOff) Renderer.forceRenderingOff = originalForceOff;
                suppressionOwned = false;
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
                ["RendererPath"] = Renderer ? NativeRendererPath(Renderer.transform) : null,
                ["RendererKind"] = sourceNull ? "DormantSourceNullShader" : dormantNullTrail ? "InactiveNullParticleTrail" : dormantMeshCapture ? "InactiveUnmappedMeshCaptureBody" : dormantCapturedParticle ? "InactiveCapturedParticleBodyAndTrail" : !ReferenceEquals(particleRenderer, null) ? "InactiveNullBillboardBody" : "InactiveNullStaticSlot",
                ["SourceNullShaderDeferred"] = sourceNull,
                ["DormantNullTrailDeferred"] = dormantNullTrail,
                ["DormantCapturedParticleDeferred"] = dormantCapturedParticle,
                ["DormantUnmappedMeshCaptureDeferred"] = dormantMeshCapture,
                ["CapturedParticleReportAssociated"] = HasDormantCapturedParticle,
                ["SourceNullShaderReportAssociated"] = false,
                ["SourceNullShaderRejection"] = sourceNull ? sourceNullRejection : null,
                ["DormantNullTrailRejection"] = dormantNullTrail ? sourceNullRejection : null,
                ["DormantCapturedParticleRejection"] = dormantCapturedParticle ? sourceNullRejection : null,
                ["DormantUnmappedMeshCaptureRejection"] = dormantMeshCapture ? sourceNullRejection : null,
                ["BeforeNativeCullValidations"] = beforeCullValidations,
                ["LastBeforeNativeCullFrame"] = lastBeforeCullFrame,
                ["DeferredDrawSupplied"] = false,
                ["OriginalMeshFilterId"] = filter ? filter.GetInstanceID() : 0,
                ["OriginalMeshId"] = mesh ? mesh.GetInstanceID() : 0,
                ["OriginalParticleMeshVertexCount"] = dormantMeshCapture ? (object)originalParticleMeshVertices : null,
                ["OriginalParticleMeshIndexCount"] = dormantMeshCapture ? (object)originalParticleMeshIndices : null,
                ["OriginalParticleMeshLodCount"] = dormantMeshCapture ? (object)originalParticleMeshLods : null,
                ["OriginalParticleSortingOrder"] = dormantMeshCapture ? (object)originalParticleSortingOrder : null,
                ["OriginalAncestorIds"] = ancestors.Select(ancestor => ancestor ? ancestor.GetInstanceID() : 0).ToArray(),
                ["OriginalAncestorActiveSelf"] = ancestorActivity.ToArray(),
                ["OriginalRendererEnabled"] = originalEnabled,
                ["OriginalMaterialIds"] = originals.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["OriginalShaderIds"] = shaders.Select(shader => shader ? shader.GetInstanceID() : 0).ToArray(),
                ["OriginalParticleRenderMode"] = particleRenderer ? (object)originalRenderMode.ToString() : null,
                ["OriginalParticleTrailsEnabled"] = particleRenderer ? (object)originalTrailsEnabled : null,
                ["RegistrationRootId"] = root ? root.GetInstanceID() : 0,
                ["RegistrationRootWasActive"] = true,
                ["InactiveDescendantPathsAtRegistration"] = inactiveDescendantPaths.ToArray(),
                ["OriginalForceRenderingOff"] = originalForceOff,
                ["StockDrawsSuppressed"] = applied && Renderer && Renderer.forceRenderingOff,
                ["NullMaterialSlots"] = Enumerable.Range(0, originals.Length).Where(slot => ReferenceEquals(shaders[slot], null)).ToArray(),
                ["ParticleSystemId"] = particle ? particle.GetInstanceID() : 0,
                ["OriginalGpuInstancing"] = particleRenderer ? (object)originalGpuInstancing : null,
                ["OriginalRenderingLayerMask"] = particleRenderer ? (object)originalRenderingLayerMask : null,
                ["OriginalBodyStreams"] = bodyStreams?.Select(stream => stream.ToString()).ToArray(),
                ["OriginalTrailStreams"] = trailStreams?.Select(stream => stream.ToString()).ToArray(),
                ["DeferredInputDeliveryQualified"] = false,
                ["DeferredCapturedBodyContracts"] = capturedBodyContracts?.Select(contract => new
                {
                    contract.Report.SerializedFile, contract.Report.ShaderPathId, contract.PassIndex, contract.LightMode,
                    contract.CameraCapture, Channels = contract.Channels.ToArray(),
                    UnmappedCaptureChannels = HasUnmappedParticleCaptureChannels(contract),
                    NativeDrawPrefixProved = PreviewNativeParticleProfiles.HasNativeDrawPrefix(contract)
                }).ToArray(),
                ["DeferredTrailContracts"] = trailContracts?.Select(contract => new
                {
                    contract.Report.SerializedFile, contract.Report.ShaderPathId, contract.PassIndex, contract.LightMode,
                    Channels = contract.Channels.ToArray(),
                    Buffers = contract.Buffers.Select(buffer => new { buffer.Name, buffer.Bytes,
                        Fields = buffer.Fields.Select(field => new { field.Name, field.Type, field.Offset, field.Rows, field.Components, field.Count, field.ArraySize }).ToArray() }).ToArray(),
                    Textures = contract.Textures.Select(input => new { input.Name, input.Dimension }).ToArray()
                }).ToArray(),
                ["DeferredInputPolicy"] = "No viewer binding, draw, generated geometry or typed input delivery is supplied to this dormant renderer. Native components, modules, materials, streams and Animators remain unchanged; only stock-draw suppression is owned."
            };
        }

        internal sealed class RendererState
        {
            internal Draw[] Draws = Array.Empty<Draw>();
            internal bool ScopedSourceControlGeometry;
            internal Renderer Renderer;
            internal SkinnedMeshRenderer SkinnedRenderer;
            internal SpriteRenderer SpriteRenderer;
            internal Transform RootBone;
            internal Transform[] Bones;
            internal ParticleSystemRenderer ParticleRenderer;
            internal ParticleSystem ParticleSystem;
            internal ParticleSystemVertexStream[] OriginalParticleStreams, OriginalTrailStreams;
            internal ParticleSystemRenderMode OriginalParticleRenderMode;
            internal ParticleSystemRenderSpace OriginalParticleAlignment;
            internal bool NativeTrailOnly, NativeBillboardBodyAndTrail, NativeStarNestParticles, NativeBillboard160, UnconsumedTrailBlendProbes, UnconsumedCameraBlendProbes, NativeCaptureTrail;
            internal Shader[] OriginalMaterialShaders;
            internal bool[] OriginalMaterialInstancing;
            internal string NativeCaptureTrailFailure;
            internal bool NativeCaptureTrailSuppressionLost;
            internal Transform[] OriginalParticleAncestors;
            internal int OriginalTrailSortingOrder, OriginalParticleSortingOrder;
            internal PreviewNativeSchedulingHandoff.NativeTransparentOrderOwner NativeTransparentOrder;
            internal bool InheritOriginalNativeVertexInputs;
            internal ParticleSystemSortMode OriginalCameraParticleSortMode;
            internal bool UnconsumedCameraShadows, OriginalCameraReceiveShadows;
            internal ShadowCastingMode OriginalCameraShadowCastingMode;
            internal bool UnconsumedTrailShadows, OriginalTrailReceiveShadows;
            internal ShadowCastingMode OriginalTrailShadowCastingMode;
            internal bool OriginalTrailGenerateLightingData;
            internal bool AllowTrailSortingOrder;
            internal PreviewGeneratedTrailLighting GeneratedTrailLighting;
            internal ParticleRoleOwner ParticleRoles;
            internal PreviewNativeNullableStaticOwner NullableStatic;
            internal PreparedMonoCaptureGroup MonoCaptureGroup;
            internal PreparedCurrentRendererArrayOwner CurrentPublication;
            internal int NullableInputsPreparedFrame = -1;
            internal LightProbeUsage OriginalLightProbeUsage;
            internal uint OriginalRenderingLayerMask;
            internal Material[] NativeCopies;
            internal PreviewParticlePropertyBlockGuard PropertyBlocks;
            internal PreviewRendererPropertyBlockGuard StaticPropertyBlocks;
            internal LineRenderer LineRenderer;
            internal TrailRenderer TrailRenderer;
            internal Mesh Mesh;
            internal int OriginalSubmeshCount;
            internal Material[] Originals, Retained;
            internal bool OriginalForceOff, OriginalTrailsEnabled, Applied, StaticNativeCompanions, NativeSkinnedPerDrawDiagnostic, NativeMeshParticleProbe, NativeParticleCameraPasses, NativeMaterialGlobalsProbe, OriginalGpuInstancing;
            internal bool NativeSkinnedGeometryStage, SkinnedGeometrySuppressionLost;
            internal string SkinnedGeometryFailure;
            internal bool SkinnedGeometryRootBoneWasLive;
            internal bool[] SkinnedGeometryBonesWereLive;
            internal bool PreparedNativeAuthoredSkinnedOwner;
            internal Bounds PreparedSkinnedLocalBounds;
            internal SkinQuality PreparedSkinnedQuality;
            internal bool PreparedSkinnedUpdateWhenOffscreen, PreparedSkinnedMotionVectors;
            internal bool EmptyMeshAtRegistration;
            internal int[] Routed;
        }
        internal sealed class Draw
        {
            internal PreparedRegistrationValidation PreparedValidation;
            internal bool RequiresStructuralValidation => Bindings?.RequiresStructuralValidation ?? PreparedValidation?.RequiresStructuralValidation ?? true;
            internal RendererState State;
            internal int Slot, Submesh, SourceCrc;
            internal bool MissingColorAtRegistration, MissingTexCoord0AtRegistration, MissingTexCoord1AtRegistration, MissingTexCoord2AtRegistration, MissingTexCoord3AtRegistration;
            internal Matrix4x4 UploadedTransform;
            internal Matrix4x4? UploadedRendererInverse;
            internal PreviewMonoBindings Bindings;
            internal PreviewMonoShaderContract[] NullablePassContracts;
            internal IReadOnlyDictionary<string, object> NativeMeshParticleStreamInputs;
            internal PreviewNativeSpriteInputs NativeSpriteInputs;
            internal PreviewNativeLineInputs NativeLineInputs;
            internal PreviewNativeTrailInputs NativeTrailInputs;
            internal PreviewNativeStaticMeshInputs NativeStaticMeshInputs;
            internal Material NativeSource;
            internal Shader NativeShader;
            internal ShaderConversionReport NativeReport;
            internal PreviewNativeStaticCompanionSelection NativeCompanionSelection;
            internal string NativeLightMode;
            internal int LastQueuedFrame = -1, QueueCount;
            internal Draw[] OriginalSpiInstanceMembers;
            internal bool OriginalSpiInstanceFollower;
            internal Bounds SubmissionBounds
            {
                get
                {
                    var bounds = Renderer.bounds;
                    if (OriginalSpiInstanceMembers != null)
                        for (int index = 1; index < OriginalSpiInstanceMembers.Length; index++)
                            bounds.Encapsulate(OriginalSpiInstanceMembers[index].Renderer.bounds);
                    return bounds;
                }
            }
            internal Renderer Renderer => State.Renderer;
            internal bool NativeParticle => State.ParticleRenderer && !State.NativeMeshParticleProbe && !State.NativeParticleCameraPasses;
            internal bool NativeParticleCameraPass => State.NativeParticleCameraPasses;
            internal bool NativeNullableStatic => State.NullableStatic != null;
            internal bool NativeParticleRole => Bindings?.Contract.ParticleRole != null && !NativeNullableStatic;
            internal bool NativeMeshParticle => State.NativeMeshParticleProbe;
            internal bool NativeSkinned => State.SkinnedRenderer;
            internal bool NativeSprite => State.SpriteRenderer;
            internal bool NativeLine => State.LineRenderer;
            internal bool NativeTrail => State.TrailRenderer;
            internal bool NativeStaticRenderer => Bindings?.NativeStaticRendererDraw == true;
            internal PreviewCurrentUrpForwardDepthVisibility CurrentForwardDepthVisibility;
            internal bool NativeReflection => Bindings?.NativeReflectionInputs != null;
            internal bool NativeStaticCompanion => State.StaticNativeCompanions && NativeSource;
            internal Material Source => Bindings?.Source ?? NativeSource;
            internal Material Material => Bindings?.Copy ?? NativeSource;
            internal string LightMode => Bindings?.Contract.PreparedMonoCaptureSlot != null
                ? Bindings.Contract.PreparedMonoCaptureSlot.SourceLightModes[0]
                : NativeParticleRole ? Bindings.Contract.LightMode : Bindings?.Contract.NativeLightMode ?? NativeLightMode;
            internal int PassIndex => Bindings?.NativePassIndex ?? 0;
            private bool VisibleOwner(Camera camera) => Renderer && Renderer.enabled && Renderer.gameObject.activeInHierarchy
                && (!State.OriginalForceOff || CurrentForwardDepthVisibility?.IsCurrent == true) && (camera.cullingMask & (1 << Renderer.gameObject.layer)) != 0;
            internal bool Visible(Camera camera)
            {
                bool visible = VisibleOwner(camera);
                if (OriginalSpiInstanceMembers != null)
                    foreach (var member in OriginalSpiInstanceMembers)
                        if (member.VisibleOwner(camera) != visible)
                            throw new NotSupportedException("Original-SPI count2 requires identical current owner visibility; re-register separate owned batches.");
                return visible;
            }
        }
        private readonly PreviewMonoShaderRuntime owner;
        private GameObject registeredRoot;
        private PreviewIgnoredTextRendererRegistration ignoredTextOwners;
        internal bool HasIgnoredTextOwners => ignoredTextOwners != null;
        internal bool OwnsIgnoredText(Renderer renderer) => ignoredTextOwners?.ContainsRenderer(renderer) == true;
        private readonly List<RendererState> states = new List<RendererState>();
        private readonly List<Draw> draws = new List<Draw>();
        private readonly List<PreviewMonoBindings> bindings = new List<PreviewMonoBindings>();
        internal void ReleaseBuffersOnQuit()
        {
            foreach (var binding in bindings) binding.ReleaseBuffersOnQuit();
        }
        private readonly List<MeshRenderer> noMeshRenderers = new List<MeshRenderer>();
        private readonly HashSet<SpriteRenderer> sourceNullSprites = new HashSet<SpriteRenderer>();
        private readonly Dictionary<MeshRenderer, Mesh> emptyMeshRenderers = new Dictionary<MeshRenderer, Mesh>();
        private readonly List<DeferredInactiveNullRenderer> deferredInactiveNullRenderers = new List<DeferredInactiveNullRenderer>();
        private readonly List<PreviewDormantLineRenderer> dormantLineRenderers = new List<PreviewDormantLineRenderer>();
        private readonly List<PreviewDormantStaticRenderer> dormantStaticRenderers = new List<PreviewDormantStaticRenderer>();
        private static readonly string[] StarNestParticlePassModes = { "ForwardBase", "ForwardAdd", "PrepassBase", "PrepassFinal", "Deferred", "Meta" };
        private bool disposed;
        private bool diagnosticInputs;
        private string error;
        private int boundFrames;
        private PreviewNativeLegacyTrailHandoff nativeLegacyTrails;
        private PreviewNonParticipatingShaderInputs nonParticipatingInputs;
        private IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedNativeCompanions;
        internal PreviewMonoShaderRegistration(PreviewMonoShaderRuntime owner) { this.owner = owner; }
        internal IEnumerable<Draw> Draws => IsQuarantinedSharedCurrentForward || preparedViewDraining ? Enumerable.Empty<Draw>() : draws;
        internal List<Draw> ActiveDraws => IsQuarantinedSharedCurrentForward || preparedViewDraining ? null : draws;
        internal bool HasDraws => draws.Count != 0;
        internal bool DeferChecksWhileInactive { private get; set; }
        internal bool IsDormantPrewarmedCapture => DeferChecksWhileInactive && registeredRoot && !registeredRoot.activeInHierarchy;
        private PreparedRegistrationValidation preparedValidation;
        internal bool RequiresStructuralValidation => preparedValidation?.RequiresStructuralValidation ?? true;
        internal void SetPreparedValidationState(PreparedRegistrationValidation state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (preparedValidation != null && !ReferenceEquals(preparedValidation, state))
                throw new InvalidOperationException("A prepared registration cannot change its structural approval owner.");
            if (preparedValidation == null)
            {
                preparedValidation = state;
                state.Changed += owner.RefreshPreparedValidationPolicy;
            }
            foreach (var binding in bindings) binding.SetPreparedValidationState(state);
            foreach (var draw in draws) draw.PreparedValidation = state;
            owner.RefreshPreparedValidationPolicy();
        }
        internal void DetachPreparedValidationState()
        {
            if (preparedValidation != null) preparedValidation.Changed -= owner.RefreshPreparedValidationPolicy;
        }
        internal void InvalidatePreparedValidation() => preparedValidation?.BeginRetirement();
        internal void ValidatePreparedAdmission()
        {
            Validate();
            var structural = bindings.Select(binding => binding.CurrentForwardInputs)
                .Where(input => input?.UsesUnshadowedCurrentInputs == true).Distinct().ToArray();
            if (structural.Length == 0 && nativeAuthoredShadowGuards.Count == 0) return;
            var lights = OriginalShadowDemandScope.SnapshotActiveSceneLights();
            foreach (var input in structural) input.ValidateStructuralAdmission(owner.TargetCamera, lights);
            foreach (var guard in nativeAuthoredShadowGuards.Values)
                if (guard.Active) guard.BeforeCull(owner.TargetCamera, lights);
        }
        internal bool HasDeferredInactiveNullRenderers => deferredInactiveNullRenderers.Count != 0;
        internal bool HasDormantLineRenderers => dormantLineRenderers.Count != 0;
        internal bool HasDormantStaticRenderers => dormantStaticRenderers.Count != 0;
        internal bool HasSourceNullSprites => sourceNullSprites.Count != 0;
        internal bool OwnsSourceNullSprite(GameObject root, SpriteRenderer renderer)
            => !disposed && root == registeredRoot && sourceNullSprites.Contains(renderer);
        internal bool HasNativeLegacyTrails => nativeLegacyTrails != null;
        internal bool OwnsNativeLegacyTrails(GameObject root, PreviewNativeLegacyTrailHandoff handoff)
            => !disposed && registeredRoot == root && nativeLegacyTrails == handoff;
        internal void RequireSelectedNativeSchedulingDraws(IReadOnlyDictionary<Material, PreviewMaterialPassSet> selected)
        {
            if (selected == null) return;
            foreach (var pair in selected)
                foreach (var contract in pair.Value.Contracts.Where(contract => contract.NativeScheduling != null))
                {
                    bool found = contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                        ? draws.Any(draw => draw.NativeParticle && draw.State.NativeBillboardBodyAndTrail && draw.Slot <= 1 && draw.Source == pair.Key
                            && ReferenceEquals(draw.Bindings.Contract, contract))
                        : draws.Any(draw => draw.NativeParticle && draw.State.NativeTrailOnly && draw.Slot == 1 && draw.Source == pair.Key
                            && ReferenceEquals(draw.Bindings.Contract, contract));
                    if (!found) throw new NotSupportedException("A selected private native-particle profile produced no owned draw; original Material keys must survive the runtime handoff.");
                }
        }
        internal void RequireSelectedNativeSpriteDraws(IReadOnlyDictionary<Material, PreviewMaterialPassSet> selected)
        {
            if (selected == null) return;
            foreach (var pair in selected.Where(pair => pair.Value.HasNativeSpriteFeatureProfile))
            {
                bool found = false;
                foreach (var renderer in registeredRoot.GetComponentsInChildren<Renderer>(true))
                {
                    var materials = renderer.sharedMaterials;
                    if (!materials.Contains(pair.Key)) continue;
                    found = true;
                    if (renderer is SpriteRenderer sprite && sourceNullSprites.Contains(sprite)
                        && nonParticipatingInputs?.OwnsSourceNullSprite(sprite) == true) continue;
                    if (!(renderer is SpriteRenderer) || materials.Length != 1 || materials[0] != pair.Key
                        || !draws.Any(draw => draw.Renderer == renderer && draw.NativeSprite && draw.NativeSpriteInputs != null
                            && draw.Slot == 0 && draw.Source == pair.Key
                            && ReferenceEquals(draw.Bindings?.Contract, pair.Value.Contracts[0])))
                        throw new NotSupportedException("A selected Sprite normal profile produced no owned native Sprite draw; preserve its exact original Material slot.");
                }
                if (!found) throw new NotSupportedException("A selected Sprite normal profile has no exact original renderer owner.");
            }
        }
        internal void RequireNativeSchedulingTrail(GameObject root, ParticleSystemRenderer renderer, ParticleSystem particle,
            Material body, Material trail, PreviewMonoShaderContract contract)
        {
            var matching = draws.Where(draw => draw.Renderer == renderer && draw.Slot == 1 && draw.NativeParticle && draw.State.NativeTrailOnly
                && draw.Source == trail && ReferenceEquals(draw.Bindings?.Contract, contract)).ToArray();
            if (disposed || registeredRoot != root || matching.Length != 1 || !matching[0].State.Applied
                || matching[0].State.ParticleSystem != particle || matching[0].State.Originals.Length != 2
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(matching[0].State.Originals[0], body) || matching[0].State.Originals[1] != trail
                || !PreviewNativeParticleProfiles.MatchesMaterialSlots(renderer.sharedMaterials, new[] { body, matching[0].Material }, trailsEnabled: true)
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(renderer.sharedMaterial, body) || renderer.trailMaterial != matching[0].Material
                || !OwnsNativeSchedulingUse(renderer, 1, matching[0].Material))
                throw new NotSupportedException("A selected private native-trail handoff did not obtain its exact applied owned trail draw; dispose both runtime registrations.");
        }
        internal void RequireNativeSchedulingBillboardBodyAndTrail(GameObject root, ParticleSystemRenderer renderer,
            ParticleSystem particle, Material body, Material trail, PreviewMonoShaderContract bodyContract,
            PreviewMonoShaderContract trailContract)
        {
            var matching = draws.Where(draw => draw.Renderer == renderer && draw.NativeParticle
                && draw.State.NativeBillboardBodyAndTrail && (draw.Slot == 0 || draw.Slot == 1)).ToArray();
            if (disposed || registeredRoot != root || matching.Length != 2
                || !matching.Any(draw => draw.Bindings.Contract.NativeScheduling != null)
                || !matching.Any(draw => draw.Slot == 0 && draw.Source == body && ReferenceEquals(draw.Bindings?.Contract, bodyContract))
                || !matching.Any(draw => draw.Slot == 1 && draw.Source == trail && ReferenceEquals(draw.Bindings?.Contract, trailContract))
                || matching.Any(draw => !draw.State.Applied || draw.State.ParticleSystem != particle
                    || !PreviewNativeParticleProfiles.BillboardBodyTrailSlot(draw.Bindings.Contract))
                || !PreviewNativeParticleProfiles.MatchesMaterialSlots(renderer.sharedMaterials,
                    new[] { matching.Single(draw => draw.Slot == 0).Material, matching.Single(draw => draw.Slot == 1).Material }, trailsEnabled: true)
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(renderer.sharedMaterial, matching.Single(draw => draw.Slot == 0).Material)
                || renderer.trailMaterial != matching.Single(draw => draw.Slot == 1).Material
                || matching.Where(draw => draw.Bindings.Contract.NativeScheduling != null)
                    .Any(draw => !OwnsNativeSchedulingUse(renderer, draw.Slot, draw.Material)))
                throw new NotSupportedException("A selected Billboard body-and-trail handoff did not obtain exactly two applied slot-owned draws; dispose both runtime registrations.");
        }
        internal void RequireNativeTransparentOrder(GameObject root, PreviewNativeSchedulingHandoff.NativeTransparentOrderOwner owner)
        {
            var state = states.SingleOrDefault(value => value.NativeTransparentOrder == owner);
            if (disposed || root != registeredRoot || state == null)
                throw new NotSupportedException("Native transparent order has no exact applied Billboard registration.");
            ValidateNativeTransparentOrder(state);
        }

        private void ValidateNativeTransparentOrder(RendererState state)
        {
            if (state.NativeTransparentOrder == null) return;
            try
            {
                state.NativeTransparentOrder.ValidateCopies(state.NativeCopies);
                if (!state.Applied || !registeredRoot || !state.Renderer || state.NativeTransparentOrder.Renderer != state.Renderer
                    || !state.NativeBillboardBodyAndTrail || state.NativeTrailOnly || state.NativeCaptureTrail || state.NativeParticleCameraPasses
                    || state.Renderer.transform != registeredRoot.transform && !state.Renderer.transform.IsChildOf(registeredRoot.transform)
                    || !MaterialSlotsMatch(state, state.Renderer.sharedMaterials, state.NativeCopies)
                    || state.ParticleRenderer.GetComponent<ParticleSystem>() != state.ParticleSystem
                    || !state.ParticleSystem.trails.enabled || state.ParticleRenderer.renderMode != ParticleSystemRenderMode.Billboard
                    || state.Renderer.forceRenderingOff != state.OriginalForceOff
                    || state.Renderer.renderingLayerMask != (state.OriginalRenderingLayerMask | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask)
                    || state.Draws.Length != 2 || state.Draws.Any(draw => !draw.NativeParticle || draw.NativeParticleRole)
                    || !state.Draws.Select(draw => draw.Slot).OrderBy(slot => slot).SequenceEqual(new[] { 0, 1 }))
                    throw new NotSupportedException("Native transparent order lost its applied root, complete pair, visibility or RendererList owner.");
                ValidateParticleProfile(state.ParticleRenderer, state.ParticleSystem, nativeTransparentOrder: true);
                state.PropertyBlocks.Validate(state.ParticleRenderer);
            }
            catch (NotSupportedException error) { state.NativeTransparentOrder.Reject(error.Message); }
        }

        internal bool OwnsDormantSourceNull(GameObject root, DeferredInactiveNullRenderer[] entries)
            => !disposed && registeredRoot == root && entries.All(entry => deferredInactiveNullRenderers.Contains(entry));
        internal Material RequireNonParticipatingBody(GameObject root, ParticleSystemRenderer renderer, ParticleSystem particle, Material[] originals, Shader shader)
        {
            var owner = states.SingleOrDefault(state => state.Renderer == renderer);
            if (!disposed && registeredRoot == root && owner == null && nativeLegacyTrails?.Owns(renderer) == true)
            {
                nativeLegacyTrails.RequireRegistration(this);
                if (!renderer || renderer.GetComponent<ParticleSystem>() != particle || originals.Length != 2
                    || !renderer.sharedMaterials.SequenceEqual(originals) || !originals[0] || originals[0].shader != shader)
                    throw new NotSupportedException("A deferred body0 changed its complete existing native legacy trail owner.");
                return originals[1];
            }
            if (disposed || registeredRoot != root || owner == null || !owner.Applied || owner.ParticleSystem != particle
                || !owner.NativeTrailOnly || owner.NativeCaptureTrail || owner.Originals.Length != 2 || owner.NativeCopies.Length != 2
                || !owner.Originals.SequenceEqual(originals) || owner.NativeCopies[0] != originals[0] || !originals[0] || originals[0].shader != shader
                || !owner.Routed.SequenceEqual(new[] { 1 }) || !draws.Any(draw => draw.State == owner && draw.NativeParticle && draw.Slot == 1))
                throw new NotSupportedException("A deferred native body0 lacks its exact complete existing None-mode trail registration.");
            return owner.NativeCopies[1];
        }

        internal bool HasNativeScheduling => draws.Exists(static draw => draw.Bindings?.Contract.NativeScheduling != null || draw.NativeParticleRole);
        internal bool OwnsNativeSchedulingUse(Renderer renderer, int slot, Material material)
            => !disposed && registeredRoot && renderer && (renderer.transform == registeredRoot.transform || renderer.transform.IsChildOf(registeredRoot.transform))
                && draws.Any(draw => draw.Renderer == renderer && draw.Slot == slot && draw.NativeParticle
                    && draw.State.ParticleSystem && renderer.GetComponent<ParticleSystem>() == draw.State.ParticleSystem
                    && draw.State.ParticleSystem.trails.enabled && draw.Bindings?.Contract.NativeScheduling != null
                    && material.shader == draw.Bindings.Contract.NativeSchedulingShader && (material == draw.Source || material == draw.Material)
                    && (draw.Bindings.Contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                        ? slot == 1 && draw.State.NativeTrailOnly && draw.State.ParticleRenderer.renderMode == ParticleSystemRenderMode.None
                        : draw.Bindings.Contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                            && (slot == 0 || slot == 1) && draw.State.NativeBillboardBodyAndTrail
                            && draw.State.ParticleRenderer.renderMode == ParticleSystemRenderMode.Billboard));
        internal bool HasNativeReflection => draws.Exists(static draw => draw.NativeReflection);
        internal bool HasNativeParticles => states.Exists(static state => state.ParticleRenderer && !state.NativeMeshParticleProbe && !state.NativeParticleCameraPasses)
            || draws.Exists(static draw => draw.NativeParticleRole);
        internal void CollectNativeReservationOwners(HashSet<Renderer> owners)
        {
            foreach (var state in states)
                if (state.ParticleRenderer && !state.NativeMeshParticleProbe && !state.NativeParticleCameraPasses)
                    owners.Add(state.Renderer);
            foreach (var draw in draws)
            {
                if (draw.NativeParticleRole) owners.Add(draw.Renderer);
                var helper = draw.Bindings?.NativeReflectionInputs?.Renderer;
                if (helper) owners.Add(helper);
            }
        }
        internal bool VisibleTo(Camera camera) => draws.Any(d => d.Visible(camera)) || nativeLegacyTrails?.VisibleTo(camera) == true;
        internal bool Contains(Renderer renderer)
        {
            foreach (var draw in draws)
                if (draw.Bindings?.NativeReflectionInputs?.Renderer == renderer) return true;
            if (renderer is SpriteRenderer sprite && sourceNullSprites.Contains(sprite)) return true;
            foreach (var particle in noGeometryParticles)
                if (particle.Renderer == renderer) return true;
            foreach (var source in meshlessStaticSources)
                if (source.Renderer == renderer) return true;
            foreach (var state in states)
                if (state.Renderer == renderer) return true;
            foreach (var deferred in deferredInactiveNullRenderers)
                if (deferred.Renderer == renderer) return true;
            foreach (var deferred in dormantLineRenderers)
                if (deferred.Renderer == renderer) return true;
            foreach (var deferred in dormantStaticRenderers)
                if (deferred.Renderer == renderer) return true;
            return nativeLegacyTrails?.Owns(renderer) == true;
        }
        /// <summary>True after the latest complete camera execution; this is CPU scheduling evidence only.</summary>
        public bool IsReady => !disposed && !preparedViewDraining && !IsQuarantinedSharedCurrentForward && (draws.Count == 0 && deferredInactiveNullRenderers.Count == 0 && dormantLineRenderers.Count == 0 && dormantStaticRenderers.Count == 0 && sourceNullSprites.Count == 0 && nativeLegacyTrails == null || owner.Ready) && error == null;
        internal bool HasFreshCompletedSharedSchedulingFrame => IsSharedCurrentForward && !disposed && !IsQuarantinedSharedCurrentForward
            && error == null && boundFrames > 0 && owner.HasFreshCompletedSchedulingFrame;
        /// <summary>Actual suspension/ownership error, or null while awaiting the first frame or after successful camera scheduling.</summary>
        public string Error => disposed ? "Registration disposed; keep borrowed assets until IsReleased." : error;
        /// <summary>Number of private renderer/material binding copies, without claiming unchanged slots converted.</summary>
        public int AppliedMaterialCount => bindings.Count;
        /// <summary>Complete camera execution count observed for this registration, including a culled/empty draw list.</summary>
        public int BoundFrameCount => boundFrames;
        /// <summary>Number of original renderers with controlled converted viewer draws.</summary>
        public int LegacyPassRendererCount => states.Count;
        /// <summary>True after Dispose and later-frame private user destruction/constant-buffer disposal. The caller may then release borrowed source ownership.</summary>
        public bool IsReleased => CompletePreparedMonoRelease(disposed && meshlessStaticSources.All(source => source.Retired) && bindings.All(b => b.IsReleased) && retainedMonoShadows.All(shadow => shadow.IsReleased) && states.All(state => state.GeneratedTrailLighting == null || state.GeneratedTrailLighting.IsReleased));

        internal void Prepare(GameObject root, Renderer[] candidates, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs, bool enableNativeParticles, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionReports, bool enableNativeStaticCompanions, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, bool enableDiagnosticNativeSkinnedPerDraw = false, bool enableNativeMeshParticleProbe = false, PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null, bool enableNativeCaptureTrails = false, bool enableGeneratedTrailLighting = false, IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedNativeCompanions = null, PreviewNativeSchedulingHandoff nativeSchedulingHandoff = null, bool inheritOriginalNativeVertexInputs = false, PreviewNonParticipatingShaderInputs nonParticipatingInputs = null, PreviewIgnoredTextRendererRegistration ignoredTextOwners = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles = null,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> nullableStaticSlots = null,
            Tuple<MeshRenderer, int> sourceControlGeometrySlot = null, IReadOnlyCollection<Renderer> preparedCurrentRenderers = null,
            IReadOnlyDictionary<Renderer, PreparedCurrentRendererArrayOwner> preparedPublishedArrays = null,
            IReadOnlyDictionary<Renderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> preparedCaptureArrays = null)
        {
            registeredRoot = root;
            this.ignoredTextOwners = ignoredTextOwners;
            ignoredTextOwners?.ValidateForRoot(root);
            this.diagnosticInputs = diagnosticInputs;
            this.nonParticipatingInputs = nonParticipatingInputs;
            this.verifiedNativeCompanions = verifiedNativeCompanions;
            this.nativeLegacyTrails = nativeLegacyTrails; nativeLegacyTrails?.Claim(root, this);
            foreach (var candidate in candidates)
            {
                if (nativeLegacyTrails?.Owns(candidate) == true) continue;
                if (nonParticipatingInputs?.OwnsSourceNullSprite(candidate) == true)
                {
                    sourceNullSprites.Add((SpriteRenderer)candidate); continue;
                }
                if (dormantSourceNullHandoff?.ContainsRenderer(candidate) == true)
                {
                    deferredInactiveNullRenderers.Add(dormantSourceNullHandoff.Entries.Single(entry => entry.Renderer == candidate));
                    continue;
                }
                var originals = candidate.sharedMaterials;
                if (preparedPublishedArrays?.TryGetValue(candidate, out var publication) == true)
                {
                    PreparePublishedCurrentArray(publication, diagnosticInputs); continue;
                }
                if (sourceControlGeometrySlot != null)
                {
                    PrepareSourceControlGeometryScope(candidate, originals, sourceControlGeometrySlot, materialPasses, diagnosticInputs);
                    continue;
                }
                if (preparedCaptureArrays?.TryGetValue(candidate, out var nullableSlots) == true
                    || candidate is MeshRenderer nullableRenderer && nullableStaticSlots?.TryGetValue(nullableRenderer, out nullableSlots) == true)
                {
                    PrepareNullableStatic(candidate, originals, nullableSlots, diagnosticInputs); continue;
                }
                if (candidate is ParticleSystemRenderer roleRenderer && particleRoles?.TryGetValue(roleRenderer, out var roles) == true)
                {
                    if (!diagnosticInputs || !enableNativeParticles) throw new NotSupportedException("Native particle roles require explicit diagnostic registration.");
                    PrepareParticleRoles(roleRenderer, originals, roles); continue;
                }
                if (enableNativeParticles && diagnosticInputs && candidate is ParticleSystemRenderer noGeometryRenderer
                    && noGeometryRenderer.renderMode == ParticleSystemRenderMode.None
                    && noGeometryRenderer.GetComponent<ParticleSystem>() is ParticleSystem noGeometrySystem && !noGeometrySystem.trails.enabled)
                {
                    noGeometryParticles.Add(new NoGeometryParticleOwner(root, noGeometryRenderer, originals)); continue;
                }
                var candidateMaterialPasses = materialPasses;
                if (materialPasses != null && materialPasses.Values.Any(passes => passes.Contracts.Any(contract => contract.NativeScheduling != null)))
                {
                    var schedulingParticle = candidate as ParticleSystemRenderer;
                    var schedulingEmitter = schedulingParticle ? schedulingParticle.GetComponent<ParticleSystem>() : null;
                    bool nativeTrail = schedulingParticle && schedulingEmitter && schedulingParticle.renderMode == ParticleSystemRenderMode.None && schedulingEmitter.trails.enabled && originals.Length == 2;
                    bool billboardPair = schedulingParticle && schedulingEmitter && schedulingParticle.renderMode == ParticleSystemRenderMode.Billboard
                        && schedulingEmitter.trails.enabled && originals.Length == 2;
                    bool nativeCameraBody = enableNativeParticles && diagnosticInputs && !enableNativeMeshParticleProbe
                        && schedulingParticle && schedulingEmitter && !schedulingEmitter.trails.enabled
                        && originals.Length >= 1 && originals.Length <= 2;
                    candidateMaterialPasses = PreviewNativeParticleMaterialRouting.Select(materialPasses, originals, nativeTrail, billboardPair,
                        nativeSchedulingHandoff == null ? (Func<int, Material, bool>)null
                            : (slot, material) => nativeSchedulingHandoff.OwnsBillboardBodyAndTrail(candidate, slot, material), nativeCameraBody);
                    if (!(candidate is TrailRenderer))
                        candidateMaterialPasses = candidateMaterialPasses.Where(pair => pair.Value.Contracts.All(contract => contract.NativeTrailMaterialOwner == null))
                            .ToDictionary(pair => pair.Key, pair => pair.Value);
                }
                if (!(candidate is LineRenderer) && candidateMaterialPasses != null
                    && candidateMaterialPasses.Values.Any(passes => passes.Contracts.Any(contract => contract.NativeInheritedLineMaterialOwner != null)))
                    candidateMaterialPasses = candidateMaterialPasses.Where(pair => pair.Value.Contracts.All(contract => contract.NativeInheritedLineMaterialOwner == null))
                        .ToDictionary(pair => pair.Key, pair => pair.Value);
                var bodyRenderer = candidate as ParticleSystemRenderer;
                bool dormantBillboardTrail = bodyRenderer && PreviewNativeParticleProfiles.HasDormantBillboardTrail(bodyRenderer,
                    bodyRenderer.GetComponent<ParticleSystem>(), originals);
                var routed = Enumerable.Range(0, originals.Length).Where(i => (!dormantBillboardTrail || i == 0)
                    && originals[i] && originals[i].shader && IsViewer(originals[i], contracts, candidateMaterialPasses)).ToArray();
                if (routed.Length == 0) continue;
                if (!(candidate is MeshRenderer))
                {
                    var geometry = routed.SelectMany(slot => ViewerContracts(originals[slot], contracts, candidateMaterialPasses))
                        .Where(contract => contract.TriangleGeometryStage).ToArray();
                    if (geometry.Length != 0 && (!(candidate is SkinnedMeshRenderer) || nativeCompanionReports == null
                        || !enableDiagnosticNativeSkinnedPerDraw || !geometry.All(CanUseNativeSkinnedGeometryStage)))
                        throw new NotSupportedException("Qualified geometry-stage preview requires the original triangle MeshRenderer route.");
                }
                if (candidate is LineRenderer dormantLine && originals.Length == 1
                    && ViewerContracts(originals[0], contracts, candidateMaterialPasses).Any(contract => !PreviewNativeLineInputs.HasLayout(contract)))
                {
                    var deferred = PreviewDormantLineRenderer.TryCreate(root, dormantLine, originals, diagnosticInputs);
                    if (deferred != null) { dormantLineRenderers.Add(deferred); continue; }
                }
                if (!(candidate is MeshRenderer) && routed.Any(slot => ViewerContracts(originals[slot], contracts, candidateMaterialPasses)
                    .Any(contract => contract.RequiresNativeGlobalArrayProvider)))
                    throw new NotSupportedException("Native external arrays are restricted to the verified static MeshRenderer route.");
                var bodyContracts = originals[0] && IsViewer(originals[0], contracts, candidateMaterialPasses)
                    ? ViewerContracts(originals[0], contracts, candidateMaterialPasses).ToArray() : Array.Empty<PreviewMonoShaderContract>();
                bool nativeParticleCameraBody = enableNativeParticles && diagnosticInputs && candidate is ParticleSystemRenderer cameraBodyRenderer
                    && !enableNativeMeshParticleProbe && cameraBodyRenderer.GetComponent<ParticleSystem>() is ParticleSystem bodyParticle
                    && !bodyParticle.trails.enabled && bodyContracts.Length != 0 && bodyContracts.All(PreviewNativeParticleProfiles.CameraPass);
                var emitterRenderer = candidate as ParticleSystemRenderer;
                var emitter = emitterRenderer ? emitterRenderer.GetComponent<ParticleSystem>() : null;
                bool trailOnlyEmitter = emitterRenderer && emitter && emitterRenderer.renderMode == ParticleSystemRenderMode.None && emitter.trails.enabled;
                var trailContracts = trailOnlyEmitter && originals.Length == 2 && originals[1]
                    && IsViewer(originals[1], contracts, candidateMaterialPasses)
                    ? ViewerContracts(originals[1], contracts, candidateMaterialPasses).ToArray() : Array.Empty<PreviewMonoShaderContract>();
                bool nativeParticleTrail = enableNativeParticles && diagnosticInputs && trailContracts.Length == 1
                    && PreviewNativeParticleProfiles.TrailOnly(trailContracts[0]);
                bool hasBillboardSchedulingOwner = emitterRenderer && emitter && emitterRenderer.renderMode == ParticleSystemRenderMode.Billboard
                    && emitter.trails.enabled && originals.Length == 2 && originals.Any(material => material
                        && candidateMaterialPasses != null && candidateMaterialPasses.TryGetValue(material, out var passes)
                        && passes.Contracts.Any(contract => contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail));
                bool nativeBillboardBodyTrail = false;
                if (hasBillboardSchedulingOwner)
                {
                    var body = originals[0] && candidateMaterialPasses.TryGetValue(originals[0], out var bodyPasses)
                        ? bodyPasses.Contracts
                        : Array.Empty<PreviewMonoShaderContract>();
                    var trail = originals[1] && candidateMaterialPasses.TryGetValue(originals[1], out var trailPasses)
                        ? trailPasses.Contracts
                        : Array.Empty<PreviewMonoShaderContract>();
                    if (body.Length != 1 || trail.Length != 1
                        || !PreviewNativeParticleProfiles.BillboardBodyTrailSlot(body[0])
                        || !PreviewNativeParticleProfiles.BillboardBodyTrailSlot(trail[0]))
                        throw new NotSupportedException("Private Billboard scheduling requires both active slots to retain one exact selected body/trail contract.");
                    nativeBillboardBodyTrail = enableNativeParticles && diagnosticInputs;
                }
                bool nativeCaptureTrail = enableNativeCaptureTrails && enableNativeParticles && diagnosticInputs
                    && !enableNativeMeshParticleProbe && trailOnlyEmitter && trailContracts.Length != 0
                    && trailContracts.All(contract => contract.Capture != null && PreviewNativeParticleProfiles.CameraPass(contract));
                // None suppresses only body0. Preserve active trail capture checks even when
                // that same body Shader also has a separately qualified use elsewhere.
                bool captures = routed.Where(slot => !trailOnlyEmitter || slot != 0)
                    .Any(slot => ViewerContracts(originals[slot], contracts, candidateMaterialPasses).Any(contract => contract.Capture != null));
                if (captures && !(candidate is MeshRenderer) && !(candidate is SkinnedMeshRenderer) && !nativeParticleCameraBody && !nativeCaptureTrail)
                {
                    var dormant = candidate is ParticleSystemRenderer capturedParticle
                        ? DeferredInactiveNullRenderer.TryCreateCapturedParticle(root, capturedParticle, originals, contracts,
                            diagnosticInputs, enableNativeParticles, candidateMaterialPasses) : null;
                    if (dormant != null) { deferredInactiveNullRenderers.Add(dormant); continue; }
                    throw new NotSupportedException("Current capture preview requires complete static/skinned material slots or a qualified native particle camera body."
                        + (emitterRenderer && emitter && emitter.trails.enabled && emitterRenderer.renderMode != ParticleSystemRenderMode.None
                            ? " Native paired body/trail capture geometry and per-role scheduling are not qualified; a standalone body or None-trail certificate does not cover this pair." : "")
                        + " Renderer '" + NativeRendererPath(candidate.transform) + "' (instance " + candidate.GetInstanceID()
                        + ", type " + candidate.GetType().Name + "), renderMode=" + (emitterRenderer ? emitterRenderer.renderMode.ToString() : "<not-particle>")
                        + ", trails=" + (emitter ? emitter.trails.enabled.ToString() : "<missing>")
                        + ", bodyCameraQualified=" + nativeParticleCameraBody + ", captureTrailQualified=" + nativeCaptureTrail
                        + ", slots=[" + string.Join("; ", originals.Select((material, slot) => slot + ":" + MaterialIdentity(material)
                            + (material && material.shader && IsViewer(material, contracts, candidateMaterialPasses)
                                ? ", contracts=[" + string.Join(", ", ViewerContracts(material, contracts, candidateMaterialPasses).Select(contract =>
                                    contract.Report.SerializedFile + ":" + contract.Report.ShaderPathId + " pass=" + contract.PassIndex
                                    + (contract.Capture == null ? " capture=<none>" : " capture=" + contract.Capture.TextureName
                                        + " sourceCapture=" + contract.Capture.SourceCapturePass + " sourceOrdinary=" + contract.Capture.SourceOrdinaryPass
                                        + " derivativeOrdinary=" + contract.Capture.DerivativeOrdinaryPass))) + "]" : ", viewer=<none>"))) + "].");
                }
                if (candidate is SpriteRenderer sprite)
                {
                    PrepareSprite(sprite, originals, contracts, diagnosticInputs, candidateMaterialPasses); continue;
                }
                if (candidate is LineRenderer line)
                {
                    PrepareLine(line, originals, contracts, diagnosticInputs, candidateMaterialPasses, inheritOriginalNativeVertexInputs); continue;
                }
                if (candidate is TrailRenderer nativeTrailRenderer)
                {
                    PrepareTrail(nativeTrailRenderer, originals, contracts, diagnosticInputs, candidateMaterialPasses, inheritOriginalNativeVertexInputs); continue;
                }
                if (enableNativeParticles && candidate is ParticleSystemRenderer particle)
                {
                    var deferred = DeferredInactiveNullRenderer.TryCreateParticle(root, particle, originals, contracts, diagnosticInputs, enableNativeParticles, candidateMaterialPasses);
                    if (deferred != null) { deferredInactiveNullRenderers.Add(deferred); continue; }
                    if (nativeCaptureTrail)
                    {
                        PrepareParticleCaptureTrail(particle, originals, trailContracts, diagnosticInputs, enableGeneratedTrailLighting); continue;
                    }
                    if (nativeParticleTrail)
                    {
                        PrepareParticle(particle, originals, routed, contracts, diagnosticInputs, candidateMaterialPasses,
                            inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs); continue;
                    }
                    if (nativeBillboardBodyTrail)
                    {
                        PrepareParticle(particle, originals, routed, contracts, diagnosticInputs, candidateMaterialPasses,
                            nativeBillboardBodyTrail: true, inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs,
                            nativeTransparentOrder: nativeSchedulingHandoff?.NativeTransparentOrder(particle)); continue;
                    }
                    if (nativeParticleCameraBody)
                    {
                        var dormantBody = DeferredInactiveNullRenderer.TryCreateMeshCaptureBody(root, particle, originals, bodyContracts,
                            diagnosticInputs, inheritOriginalNativeVertexInputs);
                        if (dormantBody != null) { deferredInactiveNullRenderers.Add(dormantBody); continue; }
                        PrepareParticleCameraPasses(particle, originals, bodyContracts, diagnosticInputs, inheritOriginalNativeVertexInputs); continue;
                    }
                    if (originals.Any(material => material && candidateMaterialPasses != null && candidateMaterialPasses.ContainsKey(material)))
                    {
                        bool singleStarNest = diagnosticInputs && originals.Where(material => material && candidateMaterialPasses.ContainsKey(material))
                            .All(material => candidateMaterialPasses[material].HasNativeStarNestParticleLayout);
                        if (singleStarNest && (particle.renderMode == ParticleSystemRenderMode.Mesh || particle.renderMode == ParticleSystemRenderMode.None))
                        {
                            PrepareParticle(particle, originals, routed, contracts, diagnosticInputs, candidateMaterialPasses,
                            inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs); continue;
                        }
                        if (!enableNativeMeshParticleProbe)
                            throw new NotSupportedException("Native particle camera passes require qualified native per-draw and current-camera contracts."
                                + $" Renderer '{NativeRendererPath(particle.transform)}', renderMode={particle.renderMode}, trails={(emitter ? emitter.trails.enabled.ToString() : "<missing>")}, routed=[{string.Join(",", routed)}], bodyContracts={bodyContracts.Length}, trailContracts={trailContracts.Length}, materials=[{string.Join(";", originals.Select(MaterialIdentity))}].");
                        PrepareNativeMeshParticleProbe(particle, originals, routed, candidateMaterialPasses, diagnosticInputs); continue;
                    }
                    PrepareParticle(particle, originals, routed, contracts, diagnosticInputs,
                        inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs); continue;
                }
                if (nativeCompanionReports != null && candidate is SkinnedMeshRenderer skinned)
                {
                    bool preparedNativeAuthoredSkinnedOwner = IsSharedCurrentForward
                        && preparedCurrentRenderers?.Contains(skinned) == true
                        && originals.All(material => material && candidateMaterialPasses != null
                            && candidateMaterialPasses.TryGetValue(material, out var selected)
                            && selected.Contracts.Length == 1
                            && PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedLayout(selected.Contracts[0]));
                    if (IsSharedCurrentForward && preparedCurrentRenderers?.Contains(skinned) == true
                        && !preparedNativeAuthoredSkinnedOwner)
                        throw new NotSupportedException("A prepared SkinnedMeshRenderer is admitted only through complete NativeAuthoredCamera material owners.");
                    PrepareSkinned(skinned, originals, contracts, nativeCompanionReports, diagnosticInputs, candidateMaterialPasses,
                        enableDiagnosticNativeSkinnedPerDraw, preparedNativeAuthoredSkinnedOwner); continue;
                }
                var renderer = candidate as MeshRenderer; var filter = renderer ? renderer.GetComponent<MeshFilter>() : null; var mesh = filter ? filter.sharedMesh : null;
                if (renderer && !mesh)
                {
                    if (CaptureSharedMeshlessSource(root, renderer, originals, candidateMaterialPasses)) continue;
                    noMeshRenderers.Add(renderer); continue;
                }
                bool mixed = routed.Length != originals.Length;
                ValidateProfile(renderer, mesh, !mixed);
                if (captures && (originals.Length < mesh.subMeshCount || routed.Length != originals.Length && !enableNativeStaticCompanions))
                    throw new NotSupportedException("Capture preview requires ownership of every original material slot and submesh.");
                if (IsEmptyMesh(mesh))
                {
                    emptyMeshRenderers.Add(renderer, mesh); continue;
                }
                if (enableNativeStaticCompanions && mixed)
                {
                    var deferred = DeferredInactiveNullRenderer.TryCreateStatic(root, renderer, mesh, originals, contracts, nativeCompanionReports, candidateMaterialPasses);
                    if (deferred != null) { deferredInactiveNullRenderers.Add(deferred); continue; }
                    if (!HasCompleteNativeSlots(originals, mesh, contracts, nativeCompanionReports, candidateMaterialPasses))
                    {
                        var dormant = PreviewDormantStaticRenderer.TryCreate(root, renderer, originals, diagnosticInputs);
                        if (dormant != null) { dormantStaticRenderers.Add(dormant); continue; }
                    }
                    ValidateCompleteNativeSlots(renderer, originals, mesh, contracts, nativeCompanionReports, candidateMaterialPasses);
                    var complete = new RendererState { Renderer = renderer, Mesh = mesh, Originals = originals,
                        OriginalForceOff = renderer.forceRenderingOff, StaticNativeCompanions = true,
                        Routed = Enumerable.Range(0, originals.Length).ToArray() };
                    states.Add(complete);
                    PrepareCompleteSlots(complete, contracts, nativeCompanionReports, diagnosticInputs, candidateMaterialPasses);
                    continue;
                }
                if (originals.Any(m => !m || !m.shader) || (mixed && (mesh.subMeshCount != 1 || originals.Any(m => m.renderQueue > 2500))))
                    throw new NotSupportedException("Indivisible mixed/null, transparent or multi-submesh renderer: unchanged slots must retain stock native lighting/scheduling semantics.");
                var state = new RendererState { Renderer = renderer, Mesh = mesh, OriginalSubmeshCount = mesh.subMeshCount,
                    Originals = originals, OriginalForceOff = renderer.forceRenderingOff, NativeMaterialGlobalsProbe = enableNativeMeshParticleProbe,
                    Routed = routed, Retained = mixed ? originals.Where((m, i) => !routed.Contains(i)).ToArray() : null };
                states.Add(state);
                var materialBindings = new Dictionary<Tuple<Material, PreviewMonoShaderContract>, PreviewMonoBindings>();
                IReadOnlyDictionary<int, PreviewMaterialPassSet> selectedSlots = null;
                staticMaterialSlots?.TryGetValue(renderer, out selectedSlots);
                foreach (int slot in routed)
                    foreach (var contract in selectedSlots != null && selectedSlots.TryGetValue(slot, out var selected)
                        ? selected.Contracts : ViewerContracts(originals[slot], contracts, candidateMaterialPasses))
                        AddViewerDraw(state, slot, originals[slot], contract, diagnosticInputs, materialBindings);
                if (!mixed) ValidateStaticPropertyBlocks(state);
            }
            // Prepare is the only writer of draws; index once so per-frame validation visits only each owner's draws.
            var drawsByState = new Dictionary<RendererState, List<Draw>>();
            foreach (var draw in draws)
            {
                if (!drawsByState.TryGetValue(draw.State, out var stateDraws))
                {
                    stateDraws = new List<Draw>();
                    drawsByState.Add(draw.State, stateDraws);
                }
                stateDraws.Add(draw);
            }
            foreach (var pair in drawsByState) pair.Key.Draws = pair.Value.ToArray();
            foreach (var state in states.Where(state => state.NativeSkinnedGeometryStage)) ValidateSkinnedGeometryMatrixBindings(state);
            if (draws.Count == 0) error = null;
        }

        internal void RequireSelectedStaticMaterialSlots(IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> selections)
        {
            foreach (var renderer in selections)
                foreach (var slot in renderer.Value)
                {
                    var selected = draws.Where(draw => draw.Renderer == renderer.Key && draw.Slot == slot.Key).ToArray();
                    if (selected.Any(draw => !draw.NativeStaticRenderer || draw.Source != slot.Value.Source)
                        || !selected.Select(draw => draw.Bindings?.Contract).SequenceEqual(slot.Value.Contracts))
                        throw new NotSupportedException("An exact native static Material slot selection did not retain its complete original DrawRenderer pass set.");
                }
        }
        private void PrepareSprite(SpriteRenderer renderer, Material[] originals,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            if (!diagnosticInputs || originals.Length != 1 || !originals[0] || !originals[0].shader
                || renderer.sharedMaterial != originals[0] || !IsViewer(originals[0], contracts, materialPasses))
                throw new NotSupportedException("Native Sprite preview requires explicit diagnostics and one complete original converted material slot.");
            var state = new RendererState { Renderer = renderer, SpriteRenderer = renderer, Originals = originals,
                OriginalForceOff = renderer.forceRenderingOff, Routed = new[] { 0 } };
            states.Add(state);
            foreach (var contract in ViewerContracts(originals[0], contracts, materialPasses))
            {
                var inputs = new PreviewNativeSpriteInputs(renderer, originals[0], contract);
                var binding = new PreviewMonoBindings(originals[0], contract, diagnosticInputs, acquired => bindings.Add(acquired), nativeSpriteInputs: inputs);
                draws.Add(new Draw { State = state, Slot = 0, Submesh = 0, Bindings = binding, NativeSpriteInputs = inputs });
            }
        }
        private void PrepareLine(LineRenderer renderer, Material[] originals,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, bool inheritOriginalNativeVertexInputs)
        {
            if (!diagnosticInputs || originals.Length != 1 || !originals[0] || !originals[0].shader
                || renderer.sharedMaterial != originals[0] || !IsViewer(originals[0], contracts, materialPasses))
                throw new NotSupportedException("Native line preview requires explicit diagnostics and one complete original converted material slot.");
            var state = new RendererState { Renderer = renderer, LineRenderer = renderer, Originals = originals,
                OriginalForceOff = renderer.forceRenderingOff, Routed = new[] { 0 } };
            states.Add(state);
            foreach (var contract in ViewerContracts(originals[0], contracts, materialPasses))
            {
                if (!inheritOriginalNativeVertexInputs && !PreviewNativeLineInputs.HasLayoutWithoutInheritance(contract))
                    throw new NotSupportedException("Inherited native line inputs require the explicit source-ABI diagnostic registration.");
                var inputs = new PreviewNativeLineInputs(renderer, originals[0], contract);
                var binding = new PreviewMonoBindings(originals[0], contract, diagnosticInputs, acquired => bindings.Add(acquired), nativeLineInputs: inputs);
                draws.Add(new Draw { State = state, Slot = 0, Submesh = 0, Bindings = binding, NativeLineInputs = inputs });
            }
        }

        private void PrepareTrail(TrailRenderer renderer, Material[] originals,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, bool inheritOriginalNativeVertexInputs)
        {
            if (!diagnosticInputs || !inheritOriginalNativeVertexInputs || originals.Length != 1
                || !originals[0] || !originals[0].shader || renderer.sharedMaterial != originals[0]
                || !IsViewer(originals[0], contracts, materialPasses))
                throw new NotSupportedException("Native TrailRenderer delivery requires explicit source-ABI diagnostics and one exact original Material slot.");
            var selected = ViewerContracts(originals[0], contracts, materialPasses).ToArray();
            if (selected.Length != 1) throw new NotSupportedException("Native TrailRenderer delivery requires one complete selected camera contract.");
            var state = new RendererState { Renderer = renderer, TrailRenderer = renderer, Originals = originals,
                OriginalForceOff = renderer.forceRenderingOff, Routed = new[] { 0 } };
            states.Add(state);
            var inputs = new PreviewNativeTrailInputs(renderer, originals[0], selected[0]);
            var binding = new PreviewMonoBindings(originals[0], selected[0], diagnosticInputs, value => bindings.Add(value), nativeTrailInputs: inputs);
            draws.Add(new Draw { State = state, Slot = 0, Submesh = 0, Bindings = binding, NativeTrailInputs = inputs });
        }
        private void PreparePublishedCurrentArray(PreparedCurrentRendererArrayOwner publication, bool diagnosticInputs)
        {
            if (!IsSharedCurrentForward || !diagnosticInputs || publication == null)
                throw new NotSupportedException("Original skinned current publication requires its exact shared prepared owner.");
            publication.ValidateGeometry();
            var state = new RendererState { Renderer = publication.Renderer, Mesh = publication.Mesh,
                Originals = publication.Renderer.sharedMaterials, OriginalForceOff = publication.Renderer.forceRenderingOff,
                OriginalSubmeshCount = publication.Mesh.subMeshCount, CurrentPublication = publication,
                Routed = publication.Slots.Keys.OrderBy(slot => slot).ToArray() };
            states.Add(state);
            var shared = new Dictionary<Material, PreviewMonoBindings>();
            foreach (var pair in publication.Slots)
            {
                var slot = pair.Value; var contract = slot.Family.Contracts[0];
                bool missingColor = ValidateMeshChannels(publication.Mesh, contract, diagnosticInputs);
                if (!shared.TryGetValue(slot.Source, out var binding))
                {
                    binding = new PreviewMonoBindings(slot.Source, contract, true, value => bindings.Add(value));
                    shared.Add(slot.Source, binding);
                }
                else { slot.BindCopy(binding.Copy); slot.SealBuffers(); }
                draws.Add(new Draw { State = state, Slot = pair.Key, Submesh = Math.Min(pair.Key, publication.Mesh.subMeshCount - 1),
                    Bindings = binding, MissingColorAtRegistration = missingColor });
            }
        }

        private void PrepareSkinned(SkinnedMeshRenderer renderer, Material[] originals,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports, bool diagnosticInputs, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            bool enableDiagnosticNativeSkinnedPerDraw, bool preparedNativeAuthoredSkinnedOwner)
        {
            var mesh = renderer.sharedMesh;
            ValidateSkinnedProfile(renderer, mesh);
            if (originals.Where(material => material && material.shader && IsViewer(material, contracts, materialPasses)).SelectMany(material => ViewerContracts(material, contracts, materialPasses))
                .Any(contract => contract.Capture == null && contract.OriginalSpsView && contract.Textures.Any(input => input.Name == "_CameraDepthTexture")))
                throw new NotSupportedException("Native skinned preview cannot submit the SPS per-draw depth block; no renderer property block is replaced.");
            if (originals.Length < mesh.subMeshCount || originals.Any(m => !m || !m.shader || m.enableInstancing)
                || originals.Any(m => !IsViewer(m, contracts, materialPasses) && !nativeReports.ContainsKey(m.shader)))
                throw new NotSupportedException("Native skinned preview requires every original non-null slot to have an exact viewer contract or service-free converted native report, without material instancing.");
            var state = new RendererState { Renderer = renderer, SkinnedRenderer = renderer, Mesh = mesh, Originals = originals,
                OriginalForceOff = renderer.forceRenderingOff, RootBone = renderer.rootBone, Bones = renderer.bones,
                NativeSkinnedPerDrawDiagnostic = enableDiagnosticNativeSkinnedPerDraw, OriginalSubmeshCount = mesh.subMeshCount,
                PreparedNativeAuthoredSkinnedOwner = preparedNativeAuthoredSkinnedOwner,
                PreparedSkinnedLocalBounds = preparedNativeAuthoredSkinnedOwner ? renderer.localBounds : default,
                PreparedSkinnedQuality = preparedNativeAuthoredSkinnedOwner ? renderer.quality : SkinQuality.Auto,
                PreparedSkinnedUpdateWhenOffscreen = preparedNativeAuthoredSkinnedOwner && renderer.updateWhenOffscreen,
                PreparedSkinnedMotionVectors = preparedNativeAuthoredSkinnedOwner && renderer.skinnedMotionVectors,
                NativeSkinnedGeometryStage = originals.Where(material => IsViewer(material, contracts, materialPasses))
                    .SelectMany(material => ViewerContracts(material, contracts, materialPasses)).Any(contract => contract.TriangleGeometryStage),
                Routed = Enumerable.Range(0, originals.Length).ToArray() };
            if (state.NativeSkinnedGeometryStage)
            {
                state.OriginalMaterialShaders = originals.Select(material => material.shader).ToArray();
                state.OriginalMaterialInstancing = originals.Select(material => material.enableInstancing).ToArray();
                state.SkinnedGeometryRootBoneWasLive = state.RootBone;
                state.SkinnedGeometryBonesWereLive = state.Bones.Select(bone => (bool)bone).ToArray();
                // Reject source overrides before constructing any owned Material copy.
                foreach (var material in originals) RequireSkinnedGeometryMatrixOwner(material);
                foreach (var contract in originals.Where(material => IsViewer(material, contracts, materialPasses))
                    .SelectMany(material => ViewerContracts(material, contracts, materialPasses)))
                {
                    contract.NativeMaterialColorCopy?.Validate();
                    RequireSkinnedGeometryMatrixOwner(contract.NativeMaterialColorCopy?.Original);
                }
            }
            states.Add(state);
            // An authored empty holder has no vertices or indices requiring shader inputs.
            // Retain its normal skinned ownership/suppression checks without supplying a draw.
            state.EmptyMeshAtRegistration = IsEmptyMesh(mesh);
            if (!state.EmptyMeshAtRegistration)
                PrepareCompleteSlots(state, contracts, nativeReports, diagnosticInputs, materialPasses);
        }

        private bool HasCompleteNativeSlots(Material[] originals, Mesh mesh,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => originals.Length >= mesh.subMeshCount && !originals.Any(material => !material || !material.shader
                    || material.enableInstancing && !CanRetainNativeCompanionCapability(material, contracts, nativeReports, materialPasses))
                && originals.All(material => IsViewer(material, contracts, materialPasses) || nativeReports.ContainsKey(material.shader));

        private bool CanRetainNativeCompanionCapability(Material material, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            if (IsViewer(material, contracts, materialPasses) || verifiedNativeCompanions == null
                || !verifiedNativeCompanions.TryGetValue(material.shader, out var profile)
                || !nativeReports.TryGetValue(material.shader, out var report) || !ReferenceEquals(report, profile.Proof.Report)) return false;
            profile.Validate(); return true;
        }

        private void ValidateCompleteNativeSlots(Renderer renderer, Material[] originals, Mesh mesh,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            if (!HasCompleteNativeSlots(originals, mesh, contracts, nativeReports, materialPasses))
                throw new NotSupportedException("Native static companion preview requires complete original non-null slots with exact viewer contracts or service-free native reports, without material instancing."
                    + " Renderer '" + NativeRendererPath(renderer.transform) + "' (instance " + renderer.GetInstanceID()
                    + "), enabled=" + renderer.enabled + ", active=" + renderer.gameObject.activeInHierarchy
                    + ", submeshes=" + mesh.subMeshCount + ", slots=["
                    + string.Join(";", originals.Select((material, slot) => slot + ":" + MaterialIdentity(material)
                        + (material && material.shader ? ", instancing=" + material.enableInstancing
                            + ", viewer=" + IsViewer(material, contracts, materialPasses)
                            + ", nativeReport=" + nativeReports.ContainsKey(material.shader) : ""))) + "].");
        }

        private static bool IsViewer(Material material, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
            => contracts.ContainsKey(material.shader) || materialPasses != null && materialPasses.ContainsKey(material);

        private static IEnumerable<PreviewMonoShaderContract> ViewerContracts(Material material, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            if (materialPasses != null && materialPasses.TryGetValue(material, out var passes)) return passes.Contracts;
            return new[] { contracts[material.shader] };
        }

        private void AddViewerDraw(RendererState state, int slot, Material source, PreviewMonoShaderContract contract, bool diagnosticInputs,
            Dictionary<Tuple<Material, PreviewMonoShaderContract>, PreviewMonoBindings> materialBindings)
        {
            bool fullyControlledStatic = state.Renderer is MeshRenderer && !state.StaticNativeCompanions && state.Retained == null;
            bool nativeStaticRenderer = fullyControlledStatic && contract.NativeRendererPropertyBlocks;
            PreviewNativeStaticMeshInputs nativeInputs = null;
            var nativeSkinnedGroups = state.PreparedNativeAuthoredSkinnedOwner && state.NativeSkinnedPerDrawDiagnostic
                && PreviewMonoBindings.CanUsePreparedNativeAuthoredSkinnedGroupsLayout(contract)
                ? new PreparedNativeAuthoredSkinnedSlot(state.SkinnedRenderer, state.Mesh, state.Originals, slot, source, contract) : null;
            INativeMeshInputReceipt skinnedInputs = nativeSkinnedGroups != null
                && contract.NativeVertexInputInheritance?.Matches(contract) == true ? nativeSkinnedGroups : null;
            if (contract.NativeAuthoredCamera != null)
            {
                if (contract.NativeAuthoredCamera.IsOrderedPrimaryFamily && (!fullyControlledStatic
                    || state.Originals.Length != 1 || !state.Mesh || state.Mesh.subMeshCount != 1 || slot != 0
                    || ((MeshRenderer)state.Renderer).additionalVertexStreams || state.Renderer.isPartOfStaticBatch))
                    throw new NotSupportedException("An ordered primary family requires its complete original one-slot, one-submesh static owner.");
                contract.NativeAuthoredCamera.Validate(contract, source);
                if (nativeStaticRenderer && contract.NativeVertexInputInheritance?.Matches(contract) == true)
                    nativeInputs = new PreviewNativeStaticMeshInputs(state, slot, source, contract);
                NativeAuthoredCameraRole.RequireMesh(state.Mesh, contract,
                    (INativeMeshInputReceipt)nativeInputs ?? skinnedInputs);
            }
            if (contract.StaticCameraInputOwners != null && !nativeStaticRenderer)
                throw new NotSupportedException("Static camera inputs require the complete native MeshRenderer slot guard.");
            if (contract.HasXrNativeArrayProfile && (!fullyControlledStatic || state.Renderer.HasPropertyBlock()
                || state.Originals.Length < state.Mesh.subMeshCount || slot < 0 || slot >= state.Originals.Length
                || state.Originals[slot] != contract.MaterialPassSelection.Source))
                throw new NotSupportedException("XR native arrays require complete unchanged controlled static Material slots without overrides.");
            if (contract.UsesDisabledStaticVolume || contract.UsesStaticSceneSh)
                PreviewCurrentSceneShInputs.ValidatePreparedRenderer(state.Renderer as MeshRenderer, null);
            bool inheritedNormal = ValidateStaticInputInheritance(state.Renderer as MeshRenderer, state.Mesh, slot,
                contract, diagnosticInputs, nativeStaticRenderer);
            bool inheritedTangent = ValidateStaticTangentInputInheritance(state.Renderer as MeshRenderer, state.Mesh, slot,
                contract, diagnosticInputs, nativeStaticRenderer);
            bool missingColor = ValidateMeshChannels(state.Mesh, contract, diagnosticInputs, inheritedNormal, inheritedTangent,
                (INativeMeshInputReceipt)nativeInputs ?? skinnedInputs);
            // DrawRenderer selects geometry independently from its override Material. An overlay
            // repeats the last submesh, but cannot select an independent original slot block.
            if (contract.NativeRendererPropertyBlocks && nativeSkinnedGroups == null && (!nativeStaticRenderer || !diagnosticInputs
                || nativeInputs == null && state.Originals.Length < state.Mesh.subMeshCount
                || slot < 0 || slot >= state.Originals.Length
                || slot >= state.Mesh.subMeshCount && state.Renderer.HasPropertyBlock()))
                throw new NotSupportedException("Native static renderer blocks require complete controlled source slots and their original submesh; last-submesh overlays require a renderer without property blocks.");
            bool staticPropertySlot = fullyControlledStatic && !nativeStaticRenderer;
            bool skinnedVariantSlot = state.SkinnedRenderer && state.NativeSkinnedPerDrawDiagnostic && contract.NativeVariantSelection != null;
            bool staticVariantSlot = nativeStaticRenderer && contract.NativeVariantSelection != null;
            bool rendererOwnedInputs = contract.UsesStaticSceneCube || staticPropertySlot || skinnedVariantSlot || staticVariantSlot || nativeSkinnedGroups != null || contract.HasTessellationCurrentSceneSh;
            var key = Tuple.Create(source, contract);
            // Each capture batch retains its own native Material until queued execution.
            // Sharing one across slots would let a later capture replace an earlier draw's texture.
            PreviewMonoBindings binding;
            if (rendererOwnedInputs || contract.Capture != null || !materialBindings.TryGetValue(key, out binding))
            {
                binding = new PreviewMonoBindings(source, contract, diagnosticInputs, b => bindings.Add(b), nativeSkinnedDraw: state.SkinnedRenderer && state.NativeSkinnedPerDrawDiagnostic,
                    nativeMaterialGlobalsProbe: state.NativeMaterialGlobalsProbe && PreviewMonoBindings.CanUseNativeMaterialGlobalsProbe(source, contract),
                    nativeRendererCaptureDraw: (state.SkinnedRenderer || nativeStaticRenderer) && contract.Capture != null,
                    staticPropertyRenderer: staticPropertySlot ? (MeshRenderer)state.Renderer : null, staticPropertySlot: staticPropertySlot ? slot : -1, nativeStaticRendererDraw: nativeStaticRenderer,
                    nativeVariantSkinnedRenderer: skinnedVariantSlot ? state.SkinnedRenderer : null, nativeVariantSkinnedSlot: skinnedVariantSlot ? slot : -1,
                    nativeVariantStaticRenderer: staticVariantSlot ? (MeshRenderer)state.Renderer : null, nativeVariantStaticSlot: staticVariantSlot ? slot : -1,
                    nativeAuthoredSkinnedSlot: nativeSkinnedGroups,
                    sceneCube: contract.UsesStaticSceneCube ? new PreviewMonoBindings.StaticSceneCube(state.Renderer as MeshRenderer, slot) : null);
                if (!rendererOwnedInputs && contract.Capture == null) materialBindings.Add(key, binding);
            }
            var draw = new Draw { State = state, Slot = slot, Submesh = Math.Min(slot, state.Mesh.subMeshCount - 1), Bindings = binding,
                NativeStaticMeshInputs = nativeInputs,
                MissingColorAtRegistration = missingColor,
                MissingTexCoord0AtRegistration = contract.Channels.Contains(4) && !state.Mesh.HasVertexAttribute(VertexAttribute.TexCoord0),
                MissingTexCoord1AtRegistration = contract.Channels.Contains(5) && !state.Mesh.HasVertexAttribute(VertexAttribute.TexCoord1),
                MissingTexCoord2AtRegistration = contract.Channels.Contains(6) && !state.Mesh.HasVertexAttribute(VertexAttribute.TexCoord2),
                MissingTexCoord3AtRegistration = contract.Channels.Contains(7) && !state.Mesh.HasVertexAttribute(VertexAttribute.TexCoord3) };
            nativeInputs?.Seal(draw); draws.Add(draw);
        }

        private void PrepareCompleteSlots(RendererState state, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeReports, bool diagnosticInputs, IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses)
        {
            var materialBindings = new Dictionary<Tuple<Material, PreviewMonoShaderContract>, PreviewMonoBindings>();
            for (int slot = 0; slot < state.Originals.Length; slot++)
            {
                var source = state.Originals[slot];
                if (IsViewer(source, contracts, materialPasses))
                {
                    foreach (var contract in ViewerContracts(source, contracts, materialPasses))
                        AddViewerDraw(state, slot, source, contract, diagnosticInputs, materialBindings);
                    continue;
                }
                var draw = new Draw { State = state, Slot = slot, Submesh = Math.Min(slot, state.Mesh.subMeshCount - 1),
                    NativeSource = source, NativeShader = source.shader, NativeReport = nativeReports[source.shader] };
                draw.NativeLightMode = PreviewMonoShaderRuntime.ValidateServiceFreeNativeShader(draw.NativeShader, draw.NativeReport);
                if (state.StaticNativeCompanions && verifiedNativeCompanions != null && verifiedNativeCompanions.TryGetValue(draw.NativeShader, out var profile))
                    draw.NativeCompanionSelection = profile.Select(source);
                draws.Add(draw);
            }
        }

        internal static void ValidateSkinnedProfile(SkinnedMeshRenderer renderer, Mesh mesh)
        {
            if (!renderer || !mesh || renderer.sharedMesh != mesh || mesh.subMeshCount < 1 || mesh.lodCount > 1
                || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic || renderer.HasPropertyBlock()
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>()
                || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0 || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                throw new NotSupportedException("Native skinned preview needs original triangle skin geometry without property blocks, batching, LOD/sorting groups, lightmaps or custom sorting.");
            for (int i = 0; i < mesh.subMeshCount; i++)
                if (mesh.GetTopology(i) != MeshTopology.Triangles) throw new NotSupportedException("Native skinned preview does not synthesize unsupported mesh topology.");
        }

        private static bool CanUseNativeSkinnedGeometryStage(PreviewMonoShaderContract contract)
            => contract.TriangleGeometryStage && contract.Capture == null && contract.NativeScheduling == null
                && contract.NativeVariantSelection == null && contract.Tessellation == null
                && contract.NativeSkinned176ReadProof?.Matches(contract) == true
                && PreviewMonoBindings.CanUseNativeSkinnedLayout(contract);

        private static void ValidateSkinnedState(RendererState state)
        {
            ValidateSkinnedProfile(state.SkinnedRenderer, state.Mesh);
            if (state.EmptyMeshAtRegistration && !IsEmptyMesh(state.Mesh))
                throw new NotSupportedException("An original empty skinned mesh changed; unregister and re-establish its converted viewer channels.");
            if (!state.Renderer.sharedMaterials.SequenceEqual(state.Originals) || !state.Renderer.forceRenderingOff
                || state.SkinnedRenderer.rootBone != state.RootBone || !state.SkinnedRenderer.bones.SequenceEqual(state.Bones))
                throw new NotSupportedException("Owned native skinned mesh/material/visibility/bone identities changed; unregister and preserve the replacement.");
            if (state.PreparedNativeAuthoredSkinnedOwner
                && (!state.SkinnedRenderer.localBounds.Equals(state.PreparedSkinnedLocalBounds)
                    || state.SkinnedRenderer.quality != state.PreparedSkinnedQuality
                    || state.SkinnedRenderer.updateWhenOffscreen != state.PreparedSkinnedUpdateWhenOffscreen
                    || state.SkinnedRenderer.skinnedMotionVectors != state.PreparedSkinnedMotionVectors))
                throw new NotSupportedException("Prepared NativeAuthoredCamera skinned bounds or native skin settings changed; unregister and re-establish the exact owner.");
            foreach (var draw in state.Draws.Where(d => d.NativeSource))
            {
                if (draw.NativeSource.shader != draw.NativeShader)
                    throw new NotSupportedException("A native skinned companion Material/Shader identity changed; unregister and re-establish report identity.");
                PreviewMonoShaderRuntime.ValidateServiceFreeNativeShader(draw.NativeShader, draw.NativeReport);
            }
        }

        private static void RequireSkinnedGeometryMatrixOwner(Material material)
        {
            if (material && !material.GetConstantBuffer("UnityPerDraw").Equals(default(GraphicsBufferHandle)))
                throw new NotSupportedException("Native skinned geometry-stage matrices require engine-owned UnityPerDraw without a source, owned-copy or tint-original Material constant-buffer override.");
        }

        private static void ValidateSkinnedGeometryMatrixBindings(RendererState state)
        {
            foreach (var material in state.Originals) RequireSkinnedGeometryMatrixOwner(material);
            foreach (var draw in state.Draws.Where(draw => draw.Bindings != null))
            {
                RequireSkinnedGeometryMatrixOwner(draw.Source);
                if (!draw.Material) throw new NotSupportedException("A native skinned geometry-stage draw lost its owned Material.");
                RequireSkinnedGeometryMatrixOwner(draw.Material);
                draw.Bindings.Contract.NativeMaterialColorCopy?.Validate();
                RequireSkinnedGeometryMatrixOwner(draw.Bindings.Contract.NativeMaterialColorCopy?.Original);
            }
        }

        private void ValidateSkinnedGeometryState(RendererState state)
        {
            try
            {
                if (state.Renderer && !state.Renderer.forceRenderingOff) state.SkinnedGeometrySuppressionLost = true;
                if (state.SkinnedGeometryFailure != null) throw new NotSupportedException(state.SkinnedGeometryFailure);
                if (!registeredRoot || !state.Applied || !state.NativeSkinnedPerDrawDiagnostic || !state.Renderer
                    || state.Renderer.transform != registeredRoot.transform && !state.Renderer.transform.IsChildOf(registeredRoot.transform)
                    || !state.Mesh || state.Mesh.subMeshCount != state.OriginalSubmeshCount
                    || state.SkinnedGeometryRootBoneWasLive && !state.RootBone
                    || state.Bones.Where((bone, index) => state.SkinnedGeometryBonesWereLive[index] && !bone).Any()
                    || state.Originals.Where((material, slot) => !material || !material.shader || material.shader != state.OriginalMaterialShaders[slot]
                        || material.enableInstancing != state.OriginalMaterialInstancing[slot]).Any())
                    throw new NotSupportedException("Native skinned geometry-stage root, complete source slots or native matrix ownership changed; unregister before drawing.");
                ValidateSkinnedState(state);
                ValidateSkinnedGeometryMatrixBindings(state);
                foreach (var draw in state.Draws)
                {
                    if (draw.Bindings?.Contract.TriangleGeometryStage == true && !CanUseNativeSkinnedGeometryStage(draw.Bindings.Contract))
                        throw new NotSupportedException("Native skinned geometry-stage draw lost its exact three-stage matrix-read certificate.");
                    draw.Bindings?.Contract.MaterialPassSelection?.Validate(draw.Source);
                    draw.Bindings?.ValidateVariantInputs();
                }
            }
            catch (NotSupportedException exception)
            {
                state.SkinnedGeometryFailure = state.SkinnedGeometryFailure ?? exception.Message;
                if (state.Renderer && !state.Renderer.forceRenderingOff) state.Renderer.forceRenderingOff = true;
                throw;
            }
        }

        private void PrepareParticle(ParticleSystemRenderer renderer, Material[] originals, int[] routed,
            IReadOnlyDictionary<Shader, PreviewMonoShaderContract> contracts, bool diagnosticInputs,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses = null, bool nativeBillboardBodyTrail = false, bool inheritOriginalNativeVertexInputs = false,
            PreviewNativeSchedulingHandoff.NativeTransparentOrderOwner nativeTransparentOrder = null)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            nativeTransparentOrder?.Validate();
            if (nativeTransparentOrder != null && (!nativeBillboardBodyTrail || nativeTransparentOrder.Renderer != renderer))
                throw new NotSupportedException("Native transparent order belongs only to its exact tagged Billboard pair.");
            bool trailOnly = renderer.renderMode == ParticleSystemRenderMode.None;
            if (nativeBillboardBodyTrail && (trailOnly || renderer.renderMode != ParticleSystemRenderMode.Billboard
                || !particle || !particle.trails.enabled || originals.Length != 2 || routed.Length != 2
                || !routed.OrderBy(slot => slot).SequenceEqual(new[] { 0, 1 })))
                throw new NotSupportedException("Private Billboard body-and-trail delivery requires both exact active original slots on an enabled-trail Billboard emitter.");
            int familySlot = trailOnly ? 1 : 0;
            bool nativeStarNest = materialPasses != null && originals.Length > familySlot && originals[familySlot]
                && materialPasses.TryGetValue(originals[familySlot], out var family) && family.HasNativeStarNestParticleLayout;
            if (!particle) throw new NotSupportedException("Native particle preview requires its original ParticleSystem owner.");
            if (nativeStarNest && !diagnosticInputs)
                throw new NotSupportedException("Native StarNest particles require explicit FPFC diagnostic inputs.");
            if (trailOnly && !diagnosticInputs)
                throw new NotSupportedException("Trail-only native particles require explicit diagnostic native inputs.");
            if (!PreviewNativeParticleProfiles.HasActiveMaterialSlots(originals, routed, trailOnly, particle.trails.enabled, material => material && material.shader,
                    nonParticipatingInputs?.OwnsSourceNullBody(renderer, originals.ElementAtOrDefault(0)) == true,
                    dormantBillboardTrail: PreviewNativeParticleProfiles.HasDormantBillboardTrail(renderer, particle, originals))
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(renderer.sharedMaterial, originals[0])
                || particle.trails.enabled && !PreviewNativeParticleProfiles.MatchesMaterialSlot(renderer.trailMaterial, originals[1]))
                throw new NotSupportedException("Native particle preview requires the exact source material array and converted active slots: body0 for billboards, enabled trail1, and an unchanged dormant body0 in None mode."
                    + $" Renderer '{renderer.name}' (instance {renderer.GetInstanceID()}), trails={particle.trails.enabled}, materials={originals.Length}, routed=[{string.Join(",", routed)}], bodyGetter={MaterialIdentity(renderer.sharedMaterial)}, trailGetter={(!particle.trails.enabled ? "<disabled; not read>" : MaterialIdentity(renderer.trailMaterial))}, slots=[{string.Join(";", originals.Select(MaterialIdentity))}].");
            // None suppresses the body; its exact original slot0 (including null) has no viewer draw.
            var activeSlots = trailOnly ? new[] { 1 } : routed;
            var slotContracts = originals.Select((material, slot) => activeSlots.Contains(slot)
                ? ViewerContracts(material, contracts, materialPasses).ToArray() : Array.Empty<PreviewMonoShaderContract>()).ToArray();
            if (activeSlots.Any(slot => slotContracts[slot].Length != 1))
                throw new NotSupportedException("Native particles require one selected viewer contract per active body/trail slot.");
            bool unconsumedTrailBlendProbes = diagnosticInputs && trailOnly && renderer.lightProbeUsage == LightProbeUsage.BlendProbes
                && slotContracts[1].All(contract => PreviewNativeParticleProfiles.TrailDoesNotConsumeLightProbes(contract, originals[1].HasProperty));
            bool unconsumedTrailShadows = diagnosticInputs && trailOnly && renderer.receiveShadows
                && slotContracts[1].All(contract => contract.NativeTrailNoShadow?.MatchesResolved(contract) == true);
            ValidateParticleProfile(renderer, particle, nativeStarNest, unconsumedTrailBlendProbes, diagnosticInputs && trailOnly, nativeTransparentOrder != null,
                unconsumedTrailShadows);
            bool billboard160 = !trailOnly && !particle.trails.enabled
                && activeSlots.All(slot => PreviewNativeParticleProfiles.MatrixBillboard160(slotContracts[slot][0]));
            if (billboard160 && !diagnosticInputs)
                throw new NotSupportedException("The matrix-prefix160 billboard profile requires explicit diagnostic native inputs.");
            var trailStreams = new List<ParticleSystemVertexStream>();
            if (trailOnly || nativeBillboardBodyTrail || inheritOriginalNativeVertexInputs) renderer.GetActiveTrailVertexStreams(trailStreams);
            var bodyStreams = new List<ParticleSystemVertexStream>();
            if (nativeBillboardBodyTrail || inheritOriginalNativeVertexInputs) renderer.GetActiveVertexStreams(bodyStreams);
            var state = new RendererState { Renderer = renderer, ParticleRenderer = renderer, ParticleSystem = particle,
                Originals = originals, NativeCopies = (Material[])originals.Clone(), Routed = activeSlots,
                OriginalMaterialShaders = originals.Select(material => material ? material.shader : null).ToArray(),
                PropertyBlocks = new PreviewParticlePropertyBlockGuard(slotContracts),
                OriginalForceOff = renderer.forceRenderingOff, OriginalTrailsEnabled = particle.trails.enabled,
                NativeTrailOnly = trailOnly, NativeBillboardBodyAndTrail = nativeBillboardBodyTrail, InheritOriginalNativeVertexInputs = inheritOriginalNativeVertexInputs,
                NativeTransparentOrder = nativeTransparentOrder,
                NativeStarNestParticles = nativeStarNest, NativeBillboard160 = billboard160, OriginalParticleRenderMode = renderer.renderMode,
                OriginalParticleAlignment = renderer.alignment,
                UnconsumedTrailBlendProbes = unconsumedTrailBlendProbes, OriginalLightProbeUsage = renderer.lightProbeUsage,
                UnconsumedTrailShadows = unconsumedTrailShadows, OriginalTrailShadowCastingMode = renderer.shadowCastingMode,
                OriginalTrailReceiveShadows = renderer.receiveShadows,
                Mesh = nativeStarNest && !trailOnly ? renderer.mesh : null,
                OriginalGpuInstancing = renderer.enableGPUInstancing,
                OriginalTrailGenerateLightingData = particle.trails.generateLightingData,
                OriginalParticleStreams = nativeBillboardBodyTrail || inheritOriginalNativeVertexInputs ? bodyStreams.ToArray() : null,
                OriginalTrailStreams = trailOnly || nativeBillboardBodyTrail || inheritOriginalNativeVertexInputs ? trailStreams.ToArray() : null,
                OriginalRenderingLayerMask = renderer.renderingLayerMask };
            if ((state.OriginalRenderingLayerMask & PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask) != 0)
                throw new NotSupportedException("Clear the reserved native particle layer from the caller-owned clone before registration.");
            state.PropertyBlocks.Validate(renderer);
            states.Add(state);
            foreach (int slot in activeSlots)
            {
                var source = originals[slot]; var contract = slotContracts[slot][0];
                ValidateParticleContract(renderer, contract, slot, trailOnly, billboard160, nativeBillboardBodyTrail, inheritOriginalNativeVertexInputs);
                var binding = new PreviewMonoBindings(source, contract, diagnosticInputs, b => bindings.Add(b), nativeParticleDraw: true, nativeTrailOnlyDraw: trailOnly, nativeBillboard160Draw: billboard160,
                    originalPlayerTrailRenderer: contract.HasSelectedOriginal2021NativeTrailCapability ? renderer : null,
                    nativeBillboardBodyTrailDraw: nativeBillboardBodyTrail,
                    nativeMixedGroupRenderer: contract.HasNativeMixedParticleMaterialGroups ? renderer : null);
                state.NativeCopies[slot] = binding.Copy;
                draws.Add(new Draw { State = state, Slot = slot, Bindings = binding });
            }
        }
        private void PrepareParticleCameraPasses(ParticleSystemRenderer renderer, Material[] originals,
            PreviewMonoShaderContract[] bodyContracts, bool diagnosticInputs, bool inheritOriginalNativeVertexInputs = false)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            var mesh = renderer.renderMode == ParticleSystemRenderMode.Mesh ? renderer.mesh : null;
            ValidateParticleCameraBodyProfile(renderer, particle, mesh, originals, bodyContracts, diagnosticInputs,
                out bool unconsumedBlendProbes, out bool unconsumedShadows);
            // Slot1 is a dormant trail material while the source trail module is disabled.
            // Keep the complete source array without reading the instantiating trail getter.
            if (originals.Length < 1 || originals.Length > 2 || !originals[0] || !originals[0].shader
                || renderer.sharedMaterial != originals[0] || bodyContracts.Length == 0
                || bodyContracts.Any(contract => !PreviewNativeParticleProfiles.CameraPass(contract)))
                throw new NotSupportedException("Native particle camera passes require exact converted body0 contracts and the original body/trail material array.");
            var bodyStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(bodyStreams);
            var trailStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveTrailVertexStreams(trailStreams);
            var slotContracts = originals.Select((material, slot) => slot == 0 ? bodyContracts : Array.Empty<PreviewMonoShaderContract>()).ToArray();
            var state = new RendererState { Renderer = renderer, ParticleRenderer = renderer, ParticleSystem = particle,
                Mesh = mesh, Originals = originals, Routed = new[] { 0 }, NativeParticleCameraPasses = true,
                OriginalMaterialShaders = originals.Select(material => material ? material.shader : null).ToArray(),
                InheritOriginalNativeVertexInputs = inheritOriginalNativeVertexInputs,
                OriginalTrailGenerateLightingData = particle.trails.generateLightingData,
                OriginalParticleStreams = bodyStreams.ToArray(), OriginalTrailStreams = trailStreams.ToArray(),
                OriginalParticleRenderMode = renderer.renderMode, OriginalParticleAlignment = renderer.alignment,
                OriginalForceOff = renderer.forceRenderingOff, OriginalGpuInstancing = renderer.enableGPUInstancing, OriginalRenderingLayerMask = renderer.renderingLayerMask,
                OriginalTrailsEnabled = particle.trails.enabled, OriginalLightProbeUsage = renderer.lightProbeUsage,
                OriginalParticleSortingOrder = renderer.sortingOrder,
                UnconsumedCameraBlendProbes = unconsumedBlendProbes, UnconsumedCameraShadows = unconsumedShadows,
                OriginalCameraShadowCastingMode = renderer.shadowCastingMode, OriginalCameraReceiveShadows = renderer.receiveShadows,
                OriginalCameraParticleSortMode = renderer.sortMode };
            states.Add(state);
            HashSet<PreviewMonoShaderContract> nativePairedBanks = null;
            foreach (var contract in bodyContracts)
            {
                var streamInputs = ValidateParticleCameraContract(renderer, mesh, contract, diagnosticInputs, inheritOriginalNativeVertexInputs);
                // One private copy per pass retains independent compiled groups and sampled-depth binding.
                var originalSpsBody = OriginalSpsCameraBodyInputs.TryCreate(this, state, contract, diagnosticInputs);
                var binding = new PreviewMonoBindings(originals[0], contract, diagnosticInputs, b => bindings.Add(b),
                    nativeParticleCameraPassDraw: true, originalSpsCameraBodyInputs: originalSpsBody,
                    nativeMixedGroupRenderer: contract.HasNativeMixedCameraParticleMaterialGroups ? renderer : null,
                    nativeMixedGroupSlot: contract.HasNativeMixedCameraParticleMaterialGroups ? 0 : -1);
                if (binding.UsesPairedParticleNativeMaterialBank)
                    (nativePairedBanks ??= new HashSet<PreviewMonoShaderContract>()).Add(contract);
                draws.Add(new Draw { State = state, Slot = 0, Submesh = 0, Bindings = binding, NativeMeshParticleStreamInputs = streamInputs });
            }
            state.PropertyBlocks = new PreviewParticlePropertyBlockGuard(slotContracts, nativePairedBanks);
            state.PropertyBlocks.Validate(renderer);
        }
        private void PrepareParticleCaptureTrail(ParticleSystemRenderer renderer, Material[] originals,
            PreviewMonoShaderContract[] trailContracts, bool diagnosticInputs, bool enableGeneratedTrailLighting)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            ValidateParticleCameraProfile(renderer, particle, null, trailOnly: true, allowTrailSortingOrder: enableGeneratedTrailLighting);
            if (originals.Length != 2 || !originals[1] || !originals[1].shader
                || renderer.sharedMaterial != originals[0] || renderer.trailMaterial != originals[1]
                || trailContracts.Length == 0 || trailContracts.Any(contract => contract.Capture == null
                    || !PreviewNativeParticleProfiles.CameraPass(contract)))
                throw new NotSupportedException("Native capture trails require the exact complete None-mode body0/trail1 array and selected capture contracts.");
            var bodyStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(bodyStreams);
            var trailStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveTrailVertexStreams(trailStreams);
            var slotContracts = new[] { Array.Empty<PreviewMonoShaderContract>(), trailContracts };
            var state = new RendererState { Renderer = renderer, ParticleRenderer = renderer, ParticleSystem = particle,
                Originals = originals, Routed = new[] { 1 }, NativeParticleCameraPasses = true, NativeCaptureTrail = true,
                OriginalMaterialShaders = originals.Select(material => material ? material.shader : null).ToArray(),
                OriginalMaterialInstancing = originals.Select(material => material && material.enableInstancing).ToArray(),
                OriginalParticleAncestors = ParticleAncestry(renderer.transform, registeredRoot.transform),
                OriginalTrailSortingOrder = renderer.sortingOrder, AllowTrailSortingOrder = enableGeneratedTrailLighting,
                OriginalParticleStreams = bodyStreams.ToArray(), OriginalTrailStreams = trailStreams.ToArray(),
                OriginalParticleRenderMode = renderer.renderMode, OriginalParticleAlignment = renderer.alignment,
                OriginalForceOff = renderer.forceRenderingOff, OriginalGpuInstancing = renderer.enableGPUInstancing,
                OriginalRenderingLayerMask = renderer.renderingLayerMask, OriginalTrailsEnabled = true,
                PropertyBlocks = new PreviewParticlePropertyBlockGuard(slotContracts) };
            state.PropertyBlocks.Validate(renderer);
            states.Add(state);
            bool missingTangent = trailContracts.Any(contract => contract.Channels.Contains(2)) && !trailStreams.Contains(ParticleSystemVertexStream.Tangent);
            if (missingTangent && enableGeneratedTrailLighting) state.GeneratedTrailLighting = new PreviewGeneratedTrailLighting(renderer, particle);
            foreach (var contract in trailContracts)
            {
                ValidateParticleStreams(renderer, contract, 1, permitProvenUnconsumedCaptureInputs: true, generatedTrailLighting: state.GeneratedTrailLighting != null);
                var binding = new PreviewMonoBindings(originals[1], contract, diagnosticInputs, b => bindings.Add(b), nativeParticleCameraPassDraw: true);
                draws.Add(new Draw { State = state, Slot = 1, Submesh = 1, Bindings = binding,
                    NativeMeshParticleStreamInputs = new Dictionary<string, object>
                    {
                        ["Source"] = "Original active native trail streams", ["Submesh"] = 1,
                        ["Streams"] = trailStreams.Select(stream => stream.ToString()).ToArray(),
                        ["NativeGeometryDeliveryQualified"] = false
                    } });
            }
        }
        internal static void ValidatePreparedPairedParticleCapture(ParticleSystemRenderer renderer, Material[] originals,
            PreviewMaterialPassSet passes)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            if (originals.Length != 1 || passes.Source != originals[0] || renderer.sharedMaterial != passes.Source
                || renderer.renderMode != ParticleSystemRenderMode.Billboard || passes.Contracts.Length != 1
                || !passes.Contracts[0].HasOriginalSpiPairedCaptureDepth
                || passes.Contracts[0].NativeVertexInputInheritance?.Matches(passes.Contracts[0]) != true)
                throw new NotSupportedException("Paired particle capture requires its exact original single-slot Billboard body and selected native input proof.");
            ValidateParticleCameraBodyProfile(renderer, particle, null, originals, passes.Contracts, diagnosticInputs: true, out _, out _);
            ValidateParticleCameraContract(renderer, null, passes.Contracts[0], diagnosticInputs: true, inheritOriginalNativeVertexInputs: true);
        }

        internal static void ValidateRetainedStockParticleBody(ParticleSystemRenderer renderer, ParticleSystem particle,
            Material[] originals, PreviewMonoShaderContract contract)
        {
            // Retained stock owns neither particle shadows nor optional diagnostic probe demand.
            ValidateParticleCameraBodyProfile(renderer, particle, null, originals, new[] { contract }, diagnosticInputs: false,
                out _, out _);
            if (renderer.renderMode != ParticleSystemRenderMode.Billboard && renderer.renderMode != ParticleSystemRenderMode.Stretch
                || originals.Length < 1 || originals.Length > 2
                || !originals[0] || originals.Length == 2 && !PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(renderer, particle, originals)
                || renderer.sharedMaterial != originals[0] || !PreviewNativeParticleProfiles.CameraPass(contract)
                || contract.NativeVertexInputInheritance?.Matches(contract) != true)
                throw new NotSupportedException("Retained stock body0 needs its actual Billboard/Stretch source, disabled trails and exact native body input inheritance.");
            ValidateParticleCameraContract(renderer, null, contract, diagnosticInputs: true, inheritOriginalNativeVertexInputs: true);
        }
        // The owning plan validates the complete shared array before this profile check.
        internal static void ValidateRetainedStockParticleBodyAndTrail(ParticleSystemRenderer renderer, ParticleSystem particle,
            Material[] originals, PreviewMonoShaderContract bodyContract, PreviewMonoShaderContract trailContract)
        {
            ValidateParticleCameraBodyProfile(renderer, particle, null, originals, new[] { bodyContract }, diagnosticInputs: false,
                out _, out _, enabledTrailPair: true);
            if (originals.Length != 2 || !originals[0] || !originals[1]
                || !PreviewNativeParticleProfiles.CameraPass(bodyContract) || !PreviewNativeParticleProfiles.CameraPass(trailContract)
                || bodyContract.NativeVertexInputInheritance?.Matches(bodyContract) != true
                || trailContract.NativeVertexInputInheritance?.Matches(trailContract) != true)
                throw new NotSupportedException("Retained stock body0/trail1 needs both exact native camera roles and independent unchanged input inheritance.");
            ValidateParticleCameraContract(renderer, null, bodyContract, diagnosticInputs: true, inheritOriginalNativeVertexInputs: true);
        }
        private static void ValidateParticleCameraBodyProfile(ParticleSystemRenderer renderer, ParticleSystem particle, Mesh mesh,
            Material[] originals, PreviewMonoShaderContract[] bodyContracts, bool diagnosticInputs,
            out bool unconsumedBlendProbes, out bool unconsumedShadows, bool enabledTrailPair = false)
        {
            unconsumedBlendProbes = diagnosticInputs && originals != null && originals.Length > 0 && originals[0]
                && bodyContracts != null && bodyContracts.Length > 0
                && renderer.lightProbeUsage == LightProbeUsage.BlendProbes
                && bodyContracts.All(contract => PreviewNativeParticleProfiles.CameraPassDoesNotConsumeLightProbes(contract, originals[0].HasProperty));
            unconsumedShadows = diagnosticInputs && originals != null && originals.Length > 0 && originals[0]
                && bodyContracts != null && bodyContracts.Length != 0
                && bodyContracts.All(contract => PreviewNativeParticleProfiles.CameraPassHasNoShadowDemand(contract, originals[0].HasProperty))
                && NativeCameraSourceHasNoShadowPass(originals[0].shader);
            ValidateParticleCameraProfile(renderer, particle, mesh, allowUnconsumedBlendProbes: unconsumedBlendProbes,
                allowBodySortingOrder: true, allowNativeParticleSort: true, allowUnconsumedShadows: unconsumedShadows,
                allowAxisBillboards: bodyContracts != null && bodyContracts.Length > 0 && bodyContracts.All(contract => contract != null && contract.Capture == null),
                enabledTrailPair: enabledTrailPair);
        }
        internal static void ValidateParticleCameraProfile(ParticleSystemRenderer renderer, ParticleSystem particle, Mesh mesh, bool trailOnly = false,
            bool allowTrailSortingOrder = false, bool allowUnconsumedBlendProbes = false, bool allowBodySortingOrder = false,
            bool allowNativeParticleSort = false, bool allowUnconsumedShadows = false, bool allowAxisBillboards = false,
            bool enabledTrailPair = false, int meshParticleCount = 1)
        {
            bool meshBody = renderer && renderer.renderMode == ParticleSystemRenderMode.Mesh;
            bool billboardBody = renderer && (allowAxisBillboards
                ? PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(renderer.renderMode)
                : renderer.renderMode == ParticleSystemRenderMode.Billboard || renderer.renderMode == ParticleSystemRenderMode.Stretch);
            bool lightProbeUsageSupported = renderer && (renderer.lightProbeUsage == LightProbeUsage.Off
                || !trailOnly && allowUnconsumedBlendProbes && renderer.lightProbeUsage == LightProbeUsage.BlendProbes);
            if (!renderer || !particle || (enabledTrailPair
                    ? renderer.renderMode != ParticleSystemRenderMode.Billboard || !particle.trails.enabled
                    : trailOnly ? renderer.renderMode != ParticleSystemRenderMode.None || !particle.trails.enabled
                    : (!meshBody && !billboardBody) || particle.trails.enabled)
                || meshBody && (renderer.meshCount != meshParticleCount || !mesh || renderer.mesh != mesh || mesh.subMeshCount != 1
                    || mesh.lodCount > 1 || mesh.GetTopology(0) != MeshTopology.Triangles)
                || (allowNativeParticleSort ? !Enum.IsDefined(typeof(ParticleSystemSortMode), renderer.sortMode) : renderer.sortMode != ParticleSystemSortMode.None)
                || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>()
                || renderer.sortingLayerID != 0 || (!(trailOnly ? allowTrailSortingOrder : allowBodySortingOrder) && renderer.sortingOrder != 0) || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0
                || (allowUnconsumedShadows ? renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly : renderer.shadowCastingMode != ShadowCastingMode.Off || renderer.receiveShadows)
                || !lightProbeUsageSupported || renderer.reflectionProbeUsage != ReflectionProbeUsage.Off)
                throw new NotSupportedException(enabledTrailPair
                    ? "Retained stock particle pairs need an original Billboard body/enabled trail pair without batching/LOD/sorting groups/lightmaps/shadows/probes."
                        + ParticleCameraProfileSettings(renderer, particle, mesh)
                    : trailOnly ? "Native capture trails need an original None-mode emitter with enabled trails and no batching/LOD/custom sorting/lightmaps/shadows/probes."
                        + ParticleCameraProfileSettings(renderer, particle, mesh)
                    : "Native particle camera passes need an original single-mesh triangle body or qualified native billboard mode, disabled trails, and no batching/LOD/sorting groups/lightmaps or consumed shadow/probe demands."
                        + ParticleCameraProfileSettings(renderer, particle, mesh));
        }
        private static bool NativeCameraSourceHasNoShadowPass(Shader shader)
            => shader && shader.isSupported && shader.subshaderCount == 1 && shader.GetPassCountInSubshader(0) == 1 && shader.passCount == 1
                && string.IsNullOrEmpty(shader.FindPassTagValue(0, new ShaderTagId("LightMode")).name);

        private static string ParticleCameraProfileSettings(ParticleSystemRenderer renderer, ParticleSystem particle, Mesh mesh)
        {
            if (!renderer || !particle) return " Native renderer or emitter is missing.";
            return $" Native settings: renderer='{NativeRendererPath(renderer.transform)}' (instance {renderer.GetInstanceID()}), particle={particle.GetInstanceID()}, renderMode={renderer.renderMode}, alignment={renderer.alignment}, trails={particle.trails.enabled}, trailMode={particle.trails.mode}, simulationSpace={particle.main.simulationSpace}, scalingMode={particle.main.scalingMode}, meshCount={renderer.meshCount}, mesh={(mesh ? mesh.GetInstanceID().ToString() : "<none>")}, submeshes={(mesh ? mesh.subMeshCount.ToString() : "<none>")}, sortMode={renderer.sortMode}, staticBatch={renderer.isPartOfStaticBatch}, isStatic={renderer.gameObject.isStatic}, propertyBlock={renderer.HasPropertyBlock()}, LOD={renderer.GetComponentInParent<LODGroup>() != null}, sortingGroup={renderer.GetComponentInParent<SortingGroup>() != null}, sortingLayer={renderer.sortingLayerID}, sortingOrder={renderer.sortingOrder}, priority={renderer.rendererPriority}, lightmap={renderer.lightmapIndex}, realtimeLightmap={renderer.realtimeLightmapIndex}, shadows={renderer.shadowCastingMode}, receiveShadows={renderer.receiveShadows}, lightProbes={renderer.lightProbeUsage}, reflectionProbes={renderer.reflectionProbeUsage}, gpuInstancing={renderer.enableGPUInstancing}, forceOff={renderer.forceRenderingOff}.";
        }
        private static bool HasUnmappedParticleCaptureChannels(PreviewMonoShaderContract contract)
            => contract.Capture != null && contract.Channels.Any(channel => channel < 0 || channel > 4);

        private static IReadOnlyDictionary<string, object> ValidateParticleCameraContract(ParticleSystemRenderer renderer, Mesh mesh,
            PreviewMonoShaderContract contract, bool diagnosticInputs, bool inheritOriginalNativeVertexInputs = false)
        {
            if (!diagnosticInputs || !PreviewNativeParticleProfiles.CameraPass(contract))
                throw new NotSupportedException("Native particle camera-pass metadata cannot supply the exact native per-draw/current-camera inputs.");
            if (contract.HasOriginalSpiPairedCaptureDepth && renderer.enableGPUInstancing)
                throw new NotSupportedException("Paired particle depth/capture requires Unity's ordinary native particle geometry with GPU object instancing disabled.");
            if (inheritOriginalNativeVertexInputs && contract.NativeVertexInputInheritance != null)
            {
                if (!contract.NativeVertexInputInheritance.Matches(contract)
                    || contract.Capture != null && !PreviewNativeVertexInputInheritance.SupportsCaptureBody(0,
                        renderer.renderMode, renderer.GetComponent<ParticleSystem>().trails.enabled, contract))
                    throw new NotSupportedException("Native body input inheritance requires its exact input ABI certificate and supported original body route.");
                var inheritedStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(inheritedStreams);
                return new Dictionary<string, object>
                {
                    ["PassIndex"] = contract.PassIndex, ["RequiredOriginalChannels"] = contract.Channels.ToArray(),
                    ["NativeActiveStreams"] = inheritedStreams.Select(stream => stream.ToString()).ToArray(),
                    ["OriginalMeshId"] = mesh ? (object)mesh.GetInstanceID() : null,
                    ["NativeGpuSettingRetained"] = renderer.enableGPUInstancing,
                    ["Proof"] = contract.NativeVertexInputInheritance.Diagnostics("Original disabled-trail single-body ParticleSystemRenderer geometry via qualified native DrawRenderer submesh0"),
                    ["NumericInputValuesVerified"] = false
                };
            }
            if (HasUnmappedParticleCaptureChannels(contract))
                throw new NotSupportedException("Native particle capture requires a proved original producer for every consumed channel; additional UV channels have no mapped source stream.");
            // The engine retains original particle expansion. A tangent must exist in the
            // authored stream or mesh; absent UV channels retain the existing diagnostic native-binding policy.
            var streams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(streams);
            if (contract.Channels.Contains(2) && !streams.Contains(ParticleSystemVertexStream.Tangent)
                && (!mesh || !mesh.HasVertexAttribute(VertexAttribute.Tangent)))
                throw new NotSupportedException("Native particle camera passes have no original tangent producer; no stream is invented.");
            if (mesh) ValidateMeshChannels(mesh, contract, diagnosticInputs);
            var observed = ObserveNativeMeshParticleStreams(renderer, contract).ToDictionary(pair => pair.Key, pair => pair.Value);
            if (!mesh && contract.Channels.Contains(1) && !streams.Contains(ParticleSystemVertexStream.Normal)
                || contract.Channels.Contains(3) && !streams.Contains(ParticleSystemVertexStream.Color))
                throw new NotSupportedException("Native particle camera passes lack a consumed original normal/color stream; no channel is supplied.");
            observed["OriginalMeshId"] = mesh ? (object)mesh.GetInstanceID() : null;
            observed["OriginalMeshAttributes"] = mesh ? mesh.GetVertexAttributes().Select(attribute => new
                { Attribute = attribute.attribute.ToString(), Format = attribute.format.ToString(), attribute.dimension, attribute.stream }).ToArray() : null;
            observed["NativeGpuSettingRetained"] = renderer.enableGPUInstancing;
            observed["Policy"] = "Diagnostic native DrawRenderer camera passes: original emitter, mesh, stream choices and GPU setting retained; exact pass override has independent compiled inputs. Original mesh tangent is retained when its active stream is absent. Missing UV channels use the existing diagnostic native-binding policy without values or substitute streams. Native generated buffers and GPU delivery remain unqualified.";
            return observed;
        }
        private void PrepareNativeMeshParticleProbe(ParticleSystemRenderer renderer, Material[] originals, int[] routed,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses, bool diagnosticInputs)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            var mesh = renderer.mesh;
            var body = originals.Length == 0 ? null : originals[0];
            bool bodyGetterEvaluated = diagnosticInputs && particle && !particle.trails.enabled && (originals.Length == 1 || originals.Length == 2 && !originals[1])
                && body && routed.Length == 1 && routed[0] == 0;
            var bodyGetter = bodyGetterEvaluated ? renderer.sharedMaterial : null;
            // Trails are disabled in this profile. Their getter may instantiate an unused
            // Material; the actual shared array shape is preserved without reading it.
            bool trailGetterEvaluated = false;
            Material trailGetter = null;
            var currentMaterials = renderer.sharedMaterials;
            bool familyFound = body && materialPasses.TryGetValue(body, out var foundFamily);
            var family = familyFound ? materialPasses[body] : null;
            var predicates = new Dictionary<string, bool?>
            {
                ["DiagnosticInputs"] = diagnosticInputs, ["ParticleExists"] = particle,
                ["TrailsDisabled"] = particle && !particle.trails.enabled,
                ["OneOrTwoOriginalSlots"] = originals.Length == 1 || originals.Length == 2, ["OriginalBodyPresent"] = body,
                ["OriginalUnusedTrailNullWhenPresent"] = originals.Length < 2 || !originals[1],
                ["RoutedBodyOnly"] = routed.Length == 1 && routed[0] == 0,
                ["BodyGetterMatchesOriginalSlot"] = bodyGetterEvaluated ? (bool?)(bodyGetter == body) : null,
                ["ExactBodyFamilyFound"] = familyFound,
                ["FamilyCameraPasses0And2"] = family != null && family.CameraPassIndices.SequenceEqual(new[] { 0, 2 })
            };
            var admission = new Dictionary<string, object>
            {
                ["RendererId"] = renderer.GetInstanceID(), ["RendererName"] = renderer.name,
                ["RendererPath"] = NativeRendererPath(renderer.transform),
                ["DiagnosticInputs"] = diagnosticInputs, ["ParticleId"] = particle ? particle.GetInstanceID() : 0,
                ["TrailsEnabled"] = particle ? (bool?)particle.trails.enabled : null,
                ["OriginalMaterialSlotCount"] = originals.Length,
                ["TrailInputPolicy"] = "Disabled trail has no rendered input; retain body-only or body-plus-null shared array without an instancing trail getter",
                ["OriginalMaterials"] = originals.Select(MaterialIdentity).ToArray(),
                ["OriginalMaterialIds"] = originals.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["BodyGetterEvaluated"] = bodyGetterEvaluated, ["TrailGetterEvaluated"] = trailGetterEvaluated,
                ["BodyGetter"] = MaterialIdentity(bodyGetter), ["BodyGetterId"] = bodyGetter ? bodyGetter.GetInstanceID() : 0,
                ["TrailGetter"] = MaterialIdentity(trailGetter), ["TrailGetterId"] = trailGetter ? trailGetter.GetInstanceID() : 0,
                ["MaterialArrayAfterGetters"] = currentMaterials.Select(MaterialIdentity).ToArray(),
                ["MaterialIdsAfterGetters"] = currentMaterials.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["MaterialArrayUnchangedAfterGetters"] = currentMaterials.SequenceEqual(originals),
                ["RoutedSlots"] = routed.ToArray(), ["BodyFamilyFound"] = familyFound,
                ["FamilySourceId"] = family != null && family.Source ? family.Source.GetInstanceID() : 0,
                ["FamilySourceMatchesOriginalBody"] = family != null && family.Source == body,
                ["FamilyCameraPasses"] = family?.CameraPassIndices,
                ["FamilyContractPasses"] = family?.Contracts.Select(contract => contract.PassIndex).ToArray(),
                ["KnownFamilyMaterialIds"] = materialPasses.Keys.Select(material => material ? material.GetInstanceID() : 0).ToArray(),
                ["AdmissionPredicates"] = predicates,
                ["FailedPredicates"] = predicates.Where(pair => pair.Value == false).Select(pair => pair.Key).ToArray(),
                ["Policy"] = "Read-only admission capture before rejection. Native property getter identities are recorded; no material, stream or module setter is called. Geometry and shader delivery remain unobserved."
            };
            owner.ObserveNativeMeshParticleAdmission(admission);
            if (predicates.Any(pair => pair.Value == false))
                throw new NotSupportedException("Native mesh-particle probe requires the exact body base0/Outline2 family with disabled trails and its original body-only or body-plus-null array."
                    + " Renderer " + admission["RendererPath"] + " (instance " + renderer.GetInstanceID() + "), failed=["
                    + string.Join(",", predicates.Where(pair => pair.Value == false).Select(pair => pair.Key)) + "]"
                    + ", diagnostic=" + diagnosticInputs + ", particle=" + (bool)particle + ", trails=" + admission["TrailsEnabled"]
                    + ", originals=[" + string.Join(";", originals.Select(MaterialIdentity)) + "]"
                    + ", bodyGetter=" + MaterialIdentity(bodyGetter) + ", trailGetter=" + MaterialIdentity(trailGetter)
                    + ", current=[" + string.Join(";", currentMaterials.Select(MaterialIdentity)) + "]"
                    + ", routed=[" + string.Join(",", routed) + "]"
                    + ", familyFound=" + familyFound + ", familySource=" + admission["FamilySourceId"]
                    + ", familyPasses=[" + string.Join(",", family?.CameraPassIndices ?? new int[0]) + "]");
            ValidateNativeMeshParticleProfile(renderer, particle, mesh);
            var originalStreams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(originalStreams);
            var state = new RendererState { Renderer = renderer, ParticleRenderer = renderer, ParticleSystem = particle,
                Mesh = mesh, Originals = originals, Routed = routed, NativeMeshParticleProbe = true, OriginalParticleStreams = originalStreams.ToArray(),
                OriginalForceOff = renderer.forceRenderingOff, OriginalGpuInstancing = renderer.enableGPUInstancing,
                OriginalRenderingLayerMask = renderer.renderingLayerMask, OriginalTrailsEnabled = false,
                PropertyBlocks = new PreviewParticlePropertyBlockGuard(new[] { family.Contracts }) };
            state.PropertyBlocks.Validate(renderer);
            states.Add(state);
            foreach (var contract in family.Contracts)
            {
                var streamInputs = ValidateNativeMeshParticleContract(renderer, contract);
                var binding = new PreviewMonoBindings(originals[0], contract, diagnosticInputs, b => bindings.Add(b), nativeMeshParticleDraw: true);
                draws.Add(new Draw { State = state, Slot = 0, Submesh = 0, Bindings = binding, NativeMeshParticleStreamInputs = streamInputs });
            }
        }
        private static void ValidateNativeMeshParticleProfile(ParticleSystemRenderer renderer, ParticleSystem particle, Mesh mesh)
        {
            if (!renderer || !particle || renderer.renderMode != ParticleSystemRenderMode.Mesh || renderer.meshCount != 1 || !mesh || renderer.mesh != mesh
                || mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles || particle.main.maxParticles != 1 || particle.trails.enabled
                || renderer.sortMode != ParticleSystemSortMode.None || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>()
                || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0 || renderer.shadowCastingMode != ShadowCastingMode.Off
                || renderer.receiveShadows || renderer.lightProbeUsage != LightProbeUsage.Off || renderer.reflectionProbeUsage != ReflectionProbeUsage.Off)
                throw new NotSupportedException("Native mesh-particle probe requires its original one-particle triangle mesh body without trails, batching, LOD, custom sorting, lightmaps, shadows or probes.");
        }
        private static IReadOnlyDictionary<string, object> ValidateNativeMeshParticleContract(ParticleSystemRenderer renderer, PreviewMonoShaderContract contract)
        {
            PreviewMonoBindings.ValidateNativeMeshParticleLayout(contract);
            if (contract.MaterialPassSelection == null || !contract.OriginalSpsView || !contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("Native mesh-particle probe requires exact FPFC ForwardBase material camera-pass metadata.");
            return ObserveNativeMeshParticleStreams(renderer, contract);
        }
        private static IReadOnlyDictionary<string, object> ObserveNativeMeshParticleStreams(ParticleSystemRenderer renderer, PreviewMonoShaderContract contract)
        {
            var streams = new List<ParticleSystemVertexStream>(); renderer.GetActiveVertexStreams(streams);
            // Preserve Unity's declared stream order. Unity's documented UV2 stream packs into
            // TEXCOORD0.zw; AnimBlend additionally supplies TEXCOORD1.x only when declared.
            var layout = PreviewNativeParticleStreams.Classify(streams);
            bool uv2WithoutAnimBlend = layout == PreviewNativeParticleStreamLayout.Uv2;
            bool flipbook = layout == PreviewNativeParticleStreamLayout.Flipbook;
            if (layout == PreviewNativeParticleStreamLayout.Unmapped)
            {
                var sharedMaterial = renderer.sharedMaterial;
                var selectedSource = contract.MaterialPassSelection?.Source;
                throw new NotSupportedException("Native mesh-particle probe has no proved mapping for the actual packed stream layout [" + string.Join(",", streams) + "]. Original streams remain unchanged."
                    + " Renderer '" + NativeRendererPath(renderer.transform) + "' (instance " + renderer.GetInstanceID()
                    + "), supportsMeshInstancing=<unavailable in player API>, enableGPUInstancing=" + renderer.enableGPUInstancing
                    + ", sharedMaterial=" + MaterialIdentity(sharedMaterial)
                    + ", sharedShaderId=" + (sharedMaterial && sharedMaterial.shader ? sharedMaterial.shader.GetInstanceID() : 0)
                    + ", sharedMaterialInstancing=" + (sharedMaterial ? (bool?)sharedMaterial.enableInstancing : null)
                    + ", selectedSource=" + MaterialIdentity(selectedSource)
                    + ", selectedShaderId=" + (selectedSource && selectedSource.shader ? selectedSource.shader.GetInstanceID() : 0)
                    + ", selectedSourceInstancing=" + (selectedSource ? (bool?)selectedSource.enableInstancing : null) + ".");
            }
            var missing = new List<string>(); var present = new List<string>();
            foreach (int channel in contract.Channels)
            {
                switch (channel)
                {
                    case 0: present.Add("Position -> POSITION.xyz; native POSITION.w unqualified"); break;
                    case 1:
                        if (streams.Contains(ParticleSystemVertexStream.Normal)) present.Add("Normal -> NORMAL.xyz");
                        else missing.Add("Normal/NORMAL.xyz");
                        break;
                    case 2:
                        if (streams.Contains(ParticleSystemVertexStream.Tangent)) present.Add("Tangent -> TANGENT.xyzw");
                        else missing.Add("Tangent/TANGENT.xyzw");
                        break;
                    case 3: present.Add("Color -> COLOR.xyzw"); break;
                    case 4: present.Add(flipbook || uv2WithoutAnimBlend ? "UV -> TEXCOORD0.xy; UV2 -> TEXCOORD0.zw" : "UV -> TEXCOORD0.xy"); break;
                    case 5: missing.Add(flipbook ? "TEXCOORD1.yzw; native AnimBlend only supplies x" : "TexCoord1/TEXCOORD1.xy"); break;
                    case 6: missing.Add("TexCoord2/TEXCOORD2.xy"); break;
                    case 7: missing.Add("TexCoord3/TEXCOORD3.xy"); break;
                    default: throw new NotSupportedException("Native mesh-particle probe has no qualified original channel mapping for " + channel + ".");
                }
            }
            return new Dictionary<string, object>
            {
                ["PassIndex"] = contract.PassIndex, ["RequiredOriginalChannels"] = contract.Channels.ToArray(),
                ["NativeActiveStreams"] = streams.Select(stream => stream.ToString()).ToArray(),
                ["PresentDeclaredMappings"] = present.ToArray(), ["MissingConsumedChannels"] = missing.ToArray(),
                ["NativeMissingValuesAndDeliveryQualified"] = false,
                ["Policy"] = "Exact-source FPFC native mesh-particle diagnostic only: original stream choices retained; missing Tangent/UV1/UV2/UV3 delegated to native binding without any value, stream or mesh substitution. Present declared semantics mapped explicitly; actual generated buffer, POSITION.w and shader delivery unqualified. Only canonical, Position/Color/UV, documented Position/Normal/Color/UV/UV2, and documented Position/Color/UV/UV2/AnimBlend layouts are recognized; other packed layouts reject.",
                ["UvPackingReference"] = "https://docs.unity3d.com/6000.3/Documentation/Manual/PartSysVertexStreams.html"
            };
        }
        private static string NativeRendererPath(Transform transform)
        {
            var path = transform.name + "[" + transform.GetSiblingIndex() + "]";
            while (transform.parent) { transform = transform.parent; path = transform.name + "[" + transform.GetSiblingIndex() + "]/" + path; }
            return path;
        }
        private static string MaterialIdentity(Material material)
            => material ? material.name + " (instance " + material.GetInstanceID() + ", Shader '" + (material.shader ? material.shader.name : "<none>") + "')" : "<null>";
        private static void ValidateParticleProfile(ParticleSystemRenderer renderer, ParticleSystem particle, bool nativeStarNest = false,
            bool unconsumedTrailBlendProbes = false, bool originalTrailAlignment = false, bool nativeTransparentOrder = false,
            bool unconsumedTrailShadows = false)
        {
            if (nativeStarNest) PreviewNativeStarNestParticles.ValidateGeometry(renderer, particle);
            // None emits no body geometry. The native trail draw retains its authored
            // alignment; accepting that setting does not orient or rebuild any vertices.
            bool nativeTrail = originalTrailAlignment && renderer && particle
                && renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled
                && Enum.IsDefined(typeof(ParticleSystemRenderSpace), renderer.alignment);
            if (!renderer || !particle || (renderer.renderMode != ParticleSystemRenderMode.Billboard && !(renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled)
                    && !(nativeStarNest && renderer.renderMode == ParticleSystemRenderMode.Mesh))
                || renderer.alignment != ParticleSystemRenderSpace.View && !nativeTrail && !(nativeStarNest && renderer.alignment == ParticleSystemRenderSpace.World)
                || renderer.sortMode != ParticleSystemSortMode.None
                || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic || renderer.GetComponentInParent<LODGroup>()
                || renderer.GetComponentInParent<SortingGroup>() || renderer.sortingLayerID != 0 || (!nativeTransparentOrder && renderer.sortingOrder != 0) || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0 || renderer.shadowCastingMode != ShadowCastingMode.Off
                || renderer.receiveShadows && !(unconsumedTrailShadows && renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled)
                || renderer.lightProbeUsage != LightProbeUsage.Off
                    && !(unconsumedTrailBlendProbes && renderer.renderMode == ParticleSystemRenderMode.None && particle.trails.enabled
                        && renderer.lightProbeUsage == LightProbeUsage.BlendProbes)
                || renderer.reflectionProbeUsage != ReflectionProbeUsage.Off)
                throw new NotSupportedException("Native particle preview requires an original billboard emitter or enabled trail-only None emitter with no consumed shader overrides/batching/LOD/custom sorting/lightmaps/shadows/probe inputs."
                    + (!renderer || !particle ? " Native renderer or emitter is missing." :
                        $" Native settings: renderMode={renderer.renderMode}, alignment={renderer.alignment}, sortMode={renderer.sortMode}, trails={particle.trails.enabled}, staticBatch={renderer.isPartOfStaticBatch}, isStatic={renderer.gameObject.isStatic}, propertyBlock={renderer.HasPropertyBlock()}, LOD={renderer.GetComponentInParent<LODGroup>() != null}, sortingGroup={renderer.GetComponentInParent<SortingGroup>() != null}, sortingLayer={renderer.sortingLayerID}, sortingOrder={renderer.sortingOrder}, priority={renderer.rendererPriority}, lightmap={renderer.lightmapIndex}, realtimeLightmap={renderer.realtimeLightmapIndex}, shadows={renderer.shadowCastingMode}, receiveShadows={renderer.receiveShadows}, lightProbes={renderer.lightProbeUsage}, reflectionProbes={renderer.reflectionProbeUsage}."));
        }
        private static void ValidateParticleContract(ParticleSystemRenderer renderer, PreviewMonoShaderContract contract, int slot,
            bool trailOnly = false, bool billboard160 = false, bool billboardBodyAndTrail = false, bool inheritOriginalNativeVertexInputs = false)
        {
            bool nativeStarNest = PreviewNativeStarNestParticles.HasLayout(contract);
            if (!nativeStarNest) PreviewMonoBindings.ValidateNativeParticleLayout(contract, trailOnly || billboardBodyAndTrail, billboard160);
            else PreviewNativeStarNestParticles.ValidateGeometry(renderer, renderer.GetComponent<ParticleSystem>());
            if (trailOnly && (slot != 1 || renderer.renderMode != ParticleSystemRenderMode.None))
                throw new NotSupportedException("Trail-only native delivery retains only the original enabled trail slot1.");
            if (contract.HasSelectedOriginal2021NativeTrailCapability)
                PreviewOriginal2021NativeTrailCohort.RequireEmitter(trailOnly && slot == 1 && renderer.renderMode == ParticleSystemRenderMode.None
                    && renderer.GetComponent<ParticleSystem>().trails.enabled);
            if (billboard160 && (renderer.renderMode != ParticleSystemRenderMode.Billboard || slot != 0))
                throw new NotSupportedException("Native matrix-prefix160 delivery requires the original billboard body slot0.");
            bool soleUntaggedTrail = trailOnly && contract.IsSoleUntaggedPrimaryPass && contract.NativeScheduling != null;
            bool billboardPairPass = billboardBodyAndTrail && (slot == 0 || slot == 1)
                && renderer.renderMode == ParticleSystemRenderMode.Billboard && contract.IsSoleUntaggedPrimaryPass
                && contract.NativeScheduling?.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail
                && contract.NativeBillboardBodyTrailFamily && PreviewNativeParticleProfiles.BillboardBodyTrail(contract);
            if (!contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) && !soleUntaggedTrail && !billboardPairPass)
                throw new NotSupportedException("Native particle viewer requires an exact converted ForwardBase pass or the matching owner-kind receipt for its sole untagged trail/Billboard body-and-trail route; other services remain unfulfilled."
                    + " Renderer '" + (renderer ? NativeRendererPath(renderer.transform) : "<missing>")
                    + "', material slot " + slot + ", " + MaterialIdentity(contract.MaterialPassSelection?.Source
                        ?? (renderer ? renderer.sharedMaterials.ElementAtOrDefault(slot) : null))
                    + ", report '" + contract.Report.SerializedFile + "':" + contract.Report.ShaderPathId
                    + ", pass=" + contract.PassIndex + ", LightMode='" + contract.LightMode
                    + "', trailOnly=" + trailOnly + ", billboard160=" + billboard160
                    + ", privateScheduling=" + (contract.NativeScheduling != null) + ".");
            var shader = renderer.sharedMaterials[slot].shader;
            if (contract.NativeScheduling != null)
            {
                if (shader != contract.NativeSchedulingSourceShader && shader != contract.NativeSchedulingShader
                    || contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail && (!trailOnly || slot != 1)
                    || contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail && !billboardPairPass)
                    throw new NotSupportedException("The owned particle slot no longer uses its exact original or owner-kind private Shader.");
                shader = contract.NativeSchedulingShader;
            }
            using (var projection = PreviewMonoShaderRuntime.PrepareNativeLayout(shader, contract))
            for (int pass = 0; pass < contract.PrimaryPassCount; pass++)
            {
                int nativePass = projection.NativePrimaryPass(pass);
                var mode = nativePass >= 0 ? projection.NativePrimaryMode(nativePass) : contract.NativePassLayouts[0][pass].LightMode;
                if (nativeStarNest)
                {
                    if (contract.PrimaryPassCount != StarNestParticlePassModes.Length || !mode.Equals(StarNestParticlePassModes[pass], StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("Native StarNest authored pass ownership changed; only the exact ForwardBase is scheduled.");
                    continue;
                }
                bool inactiveMeta = mode.Equals("Meta", StringComparison.OrdinalIgnoreCase)
                    && (billboard160 && contract.Report.RuntimeRequirements.Any(requirement => requirement.Kind == "LegacyMetaPassProducer"
                        && requirement.SubShaderIndex == 0 && requirement.PassIndex == pass)
                        || trailOnly && PreviewNativeParticleProfiles.IsOrdinarySourceMetaPass(contract, pass));
                bool inactiveShadow = mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)
                    && renderer.shadowCastingMode == ShadowCastingMode.Off
                    && (!renderer.receiveShadows || trailOnly && contract.NativeTrailNoShadow?.MatchesResolved(contract) == true);
                bool selectedPrivatePass = pass == 0 && contract.NativeScheduling != null
                    && mode == contract.NativeScheduling.NativeLightMode
                    && (soleUntaggedTrail && contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.NoneModeTrail
                        || billboardPairPass && contract.NativeScheduling.OwnerKind == PreviewNativeSchedulingOwnerKind.BillboardBodyAndTrail);
                if (!mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) && !mode.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                    && !selectedPrivatePass && !inactiveShadow && !inactiveMeta)
                    throw new NotSupportedException("Native particle Shader has an unserviced pass outside its guarded camera or inactive ShadowCaster profile.");
            }
            ValidateParticleStreams(renderer, contract, slot, inheritOriginalNativeVertexInputs: inheritOriginalNativeVertexInputs);
        }
        private static void ValidateParticleStreams(ParticleSystemRenderer renderer, PreviewMonoShaderContract contract, int slot,
            bool permitProvenUnconsumedCaptureInputs = false, bool generatedTrailLighting = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (inheritOriginalNativeVertexInputs && contract.NativeVertexInputInheritance != null)
            {
                if (permitProvenUnconsumedCaptureInputs || generatedTrailLighting || !contract.NativeVertexInputInheritance.Matches(contract))
                    throw new NotSupportedException("Native vertex input inheritance lost its exact unchanged RendererList contract.");
                return;
            }
            var streams = new List<ParticleSystemVertexStream>();
            if (slot == 0) renderer.GetActiveVertexStreams(streams); else renderer.GetActiveTrailVertexStreams(streams);
            foreach (int sourceChannel in contract.Channels)
            {
                int channel = contract.LegacyParticleChannels?.Canonical(sourceChannel) ?? sourceChannel;
                if (permitProvenUnconsumedCaptureInputs && slot == 1 && contract.Capture != null
                    && contract.UnconsumedVertexInputs?.ContainsKey(sourceChannel) == true) continue;
                if (channel == 2 && generatedTrailLighting && slot == 1 && contract.Capture != null) continue;
                ParticleSystemVertexStream stream;
                switch (channel)
                {
                    case 0: stream = ParticleSystemVertexStream.Position; break;
                    case 1: stream = ParticleSystemVertexStream.Normal; break;
                    case 2 when permitProvenUnconsumedCaptureInputs && slot == 1 && contract.Capture != null: stream = ParticleSystemVertexStream.Tangent; break;
                    case 3: stream = ParticleSystemVertexStream.Color; break;
                    case 4: stream = ParticleSystemVertexStream.UV; break;
                    default: throw new NotSupportedException("Native particle viewer has no proven stream mapping for channel " + channel + ".");
                }
                if (!streams.Contains(stream)) throw new NotSupportedException("Native particle " + (slot == 0 ? "body" : "trail") + " stream lacks required " + stream + "; no stream is invented.");
            }
        }
        // Only complete controlled static draws describe every consumed slot input.
        // Mixed/native companions retain their existing blanket block restriction.
        private void ValidateStaticPropertyBlocks(RendererState state)
        {
            if (state.StaticPropertyBlocks == null)
            {
                var slotBindings = Enumerable.Range(0, state.Originals.Length).Select(slot => draws
                    .Where(draw => draw.State == state && draw.Slot == slot).Select(draw => draw.Bindings).ToArray()).ToArray();
                var slotContracts = Enumerable.Range(0, state.Originals.Length).Select(slot => draws
                    .Where(draw => draw.State == state && draw.Slot == slot)
                    .SelectMany(draw => draw.NullablePassContracts ?? new[] { draw.Bindings.Contract }).ToArray()).ToArray();
                var supplied = slotBindings.Select(values =>
                {
                    var consumed = values.Select(binding => PreviewParticlePropertyBlockGuard.InputNames.Read(binding.Contract)).ToArray();
                    return consumed.SelectMany(input => input.Properties).Distinct(StringComparer.Ordinal)
                        .Where(name => values.Where((binding, pass) => consumed[pass].Properties.Contains(name))
                            .All(binding => binding.SuppliesStaticProperty(name))).ToArray();
                }).ToArray();
                var nativeRetained = slotContracts.Select(values => values.SelectMany(contract => contract.Buffers.SelectMany(buffer => buffer.Fields
                        .Select(field => new { contract, buffer, field }))).GroupBy(input => input.field.Name, StringComparer.Ordinal)
                    .Where(group => group.All(input => input.contract.NativeRendererPropertyBlocks && input.contract.RetainsNativeMaterialBuffer(input.buffer.Name)
                            && !(input.contract.UsesStaticMainLightColor && input.field.Name == "_LightColor0")
                            && !(input.contract.HasLegacyFogEndpoints && (input.field.Name == "unity_FogStart" || input.field.Name == "unity_FogEnd")))
                        && !values.Any(contract => contract.StateProperties.Contains(group.Key) || contract.Textures.Any(texture => texture.Name == group.Key)))
                    .Select(group => group.Key).ToArray()).ToArray();
                state.StaticPropertyBlocks = new PreviewRendererPropertyBlockGuard(slotContracts, supplied, nativeRetained, sourceMaterials: state.Originals);
                foreach (var binding in slotBindings.SelectMany(values => values)) binding.BindStaticPropertyGuard(state.StaticPropertyBlocks);
            }
            state.StaticPropertyBlocks.Validate(state.Renderer);
        }
        internal static void ValidateProfile(MeshRenderer renderer, Mesh mesh, bool allowControlledPropertyBlocks = false,
            bool allowNativeNullableQuads = false)
        {
            if (!renderer || !mesh || mesh.subMeshCount < 1 || mesh.lodCount > 1 || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || (!allowControlledPropertyBlocks && renderer.HasPropertyBlock()) || renderer.additionalVertexStreams || renderer.enlightenVertexStream || renderer.GetComponentInParent<LODGroup>()
                || renderer.GetComponentInParent<SortingGroup>() || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0 || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                throw new NotSupportedException("Controlled MONO preview needs original triangle MeshRenderers without skinning/particles, unqualified property blocks, batching, LOD/sorting groups, lightmaps, additional streams or custom sorting."
                    + " Renderer='" + (renderer ? NativeRendererPath(renderer.transform) : "<null>")
                    + "', rendererId=" + (renderer ? renderer.GetInstanceID() : 0)
                    + ", meshId=" + (mesh ? mesh.GetInstanceID() : 0)
                    + ", submeshCount=" + (mesh ? mesh.subMeshCount : 0) + ", meshLodCount=" + (mesh ? mesh.lodCount : 0)
                    + ", staticBatch=" + (renderer && renderer.isPartOfStaticBatch) + ", gameObjectStatic=" + (renderer && renderer.gameObject.isStatic)
                    + ", allowControlledPropertyBlocks=" + allowControlledPropertyBlocks + ", hasPropertyBlock=" + (renderer && renderer.HasPropertyBlock())
                    + ", additionalVertexStreams=" + (renderer && renderer.additionalVertexStreams)
                    + ", enlightenVertexStream=" + (renderer && renderer.enlightenVertexStream)
                    + ", parentLodGroupId=" + (renderer ? renderer.GetComponentInParent<LODGroup>()?.GetInstanceID() ?? 0 : 0)
                    + ", parentSortingGroupId=" + (renderer ? renderer.GetComponentInParent<SortingGroup>()?.GetInstanceID() ?? 0 : 0)
                    + ", sortingLayerId=" + (renderer ? renderer.sortingLayerID : 0) + ", sortingOrder=" + (renderer ? renderer.sortingOrder : 0)
                    + ", rendererPriority=" + (renderer ? renderer.rendererPriority : 0)
                    + ", lightmapIndex=" + (renderer ? renderer.lightmapIndex : -1) + ", realtimeLightmapIndex=" + (renderer ? renderer.realtimeLightmapIndex : -1)
                    + ", shadowCastingMode=" + (renderer ? renderer.shadowCastingMode.ToString() : "<null>") + ".");
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                var topology = mesh.GetTopology(i);
                if (topology != MeshTopology.Triangles && (!allowNativeNullableQuads || topology != MeshTopology.Quads))
                    throw new NotSupportedException("Controlled MONO preview does not synthesize unsupported mesh topology.");
                if (allowNativeNullableQuads && topology == MeshTopology.Quads) ValidateNativeNullableQuad(mesh, i);
            }
        }
        // Only the already-qualified nullable native carrier path opts in. Its owner
        // snapshots these descriptors and replays this check before native culling.
        private static void ValidateNativeNullableQuad(Mesh mesh, int index)
        {
            var submesh = mesh.GetSubMesh(index);
            if (submesh.topology != MeshTopology.Quads || submesh.indexStart < 0 || submesh.indexCount < 0
                || (long)submesh.indexStart + submesh.indexCount > int.MaxValue || submesh.indexCount % 4 != 0
                || mesh.GetIndexStart(index) != (uint)submesh.indexStart || mesh.GetIndexCount(index) != (uint)submesh.indexCount
                || mesh.GetBaseVertex(index) != unchecked((uint)submesh.baseVertex)
                || submesh.firstVertex < 0 || submesh.vertexCount < 0
                || (long)submesh.firstVertex + submesh.vertexCount > mesh.vertexCount
                || submesh.indexCount != 0 && submesh.vertexCount == 0
                || mesh.indexFormat != IndexFormat.UInt16 && mesh.indexFormat != IndexFormat.UInt32)
                throw new NotSupportedException("Native nullable geometry requires unchanged quad descriptors with complete primitive counts and consistent index/vertex ranges.");
        }
        private static bool IsEmptyMesh(Mesh mesh)
        {
            if (mesh.vertexCount != 0) return false;
            for (int i = 0; i < mesh.subMeshCount; i++) if (mesh.GetIndexCount(i) != 0) return false;
            return true;
        }
        private static bool ValidateStaticInputInheritance(MeshRenderer renderer, Mesh mesh, int slot,
            PreviewMonoShaderContract contract, bool diagnosticInputs, bool nativeStaticRenderer)
        {
            if (contract.SerializedMissingStaticNormals == null) return false;
            if (!diagnosticInputs || !nativeStaticRenderer || !renderer || !mesh || contract.Capture != null
                || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)
                || contract.NativeVertexInputInheritance == null || !contract.NativeVertexInputInheritance.Matches(contract))
                throw new NotSupportedException("Inherited static inputs lost their existing complete native DrawRenderer profile or exact source/SPI ABI proof.");
            if (mesh.HasVertexAttribute(VertexAttribute.Normal)) return false;
            if (!contract.SerializedMissingStaticNormals(renderer, mesh, slot))
                throw new NotSupportedException("Missing static Normal has no exact serialized Mesh absence and source/clone slot witness.");
            return true;
        }

        private static bool ValidateStaticTangentInputInheritance(MeshRenderer renderer, Mesh mesh, int slot,
            PreviewMonoShaderContract contract, bool diagnosticInputs, bool nativeStaticRenderer)
        {
            if (contract.SerializedMissingStaticTangents == null) return false;
            if (!diagnosticInputs || !nativeStaticRenderer || !renderer || !mesh || contract.Capture != null
                || !PreviewMonoBindings.CanUseNativeStaticRendererLayout(contract)
                || contract.NativeVertexInputInheritance == null || !contract.NativeVertexInputInheritance.Matches(contract))
                throw new NotSupportedException("Inherited static tangents lost their complete native DrawRenderer profile or exact source/SPI ABI proof.");
            if (mesh.HasVertexAttribute(VertexAttribute.Tangent)) return false;
            if (!contract.SerializedMissingStaticTangents(renderer, mesh, slot))
                throw new NotSupportedException("Missing static Tangent has no exact serialized Mesh absence and source/clone slot witness.");
            return true;
        }

        private static bool ValidateMeshChannels(Mesh mesh, PreviewMonoShaderContract contract, bool diagnosticInputs, bool inheritedStaticNormal = false,
            bool inheritedStaticTangent = false, INativeMeshInputReceipt nativeInputs = null)
        {
            nativeInputs?.Validate(mesh, contract);
            string identity = "mesh '" + mesh.name + "' (instance " + mesh.GetInstanceID() + "), Shader '" + contract.Report.ShaderName
                + "', member '" + contract.Report.SerializedFile + "', PathID " + contract.Report.ShaderPathId;
            bool missingColor = false;
            foreach (int channel in contract.Channels)
            {
                VertexAttribute attribute;
                switch (channel)
                {
                    case 0: attribute = VertexAttribute.Position; break;
                    case 1: attribute = VertexAttribute.Normal; break;
                    case 2: attribute = VertexAttribute.Tangent; break;
                    case 3: attribute = VertexAttribute.Color; break;
                    case 4: attribute = VertexAttribute.TexCoord0; break;
                    case 5: attribute = VertexAttribute.TexCoord1; break;
                    case 6: attribute = VertexAttribute.TexCoord2; break;
                    case 7: attribute = VertexAttribute.TexCoord3; break;
                    case 8 when contract.SourceControlGeometry != null: attribute = VertexAttribute.TexCoord4; break;
                    case 9 when contract.SourceControlGeometry != null: attribute = VertexAttribute.TexCoord5; break;
                    case 10 when contract.SourceControlGeometry != null: attribute = VertexAttribute.TexCoord6; break;
                    case 11 when contract.SourceControlGeometry != null: attribute = VertexAttribute.TexCoord7; break;
                    default: throw new NotSupportedException("Unqualified original vertex channel source " + channel + " for " + identity + ".");
                }
                if (mesh.HasVertexAttribute(attribute)) continue;
                if (nativeInputs?.RetainsMissing(attribute) == true)
                {
                    missingColor |= attribute == VertexAttribute.Color;
                    continue;
                }
                if (attribute == VertexAttribute.Normal && inheritedStaticNormal) continue;
                if (attribute == VertexAttribute.Tangent && inheritedStaticTangent) continue;
                if (contract.Tessellation != null)
                {
                    if (contract.Tessellation.MatchesMetadata(contract) && contract.UnconsumedVertexInputs?.ContainsKey(channel) == true) continue;
                    throw new NotSupportedException("Missing tessellation control-point channel " + attribute + " for " + identity + "; complete consumed original patch inputs are required.");
                }
                // Keep the original mesh; no numeric default or stream is supplied.
                if (attribute == VertexAttribute.Color) { missingColor = true; continue; }
                // Explicit diagnostic preview may leave original absent UV0/UV1/UV2/UV3 channels to
                // Unity's native binding. No default value, stream or original provider is supplied.
                if (diagnosticInputs && (attribute == VertexAttribute.TexCoord0 || attribute == VertexAttribute.TexCoord1 || attribute == VertexAttribute.TexCoord2 || attribute == VertexAttribute.TexCoord3
                    || contract.SourceControlGeometry != null && attribute >= VertexAttribute.TexCoord4 && attribute <= VertexAttribute.TexCoord7)) continue;
                throw new NotSupportedException("Missing converted viewer channel " + attribute + " for " + identity + "; no mesh stream is invented.");
            }
            return missingColor;
        }
        internal void Apply()
        {
            foreach (var source in meshlessStaticSources) source.Apply();
            nativeLegacyTrails?.Apply(this);
            foreach (var deferred in deferredInactiveNullRenderers) deferred.Apply();
            foreach (var deferred in dormantLineRenderers) deferred.Apply();
            foreach (var deferred in dormantStaticRenderers) deferred.Apply();
            foreach (var state in states)
            {
                var currentMaterials = state.Renderer.sharedMaterials;
                if (!MaterialSlotsMatch(state, currentMaterials, state.Originals)) throw new NotSupportedException("Source materials changed during preview registration; replacement preserved.");
                if (state.UnconsumedTrailShadows)
                {
                    ValidateNativeTrailShadowState(state);
                    state.PropertyBlocks.Validate(state.ParticleRenderer);
                }
                state.Applied = true;
                if (state.CurrentPublication != null) { state.CurrentPublication.Apply(); state.Applied = true; continue; }
                if (state.NullableStatic != null) state.NullableStatic.Apply();
                else if (state.NativeParticleCameraPasses) state.Renderer.forceRenderingOff = true;
                else if (state.NativeMeshParticleProbe)
                {
                    state.Renderer.forceRenderingOff = true;
                    state.ParticleRenderer.enableGPUInstancing = false;
                }
                else if (state.ParticleRenderer)
                {
                    var ownedSlots = (Material[])currentMaterials.Clone();
                    foreach (var slot in state.Routed) ownedSlots[slot] = state.NativeCopies[slot];
                    state.Renderer.sharedMaterials = ownedSlots;
                    state.Renderer.renderingLayerMask = state.OriginalRenderingLayerMask | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask;
                }
                else if (state.Retained == null) state.Renderer.forceRenderingOff = true;
                else state.Renderer.sharedMaterials = state.Retained;
            }
        }
        private static void ValidateNativeTrailShadowState(RendererState state)
        {
            if (!state.NativeTrailOnly || !state.ParticleRenderer || !state.ParticleSystem
                || !PreviewMonoShaderContract.NativeTrailNoShadowDemand.AllowsFlags(state.ParticleRenderer.renderMode,
                    state.ParticleSystem.trails.enabled, state.ParticleRenderer.shadowCastingMode, state.ParticleRenderer.receiveShadows,
                    state.OriginalTrailShadowCastingMode, state.OriginalTrailReceiveShadows)
                || state.Draws.Length != 1 || state.Draws.Any(draw => draw.Slot != 1
                    || draw.Bindings.Contract.NativeTrailNoShadow?.MatchesResolved(draw.Bindings.Contract) != true))
                throw new NotSupportedException("Native trail no-shadow-demand ownership or original cast/receive settings changed; unregister before selecting another source profile.");
            foreach (var draw in state.Draws) draw.Bindings.Contract.ValidateNativeVariantOwner(draw.Source);
        }
        internal void ValidateNativeOwnersBeforeCull(Camera actualCamera = null)
        {
            if (IsDormantPrewarmedCapture) return;
            if (preparedViewDraining || ((IsSharedCurrentForward || isPreparedMonoView) && !registeredRoot))
            {
                SuppressPreparedCameraHelpers();
                if (!isPreparedMonoView) MaintainSharedCurrentSuppression();
                return;
            }
            if (disposed || IsQuarantinedSharedCurrentForward) { if (!disposed) MaintainSharedCurrentSuppression(); return; }
            foreach (var state in states) state.NullableStatic?.PrepareCameraVisibility(actualCamera, owner.HasOrderedPreparedNativeCull);
            foreach (var binding in bindings) binding.PrepareNativeReflectionBeforeCull(actualCamera);
            if (!RequiresStructuralValidation)
            {
                if (!isPreparedMonoView) MaintainSharedCurrentSuppression();
                foreach (var deferred in deferredInactiveNullRenderers) if (deferred.Renderer) deferred.Renderer.forceRenderingOff = true;
                foreach (var deferred in dormantLineRenderers) if (deferred.Renderer) deferred.Renderer.forceRenderingOff = true;
                foreach (var deferred in dormantStaticRenderers) if (deferred.Renderer) deferred.Renderer.forceRenderingOff = true;
                return;
            }
            NotSupportedException first = null;
            try { ValidateMeshlessStaticSources(beforeNativeCull: true); }
            catch (NotSupportedException exception) { first = exception; }
            foreach (var owner in draws.Select(draw => draw.Bindings?.Contract.ConsumerSubshaderOwnership).Where(owner => owner != null).Distinct())
                try { owner.Validate(); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            try { ignoredTextOwners?.ValidateForRoot(registeredRoot); }
            catch (NotSupportedException exception) { first = exception; }
            try { nonParticipatingInputs?.ValidateBodies(); }
            catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var deferred in deferredInactiveNullRenderers)
                if (deferred.HasDormantCapturedParticle)
                    try { deferred.Validate(beforeNativeCull: true); }
                    catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var deferred in dormantLineRenderers)
                try { deferred.Validate(beforeNativeCull: true); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var deferred in dormantStaticRenderers)
                try { deferred.Validate(beforeNativeCull: true); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var noGeometry in noGeometryParticles)
                try { noGeometry.Validate(); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            try { nativeLegacyTrails?.ValidateBeforeCull(beforeNativeCull: true); }
            catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var state in states.Where(state => state.NativeCaptureTrail))
                try { ValidateCaptureTrailState(state); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var state in states.Where(state => state.UnconsumedTrailShadows))
                try { ValidateNativeTrailShadowState(state); state.PropertyBlocks.Validate(state.ParticleRenderer); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var state in states.Where(state => state.NativeSkinnedGeometryStage))
                try { ValidateSkinnedGeometryState(state); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var state in states.Where(state => state.CurrentPublication != null))
                try { state.CurrentPublication.Validate(); }
                catch (NotSupportedException exception) { state.CurrentPublication.MaintainSuppression(true); first = first ?? exception; }
            foreach (var state in states.Where(state => state.NullableStatic != null))
                try { state.NullableStatic.Validate(); }
                catch (NotSupportedException exception) { state.NullableStatic.SuspendBeforeCull(); first = first ?? exception; }
            foreach (var state in states.Where(state => state.NativeTransparentOrder != null))
                try { ValidateNativeTransparentOrder(state); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            foreach (var state in states.Where(state => state.ParticleRoles != null))
                try { state.ParticleRoles.Validate(state.Applied); }
                catch (NotSupportedException exception) { first = first ?? exception; }
            if (first != null) throw first;
        }
        private static Transform[] ParticleAncestry(Transform transform, Transform root)
        {
            var result = new List<Transform>();
            for (var current = transform; current; current = current.parent)
            {
                result.Add(current);
                if (current == root) return result.ToArray();
            }
            throw new NotSupportedException("A native capture-trail emitter is outside its exact registered root.");
        }
        private void ValidateCaptureTrailState(RendererState state)
        {
            try
            {
                if (state.Renderer && !state.Renderer.forceRenderingOff) state.NativeCaptureTrailSuppressionLost = true;
                if (state.NativeCaptureTrailFailure != null) throw new NotSupportedException(state.NativeCaptureTrailFailure);
                if (!registeredRoot || !state.Renderer || !state.ParticleSystem
                    || state.Renderer.GetComponent<ParticleSystem>() != state.ParticleSystem
                    || state.Renderer.transform != registeredRoot.transform && !state.Renderer.transform.IsChildOf(registeredRoot.transform)
                    || !state.Renderer.forceRenderingOff
                    || !state.Renderer.sharedMaterials.SequenceEqual(state.Originals)
                    || state.ParticleRenderer.sharedMaterial != state.Originals[0] || state.ParticleRenderer.trailMaterial != state.Originals[1]
                    || state.Originals.Where((material, slot) => material
                        ? material.shader != state.OriginalMaterialShaders[slot] || material.enableInstancing != state.OriginalMaterialInstancing[slot]
                        : !ReferenceEquals(state.OriginalMaterialShaders[slot], null)).Any()
                    || state.ParticleRenderer.renderMode != state.OriginalParticleRenderMode
                    || state.ParticleRenderer.alignment != state.OriginalParticleAlignment
                    || state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                    || state.Renderer.renderingLayerMask != state.OriginalRenderingLayerMask)
                    throw new NotSupportedException("Native capture-trail root/emitter, source slot/Shader/instancing, mode or suppression ownership changed; unregister before further submission.");
                if (!ParticleAncestry(state.Renderer.transform, registeredRoot.transform).SequenceEqual(state.OriginalParticleAncestors))
                    throw new NotSupportedException("A native capture-trail renderer changed its original ancestry.");
                ValidateParticleCameraProfile(state.ParticleRenderer, state.ParticleSystem, null, trailOnly: true, allowTrailSortingOrder: state.AllowTrailSortingOrder);
                if (state.ParticleRenderer.sortingOrder != state.OriginalTrailSortingOrder)
                    throw new NotSupportedException("Native capture-trail original sorting order changed; unregister before drawing.");
                state.GeneratedTrailLighting?.Validate();
                var streams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveVertexStreams(streams);
                if (!streams.SequenceEqual(state.OriginalParticleStreams)) throw new NotSupportedException("Native capture-trail original body streams changed.");
                streams.Clear(); state.ParticleRenderer.GetActiveTrailVertexStreams(streams);
                if (!streams.SequenceEqual(state.OriginalTrailStreams)) throw new NotSupportedException("Native capture-trail original trail streams changed.");
                state.PropertyBlocks.Validate(state.ParticleRenderer);
                foreach (var draw in state.Draws)
                {
                    draw.Bindings.Contract.MaterialPassSelection?.Validate(draw.Source);
                    draw.Bindings.ValidateVariantInputs();
                    ValidateParticleStreams(state.ParticleRenderer, draw.Bindings.Contract, 1, permitProvenUnconsumedCaptureInputs: true, generatedTrailLighting: state.GeneratedTrailLighting != null);
                }
            }
            catch (NotSupportedException exception)
            {
                state.NativeCaptureTrailFailure = state.NativeCaptureTrailFailure ?? exception.Message;
                if (state.Renderer && !state.Renderer.forceRenderingOff) state.Renderer.forceRenderingOff = true;
                throw;
            }
        }
        /// <summary>Checks existing owners before the host retires a registration for an exact source-proven static Material transition.</summary>
        /// <param name="previous">Changed single-slot MeshRenderers and their exact registered old Materials. The host must separately prove each current source candidate and unchanged source/clone Mesh schema.</param>
        /// <remarks>Does not accept, apply or schedule the replacement. Use on the creating main thread outside rendering; retire and fully re-register before another draw. Other owners retain their complete validation.</remarks>
        public void ValidateStaticMaterialReplacement(IReadOnlyDictionary<MeshRenderer, Material> previous)
        {
            owner.CheckMutation();
            if (disposed || previous == null || previous.Count == 0) throw new ArgumentException("Exact changed static owners are required.", nameof(previous));
            foreach (var pair in previous)
            {
                var state = states.SingleOrDefault(value => value.Renderer == pair.Key);
                if (state == null || !state.Applied || state.StaticNativeCompanions || state.Retained != null
                    || state.Originals.Length != 1 || state.Originals[0] != pair.Value
                    || !pair.Key || !pair.Key.forceRenderingOff || pair.Key.sharedMaterials.Length != 1
                    || !pair.Key.sharedMaterial || !pair.Key.GetComponent<MeshFilter>()
                    || pair.Key.GetComponent<MeshFilter>().sharedMesh != state.Mesh
                    || state.Mesh.subMeshCount != state.OriginalSubmeshCount)
                    throw new NotSupportedException("Animated Material transition lost its complete single-slot static registration or stock-draw suppression.");
                ValidateProfile(pair.Key, state.Mesh, true);
            }
            Validate(new HashSet<Renderer>(previous.Keys));
        }
        internal void Validate() => Validate(null);
        private void Validate(HashSet<Renderer> replacing)
        {
            if (disposed) throw new ObjectDisposedException(nameof(PreviewMonoShaderRegistration));
            if (!RequiresStructuralValidation) return;
            if (IsQuarantinedSharedCurrentForward) return;
            try { ValidateMeshlessStaticSources(beforeNativeCull: false); }
            catch (NotSupportedException failure)
            {
                QuarantineSharedCurrentForward(failure); return;
            }
            ignoredTextOwners?.ValidateForRoot(registeredRoot);
            if (HasNativeScheduling)
                foreach (var draw in draws.Where(draw => draw.Bindings?.Contract.NativeScheduling != null))
                    if (!OwnsNativeSchedulingUse(draw.Renderer, draw.Slot, draw.Material))
                        throw new NotSupportedException("Private scheduling trail ownership, emitter identity or registered root ancestry changed; unregister before further submission.");
            nativeLegacyTrails?.ValidateBeforeCull();
            foreach (var deferred in deferredInactiveNullRenderers) deferred.Validate();
            foreach (var deferred in dormantLineRenderers) deferred.Validate();
            foreach (var deferred in dormantStaticRenderers) deferred.Validate();
            foreach (var noGeometry in noGeometryParticles) noGeometry.Validate();
            foreach (var pair in emptyMeshRenderers)
                if (!pair.Key || !pair.Value || !pair.Key.GetComponent<MeshFilter>()
                    || pair.Key.GetComponent<MeshFilter>().sharedMesh != pair.Value || !IsEmptyMesh(pair.Value))
                    throw new NotSupportedException("An original empty mesh changed; unregister and re-establish its converted viewer channels.");
            foreach (var binding in bindings) binding.Contract.MaterialPassSelection?.Validate(binding.Source);
            foreach (var state in states)
            {
                if (replacing?.Contains(state.Renderer) == true) continue;
                if (state.MonoCaptureGroup != null) { state.MonoCaptureGroup.RequireComplete(); continue; }
                if (state.CurrentPublication != null) { state.CurrentPublication.Validate(); continue; }
                if (state.NullableStatic != null) { state.NullableStatic.Validate(); continue; }
                if (state.ParticleRoles != null) { state.ParticleRoles.Validate(state.Applied); continue; }
                if (state.SpriteRenderer)
                {
                    if (!state.Renderer.sharedMaterials.SequenceEqual(state.Originals) || !state.Renderer.forceRenderingOff)
                        throw new NotSupportedException("Owned native Sprite material/visibility state changed; unregister and preserve the replacement.");
                    foreach (var draw in state.Draws) draw.NativeSpriteInputs.Validate();
                    continue;
                }
                if (state.LineRenderer)
                {
                    if (!state.Renderer.sharedMaterials.SequenceEqual(state.Originals) || !state.Renderer.forceRenderingOff)
                        throw new NotSupportedException("Owned native line material/visibility state changed; unregister and preserve the replacement.");
                    foreach (var draw in state.Draws) draw.NativeLineInputs.Validate();
                    continue;
                }
                if (state.TrailRenderer)
                {
                    if (!state.Renderer.sharedMaterials.SequenceEqual(state.Originals) || !state.Renderer.forceRenderingOff)
                        throw new NotSupportedException("Owned native trail material/visibility state changed; unregister and preserve the replacement.");
                    foreach (var draw in state.Draws) draw.NativeTrailInputs.Validate();
                    continue;
                }
                if (state.NativeCaptureTrail)
                {
                    ValidateCaptureTrailState(state); continue;
                }
                if (state.NativeParticleCameraPasses)
                {
                    var bodyDraws = state.Draws;
                    bool unconsumedBlendProbes = state.UnconsumedCameraBlendProbes
                        && state.OriginalLightProbeUsage == LightProbeUsage.BlendProbes
                        && state.ParticleRenderer.lightProbeUsage == state.OriginalLightProbeUsage
                        && bodyDraws.Length > 0 && bodyDraws.All(draw => draw.Slot == 0
                            && PreviewNativeParticleProfiles.CameraPassDoesNotConsumeLightProbes(draw.Bindings.Contract, state.Originals[0].HasProperty));
                    bool unconsumedShadows = state.UnconsumedCameraShadows && bodyDraws.Length != 0
                        && NativeCameraSourceHasNoShadowPass(state.Originals[0].shader)
                        && bodyDraws.All(draw => draw.Slot == 0
                            && PreviewNativeParticleProfiles.CameraPassHasNoShadowDemand(draw.Bindings.Contract, state.Originals[0].HasProperty));
                    ValidateParticleCameraProfile(state.ParticleRenderer, state.ParticleSystem, state.Mesh,
                        allowUnconsumedBlendProbes: unconsumedBlendProbes, allowBodySortingOrder: true,
                        allowNativeParticleSort: true, allowUnconsumedShadows: unconsumedShadows,
                        allowAxisBillboards: bodyDraws.Length > 0 && bodyDraws.All(draw => draw.Bindings.Contract.Capture == null));
                    state.PropertyBlocks.Validate(state.ParticleRenderer);
                    if (!MaterialSlotsMatch(state, state.Renderer.sharedMaterials, state.Originals) || !state.Renderer.forceRenderingOff
                        || state.ParticleRenderer.renderMode != state.OriginalParticleRenderMode
                        || state.ParticleRenderer.alignment != state.OriginalParticleAlignment
                        || state.ParticleRenderer.lightProbeUsage != state.OriginalLightProbeUsage
                        || state.ParticleRenderer.sortingOrder != state.OriginalParticleSortingOrder
                        || state.ParticleRenderer.sortMode != state.OriginalCameraParticleSortMode
                        || state.ParticleRenderer.shadowCastingMode != state.OriginalCameraShadowCastingMode
                        || state.ParticleRenderer.receiveShadows != state.OriginalCameraReceiveShadows
                        || state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                        || state.Renderer.renderingLayerMask != state.OriginalRenderingLayerMask)
                        throw new NotSupportedException("Owned native particle camera-pass material/visibility/mode/GPU/layer state changed; unregister and preserve the replacement.");
                    var bodyStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveVertexStreams(bodyStreams);
                    var trailStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveTrailVertexStreams(trailStreams);
                    if (!bodyStreams.SequenceEqual(state.OriginalParticleStreams) || !trailStreams.SequenceEqual(state.OriginalTrailStreams))
                        throw new NotSupportedException("Native particle camera-pass source streams changed; unregister and preserve the replacement.");
                    if (state.InheritOriginalNativeVertexInputs && state.ParticleSystem.trails.generateLightingData != state.OriginalTrailGenerateLightingData)
                        throw new NotSupportedException("Inherited native particle lighting-generation recipe changed; unregister before selecting another input ABI.");
                    foreach (var draw in bodyDraws)
                        draw.NativeMeshParticleStreamInputs = ValidateParticleCameraContract(state.ParticleRenderer, state.Mesh, draw.Bindings.Contract, true, state.InheritOriginalNativeVertexInputs);
                    continue;
                }
                if (state.NativeMeshParticleProbe)
                {
                    ValidateNativeMeshParticleProfile(state.ParticleRenderer, state.ParticleSystem, state.Mesh);
                    state.PropertyBlocks.Validate(state.ParticleRenderer);
                    if (!MaterialSlotsMatch(state, state.Renderer.sharedMaterials, state.Originals) || !state.Renderer.forceRenderingOff
                        || state.ParticleRenderer.enableGPUInstancing || state.Renderer.renderingLayerMask != state.OriginalRenderingLayerMask)
                        throw new NotSupportedException("Owned native mesh-particle probe array/visibility/non-instancing/layer state changed; unregister and preserve the replacement.");
                    var currentStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveVertexStreams(currentStreams);
                    if (!currentStreams.SequenceEqual(state.OriginalParticleStreams))
                        throw new NotSupportedException("Owned native mesh-particle source stream choices changed; unregister and preserve the replacement.");
                    foreach (var draw in state.Draws)
                        draw.NativeMeshParticleStreamInputs = ValidateNativeMeshParticleContract(state.ParticleRenderer, draw.Bindings.Contract);
                    continue;
                }
                if (state.ParticleRenderer)
                {
                    bool unconsumedTrailBlendProbes = state.UnconsumedTrailBlendProbes && state.NativeTrailOnly
                        && state.Draws.All(draw => draw.Slot == 1
                            && PreviewNativeParticleProfiles.TrailDoesNotConsumeLightProbes(draw.Bindings.Contract, state.Originals[1].HasProperty));
                    ValidateNativeTransparentOrder(state);
                    if (state.UnconsumedTrailShadows) ValidateNativeTrailShadowState(state);
                    ValidateParticleProfile(state.ParticleRenderer, state.ParticleSystem, state.NativeStarNestParticles, unconsumedTrailBlendProbes, state.NativeTrailOnly, state.NativeTransparentOrder != null,
                        state.UnconsumedTrailShadows);
                    state.PropertyBlocks.Validate(state.ParticleRenderer);
                    if (state.ParticleRenderer.GetComponent<ParticleSystem>() != state.ParticleSystem
                        || state.NativeTrailOnly && ReferenceEquals(state.Originals[0], null)
                            && (!registeredRoot || state.Renderer.transform != registeredRoot.transform
                                && !state.Renderer.transform.IsChildOf(registeredRoot.transform))
                        || state.ParticleRenderer.renderMode != state.OriginalParticleRenderMode
                        || (state.NativeTrailOnly || state.NativeBillboardBodyAndTrail) && state.ParticleRenderer.alignment != state.OriginalParticleAlignment
                        || state.ParticleRenderer.lightProbeUsage != state.OriginalLightProbeUsage
                        || state.ParticleSystem.trails.enabled != state.OriginalTrailsEnabled
                        || !MaterialSlotsMatch(state, state.Renderer.sharedMaterials, state.NativeCopies) || state.Renderer.forceRenderingOff != state.OriginalForceOff
                        || state.Renderer.renderingLayerMask != (state.OriginalRenderingLayerMask | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask)
                        || !PreviewNativeParticleProfiles.MatchesMaterialSlot(state.ParticleRenderer.sharedMaterial, state.NativeCopies[0])
                        || state.OriginalTrailsEnabled && !PreviewNativeParticleProfiles.MatchesMaterialSlot(state.ParticleRenderer.trailMaterial, state.NativeCopies[1]))
                        throw new NotSupportedException("Owned native particle material/layer/visibility/trail state changed; unregister and preserve the replacement.");
                    if (state.NativeStarNestParticles && (state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                        || !state.NativeTrailOnly && state.ParticleRenderer.mesh != state.Mesh))
                        throw new NotSupportedException("Native StarNest original GPU setting or mesh identity changed; unregister and preserve the replacement.");
                    if (state.InheritOriginalNativeVertexInputs)
                    {
                        var bodyStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveVertexStreams(bodyStreams);
                        var trailStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveTrailVertexStreams(trailStreams);
                        if (state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                            || state.ParticleRenderer.alignment != state.OriginalParticleAlignment
                            || state.ParticleSystem.trails.generateLightingData != state.OriginalTrailGenerateLightingData
                            || !bodyStreams.SequenceEqual(state.OriginalParticleStreams) || !trailStreams.SequenceEqual(state.OriginalTrailStreams))
                            throw new NotSupportedException("Inherited native particle GPU settings or original stream recipe changed; unregister before selecting another input ABI.");
                    }
                    if (state.NativeTrailOnly)
                    {
                        var streams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveTrailVertexStreams(streams);
                        if (state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing || !streams.SequenceEqual(state.OriginalTrailStreams))
                            throw new NotSupportedException("Owned trail-only native GPU/stream settings changed; unregister and preserve the replacement.");
                    }
                    if (state.NativeBillboardBodyAndTrail)
                    {
                        var bodyStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveVertexStreams(bodyStreams);
                        var trailStreams = new List<ParticleSystemVertexStream>(); state.ParticleRenderer.GetActiveTrailVertexStreams(trailStreams);
                        if (state.ParticleRenderer.enableGPUInstancing != state.OriginalGpuInstancing
                            || !bodyStreams.SequenceEqual(state.OriginalParticleStreams)
                            || !trailStreams.SequenceEqual(state.OriginalTrailStreams))
                            throw new NotSupportedException("Owned Billboard body-and-trail GPU or source stream choices changed; unregister and preserve the replacement.");
                    }
                    foreach (var draw in state.Draws) ValidateParticleContract(state.ParticleRenderer,
                        draw.Bindings.Contract, draw.Slot, state.NativeTrailOnly, state.NativeBillboard160, state.NativeBillboardBodyAndTrail, state.InheritOriginalNativeVertexInputs);
                    continue;
                }
                if (state.SkinnedRenderer)
                {
                    if (state.NativeSkinnedGeometryStage) ValidateSkinnedGeometryState(state);
                    else ValidateSkinnedState(state);
                    continue;
                }
                bool fullyControlledStatic = !state.StaticNativeCompanions && state.Retained == null;
                ValidateProfile((MeshRenderer)state.Renderer, state.Mesh, fullyControlledStatic);
                if (fullyControlledStatic)
                {
                    if (state.Draws.Any(draw => draw.NativeStaticRenderer
                        && (state.Mesh.subMeshCount != state.OriginalSubmeshCount
                            || draw.NativeStaticMeshInputs == null && state.Originals.Length < state.Mesh.subMeshCount
                            || draw.Slot < 0 || draw.Slot >= state.Originals.Length
                            || draw.Submesh != Math.Min(draw.Slot, state.Mesh.subMeshCount - 1)
                            || draw.Slot >= state.Mesh.subMeshCount && state.Renderer.HasPropertyBlock()
                            || draw.Source != state.Originals[draw.Slot])))
                        throw new NotSupportedException("Native static renderer block slot/submesh ownership changed. Renderer '"
                            + NativeRendererPath(state.Renderer.transform) + "' (instance " + state.Renderer.GetInstanceID()
                            + "), source slots=" + state.Originals.Length + ", original submeshes=" + state.OriginalSubmeshCount
                            + ", current submeshes=" + state.Mesh.subMeshCount + ".");
                    foreach (var draw in state.Draws.Where(draw => draw.Bindings != null))
                        ValidateStaticInputInheritance((MeshRenderer)state.Renderer, state.Mesh, draw.Slot,
                            draw.Bindings.Contract, diagnosticInputs, draw.NativeStaticRenderer);
                    ValidateStaticPropertyBlocks(state);
                }
                if (state.Renderer.GetComponent<MeshFilter>().sharedMesh != state.Mesh || !state.Renderer.sharedMaterials.SequenceEqual(state.Retained ?? state.Originals)
                    || state.Renderer.forceRenderingOff != (state.Retained == null || state.OriginalForceOff))
                    throw new NotSupportedException("Owned renderer mesh/material array/forceRenderingOff changed; unregister and preserve the replacement.");
                if (state.StaticNativeCompanions)
                {
                    foreach (var draw in state.Draws.Where(d => d.NativeReport != null))
                    {
                        if (!draw.NativeSource || !draw.NativeShader || draw.NativeSource.shader != draw.NativeShader
                            || draw.NativeCompanionSelection == null && draw.NativeSource.enableInstancing)
                            throw new NotSupportedException("A native static companion Material/Shader identity or instancing state changed; unregister and re-establish report identity.");
                        draw.NativeCompanionSelection?.Validate(draw.NativeSource);
                        PreviewMonoShaderRuntime.ValidateServiceFreeNativeShader(draw.NativeShader, draw.NativeReport);
                    }
                }
            }
        }
        internal void FrameExecuted() { if (IsQuarantinedSharedCurrentForward) return; boundFrames++; error = null; }
        private static bool MaterialSlotsMatch(RendererState state, Material[] current, Material[] expected)
        {
            if (!state.ParticleRenderer) return current.SequenceEqual(expected);
            bool dormantBillboardTrail = state.OriginalParticleRenderMode == ParticleSystemRenderMode.Billboard
                && state.ParticleRenderer.renderMode == ParticleSystemRenderMode.Billboard && !state.OriginalTrailsEnabled && !state.ParticleSystem.trails.enabled;
            if (dormantBillboardTrail && state.Originals.Length == 2 && !ReferenceEquals(state.Originals[1], null)
                && (!state.Originals[1] || state.OriginalMaterialShaders == null || !state.OriginalMaterialShaders[1]
                    || state.Originals[1].shader != state.OriginalMaterialShaders[1])) return false;
            return PreviewNativeParticleProfiles.MatchesMaterialSlots(current, expected,
                state.OriginalTrailsEnabled || state.ParticleSystem.trails.enabled, dormantBillboardTrail);
        }
        internal void Suspend(string reason) { error = reason; foreach (var state in states) { state.NullableStatic?.SuspendBeforeCull(); state.CurrentPublication?.MaintainSuppression(true); } }
        internal void Retire()
        {
            if (isPreparedMonoView) { RetirePreparedMonoView(); return; }
            if (disposed) return;
            RequirePreparedViewsReleased();
            preparedValidation?.BeginRetirement();
            if (IsSharedCurrentForward && states.Any(state => state.NullableStatic != null))
            {
                sharedStaticRetirementRequested = true;
                try { foreach (var state in states) state.NullableStatic?.RequireSafeSharedRetirement(); }
                catch (NotSupportedException failure) { QuarantineSharedCurrentForward(failure); throw; }
            }
            foreach (var state in states.Where(value => value.CurrentPublication != null))
            {
                sharedStaticRetirementRequested = true;
                try { state.CurrentPublication.RequireSafeRetirement(); }
                catch (NotSupportedException failure) { QuarantineSharedCurrentForward(failure); throw; }
            }
            RequireSafeMeshlessRetirement();
            // Shared native retirement validates through the live property guards
            // and binding copies. Keep them retryable until every owner is restored.
            foreach (var state in states) { state.NullableStatic?.Retire(); state.CurrentPublication?.Retire(); }
            foreach (var source in meshlessStaticSources) source.Retire();
            disposed = true;
            RetireRetainedMonoShadows();
            nativeLegacyTrails?.Retire(this);
            nonParticipatingInputs?.Retire();
            foreach (var deferred in deferredInactiveNullRenderers) deferred.Retire();
            foreach (var deferred in dormantLineRenderers) deferred.Retire();
            foreach (var deferred in dormantStaticRenderers) deferred.Retire();
            foreach (var noGeometry in noGeometryParticles) noGeometry.Retire();
            foreach (var state in states)
            {
                state.StaticPropertyBlocks?.Retire();
                state.GeneratedTrailLighting?.Retire();
                state.ParticleRoles?.Retire();
                if (state.NullableStatic != null || state.CurrentPublication != null) continue;
                if (!state.Applied || !state.Renderer) continue;
                if (state.NativeParticleCameraPasses)
                {
                    if ((!state.NativeCaptureTrail || !state.NativeCaptureTrailSuppressionLost) && state.Renderer.forceRenderingOff)
                        state.Renderer.forceRenderingOff = state.OriginalForceOff;
                }
                else if (state.NativeMeshParticleProbe)
                {
                    if (state.Renderer.forceRenderingOff) state.Renderer.forceRenderingOff = state.OriginalForceOff;
                    if (!state.ParticleRenderer.enableGPUInstancing) state.ParticleRenderer.enableGPUInstancing = state.OriginalGpuInstancing;
                }
                else if (state.ParticleRenderer)
                {
                    var current = state.Renderer.sharedMaterials;
                    bool restored = false;
                    for (int slot = 0; slot < current.Length; slot++)
                    {
                        int ownedSlot = Array.IndexOf(state.NativeCopies, current[slot]);
                        if (ownedSlot < 0 || !state.Routed.Contains(ownedSlot)) continue;
                        current[slot] = state.Originals[ownedSlot]; restored = true;
                    }
                    if (restored) state.Renderer.sharedMaterials = current;
                    if (state.Renderer.renderingLayerMask == (state.OriginalRenderingLayerMask | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask))
                        state.Renderer.renderingLayerMask = state.OriginalRenderingLayerMask;
                }
                else if (state.Retained == null)
                {
                    if (state.Renderer.forceRenderingOff)
                        state.Renderer.forceRenderingOff = state.NativeSkinnedGeometryStage && state.SkinnedGeometrySuppressionLost
                            ? false : state.OriginalForceOff;
                }
                else if (state.Renderer.sharedMaterials.SequenceEqual(state.Retained)) state.Renderer.sharedMaterials = state.Originals;
            }
            foreach (var binding in bindings) { binding.Retire(); owner.OwnRetired(binding); }
        }
        /// <summary>Detached layout/input/scheduling diagnostics; every deferred original requirement remains visible.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics()
        {
            var result = new Dictionary<string, object>
            {
                ["RetainedMonoShadowCasters"] = retainedMonoShadows.Select(shadow => shadow.Diagnostics()).ToArray(),
                ["OriginalSkinnedCurrentPublications"] = states.Where(state => state.CurrentPublication?.IsSkinned == true)
                    .Select(state => state.CurrentPublication.Diagnostics()).ToArray(),
                ["OriginalStaticCurrentPublications"] = states.Where(state => state.CurrentPublication?.IsSkinned == false)
                    .Select(state => state.CurrentPublication.Diagnostics()).ToArray(),
                ["NativeNullableStockOwners"] = states.Where(state => state.NullableStatic != null).Select(state => new Dictionary<string, object>
                { ["RendererId"] = state.Renderer ? state.Renderer.GetInstanceID() : 0, ["RetainedSlotCount"] = state.Originals.Length,
                    ["NullSlots"] = Enumerable.Range(0, state.Originals.Length).Where(slot => ReferenceEquals(state.Originals[slot], null)).ToArray(),
                    ["InputsPreparedFrame"] = state.NullableInputsPreparedFrame, ["NativeStockDrawingObserved"] = false,
                    ["PreparedPrimaryCameraId"] = state.NullableStatic.PreparedCameraId,
                    ["PreparedCameraSuppressed"] = state.NullableStatic.PreparedCameraSuppressed,
                    ["PreparedPrimaryCulls"] = state.NullableStatic.PreparedPrimaryCulls,
                    ["PreparedOtherCulls"] = state.NullableStatic.PreparedOtherCulls,
                    ["Policy"] = "Original stock RendererList owns complete arrays, null matching and overlays; prepared inputs are not observed drawing.",
                    ["SlotInputs"] = draws.Where(draw => draw.State == state).Select(draw => new Dictionary<string, object>
                    { ["Slot"] = draw.Slot, ["SourceMaterialId"] = draw.Source ? draw.Source.GetInstanceID() : 0,
                        ["CarrierMaterialId"] = draw.Material ? draw.Material.GetInstanceID() : 0,
                        ["PrivateCameraTag"] = draw.Bindings.Contract.NativeLightMode,
                        ["CameraPassIndices"] = draw.NullablePassContracts.Select(contract => contract.PassIndex).ToArray(),
                        ["PrivateCameraTags"] = draw.NullablePassContracts.Select(contract => contract.NativeLightMode).ToArray(),
                        ["InputCarrierPassIndex"] = draw.Bindings.Contract.PassIndex,
                        ["VertexInputProof"] = draw.Bindings.Contract.NativeVertexInputInheritance.Diagnostics("Complete unchanged native renderer array; no CPU submesh or missing-channel delivery inference") }).ToArray() }).ToArray(),
                ["ServiceState"] = disposed ? (IsReleased ? "Released" : "CleanupPending") : IsReady ? "ControlledViewerScheduled" : "WaitingOrSuspended",
                ["AppliedMaterialCount"] = AppliedMaterialCount, ["BoundFrameCount"] = BoundFrameCount, ["LegacyPassRendererCount"] = LegacyPassRendererCount,
                ["NativeNoGeometryParticleOwners"] = noGeometryParticles.Select(owner => owner.Diagnostics()).ToArray(),
                ["NativeParticleRoleDraws"] = draws.Where(draw => draw.NativeParticleRole).Select(draw => new Dictionary<string, object>
                {
                    ["RendererId"] = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, ["Slot"] = draw.Slot,
                    ["SourceMaterialId"] = draw.Source ? draw.Source.GetInstanceID() : 0,
                    ["PrivateMaterialId"] = draw.Material ? draw.Material.GetInstanceID() : 0,
                    ["PrivateShaderId"] = draw.Bindings.Contract.ParticleRoleShader ? draw.Bindings.Contract.ParticleRoleShader.GetInstanceID() : 0,
                    ["NativePassTag"] = draw.Bindings.Contract.NativeLightMode, ["PassIndex"] = draw.PassIndex,
                    ["Capture"] = draw.Bindings.Contract.Capture, ["QueueCount"] = draw.QueueCount, ["LastQueuedFrame"] = draw.LastQueuedFrame,
                    ["InputAbi"] = draw.Bindings.Contract.NativeVertexInputInheritance?.Diagnostics("Native role RendererList; original generated body/trail geometry and per-draw prefix retained"),
                    ["NativeGeometry"] = draw.State.ParticleRoles?.Diagnostics(),
                    ["SourceMaterialInstancing"] = draw.Source && draw.Source.enableInstancing,
                    ["PrivateMaterialInstancing"] = draw.Material && draw.Material.enableInstancing,
                    ["RendererGpuCapability"] = draw.State.ParticleRenderer && draw.State.ParticleRenderer.enableGPUInstancing,
                    ["LogicalObjectInstancingQualified"] = false,
                    ["CaptureBindingLifetime"] = "The unique pass Material retains capture/BRDF through queued execution until the next upload or deferred retirement; native sampler snapshot timing remains unqualified.",
                    ["NativeGeometryDeliveryQualified"] = false
                }).ToArray(),
                ["Error"] = Error, ["UnchangedStockSlots"] = states.Sum(s => s.Retained?.Length ?? 0),
                ["DeferredInactiveNullRenderers"] = deferredInactiveNullRenderers.Select(deferred => deferred.Diagnostics()).ToArray(),
                ["DormantLineRenderers"] = dormantLineRenderers.Select(deferred => deferred.Diagnostics()).ToArray(),
                ["PreparedCameraPassDegradations"] = draws.Where(draw => draw.Bindings?.Contract.NativeAuthoredCamera?.OmittedPasses.Count > 0)
                    .Select(draw => new { Outcome = "Degraded", RendererId = draw.Renderer ? draw.Renderer.GetInstanceID() : 0,
                        SourceMaterialId = draw.Source ? draw.Source.GetInstanceID() : 0, ExecutionPassIndex = draw.PassIndex,
                        draw.Bindings.Contract.NativeAuthoredCamera.SourcePassIndex,
                        OmittedPasses = draw.Bindings.Contract.NativeAuthoredCamera.OmittedPasses,
                        WholeSourceRequirementsFulfilled = false }).ToArray(),
                ["NativeStaticRendererBlockDraws"] = draws.Where(draw => draw.NativeStaticRenderer && !draw.NativeNullableStatic).Select(draw => new
                { RendererId = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, draw.Slot, draw.Submesh, draw.PassIndex,
                    SourceMaterialId = draw.Source ? draw.Source.GetInstanceID() : 0,
                    OriginalMaterialSlotCount = draw.State.Originals.Length, draw.State.OriginalSubmeshCount,
                    CurrentSubmeshCount = draw.State.Mesh ? draw.State.Mesh.subMeshCount : 0 }).ToArray(),
                ["NativeStaticMeshInputInheritance"] = draws.Where(draw => draw.NativeStaticRenderer
                    && draw.Bindings?.Contract.SerializedMissingStaticNormals != null).Select(draw => new
                    { RendererId = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, draw.Slot, draw.PassIndex,
                        MeshId = draw.State.Mesh ? draw.State.Mesh.GetInstanceID() : 0,
                        NormalAbsent = draw.State.Mesh && !draw.State.Mesh.HasVertexAttribute(VertexAttribute.Normal),
                        Proof = draw.Bindings.Contract.NativeVertexInputInheritance.Diagnostics("Exact serialized absent Normal and unchanged original Mesh through complete native static DrawRenderer") }).ToArray(),
                ["NativeStaticTangentInputInheritance"] = draws.Where(draw => draw.NativeStaticRenderer
                    && draw.Bindings?.Contract.SerializedMissingStaticTangents != null).Select(draw => new
                    { RendererId = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, draw.Slot, draw.PassIndex,
                        MeshId = draw.State.Mesh ? draw.State.Mesh.GetInstanceID() : 0,
                        TangentAbsent = draw.State.Mesh && !draw.State.Mesh.HasVertexAttribute(VertexAttribute.Tangent),
                        Proof = draw.Bindings.Contract.NativeVertexInputInheritance.Diagnostics("Exact serialized absent Tangent and complete native-authored camera family through unchanged native static DrawRenderer") }).ToArray(),
                ["DormantStaticRenderers"] = dormantStaticRenderers.Select(deferred => deferred.Diagnostics()).ToArray(),
                ["LegacyParticleChannelSemantics"] = draws.Where(draw => draw.State.ParticleRenderer && draw.Bindings?.Contract.LegacyParticleChannels != null)
                    .Select(draw => new Dictionary<string, object>
                    {
                        ["RendererId"] = draw.State.ParticleRenderer.GetInstanceID(), ["MaterialSlot"] = draw.Slot,
                        ["ShaderPathId"] = draw.Bindings.Contract.Report.ShaderPathId,
                        ["Proof"] = draw.Bindings.Contract.LegacyParticleChannels.Diagnostics()
                    }).ToArray(),
                ["DeferredInactiveNullPolicy"] = "Explicit caller-proven source-null Shader handoffs defer whole disabled or inactive-descendant static/particle renderers without report association, viewer/pass selection or input delivery. Converted diagnostic dormancy retains otherwise qualified null-slot static companions, inactive Billboard null-body/converted-trail emitters, inactive None-mode converted-body/null-trail emitters, inactive Billboard emitters with a proved captured body and ordinary converted trail, and inactive single-Mesh capture bodies with disabled trails whose additional channels reject the unchanged live producer guard. Supported inactive camera bodies retain their existing live route. Particle dormancy requires an inactive owned descendant below the active registration root. No dormant capture, viewer, geometry or typed input delivery is supplied. Original components, slots, modules, streams and activity remain unchanged; activation or changed ownership requires re-registration while stock draws remain suppressed.",
                ["UnservicedAbsentMeshRenderers"] = noMeshRenderers.Select(r => r ? r.GetInstanceID() : 0).ToArray(),
                ["SharedMeshlessStaticSources"] = meshlessStaticSources.Select(source => source.Diagnostics()).ToArray(),
                ["MeshlessRetirementRequested"] = meshlessRetirementRequested,
                ["AbsentMeshPolicy"] = "Original holder remains untouched; no mesh/trail geometry or script behavior is reconstructed",
                ["UnservicedEmptyMeshRenderers"] = emptyMeshRenderers.Keys.Cast<Renderer>()
                    .Concat(states.Where(state => state.EmptyMeshAtRegistration).Select(state => state.Renderer))
                    .Select(renderer => renderer ? renderer.GetInstanceID() : 0).ToArray(),
                ["EmptyMeshPolicy"] = "Original zero-vertex, zero-index mesh remains untouched; changed geometry requires re-registration",
                ["MissingColorNativeBindings"] = draws.Where(d => d.MissingColorAtRegistration).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = d.Slot,
                    ["MeshName"] = d.State.Mesh ? d.State.Mesh.name : null, ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0,
                    ["ShaderName"] = d.Bindings.Contract.Report.ShaderName, ["SerializedFile"] = d.Bindings.Contract.Report.SerializedFile,
                    ["ShaderPathId"] = d.Bindings.Contract.Report.ShaderPathId,
                    ["NativeColorAttributeNowPresent"] = d.State.Mesh && d.State.Mesh.HasVertexAttribute(VertexAttribute.Color)
                }).ToArray(),
                ["NativeStaticMeshInputRecipes"] = draws.Where(draw => draw.NativeStaticMeshInputs != null)
                    .Select(draw => draw.NativeStaticMeshInputs.Diagnostics()).ToArray(),
                ["MissingColorPolicy"] = "Original mesh submitted unchanged; absent Color delegated to Unity native binding without a supplied numeric default; native values and source-era equivalence unverified",
                ["MissingTexCoord0NativeBindings"] = draws.Where(d => d.MissingTexCoord0AtRegistration).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = d.Slot, ["RequiredChannel"] = "TexCoord0",
                    ["MeshName"] = d.State.Mesh ? d.State.Mesh.name : null, ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0,
                    ["ShaderName"] = d.Bindings.Contract.Report.ShaderName, ["SerializedFile"] = d.Bindings.Contract.Report.SerializedFile,
                    ["ShaderPathId"] = d.Bindings.Contract.Report.ShaderPathId,
                    ["Submission"] = d.NativeSkinned || d.NativeStaticRenderer ? "Native DrawRenderer" : "Original DrawMesh",
                    ["NativeAttributeNowPresent"] = d.State.Mesh && d.State.Mesh.HasVertexAttribute(VertexAttribute.TexCoord0),
                    ["Policy"] = "Explicit diagnostic preview; original absent channel delegated to native binding without a supplied default value or stream",
                    ["NativeDeliveryVerified"] = false
                }).ToArray(),
                ["MissingTexCoord1NativeBindings"] = draws.Where(d => d.MissingTexCoord1AtRegistration).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = d.Slot, ["RequiredChannel"] = "TexCoord1",
                    ["MeshName"] = d.State.Mesh ? d.State.Mesh.name : null, ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0,
                    ["ShaderName"] = d.Bindings.Contract.Report.ShaderName, ["SerializedFile"] = d.Bindings.Contract.Report.SerializedFile,
                    ["ShaderPathId"] = d.Bindings.Contract.Report.ShaderPathId,
                    ["Submission"] = d.NativeSkinned || d.NativeStaticRenderer ? "Native DrawRenderer" : "Original DrawMesh",
                    ["NativeAttributeNowPresent"] = d.State.Mesh && d.State.Mesh.HasVertexAttribute(VertexAttribute.TexCoord1),
                    ["Policy"] = "Explicit diagnostic preview; original absent channel delegated to native binding without a supplied default value or stream",
                    ["NativeDeliveryVerified"] = false
                }).ToArray(),
                ["MissingTexCoord2NativeBindings"] = draws.Where(d => d.MissingTexCoord2AtRegistration).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = d.Slot, ["RequiredChannel"] = "TexCoord2",
                    ["MeshName"] = d.State.Mesh ? d.State.Mesh.name : null, ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0,
                    ["ShaderName"] = d.Bindings.Contract.Report.ShaderName, ["SerializedFile"] = d.Bindings.Contract.Report.SerializedFile,
                    ["ShaderPathId"] = d.Bindings.Contract.Report.ShaderPathId,
                    ["Submission"] = d.NativeSkinned || d.NativeStaticRenderer ? "Native DrawRenderer" : "Original DrawMesh",
                    ["NativeAttributeNowPresent"] = d.State.Mesh && d.State.Mesh.HasVertexAttribute(VertexAttribute.TexCoord2),
                    ["Policy"] = "Explicit diagnostic preview; original absent channel delegated to native binding without a supplied default value or stream",
                    ["NativeDeliveryVerified"] = false
                }).ToArray(),
                ["MissingTexCoord3NativeBindings"] = draws.Where(d => d.MissingTexCoord3AtRegistration).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = d.Slot, ["ViewerPass"] = d.PassIndex, ["RequiredChannel"] = "TexCoord3",
                    ["MeshName"] = d.State.Mesh ? d.State.Mesh.name : null, ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0,
                    ["ShaderName"] = d.Bindings.Contract.Report.ShaderName, ["SerializedFile"] = d.Bindings.Contract.Report.SerializedFile,
                    ["ShaderPathId"] = d.Bindings.Contract.Report.ShaderPathId,
                    ["Submission"] = d.NativeSkinned || d.NativeStaticRenderer ? "Native DrawRenderer" : "Original DrawMesh",
                    ["NativeAttributeNowPresent"] = d.State.Mesh && d.State.Mesh.HasVertexAttribute(VertexAttribute.TexCoord3),
                    ["Policy"] = "Explicit diagnostic preview; original absent channel delegated to native binding without a supplied default value or stream",
                    ["NativeDeliveryVerified"] = false
                }).ToArray(),
                ["NativeStaticCompanionSlots"] = draws.Where(d => d.State.StaticNativeCompanions).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["OriginalMaterialSlot"] = d.Slot, ["OriginalSubmesh"] = d.Submesh,
                    ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0, ["SourceMaterialId"] = d.Source ? d.Source.GetInstanceID() : 0,
                    ["SubmissionMaterialId"] = d.Material ? d.Material.GetInstanceID() : 0, ["PassIndex"] = d.PassIndex, ["LightMode"] = d.Bindings?.Contract.LightMode ?? d.LightMode, ["NativeLightMode"] = d.LightMode, ["NativeScheduling"] = d.Bindings?.Contract.NativeScheduling,
                    ["InputRoute"] = d.Bindings == null ? "Exact service-free native material" : "Controlled converted viewer bindings",
                    ["OriginalMaterialSlotCount"] = d.State.Originals.Length,
                    ["LastQueuedFrame"] = d.LastQueuedFrame, ["QueueCount"] = d.QueueCount,
                    ["GeometryDelivery"] = "Original DrawMesh; complete source material array and slot/submesh associations retained",
                    ["NativeStaticDeliveryVerified"] = false
                }).ToArray(),
                ["NativeSkinnedSlots"] = draws.Where(d => d.NativeSkinned).Select(d => new Dictionary<string, object>
                {
                    ["RendererId"] = d.Renderer ? d.Renderer.GetInstanceID() : 0, ["OriginalMaterialSlot"] = d.Slot, ["OriginalSubmesh"] = d.Submesh,
                    ["MeshId"] = d.State.Mesh ? d.State.Mesh.GetInstanceID() : 0, ["SourceMaterialId"] = d.Source ? d.Source.GetInstanceID() : 0,
                    ["SubmissionMaterialId"] = d.Material ? d.Material.GetInstanceID() : 0, ["PassIndex"] = d.PassIndex, ["LightMode"] = d.Bindings?.Contract.LightMode ?? d.LightMode, ["NativeLightMode"] = d.LightMode, ["NativeScheduling"] = d.Bindings?.Contract.NativeScheduling,
                    ["InputRoute"] = d.Bindings == null ? "Exact service-free native material" : "Controlled converted viewer bindings",
                    ["LastQueuedFrame"] = d.LastQueuedFrame, ["QueueCount"] = d.QueueCount,
                    ["GeometryDelivery"] = "Native DrawRenderer; original shared mesh, skin weights, bone identities and full material array retained",
                    ["PreparedNativeAuthoredSkinnedOwner"] = d.State.PreparedNativeAuthoredSkinnedOwner,
                    ["PreparedSkinnedLocalBounds"] = d.State.PreparedNativeAuthoredSkinnedOwner ? (object)new[]
                        { d.State.PreparedSkinnedLocalBounds.center.x, d.State.PreparedSkinnedLocalBounds.center.y, d.State.PreparedSkinnedLocalBounds.center.z,
                          d.State.PreparedSkinnedLocalBounds.extents.x, d.State.PreparedSkinnedLocalBounds.extents.y, d.State.PreparedSkinnedLocalBounds.extents.z } : null,
                    ["PreparedSkinnedQuality"] = d.State.PreparedNativeAuthoredSkinnedOwner ? d.State.PreparedSkinnedQuality.ToString() : null,
                    ["PreparedSkinnedUpdateWhenOffscreen"] = d.State.PreparedNativeAuthoredSkinnedOwner ? (bool?)d.State.PreparedSkinnedUpdateWhenOffscreen : null,
                    ["PreparedSkinnedMotionVectors"] = d.State.PreparedNativeAuthoredSkinnedOwner ? (bool?)d.State.PreparedSkinnedMotionVectors : null,
                    ["NativeSkinningAndForceOffDeliveryVerified"] = false
                }).ToArray(),
                ["NativeSpriteRenderers"] = draws.Where(draw => draw.NativeSprite).Select(draw => new Dictionary<string, object>
                {
                    ["RendererId"] = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = draw.Slot,
                    ["PassIndex"] = draw.PassIndex, ["SourceMaterialId"] = draw.Source ? draw.Source.GetInstanceID() : 0,
                    ["OwnedPassMaterialId"] = draw.Material ? draw.Material.GetInstanceID() : 0,
                    ["QueueCount"] = draw.QueueCount, ["LastQueuedFrame"] = draw.LastQueuedFrame,
                    ["Inputs"] = draw.NativeSpriteInputs.Diagnostics(), ["NativeGeneratedGeometryDeliveryVerified"] = false
                }).ToArray(),
                ["NativeInheritedParticleInputs"] = draws.Where(draw => (draw.NativeParticle || draw.NativeParticleCameraPass) && draw.State.InheritOriginalNativeVertexInputs
                    && draw.Bindings.Contract.NativeVertexInputInheritance != null).Select(draw => new Dictionary<string, object>
                {
                    ["RendererId"] = draw.Renderer.GetInstanceID(), ["MaterialSlot"] = draw.Slot,
                    ["Proof"] = draw.Bindings.Contract.NativeVertexInputInheritance.Diagnostics(draw.NativeParticleCameraPass
                        ? "Original disabled-trail single-body ParticleSystemRenderer geometry via qualified native DrawRenderer submesh0"
                        : "Original ParticleSystemRenderer geometry and unchanged stream recipe via native RendererList")
                }).ToArray(),
                ["NonParticipatingShaderInputs"] = nonParticipatingInputs?.Diagnostics(),
                ["NativeLegacyTrailHandoffs"] = nativeLegacyTrails?.Diagnostics() ?? Array.Empty<object>(),
                ["NativeParticleRenderers"] = states.Where(s => s.ParticleRenderer).Select(s => new Dictionary<string, object>
                {
                    ["RendererId"] = s.Renderer ? s.Renderer.GetInstanceID() : 0, ["ParticleCount"] = s.ParticleSystem ? s.ParticleSystem.particleCount : 0,
                    ["IsPlaying"] = s.ParticleSystem && s.ParticleSystem.isPlaying, ["SimulationTime"] = s.ParticleSystem ? s.ParticleSystem.time : 0, ["TrailsEnabled"] = s.ParticleSystem && s.ParticleSystem.trails.enabled,
                    ["OriginalTrailsEnabled"] = s.OriginalTrailsEnabled,
                    ["NativeMeshParticleProbe"] = s.NativeMeshParticleProbe,
                    ["NativeParticleCameraPasses"] = s.NativeParticleCameraPasses,
                    ["GeneratedTrailLighting"] = s.GeneratedTrailLighting?.Diagnostics(),
                    ["OriginalTrailSortingOrder"] = s.NativeCaptureTrail ? (object)s.OriginalTrailSortingOrder : null,
                    ["OriginalBodySortingOrder"] = s.NativeParticleCameraPasses && !s.NativeCaptureTrail ? (object)s.OriginalParticleSortingOrder : null,
                    ["NativeTransparentBillboardOrder"] = s.NativeTransparentOrder?.Diagnostics(),
                    ["NativeCaptureTrail"] = s.NativeCaptureTrail, ["NativeCaptureTrailRejection"] = s.NativeCaptureTrailFailure,
                    ["CaptureTrailSuppressionOwnershipLost"] = s.NativeCaptureTrailSuppressionLost,
                    ["CaptureTrailGeometryQualified"] = false,
                    ["NativeTrailOnly"] = s.NativeTrailOnly,
                    ["NativeBillboardBodyAndTrail"] = s.NativeBillboardBodyAndTrail,
                    ["NativeBillboardBodyTrailReceiptKind"] = s.NativeBillboardBodyAndTrail
                        ? draws.Where(draw => draw.State == s && (draw.Slot == 0 || draw.Slot == 1))
                            .Select(draw => draw.Bindings.Contract.NativeScheduling?.OwnerKind.ToString() ?? "ForwardBaseCompanion").Distinct().ToArray() : null,
                    ["NativeBillboardBodyTrailSubmissionsBySlot"] = s.NativeBillboardBodyAndTrail
                        ? new[] { 0, 1 }.Select(slot => new
                        {
                            Slot = slot,
                            SubmittedDrawCount = draws.Count(draw => draw.State == s && draw.Slot == slot
                                && PreviewNativeParticleProfiles.BillboardBodyTrailSlot(draw.Bindings.Contract)),
                            SubmittedQueueCount = draws.Where(draw => draw.State == s && draw.Slot == slot
                                && PreviewNativeParticleProfiles.BillboardBodyTrailSlot(draw.Bindings.Contract))
                                .Sum(draw => draw.QueueCount),
                            LastQueuedFrame = draws.Where(draw => draw.State == s && draw.Slot == slot
                                && PreviewNativeParticleProfiles.BillboardBodyTrailSlot(draw.Bindings.Contract))
                                .Select(draw => draw.LastQueuedFrame).DefaultIfEmpty(-1).Max()
                        }).ToArray() : null,
                    ["UnconsumedCameraShadowFlagsRetained"] = s.UnconsumedCameraShadows,
                    ["OriginalCameraShadowCastingMode"] = s.NativeParticleCameraPasses && !s.NativeCaptureTrail ? (object)s.OriginalCameraShadowCastingMode.ToString() : null,
                    ["OriginalCameraReceiveShadows"] = s.NativeParticleCameraPasses && !s.NativeCaptureTrail ? (object)s.OriginalCameraReceiveShadows : null,
                    ["UnconsumedTrailBlendProbesRetained"] = s.UnconsumedTrailBlendProbes,
                    ["UnconsumedTrailShadowFlagsRetained"] = s.UnconsumedTrailShadows,
                    ["OriginalTrailShadowCastingMode"] = s.UnconsumedTrailShadows ? (object)s.OriginalTrailShadowCastingMode.ToString() : null,
                    ["OriginalTrailReceiveShadows"] = s.UnconsumedTrailShadows ? (object)s.OriginalTrailReceiveShadows : null,
                    ["OriginalLightProbeUsage"] = s.ParticleRenderer ? (object)s.OriginalLightProbeUsage.ToString() : null,
                    ["CurrentLightProbeUsage"] = s.ParticleRenderer ? (object)s.ParticleRenderer.lightProbeUsage.ToString() : null,
                    ["NativeStarNestParticles"] = s.NativeStarNestParticles,
                    ["NativeBillboard160"] = s.NativeBillboard160,
                    ["NativeStarNestMeshId"] = s.NativeStarNestParticles && s.Mesh ? (object)s.Mesh.GetInstanceID() : null,
                    ["OriginalRenderMode"] = s.NativeMeshParticleProbe ? null : s.OriginalParticleRenderMode.ToString(),
                    ["CurrentRenderMode"] = s.ParticleRenderer ? s.ParticleRenderer.renderMode.ToString() : null,
                    ["OriginalAlignment"] = s.NativeTrailOnly || s.NativeParticleCameraPasses || s.NativeCaptureTrail ? s.OriginalParticleAlignment.ToString() : null,
                    ["CurrentAlignment"] = s.ParticleRenderer ? s.ParticleRenderer.alignment.ToString() : null,
                    ["ActiveMaterialSlots"] = s.Routed,
                    ["OriginalTrailStreams"] = s.OriginalTrailStreams?.Select(stream => stream.ToString()).ToArray(),
                    ["OriginalGpuInstancing"] = s.NativeMeshParticleProbe || s.NativeParticleCameraPasses || s.NativeTrailOnly || s.NativeStarNestParticles || s.InheritOriginalNativeVertexInputs ? (object)s.OriginalGpuInstancing : null,
                    ["CurrentGpuInstancing"] = s.ParticleRenderer ? s.ParticleRenderer.enableGPUInstancing : (bool?)null,
                    ["MaxParticles"] = s.ParticleSystem ? s.ParticleSystem.main.maxParticles : 0,
                    ["CameraPasses"] = draws.Where(draw => draw.State == s).Select(draw => draw.PassIndex).ToArray(),
                    ["NativeMeshParticlePassSubmissions"] = s.NativeMeshParticleProbe || s.NativeParticleCameraPasses ? draws.Where(draw => draw.State == s).Select(draw => new
                        { draw.Slot, draw.Submesh, draw.PassIndex, draw.QueueCount, draw.LastQueuedFrame, UploadCount = draw.Bindings.UploadCount,
                            SourceMaterialId = draw.Source ? draw.Source.GetInstanceID() : 0, OwnedPassMaterialId = draw.Material ? draw.Material.GetInstanceID() : 0 }).ToArray() : null,
                    ["TrailPassSubmissions"] = s.NativeTrailOnly ? draws.Where(draw => draw.State == s).Select(draw => new
                        { draw.PassIndex, draw.QueueCount, draw.LastQueuedFrame, UploadCount = draw.Bindings.UploadCount }).ToArray() : null,
                    ["NativeGeneratedGeometryDeliveryVerified"] = false,
                    ["OriginalParticleStreams"] = s.OriginalParticleStreams?.Select(stream => stream.ToString()).ToArray(),
                    ["CameraPassStreamInputs"] = draws.Where(draw => draw.State == s && draw.NativeMeshParticleStreamInputs != null).Select(draw => draw.NativeMeshParticleStreamInputs).ToArray(),
                    ["OriginalMaterialSlotCount"] = s.Originals.Length,
                    ["DormantTrailMaterialId"] = s.NativeParticleCameraPasses && !s.OriginalTrailsEnabled && s.Originals.Length > 1
                        ? (object)(s.Originals[1] ? s.Originals[1].GetInstanceID() : 0) : null,
                    ["DormantTrailMaterialPolicy"] = s.NativeParticleCameraPasses && !s.OriginalTrailsEnabled && s.Originals.Length > 1
                        ? "Original secondary input retained; disabled Billboard trail1 may be absent from the native target array; changing its identity/Shader or enabling trails requires re-registration" : null,
                    ["OriginalBodyShader"] = s.Originals[0] ? s.Originals[0].shader.name : null, ["OriginalTrailShader"] = s.OriginalTrailsEnabled && s.Originals.Length > 1 && s.Originals[1] ? s.Originals[1].shader.name : null,
                    ["CurrentBodyShader"] = s.ParticleRenderer && s.ParticleRenderer.sharedMaterial ? s.ParticleRenderer.sharedMaterial.shader.name : null,
                    ["CurrentTrailShader"] = !s.OriginalTrailsEnabled ? null
                        : s.ParticleRenderer && s.ParticleRenderer.trailMaterial ? s.ParticleRenderer.trailMaterial.shader.name : null,
                    ["OriginalRenderingLayerMask"] = s.OriginalRenderingLayerMask, ["CurrentRenderingLayerMask"] = s.Renderer ? s.Renderer.renderingLayerMask : 0,
                    ["PropertyBlockGuard"] = s.PropertyBlocks.Diagnostics(),
                    ["BodyAndTrailGeometryDelivery"] = s.GeneratedTrailLighting != null
                        ? "Opt-in camera-facing native trail snapshot with derived lighting; DrawMesh submesh0 for original trail slot1. Source emitter/streams/modules remain untouched."
                        : s.NativeCaptureTrail
                        ? "Explicit exploratory native DrawRenderer trail submesh1 with exact per-pass capture binding; original None body0 remains dormant, complete source slots/streams/modules retained; native geometry/input delivery requires target-player qualification"
                        : s.NativeParticleCameraPasses
                        ? "Native DrawRenderer for each ordered converted body camera pass; original material array, GPU setting, simulation and geometry retained; disabled source trails remain disabled"
                        : s.NativeMeshParticleProbe
                        ? "Temporary FPFC DrawRenderer probe: original mesh-particle body, base0/Outline2, native UnityPerDraw; owned non-instanced override; physical instance0/native geometry unverified"
                        : s.NativeTrailOnly ? "Native RendererList retains None mode: dormant original body slot0, owned converted trail slot1, native generated trail geometry and per-draw matrix"
                        : "Native RendererList body, plus trails only when originally enabled; no subset index, baked geometry or simulation override",
                    ["ForwardAddService"] = "Unserviced; source pass preserved and deferred requirements retained"
                }).ToArray(),
                ["StaticRendererPropertyBlockGuards"] = states.Where(s => s.StaticPropertyBlocks != null && s.Renderer is MeshRenderer renderer && renderer)
                    .Select(s => new Dictionary<string, object> { ["RendererId"] = s.Renderer.GetInstanceID(),
                        ["RendererPath"] = NativeRendererPath(s.Renderer.transform), ["Guard"] = s.StaticPropertyBlocks.Diagnostics() }).ToArray(),
                ["Bindings"] = bindings.Select(b => b.Diagnostics()).ToArray(), ["ProductionAdmission"] = false
            };
            if (draws.Any(draw => draw.NativeTrail))
                result["NativeTrailRenderers"] = draws.Where(draw => draw.NativeTrail).Select(draw => new Dictionary<string, object>
                {
                    ["RendererId"] = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = draw.Slot,
                    ["PassIndex"] = draw.PassIndex, ["SourceMaterialId"] = draw.Source ? draw.Source.GetInstanceID() : 0,
                    ["OwnedPassMaterialId"] = draw.Material ? draw.Material.GetInstanceID() : 0,
                    ["QueueCount"] = draw.QueueCount, ["LastQueuedFrame"] = draw.LastQueuedFrame,
                    ["Inputs"] = draw.NativeTrailInputs.Diagnostics(), ["NativeGeneratedGeometryDeliveryVerified"] = false
                }).ToArray();
            if (draws.Any(draw => draw.NativeLine))
                result["NativeLineRenderers"] = draws.Where(draw => draw.NativeLine).Select(draw => new Dictionary<string, object>
                {
                    ["RendererId"] = draw.Renderer ? draw.Renderer.GetInstanceID() : 0, ["MaterialSlot"] = draw.Slot,
                    ["PassIndex"] = draw.PassIndex, ["SourceMaterialId"] = draw.Source ? draw.Source.GetInstanceID() : 0,
                    ["OwnedPassMaterialId"] = draw.Material ? draw.Material.GetInstanceID() : 0,
                    ["QueueCount"] = draw.QueueCount, ["LastQueuedFrame"] = draw.LastQueuedFrame,
                    ["Inputs"] = draw.NativeLineInputs.Diagnostics(), ["NativeGeneratedGeometryDeliveryVerified"] = false
                }).ToArray();
            return result;
        }
        /// <summary>Restores owned source state and requests private material/texture destruction. Pump the owning runtime until IsReleased.</summary>
        public void Dispose() { if (!disposed) owner.Unregister(this); }
    }
}
