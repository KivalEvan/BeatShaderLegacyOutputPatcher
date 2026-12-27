using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal static class PinnedRetainedStockDispatch
    {
        private static readonly MethodInfo Single = (MethodInfo)typeof(RenderingUtils).Module.ResolveMethod(100665080);
        private static readonly MethodInfo Multiple = (MethodInfo)typeof(RenderingUtils).Module.ResolveMethod(100665082);
        private static bool qualified;

        internal static void RequireAvailable()
        {
            if (qualified) return;
            PinnedCurrentTransparentStockExecution.RequireAvailable();
            RequireFactory(Single, typeof(ShaderTagId), "3edd779876ebca1332701c1ce883a51efa72a6cddc018049d65dc4e0b2315509");
            RequireFactory(Multiple, typeof(List<ShaderTagId>), "4084063f3efaed6dbfafe94516099f1a8be255d0b5ebcc469c949742e0060df1");
            qualified = true;
        }

        internal static void Validate(List<ShaderTagId> tags, UniversalRenderingData rendering,
            UniversalCameraData camera, UniversalLightData lights, SortingCriteria sorting)
        {
            RequireAvailable();
            var drawing = RenderingUtils.CreateDrawingSettings(tags, rendering, camera, lights, sorting);
            // These are the exact inputs of the immediately following pinned native
            // InitRendererLists call. Never change its shared ordinary-renderer policy.
            // The native instancing permission stays unchanged. Camera eye dispatch
            // remains owned by the existing stereo scope; every private Material
            // disables object instancing and has no stored object-instancing cohort.
            if (drawing.enableDynamicBatching || rendering.supportsDynamicBatching
                || drawing.enableInstancing != (camera.camera.cameraType != CameraType.Preview))
                throw new NotSupportedException("Retained stock lost its exact native classic dispatch settings; dynamic batching and overridden instance selection are unsupported.");
        }

        private static void RequireFactory(MethodInfo method, Type first, string expected)
        {
            if (method.DeclaringType != typeof(RenderingUtils) || !method.IsStatic || method.Name != "CreateDrawingSettings"
                || method.ReturnType != typeof(DrawingSettings)
                || !method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[]
                    { first, typeof(UniversalRenderingData), typeof(UniversalCameraData), typeof(UniversalLightData), typeof(SortingCriteria) }))
                throw new NotSupportedException("The retained stock native drawing-settings factory signature changed.");
            var bytes = method.GetMethodBody()?.GetILAsByteArray();
            using (var hash = SHA256.Create())
                if (bytes == null || string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2"))) != expected)
                    throw new NotSupportedException("The retained stock native drawing-settings factory body is unverified.");
        }
    }
}
