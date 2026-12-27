using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // One runtime and one stable Unity graphics-device lifetime. A Domain rasterizer
    // retains its queried texture; the GS route needs no OPTIONS3 query. Validate never calls COM.
    internal sealed class PreviewTessellationDeviceCapabilities
    {
        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private Texture2D texture;
        private NativeD3D11Options3.Result query;
        private string deviceName, deviceVersion;
        private int deviceId, vendorId;
        private bool initialized, retired, destroyRequested, geometryRasterizer;

        internal void Initialize(bool geometryRasterizer = false)
        {
            CheckThread();
            if (initialized || retired) throw new InvalidOperationException("Initialize the tessellation device witness once.");
            initialized = true; this.geometryRasterizer = geometryRasterizer;
            RequireEnvironment();
            deviceName = SystemInfo.graphicsDeviceName; deviceVersion = SystemInfo.graphicsDeviceVersion;
            deviceId = SystemInfo.graphicsDeviceID; vendorId = SystemInfo.graphicsDeviceVendorID;
            if (geometryRasterizer) { Validate(); return; }
            texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
            { name = "Owned tessellation device witness", hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, Color.clear); texture.Apply(false, true);
            // GetNativeTexturePtr may synchronize the render thread. Query only
            // here, outside rendering; the borrowed resource itself is never released.
            query = NativeD3D11Options3.Query(texture.GetNativeTexturePtr());
            Validate();
        }

        internal void Validate()
        {
            CheckThread(); RequireEnvironment();
            if (!initialized || retired || !geometryRasterizer && (!texture || query == null || !query.QuerySucceeded || !query.Supported
                || !query.DeviceReferenceReleased || !query.ChildReferenceReleased))
                throw new NotSupportedException("The actual Unity D3D11 device must support OPTIONS3 Domain-stage render-target array output (query HRESULT "
                    + query?.CheckFeatureHResult + ", BOOL " + query?.RawBool + ").");
            if (SystemInfo.graphicsDeviceName != deviceName || SystemInfo.graphicsDeviceVersion != deviceVersion
                || SystemInfo.graphicsDeviceID != deviceId || SystemInfo.graphicsDeviceVendorID != vendorId)
                throw new NotSupportedException("The tessellation graphics-device identity changed; dispose and recreate the preview runtime.");
        }

        private void RequireEnvironment()
        {
            if (IntPtr.Size != 8 || Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor
                || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsTessellationShaders
                || geometryRasterizer && !SystemInfo.supportsGeometryShaders)
                throw new NotSupportedException("Tessellation preview requires Windows x64, Direct3D11 and native tessellation support.");
        }

        private void CheckThread()
        { if (Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Use the creating Unity main thread for tessellation device ownership."); }

        internal void Retire()
        {
            CheckThread(); if (retired) return;
            retired = true;
            if (texture) Object.Destroy(texture);
            destroyRequested = true;
        }

        internal bool TryRelease()
        {
            CheckThread();
            if (!retired || !destroyRequested || texture) return false;
            texture = null; return true;
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["GeometryRasterizer"] = geometryRasterizer, ["DomainOptions3Required"] = !geometryRasterizer,
            ["Initialized"] = initialized, ["DeviceName"] = deviceName, ["DeviceVersion"] = deviceVersion,
            ["QueryInterfaceHResult"] = query?.QueryInterfaceHResult, ["CheckFeatureHResult"] = query?.CheckFeatureHResult,
            ["RawBool"] = query?.RawBool, ["Supported"] = query?.Supported,
            ["DeviceReferenceReleased"] = query?.DeviceReferenceReleased, ["ChildReferenceReleased"] = query?.ChildReferenceReleased,
            ["Retired"] = retired, ["DestroyRequested"] = destroyRequested, ["OwnedTextureDestroyed"] = destroyRequested && !texture,
            ["Scope"] = "Actual initialization device tessellation/rasterizer capability only; stable device lifetime required. Native patch/eye delivery remains unqualified."
        };
    }
}
