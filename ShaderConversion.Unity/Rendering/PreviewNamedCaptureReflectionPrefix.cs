using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoShaderRendererFeature
    {
        private sealed class NamedCaptureReflectionPrefix : ContextItem
        {
            private int frame, cameraId;
            private long generation;
            private TextureHandle color;
            private readonly List<PreviewMonoShaderRegistration.Draw> draws = new List<PreviewMonoShaderRegistration.Draw>();
            private readonly HashSet<PreviewMonoShaderRegistration.Draw> submitted = new HashSet<PreviewMonoShaderRegistration.Draw>();

            public override void Reset()
            {
                draws.Clear(); submitted.Clear();
                frame = -1; cameraId = 0; generation = 0; color = default;
            }

            internal void Record(PreviewMonoShaderRuntime runtime, UniversalCameraData camera,
                TextureHandle color, List<PreviewMonoShaderRegistration.Draw> opaqueDraws, RenderPassEvent recordedEvent)
            {
                var partition = runtime.NullableStockCapturePartition;
                if (!runtime.HasNullableReflectionCaptureCohort || partition == null || partition.IsOpaque
                    || recordedEvent != Pass.OpaqueEvent || recordedEvent >= partition.PreparationEvent)
                    throw new NotSupportedException("The current reflection list is not the opaque prefix of this exact transparent stock-capture camera.");
                frame = Time.frameCount; cameraId = camera.camera.GetInstanceID(); generation = runtime.Generation; this.color = color;
                foreach (var draw in opaqueDraws)
                {
                    if (!draw.NativeReflection) continue;
                    if (draw.Bindings.Contract.CurrentUrpForward == null || draw.Bindings.Contract.Capture != null)
                        throw new NotSupportedException("The recorded reflection prefix contains a list with a distinct capture or unqualified source role.");
                    draws.Add(draw);
                }
            }

            internal void ValidateFrame(PreviewMonoShaderRuntime runtime, UniversalCameraData camera, TextureHandle currentColor)
            {
                if (frame != Time.frameCount || cameraId != camera.camera.GetInstanceID() || generation != runtime.Generation
                    || !color.Equals(currentColor) || !runtime.HasNullableReflectionCaptureCohort
                    || runtime.NullableStockCapturePartition.IsOpaque)
                    throw new NotSupportedException("The current reflection/capture cohort lost its same-frame camera, color attachment, generation or transparent partition.");
            }

            internal void Submitted(List<PreviewMonoShaderRegistration.Draw> current)
            {
                if (frame != Time.frameCount || current.Count == 0)
                    throw new NotSupportedException("A reflection prefix submission belongs to another frame or has no recorded source draws.");
                foreach (var draw in current)
                    if (!draws.Contains(draw) || !draw.NativeReflection || !submitted.Add(draw) || draw.LastQueuedFrame != frame)
                        throw new NotSupportedException("A current reflection list was duplicated or submitted outside its exact recorded named-capture prefix.");
            }

            internal void RequireSubmitted(PreviewMonoShaderRuntime runtime, UniversalCameraData camera, TextureHandle currentColor)
            {
                ValidateFrame(runtime, camera, currentColor);
                using (ListPool<PreviewMonoShaderRegistration.Draw>.Get(out var selected))
                {
                    runtime.PrepareDraws(camera, false, selected);
                    int index = 0;
                    foreach (var draw in selected)
                    {
                        if (!draw.NativeReflection) continue;
                        if (index >= draws.Count || !ReferenceEquals(draw, draws[index++]))
                            throw PrefixChanged();
                    }
                    if (index != draws.Count || submitted.Count != draws.Count) throw PrefixChanged();
                }
                foreach (var draw in draws)
                    if (draw.LastQueuedFrame != frame || draw.Source.ComputeCRC() != draw.SourceCrc
                        || !draw.Renderer.localToWorldMatrix.Equals(draw.UploadedTransform)
                        || draw.UploadedRendererInverse.HasValue && !draw.Renderer.worldToLocalMatrix.Equals(draw.UploadedRendererInverse.Value))
                        throw new NotSupportedException("A source reflection renderer or Material changed after submission and before the shared named capture.");
            }

            private static NotSupportedException PrefixChanged()
                => new NotSupportedException("The shared named capture precedes its complete current reflection prefix or the selected source membership changed.");
        }
    }
}
