using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderConversion.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    public sealed partial class OriginalSelectedPrefabPreviewPlan
    {
        /// <summary>Projects the catalog's resolved assets together, holding addresses that reach unsupported captures, script-indexed types or deliberately excluded TextMesh fonts.</summary>
        /// <remarks>The source plan's primary prefab must be requested and qualify. Other assets retain their exact
        /// typed identity. The optional camera and VertexLit carrier apply to the primary prefab. Native safety and
        /// runtime services still require the usual prepared graph and capture-load checks.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureQualifiedAssets(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog, string cameraAddress = null,
            byte[] playerCarrier = null, int carrierPass = 0, OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
            => CreateCatalog(source, graph, catalog, cameraAddress, playerCarrier, carrierPass, limits, cancellationToken, null);

        /// <summary>Allows a private prefab projection to omit independently owned MeshRenderers whose capture cannot be supplied.</summary>
        /// <remarks>Only use when the consumer accepts missing renderer components. Keep the returned holds with the degraded result.
        /// An address still needs a remaining drawable owner. Other references to a held capture remain unsupported.</remarks>
        public static OriginalSelectedPrefabPreviewPlan CreateCaptureIsolatedAssets(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog, out IReadOnlyList<string> rendererHolds,
            OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
        {
            var removed = new List<string>();
            var plan = CreateCatalog(source, graph, catalog, null, null, 0, limits, cancellationToken, removed);
            rendererHolds = removed.AsReadOnly();
            return plan;
        }

        private static OriginalSelectedPrefabPreviewPlan CreateCatalog(OriginalSharedDependencyPreviewPlan source,
            OriginalUnadmittedShaderGraphResult graph, OriginalContentAssetCatalog catalog, string cameraAddress,
            byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits, CancellationToken cancellationToken,
            List<string> rendererHolds)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (!catalog.Owns(source.Data)) throw new ArgumentException("Use the catalog prepared from this exact source plan.", nameof(catalog));
            if (carrierPass < 0) throw new ArgumentOutOfRangeException(nameof(carrierPass));
            cancellationToken.ThrowIfCancellationRequested();
            OriginalContentArchive.Require(source.ConsumerSha256 == graph.ConsumerArtifactSha256
                && source.OriginalFullSharedSha256 == graph.SharedArtifactSha256, "The catalog and original graph differ.");

            var edges = graph.Pointers.ToLookup(pointer => (pointer.SourceMemberId, pointer.OwnerPathId));
            var shaders = graph.Shaders.ToDictionary(shader => (shader.MemberId, shader.PathId));
            var members = source.Data.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
            var scriptedObjects = new HashSet<(string, long)>();
            foreach (var member in graph.Members)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member.Preparation == null) continue;
                var types = member.Preparation.Types;
                foreach (var obj in member.Objects)
                    if (types[obj.TypeIndex].ScriptTypeIndex != -1)
                        scriptedObjects.Add((member.MemberId, obj.PathId));
            }
            var qualified = new Dictionary<(string, long), CaptureQualification>();
            var captureHolds = new Dictionary<(string, long), string>();

            foreach (var held in graph.Shaders)
                if (held.LocalHoldReason != null) captureHolds.Add((held.MemberId, held.PathId), held.LocalHoldReason);

            void Qualify(OriginalGraphShaderRecord shader, PreviewOriginalCaptureScope scope)
            {
                var id = (shader.MemberId, shader.PathId);
                if (qualified.ContainsKey(id) || captureHolds.ContainsKey(id)) return;
                var archive = members[shader.MemberId].Role == OriginalArchiveRole.Consumer
                    ? source.Data.ConsumerBytes : source.Data.SharedBytes;
                var report = shader.Report;
                try
                {
                    qualified.Add(id, QualifyCaptureSource(archive, shader.OutputPayloadSha256, report, scope));
                }
                catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                { captureHolds.Add(id, report.ShaderName + " [" + shader.PathId + "]: " + failure.Message); }
            }

            // An anonymous capture owns its own copy. Qualify it independently before
            // testing for readers of a named copy. Every root reaching a held shader
            // is excluded below, including through indirect dependencies.
            var captureScope = PreviewOriginalCaptureScope.Read(graph, shader =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Qualify(shader, null);
                return captureHolds.ContainsKey((shader.MemberId, shader.PathId));
            });
            var reports = new HashSet<ShaderConversionReport>();
            var selectedShaders = new HashSet<(string, long)>();
            var pending = new Queue<(string, long)>();
            var visited = new HashSet<(string, long)>();
            var assetShaders = new List<(string, long)>();
            var cameraTargets = new List<OriginalGraphPointerOccurrence>();
            var holds = new List<string>();
            var entries = new List<OriginalContentAssetCatalog.Entry>(catalog.Entries.Count);
            bool retainsPrimary = false, heldFont = false;
            List<OriginalGraphPointerOccurrence> missingReports = null;
            var isolation = rendererHolds == null ? null : new CaptureRendererIsolation(graph, edges, captureHolds);
            foreach (var entry in catalog.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Status != OriginalContentAssetStatus.Resolved)
                { entries.Add(entry); continue; }

                bool retry = false;
            Traverse:
                visited.Clear(); assetShaders.Clear(); cameraTargets.Clear(); holds.Clear();
                missingReports?.Clear();
                (string member, long id)? blockedTypeOwner = null;
                pending.Enqueue((entry.MemberId, entry.PathId));
                while (pending.Count != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var id = pending.Dequeue();
                    if (!visited.Add(id)) continue;
                    if (scriptedObjects.Contains(id))
                    {
                        blockedTypeOwner = id;
                        break;
                    }
                    if (shaders.TryGetValue(id, out var shader) && shader.Report != null)
                    {
                        assetShaders.Add(id);
                        var report = shader.Report;
                        if (PreviewCameraCaptureArtifact.DeclaresCapture(report))
                        {
                            Qualify(shader, captureScope);
                        }
                    }
                    if (captureHolds.TryGetValue(id, out string reason)) holds.Add(reason);
                    foreach (var edge in edges[id])
                    {
                        if (retry && isolation.IsHeld(edge)) continue;
                        var target = (edge.TargetMemberId, edge.PathId);
                        pending.Enqueue(target);
                        if (entry.Kind == OriginalContentAssetKind.GameObject && edge.OwnerClassId == 21
                            && edge.LiteralTargetType == "Shader" && edge.Field.TrimStart('/') == "m_Shader"
                            && (!shaders.TryGetValue(target, out var record) || record.Report == null))
                        {
                            if (missingReports == null) missingReports = new List<OriginalGraphPointerOccurrence>();
                            missingReports.Add(edge);
                        }
                        if (entry.Kind == OriginalContentAssetKind.GameObject && IsPrefabCameraTarget(edge))
                            cameraTargets.Add(edge);
                    }
                }
                if (blockedTypeOwner is { } owner)
                {
                    pending.Clear();
                    entries.Add(new OriginalContentAssetCatalog.Entry(entry.Address, entry.Kind, OriginalContentAssetStatus.ProjectionHeld,
                        null, 0, $"Object {owner.member}/{owner.id} requires a serialized script type that the ContentFile projection cannot retain."));
                    continue;
                }
                if (holds.Count != 0 && !retry && isolation != null && entry.Kind == OriginalContentAssetKind.GameObject
                    && isolation.TrySelect(visited))
                {
                    retry = true;
                    goto Traverse;
                }
                if (holds.Count != 0)
                {
                    entries.Add(new OriginalContentAssetCatalog.Entry(entry.Address, entry.Kind, OriginalContentAssetStatus.CaptureHeld,
                        null, 0, string.Join("\n", holds.OrderBy(reason => reason, StringComparer.Ordinal))));
                    continue;
                }
                // Only deliberately excluded font owners are a recoverable projection hold.
                // Leave missing, unrelated or mixed reports to the strict closure check in CreateCore.
                if (missingReports?.Count > 0 && missingReports.All(edge => edge.TargetClassId == 48
                    && shaders.TryGetValue((edge.TargetMemberId, edge.PathId), out var record)
                    && record.Disposition == OriginalGraphShaderDisposition.FontExcluded
                    && IsExcludedFontTextMaterial(edge, visited, edges)))
                {
                    var font = missingReports[0];
                    entries.Add(new OriginalContentAssetCatalog.Entry(entry.Address, entry.Kind, OriginalContentAssetStatus.ProjectionHeld,
                        null, 0, $"TextMesh Material {font.SourceMemberId}/{font.OwnerPathId} requires deliberately excluded font Shader {font.TargetMemberId}/{font.PathId}."));
                    heldFont = true;
                    continue;
                }
                if (retry) isolation.Retain(entry.Address, rendererHolds);
                entries.Add(cameraTargets.Count == 0 ? entry : new OriginalContentAssetCatalog.Entry(entry.Address, entry.Kind,
                    entry.Status, entry.MemberId, entry.PathId, cameraTargets: cameraTargets.ToArray()));
                retainsPrimary |= entry.Kind == OriginalContentAssetKind.GameObject && entry.Address == source.ContainerAddress
                    && entry.MemberId == source.ConsumerMemberId && entry.PathId == source.PrefabPathId;
                foreach (var id in assetShaders)
                    if (selectedShaders.Add(id)) reports.Add(shaders[id].Report);
            }
            if (!retainsPrimary)
            {
                // A held primary returns before CreateCore authenticates the backing bytes.
                if (heldFont) RequireExactSource(source, graph);
                var primary = entries.FirstOrDefault(entry => entry.Kind == OriginalContentAssetKind.GameObject && entry.Address == source.ContainerAddress);
                throw new NotSupportedException("The source plan's primary prefab must qualify in the level catalog. " + primary?.Reason);
            }
            var retainedCaptures = qualified.Where(pair => selectedShaders.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            return CreateCore(source, graph, reports, null, limits, retainedCaptures, cameraAddress,
                playerCarrier, carrierPass, cancellationToken, Array.AsReadOnly(entries.ToArray()), captureScope, isolation: isolation);
        }

        private static bool IsExcludedFontTextMaterial(OriginalGraphPointerOccurrence materialShader,
            HashSet<(string, long)> reached, ILookup<(string, long), OriginalGraphPointerOccurrence> edges)
        {
            var material = (materialShader.SourceMemberId, materialShader.OwnerPathId);
            foreach (var text in reached)
            {
                var font = edges[text].SingleOrDefault(edge => edge.OwnerClassId == 102 && IsLocal(edge, "/m_Font", 128));
                if (font == null || !edges[Target(font)].Any(edge => edge.OwnerClassId == 128
                    && IsLocal(edge, "/m_DefaultMaterial", 21) && Target(edge) == material)) continue;
                var owner = edges[text].SingleOrDefault(edge => edge.OwnerClassId == 102 && IsLocal(edge, "/m_GameObject", 1));
                if (owner == null) continue;
                var components = edges[Target(owner)];
                if (!components.Any(edge => edge.TargetClassId == 102 && IsComponent(edge) && Target(edge) == text)) continue;
                foreach (var component in components)
                {
                    if (component.TargetClassId != 23 || !IsComponent(component) || !reached.Contains(Target(component))) continue;
                    var renderer = edges[Target(component)];
                    if (renderer.Any(edge => edge.OwnerClassId == 23 && IsLocal(edge, "/m_GameObject", 1) && Target(edge) == Target(owner))
                        && renderer.Any(edge => edge.OwnerClassId == 23 && edge.FileId == 0 && edge.TargetClassId == 21
                            && edge.Field.StartsWith("/m_Materials/Array/", StringComparison.Ordinal) && Target(edge) == material))
                        return true;
                }
            }
            return false;

            static (string, long) Target(OriginalGraphPointerOccurrence edge) => (edge.TargetMemberId, edge.PathId);
            static bool IsLocal(OriginalGraphPointerOccurrence edge, string field, int targetClass)
                => edge.FileId == 0 && edge.TargetClassId == targetClass && edge.Field == field;
            static bool IsComponent(OriginalGraphPointerOccurrence edge) => edge.OwnerClassId == 1 && edge.FileId == 0
                && edge.Field.StartsWith("/m_Component/Array/", StringComparison.Ordinal)
                && edge.Field.EndsWith("/component", StringComparison.Ordinal);
        }
    }
}
