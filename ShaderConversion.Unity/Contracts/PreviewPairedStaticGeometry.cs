using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PairedStaticGeometryPreviewProof PairedGeometry;
        internal Func<long, UnityEngine.Object> PairedGeometryGetter;
        internal Shader PairedGeometryShader;
        internal void ValidatePairedGeometryOwner(Material source, Material copy = null)
        {
            if (PairedGeometry == null) return;
            StoredNativeMaterialOwner?.Validate(); NativeMaterialColorCopy?.Validate();
            if (StoredNativeMaterialOwner == null || PairedGeometryGetter == null || !PairedGeometryShader
                || !source || source.shader != PairedGeometryShader || !NativeMaterialOwner(source).HasValue
                || PairedGeometryGetter(Report.ShaderPathId) != PairedGeometryShader || copy && copy.shader != PairedGeometryShader)
                throw new NotSupportedException("Paired geometry lost its exact stored/native Shader and Material owner.");
        }
        internal bool UsesControlledPairedAttachments => SharedViewport0 != null || PairedGeometry != null || SourceControlGeometry != null || OriginalSpiCamera != null || UsesTessellationGeometry;

        /// <summary>Reads a separately authenticated paired-static VS/GS/PS native Material family.</summary>
        /// <param name="bytes">Converted archive with retained original programs and exact local Shader/Material objects.</param>
        /// <param name="report">Exact complete conversion report for that Shader.</param>
        /// <returns>A controlled preview family requiring exact stored/native ownership, direct static DrawMesh and current paired attachments.</returns>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Source, cohort, report, resource or stored ownership disagrees.</exception>
        /// <exception cref="NotSupportedException">The source needs an unsupported stage, termination or input service.</exception>
        /// <remarks>No native load or GPU operation occurs. Complete typed $Globals stays on Unity's owned Material without
        /// reading or coercing saved values. Other source obligations and general admission=false remain unchanged.</remarks>
        public static PreviewMaterialPassFamily ReadPairedStaticGeometryMaterialFamily(byte[] bytes, ShaderConversionReport report)
            => ReadPairedStaticGeometryMaterialFamily(bytes, report, null);

        internal static PreviewMaterialPassFamily ReadPairedStaticGeometryMaterialFamily(byte[] bytes, ShaderConversionReport report,
            PreviewMaterialArtifactSnapshot snapshot)
            => WithPairedGeometryTree(bytes, report, (tree, assets, manager, proof) =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
                bool legacy = UsesLegacyKeywordSchema(tree);
                var cohorts = ReadPairedGeometryFeatureCohorts(pass, legacy);
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Paired geometry has an unsupported native property type.");
                var contracts = cohorts.States.Select(states => ReadPairedGeometryContract(tree, report, states, properties, proof)).ToArray();
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new
                    { info.PathId, Tree = manager.GetBaseField(assets, info) }).Where(owner =>
                        Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0, "Paired geometry requires exact stored local Material owners.");
                var nonMaterial = contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name != "$Globals")
                    .SelectMany(buffer => buffer.Fields).Select(field => field.Name)).Distinct(StringComparer.Ordinal).ToArray();
                Require(nonMaterial.All(name => !properties.ContainsKey(name)), "Paired geometry cannot replace authored object or camera properties.");
                RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), new HashSet<string>(nonMaterial, StringComparer.Ordinal));
                return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, nonMaterial,
                    nativeMaterialGlobals: NativeMaterialGroup.TypedGlobals, nativePropertyTypes: properties, snapshot: snapshot)
                    .WithPairedGeometryOwners(owners.Select(owner => owner.PathId).ToArray(),
                        contracts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields).Select(field => field.Name));
            });

        private static T WithPairedGeometryTree<T>(byte[] bytes, ShaderConversionReport report,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, PairedStaticGeometryPreviewProof, T> read)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            Require(bytes.Length >= 32 && bytes.Length <= 512 * 1024 * 1024 && !string.IsNullOrEmpty(report.SerializedFile),
                "Paired geometry requires an exact bounded report archive.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "paired-geometry-preview.bundle", true);
                var members = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Where(index => bundle.file.GetFileName(index) == report.SerializedFile).ToArray();
                Require(members.Length == 1, "Paired geometry requires the exact unique report member.");
                var assets = manager.LoadAssetsFileFromBundle(bundle, members[0], false);
                Require(assets.file.Metadata.TypeTreeEnabled, "Paired geometry requires embedded type trees.");
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).SingleOrDefault(info => info.PathId == report.ShaderPathId);
                Require(shader != null, "Paired geometry requires its exact local Shader PathID.");
                var tree = manager.GetBaseField(assets, shader);
                var proof = PairedStaticGeometryPreviewProof.Create(tree, report, assets.file.Metadata.UnityVersion);
                RequireDiagnosticBufferViews(report, proof);
                return read(tree, assets, manager, proof);
            }
            finally { manager.UnloadAll(); }
        }

        internal static PreviewMonoShaderContract[] ReadPairedStaticGeometryPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states)
            => WithPairedGeometryTree(bytes, report, (tree, assets, manager, proof) => new[] {
                ReadPairedGeometryContract(tree, report, states, ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), proof) });

        private static PreviewMonoShaderContract ReadPairedGeometryContract(AssetTypeValueField tree, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, PairedStaticGeometryPreviewProof proof)
        {
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), 0, states, NativeMaterialGroup.TypedGlobals, pairedGeometry: proof);
            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
            Require(contract.TriangleGeometryStage && contract.HasNonInstancedViewer && IsNativeTypedGlobals(contract)
                && PreviewMonoBindings.NativeStaticPrefix(contract) && contract.Buffers.Length == 4
                && contract.Textures.Length == 0 && !contract.OriginalSpsView && contract.Capture == null
                && !contract.CurrentCameraViewport0Diagnostic && contract.Tessellation == null
                && HasNoNonModifiableTextures(tree), "Paired geometry requires its exact static object, current camera and typed material inputs.");
            var time = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityPerCamera");
            var stereo = contract.Buffers.SingleOrDefault(buffer => buffer.Name == "UnityStereoGlobals");
            Require(time != null && time.Fields.Length == 1 && time.Fields[0].Name == "_Time" && time.Fields[0].Type == 0
                && time.Fields[0].Rows == 0 && time.Fields[0].Components == 4 && time.Fields[0].Count == 1
                && stereo != null && stereo.Bytes == 1088 && stereo.Fields.Length == 1
                && stereo.Fields[0].Name == "unity_StereoMatrixVP" && stereo.Fields[0].Offset == 384
                && stereo.Fields[0].Type == 0 && stereo.Fields[0].Rows == 4 && stereo.Fields[0].Count == 2,
                "Paired geometry requires only current time and exact current paired VP inputs.");
            var globals = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
            Require(!globals.MergedDeclaredExtents && globals.Fields.All(field => field.ArraySize == 0 && field.Count == 1
                && (IsAuthoredNativeMaterialField(field, properties) || field.Type == 1 && field.Components == 1
                    && properties.TryGetValue(field.Name, out int type) && type == 2)),
                "Paired geometry retains only complete authored typed scalar/vector Material storage.");
            return contract;
        }

        private static void ValidatePairedGeometrySelection(PairedStaticGeometryPreviewProof proof, ShaderConversionReport report,
            Dictionary<string, AssetTypeValueField[]> selected)
        {
            Require(selected.Count == 3 && selected.Values.All(records => records.Length == 1),
                "Paired geometry requires one exact selected VS/GS/PS occurrence.");
            var sources = report.RuntimeRequirements.Where(r => r.OriginalTessellationSource?.PairedStaticGeometryCorrection != null)
                .Select(r => r.OriginalTessellationSource).ToArray();
            var stages = new[] { Tuple.Create("progVertex", 1), Tuple.Create("progGeometry", 2), Tuple.Create("progFragment", 0) };
            var chosen = stages.Select(stage =>
            {
                int index = Number(selected[stage.Item1].Single(), "m_BlobIndex");
                Require(proof.ProgramIndices.Contains(index), "Selected paired stage is outside complete replay.");
                return sources.Single(source => source.Stage == stage.Item2 && source.PairedStaticGeometryCorrection.CompatibilityProgramIndex == index);
            }).ToArray();
            Require(chosen.All(source => chosen.Where(peer => peer != source).All(peer => source.LinkedOriginalProgramIndices.Contains(peer.OriginalProgramIndex))),
                "Selected paired geometry stage lacks its complete original source partners.");
        }

        private static MaterialFeatureCohorts ReadPairedGeometryFeatureCohorts(AssetTypeValueField pass, bool legacy)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(value => (long)Number(value, "second"), value => Get(value, "first").AsString);
            var stages = new[] { "progVertex", "progGeometry", "progFragment" }.Select(stage => Items(Get(pass, stage), "m_SubPrograms")
                .Select(record => new HashSet<string>(Keywords(record, names, legacy), StringComparer.Ordinal))
                .Where(keys => keys.Contains(SupportContract.Keyword) && keys.Contains("STEREO_INSTANCING_ON")).ToArray()).ToArray();
            Require(stages.All(stage => stage.Length != 0) && stages.Aggregate(1L, (count, stage) => checked(count * stage.Length)) <= 4096,
                "Paired geometry feature tuple proof exceeds its bounded source cohort.");
            var domains = stages.Select(stage => new HashSet<string>(stage.SelectMany(keys => keys), StringComparer.Ordinal)).ToArray();
            var all = stages.SelectMany(stage => stage).ToArray(); var common = new HashSet<string>(all[0], StringComparer.Ordinal);
            foreach (var keys in all) common.IntersectWith(keys);
            var features = all.SelectMany(keys => keys).Distinct(StringComparer.Ordinal).Where(key => !common.Contains(key)).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            var states = new Dictionary<string, IReadOnlyDictionary<string, bool>>(StringComparer.Ordinal);
            foreach (var vertex in stages[0]) foreach (var geometry in stages[1]) foreach (var fragment in stages[2])
            {
                var tuple = new[] { vertex, geometry, fragment };
                if (tuple.Any(keys => keys.Any(IsObjectInstancingSelector))) continue;
                bool matches = true;
                for (int left = 0; left < 3; left++) for (int right = left + 1; right < 3; right++)
                    if (domains[left].Intersect(domains[right]).Any(key => tuple[left].Contains(key) != tuple[right].Contains(key))) matches = false;
                if (!matches) continue;
                var state = features.ToDictionary(key => key, key => tuple.Any(keys => keys.Contains(key)), StringComparer.Ordinal);
                states[string.Concat(features.Select(key => state[key] ? "1" : "0"))] = state;
            }
            Require(states.Count != 0 && features.Length <= 256, "Paired geometry lacks a bounded complete non-instanced selector cohort.");
            return new MaterialFeatureCohorts { Features = features, States = states.Values.ToArray(), RetainsInstancing = false };
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private long[] pairedGeometryOwners;
        private string[] pairedGeometryFields;
        /// <summary>True for the dedicated complete-source paired-static geometry preview family.</summary>
        public bool RequiresPairedStaticGeometryOwner => pairedGeometryOwners != null;
        internal PreviewMaterialPassFamily WithPairedGeometryOwners(long[] owners, IEnumerable<string> fields)
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.pairedGeometryOwners = (long[])owners.Clone(); copy.pairedGeometryFields = fields.Distinct(StringComparer.Ordinal).ToArray();
            return copy;
        }
        /// <summary>Resolves one exact stored/native Material for controlled paired-static geometry.</summary>
        /// <param name="source">Original Material or the supplied checked _Color-only copy.</param>
        /// <param name="ownerPathId">Original local Material PathID established by prefab PPtr traversal.</param>
        /// <param name="getter">Exact owning member getter; must also return Report.ShaderPathId's original Shader.</param>
        /// <param name="colorCopy">Optional existing checked tint witness.</param>
        /// <returns>Selected contracts retaining the complete native typed Material group.</returns>
        /// <exception cref="InvalidDataException">Owner, Shader, selector or tint association disagrees.</exception>
        /// <remarks>Call on Unity's creating thread. Keep content, source, getter and tint witness alive until release.
        /// No saved field is read into a private buffer or numerically converted. Direct DrawMesh and current paired attachments remain required.</remarks>
        public PreviewMaterialPassSet ResolvePairedStaticGeometry(Material source, long ownerPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy = null)
        {
            colorCopy?.Validate(); var original = colorCopy?.Original ?? source;
            if (!RequiresPairedStaticGeometryOwner || getter == null || !source || !original
                || !pairedGeometryOwners.Contains(ownerPathId) || getter(ownerPathId) != original
                || original.shader != source.shader || getter(Report.ShaderPathId) != source.shader
                || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Paired geometry requires exact stored/native Shader and Material getters.");
            return Resolve(source, getter, colorCopy, ownerPathId,
                storedNativeMaterialFields: new PreviewStoredNativeMaterialFields(ownerPathId, pairedGeometryFields));
        }
    }
}
