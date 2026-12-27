using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        /// <summary>Checks prepared primary-camera eligibility without publishing the root; extra views retain their separate role requirements.</summary>
        public bool CanSupportPreparedCameraSetOwnedRoot(GameObject root, out string reason)
            => CanSupportPreparedCameraSetOwnedRoot(root, out reason, PreparedInactiveDescendantPolicy.RequireAllRenderers);

        /// <summary>Checks camera-set eligibility using the caller's explicit non-drawing static policy.</summary>
        /// <remarks>Qualifying deferred static owners receive source validation and suppression in every attached camera; no deferred draw or inputs are supplied.</remarks>
        public bool CanSupportPreparedCameraSetOwnedRoot(GameObject root, out string reason, PreparedInactiveDescendantPolicy policy)
        {
            try
            {
                CreatePreparedCameraSetPlan(root, null, out _, policy);
                reason = null; return true;
            }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            catch (System.IO.InvalidDataException failure) { reason = failure.Message; return false; }
        }

        internal PreparedForwardRootPlan CreatePreparedCameraSetPlan(GameObject root, INativeShaderResources resources,
            out IReadOnlyDictionary<Material, PreparedMonoCameraRoleBinding> roles,
            PreparedInactiveDescendantPolicy policy = PreparedInactiveDescendantPolicy.RequireAllRenderers,
            PreparedRendererGroupSelection rendererGroup = null,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed)
        {
            var plan = CreatePlan(root, resources, policy: policy, rendererGroup: rendererGroup,
                dormantTransformPolicy: dormantTransformPolicy, allowPairedParticleCapture: true);
            // A separately scoped source group can use the existing cohort without
            // camera roles when every selected shader needs no runtime inputs.
            if (plan.CurrentMaterials.Count == 0 && plan.DormantStaticDescendants.Count == 0 && !plan.Scope.IsRendererGroup
                || plan.LegacyInputsNeedFrames
                || plan.PublishedCurrentArrays.Count != 0)
                throw new NotSupportedException("Prepared camera sets require exact static camera roles, qualified complete capture arrays or explicitly deferred static owners, with service-free ordinary companions.");
            string monoViewHold = null;
            bool particleCapture = false;
            foreach (var renderer in plan.CurrentRenderers)
            {
                if (renderer == plan.PairedParticleCapture) continue;
                if (plan.MixedStaticProjection?.ContainsSource(renderer) == true) continue;
                if (plan.NamedCaptureArrays.ContainsKey(renderer))
                {
                    if (renderer is ParticleSystemRenderer) particleCapture = true;
                    continue;
                }
                var filter = renderer ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = filter ? filter.sharedMesh : null;
                var materials = renderer ? renderer.sharedMaterials : Array.Empty<Material>();
                // A live producer can add a block when the pooled renderer is activated.
                // Bind this role to the original renderer so Unity applies supported overrides to that draw.
                if (!(renderer is MeshRenderer) || !mesh || mesh.subMeshCount < 1 || materials.Length < mesh.subMeshCount
                    || !materials[0] || !plan.CurrentMaterials.TryGetValue(materials[0], out var family))
                    throw new NotSupportedException("Prepared mono views require a complete static Material array.");
                bool publishesBloomFog = true, nativeArray = true;
                foreach (var material in materials)
                {
                    if (!material || !plan.CurrentMaterials.TryGetValue(material, out var slot))
                        throw new NotSupportedException("A prepared mono slot has no current Material owner.");
                    publishesBloomFog &= slot.Contracts.Length == 1 && slot.Contracts[0].CurrentUrpForward?.UsesCurrentBloomFog == true;
                    nativeArray &= slot.Contracts.Length == 1 && slot.Contracts[0].NativeAuthoredCamera != null;
                }
                bool hasOverrides = renderer.HasPropertyBlock();
                if (publishesBloomFog ? mesh.subMeshCount != materials.Length : materials.Length > 1 && (!nativeArray || hasOverrides))
                    throw new NotSupportedException("Prepared arrays require complete native single-pass slots or one current bloom/fog slot per submesh.");
                if (hasOverrides || publishesBloomFog)
                {
                    if (plan.Scope.Renderers.Length != 1 || plan.CurrentRenderers.Count != 1
                        || plan.CurrentMaterials.Count != materials.Distinct().Count()
                        || materials.Any(material => !PreparedCurrentRendererArrayOwner.SupportsOpaquePublication(plan.CurrentMaterials[material])))
                        throw new NotSupportedException("The renderer property block requires a separately qualified current draw on its original owner.");
                    plan.PublishedCurrentArrays.Add(renderer, new PreparedCurrentRendererArrayOwner(plan.Scope, renderer, plan.CurrentMaterials));
                    monoViewHold = publishesBloomFog
                        ? "The prepared bloom/fog pass needs a separate auxiliary mono-camera producer and coordinate proof."
                        : "The animated original static renderer has no qualified auxiliary mono-camera material publication.";
                    continue;
                }
                if (family.Contracts.Any(contract => contract.NativeAuthoredCamera != null)
                    && (renderer.isPartOfStaticBatch || ((MeshRenderer)renderer).additionalVertexStreams))
                    throw new NotSupportedException("Native mono direct views require the original nonbatched MeshRenderer without additional vertex streams.");
            }
            var result = new Dictionary<Material, PreparedMonoCameraRoleBinding>();
            foreach (var pair in plan.CurrentMaterials)
            {
                if (plan.PublishedCurrentArrays.Count != 0) continue;
                if (plan.PairedParticleCapture || particleCapture)
                {
                    monoViewHold = "A paired particle capture needs a separately qualified mono-camera variant.";
                    continue;
                }
                var contracts = pair.Value.Contracts;
                bool transparent = contracts.Length == 1 && contracts[0].NativeAuthoredCamera?.IsTransparentSinglePass == true;
                bool capture = contracts.All(contract => contract.PreparedNamedCaptureMaterial != null);
                bool bloomFog = contracts.Length == 1 && contracts[0].CurrentUrpForward?.UsesCurrentBloomFog == true;
                try
                {
                    if (!TryGetMonoCameraCompanion(pair.Key, out var companion, out var reason))
                    {
                        if (capture || transparent || bloomFog || IsCaptureCompanion(plan, pair.Key))
                        { monoViewHold = reason; continue; }
                        throw new NotSupportedException(reason);
                    }
                    var role = companion.AcceptHeadRole(pair.Value);
                    PreviewMonoShaderContract.RequirePreparedMonoCameraRoles(role);
                    result.Add(pair.Key, role);
                }
                catch (NotSupportedException failure) when (transparent) { monoViewHold = failure.Message; }
            }
            plan.IsPreparedCameraSetPlan = true; plan.Kind = PreparedForwardRootPlanKind.PreparedCameraSet;
            // The mono companion has no private color list. Attaching the view
            // after the primary is active must not report a partial draw as ready.
            plan.PreparedMonoViewHold = monoViewHold ?? (plan.NativeOverlays != null
                ? "A native overlay needs the private transparent list on this camera." : null);
            plan.PreparedCameraRoles = result; roles = result; return plan;
        }

        // The qualified capture array owns every source slot as a unit. A missing
        // companion holds the auxiliary view of this group, just like the capture.
        private static bool IsCaptureCompanion(PreparedForwardRootPlan plan, Material source)
        {
            foreach (var slots in plan.NamedCaptureArrays.Values)
                foreach (var family in slots.Values)
                    if (family.Contracts.Length == 1 && family.Contracts[0].PreparedNativeStaticSlot?.Source == source)
                        return true;
            return false;
        }
    }
}
