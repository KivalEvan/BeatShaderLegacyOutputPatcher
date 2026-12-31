using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class StructuralShaderRule
    {
        private const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Multiview = "STEREO_MULTIVIEW_ON", Compatibility = "ASSET_PIPELINE_COMPATIBILITY", CubemapKeyword = "STEREO_CUBEMAP_RENDER_ON";
        private enum StereoMode { Mono, Sps, Spi, Multiview }
        private sealed class Variant
        {
            internal readonly AssetTypeValueField Record;
            internal readonly int SourceIndex;
            internal readonly long[] Global, Local;
            internal readonly long HardwareTier;
            internal readonly StereoMode Mode;
            internal readonly bool ObjectInstanced;

            internal Variant(AssetTypeValueField record, int sourceIndex, long[] global, long[] local,
                long hardwareTier, StereoMode mode, bool objectInstanced)
            {
                Record = record; SourceIndex = sourceIndex; Global = global; Local = local;
                HardwareTier = hardwareTier; Mode = mode; ObjectInstanced = objectInstanced;
            }

            internal bool IsAtSourceIndex(Stage stage)
                => SourceIndex < stage.Array.Children.Count && ReferenceEquals(stage.Array.Children[SourceIndex], Record);

            internal bool Stereo => Mode == StereoMode.Sps;
            internal string Family(long eye) => ShaderHardwareTierPairing.Family(HardwareTier, Global.Where(i => i != eye), Local);
        }
        private sealed class Stage
        {
            internal int Kind;
            internal AssetTypeValueField Array;
            internal List<Variant> Original, Variants, Stereo;
        }
        private enum ForwardShadowResourceOwnership { Unset, Existing, Retained }
        private sealed class Pass
        {
            internal AssetTypeValueField Tree, Names, AdditionalShadowSource, ParticleSource, OriginalProperties;
            internal AssetTypeValueField ForwardShadowSource, RetainedForwardShadowSource, RemainingShadowSource, PrepassSource, UiClipSource, OriginalPropsSource;
            internal RemainingShadowCasterSourceVariant RemainingShadowVariant;
            internal bool RetainedForwardShadowsValidated;
            internal ForwardShadowResourceOwnership ShadowResourceOwnership;
            internal Func<int, byte[]> OriginalDxbc;
            internal Func<int, int> OriginalEnvelopeVersion;
            internal ShaderSerializationSchema SourceSchema;
            internal string SourceVersion;
            internal Dictionary<long, string> NameMap;
            internal long StereoIndex, SpiIndex, CompatibilityIndex;
            internal int SubShaderIndex, PassIndex;
            internal List<Stage> Stages;
            internal bool NativeCamera;
            internal bool ModeCoexistence;
            internal bool RetainedObjectInstancing;
            internal LegacyForwardLightingProfile.Layout ForwardFamily;
            internal bool PackedCapture;
            internal bool FresnelPackedCapture;
            internal string NamedCapture;
            internal Dictionary<string, int[]> DeclaredNamedCaptures;
            internal string[] NamedCaptureInputs;
            internal bool BloomFog, SinglePassBloomFog;
            internal bool ParticleFamily;
            internal bool CustomBloom;
            internal bool UnadmittedGraph;
            internal bool QualifiedStandaloneSource;
            internal OriginalAuthoredSubshaderSelectionRule.Context OwnPrograms;
            internal Dictionary<AssetTypeValueField, int[]> InstanceLinks;

            private bool? uiDetail, simpleObjectInstancing, sourceInstancing;

            internal bool HasUiDetail => uiDetail ??= LegacyUiDetailProfile.IsPresent(Tree, SourceVersion, Name);
            internal bool HasSimpleObjectInstancing => simpleObjectInstancing ??= OriginalSimpleObjectInstancingProfile.IsPass(Tree, SourceVersion, Name);
            internal bool HasSourceInstancing => sourceInstancing ??= OriginalSourceInstancingProfile.IsPass(Tree, SourceVersion, Name);

            internal void ReplaceStageRecords(Stage stage, List<AssetTypeValueField> records)
            {
                ReplaceArray(stage.Array, records);
                // Each classification reads the live pass cohort, including other stages.
                uiDetail = simpleObjectInstancing = sourceInstancing = null;
            }

            internal string Name(long index)
            {
                if (!NameMap.TryGetValue(index, out var value))
                    throw new ShaderValidationException("Missing shader name index " + index);
                return value;
            }
            internal long Index(string value)
            {
                // ReadPass guarantees that this map is nonempty and its indices are nonnegative.
                long highest = 0;
                foreach (var pair in NameMap)
                {
                    if (pair.Value == value) return pair.Key;
                    highest = Math.Max(highest, pair.Key);
                }
                var index = checked(highest + 1); RequireLimit(index <= int.MaxValue, "Shader name index overflow");
                NameMap.Add(index, value); AppendPair(Names, value, (int)index); return index;
            }
        }

        // Own the array header and list. Unchanged rows stay read-only across
        // candidates, pass snapshots and the original shader.
        private static AssetTypeValueField CopyArray(AssetTypeValueField field,
            Func<AssetTypeValueField, AssetTypeValueField> copyItem)
            => field.TemplateField.IsArray ? CopyBranch(field, copyItem)
                : CopyBranch(field, child => child.TemplateField.IsArray
                    ? CopyBranch(child, copyItem) : child.Clone());

        private static AssetTypeValueField CopyRows(AssetTypeValueField field)
            => CopyArray(field, static row => row);

        // A structural pass appends/reorders names, replaces stage arrays and
        // can edit tags. It never writes the rest of the authored state.
        private static AssetTypeValueField CopyStructuralPass(AssetTypeValueField pass)
            => CopyBranch(pass, static field => field.FieldName switch
            {
                "m_NameIndices" => CopyRows(field),
                "m_State" => CopyBranch(field, static state => state.FieldName == "m_Tags" ? state.Clone() : state),
                "progVertex" or "progFragment" or "progGeometry" => CopyBranch(field,
                    static stage => stage.FieldName == "m_SubPrograms" ? CopyRows(stage) : stage),
                _ => field
            });

        // MONO profiles have a wider write set. Only the original stage rows
        // are shared there, and each row must be cloned before editing.
        private static AssetTypeValueField CopyMonoPass(AssetTypeValueField pass)
            => CopyBranch(pass, static field => field.FieldName is "progVertex" or "progFragment" or "progGeometry"
                ? CopyBranch(field, static stage => stage.FieldName == "m_SubPrograms" ? CopyRows(stage) : stage.Clone())
                : field.Clone());

        internal static AssetTypeValueField CopyCandidate(AssetTypeValueField tree, bool forMono = false)
        {
            AssetTypeValueField CopySubShaderField(AssetTypeValueField field)
                => field.FieldName == "m_Passes" ? CopyArray(field, forMono ? CopyMonoPass : CopyStructuralPass) : field.Clone();

            AssetTypeValueField CopyFormField(AssetTypeValueField field)
                => field.FieldName == "m_SubShaders" ? CopyArray(field, sub => CopyBranch(sub, CopySubShaderField))
                    : !forMono && field.FieldName == "m_PropInfo" ? field : field.Clone();

            return CopyBranch(tree, field => field.FieldName == "m_ParsedForm"
                ? CopyBranch(field, CopyFormField) : field.Clone());
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags, bool deferProgramTable = false)
            => PatchCore(tree, version, addTags, null, null, deferProgramTable: deferProgramTable);

        // Eligibility is semantic. Avoid competing with the already service-free
        // narrow transform path or inspecting incompatible player/table schemas.
        internal static bool CanTryNativeCamera(AssetTypeValueField tree)
        {
            if (Items(tree, "platforms").Count != 1 || ShaderDependencyRequirements.HasDeclarations(tree)
                || ShaderSerializationSchema.Read(tree).IsPlayer) return false;
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            if (subs.Count != 1) return false;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count != 1 || Number(passes[0], "m_Type") != 0 || Number(passes[0], "m_ProgramMask") != 6
                || LegacyUnlitRule.HasProceduralInstancingVariant(passes[0])) return false;
            bool sps = false, camera = false;
            foreach (var entry in Items(passes[0], "m_NameIndices"))
            {
                string key = Text(entry, "first");
                if (key == Spi || key == Multiview || key == Compatibility || key == CubemapKeyword
                    || key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON") return false;
                if (key == Sps) sps = true;
                if (NativeCameraGlobals.IsSource(key)) camera = true;
            }
            foreach (var pair in Items(Field(Field(passes[0], "m_State"), "m_Tags"), "tags"))
                if (Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                    && Text(pair, "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)) camera = true;
            return sps && camera;
        }

        internal static ShaderRewrite PatchNativeCamera(AssetTypeValueField candidate, AssetTypeValueField original,
            string version, bool deferProgramTable, bool allowNativeDepth = false)
            => PatchCore(candidate, version, false, null, null, deferProgramTable: deferProgramTable,
                preservedSubshader: Items(Field(original, "m_ParsedForm"), "m_SubShaders").Single(), allowNativeDepth: allowNativeDepth);

        private const string NativeDepthTexture = "_CameraDepthTexture";

        private static bool IsNativeDepthRequirement(ShaderRuntimeRequirement requirement)
            => requirement.Kind == "CameraDepthTexture" && requirement.BindingName == NativeDepthTexture;

        private static void RequireNativeDepthState(AssetTypeValueField tree, AssetTypeValueField subshader, Pass pass)
        {
            var queue = Items(Field(subshader, "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("Queue", StringComparison.OrdinalIgnoreCase)).ToArray();
            var zWrite = Field(Field(pass.Tree, "m_State"), "zWrite");
            var zWriteProperty = Text(zWrite, "name");
            Require(queue.Length == 1 && Text(queue[0], "second").Equals("Transparent", StringComparison.OrdinalIgnoreCase)
                && Field(zWrite, "val").AsFloat == 0 && (zWriteProperty == "" || zWriteProperty == "<noninit>"),
                "Native camera depth requires a transparent pass with literal ZWrite Off");
            var immutable = tree["m_NonModifiableTextures"];
            Require(immutable.IsDummy ? !tree.TemplateField.Children.Any(field => field.Name == "m_NonModifiableTextures")
                : Items(tree, "m_NonModifiableTextures").Count == 0, "Native camera depth excludes immutable texture bindings");
        }

        internal static ShaderRewrite PatchInClosure(AssetTypeValueField tree, string version, bool addTags, OriginalShaderDependencyScope.Context context)
            => PatchCore(tree, version, addTags, context, null);

        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            RequireValid(context != null, "Missing unadmitted graph owner context");
            var original = tree.Clone();
            try { return PatchCore(tree, version, addTags, null, context); }
            catch (UnsupportedShaderException) when (context.IndependentOwner)
            {
                // A named fallback may reject standalone conversion even when the
                // complete original draw has a qualified typed native-field proof.
                var typed = original.Clone();
                tree.Children = typed.Children; tree.Value = typed.Value;
                try { return MonoToSpiNativeFieldsRule.PatchInUnadmittedGraph(tree, version, addTags, context); }
                catch (UnsupportedShaderException)
                {
                    var hybrid = original.Clone();
                    tree.Children = hybrid.Children; tree.Value = hybrid.Value;
                    try { return OriginalMonoInstanceBanksRule.PatchTypedNativeCohorts(tree, version, addTags, context); }
                    catch (UnsupportedShaderException) { }
                    tree.Children = original.Children; tree.Value = original.Value;
                    return MonoToSpiNativeFieldsRule.PatchInUnadmittedOriginalBanksGraph(tree, version, addTags, context);
                }
            }
        }

        internal static ShaderRewrite PatchOwnPrograms(AssetTypeValueField tree, string version, bool addTags,
            OriginalAuthoredSubshaderSelectionRule.Context context, bool deferProgramTable = false)
        {
            RequireValid(context != null, "Missing own-program selection context");
            return PatchCore(tree, version, addTags, null, null, context, deferProgramTable: deferProgramTable);
        }

        internal static ShaderRewrite PatchRetainingObjectInstancing(AssetTypeValueField tree, string version, bool addTags, bool deferProgramTable = false)
        {
            Require(HasOriginalObjectInstancingLabel(tree), "Retained object-instancing selection needs an authored INSTANCING_ON selector");
            return PatchCore(tree, version, addTags, null, null, null, true, deferProgramTable: deferProgramTable);
        }

        internal static ShaderRewrite PatchOwnProgramsRetainingObjectInstancing(AssetTypeValueField tree, string version, bool addTags,
            OriginalAuthoredSubshaderSelectionRule.Context context, bool deferProgramTable = false)
        {
            RequireValid(context != null, "Missing own-program selection context");
            Require(HasOriginalObjectInstancingLabel(tree), "Retained object-instancing selection needs an authored INSTANCING_ON selector");
            return PatchCore(tree, version, addTags, null, null, context, true, deferProgramTable: deferProgramTable);
        }

        internal static ShaderRewrite Replay(AssetTypeValueField tree, string version, bool ownPrograms,
            bool retainObjectInstancing, ShaderProgramLayout decodedLayout)
        {
            if (retainObjectInstancing)
                Require(HasOriginalObjectInstancingLabel(tree), "Retained object-instancing selection needs an authored INSTANCING_ON selector");
            var context = ownPrograms ? new OriginalAuthoredSubshaderSelectionRule.Context(tree, version) : null;
            return PatchCore(tree, version, false, null, null, context, retainObjectInstancing, decodedLayout);
        }

        internal static bool HasOriginalObjectInstancingLabel(AssetTypeValueField tree)
            => Items(Field(tree, "m_ParsedForm"), "m_SubShaders").SelectMany(subshader => Items(subshader, "m_Passes"))
                .Any(pass => Items(pass, "m_NameIndices").Any(pair => Text(pair, "first") == "INSTANCING_ON"));

        private static ShaderRewrite PatchCore(AssetTypeValueField tree, string version, bool addTags, OriginalShaderDependencyScope.Context closure,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context graph,
            OriginalAuthoredSubshaderSelectionRule.Context ownPrograms = null, bool retainObjectInstancing = false,
            ShaderProgramLayout replayLayout = null, bool deferProgramTable = false, AssetTypeValueField preservedSubshader = null,
            bool allowNativeDepth = false)
        {
            bool native = preservedSubshader != null, routed = false;
            int nativeBanks = 0;
            var nativeBuffers = native ? new HashSet<string>(StringComparer.Ordinal) : null;
            var nativeFields = native ? new HashSet<string>(StringComparer.Ordinal) : null;
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer, "Player program/parameter serialization requires its separately qualified conversion route");
            var entrySize = schema.EntrySize;
            var keywordField = entrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            // Known malformed input cannot hide behind a missing material field,
            // selector, or other feature rejection in this exact source schema.
            bool knownLayoutValidated = retainObjectInstancing || version == "2018.1.6f1" || version == "2019.3.15f1";
            if (knownLayoutValidated) ShaderInputValidation.ValidateKnownLayout(tree, version, replayLayout);
            bool singlePassBloomFog = LegacySinglePassBloomFogProfile.IsCandidate(tree, version);
            bool bloomFog = !singlePassBloomFog && LegacyBloomFogProfile.IsCandidate(tree, version);
            bool particleFamily = LegacyProceduralParticleProfile.IsOwnerShape(tree, version);
            if (particleFamily) LegacyProceduralParticleProfile.RequireOwner(tree, version);
            bool customBloom = LegacyCustomBloomProfile.IsCandidate(tree, version);
            if (customBloom) LegacyCustomBloomProfile.RequireOwner(tree, version,
                ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version));
            bool fresnelPackedCapture = LegacyFresnelPackedCaptureProfile.IsCandidate(tree, version);
            if (fresnelPackedCapture) LegacyFresnelPackedCaptureProfile.RequireOwner(tree, version,
                ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version));
            bool packedCaptureSibling = LegacyPackedCaptureProfile.IsVersionSiblingCandidate(tree, version);
            if (packedCaptureSibling) LegacyPackedCaptureProfile.RequireVersionSiblingOwner(tree, version);
            var layout = replayLayout;
            UnityProgram[] envelopes = null;
            bool hasCubemap = entrySize == 8 && HasCubemapVariant(subshaders, keywordField);
            if (hasCubemap)
            {
                // Known buffer errors must not hide behind an unsupported keyword,
                // dependency, or camera profile in this newly admitted family.
                layout = layout ?? ShaderProgramLayout.Read(tree, entrySize, version);
                envelopes = new UnityProgram[layout.TargetProgramViews.Count];
                for (int index = 0; index < envelopes.Length; index++)
                {
                    envelopes[index] = UnityProgram.ParseView(layout.TargetProgramViews[index]);
                    var validation = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(envelopes[index].Dxbc);
                    if (validation.RejectionKind != ProgramRejectionKind.Unsupported)
                        RequireProgram(validation.RejectionKind, "Cubemap DXBC: " + string.Join("; ", validation.Diagnostics));
                }
            }
            bool standaloneSource = false;
            if (closure != null) closure.Validate(tree, version);
            else if (graph != null) graph.Validate(tree, version);
            else if (ownPrograms != null) ownPrograms.Validate(tree, version);
            else
            {
                ShaderDependencyRequirements.RequireStandalone(tree, version);
                standaloneSource = true;
            }
            Require(subshaders.Count > 0, "Invalid subshader count");
            RequireLimit(subshaders.Count <= 16, "Invalid subshader count");
            Require(subshaders.All(s => Items(s, "m_Passes").Count > 0), "Invalid shader pass count");
            if (layout == null) layout = ShaderProgramLayout.Read(tree, entrySize, version);
            var originalPasses = subshaders.SelectMany(s => Items(s, "m_Passes")).ToArray();
            bool modeCoexistence = originalPasses.Any(p => UsesPreservedStereoMode(p, layout));
            if (modeCoexistence)
            {
                // Retained stereo modes use the recognized storage shape, not an Editor patch label.
                // Their programs still undergo full known-format validation before cohort selection.
                if (!knownLayoutValidated) ShaderInputValidation.ValidateKnownLayout(tree, version, replayLayout);
                Require(!originalPasses.SelectMany(p => Items(p, "m_NameIndices")).Any(p => Text(p, "first") == Compatibility),
                    "Original stereo-mode coexistence rejects an existing compatibility marker");
            }
            var requirements = new List<ShaderRuntimeRequirement>();
            if (closure != null)
                requirements.Add(new ShaderRuntimeRequirement("OriginalShaderDependencyClosure", "OriginalLocalShaderRoots",
                    "UNFULFILLED native original-Shader dependency ownership, fallback selection, pass scheduling and execution. The typed descriptor identifies original local class48 objects whose entire reachable program closure converted offline. Preserve every original ordered/repeated/signed PPtr, fallback label and object identity. Labels are opaque, not runtime addresses or proof of label-to-root mapping. Do not resolve by Shader.Find, a Shader-name map or host global built-ins. No native resolver or runtime admission is supplied.") { DependencyClosure = closure.Descriptor });
            if (graph != null)
                requirements.Add(graph.IndependentOwner
                    ? new ShaderRuntimeRequirement("UnadmittedOriginalShaderData", "OriginalIndependentShader",
                        "UNFULFILLED exact original native draw data, producers and delivery for this independent offline owner. "
                        + "No fallback or dependency closure is invented. All original shader dependencies passed the standalone gate. "
                        + "Preserved declarations and bytecode reads establish data layout only, not native value availability or runtime admission.")
                    : new ShaderRuntimeRequirement("UnadmittedOriginalShaderGraph", "OriginalExternalShaderRoots",
                    "UNFULFILLED original association, native dependency owners/lifetimes, fallback selection, pass scheduling and execution. "
                    + "The graph artifact records only an exact offline subject/descendant join. Preserve all original ordered/repeated/signed PPtrs. "
                    + "No Shader.Find, label map, host builtin substitution, native ownership qualification or runtime admission is supplied."));
            var passes = new List<Pass>();
            foreach (var subshader in subshaders)
            {
                var shaderPasses = Items(subshader, "m_Passes");
                string precedingCapture = null;
                var declaredNamedCaptures = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                Require(shaderPasses.Count > 0, "Invalid shader pass count");
                RequireLimit(shaderPasses.Count <= 64, "Invalid shader pass count");
                foreach (var pass in shaderPasses)
                {
                    if (Number(pass, "m_Type") == 2)
                    {
                        // Preserve the serialized capture verbatim. It is a render-time side effect,
                        // not an executable program and not an excuse to synthesize a texture read.
                        var name = Text(pass, "m_TextureName");
                        LegacyCapturePassProfile.RequireCapture(pass, entrySize);
                        if (name.Length == 0)
                        {
                            precedingCapture = "_GrabTexture";
                            requirements.Add(fresnelPackedCapture
                                ? LegacyFresnelPackedCaptureProfile.CaptureRequirement(subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass))
                                : LegacyPackedCaptureProfile.CaptureRequirement(subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass)));
                            continue;
                        }
                        if (!declaredNamedCaptures.TryGetValue(name, out var capturePasses))
                            declaredNamedCaptures.Add(name, capturePasses = new List<int>());
                        capturePasses.Add(shaderPasses.IndexOf(pass));
                        precedingCapture = name;
                        var modes = shaderPasses.Count > 1
                            ? Items(Field(Field(shaderPasses[1], "m_State"), "m_Tags"), "tags")
                                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray()
                            : new string[0];
                        bool originalForwardRoute = shaderPasses.Count == 2 && modes.Length == 1
                            && modes[0].Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);
                        if (!originalForwardRoute)
                        {
                            requirements.Add(new ShaderRuntimeRequirement("OriginalNamedCaptureDraw", name,
                                "UNFULFILLED original named capture continuation scheduling. Preserve every serialized capture and executable pass in its original order, state, selectors, targets, draw conditions and native ownership. Convert each complete program family independently; a successful offline rewrite does not authorize URP automatic pass selection, pass omission, capture replacement or runtime registration.", subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass)));
                        }
                        requirements.Add(new ShaderRuntimeRequirement("NamedGrabPass", name,
                            "Preserve this original named capture once per camera frame at the first object using the name, including all prior camera pixels. The capture remains required even without a compiled texture read. A pre-transparent or opaque-texture copy is not equivalent unless first-object ordering is proved. Indices identify the serialized capture, not a native executable pass. Structural conversion does not supply this service.", subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass)));
                        continue;
                    }
                    Require(Number(pass, "m_Type") == 0 && Text(pass, "m_UseName") == "" && Text(pass, "m_TextureName") == "", "UsePass/GrabPass has no fidelity-preserving URP service");
                    bool particlePass = particleFamily && LegacyProceduralParticleProfile.IsPass(pass, version);
                    Require(!LegacyUnlitRule.HasProceduralInstancingVariant(pass) || particlePass, "Procedural instancing is unsupported");
                    if (ownPrograms != null && OriginalStoredPassPrograms.IsOrdinaryEmpty(pass, entrySize))
                    {
                        requirements.Add(OriginalStoredPassPrograms.Requirement(pass, subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass)));
                        continue;
                    }
                    if ((closure != null || graph != null) && PreserveProgramlessMeta(tree, pass, version))
                    {
                        requirements.Add(new ShaderRuntimeRequirement("PreservedProgramlessMetaPass", "Meta",
                            "This original baked Meta record has no programs in any serialized stage or backend and is preserved byte-for-byte, not converted or made executable. Unity 2018.3.10 Meta extracts lightmapping/GI data and is not used for regular rendering. Preserve original pass order, state and selectors; do not schedule this empty record as an executable compatibility pass or infer a baking implementation. All serialized D3D11 programs must be covered by the other genuinely converted passes. Native pass selection remains unfulfilled.", subshaders.IndexOf(subshader), shaderPasses.IndexOf(pass)));
                        continue;
                    }
                    foreach (var stageName in entrySize == 8 ? new[] { "progHull", "progDomain" } : new[] { "progHull", "progDomain", "progRayTracing" })
                        Require(!layout.TargetRecords(pass, stageName).Any(), "Unsupported stage " + stageName);
                    var particleSource = particlePass ? CopyStructuralPass(pass) : null;
                    var mode = OriginalDiffuseInstancingProfile.Mode(pass);
                    var remainingShadowSource = mode == "SHADOWCASTER"
                        && (version == "2018.1.6f1" || version == "2019.3.1f1" || version == "2019.3.2f1" || version == "2019.3.5f1" || version == "2019.3.15f1")
                        ? CopyStructuralPass(pass) : null;
                    var prepassSource = version == "2018.1.6f1" && mode == "PREPASSFINAL" ? CopyStructuralPass(pass) : null;
                    var uiClipSource = version == "2019.4.28f1" ? CopyStructuralPass(pass) : null;
                    var originalPropsSource = version == "2019.3.15f1" && mode == "FORWARDBASE"
                        && Items(pass, "m_NameIndices").Any(pair => Text(pair, "first") == LegacyOriginalPropsValueProfile.Semantic)
                        ? CopyStructuralPass(pass) : null;
                    var context = ReadPass(pass, entrySize, keywordField, layout, modeCoexistence, particlePass, retainObjectInstancing, native);
                    context.SubShaderIndex = subshaders.IndexOf(subshader); context.PassIndex = shaderPasses.IndexOf(pass);
                    context.SourceVersion = version;
                    context.UnadmittedGraph = graph != null;
                    context.OwnPrograms = ownPrograms;
                    if (declaredNamedCaptures.Count != 0)
                        context.DeclaredNamedCaptures = declaredNamedCaptures.ToDictionary(pair => pair.Key,
                            pair => pair.Value.ToArray(), StringComparer.Ordinal);
                    context.BloomFog = bloomFog; context.SinglePassBloomFog = singlePassBloomFog;
                    context.ParticleFamily = particlePass;
                    context.ParticleSource = particleSource;
                    context.RemainingShadowSource = remainingShadowSource;
                    context.PrepassSource = prepassSource;
                    context.UiClipSource = uiClipSource;
                    context.OriginalPropsSource = originalPropsSource;
                    context.CustomBloom = customBloom;
                    context.FresnelPackedCapture = fresnelPackedCapture;
                    context.PackedCapture = !fresnelPackedCapture && shaderPasses.Count == 2 && Number(shaderPasses[0], "m_Type") == 2 && Text(shaderPasses[0], "m_TextureName") == ""
                        && LegacyCapturePassProfile.IsPackedContinuation(pass, schema, context.Name, form);
                    if (!context.PackedCapture && !context.FresnelPackedCapture)
                    {
                        // Keep the established source layout for existing capture families.
                        // New continuations need it only when their original programs use the capture.
                        bool establishedNamedCapture = Number(shaderPasses[0], "m_Type") == 2
                            && Text(shaderPasses[0], "m_TextureName") != ""
                            && (particleFamily || version == "2018.1.6f1" || version == "2019.3.15f1");
                        bool usesPrecedingCapture = precedingCapture != null && context.Stages
                            .SelectMany(stage => stage.Original)
                            .Any(variant => Items(variant.Record, "m_TextureParams")
                                .Any(texture => context.Name(Number(texture, "m_NameIndex")) == precedingCapture));
                        if (establishedNamedCapture)
                            context.NamedCapture = Text(shaderPasses[0], "m_TextureName");
                        else if (usesPrecedingCapture)
                            context.NamedCapture = precedingCapture;
                    }
                    passes.Add(context);
                }
            }
            Require(!retainObjectInstancing || passes.Any(pass => pass.RetainedObjectInstancing),
                "Retained object-instancing selection needs an authored INSTANCING_ON cohort");
            var original = layout.TargetProgramViews;
            envelopes ??= original.Select(UnityProgram.ParseView).ToArray();
            for (var index = 0; index < original.Count; index++)
            {
                RequireValid(LegacyUnlitRule.HasCompatibleEnvelope(schema, envelopes[index].Version), "Subprogram envelope cannot round-trip in the declared Unity schema");
                RequirePreserved(envelopes[index].Encode().AsSpan().SequenceEqual(original[index].Span), "Subprogram envelope cannot round-trip in the declared Unity schema");
            }
            // Simple unlit cubemap variants already have a complete conversion. Keep that route.
            // Only retain complex selectors for separately owned, ordinary Standard draws.
            bool retainLightingCubemaps = hasCubemap && ownPrograms != null && !retainObjectInstancing && !modeCoexistence
                && passes.Any(p => p.Stages.Any(s => s.Variants.Any(v => v.Global.Any(k => p.Name(k) == CubemapKeyword)
                    && v.Global.Any(k => p.Name(k) == "DIRECTIONAL"))));
            if (retainLightingCubemaps && !knownLayoutValidated) ShaderInputValidation.ValidateKnownLayout(tree, version, layout);
            var allRecords = passes.SelectMany(p => p.Stages.SelectMany(s => s.Original)).ToArray();
            if (version == "2018.1.6f1" && passes.Any(p => !p.RetainedObjectInstancing && !OriginalSimpleObjectInstancingProfile.IsPass(p.Tree, version, p.Name)
                && !OriginalSourceInstancingProfile.IsPass(p.Tree, version, p.Name)
                && p.Stages.SelectMany(s => s.Original).Any(v => v.Global.Any(k => p.Name(k) == "INSTANCING_ON"))))
                Require(subshaders.Count == 1 && originalPasses.Length == 1, "Original 2018 MatCap instances require one complete executable pass");
            Require(allRecords.Length > 0, "Shader contains no genuine executable conversions");
            RequireLimit(allRecords.Length <= 2048, "Unreferenced or invalid original program indices");
            RequireValid(allRecords.Select(v => Number(v.Record, "m_BlobIndex")).Distinct().OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count).Select(i => (long)i)), "Unreferenced or invalid original program indices");
            RequireLimit(original.Count + passes.Sum(p => p.Stages.Sum(s => s.Variants.Count)) <= UnityProgramTable.MaximumOutputProgramCount, "Added compatibility programs exceed the 2048-program output limit");
            var propertyRecords = Items(Field(form, "m_PropInfo"), "m_Props");
            // Inspector attributes do not supply shader inputs. Keep every property occurrence
            // unchanged, while the lookup requires identical rendering fields for duplicates.
            var originalPropertyBytes = modeCoexistence || retainObjectInstancing ? Field(form, "m_PropInfo").WriteToByteArray(false) : null;
            var properties = modeCoexistence
                ? ShaderMaterialProperties.ReadOriginal(propertyRecords, version)
                : ShaderMaterialProperties.Read(propertyRecords, version);
            var forwardFamily = LegacyForwardLightingProfile.SelectLayout(tree, version, properties);
            // ReadPass already checked keyword identity and uniqueness. Select one
            // layout for the entire shader before producing any per-stage obligations.
            if (forwardFamily != LegacyForwardLightingProfile.Layout.None && SupportsForwardSelectors(passes, forwardFamily))
                foreach (var pass in passes) pass.ForwardFamily = forwardFamily;
            if (bloomFog) LegacyBloomFogProfile.RequireOwner(tree, properties);
            if (singlePassBloomFog) LegacySinglePassBloomFogProfile.RequireOwner(tree, properties);
            var output = new List<ReadOnlyMemory<byte>>(original);
            var conversions = new List<StageConversionReport>(); var occurrences = new List<StructuralShaderStageOccurrence>(); var runtimeBuffers = new RuntimeBufferPlanCollector();
            foreach (var pass in passes)
            {
                pass.OriginalProperties = Field(Field(form, "m_PropInfo"), "m_Props");
                // Fragment qualification needs the original paired cohort after
                // the vertex stage has appended its compatibility records.
                if (version == "2018.1.6f1" && Items(Field(Field(pass.Tree, "m_State"), "m_Tags"), "tags")
                    .Any(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                        && Text(t, "second").Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)))
                    pass.AdditionalShadowSource = CopyStructuralPass(pass.Tree);
                // Link qualification must not mask a known metadata/envelope inconsistency.
                foreach (var stage in pass.Stages)
                foreach (var variant in stage.Original)
                {
                    var index = Number(variant.Record, "m_BlobIndex"); RequireValid(index >= 0 && index < envelopes.Length, "Invalid subprogram blob index");
                    var envelope = envelopes[(int)index];
                    RequireValid((!pass.PackedCapture || schema.SupportsEnvelope(envelope.Version))
                        && envelope.ProgramType == Number(variant.Record, "m_GpuProgramType")
                        && envelope.Keywords.SequenceEqual(variant.Global.Select(pass.Name)) && envelope.LocalKeywords.SequenceEqual(variant.Local.Select(pass.Name)), "Program metadata/envelope mismatch");
                }
                pass.OriginalDxbc = index => envelopes[index].Dxbc;
                pass.OriginalEnvelopeVersion = index => envelopes[index].Version;
                pass.SourceSchema = schema;
                // Complete original layout, envelope round-trips, record coverage,
                // and this pass's metadata/envelope correspondence passed above.
                pass.QualifiedStandaloneSource = standaloneSource;
                pass.NamedCaptureInputs = ReadDeclaredNamedCaptureInputs(pass, properties);
                if (pass.OriginalPropsSource != null)
                    LegacyOriginalPropsValueProfile.ValidateOriginalPassIfPresent(pass.OriginalPropsSource, version, pass.Name, properties,
                        index => envelopes[checked((int)index)].Dxbc);
                if (pass.RemainingShadowSource != null)
                {
                    if (LegacyOriginalShadowDitherTextureProfile.IsPresent(pass.RemainingShadowSource, version, pass.Name))
                        LegacyOriginalShadowDitherTextureProfile.ValidateOriginalPassIfPresent(pass.RemainingShadowSource, version, pass.Name, properties,
                            index => envelopes[checked((int)index)].Dxbc);
                    else if (LegacyExtendedDitherShadowCasterProfile.IsPresent(pass.RemainingShadowSource, version, pass.Name))
                        LegacyExtendedDitherShadowCasterProfile.ValidateOriginalPassIfPresent(pass.RemainingShadowSource, version, pass.Name, properties,
                            index => envelopes[checked((int)index)].Dxbc);
                    else
                        pass.RemainingShadowVariant = LegacyRemainingShadowCasterProfile.ValidateOriginalPassIfPresent(pass.RemainingShadowSource, version, pass.Name, properties,
                            index => envelopes[checked((int)index)].Dxbc);
                }
                if (version == "2018.1.6f1" && pass.Stages.Where(stage => stage.Kind == 0).SelectMany(stage => stage.Original)
                    .Any(variant => Items(variant.Record, "m_TextureParams").Any(texture => pass.Name(Number(texture, "m_NameIndex")) == "_ShadowMapTexture")))
                {
                    pass.ForwardShadowSource = CopyStructuralPass(pass.Tree);
                }
                if (LegacyRetainedForwardShadowProfile.RequiresRetainedPass(pass.Tree, schema, pass.Name, properties,
                    pass.OwnPrograms != null))
                    pass.RetainedForwardShadowSource = pass.ForwardShadowSource ?? CopyStructuralPass(pass.Tree);
                RequireInstanceLinks(pass, envelopes, properties);
                if (pass.SinglePassBloomFog) LegacySinglePassBloomFogProfile.ValidateLinks(pass.Tree, pass.Name, pass.OriginalDxbc,
                    (record, stage, stereo) => Plan(record, stage, stereo, false, pass, properties, new List<BufferBindingEdit>(), new HashSet<string>(), new RuntimeBufferPlanCollector(), new List<ShaderRuntimeRequirement>(), envelopes[(int)Number(record, "m_BlobIndex")].Dxbc, out _));
                if (pass.PackedCapture)
                {
                    LegacyPackedCaptureProfile.RequireCohort(pass.Tree, pass.SourceVersion, pass.SourceSchema, pass.Name);
                    requirements.Add(LegacyPackedCaptureProfile.DrawRequirement(pass.SubShaderIndex, pass.PassIndex, pass.SourceVersion));
                }
                if (pass.FresnelPackedCapture)
                    requirements.Add(LegacyFresnelPackedCaptureProfile.DrawRequirement(pass.SubShaderIndex, pass.PassIndex, pass.SourceVersion));
                bool uiDetail = pass.HasUiDetail;
                if (uiDetail)
                {
                    Require(subshaders.Count == 1 && originalPasses.Length == 1, "Original UI Detail requires one complete executable pass");
                    LegacyUiDetailProfile.RequireCohort(pass.Tree, pass.Name);
                    requirements.Add(LegacyUiDetailProfile.DrawRequirement(pass.SubShaderIndex, pass.PassIndex));
                }
                long cubeIndex = -1;
                if (retainLightingCubemaps)
                    foreach (var pair in pass.NameMap)
                        if (pair.Value == CubemapKeyword) cubeIndex = pair.Key;
                bool retainedCubemap = false;
                foreach (var stage in pass.Stages)
                {
                    var records = new List<AssetTypeValueField>(stage.Variants.Count + (native ? 0 : stage.Array.Children.Count));
                    if (!native) records.AddRange(stage.Array.Children);
                    if (cubeIndex >= 0 && stage.Variants.Any(v => v.Global.Contains(cubeIndex)))
                    {
                        RequireOrdinarySiblings(stage, cubeIndex);
                        retainedCubemap = true;
                    }
                    foreach (var variant in stage.Variants.Where(v => !v.Stereo).Concat(stage.Stereo))
                    {
                        if (cubeIndex >= 0 && variant.Global.Contains(cubeIndex)) continue;
                        var source = variant.Record;
                        var envelope = envelopes[(int)Number(source, "m_BlobIndex")];
                        var edits = new List<BufferBindingEdit>(); var arrays = new HashSet<string>(StringComparer.Ordinal);
                        RequireLimit(variant.Global.Length + variant.Local.Length < 256, "Compatibility keyword would exceed the variant keyword limit");
                        var cubemap = variant.Global.Concat(variant.Local).Any(k => pass.Name(k) == CubemapKeyword);
                        if (cubemap)
                            Require(entrySize == 8 && (stage.Kind == 0 || stage.Kind == 1) && variant.Local.Length == 0
                                && variant.Global.All(k => pass.Name(k) == CubemapKeyword || variant.Stereo && pass.Name(k) == Sps
                                    || pass.Name(k) == "SOFTPARTICLES_ON"),
                                "Unsupported stereo-cubemap version, stage, or keyword combination");
                        var stageBuffers = runtimeBuffers.CreateScope();
                        var plan = Plan(source, stage.Kind, variant.Stereo, cubemap, pass, properties, edits, arrays, stageBuffers, requirements, envelope.Dxbc, out bool surfaceMetaValidated);
                        stageBuffers.RequireCompatibleBindings();
                        var record = native ? source.Clone() : CopyCompatibilityRecord(source, keywordField, edits.Count != 0, arrays.Count != 0);
                        var globals = native ? NativeCameraGlobals.Merge(record, pass.Name, pass.Index, edits, envelope.Version) : null;
                        if (native)
                            NativeCameraGlobals.CollectInputs(record, pass.Name, properties, nativeBuffers, nativeFields);
                        if (globals != null) nativeBanks += edits.Count(e => e.ReplacementGroup != null && NativeCameraGlobals.IsSource(e.SourceName));
                        var bindings = UnityBindings.Rewrite(envelope, source, pass.Name, edits, arrays, plan.ProceduralParticle);
                        var converted = globals == null ? D3D11ProgramRetargeter.Convert(envelope.Dxbc, plan)
                            : D3D11ProgramRetargeter.ConvertWithNativeGlobals(envelope.Dxbc, plan, globals);
                        RequireProgram(converted.RejectionKind, (stage.Kind == 1 ? "Vertex" : stage.Kind == 0 ? "Fragment" : "Geometry") + " DXBC: " + string.Join("; ", converted.Diagnostics));
                        RequireValid(converted.Report.VersionToken == MetadataVersionToken(stage.Kind, Number(source, "m_GpuProgramType")),
                            "GPU program metadata differs from the preserved DXBC shader model");
                        // Keep all known malformed/resource checks, including shader-model
                        // agreement, ahead of narrower Meta control-use qualification.
                        if (!surfaceMetaValidated)
                            LegacyMetaPassProfile.ValidateProgramIfPresent(source, stage.Kind, variant.Stereo, version, pass.Tree, pass.Name, envelope.Dxbc);
                        if (uiDetail) LegacyUiDetailProfile.ValidateProgram(source, stage.Kind, pass.Name, envelope.Dxbc, converted.Report);
                        if (pass.PackedCapture) LegacyPackedCaptureProfile.ValidateProgram(stage.Kind, envelope.Dxbc, converted.Report);
                        if (pass.FresnelPackedCapture) LegacyFresnelPackedCaptureProfile.ValidateProgram(stage.Kind, envelope.Dxbc, converted.Report);
                        if (pass.BloomFog && pass.PassIndex == 0) LegacyBloomFogProfile.ValidateProgram(stage.Kind, variant.Stereo, envelope.Dxbc, converted.Report);
                        if (pass.SinglePassBloomFog) LegacySinglePassBloomFogProfile.ValidateProgram(stage.Kind, variant.Stereo, envelope.Dxbc, converted.Report);
                        if (pass.CustomBloom) LegacyCustomBloomProfile.ValidateProgram(stage.Kind, envelope.Dxbc, converted.Report);
                        if (converted.Report.WritesFragmentDepth)
                            requirements.Add(new ShaderRuntimeRequirement("FragmentDepthOutput", "SV_Depth",
                                "Unfulfilled depth-target and scheduling obligation: preserve this original pass's depth convention, depth/stencil attachment (including the correct SPI eye slice), viewport depth range, comparison/write state, draw conditions and timing. The original scalar depth writes, arithmetic and discard/control paths are retained; do not replace them with interpolated position depth or a color-only draw. No native depth-target service or runtime admission is supplied.",
                                pass.SubShaderIndex, pass.PassIndex));
                        converted.Report.AssociatePrograms((int)Number(source, "m_BlobIndex"), envelope.Dxbc, converted.Program);
                        var keywords = new string[envelope.Keywords.Length + (native ? 0 : 1)];
                        for (int index = 0; index < envelope.Keywords.Length; index++)
                        {
                            var keyword = envelope.Keywords[index];
                            keywords[index] = keyword == Sps ? Spi : keyword;
                        }
                        if (!native) keywords[keywords.Length - 1] = Compatibility;
                        var target = envelope.WithVariant(converted.Program, bindings, keywords);
                        foreach (var edit in edits) if (edit.ReplacementGroup == null) ApplyBufferEdit(record, pass, edit);
                        foreach (var texture in Items(record, "m_TextureParams").Where(t => arrays.Contains(pass.Name(Number(t, "m_NameIndex"))))) SetNumber(Field(texture, "m_Dim"), 5);
                        foreach (var keyword in Items(record, keywordField)) if (Number(keyword) == pass.StereoIndex) SetNumber(keyword, pass.SpiIndex);
                        if (native)
                        {
                            bool depthInputs = allowNativeDepth && requirements.Count != 0 && requirements.All(IsNativeDepthRequirement)
                                && (arrays.Count == 0 || stage.Kind == 0 && variant.Stereo && arrays.Count == 1
                                    && arrays.Contains(NativeDepthTexture));
                            Require(!OriginalSourceInlineSamplers.HasOpaqueDescriptor(source) && stageBuffers.Snapshot().Count == 0
                                && (requirements.Count == 0 && arrays.Count == 0 || depthInputs),
                                "Native camera stage needs additional producers");
                            UnityBindings.Validate(target, record, pass.Name);
                            var bounds = D3D11ProgramRetargeter.ValidateConstantBufferAccesses(target.Dxbc);
                            RequireProgram(bounds.RejectionKind, "Native camera binding: " + string.Join("; ", bounds.Diagnostics));
                        }
                        else
                        {
                            var marker = Items(stage.Stereo[0].Record, keywordField)[0].Clone(); SetNumber(marker, pass.CompatibilityIndex);
                            var keywordArray = Array(Field(record, keywordField));
                            keywordArray.Children.Add(marker);
                            keywordArray.AsArray = new AssetTypeArrayInfo(keywordArray.Children.Count);
                        }
                        SetNumber(Field(record, "m_BlobIndex"), output.Count);
                        if (variant.Stereo) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements")
                            | (1L << 11) | (stage.Kind == 1 ? 1L << 21 : 0) | (arrays.Count > 0 ? 1L << 10 : 0));
                        if (native)
                        {
                            records.Add(record); output.Add(target.Encode()); conversions.Add(converted.Report);
                            continue;
                        }
                        RequireValid(variant.IsAtSourceIndex(stage), "Structural source occurrence is absent from its authored stage");
                        var occurrence = new StructuralShaderStageOccurrence(pass.SubShaderIndex, pass.PassIndex,
                            converted.Report.Stage, variant.Stereo, checked((int)Number(source, "m_BlobIndex")), output.Count,
                            variant.SourceIndex, records.Count, source.WriteToByteArray(false), record.WriteToByteArray(false), stageBuffers.Snapshot());
                        occurrences.Add(occurrence);
                        if (OriginalSourceInlineSamplers.HasOpaqueDescriptor(source))
                            requirements.Add(new ShaderRuntimeRequirement("OriginalStructuralInlineSampler",
                                "OriginalStructuralSamplers:" + output.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                "UNFULFILLED exact original encoded inline-sampler state for this source/added occurrence. Preserve every signed descriptor bit, ordered serialized entry, slot, compiled sampler declaration, unchanged Unity-envelope binding and native state/ownership/lifetime. Descriptor zero is retained source data, not permission to substitute a default sampler. No filter/address/comparison interpretation, replacement, generic provider, state precedence, native producer or runtime admission is supplied.",
                                pass.SubShaderIndex, pass.PassIndex)
                                { StructuralInlineSampler = new OriginalStructuralInlineSamplerData(occurrence, OriginalSourceInlineSamplers.Read(source)) });
                        records.Add(record); output.Add(target.Encode()); conversions.Add(converted.Report);
                    }
                    pass.ReplaceStageRecords(stage, records);
                }
                if (retainedCubemap)
                    requirements.Add(new ShaderRuntimeRequirement("RetainedStereoCubemapSelection", CubemapKeyword,
                        "Original cubemap variants remain unchanged. Only a separately proved ordinary camera pass may use the appended variants.",
                        pass.SubShaderIndex, pass.PassIndex));
                ReplaceArray(pass.Names, pass.Names.Children.OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                var tags = Items(Field(Field(pass.Tree, "m_State"), "m_Tags"), "tags");
                var lightModes = tags.Where(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "second")).ToArray();
                Require(lightModes.Length <= 1, "Duplicate pass LightMode tags");
                var mode = lightModes.SingleOrDefault() ?? "";
                if (native && mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = tags.Single(p => Text(p, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase));
                    Field(tag, "second").AsString = mode = "UniversalForwardOnly";
                    routed = true;
                }
                if (mode != "" && !new[] { "SRPDEFAULTUNLIT", "UNIVERSALFORWARD", "UNIVERSALFORWARDONLY" }.Contains(mode.ToUpperInvariant()))
                    requirements.Add(new ShaderRuntimeRequirement("PassRouting", mode, "Schedule the original pass explicitly; stock URP forward drawing does not route this legacy LightMode. No lighting or pass-equivalence substitution was performed.", pass.SubShaderIndex, pass.PassIndex));
                if (mode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase))
                    requirements.Add(new ShaderRuntimeRequirement("LegacyShadowCaster", mode,
                        "This authored pass is a shadow draw, not forward color. Preserve its light-view/projection, target, bias and draw conditions through a verified shadow service. The reported main-camera MONO/SPI buffer profiles do not by themselves fulfill shadow rendering.", pass.SubShaderIndex, pass.PassIndex));
                if (passes.Count > 1) requirements.Add(new ShaderRuntimeRequirement("PassScheduling", mode, "Preserve this shader's authored multipass order, render states, and draw conditions. A single URP forward draw is not equivalent.", pass.SubShaderIndex, pass.PassIndex));
            }
            if (retainLightingCubemaps)
                foreach (var retained in requirements.Where(r => r.Kind == "RetainedStereoCubemapSelection"))
                    Require(requirements.Any(r => r.Kind == "LegacyStandardLightingProducer" && r.SubShaderIndex == retained.SubShaderIndex
                        && r.PassIndex == 0), "Retained cubemap selectors require a qualified Standard lighting owner in each affected subshader");
            bool nativeDepth = native && allowNativeDepth && requirements.Count != 0 && requirements.All(IsNativeDepthRequirement);
            if (native)
            {
                Require(nativeBanks != 0 && (requirements.Count == 0 || nativeDepth) && !modeCoexistence && !retainObjectInstancing
                    && passes.Count == 1 && !layout.IsMixed, "Not an independently drawable native camera pass");
                if (nativeDepth)
                {
                    RequireNativeDepthState(tree, preservedSubshader, passes[0]);
                    Require(!properties.ContainsKey(NativeDepthTexture), "Native camera depth excludes authored Shader properties");
                    nativeFields.Add(NativeDepthTexture);
                    requirements.Clear();
                    requirements.Add(new ShaderRuntimeRequirement("CameraDepthTexture", NativeDepthTexture,
                        "Provide the current resolved URP camera depth before native transparents. This sole color pass samples Texture2D in MONO and the matching two-eye array in SPI.",
                        passes[0].SubShaderIndex, passes[0].PassIndex));
                }
                AddTag(Field(subshaders[0], "m_Tags"), "RenderPipeline", "UniversalPipeline");
                ReplaceArray(Array(Field(form, "m_SubShaders")), new List<AssetTypeValueField> { subshaders[0], preservedSubshader });
            }
            else requirements.Add(new ShaderRuntimeRequirement("MaterialKeyword", Compatibility, "Enable this keyword only on consumer-owned material copies to select the added URP compatibility MONO/SPI programs. Without it, the preserved original legacy variants remain selected."));
            if (retainObjectInstancing)
                requirements.Add(new ShaderRuntimeRequirement("RetainedObjectInstancingSelection", Compatibility,
                    "UNFULFILLED native non-object-instanced compatibility selection and dispatch. Every original INSTANCING_ON record/program stays unchanged and is excluded from the added compatibility sources. First prove the consumer is using the ordinary non-object-instanced source path; preserving instance programs is not equivalence evidence or permission to redirect an authored instance draw. On consumer-owned copies preserve non-object-instanced dispatch and disabled INSTANCING_ON, PROCEDURAL_INSTANCING_ON and DOTS_INSTANCING_ON states through every actual draw. Use only the proved ordinary compatibility MONO or SPI cohort for the active camera. Camera stereo eye instancing is distinct from object instancing. Retained instance arrays, base-instance interpretation and source native inputs are not reconstructed or supplied. No original instanced execution or native admission is authorized.")
                {
                    ObjectInstancingSelection = new RetainedObjectInstancingSelectionData(version, originalPropertyBytes,
                        passes.Where(pass => pass.RetainedObjectInstancing).SelectMany(pass => pass.Stages.SelectMany(stage =>
                            stage.Original.Where(variant => variant.ObjectInstanced).Select(variant =>
                            {
                                int index = checked((int)Number(variant.Record, "m_BlobIndex"));
                                int record = variant.SourceIndex;
                                RequirePreserved(variant.IsAtSourceIndex(stage) && !occurrences.Any(occurrence => occurrence.SubShaderIndex == pass.SubShaderIndex
                                    && occurrence.PassIndex == pass.PassIndex && occurrence.Stage == (stage.Kind == 1 ? "Vertex" : "Fragment")
                                    && occurrence.OriginalRecordIndex == record),
                                    "A retained object-instanced record became a compatibility conversion source");
                                return new RetainedObjectInstancingStageData(pass.SubShaderIndex, pass.PassIndex,
                                    stage.Kind == 1 ? "Vertex" : "Fragment", OriginalMode(variant.Mode),
                                    checked((int)variant.HardwareTier), checked((int)Number(variant.Record, "m_GpuProgramType")), index, record,
                                    variant.Global.Select(pass.Name), variant.Local.Select(pass.Name), variant.Record.WriteToByteArray(false),
                                    original[index].ToArray(), envelopes[index].Dxbc);
                            }))),
                        occurrences.Where(occurrence => passes.Any(pass => pass.RetainedObjectInstancing
                            && pass.SubShaderIndex == occurrence.SubShaderIndex && pass.PassIndex == occurrence.PassIndex)))
                });
            if (passes.Any(p => p.ModeCoexistence))
                requirements.Add(new ShaderRuntimeRequirement("OriginalStereoModeSelection", Compatibility,
                    "Unfulfilled native selection/dispatch obligation: only consumer-owned material copies may enable ASSET_PIPELINE_COMPATIBILITY. Select appended compatibility MONO with STEREO_INSTANCING_ON disabled, or appended compatibility SPI with it enabled; disable UNITY_SINGLE_PASS_STEREO and STEREO_MULTIVIEW_ON in both cases. Preserve every original unmarked MONO/SPS/SPI/multiview mode. Original SPI/multiview execution was not converted or proved. Reject runtime registration until native keyword selection and stage dispatch are proved.")
                {
                    StereoModeSelection = new OriginalStereoModeSelectionData(version, originalPropertyBytes,
                        passes.Where(pass => pass.ModeCoexistence).SelectMany(pass => pass.Stages.SelectMany(stage => stage.Original.Select(variant =>
                        {
                            string kind = stage.Kind == 1 ? "Vertex" : stage.Kind == 0 ? "Fragment" : "Geometry";
                            int originalIndex = checked((int)Number(variant.Record, "m_BlobIndex"));
                            int recordIndex = variant.SourceIndex;
                            var compatibility = occurrences.SingleOrDefault(occurrence => occurrence.SubShaderIndex == pass.SubShaderIndex
                                && occurrence.PassIndex == pass.PassIndex && occurrence.Stage == kind
                                && occurrence.OriginalRecordIndex == recordIndex);
                            bool source = !variant.ObjectInstanced && (variant.Mode == StereoMode.Mono || variant.Mode == StereoMode.Sps);
                            RequirePreserved(variant.IsAtSourceIndex(stage) && (compatibility != null) == source,
                                "Original stereo-mode record has no exact compatibility occurrence association");
                            return new OriginalStereoModeStageData(pass.SubShaderIndex, pass.PassIndex, kind,
                                OriginalMode(variant.Mode),
                                checked((int)variant.HardwareTier), checked((int)Number(variant.Record, "m_GpuProgramType")), originalIndex, recordIndex,
                                variant.Global.Select(pass.Name), variant.Local.Select(pass.Name), variant.Record.WriteToByteArray(false),
                                original[originalIndex].ToArray(), envelopes[originalIndex].Dxbc, compatibility);
                        }))))
                });
            if (addTags)
            {
                foreach (var subshader in subshaders) AddTag(Field(subshader, "m_Tags"), "RenderPipeline", "UniversalPipeline");
                foreach (var pass in passes) AddTag(Field(Field(pass.Tree, "m_State"), "m_Tags"), "LIGHTMODE", "SRPDEFAULTUNLIT");
            }
            ShaderProgramLayout deferred = null;
            if (replayLayout != null) layout.ValidateReplacementSize(output);
            else if (layout.TryDeferWrite(output, deferProgramTable)) deferred = layout;
            else layout.WriteViews(output);
            if (modeCoexistence || retainObjectInstancing)
                RequirePreserved(originalPropertyBytes.SequenceEqual(Field(form, "m_PropInfo").WriteToByteArray(false)),
                    "Preserved-selector conversion changed authored property metadata");
            var uniqueRequirements = requirements.GroupBy(r => r.Kind + "\0" + r.BindingName + "\0" + r.SubShaderIndex + "\0" + r.PassIndex + "\0" + r.Detail + "\0" + r.NativeBuffer?.LayoutId
                + "\0" + r.InstanceStage?.OriginalProgramIndex + "\0" + r.UserUniform?.Register + "\0" + r.UserUniform?.GroupMetadataSha256, StringComparer.Ordinal).Select(g => g.First()).ToList().AsReadOnly();
            var bufferSummary = RuntimeBufferPlanAggregation.Create(occurrences.SelectMany(occurrence => occurrence.RuntimeBufferPlans));
            var report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count, new List<ConversionReport>().AsReadOnly(), conversions.AsReadOnly(), bufferSummary.Plans, uniqueRequirements,
                structuralStageOccurrences: native ? null : new StructuralShaderStageOccurrences(version, occurrences));
            if (native) report.NativeUrpCamera = new NativeUrpCameraReport(routed, nativeBanks, nativeBuffers, nativeFields, nativeDepth);
            OriginalSourceInlineSamplers.VerifyStructural(tree, report);
            return new ShaderRewrite { OriginalProgramViews = original, OutputProgramViews = new ProgramEntries(output), Report = report, DeferredProgramTable = deferred };
        }

        private static void RequireOrdinarySiblings(Stage stage, long cubeIndex)
        {
            Require(stage.Kind == 0 || stage.Kind == 1, "Retained lighting cubemaps require vertex or fragment selectors");
            // Keep the eye keyword in the key. A MONO record cannot stand in for an SPS sibling.
            var ordinary = new HashSet<(long, string)>();
            foreach (var variant in stage.Variants)
                if (!variant.Global.Contains(cubeIndex))
                    ordinary.Add((Number(variant.Record, "m_GpuProgramType"), variant.Family(cubeIndex)));
            foreach (var variant in stage.Variants)
                if (variant.Global.Contains(cubeIndex))
                    Require(variant.Local.Length == 0 && ordinary.Contains((Number(variant.Record, "m_GpuProgramType"), variant.Family(cubeIndex))),
                        "A retained lighting cubemap has no ordinary sibling with the same features, eye, tier and shader model");
        }

        private static bool HasCubemapVariant(IReadOnlyList<AssetTypeValueField> subshaders, string keywordField)
        {
            foreach (var pass in subshaders.SelectMany(s => Items(s, "m_Passes")))
            {
                var names = new HashSet<long>(Items(pass, "m_NameIndices").Where(p => Text(p, "first") == CubemapKeyword).Select(p => Number(p, "second")));
                if (names.Count == 0) continue;
                if (new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                    .SelectMany(stage => Items(Field(pass, stage), "m_SubPrograms"))
                    .Any(record => Items(record, keywordField).Any(k => names.Contains(Number(k))))) return true;
            }
            return false;
        }

        private static Pass ReadPass(AssetTypeValueField tree, int entrySize, string keywordField, ShaderProgramLayout layout, bool modeCoexistence, bool particleFamily, bool retainObjectInstancing = false, bool native = false)
        {
            var names = Array(Field(tree, "m_NameIndices")); var map = new Dictionary<long, string>(); var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in names.Children)
            { var index = Number(pair, "second"); var value = Text(pair, "first"); RequireValid(index >= 0 && index < int.MaxValue && !map.ContainsKey(index) && values.Add(value), "Invalid shader name indices"); map.Add(index, value); }
            var pass = new Pass { Tree = tree, Names = names, NameMap = map, Stages = new List<Stage>() };
            var activeKeywords = layout.IsMixed ? new HashSet<string>(layout.TargetKeywords(tree).Select(pass.Name), StringComparer.Ordinal) : values;
            pass.ModeCoexistence = modeCoexistence;
            var stereo = map.Where(p => p.Value == Sps).ToArray();
            if (pass.ModeCoexistence) Require(stereo.Length == 1, "Original stereo-mode coexistence requires a global SPS selector");
            else Require(stereo.Length == 1 && !activeKeywords.Contains(Spi) && !activeKeywords.Contains(Compatibility), "Missing SPS keyword or already-converted metadata");
            pass.StereoIndex = stereo[0].Key; pass.SpiIndex = pass.Index(Spi);
            pass.NativeCamera = native;
            pass.CompatibilityIndex = native ? -1 : pass.Index(Compatibility);
            foreach (var descriptor in new[] { Tuple.Create("progVertex", 1), Tuple.Create("progFragment", 0), Tuple.Create("progGeometry", 2) })
            {
                var array = Array(Field(Field(tree, descriptor.Item1), "m_SubPrograms"));
                if (!array.Children.Any(layout.IsTarget)) { Require(descriptor.Item2 == 2, "Missing vertex or fragment programs"); continue; }
                RequireLimit(array.Children.Count <= 1024, "Stage variant limit exceeded");
                var variants = new List<Variant>();
                for (int sourceIndex = 0; sourceIndex < array.Children.Count; sourceIndex++)
                {
                    var record = array.Children[sourceIndex];
                    if (!layout.IsTarget(record)) continue;
                    var global = Items(record, keywordField).Select(Number).ToArray(); var local = entrySize == 8 ? new long[0] : Items(record, "m_LocalKeywordIndices").Select(Number).ToArray();
                    var all = global.Concat(local).Select(pass.Name).ToArray();
                    RequireLimit(all.Length <= 256, "Invalid variant keywords");
                    RequireValid(all.Distinct(StringComparer.Ordinal).Count() == all.Length && all.All(k => k.Length != 0), "Invalid variant keywords");
                    if (retainObjectInstancing && all.Contains("INSTANCING_ON"))
                    {
                        Require(!all.Any(k => k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON")
                            && !all.Any(k => modeCoexistence ? IsStereoKeyword(k) && k != Sps && k != Spi && k != Multiview
                                : k == Spi || k == Multiview)
                            && !local.Select(pass.Name).Any(k => k == "INSTANCING_ON" || IsStereoKeyword(k)),
                            "Retained object-instancing selection needs global INSTANCING_ON and valid camera selectors");
                        RequireValid(Field(tree, "m_HasInstancingVariant").AsBool,
                            "Retained object-instancing selector has no authored pass capability");
                    }
                    else if (pass.ModeCoexistence)
                    {
                        Require(!all.Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON"), "Original stereo-mode coexistence does not support object/procedural/DOTS instancing");
                        Require(!all.Any(k => IsStereoKeyword(k) && k != Sps && k != Spi && k != Multiview), "Unknown original stereo-mode keyword");
                        Require(!local.Select(pass.Name).Any(IsStereoKeyword), "Original engine stereo-mode keywords must be global");
                    }
                    else Require(!all.Any(k => k == "INSTANCING_ON" || k == "PROCEDURAL_INSTANCING_ON" || k == "DOTS_INSTANCING_ON" || k == Multiview)
                        || layout.SourceVersion == "2019.4.28f1" && (descriptor.Item2 == 0 || descriptor.Item2 == 1)
                            && local.Length == 0 && (OriginalObjectInstancingProfile.IsShadowFamily(tree, all) || OriginalDiffuseInstancingProfile.IsFamily(tree, all))
                        || (descriptor.Item2 == 0 || descriptor.Item2 == 1) && OriginalSpriteInstancingProfile.IsPass(tree, layout.SourceVersion, pass.Name)
                        || (descriptor.Item2 == 0 || descriptor.Item2 == 1) && OriginalSourceInstancingProfile.IsPass(tree, layout.SourceVersion, pass.Name)
                        || layout.SourceVersion == "2018.1.6f1" && (descriptor.Item2 == 0 || descriptor.Item2 == 1)
                            && local.Length == 0 && OriginalMatCapInstancingProfile.IsFamily(tree, all)
                        || (layout.SourceVersion == "2018.1.6f1" || layout.SourceVersion == "2019.3.15f1") && (descriptor.Item2 == 0 || descriptor.Item2 == 1)
                            && OriginalSimpleObjectInstancingProfile.IsFamily(tree, all)
                        || (descriptor.Item2 == 0 || descriptor.Item2 == 1) && OriginalMaterialInstancingProfile.IsPass(tree, layout.SourceVersion, pass.Name)
                            && OriginalMaterialInstancingProfile.IsFamily(tree, all, descriptor.Item2)
                        || particleFamily && LegacyProceduralParticleProfile.AllowsSelector(tree, layout.SourceVersion, descriptor.Item2,
                            global.Select(pass.Name).ToArray(), local.Select(pass.Name).ToArray()),
                        "Object/procedural instancing or multiview requires a separate verified rule");
                    MetadataVersionToken(descriptor.Item2, Number(record, "m_GpuProgramType"));
                    var tier = Number(record, "m_ShaderHardwareTier");
                    Require(tier >= 0 && tier <= 3, "Unsupported original stereo-mode hardware tier");
                    Require(!local.Contains(pass.StereoIndex), "The engine stereo keyword must be global");
                    var mode = global.Contains(pass.StereoIndex) ? StereoMode.Sps : StereoMode.Mono;
                    if (pass.ModeCoexistence)
                    {
                        var modes = global.Select(pass.Name).Where(k => k == Sps || k == Spi || k == Multiview).ToArray();
                        Require(modes.Length <= 1, "Simultaneous original stereo-mode keywords are unsupported");
                        mode = modes.Length == 0 ? StereoMode.Mono : modes[0] == Sps ? StereoMode.Sps : modes[0] == Spi ? StereoMode.Spi : StereoMode.Multiview;
                    }
                    variants.Add(new Variant(record, sourceIndex, global, local, tier, mode,
                        global.Any(index => pass.Name(index) == "INSTANCING_ON")));
                }
                var original = variants;
                // Prove camera coverage with the object selector still present. Only
                // then compare object draws to ordinary draws in the MONO/SPS pairs.
                if (pass.ModeCoexistence) variants = SelectModeCohort(original, pass, descriptor.Item2, descriptor.Item1);
                if (retainObjectInstancing && original.Any(variant => variant.ObjectInstanced))
                {
                    Require(descriptor.Item2 == 0 || descriptor.Item2 == 1,
                        "Retained object-instancing selection excludes geometry stages");
                    RequireRetainedObjectInstancingCohorts(variants, pass, descriptor.Item2, descriptor.Item1);
                    pass.RetainedObjectInstancing = true;
                    variants = variants.Where(variant => !variant.ObjectInstanced).ToList();
                }
                var sps = variants.Where(v => v.Stereo).ToList();
                if (!pass.ModeCoexistence)
                    Require(HasPairedFamilies(variants, sps, pass.StereoIndex), "Unpaired or ambiguous mono/SPS feature family in " + descriptor.Item1);
                pass.Stages.Add(new Stage { Kind = descriptor.Item2, Array = array, Original = original, Variants = variants, Stereo = sps });
            }
            ShaderHardwareTierPairing.RequireStageCoverage(pass.Stages.Single(s => s.Kind == 1).Variants,
                pass.Stages.Single(s => s.Kind == 0).Variants, v => v.HardwareTier, v => v.Global, v => v.Local);
            if (pass.Stages.SelectMany(s => s.Original).Any(v => v.Global.Concat(v.Local).Any(i => pass.Name(i) == "INSTANCING_ON")))
            {
                if (!pass.RetainedObjectInstancing && layout.SourceVersion == "2018.1.6f1" && !OriginalSimpleObjectInstancingProfile.IsPass(tree, layout.SourceVersion, pass.Name)
                    && !OriginalSourceInstancingProfile.IsPass(tree, layout.SourceVersion, pass.Name)) OriginalMatCapInstancingProfile.RequireCohort(tree, pass.Name);
                if (!pass.RetainedObjectInstancing && OriginalDiffuseInstancingProfile.Mode(tree) == "SHADOWCASTER") OriginalObjectInstancingProfile.RequirePassCohort(tree, pass.Name);
                else Require(pass.Stages.All(s => s.Kind == 0 || s.Kind == 1), "Original instance carrier does not support geometry stages");
            }
            return pass;
        }

        private static bool HasPairedFamilies(List<Variant> variants, List<Variant> stereo, long stereoIndex)
        {
            if (variants.Count - stereo.Count != stereo.Count) return false;
            var unmatched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var variant in variants)
                if (!variant.Stereo && !unmatched.Add(variant.Family(stereoIndex))) return false;
            foreach (var variant in stereo)
                if (!unmatched.Remove(variant.Family(stereoIndex))) return false;
            return true;
        }

        private static void RequireInstanceLinks(Pass pass, UnityProgram[] envelopes, Dictionary<string, AssetTypeValueField> properties)
        {
            if (pass.RetainedObjectInstancing)
            {
                RequirePreserved(pass.Stages.All(stage => stage.Variants.All(variant => !variant.ObjectInstanced)),
                    "A retained object-instanced record reached compatibility conversion");
                return;
            }
            var vertices = pass.Stages.Where(s => s.Kind == 1).SelectMany(s => s.Original).Where(v => v.Global.Any(i => pass.Name(i) == "INSTANCING_ON")).ToArray();
            var fragments = pass.Stages.Where(s => s.Kind == 0).SelectMany(s => s.Original).Where(v => v.Global.Any(i => pass.Name(i) == "INSTANCING_ON")).ToArray();
            if (vertices.Length == 0 && fragments.Length == 0 || OriginalDiffuseInstancingProfile.Mode(pass.Tree) == "SHADOWCASTER") return;
            Require(pass.SourceVersion == "2019.4.28f1" || pass.SourceVersion == "2018.1.6f1" || pass.SourceVersion == "2019.3.15f1" || pass.SourceVersion == "2019.3.2f1", "Unqualified instance-link source version");
            Require(vertices.Length > 0, "Original instance carrier has no producer cohort");
            Require(fragments.Length > 0, "Original instance carrier has no consumer cohort");
            string Selector(Variant v, bool vertex) => Number(v.Record, "m_ShaderHardwareTier") + ":"
                + string.Join(",", v.Global.Select(pass.Name).Where(k => !(vertex && OriginalDiffuseInstancingProfile.Mode(pass.Tree) == "FORWARDBASE" && k == "VERTEXLIGHT_ON")).OrderBy(k => k, StringComparer.Ordinal))
                + "|" + string.Join(",", v.Local.Select(pass.Name).OrderBy(k => k, StringComparer.Ordinal));
            var plans = new Dictionary<Variant, ProgramRetargetingPlan>();
            ProgramRetargetingPlan StagePlan(Variant v, int stage)
            {
                var index = Number(v.Record, "m_BlobIndex");
                if (!plans.TryGetValue(v, out var plan))
                {
                    plan = Plan(v.Record, stage, v.Stereo, false, pass, properties, new List<BufferBindingEdit>(), new HashSet<string>(), new RuntimeBufferPlanCollector(), new List<ShaderRuntimeRequirement>(), envelopes[(int)index].Dxbc, out _);
                    Require(plan.InstanceStage != null, "Missing original instance stage proof descriptor");
                    plans.Add(v, plan);
                }
                return plan;
            }
            var links = vertices.Concat(fragments).ToDictionary(v => v, v => new List<int>());
            foreach (var fragment in fragments)
            {
                var producers = vertices.Where(v => Selector(v, true) == Selector(fragment, false)).ToArray();
                Require(producers.Length > 0, "Original instance carrier has no compatible producer");
                int consumer = checked((int)Number(fragment.Record, "m_BlobIndex"));
                foreach (var vertex in producers)
                {
                    int producer = checked((int)Number(vertex.Record, "m_BlobIndex"));
                    var result = D3D11ProgramRetargeter.ValidateOriginalInstanceLink(envelopes[producer].Dxbc, StagePlan(vertex, 1), envelopes[consumer].Dxbc, StagePlan(fragment, 0));
                    RequireProgram(result.RejectionKind, "Original instance stage link: " + string.Join("; ", result.Diagnostics));
                    links[vertex].Add(consumer); links[fragment].Add(producer);
                }
            }
            Require(links.Values.All(v => v.Count > 0), "Unpaired original instance producer or consumer");
            pass.InstanceLinks = links.ToDictionary(v => v.Key.Record, v => v.Value.Distinct().ToArray());
        }

        private static OriginalShaderStereoMode OriginalMode(StereoMode mode)
            => mode == StereoMode.Mono ? OriginalShaderStereoMode.Mono : mode == StereoMode.Sps ? OriginalShaderStereoMode.Sps
                : mode == StereoMode.Spi ? OriginalShaderStereoMode.Spi : OriginalShaderStereoMode.Multiview;

        private static bool IsStereoKeyword(string name) => name.StartsWith("STEREO_", StringComparison.Ordinal)
            || name.StartsWith("UNITY_STEREO_", StringComparison.Ordinal) || name.StartsWith("UNITY_SINGLE_PASS_", StringComparison.Ordinal);

        // Cubemap is an independent camera feature that can coexist with MONO
        // and SPS. Pair it in the ordinary family, with its own camera ABI below.
        private static bool UsesPreservedStereoMode(AssetTypeValueField pass, ShaderProgramLayout layout)
        {
            var activeIndices = new HashSet<long>(layout.TargetKeywords(pass));
            return Items(pass, "m_NameIndices").Any(pair => activeIndices.Contains(Number(pair, "second"))
                && IsStereoKeyword(Text(pair, "first")) && Text(pair, "first") != Sps && Text(pair, "first") != CubemapKeyword);
        }

        private static List<Variant> SelectModeCohort(List<Variant> original, Pass pass, int stage, string stageName)
        {
            // Model and tier are selectors, not features that can be silently paired away.
            // Keep Original for coverage/preservation; only MONO/SPS feed the existing Plan.
            string Selector(Variant variant) => MetadataVersionToken(stage, Number(variant.Record, "m_GpuProgramType")) + ":"
                + Number(variant.Record, "m_ShaderHardwareTier") + ":"
                + string.Join(",", variant.Global.Where(i => !IsStereoKeyword(pass.Name(i))).OrderBy(i => i)) + "|"
                + string.Join(",", variant.Local.OrderBy(i => i));
            var cohorts = new Dictionary<StereoMode, HashSet<string>>();
            foreach (StereoMode mode in Enum.GetValues(typeof(StereoMode))) cohorts.Add(mode, new HashSet<string>(StringComparer.Ordinal));
            foreach (var variant in original)
                Require(cohorts[variant.Mode].Add(Selector(variant)), "Duplicate original stereo-mode feature/tier/model selector in " + stageName);
            Require(cohorts[StereoMode.Mono].Count > 0 && cohorts[StereoMode.Mono].SetEquals(cohorts[StereoMode.Sps]),
                "Incomplete original MONO/SPS feature/tier/model cohort in " + stageName);
            foreach (var mode in new[] { StereoMode.Spi, StereoMode.Multiview })
                Require(cohorts[mode].Count == 0 || cohorts[mode].SetEquals(cohorts[StereoMode.Mono]),
                    "Preserved original SPI/multiview cohort differs from the supported MONO/SPS families in " + stageName);
            return original.Where(v => v.Mode == StereoMode.Mono || v.Mode == StereoMode.Sps).ToList();
        }

        private static bool SupportsForwardSelectors(List<Pass> passes, LegacyForwardLightingProfile.Layout layout)
        {
            foreach (var pass in passes)
            foreach (var stage in pass.Stages)
            foreach (var variant in stage.Original)
            foreach (long key in variant.Local)
                if (!LegacyForwardLightingProfile.SupportsSelector(layout, pass.Name(key))) return false;
            return true;
        }

        private static void RequireRetainedObjectInstancingCohorts(List<Variant> original, Pass pass, int stage, string stageName)
        {
            Require(!original.Any(variant => variant.Global.Concat(variant.Local).Select(pass.Name)
                .Any(keyword => keyword == "PROCEDURAL_INSTANCING_ON" || keyword == "DOTS_INSTANCING_ON")),
                "Retained object-instancing selection excludes procedural and DOTS source modes");
            string Selector(Variant variant) => MetadataVersionToken(stage, Number(variant.Record, "m_GpuProgramType")) + ":"
                + variant.HardwareTier + ":"
                + string.Join(",", variant.Global.Where(index => pass.Name(index) != "INSTANCING_ON" && index != pass.StereoIndex).OrderBy(index => index))
                + "|" + string.Join(",", variant.Local.OrderBy(index => index));
            HashSet<string> Cohort(bool instances, bool stereo)
            {
                var records = original.Where(variant => variant.ObjectInstanced == instances && variant.Stereo == stereo).ToArray();
                var keys = new HashSet<string>(records.Select(Selector), StringComparer.Ordinal);
                Require(keys.Count == records.Length,
                    "Duplicate retained object-instancing model/tier/feature selector in " + stageName);
                return keys;
            }
            var mono = Cohort(false, false); var sps = Cohort(false, true);
            Require(mono.Count > 0 && mono.SetEquals(sps),
                "Retained object-instancing selection lacks complete ordinary MONO/SPS counterparts in " + stageName);
            Require(mono.SetEquals(Cohort(true, false)) && sps.SetEquals(Cohort(true, true)),
                "Retained object-instancing MONO/SPS model/tier/features differ from the ordinary cohorts in " + stageName);
        }

        private static uint MetadataVersionToken(int stage, long gpuProgramType)
        {
            var sm4 = stage == 1 && gpuProgramType == 15 || stage == 0 && gpuProgramType == 17 || stage == 2 && gpuProgramType == 19;
            var sm5 = stage == 1 && gpuProgramType == 16 || stage == 0 && gpuProgramType == 18;
            Require(sm4 || sm5, "Only SM4.0 vertex/pixel/geometry and metadata-verified SM5.0 vertex/pixel programs are supported");
            return (uint)stage << 16 | (sm5 ? 0x50u : 0x40u);
        }

        private static ProgramRetargetingPlan Plan(AssetTypeValueField record, int stage, bool stereo, bool cubemap, Pass pass, Dictionary<string, AssetTypeValueField> properties,
            List<BufferBindingEdit> edits, HashSet<string> arrays, RuntimeBufferPlanCollector runtimeBuffers, List<ShaderRuntimeRequirement> requirements, byte[] originalDxbc,
            out bool surfaceMetaValidated)
        {
            surfaceMetaValidated = false;
            if (pass.ParticleFamily)
                return LegacyProceduralParticleProfile.Plan(record, stage, stereo, cubemap, pass.SourceVersion, pass.ParticleSource,
                    pass.Name, properties, edits, arrays, runtimeBuffers, requirements, pass.SubShaderIndex, pass.PassIndex);
            if (pass.PackedCapture)
                return LegacyPackedCaptureProfile.Plan(record, stage, stereo, pass.SourceVersion, pass.SourceSchema, pass.Name, properties, edits, runtimeBuffers, requirements, pass.SubShaderIndex, pass.PassIndex);
            if (pass.FresnelPackedCapture)
                return LegacyFresnelPackedCaptureProfile.Plan(record, stage, stereo, pass.SourceVersion, pass.Name, properties, edits, runtimeBuffers, requirements, pass.SubShaderIndex, pass.PassIndex);
            if (pass.BloomFog) LegacyBloomFogProfile.RequireRecord(record, stage, stereo, pass.PassIndex, pass.Name);
            if (pass.SinglePassBloomFog) LegacySinglePassBloomFogProfile.RequireRecord(record, stage, stereo, pass.Name);
            foreach (var key in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" }) Require(Items(record, key).Count == 0, "Unsupported loose/structured program binding: " + key);
            var buffers = new List<ConstantBufferSlot>(); var eyes = new List<BufferScalarLocation>(); var rows = new List<StereoRowMapping>(); int? stereoBuffer = null;
            bool volumeProfile = false;
            PerEyeScalarTailMapping scalarTail = null;
            var vertexLighting = LegacyVertexLightingProfile.CreateWithSourceIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name,
                properties.ContainsKey(LegacyVertexLightingProfile.CountSemantic), pass.SourceSchema,
                pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion(checked((int)Number(record, "m_BlobIndex"))));
            var spriteFamily = OriginalSpriteInstancingProfile.IsPass(pass.Tree, pass.SourceVersion, pass.Name);
            var sourceInstanceFamily = pass.HasSourceInstancing;
            var instanceStage = spriteFamily ? OriginalSpriteInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name, properties,
                pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var spriteLinks) ? spriteLinks : null, originalDxbc)
                : sourceInstanceFamily ? OriginalSourceInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name, properties,
                    pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var sourceLinks) ? sourceLinks : null, originalDxbc)
                : OriginalDiffuseInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name,
                    pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var linkedPrograms) ? linkedPrograms : null);
            if (instanceStage != null)
            {
                if (spriteFamily) OriginalSpriteInstancingProfile.AddRequirements(instanceStage, pass.SubShaderIndex, pass.PassIndex, requirements);
                else if (sourceInstanceFamily) OriginalSourceInstancingProfile.AddRequirements(instanceStage, pass.SubShaderIndex, pass.PassIndex, requirements);
                else OriginalDiffuseInstancingProfile.AddRequirements(instanceStage, pass.SubShaderIndex, pass.PassIndex, requirements);
            }
            var materialInstance = OriginalMaterialInstancingProfile.IsPass(pass.Tree, pass.SourceVersion, pass.Name);
            if (materialInstance)
            {
                instanceStage = OriginalMaterialInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name, properties,
                    pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var materialLinks) ? materialLinks : null, originalDxbc);
                if (instanceStage != null) OriginalMaterialInstancingProfile.AddRequirements(instanceStage, pass.SubShaderIndex, pass.PassIndex, requirements);
            }
            var simpleInstance = !materialInstance && pass.HasSimpleObjectInstancing;
            if (simpleInstance)
            {
                instanceStage = OriginalSimpleObjectInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name,
                    pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var simpleLinks) ? simpleLinks : null, originalDxbc);
                if (instanceStage != null) OriginalSimpleObjectInstancingProfile.AddRequirements(instanceStage, pass.SubShaderIndex, pass.PassIndex, requirements);
            }
            var matcap = simpleInstance || materialInstance || spriteFamily || sourceInstanceFamily ? null : OriginalMatCapInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name, properties,
                pass.InstanceLinks != null && pass.InstanceLinks.TryGetValue(record, out var matcapLinks) ? matcapLinks : null);
            if (matcap != null)
            {
                instanceStage = matcap;
                OriginalMatCapInstancingProfile.AddRequirements(matcap, pass.SubShaderIndex, pass.PassIndex, requirements);
            }
            var objectInstancing = instanceStage == null ? OriginalObjectInstancingProfile.CreateIfPresent(record, stage, stereo, pass.SourceVersion, pass.Tree, pass.Name) : null;
            if (objectInstancing != null) OriginalObjectInstancingProfile.AddRequirements(objectInstancing, pass.SubShaderIndex, pass.PassIndex, requirements);
            var diffuseLighting = instanceStage == null ? LegacyDiffuseLightingProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties)
                : LegacyDiffuseLightingProfile.CreateInstanced(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties);
            if (diffuseLighting != null) requirements.Add(diffuseLighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var surfaceMeta = LegacySurfaceMetaProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties,
                pass.SourceSchema, pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")),
                pass.NamedCapture == "_GrabTexture" && pass.OwnPrograms != null);
            if (surfaceMeta != null)
            {
                surfaceMeta.ValidateProgram(originalDxbc);
                surfaceMetaValidated = true;
                requirements.Add(surfaceMeta.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var sourceMeta = surfaceMeta == null ? LegacySourceMaterialMetaProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.Tree, pass.Name, properties, pass.SourceSchema,
                pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex"))) : null;
            if (sourceMeta != null)
            {
                sourceMeta.ValidateProgram(originalDxbc);
                requirements.Add(sourceMeta.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var meta = surfaceMeta == null && sourceMeta == null ? LegacyMetaPassProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties) : null;
            if (meta != null) requirements.Add(meta.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var sparseMeta = surfaceMeta == null && sourceMeta == null && meta == null ? LegacySparseMetaProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.Tree, pass.Name, properties, pass.SourceSchema,
                pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex"))) : null;
            if (sparseMeta != null)
            {
                sparseMeta.ValidateProgram(originalDxbc);
                requirements.Add(sparseMeta.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var metaGlobals = surfaceMeta?.Globals ?? sourceMeta?.Globals ?? sparseMeta?.Globals ?? meta?.Globals;
            var metaAliases = surfaceMeta?.Aliases ?? sourceMeta?.Aliases ?? sparseMeta?.Aliases ?? meta?.Aliases;
            var metaMasks = surfaceMeta?.Masks ?? sourceMeta?.Masks ?? sparseMeta?.Masks ?? meta?.Masks;
            bool metaViewProjection = surfaceMeta?.StereoViewProjection ?? sourceMeta?.StereoViewProjection ?? sparseMeta?.StereoViewProjection ?? meta?.StereoViewProjection ?? false;
            bool metaCameraPosition = surfaceMeta?.StereoCameraPosition ?? meta?.StereoCameraPosition ?? false;
            var authoredSurface = LegacyAuthoredSurfaceLightingProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties);
            var lightmap = diffuseLighting == null && surfaceMeta == null && sourceMeta == null && sparseMeta == null && meta == null && authoredSurface == null
                ? LegacyVertexLightmapProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties,
                    pass.SourceSchema, pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion(checked((int)Number(record, "m_BlobIndex")))) : null;
            if (lightmap != null) requirements.Add(lightmap.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var originalProps = pass.OriginalPropsSource == null ? null : LegacyOriginalPropsValueProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.OriginalPropsSource, pass.Name, properties);
            var extendedShadowCaster = LegacyExtendedDitherShadowCasterProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.RemainingShadowSource ?? pass.Tree, pass.Name, properties);
            if (extendedShadowCaster != null) requirements.Add(extendedShadowCaster.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var originalShadowDither = LegacyOriginalShadowDitherTextureProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.RemainingShadowSource ?? pass.Tree, pass.Name, properties);
            if (originalShadowDither != null) requirements.Add(originalShadowDither.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var remainingShadowCaster = extendedShadowCaster == null ? LegacyRemainingShadowCasterProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.RemainingShadowSource ?? pass.Tree, pass.Name, properties, pass.RemainingShadowVariant) : null;
            if (remainingShadowCaster != null) requirements.Add(remainingShadowCaster.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var additionalShadowCaster = extendedShadowCaster == null && remainingShadowCaster == null ? LegacyAdditionalShadowCasterProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.AdditionalShadowSource ?? pass.Tree, pass.Name, properties) : null;
            if (additionalShadowCaster != null) requirements.Add(additionalShadowCaster.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var shadowCaster = extendedShadowCaster == null && remainingShadowCaster == null && additionalShadowCaster == null ? LegacyShadowCasterProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.Tree, pass.Name, properties, pass.BloomFog,
                pass.SourceSchema, pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion(checked((int)Number(record, "m_BlobIndex"))), pass.NamedCapture) : null;
            if (shadowCaster != null)
            {
                requirements.Add(shadowCaster.Requirement(pass.SubShaderIndex, pass.PassIndex));
                requirements.AddRange(shadowCaster.SourceLayoutRequirements(pass.SubShaderIndex, pass.PassIndex));
            }
            var shadowAliases = extendedShadowCaster?.Aliases ?? remainingShadowCaster?.Aliases ?? additionalShadowCaster?.Aliases ?? shadowCaster?.Aliases;
            bool shadowViewProjection = extendedShadowCaster?.StereoViewProjection ?? remainingShadowCaster?.StereoViewProjection ?? additionalShadowCaster?.StereoViewProjection ?? shadowCaster?.StereoViewProjection ?? false;
            bool shadowScaleOffset = extendedShadowCaster?.StereoScaleOffset ?? remainingShadowCaster?.StereoScaleOffset ?? additionalShadowCaster?.StereoScaleOffset ?? shadowCaster?.StereoScaleOffset ?? false;
            bool shadowCameraPosition = extendedShadowCaster?.StereoCameraPosition ?? remainingShadowCaster?.StereoCameraPosition ?? additionalShadowCaster?.StereoCameraPosition ?? shadowCaster?.StereoCameraPosition ?? false;
            if (authoredSurface != null)
            {
                requirements.Add(authoredSurface.Requirement(pass.SubShaderIndex, pass.PassIndex));
                if (authoredSurface.Lightmaps != null) requirements.Add(authoredSurface.LightmapRequirement(pass.SubShaderIndex, pass.PassIndex));
                var instancingRequirement = authoredSurface.InstancingRequirement(pass.SubShaderIndex, pass.PassIndex);
                if (instancingRequirement != null) requirements.Add(instancingRequirement);
            }
            var particleLighting = diffuseLighting == null && authoredSurface == null ? LegacyParticleLightingProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties) : null;
            if (particleLighting != null) requirements.Add(particleLighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var standardLighting = LegacyStandardLightingProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties);
            if (standardLighting != null) requirements.Add(standardLighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var forwardLighting = LegacyForwardLightingProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties, pass.ForwardFamily);
            if (forwardLighting != null) requirements.Add(forwardLighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
            var uiDetail = pass.HasUiDetail ? LegacyUiDetailProfile.Create(record, stage, stereo, pass.Name, properties) : null;
            var uiClip = LegacyUiClipProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion,
                pass.UiClipSource ?? pass.Tree, pass.Name, properties);
            if (uiClip != null)
            {
                uiClip.ValidateProgram(originalDxbc, stage);
                requirements.Add(uiClip.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var customBloom = LegacyCustomBloomProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.SourceVersion,
                pass.PassIndex, pass.CustomBloom, pass.Name, properties);
            if (customBloom != null) requirements.Add(customBloom.Requirement(pass.SubShaderIndex, pass.PassIndex));
            bool forwardGlobalsEligible = diffuseLighting == null && standardLighting == null && authoredSurface == null && particleLighting == null
                && forwardLighting == null && lightmap == null && metaGlobals == null && uiDetail == null && customBloom == null;
            LegacyForwardLightColorProfile lightColor = null;
            LegacyAuthoredForwardLightColorProfile authoredLightColor = null;
            UnsupportedShaderException forwardRejection = null;
            try
            {
                if (forwardGlobalsEligible)
                    lightColor = LegacyForwardLightColorProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap,
                        pass.SourceVersion, pass.Tree, pass.Name, properties, pass.SourceSchema,
                        pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                if (lightColor == null && forwardGlobalsEligible)
                    authoredLightColor = LegacyAuthoredForwardLightColorProfile.CreateIfPresent(record, stage, stereo, cubemap,
                        pass.SourceVersion, pass.Tree, pass.Name, properties);
            }
            // A non-instanced source may have a fully typed Globals bank even
            // when its authored offsets differ from the fixed lighting layouts.
            catch (UnsupportedShaderException failure) when (pass.OwnPrograms != null
                || stage == 0 && !pass.UnadmittedGraph && pass.SourceSchema != null && !pass.SourceSchema.IsPlayer
                    && !pass.SourceSchema.HasLocalKeywordArrays && pass.SourceSchema.EntrySize == 8
                    && pass.SourceSchema.SupportsEnvelope(pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")))
                    && !Field(pass.Tree, "m_HasInstancingVariant").AsBool)
            {
                forwardRejection = failure;
            }
            OriginalForwardGlobalsProfile retainedForwardGlobals = null;
            if (pass.QualifiedStandaloneSource && forwardRejection == null && forwardGlobalsEligible && lightColor == null && authoredLightColor == null)
                retainedForwardGlobals = OriginalForwardGlobalsProfile.CreateStandaloneColorIfPresent(record, stage, stereo, cubemap,
                    pass.Tree, pass.Name, properties, pass.SourceSchema,
                    pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
            else if ((pass.OwnPrograms != null || forwardRejection != null) && forwardGlobalsEligible && lightColor == null && authoredLightColor == null)
            {
                try { retainedForwardGlobals = OriginalForwardGlobalsProfile.CreateIfPresent(record, stage, stereo, cubemap, pass.Tree, pass.Name, properties); }
                catch (UnsupportedShaderException) when (forwardRejection == null) { }
                catch (UnsupportedShaderException) { throw forwardRejection; }
            }
            if (forwardRejection != null && retainedForwardGlobals == null) throw forwardRejection;
            if (lightColor != null) requirements.Add(lightColor.Requirement(pass.SubShaderIndex, pass.PassIndex));
            if (authoredLightColor != null) requirements.Add(authoredLightColor.Requirement(pass.SubShaderIndex, pass.PassIndex));
            bool retainedForwardFragment = stage == 0 && retainedForwardGlobals != null && lightColor == null && authoredLightColor == null;
            // Mixed authored Globals cannot use the standard screen rewrite.
            // Keep their shadow service local to the affected source records.
            var retainedShadowSource = pass.RetainedForwardShadowSource;
            if (retainedShadowSource == null && retainedForwardFragment && pass.OwnPrograms != null
                && pass.ForwardShadowSource != null && !properties.ContainsKey(LegacyForwardShadowResourceProfile.Semantic))
                retainedShadowSource = pass.ForwardShadowSource;
            bool retainForwardShadows = retainedShadowSource != null && forwardGlobalsEligible;
            if (retainForwardShadows && !pass.RetainedForwardShadowsValidated)
            {
                LegacyRetainedForwardShadowProfile.ValidateSourcePass(retainedShadowSource, pass.SourceSchema,
                    pass.OriginalEnvelopeVersion, pass.Name, properties);
                pass.RetainedForwardShadowsValidated = true;
            }
            var originalGlow = LegacyOriginalGlowValueProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.Tree, pass.Name, properties);
            var forwardShadowResource = lightColor != null && pass.ForwardShadowSource != null && !retainForwardShadows
                ? LegacyForwardShadowResourceProfile.CreateIfPresent(record, stage, stereo, cubemap,
                    pass.SourceVersion, pass.ForwardShadowSource, pass.Name, properties) : null;
            if (forwardShadowResource != null)
            {
                forwardShadowResource.ValidateProgram(originalDxbc);
                forwardShadowResource.ValidateScreenLinks(pass.ForwardShadowSource, pass.OriginalDxbc, pass.Name,
                    HasNamedCaptureInputs(pass) || pass.PackedCapture || pass.FresnelPackedCapture);
                requirements.Add(forwardShadowResource.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var lightBuffer = LegacyPrepassLightBufferProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.PrepassSource ?? pass.Tree, pass.Name, properties);
            if (lightBuffer != null)
            {
                lightBuffer.ValidateProgram(originalDxbc);
                lightBuffer.ValidateScreenLinks(pass.PrepassSource, pass.OriginalDxbc, pass.Name,
                    HasNamedCaptureInputs(pass) || pass.PackedCapture || pass.FresnelPackedCapture);
                requirements.Add(lightBuffer.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            bool pixelLightMatrixQualified = false;
            LegacyShadowReceiverLayoutProfile shadowReceiver = null;
            RuntimeNativeBufferPlan retainedForwardShadows = null;
            foreach (var buffer in Items(record, "m_ConstantBuffers"))
            {
                var bufferName = pass.Name(Number(buffer, "m_NameIndex")); var size = (int)Number(buffer, "m_Size");
                var slots = Items(record, "m_ConstantBufferBindings").Where(b => Number(b, "m_NameIndex") == Number(buffer, "m_NameIndex")).ToArray();
                RequireValid(slots.Length == 1 && size > 0 && size % 16 == 0, "Invalid constant-buffer layout: " + bufferName);
                RequireLimit(size <= 65536, "Invalid constant-buffer layout: " + bufferName);
                var objectGroup = objectInstancing != null && (bufferName == objectInstancing.BaseSourceName || bufferName == objectInstancing.ObjectSourceName);
                var instanceArray = instanceStage?.Buffers.SingleOrDefault(b => b.SourceName == bufferName);
                bool instanceBase = instanceStage?.BaseBindingName != null && bufferName == "UnityDrawCallInfo";
                Require(ShaderSerializationSchema.ConstantBufferStructures(buffer).Count == 0 || objectGroup && bufferName == objectInstancing.ObjectSourceName || instanceArray != null,
                    "Invalid constant-buffer layout: " + bufferName);
                var slot = (int)Number(slots[0], "m_Index"); RequireValid(slot >= 0 && slot < 15, "Invalid constant-buffer slot: " + bufferName); buffers.Add(new ConstantBufferSlot(slot, size / 16));
                if (lightColor != null && bufferName == "$Globals") lightColor.ValidateProgram(originalDxbc, slot);
                if (authoredLightColor != null && bufferName == "$Globals") authoredLightColor.ValidateProgram(originalDxbc, slot);
                if (originalGlow != null && bufferName == "$Globals")
                {
                    originalGlow.ValidateProgram(originalDxbc, slot);
                    requirements.Add(originalGlow.Requirement(pass.SubShaderIndex, pass.PassIndex));
                }
                if (lightmap != null && bufferName == "$Globals") buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, lightmap.GlobalsMasks);
                if (particleLighting != null && bufferName == "$Globals") buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, particleLighting.GlobalsMasks);
                var vectors = Items(buffer, "m_VectorParams"); var matrices = Items(buffer, "m_MatrixParams");
                if (uiDetail != null) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, uiDetail.Masks[bufferName]);
                if (shadowCaster != null && !objectGroup) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, shadowCaster.ReadableMasks(bufferName));
                if (additionalShadowCaster != null && !objectGroup) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, additionalShadowCaster.ReadableMasks(bufferName));
                if (remainingShadowCaster != null && !objectGroup) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, remainingShadowCaster.ReadableMasks(bufferName));
                if (extendedShadowCaster != null && !objectGroup) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, extendedShadowCaster.ReadableMasks(bufferName));
                if (customBloom != null) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, customBloom.Masks[bufferName]);
                if (customBloom != null && bufferName == "$Globals")
                {
                    requirements.Add(new ShaderRuntimeRequirement("LegacyCustomBloomNativeGlobals", "$Globals",
                        "UNFULFILLED exact original bloom draw values and native property precedence. Preserve the complete 80-byte group, original texel-size/filter/intensity bits, unread words and padding at their source offsets; supply no inferred texture reciprocals or replacement settings.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: customBloom.Globals));
                }
                else if (uiDetail != null && bufferName == "$Globals")
                {
                    requirements.Add(new ShaderRuntimeRequirement("LegacyUiDetailNativeGlobals", "$Globals",
                        "UNFULFILLED original UI native/material property resolution. Retain this complete 176-byte native group, binding and original bits, including declared unread lanes and padding. Never replace the group, zero missing values or treat native fields as authored material properties. LegacyUiDetailDraw remains unfulfilled.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: uiDetail.Globals));
                }
                else if (retainedForwardFragment && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, retainedForwardGlobals.ReadableMasks);
                    requirements.Add(retainedForwardGlobals.Requirement(pass.SubShaderIndex, pass.PassIndex));
                }
                else if (metaGlobals != null && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, metaMasks[bufferName]);
                    if (metaGlobals.Members.Any(m => !m.IsMaterialProperty))
                        requirements.Add(new ShaderRuntimeRequirement("LegacyMetaNativeGlobals", "$Globals",
                            surfaceMeta?.NativeGlobalsDescription ?? sourceMeta?.NativeGlobalsDescription ?? sparseMeta?.NativeGlobalsDescription ?? meta.NativeGlobalsDescription,
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: metaGlobals));
                }
                else if (metaAliases != null && metaAliases.TryGetValue(bufferName, out var metaAlias))
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, metaMasks[bufferName]);
                    runtimeBuffers.Add(metaAlias);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", metaAlias.BindingName,
                        "Exact original Meta draw fields only; declared unread Bool32 words must be preserved, not zeroed as padding. LegacyMetaPassProducer remains unfulfilled."));
                    var edit = new BufferBindingEdit { SourceName = bufferName, TargetName = metaAlias.BindingName, TargetSize = metaAlias.ByteSize };
                    if (bufferName == "UnityStereoGlobals")
                    {
                        stereoBuffer = slot;
                        if (metaViewProjection)
                        {
                            rows.Add(new StereoRowMapping(24, 8, 32));
                            edit.ParameterOffsets.Add("unity_StereoMatrixVP", 512);
                        }
                        if (metaCameraPosition)
                        {
                            rows.Add(new StereoRowMapping(64, 2, 64));
                            edit.ParameterOffsets.Add("unity_StereoWorldSpaceCameraPos", 1024);
                        }
                        if (surfaceMeta?.StereoScaleOffset == true)
                        {
                            rows.Add(new StereoRowMapping(66, 2, 62));
                            edit.ParameterOffsets.Add("unity_StereoScaleOffset", 992);
                        }
                    }
                    edits.Add(edit);
                }
                else if (spriteFamily && bufferName == "UnityPerDrawSprite")
                {
                    var native = OriginalSpriteInstancingProfile.NativeGroup(buffer, record, stage, pass.Name);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, stage == 1 ? new[] { 15, 3 } : size == 16 ? new[] { 1 } : new[] { 0, 4 });
                    requirements.Add(new ShaderRuntimeRequirement("OriginalNativeSpriteRendererBuffer", bufferName,
                        "UNFULFILLED exact original engine-owned SpriteRenderer group and draw lifetime. Preserve all original bytes, native renderer/material override precedence, declarations, slots and addresses. Authored property names and host SpriteRenderer values do not supply this producer. Never reconstruct or default Color, Flip or external-alpha values, replace the group or zero unread lanes and padding.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: native));
                }
                else if (instanceArray != null || instanceBase)
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, instanceBase ? new[] { 1 } : instanceArray.Layout.ReadableMasks);
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = instanceBase ? instanceStage.BaseBindingName : instanceArray.BindingName, TargetSize = size });
                }
                else if (diffuseLighting != null && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, diffuseLighting.GlobalsMasks);
                    if (diffuseLighting.Globals.Members.Any(m => !m.IsMaterialProperty))
                        requirements.Add(new ShaderRuntimeRequirement("LegacyDiffuseNativeGlobals", "$Globals",
                            "UNFULFILLED exact original 2019 Lambert property resolution. Preserve authored fields and overrides in this mixed group; supply only exact original non-material values without replacing the buffer or inferring defaults.",
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: diffuseLighting.Globals));
                }
                else if (diffuseLighting != null && diffuseLighting.Aliases.TryGetValue(bufferName, out var diffuseAlias))
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, diffuseLighting.Masks[bufferName]);
                    runtimeBuffers.Add(diffuseAlias);
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = diffuseAlias.BindingName, TargetSize = size });
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", diffuseAlias.BindingName,
                        "Exact original draw values only; LegacyDiffuseLightingProducer and the original resource/pass obligations remain unfulfilled."));
                }
                else if (authoredSurface != null && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, authoredSurface.GlobalsMasks);
                    if (authoredSurface.Globals.Members.Any(m => !m.IsMaterialProperty))
                        requirements.Add(new ShaderRuntimeRequirement("LegacyAuthoredSurfaceNativeGlobals", "$Globals",
                            "UNFULFILLED exact original authored surface native property resolution. Preserve the complete mixed group, authored material values and renderer overrides, field types and every original native word. Supply only exact original native draw values without replacing the buffer or inventing defaults.",
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: authoredSurface.Globals));
                }
                else if (standardLighting != null && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, standardLighting.GlobalsMasks);
                    if (standardLighting.Globals.Members.Any(m => !m.IsMaterialProperty))
                        requirements.Add(new ShaderRuntimeRequirement("LegacyStandardNativeGlobals", "$Globals",
                            "UNFULFILLED exact original Standard native property resolution. Preserve every authored material field and renderer override in this mixed group. Supply only the reported original non-material values without replacing the buffer, rebuilding a light transform or inferring defaults.",
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: standardLighting.Globals));
                }
                else if (forwardLighting != null && bufferName == "$Globals")
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, forwardLighting.GlobalsMasks);
                    if (forwardLighting.Globals.Members.Any(m => !m.IsMaterialProperty))
                        requirements.Add(new ShaderRuntimeRequirement("LegacyForwardNativeGlobals", "$Globals",
                            "UNFULFILLED exact original 2019.3 forward native/material resolution. Preserve the complete mixed group, defaults and renderer overrides. Supply original native matrix bits only; never replace the buffer or infer a host light transform.",
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: forwardLighting.Globals));
                }
                else if (forwardLighting != null && bufferName == "UnityLighting")
                {
                    var profile = forwardLighting.Lighting;
                    Require(profile != null, "Missing original 2019.3 forward whole-group alias");
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, forwardLighting.LightingMasks);
                    runtimeBuffers.Add(profile);
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Bind only the complete exact original 2019.3 forward draw group, preserving every word including unread lanes, array entries and padding. LegacyForwardLightingProducer remains unfulfilled."));
                }
                else if (standardLighting != null && (bufferName == "UnityLighting" || bufferName == "UnityShadows"))
                {
                    var profile = bufferName == "UnityLighting" ? standardLighting.Lighting : standardLighting.Shadows;
                    Require(profile != null, "Missing original Standard whole-group alias");
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, bufferName == "UnityLighting" ? standardLighting.LightingMasks : standardLighting.ShadowMasks);
                    runtimeBuffers.Add(profile);
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Exact original draw values only. LegacyStandardLightingProducer and the original shadow/resource obligations remain unfulfilled."));
                }
                else if (objectGroup)
                {
                    bool isBase = bufferName == objectInstancing.BaseSourceName;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, isBase ? new[] { 1 } : objectInstancing.Plan.ReadableMasks);
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = isBase ? objectInstancing.BaseBindingName : objectInstancing.ObjectBindingName, TargetSize = size });
                }
                else if (shadowAliases != null && shadowAliases.TryGetValue(bufferName, out var shadowAlias))
                {
                    runtimeBuffers.Add(shadowAlias);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", shadowAlias.BindingName,
                        extendedShadowCaster != null
                            ? "Bind only the exact original extended dither ShadowCaster draw values at the reported alias. ExtendedDitherShadowCasterDraw remains unfulfilled."
                            : remainingShadowCaster != null
                            ? "Bind only the exact original remaining ShadowCaster draw values at the reported alias. Camera/stereo host globals and PassRouting do not satisfy RemainingShadowCasterDraw."
                            : additionalShadowCaster == null
                            ? "Bind only the exact original ShadowCaster draw values at the reported alias. Camera/stereo host globals and PassRouting do not satisfy LegacyShadowCasterDraw."
                            : "Bind only the exact original additional ShadowCaster draw values at the reported alias. Camera/stereo host globals and PassRouting do not satisfy AdditionalShadowCasterDraw."));
                    var edit = new BufferBindingEdit { SourceName = bufferName, TargetName = shadowAlias.BindingName, TargetSize = shadowAlias.ByteSize };
                    if (bufferName == "UnityStereoGlobals")
                    {
                        stereoBuffer = slot;
                        if (remainingShadowCaster?.StereoView == true || additionalShadowCaster?.StereoView == true || shadowCaster?.StereoView == true)
                        {
                            rows.Add(new StereoRowMapping(8, 8, 16));
                            edit.ParameterOffsets.Add("unity_StereoMatrixV", 256);
                        }
                        if (shadowViewProjection)
                        {
                            rows.Add(new StereoRowMapping(24, 8, 32));
                            edit.ParameterOffsets.Add("unity_StereoMatrixVP", 512);
                        }
                        if (shadowScaleOffset)
                        {
                            rows.Add(new StereoRowMapping(66, 2, 0));
                            edit.ParameterOffsets.Add("unity_StereoScaleOffset", 0);
                        }
                        if (shadowCameraPosition)
                        {
                            rows.Add(new StereoRowMapping(64, 2, 64));
                            edit.ParameterOffsets.Add("unity_StereoWorldSpaceCameraPos", 1024);
                        }
                    }
                    edits.Add(edit);
                }
                else if (bufferName == "UnityStereoEyeIndex")
                {
                    Require(size == 16 && vectors.Count == 1 && matrices.Count == 0, "Unsupported eye buffer layout");
                    CheckEye(vectors[0], pass, 0); eyes.Add(new BufferScalarLocation(slot, 0, 0));
                }
                else if (bufferName == "UnityStereoGlobals")
                {
                    Require(size == 1088 && !stereoBuffer.HasValue, "Unsupported or duplicate legacy stereo buffer"); stereoBuffer = slot;
                    bool namedCapture = HasNamedCaptureInputs(pass);
                    var sourcePacking = LegacyStereoSourcePackingProfile.CreateIfPresent(buffer, record, stage, stereo, namedCapture, slot,
                        pass.SourceSchema, pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")), pass.Name, properties);
                    if (sourcePacking != null)
                    {
                        buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, sourcePacking.ReadableMasks);
                        runtimeBuffers.Add(sourcePacking.Buffer);
                        rows.AddRange(sourcePacking.Rows);
                        edits.Add(sourcePacking.Edit);
                        requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", sourcePacking.Buffer.BindingName,
                            "Direct copies of the reported original stereo words only. OriginalStereoSourceCopy remains unfulfilled; a host camera or generic native provider cannot populate this private draw alias."));
                        requirements.Add(sourcePacking.Requirement(pass.SourceVersion, pass.SubShaderIndex, pass.PassIndex));
                        if (namedCapture)
                            foreach (string capture in StereoCaptureNames(pass))
                                requirements.Add(LegacyNamedCaptureProfile.PackedStereoRequirement(capture,
                                    sourcePacking.Buffer.BindingName, pass.SubShaderIndex, pass.PassIndex));
                        continue;
                    }
                    var edit = new BufferBindingEdit { SourceName = bufferName,
                        TargetName = namedCapture ? LegacyNamedCaptureProfile.StereoAlias : "UnityStereoViewBuffer", TargetSize = 1056 };
                    foreach (var parameter in vectors.Concat(matrices))
                    {
                        var semantic = pass.Name(Number(parameter, "m_NameIndex")); var offset = (int)Number(parameter, "m_Index");
                        Require(Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 2, "Unsupported stereo parameter type: " + semantic);
                        if (semantic == "unity_StereoScaleOffset")
                        { Require(offset == 1056 && Number(parameter, "m_Dim") == 4, "Unsupported SPS screen scale/offset layout"); rows.Add(new StereoRowMapping(66, 2, 0, !namedCapture)); edit.ParameterOffsets.Add(semantic, namedCapture ? (int?)0 : null); }
                        else if (semantic == "unity_StereoWorldSpaceCameraPos")
                        { Require(offset == 1024 && Number(parameter, "m_Dim") == 3, "Unsupported stereo camera layout"); rows.Add(new StereoRowMapping(64, 2, 64)); edit.ParameterOffsets.Add(semantic, 1024); }
                        else
                        {
                            var banks = new Dictionary<string, Tuple<int, int>>(StringComparer.Ordinal)
                            { ["unity_StereoMatrixP"] = Tuple.Create(0, 0), ["unity_StereoMatrixV"] = Tuple.Create(128, 256), ["unity_StereoMatrixInvV"] = Tuple.Create(256, 384), ["unity_StereoMatrixVP"] = Tuple.Create(384, 512), ["unity_StereoCameraProjection"] = Tuple.Create(512, 768), ["unity_StereoCameraInvProjection"] = Tuple.Create(640, 896) };
                            Require(banks.TryGetValue(semantic, out var bank) && offset == bank.Item1 && Number(parameter, "m_RowCount") == 4, "Unsupported stereo matrix semantic/layout: " + semantic);
                            Require(!namedCapture || bank.Item2 != 0, "Named capture stereo projection overlaps the retained packing bank");
                            rows.Add(new StereoRowMapping(offset / 16, 8, bank.Item2 / 16)); edit.ParameterOffsets.Add(semantic, bank.Item2);
                        }
                    }
                    if (namedCapture)
                    {
                        var profile = LegacyNamedCaptureProfile.StereoBuffer(vectors, matrices, pass.Name, edit);
                        runtimeBuffers.Add(profile);
                        foreach (string capture in StereoCaptureNames(pass))
                            requirements.Add(LegacyNamedCaptureProfile.StereoRequirement(capture,
                                pass.SubShaderIndex, pass.PassIndex));
                    }
                    edits.Add(edit);
                }
                else if (bufferName == "UnityLightmaps" && authoredSurface?.Lightmaps != null)
                {
                    var profile = authoredSurface.Lightmaps;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, new[] { 15, 0 });
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Copy the complete exact original authored surface UnityLightmaps group, including unread words; the separate original directional-lightmap producer and draw assignment remain unfulfilled."));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = profile.ByteSize });
                }
                else if (bufferName == "UnityLightmaps" && lightmap != null)
                {
                    var profile = lightmap.Buffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, new[] { 15, 0 });
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Bind only the exact original draw's unity_LightmapST through this whole-group alias. The separate original lightmap producer and assignment obligation remains unfulfilled."));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = profile.ByteSize });
                }
                else if (bufferName == "UnityPerDraw")
                {
                    Require((size == 160 || size == 176) && vectors.Count + matrices.Count > 0, "Unsupported per-draw layout");
                    foreach (var parameter in matrices)
                    { var semantic = pass.Name(Number(parameter, "m_NameIndex")); Require((semantic == "unity_ObjectToWorld" && Number(parameter, "m_Index") == 0 || semantic == "unity_WorldToObject" && Number(parameter, "m_Index") == 64) && Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 0 && Number(parameter, "m_RowCount") == 4, "Unsupported per-draw matrix: " + semantic); }
                    foreach (var parameter in vectors)
                        Require(pass.Name(Number(parameter, "m_NameIndex")) == "unity_WorldTransformParams" && Number(parameter, "m_Index") == 144 && Number(parameter, "m_Dim") == 4 && Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 0, "Unsupported per-draw vector");
                }
                else if (pass.NativeCamera && NativeCameraGlobals.IsSource(bufferName))
                {
                    Require(!cubemap && vertexLighting == null, "Camera globals require ordinary color rendering");
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16,
                        NativeCameraGlobals.Readable(buffer, pass.Name, stereo, properties));
                }
                else if (bufferName == "UnityPerCamera")
                {
                    Require(matrices.Count == 0, "Legacy camera matrices require a separate binding rule");
                    if (cubemap) Require(size == (stereo ? 144 : 160), "Unsupported stereo-cubemap camera byte size " + size);
                    var profile = cubemap ? LegacyCameraProfiles.Cubemap(stereo) : LegacyCameraProfiles.Create(size);
                    var masks = cubemap ? new int[size / 16] : null;
                    var edit = new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = profile.ByteSize };
                    foreach (var parameter in vectors)
                    {
                        var semantic = pass.Name(Number(parameter, "m_NameIndex")); var field = profile.Parameters.SingleOrDefault(p => p.Semantic == semantic);
                        Require(field != null && (!stereo || semantic != "_WorldSpaceCameraPos") && Number(parameter, "m_Index") == field.ByteOffset && Number(parameter, "m_Type") == 0 && Number(parameter, "m_ArraySize") == 0 && Number(parameter, "m_Dim") == field.ComponentCount, "Unsupported legacy camera field or non-stereo camera-position read: " + semantic);
                        if (cubemap)
                        {
                            var separation = semantic == "unity_HalfStereoSeparation";
                            var mask = separation ? 1 : (1 << field.ComponentCount) - 1;
                            RequireValid(masks[field.ByteOffset / 16] == 0, "Overlapping stereo-cubemap camera fields");
                            masks[field.ByteOffset / 16] = mask;
                            if (separation && stereo)
                            {
                                Require(stage == 1 && scalarTail == null, "Stereo-cubemap separation is only qualified in the vertex stage");
                                scalarTail = new PerEyeScalarTailMapping(slot, field.ByteOffset / 16, 0);
                                edit.ParameterArraySizes.Add(semantic, 2);
                            }
                        }
                    }
                    if (cubemap) buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, masks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName, "Populate and bind the reported legacy camera ABI from the active camera/frame values before drawing. Loose global setters do not fill this buffer."));
                    if (cubemap)
                        requirements.Add(new ShaderRuntimeRequirement("StereoCubemapCamera", profile.BindingName, stereo
                            ? "Unfulfilled producer and scheduling obligation: before this original cubemap draw, bind both exact source-equivalent unity_HalfStereoSeparation.x values in scene world units at bytes 128 (left eye 0, negative) and 144 (right eye 1, positive). Appended SPI code selects the row with its existing eye index. The y/z/w lanes have no defined semantics and must remain unread. Preserve the original active cubemap camera, matrices, draw conditions and timing. Do not infer separation from target eye distance, stereoSeparation, zero/defaults, or host ODS reconstruction. No native producer or runtime admission is supplied."
                            : "Unfulfilled producer and scheduling obligation: bind the original active cubemap draw's exact signed unity_HalfStereoSeparation.x at byte 144 in scene world units (left negative, right positive). The y/z/w lanes have no defined semantics and must remain unread. Preserve original camera values, draw conditions and timing. No target-derived separation, default, host ODS reconstruction, or native producer is supplied.",
                            pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(edit);
                }
                else if (bufferName == "UnityPerCameraRare")
                {
                    var rare = LegacyRareCameraProfile.Create(buffer, stereo, pass.Name, properties);
                    var profile = rare.Buffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, rare.ReadableMasks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Copy the complete exact original rare-camera draw group; its separate source producer remains unfulfilled."));
                    requirements.Add(rare.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = profile.ByteSize });
                }
                else if (bufferName == "UnityPerFrame" && vertexLighting != null)
                {
                    var frame = LegacyVertexFrameProfile.CreateWithSource(buffer, stereo, pass.Name,
                        vertexLighting.SourceVersion, record, stage, pass.SourceSchema,
                        pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, frame.ReadableMasks);
                    runtimeBuffers.Add(frame.Buffer);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", frame.Buffer.BindingName,
                        "Bind the exact original Vertex frame values through this draw-lifetime alias. The separate original frame producer obligation remains unfulfilled."));
                    requirements.Add(frame.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = frame.Buffer.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityPerFrame")
                {
                    var indirectSpecular = LegacyIndirectSpecularFrameProfile.CreateIfPresent(buffer, record, stage, stereo,
                        pass.SourceVersion, pass.Name, properties, pass.SourceSchema,
                        pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                    if (indirectSpecular != null)
                    {
                        var profile = indirectSpecular.Buffer;
                        buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, indirectSpecular.ReadableMasks);
                        runtimeBuffers.Add(profile);
                        requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                            "Copy the complete original indirect-specular frame group; its separate native producer remains unfulfilled."));
                        requirements.Add(indirectSpecular.Requirement(pass.SubShaderIndex, pass.PassIndex));
                        edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                        continue;
                    }
                    Require(size == 368, "Unsupported legacy per-frame byte size");
                    if (stereo)
                    {
                        Require(matrices.Count == 0 && vectors.Count == 1, "SPI cannot retain a non-stereo per-frame matrix read");
                        CheckEye(vectors[0], pass, 336); eyes.Add(new BufferScalarLocation(slot, 21, 0));
                    }
                    else
                    {
                        var projection = matrices.Any(p => pass.Name(Number(p, "m_NameIndex")) == "glstate_matrix_projection");
                        var profile = LegacyCameraProfiles.PerFrame(projection);
                        foreach (var parameter in vectors.Concat(matrices))
                        {
                            var semantic = pass.Name(Number(parameter, "m_NameIndex")); var field = profile.Parameters.SingleOrDefault(p => p.Semantic == semantic);
                            var matrix = parameter.Children.Any(f => f.FieldName == "m_RowCount");
                            Require(field != null && Number(parameter, "m_Index") == field.ByteOffset && Number(parameter, "m_Type") == (int)field.NumericType
                                && Number(parameter, "m_ArraySize") == 0 && (matrix ? field.MatrixRows == Number(parameter, "m_RowCount") : field.MatrixRows == 0 && field.ComponentCount == Number(parameter, "m_Dim")), "Unsupported legacy per-frame field: " + semantic);
                        }
                        runtimeBuffers.Add(profile);
                        requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName, projection
                            ? "Populate the reported legacy matrix ABI from the active MONO camera's exact GPU projection for the current target orientation, Unity view, inverse-view, and view-projection values; pack the eye field as integer zero for MONO."
                            : "Populate the reported legacy matrix ABI from the active MONO camera's exact Unity view, inverse-view, and view-projection values; pack the eye field as integer zero for MONO."));
                        edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                    }
                }
                else if (bufferName == "UnityLighting" && particleLighting != null)
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, particleLighting.LightingMasks);
                    var profile = particleLighting.Buffer;
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Bind the exact original draw's lighting fields only. The separate LegacyParticleLightingProducer obligation remains unfulfilled."));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityShadows" && particleLighting?.ShadowBuffer != null)
                {
                    var profile = particleLighting.ShadowBuffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, particleLighting.ShadowMasks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName, "Exact original draw fade fields only; LegacyParticleScreenShadow remains unfulfilled."));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityLighting" && vertexLighting != null)
                {
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, vertexLighting.ReadableMasks);
                    var profile = vertexLighting.Buffer;
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName, "Bind this draw-lifetime alias only with the exact original vertex-light arrays. The separate signed-range producer obligation remains unfulfilled."));
                    requirements.Add(vertexLighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityLighting")
                {
                    var lighting = LegacyLightingLayoutProfile.Create(buffer, pass.SourceVersion, pass.Name, properties);
                    var profile = lighting.Buffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, lighting.ReadableMasks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Copy the complete exact original UnityLighting draw group, including unlisted words. LegacyLightingLayoutProducer remains unfulfilled."));
                    requirements.Add(lighting.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityShadows" && retainForwardShadows)
                {
                    var retained = OriginalUnadmittedNativeBuffer.Read(buffer, pass.Name);
                    Require(Items(buffer, "m_MatrixParams").All(field => Number(field, "m_Type") == (int)UnityShaderNumericType.Float32)
                        && retained.Buffer.Members.All(member => !properties.ContainsKey(member.Parameter.Semantic)),
                        "Retained original shadow group conflicts with its native Float32 matrix/property ownership");
                    retainedForwardShadows = retained.Buffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, retained.ReadableMasks);
                    requirements.Add(new ShaderRuntimeRequirement("OriginalRetainedForwardShadowBuffer", bufferName,
                        "UNFULFILLED complete original forward-shadow native group. Preserve every source word, field, unread lane/padding, "
                        + "native/material/renderer precedence, light/view/face/slice/eye/pass/draw association and lifetime. "
                        + "The declared layout and actual DXBC read bounds supply no host semantic, reconstructed value, default, replacement group, producer or runtime admission.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: retained.Buffer));
                }
                else if (bufferName == "UnityShadows" && authoredSurface?.Shadows != null)
                {
                    var profile = authoredSurface.Shadows;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, authoredSurface.ShadowMasks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        "Bind the exact original authored surface shadow draw group, preserving all fields and unread words. LegacyAuthoredSurfaceDraw and its original shadow resource obligations remain unfulfilled."));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityShadows")
                {
                    var receiver = LegacyShadowReceiverLayoutProfile.CreateWithSourceIfPresent(buffer, record, stage, stereo, cubemap,
                        pass.SourceVersion, pass.Tree, pass.Name, properties, originalDxbc, pass.SourceSchema,
                        pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                    shadowReceiver = receiver;
                    var shadows = receiver == null ? LegacyShadowLayoutProfile.Create(buffer, pass.SourceVersion, pass.Name, properties) : null;
                    var profile = receiver?.Buffer ?? shadows.Buffer;
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, receiver?.ReadableMasks ?? shadows.ReadableMasks);
                    runtimeBuffers.Add(profile);
                    requirements.Add(new ShaderRuntimeRequirement("ConstantBuffer", profile.BindingName,
                        receiver != null
                            ? "Copy the complete exact original UnityShadows receiver draw group, including all unlisted words. LegacyShadowReceiverLayoutProducer remains unfulfilled."
                            : "Copy the complete exact original UnityShadows draw group, including unlisted words. LegacyShadowLayoutProducer remains unfulfilled."));
                    requirements.Add(receiver?.Requirement(pass.SubShaderIndex, pass.PassIndex) ?? shadows.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    edits.Add(new BufferBindingEdit { SourceName = bufferName, TargetName = profile.BindingName, TargetSize = size });
                }
                else if (bufferName == "UnityReflectionProbes")
                {
                    var profile = LegacyNativePerDrawProfiles.Create(buffer, pass.Name);
                    var native = LegacyNativePerDrawProfiles.PreserveReflection(profile);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, profile.SourceReadableMasks);
                    requirements.Add(new ShaderRuntimeRequirement("NativeReflectionProbeBuffer", bufferName,
                        "Retain this exact native reflection group, declaration, slot and field offsets. Request native per-object reflection data on the actual renderer list; validate the selected renderer's resources before each phase. No buffer replacement or shader equivalence is performed; GPU delivery remains unverified.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: native));
                }
                else if (bufferName == "UnityProbeVolume")
                {
                    var profile = LegacyProbeVolumeProfiles.Create(buffer, pass.Name);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, profile.SourceReadableMasks);
                    requirements.Add(new ShaderRuntimeRequirement("NativeProbeVolumeBuffer", bufferName,
                        "Retain this exact native LPPV group, declaration, slot and field offsets. Request LightProbeProxyVolume and OcclusionProbeProxyVolume on the actual renderer list, preserving the native enable state, transform, bounds and texel packing. APV and a single CPU probe are not equivalent; GPU delivery remains unverified.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: profile.NativeBuffer));
                    volumeProfile = true;
                }
                else if (bufferName == "$Globals" && (LegacyPanoramicToggleProfile.IsCandidate(record, pass.Name, pass.SourceVersion, stage)
                    || pass.SourceVersion == "2018.1.6f1" && size == 112 && properties.ContainsKey("_MirrorOnBack")
                        && vectors.Any(field => pass.Name(Number(field, "m_NameIndex")) == "_MainTex_HDR")))
                {
                    var profile = LegacyPanoramicMaterialProfile.CreateIfPresent(buffer, record, stage, stereo, cubemap,
                        pass.SourceVersion, pass.Tree, pass.Name, properties, originalDxbc);
                    Require(profile != null, "Missing exact panoramic material profile");
                    var masks = new int[size / 16];
                    foreach (var member in profile.Members)
                        masks[member.Parameter.ByteOffset / 16] |= ((1 << member.Parameter.ComponentCount) - 1) << (member.Parameter.ByteOffset % 16 / 4);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, masks);
                    requirements.Add(new ShaderRuntimeRequirement(LegacyPanoramicMaterialProfile.RequirementKind, bufferName,
                        LegacyPanoramicMaterialProfile.Detail, pass.SubShaderIndex, pass.PassIndex, nativeBuffer: profile));
                }
                else if (bufferName == "UnityFog" && pass.SourceVersion == "2018.1.6f1"
                    && LegacyFogLayoutProfile.Readable(buffer, pass.Name, properties) != null)
                {
                    var retained = OriginalUnadmittedNativeBuffer.Read(buffer, pass.Name);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, retained.ReadableMasks);
                    requirements.Add(new ShaderRuntimeRequirement("LegacyFogDrawProducer", bufferName,
                        "UNFULFILLED exact original Unity 2018.1.6f1 fog draw group. Preserve the complete32-byte group, "
                        + "Float32 FogColor at0 and FogParams at16 when declared, every stored word, unread lane/padding, "
                        + "native/material/renderer precedence, camera/eye/draw association and lifetime. "
                        + "Retain the original selected fog arithmetic and selectors. This layout proof supplies no current "
                        + "fog provider, derived density/range, default values, replacement buffer or runtime admission.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: retained.Buffer));
                }
                else if (pass.UnadmittedGraph && bufferName.StartsWith("Unity", StringComparison.Ordinal))
                {
                    var retained = OriginalUnadmittedNativeBuffer.Read(buffer, pass.Name);
                    buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, retained.ReadableMasks);
                    requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalEngineBuffer", bufferName,
                        "UNFULFILLED exact original engine draw group. Its original name, declaration, register and addresses remain unchanged. "
                        + "The serialized field layout and every actual DXBC read are checked, but native source producers and semantics "
                        + "are unknown. Retain every original bit, unused lane and padding from the associated source draw; "
                        + "do not accept host name/layout similarity, rebuild fields or bind inferred values. "
                        + "This offline-only descriptor does not authorize a generic provider or runtime admission.",
                        pass.SubShaderIndex, pass.PassIndex, nativeBuffer: retained.Buffer));
                }
                else
                {
                    Require(!bufferName.StartsWith("Unity", StringComparison.Ordinal), "Engine constant buffer has no verified URP binding: " + bufferName);
                    var members = new List<RuntimeNativeBufferMember>();
                    var userUniforms = new List<OriginalUserUniformData>();
                    if (originalProps != null && bufferName == LegacyOriginalPropsValueProfile.BufferName)
                    {
                        originalProps.ValidateProgram(originalDxbc, slot);
                        requirements.Add(originalProps.Requirement(pass.SubShaderIndex, pass.PassIndex));
                    }
                    LegacyForwardAddPixelWorldToLightProfile pixelLightMatrix = null;
                    if (matrices.Count != 0)
                    {
                        if (lightColor != null || authoredLightColor != null)
                            pixelLightMatrix = LegacyForwardAddPixelWorldToLightProfile.CreateWithSourceIfPresent(buffer, record, stage,
                                stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties,
                                pass.SourceSchema, pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                        if (pixelLightMatrix != null)
                        {
                            pixelLightMatrix.ValidateProgram(originalDxbc, slot);
                            pixelLightMatrixQualified = true;
                            members.Add(pixelLightMatrix.Member);
                            requirements.Add(pixelLightMatrix.Requirement(pass.SubShaderIndex, pass.PassIndex));
                        }
                        else
                        {
                            try
                            {
                                var authoredMatrix = LegacyAuthoredForwardAddWorldToLightProfile.CreateIfPresent(buffer, record, stage, stereo, cubemap,
                                    pass.SourceVersion, pass.Tree, pass.Name, properties);
                                var matrix = authoredMatrix ?? LegacyForwardAddWorldToLightProfile.CreateWithSource(buffer, record, stage, stereo, cubemap,
                                    pass.SourceVersion, pass.Tree, pass.Name, properties, pass.SourceSchema,
                                    pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")));
                                members.Add(matrix);
                                requirements.Add(authoredMatrix != null
                                    ? LegacyAuthoredForwardAddWorldToLightProfile.Requirement(matrix, pass.SubShaderIndex, pass.PassIndex)
                                    : LegacyForwardAddWorldToLightProfile.Requirement(matrix, pass.SubShaderIndex, pass.PassIndex));
                            }
                            catch (UnsupportedShaderException) when (retainedForwardGlobals != null && bufferName == "$Globals")
                            {
                                var retained = retainedForwardGlobals.Globals.Members.Single(member => member.Parameter.Semantic == "unity_WorldToLight");
                                members.Add(retained);
                                requirements.Add(retainedForwardGlobals.Requirement(pass.SubShaderIndex, pass.PassIndex));
                            }
                        }
                    }
                    foreach (var parameter in vectors)
                    {
                        var semantic = pass.Name(Number(parameter, "m_NameIndex"));
                        var material = IsProperty(semantic, properties);
                        var arrayCount = Number(parameter, "m_ArraySize");
                        var components = Number(parameter, "m_Dim");
                        var fieldBytes = arrayCount == 0 ? components * 4 : arrayCount * 16;
                        Require((Number(parameter, "m_Type") == 0 || Number(parameter, "m_Type") == 1) && arrayCount >= 0 && arrayCount <= 4096
                            && (arrayCount == 0 || !material && Number(parameter, "m_Index") % 16 == 0
                                && (components == 4 || NativeBindingRequirements.IsDirectionalLightRadii(
                                    semantic, components, Number(parameter, "m_Type"), arrayCount)))
                            && components >= 1 && components <= 4 && Number(parameter, "m_Index") >= 0
                            && Number(parameter, "m_Index") + fieldBytes <= size, "Invalid material parameter layout: " + semantic);
                        var field = new RuntimeBufferParameter(semantic, (int)Number(parameter, "m_Index"), (int)components,
                            arrayCount: (int)arrayCount, numericType: (UnityShaderNumericType)Number(parameter, "m_Type"));
                        if (!material && bufferName == "$Globals")
                            material = IsGeneratedMaterialTextureSize(pass, record, properties, field);
                        string value = null;
                        // Preserve undeclared native Props words as obligations. Never
                        // infer values from similarly named serialized properties.
                        if (!material && originalProps == null && bufferName == LegacyOriginalPropsValueProfile.BufferName
                            && semantic?.StartsWith("_", StringComparison.Ordinal) == true)
                            value = OriginalUnknownNumericValue(pass, record, buffer, parameter, properties, requirements);
                        if (!material && value == null)
                        {
                            Require(bufferName == "$Globals" || originalProps != null && bufferName == LegacyOriginalPropsValueProfile.BufferName
                                && semantic == LegacyOriginalPropsValueProfile.Semantic,
                                "Only the native $Globals group supports external game properties: " + semantic);
                            string saturationValue = null;
                            value = originalProps != null && bufferName == LegacyOriginalPropsValueProfile.BufferName
                                && semantic == LegacyOriginalPropsValueProfile.Semantic ? originalProps.Value(field)
                                : vertexLighting != null && semantic == LegacyVertexLightingProfile.CountSemantic
                                ? LegacyVertexLightingProfile.CountValue
                                : lightmap != null && semantic == LegacyVertexLightmapProfile.NativeTransform ? LegacyVertexLightmapProfile.TransformValue
                                : lightmap != null && lightmap.HasHdrDecode && semantic == LegacyVertexLightmapProfile.HdrSemantic ? LegacyVertexLightmapProfile.HdrValue
                                : particleLighting != null && semantic == LegacyParticleLightingProfile.LightColor ? LegacyParticleLightingProfile.LightColorValue
                                : lightColor != null && semantic == LegacyForwardLightColorProfile.Semantic ? lightColor.Value(field)
                                : authoredLightColor != null && semantic == LegacyAuthoredForwardLightColorProfile.Semantic ? authoredLightColor.Value(field)
                                : originalGlow != null && semantic == LegacyOriginalGlowValueProfile.Semantic ? originalGlow.Value(field)
                                : forwardShadowResource != null && semantic == "_ShadowMapTexture_TexelSize"
                                    ? forwardShadowResource.TexelSizeValue(field)
                                : pass.NamedCapture != null && semantic == pass.NamedCapture + "_TexelSize"
                                    ? LegacyNamedCaptureProfile.TexelValue(pass.NamedCapture, field)
                                    : DeclaredCaptureTexelValue(pass, field) ?? uiClip?.Value(field)
                                    ?? MaterialTextureSizeValue(pass, properties, field)
                                    ?? LegacyCubemapHdrProfile.Value(field, size, record, stage, stereo, cubemap, pass.SourceVersion, pass.Tree, pass.Name, properties)
                                    ?? (saturationValue = OriginalStarNestSaturationValue(pass, properties, field, size))
                                    ?? (pass.SinglePassBloomFog ? LegacySinglePassBloomFogProfile.Value(field) : null)
                                    ?? OriginalUserUniformValue(pass, record, buffer, parameter, properties, userUniforms)
                                    ?? OriginalUnknownNumericValue(pass, record, buffer, parameter, properties, requirements)
                                    ?? NativeBindingRequirements.GameValue(semantic, field.ComponentCount, (int)field.NumericType, field.ArrayCount,
                                        pass.UnadmittedGraph, pass.SubShaderIndex, pass.PassIndex, requirements);
                            if (semantic == LegacyCubemapHdrProfile.Semantic)
                                requirements.Add(LegacyCubemapHdrProfile.Requirement(value, pass.SubShaderIndex, pass.PassIndex));
                            if (saturationValue != null)
                                requirements.Add(new ShaderRuntimeRequirement("OriginalStarNestSaturation", semantic,
                                    value, pass.SubShaderIndex, pass.PassIndex));
                        }
                        members.Add(new RuntimeNativeBufferMember(field, material, value));
                    }
                    if (members.Any(m => !m.IsMaterialProperty))
                    {
                        var masks = new int[size / 16];
                        foreach (var member in members)
                        {
                            var field = member.Parameter; var component = field.ByteOffset % 16 / 4;
                            RequireValid(field.ByteOffset % 4 == 0 && component + field.ComponentCount <= 4, "Unaligned native field: " + field.Semantic);
                            var mask = ((1 << field.ComponentCount) - 1) << component; var row = field.ByteOffset / 16;
                            for (var element = 0; element < Math.Max(1, field.MatrixRows) * Math.Max(1, field.ArrayCount); element++)
                            {
                                RequireValid((masks[row + element] & mask) == 0, "Overlapping native fields: " + field.Semantic);
                                masks[row + element] |= mask;
                            }
                        }
                        if (vertexLighting != null && bufferName == "$Globals") masks[6] = 1;
                        if (particleLighting != null && bufferName == "$Globals") masks = particleLighting.GlobalsMasks.ToArray();
                        if (lightColor != null && bufferName == "$Globals") masks[lightColor.LightColorByteOffset / 16] = lightColor.ReadableMask;
                        if (authoredLightColor != null && bufferName == "$Globals") masks[authoredLightColor.LightColorByteOffset / 16] = authoredLightColor.ReadableMask;
                        if (originalGlow != null && bufferName == "$Globals") masks[originalGlow.GlowByteOffset / 16] |= originalGlow.ReadableMask;
                        if (originalProps != null && bufferName == LegacyOriginalPropsValueProfile.BufferName) masks = originalProps.PropsReadableMasks;
                        if (pixelLightMatrix != null)
                            for (int row = pixelLightMatrix.MatrixByteOffset / 16; row < pixelLightMatrix.MatrixByteOffset / 16 + 4; row++)
                                masks[row] = pixelLightMatrix.ReadableMatrixMask;
                        buffers[buffers.Count - 1] = new ConstantBufferSlot(slot, size / 16, masks);
                        var profile = new RuntimeNativeBufferPlan(bufferName, size, members.OrderBy(m => m.Parameter.ByteOffset).ToList().AsReadOnly());
                        foreach (var uniform in userUniforms)
                            requirements.Add(OriginalUserUniformProfile.Requirement(uniform, profile, pass.SubShaderIndex, pass.PassIndex));
                        if (members.Any(member => !member.IsMaterialProperty && !userUniforms.Any(uniform => uniform.BindingName == member.Parameter.Semantic)))
                        requirements.Add(new ShaderRuntimeRequirement("NativeGlobalBuffer", bufferName,
                            "Preserve Unity native property resolution for the complete reported group. Supply every non-material member from verified source game/renderer values before its draw; retain material fields and overrides. Do not bind a replacement constant buffer or invent missing values.",
                            pass.SubShaderIndex, pass.PassIndex, nativeBuffer: profile));
                    }
                }
            }
            RequireValid(Items(record, "m_ConstantBufferBindings").Count == buffers.Count, "Missing or extra constant-buffer metadata bindings");
            var forwardAddLightResources = pixelLightMatrixQualified
                ? LegacyForwardAddLightResourceProfile.CreateWithSourceIfPresent(record, stage, stereo, cubemap,
                    pass.SourceVersion, pass.Tree, pass.Name, properties, pass.SourceSchema,
                    pass.SourceSchema == null ? 0 : pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex"))) : null;
            if (forwardAddLightResources != null)
            {
                forwardAddLightResources.ValidateProgram(originalDxbc);
                requirements.Add(forwardAddLightResources.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var originalAudioTexture = pass.SinglePassBloomFog ? null : LegacyOriginalAudioTextureProfile.CreateIfPresent(record, stage, stereo, cubemap,
                pass.SourceVersion, pass.Tree, pass.Name, properties);
            if (originalAudioTexture != null)
            {
                originalAudioTexture.ValidateProgram(originalDxbc);
                requirements.Add(originalAudioTexture.Requirement(pass.SubShaderIndex, pass.PassIndex));
            }
            var textures = new List<TextureSlot>(); var samplers = new HashSet<int>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                var semantic = pass.Name(Number(texture, "m_NameIndex")); var dimension = (int)Number(texture, "m_Dim"); var depth = semantic == "_CameraDepthTexture";
                var hasProperty = properties.TryGetValue(semantic, out var property);
                var propertyDimension = hasProperty && Number(property, "m_Type") == 4 ? Number(Field(property, "m_DefTexture"), "m_TexDim") : 0;
                var native = !depth && !hasProperty ? NativeBindingRequirements.Texture(semantic, dimension) : null;
                string nativeKind = "NativeGlobalTexture";
                if (!depth && !hasProperty && native == null)
                {
                    native = LegacyOriginalBrdfLookupProfile.CreateIfPresent(semantic, texture, record, stage, pass.SourceVersion);
                    if (native != null) nativeKind = "OriginalBrdfLookupResource";
                }
                if (originalAudioTexture != null && semantic == LegacyOriginalAudioTextureProfile.Semantic)
                {
                    native = originalAudioTexture.Texture;
                    nativeKind = "OriginalAudioTextureResource";
                }
                if (customBloom?.Texture(semantic) != null)
                {
                    native = customBloom.Texture(semantic);
                    nativeKind = "LegacyCustomBloomSourceTexture";
                }
                if (!hasProperty && pass.NamedCapture != null && semantic == pass.NamedCapture)
                {
                    native = LegacyNamedCaptureProfile.Texture(semantic, dimension);
                    nativeKind = "OriginalNamedCaptureTexture";
                }
                else if (!hasProperty && pass.DeclaredNamedCaptures != null
                    && pass.DeclaredNamedCaptures.TryGetValue(semantic, out var producerPasses))
                {
                    native = LegacyNamedCaptureProfile.DeclaredTexture(semantic, dimension, pass.SubShaderIndex, producerPasses);
                    nativeKind = "OriginalNamedCaptureTexture";
                }
                if (pass.SinglePassBloomFog && LegacySinglePassBloomFogProfile.Texture(semantic) != null)
                {
                    native = LegacySinglePassBloomFogProfile.Texture(semantic);
                    nativeKind = "OriginalSinglePassBloomFogResource";
                }
                if (pass.BloomFog && semantic == LegacyBloomFogProfile.TextureName)
                {
                    native = LegacyBloomFogProfile.Texture();
                    nativeKind = "OriginalBloomFogPrepass";
                }
                if (lightmap != null && semantic == "unity_Lightmap")
                { native = lightmap.Texture; nativeKind = "LegacyVertexLightmapTexture"; }
                bool screenShadow = particleLighting != null && particleLighting.ScreenShadow && semantic == "_ShadowMapTexture";
                if (diffuseLighting?.Resources.Texture(semantic) != null)
                {
                    native = diffuseLighting.Resources.Texture(semantic); nativeKind = diffuseLighting.Resources.Kind(semantic);
                    if (diffuseLighting.Resources.IsScreenResource(semantic)) { screenShadow = true; if (stereo) arrays.Add(semantic); }
                }
                if (particleLighting?.LightingTexture != null && semantic == particleLighting.LightingTexture.BindingName)
                { native = particleLighting.LightingTexture; nativeKind = "LegacyParticleLightingTexture"; }
                if (shadowCaster?.DitherTexture != null && semantic == shadowCaster.DitherTexture.BindingName)
                { native = shadowCaster.DitherTexture; nativeKind = "LegacyShadowCasterDitherResource"; }
                if (remainingShadowCaster?.Texture(semantic) != null)
                { native = remainingShadowCaster.Texture(semantic); nativeKind = "RemainingShadowCasterDitherResource"; }
                if (extendedShadowCaster?.Texture(semantic) != null)
                { native = extendedShadowCaster.Texture(semantic); nativeKind = "ExtendedShadowCasterDitherResource"; }
                if (originalShadowDither != null && semantic == originalShadowDither.Texture.BindingName)
                { native = originalShadowDither.Texture; nativeKind = "OriginalShadowDitherTextureResource"; }
                if (authoredSurface?.Texture(semantic) != null)
                {
                    native = authoredSurface.Texture(semantic); nativeKind = authoredSurface.TextureKind(semantic);
                    if (semantic == "_ShadowMapTexture" && authoredSurface.ArrayScreenShadow) { screenShadow = true; arrays.Add(semantic); }
                }
                if (standardLighting?.Resources.Texture(semantic) != null)
                {
                    native = standardLighting.Resources.Texture(semantic); nativeKind = standardLighting.Resources.Kind(semantic);
                    if (semantic == "_ShadowMapTexture" && standardLighting.Resources.ArrayScreenShadow) { screenShadow = true; arrays.Add(semantic); }
                }
                if (forwardShadowResource != null && semantic == forwardShadowResource.Texture.BindingName)
                {
                    native = forwardShadowResource.Texture; nativeKind = "OriginalForwardShadowResource";
                    if (forwardShadowResource.ArrayScreenShadow) { screenShadow = true; arrays.Add(semantic); }
                }
                if (!hasProperty && native == null && shadowReceiver?.Texture != null && semantic == shadowReceiver.Texture.BindingName)
                {
                    native = shadowReceiver.Texture; nativeKind = "OriginalShadowReceiverResource";
                }
                if (retainForwardShadows && semantic == LegacyForwardShadowResourceProfile.Semantic)
                {
                    Require(!hasProperty && native == null && !screenShadow && !arrays.Contains(semantic),
                        "Retained original shadow pass cannot mix authored/retained resources with an independently transformed screen resource");
                    native = LegacyRetainedForwardShadowProfile.Texture(texture, record, stage, stereo, pass.SourceVersion, pass.Name, retainedForwardShadows);
                    nativeKind = "OriginalRetainedForwardShadowResource";
                }
                if (lightBuffer != null && semantic == lightBuffer.Texture.BindingName)
                {
                    native = lightBuffer.Texture; nativeKind = "OriginalPrepassLightBufferResource";
                    screenShadow = true;
                    if (lightBuffer.ArrayScreenResource) arrays.Add(semantic);
                }
                if (forwardAddLightResources?.Texture(semantic) != null)
                {
                    native = forwardAddLightResources.Texture(semantic); nativeKind = "OriginalForwardAddLightResources";
                }
                if (!depth && native == null && (semantic == "unity_SpecCube0" || semantic == "unity_SpecCube1" || semantic == "unity_ProbeVolumeSH"))
                {
                    // Probe-cube sampling can omit every HDR/box buffer field. Its
                    // native texture receipt is independent of any declared probe CB.
                    native = hasProperty ? null : LegacyNativePerDrawProfiles.Texture(semantic, dimension);
                    if (native != null)
                    {
                        nativeKind = "NativeReflectionProbeTexture";
                    }
                    else
                    {
                        native = LegacyProbeVolumeProfiles.Texture(semantic, dimension);
                        if (native != null)
                        {
                            Require(volumeProfile, "Native LPPV Texture3D requires this program's exact UnityProbeVolume112 profile");
                            nativeKind = "NativeProbeVolumeTexture";
                        }
                    }
                }
                if (!hasProperty && native == null && retainedForwardFragment)
                {
                    native = retainedForwardGlobals.Texture(semantic, dimension);
                    if (native != null) nativeKind = "OriginalForwardGlobalsResource";
                }
                if (pass.RetainedForwardShadowSource != null && semantic == LegacyForwardShadowResourceProfile.Semantic && stage == 0)
                {
                    var ownership = nativeKind == "OriginalRetainedForwardShadowResource"
                        ? ForwardShadowResourceOwnership.Retained : ForwardShadowResourceOwnership.Existing;
                    Require(pass.ShadowResourceOwnership == ForwardShadowResourceOwnership.Unset || pass.ShadowResourceOwnership == ownership,
                        "Original forward-shadow source pass cannot mix retained and existing resource authorities");
                    pass.ShadowResourceOwnership = ownership;
                }
                if (!depth && !hasProperty && native == null && (pass.UnadmittedGraph
                    || HasUnownedTextureTransform(pass, record, stage, dimension, semantic, properties)))
                {
                    Require(dimension == 2 || dimension == 3 || dimension == 4,
                        "Unsupported original external texture dimension: " + semantic);
                    native = new RuntimeNativeTexturePlan(semantic, dimension,
                        "UNFULFILLED original externally supplied texture " + semantic
                        + ". Retain the exact source draw resource, serialized view dimension, format, contents, mip levels,"
                        + " sampler, coordinate convention, camera/eye correspondence, producer timing and lifetime."
                        + " Its native identity and producer are unknown. Preserve the original declaration and sampling instructions;"
                        + " do not substitute a host texture, infer a capture, change its dimension or supply a default."
                        + " This offline-only descriptor does not authorize a generic native provider or runtime admission.");
                    nativeKind = "UnadmittedOriginalTextureValue";
                }
                // SerializedTextureProperty.m_TexDim uses TextureDimension: Any (1) permits assignment,
                // not dimension-independent sampling. Keep the compiled declaration concrete below.
                Require(!ShaderSerializationSchema.MultisampledTexture(texture) && (depth || screenShadow ? dimension == 2 : native != null || propertyDimension > 0 && (propertyDimension == 1 || propertyDimension == dimension)), "Texture requires an exact runtime resource service or has incompatible material dimensions: " + semantic);
                Require(dimension == 2 || dimension == 3 || dimension == 4, "Unsupported material texture dimension: " + semantic);
                var textureSlot = (int)Number(texture, "m_Index"); var sampler = (int)Number(texture, "m_SamplerIndex");
                RequireValid(textureSlot >= 0 && textureSlot < 128 && sampler >= -1 && sampler < 16, "Invalid material texture or sampler slot: " + semantic);
                textures.Add(new TextureSlot(textureSlot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6, (depth || screenShadow) && stereo));
                if (sampler >= 0) samplers.Add(sampler);
                if (!depth && native == null && propertyDimension == 1)
                    requirements.Add(new ShaderRuntimeRequirement("MaterialTextureDimension", semantic,
                        "Unfulfilled material texture assignment obligation: this Any property is sampled as " + (dimension == 2 ? "Texture2D" : dimension == 3 ? "Texture3D" : "Cubemap")
                        + ". Prove the original producer and per-draw assignment on consumer-owned material copies, including renderer overrides and default/null behavior; verify the effective bound resource matches this concrete dimension before drawing. Preserve the original resource, sampler and ownership. No replacement texture, capture or provider is supplied; reject runtime registration until this obligation is fulfilled.",
                        pass.SubShaderIndex, pass.PassIndex));
                if (native != null)
                    requirements.Add(new ShaderRuntimeRequirement(nativeKind, semantic, native.RequiredValue,
                        pass.SubShaderIndex, pass.PassIndex, nativeTexture: native));
                if (screenShadow && particleLighting != null)
                {
                    if (stereo) arrays.Add(semantic);
                    requirements.Add(particleLighting.ScreenShadowRequirement(pass.SubShaderIndex, pass.PassIndex, stereo));
                }
                if (depth)
                {
                    Require(stage == 0, "Depth-texture sampling is only supported in the fragment stage");
                    if (stereo) arrays.Add(semantic);
                    requirements.Add(new ShaderRuntimeRequirement("CameraDepthTexture", semantic, "Provide active camera depth at this binding: Texture2D for compatibility MONO, Texture2DArray with both eye slices for compatibility SPI. Preserve the original depth convention and sampling time; enable URP depth production."));
                }
            }
            var inlineSamplers = OriginalSourceInlineSamplers.Read(record);
            foreach (var sampler in inlineSamplers)
            {
                Require(sampler.Descriptor == 1 || sampler.Descriptor == 2 || !samplers.Contains(sampler.Register),
                    "Opaque structural inline sampler overlaps a texture-owned sampler slot");
                samplers.Add(sampler.Register);
            }
            return new ProgramRetargetingPlan(stage, buffers, textures, samplers, eyes, stereoBuffer, rows, stereo && stage != 0, stereo, scalarTail,
                vertexLighting == null ? new SignedScalarInputRange[0] : new[] { vertexLighting.CountRange }, objectInstancing?.Plan, instanceStage?.Plan);
        }

        private static bool PreserveProgramlessMeta(AssetTypeValueField tree, AssetTypeValueField pass, string version)
        {
            var modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second")).ToArray();
            if (modes.Length != 1 || !modes[0].Equals("Meta", StringComparison.OrdinalIgnoreCase)) return false;
            if (new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                .Any(stage => Items(Field(pass, stage), "m_SubPrograms").Count != 0)) return false;
            // No target or other backend can hide here: all original platform and stage records are checked.
            // The complete target-table coverage check below also rejects orphaned program payloads.
            Require(version == "2018.3.10f1" && Field(tree, "m_ShaderIsBaked").AsBool
                && Items(tree, "platforms").Count == 1 && Number(Items(tree, "platforms")[0]) == 4
                && Number(pass, "m_ProgramMask") == 6 && Items(pass, "m_NameIndices").Count == 0
                && Items(Field(pass, "m_Tags"), "tags").Count == 0 && Text(pass, "m_Name") == "",
                "Unqualified programless Meta record or backend layout");
            return true;
        }

        // Unity supplies this vector with the material's texture, including its default and overrides.
        // A camera or game resource still needs the existing runtime owner.
        private static bool IsGeneratedMaterialTextureSize(Pass pass, AssetTypeValueField record,
            Dictionary<string, AssetTypeValueField> properties, RuntimeBufferParameter field)
        {
            const string suffix = "_TexelSize";
            if (!field.Semantic.EndsWith(suffix, StringComparison.Ordinal) || field.NumericType != UnityShaderNumericType.Float32
                || field.ComponentCount != 4 || field.ArrayCount != 0 || field.ByteOffset % 16 != 0)
                return false;

            string textureName = field.Semantic.Substring(0, field.Semantic.Length - suffix.Length);
            if (textureName == pass.NamedCapture || DeclaredCaptureForTexel(pass, field.Semantic) != null
                || textureName == "_CameraDepthTexture" || textureName == "_CameraOpaqueTexture" || textureName == "_ShadowMapTexture"
                || NativeBindingRequirements.Texture(textureName, 2) != null
                || !properties.TryGetValue(textureName, out var property) || Number(property, "m_Type") != 4
                || Number(Field(property, "m_DefTexture"), "m_TexDim") != 2)
                return false;

            bool found = false;
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                if (pass.Name(Number(texture, "m_NameIndex")) != textureName) continue;
                if (found || Number(texture, "m_Dim") != 2 || ShaderSerializationSchema.MultisampledTexture(texture)) return false;
                found = true;
            }
            return found;
        }

        private static string MaterialTextureSizeValue(Pass pass, Dictionary<string, AssetTypeValueField> properties,
            RuntimeBufferParameter field)
        {
            const string suffix = "_TexelSize";
            if (pass.SourceVersion != "2019.3.15f1" || !field.Semantic.EndsWith(suffix, StringComparison.Ordinal)) return null;
            var textureName = field.Semantic.Substring(0, field.Semantic.Length - suffix.Length);
            if (!properties.TryGetValue(textureName, out var property)) return null;
            Require(Number(property, "m_Type") == 4 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 2
                && field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 4 && field.ArrayCount == 0,
                "Original material texture size requires one Float32 vector4 for an authored Texture2D: " + field.Semantic);
            var declarations = pass.Stages.SelectMany(stage => stage.Original)
                .SelectMany(variant => Items(variant.Record, "m_TextureParams"))
                .Where(texture => pass.Name(Number(texture, "m_NameIndex")) == textureName).ToArray();
            Require(declarations.Length > 0 && declarations.All(texture => Number(texture, "m_Dim") == 2
                && !ShaderSerializationSchema.MultisampledTexture(texture)),
                "Original material texture size lacks its exact compiled Texture2D declaration: " + field.Semantic);
            return "UNFULFILLED original Float32 texture-size vector for the effective authored " + textureName
                + " Texture2D. Preserve all four original words, signs and orientation together with the original resource, view, dimensions,"
                + " material/renderer overrides, native property precedence and draw lifetime. Retain this field in the unchanged mixed native"
                + " group; never replace the group, compute substitute reciprocals, resize per eye, infer defaults or change sampling arithmetic."
                + " The exact original2019.3 property contract qualifies ownership, not a native value/resource producer or runtime admission.";
        }

        private static bool HasNamedCaptureInputs(Pass pass)
            => pass.NamedCapture != null || pass.NamedCaptureInputs != null && pass.NamedCaptureInputs.Length != 0;

        private static IEnumerable<string> StereoCaptureNames(Pass pass)
            => pass.NamedCapture != null ? new[] { pass.NamedCapture } : pass.NamedCaptureInputs;

        private static string DeclaredCaptureForTexel(Pass pass, string semantic)
        {
            const string suffix = "_TexelSize";
            if (pass.DeclaredNamedCaptures == null || !semantic.EndsWith(suffix, StringComparison.Ordinal)) return null;
            string capture = semantic.Substring(0, semantic.Length - suffix.Length);
            return pass.DeclaredNamedCaptures.ContainsKey(capture) ? capture : null;
        }

        private static string DeclaredCaptureTexelValue(Pass pass, RuntimeBufferParameter field)
        {
            string capture = DeclaredCaptureForTexel(pass, field.Semantic);
            return capture == null ? null : LegacyNamedCaptureProfile.DeclaredTexelValue(capture, field,
                pass.SubShaderIndex, pass.DeclaredNamedCaptures[capture]);
        }

        private static string[] ReadDeclaredNamedCaptureInputs(Pass pass, Dictionary<string, AssetTypeValueField> properties)
        {
            if (pass.DeclaredNamedCaptures == null) return new string[0];
            var records = pass.Stages.SelectMany(stage => stage.Original).Select(variant => variant.Record).ToArray();
            var textures = records.SelectMany(record => Items(record, "m_TextureParams"))
                .Select(texture => pass.Name(Number(texture, "m_NameIndex")))
                .Where(name => !properties.ContainsKey(name) && pass.DeclaredNamedCaptures.ContainsKey(name));
            var texels = records.SelectMany(record => Items(record, "m_ConstantBuffers"))
                .SelectMany(group => Items(group, "m_VectorParams"))
                .Select(field => pass.Name(Number(field, "m_NameIndex"))).Where(name => !IsProperty(name, properties))
                .Select(name => DeclaredCaptureForTexel(pass, name)).Where(name => name != null);
            return textures.Concat(texels).Distinct(StringComparer.Ordinal)
                .OrderBy(name => pass.DeclaredNamedCaptures[name][0]).ThenBy(name => name, StringComparer.Ordinal).ToArray();
        }

        private static string OriginalUserUniformValue(Pass pass, AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField parameter, Dictionary<string, AssetTypeValueField> properties, List<OriginalUserUniformData> uniforms)
        {
            if (pass.UnadmittedGraph || pass.OriginalProperties == null) return null;
            string semantic = pass.Name(Number(parameter, "m_NameIndex"));
            // Unknown underscore-prefixed names can belong to engine protocols. They retain
            // the existing semantic gate; this source-only profile covers bare user names.
            bool EngineOwned(string name) => name.StartsWith("_", StringComparison.Ordinal);
            if (!OriginalUserUniformProfile.IsCandidateName(semantic, IsProperty(semantic, properties), EngineOwned)) return null;
            // The caller supplies the complete Shader property vector separately from pass metadata.
            var uniform = OriginalUserUniformProfile.Read(record, group, parameter, pass.OriginalProperties,
                pass.Name, false, EngineOwned);
            uniforms.Add(uniform);
            return "UNFULFILLED original native user-uniform resolution for " + semantic + "; no value or default was supplied.";
        }

        // This fallback supplies no semantic or value. Specialized classifiers run first;
        // their exceptions are not caught or turned into unknown-input descriptors.
        private static bool IsOriginalUnknownNumeric(Pass pass, AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField parameter, Dictionary<string, AssetTypeValueField> properties)
        {
            var schema = pass.SourceSchema;
            if (pass.UnadmittedGraph || pass.OriginalProperties == null || schema == null || schema.IsPlayer
                || schema.EntrySize != (schema.HasLocalKeywordArrays ? 12 : 8)
                || pass.OriginalEnvelopeVersion == null
                || !schema.SupportsEnvelope(pass.OriginalEnvelopeVersion((int)Number(record, "m_BlobIndex")))
                || pass.Name(Number(group, "m_NameIndex")) != "$Globals"
                    && pass.Name(Number(group, "m_NameIndex")) != LegacyOriginalPropsValueProfile.BufferName) return false;
            string semantic = pass.Name(Number(parameter, "m_NameIndex"));
            long type = Number(parameter, "m_Type"), width = Number(parameter, "m_Dim");
            return !string.IsNullOrEmpty(semantic) && !IsProperty(semantic, properties)
                && !semantic.StartsWith("unity_", StringComparison.Ordinal)
                && !semantic.StartsWith("Unity", StringComparison.Ordinal)
                && !semantic.StartsWith("glstate_", StringComparison.Ordinal)
                && !NativeBindingRequirements.HasGameValue(semantic)
                && semantic != LegacyForwardLightColorProfile.Semantic
                && Number(parameter, "m_ArraySize") == 0
                && (type == (int)UnityShaderNumericType.Float32 && width >= 1 && width <= 4
                    || type == (int)UnityShaderNumericType.Int32 && width == 1
                        && pass.Name(Number(group, "m_NameIndex")) == "$Globals"
                        && BundleConverter.IsPackedMeshUserGlobal(semantic) && !StereoBlitResult.IsLightVolumeInput(semantic));
        }

        private static bool HasUnownedTextureTransform(Pass pass, AssetTypeValueField record, int stage,
            int dimension, string texture, Dictionary<string, AssetTypeValueField> properties)
        {
            string transform = texture + "_ST";
            bool HasTransform(AssetTypeValueField source)
            {
                foreach (var group in Items(source, "m_ConstantBuffers"))
                    foreach (var parameter in Items(group, "m_VectorParams"))
                        if (pass.Name(Number(parameter, "m_NameIndex")) == transform
                            && IsOriginalUnownedTransform(pass, source, group, parameter, properties)) return true;
                return false;
            }
            if (HasTransform(record)) return true;
            // A fragment may sample UVs transformed in the vertex stage. Require
            // the same unowned transform in every vertex variant of this pass.
            if (stage != 0 || dimension != 2) return false;
            foreach (var source in pass.Stages)
            {
                if (source.Kind != 1) continue;
                foreach (var variant in source.Original)
                    if (!HasTransform(variant.Record)) return false;
                return source.Original.Count != 0;
            }
            return false;
        }

        private static bool IsOriginalUnownedTransform(Pass pass, AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField parameter, Dictionary<string, AssetTypeValueField> properties)
            => pass.Name(Number(group, "m_NameIndex")) == "$Globals"
                && pass.Name(Number(parameter, "m_NameIndex")).EndsWith("_ST", StringComparison.Ordinal)
                && Number(parameter, "m_Dim") == 4 && IsOriginalUnknownNumeric(pass, record, group, parameter, properties);

        private static string OriginalUnknownNumericValue(Pass pass, AssetTypeValueField record, AssetTypeValueField group,
            AssetTypeValueField parameter, Dictionary<string, AssetTypeValueField> properties,
            List<ShaderRuntimeRequirement> requirements)
        {
            if (!IsOriginalUnknownNumeric(pass, record, group, parameter, properties)) return null;
            return NativeBindingRequirements.GameValue(pass.Name(Number(parameter, "m_NameIndex")), (int)Number(parameter, "m_Dim"),
                (int)Number(parameter, "m_Type"), 0, true, pass.SubShaderIndex, pass.PassIndex, requirements);
        }

        private static string OriginalStarNestSaturationValue(Pass pass, Dictionary<string, AssetTypeValueField> properties,
            RuntimeBufferParameter field, int bufferSize)
        {
            if (field.Semantic != "_PostSat"
                || pass.SourceVersion != "2018.1.6f1" && pass.SourceVersion != "2019.3.15f1" && pass.SourceVersion != "2019.3.2f1") return null;
            var propertyTypes = new[] { (Name: "_PostSaturation", Type: 3L), (Name: "_HueShift", Type: 3L),
                (Name: "_StarNestMainColor", Type: 0L), (Name: "_Saturation", Type: 3L),
                (Name: "_Formuparam", Type: 3L), (Name: "_Tile", Type: 3L) };
            if (!propertyTypes.All(expected => properties.TryGetValue(expected.Name, out var property)
                && Number(property, "m_Type") == expected.Type)) return null;
            var modes = new[] { "ForwardBase", "ForwardAdd", "PrepassBase", "PrepassFinal", "Deferred" };
            var tags = Items(Field(Field(pass.Tree, "m_State"), "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                .Select(tag => Text(tag, "second")).ToArray();
            if (tags.Length != 1 || !modes.Contains(tags[0], StringComparer.OrdinalIgnoreCase)) return null;
            if (pass.SourceVersion == "2019.3.2f1")
            {
                var types = new[] { (Name: "_Iterations", Type: 3L), (Name: "_Volsteps", Type: 3L),
                    (Name: "_UVOffset", Type: 3L), (Name: "_Zoom", Type: 3L), (Name: "_StarNestMainColor", Type: 0L),
                    (Name: "_CLAMPOUT", Type: 2L), (Name: "_HueShift", Type: 3L), (Name: "_PostSaturation", Type: 3L),
                    (Name: "_Scroll", Type: 1L), (Name: "_Center", Type: 1L), (Name: "_3DRotation", Type: 2L),
                    (Name: "_Rotation", Type: 1L), (Name: "_Formuparam", Type: 3L), (Name: "_StepSize", Type: 3L),
                    (Name: "_Tile", Type: 3L), (Name: "_Brightness", Type: 3L), (Name: "_Darkmatter", Type: 3L),
                    (Name: "_DarkmatterContrastMultiplier", Type: 3L), (Name: "_Distfading", Type: 3L),
                    (Name: "_Saturation", Type: 3L), (Name: "_BSGlow", Type: 3L), (Name: "_Mode", Type: 2L),
                    (Name: "_SrcBlend", Type: 2L), (Name: "_DstBlend", Type: 2L), (Name: "_ZWrite", Type: 2L) };
                bool packing = pass.PassIndex == 0 && bufferSize == 224 && field.ByteOffset == 100
                    || pass.PassIndex == 1 && (bufferSize == 224 && field.ByteOffset == 100 || bufferSize == 288 && field.ByteOffset == 164)
                    || (pass.PassIndex == 3 || pass.PassIndex == 4) && bufferSize == 240 && field.ByteOffset == 100;
                if (!(properties.Count == types.Length && types.All(expected => properties.TryGetValue(expected.Name, out var property)
                        && Number(property, "m_Type") == expected.Type)
                    && pass.SubShaderIndex == 0 && pass.PassIndex < modes.Length && tags.Length == 1
                    && tags[0].Equals(modes[pass.PassIndex], StringComparison.OrdinalIgnoreCase))) return null;
                Require(field.MatrixRows == 0 && packing,
                    "Unqualified original2019.3.2 StarNest saturation pass/property packing");
            }
            bool textureFamily = false;
            if (pass.SourceVersion == "2019.3.15f1")
            {
                var types = new[] { (Name: "_MainTex", Type: 4L), (Name: "_Iterations", Type: 3L),
                    (Name: "_Volsteps", Type: 3L), (Name: "_UVOffset", Type: 3L), (Name: "_Zoom", Type: 3L),
                    (Name: "_StarNestMainColor", Type: 0L), (Name: "_CLAMPOUT", Type: 2L), (Name: "_HueShift", Type: 3L),
                    (Name: "_PostSaturation", Type: 3L), (Name: "_Scroll", Type: 1L), (Name: "_Center", Type: 1L),
                    (Name: "_3DRotation", Type: 2L), (Name: "_Rotation", Type: 1L), (Name: "_Formuparam", Type: 3L),
                    (Name: "_StepSize", Type: 3L), (Name: "_Tile", Type: 3L), (Name: "_Brightness", Type: 3L),
                    (Name: "_Darkmatter", Type: 3L), (Name: "_DarkmatterContrastMultiplier", Type: 3L),
                    (Name: "_Distfading", Type: 3L), (Name: "_Saturation", Type: 3L), (Name: "_BSGlow", Type: 3L),
                    (Name: "_Mode", Type: 2L), (Name: "_SrcBlend", Type: 2L), (Name: "_DstBlend", Type: 2L),
                    (Name: "_ZWrite", Type: 2L) };
                bool packing = pass.PassIndex == 0 && bufferSize == 240 && field.ByteOffset == 100
                    || pass.PassIndex == 1 && (bufferSize == 240 && field.ByteOffset == 100 || bufferSize == 304 && field.ByteOffset == 164)
                    || (pass.PassIndex == 3 || pass.PassIndex == 4) && bufferSize == 256 && field.ByteOffset == 100;
                textureFamily = field.MatrixRows == 0 && packing
                    && properties.Count == types.Length && types.All(expected => properties.TryGetValue(expected.Name, out var property)
                        && Number(property, "m_Type") == expected.Type)
                    && pass.SubShaderIndex == 0 && pass.PassIndex < modes.Length
                    && tags[0].Equals(modes[pass.PassIndex], StringComparison.OrdinalIgnoreCase);
            }
            Require(field.NumericType == UnityShaderNumericType.Float32 && field.ComponentCount == 1 && field.ArrayCount == 0
                && (textureFamily
                    || field.ByteOffset == 100 && (bufferSize == 224 || bufferSize == 240
                            || pass.SourceVersion == "2018.1.6f1" && bufferSize == 256)
                        || field.ByteOffset == 164 && bufferSize == 288),
                "Unqualified original StarNest saturation scalar/property layout");
            return "UNFULFILLED original external _PostSat Float32 scalar in this unchanged mixed native group."
                + " Preserve its exact original word, native property precedence and draw lifetime, including all material fields and overrides."
                + " _PostSat is distinct from the authored _PostSaturation property; do not rename, alias, derive or default its value."
                + " The original shader input identity/layout is qualified; its original producer and runtime admission remain unproved.";
        }

        private static bool IsProperty(string name, Dictionary<string, AssetTypeValueField> properties)
            => properties.ContainsKey(name) || name.EndsWith("_ST", StringComparison.Ordinal)
                && properties.TryGetValue(name.Substring(0, name.Length - 3), out var texture) && Number(texture, "m_Type") == 4;

        private static void CheckEye(AssetTypeValueField parameter, Pass pass, int offset)
            => Require(pass.Name(Number(parameter, "m_NameIndex")) == "unity_StereoEyeIndex" && Number(parameter, "m_Index") == offset
                && Number(parameter, "m_Type") == 1 && Number(parameter, "m_Dim") == 1 && Number(parameter, "m_ArraySize") == 0, "Unsupported eye-index field");

        // Native merging has a different write set and uses a private deep
        // copy. Compatibility records own only the fields edited below.
        private static AssetTypeValueField CopyCompatibilityRecord(AssetTypeValueField source, string keywordField,
            bool editBuffers, bool editTextures)
            => CopyBranch(source, field =>
            {
                if (field.FieldName == keywordField || field.FieldName is "m_BlobIndex" or "m_ShaderRequirements"
                    || editTextures && field.FieldName == "m_TextureParams") return field.Clone();
                if (editBuffers && field.FieldName is "m_ConstantBuffers" or "m_ConstantBufferBindings")
                    return CopyRows(field);
                return field;
            });

        private static AssetTypeValueField CopyBuffer(AssetTypeValueField buffer)
            => CopyBranch(buffer, static field => field.FieldName switch
            {
                "m_NameIndex" or "m_Size" => field.Clone(),
                "m_VectorParams" or "m_MatrixParams" => CopyRows(field),
                _ => field
            });

        private static void ApplyBufferEdit(AssetTypeValueField record, Pass pass, BufferBindingEdit edit)
        {
            var sourceIndex = pass.Index(edit.SourceName); var targetIndex = pass.Index(edit.TargetName);
            var buffers = Items(record, "m_ConstantBuffers");
            for (int i = 0; i < buffers.Count; i++)
            {
                if (Number(buffers[i], "m_NameIndex") != sourceIndex) continue;
                var buffer = buffers[i] = CopyBuffer(buffers[i]);
                SetNumber(Field(buffer, "m_NameIndex"), targetIndex); SetNumber(Field(buffer, "m_Size"), edit.TargetSize);
                EditParameters(Array(Field(buffer, "m_VectorParams")));
                EditParameters(Array(Field(buffer, "m_MatrixParams")));
            }
            var bindings = Items(record, "m_ConstantBufferBindings");
            for (int i = 0; i < bindings.Count; i++)
            {
                if (Number(bindings[i], "m_NameIndex") != sourceIndex) continue;
                var binding = bindings[i] = bindings[i].Clone();
                SetNumber(Field(binding, "m_NameIndex"), targetIndex);
            }

            void EditParameters(AssetTypeValueField array)
            {
                var parameters = array.Children;
                int count = 0;
                for (int i = 0; i < parameters.Count; i++)
                {
                    var parameter = parameters[i];
                    var name = pass.Name(Number(parameter, "m_NameIndex"));
                    bool move = edit.ParameterOffsets.TryGetValue(name, out var offset);
                    if (move && !offset.HasValue) continue;
                    bool resize = edit.ParameterArraySizes.TryGetValue(name, out var size);
                    if (move || resize)
                    {
                        parameter = parameter.Clone();
                        if (move) SetNumber(Field(parameter, "m_Index"), offset.Value);
                        if (resize) SetNumber(Field(parameter, "m_ArraySize"), size);
                    }
                    parameters[count++] = parameter;
                }
                parameters.RemoveRange(count, parameters.Count - count);
                ReplaceArray(array, parameters);
            }
        }

        private static void AddTag(AssetTypeValueField tags, string name, string value)
        {
            var array = Array(Field(tags, "tags"));
            Require(!array.Children.Any(p => Text(p, "first").Equals(name, StringComparison.OrdinalIgnoreCase)), "Existing " + name + " tag is preserved; optional tag insertion cannot replace it");
            AppendPair(array, name, value);
        }
    }
}
