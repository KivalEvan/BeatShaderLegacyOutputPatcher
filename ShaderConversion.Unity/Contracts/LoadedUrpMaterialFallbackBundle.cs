using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using ShaderConversion.Experimental.BundleIdentity;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    /// <summary>Explicit mutation right on a privately created replacement; no original Material is modified.</summary>
    public enum UrpMaterialFallbackTint
    {
        /// <summary>Keep the captured actual native color, or the policy's deliberate white tint.</summary>
        Immutable,
        /// <summary>The caller may update only _Color, for its actual body-color or trail-descriptor consumer.</summary>
        CallerOwned,
        /// <summary>Follow the original's typed _Color via TryUpdateSourceColor. An untyped or absent tint stays immutable.</summary>
        FollowSourceColor
    }

    internal enum UrpMaterialFallbackExecution { Stock, RetainedStockColor }

    /// <summary>Exact native source/companion binding and creation-boundary Material associations.</summary>
    /// <remarks>The caller loads Source.CopyNativeBytes and the separate CopyCompanionBytes, shares the actual companion
    /// bundle for equal CompanionSha256, and retains both bundle leases until TryDispose succeeds. This API borrows bundles;
    /// it neither loads/unloads them nor admits a root or fulfills original input requirements. Use the separate member-identity
    /// delta: the initial cold slice retaining the stock CAB must not be loaded as distinct state-set derivatives.</remarks>
    public sealed partial class LoadedUrpMaterialFallbackBundle : IDisposable
    {
        internal sealed class Original
        {
            internal PreparedUrpMaterialFallbackMaterial Prepared;
            internal Material Material;
            internal Shader Shader;
            internal Texture2D Texture;
            internal UrpFallbackMaterialSnapshot Snapshot;
            internal NativeUrpMaterialFallbackColorReceipt Color;
        }
        private readonly int thread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        private readonly Dictionary<Material, Original> originals = new Dictionary<Material, Original>();
        private readonly Dictionary<string, Shader> shaders = new Dictionary<string, Shader>(StringComparer.Ordinal);
        private readonly Dictionary<Shader, (int Id, string Name)[]> propertyBlockInputs = new Dictionary<Shader, (int, string)[]>();
        private readonly Dictionary<Material, NativeUrpMaterialMappingReceipt> copies = new Dictionary<Material, NativeUrpMaterialMappingReceipt>();
        private readonly HashSet<Material> issued = new HashSet<Material>();
        private readonly Dictionary<Material, UrpMaterialFallbackFailure> ineligible = new Dictionary<Material, UrpMaterialFallbackFailure>();
        private readonly List<UrpMaterialFallbackFailure> nativeFailures = new List<UrpMaterialFallbackFailure>();
        private readonly List<NativeUrpMaterialFallbackColorReceipt> nativeColors = new List<NativeUrpMaterialFallbackColorReceipt>();
        private IDisposable nativeSourceBorrow;
        private bool disposed;
        /// <summary>The exact immutable cold source/companion recipe.</summary>
        public PreparedUrpMaterialFallbackBundle Prepared { get; }
        /// <summary>Complete original getter/report map; no replacement is inserted into that map.</summary>
        public LoadedCurrentUrpForwardBundle Source { get; }
        /// <summary>Borrowed actual bundle loaded from this preparation's CopyCompanionBytes.</summary>
        public AssetBundle Companion { get; }
        /// <summary>True after all associations and native copies have fully retired.</summary>
        public bool IsDisposed => disposed;
        /// <summary>Optional native per-Material eligibility holds; original source reports and ordinary admission remain intact.</summary>
        public IReadOnlyList<UrpMaterialFallbackFailure> NativeFailures { get; }
        /// <summary>Authored words and actual finite native colors captured at binding, including later eligibility holds.</summary>
        public IReadOnlyList<NativeUrpMaterialFallbackColorReceipt> NativeColors { get; }
        /// <summary>Binds authentic source getters and exact companion load addresses on the Unity thread.</summary>
        /// <remarks>Call immediately after the real byte-load/getter boundary, before exposing mapped renderers.
        /// The supplied AssetBundle must be the actual object returned from loading CopyCompanionBytes; names cannot prove this.
        /// Native witnesses must retain that byte-array/task/bundle handoff and actual shared-cache identity.</remarks>
        public LoadedUrpMaterialFallbackBundle(PreparedUrpMaterialFallbackBundle prepared, LoadedCurrentUrpForwardBundle source, AssetBundle companion)
        {
            Prepared = prepared ?? throw new ArgumentNullException(nameof(prepared)); Source = source ?? throw new ArgumentNullException(nameof(source));
            if (!ReferenceEquals(prepared.Source, source.Prepared) || prepared.Policy == UrpMaterialFallbackPolicy.Disabled
                || prepared.Shaders.Count == 0 || prepared.CompanionMemberLineage.Count == 0 || !companion)
                throw new ArgumentException("A mapped native binding needs its complete exact source and private companion identity receipt.");
            Companion = companion;
            NativeFailures = nativeFailures.AsReadOnly();
            NativeColors = nativeColors.AsReadOnly();
            foreach (var shader in prepared.Shaders)
            {
                var address = prepared.CompanionAddresses.Single(value => value.Identity.SerializedFile == shader.SerializedFile
                    && value.Identity.PathId == shader.ShaderPathId && value.Identity.ObjectClass == ConvertedAddressObjectClass.Shader);
                var actual = companion.LoadAsset<Shader>(address.AssetAddress);
                if (!actual || !actual.isSupported || actual.FindSubshaderTagValue(0, new ShaderTagId("RenderPipeline")).name != "UniversalPipeline")
                    throw new NotSupportedException("A mapped companion getter has no supported actual URP Shader.");
                RequireProperty(actual, "_Color", true, ShaderPropertyType.Color);
                RequireProperty(actual, "_MainTex", true, ShaderPropertyType.Texture);
                shaders.Add(shader.State.Key, actual);
                if (shader.Bindings?.Complete == true && shader.Bindings.DerivedPayloadSha256 == shader.SerializedPayloadSha256)
                    propertyBlockInputs.Add(actual, shader.Bindings.PropertyBlockNames.Select(name => (Shader.PropertyToID(name), name)).ToArray());
            }
            foreach (var recipe in prepared.Materials)
            {
                var material = source.Get(recipe.MaterialMemberId, recipe.MaterialPathId) as Material;
                var shader = source.Get(recipe.ShaderMemberId, recipe.Report.ShaderPathId) as Shader;
                if (!material || !shader || material.shader != shader || !source.ShaderReports.TryGetValue(shader, out var report)
                    || !ReferenceEquals(report, recipe.Report))
                    throw new NotSupportedException("A mapped source Material/original Shader/report differs from its actual owning getter.");
                string owner = "Material " + recipe.SerializedFile + ":" + recipe.MaterialPathId
                    + " (native " + material.GetInstanceID() + "), Shader " + recipe.Report.ShaderPathId
                    + " (native " + shader.GetInstanceID() + "), authored origin " + recipe.AuthoredColorSource
                    + ", source " + source.NativeLoadSha256 + ", companion " + prepared.CompanionSha256 + ".";
                string stage = "typed source properties";
                try
                {
                    RequireProperty(shader, "_Color", recipe.SourceColorDeclared, recipe.SourceColorPropertyType ?? ShaderPropertyType.Color);
                    RequireProperty(shader, "_MainTex", recipe.SourceTextureDeclared, ShaderPropertyType.Texture);
                    if (recipe.NeutralTint != null)
                    {
                        RequireProperty(shader, recipe.NeutralTint, true, ShaderPropertyType.Color);
                        if (!material.GetColor(recipe.NeutralTint).Equals(Color.white))
                            throw new NotSupportedException("The mapped material requires a neutral source tint at " + recipe.NeutralTint + ".");
                    }
                    stage = "native source snapshot";
                    var snapshot = new UrpFallbackMaterialSnapshot(material, recipe.SourceInputs);
                    var color = new NativeUrpMaterialFallbackColorReceipt(recipe, material, shader,
                        recipe.SourceColorPropertyType == ShaderPropertyType.Color ? (Color?)snapshot.CapturedColor : null,
                        recipe.SourceColorPropertyType == ShaderPropertyType.Vector ? (Vector4?)snapshot.CapturedVector : null);
                    nativeColors.Add(color);
                    stage = "native selectors";
                    if (material.enableInstancing != recipe.EnableInstancing || material.renderQueue < 0
                        || recipe.SerializedCustomRenderQueue >= 0 && material.renderQueue != recipe.SerializedCustomRenderQueue)
                        throw new NotSupportedException("The native queue or instancing selector differs from the authored recipe.");
                    stage = "native base texture";
                    Texture2D texture = null;
                    if (recipe.Texture == UrpMaterialFallbackTexture.SourceTexture2D)
                    {
                        // The exact original Material getter supplies this borrowed native reference; no Texture address/name is fabricated.
                        var aliases = recipe.SharedTextureInputs;
                        for (int i = 0; i < (aliases?.Length ?? 1); i++)
                        {
                            string name = aliases == null ? "_MainTex" : aliases[i];
                            if (aliases != null) RequireProperty(shader, name, true, ShaderPropertyType.Texture);
                            var current = material.GetTexture(name) as Texture2D;
                            var scale = material.GetTextureScale(name); var offset = material.GetTextureOffset(name);
                            if (!current || i > 0 && current != texture
                                || !UrpFallbackMaterialSnapshot.Same(scale.x, recipe.TextureTransform[0])
                                || !UrpFallbackMaterialSnapshot.Same(scale.y, recipe.TextureTransform[1])
                                || !UrpFallbackMaterialSnapshot.Same(offset.x, recipe.TextureTransform[2])
                                || !UrpFallbackMaterialSnapshot.Same(offset.y, recipe.TextureTransform[3]))
                                throw new NotSupportedException("The native base texture or transform differs from the authored recipe.");
                            texture = current;
                        }
                    }
                    originals.Add(material, new Original { Prepared = recipe, Material = material, Shader = shader,
                        Texture = texture, Color = color, Snapshot = snapshot });
                }
                catch (Exception failure) when (failure is NotSupportedException || failure is InvalidDataException)
                {
                    // Only the optional native value/shape boundary is local. Exact getters, report joins and companion provenance above remain hard.
                    var hold = new UrpMaterialFallbackFailure(recipe.SerializedFile, recipe.MaterialPathId,
                        owner + " Native eligibility hold at " + stage + ": " + failure.Message);
                    ineligible.Add(material, hold); nativeFailures.Add(hold);
                }
            }
            nativeSourceBorrow = source.BorrowNativeObjects();
        }
        /// <summary>Creates a private replacement only for an exact addressed original; the caller owns/destroys Copy.</summary>
        public NativeUrpMaterialMappingReceipt CreateMaterial(Material original, UrpMaterialFallbackTint tint)
            => CreateMaterial(original, tint, UrpMaterialFallbackExecution.Stock);
        /// <summary>Follow a typed source color. For a late first instance, supply the exact last SetColor input
        /// rather than a rounded getter. Missing or Vector declarations keep the original immutable mapping.</summary>
        public NativeUrpMaterialMappingReceipt CreateMaterialWithSourceColor(Material original, Color? lastWrite = null)
            => CreateMaterial(original, UrpMaterialFallbackTint.FollowSourceColor, UrpMaterialFallbackExecution.Stock, lastWrite);
        /// <summary>Creates a color-only mapped slot for the existing retained-stock full-array owner.</summary>
        /// <remarks>Auxiliary stock depth/shadow passes stay disabled. Main color keeps its prepared depth-write state.
        /// This creation receipt grants no renderer or camera admission and does not change ordinary mappings.</remarks>
        public NativeUrpMaterialMappingReceipt CreateRetainedStockColorMaterial(Material original, UrpMaterialFallbackTint tint)
            => CreateMaterial(original, tint, UrpMaterialFallbackExecution.RetainedStockColor);
        private NativeUrpMaterialMappingReceipt CreateMaterial(Material original, UrpMaterialFallbackTint tint, UrpMaterialFallbackExecution execution,
            Color? lastWrite = null)
        {
            CheckAlive(); CheckTint(tint, execution == UrpMaterialFallbackExecution.Stock);
            if (!original) throw new NotSupportedException("A mapping requires a live actual original Material.");
            if (!originals.TryGetValue(original, out var owner))
                throw new NotSupportedException(ineligible.TryGetValue(original, out var hold) ? hold.Reason : "No exact original Material mapping recipe exists.");
            if (tint == UrpMaterialFallbackTint.FollowSourceColor && !owner.Color.NativeColor.HasValue)
                tint = UrpMaterialFallbackTint.Immutable;
            bool replay = tint == UrpMaterialFallbackTint.FollowSourceColor && lastWrite.HasValue;
            if (replay && (!UrpFallbackMaterialSnapshot.IsFinite(lastWrite.Value) || !owner.Prepared.AllowsAlpha(lastWrite.Value.a)))
                throw new NotSupportedException("A source tint must be finite and preserve the mapped opacity contract.");
            ValidateOriginal(owner, replay);
            var shader = shaders[owner.Prepared.State.Key]; var copy = new Material(shader);
            issued.Add(copy);
            try
            {
                var recipe = owner.Prepared;
                copy.SetTexture("_MainTex", recipe.Texture == UrpMaterialFallbackTexture.SourceTexture2D ? owner.Texture : Texture2D.whiteTexture);
                copy.SetTextureScale("_MainTex", new Vector2(recipe.TextureTransform[0], recipe.TextureTransform[1]));
                copy.SetTextureOffset("_MainTex", new Vector2(recipe.TextureTransform[2], recipe.TextureTransform[3]));
                if (recipe.CutoffProperty != null)
                {
                    float cutoff = original.GetFloat(recipe.CutoffProperty);
                    if (float.IsNaN(cutoff) || float.IsInfinity(cutoff) || !copy.HasProperty("_Cutoff"))
                        throw new NotSupportedException("A cutout mapping needs a finite threshold and its authenticated alpha-test program.");
                    copy.SetFloat("_Cutoff", cutoff);
                    if (!UrpFallbackMaterialSnapshot.Same(copy.GetFloat("_Cutoff"), cutoff))
                        throw new NotSupportedException("The mapped cutout threshold differs from its source.");
                }
                var authoredColor = replay ? lastWrite.Value
                    : new Color(recipe.Color[0], recipe.Color[1], recipe.Color[2], recipe.Color[3]);
                var expectedColor = replay ? original.GetColor("_Color") : owner.Color.MappingColor;
                copy.SetColor("_Color", authoredColor);
                var readback = copy.GetColor("_Color");
                if (!UrpFallbackMaterialSnapshot.MatchesMappedColorReadback(readback, expectedColor))
                    throw new NotSupportedException("A mapped native color readback differs from its captured native input. Material "
                        + recipe.SerializedFile + ":" + recipe.MaterialPathId + " (original native " + original.GetInstanceID()
                        + ", copy native " + copy.GetInstanceID() + "), Shader " + recipe.Report.ShaderPathId
                        + ", source " + Source.NativeLoadSha256 + ", companion " + Prepared.CompanionSha256
                        + ", authored origin " + recipe.AuthoredColorSource + ", authored="
                        + UrpFallbackMaterialSnapshot.DescribeColor(authoredColor) + ". Actual="
                        + UrpFallbackMaterialSnapshot.DescribeColor(readback) + "; native input="
                        + UrpFallbackMaterialSnapshot.DescribeColor(expectedColor) + ".");
                copy.renderQueue = original.renderQueue; copy.enableInstancing = recipe.EnableInstancing;
                copy.doubleSidedGI = original.doubleSidedGI; copy.globalIlluminationFlags = original.globalIlluminationFlags;
                if (execution == UrpMaterialFallbackExecution.RetainedStockColor) ConfigureRetainedStockColor(owner, copy);
                return Register(owner, copy, shader, tint, null, execution, authoredColor);
            }
            catch { Object.Destroy(copy); throw; }
        }
        /// <summary>Records the actual new Material(mappedBase) boundary before recolor; aliases/copy-of-copy sources reject.</summary>
        /// <remarks>Callers retain original Core recolor precedence via Prepared.Recolorable; trail-descriptor tint is a distinct explicit consumer.</remarks>
        public NativeUrpMaterialMappingReceipt RetainCallerColorCopy(Material mappedBase, Material ownedCopy, UrpMaterialFallbackTint tint)
        {
            CheckAlive(); CheckTint(tint);
            if (!mappedBase || !ownedCopy || mappedBase == ownedCopy || copies.ContainsKey(ownedCopy)
                || !copies.TryGetValue(mappedBase, out var parent) || parent.CreationParent != null)
                throw new ArgumentException("A mapped color copy needs one actual direct mapping receipt and a distinct unassociated copy.");
            parent.ValidateAdmission();
            new UrpFallbackMaterialSnapshot(mappedBase).Validate(ownedCopy, false);
            return Register(parent.OriginalOwner, ownedCopy, parent.DerivedShader, tint, parent, parent.Execution);
        }
        /// <summary>Finds only an actual direct or caller-copy receipt, never a same-Shader alias.</summary>
        public bool TryGetMapping(Material material, out NativeUrpMaterialMappingReceipt receipt)
        { CheckThread(); if (ReferenceEquals(material, null)) { receipt = null; return false; } return copies.TryGetValue(material, out receipt); }
        internal bool HasOriginalRecipe(Material material) => material && originals.ContainsKey(material);
        internal bool TryGetPropertyBlockInputs(Shader shader, out (int Id, string Name)[] inputs)
            => propertyBlockInputs.TryGetValue(shader, out inputs);
        private NativeUrpMaterialMappingReceipt Register(Original owner, Material copy, Shader shader, UrpMaterialFallbackTint tint, NativeUrpMaterialMappingReceipt parent, UrpMaterialFallbackExecution execution,
            Color sourceWrite = default)
        {
            var receipt = new NativeUrpMaterialMappingReceipt(this, owner, copy, shader, tint, parent, execution, sourceWrite);
            copies.Add(copy, receipt); issued.Add(copy); return receipt;
        }
        private void ConfigureRetainedStockColor(Original owner, Material copy)
        {
            var prepared = Prepared.Shaders.Single(value => value.State.Equals(owner.Prepared.State));
            if (prepared.Bindings == null || !prepared.Bindings.Complete || prepared.Bindings.DerivedPayloadSha256 != prepared.SerializedPayloadSha256)
                throw new NotSupportedException("Color-only mixed mapping needs complete compiled derivative metadata.");
            var expected = owner.Prepared.State.UsesOpaqueProgram
                ? new[] { "UniversalForward", "ShadowCaster", "DepthOnly" } : new[] { "SRPDefaultUnlit" };
            if (copy.shader.subshaderCount != 1 || copy.passCount != expected.Length || copy.shader.GetPassCountInSubshader(0) != expected.Length)
                throw new NotSupportedException("A color-only mapped derivative changed its complete native pass topology.");
            var names = Enumerable.Range(0, copy.passCount).Select(copy.GetPassName).ToArray();
            for (int pass = 0; pass < expected.Length; pass++)
                if (copy.shader.FindPassTagValue(0, pass, new ShaderTagId("LightMode")) != new ShaderTagId(expected[pass]))
                    throw new NotSupportedException("A color-only mapped derivative changed an authenticated pass role.");
            var color = new HashSet<string>(new[] { expected[0], names[0] }, StringComparer.Ordinal);
            for (int pass = 1; pass < expected.Length; pass++)
            {
                if (color.Contains(expected[pass]) || color.Contains(names[pass]))
                    throw new NotSupportedException("A mapped auxiliary selector aliases the retained color selector.");
                copy.SetShaderPassEnabled(expected[pass], false); copy.SetShaderPassEnabled(names[pass], false);
                if (copy.GetShaderPassEnabled(expected[pass]) || copy.GetShaderPassEnabled(names[pass]))
                    throw new NotSupportedException("A color-only mapped auxiliary pass remains enabled.");
            }
            if (!copy.GetShaderPassEnabled(expected[0]) || !copy.GetShaderPassEnabled(names[0]))
                throw new NotSupportedException("Color-only auxiliary exclusion disabled the mapped main pass.");
        }
        internal MixedFallbackMaterial PrepareMixedMaterial(Material material, bool requireCopy)
        {
            CheckAlive();
            if (!material) throw new NotSupportedException("A mixed slot requires a live non-null Material.");
            NativeUrpMaterialMappingReceipt mapping = null; Original original;
            if (copies.TryGetValue(material, out mapping))
            {
                mapping.ValidateAdmission(); original = mapping.OriginalOwner;
                if (requireCopy && mapping.Execution != UrpMaterialFallbackExecution.RetainedStockColor)
                    throw new NotSupportedException("A retained mixed slot requires a sealed color-only mapping; ordinary auxiliary passes are unqualified.");
            }
            else if (requireCopy || !originals.TryGetValue(material, out original))
                throw new NotSupportedException("A mixed slot requires its exact original or creation-boundary mapped receipt.");
            if (mapping == null) ValidateOriginal(original);
            var shader = shaders[original.Prepared.State.Key];
            var prepared = Prepared.Shaders.Single(value => value.State.Equals(original.Prepared.State));
            if (mapping != null && mapping.DerivedShader != shader || prepared.Bindings == null || !prepared.Bindings.Complete
                || prepared.Bindings.DerivedPayloadSha256 != prepared.SerializedPayloadSha256
                || !Prepared.CompanionMemberLineage.TryGetValue(prepared.StockSerializedFile, out var member) || member != prepared.SerializedFile)
                throw new NotSupportedException("Mixed URP requires a complete compiled binding inventory tied to the exact derivative and companion lineage. " + prepared.Bindings?.Failure);
            var tags = Enumerable.Range(0, shader.subshaderCount).SelectMany(sub => Enumerable.Range(0, shader.GetPassCountInSubshader(sub))
                .Select(pass => shader.FindPassTagValue(sub, pass, new ShaderTagId("LightMode")).name ?? ""));
            if (!new HashSet<string>(tags, StringComparer.Ordinal).SetEquals(prepared.Bindings.PassTags))
                throw new NotSupportedException("The native mixed fallback tags differ from their authenticated derivative.");
            return new MixedFallbackMaterial(this, original, shader, prepared, mapping);
        }
        internal void ValidateOriginal(Original owner, bool followColor = false)
        {
            CheckAlive();
            if (Source.Get(owner.Prepared.MaterialMemberId, owner.Prepared.MaterialPathId) != owner.Material
                || Source.Get(owner.Prepared.ShaderMemberId, owner.Prepared.Report.ShaderPathId) != owner.Shader
                || !Source.ShaderReports.TryGetValue(owner.Shader, out var report) || !ReferenceEquals(report, owner.Prepared.Report))
                throw new NotSupportedException("A mapped original owning getter/report lifetime changed.");
            owner.Snapshot.Validate(owner.Material, followColor);
        }
        internal void ValidateLive(Original owner, Shader shader)
        {
            CheckAlive();
            if (!owner.Material || owner.Material.shader != owner.Shader || !owner.Shader || !shader
                || owner.Prepared.Texture == UrpMaterialFallbackTexture.SourceTexture2D && !owner.Texture)
                throw new NotSupportedException("A mapped original/borrowed texture/private Shader native lifetime ended.");
        }
        internal void Remove(NativeUrpMaterialMappingReceipt receipt)
        {
            CheckThread();
            if (!copies.TryGetValue(receipt.Copy, out var current) || !ReferenceEquals(current, receipt))
                throw new InvalidOperationException("A mapped creation-boundary association was replaced or removed twice.");
            copies.Remove(receipt.Copy);
        }
        /// <summary>Completes borrowed ownership only after associations and caller-destroyed native copies are gone.</summary>
        /// <remarks>Returns false during ordinary Unity deferred destruction. This supplies no GPU fence; retained sibling fences remain separately required.</remarks>
        public bool TryDispose(out string reason)
        {
            CheckThread();
            if (disposed) { reason = null; return true; }
            if (copies.Count != 0) { reason = "Mapped Material associations are still retained."; return false; }
            if (issued.Any(material => material)) { reason = "A caller-owned mapped Material still exists natively."; return false; }
            nativeSourceBorrow?.Dispose(); nativeSourceBorrow = null;
            disposed = true; reason = null; return true;
        }
        /// <summary>Releases this borrowed binding after TryDispose's native retirement conditions are satisfied.</summary>
        public void Dispose()
        { if (!TryDispose(out var reason)) throw new InvalidOperationException(reason); }
        internal void CheckThread()
        { if (System.Threading.Thread.CurrentThread.ManagedThreadId != thread) throw new InvalidOperationException("Use native mapping receipts on their creating Unity thread."); }
        internal void CheckAlive()
        {
            CheckThread();
            if (disposed || !Companion) throw new ObjectDisposedException(nameof(LoadedUrpMaterialFallbackBundle));
            if (!Source.NativeObjectsAvailable)
                throw new NotSupportedException("The mapped graph source is closing; retire its mapped consumers before releasing their native objects.");
        }
        private static void CheckTint(UrpMaterialFallbackTint tint, bool allowSourceColor = false)
        {
            if (tint != UrpMaterialFallbackTint.Immutable && tint != UrpMaterialFallbackTint.CallerOwned
                && !(allowSourceColor && tint == UrpMaterialFallbackTint.FollowSourceColor))
                throw new ArgumentOutOfRangeException(nameof(tint));
        }
        private static void RequireProperty(Shader shader, string name, bool expected, ShaderPropertyType type)
        {
            var indices = Enumerable.Range(0, shader.GetPropertyCount()).Where(index => shader.GetPropertyName(index) == name).ToArray();
            if (indices.Length != (expected ? 1 : 0) || expected && (shader.GetPropertyType(indices[0]) != type
                || type == ShaderPropertyType.Texture && shader.GetPropertyTextureDimension(indices[0]) != TextureDimension.Tex2D))
                throw new NotSupportedException("A mapped native Shader property declaration differs from its typed recipe: " + name + ".");
        }
    }

    /// <summary>Distinct immutable authored color history and the actual typed native getter observed at binding.</summary>
    public sealed class NativeUrpMaterialFallbackColorReceipt
    {
        /// <summary>Unchanged authored recipe and report.</summary>
        public PreparedUrpMaterialFallbackMaterial Prepared { get; }
        /// <summary>The exact addressed original Material getter.</summary>
        public Material Original { get; }
        /// <summary>The exact original Shader getter/report owner.</summary>
        public Shader OriginalShader { get; }
        /// <summary>Actual finite Material.GetColor(_Color) from the original native snapshot, or null when the original has no Color declaration.</summary>
        public Color? NativeColor { get; }
        /// <summary>Actual finite Material.GetVector(_Color), preserved as source evidence and never interpreted as the replacement tint.</summary>
        public Vector4? NativeVector { get; }
        /// <summary>Captured typed native color, or the policy's explicit white for an absent/Vector tint.</summary>
        public Color MappingColor => NativeColor ?? Color.white;
        /// <summary>Round-trip decimal and exact IEEE-754 authored RGBA words for diagnostics.</summary>
        public string AuthoredDescription => UrpFallbackMaterialSnapshot.DescribeColor(new Color(Prepared.Color[0], Prepared.Color[1], Prepared.Color[2], Prepared.Color[3]));
        /// <summary>Exact native Color/Vector words or an absent-declaration marker, with an explicit neutral-tint decision for a Vector.</summary>
        public string NativeDescription => NativeColor.HasValue ? UrpFallbackMaterialSnapshot.DescribeColor(NativeColor.Value)
            : NativeVector.HasValue ? "Source _Color is Vector " + UrpFallbackMaterialSnapshot.DescribeVector(NativeVector.Value) + "; policy white."
            : "No typed source _Color; policy white.";
        /// <summary>Bit-exact comparison with the prepared tint words, separate from native getter provenance.</summary>
        public bool MatchesAuthored => UrpFallbackMaterialSnapshot.Same(MappingColor.r, Prepared.Color[0])
            && UrpFallbackMaterialSnapshot.Same(MappingColor.g, Prepared.Color[1])
            && UrpFallbackMaterialSnapshot.Same(MappingColor.b, Prepared.Color[2])
            && UrpFallbackMaterialSnapshot.Same(MappingColor.a, Prepared.Color[3]);
        internal NativeUrpMaterialFallbackColorReceipt(PreparedUrpMaterialFallbackMaterial prepared, Material original, Shader shader,
            Color? nativeColor, Vector4? nativeVector = null)
        { Prepared = prepared; Original = original; OriginalShader = shader; NativeColor = nativeColor; NativeVector = nativeVector; }
    }

    /// <summary>One actual private Material creation and its exact original/derived owner; no root admission is implied.</summary>
    public sealed class NativeUrpMaterialMappingReceipt : IDisposable
    {
        private readonly LoadedUrpMaterialFallbackBundle bundle;
        private readonly UrpFallbackMaterialSnapshot snapshot;
        private int users;
        private bool disposed;
        internal LoadedUrpMaterialFallbackBundle.Original OriginalOwner { get; }
        internal UrpMaterialFallbackExecution Execution { get; }
        /// <summary>Exact original cold Material recipe/report.</summary>
        public PreparedUrpMaterialFallbackMaterial Prepared => OriginalOwner.Prepared;
        /// <summary>Separate authored and actual native color receipt used at the source creation boundary.</summary>
        public NativeUrpMaterialFallbackColorReceipt SourceColor => OriginalOwner.Color;
        /// <summary>Exact borrowed source/companion owner of this mapping.</summary>
        public LoadedUrpMaterialFallbackBundle Owner => bundle;
        /// <summary>Actual original Shader returned by its source owning getter/report map.</summary>
        public Shader OriginalShader => OriginalOwner.Shader;
        /// <summary>Actual original Material getter texture, or null for the explicit neutral-white mapping.</summary>
        public Texture2D BorrowedBaseTexture => OriginalOwner.Texture;
        /// <summary>Actual addressed source Material, never a caller copy.</summary>
        public Material Original => OriginalOwner.Material;
        /// <summary>Actual private caller-owned replacement Material.</summary>
        public Material Copy { get; }
        /// <summary>Actual Shader loaded by the exact private companion address.</summary>
        public Shader DerivedShader { get; }
        /// <summary>Exact direct mapping receipt for a permitted one-hop caller color copy, or null.</summary>
        public NativeUrpMaterialMappingReceipt CreationParent { get; }
        /// <summary>Declared caller tint right; all other properties/selectors stay fixed.</summary>
        public UrpMaterialFallbackTint Tint { get; }
        /// <summary>Actual outstanding root/descriptor uses registered by the owning Core consumer.</summary>
        public int Users => users;
        /// <summary>True once the association is removed; caller-owned Copy destruction remains separate.</summary>
        public bool IsDisposed => disposed;
        private Color lastWrite;
        internal NativeUrpMaterialMappingReceipt(LoadedUrpMaterialFallbackBundle bundle, LoadedUrpMaterialFallbackBundle.Original original,
            Material copy, Shader shader, UrpMaterialFallbackTint tint, NativeUrpMaterialMappingReceipt parent, UrpMaterialFallbackExecution execution, Color sourceWrite)
        {
            this.bundle = bundle; OriginalOwner = original; Copy = copy; DerivedShader = shader; Tint = tint; CreationParent = parent; Execution = execution;
            if (!copy || copy == original.Material || copy.shader != shader) throw new ArgumentException("A mapped copy has another native Shader or aliases its source.");
            snapshot = new UrpFallbackMaterialSnapshot(copy);
            lastWrite = sourceWrite;
        }
        /// <summary>Checks the prepared source inputs and exact creation-boundary copy at admission.</summary>
        public void ValidateAdmission()
        {
            ValidateLive();
            bool follow = Tint == UrpMaterialFallbackTint.FollowSourceColor;
            bundle.ValidateOriginal(OriginalOwner, follow);
            if (follow && !UrpFallbackMaterialSnapshot.MatchesMappedColorReadback(snapshot.CapturedColor, Original.GetColor("_Color")))
                throw new NotSupportedException("A mapped tint did not receive its source Color update.");
        }
        /// <summary>After SetColor on the original, pass the same input on the owning Unity thread.
        /// Returns false for an ineligible, nonfinite or mismatched write. Does not modify the original.</summary>
        public bool TryUpdateSourceColor(Color value)
        {
            bundle.CheckThread();
            if (disposed) throw new ObjectDisposedException(nameof(NativeUrpMaterialMappingReceipt));
            if (Tint != UrpMaterialFallbackTint.FollowSourceColor || !UrpFallbackMaterialSnapshot.IsFinite(value)
                || !Prepared.AllowsAlpha(value.a)) return false;
            bundle.ValidateLive(OriginalOwner, DerivedShader);
            return snapshot.TryUpdateSourceColor(Original, Copy, value, ref lastWrite);
        }
        /// <summary>Checks dynamic native lifetimes and the mapped copy's selectors and properties.</summary>
        public void ValidateLive() => ValidateLiveWithOwner(null);
        internal void ValidateLiveWithOwner(NativeOwnerValidation owner)
        {
            bundle.CheckThread(); if (disposed) throw new ObjectDisposedException(nameof(NativeUrpMaterialMappingReceipt));
            if (owner == null) bundle.ValidateLive(OriginalOwner, DerivedShader); else owner.Validate();
            snapshot.Validate(Copy, Tint == UrpMaterialFallbackTint.CallerOwned);
        }

        internal void ValidateStockPropertyBlock(MaterialPropertyBlock block, List<Vector4> colorValues, Texture2D spriteTexture)
        {
            if (!spriteTexture && block.isEmpty) return;
            if (Execution != UrpMaterialFallbackExecution.Stock || !bundle.TryGetPropertyBlockInputs(DerivedShader, out var inputs))
                throw new NotSupportedException("A mapped renderer property block requires an authenticated stock fallback binding inventory.");
            bool needsSpriteTexture = spriteTexture;
            foreach (var (id, name) in inputs)
            {
                // SpriteRenderer owns the texture in its effective property block.
                // A missing override would leave the mapped white placeholder visible.
                if (needsSpriteTexture && name == "_MainTex" && block.HasTexture(id)
                    && block.GetTexture(id) == spriteTexture && !block.HasConstantBuffer(id) && !block.HasBuffer(id))
                { needsSpriteTexture = false; continue; }
                if (!block.HasProperty(id) && !block.HasConstantBuffer(id) && !block.HasBuffer(id)) continue;
                if (name == "_Color" && Prepared.SourceColorPropertyType == ShaderPropertyType.Color
                    && IsStockTintPropertyBlockValue(block, id, colorValues)) continue;
                throw new NotSupportedException("A mapped stock renderer property block overrides an unsupported fallback input: " + name + ".");
            }
            if (needsSpriteTexture)
                throw new NotSupportedException("The effective sprite property block lacks its live Sprite texture.");
        }

        internal static bool IsStockTintPropertyBlockValue(MaterialPropertyBlock block, int id, List<Vector4> colorValues)
        {
            if (!block.HasColor(id) || block.HasFloat(id) || block.HasInteger(id) || block.HasMatrix(id)
                || block.HasTexture(id) || block.HasConstantBuffer(id) || block.HasBuffer(id)) return false;
            colorValues.Clear(); block.GetVectorArray(id, colorValues);
            if (colorValues.Count != 1) return false;
            var color = colorValues[0];
            return Finite(color.x) && Finite(color.y) && Finite(color.z) && Finite(color.w);

            static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // Prepared per composite, shared only between callback boundaries within one synchronous guard call.
        internal sealed class NativeOwnerValidation
        {
            private readonly LoadedUrpMaterialFallbackBundle bundle;
            private readonly LoadedUrpMaterialFallbackBundle.Original original;
            private readonly Shader shader;
            private bool valid;
            private NotSupportedException failure;
            internal NativeOwnerValidation(NativeUrpMaterialMappingReceipt receipt)
            { bundle = receipt.bundle; original = receipt.OriginalOwner; shader = receipt.DerivedShader; }
            internal void Validate()
            {
                if (failure != null) throw failure;
                if (valid) return;
                try { bundle.ValidateLive(original, shader); valid = true; }
                catch (NotSupportedException error) { failure = error; throw; }
            }
            internal void Reset() { valid = false; failure = null; }
        }
        /// <summary>Retains one real complete-root or descriptor consumer, released only after its ordinary native use has stopped.</summary>
        /// <remarks>The caller's root guard must prove actual slots/descriptor identity and suppression; this counter does not substitute for that proof.</remarks>
        public IDisposable Retain()
        { ValidateAdmission(); return RetainUse(); }

        // The consumer installed this copy before registration. Even when admission fails,
        // keep the receipt until the quarantined slot has been restored or destroyed.
        internal IDisposable RetainInstalledPublication(out string hold)
        {
            CheckInstalledLifetime();
            hold = null;
            try { ValidateAdmission(); }
            catch (NotSupportedException error) { hold = error.Message; }
            return RetainUse();
        }

        // A suppressed installed slot needs its native lifetime even when a subsequent admission would hold it.
        internal IDisposable RetainInstalledLifetime()
        {
            CheckInstalledLifetime();
            return RetainUse();
        }

        private void CheckInstalledLifetime()
        {
            bundle.CheckAlive();
            if (disposed) throw new ObjectDisposedException(nameof(NativeUrpMaterialMappingReceipt));
        }

        private IDisposable RetainUse()
        { users = checked(users + 1); return new Use(this); }
        private sealed class Use : IDisposable
        {
            private NativeUrpMaterialMappingReceipt receipt;
            internal Use(NativeUrpMaterialMappingReceipt receipt) { this.receipt = receipt; }
            public void Dispose()
            {
                if (receipt == null) return; receipt.bundle.CheckThread();
                if (receipt.users <= 0) throw new InvalidOperationException("A mapped native use was released twice.");
                receipt.users--; receipt = null;
            }
        }
        /// <summary>Removes provenance only after every real consumer has drained; never destroys the caller-owned Copy.</summary>
        public void Dispose()
        {
            bundle.CheckThread(); if (disposed) return;
            if (users != 0) throw new InvalidOperationException("A mapped native Material still has actual root/descriptor consumers.");
            bundle.Remove(this); disposed = true;
        }
    }
}
