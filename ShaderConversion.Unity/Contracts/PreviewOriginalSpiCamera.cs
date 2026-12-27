using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal OriginalSpiCameraPreviewProof OriginalSpiCamera;
        internal OriginalSpiInstancedCameraPreviewProof OriginalSpiInstancedCamera;

        /// <summary>Tries a complete-source original-SPI camera family while retaining original object-instancing capabilities.</summary>
        /// <param name="bytes">Converted artifact with the exact report member, Shader and local Material owners.</param>
        /// <param name="report">Complete original-SPI append report; retained unchanged through release.</param>
        /// <param name="family">Owner-resolved controlled camera family on success, otherwise null.</param>
        /// <returns>True only for a complete replay and supported non-object-instanced current-input cohort.</returns>
        /// <exception cref="ArgumentNullException">An argument is absent.</exception>
        /// <exception cref="InvalidDataException">Eligible source replay, selectors, native storage or ownership disagree.</exception>
        /// <remarks>The retained source prefix and every appended stage are independently replayed, including the existing exact layer-parity
        /// correction when present. Only the linked non-object-instanced SPI vertex/fragment pair can execute. Source enableInstancing remains
        /// unchanged; effective Material/global object-instancing selectors must stay false. Complete exposed native Material groups retain their
        /// source storage, property types and getters without field uploads. Rendering requires exact owner resolution, the normal controlled
        /// static Mesh/channel/property-block checks, current paired attachments and camera witness, and vertex array-index capability.
        /// Original instance banks and dispatch, physical GPU delivery and native integer marshaling remain unverified.</remarks>
        public static bool TryReadOriginalSpiCameraFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadOriginalSpiCameraFamily(bytes, report, out family, null);

        internal static bool TryReadOriginalSpiCameraFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
            => TryReadOriginalSpiCameraFamily(bytes, report, out family, snapshot, false);

        internal static bool TryReadOriginalSpiCameraFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot, bool objectInstanced)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            // Existing array, scalar-control and unchanged feature readers retain their own profiles.
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource != null)
                || !report.RuntimeRequirements.Any(requirement => requirement.OriginalInstanceSource != null
                    || requirement.OriginalSpiSource?.LayerParityRepair != null)) return false;
            try
            {
                family = WithOriginalSpiCameraTree(bytes, report, (tree, assets, manager, proof) =>
                {
                    var pass = OriginalSpiNativePass(tree, allowProceduralVariants: !objectInstanced); bool legacy = UsesLegacyKeywordSchema(tree);
                    var cohorts = ReadMaterialFeatureCohorts(pass, legacy, objectInstanced: objectInstanced);
                    Require(cohorts.Features.Contains("INSTANCING_ON"), "Original-SPI camera capability requires its complete stored instancing selector domain.");
                    var scopes = ReadAssociatedCameraKeywordScopes(pass, legacy, cohorts.Features);
                    var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                    Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported original-SPI camera property type.");
                    var contracts = cohorts.States.Select(states => ReadOriginalSpiCameraContract(tree, report, states, properties, proof, objectInstanced)).ToArray();
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new
                        { info.PathId, Tree = manager.GetBaseField(assets, info) }).Where(owner =>
                            Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    Require(owners.Length != 0, "Original-SPI camera requires exact stored local Material owners.");
                    var materialFields = contracts.SelectMany(contract => contract.Buffers.Where(buffer => contract.RetainsNativeMaterialBuffer(buffer.Name))
                        .SelectMany(buffer => buffer.Fields).Concat(OriginalSpiInstancedPropertyFields(contract))).ToArray();
                    foreach (var owner in owners) RequireOriginalSpiCameraStoredTypes(owner.Tree, materialFields, properties);
                    var currentInputs = contracts.SelectMany(contract => contract.Buffers.Where(buffer => !contract.RetainsNativeMaterialBuffer(buffer.Name))
                        .SelectMany(buffer => buffer.Fields).Select(field => field.Name)).Distinct(StringComparer.Ordinal).ToArray();
                    Require(currentInputs.All(name => !properties.ContainsKey(name)), "Original-SPI camera cannot replace authored object or current-camera properties.");
                    RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), new HashSet<string>(currentInputs, StringComparer.Ordinal));
                    return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, currentInputs,
                        nativeMaterialGlobals: NativeMaterialGroup.AuthoredGroups, nativePropertyTypes: properties,
                        retainOriginalInstancingCapability: true, keywordOverridability: scopes, snapshot: snapshot)
                        .WithOriginalSpiCameraOwners(owners.Select(owner => owner.PathId).ToArray(), materialFields.Select(field => field.Name), objectInstanced);
                });
            }
            catch (NotSupportedException) { return false; }
            return family != null;
        }

        private static T WithOriginalSpiCameraTree<T>(byte[] bytes, ShaderConversionReport report,
            Func<AssetTypeValueField, AssetsFileInstance, AssetsManager, OriginalSpiCameraPreviewProof, T> read, bool arrayBoundsRepair = false)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            Require(bytes.Length >= 32 && bytes.Length <= 512 * 1024 * 1024 && !string.IsNullOrEmpty(report.SerializedFile),
                "Original-SPI camera requires an exact bounded report archive.");
            var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), "original-spi-camera-preview.bundle", true);
                var members = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Where(index => bundle.file.GetFileName(index) == report.SerializedFile).ToArray();
                Require(members.Length == 1, "Original-SPI camera requires its exact unique report member.");
                var assets = manager.LoadAssetsFileFromBundle(bundle, members[0], false);
                Require(assets.file.Metadata.TypeTreeEnabled, "Original-SPI camera requires embedded type trees.");
                var shader = assets.file.GetAssetsOfType(AssetClassID.Shader).SingleOrDefault(info => info.PathId == report.ShaderPathId);
                Require(shader != null, "Original-SPI camera requires its exact local Shader PathID.");
                var tree = manager.GetBaseField(assets, shader);
                var proof = arrayBoundsRepair
                    ? OriginalSpiCameraPreviewProof.CreateArrayBoundsRepair(tree, report, assets.file.Metadata.UnityVersion)
                    : OriginalSpiCameraPreviewProof.Create(tree, report, assets.file.Metadata.UnityVersion);
                RequireDiagnosticBufferViews(report, originalSpiCamera: proof);
                return read(tree, assets, manager, proof);
            }
            finally { manager.UnloadAll(); }
        }

        internal static PreviewMonoShaderContract[] ReadOriginalSpiCameraPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states)
            => ReadOriginalSpiCameraPasses(bytes, report, states, false);

        internal static PreviewMonoShaderContract[] ReadOriginalSpiCameraPasses(byte[] bytes, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, bool objectInstanced)
            => WithOriginalSpiCameraTree(bytes, report, (tree, assets, manager, proof) =>
            {
                var contract = ReadOriginalSpiCameraContract(tree, report, states, ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), proof, objectInstanced);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                return new[] { contract };
            });

        private static PreviewMonoShaderContract ReadOriginalSpiCameraContract(AssetTypeValueField tree, ShaderConversionReport report,
            IReadOnlyDictionary<string, bool> states, IReadOnlyDictionary<string, int> properties, OriginalSpiCameraPreviewProof proof, bool objectInstanced = false)
        {
            var pass = OriginalSpiNativePass(tree, allowProceduralVariants: !objectInstanced); bool legacy = UsesLegacyKeywordSchema(tree);
            var cohorts = ReadMaterialFeatureCohorts(pass, legacy, objectInstanced: objectInstanced);
            Require(states != null && new HashSet<string>(cohorts.Features, StringComparer.Ordinal).SetEquals(states.Keys)
                && states.TryGetValue("INSTANCING_ON", out bool instanced) && instanced == objectInstanced
                && states.Where(state => IsObjectInstancingSelector(state.Key) && state.Key != "INSTANCING_ON").All(state => !state.Value),
                objectInstanced ? "Original-SPI object-instanced camera requires its complete true target selector domain."
                    : "Original-SPI camera requires every effective non-object-instanced selector.");
            var contract = ReadTree(tree, report, legacy, 0, states, NativeMaterialGroup.AuthoredGroups, originalSpiCamera: proof, originalSpiInstanced: objectInstanced);
            contract.NativeMaterialGlobals = NativeMaterialGroup.AuthoredGroups;
            contract.RetainedNativePropertyTypes = properties;
            contract.NativeAuthoredMaterialGroups = ReadNativeAuthoredMaterialGroupNames(contract, properties);
            Require(IsNativeAuthoredMaterialGroups(contract) && (objectInstanced || PreviewMonoBindings.NativeStaticPrefix(contract))
                && !contract.OriginalSpsView && !contract.Original2021DiagnosticView && contract.Capture == null
                && !contract.TriangleGeometryStage && contract.Tessellation == null && !contract.LegacyParticleArrayDepth
                && !contract.RequiresCurrentCameraArrayDepth && !contract.CurrentBloomFog
                && !contract.RequiresNativeTextureTexelSizeDefaultOwners
                && contract.NativeAuthoredMaterialGroups.Contains("$Globals")
                && contract.Buffers.Where(buffer => !PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name)).All(buffer => contract.RetainsNativeMaterialBuffer(buffer.Name))
                && contract.Textures.All(texture => properties.TryGetValue(texture.Name, out int type) && type == 4
                    && (texture.Dimension == 2 || texture.Dimension == 3 || texture.Dimension == 4)),
                "Original-SPI camera requires complete exposed native Material groups and supported current static inputs.");
            return contract;
        }

        private static void RequireOriginalSpiCameraStoredTypes(AssetTypeValueField owner, IEnumerable<Field> fields,
            IReadOnlyDictionary<string, int> properties)
        {
            var saved = Get(owner, "m_SavedProperties");
            foreach (var field in fields.GroupBy(field => field.Name, StringComparer.Ordinal).Select(group => group.First()))
            {
                if (!properties.TryGetValue(field.Name, out int type)) continue; // Existing generated texture transforms retain their texture owner.
                string expected = type == 0 || type == 1 ? "m_Colors" : "m_Floats";
                var entries = new[] { "m_Colors", "m_Floats", "m_Ints", "m_TexEnvs" }.Where(bank => saved.Children.Any(child => child.FieldName == bank))
                    .SelectMany(bank => Items(saved, bank).Where(entry => Get(entry, "first").AsString == field.Name)
                        .Select(entry => new { Bank = bank, Value = Get(entry, "second") })).ToArray();
                Require(entries.Length <= 1 && entries.All(entry => entry.Bank == expected
                    && (expected == "m_Floats" ? entry.Value.TemplateField.ValueType == AssetValueType.Float && entry.Value.Children.Count == 0
                        : entry.Value.Children.Select(child => child.FieldName).SequenceEqual(new[] { "r", "g", "b", "a" })
                            && entry.Value.Children.All(child => child.TemplateField.ValueType == AssetValueType.Float && child.Children.Count == 0))),
                    "Original-SPI camera stored Material property type disagrees: " + field.Name);
            }
        }

        internal void ValidateOriginalSpiCameraOwner(Material source, Material copy = null)
        {
            if (OriginalSpiCamera == null) return;
            StoredNativeMaterialOwner?.Validate(); NativeMaterialColorCopy?.Validate();
            if (!source || StoredNativeMaterialOwner == null || !NativeMaterialOwner(source).HasValue
                || !(OriginalSpiCamera.UsesArrayBoundsRepair ? StoredShaderHasNoObjectInstancingPrograms && !source.enableInstancing
                    : HasRetainedInstancingCapabilityProfile) || copy && copy.shader != source.shader)
                throw new NotSupportedException("Original-SPI camera lost its exact native Material owner or non-object-instanced selection.");
            if (OriginalSpiCamera.UsesArrayBoundsRepair && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                throw new NotSupportedException("The approved array-bounds camera family requires D3D11 FTZ and constant-buffer semantics.");
            MaterialPassSelection.Validate(source);
            foreach (var buffer in Buffers)
                if (!source.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle))
                    || !StoredNativeMaterialOwner.Original.GetConstantBuffer(buffer.Name).Equals(default(GraphicsBufferHandle)))
                    throw new NotSupportedException("Original-SPI camera cannot replace a source constant-buffer override: " + buffer.Name + ".");
        }
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        private long[] originalSpiCameraOwners;
        private string[] originalSpiCameraFields;
        private bool originalSpiInstancedCamera;
        /// <summary>True only for the separately selected native object-instanced camera producer.</summary>
        public bool RequiresOriginalSpiInstancedCameraOwner => originalSpiInstancedCamera;
        /// <summary>True for the separately replayed original-SPI non-object-instanced controlled camera family.</summary>
        public bool RequiresOriginalSpiCameraOwner => originalSpiCameraOwners != null;
        internal PreviewMaterialPassFamily WithOriginalSpiCameraOwners(long[] owners, IEnumerable<string> fields, bool objectInstanced = false)
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.originalSpiCameraOwners = (long[])owners.Clone(); copy.originalSpiInstancedCamera = objectInstanced; copy.originalSpiCameraFields = fields.Distinct(StringComparer.Ordinal).ToArray();
            return copy;
        }

        /// <summary>Resolves a replayed original-SPI camera family through its exact source-prefab native Material owner.</summary>
        /// <param name="source">Borrowed original Material or the supplied checked _Color-only copy.</param>
        /// <param name="ownerPathId">Exact local Material PathID established by source prefab traversal.</param>
        /// <param name="getter">Owning getter retained with the original content and Material until release.</param>
        /// <param name="colorCopy">Optional existing checked tint witness whose Material equals source.</param>
        /// <returns>A selected pass set retaining complete native material storage and the unchanged source instancing capability.</returns>
        /// <exception cref="ArgumentNullException">The getter is absent.</exception>
        /// <exception cref="InvalidDataException">The source, witness or exact owner disagrees.</exception>
        /// <exception cref="NotSupportedException">The family or effective selector needs an unavailable original instance service.</exception>
        /// <remarks>Call on Unity's creating main thread. Current controlled DrawMesh, paired camera, Mesh, channel and property-block guards
        /// remain required; this method allocates no native resources and supplies no original instance producer.</remarks>
        public PreviewMaterialPassSet ResolveOriginalSpiCamera(Material source, long ownerPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy = null)
        {
            if (!RequiresOriginalSpiCameraOwner || RequiresOriginalSpiInstancedCameraOwner) throw new NotSupportedException("This family requires its exact non-object-instanced camera resolution.");
            if (getter == null) throw new ArgumentNullException(nameof(getter));
            colorCopy?.Validate(); var original = colorCopy?.Original ?? source;
            if (!source || !original || source.shader != original.shader || !originalSpiCameraOwners.Contains(ownerPathId)
                || getter(ownerPathId) != original || colorCopy != null && colorCopy.Material != source)
                throw new InvalidDataException("Original-SPI camera requires its exact stored/native Material owner.");
            return Resolve(source, getter, colorCopy, ownerPathId,
                storedNativeMaterialFields: new PreviewStoredNativeMaterialFields(ownerPathId, originalSpiCameraFields));
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private OriginalSpiCameraMesh originalSpiCameraMesh;

        private sealed class OriginalSpiCameraMesh
        {
            private readonly MeshRenderer renderer;
            internal MeshRenderer Renderer => renderer;
            private readonly MeshFilter filter;
            private readonly Mesh mesh;
            private readonly Material source;
            private readonly int slot, vertices;
            private readonly IndexFormat format;
            private readonly VertexAttributeDescriptor[] attributes;
            private readonly int[] offsets, strides;
            private readonly SubMeshDescriptor[] submeshes;
            internal OriginalSpiCameraMesh(MeshRenderer renderer, Material source, int slot)
            {
                if (!renderer || !source || slot < 0) throw new NotSupportedException("Original-SPI camera requires its controlled static Mesh slot.");
                this.renderer = renderer; this.source = source; this.slot = slot;
                filter = renderer.GetComponent<MeshFilter>(); mesh = filter ? filter.sharedMesh : null;
                if (!mesh) throw new NotSupportedException("Original-SPI camera requires the exact original static Mesh.");
                vertices = mesh.vertexCount; format = mesh.indexFormat; attributes = mesh.GetVertexAttributes();
                offsets = attributes.Select(attribute => mesh.GetVertexAttributeOffset(attribute.attribute)).ToArray();
                strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
                submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
                Validate();
            }
            internal void Validate()
            {
                if (!renderer || !filter || !mesh || renderer.GetComponent<MeshFilter>() != filter || filter.sharedMesh != mesh
                    || renderer.HasPropertyBlock() || renderer.additionalVertexStreams || renderer.enlightenVertexStream || renderer.isPartOfStaticBatch
                    || mesh.vertexCount != vertices || mesh.indexFormat != format || mesh.vertexBufferCount != strides.Length
                    || mesh.subMeshCount != submeshes.Length || !mesh.GetVertexAttributes().SequenceEqual(attributes))
                    throw new NotSupportedException("Original-SPI camera lost its exact static Mesh, channel schema or unoverridden input owner.");
                var materials = renderer.sharedMaterials;
                if (slot >= materials.Length || materials[slot] != source)
                    throw new NotSupportedException("Original-SPI camera lost its exact source Material slot.");
                for (int at = 0; at < attributes.Length; at++)
                    if (mesh.GetVertexAttributeOffset(attributes[at].attribute) != offsets[at]) throw new NotSupportedException("Original-SPI camera Mesh attribute offset changed.");
                for (int at = 0; at < strides.Length; at++)
                    if (mesh.GetVertexBufferStride(at) != strides[at]) throw new NotSupportedException("Original-SPI camera Mesh vertex stride changed.");
                for (int at = 0; at < submeshes.Length; at++)
                {
                    var actual = mesh.GetSubMesh(at); var expected = submeshes[at];
                    if (actual.topology != MeshTopology.Triangles || actual.topology != expected.topology || actual.indexStart != expected.indexStart
                        || actual.indexCount != expected.indexCount || actual.baseVertex != expected.baseVertex || actual.firstVertex != expected.firstVertex
                        || actual.vertexCount != expected.vertexCount || mesh.GetIndexStart(at) != (uint)expected.indexStart
                        || mesh.GetIndexCount(at) != (uint)expected.indexCount || mesh.GetBaseVertex(at) != unchecked((uint)expected.baseVertex))
                        throw new NotSupportedException("Original-SPI camera Mesh submesh or index range changed.");
                }
            }
        }
    }
}
