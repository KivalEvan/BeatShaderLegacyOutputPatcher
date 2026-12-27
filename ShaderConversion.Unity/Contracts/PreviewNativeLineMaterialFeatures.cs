using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewVertexInputLivenessProof.NativeLineEvidence NativeLineCohort;
        internal PreviewStoredNativeMaterialOwner NativeLineMaterialOwner;

        internal PreviewMonoShaderContract WithNativeLineFeatureOwner(Shader shader, Material original, long pathId,
            Func<long, UnityEngine.Object> getMaterial)
        {
            if (!shader || !original || getMaterial == null) throw new ArgumentNullException();
            if (NativeLineCohort?.Matches(this) != true || !PreviewNativeLineInputs.HasLayout(this)
                || StoredMaterialOwners == null || !StoredMaterialOwners.Contains(pathId))
                throw new System.IO.InvalidDataException("Native line default ownership requires its exact selected stored Material and compiled line contract.");
            var owner = new PreviewStoredNativeMaterialOwner(original, shader, getMaterial,
                new PreviewStoredNativeMaterialFields(pathId, Textures.Select(input => input.Name)));
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.nativeMaterialOwners = new Dictionary<Material, long> { [original] = pathId };
            copy.NativeLineMaterialOwner = owner;
            return copy;
        }

        /// <summary>Reads an explicit typed-MONO Material feature family used by stored native line renderers.</summary>
        /// <param name="bytes">Converted artifact containing the exact report Shader, source Materials and line owners.</param>
        /// <param name="report">Complete typed native-field MONO report for that Shader object.</param>
        /// <param name="family">The explicit family, or null outside this profile.</param>
        /// <returns>True when at least one complete stored camera cohort has proved native line inputs.</returns>
        /// <remarks>Resolve selects native Material/global keywords. Unsupported retained cohorts still reject native line admission.
        /// Positions, homogeneous position delivery, colors and UV0 remain engine generated; no replacement mesh or vertex attribute is fabricated.</remarks>
        /// <exception cref="ArgumentNullException">The artifact or report is null.</exception>
        /// <exception cref="System.IO.InvalidDataException">Exact stored ownership or selected metadata disagrees.</exception>
        public static bool TryReadNativeLineMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report, out PreviewMaterialPassFamily family)
            => TryReadNativeLineMaterialFeatureFamily(bytes, report, out family, null);

        internal static bool TryReadNativeLineMaterialFeatureFamily(byte[] bytes, ShaderConversionReport report,
            out PreviewMaterialPassFamily family, PreviewMaterialArtifactSnapshot snapshot)
        {
            if (bytes == null || report == null) throw new ArgumentNullException();
            family = null;
            if (report.MonoToSpi != null || !report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoSameEyeNativeFields")
                || report.RuntimeRequirements.Any(requirement => SelectedOriginalSource(requirement) != null || requirement.NativeMonoCohort != null)) return false;
            family = WithMaterialTree(bytes, report, (tree, assets, manager) =>
            {
                bool legacy = UsesLegacyKeywordSchema(tree);
                var parsed = Get(tree, "m_ParsedForm"); var subs = Items(parsed, "m_SubShaders");
                if (legacy || subs.Count == 0) return null;
                var passes = Items(subs[0], "m_Passes");
                var viewers = passes.Select((pass, index) => new { pass, index }).Where(candidate => Number(candidate.pass, "m_Type") == 0
                    && IsNativeLineCameraMode(candidate.pass)).ToArray();
                if (viewers.Length != 1) return null;
                var viewer = viewers[0];
                if (Number(viewer.pass, "m_ProgramMask") != 6 || Get(viewer.pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain" }.Any(stage => Items(Get(viewer.pass, stage), "m_SubPrograms").Count != 0)) return null;
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => new { info.PathId, Tree = manager.GetBaseField(assets, info) })
                    .Where(owner => Number(Get(owner.Tree, "m_Shader"), "m_FileID") == 0 && Get(Get(owner.Tree, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                var ownerIds = new HashSet<long>(owners.Select(owner => owner.PathId));
                bool storedLineOwner = assets.file.GetAssetsOfType(AssetClassID.LineRenderer).Select(info => manager.GetBaseField(assets, info))
                    .Any(line => Items(line, "m_Materials").Any(material => Number(material, "m_FileID") == 0 && ownerIds.Contains(Get(material, "m_PathID").AsLong)));
                if (!storedLineOwner) return null;
                var cohorts = ReadMaterialFeatureCohorts(viewer.pass, legacy);
                if (cohorts.RetainsInstancing) return null;
                var properties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props").Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                var unexposed = new HashSet<string>(StringComparer.Ordinal); bool hasLineCohort = false;
                foreach (var states in cohorts.States)
                {
                    var contract = ReadTree(tree, report, legacy, viewer.index, states, nativeLineCohort: true, nativeLineSourceVersion: assets.file.Metadata.UnityVersion);
                    hasLineCohort |= PreviewNativeLineInputs.HasLayout(contract);
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name).Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!properties.Contains(name)) unexposed.Add(name);
                }
                if (!hasLineCohort) return null;
                Require(owners.Length != 0 && HasNoNonModifiableTextures(tree), "Native line cohorts require exact local stored Material owners without immutable overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner.Tree, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved, bank)) Require(!unexposed.Contains(Get(entry, "first").AsString), "An unexposed native line input has a saved authored value: " + Get(entry, "first").AsString);
                }
                return new PreviewMaterialPassFamily(bytes, report, new[] { viewer.index }, cohorts.Features, unexposed.ToArray(),
                    singlePassNativeInputs: true, snapshot: snapshot, nativeLineFeatures: true);
            });
            return family != null;
        }

        private static bool IsNativeLineCameraMode(AssetTypeValueField pass)
        {
            var modes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags").Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Get(tag, "second").AsString).ToArray();
            return modes.Length == 0 || modes.Length == 1 && (modes[0].Length == 0 || modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || modes[0].Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase));
        }

        internal static PreviewMonoShaderContract[] ReadNativeLineMaterialPasses(byte[] bytes, ShaderConversionReport report,
            int[] passes, IReadOnlyDictionary<string, bool> states)
            => WithMaterialTree(bytes, report, (tree, assets, manager) => passes.Select(index =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[index];
                Require(states != null && ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree)).Features.All(states.ContainsKey),
                    "Native line selection requires every effective feature state from its exact source domain.");
                var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), index, states, nativeLineCohort: true, nativeLineSourceVersion: assets.file.Metadata.UnityVersion);
                ReadNativeLineTextureDefaults(contract, tree, assets, manager);
                return contract;
            }).ToArray());
    }
}
