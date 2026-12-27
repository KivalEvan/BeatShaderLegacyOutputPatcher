using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Owns only compatibility copies and their silent input. The AudioLink producer remains external.
    internal sealed class OrdinaryOptionalAudioBinding : IDisposable
    {
        private static readonly int AudioTexture = Shader.PropertyToID("_AudioTexture");
        private static readonly int Tint = Shader.PropertyToID("_Color");
        private readonly List<Material> copies = new List<Material>();
        private readonly List<ColorBinding> consumerCopies = new List<ColorBinding>();
        private readonly Action<Object> destroy;
        private readonly Texture2D inactive;
        private Texture effective;

        internal OrdinaryOptionalAudioBinding(Action<Object> destroy)
        {
            this.destroy = destroy;
            if (!SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
                throw new NotSupportedException("Inactive AudioLink requires native RGBAFloat texture support.");
            var texture = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true)
            {
                name = "Owned inactive AudioLink", hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.SetPixelData(new float[4], 0);
                texture.Apply(false, true);
            }
            catch
            {
                destroy(texture);
                throw;
            }
            inactive = texture;
            effective = ReadProducer() ?? inactive;
        }

        private struct ColorBinding
        {
            internal OrdinaryOptionalAudioMaterialCopy Source;
            internal Material Published;
            internal Color Applied;
        }

        internal void Add(Material copy, OrdinaryOptionalAudioMaterialCopy consumer)
        {
            copy.SetTexture(AudioTexture, effective);
            if (copy.GetTexture(AudioTexture) != effective)
                throw new NotSupportedException("Ordinary AudioLink private texture assignment did not survive native admission.");
            copies.Add(copy);
            if (consumer != null)
            {
                consumerCopies.Add(new ColorBinding { Source = consumer, Published = copy,
                    Applied = consumer.HasTint ? consumer.Copy.GetColor(Tint) : default });
                consumer.Retain();
            }
        }

        internal static Texture ReadProducer()
        {
            var texture = Shader.GetGlobalTexture(AudioTexture);
            return texture && texture.dimension == TextureDimension.Tex2D && texture.width >= 128 && texture.height >= 64
                && texture.graphicsFormat == GraphicsFormat.R32G32B32A32_SFloat
                && (!(texture is RenderTexture target) || target.IsCreated() && target.antiAliasing == 1)
                ? texture : null;
        }

        internal void Refresh(Texture producer)
        {
            var next = producer ?? inactive;
            if (!ReferenceEquals(next, effective))
            {
                for (int index = 0; index < copies.Count; index++)
                    copies[index].SetTexture(AudioTexture, next);
                effective = next;
            }
            for (int index = 0; index < consumerCopies.Count; index++)
            {
                var binding = consumerCopies[index];
                if (!binding.Source.HasTint) continue;
                var color = binding.Source.Copy.GetColor(Tint);
                if (binding.Applied.Equals(color)) continue;
                binding.Published.SetColor(Tint, color);
                binding.Applied = color;
                consumerCopies[index] = binding;
            }
        }

        public void Dispose()
        {
            copies.Clear();
            foreach (var binding in consumerCopies) binding.Source.Release();
            consumerCopies.Clear();
            effective = null;
            destroy(inactive);
        }
    }
}
