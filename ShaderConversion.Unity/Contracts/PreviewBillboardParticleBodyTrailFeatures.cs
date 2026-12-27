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
        private Material billboardCameraCompanionSource;
        private Shader billboardCameraCompanionShader;
        internal PreviewMonoShaderContract BillboardCameraCompanionDefault;

        /// <summary>True for a complete non-instanced ForwardBase companion of an explicitly owned native Billboard body/trail pair.</summary>
        /// <remarks>This metadata certificate supplies no renderer ownership, stream, depth or capture producer. Both active slots still require one complete native scheduling handoff.</remarks>
        public bool HasNativeBillboardBodyTrailCompanionProfile => NativeScheduling == null
            && (NativeBillboardBodyTrailFamily && MaterialPassSelection != null
                && StoredShaderHasNoObjectInstancingPrograms && PrimaryPassCount == 1
                && LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                && !Textures.Any(input => input.Name == "_CameraDepthTexture")
                && PreviewNativeParticleProfiles.BillboardBodyTrail(this)
                || !ReferenceEquals(billboardCameraCompanionSource, null)
                    && PreviewNativeParticleProfiles.BillboardCameraCompanion(this));

        /// <summary>Associates an existing exact camera-pass contract with one original Material in a complete native Billboard body/trail owner.</summary>
        /// <param name="source">Borrowed original Material whose Shader/report association the caller established.</param>
        /// <param name="contract">Unchanged selected camera contract, including its existing selector and input owners.</param>
        /// <returns>A separate pass set; the original default and every other source consumer retain their contracts.</returns>
        /// <exception cref="NotSupportedException">The selected pass needs capture, depth, native groups, object instancing or unsupported particle inputs.</exception>
        /// <remarks>Other authored passes remain stored and are not granted a new scheduling route. This association supplies no
        /// whole-Shader absence proof for object instancing. Registration still requires the exact paired renderer and source streams.</remarks>
        public static PreviewMaterialPassSet CreateBillboardBodyTrailCameraCompanion(Material source, PreviewMonoShaderContract contract)
        {
            if (!source || contract == null || !PreviewNativeParticleProfiles.BillboardCameraCompanion(contract)
                || source.enableInstancing && !contract.StoredShaderHasNoObjectInstancingPrograms)
                throw new NotSupportedException("A native Billboard companion requires its exact non-instanced ForwardBase camera contract and original Material.");
            contract.MaterialPassSelection?.Validate(source);
            var copy = (PreviewMonoShaderContract)contract.MemberwiseClone();
            copy.billboardCameraCompanionSource = source;
            copy.billboardCameraCompanionShader = source.shader;
            copy.BillboardCameraCompanionDefault = contract;
            return new PreviewMaterialPassSet(source, new[] { copy });
        }

        /// <summary>Retains one existing exact selected camera-pass set as a companion of a complete native Billboard owner.</summary>
        /// <param name="passes">Borrowed source and complete selected camera contracts; exactly one ForwardBase pass is required.</param>
        /// <returns>A source-bound companion copy preserving the existing selection and all inputs.</returns>
        /// <exception cref="NotSupportedException">The pass set is incomplete or has more than one selected camera pass.</exception>
        public static PreviewMaterialPassSet CreateBillboardBodyTrailCameraCompanion(PreviewMaterialPassSet passes)
        {
            if (passes == null || passes.Contracts.Length != 1)
                throw new NotSupportedException("A native Billboard camera companion requires one complete selected ForwardBase pass.");
            return CreateBillboardBodyTrailCameraCompanion(passes.Source, passes.Contracts[0]);
        }

        internal bool MatchesBillboardCameraCompanion(Material source)
            => HasNativeBillboardBodyTrailCompanionProfile && source
                && billboardCameraCompanionSource == source && billboardCameraCompanionShader == source.shader;

        internal bool IsSelectedBillboardCameraCompanion => !ReferenceEquals(billboardCameraCompanionSource, null);

        /// <summary>Reads a complete, selector-aware single-pass profile for an explicitly owned Billboard body-and-trail particle route.</summary>
        /// <param name="convertedArtifactBytes">The exact converted archive containing the report member.</param>
        /// <param name="report">The exact source Shader report. Every compiled non-instanced SPI feature cohort is inspected.</param>
        /// <returns>A family that selects the original Material's effective feature state without replacing its inputs.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="InvalidDataException">The Shader has missing or inconsistent source associations, selectors, owners, or inputs.</exception>
        /// <exception cref="NotSupportedException">The Shader is not one ordinary untagged pass with a supported native particle draw profile.</exception>
        /// <remarks>This reader grants no particle registration by itself. Registration separately requires the exact Billboard renderer,
        /// enabled trail module, both active Material slots, source streams, complete shared-Shader closure, and the explicit body-and-trail handoff.
        /// Original-MONO depth is eligible only through the separately proved complete current-camera SPI feature family and its existing depth owners.</remarks>
        public static PreviewMaterialPassFamily ReadBillboardParticleBodyTrailFeatureFamily(byte[] convertedArtifactBytes, ShaderConversionReport report)
            => ReadBillboardParticleBodyTrailFeatureFamily(convertedArtifactBytes, report, null);

        internal static PreviewMaterialPassFamily ReadBillboardParticleBodyTrailFeatureFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot)
            => ReadBillboardParticleBodyTrailFamily(convertedArtifactBytes, report, snapshot, false);

        /// <summary>Reads the complete selector family of an authored ForwardBase companion in an owned native Billboard body/trail pair.</summary>
        /// <param name="convertedArtifactBytes">Exact converted artifact containing the Shader and its local Material owners.</param>
        /// <param name="report">Complete source report with no object-instancing executable or extra authored pass.</param>
        /// <returns>A family resolved with <see cref="PreviewMaterialPassFamily.ResolveNativeBillboardBodyTrail"/> before registration.</returns>
        /// <exception cref="ArgumentNullException">An input is null.</exception>
        /// <exception cref="NotSupportedException">The source is not a single ForwardBase companion with supported native inputs.</exception>
        /// <exception cref="InvalidDataException">Program associations or stored input ownership disagree.</exception>
        /// <remarks>This supplies no private scheduling tag, capture or depth producer. The other active slot must hold its exact Billboard scheduling receipt.</remarks>
        public static PreviewMaterialPassFamily ReadBillboardParticleBodyTrailCompanionFeatureFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report)
            => ReadBillboardParticleBodyTrailFamily(convertedArtifactBytes, report, null, true);

        private static PreviewMaterialPassFamily ReadBillboardParticleBodyTrailFamily(byte[] convertedArtifactBytes,
            ShaderConversionReport report, PreviewMaterialArtifactSnapshot snapshot, bool forwardBaseCompanion)
        {
            if (convertedArtifactBytes == null || report == null) throw new ArgumentNullException();
            bool currentSpiMonoDepth = !forwardBaseCompanion
                && TryReadCurrentSpiMonoDepthFeatureFamily(convertedArtifactBytes, report, out _);
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                var parsed = Get(tree, "m_ParsedForm");
                var subshaders = Items(parsed, "m_SubShaders");
                RequireSupported(subshaders.Count == 1, "Billboard body-and-trail scheduling requires one authored primary subshader.");
                var passes = Items(subshaders[0], "m_Passes");
                RequireSupported(passes.Count == 1, "Billboard body-and-trail scheduling requires one authored primary pass.");
                var pass = passes[0];
                var lightModes = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .Select(tag => Get(tag, "second").AsString).ToArray();
                RequireSupported(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && (forwardBaseCompanion ? lightModes.Length == 1
                        && lightModes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) : lightModes.Length == 0)
                    && (!ReadSerializationSchema(tree).HasProceduralFlag || !Get(pass, "m_HasProceduralInstancingVariant").AsBool)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                        .All(stage => !pass.Children.Any(child => child.FieldName == stage)
                            || Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Billboard body-and-trail scheduling requires one untagged or ForwardBase ordinary vertex/fragment pass without instancing or extra stages.");
                Require(report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount
                    && report.StageConversions.Count == report.OutputProgramCount - report.OriginalProgramCount,
                    "Billboard body-and-trail scheduling requires a complete report-to-program association.");
                RequireSupported(HasNoObjectInstancingProgramsForBillboardBodyTrail(tree, report),
                    "Billboard body-and-trail scheduling requires complete source associations and no object-instancing executable.");

                var cohorts = ReadMaterialFeatureCohorts(pass, UsesLegacyKeywordSchema(tree));
                var declared = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props")
                    .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
                var unexposed = new HashSet<string>(StringComparer.Ordinal);
                bool arrayDepth = false;
                foreach (var states in cohorts.States)
                {
                    var contract = currentSpiMonoDepth
                        ? ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, states)
                        : ReadTree(tree, report, UsesLegacyKeywordSchema(tree), 0, states);
                    RequireSupported(contract.HasNonInstancedViewer && PreviewNativeParticleProfiles.BillboardBodyTrail(contract),
                        "Every selected Billboard body-and-trail SPI cohort must retain its exact particle draw and input contract.");
                    RequireSupported(lightModes.Length == 0 || !contract.Textures.Any(input => input.Name == "_CameraDepthTexture"),
                        "A ForwardBase Billboard companion has no private array-depth declaration or qualified depth producer.");
                    if (contract.LegacyParticleArrayDepth)
                        ReadLegacyArrayDepthOwners(contract, tree, assets, manager);
                    arrayDepth |= contract.UsesLegacyParticleArrayDepthLayout;
                    foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields).Select(field => field.Name)
                        .Concat(contract.Textures.Select(texture => texture.Name)))
                        if (!declared.Contains(name)) unexposed.Add(name);
                }

                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                    .Where(material => Number(Get(material, "m_Shader"), "m_FileID") == 0
                        && Get(Get(material, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                RequireSupported(owners.Length != 0 && HasNoNonModifiableTextures(tree),
                    "Billboard body-and-trail feature selection requires exact local Material owners without immutable texture overrides.");
                foreach (var owner in owners)
                {
                    var saved = Get(owner, "m_SavedProperties");
                    foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                        .Where(name => saved.Children.Any(child => child.FieldName == name)))
                        foreach (var entry in Items(saved, bank))
                            RequireSupported(!unexposed.Contains(Get(entry, "first").AsString),
                                "A selected Billboard body-and-trail cohort has a saved value for an unexposed input: " + Get(entry, "first").AsString);
                }

                return new PreviewMaterialPassFamily(convertedArtifactBytes, report, new[] { 0 }, cohorts.Features,
                    unexposed.ToArray(), singlePassNativeInputs: currentSpiMonoDepth, snapshot: snapshot, nativeBillboardBodyTrail: true,
                    nativeBillboardBodyTrailArrayDepth: arrayDepth,
                    retainOriginalInstancingCapability: false);
            });
        }

        internal static PreviewMonoShaderContract[] ReadBillboardParticleBodyTrailPasses(byte[] convertedArtifactBytes,
            ShaderConversionReport report, IReadOnlyDictionary<string, bool> selectedStates)
        {
            if (convertedArtifactBytes == null || report == null || selectedStates == null) throw new ArgumentNullException();
            bool currentSpiMonoDepth = TryReadCurrentSpiMonoDepthFeatureFamily(convertedArtifactBytes, report, out _);
            return WithMaterialTree(convertedArtifactBytes, report, (tree, assets, manager) =>
            {
                var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                var contract = currentSpiMonoDepth
                    ? ReadCurrentMonoSpiDepthTree(tree, pass, report, assets, manager, selectedStates)
                    : ReadTree(tree, report, UsesLegacyKeywordSchema(tree), 0, selectedStates);
                RequireSupported(contract.HasNonInstancedViewer && PreviewNativeParticleProfiles.BillboardBodyTrail(contract),
                    "The selected Billboard body-and-trail feature cohort no longer has its exact native input profile.");
                RequireSupported(HasNoObjectInstancingProgramsForBillboardBodyTrail(tree, report),
                    "The selected Billboard body-and-trail Shader contains an object-instancing executable or incomplete source association.");
                contract.StoredShaderHasNoObjectInstancingPrograms = true;
                contract.NativeBillboardBodyTrailFamily = true;
                return new[] { contract };
            });
        }

        private static void RequireSupported(bool value, string message)
        {
            if (!value) throw new NotSupportedException(message);
        }
    }
}
