using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        private static readonly string[] DirectionalAdditiveLightSelectors = { "DIRECTIONAL", "DIRECTIONAL_COOKIE", "POINT", "POINT_COOKIE", "SPOT" };

        /// <summary>Reads an explicit ordered camera/ForwardAdd family with a separately owned current realtime directional-light producer.</summary>
        /// <param name="bytes">Unchanged converted archive retaining complete source programs and local owners.</param>
        /// <param name="report">Exact complete associated conversion report.</param>
        /// <param name="cameraPassIndices">Nonempty original pass indices in strictly increasing authored order.</param>
        /// <returns>A scoped family; original Material/Shader/Mesh ownership and current light/renderer/frame validation remain required.</returns>
        /// <remarks>Only directional, realtime, unshadowed, cookie-free additional lights are supported. The exact disabled-LPPV consumer
        /// maps actual unoccluded factor1 to a canonical selector; it does not reconstruct native words. Original passes are never deleted.
        /// ResolveSourceControlGeometry and RegisterSourceControlGeometryPreview retain the existing exact original slot and lifetime contract.</remarks>
        /// <exception cref="System.IO.InvalidDataException">Replay, ownership, pass order or selected source shape disagrees.</exception>
        /// <exception cref="NotSupportedException">An input or current light/renderer producer is unsupported.</exception>
        public static PreviewMaterialPassFamily ReadSourceControlDirectionalAdditiveMaterialPassFamily(byte[] bytes,
            ShaderConversionReport report, IReadOnlyList<int> cameraPassIndices)
            => ReadSourceControlGeometryMaterialPassFamily(bytes, report, cameraPassIndices, null, true);

        private static SourceControlGeometryPreviewProof CreateSourceControlCameraProof(AssetTypeValueField tree, ShaderConversionReport report,
            string version, int passIndex, bool directionalAdditive)
        {
            var passes = Items(Items(Get(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes");
            Require(passIndex >= 0 && passIndex < passes.Count, "Source-control pass is outside its exact original subshader.");
            bool additive = Items(Get(Get(passes[passIndex], "m_State"), "m_Tags"), "tags").Any(tag =>
                Get(tag, "first").AsString.Equals("LightMode", StringComparison.OrdinalIgnoreCase)
                && Get(tag, "second").AsString.Equals("ForwardAdd", StringComparison.OrdinalIgnoreCase));
            return directionalAdditive && additive ? SourceControlGeometryPreviewProof.CreateDirectionalAdditive(tree, report, version, passIndex)
                : SourceControlGeometryPreviewProof.Create(tree, report, version, passIndex);
        }
        private static MaterialFeatureCohorts DirectionalAdditiveCohorts(MaterialFeatureCohorts source)
        {
            var selected = source.States.Where(states => states.TryGetValue("DIRECTIONAL", out bool value) && value
                && DirectionalAdditiveLightSelectors.Where(key => key != "DIRECTIONAL").All(key => !states.TryGetValue(key, out bool enabled) || !enabled)).ToArray();
            Require(selected.Length != 0, "Directional additive has no complete selected target selector cohort.");
            return new MaterialFeatureCohorts { Features = source.Features, States = selected, RetainsInstancing = false };
        }
        private static IReadOnlyDictionary<string, bool> DirectionalAdditiveSourceStates(IReadOnlyDictionary<string, bool> target)
            => target.ToDictionary(pair => pair.Key, pair => !DirectionalAdditiveLightSelectors.Contains(pair.Key) && pair.Value, StringComparer.Ordinal);
        private static IReadOnlyDictionary<string, bool> DirectionalAdditiveTargetStates(IReadOnlyDictionary<string, bool> source)
        {
            Require(source.ContainsKey("DIRECTIONAL") && DirectionalAdditiveLightSelectors.All(key => !source.TryGetValue(key, out bool enabled) || !enabled),
                "The additive producer requires unchanged disabled source light selectors; only the owned draw selects its current directional cohort.");
            var target = source.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal); target["DIRECTIONAL"] = true; return target;
        }
        internal bool SourceControlDirectionalField(string buffer, Field field) => SourceControlGeometry?.DirectionalAdditive != null
            && (SourceControlGeometry.DirectionalAdditive.SuppliesDisabledVolume(buffer, field.Name, field.Offset, field.Components, field.Rows, field.ArraySize, field.Type)
                || SourceControlGeometry.DirectionalAdditive.SuppliesUnoccludedSelector(buffer, field.Name, field.Offset, field.Components, field.Rows, field.ArraySize, field.Type));
    }
}
