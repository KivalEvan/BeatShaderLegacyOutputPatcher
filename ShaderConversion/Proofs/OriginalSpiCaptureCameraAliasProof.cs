using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A cold camera-bank alias proof. Capture omission, native groups, resource delivery,
    // current-camera interpretation and renderer/Material lifetime need separate owners.
    internal sealed class OriginalSpiCaptureCameraAliasProof
    {
        private const string CameraBank = "UnityStereoGlobals", Compatibility = "ASSET_PIPELINE_COMPATIBILITY";
        internal const string DepthTexture = "_CameraDepthTexture";
        internal const string DepthTexelSize = DepthTexture + "_TexelSize";
        private const int CameraBytes = 1088, MaximumPrograms = 2048, MaximumPairs = 2048;
        private readonly AssetTypeValueField projected, aliasedPass;
        private readonly byte[][] sourcePrograms, aliasedPrograms;
        private readonly int entrySize;
        private readonly string version;
        private readonly IReadOnlyDictionary<int, HashSet<int>> selectedPairs;
        private readonly IReadOnlyDictionary<int, ArrayDepthCohort> depthCohorts;
        internal readonly ShaderConversionReport Report;
        internal readonly string SourceShaderSha256, PrivateShaderSha256, CapturePassSha256, OrdinaryPassSha256;
        internal readonly string CaptureTextureName, ShadowPassSha256;
        internal readonly int CaptureTextureDimension, LinkedPairs;
        internal readonly IReadOnlyList<RuntimeBufferPlan> Banks;
        internal readonly IReadOnlyList<CurrentNamedCaptureCameraOccurrence> Occurrences;
        internal readonly IReadOnlyList<OriginalSpiCaptureCameraOccurrence> SelectedOccurrences;
        internal readonly IReadOnlyList<string> ObjectSelectors;
        internal readonly IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements;
        internal int DerivativePassCount => ShadowPassSha256 == null ? 1 : 2;
        internal bool HasArrayDepthPrograms => depthCohorts.Count != 0;
        internal bool RequiresSingleViewCamera => CaptureTextureDimension == 2;
        internal bool RuntimeAdmissionAllowed => false;

        private OriginalSpiCaptureCameraAliasProof(AssetTypeValueField source, AssetTypeValueField target,
            ShaderConversionReport report, string version, int entrySize, byte[][] sourcePrograms, byte[][] aliasedPrograms,
            RuntimeBufferPlan bank, CurrentNamedCaptureCameraOccurrence[] occurrences, Stage[] stages,
            Tuple<Stage, Stage>[] pairs, string texture, int dimension, string[] objectSelectors,
            Dictionary<int, ArrayDepthCohort> depthCohorts, string shadowHash)
        {
            projected = target.Clone(); aliasedPass = Pass(target, 1).Clone(); Report = report;
            this.version = version; this.entrySize = entrySize;
            this.sourcePrograms = sourcePrograms.Select(bytes => (byte[])bytes.Clone()).ToArray();
            this.aliasedPrograms = aliasedPrograms.Select(bytes => (byte[])bytes.Clone()).ToArray();
            SourceShaderSha256 = Hash(source.WriteToByteArray(false)); PrivateShaderSha256 = Hash(target.WriteToByteArray(false));
            CapturePassSha256 = Hash(Pass(source, 0).WriteToByteArray(false)); OrdinaryPassSha256 = Hash(Pass(source, 1).WriteToByteArray(false));
            ShadowPassSha256 = shadowHash; CaptureTextureName = texture; CaptureTextureDimension = dimension; LinkedPairs = pairs.Length;
            Banks = System.Array.AsReadOnly(new[] { bank }); Occurrences = System.Array.AsReadOnly(occurrences);
            SelectedOccurrences = System.Array.AsReadOnly(stages.Select(stage => stage.Occurrence).ToArray());
            ObjectSelectors = System.Array.AsReadOnly(objectSelectors);
            HeldRequirements = System.Array.AsReadOnly(report.RuntimeRequirements.ToArray());
            this.depthCohorts = depthCohorts;
            selectedPairs = pairs.GroupBy(pair => pair.Item1.Occurrence.ProgramIndex).ToDictionary(group => group.Key,
                group => new HashSet<int>(group.Select(pair => pair.Item2.Occurrence.ProgramIndex)));
        }

        internal static OriginalSpiCaptureCameraAliasProof Create(AssetTypeValueField source,
            ShaderConversionReport report, string version, bool bigEndian)
        {
            if (source == null || report == null || version == null) throw new ArgumentNullException();
            try { return CreateCore(source.Clone(), report, version, bigEndian); }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static OriginalSpiCaptureCameraAliasProof CreateCore(AssetTypeValueField source,
            ShaderConversionReport report, string version, bool bigEndian)
        {
            Require(!bigEndian, "Original-SPI capture camera alias requires little-endian metadata");
            var schema = ShaderSerializationSchema.Read(source);
            var subs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1, "Original-SPI capture camera alias requires one flat editor-schema subshader");
            var passes = Items(subs[0], "m_Passes");
            Require((passes.Count == 2 || passes.Count == 3) && Number(passes[0], "m_Type") == 2 && Number(passes[1], "m_Type") == 0
                && Number(passes[0], "m_ProgramMask") == 0 && Number(passes[1], "m_ProgramMask") == 6,
                "Original-SPI capture needs a programless initial capture, one vertex/fragment camera pass and at most one trailing ShadowCaster");
            Require(passes[0].Children.Where(field => field.FieldName.StartsWith("prog", StringComparison.Ordinal))
                    .All(stage => Items(stage, "m_SubPrograms").Count == 0)
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage => passes[1][stage].IsDummy
                    || Items(Field(passes[1], stage), "m_SubPrograms").Count == 0),
                "Original-SPI capture camera alias cannot omit executable capture or other pipeline stages");
            string shadowHash = passes.Count == 3 ? ReadIndependentShadow(passes[1], passes[2]) : null;
            string texture = Text(passes[0], "m_TextureName");
            var captures = report.RuntimeRequirements.Where(requirement => requirement.Kind == "UnadmittedOriginalSpiCapture").ToArray();
            var requirements = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null).ToArray();
            Require(texture.Length != 0 && captures.Length == 1 && captures[0].SubShaderIndex == 0 && captures[0].PassIndex == 0
                && captures[0].BindingName == texture && report.MonoToSpi == null && report.StructuralStageOccurrences == null
                && report.OriginalProgramCount > 0 && report.OutputProgramCount > report.OriginalProgramCount && report.OutputProgramCount <= MaximumPrograms
                && requirements.Length == report.OutputProgramCount - report.OriginalProgramCount && requirements.Length == report.StageConversions.Count
                && requirements.All(requirement => requirement.SubShaderIndex == 0 && (requirement.PassIndex == 1 || shadowHash != null && requirement.PassIndex == 2))
                && !report.RuntimeRequirements.Any(requirement => requirement.OriginalSpsSource != null || requirement.Original2021Source != null
                    || requirement.OriginalTessellationSource != null || requirement.NativeMonoCohort != null || requirement.OriginalMonoInstanceBank != null),
                "Original-SPI capture camera alias requires the complete unmixed named-capture source append receipt");
            var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount, "Original-SPI capture program table differs from its complete report");
            ReplaySource(source, report, version, schema.EntrySize, programs);

            var target = source.Clone(); var pass = Pass(target, 1);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long index) => names[index];
            string alias = "_ShaderConversion_OriginalCaptureCamera_" + Hash(source.WriteToByteArray(false));
            Require(!passes.SelectMany(role => Items(role, "m_NameIndices")).Any(pair => Text(pair, "first") == alias)
                && !Items(Field(Field(target, "m_ParsedForm"), "m_PropInfo"), "m_Props").Any(property => Text(property, "m_Name") == alias),
                "Original-SPI capture camera alias would replace an authored name or property");
            long aliasIndex = names.Keys.Max() + 1;
            Require(aliasIndex >= 0 && aliasIndex <= ushort.MaxValue, "Original-SPI capture camera alias exceeds the retained name-index schema");
            names.Add(aliasIndex, alias); AppendPair(Array(Field(pass, "m_NameIndices")), alias, checked((int)aliasIndex));
            var objectSelectors = new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Field(pass, stage), "m_SubPrograms"))
                .SelectMany(record => Keywords(record, Name)).Where(IsObjectSelector).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal).ToArray();
            var stages = new List<Stage>(); var occurrences = new List<CurrentNamedCaptureCameraOccurrence>();
            var fields = new Dictionary<string, RuntimeBufferParameter>(StringComparer.Ordinal);
            var changed = new Dictionary<int, byte[]>();
            foreach (string stageName in new[] { "progVertex", "progFragment" })
            {
                int kind = stageName == "progVertex" ? 1 : 0;
                var records = Items(Field(pass, stageName), "m_SubPrograms");
                for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
                {
                    var record = records[recordIndex]; var keys = Keywords(record, Name);
                    if (!keys.Contains(Compatibility)) continue;
                    Require(keys.Contains("STEREO_INSTANCING_ON"), "Original-SPI capture has an unexpected marked source mode");
                    if (keys.Any(IsObjectSelector)) continue;
                    Require(!keys.Contains("UNITY_SINGLE_PASS_STEREO") && !keys.Contains("STEREO_MULTIVIEW_ON"),
                        "Original-SPI capture camera alias cannot select another stereo mode");
                    int index = checked((int)Number(record, "m_BlobIndex"));
                    Require(index >= report.OriginalProgramCount && index < programs.Length, "Original-SPI capture selection is not an appended source occurrence");
                    var selected = requirements[index - report.OriginalProgramCount];
                    Require(selected.PassIndex == 1, "Camera selector points outside its authenticated pass.");
                    var data = selected.OriginalSpiSource;
                    RequireStaticSource(data, kind);
                    var program = UnityProgram.Parse(programs[index]);
                    RequirePreserved(program.Dxbc.SequenceEqual(UnityProgram.Parse(programs[data.OriginalProgramIndex]).Dxbc),
                        "Original-SPI capture camera alias requires unchanged original DXBC");
                    Require(!DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                        "Original-SPI capture camera alias has no qualified RDEF-name rewrite");
                    RequirePreserved(UnityBindings.Rewrite(program, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(program.Bindings),
                        "Original-SPI capture metadata and complete program bindings disagree");
                    var layout = OriginalSpiSourceLayout.Read(record, Name, kind, true);
                    var cameras = layout.Buffers.Where(bank => bank.Layout.SourceBufferName == CameraBank).ToArray();
                    Require(cameras.Length <= 1 && (kind != 1 || cameras.Length == 1), "Original-SPI capture has no unique vertex camera bank");
                    Require(layout.Buffers.Where(bank => bank.Layout.SourceBufferName != CameraBank).All(bank =>
                        !bank.Layout.Members.Any(member => member.Parameter.Semantic.StartsWith("unity_Stereo", StringComparison.Ordinal))),
                        "Original-SPI capture has an unqualified additional eye or packing field");
                    Require(layout.Textures.All(input => input.UnityDimension >= 2 && input.UnityDimension <= 4
                        || input.UnityDimension == 5 && (input.BindingName == texture
                            || kind == 0 && texture != DepthTexture && input.BindingName == DepthTexture)),
                        "Original-SPI capture camera alias supports only its named array and an independently qualified fragment depth array");
                    var camera = cameras.SingleOrDefault(); string beforeRecord = Hash(record.WriteToByteArray(false));
                    byte[] encoded = programs[index];
                    if (camera != null)
                    {
                        Require(camera.Layout.ByteSize == CameraBytes && camera.Layout.Members.Count != 0,
                            "Original-SPI capture camera requires its exact complete 1088-byte bank");
                        foreach (var member in camera.Layout.Members)
                        {
                            Require(!member.IsMaterialProperty, "Original-SPI capture camera cannot replace a Material-owned camera field");
                            var field = member.Parameter; RequireCameraField(field);
                            if (fields.TryGetValue(field.Semantic, out var prior)) Require(Same(field, prior), "Original-SPI capture camera fields differ across static cohorts");
                            else fields.Add(field.Semantic, field);
                        }
                        var groups = Items(record, "m_ConstantBuffers").Where(group => Name(Number(group, "m_NameIndex")) == CameraBank).ToArray();
                        var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(Number(binding, "m_NameIndex")) == CameraBank).ToArray();
                        Require(groups.Length == 1 && bindings.Length == 1 && Number(bindings[0], "m_Index") == camera.Register,
                            "Original-SPI capture camera declaration/register association changed");
                        string sourceGroup = Hash(groups[0].WriteToByteArray(false));
                        var renamed = UnityProgram.Parse(programs[index]);
                        renamed.Bindings = UnityBindings.Rewrite(renamed, record, Name, new[] {
                            new BufferBindingEdit { SourceName = CameraBank, TargetName = alias, TargetSize = CameraBytes }
                        }, new HashSet<string>());
                        SetNumber(Field(groups[0], "m_NameIndex"), aliasIndex); SetNumber(Field(bindings[0], "m_NameIndex"), aliasIndex);
                        RequirePreserved(renamed.Dxbc.SequenceEqual(program.Dxbc)
                            && UnityBindings.Rewrite(renamed, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(renamed.Bindings),
                            "Original-SPI capture alias changed DXBC or its exact renamed metadata/bindings association");
                        encoded = renamed.Encode();
                        if (changed.TryGetValue(index, out var existing)) RequirePreserved(existing.SequenceEqual(encoded), "Original-SPI capture aliases disagree on a shared program");
                        else changed.Add(index, encoded);
                        occurrences.Add(new CurrentNamedCaptureCameraOccurrence(index, recordIndex, kind, alias, Hash(program.Dxbc),
                            camera.Layout.Members.Select(member => member.Parameter).ToArray(), sourceGroup, Hash(groups[0].WriteToByteArray(false))));
                    }
                    var occurrence = new OriginalSpiCaptureCameraOccurrence(index, recordIndex, kind,
                        checked((int)Number(record, "m_ShaderHardwareTier")), data, keys.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                        beforeRecord, Hash(record.WriteToByteArray(false)), Hash(programs[index]), Hash(encoded));
                    stages.Add(new Stage(occurrence, keys, program.Dxbc));
                }
            }
            Require(stages.Count != 0 && stages.Count <= MaximumPrograms && fields.ContainsKey("unity_StereoMatrixVP"),
                "Original-SPI capture camera has no complete bounded static VP family");
            var dimensions = stages.SelectMany(stage => stage.Occurrence.Source.Textures).Where(input => input.BindingName == texture)
                .Select(input => input.UnityDimension).Distinct().ToArray();
            Require(dimensions.Length == 1 && (dimensions[0] == 2 || dimensions[0] == 5), "Original-SPI capture has no unique observed 2D or paired-array resource");
            var pairs = ReadPairs(stages.ToArray());
            var depthCohorts = new Dictionary<int, ArrayDepthCohort>();
            bool hasArrayDepth = texture != DepthTexture && stages.Any(stage => stage.Occurrence.Source.Textures
                .Any(input => input.BindingName == DepthTexture && input.UnityDimension == 5));
            if (hasArrayDepth)
                Require(dimensions[0] == 5 && !Items(Field(Field(source, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                    .Any(property => Text(property, "m_Name") == DepthTexture || Text(property, "m_Name") == DepthTexelSize)
                    && stages.All(stage => stage.Occurrence.Stage == 0
                            && stage.Occurrence.Source.Textures.Any(input => input.BindingName == DepthTexture && input.UnityDimension == 5)
                        || !stage.Occurrence.Source.Buffers.SelectMany(buffer => buffer.Layout.Members)
                            .Any(member => member.Parameter.Semantic == DepthTexelSize)),
                    "Original-SPI capture array depth requires a paired capture and unowned camera depth inputs");
            foreach (var group in pairs.GroupBy(pair => pair.Item1))
            {
                var vertex = group.Key;
                var pixels = group.Select(pair => pair.Item2).ToArray();
                var vertexPlan = vertex.Occurrence.Source.Plan;
                foreach (var pixel in pixels)
                {
                    var link = D3D11Original2021Source.ValidateLink(vertex.Bytes, vertexPlan, pixel.Bytes, pixel.Occurrence.Source.Plan);
                    if (link.Success) continue;
                    Require(link.RejectionKind == ProgramRejectionKind.Unsupported,
                        "Original-SPI capture static source link failed: " + string.Join("; ", link.Diagnostics));
                    var cohort = D3D11Original2021Source.PreserveWithUnobservedCarrier(vertex.Bytes, vertexPlan,
                        pixels.Select(partner => partner.Bytes).ToArray(), pixels.Select(partner => partner.Occurrence.Source.Plan).ToArray());
                    Require(cohort.Success, "Original-SPI capture static source link failed: " + string.Join("; ", link.Diagnostics)
                        + "; unobserved carrier cohort: " + string.Join("; ", cohort.Diagnostics));
                    break;
                }
                if (dimensions[0] != 5) continue;
                foreach (var pixel in pixels)
                {
                    ProveArraySample(vertex, pixel, texture);
                    if (!hasArrayDepth) continue;
                    int pixelIndex = pixel.Occurrence.ProgramIndex;
                    if (!ProveArraySample(vertex, pixel, DepthTexture)) continue;
                    if (!depthCohorts.TryGetValue(pixelIndex, out var depth))
                    {
                        var texel = pixel.Occurrence.Source.Buffers.SelectMany(buffer => buffer.Layout.Members)
                            .Where(member => member.Parameter.Semantic == DepthTexelSize).ToArray();
                        Require(texel.Length <= 1 && texel.All(member => !member.IsMaterialProperty
                            && member.Parameter.NumericType == UnityShaderNumericType.Float32 && member.Parameter.ComponentCount == 4
                            && member.Parameter.MatrixRows == 0 && member.Parameter.ArrayCount == 0 && member.Parameter.ByteOffset % 16 == 0),
                            "Original-SPI depth needs its exact unowned Float32x4 texel-size field");
                        depthCohorts.Add(pixelIndex, depth = new ArrayDepthCohort(texel.Length == 1, Hash(pixel.Bytes)));
                    }
                    depth.Programs.Add(Hash(vertex.Bytes));
                }
            }
            var output = programs.Select(bytes => (byte[])bytes.Clone()).ToArray();
            foreach (var edit in changed) output[edit.Key] = edit.Value;
            ShaderProgramLayout.Read(target, schema.EntrySize, version, true).Write(output);
            return new OriginalSpiCaptureCameraAliasProof(source, target, report, version, schema.EntrySize, programs, output,
                new RuntimeBufferPlan(CameraBank, alias, CameraBytes, System.Array.AsReadOnly(fields.Values.OrderBy(field => field.ByteOffset).ToArray()), RuntimeBufferLifetime.Draw),
                occurrences.ToArray(), stages.ToArray(), pairs, texture, dimensions[0], objectSelectors, depthCohorts, shadowHash);
        }

        private static bool ProveArraySample(Stage vertex, Stage pixel, string binding)
        {
            var inputs = pixel.Occurrence.Source.Textures.Where(input => input.BindingName == binding).ToArray();
            if (inputs.Length == 0) return false;
            Require(inputs.Length == 1 && inputs[0].UnityDimension == 5 && inputs[0].SamplerRegister >= 0 && inputs[0].SamplerRegister < 16,
                "Original-SPI array requires its exact ordinary sampler/resource association: " + binding);
            var eye = D3D11OriginalCaptureArrayContract.ValidateLinkedSample(vertex.Bytes, pixel.Bytes, vertex.Occurrence.Source.Plan,
                pixel.Occurrence.Source.Plan, inputs[0].Register, inputs[0].SamplerRegister);
            Require(eye.Success, "Original-SPI array eye lineage for " + binding + ": " + string.Join("; ", eye.Diagnostics));
            return true;
        }

        private sealed class ArrayDepthCohort
        {
            internal readonly bool HasTexelSize;
            internal readonly HashSet<string> Programs;
            internal ArrayDepthCohort(bool hasTexelSize, string pixel)
            { HasTexelSize = hasTexelSize; Programs = new HashSet<string>(StringComparer.Ordinal) { pixel }; }
        }

        // Pair selection has already been checked against this exact source family.
        internal string[] DepthPrograms(IReadOnlyList<int> selectedPixels, out bool hasTexelSize)
        {
            var depth = selectedPixels.Where(depthCohorts.ContainsKey).Select(pixel => depthCohorts[pixel]).ToArray();
            Require(depth.Length == 0 || depth.Length == selectedPixels.Count
                && depth.All(cohort => cohort.HasTexelSize == depth[0].HasTexelSize),
                "Selected Original-SPI tiers disagree on the camera depth inputs");
            hasTexelSize = depth.Length != 0 && depth[0].HasTexelSize;
            return depth.SelectMany(cohort => cohort.Programs).Distinct(StringComparer.Ordinal).OrderBy(hash => hash, StringComparer.Ordinal).ToArray();
        }

        // Reconstruct only the retained prefix; the shared preservation verifier owns
        // all occurrence, selector, native metadata, source-link and conversion replay.
        // Only a texture-free shadow pass with its own program records can accompany this camera.
        // Keep it intact in the loaded graph. This establishes no right to issue a shadow draw.
        private static string ReadIndependentShadow(AssetTypeValueField camera, AssetTypeValueField shadow)
        {
            var cameraModes = Items(Field(Field(camera, "m_State"), "m_Tags"), "tags")
                .Where(pair => Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(cameraModes.Length == 0 || cameraModes.Length == 1
                && (Text(cameraModes[0], "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                    || Text(cameraModes[0], "second").Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)),
                "The pass preceding the ShadowCaster must be the sole ordinary camera continuation.");
            var modes = Items(Field(Field(shadow, "m_State"), "m_Tags"), "tags")
                .Where(pair => Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length == 1 && Text(modes[0], "second").Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)
                && Number(shadow, "m_Type") == 0 && Number(shadow, "m_ProgramMask") == 6
                && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage =>
                    shadow[stage].IsDummy || Items(Field(shadow, stage), "m_SubPrograms").Count == 0),
                "Only one independent ShadowCaster may follow the capture camera.");
            var stages = new[] { "progVertex", "progFragment" };
            var cameraIndices = new HashSet<long>(stages.SelectMany(stage => Items(Field(camera, stage), "m_SubPrograms"))
                .Select(record => Number(record, "m_BlobIndex")));
            var names = Items(shadow, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long index) => names[index];
            foreach (string stage in stages)
            {
                var records = Items(Field(shadow, stage), "m_SubPrograms");
                Require(records.Count != 0 && records.All(record =>
                    !cameraIndices.Contains(Number(record, "m_BlobIndex")) && Items(record, "m_TextureParams").Count == 0
                    && Items(record, "m_UAVParams").Count == 0 && (Items(record, "m_BufferParams").Count == 0
                        || stage == "progVertex" && Items(record, "m_BufferParams").Count == 1
                        && Name(Number(Items(record, "m_BufferParams")[0], "m_NameIndex")) == "unity_ParticleInstanceData"
                        && Keywords(record, Name).Contains("PROCEDURAL_INSTANCING_ON"))),
                    "ShadowCaster depends on camera programs or external resources.");
            }
            return Hash(shadow.WriteToByteArray(false));
        }

        private static void ReplaySource(AssetTypeValueField source, ShaderConversionReport report, string version, int entrySize, byte[][] programs)
        {
            var before = source.Clone(); var storage = ShaderProgramLayout.Read(before, entrySize, version, true);
            var passes = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
            for (int index = 1; index < passes.Count; index++)
            {
                var pass = passes[index];
                var names = Items(pass, "m_NameIndices");
                Require(names.Count > 0 && Text(names.Last(), "first") == Compatibility, "Original-SPI capture lacks its exact appended selector");
                ReplaceArray(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).ToList());
                foreach (string stage in new[] { "progVertex", "progFragment" })
                {
                    var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                    ReplaceArray(records, records.Children.Where(record => !storage.IsTarget(record)
                        || Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                }
            }
            storage.Write(programs.Take(report.OriginalProgramCount).ToArray());
            OriginalSpiSourcePreservation.Verify(before, source, report, version);
        }

        internal void ValidateSource(AssetTypeValueField source, ShaderConversionReport report)
        {
            if (source == null || !ReferenceEquals(Report, report) || Hash(source.WriteToByteArray(false)) != SourceShaderSha256)
                throw new System.IO.InvalidDataException("Original-SPI capture camera proof belongs to another exact source tree or report");
        }
        internal void ValidateSelection(IReadOnlyList<int> programIndices)
        {
            if (programIndices == null || programIndices.Count != 2 || !selectedPairs.TryGetValue(programIndices[0], out var pixels)
                || !pixels.Contains(programIndices[1]))
                throw new System.IO.InvalidDataException("Original-SPI capture camera selection is outside its exact linked static source cohorts");
        }
        internal AssetTypeValueField CopyPrivateTree() => projected.Clone();

        // The caller owns the capture-omission/property-addition proof. This delta
        // certifies only an unchanged continuation/program preimage and camera alias.
        internal AssetTypeValueField ApplyToCaptureDerivative(AssetTypeValueField tree)
        {
            if (tree == null) throw new ArgumentNullException(nameof(tree));
            try { return ApplyToCaptureDerivativeCore(tree); }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private AssetTypeValueField ApplyToCaptureDerivativeCore(AssetTypeValueField tree)
        {
            var target = tree.Clone(); var schema = ShaderSerializationSchema.Read(target);
            var subs = Items(Field(target, "m_ParsedForm"), "m_SubShaders");
            var passes = subs.Count == 1 ? Items(subs[0], "m_Passes") : null;
            if (schema.IsPlayer || schema.EntrySize != entrySize || passes == null || passes.Count != DerivativePassCount || Number(passes[0], "m_Type") != 0
                || ShadowPassSha256 != null && Hash(passes[1].WriteToByteArray(false)) != ShadowPassSha256
                || Hash(passes[0].WriteToByteArray(false)) != OrdinaryPassSha256)
                throw new System.IO.InvalidDataException("Capture camera delta requires its exact unchanged camera and retained passes before routing edits");
            var storage = ShaderProgramLayout.Read(target, entrySize, version, true); var programs = storage.TargetPrograms;
            if (programs.Count != sourcePrograms.Length || programs.Where((bytes, index) => !bytes.SequenceEqual(sourcePrograms[index])).Any())
                throw new System.IO.InvalidDataException("Capture camera delta requires every exact source program envelope and original prefix");
            passes[0] = aliasedPass.Clone();
            storage.Write(aliasedPrograms.Select(bytes => (byte[])bytes.Clone()).ToArray());
            return target;
        }

        private static Tuple<Stage, Stage>[] ReadPairs(Stage[] stages)
        {
            var vertices = stages.Where(stage => stage.Occurrence.Stage == 1).ToArray();
            var pixels = stages.Where(stage => stage.Occurrence.Stage == 0).ToArray();
            var common = new HashSet<string>(vertices.SelectMany(stage => stage.Keys), StringComparer.Ordinal);
            common.IntersectWith(pixels.SelectMany(stage => stage.Keys));
            string Key(Stage stage) => stage.Occurrence.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/"
                + string.Concat(stage.Keys.Where(common.Contains).OrderBy(key => key, StringComparer.Ordinal)
                    .Select(key => key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + key));
            var byKey = pixels.GroupBy(Key).ToDictionary(group => group.Key, group => group.ToArray());
            var pairs = vertices.SelectMany(vertex => byKey.TryGetValue(Key(vertex), out var matches)
                ? matches.Where(pixel => vertex.Occurrence.Source.LinkedOriginalProgramIndices.Contains(pixel.Occurrence.Source.OriginalProgramIndex)
                    && pixel.Occurrence.Source.LinkedOriginalProgramIndices.Contains(vertex.Occurrence.Source.OriginalProgramIndex))
                    .Select(pixel => Tuple.Create(vertex, pixel)) : Enumerable.Empty<Tuple<Stage, Stage>>()).Take(MaximumPairs + 1).ToArray();
            var paired = new HashSet<Stage>(pairs.SelectMany(pair => new[] { pair.Item1, pair.Item2 }));
            Require(pairs.Length > 0 && pairs.Length <= MaximumPairs && stages.All(paired.Contains),
                "Original-SPI capture camera lacks complete bounded same-tier linked static selector pairs");
            return pairs;
        }
        private static void RequireStaticSource(OriginalSpiSourceData source, int stage)
        {
            Require(source.Plan.Stage == stage && source.Plan.Stereo && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0) && source.StaticFirstEye == null && source.CameraPosition == null
                && source.ConstantCarrier == null && source.UniformClippedExit == null && source.NativeFreeVaryingPair == null
                && source.LayerParityRepair == null && source.ArrayBoundsRepair == null && source.OriginalBufferViewReads.Count == 0 && source.PairedMonoBufferViews.Count == 0,
                "Original-SPI capture camera cannot supply original instances, native views or adapted source-eye/routing services");
        }
        private static void RequireCameraField(RuntimeBufferParameter field)
        {
            bool matrix = field.ComponentCount == 4 && field.MatrixRows == 4
                && (field.Semantic == "unity_StereoMatrixV" && field.ByteOffset == 128 || field.Semantic == "unity_StereoMatrixVP" && field.ByteOffset == 384);
            bool position = field.Semantic == "unity_StereoWorldSpaceCameraPos" && field.ByteOffset == 1024 && field.ComponentCount == 3 && field.MatrixRows == 0;
            Require(field.NumericType == UnityShaderNumericType.Float32 && field.ArrayCount == 2 && (matrix || position),
                "Original-SPI capture camera field lacks its exact 1088-byte ABI and existing view/VP/camera-position producer");
        }
        private static bool Same(RuntimeBufferParameter first, RuntimeBufferParameter second)
            => first.Semantic == second.Semantic && first.ByteOffset == second.ByteOffset && first.ComponentCount == second.ComponentCount
                && first.MatrixRows == second.MatrixRows && first.ArrayCount == second.ArrayCount && first.NumericType == second.NumericType;
        private static AssetTypeValueField Pass(AssetTypeValueField tree, int index)
            => Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes")[index];
        private static bool IsObjectSelector(string key) => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON";
        private static HashSet<string> Keywords(AssetTypeValueField record, Func<long, string> name)
            => new HashSet<string>(record.Children.Where(field => field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                .SelectMany(field => Items(record, field.FieldName)).Select(Number).Select(name), StringComparer.Ordinal);
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        private sealed class Stage
        {
            internal readonly OriginalSpiCaptureCameraOccurrence Occurrence;
            internal readonly HashSet<string> Keys;
            internal readonly byte[] Bytes;
            internal Stage(OriginalSpiCaptureCameraOccurrence occurrence, HashSet<string> keys, byte[] bytes)
            { Occurrence = occurrence; Keys = keys; Bytes = bytes; }
        }
    }

    internal sealed class OriginalSpiCaptureCameraOccurrence
    {
        internal readonly int ProgramIndex, OriginalProgramIndex, RecordIndex, Stage, Tier;
        internal readonly OriginalSpiSourceData Source;
        internal readonly IReadOnlyList<OriginalSpsSourceBuffer> RequiredNativeGroups;
        internal readonly IReadOnlyList<string> RequiredKeywords;
        internal readonly string SourceRecordSha256, AliasedRecordSha256, SourceProgramSha256, AliasedProgramSha256;
        internal OriginalSpiCaptureCameraOccurrence(int program, int record, int stage, int tier, OriginalSpiSourceData source,
            string[] keywords, string sourceRecord, string aliasedRecord, string sourceProgram, string aliasedProgram)
        {
            ProgramIndex = program; OriginalProgramIndex = source.OriginalProgramIndex; RecordIndex = record; Stage = stage; Tier = tier; Source = source;
            RequiredNativeGroups = System.Array.AsReadOnly(source.Buffers.Where(bank => bank.Layout.SourceBufferName != "UnityStereoGlobals").ToArray());
            RequiredKeywords = System.Array.AsReadOnly(keywords); SourceRecordSha256 = sourceRecord; AliasedRecordSha256 = aliasedRecord;
            SourceProgramSha256 = sourceProgram; AliasedProgramSha256 = aliasedProgram;
        }
    }
}
