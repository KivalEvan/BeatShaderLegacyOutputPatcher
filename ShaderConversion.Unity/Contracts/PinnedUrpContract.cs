using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    internal static class PinnedUrpContract
    {
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private const string TargetUnityVersion = "6000.3.19f1";
        internal static readonly FieldInfo FeatureList = typeof(ScriptableRenderer).GetField("m_RendererFeatures", InstanceFields);
        private static readonly FieldInfo PixelWidth = typeof(UniversalCameraData).GetField("pixelWidth", InstanceFields);
        private static readonly FieldInfo PixelHeight = typeof(UniversalCameraData).GetField("pixelHeight", InstanceFields);
        private static readonly FieldInfo Aspect = typeof(UniversalCameraData).GetField("aspectRatio", InstanceFields);
        private static readonly FieldInfo Position = typeof(UniversalCameraData).GetField("worldSpaceCameraPos", InstanceFields);
        private static readonly MethodInfo GpuProjection = typeof(UniversalCameraData).GetMethod("GetGPUProjectionMatrix", InstanceFields, null, new[] { typeof(bool), typeof(int) }, null);
        private static readonly PropertyInfo RenderingModeProperty = typeof(UniversalRenderer).GetProperty("renderingModeActual", InstanceFields);
        private static readonly PropertyInfo DepthPrimingProperty = typeof(ScriptableRenderer).GetProperty("useDepthPriming", InstanceFields);
        private static readonly Lazy<CameraAccess> Access = new Lazy<CameraAccess>(() => new CameraAccess());
        private static readonly Lazy<Func<ScriptableRenderContext, ScriptableRenderContext, bool>> ContextComparison =
            new Lazy<Func<ScriptableRenderContext, ScriptableRenderContext, bool>>(() => CreateRenderContextComparison(Application.unityVersion));
        private static readonly Lazy<bool> Validated = new Lazy<bool>(() =>
        {
            var version = Application.unityVersion;
            if (version != TargetUnityVersion)
                throw new NotSupportedException("Runtime reflection is pinned to Unity " + TargetUnityVersion + " / URP 17.3; found " + version + ".");
            ValidateSignatures();
            return true;
        });

        internal static void Validate() => _ = Validated.Value;
        internal static Func<ScriptableRenderContext, ScriptableRenderContext, bool> RenderContextsEqual => ContextComparison.Value;

        private static Func<ScriptableRenderContext, ScriptableRenderContext, bool> CreateRenderContextComparison(string unityVersion)
        {
            if (unityVersion == TargetUnityVersion)
            {
                var pointer = typeof(ScriptableRenderContext).GetField("m_Ptr", InstanceFields);
                if (pointer?.FieldType == typeof(IntPtr))
                {
                    // This player compares only m_Ptr, but its Equals boxes the other IntPtr.
                    // This is identity only. The host still checks the live scope and epoch.
                    var left = Expression.Parameter(typeof(ScriptableRenderContext));
                    var right = Expression.Parameter(typeof(ScriptableRenderContext));
                    return Expression.Lambda<Func<ScriptableRenderContext, ScriptableRenderContext, bool>>(
                        Expression.Equal(Expression.Field(left, pointer), Expression.Field(right, pointer)), left, right).Compile();
                }
            }
            return static (left, right) => left.Equals(right);
        }
        private static void ValidateSignatures()
        {
            if (FeatureList == null || FeatureList.FieldType != typeof(List<ScriptableRendererFeature>)
                || PixelWidth?.FieldType != typeof(int) || PixelHeight?.FieldType != typeof(int)
                || Aspect?.FieldType != typeof(float) || Position?.FieldType != typeof(Vector3)
                || GpuProjection?.ReturnType != typeof(Matrix4x4) || RenderingModeProperty?.PropertyType != typeof(RenderingMode)
                || DepthPrimingProperty?.PropertyType != typeof(bool))
                throw new NotSupportedException("The installed URP camera/feature signatures do not match the pinned contract.");
        }

        internal static void ValidateRenderer(ScriptableRenderer renderer, bool currentFrame, bool forwardOnly = false)
        {
            if (!(renderer is UniversalRenderer universal)) throw new NotSupportedException("Only the 3D UniversalRenderer is supported.");
            var access = Access.Value;
            var mode = access.ReadMode(universal);
            if (forwardOnly && mode != RenderingMode.Forward) throw new NotSupportedException("The experimental SPI pilot requires Forward, not ForwardPlus or Deferred.");
            if (mode != RenderingMode.Forward && mode != RenderingMode.ForwardPlus)
                throw new NotSupportedException("Deferred rendering equivalence is not implemented; use a supported forward renderer.");
            if ((currentFrame && access.ReadDepthPriming(renderer)) || universal.depthPrimingMode == DepthPrimingMode.Forced)
                throw new NotSupportedException("Active depth priming can override authored depth states and requires an equivalent DepthOnly prepass; this adapter does not provide one.");
        }

        internal static float Width(UniversalCameraData data) => data.renderType == CameraRenderType.Overlay ? Access.Value.ReadWidth(data) : data.camera.pixelWidth;
        internal static float Height(UniversalCameraData data) => data.renderType == CameraRenderType.Overlay ? Access.Value.ReadHeight(data) : data.camera.pixelHeight;
        internal static float AspectRatio(UniversalCameraData data) => Access.Value.ReadAspect(data);
        internal static Vector3 CameraPosition(UniversalCameraData data) => Access.Value.ReadPosition(data);
        // URP's RenderGraph path uses this overload, not the obsolete compatibility-mode projection getter.
        internal static Matrix4x4 Projection(UniversalCameraData data, bool flipped) => Projection(data, flipped, 0);
        internal static Matrix4x4 Projection(UniversalCameraData data, bool flipped, int eye) => Access.Value.ReadProjection(data, flipped, eye);

        private sealed class CameraAccess
        {
            internal readonly Func<UniversalRenderer, RenderingMode> ReadMode;
            internal readonly Func<ScriptableRenderer, bool> ReadDepthPriming;
            internal readonly Func<UniversalCameraData, bool, int, Matrix4x4> ReadProjection;
            internal readonly Func<UniversalCameraData, int> ReadWidth, ReadHeight;
            internal readonly Func<UniversalCameraData, float> ReadAspect;
            internal readonly Func<UniversalCameraData, Vector3> ReadPosition;

            internal CameraAccess()
            {
                ValidateSignatures();
                ReadMode = (Func<UniversalRenderer, RenderingMode>)RenderingModeProperty.GetGetMethod(true)
                    .CreateDelegate(typeof(Func<UniversalRenderer, RenderingMode>));
                ReadDepthPriming = (Func<ScriptableRenderer, bool>)DepthPrimingProperty.GetGetMethod(true)
                    .CreateDelegate(typeof(Func<ScriptableRenderer, bool>));
                ReadProjection = (Func<UniversalCameraData, bool, int, Matrix4x4>)GpuProjection
                    .CreateDelegate(typeof(Func<UniversalCameraData, bool, int, Matrix4x4>));
                ReadWidth = BindFieldGetter<UniversalCameraData, int>(PixelWidth);
                ReadHeight = BindFieldGetter<UniversalCameraData, int>(PixelHeight);
                ReadAspect = BindFieldGetter<UniversalCameraData, float>(Aspect);
                ReadPosition = BindFieldGetter<UniversalCameraData, Vector3>(Position);
            }
        }

        internal static Func<TOwner, T> BindFieldGetter<TOwner, T>(FieldInfo field)
        {
            var owner = Expression.Parameter(typeof(TOwner));
            return Expression.Lambda<Func<TOwner, T>>(Expression.Field(Expression.Convert(owner, field.DeclaringType), field), owner).Compile();
        }

        internal static Func<TOwner, T> BindPropertyGetter<TOwner, T>(PropertyInfo property)
        {
            var owner = Expression.Parameter(typeof(TOwner));
            var value = Expression.Property(Expression.Convert(owner, property.DeclaringType), property);
            return Expression.Lambda<Func<TOwner, T>>(Expression.Convert(value, typeof(T)), owner).Compile();
        }

        internal static Action<TOwner, T> BindFieldSetter<TOwner, T>(FieldInfo field)
        {
            var owner = Expression.Parameter(typeof(TOwner));
            var value = Expression.Parameter(typeof(T));
            var target = Expression.Field(Expression.Convert(owner, field.DeclaringType), field);
            return Expression.Lambda<Action<TOwner, T>>(Expression.Assign(target, value), owner, value).Compile();
        }
    }
}
