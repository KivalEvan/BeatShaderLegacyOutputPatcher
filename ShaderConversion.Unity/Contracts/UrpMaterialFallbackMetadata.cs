using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AssetsTools.NET;
using UnityEngine.Rendering;
using ImageUse = ShaderConversion.Unity.FallbackBaseImageProof.Use;

namespace ShaderConversion.Unity
{
    internal static class UrpMaterialFallbackMetadata
    {
        private const int RgbMask = (int)(ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);

        internal static AssetTypeValueField Field(AssetTypeValueField owner, string name)
        {
            var field = owner[name];
            if (field.IsDummy) throw new InvalidDataException("Fallback metadata lacks field " + name + ".");
            return field;
        }
        internal static List<AssetTypeValueField> Items(AssetTypeValueField owner)
        {
            var array = owner.TemplateField.IsArray ? owner : Field(owner, "Array");
            if (!array.TemplateField.IsArray) throw new InvalidDataException("Fallback metadata has another array shape.");
            return array.Children;
        }
        internal static string Text(AssetTypeValueField owner, string name) => Field(owner, name).AsString;
        internal static int Integer(AssetTypeValueField owner, string name) => Field(owner, name).AsInt;
        internal static void Require(bool value, string reason) { if (!value) throw new NotSupportedException(reason); }
        internal static float Finite(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Fallback metadata contains a non-finite value.");
            return value;
        }
        // Duplicate unused editor declarations/values are valid source evidence. Resolve ambiguity only at a consumed property.
        internal sealed class PropertyLookup
        {
            private readonly Dictionary<string, AssetTypeValueField[]> entries;
            private readonly string context;
            internal PropertyLookup(IEnumerable<KeyValuePair<string, AssetTypeValueField>> rows, string context)
            {
                this.context = context;
                entries = rows.GroupBy(row => row.Key, StringComparer.Ordinal).ToDictionary(group => group.Key,
                    group => group.Select(row => row.Value).ToArray(), StringComparer.Ordinal);
            }
            internal bool TryGetValue(string name, out AssetTypeValueField value)
            {
                value = null;
                if (!entries.TryGetValue(name, out var matches)) return false;
                Require(matches.Length == 1, "Fallback consumed " + context + " is ambiguous: " + name + ".");
                value = matches[0]; return true;
            }
            internal bool TryGetUnique(string name, out AssetTypeValueField value)
            {
                value = entries.TryGetValue(name, out var matches) && matches.Length == 1 ? matches[0] : null;
                return value != null;
            }
            internal bool ContainsKey(string name) => TryGetValue(name, out _);
        }
        private static PropertyLookup SavedProperties(AssetTypeValueField field, string context) => new PropertyLookup(Items(field)
            .Select(pair => new KeyValuePair<string, AssetTypeValueField>(Text(pair, "first"), Field(pair, "second"))), context);

        internal static Dictionary<string, AssetTypeValueField> Properties(AssetTypeValueField shader)
        {
            var result = new Dictionary<string, AssetTypeValueField>(StringComparer.Ordinal);
            foreach (var property in Items(Field(Field(shader, "m_ParsedForm"), "m_PropInfo")["m_Props"]))
            {
                string name = Text(property, "m_Name");
                if (result.ContainsKey(name)) throw new InvalidDataException("Fallback Shader has duplicate declaration " + name + ".");
                result.Add(name, property);
            }
            return result;
        }
        private static float Scalar(string name, PropertyLookup declarations, PropertyLookup values, HashSet<string> sourceInputs)
        {
            Require(declarations.TryGetValue(name, out var declaration) && (Integer(declaration, "m_Type") == 2 || Integer(declaration, "m_Type") == 3),
                "Fallback state/colorability property lacks one Float/Range declaration: " + name + ".");
            sourceInputs.Add(name);
            return Finite(values.TryGetValue(name, out var value) ? value.AsFloat : Field(declaration, "m_DefValue[0]").AsFloat);
        }
        private static int StateNumber(AssetTypeValueField operand, PropertyLookup declarations, PropertyLookup values, HashSet<string> sourceInputs)
        {
            string name = Text(operand, "name");
            float number = name == "<noninit>" || name.Length == 0 ? Finite(Field(operand, "val").AsFloat)
                : Scalar(name, declarations, values, sourceInputs);
            Require(number == (int)number, "Fallback render state is not an exact integral literal.");
            return checked((int)number);
        }

        private static bool AlphaToMaskIsOff(AssetTypeValueField operand, PropertyLookup declarations,
            PropertyLookup values, AssetTypeValueField saved, HashSet<string> sourceInputs)
        {
            string name = Text(operand, "name");
            if (name.Length == 0 || name == "<noninit>" || declarations.ContainsKey(name))
                return StateNumber(operand, declarations, values, sourceInputs) == 0;

            // An undeclared state operand can still resolve a Material float before globals.
            if (Finite(Field(operand, "val").AsFloat) != 0 || !values.TryGetValue(name, out var stored)
                || stored.TemplateField.ValueType != AssetValueType.Float || Finite(stored.AsFloat) != 0)
                return false;
            foreach (string bank in new[] { "m_Ints", "m_Colors", "m_TexEnvs" })
            {
                var other = saved[bank];
                if (!other.IsDummy && Items(other).Any(pair => Text(pair, "first") == name)) return false;
            }
            return true;
        }

        internal static string LightMode(AssetTypeValueField pass)
        {
            var modes = new List<string>();
            foreach (var tags in new[] { Field(Field(pass, "m_State"), "m_Tags"), Field(pass, "m_Tags") })
                foreach (var pair in Items(Field(tags, "tags")))
                    if (Text(pair, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)) modes.Add(Text(pair, "second"));
            Require(modes.Distinct(StringComparer.Ordinal).Count() <= 1, "Fallback pass has conflicting LightMode declarations.");
            return modes.Count == 0 ? "" : modes[0];
        }
        private static bool PrimaryRole(string mode) => mode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("SRPDefaultUnlit", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("UniversalForward", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("UniversalForwardOnly", StringComparison.OrdinalIgnoreCase);

        private static UrpMaterialFallbackState ReadState(AssetTypeValueField shader, PropertyLookup declarations,
            PropertyLookup values, AssetTypeValueField saved, HashSet<string> disabled, bool premultipliedProgram, bool noBloom,
            HashSet<string> sourceInputs, out UrpMaterialFallbackPassSelection selection)
        {
            var parsed = Field(shader, "m_ParsedForm"); var subs = Items(Field(parsed, "m_SubShaders"));
            Require(subs.Count != 0, "Fallback has no local subshader with a primary surface.");
            var primary = new List<UrpMaterialFallbackPassReference>(); var dropped = new List<UrpMaterialFallbackPassReference>();
            UrpMaterialFallbackState result = null;
            for (int subIndex = 0; subIndex < subs.Count; subIndex++)
            {
                var passes = Items(Field(subs[subIndex], "m_Passes"));
                var references = passes.Select((pass, index) =>
                {
                    int kind = Integer(pass, "m_Type");
                    Require(kind >= 0 && kind <= 2, "Fallback has an unclassified authored pass kind.");
                    string mode = LightMode(pass);
                    bool ambiguousDisabled = disabled.Any(selector => !selector.Equals(mode, StringComparison.Ordinal)
                        && selector.Equals(mode, StringComparison.OrdinalIgnoreCase));
                    return new UrpMaterialFallbackPassReference(subIndex, index, kind, mode,
                        mode.Length != 0 ? ambiguousDisabled ? (bool?)null : disabled.Contains(mode)
                            : disabled.Count == 0 ? false : (bool?)null);
                }).ToArray();
                var explicitPrimary = references.Where(pass => pass.Kind == UrpMaterialFallbackPassKind.Program && PrimaryRole(pass.LightMode)).ToArray();
                var candidates = explicitPrimary.Length != 0 ? explicitPrimary.Where(pass => pass.DisabledByMaterial == false).ToArray()
                    : references.Where(pass => pass.Kind == UrpMaterialFallbackPassKind.Program && pass.DisabledByMaterial == false
                        && (pass.LightMode.Length == 0 || pass.LightMode.Equals("Always", StringComparison.OrdinalIgnoreCase))).ToArray();
                bool implicitPair = explicitPrimary.Length == 0 && candidates.Length == 2 && references.Length == 2;
                // A trailing shadow UsePass does not supply a third color surface.
                // Only collapse complementary RGB faces under the explicit no-bloom policy.
                bool layeredFaces = noBloom && explicitPrimary.Length == 0 && candidates.Length == 2
                    && (implicitPair || references.Length == 3 && references[2].Kind == UrpMaterialFallbackPassKind.UsePass
                        && Text(passes[2], "m_UseName").EndsWith("/SHADOWCASTER", StringComparison.OrdinalIgnoreCase))
                    && StateNumber(Field(Field(passes[0], "m_State"), "culling"), declarations, values, sourceInputs) == 1
                    && StateNumber(Field(Field(passes[1], "m_State"), "culling"), declarations, values, sourceInputs) == 2;
                Require(candidates.Length == 1 || implicitPair || layeredFaces || candidates.Length == 2
                    && candidates.All(pass => pass.LightMode.Equals("ForwardBase", StringComparison.OrdinalIgnoreCase)),
                    "Fallback needs one enabled primary color role or one qualified color pair in subshader " + subIndex + ".");
                var chosen = candidates[0];
                var other = candidates.Length == 2 ? candidates[1] : null;
                bool twoFace = false;
                if (other != null)
                {
                    int Cull(UrpMaterialFallbackPassReference pass) =>
                        StateNumber(Field(Field(passes[pass.PassIndex], "m_State"), "culling"), declarations, values, sourceInputs);
                    int firstCull = Cull(chosen), secondCull = Cull(other);
                    twoFace = layeredFaces || !implicitPair && (firstCull == 1 && secondCull == 2 || firstCull == 2 && secondCull == 1);
                    if (twoFace && firstCull == 1) (chosen, other) = (other, chosen);
                }
                var candidate = ReadPassState(passes[chosen.PassIndex], declarations, values, saved, premultipliedProgram, noBloom, sourceInputs);
                if (other != null)
                {
                    var secondary = ReadPassState(passes[other.PassIndex], declarations, values, saved, premultipliedProgram, noBloom, sourceInputs, discardedCullFront: twoFace);
                    // Keep the visible front faces and their depth writes. The private
                    // single-pass approximation drops the back surface and shadow pass.
                    if (layeredFaces)
                        Require(candidate.Surface == UrpMaterialFallbackSurface.Additive && candidate.DepthWrite == 1
                            && secondary.Surface == UrpMaterialFallbackSurface.Opaque && secondary.DepthWrite == 0
                            && candidate.ColorMask == RgbMask && secondary.ColorMask == RgbMask
                            && candidate.StencilTest == secondary.StencilTest && candidate.DepthTest == secondary.DepthTest,
                            "Complementary RGB faces need a read-only back surface followed by an additive front depth writer.");
                    else Require(candidate.StencilTest == secondary.StencilTest && candidate.ColorMask == secondary.ColorMask && (twoFace
                        ? IsTwoFaceAlpha(candidate) && IsTwoFaceAlpha(secondary)
                        : candidate.Surface == UrpMaterialFallbackSurface.Opaque && candidate.DepthWrite == 1
                            && candidate.Cull == secondary.Cull && candidate.DepthTest == secondary.DepthTest
                            && (implicitPair
                                ? candidate.AlphaDestinationBlend == 0 && secondary.DepthWrite == 0
                                    && secondary.Surface == UrpMaterialFallbackSurface.StraightAlpha
                                : secondary.Surface == UrpMaterialFallbackSurface.Additive || secondary.Surface == UrpMaterialFallbackSurface.AlphaAdditive)),
                        "Fallback needs matching two-face alpha surfaces or an opaque depth writer followed by a qualified overlay.");
                }
                Require(result == null || result.Equals(candidate), "Fallback primary surface states disagree across source subshaders.");
                result = candidate; primary.Add(chosen);
                dropped.AddRange(references.Where(pass => !ReferenceEquals(pass, chosen)));
            }
            selection = new UrpMaterialFallbackPassSelection(primary, dropped, Text(parsed, "m_FallbackName"),
                Items(Field(parsed, "m_Dependencies")).Select(pair => Text(pair, "first") + "=" + Text(pair, "second")).ToList());
            return result;
        }

        private static bool IsTwoFaceAlpha(UrpMaterialFallbackState state) => state.DepthWrite == 0
            && (state.Surface == UrpMaterialFallbackSurface.StraightAlpha || state.Surface == UrpMaterialFallbackSurface.PremultipliedAlpha);

        private static UrpMaterialFallbackState ReadPassState(AssetTypeValueField pass, PropertyLookup declarations, PropertyLookup values,
            AssetTypeValueField saved, bool premultipliedProgram, bool noBloom, HashSet<string> sourceInputs, bool discardedCullFront = false)
        {
            var state = Field(pass, "m_State");
            Func<AssetTypeValueField, int> number = operand => StateNumber(operand, declarations, values, sourceInputs);
            Require(!Field(state, "rtSeparateBlend").AsBool, "Fallback source has separate render-target blend state.");
            for (int index = 1; index < 8; index++)
            {
                var target = Field(state, "rtBlend" + index);
                Require(number(Field(target, "srcBlend")) == 1 && number(Field(target, "destBlend")) == 0
                    && number(Field(target, "srcBlendAlpha")) == 1 && number(Field(target, "destBlendAlpha")) == 0
                    && number(Field(target, "blendOp")) == 0 && number(Field(target, "blendOpAlpha")) == 0 && number(Field(target, "colMask")) == 15,
                    "Fallback source has another active render-target state.");
            }
            var blend = Field(state, "rtBlend0");
            int src = number(Field(blend, "srcBlend")), dst = number(Field(blend, "destBlend"));
            int alpha = number(Field(blend, "srcBlendAlpha")), alphaDst = number(Field(blend, "destBlendAlpha"));
            int write = number(Field(state, "zWrite")), sourceCull = number(Field(state, "culling"));
            int depthTest = number(Field(state, "zTest"));
            var colorMask = Field(blend, "colMask");
            int mask = number(colorMask);
            // Unity's property-backed ShaderLab mask value 16 writes all four channels.
            if (mask == 16)
            {
                string property = Text(colorMask, "name");
                if (property.Length != 0 && property != "<noninit>") mask = 15;
            }
            int alphaOp = number(Field(blend, "blendOpAlpha"));
            // RGB-only targets cannot observe the separate alpha equation. Use the
            // stock program's alpha factors without changing RGB, coverage or the mask.
            if (mask == RgbMask && alphaOp > (int)BlendOp.Add && alphaOp <= (int)BlendOp.Max
                && alpha >= 0 && alpha <= 10 && alphaDst >= 0 && alphaDst <= 10)
            {
                alphaOp = (int)BlendOp.Add;
                alpha = (int)BlendMode.One;
                alphaDst = dst;
            }
            // Max alpha preserves the larger bloom contribution. With source bloom
            // explicitly excluded, keep destination alpha and the authored RGB write.
            if (noBloom && mask == 15 && src == 1 && dst == 0 && write == 1
                && alphaOp == (int)BlendOp.Max && alpha == 1 && alphaDst == 1)
            {
                alphaOp = (int)BlendOp.Add;
                alpha = (int)BlendMode.Zero;
            }
            Require(number(Field(blend, "blendOp")) == 0 && alphaOp == (int)BlendOp.Add,
                "Fallback cannot reproduce the color or alpha blend operation.");
            Require(number(Field(state, "zClip")) == 1, "Fallback requires depth clipping.");
            // The private color pass carries the exact comparison. Equal-depth fragments
            // must still fail when the source selected Less.
            Require(depthTest == (int)CompareFunction.LessEqual || depthTest == (int)CompareFunction.Less
                || depthTest == (int)CompareFunction.Disabled && write == 0,
                "Fallback cannot reproduce the depth comparison and write state.");
            Require(number(Field(state, "offsetFactor")) == 0 && number(Field(state, "offsetUnits")) == 0,
                "Fallback cannot reproduce a depth offset.");
            Require(AlphaToMaskIsOff(Field(state, "alphaToMask"), declarations, values, saved, sourceInputs),
                "Fallback cannot reproduce alpha-to-coverage.");
            Require(discardedCullFront ? sourceCull == 1 : sourceCull >= 0 && sourceCull <= 2,
                "Fallback cannot reproduce the source culling state.");
            Require(mask == RgbMask || mask == 15, "Fallback requires RGB or RGBA writes.");
            // Preserve the common read-only stencil comparison in the private color
            // pass. Separate face tests and stencil writes need a different contract.
            int stencilTest = number(Field(Field(state, "stencilOp"), "comp"));
            Require(stencilTest >= (int)CompareFunction.Never && stencilTest <= (int)CompareFunction.Always,
                "Fallback source has an unknown stencil comparison.");
            foreach (string field in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
            {
                var stencil = Field(state, field);
                Require(number(Field(stencil, "pass")) == 0 && number(Field(stencil, "fail")) == 0
                    && number(Field(stencil, "zFail")) == 0
                    && (field == "stencilOp" || number(Field(stencil, "comp")) == (int)CompareFunction.Always),
                    "Fallback source writes stencil or uses a face-specific comparison.");
            }
            Require(number(Field(state, "stencilReadMask")) == 255 && number(Field(state, "stencilWriteMask")) == 255 && number(Field(state, "stencilRef")) == 0,
                "Fallback source has non-default stencil masks/reference.");
            // The complementary-face path emits only its retained back-culling pass.
            int cull = discardedCullFront ? 2 : sourceCull;
            bool alphaSourceSupported = alpha == 0 || alpha == 1 || alpha == 5;
            if (src == 1 && dst == 0 && (write == 0 || write == 1)
                && (alpha == 1 && (alphaDst == 0 || alphaDst == 10 || mask == RgbMask && alphaDst == 1)
                    || noBloom && alpha == 0 && alphaDst == 1))
                return new UrpMaterialFallbackState(UrpMaterialFallbackSurface.Opaque, alpha, cull, mask, write, alphaDst, depthTest, stencilTest: stencilTest);
            if (src == 5 && dst == 10 && alphaSourceSupported && alphaDst == 10 && (write == 0 || write == 1))
                return new UrpMaterialFallbackState(UrpMaterialFallbackSurface.StraightAlpha, alpha, cull, mask, write, alphaDst, depthTest, stencilTest: stencilTest);
            if ((src == 1 || src == 5) && dst == 1 && alphaSourceSupported && alphaDst == 1 && (write == 0 || write == 1))
                return new UrpMaterialFallbackState(src == 1 ? UrpMaterialFallbackSurface.Additive : UrpMaterialFallbackSurface.AlphaAdditive,
                    alpha, cull, mask, write, alphaDst, depthTest, stencilTest: stencilTest);
            if (src == 1 && dst == 6 && alphaSourceSupported && alphaDst == 6 && write == 0)
                return new UrpMaterialFallbackState(UrpMaterialFallbackSurface.Screen, alpha, cull, mask, write, alphaDst, depthTest, stencilTest: stencilTest);
            if (src == 1 && dst == 10)
            {
                Require(premultipliedProgram || discardedCullFront, "Fallback premultiplied blending needs a premultiplied fragment program; the verified pack supplies straight output.");
                if (alphaSourceSupported && alphaDst == 10 && (write == 0 || write == 1))
                    return new UrpMaterialFallbackState(UrpMaterialFallbackSurface.PremultipliedAlpha, alpha, cull, mask, write, alphaDst, depthTest, stencilTest: stencilTest);
            }
            throw new NotSupportedException("Fallback primary surface has an unsupported blend/depth equation.");
        }
        private static bool CanApproximateDither(PropertyLookup declarations,
            PropertyLookup floats, PropertyLookup colors)
        {
            if (!declarations.TryGetUnique("_Alpha", out var alpha) || Integer(alpha, "m_Type") != 2
                || !floats.TryGetUnique("_Alpha", out var opacity) || opacity.AsFloat != 1) return false;
            if (!declarations.TryGetValue("_ColorNight", out var night)) return true;
            return Integer(night, "m_Type") == 0
                && colors.TryGetUnique("_ColorNight", out var tint) && Field(tint, "a").AsFloat == 1;
        }

        // The mapped shader takes one material tint. A different compiled tint
        // can be omitted only when it is a neutral, saved Color and no _Color exists.
        private static bool MatchesVertexTint(string name, bool tinted, PropertyLookup declarations, PropertyLookup colors)
        {
            if (string.IsNullOrEmpty(name) || !declarations.TryGetUnique(name, out var property)
                || Integer(property, "m_Type") != 0 || Integer(property, "m_Flags") != 0
                || !colors.TryGetUnique(name, out var value)) return false;
            if (tinted) return name == "_Color";
            return Field(value, "r").AsFloat == 1 && Field(value, "g").AsFloat == 1
                && Field(value, "b").AsFloat == 1 && Field(value, "a").AsFloat == 1;
        }

        // A single color source must reach RGB in every primary variant.
        // Keep the existing shared-image rule for neutral multi-property materials.
        private static string[] SharedTextureInputs(IList<AssetTypeValueField> properties, PropertyLookup textures,
            Func<long, int> objectClass, ref long textureId, float[] transform, bool tinted, bool depthWrite, bool allowDither,
            AssetTypeValueField shader, UrpMaterialFallbackPassSelection selection, FallbackBaseImageProof images,
            PropertyLookup declarations, PropertyLookup floats, PropertyLookup colors, ImageUse use,
            bool cutoutPack, HashSet<string> sourceInputs, out (string Cutoff, string NeutralTint, bool Dither) inputs)
        {
            inputs = default;
            string secondary = null;
            bool mask = false;
            AssetTypeValueField baseTexture = null;
            string baseName = null;
            bool conventional = false, ignoredDeclaration = false, noScaleOffset = false;
            int count = 0;
            foreach (var property in properties)
                if (Integer(property, "m_Type") == 4) count++;
            if (count == 0) return null;
            bool single = use != ImageUse.Opaque || tinted || depthWrite && count == 1;
            var names = single ? null : new List<string>();
            long common = 0;
            foreach (var property in properties)
            {
                if (Integer(property, "m_Type") != 4) continue;
                string name = Text(property, "m_Name");
                if (single && count > 1 && !images.Referenced(shader, selection, name))
                {
                    ignoredDeclaration = true;
                    continue;
                }
                var definition = Field(property, "m_DefTexture");
                int flags = Integer(property, "m_Flags");
                if (Integer(definition, "m_TexDim") != 2 || flags != 0 && (!single || flags != (int)ShaderPropertyFlags.NoScaleOffset)
                    || name.Length == 0 || !textures.TryGetUnique(name, out var texture)) return null;
                var pointer = Field(texture, "m_Texture");
                long id = Field(pointer, "m_PathID").AsLong;
                if (single)
                {
                    if (Items(Field(property, "m_Attributes")).Count != 0) return null;
                    if (id == 0 && Integer(pointer, "m_FileID") == 0 && secondary == null)
                    {
                        if (flags != 0 || use != ImageUse.Opaque) return null;
                        string fallback = Text(definition, "m_DefaultName");
                        mask = fallback == "black";
                        if (mask ? !allowDither : fallback != "white") return null;
                        secondary = name;
                        continue;
                    }
                    if (baseTexture != null || Text(definition, "m_DefaultName") != "white") return null;
                }
                if (Integer(pointer, "m_FileID") != 0 || id == 0 || common != 0 && common != id) return null;
                common = id;
                if (single)
                {
                    baseTexture = texture;
                    baseName = name;
                    noScaleOffset = flags != 0;
                    conventional = name == "_Tex" && Text(property, "m_Description") == "Texture";
                    continue;
                }
                var scale = Field(texture, "m_Scale");
                var offset = Field(texture, "m_Offset");
                if (!UrpFallbackMaterialSnapshot.Same(Field(scale, "x").AsFloat, transform[0])
                    || !UrpFallbackMaterialSnapshot.Same(Field(scale, "y").AsFloat, transform[1])
                    || !UrpFallbackMaterialSnapshot.Same(Field(offset, "x").AsFloat, transform[2])
                    || !UrpFallbackMaterialSnapshot.Same(Field(offset, "y").AsFloat, transform[3])) return null;
                names.Add(name);
            }
            if (common == 0 || objectClass(common) != 28) return null;
            if (single)
            {
                var scale = Field(baseTexture, "m_Scale");
                var offset = Field(baseTexture, "m_Offset");
                float x = Field(scale, "x").AsFloat, y = Field(scale, "y").AsFloat;
                float u = Field(offset, "x").AsFloat, v = Field(offset, "y").AsFloat;
                bool identity = UrpFallbackMaterialSnapshot.Same(x, 1) && UrpFallbackMaterialSnapshot.Same(y, 1)
                    && UrpFallbackMaterialSnapshot.Same(u, 0) && UrpFallbackMaterialSnapshot.Same(v, 0);
                if (noScaleOffset && !identity) return null;
                var role = images.Resolve(shader, selection, baseName, secondary, mask, use);
                // Preserve the old explicit convention for a conditional single image.
                // Inconclusive branches cannot authorize a new texture alias.
                if (!role.Matched || (!identity || mask) && !role.HasTransform
                    || role.Conditional && (!conventional || ignoredDeclaration || noScaleOffset)) return null;
                if (use == ImageUse.VertexTint)
                {
                    if (!MatchesVertexTint(role.Tint, tinted, declarations, colors)) return null;
                    sourceInputs.Add(role.Tint);
                    if (!tinted) inputs.NeutralTint = role.Tint;
                }
                if (role.Threshold != null)
                {
                    if (!cutoutPack || !declarations.TryGetUnique(role.Threshold, out var scalar)
                        || !floats.TryGetUnique(role.Threshold, out var value) || !(value.AsFloat >= 0 && value.AsFloat <= 1))
                        return null;
                    int kind = Integer(scalar, "m_Type");
                    if (kind != 2 && kind != 3) return null;
                    inputs.Cutoff = role.Threshold;
                }
                if (secondary != null) sourceInputs.Add(secondary);
                if (mask)
                {
                    inputs.Dither = true;
                    sourceInputs.Add("_Alpha");
                    if (declarations.ContainsKey("_ColorNight")) sourceInputs.Add("_ColorNight");
                }
                if (!identity)
                {
                    transform[0] = Finite(x); transform[1] = Finite(y);
                    transform[2] = Finite(u); transform[3] = Finite(v);
                }
                textureId = common;
                return new[] { baseName };
            }
            if (names.Count < 2) return null;
            names.Sort(StringComparer.Ordinal);
            for (int i = 1; i < names.Count; i++) if (names[i] == names[i - 1]) return null;
            textureId = common;
            return names.ToArray();
        }

        // RenderType describes coverage. Queue only controls ordering (some
        // cutout passes use Geometry), and is inherited from the live material.
        private static string CutoffProperty(AssetTypeValueField shader, AssetTypeValueField material,
            PropertyLookup declarations, UrpMaterialFallbackPassSelection selection, string texture)
        {
            bool materialCutout = false;
            var overrides = material["stringTagMap"];
            if (!overrides.IsDummy)
                foreach (var pair in Items(overrides))
                {
                    if (!Text(pair, "first").Equals("RenderType", StringComparison.OrdinalIgnoreCase)) continue;
                    if (materialCutout || Text(pair, "second") != "TransparentCutout") return null;
                    materialCutout = true;
                }
            // A material can select a cutout variant of an otherwise opaque shader.
            // Do not infer this from its queue or a leftover threshold property.
            bool alphaVariant = false;
            if (materialCutout)
            {
                var keywords = material["m_ValidKeywords"];
                if (!keywords.IsDummy)
                {
                    foreach (var keyword in Items(keywords))
                        if (keyword.AsString == "_ALPHATEST_ON") { alphaVariant = true; break; }
                }
                else
                {
                    var legacy = material["m_ShaderKeywords"];
                    if (!legacy.IsDummy)
                        alphaVariant = (" " + legacy.AsString + " ").IndexOf(" _ALPHATEST_ON ", StringComparison.Ordinal) >= 0;
                }
            }
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            string threshold = null;
            foreach (var primary in selection.PrimaryPasses)
            {
                var sub = subs[primary.SubShaderIndex];
                string renderType = null;
                foreach (var tag in Items(Field(Field(sub, "m_Tags"), "tags")))
                {
                    if (!Text(tag, "first").Equals("RenderType", StringComparison.OrdinalIgnoreCase)) continue;
                    if (renderType != null) return null;
                    renderType = Text(tag, "second");
                }
                if (renderType != "TransparentCutout" && !(renderType == "Opaque" && alphaVariant)) return null;
                var pass = Items(Field(sub, "m_Passes"))[primary.PassIndex];
                // Saved material properties can outlive their original shader.
                // Require both inputs in the selected pass, not just in the asset.
                bool baseTexture = false;
                string scalar = null;
                foreach (var pair in Items(Field(pass, "m_NameIndices")))
                {
                    string name = Text(pair, "first");
                    if (name == texture) baseTexture = true;
                    if (name != "_Cutout" && name != "_Cutoff") continue;
                    if (scalar != null) return null;
                    scalar = name;
                }
                if (!baseTexture || scalar == null || threshold != null && threshold != scalar) return null;
                threshold = scalar;
            }
            if (threshold == null || !declarations.TryGetUnique(threshold, out var field)) return null;
            int type = Integer(field, "m_Type");
            if (type != 2 && type != 3) return null;
            return threshold;
        }

        // A depth intersection supplies coverage here. A white texture times an
        // opaque tint would paint the entire proxy mesh over the scene.
        private static bool UsesDepthOpacity(AssetTypeValueField shader, UrpMaterialFallbackPassSelection selection)
        {
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            foreach (var primary in selection.PrimaryPasses)
            {
                var pass = Items(Field(subs[primary.SubShaderIndex], "m_Passes"))[primary.PassIndex];
                int depth = -1;
                bool opacity = false, intersection = false;
                foreach (var pair in Items(Field(pass, "m_NameIndices")))
                    switch (Text(pair, "first"))
                    {
                        case "_CameraDepthTexture": depth = Integer(pair, "second"); break;
                        case "_Opacity": opacity = true; break;
                        case "_IntersectionThresholdMax": intersection = true; break;
                    }
                if (depth < 0 || !opacity || !intersection) return false;
                var programs = Items(Field(Field(pass, "progFragment"), "m_SubPrograms"));
                if (programs.Count == 0) return false;
                foreach (var program in programs)
                {
                    var parameters = program["m_Parameters"];
                    var textures = (parameters.IsDummy ? program : parameters)["m_TextureParams"];
                    if (textures.IsDummy) return false;
                    var inputs = Items(textures);
                    if (inputs.Count != 1 || Integer(inputs[0], "m_NameIndex") != depth) return false;
                }
            }
            return selection.PrimaryPasses.Count != 0;
        }

        // Unity Standard Particles multiply the complete vertex RGBA in the
        // default color mode. The other color modes use different equations.
        private static bool UsesParticleColor(AssetTypeValueField material, AssetTypeValueField shader,
            PropertyLookup declarations, PropertyLookup floats, UrpMaterialFallbackPassSelection selection)
        {
            if (!declarations.TryGetUnique("_ColorMode", out var mode) || Integer(mode, "m_Type") != 2
                || !floats.TryGetUnique("_ColorMode", out var value) || value.AsFloat != 0) return false;
            var keywords = material["m_ValidKeywords"];
            if (!keywords.IsDummy)
            {
                var valid = Items(keywords);
                if (valid.Count != 1 || valid[0].AsString != "_ALPHABLEND_ON") return false;
            }
            else
            {
                var legacy = material["m_ShaderKeywords"];
                if (legacy.IsDummy || legacy.AsString.Trim() != "_ALPHABLEND_ON") return false;
            }
            var subs = Items(Field(Field(shader, "m_ParsedForm"), "m_SubShaders"));
            foreach (var primary in selection.PrimaryPasses)
            {
                var pass = Items(Field(subs[primary.SubShaderIndex], "m_Passes"))[primary.PassIndex];
                var programs = Items(Field(Field(pass, "progVertex"), "m_SubPrograms"));
                if (programs.Count == 0) return false;
                foreach (var program in programs)
                {
                    bool color = false;
                    foreach (var channel in Items(Field(Field(program, "m_Channels"), "m_Channels")))
                        if (Integer(channel, "source") == 3 && Integer(channel, "target") == 3) { color = true; break; }
                    if (!color) return false;
                }
            }
            return selection.PrimaryPasses.Count != 0;
        }

        internal static PreparedUrpMaterialFallbackMaterial ReadMaterial(string member, long id, ShaderConversionReport report,
            string materialHash, string shaderHash, AssetTypeValueField material, AssetTypeValueField shader, Func<long, int> objectClass, bool premultipliedProgram,
            UrpMaterialFallbackPolicy policy, PreparedMaterialSourceOwner sourceOwner = null, string stockHash = null, FallbackBaseImageProof images = null)
        {
            var properties = Items(Field(Field(Field(shader, "m_ParsedForm"), "m_PropInfo"), "m_Props"));
            var declarations = new PropertyLookup(properties.Select(property => new KeyValuePair<string, AssetTypeValueField>(Text(property, "m_Name"), property)), "Shader declaration");
            var saved = Field(material, "m_SavedProperties");
            var colors = SavedProperties(Field(saved, "m_Colors"), "stored color");
            var floats = SavedProperties(Field(saved, "m_Floats"), "stored scalar");
            var textures = SavedProperties(Field(saved, "m_TexEnvs"), "stored texture");
            var disabled = new HashSet<string>(Items(Field(material, "disabledShaderPasses")).Select(pass => pass.AsString), StringComparer.Ordinal);
            var sourceInputs = new HashSet<string>(StringComparer.Ordinal);
            var state = ReadState(shader, declarations, floats, saved, disabled, premultipliedProgram,
                policy == UrpMaterialFallbackPolicy.BaseColorWithoutBloom, sourceInputs, out var passSelection);
            if (policy == UrpMaterialFallbackPolicy.BaseColorWithoutBloom && state.ColorMask == 15 && state.AlphaSourceBlend != 0)
                state = new UrpMaterialFallbackState(state.Surface, 0, state.Cull, state.ColorMask, state.DepthWrite, state.AlphaDestinationBlend, state.DepthTest, stencilTest: state.StencilTest);
            bool colorDeclared = declarations.TryGetValue("_Color", out var colorDeclaration);
            float[] color = { 1, 1, 1, 1 };
            var colorSource = UrpMaterialFallbackAuthoredColorSource.NeutralWhite;
            if (colorDeclared)
            {
                sourceInputs.Add("_Color");
                int colorType = Integer(colorDeclaration, "m_Type");
                Require(colorType == 0 || colorType == 1, "Fallback _Color must be a typed Color or Vector declaration.");
                if (colorType == 1)
                    colorSource = UrpMaterialFallbackAuthoredColorSource.NeutralWhiteForVector;
                else if (colors.TryGetValue("_Color", out var value))
                {
                    color = new[] { "r", "g", "b", "a" }.Select(name => Finite(Field(value, name).AsFloat)).ToArray();
                    colorSource = UrpMaterialFallbackAuthoredColorSource.MaterialProperty;
                }
                else
                {
                    color = Enumerable.Range(0, 4).Select(index => Finite(Field(colorDeclaration, "m_DefValue[" + index + "]").AsFloat)).ToArray();
                    colorSource = UrpMaterialFallbackAuthoredColorSource.ShaderDefault;
                }
            }
            long textureId = 0; float[] transform = { 1, 1, 0, 0 };
            bool textureDeclared = declarations.TryGetValue("_MainTex", out var textureDeclaration);
            string[] sharedTextureInputs = null;
            string cutoffProperty = null, neutralTint = null;
            var alphaRule = MappedAlphaRule.Unrestricted;
            if (textureDeclared)
            {
                sourceInputs.Add("_MainTex");
                Require(Integer(textureDeclaration, "m_Type") == 4 && Integer(Field(textureDeclaration, "m_DefTexture"), "m_TexDim") == 2,
                    "Fallback _MainTex must be a typed Texture2D declaration.");
                if (textures.TryGetValue("_MainTex", out var texture))
                {
                    var pointer = Field(texture, "m_Texture");
                    Require(Integer(pointer, "m_FileID") == 0, "Fallback base texture needs an exact local owner; external texture closure is not supplied.");
                    textureId = Field(pointer, "m_PathID").AsLong;
                    Require(textureId == 0 || objectClass(textureId) == 28, "Fallback base texture does not resolve to local Texture2D class28.");
                    transform = new[] { Finite(Field(Field(texture, "m_Scale"), "x").AsFloat), Finite(Field(Field(texture, "m_Scale"), "y").AsFloat),
                        Finite(Field(Field(texture, "m_Offset"), "x").AsFloat), Finite(Field(Field(texture, "m_Offset"), "y").AsFloat) };
                }
                Require(textureId != 0 || Text(Field(textureDeclaration, "m_DefTexture"), "m_DefaultName") == "white",
                    "Fallback absent/null source base texture has another declared default; neutral-white replacement needs a separate policy.");
            }
            else if (policy == UrpMaterialFallbackPolicy.BaseColorWithoutBloom)
            {
                bool savedColor = colorSource == UrpMaterialFallbackAuthoredColorSource.MaterialProperty;
                ImageUse? use = null;
                if (state.Surface == UrpMaterialFallbackSurface.Opaque && (!colorDeclared || state.DepthWrite == 1 && savedColor))
                    use = ImageUse.Opaque;
                else if (state.DepthWrite == 0 && (!colorDeclared || savedColor))
                {
                    // One/One reads no source alpha for RGB. The no-bloom policy also
                    // masks alpha writes or retains destination alpha unchanged.
                    if (state.Surface == UrpMaterialFallbackSurface.Additive && savedColor) use = ImageUse.Additive;
                    else if ((state.Surface == UrpMaterialFallbackSurface.StraightAlpha || state.Surface == UrpMaterialFallbackSurface.AlphaAdditive)
                        && stockHash == PreparedUrpMaterialFallbackBundle.ParticleColorStockPackSha256
                        && !Field(material, "m_EnableInstancingVariants").AsBool) use = ImageUse.VertexTint;
                }
                if (use.HasValue)
                {
                    bool cutoutPack = PreparedUrpMaterialFallbackBundle.IncludesCutout(stockHash);
                    bool allowDither = use == ImageUse.Opaque && colorDeclared && color[3] == 1 && cutoutPack
                        && CanApproximateDither(declarations, floats, colors);
                    sharedTextureInputs = SharedTextureInputs(properties, textures, objectClass, ref textureId, transform,
                        colorDeclared, state.DepthWrite == 1, allowDither, shader, passSelection, images ?? new FallbackBaseImageProof(),
                        declarations, floats, colors, use.Value, cutoutPack, sourceInputs, out var inputs);
                    if (sharedTextureInputs != null)
                    {
                        cutoffProperty = inputs.Cutoff;
                        neutralTint = inputs.NeutralTint;
                        if (inputs.Dither) alphaRule = MappedAlphaRule.OpaqueDither;
                        sourceInputs.UnionWith(sharedTextureInputs);
                        if (use == ImageUse.VertexTint)
                            state = new UrpMaterialFallbackState(state.Surface, state.AlphaSourceBlend, state.Cull, state.ColorMask,
                                state.DepthWrite, state.AlphaDestinationBlend, state.DepthTest, stencilTest: state.StencilTest, particleColor: true);
                    }
                }
            }
            if (policy == UrpMaterialFallbackPolicy.BaseColorWithoutBloom && state.Surface == UrpMaterialFallbackSurface.StraightAlpha
                && state.DepthWrite == 0 && !textureDeclared && colorDeclared && Integer(colorDeclaration, "m_Type") == 0
                && declarations.ContainsKey("_Opacity") && declarations.ContainsKey("_IntersectionThresholdMax")
                && UsesDepthOpacity(shader, passSelection))
            {
                if (color[3] >= 1)
                    throw new NotSupportedException("A flat opaque tint cannot preserve depth-dependent opacity. Omit the overlay if its original shader is unavailable.");
                alphaRule = MappedAlphaRule.DepthFade;
            }
            bool recolorable = colorDeclared && (declarations.ContainsKey("_CustomColors") ? Scalar("_CustomColors", declarations, floats, sourceInputs) > 0
                : declarations.ContainsKey("_Glow") && Scalar("_Glow", declarations, floats, sourceInputs) > 0
                    || declarations.ContainsKey("_Bloom") && Scalar("_Bloom", declarations, floats, sourceInputs) > 0);
            // A bloom-in-alpha target may have no scene illumination. Keep the
            // authored base image or material tint visible without scene lighting.
            if (policy == UrpMaterialFallbackPolicy.BaseColorWithoutBloom && state.Surface == UrpMaterialFallbackSurface.Opaque
                && state.DepthWrite == 1 && (textureId != 0
                    || colorSource == UrpMaterialFallbackAuthoredColorSource.MaterialProperty
                    || recolorable && colorSource != UrpMaterialFallbackAuthoredColorSource.NeutralWhiteForVector))
            {
                if (textureDeclared && textureId != 0 && PreparedUrpMaterialFallbackBundle.IncludesCutout(stockHash))
                    cutoffProperty = CutoffProperty(shader, material, declarations, passSelection, "_MainTex");
                if (cutoffProperty != null) sourceInputs.Add(cutoffProperty);
                state = new UrpMaterialFallbackState(state.Surface, state.AlphaSourceBlend, state.Cull, state.ColorMask,
                    state.DepthWrite, state.AlphaDestinationBlend, state.DepthTest, unlitBaseColor: true,
                    stencilTest: state.StencilTest, alphaTest: cutoffProperty != null);
            }
            else if (stockHash == PreparedUrpMaterialFallbackBundle.ParticleColorStockPackSha256
                && state.Surface == UrpMaterialFallbackSurface.StraightAlpha && state.DepthWrite == 0
                && textureDeclared && colorDeclared && Integer(colorDeclaration, "m_Type") == 0
                && report.ShaderName == "Particles/Standard Unlit" && !Field(material, "m_EnableInstancingVariants").AsBool
                && UsesParticleColor(material, shader, declarations, floats, passSelection))
            {
                sourceInputs.Add("_ColorMode");
                state = new UrpMaterialFallbackState(state.Surface, state.AlphaSourceBlend, state.Cull, state.ColorMask,
                    state.DepthWrite, state.AlphaDestinationBlend, state.DepthTest, stencilTest: state.StencilTest, particleColor: true);
            }
            Require(!state.UsesOpaqueProgram || state.StencilTest == (int)CompareFunction.Always,
                "Read-only stencil mapping needs a single color pass without auxiliary depth or shadow passes.");
            Require(!state.UsesOpaqueProgram || state.DepthTest != (int)CompareFunction.Less,
                "Strict depth comparison needs a single color pass without a preceding DepthOnly write.");
            return new PreparedUrpMaterialFallbackMaterial(member, id, report, materialHash, shaderHash, state,
                colorDeclared, textureDeclared, textureId, color, transform, recolorable,
                Integer(material, "m_CustomRenderQueue"), Field(material, "m_EnableInstancingVariants").AsBool, colorSource, passSelection,
                sourceInputs.OrderBy(name => name, StringComparer.Ordinal).ToArray(), sharedTextureInputs, sourceOwner, cutoffProperty, neutralTint, alphaRule);
        }
    }
}
