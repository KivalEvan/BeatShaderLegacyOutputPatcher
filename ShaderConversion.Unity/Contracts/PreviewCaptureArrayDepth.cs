using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal string OriginalSpiCaptureSourceSha256;

        internal sealed class CaptureArrayDepthProof
        {
            internal readonly ShaderConversionReport Report;
            internal readonly string ShaderSha256;
            internal readonly string[] ProgramSha256;
            internal readonly bool HasTexelSizeField;
            internal CaptureArrayDepthProof(ShaderConversionReport report, string shader, string[] programs, bool hasTexelSizeField)
            { Report = report; ShaderSha256 = shader; ProgramSha256 = programs; HasTexelSizeField = hasTexelSizeField; }
        }

        private static void ReadOriginalSpiCaptureArrayDepth(PreviewMonoShaderContract contract, OriginalSpiCaptureCameraAliasProof camera)
        {
            contract.OriginalSpiCaptureSourceSha256 = camera.SourceShaderSha256;
            var programs = camera.DepthPrograms(contract.CapturePixelPrograms, out bool hasTexelSize);
            var input = contract.Textures.SingleOrDefault(texture => texture.Name == OriginalSpiCaptureCameraAliasProof.DepthTexture
                && texture.Dimension == 5);
            Require((programs.Length != 0) == (input != null),
                "Original-SPI capture array depth differs from its proved source cohort.");
            if (input == null) return;
            input.CurrentCaptureArrayDepth = new CaptureArrayDepthProof(contract.Report, camera.SourceShaderSha256, programs, hasTexelSize);
        }

        internal bool HasOriginalSpiPairedCaptureDepth => OriginalSpiCaptureSourceSha256 != null && Capture?.RequiresPairedCamera == true
            && Textures.Any(input => input.CurrentCaptureArrayDepth?.ShaderSha256 == OriginalSpiCaptureSourceSha256);

        internal IReadOnlyDictionary<string, int> PairedCaptureNativeMaterialProperties;

        private void ReadPairedCaptureNativeMaterialProperties(IReadOnlyDictionary<string, int> properties)
        {
            const string depthSize = OriginalSpiCaptureCameraAliasProof.DepthTexelSize;
            if (!HasOriginalSpiPairedCaptureDepth || !Capture.StoredUnexposedInputs.Contains(depthSize)) return;
            var globals = Buffers.SingleOrDefault(buffer => buffer.Name == "$Globals");
            if (globals == null || globals.MergedDeclaredExtents || globals.DeferredOriginalInstancing
                || globals.Bytes <= 0 || globals.Bytes > 65536 || globals.Bytes % 16 != 0) return;
            var retained = new Dictionary<string, int>(StringComparer.Ordinal);
            var ordered = globals.Fields.OrderBy(field => field.Offset).ToArray();
            var names = new HashSet<string>(StringComparer.Ordinal);
            bool depth = false, integer = false;
            int end = 0;
            foreach (var field in ordered)
            {
                if (!names.Add(field.Name) || field.Offset < end || field.Offset % 4 != 0 || field.Offset > globals.Bytes
                    || field.Rows != 0 || field.ArraySize != 0 || field.Count != 1 || field.Components < 1 || field.Components > 4
                    || field.Offset % 16 + field.Components * 4 > 16 || field.RequiresUnreadProof) return;
                end = field.Offset + field.Components * 4;
                if (end > globals.Bytes) return;
                if (field.Name == depthSize)
                {
                    if (field.Type != 0 || field.Components != 4) return;
                    depth = true;
                    continue;
                }
                if (field.Name.StartsWith("unity_", StringComparison.Ordinal) || PreviewMonoBindings.IsCurrentInput(field.Name, true)) return;
                bool legacyInteger = IsLegacyIntegerMaterialField(field, properties);
                if (!legacyInteger && !IsAuthoredNativeMaterialField(field, properties)) return;
                var name = properties.ContainsKey(field.Name) ? field.Name : field.Name.Substring(0, field.Name.Length - 3);
                retained[name] = properties[name];
                integer |= legacyInteger;
            }
            if (!depth || !integer) return;
            PairedCaptureNativeMaterialProperties = retained;
            Capture.ExposesPairedDepthTexelSize = true;
        }

        private static void ReadCaptureArrayDepth(AssetTypeValueField tree, AssetTypeValueField pass, ShaderConversionReport report,
            Dictionary<long, string> names, bool legacy, IReadOnlyDictionary<string, AssetTypeValueField[]> records, TextureInput[] inputs)
        {
            var depth = inputs.Where(input => input.Name == "_CameraDepthTexture" && input.Dimension == 5).ToArray();
            if (depth.Length == 0) return;
            Require(depth.Length == 1 && report.RuntimeRequirements.Any(requirement => requirement.Kind == "CameraDepthTexture"
                && requirement.BindingName == depth[0].Name), "Capture array depth lacks its exact current-camera resource report.");
            Require(!ReadSerializationSchema(tree).IsPlayer && report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count
                && (!records.TryGetValue("progGeometry", out var geometry) || geometry.Length == 0),
                "Capture array depth requires its complete report-associated converted VS/PS family.");
            Require(!Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props").Any(property => Get(property, "m_Name").AsString == depth[0].Name
                || Get(property, "m_Name").AsString == depth[0].Name + "_TexelSize"), "Capture camera depth cannot replace authored Shader inputs.");
            var texel = records["progFragment"].SelectMany(record => Items(record, "m_ConstantBuffers").SelectMany(buffer => Items(buffer, "m_VectorParams")
                .Where(field => Name(field, names) == depth[0].Name + "_TexelSize").Select(field => ReadField(field, names, false, Name(buffer, names), Number(buffer, "m_Size"))))).ToArray();
            Require(texel.All(field => field.Type == 0 && field.Rows == 0 && field.Components == 4
                && field.Count == 1 && field.ArraySize == 0 && field.Offset % 16 == 0), "Capture camera depth requires its exact Float32x4 texel-size field.");
            var layout = ShaderMetadataAccess.ReadLayout(tree, ReadSerializationSchema(tree).EntrySize, legacy ? "2018.1.6f1" : "2019.3.15f1", true, false);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Capture depth report/program count differs.");
            var hashes = new HashSet<string>(StringComparer.Ordinal); int proven = 0;
            if (texel.Length == 0)
                foreach (var stage in records.Where(pair => pair.Key == "progVertex" || pair.Key == "progFragment"))
                    foreach (var record in stage.Value)
                    {
                        var original = Original(record, stage.Key);
                        Require(!HasTexelSizeField(record) && !HasTexelSizeField(original),
                            "Capture depth texel-size absence requires every exact source and added stage to omit the field.");
                        int index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                        byte[] source = Program(original), added = Program(record);
                        Require(report.StageConversions[index].OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(source)
                            && report.StageConversions[index].OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(added),
                            "Capture depth texel-size absence lacks exact source/added program association.");
                        hashes.Add(PreviewCameraCaptureArtifact.Hash(source)); hashes.Add(PreviewCameraCaptureArtifact.Hash(added));
                    }
            var shared = new HashSet<string>(records["progVertex"].SelectMany(Keys), StringComparer.Ordinal);
            shared.IntersectWith(records["progFragment"].SelectMany(Keys));
            foreach (var pixel in records["progFragment"])
            {
                var textures = Items(pixel, "m_TextureParams").Where(texture => Name(texture, names) == depth[0].Name).ToArray();
                if (textures.Length == 0) continue;
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 5 && !ObjectInstanced(pixel),
                    "Capture depth changes resource dimension or requires an original instance producer.");
                var texture = textures[0]; var originalPixel = Original(pixel, "progFragment");
                var originalTextures = Items(originalPixel, "m_TextureParams").Where(value => Name(value, names) == depth[0].Name).ToArray();
                Require(originalTextures.Length == 1 && Number(originalTextures[0], "m_Dim") == 2
                    && Number(originalTextures[0], "m_Index") == Number(texture, "m_Index")
                    && Number(originalTextures[0], "m_SamplerIndex") == Number(texture, "m_SamplerIndex"),
                    "Capture depth is not the exact original 2D-to-array resource rewrite.");
                var linked = records["progVertex"].Where(vertex => Features(vertex) == Features(pixel)).ToArray();
                Require(linked.Length != 0, "Capture depth lacks its complete selected VS/PS feature cohort.");
                byte[] pixelBytes = Added(pixel, 0); hashes.Add(PreviewCameraCaptureArtifact.Hash(pixelBytes));
                hashes.Add(PreviewCameraCaptureArtifact.Hash(Program(originalPixel)));
                foreach (var vertex in linked)
                {
                    Require(!ObjectInstanced(vertex), "Capture depth requires non-object-instanced native geometry.");
                    var originalVertex = Original(vertex, "progVertex"); byte[] vertexBytes = Added(vertex, 1);
                    var proof = D3D11CaptureDepthArrayContract.Validate(vertexBytes, pixelBytes, Number(texture, "m_Index"), Number(texture, "m_SamplerIndex"));
                    Require(proof.Success, "Capture array-depth physical eye: " + string.Join("; ", proof.Diagnostics));
                    hashes.Add(PreviewCameraCaptureArtifact.Hash(vertexBytes)); hashes.Add(PreviewCameraCaptureArtifact.Hash(Program(originalVertex))); proven++;
                }
            }
            Require(proven != 0, "Capture depth has no actual proved depth-array sample.");
            depth[0].CurrentCaptureArrayDepth = new CaptureArrayDepthProof(report, PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)),
                hashes.OrderBy(value => value, StringComparer.Ordinal).ToArray(), texel.Length != 0);

            bool HasTexelSizeField(AssetTypeValueField record) => Items(record, "m_ConstantBuffers")
                .Any(buffer => new[] { "m_VectorParams", "m_MatrixParams" }.Any(bank => Items(buffer, bank)
                    .Any(field => Name(field, names) == depth[0].Name + "_TexelSize")));
            string[] Keys(AssetTypeValueField record) => Keywords(record, names, legacy);
            bool ObjectInstanced(AssetTypeValueField record) => Keys(record).Any(key => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON");
            string StageFeatures(AssetTypeValueField record) => string.Join("|", Keys(record).Where(key => key != "UNITY_SINGLE_PASS_STEREO"
                && key != "STEREO_INSTANCING_ON" && key != SupportContract.Keyword).OrderBy(key => key, StringComparer.Ordinal));
            string Features(AssetTypeValueField record) => string.Join("|", Keys(record).Where(key => shared.Contains(key) && key != "UNITY_SINGLE_PASS_STEREO"
                && key != "STEREO_INSTANCING_ON" && key != SupportContract.Keyword).OrderBy(key => key, StringComparer.Ordinal));
            AssetTypeValueField Original(AssetTypeValueField record, string stage)
            {
                int added = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                Require(added >= 0 && added < report.StageConversions.Count && report.StageConversions[added].StereoInstancing
                    && report.StageConversions[added].Stage == (stage == "progVertex" ? "Vertex" : "Fragment")
                    && report.StageConversions[added].OriginalProgramIndex.HasValue
                    && report.StageConversions[added].OriginalProgramIndex >= 0 && report.StageConversions[added].OriginalProgramIndex < report.OriginalProgramCount,
                    "Capture depth source lookup requires its exact added stage/source-index report association.");
                int sourceIndex = report.StageConversions[added].OriginalProgramIndex.Value;
                var found = Items(Get(pass, stage), "m_SubPrograms").Where(candidate => Number(candidate, "m_BlobIndex") == sourceIndex
                    && Number(candidate, "m_ShaderHardwareTier") == Number(record, "m_ShaderHardwareTier")
                    && Keys(candidate).Contains("UNITY_SINGLE_PASS_STEREO") && StageFeatures(candidate) == StageFeatures(record)).ToArray();
                Require(found.Length == 1 && !ObjectInstanced(found[0]), "Capture depth lacks its exact retained source SPS record."); return found[0];
            }
            byte[] Program(AssetTypeValueField record)
                => ShaderMetadataAccess.ParseProgram(programs[Number(record, "m_BlobIndex")]).Dxbc;
            byte[] Added(AssetTypeValueField record, int stage)
            {
                int index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                Require(index >= 0 && index < report.StageConversions.Count && report.StageConversions[index].StereoInstancing
                    && report.StageConversions[index].Stage == (stage == 1 ? "Vertex" : "Fragment")
                    && (stage == 1 || report.StageConversions[index].StereoTextureSampleCount > 0),
                    "Capture depth selector is not its report-associated added SPI stage.");
                var original = Original(record, stage == 1 ? "progVertex" : "progFragment");
                Require(report.StageConversions[index].OriginalProgramIndex == Number(original, "m_BlobIndex")
                    && report.StageConversions[index].OriginalProgramSha256 == PreviewCameraCaptureArtifact.Hash(Program(original))
                    && report.StageConversions[index].OutputProgramSha256 == PreviewCameraCaptureArtifact.Hash(Program(record)),
                    "Capture depth report has no exact retained source index and original/added DXBC association.");
                return Program(record);
            }
        }
    }
}
