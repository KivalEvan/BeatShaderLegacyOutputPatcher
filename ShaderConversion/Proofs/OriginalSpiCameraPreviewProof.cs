using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Complete retained-prefix replay for an original-SPI controlled camera preview.</summary>
    /// <remarks>Original instance and procedural variants remain retained; ValidateSelection independently qualifies the static pair.
    /// This witness supplies no original instance producer,
    /// native buffer words, integer marshaling guarantee, or general runtime admission.</remarks>
    public sealed partial class OriginalSpiCameraPreviewProof
    {
        private readonly ShaderConversionReport report;
        private readonly string shaderHash;
        private readonly bool staticExecutionSource;
        private readonly Dictionary<int, int> identicalPrograms;
        private readonly HashSet<(int Vertex, int Pixel)> projectedDepthPairs;
        internal bool UsesArrayBoundsRepair { get; }
        internal int SourcePassIndex { get; }
        internal bool ProvesDisabledVolume { get; }
        internal bool ProjectsUnlitColors { get; private set; }
        internal bool UsesOnlyUnlitDirectionDots { get; private set; }
        internal int SourcePassCount { get; }
        internal IReadOnlyList<CameraAuxiliaryPassOmission> OmittedPasses { get; }
        private readonly Lazy<IReadOnlyDictionary<Tuple<int, int>, OriginalInstanceSourceProfile[]>> instances;
        private OriginalSpiCameraPreviewProof(ShaderConversionReport report, string hash,
            Func<IReadOnlyDictionary<Tuple<int, int>, OriginalInstanceSourceProfile[]>> instances, bool arrayBoundsRepair,
            int sourcePass, int sourcePassCount, IReadOnlyList<CameraAuxiliaryPassOmission> omitted, bool staticExecutionSource,
            HashSet<(int Vertex, int Pixel)> projectedDepthPairs = null, bool provesDisabledVolume = false, Dictionary<int, int> identicalPrograms = null)
        {
            UsesArrayBoundsRepair = arrayBoundsRepair; this.report = report; shaderHash = hash;
            this.instances = new Lazy<IReadOnlyDictionary<Tuple<int, int>, OriginalInstanceSourceProfile[]>>(instances);
            SourcePassIndex = sourcePass; SourcePassCount = sourcePassCount; OmittedPasses = omitted;
            this.staticExecutionSource = staticExecutionSource;
            this.projectedDepthPairs = projectedDepthPairs;
            ProvesDisabledVolume = provesDisabledVolume;
            this.identicalPrograms = identicalPrograms;
        }
        /// <summary>Always false; independently owned controlled preview services are required.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Reconstructs the retained source prefix and independently replays every appended original-SPI occurrence.</summary>
        /// <param name="converted">Borrowed exact converted Shader tree; unchanged by this call.</param>
        /// <param name="report">Complete associated conversion report, retained unchanged until release.</param>
        /// <param name="version">Unity version of the owning serialized member.</param>
        /// <returns>An exact-tree/report witness, including the existing approved layer-parity replay when present.</returns>
        /// <exception cref="ArgumentNullException">An argument is absent.</exception>
        /// <exception cref="NotSupportedException">The source is outside the flat original-SPI camera profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">The retained prefix, selector coverage, source or conversion replay disagrees.</exception>
        public static OriginalSpiCameraPreviewProof Create(AssetTypeValueField converted, ShaderConversionReport report, string version)
            => CreateCore(converted, report, version, false)[0];

        internal static OriginalSpiCameraPreviewProof CreateArrayBoundsRepair(AssetTypeValueField converted,
            ShaderConversionReport report, string version) => CreateCore(converted, report, version, true)[0];

        internal static OriginalSpiCameraPreviewProof[] CreateStaticCameraSources(AssetTypeValueField converted,
            ShaderConversionReport report, string version, bool allowUnlitColorProjection = false)
            => CreateCore(converted, report, version, false, true, allowUnlitColorProjection);

        private static OriginalSpiCameraPreviewProof[] CreateCore(AssetTypeValueField converted, ShaderConversionReport report,
            string version, bool arrayBoundsRepair, bool staticExecutionSource = false, bool allowUnlitColorProjection = false)
        {
            if (converted == null || report == null || version == null) throw new ArgumentNullException();
            try
            {
                var schema = ShaderSerializationSchema.Read(converted);
                var subs = Items(Field(converted, "m_ParsedForm"), "m_SubShaders");
                Require(!schema.IsPlayer && subs.Count == 1, "Original-SPI camera preview requires one flat subshader");
                var passes = Items(subs[0], "m_Passes");
                var ordinary = Enumerable.Range(0, passes.Count).Where(index => Number(passes[index], "m_Type") == 0).ToArray();
                string fallback = Text(Field(converted, "m_ParsedForm"), "m_FallbackName");
                bool completeFamily = staticExecutionSource && ordinary.Length > 1 && ordinary.Length == passes.Count
                    && ordinary.Length <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount
                    && (fallback.Length == 0 || fallback.Equals("False", StringComparison.OrdinalIgnoreCase))
                    && passes.All(pass => IsOrdinaryCameraMode(LightMode(pass)?.Item2 ?? ""));
                // Preserve the complete ordered color family. Only a separate final
                // ShadowCaster can be omitted in the private execution shader.
                int colors = passes.Count - 1;
                bool unlitCaster = allowUnlitColorProjection && staticExecutionSource
                    && colors > 0 && colors <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount
                    && ordinary.Length == passes.Count && (fallback.Length == 0 || fallback.Equals("False", StringComparison.OrdinalIgnoreCase))
                    && Items(converted, "m_Dependencies").Count == 0 && Items(Field(converted, "m_ParsedForm"), "m_Dependencies").Count == 0
                    && passes.Take(colors).All(pass => IsUnlitColor(LightMode(pass)?.Item2 ?? ""))
                    && LightMode(passes[colors])?.Item2.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase) == true
                    && Number(passes[colors], "m_ProgramMask") == 6;
                var primaryPasses = unlitCaster ? ordinary.Take(colors).ToArray()
                    : ordinary.Length <= 1 || !staticExecutionSource || completeFamily ? ordinary
                    : ordinary.Where(index => LightMode(passes[index])?.Item2.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase) == true).ToArray();
                bool forwardFamily = staticExecutionSource && !completeFamily && !unlitCaster && primaryPasses.Length > 1
                    && (fallback.Length == 0 || fallback.Equals("False", StringComparison.OrdinalIgnoreCase))
                    && Items(converted, "m_Dependencies").Count == 0
                    && Items(Field(converted, "m_ParsedForm"), "m_Dependencies").Count == 0
                    && primaryPasses.Length <= StructuralMaterialCameraFamilyProof.MaximumPrimaryPassCount
                    && ordinary.Length == passes.Count;
                Require(completeFamily || forwardFamily || unlitCaster || primaryPasses.Length == 1 && (staticExecutionSource || passes.Count == 1),
                    "Original-SPI camera preview requires a complete ordinary family, ordered static ForwardBase passes or one qualified primary pass");
                Require(primaryPasses.Select(index => passes[index]).All(primary => Number(primary, "m_ProgramMask") == 6
                    && new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.All(stage => primary[stage].IsDummy
                        || Items(Field(primary, stage), "m_SubPrograms").Count == 0)),
                    "Original-SPI camera preview requires ordinary vertex/fragment passes");
                var references = report.RuntimeRequirements.Where(requirement => requirement.Kind == "UnadmittedOriginalSpiUsePass").ToArray();
                Require(references.Length == passes.Count - ordinary.Length, "Static original-SPI source has an incomplete imported-reference receipt");
                foreach (int auxiliary in Enumerable.Range(0, passes.Count).Except(ordinary))
                {
                    RequireProgramlessShadowReference(passes[auxiliary]);
                    Require(references.Count(requirement => requirement.SubShaderIndex == 0 && requirement.PassIndex == auxiliary
                            && requirement.BindingName == Text(passes[auxiliary], "m_UseName")) == 1,
                        "Static original-SPI imported reference differs from its exact source receipt");
                }
                Require(!arrayBoundsRepair || !ShaderSerializationSchema.ProceduralInstancing(passes[primaryPasses[0]]),
                    "Camera array-bounds repair excludes procedural-instancing capability");
                var sources = report.RuntimeRequirements.Where(r => r.OriginalSpiSource != null).ToArray();
                Require(report.OriginalProgramCount > 0 && report.OutputProgramCount <= 2048 && sources.Length > 0
                    && sources.Length == report.StageConversions.Count && sources.Length == report.OutputProgramCount - report.OriginalProgramCount
                    && sources.All(r => r.SubShaderIndex == 0 && r.PassIndex.HasValue && ordinary.Contains(r.PassIndex.Value)
                        && !r.OriginalSpiSource.RuntimeAdmissionAllowed)
                    && !report.RuntimeRequirements.Any(r => r.OriginalSpsSource != null || r.Original2021Source != null
                        || r.OriginalTessellationSource != null || r.NativeMonoCohort != null || r.OriginalMonoInstanceBank != null),
                    "Original-SPI camera preview requires the complete unmixed source append receipt");
                Require(arrayBoundsRepair
                    ? sources.Any(value => value.OriginalSpiSource.ArrayBoundsRepair != null)
                        && sources.All(value => value.OriginalSpiSource.LayerParityRepair == null)
                    : sources.All(value => value.OriginalSpiSource.ArrayBoundsRepair == null),
                    "Camera array-bounds repair requires its separate explicit controlled family");
                var convertedStorage = ShaderProgramLayout.Read(converted, schema.EntrySize, version, true);
                var programs = convertedStorage.TargetPrograms.ToArray();
                Require(programs.Length == report.OutputProgramCount, "Original-SPI camera preview program count differs from its report");
                string hash = Hash(converted.WriteToByteArray(false));
                var omitted = new List<CameraAuxiliaryPassOmission>();
                for (int index = 0; index < passes.Count; index++)
                {
                    if (primaryPasses.Contains(index)) continue;
                    var auxiliary = passes[index];
                    string roleHash = Hash(auxiliary.WriteToByteArray(false));
                    if (Number(auxiliary, "m_Type") != 0)
                    {
                        omitted.Add(new CameraAuxiliaryPassOmission(report, hash, index, "ShadowCaster", roleHash, CameraAuxiliaryPassKind.ShadowCasting));
                        continue;
                    }
                    var mode = LightMode(auxiliary);
                    if (mode != null && (forwardFamily && mode.Item2.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                        || (forwardFamily || unlitCaster) && mode.Item2.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)))
                    {
                        var kind = mode.Item2.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase)
                            ? CameraAuxiliaryPassKind.AdditionalLights : CameraAuxiliaryPassKind.ShadowCasting;
                        omitted.Add(new CameraAuxiliaryPassOmission(report, hash, index, mode.Item2, roleHash, kind, mode.Item1));
                        continue;
                    }
                    Require(mode?.Item2.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase) == true
                        && IsInertForwardAdd(auxiliary, convertedStorage, programs),
                        "Static original-SPI color projection requires every extra executable pass to be an inert additive color pass");
                    omitted.Add(new CameraAuxiliaryPassOmission(report, hash, index, mode.Item2, roleHash, CameraAuxiliaryPassKind.InertColor, mode.Item1));
                }
                var before = converted.Clone();
                var originalStorage = ShaderProgramLayout.Read(before, schema.EntrySize, version, true);
                var originalPasses = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes");
                foreach (int index in ordinary)
                {
                    var pass = originalPasses[index];
                    var names = Items(pass, "m_NameIndices");
                    Require(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY",
                        "Original-SPI camera preview lacks its exact appended selector");
                    ReplaceArray(Array(Field(pass, "m_NameIndices")), names.Take(names.Count - 1).ToList());
                    foreach (string stage in new[] { "progVertex", "progFragment" })
                    {
                        var records = Array(Field(Field(pass, stage), "m_SubPrograms"));
                        ReplaceArray(records, records.Children.Where(record => !originalStorage.IsTarget(record)
                            || Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
                    }
                }
                originalStorage.Write(programs.Take(report.OriginalProgramCount).ToArray());
                OriginalSpiSourcePreservation.Verify(before, converted, report, version);
                var omissions = omitted.AsReadOnly();
                var aliases = staticExecutionSource ? IdenticalOccurrences(sources, programs, report.OriginalProgramCount) : null;
                return primaryPasses.Select(sourcePass => new OriginalSpiCameraPreviewProof(report, hash,
                    () => ReadOriginalInstances(before, version, sourcePass), arrayBoundsRepair,
                    sourcePass, passes.Count, omissions, staticExecutionSource,
                    provesDisabledVolume: staticExecutionSource && ProveDisabledVolume(sourcePass, sources, programs, report.OriginalProgramCount),
                    identicalPrograms: aliases)
                {
                    ProjectsUnlitColors = unlitCaster,
                    UsesOnlyUnlitDirectionDots = allowUnlitColorProjection && staticExecutionSource
                        && IsUnlitColor(LightMode(passes[sourcePass])?.Item2 ?? "")
                        && UsesOnlyLightDirectionDots(sourcePass, sources, programs, report.OriginalProgramCount)
                }).ToArray();
            }
            catch (UnsupportedProgramException error) { throw new NotSupportedException(error.Message, error); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        // Unity can repeat one source stage for a selector. The converter retains an
        // appended record per occurrence. Never merge different original programs
        // or variants that emitted different Unity envelopes, even for equal code.
        private static Dictionary<int, int> IdenticalOccurrences(ShaderRuntimeRequirement[] sources, byte[][] programs, int first)
        {
            if (sources.Length < 3) return null;
            var seen = new int[first];
            Dictionary<int, int> aliases = null;
            for (int i = 0; i < sources.Length; ++i)
            {
                int source = sources[i].OriginalSpiSource.OriginalProgramIndex;
                int index = first + i, prior = seen[source];
                if (prior == 0) seen[source] = index;
                else if (programs[prior].AsSpan().SequenceEqual(programs[index]))
                {
                    if (aliases == null) aliases = new Dictionary<int, int>();
                    aliases.Add(index, prior);
                }
            }
            return aliases;
        }

        internal bool IsOneStaticStage(AssetTypeValueField[] records)
        {
            if (identicalPrograms == null || records.Length < 2) return false;
            int first = checked((int)Number(records[0], "m_BlobIndex"));
            int Canonical(int index) => identicalPrograms.TryGetValue(index, out int prior) ? prior : index;
            byte[] expected = null;
            for (int i = 1; i < records.Length; ++i)
            {
                int index = checked((int)Number(records[i], "m_BlobIndex"));
                if (Canonical(index) != Canonical(first)) return false;
                if (expected == null) expected = records[0].WriteToByteArray(false);
                var normalized = records[i].Clone();
                SetNumber(Field(normalized, "m_BlobIndex"), first);
                if (!expected.AsSpan().SequenceEqual(normalized.WriteToByteArray(false))) return false;
            }
            return true;
        }

        // Prove the inactive route on every appended fragment that declares a
        // volume. A live Off/BlendProbes renderer must still supply Params.x = 0.
        private static bool ProveDisabledVolume(int pass, ShaderRuntimeRequirement[] sources, byte[][] programs, int first)
        {
            bool found = false;
            for (int i = 0; i < sources.Length; ++i)
            {
                if (sources[i].PassIndex != pass) continue;
                var source = sources[i].OriginalSpiSource;
                var volume = source.Buffers.SingleOrDefault(value => value.Layout.SourceBufferName == "UnityProbeVolume");
                var texture = source.Textures.SingleOrDefault(value => value.BindingName == "unity_ProbeVolumeSH");
                if (texture == null && volume == null) continue;
                var plan = source.Plan;
                if (!(plan.Stage == 0 && volume != null && texture != null && texture.UnityDimension == 3
                    && volume.Layout.ByteSize == 112 && volume.Layout.Members.Count(member =>
                        member.Parameter.Semantic == "unity_ProbeVolumeParams" && member.Parameter.ByteOffset == 0
                        && member.Parameter.ComponentCount == 4 && member.Parameter.MatrixRows == 0
                        && member.Parameter.ArrayCount == 0 && (int)member.Parameter.NumericType == 0) == 1)) return false;
                var stage = new OriginalSpiPipelineStagePlan(plan.Stage, plan.Stereo, plan.Buffers, plan.Textures,
                    plan.Samplers, plan.StereoBuffer, plan.StereoBanks, plan.BaseBuffer);
                var program = UnityProgram.Parse(programs[first + i]);
                try { DxbcCurrentNonProxyVolume.Read(program.Dxbc, stage, volume.Register, texture.Register); }
                catch (UnsupportedProgramException) { return false; } // No exemption from the ordinary input check.
                found = true;
            }
            return found;
        }

        // URP supplies the +Z direction with zero intensity when no main light is selected.
        // Substituting zero is neutral only if 1 - saturate(dot(...)) multiplies
        // the final color. A direction-only shader may use the dot as a divisor instead.
        private static bool UsesOnlyLightDirectionDots(int pass, ShaderRuntimeRequirement[] sources, byte[][] programs, int first)
        {
            bool found = false;
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i].PassIndex != pass) continue;
                var source = sources[i].OriginalSpiSource;
                foreach (var buffer in source.Buffers)
                {
                    if (buffer.Layout.SourceBufferName != "UnityLighting") continue;
                    if (source.Plan.Stage != 0 || buffer.Layout.ByteSize != 768 || buffer.Layout.Members.Count != 1) return false;
                    var field = buffer.Layout.Members[0].Parameter;
                    if (field.Semantic != "_WorldSpaceLightPos0" || field.ByteOffset != 0 || field.ComponentCount != 4
                        || field.MatrixRows != 0 || field.ArrayCount != 0 || (int)field.NumericType != 0) return false;
                    try
                    {
                        if (!UsesOnlyInputDots(UnityProgram.Parse(programs[first + i]).Dxbc, buffer.Register)) return false;
                    }
                    catch (UnsupportedProgramException) { return false; }
                    found = true;
                }
            }
            return found;
        }

        private static bool UsesOnlyInputDots(byte[] dxbc, int register)
        {
            const uint saturate = 1u << 13;
            var ops = DxbcOriginalPipelineFormat.Parse(dxbc, 0).Shader.Instructions;
            int dot = -1;
            for (int i = 0; i < ops.Length; i++)
            {
                var op = ops[i];
                if (DxbcFormat.IsDeclaration(op.Opcode)) continue;
                for (int j = 0; j < op.Operands.Length; ++j)
                {
                    var operand = op.Operands[j];
                    foreach (var index in operand.Indices)
                        if (index.Relative != null) return false;
                    if (operand.Kind != DxbcFormat.Cb) continue;
                    if (operand.Indices.Length != 2) return false;
                    if (operand.Indices[0].Immediate != register) continue;
                    if (dot >= 0 || op.Opcode != DxbcFormat.Dp3 || (op.Words[0] & saturate) == 0
                        || op.Operands.Length != 3 || j == 0 || op.Operands[3 - j].Kind != DxbcFormat.Input
                        || operand.Indices[1].Immediate != 0 || D3D11ProgramRetargeter.ReadMask(op, j, null) != 7) return false;
                    dot = i;
                }
            }
            if (dot < 0 || dot + 3 >= ops.Length) return false;
            var scalar = ops[dot].Operands[0];
            int mask = scalar.Components;
            if (!DxbcFormat.IsRegister(scalar, DxbcFormat.Temp) || scalar.Selection != 0
                || mask == 0 || (mask & (mask - 1)) != 0) return false;
            uint slot = scalar.Indices[0].Immediate;
            var add = ops[dot + 1];
            if (add.Opcode != DxbcFormat.Add || add.Operands.Length != 3
                || !DxbcFormat.IsRegister(add.Operands[0], DxbcFormat.Temp, slot) || add.Operands[0].Components != mask) return false;
            int neg = add.Operands[1].Kind == DxbcFormat.Temp ? 1 : 2;
            var one = add.Operands[3 - neg];
            if (!DxbcFormat.IsRegister(add.Operands[neg], DxbcFormat.Temp, slot) || add.Operands[neg].Modifier != 1
                || D3D11ProgramRetargeter.ReadMask(add, neg, null) != mask || one.Kind != DxbcFormat.Immediate32
                || one.Modifier != 0 || one.Literals.Length != 1 || one.Literals[0] != 0x3f800000) return false;

            // Follow the factor through a straight product to RGB. No branch, alpha,
            // depth, texture coordinate or subsequent computation can depend on it.
            int at = dot + 2;
            bool output = false;
            while (at < ops.Length && ops[at].Opcode == DxbcFormat.Mul && !output)
            {
                var op = ops[at++];
                var dst = op.Operands[0];
                if (dst.Components != 7 || dst.Selection != 0 || op.Operands.Length != 3
                    || (op.Words[0] & saturate) != 0) return false;
                bool consumed = false;
                for (int j = 1; j <= 2; j++)
                {
                    var arg = op.Operands[j];
                    if (arg.Kind != DxbcFormat.Temp) continue;
                    int lanes = D3D11ProgramRetargeter.ReadMask(op, j, null);
                    if (!DxbcFormat.IsRegister(arg, DxbcFormat.Temp, slot))
                    {
                        if (DxbcFormat.IsRegister(arg, DxbcFormat.Temp, scalar.Indices[0].Immediate)
                            && (lanes & scalar.Components) != 0) return false;
                        continue;
                    }
                    if ((lanes & mask) == 0) continue;
                    if (consumed || arg.Modifier != 0 || lanes != mask) return false;
                    consumed = true;
                }
                if (!consumed) return false;
                output = DxbcFormat.IsRegister(dst, DxbcFormat.Output, 0);
                if (!output && !DxbcFormat.IsRegister(dst, DxbcFormat.Temp)) return false;
                slot = dst.Indices[0].Immediate;
                mask = dst.Components;
            }
            if (!output) return false;
            if (at < ops.Length && ops[at].Opcode == DxbcFormat.Mov)
            {
                var alpha = ops[at++].Operands;
                if (alpha.Length != 2 || !DxbcFormat.IsRegister(alpha[0], DxbcFormat.Output, 0)
                    || alpha[0].Components != 8 || alpha[1].Kind != DxbcFormat.Immediate32) return false;
            }
            return at == ops.Length - 1 && ops[at].Opcode == DxbcFormat.Ret;
        }

        internal OriginalSpiCameraPreviewProof ForStaticExecution(string sourceHash, string executionHash,
            ShaderConversionReport candidate)
        {
            if (shaderHash != sourceHash || !ReferenceEquals(report, candidate))
                throw new System.IO.InvalidDataException("Original-SPI camera proof belongs to another exact tree or report");
            if (UsesArrayBoundsRepair) throw new NotSupportedException("Array-bounds repair retains its separate camera execution family");
            return new OriginalSpiCameraPreviewProof(report, executionHash, () => instances.Value, false,
                SourcePassIndex, SourcePassCount, OmittedPasses, staticExecutionSource, projectedDepthPairs, ProvesDisabledVolume, identicalPrograms)
            { ProjectsUnlitColors = ProjectsUnlitColors, UsesOnlyUnlitDirectionDots = UsesOnlyUnlitDirectionDots };
        }

        private static bool IsUnlitColor(string mode) => mode.Length == 0
            || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase);
        internal static bool IsOrdinaryCameraMode(string mode) => IsUnlitColor(mode)
            || mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);

        /// <summary>Checks the exact tree and report identity retained by Create.</summary>
        /// <param name="converted">Unchanged converted Shader tree.</param>
        /// <param name="candidate">The same conversion report object.</param>
        /// <exception cref="System.IO.InvalidDataException">The tree or report differs.</exception>
        public void Validate(AssetTypeValueField converted, ShaderConversionReport candidate)
        {
            if (converted == null || !ReferenceEquals(report, candidate) || shaderHash != Hash(converted.WriteToByteArray(false)))
                throw new System.IO.InvalidDataException("Original-SPI camera proof belongs to another exact tree or report");
        }

        /// <summary>Checks one linked non-object-instanced vertex/fragment selection against the complete replay.</summary>
        /// <param name="programIndices">The selected appended vertex then fragment program indices.</param>
        /// <exception cref="System.IO.InvalidDataException">The selection is unlinked, adapted, or requires an original instance service.</exception>
        public void ValidateSelection(IReadOnlyList<int> programIndices)
        {
            var sources = report.RuntimeRequirements.Where(r => r.OriginalSpiSource != null).ToArray();
            if (programIndices == null || programIndices.Count != 2 || programIndices.Distinct().Count() != 2
                || !programIndices.All(index => index >= report.OriginalProgramCount && index < report.OutputProgramCount))
                throw new System.IO.InvalidDataException("Original-SPI camera preview requires one exact appended vertex/fragment pair");
            var requirements = programIndices.Select(index => sources[index - report.OriginalProgramCount]).ToArray();
            if (requirements.Any(requirement => requirement.PassIndex != SourcePassIndex))
                throw new System.IO.InvalidDataException("Original-SPI camera selection belongs to an auxiliary source pass");
            var selected = requirements.Select(requirement => requirement.OriginalSpiSource).ToArray();
            if (!(selected[0].Plan.Stage == 1 && selected[1].Plan.Stage == 0 && selected.All(source => source.Plan.Stereo
                && !source.Plan.BaseBuffer.HasValue && !source.Plan.StructuredBufferRegister.HasValue
                && source.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                && (source.StaticFirstEye == null || source.Plan.Stage == 1
                    && projectedDepthPairs?.Contains((programIndices[0], programIndices[1])) == true)
                && (source.CameraPosition == null || staticExecutionSource && source.Plan.Stage == 0)
                && source.ConstantCarrier == null && source.UniformClippedExit == null
                && source.NativeFreeVaryingPair == null && (source.ArrayBoundsRepair == null || UsesArrayBoundsRepair && source.Plan.Stage == 0)
                && source.OriginalBufferViewReads.Count == 0 && source.PairedMonoBufferViews.Count == 0
                && selected.Where(peer => peer != source).All(peer => source.LinkedOriginalProgramIndices.Contains(peer.OriginalProgramIndex)))))
                throw new System.IO.InvalidDataException("Original-SPI camera preview cannot supply this selected original instance, view, routing or companion service");
        }

        private static Tuple<string, string> LightMode(AssetTypeValueField pass)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            return modes.Length == 1 ? Tuple.Create(Text(modes[0], "first"), Text(modes[0], "second")) : null;
        }

        private static bool IsInertForwardAdd(AssetTypeValueField pass, ShaderProgramLayout storage, byte[][] programs)
        {
            var state = Field(pass, "m_State");
            var blend = Field(state, "rtBlend0");
            bool Literal(AssetTypeValueField owner, string name, float value)
            {
                var field = Field(owner, name);
                string property = Text(field, "name");
                return (property.Length == 0 || property == "<noninit>") && Field(field, "val").AsFloat == value;
            }
            if (Number(pass, "m_ProgramMask") != 6 || ShaderSerializationSchema.ProceduralInstancing(pass)
                || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage =>
                    !pass[stage].IsDummy && Items(Field(pass, stage), "m_SubPrograms").Count != 0)
                || Field(state, "rtSeparateBlend").AsBool || Field(state, "lighting").AsBool
                || Number(state, "fogMode") != -1 || !Literal(state, "zWrite", 0) || !Literal(state, "alphaToMask", 0)
                || !Literal(blend, "srcBlend", 1) || !Literal(blend, "destBlend", 1) || !Literal(blend, "blendOp", 0)
                || !Literal(blend, "colMask", 14))
                return false;
            foreach (string face in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
            {
                var stencil = Field(state, face);
                if (!Literal(stencil, "pass", 0) || !Literal(stencil, "fail", 0) || !Literal(stencil, "zFail", 0))
                    return false;
            }
            var pixels = storage.TargetRecords(pass, "progFragment").Select(record => checked((int)Number(record, "m_BlobIndex")))
                .Distinct().ToArray();
            var vertices = storage.TargetRecords(pass, "progVertex").Select(record => checked((int)Number(record, "m_BlobIndex")))
                .Distinct().ToArray();
            if (pixels.Length == 0 || vertices.Length == 0) return false;
            // The bounded vertex decoder excludes UAV operations. Without a geometry
            // stage or other outputs, the vertex program can only affect coverage.
            foreach (int index in vertices)
                DxbcOriginalPipelineFormat.Parse(UnityProgram.Parse(programs[index]).Dxbc, 1);
            foreach (int index in pixels)
            {
                var program = DxbcOriginalPipelineFormat.Parse(UnityProgram.Parse(programs[index]).Dxbc, 0);
                var code = program.Shader.Instructions;
                if (program.Outputs.Length != 1 || program.Outputs[0].Register != 0
                    || !program.Outputs[0].Name.Equals("SV_Target", StringComparison.OrdinalIgnoreCase)
                    || program.Outputs[0].SemanticIndex != 0 || program.Outputs[0].ComponentType != 3
                    || code.Length != 3 || code[0].Opcode != DxbcFormat.DclOutput || code[1].Opcode != DxbcFormat.Mov || code[2].Opcode != DxbcFormat.Ret)
                    return false;
                var output = code[1].Operands[0];
                var literal = code[1].Operands[1];
                if (!DxbcFormat.IsRegister(output, DxbcFormat.Output, 0) || output.Selection != 0 || output.Components != 15
                    || literal.Kind != DxbcFormat.Immediate32 || literal.Modifier != 0 || literal.Literals.Length != 4
                    || literal.Literals[0] != 0 || literal.Literals[1] != 0 || literal.Literals[2] != 0)
                    return false;
            }
            return true;
        }

        /// <summary>Qualifies a separately owned two-element instance-bank producer for one exact replayed SPI stage pair.</summary>
        /// <param name="programIndices">Exact appended vertex then fragment program indices.</param>
        /// <returns>The retained layouts and independently checked executable read masks. No values or draw are supplied.</returns>
        /// <remarks>This controlled target producer preserves consumed values and full source layouts; it does not claim historical unread allocation bits.
        /// Existing preservation-only source descriptors and their admission policy remain unchanged.</remarks>
        /// <exception cref="System.IO.InvalidDataException">The selection, source association, index proof or supported native layout disagrees.</exception>
        public OriginalSpiInstancedCameraPreviewProof CreateInstancedSelection(IReadOnlyList<int> programIndices)
            => OriginalSpiInstancedCameraPreviewProof.Create(report, programIndices, instances.Value);

        private static IReadOnlyDictionary<Tuple<int, int>, OriginalInstanceSourceProfile[]> ReadOriginalInstances(AssetTypeValueField original, string version,
            int sourcePass)
        {
            var schema = ShaderSerializationSchema.Read(original);
            var layout = ShaderProgramLayout.Read(original, schema.EntrySize, version, true);
            var pass = Items(Items(Field(original, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[sourcePass];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long index) => names[index];
            var properties = ShaderMaterialProperties.ReadOriginal(Items(Field(Field(original, "m_ParsedForm"), "m_PropInfo"), "m_Props"), version);
            string keywordField = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var result = new Dictionary<Tuple<int, int>, List<OriginalInstanceSourceProfile>>();
            foreach (var stage in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0) })
            foreach (var record in Items(Field(pass, stage.Item1), "m_SubPrograms").Where(layout.IsTarget))
            {
                var keys = Items(record, keywordField).Concat(schema.EntrySize == 8 ? new AssetTypeValueField[0] : Items(record, "m_LocalKeywordIndices")).Select(key => Name(Number(key))).ToArray();
                if (!keys.Contains("INSTANCING_ON") || !keys.Contains("STEREO_INSTANCING_ON")) continue;
                int index = checked((int)Number(record, "m_BlobIndex"));
                var profile = OriginalInstanceSourceProfile.ReadMetadataOrMeasured(record, stage.Item2, true, Name, properties,
                    UnityProgram.Parse(layout.TargetPrograms[index]).Dxbc);
                var key = Tuple.Create(stage.Item2, index);
                if (!result.TryGetValue(key, out var profiles)) result.Add(key, profiles = new List<OriginalInstanceSourceProfile>());
                profiles.Add(profile);
            }
            return result.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        }
        // This authenticates a retained declaration, not its external target semantics.
        // Native admission must independently match each omitted source role to ShadowCaster.
        private static void RequireProgramlessShadowReference(AssetTypeValueField pass)
        {
            string use = Text(pass, "m_UseName"); int split = use.LastIndexOf('/');
            Require(Number(pass, "m_Type") == 1 && Number(pass, "m_ProgramMask") == 0
                && Text(pass, "m_TextureName").Length == 0 && use.IndexOf('\0') < 0 && split > 0
                && use.Substring(split + 1).Equals("SHADOWCASTER", StringComparison.OrdinalIgnoreCase)
                && !Field(pass, "m_HasInstancingVariant").AsBool && !ShaderSerializationSchema.ProceduralInstancing(pass)
                && new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }
                    .All(stage => pass[stage].IsDummy || Items(Field(pass, stage), "m_SubPrograms").Count == 0),
                "Static original-SPI color projection can omit only a retained programless shadow reference; native target semantics remain required");
        }
        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
