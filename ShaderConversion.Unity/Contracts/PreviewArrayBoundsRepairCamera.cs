using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        /// <summary>Tries the separately approved bounded Float3[2] camera lookup on its complete original static source family.</summary>
        /// <param name="bytes">Converted artifact retaining every original program, Material and parameter.</param>
        /// <param name="report">Exact report containing the explicit array-bounds repair and complete source replay data.</param>
        /// <param name="family">Exact-owner current-camera family, or null when the report has no repair.</param>
        /// <returns>True only after complete original/derived source, no-object-instancing, native group and stored-owner checks.</returns>
        /// <remarks>Outside-element selectors intentionally return zero, including negative-NaN wrap reads. No original appearance
        /// equivalence is claimed. Rendering requires the controlled paired-eye D3D11 static Mesh slot. The whole Float32 material
        /// group retains native storage; current global textures retain their actual binding or native absence. No global values,
        /// replacement resources, geometry or scene settings are created. Keep the report/artifact unchanged through release.</remarks>
        /// <exception cref="ArgumentNullException">An input is absent.</exception>
        /// <exception cref="InvalidDataException">Eligible source, report or exact stored ownership disagrees.</exception>
        /// <exception cref="NotSupportedException">Another topology, field, selector or provider is required.</exception>
        public static bool TryReadArrayBoundsRepairCameraFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family) => TryReadArrayBoundsRepairCameraFamily(bytes, report, out family, null);

        internal static bool TryReadArrayBoundsRepairCameraFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (!report.RuntimeRequirements.Any(requirement => requirement.OriginalSpiSource?.ArrayBoundsRepair != null)) return false;
            family = WithOriginalSpiCameraTree(bytes, report, (tree, assets, manager, proof) =>
            {
                var pass = OriginalSpiNativePass(tree); bool legacy = UsesLegacyKeywordSchema(tree);
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                Require(!cohorts.RetainsInstancing && !cohorts.Features.Any(IsObjectInstancingSelector),
                    "Bounded camera repair requires a complete no-object-instancing source domain");
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                Require(properties.All(property => property.Value >= 0 && property.Value <= 4), "Unsupported native property declaration");
                var contracts = cohorts.States.Select(states => ReadArrayBoundsRepairCameraContract(tree, report, states, properties, proof)).ToArray();
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new {
                    info.PathId, Tree = manager.GetBaseField(assets, info) }).Where(owner =>
                        Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0, "Bounded camera repair requires exact local stored Material owners");
                var nativeFields = contracts.SelectMany(contract => contract.Buffers.Single(buffer => buffer.Name == "$Globals").Fields).ToArray();
                foreach (var owner in owners) RequireOriginalSpiCameraStoredTypes(owner.Tree, nativeFields, properties);
                var current = new HashSet<string>(contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name != "$Globals")
                    .SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                    .Where(name => !properties.ContainsKey(name)), StringComparer.Ordinal);
                Require(contracts.SelectMany(contract => contract.Buffers.Where(buffer => buffer.Name != "$Globals")
                    .SelectMany(buffer => buffer.Fields)).All(field => !properties.ContainsKey(field.Name)),
                    "Current camera/object fields cannot replace authored Material properties");
                RequireStoredUnexposedInputAbsence(owners.Select(owner => owner.Tree).ToArray(), current);
                return new PreviewMaterialPassFamily(bytes, report, new[] { 0 }, cohorts.Features, current.ToArray(),
                    nativeMaterialGlobals: NativeMaterialGroup.TypedGlobals, nativePropertyTypes: properties, snapshot: snapshot)
                    .WithOriginalSpiCameraOwners(owners.Select(owner => owner.PathId).ToArray(), nativeFields.Select(field => field.Name))
                    .WithArrayBoundsRepairCameraFamily();
            }, arrayBoundsRepair: true);
            return true;
        }

        private static PreviewMonoShaderContract ReadArrayBoundsRepairCameraContract(AssetTypeValueField tree,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> states,
            IReadOnlyDictionary<string, int> properties, OriginalSpiCameraPreviewProof proof)
        {
            Require(proof.UsesArrayBoundsRepair && states != null && !states.Keys.Any(IsObjectInstancingSelector),
                "Bounded camera repair requires its explicit source proof and complete non-object selector domain");
            var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), 0, states,
                NativeMaterialGroup.TypedGlobals, originalSpiCamera: proof);
            contract.NativeMaterialGlobals = NativeMaterialGroup.TypedGlobals;
            contract.RetainedNativePropertyTypes = properties;
            // The ordinary MONO absence proof requires one derivative per original and
            // forbids every InstanceID read. This separate source family retains MONO
            // records and the replayed SPI physical-eye input, but no object selectors.
            contract.StoredShaderHasNoObjectInstancingPrograms = HasArrayBoundsRepairNoObjectDomain(tree, report, proof);
            Require(contract.StoredShaderHasNoObjectInstancingPrograms && IsNativeTypedGlobals(contract)
                && PreviewMonoBindings.NativeStaticPrefix(contract) && !contract.OriginalSpsView
                && !contract.Original2021DiagnosticView && contract.Capture == null && contract.NativeScheduling == null
                && !contract.TriangleGeometryStage && contract.Tessellation == null && !contract.RequiresCurrentCameraArrayDepth
                && !contract.CurrentBloomFog && !contract.RequiresNativeGlobalArrayProvider,
                "Bounded camera repair requires its complete ordinary static current-input profile: noObjectDomain="
                    + contract.StoredShaderHasNoObjectInstancingPrograms + ", nativeTypedGlobals=" + IsNativeTypedGlobals(contract)
                    + ", nativeStaticPrefix=" + PreviewMonoBindings.NativeStaticPrefix(contract)
                    + ", originalSpsView=" + contract.OriginalSpsView + ", original2021View=" + contract.Original2021DiagnosticView
                    + ", capture=" + (contract.Capture != null) + ", nativeScheduling=" + (contract.NativeScheduling != null)
                    + ", geometry=" + contract.TriangleGeometryStage + ", tessellation=" + (contract.Tessellation != null)
                    + ", cameraArrayDepth=" + contract.RequiresCurrentCameraArrayDepth + ", bloomFog=" + contract.CurrentBloomFog
                    + ", nativeGlobalArrays=" + contract.RequiresNativeGlobalArrayProvider);
            var globals = contract.Buffers.Single(buffer => buffer.Name == "$Globals");
            Require(globals.Fields.All(field => field.Type == 0 && field.Rows == 0 && field.Count == 1 && field.ArraySize == 0
                && !field.Name.StartsWith("unity_", StringComparison.Ordinal) && !PreviewMonoBindings.IsCurrentInput(field.Name, true)),
                "Bounded camera repair retains complete native Float32 scalar/vector Material storage only");
            var buffers = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null)
                .SelectMany(requirement => requirement.OriginalSpiSource.Buffers).Where(buffer => buffer.Layout.SourceBufferName == "$Globals")
                .Select(buffer => buffer.Layout).ToArray();
            Require(globals.Fields.All(field => buffers.Any(buffer => buffer.ByteSize == globals.Bytes
                && buffer.Members.Any(member => SameNativeField(member.Parameter, field)))),
                "Bounded camera repair native group lacks an exact original typed field association");
            Require(contract.Textures.All(texture => texture.Dimension == 2
                && (!properties.TryGetValue(texture.Name, out int type) || type == 4)),
                "Bounded camera repair requires exact authored or current-global Texture2D resources");
            return contract;
        }

        private static bool HasArrayBoundsRepairNoObjectDomain(AssetTypeValueField tree, ShaderConversionReport report,
            OriginalSpiCameraPreviewProof proof)
        {
            if (!proof.UsesArrayBoundsRepair || report.RuntimeRequirements.Any(requirement => requirement.ObjectInstancing != null
                || requirement.InstanceStage != null || requirement.OriginalInstanceSource != null || requirement.OriginalMonoInstanceBank != null
                || requirement.Kind.StartsWith("OriginalProceduralParticle", StringComparison.Ordinal)))
                return false;
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null)
                .Select(requirement => requirement.OriginalSpiSource).ToArray();
            if (sources.Length == 0 || sources.Length != report.StageConversions.Count
                || sources.Length != report.OutputProgramCount - report.OriginalProgramCount
                || sources.Any(source => !source.Plan.Stereo || source.Plan.BaseBuffer.HasValue
                    || source.Plan.StructuredBufferRegister.HasValue || source.Plan.Buffers.Any(buffer => buffer.ElementStrideRows != 0)))
                return false;
            var pass = OriginalSpiNativePass(tree);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree), hasStereo = false;
            var blobs = new HashSet<int>();
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                if (!pass.Children.Any(child => child.FieldName == stage)) continue;
                var records = Items(Get(pass, stage), "m_SubPrograms");
                if (stage == "progVertex" || stage == "progFragment" ? records.Count == 0 : records.Count != 0) return false;
                foreach (var record in records)
                {
                    var keywords = Keywords(record, names, legacy);
                    if (keywords.Any(IsObjectInstancingSelector)) return false;
                    hasStereo |= keywords.Contains("STEREO_INSTANCING_ON");
                    int index = Number(record, "m_BlobIndex");
                    if (index < 0 || index >= report.OutputProgramCount) return false;
                    blobs.Add(index);
                }
            }
            return blobs.SetEquals(Enumerable.Range(0, report.OutputProgramCount)) && hasStereo;
        }

        internal static PreviewMonoShaderContract[] ReadArrayBoundsRepairCameraPasses(byte[] bytes,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> states)
            => WithOriginalSpiCameraTree(bytes, report, (tree, assets, manager, proof) =>
            {
                var contract = ReadArrayBoundsRepairCameraContract(tree, report, states,
                    ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm")), proof);
                contract.MaterialTextureDefaults = ReadMaterialTextureDefaults(tree, new[] { contract });
                return new[] { contract };
            }, arrayBoundsRepair: true);
    }

    public sealed partial class PreviewMaterialPassFamily
    {
        internal bool UsesArrayBoundsRepairCameraFamily { get; private set; }
        internal PreviewMaterialPassFamily WithArrayBoundsRepairCameraFamily()
        {
            var copy = (PreviewMaterialPassFamily)MemberwiseClone(); copy.UsesArrayBoundsRepairCameraFamily = true; return copy;
        }
    }
}
