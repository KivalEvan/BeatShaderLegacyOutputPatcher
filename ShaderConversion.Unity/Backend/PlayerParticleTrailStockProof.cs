using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    // Particle trails are submitted by Unity's RendererList. Use the real MONO
    // programs for mono views and the qualified SPI derivatives for stereo views.
    internal static class PlayerParticleTrailStockProof
    {
        private const string Spi = "STEREO_INSTANCING_ON";
        private const string Marker = SupportContract.Keyword;
        private const string StereoBank = "UnityStereoGlobals";
        private const string StockBank = "UnityStereoViewBuffer";

        internal static bool IsCandidate(Original2021PlayerCameraArtifact player)
            => player.HasNoShadowPassOrInputs && player.AuthoredSelection == null && player.OmittedPasses.Count == 0
                && player.ExecutionPassCount == 1 && player.MonoCameraProof.Banks.Count == 1
                && player.MonoCameraProof.Banks[0].Parameters.Count == 1
                && player.MonoCameraProof.Banks[0].Parameters[0] is { Semantic: "unity_StereoMatrixVP", MatrixRows: 4, ArrayCount: 2 };

        internal static byte[][] Programs(AssetTypeValueField tree)
        {
            Unity2021ShaderInspection table;
            try { table = Unity2021ShaderSchema.Inspect(tree); }
            catch (Exception e) when (e is UnsupportedShaderException || e is ShaderValidationException || e is UnsupportedProgramException)
            { throw new NotSupportedException("Invalid private particle program layout.", e); }
            return table.Programs.Keys.OrderBy(index => index).Select(index => table.Entries[index]).ToArray();
        }

        internal static AssetTypeValueField Project(AssetTypeValueField source, Original2021PlayerCameraArtifact player, out RuntimeBufferPlan[] plans)
        {
            try { return ProjectCore(source, player, out plans); }
            catch (Exception e) when (e is UnsupportedShaderException || e is ShaderValidationException || e is UnsupportedProgramException)
            { throw new NotSupportedException("Player particle trail: " + e.Message, e); }
        }

        private static AssetTypeValueField ProjectCore(AssetTypeValueField source, Original2021PlayerCameraArtifact player, out RuntimeBufferPlan[] plans)
        {
            Require(IsCandidate(player), "The camera family has other execution roles.");
            player.ValidateSource(source, player.Report);
            var tree = source.Clone();
            var pass = Items(Items(Field(tree, "m_ParsedForm"), "m_SubShaders").Single(), "m_Passes").Single();
            var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
            var inspection = Unity2021ShaderSchema.Inspect(tree);
            var output = inspection.Entries.ToList();
            var frames = LegacyCameraProfiles.PerFrame();
            var time = LegacyCameraProfiles.Create(144);
            var mono = new Dictionary<Unity2021PlayerVariant, Unity2021OriginalSourceLayout>();
            var shifted = new Dictionary<int, int>();
            // Keep the original MONO selectors. A compatibility-marked MONO can
            // displace the native SPI choice on a particle draw.
            var variants = new Dictionary<(int, string, string), Unity2021PlayerVariant>();
            foreach (var v in inspection.Variants)
            {
                var keywords = inspection.Programs[v.ProgramIndex].Keywords;
                Require(!keywords.Any(k => k.Contains("\0")), "Invalid player keyword.");
                var key = (v.Bucket, v.StageName, string.Join("\0", keywords));
                Require(!variants.ContainsKey(key), "Ambiguous player selector in a trail pass.");
                variants.Add(key, v);
            }
            bool usesTime = false;
            foreach (var key in new[] { frames.BindingName, time.BindingName, StockBank })
                Require(!names.Values.Contains(key) && !player.PropertyTypes.ContainsKey(key) && !inspection.KeywordNames.Contains(key)
                    && inspection.Parameters.Values.All(p => !p.Groups.Any(g => g.Name == key) && !p.Bindings.Any(b => b.Name == key)),
                    "Private camera bank collides with a stored resource.");
            var marked = inspection.Variants.Where(v => inspection.Programs[v.ProgramIndex].Keywords.Contains(Marker)).ToArray();
            Require(marked.Length > 0 && inspection.Variants.Count == 3 * marked.Length && inspection.Programs.Count == inspection.Variants.Count,
                "Trail needs complete mono, stereo and converted stereo programs.");
            foreach (var selected in marked)
            {
                var spi = inspection.Programs[selected.ProgramIndex];
                var sourceTag = spi.Keywords.Where(k => k != Marker).ToArray();
                var tag = sourceTag.Where(k => k != Spi).ToArray();
                Require(variants.TryGetValue((selected.Bucket, selected.StageName, string.Join("\0", tag)), out var original)
                    && spi.Keywords.Contains(Spi), "Missing authored MONO partner.");
                Require(variants.TryGetValue((selected.Bucket, selected.StageName, string.Join("\0", sourceTag)), out var retained)
                    && retained.ParameterIndex == selected.ParameterIndex, "Missing retained SPI parameter association.");
                var program = inspection.Programs[original.ProgramIndex];
                Require(program.Bindings.SequenceEqual(spi.Bindings), "The mono and stereo channel declarations disagree.");
                int stage = selected.StageName == "progVertex" ? 1 : 0;
                var layout = Read(original);
                var stereo = Read(selected);
                mono.Add(original, layout);
                var other = layout.Buffers.Where(b => b.BindingName != "UnityPerFrame" && b.BindingName != "UnityPerCamera").ToArray();
                var otherStereo = stereo.Buffers.Where(b => b.BindingName != StereoBank && b.BindingName != "UnityPerCamera").ToArray();
                Require(layout.Textures.Count == stereo.Textures.Count && layout.Textures.Zip(stereo.Textures, (a, b) =>
                        a.BindingName == b.BindingName && a.Register == b.Register && a.UnityDimension == b.UnityDimension
                        && a.SamplerRegister == b.SamplerRegister).All(same => same)
                    && other.Length == otherStereo.Length && other.Zip(otherStereo, PreparedMonoCameraAliasProof.SamePlayerBuffer).All(same => same),
                    "The active stages consume different non-camera inputs.");
                foreach (var bank in layout.Buffers.Concat(stereo.Buffers))
                {
                    if (bank.BindingName == "UnityPerCamera")
                    {
                        Require((bank.VariantByteSize == 144 || bank.VariantByteSize == 128) && bank.Fields.All(f =>
                            f.BindingName == "_Time" && f.ByteOffset == 0 && f.Columns == 4 && f.UnityNumericType == 0), "Other camera inputs need a separate producer.");
                        usesTime = true;
                    }
                    if (bank.BindingName == "UnityPerFrame")
                        Require(bank.VariantByteSize == 368 && bank.Fields.Count == 1 && bank.Fields[0].BindingName == "unity_MatrixVP"
                            && bank.Fields[0].ByteOffset == 272 && bank.Fields[0].Rows == 4, "Unknown mono projection layout.");
                }
                if (stage == 1)
                {
                    Require(layout.Buffers.Any(b => b.BindingName == "UnityPerFrame") && stereo.Buffers.Count(b => b.BindingName == StereoBank) == 1,
                        "Missing native view projection.");
                    var camera = stereo.Buffers.Single(b => b.BindingName == StereoBank);
                    Require(camera.CommonByteSize == 0 && camera.VariantByteSize == 1088 && camera.Fields.Count == 1
                        && camera.Fields[0].BindingName == "unity_StereoMatrixVP" && camera.Fields[0].ArrayElements == 2,
                        "The vertex stereo bank is not a private VP pair.");
                    int offset = camera.Fields[0].ByteOffset;
                    int target = ParticleStockStereoProjection.FieldOffset(camera.Fields[0].BindingName);
                    var mapping = Enumerable.Range(0, 8).ToDictionary(row => offset / 16 + row, row => target / 16 + row);
                    var converted = spi.Clone();
                    converted.Dxbc = D3D11CurrentUrpStereoAdapter.Relocate(spi.Dxbc, stage, camera.Register, mapping);
                    output[selected.ProgramIndex] = converted.Encode();
                    if (!shifted.TryGetValue(selected.ParameterIndex, out int index))
                    {
                        var parameters = Unity2021Parameters.Parse(inspection.Entries[selected.ParameterIndex]);
                        var group = parameters.Groups.Single(g => g.Name == StereoBank);
                        var binding = parameters.Bindings.Single(b => b.Name == StereoBank);
                        Require(binding.Kind == 1 && binding.Slot == camera.Register && group.Parameters.Count == 1
                            && group.Parameters[0].Offset == offset && group.Structures.Count == 0, "Incomplete stereo parameter storage.");
                        group.Name = binding.Name = StockBank; group.Size = ParticleStockStereoProjection.TargetRows * 16; group.Parameters[0].Offset = target;
                        index = output.Count; output.Add(parameters.Encode()); shifted.Add(selected.ParameterIndex, index);
                    }
                    SetNumber(selected.ParameterReference, index);
                }
                else Require(!stereo.Buffers.Any(b => b.BindingName == StereoBank), "Fragment stereo reads require a separate provider.");

                Unity2021OriginalSourceLayout Read(Unity2021PlayerVariant v)
                    => Unity2021OriginalSourceLayout.ReadWithSource(inspection.Parameters[v.ParameterIndex], v.CommonParameters,
                        names, stage, v == selected, inspection.Programs[v.ProgramIndex].Dxbc);
            }
            foreach (var state in player.SourceFamily.Passes[0].States)
            {
                Unity2021PlayerVariant Select(string stage)
                {
                    var candidates = mono.Keys.Where(v => v.StageName == stage).ToArray();
                    var domain = new HashSet<string>(candidates.SelectMany(v => inspection.Programs[v.ProgramIndex].Keywords));
                    var selected = candidates.Where(v => state.All(p => !domain.Contains(p.Key)
                        || inspection.Programs[v.ProgramIndex].Keywords.Contains(p.Key) == p.Value)).ToArray();
                    Require(selected.Length == 1, "The feature set lacks a unique authored MONO stage.");
                    return selected[0];
                }
                var vs = Select("progVertex"); var ps = Select("progFragment");
                var link = D3D11Original2021Source.ValidateLink(inspection.Programs[vs.ProgramIndex].Dxbc, mono[vs].Plan,
                    inspection.Programs[ps.ProgramIndex].Dxbc, mono[ps].Plan);
                Require(link.Success, "Authored mono trail stage link failed: " + string.Join("; ", link.Diagnostics));
            }
            PreparedMonoCameraAliasProof.RenameSharedPlayerCamera(tree, inspection, output, "UnityPerFrame", frames.BindingName, 368);
            if (usesTime) PreparedMonoCameraAliasProof.RenameSharedPlayerCamera(tree, inspection, output, "UnityPerCamera", time.BindingName, 144, 128);
            PreparedMonoCameraAliasProof.WritePlayerAliasEntries(tree, output);
            plans = usesTime ? new[] { frames, time } : new[] { frames };
            return tree;
        }
    }
}
