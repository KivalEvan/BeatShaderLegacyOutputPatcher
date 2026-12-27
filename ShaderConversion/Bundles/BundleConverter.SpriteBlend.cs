using System;
using System.Collections.Generic;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        // Only active during preparation for a possible anonymous sprite grab. The
        // ordinary renderer retains draw order, coverage, stencil and zero-alpha writes.
        private sealed class SpriteBlendPlan
        {
            private const string SpriteTexture = "_MainTex";
            private const string Literal = "<noninit>";
            // Unity's renderer material curve uses the high four bits for type/component.
            private const uint PropertyMask = 0x0fffffff;
            private readonly HashSet<uint> frozen = new HashSet<uint>();
            private const int Zero = 0, One = 1, SrcAlpha = 5, OneMinusSrcAlpha = 10, Add = 0;
            private readonly Dictionary<long, AssetTypeValueField> materials = new Dictionary<long, AssetTypeValueField>();
            private readonly HashSet<long> owned = new HashSet<long>();
            private readonly SortedSet<string> controls = new SortedSet<string>(StringComparer.Ordinal);
            private readonly List<AssetTypeValueField> properties;

            internal SpriteBlendPlan(AssetTypeValueField form)
            {
                properties = Items(Field(form, "m_PropInfo"), "m_Props");
            }

            internal bool Required { get; private set; }
            internal bool AllOwned => owned.Count == materials.Count;

            internal void RecordMaterial(long id, AssetTypeValueField material, bool instanced)
            {
                materials.Add(id, material);
                Required |= instanced;
            }

            internal void RecordRenderer(long material)
            {
                Required = true;
                owned.Add(material);
            }

            internal string[] Controls(AssetsManager manager, AssetsFileInstance assets, CancellationToken token)
            {
                // An animation curve need not point to the material. A scalar curve
                // can replace a dynamic state value even on a directly owned renderer.
                // Tint and opacity still run in the shader. Their curves remain live.
                if (frozen.Count != 0)
                    foreach (var clip in assets.file.GetAssetsOfType(AssetClassID.AnimationClip))
                    {
                        token.ThrowIfCancellationRequested();
                        var tree = manager.GetBaseField(assets, clip);
                        var table = tree["m_ClipBindingConstant"];
                        Require(!tree["m_Legacy"].IsDummy && !tree["m_Legacy"].AsBool && !table.IsDummy &&
                            !table["genericBindings"].IsDummy, "Unverified sprite animation bindings");
                        foreach (var binding in Items(table, "genericBindings"))
                        {
                            const int rendererMaterial = 22;
                            Require(!binding["customType"].IsDummy && !binding["attribute"].IsDummy, "Unknown clip curve");
                            if (Number(binding, "customType") == rendererMaterial)
                                Require(!frozen.Contains(unchecked((uint)Number(binding, "attribute")) & PropertyMask),
                                    "An animation changes the sprite blend state");
                        }
                    }

                var result = new string[controls.Count];
                controls.CopyTo(result);
                return result;
            }

            internal void Apply(AssetTypeValueField pass, List<AssetTypeValueField> vertices,
                List<AssetTypeValueField> fragments, List<byte[]> programs, Func<long, string> name, string capture)
            {
                Require(vertices.Count == 2 && fragments.Count == 2 &&
                    programs.Count <= UnityProgramTable.MaximumOutputProgramCount - 2, "Expected one MONO and SPI sprite pair");
                var state = Field(pass, "m_State");
                Require(!Field(state, "rtSeparateBlend").AsBool, "Separate sprite render targets");
                var blend = Field(state, "rtBlend0");
                RequireState(state, "alphaToMask", Zero);
                RequireState(state, "zWrite", Zero);
                RequireState(blend, "colMask", 15);

                var mono = Rewrite(false);
                var stereo = Rewrite(true);
                Require(mono == stereo, "Sprite roles differ between eyes and MONO");
                CheckProperty(mono.weight, true, 0);
                controls.Add(SpriteTexture);
                controls.Add(capture);

                // Previously the program wrote lerp(background, tint * sprite, weight)
                // with alpha zero. Compute the same RGB in hardware and discard the
                // blend weight from the alpha result. Keep all other draw state intact.
                SetFactor("srcBlend", One, SrcAlpha);
                SetFactor("destBlend", Zero, OneMinusSrcAlpha);
                SetFactor("srcBlendAlpha", One, Zero);
                SetFactor("destBlendAlpha", Zero, Zero);
                SetFactor("blendOp", Add, Add);
                SetFactor("blendOpAlpha", Add, Add);

                void SetFactor(string key, int original, int replacement)
                {
                    RequireState(blend, key, original);
                    var factor = Field(blend, key);
                    string property = Text(factor, "name");
                    if (property != Literal) frozen.Add(AnimatorTransformProofBuilder.AnimationPathHash(property) & PropertyMask);
                    Field(factor, "val").AsFloat = replacement;
                    // An empty property name ignores the constant in the target player.
                    Field(factor, "name").AsString = Literal;
                }

                (string tint, string weight) Rewrite(bool spi)
                {
                    var v = Selector(vertices, spi, name);
                    var p = Selector(fragments, spi, name);
                    Require(Number(v, "m_ShaderHardwareTier") == Number(p, "m_ShaderHardwareTier") &&
                        Items(v, "m_TextureParams").Count == 0 && Items(p, "m_Samplers").Count == 0,
                        "Sprite must use one matching texture-free vertex stage");
                    var textures = Items(p, "m_TextureParams");
                    Require(textures.Count == 2, "Sprite requires two textures");
                    var sprite = textures[0];
                    var source = textures[1];
                    if (name(Number(sprite, "m_NameIndex")) == capture) (sprite, source) = (source, sprite);
                    Require(name(Number(sprite, "m_NameIndex")) == SpriteTexture && Number(sprite, "m_Dim") == 2 &&
                        name(Number(source, "m_NameIndex")) == capture && Number(source, "m_Dim") == (spi ? 5 : 2),
                        "Unexpected sprite or background dimension");
                    var vertex = StereoBlitRule.ReadSelector(v, true, programs, name);
                    var pixel = StereoBlitRule.ReadSelector(p, false, programs, name);
                    var rewritten = SpriteBackgroundBlend.Lower(vertex.Dxbc, pixel.Dxbc, SceneColorTextureArray.ProjectionSign(v, name, spi),
                        spi, Slot(source), Sampler(source), Slot(sprite), Sampler(sprite), out var tint, out var weight);
                    var roles = (FieldName(p, tint, 4, name), FieldName(p, weight, 1, name));
                    pixel.Bindings = UnityBindings.RemoveCapture(pixel, p, name, capture);
                    pixel.Dxbc = rewritten;
                    ReplaceArray(ShaderFields.Array(Field(p, "m_TextureParams")), new List<AssetTypeValueField> { sprite });
                    UnityBindings.Validate(pixel, p, name);
                    SetNumber(Field(p, "m_BlobIndex"), programs.Count);
                    programs.Add(pixel.Encode());
                    StereoBlitRule.ReadSelector(p, false, programs, name);
                    return roles;
                }
            }

            private static uint Slot(AssetTypeValueField field) => unchecked((uint)Number(field, "m_Index"));
            private static uint Sampler(AssetTypeValueField field) => unchecked((uint)Number(field, "m_SamplerIndex"));

            private static AssetTypeValueField Selector(List<AssetTypeValueField> rows, bool stereo, Func<long, string> name)
            {
                foreach (var row in rows)
                {
                    var keys = Items(row, "m_GlobalKeywordIndices");
                    if ((stereo ? keys.Count == 1 && name(Number(keys[0])) == "STEREO_INSTANCING_ON" : keys.Count == 0)
                        && Items(row, "m_LocalKeywordIndices").Count == 0) return row;
                }
                throw new UnsupportedShaderException("Missing plain sprite selector");
            }

            private static string FieldName(AssetTypeValueField row, SpriteBackgroundBlend.Address address,
                int dimension, Func<long, string> name)
            {
                string found = null;
                foreach (var binding in Items(row, "m_ConstantBufferBindings"))
                {
                    if (Slot(binding) != address.Slot || name(Number(binding, "m_NameIndex")) != "$Globals") continue;
                    foreach (var buffer in Items(row, "m_ConstantBuffers"))
                    {
                        if (Number(binding, "m_NameIndex") != Number(buffer, "m_NameIndex")) continue;
                        foreach (var field in Items(buffer, "m_VectorParams"))
                        {
                            if (Number(field, "m_Index") != 16L * address.Row) continue;
                            Require(found == null && Number(field, "m_Type") == 0 && Number(field, "m_Dim") == dimension &&
                                Number(field, "m_ArraySize") == 0, "Ambiguous sprite parameter");
                            found = name(Number(field, "m_NameIndex"));
                        }
                    }
                }
                Require(!string.IsNullOrEmpty(found), "Missing sprite parameter");
                return found;
            }

            private void RequireState(AssetTypeValueField state, string key, int expected)
            {
                var entry = Field(state, key);
                string property = Text(entry, "name");
                if (property == Literal) Require(Field(entry, "val").AsFloat == expected, "Unsupported sprite render state");
                else CheckProperty(property, false, expected);
            }

            private void CheckProperty(string name, bool opacity, int expected)
            {
                Require(!string.IsNullOrEmpty(name) && name.IndexOf('\0') < 0, "Invalid sprite control");
                controls.Add(name);
                AssetTypeValueField property = null;
                foreach (var field in properties)
                {
                    if (Text(field, "m_Name") != name) continue;
                    Require(property == null && Number(field, "m_Type") is 2 or 3, "Invalid sprite control type");
                    property = field;
                }
                Require(property != null, "Missing sprite control");
                foreach (var material in materials.Values)
                {
                    float value = Field(property, "m_DefValue[0]").AsFloat;
                    bool saved = false;
                    foreach (var pair in Items(Field(material, "m_SavedProperties"), "m_Floats"))
                    {
                        if (Text(pair, "first") != name) continue;
                        Require(!saved, "Duplicate sprite control");
                        value = Field(pair, "second").AsFloat;
                        saved = true;
                    }
                    Require(opacity ? value >= 0 && value <= 1 : value == expected, "Unsupported sprite control value");
                }
            }
        }
    }
}
