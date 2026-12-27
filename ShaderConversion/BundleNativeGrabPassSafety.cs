using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion
{
    /// <summary>Inspects a private UnityFS load buffer for native GrabPass declarations.</summary>
    public static class BundleNativeGrabPassSafety
    {
        /// <summary>Returns a rejection reason for a native GrabPass, or null when none is present.</summary>
        /// <remarks>Throws if the archive exceeds the budget or its Shader metadata cannot be verified.</remarks>
        public static string Inspect(byte[] bytes, long maximumDecodedBytes, CancellationToken token)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (maximumDecodedBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumDecodedBytes));
            token.ThrowIfCancellationRequested();
            var manager = new AssetsManager();
            var streams = new List<MemoryStream>();
            try
            {
                var input = new MemoryStream(bytes, false);
                streams.Add(input);
                var header = new AssetBundleHeader();
                using (var reader = new AssetsFileReader(new MemoryStream(bytes, false))) header.Read(reader);
                if (header.Signature != "UnityFS" || header.Version != 6 && header.Version != 7 && header.Version != 8
                    || header.FileStreamHeader.TotalFileSize != bytes.Length
                    || header.FileStreamHeader.DecompressedSize > 32 * 1024 * 1024
                    || header.FileStreamHeader.CompressedSize > bytes.Length)
                    throw new InvalidDataException("Invalid or unsupported UnityFS header for preview safety inspection.");
                var bundle = manager.LoadBundleFile(input, "preview-safety.bundle", false);
                long decoded = 0;
                foreach (var block in bundle.file.BlockAndDirInfo.BlockInfos)
                {
                    decoded += block.DecompressedSize;
                    if (decoded > maximumDecodedBytes)
                        throw new InvalidDataException("Preview safety inspection exceeds the decompressed bundle limit.");
                }
                token.ThrowIfCancellationRequested();
                if (bundle.file.DataIsCompressed)
                {
                    byte[] unpackedBytes;
                    using (var unpacked = new MemoryStream())
                    {
                        using (var writer = new AssetsFileWriter(unpacked)) bundle.file.Unpack(writer);
                        unpackedBytes = unpacked.ToArray();
                    }
                    var unpackedInput = new MemoryStream(unpackedBytes, false);
                    streams.Add(unpackedInput);
                    bundle = manager.LoadBundleFile(unpackedInput, "preview-safety.unpacked", false);
                }
                for (var index = 0; index < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    SerializedMemberValidation.Validate(bundle.file, index);
                    if (!SerializedMemberValidation.IsSerializedFile(bundle.file, index)) continue;
                    var assets = manager.LoadAssetsFileFromBundle(bundle, index, false);
                    var shaders = assets.file.GetAssetsOfType(AssetClassID.Shader);
                    if (shaders.Count == 0) continue;
                    var version = assets.file.Metadata.UnityVersion;
                    if (!assets.file.Metadata.TypeTreeEnabled)
                        throw new InvalidDataException("Cannot establish native GrabPass absence: embedded shader type trees and a verified shader schema are required (" + version + ").");
                    foreach (var info in shaders)
                    {
                        token.ThrowIfCancellationRequested();
                        var tree = manager.GetBaseField(assets, info);
                        if (!ShaderSerializationSchema.TryRead(tree, out _))
                            throw new InvalidDataException("Cannot establish native GrabPass absence: unknown complete Shader serialization shape (" + version + ").");
                        if (HasNativeGrabPass(tree, token))
                            return "Bundle contains a native GrabPass; SRP preview blocked (" + bundle.file.GetFileName(index)
                                + ":" + info.PathId + "). GrabPass is supported only by Built-in Render Pipeline. "
                                + "Use a compatible asset for this SRP preview, or inspect the unchanged original in a separate Built-in reference project. No bundle was loaded.";
                    }
                }
                token.ThrowIfCancellationRequested();
                return null;
            }
            catch (Exception exception) when (exception is EndOfStreamException || exception is InvalidCastException
                || exception is FormatException || exception is OverflowException || exception is ArgumentException
                || exception is IndexOutOfRangeException || exception is SerializedMemberValidation.UnsupportedFormatException)
            {
                throw new InvalidDataException("Cannot inspect selected bundle for native GrabPass: " + exception.Message, exception);
            }
            finally
            {
                try { manager.UnloadAll(true); }
                finally { foreach (var stream in streams) stream.Dispose(); }
            }
        }

        internal static bool RequiresIsolation(AssetTypeValueField tree, CancellationToken token)
            => !ShaderSerializationSchema.TryRead(tree, out _) || HasNativeGrabPass(tree, token);

        private static bool HasNativeGrabPass(AssetTypeValueField tree, CancellationToken token)
        {
            foreach (var subshader in Items(Field(tree, "m_ParsedForm"), "m_SubShaders"))
            foreach (var pass in Items(subshader, "m_Passes"))
            {
                token.ThrowIfCancellationRequested();
                var type = Field(pass, "m_Type");
                if (type.Value == null || type.Value.ValueType != AssetValueType.Int32)
                    throw new InvalidDataException("Invalid serialized pass m_Type in preview safety inspection.");
                if (type.AsInt == 2) return true;
            }
            return false;
        }

        private static AssetTypeValueField Field(AssetTypeValueField parent, string name)
        {
            var field = parent[name];
            if (field == null || field.IsDummy)
                throw new InvalidDataException("Missing serialized field '" + name + "' in preview safety inspection.");
            return field;
        }

        private static List<AssetTypeValueField> Items(AssetTypeValueField parent, string name)
        {
            var field = Field(parent, name);
            var array = field.TemplateField.IsArray ? field : Field(field, "Array");
            if (!array.TemplateField.IsArray || array.Value == null || array.Value.ValueType != AssetValueType.Array)
                throw new InvalidDataException("Expected serialized array '" + name + "' in preview safety inspection.");
            return array.Children;
        }
    }
}
