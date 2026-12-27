using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // This proof reads actual added programs and exact typed metadata. It neither
        // retargets bytecode nor provides depth; native admission remains a separate gate.
        internal sealed class CameraArrayResourceDepthProof
        {
            internal readonly ShaderConversionReport Report;
            internal readonly string ShaderSha256;
            internal readonly string[] ProgramSha256;
            internal CameraArrayResourceDepthProof(ShaderConversionReport report, string shader, string[] programs)
            { Report = report; ShaderSha256 = shader; ProgramSha256 = programs; }
        }

        private static bool ReadLegacyParticleArrayDepth(AssetTypeValueField tree, AssetTypeValueField pass, ShaderConversionReport report,
            Dictionary<long, string> names, bool legacy, IReadOnlyDictionary<string, AssetTypeValueField[]> records, TextureInput[] inputs, bool currentSpiMonoDepth = false, string sourceVersion = null)
        {
            var depth = inputs.Where(input => input.Name == "_CameraDepthTexture" && input.Dimension == 5).ToArray();
            if (depth.Length == 0) return false;
            bool reportedCameraDepth = report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture"
                && requirement.BindingName == depth[0].Name);
            var originalMonoDepth = report.RuntimeRequirements.Where(requirement => requirement.BindingName == depth[0].Name
                && (requirement.Kind == "MonoToSpiParticleDepth" || requirement.Kind == "MonoToSpiAdditiveDepth"))
                .Select(requirement => requirement.Kind + "/" + requirement.BindingName).Distinct(StringComparer.Ordinal).ToArray();
            Require(depth.Length == 1 && (reportedCameraDepth || currentSpiMonoDepth && report.MonoToSpi != null && originalMonoDepth.Length != 0), depth.Length == 1 && !reportedCameraDepth && originalMonoDepth.Length != 0
                ? "Legacy array depth cannot fulfill the reported original MONO producer requirement(s): " + string.Join(", ", originalMonoDepth)
                    + ". Original native camera/depth ownership and complete source-group delivery remain unqualified."
                : "Legacy array depth lacks its exact reported resource requirement.");
            var schema = ReadSerializationSchema(tree);
            Require(!schema.IsPlayer && report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count,
                "Legacy array-depth program/report association is incomplete.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, currentSpiMonoDepth ? sourceVersion : legacy ? "2018.1.6f1" : "2019.3.15f1", true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Legacy array-depth report/program count differs.");
            var vertices = records["progVertex"]; var pixels = records["progFragment"];
            var shared = new HashSet<string>(vertices.SelectMany(Keys), StringComparer.Ordinal); shared.IntersectWith(pixels.SelectMany(Keys));
            string Features(AssetTypeValueField record) => string.Join("|", Keys(record).Where(shared.Contains).OrderBy(key => key, StringComparer.Ordinal));
            int proven = 0;
            var resourcePrograms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pixel in pixels.Where(record => Items(record, "m_TextureParams").Any(texture => Name(texture, names) == depth[0].Name)))
            {
                Supported(!ObjectInstanced(pixel), "Legacy array depth has no native object-instancing producer.");
                var textures = Items(pixel, "m_TextureParams").Where(texture => Name(texture, names) == depth[0].Name).ToArray();
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 5, "Legacy depth resource is ambiguous or changes dimension.");
                var linked = vertices.Where(vertex => Features(vertex) == Features(pixel)).ToArray();
                Supported(linked.Length != 0 && linked.All(vertex => !ObjectInstanced(vertex)), "Legacy array depth lacks a complete non-instanced VS/PS cohort.");
                var texture = textures[0];
                foreach (var vertex in linked)
                {
                    var vertexPlan = Plan(vertex, 1); var pixelPlan = Plan(pixel, 0);
                    // Some authored effects sample camera depth in their own UV space.
                    // They have no view-Z field and must not acquire a fabricated soft-
                    // particle varying. Prove the retained source rewrite and eye slice
                    // instead; the current camera owner still supplies the resource.
                    if (!currentSpiMonoDepth && !Items(vertex, "m_ConstantBuffers").Any(buffer =>
                        Items(buffer, "m_MatrixParams").Any(field => Name(field, names) == "unity_StereoMatrixV")))
                    {
                        var vertexBytes = Program(vertex, 1); var pixelBytes = Program(pixel, 0);
                        ProveResourceProgram(vertexBytes, vertexPlan, "vertex");
                        ProveResourceProgram(pixelBytes, pixelPlan, "fragment");
                        var link = D3D11Original2021Source.ValidateLink(vertexBytes, vertexPlan, pixelBytes, pixelPlan);
                        Require(link.Success, "Legacy authored-UV array depth source link: " + string.Join("; ", link.Diagnostics));
                        var resource = D3D11CaptureDepthArrayContract.Validate(vertexBytes, pixelBytes,
                            Number(texture, "m_Index"), Number(texture, "m_SamplerIndex"));
                        Require(resource.Success, "Legacy authored-UV array-depth physical eye: " + string.Join("; ", resource.Diagnostics));
                        AssociateResourceSource(vertex, "progVertex", vertexBytes);
                        AssociateResourceSource(pixel, "progFragment", pixelBytes, texture);
                        proven++;
                        continue;
                    }
                    var view = Field(vertex, "unity_StereoMatrixV", true); var vp = Field(vertex, "unity_StereoMatrixVP", true);
                    var sign = Field(vertex, "_ProjectionParams", false); var z = Field(pixel, "_ZBufferParams", false);
                    Supported(Name(view.Item1, names) == "UnityStereoViewBuffer" && ReferenceEquals(view.Item1, vp.Item1),
                        "Legacy depth view and projection must share their exact converted paired camera group.");
                    var source = new CameraDepthArraySourceLayout(Number(texture, "m_Index"), Number(texture, "m_SamplerIndex"),
                        Slot(vertex, view.Item1), Number(view.Item2, "m_Index") / 16, Number(vp.Item2, "m_Index") / 16,
                        new BufferScalarLocation(Slot(vertex, sign.Item1), Number(sign.Item2, "m_Index") / 16, 0),
                        Slot(pixel, z.Item1), Number(z.Item2, "m_Index") / 16);
                    // Both source routes retain exact DP2 input dependencies. This adds no
                    // arithmetic reduction or exception to the camera/depth/eye proof.
                    var proof = D3D11CameraDepthArrayContract.Validate(
                        Program(vertex, 1), Program(pixel, 0), vertexPlan, pixelPlan, source, true);
                    if (currentSpiMonoDepth && proof.RejectionKind == ProgramRejectionKind.Unsupported)
                        RequireCurrentSpiMonoDepthProfile(false, "Legacy camera array-depth source addressing: " + string.Join("; ", proof.Diagnostics));
                    Require(proof.Success, "Legacy camera array-depth source addressing: " + string.Join("; ", proof.Diagnostics));
                    depth[0].CurrentCameraArrayDepth = source; proven++;
                }
            }
            Require(proven != 0, "Legacy array depth has no actual linked sample.");
            if (resourcePrograms.Count != 0)
            {
                Require(depth[0].CurrentCameraArrayDepth == null,
                    "Legacy array depth cannot merge projected-attenuation and authored-UV producer contracts.");
                depth[0].CurrentCameraArrayResourceDepth = new CameraArrayResourceDepthProof(report,
                    PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)), resourcePrograms.OrderBy(value => value, StringComparer.Ordinal).ToArray());
            }
            return true;

            void ProveResourceProgram(byte[] bytes, Original2021StagePlan plan, string stage)
            {
                var proof = D3D11Original2021Source.Preserve(bytes, plan);
                Require(proof.Success, "Legacy authored-UV array depth " + stage + " metadata: " + string.Join("; ", proof.Diagnostics));
            }

            void AssociateResourceSource(AssetTypeValueField record, string stage, byte[] addedBytes, AssetTypeValueField texture = null)
            {
                int index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                var conversion = report.StageConversions[index];
                Require(conversion.OriginalProgramIndex.HasValue && conversion.OriginalProgramIndex >= 0
                    && conversion.OriginalProgramIndex < report.OriginalProgramCount,
                    "Legacy authored-UV depth requires the exact retained source program index.");
                string FeaturesOf(AssetTypeValueField value) => string.Join("|", Keys(value).Where(key => key != "UNITY_SINGLE_PASS_STEREO"
                    && key != "STEREO_INSTANCING_ON" && key != SupportContract.Keyword).OrderBy(key => key, StringComparer.Ordinal));
                var originals = Items(Get(pass, stage), "m_SubPrograms").Where(candidate => Number(candidate, "m_BlobIndex") == conversion.OriginalProgramIndex.Value
                    && Number(candidate, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                    && Keys(candidate).Contains("UNITY_SINGLE_PASS_STEREO") && FeaturesOf(candidate) == FeaturesOf(record)).ToArray();
                Require(originals.Length == 1 && !ObjectInstanced(originals[0]),
                    "Legacy authored-UV depth lacks its exact retained non-object-instanced source SPS record.");
                if (texture != null)
                {
                    var originalTextures = Items(originals[0], "m_TextureParams").Where(value => Name(value, names) == depth[0].Name).ToArray();
                    Require(originalTextures.Length == 1 && Number(originalTextures[0], "m_Dim") == 2
                        && Number(originalTextures[0], "m_Index") == Number(texture, "m_Index")
                        && Number(originalTextures[0], "m_SamplerIndex") == Number(texture, "m_SamplerIndex"),
                        "Legacy authored-UV depth is not the exact original 2D-to-array resource rewrite.");
                }
                var program = ShaderMetadataAccess.ParseProgram(programs[conversion.OriginalProgramIndex.Value]);
                var originalBytes = program.Dxbc;
                Require(conversion.OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(originalBytes)
                    && conversion.OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(addedBytes),
                    "Legacy authored-UV depth source/added program hashes differ from their exact report association.");
                resourcePrograms.Add(PreviewCameraCaptureArtifact.Hash(originalBytes));
                resourcePrograms.Add(PreviewCameraCaptureArtifact.Hash(addedBytes));
            }

            void Supported(bool condition, string reason)
            {
                if (currentSpiMonoDepth) RequireCurrentSpiMonoDepthProfile(condition, reason);
                else Require(condition, reason);
            }

            string[] Keys(AssetTypeValueField record) => Keywords(record, names, legacy);
            bool ObjectInstanced(AssetTypeValueField record) => Keys(record).Any(key => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON");
            int Slot(AssetTypeValueField record, AssetTypeValueField buffer)
            {
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == Name(buffer, names)).ToArray();
                Require(bindings.Length == 1, "Legacy depth needs one exact buffer binding."); return Number(bindings[0], "m_Index");
            }
            Tuple<AssetTypeValueField, AssetTypeValueField> Field(AssetTypeValueField record, string name, bool matrix)
            {
                var found = Items(record, "m_ConstantBuffers").SelectMany(buffer => Items(buffer, matrix ? "m_MatrixParams" : "m_VectorParams")
                    .Where(field => Name(field, names) == name).Select(field => Tuple.Create(buffer, field))).ToArray();
                Require(found.Length == 1, "Legacy depth typed source field is absent or ambiguous: " + name);
                var value = ReadField(found[0].Item2, names, matrix, Name(found[0].Item1, names), Number(found[0].Item1, "m_Size"));
                Supported(value.Type == 0 && value.Components == 4 && value.Rows == (matrix ? 4 : 0)
                    && value.ArraySize == (matrix ? 2 : 0) && value.Offset % 16 == 0,
                    "Legacy depth source field has an unsupported type/shape: " + name);
                return found[0];
            }
            byte[] Program(AssetTypeValueField record, int stage)
            {
                int index = Number(record, "m_BlobIndex"), added = index - report.OriginalProgramCount;
                Require(added >= 0 && added < report.StageConversions.Count, "Legacy depth selector is not a report-associated added program.");
                var conversion = report.StageConversions[added];
                Require(conversion.StereoInstancing && conversion.Stage == (stage == 1 ? "Vertex" : "Fragment"),
                    "Legacy depth added program has a different reported stage or view mode.");
                var program = ShaderMetadataAccess.ParseProgram(programs[index]);
                return program.Dxbc;
            }
            Original2021StagePlan Plan(AssetTypeValueField record, int stage)
            {
                var buffers = new List<Original2021Buffer>(); var banks = new List<StereoRowMapping>(); int? stereo = null;
                foreach (var buffer in Items(record, "m_ConstantBuffers"))
                {
                    int bytes = Number(buffer, "m_Size"), slot = Slot(record, buffer); var masks = new int[bytes / 16];
                    foreach (bool matrix in new[] { false, true })
                    foreach (var metadata in Items(buffer, matrix ? "m_MatrixParams" : "m_VectorParams"))
                    {
                        var field = ReadField(metadata, names, matrix, Name(buffer, names), bytes);
                        for (int element = 0; element < field.Count; element++)
                        for (int row = 0; row < (matrix ? field.Rows : 1); row++)
                        for (int component = 0; component < field.Components; component++)
                        {
                            int at = field.Offset + element * (matrix ? 64 : 16) + row * 16 + component * 4;
                            masks[at / 16] |= 1 << (at / 4 % 4);
                        }
                        if (Name(buffer, names) == "UnityStereoViewBuffer")
                        {
                            Supported(field.Type == 0 && field.ArraySize == 2
                                && (matrix ? field.Components == 4 : field.Components >= 1 && field.Components <= 4) && field.Offset % 16 == 0,
                                "Legacy depth paired bank is not an exact two-element field.");
                            stereo = slot; banks.Add(new StereoRowMapping(field.Offset / 16, matrix ? 8 : 2, field.Offset / 16));
                        }
                    }
                    buffers.Add(new Original2021Buffer(slot, bytes / 16, masks));
                }
                var declarations = Items(record, "m_TextureParams");
                Supported(declarations.All(texture => !(bool)InvokeProof(typeof(ShaderSerializationSchema), "MultisampledTexture", texture)),
                    "Legacy depth metadata declares an unsupported multisampled resource.");
                var textures = declarations.Select(texture => Number(texture, "m_Dim") == 5
                    ? TextureSlot.ForOriginalTexture2DArray(Number(texture, "m_Index"))
                    : new TextureSlot(Number(texture, "m_Index"), Number(texture, "m_Dim") == 2 ? 3
                        : Number(texture, "m_Dim") == 3 ? 5 : Number(texture, "m_Dim") == 4 ? 6 : throw (currentSpiMonoDepth ? new CurrentSpiMonoDepthNotApplicableException("Unknown legacy depth texture dimension.")
                            : new NotSupportedException("Unknown legacy depth texture dimension.")))).ToArray();
                var samplers = Items(record, "m_TextureParams").Select(texture => Number(texture, "m_SamplerIndex")).Where(sampler => sampler >= 0)
                    .Concat(Items(record, "m_Samplers").Select(sampler => Number(sampler, "bindPoint"))).Distinct().ToArray();
                return new Original2021StagePlan(stage, true, buffers, textures, samplers, stereo, banks, null);
            }
        }

        private static void ReadLegacyArrayDepthOwners(PreviewMonoShaderContract contract, AssetTypeValueField tree, AssetsFileInstance assets, AssetsManager manager, bool currentSpiMonoDepth = false)
        {
            Require(contract.LegacyParticleArrayDepth && !ReadSerializationSchema(tree).IsPlayer, "Legacy depth owner proof has another storage contract.");
            Supported(!Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props").Any(property => Get(property, "m_Name").AsString == "_CameraDepthTexture"),
                "Legacy camera depth cannot replace an authored Shader property.");
            var immutable = tree["m_NonModifiableTextures"];
            Supported(immutable.IsDummy ? !tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures")
                : Items(tree, "m_NonModifiableTextures").Count == 0, "Legacy camera depth cannot replace an immutable texture binding.");
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => Tuple.Create(info.PathId, manager.GetBaseField(assets, info)))
                .Where(owner => Number(Get(owner.Item2, "m_Shader"), "m_FileID") == 0 && Get(Get(owner.Item2, "m_Shader"), "m_PathID").AsLong == contract.Report.ShaderPathId).ToArray();
            Supported(owners.Length != 0, "Legacy depth requires exact stored local Material owners.");
            foreach (var owner in owners)
            foreach (string bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => Get(owner.Item2, "m_SavedProperties").Children.Any(child => child.FieldName == name)))
                Supported(!Items(Get(owner.Item2, "m_SavedProperties"), bank).Any(value => Get(value, "first").AsString == "_CameraDepthTexture"),
                    "Legacy camera depth has a stored authored Material override.");
            contract.StoredMaterialOwners = owners.Select(owner => owner.Item1).ToArray();
            contract.LegacyParticleArrayDepthUnexposed = true;

            void Supported(bool condition, string reason)
            {
                if (currentSpiMonoDepth) RequireCurrentSpiMonoDepthProfile(condition, reason);
                else Require(condition, reason);
            }
        }
    }
}
