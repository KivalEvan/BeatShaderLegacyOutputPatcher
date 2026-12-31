using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Original same-member Shader references whose entire reachable graph converted offline.</summary>
    /// <remarks>This immutable identity record does not resolve fallback labels or prove native ownership, selection, pass scheduling or execution. Every referenced original Shader must have a successful report in the same conversion.</remarks>
    public sealed class OriginalShaderDependencyClosure
    {
        internal OriginalShaderDependencyClosure(string source, string member, string version, long owner, IReadOnlyList<OriginalShaderDependencyReference> roots)
        { SourceSha256 = source; SerializedFile = member; SourceUnityVersion = version; OwnerPathId = owner; Roots = roots; }
        /// <summary>SHA-256 of the supplied original archive, not the converted archive.</summary>
        public string SourceSha256 { get; }
        /// <summary>Exact original serialized member containing both owner and roots.</summary>
        public string SerializedFile { get; }
        /// <summary>Exact serialized source Unity version used for qualification.</summary>
        public string SourceUnityVersion { get; }
        /// <summary>Signed original owner path ID.</summary>
        public long OwnerPathId { get; }
        /// <summary>Original direct roots in serialized order, retaining repeated references. These are object identities, not a fallback-name map.</summary>
        public IReadOnlyList<OriginalShaderDependencyReference> Roots { get; }
    }

    /// <summary>An unchanged original PPtr in an offline-qualified Shader closure.</summary>
    public sealed class OriginalShaderDependencyReference
    {
        internal OriginalShaderDependencyReference(int file, long path) { FileId = file; PathId = path; }
        /// <summary>Original file ID; the bounded local policy permits only zero.</summary>
        public int FileId { get; }
        /// <summary>Original signed 64-bit path ID, including negative values.</summary>
        public long PathId { get; }
    }

    // A per-call scope owns original trees and privately prepared results. It never mutates a failed owner.
    internal sealed class OriginalShaderDependencyScope
    {
        private const int MaximumPendingDependencyDepth = 4096;
        private const int MaximumDependencyRootCount = 4096;

        internal sealed class Prepared
        {
            internal AssetTypeValueField Tree;
            internal ShaderRewrite Rewrite;
            internal string Rejection;
            internal IReadOnlyList<ShaderRuleAttempt> RuleAttempts = System.Array.Empty<ShaderRuleAttempt>();
            internal OriginalShaderDependencyReference[] Roots;
            internal bool Active;
            internal bool LayoutValidated;
            internal int NextRoot;
        }
        internal sealed class Context
        {
            private readonly AssetTypeValueField tree;
            internal readonly OriginalShaderDependencyClosure Descriptor;
            internal Context(AssetTypeValueField tree, OriginalShaderDependencyClosure descriptor) { this.tree = tree; Descriptor = descriptor; }
            internal void Validate(AssetTypeValueField candidate, string version)
                => RequireValid(ReferenceEquals(tree, candidate) && Descriptor.SourceUnityVersion == version, "Closure context does not identify this original Shader");
        }

        private readonly string source, member, version;
        private readonly bool addTags;
        private readonly IReadOnlyDictionary<long, int> classes;
        private readonly Func<long, Prepared> read;
        private readonly Dictionary<long, Prepared> prepared = new Dictionary<long, Prepared>();
        private readonly CancellationToken cancellation;
        private readonly Func<long, AssetTypeValueField, ShaderRewrite> conditionalOwnPrimary;
        private readonly bool deferProgramTable, preferOriginalPlayerCamera, directLoadOnly, localRecovery, preferNativeUrp, allowNativeUrpCameraDepth;
        internal OriginalShaderDependencyScope(string source, string member, string version, bool addTags,
            IReadOnlyDictionary<long, int> classes, Func<long, Prepared> read, CancellationToken cancellation,
            Func<long, AssetTypeValueField, ShaderRewrite> conditionalOwnPrimary = null, bool deferProgramTable = false,
            bool preferOriginalPlayerCamera = false, bool directLoadOnly = false, bool localRecovery = false, bool preferNativeUrp = false,
            bool allowNativeUrpCameraDepth = false)
        { this.source = source; this.member = member; this.version = version; this.addTags = addTags; this.classes = classes; this.read = read; this.cancellation = cancellation;
            this.conditionalOwnPrimary = conditionalOwnPrimary; this.deferProgramTable = deferProgramTable;
            this.preferOriginalPlayerCamera = preferOriginalPlayerCamera; this.directLoadOnly = directLoadOnly; this.localRecovery = localRecovery;
            this.preferNativeUrp = preferNativeUrp; this.allowNativeUrpCameraDepth = allowNativeUrpCameraDepth; }

        internal Prepared Prepare(long owner)
        {
            if (prepared.TryGetValue(owner, out var existing)) return existing;
            var stack = new Stack<long>();
            // Reading the owner can already validate its DXBC. Keep those exact-byte
            // facts for its rewrite, but never carry them into a dependency walk.
            using var ownerParsing = ShaderConversion.Core.DxbcParsingScope.Begin();
            Enter(owner);
            bool standalone = prepared[owner].Roots.Length == 0;
            if (!standalone) ownerParsing.Dispose();
            while (stack.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var id = stack.Peek();var node = prepared[id];
                if (node.Rejection == null && node.NextRoot < node.Roots.Length)
                {
                    var childId = node.Roots[node.NextRoot].PathId;
                    if (!prepared.TryGetValue(childId, out var child)) { Enter(childId); continue; }
                    if (child.Active) node.Rejection = "Original local Shader dependency cycle is unsupported";
                    else if (child.Rewrite == null) node.Rejection = "Original local Shader dependency has not completely converted: " + childId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    else node.NextRoot++;
                    continue;
                }
                if (node.Rejection == null)
                {
                    using var parsing = standalone ? null : ShaderConversion.Core.DxbcParsingScope.Begin();
                    using var validated = node.LayoutValidated ? new ShaderInputValidation.ValidatedSource(node.Tree, version) : null;
                    try
                    {
                        AssetTypeValueField candidate;
                        if (directLoadOnly)
                        {
                            candidate = node.Tree.Clone();
                            try { node.Rewrite = LegacyUnlitRule.PatchDirectStandalone(candidate, version, addTags); }
                            catch (UnsupportedShaderException) when (preferNativeUrp && StructuralShaderRule.CanTryNativeCamera(node.Tree))
                            {
                                candidate = node.Tree.Clone();
                                node.Rewrite = StructuralShaderRule.PatchNativeCamera(candidate, node.Tree, version, deferProgramTable);
                            }
                        }
                        else if (node.Roots.Length == 0)
                            node.Rewrite = PrepareStandalone(id, node.Tree, out candidate);
                        else
                        {
                            candidate = node.Tree.Clone();
                            var descriptor = new OriginalShaderDependencyClosure(source, member, version, id, System.Array.AsReadOnly(node.Roots));
                            node.Rewrite = StructuralShaderRule.PatchInClosure(candidate, version, addTags, new Context(candidate, descriptor));
                        }
                        Require(node.Rewrite.OutputProgramViews.Count > node.Rewrite.OriginalProgramViews.Count, "Closure node contains no genuine converted programs");
                        node.Tree = candidate;
                    }
                    catch (UnsupportedShaderException exception)
                    { node.Rewrite = null; node.Rejection = exception.Message; node.RuleAttempts = exception.RuleAttempts; }
                }
                node.Active = false;stack.Pop();
            }
            return prepared[owner];

            void Enter(long id)
            {
                // Bound pending depth without imposing a new count limit on unrelated standalone Shaders.
                RequireLimit(stack.Count < MaximumPendingDependencyDepth, "Original Shader dependency scope exceeds the 4096-level limit");
                var node = read(id);
                var tree = node.Tree;
                node.Active = true;
                node.Roots = System.Array.Empty<OriginalShaderDependencyReference>();
                prepared.Add(id, node);stack.Push(id);
                if (directLoadOnly) return;
                try
                {
                    if (localRecovery && ShaderInputValidation.LargeStandaloneStage(tree))
                        throw new UnsupportedShaderException("Stage exceeds conversion limits. Preserving the original shader for independent recovery.");
                    var form = Field(tree, "m_ParsedForm");var roots = Items(tree, "m_Dependencies");
                    if (roots.Count == 0 || Items(form, "m_Dependencies").Count != 0)
                        return;
                    LegacyUnlitRule.EntrySize(tree);
                    if (!node.LayoutValidated) ShaderInputValidation.ValidateKnownLayout(tree, version);
                    node.LayoutValidated = true;
                    RequireLimit(roots.Count <= MaximumDependencyRootCount, "Original Shader dependency roots exceed the 4096-reference limit");
                    var references = new List<OriginalShaderDependencyReference>(roots.Count);bool external = false;
                    foreach (var pointer in roots)
                    {
                        var file = Number(pointer, "m_FileID");var path = Number(pointer, "m_PathID");
                        RequireValid(file >= 0 && file <= int.MaxValue && path != 0, "Malformed original Shader dependency PPtr");
                        if (file != 0) external = true;
                        else RequireValid(classes.TryGetValue(path, out var kind) && kind == 48, "Original Shader dependency is missing or is not class48 in this member");
                        references.Add(new OriginalShaderDependencyReference((int)file, path));
                    }
                    // Preserve the existing external-reference diagnostic and never search another member or archive.
                    if (external) return;
                    node.Roots = references.ToArray();
                }
                catch (UnsupportedShaderException exception)
                { node.Rejection = exception.Message; node.RuleAttempts = exception.RuleAttempts; }
            }
        }

        private ShaderRewrite PrepareStandalone(long id, AssetTypeValueField original, out AssetTypeValueField candidate)
        {
            // Both dispatchers below edit private candidates and publish by
            // replacing the root's children only on success. Native repair edits
            // in place and still needs an independent deep copy.
            candidate = PublicationRoot(original);
            try { return LegacyUnlitRule.Patch(candidate, version, addTags, deferProgramTable, preferOriginalPlayerCamera,
                preferNativeUrp, allowNativeUrpCameraDepth); }
            catch (UnsupportedShaderException ordinary)
            {
                // Preserve successful existing routes. The native stock rule needs neither an
                // authored-primary selector nor any proof that the diagnostic fallback can run.
                UnsupportedShaderException native = null;
                if (NativeStockStereoRepairRule.IsCandidate(original))
                {
                    candidate = original.Clone();
                    try { return NativeStockStereoRepairRule.Patch(candidate, version, addTags, deferProgramTable); }
                    catch (UnsupportedShaderException failure) { native = failure; }
                }
                if (conditionalOwnPrimary == null || !ShaderDependencyRequirements.HasDeclarations(original))
                {
                    if (native == null) throw;
                    throw ShaderRuleDiagnostics.Rejected(new ShaderRuleAttempt("ordinary conversion", ordinary),
                        new ShaderRuleAttempt("native stock stereo repair", native));
                }
                candidate = PublicationRoot(original);
                try { return conditionalOwnPrimary(id, candidate); }
                catch (UnsupportedShaderException conditional)
                {
                    var baseline = new ShaderRuleAttempt("ordinary conversion", ordinary);
                    var primary = new ShaderRuleAttempt("conditional authored primary", conditional);
                    throw native == null ? ShaderRuleDiagnostics.Rejected(baseline, primary)
                        : ShaderRuleDiagnostics.Rejected(baseline, new ShaderRuleAttempt("native stock stereo repair", native), primary);
                }
            }
        }
    }
}
