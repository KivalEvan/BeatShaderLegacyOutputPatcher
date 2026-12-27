using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    public sealed partial class LegacyShaderRuntimeHost
    {
        private readonly List<NativeStockParticle> nativeStockParticles = new List<NativeStockParticle>();
        private long nativeStockParticleToken;

        private void BeginNativeStockParticles(Camera camera)
        {
            if (nativeStockParticles.Count == 0) return;
            if (renderCameraScopes.Count != 1 || renderContextScopes.Count != 1
                || !camera || camera.cameraType != CameraType.Game || !camera.stereoEnabled
                || camera.stereoTargetEye != StereoTargetEyeMask.Both || !XRSettings.enabled
                || XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.SinglePassInstanced
                || Shader.IsKeywordEnabled("SOFTPARTICLES_ON")) return;
            nativeStockParticleToken = CurrentOwnedCameraToken;
            for (int i = 0; i < nativeStockParticles.Count; i++)
                nativeStockParticles[i].Publish(camera);
        }

        private void RestoreNativeStockParticles()
        {
            if (nativeStockParticleToken == 0) return;
            for (int i = 0; i < nativeStockParticles.Count; i++)
                nativeStockParticles[i].Restore();
            nativeStockParticleToken = 0;
        }

        private bool NativeStockParticleCleanupPending(Client client)
        {
            for (int i = 0; i < nativeStockParticles.Count; i++)
            {
                var body = nativeStockParticles[i];
                if (body.Closing && (client == null || body.Owner == client)) return true;
            }
            return false;
        }

        private void PumpNativeStockParticleCleanup()
        {
            for (int i = nativeStockParticles.Count - 1; i >= 0; i--)
                if (nativeStockParticles[i].TryFinishClose()) nativeStockParticles.RemoveAt(i);
        }

        public sealed partial class Client
        {
            /// <summary>Uses one proved soft-off body in the primary SPI camera's stock transparent list.
            /// Other views keep the already-installed fallback. Call before activating the root.</summary>
            public NativeStockParticle RegisterNativeStockParticle(Camera camera, PreparedStoredParticleBody body,
                OriginalPreparedGraphCaptureLoadPlan plan, OriginalContentLease lease, NativeUrpMaterialMappingReceipt fallback)
                => host.Mutate(() =>
                {
                    CheckOpen();
                    if (body == null) throw new ArgumentNullException(nameof(body));
                    foreach (var entry in host.nativeStockParticles)
                        if (entry.Renderer == body.Renderer)
                            throw new InvalidOperationException("This particle renderer already has a native stock owner.");
                    var registration = new NativeStockParticle(this, camera, body, plan, lease, fallback);
                    host.nativeStockParticles.Add(registration);
                    host.AttachCallbacks();
                    return registration;
                });
        }

        /// <summary>One prepared stock draw selection with counters for observing actual scoped use.</summary>
        public sealed class NativeStockParticle : IDisposable
        {
            private static readonly ShaderTagId LightMode = new ShaderTagId("LightMode"), UpperLightMode = new ShaderTagId("LIGHTMODE");
            private static readonly int Soft = Shader.PropertyToID("_SoftParticlesEnabled"), TextureId = Shader.PropertyToID("_MainTex"),
                TintId = Shader.PropertyToID("_Color");
            private static readonly string[] Banks = { "UnityStereoGlobals", "UnityStereoViewBuffer", "UnityPerDraw", "$Globals" };
            private static readonly int[] BankIds = Array.ConvertAll(Banks, Shader.PropertyToID);
            private static readonly int[] ProtectedProperties = Array.ConvertAll(new[] { "unity_StereoMatrixV", "unity_StereoMatrixVP",
                "unity_ObjectToWorld" }, Shader.PropertyToID);
            internal readonly Client Owner;
            internal ParticleSystemRenderer Renderer => body.Renderer;
            private readonly Camera camera;
            private readonly UniversalAdditionalCameraData cameraData;
            private readonly UniversalRenderPipelineAsset pipeline;
            private readonly ScriptableRenderer renderer;
            private readonly PreparedStoredParticleBody body;
            private readonly NativeUrpMaterialMappingReceipt fallback;
            private readonly IDisposable shaderUse, fallbackUse;
            private readonly Material native;
            private readonly ParticleSystem particles;
            private readonly List<Material> slots = new List<Material>(1);
            private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
            private readonly KeyValuePair<string, bool>[] selectors;
            private bool published, disposed;
            internal bool Closing { get; private set; }
            /// <summary>Pumps host cleanup and reports whether this publication has fully retired.</summary>
            public bool IsDisposed { get { Owner.host.CheckThread(); Owner.host.CollectCleanup(); return disposed; } }
            /// <summary>Number of camera scopes in which the native particle material was published.</summary>
            public int PublishedScopes { get; private set; }
            /// <summary>Highest live particle count observed in a published camera scope.</summary>
            public int PeakParticles { get; private set; }

            internal NativeStockParticle(Client owner, Camera primary, PreparedStoredParticleBody body,
                OriginalPreparedGraphCaptureLoadPlan plan, OriginalContentLease lease, NativeUrpMaterialMappingReceipt fallback)
            {
                if (fallback == null) throw new ArgumentNullException(nameof(fallback));
                if (plan == null) throw new ArgumentNullException(nameof(plan));
                PinnedUrpContract.Validate();
                pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (!pipeline || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !primary
                    || !primary.TryGetComponent(out cameraData) || !cameraData.allowXRRendering
                    || cameraData.renderType != CameraRenderType.Base)
                    throw new NotSupportedException("Native particle selection needs a pinned D3D11 URP base XR camera.");
                renderer = cameraData.scriptableRenderer;
                camera = primary; Owner = owner; this.body = body; this.fallback = fallback;
                if (!Renderer || !body.SourceMaterial || body.SourceMaterial != fallback.Original
                    || !body.Carrier.UsesNativeTransparentTag || !body.Carrier.UsesStockStereoBank
                    || !(body.RenderMode == ParticleSystemRenderMode.Billboard || body.RenderMode == ParticleSystemRenderMode.Stretch))
                    throw new NotSupportedException("Only a proved single-slot soft-off stock transparent body can be registered.");
                var source = body.SourceMaterial;
                particles = Renderer.GetComponent<ParticleSystem>();
                if (!particles || !SlotIs(fallback.Copy) || source.renderQueue < (int)RenderQueue.Transparent
                    || !source.HasFloat(Soft) || !source.HasTexture(TextureId) || !source.HasColor(TintId) || !SourceInputsAreSafe())
                    throw new NotSupportedException("The native particle slot or live inputs differ from the prepared stock role.");
                selectors = new List<KeyValuePair<string, bool>>(body.MaterialPlan.MaterialKeywordStates).ToArray();
                fallbackUse = fallback.Retain();
                try
                {
                    shaderUse = plan.BorrowParticleForwardShader(lease, body.Carrier, out var shader);
                    native = new Material(source) { shader = shader, hideFlags = HideFlags.HideAndDontSave,
                        enableInstancing = false, renderQueue = source.renderQueue };
                    foreach (var keyword in shader.keywordSpace.keywords)
                        if (source.IsKeywordEnabled(keyword.name)) native.EnableKeyword(keyword.name); else native.DisableKeyword(keyword.name);
                    native.EnableKeyword("ASSET_PIPELINE_COMPATIBILITY");
                    native.EnableKeyword("STEREO_INSTANCING_ON");
                    var tag = shader.FindPassTagValue(0, LightMode);
                    if (tag == ShaderTagId.none) tag = shader.FindPassTagValue(0, UpperLightMode);
                    if (native.passCount != 1 || !string.Equals(tag.name, "SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("The prepared particle carrier does not expose one stock transparent pass.");
                }
                catch
                {
                    if (native) UnityEngine.Object.DestroyImmediate(native);
                    shaderUse?.Dispose();
                    fallbackUse.Dispose();
                    throw;
                }
            }

            private bool SlotIs(Material material)
            {
                Renderer.GetSharedMaterials(slots);
                bool exact = slots.Count == 1 && slots[0] == material;
                slots.Clear();
                return exact;
            }

            private bool SourceInputsAreSafe()
            {
                var source = body.SourceMaterial;
                if (source.GetFloat(Soft) != 0 || source.enableInstancing || !source.GetShaderPassEnabled("ForwardBase")) return false;
                foreach (string bank in Banks)
                    if (!source.GetConstantBuffer(bank).Equals(default(GraphicsBufferHandle))) return false;
                var texture = source.GetTexture(TextureId);
                if (texture && !(texture is Texture2D)) return false;
                if (!Renderer.HasPropertyBlock()) return true;
                Renderer.GetPropertyBlock(block, 0);
                if (block.isEmpty) Renderer.GetPropertyBlock(block);
                foreach (int id in BankIds)
                    if (block.HasConstantBuffer(id)) return false;
                foreach (int id in ProtectedProperties)
                    if (block.HasProperty(id) || block.HasBuffer(id) || block.HasConstantBuffer(id)) return false;
                texture = block.GetTexture(TextureId);
                return !texture || texture is Texture2D;
            }

            internal void Publish(Camera current)
            {
                if (Closing || current != camera || !cameraData || !cameraData.allowXRRendering
                    || cameraData.renderType != CameraRenderType.Base || cameraData.scriptableRenderer != renderer
                    || GraphicsSettings.currentRenderPipeline != pipeline || !Renderer || !particles || !body.SourceMaterial
                    || !fallback.Copy || !Renderer.enabled || Renderer.forceRenderingOff || !Renderer.gameObject.activeInHierarchy
                    || Renderer.renderMode != body.RenderMode || particles.trails.enabled) return;
                int count = particles.particleCount;
                if (count == 0 || !SlotIs(fallback.Copy) || !SourceInputsAreSafe()) return;
                var source = body.SourceMaterial;
                foreach (var selector in selectors)
                    if (source.IsKeywordEnabled(selector.Key) != selector.Value) return;
                if (source.shader != fallback.OriginalShader || source.renderQueue != native.renderQueue) return;
                var texture = source.GetTexture(TextureId);
                var scale = source.GetTextureScale(TextureId);
                var offset = source.GetTextureOffset(TextureId);
                var tint = source.GetColor(TintId);
                if (native.GetTexture(TextureId) != texture) native.SetTexture(TextureId, texture);
                if (!native.GetTextureScale(TextureId).Equals(scale)) native.SetTextureScale(TextureId, scale);
                if (!native.GetTextureOffset(TextureId).Equals(offset)) native.SetTextureOffset(TextureId, offset);
                if (!native.GetColor(TintId).Equals(tint)) native.SetColor(TintId, tint);
                Renderer.sharedMaterial = native;
                published = true;
                PublishedScopes++;
                PeakParticles = Math.Max(PeakParticles, count);
            }

            internal void Restore()
            {
                if (!published) return;
                if (Renderer && Renderer.sharedMaterial == native) Renderer.sharedMaterial = fallback.Copy;
                published = false;
            }

            internal void Close()
            {
                if (Closing) return;
                Restore();
                Closing = true;
                Owner.host.DestroyOwnedObject(native);
            }

            internal bool TryFinishClose()
            {
                if (!Closing || native) return false;
                shaderUse.Dispose();
                fallbackUse.Dispose();
                disposed = true;
                return true;
            }

            /// <summary>Restores the borrowed particle slot and requests deferred retirement of the owned publication.</summary>
            public void Dispose()
            {
                if (!Closing) Owner.host.Mutate(() => { Close(); return true; });
            }
        }
    }
}
