using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal OptionalAudioTexturePolicy OptionalAudioPolicy;

        /// <summary>Clones an exactly owner-associated controlled contract with the policy's optional-input choice.</summary>
        /// <remarks>Call after WithNativeMaterialOwners and, for compatible fallback, WithOptionalAudioTextureProperty.
        /// Other cold preparation choices are not reapplied.
        /// This explicit degradation neither fulfills original producer requirements nor admits a Core root.</remarks>
        public PreviewMonoShaderContract WithOptionalInputPolicy(PreparedShaderInputPolicy policy)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            if (policy.OptionalAudioTexture == OptionalAudioTexturePolicy.InactiveAudioLinkFallback)
            {
                if (!RequiresOptionalNativeGlobalTextureOwners || optionalGlobalTextureOwners == null || optionalGlobalTextureOwners.Count == 0)
                    throw new NotSupportedException("Optional AudioLink fallback requires exact stored/native Material owner association.");
                if (NamedGlobalTextureProperty?.IsOptionalAudio != true || !NamedGlobalTexturePropertyShader)
                    throw new NotSupportedException("Optional AudioLink fallback requires its cold private texture-property projection and exact native association before registration.");
                foreach (var input in Textures.Where(value => value.OptionalNativeGlobal))
                    if (input.Name != "_AudioTexture" || input.Dimension != 2 || input.OptionalAudioFloatTexture == null
                        || !ReferenceEquals(input.OptionalAudioFloatTexture.Report, Report))
                        throw new NotSupportedException("Optional AudioLink fallback lacks its exact added Float32 resource proof: "
                            + input.OptionalAudioFloatTextureRejection);
            }
            var copy = (PreviewMonoShaderContract)MemberwiseClone();
            copy.OptionalAudioPolicy = policy.OptionalAudioTexture;
            return copy;
        }

        internal static bool CanExposeOptionalAudioTextureProperty(PreviewMonoShaderContract value)
            => value != null && value.RequiresOptionalNativeGlobalTextureOwners && value.PrimaryPassCount == 1
                && value.AuthoredSubshaderPassCounts != null && value.AuthoredSubshaderPassCounts.SequenceEqual(new[] { 1 })
                && value.SerializedPassTypes != null && value.SerializedPassTypes.SequenceEqual(new[] { 0 })
                && value.HasNonInstancedViewer && value.Capture == null && value.NamedGlobalCameraInputs == null
                && value.NativeDepthProperty == null && value.VertexBloomProperty == null
                && value.NativeScheduling == null && value.NativeVariantSelection == null && value.ParticleRole == null
                && value.SubshaderIdentity == null && value.ConsumerSubshaderOwnership == null
                && !value.OriginalSpsView && !value.Original2021DiagnosticView
                && value.Textures.Where(input => input.OptionalNativeGlobal).All(input => input.Name == "_AudioTexture"
                    && input.Dimension == 2 && input.OptionalAudioFloatTexture != null
                    && ReferenceEquals(input.OptionalAudioFloatTexture.Report, value.Report));

        internal static T WithOptionalAudioPropertyTree<T>(byte[] bytes, ShaderConversionReport report,
            Func<AssetTypeValueField, AssetsTools.NET.Extra.AssetsFileInstance, AssetsTools.NET.Extra.AssetsManager, PreviewMonoShaderContract[], T> read)
        {
            var contract = Read(bytes, report);
            Require(CanExposeOptionalAudioTextureProperty(contract), "Optional AudioLink property requires its exact sole-camera Float32 source and stored absence proof.");
            return WithMaterialTree(bytes, report, (tree, assets, manager) => read(tree, assets, manager, new[] { contract }));
        }

        /// <summary>Associates the cold private AudioLink property with exact source/private objects and the stored Material owner.</summary>
        /// <remarks>Call after WithNativeMaterialOwners and before WithOptionalInputPolicy. Source objects remain unchanged.</remarks>
        public PreviewMonoShaderContract WithOptionalAudioTextureProperty(PreviewNamedGlobalTexturePropertyReceipt receipt,
            byte[] originalConvertedArtifact, UnityEngine.Material source, UnityEngine.Shader derived, long materialPathId,
            Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy = null)
        {
            if (receipt?.IsOptionalAudio != true) throw new ArgumentException("An exact optional AudioLink property receipt is required.", nameof(receipt));
            return WithNamedGlobalTextureProperty(receipt, originalConvertedArtifact, source, derived, materialPathId, getter, colorCopy);
        }

        private static OptionalAudioFloatTextureProof ReadOptionalAudioFloatTexture(AssetTypeValueField tree,
            PreviewMonoShaderContract contract, TextureInput input, string version)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            var programs = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false).TargetPrograms.ToArray();
            Require(programs.Length == contract.Report.OutputProgramCount, "Optional texture program table differs from its report");
            var pass = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[contract.PassIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            bool legacy = !schema.HasLocalKeywordArrays && !schema.IsPlayer;
            var hashes = new List<string>();
            bool supportsInactiveTexture = true, hasMono = false;
            foreach (string stage in new[] { "progVertex", "progFragment" })
            foreach (var record in Items(Get(pass, stage), "m_SubPrograms").Where(record =>
                Keywords(record, names, legacy).Contains(SupportContract.Keyword)))
            {
                bool stereo = Keywords(record, names, legacy).Contains("STEREO_INSTANCING_ON");
                var textures = Items(record, "m_TextureParams").Where(texture => names[Number(texture, "m_NameIndex")] == input.Name).ToArray();
                if (textures.Length == 0) continue;
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 2 && !Get(textures[0], "m_MultiSampled").AsBool,
                    "Optional texture metadata requires one non-MS Texture2D");
                int index = checked((int)Number(record, "m_BlobIndex"));
                Require(index >= contract.Report.OriginalProgramCount && index < programs.Length,
                    "Optional texture must belong to an added compatibility program");
                var envelope = ShaderMetadataAccess.ParseProgram(programs[index]);
                string hash = PreviewCameraCaptureArtifact.Hash(envelope.Dxbc);
                string kind = stage == "progVertex" ? "Vertex" : "Fragment";
                bool reported = contract.Report.StageConversions.Any(value => value.Stage == kind
                    && value.StereoInstancing == stereo && value.OutputProgramSha256 == hash);
                if (stereo)
                {
                    Require(reported, "Optional texture program differs from its converted-stage report");
                    supportsInactiveTexture &= D3D11OptionalFloatTexture.SupportsInactiveAudioLink(envelope.Dxbc, stage == "progVertex" ? 1 : 0,
                        checked((int)Number(textures[0], "m_Index")));
                    hashes.Add(hash);
                }
                else
                {
                    // The diagnostic policy only needs SPI. Ordinary camera sets also execute MONO.
                    hasMono = true;
                    try
                    {
                        supportsInactiveTexture &= reported && D3D11OptionalFloatTexture.SupportsInactiveAudioLink(envelope.Dxbc, stage == "progVertex" ? 1 : 0,
                            checked((int)Number(textures[0], "m_Index")));
                    }
                    catch (NotSupportedException) { supportsInactiveTexture = false; }
                }
            }
            Require(hashes.Count != 0, "Optional texture has no complete added program association");
            return new OptionalAudioFloatTextureProof(contract.Report, hashes, hasMono && supportsInactiveTexture);
        }
    }

    internal sealed class OptionalAudioFloatTextureProof
    {
        internal readonly ShaderConversionReport Report;
        internal readonly IReadOnlyList<string> ProgramSha256;
        internal readonly bool SupportsInactiveTextureInBothModes;
        internal OptionalAudioFloatTextureProof(ShaderConversionReport report, IEnumerable<string> hashes, bool supportsInactiveTexture)
        { Report = report; ProgramSha256 = Array.AsReadOnly(hashes.ToArray()); SupportsInactiveTextureInBothModes = supportsInactiveTexture; }
    }
}
