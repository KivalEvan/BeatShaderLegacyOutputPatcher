using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using static ShaderConversion.Unity.PreviewCameraCaptureArtifact;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    /// <summary>Exact ordinary body-pass projection with reserved LightMode tags and, when proved, a private input property.</summary>
    /// <remarks>Program envelopes, properties, states, dependencies and fallback are preserved.
    /// The ordinary view may exclude paired stereo-cubemap selectors from its private pass only.
    /// This is no input producer or renderer admission. The owning prepared archive retains the original Shader and report.</remarks>
    public sealed class PreparedOrdinaryCameraShader
    {
        /// <summary>Private LightMode tag for the ordinary camera body renderer list.</summary>
        public const string ColorPassTag = "SCOrdinaryCameraColor";
        internal const string ShellPassTag = "SCOrdinaryCameraShell";
        internal bool DrawShell { get; }
        internal const string CubemapKeyword = "STEREO_CUBEMAP_RENDER_ON";
        internal bool ExcludesCubemap { get; }
        internal RetainedObjectInstancingSelectionData NonInstancedDraw { get; }
        internal int PassCount => DrawShell || OmittedOutline != null ? 2 : 1;
        /// <summary>Original conversion report shared by the source Shader catalog and the private projection.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Signed PathID of the private Shader in the source Shader's serialized member.</summary>
        public long PrivateShaderPathId { get; }
        /// <summary>Serialized private Shader name used for native metadata validation.</summary>
        public string PrivateShaderName { get; }
        /// <summary>SHA-256 of the serialized source Shader payload used by the projection.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>SHA-256 of the serialized private Shader payload.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Exact source tag key spelling, with LightMode used for an untagged pass.</summary>
        public string SourceLightModeTagName { get; }
        /// <summary>Authored LightMode value of the original pass.</summary>
        public string SourceLightMode { get; }
        /// <summary>Authored fallback declaration retained in this projection.</summary>
        public string SourceFallbackName { get; }
        /// <summary>The retained but unscheduled outline, if this execution projection omits one.</summary>
        public CameraAuxiliaryPassOmission OmittedOutline { get; }
        /// <summary>The same-member Shader that independently supplies the exact body pass on its own.</summary>
        public long? PrimaryWitnessShaderPathId { get; }
        internal ShaderConversionReport ActiveReport { get; }
        internal PreviewNamedGlobalTexturePropertyReceipt OptionalAudio { get; }
        /// <summary>Whether the report requires the execution Material to select the compatibility keyword.</summary>
        public bool RequiresCompatibilityKeyword { get; }
        /// <summary>SHA-256 digests of the verified shader program envelopes.</summary>
        public IReadOnlyList<string> ProgramEnvelopeSha256 { get; }
        /// <summary>Private LightMode tag for the projected color pass.</summary>
        public string LightMode => ColorPassTag;
        /// <summary>Always true. The projection retains the stored program envelopes while selecting its private pass.</summary>
        public bool AllProgramsPreserved => true;

        private PreparedOrdinaryCameraShader(OriginalPrivateShaderProjection projection, ShaderConversionReport report,
            string sourceTagKey, string sourceTag, string fallback, string[] programHashes, string outlineHash,
            string outlineTagKey, string outlineTag, ShaderConversionReport primaryWitness, PreviewNamedGlobalTexturePropertyReceipt optionalAudio, bool drawShell,
            RetainedObjectInstancingSelectionData selection, ShaderConversionReport view)
        {
            Report = report; PrivateShaderPathId = projection.PrivateId;
            PrivateShaderName = Get(projection.PrivateTree, "m_Name").AsString;
            SourceShaderSha256 = projection.SourceSha256;
            PrivateShaderSha256 = projection.PrivateSha256;
            SourceLightModeTagName = sourceTagKey; SourceLightMode = sourceTag; SourceFallbackName = fallback;
            RequiresCompatibilityKeyword = report.RuntimeRequirements.Any(requirement => requirement.Kind == "MaterialKeyword");
            ProgramEnvelopeSha256 = Array.AsReadOnly(programHashes);
            if (outlineHash != null)
                OmittedOutline = new CameraAuxiliaryPassOmission(report, SourceShaderSha256, 1, outlineTag, outlineHash,
                    CameraAuxiliaryPassKind.DecorativeOutline, outlineTagKey);
            PrimaryWitnessShaderPathId = primaryWitness?.ShaderPathId;
            ActiveReport = primaryWitness ?? view ?? report;
            ExcludesCubemap = view != null;
            OptionalAudio = optionalAudio;
            DrawShell = drawShell;
            NonInstancedDraw = selection;
        }

        internal static PreparedOrdinaryCameraShader Create(PreparationArchive current, ShaderConversionReport report, out PreparationArchive output,
            OriginalPrivateShaderProjection.ArchiveWorkspace workspace, OriginalPrivateShaderProjection.ArchiveBatch batch,
            IReadOnlyList<ShaderConversionReport> catalogReports, PreviewNamedGlobalTexturePropertyReceipt optionalAudio = null,
            ServiceFreeStaticShaderProof native = null)
        {
            if (native != null)
            {
                native.ValidateReport(report);
                Require(report.NativeUrpCamera != null && optionalAudio == null, "A private native color pass needs its exact URP camera proof.");
            }
            else if (report.RuntimeRequirements.Count == 0 && report.RuntimeBufferPlans.Count == 0)
                throw new NotSupportedException("The report has no ordinary camera service requiring a private color route.");
            bool scheduledPair = OwnedUnlitMultipass.IsScheduled(report);
            if (OwnedShaderSelection.IsRequired(report) || scheduledPair && catalogReports == null)
                throw new NotSupportedException("The ordinary projection does not replace another selection or scheduling owner.");
            var selection = report.RuntimeRequirements.FirstOrDefault(r => r.ObjectInstancingSelection != null)?.ObjectInstancingSelection;
            if (selection != null)
                Require(!scheduledPair && optionalAudio == null && report.StructuralStageOccurrences != null
                    && report.RuntimeRequirements.All(r => r.Kind == "ConstantBuffer" || r.Kind == "PassRouting"
                        || r.Kind == "MaterialKeyword" || r.Kind == "RetainedObjectInstancingSelection")
                    && report.RuntimeRequirements.Any(r => r.Kind == "MaterialKeyword"),
                    "Retained instance variants require the sole ordinary camera pass and marker.");
            ShaderConversionReport view = null;
            bool cubemap = report.RuntimeRequirements.Any(r => r.Kind == "StereoCubemapCamera");
            if (cubemap && (scheduledPair || selection != null || optionalAudio != null || report.StructuralStageOccurrences == null))
                throw new NotSupportedException("Cubemap separation requires an ordinary structural camera pass.");
            if (scheduledPair)
            {
                if (optionalAudio != null) throw new NotSupportedException("Optional AudioLink requires the complete sole ordinary camera pass.");
                OrdinaryOutlineCompanion.RequireClosedReport(report);
            }
            else if (!cubemap && !SupportContract.ValidateReports(new[] { report }, out var reason, ordinaryAudioPreflight: optionalAudio, ordinaryInstancingPreflight: selection))
                throw new NotSupportedException("Ordinary metadata preflight: " + reason);
            bool drawShell = false;
            string sourceTagKey = null, sourceTag = null, fallback = null, outlineHash = null;
            string outlineTagKey = null, outlineTag = null;
            ShaderConversionReport primaryWitness = null;
            string[] hashes = null;
            var projection = scheduledPair || optionalAudio != null
                ? OriginalPrivateShaderProjection.Create(current, report, Project, workspace, batch)
                : OriginalPrivateShaderProjection.Create(current, report, (source, version, bigEndian) => Project(source, version, bigEndian, null), workspace, batch);
            output = projection.Archive;
            return new PreparedOrdinaryCameraShader(projection, report, sourceTagKey, sourceTag, fallback, hashes, outlineHash,
                outlineTagKey, outlineTag, primaryWitness, optionalAudio, drawShell, selection, view);

            AssetTypeValueField Project(AssetTypeValueField source, string version, bool bigEndian, Func<long, AssetTypeValueField> readSibling)
            {
                var form = Get(source, "m_ParsedForm");
                Require(Get(form, "m_Name").AsString == report.ShaderName, "Ordinary source name differs from its exact report.");
                var subs = Items(form, "m_SubShaders");
                Require(subs.Count == (native != null ? 2 : 1) && Items(subs[0], "m_Passes").Count == (scheduledPair ? 2 : 1),
                    "Ordinary projection requires the expected complete subshader and pass layout.");
                var allPasses = Items(subs[0], "m_Passes");
                var pass = allPasses[0];
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6
                    && Items(Get(pass, "progVertex"), "m_SubPrograms").Count != 0
                    && Items(Get(pass, "progFragment"), "m_SubPrograms").Count != 0
                    && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Get(pass, stage), "m_SubPrograms").Count == 0),
                    "Ordinary projection requires the complete sole ordinary vertex/fragment pass.");
                var tags = Items(Get(Get(pass, "m_State"), "m_Tags"), "tags");
                int modeIndex = PrivateColorPass.ReadMode(tags, out sourceTagKey, out sourceTag,
                    "Ordinary source has ambiguous LightMode declarations.", "Ordinary source pass has another scheduling role.");
                fallback = Get(form, "m_FallbackName").AsString;
                if (!ShaderSerializationSchema.TryRead(source, out var schema) || schema.IsPlayer)
                    throw new NotSupportedException("Ordinary projection requires its recognized embedded program metadata schema.");
                var programs = ShaderMetadataAccess.ReadLayout(source, schema.EntrySize, version, true, false).TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount && programs.Length != 0,
                    "Ordinary source program table differs from its complete report.");
                if (selection != null || cubemap)
                {
                    // Authenticate the complete stage records and their buffer usage
                    // before narrowing dispatch on the private pass.
                    Require(!bigEndian && !ShaderSerializationSchema.ProceduralInstancing(pass),
                        "Ordinary camera selection cannot dispatch procedural instancing.");
                    CurrentUrpForwardAdapterProof.VerifyStructuralReplay(source, report, version, programs);
                }
                drawShell = scheduledPair && OrdinaryOutlineCompanion.CanDrawShell(form, allPasses, report);
                if (scheduledPair && !drawShell)
                {
                    var outline = OrdinaryOutlineCompanion.RequireOutline(source, bigEndian);
                    OrdinaryOutlineCompanion.RequireOutlinePrograms(outline, programs);
                    primaryWitness = OrdinaryOutlineCompanion.Find(source, report, version, programs, readSibling, catalogReports);
                    outlineHash = Hash(outline.WriteToByteArray(bigEndian));
                }
                hashes = programs.Select(Hash).ToArray();
                var sourceBytes = source.WriteToByteArray(bigEndian);
                string sourceHash = Hash(sourceBytes);
                if (native != null) Require(native.ShaderSha256 == sourceHash, "Native overlay Shader changed after verification.");
                var result = source.Clone(); var privateForm = Get(result, "m_ParsedForm");
                if (optionalAudio != null)
                {
                    RestoreAudioProperties(privateForm, report, optionalAudio, sourceHash, readSibling, bigEndian);
                    if (optionalAudio.SavedGlow != null) AppendSavedGlow(privateForm);
                }
                string name = "Hidden/ShaderConversion/OrdinaryCamera/" + sourceHash;
                Get(result, "m_Name").AsString = name; Get(privateForm, "m_Name").AsString = name;
                var privatePasses = Items(Items(privateForm, "m_SubShaders")[0], "m_Passes");
                var privatePass = privatePasses[0];
                var privateTagsField = Get(Get(Get(privatePass, "m_State"), "m_Tags"), "tags");
                var privateTags = Items(Get(Get(privatePass, "m_State"), "m_Tags"), "tags");
                if (modeIndex < 0) PrivateColorPass.AppendTag(privateTagsField, "LightMode", ColorPassTag, "Ordinary pass");
                else Get(privateTags[modeIndex], "second").AsString = ColorPassTag;
                Require(privateTags.Count == tags.Count + (modeIndex < 0 ? 1 : 0), "Ordinary projection changed the pass tag count.");
                for (int index = 0; index < tags.Count; index++)
                {
                    var expected = tags[index].Clone();
                    if (Get(expected, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)) Get(expected, "second").AsString = ColorPassTag;
                    Require(expected.WriteToByteArray(bigEndian).SequenceEqual(privateTags[index].WriteToByteArray(bigEndian)),
                        "Ordinary projection changed another tag, tag key or tag order.");
                }
                if (modeIndex < 0)
                    Require(Get(privateTags.Last(), "first").AsString == "LightMode" && Get(privateTags.Last(), "second").AsString == ColorPassTag,
                        "Ordinary projection did not append its exact sole reserved LightMode.");
                if (drawShell)
                    PrivateColorPass.AppendTag(Get(Get(Get(privatePasses[1], "m_State"), "m_Tags"), "tags"), "LightMode", ShellPassTag, "Ordinary shell");
                else if (scheduledPair)
                {
                    var outlineTags = Get(Get(Get(privatePasses[1], "m_State"), "m_Tags"), "tags");
                    var mode = Items(Get(Get(privatePasses[1], "m_State"), "m_Tags"), "tags")
                        .SingleOrDefault(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                    outlineTagKey = mode == null ? "LightMode" : Get(mode, "first").AsString;
                    outlineTag = mode == null ? "" : Get(mode, "second").AsString;
                    if (mode == null) PrivateColorPass.AppendTag(outlineTags, outlineTagKey, OrdinaryOutlineCompanion.HoldTag, "Ordinary pass");
                    else Get(mode, "second").AsString = OrdinaryOutlineCompanion.HoldTag;
                }
                Require(PrivateColorPass.MatchesColorSource(source, result, sourceBytes, bigEndian, optionalAudio != null),
                    "Ordinary projection changed data outside its names, reserved LightMode tags and proved private texture property.");
                if (cubemap)
                {
                    if (schema.EntrySize != 8 || !string.IsNullOrEmpty(fallback) && !fallback.Equals("off", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("Ordinary cubemap projection requires the global-keyword schema without fallback.");
                    view = SelectOrdinaryView(privatePass, report);
                    if (!SupportContract.ValidateReports(new[] { view }, out var failure))
                        throw new NotSupportedException("Ordinary view inputs: " + failure);
                }
                var privatePrograms = ShaderMetadataAccess.ReadLayout(result, schema.EntrySize, version, true, false).TargetPrograms;
                Require(PrivateColorPass.SamePrograms(privatePrograms, programs),
                    "Ordinary projection changed a program envelope or DXBC payload.");
                return result;
            }

            void AppendSavedGlow(AssetTypeValueField form)
            {
                var properties = Get(Get(form, "m_PropInfo"), "m_Props");
                var array = properties.TemplateField.IsArray ? properties : Get(properties, "Array");
                Require(!array.Children.Any(value => Get(value, "m_Name").AsString == OrdinarySavedGlow.Name),
                    "Saved glow cannot replace an authored Shader property.");
                var value = ValueBuilder.DefaultValueFieldFromArrayTemplate(array.TemplateField);
                Get(value, "m_Name").AsString = OrdinarySavedGlow.Name;
                Get(value, "m_Description").AsString = OrdinarySavedGlow.Name;
                Get(value, "m_Type").AsInt = 2;
                Get(value, "m_Flags").AsUInt = 1;
                Get(Get(value, "m_DefTexture"), "m_TexDim").AsInt = 1;
                array.Children.Add(value);
                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(array.Children.Count));
            }
        }

        // Stereo-cubemap rendering is a separate camera mode. Remove only its
        // selectors from the private copy. Never guess a stereo separation or
        // suppress an input still required by a selectable ordinary program.
        private static ShaderConversionReport SelectOrdinaryView(AssetTypeValueField pass, ShaderConversionReport report)
        {
            int cube = -1;
            foreach (var name in Items(pass, "m_NameIndices"))
                if (Get(name, "first").AsString == CubemapKeyword) cube = Number(name, "second");
            if (cube < 0) throw new NotSupportedException("Missing stereo cubemap selector.");
            var held = new HashSet<string>(StringComparer.Ordinal);
            foreach (var requirement in report.RuntimeRequirements)
                if (requirement.Kind == "StereoCubemapCamera") held.Add(requirement.BindingName);
            var stages = report.StructuralStageOccurrences.Stages;
            int covered = 0;
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var field = Get(Get(pass, stage), "m_SubPrograms");
                var array = field.TemplateField.IsArray ? field : Get(field, "Array");
                var keep = new List<AssetTypeValueField>();
                var ordinary = new HashSet<(int, int, string)>();
                var excluded = new HashSet<(int, int, string)>();
                var selectors = new List<int>();
                foreach (var record in array.Children)
                {
                    var keywords = Items(record, "m_KeywordIndices");
                    bool isCube = false;
                    selectors.Clear();
                    foreach (var keyword in keywords)
                    {
                        if (keyword.AsInt == cube) isCube = true;
                        else selectors.Add(keyword.AsInt);
                    }
                    selectors.Sort();
                    var key = (Number(record, "m_GpuProgramType"), Number(record, "m_ShaderHardwareTier"), string.Join(",", selectors));
                    if (!(isCube ? excluded : ordinary).Add(key))
                        throw new NotSupportedException("Ambiguous ordinary/cubemap selection.");
                    int index = Number(record, "m_BlobIndex") - report.OriginalProgramCount;
                    if (index >= 0)
                    {
                        var plans = stages[index].RuntimeBufferPlans;
                        if (plans == null) throw new NotSupportedException("Missing per-program camera input provenance.");
                        if (!isCube)
                            foreach (var plan in plans)
                                if (held.Contains(plan.BindingName))
                                    throw new NotSupportedException("An ordinary program consumes the cubemap camera input.");
                        covered++;
                    }
                    if (!isCube) keep.Add(record);
                }
                if (excluded.Count == 0 || !excluded.IsSubsetOf(ordinary))
                    throw new NotSupportedException("Cubemap variant lacks its ordinary counterpart.");
                array.Children = keep;
                array.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(keep.Count));
            }
            if (covered != stages.Count) throw new NotSupportedException("Incomplete camera variant coverage.");
            // This internal view is consumed only for input binding. Report and
            // the source shader still describe the complete archived program table.
            var inputs = report.RuntimeRequirements.Where(r => r.Kind != "StereoCubemapCamera"
                && !(r.Kind == "ConstantBuffer" && held.Contains(r.BindingName))).ToArray();
            var plansForView = report.RuntimeBufferPlans.Where(p => !held.Contains(p.BindingName)).ToArray();
            return new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, plansForView, inputs, report.MonoToSpi, report.StructuralStageOccurrences)
                { SerializedFile = report.SerializedFile, ShaderPathId = report.ShaderPathId };
        }

        internal static void RestoreAudioProperties(AssetTypeValueField form, ShaderConversionReport report,
            PreviewNamedGlobalTexturePropertyReceipt proof, string sourceHash, Func<long, AssetTypeValueField> readSibling, bool bigEndian)
        {
            Require(ReferenceEquals(proof.Report, report) && proof.IsOptionalAudio && proof.CameraPassIndex == 0
                && proof.SourceShaderSha256 == sourceHash, "AudioLink source differs from the exact hidden-property receipt.");
            var exposed = readSibling(proof.DerivedShaderPathId);
            Require(exposed != null && proof.DerivedShaderSha256 == Hash(exposed.WriteToByteArray(bigEndian)),
                "AudioLink property differs from its exact private sibling.");
            int index = form.Children.FindIndex(field => field.FieldName == "m_PropInfo");
            Require(index >= 0, "AudioLink projection lost its property metadata field.");
            form.Children[index] = Get(Get(exposed, "m_ParsedForm"), "m_PropInfo").Clone();
        }

        internal static bool HandlesOptionalAudio(PreviewNamedGlobalTexturePropertyReceipt proof, ShaderConversionReport report,
            ShaderRuntimeRequirement requirement)
            => proof != null && proof.IsOptionalAudio && proof.SupportsInactiveAudioTexture && ReferenceEquals(proof.Report, report)
                && proof.CameraPassIndex == 0 && requirement.Kind == "OriginalAudioTextureResource"
                && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0
                && requirement.BindingName == "_AudioTexture"
                && (requirement.NativeTexture != null ? IsAudioView(requirement)
                    : report.RuntimeRequirements.Any(value => value.Kind == requirement.Kind && value.BindingName == requirement.BindingName
                        && value.SubShaderIndex == requirement.SubShaderIndex && value.PassIndex == requirement.PassIndex && IsAudioView(value)));

        private static bool IsAudioView(ShaderRuntimeRequirement requirement)
            => requirement.NativeTexture?.BindingName == "_AudioTexture" && requirement.NativeTexture.TextureDimension == 2;
    }
}
