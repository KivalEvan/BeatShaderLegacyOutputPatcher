using System.Collections.Generic;

namespace ShaderConversion
{
    /// <summary>Explicit preparation policy for a caller-owned UnityFS bundle.</summary>
    public sealed class BundleUpdateOptions
    {
        /// <summary>Remove MonoScript/MonoBehaviour objects and repair their retained references. Default: false.</summary>
        /// <remarks>Script-driven behavior is removed, not recovered. Only returned bytes change.</remarks>
        public bool StripScripts { get; set; }

        /// <summary>Convert supported shaders. Enabled by default. Disable to keep every shader
        /// byte-identical when only updating serialized data for a compatible renderer.</summary>
        public bool ConvertShaders { get; set; } = true;

        /// <summary>Apply verified field migrations before publishing the bundle. Off by default.
        /// Only retained types with an embedded matching layout qualify. Currently covers legacy
        /// TextMeshPro font and sprite materials, compatible sprite glyph tables and wrapping mode.</summary>
        public bool UpgradeSerializedFields { get; set; }

        /// <summary>Shader policy and byte budgets, or null for strict conversion defaults. Copied when an update starts.</summary>
        /// <remarks>The input and decompressed-byte limits also apply to bundle preparation. When stripping,
        /// the decompressed limit must not exceed Int32.MaxValue minus 32 MiB and 4,096 bytes of archive overhead.
        /// No target-version relabeling occurs.</remarks>
        public BundleConversionOptions ShaderOptions { get; set; }

        /// <summary>Exact external-table paths mapped to caller-proven removed script object IDs, or null for local stripping only.</summary>
        /// <remarks>Used only when StripScripts is true. Values are copied before background work. No external files are discovered or read.</remarks>
        public IReadOnlyDictionary<string, ISet<long>> RemovedExternalScripts { get; set; }
    }

    /// <summary>The update stage that produced a diagnostic.</summary>
    public enum BundleUpdateStage
    {
        /// <summary>Input byte-budget validation before preparation.</summary>
        Input,
        /// <summary>Removal of scripts and repair of retained references.</summary>
        ScriptStripping,
        /// <summary>Existing compiled-shader conversion and preservation checks.</summary>
        ShaderConversion,
        /// <summary>Bundle validation and field upgrades when shader conversion is disabled.</summary>
        BundlePreparation
    }

    /// <summary>A stage-qualified bundle update rejection or partial-conversion diagnostic.</summary>
    public sealed class BundleUpdateDiagnostic
    {
        internal BundleUpdateDiagnostic(BundleUpdateStage stage, string code, string message,
            string serializedFile = null, long? shaderPathId = null, IReadOnlyList<ShaderRuleAttempt> ruleAttempts = null)
        {
            Stage = stage; Code = code; Message = message;
            SerializedFile = serializedFile; ShaderPathId = shaderPathId;
            RuleAttempts = ruleAttempts ?? System.Array.Empty<ShaderRuleAttempt>();
        }

        /// <summary>The stage that reported the issue.</summary>
        public BundleUpdateStage Stage { get; }
        /// <summary>Machine-readable rejection category, retaining existing conversion codes.</summary>
        public string Code { get; }
        /// <summary>The rejected structure or failed check.</summary>
        public string Message { get; }
        /// <summary>Serialized member identity when available; otherwise null.</summary>
        public string SerializedFile { get; }
        /// <summary>Original Shader object identity for a shader diagnostic; otherwise null.</summary>
        public long? ShaderPathId { get; }
        /// <summary>Rejected conversion routes, preserving their original order and nested attempts.</summary>
        public IReadOnlyList<ShaderRuleAttempt> RuleAttempts { get; }
    }

    /// <summary>Atomic bundle preparation and shader conversion result; output does not establish runtime readiness.</summary>
    public sealed class BundleUpdateResult
    {
        internal BundleUpdateResult(byte[] bytes, string sourceHash, string outputHash,
            BundleScriptStripper.Report stripping, BundleConversionResult conversion,
            IReadOnlyList<BundleUpdateDiagnostic> diagnostics, int remappedFields = 0)
        {
            BundleBytes = bytes; SourceSha256 = sourceHash; OutputSha256 = outputHash;
            ScriptStripping = stripping; ShaderConversion = conversion; Diagnostics = diagnostics;
            RemappedSerializedFields = remappedFields;
        }

        /// <summary>True when all requested stages passed without partial shader output.</summary>
        public bool Success => HasOutput && !IsPartial;
        /// <summary>True when final caller-owned bytes exist. Failed later stages never release earlier prepared bytes.</summary>
        public bool HasOutput => BundleBytes != null;
        /// <summary>True only for an explicitly requested partial shader conversion.</summary>
        public bool IsPartial => HasOutput && ShaderConversion?.IsPartial == true;
        /// <summary>Number of serialized field definitions renamed in the verified output, independent of instance count.</summary>
        public int RemappedSerializedFields { get; }
        /// <summary>Final caller-owned UnityFS bytes, or null on rejection.</summary>
        public byte[] BundleBytes { get; }
        /// <summary>SHA-256 of the original input, before any requested preparation.</summary>
        public string SourceSha256 { get; }
        /// <summary>SHA-256 of final output, or null on rejection.</summary>
        public string OutputSha256 { get; }
        /// <summary>Script-removal evidence, or null when not requested or stripping failed. A report alone is not released output.</summary>
        public BundleScriptStripper.Report ScriptStripping { get; }
        /// <summary>Shader-stage evidence and runtime obligations, or null when disabled or an earlier stage failed.</summary>
        /// <remarks>Its SourceSha256 identifies the prepared input. A shader-free bundle can still receive field upgrades.</remarks>
        public BundleConversionResult ShaderConversion { get; }
        /// <summary>Original-input Animator transform proof, or null when shader conversion is disabled or scripts were stripped.</summary>
        public AnimatorTransformProof AnimatorTransformProof => ScriptStripping == null ? ShaderConversion?.AnimatorTransformProof : null;
        /// <summary>Stage-qualified diagnostics. Runtime services remain separate from these structural update results.</summary>
        public IReadOnlyList<BundleUpdateDiagnostic> Diagnostics { get; }
    }
}
