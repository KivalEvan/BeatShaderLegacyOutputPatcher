using System;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal sealed partial class PreviewMonoBindings
    {
        private Color? retainedStockColor;
        private static readonly string[] RetainedCaptureUnsupportedSelectors = {
            "UNITY_SINGLE_PASS_STEREO", "STEREO_MULTIVIEW_ON", "INSTANCING_ON", "PROCEDURAL_INSTANCING_ON", "DOTS_INSTANCING_ON" };
        internal GraphicsBuffer[] RetainedCaptureBuffers() => buffers.Select(buffer => buffer.Gpu).ToArray();
        internal void ApplyRetainedStockColor(Color value)
        {
            var publication = contract.PreparedNamedCaptureSlot?.RetainedPublication;
            if (publication == null) throw new NotSupportedException("Private stock tint needs its exact capture publication.");
            publication.ValidateLive(Copy);
            Copy.SetColor(RetainedStockMaterialUse.ColorPropertyId, value);
            retainedStockColor = Copy.GetColor(RetainedStockMaterialUse.ColorPropertyId);
        }
        internal void ValidateRetainedCaptureLive()
        {
            contract.PreparedNamedCaptureSlot.RetainedPublication.ValidateLive(Copy);
            if (!Copy.IsKeywordEnabled(SupportContract.Keyword) || !Copy.IsKeywordEnabled("STEREO_INSTANCING_ON"))
                throw new NotSupportedException("Prepared stock capture lost its exact effective non-object-instanced camera selectors.");
            foreach (string name in RetainedCaptureUnsupportedSelectors)
                if (Copy.IsKeywordEnabled(name) || Shader.IsKeywordEnabled(name))
                    throw new NotSupportedException("Prepared stock capture acquired another effective camera/object selector: " + name + ".");
        }
    }
}
