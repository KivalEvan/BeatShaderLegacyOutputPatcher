using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    // Reuse the authenticated generated-SPI family and URP stock RendererList.
    // Compatibility MONO keeps the original DXBC. Only engine buffer names and
    // its private selector are changed. The original Shader remains separate.
    internal sealed class CurrentMonoParticleBodyStockProof
    {
        internal const string Soft = "SOFTPARTICLES_ON";
        internal readonly PreviewMaterialPassFamily Family;
        internal readonly byte[] SourceBytes;
        internal readonly RuntimeBufferPlan[] Plans = { LegacyCameraProfiles.PerFrame(), LegacyCameraProfiles.Create(144) };
        internal readonly ShaderConversionReport Report;
        private CurrentMonoParticleBodyStockProof(PreviewMaterialPassFamily family, byte[] bytes, ShaderConversionReport report)
        { Family = family; SourceBytes = bytes; Report = report; }

        internal static bool IsCandidate(ShaderConversionReport report) => report.MonoToSpi != null
            && report.RuntimeRequirements.Any(r => r.Kind == "MonoToSpiPremultipliedParticleBindings");

        internal static CurrentMonoParticleBodyStockProof Read(PreparationArchive source, ShaderConversionReport report)
        {
            Require(IsCandidate(report), "The particle body has no authenticated premultiplied original source.");
            byte[] bytes = source.ExistingPackedBytes;
            var family = PreviewMonoShaderContract.ReadBillboardParticleBodyTrailFeatureFamily(bytes, report);
            Require(ReferenceEquals(family.Report, report), "The particle body family lost its exact report.");
            return new CurrentMonoParticleBodyStockProof(family, bytes, report);
        }

        internal AssetTypeValueField Project(AssetTypeValueField source, string version)
        {
            var tree = source.Clone();
            var schema = ShaderSerializationSchema.Read(tree);
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, version, true, false);
            var programs = layout.TargetPrograms.ToArray();
            var pass = Items(Items(Field(tree,"m_ParsedForm"),"m_SubShaders").Single(),"m_Passes").Single();
            var nameArray = Array(Field(pass,"m_NameIndices"));
            var names = nameArray.Children.ToDictionary(pair => Number(pair,"second"), pair => Text(pair,"first"));
            string Name(long index) => names[index];
            int Id(string name)
            {
                foreach (var pair in names) if (pair.Value == name) return checked((int)pair.Key);
                int index = checked((int)names.Keys.Max()+1);
                Require(index <= ushort.MaxValue, "Particle alias name is outside the source name schema.");
                names.Add(index,name); AppendPair(nameArray,name,index); return index;
            }
            const string keyword = "ASSET_PIPELINE_COMPATIBILITY", spiKeyword = "STEREO_INSTANCING_ON";
            var identities = new HashSet<(bool Vertex,bool Soft,bool Spi)>();
            var seen = new HashSet<int>();
            foreach (var stage in new[] { "progVertex", "progFragment" })
            foreach (var row in Items(Field(pass,stage),"m_SubPrograms"))
            {
                bool vertex = stage == "progVertex";
                int blob = (int)Number(row,"m_BlobIndex");
                var keys = Array(Field(row,"m_GlobalKeywordIndices"));
                var selected = keys.Children.Select(k => Name(Number(k))).ToArray();
                bool soft = selected.Contains(Soft), spi = selected.Contains(spiKeyword);
                Require(spi == (blob >= Report.OriginalProgramCount) && selected.Contains(keyword) == spi
                    && selected.All(k => k == Soft || k == keyword || k == spiKeyword)
                    && Items(row,"m_LocalKeywordIndices").Count == 0 && seen.Add(blob) && identities.Add((vertex,soft,spi)),
                    "Particle body has an additional, duplicated or unpaired view/feature selector.");
                var envelope = UnityProgram.Parse(programs[blob]);
                UnityBindings.Validate(envelope,row,Name);
                var edits = new List<BufferBindingEdit>();
                var banks = Items(row,"m_ConstantBuffers");
                foreach (var plan in Plans)
                {
                    var matches = banks.Where(b => Name(Number(b,"m_NameIndex")) == plan.SourceBufferName).ToArray();
                    bool expected = plan.SourceBufferName == "UnityPerFrame" ? vertex && !spi : soft;
                    Require(matches.Length == (expected ? 1 : 0), "Particle body lost its exact legacy native buffer domain.");
                    if (expected)
                    {
                        var group = matches[0];
                        Require(Number(group,"m_Size") == plan.ByteSize, "Particle body legacy buffer size differs.");
                        edits.Add(new BufferBindingEdit { SourceName=plan.SourceBufferName, TargetName=plan.BindingName, TargetSize=plan.ByteSize });
                    }
                }
                envelope.Bindings = UnityBindings.Rewrite(envelope,row,Name,edits,new HashSet<string>());
                foreach (var edit in edits)
                {
                    var group = banks.Single(b => Name(Number(b,"m_NameIndex")) == edit.SourceName);
                    var binding = Items(row,"m_ConstantBufferBindings").Single(b => Name(Number(b,"m_NameIndex")) == edit.SourceName);
                    int id = Id(edit.TargetName);
                    SetNumber(Field(group,"m_NameIndex"),id); SetNumber(Field(binding,"m_NameIndex"),id);
                }
                if (!spi)
                {
                    var template = Array(Field(Items(Field(pass,stage),"m_SubPrograms")
                        .First(candidate => Number(candidate,"m_BlobIndex") >= Report.OriginalProgramCount),"m_GlobalKeywordIndices")).Children[0];
                    var added = template.Clone(); SetNumber(added,Id(keyword));
                    var words = keys.Children.ToList(); words.Add(added);
                    ReplaceArray(keys,words);
                    envelope.Keywords = selected.Concat(new[] { keyword }).ToArray();
                }
                UnityBindings.Validate(envelope,row,Name);
                programs[blob] = envelope.Encode();
            }
            Require(identities.Count == 8 && seen.Count == programs.Length, "Particle body needs both complete mono and SPI pairs for each feature.");
            ShaderMetadataAccess.WritePrograms(layout,programs);
            return tree;
        }

        private static void Require(bool condition, string reason)
        { if (!condition) throw new NotSupportedException(reason); }
    }
}
