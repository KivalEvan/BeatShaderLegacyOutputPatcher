using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderConversion.Unity
{
    /// <summary>Provenance for a native Material copied here with only its _Color value changed.</summary>
    /// <remarks>Create and use on Unity's main thread outside rendering. The caller owns Material and must destroy it after registration release,
    /// keeping the borrowed original alive until then. The original must remain unchanged. Ordinary copies allow no further edits,
    /// except their name. A live tint copy additionally allows <see cref="SetLiveTint"/>.
    /// The requested tint is passed unchanged to one SetColor call. For a uniquely declared native Color/Vector property, the immediate GetColor result
    /// is the applied-state witness and later reads must match its bits exactly; other property types retain the requested-value comparison.
    /// This witness qualifies only an exact stored owner's unaffected input-absence proof; it does not establish Shader/report identity or supply original global providers.</remarks>
    public sealed class PreviewMaterialColorCopy
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private readonly Shader shader;
        private readonly Color requestedColor, appliedColor;
        private readonly bool liveOwnedColor;
        private readonly bool hasColorOverride;
        private readonly int[] properties;
        private readonly ShaderPropertyType[] types;
        private readonly string[] keywords;
        /// <summary>The borrowed original used to establish exact stored-owner provenance; keep it alive and unchanged through registration release.</summary>
        public Material Original { get; }
        /// <summary>The caller-owned native copy; assign it to the intended renderer slot and retain it until registration release.</summary>
        public Material Material { get; }

        private PreviewMaterialColorCopy(Material original, Color color, Action<Material> created = null)
        {
            Original = original; shader = original.shader; requestedColor = color; hasColorOverride = true;
            properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyNameId).ToArray();
            types = Enumerable.Range(0, properties.Length).Select(shader.GetPropertyType).ToArray();
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            Material = new Material(original);
            try
            {
                created?.Invoke(Material);
                Material.SetColor("_Color", color);
                int colorIndex = Array.IndexOf(properties, Shader.PropertyToID("_Color"));
                // SetColor/GetColor need not round-trip input bits. Snapshot only the
                // documented Color/Vector domain; other types retain the prior requirement.
                appliedColor = colorIndex >= 0 && Array.LastIndexOf(properties, properties[colorIndex]) == colorIndex
                    && (types[colorIndex] == ShaderPropertyType.Color || types[colorIndex] == ShaderPropertyType.Vector)
                    ? Material.GetColor("_Color") : color;
                Validate();
            }
            catch { UnityEngine.Object.Destroy(Material); throw; }
        }

        /// <summary>Copies an exact borrowed native Material and applies _Color, retaining immutable copy provenance.</summary>
        /// <param name="original">Live source with an exposed _Color property. The existing GetColor/SetColor tint behavior is retained; names and same-Shader aliases cannot establish stored identity.</param>
        /// <param name="color">The consumer's runtime tint, passed unchanged to SetColor. Its native readback can differ in representation; all other copied values and selectors remain unchanged.</param>
        /// <returns>A witness and caller-owned copy. This operation does not change original.</returns>
        /// <exception cref="ArgumentException">The source or its _Color property is unavailable.</exception>
        public static PreviewMaterialColorCopy Create(Material original, Color color)
            => Create(original, color, null);

        /// <summary>Copies the original and reports the actual new Material before applying its color override.</summary>
        /// <remarks>The callback can acquire creation-boundary runtime associations. Retain those handles even if this call fails;
        /// failure destroys the new Material but does not release caller-owned associations. Other property and selector changes still reject.</remarks>
        public static PreviewMaterialColorCopy Create(Material original, Color color, Action<Material> created)
        {
            if (!original || !original.shader) throw new ArgumentException("A live original Material and Shader are required.", nameof(original));
            if (!original.HasProperty("_Color"))
                throw new ArgumentException("The original Material requires an exposed _Color property.", nameof(original));
            return new PreviewMaterialColorCopy(original, color, created);
        }

        /// <summary>Creates an authenticated copy whose _Color may change without replacing the Material.</summary>
        /// <remarks>Prepare before the first draw. Retain the original and caller-owned copy until registration release.
        /// Only a unique native Color or Vector _Color is accepted. Do not mutate other properties or selectors.</remarks>
        public static PreviewMaterialColorCopy CreateWithLiveTint(Material original)
        {
            if (!original || !original.shader) throw new ArgumentException("A live original Material and Shader are required.", nameof(original));
            var copy = new Material(original);
            try { return Borrow(original, copy); }
            catch { UnityEngine.Object.Destroy(copy); throw; }
        }

        /// <summary>Applies the current consuming object's tint without changing its registered Material identity.</summary>
        /// <remarks>Use on the main thread before the affected camera records its draw.</remarks>
        public void SetLiveTint(Color color)
        {
            if (!liveOwnedColor || !Material) throw new InvalidOperationException("A live tint copy is required.");
            Material.SetColor(ColorId, color);
        }

        // Only a source-bound creation-boundary association may borrow a caller copy. Public Create
        // keeps owning the allocation and immutable tint. This internal witness follows only _Color,
        // which the existing upload/submission CRC boundary snapshots each frame.
        internal static PreviewMaterialColorCopy Borrow(Material original, Material copy)
        {
            if (!original || !copy || original == copy || !original.shader || !original.HasProperty("_Color"))
                throw new ArgumentException("A distinct exact original/caller-copy pair with _Color is required.");
            int[] colors = Enumerable.Range(0, original.shader.GetPropertyCount()).Where(index => original.shader.GetPropertyName(index) == "_Color").ToArray();
            if (colors.Length != 1 || original.shader.GetPropertyType(colors[0]) != ShaderPropertyType.Color
                && original.shader.GetPropertyType(colors[0]) != ShaderPropertyType.Vector)
                throw new NotSupportedException("Live owned _Color requires its unique native Color/Vector declaration.");
            return new PreviewMaterialColorCopy(original, copy, true);
        }

        internal static PreviewMaterialColorCopy BorrowUnchanged(Material original, Material copy)
        {
            if (!original || !copy || original == copy || !original.shader || original.HasProperty("_Color"))
                throw new ArgumentException("A distinct exact original/caller-copy pair without _Color is required.");
            return new PreviewMaterialColorCopy(original, copy, false);
        }

        private PreviewMaterialColorCopy(Material original, Material copy, bool colorOverride)
        {
            Original = original; Material = copy; shader = original.shader;
            hasColorOverride = liveOwnedColor = colorOverride;
            requestedColor = appliedColor = colorOverride ? copy.GetColor("_Color") : default;
            properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyNameId).ToArray();
            types = Enumerable.Range(0, properties.Length).Select(shader.GetPropertyType).ToArray();
            keywords = shader.keywordSpace.keywords.Select(keyword => keyword.name).ToArray();
            Validate();
        }

        internal void Validate()
        {
            if (!Original || !Material || Original.shader != shader || Material.shader != shader)
                throw new NotSupportedException("Runtime color copy lost its exact original Material/Shader provenance.");
            if ((hasColorOverride && !liveOwnedColor && !Same(Material.GetColor("_Color"), appliedColor)) || Original.enableInstancing != Material.enableInstancing
                || Original.renderQueue != Material.renderQueue || Original.doubleSidedGI != Material.doubleSidedGI
                || Original.globalIlluminationFlags != Material.globalIlluminationFlags)
                throw new NotSupportedException("Runtime color copy changed beyond its declared _Color override. " + DescribeMismatch());
            foreach (string keyword in keywords)
                if (Original.IsKeywordEnabled(keyword) != Material.IsKeywordEnabled(keyword))
                    throw new NotSupportedException("Runtime color copy changed an original feature selector: " + keyword + ".");
            for (int pass = 0; pass < Original.passCount; pass++)
            {
                string name = Original.GetPassName(pass);
                if (Original.GetShaderPassEnabled(name) != Material.GetShaderPassEnabled(name))
                    throw new NotSupportedException("Runtime color copy changed an original pass selector: " + name + ".");
            }
            int colorId = Shader.PropertyToID("_Color");
            for (int index = 0; index < properties.Length; index++)
            {
                int id = properties[index];
                if (hasColorOverride && id == colorId) continue;
                bool equal;
                switch (types[index])
                {
                    case ShaderPropertyType.Texture:
                        equal = Original.GetTexture(id) == Material.GetTexture(id)
                            && Same(Original.GetTextureScale(id), Material.GetTextureScale(id))
                            && Same(Original.GetTextureOffset(id), Material.GetTextureOffset(id)); break;
                    case ShaderPropertyType.Int: equal = Original.GetInteger(id) == Material.GetInteger(id); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: equal = Same(Original.GetFloat(id), Material.GetFloat(id)); break;
                    case ShaderPropertyType.Color: equal = Same(Original.GetColor(id), Material.GetColor(id)); break;
                    case ShaderPropertyType.Vector: equal = Same(Original.GetVector(id), Material.GetVector(id)); break;
                    default: throw new NotSupportedException("Runtime color copy has an unsupported native property type.");
                }
                if (!equal) throw new NotSupportedException("Runtime color copy changed an original property: " + shader.GetPropertyName(index) + ".");
            }
        }

        private string DescribeMismatch()
        {
            var readback = hasColorOverride ? Material.GetColor("_Color") : default;
            var differences = new List<string>();
            if (hasColorOverride && !Same(readback, appliedColor)) differences.Add("_Color");
            if (Original.enableInstancing != Material.enableInstancing)
                differences.Add("instancing=" + Original.enableInstancing + "/" + Material.enableInstancing);
            if (Original.renderQueue != Material.renderQueue)
                differences.Add("renderQueue=" + Original.renderQueue + "/" + Material.renderQueue);
            if (Original.doubleSidedGI != Material.doubleSidedGI)
                differences.Add("doubleSidedGI=" + Original.doubleSidedGI + "/" + Material.doubleSidedGI);
            if (Original.globalIlluminationFlags != Material.globalIlluminationFlags)
                differences.Add("GIflags=" + Original.globalIlluminationFlags + "/" + Material.globalIlluminationFlags);
            return "requested_Color=" + Describe(requestedColor) + "; applied_Color=" + Describe(appliedColor) + "; readback_Color=" + Describe(readback)
                + "; differingFields(original/copy)=[" + string.Join(",", differences) + "]"
                + "; sourceMaterial='" + Original.name + "'#" + Original.GetInstanceID()
                + "; copyMaterial='" + Material.name + "'#" + Material.GetInstanceID()
                + "; sourceShader='" + Original.shader.name + "'#" + Original.shader.GetInstanceID()
                + "; copyShader='" + Material.shader.name + "'#" + Material.shader.GetInstanceID() + ".";
        }

        private static string Describe(Color value)
        {
            string Component(float component) => component.ToString("R", CultureInfo.InvariantCulture)
                + "/0x" + unchecked((uint)new Word { Float = component }.Int).ToString("X8", CultureInfo.InvariantCulture);
            return "[" + Component(value.r) + "," + Component(value.g) + "," + Component(value.b) + "," + Component(value.a) + "]";
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct Word { [FieldOffset(0)] internal float Float; [FieldOffset(0)] internal int Int; }
        private static bool Same(float first, float second) => new Word { Float = first }.Int == new Word { Float = second }.Int;
        private static bool Same(Vector2 first, Vector2 second) => Same(first.x, second.x) && Same(first.y, second.y);
        private static bool Same(Vector4 first, Vector4 second) => Same(first.x, second.x) && Same(first.y, second.y) && Same(first.z, second.z) && Same(first.w, second.w);
    }
}
