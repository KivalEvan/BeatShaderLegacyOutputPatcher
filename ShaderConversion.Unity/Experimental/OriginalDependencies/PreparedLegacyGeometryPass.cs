using System;
using System.Threading;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Private Unity 6 player Shader for one linked legacy D3D11 geometry pass.</summary>
    /// <remarks>The original asset owns its materials, geometry and textures. This artifact supplies no camera,
    /// buffers or draw schedule. Load the private Shader through a separate ContentFile namespace.</remarks>
    public sealed class PreparedLegacyGeometryPass
    {
        private readonly PreparedLegacyGraphicsPasses prepared;
        private PreparedLegacyGeometryPass(PreparedLegacyGraphicsPasses prepared) { this.prepared = prepared; }

        /// <summary>Exact ContentFile member in the private archive.</summary>
        public string SerializedFile => prepared.SerializedFile;
        /// <summary>Private Shader PathID, local to the artifact's namespace.</summary>
        public long ShaderPathId => prepared.ShaderPathId;
        /// <summary>Expected native Shader name.</summary>
        public string ShaderName => prepared.ShaderName;
        /// <summary>LightMode and Name of the single explicit geometry pass.</summary>
        public string PassTag => prepared.PassTags[0];
        /// <summary>SHA-256 of the unchanged source Shader payload.</summary>
        public string SourceShaderSha256 => prepared.SourceShaderSha256;
        /// <summary>SHA-256 of the private shader archive.</summary>
        public string ArchiveSha256 => prepared.ArchiveSha256;
        /// <summary>Caller-owned copy for staging as native content.</summary>
        public byte[] CopyArchiveBytes() => prepared.CopyArchiveBytes();

        /// <summary>Re-encodes the selected original mono SM4 geometry pass using a closed Unity 6 D3D11 carrier.</summary>
        /// <remarks>The carrier contains one Shader and a keywordless tier-3 vertex/geometry/fragment pass. Keep
        /// both input archives stable during preparation. Native resource producers and execution remain caller-owned.</remarks>
        public static PreparedLegacyGeometryPass Prepare(byte[] sourceArchive, string sourceMember, long sourceShaderPathId,
            int sourceSubshader, int sourcePass, byte[] playerCarrier, int carrierPass,
            OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
        {
            if (sourcePass < 0) throw new ArgumentOutOfRangeException(nameof(sourcePass));
            return new PreparedLegacyGeometryPass(PreparedLegacyGraphicsPasses.PrepareCore(sourceArchive, sourceMember,
                sourceShaderPathId, sourceSubshader, new[] { sourcePass }, playerCarrier, carrierPass, true, limits, cancellationToken));
        }
    }
}
