using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace Vivify.Managers;

// Current TMP writes signed distance scale to UV0.w. The older stock SDF
// shaders read UV1.y, which now varies across the corners of a single glyph.
internal sealed class LegacyTextMaterials
{
    private const string Full = "TextMeshPro/Distance Field";
    private const string Mobile = "TextMeshPro/Mobile/Distance Field";
    private static readonly int CullMode = Shader.PropertyToID("_CullMode");
    private readonly Shader? _full;
    private readonly Shader? _mobile;

    internal LegacyTextMaterials()
    {
        // The player's addressable fonts own these shaders. Shader.Find may
        // return null or a previous bundle's shader with the same name.
        Shader? full = null, mobile = null;
        bool multipleFull = false, multipleMobile = false;
        foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
        {
            if (font == null || font.material == null) continue;
            var shader = font.material.shader;
            if (shader == null || !shader.isSupported) continue;
            switch (shader.name)
            {
                case Full:
                    multipleFull |= full != null && full != shader;
                    full = shader;
                    break;
                case Mobile:
                    multipleMobile |= mobile != null && mobile != shader;
                    mobile = shader;
                    break;
            }
        }
        _full = multipleFull ? null : full;
        _mobile = multipleMobile ? null : mobile;
    }

    internal void Prepare(TMP_Text text)
    {
        var font = text.font;
        if (font == null || font.material == null) return;
        var shared = text.fontSharedMaterial;
        var material = shared != null ? shared : font.material;
        var source = material.shader;
        if (source == null || font.atlasTextures is not { Length: > 0 } atlases ||
            atlases[0] == null || material.mainTexture != atlases[0]) return;

        // A converted shader reads the current mesh layout and retains the
        // authored atlas and blend even if no stock substitute exists.
        bool converted = source.isSupported && material.GetTag("BSLOP_TEXT_UV", false, "") == "1";
        var target = converted ? source : source.name switch { Full => _full, Mobile => _mobile, _ => null };
        if (target == null) return;
        if (source != target)
        {
            if (!CompatibleProperties(source, target)) return;
            int queue = material.renderQueue;
            material.shader = target;
            if (material.renderQueue != queue) material.renderQueue = queue;
        }
        // Some prefabs have no styled override. Keep the map's own default
        // before Vivify decides whether the component needs a fallback font.
        if (shared == null) text.fontSharedMaterial = material;
    }

    private static bool CompatibleProperties(Shader source, Shader target)
    {
        if (source.passCount != 1 || target.passCount != 1) return false;
        int count = source.GetPropertyCount();
        int current = target.GetPropertyCount();
        if (current != count && current != count + 1) return false;
        int i = 0;
        for (int j = 0; j < current; ++j)
        {
            int id = target.GetPropertyNameId(j);
            if (current != count && id == CullMode) continue;
            if (i >= count || source.GetPropertyNameId(i) != id || source.GetPropertyType(i) != target.GetPropertyType(j) ||
                source.GetPropertyType(i) == ShaderPropertyType.Texture &&
                source.GetPropertyTextureDimension(i) != target.GetPropertyTextureDimension(j)) return false;
            ++i;
        }
        return i == count;
    }
}
