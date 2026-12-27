using System;
using ShaderConversion.Core;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Experimental.OriginalDependencies
{
    // One call owns source trees, occurrence topology, successful descendants and uncommitted payloads.
    internal sealed class OriginalRequiredShaderGraphCoordinator : IDisposable
    {
        private sealed class Member
        {
            internal OriginalConversionMemberRecord Record;
            internal OriginalUnityFsArchive.Member Input;
            internal PreparedSerializedFile File;
            internal string EvaluationHash;
        }
        private sealed class LoadedArchive
        {
            internal byte[] Bytes;
            internal string Hash;
            internal OriginalConversionArchiveReader Reader;
        }
        private sealed class Node
        {
            internal Member Member;
            internal PreparedSerializedFile.ObjectRow Object;
            internal AssetTypeValueField Tree;
            internal OriginalGraphShaderRecord Record;
            internal readonly List<OriginalGraphPointerOccurrence> Roots = new List<OriginalGraphPointerOccurrence>();
            internal CompletedRewrite Completed;
            internal byte[] Payload;
            internal OriginalUnadmittedExternalClosure ExternalClosure;
            internal (string, long) Key => (Member.Record.MemberId, Object.Id);
        }
        private sealed class CompletedRewrite
        {
            internal readonly ShaderConversionReport Report;
            internal readonly int OriginalProgramCount, OutputProgramCount;
            internal CompletedRewrite(ShaderRewrite rewrite)
            {
                Report = rewrite.Report;
                OriginalProgramCount = rewrite.OriginalPrograms.Count;
                OutputProgramCount = rewrite.OutputPrograms.Count;
                if (ConversionMeasurements.IsEnabled)
                {
                    ConversionMeasurements.Add("retention.graph.completed-rewrites");
                    ConversionMeasurements.Add("retention.graph.detached-original-program-reference-bytes", rewrite.OriginalPrograms.Sum(p => (long)p.Length));
                    ConversionMeasurements.Add("retention.graph.detached-output-program-reference-bytes", rewrite.OutputPrograms.Sum(p => (long)p.Length));
                    var distinct = new HashSet<byte[]>(rewrite.OriginalPrograms);
                    distinct.UnionWith(rewrite.OutputPrograms);
                    ConversionMeasurements.Add("retention.graph.detached-distinct-program-payload-bytes", distinct.Sum(p => (long)p.Length));
                }
            }
        }
        private sealed class Frame
        {
            internal Node Node;
            internal int Next;
            internal Frame(Node node) { Node = node; }
        }

        // Only the coordinator's currently prepared candidate can obtain a capability.
        // Descriptors and successful-looking caller reports are not accepted as inputs.
        internal sealed class Context
        {
            private readonly OriginalRequiredShaderGraphCoordinator scope;
            private readonly Node owner;
            private readonly AssetTypeValueField candidate;
            private readonly byte[] roots, parsedDependencies;
            internal OriginalUnadmittedExternalClosure Descriptor { get; }
            private Context(OriginalRequiredShaderGraphCoordinator scope, Node owner, AssetTypeValueField candidate)
            {
                this.scope = scope; this.owner = owner; this.candidate = candidate;
                roots = Field(owner.Tree, "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian);
                parsedDependencies = Field(Field(owner.Tree, "m_ParsedForm"), "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian);
                Descriptor = new OriginalUnadmittedExternalClosure {
                    MemberId = owner.Member.Record.MemberId, OwnerPathId = owner.Object.Id,
                    SourceUnityVersion = owner.Record.SourceUnityVersion, OriginalMemberSha256 = owner.Member.Record.SourceSha256,
                    EvaluationArchiveSha256 = owner.Member.EvaluationHash, EvaluationMemberName = owner.Member.Input.Name,
                    OwnerPayloadSha256 = owner.Record.OriginalPayloadSha256, Roots = owner.Roots.AsReadOnly() };
            }
            internal static Context ForCurrentOwner(OriginalRequiredShaderGraphCoordinator scope)
            {
                scope.Locate(scope.Stage, scope.Role, scope.MemberId, scope.MemberName, scope.OwnerPathId, "BindDependencyOwnerContext");
                var owner = scope.currentNode;
                RequireValid(owner != null && scope.currentCandidate != null && scope.required.Contains(owner.Key)
                    && owner.Roots.Count > 0, "No active dependency graph owner is being prepared");
                scope.RequireCompletedDescendants(owner);
                return new Context(scope, owner, scope.currentCandidate);
            }
            internal static Context ForCurrentIndependentOwner(OriginalRequiredShaderGraphCoordinator scope)
            {
                scope.Locate(scope.Stage, scope.Role, scope.MemberId, scope.MemberName, scope.OwnerPathId, "BindIndependentOwnerContext");
                var owner = scope.currentNode;
                RequireValid(owner != null && scope.currentCandidate != null && scope.required.Contains(owner.Key)
                    && owner.Roots.Count == 0, "No independent original graph owner is being prepared");
                scope.RequireIndependentDependencies(owner, scope.currentCandidate);
                return new Context(scope, owner, scope.currentCandidate);
            }
            internal bool AllowOriginalSpiLayerParityRepair => scope.options.AllowOriginalSpiLayerParityRepair;
            internal bool AllowOriginalSpiTwoElementArrayBoundsRepair => scope.options.AllowOriginalSpiTwoElementArrayBoundsRepair;
            internal bool IndependentOwner => owner.Roots.Count == 0;
            internal void Validate(AssetTypeValueField value, string version)
            {
                RequireValid(ReferenceEquals(value, candidate) && ReferenceEquals(scope.currentCandidate, candidate)
                    && ReferenceEquals(scope.currentNode, owner) && version == owner.Record.SourceUnityVersion,
                    "Unadmitted graph context does not identify this original candidate/source version");
                RequireValid(Field(value, "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian).SequenceEqual(roots),
                    "Unadmitted graph context root vector differs from the original ordered occurrences");
                RequireValid(Field(Field(value, "m_ParsedForm"), "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian).SequenceEqual(parsedDependencies),
                    "Unadmitted graph context parsed labels differ from the original ordered declarations");
                OriginalParsedShaderDependencies.Validate(value, version, owner.Roots, scope.options.PreserveUnresolvedParsedDependencies);
                if (IndependentOwner) scope.RequireIndependentDependencies(owner, value);
                scope.RequireCompletedDescendants(owner);
            }
        }

        private OriginalDependencyPackage package;
        private readonly OriginalDependencyConversionResult receipts;
        private readonly OriginalDependencyConversionOptions options;
        private readonly CancellationToken token;
        private readonly OriginalUnityFsArchive.PreparedInputs preparedInputs;
        private readonly List<Member> members = new List<Member>();
        private readonly Dictionary<OriginalArchiveRole, LoadedArchive> loadedArchives = new Dictionary<OriginalArchiveRole, LoadedArchive>();
        private readonly Dictionary<string, Member> memberById = new Dictionary<string, Member>(StringComparer.Ordinal);
        private readonly Dictionary<(string, long), Node> nodes = new Dictionary<(string, long), Node>();
        private readonly List<Node> shaderNodes = new List<Node>();
        private readonly HashSet<(string, long)> font;
        private readonly HashSet<(string, long)> required = new HashSet<(string, long)>();
        private readonly List<Node> order = new List<Node>();
        private readonly List<OriginalGraphRootOccurrence> roots = new List<OriginalGraphRootOccurrence>();
        private readonly List<OriginalGraphPointerOccurrence> pointers = new List<OriginalGraphPointerOccurrence>();
        private readonly List<OriginalGraphPointerOccurrence> selectedEdges = new List<OriginalGraphPointerOccurrence>();
        private readonly Dictionary<(string, int), OriginalExternalBindingRecord> bindings;
        private Node currentNode;
        private AssetTypeValueField currentCandidate;
        internal ShaderConversionLocation Location { get; private set; } = new ShaderConversionLocation("Preflight");
        internal string Stage => Location.Stage;
        internal string MemberId => Location.MemberId;
        internal string MemberName => Location.SerializedFile;
        internal OriginalArchiveRole? Role => Location.Archive == null ? (OriginalArchiveRole?)null
            : (OriginalArchiveRole)Enum.Parse(typeof(OriginalArchiveRole), Location.Archive);
        internal long? OwnerPathId => Location.ShaderPathId;
        private readonly List<ShaderRuleAttempt> attempts = new List<ShaderRuleAttempt>();
        internal IReadOnlyList<ShaderRuleAttempt> RuleAttempts => attempts.AsReadOnly();

        internal OriginalRequiredShaderGraphCoordinator(OriginalDependencyPackage package, OriginalDependencyConversionResult receipts,
            OriginalDependencyConversionOptions options, CancellationToken token)
            : this(package, receipts, options, token, null) { }

        internal OriginalRequiredShaderGraphCoordinator(OriginalDependencyPackage package, OriginalDependencyConversionResult receipts,
            OriginalDependencyConversionOptions options, CancellationToken token, OriginalUnityFsArchive.PreparedInputs preparedInputs)
        {
            this.package = package; this.receipts = receipts; this.options = options; this.token = token;
            this.preparedInputs = preparedInputs;
            font = new HashSet<(string, long)>(package.FontExcludedObjects.Select(f => (f.MemberId, f.PathId)));
            bindings = package.Externals.ToDictionary(e => (e.SourceMemberId, e.ExternalIndex));
        }

        internal void Convert()
        {
            using var measurement = ConversionMeasurements.BeginSpan("conversion.dependency-graph");

            using (ConversionMeasurements.BeginSpan("conversion.graph-source-load"))
            {
                Load(OriginalArchiveRole.SharedOriginal, package.SharedArchiveBytes);
                Load(OriginalArchiveRole.Consumer, package.ConsumerArchiveBytes);
            }
            Locate("Graph");
            using (ConversionMeasurements.BeginSpan("conversion.graph-traversal"))
            { ReadPointers(); ValidateCycles(); Select(); CheckReachability(); }
            Require(required.Count != 0, "The consumer has no required non-font Shader closure");
            // All source trees were preflighted before selection. Unselected owners no longer need an AST.
            foreach (var node in shaderNodes.Where(n => !required.Contains(n.Key))) node.Tree = null;
            Locate("ConvertSelected");
            foreach (var node in order)
            {
                using var parsing = DxbcParsingScope.Begin();
                using var nodeMeasurement = ConversionMeasurements.BeginSpan("conversion.selected-shader");
                token.ThrowIfCancellationRequested(); Locate(node.Member, node.Object.Id);
                currentNode = node; currentCandidate = node.Tree.Clone();
                ShaderRewrite rewrite;
                if (node.Roots.Count == 0)
                {
                    try
                    {
                        rewrite = Attempt("LegacyUnlitRule.Patch", () => LegacyUnlitRule.Patch(currentCandidate, node.Record.SourceUnityVersion, options.AddUrpTags));
                        if (rewrite.Report.VertexConversions.Count != 0 && rewrite.Report.StageConversions.Count == 0
                            && rewrite.Report.RuntimeRequirements.Count == 0 && rewrite.Report.RuntimeBufferPlans.Count == 0
                            && rewrite.Report.MonoToSpi == null)
                        {
                            // Prefer complete source/selector metadata for graph consumers.
                            // An unsupported typed route leaves the prepared narrow result intact.
                            var typedCandidate = node.Tree.Clone();
                            var narrowLocation = Location;
                            try
                            {
                                var typed = Attempt("StructuralShaderRule.Patch", () => StructuralShaderRule.Patch(typedCandidate, node.Record.SourceUnityVersion, options.AddUrpTags));
                                currentCandidate = typedCandidate; rewrite = typed;
                            }
                            catch (UnsupportedShaderException) { Location = narrowLocation; }
                        }
                    }
                    catch (UnsupportedShaderException)
                    {
                        currentCandidate = node.Tree.Clone();
                        var context = Context.ForCurrentIndependentOwner(this);
                        try { rewrite = Attempt("StructuralShaderRule.PatchInUnadmittedGraph", () => StructuralShaderRule.PatchInUnadmittedGraph(currentCandidate, node.Record.SourceUnityVersion, options.AddUrpTags, context)); }
                        catch (UnsupportedShaderException)
                        {
                            currentCandidate = node.Tree.Clone();
                            context = Context.ForCurrentIndependentOwner(this);
                            rewrite = PatchOriginalSource(node, out context);
                        }
                    }
                }
                else if (node.Roots.Any(p => p.FileId != 0))
                {
                    var context = Context.ForCurrentOwner(this);
                    try
                    {
                        rewrite = Attempt("MonoToSpiShaderRule.PatchInUnadmittedGraph", () => MonoToSpiShaderRule.PatchInUnadmittedGraph(currentCandidate, node.Record.SourceUnityVersion, options.AddUrpTags, context));
                    }
                    catch (UnsupportedShaderException)
                    {
                        // A rejected rule may have edited its candidate. Rebind the
                        // capability to a fresh original tree before trying SPS.
                        currentCandidate = node.Tree.Clone();
                        context = Context.ForCurrentOwner(this);
                        try { rewrite = Attempt("StructuralShaderRule.PatchInUnadmittedGraph", () => StructuralShaderRule.PatchInUnadmittedGraph(currentCandidate, node.Record.SourceUnityVersion, options.AddUrpTags, context)); }
                        catch (UnsupportedShaderException)
                        {
                            currentCandidate = node.Tree.Clone();
                            context = Context.ForCurrentOwner(this);
                            rewrite = PatchOriginalSource(node, out context);
                        }
                    }
                    node.ExternalClosure = context.Descriptor;
                }
                else
                {
                    string version = node.Record.SourceUnityVersion;
                    ShaderSerializationSchema.Read(currentCandidate);
                    OriginalParsedShaderDependencies.Validate(currentCandidate, version, node.Roots);
                    RequireCompletedDescendants(node);
                    var originalRoots = node.Roots.Select(p => new OriginalShaderDependencyReference(p.FileId, p.PathId)).ToArray();
                    var descriptor = new OriginalShaderDependencyClosure(node.Member.EvaluationHash, node.Member.Input.Name, version,
                        node.Object.Id, System.Array.AsReadOnly(originalRoots));
                    try
                    {
                        rewrite = Attempt("StructuralShaderRule.PatchInClosure", () => StructuralShaderRule.PatchInClosure(currentCandidate, version, options.AddUrpTags,
                            new OriginalShaderDependencyScope.Context(currentCandidate, descriptor)));
                    }
                    catch (UnsupportedShaderException)
                    {
                        currentCandidate = node.Tree.Clone();
                        var context = Context.ForCurrentOwner(this);
                        rewrite = PatchOriginalSource(node, out context);
                        node.ExternalClosure = context.Descriptor;
                    }
                }
                var declarations = Items(Field(node.Tree, "m_ParsedForm"), "m_Dependencies");
                if ((options.PreserveUnresolvedNamedFallbacks || options.UseStockUrpFallbackApproximations) && node.Roots.Count == 0
                    && Text(Field(node.Tree, "m_ParsedForm"), "m_FallbackName").Length != 0)
                {
                    var form = Field(node.Tree, "m_ParsedForm");
                    var name = Text(form, "m_FallbackName");
                    var approximation = options.UseStockUrpFallbackApproximations ? StockUrpNamedFallbackApproximation.Select(name) : null;
                    var requirement = new ShaderRuntimeRequirement(approximation == null ? "UnadmittedOriginalNamedFallback" : "UnadmittedStockUrpNamedFallback", name,
                        approximation == null
                            ? "UNFULFILLED original named fallback selection and any inherited shadow/depth pass behavior. Every selected stored program converted, but the named fallback has no supplied executable source or object roots. Preserve the literal name and warning flag; False is not inferred to mean Off. No replacement, native resolver or runtime admission is supplied."
                            : "UNFULFILLED native linkage and execution of the explicitly selected URP 17.3 stock fallback approximation. Load the separate approximation pack and establish its actual Shader object association before fallback selection or inherited pass scheduling. Original main programs, properties, fallback literal and warning flag remain unchanged. Replacement appearance may differ; original source is not recovered and runtime admission remains blocked.")
                        { OriginalNamedFallback = new OriginalNamedFallbackData(name, Field(form, "m_DisableNoSubshadersMessage").AsBool, node.Record.OriginalPayloadSha256, approximation) };
                    var report = rewrite.Report;
                    rewrite.Report = new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                        report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans,
                        report.RuntimeRequirements.Concat(new[] { requirement }).ToList().AsReadOnly(), report.MonoToSpi, report.StructuralStageOccurrences);
                }
                if (declarations.Count != 0)
                {
                    var contract = new OriginalParsedShaderDependencies(node.Member.EvaluationHash, node.Member.Input.Name,
                        node.Record.SourceUnityVersion, node.Object.Id, node.Record.OriginalPayloadSha256,
                        System.Array.AsReadOnly(node.Roots.Select(p => new OriginalParsedShaderDependencyRoot(p.FileId, p.PathId, p.TargetMemberId,
                            Target(p).Record.OriginalPayloadSha256, OriginalDependencyPackageBuilder.Hash(Target(p).Payload))).ToArray()),
                        System.Array.AsReadOnly(declarations.Select(p => new OriginalParsedShaderDependency(Text(p, "from"), Text(p, "to"))).ToArray()));
                    var report = rewrite.Report;
                    var requirements = report.RuntimeRequirements.Concat(new[] { new ShaderRuntimeRequirement("UnadmittedOriginalParsedShaderDependencies", "OriginalParsedDependencyLabels",
                        "UNFULFILLED original parsed-dependency label association, native ownership, selection and execution. The independently qualified original ordered PPtrs and opaque ordered labels are retained without pairing them. No Shader-name lookup, host replacement, native dependency service or runtime admission is supplied.") { ParsedDependencies = contract } }).ToList().AsReadOnly();
                    rewrite.Report = new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                        report.VertexConversions, report.StageConversions, report.RuntimeBufferPlans, requirements, report.MonoToSpi, report.StructuralStageOccurrences);
                }
                VerifyRewrite(node, currentCandidate, rewrite);
                rewrite.Report.SerializedFile = node.Member.Input.Name; rewrite.Report.ShaderPathId = node.Object.Id;
                node.Payload = currentCandidate.WriteToByteArray(node.Member.File.BigEndian);
                node.Completed = new CompletedRewrite(rewrite); rewrite = null;
                currentNode = null; currentCandidate = null;
                // Descendant capabilities retain the verified payload/report, never the completed source AST.
                node.Tree = null;
            }
        }

        private void RequireIndependentDependencies(Node owner, AssetTypeValueField candidate)
        {
            var form = Field(candidate, "m_ParsedForm");
            bool hasFallback = Text(form, "m_FallbackName").Length != 0;
            bool hasDeclarations = Items(form, "m_Dependencies").Count != 0;
            if (Items(candidate, "m_Dependencies").Count != 0
                || hasFallback && !(options.PreserveUnresolvedNamedFallbacks || options.UseStockUrpFallbackApproximations)
                || hasDeclarations && !options.PreserveUnresolvedParsedDependencies)
            {
                ShaderDependencyRequirements.RequireStandalone(candidate, owner.Record.SourceUnityVersion);
                return;
            }
            OriginalParsedShaderDependencies.Validate(candidate, owner.Record.SourceUnityVersion, owner.Roots,
                options.PreserveUnresolvedParsedDependencies);
            var originalForm = Field(owner.Tree, "m_ParsedForm");
            RequireValid(Text(form, "m_FallbackName") == Text(originalForm, "m_FallbackName")
                && Field(form, "m_DisableNoSubshadersMessage").AsBool == Field(originalForm, "m_DisableNoSubshadersMessage").AsBool
                && Field(form, "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian)
                    .SequenceEqual(Field(originalForm, "m_Dependencies").WriteToByteArray(owner.Member.File.BigEndian)),
                "Unresolved dependency declarations differ from the original owner");
        }

        private ShaderRewrite PatchOriginalSource(Node node, out Context context)
        {
            try { return PatchOriginalSourceCore(node, out context); }
            catch (UnsupportedShaderException original)
            {
                if (!OriginalMultiviewSourceRule.IsCandidate(node.Tree, node.Record.SourceUnityVersion)) throw;
                currentCandidate = node.Tree.Clone();
                context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                try { return Attempt("OriginalMultiviewSourceRule.Patch", OriginalMultiviewSourceRule.Patch, node, context); }
                catch (UnsupportedShaderException multiview)
                { throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("existing original source routes", original),
                    new ShaderRuleAttempt("authenticated builtin multiview", multiview)); }
            }
        }

        private ShaderRewrite PatchOriginalSourceCore(Node node, out Context context)
        {
            Locate(Stage, Role, MemberId, MemberName, OwnerPathId, "SelectOriginalSourceRoute");
            context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
            if (Unity2021OriginalPipelineSourceRule.IsCandidate(currentCandidate, node.Record.SourceUnityVersion))
                return Attempt("Unity2021OriginalPipelineSourceRule.Patch", Unity2021OriginalPipelineSourceRule.Patch, node, context);
            if (ShaderSerializationSchema.Read(currentCandidate).IsPlayer)
                return Attempt("Unity2021OriginalSourceRule.Patch", Unity2021OriginalSourceRule.Patch, node, context);
            if (OriginalSpiPipelineSourceRule.IsCandidate(currentCandidate, node.Record.SourceUnityVersion))
            {
                try { return options.AllowTessellationPointTopologyApproximation
                    ? Attempt("OriginalSpiPipelineSourceRule.PatchWithPointTopologyApproximation", OriginalSpiPipelineSourceRule.PatchWithPointTopologyApproximation, node, context)
                    : Attempt("OriginalSpiPipelineSourceRule.Patch", OriginalSpiPipelineSourceRule.Patch, node, context); }
                catch (UnsupportedShaderException originalError)
                {
                    currentCandidate = node.Tree.Clone();
                    context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                    try { return Attempt("OriginalSpiPipelineSourceRule.PatchPairedStaticGeometry", OriginalSpiPipelineSourceRule.PatchPairedStaticGeometry, node, context); }
                    catch (UnsupportedShaderException pairedError)
                    { throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("original SPI pipeline", originalError),
                        new ShaderRuleAttempt("paired static geometry source", pairedError)); }
                }
            }
            if (Items(Field(currentCandidate, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                .Any(p => LegacyUnlitRule.HasProceduralInstancingVariant(p)))
                return Attempt("OriginalProceduralSourceRule.Patch", OriginalProceduralSourceRule.Patch, node, context);
            if (Items(Field(currentCandidate, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                .Any(p => Items(Field(p, "progHull"), "m_SubPrograms").Any(r => Number(r, "m_GpuProgramType") == 21) || Items(Field(p, "progDomain"), "m_SubPrograms").Any(r => Number(r, "m_GpuProgramType") == 22)))
                return Attempt("OriginalTessellationSourceRule.Patch", OriginalTessellationSourceRule.Patch, node, context);
            try { return Attempt("OriginalSpsSourceRule.Patch", OriginalSpsSourceRule.Patch, node, context); }
            catch (UnsupportedShaderException)
            {
                // Rebind the capability after a rejected candidate. Existing successful source routes stay unchanged.
                currentCandidate = node.Tree.Clone();
                context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                try { return Attempt("OriginalSpsSourceRule.PatchWithOriginalViewport", OriginalSpsSourceRule.PatchWithOriginalViewport, node, context); }
                catch (UnsupportedShaderException) { }
                currentCandidate = node.Tree.Clone();
                context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                if (OriginalSpiSourceRule.HasStoredSpi(currentCandidate, node.Record.SourceUnityVersion))
                {
                    try { return Attempt("OriginalSpiSourceRule.Patch", OriginalSpiSourceRule.Patch, node, context); }
                    catch (UnsupportedShaderException spiError)
                    {
                        currentCandidate = node.Tree.Clone();
                        context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                        try { return Attempt("OriginalMonoInstanceBanksRule.PatchStaticStereoSource", OriginalMonoInstanceBanksRule.PatchStaticStereoSource, node, context); }
                        catch (UnsupportedShaderException staticError)
                        {
                            currentCandidate = node.Tree.Clone();
                            context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                            try { return Attempt("OriginalMonoInstanceBanksRule.PatchMixedSource", OriginalMonoInstanceBanksRule.PatchMixedSource, node, context); }
                            catch (UnsupportedShaderException mixedError)
                            { throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("stored SPI source", spiError),
                                new ShaderRuleAttempt("paired static stereo source", staticError), new ShaderRuleAttempt("mixed original MONO/SPI source", mixedError)); }
                        }
                    }
                }
                if (Items(Field(currentCandidate, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                    .Any(p => Field(p, "m_HasInstancingVariant").AsBool))
                {
                    try { return Attempt("OriginalInstanceSourceRule.Patch", OriginalInstanceSourceRule.Patch, node, context); }
                    catch (UnsupportedShaderException)
                    {
                        currentCandidate = node.Tree.Clone();
                        context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                        try { return Attempt("OriginalMonoInstanceBanksRule.PatchTypedNativeCohorts", OriginalMonoInstanceBanksRule.PatchTypedNativeCohorts, node, context); }
                        catch (UnsupportedShaderException)
                        {
                            currentCandidate = node.Tree.Clone();
                            context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                        }
                        try { return Attempt("OriginalMonoInstanceBankRule.Patch", OriginalMonoInstanceBankRule.Patch, node, context); }
                        catch (UnsupportedShaderException)
                        {
                            currentCandidate = node.Tree.Clone();
                            context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                            try { return Attempt("OriginalMonoInstanceBanksRule.Patch", OriginalMonoInstanceBanksRule.Patch, node, context); }
                            catch (UnsupportedShaderException bankError)
                            {
                                currentCandidate = node.Tree.Clone();
                                context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                                try { return Attempt("OriginalMonoInstanceBanksRule.PatchMultipassSource", OriginalMonoInstanceBanksRule.PatchMultipassSource, node, context); }
                                catch (UnsupportedShaderException multipassError)
                                {
                                    currentCandidate = node.Tree.Clone();
                                    context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                                    try { return Attempt("OriginalMonoInstanceBanksRule.PatchSignatureOnlySource", OriginalMonoInstanceBanksRule.PatchSignatureOnlySource, node, context); }
                                    catch (UnsupportedShaderException signatureError)
                                    { throw new UnsupportedShaderException(bankError.Message + "; original multipass MONO banks: " + multipassError.Message + "; signature-only MONO banks: " + signatureError.Message); }
                                }
                            }
                        }
                    }
                }
                // Consumed draw-generated VertexID needs a separate exact original native draw contract.
                try { return Attempt("OriginalSpsSourceRule.PatchWithOriginalVertexId", OriginalSpsSourceRule.PatchWithOriginalVertexId, node, context); }
                catch (UnsupportedShaderException) when (node.Record.SourceUnityVersion == "2018.1.6f1"
                    && Items(Field(node.Tree, "m_ParsedForm"), "m_SubShaders").SelectMany(s => Items(s, "m_Passes"))
                        .Any(p => new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain" }
                            .All(stage => Items(Field(p, stage), "m_SubPrograms").Count == 0) && Number(p, "m_Type") == 0))
                {
                    currentCandidate = node.Tree.Clone();
                    context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                    return Attempt("OriginalSpsSourceRule.PatchStoredConstantZero", OriginalSpsSourceRule.PatchStoredConstantZero, node, context);
                }
                catch (UnsupportedShaderException sourceError)
                {
                    string previousRejection = sourceError.Message;
                    if (node.Record.SourceUnityVersion == "2019.3.15f1")
                    {
                        // Preserve successful source routes; qualify complete MONO banks only after their rejection.
                        currentCandidate = node.Tree.Clone();
                        context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                        try { return Attempt("MonoToSpiNativeFieldsRule.PatchInUnadmittedExtendedOriginalBanksGraph", MonoToSpiNativeFieldsRule.PatchInUnadmittedExtendedOriginalBanksGraph, node, context); }
                        catch (UnsupportedShaderException monoError)
                        { previousRejection += "; complete original MONO banks: " + monoError.Message; }
                    }
                    currentCandidate = node.Tree.Clone();
                    context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                    try { return Attempt("OriginalMonoInstanceBanksRule.PatchTypedNativeCohorts", OriginalMonoInstanceBanksRule.PatchTypedNativeCohorts, node, context); }
                    catch (UnsupportedShaderException)
                    {
                        currentCandidate = node.Tree.Clone();
                        context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                    }
                    try { return Attempt("OriginalMonoInstanceBanksRule.PatchFlatSource", OriginalMonoInstanceBanksRule.PatchFlatSource, node, context); }
                    catch (UnsupportedShaderException flatError)
                    {
                        currentCandidate = node.Tree.Clone();
                        context = node.Roots.Count == 0 ? Context.ForCurrentIndependentOwner(this) : Context.ForCurrentOwner(this);
                        try { return Attempt("OriginalMonoInstanceBanksRule.PatchMultipassSource", OriginalMonoInstanceBanksRule.PatchMultipassSource, node, context); }
                        catch (UnsupportedShaderException multipassError)
                        { throw new UnsupportedShaderException(previousRejection + "; original flat MONO banks: " + flatError.Message + "; original multipass MONO banks: " + multipassError.Message); }
                    }
                }
            }
        }

        private void Load(OriginalArchiveRole role, byte[] archive)
        {
            Locate("Preflight", role, route: "ReadArchive");
            string evaluationHash = null;
            var read = preparedInputs == null
                ? new OriginalConversionArchiveReader(archive, options.MaximumExpandedBytes, options.MaximumMembers, token)
                : OriginalConversionArchiveReader.FromPreparedInput(preparedInputs, role, archive,
                    options.MaximumExpandedBytes, options.MaximumMembers, token, out evaluationHash);
            if (preparedInputs == null) evaluationHash = OriginalDependencyPackageBuilder.Hash(archive);
            loadedArchives.Add(role, new LoadedArchive { Bytes = archive, Hash = evaluationHash, Reader = read });
            foreach (var input in read.Members.Where(m => (m.Flags & 4) != 0))
            {
                var record = receipts.Members.Single(m => m.Archive == role && m.OutputName == input.Name);
                Locate("Preflight", role, record.MemberId, input.Name, route: "ReadMember");
                var file = new PreparedSerializedFile(input.Bytes, OriginalConversionInput.PackageLimits(options));
                var member = new Member { Record = record, Input = input, File = file, EvaluationHash = evaluationHash };
                members.Add(member); memberById.Add(record.MemberId, member);
                file.ScanReferences(OriginalConversionInput.PackageLimits(options), token);
                foreach (var row in file.Objects.Where(o => o.ClassId == 48))
                {
                    token.ThrowIfCancellationRequested(); Locate(member, row.Id);
                    bool excluded = font.Contains((record.MemberId, row.Id));
                    var shaderRecord = new OriginalGraphShaderRecord { MemberId = record.MemberId, MemberName = input.Name, PathId = row.Id,
                        SourceUnityVersion = file.File.Metadata.UnityVersion, OriginalMemberSha256 = record.SourceSha256,
                        EvaluationArchiveSha256 = evaluationHash, OriginalPayloadSha256 = OriginalDependencyPackageBuilder.Hash(
                            PreparedSerializedFile.Slice(file.Raw, row.Start, (int)row.Size)),
                        Disposition = excluded ? OriginalGraphShaderDisposition.FontExcluded : OriginalGraphShaderDisposition.RetainedOutsideSelectedClosure,
                        StructuralPreflight = excluded ? "FontExcluded" : "RecognizedPartsChecked;UnknownFeaturesNotCertified" };
                    var node = new Node { Member = member, Object = row, Record = shaderRecord };
                    nodes.Add(node.Key, node);
                    shaderNodes.Add(node);
                    if (excluded) continue;
                    var template = new AssetTypeTemplateField(); template.FromTypeTree(file.File.Metadata.TypeTreeTypes[row.TypeIndex]);
                    RequireValid(template.Type == "Shader", "Class48 does not have the exact supplied Shader root type");
                    node.Tree = template.MakeValue(file.File.Reader, row.Start);
                    RequirePreserved(node.Tree.WriteToByteArray(file.BigEndian).SequenceEqual(PreparedSerializedFile.Slice(file.Raw, row.Start, (int)row.Size)),
                        "Original Shader metadata cannot round-trip exactly");
                    // Preflight every non-font Shader before selection. Unsupported recognized parts do not hide malformed ones.
                    ShaderInputValidation.ValidateKnownLayout(node.Tree, shaderRecord.SourceUnityVersion);
                    RequireLimit(Items(node.Tree, "m_Dependencies").Count <= 4096, "Original Shader dependency roots exceed the 4096-reference limit");
                }
            }
        }

        private void ReadPointers()
        {
            foreach (var member in members)
            {
                Locate(member, null);
                foreach (var p in member.File.Pointers)
                {
                    token.ThrowIfCancellationRequested(); Locate(member, p.Owner);
                    string targetMemberId = member.Record.MemberId;
                    if (p.FileIndex != 0)
                    {
                        RequireValid(bindings.TryGetValue((member.Record.MemberId, p.FileIndex), out var b), "Pointer has no complete explicit external binding");
                        targetMemberId = b.TargetMemberId;
                        RequireValid(memberById.TryGetValue(targetMemberId, out var targetMember) && b.TargetSha256 == targetMember.Record.PreparedSha256,
                            "External pointer has no verified prepared target lineage");
                    }
                    RequireValid(memberById.TryGetValue(targetMemberId, out var destination),
                        "Pointer references a foreign original member");
                    RequireValid(destination.File.ById.TryGetValue(p.PathId, out var target),
                        "Pointer references a missing or foreign original object");
                    var source = member.File.ById[p.Owner];
                    var occurrence = new OriginalGraphPointerOccurrence { SourceMemberId = member.Record.MemberId, OwnerPathId = p.Owner,
                        OwnerClassId = source.ClassId, Field = p.Field, LiteralTargetType = p.TargetType, FileId = p.FileIndex, PathId = p.PathId,
                        TargetMemberId = targetMemberId, TargetClassId = target.ClassId,
                        RetentionOnlyPreload = source.ClassId == 142 && p.TargetType == "Object" && IsPreload(p.Field) };
                    pointers.Add(occurrence);
                    if (source.ClassId == 48 && !font.Contains((member.Record.MemberId, p.Owner)) && p.TargetType == "Shader")
                    {
                        var owner = nodes[(member.Record.MemberId, p.Owner)];
                        RequireValid(p.Field == "/m_Dependencies/Array/" + owner.Roots.Count,
                            "Shader-owned pointer is not the next original dependency occurrence");
                        RequireValid(target.ClassId == 48 && nodes.ContainsKey((targetMemberId, p.PathId)) && !font.Contains((targetMemberId, p.PathId)),
                            "Non-font Shader dependency is not an exclusive non-font class48 target");
                        owner.Roots.Add(occurrence);
                    }
                }
            }
            foreach (var node in shaderNodes.Where(n => n.Tree != null))
            {
                var stored = Items(node.Tree, "m_Dependencies");
                RequireValid(stored.Count == node.Roots.Count && stored.Select((p, i) => p.TemplateField.Type == "PPtr<Shader>"
                    && Number(Field(p, "m_FileID")) == node.Roots[i].FileId && Number(Field(p, "m_PathID")) == node.Roots[i].PathId).All(v => v),
                    "Decoded Shader dependency vector differs from the complete pointer scan");
            }
        }

        private static bool IsPreload(string field)
        {
            const string prefix = "/m_PreloadTable/Array/";
            return field.StartsWith(prefix, StringComparison.Ordinal) && field.Length > prefix.Length
                && field.Skip(prefix.Length).All(c => c >= '0' && c <= '9');
        }
        private Node Target(OriginalGraphPointerOccurrence p) => nodes[(p.TargetMemberId, p.PathId)];
        private void ValidateCycles()
        {
            var active = new HashSet<(string, long)>(); var done = new HashSet<(string, long)>();
            foreach (var root in shaderNodes.Where(n => n.Tree != null))
            {
                if (done.Contains(root.Key)) continue;
                var stack = new Stack<Frame>(); Enter(root);
                while (stack.Count != 0)
                {
                    token.ThrowIfCancellationRequested(); var frame = stack.Peek(); Locate(frame.Node.Member, frame.Node.Object.Id);
                    if (frame.Next == frame.Node.Roots.Count) { active.Remove(frame.Node.Key); done.Add(frame.Node.Key); stack.Pop(); continue; }
                    var target = Target(frame.Node.Roots[frame.Next++]);
                    RequireValid(!active.Contains(target.Key), "Original Shader dependency graph contains a cycle");
                    if (!done.Contains(target.Key)) Enter(target);
                }
                void Enter(Node node)
                {
                    RequireLimit(stack.Count < 4096, "Original Shader dependency scope exceeds the 4096-level limit");
                    active.Add(node.Key); stack.Push(new Frame(node));
                }
            }
        }

        private void Select()
        {
            if (options.PreserveIsolatedProgramlessShaders) MarkIsolatedProgramlessShaders();
            if (options.HoldProgramlessMaterialShaders) MarkProgramlessMaterialShaders();
            foreach (var n in shaderNodes.Where(n => n.Member.Record.Archive == OriginalArchiveRole.Consumer
                && n.Tree != null && n.Record.LocalHoldReason == null))
                roots.Add(new OriginalGraphRootOccurrence { Kind = "ConsumerClass48Owner", MemberId = n.Key.Item1, PathId = n.Key.Item2 });
            foreach (var p in pointers.Where(p => memberById[p.SourceMemberId].Record.Archive == OriginalArchiveRole.Consumer
                && p.LiteralTargetType == "Shader" && !font.Contains((p.SourceMemberId, p.OwnerPathId))))
            {
                RequireValid(p.TargetClassId == 48 && !font.Contains((p.TargetMemberId, p.PathId)), "Non-font consumer Shader root enters an excluded or non-Shader object");
                if (options.HoldProgramlessMaterialShaders && nodes[(p.TargetMemberId, p.PathId)].Record.LocalHoldReason != null) continue;
                roots.Add(new OriginalGraphRootOccurrence { Kind = "ConsumerShaderPointer", MemberId = p.TargetMemberId, PathId = p.PathId, Pointer = p });
            }
            // A consumer can reach a shared Shader through an external Material or another
            // ordinary object. Direct consumer PPtr<Shader> fields do not cover that path.
            var rootKeys = new HashSet<(string, long)>(roots.Select(r => (r.MemberId, r.PathId)));
            var consumerObjects = members.Where(m => m.Record.Archive == OriginalArchiveRole.Consumer)
                .SelectMany(m => m.File.Objects.Select(o => (m.Record.MemberId, o.Id)));
            foreach (var p in OriginalShaderObjectReachability.Discover(consumerObjects, pointers, font, token))
            {
                var key = (p.TargetMemberId, p.PathId);
                if (!nodes.TryGetValue(key, out var node) || node.Record.LocalHoldReason != null || !rootKeys.Add(key)) continue;
                roots.Add(new OriginalGraphRootOccurrence { Kind = "ConsumerReachableShader", MemberId = key.Item1, PathId = key.Item2, Pointer = p });
            }
            foreach (var root in roots)
            {
                var key = (root.MemberId, root.PathId);
                if (required.Contains(key)) continue;
                var stack = new Stack<Frame>(); Enter(nodes[key]);
                while (stack.Count != 0)
                {
                    token.ThrowIfCancellationRequested(); var frame = stack.Peek(); Locate(frame.Node.Member, frame.Node.Object.Id);
                    if (frame.Next == frame.Node.Roots.Count) { order.Add(frame.Node); stack.Pop(); continue; }
                    var pointer = frame.Node.Roots[frame.Next++];
                    RequireLimit(selectedEdges.Count < 4096, "Selected Shader graph exceeds the 4096-occurrence limit");
                    selectedEdges.Add(pointer); var target = Target(pointer);
                    if (!required.Contains(target.Key)) Enter(target);
                }
                void Enter(Node node)
                {
                    RequireLimit(required.Count < 4096, "Selected Shader graph exceeds the 4096-node limit");
                    RequireLimit(stack.Count < 4096, "Original Shader dependency scope exceeds the 4096-level limit");
                    required.Add(node.Key); node.Record.Disposition = OriginalGraphShaderDisposition.Required; stack.Push(new Frame(node));
                }
            }
        }

        private void MarkProgramlessMaterialShaders()
        {
            var candidates = new HashSet<(string, long)>();
            foreach (var node in shaderNodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Tree == null || node.Member.Record.Archive != OriginalArchiveRole.Consumer || node.Roots.Count != 0) continue;
                var form = Field(node.Tree, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (subs.Count != 1 || Items(form, "m_Dependencies").Count != 0 || Text(form, "m_FallbackName").Length != 0) continue;
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count != 1 || Number(passes[0], "m_Type") != 0
                    || Text(passes[0], "m_UseName").Length != 0 || Text(passes[0], "m_TextureName").Length != 0
                    || !ShaderProgramLayout.HasNoStageRecords(passes[0])) continue;
                var platforms = Items(node.Tree, "platforms");
                if (platforms.Count != 1 || Number(platforms[0]) != 4) continue;
                var schema = ShaderSerializationSchema.Read(node.Tree);
                if (!schema.IsPlayer && ShaderProgramLayout.Read(node.Tree, schema.EntrySize, node.Record.SourceUnityVersion,
                    allowEmpty: true).TargetPrograms.Count == 0) candidates.Add(node.Key);
            }
            if (candidates.Count == 0) return;
            var used = new HashSet<(string, long)>();
            foreach (var p in pointers)
            {
                token.ThrowIfCancellationRequested();
                candidates.Remove((p.SourceMemberId, p.OwnerPathId));
                var target = (p.TargetMemberId, p.PathId);
                if (!candidates.Contains(target)) continue;
                if (p.FileId == 0 && p.OwnerClassId == 21 && p.LiteralTargetType == "Shader" && p.Field == "/m_Shader")
                    used.Add(target);
                else if (!p.RetentionOnlyPreload || p.FileId != 0 || p.OwnerClassId != 142)
                    candidates.Remove(target);
            }
            foreach (var key in candidates)
                if (used.Contains(key))
                    nodes[key].Record.LocalHoldReason = "Local Material Shader has no stored program, fallback or dependency. Its users require isolation before loading.";
        }

        private void MarkIsolatedProgramlessShaders()
        {
            var candidates = new HashSet<(string, long)>();
            foreach (var node in shaderNodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Tree == null || node.Member.Record.Archive != OriginalArchiveRole.Consumer || node.Roots.Count != 0) continue;
                var form = Field(node.Tree, "m_ParsedForm");
                if (Items(form, "m_SubShaders").Count == 0 && Items(form, "m_Dependencies").Count == 0
                    && Text(form, "m_Name").Length == 0 && Text(form, "m_FallbackName").Length == 0)
                    candidates.Add(node.Key);
            }
            if (candidates.Count == 0) return;
            var catalogued = new HashSet<(string, long)>();
            foreach (var pointer in pointers)
            {
                token.ThrowIfCancellationRequested();
                var target = (pointer.TargetMemberId, pointer.PathId);
                candidates.Remove((pointer.SourceMemberId, pointer.OwnerPathId));
                if (!candidates.Contains(target)) continue;
                if (pointer.FileId != 0 || pointer.OwnerClassId != 142 || pointer.LiteralTargetType != "Object"
                    || memberById[pointer.SourceMemberId].File.ObjectType(
                        memberById[pointer.SourceMemberId].File.ById[pointer.OwnerPathId]) != "AssetBundle")
                {
                    candidates.Remove(target);
                    continue;
                }
                if (IsContainerAsset(pointer.Field)) catalogued.Add(target);
                else if (!pointer.RetentionOnlyPreload) candidates.Remove(target);
            }
            foreach (var node in shaderNodes)
            {
                token.ThrowIfCancellationRequested();
                if (!candidates.Contains(node.Key) || !catalogued.Contains(node.Key)) continue;
                var platforms = Items(node.Tree, "platforms");
                if (platforms.Count != 1 || Number(platforms[0]) != 4) continue;
                var schema = ShaderSerializationSchema.Read(node.Tree);
                if (schema.IsPlayer || ShaderProgramLayout.Read(node.Tree, schema.EntrySize, node.Record.SourceUnityVersion,
                    allowEmpty: true).TargetPrograms.Count != 0) continue;
                node.Record.LocalHoldReason = "Isolated catalog Shader has no name, fallback, subshaders, or stored executable; the original object and address are retained without conversion.";
            }
        }

        private static bool IsContainerAsset(string field)
        {
            const string prefix = "/m_Container/Array/", suffix = "/second/asset";
            return field.StartsWith(prefix, StringComparison.Ordinal) && field.EndsWith(suffix, StringComparison.Ordinal)
                && field.Length > prefix.Length + suffix.Length
                && field.Skip(prefix.Length).Take(field.Length - prefix.Length - suffix.Length)
                    .All(c => c >= '0' && c <= '9');
        }

        private void CheckReachability()
        {
            var adjacency = new Dictionary<(string, long), List<(string, long)>>();
            foreach (var p in pointers)
            {
                var source = (p.SourceMemberId, p.OwnerPathId); var target = (p.TargetMemberId, p.PathId);
                if (p.RetentionOnlyPreload || font.Contains(source) || font.Contains(target)) continue;
                if (!adjacency.TryGetValue(source, out var list)) adjacency.Add(source, list = new List<(string, long)>());
                list.Add(target);
            }
            var reached = new HashSet<(string, long)>(members.Where(m => m.Record.Archive == OriginalArchiveRole.Consumer)
                .SelectMany(m => m.File.Objects.Select(o => (m.Record.MemberId, o.Id))).Where(k => !font.Contains(k)));
            var pending = new Queue<(string, long)>(reached);
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested(); var source = pending.Dequeue();
                if (nodes.TryGetValue(source, out var node))
                {
                    Locate(node.Member, node.Object.Id);
                    RequireValid(required.Contains(source) || node.Record.LocalHoldReason != null,
                        "Non-font object reachability reaches an omitted Shader owner");
                }
                if (!adjacency.TryGetValue(source, out var children)) continue;
                foreach (var child in children) if (reached.Add(child)) pending.Enqueue(child);
            }
        }

        private void RequireCompletedDescendants(Node node)
        {
            foreach (var root in node.Roots)
            {
                var child = Target(root);
                RequireValid(required.Contains(child.Key) && child.Completed != null && child.Payload != null
                    && child.Completed.OutputProgramCount > child.Completed.OriginalProgramCount,
                    "An original dependency has no complete verified offline conversion in this call");
            }
        }

        private void VerifyRewrite(Node node, AssetTypeValueField candidate, ShaderRewrite rewrite)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preservation.shader-rewrite");
            ConversionMeasurements.Add("verification.shader-rewrite.attempts");

            OriginalSpiLayerParityRepairData.RequireApproval(rewrite?.Report, options.AllowOriginalSpiLayerParityRepair);
            OriginalSpiTwoElementArrayBoundsRepairData.RequireApproval(rewrite?.Report, options.AllowOriginalSpiTwoElementArrayBoundsRepair);
            RequirePreserved(rewrite != null && rewrite.OutputPrograms.Count > rewrite.OriginalPrograms.Count,
                "Selected owner has no genuine complete program additions");
            int width = LegacyUnlitRule.EntrySize(node.Tree);
            var actual = LegacyUnlitRule.Programs(candidate, width, converted: true, version: node.Record.SourceUnityVersion);
            var original = LegacyUnlitRule.Programs(node.Tree, width, version: node.Record.SourceUnityVersion);
            bool player2021 = ShaderSerializationSchema.Read(node.Tree).IsPlayer;
            if (player2021)
            {
                if (rewrite.Report.RuntimeRequirements.Any(r => r.Unity2021PipelineSource != null)) Unity2021OriginalPipelineSourcePreservation.Verify(node.Tree, candidate, rewrite.Report);
                else if (rewrite.Report.RuntimeRequirements.Any(r => r.Original2021Source != null || r.Unity2021MonoSource != null)) Unity2021OriginalSourcePreservation.Verify(node.Tree, candidate, rewrite.Report);
                else Unity2021OriginalSpiPreservation.Verify(node.Tree, candidate, rewrite.Report);
            }
            else if (rewrite.Report.RuntimeRequirements.Any(r => r.OriginalSpiSource != null))
                OriginalSpiSourcePreservation.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            if (!player2021) OriginalMultiviewSourceRule.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            if (!player2021) OriginalPairedStaticGeometryReplay.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            if (!player2021) OriginalPipelineSourceControlReplay.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            if (!player2021) OriginalSourceInlineSamplers.Verify(node.Tree, candidate, rewrite.Report);
            if (!player2021) OriginalSourceSignedScalarRanges.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            if (!player2021) OriginalMixedSpiRetention.Verify(node.Tree, candidate, rewrite.Report, node.Record.SourceUnityVersion);
            RequirePreserved(original.Count == rewrite.OriginalPrograms.Count && original.Zip(rewrite.OriginalPrograms, (a, b) => a.SequenceEqual(b)).All(v => v)
                && (player2021 || rewrite.Report.OriginalProgramCount == original.Count && rewrite.Report.OutputProgramCount == actual.Count),
                "Selected report does not identify every original source program");
            RequirePreserved(actual.Count == rewrite.OutputPrograms.Count && actual.Zip(rewrite.OutputPrograms, (a, b) => a.SequenceEqual(b)).All(v => v)
                && actual.Take(rewrite.OriginalPrograms.Count).Zip(rewrite.OriginalPrograms, (a, b) => a.SequenceEqual(b)).All(v => v),
                "Selected owner program bytes differ from the proven conversion");
            var mutableRoot = new HashSet<string>(new[] { "m_ParsedForm", "platforms", "offsets", "compressedLengths", "decompressedLengths", "compressedBlob" }, StringComparer.Ordinal);
            foreach (var child in node.Tree.Children.Where(c => !mutableRoot.Contains(c.FieldName))) Same(child, Field(candidate, child.FieldName));
            var oldForm = Field(node.Tree, "m_ParsedForm"); var newForm = Field(candidate, "m_ParsedForm");
            foreach (var child in oldForm.Children.Where(c => c.FieldName != "m_SubShaders"
                && (!player2021 || c.FieldName != "m_KeywordNames" && c.FieldName != "m_KeywordFlags"))) Same(child, Field(newForm, child.FieldName));
            var oldSubshaders = Items(oldForm, "m_SubShaders"); var newSubshaders = Items(newForm, "m_SubShaders");
            RequirePreserved(oldSubshaders.Count == newSubshaders.Count, "Original subshader count changed");
            var mutablePass = new HashSet<string>(new[] { "m_NameIndices", "m_Tags", "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }, StringComparer.Ordinal);
            for (int s = 0; s < oldSubshaders.Count; s++)
            {
                foreach (var child in oldSubshaders[s].Children.Where(c => c.FieldName != "m_Passes" && (c.FieldName != "m_Tags" || !options.AddUrpTags)))
                    Same(child, Field(newSubshaders[s], child.FieldName));
                var oldPasses = Items(oldSubshaders[s], "m_Passes"); var newPasses = Items(newSubshaders[s], "m_Passes");
                RequirePreserved(oldPasses.Count == newPasses.Count, "Original pass count changed");
                for (int p = 0; p < oldPasses.Count; p++)
                    foreach (var child in oldPasses[p].Children.Where(c => (!mutablePass.Contains(c.FieldName) || c.FieldName == "m_Tags" && !options.AddUrpTags)
                        && (!player2021 || c.FieldName != "m_SerializedKeywordStateMask")))
                        Same(child, Field(newPasses[p], child.FieldName));
            }
            ShaderProgramLayout.VerifyOtherBackends(node.Tree, candidate, width, node.Record.SourceUnityVersion);
            void Same(AssetTypeValueField a, AssetTypeValueField b) => RequirePreserved(a.WriteToByteArray(node.Member.File.BigEndian)
                .SequenceEqual(b.WriteToByteArray(node.Member.File.BigEndian)), "Selected owner changed protected original " + a.FieldName);
        }

        internal void Commit(OriginalDependencyConversionRequest request, OriginalArchiveConvention consumerConvention,
            OriginalUnadmittedShaderGraphResult result)
        {
            using var measurement = ConversionMeasurements.BeginSpan("preservation-and-packaging.graph-commit");

            Locate("Preserve");
            var shared = ArchiveMembers(OriginalArchiveRole.SharedOriginal, package.SharedArchiveBytes);
            var consumer = ArchiveMembers(OriginalArchiveRole.Consumer, package.ConsumerArchiveBytes);
            var producedShared = Produce(OriginalArchiveRole.SharedOriginal, shared, options.MaximumExpandedBytes);
            Locate("Preserve", OriginalArchiveRole.Consumer, route: "ProduceArchive");
            int producerRemaining = checked(options.MaximumExpandedBytes - (int)producedShared.Sum(m => (long)m.Bytes.Length));
            RequireLimit(producerRemaining > 0, "No aggregate expanded budget remains for the consumer producer");
            var producedConsumer = Produce(OriginalArchiveRole.Consumer, consumer, producerRemaining);
            var finalShared = new List<OriginalUnityFsArchive.Member>(); var finalConsumer = new List<OriginalUnityFsArchive.Member>();
            var records = receipts.Members.ToList();
            OriginalConversionPreservation.ImportOwned(shared, producedShared, OriginalArchiveRole.SharedOriginal,
                order.Where(n => n.Member.Record.Archive == OriginalArchiveRole.SharedOriginal).Select(n => n.Completed.Report).ToList(),
                records, finalShared, receipts, options, options.MaximumExpandedBytes, token,
                (name, owner) => LocateImport(OriginalArchiveRole.SharedOriginal, name, owner));
            Locate("Preserve", OriginalArchiveRole.Consumer, route: "ImportArchive");
            int remaining = checked(options.MaximumExpandedBytes - (int)finalShared.Sum(m => (long)m.Bytes.Length));
            RequireValid(remaining > 0, "No aggregate expanded budget remains for the consumer artifact");
            OriginalConversionPreservation.ImportOwned(consumer, producedConsumer, OriginalArchiveRole.Consumer,
                order.Where(n => n.Member.Record.Archive == OriginalArchiveRole.Consumer).Select(n => n.Completed.Report).ToList(),
                records, finalConsumer, receipts, options, remaining, token,
                (name, owner) => LocateImport(OriginalArchiveRole.Consumer, name, owner));
            foreach (var excluded in package.FontExcludedObjects)
            {
                var source = records.Single(m => m.MemberId == excluded.MemberId);
                Locate("Preserve", source.Archive, source.MemberId, source.OutputName, excluded.PathId, "VerifyFontExclusion");
                var preserved = records.Single(m => m.MemberId == excluded.MemberId).Objects.Single(o => o.PathId == excluded.PathId);
                RequirePreserved(preserved.RawExact && preserved.AfterSha256 == excluded.AfterSha256, "Font-excluded whole object changed during selected conversion");
            }
            Locate("Release", OriginalArchiveRole.SharedOriginal, route: "WriteArchive");
            using var sharedOutput = OriginalUnityFsArchive.WriteVerified(request.SharedConvention, finalShared, options.MaximumOutputBytes, token);
            Locate("Release", OriginalArchiveRole.Consumer, route: "WriteArchive");
            RequireLimit(sharedOutput.Length < options.MaximumOutputBytes, "No aggregate output budget remains for the consumer artifact");
            using var consumerOutput = OriginalUnityFsArchive.WriteVerified(consumerConvention, finalConsumer, options.MaximumOutputBytes - sharedOutput.Length, token);
            Locate("Release", OriginalArchiveRole.SharedOriginal, route: "VerifyArchive");
            byte[] a = sharedOutput.Consume(options.MaximumExpandedBytes, options.MaximumMembers, token);
            Locate("Release", OriginalArchiveRole.Consumer, route: "VerifyArchive");
            byte[] b = consumerOutput.Consume(options.MaximumExpandedBytes, options.MaximumMembers, token);
            token.ThrowIfCancellationRequested();
            foreach (var record in records) record.ConvertedSha256 = OriginalDependencyPackageBuilder.Hash(
                (record.Archive == OriginalArchiveRole.SharedOriginal ? finalShared : finalConsumer).Single(m => m.Name == record.OutputName).Bytes);
            foreach (var node in shaderNodes)
            {
                node.Record.OutputPayloadSha256 = node.Payload == null ? node.Record.OriginalPayloadSha256 : OriginalDependencyPackageBuilder.Hash(node.Payload);
                node.Record.Report = node.Completed?.Report; node.Record.UnfulfilledExternalClosure = node.ExternalClosure;
            }
            result.Shaders = shaderNodes.Select(n => n.Record).ToList().AsReadOnly();
            result.Roots = roots.AsReadOnly(); result.Pointers = pointers.AsReadOnly(); result.SelectedDependencies = selectedEdges.AsReadOnly();
            result.SharedArtifactSha256 = OriginalDependencyPackageBuilder.Hash(a); result.ConsumerArtifactSha256 = OriginalDependencyPackageBuilder.Hash(b);
            token.ThrowIfCancellationRequested();
            result.SharedArtifactBytes = a; result.ConsumerArtifactBytes = b;

            List<OriginalUnityFsArchive.Member> Produce(OriginalArchiveRole role, List<OriginalUnityFsArchive.Member> input, int maximumExpandedBytes)
            {
                Locate("Preserve", role, route: "ProduceArchive");
                var output = new List<OriginalUnityFsArchive.Member>(); long used = 0;
                foreach (var member in input)
                {
                    token.ThrowIfCancellationRequested(); byte[] bytes = member.Bytes;
                    var original = members.SingleOrDefault(m => m.Record.Archive == role && m.Input.Name == member.Name);
                    Locate("Preserve", role, original?.Record.MemberId
                        ?? receipts.Members.Single(m => m.Archive == role && m.OutputName == member.Name).MemberId,
                        member.Name, route: "ProduceMember");
                    if (original != null)
                    {
                        var payloads = shaderNodes.Where(n => ReferenceEquals(n.Member, original) && n.Payload != null).ToDictionary(n => n.Object.Id, n => n.Payload);
                        if (payloads.Count != 0) bytes = original.File.CopyWithEdits(original.Record.MemberId, new Dictionary<int, bool>(), payloads,
                            checked(maximumExpandedBytes - (int)used), new List<OriginalStorageEditRecord>(), new List<OriginalGapPreservationRecord>());
                    }
                    used += bytes.Length; RequireLimit(used <= maximumExpandedBytes, "Selected producer exceeds aggregate expanded budget");
                    output.Add(new OriginalUnityFsArchive.Member(member.Name, member.Flags, bytes));
                }
                return output;
            }
            void LocateImport(OriginalArchiveRole role, string name, long? owner)
            {
                var record = name == null ? null : records.Single(m => m.Archive == role && m.OutputName == name);
                Locate("Preserve", role, record?.MemberId, name, owner, name == null ? "ImportArchive" : "ImportMember");
            }
        }

        private List<OriginalUnityFsArchive.Member> ArchiveMembers(OriginalArchiveRole role, byte[] bytes)
        {
            Locate("Preserve", role, route: "VerifySourceArchive");
            token.ThrowIfCancellationRequested();
            RequireValid(loadedArchives.TryGetValue(role, out var loaded) && ReferenceEquals(bytes, loaded.Bytes),
                "Original graph archive does not match its loaded role/source owner");
            RequirePreserved(OriginalConversionInput.SameHash(OriginalDependencyPackageBuilder.Hash(bytes), loaded.Hash),
                "Original graph archive changed after loading");
            // Shader rewrites own separate trees/payloads. Revalidate every original raw byte,
            // header and range before reusing the call-local decoded members at commit.
            OriginalConversionArchiveReader.VerifySourceMembers(bytes, options.MaximumExpandedBytes, options.MaximumMembers, loaded.Reader, token);
            return loaded.Reader.Members;
        }
        private ShaderRewrite Attempt(string route, Func<ShaderRewrite> patch)
        {
            Location = new ShaderConversionLocation(Stage, route, Location.Archive, MemberId, MemberName, OwnerPathId);
            using var measurement = ConversionMeasurements.IsEnabled ? ConversionMeasurements.BeginSpan("conversion.rule." + route) : null;
            try { return patch(); }
            catch (UnsupportedShaderException rejection)
            {
                attempts.Add(new ShaderRuleAttempt(route, rejection, Location));
                throw;
            }
        }
        private ShaderRewrite Attempt(string route, Func<AssetTypeValueField, string, bool, Context, ShaderRewrite> patch,
            Node node, Context context) => Attempt(route, () => patch(currentCandidate, node.Record.SourceUnityVersion, options.AddUrpTags, context));
        private void Locate(string stage, OriginalArchiveRole? role = null, string memberId = null,
            string memberName = null, long? owner = null, string route = null)
            => Location = new ShaderConversionLocation(stage, route, role?.ToString(), memberId, memberName, owner);
        private void Locate(Member member, long? owner) => Locate(Stage, member.Record.Archive,
            member.Record.MemberId, member.Input.Name, owner);
        public void Dispose()
        {
            try { foreach (var member in members) member.File.Dispose(); }
            finally
            {
                currentNode = null; currentCandidate = null; package = null;
                loadedArchives.Clear(); memberById.Clear(); members.Clear();
                nodes.Clear(); shaderNodes.Clear(); order.Clear();
            }
        }
    }
}
