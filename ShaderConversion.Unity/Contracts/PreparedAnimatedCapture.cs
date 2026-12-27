using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    /// <summary>Private source addresses for clip-only materials. No clip, material or shader payload is edited.</summary>
    public sealed class AnimatedCaptureCatalog
    {
        /// <summary>Source identity retained without keeping either archive in memory.</summary>
        public string InputSha256 { get; }
        internal readonly Dictionary<long, string> Tints;
        private readonly string member;
        private readonly Dictionary<long, long> meshShaders;
        private AnimatedCaptureCatalog(ConvertedObjectAddressCatalog addresses, Dictionary<long, string> tints,
            string member, Dictionary<long, long> meshShaders)
        {
            InputSha256 = addresses.InputSha256;
            Tints = tints;
            this.member = member;
            this.meshShaders = meshShaders;
        }

        /// <summary>Matches an exclusive clip material to its local shader reference. This proves ownership
        /// only. Require a service-free shader receipt from the same input before publishing the shader.</summary>
        public bool MatchesMeshShader(long materialPathId, string sourceSha256, ShaderConversionReport report)
            => report != null && meshShaders != null && sourceSha256 == InputSha256 && member == report.SerializedFile &&
               meshShaders.TryGetValue(materialPathId, out var shaderId) && shaderId == report.ShaderPathId;

        /// <summary>Attempt normal direct conversion. On a direct shader rejection inspect the same open member for
        /// clip-only materials. Optional addressing failure leaves the normal result intact and returns its reason.</summary>
        public static BundleConversionResult ConvertForDirectLoad(byte[] original, out AnimatedCaptureCatalog catalog,
            out ConvertedObjectAddressCatalog addresses, out string reason, CancellationToken cancellationToken = default)
            => ConvertClips(original, out catalog, out addresses, out reason, false, cancellationToken);

        /// <summary>Like ConvertForDirectLoad, also address unshared single-pass materials swapped by
        /// mesh renderer curves. The consumer must independently verify the converted shader before use.</summary>
        public static BundleConversionResult ConvertWithClipMaterials(byte[] original, out AnimatedCaptureCatalog catalog,
            out ConvertedObjectAddressCatalog addresses, out string reason, CancellationToken cancellationToken = default)
            => ConvertClips(original, out catalog, out addresses, out reason, true, cancellationToken);

        private static BundleConversionResult ConvertClips(byte[] original, out AnimatedCaptureCatalog catalog,
            out ConvertedObjectAddressCatalog addresses, out string reason, bool includeMeshes, CancellationToken cancellationToken)
        {
            AnimatedCaptureCatalog prepared = null;
            ConvertedObjectAddressCatalog mapped = null;
            string rejection = null;
            var result = BundleConverter.ConvertForDirectLoad(original, null, cancellationToken,
                (manager, assets, member, bundle, sourceHash) =>
                {
                    try
                    {
                        var meshes = includeMeshes ? new Dictionary<long, long>() : null;
                        var tints = Inspect(manager, assets, meshes, cancellationToken);
                        if (tints == null) return;
                        IEnumerable<long> keys = tints.Keys;
                        if (meshes != null) keys = keys.Concat(meshes.Keys);
                        var ids = keys.Select(id => new ConvertedObjectAddressIdentity(member, id, ConvertedAddressObjectClass.Material)).ToArray();
                        mapped = ConvertedShaderAddressCatalog.AddressRejectedMaterials(bundle, sourceHash, original, ids, cancellationToken);
                        prepared = new AnimatedCaptureCatalog(mapped, tints, member, meshes);
                    }
                    catch (Exception error) when (Optional(error)) { rejection = error.Message; }
                });
            catalog = prepared;
            addresses = mapped;
            reason = rejection;
            return result;
        }

        private static bool Optional(Exception error) => error is InvalidDataException || error is NotSupportedException ||
            error is ArgumentException || error is OverflowException || error is KeyNotFoundException || error is InvalidCastException;

        private static Dictionary<long, string> Inspect(AssetsManager manager, AssetsFileInstance assets,
            Dictionary<long, long> meshes, CancellationToken cancellationToken)
        {
            var file = assets.file;
            if (file.Header.Endianness) return null;
            var tints = new Dictionary<long, string>();
            var curves = new Dictionary<long, uint>();
            var excluded = meshes == null ? null : new HashSet<long>();
            foreach (var info in file.GetAssetsOfType(AssetClassID.AnimationClip))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (info.ByteSize > 16 * 1024 * 1024) return null;
                ReadCurves(manager.GetBaseField(assets, info), curves, excluded);
            }
            if (curves.Count == 0 || curves.Count > 4096) return null;
            var shaders = new Dictionary<(long, uint), string>();
            var singlePass = meshes == null ? null : new Dictionary<long, bool>();
            foreach (var info in file.GetAssetsOfType(AssetClassID.Material))
            {
                if (!curves.TryGetValue(info.PathId, out var hash)) continue;
                bool mesh = excluded != null && !excluded.Contains(info.PathId);
                if (!mesh && hash == 0) continue;
                var material = manager.GetBaseField(assets, info);
                var pointer = Field(material, "m_Shader");
                if (Integer(pointer, "m_FileID") != 0) continue;
                long shaderId = Field(pointer, "m_PathID").AsLong;
                if (mesh && !Field(material, "m_EnableInstancingVariants").AsBool)
                {
                    if (!singlePass.TryGetValue(shaderId, out bool simple))
                    {
                        var shader = file.GetAssetInfo(shaderId);
                        simple = shader != null && shader.GetTypeId(file) == (int)AssetClassID.Shader &&
                            IsSinglePass(manager.GetBaseField(assets, shader));
                        singlePass.Add(shaderId, simple);
                    }
                    if (simple)
                    {
                        meshes.Add(info.PathId, shaderId);
                        continue;
                    }
                }
                if (hash == 0 || Integer(material, "m_CustomRenderQueue") < 2501 ||
                    !Text(material, "m_ShaderKeywords").Split(' ').Contains("_ALPHAPREMULTIPLY_ON")) continue;
                if (!shaders.TryGetValue((shaderId, hash), out var tint))
                {
                    var shader = file.GetAssetInfo(shaderId);
                    if (shader == null || shader.GetTypeId(file) != (int)AssetClassID.Shader) continue;
                    tint = ReadTint(manager.GetBaseField(assets, shader), hash);
                    shaders.Add((shaderId, hash), tint);
                }
                if (tint != null) tints.Add(info.PathId, tint);
            }
            if (tints.Count == 0 && (meshes == null || meshes.Count == 0)) return null;

            // A material shared with a renderer, prefab callback or other object cannot
            // be owned solely by clip playback. Reject even an accidental byte match.
            foreach (var info in file.AssetInfos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var type = (AssetClassID)info.GetTypeId(file);
                if (type == AssetClassID.AnimationClip || type == AssetClassID.AssetBundle ||
                    type == AssetClassID.Texture2D || type == AssetClassID.Mesh || type == AssetClassID.Shader) continue;
                if (info.ByteSize > 16 * 1024 * 1024) return null;
                var reader = file.Reader;
                long start = info.GetAbsoluteByteOffset(file);
                long end = checked(start + info.ByteSize);
                reader.Position = start;
                while (reader.Position <= end - 12)
                {
                    if (reader.ReadInt32() != 0) continue;
                    long id = reader.ReadInt64();
                    tints.Remove(id);
                    meshes?.Remove(id);
                    reader.Position -= 8;
                }
                if (tints.Count == 0 && (meshes == null || meshes.Count == 0)) return null;
            }
            return tints;
        }

        private static void ReadCurves(AssetTypeValueField clip, Dictionary<long, uint> curves, HashSet<long> excluded)
        {
            var binding = Field(clip, "m_ClipBindingConstant");
            var mappings = Items(Field(binding, "pptrCurveMapping"));
            if (mappings.Count == 0) return;
            var channels = Items(Field(binding, "genericBindings"));
            var slots = channels.Where(b => Convert.ToInt32(Field(b, "isPPtrCurve").AsObject) != 0).ToArray();
            // A mixed pointer table cannot assign all mappings to mesh material slots.
            bool meshOnly = slots.Length != 0;
            if (excluded != null)
                foreach (var slot in slots)
                    if (Integer(slot, "typeID") != (int)AssetClassID.MeshRenderer || Integer(slot, "customType") != 21)
                        meshOnly = false;
            uint hash = 0;
            if (slots.Length == 1 && Integer(slots[0], "typeID") == (int)AssetClassID.MeshRenderer &&
                Integer(slots[0], "customType") == 21 && Field(slots[0], "attribute").AsUInt == 0)
            {
                // Unity renderer property bindings store the component in the high nibble.
                int mask = 0;
                foreach (var b in channels)
                {
                    if (Integer(b, "typeID") != (int)AssetClassID.MeshRenderer || Integer(b, "customType") != 22 ||
                        Field(b, "path").AsUInt != Field(slots[0], "path").AsUInt) continue;
                    uint key = Field(b, "attribute").AsUInt;
                    uint property = key & 0x0fffffff;
                    int lane = (int)(key >> 28) - 4;
                    if (lane < 0 || lane > 3 || (mask != 0 && property != hash)) { mask = 0; break; }
                    hash = property;
                    mask |= 1 << lane;
                }
                if (mask != 15) hash = 0;
            }
            foreach (var pointer in mappings)
            {
                if (Integer(pointer, "m_FileID") != 0) continue;
                long id = Field(pointer, "m_PathID").AsLong;
                if (!meshOnly) excluded?.Add(id);
                if (id != 0) curves[id] = curves.TryGetValue(id, out uint previous) && previous != hash ? 0 : hash;
            }
        }

        private static bool IsSinglePass(AssetTypeValueField shader)
        {
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            if (subs.Count != 1) return false;
            var passes = Items(Field(subs[0], "m_Passes"));
            return passes.Count == 1 && Integer(passes[0], "m_Type") == 0;
        }

        private static string ReadTint(AssetTypeValueField shader, uint hash)
        {
            var form = Field(shader, "m_ParsedForm");
            var subs = Items(Field(form, "m_SubShaders"));
            if (subs.Count != 1) return null;
            var passes = Items(Field(subs[0], "m_Passes"));
            if (passes.Count != 2 || Integer(passes[0], "m_Type") != 2 || Integer(passes[1], "m_Type") != 0) return null;
            string capture = Text(passes[0], "m_TextureName");
            if (string.IsNullOrEmpty(capture)) return null;
            string tint = null;
            foreach (var p in Items(Field(Field(form, "m_PropInfo"), "m_Props")))
            {
                string name = Text(p, "m_Name");
                if ((AnimatorTransformProofBuilder.AnimationPathHash(name) & 0x0fffffff) != hash) continue;
                if (tint != null || Integer(p, "m_Type") != 0 || !name.StartsWith("_", StringComparison.Ordinal)) return null;
                tint = name;
            }
            if (tint == null) return null;
            var names = FallbackShaderBindingInventory.NameIndices(passes[1]);
            bool matched = false;
            foreach (var record in Items(Field(Field(passes[1], "progFragment"), "m_SubPrograms")))
            {
                if (!Items(Field(record, "m_KeywordIndices")).Any(k => names[k.AsInt] == "_ALPHAPREMULTIPLY_ON")) continue;
                var textures = Items(Field(record, "m_TextureParams"));
                if (!textures.Any(t => names[Integer(t, "m_NameIndex")] == capture) ||
                    !textures.Any(t => names[Integer(t, "m_NameIndex")] == "_MainTex") ||
                    !Items(Field(record, "m_ConstantBuffers")).Any(c => Items(Field(c, "m_VectorParams"))
                        .Any(v => names[Integer(v, "m_NameIndex")] == tint && Integer(v, "m_Dim") == 4))) return null;
                matched = true;
            }
            return matched ? tint : null;
        }
    }

    /// <summary>A degraded, stock URP straight-alpha draw for exact animated materials. Caller owns the private mount.</summary>
    public sealed class AnimatedCaptureFallback
    {
        private readonly byte[] bytes;
        internal AnimatedCaptureFallback(byte[] bytes, string address, string tint, List<PreparedUrpMaterialFallbackMaterial> materials)
        { this.bytes = bytes; ShaderAddress = address; Tint = tint; Materials = materials.AsReadOnly(); }
        /// <summary>Shader address inside CopyBytes. This derivative has no scene-color or reflection dependencies.</summary>
        public string ShaderAddress { get; }
        /// <summary>Animated color binding preserved on the stock program.</summary>
        public string Tint { get; }
        /// <summary>Eligible material identities from the matching original.</summary>
        public IReadOnlyList<PreparedUrpMaterialFallbackMaterial> Materials { get; }
        /// <summary>Returns private companion bytes. Restore every borrowed shader before unloading.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();
    }

    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        /// <summary>Opt into an approximation for animated background compositing. Retains the base image,
        /// tint curve, depth and culling. Replaces authored lighting and scene distortion with alpha blending.</summary>
        public IReadOnlyList<AnimatedCaptureFallback> PrepareAnimatedCaptures(AnimatedCaptureCatalog catalog,
            byte[] stockPack, CancellationToken cancellationToken = default)
        {
            if (catalog == null || stockPack == null) throw new ArgumentNullException(catalog == null ? nameof(catalog) : nameof(stockPack));
            Require(OriginalConversion?.SourceSha256 == catalog.InputSha256 &&
                StockPackSha256 == Hash(stockPack) && IsSupportedStockPackSha256(StockPackSha256),
                "Animated capture inputs must match the prepared original and stock pack.");
            var eligible = new HashSet<(string, long)>();
            foreach (var input in Source.InputResolutions)
                if (input.Role == PreparedInputRole.RetainedStockCamera && input.HoldReason == null &&
                    input.MaterialPathId is long id && (input.Adaptations & PreparedInputAdaptation.UrpOpaqueSceneColor) != 0)
                    eligible.Add((input.MaterialSerializedFile, id));
            var groups = new Dictionary<(string Tint, UrpMaterialFallbackState State), List<PreparedUrpMaterialFallbackMaterial>>();
            foreach (var material in Materials)
            {
                if (!catalog.Tints.TryGetValue(material.MaterialPathId, out string tint) ||
                    !eligible.Contains((material.SerializedFile, material.MaterialPathId)) ||
                    material.Texture != UrpMaterialFallbackTexture.SourceTexture2D || !material.SourceTextureDeclared ||
                    material.SerializedCustomRenderQueue < 2501 || material.EnableInstancing) continue;
                var state = material.State;
                if (state.Surface != UrpMaterialFallbackSurface.Opaque || state.AlphaTest || state.ParticleColor ||
                    (state.ColorMask & 14) != 14) continue;
                // The source composites against the grab image and overwrites the destination.
                // Let the hardware composite the unlit texture instead. Preserve target bloom alpha.
                var mapped = new UrpMaterialFallbackState(UrpMaterialFallbackSurface.StraightAlpha, 0, state.Cull, 14,
                    state.DepthWrite, 1, state.DepthTest, stencilTest: state.StencilTest);
                if (!groups.TryGetValue((tint, mapped), out var owners))
                    groups.Add((tint, mapped), owners = new List<PreparedUrpMaterialFallbackMaterial>());
                owners.Add(material);
            }
            var result = new List<AnimatedCaptureFallback>();
            foreach (var group in groups.OrderBy(pair => pair.Key.Tint, StringComparer.Ordinal).ThenBy(pair => pair.Key.State.Key, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                BuildCompanion(stockPack, null, new[] { group.Key.State }, cancellationToken, out var bytes, out _,
                    out var addresses, out _, group.Key.Tint);
                result.Add(new AnimatedCaptureFallback(bytes, addresses.Single().AssetAddress, group.Key.Tint, group.Value));
            }
            return result.AsReadOnly();
        }
    }
}
