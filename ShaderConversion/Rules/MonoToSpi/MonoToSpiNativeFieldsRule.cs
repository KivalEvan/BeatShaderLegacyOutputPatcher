using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // The fallback contract is native-field provenance and compiled stage links.
    // No shader label, source hash, replacement program or property-count guess selects it.
    internal static class MonoToSpiNativeFieldsRule
    {
        private const string Spi = "STEREO_INSTANCING_ON", Marker = "ASSET_PIPELINE_COMPATIBILITY";
        internal sealed class Mapping
        {
            internal MonoNativeStereoField Bank;
            internal AssetTypeValueField Field;
            internal string Target;
            internal bool Matrix;
        }
        internal sealed class Stage
        {
            internal AssetTypeValueField Record;
            internal UnityProgram Envelope;
            internal bool Vertex, Shadow;
            internal int Program, Target;
            internal ProgramRetargetingPlan Plan;
            internal List<Mapping> Mappings;
            internal List<BufferScalarLocation> Eyes;
            internal StageConversionResult Converted;
            internal string Selector;
            internal MonoOriginalBufferBank[] OriginalBanks;
            internal FieldAnalysis FieldAnalysis;
            internal int? CaptureTextureRegister;
            internal bool RetainsMixedMaterialGroups;
        }
        internal sealed class FieldAnalysis
        {
            internal byte[] Vertex;
            internal IReadOnlyList<byte[]> Fragments;
            internal readonly List<UnobservableField> Fields = new List<UnobservableField>();
        }
        internal sealed class UnobservableField
        {
            internal string Buffer, Name;
            internal int Register, Offset, Bytes;
        }

        internal static ShaderRewrite Patch(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(tree, version, addTags, null, true);
        internal static ShaderRewrite PrepareIntrinsic(AssetTypeValueField tree, string version, bool addTags)
            => Prepare(tree, version, addTags, null, false);
        internal static ShaderRewrite PatchInUnadmittedGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
        {
            var original = tree.Clone();
            try { return Prepare(tree, version, addTags, context, false); }
            catch (UnsupportedShaderException ordinary)
            {
                Restore();
                try { return Prepare(tree, version, addTags, context, false, mixedMaterialGroups: true); }
                catch (UnsupportedShaderException mixed)
                {
                    Restore();
                    throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("MONO native fields", ordinary),
                        new ShaderRuleAttempt("MONO complete mixed Props", mixed));
                }
                catch { Restore(); throw; }
            }
            catch { Restore(); throw; }

            void Restore()
            {
                var restored = original.Clone();
                tree.Children = restored.Children; tree.Value = restored.Value;
            }
        }

        internal static ShaderRewrite PatchInUnadmittedOriginalBanksGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
            => PrepareHybridOriginalBanks(tree, version, addTags, context, false);

        internal static ShaderRewrite PatchInUnadmittedExtendedOriginalBanksGraph(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context)
            => PrepareHybridOriginalBanks(tree, version, addTags, context, true);

        private static ShaderRewrite PrepareHybridOriginalBanks(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context, bool extendedNativeFields)
        {
            var original = tree.Clone();
            try { return Prepare(tree, version, addTags, context, false, originalBanks: true,
                extendedNativeFields: extendedNativeFields, typedCameraPasses: true); }
            catch (UnsupportedShaderException)
            {
                var restored = original.Clone();
                tree.Children = restored.Children; tree.Value = restored.Value;
                return Prepare(tree, version, addTags, context, false, originalBanks: true, extendedNativeFields: extendedNativeFields);
            }
            catch
            {
                var restored = original.Clone();
                tree.Children = restored.Children; tree.Value = restored.Value;
                throw;
            }
        }

        private static ShaderRewrite Prepare(AssetTypeValueField tree, string version, bool addTags,
            Experimental.OriginalDependencies.OriginalRequiredShaderGraphCoordinator.Context context, bool standalone, bool originalBanks = false, bool extendedNativeFields = false, bool mixedMaterialGroups = false, bool typedCameraPasses = false)
        {
            var schema = ShaderSerializationSchema.Read(tree);
            Require(!schema.IsPlayer && (schema.EntrySize == 12 && schema.HasLocalKeywordArrays && schema.HasProceduralFlag
                || schema.EntrySize == 8 && !schema.HasLocalKeywordArrays),
                "Static native-field MONO requires a recognized global- or local-keyword Shader serialization schema");
            string keywordField = schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices";
            Require(!extendedNativeFields || version == "2019.3.15f1", "Extended original MONO banks require the exact 2019.3.15 source schema");
            ShaderInputValidation.ValidateKnownLayout(tree, version); LegacyUnlitRule.EntrySize(tree);
            var form = Field(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            Require(subs.Count == 1, "Static native-field MONO requires one original subshader");
            var passes = Items(subs[0], "m_Passes"); Require(passes.Count > 0 && passes.Count <= 4, "Unsupported static native-field pass count");
            var properties = ShaderMaterialProperties.Read(Items(Field(form, "m_PropInfo"), "m_Props"), version);
            string captureBinding = !originalBanks ? ReadInitialMonoCapture(tree, passes, properties, schema.EntrySize) : null;
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version); Require(!layout.IsMixed, "Static native-field MONO requires the complete original D3D11 backend");
            IEnumerable<AssetTypeValueField> LocalKeywords(AssetTypeValueField record)
                => schema.HasLocalKeywordArrays ? Items(record, "m_LocalKeywordIndices") : Enumerable.Empty<AssetTypeValueField>();
            var original = layout.TargetProgramViews; var envelopes = original.Select(UnityProgram.ParseView).ToArray();
            // A graph-owned native rewrite can retain a complete mixed Float32 group
            // without supplying its unexposed words. The single-pass camera path below
            // only retains otherwise unqualified scalar controls, never arbitrary groups.
            bool mixedGroups = mixedMaterialGroups && context != null && !originalBanks && passes.Where(pass => Number(pass, "m_Type") == 0)
                .SelectMany(pass => new[] { "progVertex", "progFragment" }.SelectMany(stage => layout.TargetRecords(pass, stage))
                    .SelectMany(record => Items(record, "m_ConstantBuffers").Select(group => new { Group = group, Pass = pass })))
                .Any(item => RequiresNativeMixedFloatGroupRetention(item.Group,
                    index => Text(Items(item.Pass, "m_NameIndices").Single(pair => Number(pair, "second") == index), "first"), properties));
            var covered = new HashSet<int>(); var reports = new List<StageConversionReport>(); var requirements = new List<ShaderRuntimeRequirement>();
            var output = new List<ReadOnlyMemory<byte>>(original);
            if (standalone) ShaderDependencyRequirements.RequireStandalone(tree, version);
            Require(!originalBanks || context != null && !standalone, "Whole original banks require an explicitly unadmitted graph context");
            context?.Validate(tree, version);
            for (int passIndex = 0; passIndex < passes.Count; passIndex++)
            {
                var pass = passes[passIndex];
                if (Number(pass, "m_Type") == 2)
                {
                    LegacyCapturePassProfile.RequireCapture(pass, schema.EntrySize);
                    string capture = Text(pass, "m_TextureName");
                    requirements.Add(new ShaderRuntimeRequirement(captureBinding != null ? "TypedMonoArrayCapture" : originalBanks ? "UnadmittedOriginalPairedCapture"
                            : capture.Length == 0 ? "PerObjectGrabPass" : "NamedGrabPass",
                        captureBinding ?? (originalBanks || capture.Length != 0 ? capture : "_GrabTexture"),
                        captureBinding != null
                            ? "UNFULFILLED exact full-view capture for each physical camera eye in array slices zero and one. Preserve the original unnamed per-object capture occurrence/order and every source sampler, XY coordinate, displacement, derivative and native value. Only added pixel resource dimensions and physical-eye array layers change. No capture producer, original pixels, native Material ownership or runtime admission is supplied."
                            : originalBanks
                            ? "UNFULFILLED original ordered capture side effect, prior pixels, viewport, eye association, resource lifetime and native delivery. Retain the complete original capture pass verbatim. The paired original MONO draws must retain their exact original captured resource views and samplers; this offline route supplies no replacement capture, scheduler, host framebuffer or runtime admission."
                            : "UNFULFILLED original ordered capture side effect, prior pixels, viewport, eye association, resource lifetime and native delivery. Retain the complete original capture pass verbatim. The converted continuation retains every original resource and sampler; this offline route supplies no replacement capture, scheduler, host framebuffer or runtime admission.", 0, passIndex,
                        nativeTexture: captureBinding == null ? null : new RuntimeNativeTexturePlan(captureBinding, 5,
                            "Exact full-view physical-eye slices with original dimensions, orientation, sampler state, ownership and draw lifetime; no packed viewport or resource default.")));
                    continue;
                }
                Require(Number(pass, "m_Type") == 0 && Number(pass, "m_ProgramMask") == 6 && Text(pass, "m_UseName") == ""
                    && Text(pass, "m_TextureName") == "" && !ShaderSerializationSchema.ProceduralInstancing(pass),
                    "Static native-field MONO excludes capture, UsePass and procedural stages");
                string[] modes = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(t => Text(t, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).Select(t => Text(t, "second").ToUpperInvariant()).ToArray();
                Require(modes.Length <= 1, "Ambiguous original static MONO pass role"); string mode = modes.SingleOrDefault() ?? "";
                bool shadow = mode == "SHADOWCASTER";
                // An unsupported non-camera pass must not replace independently proved
                // camera inputs with unserviceable whole-source banks.
                bool pairedOriginalBanks = originalBanks && !(typedCameraPasses && (mode == "" || mode == "FORWARDBASE"));
                Require(mode == "" || mode == "FORWARDBASE" || mode == "FORWARDADD" || shadow
                    || mode == "DEFERRED" && (pairedOriginalBanks || context == null && !originalBanks),
                    "Unqualified static MONO native-field pass role: " + mode);
                if (mode == "DEFERRED") requirements.Add(new ShaderRuntimeRequirement(pairedOriginalBanks ? "UnadmittedOriginalDeferredTargets" : "StaticMonoOriginalDeferredTargets", mode,
                    "UNFULFILLED exact original deferred target count, formats, encoding, blend/write/depth state, clear values, source eye/viewports and subsequent original lighting interpretation. Retain every original MRT output and calculation. "
                    + (pairedOriginalBanks ? "Complete original per-eye buffer words" : "Converted native fields")
                    + " do not supply a URP GBuffer mapping, renderer, target producer or runtime admission.", 0, passIndex));
                foreach (string stage in schema.EntrySize == 8 ? new[] { "progGeometry", "progHull", "progDomain" }
                    : new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                    Require(!layout.TargetRecords(pass, stage).Any(), "Static native-field MONO excludes " + stage);
                var names = new Dictionary<long, string>(); var entries = Items(pass, "m_NameIndices");
                foreach (var pair in entries)
                {
                    long index = Number(pair, "second"); string name = Text(pair, "first");
                    RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid static MONO name map");
                    names.Add(index, name);
                }
                Require(entries.Select(p => Text(p, "first")).SequenceEqual(names.Values.OrderBy(n => n, StringComparer.Ordinal)), "Noncanonical static MONO name-map order");
                string Name(long index) { RequireValid(names.TryGetValue(index, out var name), "Missing static MONO name index"); return name; }
                long Index(string name)
                {
                    foreach (var pair in names) if (pair.Value == name) return pair.Key;
                    long index = names.Keys.DefaultIfEmpty(-1).Max() + 1; RequireLimit(index <= ushort.MaxValue, "Static MONO name-map overflow");
                    names.Add(index, name); AppendPair(Array(Field(pass, "m_NameIndices")), name, (int)index); return index;
                }
                Require(!names.Values.Intersect(new[] { Spi, Marker, "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON",
                    "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" }).Any(), "Static native-field rule requires original MONO-only static selectors");
                // The layout above is D3D11-only. Reuse each stage table and the
                // complete set of fragment programs for all vertex field proofs.
                var vertexRecords = Items(Field(pass, "progVertex"), "m_SubPrograms");
                var pixelRecords = Items(Field(pass, "progFragment"), "m_SubPrograms");
                var fragmentLocalOnly = new HashSet<string>(StringComparer.Ordinal);
                bool projectLight = mode == "FORWARDBASE";
                foreach (var row in pixelRecords)
                {
                    foreach (var key in LocalKeywords(row)) fragmentLocalOnly.Add(Name(Number(key)));
                    if (!projectLight) continue;
                    foreach (var key in Items(row, keywordField))
                        if (Name(Number(key)) == "VERTEXLIGHT_ON") { projectLight = false; break; }
                }
                foreach (var row in vertexRecords)
                    foreach (var key in LocalKeywords(row)) fragmentLocalOnly.Remove(Name(Number(key)));
                Require(fragmentLocalOnly.Count == 0 || mode == "FORWARDBASE", "Fragment-only local selector projection requires an original ForwardBase role");
                byte[][] originalPixels = null;
                var stages = new List<Stage>(vertexRecords.Count + pixelRecords.Count);
                foreach (bool vertex in new[] { true, false }) foreach (var record in vertex ? vertexRecords : pixelRecords)
                {
                    int index = checked((int)Number(record, "m_BlobIndex")); RequireValid(index >= 0 && index < envelopes.Length, "Invalid static MONO program index"); covered.Add(index);
                    var envelope = envelopes[index];
                    Require((Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) || Number(record, "m_GpuProgramType") == (vertex ? 16 : 18)) && Number(record, "m_ShaderHardwareTier") >= 1
                        && Number(record, "m_ShaderHardwareTier") <= 3, "Unqualified static MONO model/tier");
                    // Older envelopes retain their single global selector array and wire representation.
                    Require(schema.HasLocalKeywordArrays || envelope.Version == 201708220,
                        "Static global-keyword MONO requires the supported 201708220 binding envelope");
                    RequireValid(schema.SupportsEnvelope(envelope.Version) && envelope.ProgramType == Number(record, "m_GpuProgramType")
                        && envelope.Keywords.SequenceEqual(Items(record, keywordField).Select(Number).Select(Name))
                        && envelope.LocalKeywords.SequenceEqual(LocalKeywords(record).Select(Number).Select(Name)), "Static MONO metadata/envelope selector mismatch");
                    RequirePreserved(envelope.Encode().AsSpan().SequenceEqual(original[index].Span) && UnityBindings.Rewrite(envelope, record, Name,
                        new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Original static MONO envelope or bindings do not round-trip");
                    var stage = new Stage { Record = record, Envelope = envelope, Vertex = vertex, Shadow = shadow, Program = index };
                    if (vertex && !shadow && !pairedOriginalBanks)
                        stage.FieldAnalysis = new FieldAnalysis { Vertex = envelope.Dxbc,
                            Fragments = originalPixels ??= pixelRecords.Select(peer =>
                            {
                                long peerIndex = Number(peer, "m_BlobIndex");
                                RequireValid(peerIndex >= 0 && peerIndex < envelopes.Length, "Invalid static MONO fragment program index");
                                return envelopes[peerIndex].Dxbc;
                            }).ToArray() };
                    if (mixedGroups) ValidateMixedGroupChannels(record, envelope, vertex);
                    stage.Plan = Plan(record, vertex, shadow, Name, properties, out stage.Mappings, out stage.Eyes, out stage.Target,
                        pairedOriginalBanks, extendedNativeFields, stage.FieldAnalysis, mixedGroups, allowDraw160: !schema.HasLocalKeywordArrays,
                        captureBinding: captureBinding, scalarCamera: context == null && !addTags && !vertex && passes.Count == 1
                            && (mode == "" || mode == "FORWARDBASE") ? stage : null);
                    if (captureBinding != null && !shadow)
                    {
                        var captures = Items(record, "m_TextureParams").Where(texture => Name(Number(texture, "m_NameIndex")) == captureBinding).ToArray();
                        Require(captures.Length <= 1 && (captures.Length == 0 || !vertex), "Typed MONO capture requires one direct pixel resource");
                        if (captures.Length != 0) stage.CaptureTextureRegister = (int)Number(captures[0], "m_Index");
                    }
                    if (pairedOriginalBanks && !shadow)
                    {
                        RequireLimit(stage.Plan.Buffers.All(b => b.Rows <= 2048), "Complete original two-eye buffer bank exceeds the D3D11 row limit");
                        var free = Enumerable.Range(0, 15).Where(slot => !stage.Plan.Buffers.Any(b => b.Register == slot)).ToArray();
                        Require(free.Length >= stage.Plan.Buffers.Count, "Insufficient fresh slots for complete original buffer banks");
                        stage.OriginalBanks = stage.Plan.Buffers.Select((b, i) => new MonoOriginalBufferBank(b.Register, free[i], b.Rows)).ToArray();
                    }
                    // Use the unique numeric keyword indices for matching. Preserve
                    // the authored keyword order and both independent stage features.
                    var global = Items(record, keywordField).Select(Number)
                        .Where(key => !vertex || !projectLight || Name(key) != "VERTEXLIGHT_ON");
                    var local = LocalKeywords(record).Select(Number).Where(key => !fragmentLocalOnly.Contains(Name(key)));
                    stage.Selector = (Number(record, "m_GpuProgramType") == (vertex ? 15 : 17) ? "SM4:" : "SM5:") + Number(record, "m_ShaderHardwareTier") + ":" + Number(record, "m_ShaderRequirements") + ":"
                        + string.Join(",", global.OrderBy(k => k)) + "|" + string.Join(",", local.OrderBy(k => k));
                    if (!shadow && vertex) Require(stage.Mappings.Any(m => m.Target == "unity_StereoMatrixVP"), "Viewer vertex lacks a qualified original native VP field");
                    stages.Add(stage);
                }
                var vertices = stages.Where(s => s.Vertex).ToArray(); var pixels = stages.Where(s => !s.Vertex).ToArray();
                if (!mixedGroups && pixels.Any(pixel => pixel.RetainsMixedMaterialGroups))
                    foreach (var stage in stages) ValidateMixedGroupChannels(stage.Record, stage.Envelope, stage.Vertex);
                var producers = new Dictionary<string, int>(vertices.Length, StringComparer.Ordinal);
                bool requireSingleProducer = pairedOriginalBanks && fragmentLocalOnly.Count != 0;
                foreach (var vertex in vertices)
                {
                    int flag = projectLight && vertex.Envelope.Keywords.Contains("VERTEXLIGHT_ON") ? 2 : 1;
                    producers.TryGetValue(vertex.Selector, out int existing);
                    // A projected fragment may have a baseline and a vertex-light
                    // producer. Never merge two producers for the same light state.
                    if (pairedOriginalBanks || fragmentLocalOnly.Count != 0)
                        Require(existing == 0 || !requireSingleProducer && (existing & flag) == 0,
                            "Ambiguous original static MONO vertex producer");
                    producers[vertex.Selector] = existing | flag;
                }
                var consumers = new Dictionary<string, List<Stage>>(producers.Count, StringComparer.Ordinal);
                var localVariants = !pairedOriginalBanks && fragmentLocalOnly.Count != 0
                    ? new HashSet<(string, string)>() : null;
                foreach (var pixel in pixels)
                {
                    Require(producers.ContainsKey(pixel.Selector), "Incomplete original static MONO selector graph");
                    if (!consumers.TryGetValue(pixel.Selector, out var peers)) consumers.Add(pixel.Selector, peers = new List<Stage>(1));
                    if (!pairedOriginalBanks)
                        Require(localVariants == null ? peers.Count == 0 :
                            localVariants.Add((pixel.Selector, string.Join(",", LocalKeywords(pixel.Record).Select(Number).OrderBy(k => k)))),
                            "Ambiguous original static MONO vertex/fragment link");
                    peers.Add(pixel);
                }
                Require(vertices.Length > 0 && pixels.Length > 0 && producers.Count == consumers.Count, "Incomplete original static MONO selector graph");
                foreach (var vertex in vertices)
                {
                    var matches = consumers[vertex.Selector];
                    foreach (var pixel in matches)
                    {
                        var proof = D3D11ProgramRetargeter.ValidateOriginalStaticLink(vertex.Envelope.Dxbc, vertex.Plan, pixel.Envelope.Dxbc, pixel.Plan);
                        RequireProgram(proof.RejectionKind, "Static MONO original source/link: " + string.Join("; ", proof.Diagnostics));
                    }
                }
                foreach (var stage in stages)
                {
                    if (pairedOriginalBanks && !shadow)
                    {
                        var qualification = D3D11MonoToSpiRetargeter.ConvertNativeFields(stage.Envelope.Dxbc, stage.Plan, stage.Mappings.Select(m => m.Bank), stage.Target, stage.Eyes);
                        RequireProgram(qualification.RejectionKind, "Original native-field semantic qualification: " + string.Join("; ", qualification.Diagnostics));
                    }
                    stage.Converted = shadow ? D3D11ProgramRetargeter.Convert(stage.Envelope.Dxbc, stage.Plan)
                        : pairedOriginalBanks ? D3D11MonoToSpiRetargeter.ConvertOriginalBanks(stage.Envelope.Dxbc, stage.Plan, stage.OriginalBanks)
                        : stage.CaptureTextureRegister.HasValue
                            ? D3D11MonoToSpiRetargeter.ConvertNativeCaptureFields(stage.Envelope.Dxbc, stage.Plan, stage.Mappings.Select(m => m.Bank), stage.Target, stage.Eyes, stage.CaptureTextureRegister.Value)
                            : D3D11MonoToSpiRetargeter.ConvertNativeFields(stage.Envelope.Dxbc, stage.Plan, stage.Mappings.Select(m => m.Bank), stage.Target, stage.Eyes);
                    RequireProgram(stage.Converted.RejectionKind, "Static MONO native-field DXBC: " + string.Join("; ", stage.Converted.Diagnostics));
                    if (shadow) RequirePreserved(stage.Converted.Program.SequenceEqual(stage.Envelope.Dxbc), "Original shadow arithmetic must remain byte-exact MONO");
                }
                byte[][] generatedPixels = null;
                foreach (var vertex in vertices.Where(vertex => vertex.FieldAnalysis != null))
                foreach (var field in vertex.FieldAnalysis.Fields)
                {
                    var proof = D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex.Converted.Program,
                        generatedPixels ??= pixels.Select(pixel => pixel.Converted.Program).ToArray(), field.Register, field.Offset, field.Bytes, out _);
                    RequireProgram(proof.RejectionKind, "Generated unobservable field: " + string.Join("; ", proof.Diagnostics));
                    requirements.Add(new ShaderRuntimeRequirement("StaticMonoUnobservableField", field.Buffer + "/" + field.Name,
                        "Complete original byte range " + field.Offset + "+" + field.Bytes + " at vertex cb" + field.Register
                        + " is retained. Closed original and generated VS/all stored PS dependency proofs establish no rasterizer system or consumed fragment output effect."
                        + " The field may be read; no value, provider, authored-property classification or native admission is supplied.", 0, passIndex));
                }
                if (!shadow) foreach (var vertex in vertices)
                {
                    foreach (var pixel in consumers[vertex.Selector])
                    {
                        var proof = D3D11MonoToSpiRetargeter.ValidateNativeFieldEyeLink(vertex.Converted.Program, pixel.Converted.Program);
                        RequireProgram(proof.RejectionKind, "Static MONO generated eye link: " + string.Join("; ", proof.Diagnostics));
                        if (pixel.CaptureTextureRegister.HasValue)
                        {
                            var capture = Items(pixel.Record, "m_TextureParams").Single(texture => Number(texture, "m_Index") == pixel.CaptureTextureRegister.Value);
                            var physicalEye = D3D11NativeCaptureArrayContract.Validate(vertex.Converted.Program, pixel.Converted.Program,
                                pixel.CaptureTextureRegister.Value, (int)Number(capture, "m_SamplerIndex"));
                            RequireProgram(physicalEye.RejectionKind, "Typed MONO capture physical eye: " + string.Join("; ", physicalEye.Diagnostics));
                        }
                    }
                }
                long spi = shadow ? -1 : Index(Spi), marker = Index(Marker);
                foreach (bool vertex in new[] { true, false })
                {
                    var array = Array(Field(Field(pass, vertex ? "progVertex" : "progFragment"), "m_SubPrograms")); var records = array.Children.ToList();
                    foreach (var stage in stages.Where(s => s.Vertex == vertex))
                    {
                        var record = stage.Record.Clone(); var envelope = stage.Envelope.Clone();
                        if (stage.CaptureTextureRegister.HasValue)
                        {
                            envelope.Bindings = UnityBindings.Rewrite(envelope, stage.Record, Name, new BufferBindingEdit[0], new HashSet<string> { captureBinding });
                            SetNumber(Field(Items(record, "m_TextureParams").Single(texture => Number(texture, "m_Index") == stage.CaptureTextureRegister.Value), "m_Dim"), 5);
                        }
                        if (shadow)
                        {
                            var edits = Items(record, "m_ConstantBuffers").Where(g => Name(Number(g, "m_NameIndex")).StartsWith("Unity", StringComparison.Ordinal))
                                .Select(g => new BufferBindingEdit { SourceName = Name(Number(g, "m_NameIndex")), TargetName = ShadowAlias(Name(Number(g, "m_NameIndex"))), TargetSize = (int)Number(g, "m_Size") }).ToArray();
                            envelope.Bindings = UnityBindings.Rewrite(envelope, stage.Record, Name, edits, new HashSet<string>());
                            foreach (var edit in edits)
                            {
                                var group = Items(record, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == edit.SourceName);
                                var binding = Items(record, "m_ConstantBufferBindings").Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex"));
                                long name = Index(edit.TargetName); SetNumber(Field(group, "m_NameIndex"), name); SetNumber(Field(binding, "m_NameIndex"), name);
                            }
                        }
                        else if (pairedOriginalBanks)
                        {
                            envelope.Bindings = AddOriginalBankBindings(envelope.Bindings, stage); AddOriginalBankMetadata(record, stage, Index);
                        }
                        else if (stage.Mappings.Count != 0)
                        {
                            envelope.Bindings = AddStereoBinding(envelope.Bindings, stage); AddStereoMetadata(record, stage, Index);
                        }
                        envelope.Dxbc = stage.Converted.Program; envelope.Keywords = envelope.Keywords.Concat(shadow ? new[] { Marker } : new[] { Spi, Marker }).ToArray();
                        AppendKeywords(record, keywordField, shadow ? new[] { marker } : new[] { spi, marker });
                        if (!shadow) SetNumber(Field(record, "m_ShaderRequirements"), Number(record, "m_ShaderRequirements") | 1L << 11 | (vertex ? 1L << 21 : 0) | (stage.CaptureTextureRegister.HasValue ? 1L << 10 : 0));
                        RequirePreserved(UnityBindings.Rewrite(envelope, record, Name, new BufferBindingEdit[0], new HashSet<string>()).SequenceEqual(envelope.Bindings), "Added static MONO envelope/metadata binding mismatch");
                        SetNumber(Field(record, "m_BlobIndex"), output.Count); output.Add(envelope.Encode()); records.Add(record);
                        stage.Converted.Report.AssociatePrograms(stage.Program, stage.Envelope.Dxbc, stage.Converted.Program);
                        reports.Add(stage.Converted.Report);
                    }
                    ReplaceArray(array, records);
                }
                ReplaceArray(Array(Field(pass, "m_NameIndices")), Items(pass, "m_NameIndices").OrderBy(p => Text(p, "first"), StringComparer.Ordinal).ToList());
                requirements.Add(new ShaderRuntimeRequirement("StaticMonoOriginalPassSelection", mode,
                    "UNFULFILLED original ordered pass/state/tag, property/default/attribute, selector/model/tier/requirement, dependency/fallback and draw scheduling. Preserve every original static selector and capability flag; qualify each consumed original stage link, projecting only VS-only ForwardBase VERTEXLIGHT_ON and independently qualified fragment-only local selector dimensions. Added viewer variants require SPI+compatibility; added ShadowCaster variants require compatibility with all viewer stereo keywords disabled and remain original MONO. No cross-product, shader substitution, instance expansion, pass scheduler, native association or runtime admission is supplied.", 0, passIndex));
                if (fragmentLocalOnly.Count != 0) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalFragmentLocalSelectors", string.Join(",", fragmentLocalOnly.OrderBy(k => k, StringComparer.Ordinal)),
                    "UNFULFILLED original fragment-only local feature production, material/native keyword state and stage selection. Preserve every original and appended local selector and all original programs; project only names absent from every original vertex program when matching each fragment to its original vertex producers. A separate vertex-only VERTEXLIGHT_ON toggle can select two distinct producers. Every original consumed stage link and appended generated eye link is independently validated; no cross-product, omitted variant or substituted producer is supplied.", 0, passIndex));
                foreach (var stage in stages) requirements.AddRange(BufferRequirements(stage, Name, properties, passIndex, pairedOriginalBanks, mixedGroups || stage.RetainsMixedMaterialGroups));
            }
            RequireValid(covered.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, original.Count)), "Unreferenced original static MONO program");
            RequireLimit(output.Count <= UnityProgramTable.MaximumOutputProgramCount, "Added static MONO programs exceed output limit");
            RequirePreserved(output.Take(original.Count).Select((p, i) => p.Span.SequenceEqual(original[i].Span)).All(v => v), "Original static MONO program prefix changed");
            if (context != null) requirements.Add(new ShaderRuntimeRequirement("UnadmittedOriginalShaderGraph", "OriginalExternalShaderRoots",
                "UNFULFILLED original native dependency owners/lifetimes, association, fallback selection and ordered pass execution. Offline exact subject/descendant join only; preserve all ordered/repeated/signed original PPtrs. No label map, host builtin substitution, native resolver or runtime admission is supplied."));
            if (addTags) AppendPair(Array(Field(Field(subs[0], "m_Tags"), "tags")), "RenderPipeline", "UniversalPipeline");
            layout.WriteViews(output);
            return new ShaderRewrite { OriginalProgramViews = original, OutputProgramViews = new ProgramEntries(output), Report = new ShaderConversionReport(Text(form, "m_Name"), original.Count, output.Count,
                new List<ConversionReport>().AsReadOnly(), reports.AsReadOnly(), new List<RuntimeBufferPlan>().AsReadOnly(), requirements.AsReadOnly(), monoToSpi: null) };
        }

        // Used only inside the complete original-bank rewrite. The caller retains every
        // source cohort and independently proves all selected original/generated links.
        internal static Stage PrepareNativeCohort(AssetTypeValueField record, UnityProgram envelope, bool vertex,
            Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, bool retainMixedMaterialGroups = false,
            string captureBinding = null, Func<string, bool> retainUserUniform = null, string blitSource = null, int captureSlot = -1,
            Dictionary<int, int> additionalColors = null)
        {
            Require(envelope.Version == 201806140 && Number(record, "m_ShaderHardwareTier") >= 1
                && Number(record, "m_ShaderHardwareTier") <= 3, "Typed native cohort envelope/model/tier differs from the native-field schema");
            var instance = blitSource != null && envelope.Keywords.Contains("INSTANCING_ON")
                ? OriginalInstanceSourceProfile.ReadCapturedMesh(record, vertex ? 1 : 0, name, properties, envelope.Dxbc)
                : null;
            OriginalProceduralParticleInstancingPlan particle = null;
            if (blitSource != null && vertex && envelope.Keywords.Contains("PROCEDURAL_INSTANCING_ON"))
            {
                var original = OriginalProceduralSourceProfile.ReadSpi(record, name, 1, false, properties, envelope.Dxbc);
                Require(original.Plan.BaseBuffer.HasValue, "Missing native particle base");
                try { particle = DxbcProceduralParticleProof.TransformPlan(envelope.Dxbc, original.Plan.BaseBuffer.Value); }
                catch (UnsupportedProgramException e) { throw new UnsupportedShaderException(e.Message); }
            }
            var stage = new Stage { Record = record, Envelope = envelope, Vertex = vertex,
                RetainsMixedMaterialGroups = retainMixedMaterialGroups
                    && Items(record, "m_ConstantBuffers").Any(group => RequiresNativeMixedFloatGroupRetention(group, name, properties)) };
            if (stage.RetainsMixedMaterialGroups) ValidateMixedGroupChannels(record, envelope, vertex);
            stage.Plan = Plan(record, vertex, false, name, properties, out stage.Mappings, out stage.Eyes, out stage.Target,
                false, false, mixedGroups: stage.RetainsMixedMaterialGroups, captureBinding: captureBinding,
                retainUserUniform: retainUserUniform, blitSource: blitSource, instance: instance, particle: particle,
                additionalColors: additionalColors);
            Require(!vertex || stage.Mappings.Any(mapping => mapping.Target == "unity_StereoMatrixVP"),
                "Typed native cohort vertex lacks an original native VP field");
            var banks = stage.Mappings.Select(mapping => mapping.Bank);
            if (instance != null || particle != null) Require(stage.Eyes.Count == 0, "Unexpected native eye in instance bank");
            stage.Converted = instance != null || particle != null
                ? D3D11MonoToSpiRetargeter.ConvertNativeMeshFields(envelope.Dxbc, stage.Plan, banks, stage.Target, false,
                    captureSlot < 0 ? (int?)null : captureSlot)
                : captureSlot < 0
                ? D3D11MonoToSpiRetargeter.ConvertNativeFields(envelope.Dxbc, stage.Plan, banks, stage.Target, stage.Eyes)
                : D3D11MonoToSpiRetargeter.ConvertNativeCaptureFields(envelope.Dxbc, stage.Plan, banks, stage.Target, stage.Eyes, captureSlot, additionalColors);
            RequireProgram(stage.Converted.RejectionKind, "Typed native cohort: " + string.Join("; ", stage.Converted.Diagnostics));
            return stage;
        }

        private static string ReadInitialMonoCapture(AssetTypeValueField tree, IList<AssetTypeValueField> passes,
            Dictionary<string, AssetTypeValueField> properties, int entrySize)
        {
            if (passes.Count < 2 || Number(passes[0], "m_Type") != 2 || Text(passes[0], "m_TextureName") != ""
                || passes.Skip(1).Any(pass => Number(pass, "m_Type") != 0)) return null;
            LegacyCapturePassProfile.RequireCapture(passes[0], entrySize);
            const string binding = "_GrabTexture";
            if (properties.ContainsKey(binding) || properties.ContainsKey(binding + "_TexelSize")
                || ShaderSerializationSchema.NonModifiableTextures(tree).Any(item => Text(item, "first") == binding)) return null;
            bool cameraConsumer = false;
            foreach (var pass in passes.Skip(1))
            {
                var names = new Dictionary<long, string>();
                foreach (var pair in Items(pass, "m_NameIndices"))
                {
                    long index = Number(pair, "second"); string name = Text(pair, "first");
                    RequireValid(index >= 0 && index <= ushort.MaxValue && !names.ContainsKey(index) && !names.ContainsValue(name), "Invalid static MONO name map");
                    names.Add(index, name);
                }
                string Name(AssetTypeValueField field)
                { RequireValid(names.TryGetValue(Number(field, "m_NameIndex"), out var name), "Missing static MONO name index"); return name; }
                bool camera = Items(Field(Field(pass, "m_State"), "m_Tags"), "tags")
                    .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                    .All(tag => Text(tag, "second").Equals("ForwardBase", StringComparison.OrdinalIgnoreCase));
                foreach (string stage in new[] { "progVertex", "progFragment" })
                foreach (var record in Items(Field(pass, stage), "m_SubPrograms"))
                {
                    Require(!Items(record, "m_ConstantBuffers").SelectMany(group => Items(group, "m_VectorParams").Concat(Items(group, "m_MatrixParams")))
                        .Any(field => Name(field) == binding + "_TexelSize"),
                        "Typed MONO capture requires a separate signed texel-size proof");
                    var textures = Items(record, "m_TextureParams").Where(texture => Name(texture) == binding).ToArray();
                    Require(textures.Length <= 1 && (textures.Length == 0 || stage == "progFragment" && Number(textures[0], "m_Dim") == 2
                        && Number(textures[0], "m_SamplerIndex") >= 0 && Number(textures[0], "m_SamplerIndex") < 16
                        && !ShaderSerializationSchema.MultisampledTexture(textures[0])),
                        "Typed MONO capture requires one original ordinary pixel Texture2D and sampler");
                    if (camera && stage == "progFragment")
                    {
                        Require(textures.Length == 1, "Each typed MONO camera cohort needs its exact capture consumer");
                        cameraConsumer = true;
                    }
                }
            }
            Require(cameraConsumer, "Typed MONO capture has no ordinary camera consumer");
            return binding;
        }

        internal static void AddNativeCohortMetadata(AssetTypeValueField record, UnityProgram envelope, Stage stage, Func<string, long> index)
        {
            if (stage.Mappings.Count == 0) return;
            envelope.Bindings = AddStereoBinding(envelope.Bindings, stage);
            AddStereoMetadata(record, stage, index);
        }

        internal static IEnumerable<ShaderRuntimeRequirement> NativeCohortRequirements(Stage stage, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, int pass)
            => BufferRequirements(stage, name, properties, pass, false, stage.RetainsMixedMaterialGroups);

        private static ProgramRetargetingPlan Plan(AssetTypeValueField record, bool vertex, bool shadow, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, out List<Mapping> mappings, out List<BufferScalarLocation> eyes, out int target, bool originalBanks, bool extendedNativeFields, FieldAnalysis fieldAnalysis = null, bool mixedGroups = false, bool allowDraw160 = false, string captureBinding = null, Stage scalarCamera = null, Func<string, bool> retainUserUniform = null,
            string blitSource = null, OriginalInstanceSourceProfile instance = null, OriginalProceduralParticleInstancingPlan particle = null,
            Dictionary<int, int> additionalColors = null)
        {
            mappings = new List<Mapping>(); eyes = new List<BufferScalarLocation>(); var buffers = new List<ConstantBufferSlot>();
            foreach (string field in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_UAVParams" })
                Require(Items(record, field).Count == (field == "m_BufferParams" && particle != null ? 1 : 0), "Unexpected loose/structured binding");
            var groups = Items(record, "m_ConstantBuffers"); var bindings = Items(record, "m_ConstantBufferBindings");
            RequireValid(groups.Count == bindings.Count && groups.Select(g => Number(g, "m_NameIndex")).Distinct().Count() == groups.Count
                && bindings.Select(b => Number(b, "m_NameIndex")).Distinct().Count() == groups.Count && bindings.Select(b => Number(b, "m_Index")).Distinct().Count() == groups.Count,
                "Invalid static MONO group/binding correspondence");
            foreach (var group in groups)
            {
                string semantic = name(Number(group, "m_NameIndex")); long size = Number(group, "m_Size");
                RequireValid(size > 0 && size % 16 == 0 && size <= 65536, "Invalid static MONO constant-buffer extent");
                bool mixed = mixedGroups && RequiresNativeMixedFloatGroupRetention(group, name, properties);
                int slot = checked((int)Number(bindings.Single(b => Number(b, "m_NameIndex") == Number(group, "m_NameIndex")), "m_Index"));
                RequireValid(slot >= 0 && slot < 15, "Invalid static MONO buffer slot");
                var arrayBinding = instance?.Arrays.SingleOrDefault(a => a.Register == slot);
                if (arrayBinding != null)
                {
                    Require(arrayBinding.Layout.ByteSize == size, "Instance buffer extent changed");
                    buffers.Add(new ConstantBufferSlot(slot, (int)size / 16, arrayBinding.Layout.ReadableMasks));
                    continue;
                }
                Require(ShaderSerializationSchema.ConstantBufferStructures(group).Count == 0, "Unqualified structured constant buffer");
                if (instance?.Plan.BaseBufferRegister == slot || particle?.BaseBufferRegister == slot)
                {
                    buffers.Add(new ConstantBufferSlot(slot, 1, new[] { 1 }));
                    continue;
                }
                var masks = new int[size / 16];
                foreach (bool matrix in new[] { false, true }) foreach (var field in Items(group, matrix ? "m_MatrixParams" : "m_VectorParams"))
                {
                    string fieldName = name(Number(field, "m_NameIndex")); int offset = checked((int)Number(field, "m_Index"));
                    int dimension = checked((int)Number(field, matrix ? "m_RowCount" : "m_Dim")), array = checked((int)Number(field, "m_ArraySize"));
                    bool cameraToWorld = blitSource != null && !shadow && semantic == "UnityPerCameraRare" && size == 352 &&
                        matrix && dimension == 4 && array == 0 && fieldName == "unity_CameraToWorld" && offset == 288;
                    bool native = cameraToWorld || NativeField(semantic, (int)size, fieldName, offset, dimension, array, matrix, allowDraw160)
                        || extendedNativeFields && ExtendedOriginalNativeField(semantic, (int)size, fieldName, offset, dimension, array, matrix);
                    bool raw = originalBanks && !matrix && (semantic == "$Globals" || semantic == "Props")
                        && !properties.ContainsKey(fieldName) && (Number(field, "m_Type") == 0 || Number(field, "m_Type") == 1);
                    bool material = (semantic == "$Globals" || semantic == "Props") && MaterialField(fieldName, dimension, array, matrix, properties);
                    bool namedGlobal = !originalBanks && !shadow && semantic == "$Globals" && !matrix
                        && Number(field, "m_Type") == 0 && dimension == 4 && array == 0
                        && fieldName.EndsWith("_ST", StringComparison.Ordinal)
                        && IsNamedGlobalTexture(record, fieldName.Substring(0, fieldName.Length - 3), name, properties, captureBinding);
                    bool gameValue = !originalBanks && !matrix && semantic == "$Globals" && !properties.ContainsKey(fieldName)
                        && NativeBindingRequirements.HasGameValue(fieldName);
                    bool userUniform = retainUserUniform != null && semantic == "$Globals" && !matrix && array == 0
                        && Number(field, "m_Type") == 0 && dimension >= 1 && dimension <= 4 && !properties.ContainsKey(fieldName)
                        && retainUserUniform(fieldName);
                    // Preserve the existing float4. A captured source has a verified
                    // provider in SceneColorPlan. Ordinary texture properties retain
                    // Unity's own companion, including a fullscreen source of type Any.
                    const string suffix = "_TexelSize";
                    if (blitSource != null && semantic == "$Globals" && !matrix && array == 0 && dimension == 4 &&
                        Number(field, "m_Type") == 0 && !properties.ContainsKey(fieldName) &&
                        fieldName.EndsWith(suffix, StringComparison.Ordinal))
                    {
                        var texture = fieldName.Substring(0, fieldName.Length - suffix.Length);
                        userUniform |= texture == captureBinding || properties.TryGetValue(texture, out var prop) &&
                            Number(prop, "m_Type") == 4 && (Number(Field(prop, "m_DefTexture"), "m_TexDim") == 2 ||
                                texture == blitSource && Number(Field(prop, "m_DefTexture"), "m_TexDim") == 1);
                    }
                    bool unobservable = false;
                    if (!native && !raw && !material && fieldAnalysis != null && !matrix && array == 0
                        && (Number(field, "m_Type") == 0 || Number(field, "m_Type") == 1))
                    {
                        RequireValid(offset >= 0 && offset % 4 == 0 && dimension >= 1 && dimension <= 4
                            && offset % 16 / 4 + dimension <= 4 && (long)offset + dimension * 4 <= size,
                            "Invalid unclassified static MONO field byte range");
                        var proof = D3D11ProgramRetargeter.ValidateUnobservableVertexField(fieldAnalysis.Vertex, fieldAnalysis.Fragments,
                            slot, offset, dimension * 4, out _);
                        if (proof.RejectionKind == ProgramRejectionKind.InvalidData || proof.RejectionKind == ProgramRejectionKind.ResourceLimit)
                            RequireProgram(proof.RejectionKind, "Original unclassified field: " + string.Join("; ", proof.Diagnostics));
                        unobservable = proof.Success;
                        if (unobservable) fieldAnalysis.Fields.Add(new UnobservableField { Buffer = semantic, Name = fieldName,
                            Register = slot, Offset = offset, Bytes = dimension * 4 });
                    }
                    if (gameValue && !unobservable) NativeBindingRequirements.GameValue(fieldName, dimension, (int)Number(field, "m_Type"), array);
                    if (!(native || raw || material || gameValue || userUniform || unobservable || mixed || namedGlobal))
                    {
                        // Keep native precedence and the original field address. The runtime still
                        // needs a complete group and proof of every stored Material owner.
                        Require(scalarCamera != null && semantic == "$Globals" && dimension == 1 && !properties.ContainsKey(fieldName)
                            && RequiresNativeMixedFloatGroupRetention(group, name, properties),
                            "Unqualified original static MONO field: " + semantic + "/" + fieldName);
                        scalarCamera.RetainsMixedMaterialGroups = true;
                    }
                    bool eye = fieldName == "unity_StereoEyeIndex" && semantic == "UnityPerFrame";
                    bool integerProperty = blitSource != null && material && dimension == 1 && !matrix &&
                        properties.TryGetValue(fieldName, out var propInfo) && (Number(propInfo, "m_Type") == 2 || Number(propInfo, "m_Type") == 3);
                    Require(raw || unobservable || Number(field, "m_Type") == (eye ? 1 : 0) || integerProperty && Number(field, "m_Type") == 1, "Unqualified static MONO field scalar type: " + fieldName);
                    RequireValid(offset >= 0 && offset % (matrix || array > 0 ? 16 : 4) == 0 && dimension >= 1 && dimension <= 4
                        && (matrix || offset % 16 / 4 + dimension <= 4) && array >= 0, "Invalid static MONO field alignment/dimension");
                    int count = Math.Max(1, array); int stride = matrix ? dimension * 16 : array > 0 ? 16 : dimension * 4;
                    RequireValid((long)offset + (long)(count - 1) * stride + (matrix ? dimension * 16 : dimension * 4) <= size, "Static MONO field leaves original buffer");
                    for (int element = 0; element < count; element++) for (int row = 0; row < (matrix ? dimension : 1); row++)
                    {
                        int at = offset + element * stride + row * 16; int mask = matrix ? 15 : ((1 << dimension) - 1) << (at % 16 / 4);
                        RequireValid((masks[at / 16] & mask) == 0, "Overlapping static MONO fields"); masks[at / 16] |= mask;
                    }
                    if (!shadow && eye) eyes.Add(new BufferScalarLocation(slot, offset / 16, 0));
                    string stereo = !shadow ? fieldName == "unity_MatrixVP" && semantic == "UnityPerFrame" ? "unity_StereoMatrixVP"
                        : fieldName == "unity_MatrixV" && semantic == "UnityPerFrame" ? "unity_StereoMatrixV"
                        : fieldName == "glstate_matrix_projection" && semantic == "UnityPerFrame" ? "unity_StereoMatrixP"
                        : fieldName == "unity_MatrixInvV" && semantic == "UnityPerFrame" ? "unity_StereoMatrixInvV"
                        : fieldName == "unity_CameraInvProjection" && semantic == "UnityPerCameraRare" ? "unity_StereoCameraInvProjection"
                        : fieldName == "_WorldSpaceCameraPos" && semantic == "UnityPerCamera" ? "unity_StereoWorldSpaceCameraPos" : null : null;
                    if (cameraToWorld)
                    {
                        Require(!mappings.Any(m => m.Bank.TargetRow == 24), "Overlapping inverse-view bindings");
                        mappings.Add(new Mapping { Bank = MonoNativeStereoField.CameraToWorld(slot, offset / 16),
                            Field = field, Matrix = true, Target = "unity_StereoMatrixInvV" });
                    }
                    if (stereo == "unity_StereoMatrixInvV")
                        Require(!mappings.Any(m => m.Bank.NegateForwardColumn), "Overlapping camera-to-world bindings");
                    // URP's UnityStereoViewBuffer stores the raw camera inverse projection
                    // at byte 896. The existing host-supplied camera bank uses byte 128.
                    if (stereo != null) mappings.Add(new Mapping { Bank = new MonoNativeStereoField(slot, offset / 16, matrix ? 4 : 1,
                        stereo == "unity_StereoMatrixVP" ? 32 : stereo == "unity_StereoMatrixV" ? 16
                            : stereo == "unity_StereoMatrixInvV" ? 24
                            : stereo == "unity_StereoCameraInvProjection" ? (blitSource != null ? 56 : 8)
                            : matrix ? 0 : 64), Field = field, Matrix = matrix, Target = stereo });
                }
                buffers.Add(new ConstantBufferSlot(slot, (int)size / 16, masks));
            }
            int targetSlot = Enumerable.Range(0, 15).FirstOrDefault(s => !buffers.Any(b => b.Register == s));
            Require(!buffers.Any(b => b.Register == targetSlot), "No free native stereo buffer slot"); target = targetSlot;
            var textures = new List<TextureSlot>(); var samplers = new HashSet<int>();
            foreach (var texture in Items(record, "m_TextureParams"))
            {
                string semantic = name(Number(texture, "m_NameIndex")); int dimension = (int)Number(texture, "m_Dim");
                bool material = properties.TryGetValue(semantic, out var property) && Number(property, "m_Type") == 4 &&
                    (Number(Field(property, "m_DefTexture"), "m_TexDim") == dimension || semantic == blitSource &&
                        dimension == 2 && Number(Field(property, "m_DefTexture"), "m_TexDim") == 1);
                // A captured fragment may sample the first reflection cube directly,
                // without a companion probe buffer. Keep its original cube and sampler.
                bool native = !shadow && !properties.ContainsKey(semantic)
                    && (dimension == 4 && (semantic == "unity_SpecCube0" || semantic == "unity_SpecCube1")
                        && (blitSource != null && captureBinding == blitSource && !vertex && semantic == "unity_SpecCube0" ||
                            groups.Any(group => name(Number(group, "m_NameIndex")) == "UnityReflectionProbes" && Number(group, "m_Size") == 128))
                        || dimension == 3 && semantic == "unity_ProbeVolumeSH"
                        && groups.Any(group => name(Number(group, "m_NameIndex")) == "UnityProbeVolume" && Number(group, "m_Size") == 112)
                        || OriginalScreenShadowTexture(semantic, dimension));
                bool gameTexture = !originalBanks && !shadow && !properties.ContainsKey(semantic)
                    && NativeBindingRequirements.Texture(semantic, dimension) != null;
                bool capture = !vertex && !shadow && !originalBanks && dimension == 2
                    && (captureBinding == semantic || additionalColors?.ContainsKey((int)Number(texture, "m_Index")) == true)
                    && !properties.ContainsKey(semantic) && Number(texture, "m_SamplerIndex") >= 0;
                bool namedGlobal = !originalBanks && !shadow && IsNamedGlobalTexture(record, semantic, name, properties, captureBinding);
                Require(material || native || gameTexture || capture || namedGlobal || originalBanks && !properties.ContainsKey(semantic) || shadow && semantic == "_DitherMaskLOD" && dimension == 3, "Unqualified original static MONO resource: " + semantic);
                Require(!ShaderSerializationSchema.MultisampledTexture(texture) && (dimension == 2 || dimension == 3 || dimension == 4 ||
                    blitSource != null && material && dimension == 5 && semantic != blitSource), "Unsupported static MONO texture dimension");
                int slot = (int)Number(texture, "m_Index"), sampler = (int)Number(texture, "m_SamplerIndex");
                RequireValid(slot >= 0 && slot < 128 && sampler >= -1 && sampler < 16, "Invalid static MONO resource/sampler slot");
                textures.Add(dimension == 5 ? TextureSlot.ForOriginalTexture2DArray(slot) :
                    new TextureSlot(slot, dimension == 2 ? 3 : dimension == 3 ? 5 : 6));
                if (sampler >= 0) samplers.Add(sampler);
            }
            var inlineSamplers = retainUserUniform == null || blitSource != null
                ? ReadInlineSamplerSlots(record, samplers, originalBanks)
                : ReadRetainedInlineSamplerSlots(record, samplers, originalBanks, retainTypedSampler: true);
            foreach (int slot in inlineSamplers) samplers.Add(slot);
            var channels = Field(record, "m_Channels");
            if (!vertex) Require(Number(channels, "m_SourceMap") == 0 && Items(channels, "m_Channels").Count == 0, "Static MONO fragment has mesh channels");
            else RequireValid(Items(channels, "m_Channels").Select(p => Number(p, "source")).Distinct().Count() == Items(channels, "m_Channels").Count
                && Items(channels, "m_Channels").Select(p => Number(p, "target")).Distinct().Count() == Items(channels, "m_Channels").Count
                && Items(channels, "m_Channels").All(p => Number(p, "source") >= 0 && Number(p, "source") <= 13 && Number(p, "target") >= 0 && Number(p, "target") <= 13
                    && (Number(channels, "m_SourceMap") & 1L << (int)Number(p, "source")) != 0),
                "Invalid original static MONO mesh channels");
            return new ProgramRetargetingPlan(vertex ? 1 : 0, buffers, textures, samplers, System.Array.Empty<BufferScalarLocation>(),
                null, System.Array.Empty<StereoRowMapping>(), false, false, null, System.Array.Empty<SignedScalarInputRange>(), null, instance?.Plan, particle);
        }

        private static bool RequiresNativeMixedFloatGroupRetention(AssetTypeValueField group, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties)
        {
            string semantic = name(Number(group, "m_NameIndex"));
            if (semantic != "Props" && semantic != "$Globals" || Items(group, "m_MatrixParams").Count != 0
                || Items(group, "m_StructParams").Count != 0) return false;
            var fields = Items(group, "m_VectorParams");
            if (fields.Count == 0 || fields.Any(field => Number(field, "m_Type") != 0 || Number(field, "m_ArraySize") != 0
                || Number(field, "m_Dim") < 1 || Number(field, "m_Dim") > 4
                || name(Number(field, "m_NameIndex")).StartsWith("unity_", StringComparison.Ordinal))) return false;
            bool Material(AssetTypeValueField field) => MaterialField(name(Number(field, "m_NameIndex")), (int)Number(field, "m_Dim"), 0, false, properties);
            // Recognized current inputs keep their existing typed input owner. Only an
            // otherwise unowned field requires the separate whole-group native route.
            bool Unowned(AssetTypeValueField field) => !Material(field)
                && !NativeField(semantic, checked((int)Number(group, "m_Size")), name(Number(field, "m_NameIndex")),
                    checked((int)Number(field, "m_Index")), checked((int)Number(field, "m_Dim")), 0, false, false);
            return fields.Any(Material) && fields.Any(Unowned);
        }

        private static void ValidateMixedGroupChannels(AssetTypeValueField record, UnityProgram envelope, bool vertex)
        {
            var channels = Field(record, "m_Channels"); var pairs = Items(channels, "m_Channels");
            var bindings = envelope.Bindings;
            RequireValid(bindings.Length >= 8 && BitConverter.ToInt32(bindings, 0) == Number(channels, "m_SourceMap")
                && BitConverter.ToInt32(bindings, 4) == pairs.Count && bindings.Length >= 8 + pairs.Count * 8,
                "Mixed native group channel envelope differs from its complete metadata");
            for (int index = 0; index < pairs.Count; index++)
                RequireValid(BitConverter.ToInt32(bindings, 8 + index * 8) == Number(pairs[index], "source")
                    && BitConverter.ToInt32(bindings, 12 + index * 8) == Number(pairs[index], "target"),
                    "Mixed native group channel pair differs from its source envelope");
            if (!vertex) return;
            var sections = DxbcFormat.ParseContainer(envelope.Dxbc);
            var input = sections.SingleOrDefault(section => section.Tag == "ISGN");
            Require(input != null, "Mixed native groups require a complete legacy vertex input signature");
            var signature = DxbcFormat.DecodeSignature(input.Data);
            Require(signature.Length == pairs.Count && signature.All(element => element.SystemValue == 0 && element.ComponentType == 3),
                "Mixed native groups require ordinary Float32 mesh inputs");
            long sourceMap = 0;
            foreach (var pair in pairs)
            {
                int source = (int)Number(pair, "source"), target = (int)Number(pair, "target");
                // Earlier envelopes use a different COLOR/NORMAL/TANGENT order.
                string semantic = source == 0 ? "POSITION" : source == 3 ? "COLOR"
                    : source == 1 && envelope.Version >= 201806140 ? "NORMAL"
                    : source == 2 && envelope.Version >= 201806140 ? "TANGENT"
                    : source >= 4 && source <= 11 ? "TEXCOORD" : null;
                int semanticIndex = source >= 4 ? source - 4 : 0;
                Require(semantic != null && target == (source >= 4 ? source + 1 : source)
                    && signature.Count(element => element.Name.Equals(semantic, StringComparison.OrdinalIgnoreCase) && element.SemanticIndex == semanticIndex) == 1,
                    "Mixed native group mesh channels disagree with their exact compiled semantics");
                sourceMap |= 1L << source;
            }
            Require(Number(channels, "m_SourceMap") == sourceMap, "Mixed native group source map contains an unproved channel");
        }

        private static int[] ReadInlineSamplerSlots(AssetTypeValueField record, ISet<int> textureSamplers, bool originalBanks)
            => ReadRetainedInlineSamplerSlots(record, textureSamplers, originalBanks, retainTypedSampler: false);

        private static int[] ReadRetainedInlineSamplerSlots(AssetTypeValueField record, ISet<int> textureSamplers,
            bool originalBanks, bool retainTypedSampler)
        {
            var slots = new HashSet<int>();
            foreach (var sampler in Items(record, "m_Samplers"))
            {
                long slot = Number(sampler, "bindPoint"), descriptor = Number(sampler, "sampler");
                RequireValid(slot >= 0 && slot < 16 && slots.Add((int)slot), "Invalid or duplicate static MONO inline sampler slot");
                // This route keeps native encoded state in the full original sampler record
                // and envelope. It does not interpret or publish a replacement sampler.
                const long retainedInlineDescriptor = 85;
                Require(descriptor == 1 || descriptor == 2 || retainTypedSampler && descriptor == retainedInlineDescriptor,
                    "Unsupported static MONO inline sampler descriptor");
                // Native state remains encoded in the round-tripped Unity binding and
                // unchanged record. A typed route cannot infer precedence over a texture sampler.
                Require(originalBanks || !textureSamplers.Contains((int)slot), "Static MONO inline sampler overlaps a texture-owned sampler slot");
            }
            return slots.OrderBy(slot => slot).ToArray();
        }

        private static bool MaterialField(string name, int dimension, int array, bool matrix, Dictionary<string, AssetTypeValueField> properties)
        {
            if (matrix) return name == "unity_WorldToLight" && dimension == 4 && array == 0 && !properties.ContainsKey(name);
            if (array != 0) return false;
            if (properties.TryGetValue(name, out var property)) return Number(property, "m_Type") == 0 && dimension >= 1 && dimension <= 4
                || Number(property, "m_Type") == 1 && dimension >= 1 && dimension <= 4 || (Number(property, "m_Type") == 2 || Number(property, "m_Type") == 3) && dimension == 1;
            return name.EndsWith("_ST", StringComparison.Ordinal) && dimension == 4 && properties.TryGetValue(name.Substring(0, name.Length - 3), out var texture) && Number(texture, "m_Type") == 4;
        }

        // An undeclared mod texture and its declared transform keep their original named
        // global semantics. This records an obligation, not a value or runtime owner.
        private static bool IsNamedGlobalTexture(AssetTypeValueField record, string texture, Func<long, string> name,
            Dictionary<string, AssetTypeValueField> properties, string captureBinding = null)
        {
            if (properties.ContainsKey(texture) || properties.ContainsKey(texture + "_ST") || texture == captureBinding
                || texture.StartsWith("unity_", StringComparison.Ordinal)
                || texture == "_GrabTexture" || StereoBlitResult.IsPlayerTexture(texture)) return false;
            var textures = Items(record, "m_TextureParams").Where(input => name(Number(input, "m_NameIndex")) == texture).ToArray();
            if (textures.Length != 1 || Number(textures[0], "m_Dim") != 2) return false;
            var fields = Items(record, "m_ConstantBuffers").Where(group => name(Number(group, "m_NameIndex")) == "$Globals")
                .SelectMany(group => Items(group, "m_VectorParams")).Where(field => name(Number(field, "m_NameIndex")) == texture + "_ST").ToArray();
            return fields.Length == 1 && Number(fields[0], "m_Type") == 0 && Number(fields[0], "m_Dim") == 4
                && Number(fields[0], "m_ArraySize") == 0;
        }

        private static bool NativeField(string group, int bytes, string name, int offset, int dimension, int array, bool matrix, bool allowDraw160)
        {
            // Keep the original engine fields in place. The report still requires
            // the source draw values and does not infer them from camera distance.
            if (!matrix && dimension == 4 && array == 0)
            {
                if (group == "$Globals" && (name == "unity_FogStart" || name == "unity_FogEnd")) return true;
                if (group == "UnityFog" && bytes == 32 && name == "unity_FogColor" && offset == 0) return true;
                if (group == "UnityPerFrame" && bytes == 368 && name == "glstate_lightmodel_ambient" && offset == 0) return true;
            }
            // This declared native light color stays in the original material group.
            // Plan checks its Float32 type, actual address, extent and executable reads;
            // the descriptor still requires its original producer and precedence.
            if (group == "$Globals" && name == "_LightColor0")
                return !matrix && dimension == 4 && array == 0;
            // Built-in lighting declares these vectors independently of their compiled
            // group extent/address. Preserve the actual typed source layout; recognition
            // establishes no current occlusion or shadow producer.
            if (group == "UnityLighting" && name == "unity_OcclusionMaskSelector"
                || group == "UnityShadows" && (name == "_LightShadowData" || name == "unity_ShadowFadeCenterAndType"))
                return !matrix && dimension == 4 && array == 0;
            if (group == "UnityPerDraw" && (bytes == 176 || allowDraw160 && bytes == 160) && array == 0)
                return matrix && dimension == 4 && (name == "unity_ObjectToWorld" && offset == 0 || name == "unity_WorldToObject" && offset == 64)
                    || !matrix && dimension == 4 && name == "unity_WorldTransformParams" && offset == 144;
            if (group == "UnityPerFrame" && bytes == 368 && array == 0)
                return matrix && dimension == 4 && (name == "unity_MatrixVP" && offset == 272 || name == "unity_MatrixV" && offset == 144 || name == "unity_MatrixInvV" && offset == 208 || name == "glstate_matrix_projection" && offset == 80)
                    || !matrix && dimension == 1 && name == "unity_StereoEyeIndex" && offset == 336;
            if (group == "UnityPerCameraRare" && bytes == 352 && array == 0)
                return matrix && dimension == 4 && name == "unity_CameraInvProjection" && offset == 160;
            if (group == "UnityPerCamera" && bytes == 144 && !matrix && array == 0)
                return name == "_WorldSpaceCameraPos" && offset == 64 && dimension == 3 || dimension == 4 && new Dictionary<string, int> {
                    { "_Time", 0 }, { "_SinTime", 16 }, { "_CosTime", 32 }, { "_ProjectionParams", 80 }, { "_ScreenParams", 96 }, { "_ZBufferParams", 112 }, { "unity_OrthoParams", 128 }
                }.TryGetValue(name, out int expected) && offset == expected;
            if (group == "UnityLighting" && bytes == 768 && !matrix && dimension == 4)
                return name == "unity_LightColor" && offset == 112 && array == 8 || array == 0 && new Dictionary<string, int> {
                    { "_WorldSpaceLightPos0", 0 }, { "unity_4LightPosX0", 48 }, { "unity_4LightPosY0", 64 }, { "unity_4LightPosZ0", 80 }, { "unity_4LightAtten0", 96 },
                    { "unity_SHAr", 624 }, { "unity_SHAg", 640 }, { "unity_SHAb", 656 }, { "unity_SHBr", 672 }, { "unity_SHBg", 688 }, { "unity_SHBb", 704 }, { "unity_SHC", 720 }
                }.TryGetValue(name, out int expected) && offset == expected;
            if (group == "UnityReflectionProbes" && bytes == 128 && !matrix && dimension == 4 && array == 0)
                return new Dictionary<string, int> {
                    { "unity_SpecCube0_BoxMax", 0 }, { "unity_SpecCube0_BoxMin", 16 }, { "unity_SpecCube0_ProbePosition", 32 }, { "unity_SpecCube0_HDR", 48 },
                    { "unity_SpecCube1_BoxMax", 64 }, { "unity_SpecCube1_BoxMin", 80 }, { "unity_SpecCube1_ProbePosition", 96 }, { "unity_SpecCube1_HDR", 112 }
                }.TryGetValue(name, out int expected) && offset == expected;
            if (group == "UnityProbeVolume" && bytes == 112 && array == 0)
                return matrix && dimension == 4 && name == "unity_ProbeVolumeWorldToObject" && offset == 16
                    || !matrix && name == "unity_ProbeVolumeParams" && offset == 0 && dimension == 4
                    || !matrix && dimension == 3 && (name == "unity_ProbeVolumeSizeInv" && offset == 80 || name == "unity_ProbeVolumeMin" && offset == 96);
            return group == "UnityShadows" && bytes == 416 && !matrix && dimension == 4 && array == 0 && name == "unity_LightShadowBias" && offset == 80;
        }

        private static bool OriginalScreenShadowTexture(string name, int dimension)
            => name == "_ShadowMapTexture" && dimension == 2;

        // Only the complete original-bank route consumes these exact original layouts.
        // Their native producers remain unfulfilled; no inverse, shadow or light value is derived.
        private static bool ExtendedOriginalNativeField(string group, int bytes, string name, int offset, int dimension, int array, bool matrix)
        {
            if (!matrix && dimension == 4 && array == 0)
            {
                if (group == "UnityLighting" && bytes == 768)
                    return name == "unity_OcclusionMaskSelector" && offset == 736
                        || name == "_LightPositionRange" && offset == 16 || name == "_LightProjectionParams" && offset == 32;
                if (group == "UnityShadows" && bytes == 416)
                    return name == "_LightShadowData" && offset == 384 || name == "unity_ShadowFadeCenterAndType" && offset == 400;
            }
            return matrix && dimension == 4 && (group == "UnityPerFrame" && bytes == 368 && name == "unity_MatrixInvV" && offset == 208 && array == 0
                || group == "UnityPerCameraRare" && bytes == 352 && name == "unity_CameraInvProjection" && offset == 160 && array == 0
                || group == "UnityShadows" && bytes == 416 && name == "unity_WorldToShadow" && offset == 128 && array == 4);
        }

        private static void AddStereoMetadata(AssetTypeValueField record, Stage stage, Func<string, long> index)
        {
            // An instance array carries per-object structures. Clone only a flat
            // buffer template for the per-camera bank.
            var group = Items(record, "m_ConstantBuffers").First(g => ShaderSerializationSchema.ConstantBufferStructures(g).Count == 0).Clone();
            SetNumber(Field(group, "m_NameIndex"), index("UnityStereoViewBuffer"));
            SetNumber(Field(group, "m_Size"), 1056);
            foreach (bool matrix in new[] { false, true })
            {
                var fields = stage.Mappings.Where(m => m.Matrix == matrix).Select(m => {
                    var field = m.Field.Clone(); SetNumber(Field(field, "m_NameIndex"), index(m.Target)); SetNumber(Field(field, "m_Index"), m.Bank.TargetRow * 16);
                    SetNumber(Field(field, "m_ArraySize"), 2); return field; }).ToList();
                ReplaceArray(Array(Field(group, matrix ? "m_MatrixParams" : "m_VectorParams")), fields);
            }
            var binding = Items(record, "m_ConstantBufferBindings")[0].Clone(); SetNumber(Field(binding, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(binding, "m_Index"), stage.Target);
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), Items(record, "m_ConstantBuffers").Concat(new[] { group }).ToList());
            ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), Items(record, "m_ConstantBufferBindings").Concat(new[] { binding }).ToList());
        }

        private static byte[] AddStereoBinding(byte[] original, Stage stage)
        {
            int cursor = 0; int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated static MONO binding"); int v = BitConverter.ToInt32(original, cursor); cursor += 4; return v; }
            void SkipName() { int n = Integer(); RequireValid(n >= 0 && n <= original.Length - cursor, "Invalid static MONO binding name"); cursor = (cursor + n + 3) & ~3; }
            Integer(); int channels = Integer(); cursor += channels * 8; int groupAt = cursor, groups = Integer();
            for (int i = 0; i < groups; i++)
            {
                SkipName(); Integer(); SkipFields();
                int structures = Integer();
                for (int s = 0; s < structures; s++)
                {
                    SkipName(); Integer(); Integer(); Integer(); SkipFields();
                }
            }
            void SkipFields()
            {
                int count = Integer();
                for (int f = 0; f < count; f++) { SkipName(); cursor += 24; }
            }
            int bindingAt = cursor, bindings = Integer();
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string value) { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(groups + 1); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1056); writer.Write(stage.Mappings.Count);
                foreach (var m in stage.Mappings) { Text(m.Target); foreach (int v in new[] { 0, m.Matrix ? 4 : 1, m.Matrix ? 4 : 3, m.Matrix ? 1 : 0, 2, m.Bank.TargetRow * 16 }) writer.Write(v); }
                writer.Write(0); writer.Write(bindings + 1); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4);
                Text("UnityStereoViewBuffer"); writer.Write(1); writer.Write(stage.Target); writer.Write(0); return stream.ToArray();
            }
        }

        private static void AppendKeywords(AssetTypeValueField record, string keywordField, long[] indices)
        {
            var array = Array(Field(record, keywordField)); Require(array.TemplateField.Children.Count == 2 && array.TemplateField.Children[1].Type == "UInt16", "Unsupported static MONO keyword schema");
            ReplaceArray(array, array.Children.Concat(indices.Select(i => new AssetTypeValueField { TemplateField = array.TemplateField.Children[1], Value = new AssetTypeValue((ushort)i), Children = new List<AssetTypeValueField>() })).ToList());
        }

        private static string ShadowAlias(string group) => "AssetPipelineStaticMonoOriginalShadow_" + group;

        private static string OriginalBankName(Stage stage, MonoOriginalBufferBank bank)
        {
            var binding = Items(stage.Record, "m_ConstantBufferBindings").Single(b => Number(b, "m_Index") == bank.SourceRegister);
            return "AssetPipelineOriginalPairedBuffer_" + bank.SourceRegister + "_" + bank.OriginalRows + "_" + Number(binding, "m_NameIndex");
        }

        private static void AddOriginalBankMetadata(AssetTypeValueField record, Stage stage, Func<string, long> index)
        {
            var groups = Items(record, "m_ConstantBuffers").ToList(); var bindings = Items(record, "m_ConstantBufferBindings").ToList();
            foreach (var bank in stage.OriginalBanks)
            {
                var source = bindings.Single(b => Number(b, "m_Index") == bank.SourceRegister);
                var group = groups.Single(g => Number(g, "m_NameIndex") == Number(source, "m_NameIndex")).Clone();
                var array = Array(Field(group, "m_VectorParams"));
                Require(array.TemplateField.Children.Count == 2, "Unsupported original-bank vector schema");
                var template = array.TemplateField.Children[1];
                Require(template.Children.Count == 5 && template.Children.All(c => c.Type == (c.Name == "m_Type" || c.Name == "m_Dim" ? "SInt8" : "int"))
                    && template.Children.Select(c => c.Name).OrderBy(n => n).SequenceEqual(new[] { "m_ArraySize", "m_Dim", "m_Index", "m_NameIndex", "m_Type" }),
                    "Unqualified original-bank raw-word schema: " + string.Join(",", template.Children.Select(c => c.Name + "=" + c.Type)));
                var words = new AssetTypeValueField { TemplateField = template, Children = template.Children.Select(c =>
                    new AssetTypeValueField { TemplateField = c, Value = c.Type == "SInt8" ? new AssetTypeValue((sbyte)0) : new AssetTypeValue(0), Children = new List<AssetTypeValueField>() }).ToList() };
                SetNumber(Field(words, "m_NameIndex"), index("RawWords")); SetNumber(Field(words, "m_Index"), 0);
                SetNumber(Field(words, "m_ArraySize"), 2 * bank.OriginalRows); SetNumber(Field(words, "m_Dim"), 4); SetNumber(Field(words, "m_Type"), 1);
                SetNumber(Field(group, "m_NameIndex"), index(OriginalBankName(stage, bank))); SetNumber(Field(group, "m_Size"), 32 * bank.OriginalRows);
                ReplaceArray(array, new List<AssetTypeValueField> { words }); ReplaceArray(Array(Field(group, "m_MatrixParams")), new List<AssetTypeValueField>());
                var target = source.Clone(); SetNumber(Field(target, "m_NameIndex"), Number(group, "m_NameIndex")); SetNumber(Field(target, "m_Index"), bank.TargetRegister);
                groups.Add(group); bindings.Add(target);
            }
            ReplaceArray(Array(Field(record, "m_ConstantBuffers")), groups); ReplaceArray(Array(Field(record, "m_ConstantBufferBindings")), bindings);
        }

        private static byte[] AddOriginalBankBindings(byte[] original, Stage stage)
        {
            int cursor = 0; int Integer() { RequireValid(cursor <= original.Length - 4, "Truncated original-bank binding"); int value = BitConverter.ToInt32(original, cursor); cursor += 4; return value; }
            void SkipName() { int count = Integer(); RequireValid(count >= 0 && count <= original.Length - cursor, "Invalid original-bank name"); cursor = (cursor + count + 3) & ~3; }
            Integer(); int channels = Integer(); cursor += channels * 8; int groupAt = cursor, groups = Integer();
            for (int i = 0; i < groups; i++) { SkipName(); Integer(); int fields = Integer(); for (int f = 0; f < fields; f++) { SkipName(); cursor += 24; } RequireValid(Integer() == 0, "Original-bank structures are unqualified"); }
            int bindingAt = cursor, bindings = Integer();
            using (var stream = new MemoryStream()) using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                void Text(string value) { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); while ((stream.Position & 3) != 0) writer.Write((byte)0); }
                writer.Write(original, 0, groupAt); writer.Write(groups + stage.OriginalBanks.Length); writer.Write(original, groupAt + 4, bindingAt - groupAt - 4);
                foreach (var bank in stage.OriginalBanks)
                {
                    Text(OriginalBankName(stage, bank)); writer.Write(32 * bank.OriginalRows); writer.Write(1); Text("RawWords");
                    foreach (int value in new[] { 1, 1, 4, 0, 2 * bank.OriginalRows, 0 }) writer.Write(value);
                    writer.Write(0);
                }
                writer.Write(bindings + stage.OriginalBanks.Length); writer.Write(original, bindingAt + 4, original.Length - bindingAt - 4);
                foreach (var bank in stage.OriginalBanks) { Text(OriginalBankName(stage, bank)); writer.Write(1); writer.Write(bank.TargetRegister); writer.Write(0); }
                return stream.ToArray();
            }
        }

        private static IEnumerable<ShaderRuntimeRequirement> BufferRequirements(Stage stage, Func<long, string> name, Dictionary<string, AssetTypeValueField> properties, int pass, bool originalBanks, bool mixedGroups = false)
        {
            foreach (var group in Items(stage.Record, "m_ConstantBuffers"))
            {
                string semantic = name(Number(group, "m_NameIndex")); var members = new List<RuntimeNativeBufferMember>();
                foreach (bool matrix in new[] { false, true }) foreach (var field in Items(group, matrix ? "m_MatrixParams" : "m_VectorParams"))
                {
                    string fieldName = name(Number(field, "m_NameIndex")); bool material = MaterialField(fieldName, (int)Number(field, matrix ? "m_RowCount" : "m_Dim"), (int)Number(field, "m_ArraySize"), matrix, properties) && !matrix;
                    int dimension = (int)Number(field, matrix ? "m_RowCount" : "m_Dim");
                    bool gameValue = !originalBanks && !material && !matrix && semantic == "$Globals" && NativeBindingRequirements.HasGameValue(fieldName)
                        && (stage.FieldAnalysis == null || !stage.FieldAnalysis.Fields.Any(value => value.Buffer == semantic && value.Name == fieldName));
                    string value = gameValue
                        ? NativeBindingRequirements.GameValue(fieldName, dimension, (int)Number(field, "m_Type"), (int)Number(field, "m_ArraySize"))
                        : "UNFULFILLED exact original native producer, precedence, full-group words and draw lifetime";
                    members.Add(new RuntimeNativeBufferMember(new RuntimeBufferParameter(fieldName, (int)Number(field, "m_Index"), dimension,
                        matrixRows: matrix ? dimension : 0, arrayCount: (int)Number(field, "m_ArraySize"), numericType: (UnityShaderNumericType)Number(field, "m_Type")), material, material ? null : value));
                    if (gameValue)
                        yield return new ShaderRuntimeRequirement("StaticMonoOriginalGameValue", fieldName,
                            "UNFULFILLED " + value + " Preserve this field's complete metadata/envelope association and original native precedence. No value, default, cross-version alias, camera/eye publication or runtime admission is supplied.", 0, pass,
                            nativeBuffer: new RuntimeNativeBufferPlan(semantic, (int)Number(group, "m_Size"), new[] { members.Last() }));
                    if (!originalBanks && !stage.Shadow && !matrix && semantic == "$Globals"
                        && fieldName.EndsWith("_ST", StringComparison.Ordinal)
                        && IsNamedGlobalTexture(stage.Record, fieldName.Substring(0, fieldName.Length - 3), name, properties))
                        yield return new ShaderRuntimeRequirement("StaticMonoNamedGlobalTextureTransform", fieldName,
                            "Retain the undeclared named Texture2D and Float32vec4 transform as current native globals, including native texture absence. Exact source/added programs, every stored Material's input absence, native owner/override precedence and submission lifetime require separate qualification. No texture pixels, transform defaults or resource provider are supplied.", 0, pass,
                            nativeBuffer: new RuntimeNativeBufferPlan(semantic, (int)Number(group, "m_Size"), new[] { members.Last() }),
                            nativeTexture: new RuntimeNativeTexturePlan(fieldName.Substring(0, fieldName.Length - 3), 2,
                                "Exact current named native global texture or native absence; never a ShaderLab default or another property's alias."));
                }
                if (mixedGroups && RequiresNativeMixedFloatGroupRetention(group, name, properties))
                    yield return new ShaderRuntimeRequirement("StaticMonoRetainedMixedProps", semantic,
                        "UNFULFILLED exact original mixed Material/unexposed Float32 group, including complete fields, padding, native precedence and draw lifetime. The typed camera rewrite preserves this entire source group. It requires separate exact-owner native mixed-group retention; ordinary associated-camera field delivery cannot supply the unexposed words. No value or default is read or supplied.", 0, pass);
                yield return new ShaderRuntimeRequirement("StaticMonoOriginalBuffer", stage.Shadow && semantic.StartsWith("Unity", StringComparison.Ordinal) ? ShadowAlias(semantic) : semantic,
                    "UNFULFILLED exact original complete buffer, including unread fields/lanes/padding and material/renderer/native precedence. Preserve source matrix/normal/tangent/light, time/pause/scale, projection/screen, material and sampling calculations. All retained native camera scalars require exact source-equivalent values for both eyes of the same draw; no defaults, reconstruction, replacement lighting, value producer or runtime admission is supplied. Shadow aliases require the original light/face/slice matrices and complete native shadow draw with every viewer stereo mode disabled.", 0, pass,
                    nativeBuffer: new RuntimeNativeBufferPlan(stage.Shadow && semantic.StartsWith("Unity", StringComparison.Ordinal) ? ShadowAlias(semantic) : semantic, (int)Number(group, "m_Size"), members.ToArray()));
            }
            if (!stage.Shadow && originalBanks) foreach (var bank in stage.OriginalBanks)
            {
                var binding = Items(stage.Record, "m_ConstantBufferBindings").Single(b => Number(b, "m_Index") == bank.SourceRegister);
                string source = name(Number(binding, "m_NameIndex")), target = OriginalBankName(stage, bank);
                yield return new ShaderRuntimeRequirement("UnadmittedOriginalPairedBuffer", target,
                    "UNFULFILLED exact source " + source + " slot " + bank.SourceRegister + " rows " + bank.OriginalRows + " copied bit-for-bit to fresh slot " + bank.TargetRegister
                    + ": complete original true left-draw words followed by complete original true right-draw words. Join the retained StaticMonoOriginalBuffer typed source descriptor; include every unread field, lane and padding byte, original native/material/renderer producer, precedence and draw lifetime. RawWords is Int32 storage only, with no numeric conversion. Generated rasterizer eye parity selects eye*OriginalRows+unchanged original row; source unity_StereoEyeIndex must be 0/1 for the corresponding original draw. Original camera/matrix/light/material/resource math is unchanged. Require original paired same-eye viewer draws, complete mesh/state/capabilities, every original projected stage link, OPTIONS3 and exact same paired original resources. No derived matrix, native value producer, default, runtime binding or runtime admission is supplied; this requirement must remain rejected.", 0, pass,
                    nativeBuffer: new RuntimeNativeBufferPlan(target, 32 * bank.OriginalRows, new[] { new RuntimeNativeBufferMember(
                        new RuntimeBufferParameter("RawWords", 0, 4, arrayCount: 2 * bank.OriginalRows, numericType: UnityShaderNumericType.Int32), false,
                        "UNFULFILLED exact raw complete original source-draw words; no numeric interpretation or synthesized values") }));
            }
            if (!stage.Shadow && !originalBanks) yield return new ShaderRuntimeRequirement("StaticMonoSameEyeNativeFields", "UnityStereoViewBuffer",
                "UNFULFILLED true paired-eye native matrix/camera delivery at the added source-free buffer slot. Original native VP272 maps to StereoVP[2]512; V144 to StereoV[2]256; projection80 to StereoP[2]0; inverseV208 to StereoInvV[2]384; cameraInverseProjection160 to StereoCameraInvProjection[2]128; camera.xyz64 to StereoCameraPos[2]1024. Matrices use64-byte eye stride and camera16-byte stride. Only mapped original operands change; every original buffer, resource and arithmetic operation remains. Source native eye reads map to generated rasterizer eye. Prove instance parity, same-eye field/varying/layer alignment and D3D11 OPTIONS3; no inverse/transpose/camera derivation, packed-screen reinterpretation, resource producer or runtime admission is supplied.", 0, pass);
            foreach (var texture in Items(stage.Record, "m_TextureParams"))
            {
                string semantic = name(Number(texture, "m_NameIndex"));
                if (stage.CaptureTextureRegister == Number(texture, "m_Index"))
                {
                    yield return new ShaderRuntimeRequirement("TypedMonoArrayCaptureResource", semantic,
                        "Added Texture2DArray samples retain every original XY coordinate and derivative. Supply the exact full-view resource for the linked physical eye; original samplers, native/material ownership and draw lifetime remain separate obligations.", 0, pass,
                        nativeTexture: new RuntimeNativeTexturePlan(semantic, 5, "Full-view physical-eye capture, never a packed Texture2D or resource default."));
                    continue;
                }
                var native = !originalBanks && !properties.ContainsKey(semantic)
                    ? OriginalScreenShadowTexture(semantic, (int)Number(texture, "m_Dim"))
                        ? new RuntimeNativeTexturePlan(semantic, 2,
                            "UNFULFILLED exact original screen-space shadow attenuation Texture2D, coordinate convention, source-eye association, contents, sampler and native lifetime. Preserve the original resource and sampling; no URP shadow texture, default attenuation or source-equivalent producer is inferred.")
                        : NativeBindingRequirements.Texture(semantic, (int)Number(texture, "m_Dim")) : null;
                yield return new ShaderRuntimeRequirement("StaticMonoOriginalResource", semantic,
                    "UNFULFILLED original resource/sampler contents, dimensions, encoding, extent, native/material ownership, overrides and lifetime. Sampling and original Texture2D/3D/Cube bindings remain unchanged; native dither resources require the original producer. No texture replacement, array reinterpretation or resource admission is supplied.", 0, pass, nativeTexture: native);
            }
            foreach (var sampler in Items(stage.Record, "m_Samplers")) yield return new ShaderRuntimeRequirement(originalBanks ? "UnadmittedOriginalPairedInlineSampler" : "StaticMonoOriginalInlineSampler", "s" + Number(sampler, "bindPoint"),
                "UNFULFILLED identical original " + (originalBanks ? "paired source-draw " : "native ") + "inline sampler state, descriptor " + Number(sampler, "sampler") + ", slot " + Number(sampler, "bindPoint") + ". Preserve exact original declaration, round-tripped envelope binding and encoded native record state, ownership and lifetime; no guessed filter/address state, replacement sampler or external producer is supplied.", 0, pass);
            if (originalBanks) foreach (var texture in Items(stage.Record, "m_TextureParams")) yield return new ShaderRuntimeRequirement("UnadmittedOriginalPairedResource", name(Number(texture, "m_NameIndex")),
                "UNFULFILLED the paired original source draws must use identical original SRV, sampler, dimension, extent, encoding and contents with exact native/material ownership, overrides and lifetime. Preserve all original declarations and sampling instructions. Reject different per-eye resources; no texture defaults, replacement, empty resource, eye producer, packed capture interpretation or runtime admission is supplied.", 0, pass);
        }
    }
}
