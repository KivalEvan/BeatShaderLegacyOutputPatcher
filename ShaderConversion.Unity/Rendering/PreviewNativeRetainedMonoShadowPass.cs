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
        private NativeRetainedMonoShadowPass nativeRetainedMonoShadowPass;
        private NativeRetainedMonoShadowRestore nativeRetainedMonoShadowRestore;
        private sealed class NativeShadowFrame : ContextItem
        {
            internal Vector4 SavedBias;
            internal bool Applied;
            public override void Reset() { SavedBias = default; Applied = false; }
        }
        private sealed class NativeRetainedMonoShadowRestore : ScriptableRenderPass
        {
            private sealed class Data { internal NativeShadowFrame State; }
            internal NativeRetainedMonoShadowRestore() { renderPassEvent = RenderPassEvent.AfterRenderingShadows; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                using (var builder = graph.AddUnsafePass<Data>("Restore native legacy shadow vectors", out var data))
                {
                    data.State = frameData.GetOrCreate<NativeShadowFrame>();
                    builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) => {
                        if (!d.State.Applied) return;
                        context.cmd.SetGlobalVector("unity_LightShadowBias", d.State.SavedBias);
                        d.State.Applied = false;
                    });
                }
            }
        }
        private sealed class NativeRetainedMonoShadowPass : ScriptableRenderPass
        {
            private const int MaximumCascades = 4;
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data
            {
                internal PreviewMonoShaderRuntime Owner;
                internal UniversalCameraData Camera;
                // Render Graph checks out this data separately for each recorded pass until execution finishes.
                internal readonly List<IPreviewRetainedMonoShadowInputs> Draws = new List<IPreviewRetainedMonoShadowInputs>();
                internal readonly ShadowSliceData[] Slices = new ShadowSliceData[MaximumCascades];
                internal VisibleLight Visible;
                internal int CascadeCount, LightIndex, Width, Height, Frame;
                internal long Generation;
                internal NativeShadowFrame State;
            }
            internal NativeRetainedMonoShadowPass(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; renderPassEvent = RenderPassEvent.BeforeRenderingShadows; }
            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null || !runtime.HasRetainedMonoShadows) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>();
                    if (!runtime.Authorize(camera.camera, camera.renderer, runtime.Generation)) throw new InvalidOperationException("Camera authority changed.");
                    using var drawLease = ListPool<IPreviewRetainedMonoShadowInputs>.Get(out var draws);
                    runtime.CollectRetainedMonoShadows(draws, native: true);
                    if (draws.Count == 0) return;
                    foreach (var draw in draws) draw.Validate("recording");
                    var lights = frameData.Get<UniversalLightData>();
                    var shadows = frameData.Get<UniversalShadowData>();
                    int index = lights.mainLightIndex;
                    if (index < 0 || index >= lights.visibleLights.Length || !shadows.supportsMainLightShadows)
                    { SkipShadowDraws(draws, "NoCurrentNativeShadowDemand"); return; }
                    var visible = lights.visibleLights[index]; var light = visible.light;
                    int count = shadows.mainLightShadowCascadesCount;
                    if (!light || !light.isActiveAndEnabled || light.type != LightType.Directional || light.cookie || light.shadows != LightShadows.Hard
                        || light.shadowStrength <= 0 || count < 1 || count > MaximumCascades || camera.renderType != CameraRenderType.Base)
                        throw new NotSupportedException("Native shadows require current hard directional cascades.");
                    if (!HasShadowCaster(draws, camera, light, lights))
                    { SkipShadowDraws(draws, "NativeCompanionDisabled"); return; }
                    var culling = frameData.Get<UniversalRenderingData>().cullResults;
                    if (!culling.GetShadowCasterBounds(index, out _))
                    { SkipShadowDraws(draws, "OutsideCurrentNativeShadowBounds"); return; }
                    int width = shadows.mainLightShadowmapWidth, height = shadows.mainLightShadowmapHeight;
                    if (width <= 0 || height <= 0) throw new NotSupportedException("Native shadow dimensions are invalid.");
                    int tile = ShadowUtils.GetMaxTileResolutionInAtlas(width, height, count);
                    if (count == 2) height >>= 1;
                    using var sliceLease = ListPool<ShadowSliceData>.Get(out var slices);
                    for (int at = 0; at < count; at++)
                    {
                        if (!ShadowUtils.ExtractDirectionalLightMatrix(ref culling, shadows, index, at, width, height, tile, light.shadowNearPlane, out _, out var slice))
                            throw new InvalidOperationException("Actual native shadow culling has no directional slice.");
                        var bias = ShadowUtils.GetShadowBias(ref visible, index, shadows, slice.projectionMatrix, tile);
                        if (float.IsNaN(bias.x) || float.IsInfinity(bias.x) || float.IsNaN(bias.y) || float.IsInfinity(bias.y)
                            || bias.x != 0 || bias.y != 0 || bias.z != (float)LightType.Directional || bias.w != 0) throw new NotSupportedException("Nonzero bias is held.");
                        slices.Add(slice);
                    }
                    using (var builder = graph.AddUnsafePass<Data>("Validate native shadow inputs and bridge legacy zero bias", out var data))
                    {
                        data.Owner = runtime; data.Camera = camera; data.Visible = visible;
                        data.Draws.Clear(); data.Draws.AddRange(draws);
                        slices.CopyTo(data.Slices); data.CascadeCount = count;
                        data.LightIndex = index; data.Width = width; data.Height = height;
                        data.Frame = Time.frameCount; data.Generation = runtime.Generation;
                        data.State = frameData.GetOrCreate<NativeShadowFrame>();
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) => {
                            d.Owner.EnterCallback();
                            try
                            {
                                if (d.Frame != Time.frameCount || !d.Owner.Authorize(d.Camera.camera, d.Camera.renderer, d.Generation))
                                    throw new InvalidOperationException("Native shadow inputs lost current-frame ownership.");
                                foreach (var draw in d.Draws)
                                {
                                    if (!draw.Casts(d.Camera.camera, d.Visible.light, false)) throw new InvalidOperationException("Authored casting demand changed.");
                                    for (int at = 0; at < d.CascadeCount; at++)
                                        draw.Upload(context.cmd, d.Camera.camera, d.Visible, d.LightIndex, d.Slices[at], at, d.CascadeCount, d.Width, d.Height);
                                    draw.Executed(); // CPU observation only; no custom upload/draw.
                                }
                                // Only XY are consumed by these authenticated shadow stages. Preserve ZW and
                                // restore the complete API-visible value after native shadows.
                                // This setter's actual native CB delivery remains unproven.
                                d.State.SavedBias = Shader.GetGlobalVector("unity_LightShadowBias");
                                var legacyBias = d.State.SavedBias; legacyBias.x = 0; legacyBias.y = 1;
                                d.State.Applied = true;
                                context.cmd.SetGlobalVector("unity_LightShadowBias", legacyBias);

                            }
                            catch (Exception error)
                            {
                                if (d.State.Applied) context.cmd.SetGlobalVector("unity_LightShadowBias", d.State.SavedBias);
                                        d.State.Applied = false;
                                d.Owner.Failed(error); throw;
                            }
                            finally { d.Owner.ExitCallback(); }
                        });
                    }
                }
                catch (Exception error) { runtime.Failed(error); throw; }
                finally { runtime.ExitCallback(); }
            }
        }
    }
}
