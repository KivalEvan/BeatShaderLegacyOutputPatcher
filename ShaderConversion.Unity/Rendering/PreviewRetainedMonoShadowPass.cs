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
        private RetainedMonoShadowPass retainedMonoShadowPass;

        private static void SkipShadowDraws(List<IPreviewRetainedMonoShadowInputs> draws, string reason)
        {
            foreach (var draw in draws) draw.Skipped(reason);
        }

        private static bool HasShadowCaster(List<IPreviewRetainedMonoShadowInputs> draws, UniversalCameraData camera, Light light, UniversalLightData lights)
        {
            foreach (var draw in draws)
                if (draw.Casts(camera.camera, light, lights.supportsLightLayers)) return true;
            return false;
        }

        // URP 17.3 records this boundary after its real shadow atlas and camera-property restoration,
        // before XR StartSinglePass. The source-MONO draw needs neither StopSinglePass nor a replacement atlas.
        private sealed class RetainedMonoShadowPass : ScriptableRenderPass
        {
            private readonly PreviewMonoShaderRendererFeature feature;
            private sealed class Data
            {
                internal Snapshot Snapshot;
            }
            private struct Cascade
            {
                internal ShadowSliceData Slice;
                internal Vector4 EffectiveBias;
            }

            // Both passes borrow the same sealed draw and cascade lists for this recording.
            private readonly struct Snapshot
            {
                internal readonly PreviewMonoShaderRuntime Owner;
                internal readonly UniversalCameraData Camera;
                internal readonly UniversalLightData Lights;
                internal readonly UniversalShadowData Shadows;
                internal readonly List<IPreviewRetainedMonoShadowInputs> Draws;
                internal readonly List<Cascade> Cascades;
                internal readonly TextureHandle Atlas;
                internal readonly VisibleLight Visible;
                internal readonly int Frame, LightIndex, Width, Height, CullingMask, RenderingLayers;
                internal readonly LightShadows ShadowMode;
                internal readonly float NearPlane;
                internal readonly Vector3 CameraPosition;
                internal readonly Matrix4x4 LightTransform;
                internal readonly long Generation;

                internal Snapshot(PreviewMonoShaderRuntime owner, UniversalCameraData camera, UniversalLightData lights,
                    UniversalShadowData shadows, List<IPreviewRetainedMonoShadowInputs> draws, List<Cascade> cascades,
                    TextureHandle atlas, VisibleLight visible, int lightIndex, int width, int height, long generation)
                {
                    Owner = owner; Camera = camera; Lights = lights; Shadows = shadows; Draws = draws;
                    Cascades = cascades; Atlas = atlas; Visible = visible;
                    Frame = Time.frameCount; LightIndex = lightIndex; Width = width; Height = height; Generation = generation;
                    var light = visible.light;
                    NearPlane = light.shadowNearPlane; CullingMask = light.cullingMask; RenderingLayers = light.renderingLayerMask;
                    ShadowMode = light.shadows; CameraPosition = camera.camera.transform.position;
                    LightTransform = light.transform.localToWorldMatrix;
                }
            }
            internal RetainedMonoShadowPass(PreviewMonoShaderRendererFeature feature)
            { this.feature = feature; renderPassEvent = RenderPassEvent.AfterRenderingShadows; }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var runtime = feature.owner; if (runtime == null || !runtime.HasRetainedMonoShadows) return;
                runtime.EnterCallback();
                try
                {
                    var camera = frameData.Get<UniversalCameraData>(); long generation = runtime.Generation;
                    if (!runtime.Authorize(camera.camera, camera.renderer, generation))
                        throw new NotSupportedException("Retained-MONO shadow recording lost its exact camera authority.");
                    var rendering = frameData.Get<UniversalRenderingData>(); var lights = frameData.Get<UniversalLightData>();
                    var shadows = frameData.Get<UniversalShadowData>(); var resources = frameData.Get<UniversalResourceData>();
                    var atlas = resources.mainShadowsTexture;
                    int lightIndex = lights.mainLightIndex, cascades = shadows.mainLightShadowCascadesCount;
                    var draws = frameData.GetOrCreate<FrameLists<IPreviewRetainedMonoShadowInputs>>().Rent();
                    runtime.CollectRetainedMonoShadows(draws, native: false);
                    if (draws.Count == 0) return;
                    foreach (var draw in draws) draw.Validate("recording");
                    if (lightIndex < 0 || lightIndex >= lights.visibleLights.Length)
                    { SkipShadowDraws(draws, "NoCurrentMainLight"); return; }
                    var visible = lights.visibleLights[lightIndex]; var light = visible.light;
                    if (!light || !light.isActiveAndEnabled || !shadows.supportsMainLightShadows || light.shadows == LightShadows.None || light.shadowStrength <= 0)
                    { SkipShadowDraws(draws, "NoCurrentMainLightShadowDemand"); return; }
                    if (!HasShadowCaster(draws, camera, light, lights))
                    { SkipShadowDraws(draws, "AuthoredCastingOffOrPassDisabledOrOutsideCurrentLightMasks"); return; }
                    if (!atlas.IsValid()) { SkipShadowDraws(draws, "NoCurrentMainLightAtlas"); return; }
                    if (camera.renderType != CameraRenderType.Base || cascades < 1 || cascades > 4
                        || visible.lightType != LightType.Directional || light.type != LightType.Directional
                        || light.cookie || shadows.bias == null || lightIndex >= shadows.bias.Count || !Finite(light.shadowNearPlane))
                        throw new NotSupportedException("Retained-MONO shadows require the actual active shadowing directional light and its current near-plane/bias data.");
                    var info = graph.GetRenderTargetInfo(atlas); var descriptor = graph.GetTextureDesc(atlas);
                    // URP retains the public square request but packs two cascades into an actual half-height attachment.
                    int width = info.width, height = info.height;
                    if (width == 1 && height == 1) { SkipShadowDraws(draws, "NativeMainLightAtlasEmpty"); return; }
                    if (shadows.mainLightShadowmapWidth <= 0 || shadows.mainLightShadowmapHeight <= 0)
                        throw new NotSupportedException("Retained-MONO shadow atlas has no valid current nominal dimensions.");
                    // URP computes tile size from the nominal atlas, before its two-cascade height reduction.
                    int tile = ShadowUtils.GetMaxTileResolutionInAtlas(shadows.mainLightShadowmapWidth, shadows.mainLightShadowmapHeight, cascades);
                    if (descriptor.dimension != TextureDimension.Tex2D || (int)descriptor.depthBufferBits == 0 || info.volumeDepth != 1 || info.msaaSamples != 1
                        || width <= 0 || tile <= 0 || shadows.mainLightShadowmapWidth != width
                        || (cascades == 2 ? shadows.mainLightShadowmapHeight >> 1 : shadows.mainLightShadowmapHeight) != height)
                        throw new NotSupportedException("Retained-MONO shadow atlas does not match the current directional cascade 2D depth layout.");
                    var cascadeSnapshots = frameData.GetOrCreate<FrameLists<Cascade>>().Rent(); var cull = rendering.cullResults;
                    for (int cascade = 0; cascade < cascades; cascade++)
                    {
                        if (!ShadowUtils.ExtractDirectionalLightMatrix(ref cull, shadows, lightIndex, cascade, width, height, tile,
                            light.shadowNearPlane, out _, out var slice))
                            throw new NotSupportedException("The current directional culling result did not produce the actual shadow slice.");
                        if (slice.offsetX != (cascade % 2) * tile || slice.offsetY != (cascade / 2) * tile || slice.resolution != tile
                            || slice.offsetX + tile > width || slice.offsetY + tile > height
                            || !PreviewMonoBindings.Valid(slice.viewMatrix) || !PreviewMonoBindings.Valid(slice.projectionMatrix))
                            throw new NotSupportedException("Retained-MONO shadow slice lost its actual directional matrix/tile contract.");
                        var bias = ShadowUtils.GetShadowBias(ref visible, lightIndex, shadows, slice.projectionMatrix, tile);
                        RequireZeroDirectionalBias(bias);
                        cascadeSnapshots.Add(new Cascade { Slice = slice, EffectiveBias = bias });
                    }
                    var snapshot = new Snapshot(runtime, camera, lights, shadows, draws, cascadeSnapshots, atlas, visible,
                        lightIndex, width, height, generation);
                    using var bufferLease = ListPool<BufferHandle>.Get(out var buffers);
                    using (ListPool<GraphicsBuffer>.Get(out var shadowBuffers))
                    {
                        for (int cascade = 0; cascade < cascades; cascade++)
                            foreach (var draw in draws) draw.CollectBuffers(cascade, shadowBuffers);
                        foreach (var buffer in shadowBuffers) buffers.Add(graph.ImportBuffer(buffer));
                    }
                    using (var builder = graph.AddUnsafePass<Data>("Controlled retained-MONO shadow uploads", out var data))
                    {
                        data.Snapshot = snapshot;
                        foreach (var buffer in buffers) builder.UseBuffer(buffer, AccessFlags.Write);
                        builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, UnsafeGraphContext context) => Upload(d.Snapshot, context.cmd));
                    }
                    using (var builder = graph.AddRasterRenderPass<Data>("Controlled retained-MONO directional shadow", out var data))
                    {
                        data.Snapshot = snapshot;
                        foreach (var buffer in buffers) builder.UseBuffer(buffer, AccessFlags.Read);
                        // The graph owns target binding and Load/Store preservation of URP's current atlas.
                        builder.SetRenderAttachmentDepth(atlas, AccessFlags.ReadWrite);
                        builder.AllowGlobalStateModification(true); builder.AllowPassCulling(false);
                        builder.SetRenderFunc(static (Data d, RasterGraphContext context) => Execute(d.Snapshot, context.cmd));
                    }
                }
                catch (Exception error) { runtime.Failed(error); throw; }
                finally { runtime.ExitCallback(); }
            }

            private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            private static void RequireZeroDirectionalBias(Vector4 bias)
            {
                if (!Finite(bias.x) || !Finite(bias.y) || bias.x != 0 || bias.y != 0 || bias.z != (float)LightType.Directional || bias.w != 0)
                    throw new NotSupportedException("Retained-MONO directional bias supports only actual effective depth/normal zero; nonzero and punctual mappings remain held.");
            }

            private static Light ValidateCurrent(in Snapshot data)
            {
                if (!data.Owner.Authorize(data.Camera.camera, data.Camera.renderer, data.Generation) || data.Frame != Time.frameCount
                    || data.Lights.mainLightIndex != data.LightIndex || data.Shadows.mainLightShadowCascadesCount != data.Cascades.Count)
                    throw new NotSupportedException("Retained-MONO shadow execution lost its current frame, camera or cascade authority.");
                var light = data.Visible.light;
                if (!light || !light.isActiveAndEnabled || light.type != LightType.Directional || light.shadows != data.ShadowMode
                    || light.shadowStrength <= 0 || light.cookie || light.shadowNearPlane != data.NearPlane
                    || light.cullingMask != data.CullingMask || light.renderingLayerMask != data.RenderingLayers
                    || light.transform.localToWorldMatrix != data.LightTransform
                    || data.Camera.camera.transform.position != data.CameraPosition)
                    throw new NotSupportedException("The current directional shadow light/camera changed after culling.");
                foreach (var draw in data.Draws) draw.Validate("recording");
                return light;
            }

            private static void ValidateBias(in Snapshot data, int cascade)
            {
                var slice = data.Cascades[cascade].Slice; var visible = data.Visible;
                var bias = ShadowUtils.GetShadowBias(ref visible, data.LightIndex, data.Shadows, slice.projectionMatrix, slice.resolution);
                RequireZeroDirectionalBias(bias);
                if (bias != data.Cascades[cascade].EffectiveBias) throw new NotSupportedException("The actual effective directional bias changed after recording.");
            }

            private static void Upload(in Snapshot data, UnsafeCommandBuffer command)
            {
                data.Owner.EnterCallback();
                try
                {
                    var light = ValidateCurrent(data);
                    for (int cascade = 0; cascade < data.Cascades.Count; cascade++)
                    {
                        ValidateBias(data, cascade);
                        foreach (var draw in data.Draws)
                        {
                            if (!draw.Casts(data.Camera.camera, light, data.Lights.supportsLightLayers)) continue;
                            draw.Upload(command, data.Camera.camera, data.Visible, data.LightIndex, data.Cascades[cascade].Slice, cascade,
                                data.Cascades.Count, data.Width, data.Height);
                        }
                    }
                }
                catch (Exception error) { data.Owner.Failed(error); throw; }
                finally { data.Owner.ExitCallback(); }
            }

            private static void Execute(in Snapshot data, RasterCommandBuffer command)
            {
                data.Owner.EnterCallback();
                bool changedRasterState = false;
                try
                {
                    var light = ValidateCurrent(data);
                    RTHandle atlas = data.Atlas;
                    if (atlas?.rt == null || atlas.rt.dimension != TextureDimension.Tex2D || atlas.rt.width != data.Width
                        || atlas.rt.height != data.Height || atlas.rt.volumeDepth != 1 || atlas.rt.antiAliasing != 1 || atlas.rt.depth <= 0)
                        throw new NotSupportedException("The retained-MONO shadow lost its exact current native depth atlas attachment.");
                    for (int cascade = 0; cascade < data.Cascades.Count; cascade++)
                    {
                        var slice = data.Cascades[cascade].Slice;
                        ValidateBias(data, cascade);
                        changedRasterState = true;
                        command.SetGlobalDepthBias(1, 2.5f); // Same raster bias and restoration as URP 17.3 RenderShadowSlice.
                        command.SetViewport(new Rect(slice.offsetX, slice.offsetY, slice.resolution, slice.resolution));
                        command.EnableScissorRect(new Rect(slice.offsetX, slice.offsetY, slice.resolution, slice.resolution));
                        command.SetViewProjectionMatrices(slice.viewMatrix, slice.projectionMatrix);
                        foreach (var draw in data.Draws)
                        {
                            if (!draw.Casts(data.Camera.camera, light, data.Lights.supportsLightLayers)) continue;
                            draw.Submit(command, cascade);
                        }
                    }
                    foreach (var draw in data.Draws) draw.Executed();
                }
                catch (Exception error) { data.Owner.Failed(error); throw; }
                finally
                {
                    try
                    {
                        if (changedRasterState)
                        {
                            command.DisableScissorRect(); command.SetGlobalDepthBias(0, 0);
                            // SetViewProjectionMatrices changes Unity's scalar raster matrices. The private buffer banks never
                            // change camera globals or XR array constants, so restoring the current raw camera pair is sufficient.
                            command.SetViewProjectionMatrices(data.Camera.GetViewMatrix(), data.Camera.GetProjectionMatrix());
                            command.SetViewport(data.Camera.xr.enabled ? data.Camera.xr.GetViewport() : data.Camera.camera.pixelRect);
                        }
                    }
                    finally { data.Owner.ExitCallback(); }
                }
            }

        }
    }
}
