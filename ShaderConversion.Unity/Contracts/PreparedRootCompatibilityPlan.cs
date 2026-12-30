using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Planned input or draw strategy for a complete renderer dependency group.</summary>
    public enum PreparedCompatibilityStrategy
    {
        /// <summary>Use the qualified authored shader path and its original input requirements.</summary>
        Direct,
        /// <summary>Supply a qualified URP equivalent whose timing or behavior can differ from the original.</summary>
        UrpEquivalent,
        /// <summary>Bind a default value or resource admitted by the selected input policy.</summary>
        MeaningfulDefault,
        /// <summary>Omit an optional input or contribution under its declared policy and proof.</summary>
        SafeOptionalDisable,
        /// <summary>Use an authenticated base-color Material mapping.</summary>
        MappedUrp,
        /// <summary>Hold the dependent group under suppression because no selected path qualifies.</summary>
        Blocked
    }
    /// <summary>Camera ownership used to register a prepared compatibility group.</summary>
    public enum PreparedCompatibilityCohort
    {
        /// <summary>Shared set for supported ordinary camera services and compatible companion groups.</summary>
        OrdinaryCameraSet,
        /// <summary>Shared set for retained stock renderer-list roles.</summary>
        RetainedStockCameraSet,
        /// <summary>Prepared primary view with independently qualified auxiliary mono views.</summary>
        PreparedCameraSet,
        /// <summary>Single camera attachment used for exclusive prepared draw ownership.</summary>
        ExclusiveCamera
    }
    /// <summary>Camera ownership permitted when ranking candidate cohorts.</summary>
    public enum PreparedCompatibilityViewPolicy
    {
        /// <summary>Consider the shared camera cohorts only.</summary>
        SharedCameras,
        /// <summary>Consider the exclusive attachment and the shared cohorts.</summary>
        ExclusiveCamera
    }

    /// <summary>Immutable source decision evidence for one complete renderer-array dependency group.</summary>
    public sealed class PreparedCompatibilityGroup
    {
        internal readonly int[] Indices;
        internal readonly PreparedInactiveDescendantPolicy InactivePolicy;
        internal readonly Candidate[] Candidates;
        internal readonly PreparedNativeTextureSprite NativeTextureSprite;
        internal readonly Shader[] NativeUrpCameraSlots;
        internal PreparedCompatibilityGroup(int id, int[] indices, Candidate[] candidates, string dependency, PreparedInactiveDescendantPolicy inactivePolicy, string sourceMaterialHold = null, PreparedNativeTextureSprite nativeTextureSprite = null, Shader[] nativeUrpCameraSlots = null)
        { Id = id; Indices = indices; Candidates = candidates; Dependency = dependency; InactivePolicy = inactivePolicy;
            SourceMaterialHold = sourceMaterialHold; NativeTextureSprite = nativeTextureSprite; NativeUrpCameraSlots = nativeUrpCameraSlots;
            CameraPassOmissions = new ReadOnlyDictionary<PreparedCompatibilityCohort, IReadOnlyList<CameraAuxiliaryPassOmission>>(
                candidates.Where(candidate => candidate.Hold == null && candidate.OmittedPasses.Count != 0)
                    .ToDictionary(candidate => candidate.Cohort, candidate => candidate.OmittedPasses));
            DegradedCameraCohorts = Array.AsReadOnly(candidates.Where(candidate => candidate.Hold == null
                    && (candidate.OmittedPasses.Count != 0 || candidate.UsesOpaqueCapture))
                .Select(candidate => candidate.Cohort).ToArray()); }
        /// <summary>Zero-based group identifier within its source recipe.</summary>
        public int Id { get; }
        /// <summary>Number of original renderers covered by this group.</summary>
        public int RendererCount => Indices.Length;
        /// <summary>Description of the renderer, Material array or capture dependency held together by this group.</summary>
        public string Dependency { get; }
        /// <summary>A known retained unconverted Shader in an active slot prevents this complete group from drawing.</summary>
        public string SourceMaterialHold { get; }
        /// <summary>Explicit forward-only omissions; original auxiliary roles and requirements remain unfulfilled.</summary>
        public IReadOnlyDictionary<PreparedCompatibilityCohort, IReadOnlyList<CameraAuxiliaryPassOmission>> CameraPassOmissions { get; }
        /// <summary>Cohorts that omit an authored auxiliary pass or substitute the opaque camera image for an authored capture.</summary>
        public IReadOnlyList<PreparedCompatibilityCohort> DegradedCameraCohorts { get; }
        /// <summary>Produced typed input choices, not a claim that a default/inactive resource is currently selected.</summary>
        public IReadOnlyList<PreparedCompatibilityStrategy> AvailableInputStrategies { get; internal set; }
        /// <summary>Initial rejection reasons keyed by unavailable camera cohort.</summary>
        public IReadOnlyDictionary<PreparedCompatibilityCohort, string> Holds => new ReadOnlyDictionary<PreparedCompatibilityCohort, string>(
            Candidates.Where(value => value.Hold != null).ToDictionary(value => value.Cohort, value => value.Hold));
        internal sealed class Candidate
        {
            internal readonly PreparedCompatibilityCohort Cohort;
            internal readonly PreparedCompatibilityStrategy Strategy;
            internal readonly string Hold;
            internal readonly IReadOnlyList<PreparedCompatibilityStrategy> Inputs;
            internal readonly Material[] MappedOriginals;
            internal readonly IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses;
            internal readonly bool ExclusiveTrailCompanion;
            internal readonly bool UsesOpaqueCapture;
            internal Candidate(PreparedCompatibilityCohort cohort, PreparedCompatibilityStrategy strategy, string hold = null,
                IReadOnlyList<PreparedCompatibilityStrategy> inputs = null, Material[] mappedOriginals = null,
                IReadOnlyList<CameraAuxiliaryPassOmission> omittedPasses = null, bool exclusiveTrailCompanion = false,
                bool usesOpaqueCapture = false)
            { Cohort = cohort; Strategy = strategy; Hold = hold; Inputs = inputs ?? Array.Empty<PreparedCompatibilityStrategy>();
                OmittedPasses = omittedPasses ?? Array.Empty<CameraAuxiliaryPassOmission>();
                MappedOriginals = mappedOriginals == null ? Array.Empty<Material>() : (Material[])mappedOriginals.Clone();
                ExclusiveTrailCompanion = exclusiveTrailCompanion; UsesOpaqueCapture = usesOpaqueCapture; }
        }
    }

    /// <summary>A cached source recipe; binding creates fresh instance plans and never reuses a mutable registration.</summary>
    public sealed class PreparedRootCompatibilityPlan
    {
        internal const string HeldShaderReason = "The source Material uses a retained unconverted Shader.";
        private readonly RendererRecipe[] renderers;
        private readonly bool needsOrdinaryCompanion;
        private readonly PreparedCompatibilityGroup[] groups;
        internal readonly LoadedCurrentUrpForwardBundle Bundle;
        internal readonly LoadedUrpMaterialFallbackBundle Fallback;
        internal readonly INativeShaderResources Resources;
        internal readonly GameObject PlanningCache;
        /// <summary>Exact original prefab used to prepare this recipe. Retain its lifetime and protected layout through binding.</summary>
        public GameObject SourceRoot { get; }
        /// <summary>Complete dependency groups in recipe order, with ids local to this recipe.</summary>
        public IReadOnlyList<PreparedCompatibilityGroup> Groups { get; }
        /// <summary>Preparation decisions reported by the exact source bundle owner.</summary>
        public IReadOnlyList<PreparedInputResolution> InputResolutions => Bundle.Prepared.InputResolutions;
        /// <summary>Process-local identity assigned when preparing this recipe.</summary>
        public int RecipeId { get; }
        /// <summary>Motion allowance for certified non-drawing inactive descendants.</summary>
        public PreparedDormantTransformPolicy DormantTransformPolicy { get; }
        private static int nextId;
        internal readonly HashSet<Transform> ActivationTargets;
        internal readonly HashSet<(MeshRenderer Renderer, int Slot)> AnimatedMaterialTargets;
        internal bool IsAnimatedSlot(int index, int slot) => renderers[index].AnimatedSlots?.Contains(slot) == true;

        // Activation is a property of the complete renderer group. Resolve it once
        // from the planning hierarchy and reuse it when binding each instance.
        private PreparedInactiveDescendantPolicy InactivePolicyFor(int[] indices, Renderer[] originals)
        {
            if (ActivationTargets != null)
                foreach (int index in indices)
                {
                    if (!(originals[index] is MeshRenderer mesh)) continue;
                    for (var node = mesh.transform; node && node != PlanningCache.transform; node = node.parent)
                        if (ActivationTargets.Contains(node)) return PreparedInactiveDescendantPolicy.RequireAllRenderers;
                }
            return PreparedInactiveDescendantPolicy.DeferNonDrawingStaticMeshRenderers;
        }

        internal PreparedRootCompatibilityPlan(LoadedCurrentUrpForwardBundle bundle, GameObject source, GameObject planningCache,
            INativeShaderResources resources, LoadedUrpMaterialFallbackBundle fallback)
            : this(bundle, source, planningCache, resources, fallback, PreparedDormantTransformPolicy.Fixed) { }

        internal PreparedRootCompatibilityPlan(LoadedCurrentUrpForwardBundle bundle, GameObject source, GameObject planningCache,
            INativeShaderResources resources, LoadedUrpMaterialFallbackBundle fallback, PreparedDormantTransformPolicy dormantTransformPolicy,
            HashSet<Transform> activationTargets = null, HashSet<(MeshRenderer Renderer, int Slot)> animatedMaterialTargets = null)
        {
            ActivationTargets = activationTargets;
            AnimatedMaterialTargets = animatedMaterialTargets;
            Bundle = bundle; SourceRoot = source; Resources = resources; Fallback = fallback; DormantTransformPolicy = dormantTransformPolicy;
            PlanningCache = planningCache;
            if (!source || !planningCache || !planningCache.scene.IsValid() || planningCache.activeInHierarchy)
                throw new ArgumentException("Prepare compatibility with the exact source and its owned inactive planning cache.", nameof(planningCache));
            renderers = source.GetComponentsInChildren<Renderer>(true).Select(renderer => new RendererRecipe(source.transform, renderer)).ToArray();
            var originals = renderers.Select(renderer => renderer.Resolve(planningCache.transform, fallback)).ToArray();
            if (animatedMaterialTargets != null)
                foreach (var target in animatedMaterialTargets)
                {
                    int index = Array.IndexOf(originals, target.Renderer);
                    if (index < 0) throw new ArgumentException("An animated material target is missing from the source recipe.", nameof(animatedMaterialTargets));
                    renderers[index].AddAnimatedSlot(target.Slot);
                }
            var partitions = bundle.PrepareCompatibilityCapturePartitions(planningCache, originals, resources, out bool hasControlledCapture);
            var inventory = new PreparedRootRendererInventory(planningCache, bundle,
                failure => { throw new System.IO.InvalidDataException("The prepared source inventory changed.", failure); });
            var selections = inventory.PreparePartition(partitions.Select(indices => indices.Select(index => originals[index]).ToArray()).ToArray());
            groups = partitions.Select((indices, id) =>
            {
                var selection = selections[id];
                var inactive = InactivePolicyFor(indices, originals);
                var candidates = new List<PreparedCompatibilityGroup.Candidate>();
                var materialHold = bundle.HasHeldSourceMaterials && indices.Any(index => HasHeldActiveMaterial(originals[index], bundle))
                    ? HeldShaderReason : null;
                // A material-reference key can replace the entire prepared slot after activation.
                // Keep the native clip, but never publish static bindings for this capture partition.
                if (materialHold == null && animatedMaterialTargets != null)
                    foreach (var index in indices)
                        if (renderers[index].AnimatedSlots != null)
                        {
                            materialHold = "Native animation replaces a Material slot in this renderer group.";
                            break;
                        }
                if (materialHold == null && !hasControlledCapture && indices.Length == 1)
                {
                    int index = indices[0];
                    var nativeSlots = bundle.TryPrepareNativeUrpCameraSlots(renderers[index].Source, originals[index]);
                    if (nativeSlots != null)
                    {
                        foreach (PreparedCompatibilityCohort cohort in Enum.GetValues(typeof(PreparedCompatibilityCohort)))
                            candidates.Add(new PreparedCompatibilityGroup.Candidate(cohort, PreparedCompatibilityStrategy.Direct));
                        return new PreparedCompatibilityGroup(id, indices, candidates.ToArray(),
                            "Native URP camera draws every active Material slot", inactive, nativeUrpCameraSlots: nativeSlots)
                        { AvailableInputStrategies = Array.AsReadOnly(new[] { PreparedCompatibilityStrategy.Direct }) };
                    }
                }
                foreach (PreparedCompatibilityCohort cohort in Enum.GetValues(typeof(PreparedCompatibilityCohort)))
                {
                    if (materialHold != null)
                    {
                        candidates.Add(new PreparedCompatibilityGroup.Candidate(cohort, PreparedCompatibilityStrategy.Blocked, materialHold));
                        continue;
                    }
                    try
                    {
                        var prepared = PrepareCandidate(bundle, planningCache, resources, selection, cohort, inactive, dormantTransformPolicy: dormantTransformPolicy);
                        if (fallback != null && cohort == PreparedCompatibilityCohort.PreparedCameraSet
                            && prepared.Forward.DormantStaticDescendants.Count != 0
                            && indices.All(index => prepared.Forward.DormantStaticDescendants.ContainsNonemptyMesh(originals[index])
                                && renderers[index].HasCompleteFallback(fallback)))
                        {
                            // A suppression-only result does not prove the source can draw after activation.
                            // Resolve the active role now while the complete original array can still be mapped.
                            bundle.CreatePreparedCameraSetPlan(planningCache, resources, out _,
                                PreparedInactiveDescendantPolicy.RequireAllRenderers, selection, dormantTransformPolicy);
                        }
                        candidates.Add(new PreparedCompatibilityGroup.Candidate(cohort, prepared.Strategy, inputs: prepared.Inputs,
                            omittedPasses: prepared.OmittedPasses, exclusiveTrailCompanion: prepared.Retained?.IsExclusiveTrailCompanion == true,
                            usesOpaqueCapture: prepared.UsesOpaqueCapture));
                    }
                    catch (NotSupportedException failure)
                    {
                        string reason = failure.Message;
                        if (fallback != null && cohort == PreparedCompatibilityCohort.RetainedStockCameraSet)
                        {
                            var materials = indices.SelectMany(index => originals[index].sharedMaterials).Distinct().ToArray();
                            var mapped = materials.Where(material => !bundle.CanPrepareStockSlot(material)).ToArray();
                            if (mapped.Length != 0 && mapped.Length < materials.Length)
                            {
                                try
                                {
                                    var mixed = PrepareCandidate(bundle, planningCache, resources, selection, cohort, inactive,
                                        mappedMaterials: mapped, fallback: fallback, dormantTransformPolicy: dormantTransformPolicy);
                                    candidates.Add(new PreparedCompatibilityGroup.Candidate(cohort, PreparedCompatibilityStrategy.MappedUrp,
                                        inputs: mixed.Inputs, mappedOriginals: mapped, omittedPasses: mixed.OmittedPasses,
                                        usesOpaqueCapture: mixed.UsesOpaqueCapture));
                                    continue;
                                }
                                catch (NotSupportedException mixedFailure) { reason += " Mixed slots: " + mixedFailure.Message; }
                            }
                        }
                        candidates.Add(new PreparedCompatibilityGroup.Candidate(cohort, PreparedCompatibilityStrategy.Blocked, reason));
                    }
                }
                // Only attempt a direct Sprite when every camera route held this
                // single renderer and its authored Material itself is available.
                if (materialHold == null && indices.Length == 1 && originals[indices[0]] is SpriteRenderer
                    && candidates.All(candidate => candidate.Hold != null))
                {
                    var sprite = PreparedNativeTextureSprite.TryPrepare(renderers[indices[0]].Source, originals[indices[0]], bundle);
                    if (sprite != null)
                    {
                        for (int i = 0; i < candidates.Count; i++)
                            candidates[i] = new PreparedCompatibilityGroup.Candidate(candidates[i].Cohort, PreparedCompatibilityStrategy.Direct);
                        return new PreparedCompatibilityGroup(id, indices, candidates.ToArray(),
                            "Native SpriteRenderer-owned Texture2D and authored shader", inactive, nativeTextureSprite: sprite)
                        { AvailableInputStrategies = Array.AsReadOnly(new[] { PreparedCompatibilityStrategy.Direct }) };
                    }
                }
                var group = new PreparedCompatibilityGroup(id, indices, candidates.ToArray(), indices.Length > 1
                    ? "Controlled capture and qualified current opaque reflection prefix" : originals[indices[0]] is SkinnedMeshRenderer
                        ? "Complete original skinned Material array" : renderers[indices[0]].DormantTrail
                            ? "Billboard body0; original disabled trail1 input retained" : "Complete original Renderer Material array", inactive, materialHold);
                group.AvailableInputStrategies = Array.AsReadOnly(candidates.Where(candidate => candidate.Hold == null).SelectMany(candidate => candidate.Inputs)
                    .Distinct().OrderBy(strategy => strategy).ToArray());
                return group;
            }).ToArray();
            // Once a retained root also needs the ordinary renderer path, prefer it
            // for complete direct mesh groups. A helper cannot see property blocks
            // published on the original renderer after this prefab is prepared.
            foreach (var group in groups)
                if (group.Candidates.Any(c => c.Cohort == PreparedCompatibilityCohort.OrdinaryCameraSet && c.Hold == null)
                    && group.Candidates.Any(c => c.Cohort == PreparedCompatibilityCohort.RetainedStockCameraSet && c.Hold != null))
                {
                    needsOrdinaryCompanion = true;
                    break;
                }
            Groups = Array.AsReadOnly(groups);
            RecipeId = System.Threading.Interlocked.Increment(ref nextId);
        }

        private static bool HasHeldActiveMaterial(Renderer renderer, LoadedCurrentUrpForwardBundle bundle)
        {
            var slots = renderer.sharedMaterials;
            if (renderer is ParticleSystemRenderer particle
                && PreparedNonDrawingParticleBody.HasTrailOnlyRole(particle, particle.GetComponent<ParticleSystem>(), slots)
                && slots[1].shader && bundle.ShaderReports.TryGetValue(slots[1].shader, out var report)
                && bundle.Prepared.RetainedStockCameraShaders.ContainsKey(report))
            {
                // The retained trail owner revalidates this mode, the complete array,
                // and the unchanged body Material. That slot cannot draw in None mode.
                return bundle.IsHeldSourceMaterial(slots[1]);
            }
            return slots.Any(bundle.IsHeldSourceMaterial);
        }

        /// <summary>Ranks permitted cohorts by group coverage and strategy, including qualified companion groups.</summary>
        public PreparedCompatibilityCohort ChooseCohort(PreparedCompatibilityViewPolicy views)
        {
            var allowed = Enum.GetValues(typeof(PreparedCompatibilityCohort)).Cast<PreparedCompatibilityCohort>()
                .Where(cohort => views == PreparedCompatibilityViewPolicy.ExclusiveCamera || cohort != PreparedCompatibilityCohort.ExclusiveCamera);
            // An exclusive attachment can retain its own capture/mesh groups and borrow
            // eligible particle groups. Count that outcome before selecting a primary,
            // otherwise adding a companion can displace working native camera groups.
            return allowed.Select(cohort =>
                {
                    int covered = 0, direct = 0, strategy = 0;
                    foreach (var group in groups)
                    {
                        var primary = group.Candidates.First(candidate => candidate.Cohort == cohort);
                        var selected = primary;
                        if (primary.Hold == null) direct++;
                        else if (cohort == PreparedCompatibilityCohort.ExclusiveCamera || cohort == PreparedCompatibilityCohort.PreparedCameraSet)
                            selected = group.Candidates.FirstOrDefault(candidate => candidate.ExclusiveTrailCompanion) ?? primary;
                        if (selected.Hold == null) covered++;
                        strategy += (int)selected.Strategy;
                    }
                    return (Cohort: cohort, Covered: covered, Direct: direct, Strategy: strategy);
                })
                .OrderByDescending(rank => rank.Covered).ThenBy(rank => rank.Strategy)
                .ThenByDescending(rank => rank.Direct).ThenBy(rank => rank.Cohort).First().Cohort;
        }

        /// <summary>Keeps the preferred owner unless a supported companion admits the held group.</summary>
        public PreparedCompatibilityCohort ChooseComposableCohort(PreparedCompatibilityGroup group, PreparedCompatibilityCohort preferred)
        {
            RequireGroup(group);
            // The consumer assigns its final GameObject layer after planning. A
            // native group in the stock domain bypasses both shared owners. An
            // exclusive view can keep the stock opaque draw on a split array.
            if (group.NativeUrpCameraSlots != null)
            {
                if ((preferred == PreparedCompatibilityCohort.ExclusiveCamera || preferred == PreparedCompatibilityCohort.PreparedCameraSet)
                    && renderers[group.Indices[0]].SplitNativeQueues) return preferred;
                return PreparedCompatibilityCohort.RetainedStockCameraSet;
            }
            if (preferred == PreparedCompatibilityCohort.RetainedStockCameraSet && needsOrdinaryCompanion
                && group.Indices.Length == 1 && renderers[group.Indices[0]].Source is MeshRenderer
                && group.Candidates.Any(c => c.Cohort == PreparedCompatibilityCohort.OrdinaryCameraSet
                    && c.Hold == null && c.Strategy == PreparedCompatibilityStrategy.Direct && c.OmittedPasses.Count == 0))
                return PreparedCompatibilityCohort.OrdinaryCameraSet;
            if (group.Candidates.First(candidate => candidate.Cohort == preferred).Hold == null) return preferred;
            if (preferred == PreparedCompatibilityCohort.ExclusiveCamera || preferred == PreparedCompatibilityCohort.PreparedCameraSet)
                return group.Candidates.Any(candidate => candidate.ExclusiveTrailCompanion)
                    ? PreparedCompatibilityCohort.RetainedStockCameraSet : preferred;
            if (preferred != PreparedCompatibilityCohort.OrdinaryCameraSet && preferred != PreparedCompatibilityCohort.RetainedStockCameraSet) return preferred;
            var other = preferred == PreparedCompatibilityCohort.OrdinaryCameraSet
                ? PreparedCompatibilityCohort.RetainedStockCameraSet : PreparedCompatibilityCohort.OrdinaryCameraSet;
            return group.Candidates.First(candidate => candidate.Cohort == other).Hold == null ? other : preferred;
        }

        /// <summary>Returns this recipe's planned strategy for the supplied group and cohort.</summary>
        public PreparedCompatibilityStrategy StrategyFor(PreparedCompatibilityGroup group, PreparedCompatibilityCohort cohort)
        { RequireGroup(group); return group.Candidates.First(candidate => candidate.Cohort == cohort).Strategy; }

        /// <summary>Returns the original renderers in the supplied complete group.</summary>
        public Renderer[] GetSourceRenderers(PreparedCompatibilityGroup group)
        { RequireGroup(group); return group.Indices.Select(index => renderers[index].Source).ToArray(); }

        /// <summary>Requests active native inputs only; captured disabled Billboard trail1 remains an original borrowed input.</summary>
        public Material[] GetFallbackMaterials(PreparedCompatibilityGroup group)
        {
            RequireGroup(group);
            if (group.SourceMaterialHold != null) return Array.Empty<Material>();
            return group.Indices.SelectMany(index => renderers[index].FallbackMaterials(SourceRoot, Fallback)).ToArray();
        }

        /// <summary>Whether this group's cohort candidate uses both original draw roles and mapped Material owners.</summary>
        public bool RequiresMixedOwner(PreparedCompatibilityGroup group, PreparedCompatibilityCohort cohort)
        { RequireGroup(group); return group.Candidates.First(value => value.Cohort == cohort).MappedOriginals.Length != 0; }

        /// <summary>Whether this cohort is held or requires mapped Material owners. Inspect the resulting fallback materials separately.</summary>
        public bool RequiresFallback(PreparedCompatibilityGroup group, PreparedCompatibilityCohort cohort)
        {
            RequireGroup(group); var candidate = group.Candidates.First(value => value.Cohort == cohort);
            return candidate.Hold != null || candidate.MappedOriginals.Length != 0;
        }
        /// <summary>Returns the cohort's exact mixed-owner source Materials or the active source Materials for a whole-group fallback.</summary>
        public Material[] GetFallbackMaterials(PreparedCompatibilityGroup group, PreparedCompatibilityCohort cohort)
        {
            RequireGroup(group); var candidate = group.Candidates.First(value => value.Cohort == cohort);
            return candidate.MappedOriginals.Length == 0 ? GetFallbackMaterials(group) : (Material[])candidate.MappedOriginals.Clone();
        }

        internal NativeUrpMappedBillboardBody.ActiveTrail BindMappedTrail(int index, GameObject root, ParticleSystemRenderer renderer)
            => renderers[index].BindMappedTrail(SourceRoot, Fallback, root, renderer);

        internal NativeUrpMappedBillboardBody BindMappedBillboard(int index, GameObject root,
            ParticleSystemRenderer renderer, NativeUrpMaterialMappingReceipt mapping, bool nativeTarget)
            => renderers[index].BindMappedBillboard(SourceRoot, Fallback, root, renderer, mapping, nativeTarget);

        /// <summary>Locates and validates this group's renderer occurrences in the supplied scene clone.</summary>
        public Renderer[] ResolveRenderers(GameObject clone, PreparedCompatibilityGroup group)
        { RequireGroup(group); return group.Indices.Select(index => renderers[index].Resolve(clone.transform, Fallback, nativeTarget: true)).ToArray(); }

        /// <summary>Prepares a stable slot only for an independent native particle body in the exact scene clone.</summary>
        /// <remarks>Call before any fallback mapping. On false, retain the group's existing compatibility path.</remarks>
        public bool TryPrepareStableStockParticle(PreparedStableStockParticleSet stock, GameObject clone,
            PreparedCompatibilityGroup group, out PreparedStableStockParticleSet.Occurrence occurrence)
        {
            RequireGroup(group); occurrence = null;
            if (group.SourceMaterialHold != null || stock == null || !ReferenceEquals(stock.Bundle, Bundle) || stock.MaterialCount == 0 || group.Indices.Length != 1
                || !clone || !clone.scene.IsValid()) return false;
            var renderer = renderers[group.Indices[0]].Resolve(clone.transform, Fallback, nativeTarget: true);
            return stock.TryCapture(clone, renderer, out occurrence);
        }

        /// <summary>Binds an exact clone or private projection. All substituted slots need actual fallback receipts.</summary>
        public PreparedRootCompatibilityBinding Bind(GameObject clone, PreparedCompatibilityCohort cohort, GameObject sourceProjection = null)
            => BindCore(clone, cohort, sourceProjection, groups.Select(group => cohort).ToArray());

        /// <summary>Binds admitted independently owned groups through the existing composable ordinary/retained owners.</summary>
        public PreparedRootCompatibilityBinding BindComposed(GameObject clone, PreparedCompatibilityCohort preferred, GameObject sourceProjection = null)
            => BindCore(clone, preferred, sourceProjection, groups.Select(group => ChooseComposableCohort(group, preferred)).ToArray());

        private PreparedRootCompatibilityBinding BindCore(GameObject clone, PreparedCompatibilityCohort cohort, GameObject sourceProjection,
            PreparedCompatibilityCohort[] groupCohorts)
        {
            if (!clone || !clone.scene.IsValid()) throw new ArgumentException("Bind an actual owned scene clone.", nameof(clone));
            var projection = sourceProjection ?? PlanningCache;
            if (!projection || !projection.scene.IsValid() || projection.activeInHierarchy)
                throw new ArgumentException("Retain the exact inactive source projection through instance retirement.", nameof(sourceProjection));
            var ordinaryBodies = new bool[renderers.Length];
            var retainedBodies = new bool[renderers.Length];
            foreach (var group in groups)
                foreach (int index in group.Indices)
                {
                    ordinaryBodies[index] = groupCohorts[group.Id] == PreparedCompatibilityCohort.OrdinaryCameraSet;
                    retainedBodies[index] = groupCohorts[group.Id] == PreparedCompatibilityCohort.RetainedStockCameraSet;
                }
            var projected = renderers.Select((recipe, index) => recipe.Resolve(projection.transform, Fallback,
                ordinaryBody: ordinaryBodies[index], retainedBody: retainedBodies[index])).ToArray();
            var omitted = new bool[renderers.Length];
            var bound = renderers.Select((recipe, index) => recipe.Resolve(clone.transform, Fallback, true, out omitted[index],
                ordinaryBodies[index], retainedBodies[index])).ToArray();
            var binding = new PreparedRootCompatibilityBinding(this, clone, cohort, bound, projected, omitted, groupCohorts: groupCohorts);
            if (Bundle.Prepared.StockParticleColorMaterials.Count != 0)
            {
                var stock = Bundle.PrepareStableStockParticleMaterials();
                foreach (var group in groups)
                {
                    if (group.SourceMaterialHold != null || group.Indices.Length != 1
                        || group.Candidates.First(candidate => candidate.Cohort == groupCohorts[group.Id]).Hold == null) continue;
                    // Do not displace a previously published fallback. This exact capture
                    // accepts only the original source material and one independent slot group.
                    if (stock.TryCapture(clone, bound[group.Indices[0]], out var occurrence))
                        binding.UseStableStockParticle(group, occurrence);
                }
            }
            return binding;
        }

        internal bool HasDormantParticleTrail(int index) => renderers[index].DormantTrail;
        internal bool HasTrailOnlySourceRole(int index) => renderers[index].TrailOnly;
        internal bool HasMappedBillboardSourceRole(int index) => renderers[index].MappedBillboard;
        internal bool HasOrdinaryDormantParticleTrail(int index) => renderers[index].OrdinaryDormantTrail;
        internal bool HasRetainedParticleBody(int index) => renderers[index].RetainedBody;
        internal ParticleSystemRenderMode CapturedParticleMode(int index) => renderers[index].ParticleMode;
        internal void ValidateDormantTrailSourceInput(int index, Material material) => renderers[index].ValidateDormantTrailSourceInput(material, Fallback);

        private void RequireGroup(PreparedCompatibilityGroup group)
        { if (group == null || !groups.Contains(group)) throw new ArgumentException("The group belongs to another cached recipe.", nameof(group)); }


        internal static PreparedCompatibilityCandidate PrepareCandidate(LoadedCurrentUrpForwardBundle bundle, GameObject root,
            INativeShaderResources resources, PreparedRendererGroupSelection selection, PreparedCompatibilityCohort cohort,
            PreparedInactiveDescendantPolicy inactive, Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions = null,
            IReadOnlyDictionary<ParticleSystemRenderer, ParticleSystemRenderMode> ordinaryModes = null,
            IReadOnlyCollection<Material> mappedMaterials = null, LoadedUrpMaterialFallbackBundle fallback = null, bool requireMappedCopies = false,
            IReadOnlyDictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> retainedBodies = null,
            PreparedDormantTransformPolicy dormantTransformPolicy = PreparedDormantTransformPolicy.Fixed)
        {
            if (cohort == PreparedCompatibilityCohort.RetainedStockCameraSet)
            {
                var retained = bundle.CreateRetainedStockRootPlan(root, policy: inactive, rendererGroup: selection,
                    mappedMaterials: mappedMaterials, fallback: fallback, requireMappedCopies: requireMappedCopies, drawingParticleBodies: retainedBodies,
                    dormantTransformPolicy: dormantTransformPolicy);
                retained.RequireLightSource(resources);
                return new PreparedCompatibilityCandidate(retained, mappedMaterials != null ? PreparedCompatibilityStrategy.MappedUrp
                    : retained.SuppressionOnly ? PreparedCompatibilityStrategy.SafeOptionalDisable
                    : retained.Materials.Values.Any(use => use.Shader?.PreparedShader.OptionalAudio != null)
                        ? PreparedCompatibilityStrategy.MeaningfulDefault
                    : retained.Materials.Values.Any(use => use.Current != null
                    || use.Shader.PreparedShader.StereoSelection?.StaticDraw != null
                    || use.Shader.PreparedShader.CameraBufferPlans.Any(p => p.SourceBufferName == "UnityLighting")
                    || use.Shader.PreparedShader.NativeScene || use.UsesOpaqueCapture)
                        ? PreparedCompatibilityStrategy.UrpEquivalent : PreparedCompatibilityStrategy.Direct);
            }
            var plan = cohort == PreparedCompatibilityCohort.OrdinaryCameraSet
                ? bundle.CreateOrdinaryCameraSetPlan(root, resources, null, inactive, selection, ordinaryOmissions, ordinaryModes, dormantTransformPolicy)
                : cohort == PreparedCompatibilityCohort.PreparedCameraSet
                    ? bundle.CreatePreparedCameraSetPlan(root, resources, out _, inactive, selection, dormantTransformPolicy)
                    : bundle.CreatePlan(root, resources, policy: inactive,
                        transparencyPolicy: PreparedCurrentTransparencyPolicy.StockPremultipliedStaticAndSkinned, rendererGroup: selection,
                        dormantTransformPolicy: dormantTransformPolicy);
            var contracts = plan.CurrentMaterials.Values.SelectMany(value => value.Contracts).ToArray();
            // Optional/default policies authorize candidates; only the live binding can
            // report that a declared default or certified inactive resource was selected.
            var stage = plan.PairedParticleCapture || plan.NativeOverlays != null
                || contracts.Any(contract => contract.CurrentUrpForward != null || contract.CurrentMonoLineDepth != null
                || contract.UsesStaticSceneCube || contract.UsesStaticMainLightDirection || contract.UsesStaticMainLightColor || contract.UsesStaticSceneSh || contract.UsesDisabledStaticVolume
                || contract.NativeCameraExecutionArtifact is StructuralMaterialCameraArtifact camera && camera.UrpMainLightBinding != null
                || contract.HasLegacyFogEndpoints
                || contract.PreparedNamedCaptureMaterial?.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture
                || contract.PreparedNamedCaptureMaterial?.Prepared.Shader.CurrentProbeClosure != null)
                ? PreparedCompatibilityStrategy.UrpEquivalent : PreparedCompatibilityStrategy.Direct;
            return new PreparedCompatibilityCandidate(plan, stage);
        }

        private sealed class RendererRecipe
        {
            internal readonly Renderer Source;
            private readonly int[] address;
            private readonly int component;
            private readonly Type type;
            private readonly Material[] materials;
            internal bool SplitNativeQueues => Source is MeshRenderer && materials.Length > 1
                && PreparedNativeUrpCameraSlots.UsesBothQueues(materials);
            internal HashSet<int> AnimatedSlots { get; private set; }

            internal void AddAnimatedSlot(int slot)
            {
                if ((uint)slot >= (uint)materials.Length)
                    throw new ArgumentOutOfRangeException(nameof(slot), "An animated material slot is outside the captured array.");
                (AnimatedSlots ??= new HashSet<int>()).Add(slot);
            }
            private readonly Shader dormantTrailShader;
            private readonly Shader ordinaryBodyShader;
            private NativeUrpMappedBillboardBody mappedBillboardSource;
            internal readonly bool TrailOnly;
            private readonly bool activeTrail;
            private NativeUrpMappedBillboardBody.ActiveTrail trailSource;
            internal readonly bool DormantTrail;
            internal readonly bool MappedBillboard;
            internal readonly bool OrdinaryDormantTrail;
            internal readonly bool RetainedBody;
            internal readonly ParticleSystemRenderMode ParticleMode;
            internal RendererRecipe(Transform root, Renderer source)
            {
                Source = source; type = source.GetType(); materials = source.sharedMaterials;
                var particle = source as ParticleSystemRenderer;
                ParticleMode = particle ? particle.renderMode : default;
                DormantTrail = particle && PreviewNativeParticleProfiles.HasDormantBillboardTrail(particle, particle.GetComponent<ParticleSystem>(), materials);
                OrdinaryDormantTrail = particle && PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(particle, particle.GetComponent<ParticleSystem>(), materials);
                var system = particle ? particle.GetComponent<ParticleSystem>() : null;
                MappedBillboard = particle && NativeUrpMappedBillboardBody.HasSourceRole(particle, system, materials);
                TrailOnly = PreparedNonDrawingParticleBody.HasTrailOnlyRole(particle, system, materials);
                activeTrail = TrailOnly || particle && system && ParticleMode == ParticleSystemRenderMode.Billboard
                        && system.trails.enabled && materials.Length == 2 && materials[0] && materials[1];
                RetainedBody = particle && particle.GetType() == typeof(ParticleSystemRenderer) && system && !system.trails.enabled
                    && (ParticleMode == ParticleSystemRenderMode.Billboard || ParticleMode == ParticleSystemRenderMode.Stretch)
                    && (materials.Length == 1 && materials[0] && materials[0].shader || OrdinaryDormantTrail);
                ordinaryBodyShader = OrdinaryDormantTrail ? materials[0].shader : null;
                dormantTrailShader = OrdinaryDormantTrail && materials[1] ? materials[1].shader : null;
                var path = new List<int>();
                for (var node = source.transform; node != root; node = node.parent) path.Add(node.GetSiblingIndex());
                path.Reverse(); address = path.ToArray(); component = Array.IndexOf(source.GetComponents<Renderer>(), source);
            }
            private void ValidateMappedBillboardSource(GameObject sourceRoot, LoadedUrpMaterialFallbackBundle fallback)
            {
                if (!MappedBillboard || !(Source is ParticleSystemRenderer particle) || fallback == null)
                    throw new NotSupportedException("No supported particle body, active billboard pair or trail-only fallback matched the captured slots.");
                if (mappedBillboardSource == null) mappedBillboardSource = fallback.PrepareBillboardBody(sourceRoot, particle);
                else mappedBillboardSource.ValidateLive();
            }
            private void RequireTrail(GameObject root, LoadedUrpMaterialFallbackBundle fallback)
            {
                if (!activeTrail || fallback == null || !Source || ((ParticleSystemRenderer)Source).renderMode != ParticleMode)
                    throw new NotSupportedException("The captured particle renderer has no supported body and trail role.");
                if (trailSource == null)
                    trailSource = new NativeUrpMappedBillboardBody.ActiveTrail(fallback, root, (ParticleSystemRenderer)Source, materials);
                else trailSource.ValidateInputs();
            }

            internal NativeUrpMappedBillboardBody.ActiveTrail BindMappedTrail(GameObject sourceRoot,
                LoadedUrpMaterialFallbackBundle fallback, GameObject root, ParticleSystemRenderer renderer)
            {
                RequireTrail(sourceRoot, fallback);
                if (renderer.renderMode != ParticleMode)
                    throw new NotSupportedException("The mapped trail clone changed its source rendering mode.");
                return new NativeUrpMappedBillboardBody.ActiveTrail(fallback, root, renderer, materials, trailSource);
            }

            internal Material[] FallbackMaterials(GameObject sourceRoot, LoadedUrpMaterialFallbackBundle fallback)
            {
                if (!(Source is ParticleSystemRenderer)) return materials;
                if (activeTrail)
                {
                    RequireTrail(sourceRoot, fallback);
                    return TrailOnly ? new[] { materials[1] } : materials;
                }
                ValidateMappedBillboardSource(sourceRoot, fallback);
                return new[] { materials[0] };
            }
            internal bool HasCompleteFallback(LoadedUrpMaterialFallbackBundle fallback)
                => materials.Length != 0 && materials.All(fallback.HasOriginalRecipe);
            internal NativeUrpMappedBillboardBody BindMappedBillboard(GameObject sourceRoot, LoadedUrpMaterialFallbackBundle fallback,
                GameObject root, ParticleSystemRenderer renderer, NativeUrpMaterialMappingReceipt mapping, bool nativeTarget)
            {
                ValidateMappedBillboardSource(sourceRoot, fallback);
                if (renderer.renderMode != ParticleMode)
                    throw new NotSupportedException("A mapped particle clone changed its captured particle render mode.");
                var clone = fallback.BindBillboardBody(root, renderer, materials, mapping, nativeTarget);
                if (!clone.MatchesGeometry(mappedBillboardSource))
                    throw new NotSupportedException("A mapped particle clone changed its geometry or vertex input layout.");
                return clone;
            }
            internal void ValidateDormantTrailSourceInput(Material material, LoadedUrpMaterialFallbackBundle fallback)
            {
                if (!OrdinaryDormantTrail) throw new InvalidOperationException("The renderer has no captured dormant Billboard trail input.");
                if (!DormantTrail && (!materials[0] || !ordinaryBodyShader || materials[0].shader != ordinaryBodyShader))
                    throw new System.IO.InvalidDataException("The retained ordinary particle source body Material/Shader changed.");
                var source = materials[1];
                if (!ReferenceEquals(source, null) && (!source || !dormantTrailShader || source.shader != dormantTrailShader))
                    throw new System.IO.InvalidDataException("The retained dormant source Material/Shader changed.");
                if (ReferenceEquals(material, source)) return;
                if (material && fallback != null && fallback.TryGetMapping(material, out var mapping) && ReferenceEquals(mapping.Original, source))
                { mapping.ValidateLive(); return; }
                throw new System.IO.InvalidDataException("The retained dormant projection input lacks exact source/fallback provenance.");
            }
            internal Renderer Resolve(Transform root, LoadedUrpMaterialFallbackBundle fallback, bool nativeTarget = false,
                bool ordinaryBody = false, bool retainedBody = false)
                => Resolve(root, fallback, nativeTarget, out _, ordinaryBody, retainedBody);
            internal Renderer Resolve(Transform root, LoadedUrpMaterialFallbackBundle fallback, bool nativeTarget, out bool omittedDormantTrail,
                bool ordinaryBody = false, bool retainedBody = false)
            {
                omittedDormantTrail = false;
                foreach (int index in address)
                { if (index >= root.childCount) throw new System.IO.InvalidDataException("A compatibility clone lost a structural owner."); root = root.GetChild(index); }
                var values = root.GetComponents<Renderer>();
                if (component >= values.Length || values[component].GetType() != type)
                    throw new System.IO.InvalidDataException("A compatibility clone changed an exact renderer type/index.");
                var renderer = values[component]; var actual = renderer.sharedMaterials;
                bool retainedStretch = retainedBody && RetainedBody && ParticleMode == ParticleSystemRenderMode.Stretch;
                if (retainedBody && RetainedBody)
                {
                    var system = renderer.GetComponent<ParticleSystem>();
                    if (!system || ((ParticleSystemRenderer)renderer).renderMode != ParticleMode || system.trails.enabled)
                        throw new System.IO.InvalidDataException("A compatibility clone changed its captured retained particle body mode or disabled trails.");
                }
                bool dormant = DormantTrail || (ordinaryBody || retainedStretch) && OrdinaryDormantTrail && actual.Length != materials.Length;
                if (dormant && (((ParticleSystemRenderer)renderer).renderMode != ParticleMode
                    || !(ordinaryBody || retainedStretch
                        ? PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail((ParticleSystemRenderer)renderer, renderer.GetComponent<ParticleSystem>(), materials)
                        : PreviewNativeParticleProfiles.HasDormantBillboardTrail((ParticleSystemRenderer)renderer, renderer.GetComponent<ParticleSystem>(), materials))
                    || !ReferenceEquals(materials[1], null) && materials[1].shader != dormantTrailShader))
                    throw new System.IO.InvalidDataException(DormantTrail
                        ? "A compatibility clone changed its preserved disabled Billboard trail role."
                        : "A compatibility clone changed its preserved disabled particle trail role.");
                bool omittedDormantTrailSlot = nativeTarget && materials.Length == 2 && actual.Length == 1
                    && renderer is ParticleSystemRenderer nativeTrailParticle
                    && nativeTrailParticle.renderMode == ParticleMode
                    && PreviewNativeParticleProfiles.CanOmitDormantTrailSlot(nativeTrailParticle, materials);
                if (actual.Length != materials.Length && !(nativeTarget && dormant && actual.Length == 1)
                    && !IsNativeEmptyBillboardTrailOmission(renderer, actual, nativeTarget)
                    && !omittedDormantTrailSlot)
                {
                    var context = renderer is ParticleSystemRenderer ps
                        ? $" mode={ParticleMode}/{ps.renderMode} trails={Source.GetComponent<ParticleSystem>()?.trails.enabled}/{ps.GetComponent<ParticleSystem>()?.trails.enabled}"
                        : string.Empty;
                    throw new System.IO.InvalidDataException($"A compatibility clone changed its complete Material array on {renderer.name} ({type.Name}): {materials.Length} to {actual.Length}, native={nativeTarget}{context}.");
                }
                for (int slot = 0; slot < actual.Length; slot++)
                    if (!ReferenceEquals(actual[slot], materials[slot]) && (ordinaryBody && OrdinaryDormantTrail && !DormantTrail && actual.Length != materials.Length
                        || fallback == null || !fallback.TryGetMapping(actual[slot], out var mapped) || !ReferenceEquals(mapped.Original, materials[slot])))
                        throw new System.IO.InvalidDataException("A compatibility clone lacks exact original/mapped slot provenance.");
                if ((dormant || retainedStretch && OrdinaryDormantTrail) && actual.Length == 2) ValidateDormantTrailSourceInput(actual[1], fallback);
                omittedDormantTrail = nativeTarget && dormant && materials.Length == 2 && actual.Length == 1;
                return renderer;
            }

            private bool IsNativeEmptyBillboardTrailOmission(Renderer renderer, Material[] actual, bool nativeTarget)
            {
                // Unity can omit the empty trailing slot when instantiating a billboard with trails disabled.
                // Both body arrays still have no material. This does not admit the group to draw.
                if (!nativeTarget || ParticleMode != ParticleSystemRenderMode.Billboard || materials.Length != 2
                    || actual.Length != 1 || !ReferenceEquals(materials[0], null) || !ReferenceEquals(materials[1], null)
                    || !ReferenceEquals(actual[0], null) || !(renderer is ParticleSystemRenderer particle)
                    || particle.renderMode != ParticleMode) return false;
                var sourceSystem = Source.GetComponent<ParticleSystem>();
                var cloneSystem = renderer.GetComponent<ParticleSystem>();
                return sourceSystem && cloneSystem && !sourceSystem.trails.enabled && !cloneSystem.trails.enabled;
            }
        }
    }

    internal sealed class PreparedCompatibilityCandidate
    {
        internal readonly PreparedForwardRootPlan Forward;
        internal readonly RetainedStockRootPlan Retained;
        internal readonly bool UsesOpaqueCapture;
        internal bool SuppressionOnly => Retained != null ? Retained.SuppressionOnly
            : Forward.Scope.IsRendererGroup && Forward.DormantStaticDescendants.Count != 0
                && Forward.DormantStaticDescendants.Count == Forward.Scope.Renderers.Length;
        internal readonly PreparedCompatibilityStrategy Strategy;
        internal readonly IReadOnlyList<PreparedCompatibilityStrategy> Inputs;
        internal readonly IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses;
        internal PreparedCompatibilityCandidate(PreparedForwardRootPlan forward, PreparedCompatibilityStrategy strategy)
        { Forward = forward; var contracts = forward.CurrentMaterials.Values.SelectMany(value => value.Contracts).ToArray();
            UsesOpaqueCapture = contracts.Any(contract =>
                contract.PreparedNamedCaptureMaterial?.Prepared.Shader.SceneColorSource == PreviewSceneColorSource.UrpOpaqueTexture);
            OmittedPasses = forward.OrdinaryCameraPassOmissions.Count == 0 ? Omissions(contracts) : forward.OrdinaryCameraPassOmissions;
            bool optionalDegradation = SuppressionOnly || forward.UsesOptionalOrdinaryAudio || forward.PreparedMonoViewHold != null || OmittedPasses.Count != 0
                || SuppressesForceOffShadowOutput(contracts);
            Strategy = (optionalDegradation || AdaptsTargetBloomAlpha(contracts))
                && strategy < PreparedCompatibilityStrategy.SafeOptionalDisable
                ? PreparedCompatibilityStrategy.SafeOptionalDisable : strategy;
            Inputs = InputChoices(contracts, strategy, optionalDegradation); }
        internal PreparedCompatibilityCandidate(RetainedStockRootPlan retained, PreparedCompatibilityStrategy strategy)
        { Retained = retained; var contracts = retained.Materials.Values.SelectMany(use =>
            use.CaptureSelection?.Contracts ?? (use.NativeContract == null ? Array.Empty<PreviewMonoShaderContract>() : new[] { use.NativeContract })).ToArray();
            UsesOpaqueCapture = retained.Materials.Values.Any(use => use.UsesOpaqueCapture);
            OmittedPasses = Omissions(contracts);
            Strategy = (OmittedPasses.Count != 0 && strategy < PreparedCompatibilityStrategy.SafeOptionalDisable
                || SuppressesForceOffShadowOutput(contracts) && strategy < PreparedCompatibilityStrategy.SafeOptionalDisable)
                ? PreparedCompatibilityStrategy.SafeOptionalDisable : strategy;
            Inputs = InputChoices(contracts, strategy); }
        private static IReadOnlyList<CameraAuxiliaryPassOmission> Omissions(IEnumerable<PreviewMonoShaderContract> contracts)
            => Array.AsReadOnly(contracts.SelectMany(contract => contract.NativeAuthoredCamera?.OmittedPasses ?? Array.Empty<CameraAuxiliaryPassOmission>()).Distinct().ToArray());
        private static bool OmitsAuxiliaryPasses(IEnumerable<PreviewMonoShaderContract> contracts)
            => contracts.Any(contract => contract.NativeAuthoredCamera?.OmittedPasses.Count > 0);
        private static bool AdaptsTargetBloomAlpha(IEnumerable<PreviewMonoShaderContract> contracts)
            => contracts.Any(contract => contract.NativeAuthoredCamera?.AdaptsTargetBloomAlpha == true);
        private static bool SuppressesForceOffShadowOutput(IEnumerable<PreviewMonoShaderContract> contracts)
            => contracts.Any(contract => contract.NativeAuthoredCamera?.SuppressesForceOffShadowlessExecution == true);
        private static IReadOnlyList<PreparedCompatibilityStrategy> InputChoices(IEnumerable<PreviewMonoShaderContract> values, PreparedCompatibilityStrategy strategy,
            bool disablesExtraViews = false)
        {
            var contracts = values.ToArray(); var result = new List<PreparedCompatibilityStrategy> { strategy };
            if (disablesExtraViews || OmitsAuxiliaryPasses(contracts) || AdaptsTargetBloomAlpha(contracts)
                || SuppressesForceOffShadowOutput(contracts))
                result.Add(PreparedCompatibilityStrategy.SafeOptionalDisable);
            if (contracts.Any(contract => contract.RequiresNativeTextureTexelSizeDefaultOwners)) result.Add(PreparedCompatibilityStrategy.MeaningfulDefault);
            if (contracts.Any(contract => contract.OptionalAudioPolicy == OptionalAudioTexturePolicy.InactiveAudioLinkFallback
                && contract.NamedGlobalTextureProperty?.IsOptionalAudio == true)) result.Add(PreparedCompatibilityStrategy.SafeOptionalDisable);
            return Array.AsReadOnly(result.Distinct().OrderBy(value => value).ToArray());
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        private readonly Dictionary<GameObject, PreparedRootCompatibilityPlan> rootCompatibilityRecipes = new Dictionary<GameObject, PreparedRootCompatibilityPlan>();
        // A mixed renderer may keep a scene pass in its original slot. A trail
        // descriptor cannot borrow that static mesh's geometry or scene inputs.
        internal bool CanPrepareStockSlot(Material material)
            => material && material.shader && !IsHeldSourceMaterial(material)
                && ShaderReports.TryGetValue(material.shader, out var source)
                && Prepared.RetainedStockCameraShaders.ContainsKey(source);

        /// <summary>Checks prepared descriptor input evidence only; actual producer geometry and views remain unfulfilled.</summary>
        public bool CanPrepareDescriptor(Material material, INativeShaderResources resources, out string reason)
        {
            CheckOwnerThread();
            if (IsHeldSourceMaterial(material)) { reason = PreparedRootCompatibilityPlan.HeldShaderReason; return false; }
            if (!material || !material.shader || !ShaderReports.TryGetValue(material.shader, out var report))
            { reason = "A descriptor lacks its exact original Shader report."; return false; }
            if (SupportContract.ValidateReports(new[] { report }, out reason, resources)) return true;
            if (materialOwners.ContainsKey(material) || retainedOwners.ContainsKey(material) || nativeAuthoredOwners.ContainsKey(material)
                || namedCaptureOwners.ContainsKey(material) || Prepared.RetainedStockCameraShaders.TryGetValue(report, out var projection) && !projection.NativeScene)
            { reason = null; return true; }
            return false;
        }
        /// <summary>Checks descriptor input evidence for the body's actual composable cohort, without granting producer geometry.</summary>
        public bool CanPrepareDescriptor(Material material, INativeShaderResources resources, PreparedCompatibilityCohort cohort, out string reason)
        {
            if (!CanPrepareDescriptor(material, resources, out reason))
            {
                if (cohort != PreparedCompatibilityCohort.OrdinaryCameraSet || !material || !material.shader
                    || IsHeldSourceMaterial(material) || !ShaderReports.TryGetValue(material.shader, out var source)
                    || !Prepared.OrdinaryCameraShaders.TryGetValue(source, out var ordinary) || ordinary.PassCount != 2) return false;
            }
            var report = ShaderReports[material.shader];
            if (cohort == PreparedCompatibilityCohort.ExclusiveCamera) return true;
            if (cohort == PreparedCompatibilityCohort.RetainedStockCameraSet)
            {
                if (Prepared.RetainedStockCameraShaders.TryGetValue(report, out var projection) && !projection.NativeScene) return true;
                reason = "The descriptor has no prepared retained-stock role for the selected cohort."; return false;
            }
            if (cohort == PreparedCompatibilityCohort.PreparedCameraSet)
            {
                if (Prepared.MonoCameraCompanions.ContainsKey(report) && (materialOwners.ContainsKey(material) || nativeAuthoredOwners.ContainsKey(material))) return true;
                reason = "The descriptor has no complete prepared head/mono role for the selected cohort."; return false;
            }
            try { RequirePreparedOrdinaryCameraSetReport(report); }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            if (!SupportContract.ValidateReports(new[] { report }, out reason, resources,
                ordinaryCameraShaders: Prepared.OrdinaryCameraShaders)) return false;
            if (report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0 || TryGetOrdinaryCameraShader(material.shader, out _)) return true;
            reason = "The descriptor has no exact ordinary private projection for the selected cohort."; return false;
        }
        /// <summary>Checks an exact descriptor source role for the prepared camera cohort; actual producer and camera admission remain pending.</summary>
        public bool CanPrepareDescriptorSourceRole(Material material, INativeShaderResources resources, PreparedCompatibilityCohort cohort, out string reason)
        {
            if (cohort != PreparedCompatibilityCohort.PreparedCameraSet)
                throw new ArgumentOutOfRangeException(nameof(cohort), "Exact descriptor source-role proof is defined for the prepared camera cohort only.");
            if (!CanPrepareDescriptor(material, resources, out reason)) return false;
            var report = ShaderReports[material.shader];
            // CreatePlan uses the ordinary service-free path before considering private owners.
            if (report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0
                && SupportContract.ValidateReports(new[] { report }, out _, resources)) { reason = null; return true; }
            try
            {
                PreviewMaterialPassSet selection;
                if (nativeAuthoredOwners.TryGetValue(material, out var native)) selection = native.Resolve(material, null);
                else if (materialOwners.TryGetValue(material, out var current) && ReferenceEquals(current.Report, report))
                    selection = Prepared.Source.Graph != null
                        ? current.Artifact.ReadMaterialFamily().ResolvePreparedGraph(material, Prepared.Source, current.SourceOwner, Get, false)
                        : current.Artifact.ReadMaterialFamily().Resolve(material, current.MaterialPathId, id => Get(current.MaterialMemberId, id));
                else { reason = "The descriptor has no exact prepared native or current-forward source role."; return false; }
                if (!TryGetMonoCameraCompanion(material, out var companion, out reason)) return false;
                PreviewMonoShaderContract.RequirePreparedMonoCameraRoles(companion.AcceptHeadRole(selection));
                reason = null; return true;
            }
            catch (NotSupportedException failure) { reason = failure.Message; return false; }
            catch (System.IO.InvalidDataException failure) { reason = failure.Message; return false; }
        }
        internal int[][] PrepareCompatibilityCapturePartitions(GameObject root, Renderer[] renderers, INativeShaderResources resources,
            out bool hasControlledCapture)
        {
            var dependent = new HashSet<int>();
            var controlledCaptures = new HashSet<int>();
            for (int index = 0; index < renderers.Length; index++)
            {
                var slots = renderers[index].sharedMaterials; var particle = renderers[index] as ParticleSystemRenderer;
                bool dormantTrail = particle && PreviewNativeParticleProfiles.HasDormantBillboardTrail(particle, particle.GetComponent<ParticleSystem>(), slots);
                foreach (var material in slots.Take(dormantTrail ? 1 : slots.Length))
                    if (material && namedCaptureOwners.TryGetValue(material, out var owner)
                        && owner.Prepared.Shader.SceneColorSource != PreviewSceneColorSource.UrpOpaqueTexture)
                        controlledCaptures.Add(index);
            }
            // Native URP opaque-image captures have an independent typed image owner;
            // the older controlled reflection-prefix ordering contract does not apply.
            hasControlledCapture = controlledCaptures.Count != 0;
            if (!hasControlledCapture) return Enumerable.Range(0, renderers.Length).Select(index => new[] { index }).ToArray();
            var inventory = new PreparedRootRendererInventory(root, this,
                failure => { throw new System.IO.InvalidDataException("The capture dependency inventory changed.", failure); });
            var selections = inventory.PreparePartition(renderers.Select(renderer => new[] { renderer }).ToArray());
            foreach (int index in controlledCaptures) dependent.Add(index);
            for (int index = 0; index < renderers.Length; index++)
            {
                if (dependent.Contains(index)) continue;
                try
                {
                    var plan = CreatePlan(root, resources, rendererGroup: selections[index]);
                    if (plan.CurrentMaterials.Any(pair => pair.Key.renderQueue >= UnityEngine.Rendering.RenderQueueRange.opaque.lowerBound
                        && pair.Key.renderQueue <= UnityEngine.Rendering.RenderQueueRange.opaque.upperBound
                        && pair.Value.Contracts.Any(contract => contract.CurrentUrpForward?.UsesUnshadowedCurrentInputs == true && contract.Capture == null)))
                        dependent.Add(index);
                }
                catch (NotSupportedException) { }
            }
            return Enumerable.Range(0, renderers.Length).Where(index => !dependent.Contains(index)).Select(index => new[] { index })
                .Concat(new[] { dependent.OrderBy(index => index).ToArray() }).OrderBy(indices => indices[0]).ToArray();
        }
        /// <summary>Prepares one immutable whole-source recipe from completed owner receipts and policies.</summary>
        public PreparedRootCompatibilityPlan PrepareRootCompatibility(GameObject source,
            INativeShaderResources resources = null, LoadedUrpMaterialFallbackBundle fallback = null, GameObject ownedInactivePlanningCache = null)
            => PrepareRootCompatibility(source, resources, fallback, ownedInactivePlanningCache, PreparedDormantTransformPolicy.Fixed);

        /// <summary>Prepares an immutable source recipe with explicit motion permission for certified non-drawing static descendants.</summary>
        /// <remarks>Motion supplies no deferred draw or Shader inputs. Parent, activity and structural ownership remain exact.</remarks>
        public PreparedRootCompatibilityPlan PrepareRootCompatibility(GameObject source, INativeShaderResources resources,
            LoadedUrpMaterialFallbackBundle fallback, GameObject ownedInactivePlanningCache, PreparedDormantTransformPolicy dormantTransformPolicy)
            => PrepareRootCompatibility(source, resources, fallback, ownedInactivePlanningCache, dormantTransformPolicy, null);

        /// <summary>Prepares live material roles for static meshes beneath caller-declared activation targets.</summary>
        /// <remarks>Supply exact descendant Transforms on the inactive planning copy. A target can wake or sleep
        /// without changing its parent. Unsupported complete groups remain held. No animation is executed here.</remarks>
        public PreparedRootCompatibilityPlan PrepareRootCompatibility(GameObject source, INativeShaderResources resources,
            LoadedUrpMaterialFallbackBundle fallback, GameObject ownedInactivePlanningCache, PreparedDormantTransformPolicy dormantTransformPolicy,
            IReadOnlyList<Transform> activationTargets)
            => PrepareRootCompatibility(source, resources, fallback, ownedInactivePlanningCache, dormantTransformPolicy,
                activationTargets, null);

        /// <summary>Isolates groups whose native animation can replace a renderer's Material reference.</summary>
        /// <remarks>Supply exact renderer and zero-based slot pairs on the inactive planning hierarchy. This applies to slot replacement,
        /// not animation of individual shader properties. Independent groups retain their original owners.</remarks>
        public PreparedRootCompatibilityPlan PrepareRootCompatibility(GameObject source, INativeShaderResources resources,
            LoadedUrpMaterialFallbackBundle fallback, GameObject ownedInactivePlanningCache, PreparedDormantTransformPolicy dormantTransformPolicy,
            IReadOnlyList<Transform> activationTargets, IReadOnlyList<(MeshRenderer Renderer, int Slot)> animatedMaterialTargets)
        {
            CheckOwnerThread();
            if (dormantTransformPolicy != PreparedDormantTransformPolicy.Fixed && dormantTransformPolicy != PreparedDormantTransformPolicy.AllowLocalMotion)
                throw new ArgumentOutOfRangeException(nameof(dormantTransformPolicy));
            var planning = ownedInactivePlanningCache ?? source;
            HashSet<Transform> targets = null;
            if (activationTargets != null && activationTargets.Count != 0)
            {
                targets = new HashSet<Transform>();
                for (int i = 0; i < activationTargets.Count; i++)
                {
                    var target = activationTargets[i];
                    if (!planning || !target || target == planning.transform || !target.IsChildOf(planning.transform))
                        throw new ArgumentException("Activation targets must belong to the planning root's descendants.", nameof(activationTargets));
                    targets.Add(target);
                }
            }
            HashSet<(MeshRenderer Renderer, int Slot)> replacements = null;
            if (animatedMaterialTargets != null && animatedMaterialTargets.Count != 0)
            {
                replacements = new HashSet<(MeshRenderer, int)>();
                for (int i = 0; i < animatedMaterialTargets.Count; i++)
                {
                    var renderer = animatedMaterialTargets[i].Renderer;
                    if (!planning || !renderer || !renderer.transform.IsChildOf(planning.transform))
                        throw new ArgumentException("Animated material targets must belong to the planning hierarchy.", nameof(animatedMaterialTargets));
                    replacements.Add(animatedMaterialTargets[i]);
                }
            }
            if (rootCompatibilityRecipes.TryGetValue(source, out var previous))
            {
                if (!ReferenceEquals(previous.Resources, resources) || !ReferenceEquals(previous.Fallback, fallback)
                    || previous.DormantTransformPolicy != dormantTransformPolicy)
                    throw new InvalidOperationException("A cached source recipe cannot change its provider, fallback or dormant-transform policy.");
                if (targets == null ? previous.ActivationTargets != null
                    : previous.ActivationTargets == null || !previous.ActivationTargets.SetEquals(targets))
                    throw new InvalidOperationException("A cached source recipe cannot change its activation targets.");
                if (replacements == null ? previous.AnimatedMaterialTargets != null
                    : previous.AnimatedMaterialTargets == null || !previous.AnimatedMaterialTargets.SetEquals(replacements))
                    throw new InvalidOperationException("A cached source recipe cannot change its animated material targets.");
                return previous;
            }
            if (fallback != null && !ReferenceEquals(fallback.Source, this))
                throw new ArgumentException("Fallback and source plans require the same exact native owner.", nameof(fallback));
            var plan = new PreparedRootCompatibilityPlan(this, source, planning, resources, fallback, dormantTransformPolicy, targets, replacements);
            rootCompatibilityRecipes.Add(source, plan); return plan;
        }
    }
}
