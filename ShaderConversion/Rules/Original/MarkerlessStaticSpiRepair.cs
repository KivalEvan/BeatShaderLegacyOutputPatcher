using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    /// <summary>Explicit, single-shader repair for proved static first-eye D3D11 SPI selectors.</summary>
    /// <remarks>The source stays unchanged. Existing native resource, pass, and draw obligations still apply.</remarks>
    internal static class MarkerlessStaticSpiRepair
    {
        private const string Spi = "STEREO_INSTANCING_ON";
        private static readonly string[] VertexFragment = { "progVertex", "progFragment" };
        private static readonly string[] VertexGeometryFragment = { "progVertex", "progGeometry", "progFragment" };

        /// <summary>Returns a caller-owned shader tree when every changed occurrence has a linked native proof.</summary>
        /// <param name="source">Exact original serialized Shader tree for the caller-selected object.</param>
        /// <param name="version">Unity metadata version of its serialized member.</param>
        /// <param name="repaired">Replacement tree on success. Null for unchanged or unsupported inputs.</param>
        /// <param name="diagnostic">Why the source was left unchanged.</param>
        /// <returns>Whether a complete markerless repair was produced.</returns>
        internal static bool TryRepair(AssetTypeValueField source, string version, out AssetTypeValueField repaired,
            out string diagnostic)
            => TryRepair(source, version, sharedViewportZero: false, out repaired, out diagnostic);

        /// <summary>Uses implicit viewport zero only for a proved static first-eye vertex.</summary>
        /// <remarks>The caller must qualify the same full viewport, scissor and depth convention for both eye layers.
        /// Paired eye projection and RT-layer parity still use the genuine physical eye. Geometry routes are unchanged.</remarks>
        internal static bool TryRepair(AssetTypeValueField source, string version, bool sharedViewportZero,
            out AssetTypeValueField repaired, out string diagnostic)
            => TryPrepare(source, version, sharedViewportZero, false, out repaired, out _, out diagnostic);

        // A capture rewrite can edit the same fragment. In that case its owner will
        // publish the final table once, after both changes have been verified.
        internal static bool TryPrepare(AssetTypeValueField source, string version, bool sharedViewportZero,
            bool deferTable, out AssetTypeValueField repaired, out List<byte[]> pending, out string diagnostic,
            StereoProgramRepairs repairs = StereoProgramRepairs.None, bool allowStatic = true, StereoBlitResult report = null,
            Func<AssetTypeValueField, bool> nativeCameraPass = null, bool requireCameraPositionOnly = false, bool allowGeometryCohort = false)
        {
            pending = null;
            if (source == null || version == null) throw new ArgumentNullException(source == null ? nameof(source) : nameof(version));
            repaired = null;
            diagnostic = null;
            try
            {
                var schema = ShaderSerializationSchema.Read(source);
                Require(!schema.IsPlayer && Items(source, "platforms").Select(Number).SequenceEqual(new long[] { 4 }),
                    "Requires a flat D3D11 shader");
                string keywords = schema.EntrySize == 8 ? "m_KeywordIndices" : "m_GlobalKeywordIndices";
                var passes = Passes(source);
                bool geometry = passes.Any(p => Number(p.Pass, "m_ProgramMask") == 14);
                var stages = geometry ? VertexGeometryFragment : VertexFragment;
                var candidates = passes.Where(p => Number(p.Pass, "m_Type") == 0).ToArray();
                Require(candidates.Length != 0 && passes.All(p => Number(p.Pass, "m_Type") == 0 || Number(p.Pass, "m_Type") == 2),
                    "Requires ordinary authored draw passes with optional ordered capture");
                bool simple = true;
                var referenced = new HashSet<long>();
                long last = -1;
                foreach (var item in candidates)
                {
                    var pass = item.Pass;
                    Require(Number(pass, "m_ProgramMask") == (geometry ? 14 : 6), "Requires the same VS/PS or VS/GS/PS cohort in all draw passes");
                    var spi = Items(pass, "m_NameIndices").Where(n => Text(n, "first") == Spi).ToArray();
                    Require(spi.Length == 1, "No unique stored SPI selector");
                    long spiIndex = Number(spi[0], "second");
                    foreach (string stage in stages)
                    {
                        var rows = Items(Field(pass, stage), "m_SubPrograms");
                        simple &= rows.Count == 2 && rows.Count(row => Items(row, keywords).Select(Number).SequenceEqual(new[] { spiIndex })) == 1
                            && rows.Count(row => Items(row, keywords).Count == 0) == 1
                            && (schema.EntrySize == 8 || rows.All(row => Items(row, "m_LocalKeywordIndices").Count == 0));
                        Require(simple || (geometry ? allowGeometryCohort && allowStatic : allowStatic || repairs != StereoProgramRepairs.None),
                            "Static pairing requires one plain MONO and one plain SPI record per stage");
                        foreach (var row in rows)
                        {
                            long blob = Number(row, "m_BlobIndex");
                            RequireValid(blob >= 0, "Negative shader program index");
                            referenced.Add(blob);
                            last = Math.Max(last, blob);
                        }
                    }
                }
                // After redirection the original SPI programs remain in the bank.
                // Only a fully referenced source table qualifies as a fresh pair.
                Require(last == referenced.Count - 1, "The source program table has retired entries");

                using var parsing = DxbcParsingScope.Begin();
                var marked = source.Clone();
                var shared = !geometry && sharedViewportZero && allowStatic ? new Dictionary<int, byte[]>() : null;
                var cameraEyes = (repairs & StereoProgramRepairs.PreferPhysicalCameraEye) == 0
                    ? null : new Dictionary<int, byte[]>();
                var proof = geometry ? OriginalSpiPipelineSourceRule.ProveLocalPairedStaticGeometry(marked, version)
                    : OriginalSpiSourceRule.ProveLocalStereo(marked, version, repairs, shared, cameraEyes);
                var markedPasses = Passes(marked);
                var result = source.Clone();
                var resultPasses = Passes(result);
                var output = new List<byte[]>(proof.OriginalPrograms);
                var replacements = new Dictionary<int, int>();
                int layers = 0, bounded = 0, physical = 0;
                bool changedEyes = false;
                for (int i = 0; i < passes.Count; ++i)
                {
                    var item = resultPasses[i];
                    if (Number(item.Pass, "m_Type") != 0) continue;
                    var requirements = proof.Report.RuntimeRequirements.Where(r => r.SubShaderIndex == item.Subshader
                        && r.PassIndex == item.Index).ToArray();
                    long spi = Number(Items(item.Pass, "m_NameIndices").Single(n => Text(n, "first") == Spi), "second");
                    foreach (string stage in stages)
                    {
                        // The proof appends one derivative per stereo record in source order.
                        // Only redirect that exact selector. Keep every original table entry.
                        var rows = Items(Field(item.Pass, stage), "m_SubPrograms");
                        var markedRecords = Items(Field(markedPasses[i].Pass, stage), "m_SubPrograms");
                        int next = rows.Count;
                        foreach (var record in rows)
                        {
                            if (!Items(record, keywords).Any(keyword => Number(keyword) == spi)) continue;
                            RequirePreserved(next < markedRecords.Count, "Missing derivative for a proved selector");
                            var generatedRecord = markedRecords[next++];
                            int from = checked((int)Number(record, "m_BlobIndex"));
                            int added = checked((int)Number(generatedRecord, "m_BlobIndex"));
                            RequirePreserved(from >= 0 && from < proof.OriginalPrograms.Count && added >= proof.OriginalPrograms.Count
                                && added < proof.OutputPrograms.Count, "The proved source/generated pair is out of bounds");
                            var original = UnityProgram.Parse(proof.OriginalPrograms[from]);
                            var generated = UnityProgram.Parse(proof.OutputPrograms[added]);
                            if (original.Dxbc.SequenceEqual(generated.Dxbc)) continue;
                            bool layer = stage == "progVertex" && (repairs & StereoProgramRepairs.LayerParity) != 0 &&
                                requirements.Any(r => r.OriginalSpiSource?.OriginalProgramIndex == from &&
                                    r.OriginalSpiSource.LayerParityRepair != null);
                            bool bounds = stage == "progFragment" && (repairs & StereoProgramRepairs.CameraArrayBounds) != 0 &&
                                requirements.Any(r => r.OriginalSpiSource?.OriginalProgramIndex == from &&
                                    r.OriginalSpiSource.ArrayBoundsRepair != null);
                            bool paired = allowStatic && (geometry
                                ? requirements.Any(r => r.OriginalTessellationSource?.OriginalProgramIndex == from
                                    && r.OriginalTessellationSource.PairedStaticGeometryCorrection?.CompatibilityProgramIndex == added)
                                : requirements.Any(r => r.OriginalSpiSource?.OriginalProgramIndex == from && r.OriginalSpiSource.StaticFirstEye != null));
                            Require(layer || bounds || paired, "Changed SPI executable lacks an approved witness");
                            if (requireCameraPositionOnly)
                                Require(stage == "progFragment" && paired && requirements.Any(r =>
                                    r.OriginalSpiSource?.OriginalProgramIndex == from &&
                                    r.OriginalSpiSource.StaticFirstEye is OriginalSpiStaticFirstEyeData camera &&
                                    camera.Plan.Fields.Any(f => f.EyeStrideRows == 1) &&
                                    camera.Plan.Fields.All(f => f.EyeStrideRows == 0 ||
                                        f.StereoRow == 64 && f.Rows == 1 && f.EyeStrideRows == 1 && f.Mask == 7)),
                                    "Forward cohort only permits paired camera-position repair");
                            // Authenticate the original envelope apart from the proof's temporary selector and executable.
                            byte[] alternate = null;
                            bool physicalEye = bounds && cameraEyes != null && cameraEyes.TryGetValue(added, out alternate);
                            changedEyes |= layer || paired || physicalEye;
                            byte[] executable = alternate ?? generated.Dxbc;
                            if (paired && shared != null && stage == "progVertex")
                                RequirePreserved(shared.TryGetValue(added, out executable), "Missing shared viewport derivative");
                            generated.Dxbc = original.Dxbc;
                            generated.Keywords = original.Keywords;
                            RequirePreserved(generated.Encode().SequenceEqual(proof.OriginalPrograms[from]), "A proved executable changes native envelope metadata");
                            original.Dxbc = executable;
                            if (paired && !geometry && stage == "progFragment" && nativeCameraPass?.Invoke(item.Pass) == true)
                                RelocateCameraToWorld(result, item.Pass, record, original);
                            byte[] outputProgram = original.Encode();
                            if (!replacements.TryGetValue(from, out int replacement))
                            {
                                replacement = output.Count;
                                replacements.Add(from, replacement);
                                output.Add(outputProgram);
                                if (layer) ++layers;
                                if (physicalEye) ++physical;
                                else if (bounds) ++bounded;
                            }
                            else RequirePreserved(output[replacement].SequenceEqual(outputProgram), "A shared SPI program has conflicting repairs");
                            SetNumber(Field(record, "m_BlobIndex"), replacement);
                            if (!record["m_ShaderRequirements"].IsDummy)
                                SetNumber(record["m_ShaderRequirements"], Number(generatedRecord, "m_ShaderRequirements"));
                        }
                        RequirePreserved(next == markedRecords.Count, "Unmatched stereo derivatives in the native proof");
                    }
                }
                Require(replacements.Count != 0, "Native proof found no static first-eye executable to change");
                if (deferTable) pending = output;
                else ShaderProgramLayout.Read(result, schema.EntrySize, version).Write(output);
                if (report != null)
                {
                    if (changedEyes) ++report.RepairedEyeShaders;
                    report.LayerParityPrograms += layers;
                    report.BoundedCameraPrograms += bounded;
                    report.PhysicalEyeCameraPrograms += physical;
                }
                repaired = result;
                return true;
            }
            catch (UnsupportedShaderException error) { diagnostic = error.Message; }
            return false;
        }

        // URP supplies inverse view to ordinary draws. The legacy camera-to-world
        // bank is only populated for fullscreen effects. Move the complete typed
        // bank, the program binding and the already-proved per-eye reads together.
        private static void RelocateCameraToWorld(AssetTypeValueField shader, AssetTypeValueField pass,
            AssetTypeValueField record, UnityProgram program)
        {
            const string sourceBank = "UnityStereoGlobals", targetBank = "UnityStereoViewBuffer";
            const string sourceField = "unity_StereoCameraToWorld", targetField = "unity_StereoMatrixInvV";
            var indices = ShaderFields.Array(Field(pass, "m_NameIndices"));
            if (!indices.Children.Any(pair => Text(pair, "first") == sourceField)) return;
            var names = indices.Children.ToDictionary(pair => Number(pair, "second"), pair => Text(pair, "first"));
            string Name(long id) => names[id];
            string Semantic(AssetTypeValueField field) => Name(Number(field, "m_NameIndex"));
            var groups = Items(record, "m_ConstantBuffers");
            var bank = groups.SingleOrDefault(group => Semantic(group) == sourceBank);
            if (bank == null) return;
            var matrices = Items(bank, "m_MatrixParams");
            if (matrices.Count != 1 || Semantic(matrices[0]) != sourceField) return;
            var matrix = matrices[0];
            var bindings = Items(record, "m_ConstantBufferBindings");
            // Optional projection only. Leave the independently proved eye repair
            // untouched if the bank is shared, claimed, or has no exact equivalent.
            bool Conflicts(string name) => name == sourceBank || name == targetBank || name == sourceField ||
                name == targetField || name == "unity_CameraToWorld";
            if (Items(bank, "m_VectorParams").Count != 0 || ShaderSerializationSchema.ConstantBufferStructures(bank).Count != 0
                || Items(Field(Field(shader, "m_ParsedForm"), "m_PropInfo"), "m_Props").Any(p => Conflicts(Text(p, "m_Name")))
                || ShaderSerializationSchema.NonModifiableTextures(shader).Any(p => Conflicts(Text(p, "first")))
                || groups.Any(other => other != bank && (Conflicts(Semantic(other)) ||
                    Items(other, "m_MatrixParams").Any(f => Conflicts(Semantic(f))) ||
                    Items(other, "m_VectorParams").Any(f => Conflicts(Semantic(f)))))
                || bindings.Any(b => Semantic(b) == targetBank)) return;
            RequireValid(Number(bank, "m_Size") == 1088
                && Number(matrix, "m_Type") == 0 && Number(matrix, "m_RowCount") == 4
                && Number(matrix, "m_ArraySize") == 2 && Number(matrix, "m_Index") == 896,
                "Unexpected proved stereo camera-to-world bank");
            var binding = bindings.Single(field => Semantic(field) == sourceBank);
            var edit = new BufferBindingEdit { SourceName = sourceBank, TargetName = targetBank, TargetSize = 1056 };
            edit.ParameterOffsets.Add(sourceField, 384);
            edit.ParameterNames.Add(sourceField, targetField);
            try
            {
                program.Dxbc = D3D11CurrentUrpForwardAdapter.RelocatePairedCameraToWorld(program.Dxbc, checked((int)Number(binding, "m_Index")));
            }
            catch (UnsupportedProgramException error)
            {
                if (error.Kind == ProgramRejectionKind.InvalidData || error.Kind == ProgramRejectionKind.ResourceLimit)
                    RequireProgram(error.Kind, error.Message);
                return;
            }
            program.Bindings = UnityBindings.Rewrite(program, record, Name, new[] { edit }, null);
            long Index(string name)
            {
                foreach (var pair in names) if (pair.Value == name) return pair.Key;
                int next = checked((int)names.Keys.Max() + 1);
                names.Add(next, name);
                AppendPair(indices, name, next);
                return next;
            }
            bool sorted = indices.Children.Select(pair => Text(pair, "first")).SequenceEqual(
                indices.Children.Select(pair => Text(pair, "first")).OrderBy(name => name, StringComparer.Ordinal));
            long bankIndex = Index(targetBank);
            SetNumber(Field(bank, "m_NameIndex"), bankIndex);
            SetNumber(Field(binding, "m_NameIndex"), bankIndex);
            SetNumber(Field(bank, "m_Size"), 1056);
            SetNumber(Field(matrix, "m_NameIndex"), Index(targetField));
            SetNumber(Field(matrix, "m_Index"), 384);
            if (sorted) indices.Children.Sort((a, b) => string.CompareOrdinal(Text(a, "first"), Text(b, "first")));
            UnityBindings.Validate(program, record, Name);
        }

        private static List<(int Subshader, int Index, AssetTypeValueField Pass)> Passes(AssetTypeValueField tree)
        {
            var result = new List<(int, int, AssetTypeValueField)>();
            var subshaders = Items(Field(tree, "m_ParsedForm"), "m_SubShaders");
            for (int s = 0; s < subshaders.Count; ++s)
            {
                var passes = Items(subshaders[s], "m_Passes");
                for (int p = 0; p < passes.Count; ++p) result.Add((s, p, passes[p]));
            }
            return result;
        }
    }
}
