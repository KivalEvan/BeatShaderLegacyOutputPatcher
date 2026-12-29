using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using ShaderConversion.Core;
using static ShaderConversion.ShaderFields;

namespace ShaderConversion
{
    public static partial class BundleConverter
    {
        private sealed partial class DirectionalLightingPlan
        {
            private const string VertexLightKeyword = "VERTEXLIGHT_ON";
            private const int LegacyLightFirstRow = 3, SharedLightFirstRow = 24, SharedLightCount = 4;
            private static readonly string[] LightPositionFields =
                { "unity_4LightPosX0", "unity_4LightPosY0", "unity_4LightPosZ0", "unity_4LightAtten0" };

            private static bool IsFourLightField(string field)
                => field == VertexColors || LightPositionFields.Contains(field, StringComparer.Ordinal);

            // Serialized settings can contradict the shared producer contract. They
            // cannot prove it, since a prefab can be instantiated more than once.
            private static bool CanShareLocalLight(AssetTypeValueField light)
            {
                const int auto = 0, forceVertex = 2, realtime = 4;
                var mask = light["m_CullingMask"];
                return !light["m_RenderMode"].IsDummy && Number(light, "m_RenderMode") is auto or forceVertex &&
                    !mask.IsDummy && !mask["m_Bits"].IsDummy && unchecked((uint)Number(mask, "m_Bits")) == uint.MaxValue &&
                    !light["m_Cookie"].IsDummy && NullPointer(light, "m_Cookie") &&
                    !light["m_Lightmapping"].IsDummy && Number(light, "m_Lightmapping") == realtime;
            }

            private static bool SameProgramField(AssetTypeValueField a, AssetTypeValueField b, bool ignoreTier = false)
            {
                if (a.TemplateField != b.TemplateField || a.Children.Count != b.Children.Count) return false;
                if (a.Value?.ValueType != AssetValueType.Array && !Equals(a.Value?.AsObject, b.Value?.AsObject)) return false;
                for (int i = 0; i < a.Children.Count; ++i)
                    if (!(ignoreTier && a.Children[i].FieldName == "m_ShaderHardwareTier") &&
                        !SameProgramField(a.Children[i], b.Children[i])) return false;
                return true;
            }

            private static void AddFourLightMasks(int[] masks, int first)
            {
                for (int i = 0; i < LightPositionFields.Length; ++i) masks[first + i] = 15;
                for (int i = 0; i < SharedLightCount; ++i) masks[first + LightPositionFields.Length + i] = 7;
            }

            private static BufferBindingEdit SharedLightEdit(OriginalSpsSourceBuffer lighting, string target)
            {
                const int maxColorArray = 8;
                var edit = new BufferBindingEdit { SourceName = Lighting, TargetName = target, TargetSize = BufferBytes };
                for (int index = 0; index < LightPositionFields.Length; ++index)
                {
                    string field = LightPositionFields[index];
                    int legacy = LegacyLightFirstRow + index, destination = SharedLightFirstRow + index;
                    Vector(lighting, field, legacy * RowBytes);
                    edit.ParameterOffsets.Add(field, destination * RowBytes);
                }

                int oldColors = LegacyLightFirstRow + LightPositionFields.Length;
                int newColors = SharedLightFirstRow + LightPositionFields.Length;
                var colors = lighting.Layout.Members.SingleOrDefault(member => member.Parameter.Semantic == VertexColors)?.Parameter;
                Require(colors != null && colors.ByteOffset == oldColors * RowBytes && colors.MatrixRows == 0 &&
                    colors.ArrayCount == maxColorArray && colors.ComponentCount == 4 && colors.NumericType == UnityShaderNumericType.Float32,
                    "Four-light color bank differs from the legacy Float32 array");
                edit.ParameterOffsets.Add(VertexColors, newColors * RowBytes);
                edit.ParameterArraySizes.Add(VertexColors, SharedLightCount);

                return edit;
            }

            // Preserve the original VERTEXLIGHT_ON selector. The new program occupies the
            // plain SPI selector, so no scene or global keyword change is needed.
            private static AssetTypeValueField RebindLightSibling(
                (AssetTypeValueField Record, UnityProgram Program) plain,
                (AssetTypeValueField Record, UnityProgram Program) source, Func<long, string> name, BufferBindingEdit edit)
            {
                var replacement = source.Record.Clone();
                source.Program.Bindings = UnityBindings.Rewrite(source.Program, source.Record, name, new[] { edit }, null);
                source.Program.Keywords = plain.Program.Keywords;
                ReplaceArray(Array(Field(replacement, "m_GlobalKeywordIndices")),
                    Items(plain.Record, "m_GlobalKeywordIndices").Select(key => key.Clone()).ToList());
                var metadata = Items(replacement, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == Lighting);
                foreach (var field in Items(metadata, "m_VectorParams"))
                {
                    string semantic = name(Number(field, "m_NameIndex"));
                    if (edit.ParameterOffsets.TryGetValue(semantic, out int? offset)) SetNumber(Field(field, "m_Index"), offset.Value);
                    if (edit.ParameterArraySizes.TryGetValue(semantic, out int arraySize)) SetNumber(Field(field, "m_ArraySize"), arraySize);
                }
                SetNumber(Field(replacement, "m_BlobIndex"), Number(plain.Record, "m_BlobIndex"));
                return replacement;
            }

            private static void RequireLightSibling(
                (AssetTypeValueField Record, UnityProgram Program) plain,
                (AssetTypeValueField Record, UnityProgram Program) source, Func<long, string> name, bool sameStage)
            {
                Require(source.Program.Keywords.Where(key => key != VertexLightKeyword).SequenceEqual(plain.Program.Keywords) &&
                    source.Program.LocalKeywords.SequenceEqual(plain.Program.LocalKeywords),
                    "Four-light variants differ on another keyword");
                Require(plain.Record.Children.Count == source.Record.Children.Count, "Light variant record layout differs");
                for (int i = 0; i < plain.Record.Children.Count; ++i)
                {
                    var a = plain.Record.Children[i];
                    var b = source.Record.Children[i];
                    if (a.FieldName is "m_BlobIndex" or "m_GlobalKeywordIndices") continue;
                    if (!sameStage && a.FieldName == "m_ConstantBuffers")
                    {
                        var left = Array(a).Children;
                        var right = Array(b).Children;
                        Require(left.Count == right.Count, "Light variant adds a constant buffer");
                        for (int j = 0; j < left.Count; ++j)
                        {
                            if (name(Number(left[j], "m_NameIndex")) == Lighting && name(Number(right[j], "m_NameIndex")) == Lighting)
                                continue;
                            Require(SameProgramField(left[j], right[j]), "Light variant changes a different constant buffer");
                        }
                        continue;
                    }
                    Require(SameProgramField(a, b), "Light variant changes unrelated bindings or capabilities");
                }
                if (sameStage)
                    Require(plain.Program.Dxbc.AsSpan().SequenceEqual(source.Program.Dxbc), "Four-light fragment requires the original vertex executable");
            }

            // Check the entire bank apart from the five declarations that the four-light
            // variant adds. The existing directional proof still owns SH, probes and color.
            private static void RequireFragmentLightBank(AssetTypeValueField plain, AssetTypeValueField lit,
                Func<long, string> name)
            {
                AssetTypeValueField Find(AssetTypeValueField record) =>
                    Items(record, "m_ConstantBuffers").Single(group => name(Number(group, "m_NameIndex")) == Lighting);
                var before = Find(plain);
                var after = Find(lit);
                Require(before.Children.Count == after.Children.Count, "Four-light bank schema differs");
                for (int i = 0; i < before.Children.Count; ++i)
                {
                    var a = before.Children[i];
                    var b = after.Children[i];
                    if (a.FieldName != "m_VectorParams")
                    {
                        Require(SameProgramField(a, b), "Four-light bank changes non-vector metadata");
                        continue;
                    }
                    var original = Array(a).Children;
                    var added = Array(b).Children;
                    Require(added.Count == original.Count + LightPositionFields.Length + 1,
                        "Four-light bank has unexpected fields");
                    int next = 0;
                    foreach (var field in added)
                    {
                        if (IsFourLightField(name(Number(field, "m_NameIndex")))) continue;
                        Require(next < original.Count && SameProgramField(original[next++], field),
                            "Four-light bank changes another vector");
                    }
                    Require(next == original.Count, "Four-light bank removes an existing input");
                }
            }

            private static (AssetTypeValueField Record, UnityProgram Program) PrepareFourLightFragment(
                Candidate candidate, ShaderProgramLayout layout, Func<long, string> name, string[] keys, bool instanced,
                AuthoredSelector authored, ForwardStagePair plain, out OriginalSpiPipelineSourceLayout fragment)
            {
                var withLights = keys.Append(VertexLightKeyword).OrderBy(key => key, StringComparer.Ordinal).ToArray();
                var lit = new ForwardStagePair(candidate, layout, withLights, name, instanced,
                    (int)plain.Vertex.Program.ProgramType, authored);
                RequireLightSibling(plain.Vertex, lit.Vertex, name, sameStage: true);
                RequireLightSibling(plain.Pixel, lit.Pixel, name, sameStage: false);
                var lighting = Buffer(lit.Ps, Lighting);
                var original = Buffer(plain.Ps, Lighting);
                Require(lighting.Register == original.Register && lighting.Layout.ByteSize == BufferBytes &&
                    original.Layout.ByteSize == BufferBytes, "Four-light bank moved or changed size");
                RequireFragmentLightBank(plain.Pixel.Record, lit.Pixel.Record, name);
                var edit = SharedLightEdit(lighting, Lighting);
                var source = lit.Pixel;
                source.Program.Dxbc = D3D11CurrentUrpForwardAdapter.RelocateFourLightRows(source.Program.Dxbc,
                    0, lighting.Register, LegacyLightFirstRow, SharedLightFirstRow, LightPositionFields.Length + SharedLightCount);
                var replacement = RebindLightSibling(plain.Pixel, source, name, edit);
                UnityBindings.Validate(source.Program, replacement, name);
                fragment = OriginalSpiPipelineSourceLayout.Read(replacement, name, 0, plain.Ps.Plan.Stereo, instanced, false, source.Program.Dxbc);
                return (replacement, source.Program);
            }
        }
    }
}
