using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static int ValidateFlatSpiInitialCapture(AssetTypeValueField tree, ShaderConversionReport report)
        {
            var schema = ReadSerializationSchema(tree);
            var subs = Items(Get(tree, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1,
                "Flat-SPI capture requires one complete flat authored primary subshader.");
            var passes = Items(subs[0], "m_Passes");
            var captures = report.RuntimeRequirements.Where(requirement => requirement.Kind == "UnadmittedOriginalSpiCapture").ToArray();
            Require(passes.Count == 2 && Number(passes[0], "m_Type") == 2 && Number(passes[1], "m_Type") == 0
                && captures.Length == 1 && captures[0].SubShaderIndex == 0 && captures[0].PassIndex == 0
                && captures[0].BindingName == Get(passes[0], "m_TextureName").AsString,
                "Flat-SPI capture requires the exact initial capture and one ordinary continuation.");
            string captureName = Get(passes[0], "m_TextureName").AsString;
            string binding = string.IsNullOrEmpty(captureName) ? "_GrabTexture" : captureName;
            Require(!report.RuntimeRequirements.Any(requirement => requirement.Kind == "UnadmittedOriginalSpsCapture"
                    || SelectedOriginalSource(requirement) != null)
                && !Get(passes[1], "m_HasProceduralInstancingVariant").AsBool,
                "Flat-SPI capture does not provide SPS, procedural or original instance producers.");
            Require(Number(passes[0], "m_ProgramMask") == 0
                && passes[0].Children.Where(field => field.FieldName.StartsWith("prog", StringComparison.Ordinal))
                    .All(stage => Items(stage, "m_SubPrograms").Count == 0),
                "Flat-SPI capture cannot remove an executable capture record.");

            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            var dimensions = sources.SelectMany(requirement => requirement.OriginalSpiSource.Textures)
                .Where(texture => texture.BindingName == binding).Select(texture => texture.UnityDimension).Distinct().ToArray();
            Require(dimensions.Length <= 1 && (dimensions.Length == 0 || dimensions[0] == 2 || dimensions[0] == 5),
                "Flat-SPI capture has conflicting or unsupported capture resource dimensions.");
            int dimension = dimensions.Length == 0 ? 2 : dimensions[0];
            Require(dimension == 5 || !string.IsNullOrEmpty(captureName),
                "The flat-SPI Texture2D capture route requires its original named lifetime.");
            Require(report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount
                && report.OutputProgramCount <= 2048 && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                && sources.Length == report.StageConversions.Count,
                "Flat-SPI capture needs complete typed source reports for every added program.");
            var programs = ReadFlatSpiCapturePrograms(tree, schema.EntrySize);
            Require(programs.Length == report.OutputProgramCount, "Flat-SPI capture report differs from the physical program table.");
            var pass = passes[1];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            bool legacy = UsesLegacyKeywordSchema(tree);
            var added = new HashSet<int>();
            var validated = new Dictionary<int, byte[]>();
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                int stageIndex = stage == "progVertex" ? 1 : 0;
                var records = Items(Get(pass, stage), "m_SubPrograms");
                foreach (var record in records.Where(record => Keywords(record, names, legacy).Contains(SupportContract.Keyword)))
                {
                    var keys = Keywords(record, names, legacy);
                    Require(keys.Contains("STEREO_INSTANCING_ON") && !keys.Any(key => key == "UNITY_SINGLE_PASS_STEREO"
                        || key == "STEREO_MULTIVIEW_ON" || key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON"
                        || key == "DOTS_INSTANCING_ON"), "Flat-SPI capture does not select SPS or object/procedural instancing.");
                    int index = Number(record, "m_BlobIndex");
                    Require(index >= report.OriginalProgramCount && index < report.OutputProgramCount && added.Add(index),
                        "Flat-SPI capture has an invalid or repeated compatibility program.");
                    var requirement = sources[index - report.OriginalProgramCount];
                    var source = requirement.OriginalSpiSource;
                    Require(requirement.SubShaderIndex == 0 && requirement.PassIndex == 1 && source.Plan.Stage == stageIndex
                        && source.Plan.Stereo && source.OriginalProgramIndex >= 0 && source.OriginalProgramIndex < report.OriginalProgramCount
                        && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                        && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                        && source.Textures.All(texture => texture.UnityDimension >= 2 && texture.UnityDimension <= 4
                            || dimension == 5 && texture.UnityDimension == 5 && texture.BindingName == binding),
                        "Flat-SPI capture has an unsupported source stage, sampled array or instance layout.");
                    var originals = records.Where(original => Number(original, "m_BlobIndex") == source.OriginalProgramIndex
                        && !Keywords(original, names, legacy).Contains(SupportContract.Keyword)
                        && MatchesFlatSpiCaptureRecord(original, record, names, legacy, source)).ToArray();
                    Require(originals.Length != 0 && originals.All(original => original.WriteToByteArray(false)
                        .SequenceEqual(originals[0].WriteToByteArray(false))),
                        "Flat-SPI capture has no exact preserved original stage record.");
                    Require(Items(record, "m_TextureParams").All(texture => Number(texture, "m_Dim") >= 2
                            && (Number(texture, "m_Dim") <= 4 || dimension == 5 && Number(texture, "m_Dim") == 5 && Name(texture, names) == binding)
                            && !Get(texture, "m_MultiSampled").AsBool),
                        "Flat-SPI capture does not provide sampled array or multisampled texture views.");
                    var code = ValidateFlatSpiCaptureProgram(programs, originals[0], index, source, names, legacy);
                    Require(!validated.TryGetValue(source.OriginalProgramIndex, out var previous) || previous.SequenceEqual(code),
                        "Flat-SPI capture source identity has conflicting generated programs.");
                    validated[source.OriginalProgramIndex] = code;
                    Require(source.LinkedOriginalProgramIndices != null && source.LinkedOriginalProgramIndices.Count != 0
                        && source.LinkedOriginalProgramIndices.All(link => sources.Any(peer => peer.SubShaderIndex == 0
                            && peer.PassIndex == 1 && peer.OriginalSpiSource.Plan.Stage != stageIndex
                            && peer.OriginalSpiSource.OriginalProgramIndex == link)),
                        "Flat-SPI capture has an incomplete proved original stage link.");
                }
            }
            Require(added.SetEquals(Enumerable.Range(report.OriginalProgramCount, sources.Length)),
                "Flat-SPI capture metadata does not cover every added source program.");
            if (dimension == 5)
                foreach (var requirement in sources.Where(requirement => requirement.OriginalSpiSource.Plan.Stage == 0))
                {
                    var pixel = requirement.OriginalSpiSource;
                    var textures = pixel.Textures.Where(texture => texture.BindingName == binding && texture.UnityDimension == 5).ToArray();
                    Require(textures.Length == 1 && textures[0].SamplerRegister >= 0 && textures[0].SamplerRegister < 16 && pixel.StaticFirstEye == null,
                        "Original capture array requires one unchanged genuine-SPI pixel resource.");
                    foreach (var vertex in sources.Select(source => source.OriginalSpiSource).Where(source => source.Plan.Stage == 1
                        && pixel.LinkedOriginalProgramIndices.Contains(source.OriginalProgramIndex)))
                    {
                        Require(vertex.StaticFirstEye == null, "Original capture array cannot infer a generated source-eye dispatch.");
                        var proof = Core.D3D11OriginalCaptureArrayContract.Validate(validated[vertex.OriginalProgramIndex],
                            validated[pixel.OriginalProgramIndex], vertex.Plan, pixel.Plan, textures[0].Register, textures[0].SamplerRegister);
                        Require(proof.Success, "Original capture array eye lineage: " + string.Join("; ", proof.Diagnostics));
                    }
                }
            return dimension;
        }

        private static bool MatchesFlatSpiCaptureRecord(AssetTypeValueField original, AssetTypeValueField added,
            Dictionary<long, string> names, bool legacy, OriginalSpiSourceData source)
        {
            string field = legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var originalKeys = Items(original, field).Select(index => names[(long)index.AsInt]).ToArray();
            var addedKeys = Items(added, field).Select(index => names[(long)index.AsInt]).ToArray();
            long requirements = Convert.ToInt64(Get(original, "m_ShaderRequirements").AsObject);
            if (source.StaticFirstEye != null && source.Plan.Stage == 1) requirements |= 1L << 21;
            return originalKeys.Contains("STEREO_INSTANCING_ON") && !originalKeys.Contains(SupportContract.Keyword)
                && originalKeys.Concat(new[] { SupportContract.Keyword }).SequenceEqual(addedKeys)
                && requirements == Convert.ToInt64(Get(added, "m_ShaderRequirements").AsObject)
                && original.Children.Count == added.Children.Count
                && original.Children.Where(child => child.FieldName != "m_BlobIndex" && child.FieldName != field
                    && child.FieldName != "m_ShaderRequirements").All(child => child.WriteToByteArray(false)
                        .SequenceEqual(Get(added, child.FieldName).WriteToByteArray(false)));
        }

        private static byte[][] ReadFlatSpiCapturePrograms(AssetTypeValueField tree, int entrySize)
        {
            var layout = ShaderMetadataAccess.ReadLayout(tree, entrySize, null, true, false,
                failureContext: "Cannot validate flat-SPI capture program ownership.", includeReason: false);
            return layout.TargetPrograms.ToArray();
        }

        private static byte[] ValidateFlatSpiCaptureProgram(byte[][] programs, AssetTypeValueField originalRecord,
            int addedIndex, OriginalSpiSourceData source, Dictionary<long, string> names, bool legacy)
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            UnityProgram Parse(byte[] bytes) => ShaderMetadataAccess.ParseProgramInvocation(bytes);
            var original = Parse(programs[source.OriginalProgramIndex]);
            var added = Parse(programs[addedIndex]);
            var originalDxbc = original.Dxbc;
            var addedDxbc = added.Dxbc;
            string field = legacy ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var local = legacy ? Array.Empty<string>() : Items(originalRecord, "m_LocalKeywordIndices").Select(index => names[(long)index.AsInt]).ToArray();
            Require(original.Keywords.SequenceEqual(Items(originalRecord, field).Select(index => names[(long)index.AsInt]))
                && original.LocalKeywords.SequenceEqual(local)
                && Convert.ToInt64(original.ProgramType) == Number(originalRecord, "m_GpuProgramType"),
                "Flat-SPI capture original record differs from its native program selectors.");
            var bindingsType = typeof(ShaderConversionReport).Assembly.GetType("ShaderConversion.UnityBindings", true);
            var rewrite = bindingsType.GetMethod("Rewrite", flags);
            var edits = Array.CreateInstance(rewrite.GetParameters()[3].ParameterType.GetGenericArguments()[0], 0);
            var nativeBindings = (byte[])rewrite.Invoke(null, new object[] {
                original, originalRecord, (Func<long, string>)(index => names[index]), edits, new HashSet<string>(), null });
            Require(nativeBindings.SequenceEqual(original.Bindings),
                "Flat-SPI capture original metadata differs from its complete native bindings.");
            if (source.StaticFirstEye == null)
                Require(originalDxbc.SequenceEqual(addedDxbc), "Flat-SPI capture changes an unqualified original program.");
            else
            {
                var pair = source.StaticFirstEye;
                Require(pair.StereoRecordSha256 == OriginalSourceRecordHash(originalRecord)
                    && pair.StereoEnvelopeSha256 == PreviewCameraCaptureArtifact.Hash(programs[source.OriginalProgramIndex])
                    && pair.StereoDxbcSha256 == PreviewCameraCaptureArtifact.Hash(originalDxbc)
                    && pair.GeneratedDxbcSha256 == PreviewCameraCaptureArtifact.Hash(addedDxbc),
                    "Flat-SPI capture static pair differs from its exact original/generated programs.");
            }
            var expected = original.Clone();
            var keys = expected.Keywords;
            expected.Keywords = keys.Concat(new[] { SupportContract.Keyword }).ToArray();
            expected.Dxbc = addedDxbc;
            var encoded = ShaderMetadataAccess.EncodeProgram(expected);
            Require(encoded.SequenceEqual(programs[addedIndex]), "Flat-SPI capture compatibility envelope changes original native bindings.");
            return addedDxbc;
        }
    }
}
