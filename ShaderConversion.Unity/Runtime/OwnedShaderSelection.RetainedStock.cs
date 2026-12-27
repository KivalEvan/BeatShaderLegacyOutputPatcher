using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    internal sealed partial class OwnedShaderSelection
    {
        private readonly RetainedStockMaterialUse stockProjection;
        private readonly Camera stockCamera;
        private readonly bool stockStereo;
        private int stockVertexMatches, stockFragmentMatches;
        internal Material StockOriginalProbe => originalProbe;
        internal Material StockPrivateProbe => probe;

        internal static OwnedShaderSelection CreateRetainedStockStereo(Material copy, RetainedStockMaterialUse use,
            Camera camera, Action<Object> destroy)
        {
            var projection = use.Shader; var selection = projection.PreparedShader.StereoSelection;
            Require(selection != null && ReferenceEquals(selection.Report, projection.Report) && camera
                && copy && copy != use.Source && copy.shader == projection.PrivateShader
                && (copy.hideFlags & HideFlags.HideAndDontSave) == HideFlags.HideAndDontSave,
                "Retained stock stereo selection needs its exact source/private projection and owned per-view copy.");
            var guard = new OwnedShaderSelection(copy, projection.Report, destroy, stock: use, stockCamera: camera);
            try
            {
                guard.probe = new Material(projection.PrivateShader) { hideFlags = HideFlags.HideAndDontSave };
                guard.originalProbe = new Material(projection.OriginalShader) { hideFlags = HideFlags.HideAndDontSave };
                if (selection.FixedDirectional) SetKeyword(copy, "DIRECTIONAL", true);
                SetKeyword(copy, Sps, false); SetKeyword(copy, Multiview, false); SetKeyword(copy, Spi, guard.stockStereo);
                guard.Validate(camera);
                guard.SetPreparedValidationState(new PreparedRegistrationValidation());
                return guard;
            }
            catch { guard.Dispose(); throw; }
        }

        internal void ApproveRetainedStockStereo(PreparedShaderValidationPolicy policy)
        {
            Require(stockProjection != null && preparedValidation != null, "Only an admitted projected stereo selection can be approved.");
            preparedValidation.Approve(policy);
        }

        private void ValidateRetainedStockStereo(Camera camera, bool? activeStereo)
        {
            bool stereo = activeStereo ?? camera.stereoEnabled;
            Require(camera == stockCamera && camera.stereoEnabled == stockStereo && stereo == stockStereo && (!stereo || XRSettings.enabled
                    && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced),
                "A projected stereo copy lost its immutable admitted camera/MONO-or-SPI mode; retire and re-admit.");
            Require(stockProjection.Source && stockProjection.Source.shader == stockProjection.Shader.OriginalShader
                && material && material.shader == stockProjection.Shader.PrivateShader
                && probe && probe.shader == shader && originalProbe && originalProbe.shader == stockProjection.Shader.OriginalShader,
                "Retained stock stereo source, private Material or independent native probe lost its live identity.");
            if (stockProjection.Shader.PreparedShader.StereoSelection.StaticDraw != null)
                Require(!material.enableInstancing && !Shader.IsKeywordEnabled("INSTANCING_ON") && !material.IsKeywordEnabled("INSTANCING_ON"),
                    "The private stereo draw cannot select an original object-instanced program.");
            Require(!Shader.IsKeywordEnabled(Sps) && !Shader.IsKeywordEnabled(Multiview)
                && material.IsKeywordEnabled(SupportContract.Keyword) && material.IsKeywordEnabled(Spi) == stockStereo
                && !material.IsKeywordEnabled(Sps) && !material.IsKeywordEnabled(Multiview),
                "Retained stock stereo selection cannot execute an original unmarked/SPS/multiview mode.");
            int vertices = 0, fragments = 0;
            var mode = stockStereo ? OriginalShaderStereoMode.Sps : OriginalShaderStereoMode.Mono;
            foreach (var stage in selectors)
            {
                if (stage.Mode != mode) continue;
                for (int index = 0; index < stage.Globals.Length; index++)
                {
                    string name = stage.Globals[index]; bool global = Shader.IsKeywordEnabled(name);
                    bool selected = global || material.IsKeywordEnabled(name);
                    bool fixedDirection = stockProjection.Shader.PreparedShader.StereoSelection.FixedDirectional && name == "DIRECTIONAL";
                    Require(selected == (fixedDirection || global || stockProjection.Source.IsKeywordEnabled(name)),
                        "A retained source changed the effective feature state of its stable private copy; retire and re-admit.");
                    stage.CurrentGlobals[index] = selected;
                }
                for (int index = 0; index < stage.Locals.Length; index++)
                {
                    string name = stage.Locals[index]; bool selected = material.IsKeywordEnabled(name);
                    Require(selected == stockProjection.Source.IsKeywordEnabled(name),
                        "A retained source changed a local feature of its stable private copy; retire and re-admit.");
                    stage.CurrentLocals[index] = selected;
                }
                int count = 0;
                for (int index = 0; index < stage.Records.Length; index++)
                    if (SameStates(stage.CurrentGlobals, stage.GlobalStates[index]) && SameStates(stage.CurrentLocals, stage.LocalStates[index])) count++;
                Require(count != 0, "The actual projected mode/feature conjunction has no complete appended compatibility stage.");
                if (stage.Stage == "Vertex") vertices += count; else if (stage.Stage == "Fragment") fragments += count;
            }
            Require(vertices != 0 && fragments != 0, "Projected stereo selection lost its complete appended vertex/fragment family.");
            stockVertexMatches = vertices; stockFragmentMatches = fragments;
            if (preparedValidation?.RequiresStructuralValidation != false)
            { SynchronizeProbeKeywords(); ValidateNativeMetadata(); }
            RecordCameraSelection(camera, activeStereo, stereo);
        }

        private void ValidateRetainedStockStereoNativeMetadata()
        {
            var projection = stockProjection.Shader; projection.Validate();
            var receipt = projection.PreparedShader.StereoSelection;
            Require(receipt != null && ReferenceEquals(receipt.Report, report) && ReferenceEquals(receipt.Modes, stereoModes)
                && receipt.SourceShaderSha256 == projection.PreparedShader.SourceShaderSha256,
                "Projected stereo selection lost its exact archive-authenticated source/report receipt.");
            foreach (string name in stereoModes.Stages.SelectMany(stage => stage.GlobalKeywords.Concat(stage.LocalKeywords))
                .Concat(new[] { SupportContract.Keyword }).Distinct(StringComparer.Ordinal))
            {
                var originalKeyword = projection.OriginalShader.keywordSpace.FindKeyword(name);
                var privateKeyword = projection.PrivateShader.keywordSpace.FindKeyword(name);
                Require(originalKeyword.isValid && privateKeyword.isValid && originalKeyword.type == privateKeyword.type
                    && originalKeyword.isOverridable == privateKeyword.isOverridable,
                    "A target stereo/feature selector lost its exact native source/private declaration.");
            }
            foreach (string name in keywordNames) SetKeyword(originalProbe, name, stockProjection.Source.IsKeywordEnabled(name));
            Require(projection.OriginalShader.subshaderCount == 1 && projection.PrivateShader.subshaderCount == 1
                && stockProjection.Source.passCount == 1 && material.passCount == 1 && originalProbe.passCount == 1 && probe.passCount == 1
                && stockProjection.Source.GetPassName(0) == originalProbe.GetPassName(0)
                && material.GetPassName(0) == probe.GetPassName(0), "Projected stereo native probes lost the complete sole source/private pass.");
            var sourceTag = new ShaderTagId(projection.PreparedShader.SourceLightModeTagName);
            Require(string.Equals(originalProbe.shader.FindPassTagValue(0, 0, sourceTag).name ?? "", projection.PreparedShader.SourceLightMode, StringComparison.OrdinalIgnoreCase)
                && probe.shader.FindPassTagValue(0, 0, lightModeTag) == new ShaderTagId(projection.LightMode),
                "Projected stereo native selection lost its authenticated source route or private color tag.");
            foreach (var route in nativeRoutes)
                Require((route.SubShaderIndex ?? 0) == 0 && (route.PassIndex ?? 0) == 0
                    && string.Equals(route.BindingName, projection.PreparedShader.SourceLightMode, StringComparison.OrdinalIgnoreCase),
                    "Projected stereo source routing differs from its complete report.");
        }

        private static string[] CompleteFeatureKeywords(IEnumerable<IReadOnlyList<string>> records)
            => records.SelectMany(record => record).Where(name => !IsStereoKeyword(name))
                .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();

        internal static void ValidateRetainedStockStereoRaster(UniversalCameraData camera)
        {
            bool stereo = camera.xr.enabled;
            Require(camera.camera.stereoEnabled == stereo && (!stereo || camera.xr.singlePassEnabled && camera.xr.viewCount == 2
                && !SystemInfo.supportsMultiview && XRSettings.enabled
                && XRSettings.stereoRenderingMode == XRSettings.StereoRenderingMode.SinglePassInstanced),
                "Retained stock stereo selection requires the actual MONO or two-view single-pass-instanced raster camera.");
        }

        // Global keywords are queued URP camera state. A CPU read cannot prove
        // their value at DrawRendererList; own this same-command-stream baseline.
        internal static void BindRetainedStockStereoRaster(RasterCommandBuffer command, bool stereo)
        {
            command.DisableShaderKeyword(Sps);
            command.SetKeyword(SinglepassKeywords.STEREO_MULTIVIEW_ON, false);
            command.SetKeyword(SinglepassKeywords.STEREO_INSTANCING_ON, stereo);
        }

        private static bool SameStates(bool[] first, bool[] second)
        {
            for (int index = 0; index < first.Length; index++) if (first[index] != second[index]) return false;
            return true;
        }
    }
}
