using System;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // A companion to an admitted prepared role. It does not replace that role's
    // source, native renderer, Material, light/probe, shadow or other input proof.
    internal sealed class PreparedMonoCameraArtifact
    {
        internal readonly object SourceRole;
        internal readonly PreparedMonoCameraAliasProof Proof;
        internal readonly PreviewSubshaderIdentityReceipt SubshaderIdentity;
        internal readonly ShaderConversionReport Report;
        internal readonly long SourceExecutionShaderPathId, MonoShaderPathId;
        internal readonly string SourceExecutionShaderName, MonoShaderName;
        private PreparedMonoCameraArtifact(OriginalPrivateShaderProjection projection, object sourceRole,
            PreparedMonoCameraAliasProof proof, long sourceId, string sourceName)
        {
            SourceRole = sourceRole; Proof = proof; Report = proof.Report;
            SourceExecutionShaderPathId = sourceId; SourceExecutionShaderName = sourceName;
            MonoShaderPathId = projection.PrivateId; MonoShaderName = Get(projection.PrivateTree, "m_Name").AsString;
            SubshaderIdentity = new PreviewSubshaderIdentityReceipt(Report, proof.OriginalShaderSha256,
                proof.SubshaderIdentityInputSha256, proof.MonoShaderSha256, proof.SubshaderIdentityTagName,
                new[] { proof.SubshaderIdentityTagValue });
            if (projection.PrivateSha256 != proof.MonoShaderSha256)
                throw new NotSupportedException("The mono companion differs from its complete exact alias projection.");
            if (Proof.RetainedCapture != null) MonoCaptureRecipe = PrepareRetainedMonoCapture(this, projection.Archive);
        }
        internal PreparedMonoCaptureContractRecipe MonoCaptureRecipe { get; }

        internal static (PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes) Create(PreparationArchive sourceBytes, NativeCameraArtifact source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return Create(sourceBytes, source.Report, source, source.CopyPrivateTree(), source.SourceShaderSha256,
                source.PrivateShaderPathId, source.PrivateShaderName, source.PrivateShaderSha256);
        }
        internal static (PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes) Create(PreparationArchive sourceBytes, PreviewCurrentUrpForwardArtifact source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.Proof.UsesCurrentBloomFog)
                throw new NotSupportedException("The prepared bloom/fog pass needs a separate auxiliary mono-camera producer and coordinate proof.");
            return Create(sourceBytes, source.Report, source, source.PrivateTree.Clone(), source.Proof.SourceShaderSha256,
                source.PrivateShaderPathId, source.PrivateShaderName, source.PrivateShaderSha256);
        }
        internal static (PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes) Create(PreparationArchive sourceBytes, PreparedNamedCaptureShader source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (source.OriginalSpiCamera == null)
                throw new NotSupportedException("A retained mono capture needs its authenticated original-SPI source pairing.");
            return Create(sourceBytes, source.Report, source, source.CopyPrivateTree(), source.SourceShaderSha256,
                source.PrivateShaderPathId, source.PrivateShaderName, source.PrivateShaderSha256);
        }
        private static (PreparedMonoCameraArtifact Artifact, PreparationArchive Bytes) Create(PreparationArchive sourceBytes, ShaderConversionReport report, object role,
            AssetTypeValueField execution, string originalHash, long executionId, string executionName, string executionHash)
        {
            PreparedMonoCameraAliasProof proof = null;
            var projection = OriginalPrivateShaderProjection.Create(sourceBytes, report, (original, version, bigEndian) =>
            {
                if (bigEndian || PreviewCameraCaptureArtifact.Hash(original.WriteToByteArray(bigEndian)) != originalHash
                    || PreviewCameraCaptureArtifact.Hash(execution.WriteToByteArray(bigEndian)) != executionHash
                    || Get(execution, "m_Name").AsString != executionName)
                    throw new NotSupportedException("The mono companion lost its exact typed source/execution artifact lineage.");
                if (role is Original2021PlayerCameraArtifact player)
                {
                    proof = player.MonoCameraProof;
                    if (!ReferenceEquals(proof.Report, report) || proof.OriginalShaderSha256 != originalHash
                        || proof.ExecutionShaderSha256 != executionHash)
                        throw new NotSupportedException("The cached player mono proof lost its exact source and execution identity.");
                }
                else if (role is PreparedNamedCaptureShader capture)
                    proof = PreparedMonoCameraAliasProof.CreateOriginalSpiCapture(original, execution, report, version,
                        bigEndian, executionHash, capture.OriginalSpiCamera);
                else proof = PreparedMonoCameraAliasProof.Create(original, execution, report, version, bigEndian, executionHash);
                return proof.CopyPrivateTree();
            });
            return (new PreparedMonoCameraArtifact(projection, role, proof, executionId, executionName), projection.Archive);
        }

        // Call once at context admission through the exact archive-member owning getter.
        internal Shader RequireLoadedShader(Func<long, UnityEngine.Object> getter)
        {
            string source = Report.SerializedFile + ":" + Report.ShaderPathId;
            if (getter == null) throw new NotSupportedException("The mono companion has no owning Shader getter: " + source + ".");
            var original = getter(Report.ShaderPathId) as Shader;
            if (!original) throw new NotSupportedException("The mono companion has no live original Shader: " + source + ".");
            var execution = getter(SourceExecutionShaderPathId) as Shader;
            if (!execution) throw new NotSupportedException("The mono companion has no live prepared Shader: " + source + ":" + SourceExecutionShaderPathId + ".");
            var mono = getter(MonoShaderPathId) as Shader;
            if (!mono) throw new NotSupportedException("The mono companion has no live private Shader: " + source + ":" + MonoShaderPathId + ".");
            if (original == mono || execution == mono || execution.name != SourceExecutionShaderName || mono.name != MonoShaderName
                || !mono.isSupported || mono.subshaderCount < 1 || mono.GetPassCountInSubshader(0) != Proof.ExecutionPassCount)
                throw new NotSupportedException("The mono companion needs its exact original, prepared and private Shader getters: " + source
                    + "; original='" + original.name + "'#" + original.GetInstanceID()
                    + ", prepared='" + execution.name + "'#" + execution.GetInstanceID() + " (expected '" + SourceExecutionShaderName + "')"
                    + ", mono='" + mono.name + "'#" + mono.GetInstanceID() + " (expected '" + MonoShaderName + "')"
                    + ", supported=" + mono.isSupported + ", subshaders=" + mono.subshaderCount
                    + ", passes=" + (mono.subshaderCount > 0 ? mono.GetPassCountInSubshader(0) : -1)
                    + ", expectedPasses=" + Proof.ExecutionPassCount + ".");
            SubshaderIdentity.ValidateTags(mono);
            return mono;
        }
        internal void RequireConfiguredCopy(Material copy, Shader mono)
        {
            if (!mono || mono.name != MonoShaderName || !copy || copy.shader != mono || copy.passCount != Proof.ExecutionPassCount || copy.enableInstancing
                || copy.GetTag(SubshaderIdentity.TagName, false, "") != SubshaderIdentity.Values[0]
                || !copy.IsKeywordEnabled(SupportContract.Keyword)
                || copy.IsKeywordEnabled("STEREO_INSTANCING_ON") != (Proof.RetainedCapture == null)
                || new[] { "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }
                    .Any(copy.IsKeywordEnabled))
                throw new NotSupportedException("The mono companion needs its exact prepared compatibility/stereo selectors on its non-instanced private copy.");
            foreach (var bank in Proof.Banks)
                if (!copy.GetConstantBuffer(bank.BindingName).Equals(default(UnityEngine.GraphicsBufferHandle)))
                    throw new NotSupportedException("A Material override would hide the command-bound mono camera alias.");
        }
    }
}
