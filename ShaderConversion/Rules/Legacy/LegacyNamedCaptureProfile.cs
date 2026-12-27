using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static class LegacyNamedCaptureProfile
    {
        internal const string StereoAlias = "_ShaderConversion_OriginalNamedCaptureStereo_1056";

        internal static RuntimeNativeTexturePlan Texture(string capture, int dimension)
        {
            Require(dimension == 2, "Original named capture requires its compiled Texture2D view");
            return new RuntimeNativeTexturePlan(capture, dimension,
                "UNFULFILLED original named capture Texture2D. Preserve the capture identified by the initial serialized pass, its actual prior pixels, packed eye correspondence, view, format, dimensions, orientation, mip contents, sampler, first-object timing and lifetime. Retain the original sampling arithmetic and packing values; do not use a URP opaque copy, texture array, per-eye replacement, default or inferred resource. A binding name does not prove native identity or delivery.");
        }

        internal static string TexelValue(string capture, RuntimeBufferParameter field)
        {
            Require(field.ComponentCount == 4 && field.ArrayCount == 0 && field.NumericType == UnityShaderNumericType.Float32,
                "Original named capture texel size requires one Float32 vector4");
            return "UNFULFILLED original " + capture + "_TexelSize vector associated with the exact named capture. Preserve all four source words and native material/renderer/global precedence, including signs, dimensions and orientation. Do not recompute reciprocals, resize for an eye, supply defaults or replace the containing mixed group. Capture identity, producer, timing and GPU delivery remain unverified.";
        }

        internal static RuntimeNativeTexturePlan DeclaredTexture(string capture, int dimension,
            int subshader, IReadOnlyList<int> producerPasses)
        {
            var original = Texture(capture, dimension);
            return new RuntimeNativeTexturePlan(capture, dimension,
                original.RequiredValue + DeclaredProducerDetail(subshader, producerPasses));
        }

        internal static string DeclaredTexelValue(string capture, RuntimeBufferParameter field,
            int subshader, IReadOnlyList<int> producerPasses)
            => TexelValue(capture, field) + DeclaredProducerDetail(subshader, producerPasses);

        private static string DeclaredProducerDetail(int subshader, IReadOnlyList<int> producerPasses)
            => " This input matches only the already preceding named capture declarations in this original Shader's SubShader"
                + subshader.ToString(CultureInfo.InvariantCulture) + " at ordered pass indexes["
                + string.Join(",", producerPasses.Select(index => index.ToString(CultureInfo.InvariantCulture)))
                + "]. Every declaration remains retained in its original position and with its complete original bytes. "
                + "A later declaration of another name does not replace this input. Repeated same-name declarations remain distinct source records; "
                + "their original native first-object/camera-frame resolution and resource lifetime are unfulfilled, not inferred from source order. "
                + "This identity evidence supplies no capture, pixels, default, host/global resource, shader-name lookup or runtime admission.";

        internal static RuntimeBufferPlan StereoBuffer(IReadOnlyList<AssetTypeValueField> vectors,
            IReadOnlyList<AssetTypeValueField> matrices, Func<long, string> name, BufferBindingEdit edit)
        {
            var fields = vectors.Concat(matrices).Select(p =>
            {
                string semantic = name(Number(p, "m_NameIndex"));
                Require(edit.ParameterOffsets.TryGetValue(semantic, out var offset) && offset.HasValue,
                    "Named capture stereo field lacks a preserved destination");
                bool matrix = matrices.Contains(p);
                return new RuntimeBufferParameter(semantic, offset.Value, matrix ? 4 : (int)Number(p, "m_Dim"),
                    matrixRows: matrix ? 4 : 0, arrayCount: 2);
            }).ToList().AsReadOnly();
            return new RuntimeBufferPlan("UnityStereoGlobals", StereoAlias, 1056, fields, RuntimeBufferLifetime.Draw);
        }

        internal static ShaderRuntimeRequirement PackedStereoRequirement(string capture, string alias, int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalNamedCaptureSourceRetention", capture,
                "UNFULFILLED original named capture stereo values for private draw alias " + alias + ". "
                + "Retain the complete original1088-byte UnityStereoGlobals group, every word, unread component and padding for the associated capture/draw lifetime. "
                + "Populate this alias only by direct copies of the declared source fields using the exact source/target row mappings in its associated OriginalStereoSourceCopy descriptor. "
                + "Preserve original Float32 bits, both array elements, real scale/offset values, packing arithmetic and actual source-eye/viewport/capture correspondence. "
                + "The original named capture identity, prior pixels, producer, first-object timing and lifetime remain independent unfulfilled obligations. "
                + "Never infer packing, reconstruct matrices/camera values, substitute a different capture or host stereo buffer, overwrite source padding or admit runtime registration. "
                + "No native snapshotter, source value producer, capture or GPU delivery service is supplied.", subshader, pass);

        internal static ShaderRuntimeRequirement StereoRequirement(string capture, int subshader, int pass)
            => new ShaderRuntimeRequirement("OriginalNamedCaptureSourceRetention", capture,
                "UNFULFILLED original named capture stereo values. Retain the complete original1088-byte UnityStereoGlobals group, every word, unread component and padding for the associated capture/draw lifetime. Populate the private draw alias only by direct copies of the reported source fields: scaleOffset1056->0, V128->256, invV256->384, VP384->512, projection512->768, inverseProjection640->896, cameraPos1024->1024; preserve each two-eye array's element stride and Float32 bits. Copy only fields present in this report and zero only unlisted destination padding. Preserve original packing arithmetic and actual eye/viewport/capture correspondence. Never infer packing, reconstruct matrices/camera values, overwrite source padding, bind this private alias as a host stereo buffer or admit runtime registration. No native snapshotter, value producer or delivery service is supplied.",
                subshader, pass);
    }
}
