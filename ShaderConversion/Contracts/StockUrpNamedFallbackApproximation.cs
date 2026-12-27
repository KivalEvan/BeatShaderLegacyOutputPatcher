namespace ShaderConversion
{
    /// <summary>The explicitly simplified behavior supplied by the separate URP 17.3 fallback pack.</summary>
    public enum StockUrpNamedFallbackKind
    {
        /// <summary>Opaque lit base-color approximation with ShadowCaster and DepthOnly backups; no original toon model is recovered.</summary>
        SimpleLitOpaque,
        /// <summary>Straight-alpha Unlit color without shadow or depth-only backups.</summary>
        UnlitTransparent,
        /// <summary>Opaque constant-magenta diagnostic color.</summary>
        ErrorDiagnostic
    }

    /// <summary>An explicit stock fallback replacement contract, separate from the retained main shader.</summary>
    /// <remarks>The replacement pack uses the retained literal names, but names do not establish native object identity.
    /// The consumer must load the actual compiled pack and establish owner linkage before selection or inherited-pass execution.
    /// This descriptor is neither an original-source certificate nor a runtime admission capability.</remarks>
    public sealed class StockUrpNamedFallbackApproximation
    {
        private StockUrpNamedFallbackApproximation(string name, StockUrpNamedFallbackKind kind)
        { ShaderName = name; Kind = kind; }
        /// <summary>Declared name in the separately compiled replacement pack; never sufficient to identify a loaded object.</summary>
        public string ShaderName { get; }
        /// <summary>Newly specified fallback behavior, which may differ from the unavailable original.</summary>
        public StockUrpNamedFallbackKind Kind { get; }
        /// <summary>URP package version targeted by the separately compiled replacement pack.</summary>
        public string PipelineVersion => "17.3.0";
        /// <summary>SHA-256 of the supplied Windows Direct3D11 pack; verify the exact archive before loading.</summary>
        public string CompiledPackSha256 => "4bb87e103efa27e747258e93f6880f79757c66b29a495c6205c540c2022ebc7a";
        /// <summary>Exact load address inside that pack. The retrieved native object still needs an independently established owner association.</summary>
        public string AssetAddress => Kind == StockUrpNamedFallbackKind.SimpleLitOpaque ? "fallback/toon-basic"
            : Kind == StockUrpNamedFallbackKind.UnlitTransparent ? "fallback/transparent" : "fallback/error";

        /// <summary>Common legacy base-texture property sampled by color backups; null for the diagnostic.</summary>
        public string BaseTextureProperty => Kind == StockUrpNamedFallbackKind.ErrorDiagnostic ? null : "_MainTex";
        /// <summary>Common legacy tint sampled by color backups; null for the diagnostic. Other custom tint properties are not inferred.</summary>
        public string BaseColorProperty => Kind == StockUrpNamedFallbackKind.ErrorDiagnostic ? null : "_Color";
        /// <summary>True only for the opaque lit base-color approximation. The original main passes remain untouched.</summary>
        public bool SuppliesShadowCaster => Kind == StockUrpNamedFallbackKind.SimpleLitOpaque;
        /// <summary>True only for the opaque lit base-color approximation.</summary>
        public bool SuppliesDepthOnly => Kind == StockUrpNamedFallbackKind.SimpleLitOpaque;
        /// <summary>Always false. The pack implements an approximation, not the unavailable original source.</summary>
        public bool OriginalSourceRecovered => false;
        /// <summary>Always false. Native linkage and scheduling are separate obligations.</summary>
        public bool RuntimeAdmissionAllowed => false;

        /// <summary>Returns an explicit compiled-pack descriptor by replacement behavior; no authored Shader name is selected.</summary>
        public static StockUrpNamedFallbackApproximation ForKind(StockUrpNamedFallbackKind kind)
        {
            switch (kind)
            {
                case StockUrpNamedFallbackKind.SimpleLitOpaque: return new StockUrpNamedFallbackApproximation("Toon/Basic", kind);
                case StockUrpNamedFallbackKind.UnlitTransparent: return new StockUrpNamedFallbackApproximation("Transparent", kind);
                case StockUrpNamedFallbackKind.ErrorDiagnostic: return new StockUrpNamedFallbackApproximation("Hidden/Shader Graph/FallbackError", kind);
                default: throw new System.ArgumentOutOfRangeException(nameof(kind));
            }
        }

        internal static StockUrpNamedFallbackApproximation Select(string name)
        {
            switch (name)
            {
                case "Toon/Basic": return new StockUrpNamedFallbackApproximation(name, StockUrpNamedFallbackKind.SimpleLitOpaque);
                case "Transparent": return new StockUrpNamedFallbackApproximation(name, StockUrpNamedFallbackKind.UnlitTransparent);
                case "Hidden/Shader Graph/FallbackError": return new StockUrpNamedFallbackApproximation(name, StockUrpNamedFallbackKind.ErrorDiagnostic);
                default: return null;
            }
        }
    }
}
