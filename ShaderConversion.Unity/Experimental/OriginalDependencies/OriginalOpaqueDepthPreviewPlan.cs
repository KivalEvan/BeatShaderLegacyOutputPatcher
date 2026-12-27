using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Complete original consumer plus one exact original-VS opaque depth Shader and its owning getter identity.</summary>
    /// <remarks>All original object payloads, embedded types, external tables, streams and addresses are preserved.
    /// The shared dependency projection is byte-exact. Only one private Shader is appended to the selected consumer member.
    /// This immutable controlled-preview plan does not qualify native program selection, inputs, scheduling or drawing.
    /// Source objects and the private Shader are borrowed until the exact owning lease is released.</remarks>
    public sealed class OriginalOpaqueDepthPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private readonly ShaderConversionReport report;
        private readonly PreviewOriginalOpaqueDepthPrograms programs;

        private OriginalOpaqueDepthPreviewPlan(OriginalContentPlanData data, OriginalSharedDependencyPreviewPlan source,
            ShaderConversionReport report, PreviewOriginalOpaqueDepthPrograms programs, string memberId, long materialId, long privateShaderId)
        {
            Data = data; Source = source; this.report = report; this.programs = programs;
            ShaderMemberId = memberId; SourceShaderPathId = report.ShaderPathId; SourceMaterialPathId = materialId; PrivateShaderPathId = privateShaderId;
        }

        /// <summary>Exact complete-consumer/projected-shared predecessor.</summary>
        public OriginalSharedDependencyPreviewPlan Source { get; }
        /// <summary>Exact retained member key for the local Material and both Shaders.</summary>
        public string ShaderMemberId { get; }
        /// <summary>Unchanged original local Material ID authenticated by the receipt.</summary>
        public long SourceMaterialPathId { get; }
        /// <summary>Unchanged original local Shader ID.</summary>
        public long SourceShaderPathId { get; }
        /// <summary>Distinct added local Shader ID; no original getter identity is changed.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>SHA-256 of the delivered complete consumer with the one appended Shader.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>SHA-256 of the unchanged delivered shared dependency projection.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>SHA-256 of the exact original Shader payload.</summary>
        public string SourceShaderSha256 => programs.SourceShaderSha256;
        /// <summary>SHA-256 of the exact original Material payload.</summary>
        public string SourceMaterialSha256 => programs.SourceMaterialSha256;
        /// <summary>SHA-256 of the appended private Shader payload.</summary>
        public string PrivateShaderSha256 => programs.DerivedShaderSha256;
        /// <summary>SHA-256 of the caller's explicit source-stage association evidence.</summary>
        public string SourceAssociationSha256 => programs.SourceAssociationSha256;
        /// <summary>Optional typed native-stereo rebase receipt; null preserves the existing private CPU camera banks.</summary>
        public OriginalOpaqueDepthNativeStereoReceipt NativeStereoReceipt => programs.NativeStereo;
        /// <summary>Unchanged original selected prefab address; never used to guess another object.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Unchanged original selected prefab ID.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Always false; serialization and lease identity do not prove native execution.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns caller-owned delivered consumer bytes; edits cannot alter this plan.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Returns caller-owned unchanged shared projection bytes.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        /// <summary>Creates the existing original-VS depth plan with private CPU stereo inputs.</summary>
        /// <remarks>Preserves the original public signature and default behavior. The explicit native-stereo overload retains the same input validation, budgets and ownership contract.</remarks>
        public static OriginalOpaqueDepthPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report, long materialPathId,
            int subshaderIndex, int passIndex, int vertexIndex, int pixelIndex, string associationSha256,
            OriginalContentPlanLimits limits = null)
            => Create(source, graph, report, materialPathId, subshaderIndex, passIndex, vertexIndex, pixelIndex,
                associationSha256, false, limits);

        /// <summary>Appends one exact effect-free original-VS opaque depth derivative to a verified full consumer plan.</summary>
        /// <param name="source">Immutable original consumer and required shared projection; never a selected-prefab omission.</param>
        /// <param name="graph">Exact graph whose full consumer and immutable report produced the source plan.</param>
        /// <param name="report">Exact report instance in that graph, with original stage and full selector linkage.</param>
        /// <param name="materialPathId">Exact local Material ID pointing to the report Shader in the retained consumer member.</param>
        /// <param name="subshaderIndex">Explicit original subshader; the current owner route requires the primary subshader.</param>
        /// <param name="passIndex">Explicit original ForwardBase pass index.</param>
        /// <param name="vertexIndex">Exact original report-linked vertex program index; no variant substitution occurs.</param>
        /// <param name="pixelIndex">Exact original linked pixel program supplying the closed effect-free eligibility proof.</param>
        /// <param name="associationSha256">SHA-256 of explicit source association evidence, checked by the projection receipt.</param>
        /// <param name="useNativeStereoViewBuffer">Explicitly append a typed original-SPI rebase to the pinned URP native stereo bank. False preserves the entire original VS and existing private CPU input route.</param>
        /// <param name="limits">Positive established content budgets, or null for existing defaults.</param>
        /// <returns>A distinct immutable controlled-preview plan; no staging, native objects or handles are acquired.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="InvalidDataException">Exact graph, report, identity, lineage, state, source stages or preservation disagree.</exception>
        /// <exception cref="NotSupportedException">The source shape or original typed inputs cannot use the existing projection machinery.</exception>
        public static OriginalOpaqueDepthPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, ShaderConversionReport report, long materialPathId,
            int subshaderIndex, int passIndex, int vertexIndex, int pixelIndex, string associationSha256,
            bool useNativeStereoViewBuffer, OriginalContentPlanLimits limits = null)
        {
            if (source == null || graph == null || report == null || associationSha256 == null) throw new ArgumentNullException();
            OriginalContentArchive.Require(source.ConsumerSha256 == PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes)
                && source.OriginalFullSharedSha256 == PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes),
                "Opaque depth graph differs from its exact verified full-consumer predecessor.");
            var record = graph.Shaders.SingleOrDefault(shader => ReferenceEquals(shader.Report, report));
            OriginalContentArchive.Require(record != null, "Opaque depth report is not the exact original graph instance.");
            var data = source.Data; var budgets = OriginalContentLoadPlan.SnapshotLimits(limits);
            var member = data.Members.SingleOrDefault(item => item.Id == record.MemberId && item.Name == report.SerializedFile
                && item.Role == OriginalArchiveRole.Consumer && item.Serialized);
            OriginalContentArchive.Require(member != null
                && member.Objects.TryGetValue(report.ShaderPathId, out int shaderClass) && shaderClass == (int)AssetClassID.Shader
                && member.Objects.TryGetValue(materialPathId, out int materialClass) && materialClass == (int)AssetClassID.Material,
                "Opaque depth requires the exact retained local consumer Shader and Material identities.");
            var consumer = OriginalContentArchive.Read(data.ConsumerBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            var target = consumer.Single(item => item.Name == member.Name);
            var file = new AssetsFile(); PreviewOriginalOpaqueDepthPrograms programs; long privateId;
            try
            {
                file.Read(new MemoryStream(target.Bytes, false));
                OriginalContentArchive.Require(file.Metadata.TypeTreeEnabled, "Opaque depth requires exact embedded source type trees.");
                AssetTypeValueField Tree(long id, AssetClassID expected)
                {
                    var info = file.AssetInfos.SingleOrDefault(item => item.PathId == id);
                    OriginalContentArchive.Require(info != null && info.GetTypeId(file) == (int)expected,
                        "Opaque depth lost a typed source identity in its exact consumer member.");
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                    var tree = template.MakeValue(file.Reader, file.Header.DataOffset + info.ByteOffset);
                    OriginalContentArchive.Require(tree.WriteToByteArray(file.Header.Endianness)
                        .SequenceEqual(PreviewNativeSchedulingArtifact.ReadObject(file, info)), "Opaque depth source tree does not roundtrip exactly.");
                    return tree;
                }
                var shader = Tree(report.ShaderPathId, AssetClassID.Shader); var material = Tree(materialPathId, AssetClassID.Material);
                string shaderHash = PreviewCameraCaptureArtifact.Hash(shader.WriteToByteArray(file.Header.Endianness));
                string materialHash = PreviewCameraCaptureArtifact.Hash(material.WriteToByteArray(file.Header.Endianness));
                string lineage = string.Join("\n", member.Id, member.Name, report.ShaderPathId.ToString(CultureInfo.InvariantCulture),
                    materialPathId.ToString(CultureInfo.InvariantCulture), shaderHash, materialHash,
                    subshaderIndex.ToString(CultureInfo.InvariantCulture), passIndex.ToString(CultureInfo.InvariantCulture),
                    vertexIndex.ToString(CultureInfo.InvariantCulture), pixelIndex.ToString(CultureInfo.InvariantCulture), associationSha256);
                if (useNativeStereoViewBuffer) lineage += "\nNativeStereoViewBuffer/1";
                string privateName = "Hidden/ShaderConversionPreview/OriginalOpaqueDepth/" + PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(lineage));
                programs = PreviewMonoShaderContract.BuildOriginalOpaqueDepthPrograms(shader, material, report, file.Metadata.UnityVersion,
                    subshaderIndex, passIndex, vertexIndex, pixelIndex, shaderHash, materialHash, associationSha256, privateName, file.Header.Endianness,
                    useNativeStereoViewBuffer);
                OriginalContentArchive.Require(programs.SourceSubshader == 0
                    && string.Equals(programs.SourceLightMode, "ForwardBase", StringComparison.OrdinalIgnoreCase),
                    "Current opaque depth owner requires the exact primary ForwardBase role; another role has no scheduling proof.");
                privateId = long.MinValue;
                while (member.Objects.ContainsKey(privateId)) privateId = checked(privateId + 1);
                OriginalContentArchive.Require(privateId != 0, "Opaque depth has no available private local Shader identity.");
            }
            finally { file.Reader?.Dispose(); }
            target.Bytes = OriginalSharedSerializedProjection.AppendVerifiedShader(target.Bytes, report.ShaderPathId,
                privateId, programs.ShaderBytes, budgets);
            var shared = OriginalContentArchive.Read(data.SharedBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers, true);
            foreach (var item in data.Members.Where(item => item.Serialized))
                OriginalPrivateShaderProjectionSafety.RequireNoNativeGrabPass((item.Role == OriginalArchiveRole.Consumer ? consumer : shared)
                    .Single(raw => raw.Name == item.Name).Bytes, "original opaque depth");
            long expanded = consumer.Sum(item => (long)item.Bytes.Length) + shared.Sum(item => (long)item.Bytes.Length);
            OriginalContentArchive.Require(expanded <= budgets.MaximumExpandedBytes, "Opaque depth pair exceeds its expanded content budget.");
            byte[] consumerBytes = OriginalPreviewArchiveWriter.Write(data.ConsumerBytes, consumer,
                checked(budgets.MaximumArchiveBytes - data.SharedBytes.Length), budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            OriginalContentArchive.Require((long)consumerBytes.Length + data.SharedBytes.Length <= budgets.MaximumArchiveBytes,
                "Opaque depth pair exceeds its archive budget.");
            var members = data.Members.Select(item => new OriginalContentLoadPlan.Member {
                Id = item.Id, Name = item.Name, Role = item.Role, Serialized = item.Serialized,
                Bytes = item.Id == member.Id ? (ulong)target.Bytes.Length : item.Bytes,
                Objects = item.Objects == null ? null : item.Objects.Concat(item.Id == member.Id
                    ? new[] { new KeyValuePair<long, int>(privateId, (int)AssetClassID.Shader) }
                    : Array.Empty<KeyValuePair<long, int>>()).ToDictionary(pair => pair.Key, pair => pair.Value),
                Dependencies = (string[])item.Dependencies.Clone()
            }).ToArray();
            var delivered = new OriginalContentPlanData(consumerBytes, (byte[])data.SharedBytes.Clone(), members,
                PreviewCameraCaptureArtifact.Hash(consumerBytes), data.SharedSha256, data.SharedPrefix, data.ConsumerPrefix,
                data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, data.StreamReads);
            return new OriginalOpaqueDepthPreviewPlan(delivered, source, report, programs, member.Id, materialPathId, privateId);
        }

        /// <summary>Gets the appended private Shader from this exact live lease by member and signed ID.</summary>
        /// <param name="lease">Still-loaded controlled lease returned for this plan by OriginalContentLoader.</param>
        /// <returns>Borrowed Shader; never destroy it or keep it after lease release.</returns>
        /// <exception cref="InvalidOperationException">The lease belongs to another plan, is not loaded or is being released.</exception>
        /// <exception cref="NotSupportedException">The native owning getter does not return the exact private Shader type.</exception>
        public Shader GetPrivateShader(OriginalContentLease lease)
        {
            RequireLiveLease(lease);
            var shader = lease.GetObject(ShaderMemberId, PrivateShaderPathId) as Shader;
            if (!shader) throw new NotSupportedException("Opaque depth private Shader owning getter is unavailable.");
            return shader;
        }

        internal void RequireLiveLease(OriginalContentLease lease)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (!lease.OwnsOpaqueDepthPlan(this) || !lease.IsLoaded)
                throw new InvalidOperationException("Opaque depth getter requires its exact still-loaded full-consumer controlled lease.");
        }

        internal PreviewOriginalOpaqueDepthOwner BindOwner(OriginalContentLease lease, long rendererPathId, int materialSlot)
            => BindOwner(lease, rendererPathId, materialSlot, false);

        internal PreviewOriginalOpaqueDepthOwner BindOwner(OriginalContentLease lease, long rendererPathId, int materialSlot, bool preparePreview)
        {
            RequireLiveLease(lease);
            // Every validation and every later borrowed getter rechecks actual
            // plan/lifetime ownership before entering the native ContentFile getter.
            return PreviewMonoShaderContract.BindOriginalOpaqueDepthOwner(Source.CopyConsumerArtifactBytes(), report, programs,
                rendererPathId, materialSlot, PrivateShaderPathId, SourceMaterialPathId, id => {
                    RequireLiveLease(lease);
                    return lease.GetObject(ShaderMemberId, id);
                }, preparePreview);
        }
    }
}
