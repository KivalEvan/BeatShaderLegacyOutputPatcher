using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Private Unity 6 player Shader for an ordered family of linked legacy D3D11 graphics passes.</summary>
    /// <remarks>Load the private Shader through a separate ContentFile namespace. The original asset remains the
    /// owner of its materials, geometry and textures. This artifact supplies no camera, buffers or draw schedule.</remarks>
    public sealed partial class PreparedLegacyGraphicsPasses
    {
        private const int VertexFragmentMask = 6;
        private const int GeometryProgramMask = 14;
        private const int NativeD3D11 = 4;
        private const int Tier3 = 3;
        private const int LegacyEnvelope = 201806140;
        private const int PlayerEnvelope = 202012090;

        private static readonly string[] Stages = { "progVertex", "progGeometry", "progFragment" };
        private static readonly int[] StageKinds = { 1, 2, 0 };
        private static readonly int[] ProgramTypes = { 15, 19, 17 };
        internal readonly OriginalContentPlanData Data;

        private PreparedLegacyGraphicsPasses(byte[] archive, string member, ulong memberBytes, long pathId, string name,
            string sourceHash, int[] sourcePasses, string[] passTags, FullscreenProjection fullscreen)
        {
            SerializedFile = member;
            ShaderPathId = pathId;
            ShaderName = name;
            SourceShaderSha256 = sourceHash;
            ArchiveSha256 = OriginalContentLoadPlan.Hash(archive);
            SourcePassIndices = System.Array.AsReadOnly((int[])sourcePasses.Clone());
            PassTags = System.Array.AsReadOnly((string[])passTags.Clone());
            Fullscreen = fullscreen;
            var published = new OriginalContentLoadPlan.Member
            {
                Id = member,
                Name = member,
                Role = OriginalArchiveRole.Consumer,
                Bytes = memberBytes,
                Serialized = true,
                Objects = new Dictionary<long, int> { [pathId] = (int)AssetClassID.Shader }
            };
            var empty = System.Array.Empty<byte>();
            Data = new OriginalContentPlanData(archive, empty, new[] { published }, ArchiveSha256,
                OriginalContentLoadPlan.Hash(empty), null, "graphics", member, null, 0);
        }

        /// <summary>Exact ContentFile member in the private archive.</summary>
        public string SerializedFile { get; }
        /// <summary>Private Shader PathID, local to the artifact's namespace.</summary>
        public long ShaderPathId { get; }
        /// <summary>Expected native Shader name.</summary>
        public string ShaderName { get; }
        /// <summary>Source pass ordinals in their unchanged authored order.</summary>
        public IReadOnlyList<int> SourcePassIndices { get; }
        /// <summary>LightMode and Name for each corresponding private pass.</summary>
        public IReadOnlyList<string> PassTags { get; }
        /// <summary>SHA-256 of the unchanged source Shader payload.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the private shader archive.</summary>
        public string ArchiveSha256 { get; }
        /// <summary>Caller-owned copy for staging as native content.</summary>
        public byte[] CopyArchiveBytes() => (byte[])Data.ConsumerBytes.Clone();

        /// <summary>Gets the borrowed Shader from this plan's live controlled-preview lease.</summary>
        /// <remarks>Destroy caller-owned Materials and retire queued draws before releasing the lease.</remarks>
        public Shader GetPrivateShader(OriginalContentLease lease)
        {
            if (lease == null) throw new ArgumentNullException(nameof(lease));
            if (!lease.OwnsLegacyGraphicsPlan(this) || !lease.IsLoaded)
                throw new InvalidOperationException("Legacy graphics requires its exact live controlled-preview lease.");
            var shader = lease.GetObject(SerializedFile, ShaderPathId) as Shader;
            int expected = PassTags.Count + (SupportsStereoFullscreen ? 1 : 0);
            Ensure(shader && shader.name == ShaderName && shader.isSupported && shader.subshaderCount == 1
                && shader.passCount == expected && shader.GetPassCountInSubshader(0) == expected,
                "The player did not select the prepared legacy graphics pass family.");
            var lightMode = new UnityEngine.Rendering.ShaderTagId("LightMode");
            for (int index = 0; index < PassTags.Count; index++)
                Ensure(shader.FindPassTagValue(index, lightMode).name == PassTags[index],
                    "The player changed the prepared legacy graphics pass order.");
            if (SupportsStereoFullscreen)
                Ensure(shader.FindPassTagValue(1, lightMode).name == StereoTag, "The player changed the fullscreen stereo pass.");
            return shader;
        }

        /// <summary>Re-encodes selected original mono SM4 vertex/pixel and geometry passes in authored order.</summary>
        /// <remarks>The closed carrier must contain one Shader and a keywordless tier-3 geometry pass with no common
        /// parameters. Its programs are replaced. Keep both input archives stable during preparation. The caller
        /// supplies pass selection, target resources and execution order relative to other shaders.</remarks>
        public static PreparedLegacyGraphicsPasses Prepare(byte[] sourceArchive, string sourceMember, long sourceShaderPathId,
            int sourceSubshader, IReadOnlyList<int> sourcePassIndices, byte[] playerCarrier, int carrierPass,
            OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
            => PrepareCore(sourceArchive, sourceMember, sourceShaderPathId, sourceSubshader, sourcePassIndices,
                playerCarrier, carrierPass, false, limits, cancellationToken);

        internal static PreparedLegacyGraphicsPasses PrepareCore(byte[] sourceArchive, string sourceMember, long sourceShaderPathId,
            int sourceSubshader, IReadOnlyList<int> sourcePassIndices, byte[] playerCarrier, int carrierPass, bool geometryOnly,
            OriginalContentPlanLimits limits, CancellationToken cancellationToken, long? fullscreenMaterial = null)
        {
            if (sourceArchive == null) throw new ArgumentNullException(nameof(sourceArchive));
            if (playerCarrier == null) throw new ArgumentNullException(nameof(playerCarrier));
            if (string.IsNullOrEmpty(sourceMember)) throw new ArgumentException("Supply the exact source member.", nameof(sourceMember));
            if (sourceSubshader < 0) throw new ArgumentOutOfRangeException(nameof(sourceSubshader));
            if (sourcePassIndices == null) throw new ArgumentNullException(nameof(sourcePassIndices));
            int passCount = sourcePassIndices.Count;
            if (passCount < 1 || passCount > 64)
                throw new ArgumentException("Supply between 1 and 64 authored pass indices.", nameof(sourcePassIndices));
            var selected = new int[passCount];
            int previous = -1;
            for (int index = 0; index < selected.Length; index++)
            {
                int pass = sourcePassIndices[index];
                if (pass <= previous)
                    throw new ArgumentException("Supply unique nonnegative pass indices in authored order.", nameof(sourcePassIndices));
                selected[index] = previous = pass;
            }
            if (carrierPass < 0) throw new ArgumentOutOfRangeException(nameof(carrierPass));
            var budget = OriginalContentLoadPlan.SnapshotLimits(limits);
            var originals = ReadGraphicsSource(sourceArchive, playerCarrier, budget, cancellationToken, out int available);
            var source = originals.Single(member => member.Name == sourceMember && (member.Flags & 4) != 0);
            return PrepareMember(source.Bytes, sourceShaderPathId, sourceSubshader, selected, playerCarrier, carrierPass,
                geometryOnly, budget, available, cancellationToken, fullscreenMaterial);
        }

        private static List<OriginalContentArchive.Member> ReadGraphicsSource(byte[] sourceArchive, byte[] playerCarrier,
            OriginalContentPlanLimits budget, CancellationToken cancellationToken, out int available)
        {
            if (sourceArchive == null) throw new ArgumentNullException(nameof(sourceArchive));
            if (playerCarrier == null) throw new ArgumentNullException(nameof(playerCarrier));
            if ((long)sourceArchive.Length + playerCarrier.Length > budget.MaximumArchiveBytes)
                throw new InvalidDataException("Graphics shader inputs exceed the archive budget.");
            cancellationToken.ThrowIfCancellationRequested();
            using var measurement = ConversionMeasurements.BeginSpan("preparation.legacy-graphics-source-read");
            var originals = OriginalContentArchive.Read(sourceArchive, budget.MaximumExpandedBytes, budget.MaximumMembers);
            available = checked(budget.MaximumExpandedBytes - (int)originals.Sum(member => member.Bytes.LongLength));
            if (available <= 0) throw new InvalidDataException("Graphics shader inputs exceed the expanded byte budget.");
            return originals;
        }

        internal static PreparedLegacyGraphicsPasses PrepareMember(byte[] source, long sourceShaderPathId,
            int sourceSubshader, int[] selected, byte[] playerCarrier, int carrierPass, bool geometryOnly,
            OriginalContentPlanLimits budget, int available, CancellationToken cancellationToken, long? fullscreenMaterial = null,
            FullscreenPassOptions options = FullscreenPassOptions.None)
        {
            var destination = OriginalContentArchive.Read(playerCarrier, available, 1);
            var carrier = destination.Single(member => (member.Flags & 4) != 0);
            var manager = new AssetsManager();
            try
            {
                var sourceFile = manager.LoadAssetsFile(new MemoryStream(source, false), "legacy-geometry-source", false);
                var carrierFile = manager.LoadAssetsFile(new MemoryStream(carrier.Bytes, false), "legacy-geometry-carrier", false);
                var sourceInfo = sourceFile.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == sourceShaderPathId);
                var targetInfo = carrierFile.file.GetAssetsOfType(AssetClassID.Shader).Single();
                Ensure(carrierFile.file.AssetInfos.Count == 1 && carrierFile.file.Metadata.Externals.Count == 0
                    && !sourceFile.file.Header.Endianness && !carrierFile.file.Header.Endianness
                    && carrierFile.file.Metadata.UnityVersion.StartsWith("6000.3.", StringComparison.Ordinal),
                    "Graphics shader requires a closed, little-endian Unity 6.3 player carrier.");
                var sourceTree = manager.GetBaseField(sourceFile, sourceInfo);
                var sourcePayload = PreviewNativeSchedulingArtifact.ReadObject(sourceFile.file, sourceInfo);
                Ensure(sourceTree.WriteToByteArray(false).AsSpan().SequenceEqual(sourcePayload), "Legacy Shader payload failed its round trip.");
                var tree = manager.GetBaseField(carrierFile, targetInfo);
                Ensure(tree.WriteToByteArray(false).AsSpan().SequenceEqual(PreviewNativeSchedulingArtifact.ReadObject(carrierFile.file, targetInfo)),
                    "Player Shader carrier failed its round trip.");
                string sourceHash = OriginalContentLoadPlan.Hash(sourcePayload);
                var fullscreen = fullscreenMaterial.HasValue
                    ? ReadFullscreenMaterial(manager, sourceFile, fullscreenMaterial.Value, sourceShaderPathId, sourceHash, options)
                    : null;
                string name = "Hidden/ShaderConversion/LegacyGraphics/" + sourceHash + "/"
                    + sourceSubshader.ToString(CultureInfo.InvariantCulture) + "/"
                    + string.Join(".", selected.Select(index => index.ToString(CultureInfo.InvariantCulture)));
                if (fullscreen != null) name += "/Fullscreen/" + fullscreen.SelectorSha256;
                var tags = selected.Select(index => "ShaderConversionLegacyGraphics" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
                name = Project(sourceTree, sourceFile.file.Metadata.UnityVersion, sourceSubshader, selected, geometryOnly,
                    tree, carrierFile.file.Metadata.UnityVersion, carrierPass, name, tags, cancellationToken, fullscreen, (options & FullscreenPassOptions.Stereo) != 0);
                fullscreen?.FinishInputs();
                cancellationToken.ThrowIfCancellationRequested();
                var payload = tree.WriteToByteArray(false);
                targetInfo.SetNewData(payload);
                using (var output = new MemoryStream())
                {
                    using (var writer = new AssetsFileWriter(output)) carrierFile.file.Write(writer);
                    carrier.Bytes = output.ToArray();
                }
                long id = targetInfo.PathId;
                manager.UnloadAll();
                var replay = manager.LoadAssetsFile(new MemoryStream(carrier.Bytes, false), "legacy-geometry-replay", false);
                Ensure(replay.file.AssetInfos.Count == 1 && replay.file.Metadata.Externals.Count == 0
                    && PreviewNativeSchedulingArtifact.ReadObject(replay.file,
                        replay.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == id)).AsSpan().SequenceEqual(payload),
                    "Published player Shader differs from its exact projected payload.");
                carrier.Bytes = OriginalSharedSerializedProjection.CreateClosedContent(carrier.Bytes, new HashSet<long> { id },
                    System.Array.Empty<ShaderConversion.Experimental.OriginalDependencies.OriginalGraphPointerOccurrence>(),
                    null, budget, null, out _);
                var archive = OriginalPreviewArchiveWriter.Write(playerCarrier, destination, budget.MaximumArchiveBytes, available, 1);
                OriginalContentArchive.VerifyMembers(archive, available, 1, destination);
                return new PreparedLegacyGraphicsPasses(archive, carrier.Name, (ulong)carrier.Bytes.Length,
                    id, name, sourceHash, selected, tags, fullscreen);
            }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new InvalidDataException(failure.Message, failure); }
            finally { manager.UnloadAll(); }
        }

        private static string Project(AssetTypeValueField source, string sourceVersion, int subshaderIndex,
            int[] selected, bool geometryOnly, AssetTypeValueField target, string targetVersion,
            int targetIndex, string name, string[] tags, CancellationToken token, FullscreenProjection fullscreen, bool includeStereo)
        {
            var sourceSchema = ShaderSerializationSchema.Read(source);
            var targetSchema = ShaderSerializationSchema.Read(target);
            Ensure((sourceSchema.IsPlayer ? fullscreen != null : sourceSchema.SupportsEnvelope(LegacyEnvelope)) && targetSchema.IsPlayer
                && Items(source, "platforms").Count == 1 && Number(Items(source, "platforms")[0]) == NativeD3D11
                && Items(target, "platforms").Count == 1 && Number(Items(target, "platforms")[0]) == NativeD3D11,
                "Graphics conversion requires supported D3D11-only source and player Shader schemas.");
            var sourceLayout = sourceSchema.IsPlayer ? null : ShaderProgramLayout.Read(source, sourceSchema.EntrySize, sourceVersion, converted: true);
            var playerSource = sourceSchema.IsPlayer ? Unity2021ShaderSchema.Inspect(source) : null;
            if (playerSource != null)
                Ensure(fullscreen.InvalidKeywords.All(key => !playerSource.KeywordNames.Contains(key)),
                    "Fullscreen source Material has an invalid keyword declared by its Shader.");
            var targetLayout = ShaderProgramLayout.Read(target, targetSchema.EntrySize, targetVersion, converted: true);
            var sourceForm = Field(source, "m_ParsedForm");
            var targetForm = Field(target, "m_ParsedForm");
            var sourceSubs = Items(sourceForm, "m_SubShaders");
            Ensure(subshaderIndex < sourceSubs.Count, "Legacy graphics subshader is missing.");
            var sourcePasses = Items(sourceSubs[subshaderIndex], "m_Passes");
            Ensure(selected[selected.Length - 1] < sourcePasses.Count, "Legacy graphics pass is missing.");
            var targetSub = Items(targetForm, "m_SubShaders").Single();
            var targetPasses = Items(targetSub, "m_Passes");
            Ensure(targetIndex < targetPasses.Count, "Player graphics carrier pass is missing.");
            var template = targetPasses[targetIndex];
            Ensure(Number(template, "m_Type") == 0 && Number(template, "m_ProgramMask") == GeometryProgramMask
                && Text(targetForm, "m_FallbackName").Length == 0,
                "Legacy graphics conversion needs an explicit vertex/geometry/fragment carrier without fallback.");
            Ensure(Items(Field(targetSub, "m_Tags"), "tags").Any(tag => Text(tag, "first") == "RenderPipeline"
                && Text(tag, "second") == "UniversalPipeline"), "Graphics carrier needs a URP subshader.");
            var programs = new List<byte[]>();
            var outputPasses = new List<AssetTypeValueField>(selected.Length);
            int recordCount = 0;
            for (int ordinal = 0; ordinal < selected.Length; ordinal++)
                ProjectPass(ordinal, fullscreen, tags[ordinal]);

            if (includeStereo && selected.Length == 1 && fullscreen?.CanTryStereo == true)
            {
                // A rejected optional variant must leave the original mono carrier byte-for-byte intact.
                int start = programs.Count;
                int count = recordCount;
                try
                {
                    Ensure(fullscreen.FullscreenTransform, "The per-eye transform does not support a shared fullscreen quad.");
                    var stereo = fullscreen.NewStereoProjection();
                    ProjectPass(0, stereo, StereoTag);
                    fullscreen.AcceptStereo(stereo);
                    name += "/Stereo";
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException
                    || error is UnsupportedShaderException || error is UnsupportedProgramException)
                {
                    programs.RemoveRange(start, programs.Count - start);
                    outputPasses.RemoveRange(1, outputPasses.Count - 1);
                    recordCount = count;
                    fullscreen.Reason = error.Message;
                }
            }

            void ProjectPass(int ordinal, FullscreenProjection projection, string passTag)
            {
                token.ThrowIfCancellationRequested();
                var original = sourcePasses[selected[ordinal]];
                int mask = checked((int)Number(original, "m_ProgramMask"));
                Ensure(Number(original, "m_Type") == 0 && (mask == VertexFragmentMask && !geometryOnly
                    || mask == GeometryProgramMask && projection == null),
                    "Selected legacy graphics pass has an unsupported stage family.");
                var pass = template.Clone();
                SetNumber(Field(pass, "m_ProgramMask"), mask);
                var names = Items(original, "m_NameIndices").ToDictionary(value => Number(value, "second"), value => Text(value, "first"));
                var dxbc = new List<byte[]>();
                var plans = new List<OriginalSpiPipelineStagePlan>();
                var splitPlans = playerSource == null ? null : new List<Original2021StagePlan>(2);
                for (int stage = 0; stage < Stages.Length; stage++)
                {
                    var newStage = Field(pass, Stages[stage]);
                    var buckets = Items(newStage, "m_PlayerSubPrograms");
                    var parameterBuckets = Items(newStage, "m_ParameterBlobIndices");
                    Ensure(buckets.Count == 4 && parameterBuckets.Count == 4 && buckets.Sum(value => Array(value).Children.Count) == 1
                        && parameterBuckets.Sum(value => Array(value).Children.Count) == 1
                        && Array(buckets[Tier3]).Children.Count == 1 && Array(parameterBuckets[Tier3]).Children.Count == 1
                        && Field(newStage, "m_CommonParameters").Children.All(field => Array(field).Children.Count == 0),
                        "Graphics carrier stage needs one tier-3 private parameter association and no common parameters.");
                    if (stage == 1 && mask == VertexFragmentMask)
                    {
                        foreach (string field in new[] { "m_PlayerSubPrograms", "m_ParameterBlobIndices" })
                            foreach (var bucket in Items(newStage, field))
                                ReplaceArray(Array(bucket), new List<AssetTypeValueField>());
                        continue;
                    }
                    int programType = ProgramTypes[stage], kind = StageKinds[stage];
                    var playerRecord = Array(buckets[Tier3]).Children.Single();
                    var parameterRef = Array(parameterBuckets[Tier3]).Children.Single();
                    var playerProgram = UnityProgram.Parse(targetLayout.TargetPrograms[checked((int)Number(playerRecord, "m_BlobIndex"))]);
                    Ensure(playerProgram.Version == PlayerEnvelope && playerProgram.ProgramType == programType
                        && playerProgram.Keywords.Length == 0 && playerProgram.LocalKeywords.Length == 0,
                        "Graphics stage carrier has an unexpected envelope or selector.");
                    AssetTypeValueField record;
                    byte[] parameters;
                    if (playerSource != null)
                    {
                        parameters = ProjectSplitFullscreenStage(playerSource, sourceSchema, original, Stages[stage], names,
                            kind, programType, playerProgram, projection, sourceForm, sourceVersion, out record, out var splitPlan);
                        splitPlans.Add(splitPlan);
                    }
                    else
                    {
                        record = SelectGraphicsRecord(Field(original, Stages[stage]), programType, names, projection);
                        var oldProgram = UnityProgram.Parse(sourceLayout.TargetPrograms[checked((int)Number(record, "m_BlobIndex"))]);
                        Ensure(oldProgram.Version == LegacyEnvelope && oldProgram.ProgramType == programType
                            && (projection == null ? oldProgram.Keywords.Length == 0
                                : oldProgram.Keywords.SequenceEqual(Items(record, "m_GlobalKeywordIndices").Select(Number).Select(key => names[key]))),
                            "Graphics stage envelope and selector differ from the verified source or carrier type.");
                        if (projection != null)
                            Ensure(oldProgram.LocalKeywords.SequenceEqual(Items(record, "m_LocalKeywordIndices").Select(Number).Select(key => names[key])),
                                "Fullscreen source envelope has a different local selector.");
                        else Ensure(oldProgram.LocalKeywords.Length == 0, "Legacy graphics source envelope has a local selector.");
                        var oldLayout = OriginalSpiPipelineSourceLayout.Read(record, index => names[index], kind, projection?.IsStereo == true, false, false, oldProgram.Dxbc);
                        Ensure(oldLayout.Arrays.Count == 0 && oldLayout.Structured == null
                            && (projection != null || oldLayout.Textures.Count == 0 && oldLayout.Samplers.Count == 0),
                            "Legacy graphics pass requires an unqualified shader resource.");
                        parameters = Repack(oldProgram, playerProgram, record, oldLayout.Buffers, kind, projection, oldLayout,
                            index => names[index], sourceForm, sourceVersion);
                        plans.Add(oldLayout.Plan);
                    }
                    dxbc.Add(playerProgram.Dxbc);
                    SetNumber(Field(playerRecord, "m_BlobIndex"), programs.Count);
                    SetNumber(Field(playerRecord, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements"));
                    SetNumber(parameterRef, programs.Count + 1);
                    programs.Add(playerProgram.Encode());
                    programs.Add(parameters);
                    recordCount++;
                }
                var link = projection?.IsStereo == true
                    ? D3D11OriginalCaptureArrayContract.ValidateFullscreen(dxbc[0], dxbc[1],
                        splitPlans == null ? VertexPixelPlan(plans[0]) : splitPlans[0],
                        splitPlans == null ? VertexPixelPlan(plans[1]) : splitPlans[1],
                        projection.Textures[0].Register, projection.Textures[0].SamplerRegister)
                    : splitPlans != null
                    ? D3D11Original2021Source.ValidateLink(dxbc[0], splitPlans[0], dxbc[1], splitPlans[1])
                    : mask == VertexFragmentMask
                    ? D3D11Original2021Source.ValidateLink(dxbc[0], VertexPixelPlan(plans[0]), dxbc[1], VertexPixelPlan(plans[1]))
                    : D3D11OriginalSpiPipelineSource.ValidateLink(dxbc, plans, out _);
                if (!link.Success)
                    throw new NotSupportedException($"Legacy graphics pass {selected[ordinal]} stage link failed: " + string.Join("; ", link.Diagnostics));
                var state = Field(pass, "m_State");
                projection?.VerifyTextureInputs(dxbc[dxbc.Count - 1]);
                projection?.ReadDrawLayout(dxbc[0], Field(original, "m_State"));
                if (includeStereo && projection != null && (projection.IsStereo || projection.CanTryStereo))
                    projection.FullscreenTransform = !projection.UsesOtherQuadInputs && !projection.PixelReadsMatrix
                        && D3D11CameraDepthArrayContract.HasFullscreenTransform(dxbc[0], dxbc[1],
                            projection.ObjectRegister, projection.ProjectionRegister, projection.IsStereo);
                CopyRasterState(Field(original, "m_State"), state);
                Field(state, "m_Name").AsString = passTag;
                var mode = Items(Field(state, "m_Tags"), "tags").Single(tag =>
                    Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                Field(mode, "second").AsString = passTag;
                Field(pass, "m_HasInstancingVariant").AsBool = false;
                Field(pass, "m_HasProceduralInstancingVariant").AsBool = false;
                outputPasses.Add(pass);
            }
            CopyProperties(sourceForm, targetForm);
            fullscreen?.DeclarePrivateTextures(targetForm);
            if (fullscreen?.Stereo != null)
            {
                var properties = Array(Field(Field(targetForm, "m_PropInfo"), "m_Props"));
                properties.Children.Add(PreviewNamedGlobalTexturePropertyArtifact.CreateHiddenTextureProperty(properties, StereoImage, 5));
            }
            Field(target, "m_Name").AsString = Field(targetForm, "m_Name").AsString = name;
            ReplaceArray(Array(Field(targetSub, "m_Passes")), outputPasses);
            targetLayout.Write(programs);
            var inspected = Unity2021ShaderSchema.Inspect(target);
            Ensure(inspected.Variants.Count == recordCount && inspected.Entries.Count == programs.Count
                && inspected.Entries.Zip(programs, (actual, expected) => actual.AsSpan().SequenceEqual(expected)).All(equal => equal),
                "Player graphics table did not round trip with the exact programs and parameter entries.");
            return name;
        }

        private static Original2021StagePlan VertexPixelPlan(OriginalSpiPipelineStagePlan plan)
            => new Original2021StagePlan(plan.Stage, plan.Stereo, plan.Buffers, plan.Textures, plan.Samplers,
                plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer, plan.StructuredBufferRegister, plan.StructuredBufferByteStride);

        private static byte[] Repack(UnityProgram source, UnityProgram target, AssetTypeValueField record,
            IReadOnlyList<OriginalSpsSourceBuffer> buffers, int kind, FullscreenProjection fullscreen,
            OriginalSpiPipelineSourceLayout layout, Func<long, string> name, AssetTypeValueField sourceForm, string sourceVersion)
        {
            var binding = source.Bindings;
            int split = ValidateGraphicsChannels(source, kind, Items(Field(record, "m_Channels"), "m_Channels"), fullscreen);
            var parameters = new byte[4 + binding.Length - split];
            Buffer.BlockCopy(BitConverter.GetBytes(PlayerEnvelope), 0, parameters, 0, 4);
            Buffer.BlockCopy(binding, split, parameters, 4, binding.Length - split);
            var parsed = Unity2021Parameters.Parse(parameters);
            Ensure(parsed.Groups.Count == buffers.Count + 1 && parsed.Groups[0].Parameters.Count == 0
                && parsed.Groups[0].Structures.Count == 0
                && parsed.Bindings.Count == buffers.Count + (fullscreen == null ? 0 : layout.Textures.Count + layout.Samplers.Count),
                "Legacy graphics split contains unexpected parameter groups or bindings.");
            foreach (var expected in buffers)
            {
                var group = parsed.Groups.Single(value => value.Name == expected.Layout.SourceBufferName);
                var slot = parsed.Bindings.Single(value => value.Name == group.Name);
                Ensure(slot.Kind == 1 && slot.Slot == expected.Register && slot.Extra == 0
                    && group.Size == expected.Layout.ByteSize && group.Structures.Count == 0 && group.Parameters.Count == expected.Layout.Members.Count,
                    "Legacy graphics split changed an original buffer binding or extent.");
                foreach (var member in expected.Layout.Members)
                {
                    var field = member.Parameter;
                    var actual = group.Parameters.Single(value => value.Name == field.Semantic);
                    Ensure(actual.Offset == field.ByteOffset && actual.Type == (int)field.NumericType
                        && actual.ArraySize == field.ArrayCount && actual.Columns == field.ComponentCount
                        && actual.Rows == Math.Max(field.MatrixRows, 1) && actual.Matrix == (field.MatrixRows == 0 ? 0 : 1),
                        "Legacy graphics split changed a typed buffer field.");
                }
            }
            target.Header = source.Header;
            target.CodeHeader = source.CodeHeader;
            target.Dxbc = source.Dxbc;
            target.Bindings = binding.AsSpan(0, split).ToArray();
            if (fullscreen == null) return parameters;
            UnityBindings.Validate(source, record, name);
            fullscreen.ValidateAndAlias(parsed, layout, kind, source, sourceForm, sourceVersion);
            return parsed.Encode();
        }

        private static int ValidateGraphicsChannels(UnityProgram source, int kind, IReadOnlyList<AssetTypeValueField> maps, FullscreenProjection fullscreen)
        {
            var binding = source.Bindings;
            Ensure(binding.Length >= 8, "Legacy graphics binding prefix is truncated.");
            int count = BitConverter.ToInt32(binding, 4);
            Ensure(count >= 0 && count <= 32 && (kind == 1 || count == 0) && binding.Length >= 8 + 8 * count,
                "Legacy graphics channel prefix has an unsupported size.");
            Ensure(maps == null || maps.Count == count, "Serialized and embedded geometry channel counts differ.");
            var sources = new HashSet<int>();
            var destinations = new HashSet<int>();
            for (int index = 0; index < count; index++)
            {
                int from = BitConverter.ToInt32(binding, 8 + index * 8), to = BitConverter.ToInt32(binding, 12 + index * 8);
                Ensure(from >= 0 && from <= 11 && (to >= 0 && to <= 3 || to >= 5 && to <= 12)
                    && sources.Add(from) && destinations.Add(to)
                    && (maps == null || Number(maps[index], "source") == from && Number(maps[index], "target") == to),
                    "Legacy graphics has ambiguous or unsupported player vertex channels.");
                // The shared mesh supplies position and UV0 only. A remap to the same semantic
                // does not prove that the player will source it from the same mesh channel.
                if (fullscreen != null && (to == 0 && from != 0 || to == 5 && from != 4))
                    fullscreen.UsesOtherQuadInputs = true;
            }
            if (kind == 1)
                foreach (var input in DxbcOriginalPipelineFormat.Parse(source.Dxbc, kind).Inputs.Where(value => value.UsedMask != 0))
                    Ensure(fullscreen?.IsStereo == true && IsInstanceId(input)
                        || input.SystemValue == 0 && destinations.Count(slot => NativeVertexInputAbi.TargetMatches(slot, input.Name, input.SemanticIndex)) == 1,
                        "Legacy graphics vertex input is missing its unique player channel.");
            return 8 + 8 * count;
        }

        private static void CopyProperties(AssetTypeValueField source, AssetTypeValueField target)
        {
            var before = Field(Field(source, "m_PropInfo"), "m_Props");
            var after = Field(Field(target, "m_PropInfo"), "m_Props");
            Ensure(SameShape(before.TemplateField, after.TemplateField), "Legacy graphics properties do not match the player schema.");
            ReplaceArray(Array(after), Array(before).Children.Select(value => value.Clone()).ToList());
        }

        private static void CopyRasterState(AssetTypeValueField source, AssetTypeValueField target)
        {
            foreach (var field in source.Children)
            {
                if (field.FieldName == "m_Name" || field.FieldName == "m_Tags") continue;
                int index = target.Children.FindIndex(value => value.FieldName == field.FieldName);
                Ensure(index >= 0 && SameShape(field.TemplateField, target.Children[index].TemplateField),
                    "Legacy graphics raster state does not match the player schema: " + field.FieldName);
                target.Children[index] = field.Clone();
            }
            foreach (var field in target.Children)
                if (source[field.FieldName].IsDummy)
                    Ensure(field.FieldName == "conservative" && Field(field, "val").AsFloat == 0
                        && Text(field, "name") == "<noninit>", "Unexpected additional player raster state: " + field.FieldName);
        }

        private static bool SameShape(AssetTypeTemplateField left, AssetTypeTemplateField right)
            => left.Name == right.Name && left.Type == right.Type && left.ValueType == right.ValueType
                && left.IsAligned == right.IsAligned && left.IsArray == right.IsArray && left.Children.Count == right.Children.Count
                && left.Children.Zip(right.Children, SameShape).All(equal => equal);

        private static void Ensure(bool condition, string message)
        {
            if (!condition) throw new NotSupportedException(message);
        }
    }
}
