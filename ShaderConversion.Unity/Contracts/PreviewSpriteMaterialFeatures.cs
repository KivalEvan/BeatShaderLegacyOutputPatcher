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
        internal bool NativeSpriteFeatures;

        /// <summary>Tries an exact native Sprite selector family for renderer fields or lighting-disabled normals.</summary>
        /// <param name="convertedArtifactBytes">Verified converted artifact containing this exact report Shader. Graph-owned renderer fields require the separate graph owner receipt.</param>
        /// <param name="report">Complete metadata-driven conversion report, already associated with the artifact by the caller.</param>
        /// <param name="family">A family resolving exact non-instanced Sprite cohorts, or null outside the supported native input profiles.</param>
        /// <returns>True when the stored selector domain contains a supported exact native Sprite contract.</returns>
        /// <remarks>Resolution requires the original native Material owner and effective keyword state. No geometry, normal or lighting values are created.
        /// Non-Sprite consumers retain the existing default contract; native generated input delivery remains unqualified.</remarks>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">The exact stored metadata or selected layout disagrees.</exception>
        /// <exception cref="NotSupportedException">The artifact requires another parameter or executable schema.</exception>
        public static bool TryReadNativeSpriteMaterialFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family)
            => TryReadNativeSpriteMaterialFeatureFamily(convertedArtifactBytes, report, out family, null);

        internal static bool TryReadNativeSpriteMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (HasNativeSpriteRendererFieldReport(report))
            {
                family = ReadNativeSpriteRendererFieldFamily(bytes, report, snapshot);
                return family != null;
            }
            if (report.MonoToSpi != null || report.RuntimeRequirements.Any(requirement => requirement.Original2021Source != null
                || SelectedOriginalSource(requirement) != null)
                || !report.RuntimeBufferPlans.Any(plan => plan.SourceBufferName == "UnityLighting")
                || !report.StageConversions.Any(stage => stage.Stage == "Vertex" && stage.StereoInstancing)) return false;
            var normals = report.StageConversions.Where(stage => stage.Stage == "Vertex").SelectMany(stage => stage.OriginalInputs)
                .Where(input => input.Semantic == "NORMAL" && input.ConsumedMask != 0).ToArray();
            if (normals.Length == 0 || normals.Any(input => input.SemanticIndex != 0 || input.ComponentType != 3
                || input.ConsumedMask != 7 || input.SignatureMask != 7)) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var subshaders = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
                if (subshaders.Count == 0) return null;
                var passes = Items(subshaders[0], "m_Passes");
                if (passes.Any(pass => Number(pass, "m_Type") != 0)) return null;
                var cameraPasses = passes.Where(pass =>
                {
                    var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    if (modes.Length > 1 || modes.Length == 1 && modes[0].Length != 0
                        && !modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                        && !modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)) return false;
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
                    return new[] { "progVertex", "progFragment" }.All(stage => Items(Get(pass, stage), "m_SubPrograms")
                        .Any(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                            && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")));
                }).ToArray();
                if (cameraPasses.Length != 1 || Number(cameraPasses[0], "m_ProgramMask") != 6
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(cameraPasses[0], stage), "m_SubPrograms").Count != 0)
                    || !HasSpriteFeatureStageShape(cameraPasses[0], legacy, null)) return null;
                var union = ReadTree(tree, report, legacy);
                if (!union.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) || !union.Channels.Contains(1)
                    || union.OriginalSpsView || union.Capture != null || !HasSpriteLightingBuffer(union)) return null;
                var pass = cameraPasses[0];
                var cohorts = ReadMaterialFeatureCohorts(pass, legacy);
                if (cohorts.RetainsInstancing || !cohorts.Features.Contains("LIGHTPROBE_SH") || !cohorts.Features.Contains("VERTEXLIGHT_ON")) return null;
                var eligible = cohorts.States.Where(SpriteLightingDisabled).ToArray();
                if (eligible.Length == 0) return null;
                foreach (var state in eligible)
                {
                    if (!HasSpriteFeatureStageShape(pass, legacy, state)) return null;
                    var contract = ReadTree(tree, report, legacy, union.PassIndex, state);
                    contract.NativeSpriteFeatures = true;
                    if (HasSpriteLightingBuffer(contract) || !PreviewNativeSpriteInputs.HasLayout(contract)) return null;
                }
                var owners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                if (owners.Length == 0) return null;
                return new PreviewMaterialPassFamily(bytes, report, new[] { union.PassIndex }, cohorts.Features, Array.Empty<string>(),
                    snapshot: snapshot, nativeSpriteFeatures: true);
            });
            return family != null;
        }

        private static bool SpriteLightingDisabled(IReadOnlyDictionary<string, bool> states)
            => (!states.TryGetValue("LIGHTPROBE_SH", out bool sh) || !sh) && (!states.TryGetValue("VERTEXLIGHT_ON", out bool vertex) || !vertex);

        // Unsupported producers are a non-match during global capability discovery.
        // Exact name indices, field bounds and report identity remain strict reader errors.
        private static bool HasSpriteFeatureStageShape(AssetTypeValueField pass, bool legacy, IReadOnlyDictionary<string, bool> states)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var selected = new List<AssetTypeValueField>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms").Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)
                    && Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON")).ToArray();
                var domain = new HashSet<string>(records.SelectMany(record => Keywords(record, names, legacy)), StringComparer.Ordinal);
                if (states != null) records = records.Where(record => states.All(state => !domain.Contains(state.Key)
                    || Keywords(record, names, legacy).Contains(state.Key) == state.Value)).ToArray();
                int model = stage == "progVertex" ? 15 : 17;
                if (records.Length == 0 || records.Any(record => Number(record, "m_GpuProgramType") != model && Number(record, "m_GpuProgramType") != model + 1
                    || Items(record, "m_BufferParams").Count != 0 || Items(record, "m_UAVParams").Count != 0
                    || Items(record, "m_ConstantBuffers").Any(buffer => Items(buffer, "m_StructParams").Count != 0))) return false;
                selected.AddRange(records);
            }
            bool needsTypedMaterialGroup = false;
            foreach (var buffer in selected.SelectMany(record => Items(record, "m_ConstantBuffers")))
            {
                string bufferName = Name(buffer, names);
                int bytes = Number(buffer, "m_Size");
                foreach (var field in Items(buffer, "m_MatrixParams"))
                    ReadField(field, names, true, bufferName, bytes, nativeMaterialGroup: NativeMaterialGroup.TypedGlobals);
                foreach (var field in Items(buffer, "m_VectorParams"))
                {
                    var shape = ReadField(field, names, false, bufferName, bytes, nativeMaterialGroup: NativeMaterialGroup.TypedGlobals);
                    if (bufferName == "$Globals" && shape.Type != 0) needsTypedMaterialGroup = true;
                }
            }
            // Valid integer/bool material words need a different provider. Validate their
            // bounds first, then leave discovery without entering the private Sprite reader.
            if (needsTypedMaterialGroup) return false;
            return selected.SelectMany(record => Items(record, "m_ConstantBuffers")).SelectMany(buffer => Items(buffer, "m_MatrixParams"))
                .Any(field => Name(field, names) == "unity_StereoMatrixVP" && Number(field, "m_Type") == 0
                    && Number(field, "m_RowCount") == 4 && Number(field, "m_ArraySize") == 2);
        }

        private static bool HasSpriteLightingBuffer(PreviewMonoShaderContract contract)
            => contract.Buffers.Any(buffer => buffer.Name == "UnityLighting" || contract.Report.RuntimeBufferPlans
                .Any(plan => plan.SourceBufferName == "UnityLighting" && plan.BindingName == buffer.Name));

        internal bool IsNativeSpriteFeatureProfile(Material source)
            => NativeSpriteFeatures && source && MaterialPassSelection != null && MaterialPassSelection.NativeSpriteFeatures
                && MaterialPassSelection.Source == source && SpriteLightingDisabled(MaterialPassSelection.States)
                && NativeMaterialOwner(source).HasValue && (NativeSpriteRendererFields || Channels.Contains(1)
                    && LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))
                && !HasSpriteLightingBuffer(this) && PreviewNativeSpriteInputs.HasLayout(this);

        private static long[] StoredSpriteMaterialOwners(AssetsFileInstance assets, AssetsManager manager, long shaderId)
            => assets.file.GetAssetsOfType(AssetClassID.Material).Where(info =>
            {
                var shader = Get(manager.GetBaseField(assets, info), "m_Shader");
                return Number(shader, "m_FileID") == 0 && Get(shader, "m_PathID").AsLong == shaderId;
            }).Select(info => info.PathId).ToArray();

        internal static PreviewMonoShaderContract[] ReadNativeSpriteMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                if (!SpriteLightingDisabled(states))
                    throw new NotSupportedException("Native Sprite preview requires absent or disabled LIGHTPROBE_SH and VERTEXLIGHT_ON selectors; selected lighting needs its own provider.");
                var contracts = passes.Select(index => ReadTree(tree, report, UsesLegacyKeywordSchema(tree), index, states)).ToArray();
                Require(contracts.Length == 1, "Native Sprite features require one exact camera pass.");
                var defaults = ReadMaterialTextureDefaults(tree, contracts, includeConsumedTextures: true);
                foreach (var contract in contracts)
                {
                    contract.NativeSpriteFeatures = true;
                    if (HasNativeSpriteRendererFieldReport(report)) QualifyNativeSpriteRendererFields(contract);
                    Require(!HasSpriteLightingBuffer(contract) && PreviewNativeSpriteInputs.HasLayout(contract),
                        "Selected Sprite cohort requires an unsupported native input producer.");
                    contract.StoredMaterialOwners = StoredSpriteMaterialOwners(assets, manager, report.ShaderPathId);
                    contract.MaterialTextureDefaults = defaults;
                    foreach (var input in contract.Textures)
                        if (defaults.TryGetValue(input.Name, out var declaration))
                        {
                            input.SerializedPropertyType = declaration.SerializedPropertyType;
                            input.SerializedDefaultDimension = declaration.SerializedDefaultDimension;
                            input.SerializedDefaultName = declaration.SerializedDefaultName;
                        }
                    ReadStoredNullTextureOwners(contract, tree, assets, manager);
                }
                return contracts;
            });

        internal PreviewMonoShaderContract WithNativeSpriteFeatureOwner(Shader shader, long pathId, Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || getMaterial == null) throw new ArgumentNullException();
            if (!NativeSpriteFeatures || StoredMaterialOwners == null || !StoredMaterialOwners.Contains(pathId))
                throw new InvalidDataException("The selected Sprite Material owner is absent from the exact stored report member.");
            var material = getMaterial(pathId) as Material;
            if (!material || material.shader != shader)
                throw new InvalidDataException("The stored Sprite Material does not resolve with the exact report Shader.");
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [material] = pathId };
            return copy;
        }
    }
}
