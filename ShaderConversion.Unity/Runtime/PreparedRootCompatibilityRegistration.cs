using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Outcome of a prepared renderer group's selected publication strategy.</summary>
    public enum PreparedCompatibilityOutcome
    {
        /// <summary>The group qualifies for a working publication. Readiness is tracked separately.</summary>
        Working,
        /// <summary>The group can publish with an explicitly degraded strategy or input.</summary>
        Degraded,
        /// <summary>The current contract prevents the group from publishing.</summary>
        Blocked
    }

    /// <summary>Current publication state, separately from source strategy and actual readiness.</summary>
    public sealed class PreparedCompatibilityGroupStatus
    {
        /// <summary>Identifier of this group within the prepared recipe.</summary>
        public int GroupId { get; internal set; }
        /// <summary>Camera ownership cohort selected for this group.</summary>
        public PreparedCompatibilityCohort Cohort { get; internal set; }
        /// <summary>Strategy used by the current publication.</summary>
        public PreparedCompatibilityStrategy Strategy { get; internal set; }
        /// <summary>Strategy selected during source preparation, before live input checks.</summary>
        public PreparedCompatibilityStrategy SourceStrategy { get; internal set; }
        /// <summary>Current publication outcome, independent of frame readiness.</summary>
        public PreparedCompatibilityOutcome Outcome { get; internal set; }
        /// <summary>Explanation of a hold or degradation when one is recorded.</summary>
        public string Reason { get; internal set; }
        /// <summary>Whether this group's current publication has reached its readiness checks.</summary>
        public bool Ready { get; internal set; }
        /// <summary>Whether an unblocked group is still waiting for readiness.</summary>
        public bool Pending => Outcome != PreparedCompatibilityOutcome.Blocked && !Ready;
        /// <summary>Dependency identified by the selected strategy, when recorded.</summary>
        public string Dependency { get; internal set; }
    }

    /// <summary>Fresh ownership and plans for one exact scene clone; no scene destruction authority is transferred.</summary>
    public sealed class PreparedRootCompatibilityBinding
    {
        internal readonly PreparedRootCompatibilityPlan Recipe;
        internal readonly Renderer[] Renderers;
        internal readonly PreparedRootRendererInventory Inventory;
        internal readonly Group[] Groups;
        private readonly Dictionary<Material, PreviewMaterialColorCopy> callerCopies = new Dictionary<Material, PreviewMaterialColorCopy>();
        private readonly Material[][] initial;
        private enum MappedSlots : byte { All, BodyOnly, TrailOnly }
        private readonly MappedSlots[] mappedSlotsByRenderer;
        private readonly bool[] ordinaryDormantRoles;
        private readonly bool[] retainedBodyRoles;
        private readonly Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> retainedBodies
            = new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody>();
        private readonly PreparedCompatibilityCohort[] groupCohorts;
        private readonly PreparedCompatibilityCohort[] rendererCohorts;
        private readonly Dictionary<ParticleSystemRenderer, ParticleSystemRenderMode> ordinaryModes;
        internal readonly NativeUrpMappedBillboardBody[] BillboardBodies;
        internal NativeUrpMappedBillboardBody.ActiveTrail[] MappedTrails { get; private set; }
        private Material[][] admitted;
        private readonly ParticleSystem[] bodySystems;
        private readonly Material[] dormantTrailInputs;
        private readonly Shader[] dormantTrailShaders;
        internal readonly Renderer[] SourceProjection;
        internal readonly Material[][] SourceProjectionSlots;
        private readonly bool[] omittedDormantTrails;
        private readonly Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions;
        internal string FatalError;
        private bool prepared, registered;
        private Func<Renderer, IReadOnlyList<string>> textureAnimation;

        /// <summary>Before registration, identify all Animator-owned texture transforms
        /// on each inactive projection renderer, or return null. Return only verified
        /// texture scale/offset names ending in _ST. The caller must own the
        /// complete override lifetime, with no per-slot writer, including explicit empty blocks.
        /// The callback is consulted only during preparation and rebind.</summary>
        public void UseOwnedTextureAnimations(Func<Renderer, IReadOnlyList<string>> propertyForProjection)
        {
            if (prepared || registered || textureAnimation != null)
                throw new InvalidOperationException("Declare animated texture inputs once before preparation.");
            textureAnimation = propertyForProjection ?? throw new ArgumentNullException(nameof(propertyForProjection));
        }
        /// <summary>Borrowed clone whose exact renderer and material identities this binding tracks.</summary>
        public GameObject Root { get; }
        /// <summary>Camera cohort requested when the clone was bound.</summary>
        public PreparedCompatibilityCohort Cohort { get; }
        /// <summary>Effective camera cohort after preparation, taking every admitted group's owner into account.</summary>
        public PreparedCompatibilityCohort RegistrationCohort
        {
            get
            {
                Prepare();
                if (Cohort == PreparedCompatibilityCohort.ExclusiveCamera || Cohort == PreparedCompatibilityCohort.PreparedCameraSet) return Cohort;
                var owners = Groups.Where(group => group.Candidate != null).Select(group => group.Cohort).Distinct().ToArray();
                return owners.Length == 0 ? Cohort : owners.Length == 1 ? owners[0] : PreparedCompatibilityCohort.OrdinaryCameraSet;
            }
        }
        /// <summary>Whether any prepared group requires a retained stock owner.</summary>
        public bool HasRetainedGroups { get { Prepare(); return Groups.Any(group => group.Candidate?.Retained != null); } }
        /// <summary>Identifier of the recipe from which this clone binding was made.</summary>
        public int RecipeId => Recipe.RecipeId;
        /// <summary>Whether the prepared groups include mapped native material publications.</summary>
        public bool HasMappedGroups { get { Prepare(); return Groups.Any(group => group.Mappings != null); } }
        /// <summary>Whether this binding publishes a native texture-only Sprite slot that requires its pre-cull owner guard.</summary>
        public bool HasNativeSpriteGroups { get { Prepare(); foreach (var group in Groups) if (group.NativeTextureSprite != null) return true; return false; } }
        /// <summary>Number of admitted slots using mapped native material copies.</summary>
        public int MappedMaterialCount { get { Prepare(); return Groups.Where(group => group.Mappings != null).Sum(group => group.Recipe.Indices.Sum(index => admitted[index].Count(material => group.Mappings.Any(mapping => ReferenceEquals(mapping.Copy, material))))); } }
        /// <summary>Mapped native Billboard bodies selected for this clone.</summary>
        public IReadOnlyList<NativeUrpMappedBillboardBody> MappedBillboardBodies { get { Prepare(); return Array.AsReadOnly(BillboardBodies.Where(body => body != null).ToArray()); } }
        /// <summary>Exclude dormant trails and Animator-owned material references from color copying and recoloring.</summary>
        public bool IsActiveMaterialSlot(Renderer renderer, int slot)
        {
            int index = Array.IndexOf(Renderers, renderer);
            return index < 0 || !Recipe.IsAnimatedSlot(index, slot)
                && (slot != 1 || mappedSlotsByRenderer[index] != MappedSlots.BodyOnly && !IsRetainedStretchBody(index))
                && (slot != 0 || mappedSlotsByRenderer[index] != MappedSlots.TrailOnly);
        }
        /// <summary>Whether any prepared group is held by an unsupported or unavailable contract.</summary>
        public bool HasBlockedGroups { get { Prepare(); return Groups.Any(group => group.Status.Outcome == PreparedCompatibilityOutcome.Blocked); } }
        /// <summary>Whether the binding contains no renderer groups.</summary>
        public bool IsEmpty => Groups.Length == 0;
        /// <summary>Prepares and validates this exact clone before registration.</summary>
        public void PrepareForRegistration() => Prepare();
        /// <summary>Checks whether the exact renderer belongs to a prepared mapped material group.</summary>
        public bool OwnsMappedRenderer(Renderer renderer) { Prepare(); return Groups.Any(group => group.Mappings != null && group.Renderers.Contains(renderer)); }
        /// <summary>Creates a fresh binding for the same clone after validating its renderer membership and full material arrays.</summary>
        /// <remarks>A known retired mapped slot can be restored from its original. Register the returned binding with its selected camera owner before resuming rendering.</remarks>
        public PreparedRootCompatibilityBinding Rebind()
        {
            Inventory.ValidateMembership();
            foreach (var copy in callerCopies.Values) copy.Validate();
            var omitted = (bool[])omittedDormantTrails.Clone();
            for (int index = 0; index < Renderers.Length; index++)
            {
                var renderer = Renderers[index];
                var current = renderer.sharedMaterials;
                var expected = admitted[index];
                if (!MatchesMaterialSlotShape(index, current.Length, expected.Length)
                    && !MatchesRebindDormantTrail(index, current, expected))
                    throw new NotSupportedException($"A compatibility rebind lost its complete source array on {renderer.GetType().Name} '{renderer.name}'"
                        + $" (expected {expected.Length}, found {current.Length}, projected {SourceProjectionSlots[index].Length},"
                        + $" dormant trail {HasBindingDormantTrail(index)}, omitted at binding {omittedDormantTrails[index]},"
                        + $" root active {Root.activeInHierarchy}).");
                bool changed = false;
                for (int slot = 0; slot < Math.Min(current.Length, expected.Length); slot++)
                {
                    // The Animator may select a different borrowed material after preview.
                    // Its group stays suppressed. Keep exact array shape and every other slot.
                    if (ReferenceEquals(current[slot], expected[slot]) || Recipe.IsAnimatedSlot(index, slot)) continue;
                    if (Recipe.Fallback == null || !Recipe.Fallback.TryGetMapping(expected[slot], out var mapping)
                        || !ReferenceEquals(current[slot], mapping.Original))
                        throw new NotSupportedException("A compatibility rebind lost its exact retired source slot.");
                    mapping.ValidateLive(); current[slot] = expected[slot]; changed = true;
                }
                if (changed) renderer.sharedMaterials = current;
                omitted[index] |= HasBindingDormantTrail(index) && expected.Length == 2 && current.Length == 1;
            }
            var next = new PreparedRootCompatibilityBinding(Recipe, Root, Cohort, Renderers, SourceProjection, omitted, ordinaryOmissions, groupCohorts);
            foreach (var group in Groups)
                if (group.StableParticle != null && group.StableParticle.Owner.TryCapture(Root, group.Renderers[0], out var stable))
                    next.UseStableStockParticle(group.Recipe, stable);
            next.textureAnimation = textureAnimation;
            next.Prepare(); return next;
        }

        private bool MatchesRebindDormantTrail(int index, Material[] current, Material[] expected)
        {
            var projected = SourceProjectionSlots[index];
            if (projected.Length != 2 || !(Renderers[index] is ParticleSystemRenderer particle) || !particle
                || particle.renderMode != Recipe.CapturedParticleMode(index)) return false;
            bool omitted = current.Length == 1 && expected.Length == 2;
            if (!omitted && !(current.Length == 2 && expected.Length == 1)) return false;
            var system = particle.GetComponent<ParticleSystem>();
            // A simulation-only renderer can also shed a trailing null. This grants
            // no drawing role and the body must still pass the exact slot check.
            if (particle.renderMode == ParticleSystemRenderMode.None)
                return omitted && system && !system.trails.enabled
                    && ReferenceEquals(projected[1], null) && ReferenceEquals(expected[1], null);
            if (!Recipe.HasOrdinaryDormantParticleTrail(index)
                || !PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(particle, system, projected)) return false;
            var trail = omitted ? expected[1] : current[1];
            // The consumer can recolor both slots before registration. Only a
            // previously validated copy of this exact inactive input may disappear.
            if (!ReferenceEquals(trail, projected[1])
                && !(omitted && trail && callerCopies.TryGetValue(trail, out var copy)
                    && ReferenceEquals(copy.Original, projected[1]))) return false;
            // Unity may omit the disabled trail input after draining a camera. Confirm
            // its saved identity here; admission still qualifies the active group separately.
            Recipe.ValidateDormantTrailSourceInput(index, projected[1]);
            return true;
        }
        /// <summary>Retains mapped publication across an owned camera/hierarchy rebind; release after replacement admission or renderer destruction.</summary>
        public IDisposable RetainMappedPublication()
        {
            Prepare(); var uses = new List<IDisposable>();
            try
            {
                foreach (var mapping in Groups.Where(group => group.Mappings != null).SelectMany(group => group.Mappings).Distinct())
                    uses.Add(mapping.RetainInstalledLifetime());
                return new MappedPublicationLease(uses);
            }
            catch { foreach (var use in uses) use.Dispose(); throw; }
        }

        /// <summary>Owns the exact suppressed mapped slots while this clone awaits its camera registration.</summary>
        /// <remarks>Acquire after preparing the bound clone and before waiting for a camera. Keep the renderers suppressed
        /// and retain this handle through successful registration or until their mapped slots are removed or destroyed.</remarks>
        public IDisposable RetainPendingMappedPublication()
        {
            Prepare();
            if (registered) throw new InvalidOperationException("An already registered binding cannot stage another mapped publication.");
            Inventory.ValidateMembership();
            return PreparedRootCompatibilityRegistration.RetainPendingMappedPublication(this);
        }
        private sealed class MappedPublicationLease : IDisposable
        {
            private readonly List<IDisposable> uses;
            internal MappedPublicationLease(List<IDisposable> uses) { this.uses = uses; }
            public void Dispose() { foreach (var use in uses) use.Dispose(); uses.Clear(); }
        }
        /// <summary>Whether any group has an original Shader candidate that requires camera services.</summary>
        public bool HasOriginalGroups { get { Prepare(); return Groups.Any(group => group.Candidate != null); } }
        /// <summary>Whether preparation left at least one group eligible to publish.</summary>
        public bool HasUsableGroups { get { Prepare(); return Groups.Any(group => group.Status.Outcome != PreparedCompatibilityOutcome.Blocked); } }
        /// <summary>Returns the current status objects for each group. Their readiness can change during registration.</summary>
        public IReadOnlyList<PreparedCompatibilityGroupStatus> GroupStates => Array.AsReadOnly(Groups.Select(group => group.Status).ToArray());
        /// <summary>Returns the exact renderers whose prepared groups require original Shader services.</summary>
        public Renderer[] OriginalRenderers { get { Prepare(); return Groups.Where(group => group.Candidate != null).SelectMany(group => group.Renderers).ToArray(); } }

        internal PreparedRootCompatibilityBinding(PreparedRootCompatibilityPlan recipe, GameObject root,
            PreparedCompatibilityCohort cohort, Renderer[] renderers, Renderer[] sourceProjection,
            bool[] omittedDormantTrails = null,
            Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody> ordinaryOmissions = null,
            PreparedCompatibilityCohort[] groupCohorts = null)
        {
            Recipe = recipe; Root = root; Cohort = cohort; Renderers = renderers;
            this.groupCohorts = groupCohorts == null ? recipe.Groups.Select(group => cohort).ToArray() : (PreparedCompatibilityCohort[])groupCohorts.Clone();
            rendererCohorts = new PreparedCompatibilityCohort[renderers.Length];
            foreach (var group in recipe.Groups)
                foreach (int index in group.Indices) rendererCohorts[index] = this.groupCohorts[group.Id];
            this.omittedDormantTrails = omittedDormantTrails == null ? new bool[renderers.Length] : (bool[])omittedDormantTrails.Clone();
            this.ordinaryOmissions = ordinaryOmissions ?? new Dictionary<ParticleSystemRenderer, PreparedDrawingParticleBody>();
            initial = renderers.Select(renderer => renderer.sharedMaterials).ToArray();
            mappedSlotsByRenderer = new MappedSlots[renderers.Length];
            if (recipe.Fallback != null)
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (!(renderers[i] is ParticleSystemRenderer)) continue;
                    if (recipe.HasMappedBillboardSourceRole(i) && initial[i].Length != 0 && recipe.Fallback.TryGetMapping(initial[i][0], out _))
                        mappedSlotsByRenderer[i] = MappedSlots.BodyOnly;
                    else if (recipe.HasTrailOnlySourceRole(i) && initial[i].Length == 2 && recipe.Fallback.TryGetMapping(initial[i][1], out _))
                        mappedSlotsByRenderer[i] = MappedSlots.TrailOnly;
                }
            ordinaryDormantRoles = renderers.Select((renderer, index) => rendererCohorts[index] == PreparedCompatibilityCohort.OrdinaryCameraSet
                && recipe.HasOrdinaryDormantParticleTrail(index)
                && !(initial[index].Length == 2 && recipe.Fallback != null
                    && initial[index].Any(material => material && recipe.Fallback.TryGetMapping(material, out _)))).ToArray();
            retainedBodyRoles = renderers.Select((renderer, index) => rendererCohorts[index] == PreparedCompatibilityCohort.RetainedStockCameraSet
                && recipe.HasRetainedParticleBody(index)).ToArray();
            ordinaryModes = new Dictionary<ParticleSystemRenderer, ParticleSystemRenderMode>();
            for (int index = 0; index < renderers.Length; index++)
                if (ordinaryDormantRoles[index] && !recipe.HasDormantParticleTrail(index))
                    ordinaryModes.Add((ParticleSystemRenderer)renderers[index], recipe.CapturedParticleMode(index));
            BillboardBodies = new NativeUrpMappedBillboardBody[renderers.Length];
            bodySystems = renderers.Select((renderer, index) => HasBindingDormantTrail(index) || retainedBodyRoles[index]
                ? renderer.GetComponent<ParticleSystem>() : null).ToArray();
            SourceProjection = sourceProjection; SourceProjectionSlots = sourceProjection.Select(renderer => renderer.sharedMaterials).ToArray();
            dormantTrailInputs = new Material[renderers.Length]; dormantTrailShaders = new Shader[renderers.Length];
            for (int index = 0; index < renderers.Length; index++)
                if (HasBindingDormantTrail(index))
                {
                    var material = SourceProjectionSlots[index][1];
                    if (recipe.HasDormantParticleTrail(index) || IsRetainedStretchBody(index) || this.omittedDormantTrails[index])
                        recipe.ValidateDormantTrailSourceInput(index, material);
                    dormantTrailInputs[index] = material; dormantTrailShaders[index] = material ? material.shader : null;
                }
            Inventory = new PreparedRootRendererInventory(root, recipe.Bundle,
                failure => FatalError = failure.Message);
            Groups = recipe.Groups.Select(group => new Group(group, group.Indices.Select(index => renderers[index]).ToArray(), this.groupCohorts[group.Id])).ToArray();
        }

        private bool IsRetainedStretchBody(int index) => retainedBodyRoles[index]
            && Recipe.CapturedParticleMode(index) == ParticleSystemRenderMode.Stretch;
        private bool HasBindingDormantTrail(int index) => Recipe.HasDormantParticleTrail(index)
            || ordinaryDormantRoles[index] || IsRetainedStretchBody(index) && Recipe.HasOrdinaryDormantParticleTrail(index);

        internal void ValidateMaterialRole(int index)
        {
            bool dormantTrail = HasBindingDormantTrail(index);
            if (!dormantTrail && !retainedBodyRoles[index]) return;
            if (!(Renderers[index] is ParticleSystemRenderer particle) || !particle || !bodySystems[index]
                || particle.renderMode != Recipe.CapturedParticleMode(index) || bodySystems[index].trails.enabled)
                throw new NotSupportedException(Recipe.HasDormantParticleTrail(index)
                    ? "A compatibility disabled Billboard trail changed its execution role; retire and prepare the new role."
                    : "A compatibility disabled particle trail changed its execution role; retire and prepare the new role.");
            if (!dormantTrail) return;
            if (!ReferenceEquals(dormantTrailInputs[index], null)
                && (!dormantTrailInputs[index] || !dormantTrailShaders[index] || dormantTrailInputs[index].shader != dormantTrailShaders[index]))
                throw new NotSupportedException("A compatibility dormant trail lost its retained Material/Shader identity.");
            if (!Recipe.HasDormantParticleTrail(index))
                Recipe.ValidateDormantTrailSourceInput(index, SourceProjectionSlots[index][1]);
        }
        internal bool MatchesMaterialSlotShape(int index, int actualCount, int expectedCount)
        {
            if (ordinaryDormantRoles[index] && !Recipe.HasDormantParticleTrail(index) && actualCount == expectedCount)
            {
                if (ordinaryOmissions.TryGetValue((ParticleSystemRenderer)Renderers[index], out var existing)) existing.ValidateRole();
                return true;
            }
            ValidateMaterialRole(index);
            return actualCount == expectedCount || HasBindingDormantTrail(index) && expectedCount == 2 && actualCount == 1
                || IsDormantTrailSlotOmission(index, actualCount, expectedCount);
        }
        private bool IsDormantTrailSlotOmission(int index, int actualCount, int expectedCount)
        {
            if (actualCount != 1 || expectedCount != 2 || !(Renderers[index] is ParticleSystemRenderer particle)
                || particle.renderMode != Recipe.CapturedParticleMode(index)) return false;
            return PreviewNativeParticleProfiles.CanOmitDormantTrailSlot(particle, SourceProjectionSlots[index]);
        }
        internal bool MatchesRetirementSlotShape(int index, int actualCount, int expectedCount)
            => BillboardBodies[index] != null ? BillboardBodies[index].MatchesRetirementSlotShape(actualCount)
                : MatchesMaterialSlotShape(index, actualCount, expectedCount);
        internal void RequireMaterialSlotShape(int index, int actualCount, int expectedCount)
        {
            if (!MatchesMaterialSlotShape(index, actualCount, expectedCount))
                throw new NotSupportedException("A compatibility renderer changed its complete active Material array.");
        }

        /// <summary>Records new Material(source) immediately before caller recoloring; all other values stay protected.</summary>
        public void RetainCallerColorCopy(Material source, Material copy)
        {
            if (prepared || !initial.Any(slots => slots.Contains(source)) || callerCopies.ContainsKey(copy))
                throw new InvalidOperationException("A compatibility copy must be associated at its exact creation boundary before admission.");
            callerCopies.Add(copy, PreviewMaterialColorCopy.Borrow(source, copy));
        }

        /// <summary>Admits a prepared native particle occurrence in one independent group without adding a camera child.</summary>
        public void UseStableStockParticle(PreparedCompatibilityGroup group, PreparedStableStockParticleSet.Occurrence occurrence)
        {
            if (prepared || group == null || (uint)group.Id >= (uint)Groups.Length || !ReferenceEquals(Groups[group.Id].Recipe, group)
                || occurrence == null || !ReferenceEquals(occurrence.Owner.Bundle, Recipe.Bundle) || occurrence.Root != Root
                || Groups[group.Id].Renderers.Length != 1 || Groups[group.Id].Renderers[0] != occurrence.Body
                || Groups[group.Id].StableParticle != null)
                throw new InvalidOperationException("Use the exact independent stock particle occurrence before binding preparation.");
            Groups[group.Id].StableParticle = occurrence;
        }

        internal void Prepare()
        {
            if (prepared) return;
            var selections = Inventory.PreparePartition(Groups.Select(group => group.Renderers).ToArray());
            foreach (var copy in callerCopies.Values) copy.Validate();
            var currentSlots = new Material[Renderers.Length][];
            NativeStockDomain? nativeStock = null;
            var materials = new List<Material>();
            for (int index = 0; index < Renderers.Length; index++)
            {
                var actual = currentSlots[index] = Renderers[index].sharedMaterials;
                if (!MatchesMaterialSlotShape(index, actual.Length, initial[index].Length))
                    throw new System.IO.InvalidDataException("A compatibility source changed its complete slot count.");
                for (int slot = 0; slot < actual.Length; slot++)
                    if (!ReferenceEquals(actual[slot], initial[index][slot]))
                    {
                        if (!actual[slot] || !callerCopies.TryGetValue(actual[slot], out var copy)
                            || !ReferenceEquals(copy.Original, initial[index][slot]))
                            throw new System.IO.InvalidDataException("A compatibility source changed without a creation-boundary copy receipt.");
                    }
                omittedDormantTrails[index] |= HasBindingDormantTrail(index) && initial[index].Length == 2 && actual.Length == 1;
            }
            foreach (var group in Groups)
            {
                if (group.Recipe.SourceMaterialHold != null)
                {
                    group.Status.SourceStrategy = PreparedCompatibilityStrategy.Blocked;
                    group.Block(group.Recipe.SourceMaterialHold);
                    continue;
                }
                if (group.StableParticle != null)
                {
                    group.Status.SourceStrategy = group.Status.Strategy = PreparedCompatibilityStrategy.UrpEquivalent;
                    group.Status.Outcome = PreparedCompatibilityOutcome.Working;
                    continue;
                }
                if (group.Recipe.NativeUrpCameraSlots != null)
                {
                    var slots = currentSlots[group.Recipe.Indices[0]];
                    var renderer = group.Renderers[0];
                    int firstSlot = renderer is ParticleSystemRenderer ? 1 : 0;
                    if (!PreparedNativeUrpCameraSlots.MatchShaders(slots, group.Recipe.NativeUrpCameraSlots, firstSlot))
                    {
                        group.Block(PreparedNativeUrpCameraSlots.ChangedSlotReason);
                        continue;
                    }
                    nativeStock ??= NativeStockDomain.Read();
                    if (nativeStock.Value.Includes(renderer, slots, firstSlot))
                    {
                        if (renderer is ParticleSystemRenderer particle)
                        {
                            try { group.NativeTrail = new PreparedNonDrawingParticleBody(Root, particle, true); }
                            catch (NotSupportedException failure) { group.Block(failure.Message); continue; }
                        }
                        group.NativeDraw = true;
                        group.Status.Strategy = group.Status.SourceStrategy = PreparedCompatibilityStrategy.Direct;
                        group.Status.Outcome = PreparedCompatibilityOutcome.Working;
                        continue;
                    }
                    // An excluded layer still needs an owned supplemental list.
                    // A fixed-cohort caller cannot silently acquire another camera owner.
                    bool includeNativeOverlay = (group.Cohort == PreparedCompatibilityCohort.ExclusiveCamera
                        || group.Cohort == PreparedCompatibilityCohort.PreparedCameraSet) && renderer is MeshRenderer
                        && nativeStock.Value.NeedsTransparentOverlay(renderer) && PreparedNativeUrpCameraSlots.UsesBothQueues(slots);
                    if (group.Cohort != PreparedCompatibilityCohort.RetainedStockCameraSet && !includeNativeOverlay)
                    {
                        group.Block("The URP renderer excludes this native layer. Bind the composed plan to supply the supplemental draw.");
                        continue;
                    }
                }
                if (group.Recipe.NativeTextureSprite != null)
                {
                    try
                    {
                        group.Recipe.NativeTextureSprite.ValidateOriginal(group.Renderers[0], new List<Material>(1));
                        group.NativeTextureSprite = group.Recipe.NativeTextureSprite;
                        group.Status.Strategy = group.Status.SourceStrategy = PreparedCompatibilityStrategy.Direct;
                        group.Status.Outcome = PreparedCompatibilityOutcome.Working;
                    }
                    catch (NotSupportedException failure) { group.Block(failure.Message); }
                    continue;
                }
                var sourceCandidate = group.Recipe.Candidates.First(candidate => candidate.Cohort == group.Cohort);
                materials.Clear();
                foreach (int index in group.Recipe.Indices)
                {
                    var slots = currentSlots[index];
                    switch (mappedSlotsByRenderer[index])
                    {
                        case MappedSlots.BodyOnly: materials.Add(slots[0]); break;
                        case MappedSlots.TrailOnly: materials.Add(slots[1]); break;
                        default: materials.AddRange(slots); break;
                    }
                }
                bool mixed = sourceCandidate.MappedOriginals.Length != 0;
                if (mixed)
                {
                    try
                    {
                        foreach (int index in group.Recipe.Indices)
                        {
                            var actual = currentSlots[index];
                            for (int slot = 0; slot < actual.Length; slot++)
                            {
                                var expected = initial[index][slot];
                                bool hasMapping = Recipe.Fallback.TryGetMapping(actual[slot], out var mapping);
                                if (Recipe.Fallback.TryGetMapping(expected, out var initialMapping)) expected = initialMapping.Original;
                                bool selected = sourceCandidate.MappedOriginals.Contains(expected);
                                if (selected != hasMapping || hasMapping && !ReferenceEquals(mapping.Original, expected))
                                    throw new NotSupportedException("A mixed group changed its immutable Direct/mapped slot disposition or exact source provenance.");
                            }
                        }
                        var mappedMaterials = materials.Where(material => Recipe.Fallback.TryGetMapping(material, out _)).Distinct().ToArray();
                        group.Mappings = mappedMaterials.Select(material => { Recipe.Fallback.TryGetMapping(material, out var receipt); return receipt; }).ToArray();
                        group.Candidate = PreparedRootCompatibilityPlan.PrepareCandidate(Recipe.Bundle, Root, Recipe.Resources, selections[group.Recipe.Id], group.Cohort, group.Recipe.InactivePolicy,
                            mappedMaterials: mappedMaterials, fallback: Recipe.Fallback, requireMappedCopies: true,
                            dormantTransformPolicy: Recipe.DormantTransformPolicy);
                        group.Candidate.Retained?.BindStockNoShadowCallerCopies(callerCopies);
                        group.Status.Strategy = group.Status.SourceStrategy = PreparedCompatibilityStrategy.MappedUrp;
                        group.Status.Outcome = PreparedCompatibilityOutcome.Degraded;
                    }
                    catch (NotSupportedException failure) { group.Block(failure.Message); }
                    continue;
                }
                bool mapped = Recipe.Fallback != null && materials.Count != 0;
                if (mapped)
                    foreach (var material in materials)
                        if (!material || !Recipe.Fallback.TryGetMapping(material, out _)) { mapped = false; break; }
                if (mapped)
                {
                    if (sourceCandidate.Hold == null)
                        throw new NotSupportedException("An upstream mapped clone cannot override this cached original execution strategy.");
                    // Copies are installed before binding. Even a rejected occurrence needs
                    // ownership until suppression and exact restoration of both slots.
                    group.Mappings = materials.Distinct().Select(material => { Recipe.Fallback.TryGetMapping(material, out var receipt); return receipt; }).ToArray();
                    try
                    {
                        foreach (int index in group.Recipe.Indices)
                            if (Renderers[index] is ParticleSystemRenderer)
                            {
                                if (mappedSlotsByRenderer[index] != MappedSlots.BodyOnly)
                                {
                                    Recipe.BindMappedTrail(index, SourceProjection[index].gameObject, (ParticleSystemRenderer)SourceProjection[index]);
                                    MappedTrails ??= new NativeUrpMappedBillboardBody.ActiveTrail[Renderers.Length];
                                    MappedTrails[index] = Recipe.BindMappedTrail(index, Root, (ParticleSystemRenderer)Renderers[index]);
                                    continue;
                                }
                                Recipe.Fallback.TryGetMapping(SourceProjectionSlots[index][0], out var projected);
                                Recipe.BindMappedBillboard(index, SourceProjection[index].gameObject,
                                    (ParticleSystemRenderer)SourceProjection[index], projected, nativeTarget: false);
                                Recipe.Fallback.TryGetMapping(Renderers[index].sharedMaterial, out var active);
                                BillboardBodies[index] = Recipe.BindMappedBillboard(index, Root, (ParticleSystemRenderer)Renderers[index], active, nativeTarget: true);
                            }
                        group.Status.Strategy = PreparedCompatibilityStrategy.MappedUrp; group.Status.Outcome = PreparedCompatibilityOutcome.Degraded;
                        group.Status.SourceStrategy = group.Status.Strategy;
                    }
                    catch (NotSupportedException failure) { group.Block(failure.Message); }
                    continue;
                }
                if (sourceCandidate.Hold != null)
                { group.Status.SourceStrategy = PreparedCompatibilityStrategy.Blocked; group.Block(sourceCandidate.Hold); continue; }
                try
                {
                    if (group.Cohort == PreparedCompatibilityCohort.OrdinaryCameraSet)
                        foreach (int index in group.Recipe.Indices)
                            if (omittedDormantTrails[index])
                            {
                                var particle = (ParticleSystemRenderer)Renderers[index];
                                if (ordinaryOmissions.ContainsKey(particle)) continue;
                                var actual = particle.sharedMaterials;
                                RequireMaterialSlotShape(index, actual.Length, 2);
                                var complete = new[] { actual[0], SourceProjectionSlots[index][1] };
                                var body = new PreparedDrawingParticleBody(Root, particle, true, complete, complete, true);
                                ordinaryOmissions.Add(particle, body);
                            }
                    if (group.Cohort == PreparedCompatibilityCohort.RetainedStockCameraSet)
                        foreach (int index in group.Recipe.Indices)
                            if (IsRetainedStretchBody(index))
                            {
                                ValidateMaterialRole(index);
                                var particle = (ParticleSystemRenderer)Renderers[index];
                                var actual = particle.sharedMaterials;
                                var complete = SourceProjectionSlots[index].Length == 2
                                    ? new[] { actual[0], SourceProjectionSlots[index][1] } : new[] { actual[0] };
                                retainedBodies.Add(particle, new PreparedDrawingParticleBody(Root, particle, true, complete, complete, allowOrdinaryModes: true));
                            }
                    group.Candidate = PreparedRootCompatibilityPlan.PrepareCandidate(Recipe.Bundle, Root, Recipe.Resources, selections[group.Recipe.Id], group.Cohort, group.Recipe.InactivePolicy,
                        ordinaryOmissions, ordinaryModes, retainedBodies: retainedBodies, dormantTransformPolicy: Recipe.DormantTransformPolicy);
                    group.Candidate.Retained?.BindStockNoShadowCallerCopies(callerCopies);
                    if (textureAnimation != null && group.Candidate.Retained is RetainedStockRootPlan retained
                        && group.Recipe.Indices.Length == 1 && retained.StaticRenderers.Length == 1 && retained.Mixed == null
                        && retained.MeshProducer == null)
                    {
                        int index = group.Recipe.Indices[0];
                        var projection = SourceProjection[index];
                        if (initial[index].Length == 1 && SourceProjectionSlots[index].Length == 1 && !projection.HasPropertyBlock()
                            && textureAnimation(projection) is IReadOnlyList<string> properties)
                            retained.Animation = RetainedTextureAnimation.Prepare((MeshRenderer)Renderers[index],
                                retained.Materials[materials[0]], properties);
                    }
                    group.Status.Strategy = group.Candidate.Strategy;
                    group.Status.SourceStrategy = group.Status.Strategy;
                    group.Status.Outcome = group.Candidate.Strategy == PreparedCompatibilityStrategy.Direct
                        ? PreparedCompatibilityOutcome.Working : PreparedCompatibilityOutcome.Degraded;
                }
                catch (NotSupportedException failure) { group.Block(failure.Message); }
            }
            admitted = Renderers.Select((renderer, index) => BillboardBodies[index] != null
                ? BillboardBodies[index].CopyExpectedSlots() : renderer is ParticleSystemRenderer particle && retainedBodies.TryGetValue(particle, out var body)
                    ? (Material[])body.OriginalSlots.Clone() : renderer.sharedMaterials).ToArray();
            foreach (var group in Groups)
                if (group.NativeDraw)
                {
                    int index = group.Recipe.Indices[0];
                    admitted[index] = currentSlots[index];
                }
            for (int index = 0; index < Renderers.Length; index++)
                if (HasBindingDormantTrail(index) && admitted[index].Length == 2)
                {
                    dormantTrailInputs[index] = admitted[index][1];
                    dormantTrailShaders[index] = dormantTrailInputs[index] ? dormantTrailInputs[index].shader : null;
                }
            prepared = true;
        }

        internal Material[] CopyAdmittedMaterials(int index) => (Material[])admitted[index].Clone();

        internal bool MatchesAdmittedNativeUrpCameraSlots(Group group, List<Material> actual)
        {
            var renderer = group.Renderers[0];
            if (!renderer) return false;
            renderer.GetSharedMaterials(actual);
            var expected = admitted[group.Recipe.Indices[0]];
            if (actual.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (!ReferenceEquals(actual[i], expected[i])) return false;
            return PreparedNativeUrpCameraSlots.MatchShaders(actual, group.Recipe.NativeUrpCameraSlots, group.NativeTrail == null ? 0 : 1);
        }

        internal void Claim()
        { Prepare(); if (registered) throw new InvalidOperationException("A clone compatibility binding can be registered only once."); registered = true; }

        internal sealed class Group
        {
            internal readonly PreparedCompatibilityGroup Recipe;
            internal readonly PreparedCompatibilityCohort Cohort;
            internal readonly Renderer[] Renderers;
            internal readonly PreparedCompatibilityGroupStatus Status;
            internal PreparedCompatibilityCandidate Candidate;
            internal NativeUrpMaterialMappingReceipt[] Mappings;
            internal IShaderRootRegistration Registration;
            internal PreparedNativeTextureSprite NativeTextureSprite;
            internal PreparedNativeTextureSprite.Publication SpritePublication;
            internal PreparedStableStockParticleSet.Occurrence StableParticle;
            internal PreparedNonDrawingParticleBody NativeTrail;
            internal bool NativeDraw;
            internal readonly List<IDisposable> Uses = new List<IDisposable>();
            internal Group(PreparedCompatibilityGroup recipe, Renderer[] renderers, PreparedCompatibilityCohort cohort)
            { Recipe = recipe; Renderers = renderers; Cohort = cohort; Status = new PreparedCompatibilityGroupStatus { GroupId = recipe.Id, Cohort = cohort, Dependency = recipe.Dependency }; }
            internal void Block(string reason)
            {
                if (Registration is LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration retained && retained.SourceFailure == null)
                    retained.FailSource(new NotSupportedException(reason));
                Candidate = null;
                Status.Strategy = PreparedCompatibilityStrategy.Blocked;
                Status.Outcome = PreparedCompatibilityOutcome.Blocked;
                Status.Reason = reason;
                Status.Ready = false;
            }
        }
    }

    /// <summary>Owns independent group publications under the caller's single scene/lifetime owner.</summary>
    public sealed class PreparedRootCompatibilityRegistration : IShaderRootRegistration
    {
        private const string EscapedMappedMaterial = "A mapped compatibility Material escaped its exact retained source/instance owner; keep quarantine and mapping uses until removed.";
        private readonly PreparedRootCompatibilityBinding binding;
        private readonly Dictionary<Renderer, bool> authored;
        private readonly NativeUrpMaterialMappingReceipt.NativeOwnerValidation[][] mappedOwnerChecks;
        private readonly NativeUrpMaterialMappingReceipt.NativeOwnerValidation[] sharedOwnerChecks;
        private readonly Dictionary<Renderer, Material[]> mappedSlots = new Dictionary<Renderer, Material[]>();
        private readonly Dictionary<Renderer, NativeUrpMaterialMappingReceipt[]> mappedReceipts = new Dictionary<Renderer, NativeUrpMaterialMappingReceipt[]>();
        private readonly List<Material> scratch = new List<Material>();
        private MaterialPropertyBlock mappedRendererBlock, mappedSlotBlock;
        private List<Vector4> mappedColorValues;
        private readonly PreparedShaderValidationPolicy validationPolicy;
        private readonly Action<Action> mutate;
        private readonly Action<PreparedRootCompatibilityBinding.Group[]> closeChildren;
        private readonly HashSet<Renderer> restored = new HashSet<Renderer>();
        private static readonly Dictionary<Renderer, PreparedRootCompatibilityRegistration> mappedOwners = new Dictionary<Renderer, PreparedRootCompatibilityRegistration>();
        private static readonly Dictionary<Renderer, PendingMappedPublication> pendingMappedOwners = new Dictionary<Renderer, PendingMappedPublication>();
        private bool disposed, closing, ownershipStarted;
        private Renderer escapedMappedRenderer;
        private Material escapedMappedMaterial;
        private bool reportedRetirementHold;
        private IDisposable nativeObjects;
        private List<int> mappedTrailGroups;
        private int[] maintainedGroupIndices;
        internal bool HasMappedTrails => mappedTrailGroups != null;
        internal bool Closing => closing;
        internal bool NativeSourceAvailable => binding.Recipe.Bundle.NativeObjectsAvailable;
        /// <summary>Recipe identifier of the registered clone binding.</summary>
        public int RecipeId => binding.RecipeId;
        /// <summary>Current group status objects, including any independent readiness or failure.</summary>
        public IReadOnlyList<PreparedCompatibilityGroupStatus> GroupStates => binding.GroupStates;
        /// <summary>Whether the exact renderer is held by a blocked group of this live registration.</summary>
        /// <remarks>Consumers staging a reserved rendering-layer bit keep it removed for held renderers.</remarks>
        public bool IsRendererBlocked(Renderer renderer)
        {
            if (disposed || !renderer) return false;
            foreach (var group in binding.Groups)
                if (group.Status.Outcome == PreparedCompatibilityOutcome.Blocked && Array.IndexOf(group.Renderers, renderer) >= 0)
                    return true;
            return false;
        }
        /// <summary>Mapped native Billboard bodies published or tracked by this binding.</summary>
        public IReadOnlyList<NativeUrpMappedBillboardBody> MappedBillboardBodies => binding.MappedBillboardBodies;
        /// <summary>Whether every group has working original inputs and live readiness, with no deferred static descendants.</summary>
        public bool OriginalShaderInputsReady => !closing && Error == null && binding.Groups.Length != 0
            && Array.TrueForAll(binding.Groups, static group => group.Status.Outcome == PreparedCompatibilityOutcome.Working
                && (group.Registration?.IsReady == true || group.StableParticle?.Installed == true
                    || (group.SpritePublication != null || group.NativeDraw) && group.Status.Ready)
                && (group.Candidate?.Retained?.DormantStaticDescendants.Count ?? group.Candidate?.Forward?.DormantStaticDescendants.Count ?? 0) == 0);
        /// <summary>Whether this composite registration has finished retirement.</summary>
        public bool IsDisposed => disposed;
        /// <summary>Whether this registration is closing or any child still has pending cleanup.</summary>
        public bool HasPendingCleanup => !disposed && closing || Array.Exists(binding.Groups, static group => group.Registration?.HasPendingCleanup == true);
        /// <summary>Whether the live root has at least one usable ready group, or has no groups.</summary>
        public bool IsReady => !disposed && !closing && Error == null && binding.Root
            && (binding.Groups.Length == 0 || Array.Exists(binding.Groups, static group => group.Status.Outcome != PreparedCompatibilityOutcome.Blocked
                && (group.Registration?.IsReady ?? group.Status.Ready)));
        /// <summary>Fatal root-wide error when one is recorded. Group-specific failures are available in the group states.</summary>
        public string Error => binding.FatalError;
        /// <summary>Current mapped-material ownership hold, or null after retirement can proceed.</summary>
        public string RetirementHoldReason => ReferenceEquals(escapedMappedRenderer, null) ? null : EscapedMappedMaterial;
        /// <summary>Sum of material publications applied by the groups and their child registrations.</summary>
        public int AppliedMaterialCount => binding.Groups.Sum(group => group.Registration?.AppliedMaterialCount ?? group.Mappings?.Length
            ?? (group.StableParticle?.Installed == true || group.SpritePublication != null ? 1 : 0));
        /// <summary>Lowest completed binding frame count across registered children, or zero without children.</summary>
        public int BoundFrameCount => binding.Groups.Where(group => group.Registration != null).Select(group => group.Registration.BoundFrameCount).DefaultIfEmpty(0).Min();
        /// <summary>Sum of renderer occurrences registered for legacy passes by child owners.</summary>
        public int LegacyPassRendererCount => binding.Groups.Sum(group => group.Registration?.LegacyPassRendererCount ?? 0);
        /// <summary>Sum of renderer occurrences registered for current forward passes by child owners.</summary>
        public int CurrentForwardPassRendererCount => binding.Groups.Sum(group => group.Registration?.CurrentForwardPassRendererCount ?? 0);
        /// <summary>Validation policy selected when this composite was registered.</summary>
        public PreparedShaderValidationPolicy ValidationPolicy => validationPolicy;

        internal PreparedRootCompatibilityRegistration(PreparedRootCompatibilityBinding binding, IReadOnlyDictionary<Renderer, bool> forceOff,
            PreparedShaderValidationPolicy validationPolicy, Action<Action> mutate, Action<PreparedRootCompatibilityBinding.Group[]> closeChildren)
        {
            this.binding = binding; binding.Claim();
            this.validationPolicy = validationPolicy; this.mutate = mutate; this.closeChildren = closeChildren;
            if (forceOff == null || forceOff.Count != binding.Renderers.Length || binding.Renderers.Any(renderer => !forceOff.ContainsKey(renderer)))
                throw new ArgumentException("Supply the complete parent pre-suppression renderer snapshot.", nameof(forceOff));
            authored = forceOff.ToDictionary(pair => pair.Key, pair => pair.Value);
            var owners = new Dictionary<(LoadedUrpMaterialFallbackBundle.Original, Shader), NativeUrpMaterialMappingReceipt.NativeOwnerValidation>();
            mappedOwnerChecks = new NativeUrpMaterialMappingReceipt.NativeOwnerValidation[binding.Groups.Length][];
            for (int groupIndex = 0; groupIndex < binding.Groups.Length; groupIndex++)
            {
                var mappings = binding.Groups[groupIndex].Mappings;
                if (mappings == null) continue;
                mappedOwnerChecks[groupIndex] = new NativeUrpMaterialMappingReceipt.NativeOwnerValidation[mappings.Length];
                for (int index = 0; index < mappings.Length; index++)
                {
                    var mapping = mappings[index]; var key = (mapping.OriginalOwner, mapping.DerivedShader);
                    if (!owners.TryGetValue(key, out var owner))
                    { owner = new NativeUrpMaterialMappingReceipt.NativeOwnerValidation(mapping); owners.Add(key, owner); }
                    mappedOwnerChecks[groupIndex][index] = owner;
                }
            }
            sharedOwnerChecks = owners.Values.ToArray();
            nativeObjects = binding.Recipe.Bundle.BorrowNativeObjects();
        }

        internal void Initialize(Func<PreparedCompatibilityCandidate, IReadOnlyDictionary<Renderer, bool>, IShaderRootRegistration> register)
        {
                if (binding.Renderers.Any(renderer => mappedOwners.ContainsKey(renderer)))
                    throw new ArgumentException("A scene renderer already has a compatibility native owner.");
                ownershipStarted = true;
                foreach (var group in binding.Groups)
                {
                    if (group.Mappings != null)
                    {
                        foreach (var mapping in group.Mappings)
                        {
                            group.Uses.Add(mapping.RetainInstalledPublication(out var hold));
                            if (hold != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                                group.Block(hold);
                        }
                        foreach (var renderer in group.Renderers)
                        {
                            if (mappedOwners.ContainsKey(renderer)) throw new InvalidOperationException("A mapped Renderer already has a compatibility publication owner.");
                            int index = Array.IndexOf(binding.Renderers, renderer);
                            var expected = binding.CopyAdmittedMaterials(index);
                            renderer.GetSharedMaterials(scratch);
                            binding.RequireMaterialSlotShape(index, scratch.Count, expected.Length);
                            for (int slot = 0; slot < scratch.Count; slot++)
                                if (!ReferenceEquals(scratch[slot], expected[slot]))
                                    throw new NotSupportedException("Mapped publication changed an admitted exact Material slot before ownership started.");
                            if (binding.MappedTrails?[index] != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                            {
                                mappedTrailGroups ??= new List<int>();
                                int id = group.Recipe.Id;
                                if (mappedTrailGroups.Count == 0 || mappedTrailGroups[mappedTrailGroups.Count - 1] != id)
                                    mappedTrailGroups.Add(id);
                            }
                            mappedSlots.Add(renderer, expected);
                            mappedReceipts.Add(renderer, expected.Select(material => group.Mappings.FirstOrDefault(mapping => ReferenceEquals(mapping.Copy, material))).ToArray());
                            mappedOwners.Add(renderer, this);
                            if (group.Status.Outcome == PreparedCompatibilityOutcome.Blocked) renderer.forceRenderingOff = true;
                        }
                    }
                }
                // Mapped slots are already installed by the caller. Retirement must know
                // their owners even if a child fails during registration.
                foreach (var group in binding.Groups)
                {
                    if (group.NativeTextureSprite != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                    {
                        try { group.SpritePublication = group.NativeTextureSprite.Publish(group.Renderers[0], scratch); }
                        catch (NotSupportedException failure) { group.Block(failure.Message); }
                    }
                    if (group.StableParticle != null)
                    {
                        try
                        {
                            group.StableParticle.Install();
                            var renderer = group.StableParticle.Body;
                            renderer.forceRenderingOff = authored[renderer];
                        }
                        catch (NotSupportedException failure) { group.Block(failure.Message); }
                    }
                    if (group.Candidate != null)
                    {
                        try { group.Registration = register(group.Candidate, group.Renderers.ToDictionary(renderer => renderer, renderer => authored[renderer])); }
                        catch (NotSupportedException failure) { group.Block(failure.Message); }
                    }
                }
                MaintainOwnedSuppression();
                if (validationPolicy == PreparedShaderValidationPolicy.AdmissionOnly
                    && Array.Exists(binding.Groups, static group => group.NativeDraw && group.Status.Ready))
                    maintainedGroupIndices = Enumerable.Range(0, binding.Groups.Length)
                        .Where(index => !binding.Groups[index].NativeDraw
                            || binding.Groups[index].NativeTrail != null || !binding.Groups[index].Status.Ready).ToArray();
        }

        /// <summary>Revalidates the live source and reasserts suppression owned by this registration. Invalid publications are held.</summary>
        public void MaintainOwnedSuppression()
        {
            if (disposed) return;
            try
            {
                if (!binding.Root || !binding.Recipe.Bundle.NativeObjectsAvailable)
                    throw new NotSupportedException("The compatibility parent native lifetime ended before retirement.");
                if (ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics) binding.Inventory.ValidateMembership();
            }
            catch (NotSupportedException failure) { binding.FatalError = failure.Message; }
            try
            {
                var indices = !closing && Error == null ? maintainedGroupIndices : null;
                int count = indices?.Length ?? binding.Groups.Length;
                for (int index = 0; index < count; index++)
                {
                    int groupIndex = indices == null ? index : indices[index];
                    var group = binding.Groups[groupIndex];
                    if (group.StableParticle != null)
                    {
                        group.Status.Ready = !closing && Error == null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked
                            && group.StableParticle.Installed;
                        if (!group.Status.Ready && group.StableParticle.Body) group.StableParticle.Body.forceRenderingOff = true;
                        continue;
                    }
                    if (group.Mappings != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                    {
                        try { ValidateMappedGroup(groupIndex); }
                        catch (NotSupportedException failure) { group.Block(failure.Message); }
                    }
                    if (group.Registration != null)
                    {
                        // Child getters/maintenance may call other owners. Revalidate native inputs after that boundary.
                        ResetMappedOwnerChecks();
                        // Blocking discards the candidate and retains its diagnostic. Reading
                        // Error again can format a full exception stack every frame on Mono.
                        if (group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                        {
                            string error = group.Registration.Error;
                            if (error != null && LegacyShaderRuntimeHost.HasPermanentCompatibilityFailure(group.Registration))
                                group.Block(error);
                            else
                                group.Status.Reason = error
                                    ?? (group.Registration as LegacyShaderRuntimeHost.Registration)?.preparedPlan?.PreparedMonoViewHold;
                        }
                        group.Registration.MaintainOwnedSuppression();
                        if (group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                        {
                            var actual = group.Registration is LegacyShaderRuntimeHost.Registration prepared ? prepared.ActualPreparedInputStrategy
                                : group.Registration is LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration stock ? stock.ActualPreparedInputStrategy : PreparedCompatibilityStrategy.Direct;
                            group.Status.Strategy = actual > group.Candidate.Strategy ? actual : group.Candidate.Strategy;
                            group.Status.Outcome = group.Status.Strategy == PreparedCompatibilityStrategy.Direct ? PreparedCompatibilityOutcome.Working : PreparedCompatibilityOutcome.Degraded;
                            if (group.Status.Reason == null)
                            {
                                if (group.Candidate.SuppressionOnly)
                                    group.Status.Reason = "Non-drawing renderer group. No color draw is published while the original inputs remain dormant.";
                                else if (group.Candidate.Forward?.NativeOverlays != null)
                                    group.Status.Reason = "Native overlays retain slot order in a private transparent list before stock transparency. Sorting against other transparents is approximate.";
                                else if (group.Registration is LegacyShaderRuntimeHost.Registration current)
                                    group.Status.Reason = current.PreparedInputDegradationReason;
                                else if (group.Registration is LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration retained)
                                    group.Status.Reason = retained.PreparedInputDegradationReason ?? retained.ColorOrderingDegradationReason;
                                else if (group.Candidate.Forward?.OrdinaryCameraPassOmissions.Count > 0)
                                    group.Status.Reason = OrdinaryOutlineCompanion.OmissionReason;
                            }
                        }
                        // A prepared camera publication keeps its completed receipt while a new render scope is open.
                        group.Status.Ready = !closing && Error == null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked
                            && (group.Registration is LegacyShaderRuntimeHost.Registration preparedOwner && preparedOwner.preparedCohort != null
                                ? preparedOwner.IsReadyFor(preparedOwner.preparedCohort.PrimaryCamera) : group.Registration.IsReady);
                    }
                    else if (group.NativeDraw && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                    {
                        if (!closing && Error == null)
                        {
                            var trail = group.NativeTrail;
                            if (trail != null && !PreparedNonDrawingParticleBody.HasTrailOnlyRole(trail.Renderer, trail.System, trail.OriginalSlots))
                                group.Block("A native trail changed its particle body or trail mode.");
                            else if ((!group.Status.Ready || ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics)
                                && !binding.MatchesAdmittedNativeUrpCameraSlots(group, scratch))
                                group.Block(PreparedNativeUrpCameraSlots.ChangedSlotReason);
                        }
                        group.Status.Ready = !closing && Error == null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked;
                    }
                    else if (group.SpritePublication != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                    {
                        if (!group.SpritePublication.IsLive(scratch))
                            group.Block("The native texture-only Sprite changed its owned slot or renderer inputs before culling.");
                        else group.Status.Ready = !closing && Error == null;
                    }
                    else if (group.Mappings != null && group.Status.Outcome != PreparedCompatibilityOutcome.Blocked)
                        group.Status.Ready = !closing && Error == null;
                    bool suppress = RequiresSuppression(group);
                    if (suppress) SuppressPreparedCameraPublication(group);
                    foreach (var renderer in group.Renderers)
                        if (renderer && (suppress || group.Registration == null))
                            renderer.forceRenderingOff = suppress || authored[renderer];
                }
            }
            finally
            {
                ResetMappedOwnerChecks();
                // A child can invalidate the parent inventory during maintenance.
                if (maintainedGroupIndices != null && Error != null) MaintainHeldSuppression();
            }
        }

        internal void GuardMappedTrails()
        {
            if (disposed || closing || !ownershipStarted) return;
            try
            {
                foreach (int index in mappedTrailGroups)
                {
                    var group = binding.Groups[index];
                    if (group.Status.Outcome != PreparedCompatibilityOutcome.Blocked && Error == null)
                    {
                        try { ValidateMappedGroup(index); }
                        catch (NotSupportedException failure) { group.Block(failure.Message); }
                    }
                    if (RequiresSuppression(group))
                        foreach (var renderer in group.Renderers)
                            if (renderer && !renderer.forceRenderingOff) renderer.forceRenderingOff = true;
                }
            }
            finally
            {
                foreach (int index in mappedTrailGroups)
                    foreach (var owner in mappedOwnerChecks[index]) owner.Reset();
            }
        }

        private void ValidateMappedGroup(int groupIndex)
        {
            var group = binding.Groups[groupIndex];
            for (int index = 0; index < group.Mappings.Length; index++)
                group.Mappings[index].ValidateLiveWithOwner(mappedOwnerChecks[groupIndex][index]);
            for (int local = 0; local < group.Renderers.Length; local++)
            {
                var renderer = group.Renderers[local]; int index = group.Recipe.Indices[local];
                if (binding.BillboardBodies[index] != null)
                { binding.BillboardBodies[index].ValidateInputs(); continue; }
                if (binding.MappedTrails?[index] is NativeUrpMappedBillboardBody.ActiveTrail pair)
                { pair.ValidateInputs(); continue; }
                if (!renderer) throw new NotSupportedException("A mapped group lost its exact native renderer/material-input owner.");
                bool hasBlock = renderer.HasPropertyBlock();
                binding.ValidateMaterialRole(index);
                if (hasBlock || renderer is SpriteRenderer || ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics)
                {
                    renderer.GetSharedMaterials(scratch); var expected = mappedSlots[renderer];
                    if (!binding.MatchesMaterialSlotShape(index, scratch.Count, expected.Length))
                        throw new NotSupportedException("A mapped group changed its complete Material array.");
                    for (int slot = 0; slot < scratch.Count; slot++)
                        if (!ReferenceEquals(scratch[slot], expected[slot])) throw new NotSupportedException("A mapped group changed an exact Material slot.");
                }
                if (hasBlock || renderer is SpriteRenderer) ValidateMappedPropertyBlocks(group, renderer);
            }
        }

        private void ValidateMappedPropertyBlocks(PreparedRootCompatibilityBinding.Group group, Renderer renderer)
        {
            var slots = mappedReceipts[renderer];
            Texture2D spriteTexture = null;
            if (group.Registration != null)
                throw new NotSupportedException("Mapped property blocks need an independent stock material array.");
            if (renderer is SpriteRenderer spriteRenderer)
            {
                var sprite = spriteRenderer.sprite;
                if (slots.Length != 1 || slots[0] == null || !sprite || sprite.packed || sprite.associatedAlphaSplitTexture
                    || spriteRenderer.drawMode != SpriteDrawMode.Simple || spriteRenderer.maskInteraction != SpriteMaskInteraction.None
                    || spriteRenderer.color != Color.white || spriteRenderer.flipX || spriteRenderer.flipY || !(spriteTexture = sprite.texture)
                    || slots[0].Prepared.State.Surface != UrpMaterialFallbackSurface.PremultipliedAlpha
                    || slots[0].Prepared.TexturePathId != 0)
                    throw new NotSupportedException("Mapped sprites require one plain premultiplied slot and a simple renderer-owned texture.");
            }
            else if (!(renderer is MeshRenderer))
                throw new NotSupportedException("Mapped property blocks require a stock MeshRenderer or simple SpriteRenderer.");
            mappedRendererBlock ??= new MaterialPropertyBlock();
            mappedSlotBlock ??= new MaterialPropertyBlock();
            mappedColorValues ??= new List<Vector4>(1);
            try
            {
                renderer.GetPropertyBlock(mappedRendererBlock);
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    renderer.GetPropertyBlock(mappedSlotBlock, slot);
                    // Unity keeps ownership and selects the effective block. Empty readback may be absent or explicit;
                    // either case is safe when the potential whole-renderer inputs are valid for this slot.
                    slots[slot].ValidateStockPropertyBlock(mappedSlotBlock.isEmpty ? mappedRendererBlock : mappedSlotBlock, mappedColorValues, spriteTexture);
                }
            }
            finally { mappedRendererBlock.Clear(); mappedSlotBlock.Clear(); }
        }

        private void ResetMappedOwnerChecks()
        { foreach (var owner in sharedOwnerChecks) owner.Reset(); }

        /// <summary>Holds this owned root when a caller-owned dynamic source contract is lost before culling.</summary>
        /// <remarks>The caller must retire this registration using its normal owner and fence. This does not transfer scene ownership.</remarks>
        public void InvalidateOwnedSource(Exception failure)
        {
            if (failure == null) throw new ArgumentNullException(nameof(failure));
            if (disposed || closing) return;
            if (binding.FatalError == null) binding.FatalError = failure.Message;
            NotSupportedException quarantineFailure = null;
            try
            {
                foreach (var group in binding.Groups)
                {
                    try
                    {
                        if (group.Registration is LegacyShaderRuntimeHost.Registration selected)
                            selected.QuarantinePrepared(failure);
                        else if (group.Registration is LegacyShaderRuntimeHost.CameraSetRegistration ordinary)
                            ordinary.inner?.QuarantineOwnedRoot(failure);
                        else if (group.Registration is LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration retained)
                            retained.FailSource(failure);
                        group.Block(failure.Message);
                    }
                    catch (NotSupportedException error)
                    { if (quarantineFailure == null) quarantineFailure = error; }
                }
            }
            finally { MaintainHeldSuppression(); }
            if (quarantineFailure != null) throw quarantineFailure;
        }

        private bool RequiresSuppression(PreparedRootCompatibilityBinding.Group group)
            => closing || Error != null || !group.Status.Ready;

        private static void SuppressPreparedCameraPublication(PreparedRootCompatibilityBinding.Group group)
        {
            if (group.Registration is LegacyShaderRuntimeHost.Registration prepared && prepared.preparedCohort != null)
                prepared.currentForwardInner?.SuppressPreparedCameraPublications();
        }

        internal void MaintainHeldSuppression()
        {
            if (disposed || !ownershipStarted) return;
            var indices = !closing && Error == null ? maintainedGroupIndices : null;
            int count = indices?.Length ?? binding.Groups.Length;
            for (int index = 0; index < count; index++)
            {
                var group = binding.Groups[indices == null ? index : indices[index]];
                // The host also runs this between child admissions. A group with
                // an unclaimed candidate still needs its prepared visibility state.
                if (!closing && Error == null && group.Candidate != null && group.Registration == null) continue;
                if (RequiresSuppression(group))
                {
                    SuppressPreparedCameraPublication(group);
                    foreach (var renderer in group.Renderers)
                        if (renderer) renderer.forceRenderingOff = true;
                }
            }
        }

        /// <summary>Updates color only through a retained stock child that owns the supplied source material.</summary>
        /// <remarks>The return value identifies whether a child owns the source. The applicable output reports whether that child accepted the update.</remarks>
        public bool TryUpdateOwnedColor(Material source, Color color, out bool applicable)
        {
            foreach (var group in binding.Groups)
                if (group.Registration is LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration stock && stock.OwnsSourceMaterial(source))
                {
                    applicable = stock.CanUpdateOwnedColorSource(source);
                    if (applicable) stock.UpdateOwnedColor(source, color);
                    return true;
                }
            applicable = false; return false;
        }

        /// <summary>Requests retirement and reports the first mapped-material ownership hold.</summary>
        /// <remarks>Keep all borrowed assets alive until disposal and pending cleanup finish.</remarks>
        public void Dispose() { if (!disposed) mutate(CloseAndReport); }

        private void CloseAndReport()
        {
            CloseOwned();
            if (RetirementHoldReason != null && !reportedRetirementHold)
            {
                reportedRetirementHold = true;
                throw new NotSupportedException(EscapedMappedMaterial);
            }
        }

        private bool IsOwnedMappedUse(Renderer renderer, int slot, Material material)
        {
            int source = Array.IndexOf(binding.SourceProjection, renderer);
            if (source >= 0 && slot < binding.SourceProjectionSlots[source].Length
                && ReferenceEquals(binding.SourceProjectionSlots[source][slot], material)) return true;
            // A new camera helper can borrow the same mapped slot while an older
            // instance retires. Follow its exact claim back to a live publication.
            var borrowed = LegacyShaderRuntimeHost.BorrowedMappedSource(renderer, slot, material);
            if (borrowed) renderer = borrowed;
            if (mappedOwners.TryGetValue(renderer, out var peer) && !peer.disposed
                && peer.mappedSlots.TryGetValue(renderer, out var expected) && slot < expected.Length
                && ReferenceEquals(expected[slot], material)) return true;
            return pendingMappedOwners.TryGetValue(renderer, out var pending) && pending.OwnsSuppressedSlot(renderer, slot, material);
        }

        internal static IDisposable RetainPendingMappedPublication(PreparedRootCompatibilityBinding binding)
            => new PendingMappedPublication(binding);

        private sealed class PendingMappedPublication : IDisposable
        {
            private readonly GameObject root;
            private readonly Dictionary<Renderer, Material[]> slots = new Dictionary<Renderer, Material[]>();
            private readonly List<IDisposable> uses = new List<IDisposable>();

            internal PendingMappedPublication(PreparedRootCompatibilityBinding binding)
            {
                root = binding.Root;
                var retained = new HashSet<NativeUrpMaterialMappingReceipt>();
                var actual = new List<Material>();
                try
                {
                    foreach (var group in binding.Groups)
                    {
                        if (group.Mappings == null) continue;
                        foreach (var mapping in group.Mappings)
                            if (retained.Add(mapping)) uses.Add(mapping.RetainInstalledLifetime());
                        foreach (int index in group.Recipe.Indices)
                        {
                            var renderer = binding.Renderers[index];
                            if (!IsSuppressedDescendant(renderer) || mappedOwners.ContainsKey(renderer))
                                throw new NotSupportedException("A pending mapped publication needs its exact suppressed and unregistered Renderer.");
                            var expected = binding.CopyAdmittedMaterials(index);
                            renderer.GetSharedMaterials(actual);
                            binding.RequireMaterialSlotShape(index, actual.Count, expected.Length);
                            for (int slot = 0; slot < actual.Count; slot++)
                                if (!ReferenceEquals(actual[slot], expected[slot]))
                                    throw new NotSupportedException("A pending mapped publication changed an exact admitted Material slot.");
                            slots.Add(renderer, expected);
                            pendingMappedOwners.Add(renderer, this);
                        }
                    }
                }
                catch { Dispose(); throw; }
            }

            private bool IsSuppressedDescendant(Renderer renderer)
                => root && renderer && renderer.forceRenderingOff && renderer.transform.IsChildOf(root.transform);

            internal bool OwnsSuppressedSlot(Renderer renderer, int slot, Material material)
                => IsSuppressedDescendant(renderer) && slots.TryGetValue(renderer, out var expected)
                    && slot < expected.Length && ReferenceEquals(expected[slot], material);

            public void Dispose()
            {
                foreach (var renderer in slots.Keys)
                    if (pendingMappedOwners.TryGetValue(renderer, out var owner) && ReferenceEquals(owner, this))
                        pendingMappedOwners.Remove(renderer);
                slots.Clear();
                foreach (var use in uses) use.Dispose();
                uses.Clear();
            }
        }

        private bool OwnsNativeSpriteCopy(Renderer renderer, int slot, Material material)
        {
            if (slot != 0) return false;
            foreach (var group in binding.Groups)
                if (group.SpritePublication != null && ReferenceEquals(group.SpritePublication.Renderer, renderer)
                    && ReferenceEquals(group.SpritePublication.Copy, material)) return true;
            return false;
        }

        private bool EscapedMappedUseStillPresent()
        {
            if (escapedMappedRenderer)
            {
                escapedMappedRenderer.GetSharedMaterials(scratch);
                for (int slot = 0; slot < scratch.Count; slot++)
                    if (ReferenceEquals(scratch[slot], escapedMappedMaterial)
                        && !IsOwnedMappedUse(escapedMappedRenderer, slot, escapedMappedMaterial)
                        && !OwnsNativeSpriteCopy(escapedMappedRenderer, slot, escapedMappedMaterial)) return true;
            }
            escapedMappedRenderer = null;
            escapedMappedMaterial = null;
            return false;
        }

        internal void CloseOwned()
        {
            if (disposed) return; closing = true;
            // A live witness only proves that retirement is blocked. Audit all owners again before releasing anything.
            if (!ReferenceEquals(escapedMappedRenderer, null) && EscapedMappedUseStillPresent()) return;
            using (binding.Recipe.Bundle.BeginNativeRetirement())
            {
                if (!ownershipStarted) { ReleaseNativeObjects(); disposed = true; return; }
                foreach (var renderer in binding.Renderers) if (renderer) renderer.forceRenderingOff = true;
                binding.Inventory.ValidateMembership(permitDestroyedRenderers: true);
                closeChildren(binding.Groups);
                if (binding.Groups.Any(group => group.Registration != null && (!group.Registration.IsDisposed || group.Registration.HasPendingCleanup))) return;
                var copies = new HashSet<Material>(binding.Groups.Where(group => group.Mappings != null).SelectMany(group => group.Mappings).Select(mapping => mapping.Copy));
                bool hasNativeSpriteCopies = false;
                foreach (var group in binding.Groups)
                    if (group.SpritePublication != null) { copies.Add(group.SpritePublication.Copy); hasNativeSpriteCopies = true; }
                if (copies.Count != 0)
                {
                    foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if (!candidate || !hasNativeSpriteCopies && mappedSlots.ContainsKey(candidate)) continue;
                        candidate.GetSharedMaterials(scratch);
                        for (int slot = 0; slot < scratch.Count; slot++)
                        {
                            var material = scratch[slot];
                            if (!copies.Contains(material) || IsOwnedMappedUse(candidate, slot, material)
                                || OwnsNativeSpriteCopy(candidate, slot, material)) continue;
                            escapedMappedRenderer = candidate;
                            escapedMappedMaterial = material;
                            return;
                        }
                    }
                }
                foreach (var pair in mappedSlots)
                {
                    if (!pair.Key || restored.Contains(pair.Key))
                    {
                        if (mappedOwners.TryGetValue(pair.Key, out var retiredOwner) && ReferenceEquals(retiredOwner, this)) mappedOwners.Remove(pair.Key);
                        continue;
                    }
                    pair.Key.GetSharedMaterials(scratch);
                    int index = Array.IndexOf(binding.Renderers, pair.Key);
                    if (!binding.MatchesRetirementSlotShape(index, scratch.Count, pair.Value.Length))
                        throw new NotSupportedException("Mapped retirement lost its complete owned source array.");
                    var original = scratch.ToArray();
                    for (int slot = 0; slot < original.Length; slot++)
                    {
                        if (!ReferenceEquals(scratch[slot], pair.Value[slot]) && !(scratch[slot] == null && pair.Value[slot] == null))
                            throw new NotSupportedException("Mapped retirement lost an exact source slot.");
                        if (binding.BillboardBodies[index] != null && slot == 1) continue;
                        var receipt = mappedReceipts[pair.Key][slot];
                        if (receipt == null) continue;
                        if (!binding.Recipe.Fallback.TryGetMapping(pair.Value[slot], out var actualReceipt) || !ReferenceEquals(actualReceipt, receipt))
                            throw new NotSupportedException("Mapped retirement lost an exact active source receipt.");
                        if (!receipt.Original || !receipt.OriginalShader || receipt.Original.shader != receipt.OriginalShader)
                            throw new NotSupportedException("Mapped retirement lost its exact borrowed original Material/Shader owner.");
                        original[slot] = receipt.Original;
                    }
                    pair.Key.sharedMaterials = original; restored.Add(pair.Key);
                    if (mappedOwners.TryGetValue(pair.Key, out var owner) && ReferenceEquals(owner, this)) mappedOwners.Remove(pair.Key);
                }
                bool pendingSpriteMaterial = false;
                foreach (var group in binding.Groups)
                {
                    if (group.SpritePublication == null) continue;
                    if (group.SpritePublication.TryRetire(scratch)) group.SpritePublication = null;
                    else pendingSpriteMaterial = true;
                }
                // The authored Shader stays under the original native bundle lease through deferred Material destruction.
                if (pendingSpriteMaterial) return;
                foreach (var group in binding.Groups)
                { group.StableParticle?.Restore(); foreach (var use in group.Uses) use.Dispose(); group.Uses.Clear(); }
                ReleaseNativeObjects();
                disposed = true;
            }
        }
        private void ReleaseNativeObjects()
        {
            nativeObjects?.Dispose();
            nativeObjects = null;
        }
    }
}
