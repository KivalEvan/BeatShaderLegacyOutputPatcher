using System;
using System.Runtime.InteropServices;

namespace ShaderConversion.Unity
{
    // Initialization-only query. The caller must establish Windows/D3D11
    // and keep its owned Unity texture alive; its resource pointer is borrowed.
    internal static class NativeD3D11Options3
    {
        internal static readonly Guid DeviceChildId = new Guid("1841e5c8-16b0-489b-bcc8-44cfb0d5deae");
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate int QueryInterfaceCall(IntPtr self, ref Guid iid, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate uint ReleaseCall(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate void GetDeviceCall(IntPtr self, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        internal delegate int CheckFeatureCall(IntPtr self, int feature, out int value, uint bytes);

        internal sealed class Result
        {
            public int QueryInterfaceHResult;
            public int? CheckFeatureHResult;
            public int? RawBool;
            public bool DeviceAcquired;
            public bool QuerySucceeded;
            public bool Supported;
            public bool DeviceReferenceReleased;
            public bool ChildReferenceReleased;
        }

        internal static Result Query(IntPtr resource)
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("The D3D11 capability query requires a 64-bit process.");
            if (resource == IntPtr.Zero) throw new ArgumentException("A live D3D11 texture resource is required.", nameof(resource));
            var result = new Result();
            IntPtr child = IntPtr.Zero, device = IntPtr.Zero;
            try
            {
                var iid = DeviceChildId;
                result.QueryInterfaceHResult = Function<QueryInterfaceCall>(resource, 0)(resource, ref iid, out child);
                if (result.QueryInterfaceHResult < 0) return result;
                if (child == IntPtr.Zero) throw new InvalidOperationException("D3D11 child query succeeded without an interface.");
                Function<GetDeviceCall>(child, 3)(child, out device);
                if (device == IntPtr.Zero) throw new InvalidOperationException("D3D11 child did not return its creating device.");
                result.DeviceAcquired = true;
                // ID3D11Device vtable slot33; OPTIONS3=15, one Win32 BOOL=4 bytes.
                result.CheckFeatureHResult = Function<CheckFeatureCall>(device, 33)(device, 15, out int flag, 4);
                result.RawBool = flag;
                result.QuerySucceeded = result.CheckFeatureHResult.Value >= 0;
                result.Supported = result.QuerySucceeded && flag != 0;
                return result;
            }
            finally
            {
                // Both QI and GetDevice add references. Never release resource itself.
                try
                {
                    if (device != IntPtr.Zero)
                    {
                        Function<ReleaseCall>(device, 2)(device);
                        result.DeviceReferenceReleased = true;
                    }
                }
                finally
                {
                    if (child != IntPtr.Zero)
                    {
                        Function<ReleaseCall>(child, 2)(child);
                        result.ChildReferenceReleased = true;
                    }
                }
            }
        }

        private static T Function<T>(IntPtr instance, int slot) where T : class
        {
            var table = Marshal.ReadIntPtr(instance);
            if (table == IntPtr.Zero) throw new InvalidOperationException("D3D11 interface has no vtable.");
            var function = Marshal.ReadIntPtr(table, checked(slot * IntPtr.Size));
            if (function == IntPtr.Zero) throw new InvalidOperationException("D3D11 interface has no required method.");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(function, typeof(T));
        }
    }
}
