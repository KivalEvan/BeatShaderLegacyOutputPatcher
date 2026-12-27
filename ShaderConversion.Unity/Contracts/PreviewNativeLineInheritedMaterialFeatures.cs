using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Selects one original LineRenderer camera pass without merging mutually exclusive lighting cohorts.</summary>
    /// <remarks>Resolve on Unity's creating main thread before registration. The original Material, its owning getter and any checked
    /// tint copy remain borrowed through registration release. This family supplies no geometry, native default values or missing lighting services.</remarks>
    public sealed class PreviewNativeLineInheritedMaterialFeatureFamily
    {
        private readonly PreviewMaterialArtifactSnapshot artifact;
        private readonly PreviewMaterialPassFamily family;
        private readonly long[] storedOwners;
        private readonly Dictionary<string, PreviewNativeVertexInputProof> inputProofs;
        private readonly IReadOnlyDictionary<string, int> properties;

        internal PreviewNativeLineInheritedMaterialFeatureFamily(PreviewMaterialArtifactSnapshot artifact, PreviewMaterialPassFamily family,
            long[] storedOwners, IReadOnlyDictionary<string, int> properties)
        { this.artifact = artifact; this.family = family; this.storedOwners = (long[])storedOwners.Clone(); this.properties = properties; inputProofs = new Dictionary<string, PreviewNativeVertexInputProof>(StringComparer.Ordinal); }

        /// <summary>Exact converted Shader report; names do not select this family.</summary>
        public ShaderConversionReport Report => family.Report;
        /// <summary>Complete guarded source feature domain.</summary>
        public IReadOnlyList<string> FeatureKeywords => family.FeatureKeywords;
        /// <summary>The one selected source camera-pass index.</summary>
        public IReadOnlyList<int> CameraPassIndices => family.CameraPassIndices;

        /// <summary>Resolves the current effective selectors and exact original LineRenderer Material owner.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked tint copy.</param>
        /// <param name="storedOwnerPathId">Local Material PathID independently established through this report member's source-prefab graph.</param>
        /// <param name="getStoredMaterial">Borrowed getter bound to the report member, returning its exact original Material and source Shader.</param>
        /// <param name="colorCopy">Optional existing _Color-only witness for source.</param>
        /// <returns>One selector-guarded contract with exact input-ABI and original owner certificates.</returns>
        /// <exception cref="ArgumentNullException">The source or getter is unavailable.</exception>
        /// <exception cref="InvalidDataException">The original owner or tint witness disagrees with the stored source.</exception>
        /// <exception cref="NotSupportedException">The effective cohort needs another geometry, capture, lighting or resource service.</exception>
        public PreviewMaterialPassSet Resolve(Material source, long storedOwnerPathId,
            Func<long, UnityEngine.Object> getStoredMaterial, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!source || getStoredMaterial == null) throw new ArgumentNullException();
            if (colorCopy != null)
            {
                colorCopy.Validate();
                if (colorCopy.Material != source) throw new InvalidDataException("The native LineRenderer tint witness belongs to another Material.");
            }
            var original = colorCopy?.Original ?? source;
            if (!storedOwners.Contains(storedOwnerPathId) || getStoredMaterial(storedOwnerPathId) != original
                || !original || original.shader != source.shader)
                throw new InvalidDataException("Native LineRenderer features require their exact original local Material owner.");
            if (getStoredMaterial(Report.ShaderPathId) != source.shader)
                throw new InvalidDataException("Inherited native LineRenderer features require the source Shader from the exact owning member getter.");
            var selected = family.Resolve(source);
            var contract = QualifySelectedContract(selected.Contracts.Single());
            contract = PreviewMonoShaderContract.WithInheritedNativeLineFeatureOwner(artifact.Bytes, contract, source.shader,
                original, storedOwnerPathId, getStoredMaterial);
            if (colorCopy != null) contract = contract.WithNativeMaterialColorCopy(colorCopy);
            return new PreviewMaterialPassSet(source, new[] { contract });
        }

        internal PreviewMonoShaderContract QualifySelectedContract(PreviewMonoShaderContract contract)
        {
            if (contract == null || !ReferenceEquals(contract.Report, Report) || contract.PassIndex != CameraPassIndices.Single()
                || contract.MaterialPassSelection == null
                || !new HashSet<string>(FeatureKeywords, StringComparer.Ordinal).SetEquals(contract.MaterialPassSelection.States.Keys))
                throw new InvalidDataException("Inherited native LineRenderer selection requires the exact report/pass and complete effective feature domain.");
            string key = PreviewNativeVertexInputProof.CohortKey(contract);
            if (!inputProofs.TryGetValue(key, out var proof))
            {
                proof = PreviewMonoShaderContract.ReadNativeVertexInputProof(artifact.Bytes, contract, default);
                inputProofs.Add(key, proof);
            }
            if (!proof.Matches(contract)) throw new InvalidDataException("The native LineRenderer input certificate differs from its selected source cohort.");
            contract = contract.WithNativeVertexInputProof(proof);
            if (!PreviewNativeLineInputs.HasLayout(contract) || !PreviewMonoShaderContract.HasInheritedLineFieldOwners(contract, properties))
                throw new NotSupportedException("The selected native LineRenderer cohort needs an unavailable layout, authored field owner or input service.");
            return contract;
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewStoredNativeMaterialOwner NativeInheritedLineMaterialOwner;
        private Func<long, UnityEngine.Object> nativeInheritedLineGetter;
        private Shader nativeInheritedLineShader;

        internal void ValidateInheritedNativeLineOwner(Material source)
        {
            if (NativeInheritedLineMaterialOwner == null) return;
            NativeInheritedLineMaterialOwner.Validate(); NativeMaterialColorCopy?.Validate();
            if (!source || !nativeInheritedLineShader || source.shader != nativeInheritedLineShader
                || nativeInheritedLineGetter(Report.ShaderPathId) != nativeInheritedLineShader)
                throw new NotSupportedException("Inherited native LineRenderer lost its exact current source Shader/member getter.");
        }

        internal static bool HasInheritedLineFieldOwners(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, int> properties)
        {
            foreach (var buffer in contract.Buffers)
            {
                if (PreviewNativeLineInputs.HasNativeFieldGroup(contract, buffer))
                {
                    if (buffer.Fields.Any(field => properties.ContainsKey(field.Name))) return false;
                    continue;
                }
                foreach (var field in buffer.Fields)
                {
                    bool transform = field.Name.EndsWith("_ST", StringComparison.Ordinal);
                    string name = transform ? field.Name.Substring(0, field.Name.Length - 3) : field.Name;
                    if (!properties.TryGetValue(name, out int type)
                        || (transform ? field.Components != 4 || type != 4
                            : !(field.Components == 1 && (type == 2 || type == 3)
                                || field.Components >= 2 && field.Components <= 4 && (type == 0 || type == 1)))) return false;
                }
            }
            return contract.Textures.All(input => properties.TryGetValue(input.Name, out int type) && type == 4);
        }

        /// <summary>Tries a source-bound, selector-aware single-camera family for original one-slot LineRenderers.</summary>
        /// <param name="bytes">Verified converted artifact retaining exact original programs, local Materials and LineRenderer owners.</param>
        /// <param name="report">Exact member and Shader report from that conversion.</param>
        /// <param name="family">The separate inherited native-line feature family on success; otherwise null.</param>
        /// <returns>True if at least one complete stored non-instanced cohort has the bounded native line layout and unchanged input ABI.</returns>
        /// <remarks>Source ordinary side passes remain retained and unscheduled. Unknown services in other source cohorts remain unsupported
        /// when selected. Default Read and registration do not opt into native missing/default vertex semantics.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Stored program, selector, channel, report or owner metadata disagrees.</exception>
        public static bool TryReadNativeLineInheritedMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewNativeLineInheritedMaterialFeatureFamily family)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (bytes.Length < 32 || bytes.Length > 512 * 1024 * 1024)
                throw new InvalidDataException("Native LineRenderer artifact exceeds the bounded input profile.");
            family = null;
            var snapshot = PreviewMaterialArtifactSnapshot.Create(bytes);
            try
            {
                family = WithMaterialTree(snapshot.Bytes, report, (tree, assets, manager) =>
                {
                    var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                    if (subs.Count == 0) return null;
                    var passes = Items(subs[0], "m_Passes");
                    if (passes.Any(pass => Number(pass, "m_Type") != 0)) return null;
                    var cameraPasses = passes.Select((pass, index) => new { pass, index }).Where(candidate => InheritedLineCameraMode(candidate.pass)).ToArray();
                    if (cameraPasses.Length != 1) return null;
                    var viewer = cameraPasses[0];
                    if (Number(viewer.pass, "m_ProgramMask") != 6 || ReadSerializationSchema(tree).HasProceduralFlag && Get(viewer.pass, "m_HasProceduralInstancingVariant").AsBool
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(viewer.pass, stage), "m_SubPrograms").Count != 0)) return null;
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                        .Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                        .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    var ownerIds = new HashSet<long>(owners.Select(owner => owner.PathId));
                    var lineOwners = new HashSet<long>(assets.file.GetAssetsOfType(AssetClassID.LineRenderer)
                        .Select(info => Items(manager.GetBaseField(assets, info), "m_Materials"))
                        .Where(slots => slots.Count == 1 && Number(slots[0], "m_FileID") == 0
                            && ownerIds.Contains(Get(slots[0], "m_PathID").AsLong))
                        .Select(slots => Get(slots[0], "m_PathID").AsLong));
                    if (lineOwners.Count == 0 || !HasNoNonModifiableTextures(tree)) return null;
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var cohorts = ReadMaterialFeatureCohorts(viewer.pass, legacy);
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    var unexposed = new HashSet<string>(StringComparer.Ordinal);
                    bool eligible = false;
                    using (var inheritance = new PreviewNativeVertexInputInheritance())
                        foreach (var states in cohorts.States)
                        {
                            var contract = ReadTree(tree, report, legacy, viewer.index, states);
                            var inherited = inheritance.Apply(snapshot.Bytes, contract);
                            eligible |= PreviewNativeLineInputs.HasLayout(inherited) && HasInheritedLineFieldOwners(inherited, properties);
                            foreach (string name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                                .Concat(contract.Textures.Select(texture => texture.Name)))
                                if (!properties.ContainsKey(name)) unexposed.Add(name);
                        }
                    if (!eligible) return null;
                    foreach (var owner in owners.Where(owner => lineOwners.Contains(owner.PathId)))
                    {
                        var saved = Get(owner.Tree, "m_SavedProperties");
                        foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                            foreach (var entry in Items(saved, bank))
                                Require(!unexposed.Contains(Get(entry, "first").AsString), "A native LineRenderer input has an unexposed saved Material value: " + Get(entry, "first").AsString);
                    }
                    var selectedFamily = new PreviewMaterialPassFamily(snapshot.Bytes, report, new[] { viewer.index },
                        cohorts.Features, unexposed.ToArray(), singlePassNativeInputs: true, snapshot: snapshot);
                    return new PreviewNativeLineInheritedMaterialFeatureFamily(snapshot, selectedFamily, lineOwners.ToArray(), properties);
                });
                return family != null;
            }
            catch (NotSupportedException) { return false; }
        }

        private static bool InheritedLineCameraMode(AssetTypeValueField pass)
        {
            var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            return modes.Length == 0 || modes.Length == 1 && (modes[0].Length == 0
                || modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
        }

        internal static PreviewMonoShaderContract WithInheritedNativeLineFeatureOwner(byte[] bytes, PreviewMonoShaderContract contract,
            Shader shader, Material original, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            var copy = (PreviewMonoShaderContract)contract.MemberwiseClone();
            WithMaterialTree(bytes, contract.Report, (tree, assets, manager) =>
            {
                var declarations = ReadMaterialTextureDefaults(tree, new[] { copy }, includeConsumedTextures: true);
                foreach (var input in copy.Textures)
                    if (declarations.TryGetValue(input.Name, out var declaration))
                    {
                        input.SerializedPropertyType = declaration.SerializedPropertyType;
                        input.SerializedDefaultDimension = declaration.SerializedDefaultDimension;
                        input.SerializedDefaultName = declaration.SerializedDefaultName;
                    }
                ReadStoredNullTextureOwners(copy, tree, assets, manager);
                return true;
            });
            if (contract.NativeVertexInputInheritance?.Matches(contract) != true || !PreviewNativeLineInputs.HasLayout(contract)
                || getMaterial(pathId) != original || getMaterial(contract.Report.ShaderPathId) != shader || !original || original.shader != shader)
                throw new InvalidDataException("Inherited native LineRenderer owner differs from its selected source ABI, original Material or exact Shader getter.");
            copy.nativeInheritedLineGetter = getMaterial; copy.nativeInheritedLineShader = shader;
            copy.NativeInheritedLineMaterialOwner = new PreviewStoredNativeMaterialOwner(original, shader, getMaterial,
                new PreviewStoredNativeMaterialFields(pathId, copy.Textures.Select(input => input.Name)));
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            return copy;
        }
    }
}
