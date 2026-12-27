using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // RendererList resource identities must exist while its Material is recorded.
    // Graph writes change these owned textures' contents, never their identity.
    internal sealed class PreviewNativeRoleTexture
    {
        private readonly HashSet<PreviewMonoBindings> users = new HashSet<PreviewMonoBindings>();
        private readonly RenderTextureDescriptor descriptor;
        private readonly FilterMode filter;
        private readonly TextureWrapMode wrap;
        private int lastReferencedFrame = -1;
        private bool requiresStructuralValidation = true;
        internal RTHandle Handle { get; private set; }
        internal PreviewNativeRoleTexture(RenderTextureDescriptor descriptor, FilterMode filter, TextureWrapMode wrap, string name)
        {
            this.descriptor = descriptor; this.filter = filter; this.wrap = wrap;
            var texture = new RenderTexture(descriptor) { name = name, hideFlags = HideFlags.HideAndDontSave,
                filterMode = filter, wrapMode = wrap };
            try
            {
                if (!texture.Create()) throw new NotSupportedException("The exact native role texture allocation failed.");
                Handle = RTHandles.Alloc(texture, transferOwnership: true);
                ValidateAllocation();
            }
            catch
            {
                if (Handle != null) { Handle.Release(); Handle = null; }
                else UnityEngine.Object.Destroy(texture);
                throw;
            }
        }
        internal void Reference(int width, int height, GraphicsFormat format, TextureDimension dimension,
            int slices, FilterMode requestedFilter, TextureWrapMode requestedWrap, IReadOnlyList<PreviewMonoBindings> bindings)
        {
            users.RemoveWhere(binding => binding.IsReleased);
            // Only these inputs vary in AcquireNativeRoleTexture. ValueType.Equals on
            // RenderTextureDescriptor boxes the descriptor and several fields on Mono.
            if (width != descriptor.width || height != descriptor.height || dimension != descriptor.dimension
                || slices != descriptor.volumeDepth || requestedFilter != filter || requestedWrap != wrap
                || format != (descriptor.graphicsFormat == GraphicsFormat.None ? descriptor.depthStencilFormat : descriptor.graphicsFormat))
                throw new NotSupportedException("A recorded native role texture changed its expected allocation.");
            for (int i = 0; i < bindings.Count; ++i)
            {
                var binding = bindings[i];
                if (binding.IsReleased) throw new NotSupportedException("A released native role Material cannot acquire a texture lease.");
                users.Add(binding);
            }
            if (users.Count == 0) throw new NotSupportedException("An owned native role texture needs exact live Material users.");
            requiresStructuralValidation = false;
            foreach (var binding in users)
                if (binding.RequiresStructuralValidation) { requiresStructuralValidation = true; break; }
            ValidateAllocation();
            lastReferencedFrame = Time.frameCount;
        }
        internal void ValidateAllocation()
        {
            if (!Handle?.rt) throw new ObjectDisposedException(nameof(PreviewNativeRoleTexture));
            if (!requiresStructuralValidation) return;
            if (Handle.rt.descriptor.width != descriptor.width
                || Handle.rt.descriptor.height != descriptor.height || Handle.rt.dimension != descriptor.dimension
                || Handle.rt.volumeDepth != descriptor.volumeDepth || Handle.rt.antiAliasing != 1
                || Handle.rt.graphicsFormat != descriptor.graphicsFormat || Handle.rt.depthStencilFormat != descriptor.depthStencilFormat
                || Handle.rt.useMipMap || Handle.rt.useDynamicScale || Handle.rt.useDynamicScaleExplicit || Handle.useScaling
                || Handle.rt.filterMode != filter || Handle.rt.wrapMode != wrap)
                throw new NotSupportedException("A recorded native role texture changed allocation. Unregister and drain its users before changing target size/format/eye layout.");
        }
        internal bool TryRelease()
        {
            users.RemoveWhere(binding => binding.IsReleased);
            if (Handle == null) return true;
            if (Time.frameCount <= lastReferencedFrame || users.Count != 0) return false;
            Handle.Release(); Handle = null; return true;
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["TextureId"] = Handle?.rt ? Handle.rt.GetInstanceID() : 0, ["Width"] = descriptor.width, ["Height"] = descriptor.height,
            ["Dimension"] = descriptor.dimension.ToString(), ["Slices"] = descriptor.volumeDepth,
            ["ColorFormat"] = descriptor.graphicsFormat.ToString(), ["DepthStencilFormat"] = descriptor.depthStencilFormat.ToString(),
            ["MaterialUserCount"] = users.Count, ["LastReferencedFrame"] = lastReferencedFrame,
            ["Lifetime"] = "Retained until every private Material user is released and a later frame has passed; ordinary Unity deferred destruction, no GPU-idle claim."
        };
    }

    // Distinct domains for persistent resources, named first-use captures and
    // per-renderer pass batches. A named texture may share a resource's name.
    internal readonly struct NativeRoleKey : IEquatable<NativeRoleKey>
    {
        private readonly (object Resource, string Name, PreviewMonoShaderRegistration.RendererState State, int Slot, int Index) key;

        internal NativeRoleKey(object resource) => key = (resource, null, null, 0, 0);
        internal NativeRoleKey(PreviewCameraCapturePlan plan) => key = (null, plan.TextureName, null, 0, plan.TextureDimension);
        internal NativeRoleKey(PreviewMonoShaderRegistration.Draw draw, int sourcePass) => key = (null, null, draw.State, draw.Slot, sourcePass);

        public bool Equals(NativeRoleKey other) => key.Equals(other.key);
        public override bool Equals(object other) => other is NativeRoleKey value && Equals(value);
        public override int GetHashCode() => key.GetHashCode();
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        private readonly Dictionary<NativeRoleKey, PreviewNativeRoleTexture> nativeRoleTextures = new Dictionary<NativeRoleKey, PreviewNativeRoleTexture>();
        internal void CollectNativeRoleCaptureUsers(PreviewCameraCapturePlan capture,
            PreviewMonoShaderRegistration.Draw source, List<PreviewMonoBindings> users)
        {
            foreach (var registration in registrations)
            {
                var draws = registration.ActiveDraws;
                if (draws == null) continue;
                foreach (var draw in draws)
                {
                    if (!draw.NativeParticleRole) continue;
                    var plan = draw.Bindings.Contract.Capture;
                    if (plan == null) continue;
                    if (capture.Named
                        ? plan.Named && plan.TextureName == capture.TextureName && plan.TextureDimension == capture.TextureDimension
                        : ReferenceEquals(draw.State, source.State) && draw.Slot == source.Slot && plan.SourceCapturePass == capture.SourceCapturePass)
                        users.Add(draw.Bindings);
                }
            }
        }
        internal PreviewNativeRoleTexture AcquireNativeRoleTexture(NativeRoleKey key, int width, int height, GraphicsFormat format,
            TextureDimension dimension, int slices, FilterMode filter, IReadOnlyList<PreviewMonoBindings> users, TextureWrapMode wrap = TextureWrapMode.Clamp)
        {
            if (width <= 1 || height <= 1 || format == GraphicsFormat.None || slices < 1
                || dimension != TextureDimension.Tex2D && dimension != TextureDimension.Tex2DArray
                || dimension == TextureDimension.Tex2D && slices != 1)
                throw new NotSupportedException("Native role resources require an exact resolved texture shape and format.");
            if (!nativeRoleTextures.TryGetValue(key, out var texture))
            {
                bool depth = GraphicsFormatUtility.IsDepthFormat(format);
                var descriptor = new RenderTextureDescriptor(width, height) { graphicsFormat = depth ? GraphicsFormat.None : format,
                    depthStencilFormat = depth ? format : GraphicsFormat.None,
                    dimension = dimension, volumeDepth = slices, msaaSamples = 1, useMipMap = false, autoGenerateMips = false,
                    useDynamicScale = false, useDynamicScaleExplicit = false, enableRandomWrite = false };
                texture = new PreviewNativeRoleTexture(descriptor, filter, wrap, "Controlled native role resource"); nativeRoleTextures.Add(key, texture);
            }
            texture.Reference(width, height, format, dimension, slices, filter, wrap, users);
            return texture;
        }
        private void CleanupNativeRoleTextures()
        {
            if (nativeRoleTextures.Count == 0) return;
            using var lease = ListPool<KeyValuePair<NativeRoleKey, PreviewNativeRoleTexture>>.Get(out var snapshot);
            foreach (var pair in nativeRoleTextures) snapshot.Add(pair);
            foreach (var pair in snapshot) if (pair.Value.TryRelease()) nativeRoleTextures.Remove(pair.Key);
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private int nativeRolePreparedFrame = -1, nativeRolePreparedCameraId;
        private int nativeRolePreparedSourceCrc;
        private Texture nativeRolePreparedCapture, nativeRolePreparedDepth;
        internal void PrepareNativeRoleMaterial(UniversalCameraData camera, int width, int height, Texture capture, Texture depth)
        {
            if (contract.ParticleRole == null && contract.PreparedNamedCaptureSlot == null || retired) throw new NotSupportedException("Only a live exact native role can prepare a RendererList Material.");
            if (contract.CurrentBloomFog || currentScreenHeightRequired
                || currentSceneShInputs != null && contract.PreparedCurrentProbe == null || staticPropertyInputs != null)
                throw new NotSupportedException("Native role recording has no stable identity provider for this additional resource family.");
            nativeRolePreparedFrame = -1;
            if (RequiresStructuralValidation) contract.ValidateNativeRoleDepthOwner(source, Copy);
            RefreshMaterial();
            foreach (var buffer in buffers) Copy.SetConstantBuffer(Shader.PropertyToID(buffer.Contract.Name), buffer.Gpu, 0, buffer.Contract.Bytes);
            if (RequiresCurrentSpsDepth) BindCurrentSpsDepth(depth);
            if (contract.Capture != null)
            {
                captureTexelSize = new Vector4(1f / width, 1f / height, width, height);
                BindCameraCapture(capture, rendererList: true);
            }
            if (contract.PreparedCurrentProbe != null)
            {
                if (!preparedProbeBuffersComplete || currentSceneShInputs == null)
                    throw new NotSupportedException("Native capture recording needs its complete certificate-owned SH alias buffers.");
                ValidatePreparedCaptureProbeInputs();
                currentSceneShInputs.Upload(contract.NativeStaticRoleRenderer, contract.NativeStaticRoleSlot, camera.camera);
            }
            nativeRolePreparedCapture = capture; nativeRolePreparedDepth = depth;
            if (RequiresStructuralValidation) nativeRolePreparedSourceCrc = source.ComputeCRC();
            nativeRolePreparedCameraId = camera.camera.GetInstanceID();
            nativeRolePreparedFrame = Time.frameCount; ValidateVariantInputs();
        }
        private void ValidateNativeRolePrepared(UniversalCameraData camera, Texture depth)
        {
            if (RequiresStructuralValidation) contract.ValidateNativeRoleDepthOwner(source, Copy);
            ValidateRecordedCaptureCamera(camera);
            if (contract.PreparedCurrentProbe != null)
            {
                ValidatePreparedCaptureProbeInputs();
                currentSceneShInputs.ValidateDelivery(contract.NativeStaticRoleRenderer, contract.NativeStaticRoleSlot, camera.camera);
            }
            if (nativeRolePreparedFrame != Time.frameCount || nativeRolePreparedCameraId != camera.camera.GetInstanceID()
                || depth != nativeRolePreparedDepth
                || RequiresStructuralValidation && (source.ComputeCRC() != nativeRolePreparedSourceCrc
                || consumesCaptureTexture
                    && Copy.GetTexture(contract.Capture.TextureName) != nativeRolePreparedCapture
                || RequiresCurrentSpsDepth && Copy.GetTexture("_CameraDepthTexture") != nativeRolePreparedDepth))
                throw new NotSupportedException("Native role resource/Material identity changed after RendererList recording; no late resource rebinding is permitted.");
        }
        private void ValidateNativeRoleCapture(Texture texture)
        {
            if (texture != nativeRolePreparedCapture || !Copy
                || RequiresStructuralValidation && consumesCaptureTexture && Copy.GetTexture(contract.Capture.TextureName) != texture)
                throw new NotSupportedException("Native role capture differs from its pre-recorded persistent resource identity.");
        }
    }
}
