using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The caller supplies a separately authenticated prepared execution role. This
    // proof grants only conditional instance0 mono execution, never root admission.
    internal sealed partial class PreparedMonoCameraAliasProof
    {
        private readonly PreparedShaderTreeSnapshot projected;
        internal readonly ShaderConversionReport Report;
        internal readonly PreparedMonoCaptureSource RetainedCapture;
        internal readonly string OriginalShaderSha256, ExecutionShaderSha256, MonoShaderSha256;
        internal readonly string SubshaderIdentityInputSha256, SubshaderIdentityTagName, SubshaderIdentityTagValue;
        internal readonly IReadOnlyList<RuntimeBufferPlan> Banks;
        internal readonly int LinkedPairs, StageOccurrences, ExecutionPassCount;
        internal const int PhysicalInstance = 0, InstanceMultiplier = 1, TargetSlice = 0;
        internal const bool RequiresDirectStaticDraw = true;

        private PreparedMonoCameraAliasProof(AssetTypeValueField original, AssetTypeValueField execution,
            AssetTypeValueField projected, ShaderConversionReport report, RuntimeBufferPlan[] banks, int pairs, int occurrences, PreparedMonoCaptureSource retainedCapture = null)
        {
            RetainedCapture = retainedCapture;
            // All three proof builders transfer their private execution clone here.
            Report = report;
            OriginalShaderSha256 = Hash(original.WriteToByteArray(false)); ExecutionShaderSha256 = Hash(execution.WriteToByteArray(false));
            SubshaderIdentityInputSha256 = Hash(projected.WriteToByteArray(false));
            SubshaderIdentityTagName = "ShaderConversionMonoSubshader_" + ExecutionShaderSha256;
            SubshaderIdentityTagValue = "0:" + SubshaderIdentityInputSha256;
            var sub = Items(Field(projected, "m_ParsedForm"), "m_SubShaders").Single();
            var passes = Items(sub, "m_Passes");
            var tags = new[] { Field(sub, "m_Tags") }.Concat(passes.Select(pass => Field(Field(pass, "m_State"), "m_Tags")));
            Require(!tags.SelectMany(owner => Items(owner, "tags")).Any(tag =>
                Text(tag, "first").Equals(SubshaderIdentityTagName, StringComparison.OrdinalIgnoreCase)),
                "Mono primary identity key collides with an existing Shader tag");
            AppendPair(Array(Field(Field(sub, "m_Tags"), "tags")), SubshaderIdentityTagName, SubshaderIdentityTagValue);
            this.projected = new PreparedShaderTreeSnapshot(projected);
            MonoShaderSha256 = this.projected.Sha256; Banks = System.Array.AsReadOnly(banks);
            LinkedPairs = pairs; StageOccurrences = occurrences;
            ExecutionPassCount = passes.Count;
        }
        // Only cold archive and dependency-graph publication need an editable tree.
        internal AssetTypeValueField CopyPrivateTree() => projected.CopyTree();

        internal static PreparedMonoCameraAliasProof Create(AssetTypeValueField original, AssetTypeValueField execution,
            ShaderConversionReport report, string version, bool bigEndian, string expectedExecutionHash)
        {
            if (original == null || execution == null || report == null) throw new ArgumentNullException();
            Require(!bigEndian && Hash(execution.WriteToByteArray(false)) == expectedExecutionHash,
                "Mono camera aliasing needs the exact authenticated little-endian prepared execution Shader");
            try
            {
                var schema = ShaderSerializationSchema.Read(execution);
                Require(!schema.IsPlayer, "Mono camera aliasing needs complete prepared-role metadata");
                var sourcePrograms = ShaderProgramLayout.Read(original, schema.EntrySize, version, true).TargetPrograms;
                var programs = ShaderProgramLayout.Read(execution, schema.EntrySize, version, true).TargetPrograms.ToArray();
                Require(report.OriginalProgramCount > 0 && sourcePrograms.Count == report.OutputProgramCount && programs.Length == sourcePrograms.Count
                    && programs.Take(report.OriginalProgramCount).Select((bytes, index) => bytes.SequenceEqual(sourcePrograms[index])).All(same => same),
                    "Mono camera execution changed its complete original program prefix");
                var target = execution.Clone(); var form = Field(target, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders"); var passes = subs.Count == 1 ? Items(subs[0], "m_Passes") : null;
                Require(passes != null && passes.Count >= 1 && passes.Count <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount && passes.All(pass => Number(pass, "m_Type") == 0
                    && Number(pass, "m_ProgramMask") == 6
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Where(name => pass.Children.Any(field => field.FieldName == name))
                        .All(name => Items(Field(pass, name), "m_SubPrograms").Count == 0)),
                    "Mono camera execution requires a complete bounded prepared vertex/fragment family");
                string alias = "_ShaderConversion_MonoCamera_" + expectedExecutionHash;
                var materialArrays = new HashSet<string>(Items(Field(form, "m_PropInfo"), "m_Props")
                    .Where(property => Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 5)
                    .Select(property => Text(property, "m_Name")), StringComparer.Ordinal);
                var stages = new List<Stage>();
                var fields = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
                string cameraName = null; int cameraBytes = 0;
                var changedPrograms = new Dictionary<int, byte[]>();
                for (int executionPass = 0; executionPass < passes.Count; executionPass++)
                {
                    var pass = passes[executionPass];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    string Name(long index) => names[index];
                    Require(!names.Values.Contains(alias) && !Items(Field(form, "m_PropInfo"), "m_Props").Any(property => Text(property, "m_Name") == alias),
                        "Mono camera alias would replace a source name or Material property");
                    long aliasIndex = names.Keys.Max() + 1;
                    Require(aliasIndex <= ushort.MaxValue, "Mono camera alias exceeds the retained keyword/name-index schema");
                    names.Add(aliasIndex, alias); AppendPair(Array(Field(pass, "m_NameIndices")), alias, checked((int)aliasIndex));
                    foreach (string stageName in new[] { "progVertex", "progFragment" })
                    {
                        int kind = stageName == "progVertex" ? 1 : 0;
                        foreach (var record in Items(Field(pass, stageName), "m_SubPrograms"))
                        {
                            var keys = Keywords(record, Name);
                            if (!keys.Contains("ASSET_PIPELINE_COMPATIBILITY") || !keys.Contains("STEREO_INSTANCING_ON")) continue;
                            Require(!keys.Any(key => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON" || key == "INSTANCING_ON"
                                || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON"),
                                "Mono camera execution cannot admit object/procedural instancing or another stereo selector");
                            int index = checked((int)Number(record, "m_BlobIndex"));
                            Require(index >= report.OriginalProgramCount && index < programs.Length,
                                "Mono camera execution must select an authenticated appended program");
                            var program = UnityProgram.Parse(programs[index]);
                            Require(!DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                                "Mono camera aliasing has no qualified RDEF-name rewrite; that source remains held");
                            RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                                "Mono camera source metadata and full envelope disagree");
                            var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, kind, true, false, false, program.Dxbc);
                            Require(!layout.Plan.BaseBuffer.HasValue && !layout.Plan.StructuredBufferRegister.HasValue && layout.Arrays.Count == 0
                                && !layout.Textures.Any(texture => texture.UnityDimension == 5 && !materialArrays.Contains(texture.BindingName)),
                                "Mono camera execution needs a separate producer for original instance banks or texture arrays without an authored property");
                            var cameras = layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityStereoViewBuffer"
                                || bank.Layout.SourceBufferName == "UnityStereoGlobals").ToArray();
                            Require(cameras.Length <= 1, "Mono camera source has ambiguous camera banks");
                            var camera = cameras.SingleOrDefault(); var rows = new List<StereoRowMapping>();
                            if (camera != null)
                            {
                                string sourceName = camera.Layout.SourceBufferName;
                                int sourceBytes = sourceName == "UnityStereoGlobals" ? 1088 : 1056;
                                Require(camera.Layout.ByteSize == sourceBytes && camera.Layout.Members.Count != 0
                                    && (cameraName == null || cameraName == sourceName && cameraBytes == sourceBytes),
                                    "Mono camera source must retain one exact typed current or original camera ABI");
                                cameraName = sourceName; cameraBytes = sourceBytes;
                                foreach (var member in camera.Layout.Members)
                                {
                                    var field = member.Parameter; RequireCameraField(field, sourceName);
                                    if (fields.TryGetValue(field.Semantic, out var prior)) Require(Same(field, prior), "Mono camera field layouts differ across cohorts");
                                    else fields.Add(field.Semantic, field);
                                    rows.Add(new StereoRowMapping(field.ByteOffset / 16, field.MatrixRows == 4 ? 8 : 2, field.ByteOffset / 16));
                                }
                            }
                            foreach (var eye in layout.Buffers.Where(bank => bank.Layout.SourceBufferName == "UnityStereoEyeIndex"))
                                D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(program.Dxbc, kind, eye.Register);
                            var plan = new OriginalSpiPipelineStagePlan(kind, true, layout.Plan.Buffers, layout.Plan.Textures, layout.Plan.Samplers,
                                camera?.Register, rows, null);
                            stages.Add(new Stage(executionPass, kind, checked((int)Number(record, "m_ShaderHardwareTier")), keys, program.Dxbc, plan));
                            if (camera == null) continue;
                            var edit = new BufferBindingEdit { SourceName = camera.Layout.SourceBufferName, TargetName = alias, TargetSize = camera.Layout.ByteSize };
                            var renamed = UnityProgram.Parse(programs[index]);
                            renamed.Bindings = UnityBindings.Rewrite(renamed, record, Name, new[] { edit }, new HashSet<string>());
                            var groups = Items(record, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == edit.SourceName).ToArray();
                            var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(Number(binding, "m_NameIndex")) == edit.SourceName).ToArray();
                            Require(groups.Length == 1 && bindings.Length == 1 && Number(bindings[0], "m_Index") == camera.Register,
                                "Mono camera source declaration/register association changed");
                            SetNumber(Field(groups[0], "m_NameIndex"), aliasIndex); SetNumber(Field(bindings[0], "m_NameIndex"), aliasIndex);
                            RequirePreserved(renamed.Dxbc.SequenceEqual(program.Dxbc)
                                && UnityBindings.Rewrite(renamed, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(renamed.Bindings),
                                "Mono camera alias changed DXBC instructions/signatures or its full renamed metadata/envelope association");
                            var encoded = renamed.Encode();
                            if (changedPrograms.TryGetValue(index, out var existing)) RequirePreserved(existing.SequenceEqual(encoded), "Mono camera occurrences disagree on one shared program envelope");
                            else changedPrograms.Add(index, encoded);
                        }
                    }
                }
                Require(stages.Count != 0 && stages.Count <= 4096 && fields.ContainsKey("unity_StereoMatrixVP"),
                    "Mono camera execution has no complete bounded prepared VP family");
                var vertices = stages.Where(stage => stage.Kind == 1).ToArray(); var pixels = stages.Where(stage => stage.Kind == 0).ToArray();
                var common = Enumerable.Range(0, passes.Count).ToDictionary(pass => pass, pass =>
                {
                    var keys = new HashSet<string>(vertices.Where(stage => stage.Pass == pass).SelectMany(stage => stage.Keys), StringComparer.Ordinal);
                    keys.IntersectWith(pixels.Where(stage => stage.Pass == pass).SelectMany(stage => stage.Keys));
                    return keys;
                });
                string Key(Stage stage) => stage.Pass + "/" + stage.Tier + "/" + string.Concat(stage.Keys.Where(common[stage.Pass].Contains).OrderBy(key => key, StringComparer.Ordinal)
                    .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
                var pixelGroups = pixels.GroupBy(Key).ToDictionary(group => group.Key, group => group.ToArray());
                var pairs = vertices.SelectMany(vertex => pixelGroups.TryGetValue(Key(vertex), out var matches)
                    ? matches.Select(pixel => Tuple.Create(vertex, pixel)) : Enumerable.Empty<Tuple<Stage, Stage>>()).Take(2049).ToArray();
                var paired = new HashSet<Stage>(pairs.SelectMany(pair => new[] { pair.Item1, pair.Item2 }));
                Require(pairs.Length != 0 && pairs.Length <= 2048 && stages.All(paired.Contains)
                    && Enumerable.Range(0, passes.Count).All(pass => stages.Any(stage => stage.Pass == pass && stage.Kind == 1)
                        && stages.Any(stage => stage.Pass == pass && stage.Kind == 0)), "Mono camera execution lacks complete same-tier selector pairs");
                foreach (var pair in pairs)
                {
                    var result = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { pair.Item1.Bytes, pair.Item2.Bytes },
                        new[] { pair.Item1.Plan, pair.Item2.Plan }, out _);
                    Require(result.Success, "Mono camera physical-eye/native-read/fragment link proof failed: " + string.Join("; ", result.Diagnostics));
                }
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                foreach (var changed in changedPrograms) output[changed.Key] = changed.Value;
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                string shaderName = "Hidden/ShaderConversion/MonoCamera/" + expectedExecutionHash;
                Field(target, "m_Name").AsString = Field(form, "m_Name").AsString = shaderName;
                var banks = new[] { new RuntimeBufferPlan(cameraName, alias, cameraBytes,
                    System.Array.AsReadOnly(fields.Values.OrderBy(field => field.ByteOffset).ToArray()), RuntimeBufferLifetime.Camera) };
                return new PreparedMonoCameraAliasProof(original, execution, target, report, banks, pairs.Length, stages.Count);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static void RequireCameraField(RuntimeBufferParameter field, string sourceName)
        {
            Require(field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 2,
                "Mono camera fields require their exact two-element Float32 declaration");
            if (sourceName == "UnityStereoGlobals")
            {
                bool position = field.Semantic == "unity_StereoWorldSpaceCameraPos" && field.ByteOffset == 1024
                    && field.ComponentCount == 3 && field.MatrixRows == 0;
                bool matrix = field.ComponentCount == 4 && field.MatrixRows == 4
                    && (field.Semantic == "unity_StereoMatrixP" && field.ByteOffset == 0
                        || field.Semantic == "unity_StereoMatrixV" && field.ByteOffset == 128
                        || field.Semantic == "unity_StereoMatrixVP" && field.ByteOffset == 384);
                Require(position || matrix, "Original mono camera field lacks its exact 1088-byte ABI and existing current producer");
                return;
            }
            if (field.Semantic == "unity_StereoWorldSpaceCameraPos")
            { Require(field.ByteOffset == 1024 && field.ComponentCount == 3 && field.MatrixRows == 0, "Mono camera position ABI changed"); return; }
            var names = new[] { "unity_StereoMatrixP", "unity_StereoMatrixInvP", "unity_StereoMatrixV", "unity_StereoMatrixInvV",
                "unity_StereoMatrixVP", "unity_StereoMatrixInvVP", "unity_StereoCameraProjection", "unity_StereoCameraInvProjection" };
            int index = System.Array.IndexOf(names, field.Semantic);
            Require(index >= 0 && field.ByteOffset == index * 128 && field.ComponentCount == 4 && field.MatrixRows == 4,
                "Mono camera matrix semantic/type/extent differs from the pinned current bank");
        }
        private static bool Same(RuntimeBufferParameter first, RuntimeBufferParameter second)
            => first.Semantic == second.Semantic && first.ByteOffset == second.ByteOffset && first.ComponentCount == second.ComponentCount
                && first.MatrixRows == second.MatrixRows && first.ArrayCount == second.ArrayCount && first.NumericType == second.NumericType;
        private static HashSet<string> Keywords(AssetTypeValueField record, Func<long, string> name)
            => new HashSet<string>(record.Children.Where(child => child.FieldName == "m_KeywordIndices" || child.FieldName == "m_GlobalKeywordIndices" || child.FieldName == "m_LocalKeywordIndices")
                .SelectMany(child => Items(record, child.FieldName)).Select(Number).Select(name), StringComparer.Ordinal);
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))); }
        private sealed class Stage
        {
            internal readonly int Pass, Kind, Tier; internal readonly HashSet<string> Keys; internal readonly byte[] Bytes; internal readonly OriginalSpiPipelineStagePlan Plan;
            internal Stage(int pass, int kind, int tier, HashSet<string> keys, byte[] bytes, OriginalSpiPipelineStagePlan plan)
            { Pass = pass; Kind = kind; Tier = tier; Keys = keys; Bytes = bytes; Plan = plan; }
        }
    }
}
