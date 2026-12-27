using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Verified complete-consumer/projected-shared graph plan plus one receipt-bound private shadow Texture3D Shader.</summary>
    /// <remarks>The original plan's complete retained closure, streams, external tables and original payloads remain intact.
    /// Only the private Shader is appended to its owning member and getter manifest. Normal final native GrabPass safety
    /// covers every physical retained Shader; named fallback metadata is not removed or given a new service contract.</remarks>
    public sealed class OriginalRetainedMonoShadowTexturePropertyPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalRetainedMonoShadowTexturePropertyPreviewPlan(OriginalContentPlanData data,
            OriginalSharedDependencyPreviewPlan source, PreviewRetainedMonoShadowTexturePropertyArtifact artifact, string member)
        { Data = data; Source = source; Artifact = artifact; ShaderMemberId = member; }
        /// <summary>Exact original complete-consumer/projected-shared predecessor and its closure receipts.</summary>
        public OriginalSharedDependencyPreviewPlan Source { get; }
        /// <summary>Full original-archive property-only private Shader artifact and replay receipt.</summary>
        public PreviewRetainedMonoShadowTexturePropertyArtifact Artifact { get; }
        /// <summary>Exact owning member key for both Shaders and all receipt Material getters.</summary>
        public string ShaderMemberId { get; }
        /// <summary>Exact delivered consumer archive hash.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>Exact delivered projected shared archive hash.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Unchanged authenticated original prefab PathID.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Unchanged authenticated original prefab address.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Always false; hidden declarations do not qualify native input delivery or observed shadows.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns independent delivered consumer bytes for existing final safety inspection.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Returns independent delivered shared bytes for existing final safety inspection.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        /// <summary>Adds one exact property-only private Shader to an already verified original graph load plan.</summary>
        /// <param name="source">Unchanged complete-consumer/projected-shared plan with its full retained owner closure.</param>
        /// <param name="graph">Exact original conversion graph supplying report, object, pointer and stream identities.</param>
        /// <param name="shadowReport">Exact original report instance in that graph.</param>
        /// <param name="cameraPassIndex">Explicit source-control camera pass authenticating the owner family.</param>
        /// <param name="shadowPassIndex">Explicit original retained-MONO depth ShadowCaster pass.</param>
        /// <param name="featureStates">Complete original selected shadow feature domain.</param>
        /// <param name="limits">Positive existing content budgets, or null for established defaults.</param>
        /// <returns>A distinct controlled lease plan retaining every predecessor object and the one added private getter identity.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Graph, report, closure, source, owner, private payload or preservation disagrees.</exception>
        /// <exception cref="NotSupportedException">The source shape or original shadow input is unsupported.</exception>
        public static OriginalRetainedMonoShadowTexturePropertyPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport shadowReport, int cameraPassIndex,
            int shadowPassIndex, IReadOnlyDictionary<string, bool> featureStates, OriginalContentPlanLimits limits = null)
        {
            if (source == null || graph == null || shadowReport == null || featureStates == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "Retained-MONO texture property graph differs from its exact verified original plan.");
            var record = graph.Shaders.SingleOrDefault(shader => ReferenceEquals(shader.Report, shadowReport));
            OriginalContentArchive.Require(record != null, "Retained-MONO texture property report is not the exact original graph instance.");
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits); var data = source.Data;
            var member = data.Members.Single(item => item.Id == record.MemberId && item.Name == shadowReport.SerializedFile && item.Serialized);
            OriginalContentArchive.Require(member.Objects.TryGetValue(shadowReport.ShaderPathId, out int sourceClass) && sourceClass == (int)AssetClassID.Shader,
                "Retained-MONO texture property source Shader is outside the verified retained closure.");
            byte[] originalArchive = member.Role == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
            var artifact = PreviewRetainedMonoShadowTexturePropertyArtifact.Create(originalArchive, shadowReport, cameraPassIndex, shadowPassIndex, featureStates);
            var receipt = artifact.Receipt; byte[] privateArchive = artifact.CopyBytes();
            receipt.ValidateArchive(privateArchive, shadowReport);
            var manager = new AssetsManager(); byte[] privateShader;
            try
            {
                var raw = OriginalContentArchive.Read(privateArchive, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
                int index = raw.FindIndex(item => item.Name == receipt.SerializedFile);
                var bundle = manager.LoadBundleFile(new MemoryStream(privateArchive, false), "retained-mono-texture-property-plan", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                privateShader = PreviewNativeSchedulingArtifact.ReadObject(assets.file,
                    assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == receipt.DerivedShaderPathId));
                OriginalContentArchive.Require(PreviewCameraCaptureArtifact.Hash(privateShader) == receipt.DerivedShaderSha256,
                    "Retained-MONO texture property private payload differs from its full archive receipt.");
            }
            finally { manager.UnloadAll(); }
            var consumer = OriginalContentArchive.Read(data.ConsumerBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            var shared = OriginalContentArchive.Read(data.SharedBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers, true);
            var target = (member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(item => item.Name == member.Name);
            var file = new AssetsFile();
            try
            {
                file.Read(new MemoryStream(target.Bytes, false));
                var sourceInfo = file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == receipt.ShaderPathId);
                OriginalContentArchive.Require(PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(file, sourceInfo)) == receipt.SourceShaderSha256,
                    "Retained-MONO texture property retained original Shader differs from its full archive receipt.");
                foreach (var owner in receipt.SourceMaterialSha256)
                {
                    var info = file.AssetInfos.SingleOrDefault(item => item.PathId == owner.Key);
                    OriginalContentArchive.Require(info != null && member.Objects.TryGetValue(owner.Key, out int ownerClass) && ownerClass == (int)AssetClassID.Material
                        && PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(file, info)) == owner.Value,
                        "Retained-MONO texture property plan must retain every exact original local Material owner.");
                }
            }
            finally { file.Reader?.Dispose(); }
            target.Bytes = OriginalSharedSerializedProjection.AppendVerifiedShader(target.Bytes, receipt.ShaderPathId,
                receipt.DerivedShaderPathId, privateShader, budgets);
            var members = data.Members.Select(item => new OriginalContentLoadPlan.Member {
                Id = item.Id, Name = item.Name, Role = item.Role, Serialized = item.Serialized,
                Bytes = (ulong)(item.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(raw => raw.Name == item.Name).Bytes.Length,
                Objects = item.Objects == null ? null : item.Objects.Concat(item.Id == member.Id
                    ? new[] { new KeyValuePair<long, int>(receipt.DerivedShaderPathId, (int)AssetClassID.Shader) }
                    : Array.Empty<KeyValuePair<long, int>>()).ToDictionary(pair => pair.Key, pair => pair.Value),
                Dependencies = (string[])item.Dependencies.Clone()
            }).ToArray();
            foreach (var item in members.Where(item => item.Serialized))
                OriginalPrivateShaderProjectionSafety.RequireNoNativeGrabPass((item.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(raw => raw.Name == item.Name).Bytes, "retained-MONO texture property");
            byte[] consumerBytes = OriginalPreviewArchiveWriter.Write(data.ConsumerBytes, consumer, budgets.MaximumArchiveBytes,
                budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            byte[] sharedBytes = shared.Count == 0 ? (byte[])data.SharedBytes.Clone() : OriginalPreviewArchiveWriter.Write(data.SharedBytes, shared,
                checked(budgets.MaximumArchiveBytes - consumerBytes.Length), checked(budgets.MaximumExpandedBytes - consumer.Sum(item => item.Bytes.Length)), budgets.MaximumMembers);
            OriginalContentArchive.Require((long)consumerBytes.Length + sharedBytes.Length <= budgets.MaximumArchiveBytes,
                "Retained-MONO texture property pair exceeds its archive budget.");
            var delivered = new OriginalContentPlanData(consumerBytes, sharedBytes, members, PreviewCameraCaptureArtifact.Hash(consumerBytes),
                PreviewCameraCaptureArtifact.Hash(sharedBytes), data.SharedPrefix, data.ConsumerPrefix, data.ConsumerMemberId,
                data.ContainerAddress, data.PrefabPathId, data.StreamReads);
            return new OriginalRetainedMonoShadowTexturePropertyPreviewPlan(delivered, source, artifact, member.Id);
        }

    }
}
