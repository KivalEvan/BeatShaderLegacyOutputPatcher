using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // One native simulation/renderer claim publishes every active slot atomically.
    // Exact source aliases share one private Material and one fenced resource lifetime.
    internal sealed class RetainedStockParticleTrail
    {
        private sealed class ViewUse
        {
            internal RetainedStockCameraView View;
            internal int ThroughFrame = -1;
            internal bool Detached;
        }
        private sealed class MaterialUse
        {
            internal readonly PreparedParticleColorSlot Slot;
            internal Material Copy;
            internal LocalKeyword[] Features = Array.Empty<LocalKeyword>();
            internal bool[] States = Array.Empty<bool>();
            internal Color? OwnedColor;
            internal bool CopyAssociationRetained, NativeCopyRetained;
            internal MaterialUse(PreparedParticleColorSlot slot) { Slot = slot; }
        }
        internal readonly PreparedParticleTrailPlan Plan;
        private readonly LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration owner;
        private readonly List<ViewUse> views = new List<ViewUse>();
        private readonly Material[] published, copies;
        private readonly MaterialUse[] materials;
        private readonly ParticleSystemVertexStream[] bodyStreams;
        private readonly ParticleSystemVertexStream[] trailStreams;
        private readonly List<ParticleSystemVertexStream> currentBodyStreams = new List<ParticleSystemVertexStream>();
        private readonly List<ParticleSystemVertexStream> currentTrailStreams = new List<ParticleSystemVertexStream>();
        private readonly PreviewParticlePropertyBlockGuard blocks;
        private readonly bool originalForceOff, gpuInstancing, trailLighting;
        private readonly ParticleSystemRenderSpace alignment;
        private readonly ParticleSystemTrailMode trailMode;
        private readonly ParticleSystemSortMode sortMode;
        private readonly int sortingOrder;
        private readonly uint renderingMask;
        private readonly int layer;
        private bool retiring, restored, destroyQueued, released, claimed, publishedApplied;
        private int retirementFrame = -1;
        internal Renderer Renderer => Plan.Renderer;
        internal IReadOnlyList<RuntimeBufferPlan> Plans => Plan.Plans;
        internal bool RequiresAuthoredTrailSpi { get; }
        internal int MaterialCount
        {
            get
            {
                if (released) return 0;
                int count = 0;
                foreach (var material in materials) if (material.Copy) count++;
                return count;
            }
        }
        internal bool RequiresDepth
        {
            get
            {
                foreach (var slot in Plan.Slots) if (slot.Inputs.RequiresDepth) return true;
                return false;
            }
        }
        internal bool HasOpaque => HasQueue(false);
        internal bool HasTransparent => HasQueue(true);
        private bool HasQueue(bool transparent)
        {
            foreach (var material in materials)
                if (material.Copy && (material.Copy.renderQueue > 2500) == transparent) return true;
            return false;
        }
        internal bool IsReleased => released;
        internal bool HasLiveResources
        {
            get
            {
                if (!Plan.Renderer || !Plan.System) return false;
                foreach (var material in materials)
                {
                    var use = material.Slot.Inputs.Use;
                    if (!use.Source || !use.Shader.OriginalShader || !use.Shader.PrivateShader || !material.Copy) return false;
                }
                return true;
            }
        }

        internal RetainedStockParticleTrail(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration owner,
            PreparedParticleTrailPlan plan, bool authoredForceOff, Action<RetainedStockParticleTrail> acquired)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner)); Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            plan.ValidateOriginal(); RequireProfile();
            var renderer = plan.Renderer; originalForceOff = authoredForceOff;
            gpuInstancing = renderer.enableGPUInstancing; alignment = renderer.alignment;
            trailMode = plan.System.trails.mode; trailLighting = plan.System.trails.generateLightingData;
            sortMode = renderer.sortMode; sortingOrder = renderer.sortingOrder;
            renderingMask = renderer.renderingLayerMask; layer = renderer.gameObject.layer;
            renderer.GetActiveVertexStreams(currentBodyStreams); bodyStreams = currentBodyStreams.ToArray();
            renderer.GetActiveTrailVertexStreams(currentTrailStreams); trailStreams = currentTrailStreams.ToArray();
            foreach (var slot in plan.Slots)
            {
                RequiresAuthoredTrailSpi |= slot.Inputs.RequiresAuthoredTrailSpi;
                var streams = slot.Inputs.Role == PreparedParticleColorRole.TrailOnly ? trailStreams : bodyStreams;
                if (!streams.Contains(ParticleSystemVertexStream.Position)
                    || slot.Inputs.NativeTrail == null && slot.Inputs.Contract.NativeVertexInputInheritance?.Matches(slot.Inputs.Contract) != true)
                    throw new NotSupportedException("Each native particle color role needs its own original generated Position stream and exact unchanged source vertex-input certificate.");
            }
            published = (Material[])plan.OriginalSlots.Clone();
            materials = plan.Materials.Select(slot => new MaterialUse(slot)).ToArray(); copies = new Material[materials.Length];
            acquired(this);
            foreach (var slot in plan.Slots) published[slot.Slot] = null;
            if (plan.Body != null && plan.Slots[0].Inputs.NativeTrail is { } native)
            {
                var empty = Array.Empty<string>();
                blocks = new PreviewParticlePropertyBlockGuard(
                    new PreviewParticlePropertyBlockGuard.InputNames { Properties = empty, ConstantBuffers = empty, StateProperties = empty }, false,
                    new PreviewParticlePropertyBlockGuard.InputNames { Properties = native.GlobalFields, ConstantBuffers = native.BufferNames, StateProperties = empty });
            }
            else
            {
                var slotContracts = plan.OriginalSlots.Select(_ => Array.Empty<PreviewMonoShaderContract>()).ToArray();
                var aliases = RequiresAuthoredTrailSpi ? new string[slotContracts.Length][] : null;
                foreach (var slot in plan.Slots)
                {
                    slotContracts[slot.Slot] = new[] { slot.Inputs.Contract };
                    if (slot.Inputs.RequiresAuthoredTrailSpi) aliases[slot.Slot] = slot.Inputs.OverrideBuffers;
                }
                blocks = new PreviewParticlePropertyBlockGuard(slotContracts, slotBufferAliases: aliases);
            }
            try
            {
                blocks.Validate(renderer);
                foreach (var material in materials)
                {
                    var slot = material.Slot;
                    if (slot.CopyAssociation != null) { slot.CopyAssociation.Retain(); material.CopyAssociationRetained = true; }
                    if (slot.NativeCopyAssociation != null) { slot.NativeCopyAssociation.Retain(); material.NativeCopyRetained = true; }
                }
                LegacyShaderRuntimeHost.ClaimRetainedStockParticle(renderer, owner); claimed = true;
                for (int index = 0; index < materials.Length; index++) CreateMaterial(materials[index], index);
                for (int slot = 0; slot < published.Length; slot++)
                    if (plan.MaterialIndices[slot] >= 0) published[slot] = copies[plan.MaterialIndices[slot]];
                renderer.forceRenderingOff = true;
                renderer.sharedMaterials = published; publishedApplied = true;
                plan.ValidatePublication(published);
                if (plan.HasTrail && (renderer.sharedMaterial != published[0] || renderer.trailMaterial != published[1]))
                    throw new NotSupportedException("Unity did not preserve the exact body0 and owned trail1 publication.");
            }
            catch
            {
                if (renderer && plan.MatchesPublication(renderer.sharedMaterials, published)) publishedApplied = true;
                Gate();
                // The caller acquired this cleanup owner before native allocation. Its
                // ordinary failed-registration rollback retires every partial resource.
                throw;
            }
        }
        private void CreateMaterial(MaterialUse material, int index)
        {
            var inputs = material.Slot.Inputs; var source = inputs.Use.Source; var shader = inputs.Use.Shader;
            var copy = new Material(source);
            material.Copy = copy; copies[index] = copy; copy.hideFlags = HideFlags.HideAndDontSave;
            foreach (string keyword in shader.PreparedShader.CasterOnlyKeywords)
                if (shader.IsProjectedOutKeyword(keyword)) copy.DisableKeyword(keyword);
            copy.shader = shader.PrivateShader;
            // A trail in None mode has no object draw. Retain the authored Material
            // and disable its instancing request only on the proved trail copy.
            if (shader.PreparedShader.PlayerTrailRole != null) copy.enableInstancing = false;
            foreach (var keyword in copy.shader.keywordSpace.keywords)
                if (source.IsKeywordEnabled(keyword.name)) copy.EnableKeyword(keyword.name); else copy.DisableKeyword(keyword.name);
            copy.renderQueue = source.renderQueue;
            copy.SetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag,
                source.GetShaderPassEnabled(shader.PreparedShader.SourceLightMode));
            copy.SetShaderPassEnabled(copy.GetPassName(0), source.GetShaderPassEnabled(source.GetPassName(0)));
            if (shader.PreparedShader.RequiresCompatibilityKeyword) copy.EnableKeyword(SupportContract.Keyword);
            if (inputs.RequiresAuthoredTrailSpi) copy.EnableKeyword(NativeAuthoredSoleCameraProof.StereoKeyword);
            else if (shader.PreparedShader.RequiresStereoSelector)
                throw new NotSupportedException("This particle role does not force a per-Material camera mode; use its separate native camera owner.");
            shader.ValidateMaterialCopy(source, copy);
            if (inputs.NativeTrail != null) return;
            var states = inputs.Contract.MaterialPassSelection.States
                .Where(pair => !shader.IsOwnedCameraKeyword(pair.Key) && !shader.IsProjectedOutKeyword(pair.Key)).ToArray();
            material.Features = states.Select(pair => copy.shader.keywordSpace.FindKeyword(pair.Key)).ToArray();
            material.States = states.Select(pair => pair.Value).ToArray();
            if (material.Features.Any(feature => !feature.isValid))
                throw new NotSupportedException("The private particle color role lost a source feature declaration.");
        }
        internal void Attach(RetainedStockCameraView view)
        {
            if (retiring || released || view == null || !ReferenceEquals(view.Set, owner.Set)
                || FindView(view) != null) throw new InvalidOperationException("Attach each live particle view once before retirement.");
            views.Add(new ViewUse { View = view });
        }
        internal void Detach(RetainedStockCameraView view)
        {
            var use = FindView(view);
            if (use == null || use.Detached) return;
            Gate(); use.ThroughFrame = Math.Max(use.ThroughFrame, Math.Max(Time.frameCount, view.Feature.LastReferencedFrame)); use.Detached = true;
        }
        internal void BeforeCull(RetainedStockCameraView view)
        {
            if (retiring || released) return;
            var use = FindView(view);
            if (use == null || use.Detached) throw new NotSupportedException("Particle pre-cull has no attached actual view owner.");
            try { ValidateLive(); }
            catch (Exception failure) when (!(failure is OutOfMemoryException) && !(failure is AccessViolationException))
            { owner.FailSource(failure); throw; }
            use.ThroughFrame = Math.Max(use.ThroughFrame, Time.frameCount);
            owner.LastReferencedFrame = Math.Max(owner.LastReferencedFrame, Time.frameCount);
            Plan.Renderer.forceRenderingOff = originalForceOff || RequiresAuthoredTrailSpi && !view.Camera.stereoEnabled;
        }
        internal void ValidateFrame(RetainedStockCameraView view)
        {
            var use = FindView(view);
            if (retiring || released || use == null || use.Detached || use.ThroughFrame != Time.frameCount)
                throw new NotSupportedException("Particle draw lost its actual pre-cull camera/frame owner.");
            if (RequiresAuthoredTrailSpi && !view.Camera.stereoEnabled && !Plan.Renderer.forceRenderingOff)
                throw new NotSupportedException("The SPI-only native-authored trail lost its MONO draw gate.");
            ValidateLive();
        }
        private ViewUse FindView(RetainedStockCameraView view)
        {
            for (int index = 0; index < views.Count; index++)
                if (ReferenceEquals(views[index].View, view)) return views[index];
            return null;
        }
        internal void Gate() { if (!released && Plan.Renderer) Plan.Renderer.forceRenderingOff = true; }
        internal void ValidateLive()
        {
            Plan.ValidatePublication(published);
            if (owner.ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics) RequireProfile();
            var renderer = Plan.Renderer;
            if (renderer.shadowCastingMode != ShadowCastingMode.Off || renderer.receiveShadows)
                throw new NotSupportedException("The particle color role acquired new shadow demand; retire before drawing.");
            if (renderer.enableGPUInstancing != gpuInstancing || renderer.alignment != alignment
                || Plan.System.trails.mode != trailMode || Plan.System.trails.generateLightingData != trailLighting
                || (renderer.renderingLayerMask & ~owner.Set.RenderingLayerBit) != (renderingMask & ~owner.Set.RenderingLayerBit) || renderer.gameObject.layer != layer)
                throw new NotSupportedException("Native particle publication changed its exact source geometry recipe.");
            if (Plan.HasBody)
            {
                if (renderer.sortMode != sortMode || renderer.sortingOrder != sortingOrder)
                    throw new NotSupportedException("Native particle body0 changed its admitted native sorting; retire before drawing.");
                renderer.GetActiveVertexStreams(currentBodyStreams);
                if (!SameStreams(currentBodyStreams, bodyStreams))
                    throw new NotSupportedException("The native particle body stream recipe changed; retire before drawing.");
            }
            renderer.GetActiveTrailVertexStreams(currentTrailStreams);
            if (!SameStreams(currentTrailStreams, trailStreams))
                throw new NotSupportedException("The native particle trail stream recipe changed; retire before drawing.");
            foreach (var material in materials) ValidateMaterial(material);
            blocks.Validate(renderer);
        }
        private void ValidateMaterial(MaterialUse material)
        {
            var slot = material.Slot; var inputs = slot.Inputs; var copy = material.Copy;
            slot.CopyAssociation?.ValidateLive(); inputs.ValidateLive();
            if (!copy || copy.shader != inputs.Use.Shader.PrivateShader || copy.enableInstancing
                || copy.renderQueue != inputs.Use.Source.renderQueue
                || inputs.Use.Shader.PreparedShader.RequiresCompatibilityKeyword && !copy.IsKeywordEnabled(SupportContract.Keyword)
                || copy.IsKeywordEnabled("INSTANCING_ON") || copy.IsKeywordEnabled("PROCEDURAL_INSTANCING_ON")
                || copy.IsKeywordEnabled("DOTS_INSTANCING_ON") || copy.IsKeywordEnabled("UNITY_SINGLE_PASS_STEREO")
                || copy.IsKeywordEnabled("STEREO_MULTIVIEW_ON")
                || copy.IsKeywordEnabled(NativeAuthoredSoleCameraProof.StereoKeyword) != inputs.RequiresAuthoredTrailSpi)
                throw new NotSupportedException("Native particle publication changed its exact private Material recipe.");
            for (int index = 0; index < material.Features.Length; index++)
            {
                var feature = material.Features[index];
                bool effective = feature.isOverridable && Shader.IsKeywordEnabled(feature.name) || copy.IsKeywordEnabled(feature);
                if (effective != material.States[index]) throw new NotSupportedException("The private particle color role changed its selected feature cohort.");
            }
            foreach (string bank in inputs.OverrideBuffers)
                if (!copy.GetConstantBuffer(bank).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("A particle private Material override hides the actual camera-global alias.");
            if (owner.ValidationPolicy == PreparedShaderValidationPolicy.ContinuousDiagnostics)
            {
                slot.CopyAssociation?.Validate(); slot.NativeCopyAssociation?.Validate();
                if (inputs.RequiresAuthoredTrailSpi) inputs.Use.Validate();
                inputs.Use.Shader.ValidateMaterialCopy(inputs.Use.Source, copy, material.OwnedColor);
            }
        }
        private static bool SameStreams(List<ParticleSystemVertexStream> current, ParticleSystemVertexStream[] expected)
        {
            if (current.Count != expected.Length) return false;
            for (int index = 0; index < expected.Length; index++) if (current[index] != expected[index]) return false;
            return true;
        }
        private void RequireProfile()
        {
            var renderer = Plan.Renderer; var particle = Plan.System;
            var expected = publishedApplied ? published : Plan.OriginalSlots;
            Plan.ValidatePublication(expected);
            if (Plan.DrawingPair != null)
            {
                PreviewMonoShaderRegistration.ValidateRetainedStockParticleBodyAndTrail(renderer, particle, expected,
                    Plan.Slots[0].Inputs.Contract, Plan.Slots[1].Inputs.Contract);
                return;
            }
            if (Plan.DrawingBody != null)
            {
                PreviewMonoShaderRegistration.ValidateRetainedStockParticleBody(renderer, particle, expected, Plan.Slots[0].Inputs.Contract);
                return;
            }
            if (renderer.isPartOfStaticBatch || renderer.gameObject.isStatic || renderer.GetComponentInParent<LODGroup>()
                || renderer.GetComponentInParent<SortingGroup>() || renderer.sortMode != ParticleSystemSortMode.None
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0
                || renderer.shadowCastingMode != ShadowCastingMode.Off || renderer.receiveShadows)
                throw new NotSupportedException("Prepared particle trail retains native None-mode geometry without batching, LOD, extra sorting, lightmaps or shadow demand.");
        }
        internal bool TryGetMaterialUse(Material copy, out RetainedStockMaterialUse use)
        {
            if (!released)
                foreach (var material in materials)
                    if (material.Copy && ReferenceEquals(copy, material.Copy)) { use = material.Slot.Inputs.Use; return true; }
            use = null; return false;
        }
        internal void ApplyOwnedColor(RetainedStockMaterialUse use, Color requested)
        {
            if (retiring || released) return;
            foreach (var material in materials)
            {
                if (use.Source != material.Slot.Inputs.Use.Source) continue;
                var copy = material.Copy;
                if (!copy || copy.shader != material.Slot.Inputs.Use.Shader.PrivateShader)
                    throw new NotSupportedException("The owned particle tint target lost its stable private Material identity.");
                copy.SetColor(RetainedStockMaterialUse.ColorPropertyId, requested);
                material.OwnedColor = copy.GetColor(RetainedStockMaterialUse.ColorPropertyId);
            }
        }
        internal void BeginRetirement()
        {
            if (retiring) return;
            retiring = true; retirementFrame = Time.frameCount; Gate();
            foreach (var use in views)
            { use.Detached = true; use.ThroughFrame = Math.Max(use.ThroughFrame, Math.Max(Time.frameCount, use.View.Feature.LastReferencedFrame)); }
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (!retiring || Time.frameCount <= retirementFrame
                || views.Any(use => use.View.IsInCameraScope || use.View.Feature.HasOpenNativeLease
                    || use.View.Feature.HasPendingGpuWorkThroughFrame(use.ThroughFrame))) return false;
            if (!restored)
            {
                if (Plan.Renderer && publishedApplied)
                {
                    var current = Plan.Renderer.sharedMaterials;
                    if (Plan.MatchesPublication(current, published))
                    {
                        var restoredSlots = Plan.DrawingBody != null && current.Length == 1 && Plan.OriginalSlots.Length == 2
                            ? new[] { Plan.OriginalSlots[0] } : Plan.OriginalSlots;
                        Plan.Renderer.sharedMaterials = restoredSlots;
                        if (!Plan.MatchesPublication(Plan.Renderer.sharedMaterials, Plan.OriginalSlots))
                            throw new NotSupportedException("Native particle restoration did not preserve its complete original array.");
                    }
                    else if (current.Any(material => copies.Any(copy => !ReferenceEquals(copy, null) && ReferenceEquals(material, copy))))
                        throw new NotSupportedException("Particle retirement preserves a caller replacement that still references a private Material; detach those private references before cleanup can continue.");
                    Plan.Renderer.forceRenderingOff = true;
                }
                restored = true;
            }
            if (!destroyQueued)
            {
                owner.Plan.RequireRendererGroupMaterialRetirement(copies);
                foreach (var copy in copies) if (copy) owner.Set.DestroyOwnedObject(copy);
                destroyQueued = true; return false;
            }
            foreach (var copy in copies) if (copy) return false;
            if (Plan.Renderer && Plan.Renderer.forceRenderingOff) Plan.Renderer.forceRenderingOff = originalForceOff;
            if (claimed) { LegacyShaderRuntimeHost.ReleaseRetainedStockParticle(Plan.Renderer, owner); claimed = false; }
            foreach (var material in materials)
            {
                if (material.CopyAssociationRetained) { material.Slot.CopyAssociation.Release(); material.CopyAssociationRetained = false; }
                if (material.NativeCopyRetained) { material.Slot.NativeCopyAssociation.Release(); material.NativeCopyRetained = false; }
            }
            views.Clear(); released = true; return true;
        }
    }
}
