using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Selected-prefab ContentFile closure plus exactly one receipt-bound private five-stage shadow Shader.</summary>
    /// <remarks>The original source/report and selected closure remain unchanged. The new object is explicitly present in
    /// the native getter manifest. No Material PPtr, pass selection, renderer state or general admission is changed.</remarks>
    public sealed class OriginalRetainedMonoTessellationShadowPreviewPlan
    {
        internal readonly OriginalContentPlanData Data;
        private OriginalRetainedMonoTessellationShadowPreviewPlan(OriginalContentPlanData data,
            OriginalSelectedPrefabPreviewPlan source, PreviewRetainedMonoTessellationShadowArtifact artifact, string member)
        { Data = data; Source = source; Artifact = artifact; ShaderMemberId = member; }
        /// <summary>Original selected prefab closure and retained-object receipts, before the one added Shader.</summary>
        public OriginalSelectedPrefabPreviewPlan Source { get; }
        /// <summary>Full original-archive private artifact and exact replay receipt; retained separately from projection lineage.</summary>
        public PreviewRetainedMonoTessellationShadowArtifact Artifact { get; }
        /// <summary>Exact owning member key for original/private Shader, original Material and Mesh getters.</summary>
        public string ShaderMemberId { get; }
        /// <summary>Exact delivered consumer snapshot hash.</summary>
        public string ConsumerSha256 => Data.ConsumerSha256;
        /// <summary>Exact delivered shared snapshot hash.</summary>
        public string SharedSha256 => Data.SharedSha256;
        /// <summary>Authenticated original prefab PathID; load with ContentFile.GetObject.</summary>
        public long PrefabPathId => Data.PrefabPathId;
        /// <summary>Authenticated original address, retained for identity rather than AssetBundle enumeration.</summary>
        public string ContainerAddress => Data.ContainerAddress;
        /// <summary>Always false; patch execution, native buffers and observed shadows require separate qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Caller-owned consumer bytes for safety inspection and diagnostics.</summary>
        public byte[] CopyConsumerArtifactBytes() => (byte[])Data.ConsumerBytes.Clone();
        /// <summary>Caller-owned shared bytes for safety inspection and diagnostics.</summary>
        public byte[] CopySharedArtifactBytes() => (byte[])Data.SharedBytes.Clone();

        /// <summary>Projects the complete original selected owner closure, then adds one independently replayed private Shader.</summary>
        /// <param name="source">Verified complete-consumer/projected-shared original source plan.</param>
        /// <param name="graph">Exact unedited conversion graph supplying original PPtr/stream and report identities.</param>
        /// <param name="selectedReports">Every exact report selected by the original prefab renderer/Material traversal.</param>
        /// <param name="shadowReport">The exact selected five-stage original report; no derivative report is created.</param>
        /// <param name="shadowPassIndex">Explicit authored ShadowCaster index, separate from its camera pass.</param>
        /// <param name="allowPointOutputRepair">Explicit approval of the existing density/placement approximation.</param>
        /// <param name="limits">Positive existing content budgets, or null for defaults.</param>
        /// <returns>A distinct controlled lease plan retaining only the original closure and one verified added Shader.</returns>
        /// <remarks>No other private predecessor composition is accepted. Every retained original payload/type/stream and
        /// external table is preserved. All physical final Shaders retain the existing no-GrabPass/no-named-service safety checks.</remarks>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="InvalidDataException">Original source, closure, report, private lineage or preservation differs.</exception>
        /// <exception cref="NotSupportedException">A source shape or retained Shader service is unsupported.</exception>
        public static OriginalRetainedMonoTessellationShadowPreviewPlan Create(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            ShaderConversionReport shadowReport, int shadowPassIndex, bool allowPointOutputRepair, OriginalContentPlanLimits limits = null)
            => CreateCore(source, graph, selectedReports, shadowReport, shadowPassIndex, allowPointOutputRepair, false, limits);

        /// <inheritdoc cref="Create"/>
        /// <summary>Retains the full selected prefab and adds an exact original-built-in native ShadowCaster artifact.</summary>
        /// <remarks>Inputs and ownership match Create. Native scheduling is separately qualified by the complete renderer
        /// registration; creating this source plan does not establish rendering or general runtime admission.</remarks>
        public static OriginalRetainedMonoTessellationShadowPreviewPlan CreateForNativeRenderer(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            ShaderConversionReport shadowReport, int shadowPassIndex, bool allowPointOutputRepair, OriginalContentPlanLimits limits = null)
            => CreateCore(source, graph, selectedReports, shadowReport, shadowPassIndex, allowPointOutputRepair, true, limits);

        /// <summary>Qualifies the existing five-stage camera cohort and one exact authored ordinary shadow pass.</summary>
        /// <param name="source">Unedited complete consumer/projected shared graph plan.</param>
        /// <param name="graph">Matching immutable graph and reports, retained for the returned plan's lifetime.</param>
        /// <param name="selectedReports">Complete original prefab Material Shader reports.</param>
        /// <param name="allowPointOutputRepair">Explicit topology approximation permission; false returns ineligible.</param>
        /// <param name="plan">Qualified source plan, or null when this bounded cohort is ineligible.</param>
        /// <param name="status">Source eligibility outcome, including the exact rejected prerequisite.</param>
        /// <returns>True only for one source-qualified five-stage report with a complete retained shadow tuple.</returns>
        /// <remarks>Input arrays, graph and reports must not be mutated during the call or returned plan's lifetime.
        /// This is source eligibility; exact native Material/Shader/Mesh ownership is checked at registration.</remarks>
        public static bool TryCreateForNativeRenderer(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            bool allowPointOutputRepair, out OriginalRetainedMonoTessellationShadowPreviewPlan plan, out string status)
        {
            if (source == null || graph == null || selectedReports == null) throw new ArgumentNullException();
            plan = null;
            if (!allowPointOutputRepair) { status = "TopologyApproximationNotEnabled"; return false; }
            var reports = selectedReports.ToArray();
            var candidates = new List<ShaderConversionReport>();
            foreach (var report in reports)
            {
                var record = graph.Shaders.Single(value => ReferenceEquals(value.Report, report));
                var member = graph.Members.Single(value => value.MemberId == record.MemberId);
                var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                if (PreviewMonoShaderContract.TryReadTessellationMaterialFeatureFamily(bytes, report, out var family)
                    && family.UsesTessellationGeometryFeatureSelection) candidates.Add(report);
            }
            if (candidates.Count != 1) { status = "RequiresOneSourceQualifiedFiveStageCameraShader"; return false; }
            var selected = candidates[0];
            var owner = graph.Shaders.Single(value => ReferenceEquals(value.Report, selected));
            var archive = graph.Members.Single(value => value.MemberId == owner.MemberId).Archive == OriginalArchiveRole.Consumer
                ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
            try
            {
                int pass = PreviewMonoShaderContract.ReadNativeTessellationShadowPass(archive, selected);
                plan = CreateForNativeRenderer(source, graph, reports, selected, pass, allowPointOutputRepair);
                if (plan.Artifact.Receipt.Stages.SelectMany(stage => stage.NativeBuffers).SelectMany(buffer => buffer.Layout.Members)
                    .Any(field => field.Parameter.Semantic == "_WorldSpaceLightPos0"))
                { plan = null; status = "LegacyDirectionalVectorBridgeRequired"; return false; }
                status = "NativeSourceQualified"; return true;
            }
            catch (Exception failure) when (failure is InvalidDataException || failure is NotSupportedException)
            { status = "NativeSourceIneligible: " + failure.Message; return false; }
        }

        private static OriginalRetainedMonoTessellationShadowPreviewPlan CreateCore(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, IEnumerable<ShaderConversionReport> selectedReports,
            ShaderConversionReport shadowReport, int shadowPassIndex, bool allowPointOutputRepair, bool nativeBuiltIns, OriginalContentPlanLimits limits)
        {
            if (source == null || graph == null || selectedReports == null || shadowReport == null) throw new ArgumentNullException();
            var reports = selectedReports.ToArray();
            OriginalContentArchive.Require(reports.Any(report => ReferenceEquals(report, shadowReport)),
                "Retained-MONO shadow report is not part of the exact selected prefab owner reports.");
            var selected = OriginalSelectedPrefabPreviewPlan.Create(source, graph, reports, limits: limits);
            var budgets = OriginalContentLoadPlan.SnapshotLimits(limits); var data = selected.Data;
            var record = graph.Shaders.Single(shader => ReferenceEquals(shader.Report, shadowReport));
            var member = data.Members.Single(item => item.Id == record.MemberId && item.Name == shadowReport.SerializedFile && item.Serialized);
            OriginalContentArchive.Require(member.Objects.TryGetValue(shadowReport.ShaderPathId, out int sourceClass) && sourceClass == (int)AssetClassID.Shader,
                "Retained-MONO shadow source Shader is outside the complete selected prefab closure.");
            byte[] originalArchive = member.Role == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
            var artifact = nativeBuiltIns
                ? PreviewRetainedMonoTessellationShadowArtifact.CreateForNativeRenderer(originalArchive, shadowReport, shadowPassIndex, allowPointOutputRepair)
                : PreviewRetainedMonoTessellationShadowArtifact.Create(originalArchive, shadowReport, shadowPassIndex, allowPointOutputRepair);
            var receipt = artifact.Receipt; byte[] privateArchive = artifact.CopyBytes();
            receipt.ValidateArchive(privateArchive, shadowReport);
            var manager = new AssetsManager(); byte[] privateShader;
            try
            {
                var raw = OriginalContentArchive.Read(privateArchive, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
                int index = raw.FindIndex(item => item.Name == receipt.SerializedFile);
                var bundle = manager.LoadBundleFile(new MemoryStream(privateArchive, false), "selected-retained-mono-shadow", true);
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                privateShader = PreviewNativeSchedulingArtifact.ReadObject(assets.file,
                    assets.file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == receipt.DerivedShaderPathId));
                OriginalContentArchive.Require(PreviewCameraCaptureArtifact.Hash(privateShader) == receipt.DerivedShaderSha256,
                    "Selected retained-MONO shadow private payload differs from its replay receipt.");
            }
            finally { manager.UnloadAll(); }
            var consumer = OriginalContentArchive.Read(data.ConsumerBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            var shared = OriginalContentArchive.Read(data.SharedBytes, budgets.MaximumExpandedBytes, budgets.MaximumMembers, true);
            var target = (member.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(item => item.Name == member.Name);
            var file = new AssetsTools.NET.AssetsFile();
            try
            {
                file.Read(new MemoryStream(target.Bytes, false));
                var sourceInfo = file.GetAssetsOfType(AssetClassID.Shader).Single(info => info.PathId == receipt.ShaderPathId);
                OriginalContentArchive.Require(PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(file, sourceInfo)) == receipt.SourceShaderSha256,
                    "Selected retained-MONO shadow original Shader differs from its full-archive receipt.");
                foreach (var owner in receipt.SourceMaterialSha256)
                {
                    var info = file.AssetInfos.SingleOrDefault(item => item.PathId == owner.Key);
                    OriginalContentArchive.Require(info != null && member.Objects.TryGetValue(owner.Key, out int ownerClass) && ownerClass == (int)AssetClassID.Material
                        && PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(file, info)) == owner.Value,
                        "Selected retained-MONO shadow closure does not retain every exact original local Material owner.");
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
            // This scans every physical retained Shader, including the one addition, after final serialized composition.
            foreach (var item in members.Where(item => item.Serialized))
            {
                var raw = (item.Role == OriginalArchiveRole.Consumer ? consumer : shared).Single(value => value.Name == item.Name);
                OriginalSelectedPrefabPreviewPlan.ValidateRetainedShaderServices(raw.Bytes, new HashSet<long>(item.Objects.Keys), item.Objects);
            }
            byte[] consumerBytes = OriginalPreviewArchiveWriter.Write(data.ConsumerBytes, consumer, budgets.MaximumArchiveBytes,
                budgets.MaximumExpandedBytes, budgets.MaximumMembers);
            byte[] sharedBytes = shared.Count == 0 ? (byte[])data.SharedBytes.Clone() : OriginalPreviewArchiveWriter.Write(data.SharedBytes, shared,
                checked(budgets.MaximumArchiveBytes - consumerBytes.Length), checked(budgets.MaximumExpandedBytes - consumer.Sum(item => item.Bytes.Length)), budgets.MaximumMembers);
            OriginalContentArchive.Require((long)consumerBytes.Length + sharedBytes.Length <= budgets.MaximumArchiveBytes,
                "Selected retained-MONO shadow pair exceeds its archive budget.");
            var delivered = new OriginalContentPlanData(consumerBytes, sharedBytes, members,
                PreviewCameraCaptureArtifact.Hash(consumerBytes), PreviewCameraCaptureArtifact.Hash(sharedBytes), data.SharedPrefix, data.ConsumerPrefix,
                data.ConsumerMemberId, data.ContainerAddress, data.PrefabPathId, data.StreamReads);
            return new OriginalRetainedMonoTessellationShadowPreviewPlan(delivered, selected, artifact, member.Id);
        }
    }
}
