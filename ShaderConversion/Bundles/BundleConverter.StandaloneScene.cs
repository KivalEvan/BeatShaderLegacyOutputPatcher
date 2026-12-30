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
        // A request-local handoff. A private pass belongs to one exact converted
        // report. It cannot discharge that report's original runtime obligations.
        internal sealed class StandaloneScene : Dictionary<ShaderConversionReport, ScenePass> { }

        internal sealed class ScenePass
        {
            internal const string OpaqueTexture = "_CameraOpaqueTexture";
            internal AssetTypeValueField Shader;
            internal string Color;
            internal bool PerObject, Depth;
            internal int SourcePass;
        }

        private static void PrepareStandaloneScene(AssetsManager manager, AssetsFileInstance assets, MemberSnapshot member,
            Dictionary<long, AssetTypeValueField> originals, Dictionary<long, ShaderRewrite> rewrites,
            StandaloneScene scene, CancellationToken token)
        {
            using var span = ConversionMeasurements.BeginSpan("preparation.scene");
            try
            {
                // Private companions cannot change pass indices on an authored shader,
                // claim an auxiliary pass or move a material to another queue.
                var requested = new List<long>();
                foreach (var pair in rewrites)
                {
                    token.ThrowIfCancellationRequested();
                    var report = pair.Value.Report;
                    if (report.NativeUrpCamera != null || report.RuntimeRequirements.Count == 0 ||
                        !SceneColorPlan.IsStandaloneDraw(originals[pair.Key], report)) continue;
                    requested.Add(pair.Key);
                }
                if (requested.Count == 0) return;
                requested.Sort();
                foreach (var tree in originals.Values)
                    if (ShaderInputValidation.LargeStandaloneStage(tree)) return;

                const StereoRenderingInputs inputs = StereoRenderingInputs.DirectionalLighting |
                    StereoRenderingInputs.NativeTransparentDepth;
                const StereoProgramRepairs repairs = StereoProgramRepairs.UnlitForwardBase |
                    StereoProgramRepairs.NativeForwardVariants;
                var forward = PrepareForwardPlan(manager, assets, inputs, repairs, true, true, token);
                forward.StandaloneMeshes = true;
                using var addressFacts = DxbcAddressRequestScope.Begin();
                var captures = new SceneColorPlan(true, true) { Directional = forward };
                captures.Read(manager, assets, member, token, originals);
                if ((captures.ReservedInputs & inputs) != 0 || !forward.HasCandidates) return;
                ReadSceneOwners(manager, assets, member, System.Array.Empty<StereoBlit>(), System.Array.Empty<StereoBlitStatus>(),
                    captures, null, default, inputs, null, token, out _);
                foreach (var id in requested)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var pass = captures.ProjectStandalone(id, member.UnityVersion, token);
                        if (pass != null) scene.Add(rewrites[id].Report, pass);
                    }
                    catch (UnsupportedShaderException)
                    {
                        // An unproved continuation has no authority over sibling passes.
                        ConversionMeasurements.Add("preparation.scene.unavailable");
                    }
                }
            }
            catch (UnsupportedShaderException)
            {
                // Shared ownership or ambiguous bindings make this alternative
                // unavailable. Ordinary conversion and its diagnostics stay intact.
                ConversionMeasurements.Add("preparation.scene.unsupported");
            }
        }

        private sealed partial class SceneColorPlan
        {
            internal static bool IsStandaloneDraw(AssetTypeValueField shader, ShaderConversionReport report)
            {
                var form = Field(shader, "m_ParsedForm");
                var subs = Items(form, "m_SubShaders");
                if (subs.Count != 1 || Items(form, "m_Dependencies").Count != 0) return false;
                if (Items(shader, "m_Dependencies").Count != 0 || Text(form, "m_FallbackName").Length != 0)
                {
                    // A fallback can point outside this member. Only the ordinary
                    // conversion's authenticated primary may stand on its own.
                    bool primary = false;
                    foreach (var input in report.RuntimeRequirements)
                        if (input.AuthoredSubshaderSelection is { AuthoredSubshaderCount: 1 }) primary = true;
                    if (!primary) return false;
                }
                var passes = Items(subs[0], "m_Passes");
                if (passes.Count != 1 && !(passes.Count == 2 && Number(passes[0], "m_Type") == 2)) return false;
                var draw = passes[passes.Count - 1];
                return Number(draw, "m_Type") == 0 && Number(draw, "m_ProgramMask") == 6 &&
                    CaptureMode(draw).Equals("ForwardBase", StringComparison.OrdinalIgnoreCase);
            }

            internal ScenePass ProjectStandalone(long id, string version, CancellationToken token)
            {
                if (!Directional.StandaloneOwner(id)) return null;
                AssetTypeValueField shader;
                List<byte[]> pending = null;
                Action<AssetTypeValueField> verify = null;
                if (records.TryGetValue(id, out var c))
                {
                    if (c.Index != 0 || c.Early || c.Instanced || c.TexelSize || !c.Enabled || c.Owners == 0 ||
                        !Directional.CanComposeCapture(id, c.Reader)) return null;
                    foreach (var other in records.Values)
                        if (other != c && other.Binding == c.Binding && (other.Reader || !c.Unnamed)) return null;
                    PrepareCaptureReader(c, version);
                    shader = c.Shader;
                    pending = c.ProjectedPrograms;
                    if (c.Reader && !c.Schema.IsPlayer)
                        verify = tree => VerifyComposedReader(c, tree, version, null);
                }
                else
                {
                    shader = Directional.StandaloneSource(id);
                    if (eyeCandidates.TryGetValue(id, out var eye) && !eye.OriginalMono &&
                        MarkerlessStaticSpiRepair.TryPrepare(eye.Shader, version, sharedViewport, true,
                            out var repaired, out pending, out _, nativeCameraPass: NativeCameraPass))
                        shader = repaired;
                }
                var result = Directional.ProjectStandalone(id, shader, pending, version, verify, c != null && !c.Reader);
                if (result == null || c == null) return result;
                var passes = PassArray(result.Shader);
                var draw = passes.Children[1];
                ReplaceArray(passes, new List<AssetTypeValueField> { draw });
                result.SourcePass = 1;
                if (c.Reader)
                {
                    DirectionalLightingPlan.BindSceneColor(result.Shader, draw, c.Schema, version, c.Binding, token);
                    result.Color = c.Binding;
                    result.PerObject = c.Unnamed;
                }
                return result;
            }
        }

        private sealed partial class DirectionalLightingPlan
        {
            internal bool StandaloneMeshes;

            // Retained stock already owns the camera's resolved opaque image. Give
            // this private draw a direct read instead of publishing the asset's
            // global name, which may also belong to another mod or camera.
            internal static void BindSceneColor(AssetTypeValueField shader, AssetTypeValueField pass,
                ShaderSerializationSchema schema, string version, string source, CancellationToken token)
            {
                const string target = ScenePass.OpaqueTexture;
                const string texel = target + "_TexelSize";
                var names = ReadPassNames(pass);
                var form = Field(shader, "m_ParsedForm");
                Require(!names.ContainsValue(target) && !names.ContainsValue(texel) &&
                    !Items(Field(form, "m_PropInfo"), "m_Props").Any(p => Text(p, "m_Name") is target or texel) &&
                    !ShaderSerializationSchema.NonModifiableTextures(shader).Any(p => Text(p, "first") is target or texel),
                    "Private scene color conflicts with an authored input");
                if (schema.IsPlayer)
                {
                    // Packed textures live in typed parameter entries. Never rename
                    // executable strings or infer a texture from a property name.
                    var inspection = Unity2021ShaderSchema.Inspect(shader, out var layout);
                    var entries = new HashSet<int>();
                    foreach (var variant in inspection.Variants)
                    {
                        token.ThrowIfCancellationRequested();
                        var parameters = inspection.Parameters[variant.ParameterIndex];
                        var pixel = variant.StageName == "progFragment";
                        bool stereo = inspection.Programs[variant.ProgramIndex].Keywords.Contains(StereoOnly[0]);
                        int count = 0;
                        foreach (var binding in parameters.Bindings)
                        {
                            Require(binding.Name != target && binding.Name != texel, "Ambiguous packed camera image");
                            if (binding.Name != source) continue;
                            Require(pixel && binding.Kind == 0 && binding.TextureFlags == (stereo ? 10 : 4),
                                "Unverified packed camera image dimension");
                            count++;
                        }
                        if (!pixel) continue;
                        Require(count == 1, "Expected one packed camera image per fragment");
                        entries.Add(variant.ParameterIndex);
                    }
                    foreach (int index in entries)
                    {
                        var parameters = inspection.Parameters[index];
                        foreach (var binding in parameters.Bindings)
                            if (binding.Name == source) binding.Name = target;
                        inspection.Entries[index] = parameters.Encode();
                    }
                    layout.Write(inspection.Entries);
                    var reads = PackedSceneColorProof.Inspect(shader,
                        new HashSet<string>(StringComparer.Ordinal) { source, target }, target, token);
                    Require(reads.OtherNames.Count == 0 && reads.Reads.Count > 0 &&
                        reads.Reads.All(t => t.Binding == target && (t.Spi ? t.Verified : t.Dimension == 2)),
                        "The private player image lost an exact eye or binding");
                    return;
                }

                var classic = ShaderProgramLayout.Read(shader, schema.EntrySize, version, true);
                Require(!classic.IsMixed, "Private scene color needs one platform");
                var programs = classic.TargetPrograms;
                string Name(long index) => ResolveName(names, index);
                int alias = RegisterPassName(pass, names, target);
                var remapped = new Dictionary<int, int>();
                foreach (var row in Items(Field(pass, "progFragment"), "m_SubPrograms"))
                {
                    token.ThrowIfCancellationRequested();
                    var pixel = StereoBlitRule.ReadSelector(row, false, programs, Name);
                    AssetTypeValueField slot = null;
                    foreach (var texture in Items(row, "m_TextureParams"))
                    {
                        if (Name(Number(texture, "m_NameIndex")) != source) continue;
                        Require(slot == null && Number(texture, "m_Dim") == (pixel.Keywords.Contains(StereoOnly[0]) ? 5 : 2),
                            "Ambiguous scene image or camera mode");
                        slot = texture;
                    }
                    Require(slot != null, "Missing private scene-color slot");
                    int original = checked((int)Number(row, "m_BlobIndex"));
                    if (!remapped.TryGetValue(original, out int replacement))
                    {
                        pixel.Bindings = UnityBindings.RewriteTextureAlias(pixel, row, Name, System.Array.Empty<BufferBindingEdit>(),
                            source, target, checked((int)Number(slot, "m_Index")));
                        replacement = programs.Count;
                        programs.Add(pixel.Encode());
                        remapped.Add(original, replacement);
                    }
                    SetNumber(Field(slot, "m_NameIndex"), alias);
                    SetNumber(Field(row, "m_BlobIndex"), replacement);
                    var check = StereoBlitRule.ReadSelector(row, false, programs, Name);
                    RequirePreserved(check.Dxbc.SequenceEqual(pixel.Dxbc), "Scene binding changed executable code");
                }
                classic.Write(programs);
            }

            internal bool StandaloneOwner(long id)
                => CanCompose(id) && candidates[id] is { Route: ForwardRoute.Standard, Unlit: true, Mode: not null,
                    Instanced: false, Next: null, Warmups: null, PlayerWarmups: null, PackedMaterialsWithoutMesh.Count: 0 };

            internal AssetTypeValueField StandaloneSource(long id) => candidates[id].Shader;

            internal ScenePass ProjectStandalone(long id, AssetTypeValueField shader, List<byte[]> pending, string version,
                Action<AssetTypeValueField> verify, bool unread)
            {
                var projected = ComposeStereo(id, shader, pending, version, out var pass, verify, true, unread);
                if (projected == null || pass.ProbeLighting || pass.NativeGlobals || pass.NativeBloom ||
                    pass.NativeFog || pass.NativeDepth && pass.PackedStereo) return null;
                return new ScenePass { Shader = projected, Depth = pass.NativeDepth };
            }
        }
    }
}
