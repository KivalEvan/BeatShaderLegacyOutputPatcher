using System.Collections.Generic;

namespace ShaderConversion
{
    internal static class LegacyCameraProfiles
    {
        internal static RuntimeBufferPlan Create(int size)
        {
            ShaderFields.Require(size == 128 || size == 144, "Unsupported legacy UnityPerCamera byte size " + size);
            var parameters = new List<RuntimeBufferParameter>
            {
                new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_SinTime", 16, 4),
                new RuntimeBufferParameter("_CosTime", 32, 4), new RuntimeBufferParameter("unity_DeltaTime", 48, 4)
            };
            if (size == 144) parameters.Add(new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3));
            var offset = size == 128 ? 64 : 80;
            parameters.Add(new RuntimeBufferParameter("_ProjectionParams", offset, 4));
            parameters.Add(new RuntimeBufferParameter("_ScreenParams", offset + 16, 4));
            parameters.Add(new RuntimeBufferParameter("_ZBufferParams", offset + 32, 4));
            parameters.Add(new RuntimeBufferParameter("unity_OrthoParams", offset + 48, 4));
            return new RuntimeBufferPlan("UnityPerCamera", "_ShaderConversion_LegacyUnityPerCamera_" + size, size, parameters.AsReadOnly());
        }

        internal static RuntimeBufferPlan Cubemap(bool stereo)
        {
            var parameters = new List<RuntimeBufferParameter>(Create(stereo ? 128 : 144).Parameters);
            parameters.Add(new RuntimeBufferParameter("unity_HalfStereoSeparation", stereo ? 128 : 144, 4, arrayCount: stereo ? 2 : 0));
            return new RuntimeBufferPlan("UnityPerCamera", stereo
                ? "_ShaderConversion_LegacyUnityPerCameraCubemapSpi_160"
                : "_ShaderConversion_LegacyUnityPerCameraCubemapMono_160", 160, parameters.AsReadOnly());
        }

        internal static RuntimeBufferPlan PerFrame(bool projection = false)
        {
            var parameters = new List<RuntimeBufferParameter>();
            if (projection) parameters.Add(new RuntimeBufferParameter("glstate_matrix_projection", 80, 4, matrixRows: 4));
            parameters.Add(new RuntimeBufferParameter("unity_MatrixV", 144, 4, matrixRows: 4));
            parameters.Add(new RuntimeBufferParameter("unity_MatrixInvV", 208, 4, matrixRows: 4));
            parameters.Add(new RuntimeBufferParameter("unity_MatrixVP", 272, 4, matrixRows: 4));
            parameters.Add(new RuntimeBufferParameter("unity_StereoEyeIndex", 336, 1, numericType: UnityShaderNumericType.Int32));
            // A distinct alias preserves the original profile and its reports byte-for-byte.
            var binding = projection ? "_ShaderConversion_LegacyUnityPerFrameProjection_368" : "_ShaderConversion_LegacyUnityPerFrame_368";
            return new RuntimeBufferPlan("UnityPerFrame", binding, 368, parameters.AsReadOnly());
        }
    }
}
