using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        internal bool CurrentBloomFog;
        internal ShaderRuntimeRequirement[] CurrentBloomLightRequirements;
        internal bool CurrentBloomNeedsFogValues;
        internal const string BloomTextureName = "_BloomPrePassTexture";
        internal const string BloomRatioName = "_CustomFogTextureToScreenRatio";
        internal const string BloomEyeName = "_StereoCameraEyeOffset";
        internal static readonly string[] BloomFogValueNames = { "_CustomFogOffset", "_CustomFogAttenuation", "_CustomFogHeightFogStartY", "_CustomFogHeightFogHeight" };

        private static bool QualifyCurrentBloomFog(AssetTypeValueField tree, ShaderConversionReport report,
            PreviewMonoShaderContract contract, string version)
        {
            if (!report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalGameValue"
                && requirement.BindingName == BloomEyeName)) return false;
            Require(report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalGameValue"
                    && requirement.BindingName == BloomRatioName)
                && report.RuntimeRequirements.Any(requirement => requirement.Kind == "StaticMonoOriginalResource"
                    && requirement.NativeTexture?.BindingName == BloomTextureName && requirement.NativeTexture.TextureDimension == 2),
                "Current bloom requires the complete typed original ratio, eye-offset and Texture2D contracts.");
            var parsed = Get(tree, "m_ParsedForm");
            var properties = new HashSet<string>(Items(Get(parsed, "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            Require(!properties.Overlaps(new[] { BloomTextureName, BloomRatioName, BloomEyeName })
                && HasNoNonModifiableTextures(tree), "Current bloom inputs cannot replace authored or immutable properties.");
            var pass = Items(Items(parsed, "m_SubShaders")[0], "m_Passes")[contract.PassIndex];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => (long)Number(pair, "second"), pair => Get(pair, "first").AsString);
            var schema = ReadSerializationSchema(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            byte[] Code(AssetTypeValueField record) => ShaderMetadataAccess.ParseProgram(programs[Number(record, "m_BlobIndex")]).Dxbc;
            IEnumerable<AssetTypeValueField> Original(string stage) => Items(Get(pass, stage), "m_SubPrograms")
                .Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount);
            BufferScalarLocation Location(AssetTypeValueField record, string groupName, string fieldName,
                int components, int type, int lane = 0)
            {
                var groups = Items(record, "m_ConstantBuffers").Where(group => Name(group, names) == groupName).ToArray();
                Require(groups.Length == 1, "Bloom coordinate source has no unique native group: " + groupName);
                var fields = Items(groups[0], "m_VectorParams").Where(field => Name(field, names) == fieldName).ToArray();
                Require(fields.Length == 1 && Number(fields[0], "m_Dim") == components && Number(fields[0], "m_Type") == type
                    && Number(fields[0], "m_ArraySize") == 0, "Bloom coordinate source field type differs: " + fieldName);
                var bindings = Items(record, "m_ConstantBufferBindings").Where(binding => Name(binding, names) == groupName).ToArray();
                Require(bindings.Length == 1, "Bloom coordinate source binding is ambiguous.");
                int offset = Number(fields[0], "m_Index") + 4 * lane;
                return new BufferScalarLocation(Number(bindings[0], "m_Index"), offset / 16, offset % 16 / 4);
            }
            var semantics = new HashSet<Tuple<string, int>>();
            foreach (var vertex in Original("progVertex"))
            {
                var proof = D3D11ProgramRetargeter.ValidateLegacyBloomFogCoordinates(Code(vertex),
                    Location(vertex, "$Globals", BloomRatioName, 2, 0), Location(vertex, "$Globals", BloomRatioName, 2, 0, 1),
                    Location(vertex, "$Globals", BloomEyeName, 1, 0), Location(vertex, "UnityPerFrame", "unity_StereoEyeIndex", 1, 1),
                    Location(vertex, "UnityPerCamera", "_ProjectionParams", 4, 0), out string semantic, out int index);
                Require(proof.Success, "Original bloom coordinate proof failed: " + string.Join("; ", proof.Diagnostics));
                semantics.Add(Tuple.Create(semantic, index));
            }
            Require(semantics.Count == 1, "Original bloom vertex cohorts disagree on their coordinate semantic.");
            var varying = semantics.Single();
            foreach (var pixel in Original("progFragment"))
            {
                var textures = Items(pixel, "m_TextureParams").Where(texture => Name(texture, names) == BloomTextureName).ToArray();
                Require(textures.Length == 1 && Number(textures[0], "m_Dim") == 2 && !Get(textures[0], "m_MultiSampled").AsBool,
                    "Original bloom fragment resource is absent or not Texture2D.");
                var proof = D3D11ProgramRetargeter.ValidateLegacyBloomFogSample(Code(pixel), varying.Item1, varying.Item2,
                    Number(textures[0], "m_Index"), Number(textures[0], "m_SamplerIndex"));
                Require(proof.Success, "Original bloom sample proof failed: " + string.Join("; ", proof.Diagnostics));
            }
            return true;
        }

        private static string[] ReadCurrentBloomUnexposedInputs(AssetTypeValueField tree, AssetsFileInstance assets,
            AssetsManager manager, ShaderConversionReport report, int pass, IEnumerable<IReadOnlyDictionary<string, bool>> states)
        {
            var properties = new HashSet<string>(Items(Get(Get(tree, "m_ParsedForm"), "m_PropInfo"), "m_Props")
                .Select(property => Get(property, "m_Name").AsString), StringComparer.Ordinal);
            var inputs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in states)
            {
                var contract = ReadTree(tree, report, UsesLegacyKeywordSchema(tree), pass, state);
                foreach (var name in contract.Buffers.SelectMany(buffer => buffer.Fields.Select(field => field.Name))
                    .Concat(contract.Textures.Select(texture => texture.Name)))
                    if (!properties.Contains(name)) inputs.Add(name);
            }
            var owners = assets.file.GetAssetsOfType(AssetClassID.Material).Select(info => manager.GetBaseField(assets, info))
                .Where(owner => Number(Get(owner, "m_Shader"), "m_FileID") == 0
                    && Get(Get(owner, "m_Shader"), "m_PathID").AsLong == report.ShaderPathId).ToArray();
            Require(owners.Length != 0, "Current bloom requires stored local Material owners.");
            foreach (var owner in owners)
            {
                var saved = Get(owner, "m_SavedProperties");
                foreach (var bank in new[] { "m_Floats", "m_Colors", "m_TexEnvs", "m_Ints" }.Where(name => saved.Children.Any(child => child.FieldName == name)))
                    Require(!Items(saved, bank).Any(entry => inputs.Contains(Get(entry, "first").AsString)),
                        "Current bloom cannot override a stored unexposed Material value.");
            }
            return inputs.ToArray();
        }
    }

    internal sealed partial class PreviewMonoBindings
    {
        private CurrentBloomFogFrame bloomFrame;
        private BloomPublicationSnapshot bloomPublication;

        // The provider's immutable observation still borrows a mutable native RT.
        // Keep all publication arguments and its descriptor through submission;
        // a reused sequence/texture identity alone cannot establish that lifetime.
        private readonly struct BloomPublicationSnapshot
        {
            private readonly CurrentBloomFogFrame frame;
            private readonly RenderTextureDescriptor descriptor;

            internal BloomPublicationSnapshot(CurrentBloomFogFrame frame)
            { this.frame = frame; descriptor = frame.Texture.descriptor; }

            internal bool Matches(CurrentBloomFogFrame current)
            {
                if (frame == null || current == null || !ReferenceEquals(frame.Camera, current.Camera)
                    || frame.Frame != current.Frame || frame.Publication != current.Publication
                    || frame.Texture != current.Texture || !current.Texture || !current.Texture.IsCreated()
                    || frame.TextureOrigin != current.TextureOrigin || !SameWords(frame.Ratio, current.Ratio)
                    || !SameWords(frame.EyeOffsets, current.EyeOffsets) || frame.FogValues.HasValue != current.FogValues.HasValue
                    || frame.FogValues.HasValue && !SameWords(frame.FogValues.Value, current.FogValues.Value)) return false;
                var actual = current.Texture.descriptor;
                return descriptor.width == actual.width && descriptor.height == actual.height
                    && descriptor.volumeDepth == actual.volumeDepth && descriptor.msaaSamples == actual.msaaSamples
                    && descriptor.dimension == actual.dimension && descriptor.graphicsFormat == actual.graphicsFormat
                    && descriptor.depthStencilFormat == actual.depthStencilFormat && descriptor.stencilFormat == actual.stencilFormat
                    && descriptor.mipCount == actual.mipCount && descriptor.shadowSamplingMode == actual.shadowSamplingMode
                    && descriptor.vrUsage == actual.vrUsage && descriptor.memoryless == actual.memoryless
                    && descriptor.useMipMap == actual.useMipMap && descriptor.autoGenerateMips == actual.autoGenerateMips
                    && descriptor.enableRandomWrite == actual.enableRandomWrite && descriptor.bindMS == actual.bindMS
                    && descriptor.useDynamicScale == actual.useDynamicScale && descriptor.useDynamicScaleExplicit == actual.useDynamicScaleExplicit;
            }
        }

        internal void PrepareCurrentBloomFog(ICurrentBloomFogSource provider, UniversalCameraData camera, TextureUVOrigin colorOrigin)
        {
            if (!contract.CurrentBloomFog) return;
            if (!diagnosticInputs || provider == null) throw new NotSupportedException("Current bloom needs its explicit observed producer.");
            var frame = provider.RequireBloomFogFrame(camera);
            ValidateBloomFrame(frame, camera, colorOrigin);
            bloomFrame = frame;
            bloomPublication = new BloomPublicationSnapshot(frame);
        }

        internal void ValidateCurrentBloomFog(ICurrentBloomFogSource provider, UniversalCameraData camera, TextureUVOrigin colorOrigin)
        {
            if (!contract.CurrentBloomFog) return;
            var frame = provider?.RequireBloomFogFrame(camera);
            ValidateBloomFrame(frame, camera, colorOrigin);
            if (!bloomPublication.Matches(frame))
                throw new NotSupportedException("The current bloom publication changed between input upload and submission. Reacquire its complete parameters and borrowed texture descriptor.");
        }

        private void ValidateBloomFrame(CurrentBloomFogFrame frame, UniversalCameraData camera, TextureUVOrigin colorOrigin)
        {
            if (frame == null || !ReferenceEquals(frame.Camera, camera) || frame.Frame != Time.frameCount || frame.Publication <= 0
                || !camera.camera || !frame.Texture || !frame.Texture.IsCreated() || frame.Texture.dimension != TextureDimension.Tex2D
                || frame.Texture.volumeDepth != 1 || frame.Texture.antiAliasing != 1 || frame.Texture.width <= 0 || frame.Texture.height <= 0
                || frame.TextureOrigin != colorOrigin)
                throw new NotSupportedException("Current bloom requires the actual same-camera/frame Texture2D publication with matching UV origin.");
            var offsets = frame.EyeOffsets;
            if (camera.xr.enabled)
            {
                if (camera.xr.viewCount != 2) throw new NotSupportedException("Current bloom requires the two physical source eyes.");
                var left = camera.GetProjectionMatrix(0); var right = camera.GetProjectionMatrix(1);
                // Current forward retains each eye's actual projection. Its shared ratio is the exact
                // game publication computed from the averaged projection, including asymmetric scales.
                if (contract.CurrentUrpForward?.UsesCurrentBloomFog == true)
                {
                    if (!FiniteBloom(left.m00) || !FiniteBloom(left.m01) || !FiniteBloom(left.m10) || !FiniteBloom(left.m11)
                        || !FiniteBloom(right.m00) || !FiniteBloom(right.m01) || !FiniteBloom(right.m10) || !FiniteBloom(right.m11))
                        throw new NotSupportedException("Current forward bloom needs finite actual source-eye projection scales and skew.");
                }
                else if (left.m00 != right.m00 || left.m01 != right.m01 || left.m10 != right.m10 || left.m11 != right.m11)
                    throw new NotSupportedException("The shared bloom ratio requires equal source-eye projection scales and skew.");
            }
            else if (offsets != Vector4.zero)
                throw new NotSupportedException("The single-view bloom producer must publish its actual zero eye offsets.");
            if (!FiniteBloom(frame.Ratio.x) || !FiniteBloom(frame.Ratio.y) || !FiniteBloom(offsets.x) || !FiniteBloom(offsets.y)
                || !FiniteBloom(offsets.z) || !FiniteBloom(offsets.w) || !FiniteBloom(2 * offsets.y)
                || offsets.x != -offsets.y || offsets.z != 0 || offsets.w != 0)
                throw new NotSupportedException("The original scalar bloom coordinates require finite symmetric horizontal eye offsets; vertical/asymmetric offsets need another adaptation.");
            if (source.HasProperty(PreviewMonoShaderContract.BloomEyeName) || source.HasProperty(PreviewMonoShaderContract.BloomRatioName)
                || source.HasProperty(PreviewMonoShaderContract.BloomTextureName))
                throw new NotSupportedException("Current bloom cannot replace a native source Material property.");
            if (contract.CurrentBloomNeedsFogValues)
            {
                if (!frame.FogValues.HasValue || !FiniteBloom(frame.FogValues.Value.x) || !FiniteBloom(frame.FogValues.Value.y)
                    || !FiniteBloom(frame.FogValues.Value.z) || !FiniteBloom(frame.FogValues.Value.w))
                    throw new NotSupportedException("Current bloom needs its initialized same-producer fog scalar publication.");
            }
        }

        private static bool FiniteBloom(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
