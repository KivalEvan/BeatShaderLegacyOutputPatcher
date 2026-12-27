using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMaterialPassFamily
    {
        private PreviewRetainedMonoShadowMetadata retainedMonoShadowCaster;

        /// <summary>Adds one explicitly selected unchanged source-MONO directional ShadowCaster to this camera family.</summary>
        /// <param name="passIndex">Original authored ShadowCaster index, independent of the camera pass indices.</param>
        /// <param name="states">Complete original shadow feature domain, including the selected SHADOWS_DEPTH cohort.</param>
        /// <returns>A separate family retaining the same camera contracts and exact source archive.</returns>
        /// <remarks>ResolveSourceControlGeometry retains the original owner/slot/Mesh. Explicitly attach the returned shadow selection
        /// to that camera registration. Current directional zero-effective-bias shadows support one through four cascades.
        /// This controlled preview supplies semantic current inputs; original buffer-word identity and general admission remain false.</remarks>
        /// <exception cref="NotSupportedException">The family, source stage, layout or texture needs an unsupported producer.</exception>
        /// <exception cref="System.IO.InvalidDataException">The exact source replay, selector or stored ownership disagrees.</exception>
        public PreviewMaterialPassFamily WithRetainedMonoShadowCaster(int passIndex, IReadOnlyDictionary<string, bool> states)
        {
            if (!RequiresSourceControlGeometryOwner || retainedMonoShadowCaster != null)
                throw new NotSupportedException("Retained-MONO shadows require one explicit source-control camera family and one shadow selection.");
            var copy = (PreviewMaterialPassFamily)MemberwiseClone();
            copy.retainedMonoShadowCaster = PreviewMonoShaderContract.ReadRetainedMonoShadowMetadata(artifact.Bytes, Report, passes[0], passIndex, states);
            return copy;
        }

        private void ResolveRetainedMonoShadowCaster(PreviewMaterialPassSet result)
        {
            if (retainedMonoShadowCaster != null)
                result.RetainedMonoShadowCaster = new PreviewRetainedMonoShadowCasterSelection(result, retainedMonoShadowCaster);
        }
    }

    public sealed partial class PreviewMaterialPassSet
    {
        /// <summary>Explicit retained-MONO selection, or null when this camera family did not opt in.</summary>
        public PreviewRetainedMonoShadowCasterSelection RetainedMonoShadowCaster { get; internal set; }
    }

    /// <summary>One exact retained source-MONO shadow cohort sharing a resolved camera family's borrowed native owners.</summary>
    /// <remarks>No renderer or Material is changed by resolution. Attach to the same source-control camera registration on Unity's
    /// creating thread. Keep the source archive, getter, Shader, Material, Mesh and renderers alive until registration IsReleased.</remarks>
    public sealed partial class PreviewRetainedMonoShadowCasterSelection
    {
        internal readonly PreviewMaterialPassSet CameraPasses;
        internal readonly PreviewRetainedMonoShadowMetadata Metadata;
        internal PreviewRetainedMonoShadowCasterSelection(PreviewMaterialPassSet passes, PreviewRetainedMonoShadowMetadata metadata)
        { CameraPasses = passes; Metadata = metadata; }
        /// <summary>Authenticated exact original VS/PS records and native binding descriptors; this proof grants no general runtime admission.</summary>
        public OriginalPipelineRetainedMonoShadowCasterProof SourceProof => Metadata.Proof;
    }

    internal sealed class PreviewRetainedMonoShadowMetadata
    {
        internal sealed class Buffer
        {
            internal string Name;
            internal int Bytes;
            internal RuntimeBufferParameter[] Fields;
        }
        internal OriginalPipelineRetainedMonoShadowCasterProof Proof;
        internal string SourceArchiveSha256;
        internal Buffer[] Buffers;
        internal OriginalSpsSourceTexture[] Textures;
        internal HashSet<string> AuthoredTextures;
    }

    public sealed partial class PreviewMonoShaderContract
    {
        internal static PreviewRetainedMonoShadowMetadata ReadRetainedMonoShadowMetadata(byte[] bytes, ShaderConversionReport report,
            int cameraPass, int shadowPass, IReadOnlyDictionary<string, bool> states)
            => WithSourceControlGeometryTree(bytes, report, cameraPass, (tree, assets, manager, cameraProof) =>
            {
                var proof = OriginalPipelineRetainedMonoShadowCasterProof.Create(tree, report, assets.file.Metadata.UnityVersion, shadowPass, states);
                var properties = ReadNativeMaterialPropertyTypes(Get(tree, "m_ParsedForm"));
                Require(HasNoNonModifiableTextures(tree), "Retained-MONO shadow inputs require unchanged ordinary native Material texture ownership.");
                var stages = new[] { proof.Vertex, proof.Pixel };
                var buffers = new List<PreviewRetainedMonoShadowMetadata.Buffer>();
                foreach (var group in stages.SelectMany(stage => stage.Buffers).GroupBy(buffer => buffer.Layout.SourceBufferName, StringComparer.Ordinal))
                {
                    int size = group.First().Layout.ByteSize;
                    Require(size > 0 && size <= 65536 && size % 16 == 0 && group.All(buffer => !buffer.ContainsAdaptedInt32Eye && buffer.Layout.ByteSize == size),
                        "Retained-MONO stage groups disagree in native extent or contain an eye override.");
                    var fields = group.SelectMany(buffer => buffer.Layout.Members).Select(member => member.Parameter)
                        .GroupBy(field => field.Semantic, StringComparer.Ordinal).Select(duplicates =>
                        {
                            var first = duplicates.First();
                            Require(duplicates.All(field => SameRetainedShadowField(first, field)), "Retained-MONO stage groups disagree in typed field layout.");
                            return first;
                        }).OrderBy(field => field.ByteOffset).ToArray();
                    Require(fields.Length != 0 && fields.All(field => SupportedRetainedShadowField(group.Key, size, field, properties)),
                        "Retained-MONO shadow has an unsupported current-input or authored Material field in " + group.Key + ".");
                    Require(fields.Zip(fields.Skip(1), (left, right) => left.ByteOffset + 4 * left.ComponentCount * Math.Max(1, left.MatrixRows) <= right.ByteOffset).All(value => value),
                        "Retained-MONO shadow field union overlaps.");
                    buffers.Add(new PreviewRetainedMonoShadowMetadata.Buffer { Name = group.Key, Bytes = size, Fields = fields });
                }
                var textures = stages.SelectMany(stage => stage.Textures).GroupBy(texture => texture.BindingName, StringComparer.Ordinal).Select(group =>
                {
                    var first = group.First();
                    Require(group.All(texture => texture.UnityDimension == first.UnityDimension), "Retained-MONO texture stages disagree in dimension.");
                    return first;
                }).ToArray();
                var authored = new HashSet<string>(textures.Where(texture => properties.TryGetValue(texture.BindingName, out int type) && type == 4)
                    .Select(texture => texture.BindingName), StringComparer.Ordinal);
                foreach (var texture in textures)
                {
                    if (texture.UnityDimension == 2 && authored.Contains(texture.BindingName)) continue;
                    if (texture.BindingName == "_DitherMaskLOD" && texture.UnityDimension == 3 && !properties.ContainsKey(texture.BindingName)) continue;
                    Require(texture.BindingName == "_AudioTexture" && texture.UnityDimension == 2 && !properties.ContainsKey(texture.BindingName)
                        && !buffers.SelectMany(buffer => buffer.Fields).Any(field => field.Semantic == "_AudioTexture_ST" || field.Semantic == "_AudioTexture_TexelSize"),
                        "Retained-MONO shadow has no native texture producer for " + texture.BindingName + ".");
                    var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                        .Where(owner => Number(Get(owner, "m_Shader"), "m_FileID") == 0
                            && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
                    RequireStoredUnexposedInputAbsence(owners, new HashSet<string>(new[] { texture.BindingName }, StringComparer.Ordinal));
                }
                Require(buffers.Any(buffer => buffer.Name == "UnityPerMaterial"), "Retained-MONO shadow requires its complete native Material group.");
                return new PreviewRetainedMonoShadowMetadata { Proof = proof, SourceArchiveSha256 = PreviewCameraCaptureArtifact.Hash(bytes),
                    Buffers = buffers.ToArray(), Textures = textures, AuthoredTextures = authored };
            });

        private static bool SameRetainedShadowField(RuntimeBufferParameter left, RuntimeBufferParameter right)
            => left.Semantic == right.Semantic && left.ByteOffset == right.ByteOffset && left.ComponentCount == right.ComponentCount
                && left.MatrixRows == right.MatrixRows && left.ArrayCount == right.ArrayCount && left.NumericType == right.NumericType;

        private static bool SupportedRetainedShadowField(string buffer, int bytes, RuntimeBufferParameter field, IReadOnlyDictionary<string, int> properties)
        {
            if (field.ByteOffset < 0 || field.ByteOffset % 4 != 0 || field.ArrayCount != 0 || field.ComponentCount < 1 || field.ComponentCount > 4
                || field.ByteOffset + 4 * field.ComponentCount * Math.Max(1, field.MatrixRows) > bytes) return false;
            if (buffer == "UnityPerMaterial")
            {
                string name = field.Semantic;
                bool transform = name.EndsWith("_ST", StringComparison.Ordinal) && properties.TryGetValue(name.Substring(0, name.Length - 3), out int textureType) && textureType == 4;
                return field.MatrixRows == 0 && field.ByteOffset % 16 + 4 * field.ComponentCount <= 16
                    && (field.NumericType == UnityShaderNumericType.Float32 && (transform || properties.TryGetValue(name, out int type) && type >= 0 && type <= 3)
                        || field.NumericType == UnityShaderNumericType.Int32 && field.ComponentCount == 1
                            && properties.TryGetValue(name, out int integerType) && (integerType == 2 || integerType == 3));
            }
            if (field.NumericType != UnityShaderNumericType.Float32) return false;
            bool Shape(int size, int offset, int components = 4, int rows = 0)
                => bytes == size && field.ByteOffset == offset && field.ComponentCount == components && field.MatrixRows == rows;
            switch (buffer + "/" + field.Semantic)
            {
                case "UnityPerCamera/_Time": return Shape(144, 0);
                case "UnityPerCamera/_WorldSpaceCameraPos": return Shape(144, 64, 3);
                case "UnityLighting/_WorldSpaceLightPos0": return Shape(768, 0);
                case "UnityShadows/unity_LightShadowBias": return Shape(416, 80);
                case "UnityPerDraw/unity_ObjectToWorld": return Shape(176, 0, 4, 4);
                case "UnityPerDraw/unity_WorldToObject": return Shape(176, 64, 4, 4);
                case "UnityPerFrame/glstate_matrix_projection": return Shape(368, 80, 4, 4);
                case "UnityPerFrame/unity_MatrixVP": return Shape(368, 272, 4, 4);
                default: return false;
            }
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        internal int RetainedMonoShadowPass(int sourcePass, out string nativeLightMode)
        {
            nativePassProjection.Validate();
            int nativePass = nativePassProjection.NativePrimaryPass(sourcePass);
            nativeLightMode = nativePass < 0 ? null : nativePassProjection.NativePrimaryMode(nativePass);
            if (nativePass < 0 || !string.Equals(nativeLightMode, "ShadowCaster", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("The exact native primary subshader lost its selected retained ShadowCaster.");
            return nativePass;
        }
    }
}
