using System;
using System.Linq;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private PreparedRegistrationValidation preparedValidationState;
        private bool preparedMaterialInputProfile;
        private PreviewMonoShaderContract.TextureInput[] preparedGlobalTextures;
        private LocalKeyword[] preparedViewerKeywords;
        private LocalKeyword[] preparedForwardKeywords;
        private bool[] preparedForwardKeywordStates;
        private LocalKeyword[] preparedMonoCaptureKeywords;
        private bool[] preparedMonoCaptureKeywordStates;
        internal bool RequiresStructuralValidation => preparedValidationState == null || preparedValidationState.RequiresStructuralValidation;

        internal void SetPreparedValidationState(PreparedRegistrationValidation state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (preparedValidationState != null)
            {
                if (!ReferenceEquals(preparedValidationState, state)) throw new InvalidOperationException("A binding cannot move to another prepared root.");
                return;
            }
            if (contract.PreparedNamedCaptureSlot != null && !ReferenceEquals(contract.PreparedNamedCaptureSlot.Validation, state))
                throw new InvalidOperationException("The capture binding and published slot must retain the same prepared root.");
            if (preparedMonoCaptureSlot != null && !ReferenceEquals(preparedMonoCaptureSlot.Validation, state))
                throw new InvalidOperationException("The retained-MONO capture binding and static slot must retain the same prepared root.");
            preparedMaterialInputProfile = MaterialInputProfile;
            preparedGlobalTextures = MaterialInputProfile || contract.RequiresOptionalNativeGlobalTextureOwners
                ? Array.FindAll(contract.Textures, RefreshesGlobalTexture) : Array.Empty<PreviewMonoShaderContract.TextureInput>();
            preparedViewerKeywords = ViewerKeywordNames()
                .Select(name => Copy.shader.keywordSpace.FindKeyword(name)).ToArray();
            if (preparedViewerKeywords.Any(keyword => !keyword.isValid))
                throw new NotSupportedException("A prepared binding lost a required compatibility keyword before admission.");
            if (preparedMonoCaptureSlot != null)
            {
                var features = contract.PreparedMonoCaptureFeatureStates.ToArray();
                preparedMonoCaptureKeywords = features.Select(feature => Copy.shader.keywordSpace.FindKeyword(feature.Key)).ToArray();
                preparedMonoCaptureKeywordStates = features.Select(feature => feature.Value).ToArray();
                if (preparedMonoCaptureKeywords.Any(keyword => !keyword.isValid))
                    throw new NotSupportedException("A retained-MONO capture binding lost an exact source feature keyword before admission.");
            }
            if (contract.CurrentUrpForward != null)
            {
                PrepareForwardValues();
                preparedForwardKeywords = Copy.shader.keywordSpace.keywords;
                preparedForwardKeywordStates = preparedForwardKeywords.Select(keyword => Copy.IsKeywordEnabled(keyword)).ToArray();
            }
            preparedValidationState = state;
            currentSceneShInputs?.SetPreparedValidationState(state);
            NativeReflectionInputs?.SetPreparedValidationState(state);
            CurrentForwardInputs?.SetPreparedValidationState(state);
            nativeCameraSelection?.SetPreparedValidationState(state);
        }

        private System.Collections.Generic.IEnumerable<string> ViewerKeywordNames()
            => (preparedMonoCaptureSlot != null ? new[] { SupportContract.Keyword } : new[] { SupportContract.Keyword, "STEREO_INSTANCING_ON" })
                .Concat(contract.RequiredViewerKeywords);

        private void ConfigurePreparedMonoCaptureMaterial()
        {
            if (preparedMonoCaptureSlot == null) return;
            if (RequiresStructuralValidation)
            {
                foreach (var state in contract.PreparedMonoCaptureFeatureStates)
                {
                    var keyword = Copy.shader.keywordSpace.FindKeyword(state.Key);
                    if (!keyword.isValid) throw new NotSupportedException("The retained-MONO capture Shader lost a source feature keyword.");
                    Copy.SetKeyword(in keyword, state.Value);
                }
            }
            else for (int index = 0; index < preparedMonoCaptureKeywords.Length; index++)
            {
                var keyword = preparedMonoCaptureKeywords[index];
                Copy.SetKeyword(in keyword, preparedMonoCaptureKeywordStates[index]);
            }
            Copy.DisableKeyword("STEREO_INSTANCING_ON");
            Copy.enableInstancing = false;
            Copy.SetShaderPassEnabled(preparedMonoCaptureSlot.NativeLightMode,
                source.GetShaderPassEnabled(preparedMonoCaptureSlot.SourceLightModes[0]));
        }

        private void ConfigurePreparedForwardMaterial()
        {
            if (contract.CurrentUrpForward == null) return;
            if (RequiresStructuralValidation) { contract.CurrentUrpForward.Configure(Copy); return; }
            for (int index = 0; index < preparedForwardKeywords.Length; index++)
            {
                var keyword = preparedForwardKeywords[index];
                Copy.SetKeyword(in keyword, preparedForwardKeywordStates[index]);
            }
            Copy.enableInstancing = false;
            Copy.SetShaderPassEnabled(contract.LightMode, source.GetShaderPassEnabled("ForwardBase"));
        }

        private bool RefreshesGlobalTexture(PreviewMonoShaderContract.TextureInput input)
            => contract.PreparedCurrentProbe?.SkipsDisabledVolume(input) != true
                && contract.PreparedNamedCaptureReflection?.Supplies(input) != true
                && (input.OptionalNativeGlobal || !source.HasProperty(input.Name) || IsUnexposedCaptureTexture(input))
                && (MaterialInputProfile || input.OptionalNativeGlobal)
                && !(RequiresCurrentSpsDepth && input.Name == "_CameraDepthTexture")
                && !(contract.CurrentBloomFog && input.Name == PreviewMonoShaderContract.BloomTextureName)
                && !(contract.Capture != null && (input.Name == contract.Capture.TextureName || input.Name == "unity_NHxRoughness"));
    }
}
