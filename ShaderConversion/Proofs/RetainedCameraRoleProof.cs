using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>A source-associated private color projection, without fulfillment of retained caster/dependency inputs.</summary>
    /// <remarks>The original report, Shader, program table, Materials and all source roles remain unchanged.
    /// This proof only associates used buffer aliases with an exact complete camera pass. Runtime producers,
    /// native original/private identities and actual no-shadow-demand ownership remain separate requirements.</remarks>
    public sealed class RetainedCameraRoleProof
    {
        private readonly AssetTypeValueField projected;
        private RetainedCameraRoleProof(ShaderConversionReport report, AssetTypeValueField source, AssetTypeValueField projected,
            OriginalAuthoredSubshaderSelectionData authored, RuntimeBufferPlan[] cameraPlans,
            ShaderRuntimeRequirement[] cameraRequirements, ShaderRuntimeRequirement[] heldRequirements)
        {
            Report = report; this.projected = projected; AuthoredSelection = authored;
            SourceShaderSha256 = Hash(source.WriteToByteArray(false)); PrivateShaderSha256 = Hash(projected.WriteToByteArray(false));
            CameraBufferPlans = System.Array.AsReadOnly(cameraPlans); CameraRequirements = System.Array.AsReadOnly(cameraRequirements);
            HeldRequirements = System.Array.AsReadOnly(heldRequirements); NativeShaderName = Text(Field(projected, "m_ParsedForm"), "m_Name");
        }
        /// <summary>The exact unchanged original conversion report, never a reduced report.</summary>
        public ShaderConversionReport Report { get; }
        /// <summary>Complete source-converted Shader identity, before the private projection.</summary>
        public string SourceShaderSha256 { get; }
        /// <summary>Complete private Shader identity, with exactly the retained camera pass and no executable fallback.</summary>
        public string PrivateShaderSha256 { get; }
        /// <summary>Deterministic private Shader name; names do not select this profile.</summary>
        public string NativeShaderName { get; }
        /// <summary>Original complete primary/caster/fallback selection provenance, still requiring exact native original-owner selection.</summary>
        public OriginalAuthoredSubshaderSelectionData AuthoredSelection { get; }
        /// <summary>Reported plans referenced by authenticated added camera-stage metadata, including all MONO/SPI feature cohorts.</summary>
        /// <remarks>The runtime must validate every plan against an implemented producer. Draw lifetime is not granted by association.</remarks>
        public IReadOnlyList<RuntimeBufferPlan> CameraBufferPlans { get; }
        /// <summary>Unchanged requirement instances for the camera role and global source obligations.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> CameraRequirements { get; }
        /// <summary>Unchanged requirement instances confined to the preserved original caster; none is fulfilled by this proof.</summary>
        public IReadOnlyList<ShaderRuntimeRequirement> HeldRequirements { get; }
        /// <summary>Always false. Actual native renderers, private identities, all inputs and no-demand guards are required separately.</summary>
        public bool RuntimeAdmissionAllowed => false;
        /// <summary>Returns a separate private execution object. Append it under a fresh PathID; never replace the original Shader.</summary>
        public AssetTypeValueField CopyPrivateTree() => projected.Clone();

        /// <summary>Authenticates a complete Structural source and projects its sole primary camera pass separately from its caster.</summary>
        /// <remarks>Closed topology: one authored SubShader, ForwardBase0, ShadowCaster1, ordinary VS/PS only.
        /// All original/added camera feature cohorts and all program payloads remain in the private object.
        /// Unsupported/global producer requirements are retained for runtime rejection, never silently classified as caster-only.</remarks>
        public static RetainedCameraRoleProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var source = converted.Clone();
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer, "Retained camera role requires a complete editor-schema Structural receipt");
                var programs = ShaderProgramLayout.Read(source, schema.EntrySize, version, true).TargetPrograms.ToArray();
                CurrentUrpForwardAdapterProof.VerifyStructuralReplay(source, report, version, programs);
                var own = report.RuntimeRequirements.Where(requirement => requirement.Kind == "OriginalAuthoredSubshaderSelection").ToArray();
                Require(own.Length == 1 && own[0].AuthoredSubshaderSelection != null,
                    "Retained camera role requires one exact original authored-primary/caster/fallback witness");
                var authored = own[0].AuthoredSubshaderSelection;
                Require(authored.AuthoredSubshaderCount == 1 && authored.AuthoredPasses.Count == 2
                    && authored.AuthoredPasses[0].SubShaderIndex == 0 && authored.AuthoredPasses[0].PassIndex == 0
                    && authored.AuthoredPasses[1].SubShaderIndex == 0 && authored.AuthoredPasses[1].PassIndex == 1
                    && authored.AuthoredPasses.All(pass => pass.SerializedType == 0 && pass.UseName == "" && pass.TextureName == ""
                        && pass.StoredStages.SequenceEqual(new[] { "progVertex", "progFragment" }))
                    && Same(authored.AuthoredPasses[0].LightMode, "ForwardBase") && Same(authored.AuthoredPasses[1].LightMode, "ShadowCaster"),
                    "Retained camera role has an additional or unknown authored execution role");
                var subs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Retained camera role requires the exact sole authored SubShader");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count == 2, "Retained camera role source pass count differs from its full authored witness");
                foreach (var pass in passes)
                    Require(Number(pass, "m_Type") == 0 && !ShaderSerializationSchema.ProceduralInstancing(pass)
                        && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Field(pass, stage), "m_SubPrograms").Count == 0),
                        "Retained camera role requires ordinary complete vertex/fragment programs");
                var aliasUse = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
                foreach (var occurrence in report.StructuralStageOccurrences.Stages)
                {
                    Require(occurrence.SubShaderIndex == 0 && (occurrence.PassIndex == 0 || occurrence.PassIndex == 1)
                        && (occurrence.Stage == "Vertex" || occurrence.Stage == "Fragment"),
                        "Retained camera role occurrence belongs to another authored stage");
                    var pass = passes[occurrence.PassIndex];
                    var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
                    var record = Items(Field(pass, occurrence.Stage == "Vertex" ? "progVertex" : "progFragment"), "m_SubPrograms")[occurrence.AddedRecordIndex];
                    foreach (var bank in Items(record, "m_ConstantBuffers"))
                    {
                        string name = names[Number(bank, "m_NameIndex")];
                        if (!aliasUse.TryGetValue(name, out var uses)) aliasUse.Add(name, uses = new HashSet<int>());
                        uses.Add(occurrence.PassIndex);
                    }
                }
                var cameraPlans = new List<RuntimeBufferPlan>(); var heldBindings = new HashSet<string>(StringComparer.Ordinal);
                Require(report.RuntimeBufferPlans.Select(plan => plan.BindingName).Distinct(StringComparer.Ordinal).Count() == report.RuntimeBufferPlans.Count,
                    "Retained camera source has ambiguous reported alias layouts");
                foreach (var plan in report.RuntimeBufferPlans)
                {
                    Require(aliasUse.TryGetValue(plan.BindingName, out var uses) && uses.Count != 0,
                        "A reported alias has no authenticated added-stage owner: " + plan.BindingName);
                    if (uses.Contains(0)) cameraPlans.Add(plan);
                    else { Require(uses.SetEquals(new[] { 1 }), "An unserviced alias has another native execution owner"); heldBindings.Add(plan.BindingName); }
                }
                var cameraRequirements = new List<ShaderRuntimeRequirement>(); var held = new List<ShaderRuntimeRequirement>();
                foreach (var requirement in report.RuntimeRequirements)
                {
                    if (requirement.Kind == "ConstantBuffer")
                    {
                        Require(report.RuntimeBufferPlans.Count(plan => plan.BindingName == requirement.BindingName) == 1,
                            "Retained camera ConstantBuffer has no exact reported alias");
                        if (heldBindings.Contains(requirement.BindingName)) held.Add(requirement); else cameraRequirements.Add(requirement);
                    }
                    else if (requirement.SubShaderIndex == 0 && requirement.PassIndex == 1)
                    {
                        bool authoredDither = requirement.Kind == "OriginalAuthoredShadowDitherTexture";
                        bool dither = authoredDither || new[] { "LegacyShadowCasterDitherResource", "RemainingShadowCasterDitherResource",
                            "ExtendedShadowCasterDitherResource", "OriginalShadowDitherTextureResource" }.Contains(requirement.Kind);
                        Require(new[] { "PassRouting", "PassScheduling", "LegacyShadowCaster", "LegacyShadowCasterDraw",
                            "OriginalShadowCasterDraw", "OriginalShadowNativeBuffer" }.Contains(requirement.Kind) || dither,
                            "Retained caster has an unknown or incomplete role requirement: " + requirement.Kind);
                        Require((!dither || requirement.BindingName == "_DitherMaskLOD"
                                && (authoredDither ? requirement.NativeTexture == null
                                    : requirement.NativeTexture != null && requirement.NativeTexture.BindingName == requirement.BindingName
                                        && requirement.NativeTexture.TextureDimension == 3))
                            && (requirement.Kind != "PassRouting" && requirement.Kind != "PassScheduling" || Same(requirement.BindingName, "ShadowCaster"))
                            && (requirement.Kind != "OriginalShadowNativeBuffer" || requirement.NativeBuffer != null),
                            "Retained caster has an unknown or incomplete role requirement: " + requirement.Kind);
                        held.Add(requirement);
                    }
                    else
                    {
                        // Global/unknown requirements remain current obligations. An actual
                        // runtime predicate must reject anything without its real producer.
                        cameraRequirements.Add(requirement);
                    }
                }
                Require(cameraRequirements.Count(requirement => requirement.Kind == "PassRouting"
                    && requirement.SubShaderIndex == 0 && requirement.PassIndex == 0 && Same(requirement.BindingName, "ForwardBase")) == 1,
                    "Retained camera has no exact source-bound ForwardBase routing requirement");
                var projected = source.Clone(); var form = Field(projected, "m_ParsedForm");
                var primary = Items(form, "m_SubShaders")[0];
                ReplaceArray(Array(Field(primary, "m_Passes")), new List<AssetTypeValueField> { Items(primary, "m_Passes")[0] });
                string privateName = "Hidden/ShaderConversion/RetainedCamera/" + Hash(source.WriteToByteArray(false));
                Field(projected, "m_Name").AsString = privateName; Field(form, "m_Name").AsString = privateName;
                Field(form, "m_FallbackName").AsString = "";
                // No private fallback/dependency entry can schedule the unfulfilled source caster.
                ReplaceArray(Array(Field(projected, "m_Dependencies")), new List<AssetTypeValueField>());
                ReplaceArray(Array(Field(form, "m_Dependencies")), new List<AssetTypeValueField>());
                var privatePrograms = ShaderProgramLayout.Read(projected, schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(privatePrograms.Count == programs.Length && privatePrograms
                    .Zip(programs, (left, right) => left.SequenceEqual(right)).All(same => same),
                    "Retained camera projection changed an original or added executable payload");
                return new RetainedCameraRoleProof(report, source, projected, authored, cameraPlans.ToArray(), cameraRequirements.ToArray(), held.ToArray());
            }
            catch (UnsupportedShaderException failure) { throw new NotSupportedException(failure.Message, failure); }
            catch (ShaderValidationException failure) { throw new System.IO.InvalidDataException(failure.Message, failure); }
        }
        private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
