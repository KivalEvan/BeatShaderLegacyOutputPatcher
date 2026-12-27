using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The Unity caller first authenticates the complete native-authored family. This
    // additional proof closes its sole color role over private current-camera banks.
    internal sealed class NativeAuthoredSoleCameraProof
    {
        private readonly AssetTypeValueField projected;
        internal readonly string SourceShaderSha256, ExecutionShaderSha256;
        internal readonly IReadOnlyList<RuntimeBufferPlan> CameraBufferPlans;
        internal readonly IReadOnlyList<string> NativeBufferNames;
        internal readonly string SourceLightModeTagName, SourceLightMode;
        internal readonly int LinkedPairs, StageOccurrences;
        internal const string StereoKeyword = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        internal const string StereoAlias = "_ShaderConversion_NativeSoleCamera_1056";

        private NativeAuthoredSoleCameraProof(AssetTypeValueField source, AssetTypeValueField target,
            RuntimeBufferPlan[] plans, string[] nativeBuffers, string tagKey, string mode, int pairs, int occurrences)
        {
            projected = target.Clone(); SourceShaderSha256 = Hash(source.WriteToByteArray(false));
            ExecutionShaderSha256 = Hash(target.WriteToByteArray(false)); CameraBufferPlans = System.Array.AsReadOnly(plans);
            NativeBufferNames = System.Array.AsReadOnly(nativeBuffers); SourceLightModeTagName = tagKey; SourceLightMode = mode;
            LinkedPairs = pairs; StageOccurrences = occurrences;
        }
        internal AssetTypeValueField CopyPrivateTree() => projected.Clone();

        internal static NativeAuthoredSoleCameraProof Create(AssetTypeValueField source, ShaderConversionReport report,
            string version, bool bigEndian, IReadOnlyCollection<string> materialGroups,
            OriginalAuthoredSubshaderSelectionData verifiedPrimary = null, StructuralMaterialCameraRoleProof materialRole = null)
        {
            Require(!bigEndian && source != null && report != null && materialGroups != null && materialGroups.Count != 0,
                "Native sole-camera projection requires its authenticated little-endian complete Material family");
            try
            {
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer, "Native sole-camera projection requires complete editor metadata");
                var form = Field(source, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
                string fallback = Text(form, "m_FallbackName");
                var dependencies = Items(source, "m_Dependencies");
                Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1
                    && (verifiedPrimary != null || string.IsNullOrEmpty(fallback) && dependencies.Count == 0)
                    && Items(form, "m_Dependencies").Count == 0,
                    "Native sole-camera projection cannot replace another authored pass, dependency or fallback");
                if (verifiedPrimary != null)
                {
                    var tags = Items(Field(subs[0], "m_Tags"), "tags");
                    RequirePreserved((!string.IsNullOrEmpty(fallback) || dependencies.Count != 0) && fallback == verifiedPrimary.FallbackName
                        && verifiedPrimary.AuthoredSubshaderCount == 1 && verifiedPrimary.AuthoredPasses.Count == 1
                        && verifiedPrimary.DependencyRootCount == dependencies.Count && verifiedPrimary.TagValues.Count == 1
                        && verifiedPrimary.DependenciesSha256 == Hash(Field(source, "m_Dependencies").WriteToByteArray(false))
                        && verifiedPrimary.ParsedDependenciesSha256 == Hash(Field(form, "m_Dependencies").WriteToByteArray(false))
                        && dependencies.All(pointer => Number(pointer, "m_FileID") > 0 && Number(pointer, "m_PathID") != 0)
                        && report.RuntimeRequirements.Count(r => ReferenceEquals(r.AuthoredSubshaderSelection, verifiedPrimary)
                            && r.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind && r.BindingName == verifiedPrimary.TagName
                            && r.SubShaderIndex == 0 && r.PassIndex == 0) == 1
                        && tags.Count(tag => Text(tag, "first").Equals(verifiedPrimary.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                        && tags.Any(tag => Text(tag, "first") == verifiedPrimary.TagName && Text(tag, "second") == verifiedPrimary.TagValue),
                        "Native sole-camera private fallback omission differs from its exact verified authored primary");
                }
                var sourcePass = Items(subs[0], "m_Passes")[0];
                Require(Number(sourcePass, "m_Type") == 0 && Number(sourcePass, "m_ProgramMask") == 6
                    && !ShaderSerializationSchema.ProceduralInstancing(sourcePass)
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Where(name => sourcePass.Children.Any(child => child.FieldName == name))
                        .All(name => Items(Field(sourcePass, name), "m_SubPrograms").Count == 0),
                    "Native sole-camera projection requires the complete ordinary VS/PS role");
                var modeTags = Items(Field(Field(sourcePass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
                Require(modeTags.Length <= 1, "Native sole-camera source has ambiguous LightMode tags");
                string tagKey = modeTags.Length == 0 ? "LightMode" : Text(modeTags[0], "first");
                string mode = modeTags.Length == 0 ? "" : Text(modeTags[0], "second");
                Require(mode == "" || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase),
                    "Native sole-camera source has another scheduling role");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0
                    && report.StageConversions.Count == programs.Length - report.OriginalProgramCount,
                    "Native sole-camera source lacks complete original/appended program coverage");
                var target = source.Clone(); var pass = Items(Items(Field(target, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
                if (verifiedPrimary != null)
                {
                    Field(Field(target, "m_ParsedForm"), "m_FallbackName").AsString = "";
                    ReplaceArray(Array(Field(target, "m_Dependencies")), new List<AssetTypeValueField>());
                }
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                string Name(long index) => names[index];
                // A prepared structural role has already rebound its camera constants.
                // Accept only the exact private tree and its proved camera plans. The
                // unused variant names in m_NameIndices are not new binding requests.
                if (materialRole != null)
                    Require(verifiedPrimary == null && ReferenceEquals(report, materialRole.Report)
                        && materialRole.SelectedBufferPlans.All(plan => plan.SourceBufferName == "UnityPerCamera"
                            && plan.Lifetime == RuntimeBufferLifetime.Camera),
                        "Structural color requires its exact projected camera inputs");
                var aliases = materialRole != null ? new[] { StereoAlias } : new[] { StereoAlias, NativeSoleCameraBufferSchema.CameraAlias };
                Require(!aliases.Any(names.Values.Contains)
                    && !Items(Field(form, "m_PropInfo"), "m_Props").Any(property => aliases.Contains(Text(property, "m_Name"))),
                    "Native sole-camera aliases collide with authored names or properties");
                var aliasIndices = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (string alias in aliases)
                {
                    long index = names.Keys.Max() + 1;
                    Require(index <= ushort.MaxValue, "Native sole-camera alias exceeds the exact name-index schema");
                    names.Add(index, alias); AppendPair(Array(Field(pass, "m_NameIndices")), alias, checked((int)index)); aliasIndices.Add(alias, index);
                }
                var changed = new Dictionary<int, byte[]>(); var stages = new List<Stage>();
                var nativeBuffers = new HashSet<string>(StringComparer.Ordinal); bool needsCamera = false, needsStereo = false;
                foreach (string stageName in new[] { "progVertex", "progFragment" })
                {
                    int kind = stageName == "progVertex" ? 1 : 0;
                    foreach (var record in Items(Field(pass, stageName), "m_SubPrograms"))
                    {
                        var keys = Keywords(record, Name);
                        Require(!keys.Any(key => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON"
                            || key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON"),
                            "Native sole-camera source contains another stereo or executable object-instancing cohort");
                        if (!keys.Contains(Marker)) continue;
                        Require(keys.Contains(StereoKeyword), "Native sole-camera marked records must retain their exact SPI producer");
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        Require(index >= report.OriginalProgramCount && index < programs.Length,
                            "Native sole-camera selected record is not an authenticated appended program");
                        var program = UnityProgram.Parse(programs[index]);
                        Require(!DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                            "Native sole-camera aliases have no qualified RDEF name rewrite");
                        RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                            "Native sole-camera full metadata/envelope bindings disagree");
                        var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, kind, true, false, false, program.Dxbc);
                        Require(!layout.Plan.BaseBuffer.HasValue && !layout.Plan.StructuredBufferRegister.HasValue && layout.Arrays.Count == 0
                            && !layout.Textures.Any(texture => texture.UnityDimension == 5),
                            "Native sole-camera role needs another instance/structured/array resource producer");
                        var edits = new List<BufferBindingEdit>(); var rows = new List<StereoRowMapping>(); int? stereoRegister = null;
                        foreach (var bank in layout.Buffers)
                        {
                            string semantic = bank.Layout.SourceBufferName; nativeBuffers.Add(semantic);
                            if (semantic == "UnityPerDraw" || materialGroups.Contains(semantic)) continue;
                            if (semantic == "UnityPerFrame" || semantic == "UnityStereoEyeIndex")
                            {
                                D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(program.Dxbc, kind, bank.Register);
                                continue;
                            }
                            if (semantic == "UnityStereoViewBuffer")
                            {
                                Require(stereoRegister == null && bank.Layout.ByteSize == 1056 && bank.Layout.Members.Count != 0,
                                    "Native sole-camera paired bank is absent, ambiguous or has another ABI");
                                foreach (var member in bank.Layout.Members)
                                {
                                    Require(NativeSoleCameraBufferSchema.IsStereoField(member.Parameter),
                                        "Native sole-camera paired bank has an unqualified field: " + member.Parameter.Semantic);
                                    var field = member.Parameter;
                                    rows.Add(new StereoRowMapping(field.ByteOffset / 16, field.MatrixRows == 4 ? 8 : 2, field.ByteOffset / 16));
                                }
                                stereoRegister = bank.Register; needsStereo = true;
                                edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = StereoAlias, TargetSize = 1056 });
                                continue;
                            }
                            if (materialRole != null)
                            {
                                Require(materialRole.SelectedBufferPlans.Any(plan => plan.BindingName == semantic && plan.ByteSize == bank.Layout.ByteSize),
                                    "The selected material camera has an unproved input bank: " + semantic);
                                continue;
                            }
                            Require(semantic == "UnityPerCamera" && bank.Layout.ByteSize == 144
                                && bank.Layout.Members.All(member => NativeSoleCameraBufferSchema.IsCameraField(member.Parameter)),
                                "Native sole-camera role has another non-Material bank/layout: " + semantic + "/" + bank.Layout.ByteSize
                                    + " [" + string.Join(",", bank.Layout.Members.Select(member => member.Parameter.Semantic + "@" + member.Parameter.ByteOffset)) + "]");
                            // Converted source camera-position operands must use their typed same-eye bank.
                            // Its old declaration can remain, but no live scalar camera-position read is admitted.
                            RequireUnreadRow(program.Dxbc, kind, bank.Register, 4);
                            needsCamera = true;
                            edits.Add(new BufferBindingEdit { SourceName = semantic, TargetName = NativeSoleCameraBufferSchema.CameraAlias, TargetSize = 144 });
                        }
                        var plan = new OriginalSpiPipelineStagePlan(kind, true, layout.Plan.Buffers, layout.Plan.Textures,
                            layout.Plan.Samplers, stereoRegister, rows, null);
                        stages.Add(new Stage(kind, checked((int)Number(record, "m_ShaderHardwareTier")), keys, program.Dxbc, plan));
                        var renamed = UnityProgram.Parse(programs[index]);
                        renamed.Bindings = UnityBindings.Rewrite(renamed, record, Name, edits, new HashSet<string>());
                        foreach (var edit in edits)
                        {
                            var groups = Items(record, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == edit.SourceName).ToArray();
                            var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(Number(binding, "m_NameIndex")) == edit.SourceName).ToArray();
                            Require(groups.Length == 1 && bindings.Length == 1, "Native sole-camera alias lost its complete group/binding association");
                            SetNumber(Field(groups[0], "m_NameIndex"), aliasIndices[edit.TargetName]);
                            SetNumber(Field(bindings[0], "m_NameIndex"), aliasIndices[edit.TargetName]);
                        }
                        RequirePreserved(renamed.Dxbc.SequenceEqual(program.Dxbc)
                            && UnityBindings.Rewrite(renamed, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(renamed.Bindings),
                            "Native sole-camera alias changed DXBC or lost full renamed metadata association");
                        var encoded = renamed.Encode();
                        if (changed.TryGetValue(index, out var prior)) RequirePreserved(prior.SequenceEqual(encoded), "Native sole-camera shared program has conflicting aliases");
                        else changed.Add(index, encoded);
                    }
                }
                Require(needsStereo && stages.Count != 0 && stages.Count <= 4096,
                    "Native sole-camera role lacks a bounded complete paired camera family");
                var vertices = stages.Where(stage => stage.Kind == 1).ToArray(); var pixels = stages.Where(stage => stage.Kind == 0).ToArray();
                var common = new HashSet<string>(vertices.SelectMany(stage => stage.Keys), StringComparer.Ordinal);
                common.IntersectWith(pixels.SelectMany(stage => stage.Keys));
                string Key(Stage stage) => stage.Tier + "/" + string.Concat(stage.Keys.Where(common.Contains).OrderBy(key => key, StringComparer.Ordinal)
                    .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
                var pixelGroups = pixels.GroupBy(Key).ToDictionary(group => group.Key, group => group.ToArray());
                var pairs = vertices.SelectMany(vertex => pixelGroups.TryGetValue(Key(vertex), out var matches)
                    ? matches.Select(pixel => Tuple.Create(vertex, pixel)) : Enumerable.Empty<Tuple<Stage, Stage>>()).Take(2049).ToArray();
                var paired = new HashSet<Stage>(pairs.SelectMany(pair => new[] { pair.Item1, pair.Item2 }));
                Require(pairs.Length != 0 && pairs.Length <= 2048 && stages.All(paired.Contains),
                    "Native sole-camera role lacks complete same-tier selector links");
                foreach (var pair in pairs)
                {
                    var result = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { pair.Item1.Bytes, pair.Item2.Bytes }, new[] { pair.Item1.Plan, pair.Item2.Plan }, out _);
                    Require(result.Success, "Native sole-camera same-eye/layer/link proof failed: " + string.Join("; ", result.Diagnostics));
                }
                var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
                foreach (var item in changed) output[item.Key] = item.Value;
                Require(output.Take(report.OriginalProgramCount).Select((bytes, index) => bytes.SequenceEqual(programs[index])).All(same => same),
                    "Native sole-camera alias changed the original program prefix");
                ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
                var plans = new List<RuntimeBufferPlan> { NativeSoleCameraBufferSchema.StereoPlan() };
                if (needsCamera) plans.Add(NativeSoleCameraBufferSchema.CameraPlan());
                if (materialRole != null) plans.AddRange(materialRole.SelectedBufferPlans);
                var proof = new NativeAuthoredSoleCameraProof(source, target, plans.ToArray(), nativeBuffers.OrderBy(name => name, StringComparer.Ordinal).ToArray(), tagKey, mode, pairs.Length, stages.Count);
                RequirePreserved(materialRole == null || proof.SourceShaderSha256 == materialRole.PrivateShaderSha256,
                    "The selected camera input differs from its structural projection");
                return proof;
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private static void RequireUnreadRow(byte[] program, int kind, int slot, int row)
        {
            var decoded = DxbcOriginalPipelineFormat.Parse(program, kind);
            foreach (var operand in decoded.Shader.Instructions.Where(instruction => !DxbcOriginalPipelineFormat.IsDeclaration(instruction.Opcode))
                .SelectMany(instruction => instruction.Operands).SelectMany(operand => operand.Walk()).Where(operand => operand.Kind == DxbcFormat.Cb))
                Require(operand.Indices.Length == 2 && operand.Indices[0].Relative == null
                    && (operand.Indices[0].Immediate != slot || operand.Indices[1].Relative == null && operand.Indices[1].Immediate != row),
                    "Native sole-camera source retains a scalar camera-position or unbounded camera-bank read");
        }
        private static HashSet<string> Keywords(AssetTypeValueField record, Func<long, string> name)
            => new HashSet<string>(record.Children.Where(child => child.FieldName == "m_KeywordIndices" || child.FieldName == "m_GlobalKeywordIndices" || child.FieldName == "m_LocalKeywordIndices")
                .SelectMany(child => Items(record, child.FieldName)).Select(Number).Select(name), StringComparer.Ordinal);
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))); }
        private sealed class Stage
        {
            internal readonly int Kind, Tier; internal readonly HashSet<string> Keys; internal readonly byte[] Bytes; internal readonly OriginalSpiPipelineStagePlan Plan;
            internal Stage(int kind, int tier, HashSet<string> keys, byte[] bytes, OriginalSpiPipelineStagePlan plan)
            { Kind = kind; Tier = tier; Keys = keys; Bytes = bytes; Plan = plan; }
        }
    }

    internal static class NativeSoleCameraBufferSchema
    {
        internal const string CameraAlias = "_ShaderConversion_LegacyUnityPerCamera_144";
        internal static RuntimeBufferParameter[] StereoFields() => new[] {
            new RuntimeBufferParameter("unity_StereoMatrixP", 0, 4, 4, 2),
            new RuntimeBufferParameter("unity_StereoMatrixV", 256, 4, 4, 2),
            new RuntimeBufferParameter("unity_StereoMatrixInvV", 384, 4, 4, 2),
            new RuntimeBufferParameter("unity_StereoMatrixVP", 512, 4, 4, 2),
            new RuntimeBufferParameter("unity_StereoWorldSpaceCameraPos", 1024, 3, 0, 2) };
        internal static RuntimeBufferParameter[] CameraFields() => new[] {
            new RuntimeBufferParameter("_Time", 0, 4), new RuntimeBufferParameter("_SinTime", 16, 4),
            new RuntimeBufferParameter("_CosTime", 32, 4), new RuntimeBufferParameter("unity_DeltaTime", 48, 4),
            new RuntimeBufferParameter("_WorldSpaceCameraPos", 64, 3), new RuntimeBufferParameter("_ProjectionParams", 80, 4),
            new RuntimeBufferParameter("_ScreenParams", 96, 4), new RuntimeBufferParameter("_ZBufferParams", 112, 4),
            new RuntimeBufferParameter("unity_OrthoParams", 128, 4) };
        internal static RuntimeBufferPlan StereoPlan() => new RuntimeBufferPlan("UnityStereoViewBuffer", NativeAuthoredSoleCameraProof.StereoAlias, 1056, System.Array.AsReadOnly(StereoFields()));
        internal static RuntimeBufferPlan CameraPlan() => new RuntimeBufferPlan("UnityPerCamera", CameraAlias, 144, System.Array.AsReadOnly(CameraFields()));
        private static bool Same(RuntimeBufferParameter a, RuntimeBufferParameter b) => a != null && b != null
            && a.Semantic == b.Semantic && a.ByteOffset == b.ByteOffset && a.ComponentCount == b.ComponentCount
            && a.MatrixRows == b.MatrixRows && a.ArrayCount == b.ArrayCount && a.NumericType == b.NumericType;
        internal static bool IsStereoField(RuntimeBufferParameter field) => StereoFields().Any(expected => Same(field, expected));
        internal static bool IsCameraField(RuntimeBufferParameter field) => CameraFields().Any(expected => Same(field, expected));
        internal static bool MatchesStereoPlan(RuntimeBufferPlan plan)
        {
            var expected = StereoPlan();
            return plan != null && plan.BindingName == expected.BindingName && plan.SourceBufferName == expected.SourceBufferName
                && plan.ByteSize == expected.ByteSize && plan.EyeStrideBytes == 0 && plan.Lifetime == RuntimeBufferLifetime.Camera
                && plan.Parameters != null && plan.Parameters.Count == expected.Parameters.Count
                && plan.Parameters.OrderBy(field => field.ByteOffset).Zip(expected.Parameters, Same).All(same => same);
        }
    }
}
