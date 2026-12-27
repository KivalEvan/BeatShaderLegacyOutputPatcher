using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewNonParticipatingShaderInputs
    {
        /// <summary>Exact source SpriteRenderer whose serialized Sprite reference is literally (0,0).</summary>
        /// <remarks>The caller must match the complete converted prefab hierarchy, concrete renderer component order,
        /// and original Material/Shader owners to the native source prefab. A missing non-null Sprite is not this proof.
        /// Retain the borrowed source renderer until the matching registration is released.</remarks>
        public sealed class SourceNullSpriteIdentity
        {
            /// <summary>Exact converted serialized member name.</summary>
            public string SerializedFile { get; }
            /// <summary>Original nonzero renderer path ID.</summary>
            public long RendererPathId { get; }
            /// <summary>Borrowed exact original native source component, before cloning.</summary>
            public SpriteRenderer SourceRenderer { get; }

            /// <summary>Records an already matched source owner after reading its literal serialized Sprite PPtr.</summary>
            /// <param name="serializedFile">Exact converted owning member.</param>
            /// <param name="rendererPathId">Original renderer path ID.</param>
            /// <param name="sourceRenderer">Exact matched source prefab component with no native Sprite.</param>
            /// <param name="spriteFileId">Actual serialized m_Sprite.m_FileID; must be zero.</param>
            /// <param name="spritePathId">Actual serialized m_Sprite.m_PathID; must be zero.</param>
            /// <exception cref="ArgumentException">An owner is missing or the source reference is non-null.</exception>
            public SourceNullSpriteIdentity(string serializedFile, long rendererPathId, SpriteRenderer sourceRenderer,
                int spriteFileId, long spritePathId)
            {
                if (string.IsNullOrEmpty(serializedFile) || rendererPathId == 0 || !sourceRenderer
                    || spriteFileId != 0 || spritePathId != 0 || !ReferenceEquals(sourceRenderer.sprite, null))
                    throw new ArgumentException("Source-null Sprite ownership requires the matched original component and literal Sprite PPtr(0,0).");
                SerializedFile = serializedFile; RendererPathId = rendererPathId; SourceRenderer = sourceRenderer;
            }
        }

        private sealed class SourceNullSpriteOwner
        {
            internal readonly SpriteRenderer Renderer;
            private readonly SourceNullSpriteIdentity identity;
            private readonly GameObject root;
            private readonly Transform rootParent;
            private readonly Transform[] ancestors;
            private readonly bool[] activity;
            private readonly Component[] sourceComponents, cloneComponents;
            private readonly Material[] sourceMaterials, cloneMaterials;
            private readonly Shader[] shaders;
            private readonly bool[] instancing;
            private readonly PreviewMaterialColorCopy[] colorCopies;
            private readonly bool enabled, originalForceOff;

            internal SourceNullSpriteOwner(GameObject root, SpriteRenderer renderer, SourceNullSpriteIdentity identity,
                IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies)
            {
                this.root = root; Renderer = renderer; this.identity = identity;
                var source = identity.SourceRenderer;
                if (!renderer || renderer == source || !ReferenceEquals(renderer.sprite, null)
                    || renderer.enabled != source.enabled || renderer.gameObject.activeSelf != source.gameObject.activeSelf)
                    throw new NotSupportedException("A source-null Sprite clone changed its exact source geometry, enabled state or activity.");
                rootParent = root.transform.parent;
                var chain = new List<Transform>();
                for (var current = renderer.transform; current; current = current.parent)
                { chain.Add(current); if (current == root.transform) break; }
                if (chain.Last() != root.transform) throw new NotSupportedException("A source-null Sprite clone is outside its exact registration root.");
                ancestors = chain.ToArray(); activity = ancestors.Select(current => current.gameObject.activeSelf).ToArray();
                sourceComponents = source.GetComponents<Component>(); cloneComponents = renderer.GetComponents<Component>();
                if (sourceComponents.Any(component => !component) || cloneComponents.Any(component => !component)
                    || !sourceComponents.Select(component => component.GetType()).SequenceEqual(cloneComponents.Select(component => component.GetType())))
                    throw new NotSupportedException("A source-null Sprite clone changed its complete original component types or order.");
                sourceMaterials = source.sharedMaterials; cloneMaterials = renderer.sharedMaterials;
                if (sourceMaterials.Length != cloneMaterials.Length)
                    throw new NotSupportedException("A source-null Sprite clone changed its complete original Material slots.");
                colorCopies = new PreviewMaterialColorCopy[cloneMaterials.Length];
                for (int slot = 0; slot < cloneMaterials.Length; slot++)
                {
                    if (ReferenceEquals(sourceMaterials[slot], cloneMaterials[slot])) continue;
                    if (!cloneMaterials[slot] || materialColorCopies == null
                        || !materialColorCopies.TryGetValue(cloneMaterials[slot], out var copy) || copy == null
                        || copy.Material != cloneMaterials[slot] || copy.Original != sourceMaterials[slot])
                        throw new NotSupportedException("A source-null Sprite clone has an unproved replacement Material.");
                    copy.Validate(); colorCopies[slot] = copy;
                }
                shaders = sourceMaterials.Select(material => material ? material.shader : null).ToArray();
                instancing = sourceMaterials.Select(material => material && material.enableInstancing).ToArray();
                enabled = renderer.enabled; originalForceOff = renderer.forceRenderingOff; Validate();
            }

            internal void Validate()
            {
                var source = identity.SourceRenderer;
                if (!root || !root.activeInHierarchy || root.transform.parent != rootParent
                    || !ReferenceEquals(rootParent, null) && !rootParent || !Renderer || !source
                    || !ReferenceEquals(source.sprite, null) || !ReferenceEquals(Renderer.sprite, null)
                    || Renderer.enabled != enabled || source.enabled != enabled
                    || Renderer.forceRenderingOff != originalForceOff
                    || !source.GetComponents<Component>().SequenceEqual(sourceComponents)
                    || !Renderer.GetComponents<Component>().SequenceEqual(cloneComponents)
                    || sourceComponents.Any(component => !component) || cloneComponents.Any(component => !component)
                    || !source.sharedMaterials.SequenceEqual(sourceMaterials) || !Renderer.sharedMaterials.SequenceEqual(cloneMaterials))
                    throw new NotSupportedException("A source-null Sprite changed its original producer, component, enabled state or Material owners; re-register before drawing.");
                for (int index = 0; index < ancestors.Length; index++)
                    if (!ancestors[index] || ancestors[index].gameObject.activeSelf != activity[index]
                        || ancestors[index].parent != (index + 1 < ancestors.Length ? ancestors[index + 1] : rootParent))
                        throw new NotSupportedException("A source-null Sprite changed its exact registered ancestry or activity.");
                for (int slot = 0; slot < sourceMaterials.Length; slot++)
                {
                    colorCopies[slot]?.Validate();
                    if (!ReferenceEquals(sourceMaterials[slot], null) && !sourceMaterials[slot]
                        || !ReferenceEquals(shaders[slot], null) && !shaders[slot]
                        || sourceMaterials[slot] && (sourceMaterials[slot].shader != shaders[slot]
                            || sourceMaterials[slot].enableInstancing != instancing[slot])
                        || cloneMaterials[slot] && (cloneMaterials[slot].shader != shaders[slot]
                            || cloneMaterials[slot].enableInstancing != instancing[slot]))
                        throw new NotSupportedException("A source-null Sprite changed its original Material/Shader or color-copy owner.");
                }
            }

            internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object>
            {
                ["SerializedFile"] = identity.SerializedFile, ["RendererPathId"] = identity.RendererPathId,
                ["SourceRendererId"] = identity.SourceRenderer ? identity.SourceRenderer.GetInstanceID() : 0,
                ["RendererId"] = Renderer ? Renderer.GetInstanceID() : 0,
                ["SerializedSpriteFileId"] = 0, ["SerializedSpritePathId"] = 0,
                ["DrawsSupplied"] = 0,
                ["Policy"] = "Literal source-null Sprite and exact original source/clone owners; no geometry, input or draw is supplied. Settings and slots stay native. Producer, owner or ancestry drift rejects before Cull and suppresses the changed owner until retirement."
            };
        }

        private readonly Dictionary<Renderer, SourceNullSpriteOwner> sourceNullSprites;

        /// <summary>Creates a single-use, source-proven no-geometry Sprite handoff, optionally composing an existing body handoff.</summary>
        /// <remarks>Call on the Unity main thread before registration. The caller must provide exact source-to-clone
        /// origin receipts after complete serialized/native prefab matching. No source settings or original assets are changed.
        /// Literal non-null source Sprite references must be rejected even if their native getter is null. The registration
        /// validates absence and owner lifetime before native Cull; a new Sprite or changed owner requires re-registration.
        /// Failure suppresses changed clone Renderers with reversible forceRenderingOff ownership until retirement.
        /// Borrowed source and clone objects must remain alive through registration release. This grants no live Sprite input capability.</remarks>
        /// <param name="root">Active complete borrowed clone root.</param>
        /// <param name="sourceProvenOwners">Exact clone components and their matched literal source-null identities.</param>
        /// <param name="existingInputs">Optional unconsumed body handoff for the same root. Successful composition consumes it.</param>
        /// <param name="materialColorCopies">Optional existing exact color-copy witnesses; arbitrary replacements reject.</param>
        /// <returns>A new handoff for the existing nonparticipating-input registration APIs.</returns>
        /// <exception cref="ArgumentException">Root, owner map or source identity is missing.</exception>
        /// <exception cref="NotSupportedException">A source, clone, original binding or existing handoff changed.</exception>
        public static PreviewNonParticipatingShaderInputs CreateForSourceNullSprites(GameObject root,
            IReadOnlyDictionary<SpriteRenderer, SourceNullSpriteIdentity> sourceProvenOwners,
            PreviewNonParticipatingShaderInputs existingInputs = null,
            IReadOnlyDictionary<Material, PreviewMaterialColorCopy> materialColorCopies = null)
        {
            if (!root || !root.activeInHierarchy || sourceProvenOwners == null || sourceProvenOwners.Count == 0
                || sourceProvenOwners.Any(pair => !pair.Key || pair.Value == null))
                throw new ArgumentException("Source-null Sprite ownership requires an active complete root and exact source/clone owners.");
            if (existingInputs != null && existingInputs.failure != null)
                throw new NotSupportedException("A failed nonparticipating handoff must retire before composition.");
            existingInputs?.ValidatePending(root);
            if (existingInputs != null && existingInputs.sourceNullSprites.Count != 0)
                throw new NotSupportedException("Source-null Sprite ownership must be composed once as a complete set.");
            var owners = sourceProvenOwners.Select(pair => new SourceNullSpriteOwner(root, pair.Key, pair.Value, materialColorCopies)).ToArray();
            var result = new PreviewNonParticipatingShaderInputs(root,
                existingInputs?.identities ?? new Dictionary<Shader, SourceIdentity>(),
                existingInputs?.bodies ?? Array.Empty<BodyOwner>(),
                existingInputs?.orphanCanvases.Values.ToArray() ?? Array.Empty<OrphanCanvasOwner>(),
                existingInputs?.sourceNullMaterials ?? new Dictionary<Material, SourceNullMaterialIdentity>(), owners);
            result.ValidatePending(root);
            if (existingInputs != null) existingInputs.consumed = true;
            return result;
        }

        /// <summary>Checks one exact certified source-null Sprite occurrence and its current borrowed state.</summary>
        /// <remarks>Call on the Unity main thread while the borrowed source and clone objects remain alive.
        /// This grants no input or draw capability and does not transfer the handoff's registration lifetime.</remarks>
        /// <param name="renderer">Exact original cloned renderer; shared Material or Shader identity confers no ownership.</param>
        /// <returns>True only for this handoff's unchanged source-null Sprite occurrence; false for an unowned or destroyed renderer.</returns>
        /// <exception cref="NotSupportedException">A captured source, clone, producer or original binding changed and must be re-registered.</exception>
        public bool OwnsSourceNullSprite(Renderer renderer)
        {
            if (!renderer || !sourceNullSprites.TryGetValue(renderer, out var owner)) return false;
            owner.Validate(); return true;
        }
    }
}
