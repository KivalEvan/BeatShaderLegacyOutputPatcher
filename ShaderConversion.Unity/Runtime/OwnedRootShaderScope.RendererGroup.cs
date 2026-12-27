using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    // One parent inventory is shared by all instance-bound group plans. It owns no
    // renderers or native resources; the parent retains it and handles invalidation.
    internal sealed class PreparedRootRendererInventory
    {
        private readonly object sourceIdentity;
        private readonly IReadOnlyDictionary<Shader, ShaderConversionReport> sourceMapping;
        private readonly Renderer[] originals;
        private readonly HashSet<Renderer> originalSet;
        private readonly Action<Exception> invalidated;
        private readonly List<Renderer> current = new List<Renderer>();
        private readonly List<CanvasRenderer> canvases = new List<CanvasRenderer>();
        private readonly List<OwnedRootShaderScope> scopes = new List<OwnedRootShaderScope>();
        private readonly Dictionary<Renderer, ProjectionOwner> projections = new Dictionary<Renderer, ProjectionOwner>();
        private readonly Dictionary<Renderer, PreparedRendererGroupSelection> companions = new Dictionary<Renderer, PreparedRendererGroupSelection>();
        private Exception failure;
        internal GameObject Root { get; }
        internal bool LocalOnly { get; }
        internal IReadOnlyDictionary<Shader, ShaderConversionReport> Mapping { get; }

        internal PreparedRootRendererInventory(GameObject root, BundleConversionResult conversion,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping, Action<Exception> invalidated)
            : this(root, conversion, fullMapping, OwnedRootShaderScope.CaptureReportMapping(conversion, fullMapping), invalidated) { }

        internal PreparedRootRendererInventory(GameObject root, LoadedCurrentUrpForwardBundle bundle,
            Action<Exception> invalidated, bool localOnly = false)
            : this(root, bundle.Prepared.Source.Identity, bundle.ShaderReports,
                bundle.GetLiveShaderReportsForInventory(), invalidated, localOnly) { }

        private PreparedRootRendererInventory(GameObject root, object sourceIdentity,
            IReadOnlyDictionary<Shader, ShaderConversionReport> fullMapping,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping, Action<Exception> invalidated, bool localOnly = false)
        {
            if (!root || !root.scene.IsValid()) throw new ArgumentException("A group inventory requires an actual owned scene root.", nameof(root));
            this.invalidated = invalidated ?? throw new ArgumentNullException(nameof(invalidated));
            this.sourceIdentity = sourceIdentity ?? throw new ArgumentNullException(nameof(sourceIdentity));
            Root = root; sourceMapping = fullMapping; Mapping = mapping;
            LocalOnly = localOnly;
            originals = localOnly ? root.GetComponents<Renderer>() : root.GetComponentsInChildren<Renderer>(true);
            originalSet = new HashSet<Renderer>(originals);
            ValidateMembership();
        }

        internal PreparedRendererGroupSelection[] PreparePartition(Renderer[][] groups)
        {
            ValidateMembership();
            var accounted = new HashSet<Renderer>();
            var selections = new PreparedRendererGroupSelection[groups.Length];
            for (int index = 0; index < groups.Length; index++)
            {
                var members = groups[index];
                if (members.Length == 0 || members.Any(renderer => !renderer || !originalSet.Contains(renderer) || !accounted.Add(renderer)))
                    throw new NotSupportedException("Renderer groups require distinct complete original Renderer owners from one parent inventory.");
                selections[index] = new PreparedRendererGroupSelection(this, members);
            }
            if (accounted.Count != originals.Length)
                throw new NotSupportedException("Every excluded original Renderer requires its explicit retained peer owner.");
            return selections;
        }

        // Membership refreshes this ordered snapshot, including currently owned helpers.
        internal Renderer[] CaptureValidatedGroup(PreparedRendererGroupSelection group)
            => current.Where(group.OwnsRenderer).ToArray();

        internal IReadOnlyDictionary<Shader, ShaderConversionReport> RequireMapping(GameObject root,
            BundleConversionResult result, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping)
            => RequireMappingCore(root, result, mapping);

        internal IReadOnlyDictionary<Shader, ShaderConversionReport> RequireMapping(GameObject root,
            PreparedBundleSource source, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping)
            => RequireMappingCore(root, source?.Identity ?? throw new ArgumentNullException(nameof(source)), mapping);

        private IReadOnlyDictionary<Shader, ShaderConversionReport> RequireMappingCore(GameObject root,
            object identity, IReadOnlyDictionary<Shader, ShaderConversionReport> mapping)
        {
            ThrowIfInvalidated();
            if (identity == null || !ReferenceEquals(root, Root) || !ReferenceEquals(identity, sourceIdentity)
                || !ReferenceEquals(mapping, sourceMapping) && !ReferenceEquals(mapping, Mapping))
                throw new NotSupportedException("A renderer group requires its exact parent inventory, non-null source identity and complete native report map.");
            return Mapping;
        }

        internal void TrackScope(OwnedRootShaderScope scope) { scopes.Add(scope); }

        internal void RegisterProjectionHelper(PreparedRendererGroupSelection group, PreparedMixedStaticProjection projection, Renderer renderer)
        {
            ThrowIfInvalidated();
            if (!renderer || originalSet.Contains(renderer) || projections.ContainsKey(renderer))
                throw new NotSupportedException("A renderer group projection needs distinct exact private helpers.");
            projections.Add(renderer, new ProjectionOwner(group, projection));
        }

        internal bool OwnsHelper(PreparedRendererGroupSelection group, Renderer renderer)
            => projections.TryGetValue(renderer, out var projection) && ReferenceEquals(projection.Group, group)
                || companions.TryGetValue(renderer, out var companion) && ReferenceEquals(companion, group);

        // Only renderer identity/order, typed helper ownership and Canvas membership are
        // inspected here. Original report/hash audits and peer Material arrays stay cold.
        internal void ValidateMembership(bool permitDestroyedRenderers = false)
        {
            // Invalidation permanently forbids reuse, but safe retirement may still
            // prove current ownership after the parent removes an unknown owner.
            if (!permitDestroyedRenderers) ThrowIfInvalidated();
            try
            {
                companions.Clear();
                foreach (var scope in scopes) scope.AppendGroupCompanions(companions);
                if (permitDestroyedRenderers && !Root && originals.All(renderer => !renderer)
                    && projections.Keys.All(renderer => !renderer) && companions.Keys.All(renderer => !renderer)) return;
                if (!Root) throw new NotSupportedException("The renderer-group parent root was destroyed before its owners retired.");
                if (LocalOnly) Root.GetComponents(canvases);
                else Root.GetComponentsInChildren(true, canvases);
                if (canvases.Count != 0) throw new NotSupportedException("The renderer-group parent acquired an unowned CanvasRenderer.");
                if (LocalOnly) Root.GetComponents(current);
                else Root.GetComponentsInChildren(true, current);
                int originalIndex = 0;
                foreach (var renderer in current)
                {
                    if (projections.ContainsKey(renderer) || companions.ContainsKey(renderer)) continue;
                    while (permitDestroyedRenderers && originalIndex < originals.Length && !originals[originalIndex]) originalIndex++;
                    if (originalIndex == originals.Length || !ReferenceEquals(renderer, originals[originalIndex++]))
                        throw new NotSupportedException("The renderer-group parent changed its complete original renderer inventory.");
                }
                while (permitDestroyedRenderers && originalIndex < originals.Length && !originals[originalIndex]) originalIndex++;
                if (originalIndex != originals.Length)
                    throw new NotSupportedException("The renderer-group parent lost an original renderer.");
                foreach (var pair in projections)
                    if ((!pair.Key && !pair.Value.Projection.IsRetired) || pair.Key && !current.Contains(pair.Key))
                        throw new NotSupportedException("The renderer-group parent lost or detached an exact projection helper.");
                foreach (var renderer in companions.Keys)
                    if (!renderer || !current.Contains(renderer))
                        throw new NotSupportedException("The renderer-group parent lost or detached an exact camera helper.");
            }
            catch (NotSupportedException error)
            {
                Invalidate(error);
                throw;
            }
        }

        internal void Invalidate(Exception error)
        {
            if (failure != null) return;
            failure = error;
            // The parent schedules whole-inventory quarantine/retirement. A group
            // callback must not destroy peers while a camera iteration is in progress.
            invalidated(error);
        }

        private void ThrowIfInvalidated()
        {
            if (failure != null) throw new NotSupportedException("The renderer-group parent inventory is invalid; retire its prepared plans.", failure);
        }

        private sealed class ProjectionOwner
        {
            internal readonly PreparedRendererGroupSelection Group;
            internal readonly PreparedMixedStaticProjection Projection;
            internal ProjectionOwner(PreparedRendererGroupSelection group, PreparedMixedStaticProjection projection)
            { Group = group; Projection = projection; }
        }
    }

    internal sealed class PreparedRendererGroupSelection
    {
        private readonly HashSet<Renderer> selected;
        internal PreparedRootRendererInventory Inventory { get; }

        internal PreparedRendererGroupSelection(PreparedRootRendererInventory inventory, Renderer[] renderers)
        {
            Inventory = inventory;
            selected = new HashSet<Renderer>(renderers);
        }

        internal IReadOnlyDictionary<Shader, ShaderConversionReport> RequireMapping(GameObject root, BundleConversionResult result,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping) => Inventory.RequireMapping(root, result, mapping);
        internal IReadOnlyDictionary<Shader, ShaderConversionReport> RequireMapping(GameObject root, PreparedBundleSource source,
            IReadOnlyDictionary<Shader, ShaderConversionReport> mapping) => Inventory.RequireMapping(root, source, mapping);

        internal Renderer[] CaptureRenderers()
        {
            ValidateOwnership();
            return Inventory.CaptureValidatedGroup(this);
        }

        internal void ValidateOwnership(bool permitDestroyedRenderers = false)
            => Inventory.ValidateMembership(permitDestroyedRenderers);

        internal bool OwnsRenderer(Renderer renderer) => selected.Contains(renderer) || Inventory.OwnsHelper(this, renderer);
        internal void FilterToOwnedRenderers(List<Renderer> renderers)
        {
            for (int index = renderers.Count - 1; index >= 0; index--)
                if (!OwnsRenderer(renderers[index])) renderers.RemoveAt(index);
        }

    }

    internal sealed partial class OwnedRootShaderScope
    {
        private PreparedRendererGroupSelection rendererGroup;
        private Material[][] preparedGroupMaterials;
        private Shader[][] preparedGroupShaders;
        internal bool IsRendererGroup => rendererGroup != null;
        internal bool SharesInventory(OwnedRootShaderScope other) => rendererGroup != null && other?.rendererGroup != null
            && ReferenceEquals(rendererGroup.Inventory, other.rendererGroup.Inventory);

        private void CaptureRendererGroupAdmission()
        {
            if (rendererGroup == null) return;
            preparedGroupMaterials = Renderers.Select(renderer => renderer is ParticleSystemRenderer particle
                && drawingParticleBodies != null && drawingParticleBodies.TryGetValue(particle, out var body)
                    ? (Material[])body.OriginalSlots.Clone() : renderer.sharedMaterials).ToArray();
            preparedGroupShaders = preparedGroupMaterials.Select(slots => slots.Select(material => material ? material.shader : null).ToArray()).ToArray();
        }

        internal void ValidateRendererGroupAdmission()
        {
            if (rendererGroup == null) return;
            rendererGroup.ValidateOwnership();
            for (int index = 0; index < Renderers.Length; index++)
            {
                var renderer = Renderers[index];
                if (!renderer) throw new NotSupportedException("A prepared renderer-group source was destroyed before publication.");
                var current = renderer.sharedMaterials;
                bool drawingBody = ValidateDrawingParticleSlots(renderer, current, preparedGroupMaterials[index]);
                if (current.Length != preparedGroupMaterials[index].Length && !drawingBody)
                    throw new NotSupportedException("A prepared renderer-group source changed its complete Material array before publication.");
                for (int slot = 0; slot < current.Length; slot++)
                {
                    var material = current[slot];
                    if (!ReferenceEquals(material, preparedGroupMaterials[index][slot])
                        || !ReferenceEquals(material, null) && (!material || material.shader != preparedGroupShaders[index][slot]))
                        throw new NotSupportedException("A prepared renderer-group source changed an exact Material/Shader slot before publication.");
                }
            }
        }

        internal void RegisterProjectionHelper(PreparedMixedStaticProjection projection, Renderer renderer)
            => rendererGroup?.Inventory.RegisterProjectionHelper(rendererGroup, projection, renderer);
        internal void RequireGroupMaterialRetirement(ICollection<Material> ownedCopies)
        {
            if (rendererGroup == null) return;
            rendererGroup.ValidateOwnership(permitDestroyedRenderers: true);
            if (ownedCopies.Count == 0) return;
            // This is a retirement audit, never a rendering hot-path check. A group
            // may restore its own arrays, but cannot rewrite a peer's escaped copy.
            foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!candidate || rendererGroup.OwnsRenderer(candidate)) continue;
                candidate.GetSharedMaterials(currentMaterials);
                foreach (var material in currentMaterials)
                    if (ownedCopies.Contains(material))
                        throw new NotSupportedException("A renderer-group private Material escaped its owned renderer arrays; retain quarantine and copies until removed.");
            }
        }
        internal void FilterGroupInventory(List<Renderer> renderers)
        {
            if (rendererGroup == null) return;
            rendererGroup.ValidateOwnership();
            rendererGroup.FilterToOwnedRenderers(renderers);
        }
        internal OwnedRootShaderScope RecaptureForProjection(BundleConversionResult conversion)
        {
            if (conversion == null) throw new ArgumentNullException(nameof(conversion));
            if (PreparedSource != null)
            {
                if (!ReferenceEquals(PreparedSource.Conversion, conversion))
                    throw new NotSupportedException("A projected scope requires its exact genuine prepared conversion.");
                return RecaptureForProjection(PreparedSource);
            }
            if (!ReferenceEquals(SourceIdentity, conversion))
                throw new NotSupportedException("A projected scope requires its exact source conversion.");
            return Capture(Root, conversion, Mapping, validation: Validation, rendererGroup: rendererGroup, dormant: dormantScope);
        }
        internal OwnedRootShaderScope RecaptureForProjection(PreparedBundleSource source)
        {
            if (source == null || !ReferenceEquals(SourceIdentity, source.Identity))
                throw new NotSupportedException("A projected scope requires its exact non-null prepared source identity.");
            return Capture(Root, source, Mapping, validation: Validation, rendererGroup: rendererGroup, dormant: dormantScope);
        }

        internal void AppendGroupCompanions(Dictionary<Renderer, PreparedRendererGroupSelection> companions)
        {
            if (rendererGroup == null) return;
            RemoveReleasedCurrentForwardCompanions();
            foreach (var pair in currentForwardCompanions)
            {
                if (!ReferenceEquals(pair.Key, pair.Value.Renderer) || !Renderers.Contains(pair.Value.SourceRenderer)
                    || companions.ContainsKey(pair.Key))
                    throw new NotSupportedException("A camera helper lost its one exact renderer-group source owner.");
                // Detailed helper/Material validation belongs to this scope, not peers.
                companions.Add(pair.Key, rendererGroup);
            }
        }
    }
}
