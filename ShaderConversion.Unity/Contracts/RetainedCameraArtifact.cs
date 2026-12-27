using System;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Exact separately appended camera-only Shader, with all original roles retained in the source object.</summary>
    public sealed class RetainedCameraArtifact
    {
        internal RetainedCameraArtifact(OriginalPrivateShaderProjection projection, RetainedCameraRoleProof proof)
        {
            Proof = proof; PrivateShaderPathId = projection.PrivateId;
            PrivateShaderSha256 = projection.PrivateSha256;
            if (PrivateShaderSha256 != proof.PrivateShaderSha256)
                throw new NotSupportedException("Retained camera requires the exact proved native serialized Shader payload.");
        }
        /// <summary>Full unchanged source report and complete-tree role association.</summary>
        public RetainedCameraRoleProof Proof { get; }
        /// <summary>Separate local Shader PathID in the owning source member.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Exact complete private serialized Shader hash.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Distinct native Shader name, never used to select the profile.</summary>
        public string PrivateShaderName => Proof.NativeShaderName;
        internal static RetainedCameraArtifact Create(PreparationArchive sourceBytes, ShaderConversionReport report, out PreparationArchive output)
        {
            RetainedCameraRoleProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(sourceBytes, report, (tree, version) =>
            {
                proof = RetainedCameraRoleProof.Create(tree, report, version);
                return proof.CopyPrivateTree();
            });
            var artifact = new RetainedCameraArtifact(projection, proof);
            output = projection.Archive;
            return artifact;
        }
    }

    /// <summary>One exact original native Material owner and its retained camera projection.</summary>
    public sealed class PreparedRetainedCameraMaterial
    {
        internal PreparedRetainedCameraMaterial(string member, long id, ShaderConversionReport report, RetainedCameraArtifact artifact, PreparedMaterialSourceOwner sourceOwner = null)
        { SerializedFile = member; MaterialPathId = id; Report = report; Artifact = artifact; SourceOwner = sourceOwner; }
        /// <summary>Exact owning serialized member.</summary>
        public string SerializedFile { get; }
        /// <summary>Unchanged original Material PathID.</summary>
        public long MaterialPathId { get; }
        /// <summary>The unchanged report instance in the complete conversion.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Separately appended camera-only Shader and full original source association.</summary>
        public RetainedCameraArtifact Artifact { get; }
        internal PreparedMaterialSourceOwner SourceOwner { get; }
        internal string MaterialMemberId => SourceOwner?.Material.MemberId ?? SerializedFile;
        internal string ShaderMemberId => SourceOwner?.Shader.MemberId ?? Report.SerializedFile;
    }

    internal sealed class LoadedRetainedCameraMaterial
    {
        internal readonly PreparedRetainedCameraMaterial Owner;
        internal readonly Material Source;
        internal readonly Shader OriginalShader, PrivateShader;
        private readonly LoadedCurrentUrpForwardBundle bundle;
        internal LoadedRetainedCameraMaterial(LoadedCurrentUrpForwardBundle bundle, PreparedRetainedCameraMaterial owner)
        {
            this.bundle = bundle; Owner = owner;
            Source = bundle.Get(owner.MaterialMemberId, owner.MaterialPathId) as Material;
            OriginalShader = bundle.Get(owner.ShaderMemberId, owner.Report.ShaderPathId) as Shader;
            PrivateShader = bundle.Get(owner.ShaderMemberId, owner.Artifact.PrivateShaderPathId) as Shader;
            Validate();
        }
        internal void Validate()
        {
            if (!Source || !OriginalShader || !PrivateShader || OriginalShader == PrivateShader
                || Source.shader != OriginalShader || !OriginalShader.isSupported || !PrivateShader.isSupported
                || bundle.Get(Owner.MaterialMemberId, Owner.MaterialPathId) != Source
                || bundle.Get(Owner.ShaderMemberId, Owner.Report.ShaderPathId) != OriginalShader
                || bundle.Get(Owner.ShaderMemberId, Owner.Artifact.PrivateShaderPathId) != PrivateShader
                || PrivateShader.name != Owner.Artifact.PrivateShaderName
                || !bundle.ShaderReports.TryGetValue(OriginalShader, out var report) || !ReferenceEquals(report, Owner.Report))
                throw new NotSupportedException("Retained camera lost its exact original Material/original Shader/private Shader owner.");
        }
    }
}
