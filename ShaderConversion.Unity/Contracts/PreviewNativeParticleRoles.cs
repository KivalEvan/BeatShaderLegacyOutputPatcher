using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>One exact serialized Renderer Material-slot role. Original source Material and Shader pointers are retained.</summary>
    public sealed class PreviewNativeParticleRoleRequest
    {
        /// <summary>Identifies body0 or trail1 through exact serialized renderer, Material and converted Shader report identities; changes no source or native object.</summary>
        public PreviewNativeParticleRoleRequest(string rendererFile, long rendererPathId, int slot, string materialFile,
            long materialPathId, ShaderConversionReport report)
            : this(rendererFile, rendererPathId, slot, materialFile, materialPathId, report, false) { }
        /// <summary>Creates a renderer-slot identity. Static nullable projection additionally requires the overload carrying complete array/null shape.</summary>
        public PreviewNativeParticleRoleRequest(string rendererFile, long rendererPathId, int slot, string materialFile,
            long materialPathId, ShaderConversionReport report, bool staticMaterialSlot)
        {
            if (string.IsNullOrEmpty(rendererFile) || string.IsNullOrEmpty(materialFile) || rendererPathId == 0
                || materialPathId == 0 || slot < 0 || !staticMaterialSlot && slot > 1 || report == null) throw new ArgumentException("Exact serialized renderer role identities are required.");
            RendererFile = rendererFile; RendererPathId = rendererPathId; Slot = slot;
            MaterialFile = materialFile; MaterialPathId = materialPathId; Report = report; StaticMaterialSlot = staticMaterialSlot;
        }
        /// <summary>Creates a nullable static role with the complete original array length and exact genuine-null indices.</summary>
        public PreviewNativeParticleRoleRequest(string rendererFile, long rendererPathId, int slot, string materialFile,
            long materialPathId, ShaderConversionReport report, int materialSlotCount, IEnumerable<int> nullSlots)
            : this(rendererFile, rendererPathId, slot, materialFile, materialPathId, report, true)
        {
            var indices = nullSlots?.ToArray();
            if (materialSlotCount < 1 || materialSlotCount > 2048 || slot >= materialSlotCount || indices == null || indices.Length == 0
                || indices.Distinct().Count() != indices.Length || indices.Any(index => index < 0 || index >= materialSlotCount) || indices.Contains(slot))
                throw new ArgumentException("Complete original nullable array shape is required.");
            MaterialSlotCount = materialSlotCount; NullSlots = Array.AsReadOnly(indices.OrderBy(index => index).ToArray());
        }
        /// <summary>Creates a separately certified nullable capture role for offline private-Shader preparation.</summary>
        /// <param name="rendererFile">Exact serialized member owning the original MeshRenderer.</param>
        /// <param name="rendererPathId">Original signed MeshRenderer PathID.</param>
        /// <param name="slot">Original non-null Material-array index.</param>
        /// <param name="materialFile">Exact serialized member owning the original Material.</param>
        /// <param name="materialPathId">Original signed Material PathID.</param>
        /// <param name="report">Exact immutable conversion report owning the original Shader.</param>
        /// <param name="materialSlotCount">Complete original Material-array length, including genuine nulls.</param>
        /// <param name="nullSlots">Exact genuine-null indices; copied and retained without interpreting native fallback.</param>
        /// <param name="captureFamily">Family returned by TryReadNativeNullableStaticCaptureFamily for this exact report and Material owner.</param>
        /// <remarks>The complete array/null shape and source identities have the same contract as the noncapture overload.
        /// No runtime admission is granted; retain the original report/family unchanged while preparing its audited capture derivative.</remarks>
        /// <exception cref="ArgumentException">The family does not own this exact nullable source role.</exception>
        public PreviewNativeParticleRoleRequest(string rendererFile, long rendererPathId, int slot, string materialFile,
            long materialPathId, ShaderConversionReport report, int materialSlotCount, IEnumerable<int> nullSlots,
            PreviewMaterialPassFamily captureFamily)
            : this(rendererFile, rendererPathId, slot, materialFile, materialPathId, report, materialSlotCount, nullSlots)
        {
            NullableCaptureGroups = captureFamily?.NullableStaticCaptureGroups;
            if (NullableCaptureGroups?.Owns(this) != true)
                throw new ArgumentException("The exact nullable capture family and stored Material owner are required.", nameof(captureFamily));
        }
        internal PreviewNullableStaticCaptureGroups NullableCaptureGroups { get; }
        /// <summary>Requests complete native static-array capture ownership, including arrays without nulls; preparation and runtime admission remain separate.</summary>
        public bool IsCompleteStaticCaptureArray { get; }
        /// <summary>Requests one role of a complete static array participating in the closed named-capture consumer domain.</summary>
        /// <param name="rendererFile">Exact serialized MeshRenderer member.</param>
        /// <param name="rendererPathId">Original MeshRenderer PathID.</param>
        /// <param name="slot">Original non-null Material-array index.</param>
        /// <param name="materialFile">Exact serialized Material member.</param>
        /// <param name="materialPathId">Original Material PathID.</param>
        /// <param name="report">Exact original Shader conversion report.</param>
        /// <param name="materialSlotCount">Complete original array length.</param>
        /// <param name="nullSlots">All genuine null indices, possibly empty; copied without changing native fallback behavior.</param>
        /// <param name="captureFamily">Exact certified capture family for a capture role; null for an ordinary role.</param>
        /// <returns>A preparation request. Every original role, program, Material and Shader pointer must be independently proved before registration.</returns>
        /// <exception cref="ArgumentException">Source identities, array topology or capture-family ownership disagree.</exception>
        public static PreviewNativeParticleRoleRequest ForCompleteStaticCaptureArray(string rendererFile, long rendererPathId,
            int slot, string materialFile, long materialPathId, ShaderConversionReport report, int materialSlotCount,
            IEnumerable<int> nullSlots, PreviewMaterialPassFamily captureFamily = null)
            => new PreviewNativeParticleRoleRequest(rendererFile, rendererPathId, slot, materialFile, materialPathId,
                report, materialSlotCount, nullSlots, captureFamily, true);

        private PreviewNativeParticleRoleRequest(string rendererFile, long rendererPathId, int slot, string materialFile,
            long materialPathId, ShaderConversionReport report, int materialSlotCount, IEnumerable<int> nullSlots,
            PreviewMaterialPassFamily captureFamily, bool completeCaptureArray)
            : this(rendererFile, rendererPathId, slot, materialFile, materialPathId, report, true)
        {
            var indices = nullSlots?.ToArray();
            if (!completeCaptureArray || materialSlotCount < 1 || materialSlotCount > 2048 || slot >= materialSlotCount
                || indices == null || indices.Distinct().Count() != indices.Length
                || indices.Any(index => index < 0 || index >= materialSlotCount) || indices.Contains(slot))
                throw new ArgumentException("Complete original static array topology is required.");
            IsCompleteStaticCaptureArray = true; MaterialSlotCount = materialSlotCount;
            NullSlots = Array.AsReadOnly(indices.OrderBy(index => index).ToArray());
            NullableCaptureGroups = captureFamily?.NullableStaticCaptureGroups;
            if (PreviewCameraCaptureArtifact.DeclaresCapture(report) != (NullableCaptureGroups != null)
                || NullableCaptureGroups != null && !NullableCaptureGroups.Owns(this))
                throw new ArgumentException("The complete static capture role lost its exact capture family and stored owner.", nameof(captureFamily));
        }
        /// <summary>Complete serialized static-array length, including null slots; zero for particle and other role profiles.</summary>
        public int MaterialSlotCount { get; }
        /// <summary>Exact genuine-null indices; no null draw/default behavior is interpreted.</summary>
        public IReadOnlyList<int> NullSlots { get; } = Array.Empty<int>();
        /// <summary>Exact serialized member containing the original Renderer.</summary>
        public string RendererFile { get; }
        /// <summary>Original signed Renderer PathID.</summary>
        public long RendererPathId { get; }
        /// <summary>Original Material-array index; body0/trail1 for the particle owner.</summary>
        public int Slot { get; }
        /// <summary>Exact serialized member containing the original Material.</summary>
        public string MaterialFile { get; }
        /// <summary>Original signed Material PathID.</summary>
        public long MaterialPathId { get; }
        /// <summary>Exact immutable source conversion report, independently associated with the native Shader before registration.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>True requires the separate static slot owner; it grants no particle or static runtime admission.</summary>
        public bool StaticMaterialSlot { get; }
    }

    /// <summary>Exact private Shader lineage and ordinary-pass tags for one source slot. Noncapture nullable slots may share the same certified source Shader projection.</summary>
    public sealed class PreviewNativeParticleRoleReceipt
    {
        internal PreviewNativeParticleRoleReceipt(PreviewNativeParticleRoleRequest request, long id, string name,
            string sourceHash, string derivedHash, string[] tags, string[] sourceModes, PreviewNativeRoleDepthDeclaration depthDeclaration = null)
        { Request = request; DerivedShaderPathId = id; NativeShaderName = name; SourceShaderSha256 = sourceHash;
            DerivedShaderSha256 = derivedHash; Tags = Array.AsReadOnly(tags); SourceLightModes = Array.AsReadOnly(sourceModes); DepthDeclaration = depthDeclaration; }
        internal readonly PreviewNativeRoleDepthDeclaration DepthDeclaration;
        /// <summary>Exact added hidden Texture2DArray property record, or null when this role has no qualified current-depth declaration.</summary>
        public string CameraDepthMaterialPropertySha256 => DepthDeclaration?.PropertySha256;
        /// <summary>Exact source renderer, slot, Material and report identity.</summary>
        public PreviewNativeParticleRoleRequest Request { get; }
        /// <summary>Added Shader PathID in the report's serialized member.</summary>
        public long DerivedShaderPathId { get; }
        /// <summary>Deterministic added native Shader name.</summary>
        public string NativeShaderName { get; }
        /// <summary>Complete audited capture-free source Shader object hash before adding private names and tags.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete added Shader object hash.</summary>
        public string DerivedShaderSha256 { get; }
        /// <summary>Private LightMode tags in unchanged primary ordinary-pass order.</summary>
        public IReadOnlyList<string> Tags { get; }
        /// <summary>Original LightModes in the same order; original Material enablement is preserved per tag.</summary>
        public IReadOnlyList<string> SourceLightModes { get; }
    }

    internal static class PreviewNativeParticleRoleArtifact
    {
        internal static PreviewNativeSchedulingArtifact Create(byte[] source, IEnumerable<PreviewNativeParticleRoleRequest> requests,
            PreviewCameraCaptureArtifact capture = null)
        {
            var selected = requests.ToArray();
            if (selected.Length > 2048 || selected.GroupBy(request => Tuple.Create(request.RendererFile, request.RendererPathId, request.Slot)).Any(group => group.Count() != 1))
                throw new InvalidDataException("Private particle roles require bounded unique serialized renderer slots.");
            var receipts = new List<PreviewNativeParticleRoleReceipt>();
            string archiveHash = PreviewCameraCaptureArtifact.Hash(source);
            var raw = PrepareMembers(source, selected, receipts, archiveHash, capture, out var expected);
            byte[] output = selected.Length == 0 ? (byte[])source.Clone()
                : OriginalPreviewArchiveWriter.Write(source, raw, 512 * 1024 * 1024, 256 * 1024 * 1024, 4096);
            VerifyOutput(output, raw, expected);
            return PreviewNativeSchedulingArtifact.Compose(output, archiveHash, Array.Empty<PreviewNativeSchedulingReceipt>(), receipts);
        }

        // End the source bundle/AST frame before the writer reopens its exact output.
        // Keep source decoding and output verification from retaining both expanded archives.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<OriginalContentArchive.Member> PrepareMembers(byte[] source, PreviewNativeParticleRoleRequest[] selected,
            List<PreviewNativeParticleRoleReceipt> receipts, string archiveHash, PreviewCameraCaptureArtifact capture,
            out Dictionary<string, Dictionary<long, string>> expected)
        {
            PreviewMaterialArtifactSnapshot nullableSnapshot = null;
            var nullableCameraPasses = new Dictionary<ShaderConversionReport, int[]>();
            var nullableFamilies = new Dictionary<ShaderConversionReport, PreviewMaterialPassFamily>();
            var nullableDerivatives = new Dictionary<ShaderConversionReport, PreviewNativeParticleRoleReceipt>();
            var manager = new AssetsManager();
            try
            {
                var raw = OriginalContentArchive.Read(source, 256 * 1024 * 1024, 4096, true);
                var bundle = manager.LoadBundleFile(new MemoryStream(source, false), "particle-role-source", true);
                ValidateNullableCaptureClosure(manager, bundle, raw, selected);
                expected = new Dictionary<string, Dictionary<long, string>>(StringComparer.Ordinal);
                foreach (var group in selected.GroupBy(request => request.Report.SerializedFile, StringComparer.Ordinal))
                {
                    int member = raw.FindIndex(entry => entry.Name == group.Key);
                    Require(member >= 0, "Particle role Shader member is absent.");
                    var assets = manager.LoadAssetsFileFromBundle(bundle, member, false);
                    // Hash the preservation ledger instead of retaining a second complete
                    // archive's object payloads. Reuse each source Shader tree for its owners
                    // and check existing names once, without decoding prior added Shaders.
                    var objects = assets.file.AssetInfos.ToDictionary(info => info.PathId,
                        info => PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)));
                    var names = new HashSet<string>(assets.file.GetAssetsOfType(AssetClassID.Shader)
                        .Select(info => Get(manager.GetBaseField(assets, info), "m_Name").AsString), StringComparer.Ordinal);
                    foreach (var sourceGroup in group.GroupBy(request => request.Report.ShaderPathId).OrderBy(value => value.Key))
                    {
                        var info = assets.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == sourceGroup.Key);
                        var tree = manager.GetBaseField(assets, info);
                        var original = tree.WriteToByteArray(assets.file.Header.Endianness);
                        Require(PreviewCameraCaptureArtifact.Hash(original) == objects[info.PathId], "Particle role Shader roundtrip changes source bytes.");
                        var parsed = Get(tree, "m_ParsedForm");
                        var passes = Items(Items(parsed, "m_SubShaders")[0], "m_Passes");
                        Require(passes.Count > 0 && passes.Count <= 64 && passes.All(pass => Number(pass, "m_Type") == 0),
                            "Particle role projection requires the already audited capture-free ordinary primary pass sequence.");
                        var depthDeclaration = sourceGroup.Any(request => !request.StaticMaterialSlot)
                            ? PreviewNativeRoleDepthDeclaration.Read(source, sourceGroup.First().Report, tree, assets, manager) : null;
                        foreach (var request in sourceGroup.OrderBy(value => value.RendererFile, StringComparer.Ordinal).ThenBy(value => value.RendererPathId).ThenBy(value => value.Slot))
                        {
                            depthDeclaration?.ValidateRole(request, assets, manager);
                            request.NullableCaptureGroups?.ValidateProjection(request, objects[info.PathId], capture);
                            if (request.StaticMaterialSlot && nullableDerivatives.TryGetValue(request.Report, out var sharedRole))
                            {
                                Require(request.MaterialSlotCount > 0 && (request.NullSlots.Count > 0 || request.IsCompleteStaticCaptureArray), "Static nullable roles require their complete serialized array closure.");
                                Require(request.NullableCaptureGroups != null
                                    ? request.NullableCaptureGroups.Owns(request)
                                    : nullableFamilies.TryGetValue(request.Report, out var reusedFamily) && reusedFamily.OwnsNullableNativeMaterialRole(request),
                                    "A reused nullable carrier has no exact stored native Material owner.");
                                receipts.Add(new PreviewNativeParticleRoleReceipt(request, sharedRole.DerivedShaderPathId, sharedRole.NativeShaderName,
                                    sharedRole.SourceShaderSha256, sharedRole.DerivedShaderSha256, sharedRole.Tags.ToArray(), sharedRole.SourceLightModes.ToArray()));
                                continue;
                            }
                            string key = PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(archiveHash + "\n" + request.RendererFile
                                + "\n" + request.RendererPathId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                + "\n" + request.Slot.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                            string name = "Hidden/ShaderConversionPreview/ParticleRole/" + key;
                            Require(names.Add(name), "Particle role projection cannot be applied twice.");
                            string[] tags = Enumerable.Range(0, passes.Count).Select(index => "SCParticleRole_" + key + "_" + index).ToArray();
                            if (request.StaticMaterialSlot)
                            {
                                Require(request.MaterialSlotCount > 0 && (request.NullSlots.Count > 0 || request.IsCompleteStaticCaptureArray), "Static nullable roles require their complete serialized array closure.");
                                Require(Items(parsed, "m_SubShaders").SelectMany(subshader => Items(subshader, "m_Passes"))
                                    .SelectMany(pass => Items(Get(Get(pass, "m_State"), "m_Tags"), "tags"))
                                    .All(pair => !Get(pair, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase) || !PreviewNativeStockTagHandoff.IsCameraTag(Get(pair, "second").AsString)),
                                    "A source or fallback pass already owns the reserved static camera tag; it cannot identify the private primary.");
                                if (!nullableCameraPasses.TryGetValue(request.Report, out int[] cameraPasses))
                                {
                                    if (request.NullableCaptureGroups != null)
                                        cameraPasses = new[] { request.NullableCaptureGroups.DerivativeCameraPass };
                                    else
                                    {
                                        if (nullableSnapshot == null) nullableSnapshot = PreviewMaterialArtifactSnapshot.Create(source);
                                        Require(nullableSnapshot.TryReadNativeNullableStaticMaterialGroupsFamily(request.Report, out var family)
                                            && family.CameraPassIndices.Count >= 1 && family.CameraPassIndices.Count <= PreviewNativeStockTagHandoff.MaximumCameraPasses
                                            && family.OwnsNullableNativeMaterialRole(request)
                                            && !PreviewCameraCaptureArtifact.DeclaresCapture(request.Report),
                                            "Nullable static projection requires a complete certified noncapture native Material-group family.");
                                        cameraPasses = family.CameraPassIndices.ToArray(); nullableFamilies.Add(request.Report, family);
                                    }
                                    nullableCameraPasses.Add(request.Report, cameraPasses);
                                }
                                for (int ordinal = 0; ordinal < cameraPasses.Length; ordinal++)
                                    tags[cameraPasses[ordinal]] = PreviewNativeStockTagHandoff.CameraPassTag(ordinal);
                            }
                            var modes = new List<string>();
                            var undo = new List<Action>();
                            if (depthDeclaration != null)
                            {
                                var properties = Get(Get(parsed, "m_PropInfo"), "m_Props");
                                var array = properties.TemplateField.IsArray ? properties : Get(properties, "Array");
                                var originalProperties = array.Children;
                                var property = PreviewNativeSchedulingArtifact.CreateCurrentArrayDepthProperty(array, depthDeclaration.Contract);
                                Require(PreviewCameraCaptureArtifact.Hash(property.WriteToByteArray(false)) == depthDeclaration.PropertySha256,
                                    "Current-depth role declaration differs from its complete source proof.");
                                array.Children = originalProperties.Concat(new[] { property }).ToList();
                                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                                undo.Add(() => { array.Children = originalProperties; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(originalProperties.Count)); });
                            }
                            for (int index = 0; index < passes.Count; index++)
                            {
                                var container = Get(Get(passes[index], "m_State"), "m_Tags");
                                var field = Get(container, "tags"); var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                                var old = array.Children.ToList();
                                var mode = old.Where(pair => Get(pair, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                                Require(mode.Length <= 1, "Particle role source pass has ambiguous LightMode tags.");
                                modes.Add(mode.Length == 0 ? "" : Get(mode[0], "second").AsString);
                                var replacement = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
                                Get(replacement, "first").AsString = "LightMode"; Get(replacement, "second").AsString = tags[index];
                                array.Children = old.Where(pair => !mode.Contains(pair)).Concat(new[] { replacement }).ToList();
                                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
                                undo.Add(() => { array.Children = old; array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(old.Count)); });
                            }
                            string objectName = Get(tree, "m_Name").AsString, parsedName = Get(parsed, "m_Name").AsString;
                            Get(tree, "m_Name").AsString = Get(parsed, "m_Name").AsString = name;
                            byte[] changed = tree.WriteToByteArray(assets.file.Header.Endianness);
                            foreach (var reverse in undo) reverse();
                            Get(tree, "m_Name").AsString = objectName; Get(parsed, "m_Name").AsString = parsedName;
                            Require(tree.WriteToByteArray(assets.file.Header.Endianness).SequenceEqual(original),
                                "Particle role derivative failed to restore original names, primary pass LightModes or property declarations.");
                            long id = long.MinValue; while (objects.ContainsKey(id)) id++;
                            var added = new AssetFileInfo { PathId = id, TypeIdOrIndex = info.TypeIdOrIndex, OldTypeId = info.OldTypeId,
                                ScriptTypeIndex = info.ScriptTypeIndex, Stripped = info.Stripped };
                            added.SetNewData(changed); assets.file.AssetInfos.Add(added); objects.Add(id, PreviewCameraCaptureArtifact.Hash(changed));
                            var receipt = new PreviewNativeParticleRoleReceipt(request, id, name, PreviewCameraCaptureArtifact.Hash(original),
                                PreviewCameraCaptureArtifact.Hash(changed), tags, modes.ToArray(), depthDeclaration);
                            receipts.Add(receipt);
                            if (request.StaticMaterialSlot) nullableDerivatives.Add(request.Report, receipt);
                        }
                    }
                    expected.Add(group.Key, objects);
                    using (var stream = new OriginalPreviewBoundedStream(256 * 1024 * 1024))
                    { using (var writer = new AssetsFileWriter(stream)) assets.file.Write(writer); raw[member].Bytes = stream.ToArray(); }
                }
                return raw;
            }
            finally { manager.UnloadAll(); }
        }

        private static void ValidateNullableCaptureClosure(AssetsManager manager, BundleFileInstance bundle,
            List<OriginalContentArchive.Member> raw, PreviewNativeParticleRoleRequest[] selected)
        {
            bool completeCaptureDomain = selected.Any(request => request.IsCompleteStaticCaptureArray && request.NullableCaptureGroups != null);
            foreach (var owner in selected.GroupBy(request => Tuple.Create(request.RendererFile, request.RendererPathId))
                .Where(group => group.Any(request => request.NullableCaptureGroups != null || request.IsCompleteStaticCaptureArray)))
            {
                var roles = owner.ToArray(); var first = roles[0];
                int index = raw.FindIndex(member => member.Name == first.RendererFile);
                Require(index >= 0 && (raw[index].Flags & 4) != 0, "Nullable capture Renderer is outside its exact serialized archive.");
                var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                var info = assets.file.GetAssetsOfType(AssetClassID.MeshRenderer).SingleOrDefault(value => value.PathId == first.RendererPathId);
                Require(info != null, "Nullable capture owner is not the exact source MeshRenderer.");
                var slots = Items(manager.GetBaseField(assets, info), "m_Materials");
                var nulls = Enumerable.Range(0, slots.Count).Where(slot => Get(slots[slot], "m_PathID").AsLong == 0).ToArray();
                bool completeArray = first.IsCompleteStaticCaptureArray;
                Require((nulls.Length != 0 || completeArray)
                    && (roles.Any(request => request.NullableCaptureGroups != null) || completeArray && completeCaptureDomain)
                    && roles.Length == slots.Count - nulls.Length
                    && roles.All(request => request.StaticMaterialSlot && request.MaterialSlotCount == slots.Count
                        && request.NullSlots.SequenceEqual(nulls) && request.IsCompleteStaticCaptureArray == completeArray)
                    && nulls.All(slot => Number(slots[slot], "m_FileID") == 0),
                    "Nullable capture preparation requires every original non-null role and exact literal-null topology.");
                foreach (var request in roles)
                {
                    Require(request.Slot < slots.Count && !nulls.Contains(request.Slot)
                        && Get(slots[request.Slot], "m_PathID").AsLong == request.MaterialPathId,
                        "Nullable capture role differs from its exact serialized Material slot.");
                    // A cross-member native list needs the existing graph's exact external
                    // ordinal receipt. This archive-only preparation API grants no alias.
                    if (Number(slots[request.Slot], "m_FileID") != 0 || request.MaterialFile != request.RendererFile)
                        throw new NotSupportedException("Nullable capture preparation requires an exact local Material-array owner; external ordinal ownership is not supplied by this archive-only projection.");
                    var materialInfo = assets.file.GetAssetsOfType(AssetClassID.Material).SingleOrDefault(value => value.PathId == request.MaterialPathId);
                    Require(materialInfo != null, "Nullable capture role does not identify a source Material.");
                    var shader = Get(manager.GetBaseField(assets, materialInfo), "m_Shader");
                    Require(Number(shader, "m_FileID") == 0 && request.Report.SerializedFile == request.MaterialFile
                        && Get(shader, "m_PathID").AsLong == request.Report.ShaderPathId,
                        "Nullable capture role lost its exact local original Shader pointer.");
                    Require(PreviewCameraCaptureArtifact.DeclaresCapture(request.Report) == (request.NullableCaptureGroups != null),
                        "Every nullable capture slot needs its independent complete capture-family proof.");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VerifyOutput(byte[] output, List<OriginalContentArchive.Member> raw,
            Dictionary<string, Dictionary<long, string>> expected)
        {
            var manager = new AssetsManager();
            try
            {
                var reopened = manager.LoadBundleFile(new MemoryStream(output, false), "particle-role-output", true);
                foreach (var pair in expected)
                {
                    var assets = manager.LoadAssetsFileFromBundle(reopened, raw.FindIndex(value => value.Name == pair.Key), false);
                    Require(assets.file.AssetInfos.Count == pair.Value.Count && assets.file.AssetInfos.All(info => pair.Value.TryGetValue(info.PathId, out var hash)
                        && PreviewCameraCaptureArtifact.Hash(PreviewNativeSchedulingArtifact.ReadObject(assets.file, info)) == hash), "Particle role output lost an exact original or added object.");
                }
            }
            finally { manager.UnloadAll(); }
        }
        private static AssetTypeValueField Get(AssetTypeValueField field, string name) => PreviewMonoShaderContract.Get(field, name);
        private static List<AssetTypeValueField> Items(AssetTypeValueField field, string name) => PreviewMonoShaderContract.Items(field, name);
        private static int Number(AssetTypeValueField field, string name) => PreviewMonoShaderContract.Number(field, name);
        private static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewNativeParticleRoleReceipt ParticleRole;
        internal Shader ParticleRoleShader;
        internal Renderer ParticleRoleRenderer;
        internal PreviewMonoShaderContract WithParticleRole(PreviewNativeParticleRoleReceipt receipt, Shader shader, Renderer renderer,
            Material source = null, byte[] originalConvertedArtifact = null, Func<long, UnityEngine.Object> getStoredOwner = null,
            PreviewMaterialColorCopy colorCopy = null)
        {
            if (receipt == null || !shader || !renderer || shader.name != receipt.NativeShaderName
                || Report.SerializedFile != receipt.Request.Report.SerializedFile || Report.ShaderPathId != receipt.Request.Report.ShaderPathId
                || PassIndex < 0 || PassIndex >= receipt.Tags.Count || LightMode != receipt.SourceLightModes[PassIndex]
                || PrimaryPassCount != receipt.Tags.Count || receipt.SourceLightModes.Count != receipt.Tags.Count
                || NativePassLayouts == null || NativePassLayouts.Length == 0 || NativePassLayouts[0].Length != receipt.Tags.Count
                || NativeScheduling != null || NativeVariantSelection != null || NativeDepthProperty != null
                || !(receipt.Request.StaticMaterialSlot ? NativeRendererPropertyBlocks && PreviewNativeStockTagHandoff.IsCameraTag(receipt.Tags[PassIndex])
                    && (Capture == null && receipt.Request.NullableCaptureGroups == null
                        && (IsNativeAuthoredMaterialGroups(this) || HasNullableNativeMaterialGroups(this)
                            && NullableNativeMaterialGroups.Owns(receipt.Request) && NullableNativeMaterialGroups.ShaderSha256 == receipt.SourceShaderSha256
                            || HasNullableOriginalSpsMaterialGroups(this) && NullableOriginalSpsMaterialGroups.Owns(receipt.Request)
                                && NullableOriginalSpsMaterialGroups.ShaderSha256 == receipt.SourceShaderSha256)
                        || HasNullableStaticCaptureGroups(this) && NullableStaticCaptureGroups.MatchesRoleProof(receipt.Request))
                    : PreviewNativeParticleProfiles.CameraPass(this))) throw new InvalidDataException("Particle role differs from its exact selected native source pass.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone(); copy.ParticleRole = receipt; copy.ParticleRoleShader = shader; copy.ParticleRoleRenderer = renderer;
            // Every primary pass now has a source-owner-specific tag, so its complete native
            // sequence identifies the private primary independently of source identity tags.
            copy.SubshaderIdentity = null; copy.SubshaderIdentityShader = null;
            return receipt.DepthDeclaration != null
                ? copy.WithNativeRoleDepthDeclaration(source, originalConvertedArtifact, getStoredOwner, colorCopy) : copy;
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Associates an existing source Shader-default contract with one exact native role; no input policy or provider is added.</summary>
        public static PreviewMaterialPassSet ForNativeParticleRole(Material source, PreviewMonoShaderContract contract,
            PreviewNativeParticleRoleReceipt receipt, Shader shader, Renderer renderer)
        {
            if (!source || contract == null) throw new ArgumentNullException();
            return new PreviewMaterialPassSet(source, new[] { contract.WithParticleRole(receipt, shader, renderer) });
        }
        /// <summary>Associates one exact native renderer slot with its private pass tags. Keep the loaded Shader and original owners alive through release.</summary>
        public PreviewMaterialPassSet WithNativeParticleRole(PreviewNativeParticleRoleReceipt receipt, Shader shader, Renderer renderer)
            => new PreviewMaterialPassSet(Source, Contracts.Select(contract => contract.WithParticleRole(receipt, shader, renderer)).ToArray());
    }

    public sealed partial class PreviewMonoShaderRuntime
    {
        /// <summary>Registers exact native particle body/trail roles with independent private camera-pass bindings.</summary>
        /// <remarks>Call on the creating main thread outside rendering. Borrowed owners, native Shaders and source getters must outlive deferred registration release. Duplicate private tag owners are rejected. Native geometry and target rendering require runtime qualification.</remarks>
        public PreviewMonoShaderRegistration RegisterWithNativeParticleRoles(GameObject root,
            PreviewIgnoredTextRendererRegistration ignoredTextOwners, IReadOnlyDictionary<Shader, PreviewMonoShaderContract> shaderContracts,
            IReadOnlyDictionary<ParticleSystemRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> particleRoles,
            IReadOnlyDictionary<Material, PreviewMaterialPassSet> materialPasses,
            IReadOnlyDictionary<Shader, ShaderConversionReport> nativeCompanionShaderReports,
            IReadOnlyDictionary<MeshRenderer, IReadOnlyDictionary<int, PreviewMaterialPassSet>> staticMaterialSlots = null,
            PreviewNativeSchedulingHandoff scheduling = null, PreviewNativeLegacyTrailHandoff nativeLegacyTrails = null,
            PreviewDormantSourceNullShaderHandoff dormantSourceNullHandoff = null,
            IReadOnlyDictionary<Shader, PreviewNativeStaticCompanionProfile> verifiedCompanions = null,
            PreviewNonParticipatingShaderInputs nonParticipatingInputs = null, bool enableDiagnosticNativeSkinnedPerDraw = false,
            bool enableGeneratedTrailLighting = false, bool inheritOriginalNativeVertexInputs = false)
        {
            if (particleRoles == null || particleRoles.Count == 0) throw new ArgumentException("At least one exact particle role owner is required.");
            return RegisterNativeParticleScheduling(root, shaderContracts, scheduling, materialPasses, nativeCompanionShaderReports,
                nativeLegacyTrails, dormantSourceNullHandoff, verifiedCompanions, enableDiagnosticNativeSkinnedPerDraw,
                enableGeneratedTrailLighting, false, inheritOriginalNativeVertexInputs, nonParticipatingInputs, ignoredTextOwners, staticMaterialSlots, particleRoles);
        }

        private void ValidateNativeParticleRoleClosure(PreviewMonoShaderRegistration pending, Renderer[] candidates)
        {
            var owners = pending == null ? registrations : registrations.Concat(new[] { pending });
            var draws = owners.SelectMany(registration => registration.Draws).Where(draw => draw.NativeParticleRole && !draw.NativeNullableStatic).ToArray();
            if (draws.GroupBy(draw => draw.Bindings.Contract.NativeLightMode, StringComparer.Ordinal).Any(group => group.Count() != 1))
                throw new NotSupportedException("A private particle role/pass tag has more than one live owner; load a distinct projection before registering another clone of that source owner.");
            var shaders = new HashSet<Shader>(draws.Select(draw => draw.Bindings.Contract.ParticleRoleShader));
            foreach (var candidate in candidates)
            {
                if (!candidate) continue;
                var slots = candidate.sharedMaterials;
                for (int slot = 0; slot < slots.Length; slot++)
                    if (slots[slot] && shaders.Contains(slots[slot].shader)
                        && !draws.Any(draw => draw.Renderer == candidate && draw.Slot == slot && draw.State.NativeCopies[slot] == slots[slot]))
                        throw new NotSupportedException("A private particle role Shader acquired an uncontrolled renderer/slot consumer, including inactive source users.");
            }
        }
    }

    public sealed partial class PreviewMonoShaderRegistration
    {
        internal sealed class ParticleRoleOwner
        {
            private readonly RendererState state;
            private readonly PreviewMonoShaderRegistration registration;
            private readonly ParticleSystemTrailMode trailMode;
            private readonly ParticleSystemSimulationSpace simulation;
            private readonly ParticleSystemScalingMode scaling;
            private readonly Shader[] shaders;
            private readonly int[] queues;
            private readonly bool[] materialInstancing;
            private readonly ParticleSystemSortMode? retainedNativeSort;
            private readonly Transform[] ancestors;
            private readonly Transform rootParent;
            private readonly Mesh[] meshes;
            private readonly string[] meshLayouts;
            private readonly Dictionary<Tuple<Material, string>, bool> passStates = new Dictionary<Tuple<Material, string>, bool>();
            private bool suppressed;
            private string failure;
            internal ParticleRoleOwner(PreviewMonoShaderRegistration registration, RendererState state, ParticleSystemSortMode? retainedNativeSort)
            {
                this.registration = registration; this.state = state; this.retainedNativeSort = retainedNativeSort;
                trailMode = state.ParticleSystem.trails.mode; simulation = state.ParticleSystem.main.simulationSpace; scaling = state.ParticleSystem.main.scalingMode;
                shaders = state.Originals.Select(material => material.shader).ToArray();
                queues = state.Originals.Select(material => material.renderQueue).ToArray();
                materialInstancing = state.Originals.Select(material => material.enableInstancing).ToArray();
                ancestors = ParticleAncestry(state.Renderer.transform, registration.registeredRoot.transform);
                rootParent = registration.registeredRoot.transform.parent;
                meshes = ParticleRoleMeshes(state.ParticleRenderer);
                meshLayouts = meshes.Select(ParticleRoleMeshLayout).ToArray();
                for (int slot = 0; slot < state.Originals.Length; slot++)
                    foreach (var mode in registration.draws.Where(draw => draw.State == state && draw.Slot == slot)
                        .SelectMany(draw => draw.Bindings.Contract.ParticleRole.SourceLightModes).Distinct(StringComparer.Ordinal))
                        passStates[Tuple.Create(state.Originals[slot], mode)] = state.Originals[slot].GetShaderPassEnabled(mode);
            }
            internal void Validate(bool applied)
            {
                try
                {
                    if (failure != null) throw new NotSupportedException(failure);
                    var renderer = state.ParticleRenderer; var particle = state.ParticleSystem;
                    ValidateParticleRoleGeometry(renderer, particle, retainedNativeSort);
                    if (!registration.registeredRoot || registration.registeredRoot.transform.parent != rootParent || renderer.GetComponent<ParticleSystem>() != particle
                        || renderer.renderMode != state.OriginalParticleRenderMode || renderer.alignment != state.OriginalParticleAlignment
                        || !particle.trails.enabled || particle.trails.mode != trailMode || particle.main.simulationSpace != simulation
                        || particle.main.scalingMode != scaling || particle.trails.generateLightingData != state.OriginalTrailGenerateLightingData
                        || renderer.enableGPUInstancing != state.OriginalGpuInstancing || renderer.forceRenderingOff != state.OriginalForceOff
                        || renderer.renderingLayerMask != (applied ? state.OriginalRenderingLayerMask | PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask : state.OriginalRenderingLayerMask)
                        || !renderer.sharedMaterials.SequenceEqual(applied ? state.NativeCopies : state.Originals)
                        || renderer.sharedMaterial != (applied ? state.NativeCopies[0] : state.Originals[0])
                        || renderer.trailMaterial != (applied ? state.NativeCopies[1] : state.Originals[1]))
                        throw new NotSupportedException("Native particle roles changed source geometry/module/GPU/material/layer ownership; unregister and re-register.");
                    for (int index = 0; index < ancestors.Length; index++)
                        if (!ancestors[index] || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : registration.registeredRoot.transform.parent))
                            throw new NotSupportedException("Native particle role source ancestry changed; unregister and re-register.");
                    for (int slot = 0; slot < 2; slot++)
                        if (!state.Originals[slot] || state.Originals[slot].shader != shaders[slot]
                            || state.Originals[slot].enableInstancing != materialInstancing[slot]
                            || materialInstancing[slot] && registration.draws.Where(draw => draw.State == state && draw.Slot == slot)
                                .Any(draw => !(draw.Bindings.Contract.HasNativeMixedParticleInstancingCapability || draw.Bindings.Contract.HasNativeParticleRolePairInstancingCapability))
                            || state.Originals[slot].renderQueue != queues[slot])
                            throw new NotSupportedException("Native particle role source Material/Shader/instancing state changed.");
                    if (passStates.Any(pair => !pair.Key.Item1 || pair.Key.Item1.GetShaderPassEnabled(pair.Key.Item2) != pair.Value))
                        throw new NotSupportedException("Native particle role source pass enablement changed; re-register before native culling.");
                    var currentMeshes = ParticleRoleMeshes(renderer);
                    if (!currentMeshes.SequenceEqual(meshes) || !currentMeshes.Select(ParticleRoleMeshLayout).SequenceEqual(meshLayouts))
                        throw new NotSupportedException("Native particle role original mesh identities or layouts changed; unregister and re-register.");
                    var body = new List<ParticleSystemVertexStream>(); var trail = new List<ParticleSystemVertexStream>();
                    renderer.GetActiveVertexStreams(body); renderer.GetActiveTrailVertexStreams(trail);
                    if (!body.SequenceEqual(state.OriginalParticleStreams) || !trail.SequenceEqual(state.OriginalTrailStreams))
                        throw new NotSupportedException("Native particle role body or trail streams changed; no replacement streams are supplied.");
                    state.PropertyBlocks.Validate(renderer);
                    foreach (var draw in registration.draws.Where(draw => draw.State == state))
                    {
                        var contract = draw.Bindings.Contract;
                        if (contract.ParticleRoleRenderer != renderer || contract.NativeVertexInputInheritance?.Matches(contract) != true)
                            throw new NotSupportedException("Native particle role lost its exact owner/source input ABI certificate.");
                        if (!draw.Material || draw.Material.shader != contract.ParticleRoleShader || draw.Material.enableInstancing
                            || draw.Material.renderQueue != queues[draw.Slot]
                            || Enumerable.Range(0, contract.ParticleRole.Tags.Count).Any(pass => draw.Material.GetShaderPassEnabled(contract.ParticleRole.Tags[pass])
                                != passStates[Tuple.Create(draw.Source, contract.ParticleRole.SourceLightModes[pass])]))
                            throw new NotSupportedException("Native particle role private carrier/pass binding or source queue changed before native submission.");
                        contract.MaterialPassSelection?.Validate(draw.Source);
                        // Revalidate the actual private active primary before Cull, while
                        // a lost fallback/keyword/Shader witness can still suppress stock draws.
                        draw.Bindings.ValidateVariantInputs();
                    }
                }
                catch (NotSupportedException error)
                {
                    failure = error.Message;
                    if (applied && state.Renderer && !state.Renderer.forceRenderingOff) { state.Renderer.forceRenderingOff = true; suppressed = true; }
                    throw;
                }
            }
            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["BodyMode"] = state.OriginalParticleRenderMode.ToString(), ["Alignment"] = state.OriginalParticleAlignment.ToString(),
                ["TrailMode"] = trailMode.ToString(), ["SimulationSpace"] = simulation.ToString(), ["ScalingMode"] = scaling.ToString(),
                ["OriginalMeshIds"] = meshes.Select(mesh => mesh ? mesh.GetInstanceID() : 0).ToArray(), ["OriginalMeshLayouts"] = meshLayouts,
                ["OriginalBodyStreams"] = state.OriginalParticleStreams.Select(stream => stream.ToString()).ToArray(),
                ["OriginalTrailStreams"] = state.OriginalTrailStreams.Select(stream => stream.ToString()).ToArray(),
                ["OriginalGpuCapability"] = state.OriginalGpuInstancing, ["OriginalMaterialInstancing"] = materialInstancing.Any(value => value),
                ["OriginalMaterialInstancingBySlot"] = materialInstancing.ToArray(),
                ["RetainedNativeParticleSortMode"] = retainedNativeSort?.ToString(),
                ["NativeValuesAndGeometryQualified"] = false, ["Failure"] = failure
            };
            internal void Retire() { if (suppressed && state.Renderer && state.Renderer.forceRenderingOff) state.Renderer.forceRenderingOff = state.OriginalForceOff; }
        }

        private static Mesh[] ParticleRoleMeshes(ParticleSystemRenderer renderer)
        {
            if (renderer.renderMode != ParticleSystemRenderMode.Mesh) return Array.Empty<Mesh>();
            var meshes = new Mesh[renderer.meshCount];
            if (renderer.GetMeshes(meshes) != meshes.Length || meshes.Length == 0 || meshes.Any(mesh => !mesh))
                throw new NotSupportedException("Native particle roles lost the complete original particle mesh array.");
            return meshes;
        }
        private static string ParticleRoleMeshLayout(Mesh mesh)
            => mesh.GetInstanceID() + ":" + mesh.vertexCount + ":" + mesh.lodCount + ":"
                + string.Join(";", mesh.GetVertexAttributes().Select(attribute => attribute.attribute + ":" + attribute.format + ":" + attribute.dimension + ":" + attribute.stream))
                + ":" + string.Join(";", Enumerable.Range(0, mesh.subMeshCount).Select(index => mesh.GetTopology(index) + ":" + mesh.GetIndexCount(index) + ":" + mesh.GetBaseVertex(index)));

        private static void ValidateParticleRoleSort(ParticleSystemSortMode current, ParticleSystemSortMode? retainedNativeSort)
        {
            if (!Enum.IsDefined(typeof(ParticleSystemSortMode), current)
                || (retainedNativeSort.HasValue ? current != retainedNativeSort.Value : current != ParticleSystemSortMode.None))
                throw new NotSupportedException("Native particle role sorting changed or lacks its complete mixed-group role certificate.");
        }

        private static void ValidateParticleRoleGeometry(ParticleSystemRenderer renderer, ParticleSystem particle, ParticleSystemSortMode? retainedNativeSort = null)
        {
            if (renderer) ValidateParticleRoleSort(renderer.sortMode, retainedNativeSort);
            // RendererList leaves expansion, all source meshes/submeshes and Ribbon or
            // PerParticle trail generation with the engine. No numeric vertex producer is supplied.
            if (!renderer || !particle || !particle.trails.enabled
                || renderer.renderMode != ParticleSystemRenderMode.Billboard && renderer.renderMode != ParticleSystemRenderMode.Mesh
                || !Enum.IsDefined(typeof(ParticleSystemRenderSpace), renderer.alignment)
                || !Enum.IsDefined(typeof(ParticleSystemTrailMode), particle.trails.mode)
                || renderer.isPartOfStaticBatch || renderer.gameObject.isStatic
                || renderer.GetComponentInParent<LODGroup>() || renderer.GetComponentInParent<SortingGroup>()
                || renderer.sortingLayerID != 0 || renderer.sortingOrder != 0 || renderer.rendererPriority != 0
                || renderer.lightmapIndex >= 0 || renderer.realtimeLightmapIndex >= 0 || renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off
                || renderer.receiveShadows || renderer.lightProbeUsage != UnityEngine.Rendering.LightProbeUsage.Off
                || renderer.reflectionProbeUsage != UnityEngine.Rendering.ReflectionProbeUsage.Off)
                throw new NotSupportedException("Native particle roles require original Billboard/Mesh body and enabled native trails without batching/LOD/custom sorting/lightmaps/shadows/probe demands."
                    + ParticleCameraProfileSettings(renderer, particle, renderer && renderer.renderMode == ParticleSystemRenderMode.Mesh ? renderer.mesh : null));
            ParticleRoleMeshes(renderer);
        }

        private void PrepareParticleRoles(ParticleSystemRenderer renderer, Material[] originals, IReadOnlyDictionary<int, PreviewMaterialPassSet> roles)
        {
            var particle = renderer.GetComponent<ParticleSystem>();
            if (!particle || !particle.trails.enabled
                || originals.Length != 2 || roles.Count != 2 || !roles.ContainsKey(0) || !roles.ContainsKey(1)
                || originals.Any(material => !material || !material.shader))
                throw new NotSupportedException("Native particle role delivery requires both complete original Billboard/Mesh body/trail slots and non-instanced Material cohorts.");
            var slots = new[] { roles[0].Contracts, roles[1].Contracts };
            Material[] privateMaterials = null;
            if (originals.Any(material => material.enableInstancing)
                || slots.Any(contracts => contracts.Any(contract => contract.NativeMaterialGlobals == PreviewMonoShaderContract.NativeMaterialGroup.OriginalSpsGlobals)))
            {
                privateMaterials = (Material[])originals.Clone();
                slots = PreviewNativeParticleRolePairCapability.Bind(renderer, particle, originals, privateMaterials, slots);
                if (originals.Where((material, slot) => material.enableInstancing
                    && slots[slot].Any(contract => !(contract.HasNativeMixedParticleInstancingCapability || contract.HasNativeParticleRolePairInstancingCapability))).Any())
                    throw new NotSupportedException("Native particle role delivery requires both complete original Billboard/Mesh body/trail slots and non-instanced Material cohorts.");
            }
            // Sorting stays inside each original engine-generated role. Only a complete
            // mixed-group pair may retain another defined mode; role segmentation/order is unchanged.
            bool completeMixedRoles = slots.Any(contracts => contracts.Any(contract => contract.HasNativeMixedCameraParticleMaterialGroups))
                && slots.Select((contracts, slot) => contracts.Length != 0 && contracts.All(contract =>
                    contract.ParticleRoleRenderer == renderer && contract.ParticleRole?.Request.Slot == slot
                    && PreviewNativeParticleProfiles.CameraPass(contract) && contract.NativeVertexInputInheritance?.Matches(contract) == true)).All(value => value);
            ParticleSystemSortMode? retainedNativeSort = completeMixedRoles ? renderer.sortMode : (ParticleSystemSortMode?)null;
            ValidateParticleRoleGeometry(renderer, particle, retainedNativeSort);
            var body = new List<ParticleSystemVertexStream>(); var trail = new List<ParticleSystemVertexStream>();
            renderer.GetActiveVertexStreams(body); renderer.GetActiveTrailVertexStreams(trail);
            var state = new RendererState { Renderer = renderer, ParticleRenderer = renderer, ParticleSystem = particle, Originals = originals,
                NativeCopies = privateMaterials ?? (Material[])originals.Clone(), Routed = new[] { 0, 1 }, OriginalForceOff = renderer.forceRenderingOff,
                OriginalRenderingLayerMask = renderer.renderingLayerMask, OriginalGpuInstancing = renderer.enableGPUInstancing,
                OriginalTrailsEnabled = true, OriginalParticleRenderMode = renderer.renderMode, OriginalParticleAlignment = renderer.alignment,
                OriginalParticleStreams = body.ToArray(), OriginalTrailStreams = trail.ToArray(), OriginalTrailGenerateLightingData = particle.trails.generateLightingData,
                PropertyBlocks = new PreviewParticlePropertyBlockGuard(slots) };
            if ((state.OriginalRenderingLayerMask & PreviewMonoShaderRuntime.NativeParticleRenderingLayerMask) != 0)
                throw new NotSupportedException("Clear the reserved native particle layer from the caller-owned clone before role registration.");
            states.Add(state);
            for (int slot = 0; slot < 2; slot++)
            {
                if (roles[slot].Source != originals[slot] || slots[slot].Length == 0) throw new ArgumentException("Native particle role differs from its original Material slot.");
                foreach (var contract in slots[slot])
                {
                    if (contract.ParticleRoleRenderer != renderer || contract.ParticleRole?.Request.Slot != slot
                        || contract.ParticleRole.Request.StaticMaterialSlot || !PreviewNativeParticleProfiles.CameraPass(contract)
                        || contract.NativeVertexInputInheritance?.Matches(contract) != true)
                        throw new NotSupportedException("Native particle role requires its exact tagged camera pass and unchanged original vertex input ABI.");
                    if (!owner.CanSupport(contract, out var reason)) throw new NotSupportedException(reason);
                    var binding = new PreviewMonoBindings(originals[slot], contract, true, value => bindings.Add(value), nativeParticleCameraPassDraw: true,
                        nativeMixedGroupRenderer: contract.HasNativeMixedCameraParticleMaterialGroups ? renderer : null,
                        nativeMixedGroupSlot: contract.HasNativeMixedCameraParticleMaterialGroups ? slot : -1);
                    if (contract == slots[slot][0]) state.NativeCopies[slot] = binding.Copy;
                    draws.Add(new Draw { State = state, Slot = slot, Bindings = binding });
                }
            }
            state.ParticleRoles = new ParticleRoleOwner(this, state, retainedNativeSort);
            state.ParticleRoles.Validate(false);
        }
    }
}
