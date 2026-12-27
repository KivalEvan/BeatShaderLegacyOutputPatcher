using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    internal sealed class OptionalAudioInputException : NotSupportedException
    {
        internal readonly bool ImmutableBindingFailure;
        internal OptionalAudioInputException(string message, bool immutableBindingFailure) : base(message)
        { ImmutableBindingFailure = immutableBindingFailure; }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private enum OptionalAudioProducerState { Native, Missing, Destroyed, WrongDimension, InvalidExtent, NonFloatFormat, UncreatedRenderTexture, Multisampled }
        private sealed class OptionalAudioInput
        {
            internal PreviewMonoShaderContract.TextureInput Input;
            internal Texture2D Fallback;
            internal Texture Native, Effective;
            internal int Frame = -1, Width, Height, Mips;
            internal GraphicsFormat Format;
            internal OptionalAudioProducerState State;
            internal bool UsesFallback => State != OptionalAudioProducerState.Native;
        }
        private OptionalAudioInput optionalAudioInput;
        private bool optionalAudioMaterialProperty;

        private bool PrepareOptionalAudio(PreviewMonoShaderContract.TextureInput input)
        {
            if (contract.OptionalAudioPolicy != OptionalAudioTexturePolicy.InactiveAudioLinkFallback || !input.OptionalNativeGlobal) return false;
            ValidateOptionalNativeGlobalTextureOwner(input);
            if (input.OptionalAudioFloatTexture == null || !ReferenceEquals(input.OptionalAudioFloatTexture.Report, contract.Report))
                throw new NotSupportedException("Optional AudioLink fallback lost its cold Float32 resource certificate.");
            if (contract.NamedGlobalTextureProperty?.IsOptionalAudio != true
                || !Copy || Copy.shader != contract.NamedGlobalTexturePropertyShader || !Copy.HasProperty(input.Name))
                throw new OptionalAudioInputException("Optional AudioLink requires its exact private native texture property before admission.", true);
            if (!SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                throw new NotSupportedException("Inactive AudioLink requires native RGBAFloat texture support.");
            var texture = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true) {
                name = "Owned inactive AudioLink", hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, anisoLevel = 0 };
            optionalAudioInput = new OptionalAudioInput { Input = input, Fallback = texture };
            controlledTextures.Add(input.Name, texture);
            texture.SetPixelData(new float[4], 0); texture.Apply(false, true);
            Copy.SetTexture(input.Name, texture);
            if (Copy.GetTexture(input.Name) != texture)
                throw new OptionalAudioInputException("Optional AudioLink private texture assignment did not survive native admission readback.", true);
            ResolveOptionalAudio(input, Shader.GetGlobalTexture(input.Name), out var initial);
            Copy.SetTexture(input.Name, initial);
            if (Copy.GetTexture(input.Name) != initial)
                throw new OptionalAudioInputException("Optional AudioLink initial producer assignment did not survive native admission readback.", true);
            materialInputSources[input.Name] = "Explicit optional AudioLink policy: current valid native Float32 input or owned inactive 1x1 zero resource; original producer unfulfilled";
            return true;
        }

        // Offline material inspection also uses PreviewMonoBindings. Resolve the native
        // ID only when the runtime actually checks an AudioLink producer.
        private static class AudioPropertyIds
        {
            internal static readonly int Texture = Shader.PropertyToID("_AudioTexture");
        }

        // This role retains the original global binding. No Material texture is written or borrowed beyond the draw.
        internal static void RequireCurrentAudioTexture()
        {
            var texture = Shader.GetGlobalTexture(AudioPropertyIds.Texture);
            if (AudioProducerState(texture) != OptionalAudioProducerState.Native || texture.width != 128 || texture.height != 64
                || texture.graphicsFormat != GraphicsFormat.R32G32B32A32_SFloat)
                throw new NotSupportedException("The selected forward pass requires the current live AudioLink float texture.");
        }

        private static OptionalAudioProducerState AudioProducerState(Texture texture)
        {
            if (ReferenceEquals(texture, null)) return OptionalAudioProducerState.Missing;
            if (!texture) return OptionalAudioProducerState.Destroyed;
            if (texture.dimension != TextureDimension.Tex2D) return OptionalAudioProducerState.WrongDimension;
            if (texture is RenderTexture render)
            {
                if (!render.IsCreated()) return OptionalAudioProducerState.UncreatedRenderTexture;
                if (render.antiAliasing != 1) return OptionalAudioProducerState.Multisampled;
            }
            if (texture.width <= 0 || texture.height <= 0 || texture.mipmapCount <= 0) return OptionalAudioProducerState.InvalidExtent;
            if (!GraphicsFormatUtility.IsFloatFormat(texture.graphicsFormat)) return OptionalAudioProducerState.NonFloatFormat;
            return OptionalAudioProducerState.Native;
        }

        private bool ResolveOptionalAudio(PreviewMonoShaderContract.TextureInput input, Texture native, out Texture effective)
        {
            effective = native;
            var value = optionalAudioInput;
            if (value == null || !ReferenceEquals(value.Input, input)) return false;
            value.State = AudioProducerState(native);
            value.Native = value.UsesFallback ? null : native;
            value.Effective = effective = value.UsesFallback ? value.Fallback : native;
            if (!effective) throw new OptionalAudioInputException("The owned inactive AudioLink resource was released before its binding.", true);
            value.Width = effective.width; value.Height = effective.height; value.Mips = effective.mipmapCount;
            value.Format = effective.graphicsFormat; value.Frame = Time.frameCount;
            return true;
        }

        private void ValidateOptionalAudioSnapshot()
        {
            var value = optionalAudioInput;
            if (value == null) return;
            if (value.Frame != Time.frameCount || !source || source.shader != shader || !Copy
                || Copy.GetTexture(value.Input.Name) != value.Effective)
                throw new OptionalAudioInputException("Optional AudioLink lost its exact current-frame private binding.", true);
            if (!value.Effective || value.Effective.width != value.Width || value.Effective.height != value.Height
                || value.Effective.mipmapCount != value.Mips || value.Effective.graphicsFormat != value.Format)
                throw new OptionalAudioInputException("Optional AudioLink resource availability or layout changed before submission.", value.UsesFallback);
            if (value.UsesFallback)
            {
                if (value.Effective != value.Fallback || value.Width != 1 || value.Height != 1 || value.Mips != 1
                    || value.Fallback.format != TextureFormat.RGBAFloat)
                    throw new OptionalAudioInputException("Inactive AudioLink lost its owned single-mip zero Float32 texture.", true);
                return; // A new native producer may be selected at the next refresh.
            }
            var current = Shader.GetGlobalTexture(value.Input.Name);
            if (current != value.Native || AudioProducerState(current) != OptionalAudioProducerState.Native)
                throw new OptionalAudioInputException("Borrowed native AudioLink identity or availability changed before submission.", false);
        }

        private object OptionalAudioDiagnostics()
        {
            var value = optionalAudioInput;
            if (value == null) return null;
            return new Dictionary<string, object> {
                ["Policy"] = contract.OptionalAudioPolicy.ToString(), ["Input"] = value.Input.Name,
                ["Resolution"] = value.UsesFallback ? "InactiveAudioLink" : "NativeProducer",
                ["ReadyWithDegradation"] = value.UsesFallback, ["NativeProducerState"] = value.State.ToString(),
                ["Frame"] = value.Frame, ["TextureId"] = value.Effective ? value.Effective.GetInstanceID() : 0,
                ["NativeTextureId"] = value.Native ? value.Native.GetInstanceID() : 0,
                ["OwnedFallbackId"] = value.Fallback ? value.Fallback.GetInstanceID() : 0,
                ["Width"] = value.Width, ["Height"] = value.Height, ["Mips"] = value.Mips, ["Format"] = value.Format.ToString(),
                ["ProgramSha256"] = value.Input.OptionalAudioFloatTexture.ProgramSha256,
                ["OriginalProducerFulfilled"] = false
            };
        }
    }
}
