using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    /// <summary>Selects one original TrailRenderer camera pass without merging mutually exclusive lighting cohorts.</summary>
    /// <remarks>Resolve on Unity's creating main thread before registration. The original Material, its owning getter and any checked
    /// tint copy remain borrowed through registration release. This family supplies no geometry, native default values or missing lighting services.</remarks>
    public sealed class PreviewNativeTrailMaterialFeatureFamily
    {
        private readonly PreviewMaterialArtifactSnapshot artifact;
        private readonly PreviewMaterialPassFamily family;
        private readonly long[] storedOwners;
        private readonly Dictionary<string, PreviewNativeVertexInputProof> inputProofs;

        internal PreviewNativeTrailMaterialFeatureFamily(PreviewMaterialArtifactSnapshot artifact, PreviewMaterialPassFamily family,
            long[] storedOwners, Dictionary<string, PreviewNativeVertexInputProof> inputProofs)
        { this.artifact = artifact; this.family = family; this.storedOwners = (long[])storedOwners.Clone(); this.inputProofs = inputProofs; }

        /// <summary>Exact converted Shader report; names do not select this family.</summary>
        public ShaderConversionReport Report => family.Report;
        /// <summary>Complete guarded source feature domain.</summary>
        public IReadOnlyList<string> FeatureKeywords => family.FeatureKeywords;
        /// <summary>The one selected source camera-pass index.</summary>
        public IReadOnlyList<int> CameraPassIndices => family.CameraPassIndices;

        /// <summary>Resolves the current effective selectors and exact original TrailRenderer Material owner.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked tint copy.</param>
        /// <param name="storedOwnerPathId">Local Material PathID independently established through this report member's source-prefab graph.</param>
        /// <param name="getStoredMaterial">Borrowed getter returning that exact original Material.</param>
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
                if (colorCopy.Material != source) throw new InvalidDataException("The native TrailRenderer tint witness belongs to another Material.");
            }
            var original = colorCopy?.Original ?? source;
            if (!storedOwners.Contains(storedOwnerPathId) || getStoredMaterial(storedOwnerPathId) != original
                || !original || original.shader != source.shader)
                throw new InvalidDataException("Native TrailRenderer features require their exact original local Material owner.");
            var selected = family.Resolve(source);
            var contract = selected.Contracts.Single();
            string key = PreviewNativeVertexInputProof.CohortKey(contract);
            if (!inputProofs.TryGetValue(key, out var proof))
            {
                proof = PreviewMonoShaderContract.ReadNativeVertexInputProof(artifact.Bytes, contract, default);
                inputProofs.Add(key, proof);
            }
            if (!proof.Matches(contract)) throw new InvalidDataException("The native TrailRenderer input certificate differs from its selected source cohort.");
            contract = contract.WithNativeVertexInputProof(proof);
            if (!PreviewNativeTrailInputs.HasLayout(contract))
                throw new NotSupportedException("The selected native TrailRenderer cohort needs an unavailable layout or input service.");
            contract = PreviewMonoShaderContract.WithNativeTrailFeatureOwner(artifact.Bytes, contract, source.shader,
                original, storedOwnerPathId, getStoredMaterial);
            if (colorCopy != null) contract = contract.WithNativeMaterialColorCopy(colorCopy);
            return new PreviewMaterialPassSet(source, new[] { contract });
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewStoredNativeMaterialOwner NativeTrailMaterialOwner;

        /// <summary>Tries a source-bound, selector-aware single-camera family for original one-slot TrailRenderers.</summary>
        /// <param name="bytes">Verified converted artifact retaining exact original programs, local Materials and TrailRenderer owners.</param>
        /// <param name="report">Exact member and Shader report from that conversion.</param>
        /// <param name="family">The separate native-trail feature family on success; otherwise null.</param>
        /// <returns>True if at least one complete stored non-instanced cohort has the bounded native trail layout and unchanged input ABI.</returns>
        /// <remarks>Source ordinary side passes remain retained and unscheduled. Unknown services in other source cohorts remain unsupported
        /// when selected. Default Read and registration do not opt into native missing/default vertex semantics.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">Stored program, selector, channel, report or owner metadata disagrees.</exception>
        public static bool TryReadNativeTrailMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewNativeTrailMaterialFeatureFamily family)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            if (bytes.Length < 32 || bytes.Length > 512 * 1024 * 1024)
                throw new InvalidDataException("Native TrailRenderer artifact exceeds the bounded input profile.");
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
                    var cameraPasses = passes.Select((pass, index) => new { pass, index }).Where(candidate => TrailCameraMode(candidate.pass)).ToArray();
                    if (cameraPasses.Length != 1) return null;
                    var viewer = cameraPasses[0];
                    if (Number(viewer.pass, "m_ProgramMask") != 6 || Get(viewer.pass, "m_HasProceduralInstancingVariant").AsBool
                        || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(viewer.pass, stage), "m_SubPrograms").Count != 0)) return null;
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material)
                        .Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                        .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    var ownerIds = new HashSet<long>(owners.Select(owner => owner.PathId));
                    var trailOwners = new HashSet<long>(assets.file.GetAssetsOfType(AssetClassID.TrailRenderer)
                        .Select(info => Items(manager.GetBaseField(assets, info), "m_Materials"))
                        .Where(slots => slots.Count == 1 && Number(slots[0], "m_FileID") == 0
                            && ownerIds.Contains(Get(slots[0], "m_PathID").AsLong))
                        .Select(slots => Get(slots[0], "m_PathID").AsLong));
                    if (trailOwners.Count == 0 || !HasNoNonModifiableTextures(tree)) return null;
                    bool legacy = UsesLegacyKeywordSchema(tree);
                    var cohorts = ReadMaterialFeatureCohorts(viewer.pass, legacy);
                    var properties = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                        .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                    var unexposed = new HashSet<string>(StringComparer.Ordinal);
                    var inputProofs = new Dictionary<string, PreviewNativeVertexInputProof>(StringComparer.Ordinal);
                    bool eligible = false;
                    using (var inheritance = new PreviewNativeVertexInputInheritance())
                        foreach (var states in cohorts.States)
                        {
                            var contract = ReadTree(tree, report, legacy, viewer.index, states);
                            var inherited = inheritance.Apply(snapshot.Bytes, contract);
                            inputProofs[PreviewNativeVertexInputProof.CohortKey(inherited)] = inherited.NativeVertexInputInheritance;
                            eligible |= PreviewNativeTrailInputs.HasLayout(inherited);
                            foreach (string name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                                .Concat(contract.Textures.Select(texture => texture.Name)))
                                if (!properties.Contains(name)) unexposed.Add(name);
                        }
                    if (!eligible) return null;
                    foreach (var owner in owners.Where(owner => trailOwners.Contains(owner.PathId)))
                    {
                        var saved = Get(owner.Tree, "m_SavedProperties");
                        foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                            foreach (var entry in Items(saved, bank))
                                Require(!unexposed.Contains(Get(entry, "first").AsString), "A native TrailRenderer input has an unexposed saved Material value: " + Get(entry, "first").AsString);
                    }
                    var selectedFamily = new PreviewMaterialPassFamily(snapshot.Bytes, report, new[] { viewer.index },
                        cohorts.Features, unexposed.ToArray(), snapshot: snapshot);
                    return new PreviewNativeTrailMaterialFeatureFamily(snapshot, selectedFamily, trailOwners.ToArray(), inputProofs);
                });
                return family != null;
            }
            catch (NotSupportedException) { return false; }
        }

        private static bool TrailCameraMode(AssetTypeValueField pass)
        {
            var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            return modes.Length == 0 || modes.Length == 1 && (modes[0].Length == 0
                || modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
        }

        internal static PreviewMonoShaderContract WithNativeTrailFeatureOwner(byte[] bytes, PreviewMonoShaderContract contract,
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
            copy.NativeTrailMaterialOwner = new PreviewStoredNativeMaterialOwner(original, shader, getMaterial,
                new PreviewStoredNativeMaterialFields(pathId, copy.Textures.Select(input => input.Name)));
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            return copy;
        }
    }
}
