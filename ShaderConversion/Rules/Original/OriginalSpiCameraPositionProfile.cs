using System.Collections.Generic;
using System.Linq;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class OriginalSpiCameraPositionProfile
    {
        internal static bool HasDistinctOriginalResources(OriginalSpiSourceLayout mono, OriginalSpiSourceLayout stereo)
            => mono.Textures.Count != stereo.Textures.Count || !mono.Textures.Zip(stereo.Textures, (a, b) =>
                    a.BindingName == b.BindingName && a.Register == b.Register && a.UnityDimension == b.UnityDimension
                    && a.SamplerRegister == b.SamplerRegister).All(same => same)
                || mono.Samplers.Count != stereo.Samplers.Count || !mono.Samplers.Zip(stereo.Samplers,
                    (a, b) => a.Register == b.Register && a.Descriptor == b.Descriptor).All(same => same);

        internal static OriginalSpiCameraFieldPlan Read(OriginalSpiSourceLayout mono, OriginalSpiSourceLayout stereo)
        {
            var target = stereo.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == "UnityStereoGlobals");
            Require(target != null && target.Layout.ByteSize == 1088, "Camera-field profile lacks its complete original paired group");
            var result = new List<OriginalStaticFirstEyeField>();
            void Field(string group, int bytes, string sourceName, int sourceOffset, string targetName, int targetOffset, int rows, int width)
            {
                var source = mono.Buffers.SingleOrDefault(b => b.Layout.SourceBufferName == group);
                var a = source?.Layout.Members.Select(m => m.Parameter).SingleOrDefault(p => p.Semantic == sourceName);
                var b = target.Layout.Members.Select(m => m.Parameter).SingleOrDefault(p => p.Semantic == targetName);
                if (a == null || b == null) return;
                Require(source.Layout.ByteSize == bytes && a.NumericType == UnityShaderNumericType.Float32
                    && a.ByteOffset == sourceOffset && a.ComponentCount == width && a.MatrixRows == rows && a.ArrayCount == 0
                    && b.NumericType == a.NumericType && b.ByteOffset == targetOffset && b.ComponentCount == width
                    && b.MatrixRows == rows && b.ArrayCount == 2, "Camera-field profile requires its exact original typed native association");
                int count = System.Math.Max(1, rows);
                result.Add(new OriginalStaticFirstEyeField(source.Register, sourceOffset / 16, target.Register, targetOffset / 16,
                    count, (1 << width) - 1, count));
            }
            Field("UnityPerCamera", 144, "_WorldSpaceCameraPos", 64, "unity_StereoWorldSpaceCameraPos", 1024, 0, 3);
            Field("UnityPerFrame", 368, "glstate_matrix_projection", 80, "unity_StereoMatrixP", 0, 4, 4);
            Field("UnityPerFrame", 368, "unity_MatrixV", 144, "unity_StereoMatrixV", 128, 4, 4);
            Field("UnityPerFrame", 368, "unity_MatrixInvV", 208, "unity_StereoMatrixInvV", 256, 4, 4);
            Field("UnityPerFrame", 368, "unity_MatrixVP", 272, "unity_StereoMatrixVP", 384, 4, 4);
            Field("UnityPerCameraRare", 352, "unity_CameraProjection", 96, "unity_StereoCameraProjection", 512, 4, 4);
            Field("UnityPerCameraRare", 352, "unity_CameraInvProjection", 160, "unity_StereoCameraInvProjection", 640, 4, 4);
            Field("UnityPerCameraRare", 352, "unity_CameraToWorld", 288, "unity_StereoCameraToWorld", 896, 4, 4);
            try { return new OriginalSpiCameraFieldPlan(mono.Plan, stereo.Plan, result); }
            catch (System.ArgumentException error) { throw new UnsupportedShaderException("Camera-field original resource contract: " + error.Message); }
        }
    }
}
