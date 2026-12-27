using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion.Unity
{
    // Combines the authenticated authored color pass with the existing stock
    // frame/camera providers. Excludes the original caster only for a trail
    // renderer whose owner separately proves no shadow demand.
    internal static class StaticMonoParticleTrailStockProof
    {
        internal static RuntimeBufferPlan[] Plans() => new[] { LegacyCameraProfiles.PerFrame(), LegacyCameraProfiles.Create(144) };

        internal static bool IsCandidate(StaticMonoCameraArtifact artifact) => artifact != null
            && artifact.Proof.AuthoredSelection != null && artifact.Proof.SourceLightModes.Count == 2
            && !artifact.RetainsSourceInstancingCapability && artifact.UsesCurrentMonoNativeTime;

        internal static AssetTypeValueField Project(AssetTypeValueField source, StaticMonoCameraArtifact artifact, string version)
        {
            var replay = artifact.Proof;
            Require(IsCandidate(artifact) && PreviewCameraCaptureArtifact.Hash(source.WriteToByteArray(false)) == replay.SourceShaderSha256,
                "Static-MONO particle trail requires its exact authenticated authored color and caster source.");
            var tree = replay.CopyPrivateTree();
            Require(PreviewCameraCaptureArtifact.Hash(tree.WriteToByteArray(false)) == replay.PrivateShaderSha256,
                "Static-MONO particle trail lost its exact private color predecessor.");
            var form = Field(tree, "m_ParsedForm");
            var pass = Items(Items(form, "m_SubShaders").Single(), "m_Passes").Single();
            var properties = Items(Field(form, "m_PropInfo"), "m_Props")
                .ToDictionary(p => Text(p, "m_Name"), p => Number(p, "m_Type"), StringComparer.Ordinal);
            var layout = ShaderMetadataAccess.ReadLayout(tree, ShaderSerializationSchema.Read(tree).EntrySize, version, true, false);
            var programs = layout.TargetPrograms;
            var names = Items(pass, "m_NameIndices").ToDictionary(row => Number(row, "second"), row => Text(row, "first"));
            string Name(long index) => names[index];
            const string marker = "ASSET_PIPELINE_COMPATIBILITY", stereo = "STEREO_INSTANCING_ON";
            var markerIndex = names.Single(pair => pair.Value == marker).Key;
            var stereoIndex = names.Single(pair => pair.Value == stereo).Key;
            var plans = Plans();
            var stages = new Selected[2, 2];
            for (int stage = 0; stage < 2; stage++)
            {
                string field = stage == 0 ? "progVertex" : "progFragment";
                var rows = layout.TargetRecords(pass, field).ToArray();
                Require(rows.Length > 0 && rows.Length == Items(Field(pass, field), "m_SubPrograms").Count,
                    "Static-MONO particle trail needs all stored color records on the proved backend.");
                stages[stage, 0] = Read(stage, false, rows);
                stages[stage, 1] = Read(stage, true, rows);
                ReplaceArray(Array(Field(Field(pass, field), "m_SubPrograms")), new List<AssetTypeValueField>
                    { stages[stage, 0].Row, stages[stage, 1].Row });
            }
            for (int eye = 0; eye < 2; eye++)
            {
                var vertex = stages[0, eye]; var fragment = stages[1, eye];
                var link = D3D11OriginalSpiPipelineSource.ValidateLink(new[] { vertex.Code, fragment.Code },
                    new[] { vertex.Plan, fragment.Plan }, out var linked);
                Require(link.Success, "Stock particle trail color pair failed exact executable linkage: " + string.Join("; ", link.Diagnostics));
                Require(linked[0].OriginalInputs.All(input => input.ConsumedMask == 0
                    || input.SystemValue == 8 && eye == 1 || input.SystemValue == 0 && input.ComponentType == 3
                        && input.SemanticIndex == 0 && (input.Semantic.Equals("POSITION", StringComparison.OrdinalIgnoreCase)
                            || input.Semantic.Equals("TEXCOORD", StringComparison.OrdinalIgnoreCase) && (input.ConsumedMask & ~3) == 0
                            || input.Semantic.Equals("COLOR", StringComparison.OrdinalIgnoreCase))),
                    "Stock particle trail reads outside the native position, color and UV0 streams.");
            }
            // Each view keeps its exact replayed DXBC. Mono and SPI need not
            // have byte-identical signatures even when they consume the same fields.
            ShaderMetadataAccess.WritePrograms(layout, programs);
            return tree;

            Selected Read(int stage, bool spi, AssetTypeValueField[] rows)
            {
                int kind = 1-stage;
                var cohort = rows.Where(row => (Index(row) >= replay.Report.OriginalProgramCount) == spi).ToArray();
                Require(cohort.Length > 0, "Static-MONO particle trail lacks a complete native view cohort.");
                var first = cohort[0];
                var representative = UnityProgram.Parse(programs[Index(first)]);
                var metadata = Normalize(first);
                foreach (var row in cohort)
                {
                    var keys = KeywordValues(row);
                    Require(keys.Contains("DIRECTIONAL") && keys.Contains(marker) == spi && keys.Contains(stereo) == spi
                        && keys.All(key => key == "DIRECTIONAL" || key == "LIGHTPROBE_SH" || key == "SHADOWS_SCREEN"
                            || key == "VERTEXLIGHT_ON" || key == marker || key == stereo),
                        "Static-MONO particle trail has an additional effective color selector.");
                    var program = UnityProgram.Parse(programs[Index(row)]);
                    UnityBindings.Validate(program, row, Name);
                    Require(program.Dxbc.SequenceEqual(representative.Dxbc) && program.Bindings.SequenceEqual(representative.Bindings)
                        && Normalize(row).SequenceEqual(metadata),
                        "The candidate color lighting selectors do not have equivalent programs and bindings.");
                }
                var selected = first.Clone();
                var keywords = KeywordFields(selected).ToArray();
                var globals = keywords.Single(k => k.FieldName != "m_LocalKeywordIndices");
                var template = Items(selected, globals.FieldName)[0];
                foreach (var field in keywords) ReplaceArray(Array(field), new List<AssetTypeValueField>());
                var markerField = template.Clone(); SetNumber(markerField, markerIndex);
                var active = new List<AssetTypeValueField>();
                if (spi) { var stereoField = template.Clone(); SetNumber(stereoField, stereoIndex); active.Add(stereoField); }
                active.Add(markerField);
                ReplaceArray(Array(globals), active);
                var typed = OriginalSpiPipelineSourceLayout.Read(first, Name, kind, spi, false, false, representative.Dxbc,
                    allowStockParticleViewBank: true);
                Require(!typed.Plan.StructuredBufferRegister.HasValue && !typed.Plan.BaseBuffer.HasValue && typed.Arrays.Count == 0
                    && typed.Textures.All(tex => stage == 1 && tex.UnityDimension == 2 && properties.TryGetValue(tex.BindingName, out var type) && type == 4),
                    "Static-MONO particle trail needs only its exact authored Texture2D properties.");
                var edits = new List<BufferBindingEdit>();
                bool frame = false, camera = false, draw = false, paired = false;
                foreach (var bank in typed.Buffers)
                {
                    var group = bank.Layout;
                    switch (group.SourceBufferName)
                    {
                        case "UnityPerDraw":
                            Require(stage == 0 && group.ByteSize == 176 && Matrix(group, "unity_ObjectToWorld", 0, 0),
                                "Native particle trail draw prefix differs.");
                            draw = true; break;
                        case "UnityStereoViewBuffer":
                            Require(stage == 0 && spi && group.ByteSize == 1056 && Matrix(group, "unity_StereoMatrixVP", 512, 2),
                                "Native particle trail stereo VP layout differs.");
                            paired = true; break;
                        case "UnityPerFrame":
                            Require(stage == 0 && group.ByteSize == 368 && Matrix(group, "unity_MatrixVP", 272, 0),
                                "Native particle trail frame prefix is not its exact mono view-projection.");
                            if (spi) D3D11CurrentUrpForwardAdapter.RequireStructuralUnusedBuffer(representative.Dxbc, kind, bank.Register);
                            edits.Add(Alias(plans[0])); frame = true; break;
                        case "UnityPerCamera":
                            Require(stage == 1 && group.ByteSize == 144 && group.Members.Count == 1
                                && Vector(group.Members[0].Parameter, "_Time", 0, 4), "Native particle trail camera input is not its exact clock.");
                            edits.Add(Alias(plans[1])); camera = true; break;
                        case "$Globals": case "Props":
                            Require(group.Members.All(m => MaterialMember(m.Parameter)), "Native particle trail has an unknown Material field.");
                            break;
                        default: throw new NotSupportedException("Native particle trail has an unowned bank: " + group.SourceBufferName);
                    }
                }
                Require(stage == 0 ? draw && frame && paired == spi : camera,
                    "Static-MONO particle trail does not have the complete view-dependent inputs.");
                Require(!DxbcFormat.ParseContainer(representative.Dxbc).Any(section => section.Tag == "RDEF"),
                    "Stock particle trail cannot rename a compiled reflection bank.");
                representative.Bindings = UnityBindings.Rewrite(representative, first, Name, edits, new HashSet<string>());
                representative.Keywords = active.Select(index => Name(Number(index))).ToArray();
                foreach (var edit in edits)
                {
                    var group = Items(selected, "m_ConstantBuffers").Single(g => Name(Number(g, "m_NameIndex")) == edit.SourceName);
                    var binding = Items(selected, "m_ConstantBufferBindings").Single(b => Name(Number(b, "m_NameIndex")) == edit.SourceName);
                    var id = names.Where(name => name.Value == edit.TargetName).Select(name => name.Key).DefaultIfEmpty(-1).Single();
                    if (id < 0)
                    {
                        id = names.Keys.Max()+1;
                        Require(id <= ushort.MaxValue && !properties.ContainsKey(edit.TargetName), "Stock particle trail camera name collides.");
                        AppendPair(Array(Field(pass, "m_NameIndices")), edit.TargetName, checked((int)id));
                        names.Add(id, edit.TargetName);
                    }
                    SetNumber(Field(group, "m_NameIndex"), id);
                    SetNumber(Field(binding, "m_NameIndex"), id);
                }
                UnityBindings.Validate(representative, selected, Name);
                programs[Index(first)] = representative.Encode();
                return new Selected(selected, representative.Dxbc, typed.Plan);
            }

            bool MaterialMember(RuntimeBufferParameter field)
            {
                if (field.MatrixRows != 0 || field.ArrayCount != 0 || field.NumericType != UnityShaderNumericType.Float32) return false;
                string name = field.Semantic;
                if (name.EndsWith("_ST", StringComparison.Ordinal))
                    return field.ComponentCount == 4 && properties.TryGetValue(name.Substring(0, name.Length-3), out var texture) && texture == 4;
                return properties.TryGetValue(name, out var type)
                    && (field.ComponentCount == 1 && (type == 2 || type == 3) || field.ComponentCount == 4 && (type == 0 || type == 1));
            }
            IEnumerable<string> KeywordValues(AssetTypeValueField row) => KeywordFields(row).SelectMany(field => Array(field).Children.Select(index => Name(Number(index))));
        }

        private static IEnumerable<AssetTypeValueField> KeywordFields(AssetTypeValueField row)
            => row.Children.Where(field => field.FieldName == "m_KeywordIndices" || field.FieldName == "m_GlobalKeywordIndices"
                || field.FieldName == "m_LocalKeywordIndices");
        private static byte[] Normalize(AssetTypeValueField row)
        {
            var clone = row.Clone();
            SetNumber(Field(clone, "m_BlobIndex"), 0);
            foreach (var field in KeywordFields(clone)) ReplaceArray(Array(field), new List<AssetTypeValueField>());
            return clone.WriteToByteArray(false);
        }
        private static bool Vector(RuntimeBufferParameter field, string name, int offset, int width)
            => field.Semantic == name && field.ByteOffset == offset && field.ArrayCount == 0 && field.MatrixRows == 0
                && field.ComponentCount == width && field.NumericType == UnityShaderNumericType.Float32;
        private static bool Matrix(RuntimeNativeBufferPlan bank, string name, int offset, int count)
            => bank.Members.Count == 1 && bank.Members[0].Parameter is RuntimeBufferParameter field && field.Semantic == name
                && field.ByteOffset == offset && field.ArrayCount == count && field.MatrixRows == 4 && field.ComponentCount == 4
                && field.NumericType == UnityShaderNumericType.Float32;
        private static int Index(AssetTypeValueField row) => checked((int)Number(row, "m_BlobIndex"));
        private static BufferBindingEdit Alias(RuntimeBufferPlan plan)
            => new BufferBindingEdit { SourceName = plan.SourceBufferName, TargetName = plan.BindingName, TargetSize = plan.ByteSize };
        private static void Require(bool condition, string reason) { if (!condition) throw new NotSupportedException(reason); }

        private sealed class Selected
        {
            internal readonly AssetTypeValueField Row;
            internal readonly byte[] Code;
            internal readonly OriginalSpiPipelineStagePlan Plan;
            internal Selected(AssetTypeValueField row, byte[] code, OriginalSpiPipelineStagePlan plan)
            { Row = row; Code = code; Plan = plan; }
        }
    }
}
