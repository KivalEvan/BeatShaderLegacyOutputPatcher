using System;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Unity.Experimental.OriginalDependencies;
using static ShaderConversion.Unity.UrpMaterialFallbackMetadata;

namespace ShaderConversion.Unity
{
    public sealed partial class PreparedUrpMaterialFallbackBundle
    {
        /// <summary>SHA-256 of the separately authenticated Windows D3D11 premultiplied program pack.</summary>
        public const string PremultipliedProgramPackSha256 = "f976ee170dbe404f1bc89ee16eb7ddb29d96f6163bf3a828103f7130fa1de832";
        private const string PremultipliedProgramAddress = "fallback/base-color-premultiplied";

        private static AssetTypeValueField ReadPremultipliedProgram(byte[] pack, AssetsFileInstance destination,
            AssetFileInfo reference, CancellationToken token, out byte[] payload)
        {
            if (pack == null || Hash(pack) != PremultipliedProgramPackSha256)
                throw new InvalidDataException("Premultiplied program import requires its exact authenticated archive.");
            var members = OriginalContentArchive.Read(pack, 256 * 1024 * 1024, 4096);
            var serialized = members.Where(member => (member.Flags & 4) != 0).ToArray();
            if (serialized.Length != 1) throw new InvalidDataException("The authenticated premultiplied pack requires its one serialized owner.");
            var manager = new AssetsManager();
            try
            {
                token.ThrowIfCancellationRequested();
                var assets = manager.LoadAssetsFile(new MemoryStream(serialized[0].Bytes, false), serialized[0].Name, false);
                var file = assets.file; var target = destination.file;
                if (file.Header.Version != 22 || target.Header.Version != 22 || file.Header.Endianness || target.Header.Endianness
                    || !file.Metadata.TypeTreeEnabled || !target.Metadata.TypeTreeEnabled || file.Metadata.Externals.Count != 0
                    || file.Metadata.RefTypes.Count != 0)
                    throw new InvalidDataException("Premultiplied import requires matching little-endian format22 embedded types and no externals.");
                var containers = file.GetAssetsOfType(AssetClassID.AssetBundle).ToArray();
                if (containers.Length != 1) throw new InvalidDataException("Premultiplied import lacks one exact bundle metadata owner.");
                var container = manager.GetBaseField(assets, containers[0]);
                Roundtrip(assets, containers[0], container);
                var addresses = Items(Field(container, "m_Container")).Where(pair => Text(pair, "first") == PremultipliedProgramAddress).ToArray();
                if (addresses.Length != 1) throw new InvalidDataException("The authenticated premultiplied program address is absent or ambiguous.");
                var pointer = Field(Field(addresses[0], "second"), "asset");
                if (Integer(pointer, "m_FileID") != 0) throw new InvalidDataException("The premultiplied program address is not local to its owner.");
                long id = Field(pointer, "m_PathID").AsLong;
                var info = file.AssetInfos.SingleOrDefault(value => value.PathId == id);
                if (info == null || info.GetTypeId(file) != 48 || reference.GetTypeId(target) != 48
                    || !WriteFallbackType(file.Metadata.TypeTreeTypes[info.TypeIdOrIndex], file)
                        .SequenceEqual(WriteFallbackType(target.Metadata.TypeTreeTypes[reference.TypeIdOrIndex], target)))
                    throw new InvalidDataException("Premultiplied Shader embedded type differs from the retained stock Shader type.");
                var shader = manager.GetBaseField(assets, info);
                Roundtrip(assets, info, shader);
                if (!ShaderSerializationSchema.TryRead(shader, out _)) throw new InvalidDataException("Premultiplied Shader schema is unsupported.");
                payload = ObjectBytes(assets, info);
                if (Hash(payload) != "833ff86029b6709bee1a55fe7d3c179148bc16fc39f45a6a583f40b4452b014f")
                    throw new InvalidDataException("Premultiplied Shader payload differs from its authenticated program receipt.");
                OriginalContentStreamReader.Scan(payload, 0, payload.Length, false, shader.TemplateField, 48,
                    OriginalContentLoadPlan.SnapshotLimits(null).MaximumFieldsPerObject,
                    (field, path, offset, size) => { throw new InvalidDataException("Premultiplied Shader requires an unbound resource stream."); },
                    (field, type, fileId, pathId) =>
                    {
                        if (fileId != 0 || pathId != 0) throw new InvalidDataException("Premultiplied Shader has a non-null object dependency.");
                    });
                return shader.Clone();
            }
            finally { manager.UnloadAll(); }
        }

        private static byte[] WriteFallbackType(TypeTreeType type, AssetsFile file)
        {
            using (var output = new MemoryStream())
            {
                using (var writer = new AssetsFileWriter(output)) type.Write(writer, file.Header.Version, file.Metadata.TypeTreeEnabled);
                return output.ToArray();
            }
        }
    }
}
