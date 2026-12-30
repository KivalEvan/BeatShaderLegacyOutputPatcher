using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Composes with the existing ordinary projection. Its complete structural replay
    // authenticates the programs; this receipt closes their global depth boundary.
    internal sealed class PreparedRetainedStockDepthInput
    {
        internal const string TextureName = "_CameraDepthTexture";
        internal readonly ShaderConversionReport Report;
        internal readonly IReadOnlyList<long> MaterialPathIds;
        internal readonly RetainedStockStereoSelection StereoSelection;
        internal PreparedRetainedStockDepthInput(ShaderConversionReport report, long[] materials, RetainedStockStereoSelection stereoSelection)
        { Report = report; MaterialPathIds = Array.AsReadOnly(materials); StereoSelection = stereoSelection; }

        internal static PreparedRetainedStockDepthInput Read(PreparationArchive archive, AssetTypeValueField tree,
            AssetTypeValueField pass, ShaderConversionReport report, bool bigEndian, RetainedStockStereoSelection stereoSelection = null)
        {
            string shaderHash = null;
            if (stereoSelection != null)
            {
                shaderHash = PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(bigEndian));
                Require(ReferenceEquals(stereoSelection.Report, report) && stereoSelection.SourceShaderSha256 == shaderHash
                    && stereoSelection.SourcePassSha256 == PreviewCameraCaptureArtifact.Hash(pass.WriteToByteArray(bigEndian)),
                    "Retained stock depth selection differs from its exact authenticated source pass and report.");
            }
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.Kind == "CameraDepthTexture").ToArray();
            Require(requirements.Length != 0 && requirements.All(requirement => requirement.BindingName == TextureName
                && (!requirement.SubShaderIndex.HasValue || requirement.SubShaderIndex == 0)
                && (!requirement.PassIndex.HasValue || requirement.PassIndex == 0)),
                "Retained stock depth requires the exact sole camera-depth binding.");
            var form = Get(tree, "m_ParsedForm");
            Require(!Items(Get(form, "m_PropInfo"), "m_Props").Any(property => Get(property, "m_Name").AsString == TextureName),
                "Retained stock depth cannot replace an authored Shader property.");
            var immutable = tree["m_NonModifiableTextures"];
            Require(immutable.IsDummy ? !tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures")
                : Items(tree, "m_NonModifiableTextures").Count == 0,
                "Retained stock depth cannot replace an immutable texture binding.");
            var provenance = report.StructuralStageOccurrences;
            Require(provenance != null, "Retained stock depth requires its complete structural replay provenance.");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
            var cohorts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var records = Items(Get(pass, stage), "m_SubPrograms");
                for (int index = 0; index < records.Count; index++)
                {
                    var record = records[index];
                    var textures = Items(record, "m_TextureParams").Where(texture => names[Number(texture, "m_NameIndex")] == TextureName).ToArray();
                    if (textures.Length == 0) continue;
                    Require(stage == "progFragment" && textures.Length == 1 && !ShaderSerializationSchema.MultisampledTexture(textures[0]),
                        "Retained stock depth requires one ordinary fragment texture declaration.");
                    int blob = Number(record, "m_BlobIndex");
                    if (blob < report.OriginalProgramCount)
                    {
                        // Only this exact replay-authenticated target record can
                        // remain dormant behind the required compatibility marker.
                        if (stereoSelection != null && stereoSelection.Modes.Stages.Any(item => item.Stage == "Fragment"
                            && item.OriginalRecordIndex == index && item.OriginalProgramIndex == blob && item.CompatibilityStage == null
                            && (item.Mode == OriginalShaderStereoMode.Spi || item.Mode == OriginalShaderStereoMode.Multiview))) continue;
                        Require(Number(textures[0], "m_Dim") == 2, "Retained stock original depth is not its preserved Texture2D resource.");
                        continue;
                    }
                    var occurrence = provenance.Stages.SingleOrDefault(item => item.SubShaderIndex == 0 && item.PassIndex == 0
                        && item.Stage == "Fragment" && item.AddedRecordIndex == index && item.AddedProgramIndex == blob);
                    Require(occurrence != null, "Retained stock depth lacks an exact replay-associated added fragment occurrence.");
                    var source = records[occurrence.OriginalRecordIndex];
                    var original = Items(source, "m_TextureParams").Where(texture => names[Number(texture, "m_NameIndex")] == TextureName).ToArray();
                    Require(original.Length == 1 && Number(original[0], "m_Dim") == 2
                        && Number(textures[0], "m_Dim") == (occurrence.StereoInstancing ? 5 : 2)
                        && Number(textures[0], "m_Index") == Number(original[0], "m_Index")
                        && Number(textures[0], "m_SamplerIndex") == Number(original[0], "m_SamplerIndex"),
                        "Retained stock depth differs from its exact source resource, sampler or MONO/SPI dimension.");
                    string key;
                    if (stereoSelection != null)
                    {
                        var selected = stereoSelection.Modes.Stages.SingleOrDefault(item => ReferenceEquals(item.CompatibilityStage, occurrence));
                        Require(selected != null, "Retained stock depth lacks its exact typed compatibility fragment family.");
                        key = selected.HardwareTier + "/" + selected.GpuProgramType + "/G:"
                            + string.Join("|", selected.GlobalKeywords.Where(name => !RetainedStockStereoSelection.IsCameraKeyword(name))
                                .OrderBy(name => name, StringComparer.Ordinal))
                            + "/L:" + string.Join("|", selected.LocalKeywords.OrderBy(name => name, StringComparer.Ordinal));
                    }
                    else
                    {
                        var selectors = record.Children.Where(field => field.FieldName == "m_KeywordIndices"
                            || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                            .SelectMany(field => Items(record, field.FieldName)).Select(value => names[value.AsInt])
                            .Where(name => name != SupportContract.Keyword && name != "STEREO_INSTANCING_ON" && name != "UNITY_SINGLE_PASS_STEREO")
                            .OrderBy(name => name, StringComparer.Ordinal);
                        key = Number(record, "m_ShaderHardwareTier") + "/" + string.Join("|", selectors);
                    }
                    cohorts.TryGetValue(key, out int modes);
                    cohorts[key] = modes | (occurrence.StereoInstancing ? 2 : 1);
                }
            }
            Require(cohorts.Count != 0 && cohorts.Values.All(modes => modes == 3),
                "Retained stock depth needs complete matching compatibility MONO and SPI resource cohorts.");
            var materialIds = ReadRetainedStockDepthMaterialOwners(archive, report,
                shaderHash ?? PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(bigEndian)));
            return new PreparedRetainedStockDepthInput(report, materialIds, stereoSelection);
        }
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static long[] ReadRetainedStockDepthMaterialOwners(PreparationArchive archive, ShaderConversionReport report, string shaderHash)
            => WithMaterialTree(archive, report, (tree, assets, manager) =>
            {
                Require(PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(assets.file.Header.Endianness)) == shaderHash,
                    "Retained stock depth Material owners belong to another complete Shader payload.");
                var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => Tuple.Create(info.PathId, manager.GetBaseField(assets, info)))
                    .Where(owner => Number(Get(owner.Item2, "m_Shader"), "m_FileID") == 0
                        && Get(Get(owner.Item2, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                Require(owners.Length != 0, "Retained stock depth requires exact local stored Material owners.");
                foreach (var owner in owners)
                foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }
                    .Where(name => Get(owner.Item2, "m_SavedProperties").Children.Any(field => field.FieldName == name)))
                    Require(!Items(Get(owner.Item2, "m_SavedProperties"), bank)
                        .Any(value => Get(value, "first").AsString == PreparedRetainedStockDepthInput.TextureName),
                        "Retained stock camera depth has a stored authored Material override.");
                return owners.Select(owner => owner.Item1).ToArray();
            });
    }
}
