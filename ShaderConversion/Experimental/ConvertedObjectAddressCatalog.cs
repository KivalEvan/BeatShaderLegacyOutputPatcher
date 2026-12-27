using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderConversion.Experimental.BundleIdentity
{
    /// <summary>Serialized object classes supported by exact native AssetBundle addresses.</summary>
    public enum ConvertedAddressObjectClass
    {
        /// <summary>Unity serialized Material class21.</summary>
        Material = 21,
        /// <summary>Unity serialized Texture2D class28.</summary>
        Texture2D = 28,
        /// <summary>Unity serialized Shader class48.</summary>
        Shader = 48
    }

    /// <summary>An exact serialized member, nonzero signed path ID and expected Material/Shader/Texture2D class.</summary>
    public sealed class ConvertedObjectAddressIdentity
    {
        /// <summary>Creates a persistent serialized object identity; no name lookup or class inference is performed.</summary>
        public ConvertedObjectAddressIdentity(string serializedFile, long pathId, ConvertedAddressObjectClass objectClass)
        {
            if (string.IsNullOrEmpty(serializedFile)) throw new ArgumentException("An exact serialized member is required.", nameof(serializedFile));
            if (pathId == 0) throw new ArgumentOutOfRangeException(nameof(pathId), "A nonzero serialized object path ID is required.");
            if (objectClass != ConvertedAddressObjectClass.Material && objectClass != ConvertedAddressObjectClass.Shader
                && objectClass != ConvertedAddressObjectClass.Texture2D)
                throw new ArgumentOutOfRangeException(nameof(objectClass), "Only exact Material, Shader and Texture2D classes are supported.");
            SerializedFile = serializedFile; PathId = pathId; ObjectClass = objectClass;
        }
        /// <summary>Exact case-sensitive archive member containing this object.</summary>
        public string SerializedFile { get; }
        /// <summary>Original signed serialized path ID, including appended private object IDs.</summary>
        public long PathId { get; }
        /// <summary>Expected serialized class; the factory checks it against the actual object metadata.</summary>
        public ConvertedAddressObjectClass ObjectClass { get; }
        internal bool NeedsGrabPassIsolation { get; set; }
    }

    /// <summary>A verified exact object/private-address association in one catalog's derivative bytes.</summary>
    public sealed class ConvertedObjectAddress
    {
        internal ConvertedObjectAddress(ConvertedObjectAddressIdentity identity, string address, int fileId, int preloadIndex, string payloadHash)
        { Identity = identity; AssetAddress = address; FileId = fileId; PreloadIndex = preloadIndex; SerializedPayloadSha256 = payloadHash; }
        /// <summary>Exact verified serialized member, object ID and class.</summary>
        public ConvertedObjectAddressIdentity Identity { get; }
        /// <summary>Exact address to load using the Material, Shader or Texture2D getter declared by Identity.ObjectClass.</summary>
        public string AssetAddress { get; }
        /// <summary>Existing external ordinal relative to the unique AssetBundle metadata owner, or zero for a local target.</summary>
        public int FileId { get; }
        /// <summary>Index of the appended exact pointer in that owner's preload table.</summary>
        public int PreloadIndex { get; }
        /// <summary>SHA-256 of the unchanged requested object's payload, independently verified in the derivative.</summary>
        public string SerializedPayloadSha256 { get; }
    }

    /// <summary>Metadata-only native addresses for exact Material/Shader/Texture2D objects in caller-provided artifact bytes.</summary>
    /// <remarks>Only the existing AssetBundle object's container/preload arrays are appended. No object payload, identity, class,
    /// serialized member, external reference or original container entry is changed. This supplies no conversion, shader admission,
    /// runtime input, native-load success or rendering proof. Caller-owned inputs must remain stable while Create snapshots them.</remarks>
    public sealed class ConvertedObjectAddressCatalog
    {
        private readonly byte[] bytes;
        internal ConvertedObjectAddressCatalog(byte[] output, string inputHash, string outputHash, List<ConvertedObjectAddress> entries)
        { bytes = output; InputSha256 = inputHash; OutputSha256 = outputHash; Entries = entries.AsReadOnly(); }
        /// <summary>SHA-256 of the exact snapshotted artifact input, not an inferred original pre-conversion source.</summary>
        public string InputSha256 { get; }
        /// <summary>SHA-256 of the independently verified catalog derivative returned by CopyBytes.</summary>
        public string OutputSha256 { get; }
        /// <summary>Address/preload receipts sorted by member ordinal spelling, class ID, then signed path ID.</summary>
        public IReadOnlyList<ConvertedObjectAddress> Entries { get; }
        /// <summary>Returns caller-owned derivative bytes; modifying them cannot change this catalog's identity or receipts.</summary>
        public byte[] CopyBytes() => (byte[])bytes.Clone();

        /// <summary>Appends deterministic private addresses for exact requested Material/Shader/Texture2D objects and verifies preservation.</summary>
        /// <param name="artifactBytes">Complete caller-owned converted or private-artifact UnityFS bytes; no report/name join is inferred.</param>
        /// <param name="requested">Exact immutable identities. Duplicate member/path IDs, wrong classes and unavailable objects reject.</param>
        /// <param name="maximumExpandedBytes">Maximum sum of expanded member bytes, before and after projection; default 512 MiB.</param>
        /// <param name="cancellationToken">Checked between validation, members, objects, additions, writing and verification.</param>
        /// <returns>Exact address receipts and privately owned derivative bytes; original inputs are not mutated.</returns>
        public static ConvertedObjectAddressCatalog Create(byte[] artifactBytes, IReadOnlyList<ConvertedObjectAddressIdentity> requested,
            long maximumExpandedBytes = 512L * 1024 * 1024, CancellationToken cancellationToken = default)
            => ConvertedShaderAddressCatalog.CreateObjects(artifactBytes, requested, maximumExpandedBytes, cancellationToken);
    }
}
