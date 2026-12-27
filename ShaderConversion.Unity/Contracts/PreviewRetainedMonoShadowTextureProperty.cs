using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed class PreviewRetainedMonoShadowTexturePropertyOwner
    {
        internal readonly PreviewRetainedMonoShadowTexturePropertyReceipt Receipt;
        internal readonly Shader SourceShader, Shader;
        private readonly Func<long, Object> getter;
        private readonly Dictionary<long, Material> owners;
        private readonly Material source;
        internal readonly string[] PassStateNames;

        internal PreviewRetainedMonoShadowTexturePropertyOwner(PreviewRetainedMonoShadowTexturePropertyArtifact artifact,
            byte[] original, PreviewRetainedMonoShadowCasterSelection selection, Shader shader, long materialId, Func<long, Object> getter)
        {
            if (artifact == null || original == null || !shader || getter == null) throw new ArgumentNullException();
            Receipt = artifact.Receipt; source = selection.CameraPasses.Source; SourceShader = source.shader; Shader = shader; this.getter = getter;
            Receipt.ValidateSource(original, selection);
            Receipt.ValidateArchive(artifact.CopyBytes(), selection.CameraPasses.Contracts[0].Report);
            foreach (var contract in selection.CameraPasses.Contracts)
            {
                contract.ValidateSourceControlGeometryOwner(source);
                if (contract.NativeScheduling != null || contract.SubshaderIdentity != null || contract.ConsumerSubshaderOwnership != null
                    || contract.NativeVariantSelection != null || contract.ParticleRole != null || contract.NativeDepthProperty != null
                    || contract.VertexBloomProperty != null || contract.NamedGlobalTextureProperty != null || contract.SharedViewport0 != null)
                    throw new NotSupportedException("Retained-MONO texture properties require the unchanged source-control native Shader family.");
            }
            var originalOwner = selection.CameraPasses.Contracts[0].NativeMaterialColorCopy?.Original ?? source;
            if (!source || !SourceShader || Shader == SourceShader || Shader.name != Receipt.NativeShaderName
                || getter(Receipt.ShaderPathId) != SourceShader || getter(Receipt.DerivedShaderPathId) != Shader
                || selection.CameraPasses.Contracts[0].StoredNativeMaterialOwner.Fields.Owner != materialId
                || !Receipt.SourceMaterialSha256.ContainsKey(materialId) || getter(materialId) != originalOwner)
                throw new InvalidDataException("Retained-MONO texture properties require exact original/private Shader and source Material getters.");
            owners = Receipt.SourceMaterialSha256.Keys.ToDictionary(id => id, id => getter(id) as Material);
            ValidateDeclarations(SourceShader, Shader, Receipt.TextureNames);
            var sourceKeywords = SourceShader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            var privateKeywords = Shader.keywordSpace.keywords.OrderBy(keyword => keyword.name, StringComparer.Ordinal).ToArray();
            if (sourceKeywords.Length != privateKeywords.Length || sourceKeywords.Where((keyword, index) => keyword.name != privateKeywords[index].name
                || keyword.isOverridable != privateKeywords[index].isOverridable).Any())
                throw new NotSupportedException("Retained-MONO texture declarations changed the native keyword domain or scope.");
            PassStateNames = selection.CameraPasses.Contracts[0].NativePassLayouts.SelectMany(subshader => subshader)
                .SelectMany(pass => new[] { pass.Name, pass.LightMode }).Where(name => !string.IsNullOrEmpty(name)).Distinct(StringComparer.Ordinal).ToArray();
            if (SourceShader.passCount != Shader.passCount)
                throw new NotSupportedException("Retained-MONO texture declarations changed the active native pass count.");
            Validate(source);
        }

        internal void Validate(Material current, Material owned = null)
        {
            if (!current || current != source || !SourceShader || !Shader || current.shader != SourceShader
                || Shader.name != Receipt.NativeShaderName || getter(Receipt.ShaderPathId) != SourceShader
                || getter(Receipt.DerivedShaderPathId) != Shader || owned && owned.shader != Shader
                || owners.Any(pair => !pair.Value || pair.Value.shader != SourceShader || getter(pair.Key) != pair.Value))
                throw new NotSupportedException("Retained-MONO texture declaration lost an exact borrowed source owner, private Shader or member getter.");
            if (owned)
            {
                if (owned.passCount != source.passCount)
                    throw new NotSupportedException("Retained-MONO texture declarations changed the owned native pass count.");
                for (int pass = 0; pass < source.passCount; pass++)
                    if (source.GetPassName(pass) != owned.GetPassName(pass))
                        throw new NotSupportedException("Retained-MONO texture declarations changed native pass names or order.");
            }
        }

        internal void PreservePassState(Material owned, bool refresh)
        {
            Validate(source, owned);
            foreach (string name in PassStateNames)
                if (refresh) owned.SetShaderPassEnabled(name, source.GetShaderPassEnabled(name));
                else if (owned.GetShaderPassEnabled(name) != source.GetShaderPassEnabled(name))
                    throw new NotSupportedException("The private retained-MONO Material changed an authored pass-enabled state.");
            if (refresh) owned.renderQueue = source.rawRenderQueue;
            else if (owned.rawRenderQueue != source.rawRenderQueue)
                throw new NotSupportedException("The private retained-MONO Material changed the authored render queue.");
        }

        private static void ValidateDeclarations(Shader source, Shader derived, IReadOnlyList<string> names)
        {
            int count = source.GetPropertyCount();
            if (derived.GetPropertyCount() != count + names.Count)
                throw new NotSupportedException("Retained-MONO texture declaration requires exactly its authenticated native property additions.");
            for (int index = 0; index < count; index++)
                if (names.Contains(source.GetPropertyName(index)) || source.GetPropertyName(index) != derived.GetPropertyName(index)
                    || !source.GetPropertyAttributes(index).SequenceEqual(derived.GetPropertyAttributes(index))
                    || !PreviewNativeShaderPropertyMetadata.Read(source, index).EquivalentTo(PreviewNativeShaderPropertyMetadata.Read(derived, index)))
                    throw new NotSupportedException("Retained-MONO texture declaration changed an authored native property or default.");
            for (int index = 0; index < names.Count; index++)
                if (derived.GetPropertyName(count + index) != names[index] || derived.GetPropertyType(count + index) != ShaderPropertyType.Texture
                    || derived.GetPropertyTextureDimension(count + index) != TextureDimension.Tex3D
                    || derived.GetPropertyFlags(count + index) != ShaderPropertyFlags.HideInInspector
                    || derived.GetPropertyTextureDefaultName(count + index) != "" || derived.GetPropertyAttributes(count + index).Length != 0)
                    throw new NotSupportedException("Retained-MONO texture exposure lacks its exact hidden native Texture3D declaration.");
        }
    }

    public sealed partial class PreviewRetainedMonoShadowCasterSelection
    {
        internal PreviewRetainedMonoShadowTexturePropertyOwner TexturePropertyOwner;
        /// <summary>Optional exact private buffer-alias and Texture3D declaration lineage; null retains the existing unqualified binding route.</summary>
        public PreviewRetainedMonoShadowTexturePropertyReceipt TexturePropertyReceipt => TexturePropertyOwner?.Receipt;
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Associates an isolated-buffer private Shader with this exact original retained-MONO shadow selection.</summary>
        /// <param name="artifact">Receipt-bound private archive; its source report, pair and entire Shader are independently replayed.</param>
        /// <param name="originalConvertedArtifact">Exact original converted archive from which the camera family was read.</param>
        /// <param name="nativeShader">Private Shader returned by the receipt's owning member/PathID getter.</param>
        /// <param name="storedMaterialId">Exact original local Material owner PathID established by the source prefab.</param>
        /// <param name="getStoredOwner">Borrowed owning getter for every receipt owner and both Shaders.</param>
        /// <returns>A distinct pass set retaining the same original camera contracts and source Material; only its shadow banks use the private Shader.</returns>
        /// <remarks>Call on Unity's creating thread before registering this returned set. Keep the content lease, source owners,
        /// getter and private Shader alive until registration IsReleased. The runtime borrows the unchanged native Alpha8 dither
        /// volume and sets the declared property and authenticated private buffer aliases on owned shadow Materials only.
        /// Original properties, program prefixes, DXBC words and global state stay unchanged.</remarks>
        /// <exception cref="ArgumentNullException">An input is missing.</exception>
        /// <exception cref="InvalidDataException">Source/report, owner, private archive, pair or getter identity disagrees.</exception>
        /// <exception cref="NotSupportedException">The family is absent, already associated or has incompatible private derivatives.</exception>
        public PreviewMaterialPassSet WithRetainedMonoShadowTextureProperty(PreviewRetainedMonoShadowTexturePropertyArtifact artifact,
            byte[] originalConvertedArtifact, Shader nativeShader, long storedMaterialId, Func<long, Object> getStoredOwner)
        {
            PreviewMonoShaderContract.ValidateSourceControlGeometryPassSet(this);
            if (RetainedMonoShadowCaster == null || RetainedMonoShadowCaster.TexturePropertyOwner != null)
                throw new NotSupportedException("Retained-MONO texture properties require one unassociated explicit original shadow selection.");
            var copy = new PreviewMaterialPassSet(Source, Contracts);
            copy.RetainedMonoShadowCaster = new PreviewRetainedMonoShadowCasterSelection(copy, RetainedMonoShadowCaster.Metadata);
            copy.RetainedMonoShadowCaster.TexturePropertyOwner = new PreviewRetainedMonoShadowTexturePropertyOwner(artifact,
                originalConvertedArtifact, copy.RetainedMonoShadowCaster, nativeShader, storedMaterialId, getStoredOwner);
            return copy;
        }
    }
}
