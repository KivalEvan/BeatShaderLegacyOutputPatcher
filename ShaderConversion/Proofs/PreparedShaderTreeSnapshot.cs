using System;
using System.IO;
using System.Security.Cryptography;
using AssetsTools.NET;

namespace ShaderConversion
{
    // These projection proofs already serialize their exact little-endian Shader.
    // Keep those bytes instead of rooting its editable field graph for the bundle's lifetime.
    internal sealed class PreparedShaderTreeSnapshot
    {
        private readonly AssetTypeTemplateField template;
        private readonly byte[] payload;

        internal PreparedShaderTreeSnapshot(AssetTypeValueField tree)
        {
            template = tree.TemplateField;
            payload = tree.WriteToByteArray(false);
            using var sha = SHA256.Create();
            Sha256 = BitConverter.ToString(sha.ComputeHash(payload)).Replace("-", "").ToLowerInvariant();
        }

        internal string Sha256 { get; }

        internal bool Matches(byte[] bytes) => payload.AsSpan().SequenceEqual(bytes);

        internal AssetTypeValueField CopyTree()
        {
            using var reader = new AssetsFileReader(new MemoryStream(payload, writable: false)) { BigEndian = false };
            var tree = template.MakeValue(reader, 0);
            if (reader.Position != payload.Length)
                throw new InvalidDataException("The prepared Shader payload does not match its exact template.");
            return tree;
        }
    }
}
