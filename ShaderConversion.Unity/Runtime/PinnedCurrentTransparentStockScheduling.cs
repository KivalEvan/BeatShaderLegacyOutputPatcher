using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal static class PinnedCurrentTransparentStockScheduling
    {
        internal const RenderPassEvent PreparationEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingTransparents - 1);
        private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly Module Module = typeof(UniversalRenderer).Module;
        private static readonly MethodInfo InputSummary = (MethodInfo)Module.ResolveMethod(100664320);
        private static readonly FieldInfo Motion = typeof(UniversalRenderer).GetField("m_MotionVectorPass", Instance);
        private static readonly MethodInfo EventRange = (MethodInfo)Module.ResolveMethod(0x06000298);
        private static Func<RenderPassEvent, int> readEventRange;
        private static bool pinned;
        internal static void RequireAvailable()
        {
            if (pinned) return;
            PinnedUrpContract.Validate();
            if (Module.ModuleVersionId.ToString("D") != "7d1d661a-3ded-4077-b941-f08c220ed018"
                || (int)RenderPassEvent.BeforeRenderingTransparents != 450 || (int)RenderPassEvent.AfterRenderingTransparents != 500
                || (int)RenderPassEvent.BeforeRenderingPostProcessing != 550 || EventRange.DeclaringType != typeof(ScriptableRenderPass)
                || EventRange.Name != "GetRenderPassEventRange" || !EventRange.IsStatic || EventRange.ReturnType != typeof(int)
                || !EventRange.GetParameters().Select(value => value.ParameterType).SequenceEqual(new[] { typeof(RenderPassEvent) }))
                throw new NotSupportedException("The actual stock transparent scheduling module or event contract changed.");
            Require(100664018, typeof(ScriptableRenderer), "RecordRenderGraph", "0c5c40e97ae0bdf20888cb5d8ec7815c07fe69aa19b1fc85641d668f4bd61df0");
            Require(100664029, typeof(ScriptableRenderer), "AddRenderPasses", "ce40a7b49f38f71d153ec9cefd21b30ff84954978a062461792a21721c825497");
            Require(100664037, typeof(ScriptableRenderer), "SortStable", "6ef8eb4ccad3328dba04a0bd0dd5d6a5b7582f7363852b709c76011c28998c6e");
            Require(100664351, typeof(UniversalRenderer), "OnRecordRenderGraph", "a37706cd9ea7464a5a5d9d06b2827eb81db0da6046a9eeb2fae079753bb7df5d");
            Require(100664021, typeof(ScriptableRenderer), "RecordCustomRenderGraphPassesInEventRange", "2f211b8bc099bc4730500b9608ef0eacde08a4b132e2b330fcd74ba0fd0f2b9a");
            Require(100664022, typeof(ScriptableRenderer), "CalculateSplitEventRange", "bb89415912c9dd377c06f4a1c9c1e9112d755979957c4dc8a7037a4952652226");
            Require(100664023, typeof(ScriptableRenderer), "RecordCustomRenderGraphPasses", "29eeaeb9f2fd9bfaf4a9e79303757c5cca49afa55cea10c92591708755cae734");
            Require(100664024, typeof(ScriptableRenderer), "RecordCustomRenderGraphPasses", "1c68b6efa5fab9103c6f38993f16303874be71f95df3991d4cde0e95bb36f6f8");
            Require(100664320, typeof(UniversalRenderer), "GetRenderPassInputs", "0ba5b3461625439383f4a0cc607241b4985753120ddfde7d8653695d2f4c68d9");
            Require(100664361, typeof(UniversalRenderer), "CalculateDepthCopySchedule", "ba06d9f7eaa11c11e32e638864d781f4152ebb993164e0d747a3a266ca0896cc");
            Require(100664362, typeof(UniversalRenderer), "CalculateTextureCopySchedules", "44c5f36ad18489ff1cfa5bb7013ebc993992de0420f7b325fc24a192b2863ade");
            Require(100664359, typeof(UniversalRenderer), "RecordCustomPassesWithDepthCopyAndMotion", "709665328fa5c9a47865131d9f4bad6eb2032c4f6d9bd70a573e00034565cbbf");
            Require(100664366, typeof(UniversalRenderer), "OnMainRendering", "c339566ea991d357cbcc4ee1fb293f565342379848487ef3b50bc00c506cf9b8");
            var parameters = InputSummary.GetParameters();
            if (!InputSummary.IsStatic || parameters.Length != 6 || parameters.Take(4).Any(value => value.ParameterType != typeof(bool))
                || parameters[4].ParameterType != typeof(List<ScriptableRenderPass>) || Motion == null
                || Motion.FieldType != parameters[5].ParameterType || !typeof(ScriptableRenderPass).IsAssignableFrom(Motion.FieldType))
                throw new NotSupportedException("The pinned native motion/input-summary owner signature changed.");
            var transparent = Module.ResolveField(0x040002f4);
            var settings = Module.ResolveField(0x040002f3);
            var shouldReceive = Module.ResolveField(0x040008a5);
            if (transparent.DeclaringType != typeof(UniversalRenderer) || transparent.Name != "m_RenderTransparentForwardPass"
                || settings.DeclaringType != typeof(UniversalRenderer) || settings.Name != "m_TransparentSettingsPass"
                || shouldReceive.DeclaringType != transparent.FieldType || shouldReceive.Name != "m_ShouldTransparentsReceiveShadows"
                || shouldReceive.FieldType != typeof(bool))
                throw new NotSupportedException("The actual pre-transparent native settings/draw ownership changed.");
            readEventRange = (Func<RenderPassEvent, int>)EventRange.CreateDelegate(typeof(Func<RenderPassEvent, int>));
            pinned = true;
        }
        internal static ScriptableRenderPass ReadMotionPass(ScriptableRenderer renderer)
        {
            RequireAvailable();
            if (!(renderer is UniversalRenderer) || !(Motion.GetValue(renderer) is ScriptableRenderPass pass))
                throw new NotSupportedException("The actual pipeline motion-vector producer is unavailable.");
            // The same actual range getter feeds both native wrappers and the split.
            // Only the AfterTransparents event range is needed by this capability.
            if (readEventRange(RenderPassEvent.AfterRenderingTransparents) != 50
                || readEventRange(RenderPassEvent.BeforeRenderingTransparents) != 50)
                throw new NotSupportedException("The native AfterTransparents event range changed.");
            return pass;
        }
        private static void Require(int token, Type owner, string name, string expected)
        {
            var method = (MethodInfo)Module.ResolveMethod(token);
            if (method.DeclaringType != owner || method.Name != name || method.ReturnType != typeof(void) && token != InputSummary.MetadataToken && token != 100664361 && token != 100664362)
                throw new NotSupportedException("The actual scheduling member identity changed: " + name);
            var bytes = method.GetMethodBody()?.GetILAsByteArray();
            using (var hash = SHA256.Create())
                if (bytes == null || string.Concat(hash.ComputeHash(bytes).Select(value => value.ToString("x2"))) != expected)
                    throw new NotSupportedException("The actual scheduling body is unverified: " + name);
        }
    }
}
