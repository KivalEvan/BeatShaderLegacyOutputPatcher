using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Only verifies original stored camera-array reads. Capture ownership, non-SPI
    // selection, timing, and signed companion fields belong to the caller.
    internal static class PackedSceneColorProof
    {
        private const string Stereo = "STEREO_INSTANCING_ON", Instanced = "INSTANCING_ON";
        private const string Vertex = "progVertex", Fragment = "progFragment";
        private const int MaximumPairsPerPass = 4096;

        internal sealed class Read
        {
            internal string Binding;
            internal int Texture, Sampler, Dimension;
            internal bool Multisampled, Spi, Verified;
        }

        internal sealed class Result
        {
            internal readonly List<Read> Reads = new List<Read>();
            internal readonly HashSet<string> OtherNames = new HashSet<string>(StringComparer.Ordinal);
        }

        internal static void RequireProgramless(AssetTypeValueField pass)
        {
            foreach (string stage in PlayerKeywordSelection.Stages)
            {
                var value = Field(pass, stage);
                Require(Items(value, "m_PlayerSubPrograms").All(bucket => Array(bucket).Children.Count == 0)
                    && Items(value, "m_ParameterBlobIndices").All(bucket => Array(bucket).Children.Count == 0),
                    "GrabPass has packed executable or parameter records");
            }
        }

        internal static Result Inspect(AssetTypeValueField shader, HashSet<string> aliases, string verifyBinding,
            CancellationToken token)
        {
            var schema = ShaderSerializationSchema.Read(shader);
            Require(schema.IsPlayer && Items(shader, "platforms").Select(Number).SequenceEqual(new long[] { 4 }),
                "Scene color requires one packed D3D11 source bank");
            var original = Unity2021ShaderSchema.Inspect(shader);
            var byRecord = original.Variants.ToDictionary(v => v.Record);
            var result = new Result();
            var companionNames = new HashSet<string>(aliases.Select(a => a + "_TexelSize"), StringComparer.Ordinal);
            void Observe(string name)
            {
                if (aliases.Contains(name) || companionNames.Contains(name)) result.OtherNames.Add(name);
            }
            var subshaders = Items(Field(shader, "m_ParsedForm"), "m_SubShaders");
            int observed = 0;
            for (int sub = 0; sub < subshaders.Count; ++sub)
            {
                var passes = Items(subshaders[sub], "m_Passes");
                for (int index = 0; index < passes.Count; ++index)
                {
                    token.ThrowIfCancellationRequested();
                    var pass = passes[index];
                    var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Text(p, "first"));
                    var rows = PlayerKeywordSelection.Stages.SelectMany(s => Items(Field(pass, s), "m_PlayerSubPrograms")
                        .SelectMany(bucket => Array(bucket).Children).Select(record => byRecord[record])).ToArray();
                    observed += rows.Length;
                    if (Number(pass, "m_Type") == 2) RequireProgramless(pass);
                    if (rows.Length == 0) continue;
                    Require(Number(pass, "m_Type") == 0, "Packed non-draw pass contains an executable selector");
                    var reads = new Dictionary<Read, Unity2021PlayerVariant>();
                    var bound = new HashSet<(Unity2021PlayerVariant, string)>();
                    var namedCommon = new HashSet<AssetTypeValueField>();
                    foreach (var name in names.Values.Where(companionNames.Contains)) Observe(name);
                    foreach (var row in rows)
                    {
                        var program = original.Programs[row.ProgramIndex];
                        var parameters = original.Parameters[row.ParameterIndex];
                        foreach (var group in parameters.Groups)
                        {
                            foreach (var field in group.Parameters) Observe(field.Name);
                            foreach (var structure in group.Structures)
                                foreach (var field in structure.Parameters) Observe(field.Name);
                        }
                        foreach (var binding in parameters.Bindings)
                        {
                            if (binding.Kind == 0 && aliases.Contains(binding.Name))
                                Add(row, binding.Name, binding.Slot, binding.Extra, binding.TextureFlags >> 1,
                                    (binding.TextureFlags & 1) != 0);
                            else Observe(binding.Name);
                        }
                        var common = row.CommonParameters;
                        if (namedCommon.Add(common))
                        {
                            foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams", "m_BufferParams", "m_ConstantBufferBindings", "m_UAVParams" })
                                foreach (var field in Items(common, kind)) Observe(names[Number(field, "m_NameIndex")]);
                            foreach (var group in Items(common, "m_ConstantBuffers"))
                            {
                                Observe(names[Number(group, "m_NameIndex")]);
                                foreach (var kind in new[] { "m_VectorParams", "m_MatrixParams", "m_StructParams" })
                                    foreach (var field in Items(group, kind)) Observe(names[Number(field, "m_NameIndex")]);
                            }
                        }
                        foreach (var texture in Items(common, "m_TextureParams"))
                        {
                            string name = names[Number(texture, "m_NameIndex")];
                            if (aliases.Contains(name)) Add(row, name, (int)Number(texture, "m_Index"),
                                (int)Number(texture, "m_SamplerIndex"), (int)Number(texture, "m_Dim"), Field(texture, "m_MultiSampled").AsBool);
                            else Observe(name);
                        }
                        void Add(Unity2021PlayerVariant variant, string name, int texture, int sampler, int dimension, bool multisampled)
                        {
                            Require(bound.Add((variant, name)),
                                "Ambiguous packed scene-color texture association");
                            reads.Add(new Read { Binding = name, Texture = texture, Sampler = sampler, Dimension = dimension,
                                Multisampled = multisampled, Spi = program.Keywords.Contains(Stereo) }, variant);
                        }
                    }
                    result.Reads.AddRange(reads.Keys);
                    var selected = reads.Where(p => p.Key.Binding == verifyBinding).ToArray();
                    if (selected.Length == 0) continue;
                    Require(original.StageCounts.SequenceEqual(new long[] { 2 }) && Number(pass, "m_ProgramMask") == 6
                        && rows.All(r => r.StageName == Vertex || r.StageName == Fragment)
                        && selected.All(pair => pair.Value.StageName == Fragment), "An additional packed stage reads scene color");
                    Verify(pass, original, names, rows, selected, token);
                }
            }
            RequireValid(observed == byRecord.Count, "Packed scene-color pass ownership is incomplete");
            if (verifyBinding != null && result.Reads.Any(r => r.Binding == verifyBinding))
                Require(result.Reads.Any(r => r.Binding == verifyBinding && r.Spi && r.Verified),
                    "Missing proved packed stereo scene-color reader");
            return result;
        }

        private static void Verify(AssetTypeValueField pass, Unity2021ShaderInspection original, Dictionary<long, string> names,
            Unity2021PlayerVariant[] rows, KeyValuePair<Read, Unity2021PlayerVariant>[] selected, CancellationToken token)
        {
            UnityProgram Program(Unity2021PlayerVariant row) => original.Programs[row.ProgramIndex];
            string[] Keys(Unity2021PlayerVariant row) => Program(row).Keywords;
            var verts = rows.Where(r => r.StageName == Vertex && Keys(r).Contains(Stereo)).ToArray();
            var frags = rows.Where(r => r.StageName == Fragment && Keys(r).Contains(Stereo)).ToArray();
            var domain = new HashSet<string>(verts.SelectMany(Keys).Intersect(frags.SelectMany(Keys)), StringComparer.Ordinal);
            var selectedKeys = verts.Concat(frags).ToDictionary(row => row, row => Key(row, domain));
            var plans = new Dictionary<Unity2021PlayerVariant, Unity2021OriginalSourceLayout>();
            var unobserved = new Dictionary<Unity2021PlayerVariant, bool>();
            int pairs = 0;
            int spi = System.Array.IndexOf(original.KeywordNames, Stereo);
            Require(spi >= 0 && original.KeywordFlags[spi] == 0, "Packed SPI selector must be global");
            foreach (var stage in new[] { verts, frags })
                Require(stage.GroupBy(r => Tuple.Create(r.Bucket, Program(r).ProgramType, Key(r, null))).All(g => g.Count() == 1),
                    "Ambiguous packed stereo selector");
            foreach (var pair in selected.Where(p => p.Key.Spi))
            {
                var read = pair.Key;
                var pixel = pair.Value;
                Require(read.Dimension == 5 && !read.Multisampled && read.Texture >= 0 && read.Texture < 128
                    && read.Sampler >= 0 && read.Sampler < 16, "Packed scene color needs its original ordinary Texture2DArray slot");
                var pixelLayout = Layout(pixel);
                Require(pixelLayout.Textures.Count(t => t.BindingName == read.Binding && t.Register == read.Texture
                    && t.SamplerRegister == read.Sampler && t.UnityDimension == 5) == 1, "Packed scene-color layout differs from its exact slot");
                var partners = verts.Where(v => Compatible(v, pixel)).ToArray();
                Require(partners.Length != 0, "Unmatched packed capture stage selectors");
                foreach (var vertex in partners)
                {
                    token.ThrowIfCancellationRequested();
                    RequireLimit(++pairs <= MaximumPairsPerPass, "Packed scene-color pair proof budget exceeded");
                    var vs = Program(vertex).Dxbc; var ps = Program(pixel).Dxbc;
                    var vsPlan = Layout(vertex).Plan; var psPlan = pixelLayout.Plan;
                    var proof = D3D11OriginalCaptureArrayContract.ValidateSceneColor(vs, ps, vsPlan, psPlan, read.Texture, read.Sampler);
                    if (!proof.Success && !vsPlan.BaseBuffer.HasValue && !psPlan.BaseBuffer.HasValue)
                    {
                        // Only an actually unobserved carrier may use the alternate source link.
                        // Include every compatible stereo fragment, even one that never samples this alias.
                        if (!unobserved.TryGetValue(vertex, out bool preserved))
                        {
                            var cohort = frags.Where(p => Compatible(vertex, p)).ToArray();
                            preserved = D3D11Original2021Source.PreserveWithUnobservedCarrier(vs, vsPlan,
                                cohort.Select(p => Program(p).Dxbc).ToArray(), cohort.Select(p => Layout(p).Plan).ToArray()).Success;
                            unobserved.Add(vertex, preserved);
                        }
                        if (preserved)
                        {
                            proof = D3D11OriginalCaptureArrayContract.ValidateLinkedSample(vs, ps, vsPlan, psPlan, read.Texture, read.Sampler);
                        }
                    }
                    if (!proof.Success) throw new UnsupportedShaderException("Unverified packed capture eye selection: " + string.Join(" ", proof.Diagnostics));
                }
                read.Verified = true;
            }

            string Key(Unity2021PlayerVariant row, HashSet<string> filter)
            {
                var keys = Keys(row).Where(k => filter == null || filter.Contains(k)).OrderBy(k => k, StringComparer.Ordinal);
                return string.Join("\0", keys);
            }
            bool Compatible(Unity2021PlayerVariant vertex, Unity2021PlayerVariant pixel)
                => vertex.Bucket == pixel.Bucket && (Program(vertex).ProgramType == 15 && Program(pixel).ProgramType == 17
                    || Program(vertex).ProgramType == 16 && Program(pixel).ProgramType == 18)
                    && selectedKeys[vertex] == selectedKeys[pixel];
            Unity2021OriginalSourceLayout Layout(Unity2021PlayerVariant row)
            {
                if (plans.TryGetValue(row, out var layout)) return layout;
                var program = Program(row); bool vertex = row.StageName == Vertex; bool instanced = Keys(row).Contains(Instanced);
                Require(row.IsTierIndependent && (vertex ? program.ProgramType == 15 || program.ProgramType == 16
                    : program.ProgramType == 17 || program.ProgramType == 18)
                    && Keys(row).All(k => k.IndexOf('\0') < 0 && k != "PROCEDURAL_INSTANCING_ON" && k != "DOTS_INSTANCING_ON"
                        && k != "UNITY_SINGLE_PASS_STEREO" && k != "STEREO_MULTIVIEW_ON" && k != "STEREO_CUBEMAP_RENDER_ON"
                        && k != "ASSET_PIPELINE_COMPATIBILITY") && (!instanced || Field(pass, "m_HasInstancingVariant").AsBool),
                    "Unqualified packed SPI selector or instance route");
                layout = Unity2021OriginalSourceLayout.ReadWithSource(original.Parameters[row.ParameterIndex], row.CommonParameters,
                    names, vertex ? 1 : 0, true, program.Dxbc);
                Require((!vertex || layout.Plan.BaseBuffer.HasValue == instanced) && (!layout.Plan.BaseBuffer.HasValue || instanced)
                    && (!layout.UsesStaticInstanceArrays || instanced), "Packed instance selector and source layout disagree");
                plans.Add(row, layout);
                return layout;
            }
        }
    }
}
