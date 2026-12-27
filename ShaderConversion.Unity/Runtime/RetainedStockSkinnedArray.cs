using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed class RetainedStockSkinnedPlan
    {
        internal readonly OwnedRootShaderScope Scope;
        internal readonly SkinnedMeshRenderer Renderer;
        internal readonly Mesh Mesh;
        internal readonly Material[] Materials;
        internal readonly PreparedRetainedSkinnedInputs[] Inputs;
        internal RetainedStockSkinnedPlan(OwnedRootShaderScope scope, SkinnedMeshRenderer renderer,
            IReadOnlyDictionary<Material, RetainedStockMaterialUse> uses, Dictionary<Material, PreparedRetainedSkinnedInputs> inputs, byte[] archive, bool requireScene)
        {
            Scope = scope; Renderer = renderer; Mesh = renderer.sharedMesh;
            PreviewMonoShaderRegistration.ValidateSkinnedProfile(renderer, Mesh);
            if (requireScene && !renderer.gameObject.scene.IsValid())
                throw new NotSupportedException("Retained skinned publication needs the actual original scene Renderer.");
            Materials = renderer.sharedMaterials;
            if (Materials.Length < Mesh.subMeshCount || Materials.Any(material => !material || !material.shader || material.enableInstancing))
                throw new NotSupportedException("Retained skinned input needs its complete non-null non-instanced native array, including every overlay.");
            Inputs = new PreparedRetainedSkinnedInputs[Materials.Length];
            for (int slot = 0; slot < Materials.Length; slot++)
            {
                var material = Materials[slot];
                if (!inputs.TryGetValue(material, out var input))
                    inputs.Add(material, input = PreparedRetainedSkinnedInputs.Read(archive, uses[material]));
                Inputs[slot] = input;
                if (input.Capture != null) PreparedRetainedSkinnedCapturePublication.RequireSource(this, slot);
            }
        }
    }

    // Only complete Material arrays are published. The caller's original SMR,
    // sharedMesh, animation, live bone transforms and blend weights stay native-owned.
    internal sealed class RetainedStockSkinnedArray : IOwnedMaterialArrayPublication
    {
        internal sealed class ViewUse
        {
            internal readonly RetainedStockCameraView View;
            internal readonly Material[] Copies, OriginalProbes, PrivateProbes;
            internal readonly OwnedShaderSelection[] Selections;
            internal readonly Color?[] Colors;
            internal readonly PreviewMonoBindings[] CaptureSlots;
            internal readonly List<PreviewMonoBindings> Captures = new List<PreviewMonoBindings>();
            internal int ThroughFrame = -1;
            internal bool Detached, DestructionQueued, Released;
            internal ViewUse(RetainedStockCameraView view, int count)
            { View = view; Copies = new Material[count]; OriginalProbes = new Material[count]; PrivateProbes = new Material[count]; Selections = new OwnedShaderSelection[count]; Colors = new Color?[count]; CaptureSlots = new PreviewMonoBindings[count]; }
        }
        private readonly LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration owner;
        internal readonly RetainedStockSkinnedPlan Plan;
        internal readonly SkinnedMeshRenderer Renderer;
        private readonly Transform rootBone;
        internal bool RequiresSceneLightSnapshot => !authoredForceOff && shadow.RequiresStockLightSnapshot;
        private readonly Transform[] bones;
        private readonly bool[] liveBones;
        private readonly bool rootBoneWasLive, updateWhenOffscreen, motion, enabled, authoredForceOff, occlusion;
        private readonly MotionVectorGenerationMode motionMode;
        private readonly SkinQuality quality;
        private readonly Cloth cloth;
        private readonly int layer, vertexCount, blendShapeCount;
        private readonly uint mask;
        private readonly ShadowCastingMode casting;
        private readonly bool receives;
        private readonly LightProbeUsage probes;
        private readonly ReflectionProbeUsage reflections;
        private readonly Transform anchor;
        private readonly GameObject proxy;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor[] submeshes;
        private readonly IndexFormat indexFormat;
        private readonly Shader[] originalShaders;
        private readonly RetainedCameraShadowGuard shadow;
        internal IReadOnlyDictionary<string, object> StockNoShadowEvidence => shadow.StockNoShadowEvidence;
        private readonly List<ViewUse> views = new List<ViewUse>();
        private readonly List<Material> scratch = new List<Material>();
        private ViewUse active;
        private bool bound, retiring, released, claimed;
        private int beforeCullFrame = -1, retirementFrame = -1;
        public GameObject SourceRoot => Plan.Scope.Root;
        public Renderer SourceRenderer => Renderer;
        internal bool HasLiveResources => !released && Renderer && Plan.Mesh;
        internal bool IsReleased => released;
        internal int MaterialCount => views.Where(view => !view.Released).Sum(view => view.Copies.Count(material => material));

        internal RetainedStockSkinnedArray(LegacyShaderRuntimeHost.RetainedStockCameraSetRegistration owner,
            RetainedStockSkinnedPlan plan, bool authoredForceOff, uint? authoredMask, Action<RetainedStockSkinnedArray> acquired)
        {
            this.owner = owner; Plan = plan; Renderer = plan.Renderer; this.authoredForceOff = authoredForceOff;
            rootBone = Renderer.rootBone; rootBoneWasLive = rootBone; bones = Renderer.bones; liveBones = bones.Select(bone => (bool)bone).ToArray();
            quality = Renderer.quality; updateWhenOffscreen = Renderer.updateWhenOffscreen; motion = Renderer.skinnedMotionVectors;
            enabled = Renderer.enabled; cloth = Renderer.GetComponent<Cloth>(); layer = Renderer.gameObject.layer; mask = authoredMask ?? Renderer.renderingLayerMask;
            if ((mask & ~owner.Set.RenderingLayerBit) != (Renderer.renderingLayerMask & ~owner.Set.RenderingLayerBit))
                throw new NotSupportedException("A pre-staging skinned native mask may differ only in the caller-owned reserved bit.");
            occlusion = Renderer.allowOcclusionWhenDynamic; motionMode = Renderer.motionVectorGenerationMode;
            casting = Renderer.shadowCastingMode; receives = Renderer.receiveShadows; probes = Renderer.lightProbeUsage;
            reflections = Renderer.reflectionProbeUsage; anchor = Renderer.probeAnchor; proxy = Renderer.lightProbeProxyVolumeOverride;
            vertexCount = plan.Mesh.vertexCount; blendShapeCount = plan.Mesh.blendShapeCount; indexFormat = plan.Mesh.indexFormat;
            attributes = plan.Mesh.GetVertexAttributes(); submeshes = Enumerable.Range(0, plan.Mesh.subMeshCount).Select(plan.Mesh.GetSubMesh).ToArray();
            originalShaders = plan.Materials.Select(material => material.shader).ToArray(); shadow = new RetainedCameraShadowGuard(Renderer);
            if (casting != ShadowCastingMode.Off || receives)
                shadow.BindStockNoShadow(new RetainedStockNoShadowArray(Renderer, plan.Materials, owner.Plan));
            acquired(this);
            Plan.Scope.BindNativeMaterialPublication(this); bound = true;
            LegacyShaderRuntimeHost.ClaimRetainedStockSkinned(this, owner); claimed = true;
            Gate(); ValidateGeometry(); ValidateArray();
        }
        internal ViewUse Attach(RetainedStockCameraView view)
        {
            if (retiring || released || view == null || !ReferenceEquals(view.Set, owner.Set) || Find(view) != null)
                throw new NotSupportedException("Attach each admitted skinned view exactly once.");
            var use = new ViewUse(view, Plan.Materials.Length); views.Add(use);
            try
            {
                for (int slot = 0; slot < use.Copies.Length; slot++)
                {
                    var input = Plan.Inputs[slot]; input.ValidateLive();
                    var source = Plan.Materials[slot]; var shader = input.Use.Shader;
                    if (input.Capture != null)
                    {
                        var publication = new PreparedRetainedSkinnedCapturePublication(Plan, slot, this, use);
                        var selected = PreparedNamedCaptureSlot.BindRetainedSkinnedView(Plan.Scope, Plan, slot, input.Capture, publication);
                        var binding = new PreviewMonoBindings(source, selected.Contracts[0], true, value => use.Captures.Add(value),
                            nativeRendererCaptureDraw: true, nativeStaticRendererDraw: true);
                        use.Copies[slot] = binding.Copy; use.CaptureSlots[slot] = binding;
                        binding.Copy.SetShaderPassEnabled(binding.Copy.GetPassName(0), source.GetShaderPassEnabled(binding.Copy.GetPassName(0)));
                        publication.Seal(binding.Copy);
                        if (owner.TryGetOwnedColor(source, out var captureColor)) binding.ApplyRetainedStockColor(captureColor);
                        continue;
                    }
                    var copy = use.Copies[slot] = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                    if (input.HasAuthoredPrimary)
                        foreach (var keyword in shader.OriginalShader.keywordSpace.keywords)
                            if (shader.IsProjectedOutKeyword(keyword.name)) copy.DisableKeyword(keyword.name);
                    copy.shader = shader.PrivateShader;
                    foreach (var keyword in copy.shader.keywordSpace.keywords)
                        if (source.IsKeywordEnabled(keyword.name)) copy.EnableKeyword(keyword.name); else copy.DisableKeyword(keyword.name);
                    copy.renderQueue = source.renderQueue;
                    copy.SetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag, source.GetShaderPassEnabled(shader.PreparedShader.SourceLightMode));
                    copy.SetShaderPassEnabled(copy.GetPassName(0), source.GetShaderPassEnabled(source.GetPassName(0)));
                    if (shader.PreparedShader.RequiresCompatibilityKeyword) copy.EnableKeyword(SupportContract.Keyword);
                    if (input.HasAuthoredPrimary)
                    {
                        var originalProbe = use.OriginalProbes[slot] = new Material(shader.OriginalShader) { hideFlags = HideFlags.HideAndDontSave };
                        var privateProbe = use.PrivateProbes[slot] = new Material(shader.PrivateShader) { hideFlags = HideFlags.HideAndDontSave };
                        foreach (var keyword in shader.OriginalShader.keywordSpace.keywords)
                            if (source.IsKeywordEnabled(keyword.name)) originalProbe.EnableKeyword(keyword.name); else originalProbe.DisableKeyword(keyword.name);
                        foreach (var keyword in shader.PrivateShader.keywordSpace.keywords)
                            if (copy.IsKeywordEnabled(keyword.name)) privateProbe.EnableKeyword(keyword.name); else privateProbe.DisableKeyword(keyword.name);
                        input.ValidateRetainedProbes(originalProbe, privateProbe);
                    }
                    else if (!input.IsServiceFree)
                    {
                        var selection = use.Selections[slot] = OwnedShaderSelection.CreateRetainedStockStereo(copy, input.Use, view.Camera, owner.Set.DestroyOwnedObject);
                        use.OriginalProbes[slot] = selection.StockOriginalProbe; use.PrivateProbes[slot] = selection.StockPrivateProbe;
                    }
                    if (owner.TryGetOwnedColor(source, out var color)) copy.SetColor(RetainedStockMaterialUse.ColorPropertyId, color);
                    if (input.Use.CanUseOwnedColorInput()) use.Colors[slot] = copy.GetColor(RetainedStockMaterialUse.ColorPropertyId);
                    input.ValidateCopy(copy);
                }
                ValidateViewStructure(use);
                foreach (var selection in use.Selections) selection?.ApproveRetainedStockStereo(owner.ValidationPolicy);
                foreach (var binding in use.Captures)
                {
                    var validation = binding.Contract.PreparedNamedCaptureSlot.Validation;
                    binding.SetPreparedValidationState(validation); validation.Approve(owner.ValidationPolicy);
                }
                return use;
            }
            catch { use.Detached = true; Gate(); throw; }
        }
        private ViewUse Find(RetainedStockCameraView view)
        { foreach (var use in views) if (ReferenceEquals(use.View, view)) return use; return null; }
        internal bool HasOutstandingView(RetainedStockCameraView view)
        { var use = Find(view); return use != null && !use.Released; }
        internal IEnumerable<RuntimeBufferPlan> Plans => Plan.Inputs.SelectMany(input => input.Plans);
        internal IEnumerable<PreviewMonoBindings> CaptureBindings(RetainedStockCameraView view)
        { var use = Find(view); return use == null || use.Detached || use.Released ? Enumerable.Empty<PreviewMonoBindings>() : use.Captures; }
        internal void RequireCaptureSource(ViewUse use, int slot, Material copy, bool requireActive)
        {
            if (retiring || released || use == null || use.Detached || use.Released || !Renderer || Renderer.sharedMesh != Plan.Mesh
                || slot < 0 || slot >= Plan.Materials.Length || Plan.Inputs[slot].Capture == null
                || copy && use.Copies[slot] != copy || active != null && !ReferenceEquals(active, use)
                || requireActive && (!ReferenceEquals(active, use) || beforeCullFrame != Time.frameCount))
                throw new NotSupportedException("Skinned capture lost its exact live complete-array view or current native camera scope.");
        }

        internal bool HasQueue(RetainedStockCameraView view, bool transparent)
        {
            var use = Find(view); return use != null && !use.Detached && !use.Released
                && Plan.Inputs.Any(input => input.IsTransparent == transparent);
        }
        internal void Detach(RetainedStockCameraView view)
        {
            var use = Find(view); if (use == null || use.Detached) return;
            Gate(); use.ThroughFrame = Math.Max(use.ThroughFrame, Math.Max(Time.frameCount, view.Feature.LastReferencedFrame)); use.Detached = true;
        }
        internal void BeforeCull(RetainedStockCameraView view, SceneLightSnapshot lights)
        {
            if (retiring || released)
                throw new NotSupportedException("The original skinned publication is held or retiring.");
            var use = Find(view);
            if (use == null || use.Detached || use.Released) throw new NotSupportedException("Skinned culling lacks its exact admitted per-view array.");
            if (active != null) throw new NotSupportedException("An earlier skinned array scope has not restored its original array.");
            foreach (var prior in views)
                if (prior.View.Feature.HasOpenNativeLease || prior.View.IsInCameraScope && !ReferenceEquals(prior.View, view))
                    throw new NotSupportedException("Another relevant skinned camera/native scope remains open; keep every array gated.");
            RequireLiveGeometry(); ValidateArray(); ValidateViewBeforeCull(use);
            if (!authoredForceOff) shadow.BeforeCullStockAttributed(view.Camera, lights);
            Renderer.forceRenderingOff = true;
            // Retain the exact pending owner if Unity throws around publication;
            // EndCamera can distinguish either original or completed array state.
            active = use; Renderer.sharedMaterials = use.Copies;
            ValidateArray(); beforeCullFrame = Time.frameCount;
            use.ThroughFrame = Math.Max(use.ThroughFrame, Time.frameCount);
            Renderer.forceRenderingOff = authoredForceOff;
        }
        internal void ValidateFrame(RetainedStockCameraView view, UniversalLightData lights)
        {
            if (retiring || !ReferenceEquals(active?.View, view) || beforeCullFrame != Time.frameCount)
                throw new NotSupportedException("Skinned frame lost its exact active view/array pre-cull receipt.");
            RequireLiveGeometry(); ValidateArray();
            if (!authoredForceOff) shadow.ValidateFrame(view.Camera, lights);
        }
        internal void ValidateRaster(RetainedStockCameraView view, bool stereo, bool transparent)
        {
            if (!ReferenceEquals(active?.View, view) || beforeCullFrame != Time.frameCount)
                throw new NotSupportedException("Skinned raster cannot draw another view's Material array.");
            RequireLiveGeometry(); ValidateArray(); ValidateViewRaster(active, stereo, transparent);
        }
        private void ValidateViewBeforeCull(ViewUse view)
        {
            for (int slot = 0; slot < view.Copies.Length; slot++)
            {
                var input = Plan.Inputs[slot];
                input.ValidateSelection(); input.RequireCopyIdentity(view.Copies[slot]);
                if (view.CaptureSlots[slot] is PreviewMonoBindings capture) capture.ValidateRetainedCaptureLive();
                else if (input.HasAuthoredPrimary) input.ValidateRetainedProbeIdentity(view.OriginalProbes[slot], view.PrivateProbes[slot]);
                else if (!input.IsServiceFree) view.Selections[slot].Validate(view.View.Camera);
            }
        }
        private void ValidateViewRaster(ViewUse view, bool stereo, bool transparent)
        {
            for (int slot = 0; slot < view.Copies.Length; slot++)
            {
                var input = Plan.Inputs[slot];
                if (input.IsTransparent != transparent) continue;
                input.ValidateLive(); input.ValidateCopy(view.Copies[slot]);
                if (view.CaptureSlots[slot] is PreviewMonoBindings capture) capture.ValidateRetainedCaptureLive();
                else if (input.HasAuthoredPrimary) input.ValidateRetainedProbeIdentity(view.OriginalProbes[slot], view.PrivateProbes[slot]);
                else if (!input.IsServiceFree) view.Selections[slot].Validate(view.View.Camera, stereo);
            }
        }
        private void ValidateViewStructure(ViewUse view)
        {
            for (int slot = 0; slot < view.Copies.Length; slot++)
            {
                var copy = view.Copies[slot]; var input = Plan.Inputs[slot];
                if (view.CaptureSlots[slot] is PreviewMonoBindings capture)
                { capture.Contract.PreparedNamedCaptureSlot.RetainedPublication.ValidateCopy(copy); continue; }
                if (copy.GetShaderPassEnabled(PreparedRetainedStockCameraShader.ColorPassTag)
                        != input.Use.Source.GetShaderPassEnabled(input.Use.Shader.PreparedShader.SourceLightMode)
                    || copy.GetShaderPassEnabled(copy.GetPassName(0)) != input.Use.Source.GetShaderPassEnabled(input.Use.Source.GetPassName(0))
                    || view.Colors[slot].HasValue && !copy.GetColor(RetainedStockMaterialUse.ColorPropertyId).Equals(view.Colors[slot].Value))
                    throw new NotSupportedException("Skinned private pass/tint state changed outside its exact publication owner.");
                input.Use.Shader.ValidateMaterialCopy(input.Use.Source, copy, view.Colors[slot]);
            }
        }
        internal void Gate() { if (Renderer) Renderer.forceRenderingOff = true; }
        internal void EndCamera(RetainedStockCameraView view)
        {
            Gate();
            if (active == null || !ReferenceEquals(active.View, view)) return;
            RestoreOriginalArray(false);
        }
        internal void RestoreOutsideScope(bool ready)
        {
            if (released || retiring || !ready) { Gate(); return; }
            if (active != null) { Gate(); throw new NotSupportedException("An unfinished skinned array scope cannot restore outside-camera visibility."); }
            ValidateArray(); if (Renderer) Renderer.forceRenderingOff = authoredForceOff;
        }
        internal void Maintain(RetainedStockCameraView view, bool outsideReady)
        {
            if (retiring || view == null && !outsideReady || view != null && (!ReferenceEquals(active?.View, view) || view.IsHeld)) Gate();
            else if (view == null) RestoreOutsideScope(true);
        }
        private void RestoreOriginalArray(bool retirement)
        {
            if (active == null) return;
            if (!Renderer) { active = null; return; }
            Renderer.GetSharedMaterials(scratch);
            if (Same(scratch, active.Copies)) Renderer.sharedMaterials = Plan.Materials;
            else if (!Same(scratch, Plan.Materials))
            {
                if (active.Copies.Any(copy => copy && scratch.Contains(copy)))
                    throw new NotSupportedException("A caller replacement still references a private skinned Material; preserve it and retain quarantine until removed.");
                active = null;
                if (!retirement) throw new NotSupportedException("A caller replaced the active skinned array; preserve the replacement and hold this view.");
                return;
            }
            active = null;
        }
        private void RequireLiveGeometry()
        {
            if (!SourceRoot || !Renderer || !Plan.Mesh || Renderer.sharedMesh != Plan.Mesh || rootBoneWasLive && !rootBone)
                throw new NotSupportedException("An original skinned root, Renderer, Mesh or root bone was destroyed or its Mesh replaced before retirement.");
            for (int index = 0; index < bones.Length; index++)
                if (liveBones[index] && !bones[index]) throw new NotSupportedException("An original live skinned bone was destroyed before retirement.");
            if (!ReferenceEquals(cloth, null) && !cloth)
                throw new NotSupportedException("The original native cloth owner was destroyed before retirement.");
        }
        private void ValidateGeometry()
        {
            var mesh = Plan.Mesh;
            PreviewMonoShaderRegistration.ValidateSkinnedProfile(Renderer, mesh);
            if (!SourceRoot || !Renderer.gameObject.scene.IsValid() || !Renderer.transform.IsChildOf(SourceRoot.transform) || Renderer.sharedMesh != mesh
                || mesh.vertexCount != vertexCount || mesh.blendShapeCount != blendShapeCount || mesh.indexFormat != indexFormat
                || mesh.subMeshCount != submeshes.Length || mesh.vertexAttributeCount != attributes.Length
                || Renderer.rootBone != rootBone || rootBoneWasLive && !rootBone || !Renderer.bones.SequenceEqual(bones)
                || Renderer.quality != quality || Renderer.updateWhenOffscreen != updateWhenOffscreen || Renderer.skinnedMotionVectors != motion
                || Renderer.enabled != enabled || Renderer.GetComponent<Cloth>() != cloth || Renderer.gameObject.layer != layer
                || Renderer.allowOcclusionWhenDynamic != occlusion || Renderer.motionVectorGenerationMode != motionMode
                || (Renderer.renderingLayerMask & ~owner.Set.RenderingLayerBit) != (mask & ~owner.Set.RenderingLayerBit)
                || Renderer.shadowCastingMode != casting || Renderer.receiveShadows != receives || Renderer.lightProbeUsage != probes
                || Renderer.reflectionProbeUsage != reflections || Renderer.probeAnchor != anchor || Renderer.lightProbeProxyVolumeOverride != proxy)
                throw new NotSupportedException("The original skinned deformation owner, mesh, bones, flags or layout changed; retire and re-admit.");
            for (int index = 0; index < bones.Length; index++)
                if (liveBones[index] && !bones[index]) throw new NotSupportedException("An original live skinned bone was destroyed before retirement.");
            foreach (var attribute in attributes)
                if (!mesh.HasVertexAttribute(attribute.attribute) || mesh.GetVertexAttributeFormat(attribute.attribute) != attribute.format
                    || mesh.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension || mesh.GetVertexAttributeStream(attribute.attribute) != attribute.stream)
                    throw new NotSupportedException("The original skinned vertex binding recipe changed.");
            for (int index = 0; index < submeshes.Length; index++)
                if (!mesh.GetSubMesh(index).Equals(submeshes[index])) throw new NotSupportedException("The original skinned submesh/overlay dispatch changed.");
        }
        private static bool Same(IReadOnlyList<Material> first, IReadOnlyList<Material> second)
        {
            if (first.Count != second.Count) return false;
            for (int index = 0; index < first.Count; index++) if (!ReferenceEquals(first[index], second[index])) return false;
            return true;
        }
        private void ValidateArray()
        { Renderer.GetSharedMaterials(scratch); ValidatePublishedArray(scratch, false); }
        internal void ValidateForRoot()
        {
            ValidateGeometry(); ValidateArray();
            foreach (var view in views) if (!view.Detached && !view.Released) ValidateViewStructure(view);
        }
        public bool MatchesOriginalMaterials(IReadOnlyList<Material> materials) => Same(materials, Plan.Materials);
        public bool MatchesOriginalArray(Material[] materials, Shader[] shaders)
            => MatchesOriginalMaterials(materials) && shaders != null && shaders.SequenceEqual(originalShaders);
        public void ValidatePublishedArray(IReadOnlyList<Material> materials, bool retirement)
        {
            if (retirement) Gate();
            var expected = active == null ? Plan.Materials : active.Copies;
            if (!Same(materials, expected)) throw new NotSupportedException("The complete original/per-view skinned Material array changed.");
            for (int slot = 0; slot < Plan.Materials.Length; slot++)
                if (!Plan.Materials[slot] || Plan.Materials[slot].shader != originalShaders[slot])
                    throw new NotSupportedException("A retained skinned source Material/Shader owner was released or replaced.");
        }
        internal bool TryGetUse(Material material, out RetainedStockMaterialUse use)
        {
            if (!material || released) { use = null; return false; }
            foreach (var view in views)
                for (int slot = 0; slot < view.Copies.Length; slot++)
                    if (ReferenceEquals(view.Copies[slot], material)) { use = Plan.Inputs[slot].Use; return true; }
            use = null; return false;
        }
        internal void ApplyOwnedColor(RetainedStockMaterialUse use, Color requested)
        {
            if (retiring || released) return;
            foreach (var view in views)
                if (!view.Detached && !view.Released)
                    for (int slot = 0; slot < view.Copies.Length; slot++)
                        if (ReferenceEquals(Plan.Inputs[slot].Use, use))
                        {
                            Plan.Inputs[slot].RequireCopyIdentity(view.Copies[slot]);
                            if (view.CaptureSlots[slot] is PreviewMonoBindings capture)
                            { capture.ApplyRetainedStockColor(requested); continue; }
                            view.Copies[slot].SetColor(RetainedStockMaterialUse.ColorPropertyId, requested);
                            view.Colors[slot] = view.Copies[slot].GetColor(RetainedStockMaterialUse.ColorPropertyId);
                        }
        }
        internal bool OwnsCurrentArray()
        {
            if (released || !Renderer) return false;
            Renderer.GetSharedMaterials(scratch);
            return active != null && Same(scratch, active.Copies) && (!active.Detached || Renderer.forceRenderingOff);
        }
        internal void BeginRetirement()
        {
            if (retiring) return;
            retiring = true; retirementFrame = Time.frameCount; Gate();
            foreach (var view in views)
            { view.Detached = true; view.ThroughFrame = Math.Max(view.ThroughFrame, Math.Max(Time.frameCount, view.View.Feature.LastReferencedFrame)); }
        }
        internal bool TryRelease()
        {
            if (released) return true;
            if (retiring && active != null)
            {
                if (active.View.IsInCameraScope || active.View.Feature.HasOpenNativeLease) return false;
                RestoreOriginalArray(true);
            }
            foreach (var view in views)
            {
                if (!view.Detached || view.Released || view.View.IsInCameraScope || view.View.Feature.HasOpenNativeLease
                    || view.View.Feature.HasPendingGpuWorkThroughFrame(view.ThroughFrame)) continue;
                if (!view.DestructionQueued)
                {
                    owner.Plan.RendererGroup?.ValidateOwnership(permitDestroyedRenderers: true);
                    foreach (var renderer in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if (!renderer) continue;
                        renderer.GetSharedMaterials(scratch);
                        if (view.Copies.Any(copy => copy && scratch.Contains(copy)))
                            throw new NotSupportedException("A private skinned Material remains on an actual Renderer; retain its view/frontier and caller replacement.");
                    }
                    for (int slot = 0; slot < view.Selections.Length; slot++)
                        if (view.Selections[slot] != null) view.Selections[slot].Dispose();
                        else
                        {
                            if (view.OriginalProbes[slot]) owner.Set.DestroyOwnedObject(view.OriginalProbes[slot]);
                            if (view.PrivateProbes[slot]) owner.Set.DestroyOwnedObject(view.PrivateProbes[slot]);
                        }
                    foreach (var binding in view.Captures) binding.Retire();
                    foreach (var copy in view.Copies)
                        if (copy && !view.Captures.Any(binding => ReferenceEquals(binding.Copy, copy))) owner.Set.DestroyOwnedObject(copy);
                    view.DestructionQueued = true;
                }
                foreach (var binding in view.Captures) binding.TryRelease();
                view.Released = view.Copies.All(copy => !copy) && view.OriginalProbes.All(probe => !probe) && view.PrivateProbes.All(probe => !probe)
                    && view.Captures.All(binding => binding.IsReleased);
            }
            if (!retiring || Time.frameCount <= retirementFrame || views.Any(view => !view.Released)) return false;
            Gate();
            if (bound) { Plan.Scope.UnbindNativeMaterialPublication(this); bound = false; }
            if (claimed) { LegacyShaderRuntimeHost.ReleaseRetainedStockSkinned(this, owner); claimed = false; }
            if (Renderer && Renderer.forceRenderingOff) Renderer.forceRenderingOff = authoredForceOff;
            views.Clear(); released = true; return true;
        }
    }

    public sealed partial class LegacyShaderRuntimeHost
    {
        private static readonly Dictionary<Renderer, RetainedStockCameraSetRegistration> RetainedStockSkinnedClaims
            = new Dictionary<Renderer, RetainedStockCameraSetRegistration>();
        internal static void ClaimRetainedStockSkinned(RetainedStockSkinnedArray publication, RetainedStockCameraSetRegistration owner)
            => RetainedStockSkinnedClaims.Add(publication.Renderer, owner);
        internal static void ReleaseRetainedStockSkinned(RetainedStockSkinnedArray publication, RetainedStockCameraSetRegistration owner)
        {
            if (!ReferenceEquals(publication.Renderer, null) && RetainedStockSkinnedClaims.TryGetValue(publication.Renderer, out var actual) && ReferenceEquals(actual, owner))
                RetainedStockSkinnedClaims.Remove(publication.Renderer);
        }
        private static bool OwnsRetainedStockSkinned(Renderer renderer)
            => renderer && RetainedStockSkinnedClaims.TryGetValue(renderer, out var root) && !root.IsDisposed
                && root.Set.registrations.Contains(root) && root.Skinned.Any(publication => publication.Renderer == renderer && publication.OwnsCurrentArray());
    }
}
