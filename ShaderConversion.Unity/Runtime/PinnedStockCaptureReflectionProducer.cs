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
    // The primary's exact game-assembly metadata inspection pins the unchanged
    // stock settings/list data flow. A different runtime remains unsupported.
    internal sealed class PinnedStockCaptureReflectionProducer
    {
        private const string VerifiedAssemblyMvid = "7d1d661a-3ded-4077-b941-f08c220ed018";
        private const string VerifiedInitRendererListsIl = "9292b126e9b6c02442daa7949a3348aad5b95d8c03248a194577f99df3b1a272";
        private const string VerifiedRenderIl = "5370ee346a4eacab720dbbd8e38af71cfa020377c4cf612cab7a33dbdb5c466a";
        private const string VerifiedCreateListDrawingSettingsIl = "4084063f3efaed6dbfafe94516099f1a8be255d0b5ebcc469c949742e0060df1";
        private const string VerifiedCreateDrawingSettingsIl = "3edd779876ebca1332701c1ce883a51efa72a6cddc018049d65dc4e0b2315509";
        private readonly MethodInfo initLists, render, createList, create;
        private readonly object pass;

        internal PinnedStockCaptureReflectionProducer(object pass, MethodInfo initLists, MethodInfo render)
        {
            if (pass == null || initLists == null || render == null)
                throw new ArgumentNullException();
            this.pass = pass; this.initLists = initLists; this.render = render;
            var assembly = typeof(UniversalRenderer).Assembly;
            if (pass.GetType().FullName != "UnityEngine.Rendering.Universal.Internal.DrawObjectsPass"
                || pass.GetType().Assembly != assembly || initLists.DeclaringType != pass.GetType()
                || initLists.Name != "InitRendererLists" || render.DeclaringType != pass.GetType() || render.Name != "Render")
                throw new NotSupportedException("Reflection requires the exact borrowed stock DrawObjectsPass list/render producer.");
            var args = new[] { typeof(UniversalRenderingData), typeof(UniversalCameraData), typeof(UniversalLightData), typeof(SortingCriteria) };
            createList = typeof(RenderingUtils).GetMethod("CreateDrawingSettings", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(List<ShaderTagId>) }.Concat(args).ToArray(), null);
            create = typeof(RenderingUtils).GetMethod("CreateDrawingSettings", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(ShaderTagId) }.Concat(args).ToArray(), null);
            if (createList?.ReturnType != typeof(DrawingSettings) || create?.ReturnType != typeof(DrawingSettings))
                throw new NotSupportedException("The native stock reflection drawing-settings signatures changed.");
            RequirePins();
        }

        internal static FieldInfo QualifyCommonTransparentSorting(object pass, MethodInfo initLists)
        {
            PinnedUrpContract.Validate();
            var type = typeof(UniversalRenderer).Assembly.GetType("UnityEngine.Rendering.Universal.Internal.DrawObjectsPass", true);
            var module = typeof(UniversalRenderer).Module;
            if (pass == null || pass.GetType() != type || initLists == null || initLists.DeclaringType != type
                || initLists.Name != "InitRendererLists" || module.ModuleVersionId != new Guid(VerifiedAssemblyMvid))
                throw new NotSupportedException("The transparent queue/key proof needs its exact inspected stock list producer.");
            RequireIl(initLists, VerifiedInitRendererListsIl);
            var opaque = module.ResolveField(0x040008a4);
            if (opaque.DeclaringType != type || opaque.Name != "m_IsOpaque" || opaque.FieldType != typeof(bool)
                || (bool)opaque.GetValue(pass) || (int)SortingCriteria.CommonTransparent != 23)
                throw new NotSupportedException("The inspected stock nonopaque branch no longer supplies CommonTransparent sorting.");
            return opaque;
        }

        internal static OpaqueLayerQueueSorting QualifyOpaqueLayerQueueSorting(object pass, MethodInfo initLists, MethodInfo render)
            => new OpaqueLayerQueueSorting(pass, initLists, render);

        internal sealed class OpaqueLayerQueueSorting
        {
            private const string VerifiedDepthPrimingGetterIl = "43d2437a6c4a98b86cf130d086a5f871ea6b353dff53d2945aa90ab48975eba4";
            private const string VerifiedCreateRendererListIl = "adc41b42d228c8cb43f94231c5bdd9a64b7ded12154819c9c72549505e8830bc";
            private readonly object pass;
            private readonly Func<object, bool> readOpaque;
            private readonly Func<ScriptableRenderer, bool> readDepthPriming;

            internal OpaqueLayerQueueSorting(object pass, MethodInfo initLists, MethodInfo render)
            {
                PinnedUrpContract.Validate();
                var module = typeof(UniversalRenderer).Module;
                var type = module.Assembly.GetType("UnityEngine.Rendering.Universal.Internal.DrawObjectsPass", true);
                if (pass == null || pass.GetType() != type || initLists == null || initLists.DeclaringType != type
                    || initLists.Name != "InitRendererLists" || render == null || render.DeclaringType != type || render.Name != "Render"
                    || module.ModuleVersionId != new Guid(VerifiedAssemblyMvid))
                    throw new NotSupportedException("The opaque layer/queue proof needs its exact inspected stock list/render producer.");
                this.pass = pass;
                RequireIl(initLists, VerifiedInitRendererListsIl); RequireIl(render, VerifiedRenderIl);
                var opaque = module.ResolveField(0x040008a4);
                var flags = module.ResolveField(0x040002a9);
                var renderer = module.ResolveField(0x040002b5);
                var depthPriming = module.ResolveMethod(0x060002bb) as MethodInfo;
                if (opaque.DeclaringType != type || opaque.Name != "m_IsOpaque" || opaque.FieldType != typeof(bool)
                    || flags.DeclaringType != typeof(UniversalCameraData) || flags.Name != "defaultOpaqueSortFlags" || flags.FieldType != typeof(SortingCriteria)
                    || renderer.DeclaringType != typeof(UniversalCameraData) || renderer.Name != "renderer" || renderer.FieldType != typeof(ScriptableRenderer)
                    || depthPriming == null || depthPriming.DeclaringType != typeof(ScriptableRenderer)
                    || depthPriming.Name != "get_useDepthPriming" || depthPriming.ReturnType != typeof(bool)
                    || depthPriming.GetParameters().Length != 0 || depthPriming.IsVirtual)
                    throw new NotSupportedException("The inspected opaque sort/depth-priming members no longer resolve their exact native producer.");
                RequireIl(depthPriming, VerifiedDepthPrimingGetterIl);
                readOpaque = PinnedUrpContract.BindFieldGetter<object, bool>(opaque);
                readDepthPriming = (Func<ScriptableRenderer, bool>)depthPriming.CreateDelegate(typeof(Func<ScriptableRenderer, bool>));
                var createList = module.ResolveMethod(0x060006fa) as MethodInfo;
                var create = module.ResolveMethod(0x060006f8) as MethodInfo;
                var rendererList = module.ResolveMethod(0x060006dd) as MethodInfo;
                var criteria = module.ResolveMethod(0x0a000437);
                if (createList?.DeclaringType != typeof(RenderingUtils) || createList.Name != "CreateDrawingSettings"
                    || create?.DeclaringType != typeof(RenderingUtils) || create.Name != "CreateDrawingSettings"
                    || rendererList?.DeclaringType != typeof(RenderingUtils) || rendererList.Name != "CreateRendererListWithRenderStateBlock"
                    || criteria.DeclaringType != typeof(SortingSettings) || criteria.Name != "set_criteria"
                    || criteria.GetParameters().Length != 1 || criteria.GetParameters()[0].ParameterType != typeof(SortingCriteria))
                    throw new NotSupportedException("The inspected native opaque criteria/settings/list data flow changed.");
                RequireIl(createList, VerifiedCreateListDrawingSettingsIl); RequireIl(create, VerifiedCreateDrawingSettingsIl);
                RequireIl(rendererList, VerifiedCreateRendererListIl);
                var parameters = module.ResolveMethod(0x0a000195);
                var graphList = module.ResolveMethod(0x0a000198) as MethodInfo;
                if (parameters.DeclaringType != typeof(RendererListParams) || parameters.Name != ".ctor"
                    || !parameters.GetParameters().Select(value => value.ParameterType)
                        .SequenceEqual(new[] { typeof(CullingResults), typeof(DrawingSettings), typeof(FilteringSettings) })
                    || graphList?.DeclaringType != typeof(UnityEngine.Rendering.RenderGraphModule.RenderGraph)
                    || graphList.Name != "CreateRendererList" || graphList.ReturnType != typeof(UnityEngine.Rendering.RenderGraphModule.RendererListHandle)
                    || graphList.GetParameters().Length != 1 || graphList.GetParameters()[0].ParameterType != typeof(RendererListParams).MakeByRefType())
                    throw new NotSupportedException("The inspected native list helper no longer forwards the original drawing/filter settings through its typed graph list API.");
                ValidatePass();
            }

            internal void ValidatePass()
            {
                if (!readOpaque(pass))
                    throw new NotSupportedException("The proved native opaque producer changed its actual pass role.");
            }
            internal SortingCriteria Read(UniversalCameraData camera)
            {
                ValidatePass();
                if (camera == null || !camera.camera || camera.renderer?.GetType() != typeof(UniversalRenderer))
                    throw new NotSupportedException("Opaque layer/queue ordering requires its actual current UniversalRenderer camera.");
                if (readDepthPriming(camera.renderer))
                    throw new NotSupportedException("Active depth priming overrides opaque sorting/depth state and remains outside this layer/queue proof.");
                var flags = camera.defaultOpaqueSortFlags;
                const SortingCriteria required = SortingCriteria.SortingLayer | SortingCriteria.RenderQueue;
                if ((flags & required) != required || (flags & ~SortingCriteria.CommonOpaque) != 0)
                    throw new NotSupportedException("The actual opaque camera sorting criteria do not prove SortingLayer then RenderQueue precedence with known remaining criteria: "
                        + flags + " (0x" + ((int)flags).ToString("X") + ").");
                return flags;
            }
            internal SortObservation Observe(UniversalCameraData camera) => new SortObservation(this, camera, Read(camera));

            internal readonly struct SortObservation
            {
                private readonly OpaqueLayerQueueSorting owner;
                private readonly UniversalCameraData camera;
                private readonly SortingCriteria flags;
                private readonly int frame;
                internal SortObservation(OpaqueLayerQueueSorting owner, UniversalCameraData camera, SortingCriteria flags)
                { this.owner = owner; this.camera = camera; this.flags = flags; frame = Time.frameCount; }
                internal void After(UniversalCameraData current)
                {
                    if (!ReferenceEquals(current, camera) || frame != Time.frameCount || owner.Read(current) != flags)
                        throw new NotSupportedException("The actual opaque camera sort/depth-priming inputs changed across its native stock query or render call.");
                }
            }
        }

        private void RequirePins()
        {
            PinnedUrpContract.Validate();
            if (!Guid.TryParse(VerifiedAssemblyMvid, out var mvid)
                || typeof(UniversalRenderer).Module.ModuleVersionId != mvid)
                throw new NotSupportedException("The stock reflection producer has no verified exact loaded-assembly pin.");
            RequireIl(initLists, VerifiedInitRendererListsIl); RequireIl(render, VerifiedRenderIl);
            RequireIl(createList, VerifiedCreateListDrawingSettingsIl); RequireIl(create, VerifiedCreateDrawingSettingsIl);
            var module = typeof(UniversalRenderer).Module;
            var field = module.ResolveField(0x04000356);
            var setter = module.ResolveMethod(0x0a00043a);
            var rendererList = module.ResolveMethod(0x060006dd);
            if (field.DeclaringType != typeof(UniversalRenderingData) || field.Name != "perObjectData" || field.FieldType != typeof(PerObjectData)
                || setter.DeclaringType != typeof(DrawingSettings) || setter.Name != "set_perObjectData"
                || setter.GetParameters().Length != 1 || setter.GetParameters()[0].ParameterType != typeof(PerObjectData)
                || module.ResolveMethod(0x060006f8).MetadataToken != create.MetadataToken
                || module.ResolveMethod(0x060006fa).MetadataToken != createList.MetadataToken
                || module.ResolveMethod(0x0600097a).MetadataToken != initLists.MetadataToken
                || rendererList.DeclaringType != typeof(RenderingUtils) || rendererList.Name != "CreateRendererListWithRenderStateBlock"
                || rendererList.GetParameters().Count(parameter => parameter.ParameterType == typeof(DrawingSettings)) != 1)
                throw new NotSupportedException("Pinned stock reflection IL no longer resolves its inspected exact flags/settings/list members.");
        }

        internal Observation Before(object currentPass, UniversalRenderingData rendering, UniversalCameraData camera)
        {
            // The owning partition must also validate its stock filter/tag lease.
            // Observe the exact object passed into the real InitRendererLists or
            // stock Render call, never a separately manufactured DrawingSettings.
            if (!ReferenceEquals(currentPass, pass) || rendering == null || camera == null || !camera.camera)
                throw new NotSupportedException("The stock reflection producer lost its exact pass/frame input objects.");
            PinnedUrpContract.ValidateRenderer(camera.renderer, true, true);
            if ((rendering.perObjectData & PerObjectData.ReflectionProbes) == 0)
                throw new NotSupportedException("The actual stock renderer-list input does not request native ReflectionProbes.");
            return new Observation(this, rendering, camera, rendering.perObjectData);
        }

        // Each consumer keeps its own immutable producer receipt through graph submission.
        internal readonly struct Observation
        {
            private readonly PinnedStockCaptureReflectionProducer owner;
            private readonly UniversalRenderingData rendering;
            private readonly UniversalCameraData camera;
            private readonly int frame, cameraId;
            private readonly PerObjectData flags;
            internal bool IsValid => owner != null;
            internal Observation(PinnedStockCaptureReflectionProducer owner, UniversalRenderingData rendering,
                UniversalCameraData camera, PerObjectData flags)
            {
                this.owner = owner; this.rendering = rendering; this.camera = camera; this.flags = flags;
                frame = Time.frameCount; cameraId = camera.camera.GetInstanceID();
            }
            internal void After(object currentPass, UniversalRenderingData currentRendering, UniversalCameraData currentCamera)
            {
                if (!ReferenceEquals(currentPass, owner.pass) || !ReferenceEquals(rendering, currentRendering)
                    || !ReferenceEquals(camera, currentCamera) || Time.frameCount != frame
                    || !camera.camera || camera.camera.GetInstanceID() != cameraId || rendering.perObjectData != flags
                    || (flags & PerObjectData.ReflectionProbes) == 0)
                    throw new NotSupportedException("The exact stock reflection list input changed across native query/recording.");
            }
            internal void RequireCamera(UniversalCameraData actual)
            {
                if (!ReferenceEquals(actual, camera) || frame != Time.frameCount || !actual.camera || actual.camera.GetInstanceID() != cameraId
                    || rendering.perObjectData != flags || (flags & PerObjectData.ReflectionProbes) == 0)
                    throw new NotSupportedException("The native stock reflection query has no matching actual camera/frame producer receipt.");
            }
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["Frame"] = frame, ["CameraId"] = cameraId, ["PerObjectData"] = flags.ToString(),
                ["ExactStockProducerMethodsPinned"] = true, ["PerObjectDataMutated"] = false,
                ["RequestedNativeReflectionProbes"] = true, ["ExactGpuBindingObserved"] = false
            };
        }

        // Source-only extraction seam for the primary's existing guarded metadata
        // inspector; it performs no rendering, asset load or producer admission.
        internal static IReadOnlyDictionary<string, object> InspectMethods(MethodInfo initLists, MethodInfo render)
        {
            var args = new[] { typeof(UniversalRenderingData), typeof(UniversalCameraData), typeof(UniversalLightData), typeof(SortingCriteria) };
            var list = typeof(RenderingUtils).GetMethod("CreateDrawingSettings", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(List<ShaderTagId>) }.Concat(args).ToArray(), null);
            var one = typeof(RenderingUtils).GetMethod("CreateDrawingSettings", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(ShaderTagId) }.Concat(args).ToArray(), null);
            return new Dictionary<string, object>
            {
                ["AssemblyMvid"] = typeof(UniversalRenderer).Module.ModuleVersionId.ToString("D"),
                ["InitRendererListsIl"] = Il(initLists), ["RenderIl"] = Il(render),
                ["CreateListDrawingSettingsIl"] = Il(list), ["CreateDrawingSettingsIl"] = Il(one),
                ["ProducerQualified"] = false
            };
        }
        private static void RequireIl(MethodInfo method, string expected)
        {
            if (string.IsNullOrEmpty(expected) || expected.Length != 64 || Il(method) != expected)
                throw new NotSupportedException("Unverified exact stock reflection producer method: " + method?.Name + ".");
        }
        private static string Il(MethodInfo method)
        {
            var bytes = method?.GetMethodBody()?.GetILAsByteArray();
            if (bytes == null || bytes.Length == 0)
                throw new NotSupportedException("The stock reflection producer has no independently inspectable managed method body.");
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }
    }
}
