using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    internal static partial class StereoBlitRule
    {
        // These fields belong to both banks. Only the explicit draw bank includes quad VP. V and P
        // in UnityStereoGlobals have different semantics and are deliberately omitted.
        internal static bool IsSceneMatrix(string name)
            => name == "unity_StereoCameraToWorld"
                || name == "unity_StereoCameraProjection" || name == "unity_StereoCameraInvProjection";

        internal static bool IsSceneCameraField(string name)
            => IsSceneMatrix(name) || name == "unity_StereoWorldSpaceCameraPos";

        // Stage the complete selector pair before changing either stage. Scene-only
        // bindings leave vertex placement alone and supply only the real eye camera.
        internal static bool TryBindSceneCamera(AssetTypeValueField pass, List<byte[]> programs, bool sceneOnly = false)
        {
            const string original = "UnityStereoGlobals";
            string alias = sceneOnly ? StereoBlitResult.SceneCameraBuffer : StereoBlitResult.FullscreenCameraBuffer;
            if (Number(pass, "m_Type") != 0 || Number(pass, "m_ProgramMask") != 6) return false;
            var pairs = Items(pass, "m_NameIndices");
            bool hasCamera = false;
            foreach (var pair in pairs)
            {
                string name = Text(pair, "first");
                if (IsSceneCameraField(name))
                {
                    hasCamera = true;
                    break;
                }
            }
            if (!hasCamera) return false;
            int mark = programs.Count;
            try
            {
                var names = pairs.ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                long next = names.Keys.Max() + 1;
                Require(next <= ushort.MaxValue && !names.ContainsValue(alias), "Unavailable fullscreen camera alias");
                string Name(long k) => names.TryGetValue(k, out var n) ? n : throw new ShaderValidationException("Unknown camera field");
                string Semantic(AssetTypeValueField f) => Name(Number(f, "m_NameIndex"));
                bool StereoRow(AssetTypeValueField r) => Items(r, Globals).Any(k => Name(Number(k)) == Stereo);
                var vertices = Items(Field(pass, "progVertex"), "m_SubPrograms").Where(StereoRow).ToArray();
                var pixels = Items(Field(pass, "progFragment"), "m_SubPrograms").Where(StereoRow).ToArray();
                var edits = new List<(AssetTypeValueField Row, AssetTypeValueField Bank, UnityProgram Program, bool Vertex)>();

                AssetTypeValueField SceneBank(AssetTypeValueField row, bool vertex)
                {
                    var bank = Items(row, "m_ConstantBuffers").FirstOrDefault(b => Semantic(b) == original);
                    if (bank == null) return null;
                    bool scene = false;
                    foreach (var matrix in Items(bank, "m_MatrixParams"))
                    {
                        string name = Semantic(matrix);
                        if (vertex && name == "unity_StereoMatrixVP") continue;
                        Require(IsSceneCameraField(name), "Mixed fullscreen matrix consumers");
                        scene = true;
                    }
                    foreach (var vector in Items(bank, "m_VectorParams"))
                    {
                        Require(Semantic(vector) == "unity_StereoWorldSpaceCameraPos", "Mixed fullscreen vector consumers");
                        scene = true;
                    }
                    return scene ? bank : null;
                }

                AssetTypeValueField Partner(AssetTypeValueField row, AssetTypeValueField[] other)
                {
                    AssetTypeValueField match = null;
                    foreach (var candidate in other)
                    {
                        if (Number(row, "m_ShaderHardwareTier") != Number(candidate, "m_ShaderHardwareTier")
                            || !Items(candidate, Globals).Select(Number).SequenceEqual(Items(row, Globals).Select(Number))
                            || !Items(candidate, "m_LocalKeywordIndices").Select(Number)
                                .SequenceEqual(Items(row, "m_LocalKeywordIndices").Select(Number))) continue;
                        Require(match == null, "Ambiguous fullscreen eye selector");
                        match = candidate;
                    }
                    Require(match != null, "Unmatched fullscreen eye selector");
                    return match;
                }

                foreach (var row in vertices)
                {
                    var vsBank = SceneBank(row, true);
                    var fragment = Partner(row, pixels);
                    var psBank = SceneBank(fragment, false);
                    if (vsBank == null && psBank == null) continue;
                    // A bundle cannot authorize replacing a vertex transform. A fragment
                    // reconstructing the scene from an existing stereo image needs no such change.
                    if (sceneOnly)
                        Require(vsBank == null && psBank != null &&
                            Items(psBank, "m_MatrixParams").Any(m => IsSceneMatrix(Semantic(m))) &&
                            Items(fragment, "m_TextureParams").Any(t => Number(t, "m_Dim") == 5 &&
                                !ShaderSerializationSchema.MultisampledTexture(t)), "No independent camera reconstruction");
                    Require(Partner(fragment, vertices) == row, "Unpaired fullscreen vertex");
                    var vs = ReadSelector(row, true, programs, Name);
                    var ps = ReadSelector(fragment, false, programs, Name);
                    var linked = D3D11Original2021Source.ValidateFullscreenCameraAliasLink(
                        vs.Dxbc, OriginalSpiSourceLayout.Read(row, Name, 1, true).Plan,
                        ps.Dxbc, OriginalSpiSourceLayout.Read(fragment, Name, 0, true).Plan);
                    RequireProgram(linked.RejectionKind, string.Join(" ", linked.Diagnostics));
                    if (vsBank != null) edits.Add((row, vsBank, vs, true));
                    if (psBank != null) edits.Add((fragment, psBank, ps, false));
                }
                foreach (var pixel in pixels)
                    if (SceneBank(pixel, false) != null) Partner(pixel, vertices);
                if (edits.Count == 0) return false;

                var indices = ShaderFields.Array(Field(pass, "m_NameIndices"));
                names.Add(next, alias);
                AppendPair(indices, alias, (int)next);
                var bindings = new[] { new BufferBindingEdit { SourceName = original, TargetName = alias, TargetSize = 1088 } };
                foreach (var (row, bank, program, vertex) in edits)
                {
                    program.Bindings = UnityBindings.Rewrite(program, row, Name, bindings, null);
                    var binding = Items(row, "m_ConstantBufferBindings").Single(b => Semantic(b) == original);
                    SetNumber(Field(bank, "m_NameIndex"), next);
                    SetNumber(Field(binding, "m_NameIndex"), next);
                    SetNumber(Field(row, "m_BlobIndex"), programs.Count);
                    programs.Add(program.Encode());
                    var reread = ReadSelector(row, vertex, programs, Name);
                    RequirePreserved(program.Dxbc.SequenceEqual(reread.Dxbc), "Fullscreen camera alias changed executable code");
                }
                indices.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
                return true;
            }
            catch (UnsupportedShaderException)
            {
                // The owner discards this pass clone. No partially rewritten row can be published.
                programs.RemoveRange(mark, programs.Count - mark);
                return false;
            }
        }
    }
}
