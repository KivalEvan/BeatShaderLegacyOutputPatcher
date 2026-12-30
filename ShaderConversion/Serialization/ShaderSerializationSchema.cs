using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // A serialization shape is independent of the authoring Editor's patch version.
    // This descriptor certifies only table/keyword/capability representation, never native producers.
    /// <summary>Immutable description of a recognized embedded Shader storage shape.</summary>
    /// <remarks>Storage compatibility does not qualify shader arithmetic, native input producers, pass execution or runtime admission.</remarks>
    public sealed class ShaderSerializationSchema
    {
        private static readonly ShaderSerializationSchema EarlierGlobal = new ShaderSerializationSchema(8, false, false, false, 201609010);
        private static readonly ShaderSerializationSchema OlderGlobal = new ShaderSerializationSchema(8, false, false, false);
        private static readonly ShaderSerializationSchema Global = new ShaderSerializationSchema(8, false, true, false);
        private static readonly ShaderSerializationSchema Local = new ShaderSerializationSchema(12, true, true, false);
        private static readonly ShaderSerializationSchema Player = new ShaderSerializationSchema(12, false, true, true);
        private static readonly ShaderSerializationSchema StagePlayer = new ShaderSerializationSchema(12, false, true, true, stageKeywordMasks: true);
        private static readonly ShaderSerializationSchema RuntimeStagePlayer = new ShaderSerializationSchema(12, false, true, true, stageKeywordMasks: true, passCompilerPlatforms: false);
        [ThreadStatic] private static OwnedTemplateFingerprints ownedFingerprints;

        // Bundle conversion owns these templates and edits only the value trees.
        // Public inspection of caller-owned templates always fingerprints the current shape.
        internal static IDisposable ReuseOwnedTemplateFingerprints() => new OwnedTemplateFingerprints();

        private sealed class OwnedTemplateFingerprints : IDisposable
        {
            private readonly OwnedTemplateFingerprints previous;
            private readonly Dictionary<AssetTypeTemplateField, string> fingerprints = new Dictionary<AssetTypeTemplateField, string>();
            private int hits;

            internal OwnedTemplateFingerprints()
            {
                previous = ownedFingerprints;
                ownedFingerprints = this;
            }

            internal string Get(AssetTypeTemplateField template)
            {
                if (fingerprints.TryGetValue(template, out string fingerprint))
                {
                    hits++;
                    return fingerprint;
                }
                fingerprint = ComputeFingerprint(template);
                fingerprints.Add(template, fingerprint);
                return fingerprint;
            }

            public void Dispose()
            {
                ownedFingerprints = previous;
                ConversionMeasurements.Add("conversion.shader-template.fingerprints", fingerprints.Count);
                ConversionMeasurements.Add("conversion.shader-template.fingerprint-hits", hits);
            }
        }

        private readonly int originalEnvelope;
        private ShaderSerializationSchema(int entrySize, bool localKeywords, bool proceduralFlag, bool player, int envelope = 0,
            bool stageKeywordMasks = false, bool passCompilerPlatforms = true)
        {
            EntrySize = entrySize; HasLocalKeywordArrays = localKeywords; HasProceduralFlag = proceduralFlag;
            IsPlayer = player; originalEnvelope = envelope; HasStageKeywordMasks = stageKeywordMasks; HasPassCompilerPlatforms = player && passCompilerPlatforms;
        }

        /// <summary>Program-table entry width in bytes: eight or twelve.</summary>
        public int EntrySize { get; }
        /// <summary>True when each serialized subprogram stores separate global and local keyword-index arrays.</summary>
        public bool HasLocalKeywordArrays { get; }
        /// <summary>True when pass records declare the procedural-instancing capability Boolean.</summary>
        public bool HasProceduralFlag { get; }
        /// <summary>True for the player representation with separate program/parameter entries and keyword-name flags.</summary>
        public bool IsPlayer { get; }
        /// <summary>True when each stage, rather than the pass, owns its keyword-selection mask.</summary>
        public bool HasStageKeywordMasks { get; }
        /// <summary>True when pass records contain the compiler-platform list; separate from the root program platforms.</summary>
        public bool HasPassCompilerPlatforms { get; }

        /// <summary>Checks whether a serialized program-envelope identifier matches this storage family.</summary>
        /// <param name="envelope">The identifier read from the program's first four bytes.</param>
        /// <returns>True for a compatible identifier; this does not parse or validate the program.</returns>
        public bool SupportsEnvelope(int envelope)
            => originalEnvelope != 0 ? envelope == originalEnvelope : IsPlayer ? envelope == 202012090 : HasLocalKeywordArrays ? envelope == 201806140
                : envelope == 201708220 || envelope == 201802150;

        /// <summary>Recognizes an embedded Shader storage shape without using an Editor version string or changing the input.</summary>
        /// <param name="tree">Parsed Shader values and their complete embedded template; keep both stable during this call.</param>
        /// <param name="schema">Immutable descriptor on success, or null when the complete shape is unsupported.</param>
        /// <returns>True for a recognized shape; false for a valid but unknown shape.</returns>
        /// <exception cref="ArgumentNullException">The tree is null.</exception>
        /// <exception cref="InvalidDataException">Required storage fields or their values are malformed.</exception>
        /// <remarks>The descriptor retains no input references. Programs, bindings and keyword associations require their separate parsing and preservation checks.</remarks>
        public static bool TryRead(AssetTypeValueField tree, out ShaderSerializationSchema schema)
        {
            schema = null;
            try { schema = Read(tree); return true; }
            catch (UnsupportedShaderException) { return false; }
            catch (ShaderValidationException exception) { throw new InvalidDataException(exception.Message, exception); }
        }

        internal static ShaderSerializationSchema Read(AssetTypeValueField tree)
        {
            if (tree == null) throw new ArgumentNullException(nameof(tree));
            RequireValid(tree.TemplateField != null && tree.Children != null, "Malformed Shader tree or template");
            // Mandatory I/O fields are malformed when absent or numerically mistyped.
            // A valid but unknown complete shape remains an unsupported feature.
            Field(tree, "m_ParsedForm");
            Array(Field(tree, "platforms"));
            Array(Field(tree, "offsets"));
            Array(Field(tree, "compressedLengths"));
            Array(Field(tree, "decompressedLengths"));
            var blob = Field(Field(tree, "compressedBlob"), "Array");
            RequireValid(blob.TemplateField.IsArray && blob.Value?.ValueType == AssetValueType.ByteArray,
                "Invalid serialized shader program blob schema");
            return Recognize(tree.TemplateField) ?? throw new UnsupportedShaderException(
                "Unsupported complete Shader serialization shape; no Editor version is used to infer a layout");
        }

        internal static ShaderSerializationSchema Recognize(AssetTypeTemplateField template)
        {
            switch (Fingerprint(template))
            {
                case "b31e86088025717c0ab1ca33df6fe051d41a18af9b8bda33efaadb77db9a7b0a": return OlderGlobal;
                case "59c7182d5757c37aca28ac9cea0e0c1912d56ab25617bfe6036f5900ec8f79e9": return EarlierGlobal;
                case "b3a910d33090212dcf02fadb7994cd5e2fdeed3036a982d012853d8835f4c354": return Global;
                case "01d316248d360029b4348d363715f5df981c179a97beb6ef00bf0a1fd12adce4": return Local;
                case "d2e54c10adf8193f9a925f9871f6ce822fbb91d9b3b1947d4ee33916f6d3c9ff": return Player;
                case "7d21f72ecb99df36128e6fba7c59971b81077e99d4294540339b9f9ad025a977": return StagePlayer;
                case "75920139ee27717c99d26c7bd01dda77101d9aca5b98189598bca224ab0d8791": return RuntimeStagePlayer;
                default: return null;
            }
        }

        internal static IReadOnlyList<AssetTypeValueField> NonModifiableTextures(AssetTypeValueField tree)
        {
            var textures = tree["m_NonModifiableTextures"];
            if (!textures.IsDummy) return Array(textures).Children;
            RequireValid(!tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures"),
                "Declared nonmodifiable-texture metadata is absent");
            Require(Fingerprint(tree.TemplateField) == "b31e86088025717c0ab1ca33df6fe051d41a18af9b8bda33efaadb77db9a7b0a",
                "Absent nonmodifiable-texture metadata has no supported older shape");
            return System.Array.Empty<AssetTypeValueField>();
        }

        // Embedded SM5 capability masks. Stage presence, selectors, resource
        // layouts and compiled reads are validated independently by the caller.
        internal static bool IsKnownSm5Requirements(long requirements)
            => requirements == 1052651 || requirements == 1101803;

        internal static bool IsProgramStageEmpty(AssetTypeValueField pass, string stageName)
        {
            var stage = pass[stageName];
            if (!stage.IsDummy) return Items(stage, "m_SubPrograms").Count == 0;
            RequireValid(!pass.TemplateField.Children.Any(field => field.Name == stageName),
                "Declared program-stage metadata is absent: " + stageName);
            return true;
        }

        internal static bool ProceduralInstancing(AssetTypeValueField pass)
        {
            var flag = pass["m_HasProceduralInstancingVariant"];
            if (flag.IsDummy)
            {
                RequireValid(!pass.TemplateField.Children.Any(c => c.Name == "m_HasProceduralInstancingVariant"),
                    "Declared procedural-instancing capability value is absent");
                var shape = Fingerprint(pass.TemplateField);
                Require(shape == "d7ff56c46234f2557d284d2a0a38f629174b626bfcde35c27110b2d47f405b55"
                    || shape == "3358b4f66832e803eaf5929a8f63a903d262d1ed7b72fdbccae6519cbfdf3632",
                    "Absent procedural-instancing capability has no supported older pass shape");
                return false;
            }
            RequireValid(flag.TemplateField.ValueType == AssetValueType.Bool && flag.Value?.ValueType == AssetValueType.Bool,
                "Invalid procedural-instancing capability metadata");
            return flag.AsBool;
        }

        internal static IReadOnlyList<AssetTypeValueField> ConstantBufferStructures(AssetTypeValueField buffer)
        {
            var structures = buffer["m_StructParams"];
            if (!structures.IsDummy) return Array(structures).Children;
            RequireValid(!buffer.TemplateField.Children.Any(field => field.Name == "m_StructParams"),
                "Declared constant-buffer structure metadata is absent");
            Require(Fingerprint(buffer.TemplateField) == "81289e98fdbda73a84c68f729285985535db13b1f4a39e9815c34452e5969eab",
                "Absent constant-buffer structure metadata has no supported older shape");
            return System.Array.Empty<AssetTypeValueField>();
        }

        internal static bool MultisampledTexture(AssetTypeValueField texture)
        {
            var flag = texture["m_MultiSampled"];
            if (!flag.IsDummy)
            {
                RequireValid(flag.TemplateField.ValueType == AssetValueType.Bool && flag.Value?.ValueType == AssetValueType.Bool,
                    "Invalid multisampled-texture metadata");
                return flag.AsBool;
            }
            RequireValid(!texture.TemplateField.Children.Any(field => field.Name == "m_MultiSampled"),
                "Declared multisampled-texture metadata is absent");
            Require(Fingerprint(texture.TemplateField) == "7d441d96f7e2da70d19a7d6cc2bd05928b394f385ece0c73e709e140fc0f03f6",
                "Absent multisampled-texture metadata has no supported older shape");
            return false;
        }

        // Includes every field's type, numeric representation, nesting and alignment.
        // Unknown shapes are not normalized by dropping fields or changing templates.
        private static string Fingerprint(AssetTypeTemplateField root)
            => root != null && ownedFingerprints != null ? ownedFingerprints.Get(root) : ComputeFingerprint(root);

        private static string ComputeFingerprint(AssetTypeTemplateField root)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                void Write(AssetTypeTemplateField field)
                {
                    RequireValid(field != null && field.Type != null && field.Name != null && field.Children != null,
                        "Malformed Shader template field");
                    writer.Write(field.Type); writer.Write(field.Name); writer.Write((int)field.ValueType);
                    writer.Write(field.IsArray); writer.Write(field.IsAligned); writer.Write(field.Children.Count);
                    foreach (var child in field.Children) Write(child);
                }
                Write(root); writer.Flush();
                using (var hash = SHA256.Create())
                    return BitConverter.ToString(hash.ComputeHash(stream.GetBuffer(), 0, checked((int)stream.Length))).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
