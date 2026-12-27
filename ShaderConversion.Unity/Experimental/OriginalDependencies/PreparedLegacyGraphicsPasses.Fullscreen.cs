using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using ShaderConversion.Experimental.OriginalDependencies;
using UnityEngine;
using UnityEngine.Rendering;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Optional behavior for a private fullscreen draw. Omitted options retain strict per-eye preparation.</summary>
    [Flags]
    public enum FullscreenPassOptions
    {
        /// <summary>Require explicit producers and use only the per-eye variant.</summary>
        None = 0,
        /// <summary>Also prepare a verified single-pass instanced variant for compatible main-color passes.</summary>
        Stereo = 1,
        /// <summary>Restore uniquely serialized finite float inputs read by the program but absent from ShaderLab properties.</summary>
        SavedFloats = 2,
        /// <summary>Resolve undeclared 2D samplers from a private Material, global or the player's unbound input default.</summary>
        DefaultTextures = 4,
        /// <summary>Supply identity for the implicit _MainTex_ST of a full-source Graphics.Blit or CommandBuffer.Blit.</summary>
        BlitSourceTransform = 8
    }

    public sealed partial class PreparedLegacyGraphicsPasses
    {
        private FullscreenProjection Fullscreen { get; }
        private static readonly IReadOnlyDictionary<string, RuntimeNativeBufferPlan> NoFullscreenBuffers =
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, RuntimeNativeBufferPlan>(
                new Dictionary<string, RuntimeNativeBufferPlan>());

        /// <summary>Whether preparation selected an original fullscreen Material variant.</summary>
        public bool IsFullscreen => Fullscreen != null;
        private const string StereoTag = "ShaderConversionLegacyFullscreenStereo";
        private const string StereoKeyword = "STEREO_INSTANCING_ON";
        internal const string StereoImage = "_ShaderConversion_FullscreenSceneArray";
        /// <summary>Pass 1 is a validated original stereo alternative to pass 0, not another authored draw.</summary>
        public bool SupportsStereoFullscreen => Fullscreen?.Stereo != null;
        internal IReadOnlyDictionary<string, RuntimeNativeBufferPlan> StereoFullscreenBuffers
            => Fullscreen?.Stereo?.PublishedBuffers ?? NoFullscreenBuffers;
        /// <summary>Exact saved float values recovered from the source Material for otherwise undeclared uniforms.</summary>
        public IReadOnlyDictionary<string, float> RecoveredFloats => Fullscreen?.Recovered ?? NoRecovered;
        private static readonly IReadOnlyDictionary<string, float> NoRecovered =
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, float>(new Dictionary<string, float>());
        internal bool IsImplicitTexture(string name) => Fullscreen?.ImplicitTextures?.Contains(name) == true;
        internal bool HasImplicitTransform(string name) => Fullscreen?.ImplicitTransforms?.Contains(name) == true;
        internal bool UseBlitSourceTransform => Fullscreen != null && (Fullscreen.Options & FullscreenPassOptions.BlitSourceTransform) != 0
            && Fullscreen.TransformTextures.Contains("_MainTex");
        /// <summary>Reason an attempted optional stereo projection fell back to the per-eye pass, otherwise null.</summary>
        public string StereoFallbackReason => Fullscreen?.Reason;
        /// <summary>Source Material whose authored local keyword state selected the private pass.</summary>
        public long? FullscreenMaterialPathId => Fullscreen?.MaterialPathId;
        /// <summary>SHA-256 of the retained Material payload used for source selection.</summary>
        public string FullscreenMaterialSha256 => Fullscreen?.MaterialSha256;
        /// <summary>Private constant-buffer names with exact original fields and offsets. The caller supplies the values per draw.</summary>
        public IReadOnlyDictionary<string, RuntimeNativeBufferPlan> FullscreenBuffers => Fullscreen?.PublishedBuffers ?? NoFullscreenBuffers;
        /// <summary>Original pixel texture dimensions, bindings and sampler registers.</summary>
        public IReadOnlyList<OriginalSpsSourceTexture> FullscreenTextures => Fullscreen?.Textures ?? System.Array.Empty<OriginalSpsSourceTexture>();
        internal bool SupportsFullscreenQuad => Fullscreen?.SupportsQuad == true;
        internal CullMode FullscreenCull => Fullscreen.Cull;
        internal bool SupportsColorOnlyFullscreenTarget => Fullscreen?.SupportsColorOnlyTarget == true;
        internal bool SupportsPrivateFullscreenDepth => Fullscreen?.SupportsPrivateDepth == true;
        internal IReadOnlyCollection<string> FullscreenTexelSizeTextures => Fullscreen.TexelSizeTextures;
        internal IReadOnlyCollection<string> FullscreenTransformTextures => Fullscreen.TransformTextures;
        internal IReadOnlyDictionary<string, bool> FullscreenAuthoredKeywordStates => Fullscreen.AuthoredKeywordStates;
        internal bool TryGetFullscreenZeroWeightGuard(string texture, out string scalar)
            => Fullscreen.ZeroWeightGuards.TryGetValue(texture, out scalar);

        /// <summary>Projects one authored mono VS/PS pass for the exact stored local Material selector.</summary>
        /// <remarks>Preserves the selected DXBC and raster state in a separate keywordless player Shader.
        /// The caller must supply fullscreen geometry, per-eye texture and camera values, and a draw schedule.
        /// Original objects, programs and other variants are untouched.</remarks>
        public static PreparedLegacyGraphicsPasses PrepareFullscreen(byte[] sourceArchive, string sourceMember, long sourceShaderPathId,
            long sourceMaterialPathId, int sourceSubshader, int sourcePass, byte[] playerCarrier, int carrierPass,
            OriginalContentPlanLimits limits = null, CancellationToken cancellationToken = default)
            => PrepareCore(sourceArchive, sourceMember, sourceShaderPathId, sourceSubshader, new[] { sourcePass },
                playerCarrier, carrierPass, false, limits, cancellationToken, sourceMaterialPathId);

        /// <summary>Prepares fullscreen passes for exact Material addresses in a verified consumer graph.</summary>
        /// <remarks>Prepare the catalog against <paramref name="source"/> with Material requests for the
        /// addresses. Supply explicit, nonnegative subshader and pass indices. The result has one entry per
        /// request in input order. Missing Materials and unsupported passes report individual holds.
        /// Invalid graph associations, malformed input and cancellation fail the batch.</remarks>
        public static IReadOnlyList<(PreparedLegacyGraphicsPasses Pass, string UnsupportedReason)> PrepareFullscreenContentBatch(
            OriginalUnadmittedShaderGraphResult graph, OriginalSharedDependencyPreviewPlan source,
            OriginalContentAssetCatalog catalog, IReadOnlyList<(string Address, int Subshader, int Pass)> selections,
            byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
        {
            var groups = PrepareFullscreenContentGroups(graph, source, catalog, selections, playerCarrier, carrierPass,
                limits, cancellationToken, allowAllPasses: false);
            var results = new (PreparedLegacyGraphicsPasses Pass, string UnsupportedReason)[groups.Count];
            for (int index = 0; index < results.Length; index++)
                results[index] = (groups[index].Passes?[0], groups[index].UnsupportedReason);
            return System.Array.AsReadOnly(results);
        }

        /// <summary>Prepares an explicit pass or all authored passes of the selected subshader for each Material address.</summary>
        /// <remarks>Use -1 to request all passes. Results follow request order, and each successful group follows
        /// authored pass order. If any member cannot be prepared, the group reports a reason and exposes no
        /// partial sequence. Prepare the catalog against <paramref name="source"/> with Material requests for the addresses.
        /// The caller must draw the entire group against the same source and destination, in order.</remarks>
        public static IReadOnlyList<(IReadOnlyList<PreparedLegacyGraphicsPasses> Passes, string UnsupportedReason)> PrepareFullscreenContentGroups(
            OriginalUnadmittedShaderGraphResult graph, OriginalSharedDependencyPreviewPlan source,
            OriginalContentAssetCatalog catalog, IReadOnlyList<(string Address, int Subshader, int Pass)> selections,
            byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
            => PrepareFullscreenContentGroups(graph, source, catalog, selections, playerCarrier, carrierPass,
                limits, cancellationToken, allowAllPasses: true);

        /// <summary>Prepares ordered groups with explicit stereo and material recovery options.</summary>
        /// <remarks>Pass zero always remains the per-eye path. Use the stereo variant only for compatible XR targets.</remarks>
        public static IReadOnlyList<(IReadOnlyList<PreparedLegacyGraphicsPasses> Passes, string UnsupportedReason)> PrepareFullscreenContentGroups(
            OriginalUnadmittedShaderGraphResult graph, OriginalSharedDependencyPreviewPlan source,
            OriginalContentAssetCatalog catalog, IReadOnlyList<(string Address, int Subshader, int Pass)> selections,
            FullscreenPassOptions options, byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
            => PrepareFullscreenContentGroups(graph, source, catalog, selections, playerCarrier, carrierPass,
                limits, cancellationToken, allowAllPasses: true, options: options);

        private static IReadOnlyList<(IReadOnlyList<PreparedLegacyGraphicsPasses> Passes, string UnsupportedReason)> PrepareFullscreenContentGroups(
            OriginalUnadmittedShaderGraphResult graph, OriginalSharedDependencyPreviewPlan source,
            OriginalContentAssetCatalog catalog, IReadOnlyList<(string Address, int Subshader, int Pass)> selections,
            byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits, CancellationToken cancellationToken,
            bool allowAllPasses, FullscreenPassOptions options = FullscreenPassOptions.None)
        {
            if ((options & ~(FullscreenPassOptions.Stereo | FullscreenPassOptions.SavedFloats
                | FullscreenPassOptions.DefaultTextures | FullscreenPassOptions.BlitSourceTransform)) != 0)
                throw new ArgumentOutOfRangeException(nameof(options));
            if (graph == null) throw new ArgumentNullException(nameof(graph));
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (selections == null) throw new ArgumentNullException(nameof(selections));
            if (playerCarrier == null) throw new ArgumentNullException(nameof(playerCarrier));
            if (carrierPass < 0) throw new ArgumentOutOfRangeException(nameof(carrierPass));
            cancellationToken.ThrowIfCancellationRequested();
            if (!graph.HasArtifacts || graph.ConsumerArtifactSha256 != source.ConsumerSha256
                || graph.SharedArtifactSha256 != source.OriginalFullSharedSha256 || !catalog.Owns(source.Data))
                throw new ArgumentException("Fullscreen graph, source plan and asset catalog must describe the same verified content.");

            var results = new (IReadOnlyList<PreparedLegacyGraphicsPasses> Passes, string UnsupportedReason)[selections.Count];
            var materials = new Dictionary<(string, long), OriginalGraphPointerOccurrence>();
            foreach (var pointer in graph.Pointers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pointer.OwnerClassId == (int)AssetClassID.Material && pointer.TargetClassId == (int)AssetClassID.Shader
                    && pointer.FileId == 0 && pointer.SourceMemberId == pointer.TargetMemberId
                    && pointer.LiteralTargetType == "Shader" && pointer.Field.TrimStart('/') == "m_Shader")
                    materials.Add((pointer.SourceMemberId, pointer.OwnerPathId), pointer);
            }
            var shaders = graph.Shaders.ToDictionary(shader => (shader.MemberId, shader.PathId));
            var budget = OriginalContentLoadPlan.SnapshotLimits(limits);
            Dictionary<string, OriginalContentArchive.Member> members = null;
            int available = 0;
            var preparedPasses = new Dictionary<(string Member, long Shader, long Material, int Subshader, int Pass),
                (PreparedLegacyGraphicsPasses Pass, string UnsupportedReason)>();
            var passCounts = new Dictionary<(string Member, long Shader, int Subshader), int>();
            for (int index = 0; index < results.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var selection = selections[index];
                if (string.IsNullOrEmpty(selection.Address) || selection.Subshader < 0 || selection.Pass < (allowAllPasses ? -1 : 0))
                    throw new ArgumentException("Supply an exact Material address and a valid subshader and pass selection.", nameof(selections));
                if (!catalog.TryGetEntry(selection.Address, OriginalContentAssetKind.Material, out var material))
                    throw new ArgumentException("The catalog has no Material request for " + selection.Address, nameof(catalog));
                if (material.Status != OriginalContentAssetStatus.Resolved)
                {
                    results[index].UnsupportedReason = material.Reason ?? material.Status.ToString();
                    continue;
                }
                if (!materials.TryGetValue((material.MemberId, material.PathId), out var pointer))
                {
                    results[index].UnsupportedReason = "No exact local Material-to-Shader pointer.";
                    continue;
                }
                var shader = shaders[(pointer.TargetMemberId, pointer.PathId)];
                members ??= ReadFullscreenSource(source.Data.ConsumerBytes, playerCarrier, budget, cancellationToken, out available);
                var member = members[shader.MemberName];
                int firstPass = Math.Max(0, selection.Pass);
                int count = 1;
                if (selection.Pass == -1)
                {
                    var key = (shader.MemberName, shader.PathId, selection.Subshader);
                    if (!passCounts.TryGetValue(key, out count))
                    {
                        count = ReadFullscreenPassCount(member.Bytes, shader.PathId, selection.Subshader);
                        passCounts.Add(key, count);
                    }
                    if (count == 0)
                    {
                        results[index].UnsupportedReason = "The selected subshader is missing or has no authored passes.";
                        continue;
                    }
                }

                var group = new PreparedLegacyGraphicsPasses[count];
                for (int ordinal = 0; ordinal < group.Length; ordinal++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int pass = firstPass + ordinal;
                    var key = (shader.MemberName, shader.PathId, material.PathId, selection.Subshader, pass);
                    if (!preparedPasses.TryGetValue(key, out var result))
                    {
                        result = PrepareFullscreenMember(member.Bytes, shader.PathId, material.PathId, selection.Subshader,
                            pass, playerCarrier, carrierPass, budget, available, cancellationToken, options);
                        preparedPasses.Add(key, result);
                    }
                    if (result.Pass == null)
                    {
                        results[index].UnsupportedReason = selection.Pass == -1
                            ? "Pass " + pass.ToString(CultureInfo.InvariantCulture) + ": " + result.UnsupportedReason
                            : result.UnsupportedReason;
                        break;
                    }
                    group[ordinal] = result.Pass;
                }
                if (results[index].UnsupportedReason == null) results[index].Passes = System.Array.AsReadOnly(group);
            }
            return System.Array.AsReadOnly(results);
        }

        /// <summary>Prepares fullscreen selections in order while decoding the source archive once.</summary>
        /// <remarks>Each result contains a prepared pass or its unsupported reason. Invalid archive data,
        /// invalid requests and cancellation fail the batch. Keep the inputs stable until the call returns.</remarks>
        public static IReadOnlyList<(PreparedLegacyGraphicsPasses Pass, string UnsupportedReason)> PrepareFullscreenBatch(
            byte[] sourceArchive,
            IReadOnlyList<(string Member, long ShaderPathId, long MaterialPathId, int Subshader, int Pass)> selections,
            byte[] playerCarrier, int carrierPass, OriginalContentPlanLimits limits = null,
            CancellationToken cancellationToken = default)
        {
            if (selections == null) throw new ArgumentNullException(nameof(selections));
            if (carrierPass < 0) throw new ArgumentOutOfRangeException(nameof(carrierPass));
            var requests = selections.ToArray();
            foreach (var selection in requests)
                if (string.IsNullOrEmpty(selection.Member) || selection.Subshader < 0 || selection.Pass < 0)
                    throw new ArgumentException("Supply exact source members and nonnegative subshader and pass indices.", nameof(selections));

            var budget = OriginalContentLoadPlan.SnapshotLimits(limits);
            var members = ReadFullscreenSource(sourceArchive, playerCarrier, budget, cancellationToken, out int available);
            var results = new (PreparedLegacyGraphicsPasses Pass, string UnsupportedReason)[requests.Length];
            for (int index = 0; index < requests.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var selection = requests[index];
                if (!members.TryGetValue(selection.Member, out var source))
                    throw new ArgumentException("Missing serialized source member: " + selection.Member, nameof(selections));
                results[index] = PrepareFullscreenMember(source.Bytes, selection.ShaderPathId, selection.MaterialPathId,
                    selection.Subshader, selection.Pass, playerCarrier, carrierPass, budget, available, cancellationToken);
            }
            return System.Array.AsReadOnly(results);
        }

        private static Dictionary<string, OriginalContentArchive.Member> ReadFullscreenSource(byte[] sourceArchive, byte[] playerCarrier,
            OriginalContentPlanLimits budget, CancellationToken cancellationToken, out int available)
            => ReadGraphicsSource(sourceArchive, playerCarrier, budget, cancellationToken, out available)
                .Where(member => (member.Flags & 4) != 0).ToDictionary(member => member.Name, StringComparer.Ordinal);

        private static int ReadFullscreenPassCount(byte[] source, long shaderPathId, int subshader)
        {
            var manager = new AssetsManager();
            try
            {
                using var stream = new MemoryStream(source, false);
                var file = manager.LoadAssetsFile(stream, "legacy-fullscreen-source", false);
                var shader = file.file.GetAssetsOfType(AssetClassID.Shader).Single(value => value.PathId == shaderPathId);
                var tree = manager.GetBaseField(file, shader);
                var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
                return subshader < subshaders.Count ? Items(subshaders[subshader], "m_Passes").Count : 0;
            }
            finally { manager.UnloadAll(); }
        }

        private static (PreparedLegacyGraphicsPasses Pass, string UnsupportedReason) PrepareFullscreenMember(byte[] source,
            long shaderPathId, long materialPathId, int subshader, int pass, byte[] playerCarrier, int carrierPass,
            OriginalContentPlanLimits budget, int available, CancellationToken cancellationToken, FullscreenPassOptions options = FullscreenPassOptions.None)
        {
            try
            {
                return (PrepareMember(source, shaderPathId, subshader, new[] { pass }, playerCarrier, carrierPass, false,
                    budget, available, cancellationToken, materialPathId, options), null);
            }
            catch (NotSupportedException error)
            {
                return (null, error.Message);
            }
        }

        private static FullscreenProjection ReadFullscreenMaterial(AssetsManager manager, AssetsFileInstance source,
            long materialPathId, long shaderPathId, string shaderHash, FullscreenPassOptions options)
        {
            var info = source.file.GetAssetsOfType(AssetClassID.Material).SingleOrDefault(row => row.PathId == materialPathId);
            Ensure(info != null, "Fullscreen selection requires its exact local Material.");
            var material = manager.GetBaseField(source, info);
            var payload = PreviewNativeSchedulingArtifact.ReadObject(source.file, info);
            Ensure(material.WriteToByteArray(false).AsSpan().SequenceEqual(payload),
                "Fullscreen source Material payload failed its round trip.");
            var shader = Field(material, "m_Shader");
            Ensure(Number(shader, "m_FileID") == 0 && Number(shader, "m_PathID") == shaderPathId,
                "Fullscreen source Material refers to another Shader owner.");
            var legacy = material["m_ShaderKeywords"];
            var valid = material["m_ValidKeywords"];
            Ensure(!legacy.IsDummy || !valid.IsDummy, "Fullscreen source Material keyword layout is unsupported.");
            var active = legacy.IsDummy ? ReadKeywords("m_ValidKeywords")
                : legacy.AsString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var inactive = ReadKeywords("m_InvalidKeywords");
            var keys = new HashSet<string>(active, StringComparer.Ordinal);
            Ensure(keys.Count == active.Length && active.All(key => key.Length != 0)
                && (legacy.IsDummy || (valid.IsDummy || keys.SetEquals(ReadKeywords("m_ValidKeywords"))) && inactive.Length == 0)
                && inactive.All(key => key.Length != 0 && !keys.Contains(key)),
                "Fullscreen source Material keyword layouts disagree.");
            return new FullscreenProjection(materialPathId, PreviewCameraCaptureArtifact.Hash(payload), shaderHash, keys, inactive)
            {
                Options = options,
                Saved = (options & FullscreenPassOptions.SavedFloats) != 0 ? Field(material, "m_SavedProperties") : null
            };

            string[] ReadKeywords(string field) => material[field].IsDummy ? System.Array.Empty<string>()
                : Items(material, field).Select(value => value.AsString).ToArray();
        }

        private static AssetTypeValueField SelectGraphicsRecord(AssetTypeValueField stage, int programType,
            Dictionary<long, string> names, FullscreenProjection fullscreen)
        {
            var candidates = Items(stage, "m_SubPrograms");
            bool IsTier(AssetTypeValueField item) =>
                Number(item, "m_GpuProgramType") == programType && Number(item, "m_ShaderHardwareTier") == Tier3;

            HashSet<long> active = null, global = null;
            if (fullscreen != null)
                foreach (var candidate in candidates)
                {
                    if (!IsTier(candidate)) continue;
                    Collect(candidate, "m_LocalKeywordIndices", ref active);
                    Collect(candidate, "m_GlobalKeywordIndices", ref global);
                }

            if (fullscreen?.IsStereo == true)
                Ensure(global != null && global.Any(id => names[id] == StereoKeyword),
                    "Legacy graphics stage has no tier-3 D3D11 stereo variant.");

            void Collect(AssetTypeValueField candidate, string field, ref HashSet<long> wanted)
            {
                foreach (var item in Items(candidate, field))
                {
                    long id = Number(item);
                    if (!fullscreen.Selects(names[id])) continue;
                    if (wanted == null) wanted = new HashSet<long>();
                    wanted.Add(id);
                }
            }

            bool Matches(AssetTypeValueField candidate, string field, HashSet<long> wanted)
            {
                var keys = Items(candidate, field);
                return keys.Count == (wanted?.Count ?? 0) && (wanted == null || wanted.SetEquals(keys.Select(Number)));
            }

            AssetTypeValueField match = null;
            foreach (var item in candidates)
            {
                if (!IsTier(item)) continue;
                if (fullscreen == null)
                {
                    if (item.Children.Any(field => field.FieldName.EndsWith("KeywordIndices", StringComparison.Ordinal)
                        && Array(field).Children.Count != 0)) continue;
                }
                else if (!Matches(item, "m_LocalKeywordIndices", active) || !Matches(item, "m_GlobalKeywordIndices", global)) continue;
                Ensure(match == null, "Legacy graphics stage has ambiguous tier-3 D3D11 variants for its exact selector.");
                match = item;
            }
            Ensure(match != null, "Legacy graphics stage has no tier-3 D3D11 variant for its exact selector.");
            return match;
        }

        private static byte[] ProjectSplitFullscreenStage(Unity2021ShaderInspection source, ShaderSerializationSchema schema,
            AssetTypeValueField pass, string stage, IReadOnlyDictionary<long, string> names, int kind, int programType,
            UnityProgram carrier, FullscreenProjection fullscreen, AssetTypeValueField form, string version,
            out AssetTypeValueField record, out Original2021StagePlan plan)
        {
            var mask = PlayerKeywordSelection.Read(pass, stage, schema, source.KeywordNames.Length);
            var selectedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (int index in mask)
            {
                string key = source.KeywordNames[index];
                if (fullscreen.Selects(key)) selectedKeys.Add(key);
            }
            var common = Field(Field(pass, stage), "m_CommonParameters");
            var matches = source.Variants.Where(variant => ReferenceEquals(variant.CommonParameters, common)
                && variant.IsTierIndependent && source.Programs[variant.ProgramIndex].ProgramType == programType
                && selectedKeys.SetEquals(source.Programs[variant.ProgramIndex].Keywords)).ToArray();
            Ensure(matches.Length == 1, "Fullscreen split stage needs one exact authored selector and tier-independent program: " + stage);
            var selected = matches[0];
            record = selected.Record;
            var program = source.Programs[selected.ProgramIndex];
            program.RequireMetadataModel();
            ValidateGraphicsChannels(program, kind, null, fullscreen);
            var authored = source.Parameters[selected.ParameterIndex];
            Ensure(!authored.Groups.Any(group => group.Name == "UnityDrawCallInfo"),
                "Fullscreen draws do not supply object-instancing draw-call data.");
            var layout = Unity2021OriginalSourceLayout.ReadWithSource(authored, common, names, kind, fullscreen.IsStereo, program.Dxbc);
            plan = layout.Plan;
            Ensure(!plan.BaseBuffer.HasValue && !plan.StructuredBufferRegister.HasValue && !layout.UsesStaticInstanceArrays
                && layout.Buffers.All(buffer => buffer.Fields.All(field => field.StructureName == null)),
                "Fullscreen split stage needs independent mono parameters.");
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            fullscreen.ValidateFullscreenProgram(layout.Textures, kind, program, plan, properties);
            var parameters = new Unity2021Parameters();
            parameters.Groups.Add(authored.Groups[0]);
            foreach (var buffer in layout.Buffers)
            {
                var fields = buffer.Fields.Select(field => new RuntimeBufferParameter(field.BindingName, field.ByteOffset,
                    field.Columns, field.Rows == 1 ? 0 : field.Rows, field.ArrayElements, (UnityShaderNumericType)field.UnityNumericType));
                string alias = fullscreen.AliasGroup(buffer.BindingName, buffer.VariantByteSize, buffer.Register, kind, fields, properties);
                parameters.Groups.Add(new Unity2021Parameters.Group
                {
                    Name = alias,
                    Size = buffer.VariantByteSize,
                    Parameters = buffer.Fields.Select(field => new Unity2021Parameters.Parameter
                    {
                        Name = field.BindingName, Type = field.UnityNumericType, Rows = field.Rows, Columns = field.Columns,
                        Matrix = field.Rows == 1 ? 0 : 1, ArraySize = field.ArrayElements, Offset = field.ByteOffset
                    }).ToList(),
                    Structures = new List<Unity2021Parameters.Structure>()
                });
                parameters.Bindings.Add(new Unity2021Parameters.Binding { Name = alias, Kind = 1, Slot = buffer.Register });
            }
            foreach (var texture in layout.Textures)
                parameters.Bindings.Add(new Unity2021Parameters.Binding
                {
                    Name = fullscreen.IsStereo ? StereoImage : texture.BindingName, Kind = 0, Slot = texture.Register, Extra = texture.SamplerRegister,
                    TextureFlags = texture.UnityDimension << 1
                });
            carrier.Header = program.Header;
            carrier.CodeHeader = program.CodeHeader;
            carrier.Dxbc = program.Dxbc;
            carrier.Bindings = program.Bindings;
            return parameters.Encode();
        }

        private static bool IsInstanceId(DxbcFormat.SignatureElement input)
            => input.Name.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase) && input.SemanticIndex == 0
                && input.SystemValue == DxbcFormat.InstanceId && input.ComponentType == 1 && input.UsedMask == 1;

        private sealed class FullscreenProjection
        {
            internal FullscreenPassOptions Options;
            internal AssetTypeValueField Saved;
            internal IReadOnlyDictionary<string, float> Recovered;
            private SortedDictionary<string, float> recovered;

            internal void FinishInputs()
            {
                Saved = null;
                if (recovered != null)
                    Recovered = new System.Collections.ObjectModel.ReadOnlyDictionary<string, float>(recovered);
            }

            private bool RecoverFloat(RuntimeBufferParameter field, IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                if (Saved == null || field.NumericType != UnityShaderNumericType.Float32 || field.ComponentCount != 1
                    || field.MatrixRows != 0 || field.ArrayCount != 0 || properties.ContainsKey(field.Semantic)) return false;
                if (recovered != null && recovered.ContainsKey(field.Semantic)) return true;
                AssetTypeValueField stored = null;
                foreach (var bank in Saved.Children)
                {
                    if (bank.FieldName != "m_Floats" && bank.FieldName != "m_Ints"
                        && bank.FieldName != "m_Colors" && bank.FieldName != "m_TexEnvs") continue;
                    foreach (var entry in Array(bank).Children)
                    {
                        if (Text(entry, "first") != field.Semantic) continue;
                        if (stored != null || bank.FieldName != "m_Floats") return false;
                        stored = Field(entry, "second");
                    }
                }
                if (stored == null || stored.TemplateField.ValueType != AssetValueType.Float
                    || float.IsNaN(stored.AsFloat) || float.IsInfinity(stored.AsFloat)) return false;
                if (recovered == null) recovered = new SortedDictionary<string, float>(StringComparer.Ordinal);
                recovered.Add(field.Semantic, stored.AsFloat);
                return true;
            }

            private const int MissingRegister = -1, AmbiguousRegister = -2;
            internal int ObjectRegister = MissingRegister, ProjectionRegister = MissingRegister;
            internal bool FullscreenTransform, UsesOtherQuadInputs, PixelReadsMatrix;
            internal bool IsStereo;
            internal FullscreenProjection Stereo;
            internal string Reason;
            internal bool CanTryStereo => SupportsQuad && SupportsColorOnlyTarget && Textures.Count == 1
                && Textures[0].BindingName == "_MainTex" && Textures[0].UnityDimension == (int)TextureDimension.Tex2D
                && Textures[0].SamplerRegister >= 0;
            internal FullscreenProjection NewStereoProjection() =>
                new FullscreenProjection(MaterialPathId, MaterialSha256, shaderHash, Keywords, InvalidKeywords) { IsStereo = true, Saved = Saved, Options = Options };
            internal void AcceptStereo(FullscreenProjection stereo)
            {
                Ensure(stereo.FullscreenTransform, "The stereo transform does not support a shared fullscreen quad.");
                Ensure(stereo.SupportsQuad && stereo.SupportsColorOnlyTarget && stereo.Cull == Cull
                    && TexelSizeTextures.SetEquals(stereo.TexelSizeTextures) && TransformTextures.SetEquals(stereo.TransformTextures)
                    && AuthoredKeywordStates.SequenceEqual(stereo.AuthoredKeywordStates)
                    && (recovered == null ? stereo.recovered == null : stereo.recovered != null && recovered.SequenceEqual(stereo.recovered)),
                    "The stereo program requires a different draw contract.");
                stereo.FinishInputs();
                Stereo = stereo;
            }

            internal readonly long MaterialPathId;
            internal readonly string MaterialSha256, SelectorSha256;
            internal readonly HashSet<string> Keywords;
            internal readonly string[] InvalidKeywords;
            internal readonly SortedDictionary<string, bool> AuthoredKeywordStates = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            internal readonly HashSet<string> TexelSizeTextures = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> TransformTextures = new HashSet<string>(StringComparer.Ordinal);
            internal readonly SortedDictionary<string, string> ZeroWeightGuards = new SortedDictionary<string, string>(StringComparer.Ordinal);
            private readonly List<(string Name, int Register, int ByteOffset)> guardFields = new List<(string, int, int)>();
            internal SortedSet<string> ImplicitTextures;
            internal HashSet<string> ImplicitTransforms;
            private bool AllowsTextureDefaults => (Options & FullscreenPassOptions.DefaultTextures) != 0;
            private OriginalSpsSourceTexture[] unownedTextures = System.Array.Empty<OriginalSpsSourceTexture>();
            private readonly string shaderHash;
            private readonly Dictionary<string, RuntimeNativeBufferPlan> buffers = new Dictionary<string, RuntimeNativeBufferPlan>(StringComparer.Ordinal);
            internal readonly IReadOnlyDictionary<string, RuntimeNativeBufferPlan> PublishedBuffers;
            internal IReadOnlyList<OriginalSpsSourceTexture> Textures = System.Array.Empty<OriginalSpsSourceTexture>();
            internal bool SupportsQuad, SupportsColorOnlyTarget, SupportsPrivateDepth;
            internal CullMode Cull;

            internal FullscreenProjection(long material, string materialHash, string shaderHash, HashSet<string> keywords, string[] invalidKeywords)
            {
                MaterialPathId = material;
                MaterialSha256 = materialHash;
                this.shaderHash = shaderHash;
                Keywords = keywords;
                InvalidKeywords = invalidKeywords;
                SelectorSha256 = PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(string.Join("\0", keywords.OrderBy(key => key, StringComparer.Ordinal))));
                PublishedBuffers = new System.Collections.ObjectModel.ReadOnlyDictionary<string, RuntimeNativeBufferPlan>(buffers);
            }

            internal bool Selects(string key)
            {
                bool enabled = Keywords.Contains(key);
                if (key == StereoKeyword || key == "UNITY_SINGLE_PASS_STEREO" || key == "STEREO_MULTIVIEW_ON" || key == "INSTANCING_ON")
                {
                    Ensure(!enabled, "Fullscreen source Material explicitly selects a stereo or instanced program.");
                    return IsStereo && key == StereoKeyword;
                }
                AuthoredKeywordStates[key] = enabled;
                return enabled;
            }

            internal void ReadDrawLayout(byte[] vertex, AssetTypeValueField state)
            {
                var inputs = DxbcOriginalPipelineFormat.Parse(vertex, 1).Inputs.Where(input => input.UsedMask != 0).ToArray();
                SupportsQuad = inputs.Any(input => input.Name == "POSITION") && inputs.All(input =>
                    IsStereo && IsInstanceId(input)
                    || input.SemanticIndex == 0 && input.SystemValue == 0 && input.ComponentType == 3
                    && (input.Name == "POSITION" && (input.UsedMask & ~7) == 0
                        || input.Name == "TEXCOORD" && (input.UsedMask & ~3) == 0));
                bool IsFixed(AssetTypeValueField owner, string field, float value) =>
                    Text(Field(owner, field), "name") == "<noninit>" && Field(Field(owner, field), "val").AsFloat == value;
                foreach (var mode in new[] { CullMode.Off, CullMode.Front, CullMode.Back })
                    if (IsFixed(state, "culling", (float)mode)) Cull = mode;
                bool compatibleTarget = (IsFixed(state, "culling", 0) || IsFixed(state, "culling", 1) || IsFixed(state, "culling", 2))
                    && (IsFixed(state, "zTest", 0) || IsFixed(state, "zTest", 4) || IsFixed(state, "zTest", 8))
                    && IsFixed(state, "alphaToMask", 0)
                    && new[] { "stencilOp", "stencilOpFront", "stencilOpBack" }.All(name =>
                    {
                        var stencil = Field(state, name);
                        return (IsFixed(stencil, "comp", 0) || IsFixed(stencil, "comp", 8)) && IsFixed(stencil, "pass", 0)
                            && IsFixed(stencil, "fail", 0) && IsFixed(stencil, "zFail", 0);
                    });
                SupportsColorOnlyTarget = compatibleTarget && IsFixed(state, "zWrite", 0);
                SupportsPrivateDepth = compatibleTarget && IsFixed(state, "zWrite", 1);
            }

            internal void ValidateAndAlias(Unity2021Parameters parameters, OriginalSpiPipelineSourceLayout layout, int kind,
                UnityProgram program, AssetTypeValueField sourceForm, string sourceVersion)
            {
                Ensure(parameters.Bindings.Where(binding => binding.Kind == 0).All(binding => layout.Textures.Any(texture =>
                    texture.BindingName == binding.Name && texture.Register == binding.Slot && texture.SamplerRegister == binding.Extra
                    && binding.TextureFlags == (texture.UnityDimension << 1))), "Fullscreen texture bindings differ from the original pixel ABI.");
                Ensure(parameters.Bindings.Where(binding => binding.Kind == 4).All(binding => binding.Name == "" && layout.Samplers.Any(sampler =>
                    sampler.Register == binding.Slot && sampler.Descriptor == binding.Extra)), "Fullscreen inline samplers differ from their original descriptors.");
                var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(sourceForm, "m_PropInfo"), "m_Props"), sourceVersion);
                ValidateFullscreenProgram(layout.Textures, kind, program, VertexPixelPlan(layout.Plan), properties);
                if (IsStereo && kind == 0)
                    parameters.Bindings.Single(binding => binding.Kind == 0 && binding.Name == "_MainTex").Name = StereoImage;
                foreach (var source in layout.Buffers)
                {
                    string name = source.Layout.SourceBufferName;
                    string alias = AliasGroup(name, source.Layout.ByteSize, source.Register, kind,
                        source.Layout.Members.Select(member => member.Parameter), properties);
                    parameters.Groups.Single(group => group.Name == name).Name = alias;
                    parameters.Bindings.Single(binding => binding.Kind == 1 && binding.Name == name).Name = alias;
                }
            }

            internal void ValidateFullscreenProgram(IReadOnlyList<OriginalSpsSourceTexture> textures, int kind,
                UnityProgram program, Original2021StagePlan plan, IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                Ensure(kind == 0 || textures.Count == 0, "Fullscreen texture inputs must belong to the pixel program.");
                if (IsStereo && kind == 0)
                    Ensure(textures.Count == 1 && textures[0].BindingName == "_MainTex"
                        && textures[0].UnityDimension == (int)TextureDimension.Tex2DArray && textures[0].SamplerRegister >= 0
                        && !properties.ContainsKey(StereoImage), "Expected one authored array scene input.");
                foreach (var texture in textures)
                {
                    if (IsStereo) continue;
                    Ensure(texture.SamplerRegister >= -1, "Fullscreen texture sampler binding is invalid: " + texture.BindingName);
                    if (texture.UnityDimension == (int)TextureDimension.Tex2D) continue;
                    string name = texture.BindingName;
                    Ensure(texture.UnityDimension == (int)TextureDimension.Tex2DArray
                        && name != "_MainTex" && name != "_CameraDepthTexture" && name != "_CameraDepthNormalsTexture"
                        && name != "_AudioTexture" && properties.TryGetValue(name, out var property) && Number(property, "m_Type") == 4
                        && Number(Field(property, "m_DefTexture"), "m_TexDim") == texture.UnityDimension,
                        "Fullscreen texture needs a 2D view or a matching authored Texture2DArray property: " + name);
                }
                if (kind == 0)
                {
                    Textures = textures;
                    unownedTextures = textures.Where(texture => texture.UnityDimension == (int)TextureDimension.Tex2D
                        && !properties.ContainsKey(texture.BindingName)
                        && texture.BindingName != "_MainTex" && texture.BindingName != "_CameraDepthTexture"
                        && texture.BindingName != "_CameraDepthNormalsTexture" && texture.BindingName != "_AudioTexture").ToArray();
                }
                var proof = D3D11Original2021Source.Preserve(program.Dxbc, plan);
                Ensure(proof.Success && proof.Program.SequenceEqual(program.Dxbc)
                    && (kind != 0 || !proof.Report.WritesFragmentDepth),
                    "Fullscreen source has an unsupported compiled read or depth output: " + string.Join("; ", proof.Diagnostics));
            }

            internal string AliasGroup(string name, int size, int register, int kind, IEnumerable<RuntimeBufferParameter> fields,
                IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                if (name == "$Globals")
                {
                    foreach (var field in fields)
                    {
                        bool materialField = IsFullscreenMaterialField(field, properties);
                        Ensure(materialField || RecordTextureTransform(field, properties)
                            || RecordTexelSize(field, properties) || RecoverFloat(field, properties),
                            "Fullscreen native material group contains an unclassified external field: " + field.Semantic);
                        if (kind == 0 && !AllowsTextureDefaults && unownedTextures.Length != 0 && field.NumericType == UnityShaderNumericType.Float32
                            && field.ComponentCount == 1 && materialField)
                            guardFields.Add((field.Semantic, register, field.ByteOffset));
                    }
                    return name;
                }
                var members = fields.Select(field => Classify(field, name, size, properties)).ToArray();
                // The paired pass uses clip-space matrices. A fragment program must never
                // observe those in place of the real camera or object transform.
                if (kind == 0 && (Options & FullscreenPassOptions.Stereo) != 0)
                    foreach (var member in members)
                        PixelReadsMatrix |= member.Parameter.MatrixRows != 0;
                if (kind == 1 && (Options & FullscreenPassOptions.Stereo) != 0)
                {
                    foreach (var member in members)
                    {
                        string field = member.Parameter.Semantic;
                        if (name == "UnityPerDraw" && field == "unity_ObjectToWorld")
                            ObjectRegister = ObjectRegister == MissingRegister ? register : AmbiguousRegister;
                        if (IsStereo ? name == "UnityStereoGlobals" && field == "unity_StereoMatrixVP"
                            : name == "UnityPerFrame" && field == "unity_MatrixVP")
                            ProjectionRegister = ProjectionRegister == MissingRegister ? register : AmbiguousRegister;
                    }
                }
                string alias = "_ShaderConversion_Fullscreen_" + (IsStereo ? "Stereo_" : "") + shaderHash + "_" + kind.ToString(CultureInfo.InvariantCulture)
                    + "_" + register.ToString(CultureInfo.InvariantCulture);
                Ensure(!properties.ContainsKey(alias), "Fullscreen alias collides with a source property.");
                buffers.Add(alias, new RuntimeNativeBufferPlan(name, size, System.Array.AsReadOnly(members)));
                return alias;
            }

            private bool RecordTexelSize(RuntimeBufferParameter field, IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                const string suffix = "_TexelSize";
                string name = field.Semantic;
                if (field.NumericType != UnityShaderNumericType.Float32 || field.ComponentCount != 4
                    || field.MatrixRows != 0 || field.ArrayCount != 0 || name.Length <= suffix.Length
                    || !name.EndsWith(suffix, StringComparison.Ordinal) || properties.ContainsKey(name)) return false;
                TexelSizeTextures.Add(name.Substring(0, name.Length - suffix.Length));
                return true;
            }

            private bool RecordTextureTransform(RuntimeBufferParameter field, IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                const string suffix = "_ST";
                string name = field.Semantic;
                if (field.NumericType != UnityShaderNumericType.Float32 || field.ComponentCount != 4
                    || field.MatrixRows != 0 || field.ArrayCount != 0 || name.Length <= suffix.Length
                    || !name.EndsWith(suffix, StringComparison.Ordinal) || properties.ContainsKey(name)) return false;
                string texture = name.Substring(0, name.Length - suffix.Length);
                if (!properties.TryGetValue(texture, out var property))
                {
                    if (!AllowsTextureDefaults) return false;
                    // The vertex program can use a transform before we see the pixel sampler.
                    if (ImplicitTransforms == null) ImplicitTransforms = new HashSet<string>(StringComparer.Ordinal);
                    ImplicitTransforms.Add(texture);
                    return true;
                }
                if (Number(property, "m_Type") != 4 || Number(Field(property, "m_DefTexture"), "m_TexDim") != 2) return false;
                TransformTextures.Add(texture);
                return true;
            }

            internal void VerifyTextureInputs(byte[] pixel)
            {
                foreach (string name in TexelSizeTextures)
                    Ensure(name == "_MainTex" || Textures.Any(texture => texture.BindingName == name),
                        "Fullscreen texel size has no matching texture binding: " + name);
                foreach (string name in TransformTextures)
                    Ensure(Textures.Any(texture => texture.BindingName == name),
                        "Fullscreen texture transform has no matching 2D texture binding: " + name);
                foreach (var texture in unownedTextures)
                {
                    string name = texture.BindingName;
                    if (AllowsTextureDefaults)
                    {
                        // A live input still owns the sample when an animated weight stops being zero.
                        if (ImplicitTextures == null) ImplicitTextures = new SortedSet<string>(StringComparer.Ordinal);
                        ImplicitTextures.Add(name);
                        continue;
                    }
                    // Binding a neutral view must not also replace an observed size or transform.
                    if (TexelSizeTextures.Contains(name) || TransformTextures.Contains(name)) continue;
                    foreach (var field in guardFields)
                    {
                        if (!D3D11ZeroWeightTexture.CanUseZeroWeightTexture(pixel, texture.Register, field.Register, field.ByteOffset)) continue;
                        ZeroWeightGuards.Add(name, field.Name);
                        break;
                    }
                }
                if (ImplicitTransforms != null)
                    foreach (string name in ImplicitTransforms)
                        Ensure(ImplicitTextures?.Contains(name) == true,
                            "Fullscreen global transform has no matching 2D sampler: " + name);
                unownedTextures = System.Array.Empty<OriginalSpsSourceTexture>();
                guardFields.Clear();
            }

            internal void DeclarePrivateTextures(AssetTypeValueField targetForm)
            {
                if (ImplicitTextures == null && ZeroWeightGuards.Count == 0) return;
                var array = Array(Field(Field(targetForm, "m_PropInfo"), "m_Props"));
                // Material.GetTexture cannot observe animation of an undeclared texture, even after SetTexture.
                IEnumerable<string> names = ImplicitTextures ?? (IEnumerable<string>)ZeroWeightGuards.Keys;
                foreach (string name in names)
                    array.Children.Add(PreviewNamedGlobalTexturePropertyArtifact.CreateHiddenTextureProperty(array, name, 2));
            }

            private static bool IsFullscreenMaterialField(RuntimeBufferParameter field, IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                if (field.MatrixRows != 0 || field.ArrayCount != 0 || !properties.TryGetValue(field.Semantic, out var property))
                    return false;
                var type = Number(property, "m_Type");
                return field.ComponentCount == 1 && (type == 2 || type == 3)
                        && (field.NumericType == UnityShaderNumericType.Float32 || field.NumericType == UnityShaderNumericType.Int32)
                    // ShaderLab vectors supply four lanes; HLSL can declare and read only the prefix.
                    || field.ComponentCount >= 2 && field.ComponentCount <= 4 && (type == 0 || type == 1)
                        && field.NumericType == UnityShaderNumericType.Float32;
            }

            private RuntimeNativeBufferMember Classify(RuntimeBufferParameter field, string name, int size,
                IReadOnlyDictionary<string, AssetTypeValueField> properties)
            {
                bool matrix = field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                    && field.MatrixRows == 4 && field.ArrayCount == 0;
                bool supplied = !properties.ContainsKey(field.Semantic)
                    && (name == "UnityPerCamera" && size == 144 && NativeSoleCameraBufferSchema.IsCameraField(field)
                        || name == "UnityPerFrame" && size == 368
                            && (matrix && (field.Semantic == "unity_MatrixV" && field.ByteOffset == 144
                                || field.Semantic == "unity_MatrixVP" && field.ByteOffset == 272)
                                || field.Semantic == "unity_StereoEyeIndex" && field.ByteOffset == 336
                                    && field.NumericType == UnityShaderNumericType.Int32 && field.ComponentCount == 1
                                    && field.MatrixRows == 0 && field.ArrayCount == 0)
                        || name == "UnityPerCameraRare" && size == 352 && matrix
                            && (field.Semantic == "unity_CameraInvProjection" && field.ByteOffset == 160
                                || field.Semantic == "unity_CameraProjection" && field.ByteOffset == 96
                                || field.Semantic == "unity_CameraToWorld" && field.ByteOffset == 288)
                        || name == "UnityPerDraw" && (size == 176 || size == 160)
                            && matrix && field.Semantic == "unity_ObjectToWorld" && field.ByteOffset == 0);
                if (IsStereo)
                    supplied = supplied && field.Semantic == "unity_ObjectToWorld"
                        || name == "UnityPerCamera" && size == 128 && !properties.ContainsKey(field.Semantic)
                            && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4
                            && field.MatrixRows == 0 && field.ArrayCount == 0
                            && (field.Semantic == "_Time" && field.ByteOffset == 0
                                || field.Semantic == "_SinTime" && field.ByteOffset == 16
                                || field.Semantic == "_CosTime" && field.ByteOffset == 32
                                || field.Semantic == "unity_DeltaTime" && field.ByteOffset == 48
                                || field.Semantic == "_ProjectionParams" && field.ByteOffset == 64
                                || field.Semantic == "_ScreenParams" && field.ByteOffset == 80
                                || field.Semantic == "_ZBufferParams" && field.ByteOffset == 96
                                || field.Semantic == "unity_OrthoParams" && field.ByteOffset == 112)
                        || name == "UnityStereoGlobals" && size == 1088 && field.Semantic == "unity_StereoMatrixVP"
                            && !properties.ContainsKey(field.Semantic) && field.ByteOffset == 384 && field.ArrayCount == 2
                            && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4 && field.MatrixRows == 4;
                Ensure(supplied, "Fullscreen buffer has an unclassified field: " + name + "/" + field.Semantic);
                return new RuntimeNativeBufferMember(field, false, "Supply the current fullscreen draw camera or object value.");
            }
        }
    }
}
