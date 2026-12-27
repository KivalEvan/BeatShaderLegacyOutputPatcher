using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal interface IOwnedMaterialArrayPublication
    {
        GameObject SourceRoot { get; }
        Renderer SourceRenderer { get; }
        bool MatchesOriginalArray(Material[] materials, Shader[] shaders);
        bool MatchesOriginalMaterials(IReadOnlyList<Material> materials);
        void ValidatePublishedArray(IReadOnlyList<Material> materials, bool retirement);
    }

    // Keep the native geometry and property-block owner while publishing a reversible Material array.
    internal sealed partial class PreparedCurrentRendererArrayOwner : IOwnedMaterialArrayPublication
    {
        private OwnedRootShaderScope scope;
        internal readonly Renderer Renderer;
        private readonly SkinnedMeshRenderer skinned;
        private readonly MeshFilter staticFilter;
        internal bool IsSkinned => !ReferenceEquals(skinned, null);
        internal readonly Mesh Mesh;
        internal readonly Dictionary<int, PreparedCurrentRendererSlot> Slots = new Dictionary<int, PreparedCurrentRendererSlot>();
        private readonly Transform rootBone;
        private readonly Transform[] bones;
        private readonly SkinQuality quality;
        private readonly bool updateWhenOffscreen, motion, enabled;
        private readonly Bounds localBounds;
        private readonly int vertexCount, blendShapeCount;
        private readonly VertexAttributeDescriptor[] attributes;
        private readonly SubMeshDescriptor[] submeshes;
        private readonly IndexFormat indexFormat;
        private readonly List<Material> scratch = new List<Material>();
        private readonly Cloth cloth;
        private readonly int layer;
        private readonly ShadowCastingMode casts;
        private readonly bool receives, occlusion;
        private readonly MotionVectorGenerationMode motionMode;
        private readonly LightProbeUsage probes;
        private readonly ReflectionProbeUsage reflections;
        private readonly Transform anchor;
        private readonly GameObject volume;
        private uint renderingLayers, publishedLayers, suppressedLayers;
        private readonly uint stagedRenderingLayers;
        // Opaque private passes are filtered by rendering layer. Stock transparent
        // continuation uses the original layer mask and its separate scheduling proof.
        internal readonly bool PublishesOpaque;
        private Material[] originals, published;
        private Shader[] originalShaders;
        private bool bound, applied, retired, held;
        private bool authoredForceOff;
        internal bool IsRetired => retired;
        internal bool IsApplied => applied && !retired;
        public GameObject SourceRoot => scope.Root;
        public Renderer SourceRenderer => Renderer;

        internal PreparedCurrentRendererArrayOwner(OwnedRootShaderScope scope, Renderer renderer,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> current, bool opaqueSkinned = false)
        {
            this.scope = scope ?? throw new ArgumentNullException(nameof(scope)); Renderer = renderer;
            skinned = renderer as SkinnedMeshRenderer;
            PublishesOpaque = !IsSkinned || opaqueSkinned;
            if (opaqueSkinned && (!skinned || renderer.GetType() != typeof(SkinnedMeshRenderer)))
                throw new NotSupportedException("Opaque skinned publication requires the original SkinnedMeshRenderer.");
            if (skinned)
            {
                Mesh = skinned.sharedMesh;
                PreviewMonoShaderRegistration.ValidateSkinnedProfile(skinned, Mesh);
                rootBone = skinned.rootBone; bones = skinned.bones; quality = skinned.quality;
                updateWhenOffscreen = skinned.updateWhenOffscreen; motion = skinned.skinnedMotionVectors;
            }
            else
            {
                staticFilter = renderer.GetComponent<MeshFilter>(); Mesh = staticFilter ? staticFilter.sharedMesh : null;
                PreviewMonoShaderRegistration.ValidateProfile(renderer as MeshRenderer, Mesh, allowControlledPropertyBlocks: true);
                bones = Array.Empty<Transform>();
            }
            enabled = renderer.enabled; localBounds = renderer.localBounds;
            cloth = renderer.GetComponent<Cloth>(); layer = renderer.gameObject.layer;
            casts = renderer.shadowCastingMode; receives = renderer.receiveShadows; occlusion = renderer.allowOcclusionWhenDynamic;
            motionMode = renderer.motionVectorGenerationMode; probes = renderer.lightProbeUsage; reflections = renderer.reflectionProbeUsage;
            anchor = renderer.probeAnchor; volume = renderer.lightProbeProxyVolumeOverride; stagedRenderingLayers = renderer.renderingLayerMask;
            vertexCount = Mesh.vertexCount; blendShapeCount = Mesh.blendShapeCount; indexFormat = Mesh.indexFormat;
            attributes = Mesh.GetVertexAttributes(); submeshes = Enumerable.Range(0, Mesh.subMeshCount).Select(Mesh.GetSubMesh).ToArray();
            originals = renderer.sharedMaterials;
            if (originals.Length < Mesh.subMeshCount || originals.Any(material => !material || !material.shader || IsSkinned && material.enableInstancing)
                || !IsSkinned && originals.Length != Mesh.subMeshCount)
                throw new NotSupportedException("Original current publication requires a complete exact non-instanced Material array.");
            for (int slot = 0; slot < originals.Length; slot++)
                if (current.TryGetValue(originals[slot], out var family))
                {
                    if (family.Source != originals[slot] || family.Contracts.Length != 1
                        || (PublishesOpaque ? !SupportsOpaquePublication(family)
                            : family.Contracts[0].CurrentUrpForward?.UsesTransparentStock != true)
                        || opaqueSkinned && family.Contracts[0].CurrentBloomFog)
                        throw new NotSupportedException("Original publication lacks its exact prepared current draw role.");
                    Slots.Add(slot, new PreparedCurrentRendererSlot(this, slot, family));
                }
            if (Slots.Count == 0) throw new NotSupportedException("The original array has no prepared current slot.");
            if (!IsSkinned)
            {
                if (Slots.Count != originals.Length)
                    throw new NotSupportedException("Original static publication requires a current role for every material slot.");
                staticBlockInputs = new CurrentForwardPropertyBlocks[originals.Length];
                for (int slot = 0; slot < originals.Length; ++slot)
                    staticBlockInputs[slot] = new CurrentForwardPropertyBlocks(Slots[slot].Family.Contracts[0], originals[slot]);
            }
            ValidateGeometry();
        }

        internal void BindExecutionScope(OwnedRootShaderScope execution)
        {
            if (bound || applied || retired || execution == null || execution.Root != scope.Root || !execution.Renderers.Contains(Renderer)
                || execution.Mapping.Count != scope.Mapping.Count
                || scope.Mapping.Any(pair => !execution.Mapping.TryGetValue(pair.Key, out var report) || !ReferenceEquals(report, pair.Value)))
                throw new NotSupportedException("The original skinned owner lost its exact complete projected execution scope.");
            scope = execution; ValidateGeometry();
        }

        internal void BindAfterLegacy(IReadOnlyDictionary<Renderer, bool> forceOff, uint reservedBit)
        {
            if (bound || retired || !Renderer || !Renderer.gameObject.scene.IsValid() || !forceOff.TryGetValue(Renderer, out authoredForceOff))
                throw new NotSupportedException("Bind one owned renderer after its ordinary registration.");
            ValidateGeometry();
            var current = Renderer.sharedMaterials;
            if (current.Length != originals.Length || Slots.Any(pair => current[pair.Key] != pair.Value.Source))
                throw new NotSupportedException("Ordinary preparation changed an exact current source slot.");
            // The scope certifies the ordinary SDK copies which this array must restore.
            originals = current; originalShaders = current.Select(material => material.shader).ToArray();
            published = (Material[])current.Clone(); renderingLayers = Renderer.renderingLayerMask;
            // Staging may clear the reservation before ordinary registration sets it.
            if (reservedBit == 0 || (reservedBit & (reservedBit - 1)) != 0
                || ((renderingLayers ^ stagedRenderingLayers) & ~reservedBit) != 0)
                throw new NotSupportedException($"Ordinary preparation changed unrelated renderer layer bits (plan={stagedRenderingLayers:X8}, current={renderingLayers:X8}, reserved={reservedBit:X8}).");
            // A retiring caller suppresses the renderer and clears its reservation
            // before we restore the material array. Keep all unrelated bits exact.
            suppressedLayers = renderingLayers & ~reservedBit;
            publishedLayers = PublishesOpaque ? renderingLayers | reservedBit : renderingLayers;
            scope.BindNativeMaterialPublication(this); bound = true;
        }

        internal void Apply()
        {
            if (!bound || applied || retired) throw new NotSupportedException("Current publication has no exact unapplied array owner.");
            ValidateGeometry();
            foreach (var pair in Slots)
            {
                pair.Value.ValidateCopy();
                published[pair.Key] = pair.Value.Copy;
            }
            Renderer.sharedMaterials = (Material[])published.Clone(); applied = true;
            if (PublishesOpaque) Renderer.renderingLayerMask = publishedLayers;
            MaintainSuppression(false);
        }

        internal void ValidateGeometry(bool retirement = false)
        {
            if (!scope.Root || !Renderer || !Renderer.transform.IsChildOf(scope.Root.transform) || !Mesh
                || Mesh.vertexCount != vertexCount || Mesh.blendShapeCount != blendShapeCount || Mesh.indexFormat != indexFormat
                || Mesh.subMeshCount != submeshes.Length || !MatchesMeshLayout()
                || Renderer.enabled != enabled || Renderer.GetComponent<Cloth>() != cloth
                || Renderer.gameObject.layer != layer || Renderer.shadowCastingMode != casts || Renderer.receiveShadows != receives
                || Renderer.allowOcclusionWhenDynamic != occlusion || Renderer.motionVectorGenerationMode != motionMode
                || Renderer.lightProbeUsage != probes || Renderer.reflectionProbeUsage != reflections
                || Renderer.probeAnchor != anchor || Renderer.lightProbeProxyVolumeOverride != volume
                || bound && Renderer.renderingLayerMask != (applied ? publishedLayers : renderingLayers)
                    && !(retirement && (Renderer.renderingLayerMask == stagedRenderingLayers
                        || Renderer.forceRenderingOff && Renderer.renderingLayerMask == suppressedLayers)))
                throw new NotSupportedException("The original current renderer lost its mesh, flags or layout.");
            if (IsSkinned)
            {
                if (skinned.sharedMesh != Mesh || skinned.rootBone != rootBone || !skinned.bones.SequenceEqual(bones)
                    || skinned.quality != quality || skinned.updateWhenOffscreen != updateWhenOffscreen || skinned.skinnedMotionVectors != motion)
                    throw new NotSupportedException("The original current skinned renderer lost its deformation owner.");
                PreviewMonoShaderRegistration.ValidateSkinnedProfile(skinned, Mesh);
            }
            else
            {
                if (!staticFilter || staticFilter.sharedMesh != Mesh || Renderer.GetType() != typeof(MeshRenderer))
                    throw new NotSupportedException("The original current static renderer lost its MeshFilter or mesh.");
                PreviewMonoShaderRegistration.ValidateProfile((MeshRenderer)Renderer, Mesh, allowControlledPropertyBlocks: true);
            }
        }

        private bool MatchesMeshLayout()
        {
            if (Mesh.vertexAttributeCount != attributes.Length) return false;
            foreach (var attribute in attributes)
                if (!Mesh.HasVertexAttribute(attribute.attribute) || Mesh.GetVertexAttributeFormat(attribute.attribute) != attribute.format
                    || Mesh.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension
                    || Mesh.GetVertexAttributeStream(attribute.attribute) != attribute.stream) return false;
            for (int index = 0; index < submeshes.Length; index++)
                if (!Mesh.GetSubMesh(index).Equals(submeshes[index])) return false;
            return true;
        }
        internal void Validate(bool retirement = false)
        {
            ValidateGeometry(retirement);
            if (bound) { Renderer.GetSharedMaterials(scratch); ValidatePublishedArray(scratch, retirement); }
        }
        internal bool ContainsPublishedMaterial(Material material)
        {
            if (!applied) return false;
            foreach (var slot in Slots.Values) if (slot.Copy == material) return true;
            return false;
        }

        internal void ValidateBinding(PreparedCurrentRendererSlot slot, Material copy)
        {
            if (retired || held || !Slots.TryGetValue(slot.Slot, out var exact) || !ReferenceEquals(exact, slot) || slot.Copy != copy)
                throw new NotSupportedException("A current skinned binding lost its exact array slot/private Material owner.");
            Validate();
        }

        private static bool MatchesMaterials(IReadOnlyList<Material> values, Material[] expected)
        {
            if (values == null || values.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; ++i)
                if (!ReferenceEquals(values[i], expected[i])) return false;
            return true;
        }
        public bool MatchesOriginalMaterials(IReadOnlyList<Material> values) => MatchesMaterials(values, originals);
        public bool MatchesOriginalArray(Material[] values, Shader[] shaders)
        {
            if (!MatchesOriginalMaterials(values) || originalShaders == null || shaders == null || shaders.Length != originalShaders.Length)
                return false;
            for (int i = 0; i < shaders.Length; ++i)
                if (shaders[i] != originalShaders[i]) return false;
            return true;
        }
        public void ValidatePublishedArray(IReadOnlyList<Material> values, bool retirement)
        {
            // Whole-root retirement visits publications through the scope before each
            // owner drains. Suppress each exact owner before checking removal, including
            // another still-applied publication in that same owned root.
            if (retired) throw new NotSupportedException("The complete original skinned publication was already retired.");
            if (retirement) MaintainSuppression(true);
            var expected = applied ? published : originals;
            if (!MatchesMaterials(values, expected))
                throw new NotSupportedException("The complete original skinned publication array changed.");
            for (int slot = 0; slot < originals.Length; slot++)
                if (!originals[slot] || originals[slot].shader != originalShaders[slot]
                    || !expected[slot] || (!Slots.ContainsKey(slot) && expected[slot].shader != originalShaders[slot]))
                    throw new NotSupportedException("An original/published skinned Material or Shader identity changed.");
            foreach (var slot in Slots.Values) if (slot.Copy) slot.ValidateCopy(retirement);
        }

        internal void MaintainSuppression(bool quarantine)
        {
            held |= quarantine;
            if (Renderer) Renderer.forceRenderingOff = held || !applied || authoredForceOff || !IsSkinned && staticCameraSuppressed;
        }

        internal void RequireSafeRetirement()
        {
            if (retired || !bound) return;
            MaintainSuppression(true);
            scope.ValidateForRetirement();
            if (Renderer) Validate(retirement: true);
            // The private Materials must not outlive their exact slot ownership by
            // escaping to another Renderer, including inactive or cached owners.
            if (RendererEscapeAuditScope.Active)
            {
                foreach (var slot in Slots.Values)
                    if (slot.Copy && RendererEscapeAuditScope.IsEscaped(slot.Copy, Renderer))
                        throw new NotSupportedException("A published skinned current Material moved to another Renderer; retain quarantine and leases until removed.");
            }
            else
            {
                foreach (var candidate in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!candidate || candidate == Renderer) continue;
                    candidate.GetSharedMaterials(scratch);
                    foreach (var slot in Slots.Values)
                        if (slot.Copy && scratch.Contains(slot.Copy))
                            throw new NotSupportedException("A published skinned current Material moved to another Renderer; retain quarantine and leases until removed.");
                }
            }
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0, ["MeshId"] = Mesh ? Mesh.GetInstanceID() : 0,
            ["VertexCount"] = vertexCount, ["SubmeshCount"] = submeshes.Length, ["BlendShapeCount"] = blendShapeCount,
            ["RootBoneId"] = rootBone ? rootBone.GetInstanceID() : 0, ["BoneIds"] = bones.Select(bone => bone ? bone.GetInstanceID() : 0).ToArray(),
            ["ClothId"] = cloth ? cloth.GetInstanceID() : 0, ["CapturedLocalBounds"] = localBounds.ToString(),
            ["StagedRenderingLayerMask"] = stagedRenderingLayers, ["RegisteredRenderingLayerMask"] = renderingLayers,
            ["Applied"] = applied, ["Retired"] = retired, ["Held"] = held, ["OriginalDeformationOwnerRetained"] = true,
            ["LiveValueSource"] = "PublishedPrivateMaterial", ["GpuDeformationQualified"] = false,
            ["Slots"] = Slots.Values.Select(slot => new Dictionary<string, object> {
                ["Slot"] = slot.Slot, ["OriginalMaterialId"] = slot.Source ? slot.Source.GetInstanceID() : 0,
                ["PublishedMaterialId"] = slot.Copy ? slot.Copy.GetInstanceID() : 0,
                ["OriginalShaderId"] = slot.Source && slot.Source.shader ? slot.Source.shader.GetInstanceID() : 0,
                ["PrivateShaderId"] = slot.Copy && slot.Copy.shader ? slot.Copy.shader.GetInstanceID() : 0 }).ToArray()
        };
        internal void Retire()
        {
            if (retired) return;
            if (!bound) { retired = true; return; }
            RequireSafeRetirement();
            if (Renderer)
            {
                ValidateGeometry(retirement: true); Renderer.GetSharedMaterials(scratch);
                if (applied) ValidatePublishedArray(scratch, true);
                if (applied)
                {
                    Renderer.sharedMaterials = (Material[])originals.Clone();
                    if (PublishesOpaque && Renderer.renderingLayerMask == publishedLayers) Renderer.renderingLayerMask = renderingLayers;
                }
                if (Renderer.forceRenderingOff) Renderer.forceRenderingOff = authoredForceOff;
            }
            if (bound) scope.UnbindNativeMaterialPublication(this);
            applied = false; retired = true;
        }
    }

    internal sealed class PreparedCurrentRendererSlot
    {
        internal readonly PreparedCurrentRendererArrayOwner Owner;
        internal readonly int Slot;
        internal readonly Material Source;
        internal readonly PreviewMonoShaderContract SourceContract;
        internal readonly PreviewMaterialPassSet Family;
        internal Material Copy { get; private set; }
        private Dictionary<string, GraphicsBufferHandle> handles;
        internal bool IsSealed => handles != null;
        internal Renderer Renderer => Owner.Renderer;
        internal PreparedCurrentRendererSlot(PreparedCurrentRendererArrayOwner owner, int slot, PreviewMaterialPassSet family)
        {
            Owner = owner; Slot = slot; Source = family.Source; SourceContract = family.Contracts[0];
            var contract = SourceContract.WithPublishedCurrentRendererSlot(this);
            Family = new PreviewMaterialPassSet(Source, new[] { contract });
        }
        internal void BindCopy(Material copy)
        {
            if (Copy || !copy || copy == Source || copy.shader != Family.Contracts[0].CurrentUrpForward.PrivateShader)
                throw new NotSupportedException("One exact current skinned private Material is required.");
            ValidateCopy(copy, false); Copy = copy;
        }
        internal void SealBuffers()
        {
            if (handles != null) throw new InvalidOperationException("Private current buffers can be sealed once.");
            var names = Family.Contracts[0].Buffers.Select(buffer => buffer.Name).Concat(new[] { "$Globals", "UnityPerDraw", "UnityPerCamera",
                "UnityLighting", "UnityStereoGlobals", "UnityStereoViewBuffer", "UnityReflectionProbes", "UnityProbeVolume",
                CurrentUrpForwardAdapterProof.BufferName, CurrentUrpForwardAdapterProof.CameraBufferName }).Distinct();
            handles = names.ToDictionary(name => name, name => Copy.GetConstantBuffer(name)); ValidateCopy();
        }
        internal void ValidateCopy(bool retirement = false) => ValidateCopy(Copy, retirement);
        private void ValidateCopy(Material candidate, bool retirement)
        {
            var contract = Family.Contracts[0];
            if (retirement) contract.CurrentUrpForward.ValidateRetirementOwnership(contract, candidate);
            else
            {
                if (!candidate || candidate == Source || candidate.shader != contract.CurrentUrpForward.PrivateShader || candidate.enableInstancing
                    || !candidate.IsKeywordEnabled(SupportContract.Keyword) || !candidate.IsKeywordEnabled("STEREO_INSTANCING_ON")
                    || candidate.GetShaderPassEnabled(contract.LightMode) != Source.GetShaderPassEnabled("ForwardBase"))
                    throw new NotSupportedException("The published current skinned Material lost its exact private Shader.");
                contract.CurrentUrpForward.Validate(contract, candidate);
            }
            // Suppressed retirement retains complete array/Shader/getter/buffer and
            // escape ownership, without demanding drawable queue/alpha/selector data.
            if (handles != null)
                foreach (var pair in handles)
                    if (!candidate.GetConstantBuffer(pair.Key).Equals(pair.Value)) throw new NotSupportedException("A published private skinned buffer handle changed: " + pair.Key);
            if (!retirement && candidate.HasProperty("_Color") && (float.IsNaN(candidate.GetColor("_Color").a) || float.IsInfinity(candidate.GetColor("_Color").a)))
                throw new NotSupportedException("The published premultiplied alpha is nonfinite.");
        }
        internal void ValidateBinding() => Owner.ValidateBinding(this, Copy);
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreparedCurrentRendererSlot PublishedCurrentRendererSlot;
        internal PreviewMonoShaderContract WithPublishedCurrentRendererSlot(PreparedCurrentRendererSlot slot)
        {
            var copy = (PreviewMonoShaderContract)MemberwiseClone(); copy.PublishedCurrentRendererSlot = slot; return copy;
        }
    }
}
