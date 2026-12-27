using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Borrowed native billboard or single-mesh particle body for a verified URP base-color fallback.</summary>
    /// <remarks>The mapping/root owner retains bundle and Material uses. Native Unity particles supply geometry;
    /// the optional color program consumes their native RGBA stream. No native inputs are written.</remarks>
    public sealed class NativeUrpMappedBillboardBody
    {
        private static readonly PreviewParticlePropertyBlockGuard.InputNames inputNames = new PreviewParticlePropertyBlockGuard.InputNames
        {
            Properties = new[] { "_MainTex", "_MainTex_ST", "_Color", "_GlobalMipBias", "unity_MatrixV", "unity_MatrixVP",
                "unity_ObjectToWorld", "unity_StereoMatrixV", "unity_StereoMatrixVP" },
            ConstantBuffers = new[] { "$Globals", "UnityPerDraw", "UnityPerMaterial", "UnityStereoViewBuffer" },
            StateProperties = Array.Empty<string>()
        };
        private static readonly PreviewParticlePropertyBlockGuard.InputNames cutoutInputs = new PreviewParticlePropertyBlockGuard.InputNames
        {
            Properties = AppendCutoff(inputNames.Properties),
            ConstantBuffers = inputNames.ConstantBuffers,
            StateProperties = inputNames.StateProperties
        };
        private static string[] AppendCutoff(string[] names)
        {
            var extended = new string[names.Length + 1];
            names.CopyTo(extended, 0);
            extended[names.Length] = "_Cutoff";
            return extended;
        }
        private readonly Mesh mesh;
        private readonly ParticleSystemRenderSpace alignment;
        private enum UvTail { None, AnimFrame, Uv2, Uv2WithBlend }
        private readonly (bool normal, UvTail tail) streamLayout;
        private readonly LoadedUrpMaterialFallbackBundle owner;
        private readonly PreparedDrawingParticleBody body;
        private readonly PreviewParticlePropertyBlockGuard blocks;
        private readonly List<ParticleSystemVertexStream> streams = new List<ParticleSystemVertexStream>(6);
        private readonly bool rendererGpuInstancing, permitNativeOmission;
        private readonly Material[] expected;
        private NativeUrpMaterialMappingReceipt mapping;
        /// <summary>Borrowed scene root that owns this particle renderer.</summary>
        public GameObject Root => body.Root;
        /// <summary>Original particle renderer whose body Material publication is tracked.</summary>
        public ParticleSystemRenderer Renderer => body.Renderer;
        /// <summary>Original ParticleSystem that continues to own simulation and geometry.</summary>
        public ParticleSystem System => body.System;
        /// <summary>Original Material in body slot zero before publication.</summary>
        public Material OriginalBody => body.OriginalSlots[0];
        /// <summary>The preserved dormant trail Material, if the source has one.</summary>
        public Material DormantTrail => body.OriginalSlots.Length == 2 ? body.OriginalSlots[1] : null;
        /// <summary>Exact source-to-private Material receipt used to publish the mapped body.</summary>
        public NativeUrpMaterialMappingReceipt Mapping => mapping;

        internal NativeUrpMappedBillboardBody(LoadedUrpMaterialFallbackBundle owner, GameObject root,
            ParticleSystemRenderer renderer, Material[] originalSlots, NativeUrpMaterialMappingReceipt mapping, bool permitNativeOmission, bool alphaTest)
        {
            this.owner = owner; this.permitNativeOmission = permitNativeOmission;
            if (!HasSourceRole(renderer, renderer.GetComponent<ParticleSystem>(), originalSlots))
                throw new NotSupportedException("Mapped particles require a complete billboard or single-mesh body with disabled trails.");
            expected = (Material[])originalSlots.Clone();
            if (mapping != null) { RequireMapping(mapping, originalSlots[0]); expected[0] = mapping.Copy; }
            this.mapping = mapping;
            body = new PreparedDrawingParticleBody(root, renderer, root.scene.IsValid(), originalSlots, expected,
                allowOrdinaryModes: renderer.renderMode != ParticleSystemRenderMode.Billboard);
            rendererGpuInstancing = renderer.enableGPUInstancing;
            alignment = renderer.alignment;
            if (renderer.renderMode == ParticleSystemRenderMode.Mesh)
            {
                mesh = renderer.mesh;
                if (renderer.meshCount != 1 || !mesh || mesh.subMeshCount != 1 || mesh.GetTopology(0) != MeshTopology.Triangles
                    || !mesh.HasVertexAttribute(VertexAttribute.Position) || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0)
                    || mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0) < 2)
                    throw new NotSupportedException("Mapped mesh particles need one triangle mesh with positions and UV0.");
            }
            // Unity orients native billboard vertices before the base-color pass.
            // Keep the authored space and reject any change after binding.
            else if (alignment != ParticleSystemRenderSpace.View && alignment != ParticleSystemRenderSpace.World
                && alignment != ParticleSystemRenderSpace.Local && alignment != ParticleSystemRenderSpace.Facing
                && alignment != ParticleSystemRenderSpace.Velocity)
                throw new NotSupportedException("Mapped billboard has an unknown particle alignment.");
            renderer.GetActiveVertexStreams(streams);
            streamLayout = ReadStreamLayout(streams);
            // Native stock rendering can use the caller's tint even if the legacy effect ignored it.
            blocks = new PreviewParticlePropertyBlockGuard(alphaTest ? cutoutInputs : inputNames, retainNativeFallbackTint: true);
            ValidateLive();
        }

        // Unity owns both geometry streams. Each occurrence keeps its two exact
        // slots, even when the body and trail refer to the same material.
        internal sealed class ActiveTrail
        {
            private static readonly PreviewParticlePropertyBlockGuard.InputNames noBodyInputs = new PreviewParticlePropertyBlockGuard.InputNames
            {
                Properties = Array.Empty<string>(), ConstantBuffers = Array.Empty<string>(), StateProperties = Array.Empty<string>()
            };
            private readonly PreparedDrawingParticleBodyAndTrail pair;
            private readonly PreparedNonDrawingParticleBody trailOnly;
            private readonly ParticleSystemRenderer renderer;
            private readonly ParticleSystem system;
            private readonly (bool normal, UvTail tail) bodyLayout, trailLayout;
            private readonly ParticleSystemRenderSpace alignment;
            private readonly ParticleSystemTrailMode mode;
            private readonly bool lighting, instancing;
            private readonly PreviewParticlePropertyBlockGuard guard;
            private readonly List<ParticleSystemVertexStream> scratch = new List<ParticleSystemVertexStream>(8);

            internal ActiveTrail(LoadedUrpMaterialFallbackBundle owner, GameObject root, ParticleSystemRenderer renderer,
                Material[] originals, ActiveTrail source = null)
            {
                this.renderer = renderer;
                bool drawsBody = renderer.renderMode != ParticleSystemRenderMode.None;
                if (drawsBody) pair = new PreparedDrawingParticleBodyAndTrail(root, renderer, root.scene.IsValid());
                else trailOnly = new PreparedNonDrawingParticleBody(root, renderer, root.scene.IsValid());
                system = pair?.System ?? trailOnly.System;
                var slots = pair?.OriginalSlots ?? trailOnly.OriginalSlots;
                for (int slot = 0; slot < 2; slot++)
                {
                    var material = slots[slot];
                    // A non-drawing slot normally stays borrowed. If both occurrences
                    // alias one material, a consumer may have replaced both together.
                    if (!drawsBody && slot == 0)
                    {
                        if (ReferenceEquals(material, originals[0])) continue;
                        if (!ReferenceEquals(originals[0], originals[1]))
                            throw new NotSupportedException("A mapped trail must preserve its non-drawing body material.");
                    }
                    if (source == null)
                    {
                        if (!ReferenceEquals(material, originals[slot]))
                            throw new NotSupportedException("The original particle pair changed before mapping.");
                    }
                    else
                    {
                        if (!owner.TryGetMapping(material, out var receipt) || !ReferenceEquals(receipt.Original, originals[slot]))
                            throw new NotSupportedException("A mapped particle pair needs both exact source receipts.");
                        receipt.ValidateAdmission();
                    }
                }
                var bodyInputs = !drawsBody ? noBodyInputs :
                    owner.RequireBillboardOriginal(originals[0]).AlphaTest ? cutoutInputs : inputNames;
                var trail = owner.RequireBillboardOriginal(originals[1]);
                guard = new PreviewParticlePropertyBlockGuard(bodyInputs, true,
                    trail.AlphaTest ? cutoutInputs : inputNames);
                alignment = renderer.alignment;
                instancing = renderer.enableGPUInstancing;
                mode = system.trails.mode;
                lighting = system.trails.generateLightingData;
                if (drawsBody) bodyLayout = ReadLayout(false);
                trailLayout = ReadLayout(true);
                if (source != null && (alignment != source.alignment || instancing != source.instancing || mode != source.mode
                    || lighting != source.lighting || bodyLayout != source.bodyLayout || trailLayout != source.trailLayout))
                    throw new NotSupportedException("A mapped particle pair changed its source geometry inputs.");
                guard.Validate(renderer);
            }

            private (bool normal, UvTail tail) ReadLayout(bool trail)
            {
                scratch.Clear();
                if (trail) renderer.GetActiveTrailVertexStreams(scratch);
                else renderer.GetActiveVertexStreams(scratch);
                return ReadStreamLayout(scratch);
            }

            internal void ValidateInputs()
            {
                if (pair != null) pair.Validate(pair.OriginalSlots);
                else trailOnly.Validate(trailOnly.OriginalSlots);
                if (renderer.alignment != alignment || renderer.enableGPUInstancing != instancing
                    || system.trails.mode != mode || system.trails.generateLightingData != lighting
                    || pair != null && ReadLayout(false) != bodyLayout || ReadLayout(true) != trailLayout)
                    throw new NotSupportedException("Mapped particle body or trail inputs changed after binding.");
                guard.Validate(renderer);
            }
        }

        internal static bool HasSourceRole(ParticleSystemRenderer renderer, ParticleSystem system, Material[] slots)
            => slots.Length == 1
                ? renderer && system && !system.trails.enabled && slots[0] && slots[0].shader
                    && PreviewNativeParticleProfiles.IsOrdinaryBodyMode(renderer.renderMode)
                : PreviewNativeParticleProfiles.HasDormantBillboardTrail(renderer, system, slots);

        private void RequireMapping(NativeUrpMaterialMappingReceipt receipt, Material original)
        {
            if (receipt == null || !ReferenceEquals(receipt.Owner, owner) || !ReferenceEquals(receipt.Original, original))
                throw new NotSupportedException("Mapped Billboard body0 needs its exact fallback owner and addressed original receipt.");
            receipt.ValidateAdmission();
        }
        /// <summary>Completes the private projection's body0-only substitution after setting its full retained array.</summary>
        public void Publish(NativeUrpMaterialMappingReceipt receipt)
        {
            owner.CheckThread();
            if (mapping != null) throw new InvalidOperationException("A captured Billboard publication can be mapped only once.");
            RequireMapping(receipt, OriginalBody); mapping = receipt; expected[0] = receipt.Copy;
            ValidateLive();
        }
        /// <summary>Checks mutable role, streams, exact slots, native lifetimes and consumed block overrides before drawing.</summary>
        public void ValidateLive()
        {
            if (mapping == null) owner.CheckAlive(); else mapping.ValidateLive();
            ValidateInputs();
        }
        internal void ValidateInputs()
        {
            owner.CheckThread(); body.Validate(expected, permitNativeOmission);
            if (OriginalBody.enableInstancing || expected[0].enableInstancing || Renderer.alignment != alignment
                || Renderer.enableGPUInstancing != rendererGpuInstancing)
                throw new NotSupportedException("Mapped particle inputs changed their non-instanced Material or captured alignment/GPU selectors.");
            if (!ReferenceEquals(mesh, null) && (!mesh || Renderer.meshCount != 1 || Renderer.mesh != mesh))
                throw new NotSupportedException("A mapped particle mesh was replaced or retired.");
            Renderer.GetActiveVertexStreams(streams);
            if (ReadStreamLayout(streams) != streamLayout)
                throw new NotSupportedException("Mapped particle vertex streams changed after binding.");
            blocks.Validate(Renderer);
        }

        // The optional particle program also reads the required color. Unity
        // packs UV2 after UV in zw and AnimBlend in the next register.
        private static (bool normal, UvTail tail) ReadStreamLayout(List<ParticleSystemVertexStream> active)
        {
            bool normal = active.Count > 1 && active[1] == ParticleSystemVertexStream.Normal;
            int color = normal ? 2 : 1;
            int next = color + 2;
            if (active.Count >= next && active[0] == ParticleSystemVertexStream.Position
                && active[color] == ParticleSystemVertexStream.Color && active[color + 1] == ParticleSystemVertexStream.UV)
            {
                if (active.Count == next) return (normal, UvTail.None);
                if (active.Count == next + 1 && active[next] == ParticleSystemVertexStream.AnimFrame)
                    return (normal, UvTail.AnimFrame);
                if (active[next] == ParticleSystemVertexStream.UV2)
                {
                    if (active.Count == next + 1) return (normal, UvTail.Uv2);
                    if (active.Count == next + 2 && active[next + 1] == ParticleSystemVertexStream.AnimBlend)
                        return (normal, UvTail.Uv2WithBlend);
                }
            }
            throw new NotSupportedException("Mapped particles need position, optional normal, color and UV, optionally followed by AnimFrame or UV2 with optional AnimBlend.");
        }

        internal bool MatchesGeometry(NativeUrpMappedBillboardBody source)
            => mesh == source.mesh && alignment == source.alignment && rendererGpuInstancing == source.rendererGpuInstancing
                && streamLayout == source.streamLayout;

        // Retirement runs after suppression and does not require the now-invalid drawing role to be re-admitted.
        internal bool MatchesRetirementSlotShape(int count)
        { body.ValidateBorrowedInputs(); return count == expected.Length || permitNativeOmission && count == 1; }
        internal Material[] CopyExpectedSlots() => (Material[])expected.Clone();
        /// <summary>Returns a detached snapshot of geometry, native instance IDs, and the selected degraded mapping.</summary>
        public IReadOnlyDictionary<string, object> GetDiagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
            ["ParticleSystemId"] = System ? System.GetInstanceID() : 0,
            ["OriginalBodyId"] = OriginalBody ? OriginalBody.GetInstanceID() : 0,
            ["DormantTrailId"] = DormantTrail ? DormantTrail.GetInstanceID() : 0,
            ["MappedBodyId"] = mapping != null && mapping.Copy ? mapping.Copy.GetInstanceID() : 0,
            ["CapturedSourceSlotCount"] = body.OriginalSlots.Length, ["ActiveMaterialSlot"] = 0,
            ["Geometry"] = Renderer ? Renderer.renderMode.ToString() : "Unavailable", ["Outcome"] = "Degraded", ["Strategy"] = "MappedUrp",
            ["OriginalVertexColorReproduced"] = mapping?.Prepared.State.ParticleColor == true, ["OriginalSourceRecovered"] = false,
            ["FixedStockInputPackSha256"] = mapping?.Prepared.State.Surface == UrpMaterialFallbackSurface.PremultipliedAlpha
                ? PreparedUrpMaterialFallbackBundle.PremultipliedProgramPackSha256 : owner.Prepared.StockPackSha256, ["MaterialInstancing"] = false,
            ["CapturedRendererGpuInstancing"] = rendererGpuInstancing, ["ConsumedPropertyBlocks"] = blocks.Diagnostics()
        };
    }

    public sealed partial class LoadedUrpMaterialFallbackBundle
    {
        /// <summary>Captures an original billboard or single-mesh particle body without changing particle state.</summary>
        public NativeUrpMappedBillboardBody PrepareBillboardBody(GameObject root, ParticleSystemRenderer renderer)
        {
            CheckAlive();
            if (!root || !renderer) throw new NotSupportedException("Mapped Billboard preparation needs its actual owned root/renderer.");
            var slots = renderer.sharedMaterials;
            if (!NativeUrpMappedBillboardBody.HasSourceRole(renderer, renderer.GetComponent<ParticleSystem>(), slots))
                throw new NotSupportedException("Mapped particle preparation requires a complete billboard or single-mesh body with disabled trails.");
            var state = RequireBillboardOriginal(slots[0]);
            return new NativeUrpMappedBillboardBody(this, root, renderer, slots, null, permitNativeOmission: false, alphaTest: state.AlphaTest);
        }
        internal NativeUrpMappedBillboardBody BindBillboardBody(GameObject root, ParticleSystemRenderer renderer,
            Material[] originals, NativeUrpMaterialMappingReceipt mapping, bool nativeTarget)
        {
            CheckAlive(); var state = RequireBillboardOriginal(originals[0]);
            return new NativeUrpMappedBillboardBody(this, root, renderer, originals, mapping, nativeTarget, state.AlphaTest);
        }
        internal UrpMaterialFallbackState RequireBillboardOriginal(Material material)
        {
            CheckAlive();
            if (!material || !originals.TryGetValue(material, out var original))
                throw new NotSupportedException("Mapped Billboard body0 has no exact native source mapping recipe.");
            ValidateOriginal(original);
            var recipe = original.Prepared;
            // The authenticated premultiplied pack has the same four vertex programs
            // and material inputs as stock Unlit. Its fragments premultiply RGB only.
            if (recipe.EnableInstancing || material.enableInstancing || recipe.State.UsesOpaqueProgram
                || recipe.State.Surface == UrpMaterialFallbackSurface.PremultipliedAlpha
                    && Prepared.PremultipliedPackSha256 != PreparedUrpMaterialFallbackBundle.PremultipliedProgramPackSha256
                || !PreparedUrpMaterialFallbackBundle.IsSupportedStockPackSha256(Prepared.StockPackSha256))
                throw new NotSupportedException("Mapped Billboard inputs require a verified non-instanced stock Unlit vertex layout.");
            return recipe.State;
        }
    }
}
