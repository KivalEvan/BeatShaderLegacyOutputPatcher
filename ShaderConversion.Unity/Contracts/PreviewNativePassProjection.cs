using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewSourcePass
    {
        internal int Type;
        internal string Name, LightMode;
        internal bool UntaggedLighting;
        internal bool EditorOnlyOrdinary => Type == 0 && (Same(LightMode, "Meta")
            || Same(LightMode, "SceneSelectionPass") && Same(Name, "SceneSelectionPass")
            || Same(LightMode, "Picking") && Same(Name, "ScenePickingPass"));
        private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal PreviewSourcePass[][] NativePassLayouts;
        internal bool IsSoleUntaggedPrimaryPass => LightMode.Length == 0 && PrimaryPassCount == 1 && PassIndex == 0;

        // Capture readers apply their already-proved source-to-derivative removal before native pass filtering.
        private static PreviewSourcePass[][] ReadNativePassLayouts(AssetTypeValueField tree, Func<int, int, bool> include = null)
        {
            return Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Select((subshader, subIndex) =>
                Items(subshader, "m_Passes").Where((pass, passIndex) => include == null || include(subIndex, passIndex)).Select(pass =>
                {
                    var state = Get(pass, "m_State");
                    var modes = Items(Get(state, "m_Tags"), "tags")
                        .Where(tag => Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase))
                        .Select(tag => Get(tag, "second").AsString).ToArray();
                    return new PreviewSourcePass { Type = Number(pass, "m_Type"), Name = Get(state, "m_Name").AsString,
                        UntaggedLighting = modes.Length == 0 && state.Children.Any(field => field.FieldName == "lighting" && field.AsBool),
                        LightMode = modes.Length == 0 ? "" : modes.Length == 1 ? modes[0] : null };
                }).ToArray()).ToArray();
        }
    }

    // One borrowed native Shader and one exact report contract. A typed projection preserves ordered roles
    // and may omit known editor passes; its complete active sequence must identify only the primary subshader.
    internal sealed class PreviewNativePassProjection : IDisposable
    {
        private static readonly Lazy<ShaderTagId> NativeLightModeTag = new Lazy<ShaderTagId>(() => new ShaderTagId("LightMode"));
        private static ShaderTagId LightModeTag => NativeLightModeTag.Value;
        private readonly Shader shader;
        private readonly ShaderTagId sourceLightModeTag;
        private readonly ShaderTagId[] sourcePassModeTags;
        private readonly string[][] nativeModes;
        private readonly string[] activeModes;
        private readonly PreviewMonoShaderContract contract;
        private readonly int[][] mapping;
        private readonly bool sequenceSelected;
        private readonly NativeAuthoredCameraProfile manualCamera;
        private bool manualConfigured;
        private bool singlePreparedMono;
        private Material identityProbe;
        private Material actualMaterial;
        private readonly int passIndex;
        private bool disposed;
        internal bool IsReleased => !identityProbe;
        internal int PreparedPassIndex
            => !disposed && shader && manualConfigured ? passIndex
                : throw new NotSupportedException("The prepared primary pass is no longer live.");
        internal int SubmissionPassIndex(bool requiresStructuralValidation)
        {
            if (!requiresStructuralValidation && manualConfigured && manualCamera != null
                && contract.ConsumerSubshaderOwnership == null && contract.SubshaderIdentity == null)
            {
                ValidateManualPrimary(admitted: true);
                return passIndex;
            }
            if (requiresStructuralValidation || !singlePreparedMono) return PassIndex;
            if (disposed || !shader || !shader.isSupported || !identityProbe || identityProbe.shader != shader
                || !actualMaterial || actualMaterial.shader != shader || shader.subshaderCount != 1 || shader.passCount != activeModes.Length)
                throw new NotSupportedException("The admitted mono pass lost its live private Shader or Material.");
            return passIndex;
        }

        internal int PassIndex
        {
            get
            {
                contract.ConsumerSubshaderOwnership?.ValidateShader(shader, contract.Report);
                if (contract.SubshaderIdentity != null) ValidateIdentity(identityProbe, actualMaterial, shader, contract.SubshaderIdentity);
                if (manualCamera != null) ValidateManualPrimary();
                return passIndex;
            }
        }
        internal bool HasEditorOmissions { get; }
        internal int NativePrimaryPassCount => nativeModes[0].Length;
        internal int NativeSubshaderCount => nativeModes.Length;

        // URP assigns this selection tag to an authored pass with no LightMode tag.
        internal static string RendererListMode(string lightMode)
            => string.IsNullOrEmpty(lightMode) ? "SRPDefaultUnlit" : lightMode;

        private PreviewNativePassProjection(Shader shader, PreviewMonoShaderContract contract, string[][] modes, string[] active,
            int[][] mapping, bool sequenceSelected, ShaderTagId? modeTag = null, ShaderTagId[] sourcePassModeTags = null)
        {
            this.shader = shader; this.contract = contract; nativeModes = modes; activeModes = active;
            sourceLightModeTag = modeTag ?? (contract.NativeAuthoredCamera == null ? LightModeTag
                : new ShaderTagId(contract.NativeAuthoredCamera.SubmissionLightModeTagName));
            this.sourcePassModeTags = sourcePassModeTags;
            this.mapping = mapping; this.sequenceSelected = sequenceSelected;
            HasEditorOmissions = mapping.Any(sub => sub.Any(pass => pass < 0)); passIndex = mapping[0][contract.PassIndex];
            manualCamera = contract.NativeAuthoredCamera?.ManualPrimarySelection == null ? null : contract.NativeAuthoredCamera;
        }

        // Preliminary mapping allocates no native objects. An identity-tagged candidate
        // cannot expose its submission pass or validate until an acquired binding owns its probe.
        internal static PreviewNativePassProjection CreateMetadata(Shader shader, PreviewMonoShaderContract contract)
        {
            if (contract.NativeAuthoredCamera != null)
                shader = contract.NativeAuthoredCamera.SubmissionShader;
            if (contract.CurrentUrpForward != null)
            {
                contract.CurrentUrpForward.Validate(contract,null);
                shader = contract.CurrentUrpForward.PrivateShader;
            }
            if (contract.ParticleRole != null)
            {
                if (!contract.ParticleRoleShader || contract.ParticleRoleShader.name != contract.ParticleRole.NativeShaderName)
                    throw new NotSupportedException("The native particle role lost its exact private Shader getter.");
                shader = contract.ParticleRoleShader;
            }
            if (contract.PreparedNamedCaptureSlot != null)
            {
                contract.PreparedNamedCaptureSlot.ValidateSource();
                shader = contract.NativeStaticRoleShader;
            }
            if (contract.PreparedMonoCaptureSlot != null)
            {
                if (!contract.PreparedMonoCaptureSlot.Supports(contract))
                    throw new NotSupportedException("Retained-MONO capture pass selection needs its exact static slot authority.");
                contract.PreparedMonoCaptureSlot.ValidateSource();
                shader = contract.PreparedMonoCaptureSlot.MonoShader;
            }
            if (contract.NativeVariantSelection != null)
            {
                if (contract.NativeScheduling != null || contract.SubshaderIdentity != null || (contract.Capture != null) != contract.NativeVariantSelection.IsCapture
                    || !contract.NativeVariantShader || !contract.NativeVariantSourceShader
                    || shader != contract.NativeVariantSourceShader && shader != contract.NativeVariantShader
                    || !contract.NativeVariantSelection.CameraPassIndices.Contains(contract.Capture?.SourceOrdinaryPass ?? contract.PassIndex)
                    || contract.NativeVariantShader.name != contract.NativeVariantSelection.NativeShaderName)
                    throw new NotSupportedException("The native variant Shader differs from its exact source and camera-pass receipt.");
                shader = contract.NativeVariantShader;
            }
            if (contract.NativeScheduling != null)
            {
                if (!contract.IsSoleUntaggedPrimaryPass || !contract.NativeSchedulingShader || !contract.NativeSchedulingSourceShader
                    || shader != contract.NativeSchedulingSourceShader && shader != contract.NativeSchedulingShader
                    || contract.NativeSchedulingShader.name != contract.NativeScheduling.NativeShaderName)
                    throw new NotSupportedException("The private native scheduling Shader identity differs from its exact source receipt.");
                shader = contract.NativeSchedulingShader;
            }
            if (contract.NativeDepthProperty != null)
            {
                if (!(contract.NativeDepthProperty.CurrentMonoLineDepth
                        ? contract.CurrentMonoLineDepth?.Owns(contract) == true && PreviewMonoShaderContract.CanExposeCurrentMonoLineDepth(contract)
                        : PreviewMonoShaderContract.CanExposeNativeCurrentArrayDepth(contract))
                    || !contract.NativeDepthPropertyShader || !contract.NativeDepthPropertySourceShader
                    || shader != contract.NativeDepthPropertySourceShader && shader != contract.NativeDepthPropertyShader
                    || contract.PassIndex != contract.NativeDepthProperty.CameraPassIndex
                    || contract.NativeDepthPropertyShader.name != contract.NativeDepthProperty.NativeShaderName)
                    throw new NotSupportedException("The native depth-property Shader differs from its exact source/pass receipt.");
                shader = contract.NativeDepthPropertyShader;
            }
            if (contract.VertexBloomProperty != null)
            {
                if (!PreviewMonoShaderContract.CanExposeVertexBloomProperty(contract)
                    || !contract.VertexBloomPropertyShader || !contract.VertexBloomPropertySourceShader
                    || shader != contract.VertexBloomPropertySourceShader && shader != contract.VertexBloomPropertyShader
                    || contract.PassIndex != contract.VertexBloomProperty.CameraPassIndex
                    || contract.VertexBloomPropertyShader.name != contract.VertexBloomProperty.NativeShaderName)
                    throw new NotSupportedException("The private bloom declaration differs from its exact source/pass receipt.");
                shader = contract.VertexBloomPropertyShader;
            }
            if (contract.NamedGlobalTextureProperty != null)
            {
                if (!(contract.NamedGlobalTextureProperty.IsOptionalAudio
                        ? PreviewMonoShaderContract.CanExposeOptionalAudioTextureProperty(contract)
                        : PreviewMonoShaderContract.CanExposeNamedGlobalTextureProperty(contract))
                    || !contract.NamedGlobalTexturePropertyShader || !contract.NamedGlobalTexturePropertySourceShader
                    || shader != contract.NamedGlobalTexturePropertySourceShader && shader != contract.NamedGlobalTexturePropertyShader
                    || contract.PassIndex != contract.NamedGlobalTextureProperty.CameraPassIndex
                    || contract.NamedGlobalTexturePropertyShader.name != contract.NamedGlobalTextureProperty.NativeShaderName)
                    throw new NotSupportedException("The private named-global declaration differs from its exact source/pass receipt.");
                shader = contract.NamedGlobalTexturePropertyShader;
            }
            if (contract.SharedViewport0 != null)
            {
                if (!PreviewMonoShaderContract.CanUseSharedViewport0(contract) || !contract.SharedViewport0Shader
                    || shader != contract.SharedViewport0SourceShader && shader != contract.SharedViewport0Shader
                    || contract.SharedViewport0Shader.name != contract.SharedViewport0.NativeShaderName)
                    throw new NotSupportedException("Shared viewport0 differs from its exact source/private Shader receipt.");
                shader = contract.SharedViewport0Shader;
            }
            var modeTag = contract.NativeAuthoredCamera == null ? LightModeTag
                : new ShaderTagId(contract.NativeAuthoredCamera.SubmissionLightModeTagName);
            ReadModes(shader, modeTag, out var modes, out var active);
            var manual = contract.NativeAuthoredCamera?.ManualPrimarySelection == null ? null : contract.NativeAuthoredCamera;
            bool identityCandidate = contract.SubshaderIdentity != null || manual != null;
            if (contract.SubshaderIdentity != null)
            {
                if (shader != contract.SubshaderIdentityShader)
                    throw new NotSupportedException("The identity-tagged native Shader differs from its exact report association.");
                contract.SubshaderIdentity.ValidateTags(shader);
            }
            manual?.ValidateManualPrimary(shader);
            if (!TryResolve(contract, modes, active, shader.isSupported, out var mapping, out bool sequenceSelected, out var reason, identityCandidate))
                throw new NotSupportedException("Native primary/active Shader layout differs from the exact converted metadata: Shader '" + shader.name
                    + "' (instance " + shader.GetInstanceID() + "), report '" + contract.Report.SerializedFile + "' ShaderPathID " + contract.Report.ShaderPathId
                    + "; expected authored subshader passes=[" + string.Join(",", contract.AuthoredSubshaderPassCounts) + "], primary passes=" + contract.PrimaryPassCount
                    + " (types=" + string.Join(",", contract.SerializedPassTypes) + "), viewer pass=" + contract.PassIndex + " LightMode='" + contract.LightMode
                    + "', authored fallback='" + contract.AuthoredFallback + "'; actual subshader passes=[" + string.Join(",", modes.Select(sub => sub.Length))
                    + "], active passes=" + active.Length + "; native LightModes=[" + string.Join(",", modes.Select(DescribeModes))
                    + "], active LightModes=" + DescribeModes(active) + ". " + reason
                    + " Alternate authored and appended fallback subshaders are never scheduled by controlled preview.");
            return new PreviewNativePassProjection(shader, contract, modes, active, mapping, sequenceSelected);
        }

        // Exact source/private Shader qualification before a Material profile can be admitted.
        // This route never substitutes a submission Shader or permits ambiguous primary sequences.
        internal static PreviewNativePassProjection CreateStrictPrimaryMetadata(Shader shader,
            PreviewMonoShaderContract contract, ShaderTagId modeTag)
        {
            ReadModes(shader, modeTag, out var modes, out var active);
            if (!TryResolve(contract, modes, active, shader.isSupported, out var mapping, out bool selected, out var reason)
                || mapping.Length != 1 || mapping[0].Length != 1 || mapping[0][0] != 0)
                throw new NotSupportedException("Strict original-SPI primary selection failed for Shader '" + shader.name
                    + "': native LightModes=[" + string.Join(",", modes.Select(DescribeModes))
                    + "], active LightModes=" + DescribeModes(active) + ". " + reason);
            return new PreviewNativePassProjection(shader, contract, modes, active, mapping, selected, modeTag);
        }

        // Original roles stay in exact native ordinal order. Only the independently
        // replayed color role maps to execution0.
        internal static PreviewNativePassProjection CreateStrictOriginalSpiSourceMetadata(Shader shader,
            PreviewMonoShaderContract contract, OriginalSpiStaticCameraArtifact artifact)
        {
            if (artifact.OmittedPasses.Count == 0)
                return CreateStrictPrimaryMetadata(shader, contract, new ShaderTagId(artifact.Proof.SourceLightModeTagName));
            int sourcePass = artifact.Proof.SourcePassIndex, count = artifact.Proof.SourcePassCount;
            var tags = new ShaderTagId[count];
            tags[sourcePass] = new ShaderTagId(artifact.Proof.SourceLightModeTagName);
            foreach (var omitted in artifact.OmittedPasses)
                tags[omitted.SourcePassIndex] = new ShaderTagId(omitted.LightModeTagName);
            ReadModes(shader, LightModeTag, out var modes, out var active, tags);
            bool supported = shader.isSupported && ReferenceEquals(contract.NativeCameraExecutionArtifact, artifact)
                && ReferenceEquals(contract.Report, artifact.Report) && contract.PassIndex == 0
                && modes.Length >= 1 && (modes.Length == 1 || contract.AuthoredFallback.Length != 0
                    && !contract.AuthoredFallback.Equals("False", StringComparison.OrdinalIgnoreCase))
                && modes[0].Length == count && active.Length == count
                && Same(modes[0][sourcePass], artifact.Proof.SourceLightMode)
                && Same(active[sourcePass], artifact.Proof.SourceLightMode)
                && artifact.OmittedPasses.All(omitted => Same(modes[0][omitted.SourcePassIndex], omitted.LightMode)
                    && Same(active[omitted.SourcePassIndex], omitted.LightMode));
            string reason = "The native source must retain every recorded pass ordinal and its exact LightMode.";
            if (!supported || !QualifyActivePrimary(modes, active, false, out reason))
                throw new NotSupportedException("Strict original-SPI source pass selection failed for Shader '" + shader.name
                    + "': native LightModes=[" + string.Join(",", modes.Select(DescribeModes))
                    + "], active LightModes=" + DescribeModes(active) + ". " + reason);
            return new PreviewNativePassProjection(shader, contract, modes, active, new[] { new[] { sourcePass } }, true,
                LightModeTag, tags);
        }

        private static void ReadModes(Shader shader, ShaderTagId modeTag, out string[][] modes, out string[] active,
            ShaderTagId[] passTags = null)
        {
            modes = new string[shader.subshaderCount][];
            for (int sub = 0; sub < modes.Length; sub++)
            {
                modes[sub] = new string[shader.GetPassCountInSubshader(sub)];
                for (int pass = 0; pass < modes[sub].Length; pass++)
                    modes[sub][pass] = Mode(shader, sub, pass, passTags != null && pass < passTags.Length ? passTags[pass] : modeTag);
            }
            active = new string[shader.passCount];
            for (int pass = 0; pass < active.Length; pass++)
                active[pass] = shader.FindPassTagValue(pass, passTags != null && pass < passTags.Length ? passTags[pass] : modeTag).name ?? "";
        }

        // Call only after this projection is stored by its acquired binding. Initialization
        // failures remain visible to that binding's retirement and deferred release gate.
        internal void InitializeIdentity(Material material)
        {
            if (contract.SubshaderIdentity == null && manualCamera == null) return;
            if (disposed || !ReferenceEquals(identityProbe, null))
                throw new InvalidOperationException("A SubShader identity projection can initialize only once before retirement.");
            if (!material || material.shader != shader) throw new ArgumentException("The exact submission Material is required.", nameof(material));
            actualMaterial = material;
            identityProbe = new Material(shader);
            identityProbe.name = "Controlled SubShader identity probe";
            identityProbe.hideFlags = HideFlags.HideAndDontSave;
            Validate();
            // Only a privately owned, single-SubShader companion has no alternate
            // identity to select after admission. Material.GetTag allocates on Mono.
            var role = contract.NativeAuthoredCamera?.MonoCameraRole ?? contract.CurrentUrpForward?.MonoCameraRole
                ?? contract.PreparedMonoCaptureSlot?.Role;
            singlePreparedMono = nativeModes.Length == 1 && role != null && role.MonoShader == shader
                && ReferenceEquals(contract.SubshaderIdentity, role.Artifact.SubshaderIdentity)
                && manualCamera == null && contract.ConsumerSubshaderOwnership == null;
        }

        internal void CompleteManualPreparation()
        {
            if (manualCamera == null) return;
            manualConfigured = true; Validate();
        }

        private void ValidateManualPrimary(bool admitted = false)
        {
            if (disposed || !ReferenceEquals(manualCamera, contract.NativeAuthoredCamera) || passIndex != 0)
                throw new NotSupportedException("Manual primary execution lost its exact prepared camera role or explicit pass0 mapping.");
            manualCamera.ValidateManualPrimary(shader, actualMaterial, identityProbe, manualConfigured, admitted);
        }

        private static void ValidateIdentity(Material probe, Material material, Shader shader, PreviewSubshaderIdentityReceipt receipt)
        {
            if (!probe || probe.shader != shader)
                throw new NotSupportedException("The private SubShader identity probe lost its exact native Shader.");
            string observed = probe.GetTag(receipt.TagName, false, "");
            if (observed != receipt.Values[0])
                throw new NotSupportedException("The native SubShader identity witness does not select the authored primary; observed tag='" + observed
                    + "', required primary='" + receipt.Values[0] + "'. Alternate and fallback inputs remain unsupported.");
            if (!ReferenceEquals(material, null) && (!material || material.shader != shader || material.GetTag(receipt.TagName, false, "") != receipt.Values[0]))
                throw new NotSupportedException("The actual submission Material does not select the witnessed authored primary SubShader.");
        }

        public void Dispose()
        {
            if (disposed) return; disposed = true;
            if (identityProbe) UnityEngine.Object.Destroy(identityProbe);
        }

        // Pure metadata qualification also used by disposable checks; native identity remains the caller's obligation.
        // Sequence selection is independent of whether any editor passes were omitted.
        internal static bool TryResolve(PreviewMonoShaderContract contract, string[][] native, string[] active, bool supported,
            out int[][] mapping, out bool sequenceSelected, out string reason, bool permitIdentityAmbiguity = false)
        {
            mapping = null; sequenceSelected = false; reason = "The exact native layout is unavailable.";
            int authored = contract.AuthoredSubshaderPassCounts.Length;
            var roleTags = contract.ParticleRole != null || contract.PreparedNamedCaptureSlot != null || contract.PreparedMonoCaptureSlot != null
                ? contract.NativeStaticRoleTags : null;
            if (roleTags != null && (native.Length == 0 || !MatchesRoleLayout(contract, roleTags, native[0]) || !SameSequence(native[0], active)))
            { reason = "The native primary and active passes must retain their exact private role tags and any witnessed shadow pass."; return false; }
            if (!supported || authored == 0 || native.Length < authored || native.Length != authored && contract.AuthoredFallback.Length == 0
                || native.Length == 0 || contract.PassIndex < 0) return false;
            int primary = native[0].Length;
            bool originalCounts = true, originalSelection = authored == 1;
            for (int sub = 0; sub < authored; sub++) originalCounts &= native[sub].Length == contract.AuthoredSubshaderPassCounts[sub];
            if (authored != 1)
            {
                originalSelection = true;
                for (int sub = 1; sub < native.Length; sub++) originalSelection &= native[sub].Length != primary;
            }
            // Exact counts retain the one-to-one mapping, but do not identify the active SubShader.
            if (originalCounts && originalSelection && primary == contract.PrimaryPassCount && active.Length == contract.PrimaryPassCount
                && contract.PassIndex < primary && Same(native[0][contract.PassIndex], contract.NativeLightMode) && Same(active[contract.PassIndex], contract.NativeLightMode))
            {
                mapping = new int[authored][];
                for (int sub = 0; sub < authored; sub++) mapping[sub] = Enumerable.Range(0, contract.AuthoredSubshaderPassCounts[sub]).ToArray();
                sequenceSelected = QualifyActivePrimary(native, active, permitIdentityAmbiguity, out reason);
                return sequenceSelected;
            }
            var source = contract.NativePassLayouts;
            if (roleTags != null && source != null)
                source = source.Select((sub, index) => sub.Select((pass, at) => index == 0 && at < roleTags.Count
                    ? new PreviewSourcePass { Type = pass.Type, Name = pass.Name, LightMode = roleTags[at] } : pass).ToArray()).ToArray();
            if (contract.NativeScheduling != null && source != null)
                source = source.Select((sub, index) => sub.Select((pass, at) => index == 0 && at == contract.PassIndex
                    ? new PreviewSourcePass { Type = pass.Type, Name = pass.Name, LightMode = contract.NativeLightMode } : pass).ToArray()).ToArray();
            if (source == null || source.Length != authored || source[0].Length != contract.PrimaryPassCount
                || contract.PassIndex >= source[0].Length || !Same(source[0][contract.PassIndex].LightMode, contract.NativeLightMode))
            { reason = "Native pass projection has no exact typed source layout for the selected viewer."; return false; }
            mapping = new int[authored][];
            for (int sub = 0; sub < authored; sub++)
            {
                if (source[sub].Length != contract.AuthoredSubshaderPassCounts[sub]
                    || !TryMap(source[sub], native[sub], out mapping[sub], out reason)) return false;
            }
            if (mapping[0][contract.PassIndex] < 0)
            { reason = "The typed native pass mapping omits the selected viewer."; return false; }
            sequenceSelected = QualifyActivePrimary(native, active, permitIdentityAmbiguity, out reason);
            return sequenceSelected;
        }

        // A named camera derivative may retain one verified ShadowCaster. It is never a scheduled camera role.
        private static bool MatchesRoleLayout(PreviewMonoShaderContract contract, IReadOnlyList<string> tags, string[] primary)
        {
            if (contract.PreparedNamedCaptureSlot != null && contract.Capture?.ShadowPassSha256 != null)
            {
                var source = contract.NativePassLayouts;
                if (tags.Count != 1 || contract.PassIndex != 0 || primary.Length != 2
                    || source == null || source.Length == 0 || source[0].Length != 2 || source[0][1].Type != 0
                    || !Same(source[0][1].LightMode, "ShadowCaster") || !Same(primary[1], source[0][1].LightMode)) return false;
            }
            else if (primary.Length != tags.Count) return false;
            for (int index = 0; index < tags.Count; index++) if (!Same(primary[index], tags[index])) return false;
            return true;
        }

        private static bool QualifyActivePrimary(string[][] native, string[] active, bool permitIdentityAmbiguity, out string reason)
        {
            if (!SameSequence(native[0], active))
            { reason = "The active native passes do not identify the projected primary subshader."; return false; }
            for (int sub = 1; sub < native.Length; sub++)
                if (!permitIdentityAmbiguity && SameSequence(native[sub], active))
                { reason = "Projected primary selection is ambiguous with another authored or fallback subshader."; return false; }
            reason = null; return true;
        }

        private static bool TryMap(PreviewSourcePass[] source, string[] native, out int[] mapping, out string reason)
        {
            mapping = null; reason = "Only ordinary typed passes can establish an ordered native projection.";
            if (source.Length == 0 || source.Any(pass => pass.Type != 0 || pass.LightMode == null) || native.Length > source.Length) return false;
            var ways = new byte[source.Length + 1, native.Length + 1];
            ways[source.Length, native.Length] = 1;
            for (int index = source.Length - 1; index >= 0; index--)
                for (int next = native.Length; next >= 0; next--)
                {
                    int count = source[index].EditorOnlyOrdinary ? ways[index + 1, next] : 0;
                    if (next < native.Length && Same(source[index].LightMode, native[next])) count += ways[index + 1, next + 1];
                    ways[index, next] = (byte)Math.Min(2, count);
                }
            if (ways[0, 0] != 1)
            {
                reason = ways[0, 0] == 0 ? "Native passes omit an unqualified role, change order/LightMode, or lack a required ordinary pass."
                    : "Editor-pass projection has more than one source-to-native mapping.";
                return false;
            }
            mapping = new int[source.Length]; int at = 0;
            for (int index = 0; index < source.Length; index++)
            {
                bool keep = at < native.Length && Same(source[index].LightMode, native[at]) && ways[index + 1, at + 1] != 0;
                mapping[index] = keep ? at++ : -1;
            }
            reason = null; return true;
        }

        internal int NativePrimaryPass(int sourcePass) => mapping[0][sourcePass];
        internal string NativePrimaryMode(int nativePass) => nativeModes[0][nativePass];

        // Reuse registration arrays. Validate both during refresh and immediately before queued submission.
        internal void Validate()
        {
            contract.ConsumerSubshaderOwnership?.ValidateShader(shader, contract.Report);
            if (disposed || !shader || !shader.isSupported || shader.subshaderCount != nativeModes.Length || shader.passCount != activeModes.Length)
                throw new NotSupportedException("The registered native pass projection changed; unregister and qualify its exact Shader again.");
            if (contract.SubshaderIdentity != null)
            {
                contract.SubshaderIdentity.ValidateTags(shader);
                ValidateIdentity(identityProbe, actualMaterial, shader, contract.SubshaderIdentity);
            }
            if (manualCamera != null) ValidateManualPrimary();
            for (int sub = 0; sub < nativeModes.Length; sub++)
            {
                if (shader.GetPassCountInSubshader(sub) != nativeModes[sub].Length)
                    throw new NotSupportedException("A registered native subshader pass count changed.");
                for (int pass = 0; pass < nativeModes[sub].Length; pass++)
                    if (!Same(Mode(shader, sub, pass, SourceModeTag(pass)), nativeModes[sub][pass]))
                        throw new NotSupportedException("A registered native pass LightMode changed.");
            }
            for (int pass = 0; pass < activeModes.Length; pass++)
                if (!Same(shader.FindPassTagValue(pass, SourceModeTag(pass)).name ?? "", activeModes[pass]))
                    throw new NotSupportedException("The active native subshader no longer matches the registered primary projection.");
        }

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
        {
            ["AuthoredLightMode"] = contract.LightMode, ["NativeScheduling"] = contract.NativeScheduling,
            ["MetadataViewerPass"] = contract.PassIndex, ["NativeViewerPass"] = passIndex,
            ["EditorPassesOmitted"] = HasEditorOmissions,
            ["ActivePrimarySelectedBySequence"] = sequenceSelected && contract.SubshaderIdentity == null && manualCamera == null,
            ["ActivePrimaryIdentityReceipt"] = contract.SubshaderIdentity,
            ["ManualOriginalAuthoredPrimary"] = manualCamera?.ManualPrimarySelection,
            ["ManualExplicitCameraPassOnly"] = manualCamera != null,
            ["ManualPrimaryConfigured"] = manualConfigured,
            ["ActivePrimaryIdentityWitnessed"] = identityProbe && IdentityTagName != null && identityProbe.GetTag(IdentityTagName, false, "") == IdentityTagValue,
            ["IdentityProbeMaterialId"] = identityProbe ? identityProbe.GetInstanceID() : 0,
            ["ObservedActiveSubshaderTag"] = identityProbe && IdentityTagName != null ? identityProbe.GetTag(IdentityTagName, false, "") : null,
            ["ActualIdentityMaterialId"] = actualMaterial ? actualMaterial.GetInstanceID() : 0,
            ["SourceToNativePasses"] = mapping.Select(sub => (int[])sub.Clone()).ToArray(),
            ["NativeSubshaderLightModes"] = nativeModes.Select(sub => (string[])sub.Clone()).ToArray(),
            ["ActivePrimaryLightModes"] = (string[])activeModes.Clone(),
            ["Scope"] = "Exact strict layout or typed ordered mapping with optional editor-only omissions and complete active primary sequence, identified uniquely or by an exact reversible private SubShader tag witness; original programs retained; other authored/fallback subshaders unscheduled"
        };

        private string IdentityTagName => contract.SubshaderIdentity?.TagName ?? manualCamera?.ManualPrimarySelection.TagName;
        private ShaderTagId SourceModeTag(int pass) => sourcePassModeTags != null && pass < sourcePassModeTags.Length
            ? sourcePassModeTags[pass] : sourceLightModeTag;
        private string IdentityTagValue => contract.SubshaderIdentity?.Values[0] ?? manualCamera?.ManualPrimarySelection.TagValue;

        private static string DescribeModes(IEnumerable<string> modes) => "[" + string.Join(",", modes.Select(mode => "'" + mode + "'")) + "]";
        private static string Mode(Shader shader, int subshader, int pass, ShaderTagId modeTag) => shader.FindPassTagValue(subshader, pass, modeTag).name ?? "";
        private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        private static bool SameSequence(string[] first, string[] second)
        {
            if (first.Length != second.Length) return false;
            for (int index = 0; index < first.Length; index++) if (!Same(first[index], second[index])) return false;
            return true;
        }
    }
}
