using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // The immutable bundle/Shader is shared; each controlled runtime owns its material and queued state.
    // Each lease lasts through registration retirement and actual private material destruction.
    internal sealed class PreviewRawStereoDepth
    {
        internal const string ResourceName = "ShaderConversion.Unity.PreviewRawStereoDepth.bundle";
        internal const string AssetPath = "assets/shaderconversion/packrawdepthslice.shader";
        internal const string PayloadSha256 = "0c0e2b132c188b49b2e56122591b58a77fd8668ee332c30d7b0a50153dd7c93f";
        private const string PassName = "PackRawDepthSlice";
        // All access follows the owning runtime's Unity main-thread contract.
        private static SharedShader shared;
        private SharedShader lease;
        private AssetBundle bundle;
        private Shader shader;
        private Material material;
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private Exception initializationFailure;
        private bool retired, destroyRequested, released;
        private int lastQueuedFrame = -1, queuedCopies;
        internal int PassIndex { get; private set; }
        internal Material Material => material;
        internal MaterialPropertyBlock Properties => properties;

        // The runtime retains this owner before initialization so failed private material creation
        // cannot lose its lease while Unity deferred destruction is still pending.
        internal void Initialize()
        {
            try
            {
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                    throw new NotSupportedException("The owned raw stereo-depth packing shader requires Direct3D11.");
                if (shared == null) shared = LoadSharedShader();
                lease = shared; lease.Borrowers++;
                bundle = lease.Bundle; shader = lease.Shader;
                material = new Material(shader);
                material.name = "Controlled raw stereo-depth packing";
                material.hideFlags = HideFlags.HideAndDontSave;
                PassIndex = material.FindPass(PassName);
                if (PassIndex < 0 || !material.HasProperty("_BlitTexture") || !material.HasProperty("_BlitScaleBias")
                    || !material.HasProperty("_BlitTexArraySlice") || material.shaderKeywords.Length != 0)
                    throw new NotSupportedException("The owned raw stereo-depth material lacks its named pass or required properties.");
                Validate();
            }
            catch (Exception failure)
            {
                initializationFailure = failure; retired = true;
                throw;
            }
        }

        private static SharedShader LoadSharedShader()
        {
            byte[] payload;
            using (var stream = typeof(PreviewRawStereoDepth).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null || stream.Length < 32 || stream.Length > 4 * 1024 * 1024)
                    throw new NotSupportedException("The owned raw stereo-depth shader resource is missing or has an unsupported size.");
                payload = new byte[checked((int)stream.Length)];
                int read = 0;
                while (read < payload.Length)
                {
                    int count = stream.Read(payload, read, payload.Length - read);
                    if (count == 0) throw new NotSupportedException("The owned raw stereo-depth shader resource ended before its declared size.");
                    read += count;
                }
            }
            if (!string.Equals(PreviewCameraCaptureArtifact.Hash(payload), PayloadSha256, StringComparison.Ordinal))
                throw new NotSupportedException("The owned raw stereo-depth shader resource differs from its compiled payload hash.");
            AssetBundle bundle = null;
            try
            {
                bundle = AssetBundle.LoadFromMemory(payload);
                if (!bundle) throw new NotSupportedException("The owned raw stereo-depth shader bundle could not be loaded.");
                var assets = bundle.GetAllAssetNames();
                if (assets.Length != 1 || assets[0] != AssetPath)
                    throw new NotSupportedException("The owned raw stereo-depth shader bundle has an unexpected asset set.");
                var shader = bundle.LoadAsset<Shader>(AssetPath);
                if (!shader || !shader.isSupported || shader.subshaderCount != 1 || shader.GetPassCountInSubshader(0) != 1
                    || shader.passCount != 1 || shader.GetPropertyCount() != 3)
                    throw new NotSupportedException("The owned raw stereo-depth shader has an unsupported native shader/pass/property layout.");
                for (int index = 0; index < shader.GetPropertyCount(); index++)
                {
                    string name = shader.GetPropertyName(index);
                    var type = shader.GetPropertyType(index);
                    if (!(name == "_BlitTexture" && type == ShaderPropertyType.Texture && shader.GetPropertyTextureDimension(index) == TextureDimension.Tex2DArray
                        || name == "_BlitScaleBias" && type == ShaderPropertyType.Vector
                        || name == "_BlitTexArraySlice" && type == ShaderPropertyType.Float))
                        throw new NotSupportedException("The owned raw stereo-depth shader property differs from its packing contract: " + name + ".");
                }
                return new SharedShader(bundle, shader);
            }
            catch
            {
                // No private Material can refer to a bundle whose shared validation failed.
                if (bundle) bundle.Unload(true);
                throw;
            }
        }

        internal void Validate()
        {
            if (initializationFailure != null)
                throw new InvalidOperationException("The owned raw stereo-depth initialization failed; dispose the runtime and pump cleanup before replacement.", initializationFailure);
            if (retired) throw new ObjectDisposedException(nameof(PreviewRawStereoDepth));
            if (!material || !shader || !shader.isSupported || material.shader != shader || material.passCount != 1
                || material.FindPass(PassName) != PassIndex || material.enableInstancing)
                throw new NotSupportedException("The owned raw stereo-depth material identity, named pass or non-instanced state changed.");
        }

        internal void Queued() { lastQueuedFrame = Time.frameCount; queuedCopies++; }
        internal void Retire() { retired = true; }
        internal bool TryRelease(bool registrationsDrained)
        {
            if (released) return true;
            if (!retired || !registrationsDrained || Time.frameCount <= lastQueuedFrame) return false;
            if (!destroyRequested)
            {
                properties.Clear();
                if (material) Object.Destroy(material);
                destroyRequested = true;
                return false;
            }
            if (material) return false;
            if (lease != null)
            {
                if (lease.Borrowers == 1)
                {
                    if (lease.Bundle) lease.Bundle.Unload(true);
                    shared = null;
                }
                lease.Borrowers--; lease = null;
            }
            material = null; shader = null; bundle = null; released = true;
            return true;
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["PayloadSha256"] = PayloadSha256, ["AssetPath"] = AssetPath, ["PassName"] = PassName, ["PassIndex"] = PassIndex,
            ["BundleInstanceId"] = bundle ? bundle.GetInstanceID() : 0, ["SharedBorrowers"] = lease?.Borrowers ?? 0,
            ["ShaderInstanceId"] = shader ? shader.GetInstanceID() : 0, ["MaterialInstanceId"] = material ? material.GetInstanceID() : 0,
            ["SliceCopyAttempts"] = queuedCopies, ["LastQueuedFrame"] = lastQueuedFrame,
            ["Retired"] = retired, ["DestroyRequested"] = destroyRequested, ["Released"] = released,
            ["InitializationError"] = initializationFailure?.ToString(),
            ["Scope"] = "Owned explicit-slice Float32 point-clamp mip0 packing of current sampled depth into R32; original depth/pixels are not recovered",
            ["GpuDeliveryVerified"] = false
        };

        private sealed class SharedShader
        {
            internal readonly AssetBundle Bundle;
            internal readonly Shader Shader;
            internal int Borrowers;
            internal SharedShader(AssetBundle bundle, Shader shader) { Bundle = bundle; Shader = shader; }
        }
    }
}
