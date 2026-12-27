using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // This role fulfills the exact source report using the engine's SpriteRenderer and its own
    // per-renderer Texture2D. There is no custom draw, camera copy or alternate shader.
    internal sealed class PreparedNativeTextureSprite
    {
        private static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        private static readonly ShaderTagId PipelineTag = new ShaderTagId("RenderPipeline");
        private readonly Sprite sprite;
        private readonly Texture2D texture;
        private readonly Shader shader;
        private readonly Texture materialTexture;
        private readonly LocalKeyword keyword;
        private readonly int queue;
        private readonly Material source;

        private PreparedNativeTextureSprite(SpriteRenderer renderer, Material material)
        {
            source = material; shader = material.shader; sprite = renderer.sprite; texture = sprite.texture;
            queue = material.renderQueue; materialTexture = material.GetTexture(MainTexture);
            keyword = shader.keywordSpace.FindKeyword(SupportContract.Keyword);
        }

        internal static PreparedNativeTextureSprite TryPrepare(Renderer original, Renderer cache, LoadedCurrentUrpForwardBundle bundle)
        {
            if (!(original is SpriteRenderer renderer) || !(cache is SpriteRenderer cached)) return null;
            var materials = renderer.sharedMaterials;
            if (materials.Length != 1 || !materials[0] || !materials[0].shader
                || !bundle.ShaderReports.TryGetValue(materials[0].shader, out var report)
                || report.MonoToSpi?.NativeTextureSprite != true || report.RuntimeBufferPlans.Count != 0
                || report.RuntimeRequirements.Count != 2) return null;
            int marker = 0, native = 0;
            foreach (var value in report.RuntimeRequirements)
            {
                if (value.Kind == "MaterialKeyword" && value.BindingName == SupportContract.Keyword
                    && !value.PassIndex.HasValue && !value.SubShaderIndex.HasValue) marker++;
                if (value.Kind == "MonoToSpiNativeBinding" && value.BindingName == "UnityStereoViewBuffer"
                    && value.PassIndex == 0 && value.SubShaderIndex == 0) native++;
            }
            if (marker != 1 || native != 1 || !renderer.sprite || !renderer.sprite.texture) return null;
            var prepared = new PreparedNativeTextureSprite(renderer, materials[0]);
            var pipeline = prepared.shader.FindSubshaderTagValue(0, PipelineTag);
            if (!prepared.shader.isSupported || prepared.shader.passCount != 1 || prepared.shader.GetPropertyCount() != 1
                || prepared.shader.GetPropertyNameId(0) != MainTexture || prepared.shader.GetPropertyTextureDimension(0) != TextureDimension.Tex2D
                || (pipeline != ShaderTagId.none && pipeline.name != "UniversalPipeline") || !prepared.keyword.isValid
                || prepared.queue != (int)RenderQueue.Transparent
                || (prepared.materialTexture && prepared.materialTexture != prepared.texture && prepared.materialTexture != Texture2D.whiteTexture)) return null;
            var slots = new List<Material>(1);
            return prepared.Matches(renderer, prepared.source, false, slots) && prepared.Matches(cached, prepared.source, false, slots) ? prepared : null;
        }

        internal void ValidateOriginal(Renderer renderer, List<Material> slots)
        {
            if (!(renderer is SpriteRenderer spriteRenderer) || !Matches(spriteRenderer, source, false, slots))
                throw new NotSupportedException("The native texture-only Sprite lost its exact owned source slot or Sprite input.");
        }

        private bool Matches(SpriteRenderer renderer, Material expected, bool marked, List<Material> slots)
        {
            if (!renderer || !sprite || !texture || !source || !shader || !expected || renderer.sprite != sprite
                || sprite.texture != texture || sprite.associatedAlphaSplitTexture || sprite.packed
                || renderer.drawMode != SpriteDrawMode.Simple || renderer.maskInteraction != SpriteMaskInteraction.None
                || renderer.flipX || renderer.flipY || renderer.color != Color.white || renderer.HasPropertyBlock()
                || expected.shader != shader || expected.enableInstancing || expected.renderQueue != queue
                || expected.IsKeywordEnabled(keyword) != marked || expected.GetTexture(MainTexture) != materialTexture) return false;
            renderer.GetSharedMaterials(slots);
            return slots.Count == 1 && ReferenceEquals(slots[0], expected);
        }

        internal Publication Publish(Renderer renderer, List<Material> slots)
        {
            ValidateOriginal(renderer, slots);
            var copy = new Material(source);
            try
            {
                copy.EnableKeyword(keyword);
                if (!copy.IsKeywordEnabled(keyword)) throw new NotSupportedException("The native Sprite compatibility selector could not be activated.");
                renderer.forceRenderingOff = true;
                renderer.sharedMaterial = copy;
                return new Publication(this, (SpriteRenderer)renderer, copy);
            }
            catch
            {
                if (renderer && renderer.sharedMaterial == copy) renderer.sharedMaterial = source;
                Object.Destroy(copy);
                throw;
            }
        }

        internal sealed class Publication
        {
            private readonly PreparedNativeTextureSprite recipe;
            internal readonly SpriteRenderer Renderer;
            internal readonly Material Copy;
            private bool destroyQueued;
            internal Publication(PreparedNativeTextureSprite recipe, SpriteRenderer renderer, Material copy)
            { this.recipe = recipe; Renderer = renderer; Copy = copy; }
            internal bool IsLive(List<Material> slots) => recipe.Matches(Renderer, Copy, true, slots);
            internal bool TryRetire(List<Material> slots)
            {
                if (destroyQueued) return !Copy;
                if (Renderer)
                {
                    Renderer.GetSharedMaterials(slots);
                    for (int slot = 0; slot < slots.Count; slot++)
                    {
                        if (!ReferenceEquals(slots[slot], Copy)) continue;
                        if (slots.Count != 1 || !recipe.source || recipe.source.shader != recipe.shader)
                            throw new NotSupportedException("Native Sprite retirement lost its complete source slot; retain the material during cleanup.");
                        Renderer.sharedMaterial = recipe.source;
                        break;
                    }
                }
                destroyQueued = true;
                Object.Destroy(Copy);
                return !Copy;
            }
        }
    }
}
