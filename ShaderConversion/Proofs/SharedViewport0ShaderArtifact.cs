using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Exact selected flat-SPI vertex/fragment cohort for a private shared-viewport0 Shader.</summary>
    public sealed class SharedViewport0ProgramWitness
    {
        internal SharedViewport0ProgramWitness(int index, int original, int stage, string source, string derived)
        { ProgramIndex = index; OriginalProgramIndex = original; Stage = stage; SourceDxbcSha256 = source; DerivedDxbcSha256 = derived; }
        /// <summary>Selected compatibility program-table index.</summary>
        public int ProgramIndex { get; }
        /// <summary>Retained original SPI program-table index.</summary>
        public int OriginalProgramIndex { get; }
        /// <summary>Vertex1 or fragment0.</summary>
        public int Stage { get; }
        /// <summary>Exact ordinary converted DXBC hash.</summary>
        public string SourceDxbcSha256 { get; }
        /// <summary>Exact private DXBC hash; every fragment retains its ordinary converted bytes, including any certified paired correction.</summary>
        public string DerivedDxbcSha256 { get; }
    }

    /// <summary>Private Shader bytes regenerated before converter-added viewport routing, with independent RT-layer routing retained.</summary>
    /// <remarks>This provides no runtime admission. Use only with an independently proved current paired camera whose full viewports,
    /// scissors, depth convention, target layers and uploaded projections remain identical through submission. Original source obligations remain unchanged.</remarks>
    public sealed class SharedViewport0ShaderArtifact
    {
        private readonly byte[] bytes;
        private SharedViewport0ShaderArtifact(byte[] bytes, IEnumerable<SharedViewport0ProgramWitness> programs)
        { this.bytes = bytes; Programs = System.Array.AsReadOnly(programs.ToArray()); }
        /// <summary>Complete compatibility cohort, including every retained fragment consumer.</summary>
        public IReadOnlyList<SharedViewport0ProgramWitness> Programs { get; }
        /// <summary>Returns independent serialized private Shader bytes.</summary>
        public byte[] CopyShaderBytes() => (byte[])bytes.Clone();

        /// <summary>Regenerates one complete flat, non-object-instanced vertex/fragment camera pass from its exact report.</summary>
        /// <param name="converted">Converted Shader tree, borrowed without mutation for this synchronous call.</param>
        /// <param name="report">Unchanged conversion report whose selected source cohort must reproduce completely.</param>
        /// <param name="version">Serialized member's Unity version used by the original envelope reader.</param>
        /// <param name="privateName">Caller-allocated collision-checked private Shader name.</param>
        /// <param name="bigEndian">Serialized member endianness.</param>
        /// <returns>Independent bytes and immutable complete selected program witnesses.</returns>
        /// <exception cref="ArgumentNullException">A required input is null.</exception>
        /// <exception cref="NotSupportedException">The source is outside the supported static-first-eye flat profile.</exception>
        /// <exception cref="System.IO.InvalidDataException">Source, report, selector, interface or preservation proof disagrees.</exception>
        public static SharedViewport0ShaderArtifact Create(AssetTypeValueField converted, ShaderConversionReport report,
            string version, string privateName, bool bigEndian)
        {
            if (converted == null || report == null || privateName == null) throw new ArgumentNullException();
            try { return CreateChecked(converted, report, version, privateName, bigEndian); }
            catch (UnsupportedShaderException error) { throw new NotSupportedException(error.Message, error); }
            catch (ShaderValidationException error) { throw new System.IO.InvalidDataException(error.Message, error); }
        }

        private static SharedViewport0ShaderArtifact CreateChecked(AssetTypeValueField converted, ShaderConversionReport report,
            string version, string privateName, bool bigEndian)
        {
            var tree = converted.Clone(); var schema = ShaderSerializationSchema.Read(tree);
            var subs = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            Require(!schema.IsPlayer && subs.Count == 1 && !string.IsNullOrEmpty(privateName), "Shared viewport0 requires one flat primary subshader.");
            var passes = Items(subs[0], "m_Passes");
            Require(passes.Count == 1 && Number(passes[0], "m_Type") == 0 && Number(passes[0], "m_ProgramMask") == 6
                && !ShaderSerializationSchema.ProceduralInstancing(passes[0])
                && new[] { "progGeometry", "progHull", "progDomain" }.All(stage => Items(Field(passes[0], stage), "m_SubPrograms").Count == 0),
                "Shared viewport0 requires one non-procedural vertex/fragment pass without intervening stages.");
            var namesByIndex = Items(passes[0], "m_NameIndices").ToDictionary(n => Number(n, "second"), n => Text(n, "first"));
            string keywordField = schema.HasLocalKeywordArrays ? "m_GlobalKeywordIndices" : "m_KeywordIndices";
            foreach (var record in new[] { "progVertex", "progFragment" }.SelectMany(stage => Items(Field(passes[0], stage), "m_SubPrograms")))
            {
                var keys = Items(record, keywordField).Concat(schema.HasLocalKeywordArrays ? Items(record, "m_LocalKeywordIndices") : new List<AssetTypeValueField>())
                    .Select(Number).Select(index => namesByIndex[index]);
                Require(!keys.Any(key => key == "INSTANCING_ON" || key == "PROCEDURAL_INSTANCING_ON" || key == "DOTS_INSTANCING_ON"),
                    "Shared viewport0 cannot retain an object-instancing selector.");
            }
            var requirements = report.RuntimeRequirements.Where(r => r.OriginalSpiSource != null).ToArray();
            Require(requirements.Length != 0 && requirements.Length == report.StageConversions.Count
                && requirements.Length == report.OutputProgramCount - report.OriginalProgramCount
                && requirements.All(r => r.SubShaderIndex == 0 && r.PassIndex == 0 && r.OriginalSpiSource.Plan.Stereo
                    && !r.OriginalSpiSource.Plan.BaseBuffer.HasValue && !r.OriginalSpiSource.Plan.StructuredBufferRegister.HasValue
                    && r.OriginalSpiSource.Plan.Buffers.All(buffer => buffer.ElementStrideRows == 0)
                    && r.OriginalSpiSource.CameraPosition == null && r.OriginalSpiSource.LayerParityRepair == null
                    && r.OriginalSpiSource.NativeFreeVaryingPair == null && r.OriginalSpiSource.ConstantCarrier == null
                    && r.OriginalSpiSource.UniformClippedExit == null
                    && (r.OriginalSpiSource.Plan.Stage == 1 ? r.OriginalSpiSource.StaticFirstEye != null
                        : r.OriginalSpiSource.Plan.Stage == 0))
                && !report.RuntimeRequirements.Any(r => r.OriginalInstanceSource != null || r.ObjectInstancing != null || r.InstanceStage != null
                    || r.OriginalMonoInstanceBank != null || r.Original2021Source != null
                    || r.OriginalSpsSource != null || r.OriginalTessellationSource != null),
                "Shared viewport0 requires a complete unmixed static-first-eye vertex and unchanged or paired fragment cohort.");
            var layout = ShaderProgramLayout.Read(tree, schema.EntrySize, version, true);
            var programs = layout.TargetPrograms.ToArray();
            Require(programs.Length == report.OutputProgramCount && report.OriginalProgramCount > 0,
                "Shared viewport0 physical table differs from its report.");
            // Reconstitute only the retained prefix, then replay the existing complete
            // source/cohort verifier. No inferred layout or hash selects eligibility.
            var before = tree.Clone(); var oldPass = Items(Items(Field(before, "m_ParsedForm"), "m_SubShaders")[0], "m_Passes")[0];
            var names = Items(oldPass, "m_NameIndices");
            Require(names.Count > 0 && Text(names.Last(), "first") == "ASSET_PIPELINE_COMPATIBILITY",
                "Shared viewport0 requires the converter's appended selector identity.");
            ReplaceArray(Array(Field(oldPass, "m_NameIndices")), names.Take(names.Count - 1).ToList());
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                var array = Array(Field(Field(oldPass, stage), "m_SubPrograms"));
                ReplaceArray(array, array.Children.Where(record => Number(record, "m_BlobIndex") < report.OriginalProgramCount).ToList());
            }
            ShaderProgramLayout.Read(before, schema.EntrySize, version, true).Write(programs.Take(report.OriginalProgramCount).ToArray());
            OriginalSpiSourcePreservation.Verify(before, tree, report, version);
            long marker = Number(names.Last(), "second");
            foreach (string stage in new[] { "progVertex", "progFragment" })
            {
                int stageIndex = stage == "progVertex" ? 1 : 0;
                var remaining = Items(Field(oldPass, stage), "m_SubPrograms").Where(record =>
                    Items(record, keywordField).Select(Number).Select(index => namesByIndex[index]).Contains("STEREO_INSTANCING_ON")).ToList();
                foreach (var occurrence in requirements.Select((requirement, i) => new { Source = requirement.OriginalSpiSource, Index = report.OriginalProgramCount + i })
                    .Where(occurrence => occurrence.Source.Plan.Stage == stageIndex))
                {
                    var addedRecord = Items(Field(passes[0], stage), "m_SubPrograms").Single(record => Number(record, "m_BlobIndex") == occurrence.Index);
                    int originalIndex = remaining.FindIndex(record => OriginalSpiSourcePreservation.AppendedRecord(record, schema.EntrySize,
                        marker, occurrence.Index, occurrence.Source.StaticFirstEye != null && stageIndex == 1).WriteToByteArray(false)
                        .SequenceEqual(addedRecord.WriteToByteArray(false)));
                    RequirePreserved(originalIndex >= 0, "Shared viewport0 duplicates or omits an original selected selector occurrence.");
                    remaining.RemoveAt(originalIndex);
                }
                RequirePreserved(remaining.Count == 0, "Shared viewport0 does not cover the complete retained SPI selector cohort.");
            }
            var witnesses = new List<SharedViewport0ProgramWitness>();
            for (int i = 0; i < requirements.Length; i++)
            {
                int index = report.OriginalProgramCount + i; var source = requirements[i].OriginalSpiSource;
                var added = UnityProgram.Parse(programs[index]); byte[] ordinary = added.Dxbc;
                if (source.Plan.Stage == 1)
                {
                    byte[] generated = null;
                    foreach (var occurrence in requirements.Select((r, n) => new { Source = r.OriginalSpiSource, Index = report.OriginalProgramCount + n })
                        .Where(p => p.Source.Plan.Stage == 0 && source.LinkedOriginalProgramIndices.Contains(p.Source.OriginalProgramIndex)))
                    {
                        var pair = source.StaticFirstEye; var peer = occurrence.Source;
                        var result = peer.StaticFirstEye == null ? D3D11OriginalStaticFirstEyeSource.CreateSharedViewportZero(
                            UnityProgram.Parse(programs[pair.MonoProgramIndex]).Dxbc,
                            UnityProgram.Parse(programs[source.OriginalProgramIndex]).Dxbc, pair.Plan,
                            ordinary, UnityProgram.Parse(programs[peer.OriginalProgramIndex]).Dxbc, peer.Plan)
                            : D3D11OriginalStaticFirstEyeSource.CreateSharedViewportZero(
                                UnityProgram.Parse(programs[pair.MonoProgramIndex]).Dxbc,
                                UnityProgram.Parse(programs[source.OriginalProgramIndex]).Dxbc, pair.Plan, ordinary,
                                UnityProgram.Parse(programs[peer.StaticFirstEye.MonoProgramIndex]).Dxbc,
                                UnityProgram.Parse(programs[peer.OriginalProgramIndex]).Dxbc, peer.StaticFirstEye.Plan,
                                UnityProgram.Parse(programs[occurrence.Index]).Dxbc);
                        RequirePreserved(result.Success && (generated == null || generated.SequenceEqual(result.Program)),
                            "Shared viewport0 complete source/link regeneration failed: " + string.Join("; ", result.Diagnostics));
                        generated = result.Program;
                    }
                    RequirePreserved(generated != null, "Shared viewport0 has no complete fragment consumer.");
                    added.Dxbc = generated; programs[index] = added.Encode();
                }
                witnesses.Add(new SharedViewport0ProgramWitness(index, source.OriginalProgramIndex, source.Plan.Stage, Hash(ordinary), Hash(added.Dxbc)));
            }
            layout.Write(programs);
            Field(tree, "m_Name").AsString = privateName; Field(Field(tree, "m_ParsedForm"), "m_Name").AsString = privateName;
            byte[] changed = tree.WriteToByteArray(bigEndian);
            // Reversing precisely the approved fields must recover the whole source.
            foreach (string field in new[] { "m_Name", "compressedBlob", "offsets", "compressedLengths", "decompressedLengths" })
            { int at = tree.Children.FindIndex(f => f.FieldName == field); tree.Children[at] = Field(converted, field).Clone(); }
            Field(Field(tree, "m_ParsedForm"), "m_Name").AsString = Text(Field(converted, "m_ParsedForm"), "m_Name");
            RequirePreserved(tree.WriteToByteArray(bigEndian).SequenceEqual(converted.WriteToByteArray(bigEndian)),
                "Shared viewport0 changes fields outside private names and its qualified program table.");
            return new SharedViewport0ShaderArtifact(changed, witnesses);
        }
        private static string Hash(byte[] value)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(value)).Replace("-", "").ToLowerInvariant(); }
        private static void ReplaceArray(AssetTypeValueField field, List<AssetTypeValueField> values)
        { field.Children = values; field.Value = new AssetTypeValue(AssetValueType.Array, new AssetTypeArrayInfo(values.Count)); }
    }
}
