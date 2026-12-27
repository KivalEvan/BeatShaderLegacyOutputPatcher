using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    // Execute the actual stock Render callback with pass data produced by the real
    // InitPassData/InitRendererLists. The only new branch selects its native list.
    internal static class PinnedCurrentTransparentStockExecution
    {
        private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private static readonly Type Pass = typeof(UniversalRenderer).Assembly.GetType("UnityEngine.Rendering.Universal.Internal.DrawObjectsPass", true);
        private static readonly Type Data = Pass.GetNestedType("PassData", BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo Callback = (MethodInfo)Pass.Module.ResolveMethod(100666188);
        private static readonly FieldInfo CallbackOwner = Callback.DeclaringType.GetField("<>9", Static);
        private static readonly MethodInfo DBuffer = typeof(UniversalRenderer).Assembly.GetType("UnityEngine.Rendering.Universal.RenderGraphUtils", true)
            .GetMethod("UseDBufferIfValid", Static, null, new[] { typeof(IRasterRenderGraphBuilder), typeof(UniversalResourceData) }, null);
        private static readonly PropertyInfo Irradiance = typeof(UniversalResourceData).GetProperty("irradianceTexture", Instance);
        private static readonly FieldInfo Albedo = Data.GetField("albedoHdl", Instance), Depth = Data.GetField("depthHdl", Instance),
            ScreenIrradiance = Data.GetField("screenSpaceIrradianceHdl", Instance), Camera = Data.GetField("cameraData", Instance);
        private static Func<object, UniversalCameraData> readCamera;
        private static Func<UniversalResourceData, TextureHandle> readIrradiance;
        private static Action<object, TextureHandle> writeAlbedo, writeDepth, writeIrradiance;
        private static Action<IRasterRenderGraphBuilder, UniversalResourceData> useDBuffer;
        private static Action<object, RasterGraphContext> execute;
        private static bool qualified;
        internal static void RequireAvailable()
        {
            if (qualified) return;
            PinnedUrpContract.Validate(); PinnedCurrentTransparentStockScheduling.RequireAvailable();
            if (typeof(UniversalRenderer).Module.ModuleVersionId.ToString("D") != "7d1d661a-3ded-4077-b941-f08c220ed018"
                || Data == null || Callback.Name != "<Render>b__19_0" || Callback.ReturnType != typeof(void)
                || !Callback.GetParameters().Select(value => value.ParameterType).SequenceEqual(new[] { Data, typeof(RasterGraphContext) })
                || CallbackOwner == null || CallbackOwner.FieldType != Callback.DeclaringType || CallbackOwner.GetValue(null) == null
                || DBuffer == null || DBuffer.ReturnType != typeof(void) || Irradiance?.PropertyType != typeof(TextureHandle)
                || Albedo?.FieldType != typeof(TextureHandle) || Depth?.FieldType != typeof(TextureHandle)
                || ScreenIrradiance?.FieldType != typeof(TextureHandle) || Camera?.FieldType != typeof(UniversalCameraData))
                throw new NotSupportedException("The exact stock transparent execution/resource signatures changed.");
            RequireBody(Callback, "72fbd1a95fdd8cb6253842cdce8a07542be8cccef89a8bb8ae6254893e113469");
            RequireBody((MethodInfo)Pass.Module.ResolveMethod(100665720), "bc120398c6091af10926b97bd31ea62ad69164cbc4ccdb184366217f28e9f897");
            RequireBody((MethodInfo)Pass.Module.ResolveMethod(100665721), "34921c231e828061323b47786ceb6bb517fbbecdabd81296f8e65137852f62a1");
            RequireBody((MethodInfo)Pass.Module.ResolveMethod(100664824), "2492a3f4fcdd57f3ee6387062aca361912ad8f71b88090f60d5551ba6e14e2f4");
            readCamera = PinnedUrpContract.BindFieldGetter<object, UniversalCameraData>(Camera);
            readIrradiance = (Func<UniversalResourceData, TextureHandle>)Irradiance.GetGetMethod(true)
                .CreateDelegate(typeof(Func<UniversalResourceData, TextureHandle>));
            writeAlbedo = PinnedUrpContract.BindFieldSetter<object, TextureHandle>(Albedo);
            writeDepth = PinnedUrpContract.BindFieldSetter<object, TextureHandle>(Depth);
            writeIrradiance = PinnedUrpContract.BindFieldSetter<object, TextureHandle>(ScreenIrradiance);
            useDBuffer = (Action<IRasterRenderGraphBuilder, UniversalResourceData>)DBuffer
                .CreateDelegate(typeof(Action<IRasterRenderGraphBuilder, UniversalResourceData>));
            var data = Expression.Parameter(typeof(object));
            var context = Expression.Parameter(typeof(RasterGraphContext));
            execute = Expression.Lambda<Action<object, RasterGraphContext>>(
                Expression.Call(Expression.Field(null, CallbackOwner), Callback, Expression.Convert(data, Data), context),
                data, context).Compile();
            qualified = true;
        }
        internal static void Configure(object data, UniversalResourceData resources, UniversalCameraData camera)
        {
            RequireAvailable();
            if (data == null || data.GetType() != Data || !ReferenceEquals(readCamera(data), camera))
                throw new NotSupportedException("The stock transparent callback requires its actual native pass-data/camera receipt.");
            writeAlbedo(data, resources.activeColorTexture);
            writeDepth(data, resources.activeDepthTexture);
            writeIrradiance(data, readIrradiance(resources));
        }
        internal static void UseResources(IRasterRenderGraphBuilder builder, UniversalResourceData resources)
        {
            RequireAvailable(); builder.UseAllGlobalTextures(true);
            if (resources.mainShadowsTexture.IsValid()) builder.UseTexture(resources.mainShadowsTexture, AccessFlags.Read);
            if (resources.additionalShadowsTexture.IsValid()) builder.UseTexture(resources.additionalShadowsTexture, AccessFlags.Read);
            if (resources.ssaoTexture.IsValid()) builder.UseTexture(resources.ssaoTexture, AccessFlags.Read);
            var irradiance = readIrradiance(resources);
            if (irradiance.IsValid()) builder.UseTexture(irradiance, AccessFlags.Read);
            useDBuffer(builder, resources);
        }
        internal static void Execute(object nativeData, RasterGraphContext context)
        {
            RequireAvailable();
            execute(nativeData, context);
        }
        private static void RequireBody(MethodInfo method, string expected)
        {
            var bytes = method.GetMethodBody()?.GetILAsByteArray();
            using (var hash = SHA256.Create())
                if (bytes == null || string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2"))) != expected)
                    throw new NotSupportedException("The exact stock transparent execution body is unverified: " + method.Name);
        }
    }
}
