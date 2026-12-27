using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Current-scene diagnostic illumination, independent of historical source light selection.
    internal sealed class PreviewCurrentSceneShInputs
    {
        // SHCoefficients packs SHAr/g/b, SHBr/g/b and SHC into seven float4 values.
        private const int PackedCoefficientVectorCount = 7;
        private const int CoefficientVectorSizeBytes = 16;
        private readonly Material source;
        private readonly Shader shader;
        private readonly PreparedNamedCaptureSlot preparedSlot;
        private readonly PreparedCurrentRendererSlot publishedRendererSlot;
        private readonly RetainedStockCurrentPublication retainedSlot;
        private readonly PreparedCurrentProbeBinding preparedProbes;
        private readonly Material preparedCopy;
        private readonly Dictionary<PreviewMonoShaderContract.Field, int> fields = new Dictionary<PreviewMonoShaderContract.Field, int>();
        private readonly List<Material> materials = new List<Material>();
        private readonly Vector4[] coefficients = new Vector4[PackedCoefficientVectorCount];
        private Renderer owner;
        private Camera camera;
        private LightProbeUsage usage;
        private Transform anchor;
        private Vector3 samplePosition;
        private LightProbes probeSet;
        private int probeCount, frame = -1;
        private bool ambient;
        private SphericalHarmonicsL2 sampledProbe;
        private PreparedRegistrationValidation preparedValidationState;
        private bool RequiresStructuralValidation => preparedValidationState == null || preparedValidationState.RequiresStructuralValidation;
        internal void SetPreparedValidationState(PreparedRegistrationValidation state) => preparedValidationState = state;

        internal PreviewCurrentSceneShInputs(Material source)
        {
            this.source = source;
            shader = source.shader;
        }

        internal PreviewCurrentSceneShInputs(PreparedNamedCaptureSlot slot, Material copy, PreparedCurrentProbeBinding probes)
            : this(slot?.Owner.Source ?? throw new ArgumentNullException(nameof(slot)))
        {
            preparedSlot = slot; preparedCopy = copy;
            preparedProbes = probes ?? throw new ArgumentNullException(nameof(probes));
            preparedProbes.Validate(slot.Contract); slot.ValidateCurrentProbeState();
            if (!copy || copy.shader != slot.Owner.PrivateShader)
                throw new NotSupportedException("Current capture SH needs its exact owned private Material/Shader.");
        }

        internal PreviewCurrentSceneShInputs(Material source, PreparedCurrentRendererSlot slot, Material copy) : this(source)
        {
            publishedRendererSlot = slot ?? throw new ArgumentNullException(nameof(slot)); preparedCopy = copy;
            if (slot.Source != source || slot.Copy != copy) throw new NotSupportedException("Current skinned SH requires its exact private slot.");
            slot.ValidateBinding();
        }

        internal PreviewCurrentSceneShInputs(Material source, RetainedStockCurrentPublication slot) : this(source)
        {
            retainedSlot = slot ?? throw new ArgumentNullException(nameof(slot));
            if (slot.Use.Source != source) throw new NotSupportedException("Retained SH needs its exact original-array source slot.");
            slot.RequireLive();
        }

        internal static bool IsCoefficient(string name) => CoefficientIndex(name) >= 0;

        internal static bool HasFieldLayout(string bufferName, int bufferBytes, PreviewMonoShaderContract.Field field)
            => IsCoefficient(field.Name) && bufferName == "UnityLighting" && field.Type == 0 && field.Rows == 0
                && field.Components == 4 && field.Count == 1 && field.ArraySize == 0
                && field.Offset >= 0 && field.Offset % CoefficientVectorSizeBytes == 0 && field.Offset <= bufferBytes - CoefficientVectorSizeBytes;

        internal void AddField(string bufferName, int bufferBytes, PreviewMonoShaderContract.Field field)
        {
            int index = CoefficientIndex(field.Name);
            if (!HasFieldLayout(bufferName, bufferBytes, field) || source.HasProperty(field.Name))
                throw new NotSupportedException("Current scene SH requires an unexposed Float32x4 non-array UnityLighting coefficient at its preserved source address: " + field.Name + ".");
            fields.Add(field, index);
        }

        internal void AddPreparedField(string bufferName, int bufferBytes, PreviewMonoShaderContract.Field field)
        {
            int index = CoefficientIndex(field.Name);
            if (preparedProbes == null || !preparedProbes.SuppliesShField(bufferName, bufferBytes, field)
                || index < 0 || source.HasProperty(field.Name))
                throw new NotSupportedException("Current capture SH needs its exact certificate-owned alias/field without a source Material override.");
            fields.Add(field, index);
        }

        internal void Upload(Renderer renderer, int materialSlot, Camera currentCamera)
        {
            ValidateOwner(renderer, materialSlot, currentCamera);
            if ((preparedSlot != null || !RequiresStructuralValidation) && frame == Time.frameCount && owner == renderer && camera == currentCamera)
            {
                // A native RendererList already refers to these buffers. Preserve that
                // frame's sampled values rather than concealing a late producer change.
                ValidateDelivery(renderer, materialSlot, currentCamera); return;
            }
            var currentUsage = renderer.lightProbeUsage;
            if (RequiresStructuralValidation && currentUsage != LightProbeUsage.Off && currentUsage != LightProbeUsage.BlendProbes)
                throw new NotSupportedException("Current scene SH supports Off and classic BlendProbes; " + currentUsage + " requires its distinct native input provider.");
            if (RequiresStructuralValidation && currentUsage == LightProbeUsage.BlendProbes) ValidateClassicProbes();

            usage = currentUsage;
            probeSet = usage == LightProbeUsage.BlendProbes ? LightmapSettings.lightProbes : null;
            probeCount = probeSet ? probeSet.count : 0;
            // This getter belongs to the active scene; another loaded scene can
            // supply native interpolation even when the getter is null or empty.
            ambient = usage == LightProbeUsage.Off;
            anchor = ambient ? null : renderer.probeAnchor;
            samplePosition = ambient ? default : anchor ? anchor.position : renderer.bounds.center;
            if (!Finite(samplePosition)) throw new NotSupportedException("The current renderer SH sample position is not finite.");
            if (ambient) sampledProbe = RenderSettings.ambientProbe;
            else LightProbes.GetInterpolatedProbe(samplePosition, renderer, out sampledProbe);

            var packed = new SHCoefficients(sampledProbe);
            coefficients[0] = packed.SHAr; coefficients[1] = packed.SHAg; coefficients[2] = packed.SHAb;
            coefficients[3] = packed.SHBr; coefficients[4] = packed.SHBg; coefficients[5] = packed.SHBb; coefficients[6] = packed.SHC;
            for (int i = 0; i < coefficients.Length; ++i)
                if (!Finite(coefficients[i]))
                    throw new NotSupportedException("The current scene SH producer returned non-finite coefficients.");
            owner = renderer; camera = currentCamera; frame = Time.frameCount;
        }

        internal bool TryGetValue(PreviewMonoShaderContract.Field field, out Vector4 value)
        {
            if (!fields.TryGetValue(field, out int index)) { value = default; return false; }
            if (frame != Time.frameCount || !owner || !camera)
                throw new NotSupportedException("Current scene SH has no live renderer/camera snapshot for this frame.");
            value = coefficients[index]; return true;
        }

        internal void ValidateDelivery(Renderer renderer, int materialSlot, Camera currentCamera)
        {
            ValidateOwner(renderer, materialSlot, currentCamera);
            if (frame != Time.frameCount || owner != renderer || camera != currentCamera
                || RequiresStructuralValidation && renderer.lightProbeUsage != usage)
                throw new NotSupportedException("Current scene SH renderer/camera/frame ownership changed before submission.");
            if (!RequiresStructuralValidation) return;
            if (usage == LightProbeUsage.BlendProbes)
            {
                ValidateClassicProbes();
                var currentProbes = LightmapSettings.lightProbes;
                if (currentProbes != probeSet || (currentProbes ? currentProbes.count : 0) != probeCount)
                    throw new NotSupportedException("The current scene light-probe set changed before SH submission.");
            }
            if (ambient)
            {
                if (!sampledProbe.Equals(RenderSettings.ambientProbe))
                    throw new NotSupportedException("The current scene ambient probe changed before SH submission.");
            }
            else
            {
                if (renderer.probeAnchor != anchor || !(anchor ? anchor.position : renderer.bounds.center).Equals(samplePosition))
                    throw new NotSupportedException("The renderer SH probe anchor/sample position changed before submission.");
                LightProbes.GetInterpolatedProbe(samplePosition, renderer, out var currentProbe);
                var current = new SHCoefficients(currentProbe);
                foreach (int index in fields.Values)
                    if (!SameWords(coefficients[index], Coefficient(current, index)))
                        throw new NotSupportedException("The current scene interpolated SH coefficients changed before submission.");
            }
        }

        private void ValidateOwner(Renderer renderer, int materialSlot, Camera currentCamera)
        {
            if (retainedSlot != null)
            {
                retainedSlot.RequireLive();
                if (renderer != retainedSlot.Helper.Renderer || materialSlot != retainedSlot.Slot || currentCamera != retainedSlot.Camera
                    || !renderer.enabled || !renderer.gameObject.activeInHierarchy || !currentCamera.isActiveAndEnabled
                    || renderer.HasPropertyBlock() || renderer.lightProbeProxyVolumeOverride
                    || renderer.lightProbeUsage != LightProbeUsage.Off && renderer.lightProbeUsage != LightProbeUsage.BlendProbes)
                    throw new NotSupportedException("Retained SH lost its exact actual view/helper slot or acquired unsupported probe demand.");
                return;
            }
            if (!RequiresStructuralValidation)
            {
                if (!renderer || !currentCamera || owner && owner != renderer
                    || preparedSlot != null && (renderer != preparedSlot.PublishedRenderer || materialSlot != preparedSlot.Slot)
                    || publishedRendererSlot != null && (renderer != publishedRendererSlot.Renderer || materialSlot != publishedRendererSlot.Slot))
                    throw new NotSupportedException("Current SH sampling requires its retained renderer/slot and live camera.");
                return;
            }
            if (!source || source.shader != shader || !renderer || !(renderer is MeshRenderer) && publishedRendererSlot == null
                || !renderer.enabled || !renderer.gameObject.activeInHierarchy || !currentCamera || !currentCamera.isActiveAndEnabled
                || (currentCamera.cullingMask & (1 << renderer.gameObject.layer)) == 0 || owner && owner != renderer)
                throw new NotSupportedException("Current scene SH requires its original live MeshRenderer, Material/Shader and authorized camera draw.");
            if (publishedRendererSlot != null)
            {
                if (renderer != publishedRendererSlot.Renderer || materialSlot != publishedRendererSlot.Slot)
                    throw new NotSupportedException("Current skinned SH cannot be sampled for a different original slot.");
                publishedRendererSlot.ValidateBinding(); return;
            }
            if (preparedSlot != null)
            {
                if (renderer != preparedSlot.PublishedRenderer || materialSlot != preparedSlot.Slot)
                    throw new NotSupportedException("Current capture SH cannot be sampled for another registered renderer/slot.");
                preparedProbes.ValidateCopy(preparedCopy);
                preparedSlot.ValidatePublishedCopy(preparedCopy);
                return;
            }
            renderer.GetSharedMaterials(materials);
            if (materialSlot < 0 || materialSlot >= materials.Count || materials[materialSlot] != source || renderer.HasPropertyBlock())
                throw new NotSupportedException("Current scene SH requires the registered original Material slot without property-block overrides.");
        }

        internal static bool HasNonProxyInputs(Renderer renderer)
        {
            var mode = renderer.lightProbeUsage;
            return (mode == LightProbeUsage.Off || mode == LightProbeUsage.BlendProbes)
                && !renderer.lightProbeProxyVolumeOverride && renderer.lightmapIndex < 0 && renderer.realtimeLightmapIndex < 0;
        }

        internal static void ValidatePreparedRenderer(MeshRenderer renderer, RetainedTextureAnimation animation)
        {
            if (!renderer || renderer.GetType() != typeof(MeshRenderer) || renderer.HasPropertyBlock() && animation?.Renderer != renderer
                || !HasNonProxyInputs(renderer))
                throw new NotSupportedException("Current capture SH requires its unmodified nonproxy static renderer without lightmaps or property-block overrides.");
            ValidateClassicProbes();
        }

        private static void ValidateClassicProbes()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (!pipeline || pipeline.lightProbeSystem != LightProbeSystem.LegacyLightProbes)
                throw new NotSupportedException("Current scene BlendProbes SH requires the classic light-probe system; adaptive probe-volume sampling is a separate provider.");
        }

        private static int CoefficientIndex(string name)
        {
            switch (name)
            {
                case "unity_SHAr": return 0; case "unity_SHAg": return 1; case "unity_SHAb": return 2;
                case "unity_SHBr": return 3; case "unity_SHBg": return 4; case "unity_SHBb": return 5; case "unity_SHC": return 6;
                default: return -1;
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        private static bool Finite(Vector4 value) => Finite(value.x) && Finite(value.y) && Finite(value.z) && Finite(value.w);

        private static Vector4 Coefficient(SHCoefficients value, int index)
        {
            switch (index)
            {
                case 0: return value.SHAr; case 1: return value.SHAg; case 2: return value.SHAb;
                case 3: return value.SHBr; case 4: return value.SHBg; case 5: return value.SHBb;
                default: return value.SHC;
            }
        }

        private static bool SameWords(Vector4 expected, Vector4 actual)
        {
            for (int lane = 0; lane < 4; lane++)
                if (new FloatWord { Value = expected[lane] }.Bits != new FloatWord { Value = actual[lane] }.Bits) return false;
            return true;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatWord
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal int Bits;
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["RendererId"] = owner ? owner.GetInstanceID() : 0, ["MaterialId"] = source ? source.GetInstanceID() : 0,
            ["CameraId"] = camera ? camera.GetInstanceID() : 0, ["Frame"] = frame,
            ["LightProbeUsage"] = frame < 0 ? null : usage.ToString(), ["AmbientProbe"] = ambient,
            ["ProbeSetId"] = probeSet ? probeSet.GetInstanceID() : 0, ["ProbeCount"] = probeCount,
            ["ProbeAnchorId"] = anchor ? anchor.GetInstanceID() : 0,
            ["SamplePosition"] = ambient || frame < 0 ? null : new[] { samplePosition.x, samplePosition.y, samplePosition.z },
            ["Fields"] = fields.Select(pair => new { pair.Key.Name, pair.Key.Offset, pair.Key.Components,
                Value = frame < 0 ? null : new[] { coefficients[pair.Value].x, coefficients[pair.Value].y, coefficients[pair.Value].z, coefficients[pair.Value].w } }).ToArray(),
            ["PreparedCapturePrivateMaterialId"] = preparedCopy ? preparedCopy.GetInstanceID() : 0,
            ["AllCertifiedAliasFields"] = preparedProbes != null,
            ["Policy"] = "Current-scene ambient/classic renderer probe sampled in the authorized camera frame and packed by the installed SRP SHCoefficients helper at unchanged source addresses. The sealed capture route supplies every certified added compatibility SH alias and retains its exact published private slot. Historical lighting and GPU delivery remain unqualified."
        };
    }
}
