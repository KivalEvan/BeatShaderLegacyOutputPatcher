using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Experimental.BundleIdentity;
using ShaderConversion.Experimental.OriginalDependencies;
using ShaderConversion.Unity.Experimental.OriginalDependencies;

namespace ShaderConversion.Unity
{
    /// <summary>The private bundle-owned input retains the complete authored encoded mip chain inline.</summary>
    public enum PreparedParticleShapeTextureStorage
    {
        /// <summary>Original encoded BC1 mip bytes retained inline in a private readable Texture2D.</summary>
        InlineEncodedBc1
    }

    /// <summary>An uninterpreted original object copied byte-for-byte by this resource projection.</summary>
    public sealed class PreparedParticleShapeTextureOpaqueObject
    {
        internal PreparedParticleShapeTextureOpaqueObject(string member, long owner, int ownerClass, string hash, string reason)
        { SerializedFile = member; OwnerPathId = owner; OwnerClassId = ownerClass; PayloadSha256 = hash; Reason = reason; }
        /// <summary>Bundle member containing this uninterpreted serialized object.</summary>
        public string SerializedFile { get; }
        /// <summary>Signed PathID of the object in that serialized member.</summary>
        public long OwnerPathId { get; }
        /// <summary>Serialized Unity class ID of the uninterpreted object.</summary>
        public int OwnerClassId { get; }
        /// <summary>SHA-256 of the object payload preserved byte for byte.</summary>
        public string PayloadSha256 { get; }
        /// <summary>Reason the object was left uninterpreted during texture-user coverage.</summary>
        public string Reason { get; }
    }
    /// <summary>A valid input outside this bounded repair profile; its original route and bytes remain unchanged.</summary>
    public sealed class PreparedParticleShapeTextureFinding
    {
        internal PreparedParticleShapeTextureFinding(string member, long owner, int fileId, long texture, string reason)
        { SerializedFile = member; ParticleSystemPathId = owner; TextureFileId = fileId; TexturePathId = texture; Reason = reason; }
        /// <summary>Bundle member that owns the affected ParticleSystem.</summary>
        public string SerializedFile { get; }
        /// <summary>Signed PathID of the ParticleSystem with the unfulfilled Shape texture input.</summary>
        public long ParticleSystemPathId { get; }
        /// <summary>File ordinal of the original texture pointer. Zero denotes a local target.</summary>
        public int TextureFileId { get; }
        /// <summary>Signed PathID of the original texture target in the member selected by its file ordinal.</summary>
        public long TexturePathId { get; }
        /// <summary>Reason this Shape texture input did not qualify for the private readable projection.</summary>
        public string Reason { get; }
        /// <summary>Always false for a reported unfulfilled input.</summary>
        public bool NativeInputFulfilled => false;
    }
    /// <summary>One authored mip span, retained as encoded BC1 bytes without decoding or regeneration.</summary>
    public sealed class PreparedParticleShapeMip
    {
        internal PreparedParticleShapeMip(int level, int width, int height, int offset, int bytes, string hash)
        { Level = level; Width = width; Height = height; Offset = offset; Bytes = bytes; Sha256 = hash; }
        /// <summary>Zero-based mip index in the authored encoded chain.</summary>
        public int Level { get; }
        /// <summary>Width of this mip in pixels.</summary>
        public int Width { get; }
        /// <summary>Height of this mip in pixels.</summary>
        public int Height { get; }
        /// <summary>Byte offset relative to the start of the encoded texture span.</summary>
        public int Offset { get; }
        /// <summary>Length of this encoded BC1 mip in bytes.</summary>
        public int Bytes { get; }
        /// <summary>SHA-256 of the encoded bytes for this mip.</summary>
        public string Sha256 { get; }
    }

    /// <summary>An exact original texture user; only declared enabled native Shape.texture pointers are projected.</summary>
    public sealed class PreparedParticleShapeTextureUse
    {
        internal PreparedParticleShapeTextureUse(string member, long owner, int ownerClass, string field, int offset,
            int fileId, long pathId, long resultPathId, bool projected, string before, string after, int? resultOffset = null)
        { SerializedFile = member; OwnerPathId = owner; OwnerClassId = ownerClass; Field = field; ByteOffset = offset;
            OriginalFileId = fileId; OriginalPathId = pathId; ResultPathId = resultPathId; Projected = projected;
            BeforePayloadSha256 = before; AfterPayloadSha256 = after; ResultByteOffset = resultOffset ?? offset; }
        /// <summary>Serialized bundle member that owns this texture pointer.</summary>
        public string SerializedFile { get; }
        /// <summary>Signed PathID of the object that contains the pointer.</summary>
        public long OwnerPathId { get; }
        /// <summary>Serialized Unity class ID of the pointer owner.</summary>
        public int OwnerClassId { get; }
        /// <summary>Typed serialized field path of the texture pointer.</summary>
        public string Field { get; }
        /// <summary>Byte offset of the original pointer within its owner payload.</summary>
        public int ByteOffset { get; }
        /// <summary>Original serialized pointer file ordinal. Zero denotes a local target.</summary>
        public int OriginalFileId { get; }
        /// <summary>Original target texture's signed PathID.</summary>
        public long OriginalPathId { get; }
        /// <summary>Result pointer's file ordinal, preserved from the original pointer.</summary>
        public int ResultFileId => OriginalFileId;
        /// <summary>Result pointer's signed target PathID. Projected Shape uses point to the private texture.</summary>
        public long ResultPathId { get; }
        /// <summary>Byte offset of the result pointer within the emitted owner payload.</summary>
        public int ResultByteOffset { get; }
        /// <summary>Whether the pointer was rewritten to the private readable texture.</summary>
        public bool Projected { get; }
        /// <summary>SHA-256 of the pointer owner's original serialized payload.</summary>
        public string BeforePayloadSha256 { get; }
        /// <summary>SHA-256 of the pointer owner's serialized payload after projection.</summary>
        public string AfterPayloadSha256 { get; }
        internal PreparedParticleShapeTextureUse WithResult(string hash, int at)
            => new PreparedParticleShapeTextureUse(SerializedFile, OwnerPathId, OwnerClassId, Field, ByteOffset,
                OriginalFileId, OriginalPathId, ResultPathId, Projected, BeforePayloadSha256, hash, at);
    }

    /// <summary>Exact source/private class28 identities, encoded storage and interpreted user receipts for one bundle-owned input.</summary>
    public sealed class PreparedParticleShapeTextureInput
    {
        internal PreparedParticleShapeTextureInput(string member, long source, long added, string originalHash, string privateHash,
            int readableOffset, int width, int height, int colorSpace, IReadOnlyDictionary<string, string> sampler,
            string streamPath, ulong streamOffset, string resourceMember, int bytes, string dataHash,
            IReadOnlyList<PreparedParticleShapeMip> mips, IReadOnlyList<PreparedParticleShapeTextureUse> users,
            ConvertedObjectAddress originalAddress = null, ConvertedObjectAddress privateAddress = null)
        { SerializedFile = member; OriginalTexturePathId = source; PrivateTexturePathId = added;
            OriginalPayloadSha256 = originalHash; PrivatePayloadSha256 = privateHash; ReadableByteOffset = readableOffset;
            Width = width; Height = height; ColorSpaceWord = colorSpace; SamplerWords = sampler;
            StreamPath = streamPath; StreamOffset = streamOffset; ResourceMember = resourceMember;
            EncodedBytes = bytes; EncodedSha256 = dataHash; Mips = mips; Users = users;
            OriginalAddress = originalAddress; PrivateAddress = privateAddress; }
        /// <summary>Serialized bundle member that owns both the source and private textures.</summary>
        public string SerializedFile { get; }
        /// <summary>Signed PathID of the original Texture2D.</summary>
        public long OriginalTexturePathId { get; }
        /// <summary>Signed PathID assigned to the private Texture2D in the same member.</summary>
        public long PrivateTexturePathId { get; }
        /// <summary>SHA-256 of the original Texture2D serialized payload.</summary>
        public string OriginalPayloadSha256 { get; }
        /// <summary>SHA-256 of the private Texture2D serialized payload.</summary>
        public string PrivatePayloadSha256 { get; }
        /// <summary>Byte offset of the serialized readability flag within the Texture2D payload.</summary>
        public int ReadableByteOffset { get; }
        /// <summary>Base texture width in pixels.</summary>
        public int Width { get; }
        /// <summary>Base texture height in pixels.</summary>
        public int Height { get; }
        /// <summary>Authored serialized color space value preserved on the private texture.</summary>
        public int ColorSpaceWord { get; }
        /// <summary>Serialized sampler-setting fields and values retained for comparison.</summary>
        public IReadOnlyDictionary<string, string> SamplerWords { get; }
        /// <summary>Authenticated original resource location; the private texture stores these bytes inline.</summary>
        public string StreamPath { get; }
        /// <summary>Offset in bytes of the source image span in its resource member.</summary>
        public ulong StreamOffset { get; }
        /// <summary>Resolved bundle member that contains the original encoded texture span.</summary>
        public string ResourceMember { get; }
        /// <summary>Storage form used for the private readable texture.</summary>
        public PreparedParticleShapeTextureStorage PrivateStorage => PreparedParticleShapeTextureStorage.InlineEncodedBc1;
        /// <summary>Always empty because the private texture stores image bytes inline.</summary>
        public string PrivateStreamPath => "";
        /// <summary>Always zero because the private texture has no stream offset.</summary>
        public ulong PrivateStreamOffset => 0;
        /// <summary>Always zero because the private texture has no streamed payload.</summary>
        public uint PrivateStreamBytes => 0;
        /// <summary>Byte length of the private inline encoded mip chain.</summary>
        public int PrivateInlineBytes => EncodedBytes;
        /// <summary>Byte length of the original encoded mip chain copied into the private Texture2D.</summary>
        public int EncodedBytes { get; }
        /// <summary>SHA-256 of the complete authored encoded mip chain.</summary>
        public string EncodedSha256 { get; }
        /// <summary>Encoded mip spans in authored order.</summary>
        public IReadOnlyList<PreparedParticleShapeMip> Mips { get; }
        /// <summary>Observed typed texture pointer uses, including the eligible projected Shape references.</summary>
        public IReadOnlyList<PreparedParticleShapeTextureUse> Users { get; }
        /// <summary>AssetBundle preload address of the original Texture2D, or null outside an addressed standalone projection.</summary>
        public ConvertedObjectAddress OriginalAddress { get; }
        /// <summary>AssetBundle preload address of the private Texture2D, or null outside an addressed standalone projection.</summary>
        public ConvertedObjectAddress PrivateAddress { get; }
        /// <summary>Additional encoded CPU backing requested; engine allocation overhead is not included.</summary>
        public long RequestedCpuPayloadBytes => EncodedBytes;
        /// <summary>Additional encoded GPU payload if resident without driver fallback; not a measured allocation.</summary>
        public long RequestedGpuPayloadBytes => EncodedBytes;
        /// <summary>Preparation does not qualify the target native particle sampler's readable-BC1 support.</summary>
        public bool NativeParticleSamplingQualified => false;
        internal PreparedParticleShapeTextureInput WithUsers(IReadOnlyList<PreparedParticleShapeTextureUse> users)
            => new PreparedParticleShapeTextureInput(SerializedFile, OriginalTexturePathId, PrivateTexturePathId,
                OriginalPayloadSha256, PrivatePayloadSha256, ReadableByteOffset, Width, Height, ColorSpaceWord,
                SamplerWords, StreamPath, StreamOffset, ResourceMember, EncodedBytes, EncodedSha256, Mips, users,
                OriginalAddress, PrivateAddress);
        internal PreparedParticleShapeTextureInput WithAddresses(IReadOnlyList<ConvertedObjectAddress> addresses)
            => new PreparedParticleShapeTextureInput(SerializedFile, OriginalTexturePathId, PrivateTexturePathId,
                OriginalPayloadSha256, PrivatePayloadSha256, ReadableByteOffset, Width, Height, ColorSpaceWord,
                SamplerWords, StreamPath, StreamOffset, ResourceMember, EncodedBytes, EncodedSha256, Mips, Users,
                addresses.Single(entry => entry.Identity.SerializedFile == SerializedFile && entry.Identity.PathId == OriginalTexturePathId),
                addresses.Single(entry => entry.Identity.SerializedFile == SerializedFile && entry.Identity.PathId == PrivateTexturePathId));
    }

    /// <summary>Declared particle resource-input projection before native loading; original texture and non-shape users are retained.</summary>
    public sealed class PreparedParticleShapeTextureInputs
    {
        private const int Texture2DClass = 28, ParticleSystemClass = 198, Bc1Format = OriginalInlineShapeTextureProjection.Bc1Format;
        private const string ShapeTextureField = "/ShapeModule/m_Texture";
        private const string PrivateIdPolicy = "particle-shape-readable-inline-bc1-v2";
        private static readonly HashSet<string> TextureFields = new HashSet<string>(new[] { "/m_IsReadable", "/m_Width", "/m_Height",
            "/m_MipCount", "/m_TextureFormat", "/m_ImageCount", "/m_TextureDimension", "/m_StreamingMipmaps", "/m_CompleteImageSize",
            "/m_ColorSpace", "/m_StreamData/offset", "/m_StreamData/size", "/m_StreamData/path", "/image data" }, StringComparer.Ordinal);
        private readonly OriginalContentPlanLimits limits;
        private PreparedParticleShapeTextureInputs(BundleConversionResult conversion, string inputHash,
            IReadOnlyList<PreparedParticleShapeTextureInput> textures, IReadOnlyList<PreparedParticleShapeTextureFinding> findings,
            long budget, OriginalContentPlanLimits limits, IReadOnlyList<PreparedParticleShapeTextureOpaqueObject> opaque = null,
            bool userCoveragePerformed = false)
        { Conversion = conversion; InputOutputSha256 = inputHash; Textures = textures; UnfulfilledInputs = findings;
            MaximumAdditionalPayloadBytes = budget; this.limits = limits;
            OpaqueOriginalObjects = opaque ?? Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureOpaqueObject>());
            UserCoveragePerformed = userCoveragePerformed; }
        /// <summary>Conversion receipt for the prepared archive, including any texture projection.</summary>
        public BundleConversionResult Conversion { get; }
        /// <summary>Identifier for the inline BC1 texture projection and private identity policy.</summary>
        public string ProjectionPolicy => PrivateIdPolicy;
        /// <summary>Input artifact SHA-256. Null when standalone preparation has no packed intermediate.</summary>
        public string InputOutputSha256 { get; }
        /// <summary>Exact source and private Texture2D receipts for projected Shape inputs.</summary>
        public IReadOnlyList<PreparedParticleShapeTextureInput> Textures { get; }
        /// <summary>Observed Shape texture inputs outside the bounded repair profile.</summary>
        public IReadOnlyList<PreparedParticleShapeTextureFinding> UnfulfilledInputs { get; }
        /// <summary>Original objects preserved without interpreted texture-pointer coverage.</summary>
        public IReadOnlyList<PreparedParticleShapeTextureOpaqueObject> OpaqueOriginalObjects { get; }
        /// <summary>Whether preparation performed the texture pointer user scan.</summary>
        public bool UserCoveragePerformed { get; }
        /// <summary>Whether coverage ran and found no uninterpreted original object owners.</summary>
        public bool AllUsersInterpreted => UserCoveragePerformed && OpaqueOriginalObjects.Count == 0;
        /// <summary>Upper bound used during preparation for added serialized payload bytes.</summary>
        public long MaximumAdditionalPayloadBytes { get; }
        /// <summary>Sum of projected encoded texture payload lengths requested for CPU-readable storage.</summary>
        public long RequestedCpuPayloadBytes => Textures.Sum(texture => texture.RequestedCpuPayloadBytes);
        /// <summary>Sum of projected encoded texture payload lengths. Actual GPU memory use depends on native allocation.</summary>
        public long RequestedGpuPayloadBytes => Textures.Sum(texture => texture.RequestedGpuPayloadBytes);

        /// <summary>Copies unreadable local enabled-Shape BC1 inputs inline, retaining original textures/resources and declaring exact PS pointer and private storage deltas.</summary>
        /// <remarks>Pure bounded preparation only. Nonlocal texture references retain their existing route and receive no readability proof.
        /// This neither allocates native textures nor proves CPU sampling, pixels or physical memory cost.</remarks>
        public static PreparedParticleShapeTextureInputs Prepare(BundleConversionResult conversion, long maximumAdditionalPayloadBytes,
            CancellationToken token = default)
            => PrepareCore(conversion, maximumAdditionalPayloadBytes, new OriginalContentPlanLimits(), token);

        /// <summary>Uses explicit archive and expanded-byte budgets for this optional input projection.</summary>
        /// <remarks>The archive cap applies to the complete optional output, including its address catalog; it does not reject
        /// the original conversion. Insufficient projection capacity leaves that conversion unchanged and reports the unfulfilled inputs.</remarks>
        public static PreparedParticleShapeTextureInputs Prepare(BundleConversionResult conversion, long maximumAdditionalPayloadBytes,
            int maximumArchiveBytes, int maximumExpandedBytes, CancellationToken token = default)
            => PrepareCore(conversion, maximumAdditionalPayloadBytes, OriginalContentLoadPlan.SnapshotLimits(new OriginalContentPlanLimits
                { MaximumArchiveBytes = maximumArchiveBytes, MaximumExpandedBytes = maximumExpandedBytes }), token);

        internal static PreparedParticleShapeTextureInputs PrepareExpanded(BundleConversionResult conversion,
            PreparationArchive expanded, long maximumAdditionalPayloadBytes, CancellationToken token)
            => PrepareCore(conversion, maximumAdditionalPayloadBytes, new OriginalContentPlanLimits(), token, expanded);

        // Standalone partial preparation follows this with the verified local hold catalog.
        internal static PreparedParticleShapeTextureInputs PrepareStandalonePartial(BundleConversionResult conversion,
            long maximumAdditionalPayloadBytes, CancellationToken token)
            => PrepareCore(conversion, maximumAdditionalPayloadBytes, new OriginalContentPlanLimits(), token, allowPartial: true);

        private static PreparedParticleShapeTextureInputs PrepareCore(BundleConversionResult conversion, long maximumAdditionalPayloadBytes,
            OriginalContentPlanLimits limits, CancellationToken token, PreparationArchive expanded = null, bool allowPartial = false)
        {
            if (conversion == null || !(conversion.Success || allowPartial && conversion.IsPartial))
                throw new ArgumentException("Particle inputs require a complete conversion.", nameof(conversion));
            if (maximumAdditionalPayloadBytes <= 0 || maximumAdditionalPayloadBytes > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(maximumAdditionalPayloadBytes));
            var snapshot = expanded == null ? (byte[])conversion.BundleBytes.Clone() : null;
            if (snapshot != null) Require(Hash(snapshot) == conversion.OutputSha256, "Converted bytes changed before particle input preparation.");
            Archive inspected;
            try { inspected = new Archive(snapshot, limits, token, expanded); }
            catch (NotSupportedException unsupported)
            {
                var unfulfilled = Array.AsReadOnly(new[] { new PreparedParticleShapeTextureFinding("", 0, 0, 0,
                    "Particle resource inspection is unfulfilled; the original archive remains unchanged. " + unsupported.Message) });
                return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                    Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), unfulfilled, maximumAdditionalPayloadBytes, limits);
            }
            using (var archive = inspected)
            {
                var selected = new List<Pointer>(); var eligible = new List<Pointer>();
                var findings = new List<PreparedParticleShapeTextureFinding>();
                foreach (var file in archive.Files)
                    foreach (var info in file.Instance.file.AssetInfos.Where(info => info.GetTypeId(file.Instance.file) == ParticleSystemClass))
                    {
                        token.ThrowIfCancellationRequested();
                        bool enabled = false, observedEnabled = false, unsupportedEnabled = false; var pointers = new List<Pointer>();
                        try { archive.Scan(file, info, (id, target, at, field, type) =>
                        {
                            if (field == ShapeTextureField) pointers.Add(new Pointer(file, info, id, target, at, field));
                        }, (field, type, at, end) =>
                        {
                            if (field != "/ShapeModule/enabled") return;
                            Require(!observedEnabled, "Particle Shape enabled state is duplicated in its authentic schema.");
                            observedEnabled = true; unsupportedEnabled = type.ValueType != AssetValueType.Bool;
                            if (!unsupportedEnabled) enabled = ReadBool(file, info, at);
                        }); }
                        catch (NotSupportedException unsupported)
                        { findings.Add(new PreparedParticleShapeTextureFinding(file.Member.Name, info.PathId, 0, 0,
                            "Shape readability input is unfulfilled: authentic particle schema is outside the bounded reader. " + unsupported.Message)); continue; }
                        if (!observedEnabled || unsupportedEnabled)
                        { findings.Add(new PreparedParticleShapeTextureFinding(file.Member.Name, info.PathId, 0, 0,
                            "Shape readability input is unfulfilled: the authentic enabled-field schema is outside the bounded profile.")); continue; }
                        if (!enabled) continue;
                        if (pointers.Count == 0) continue;
                        Require(pointers.Count == 1, "Enabled Shape texture pointer is ambiguous.");
                        var pointer = pointers[0];
                        if (pointer.Target == 0) continue;
                        if (pointer.FileId != 0)
                        { findings.Add(Finding(pointer, "Shape readability input is unfulfilled: nonlocal texture relation remains on its original route.")); continue; }
                        var texture = file.Instance.file.AssetInfos.SingleOrDefault(item => item.PathId == pointer.Target);
                        Require(texture != null && texture.GetTypeId(file.Instance.file) == Texture2DClass,
                            "Enabled Shape texture pointer does not identify one authentic local Texture2D.");
                        Dictionary<string, FieldBytes> fields;
                        try { fields = archive.Fields(file, texture); }
                        catch (NotSupportedException unsupported)
                        { findings.Add(Finding(pointer, "Shape readability input is unfulfilled: authentic texture schema is outside the bounded reader. " + unsupported.Message)); continue; }
                        if (!fields.ContainsKey("/m_IsReadable") || fields["/m_IsReadable"].Type != AssetValueType.Bool)
                        { findings.Add(Finding(pointer, "Shape readability input is unfulfilled: the original Texture2D readability schema is unsupported.")); continue; }
                        if (Bool(fields, "/m_IsReadable")) continue;
                        selected.Add(pointer);
                    }
                if (selected.Count == 0)
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                if (selected.Count > limits.MaximumObjectsPerMember)
                {
                    findings.Add(new PreparedParticleShapeTextureFinding("", 0, 0, 0,
                        "Particle resource input remains unfulfilled: selected-user receipts exceed the bounded object budget."));
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                }
                var inputs = new List<PreparedParticleShapeTextureInput>();
                var additions = new Dictionary<File, List<OriginalSharedSerializedProjection.NativeObjectAddition>>();
                var replacements = new Dictionary<File, Dictionary<long, byte[]>>();
                var targets = selected.GroupBy(pointer => (pointer.File, pointer.Target))
                    .OrderBy(group => group.Key.File.Member.Name, StringComparer.Ordinal).ThenBy(group => group.Key.Target).ToArray();
                long additional = 0;
                foreach (var target in targets)
                {
                    token.ThrowIfCancellationRequested(); var file = target.Key.File;
                    var info = file.Instance.file.AssetInfos.Single(item => item.PathId == target.Key.Target);
                    try { archive.ValidateCatalogRoute(file); }
                    catch (NotSupportedException unsupported)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: " + unsupported.Message)); continue; }
                    byte[] original = BundleConverter.ReadObject(file.Instance.file, info);
                    var fields = archive.Fields(file, info);
                    string[] required = { "/m_Width", "/m_Height", "/m_MipCount", "/m_TextureFormat", "/m_ImageCount", "/m_TextureDimension",
                        "/m_StreamingMipmaps", "/m_CompleteImageSize", "/m_ColorSpace", "/m_StreamData/offset", "/m_StreamData/size", "/m_StreamData/path", "/image data" };
                    if (required.Any(field => !fields.ContainsKey(field)))
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: complete texture/mip/resource metadata is not available in the supported schema.")); continue; }
                    if (required.Where(field => field != "/m_StreamingMipmaps" && field != "/m_StreamData/path" && field != "/image data")
                        .Any(field => fields[field].Type != AssetValueType.Int32 && fields[field].Type != AssetValueType.UInt32
                            && !(field == "/m_StreamData/offset" && fields[field].Type == AssetValueType.UInt64))
                        || fields["/m_StreamingMipmaps"].Type != AssetValueType.Bool || fields["/m_StreamData/path"].Type != AssetValueType.String)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: texture metadata uses an unsupported scalar representation.")); continue; }
                    int width = Int(fields, "/m_Width"), height = Int(fields, "/m_Height"), mipCount = Int(fields, "/m_MipCount");
                    bool profile = width > 0 && height > 0 && Int(fields, "/m_TextureFormat") == Bc1Format
                        && Int(fields, "/m_ImageCount") == 1 && Int(fields, "/m_TextureDimension") == 2
                        && !Bool(fields, "/m_StreamingMipmaps");
                    int authoredMips = 1; long expectedMipBytes = 0;
                    if (width > 0 && height > 0)
                        for (int mw = width, mh = height; ; authoredMips++)
                        {
                            expectedMipBytes = checked(expectedMipBytes + Math.Max(1L, (mw + 3L) / 4) * Math.Max(1L, (mh + 3L) / 4) * 8);
                            if (mw == 1 && mh == 1) break;
                            mw = Math.Max(1, mw / 2); mh = Math.Max(1, mh / 2);
                        }
                    var imageField = fields["/image data"];
                    Require(imageField.Bytes.Length >= 4, "Texture inline image metadata is truncated.");
                    if (!profile || mipCount != authoredMips || Read(imageField.Bytes, 0, 4, imageField.BigEndian) != 0)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: only complete non-streaming external non-Crunch BC1 mip chains are qualified as preparation candidates.")); continue; }
                    var sampler = fields.Where(pair => pair.Key.StartsWith("/m_TextureSettings/", StringComparison.Ordinal))
                        .ToDictionary(pair => pair.Key, pair => Hex(pair.Value.Bytes), StringComparer.Ordinal);
                    if (sampler.Count == 0)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: the authentic sampler schema is unsupported.")); continue; }
                    ImageSpan data;
                    try { data = archive.ImageData(fields); }
                    catch (NotSupportedException unsupported)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: " + unsupported.Message)); continue; }
                    if (data.Bytes != expectedMipBytes || Int(fields, "/m_CompleteImageSize") != expectedMipBytes)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: authored storage is not the exact complete BC1 mip layout.")); continue; }
                    var mips = new List<PreparedParticleShapeMip>(); int cursor = 0, w = width, h = height;
                    for (int level = 0; ; level++)
                    {
                        int count = checked((int)(Math.Max(1L, (w + 3L) / 4) * Math.Max(1L, (h + 3L) / 4) * 8));
                        Require(cursor <= data.Bytes - count, "BC1 Shape mip exceeds its authenticated image span.");
                        mips.Add(new PreparedParticleShapeMip(level, w, h, cursor, count, Hash(data.Data, data.At + cursor, count)));
                        cursor = checked(cursor + count);
                        if (w == 1 && h == 1) break;
                        w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
                    }
                    Require(mipCount == mips.Count && cursor == data.Bytes && Int(fields, "/m_CompleteImageSize") == data.Bytes,
                        "BC1 Shape input does not retain its complete exact authored mip chain.");
                    long requested = checked(additional + 2L * data.Bytes);
                    if (requested > maximumAdditionalPayloadBytes)
                    { foreach (var pointer in target) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: this private texture exceeds the remaining explicit CPU/GPU payload budget.")); continue; }
                    int readableAt = fields["/m_IsReadable"].At;
                    Require(original[readableAt] == 0, "Source Shape texture readability changed during preparation.");
                    byte[] privatePayload;
                    try
                    {
                        privatePayload = OriginalInlineShapeTextureProjection.Create(archive.Template(file, info), original,
                            data.Data, data.At, data.Bytes, file.Instance.file.Header.Endianness, limits.MaximumExpandedBytes, token);
                    }
                    catch (NotSupportedException unsupported)
                    { foreach (var pointer in target) findings.Add(Finding(pointer,
                        "Shape readability input is unfulfilled: exact private inline storage is unavailable. " + unsupported.Message)); continue; }
                    additional = requested;
                    long added = PrivateId(file, info.PathId, Hash(original));
                    if (!additions.TryGetValue(file, out var fileAdditions)) additions.Add(file, fileAdditions = new List<OriginalSharedSerializedProjection.NativeObjectAddition>());
                    fileAdditions.Add(new OriginalSharedSerializedProjection.NativeObjectAddition { SourceId = info.PathId, AddedId = added, Payload = privatePayload });
                    if (!replacements.TryGetValue(file, out var payloads)) replacements.Add(file, payloads = new Dictionary<long, byte[]>());
                    foreach (var pointer in target)
                    {
                        if (!payloads.TryGetValue(pointer.Owner.PathId, out var payload))
                            payloads.Add(pointer.Owner.PathId, payload = BundleConverter.ReadObject(file.Instance.file, pointer.Owner));
                        Require(Read(payload, pointer.At, 4, file.Instance.file.Header.Endianness) == 0
                            && unchecked((long)Read(payload, pointer.At + 4, 8, file.Instance.file.Header.Endianness)) == info.PathId,
                            "Selected Shape pointer changed before its exact projection.");
                        Put(payload, pointer.At + 4, added, 8, file.Instance.file.Header.Endianness);
                    }
                    eligible.AddRange(target);
                    inputs.Add(new PreparedParticleShapeTextureInput(file.Member.Name, info.PathId, added, Hash(original), Hash(privatePayload),
                        readableAt, width, height, Int(fields, "/m_ColorSpace"), new ReadOnlyDictionary<string, string>(sampler),
                        data.Path, data.Offset, data.Member, data.Bytes, Hash(data.Data, data.At, data.Bytes), mips.AsReadOnly(),
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureUse>())));
                }
                if (inputs.Count == 0)
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                Dictionary<(string, long), List<PreparedParticleShapeTextureUse>> usersByTexture;
                try { usersByTexture = archive.Users(inputs, eligible, replacements); }
                catch (NotSupportedException unsupported)
                {
                    foreach (var pointer in eligible) findings.Add(Finding(pointer,
                        "Shape readability input is unfulfilled: complete original user coverage is outside the bounded reader. " + unsupported.Message));
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                }
                inputs = inputs.Select(input => input.WithUsers(usersByTexture[(input.SerializedFile, input.OriginalTexturePathId)].AsReadOnly())).ToList();
                if (inputs.Sum(input => input.Users.Count(user => user.Projected)) != eligible.Count)
                {
                    foreach (var pointer in eligible) findings.Add(Finding(pointer,
                        "Shape readability input is unfulfilled: selected pointer receipts exceed the bounded interpretation profile."));
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits,
                        archive.OpaqueObjects.AsReadOnly(), userCoveragePerformed: true);
                }
                // A successful inline resource projection has an independently specified packed-output cap.
                if (expanded != null) throw new UnpackedPreparationUnavailableException();
                byte[] bytes;
                try
                {
                    foreach (var pair in additions)
                        pair.Key.Member.Bytes = OriginalSharedSerializedProjection.ProjectVerifiedShapeTextures(pair.Key.Member.Bytes,
                            pair.Value, replacements[pair.Key], limits, token);
                    bytes = OriginalPreviewArchiveWriter.Write(snapshot, archive.Members, limits.MaximumArchiveBytes,
                        limits.MaximumExpandedBytes, limits.MaximumMembers, optionalResourceBudget: true);
                }
                catch (NotSupportedException unsupported)
                {
                    foreach (var pointer in eligible) findings.Add(Finding(pointer,
                        "Shape readability input is unfulfilled: exact private object projection is unavailable. " + unsupported.Message));
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                }
                ConvertedObjectAddressCatalog preloads;
                try
                {
                    preloads = ConvertedObjectAddressCatalog.Create(bytes, inputs.SelectMany(input => new[] {
                        new ConvertedObjectAddressIdentity(input.SerializedFile, input.OriginalTexturePathId, ConvertedAddressObjectClass.Texture2D),
                        new ConvertedObjectAddressIdentity(input.SerializedFile, input.PrivateTexturePathId, ConvertedAddressObjectClass.Texture2D) }).ToArray(),
                        limits.MaximumExpandedBytes, token);
                    bytes = preloads.CopyBytes();
                    if (bytes.LongLength > limits.MaximumArchiveBytes)
                        throw new NotSupportedException("Particle texture address catalog exceeds the final projected archive byte budget.");
                }
                catch (NotSupportedException unsupported)
                {
                    foreach (var pointer in eligible) findings.Add(Finding(pointer, "Shape readability input is unfulfilled: exact native preload ownership is unavailable. " + unsupported.Message));
                    return new PreparedParticleShapeTextureInputs(conversion, conversion.OutputSha256,
                        Array.AsReadOnly(Array.Empty<PreparedParticleShapeTextureInput>()), findings.AsReadOnly(), maximumAdditionalPayloadBytes, limits);
                }
                inputs = inputs.Select(input => input.WithAddresses(preloads.Entries)).ToList();
                int changedParticles = eligible.Select(pointer => (pointer.File.Member.Name, pointer.Owner.PathId)).Distinct().Count();
                int changedOriginals = checked(changedParticles + 1);
                Require(conversion.PreservedNonShaderObjects >= changedOriginals, "Particle/preload input projection exceeds the converted original-object preservation count.");
                using (var final = new Archive(bytes, limits, token))
                    inputs = inputs.Select(input => input.WithUsers(final.FinalUsers(input.Users))).ToList();
                var result = new BundleConversionResult(bytes, conversion.SourceSha256, Hash(bytes), conversion.Shaders,
                    conversion.Diagnostics, conversion.PreservedNonShaderObjects - changedOriginals,
                    conversion.PreservedUnconvertedShaders, conversion.AnimatorTransformProof);
                var recipe = new PreparedParticleShapeTextureInputs(result, conversion.OutputSha256, inputs.AsReadOnly(), findings.AsReadOnly(),
                    maximumAdditionalPayloadBytes, limits, archive.OpaqueObjects.AsReadOnly(), userCoveragePerformed: true);
                recipe.ValidateArchive(bytes, token);
                return recipe;
            }
        }

        internal void ValidateArchive(byte[] bytes, CancellationToken token)
        {
            using (var archive = new Archive(bytes, limits, token))
                foreach (var input in Textures)
                {
                    archive.ValidateAddress(input.OriginalAddress);
                    archive.ValidateAddress(input.PrivateAddress);
                    var file = archive.Files.Single(item => item.Member.Name == input.SerializedFile);
                    byte[] originalTexture = null, privateTexture = null;
                    foreach (var entry in new[] { (input.OriginalTexturePathId, input.OriginalPayloadSha256), (input.PrivateTexturePathId, input.PrivatePayloadSha256) })
                    {
                        var info = file.Instance.file.AssetInfos.Single(item => item.PathId == entry.Item1);
                        var payload = BundleConverter.ReadObject(file.Instance.file, info);
                        Require(info.GetTypeId(file.Instance.file) == Texture2DClass && Hash(payload) == entry.Item2,
                            "Particle texture source/private payload differs from its exact preparation receipt.");
                        if (entry.Item1 == input.OriginalTexturePathId) originalTexture = payload; else privateTexture = payload;
                    }
                    var sourceInfo = file.Instance.file.AssetInfos.Single(item => item.PathId == input.OriginalTexturePathId);
                    var sourceData = archive.ImageData(archive.Fields(file, sourceInfo));
                    var inline = OriginalInlineShapeTextureProjection.Validate(archive.Template(file, sourceInfo), originalTexture,
                        privateTexture, file.Instance.file.Header.Endianness, limits.MaximumExpandedBytes, token);
                    Require(sourceData.Path == input.StreamPath && sourceData.Offset == input.StreamOffset && sourceData.Member == input.ResourceMember
                        && sourceData.Bytes == input.EncodedBytes && inline.Length == input.EncodedBytes && Hash(inline) == input.EncodedSha256
                        && Hash(sourceData.Data, sourceData.At, sourceData.Bytes) == input.EncodedSha256,
                        "Private inline Shape bytes differ from their authenticated original resource receipt.");
                    foreach (var mip in input.Mips)
                    {
                        token.ThrowIfCancellationRequested();
                        Require(mip.Offset >= 0 && mip.Bytes > 0 && mip.Offset <= inline.Length - mip.Bytes
                            && Hash(inline, mip.Offset, mip.Bytes) == mip.Sha256,
                            "Private inline Shape input changed an exact authored mip span.");
                    }
                    foreach (var user in input.Users)
                    {
                        var owner = archive.Files.Single(item => item.Member.Name == user.SerializedFile);
                        var info = owner.Instance.file.AssetInfos.Single(item => item.PathId == user.OwnerPathId);
                        var payload = BundleConverter.ReadObject(owner.Instance.file, info);
                        Require(info.GetTypeId(owner.Instance.file) == user.OwnerClassId,
                            "A particle texture user changed its authentic object class.");
                        if (user.OwnerClassId == ParticleSystemClass)
                        {
                            Require(Hash(payload) == user.AfterPayloadSha256, "A native ParticleSystem changed outside its declared Shape pointer projection.");
                            var restored = (byte[])payload.Clone();
                            foreach (var projected in Textures.SelectMany(texture => texture.Users).Where(item => item.Projected
                                && item.SerializedFile == user.SerializedFile && item.OwnerPathId == user.OwnerPathId))
                                Put(restored, projected.ByteOffset + 4, projected.OriginalPathId, 8, owner.Instance.file.Header.Endianness);
                            Require(Hash(restored) == user.BeforePayloadSha256,
                                "Native ParticleSystem bytes differ outside the explicit old/new Shape texture PPtr receipt.");
                        }
                        long expected = user.ResultPathId;
                        if (user.OwnerClassId == ParticleSystemClass)
                        {
                            Require(Read(payload, user.ByteOffset, 4, owner.Instance.file.Header.Endianness) == (ulong)user.OriginalFileId
                                && unchecked((long)Read(payload, user.ByteOffset + 4, 8, owner.Instance.file.Header.Endianness)) == expected,
                                "A native ParticleSystem lost its declared texture pointer.");
                        }
                        else if (user.OwnerClassId == 142)
                        {
                            int matches = 0;
                            archive.Scan(owner, info, (fileId, pathId, at, field, type) =>
                            {
                                if (field != user.Field) return;
                                Require(fileId == user.OriginalFileId && pathId == expected, "An original texture preload pointer changed.");
                                matches++;
                            });
                            Require(matches == 1, "An original texture preload pointer is missing or ambiguous.");
                        }
                    }
                    var resource = archive.Members.Single(member => member.Name == input.ResourceMember);
                    Require(input.StreamOffset <= (ulong)resource.Bytes.Length && input.EncodedBytes <= resource.Bytes.Length - (long)input.StreamOffset
                        && Hash(resource.Bytes, checked((int)input.StreamOffset), input.EncodedBytes) == input.EncodedSha256,
                        "Particle texture encoded resource bytes changed after projection.");
                }
        }

        private sealed class File
        {
            internal OriginalContentArchive.Member Member;
            internal AssetsFileInstance Instance;
            internal readonly HashSet<long> AddedIds = new HashSet<long>();
        }
        private sealed class Pointer
        {
            internal Pointer(File file, AssetFileInfo owner, int fileId, long target, int at, string field)
            { File = file; Owner = owner; FileId = fileId; Target = target; At = at; Field = field; }
            internal readonly File File;
            internal readonly AssetFileInfo Owner;
            internal readonly int FileId, At;
            internal readonly long Target;
            internal readonly string Field;
        }
        private sealed class FieldBytes
        {
            internal int At;
            internal AssetValueType Type;
            internal byte[] Bytes;
            internal bool BigEndian;
        }
        private sealed class ImageSpan
        {
            internal byte[] Data;
            internal int At, Bytes;
            internal string Path, Member;
            internal ulong Offset;
        }
        private sealed class Archive : IDisposable
        {
            internal readonly List<OriginalContentArchive.Member> Members;
            internal readonly List<File> Files = new List<File>();
            internal readonly List<PreparedParticleShapeTextureOpaqueObject> OpaqueObjects = new List<PreparedParticleShapeTextureOpaqueObject>();
            private readonly AssetsManager manager = new AssetsManager();
            private readonly OriginalContentPlanLimits limits;
            private readonly CancellationToken token;
            private readonly Dictionary<(File, long), Dictionary<string, FieldBytes>> fieldCache
                = new Dictionary<(File, long), Dictionary<string, FieldBytes>>();
            internal Archive(byte[] bytes, OriginalContentPlanLimits limits, CancellationToken token, PreparationArchive expanded = null)
            {
                this.limits = limits; this.token = token;
                try
                {
                    if (expanded != null)
                    {
                        try { Members = expanded.Read(limits.MaximumExpandedBytes, limits.MaximumMembers); }
                        catch (InvalidDataException failure) { throw new NotSupportedException(failure.Message, failure); }
                    }
                    else
                    {
                        var header = new AssetBundleHeader();
                        using (var reader = new AssetsFileReader(new MemoryStream(bytes, false))) header.Read(reader);
                        Require(header.Signature == "UnityFS" && header.FileStreamHeader.TotalFileSize == bytes.Length,
                            "Particle resource archive header differs from its complete converted bytes.");
                        if (!OriginalContentArchive.SupportsConvention(header.Version, (uint)header.FileStreamHeader.Flags))
                            throw new NotSupportedException("Particle resource inputs retain the original route for unsupported archive storage conventions.");
                        var envelope = manager.LoadBundleFile(new MemoryStream(bytes, false), "particle-resource-inspection.bundle", false);
                        if (envelope.file.BlockAndDirInfo.DirectoryInfos.Count > limits.MaximumMembers
                            || envelope.file.BlockAndDirInfo.BlockInfos.Sum(block => (long)block.DecompressedSize) > limits.MaximumExpandedBytes)
                            throw new NotSupportedException("Particle resource inspection exceeds the existing archive/member budget.");
                        Members = new OriginalConversionArchiveReader(bytes, limits.MaximumExpandedBytes, limits.MaximumMembers, token).Members
                            .Select(member => new OriginalContentArchive.Member { Name = member.Name, Flags = member.Flags, Bytes = member.Bytes }).ToList();
                    }
                    foreach (var member in Members.Where(member => (member.Flags & 4) != 0))
                    {
                        token.ThrowIfCancellationRequested();
                        var file = manager.LoadAssetsFile(new MemoryStream(member.Bytes, false), member.Name, false);
                        if (file.file.AssetInfos.Count > limits.MaximumObjectsPerMember)
                            throw new NotSupportedException("Particle resource inspection exceeds the existing member object budget.");
                        Files.Add(new File { Member = member, Instance = file });
                    }
                }
                catch { manager.UnloadAll(true); throw; }
            }
            internal void Scan(File file, AssetFileInfo info, Action<int, long, int, string, string> pointer,
                Action<string, AssetTypeTemplateField, int, int> span = null)
            {
                if (!file.Instance.file.Metadata.TypeTreeEnabled || file.Instance.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex].Nodes.Count == 0)
                    throw new NotSupportedException("Authentic embedded object schema is unavailable for interpretation.");
                var template = new AssetTypeTemplateField(); template.FromTypeTree(file.Instance.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                BundleScriptStripper.Scan(template, BundleScriptStripper.ObjectSpan.Read(file.Instance.file, info),
                    file.Instance.file.Header.Endianness, file.Instance.file.Metadata.Externals.Count, token, pointer, span, optionalSchema: true);
            }
            internal AssetTypeTemplateField Template(File file, AssetFileInfo info)
            {
                var template = new AssetTypeTemplateField();
                template.FromTypeTree(file.Instance.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex]);
                return template;
            }
            internal Dictionary<string, FieldBytes> Fields(File file, AssetFileInfo info)
            {
                if (fieldCache.TryGetValue((file, info.PathId), out var cached)) return cached;
                var result = new Dictionary<string, FieldBytes>(StringComparer.Ordinal);
                byte[] payload = BundleConverter.ReadObject(file.Instance.file, info);
                Scan(file, info, (id, target, at, field, type) => { }, (field, type, at, end) =>
                {
                    bool selected = field.StartsWith("/m_TextureSettings/", StringComparison.Ordinal)
                        || TextureFields.Contains(field);
                    if (!selected || type.ValueType == AssetValueType.None && field != "/image data") return;
                    Require(!result.ContainsKey(field) && at >= 0 && end >= at && end <= payload.Length, "Texture metadata field span is invalid or duplicated.");
                    var data = new byte[field == "/image data" ? Math.Min(4, end - at) : end - at];
                    Buffer.BlockCopy(payload, at, data, 0, data.Length);
                    result.Add(field, new FieldBytes { At = at, Type = type.ValueType, Bytes = data, BigEndian = file.Instance.file.Header.Endianness });
                });
                fieldCache.Add((file, info.PathId), result); return result;
            }
            internal ImageSpan ImageData(Dictionary<string, FieldBytes> fields)
            {
                string path = Text(fields, "/m_StreamData/path");
                ulong offset = Number(fields, "/m_StreamData/offset"), size = Number(fields, "/m_StreamData/size");
                string relative = path.StartsWith("archive:/", StringComparison.Ordinal) ? path.Substring(9) : path;
                if (relative.Length == 0 || relative.Length > 4096 || relative.Contains("\\") || relative.Contains(":")
                    || relative.Split('/').Any(part => part.Length == 0 || part == "." || part == ".." || part != part.Trim()))
                    throw new NotSupportedException("An exact local canonical resource binding is unavailable.");
                var matches = Members.Where(member => (member.Flags & 4) == 0 && (path == member.Name || path.EndsWith("/" + member.Name, StringComparison.Ordinal))).ToArray();
                if (matches.Length != 1 || size == 0) throw new NotSupportedException("The original texture resource is absent, external or ambiguous within this archive.");
                Require(size <= int.MaxValue && offset <= (ulong)matches[0].Bytes.Length
                    && size <= (ulong)matches[0].Bytes.Length - offset, "Shape texture resource range is outside authenticated member bounds.");
                return new ImageSpan { Data = matches[0].Bytes, At = checked((int)offset), Bytes = checked((int)size),
                    Path = path, Member = matches[0].Name, Offset = offset };
            }
            internal Dictionary<(string, long), List<PreparedParticleShapeTextureUse>> Users(
                IReadOnlyList<PreparedParticleShapeTextureInput> inputs, IReadOnlyList<Pointer> selected,
                Dictionary<File, Dictionary<long, byte[]>> replacements)
            {
                var result = inputs.ToDictionary(input => (input.SerializedFile, input.OriginalTexturePathId), input => new List<PreparedParticleShapeTextureUse>());
                var projected = new HashSet<(File, long, int)>(selected.Select(pointer => (pointer.File, pointer.Owner.PathId, pointer.At)));
                int count = 0;
                foreach (var file in Files)
                    foreach (var info in file.Instance.file.AssetInfos)
                    {
                        token.ThrowIfCancellationRequested();
                        string opaqueReason = null;
                        try { Scan(file, info, (id, path, at, field, type) =>
                        {
                            if (path == 0) return;
                            string member = id == 0 ? file.Member.Name : file.Instance.file.Metadata.Externals[id - 1].OriginalPathName;
                            if (id != 0)
                            {
                                try
                                {
                                    if (!Files.Any(target => target.Member.Name == member)
                                        || ConvertedShaderAddressCatalog.ResolveExistingObjectFileId(file.Instance.file, file.Member.Name, member) != id)
                                        throw new NotSupportedException("An external texture-user relation has no exact local zero-GUID member binding.");
                                }
                                catch (NotSupportedException unsupported) { opaqueReason = unsupported.Message; return; }
                            }
                            if (!result.TryGetValue((member, path), out var users)) return;
                            if (count++ >= limits.MaximumObjectsPerMember)
                                throw new NotSupportedException("Texture user interpretation exceeds the existing object receipt budget.");
                            byte[] before = BundleConverter.ReadObject(file.Instance.file, info);
                            bool changed = projected.Contains((file, info.PathId, at));
                            byte[] after = replacements.TryGetValue(file, out var fileReplacements)
                                && fileReplacements.TryGetValue(info.PathId, out var replacement) ? replacement : before;
                            long resultPath = changed ? inputs.Single(input => input.SerializedFile == member
                                && input.OriginalTexturePathId == path).PrivateTexturePathId : path;
                            users.Add(new PreparedParticleShapeTextureUse(file.Member.Name, info.PathId, info.GetTypeId(file.Instance.file), field, at,
                                id, path, resultPath, changed, Hash(before), Hash(after)));
                        }); }
                        catch (NotSupportedException unsupported)
                        { opaqueReason = unsupported.Message; }
                        if (opaqueReason != null)
                            OpaqueObjects.Add(new PreparedParticleShapeTextureOpaqueObject(file.Member.Name, info.PathId,
                                info.GetTypeId(file.Instance.file), Hash(BundleConverter.ReadObject(file.Instance.file, info)), opaqueReason));
                    }
                return result;
            }
            internal IReadOnlyList<PreparedParticleShapeTextureUse> FinalUsers(IReadOnlyList<PreparedParticleShapeTextureUse> users)
            {
                var result = new List<PreparedParticleShapeTextureUse>();
                foreach (var user in users)
                {
                    var file = Files.Single(item => item.Member.Name == user.SerializedFile);
                    var info = file.Instance.file.AssetInfos.Single(item => item.PathId == user.OwnerPathId);
                    int found = 0, offset = -1;
                    var payload = BundleConverter.ReadObject(file.Instance.file, info);
                    if (user.OwnerClassId != 142)
                    {
                        offset = user.ByteOffset; found = 1;
                        Require(Read(payload, offset, 4, file.Instance.file.Header.Endianness) == (ulong)user.ResultFileId
                            && unchecked((long)Read(payload, offset + 4, 8, file.Instance.file.Header.Endianness)) == user.ResultPathId,
                            "Resource projection changed an interpreted original texture user outside its declared pointer.");
                    }
                    else Scan(file, info, (id, path, at, field, type) =>
                        {
                            if (field != user.Field) return;
                            Require(id == user.ResultFileId && path == user.ResultPathId, "Resource preload changed an original texture user pointer.");
                            found++; offset = at;
                        });
                    Require(found == 1, "Resource preload lost a unique texture user field.");
                    result.Add(user.WithResult(Hash(payload), offset));
                }
                return result.AsReadOnly();
            }
            internal void ValidateAddress(ConvertedObjectAddress address)
            {
                Require(address != null && address.Identity.ObjectClass == ConvertedAddressObjectClass.Texture2D,
                    "A particle texture projection lacks its typed native preload address.");
                var owners = Files.SelectMany(file => file.Instance.file.AssetInfos.Where(info => info.GetTypeId(file.Instance.file) == 142)
                    .Select(info => (file, info))).ToArray();
                Require(owners.Length == 1, "Particle texture preloads require one exact AssetBundle metadata owner.");
                var owner = owners[0]; var root = manager.GetBaseField(owner.file.Instance, owner.info);
                var externals = owner.file.Instance.file.Metadata.Externals;
                Require(address.FileId >= 0 && address.FileId <= externals.Count
                    && (address.FileId == 0 ? owner.file.Member.Name == address.Identity.SerializedFile
                        : externals[address.FileId - 1].OriginalPathName == address.Identity.SerializedFile),
                    "Particle texture preload file ordinal no longer identifies its exact serialized member.");
                var preloads = UrpMaterialFallbackMetadata.Items(UrpMaterialFallbackMetadata.Field(root, "m_PreloadTable"));
                var entries = UrpMaterialFallbackMetadata.Items(UrpMaterialFallbackMetadata.Field(root, "m_Container"))
                    .Where(pair => UrpMaterialFallbackMetadata.Text(pair, "first") == address.AssetAddress).ToArray();
                Require(entries.Length == 1 && address.PreloadIndex >= 0 && address.PreloadIndex < preloads.Count,
                    "Particle texture preload address is absent, ambiguous or outside its exact pointer table.");
                var entry = UrpMaterialFallbackMetadata.Field(entries[0], "second");
                Require(UrpMaterialFallbackMetadata.Integer(entry, "preloadIndex") == address.PreloadIndex
                    && UrpMaterialFallbackMetadata.Integer(entry, "preloadSize") == 1,
                    "Particle texture preload closure differs from its exact address receipt.");
                foreach (var pointer in new[] { preloads[address.PreloadIndex], UrpMaterialFallbackMetadata.Field(entry, "asset") })
                    Require(UrpMaterialFallbackMetadata.Integer(pointer, "m_FileID") == address.FileId
                        && UrpMaterialFallbackMetadata.Field(pointer, "m_PathID").AsLong == address.Identity.PathId,
                        "Particle texture preload/getter pointer differs from its typed source/private identity.");
            }
            internal void ValidateCatalogRoute(File target)
            {
                var targetFile = target.Instance.file;
                if (targetFile.Header.Version < 17 || targetFile.Header.Version > 22
                    || targetFile.Metadata.TypeTreeTypes.Count > 1024
                    || targetFile.Metadata.TypeTreeTypes.Any(type => type.Nodes.Count > 65536)
                    || targetFile.AssetInfos.Count + (long)target.AddedIds.Count + 1 > limits.MaximumObjectsPerMember
                    || !targetFile.AssetInfos.Select(info => info.PathId).SequenceEqual(targetFile.AssetInfos.Select(info => info.PathId).OrderBy(id => id)))
                    throw new NotSupportedException("Particle resource additions exceed the bounded native object-layout profile.");
                var owners = Files.Where(file => file.Instance.file.AssetInfos.Any(info => info.GetTypeId(file.Instance.file) == 142)).ToArray();
                if (owners.Length != 1 || owners[0].Instance.file.AssetInfos.Count(info => info.GetTypeId(owners[0].Instance.file) == 142) != 1)
                    throw new NotSupportedException("Particle resource preloads require one exact AssetBundle metadata owner.");
                ConvertedShaderAddressCatalog.ResolveExistingObjectFileId(owners[0].Instance.file, owners[0].Member.Name, target.Member.Name);
            }
            public void Dispose() => manager.UnloadAll(true);
        }
        private static long PrivateId(File file, long source, string payloadHash)
        {
            for (int salt = 0; ; salt++)
            {
                byte[] hash;
                using (var sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(PrivateIdPolicy + "\0" + file.Member.Name + "\0"
                    + source.ToString(CultureInfo.InvariantCulture) + "\0" + payloadHash + "\0" + salt.ToString(CultureInfo.InvariantCulture)));
                ulong value = 0; for (int index = 0; index < 8; index++) value |= (ulong)hash[index] << (index * 8);
                long id = unchecked((long)(value | (1UL << 63)));
                if (file.Instance.file.AssetInfos.All(info => info.PathId != id) && file.AddedIds.Add(id)) return id;
            }
        }
        private static bool ReadBool(File file, AssetFileInfo info, int at)
        { byte[] raw = BundleConverter.ReadObject(file.Instance.file, info); Require(at >= 0 && at < raw.Length && raw[at] <= 1, "Invalid serialized Bool."); return raw[at] != 0; }
        private static bool Bool(Dictionary<string, FieldBytes> fields, string name)
        { var value = fields[name]; Require(value.Type == AssetValueType.Bool && value.Bytes.Length >= 1 && value.Bytes[0] <= 1, "Invalid texture Bool " + name); return value.Bytes[0] != 0; }
        private static int Int(Dictionary<string, FieldBytes> fields, string name) => unchecked((int)(uint)Number(fields, name));
        private static ulong Number(Dictionary<string, FieldBytes> fields, string name)
        { var value = fields[name]; int width = value.Type == AssetValueType.UInt64 ? 8 : 4;
            Require(value.Type == AssetValueType.Int32 || value.Type == AssetValueType.UInt32 || value.Type == AssetValueType.UInt64, "Unsupported texture integer " + name);
            return Read(value.Bytes, 0, width, value.BigEndian); }
        private static string Text(Dictionary<string, FieldBytes> fields, string name)
        { var value = fields[name]; Require(value.Type == AssetValueType.String && value.Bytes.Length >= 4, "Invalid texture string " + name);
            int size = checked((int)Read(value.Bytes, 0, 4, value.BigEndian)); Require(size <= 4096 && size <= value.Bytes.Length - 4, "Texture resource path exceeds bounds.");
            return new UTF8Encoding(false, true).GetString(value.Bytes, 4, size); }
        private static ulong Read(byte[] bytes, int at, int width, bool bigEndian)
        { Require(at >= 0 && width >= 0 && at <= bytes.Length - width, "Truncated particle resource field."); ulong value = 0;
            for (int index = 0; index < width; index++) value |= (ulong)bytes[at + (bigEndian ? width - index - 1 : index)] << (index * 8); return value; }
        private static void Put(byte[] bytes, int at, long value, int width, bool bigEndian)
        { Require(at >= 0 && at <= bytes.Length - width, "Particle pointer edit is outside payload bounds.");
            for (int index = 0; index < width; index++) bytes[at + (bigEndian ? width - index - 1 : index)] = (byte)((ulong)value >> (index * 8)); }
        private static string Hash(byte[] bytes) => Hash(bytes, 0, bytes.Length);
        private static PreparedParticleShapeTextureFinding Finding(Pointer pointer, string reason)
            => new PreparedParticleShapeTextureFinding(pointer.File.Member.Name, pointer.Owner.PathId, pointer.FileId, pointer.Target, reason);
        private static string Hash(byte[] bytes, int at, int size)
        { using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes, at, size)); }
        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        private static void Require(bool condition, string message) => OriginalContentArchive.Require(condition, message);
    }
}
