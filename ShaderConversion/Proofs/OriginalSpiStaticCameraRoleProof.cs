using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Complete original-SPI replay with a separate static-only compatibility execution projection.</summary>
    /// <remarks>Every source program, source record and report obligation remains retained. The private projection removes
    /// appended object-instancing records from execution selection. It records omitted auxiliary roles separately.
    /// An ordered ForwardBase family can omit ForwardAdd and ShadowCaster on its private copy only.
    /// Imported target semantics still require native qualification; no original instance producer or runtime admission is supplied.</remarks>
    public sealed class OriginalSpiStaticCameraRoleProof
    {
        private readonly AssetTypeValueField projected;
        private readonly Pass[] passes;
        internal bool ExposesSceneCube { get; private set; }
        private OriginalSpiStaticCameraRoleProof(AssetTypeValueField execution, ShaderConversionReport report,
            string sourceHash, string executionHash, Pass[] passes, string[] objectSelectors, int occurrences)
        {
            projected = execution; Report = report; SourceShaderSha256 = sourceHash;
            PrivateShaderSha256 = executionHash; this.passes = passes;
            ObjectSelectors = System.Array.AsReadOnly(objectSelectors); OccurrenceCount = occurrences;
            HeldRequirements = System.Array.AsReadOnly(report.RuntimeRequirements.ToArray());
        }
        /// <summary>Complete conversion report used to replay the original SPI source.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>SHA-256 of the complete converted source Shader serialized in little-endian order.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the projected static camera Shader serialized in little-endian order.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Original-SPI execution evidence for a projection with a single camera pass.</summary>
        /// <exception cref="InvalidOperationException">The projection contains more than one camera pass.</exception>
        public OriginalSpiCameraPreviewProof ExecutionProof => passes.Single().Proof;
        /// <summary>Object-instancing keyword names excluded from static execution, sorted ordinally.</summary>
        public IReadOnlyList<string> ObjectSelectors { get; }
        /// <summary>Total number of retained appended stage records across the selected camera passes.</summary>
        public int OccurrenceCount { get; }
        /// <summary>Authored pass name for a projection with a single camera pass.</summary>
        /// <exception cref="InvalidOperationException">The projection contains more than one camera pass.</exception>
        public string SourcePassName => passes.Single().Name;
        /// <summary>Stored LightMode key spelling for a single camera pass, or the canonical spelling when the tag was absent.</summary>
        /// <exception cref="InvalidOperationException">The projection contains more than one camera pass.</exception>
        public string SourceLightModeTagName => passes.Single().ModeTag;
        /// <summary>Stored LightMode value for a single camera pass. An originally absent tag has an empty value.</summary>
        /// <exception cref="InvalidOperationException">The projection contains more than one camera pass.</exception>
        public string SourceLightMode => passes.Single().Mode;
        /// <summary>Zero-based source pass index for a projection with a single camera pass.</summary>
        /// <exception cref="InvalidOperationException">The projection contains more than one camera pass.</exception>
        public int SourcePassIndex => ExecutionProof.SourcePassIndex;
        /// <summary>Total pass count in the original source subshader, including passes outside the projection.</summary>
        public int SourcePassCount => passes[0].Proof.SourcePassCount;
        /// <summary>Retained shadow references and inert additive passes omitted from the private color projection.</summary>
        public IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses => passes[0].Proof.OmittedPasses;
        /// <summary>Complete runtime requirements from the source report, retained as outstanding evidence.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements { get; }
        /// <summary>Always false. Native draw and input delivery require their own qualification.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns an independent mutable copy of the projected static camera Shader.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.Clone();
        internal Pass PassAt(int execution) => passes[execution];

        internal sealed class Pass
        {
            internal readonly OriginalSpiCameraPreviewProof Proof;
            internal readonly string Name, ModeTag, Mode;
            internal Pass(OriginalSpiCameraPreviewProof proof, string name, string modeTag, string mode)
            { Proof = proof; Name = name; ModeTag = modeTag; Mode = mode; }
        }

        /// <summary>Authenticates a complete original-SPI source and constructs its separate static camera projection.</summary>
        /// <param name="source">Complete converted Shader type tree to authenticate.</param>
        /// <param name="report">Original conversion report for the supplied tree.</param>
        /// <param name="version">Unity version stored with the original serialized Shader.</param>
        /// <param name="bigEndian">Whether the source uses big-endian metadata. The route requires little-endian metadata.</param>
        /// <exception cref="NotSupportedException">The source uses an unsupported byte order, stage, layout or role.</exception>
        /// <exception cref="System.IO.InvalidDataException">The source fails preservation validation.</exception>
        public static OriginalSpiStaticCameraRoleProof Create(AssetTypeValueField source, ShaderConversionReport report,
            string version, bool bigEndian)
        {
            return Create(source, report, version, bigEndian, false);
        }

        internal static OriginalSpiStaticCameraRoleProof Create(AssetTypeValueField source, ShaderConversionReport report,
            string version, bool bigEndian, bool exposeDepth, bool allowUnlitColorProjection = false, bool allowSceneCube = false)
        {
            try { return CreateCore(source, report, version, bigEndian, exposeDepth, allowUnlitColorProjection, allowSceneCube); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }
        private static OriginalSpiStaticCameraRoleProof CreateCore(AssetTypeValueField source, ShaderConversionReport report,
            string version, bool bigEndian, bool exposeDepth, bool allowUnlitColorProjection, bool allowSceneCube)
        {
            if (source == null || report == null || version == null) throw new ArgumentNullException();
            Require(!bigEndian, "Original-SPI static camera execution requires little-endian source metadata");
            var complete = OriginalSpiCameraPreviewProof.CreateStaticCameraSources(source, report, version, allowUnlitColorProjection);
            string sourceHash = Hash(source.WriteToByteArray(false));
            var execution = source.Clone(); var parsed = Field(execution, "m_ParsedForm");
            var sub = Items(parsed, "m_SubShaders").Single();
            var sourcePasses = Items(sub, "m_Passes");
            var selected = new List<AssetTypeValueField>(complete.Length);
            var selectors = new HashSet<string>(StringComparer.Ordinal);
            var sources = report.RuntimeRequirements.Where(requirement => requirement.OriginalSpiSource != null)
                .Select(requirement => requirement.OriginalSpiSource).ToArray();
            // A mixed layout needs all original records to check platform-local indices.
            // Read it before the private projection removes unused passes and variants.
            const string cube = "unity_SpecCube0";
            var cubeLayout = allowSceneCube && complete.Length == 1
                && HasFragmentTexture(sourcePasses[complete[0].SourcePassIndex], cube, 4)
                ? ShaderProgramLayout.Read(execution, ShaderSerializationSchema.Read(execution).EntrySize, version, true)
                : null;
            var roles = new Pass[complete.Length];
            int occurrences = 0;
            for (int index = 0; index < complete.Length; index++)
            {
                var pass = sourcePasses[complete[index].SourcePassIndex];
                roles[index] = PreparePass(pass, complete[index], report, sources, selectors, ref occurrences,
                    exposeDepth && complete.Length == 1 ? execution : null, version);
                selected.Add(pass);
            }
            string name = "Hidden/ShaderConversion/OriginalSpiStaticCamera/" + sourceHash;
            Field(execution, "m_Name").AsString = Field(parsed, "m_Name").AsString = name;
            ReplaceArray(Array(Field(sub, "m_Passes")), selected);
            // DrawRenderer has no per-draw property block argument. Only the
            // private projection may declare this input, before sealing its hash.
            if (exposeDepth && selected.Count == 1 && HasFragmentTexture(selected[0], "_CameraDepthTexture", 5))
            {
                var properties = Array(Field(Field(parsed, "m_PropInfo"), "m_Props"));
                if (!properties.Children.Any(property => Text(property, "m_Name") == "_CameraDepthTexture"))
                    ReplaceArray(properties, properties.Children.Concat(new[] { CreateDepthProperty(properties) }).ToList());
            }
            bool exposeCube = false;
            if (cubeLayout != null)
            {
                var properties = Array(Field(Field(parsed, "m_PropInfo"), "m_Props"));
                if (!properties.Children.Any(property => Text(property, "m_Name") == cube || Text(property, "m_Name") == SceneCubeAlias)
                    && TryAliasSceneCube(cubeLayout, selected[0], report, cube))
                {
                    ReplaceArray(properties, properties.Children.Concat(new[] { CreateTextureProperty(properties, SceneCubeAlias, 4) }).ToList());
                    exposeCube = true;
                }
            }
            string executionHash = Hash(execution.WriteToByteArray(false));
            for (int index = 0; index < roles.Length; index++)
            {
                var role = roles[index];
                roles[index] = new Pass(role.Proof.ForStaticExecution(sourceHash, executionHash, report), role.Name, role.ModeTag, role.Mode);
            }
            return new OriginalSpiStaticCameraRoleProof(execution, report, sourceHash, executionHash, roles,
                selectors.OrderBy(key => key, StringComparer.Ordinal).ToArray(), occurrences) { ExposesSceneCube = exposeCube };
        }

        internal const string SceneCubeAlias = "_ShaderConversion_StaticSceneCube";
        // A material set on Unity's built-in slot can read back correctly on the CPU
        // yet still sample Unity's per-renderer value. Give only the private copies
        // a material-owned name and leave the source prefix and DXBC untouched.
        private static bool TryAliasSceneCube(ShaderProgramLayout layout, AssetTypeValueField pass,
            ShaderConversionReport report, string source)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
            if (names.ContainsValue(SceneCubeAlias)) return false;
            var records = layout.TargetRecords(pass, "progFragment")
                .Where(record => Number(record, "m_BlobIndex") >= report.OriginalProgramCount).ToArray();
            bool used = false;
            foreach (var record in records)
            {
                var textures = Items(record, "m_TextureParams");
                if (textures.Count == 0) continue;
                if (textures.Count != 1 || names[Number(textures[0], "m_NameIndex")] != source
                    || Number(textures[0], "m_Dim") != 4 || ShaderSerializationSchema.MultisampledTexture(textures[0])) return false;
                used = true;
            }
            if (!used) return false;
            int alias = checked((int)names.Keys.Max() + 1);
            AppendPair(Array(Field(pass, "m_NameIndices")), SceneCubeAlias, alias);
            names.Add(alias, SceneCubeAlias);
            var programs = layout.TargetPrograms.ToArray();
            var touched = new HashSet<int>();
            foreach (var record in records)
            {
                int index = checked((int)Number(record, "m_BlobIndex"));
                var textures = Items(record, "m_TextureParams");
                if (textures.Count == 0) continue;
                var program = UnityProgram.Parse(programs[index]);
                if (touched.Add(index))
                {
                    program.Bindings = UnityBindings.RewriteTextureAlias(program, record, key => names[key], null,
                        source, SceneCubeAlias, checked((int)Number(textures[0], "m_Index")));
                    programs[index] = program.Encode();
                }
                SetNumber(Field(textures[0], "m_NameIndex"), alias);
                UnityBindings.Validate(program, record, key => names[key]);
            }
            layout.Write(programs);
            return true;
        }

        private static bool HasFragmentTexture(AssetTypeValueField pass, string property, int dimension)
        {
            foreach (var pair in Items(pass, "m_NameIndices"))
            {
                if (Text(pair, "first") != property) continue;
                long name = Number(pair, "second");
                foreach (var record in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                    foreach (var texture in Items(record, "m_TextureParams"))
                        if (Number(texture, "m_NameIndex") == name && Number(texture, "m_Dim") == dimension) return true;
            }
            return false;
        }

        internal static AssetTypeValueField CreateDepthProperty(AssetTypeValueField array)
            => CreateTextureProperty(array, "_CameraDepthTexture", 5);

        private static AssetTypeValueField CreateTextureProperty(AssetTypeValueField array, string name, int dimension)
        {
            Require(!array.Children.Any(property => Text(property, "m_Name") == name),
                "A scene texture cannot replace an authored Shader property.");
            var result = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
            Require(result.Children.Select(field => field.FieldName).SequenceEqual(new[] {
                "m_Name", "m_Description", "m_Attributes", "m_Type", "m_Flags", "m_DefValue[0]", "m_DefValue[1]", "m_DefValue[2]", "m_DefValue[3]", "m_DefTexture"
            }), "Unsupported scene texture property schema.");
            Field(result, "m_Name").AsString = name;
            Field(result, "m_Description").AsString = name;
            Field(result, "m_Type").AsInt = 4;
            Field(result, "m_Flags").AsUInt = 1;
            var texture = Field(result, "m_DefTexture");
            Require(texture.Children.Select(field => field.FieldName).SequenceEqual(new[] { "m_DefaultName", "m_TexDim" }),
                "Unsupported scene texture schema.");
            Field(texture, "m_DefaultName").AsString = "";
            Field(texture, "m_TexDim").AsInt = dimension;
            return result;
        }

        private static Pass PreparePass(AssetTypeValueField pass, OriginalSpiCameraPreviewProof complete, ShaderConversionReport report,
            OriginalSpiSourceData[] sources, HashSet<string> selectors, ref int occurrences,
            AssetTypeValueField depthExecution, string version)
        {
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string[] Keys(AssetTypeValueField record) => record.Children.Where(field => field.FieldName == "m_KeywordIndices"
                || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices")
                .SelectMany(field => Items(record, field.FieldName)).Select(key => names[Number(key)]).ToArray();
            var all = new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Field(pass, stage), "m_SubPrograms")).ToArray();
            selectors.UnionWith(all.SelectMany(Keys).Where(IsObjectSelector));
            var selected = new Dictionary<int, AssetTypeValueField[]>();
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            {
                var records = Array(Field(Field(pass, stage.Item1), "m_SubPrograms"));
                var added = records.Children.Where(record => Keys(record).Contains("ASSET_PIPELINE_COMPATIBILITY")).ToArray();
                Require(added.All(record => Keys(record).Contains("STEREO_INSTANCING_ON")), "Original-SPI execution has an unexpected marked source mode");
                var kept = added.Where(record => !Keys(record).Any(IsObjectSelector)).ToArray();
                Require(kept.Length > 0, "Original-SPI execution requires complete static vertex and fragment cohorts");
                selected.Add(stage.Item2, kept);
                ReplaceArray(records, records.Children.Where(record => !Keys(record).Contains("ASSET_PIPELINE_COMPATIBILITY")
                    || !Keys(record).Any(IsObjectSelector)).ToList());
            }
            if (depthExecution != null)
                complete = complete.ProjectStaticDepth(depthExecution, version, selected[1], selected[0], sources, index => names[index]);
            var paired = new HashSet<AssetTypeValueField>();
            foreach (var vertex in selected[1])
            foreach (var fragment in selected[0])
            {
                int vertexIndex = checked((int)Number(vertex, "m_BlobIndex"));
                int fragmentIndex = checked((int)Number(fragment, "m_BlobIndex"));
                var vertexSource = sources[vertexIndex - report.OriginalProgramCount];
                var fragmentSource = sources[fragmentIndex - report.OriginalProgramCount];
                if (!vertexSource.LinkedOriginalProgramIndices.Contains(fragmentSource.OriginalProgramIndex)
                    || !fragmentSource.LinkedOriginalProgramIndices.Contains(vertexSource.OriginalProgramIndex)) continue;
                complete.ValidateSelection(new[] { vertexIndex, fragmentIndex });
                paired.Add(vertex); paired.Add(fragment);
            }
            Require(selected.Values.SelectMany(records => records).All(paired.Contains), "Original-SPI static execution has an unlinked or unsupported source cohort");
            var tags = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags");
            var modes = tags.Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(modes.Length <= 1, "Original-SPI static camera has ambiguous pass routing");
            string tagName = modes.Length == 0 ? "LightMode" : Text(modes[0], "first");
            string mode = modes.Length == 0 ? "" : Text(modes[0], "second");
            Require(OriginalSpiCameraPreviewProof.IsOrdinaryCameraMode(mode), "Original-SPI static execution requires an ordinary camera role");
            if (modes.Length == 0) AppendPair(Array(Field(Field(Field(pass, "m_State"), "m_Tags"), "tags")), tagName, mode);
            occurrences += selected.Values.Sum(records => records.Length);
            return new Pass(complete, Text(Field(pass, "m_State"), "m_Name"), tagName, mode);
        }
        private static bool IsObjectSelector(string key) => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON";
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
