using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using static ShaderConversion.Unity.PreviewMonoShaderContract;

namespace ShaderConversion.Unity
{
    // Target D3D11 execution lineage plus preservation of the complete stored pass.
    // Original SPI/multiview records are never compatibility execution sources.
    internal sealed class RetainedStockStereoSelection
    {
        internal const string Sps = "UNITY_SINGLE_PASS_STEREO", Spi = "STEREO_INSTANCING_ON", Multiview = "STEREO_MULTIVIEW_ON";
        internal readonly ShaderConversionReport Report;
        internal readonly OriginalStereoModeSelectionData Modes;
        internal readonly RetainedObjectInstancingSelectionData StaticDraw;
        internal readonly ShaderRuntimeRequirement[] LightArrays;
        internal readonly bool FixedDirectional;
        internal readonly string SourceShaderSha256, SourcePassSha256;
        internal readonly IReadOnlyList<string> StoredSelectorKeywords;

        private RetainedStockStereoSelection(AssetTypeValueField source, AssetTypeValueField pass,
            ShaderConversionReport report, bool bigEndian, string[] keywords)
        {
            Report = report; Modes = report.RuntimeRequirements.Single(value => value.Kind == OwnedShaderSelection.StereoModeKind).StereoModeSelection;
            StaticDraw = report.RuntimeRequirements.SingleOrDefault(r => r.Kind == "RetainedObjectInstancingSelection")?.ObjectInstancingSelection;
            LightArrays = report.RuntimeRequirements.Where(IsLightArrayGroup).ToArray();
            FixedDirectional = LightArrays.Length != 0 && Modes.Stages.Where(s => s.CompatibilityStage != null)
                .All(s => s.GlobalKeywords.Contains("DIRECTIONAL"));
            SourceShaderSha256 = Hash(source.WriteToByteArray(bigEndian)); SourcePassSha256 = Hash(pass.WriteToByteArray(bigEndian));
            StoredSelectorKeywords = Array.AsReadOnly(keywords);
        }

        internal static bool IsCandidate(ShaderConversionReport report)
            => report.RuntimeRequirements.Count(value => value.Kind == OwnedShaderSelection.StereoModeKind) == 1
                && !report.RuntimeRequirements.Any(value => value.Kind == OwnedShaderSelection.AuthoredPrimaryKind);

        internal static bool HasCameraInputs(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(r => r.Kind == "NativeGlobalBuffer"
                && (IsLightArrayGroup(r) || r.NativeBuffer.Members.Any(m => !m.IsMaterialProperty && IsFogCoordinate(m.Parameter))));

        private static bool IsLightArrayGroup(ShaderRuntimeRequirement requirement)
            => requirement.Kind == "NativeGlobalBuffer" && BeatSaberDirectionalLightSource.SupportsLayout(requirement, out _, out _);

        // This view is only for the retained input check. Read still authenticates
        // every original and added record against the complete source report.
        internal static ShaderConversionReport CameraView(ShaderConversionReport report, PreviewNamedGlobalTexturePropertyReceipt audio, bool allowPointLights)
        {
            var plans = report.RuntimeBufferPlans.ToArray();
            // Only the complete sparse four-point-light input is camera-scoped
            // here. The original draw plan stays unchanged on the source report.
            int bank = Array.FindIndex(plans, p => p.SourceBufferName == "UnityLighting");
            if (bank >= 0)
            {
                var original = plans[bank];
                Require(allowPointLights && original.Lifetime == RuntimeBufferLifetime.Draw && original.EyeStrideBytes == 0
                    && original.BindingName.EndsWith("_000f8_768", StringComparison.Ordinal)
                    && plans.Count(p => p.SourceBufferName == "UnityLighting") == 1
                    && report.RuntimeRequirements.Count(r => r.Kind == "LegacyLightingLayoutProducer") == 1
                    && report.RuntimeRequirements.Any(IsLightArrayGroup)
                    && report.StructuralStageOccurrences.Stages.All(s => s.RuntimeBufferPlans != null
                        && s.RuntimeBufferPlans.Count(p => p.SourceBufferName == "UnityLighting") == (s.Stage == "Fragment" ? 1 : 0)
                        && s.RuntimeBufferPlans.All(p => p.SourceBufferName != "UnityLighting"
                            || p.BindingName == original.BindingName && SupportContract.PlanKey(p) == SupportContract.PlanKey(original))),
                    "Stock point lighting requires one matching fragment bank across all variants.");
                plans[bank] = new RuntimeBufferPlan(original.SourceBufferName, original.BindingName,
                    original.ByteSize, original.Parameters, RuntimeBufferLifetime.Camera);
            }
            var inputs = new List<ShaderRuntimeRequirement>();
            foreach (var r in report.RuntimeRequirements)
            {
                if (bank >= 0 && r.Kind == "LegacyLightingLayoutProducer" && r.BindingName == plans[bank].BindingName
                    && r.SubShaderIndex == 0 && r.PassIndex == 0) continue;
                if (r.Kind == "NativeGlobalBuffer")
                {
                    Require(r.BindingName == "$Globals" && r.NativeBuffer?.SourceBufferName == "$Globals"
                        && r.NativeBuffer.Members.Any(m => !m.IsMaterialProperty)
                        && (IsLightArrayGroup(r) || r.NativeBuffer.Members.All(m => m.IsMaterialProperty || IsFogCoordinate(m.Parameter))),
                        "The retained color pass needs another native input.");
                    continue;
                }
                if (audio != null && r.Kind == "NativeGlobalTexture" && r.BindingName == "_AudioTexture"
                    && r.NativeTexture?.BindingName == r.BindingName && r.NativeTexture.TextureDimension == 2
                    && r.SubShaderIndex == 0 && r.PassIndex == 0) continue;
                inputs.Add(r);
            }
            return new ShaderConversionReport(report.ShaderName, report.OriginalProgramCount, report.OutputProgramCount,
                report.VertexConversions, report.StageConversions, plans, inputs.ToArray(), report.MonoToSpi, report.StructuralStageOccurrences)
                { SerializedFile = report.SerializedFile, ShaderPathId = report.ShaderPathId };
        }

        private static bool IsFogCoordinate(RuntimeBufferParameter field)
            => field.NumericType == UnityShaderNumericType.Float32 && field.MatrixRows == 0 && field.ArrayCount == 0
                && (field.Semantic == "_CustomFogTextureToScreenRatio" && field.ComponentCount == 2
                    || field.Semantic == "_StereoCameraEyeOffset" && field.ComponentCount == 1);

        internal void RequireDeadFogCoordinates(AssetTypeValueField pass, byte[][] programs)
        {
            var fields = Report.RuntimeRequirements.Where(r => r.Kind == "NativeGlobalBuffer")
                .SelectMany(r => r.NativeBuffer.Members).Where(m => !m.IsMaterialProperty && IsFogCoordinate(m.Parameter)).Select(m => m.Parameter)
                .Select(f => (f.ByteOffset, Bytes: f.ComponentCount * 4)).Distinct().ToArray();
            if (fields.Length == 0) return;
            var names = Items(pass, "m_NameIndices").ToDictionary(p => Number(p, "second"), p => Get(p, "first").AsString);
            // Constant-buffer slots belong to the stage. Check each compatibility
            // program against all possible pixel consumers in its camera mode.
            foreach (var mode in new[] { OriginalShaderStereoMode.Mono, OriginalShaderStereoMode.Sps })
            {
                var records = Modes.Stages.Where(s => s.Mode == mode && s.CompatibilityStage != null).ToArray();
                var pixelPrograms = records.Where(s => s.Stage == "Fragment").Select(s => s.CompatibilityStage.AddedProgramIndex)
                    .Distinct().ToDictionary(i => i, i => UnityProgram.Parse(programs[i]).Dxbc);
                var pixels = pixelPrograms.Values.ToArray();
                Require(pixels.Length != 0 && records.Any(s => s.Stage == "Vertex"), "Retained stereo needs both camera program pairs.");
                var checkedPrograms = new HashSet<(string, int, int)>();
                foreach (var item in records)
                {
                    var added = item.CompatibilityStage;
                    var record = Items(Get(pass, "prog" + item.Stage), "m_SubPrograms")[added.AddedRecordIndex];
                    var slots = Items(record, "m_ConstantBufferBindings").Where(b => names[Number(b, "m_NameIndex")] == "$Globals").ToArray();
                    Require(slots.Length <= 1, "Ambiguous retained global bank.");
                    if (slots.Length == 0) continue;
                    int slot = Number(slots[0], "m_Index");
                    if (!checkedPrograms.Add((item.Stage, added.AddedProgramIndex, slot))) continue;
                    var code = item.Stage == "Fragment" ? pixelPrograms[added.AddedProgramIndex]
                        : UnityProgram.Parse(programs[added.AddedProgramIndex]).Dxbc;
                    foreach (var field in fields)
                    {
                        var proof = item.Stage == "Vertex"
                            ? Core.D3D11ProgramRetargeter.ValidateUnobservableVertexField(code, pixels, slot, field.ByteOffset, field.Bytes, out _)
                            : Core.D3D11ProgramRetargeter.ValidateUnreadFragmentField(code, slot, field.ByteOffset, field.Bytes);
                        Require(proof.Success, "A retained camera program still depends on a fog coordinate.");
                    }
                }
            }
        }

        internal static RetainedStockStereoSelection Read(AssetTypeValueField source, AssetTypeValueField pass,
            ShaderConversionReport report, string version, bool bigEndian, byte[][] programs)
        {
            Require(IsCandidate(report) && OwnedShaderSelection.CanSupportReport(report, out _, staticStereo: true),
                "Retained stock stereo selection needs its complete sole-pass typed mode lineage.");
            var modes = report.RuntimeRequirements.Single(value => value.Kind == OwnedShaderSelection.StereoModeKind).StereoModeSelection;
            Require(modes.SourceUnityVersion == version
                && Hash(Get(Get(source, "m_ParsedForm"), "m_PropInfo").WriteToByteArray(false)) == modes.OriginalPropertyMetadataSha256,
                "Retained stock stereo selection changed its original property metadata or source version.");
            // This authenticates all original/added target programs and the complete
            // generated metadata against the same deterministic append protocol.
            CurrentUrpForwardAdapterProof.VerifyStructuralReplay(source, report, version, programs);
            var names = Items(pass, "m_NameIndices").ToDictionary(pair => Number(pair, "second"), pair => Get(pair, "first").AsString);
            var storedKeywords = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stage in pass.Children.Where(field => field.Children.Any(child => child.FieldName == "m_SubPrograms")))
            {
                Require(new[] { "progVertex", "progFragment", "progGeometry", "progHull", "progDomain", "progRayTracing" }.Contains(stage.FieldName),
                    "Retained stereo selection has unknown stored stage metadata.");
                var records = Items(stage, "m_SubPrograms");
                var target = new HashSet<int>();
                for (int index = 0; index < records.Count; index++)
                {
                    var record = records[index]; var globals = Keywords(record, names, true); var locals = Keywords(record, names, false);
                    foreach (var keyword in globals.Concat(locals)) storedKeywords.Add(keyword);
                    int model = checked((int)Number(record, "m_GpuProgramType"));
                    bool d3d = stage.FieldName == "progVertex" ? model == 15 || model == 16
                        : stage.FieldName == "progFragment" && (model == 17 || model == 18);
                    if (d3d) target.Add(index);
                    else Require(!globals.Concat(locals).Any(name => name == SupportContract.Keyword || name == "INSTANCING_ON"),
                        "A foreign stored stage cannot acquire compatibility execution authority.");
                    Require(!globals.Concat(locals).Contains(Multiview) || !globals.Concat(locals).Contains(SupportContract.Keyword),
                        "An original multiview record cannot become a compatibility execution source.");
                }
                string kind = stage.FieldName == "progVertex" ? "Vertex" : stage.FieldName == "progFragment" ? "Fragment" : null;
                var expected = new HashSet<int>();
                foreach (var item in modes.Stages.Where(item => item.Stage == kind))
                {
                    Require(item.OriginalRecordIndex < records.Count, "A retained original mode record is absent.");
                    var record = records[item.OriginalRecordIndex];
                    Require(expected.Add(item.OriginalRecordIndex) && Number(record, "m_BlobIndex") == item.OriginalProgramIndex
                        && Number(record, "m_GpuProgramType") == item.GpuProgramType && Number(record, "m_ShaderHardwareTier") == item.HardwareTier
                        && Hash(record.WriteToByteArray(false)) == item.OriginalRecordSha256
                        && Hash(programs[item.OriginalProgramIndex]) == item.OriginalProgramSha256
                        && Hash(UnityProgram.Parse(programs[item.OriginalProgramIndex]).Dxbc) == item.OriginalDxbcSha256
                        && Keywords(record, names, true).SequenceEqual(item.GlobalKeywords)
                        && Keywords(record, names, false).SequenceEqual(item.LocalKeywords),
                        "Retained original mode metadata, selectors or executable identity differ from the exact report.");
                    var added = item.CompatibilityStage;
                    if (added == null) continue;
                    Require(added.AddedRecordIndex < records.Count && expected.Add(added.AddedRecordIndex),
                        "A retained compatibility mode record is absent or duplicated.");
                    var output = records[added.AddedRecordIndex];
                    Require(Number(output, "m_BlobIndex") == added.AddedProgramIndex
                        && Hash(output.WriteToByteArray(false)) == added.AddedRecordSha256
                        && Keywords(output, names, true).SequenceEqual(item.GlobalKeywords.Select(name => name == Sps ? Spi : name).Concat(new[] { SupportContract.Keyword }))
                        && Keywords(output, names, false).SequenceEqual(item.LocalKeywords),
                        "The appended compatibility record changed its exact feature conjunction or camera mode.");
                }
                Require(target.SetEquals(expected), "Retained stereo selection omits or invents a target D3D11 stage record.");
            }
            return new RetainedStockStereoSelection(source, pass, report, bigEndian,
                storedKeywords.OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }

        // The per-renderer copy can use the ordinary camera variant for transforms.
        // It has no source for arbitrary per-instance properties or procedural buffers.
        internal static void RequireTransformOnlyInstance(AssetTypeValueField record, IReadOnlyDictionary<int, string> names)
        {
            string Name(AssetTypeValueField field) => names[Number(field, "m_NameIndex")];
            Require(Items(record, "m_BufferParams").Count == 0 && Items(record, "m_UAVParams").Count == 0,
                "An instanced stereo source uses a buffer outside static renderer ownership.");
            foreach (var bank in Items(record, "m_ConstantBuffers"))
            {
                var structures = Items(bank, "m_StructParams");
                string name = Name(bank);
                if (name == "UnityInstancing_PerDraw0")
                {
                    Require(structures.Count == 1 && Items(bank, "m_VectorParams").Count == 0 && Items(bank, "m_MatrixParams").Count == 0
                        && Name(structures[0]) == "unity_Builtins0Array" && Items(structures[0], "m_VectorMembers").Count == 0
                        && Items(structures[0], "m_MatrixMembers").Select(Name).SequenceEqual(new[] { "unity_ObjectToWorldArray", "unity_WorldToObjectArray" }),
                        "A stereo source has object-instance inputs beyond the renderer transforms.");
                    continue;
                }
                Require(structures.Count == 0 && !name.StartsWith("UnityInstancing_", StringComparison.Ordinal)
                    && (name != "UnityDrawCallInfo" || Items(bank, "m_MatrixParams").Count == 0
                        && Items(bank, "m_VectorParams").Count == 1 && Name(Items(bank, "m_VectorParams")[0]) == "unity_BaseInstanceID"),
                    "A stereo source has unsupported per-instance properties.");
            }
        }

        private static string[] Keywords(AssetTypeValueField record, IReadOnlyDictionary<int, string> names, bool global)
        {
            var selectors = record.Children.Where(field => field.FieldName.IndexOf("Keyword", StringComparison.Ordinal) >= 0).ToArray();
            Require(selectors.Length != 0 && selectors.All(field => field.FieldName == "m_KeywordIndices"
                || field.FieldName == "m_GlobalKeywordIndices" || field.FieldName == "m_LocalKeywordIndices"),
                "Retained stereo selection has unknown or absent stored keyword metadata.");
            var fields = selectors.Where(field => global ? field.FieldName != "m_LocalKeywordIndices" : field.FieldName == "m_LocalKeywordIndices").ToArray();
            Require(global ? fields.Length == 1 : fields.Length <= 1, "Retained stereo selection has ambiguous keyword domains.");
            return fields.SelectMany(field => Items(record, field.FieldName)).Select(index =>
            {
                Require(names.TryGetValue(index.AsInt, out var name) && !string.IsNullOrEmpty(name),
                    "A retained stereo selector lost its exact stored name-table association.");
                return name;
            }).ToArray();
        }

        internal static bool IsCameraKeyword(string name) => name == Sps || name == Spi || name == Multiview;
        private static string Hash(byte[] bytes) => PreviewCameraCaptureArtifact.Hash(bytes);
    }
}
