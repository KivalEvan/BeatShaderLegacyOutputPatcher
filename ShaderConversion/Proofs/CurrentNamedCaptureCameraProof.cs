using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A current-camera interpretation of exact added SPI fields. Original named
    // capture/source-copy requirements and every original program remain retained.
    internal sealed partial class CurrentNamedCaptureCameraProof
    {
        internal readonly ShaderConversionReport Report;
        internal readonly string SourceShaderSha256, PrivateShaderSha256;
        internal readonly IReadOnlyList<RuntimeBufferPlan> Banks;
        internal readonly IReadOnlyList<CurrentNamedCaptureCameraOccurrence> Occurrences;
        internal readonly int LinkedPairs;
        internal readonly bool UrpOpaqueUnnamedCapture, CanonicalPackedGrabOrientation, PreservesTargetBloomAlpha;
        internal readonly bool HasShadowlessPackedDraw, HasUnchangedNamedDraw;
        internal readonly OriginalSpiCaptureCameraAliasProof OriginalSpiSource;
        internal int CaptureTextureDimension => OriginalSpiSource?.CaptureTextureDimension ?? 2;
        private CurrentNamedCaptureCameraProof(ShaderConversionReport report, string source, string projected,
            RuntimeBufferPlan[] banks, CurrentNamedCaptureCameraOccurrence[] occurrences, int pairs, bool urpOpaqueUnnamedCapture,
            OriginalSpiCaptureCameraAliasProof originalSpiSource = null, bool canonicalPackedGrabOrientation = false,
            bool preservesTargetBloomAlpha = false, bool hasShadowlessPackedDraw = false, bool hasUnchangedNamedDraw = false)
        {
            Report = report; SourceShaderSha256 = source; PrivateShaderSha256 = projected;
            Banks = System.Array.AsReadOnly(banks); Occurrences = System.Array.AsReadOnly(occurrences); LinkedPairs = pairs;
            UrpOpaqueUnnamedCapture = urpOpaqueUnnamedCapture;
            OriginalSpiSource = originalSpiSource;
            CanonicalPackedGrabOrientation = canonicalPackedGrabOrientation;
            PreservesTargetBloomAlpha = preservesTargetBloomAlpha;
            HasShadowlessPackedDraw = hasShadowlessPackedDraw;
            HasUnchangedNamedDraw = hasUnchangedNamedDraw;
        }

        // A legacy Vertex subshader is an alternative rendering path. The URP
        // opaque-color projection never schedules its passes or supplies its inputs.
        internal static bool HasIsolatedCaptureSource(IReadOnlyList<AssetTypeValueField> subs)
        {
            if (subs.Count == 1) return true;
            if (subs.Count != 2) return false;
            var primary = Items(subs[0], "m_Passes");
            if (primary.Count != 2 || Number(primary[0], "m_Type") != 2 || Text(primary[0], "m_TextureName").Length != 0
                || Number(primary[1], "m_Type") != 0) return false;
            var alternate = Items(subs[1], "m_Passes");
            if (alternate.Count != 1 || Number(alternate[0], "m_Type") != 0
                || Number(alternate[0], "m_ProgramMask") != 6) return false;
            var tags = Items(Field(Field(alternate[0], "m_State"), "m_Tags"), "tags")
                .Where(pair => Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            return tags.Length == 1 && Text(tags[0], "second").Equals("Vertex", StringComparison.OrdinalIgnoreCase);
        }

        internal static CurrentNamedCaptureCameraProof Create(AssetTypeValueField converted, AssetTypeValueField projected,
            ShaderConversionReport report, string version, bool bigEndian, bool allowUrpOpaqueCapture = false,
            string bloomAlphaPrivateName = null)
        {
            var reported = report.RuntimeBufferPlans.Where(plan => plan.SourceBufferName == "UnityStereoGlobals").ToArray();
            if (reported.Length == 0) return null;
            try
            {
                var schema = ShaderSerializationSchema.Read(converted);
                Require(!schema.IsPlayer, "Current capture camera needs complete structural source metadata");
                var sourcePrograms = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true).TargetPrograms.ToArray();
                var replay = CurrentUrpForwardAdapterProof.VerifyStructuralReplay(converted, report, version, sourcePrograms);
                var programs = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms.ToArray();
                RequirePreserved(programs.Length == sourcePrograms.Length && sourcePrograms.Take(report.OriginalProgramCount)
                    .Zip(programs, (left, right) => left.SequenceEqual(right)).All(equal => equal),
                    "Current capture camera changed its original program prefix");
                var sourceSubs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                var privateSubs = Items(Field(projected, "m_ParsedForm"), "m_SubShaders");
                Require(HasIsolatedCaptureSource(sourceSubs) && privateSubs.Count == 1, "Current capture camera needs an isolated source and a single private subshader");
                var sourcePasses = Items(sourceSubs[0], "m_Passes"); var privatePasses = Items(privateSubs[0], "m_Passes");
                bool unnamed = sourcePasses.Count == 2 && Text(sourcePasses[0], "m_TextureName").Length == 0;
                Require(sourcePasses.Count == 2 && Number(sourcePasses[0], "m_Type") == 2
                    && (!unnamed || allowUrpOpaqueCapture && report.RuntimeRequirements.Count(requirement =>
                        requirement.SubShaderIndex == 0 && requirement.PassIndex == 0 && requirement.Kind == "OriginalPerObjectPackedCapture"
                        && requirement.BindingName == "_GrabTexture") == 1) && Number(sourcePasses[1], "m_Type") == 0
                    && privatePasses.Count == 1 && Number(privatePasses[0], "m_Type") == 0,
                    "Current capture camera needs its exact initial named capture and sole continuation");
                var sourcePass = sourcePasses[1]; var pass = privatePasses[0];
                Require(Number(sourcePass, "m_ProgramMask") == 6 && Number(pass, "m_ProgramMask") == 6
                    && new[] { sourcePass, pass }.All(role => new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }
                        .Where(stage => role.Children.Any(field => field.FieldName == stage))
                        .All(stage => Items(Field(role, stage), "m_SubPrograms").Count == 0)),
                    "Current capture camera needs its complete sole V/F pipeline");
                var sourceNames = Items(sourcePass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                RequirePreserved(sourceNames.Count == names.Count && sourceNames.All(pair => names.TryGetValue(pair.Key, out var name) && name == pair.Value),
                    "Current capture camera changed its exact program name table");
                string Name(long index) => names[index];
                Require(reported.All(plan => !string.IsNullOrEmpty(plan.BindingName)), "Current capture camera report alias is absent");
                var plans = reported.GroupBy(plan => plan.BindingName, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                Require(reported.All(plan => plan.BindingName != plan.SourceBufferName
                    && plan.ByteSize == 1056 && plan.Lifetime == RuntimeBufferLifetime.Draw && plan.EyeStrideBytes == 0),
                    "Current capture camera requires an exact private paired draw alias");
                var all = report.StructuralStageOccurrences.Stages.Where(item => item.SubShaderIndex == 0 && item.PassIndex == 1
                    && item.StereoInstancing && (item.Stage == "Vertex" || item.Stage == "Fragment")).ToArray();
                Require(all.Length != 0 && all.Length <= 4096 && all.Any(item => item.Stage == "Vertex") && all.Any(item => item.Stage == "Fragment"),
                    "Current capture camera has no complete bounded added SPI family");
                string captureTexture = unnamed ? "_GrabTexture" : Text(sourcePasses[0], "m_TextureName");
                var stages = new List<Stage>(); var occurrences = new List<CurrentNamedCaptureCameraOccurrence>();
                var fields = new Dictionary<string, Dictionary<string, RuntimeBufferParameter>>(StringComparer.Ordinal);
                foreach (var occurrence in all)
                {
                    string stageName = occurrence.Stage == "Vertex" ? "progVertex" : "progFragment";
                    var originalRecords = Items(Field(sourcePass, stageName), "m_SubPrograms");
                    var records = Items(Field(pass, stageName), "m_SubPrograms");
                    Require(occurrence.AddedRecordIndex >= 0 && occurrence.AddedRecordIndex < records.Count
                        && occurrence.AddedRecordIndex < originalRecords.Count
                        && occurrence.OriginalRecordIndex >= 0 && occurrence.OriginalRecordIndex < originalRecords.Count,
                        "Current capture camera occurrence is outside its source stage");
                    var record = records[occurrence.AddedRecordIndex]; var original = originalRecords[occurrence.OriginalRecordIndex];
                    RequirePreserved(record.WriteToByteArray(bigEndian).SequenceEqual(originalRecords[occurrence.AddedRecordIndex].WriteToByteArray(bigEndian))
                        && Number(record, "m_BlobIndex") == occurrence.AddedProgramIndex,
                        "Current capture camera changed the authenticated added metadata");
                    var keys = Keywords(record, Name);
                    Require(keys.Contains("ASSET_PIPELINE_COMPATIBILITY") && keys.Contains("STEREO_INSTANCING_ON")
                        && !keys.Any(key => key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON"
                            || key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON"),
                        "Current capture camera requires the actual added non-object-instanced SPI selector");
                    int kind = occurrence.Stage == "Vertex" ? 1 : 0;
                    var program = UnityProgram.Parse(programs[occurrence.AddedProgramIndex]);
                    var layout = OriginalSpiPipelineSourceLayout.Read(record, Name, kind, true, false, false, program.Dxbc);
                    var cameras = layout.Buffers.Where(bank => plans.ContainsKey(bank.Layout.SourceBufferName)).ToArray();
                    Require(cameras.Length <= 1 && !layout.Plan.StereoBuffer.HasValue,
                        "Current capture camera cannot mix a private alias with another native paired bank");
                    var camera = cameras.SingleOrDefault(); var cameraRows = new List<StereoRowMapping>();
                    if (camera != null)
                    {
                        Require(camera.Layout.ByteSize == 1056, "Current capture paired alias extent changed");
                        var originals = Items(original, "m_ConstantBuffers").Where(bank => sourceNames[Number(bank, "m_NameIndex")] == "UnityStereoGlobals").ToArray();
                        Require(originals.Length == 1 && Number(originals[0], "m_Size") == 1088,
                            "Current capture paired alias has no exact original 1088-byte source bank");
                        var originalBank = OriginalUnadmittedNativeBuffer.Read(originals[0], index => sourceNames[index]).Buffer;
                        var union = fields.TryGetValue(camera.Layout.SourceBufferName, out var existing) ? existing
                            : fields[camera.Layout.SourceBufferName] = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
                        Require(camera.Layout.Members.Count != 0 && camera.Layout.Members.Count == originalBank.Members.Count,
                            "Current capture camera changed its complete source field set");
                        foreach (var member in camera.Layout.Members)
                        {
                            var field = member.Parameter; int sourceOffset = SourceOffset(field, allowUrpOpaqueCapture);
                            Require(!member.IsMaterialProperty && originalBank.Members.Count(value => !value.IsMaterialProperty
                                && Same(field, value.Parameter, sourceOffset)) == 1,
                                "Current capture camera field lacks its exact original-to-private row mapping");
                            if (union.TryGetValue(field.Semantic, out var prior)) Require(Same(field, prior, field.ByteOffset),
                                "Current capture camera cohorts disagree on a paired field");
                            else union.Add(field.Semantic, field);
                            int rows = field.MatrixRows == 4 ? 8 : 2;
                            cameraRows.Add(new StereoRowMapping(field.ByteOffset / 16, rows, field.ByteOffset / 16));
                        }
                        occurrences.Add(new CurrentNamedCaptureCameraOccurrence(occurrence.AddedProgramIndex, occurrence.AddedRecordIndex,
                            kind, camera.Layout.SourceBufferName, Hash(program.Dxbc), camera.Layout.Members.Select(member => member.Parameter).ToArray(),
                            Hash(originals[0].WriteToByteArray(bigEndian)),
                            Hash(Items(record, "m_ConstantBuffers").Single(bank => Name(Number(bank, "m_NameIndex")) == camera.Layout.SourceBufferName).WriteToByteArray(bigEndian))));
                    }
                    var plan = new OriginalSpiPipelineStagePlan(kind, true, layout.Plan.Buffers, layout.Plan.Textures,
                        layout.Plan.Samplers, camera?.Register, cameraRows, layout.Plan.BaseBuffer);
                    var packingField = camera?.Layout.Members.SingleOrDefault(member => member.Parameter.Semantic == "unity_StereoScaleOffset");
                    var captureBinding = layout.Textures.SingleOrDefault(texture => texture.BindingName == captureTexture && texture.UnityDimension == 2);
                    stages.Add(new Stage(kind, checked((int)Number(record, "m_ShaderHardwareTier")), keys, program.Dxbc, plan,
                        packingField?.Parameter.ByteOffset / 16, captureBinding?.Register));
                }
                Require(fields.Count != 0 && fields.Values.Any(bank => bank.ContainsKey("unity_StereoMatrixVP")),
                    "Current capture camera has no observed paired VP producer contract");
                foreach (var plan in reported)
                    Require(fields.TryGetValue(plan.BindingName, out var union) && plan.Parameters.All(field =>
                        union.TryGetValue(field.Semantic, out var actual) && Same(field, actual, field.ByteOffset)),
                        "Reported capture camera fields differ from the complete observed occurrence union");
                var vertices = stages.Where(stage => stage.Kind == 1).ToArray(); var fragments = stages.Where(stage => stage.Kind == 0).ToArray();
                var common = new HashSet<string>(vertices.SelectMany(stage => stage.Keys), StringComparer.Ordinal);
                common.IntersectWith(fragments.SelectMany(stage => stage.Keys));
                string PairKey(Stage stage) => stage.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/"
                    + string.Concat(stage.Keys.Where(common.Contains).OrderBy(key => key, StringComparer.Ordinal)
                        .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
                var pairKeys = stages.ToDictionary(stage => stage, PairKey);
                var fragmentsByKey = fragments.GroupBy(stage => pairKeys[stage], StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                IEnumerable<Tuple<Stage, Stage>> Pairs()
                {
                    foreach (var vertex in vertices)
                        if (fragmentsByKey.TryGetValue(pairKeys[vertex], out var matches))
                            foreach (var fragment in matches) yield return Tuple.Create(vertex, fragment);
                }
                var pairs = Pairs().Take(2049).ToArray();
                var paired = new HashSet<Stage>();
                foreach (var pair in pairs) { paired.Add(pair.Item1); paired.Add(pair.Item2); }
                Require(pairs.Length != 0 && pairs.Length <= 2048 && stages.All(paired.Contains),
                    "Current capture camera lacks complete bounded same-tier selector pairs");
                bool canonicalOrientation = !unnamed;
                foreach (var pair in pairs)
                {
                    var result = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { pair.Item1.Bytes, pair.Item2.Bytes },
                        new[] { pair.Item1.Plan, pair.Item2.Plan }, out _);
                    Require(result.Success, "Current capture camera generated SPI link/read proof failed: " + string.Join("; ", result.Diagnostics));
                    var v = pair.Item1; var f = pair.Item2;
                    canonicalOrientation = canonicalOrientation && v.Plan.StereoBuffer.HasValue && v.PackingRow.HasValue && !f.PackingRow.HasValue
                        && f.CaptureRegister.HasValue && D3D11ProgramRetargeter.HasCanonicalPackedGrabOrientation(
                            v.Bytes, f.Bytes, v.Plan.StereoBuffer.Value, v.PackingRow.Value, f.CaptureRegister.Value);
                }
                var banks = fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new RuntimeBufferPlan("UnityStereoGlobals",
                    pair.Key, 1056, pair.Value.Values.OrderBy(field => field.ByteOffset).ToArray(), RuntimeBufferLifetime.Draw)).ToArray();
                bool preservesBloom = bloomAlphaPrivateName != null && canonicalOrientation
                    && fragments.All(fragment => fragment.CaptureRegister.HasValue && D3D11ProgramRetargeter.IsPackedGrabRgbaComplement(
                        fragment.Bytes, fragment.CaptureRegister.Value))
                    && TryPreserveCaptureBloomAlpha(sourcePass, pass);
                if (preservesBloom)
                    Field(projected, "m_Name").AsString = Field(Field(projected, "m_ParsedForm"), "m_Name").AsString = bloomAlphaPrivateName;
                // Named captures also need a separate read proof for the continuation.
                bool unchanged = sourceSubs.Count == 1
                    && ClosedCaptureDependencies(converted) && ClosedCaptureDependencies(projected)
                    && Text(sourcePass, "m_UseName").Length == 0 && Text(pass, "m_UseName").Length == 0
                    && sourcePrograms.Skip(report.OriginalProgramCount).Select((bytes, i) =>
                        bytes.SequenceEqual(programs[report.OriginalProgramCount + i])).All(equal => equal)
                    && Field(sourcePass, "progVertex").WriteToByteArray(bigEndian).SequenceEqual(Field(pass, "progVertex").WriteToByteArray(bigEndian))
                    && Field(sourcePass, "progFragment").WriteToByteArray(bigEndian).SequenceEqual(Field(pass, "progFragment").WriteToByteArray(bigEndian));
                bool shadowless = unchanged && unnamed && allowUrpOpaqueCapture
                    && replay.RuntimeRequirements.Any(r => r.Kind == "OriginalPerObjectPackedCapture" && r.SubShaderIndex == 0 && r.PassIndex == 0)
                    && replay.RuntimeRequirements.Any(r => r.Kind == "OriginalPackedCaptureDraw" && r.SubShaderIndex == 0 && r.PassIndex == 1);
                return new CurrentNamedCaptureCameraProof(report, Hash(converted.WriteToByteArray(bigEndian)),
                    Hash(projected.WriteToByteArray(bigEndian)), banks, occurrences.ToArray(), pairs.Length, unnamed && allowUrpOpaqueCapture,
                    canonicalPackedGrabOrientation: canonicalOrientation, preservesTargetBloomAlpha: preservesBloom,
                    hasShadowlessPackedDraw: shadowless, hasUnchangedNamedDraw: unchanged && !unnamed);
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static bool ClosedCaptureDependencies(AssetTypeValueField tree)
        {
            var form = Field(tree, "m_ParsedForm");
            return Items(tree, "m_Dependencies").Count == 0 && Items(form, "m_Dependencies").Count == 0
                && string.IsNullOrEmpty(Text(form, "m_FallbackName"));
        }

        private static bool TryPreserveCaptureBloomAlpha(AssetTypeValueField source, AssetTypeValueField projected)
        {
            // Only a single fixed replacement target. Material-driven state, blending and
            // alpha-to-coverage require separate proof, not a blanket ColorMask change.
            static bool Fixed(AssetTypeValueField current, string name, float value)
            {
                var entry = Field(current, name);
                return Text(entry, "name") == "<noninit>" && Field(entry, "val").AsFloat == value;
            }
            foreach (var pass in new[] { source, projected })
            {
                var state = Field(pass, "m_State");
                var blend = Field(state, "rtBlend0");
                if (Field(state, "rtSeparateBlend").AsBool || !Fixed(state, "alphaToMask", 0f)
                    || !Fixed(blend, "srcBlend", 1f) || !Fixed(blend, "destBlend", 0f)
                    || !Fixed(blend, "srcBlendAlpha", 1f) || !Fixed(blend, "destBlendAlpha", 0f)
                    || !Fixed(blend, "blendOp", 0f) || !Fixed(blend, "blendOpAlpha", 0f) || !Fixed(blend, "colMask", 15f))
                    return false;
            }
            // Serialized ShaderLab ColorMask RGB. The original pass and bytecode are retained.
            Field(Field(Field(Field(projected, "m_State"), "rtBlend0"), "colMask"), "val").AsFloat = 14f;
            return true;
        }

        private static int SourceOffset(RuntimeBufferParameter field, bool allowUrpOpaqueCapture)
        {
            Require(field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 2,
                "Current capture camera requires exact two-element Float32 fields");
            switch (field.Semantic)
            {
                case "unity_StereoMatrixV": Require(field.ByteOffset == 256 && field.ComponentCount == 4 && field.MatrixRows == 4,
                    "Current capture paired view destination differs"); return 128;
                case "unity_StereoMatrixVP": Require(field.ByteOffset == 512 && field.ComponentCount == 4 && field.MatrixRows == 4,
                    "Current capture paired VP destination differs"); return 384;
                case "unity_StereoMatrixInvV": Require(allowUrpOpaqueCapture && field.ByteOffset == 384 && field.ComponentCount == 4 && field.MatrixRows == 4,
                    "Current URP capture paired inverse-view destination differs"); return 256;
                case "unity_StereoWorldSpaceCameraPos": Require(field.ByteOffset == 1024 && field.ComponentCount == 3 && field.MatrixRows == 0,
                    "Current capture paired camera-position destination differs"); return 1024;
                case "unity_StereoScaleOffset": Require(field.ByteOffset == 0 && field.ComponentCount == 4 && field.MatrixRows == 0,
                    "Current capture paired packing destination differs"); return 1056;
                default: throw new NotSupportedException("Current capture camera has an unsupported paired field: " + field.Semantic + ".");
            }
        }
        private static bool Same(RuntimeBufferParameter first, RuntimeBufferParameter second, int secondOffset)
            => first.Semantic == second.Semantic && second.ByteOffset == secondOffset && first.ComponentCount == second.ComponentCount
                && first.MatrixRows == second.MatrixRows && first.ArrayCount == second.ArrayCount && first.NumericType == second.NumericType;
        private static HashSet<string> Keywords(AssetTypeValueField record, Func<long, string> name)
            => new HashSet<string>(record.Children.Where(child => child.FieldName == "m_KeywordIndices" || child.FieldName == "m_GlobalKeywordIndices"
                || child.FieldName == "m_LocalKeywordIndices").SelectMany(child => Items(record, child.FieldName)).Select(Number).Select(name), StringComparer.Ordinal);
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private sealed class Stage
        {
            internal readonly int Kind, Tier; internal readonly HashSet<string> Keys;
            internal readonly byte[] Bytes; internal readonly OriginalSpiPipelineStagePlan Plan;
            internal readonly int? PackingRow, CaptureRegister;
            internal Stage(int kind, int tier, HashSet<string> keys, byte[] bytes, OriginalSpiPipelineStagePlan plan,
                int? packingRow, int? captureRegister)
            { Kind = kind; Tier = tier; Keys = keys; Bytes = bytes; Plan = plan; PackingRow = packingRow; CaptureRegister = captureRegister; }
        }
    }
    internal sealed class CurrentNamedCaptureCameraOccurrence
    {
        internal readonly int ProgramIndex, RecordIndex, Stage;
        internal readonly string BindingName, ProgramSha256, SourceGroupSha256, AddedGroupSha256;
        internal readonly IReadOnlyList<RuntimeBufferParameter> DeclaredFields;
        internal CurrentNamedCaptureCameraOccurrence(int program, int record, int stage, string binding, string hash,
            RuntimeBufferParameter[] fields, string sourceGroup, string addedGroup)
        {
            ProgramIndex = program; RecordIndex = record; Stage = stage; BindingName = binding; ProgramSha256 = hash;
            DeclaredFields = System.Array.AsReadOnly(fields); SourceGroupSha256 = sourceGroup; AddedGroupSha256 = addedGroup;
        }
    }
}
