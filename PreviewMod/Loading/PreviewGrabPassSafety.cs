using System;
using System.Threading;
using ShaderConversion;

namespace AssetBundlePreview
{
    // Manual galleries also isolate this known safety rejection to its card.
    internal sealed class PreviewGrabPassBlockedException : InvalidOperationException
    {
        internal PreviewGrabPassBlockedException(string message) : base(message) { }
    }

    internal static class PreviewGrabPassSafety
    {
        internal static string Inspect(byte[] bytes, long maximumDecodedBytes, CancellationToken token)
            => BundleNativeGrabPassSafety.Inspect(bytes, maximumDecodedBytes, token);
    }
}
