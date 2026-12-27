using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    internal static partial class StockTransparentParticlePreparation
    {
        internal static bool HasLegacyPairedColorReport(ShaderConversionReport report)
            => report.RuntimeRequirements.Any(r => r.Kind == "OriginalProceduralParticleSourceBuffer" && r.SubShaderIndex == 0
                && r.PassIndex == 2 && r.BindingName == LegacyPairedViewBank)
                && report.RuntimeRequirements.Any(r => r.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind);

        private const string LegacyPairedViewBank = "_ShaderConversion_OriginalParticleStereo_1056_Plain";

        // Most converted color pairs already use the stock SPI bank. Older
        // authored SPS pairs need only a binding-name adaptation after selection.
        internal static AssetTypeValueField ProjectConvertedColor(AssetTypeValueField original,
            ShaderConversionReport report, HashSet<string> features, out bool requiresNormal)
        {
            var tree = original.Clone();
            var schema = ShaderSerializationSchema.Read(tree);
            bool legacyPair = HasLegacyPairedColorReport(report);
            Require(!schema.IsPlayer, "Stock particle color requires flat program records.");
            var form = Field(tree, "m_ParsedForm");
            var subshaders = Items(form, "m_SubShaders");
            Require(subshaders.Count == 1, "Stock particle color needs one authored subshader.");
            var subshader = subshaders[0];
            var passes = Items(subshader, "m_Passes");
            Require(passes.Count == 3 && Number(passes[0], "m_Type") == 2 && Number(passes[0], "m_ProgramMask") == 0
                && Text(passes[0], "m_TextureName") == "_GrabTexture"
                && Number(passes[1], "m_Type") == 0 && Number(passes[2], "m_Type") == 0
                && Mode(passes[0]) == "ALWAYS" && Mode(passes[1]) == "SHADOWCASTER" && Mode(passes[2]) == "FORWARDBASE",
                "Expected the disabled named capture, unneeded shadow and authored color roles.");
            var color = passes[2];
            foreach (string stage in new[] { "progGeometry", "progHull", "progDomain", "progRayTracing" })
                Require(color[stage].IsDummy || Items(color[stage], "m_SubPrograms").Count == 0,
                    "The ordinary particle color pass has an extra executable stage.");
            var names = Items(color, "m_NameIndices").ToDictionary(row => Number(row, "second"), row => Text(row, "first"));
            string Name(long i) => names[i];
            var layout = ShaderMetadataAccess.ReadLayout(tree, schema.EntrySize, converted: true);
            var programs = layout.TargetPrograms;
            var pair = new[] { Select("progVertex"), Select("progFragment") };
            if (legacyPair)
            {
                Require(schema.EntrySize == 8 && programs.Count == report.OutputProgramCount,
                    "The older particle pair requires its complete flat original and appended program table.");
                VerifyPrimaryForPrivateColor(tree, subshader, report);
                RenameLegacyViewBank(pair[0].Spi);
                ShaderMetadataAccess.WritePrograms(layout, programs);
                ReplaceArray(Array(Field(tree, "m_Dependencies")), new List<AssetTypeValueField>());
            }
            bool monoNormal = ValidatePair(false);
            bool stereoNormal = ValidatePair(true);
            requiresNormal = monoNormal || stereoNormal;
            Require(ShaderMetadataAccess.ParseProgram(programs[Index(pair[1].Mono)]).Dxbc.AsSpan().SequenceEqual(
                ShaderMetadataAccess.ParseProgram(programs[Index(pair[1].Spi)]).Dxbc),
                "The converted fragment differs from its authored mono program.");

            foreach (var name in new[] { "progVertex", "progFragment" })
            {
                int i = name == "progVertex" ? 0 : 1;
                var selected = Array(Field(Field(color, name), "m_SubPrograms"));
                ReplaceArray(selected, selected.Children.Where(row => ReferenceEquals(row, pair[i].Mono)
                    || ReferenceEquals(row, pair[i].Spi)).ToList());
            }
            Field(color, "m_HasInstancingVariant").AsBool = false;
            Field(color, "m_HasProceduralInstancingVariant").AsBool = false;
            Field(ModeTag(color), "second").AsString = PassTag;
            ReplaceArray(Array(Field(subshader, "m_Passes")), new List<AssetTypeValueField> { color });
            Field(form, "m_FallbackName").AsString = "";
            var privateName = "Hidden/ShaderConversion/StockParticleColor/" + PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false));
            Field(tree, "m_Name").AsString = privateName;
            Field(form, "m_Name").AsString = privateName;
            return tree;

            (AssetTypeValueField Mono, AssetTypeValueField Spi) Select(string stage)
            {
                var rows = layout.TargetRecords(color, stage).Select(row => (Row: row, Keys: Keys(row))).ToArray();
                var candidates = rows.Where(row => !row.Keys.Any(key => IsEngineSelector(key) && key != Marker && key != Stereo)).ToArray();
                var domain = new HashSet<string>(candidates.SelectMany(row => row.Keys).Where(key => !IsEngineSelector(key)), StringComparer.Ordinal);
                var selected = candidates.Where(row => domain.All(key => row.Keys.Contains(key) == features.Contains(key))).ToArray();
                var mono = selected.Where(row => !row.Keys.Contains(Marker) && !row.Keys.Contains(Stereo)
                    && Index(row.Row) < report.OriginalProgramCount).ToArray();
                var stereo = selected.Where(row => row.Keys.Contains(Marker) && row.Keys.Contains(Stereo)
                    && Index(row.Row) >= report.OriginalProgramCount && Index(row.Row) < report.OutputProgramCount).ToArray();
                Require(mono.Length == 1 && stereo.Length == 1 && !features.Any(key => !domain.Contains(key))
                    && Number(mono[0].Row,"m_GpuProgramType") == Number(stereo[0].Row,"m_GpuProgramType")
                    && Number(mono[0].Row,"m_ShaderHardwareTier") == Number(stereo[0].Row,"m_ShaderHardwareTier"),
                    "Particle features do not select one authored and one converted program per stage and tier.");
                return (mono[0].Row, stereo[0].Row);
            }

            HashSet<string> Keys(AssetTypeValueField row) => new HashSet<string>(row.Children
                .Where(child => child.FieldName == "m_GlobalKeywordIndices" || child.FieldName == "m_LocalKeywordIndices"
                    || child.FieldName == "m_KeywordIndices")
                .SelectMany(child => Array(child).Children.Select(i => Name(Number(i)))), StringComparer.Ordinal);

            bool ValidatePair(bool stereo)
            {
                var exec = new byte[2][];
                var bindings = new OriginalSpiPipelineStagePlan[2];
                for (int i = 0; i < pair.Length; i++)
                {
                    var row = stereo ? pair[i].Spi : pair[i].Mono;
                    var program = ShaderMetadataAccess.ParseProgram(programs[Index(row)]);
                    UnityBindings.Validate(program, row, Name);
                    var typed = OriginalSpiPipelineSourceLayout.Read(row, Name, 1 - i, stereo, false, false,
                        program.Dxbc, allowStockParticleViewBank: true);
                    string camera = stereo ? "UnityStereoViewBuffer" : "UnityPerFrame";
                    Require(!typed.Plan.BaseBuffer.HasValue && !typed.Plan.StructuredBufferRegister.HasValue
                        && typed.Textures.All(texture => i == 1 && texture.UnityDimension == 2 && texture.BindingName == "_MainTex")
                        && typed.Buffers.All(buffer => AllowedColorBuffer(buffer.Layout, camera, stereo, i == 0, legacyPair)
                            || legacyPair && stereo && i == 0 && IsUnusedLegacyEyeBank(buffer.Layout))
                        && (i != 0 || typed.Buffers.Count(buffer => buffer.Layout.SourceBufferName == camera) == 1
                            && typed.Buffers.Count(buffer => buffer.Layout.SourceBufferName == "UnityPerDraw") == 1),
                        "The particle color stage reads outside its stock camera or material inputs.");
                    exec[i] = program.Dxbc;
                    bindings[i] = typed.Plan;
                }
                var result = D3D11OriginalSpiPipelineSource.ValidateLink(exec, bindings, out var linked);
                Require(result.Success, "The stock particle color pair does not link: " + string.Join("; ", result.Diagnostics));
                Require(linked[0].OriginalInputs.All(input => input.ConsumedMask == 0 || (input.SystemValue == 8 && stereo)
                    || AllowsFacingBillboardInput(input)), "The particle vertex reads outside the stock billboard inputs.");
                return linked[0].OriginalInputs.Any(input => input.ConsumedMask != 0 && input.SystemValue == 0
                    && input.Semantic.Equals("NORMAL", StringComparison.OrdinalIgnoreCase));
            }

            void RenameLegacyViewBank(AssetTypeValueField row)
            {
                const string target = "UnityStereoViewBuffer";
                var program = ShaderMetadataAccess.ParseProgram(programs[Index(row)]);
                UnityBindings.Validate(program, row, Name);
                Require(!names.Values.Contains(target) && !DxbcFormat.ParseContainer(program.Dxbc).Any(section => section.Tag == "RDEF"),
                    "The older particle projection cannot replace a present native bank or RDEF.");
                var buffer = Items(row, "m_ConstantBuffers").SingleOrDefault(g => Name(Number(g, "m_NameIndex")) == LegacyPairedViewBank);
                var binding = Items(row, "m_ConstantBufferBindings").SingleOrDefault(b => Name(Number(b, "m_NameIndex")) == LegacyPairedViewBank);
                var eye = Items(row, "m_ConstantBufferBindings").SingleOrDefault(b => Name(Number(b, "m_NameIndex")) == "UnityStereoEyeIndex");
                Require(buffer != null && binding != null && eye != null && Number(buffer, "m_Size") == 1056
                    && Items(buffer, "m_MatrixParams").Count == 1 && Items(buffer, "m_VectorParams").Count == 0,
                    "The older particle camera bank lost its exact matrix or old eye declaration.");
                var matrix = Items(buffer, "m_MatrixParams")[0];
                Require(Name(Number(matrix, "m_NameIndex")) == "unity_StereoMatrixVP" && Number(matrix, "m_Index") == 512
                    && Number(matrix, "m_ArraySize") == 2 && Number(matrix, "m_RowCount") == 4,
                    "The older particle camera matrix does not already live at the stock paired offset.");
                D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(program.Dxbc, 1, checked((int)Number(eye, "m_Index")));
                program.Bindings = UnityBindings.Rewrite(program, row, Name,
                    new[] { new BufferBindingEdit { SourceName = LegacyPairedViewBank, TargetName = target, TargetSize = 1056 } },
                    new HashSet<string>());
                int nameIndex = checked((int)(names.Keys.Max() + 1));
                Require(nameIndex <= ushort.MaxValue, "Stock particle alias exceeds its name index schema.");
                AppendPair(Array(Field(color, "m_NameIndices")), target, nameIndex);
                names.Add(nameIndex, target);
                SetNumber(Field(buffer, "m_NameIndex"), nameIndex);
                SetNumber(Field(binding, "m_NameIndex"), nameIndex);
                UnityBindings.Validate(program, row, Name);
                programs[Index(row)] = program.Encode();
            }
        }

        private static void VerifyPrimaryForPrivateColor(AssetTypeValueField tree, AssetTypeValueField subshader, ShaderConversionReport report)
        {
            var witness = report.RuntimeRequirements.Single(r => r.Kind == OriginalAuthoredSubshaderSelectionRule.RequirementKind);
            var primary = witness.AuthoredSubshaderSelection;
            var form = Field(tree, "m_ParsedForm");
            var roots = Items(tree, "m_Dependencies");
            var tags = Items(Field(subshader, "m_Tags"), "tags");
            Require(primary != null && witness.SubShaderIndex == 0 && witness.PassIndex == 0
                && witness.BindingName == primary.TagName && primary.AuthoredSubshaderCount == 1
                && primary.AuthoredPasses.Count == 3 && primary.TagValues.Count == 1
                && primary.FallbackName == Text(form, "m_FallbackName") && primary.DependencyRootCount == roots.Count
                && Items(form, "m_Dependencies").Count == 0
                && primary.DependenciesSha256 == PreviewCameraCaptureArtifact.Hash(Field(tree, "m_Dependencies").WriteToByteArray(false))
                && primary.ParsedDependenciesSha256 == PreviewCameraCaptureArtifact.Hash(Field(form, "m_Dependencies").WriteToByteArray(false))
                && roots.All(pointer => Number(pointer, "m_FileID") > 0 && Number(pointer, "m_PathID") != 0)
                && tags.Count(tag => Text(tag, "first").Equals(primary.TagName, StringComparison.OrdinalIgnoreCase)) == 1
                && tags.Any(tag => Text(tag, "first") == primary.TagName && Text(tag, "second") == primary.TagValue),
                "Private particle color lost its exact authored-primary and external fallback declarations.");
        }

        private static AssetTypeValueField ModeTag(AssetTypeValueField pass)
        {
            var state = pass["m_State"];
            var tags = Items((state.IsDummy || state["m_Tags"].IsDummy) ? Field(pass, "m_Tags") : Field(state, "m_Tags"), "tags")
                .Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (tags.Length == 0 && !pass["m_Tags"].IsDummy)
                tags = Items(pass["m_Tags"], "tags").Where(tag => Text(tag, "first").Equals("LightMode", StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(tags.Length == 1, "The particle pass does not have one authored LightMode.");
            return tags[0];
        }

        private static string Mode(AssetTypeValueField pass) => Text(ModeTag(pass), "second").ToUpperInvariant();

        private static bool AllowedColorBuffer(RuntimeNativeBufferPlan layout, string camera, bool stereo, bool vertex, bool legacyPair)
        {
            var fields = layout.Members.Select(member => member.Parameter).ToArray();
            if (fields.Length == 0 || fields.Any(field => field.NumericType != UnityShaderNumericType.Float32)) return false;
            if (layout.SourceBufferName == camera)
                return vertex && layout.ByteSize == (stereo ? 1056 : 368) && OnlyMatrix(fields,
                    stereo ? "unity_StereoMatrixVP" : "unity_MatrixVP", stereo ? 512 : 272, stereo ? 2 : 0);
            if (layout.SourceBufferName == "UnityPerDraw")
                return vertex && layout.ByteSize == (legacyPair ? 160 : 176) && OnlyMatrix(fields, "unity_ObjectToWorld", 0, 0);
            return layout.SourceBufferName == "$Globals" && fields.All(field => field.MatrixRows == 0 && field.ArrayCount == 0
                && field.ComponentCount == 4 && (vertex ? field.Semantic == "_MainTex_ST" : field.Semantic == "_Color"));
        }

        private static bool IsUnusedLegacyEyeBank(RuntimeNativeBufferPlan layout)
            => layout.SourceBufferName == "UnityStereoEyeIndex" && layout.ByteSize == 16 && layout.Members.Count == 1
                && layout.Members[0].Parameter is RuntimeBufferParameter field && field.Semantic == "unity_StereoEyeIndex"
                && field.ByteOffset == 0 && field.ComponentCount == 1 && field.MatrixRows == 0 && field.ArrayCount == 0
                && field.NumericType == UnityShaderNumericType.Int32;
    }
}
