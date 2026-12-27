using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal NativeTrailNoShadowDemand NativeTrailNoShadow;

        // This proves absence of a shadow input, not delivery of a new input. The
        // existing selected-class receipt still owns every executable and selector.
        internal sealed class NativeTrailNoShadowDemand
        {
            private readonly ShaderConversionReport report;
            private readonly PreviewNativeVariantSelectionReceipt receipt;
            private readonly Buffer[] buffers;
            private readonly TextureInput[] textures;
            private readonly IReadOnlyDictionary<string, int> properties;
            private readonly IReadOnlyDictionary<string, int> textureDimensions;
            private PreviewStoredNativeMaterialOwner ordinaryOwner;
            private PreviewMaterialColorCopy ordinaryColorCopy;
            private PreviewMaterialPassSelection ordinarySelection;
            private Func<long, UnityEngine.Object> ordinaryGetter;
            private Shader ordinaryShader;

            internal NativeTrailNoShadowDemand(PreviewMonoShaderContract contract, PreviewNativeVariantSelectionReceipt receipt,
                IReadOnlyDictionary<string, int> textureDimensions)
            {
                report = contract.Report; this.receipt = receipt;
                buffers = contract.Buffers; textures = contract.Textures;
                properties = receipt.PropertyTypes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                this.textureDimensions = textureDimensions.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            }

            internal bool MatchesInputs(PreviewMonoShaderContract contract)
                => ReferenceEquals(contract.Report, report) && ReferenceEquals(contract.Buffers, buffers)
                    && ReferenceEquals(contract.Textures, textures) && NoShadowTrailInputs(contract, properties, textureDimensions);

            internal bool IsOrdinary => ordinaryOwner != null;

            internal NativeTrailNoShadowDemand WithOrdinaryOwner(PreviewMonoShaderContract contract,
                Material original, long ownerId, Func<long, UnityEngine.Object> getter, PreviewMaterialColorCopy colorCopy)
            {
                if (!MatchesInputs(contract) || contract.NativeVariantSelection != null || contract.MaterialPassSelection == null
                    || !receipt.StoredLocalMaterialIds.Contains(ownerId) || !original || getter == null
                    || getter(ownerId) != original || getter(receipt.ShaderPathId) != original.shader
                    || contract.MaterialPassSelection.Source != (colorCopy?.Material ?? original)
                    || colorCopy != null && colorCopy.Original != original
                    || !receipt.AcceptsStates(contract.MaterialPassSelection.States)
                    || receipt.Stages.Any(stage => !stage.HasExactSelection(contract.MaterialPassSelection.States)))
                    throw new System.IO.InvalidDataException("Ordinary no-shadow trail inputs require their exact selected source Material and Shader owner.");
                var copy = (NativeTrailNoShadowDemand)MemberwiseClone();
                copy.ordinaryOwner = new PreviewStoredNativeMaterialOwner(original, original.shader, getter,
                    new PreviewStoredNativeMaterialFields(ownerId, Array.Empty<string>()));
                copy.ordinaryColorCopy = colorCopy; copy.ordinarySelection = contract.MaterialPassSelection;
                copy.ordinaryGetter = getter; copy.ordinaryShader = original.shader;
                return copy;
            }

            internal bool MatchesResolved(PreviewMonoShaderContract contract)
            {
                if (!MatchesInputs(contract) || contract.MaterialPassSelection == null
                    || !receipt.AcceptsStates(contract.MaterialPassSelection.States)) return false;
                if (!IsOrdinary) return ReferenceEquals(contract.NativeVariantSelection, receipt)
                    && contract.NativeVariantMaterialOwner != null && contract.NativeVariantObjectGetter != null;
                if (contract.NativeVariantSelection != null || !ReferenceEquals(contract.MaterialPassSelection, ordinarySelection)
                    || ordinarySelection.Source != (ordinaryColorCopy?.Material ?? ordinaryOwner.Original)
                    || ordinaryGetter(receipt.ShaderPathId) != ordinaryShader
                    || receipt.Stages.Any(stage => !stage.HasExactSelection(ordinarySelection.States))) return false;
                ordinaryOwner.Validate(); ordinaryColorCopy?.Validate(); ordinarySelection.Validate(ordinarySelection.Source);
                return true;
            }

            internal static bool AllowsFlags(ParticleSystemRenderMode mode, bool trails, ShadowCastingMode casting,
                bool receive, ShadowCastingMode originalCasting, bool originalReceive)
                => mode == ParticleSystemRenderMode.None && trails && casting == ShadowCastingMode.Off
                    && casting == originalCasting && receive == originalReceive;
        }

        private static bool NoShadowSelector(string keyword)
            => keyword != "STEREO_CUBEMAP_RENDER_ON" && keyword != "STEREO_MULTIVIEW_ON"
                && keyword != "SHADOWS_SCREEN" && keyword != "SHADOWS_DEPTH" && keyword != "SHADOWS_CUBE"
                && keyword != "SHADOWS_SHADOWMASK" && keyword != "LIGHTMAP_ON" && keyword != "DYNAMICLIGHTMAP_ON"
                && keyword != "LIGHTPROBE_SH" && keyword != "VERTEXLIGHT_ON" && !IsObjectInstancingSelector(keyword);

        private static bool NoShadowTrailInputs(PreviewMonoShaderContract contract, IReadOnlyDictionary<string, int> properties,
            IReadOnlyDictionary<string, int> textureDimensions)
        {
            if (contract == null || !PreviewNativeParticleProfiles.TrailOnly(contract) || !contract.SinglePassNativeInputs
                || contract.NativeMaterialGlobals != NativeMaterialGroup.None || contract.NativeScheduling != null
                || contract.Capture != null || contract.TriangleGeometryStage || contract.Tessellation != null
                || contract.Original2021DiagnosticView || contract.CurrentCameraViewport0Diagnostic
                || contract.RequiresNativeGlobalArrayProvider || contract.RequiresCurrentCameraArrayDepth || contract.LegacyParticleArrayDepth
                || contract.PassIndex != 0 || contract.PrimaryPassCount < 1 || contract.PrimaryPassCount > 2
                || !contract.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(contract.AuthoredFallback) && !contract.AuthoredFallback.Equals("off", StringComparison.OrdinalIgnoreCase)
                || contract.RequiredViewerKeywords.Any(keyword => !NoShadowSelector(keyword))
                || contract.NativePassLayouts == null || contract.NativePassLayouts.Length != 1
                || contract.NativePassLayouts[0].Length != contract.PrimaryPassCount) return false;
            var passes = contract.NativePassLayouts[0];
            if (passes.Any(pass => pass.Type != 0) || !passes[0].LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
                || passes.Length == 2 && !passes[1].LightMode.Equals("ShadowCaster", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var buffer in contract.Buffers)
            {
                if (buffer.DeferredOriginalInstancing || buffer.Fields.Length == 0) return false;
                switch (buffer.Name)
                {
                    case "UnityPerDraw":
                        if (buffer.Fields.Any(field => field.Name != "unity_ObjectToWorld" && field.Name != "unity_WorldToObject")) return false;
                        break;
                    case "UnityStereoGlobals":
                        if (!contract.OriginalSpsView || buffer.Fields.Any(field => field.Name != "unity_StereoMatrixVP")) return false;
                        break;
                    case "UnityStereoEyeIndex":
                        if (buffer.Fields.Any(field => field.Name != "unity_StereoEyeIndex" || !field.UnreadByProgram)) return false;
                        break;
                    case "UnityPerCamera":
                        if (!contract.OriginalSpsView || buffer.Fields.Any(field => field.Name != "_Time")) return false;
                        break;
                    default:
                        if (PreviewMonoBindings.IsDiagnosticBuffer(buffer.Name)
                            || buffer.Fields.Any(field => PreviewMonoBindings.IsCurrentInput(field.Name, true)
                                || field.Name.StartsWith("unity_", StringComparison.Ordinal)
                                || !IsAuthoredNativeMaterialField(field, properties))) return false;
                        break;
                }
            }
            return contract.Textures.All(input => !input.OptionalNativeGlobal && !input.UsesCurrentCameraArrayDepth
                && input.CurrentCaptureArrayDepth == null && properties.TryGetValue(input.Name, out int type) && type == 4
                && textureDimensions.TryGetValue(input.Name, out int dimension) && dimension == input.Dimension);
        }

        internal static void ReadNativeTrailNoShadowDemand(AssetTypeValueField tree, AssetsFileInstance assets, PreviewNativeVariantSelectionReceipt receipt,
            PreviewMonoShaderContract[] contracts)
        {
            if (receipt.IsCapture || receipt.MaterialGroup != NativeMaterialGroup.None || !receipt.SinglePassNativeInputs
                || !receipt.CameraPassIndices.SequenceEqual(new[] { 0 }) || contracts.Length != 1
                || receipt.Features.Any(keyword => !NoShadowSelector(keyword))
                || receipt.Stages.Count != 2 || receipt.Stages.Any(stage => stage.PassIndex != 0
                    || (stage.Stage != "progVertex" && stage.Stage != "progFragment")
                    || stage.CandidateKeywords.Any(keys => keys.Any(keyword => !NoShadowSelector(keyword))))
                || !HasNoNonModifiableTextures(tree) || Items(tree, "m_Dependencies").Count != 0) return;
            var form = Get(tree, "m_ParsedForm"); var subs = Items(form, "m_SubShaders");
            if (subs.Count != 1) return;
            var passes = Items(subs[0], "m_Passes");
            if (passes.Count < 1 || passes.Count > 2) return;
            bool legacy = UsesLegacyKeywordSchema(tree);
            foreach (var pass in passes)
            {
                if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6
                    || Get(pass, "m_UseName").AsString.Length != 0 || Get(pass, "m_TextureName").AsString.Length != 0
                    || Get(pass, "m_HasInstancingVariant").AsBool
                    || ReadSerializationSchema(tree).HasProceduralFlag && Get(pass, "m_HasProceduralInstancingVariant").AsBool
                    || new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" }.Any(stage =>
                        pass.Children.Any(field => field.FieldName == stage) && Items(Get(pass, stage), "m_SubPrograms").Count != 0)) return;
            }
            var names = Items(passes[0], "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            if (new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Get(passes[0], stage), "m_SubPrograms"))
                .Any(record => Keywords(record, names, legacy).Any(keyword => !NoShadowSelector(keyword)))) return;
            var contract = contracts[0];
            var dimensions = ReadMaterialTextureDefaults(tree, contracts, includeConsumedTextures: true)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Dimension, StringComparer.Ordinal);
            if (NoShadowTrailInputs(contract, receipt.PropertyTypes, dimensions) && NativeTrailShadowReads(tree, assets, receipt, contract))
                contract.NativeTrailNoShadow = new NativeTrailNoShadowDemand(contract, receipt, dimensions);
        }

        internal void ValidateNativeTrailNoShadowOwner(Material source)
        {
            if (NativeTrailNoShadow?.IsOrdinary == true && (MaterialPassSelection?.Source != source
                || !NativeTrailNoShadow.MatchesResolved(this)))
                throw new System.IO.InvalidDataException("Ordinary no-shadow trail source ownership or selected inputs changed before submission.");
        }
    }
}
