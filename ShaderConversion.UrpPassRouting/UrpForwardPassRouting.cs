using System;
using AssetsTools.NET;

namespace ShaderConversion.UrpPassRouting
{
    /// <summary>Opt-in metadata rewrites for caller-qualified compiled Shader passes.</summary>
    public static class UrpForwardPassRouting
    {
        private const int NormalPass = 0;
        private const uint VertexAndFragmentMask = (1u << 1) | (1u << 2);
        private const string LightMode = "LightMode";
        private const string ForwardBase = "ForwardBase";
        private const string UniversalForwardOnly = "UniversalForwardOnly";

        /// <summary>Routes the single executable ForwardBase pass in one subshader to UniversalForwardOnly.</summary>
        /// <param name="shader">The mutable Shader type tree from a converted copy, not the source archive.</param>
        /// <param name="subShaderIndex">Index of the subshader qualified by the caller.</param>
        /// <returns>True after rewriting one tag. False if there is no unique selected pass or the layout is unsupported.</returns>
        /// <remarks>
        /// A false result leaves the tree unchanged. Other subshaders, passes, and program data are not edited.
        /// This operation does not translate programs, supply lighting, or prove that a pass is suitable for URP.
        /// </remarks>
        public static bool TryRouteSingleForwardBase(AssetTypeValueField shader, int subShaderIndex)
        {
            if (shader == null || shader.IsDummy) return false;
            var subShaders = ArrayField(shader["m_ParsedForm"]["m_SubShaders"]);
            if (subShaders.IsDummy || (uint)subShaderIndex >= (uint)subShaders.Children.Count)
                return false;

            var passes = ArrayField(subShaders[subShaderIndex]["m_Passes"]);
            if (passes.IsDummy) return false;

            AssetTypeValueField? selected = null;
            foreach (var pass in passes.Children)
            {
                var type = pass["m_Type"];
                if (type.IsDummy || type.AsInt != NormalPass) continue;
                var tags = ArrayField(pass["m_State"]["m_Tags"]["tags"]);
                if (tags.IsDummy) continue;

                AssetTypeValueField? candidate = null;
                var lightModeCount = 0;
                foreach (var tag in tags.Children)
                {
                    var key = tag["first"];
                    if (key.IsDummy || !string.Equals(key.AsString, LightMode, StringComparison.OrdinalIgnoreCase))
                        continue;
                    lightModeCount++;
                    var value = tag["second"];
                    if (!value.IsDummy && string.Equals(value.AsString, ForwardBase, StringComparison.OrdinalIgnoreCase))
                        candidate = value;
                }

                if (candidate == null) continue;
                var programMask = pass["m_ProgramMask"];
                if (selected != null || lightModeCount != 1 || programMask.IsDummy
                    || (programMask.AsUInt & VertexAndFragmentMask) != VertexAndFragmentMask)
                    return false;
                selected = candidate;
            }
            if (selected == null) return false;
            selected.AsString = UniversalForwardOnly;
            return true;
        }

        private static AssetTypeValueField ArrayField(AssetTypeValueField field) =>
            field.IsDummy || field.TemplateField.IsArray ? field : field["Array"];
    }
}
