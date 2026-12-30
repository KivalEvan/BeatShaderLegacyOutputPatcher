using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed class TextScalePlan
        {
            private readonly bool mapping, projectStereo;
            internal int StereoShaders { get; private set; }
            private readonly HashSet<long> plain;
            internal int NonEmissiveShaders { get; private set; }

            internal TextScalePlan(StereoProgramRepairs repairs, bool fullEyeViews)
            {
                projectStereo = fullEyeViews && (repairs & StereoProgramRepairs.NativeForwardVariants) != 0;
                mapping = (repairs & StereoProgramRepairs.UnpackedTextMapping) != 0;
                if (mapping && (repairs & StereoProgramRepairs.NonEmissiveText) != 0)
                    plain = new HashSet<long>();
            }

            private const string Gradient = "_GradientScale";

            private readonly HashSet<long> shaders = new HashSet<long>();
            private readonly Dictionary<long, TextOwner> scripts = new Dictionary<long, TextOwner>();
            private readonly HashSet<long> fonts = new HashSet<long>();
            private readonly Dictionary<long, long> materials = new Dictionary<long, long>();
            private readonly HashSet<long> owned = new HashSet<long>();
            private readonly HashSet<(long Material, long Object)> components = new HashSet<(long, long)>();
            private readonly List<(long Material, long Object)> renderers = new List<(long, long)>();

            // The player may populate the renderer from a local font at load time.
            // Only a world-space owner can opt its default and fallback atlases into
            // the bloom adjustment. An unknown reference vetoes the shared shader.
            private sealed class FontUse
            {
                internal long Material;
                internal bool World;
                internal bool Ambiguous;
                internal List<FontUse> Fallbacks;
            }

            private Dictionary<long, FontUse> defaults;
            private HashSet<long> otherOwners;
            private Dictionary<long, (long Object, long Material)> slots;
            private List<(long Font, long Object, long Renderer, long Material)> worldText;
            internal bool CheckFontDefaults => plain?.Count > 0 && HasMaterials;
            private Dictionary<long, long> atlases;

            internal bool HasMaterials => materials.Count != 0;
            internal void Exclude(long shader) => shaders.Remove(shader);
            internal void KeepAlpha() => plain?.Clear();

            internal void Consider(long shader, AssetTypeValueField form)
            {
                bool gradient = false, texture = false, bold = false, normal = false;
                foreach (var prop in Items(Field(form, "m_PropInfo"), "m_Props"))
                {
                    switch (Text(prop, "m_Name"))
                    {
                        case Gradient: gradient = true; break;
                        case "_MainTex": texture = true; break;
                        case "_WeightBold": bold = true; break;
                        case "_WeightNormal": normal = true; break;
                    }
                }
                if (gradient && texture && bold && normal)
                {
                    shaders.Add(shader);
                    plain?.Add(shader);
                }
            }

            internal void Record(long shader, long id, AssetTypeValueField material)
            {
                if (!shaders.Contains(shader)) return;
                materials.Add(id, shader);
                if (plain == null || !plain.Contains(shader)) return;
                if (!material["m_ShaderKeywords"].IsDummy && Text(material, "m_ShaderKeywords").Length != 0 ||
                    !material["m_ValidKeywords"].IsDummy && Items(material, "m_ValidKeywords").Count != 0 ||
                    !material["m_InvalidKeywords"].IsDummy && Items(material, "m_InvalidKeywords").Count != 0)
                    plain.Remove(shader);
                else
                {
                    foreach (var entry in Items(Field(material, "m_SavedProperties"), "m_TexEnvs"))
                    {
                        if (Text(entry, "first") != "_MainTex") continue;
                        if (atlases?.ContainsKey(id) == true) { plain.Remove(shader); break; }
                        (atlases ??= new Dictionary<long, long>()).Add(id, Local(entry["second"]["m_Texture"]));
                    }
                }
            }

            internal void Observe(AssetsManager manager, AssetsFileInstance assets, AssetFileInfo info, AssetClassID type,
                long material, string field)
            {
                if (!materials.TryGetValue(material, out long shader) || !shaders.Contains(shader)) return;
                if (type == AssetClassID.MeshRenderer && field == "/m_Materials/Array/0")
                {
                    var mesh = manager.GetBaseField(assets, info);
                    var owner = Local(mesh["m_GameObject"]);
                    if (owner != 0 && Items(mesh, "m_Materials").Count == 1)
                    {
                        renderers.Add((material, owner));
                        return;
                    }
                }
                if (type == AssetClassID.MonoBehaviour && field is "/material" or "/m_Material" or "/m_sharedMaterial")
                {
                    var component = manager.GetBaseField(assets, info);
                    var kind = Owner(manager, assets, Local(component["m_Script"]));
                    if (kind == TextOwner.Font && field != "/m_sharedMaterial")
                    {
                        fonts.Add(info.PathId);
                        if (CheckFontDefaults && plain.Contains(shader))
                        {
                            var usage = Font(info.PathId);
                            // The legacy rename is unambiguous only when exactly one alias exists.
                            if (usage.Material != 0 || component["material"].IsDummy == component["m_Material"].IsDummy ||
                                component["m_AtlasTextures"].IsDummy)
                                usage.Ambiguous = true;
                            else
                            {
                                var pages = Items(component, "m_AtlasTextures");
                                if (pages.Count == 0 || atlases == null || !atlases.TryGetValue(material, out long atlas) ||
                                    atlas == 0 || Local(pages[0]) != atlas ||
                                    assets.file.GetAssetInfo(atlas)?.GetTypeId(assets.file) != (int)AssetClassID.Texture2D)
                                    usage.Ambiguous = true;
                            }
                            usage.Material = material;
                        }
                        owned.Add(material);
                        return;
                    }
                    long owner = Local(component["m_GameObject"]);
                    if (kind == TextOwner.Ui) plain?.Remove(shader);
                    if ((kind is TextOwner.Component or TextOwner.Ui) && owner != 0 && field == "/m_sharedMaterial" &&
                        IsFont(Local(component["m_fontAsset"])))
                    {
                        owned.Add(material);
                        components.Add((material, owner));
                        return;
                    }
                }
                Exclude(shader);

                bool IsFont(long id)
                {
                    if (id == 0) return false;
                    if (fonts.Contains(id)) return true;
                    var font = assets.file.GetAssetInfo(id);
                    if (font == null || font.GetTypeId(assets.file) != (int)AssetClassID.MonoBehaviour ||
                        Owner(manager, assets, Local(manager.GetBaseField(assets, font)["m_Script"])) != TextOwner.Font) return false;
                    fonts.Add(id);
                    return true;
                }
            }

            private TextOwner Owner(AssetsManager manager, AssetsFileInstance assets, long id)
            {
                if (id == 0) return TextOwner.Unknown;
                if (scripts.TryGetValue(id, out var found)) return found;
                var script = assets.file.GetAssetInfo(id);
                if (script == null || script.GetTypeId(assets.file) != (int)AssetClassID.MonoScript)
                    return TextOwner.Unknown;

                found = TextScript(manager.ReadObjectTree(assets, script));
                scripts.Add(id, found);
                return found;
            }

            private static long Local(AssetTypeValueField pointer) =>
                pointer.IsDummy || pointer["m_FileID"].IsDummy || pointer["m_PathID"].IsDummy ||
                Number(pointer, "m_FileID") != 0 ? 0 : Number(pointer, "m_PathID");

            private FontUse Font(long id)
            {
                defaults ??= new Dictionary<long, FontUse>();
                if (!defaults.TryGetValue(id, out var use)) defaults.Add(id, use = new FontUse());
                return use;
            }

            // One serial scan per file. Keep the per-owner scratch out of each callback closure.
            private TextLinks links;
            private struct TextLinks
            {
                internal long Object, Script, Font, Renderer, Shared;
                internal bool HasShared, Invalid;
            }

            // A typed font reference can be the only relevant pointer in the type.
            // These extra readers may veto the approximation but do not own any draw.
            internal void CheckFontReader(AssetTypeTemplateField template, MemberSnapshot member, long owner,
                int externals, CancellationToken token)
            {
                try
                {
                    BundleScriptStripper.Scan(template, member.Objects[owner].Payload, member.Endianness, externals, token,
                        (external, id, offset, field, pointerType) =>
                        {
                            if (external == 0 && id != 0 && member.Objects.TryGetValue(id, out var target) &&
                                target.Type == (int)AssetClassID.MonoBehaviour)
                                (otherOwners ??= new HashSet<long>()).Add(id);
                        }, optionalSchema: true);
                }
                catch (NotSupportedException) { KeepAlpha(); }
            }

            // Reuse the pointer traversal, including explicit null slots. Missing
            // fields and external references do not establish a default binding.
            internal void ObserveLink(MemberSnapshot member, AssetClassID type,
                long owner, string field, int external, long id)
            {
                if (type is AssetClassID.MeshRenderer or AssetClassID.MonoBehaviour)
                {
                    switch (field)
                    {
                        case "/m_GameObject": links.Object = external == 0 ? id : 0; break;
                        case "/m_Script": links.Script = external == 0 ? id : 0; break;
                        case "/m_renderer":
                            links.Invalid |= external != 0;
                            links.Renderer = id;
                            break;
                        case "/m_Material":
                        case "/m_fontMaterial":
                            links.Invalid |= id != 0 || external != 0;
                            break;
                        case "/m_fontAsset" when type == AssetClassID.MonoBehaviour:
                            links.Invalid |= links.Font != 0;
                            links.Font = external == 0 ? id : 0;
                            return;
                        case "/m_sharedMaterial" when type == AssetClassID.MonoBehaviour:
                        case "/m_Materials/Array/0" when type == AssetClassID.MeshRenderer:
                            links.Invalid |= links.HasShared || external != 0;
                            links.HasShared = true;
                            links.Shared = id;
                            break;
                    }
                    if (type == AssetClassID.MeshRenderer)
                    {
                        if (field != "/m_Materials/Array/0" && IsArrayEntry(field, "/m_Materials/Array/")) links.Invalid = true;
                    }
                    else if (IsArrayEntry(field, "/m_fontSharedMaterials/Array/") ||
                        IsArrayEntry(field, "/m_fontMaterials/Array/")) links.Invalid |= id != 0 || external != 0;
                }
                if (external != 0 || id == 0 || !member.Objects.TryGetValue(id, out var target) ||
                    target.Type != (int)AssetClassID.MonoBehaviour) return;
                if (type == AssetClassID.MonoBehaviour && IsArrayEntry(field, "/m_FallbackFontAssetTable/Array/"))
                    (Font(owner).Fallbacks ??= new List<FontUse>()).Add(Font(id));
                else (otherOwners ??= new HashSet<long>()).Add(id);
            }

            internal void FinishOwner(AssetsManager manager, AssetsFileInstance assets, AssetClassID type,
                long id)
            {
                var current = links;
                links = default;
                bool slot = current.HasShared && !current.Invalid && current.Object != 0;
                if (type == AssetClassID.MeshRenderer && slot && (current.Shared == 0 || materials.ContainsKey(current.Shared)))
                    (slots ??= new Dictionary<long, (long, long)>()).Add(id, (current.Object, current.Shared));
                if (current.Font == 0) return;
                long renderer = slot && Owner(manager, assets, current.Script) == TextOwner.Component
                    ? TextRenderer(manager, assets, current.Object, id) : 0;
                if (renderer == 0 || current.Renderer != 0 && current.Renderer != renderer)
                    Font(current.Font).Ambiguous = true;
                else
                    (worldText ??= new List<(long, long, long, long)>()).Add((current.Font, current.Object, renderer, current.Shared));
            }

            // TextMeshPro.Awake resolves the Renderer with GetComponent. The serialized
            // cache can be null and matching back-pointers alone do not prove membership.
            private static long TextRenderer(AssetsManager manager, AssetsFileInstance assets, long owner, long text)
            {
                var file = assets.file;
                var game = file.GetAssetInfo(owner);
                if (game?.GetTypeId(file) != (int)AssetClassID.GameObject) return 0;
                var value = manager.GetBaseField(assets, game);
                if (value["m_Component"].IsDummy) return 0;
                long renderer = 0;
                bool attached = false;
                foreach (var entry in Items(value, "m_Component"))
                {
                    long id = Local(entry["component"]);
                    if (id == 0) return 0;
                    if (id == text)
                    {
                        if (attached) return 0;
                        attached = true;
                        continue;
                    }
                    var component = file.GetAssetInfo(id);
                    if (component == null) return 0;
                    switch ((AssetClassID)component.GetTypeId(file))
                    {
                        case AssetClassID.MeshRenderer:
                            if (renderer != 0) return 0;
                            renderer = id;
                            break;
                        case AssetClassID.Transform: case AssetClassID.RectTransform:
                        case AssetClassID.CanvasRenderer: case AssetClassID.MeshFilter:
                        case AssetClassID.Animator: case AssetClassID.MonoBehaviour: break;
                        default: return 0;
                    }
                }
                return attached ? renderer : 0;
            }

            private void IncludeDefaults(HashSet<long> meshes)
            {
                if (defaults == null) return;
                if (worldText != null)
                    foreach (var pair in worldText)
                    {
                        var use = Font(pair.Font);
                        if ((pair.Material == 0 || pair.Material == use.Material) && slots != null &&
                            slots.TryGetValue(pair.Renderer, out var slot) && slot == (pair.Object, pair.Material))
                            use.World = true;
                        else use.Ambiguous = true;
                    }
                var pending = new Queue<FontUse>();
                foreach (var pair in defaults)
                {
                    var use = pair.Value;
                    if (otherOwners?.Contains(pair.Key) == true) use.Ambiguous = true;
                    if (use.World) pending.Enqueue(use);
                    if (use.Fallbacks == null) continue;
                    foreach (var fallback in use.Fallbacks)
                        if (use.Material == 0 || fallback.Material == 0 || materials[use.Material] != materials[fallback.Material])
                            use.Ambiguous = fallback.Ambiguous = true;
                }
                while (pending.Count != 0)
                {
                    var font = pending.Dequeue();
                    if (font.Fallbacks == null) continue;
                    foreach (var next in font.Fallbacks)
                    {
                        if (next.World) continue;
                        next.World = true;
                        pending.Enqueue(next);
                    }
                }
                foreach (var use in defaults.Values)
                {
                    if (use.Material == 0) continue;
                    if (use.Ambiguous || !use.World)
                        plain.Remove(materials[use.Material]);
                    else meshes.Add(use.Material);
                }
            }

            internal int Apply(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
                Action<AssetFileInfo, AssetTypeValueField> commit, CancellationToken token)
            {
                if (!HasMaterials || member.Endianness) return 0;
                // A font can serve UI and world-space text simultaneously. Only a
                // matched world-space draw can opt in to the bloom approximation.
                HashSet<long> meshes = plain?.Count > 0 ? new HashSet<long>() : null;
                foreach (var pair in renderers)
                    if (!components.Contains(pair)) Exclude(materials[pair.Material]);
                    else meshes?.Add(pair.Material);
                if (meshes != null) IncludeDefaults(meshes);
                var selected = new SortedSet<long>();
                foreach (var pair in materials)
                {
                    if (owned.Contains(pair.Key)) selected.Add(pair.Value);
                    else Exclude(pair.Value);
                    if (meshes != null && !meshes.Contains(pair.Key)) plain.Remove(pair.Value);
                }
                int count = 0;
                foreach (var id in selected)
                {
                    token.ThrowIfCancellationRequested();
                    if (!shaders.Contains(id)) continue;
                    var info = assets.file.GetAssetInfo(id);
                    if (info.Replacer != null) continue;
                    var tree = manager.GetBaseField(assets, info);
                    try { Retarget(tree, member.UnityVersion, token, plain?.Contains(id) == true); }
                    catch (UnsupportedShaderException) { continue; }
                    catch (UnsupportedProgramException e) when (e.Kind == ProgramRejectionKind.Unsupported) { continue; }
                    commit(info, tree);
                    ++count;
                }
                return count;
            }

            private static bool UsesMaterialAtlas(AssetTypeValueField form, AssetTypeValueField pass, Func<long, string> name)
            {
                foreach (var row in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                    if (Items(row, "m_TextureParams").Count != 0) return false;
                var properties = CurrentUrpForwardAdapterProof.IndexOriginalSpiProperties(Items(Field(form, "m_PropInfo"), "m_Props"));
                foreach (var row in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                {
                    bool atlas = false;
                    foreach (var texture in Items(row, "m_TextureParams"))
                    {
                        string key = name(Number(texture, "m_NameIndex"));
                        if (Number(texture, "m_Dim") != 2 || ShaderSerializationSchema.MultisampledTexture(texture) ||
                            !properties.TryGetValue(key, out var prop) || Number(prop, "m_Type") != 4 ||
                            Number(Field(prop, "m_DefTexture"), "m_TexDim") != 2) return false;
                        if (key == "_MainTex") atlas = true;
                    }
                    if (!atlas) return false;
                }
                return true;
            }

            private void Retarget(AssetTypeValueField tree, string version, CancellationToken token, bool nonEmissive)
            {
                Require(ShaderSerializationSchema.TryRead(tree, out var schema), "Unknown text serialization");
                var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
                Require(subs.Count == 1, "Multiple text subshaders");
                var passes = Items(subs[0], "m_Passes");
                Require(passes.Count == 1 && Number(passes[0], "m_Type") == 0 && Number(passes[0], "m_ProgramMask") == 6,
                    "Expected a single vertex/fragment text pass");
                var pass = passes[0];
                var names = DirectionalLightingPlan.ReadPassNames(pass);
                string Name(long id) => names.TryGetValue(id, out string name) ? name :
                    throw new UnsupportedShaderException("Unknown text parameter");
                var edits = new Dictionary<int, (int Slot, int Offset)>();
                ShaderProgramLayout table;
                if (schema.IsPlayer)
                {
                    var inspection = Unity2021ShaderSchema.Inspect(tree, out table);
                    foreach (var variant in inspection.Variants)
                        if (variant.StageName == "progVertex")
                        {
                            var parameters = inspection.Parameters[variant.ParameterIndex];
                            Require(!parameters.Groups.Any(g => g.Parameters.Any(p => p.Name == Gradient)),
                                "Additional gradient parameter in a variant");
                            Inspect(variant.ProgramIndex, variant.CommonParameters);
                        }
                }
                else
                {
                    table = ShaderProgramLayout.Read(tree, schema.EntrySize, version);
                    foreach (var record in Items(Field(pass, "progVertex"), "m_SubPrograms"))
                    {
                        int index = checked((int)Number(record, "m_BlobIndex"));
                        RequireValid((uint)index < (uint)table.TargetPrograms.Count, "Text program out of range");
                        UnityBindings.Validate(UnityProgram.Parse(table.TargetPrograms[index]), record, Name);
                        Inspect(index, record);
                    }
                }
                Require(!table.IsMixed && edits.Count > 0, "No standalone D3D11 text layout");
                var output = new List<byte[]>(table.TargetPrograms);
                foreach (var edit in edits)
                {
                    token.ThrowIfCancellationRequested();
                    var program = UnityProgram.Parse(output[edit.Key]);
                    program.Dxbc = DxbcTextScale.Retarget(program.Dxbc, edit.Value.Slot, edit.Value.Offset, mapping);
                    output[edit.Key] = program.Encode();
                }
                // The mesh path excludes font-owned passes. Use the corrected glyph
                // layout for both eyes, retaining it even if stereo is unsupported.
                bool addedStereo = false;
                if (projectStereo && !schema.IsPlayer && schema.HasLocalKeywordArrays && schema.EntrySize != 8 &&
                    names.ContainsValue("UNITY_SINGLE_PASS_STEREO") && !names.ContainsValue("STEREO_INSTANCING_ON") &&
                    !names.ContainsValue("SHADOWS_SCREEN") && !names.ContainsValue("VERTEXLIGHT_ON") &&
                    !Field(pass, "m_HasInstancingVariant").AsBool && !ShaderSerializationSchema.ProceduralInstancing(pass))
                {
                    try
                    {
                        if (UsesMaterialAtlas(Field(tree, "m_ParsedForm"), pass, Name))
                        {
                            var copy = pass.Clone();
                            var projected = new List<byte[]>(output);
                            if (StereoBlitRule.Append(copy, null, null, projected, doubleWide: true) == StereoBlitStatus.Added)
                            {
                                passes[0] = pass = copy;
                                output = projected;
                                addedStereo = true;
                            }
                        }
                    }
                    catch (UnsupportedShaderException) { }
                    catch (UnsupportedProgramException e) when (e.Kind == ProgramRejectionKind.Unsupported) { }
                }
                table.Write(output);
                var verified = schema.IsPlayer ? Unity2021ShaderSchema.Inspect(tree, out _, converted: true).Entries :
                    ShaderProgramLayout.Read(tree, schema.EntrySize, version, true).TargetPrograms;
                RequirePreserved(output.Count == verified.Count, "Rewritten text program count differs");
                for (int i = 0; i < output.Count; ++i)
                    RequirePreserved(output[i].AsSpan().SequenceEqual(verified[i]), "Rewritten text program table differs");

                // A material may be shared by several text components. Tell a host
                // that would substitute a player shader which assets now work as-is.
                if (mapping)
                {
                    const string marker = "BSLOP_TEXT_UV";
                    var tags = Field(subs[0], "m_Tags");
                    foreach (var entry in Items(tags, "tags"))
                        Require(!string.Equals(Text(entry, "first"), marker, StringComparison.OrdinalIgnoreCase),
                            "Conflicting text layout tag");
                    AppendPair(Array(Field(tags, "tags")), marker, "1");
                }
                if (nonEmissive && SuppressEmission(Field(pass, "m_State"))) ++NonEmissiveShaders;
                if (addedStereo) ++StereoShaders;

                void Inspect(int index, AssetTypeValueField parameters)
                {
                    int slot = -1, offset = -1;
                    foreach (var group in Items(parameters, "m_ConstantBuffers"))
                    foreach (var parameter in Items(group, "m_VectorParams"))
                    {
                        if (Name(Number(parameter, "m_NameIndex")) != Gradient) continue;
                        long owner = Number(group, "m_NameIndex");
                        offset = checked((int)Number(parameter, "m_Index"));
                        Require(slot < 0 && Name(owner) == "$Globals" && Number(parameter, "m_Type") == 0 &&
                            Number(parameter, "m_Dim") == 1 && Number(parameter, "m_ArraySize") == 0 &&
                            offset >= 0 && offset <= Number(group, "m_Size") - 4, "Invalid gradient field");
                        foreach (var binding in Items(parameters, "m_ConstantBufferBindings"))
                        {
                            if (Number(binding, "m_NameIndex") != owner) continue;
                            Require(slot < 0, "Duplicate gradient slot");
                            slot = checked((int)Number(binding, "m_Index"));
                        }
                    }
                    Require(slot >= 0 && (!edits.TryGetValue(index, out var previous) || previous == (slot, offset)),
                        "Missing or ambiguous gradient field");
                    edits[index] = (slot, offset);
                }
            }

            // Beat Saber's bloom consumes destination alpha. Cover the background
            // in proportion to glyph coverage without adding an emission signal.
            private static bool SuppressEmission(AssetTypeValueField state)
            {
                if (Field(state, "rtSeparateBlend").AsBool || !Fixed(state, "zWrite", 0) ||
                    !Fixed(state, "alphaToMask", 0)) return false;
                var blend = Field(state, "rtBlend0");
                if (!Fixed(blend, "srcBlend", 1) || !Fixed(blend, "destBlend", 10) ||
                    !Fixed(blend, "srcBlendAlpha", 1) || !Fixed(blend, "destBlendAlpha", 10) ||
                    !Fixed(blend, "blendOp", 0) || !Fixed(blend, "blendOpAlpha", 0)) return false;
                Field(Field(blend, "srcBlendAlpha"), "val").AsFloat = 0;
                return true;
            }
        }
    }
}
