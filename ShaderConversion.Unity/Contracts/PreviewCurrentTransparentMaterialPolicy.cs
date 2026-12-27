using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    // This opt-in changes scheduling, never authored fragment or raster state.
    internal sealed class PreviewCurrentTransparentMaterialPolicy
    {
        private readonly int queue;
        private readonly Dictionary<string, float> controls;
        private PreviewCurrentTransparentMaterialPolicy(Material source, Dictionary<string, float> controls)
        { queue = source.renderQueue; this.controls = controls; }

        internal static PreviewCurrentTransparentMaterialPolicy Read(PreviewCurrentUrpForwardArtifact artifact,
            PreviewMonoShaderContract contract, Material source, IReadOnlyDictionary<string, bool> states)
        {
            if (!artifact.Proof.UsesUnshadowedCurrentInputs
                || source.renderQueue < RenderQueueRange.transparent.lowerBound || source.renderQueue > RenderQueueRange.transparent.upperBound
                || !states.TryGetValue("_ALPHAPREMULTIPLY_ON", out bool premultiplied) || !premultiplied
                || states.TryGetValue("_ALPHABLEND_ON", out bool blend) && blend
                || states.TryGetValue("_ALPHATEST_ON", out bool test) && test)
                throw new NotSupportedException("Stock transparent current forward requires an exact unshadowed premultiplied source cohort.");
            var state = artifact.SourceRasterState;
            var inactiveFog = RequireInactiveEngineFog(state, contract, source, states);
            var controls = new Dictionary<string, float>(StringComparer.Ordinal);
            float Property(string name)
            {
                int index = Enumerable.Range(0, source.shader.GetPropertyCount()).SingleOrDefault(i => source.shader.GetPropertyName(i) == name);
                if (!source.HasProperty(name) || source.shader.GetPropertyName(index) != name
                    || source.shader.GetPropertyType(index) != ShaderPropertyType.Float && source.shader.GetPropertyType(index) != ShaderPropertyType.Range)
                    throw new NotSupportedException("Transparent raster control has no exact native Float/Range property: " + name);
                float value = source.GetFloat(name);
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new NotSupportedException("Nonfinite transparent raster control: " + name);
                controls[name] = value; return value;
            }
            float Scalar(AssetTypeValueField field)
            {
                RequireFloatValue(field);
                string name = Get(field, "name").AsString;
                if (!string.IsNullOrEmpty(name) && name != "<noninit>") return Property(name);
                float value = Get(field, "val").AsFloat;
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new NotSupportedException("Nonfinite literal transparent raster state.");
                return value;
            }
            var rt = Get(state, "rtBlend0");
            if (Property("_Mode") != 3f || Scalar(Get(rt, "srcBlend")) != (float)BlendMode.One
                || Scalar(Get(rt, "destBlend")) != (float)BlendMode.OneMinusSrcAlpha || Scalar(Get(state, "zWrite")) != 0f)
                throw new NotSupportedException("Stock transparent current forward requires authored premultiplied One/OneMinusSrcAlpha and ZWrite Off.");
            // Retain every property-controlled raster decision, including alpha blending,
            // stencil and culling. Literal values stay authenticated by the artifact proof.
            void Visit(AssetTypeValueField field)
            {
                if (inactiveFog.Any(node => ReferenceEquals(node, field))) return;
                if (field.TemplateField.Type == "SerializedShaderFloatValue") { Scalar(field); return; }
                var name = field.Children.FirstOrDefault(child => child.FieldName == "name");
                var value = field.Children.FirstOrDefault(child => child.FieldName == "val");
                if (value != null && name != null)
                    throw new NotSupportedException("Unqualified serialized transparent raster-value type: " + field.TemplateField.Type);
                if (field.TemplateField.Type == "SerializedShaderVectorValue" && name != null
                    && !string.IsNullOrEmpty(name.AsString) && name.AsString != "<noninit>")
                    throw new NotSupportedException("Named vector raster state requires its own exact native property contract: " + name.AsString);
                foreach (var child in field.Children) Visit(child);
            }
            Visit(state);
            var policy = new PreviewCurrentTransparentMaterialPolicy(source, controls); policy.Validate(source, null); return policy;
        }
        internal void Validate(Material source, Material copy)
        {
            if (!source || source.renderQueue != queue || !source.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON")
                || source.IsKeywordEnabled("_ALPHABLEND_ON") || source.IsKeywordEnabled("_ALPHATEST_ON")
                || copy && (copy.renderQueue != queue || !copy.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON")))
                throw new NotSupportedException("The exact stock transparent queue or authored alpha feature changed; drain and resolve again. "
                    + Describe(source, copy));
            foreach (var pair in controls)
                if (!source.HasProperty(pair.Key) || source.GetFloat(pair.Key) != pair.Value
                    || copy && (!copy.HasProperty(pair.Key) || copy.GetFloat(pair.Key) != pair.Value))
                    throw new NotSupportedException("An authenticated transparent raster control changed: " + pair.Key
                        + ", expected=" + pair.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ". " + Describe(source, copy));
            // Color is ordinary Material data, not a fixed raster control. Preserve its
            // actual alpha on refresh; no opaque-alpha rewrite or lifetime freeze.
            if (source.HasProperty("_Color"))
            {
                var color = source.GetColor("_Color");
                if (float.IsNaN(color.a) || float.IsInfinity(color.a)) throw new NotSupportedException("Transparent source alpha is nonfinite.");
            }
        }
        internal void ValidatePublication(Material source, Material copy, bool publishedLiveValue = false)
        {
            Validate(source, copy);
            if (!publishedLiveValue && source.HasProperty("_Color") && (!copy || !copy.GetColor("_Color").Equals(source.GetColor("_Color"))))
                throw new NotSupportedException("The transparent submission lost its current native source RGBA value.");
        }
        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["Queue"] = queue, ["RasterControls"] = new Dictionary<string, float>(controls),
            ["SourceAlphaRewritten"] = false, ["WholeReportAdmission"] = false,
            ["InactiveEngineFogMetadataPreserved"] = true,
            ["Submission"] = "ExactStockTransparentContinuation", ["Geometry"] = "StaticMeshRenderer" };
        private string Describe(Material source, Material copy)
            => "expectedQueue=" + queue + "; " + DescribeMaterial("source", source) + "; " + DescribeMaterial("privateCopy", copy);
        private static string DescribeMaterial(string role, Material material)
        {
            if (!material) return role + "=<null-or-destroyed>";
            string Scalar(string name) => material.HasProperty(name)
                ? material.GetFloat(name).ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "<absent>";
            return role + "[id=" + material.GetInstanceID() + ",shaderId=" + (material.shader ? material.shader.GetInstanceID() : 0)
                + ",queue=" + material.renderQueue + ",premultiplied=" + material.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON")
                + ",blend=" + material.IsKeywordEnabled("_ALPHABLEND_ON") + ",test=" + material.IsKeywordEnabled("_ALPHATEST_ON")
                + ",mode=" + Scalar("_Mode") + ",srcBlend=" + Scalar("_SrcBlend") + ",dstBlend=" + Scalar("_DstBlend")
                + ",zWrite=" + Scalar("_ZWrite") + "]";
        }
        private static AssetTypeValueField[] RequireInactiveEngineFog(AssetTypeValueField state,
            PreviewMonoShaderContract contract, Material source, IReadOnlyDictionary<string, bool> states)
        {
            var fogNames = new HashSet<string>(new[] { "unity_FogStart", "unity_FogEnd", "unity_FogDensity", "unity_FogColor", "unity_FogParams" }, StringComparer.Ordinal);
            var fogMode = Get(state, "fogMode");
            if (fogMode.TemplateField.ValueType != AssetValueType.Int32 || fogMode.Children.Count != 0 || fogMode.AsInt != -1
                || states.Any(pair => pair.Value && new[] { "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" }.Contains(pair.Key))
                || contract.Buffers.Any(bank => bank.Name == "UnityFog" || bank.Fields.Any(field => fogNames.Contains(field.Name)))
                || Enumerable.Range(0, source.shader.GetPropertyCount()).Any(index => fogNames.Contains(source.shader.GetPropertyName(index))))
                throw new NotSupportedException("Transparent current forward has active, authored or consumed fog state requiring a separate producer.");
            var result = new List<AssetTypeValueField>();
            foreach (string field in new[] { "fogStart", "fogEnd", "fogDensity" })
            {
                var node = Get(state, field); RequireFloatValue(node);
                if (Get(node, "name").AsString != "unity_Fog" + field.Substring(3) || Get(node, "val").AsFloat != 0f)
                    throw new NotSupportedException("Unqualified inactive engine fog metadata at exact state path: " + field);
                result.Add(node);
            }
            var color = Get(state, "fogColor");
            if (color.TemplateField.Type != "SerializedShaderVectorValue" || color.Children.Count != 5
                || Get(color, "name").TemplateField.ValueType != AssetValueType.String || Get(color, "name").AsString != "unity_FogColor")
                throw new NotSupportedException("Unqualified inactive engine fog color metadata.");
            foreach (string component in new[] { "x", "y", "z", "w" })
            {
                var node = Get(color, component); RequireFloatValue(node);
                if (Get(node, "name").AsString != "<noninit>" || Get(node, "val").AsFloat != 0f)
                    throw new NotSupportedException("Inactive engine fog color has authored or noncanonical component state.");
            }
            result.Add(color); return result.ToArray();
        }
        private static void RequireFloatValue(AssetTypeValueField field)
        {
            if (field.TemplateField.Type != "SerializedShaderFloatValue" || field.Children.Count != 2
                || Get(field, "val").TemplateField.ValueType != AssetValueType.Float || Get(field, "val").Children.Count != 0
                || Get(field, "name").TemplateField.ValueType != AssetValueType.String || Get(field, "name").Children.Count != 0)
                throw new NotSupportedException("Malformed serialized transparent Float raster state: " + field.FieldName);
        }
        private static AssetTypeValueField Get(AssetTypeValueField parent, string name)
            => parent.Children.SingleOrDefault(child => child.FieldName == name) ?? throw new InvalidOperationException("Missing transparent source field: " + name);
    }
}
