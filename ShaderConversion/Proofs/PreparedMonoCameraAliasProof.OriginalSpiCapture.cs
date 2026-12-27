using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal sealed partial class PreparedMonoCameraAliasProof
    {
        internal static PreparedMonoCameraAliasProof CreateOriginalSpiCapture(AssetTypeValueField original,
            AssetTypeValueField execution, ShaderConversionReport report, string version, bool bigEndian,
            string expectedExecutionHash, OriginalSpiCaptureCameraAliasProof headProof)
        {
            if (original == null || execution == null || report == null || version == null || headProof == null)
                throw new ArgumentNullException();
            try
            {
                Require(!bigEndian && Hash(execution.WriteToByteArray(false)) == expectedExecutionHash,
                    "Retained-MONO capture requires its exact little-endian prepared head Shader");
                headProof.ValidateSource(original, report);
                var source = OriginalFlatSpiRetainedMonoShadowReplay.RebuildAndVerify(original, report, version);
                var schema = ShaderSerializationSchema.Read(original);
                Require(!schema.IsPlayer, "Retained-MONO capture requires complete editor-schema source records");
                var sourcePass = Items(Items(Field(source, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[1];
                var executionSubs = Items(Field(execution, "m_ParsedForm"), "m_SubShaders");
                var executionPasses = executionSubs.Count == 1 ? Items(executionSubs[0], "m_Passes") : null;
                Require(executionPasses != null && executionPasses.Count == 1,
                    "Retained-MONO capture requires its authenticated sole prepared continuation");
                var modes = Items(Field(Field(executionPasses[0], "m_State"), "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(modes.Length == 1, "Retained-MONO capture requires its exact private head scheduling tag");
                CurrentNamedCaptureCameraProof.BindOriginalSpi(headProof, original, execution, version, false, Text(modes[0], "second"));
                Require(!ShaderSerializationSchema.ProceduralInstancing(sourcePass),
                    "Retained-MONO capture cannot acquire a procedural source service");
                var sourcePrograms = ShaderProgramLayout.Read(original, schema.EntrySize, version, true).TargetPrograms;
                var programs = ShaderProgramLayout.Read(execution, schema.EntrySize, version, true).TargetPrograms.ToList();
                var sourceNames = Items(sourcePass, "m_NameIndices").ToDictionary(row => Number(row, "second"), row => Text(row, "first"));
                string SourceName(long index) => sourceNames[index];
                var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(Field(source, "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
                var target = execution.Clone(); var form = Field(target, "m_ParsedForm");
                var textureBridge = ProjectRetainedMonoCaptureTexture(original, execution, target, headProof);
                var pass = Items(Items(form, "m_SubShaders").Single(), "m_Passes").Single();
                var names = Items(pass, "m_NameIndices").ToDictionary(row => Number(row, "second"), row => Text(row, "first"));
                string Name(long index) => names[index];
                var markers = names.Where(row => row.Value == "ASSET_PIPELINE_COMPATIBILITY").ToArray();
                Require(markers.Length == 1 && markers[0].Key <= ushort.MaxValue,
                    "Retained-MONO capture lost its exact source compatibility selector");
                var aliasNames = new Dictionary<string, string>(StringComparer.Ordinal) {
                    ["UnityPerCamera"] = "_ShaderConversion_MonoCaptureCamera_" + expectedExecutionHash,
                    ["UnityPerFrame"] = "_ShaderConversion_MonoCaptureFrame_" + expectedExecutionHash
                };
                var aliasIndices = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var alias in aliasNames.Values)
                {
                    Require(!names.Values.Contains(alias) && !Items(Field(form, "m_PropInfo"), "m_Props").Any(property => Text(property, "m_Name") == alias),
                        "Retained-MONO capture camera alias collides with an authored name");
                    long index = names.Keys.Max() + 1;
                    Require(index <= ushort.MaxValue, "Retained-MONO capture alias exceeds the source name-index schema");
                    names.Add(index, alias); AppendPair(Array(Field(pass, "m_NameIndices")), alias, checked((int)index));
                    aliasIndices.Add(alias, index);
                }
                var stages = new List<CaptureMonoStage>();
                var fields = new Dictionary<string, Dictionary<string, RuntimeBufferParameter>>(StringComparer.Ordinal);
                foreach (string stageName in new[] { "progVertex", "progFragment" })
                {
                    int kind = stageName == "progVertex" ? 1 : 0;
                    var origins = headProof.SelectedOccurrences.Where(row => row.Stage == kind).ToArray();
                    var expected = new HashSet<int>(origins.SelectMany(row => row.Source.PairedMonoProgramIndices));
                    var records = Items(Field(sourcePass, stageName), "m_SubPrograms");
                    for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
                    {
                        var record = records[recordIndex]; int index = checked((int)Number(record, "m_BlobIndex"));
                        if (!expected.Contains(index)) continue;
                        var global = Items(record, schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices").Select(Number).Select(SourceName).ToArray();
                        var local = schema.EntrySize == 8 ? new string[0] : Items(record, "m_LocalKeywordIndices").Select(Number).Select(SourceName).ToArray();
                        var keys = new HashSet<string>(global.Concat(local), StringComparer.Ordinal);
                        Require(!keys.Any(CaptureUnsupportedSelector) && !keys.Contains("ASSET_PIPELINE_COMPATIBILITY"),
                            "Retained-MONO capture source has another stereo or object-instancing selector");
                        int tier = checked((int)Number(record, "m_ShaderHardwareTier"));
                        var program = UnityProgram.Parse(sourcePrograms[index]);
                        var associated = origins.Where(row => row.Source.PairedMonoProgramIndices.Contains(index)
                            && row.Tier == tier && row.Source.Plan.Stage == kind
                            && CaptureSameFeatures(keys, row.RequiredKeywords)).ToArray();
                        Require(associated.Length != 0 && index >= 0 && index < report.OriginalProgramCount
                            && program.ProgramType == Number(record, "m_GpuProgramType")
                            && program.Keywords.SequenceEqual(global) && program.LocalKeywords.SequenceEqual(local),
                            "Retained-MONO capture record lacks its exact source model/tier/feature lineage");
                        Require(!DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                            "Retained-MONO capture has no qualified RDEF name rewrite");
                        RequirePreserved(UnityBindings.Rewrite(program, record, SourceName, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                            "Retained-MONO capture source metadata and complete program envelope disagree");
                        var layout = OriginalSpiSourceLayout.Read(record, SourceName, kind, false);
                        Require(!layout.Plan.Stereo && !layout.Plan.StereoBuffer.HasValue && !layout.Plan.BaseBuffer.HasValue
                            && !layout.Plan.StructuredBufferRegister.HasValue && layout.Plan.Buffers.All(bank => bank.ElementStrideRows == 0),
                            "Retained-MONO capture needs a separate source instance or structured resource service");
                        var validation = D3D11Original2021Source.Preserve(program.Dxbc, layout.Plan);
                        Require(validation.Success && validation.Program.SequenceEqual(program.Dxbc),
                            "Retained-MONO capture source read/dispatch proof failed: " + string.Join("; ", validation.Diagnostics));
                        var materialBanks = CaptureMaterialBanks(layout, properties, headProof.CaptureTextureName);
                        RequireCaptureDrawBank(layout, properties);
                        var captureSamplers = RequireCaptureMonoTextures(layout, properties, program.Dxbc, headProof.CaptureTextureName);
                        var appended = OriginalSpiSourcePreservation.AppendedRecord(record, schema.EntrySize, markers[0].Key, programs.Count, false);
                        var renamed = UnityProgram.Parse(sourcePrograms[index]);
                        renamed.Keywords = renamed.Keywords.Concat(new[] { "ASSET_PIPELINE_COMPATIBILITY" }).ToArray();
                        var edits = new List<BufferBindingEdit>();
                        foreach (var bank in layout.Buffers.Where(bank => aliasNames.ContainsKey(bank.Layout.SourceBufferName)))
                        {
                            string sourceBank = bank.Layout.SourceBufferName;
                            RequireCaptureMonoCameraBank(bank.Layout, properties);
                            if (!fields.TryGetValue(sourceBank, out var union)) fields.Add(sourceBank, union = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal));
                            foreach (var member in bank.Layout.Members)
                            {
                                var field = member.Parameter;
                                if (union.TryGetValue(field.Semantic, out var prior)) Require(Same(prior, field), "Retained-MONO capture camera cohorts disagree on a field");
                                else union.Add(field.Semantic, field);
                            }
                            var edit = new BufferBindingEdit { SourceName = sourceBank, TargetName = aliasNames[sourceBank], TargetSize = bank.Layout.ByteSize };
                            edits.Add(edit);
                            foreach (string field in new[] { "m_ConstantBuffers", "m_ConstantBufferBindings" })
                            {
                                var groups = Items(appended, field).Where(group => Name(Number(group, "m_NameIndex")) == sourceBank).ToArray();
                                Require(groups.Length == 1, "Retained-MONO capture source group/binding association differs");
                                SetNumber(Field(groups[0], "m_NameIndex"), aliasIndices[edit.TargetName]);
                            }
                        }
                        renamed.Bindings = UnityBindings.Rewrite(renamed, record, SourceName, edits, new HashSet<string>());
                        RequirePreserved(renamed.Dxbc.SequenceEqual(program.Dxbc)
                            && UnityBindings.Rewrite(renamed, appended, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(renamed.Bindings),
                            "Retained-MONO capture alias changed DXBC or metadata/native bindings");
                        int executionRecord = Items(Field(pass, stageName), "m_SubPrograms").Count;
                        var encoded = renamed.Encode(); int privateProgram = programs.Count; programs.Add(encoded);
                        var array = Array(Field(Field(pass, stageName), "m_SubPrograms"));
                        ReplaceArray(array, array.Children.Concat(new[] { appended }).ToList());
                        stages.Add(new CaptureMonoStage(kind, tier, recordIndex, executionRecord, index, privateProgram,
                            record, appended, program, encoded, layout, materialBanks, validation.Report, associated, global, local, captureSamplers));
                    }
                    Require(expected.Count != 0 && expected.SetEquals(stages.Where(row => row.Kind == kind).Select(row => row.OriginalIndex))
                        && origins.All(origin => stages.Any(row => row.Origins.Contains(origin))),
                        "Retained-MONO capture omits an authenticated source stage or selector cohort");
                }
                Require(stages.Count != 0 && stages.Count <= 4096 && fields.ContainsKey("UnityPerFrame")
                    && fields["UnityPerFrame"].ContainsKey("unity_MatrixVP"), "Retained-MONO capture has no complete bounded current VP family");
                var pairs = CaptureMonoPairs(stages, headProof);
                var banks = fields.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => new RuntimeBufferPlan(row.Key,
                    aliasNames[row.Key], row.Key == "UnityPerCamera" ? 144 : 368,
                    System.Array.AsReadOnly(row.Value.Values.OrderBy(field => field.ByteOffset).ToArray()), RuntimeBufferLifetime.Camera)).ToArray();
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(programs);
                string shaderName = "Hidden/ShaderConversion/MonoCamera/" + expectedExecutionHash;
                Field(target, "m_Name").AsString = Field(form, "m_Name").AsString = shaderName;
                var retained = new PreparedMonoCaptureSource(report, headProof, expectedExecutionHash, stages, pairs, textureBridge);
                return new PreparedMonoCameraAliasProof(original, execution, target, report, banks, pairs.Length, stages.Count, retained);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static bool CaptureUnsupportedSelector(string key) => key == "STEREO_INSTANCING_ON" || key == "UNITY_SINGLE_PASS_STEREO"
            || key == "STEREO_MULTIVIEW_ON" || key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON";
        private static bool CaptureSameFeatures(HashSet<string> mono, IReadOnlyList<string> paired)
            => mono.SetEquals(paired.Where(key => key != "STEREO_INSTANCING_ON" && key != "ASSET_PIPELINE_COMPATIBILITY"));

        private static RuntimeNativeBufferPlan[] CaptureMaterialBanks(OriginalSpiSourceLayout layout,
            IReadOnlyDictionary<string, AssetTypeValueField> properties, string capture)
        {
            var banks = new List<RuntimeNativeBufferPlan>();
            foreach (var bank in layout.Buffers.Where(bank => bank.Layout.SourceBufferName != "UnityPerDraw"
                && bank.Layout.SourceBufferName != "UnityPerCamera" && bank.Layout.SourceBufferName != "UnityPerFrame"))
            {
                Require(!bank.Layout.SourceBufferName.StartsWith("Unity", StringComparison.Ordinal)
                    && !bank.Layout.SourceBufferName.StartsWith("_ShaderConversion_", StringComparison.Ordinal)
                    && bank.Layout.Members.Count != 0, "Retained-MONO capture has another unowned native group");
                foreach (var member in bank.Layout.Members)
                {
                    var field = member.Parameter;
                    if (field.Semantic == capture + "_TexelSize")
                    {
                        Require(bank.Layout.SourceBufferName == "$Globals" && !properties.ContainsKey(capture)
                            && !properties.ContainsKey(field.Semantic) && field.NumericType == UnityShaderNumericType.Float32
                            && field.ComponentCount == 4 && field.MatrixRows == 0 && field.ArrayCount == 0 && field.ByteOffset % 16 == 0,
                            "Retained-MONO capture texel size lacks its exact unexposed native field/resource association");
                        continue;
                    }
                    Require(!field.Semantic.StartsWith("unity_", StringComparison.Ordinal)
                        && !NativeSoleCameraBufferSchema.CameraFields().Any(camera => camera.Semantic == field.Semantic)
                        && field.NumericType == UnityShaderNumericType.Float32 && field.MatrixRows == 0 && field.ArrayCount == 0
                        && field.ComponentCount >= 1 && field.ComponentCount <= 4,
                        "Retained-MONO capture needs an additional current/global/texel-size input proof");
                    bool property = properties.TryGetValue(field.Semantic, out var declaration)
                        && (Number(declaration, "m_Type") == 0 || Number(declaration, "m_Type") == 1 || (Number(declaration, "m_Type") == 2 || Number(declaration, "m_Type") == 3)
                            && field.ComponentCount == 1);
                    bool transform = field.ComponentCount == 4 && field.Semantic.EndsWith("_ST", StringComparison.Ordinal)
                        && properties.TryGetValue(field.Semantic.Substring(0, field.Semantic.Length - 3), out var texture)
                        && Number(texture, "m_Type") == 4;
                    Require(property || transform, "Retained-MONO capture native field has no exact authored Material property: " + field.Semantic);
                }
                banks.Add(new RuntimeNativeBufferPlan(bank.Layout.SourceBufferName, bank.Layout.ByteSize,
                    System.Array.AsReadOnly(bank.Layout.Members.Select(member => member.Parameter.Semantic == capture + "_TexelSize"
                        ? new RuntimeNativeBufferMember(member.Parameter, false, member.RequiredValue)
                        : new RuntimeNativeBufferMember(member.Parameter, true, null)).ToArray())));
            }
            return banks.ToArray();
        }

        private static void RequireCaptureDrawBank(OriginalSpiSourceLayout layout, IReadOnlyDictionary<string, AssetTypeValueField> properties)
        {
            var bank = layout.Buffers.SingleOrDefault(row => row.Layout.SourceBufferName == "UnityPerDraw");
            if (bank == null) return;
            Require((bank.Layout.ByteSize == 160 || bank.Layout.ByteSize == 176) && bank.Layout.Members.Count != 0
                && bank.Layout.Members.All(member => !properties.ContainsKey(member.Parameter.Semantic)
                    && member.Parameter.NumericType == UnityShaderNumericType.Float32 && member.Parameter.ArrayCount == 0
                    && (member.Parameter.MatrixRows == 4 && member.Parameter.ComponentCount == 4
                        && (member.Parameter.Semantic == "unity_ObjectToWorld" && member.Parameter.ByteOffset == 0
                            || member.Parameter.Semantic == "unity_WorldToObject" && member.Parameter.ByteOffset == 64)
                        || member.Parameter.Semantic == "unity_WorldTransformParams" && member.Parameter.ByteOffset == 144
                            && member.Parameter.MatrixRows == 0 && member.Parameter.ComponentCount == 4)),
                "Retained-MONO capture has another engine-owned per-draw layout or authored override");
        }

        private static void RequireCaptureMonoCameraBank(RuntimeNativeBufferPlan bank, IReadOnlyDictionary<string, AssetTypeValueField> properties)
        {
            Require(bank.Members.Count != 0 && bank.Members.All(member => !properties.ContainsKey(member.Parameter.Semantic)
                && (bank.SourceBufferName == "UnityPerCamera" && bank.ByteSize == 144 && NativeSoleCameraBufferSchema.IsCameraField(member.Parameter)
                    || bank.SourceBufferName == "UnityPerFrame" && bank.ByteSize == 368 && member.Parameter.Semantic == "unity_MatrixVP"
                        && member.Parameter.ByteOffset == 272 && member.Parameter.NumericType == UnityShaderNumericType.Float32
                        && member.Parameter.MatrixRows == 4 && member.Parameter.ComponentCount == 4 && member.Parameter.ArrayCount == 0)),
                "Retained-MONO capture camera field lacks an exact existing current producer ABI");
        }

        private static int[] RequireCaptureMonoTextures(OriginalSpiSourceLayout layout, IReadOnlyDictionary<string, AssetTypeValueField> properties,
            byte[] code, string capture)
        {
            var sampled = new List<int>();
            foreach (var texture in layout.Textures)
            {
                if (texture.BindingName == capture)
                {
                    Require(layout.Plan.Stage == 0 && texture.UnityDimension == 2 && texture.SamplerRegister >= 0,
                        "Retained-MONO capture requires a genuine ordinary pixel Texture2D source");
                    D3D11OptionalFloatTexture.RequireTexture2D(code, 0, texture.Register);
                    var samplers = D3D11TextureSamplerBindings.ReadPixelTextureSamplers(code, layout.Plan.Textures, layout.Plan.Samplers, texture.Register);
                    Require(samplers.Count == 1 && samplers[0] == texture.SamplerRegister,
                        "Retained-MONO capture sampler differs from its exact source metadata");
                    sampled.AddRange(samplers);
                }
                else Require(texture.UnityDimension >= 2 && texture.UnityDimension <= 4
                    && properties.TryGetValue(texture.BindingName, out var property) && Number(property, "m_Type") == 4
                    && Number(Field(property, "m_DefTexture"), "m_TexDim") == texture.UnityDimension,
                    "Retained-MONO capture has another unowned native texture resource");
            }
            return sampled.Distinct().OrderBy(value => value).ToArray();
        }

        private static Tuple<CaptureMonoStage, CaptureMonoStage>[] CaptureMonoPairs(List<CaptureMonoStage> stages, OriginalSpiCaptureCameraAliasProof head)
        {
            var vertices = stages.Where(row => row.Kind == 1).ToArray(); var pixels = stages.Where(row => row.Kind == 0).ToArray();
            var common = new HashSet<string>(vertices.SelectMany(row => row.Keys), StringComparer.Ordinal);
            common.IntersectWith(pixels.SelectMany(row => row.Keys));
            bool Same(CaptureMonoStage a, CaptureMonoStage b) => a.Tier == b.Tier && a.Program.ProgramType % 2 == b.Program.ProgramType % 2
                && !common.Any(key => a.Keys.Contains(key) != b.Keys.Contains(key));
            var headPairs = new HashSet<Tuple<int, int>>();
            foreach (var vertex in head.SelectedOccurrences.Where(row => row.Stage == 1))
                foreach (var pixel in head.SelectedOccurrences.Where(row => row.Stage == 0 && row.Tier == vertex.Tier))
                {
                    try { head.ValidateSelection(new[] { vertex.ProgramIndex, pixel.ProgramIndex }); }
                    catch (System.IO.InvalidDataException) { continue; }
                    headPairs.Add(Tuple.Create(vertex.ProgramIndex, pixel.ProgramIndex));
                }
            Require(headPairs.Count == head.LinkedPairs, "Retained-MONO capture lost its complete head pair authority");
            bool Linked(OriginalSpiCaptureCameraOccurrence a, OriginalSpiCaptureCameraOccurrence b)
                => headPairs.Contains(Tuple.Create(a.ProgramIndex, b.ProgramIndex));
            var pairs = vertices.SelectMany(vertex => pixels.Where(pixel => Same(vertex, pixel))
                .Select(pixel => Tuple.Create(vertex, pixel))).Take(2049).ToArray();
            Require(pairs.Length != 0 && pairs.Length <= 2048 && stages.All(row => pairs.Any(pair => pair.Item1 == row || pair.Item2 == row))
                && pixels.Any(row => row.CaptureSamplers.Length != 0), "Retained-MONO capture lacks its complete bounded linked selector family or capture sample");
            Require(pairs.All(pair => pair.Item1.Origins.Any(vertex => pair.Item2.Origins.Any(pixel => Linked(vertex, pixel)))),
                "Retained-MONO capture has a compatible native pair without exact head source-link authority");
            Require(headPairs.All(headPair => pairs.Any(pair => pair.Item1.Origins.Any(origin => origin.ProgramIndex == headPair.Item1)
                && pair.Item2.Origins.Any(origin => origin.ProgramIndex == headPair.Item2))),
                "Retained-MONO capture omits a head-linked source selector pair");
            foreach (var pair in pairs)
            {
                var link = D3D11Original2021Source.ValidateLink(pair.Item1.Program.Dxbc, pair.Item1.Layout.Plan, pair.Item2.Program.Dxbc, pair.Item2.Layout.Plan);
                Require(link.Success, "Retained-MONO capture source link failed: " + string.Join("; ", link.Diagnostics));
            }
            return pairs;
        }

        internal sealed class CaptureMonoStage
        {
            internal readonly int Kind, Tier, SourceRecord, ExecutionRecord, OriginalIndex, PrivateIndex;
            internal readonly AssetTypeValueField Record, PrivateRecord;
            internal readonly UnityProgram Program;
            internal readonly byte[] PrivateProgram;
            internal readonly OriginalSpiSourceLayout Layout;
            internal readonly RuntimeNativeBufferPlan[] MaterialBanks;
            internal readonly StageConversionReport Validation;
            internal readonly OriginalSpiCaptureCameraOccurrence[] Origins;
            internal readonly string[] Global, Local;
            internal readonly HashSet<string> Keys;
            internal readonly int[] CaptureSamplers;
            internal CaptureMonoStage(int kind, int tier, int sourceRecord, int executionRecord, int originalIndex, int privateIndex,
                AssetTypeValueField record, AssetTypeValueField privateRecord, UnityProgram program, byte[] privateProgram,
                OriginalSpiSourceLayout layout, RuntimeNativeBufferPlan[] materialBanks, StageConversionReport validation,
                OriginalSpiCaptureCameraOccurrence[] origins, string[] global, string[] local, int[] captureSamplers)
            {
                Kind = kind; Tier = tier; SourceRecord = sourceRecord; ExecutionRecord = executionRecord; OriginalIndex = originalIndex; PrivateIndex = privateIndex;
                Record = record; PrivateRecord = privateRecord; Program = program; PrivateProgram = privateProgram; Layout = layout; MaterialBanks = materialBanks;
                Validation = validation; Origins = origins; Global = global; Local = local; CaptureSamplers = captureSamplers;
                Keys = new HashSet<string>(global.Concat(local), StringComparer.Ordinal);
            }
        }
    }
}
