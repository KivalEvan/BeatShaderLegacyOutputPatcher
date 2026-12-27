using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Immutable whole-Shader proof for a service-free SPI conversion without object-instancing programs.</summary>
    /// <remarks>Narrow shaders replay the complete original conversion. Native camera shaders bind the exact
    /// payload emitted by the validated converter to its in-process report. This proves static shader semantics, not a native Shader identity,
    /// device capability, input producer or rendering admission. A consumer must separately retain its exact native owning getter.</remarks>
    public sealed class ServiceFreeStaticShaderProof
    {
        private readonly ShaderConversionReport report;
        private readonly int originalCount, outputCount, vertexCount;
        private readonly ConversionReport[] conversions;
        private readonly NativeUrpCameraReport nativeCamera;
        private ServiceFreeStaticShaderProof(ShaderConversionReport report, string archive, string shader, bool expandedSnapshot = false)
        { this.report = report; SerializedFile = report.SerializedFile; ShaderPathId = report.ShaderPathId;
            originalCount = report.OriginalProgramCount; outputCount = report.OutputProgramCount; vertexCount = report.VertexConversions.Count;
            nativeCamera = report.NativeUrpCamera;
            conversions = nativeCamera == null ? report.VertexConversions.Select(Snapshot).ToArray() : System.Array.Empty<ConversionReport>();
            ArtifactSha256 = archive; ShaderSha256 = shader; IsExpandedArtifactSnapshot = expandedSnapshot; }
        /// <summary>Exact converted report instance; do not mutate it during use.</summary>
        public ShaderConversionReport Report => report;
        /// <summary>Exact source artifact member containing the proved Shader.</summary>
        public string SerializedFile { get; }
        /// <summary>Exact stored Shader object identity within that member.</summary>
        public long ShaderPathId { get; }
        /// <summary>SHA-256 of the inspected complete artifact snapshot, which may be its exact expanded UnityFS stream.</summary>
        public string ArtifactSha256 { get; }
        /// <summary>True when ArtifactSha256 describes the expanded UnityFS snapshot, not packed bytes.</summary>
        public bool IsExpandedArtifactSnapshot { get; }
        /// <summary>SHA-256 of the complete inspected Shader object, including all source and generated programs.</summary>
        public string ShaderSha256 { get; }

        /// <summary>Checks the exact unchanged report identity retained by this immutable source proof.</summary>
        /// <param name="candidate">The same report passed to Read.</param>
        /// <exception cref="InvalidDataException">Identity, counts or service obligations changed.</exception>
        public void ValidateReport(ShaderConversionReport candidate)
        {
            if (!ReferenceEquals(candidate, report) || candidate.SerializedFile != SerializedFile || candidate.ShaderPathId != ShaderPathId
                || candidate.OriginalProgramCount != originalCount || candidate.OutputProgramCount != outputCount
                || candidate.VertexConversions.Count != vertexCount || !ReferenceEquals(nativeCamera, candidate.NativeUrpCamera)
                || (nativeCamera == null ? candidate.StageConversions.Count != 0 : nativeCamera.ShaderSha256 != ShaderSha256)
                || candidate.RuntimeRequirements.Count != 0 || candidate.RuntimeBufferPlans.Count != 0 || candidate.MonoToSpi != null)
                throw new InvalidDataException("Static companion proof differs from its exact unchanged service-free report.");
            for (int index = 0; index < conversions.Length; index++)
                if (!SameConversion(conversions[index], candidate.VertexConversions[index]))
                    throw new InvalidDataException("Static companion narrow conversion report changed after exact source qualification.");
        }

        /// <summary>Snapshots an artifact and proves the complete service-free Shader family selected by an exact report.</summary>
        /// <param name="artifact">Converted archive bytes, stable while this call snapshots them. The archive is not retained.</param>
        /// <param name="report">Exact report/member/PathID association from conversion.</param>
        /// <returns>An immutable identity and source-semantic proof; no native resources are created.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidDataException">Stored bytes, identities or preservation checks disagree.</exception>
        /// <exception cref="NotSupportedException">The complete source is outside the supported service-free profiles.</exception>
        public static ServiceFreeStaticShaderProof Read(byte[] artifact, ShaderConversionReport report)
        {
            if (artifact == null || report == null) throw new ArgumentNullException();
            RequireLimit(artifact.Length >= 32 && artifact.Length <= 512 * 1024 * 1024, "Static companion artifact exceeds bounded archive limits");
            RequireServiceFreeReport(report);
            byte[] snapshot = (byte[])artifact.Clone(); var manager = new AssetsManager();
            try
            {
                var bundle = manager.LoadBundleFile(new MemoryStream(snapshot, false), "static-companion-proof", true);
                var members = Enumerable.Range(0, bundle.file.BlockAndDirInfo.DirectoryInfos.Count)
                    .Where(index => bundle.file.GetFileName(index) == report.SerializedFile).ToArray();
                RequireValid(members.Length == 1, "Static companion report member is missing or ambiguous");
                var file = manager.LoadAssetsFileFromBundle(bundle, members[0], false);
                var infos = file.file.GetAssetsOfType(AssetClassID.Shader).Where(info => info.PathId == report.ShaderPathId).ToArray();
                RequireValid(infos.Length == 1, "Static companion Shader identity is missing or ambiguous");
                var originalPayload = BundleConverter.ReadObject(file.file, infos[0]);
                if (report.NativeUrpCamera != null) return FromNativePayload(report, Hash(originalPayload), Hash(snapshot), false);
                var tree = manager.GetBaseField(file, infos[0]); string version = file.file.Metadata.UnityVersion;
                ValidateShader(tree, version, file.file.Header.Endianness, originalPayload, report);
                return new ServiceFreeStaticShaderProof(report, Hash(snapshot), Hash(originalPayload));
            }
            finally { manager.UnloadAll(); }
        }

        // The projection already checked the exact archived member/PathID and the full Shader round trip.
        // Replay on a separate tree, since the proof removes and regenerates converter-owned records.
        internal static ServiceFreeStaticShaderProof ReadProjectionSource(AssetTypeValueField source, string version, bool bigEndian,
            ShaderConversionReport report, Func<string> snapshotHash, bool expandedSnapshot)
        {
            RequireServiceFreeReport(report);
            var payload = source.WriteToByteArray(bigEndian);
            if (report.NativeUrpCamera != null) return FromNativePayload(report, Hash(payload), snapshotHash(), expandedSnapshot);
            ValidateShader(source.Clone(), version, bigEndian, payload, report);
            return new ServiceFreeStaticShaderProof(report, snapshotHash(), Hash(payload), expandedSnapshot);
        }

        // The inventory has already resolved the exact member and path ID. Compare its
        // raw payload with the converter's final write without parsing the Shader again.
        internal static ServiceFreeStaticShaderProof FromNativePayload(ShaderConversionReport report, string payloadHash,
            string snapshotHash, bool expandedSnapshot)
        {
            RequireServiceFreeReport(report);
            RequireValid(report.NativeUrpCamera != null && !string.IsNullOrEmpty(payloadHash)
                && report.NativeUrpCamera.ShaderSha256 == payloadHash, "Converted native camera Shader payload differs from its report");
            return new ServiceFreeStaticShaderProof(report, snapshotHash, payloadHash, expandedSnapshot);
        }

        private static void RequireServiceFreeReport(ShaderConversionReport report)
            => Require(!string.IsNullOrEmpty(report.SerializedFile) && report.OriginalProgramCount > 0
                && (report.NativeUrpCamera == null ? report.VertexConversions.Count > 0 && report.StageConversions.Count == 0
                    : report.VertexConversions.Count == 0 && report.NativeUrpCamera.ConvertedBanks > 0 && report.StageConversions.Count > 0
                        && report.OutputProgramCount - report.OriginalProgramCount == report.StageConversions.Count)
                && report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0 && report.MonoToSpi == null,
                "Static companion proof requires a service-free shader report");
        private static void ValidateShader(AssetTypeValueField tree, string version, bool bigEndian, byte[] originalPayload, ShaderConversionReport report)
        {
            RequirePreserved(tree.WriteToByteArray(bigEndian).SequenceEqual(originalPayload), "Static companion complete Shader does not round-trip");
            var schema = ShaderSerializationSchema.Read(tree); Require(!schema.IsPlayer, "Static companion proof requires the original non-player source schema");
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 1, "Static companion proof requires one original pass");
            var pass = Items(subs[0], "m_Passes")[0];
            Require(!Field(pass, "m_HasInstancingVariant").AsBool && !LegacyUnlitRule.HasProceduralInstancingVariant(pass),
                "Static companion has an original object-instancing capability");
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Static companion has an unresolved name index"); return name; }
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version, true);
            Require(!layout.IsMixed, "Static companion proof requires a complete single D3D11 backend");
            var programs = layout.TargetPrograms;
            RequireValid(programs.Count == report.OutputProgramCount && report.OriginalProgramCount < programs.Count, "Static companion report differs from the physical program table");
            var covered = new HashSet<int>(); var originalReferences = new HashSet<long>();
            foreach (string stage in new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" })
            {
                if (!pass.Children.Any(child => child.FieldName == stage)) continue;
                var records = Items(Field(pass, stage), "m_SubPrograms");
                Require(stage == "progVertex" || stage == "progFragment" || records.Count == 0, "Static companion proof excludes additional executable stages");
                foreach (var record in records)
                {
                    int index = checked((int)Number(record, "m_BlobIndex")); RequireValid(index >= 0 && index < programs.Count, "Static companion program index is invalid"); covered.Add(index);
                    var selectors = Items(record, schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices")
                        .Concat(schema.EntrySize == 8 ? Enumerable.Empty<AssetTypeValueField>() : Items(record, "m_LocalKeywordIndices")).Select(Number).Select(Name);
                    Require(!selectors.Any(IsObjectSelector) && Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0,
                        "Static companion contains an object-instancing selector or structured resource");
                    Require(Items(record, "m_ConstantBuffers").All(group => Items(group, "m_StructParams").Count == 0
                        && !Name(Number(group, "m_NameIndex")).StartsWith("UnityInstancing_", StringComparison.Ordinal)
                        && Name(Number(group, "m_NameIndex")) != "UnityDrawCallInfo"), "Static companion contains original instance/base/structured buffers");
                    if (index < report.OriginalProgramCount) CollectNames(record, originalReferences);
                }
            }
            RequireValid(covered.SetEquals(Enumerable.Range(0, programs.Count)), "Static companion source/added program coverage is incomplete");
            foreach (var bytes in programs.Take(report.OriginalProgramCount))
            {
                var envelope = UnityProgram.Parse(bytes); var validation = D3D11ProgramValidator.Validate(envelope.Dxbc);
                RequireProgram(validation.RejectionKind, "Static companion original DXBC: " + string.Join("; ", validation.Diagnostics));
                var sections = DxbcFormat.ParseContainer(envelope.Dxbc);
                Require(sections.Where(section => section.Tag == "ISGN").SelectMany(section => DxbcFormat.DecodeSignature(section.Data))
                    .All(input => input.SystemValue != DxbcFormat.InstanceId && !input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)),
                    "Static companion original source has an instance-generated input");
                var shader = DxbcFormat.DecodeShader(DxbcProgramModel.ShaderSection(sections).Data);
                Require(!shader.Instructions.Any(instruction => instruction.Opcode == DxbcFormat.DclInputSgv
                    && instruction.Suffix.Contains(DxbcFormat.InstanceId)), "Static companion source has an undeclared original instance mechanism");
            }
            // Undo only this converter's deterministic append operations, then replay
            // its complete qualification. Unused original names remain source data.
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var array = Array(Field(Field(pass, stage), "m_SubPrograms"));
                ReplaceArray(array, array.Children.Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
            }
            var spiNames = names.Where(pair => pair.Value == "STEREO_INSTANCING_ON").ToArray();
            var viewNames = names.Where(pair => pair.Value == "UnityStereoViewBuffer").ToArray();
            RequireValid(spiNames.Length == 1 && viewNames.Length == 1, "Static companion appended names are absent or ambiguous");
            long spi = spiNames[0].Key, view = viewNames[0].Key;
            var removed = new HashSet<long> { spi };
            if (view > spi)
            {
                RequireValid(view == spi + 1 && !originalReferences.Contains(view), "Static companion appended view-name provenance differs"); removed.Add(view);
            }
            var nameArray = Array(Field(pass, "m_NameIndices")); ReplaceArray(nameArray, nameArray.Children.Where(pair => !removed.Contains(Number(pair, "second"))).ToList());
            RequireValid(Items(pass, "m_NameIndices").Max(pair => Number(pair, "second")) + 1 == spi, "Static companion appended selector-name provenance differs");
            layout.Write(programs.Take(report.OriginalProgramCount).ToList());
            var replay = LegacyUnlitRule.PatchLegacy(tree, version, false);
            Require(replay.Report.StageConversions.Count == 0 && replay.Report.RuntimeRequirements.Count == 0 && replay.Report.RuntimeBufferPlans.Count == 0,
                "Static companion replay requires an unfulfilled source service");
            RequirePreserved(replay.Report.OriginalProgramCount == report.OriginalProgramCount && replay.Report.OutputProgramCount == report.OutputProgramCount
                && replay.Report.VertexConversions.Count == report.VertexConversions.Count
                && replay.Report.VertexConversions.Select((conversion, index) => SameConversion(conversion, report.VertexConversions[index])).All(same => same)
                && tree.WriteToByteArray(bigEndian).SequenceEqual(originalPayload), "Static companion complete narrow replay differs from the actual Shader");
        }

        private static ConversionReport Snapshot(ConversionReport value) => new ConversionReport
        {
            TokenCountBefore = value.TokenCountBefore, TokenCountAfter = value.TokenCountAfter,
            InputRegister = value.InputRegister, OutputRegister = value.OutputRegister, EyeTemporaryRegister = value.EyeTemporaryRegister,
            EyeBufferRegister = value.EyeBufferRegister, StereoBufferRegister = value.StereoBufferRegister,
            ViewProjectionRowsBefore = value.ViewProjectionRowsBefore.ToArray(), ViewProjectionRowsAfter = value.ViewProjectionRowsAfter.ToArray(),
            StereoBufferVectorsBefore = value.StereoBufferVectorsBefore, StereoBufferVectorsAfter = value.StereoBufferVectorsAfter,
            ChangedOriginalInstructionOffsets = value.ChangedOriginalInstructionOffsets.ToArray(), UnchangedOriginalInstructionCount = value.UnchangedOriginalInstructionCount,
            StereoCameraPositionPreserved = value.StereoCameraPositionPreserved, CameraEyeInstructionOffset = value.CameraEyeInstructionOffset
        };
        private static bool SameConversion(ConversionReport a, ConversionReport b)
            => a.TokenCountBefore == b.TokenCountBefore && a.TokenCountAfter == b.TokenCountAfter
                && a.InputRegister == b.InputRegister && a.OutputRegister == b.OutputRegister && a.EyeTemporaryRegister == b.EyeTemporaryRegister
                && a.EyeBufferRegister == b.EyeBufferRegister && a.StereoBufferRegister == b.StereoBufferRegister
                && a.StereoBufferVectorsBefore == b.StereoBufferVectorsBefore && a.StereoBufferVectorsAfter == b.StereoBufferVectorsAfter
                && a.UnchangedOriginalInstructionCount == b.UnchangedOriginalInstructionCount && a.StereoCameraPositionPreserved == b.StereoCameraPositionPreserved
                && a.CameraEyeInstructionOffset == b.CameraEyeInstructionOffset && a.ViewProjectionRowsBefore.SequenceEqual(b.ViewProjectionRowsBefore)
                && a.ViewProjectionRowsAfter.SequenceEqual(b.ViewProjectionRowsAfter) && a.ChangedOriginalInstructionOffsets.SequenceEqual(b.ChangedOriginalInstructionOffsets);

        private static bool IsObjectSelector(string name) => name == "INSTANCING_ON" || name == "PROCEDURAL_INSTANCING_ON" || name == "DOTS_INSTANCING_ON";
        private static void CollectNames(AssetTypeValueField field, HashSet<long> names)
        { if (field.FieldName == "m_NameIndex") names.Add(Number(field)); foreach (var child in field.Children) CollectNames(child, names); }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
