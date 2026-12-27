using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // URP 17.3 SetupPerCameraShaderConstants formula at this owned upload boundary.
    // This is neither the historical raw frame group nor a queued Shader-global read.
    internal sealed class PreviewCurrentUrpIndirectSpecularInputs
    {
        private readonly PreparedNamedCaptureSlot slot;
        private readonly Material copy;
        private readonly Shader shader;
        private Renderer renderer;
        private Camera camera;
        private Vector3 zeroth;
        private float intensity;
        private ColorSpace colorSpace;
        private Vector4 value;
        private int frame = -1;

        internal PreviewCurrentUrpIndirectSpecularInputs(PreparedNamedCaptureSlot slot, Material copy, PreparedCurrentProbeBinding proof)
        {
            this.slot = slot ?? throw new ArgumentNullException(nameof(slot)); this.copy = copy;
            if (proof?.IndirectSpecular == null || !proof.IndirectSpecular.BelongsTo(slot.Contract.Report))
                throw new NotSupportedException("Current indirect specular needs its exact separately certified capture owner.");
            if (!copy || copy.shader != slot.Owner.PrivateShader)
                throw new NotSupportedException("Current indirect specular needs its exact owned private Material/Shader.");
            shader = copy.shader;
        }

        internal void Upload(Renderer actualRenderer, int materialSlot, Camera actualCamera)
        {
            ValidateOwner(actualRenderer, materialSlot, actualCamera);
            var ambient = RenderSettings.ambientProbe;
            var currentZeroth = new Vector3(ambient[0, 0], ambient[1, 0], ambient[2, 0]);
            float currentIntensity = RenderSettings.reflectionIntensity;
            var currentSpace = QualitySettings.activeColorSpace;
            if (!Finite(currentZeroth.x) || !Finite(currentZeroth.y) || !Finite(currentZeroth.z) || !Finite(currentIntensity))
                throw new NotSupportedException("Current URP indirect-specular producer returned non-finite inputs.");
            if (frame == Time.frameCount)
            {
                if (!Same(zeroth.x, currentZeroth.x) || !Same(zeroth.y, currentZeroth.y) || !Same(zeroth.z, currentZeroth.z)
                    || !Same(intensity, currentIntensity) || colorSpace != currentSpace)
                    throw new NotSupportedException("Current indirect-specular upload inputs changed after this camera/frame was queued.");
                return;
            }
            var color = CoreUtils.ConvertLinearToActiveColorSpace(new Color(currentZeroth.x, currentZeroth.y, currentZeroth.z) * currentIntensity);
            if (!Finite(color.r) || !Finite(color.g) || !Finite(color.b))
                throw new NotSupportedException("Current URP indirect-specular conversion returned non-finite RGB.");
            zeroth = currentZeroth; intensity = currentIntensity; colorSpace = currentSpace;
            value = new Vector4(color.r, color.g, color.b, color.a);
            renderer = actualRenderer; camera = actualCamera; frame = Time.frameCount;
        }

        internal Vector4 Value(Renderer actualRenderer, int materialSlot, Camera actualCamera)
        { ValidateDelivery(actualRenderer, materialSlot, actualCamera); return value; }

        internal void ValidateDelivery(Renderer actualRenderer, int materialSlot, Camera actualCamera)
        {
            ValidateOwner(actualRenderer, materialSlot, actualCamera);
            if (frame != Time.frameCount || renderer != actualRenderer || camera != actualCamera)
                throw new NotSupportedException("Current indirect specular has no uploaded snapshot for this exact camera/frame/slot.");
        }

        private void ValidateOwner(Renderer actualRenderer, int materialSlot, Camera actualCamera)
        {
            if (!actualRenderer || actualRenderer != slot.PublishedRenderer || materialSlot != slot.Slot || !actualCamera
                || !copy || !shader || copy.shader != shader || renderer && renderer != actualRenderer || camera && camera != actualCamera)
                throw new NotSupportedException("Current indirect specular lost its exact per-view capture renderer, slot, Material or camera.");
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["Policy"] = CurrentIndirectSpecularPolicy.UrpEnvironmentFallback.ToString(), ["SamplingBoundary"] = "Owned camera upload",
            ["Frame"] = frame, ["CameraId"] = camera ? camera.GetInstanceID() : 0,
            ["RendererId"] = renderer ? renderer.GetInstanceID() : 0, ["MaterialId"] = copy ? copy.GetInstanceID() : 0,
            ["AmbientZerothRgb"] = new[] { zeroth.x, zeroth.y, zeroth.z }, ["ReflectionIntensity"] = intensity,
            ["ActiveColorSpace"] = colorSpace.ToString(), ["UploadedRgb"] = new[] { value.x, value.y, value.z },
            ["ProvidedRgbLaneMask"] = 7, ["HistoricalFrameGroupFulfilled"] = false, ["EngineQueuedGlobalSnapshotClaimed"] = false
        };

        [StructLayout(LayoutKind.Explicit)]
        private struct Word
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal uint Bits;
        }
        private static bool Same(float first, float second) => new Word { Value = first }.Bits == new Word { Value = second }.Bits;
        private static bool Finite(float number) => !float.IsNaN(number) && !float.IsInfinity(number);
    }
}
