using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    // Intrinsic replay of the archived source records, not independent source-history evidence.
    // No runtime/provider requirement is removed from the ordinary conversion report.
    internal sealed class CapturedReflectionPreviewProof
    {
        internal string ShaderSha256 { get; }
        internal string ReconstructedSourceSha256 { get; }
        internal IReadOnlyList<string> OriginalProgramSha256 { get; }
        internal IReadOnlyList<string> StereoProgramSha256 { get; }

        private CapturedReflectionPreviewProof(byte[] shader, byte[] source, IReadOnlyList<byte[]> programs)
        {
            ShaderSha256 = Hash(shader); ReconstructedSourceSha256 = Hash(source);
            OriginalProgramSha256 = System.Array.AsReadOnly(programs.Take(24).Select(Hash).ToArray());
            StereoProgramSha256 = System.Array.AsReadOnly(programs.Skip(24).Select(Hash).ToArray());
        }

        internal static CapturedReflectionPreviewProof Read(AssetTypeValueField tree, string version, bool bigEndian)
        {
            Require(version == "2019.3.2f1", "Native captured reflection requires its exact retained source schema.");
            var originalShader = tree.WriteToByteArray(bigEndian);
            var layout = ShaderProgramLayout.Read(tree, 12, version, true);
            var programs = layout.TargetPrograms;
            Require(programs.Count == 48, "Native captured reflection requires all24 original and24 added programs.");
            var source = tree.Clone();
            var subs = Items(Field(source, "m_ParsedForm"), "m_SubShaders");
            Require(subs.Count == 1 && Items(subs[0], "m_Passes").Count == 2,
                "Native captured reflection requires its complete capture and sole ordinary continuation.");
            var pass = Items(subs[0], "m_Passes")[1];
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            foreach (var stage in new[] { "progVertex", "progFragment" })
            {
                var array = Array(Field(Field(pass, stage), "m_SubPrograms"));
                int start = stage == "progVertex" ? 0 : 16, count = stage == "progVertex" ? 16 : 8;
                Require(array.Children.Count == count * 2, "Native captured reflection stage count differs.");
                for (int index = 0; index < count; index++)
                    Require(Number(array.Children[index], "m_BlobIndex") == start + index
                        && Number(array.Children[index + count], "m_BlobIndex") == start + index + 24,
                        "Native captured reflection source/added record order differs.");
                ReplaceArray(array, array.Children.Take(count).ToList());
            }
            var addedNames = new HashSet<string>(new[] { "STEREO_INSTANCING_ON", "ASSET_PIPELINE_COMPATIBILITY",
                "UnityStereoViewBuffer", "unity_StereoMatrixVP", "unity_StereoWorldSpaceCameraPos" }, StringComparer.Ordinal);
            Require(addedNames.All(name => names.Values.Count(value => value == name) == 1),
                "Native captured reflection added name map differs.");
            var nameArray = Array(Field(pass, "m_NameIndices"));
            ReplaceArray(nameArray, nameArray.Children.Where(pair => !addedNames.Contains(Text(pair, "first"))).ToList());
            var tags = Array(Field(Field(subs[0], "m_Tags"), "tags"));
            var pipeline = tags.Children.Where(tag => Text(tag, "first") == "RenderPipeline").ToArray();
            Require(pipeline.Length <= 1 && pipeline.All(tag => Text(tag, "second") == "UniversalPipeline"),
                "Native captured reflection pipeline declaration differs.");
            ReplaceArray(tags, tags.Children.Except(pipeline).ToList());
            ShaderProgramLayout.Read(source, 12, version, true).Write(programs.Take(24).ToList());
            var sourceBytes = source.WriteToByteArray(bigEndian);
            // This existing converter independently rechecks the complete original owner,
            // every source/selector/binding/linked stage and every emitted SPI program.
            var replay = MonoToSpiCapturedReflectionRule.PrepareIntrinsic(source, version, pipeline.Length != 0);
            Require(replay.OriginalPrograms.Count == 24 && replay.OutputPrograms.Count == 48
                && replay.OutputPrograms.Select((program, index) => program.SequenceEqual(programs[index])).All(equal => equal)
                && source.WriteToByteArray(bigEndian).SequenceEqual(originalShader),
                "Native captured reflection archived-source replay does not reproduce the complete converted Shader.");
            // The existing Core source proof closes all vertex words and cb1 reads to
            // the sole camera.xyz operand. RewriteCapturedReflectionCamera rewrites every
            // such operand and requires exactly one replacement. The byte-exact replay
            // therefore proves old Camera144 unread; no native/CPU bank is invented for it.
            return new CapturedReflectionPreviewProof(originalShader, sourceBytes, programs);
        }

        private static string Hash(byte[] bytes)
        { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
    }
}
