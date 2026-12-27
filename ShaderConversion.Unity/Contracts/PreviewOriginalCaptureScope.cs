using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    // Only a closed graph can prove that a named producer has no consumer.
    internal sealed class PreviewOriginalCaptureScope
    {
        private readonly IReadOnlyDictionary<ShaderConversionReport, string> archives;
        private readonly IReadOnlyDictionary<ShaderConversionReport, PreviewCameraCaptureOmission> omissions;
        private readonly IReadOnlyDictionary<ShaderConversionReport, string> holds;
        private PreviewOriginalCaptureScope(IReadOnlyDictionary<ShaderConversionReport, string> archives,
            IReadOnlyDictionary<ShaderConversionReport, PreviewCameraCaptureOmission> omissions,
            IReadOnlyDictionary<ShaderConversionReport, string> holds)
        { this.archives = archives; this.omissions = omissions; this.holds = holds; }

        internal static PreviewOriginalCaptureScope Read(OriginalUnadmittedShaderGraphResult graph,
            Func<OriginalGraphShaderRecord, bool> excludeHeldAnonymousCapture = null)
        {
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            var records = graph.Shaders.Where(record => record.Disposition == OriginalGraphShaderDisposition.Required).ToArray();
            var producers = records.Where(record => record.Report != null && PreviewCameraCaptureArtifact.DeclaresCapture(record.Report)
                && record.Report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null)).ToArray();
            var flat = records.Where(record => record.Report != null)
                .Select(record => (record, captures: record.Report.RuntimeRequirements.Where(requirement =>
                    requirement.Kind == "UnadmittedOriginalSpiCapture").ToArray()))
                .Where(value => value.captures.Length == 1 && value.captures[0].SubShaderIndex == 0
                    && value.captures[0].PassIndex == 0 && !string.IsNullOrEmpty(value.captures[0].BindingName))
                .ToDictionary(value => value.record, value => value.captures[0].BindingName);
            if (producers.Length == 0 && flat.Count == 0) return null;
            if (!graph.HasArtifacts || PreviewCameraCaptureArtifact.Hash(graph.ConsumerArtifactBytes) != graph.ConsumerArtifactSha256
                || PreviewCameraCaptureArtifact.Hash(graph.SharedArtifactBytes) != graph.SharedArtifactSha256
                || records.Any(record => record.Report == null))
            {
                if (producers.Length == 0) return null;
                throw new InvalidDataException("Original-2021 capture needs complete immutable report-bound graph scope.");
            }
            var holds = new Dictionary<ShaderConversionReport, string>();
            var targets = new Dictionary<ShaderConversionReport, string[]>();
            foreach (var producer in producers)
            {
                var requirements = producer.Report.RuntimeRequirements.Where(PreviewMonoShaderContract.IsOriginal2021CaptureRequirement).ToArray();
                if (requirements.Length != 1 || requirements[0].Kind != "NamedGrabPass" || string.IsNullOrEmpty(requirements[0].BindingName))
                {
                    holds.Add(producer.Report, "Original-2021 producer-only composition requires one exact named capture.");
                    continue;
                }
                string name = requirements[0].BindingName;
                targets.Add(producer.Report, new[] { name, name + "_TexelSize" });
            }
            var names = new HashSet<string>(targets.Values.SelectMany(values => values), StringComparer.Ordinal);
            var observedPlayerNames = new HashSet<string>(StringComparer.Ordinal);
            bool completePlayerNames = true;
            var members = graph.Members.ToDictionary(member => member.MemberId, StringComparer.Ordinal);
            var archives = new Dictionary<ShaderConversionReport, string>();
            var omissions = new Dictionary<ShaderConversionReport, PreviewCameraCaptureOmission>();
            var flatNames = new HashSet<string>(flat.Values.SelectMany(name => new[] { name, name + "_TexelSize" }), StringComparer.Ordinal);
            var observed = new HashSet<string>(StringComparer.Ordinal);
            bool completeFlatNames = true;
            var manager = new AssetsManager();
            try
            {
                var bundles = new Dictionary<OriginalArchiveRole, BundleFileInstance>();
                var loadedMembers = new Dictionary<string, AssetsFileInstance>(StringComparer.Ordinal);
                AssetsFileInstance OpenMember(string id)
                {
                    if (loadedMembers.TryGetValue(id, out var cached)) return cached;
                    var member = members[id];
                    if (!bundles.TryGetValue(member.Archive, out var bundle))
                    {
                        var bytes = member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactBytes : graph.SharedArtifactBytes;
                        bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "named-capture-scope-" + member.Archive, true);
                        bundles.Add(member.Archive, bundle);
                    }
                    int index = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                        .Single(value => bundle.file.GetFileName(value) == member.OutputName);
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    if (!assets.file.Metadata.TypeTreeEnabled)
                        throw new NotSupportedException("Named capture cannot prove the complete native name domain without embedded Shader trees.");
                    loadedMembers.Add(id, assets);
                    return assets;
                }

                foreach (var group in (flat.Count == 0 && names.Count == 0 ? records : graph.Shaders).GroupBy(record => record.MemberId))
                {
                    var member = members[group.Key];
                    var assets = OpenMember(group.Key);
                    var shaders = assets.file.GetAssetsOfType(AssetClassID.Shader).ToDictionary(info => info.PathId);
                    if ((flat.Count != 0 || names.Count != 0) && !new HashSet<long>(shaders.Keys).SetEquals(group.Select(record => record.PathId)))
                        throw new InvalidDataException("Named capture scope does not cover the complete stored Shader inventory.");
                    foreach (var record in group)
                    {
                        var report = record.Report;
                        var tree = manager.GetBaseField(assets, shaders[record.PathId]);
                        if (record.Disposition == OriginalGraphShaderDisposition.Required)
                        {
                            if (report.SerializedFile != member.OutputName || report.ShaderPathId != record.PathId
                                || PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) != record.OutputPayloadSha256)
                                throw new InvalidDataException("Capture scope differs from an exact graph Shader/report payload.");
                            if (targets.ContainsKey(report))
                                archives.Add(report, member.Archive == OriginalArchiveRole.Consumer ? graph.ConsumerArtifactSha256 : graph.SharedArtifactSha256);
                        }
                        if (names.Count != 0 && completePlayerNames && !TryObserveNames(tree, names, observedPlayerNames))
                            completePlayerNames = false;
                        if (!completeFlatNames || flat.Count == 0) continue;
                        if (excludeHeldAnonymousCapture != null && report != null && !flat.ContainsKey(record)
                            && report.RuntimeRequirements.Any(r => r.Kind == "UnadmittedOriginalSpiCapture"
                                && r.SubShaderIndex == 0 && r.PassIndex == 0 && r.BindingName == "")
                            && excludeHeldAnonymousCapture(record)) continue;
                        if (!TryObserveNames(tree, flatNames, observed)) { completeFlatNames = false; continue; }
                        if (flat.TryGetValue(record, out string binding) && !observed.Contains(binding) && !observed.Contains(binding + "_TexelSize"))
                        {
                            var omission = ReadFlatOmission(record, tree, binding, assets.file.Header.Endianness);
                            if (omission != null) omissions.Add(report, omission);
                        }
                    }
                }

                ILookup<(string Member, long Path), OriginalGraphPointerOccurrence> incomingOwners = null;
                foreach (var pair in flat)
                {
                    var record = pair.Key;
                    if (!omissions.TryGetValue(record.Report, out var omission)) continue;
                    if (!completeFlatNames || observed.Contains(pair.Value) || observed.Contains(pair.Value + "_TexelSize"))
                    {
                        omissions.Remove(record.Report);
                        continue;
                    }
                    if (omission.DisabledLightMode == null) continue;
                    incomingOwners ??= graph.Pointers.Where(pointer => pointer.TargetClassId == (int)AssetClassID.Shader
                        && !pointer.RetentionOnlyPreload).ToLookup(pointer => (pointer.TargetMemberId, pointer.PathId));
                    if (!AllMaterialOwnersDisableCapture(incomingOwners[(record.MemberId, record.PathId)],
                        omission, OpenMember, manager)) omissions.Remove(record.Report);
                }
            }
            finally { manager.UnloadAll(); }
            foreach (var pair in targets)
            {
                var aliases = pair.Value.Where(observedPlayerNames.Contains).ToArray();
                if (aliases.Length != 0)
                    holds.Add(pair.Key, "Original-2021 capture has a native consumer or alias requiring its own resource/UV contract: " + string.Join(", ", aliases) + ".");
                else if (!completePlayerNames)
                    holds.Add(pair.Key, "Original-2021 capture needs a complete readable graph binding inventory to prove its target unused.");
            }
            return new PreviewOriginalCaptureScope(archives, omissions, holds);
        }

        private static bool AllMaterialOwnersDisableCapture(IEnumerable<OriginalGraphPointerOccurrence> owners,
            PreviewCameraCaptureOmission omission, Func<string, AssetsFileInstance> openMember, AssetsManager manager)
        {
            bool found = false;
            foreach (var pointer in owners)
            {
                if (pointer.OwnerClassId != (int)AssetClassID.Material || pointer.Field != "/m_Shader"
                    || pointer.LiteralTargetType != "Shader") return false;
                var file = openMember(pointer.SourceMemberId);
                var info = file.file.GetAssetInfo(pointer.OwnerPathId);
                if (info == null) return false;
                var material = manager.GetBaseField(file, info);
                if (material["disabledShaderPasses"].IsDummy) return false;
                var disabled = PreviewMonoShaderContract.Items(material, "disabledShaderPasses");
                if (!disabled.Any(pass => string.Equals(pass.AsString, omission.DisabledLightMode, StringComparison.OrdinalIgnoreCase))
                    && !(omission.LegacyParticleCapture && ParticleDistortionDisabled(material, disabled))) return false;
                found = true;
            }
            return found;
        }

        // Unity's StandardParticlesShaderGUI switched the distortion toggle from
        // Always to GrabPass (case 1402353). The two names are not general aliases.
        private static bool ParticleDistortionDisabled(AssetTypeValueField material, List<AssetTypeValueField> disabled)
        {
            if (!disabled.Any(pass => string.Equals(pass.AsString, "GrabPass", StringComparison.OrdinalIgnoreCase))) return false;
            // Converted materials can retain the legacy string alongside both keyword arrays.
            var legacy = material["m_ShaderKeywords"];
            if (legacy.IsDummy && material["m_ValidKeywords"].IsDummy) return false;
            if (!legacy.IsDummy && (legacy.AsString.IndexOf("EFFECT_BUMP", StringComparison.Ordinal) >= 0
                || legacy.AsString.IndexOf("_DISTORTION_ON", StringComparison.Ordinal) >= 0)) return false;
            if (HasDistortion("m_ValidKeywords") || HasDistortion("m_InvalidKeywords")) return false;
            bool HasDistortion(string field) => !material[field].IsDummy &&
                PreviewMonoShaderContract.Items(material, field).Any(item => item.AsString == "EFFECT_BUMP" || item.AsString == "_DISTORTION_ON");
            var saved = material["m_SavedProperties"];
            if (saved.IsDummy || saved["m_Floats"].IsDummy) return false;
            bool found = false;
            foreach (var pair in PreviewMonoShaderContract.Items(saved, "m_Floats"))
            {
                if (PreviewMonoShaderContract.Get(pair, "first").AsString != "_DistortionEnabled") continue;
                if (found || PreviewMonoShaderContract.Get(pair, "second").AsFloat != 0) return false;
                found = true;
            }
            return found;
        }

        internal PreviewCameraCaptureOmission FindOmission(ShaderConversionReport report)
            => omissions.TryGetValue(report, out var omission) ? omission : null;

        internal void ValidateAddedShaders(IEnumerable<OriginalPreparedGraphShaderProjection> projections, IEnumerable<ShaderConversionReport> retained)
        {
            var names = OmittedCaptureNames(retained);
            if (names.Count == 0) return;
            var observed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var projection in projections)
                if (!projection.TryObserveCaptureNames(names, observed) || observed.Count != 0)
                    throw new NotSupportedException("A prepared Shader addition may observe an omitted named capture.");
        }

        internal HashSet<string> OmittedCaptureNames(IEnumerable<ShaderConversionReport> retained)
            => new HashSet<string>(retained.Select(FindOmission).Where(omission => omission != null)
                .SelectMany(omission => new[] { omission.Pass.TextureName, omission.Pass.TextureName + "_TexelSize" }), StringComparer.Ordinal);

        internal void RequireArtifact(byte[] bytes, ShaderConversionReport report)
        {
            if (holds.TryGetValue(report, out var reason)) throw new NotSupportedException(reason);
            if (!archives.TryGetValue(report, out var expected) || PreviewCameraCaptureArtifact.Hash(bytes) != expected)
                throw new InvalidDataException("Original-2021 capture requires its exact graph report and full source archive; a projected archive needs separate preservation proof.");
        }

        private static IEnumerable<string> NativeNames(AssetTypeValueField tree)
        {
            var form = PreviewMonoShaderContract.Get(tree, "m_ParsedForm");
            var properties = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(form, "m_PropInfo"), "m_Props")
                .Select(property => PreviewMonoShaderContract.Get(property, "m_Name").AsString);
            var nativeNames = PreviewMonoShaderContract.Items(form, "m_SubShaders")
                .SelectMany(sub => PreviewMonoShaderContract.Items(sub, "m_Passes"))
                .SelectMany(pass => PreviewMonoShaderContract.Items(pass, "m_NameIndices"))
                .Select(pair => PreviewMonoShaderContract.Get(pair, "first").AsString);
            return properties.Concat(nativeNames);
        }

        internal static bool TryObserveNames(AssetTypeValueField tree, HashSet<string> targets, HashSet<string> observed)
        {
            if (!ShaderSerializationSchema.TryRead(tree, out var schema)) return false;
            observed.UnionWith(NativeNames(tree).Where(targets.Contains));
            var immutable = tree["m_NonModifiableTextures"];
            if (!immutable.IsDummy)
                observed.UnionWith(PreviewMonoShaderContract.Items(tree, "m_NonModifiableTextures")
                    .Select(entry => PreviewMonoShaderContract.Get(entry, "first").AsString).Where(targets.Contains));
            if (!schema.IsPlayer) return true;
            try
            {
                var parameters = Unity2021ShaderSchema.Inspect(tree).Parameters.Values;
                foreach (var block in parameters)
                {
                    observed.UnionWith(block.Bindings.Select(binding => binding.Name).Where(targets.Contains));
                    foreach (var group in block.Groups)
                    {
                        observed.UnionWith(group.Parameters.Select(field => field.Name).Where(targets.Contains));
                        foreach (var structure in group.Structures)
                            observed.UnionWith(structure.Parameters.Select(field => field.Name).Where(targets.Contains));
                    }
                }
                return true;
            }
            catch (Exception failure) when (failure is UnsupportedShaderException || failure is ShaderValidationException) { return false; }
        }

        private static PreviewCameraCaptureOmission ReadFlatOmission(OriginalGraphShaderRecord record, AssetTypeValueField tree, string binding, bool bigEndian)
        {
            if (bigEndian || !ShaderSerializationSchema.TryRead(tree, out var schema) || schema.IsPlayer) return null;
            var parsed = PreviewMonoShaderContract.Get(tree, "m_ParsedForm");
            var subs = PreviewMonoShaderContract.Items(parsed, "m_SubShaders");
            if (subs.Count != 1) return null;
            var passes = PreviewMonoShaderContract.Items(subs[0], "m_Passes");
            if (passes.Count < 2 || passes.Count > 65 || PreviewMonoShaderContract.Number(passes[0], "m_Type") != 2
                || passes.Skip(1).Any(pass => PreviewMonoShaderContract.Number(pass, "m_Type") != 0)
                || PreviewMonoShaderContract.Get(passes[0], "m_TextureName").AsString != binding
                || PreviewMonoShaderContract.Number(passes[0], "m_ProgramMask") != 0
                || passes[0].Children.Where(field => field.FieldName.StartsWith("prog", StringComparison.Ordinal))
                    .Any(stage => PreviewMonoShaderContract.Items(stage, "m_SubPrograms").Count != 0))
                return null;
            string disabledLightMode = null;
            if (passes.Count > 2)
            {
                var tags = PreviewMonoShaderContract.Items(PreviewMonoShaderContract.Get(passes[0], "m_Tags"), "tags");
                var modes = tags.Where(pair => string.Equals(PreviewMonoShaderContract.Get(pair, "first").AsString,
                    "LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (modes.Length != 1) return null;
                disabledLightMode = PreviewMonoShaderContract.Get(modes[0], "second").AsString;
                if (string.IsNullOrEmpty(disabledLightMode)) return null;
            }
            var retained = passes.Skip(1).Select(pass => PreviewCameraCaptureArtifact.Hash(pass.WriteToByteArray(false))).ToArray();
            return new PreviewCameraCaptureOmission(record.Report, record.OutputPayloadSha256,
                new PreviewCameraCapturePlan(binding, true, 0, 1, 0,
                    PreviewCameraCaptureArtifact.Hash(passes[0].WriteToByteArray(false)),
                    retained[0], 0), retained, disabledLightMode,
                binding == "_GrabTexture" && string.Equals(disabledLightMode, "Always", StringComparison.OrdinalIgnoreCase)
                    && !parsed["m_CustomEditorName"].IsDummy && parsed["m_CustomEditorName"].AsString == "StandardParticlesShaderGUI");
        }
    }
}
