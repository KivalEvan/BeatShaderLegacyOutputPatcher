namespace ShaderConversion
{
    /// <summary>Typed current-camera and original-draw inputs required by the authored-time SPI source profile.</summary>
    /// <remarks>This source evidence supplies no native value, device capability, draw admission or original-clock reconstruction.</remarks>
    public sealed class AuthoredTimeOriginalDrawData
    {
        internal AuthoredTimeOriginalDrawData(string sourceVersion, int subShaderIndex, int passIndex, string lightMode,
            int originalProgramCount, int originalVertexProgramCount, int originalFragmentProgramCount,
            int originalSelectorCohortCount, int localSelectorCount,
            string objectBufferName, string objectMatrixName, int objectMatrixByteOffset, int objectBufferBytes,
            string stereoViewBufferName, string stereoViewProjectionName, int stereoViewProjectionByteOffset,
            int eyeCount, int eyeMatrixStrideBytes, int stereoViewBufferBytes,
            string timeBufferName, string timeFieldName, int timeByteOffset, int timeComponents, int timeBufferBytes,
            bool requiresOriginalMaterialGroups, bool requiresCameraScopedTime, bool requiresSameEyeMatrices,
            bool requiresVertexArrayLayer, bool requiresD3D11Options3)
        {
            SourceVersion = sourceVersion; SubShaderIndex = subShaderIndex; PassIndex = passIndex; LightMode = lightMode;
            OriginalProgramCount = originalProgramCount; OriginalVertexProgramCount = originalVertexProgramCount;
            OriginalFragmentProgramCount = originalFragmentProgramCount; OriginalSelectorCohortCount = originalSelectorCohortCount;
            LocalSelectorCount = localSelectorCount; ObjectBufferName = objectBufferName; ObjectMatrixName = objectMatrixName;
            ObjectMatrixByteOffset = objectMatrixByteOffset; ObjectBufferBytes = objectBufferBytes;
            StereoViewBufferName = stereoViewBufferName; StereoViewProjectionName = stereoViewProjectionName;
            StereoViewProjectionByteOffset = stereoViewProjectionByteOffset; EyeCount = eyeCount;
            EyeMatrixStrideBytes = eyeMatrixStrideBytes; StereoViewBufferBytes = stereoViewBufferBytes;
            TimeBufferName = timeBufferName; TimeFieldName = timeFieldName; TimeByteOffset = timeByteOffset;
            TimeComponents = timeComponents; TimeBufferBytes = timeBufferBytes;
            RequiresOriginalMaterialGroups = requiresOriginalMaterialGroups; RequiresCameraScopedTime = requiresCameraScopedTime;
            RequiresSameEyeMatrices = requiresSameEyeMatrices; RequiresVertexArrayLayer = requiresVertexArrayLayer;
            RequiresD3D11Options3 = requiresD3D11Options3;
        }

        /// <summary>Unity editor version stored by the qualified source Shader.</summary>
        public string SourceVersion { get; }
        /// <summary>Zero-based subshader index in the authored Shader.</summary>
        public int SubShaderIndex { get; }
        /// <summary>Zero-based pass index within the authored subshader.</summary>
        public int PassIndex { get; }
        /// <summary>Authored LightMode of the qualified source pass.</summary>
        public string LightMode { get; }
        /// <summary>Number of original D3D11 programs in the qualified pass across both stages.</summary>
        public int OriginalProgramCount { get; }
        /// <summary>Number of original vertex programs in the qualified pass.</summary>
        public int OriginalVertexProgramCount { get; }
        /// <summary>Number of original fragment programs in the qualified pass.</summary>
        public int OriginalFragmentProgramCount { get; }
        /// <summary>Number of original selector cohorts with a matched vertex and fragment program.</summary>
        public int OriginalSelectorCohortCount { get; }
        /// <summary>Number of authored local keyword selectors in the qualified cohort declaration.</summary>
        public int LocalSelectorCount { get; }
        /// <summary>Original constant-buffer binding that carries the object-to-world matrix.</summary>
        public string ObjectBufferName { get; }
        /// <summary>Name of the original object-to-world field consumed by the vertex program.</summary>
        public string ObjectMatrixName { get; }
        /// <summary>Byte offset of the object-to-world matrix within the original draw buffer.</summary>
        public int ObjectMatrixByteOffset { get; }
        /// <summary>Full declared byte size of the original object buffer, including unread fields.</summary>
        public int ObjectBufferBytes { get; }
        /// <summary>Target constant-buffer binding for the added vertex programs' stereo view-projection matrices.</summary>
        public string StereoViewBufferName { get; }
        /// <summary>Target matrix-array field used for per-eye view-projection reads.</summary>
        public string StereoViewProjectionName { get; }
        /// <summary>Byte offset of the first eye's view-projection matrix within the target stereo buffer.</summary>
        public int StereoViewProjectionByteOffset { get; }
        /// <summary>Number of eye matrices declared by the added stereo program.</summary>
        public int EyeCount { get; }
        /// <summary>Byte distance between successive eye view-projection matrices.</summary>
        public int EyeMatrixStrideBytes { get; }
        /// <summary>Full byte extent declared by the target stereo view buffer.</summary>
        public int StereoViewBufferBytes { get; }
        /// <summary>Original fragment constant-buffer binding that carries the native camera time.</summary>
        public string TimeBufferName { get; }
        /// <summary>Original camera-time vector name. The qualified fragment reads its y component.</summary>
        public string TimeFieldName { get; }
        /// <summary>Byte offset of the time vector within the original camera buffer.</summary>
        public int TimeByteOffset { get; }
        /// <summary>Declared number of Float32 lanes in the complete time field.</summary>
        public int TimeComponents { get; }
        /// <summary>Full byte extent declared by the original camera-time buffer.</summary>
        public int TimeBufferBytes { get; }
        /// <summary>Whether the draw must preserve the source material groups and their native override resolution.</summary>
        public bool RequiresOriginalMaterialGroups { get; }
        /// <summary>Whether the time buffer must contain the source-equivalent time for the current camera draw.</summary>
        public bool RequiresCameraScopedTime { get; }
        /// <summary>Whether view-projection selection must match the eye carried by the same draw.</summary>
        public bool RequiresSameEyeMatrices { get; }
        /// <summary>Whether the vertex program must route the eye to its render-target array layer.</summary>
        public bool RequiresVertexArrayLayer { get; }
        /// <summary>Whether runtime support for D3D11 OPTIONS3 vertex-stage render-target array indexing is required.</summary>
        public bool RequiresD3D11Options3 { get; }
    }
}
