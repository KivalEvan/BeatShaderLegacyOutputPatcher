using System;

namespace ShaderConversion.Core
{
    /// <summary>A caller-verified stereo constant-buffer layout, measured in float4 vectors.</summary>
    /// <remarks>Immutable and safe to share between concurrent conversions. The source VP bank is always legacy row 24.</remarks>
    public sealed class StereoTargetLayout
    {
        private const int StereoMatrixRowCount = 8;
        private const int MaximumBufferVectorCount = 4096;
        // Unity 6000.3 / URP 17.3 places VP at row 32 and camera positions at rows 64 and 65.
        private const int Urp17_3ViewProjectionRow = 32;
        private const int Urp17_3BufferVectorCount = 66;
        private const int CameraPositionFirstEyeRow = 64;

        /// <summary>Unity 6000.3 / URP 17.3: VP at row 32, camera positions at rows 64–65, 1056 bytes total.</summary>
        public static StereoTargetLayout Urp17_3 { get; } = new StereoTargetLayout(Urp17_3ViewProjectionRow, Urp17_3BufferVectorCount);

        /// <summary>Creates an explicit layout. The caller must verify matching Unity binding metadata.</summary>
        /// <param name="viewProjectionRow">First of eight float4 rows holding the two eye matrices.</param>
        /// <param name="bufferVectorCount">Total float4 count, from eight through 4096, including both matrices.</param>
        /// <exception cref="ArgumentOutOfRangeException">The matrices do not fit, or the count exceeds the bounded SM4 rule.</exception>
        /// <remarks>Shaders with a camera lookup require 66 vectors; that lookup stays at row 64.</remarks>
        public StereoTargetLayout(int viewProjectionRow, int bufferVectorCount)
        {
            if (bufferVectorCount < StereoMatrixRowCount || bufferVectorCount > MaximumBufferVectorCount)
                throw new ArgumentOutOfRangeException(nameof(bufferVectorCount), "The stereo buffer must contain 8–4096 float4 vectors.");
            if (viewProjectionRow < 0 || viewProjectionRow > bufferVectorCount - StereoMatrixRowCount)
                throw new ArgumentOutOfRangeException(nameof(viewProjectionRow), "Both four-row eye matrices must fit in the stereo buffer.");
            ViewProjectionRow = viewProjectionRow;
            BufferVectorCount = bufferVectorCount;
        }

        /// <summary>First VP row in float4 vectors, not bytes.</summary>
        public int ViewProjectionRow { get; }
        /// <summary>Total stereo-buffer length in float4 vectors.</summary>
        public int BufferVectorCount { get; }
        /// <summary>The only supported camera-position row; the two eyes occupy rows 64 and 65.</summary>
        public int CameraPositionRow => CameraPositionFirstEyeRow;
    }
}
